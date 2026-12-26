using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using EveConsole;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  What the check does with the running app, in order. Each part leaves the database as the next
//  expects it: the first import fills it, the second refills it, the failures must leave it as it
//  was, and the old nested SDE is imported onto tables emptied for it.
// ─────────────────────────────────────────────────────────────────────────────

sealed class Scenarios(Served served, FakeWeb web)
{
    private const string ZipRoute = "static-data/eve-online-static-data-latest-yaml.zip";

    private SdeViewModel                    _vm  = null!;
    private SdeImportService                _sde = null!;
    private IDbContextFactory<AppDbContext> _dbs = null!;

    // Every StatusText the SDE screen has shown, oldest first.
    private readonly List<string> _status = [];
    private int _namesChanged;
    private int _logMark;

    public async Task RunAsync()
    {
        _sde = App.Services.GetRequiredService<SdeImportService>();
        _dbs = App.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        SdeNames.Changed += () => Interlocked.Increment(ref _namesChanged);

        if (!await FirstRunAsync()) return;
        if (!await FirstImportAsync()) return;
        await SecondImportAsync();
        await MissingFilesAsync();
        await MalformedFileAsync();
        await CancelledAsync();
        await LostTableAsync();
        await LockedDatabaseAsync();
        await NestedFormatAsync();
        await AutomaticAsync();
    }

    // ── The first run: the app's own background import, with the site down ───────────────────

    private async Task<bool> FirstRunAsync()
    {
        Check.Where = "first run";
        var until = DateTime.UtcNow.AddSeconds(120);
        SdeViewModel? vm = null;
        while (vm is null)
        {
            vm = await Dispatcher.UIThread.InvokeAsync(() =>
                (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.DataContext
                    is MainWindowViewModel main ? main.SdeVm : null);
            if (vm is not null) break;
            if (DateTime.UtcNow > until) { Check.Fail("the main window did not open within 120 s"); return false; }
            await Task.Delay(250);
        }
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SdeViewModel.StatusText)) lock (_status) _status.Add(vm.StatusText);
        };

        // A first launch starts the SDE download on its own. The site is down: it fails, and says so.
        until = DateTime.UtcNow.AddSeconds(90);
        while (!web.Seen.Any(s => s.Route == ZipRoute) || vm.IsBusy || vm.LatestBuild == SettingsText.SdeChecking)
        {
            if (DateTime.UtcNow > until) { Check.Fail("a first launch did not try to download the SDE within 90 s"); break; }
            await Task.Delay(100);
        }
        // Then the screen's second data import (HoboIsBusy), which has nowhere to go either.
        await Task.Delay(1000);
        until = DateTime.UtcNow.AddSeconds(60);
        while (vm.HoboIsBusy && DateTime.UtcNow < until) await Task.Delay(100);

        Check.That(vm.StatusText.StartsWith(Before(SettingsText.SdeImportError), StringComparison.Ordinal),
            $"a download the site refused should say the import failed, the screen says '{vm.StatusText}'");
        Check.Equal(SettingsText.SdeUnavailable, vm.LatestBuild, "the latest build, with the site down");
        Check.Equal(SettingsText.SdeNotImportedShort, vm.SdeShortText, "the title bar's SDE, before any import");
        Check.That(!await vm.IsSdeImportedAsync(), "a failed download recorded an SDE as imported");
        Check.That(!File.Exists(TempZip), "the failed download left its file in the temp folder");

        served.Up = true;
        return true;
    }

    // ── The first import, from the screen ────────────────────────────────────────────────────

    private async Task<bool> FirstImportAsync()
    {
        Check.Where = "first import";
        served.Zip = FakeSde.Zip(FakeSde.Flat());
        var (status, shown) = await ClickAsync("the first import");

        var counts = await CountsAsync();
        foreach (var (table, rows) in FakeSde.Expected)
            Check.Equal(rows, counts.GetValueOrDefault(table, -1), $"{table} rows");

        // Every table the model gives the SDE is one this check fills and counts.
        await using (var db = await _dbs.CreateDbContextAsync())
            foreach (var table in BulkImport.TablesFor(db, "Sde", "SdeBuildInfos"))
                Check.That(FakeSde.Expected.ContainsKey(table), $"{table}: an SDE table the check neither fills nor counts");

        Check.Equal(await NamesLineAsync(SettingsText.SdeImportComplete), status, "the screen's result");
        Check.That(shown.Any(s => s.EndsWith(SettingsText.SdeFlatFormat, StringComparison.Ordinal)), "the screen never said the SDE is the flat format");
        Check.That(shown.Any(s => s.EndsWith(SettingsText.SdeAllFilesPresent, StringComparison.Ordinal)), "the screen never said every file is there");
        Check.That(shown.Any(s => s.StartsWith(SettingsText.ImportStageCelestials, StringComparison.Ordinal)), "the screen never showed the celestials stage");
        Check.Equal($"SDE {FakeSde.Build}", _vm.SdeShortText, "the title bar's SDE");
        Check.That(_vm.LoadedBuild.Contains(FakeSde.Build.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            $"the loaded build shown, '{_vm.LoadedBuild}'");
        Check.That(!_vm.UpdateAvailable, "an update still offered after the import");
        Check.That(await _vm.IsSdeImportedAsync(), "the screen does not know the SDE is imported");
        Check.Equal(32, _sde.LastNamesByLanguage?.GetValueOrDefault("de") ?? -1, "German names stored");
        Check.Equal(8, _sde.LastNamesByLanguage?.GetValueOrDefault("fr") ?? -1, "French names stored");
        Check.That(!File.Exists(TempZip), "the import left its download in the temp folder");
        Check.That(!File.Exists(AppConfig.GetDbPath() + ".sdebak"), "the import left its undo copy beside the database");

        if (Check.Failures.Count > 0 && counts.GetValueOrDefault("SdeTypes") == 0)
        {
            Check.Fail("the first import stored nothing; the rest would only repeat it");
            return false;
        }

        await using (var db = await _dbs.CreateDbContextAsync())
        {
            var build = await db.SdeBuildInfos.AsNoTracking().SingleOrDefaultAsync();
            Check.Equal(FakeSde.Build, build?.BuildNumber ?? 0, "SdeBuildInfos build");
            Check.Equal(served.Released, build?.ReleaseDate ?? default, "SdeBuildInfos release date");
            Check.That(build is not null && DateTimeOffset.UtcNow - build.ImportedAt < TimeSpan.FromMinutes(10), "SdeBuildInfos import time");

            await StagesAsync(db);
            await RestOfSdeAsync(db);
        }

        await EveryColumnFilledAsync();
        await NamesAsync();
        await TextsAsync();

        var log = await LogAsync();
        Check.That(log.Any(e => e.Context == "Names" && e.Severity == (int)LogSeverity.Note && e.Message.Contains("de 32", StringComparison.Ordinal)),
            "the error log has no note of the names stored in each language");
        Check.That(log.Any(e => e.Context == "Descriptions" && e.Severity == (int)LogSeverity.Note && e.Message.Contains("16 in all", StringComparison.Ordinal)),
            "the error log has no note of the descriptions stored");
        Check.That(log.Any(e => e.Context == "Station names" && e.Severity == (int)LogSeverity.Note && e.Message.Contains("5 of 5 match", StringComparison.Ordinal)),
            "the error log has no note that every station name built matches ESI's");
        foreach (var e in log.Where(e => e.Severity == (int)LogSeverity.Error))
            Check.Fail($"the first import logged an error: {e.Context}: {e.Message}");
        return true;
    }

    /// <summary>A value from each stage, the shapes it reads: both spellings, plain strings, fallbacks.</summary>
    private static async Task StagesAsync(AppDbContext db)
    {
        // Blueprints: a material named twice is kept once, the first.
        var mats = await db.SdeBlueprintMaterials.AsNoTracking().Where(m => m.TypeId == 687001)
            .OrderBy(m => m.Activity).ThenBy(m => m.MaterialTypeId)
            .Select(m => $"{m.Activity}:{m.MaterialTypeId}x{m.Quantity}").ToListAsync();
        Check.Equal("invention:20410x2 manufacturing:34001x22222 manufacturing:34002x8000", string.Join(' ', mats), "the blueprint's materials");
        var invent = await db.SdeBlueprintProducts.AsNoTracking().SingleAsync(p => p.TypeId == 687001 && p.Activity == "invention");
        Check.Equal(0.3, invent.Probability, "invention's chance");
        Check.Equal(2, await db.SdeBlueprintSkills.AsNoTracking().CountAsync(s => s.TypeId == 687001), "the blueprint's skills, a repeat dropped");
        Check.Equal(300, (await db.SdeBlueprints.AsNoTracking().SingleAsync(b => b.TypeId == 687001)).MaxProductionLimit, "the blueprint's run limit");

        // Types.
        var skiff = await db.SdeTypes.AsNoTracking().SingleAsync(t => t.TypeId == 587001);
        Check.Equal(2500.0, skiff.PackagedVolume, "the hull's packaged volume");
        Check.Equal(27289.0, skiff.Volume, "the hull's volume");
        Check.Equal("Practice Skiff", skiff.Name, "a type's English name");
        Check.Equal("A small hull for practice.", skiff.Description, "a type's English description");
        Check.Equal(587002, skiff.VariationParentTypeId ?? 0, "the hull's variation parent");
        Check.Equal("Fakeium", (await db.SdeTypes.AsNoTracking().SingleAsync(t => t.TypeId == 34002)).Name, "a type named by nameID");
        Check.Equal("Ore of fake things.", (await db.SdeTypes.AsNoTracking().SingleAsync(t => t.TypeId == 34002)).Description, "a type described by descriptionID");
        Check.Equal("", (await db.SdeTypes.AsNoTracking().SingleAsync(t => t.TypeId == 2580)).Description, "a description that is a list, not text");
        Check.Equal("Practice Skiff Mk II", (await db.SdeTypes.AsNoTracking().SingleAsync(t => t.TypeId == 587002)).Name, "a type named by a plain string");

        // Groups, categories, market groups.
        Check.Equal("Celestial Things", (await db.SdeCategories.AsNoTracking().SingleAsync(c => c.CategoryId == 2)).Name, "a category named by a plain string");
        Check.Equal("Testium Materials", (await db.SdeCategories.AsNoTracking().SingleAsync(c => c.CategoryId == 4)).Name, "a category whose name has an odd key");
        var mg = await db.SdeMarketGroups.AsNoTracking().SingleAsync(m => m.MarketGroupId == 1857);
        Check.Equal("Testium Minerals|Raw made-up minerals.", $"{mg.Name}|{mg.Description}", "a market group by nameID and descriptionID");
        Check.Equal(1857, (await db.SdeMarketGroups.AsNoTracking().SingleAsync(m => m.MarketGroupId == 4)).ParentGroupId ?? 0, "a market group's parent");

        // The map.
        var prime = await db.SdeSolarSystems.AsNoTracking().SingleAsync(s => s.SolarSystemId == 30000901);
        Check.Equal(0.8567, prime.Security, "a system's security");
        Check.Equal(10000901, prime.RegionId, "a system's region");
        Check.Equal(20000901, prime.ConstellationId, "a system's constellation");
        Check.Equal("B", prime.SecurityClass, "a system's security class");
        Check.Equal(-4.2e16, prime.X2D ?? 0, "a system's place on the 2D map");
        Check.Equal(40000901, prime.StarId ?? 0, "a system's star");
        var deep = await db.SdeSolarSystems.AsNoTracking().SingleAsync(s => s.SolarSystemId == 31000901);
        Check.That(deep.IsWormhole && deep.X2D is null, "a wormhole system: wormhole, and not on the 2D map");
        Check.That((await db.SdeRegions.AsNoTracking().SingleAsync(r => r.RegionId == 11000901)).IsWormhole, "a wormhole region");
        Check.Equal(3, (await db.SdeConstellations.AsNoTracking().SingleAsync(c => c.ConstellationId == 21000901)).WormholeClassId ?? 0,
            "a wormhole constellation's class");
        Check.That((await db.SdeConstellations.AsNoTracking().SingleAsync(c => c.ConstellationId == 21000901)).IsWormhole, "a wormhole constellation");
        Check.Equal(500901, (await db.SdeConstellations.AsNoTracking().SingleAsync(c => c.ConstellationId == 20000901)).FactionId ?? 0, "a constellation's faction");
        Check.That((await db.SdeConstellations.AsNoTracking().SingleAsync(c => c.ConstellationId == 21000901)).FactionId is null, "a constellation no faction holds");
        Check.Equal("A region for tests.", (await db.SdeRegions.AsNoTracking().SingleAsync(r => r.RegionId == 10000901)).Description, "a region's description");
        Check.Equal(50000902, (await db.SdeStargates.AsNoTracking().SingleAsync(g => g.StargateId == 50000901)).DestinationStargateId, "a stargate's destination");

        var bodies = await db.SdeCelestials.AsNoTracking().ToDictionaryAsync(c => c.ItemId);
        void Body(long id, int kind, string name)
        {
            if (!Check.That(bodies.TryGetValue(id, out var c), $"celestial {id} was not imported")) return;
            Check.Equal($"{kind} {name}", $"{c!.Kind} {c.Name}", $"celestial {id}");
        }
        Body(40000901, 4, "Made-Up Prime");
        Body(40000910, 0, "Made-Up Prime I");
        Body(40000930, 0, "Made-Up Prime IV (Testbed)");     // a name of its own
        Body(40000940, 0, "Testium Gate II");                // its own name, the same as the one it would get
        Body(40000911, 1, "Made-Up Prime I - Moon 1");
        Body(40000912, 1, "Lonely Moon");                    // uniqueName
        Body(40000920, 3, "Made-Up Prime I - Asteroid Belt 1");
        Body(50000901, 2, "Stargate to Testium Gate");
        Body(50000903, 2, "Stargate");                        // nowhere to go
        Check.Equal("[40000911,40000912]", bodies.GetValueOrDefault(40000910)?.MoonIds, "a planet's moons");
        Check.That(bodies.GetValueOrDefault(40000901)?.Statistics?.Contains("\"spectralClass\":\"0.0\"", StringComparison.Ordinal) == true,
            $"a star's statistics keep a quoted number as text: {bodies.GetValueOrDefault(40000901)?.Statistics}");
        var res = await db.SdePlanetResources.AsNoTracking().SingleAsync(r => r.PlanetId == 40000910);
        Check.Equal("100 200 5 1800 100000", $"{res.Power} {res.Workforce} {res.ReagentPerCycle} {res.ReagentCycleTime} {res.SecuredCapacity}", "a planet's resources");

        // Stations: what npcStations.yaml lacks, from the systems.
        var gate = await db.SdeStations.AsNoTracking().SingleAsync(s => s.StationId == 60000904);
        Check.Equal("10000901 20000901 -0.25", string.Create(CultureInfo.InvariantCulture, $"{gate.RegionId} {gate.ConstellationId} {gate.Security}"),
            "a station's region, constellation and security, from its system");
        Check.Equal("Testium Gate - Testing Works", gate.Name, "a station's English name, from ESI");
        Check.Equal("Service 16", (await db.SdeStationServices.AsNoTracking().SingleAsync(s => s.ServiceId == 16)).Name, "a service with no name");
        Check.Equal("Operation 27", (await db.SdeStationOperations.AsNoTracking().SingleAsync(o => o.OperationId == 27)).Name, "an operation with no name");
        Check.Equal(2, await db.SdeStationOperationServices.AsNoTracking().CountAsync(o => o.OperationId == 26), "an operation's services, a repeat dropped");

        // Dogma.
        var attrs = await db.SdeDogmaAttributes.AsNoTracking().ToDictionaryAsync(a => a.AttributeId);
        Check.Equal("Mass", attrs[4].DisplayName, "an attribute's display name as a plain string");
        Check.Equal("hp", attrs[9].DisplayName, "an attribute with no display name: its own name");
        Check.Equal("Planet Restriction|1|Restricted|Where it may stand.",
            $"{attrs[1632].DisplayName}|{attrs[1632].CategoryId}|{attrs[1632].TooltipTitle}|{attrs[1632].TooltipDescription}",
            "an attribute in the old spellings");
        Check.Equal("Harvester Type|7|Harvests|The resource it harvests.",
            $"{attrs[709].DisplayName}|{attrs[709].CategoryId}|{attrs[709].TooltipTitle}|{attrs[709].TooltipDescription}",
            "an attribute in the new spellings");
        var effects = await db.SdeDogmaEffects.AsNoTracking().ToDictionaryAsync(e => e.EffectId);
        Check.Equal("hiPower|High Power|Fits in a high slot.|1",
            $"{effects[12].Name}|{effects[12].DisplayName}|{effects[12].Description}|{effects[12].EffectCategory}", "an effect in the old spellings");
        Check.Equal("online|online|4", $"{effects[13].Name}|{effects[13].DisplayName}|{effects[13].EffectCategory}", "an effect with no display name");
        var stopper = await db.SdeDogmaEffectModifiers.AsNoTracking().SingleAsync(m => m.EffectId == 11 && m.Ordinal == 3);
        Check.Equal("EffectStopper target 12", $"{stopper.Func} {stopper.Domain} {stopper.StoppedEffectId}", "an effect's fourth modifier");
        Check.Equal(350.0, (await db.SdeTypeDogmaAttributes.AsNoTracking().SingleAsync(a => a.TypeId == 587001 && a.AttributeId == 9)).Value,
            "an attribute a type names twice: the first");
        Check.Equal("Fitting", (await db.SdeDogmaAttributeCategories.AsNoTracking().SingleAsync(c => c.CategoryId == 1)).Name, "an attribute category");
        Check.Equal("m", (await db.SdeDogmaUnits.AsNoTracking().SingleAsync(u => u.UnitId == 1)).DisplayName, "a unit's display name");

        // Fighters and fleet boosts.
        var slots = await db.SdeFighterTypeAbilities.AsNoTracking().Where(s => s.TypeId == 40001).OrderBy(s => s.Slot)
            .Select(s => $"{s.Slot}:{s.AbilityId}").ToListAsync();
        Check.Equal("0:1 1:2", string.Join(' ', slots), "a fighter's ability slots, the odd keys left out");
        Check.Equal("Speed penalty", (await db.SdeDbuffs.AsNoTracking().SingleAsync(b => b.DbuffId == 11)).Name, "a fleet buff with no display name");
        var mods = await db.SdeDbuffModifiers.AsNoTracking().Where(m => m.DbuffId == 10).OrderBy(m => m.Ordinal).Select(m => m.Kind).ToListAsync();
        Check.Equal("item location locationGroup locationRequiredSkill", string.Join(' ', mods), "a fleet buff's modifiers, in order");

        // The rest of the typed stages.
        var federation = await db.SdeFactions.AsNoTracking().SingleAsync(f => f.FactionId == 500901);
        Check.Equal("Made-Up Federation|A made-up federation.|Made up.", $"{federation.Name}|{federation.Description}|{federation.ShortDescription}", "a faction by nameID");
        Check.Equal("Tests.", (await db.SdeFactions.AsNoTracking().SingleAsync(f => f.FactionId == 500902)).ShortDescription, "a faction's short description");
        Check.Equal("TSTW", (await db.SdeNpcCorporations.AsNoTracking().SingleAsync(c => c.CorporationId == 1000901)).Ticker, "an NPC corporation's ticker");
        Check.Equal("R&D", (await db.SdeCorpDivisions.AsNoTracking().SingleAsync(d => d.DivisionId == 24)).Name, "a division with only an internal name");
        Check.Equal("Agent Testerson 4", string.Join(' ', await db.SdeAgents.AsNoTracking().Where(a => a.AgentId == 3000901).Select(a => $"{a.Name} {a.Level}").ToListAsync()),
            "an agent");
        Check.Equal(3, (await db.SdeIndustryModifierSources.AsNoTracking()
            .SingleAsync(m => m.TypeId == 35825 && m.Activity == "manufacturing" && m.BonusKind == "time" && m.DogmaAttributeId == 2602)).FilterId ?? 0,
            "an industry bonus named twice: the narrower filter");
        Check.Equal("#FF8000", (await db.SdeMetaGroups.AsNoTracking().SingleAsync(m => m.MetaGroupId == 1)).ColorHex, "a meta group's colour");
        Check.Equal(2, await db.SdeCertificateRecommendations.AsNoTracking().CountAsync(r => r.CertificateId == 101), "a certificate's ships, a repeat dropped");
        Check.Equal("1 2 3 4 5", string.Join(' ', await db.SdeCertificateSkills.AsNoTracking().Where(s => s.CertificateId == 101 && s.SkillTypeId == 3380)
            .Select(s => $"{s.Basic} {s.Standard} {s.Improved} {s.Advanced} {s.Elite}").ToListAsync()), "a certificate's skill levels");
        Check.Equal(62001, (await db.SdeCompressibleTypes.AsNoTracking().SingleAsync(c => c.TypeId == 34002)).CompressedTypeId, "what an ore compresses to");
        Check.Equal("{name1} traded with {name2}", (await db.SdeAccountingEntryTypes.AsNoTracking().SingleAsync(a => a.EntryTypeId == 1)).JournalMessage,
            "a journal line's sentence");
        Check.Equal(415, (await db.SdeTypeMaterials.AsNoTracking().SingleAsync(m => m.TypeId == 34002 && m.MaterialTypeId == 34001)).Quantity, "reprocessing");
        Check.Equal("Mock Fiber", (await db.SdePlanetSchematics.AsNoTracking().SingleAsync(s => s.SchematicId == 66)).Name, "a schematic by nameID");
        Check.Equal(2, await db.SdePlanetSchematicPins.AsNoTracking().CountAsync(p => p.SchematicId == 65), "a schematic's processors, a repeat dropped");
        var yields = await db.SdePlanetTypeResources.AsNoTracking().Select(r => $"{r.PlanetTypeId}:{r.ResourceTypeId}:{r.PlanetType}").ToListAsync();
        Check.Equal("2016:2268:testland", string.Join(' ', yields), "what a planet type yields, from the extractors' dogma");
        Check.Equal(2, await db.SdeSkinTypes.AsNoTracking().CountAsync(s => s.SkinId == 9001), "a skin's hulls, a repeat dropped");
        Check.Equal(-1, (await db.SdeSkinLicenses.AsNoTracking().SingleAsync(l => l.LicenseTypeId == 70001)).Duration, "a permanent skin licence");
        Check.Equal("res:/ui/texture/icons/test_21.png", (await db.SdeIcons.AsNoTracking().SingleAsync(i => i.IconId == 21)).IconFile, "an icon's file");
        Check.Equal(null, (await db.SdeGraphics.AsNoTracking().SingleAsync(g => g.GraphicId == 4002)).GraphicFile, "a graphic with no file");
    }

    /// <summary>What SdeCompleteness made of the fields and files the typed stages do not read.</summary>
    private static async Task RestOfSdeAsync(AppDbContext db)
    {
        async Task Is(string sql, object? expected, string what)
        {
            object? got;
            try { got = await ScalarAsync(db, sql); }
            catch (Exception ex) { Check.Fail($"{what}: {ex.Message}"); return; }
            Check.Equal(expected?.ToString(), got is double d ? d.ToString("R", CultureInfo.InvariantCulture) : got?.ToString(), what);
        }

        // Columns on the typed tables, a field each.
        await Is("""SELECT "Masteries" FROM "SdeTypes" WHERE "TypeId" = 587001""", """{"0":[96],"1":[96,139]}""", "a block, kept as JSON");
        await Is("""SELECT "PortionSizeSde" FROM "SdeTypes" WHERE "TypeId" = 587001""", 2, "a field named like a typed column, kept beside it");
        await Is("""SELECT "PortionSize" FROM "SdeTypes" WHERE "TypeId" = 587001""", 1, "the typed column it is named like, untouched");
        await Is("""SELECT "BigNumber" FROM "SdeTypes" WHERE "TypeId" = 587001""", 9000000000L, "a number past int");
        await Is("""SELECT "MixedValue" FROM "SdeTypes" WHERE "TypeId" = 587001""", "1", "a whole number in a column of decimals");
        await Is("""SELECT "MixedValue" FROM "SdeTypes" WHERE "TypeId" = 587002""", "1.5", "a decimal");
        await Is("""SELECT "OddValue" FROM "SdeTypes" WHERE "TypeId" = 587001""", "true", "a flag in a column of text");
        await Is("""SELECT "OddValue" FROM "SdeTypes" WHERE "TypeId" = 587002""", "3", "a number in a column of text");
        await Is("""SELECT "AlwaysNull" FROM "SdeTypes" WHERE "TypeId" = 587001""", null, "a field that is always null");
        await Is("""SELECT "Traits" FROM "SdeTypes" WHERE "TypeId" = 587001""", """{"roleBonuses":[{"bonus":50,"bonusText":{"en":"bonus to tests"}}]}""",
            "a nested block, kept as JSON");
        await Is("""SELECT "MemberRaces" FROM "SdeFactions" WHERE "FactionId" = 500901""", "[1]", "a list, kept as JSON");
        await Is("""SELECT "Obsolete" FROM "SdeIcons" WHERE "IconId" = 22""", 1L, "a flag");
        await Is("""SELECT "SofHullName" FROM "SdeGraphics" WHERE "GraphicId" = 4001""", "tst_skiff", "a graphic's hull name");
        await Is("""SELECT "Description" FROM "SdeDogmaAttributeCategories" WHERE "CategoryId" = 7""", "Structure stats.", "an attribute category's description");
        await Is("""SELECT "RandomizedMaterials" FROM "SdeTypeMaterialsExtra" WHERE "Id" = 587002""",
            """[{"materialTypeID":34002,"quantityMax":5,"quantityMin":1}]""", "a field of a file whose table is a row per material, beside it");

        // Every NPC character, agent or not, whole.
        await Is("""SELECT "Agent" FROM "SdeNpcCharacters" WHERE "Id" = 3000901""",
            """{"agentTypeID":2,"divisionID":22,"isLocator":true,"level":4}""", "a character's agent block");
        await Is("""SELECT "Gender" FROM "SdeNpcCharacters" WHERE "Id" = 3000901""", 1L, "a character's flag");
        await Is("""SELECT "CorporationId" FROM "SdeNpcCharacters" WHERE "Id" = 3000903""", 1000901L, "a character who is no agent");

        // The star behind a wormhole system's effect, read as the system's page reads it.
        var hole = await WormholeSpace.ReadAsync(db, await db.SdeSolarSystems.AsNoTracking().SingleAsync(s => s.SolarSystemId == 31000901), default);
        Check.Equal((3, true, 587001), (hole?.Class ?? 0, hole?.EffectKnown ?? false, hole?.Effect?.TypeId ?? 0), "a wormhole system's class and effect");

        // Files nothing typed reads, a table each.
        await Is("""SELECT "Flavour" FROM "SdeTypeBonus" WHERE "Id" = 587001""", "Made for practice.", "localised text: the English");
        await Is("""SELECT "FlavourLocalized" FROM "SdeTypeBonus" WHERE "Id" = 587001""", """{"de":"Zum Üben gemacht.","en":"Made for practice."}""",
            "localised text: every language, as written");
        await Is("""SELECT "IconId" FROM "SdeTypeBonus" WHERE "Id" = 587002""", 22L, "a number");
        await Is("""SELECT "IdValue" FROM "SdeLandmarks" WHERE "Id" = 1""", 1L, "a field named like the key");
        await Is("""SELECT "Name" FROM "SdeLandmarks" WHERE "Id" = 1""", "The Test Spire", "a localised name");
        await Is("""SELECT "Value" FROM "SdeTranslationLanguages" WHERE "Id" = 'de'""", "German", "a file keyed by text");
        await Is("""SELECT "Data" FROM "SdeMasteries" WHERE "Id" = 587001""", """{"0":[96],"1":[96,139]}""", "a record keyed by numbers, whole");
        await Is("""SELECT "Note" FROM "SdeNamesFile" WHERE "Id" = 1""", "kept beside the model's own table", "a file named like a model table");
        await Is("""SELECT "Shape" FROM "SdeAnchors" WHERE "Id" = 1""", """{"size":3}""", "an anchored block");
        await Is("""SELECT "Shape" FROM "SdeAnchors" WHERE "Id" = 2""", null, "an alias, stepped over");
        await Is("""SELECT "Value" FROM "SdeSystemNotes" WHERE "Id" = 30000901""", "Busy", "a record that is localised text: the English");
        await Is("""SELECT "ValueLocalized" FROM "SdeSystemNotes" WHERE "Id" = 30000901""", """{"de":"Beschäftigt","en":"Busy"}""", "a record that is localised text: all of it");
        await Is("""SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('SdeSde', 'SdeReadme', 'SdeNotesReadme')""", 0L,
            "the build stamp and a file in a folder made tables");
    }

    /// <summary>
    /// Every column of every SDE table has a value in some row: a column the import maps and never
    /// fills — a field read under one name and stored under none — shows here as a column of nothing.
    /// </summary>
    private async Task EveryColumnFilledAsync()
    {
        await using var db = await _dbs.CreateDbContextAsync();
        var set = typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!;
        foreach (var entity in db.Model.GetEntityTypes().OrderBy(e => e.GetTableName(), StringComparer.Ordinal))
        {
            var table = entity.GetTableName();
            if (table is null || !table.StartsWith("Sde", StringComparison.Ordinal) || table == "SdeBuildInfos") continue;

            IEnumerable query = (IEnumerable)set.MakeGenericMethod(entity.ClrType).Invoke(db, null)!;
            var rows = query.Cast<object>().ToList();
            foreach (var property in entity.GetProperties())
                if (property.PropertyInfo is { } p)
                    Check.That(rows.Any(r => !IsDefault(p.GetValue(r))), $"{table}.{p.Name}: no row of the made-up SDE has a value in it");
        }
    }

    private static bool IsDefault(object? value) => value switch
    {
        null      => true,
        string s  => s.Length == 0,
        bool b    => !b,
        int i     => i == 0,
        long l    => l == 0,
        double d  => d == 0,
        Enum e    => System.Convert.ToInt64(e, CultureInfo.InvariantCulture) == 0,
        _         => false,
    };

    /// <summary>The names in the interface language (German) and the others, through SdeNames.</summary>
    private static async Task NamesAsync()
    {
        Check.Equal("de", SdeNames.Language, "the SDE's language for a German interface");
        _ = SdeNames.Type(587001, "Practice Skiff");    // the first ask starts the load
        await SdeNames.EnsureLoadedAsync();

        Check.Equal("Übungsskiff", SdeNames.Type(587001, "Practice Skiff"), "a type in German");
        Check.Equal("Testium", SdeNames.Type(34001, "Testium"), "a type the same in German: the English");
        Check.Equal("Fakeium-Erz", SdeNames.Type(34002, "Fakeium"), "a type named by nameID, in German");
        Check.Equal("Übungsfregatten", SdeNames.Group(25, "Practice Frigates"), "a group in German");
        Check.Equal("Planet", SdeNames.Group(7, "Planet"), "a group whose German is null: the English");
        Check.Equal("Testium-Materialien", SdeNames.Category(4, "Testium Materials"), "a category in German");
        Check.Equal("Testium-Mineralien", SdeNames.MarketGroup(1857, "Testium Minerals"), "a market group in German");
        Check.Equal("Übung I", SdeNames.MetaGroup(1, "Practice I"), "a meta group in German");
        Check.Equal("Erfundene Weite", SdeNames.Region(10000901, "Made-Up Reach"), "a region in German");
        Check.Equal("Test Cluster", SdeNames.Constellation(20000901, "Test Cluster"), "a constellation with no German");
        Check.Equal("Testium-Tor", SdeNames.SolarSystem(30000902, "Testium Gate"), "a system in German");
        Check.Equal("Erfundene Föderation", SdeNames.Faction(500901, "Made-Up Federation"), "a faction in German");
        Check.Equal("Testwerke", SdeNames.NpcCorporation(1000901, "Testing Works"), "an NPC corporation in German");
        Check.Equal("Agent Testermann", SdeNames.Agent(3000901, "Agent Testerson"), "an agent in German");
        Check.Equal("Erntertyp", SdeNames.DogmaAttribute(709, "Harvester Type"), "an attribute in German");
        Check.Equal("m", SdeNames.DogmaUnit(1, "m"), "a unit with no German");
        Check.Equal("Testvolk", SdeNames.Get(SdeNameKind.Race, 1, "Testfolk"), "a race in German");
        Check.Equal("Struktur", SdeNames.Get(SdeNameKind.DogmaAttributeCategory, 7, "Structure"), "an attribute category in German");
        Check.Equal("Niedrige Energie", SdeNames.Get(SdeNameKind.DogmaEffect, 11, "Low Power"), "an effect in German");
        Check.Equal("Übungssalve", SdeNames.Get(SdeNameKind.FighterAbility, 1, "Practice Volley"), "a fighter ability in German");
        Check.Equal("Schildbonus", SdeNames.Get(SdeNameKind.Dbuff, 10, "Shield Bonus"), "a fleet buff in German");
        Check.Equal("Vertrieb", SdeNames.Get(SdeNameKind.NpcCorporationDivision, 22, "Distribution"), "a division in German");
        Check.Equal("Übungsmarkt", SdeNames.Get(SdeNameKind.StationService, 5, "Practice Market"), "a station service in German");
        Check.Equal("Übungswerk", SdeNames.Get(SdeNameKind.StationOperation, 26, "Practice Plant"), "a station operation in German");
        Check.Equal("Testgrundlagen", SdeNames.Get(SdeNameKind.Certificate, 101, "Testing Basics"), "a certificate in German");
        Check.Equal("Testiumpaste", SdeNames.Get(SdeNameKind.PlanetSchematic, 65, "Testium Paste"), "a schematic in German");
        Check.Equal("Spielerhandel", SdeNames.Get(SdeNameKind.AccountingEntryType, 1, "Player Trading"), "a journal entry type in German");

        // The stations' names, built: nothing ships them in any language but ESI's English.
        Check.Equal("Made-Up Prime I - Testwerke Übungswerk", SdeNames.Station(60000901, "x"), "a station at a planet, with its operation, in German");
        Check.Equal("Made-Up Prime IV (Prüfstand) - Testwerke", SdeNames.Station(60000903, "x"), "a station at a planet with a name of its own, in German");
        Check.Equal("Testium-Tor - Testwerke", SdeNames.Station(60000904, "x"), "a station at a star, in German");
        Check.Equal("Made-Up Prime I - Asteroidengürtel 1 - Practice Logistics", SdeNames.Station(60000905, "x"), "a station at a belt, in German");
        Check.Equal("same", SdeNames.Station(60000902, "same"), "a station whose German is its English: no row");

        // By an id of any kind of place, and by what ESI calls a thing.
        Check.Equal("Erfundene Weite", SdeNames.Location(10000901, "x"), "a location: a region");
        Check.Equal("Test Cluster", SdeNames.Location(20000901, "Test Cluster"), "a location: a constellation");
        Check.Equal("Testium-Tor", SdeNames.Location(30000902, "x"), "a location: a system");
        Check.Equal("Testium-Tor - Testwerke", SdeNames.Location(60000904, "x"), "a location: a station");
        Check.Equal("a structure", SdeNames.Location(1_000_000_000_001, "a structure"), "a location that is none of those");
        Check.Equal("Fakeium-Erz", SdeNames.ForEsiCategory("inventory_type", 34002, "x"), "ESI's inventory_type");
        Check.Equal("Testium-Tor", SdeNames.ForEsiCategory("solar_system", 30000902, "x"), "ESI's solar_system");
        Check.Equal("Erfundene Weite", SdeNames.ForEsiCategory("region", 10000901, "x"), "ESI's region");
        Check.Equal("Test Cluster", SdeNames.ForEsiCategory("constellation", 20000901, "Test Cluster"), "ESI's constellation");
        Check.Equal("Erfundene Föderation", SdeNames.ForEsiCategory("faction", 500901, "x"), "ESI's faction");
        Check.Equal("Testium-Tor - Testwerke", SdeNames.ForEsiCategory("station", 60000904, "x"), "ESI's station");
        Check.Equal("Testwerke", SdeNames.ForEsiCategory("corporation", 1000901, "x"), "ESI's corporation, an NPC one");
        Check.Equal("Agent Testermann", SdeNames.ForEsiCategory("character", 3000901, "x"), "ESI's character, an agent");
        Check.Equal("Some Alliance", SdeNames.ForEsiCategory("alliance", 99000001, "Some Alliance"), "ESI's alliance: as it is");

        // Whole maps, and searching them.
        Check.Equal(4, SdeNames.Map(SdeNameKind.Type).Count, "German type names");
        Check.Equal(4, SdeNames.Map(SdeNameKind.Station).Count, "German station names");
        Check.Equal("587001 687001", string.Join(' ', SdeNames.Find(SdeNameKind.Type, "SKIFF").Order()), "types found by their German");
        Check.Equal(0, SdeNames.Find(SdeNameKind.Type, "  ").Count, "a blank search");
        Check.Equal("34002", string.Join(' ', SdeNames.Named(SdeNameKind.Type, " fakeium-erz ")), "a type by its whole German name");
        Check.Equal(0, SdeNames.Named(SdeNameKind.Type, " ").Count, "a blank name");
        Check.That(SdeNames.Matches(SdeNameKind.Type, 34002, "Fakeium", "erz"), "a filter on the German");
        Check.That(SdeNames.Matches(SdeNameKind.Type, 34002, "Fakeium", "FAKE"), "a filter on the English");
        Check.That(!SdeNames.Matches(SdeNameKind.Type, 34001, "Testium", "zzz"), "a filter on neither");

        // Another language than the interface's: from the database, for the ids asked.
        await using (var db = await App.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            async Task In(string? lang, SdeNameKind kind, long[] ids, string expected, string what)
            {
                var got = await SdeNames.InLanguageAsync(db, lang, kind, ids);
                Check.Equal(expected, string.Join(" | ", got.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")), what);
            }
            await In("ru", SdeNameKind.Station, [60000901], "60000901=Выдуманный Прайм I - Учебный завод Испытательные заводы",
                "a station in Russian: the operation first");
            await In("fr", SdeNameKind.Station, [60000901, 60000902], "60000902=Made-Up Prime I - Lune 1 - Logistique d'entraînement",
                "stations in French: only the one that differs");
            await In("es", SdeNameKind.Station, [60000902], "60000902=Made-Up Prime I — Luna 1 — Practice Logistics", "a station in Spanish");
            await In("ja", SdeNameKind.Station, [60000901], "60000901=架空プライム I - Testing Works Practice Plant", "a station in Japanese");
            await In("zh-Hans", SdeNameKind.Type, [34001, 587001], "34001=测试矿", "types in Chinese");
            await In("ko", SdeNameKind.Group, [25], "25=연습 프리깃", "a group in Korean");
            await In(null, SdeNameKind.Type, [587001, 34001], "587001=Übungsskiff", "types in the interface language");
            await In("en", SdeNameKind.Type, [587001], "", "types in English: none to give");
            await In("ru", SdeNameKind.Type, [], "", "no ids");
        }

        Check.Equal(null, SdeNames.CodeFor(CultureInfo.GetCultureInfo("pt-BR")), "a language the SDE does not have");
        Check.Equal("de", SdeNames.CodeFor(CultureInfo.GetCultureInfo("de-AT")), "German of another region");

        // The signal another client's import sends.
        Check.That(SdeNames.TryApplySignal(SdeNames.ImportedSignal), "the import's own signal");
        Check.That(!SdeNames.TryApplySignal("""{"Kind":"other","Note":"sde-names"}"""), "another signal that mentions it");
        Check.That(!SdeNames.TryApplySignal("""["sde-names"]"""), "a signal that is not an object");
        Check.That(!SdeNames.TryApplySignal("""{"Kind":5,"Note":"sde-names"}"""), "a signal whose kind is not text");
        Check.That(!SdeNames.TryApplySignal("sde-names, but not JSON"), "a signal that is not JSON");
        Check.That(!SdeNames.TryApplySignal("""{"Kind":"something"}"""), "an unrelated signal");
        await SdeNames.EnsureLoadedAsync();
        Check.Equal("Übungsskiff", SdeNames.Type(587001, "Practice Skiff"), "a type in German, after a reload");
    }

    /// <summary>The descriptions in the interface language, through SdeTexts.</summary>
    private static async Task TextsAsync()
    {
        Check.Equal("Ein weiches graues erfundenes Metall.", await SdeTexts.GetAsync(SdeTextKind.TypeDescription, 34001, "A soft grey made-up metal."),
            "a type's description in German");
        Check.Equal("Ein weiches graues erfundenes Metall.", await SdeTexts.GetAsync(SdeTextKind.TypeDescription, 34001, "A soft grey made-up metal."),
            "a type's description in German, asked again");
        Check.Equal("Erz aus falschen Dingen.", await SdeTexts.GetAsync(SdeTextKind.TypeDescription, 34002, "Ore of fake things."),
            "a type's description by descriptionID, in German");
        Check.Equal("Unpublished.", await SdeTexts.GetAsync(SdeTextKind.TypeDescription, 587002, "Unpublished."),
            "an unpublished type's description: not kept, the English");
        Check.Equal("Rohe erfundene Mineralien.", await SdeTexts.GetAsync(SdeTextKind.MarketGroupDescription, 1857, "x"), "a market group's description");
        Check.Equal("Eine erfundene Föderation.", await SdeTexts.GetAsync(SdeTextKind.FactionDescription, 500901, "x"), "a faction's description");
        Check.Equal("A collective for tests.", await SdeTexts.GetAsync(SdeTextKind.FactionDescription, 500902, "A collective for tests."),
            "a faction described only in Korean: the English");
        Check.Equal("Sie testen alles.", await SdeTexts.GetAsync(SdeTextKind.NpcCorporationDescription, 1000901, "x"), "an NPC corporation's description");
        Check.Equal("Wissen, wie man testet.", await SdeTexts.GetAsync(SdeTextKind.CertificateDescription, 101, "x"), "a certificate's description");
        Check.Equal("Feuert Platzpatronen.", await SdeTexts.GetAsync(SdeTextKind.FighterAbilityTooltip, 1, "x"), "a fighter ability's tooltip");
        Check.Equal("{name1} handelte mit {name2}", await SdeTexts.GetAsync(SdeTextKind.AccountingEntryJournalMessage, 1, "x"), "a journal line");
        using (var cancelled = new CancellationTokenSource())
        {
            await cancelled.CancelAsync();
            Check.Equal("People who test.", await SdeTexts.GetAsync(SdeTextKind.RaceDescription, 1, "People who test.", cancelled.Token),
                "a description asked for with the screen gone: the English");
        }
        Check.Equal("Leute, die testen.", await SdeTexts.GetAsync(SdeTextKind.RaceDescription, 1, "People who test."), "a race's description");
    }

    // ── The second import, over the first ─────────────────────────────────────────────────────

    private async Task SecondImportAsync()
    {
        Check.Where = "second import";
        var before = await CountsAsync();
        var changed = Volatile.Read(ref _namesChanged);

        served.Build = FakeSde.Build + 1;
        served.Zip = FakeSde.Zip(FakeSde.FlatWithOddities());
        served.StationNames = new Dictionary<long, string>(FakeSde.StationNames())
        {
            [60000904] = "Testium Gate (renamed by ESI)",
        };
        served.StationNames.Remove(60000905);

        var (status, _) = await ClickAsync("the second import");
        var after = await CountsAsync();
        // The same, but for four names more: ESI's English for one station is not the name built
        // now, so the languages whose name is the one built differ from it, and are stored.
        foreach (var (table, rows) in before)
            Check.Equal(table == "SdeNames" ? rows + 4 : rows, after.GetValueOrDefault(table, -1), $"{table} rows, imported again");

        // Three tables that kept nothing, a file whose keys repeat, a star with no row: five to look at.
        Check.Equal(await NamesLineAsync(string.Format(SettingsText.SdeImportCompleteWarnings, 5)), status, "the screen's result");
        Check.Equal($"SDE {FakeSde.Build + 1}", _vm.SdeShortText, "the title bar's SDE, after a newer build");

        await using var db = await _dbs.CreateDbContextAsync();
        Check.Equal($"{FakeSde.Build + 1}", string.Join(' ', await db.SdeBuildInfos.AsNoTracking().Select(b => b.BuildNumber).ToListAsync()),
            "SdeBuildInfos: the one row, the newer build");
        Check.Equal("Made-Up Prime I - Asteroid Belt 1 - Practice Logistics",
            (await db.SdeStations.AsNoTracking().SingleAsync(s => s.StationId == 60000905)).Name, "a station ESI gave no name: the name built");
        Check.Equal("Testium Gate (renamed by ESI)", (await db.SdeStations.AsNoTracking().SingleAsync(s => s.StationId == 60000904)).Name,
            "a station ESI names otherwise: ESI's");
        Check.Equal(0L, await ScalarAsync(db, """SELECT COUNT(*) FROM "SdeEmptyFile" """), "an empty file's table");
        Check.Equal(0L, await ScalarAsync(db, """SELECT COUNT(*) FROM "SdeListFile" """), "a list file's table");
        Check.Equal(0L, await ScalarAsync(db, """SELECT COUNT(*) FROM "SdeDupKeys" """), "a file with a repeated key: nothing kept, not half");
        Check.Equal(0L, await ScalarAsync(db, """SELECT COUNT(*) FROM "SdeCelestials" WHERE "ItemId" = 40000999"""), "a star of no type");

        var log = await LogAsync();
        var stations = log.FirstOrDefault(e => e.Context == "Station names");
        Check.That(stations is { Severity: (int)LogSeverity.Warning } && stations.Message.Contains("3 of 5 match", StringComparison.Ordinal),
            $"the station names' warning: {stations?.Message}");
        Check.That(stations?.InnerMessage?.Contains("60000904: built \"Testium Gate - Testing Works\", ESI has \"Testium Gate (renamed by ESI)\"",
            StringComparison.Ordinal) == true, $"the station names' warning names the one that differs: {stations?.InnerMessage}");
        Check.That(stations?.InnerMessage?.Contains("ESI gave no English name for 1", StringComparison.Ordinal) == true,
            "the station names' warning counts the one ESI did not name");
        var warnings = log.Where(e => e.Context == "Verification" && e.Severity == (int)LogSeverity.Warning).Select(e => e.Message).ToList();
        Check.That(warnings.Any(w => w.StartsWith("dupKeys.yaml: not kept in full", StringComparison.Ordinal)), "no warning that dupKeys.yaml was not kept");
        Check.That(warnings.Any(w => w.StartsWith("mapStars.yaml: 1 record(s) have no row in SdeCelestials", StringComparison.Ordinal)),
            "no warning about the star with no row");

        // What the screens show comes from what was just imported.
        await SdeNames.EnsureLoadedAsync();
        Check.That(Volatile.Read(ref _namesChanged) > changed, "the names were not loaded again after the import");
        Check.Equal("Testium-Tor - Testwerke", SdeNames.Station(60000904, "x"), "a station in German, after the second import");

        served.StationNames = FakeSde.StationNames();
    }

    // ── An archive the app cannot use ─────────────────────────────────────────────────────────

    private async Task MissingFilesAsync()
    {
        Check.Where = "missing files";
        var before = await FingerprintAsync();
        var files = FakeSde.Flat();
        files.Remove("metaGroups.yaml");
        files.Remove("mapRegions.yaml");
        served.Zip = FakeSde.Zip(files);

        var (_, error, _) = await ImportAsync();
        var refused = error as SdeCompatibilityException;
        Check.That(refused is not null, $"an archive missing required files: {error?.GetType().Name ?? "imported"}");
        Check.Equal($"metaGroups.yaml | {string.Format(SettingsText.SdeUniverseDataFile, "mapRegions.yaml")}",
            string.Join(" | ", refused?.MissingFiles ?? []), "the files it names");
        Same(before, await FingerprintAsync(), "the SDE after a refused archive");

        var (status, _) = await ClickAsync("an import of an archive missing files");
        Check.Equal(string.Format(SettingsText.SdeUpdateRequired, refused?.Message), status, "the screen's result");
        Check.Equal(0.0, _vm.Fraction, "the progress bar after a refused archive");
        Same(before, await FingerprintAsync(), "the SDE after a refused archive, from the screen");
        Check.That(!File.Exists(TempZip), "a refused archive left its download in the temp folder");
    }

    // ── A file that fails part-way ────────────────────────────────────────────────────────────

    private async Task MalformedFileAsync()
    {
        Check.Where = "malformed file";
        var before = await FingerprintAsync();
        served.Build = FakeSde.Build + 2;
        var files = FakeSde.Flat();
        files["metaGroups.yaml"] = files["metaGroups.yaml"].Replace("iconID: 21", "iconID: twenty-one", StringComparison.Ordinal);
        served.Zip = FakeSde.Zip(files);

        var (status, shown) = await ClickAsync("an import with a malformed file");
        Check.That(status.StartsWith(Before(SettingsText.SdeImportError), StringComparison.Ordinal), $"the screen's result: '{status}'");
        Check.That(shown.Any(s => s.StartsWith(SettingsText.ImportStageRestoring, StringComparison.Ordinal)), "the screen never said it was putting the SDE back");
        Check.That(shown.Any(s => s.StartsWith(SettingsText.ImportStageNpcCorporations, StringComparison.Ordinal)),
            "the import did not get as far as the stages before the malformed file");
        Same(before, await FingerprintAsync(), "the SDE after a malformed file");
        Check.Equal($"SDE {FakeSde.Build + 1}", _vm.SdeShortText, "the title bar's SDE after a failed import");
        Check.That(!File.Exists(AppConfig.GetDbPath() + ".sdebak"), "a failed import left its undo copy beside the database");
    }

    // ── A cancel part-way ─────────────────────────────────────────────────────────────────────

    private async Task CancelledAsync()
    {
        Check.Where = "cancelled";
        var before = await FingerprintAsync();
        served.Zip = FakeSde.Zip(FakeSde.Flat());

        var (_, error, lines) = await ImportAsync((p, cts) =>
        {
            if (p.Stage == SettingsText.ImportStageCertificates) cts.Cancel();
        });
        Check.That(error is OperationCanceledException, $"a cancelled import: {error?.GetType().Name ?? "completed"}");
        Check.That(lines.Any(l => l.Stage == SettingsText.ImportStageRestoring), "a cancelled import did not put the SDE back");
        Same(before, await FingerprintAsync(), "the SDE after a cancel");
    }

    // ── A table the import would empty ────────────────────────────────────────────────────────

    private async Task LostTableAsync()
    {
        Check.Where = "lost table";
        var before = await FingerprintAsync();
        var files = FakeSde.Flat();
        files.Remove("races.yaml");     // optional: the archive passes, and the table comes back empty
        served.Zip = FakeSde.Zip(files);

        var (_, error, lines) = await ImportAsync();
        var lost = error as ImportVerificationException;
        Check.That(lost is not null, $"an import that empties a table: {error?.GetType().Name ?? "committed"}");
        Check.Equal("SDE", lost?.Dataset, "the dataset it names");
        Check.Equal("SdeRaces: held 2 row(s) before this import and holds none now.", string.Join(" | ", lost?.LostTables ?? []), "the tables it names");
        Check.That(lines.Any(l => l.Detail.Contains("races.yaml", StringComparison.Ordinal) && l.Stage == SettingsText.ImportStagePreparing),
            "the missing optional file was not mentioned");
        Same(before, await FingerprintAsync(), "the SDE after the verification refused it");

        var (status, _) = await ClickAsync("an import that empties a table");
        Check.Equal(string.Format(SettingsText.SdeImportRolledBack, lost?.Message), status, "the screen's result");
        Same(before, await FingerprintAsync(), "the SDE after the verification refused it, from the screen");
        Check.That((await LogAsync()).Any(e => e.Context == "Verification" && e.Severity == (int)LogSeverity.Error
                                             && e.Message.StartsWith("SdeRaces:", StringComparison.Ordinal)),
            "the error log has no line for the table lost");
    }

    // ── A write that meets the database locked ────────────────────────────────────────────────

    private async Task LockedDatabaseAsync()
    {
        Check.Where = "locked database";
        served.Zip = FakeSde.Zip(FakeSde.Flat());

        // Something else holds SQLite's one write lock from just before the races are written until
        // the import says it is waiting — past the thirty seconds every connection waits for it.
        var waiting = string.Format(SettingsText.ImportWaitingForDatabase, 1);
        using var holder = new WriteLock(AppConfig.GetDbPath());
        using var safety = new Timer(_ => holder.Release(), null, TimeSpan.FromSeconds(120), Timeout.InfiniteTimeSpan);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan? heldFor = null;
        var (warnings, error, lines) = await ImportAsync((p, _) =>
        {
            if (p.Stage == SettingsText.ImportStageRaces && p.Detail == SettingsText.ImportParsing && !holder.Taken)
            {
                holder.Take();
                clock.Restart();
            }
            else if (p.Detail == waiting && holder.Held)
            {
                heldFor = clock.Elapsed;
                holder.Release();
            }
        });

        Check.That(holder.Taken, "the check never took the lock: the races stage did not report");
        Check.That(error is null, $"an import that met a locked database failed: {error?.GetType().Name}: {error?.Message}");
        Check.That(lines.Any(l => l.Stage == SettingsText.ImportStageRaces && l.Detail == waiting),
            "the import never said it was waiting for the database, at the stage that met it");
        Check.That(heldFor is { TotalSeconds: >= 20 }, $"it waited {heldFor?.TotalSeconds:0} s for the lock before saying so, not SQLite's thirty");
        Check.That(warnings?.Any(w => w.StartsWith("Waited for the database 1 time(s)", StringComparison.Ordinal)) == true,
            $"the import's warnings do not say it waited: {string.Join(" / ", warnings ?? [])}");
        var after = await CountsAsync();
        foreach (var (table, rows) in FakeSde.Expected)
            Check.Equal(rows, after.GetValueOrDefault(table, -1), $"{table} rows, after the wait");
        await using var db = await _dbs.CreateDbContextAsync();
        Check.Equal(FakeSde.Build + 2, (await db.SdeBuildInfos.AsNoTracking().SingleAsync()).BuildNumber, "the build, once an import goes through again");
        Check.Note($"held the write lock {heldFor?.TotalSeconds:0.0} s");
    }

    // ── The old nested SDE ────────────────────────────────────────────────────────────────────

    private async Task NestedFormatAsync()
    {
        Check.Where = "nested format";

        // Onto empty tables: the old format has no planet resources, no station services and the
        // rest, so over a full SDE the verification would rightly refuse it.
        await using (var db = await _dbs.CreateDbContextAsync())
        {
            var conn = db.Database.GetDbConnection();
            await conn.OpenAsync();
            var tables = new List<string>();
            await using (var list = conn.CreateCommand())
            {
                list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE 'Sde%' AND name <> 'SdeBuildInfos'";
                await using var r = await list.ExecuteReaderAsync();
                while (await r.ReadAsync()) tables.Add(r.GetString(0));
            }
            foreach (var table in tables.Where(t => t.All(char.IsLetterOrDigit)))
            {
                await using var delete = conn.CreateCommand();
                delete.CommandText = "DELETE FROM \"" + table + "\"";
                await delete.ExecuteNonQueryAsync();
            }
        }

        served.Build = FakeSde.Build + 3;
        served.Zip = FakeSde.Zip(FakeSde.Nested());
        var (warnings, error, lines) = await ImportAsync();
        if (!Check.That(error is null, $"the nested SDE did not import: {error?.GetType().Name}: {error?.Message}")) return;

        Check.That(lines.Any(l => l.Detail == string.Format(SettingsText.SdeNestedFormat, "sde/fsd/")), "the import never said the SDE is the nested format");
        Check.That(lines.Any(l => l.Detail == string.Format(SettingsText.SdeFoundUniverse, 2, 3, 4)), "the universe folders found");
        Check.That(lines.Any(l => l.Detail.Contains("npcStations.yaml", StringComparison.Ordinal)), "the optional files missing were not listed");

        var counts = await CountsAsync();
        Check.Equal("2 2 3 2 5 2 2 0 0",
            string.Join(' ', new[] { "SdeRegions", "SdeConstellations", "SdeSolarSystems", "SdeStargates", "SdeCelestials", "SdeStations",
                                     "SdeDogmaAttributeCategories", "SdePlanetResources", "SdeStationServices" }
                .Select(t => counts.GetValueOrDefault(t, -1))),
            "regions, constellations, systems, gates, celestials, stations, attribute categories, planet resources, services");
        Check.Equal(FakeSde.Expected["SdeTypes"], counts.GetValueOrDefault("SdeTypes"), "types, from under fsd/");

        await using (var db = await _dbs.CreateDbContextAsync())
        {
            var regions = await db.SdeRegions.AsNoTracking().OrderBy(r => r.RegionId).Select(r => $"{r.RegionId}:{r.Name}:{r.IsWormhole}:{r.FactionId}").ToListAsync();
            Check.Equal("10000901:MadeUpReach:False:500901 11000901:UnmappedHollow:True:", string.Join(' ', regions), "regions, named by their folders");
            var prime = await db.SdeSolarSystems.AsNoTracking().SingleAsync(s => s.SolarSystemId == 30000901);
            Check.Equal("MadeUpPrime 20000901 10000901 0.85", string.Create(CultureInfo.InvariantCulture, $"{prime.Name} {prime.ConstellationId} {prime.RegionId} {prime.Security}"),
                "a system, from its folder and file");
            Check.That((await db.SdeSolarSystems.AsNoTracking().SingleAsync(s => s.SolarSystemId == 31000901)).IsWormhole, "a system under wormhole/");
            var bodies = await db.SdeCelestials.AsNoTracking().OrderBy(c => c.ItemId).Select(c => $"{c.ItemId}:{c.Kind}:{c.Name}").ToListAsync();
            Check.Equal("40000910:0:MadeUpPrime I | 40000911:1:MadeUpPrime I - Moon 1 | 40000920:3:MadeUpPrime I - Asteroid Belt 1 | 50000901:2:Stargate | 50000902:2:Stargate",
                string.Join(" | ", bodies), "celestials, from the systems' own files");
            Check.Equal(50000902, (await db.SdeStargates.AsNoTracking().SingleAsync(g => g.StargateId == 50000901)).DestinationStargateId, "a stargate's destination");
            var station = await db.SdeStations.AsNoTracking().SingleAsync(s => s.StationId == 60000904);
            Check.Equal("TestiumGate - Practice Logistics 10000901 -0.25", string.Create(CultureInfo.InvariantCulture, $"{station.Name} {station.RegionId} {station.Security}"),
                "a station from the old list, with its name");
            var categories = await db.SdeDogmaAttributeCategories.AsNoTracking().OrderBy(c => c.CategoryId).Select(c => $"{c.CategoryId}:{c.Name}").ToListAsync();
            Check.Equal("1:Fitting 7:Structure", string.Join(' ', categories), "attribute categories from the old list: one id named twice kept once, one with none left out");
            Check.Equal(FakeSde.Build + 3, (await db.SdeBuildInfos.AsNoTracking().SingleAsync()).BuildNumber, "the build");
        }
        var log = await LogAsync();
        Check.That(log.Any(e => e.Context == "Station names" && e.Severity == (int)LogSeverity.Warning
                             && e.Message.Contains("0 of 2 match", StringComparison.Ordinal)
                             && e.InnerMessage?.Contains("2 could not be built", StringComparison.Ordinal) == true),
            "the old stations, which say nothing of what they orbit, are not reported as names it could not build");
        Check.That(warnings is not null, "no warnings list");

        // And the flat SDE over it again, from the screen: everything back.
        Check.Where = "flat over nested";
        served.Build = FakeSde.Build + 4;
        served.Zip = FakeSde.Zip(FakeSde.Flat());
        var (status, _) = await ClickAsync("the flat SDE over the nested one");
        Check.That(status.StartsWith(Before(SettingsText.SdeImportCompleteWarnings), StringComparison.Ordinal), $"the screen's result: '{status}'");
        var again = await CountsAsync();
        foreach (var (table, rows) in FakeSde.Expected)
            Check.Equal(rows, again.GetValueOrDefault(table, -1), $"{table} rows");
    }

    // ── An update that applies itself ─────────────────────────────────────────────────────────

    private async Task AutomaticAsync()
    {
        Check.Where = "automatic";
        var auto = App.Services.GetRequiredService<SdeAutoUpdateService>();
        await auto.StopAsync();     // the app's own look, every minute, would get there first
        _logMark = await LastLogIdAsync();
        var now = DateTimeOffset.UtcNow;

        async Task<int> StoredAsync()
        {
            await using var db = await _dbs.CreateDbContextAsync();
            return (await db.SdeBuildInfos.AsNoTracking().SingleAsync()).BuildNumber;
        }
        int Downloads() => web.Seen.Count(s => s.Route == ZipRoute);
        Task LookAsync() => Dispatcher.UIThread.InvokeAsync(_vm.CheckLatestAsync);
        async Task<bool> SoonAsync(Func<bool> so)
        {
            for (var i = 0; i < 50; i++)
            {
                if (await Dispatcher.UIThread.InvokeAsync(so)) return true;
                await Task.Delay(100);
            }
            return false;
        }

        // Off, a newer build is offered and nothing imports it.
        served.Build = FakeSde.Build + 5;
        await LookAsync();
        Check.That(_vm.UpdateAvailable && !_vm.SdeUpToDate, "a newer build is not offered");
        Check.That(!await auto.PassAsync(now, CancellationToken.None), "it imported by itself with the setting off");
        Check.Equal(FakeSde.Build + 4, await StoredAsync(), "the build, with the setting off");

        // On, it is not offered, and the next look imports it.
        await Dispatcher.UIThread.InvokeAsync(() => _vm.AutoApply = true);
        Check.That(!_vm.UpdateAvailable, "an update that will apply itself is still offered");
        Check.That(await SoonAsync(() => _vm.AutoApply && !_vm.UpdateAvailable), "the setting did not stay on");
        await Task.Delay(300);      // the setting is written off the calling thread
        Check.That(await auto.PassAsync(now, CancellationToken.None), "the update did not apply itself");
        Check.Equal(FakeSde.Build + 5, await StoredAsync(), "the build that applied itself");
        Check.That(await SoonAsync(() => _vm.SdeUpToDate && !_vm.IsUpdating && _vm.SdeShortText == $"SDE {FakeSde.Build + 5}"),
            $"the title bar after an import it did not start: '{_vm.SdeShortText}', updating {_vm.IsUpdating}, up to date {_vm.SdeUpToDate}");
        Check.That(!await auto.PassAsync(now.AddMinutes(61), CancellationToken.None), "it imported a build it already has");

        // One that fails: said once, and not downloaded again every minute.
        served.Build = FakeSde.Build + 6;
        served.Zip = FakeSde.Zip(new Dictionary<string, string> { ["types.yaml"] = "" });
        await LogAsync();
        var before = Downloads();
        var at = now.AddMinutes(125);
        Check.That(!await auto.PassAsync(at, CancellationToken.None), "an SDE missing its files counted as imported");
        Check.Equal(1, Downloads() - before, "downloads, for one try");
        await auto.PassAsync(at.AddMinutes(59), CancellationToken.None);
        Check.Equal(1, Downloads() - before, "downloads, before the hour is up");
        await auto.PassAsync(at.AddMinutes(60), CancellationToken.None);
        Check.Equal(2, Downloads() - before, "downloads, an hour after the first failure");
        await auto.PassAsync(at.AddMinutes(179), CancellationToken.None);
        Check.Equal(2, Downloads() - before, "downloads, before two more hours are up");
        Check.That((await LogAsync()).Count(e => e.Context.StartsWith("importing by itself", StringComparison.Ordinal)) == 2, "the failures are not in the error log");
        Check.Equal(FakeSde.Build + 5, await StoredAsync(), "the build, after failures");

        // Off again: offered again. Refilled after an upgrade all the same.
        await LookAsync();
        await Dispatcher.UIThread.InvokeAsync(() => _vm.AutoApply = false);
        Check.That(_vm.UpdateAvailable, "switched off, the update is not offered again");
        await Task.Delay(300);
        served.Zip = FakeSde.Zip(FakeSde.Flat());
        var worker = ActivatorUtilities.CreateInstance<SdeAutoUpdateService>(App.Services);
        worker.Start(sdeGrew: true);
        await worker.StopAsync();
        Check.That(await worker.PassAsync(now, CancellationToken.None), "an upgrade's new columns were not refilled with the setting off");
        Check.Equal(FakeSde.Build + 6, await StoredAsync(), "the build, refilled after an upgrade");
        Check.That(!await worker.PassAsync(now.AddMinutes(61), CancellationToken.None), "it refilled them twice");

        // While one runs that the screen did not start, it says so, offers nothing and lets nobody start another.
        served.Build = FakeSde.Build + 7;
        await LookAsync();
        // Not at once: until the screen has read that the last import ended, it still counts as running.
        Check.That(await SoonAsync(() => _vm.UpdateAvailable), "the build after that is not offered");
        var looked = false;
        Exception? second = null;
        var (_, error, _) = await ImportAsync((_, _) =>
        {
            if (looked) return;
            looked = true;
            Check.That(SoonAsync(() => _vm.IsUpdatingElsewhere && !_vm.UpdateAvailable && !_vm.SdeUpToDate).GetAwaiter().GetResult(),
                "the screen does not say that an import it did not start is running");
            Check.That(!((System.Windows.Input.ICommand)_vm.RefreshSdeCommand).CanExecute(null), "Update SDE can be pressed while an import runs");
            try { _sde.ImportAsync(new InStep(_ => { }), CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex) { second = ex; }
        });
        Check.That(error is null, $"the import that was looked at failed: {error?.Message}");
        Check.That(second is SdeImportRunningException, $"a second import at the same time: {second?.GetType().Name ?? "ran"}");
        Check.That(await SoonAsync(() => _vm.SdeUpToDate && !_vm.IsUpdating), "the screen still says an import is running after it ended");
    }

    private async Task<int> LastLogIdAsync()
    {
        await using var db = await _dbs.CreateDbContextAsync();
        return await db.AppErrors.AsNoTracking().MaxAsync(e => (int?)e.Id) ?? 0;
    }

    // ── Driving the import ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// "Update SDE" on the Settings screen, as a click runs it — on the UI thread — and its result
    /// once it is done, with every status it showed on the way.
    /// </summary>
    private async Task<(string Status, List<string> Shown)> ClickAsync(string what)
    {
        int mark;
        lock (_status) mark = _status.Count;
        await Dispatcher.UIThread.InvokeAsync(() => _vm.RefreshSdeCommand.Execute().Subscribe(_ => { }, _ => { }));

        var until = DateTime.UtcNow.AddSeconds(240);
        while (true)
        {
            int count;
            lock (_status) count = _status.Count;
            if (count > mark && !_vm.IsBusy) break;
            if (DateTime.UtcNow > until) { Check.Fail($"{what}: still running after 240 s"); break; }
            await Task.Delay(100);
        }
        // The last of the progress lines and the result reach the screen through the dispatcher.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        lock (_status) return (_vm.StatusText, _status.Skip(mark).ToList());
    }

    /// <summary>The import service run directly, with a progress callback that runs in step with it.</summary>
    private async Task<(IReadOnlyList<string>? Warnings, Exception? Error, List<SdeImportProgress> Lines)> ImportAsync(
        Action<SdeImportProgress, CancellationTokenSource>? onLine = null)
    {
        var lines = new List<SdeImportProgress>();
        using var cts = new CancellationTokenSource();
        var progress = new InStep(p =>
        {
            lock (lines) lines.Add(p);
            onLine?.Invoke(p, cts);
        });
        try
        {
            var warnings = await Task.Run(() => _sde.ImportAsync(progress, cts.Token));
            return (warnings, null, lines);
        }
        catch (Exception ex)
        {
            return (null, ex, lines);
        }
    }

    private sealed class InStep(Action<SdeImportProgress> report) : IProgress<SdeImportProgress>
    {
        public void Report(SdeImportProgress value) => report(value);
    }

    /// <summary>SQLite's write lock, held by a connection of the check's own.</summary>
    private sealed class WriteLock(string path) : IDisposable
    {
        private readonly Lock _gate = new();
        private SqliteConnection? _conn;

        public bool Taken { get; private set; }
        public bool Held { get { lock (_gate) return _conn is not null; } }

        public void Take()
        {
            lock (_gate)
            {
                Taken = true;
                _conn = new SqliteConnection($"Data Source={path};Pooling=False");
                _conn.Open();
                using var begin = _conn.CreateCommand();
                begin.CommandText = "BEGIN IMMEDIATE";
                begin.ExecuteNonQuery();
            }
        }

        public void Release()
        {
            lock (_gate)
            {
                if (_conn is null) return;
                using (var rollback = _conn.CreateCommand())
                {
                    rollback.CommandText = "ROLLBACK";
                    rollback.ExecuteNonQuery();
                }
                _conn.Dispose();
                _conn = null;
            }
        }

        public void Dispose() => Release();
    }

    // ── Reading back ──────────────────────────────────────────────────────────────────────────

    private static string TempZip => Path.Combine(Path.GetTempPath(), "eve-sde.zip");

    /// <summary>A format string's text before its first argument.</summary>
    private static string Before(string format) => format[..format.IndexOf('{', StringComparison.Ordinal)];

    /// <summary>The screen's result as it should read: the outcome, and a line of the names each language brought.</summary>
    private async Task<string> NamesLineAsync(string outcome)
    {
        await using var db = await _dbs.CreateDbContextAsync();
        var byLang = await db.SdeNames.AsNoTracking().GroupBy(n => n.Lang).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);
        var list = string.Join(CommonText.ListSeparator, SdeNames.OtherLanguages.Select(code =>
            $"{Languages.ForSdeCode(code)?.LocalName ?? CultureInfo.GetCultureInfo(code).NativeName} {byLang.GetValueOrDefault(code):N0}"));
        return outcome + "\n" + string.Format(SettingsText.SdeImportNamesByLanguage, list);
    }

    private async Task<Dictionary<string, long>> CountsAsync()
    {
        await using var db = await _dbs.CreateDbContextAsync();
        return await BulkImport.CountAsync(db, FakeSde.Expected.Keys, CancellationToken.None);
    }

    /// <summary>Two fingerprints the same, or the lines that differ.</summary>
    private static void Same(string expected, string actual, string what)
    {
        var was = expected.Split('\n');
        var now = actual.Split('\n');
        var gone  = was.Except(now).Take(5).ToList();
        var added = now.Except(was).Take(5).ToList();
        Check.That(expected == actual, $"{what}: changed; was [{string.Join(" / ", gone)}], now [{string.Join(" / ", added)}]");
    }

    /// <summary>The counts and a value from several stages: what must come back exactly after a failed import.</summary>
    private async Task<string> FingerprintAsync()
    {
        var counts = await CountsAsync();
        await using var db = await _dbs.CreateDbContextAsync();
        var parts = counts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}").ToList();
        parts.AddRange(await db.SdeBlueprintMaterials.AsNoTracking().OrderBy(m => m.TypeId).ThenBy(m => m.Activity).ThenBy(m => m.MaterialTypeId)
            .Select(m => $"{m.TypeId}/{m.Activity}/{m.MaterialTypeId}x{m.Quantity}").ToListAsync());
        parts.AddRange(await db.SdeStations.AsNoTracking().OrderBy(s => s.StationId).Select(s => $"{s.StationId}:{s.Name}").ToListAsync());
        parts.AddRange(await db.SdeRaces.AsNoTracking().OrderBy(r => r.RaceId).Select(r => $"{r.RaceId}:{r.Name}").ToListAsync());
        parts.AddRange(await db.SdeMetaGroups.AsNoTracking().OrderBy(m => m.MetaGroupId).Select(m => $"{m.MetaGroupId}:{m.Name}:{m.IconId}").ToListAsync());
        parts.AddRange(await db.SdeNames.AsNoTracking().Where(n => n.Kind == SdeNameKind.Station).OrderBy(n => n.Id).ThenBy(n => n.Lang)
            .Select(n => $"{n.Id}/{n.Lang}:{n.Name}").ToListAsync());
        parts.AddRange(await db.SdeBuildInfos.AsNoTracking().Select(b => $"build {b.BuildNumber}").ToListAsync());
        parts.Add($"{await ScalarAsync(db, """SELECT "Masteries" FROM "SdeTypes" WHERE "TypeId" = 587001""")}");
        return string.Join('\n', parts);
    }

    /// <summary>The import's lines in the error log since the last look, once the log has written them.</summary>
    private async Task<List<AppErrorEntry>> LogAsync()
    {
        await Task.Delay(1500);     // the import logs without waiting for the write
        await using var db = await _dbs.CreateDbContextAsync();
        var rows = await db.AppErrors.AsNoTracking().Where(e => e.Id > _logMark && e.Source == "SdeImport").OrderBy(e => e.Id).ToListAsync();
        _logMark = Math.Max(_logMark, await db.AppErrors.AsNoTracking().MaxAsync(e => (int?)e.Id) ?? 0);
        return rows;
    }

    private static async Task<object?> ScalarAsync(AppDbContext db, string sql)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var value = await cmd.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }
}
