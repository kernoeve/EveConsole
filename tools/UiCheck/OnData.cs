using System.Diagnostics;
using EveConsole.Api;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  On data: the made-up pilots signed in, and the database filled the way a real install's is.
//
//  The made-up world of tools/FakeEsi (two systems, a corporation in an alliance, Pilot Alpha with
//  a bit of everything, Pilot Bravo with less, Pilot Charlie whose sign-in was revoked) is put in
//  as Settings would: the map and types as an SDE import leaves them, a row per sign-in, the
//  tokens handed to the ESI client. Then nothing is called directly: the app's own polling asks
//  the fake ESI for everything, on its own schedule, and this waits until every endpoint has been
//  answered once for every owner (EsiCallRecords) and the mail bodies that follow the headers
//  are in. The use pass (Use.cs) then works on what the app stored.
// ─────────────────────────────────────────────────────────────────────────────

static class OnData
{
    public static FakeWorld World = null!;
    public static FakeWeb Web = null!;

    /// <summary>Endpoints Bravo's narrower sign-in does not cover, so never polled for them.</summary>
    private static readonly string[] BravoGated = ["char.location", "char.ship"];

    public static async Task<bool> SignInAsync()
    {
        Check.Where = "sign-in";
        Console.WriteLine();
        var clock = Stopwatch.StartNew();
        await AppLog.MarkAsync();

        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            await FakeSeed.MapAsync(db);
            await MoreSdeAsync(db);
            await FakeSeed.OwnersAsync(db, World);
        }
        FakeSeed.Register(Ui.Services.GetRequiredService<EsiClient>(), World);

        // What the made-up world gets wrong on purpose, and the app rightly logs.
        AppLog.ByDesign.Add(("Pilot Charlie's revoked sign-in", e =>
            (e.Source == "EsiAuth" && e.Context.Contains(World.Charlie.CharacterName, StringComparison.Ordinal))
            || (e.Source == "EsiPollingService" && e.Context.EndsWith($":{FakeWorld.CharlieId}", StringComparison.Ordinal) && e.Message.Contains("401", StringComparison.Ordinal))));
        AppLog.ByDesign.Add(("medals the sign-ins have no scope for (403)", e =>
            e.Source == "EsiPollingService" && e.Context.Contains("medals", StringComparison.Ordinal) && e.Message.Contains("403", StringComparison.Ordinal)));
        // Costing every recipe (a changed hauling rate starts it) once an industry park is set up: this
        // world has none of the game's market groups, and its component and gadgets are in no category a rig covers.
        AppLog.ByDesign.Add(("market groups and an item category the made-up game data lacks", e =>
            e.Source == "BuildCostService"
            && ((e.Context == "batch groups" && e.Message.Contains("matched nothing", StringComparison.Ordinal))
                || (new[] { FakeWorld.Part, Use.GadgetI, Use.GadgetII }.Any(made => e.Context == $"chain cost for type {made}") && e.Message.Contains("unrecognized type", StringComparison.Ordinal)))));

        // The app's own lists of owners, read again from the database as a restart reads them: a
        // sign-in in Settings adds to them itself, and there is no sign-in here to do it.
        var owners = Ui.Vm.CharacterVm;
        owners.Characters.Clear(); owners.CharacterListItems.Clear();
        owners.Corporations.Clear(); owners.CorpListItems.Clear();
        var load = typeof(EveConsole.ViewModels.CharacterViewModel).GetMethod("LoadFromDatabaseAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        if (!Check.That(load is not null, "CharacterViewModel.LoadFromDatabaseAsync is gone: say here how to read the owners again")) return false;
        await Ui.Wait((Task)load!.Invoke(owners, null)!, "reading the owners again");
        var characters = owners.Characters;
        if (!await Ui.Expect(() => characters.Any(c => c.Id == FakeWorld.AlphaId) && characters.Any(c => c.Id == FakeWorld.BravoId)
                                   && Ui.Vm.CharacterVm.Corporations.Any(c => c.Id == FakeWorld.CorpId),
                             "the signed-in pilots and corporation did not reach the app's lists", 20))
            return false;
        Console.WriteLine($"signed in    Pilot Alpha, Pilot Bravo, Pilot Charlie (revoked), {World.Corp.Name}");

        // Every endpoint answered once, for every owner it applies to.
        var polling  = Ui.Services.GetRequiredService<EsiPollingService>();
        var charKeys = polling.CharacterEndpointInfos.Select(e => e.Key).ToList();
        var corpKeys = polling.CorpEndpointInfos.Select(e => e.Key).ToList();
        var expected = charKeys.Select(k => (FakeWorld.AlphaId, "character", k))
            .Concat(charKeys.Except(BravoGated).Select(k => (FakeWorld.BravoId, "character", k)))
            .Concat(corpKeys.Select(k => ((long)FakeWorld.CorpId, "corporation", k)))
            .ToHashSet();
        HashSet<(long, string, string)> have = [];
        var alphaMail = World.Alpha.Mail.Count;
        var bodies = 0;
        var until = DateTime.UtcNow.AddSeconds(180);
        while (DateTime.UtcNow < until)
        {
            await using (var db = await Ui.Db.CreateDbContextAsync())
            {
                have = [.. (await db.EsiCallRecords.AsNoTracking().Select(r => new { r.OwnerId, r.OwnerType, r.Endpoint }).ToListAsync())
                    .Select(r => (r.OwnerId, r.OwnerType, r.Endpoint))];
                bodies = await db.EsiMailBodies.CountAsync(b => db.EsiMailHeaders.Any(h => h.CharacterId == FakeWorld.AlphaId && h.MailId == b.MailId));
            }
            if (expected.IsSubsetOf(have) && bodies == alphaMail) break;
            await Ui.Settle(500);
        }
        if (!Check.That(expected.IsSubsetOf(have), "not every endpoint was polled within 180 s of signing in"))
            foreach (var missing in expected.Except(have).OrderBy(e => e.Item3).Take(20))
                Check.Note($"never polled: {missing.Item3} for {missing.Item1}");
        Check.Equal(alphaMail, bodies, "Pilot Alpha's mail bodies fetched after the headers");
        Console.WriteLine($"first pass   {clock.Elapsed.TotalSeconds:0.0} s, {have.Count} endpoint record(s)");

        // Killmail bodies follow on the next cycle (its refs arrive during this one): fetched now,
        // as that cycle would, rather than waited a cycle for.
        await Ui.Wait(Ui.Services.GetRequiredService<KillMailService>().FetchMissingAsync(), "fetching the killmail bodies", 60);

        await Ui.Settle(300);
        await AppLog.ExpectNoneAsync("signing in and the first polling pass");
        return Check.Failures.Count == 0 || expected.IsSubsetOf(have);
    }

    // ── More of the world than FakeWorld has ─────────────────────────────────

    /// <summary>
    /// Pilot Alpha's notifications, one of each kind the notification pages draw differently:
    /// structures under attack, low on fuel, losing shields; wars; corporation applications;
    /// bills; kill rights; standings; ore from a moon. The bodies are YAML as the game sends them,
    /// every id in them one of the made-up world's. Added before the app starts, so the first
    /// poll stores them.
    /// </summary>
    public static void AddNotifications(FakeWorld w)
    {
        var at = w.Now.AddHours(-3);
        long FileTime(DateTime d) => d.ToFileTimeUtc();
        var n = 0;
        void Add(string type, long sender, string senderType, string text) =>
            w.Alpha.Notifications.Add(new Notification(9_550_000_000L + n++, type, sender, senderType, at.AddMinutes(-7 * n), n % 3 == 0, text));

        var structure = $"structureID: &id001 {FakeWorld.Citadel}\nstructureShowInfoData:\n- showinfo\n- {FakeWorld.CitadelType}\n- *id001\nstructureTypeID: {FakeWorld.CitadelType}\nsolarsystemID: {FakeWorld.SysAlpha}\n";
        Add("StructureUnderAttack", FakeWorld.CorpId, "corporation",
            structure + $"allianceID: {FakeWorld.AllianceId}\nallianceName: Fictional Alliance\ncharID: {FakeWorld.ZuluId}\ncorpLinkData:\n- showinfo\n- 2\n- {FakeWorld.OtherCorp}\ncorpName: Elsewhere Holdings\narmorPercentage: 100.0\nhullPercentage: 100.0\nshieldPercentage: 42.5\n");
        Add("StructureFuelAlert", FakeWorld.CorpId, "corporation",
            structure + $"listOfTypesAndQty:\n- - 120\n  - {FakeWorld.FuelBlock}\n");
        Add("StructureLostShields", FakeWorld.CorpId, "corporation",
            structure + $"timeLeft: 1728000000000\ntimestamp: {FileTime(w.Now.AddDays(2))}\nvulnerableTime: 9000000000\n");
        Add("StructureServicesOffline", FakeWorld.CorpId, "corporation",
            structure + $"listOfServiceModuleIDs:\n- {FakeWorld.Part}\n");
        Add("StructureItemsMovedToSafety", FakeWorld.CorpId, "corporation",
            $"assetSafetyDurationFull: 18144000000000\nassetSafetyFullTimestamp: {FileTime(w.Now.AddDays(20))}\nassetSafetyMinimumTimestamp: {FileTime(w.Now.AddDays(5))}\nisCorpOwned: true\nitemID: {FakeWorld.Citadel}\nnewStationID: {FakeWorld.Hub}\nsolarSystemID: {FakeWorld.SysAlpha}\nstructureID: {FakeWorld.Citadel}\nstructureName: {FakeWorld.CitadelName}\nstructureTypeID: {FakeWorld.CitadelType}\n");
        Add("StructuresReinforcementChanged", FakeWorld.CorpId, "corporation",
            $"allStructureInfo:\n- - {FakeWorld.Citadel}\n  - {FakeWorld.CitadelName}\n  - {FakeWorld.CitadelType}\nhour: 19\nnumStructures: 1\ntimestamp: {FileTime(w.Now.AddDays(30))}\nweekday: 255\n");
        Add("WarDeclared", FakeWorld.OtherCorp, "corporation",
            $"againstID: {FakeWorld.CorpId}\ncost: 100000000\ndeclaredByID: {FakeWorld.OtherCorp}\ndelayHours: 24\nhostileState: false\ntimeStarted: {FileTime(w.Now.AddDays(1))}\nwarHQ: <b>Sys-Bravo I - Yard</b>\nwarHQ_IdType:\n- {FakeWorld.Yard}\n- 1529\n");
        Add("CorpAppNewMsg", FakeWorld.ZuluId, "character",
            $"applicationText: 'Hello, I would like to join to test things.'\ncharID: {FakeWorld.ZuluId}\ncorpID: {FakeWorld.CorpId}\n");
        Add("CharTerminationMsg", FakeWorld.CorpId, "corporation",
            $"charID: {FakeWorld.BravoId}\ncorpID: {FakeWorld.CorpId}\nsecurity: 1.5\n");
        Add("CorpAllBillMsg", FakeWorld.NpcCorp, "corporation",
            $"amount: 25000000\nbillTypeID: 2\ncreditorID: {FakeWorld.NpcCorp}\ncurrentDate: {FileTime(w.Now.AddDays(-1))}\ndebtorID: {FakeWorld.CorpId}\ndueDate: {FileTime(w.Now.AddDays(10))}\nexternalID: {FakeWorld.Hub}\nexternalID2: {FakeWorld.Hub}\n");
        Add("InsurancePayoutMsg", FakeWorld.NpcCorp, "corporation",
            $"amount: 1250000.5\nitemID: 1050000010001\npayout: 1\n");
        Add("KillRightEarned", FakeWorld.NpcCorp, "corporation", $"charID: {FakeWorld.ZuluId}\n");
        Add("NPCStandingsGained", FakeWorld.NpcCorp, "corporation",
            $"cargo:\n- - {FakeWorld.NpcCorp}\n  - 0.25\n  - 2.5\n  - 2.75\n");
        Add("MoonminingExtractionFinished", FakeWorld.CorpId, "corporation",
            $"autoTime: {FileTime(w.Now.AddHours(3))}\nmoonID: {FakeWorld.Planet}\noreVolumeByType:\n  {FakeWorld.Ore}: 120000.5\n  {FakeWorld.MinA}: 80000.25\nsolarSystemID: {FakeWorld.SysAlpha}\nstructureID: {FakeWorld.Citadel}\nstructureName: {FakeWorld.CitadelName}\nstructureTypeID: {FakeWorld.CitadelType}\n");
        Add("TowerResourceAlertMsg", FakeWorld.CorpId, "corporation",
            $"allianceID: {FakeWorld.AllianceId}\ncorpID: {FakeWorld.CorpId}\nmoonID: {FakeWorld.Planet}\nsolarSystemID: {FakeWorld.SysAlpha}\ntypeID: {FakeWorld.CitadelType}\nwants:\n- quantity: 40\n  typeID: {FakeWorld.FuelBlock}\n");
        Add("KillReportVictim", FakeWorld.NpcCorp, "corporation",
            $"killMailHash: {w.Kill.KillmailHash}\nkillMailID: {w.Kill.KillmailId}\nvictimShipTypeID: {FakeWorld.Hauler}\n");
        Add("ExpertSystemExpired", FakeWorld.NpcCorp, "corporation", $"expired: {FileTime(w.Now.AddHours(-1))}\ntypeID: {FakeWorld.Part}\n");
        Add("CorpTaxChangeMsg", FakeWorld.CorpId, "corporation", $"corpID: {FakeWorld.CorpId}\nnewTaxRate: 0.1\noldTaxRate: 0.05\n");
        Add("SomethingTheAppHasNotSeen", FakeWorld.NpcCorp, "corporation", "aNumber: 12\naList:\n- one\n- two\nnested:\n  inner: yes\n");
        Add("NoBodyAtAll", FakeWorld.NpcCorp, "corporation", "");
    }

    // ── More of the SDE than FakeSeed puts in ────────────────────────────────

    // ⚠️ Not the 990_xxx the scenarios use for their own seeds.
    public const int MarketRoot = 980_001, MarketMaterials = 980_002, MarketShips = 980_003, MarketParts = 980_004;
    public const int GateAlpha = 50_900_001, GateBravo = 50_900_002;

    /// <summary>
    /// What the screens need of the SDE beyond names: where the two systems are and the gate that
    /// joins them (the map, routes, the system page), the planet the colony is on, a market tree
    /// the types hang in (the item browser, the market tools), base prices, and the component's
    /// blueprint (industry, the production calculator, the worklist).
    /// </summary>
    private static async Task MoreSdeAsync(EveConsole.Data.AppDbContext db)
    {
        var region = await db.SdeRegions.FirstAsync(r => r.RegionId == FakeWorld.Region);
        region.X = 1.0e17; region.Z = -2.0e17;
        var constellation = await db.SdeConstellations.FirstAsync(c => c.ConstellationId == FakeWorld.Constellation);
        constellation.X = 1.0e17; constellation.Z = -2.0e17;
        var i = 0;
        foreach (var system in await db.SdeSolarSystems.Where(s => s.RegionId == FakeWorld.Region).OrderBy(s => s.SolarSystemId).ToListAsync())
        {
            system.X = 1.0e17 + i * 3.0e16; system.Y = 1.0e15 * i; system.Z = -2.0e17 + i * 1.5e16;
            system.X2D = 100 + 60 * i; system.Y2D = 100 + 30 * i;
            system.SecurityClass = i == 0 ? "A" : "C";
            i++;
        }
        db.SdeStargates.Add(new SdeStargate { StargateId = GateAlpha, SolarSystemId = FakeWorld.SysAlpha, DestinationStargateId = GateBravo });
        db.SdeStargates.Add(new SdeStargate { StargateId = GateBravo, SolarSystemId = FakeWorld.SysBravo, DestinationStargateId = GateAlpha });
        db.SdeCelestials.Add(new SdeCelestial { ItemId = FakeWorld.Planet, SolarSystemId = FakeWorld.SysAlpha, TypeId = 11, Kind = 0, Name = "Sys-Alpha I", X = 1e11, Y = 0, Z = 2e11 });
        db.SdeCelestials.Add(new SdeCelestial { ItemId = GateAlpha, SolarSystemId = FakeWorld.SysAlpha, TypeId = 16, Kind = 2, Name = "Stargate (Sys-Bravo)", X = 3e11, Y = 0, Z = 1e11 });
        db.SdeCelestials.Add(new SdeCelestial { ItemId = GateBravo, SolarSystemId = FakeWorld.SysBravo, TypeId = 16, Kind = 2, Name = "Stargate (Sys-Alpha)", X = -3e11, Y = 0, Z = 1e11 });

        // A factory planet's structures and what it makes, for the colony the PI tool's use pass sets up:
        // forty biocells an hour into five alloys.
        SdeType Planetary(int id, int group, string name, double volume, double capacity = 0) =>
            new() { TypeId = id, GroupId = group, Name = name, Volume = volume, Capacity = capacity, Published = true, PortionSize = 1 };
        db.SdeTypes.AddRange(
            Planetary(Use.PiPlant, EveConsole.Services.Pi.PiGroups.Processor, "Test Plant", 1),
            Planetary(Use.PiPad, EveConsole.Services.Pi.PiGroups.Launchpad, "Test Launchpad", 1, 10_000),
            Planetary(Use.PiInput, EveConsole.Services.Pi.PiGroups.TierOne, "Test Biocells", 0.19),
            Planetary(Use.PiOutput, EveConsole.Services.Pi.PiGroups.TierTwo, "Test Alloy", 0.75),
            Planetary(Use.PiAlgae, EveConsole.Services.Pi.PiGroups.RawOrganic, "Test Algae", 0.005),
            Planetary(Use.PiSlag, EveConsole.Services.Pi.PiGroups.RawSolid, "Test Slag", 0.005),
            Planetary(Use.PiIngots, EveConsole.Services.Pi.PiGroups.TierOne, "Test Ingots", 0.19),
            Planetary(Use.PiDevice, EveConsole.Services.Pi.PiGroups.TierFour, "Test Device", 50));

        // For Find planets: algae on the temperate planet of Sys-Alpha, slag on a lava planet of
        // Sys-Bravo. Algae makes the biocells, slag the ingots, and alloys with ingots the device.
        db.SdePlanetTypeResources.AddRange(new SdePlanetTypeResource { PlanetTypeId = 11, PlanetType = "temperate", ResourceTypeId = Use.PiAlgae },
                                           new SdePlanetTypeResource { PlanetTypeId = 2015, PlanetType = "lava", ResourceTypeId = Use.PiSlag });
        foreach (var (id, name) in new[] { (11, "Planet (Temperate)"), (2015, "Planet (Lava)") })
            if (!await db.SdeTypes.AnyAsync(t => t.TypeId == id)) db.SdeTypes.Add(Planetary(id, 7, name, 1));
        db.SdeCelestials.Add(new SdeCelestial { ItemId = FakeWorld.Planet + 2, SolarSystemId = FakeWorld.SysBravo, TypeId = 2015, Kind = 0, Name = "Sys-Bravo I", X = -1e11, Y = 0, Z = 2e11, Radius = 4_200_000 });
        foreach (var (schematic, from, into) in new[] { (991, new[] { Use.PiAlgae }, Use.PiInput), (992, [Use.PiSlag], Use.PiIngots), (993, [Use.PiOutput, Use.PiIngots], Use.PiDevice) })
        {
            db.SdePlanetSchematics.Add(new SdePlanetSchematic { SchematicId = schematic, Name = $"Test {schematic}", CycleTime = 1800 });
            db.SdePlanetSchematicTypes.Add(new SdePlanetSchematicType { SchematicId = schematic, TypeId = into, Quantity = 20 });
            foreach (var input in from) db.SdePlanetSchematicTypes.Add(new SdePlanetSchematicType { SchematicId = schematic, TypeId = input, IsInput = true, Quantity = 40 });
        }
        db.SdePlanetSchematics.Add(new SdePlanetSchematic { SchematicId = Use.PiSchematic, Name = "Test Alloy", CycleTime = 3600 });
        db.SdePlanetSchematicTypes.AddRange(
            new SdePlanetSchematicType { SchematicId = Use.PiSchematic, TypeId = Use.PiInput, IsInput = true, Quantity = 40 },
            new SdePlanetSchematicType { SchematicId = Use.PiSchematic, TypeId = Use.PiOutput, Quantity = 5 });
        foreach (var (type, cpu, power) in new[] { (Use.PiPlant, 500, 700), (Use.PiPad, 3_600, 700) })
            db.SdeTypeDogmaAttributes.AddRange(new SdeTypeDogmaAttribute { TypeId = type, AttributeId = 49, Value = cpu },
                                               new SdeTypeDogmaAttribute { TypeId = type, AttributeId = 15, Value = power });

        // The structures of a temperate and of a lava planet, for the templates, by the ids and with what they take in the game.
        void Structure(int id, int group, string name, int planet, int cpu, int power, double capacity = 0, params int[] runs)
        {
            db.SdeTypes.Add(Planetary(id, group, name, 1, capacity));
            foreach (var (attribute, value) in new[] { (1632, planet), (49, cpu), (15, power) })
                db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = id, AttributeId = attribute, Value = value });
            db.SdePlanetSchematicPins.AddRange(runs.Select(s => new SdePlanetSchematicPin { SchematicId = s, PinTypeId = id }));
        }
        foreach (var (planet, name, pad, basic, advanced, extractor, store) in new[]
        {
            (11, "Temperate", Use.TemperatePad, Use.TemperateBasic, Use.TemperateAdvanced, Use.TemperateExtractor, Use.TemperateStore),
            (2015, "Lava", Use.LavaPad, Use.LavaBasic, Use.LavaAdvanced, Use.LavaExtractor, Use.LavaStore),
        })
        {
            Structure(pad, EveConsole.Services.Pi.PiGroups.Launchpad, $"{name} Launchpad", planet, 3_600, 700, 10_000);
            Structure(basic, EveConsole.Services.Pi.PiGroups.Processor, $"{name} Basic Industry Facility", planet, 200, 800, 0, 991, 992);
            Structure(advanced, EveConsole.Services.Pi.PiGroups.Processor, $"{name} Advanced Industry Facility", planet, 500, 700, 0, Use.PiSchematic);
            Structure(extractor, EveConsole.Services.Pi.PiGroups.ExtractorControlUnit, $"{name} Extractor Control Unit", planet, 400, 2_600);
            Structure(store, EveConsole.Services.Pi.PiGroups.Storage, $"{name} Storage Facility", planet, 500, 700, 12_000);
        }

        db.SdeMarketGroups.AddRange(
            new SdeMarketGroup { MarketGroupId = MarketRoot, Name = "Test Market", Description = "Everything made up" },
            new SdeMarketGroup { MarketGroupId = MarketMaterials, ParentGroupId = MarketRoot, Name = "Test Materials", HasTypes = true },
            new SdeMarketGroup { MarketGroupId = MarketShips, ParentGroupId = MarketRoot, Name = "Test Ships", HasTypes = true },
            new SdeMarketGroup { MarketGroupId = MarketParts, ParentGroupId = MarketRoot, Name = "Test Parts", HasTypes = true });
        foreach (var type in await db.SdeTypes.Where(t => t.TypeId >= 900_000 && t.TypeId < 901_000).ToListAsync())
        {
            type.MarketGroupId = type.TypeId switch
            {
                FakeWorld.MinA or FakeWorld.MinB or FakeWorld.Ore or FakeWorld.FuelBlock => MarketMaterials,
                FakeWorld.Hull or FakeWorld.Hauler => MarketShips,
                FakeWorld.Part or FakeWorld.PartPrint or FakeWorld.Container => MarketParts,
                _ => null,
            };
            type.BasePrice = FakeEsi.Prices.TryGetValue(type.TypeId, out var p) ? p : null;
            type.PortionSize = 1;
            type.Description = $"A made-up {type.Name.ToLowerInvariant()} for the checks.";
        }

        db.SdeBlueprints.Add(new SdeBlueprint { TypeId = FakeWorld.PartPrint, MaxProductionLimit = 100 });
        db.SdeBlueprintMaterials.AddRange(
            new SdeBlueprintMaterial { TypeId = FakeWorld.PartPrint, Activity = "manufacturing", MaterialTypeId = FakeWorld.MinA, Quantity = 100 },
            new SdeBlueprintMaterial { TypeId = FakeWorld.PartPrint, Activity = "manufacturing", MaterialTypeId = FakeWorld.MinB, Quantity = 40 });
        db.SdeBlueprintProducts.Add(new SdeBlueprintProduct { TypeId = FakeWorld.PartPrint, Activity = "manufacturing", ProductTypeId = FakeWorld.Part, Quantity = 1, Probability = 1 });
        db.SdeBlueprintSkills.Add(new SdeBlueprintSkill { TypeId = FakeWorld.PartPrint, Activity = "manufacturing", SkillTypeId = FakeWorld.SkillBase, Level = 1 });
        await FittingSdeAsync(db);
        await db.SaveChangesAsync();
    }

    public const int ModuleGroup = 980_050, Blaster = 980_201, ShieldExtender = 980_202, ArmorPlate = 980_203;

    /// <summary>
    /// Enough game data for the fitting tool to fit the made-up hull: its slots, CPU and power
    /// grid and hit points, and one module for each kind of slot with what each uses. The slot
    /// effects are found by name, as the real ones are; one effect with a modifier says the
    /// data is not from before the tool's rules were imported.
    /// </summary>
    private static async Task FittingSdeAsync(EveConsole.Data.AppDbContext db)
    {
        var attrs = new (string Name, double Default)[]
        {
            ("hiSlots", 0), ("medSlots", 0), ("lowSlots", 0), ("cpuOutput", 0), ("powerOutput", 0), ("cpu", 0), ("power", 0),
            ("shieldCapacity", 0), ("armorHP", 0), ("hp", 0), ("maxVelocity", 0), ("mass", 0), ("agility", 0),
            ("capacitorCapacity", 0), ("rechargeRate", 0), ("signatureRadius", 0), ("maxTargetRange", 0),
            ("maxLockedTargets", 0), ("capacity", 0), ("cpuBonus", 0),
        };
        var id = new Dictionary<string, int>();
        for (var k = 0; k < attrs.Length; k++)
        {
            id[attrs[k].Name] = 980_100 + k;
            db.SdeDogmaAttributes.Add(new SdeDogmaAttribute
            {
                AttributeId = 980_100 + k, Name = attrs[k].Name, DisplayName = attrs[k].Name, DefaultValue = attrs[k].Default,
                Stackable = true, HighIsGood = true, Published = true,
            });
        }
        db.SdeDogmaEffects.AddRange(
            new SdeDogmaEffect { EffectId = 980_301, Name = "hiPower",  EffectCategory = 0 },
            new SdeDogmaEffect { EffectId = 980_302, Name = "medPower", EffectCategory = 0 },
            new SdeDogmaEffect { EffectId = 980_303, Name = "loPower",  EffectCategory = 0 },
            new SdeDogmaEffect { EffectId = 980_310, Name = "testCpuBonus", EffectCategory = 0 });
        // The plate's CPU bonus, on the ship it is fitted to.
        db.SdeDogmaEffectModifiers.Add(new SdeDogmaEffectModifier
        {
            EffectId = 980_310, Ordinal = 0, Func = "ItemModifier", Domain = "shipID",
            Operation = 6, ModifiedAttributeId = id["cpuOutput"], ModifyingAttributeId = id["cpuBonus"],
        });

        void Set(int type, params (string Attr, double Value)[] values)
        {
            foreach (var (attr, value) in values)
                db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = type, AttributeId = id[attr], Value = value });
        }
        Set(FakeWorld.Hull, ("hiSlots", 3), ("medSlots", 2), ("lowSlots", 2), ("cpuOutput", 150), ("powerOutput", 50),
            ("shieldCapacity", 500), ("armorHP", 400), ("hp", 300), ("maxVelocity", 320), ("mass", 1_200_000), ("agility", 3.2),
            ("capacitorCapacity", 350), ("rechargeRate", 150_000), ("signatureRadius", 38), ("maxTargetRange", 30_000),
            ("maxLockedTargets", 5), ("capacity", 135));

        // The pilot is an item of the fit too, of the game's own type for a character.
        db.SdeCategories.Add(new SdeCategory { CategoryId = 1, Name = "Owner", Published = false });
        db.SdeGroups.Add(new SdeGroup { GroupId = 1, CategoryId = 1, Name = "Character", Published = false });
        db.SdeTypes.Add(new SdeType { TypeId = EveConsole.Services.Fitting.DogmaEngine.CharacterTypeId, GroupId = 1, Name = "Character", Published = false, PortionSize = 1 });

        db.SdeCategories.Add(new SdeCategory { CategoryId = 7, Name = "Module", Published = true });
        // Ships by the category's name, as intel finds them on a d-scan.
        (await db.SdeCategories.FirstAsync(c => c.CategoryId == 6)).Name = "Ship";
        db.SdeGroups.Add(new SdeGroup { GroupId = ModuleGroup, CategoryId = 7, Name = "Test Module Class", Published = true });
        foreach (var (type, name, slot, cpu, power) in new[]
                 {
                     (Blaster, "Test Blaster", 980_301, 20.0, 10.0),
                     (ShieldExtender, "Test Shield Extender", 980_302, 25.0, 15.0),
                     (ArmorPlate, "Test Armor Plate", 980_303, 5.0, 12.0),
                 })
        {
            db.SdeTypes.Add(new SdeType { TypeId = type, GroupId = ModuleGroup, Name = name, Published = true, PortionSize = 1, Volume = 5,
                                          MarketGroupId = MarketParts, Description = $"A made-up {name.ToLowerInvariant()} for the checks." });
            db.SdeTypeDogmaEffects.Add(new SdeTypeDogmaEffect { TypeId = type, EffectId = slot });
            Set(type, ("cpu", cpu), ("power", power));
        }
        db.SdeTypeDogmaEffects.Add(new SdeTypeDogmaEffect { TypeId = ArmorPlate, EffectId = 980_310 });
        // The blaster takes a slow skill at V, which takes another at III. Trained with perception and willpower.
        foreach (var (type, attribute, value) in new[]
                 {
                     (Blaster, 182, FakeWorld.SkillBase + 2), (Blaster, 277, 5), (FakeWorld.SkillBase + 2, 182, FakeWorld.SkillBase + 4), (FakeWorld.SkillBase + 2, 277, 3),
                     (FakeWorld.SkillBase + 2, 275, 16), (FakeWorld.SkillBase + 2, 180, 167), (FakeWorld.SkillBase + 2, 181, 168),
                 })
            db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = type, AttributeId = attribute, Value = value });
        Set(ArmorPlate, ("cpuBonus", 10), ("armorHP", 200));
    }
}
