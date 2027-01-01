using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive.Threading.Tasks;
using EveConsole.Api;
using EveConsole.Auth;
using EveConsole.Controls;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// Corp Structures and the Structure Browser as the screens drive them, over the structures
/// <see cref="StructureChecks"/> seeded: the list and its filters, each kind's detail panel, the
/// Config tab saving a fit; and the browser's filters, a structure's fitting, stores and jobs,
/// the module picker, hand edits and facing, adding by id, and asking ESI again.
/// </summary>
internal static class ScreenChecks
{
    private const long U1 = 1_099_100_000_020, U2 = 1_099_100_000_021, U4 = 1_099_100_000_023;
    private const long Tower = 1_099_100_000_030, Hook = 1_099_100_000_040;
    private const long Corp2 = 98_991_002;
    /// <summary>A citadel ESI describes, whose fitting the corporation's assets give.</summary>
    private const long Hall = 1_099_100_000_050;
    /// <summary>A citadel ESI will not describe, fitted by hand.</summary>
    private const long Hand = 1_099_100_000_051;
    private const long Office = 70_991_900;

    public sealed record Parts(
        IDbContextFactory<AppDbContext> Db, AppErrorLogger Errors, EsiPollingService Polling, EsiClient Esi,
        AppPreferencesService Prefs, IndyStructureLinkService IndyLink, List<Corporation> Corps);

    public static Parts Resolve(World w) => new(
        w.Db, w.Get<AppErrorLogger>(), w.Get<EsiPollingService>(), w.Get<EsiClient>(), w.Get<AppPreferencesService>(),
        w.Get<IndyStructureLinkService>(),
        w.ReadAsync(db => db.Corporations.AsNoTracking().OrderBy(c => c.Name).ToListAsync()).GetAwaiter().GetResult());

    /// <summary>What the two screens add to the structures already seeded. Run before the UI thread starts.</summary>
    public static async Task SeedAsync(World w)
    {
        var now = DateTimeOffset.UtcNow;
        // The fake sign-in knows the pilot's token, so a structure lookup is answered.
        World.Web.Sso.Add(new FakeAccount { RefreshToken = "made-up", CharacterId = PilotA, CharacterName = "Pilot Alpha", Scopes = EsiAuthService.CharacterScopes });
        w.Get<EsiClient>().RegisterCharacter(PilotA, "made-up");
        await w.WithAsync(db =>
        {
            // Corp Structures: the tower's settings, a skyhook being robbed with a den on it, a moon being drilled.
            db.EsiCorpStarbaseDetails.Add(new CorpStarbaseDetail
            {
                CorporationId = Corp, StarbaseId = Tower, AllowCorporationMembers = true, AllowAllianceMembers = false, UseAllianceStandings = true,
                AttackStandingThreshold = 0.5, AttackSecurityThreshold = -2, AttackIfAtWar = true, AttackIfSecurityDropping = false,
                Anchor = "config_starbase_equipment_role", Unanchor = "made_up_role", Online = "corporation_member", Offline = "alliance_member",
                FuelBayView = "starbase_fuel_technician_role", FuelBayTake = "starbase_fuel_technician_role", PulledAt = now,
            });
            var hook = db.EsiCorpSkyhooks.Single(s => s.SkyhookId == Hook);
            hook.EffectiveWorkforce = 1200; hook.TheftStart = now.AddHours(-1); hook.TheftEnd = now.AddHours(1);
            db.EsiMercenaryDens.Add(new CharMercenaryDen
            {
                CharacterId = PilotA, DenId = 1_099_100_000_060, SkyhookId = Hook, SkyhookCorporationId = Corp, PlanetId = Planet, State = "Running",
                Infomorphs = 1250, DevelopmentLevel = 2, DevelopmentAmount = 40, AnarchyLevel = 3, AnarchyAmount = 72, PulledAt = now,
            });
            db.EsiCorpMiningExtractions.Add(new CorpMiningExtraction
            {
                CorporationId = Corp, MoonId = Moon, StructureId = U1, ExtractionStartTime = now.AddDays(-3), ChunkArrivalTime = now.AddDays(2), NaturalDecayTime = now.AddDays(2.1),
            });
            db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = TCitadel, AttributeId = 5693, Value = 1000 });
            db.EsiAssets.AddRange(
                new CharacterAsset { ItemId = 70_991_800, OwnerId = Corp, OwnerType = "corporation", TypeId = TIsotopes, LocationId = U1, LocationType = "item", LocationFlag = "MoonMaterialBay", Quantity = 20 },
                new CharacterAsset { ItemId = 70_991_801, OwnerId = Corp, OwnerType = "corporation", TypeId = TOtherIsotopes, LocationId = U1, LocationType = "item", LocationFlag = "MoonMaterialBay", Quantity = 10 });
            // The lists read just now (the structure checks left them five hours old), the corporation named.
            foreach (var r in db.EsiCallRecords.Where(r => r.OwnerId == Corp)) r.LastCalledAt = now.AddMinutes(-5);
            db.UniverseNames.Add(new UniverseName { EntityId = Corp, Name = "Made-up Holdings", Category = "corporation" });
            // The citadel's fit saved again in the game: the required fit follows it by name.
            db.EsiFittings.Add(new StoredFitting { FittingId = 903, CharacterId = PilotA, Name = "Made-up Citadel Fit", ShipTypeId = TCitadel });
            db.EsiFittingItems.AddRange(
                new EveConsole.Models.FittingItem { FittingId = 903, Flag = "HiSlot0", TypeId = TLauncher, Quantity = 1 },
                new EveConsole.Models.FittingItem { FittingId = 903, Flag = "HiSlot1", TypeId = TLauncher, Quantity = 1 },
                new EveConsole.Models.FittingItem { FittingId = 903, Flag = "MedSlot0", TypeId = TWeb, Quantity = 1 },
                new EveConsole.Models.FittingItem { FittingId = 903, Flag = "LoSlot0", TypeId = TDamageControl, Quantity = 1 },
                new EveConsole.Models.FittingItem { FittingId = 903, Flag = "Cargo", TypeId = TMissile, Quantity = 1000 });
            // A fitting saved for the refinery, for the Config tab to choose.
            db.EsiFittings.Add(new StoredFitting { FittingId = 902, CharacterId = PilotA, Name = "Made-up Refinery Fit", ShipTypeId = TRefinery });
            db.EsiFittingItems.Add(new EveConsole.Models.FittingItem { FittingId = 902, Flag = "ServiceSlot0", TypeId = TReprocessing, Quantity = 1 });

            // The Structure Browser: one citadel ESI describes and the corporation keeps things in, one it does not.
            db.Structures.AddRange(
                new Structure { StructureId = Hall, Name = "Ns-Three - Made-up Hall", SolarSystemId = S3, TypeId = TCitadel, OwnerId = Corp, AllianceId = Alliance1,
                                X = 1000, Y = 0, Z = 0, Status = (int)StructureStatus.Resolved, UpdatedAt = now },
                new Structure { StructureId = Hand, Name = "", SolarSystemId = S3, TypeId = TCitadel, X = 5000, Y = 0, Z = 0, Status = (int)StructureStatus.NoAccess,
                                Notes = "seen on scan", UpdatedBy = StructureSource.User, UpdatedAt = now });
            db.Structures.Single(s => s.StructureId == Astrahus).Status = (int)StructureStatus.Resolved;
            var keep = db.Structures.Single(s => s.StructureId == KeepstarAt4);
            keep.Status = (int)StructureStatus.NoAccess; keep.OwnerId = Corp2;
            db.EveRefStructures.Add(new EveRefStructure { StructureId = KeepstarAt4, Name = "Ns-Four - Made-up Keepstar", SolarSystemId = S4, OwnerId = 1, TypeId = 1, FetchedAt = now.AddDays(-30) });

            CharacterAsset At(long item, long location, string flag, int type, long qty = 1) => new()
            {
                ItemId = item, OwnerId = Corp, OwnerType = "corporation", TypeId = type, LocationId = location, RootLocationId = Hall,
                LocationType = "item", LocationFlag = flag, Quantity = (int)qty, IsSingleton = qty == 1,
            };
            db.EsiAssets.AddRange(
                At(70_991_901, Hall, "HiSlot0", TLauncher), At(70_991_902, Hall, "ServiceSlot0", TManufacturing),
                At(70_991_903, Hall, "Cargo", TMissile, 500), At(70_991_904, Hall, "StructureFuel", TFuelBlock, 3000),
                At(70_991_905, Hall, "FighterBay", TJumpFreighter), At(Office, Hall, "OfficeFolder", TTower),
                At(70_991_906, Office, "CorpSAG1", TIsotopes, 7000), At(70_991_907, Office, "CorpSAG2", TOtherIsotopes, 30));
            db.EsiCorpDivisions.Add(new CorpDivision { CorporationId = Corp, Division = 1, DivisionType = "hangar", Name = "Made-up Stores" });
            IndustryJob Job(int id, int activity, int? product, string status, DateTimeOffset end) => new()
            {
                JobId = id, OwnerId = Corp, OwnerType = "corporation", InstallerId = PilotA, FacilityId = Hall, ActivityId = activity, BlueprintTypeId = TMissile,
                Runs = 10, ProductTypeId = product, Status = status, StartDate = end.AddDays(-1), EndDate = end,
            };
            db.EsiIndustryJobs.AddRange(
                Job(990_001, 1, TMissile, "active", now.AddDays(1)),
                Job(990_002, 5, null, "delivered", now.AddDays(-200)),
                Job(990_003, 99, null, "made_up", now.AddDays(-2)));
        });
    }

    private static async Task<bool> Until(Func<bool> done, double seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(20);
        }
        return true;
    }

    private static void Step(string what)
    {
        if (Environment.GetEnvironmentVariable("MAPCHECK_TRACE") == "1") Console.WriteLine($"  screens: {what}");
    }

    private static string Field(IEnumerable<CorpStructureField> fields, string label) => fields.FirstOrDefault(f => f.Label == label)?.Value ?? "(none)";

    /// <summary>On the UI thread.</summary>
    public static async Task RunAsync(Parts p)
    {
        Step("corp structures");
        await CorpStructuresAsync(p);
        Step("structure browser");
        await BrowserAsync(p);
    }

    // ── Corp Structures ──────────────────────────────────────────────────────

    private static async Task CorpStructuresAsync(Parts p)
    {
        var corps = new ObservableCollection<Corporation>(p.Corps);
        var mine = corps.Single(c => c.Id == (int)Corp);
        using var vm = new CorpStructuresViewModel(new CorpStructureStore(p.Db), new GameData(p.Db), corps, p.Errors);
        Check("corp structures: a corporation picked, nothing read before the tool is opened", vm.SelectedCorp is not null && vm.Rows.Count == 0 && vm.Status == CorpText.StatusSelectCorp);
        vm.SelectedCorp = mine;
        Check("corp structures: the choice remembered", UiState.GetLong(UiState.CorpStructuresCorp, 0) == Corp);
        vm.AutoRefreshEnabled = true;
        Check("corp structures: the citadel, two refineries, the tower and the skyhook", await Until(() => vm.Rows.Count == 5 && !vm.IsLoading && vm.ConfigRows.Count > 0), $"{vm.Rows.Count} {vm.Status}");
        string Figure(string caption) => vm.Headline.FirstOrDefault(f => f.Caption == caption)?.Figure ?? "none";
        Check("corp structures: the figures — three Upwell, a tower, two low, one out, a fit wrong",
            Figure(CorpText.CsShowUpwell) == "3" && Figure(CorpText.CsShowTowers) == "1" && Figure(CorpText.CsShowSkyhooks) == "1"
            && Figure(CorpText.CsHeadLow) == "2" && Figure(CorpText.CsOutOfFuel) == "1" && Figure(CorpText.CsHeadOffFit) == "1",
            string.Join(" | ", vm.Headline.Select(f => $"{f.Caption}: {f.Figure}")));
        Check("corp structures: a bar for fuel that is burning, none for a structure out of it",
            vm.Rows.Single(r => r.Info.Id == U1).FuelLeftPct is > 5 and < 8 && vm.Rows.Single(r => r.Info.Id == U2).FuelLeftPct is null, $"{vm.Rows.Single(r => r.Info.Id == U1).FuelLeftPct}");
        Check("corp structures: the first row chosen, its panel filled", vm.Selected == vm.Rows[0] && vm.HasDetail && vm.DetailTitle == vm.Rows[0].Name);
        Check("corp structures: no stale banner for lists read just now", !vm.HasStaleNote, vm.StaleNote);

        vm.Search = "refinery";
        Check("filter: by words", vm.Rows.Count == 2 && vm.Rows.All(r => r.TypeName == "Test Refinery"));
        vm.Search = "reg-alpha ns-three";
        Check("filter: every word must match, the region too", vm.Rows.Count == 3, string.Join(",", vm.Rows.Select(r => r.Name)));
        vm.Search = "";
        vm.ShowTowers = false; vm.ShowSkyhooks = false;
        Check("filter: Upwell only", vm.Rows.Count == 3 && vm.Rows.All(r => !r.IsTower && !r.IsSkyhook));
        vm.ShowUpwell = false;
        Check("filter: nothing shown, and why", !vm.HasRows && vm.EmptyText == CorpText.CsNoneMatch);
        vm.ShowUpwell = vm.ShowTowers = vm.ShowSkyhooks = true;

        // The citadel: state, fuel, timers, services, fit, the fit check, the moon it drills.
        vm.Selected = vm.Rows.Single(r => r.Info.Id == U1);
        Check("citadel: state and reinforcement hour", Field(vm.StatusFields, CorpText.CsState) == CorpText.CsStateShieldVulnerable
                                                       && Field(vm.StatusFields, CorpText.CsReinforceHour) == string.Format(CorpText.CsHourUtc, 20));
        Check("citadel: fuel runs out in two days, critical", vm.StatusFields.FirstOrDefault(f => f.Label == CorpText.CsFuelRunsOut) is { Urgency: FuelUrgency.Critical });
        Check("citadel: where", Field(vm.LocationFields, CorpText.CsSystem).StartsWith("Ns-Three (", StringComparison.Ordinal) && Field(vm.LocationFields, CorpText.CsRegion) == "Reg-Alpha");
        Check("citadel: the fuel bay, its burn worked out", vm.HasFuel && vm.FuelRows.Single().Name == "Test Fuel Block" && vm.FuelNote == CorpText.CsFuelNoteUpwell);
        Check("citadel: its services", vm.HasServices && vm.Services.Count == 2 && vm.Services.All(s => s.IsOnline && s.StateText == CorpText.CsServiceOnline));
        Check("citadel: its fit by band, one entered by hand", vm.HasFit && vm.FitGroups.Any(g => g.Title == CorpText.CsBandHigh) && vm.FitGroups.Any(g => g.Title == CorpText.CsBandAmmoHold)
                                                              && vm.FitNote == CorpText.CsFitByHandNote);
        Check("citadel: the fit check, line by line", vm.HasFitCheck && vm.FitCheckLines.Any(l => l.Label == CorpText.CsCheckMissingLabel && l.Urgency == FuelUrgency.Critical)
                                                      && vm.FitCheckLines.Any(l => l.Label == CorpText.CsCheckWrongLabel) && vm.FitCheckLines.Any(l => l.Label == CorpText.CsCheckInsteadLabel)
                                                      && vm.FitCheckLines.Any(l => l.Label == CorpText.CsCheckAmmoLabel) && vm.FitCheckNote.Contains("Made-up Citadel Fit", StringComparison.Ordinal),
            string.Join(" | ", vm.FitCheckLines.Select(l => $"{l.Label}: {l.Value}")));
        Check("citadel: the moon drilled, and what the bay holds with a total", vm.HasMoon && vm.MoonFields.Count == 3 && vm.MoonBay.Count == 3 && vm.MoonBay[2].IsTotal
                                                                              && vm.MoonBay.All(m => m.Value == "—" || m.IsTotal),
            $"{vm.MoonFields.Count} {vm.MoonBay.Count}");
        Check("citadel: how full the moon bay is", vm.HasMoonBayFill && vm.MoonBayPct == 15 && vm.MoonBayFill == string.Format(CorpText.CsBayFill, "150", "1,000", "15"), vm.MoonBayFill);
        Check("citadel: not a tower or skyhook", !vm.HasTower && !vm.HasTowerSettings && !vm.IsSkyhookDetail);

        vm.Selected = vm.Rows.Single(r => r.Info.Id == U2);
        Check("refinery: out of fuel, its service offline", vm.StatusFields.Any(f => f.Urgency == FuelUrgency.Out) && vm.Services.Single() is { IsOnline: false } s && s.StateText == CorpText.CsServiceOffline,
            string.Join(" | ", vm.StatusFields.Select(f => $"{f.Label}: {f.Value}")));
        Check("refinery: no fit check, no moon", !vm.HasFitCheck && !vm.HasMoon);

        vm.Selected = vm.Rows.Single(r => r.IsTower);
        Check("tower: on its moon, online since, strontium hours", Field(vm.LocationFields, CorpText.CsMoon) == "Ns-Three I - Moon 1" && vm.StatusFields.Any(f => f.Label == CorpText.CsOnlineSince)
                                                                   && Field(vm.StatusFields, CorpText.CsStrontium) == string.Format(CorpText.CsStrontiumHours, "2"));
        Check("tower: blocks burning, strontium not", vm.FuelRows.Count == 2 && vm.FuelRows[1].Lasts == CorpText.CsNotBurning && vm.FuelNote == CorpText.CsFuelNoteTower);
        Check("tower: its settings, roles in words, one ESI may add later as given", vm.HasTower && vm.HasTowerSettings
            && Field(vm.TowerFields, CorpText.CsTowerCorpAccess) == CorpText.CsYes && Field(vm.TowerFields, CorpText.CsTowerAllianceAccess) == CorpText.CsNo
            && Field(vm.TowerFields, CorpText.CsTowerRoleAnchor) == CorpText.CsRoleStarbaseConfig && Field(vm.TowerFields, CorpText.CsTowerRoleUnanchor) == "made_up_role"
            && Field(vm.TowerFields, CorpText.CsTowerRoleOnline) == CorpText.CsRoleCorporationMember && Field(vm.TowerFields, CorpText.CsTowerRoleOffline) == CorpText.CsRoleAllianceMember
            && Field(vm.TowerFields, CorpText.CsTowerRoleFuelTake) == CorpText.CsRoleFuelTechnician
            && Field(vm.TowerFields, CorpText.CsTowerAttackStanding) == 0.5.ToString("0.0#", CultureInfo.CurrentCulture),
            string.Join(" | ", vm.TowerFields.Select(f => $"{f.Label}: {f.Value}")));
        Check("tower: the modules beside it", vm.HasFit && vm.FitGroups.Single().Items.Single().Name == "Test Battery Array");

        vm.Selected = vm.Rows.Single(r => r.IsSkyhook);
        Check("skyhook: producing, its workforce, the theft window open", vm.IsSkyhookDetail && Field(vm.SkyhookFields, CorpText.CsSkyActive) == CorpText.CsYes
                                                                          && Field(vm.SkyhookFields, CorpText.CsSkyWorkforce) == 1200.ToString("N0", CultureInfo.CurrentCulture)
                                                                          && vm.SkyhookFields.First(f => f.Label == CorpText.CsSkyTheft).Urgency == FuelUrgency.Critical,
            string.Join(" | ", vm.SkyhookFields.Select(f => $"{f.Label}: {f.Value}")));
        Check("skyhook: its reagents", vm.HasReagents && vm.Reagents.Single() is { Name: "Test Isotopes" } r && r.Units == 500.ToString("N0", CultureInfo.CurrentCulture));
        Check("skyhook: the pilot's den on it, anarchy at the alert level", vm.SkyhookDens.Single() is { Label: "Pilot Alpha", Urgency: FuelUrgency.Critical } d
                                                                           && d.Value == CorpStructureWords.DenLine("Running", 3, 72, 2, 40, 1250));
        Check("skyhook: on its planet", Field(vm.LocationFields, CorpText.DenColPlanet) == "Ns-Three II");

        // The Config tab: the refinery given a fit, then none again.
        var refinery = vm.ConfigRows.Single(c => c.TypeId == TRefinery);
        Check("config: the refinery without a fit, its saved fitting offered", refinery.Selected == CorpFitChoice.None && refinery.Choices.Any(c => c.FitId == 902)
                                                                              && refinery.Status == string.Format(CorpText.CsConfigStatusNoFit, 2), refinery.Status);
        Check("config: the citadel on the fitting saved again", vm.ConfigRows.Single(c => c.TypeId == TCitadel).Selected is { IsCopy: false, FitId: 903 }
                                                                && vm.ConfigRows.Single(c => c.TypeId == TCitadel).Status == string.Format(CorpText.CsConfigStatus, 1, 1),
            vm.ConfigRows.Single(c => c.TypeId == TCitadel).Status);
        refinery.Selected = null;
        Check("config: a list letting go is no choice", refinery.Selected == CorpFitChoice.None);
        refinery.Selected = refinery.Choices.First(c => c.FitId == 902);
        Check("config: saved, and said", await Until(() => vm.Status == string.Format(CorpText.CsFitSaved, "Test Refinery")), vm.Status);
        Check("config: the refinery now checked against it", await Until(() => vm.ConfigRows.FirstOrDefault(c => c.TypeId == TRefinery)?.Selected?.FitId == 902)
                                                             && (await CorpStructureFits.RequiredAsync(p.Db, Corp)).ContainsKey(TRefinery));
        // A fit kept only as a copy cannot be chosen again: its fitting is gone.
        var copyChoice = new CorpFitChoice(CorpFitChoice.Game, 1, PilotA, "Pilot Alpha", "Gone Fit", TCitadel) { IsCopy = true };
        var saves = 0;
        var row = new CorpFitConfigRowVm(TCitadel, "Test Citadel", "", [CorpFitChoice.None, copyChoice], CorpFitChoice.None, (_, _) => { saves++; return Task.CompletedTask; });
        row.Selected = copyChoice;
        Check("config: a copy cannot be chosen again", row.Selected == CorpFitChoice.None && saves == 0);
        vm.ConfigRows.Single(c => c.TypeId == TRefinery).Selected = CorpFitChoice.None;
        var cleared = false;
        for (var i = 0; i < 300 && !cleared; i++)
        {
            cleared = !(await CorpStructureFits.RequiredAsync(p.Db, Corp)).ContainsKey(TRefinery);
            if (!cleared) await Task.Delay(50);
        }
        Check("config: the fit cleared", cleared && await Until(() => !vm.IsLoading && vm.ConfigRows.FirstOrDefault(c => c.TypeId == TRefinery)?.Selected == CorpFitChoice.None),
            $"{vm.ConfigRows.FirstOrDefault(c => c.TypeId == TRefinery)?.Selected?.Display} {vm.Status}");

        // From an alert: another corporation, its list refused.
        vm.Show(Corp2, null);
        Check("show: the other corporation, not remembered as the choice", await Until(() => vm.Rows.Count == 1 && vm.Rows[0].Info.Id == U4 && !vm.IsLoading)
                                                                           && UiState.GetLong(UiState.CorpStructuresCorp, 0) == Corp, $"{vm.Rows.Count}");
        Check("show: its list was refused, and the banner says so", vm.HasStaleNote && vm.StaleNote.Contains(CorpText.CsStaleDenied, StringComparison.Ordinal), vm.StaleNote);
        Check("show: when the list was read, on the row", vm.StatusFields.Any(f => f.Label == CorpText.CsListRead && f.Urgency == FuelUrgency.Soon));
        vm.Search = "nothing like it";
        vm.Show(Corp, Tower);
        Check("show: back to the first, the tower chosen, the filter cleared", await Until(() => vm.Selected?.Info.Id == Tower && vm.Rows.Count == 5) && vm.Search == "");
        vm.Show(Corp, U1);
        Check("show: the same corporation read again, the citadel chosen", await Until(() => vm.Selected?.Info.Id == U1 && !vm.IsLoading));
        await vm.RefreshCommand.Execute().ToTask();
        Check("refresh: the choice kept", vm.Selected?.Info.Id == U1 && vm.Status.Length > 0);
        vm.CloseDetail();
        await vm.RefreshCommand.Execute().ToTask();
        Check("refresh: a panel closed stays closed", vm.Selected is null && !vm.HasDetail && vm.Rows.Count == 5);
        vm.Selected = vm.Rows[1];
        Check("a structure picked opens it again", vm.HasDetail);

        // The words the list and panel use.
        Check("labels: states", CorpStructureWords.StateLabel("hull_reinforce") == CorpText.CsStateHullReinforce && CorpStructureWords.StateLabel("unanchoring") == CorpText.CsStateUnanchoring
                                && CorpStructureWords.StateLabel("made_up") == "made_up");
        Check("labels: dens", CorpStructureWords.DenStateLabel("Paused") == CorpText.CsDenPaused && CorpStructureWords.DenStateLabel("") == CorpText.CsSkyNotRead
                              && CorpStructureWords.DenStateLabel("Odd") == "Odd" && CorpStructureWords.Level(-1) == "?");
        Check("labels: ISK abbreviated", EveConsole.Services.IskText.Short(1.5e12) == $"{1.5:N2}T" && EveConsole.Services.IskText.Short(2.5e9) == $"{2.5:N2}B" && EveConsole.Services.IskText.Short(840d) == "840");
        Check("labels: the fit column, nothing checked", CorpStructureWords.FitSummary(null) == ("", FuelUrgency.None));
    }

    // ── The Structure Browser ────────────────────────────────────────────────

    private static async Task BrowserAsync(Parts p)
    {
        UiState.SetBool(UiState.StructuresShowUnknown, false);
        var vm = new StructureBrowserViewModel(new StructureStore(p.Db, p.Esi), p.Polling, new FittingOptionService(p.Db), p.Prefs, p.IndyLink);
        Check("browser: loaded, those ESI will not describe hidden", await Until(() => !vm.Busy && vm.Rows.Count > 0) && vm.Rows.All(r => r.IsKnown)
                                                                     && vm.Rows.Any(r => r.StructureId == Hall), vm.Status);
        var hidden = await ReadAsync(p, db => db.Structures.CountAsync(s => s.Status != (int)StructureStatus.Resolved));
        Check("browser: says how many are hidden", vm.Status == string.Format(MapText.StatusStructuresUnknownHidden, vm.Rows.Count, hidden), vm.Status);
        vm.ShowUnknown = true;
        var all = await ReadAsync(p, db => db.Structures.CountAsync());
        Check("browser: every structure shown", vm.Rows.Count == all && vm.Status == string.Format(MapText.StatusStructuresShown, all, all) && UiState.GetBool(UiState.StructuresShowUnknown, false));
        Check("browser: a structure with no name numbered", vm.Rows.Any(r => r.StructureId == Hand && r.Name == string.Format(MapText.StructureNumbered, Hand)));
        Check("browser: the filters' suggestions", vm.RegionSuggestions.Contains("Reg-Alpha") && vm.CorpSuggestions.Contains("Made-up Holdings") && vm.AllianceSuggestions.Contains("Made-up Alliance")
                                                   && vm.SystemSuggestions.Any(s => s.Label == "Ns-Three" && s.Detail == "Reg-Alpha"), string.Join(",", vm.CorpSuggestions));
        vm.RegionText = "reg-beta";
        Check("filter: a region", vm.Rows.Count > 0 && vm.Rows.All(r => r.Region == "Reg-Beta"));
        vm.TypeText = "sotiyo";
        Check("filter: and a type", vm.Rows.Select(r => r.StructureId).SequenceEqual([1_099_100_000_004L]));
        await vm.ClearFilters.Execute().ToTask();
        vm.CorpText = "made-up holdings";
        vm.AllianceText = "made-up alliance";
        Check("filter: owner and alliance", vm.Rows.Select(r => r.StructureId).SequenceEqual([Hall]));
        vm.SystemText = "Ns-Three"; vm.ConstellationText = "Con-Alpha";
        Check("filter: system and constellation too", vm.Rows.Count == 1);
        await vm.ClearFilters.Execute().ToTask();
        Check("filter: cleared", vm.Rows.Count == all);

        await HallAsync(vm, p);
        await HandAsync(vm, p);
        await KeepstarAsync(vm, p);
        await AddAsync(vm, p);

        await vm.ResolveCommand.Execute().ToTask();
        Check("resolve: done, the list read again", !vm.Busy && vm.Rows.Count >= all, vm.Status);
        vm.Open(1_099_100_000_004);
        Check("open: a structure from elsewhere", await Until(() => vm.Selected?.StructureId == 1_099_100_000_004));
        vm.ShowUnknown = false;
        vm.Open(Hand);
        Check("open: one hidden by the filter is shown", await Until(() => vm.Selected?.StructureId == Hand) && vm.ShowUnknown);
        vm.Selected = null;
        Check("browser: nothing chosen, nothing shown", !vm.HasSelection && vm.EditLockReason == "" && await Until(() => vm.DetailStatus == ""));
    }

    private static Task<T> ReadAsync<T>(Parts p, Func<AppDbContext, Task<T>> read) => Task.Run(async () =>
    {
        await using var db = await p.Db.CreateDbContextAsync();
        return await read(db);
    });

    private static string Counts(StructureBrowserViewModel vm, int jobs) =>
        string.Format(MapText.DetailCounts, vm.Fitting.Count, vm.Assets.Count, vm.Cargo.Count, vm.Fuel.Count, vm.Fighters.Count, jobs);

    private static async Task HallAsync(StructureBrowserViewModel vm, Parts p)
    {
        vm.Selected = vm.Rows.Single(r => r.StructureId == Hall);
        Check("hall: loaded", await Until(() => vm.DetailStatus.Length > 0 && vm.FittingSlots is not null && vm.Jobs.Count > 0), vm.DetailStatus);
        var row = vm.Selected!;
        Check("hall: names and links", row is { IsKnown: true, CorpName: "Made-up Holdings", AllianceName: "Made-up Alliance", Region: "Reg-Alpha", Constellation: "Con-Alpha" }
                                       && row.HasCorpLink && row.HasAllianceLink && row.HasTypeLink && row.HasSystemLink && row.Coordinates.Length > 0);
        Check("hall: ESI's own, so only notes and facing may change", !vm.CanEditIdentity && vm.EditLockReason == MapText.EditLockReason && vm.Provenance.Length > 0 && vm.EveRefNote == "");
        Check("hall: fitted from the assets, the ring locked", vm.Fitting.Count == 2 && vm.Fitting.All(f => f.FromAssets && f.Source == MapText.FittingSourceAssets)
                                                               && vm.FittingSlots!.Count == 7 && vm.FittingReadOnly && vm.FittingSourceText == MapText.FittingReadOnlyNote);
        await vm.SlotClickedCommand.Execute(vm.FittingSlots!.First(s => s.Band == FittingBand.Mid)).ToTask();
        Check("hall: a locked ring refuses the picker", vm.DetailStatus == MapText.StatusFittingLocked && !vm.PickerOpen);
        Check("hall: its bays — cargo, fuel, fighters", vm.Cargo.Single().TypeId == TMissile && vm.Fuel.Single().QuantityText == 3000.ToString("N0") && vm.Fighters.Count == 1);
        var stores = vm.Assets.SingleOrDefault(a => a.TypeId == TIsotopes);
        Check("hall: the corporation's hangar, by its division's name; the office itself not listed",
            stores is not null && stores.Location == string.Format(MapText.DivisionWithNumber, "Made-up Stores", 1) && stores.Container.Contains("Made-up Stores", StringComparison.Ordinal)
            && stores.Owner == "Made-up Holdings" && stores.HasOwnerLink && vm.Assets.All(a => a.TypeId != TTower), $"{stores?.Location} / {stores?.Container}");
        var unnamed = vm.Assets.SingleOrDefault(a => a.TypeId == TOtherIsotopes);
        Check("hall: a division with no name by its number", unnamed?.Location == "CorpSAG2" && unnamed.Container.Contains(string.Format(MapText.DivisionNumbered, 2), StringComparison.Ordinal),
            $"{unnamed?.Location} / {unnamed?.Container}");

        // The jobs: the last 90 days by default; widened; by status.
        Check("jobs: the last ninety days", vm.Jobs.Count == 2 && vm.JobCountText == string.Format(MapText.JobCountFiltered, 2, 3), vm.JobCountText);
        Check("jobs: what each was", vm.Jobs.Any(j => j.Activity == MapText.ActivityManufacturing && j.HasProductLink && j.Status == MapText.JobStatusActive)
                                     && vm.Jobs.Any(j => j.Activity == string.Format(MapText.JobActivityNumbered, 99) && j.Status == "made_up" && j.Product == "—"));
        vm.JobFrom = "";
        Check("jobs: every one", vm.Jobs.Count == 3 && vm.JobCountText == string.Format(MapText.JobCount, 3));
        Check("jobs: only the statuses present offered", vm.JobStatuses.Select(s => s.Value).SequenceEqual(["", "active", "delivered", "made_up"]));
        vm.JobStatus = vm.JobStatuses.First(s => s.Value == "delivered");
        Check("jobs: by status", vm.Jobs.Single().Activity == MapText.ActivityCopying);
        vm.JobStatus = null;
        Check("jobs: a list letting go is no choice", vm.JobStatus?.Value == "delivered");
        vm.JobStatus = vm.JobStatuses[0];
        vm.JobThru = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd");
        Check("jobs: up to a day", vm.Jobs.Count == 2 && vm.Jobs.All(j => j.EndsAt < DateTime.Today));
        vm.JobThru = "not a date"; vm.JobFrom = DateTime.Today.AddDays(-90).ToString("yyyy-MM-dd");

        // Facing: the other citadel in the system, saved as it is picked.
        Check("facing: what is nearby to face", vm.CanEditFacing && vm.FacingOptions.Any(o => o.Id == Hand && o.Detail.Length > 0), string.Join(",", vm.FacingOptions.Select(o => o.Label)));
        vm.EditFacing = null;
        vm.EditFacing = vm.FacingOptions.First(o => o.Id == Hand);
        Check("facing: saved", await Until(() => vm.DetailStatus == MapText.StatusFacingSaved)
                               && await ReadAsync(p, db => db.Structures.Where(s => s.StructureId == Hall).Select(s => s.FacesTowardId).SingleAsync()) == Hand, vm.DetailStatus);

        // Notes only: ESI owns the rest.
        vm.EditNotes = "made-up note";
        vm.EditName = "a name ESI would overwrite";
        await vm.SaveDetailAsync();
        var saved = await ReadAsync(p, db => db.Structures.AsNoTracking().SingleAsync(s => s.StructureId == Hall));
        Check("save: the notes kept, the name left as ESI gave it", saved is { Notes: "made-up note", Name: "Ns-Three - Made-up Hall" } && saved.UpdatedBy == StructureSource.User
                                                                    && vm.DetailStatus == MapText.StatusNotesSaved, vm.DetailStatus);
    }

    private static async Task HandAsync(StructureBrowserViewModel vm, Parts p)
    {
        // Picked straight after the Hall, whose load is longer: the Hand's own is what shows.
        vm.Selected = vm.Rows.Single(r => r.StructureId == Hall);
        vm.Selected = vm.Rows.Single(r => r.StructureId == Hand);
        Check("hand: loaded", await Until(() => vm.FittingSlots is { Count: 7 } && vm.EditNotes == "seen on scan"), vm.DetailStatus);
        await Task.Delay(300);
        Check("hand: ESI will not describe it, so all of it may change", vm.CanEditIdentity && vm.EditLockReason == "" && !vm.FittingReadOnly
                                                                         && vm.FittingSourceText == MapText.FittingEditableNote && vm.Provenance.Length > 0);
        Check("hand: its system and type picked", vm.EditSystem?.Id == S3 && vm.EditType?.Id == TCitadel && vm.EditSystemText == vm.EditSystem.Label);

        // A service slot: what fits, narrowed, fitted, then cleared.
        var service = vm.FittingSlots!.First(s => s.Band == FittingBand.Service);
        await vm.SlotClickedCommand.Execute(service).ToTask();
        Check("picker: open for the slot, what fits listed", vm.PickerOpen && vm.PickerTitle == string.Format(MapText.PickerTitleService, 1) && vm.ModuleOptions.Count == 3
                                                             && vm.DetailStatus == string.Format(MapText.StatusModulesFit, 3), $"{vm.ModuleOptions.Count} {vm.DetailStatus}");
        vm.ModuleFilter = "cloning";
        Check("picker: narrowed by name", vm.ModuleOptions.Single().TypeId == TCloning);
        vm.ModuleFilter = "structure service";
        Check("picker: or by group", vm.ModuleOptions.Count == 3);
        vm.SelectedModule = vm.ModuleOptions.First(o => o.TypeId == TCloning);
        await vm.FitModuleCommand.Execute().ToTask();
        Check("picker: fitted, the picker closed, the slot filled", vm.DetailStatus == string.Format(MapText.StatusFitted, vm.ModuleOptions.Count > 0 ? "Test Cloning Center" : "Test Cloning Center")
                                                                    && !vm.PickerOpen && vm.FittingSlots!.First(s => s.Band == FittingBand.Service).TypeId == TCloning
                                                                    && vm.Fitting.Any(f => f.Slot == "ServiceSlot0" && !f.FromAssets && f.Source == MapText.FittingSourceManual), vm.DetailStatus);
        Check("picker: stored by band and slot", await ReadAsync(p, db => db.StructureFittings.AnyAsync(f => f.StructureId == Hand && f.Band == "Service" && f.SlotIndex == 0 && f.TypeId == TCloning)));
        await vm.SlotClickedCommand.Execute(vm.FittingSlots!.First(s => s.Band == FittingBand.Service)).ToTask();
        vm.SelectedModule = vm.ModuleOptions.First(o => o.TypeId == TReprocessing);
        await vm.FitModuleCommand.Execute().ToTask();
        Check("picker: a module swapped", await ReadAsync(p, db => db.StructureFittings.Where(f => f.StructureId == Hand).Select(f => f.TypeId).ToListAsync()) is [TReprocessing]);
        await vm.SlotClickedCommand.Execute(vm.FittingSlots!.First(s => s.Band == FittingBand.Service)).ToTask();
        await vm.ClearSlotCommand.Execute().ToTask();
        Check("picker: the slot cleared", vm.DetailStatus == MapText.StatusSlotCleared && !await ReadAsync(p, db => db.StructureFittings.AnyAsync(f => f.StructureId == Hand)));
        await vm.SlotClickedCommand.Execute(vm.FittingSlots!.First(s => s.Band == FittingBand.High)).ToTask();
        Check("picker: nothing fits, and it says so", vm.ModuleOptions.Count == 0 && vm.DetailStatus == MapText.StatusNothingFitsHigh && vm.PickerTitle == string.Format(MapText.PickerTitleHigh, 1));
        await vm.FitModuleCommand.Execute().ToTask();   // nothing chosen: nothing
        await vm.CancelPickerCommand.Execute().ToTask();
        Check("picker: cancelled", !vm.PickerOpen && vm.PickingSlot is null && vm.PickerTitle == "");

        // The system box: matches for what is typed, prefix first; a half-typed one refused on save.
        var matches = (await vm.SystemPopulator("ns-f", CancellationToken.None)).Cast<PickOption>().ToList();
        Check("system box: matches for what is typed", matches.Select(m => m.Id).Take(2).OrderBy(x => x).SequenceEqual([S4, S5]), string.Join(",", matches.Select(m => m.Label)));
        Check("system box: nothing typed, nothing offered", !(await vm.SystemPopulator("  ", CancellationToken.None)).Any());
        Check("system box: the region typed finds its systems", (await vm.SystemPopulator("reg-gamma", CancellationToken.None)).Cast<PickOption>().Any(m => m.Id == S11));
        vm.EditName = "  Ns-Four - Hand-named  ";
        vm.EditSystem = null;
        vm.EditSystemText = "Ns-Fo";
        await vm.SaveDetailAsync();
        Check("save: a system half typed is refused", vm.DetailStatus == MapText.StatusPickSystem
                                                      && await ReadAsync(p, db => db.Structures.Where(s => s.StructureId == Hand).Select(s => s.SolarSystemId).SingleAsync()) == S3);
        vm.EditSystem = vm.SystemOptions.First(o => o.Id == S4);
        vm.EditSystemText = vm.EditSystem.Label;
        vm.EditType = vm.TypeOptions[0];
        await vm.SaveDetailAsync();
        var saved = await ReadAsync(p, db => db.Structures.AsNoTracking().SingleAsync(s => s.StructureId == Hand));
        Check("save: name, system and type written; no type is a choice", saved is { Name: "Ns-Four - Hand-named", SolarSystemId: S4, TypeId: 0 } && vm.DetailStatus == MapText.StatusSaved
                                                                         && vm.TypeOptions[0].Label == MapText.PickNoType, vm.DetailStatus);
        vm.EditSystemText = "";
        vm.EditType = vm.TypeOptions.First(o => o.Id == TCitadel);
        await vm.SaveDetailAsync();
        Check("save: an emptied system box clears the system", await ReadAsync(p, db => db.Structures.Where(s => s.StructureId == Hand).Select(s => s.SolarSystemId).SingleAsync()) == 0);
        await Until(() => !vm.Busy);
        vm.Selected = vm.Rows.Single(r => r.StructureId == Hand);
        Check("hand: no system, nothing to face", await Until(() => vm.EditSystem is null && !vm.CanEditFacing && vm.EditName == "Ns-Four - Hand-named"));
        vm.EditSystem = vm.SystemOptions.First(o => o.Id == S3);
        vm.EditSystemText = vm.EditSystem.Label;
        await vm.SaveDetailAsync();
    }

    private static async Task KeepstarAsync(StructureBrowserViewModel vm, Parts p)
    {
        await Until(() => !vm.Busy);
        vm.Selected = vm.Rows.Single(r => r.StructureId == KeepstarAt4);
        Check("keepstar: the name EVE Ref also gives, said so", await Until(() => vm.EveRefNote.Length > 0)
            && vm.EveRefNote.Contains(MapText.EveRefFieldName, StringComparison.Ordinal) && vm.EveRefNote.Contains(MapText.EveRefFieldSystem, StringComparison.Ordinal)
            && !vm.EveRefNote.Contains(MapText.EveRefFieldOwner, StringComparison.Ordinal), vm.EveRefNote);
        Check("keepstar: its owner by number until named", vm.Selected!.CorpName.Length > 0 && vm.Selected.StatusText == MapText.StructureStatusNoAccess, vm.Selected.CorpName);
        // Asked again: ESI still refuses, and the answer stays on screen past the reload.
        await vm.PullFromEsiCommand.Execute().ToTask();
        Check("pull: ESI's answer shown", vm.Selected?.StructureId == KeepstarAt4 && vm.DetailStatus == MapText.PullNoAccess, vm.DetailStatus);
        await Until(() => !vm.Busy);
    }

    private static async Task AddAsync(StructureBrowserViewModel vm, Parts p)
    {
        await vm.OpenAddCommand.Execute().ToTask();
        Check("add: open, empty", vm.AddOpen && vm.AddIdText == "" && !vm.AddCanCommit);
        vm.AddIdText = "not a number";
        await vm.LookupAddCommand.Execute().ToTask();
        Equal("add: a number is wanted", MapText.AddEnterNumericId, vm.AddStatus);
        vm.AddIdText = Hall.ToString(CultureInfo.InvariantCulture);
        await vm.LookupAddCommand.Execute().ToTask();
        Check("add: one already in the table is chosen instead", vm.AddStatus == MapText.AddAlreadyInTable && !vm.AddOpen && vm.Selected?.StructureId == Hall);

        await vm.OpenAddCommand.Execute().ToTask();
        vm.AddIdText = FakeWorld.Citadel.ToString("N0", CultureInfo.InvariantCulture);   // pasted with separators
        await vm.LookupAddCommand.Execute().ToTask();
        Check("add: ESI describes it, shown before adding", vm.AddCanCommit && vm.AddStatus == MapText.AddStatusResolved
                                                            && vm.AddPreview.Contains(FakeWorld.CitadelName, StringComparison.Ordinal),
            $"{vm.AddStatus} / {vm.AddPreview} / " + string.Join(" | ", await ReadAsync(p, db => db.AppErrors.OrderByDescending(e => e.Id).Take(5).Select(e => e.Source + ": " + e.Message + " " + e.InnerMessage).ToListAsync())));
        vm.AddIdText = vm.AddIdText + " ";
        Check("add: editing the id drops the preview", !vm.AddCanCommit && vm.AddPreview == "");
        await vm.LookupAddCommand.Execute().ToTask();
        await vm.CommitAddCommand.Execute().ToTask();
        Check("add: added and chosen", await Until(() => vm.Selected?.StructureId == FakeWorld.Citadel) && !vm.AddOpen
                                       && await ReadAsync(p, db => db.Structures.AnyAsync(s => s.StructureId == FakeWorld.Citadel)));

        await vm.OpenAddCommand.Execute().ToTask();
        vm.AddIdText = "1099100000777";
        await vm.LookupAddCommand.Execute().ToTask();
        Check("add: one ESI refuses, still worth keeping", vm.AddCanCommit && vm.AddStatus == MapText.AddStatusNoAccess && vm.AddPreview == MapText.AddPreviewNoAccess, vm.AddStatus);
        await vm.CommitAddCommand.Execute().ToTask();
        Check("add: kept, and shown though unknown", await Until(() => vm.Selected?.StructureId == 1_099_100_000_777) && vm.ShowUnknown);
        await vm.CancelAddCommand.Execute().ToTask();
        await vm.CommitAddCommand.Execute().ToTask();   // nothing looked up: nothing
        Check("add: closed", !vm.AddOpen);
    }
}
