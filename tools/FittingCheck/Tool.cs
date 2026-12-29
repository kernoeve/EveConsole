using System.Collections.ObjectModel;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using ReactiveUI.Avalonia.Reactive;
using ReactiveUI.Primitives.Reactive.Concurrency;
using EveConsole.Api;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Fitting;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.FittingCheck.Checks;
using S = EveConsole.Tools.FittingCheck.Sde;

namespace EveConsole.Tools.FittingCheck;

/// <summary>Avalonia with no window: the fitting tool's view model posts its calculations to the
/// UI thread, and this gives it one.</summary>
public static class Headless
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            .UseReactiveUI(_ => { })
            // ⚠️ By hand: the checks before this one started ReactiveUI with no window, and it takes no scheduler after that.
            // Without it the finder searches on a thread of its own, over the list being read here.
            .AfterSetup(_ => ReactiveUI.Reactive.RxSchedulers.MainThreadScheduler = AvaloniaScheduler.Instance);
}

/// <summary>
/// The fitting tool as the screen drives it: the finder, fits built from it, the ring, dragging
/// onto slots, tabs on two sides, EFT in and out, saving in EVE Console and in the game, opening
/// saved fits and ships, and fits boosting others. The figures shown are checked against the
/// engine's for the fit the tab holds.
/// </summary>
internal static class ToolChecks
{
    private static async Task<bool> Until(Func<bool> done, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(20);
        }
        return true;
    }

    /// <summary>Where the run is, on the error stream when FITTINGCHECK_TRACE is set: a hang shows where.</summary>
    private static void Step(string what)
    {
        if (Environment.GetEnvironmentVariable("FITTINGCHECK_TRACE") is { Length: > 0 }) Console.Error.WriteLine($"[tool] {what}");
    }

    /// <summary>The tab's pending calculation done: a little after the last change, as the tool waits.</summary>
    private static Task Settle() => Task.Delay(400);

    /// <param name="fittings">Resolved off the UI thread: building it there waits on itself.</param>
    public static async Task RunAsync(World w, FittingsService fittings, EsiClient esi)
    {
        Step("start");
        // A pilot the game knows nothing of, with no sign-in left, and one that never granted fittings.
        await using (var db = await w.Db.CreateDbContextAsync())
        {
            db.Characters.Add(new Character { Id = 90_970_001, Name = "Pilot Echo", RefreshToken = "", GrantedScopes = GameFittings.WriteScope });
            db.Characters.Add(new Character { Id = 90_970_002, Name = "Pilot Foxtrot", RefreshToken = "rt-none", GrantedScopes = "esi-skills.read_skills.v1" });
            await db.SaveChangesAsync();
        }
        List<Character> pilots;
        await using (var db = await w.Db.CreateDbContextAsync())
            pilots = await db.Characters.AsNoTracking().Where(c => c.Id == w.Fake.Alpha.Id || c.Id == w.Fake.Bravo.Id).ToListAsync();
        Step("pilots added");
        var vm = new FittingViewModel(new FittingWorkshop(w.Db, esi), new GameData(w.Db), new OwnerDirectory(w.Db), fittings, new ObservableCollection<Character>(pilots), esi);
        Step("vm");
        try
        {
            await LoadAsync(vm);
            if (!vm.IsReady) return;
            var tab = await BuildAsync(w, vm);
            if (tab is null) return;
            await FinderAsync(vm);
            await RingAndDropAsync(w, vm, tab);
            await TabsAsync(vm);
            await EftAsync(vm);
            await SaveAsync(w, vm);
            await OpenAsync(w, vm);
            await ModesAndBoostsAsync(w, vm);
        }
        finally { vm.Dispose(); }
    }

    private static async Task LoadAsync(FittingViewModel vm)
    {
        Step("LoadAsync");
        await vm.EnsureLoadedAsync();
        Check("tool: loaded", vm.IsReady && vm.Status == FittingText.StatusStart, vm.Status);
        Same("tool: the hulls to start a fit on, by name",
            ["Testbed Carrier", "Testbed Cruiser", "Testbed Destroyer", "Testbed Strategic"],
            vm.Hulls.Select(h => h.Name));
        Same("tool: the pilots, All V and All 0 first", [FittingText.PilotAllV, FittingText.PilotAll0, "Pilot Alpha", "Pilot Bravo", "Pilot Charlie", "Pilot Echo", "Pilot Foxtrot"],
            vm.SkillSources.Select(s => s.Name));
        var cruiser = vm.Hulls.FirstOrDefault(h => h.TypeId == S.Hull);
        Check("tool: the new-fit picker matches words", vm.HullFilter("testbed cru", cruiser) && !vm.HullFilter("carrier", cruiser) && !vm.HullFilter("x", "not a hull"));

        // Nothing typed: the market's groups, the single top group opened, the unlisted last.
        Check("finder: browsing", vm.IsBrowsing && vm.FinderGroups.Count == 2, $"{vm.FinderGroups.Count} group(s)");
        if (vm.FinderGroups.Count == 2)
        {
            Equal("finder: the top group skipped to what is in it", "Test Turrets (1)", vm.FinderGroups[0].Label);
            Equal("finder: what the market does not list", FittingText.FinderUnlistedGroup, vm.FinderGroups[1].Name);
            Check("finder: a large tree starts closed", !vm.FinderGroups[1].IsExpanded);
            vm.FinderGroups[1].IsExpanded = true;
            vm.FinderGroups[1].IsExpanded = true;
            Check("finder: opened", vm.FinderGroups[1].IsExpanded && vm.FinderGroups[1].Children.Count == vm.FinderGroups[1].Count);
        }
        Equal("finder: adding with no fit, a hull asked for", FittingText.StatusPickHullFirst, await Added(vm, S.Gun));
    }

    private static async Task<string?> Added(FittingViewModel vm, int type)
    {
        Step($"add {type}");
        vm.Status = "";
        await vm.AddAsync(vm.Catalog!.Find(type)!);
        return vm.Status.Length == 0 ? null : vm.Status;
    }

    private static async Task<FitTabViewModel?> BuildAsync(World w, FittingViewModel vm)
    {
        Step("BuildAsync");
        var c = vm.Catalog!;
        await vm.AddAsync(c.Find(S.Hull)!);
        if (vm.SelectedTab is not { HasShip: true } tab) { Fail("tool: a fit started", vm.Status); return null; }
        Equal("tab: named for its hull", string.Format(FittingText.NewFitName, "Testbed Cruiser"), tab.TabTitle);
        Equal("tool: says so", string.Format(FittingText.StatusNewFit, "Testbed Cruiser"), vm.Status);
        Same("tab: a section per kind of slot",
            [string.Format(FittingText.SlotGroupHigh, 0, 4), string.Format(FittingText.SlotGroupMid, 0, 4), string.Format(FittingText.SlotGroupLow, 0, 3), string.Format(FittingText.SlotGroupRig, 0, 2)],
            tab.SlotGroups.Select(g => g.Title));
        Equal("tab: the ring has every slot", 13, tab.RingSlots.Count);
        Check("tab: a bare hull is not changed", !tab.TabDirty && !tab.CanSave && tab.SaveLocationText == FittingText.NotSavedYet);

        foreach (var t in new[] { S.Gun, S.Gun, S.Launcher, S.Hardener, S.Afterburner, S.Plate, S.Eanm, S.HeatSink, S.Rig })
            Equal($"tab: {c.Find(t)!.Name} fitted", string.Format(FittingText.StatusAdded, c.Find(t)!.DisplayName), await Added(vm, t));
        Equal("tab: a third gun, no hardpoint", FittingText.WhyNotNoTurret, await Added(vm, S.Gun));
        Equal("tab: a second propulsion module", string.Format(FittingText.WhyNotMaxGroup, 1d), await Added(vm, S.Mwd));
        Equal("tab: no rig of that size", FittingText.WhyNotRigSize, await Added(vm, S.LargeRig));

        await Added(vm, S.Slug);
        var guns = tab.SlotGroups[0].Rows.Where(r => r.TypeId == S.Gun).ToList();
        Check("tab: the slug loaded in both guns", guns.Count == 2 && guns.All(g => g.Charge?.TypeId == S.Slug));
        Equal("tab: a charge nothing takes", string.Format(FittingText.StatusNothingCanLoad, c.Find(S.CapCharge)!.DisplayName), await Added(vm, S.CapCharge));
        tab.SelectedModule = guns[0];
        await Added(vm, S.Crystal);
        Check("tab: a charge into the module chosen only", guns[0].Charge?.TypeId == S.Crystal && guns[1].Charge?.TypeId == S.Slug);
        guns[0].ClearChargeCommand!.Execute().Subscribe();
        Check("tab: a charge taken out", guns[0].Charge is null);

        await Added(vm, S.Drone);
        await Added(vm, S.Drone);
        Check("tab: drones of a type in one stack", tab.Drones.Count == 1 && tab.Drones[0].Count == 2);
        Equal("tab: a squadron", string.Format(FittingText.StatusAddedSquadron, 9, "Test Light Fighter"), await Added(vm, S.Fighter));
        await Added(vm, S.Implant);
        await Added(vm, S.Booster);
        Equal("tab: plugged in already", string.Format(FittingText.StatusAlreadyPluggedIn, "Test Implant"), await Added(vm, S.Implant));
        Check("tab: an implant and a booster", tab.Implants.Select(i => (i.TypeId, i.IsBooster)).SequenceEqual([(S.Implant, false), (S.Booster, true)])
            && tab.Implants[1].Kind == FittingText.KindBooster && tab.Implants[0].Kind == FittingText.KindImplant);
        await Added(vm, S.Ore);
        vm.SelectedResult = c.Find(S.Ore);
        await vm.AddToCargoCommand.Execute().ToTask();
        Check("tab: cargo stacks", tab.Cargo.Count == 1 && tab.Cargo[0].Quantity == 2 && vm.Status == string.Format(FittingText.StatusInCargo, "Test Ore"));
        tab.Cargo[0].QuantityValue = null;
        Equal("tab: a stack holds at least one", 1, tab.Cargo[0].Quantity);
        tab.Cargo[0].QuantityValue = 100;

        // No tubes on a cruiser: the squadron is put back in the bay.
        var squadron = tab.Drones.First(d => d.IsFighter);
        Check("tab: the squadron back in the bay", await Until(() => !squadron.Launched), $"{squadron.Active} out");
        Check("tab: a light squadron", squadron.ClassLabel.Length > 0 && squadron.SquadronTip == string.Format(FittingText.TipSquadronLight, 9)
            && squadron.Abilities.Count == 3 && squadron.Abilities.All(a => a.Label.Length > 0 && a.Tip.Length > 0));
        squadron.CountValue = 20;
        Equal("tab: a squadron no larger than it can be", 9, squadron.Count);
        squadron.RemoveCommand!.Execute().Subscribe();

        // Five drones out of two, then three out with room for two.
        var drones = tab.Drones[0];
        drones.ActiveValue = 5;
        Equal("tab: no more out than in the bay", 2, drones.Active);
        drones.CountValue = 3;
        drones.Active = 3;
        Check("tab: drones cut back to the bandwidth", await Until(() => drones.Active == 2), $"{drones.Active} out");

        await Settle();
        await Until(() => tab.HasStats);
        var (e, s) = await w.RunAsync(tab.CurrentFit());
        Equal("tab: the CPU shown is the engine's", $"{s.CpuUsed:0.##} / {s.CpuOutput:0.##}", tab.CpuText);
        Equal("tab: the power grid", $"{s.PowerUsed:0.##} / {s.PowerOutput:0.##}", tab.PowerText);
        Equal("tab: calibration", $"{s.CalibrationUsed:0} / {s.Calibration:0}", tab.CalibText);
        Equal("tab: the speed", $"{s.MaxVelocity:N0} m/s", tab.SpeedText);
        Check("tab: figures in every line", tab.DpsText.Length > 0 && tab.EhpText.Length > 0 && tab.CapText.Length > 0
            && tab.DroneText.Length > 0 && tab.CargoText.Length > 0 && tab.TargetingText.Length > 0 && tab.HardpointsText.Length > 0);
        Check("tab: nothing over", !tab.CpuOver && !tab.PowerOver && !tab.CalibOver && !tab.HardpointsOver && !tab.DroneOver && !tab.CargoOver);
        Check("tab: what each module does", guns.All(g => g.Detail.Length > 0) && drones.Detail.Length > 0);
        Check("tab: the fit has changed", tab.TabDirty);
        Shown(tab, "a fitted cruiser");
        foreach (var p in tab.DamageProfiles)
        {
            tab.SelectedProfile = p;
            Check($"tab: the {p.Key} profile", tab.IsCustomProfile == p.Profile is null);
        }
        tab.CustomEm = 0; tab.CustomThermal = 0; tab.CustomKinetic = 0; tab.CustomExplosive = -5;
        Equal("tab: a custom profile of nothing is even", DamageProfile.Uniform, tab.CurrentProfile);
        tab.CustomEm = 100;
        Equal("tab: a custom profile", new DamageProfile(100, 0, 0, 0), tab.CurrentProfile);
        tab.SelectedProfile = tab.DamageProfiles[0];
        return tab;
    }

    /// <summary>Every figure the tab shows, read as the panel reads them: none may throw.</summary>
    private static void Shown(FitTabViewModel tab, string what)
    {
        var failed = new List<string>();
        foreach (var p in typeof(FitTabViewModel).GetProperties().Where(p => p.GetIndexParameters().Length == 0
                     && (p.PropertyType == typeof(string) || p.PropertyType == typeof(bool) || p.PropertyType == typeof(double))))
            try { p.GetValue(tab); }
            catch (Exception ex) { failed.Add($"{p.Name}: {ex.InnerException?.Message ?? ex.Message}"); }
        Check($"tab: every figure shown for {what}", failed.Count == 0, string.Join("; ", failed));
    }

    private static async Task FinderAsync(FittingViewModel vm)
    {
        Step("FinderAsync");
        async Task<List<int>> Find(string text, string kind = "All", bool fitsOnly = true)
        {
            vm.SearchText = text; vm.KindFilter = kind; vm.FitsOnly = fitsOnly;
            // ⚠️ The finder searches by itself a moment after what is typed changes, and that one takes over from this.
            while (!await vm.RunSearchAsync()) { }
            return vm.SearchResults.Select(r => r.TypeId).ToList();
        }
        Same("finder: by name", [S.Gun], await Find("railgun"));
        Equal("finder: one letter is not enough", 0, (await Find("r")).Count);
        Check("finder: one letter in a category is", (await Find("t", "Implants")).SequenceEqual([S.Implant]));
        var fits = await Find("test", "All");
        Check("finder: what fits the hull", fits.Contains(S.Rig) && fits.Contains(S.Gun) && fits.Contains(S.Slug));
        Check("finder: what does not, left out", !fits.Contains(S.LargeRig) && !fits.Contains(S.StructureLauncher) && !fits.Contains(S.Restricted)
            && !fits.Contains(S.SubA) && !fits.Contains(S.StructureService), string.Join(", ", fits));
        var all = await Find("test", "All", fitsOnly: false);
        Check("finder: everything, asked", all.Contains(S.LargeRig) && all.Contains(S.SubA) && all.Contains(S.Restricted));
        foreach (var (key, type) in new[] { ("Modules", S.Gun), ("Rigs", S.Rig), ("Subsystems", S.SubA), ("Charges", S.Slug), ("Drones", S.Fighter),
                                            ("Boosters", S.Booster), ("Other items", S.Ore) })
            Check($"finder: the {key} category", (await Find("test", key, fitsOnly: false)).Contains(type));
        vm.SelectedKindFilter = null!;
        Equal("finder: a pick list letting go is no choice", "Other items", vm.KindFilter);
        vm.SelectedKindFilter = FittingViewModel.KindFilters[1];
        Equal("finder: a category chosen", "Modules", vm.KindFilter);
        await Find("", "All");
        Check("finder: back to browsing", vm.IsBrowsing && vm.SearchResults.Count == 0 && vm.FinderGroups.Count > 0);
        vm.SelectedTreeItem = vm.FinderGroups[0].Children.OfType<CatalogEntry>().FirstOrDefault();
        Equal("finder: an item picked in the tree", S.Gun, vm.SelectedResult?.TypeId);
        vm.ToggleFinderCommand.Execute().Subscribe();
        Check("finder: hidden", !vm.FinderVisible);
        vm.ToggleFinderCommand.Execute().Subscribe();
    }

    private static async Task RingAndDropAsync(World w, FittingViewModel vm, FitTabViewModel tab)
    {
        Step("RingAndDropAsync");
        var c = vm.Catalog!;
        // An empty high slot: the finder shows high slot modules.
        var empty = tab.RingSlots.First(s => s.Tag is FittingModuleRowVm { IsEmpty: true, Slot: FitSlot.High });
        tab.RingSlotClicked(empty);
        Check("ring: an empty slot points the finder at it", vm.FinderSlot == FitSlot.High && vm.HasFinderSlot && vm.KindFilter == "Modules"
            && vm.FinderSlotText == FittingText.FinderOnlyHigh && vm.Status == FittingText.StatusChooseHigh);
        await vm.RunSearchAsync();
        Check("ring: only high slot modules", vm.FinderGroups.SelectMany(Flatten).All(e => e.Slot == FitSlot.High));
        foreach (var (slot, text) in new[] { (FitSlot.Mid, FittingText.StatusChooseMid), (FitSlot.Rig, FittingText.StatusChooseRig) })
        {
            tab.RingSlotClicked(tab.RingSlots.First(s => s.Tag is FittingModuleRowVm { IsEmpty: true } r && r.Slot == slot));
            Check($"ring: an empty {slot} slot", vm.FinderSlot == slot && vm.Status == text && vm.FinderSlotText.Length > 0);
        }
        vm.ClearFinderSlotCommand.Execute().Subscribe();
        Check("ring: the slot let go", !vm.HasFinderSlot && vm.FinderSlotText == "");

        // A filled one is switched: active, off, on, active.
        var hardener = tab.SlotGroups[1].Rows.First(r => r.TypeId == S.Hardener);
        var states = new List<ModuleState>();
        for (var i = 0; i < 3; i++)
        {
            tab.RingSlotClicked(tab.RingSlots.First(s => s.Tag == hardener));
            states.Add(hardener.State);
        }
        Same("ring: a module switched as the game switches it", [ModuleState.Offline, ModuleState.Online, ModuleState.Active], states);
        Check("ring: and chosen", tab.SelectedModule == hardener);
        hardener.HeatCommand!.Execute().Subscribe();
        Check("row: overheated", hardener.IsHeated && hardener.StateLabel == FittingText.StateHeat && hardener.HeatTip == FittingText.TipHeatStop);
        hardener.HeatCommand.Execute().Subscribe();
        hardener.CycleStateCommand!.Execute().Subscribe();
        Check("row: cycled off", hardener.IsOff && hardener.StateName == FittingText.StateNameOffline && hardener.StateTip == FittingText.TipStateOffline);
        hardener.CycleStateCommand.Execute().Subscribe();
        hardener.CycleStateCommand.Execute().Subscribe();
        Check("row: back on", hardener.IsActive && hardener.StateTip == FittingText.TipStateActive);
        var plate = tab.SlotGroups[2].Rows.First(r => r.TypeId == S.Plate);
        plate.CycleStateCommand!.Execute().Subscribe();
        plate.CycleStateCommand.Execute().Subscribe();
        Check("row: what cannot be switched on goes off from on", plate.State == ModuleState.Online && plate.StateTip == FittingText.TipStateOnlineOffline);
        Check("row: empty rows say which slot", tab.SlotGroups.SelectMany(g => g.Rows).Where(r => r.IsEmpty).All(r => r.EmptyText.Length > 0));

        // Dropped from the finder.
        var gun = tab.SlotGroups[0].Rows.First(r => r.TypeId == S.Gun);
        Check("drop: a module on its own slot", tab.CanDrop(c.Find(S.Smartbomb)!, gun) && !tab.CanDrop(c.Find(S.Plate)!, gun) && tab.CanDrop(c.Find(S.Drone)!, null));
        Check("drop: a charge on what loads it", tab.CanDrop(c.Find(S.Slug)!, gun) && !tab.CanDrop(c.Find(S.Missile)!, gun) && !tab.CanDrop(c.Find(S.Hull)!, gun));
        await tab.DropAsync(c.Find(S.Plate)!, gun);
        Equal("drop: the wrong slot", string.Format(FittingText.StatusWrongSlot, "Test Armor Plate"), vm.Status);
        await tab.DropAsync(c.Find(S.Missile)!, gun);
        Equal("drop: a charge it cannot load", string.Format(FittingText.StatusCannotLoad, "Test Railgun", "Test Missile"), vm.Status);
        await tab.DropAsync(c.Find(S.Missile)!, tab.SlotGroups[0].Rows.First(r => r.IsEmpty));
        Equal("drop: a charge on an empty slot", string.Format(FittingText.StatusNothingCanLoad, "Test Missile"), vm.Status);
        await tab.DropAsync(c.Find(S.Crystal)!, gun);
        Check("drop: a charge loaded", gun.Charge?.TypeId == S.Crystal && vm.Status == string.Format(FittingText.StatusLoadedCharge, "Test Crystal"));
        await tab.DropAsync(c.Find(S.Smartbomb)!, gun);
        Equal("drop: a module replaced", string.Format(FittingText.StatusReplaced, "Test Smartbomb", "Test Railgun"), vm.Status);
        var rows = tab.SlotGroups[0].Rows.Where(r => !r.IsEmpty).Select(r => r.TypeId).ToList();
        Same("drop: in the same place", [S.Smartbomb, S.Gun, S.Launcher], rows);
        await tab.DropAsync(c.Find(S.Gun)!, tab.SlotGroups[0].Rows[0]);
        var back = tab.SlotGroups[0].Rows[0];
        Check("drop: replaced back", back.TypeId == S.Gun);
        var prop = tab.SlotGroups[1].Rows.First(r => r.TypeId == S.Afterburner);
        await tab.DropAsync(c.Find(S.Hardener)!, prop);
        await tab.DropAsync(c.Find(S.Hardener)!, tab.SlotGroups[1].Rows.First(r => r.TypeId == S.Hardener));
        Check("drop: a module swapped for one of a kind it already has two of",
            tab.SlotGroups[1].Rows.Count(r => r.TypeId == S.Hardener) == 2);
        await tab.DropAsync(c.Find(S.Hardener)!, tab.SlotGroups[1].Rows.First(r => r.IsEmpty));
        Equal("drop: a third, refused", string.Format(FittingText.WhyNotMaxType, 2d), vm.Status);
        var second = tab.SlotGroups[1].Rows.Where(r => r.TypeId == S.Hardener).Last();
        await tab.DropAsync(c.Find(S.Mwd)!, second);
        await tab.DropAsync(c.Find(S.Afterburner)!, tab.SlotGroups[1].Rows.First(r => r.TypeId == S.Hardener));
        Equal("drop: a second propulsion module refused, the hardener kept",
            string.Format(FittingText.WhyNotMaxGroup, 1d), vm.Status);
        Check("drop: kept", tab.SlotGroups[1].Rows.Any(r => r.TypeId == S.Hardener) && tab.SlotGroups[1].Rows.Any(r => r.TypeId == S.Mwd));
        await tab.DropAsync(c.Find(S.Drone)!, null);
        Check("drop: anything else added", tab.Drones[0].Count == 4);
        await tab.DropAsync(c.Find(S.Hull)!, null);

        var smart = tab.SlotGroups.SelectMany(g => g.Rows).FirstOrDefault(r => r.TypeId == S.Smartbomb);
        if (smart is not null) tab.Remove(smart);
        tab.SetState(tab.SlotGroups[0].Rows[0], ModuleState.Overheated);
        Check("tab: a module switched", tab.SlotGroups[0].Rows[0].IsHeated);
        tab.SlotGroups[0].Rows[0].RemoveCommand!.Execute().Subscribe();
        tab.Implants[0].RemoveCommand!.Execute().Subscribe();
        tab.Cargo[0].RemoveCommand!.Execute().Subscribe();
        tab.Drones[0].RemoveCommand!.Execute().Subscribe();
        Check("tab: taken off", tab.Implants.Count == 1 && tab.Cargo.Count == 0 && tab.Drones.Count == 0);
        await Settle();
        Shown(tab, "the fit after dropping");
        _ = w;
    }

    private static IEnumerable<CatalogEntry> Flatten(FinderGroupNode n) => n.Items.Concat(n.Groups.SelectMany(Flatten));

    private static async Task TabsAsync(FittingViewModel vm)
    {
        Step("TabsAsync");
        var first = vm.SelectedTab!;
        await vm.AddAsync(vm.Catalog!.Find(S.Carrier)!);
        var second = vm.SelectedTab!;
        await vm.AddAsync(vm.Catalog.Find(S.Fighter)!);
        await vm.AddAsync(vm.Catalog.Find(S.HeavyFighter)!);
        await vm.AddAsync(vm.Catalog.Find(S.Fighter)!);
        await vm.AddAsync(vm.Catalog.Find(S.Fighter)!);
        Check("tabs: a second", vm.AllTabs.Count() == 2 && second != first && !vm.IsSplit);
        Check("tabs: three tubes, two light slots: the last squadron stays in", await Until(() => second.Drones.Count(d => d.Launched) == 3),
            string.Join(", ", second.Drones.Select(d => $"{d.Name} {d.Active}")));
        await Settle();
        Check("tabs: a carrier's figures", second.HasFighterBay && !second.HasDroneBay && second.FighterText.Length > 0 && second.DpsText.Length > 0,
            $"{second.FighterText} / {second.DpsText}");
        Shown(second, "a carrier");

        vm.IsDraggingTab = true;
        Check("tabs: a split offered while dragging", vm.ShowSplitDropZone);
        vm.MoveTab(second, vm.RightPane);
        vm.IsDraggingTab = false;
        Check("tabs: two sides", vm.IsSplit && vm.ActivePane == vm.RightPane && vm.SelectedTab == second && vm.RightPane.IsActive && !vm.LeftPane.IsActive);
        vm.SelectedTab = first;
        Check("tabs: the other side chosen", vm.ActivePane == vm.LeftPane && first.IsSelected);
        await vm.SelectTabCommand.Execute(second).ToTask();
        Check("tabs: chosen again", vm.ActivePane == vm.RightPane);
        await vm.AddAsync(vm.Catalog.Find(S.Hull)!);
        var third = vm.SelectedTab!;
        Check("tabs: a new fit opens on the side worked on", vm.RightPane.Tabs.Contains(third) && third.SelectedSkillSource == second.SelectedSkillSource);
        vm.MoveTab(third, vm.RightPane, 0);
        Check("tabs: moved along its row", vm.RightPane.Tabs.IndexOf(third) == 0);
        vm.MoveTab(third, vm.RightPane, 5);
        Check("tabs: to the end", vm.RightPane.Tabs.IndexOf(third) == 1);
        vm.MoveTab(first, vm.RightPane, 0);
        Check("tabs: the left emptied, the right's tabs come back to it", !vm.IsSplit && vm.LeftPane.Tabs.Count == 3 && vm.ActivePane == vm.LeftPane);
        await third.CloseCommand.Execute().ToTask();
        vm.CloseTab(third);
        Check("tabs: closed", vm.AllTabs.Count() == 2 && vm.HasTab);
        vm.MoveTab(second, vm.RightPane);
        vm.CloseTab(second);
        Check("tabs: the right side's last closed, one side again", !vm.IsSplit && vm.SelectedTab == first);
        await first.SelectCommand.Execute().ToTask();
    }

    private static async Task EftAsync(FittingViewModel vm)
    {
        Step("EftAsync");
        var tabs = vm.AllTabs.Count();
        var text = "[Testbed Cruiser, Pasted]\nTest Armor Plate\n\nTest Shield Hardener\n\nTest Railgun, Test Slug S\nMystery Module\n\nTest Drone x3\n\nTest Ore x5\n";
        using (vm.AskEft.RegisterHandler(ctx => ctx.SetOutput(text)))
            await vm.ImportEftCommand.Execute().ToTask();
        Check("eft: pasted in a tab of its own", vm.AllTabs.Count() == tabs + 1 && vm.SelectedTab?.TabTitle == "Pasted");
        Equal("eft: what was not known, said", string.Format(FittingText.StatusImportedUnrecognised, "Mystery Module"), vm.Status);
        using (vm.AskEft.RegisterHandler(ctx => ctx.SetOutput("[Testbed Cruiser, Clean]\nTest Railgun\n")))
            await vm.ImportEftCommand.Execute().ToTask();
        Equal("eft: pasted", string.Format(FittingText.StatusImported, "Clean"), vm.Status);
        using (vm.AskEft.RegisterHandler(ctx => ctx.SetOutput("not a fit")))
            try { await vm.ImportEftCommand.Execute().ToTask(); }
            catch (FormatException) { /* the command's failure goes to the status line, as the screen shows it */ }
        await Until(() => vm.Status == FittingText.EftErrFirstLine);   // a command's failure is told a turn later
        Equal("eft: not a fit, said", FittingText.EftErrFirstLine, vm.Status);
        using (vm.AskEft.RegisterHandler(ctx => ctx.SetOutput(null)))
            await vm.ImportEftCommand.Execute().ToTask();
        Equal("eft: cancelled, nothing opened", tabs + 2, vm.AllTabs.Count());

        string? copied = null;
        using (vm.CopyText.RegisterHandler(ctx => { copied = ctx.Input; ctx.SetOutput(System.Reactive.Unit.Default); }))
            await vm.SelectedTab!.CopyEftCommand.Execute().ToTask();
        Equal("eft: copied", "[Testbed Cruiser, Clean]\n\nTest Railgun\n", copied);
        Equal("eft: said", FittingText.StatusCopiedEft, vm.Status);
        await vm.SelectedTab.CloseCommand.Execute().ToTask();
    }

    private static async Task SaveAsync(World w, FittingViewModel vm)
    {
        Step("SaveAsync");
        var tab = vm.SelectedTab!;
        Equal("save: the pasted fit", "Pasted", tab.TabTitle);
        SaveRequest? asked = null;
        SaveChoice? answer = null;
        var confirm = true;
        string? question = null;
        using var save = vm.AskSave.RegisterHandler(ctx => { asked = ctx.Input; ctx.SetOutput(answer); });
        using var sure = vm.AskConfirm.RegisterHandler(ctx => { question = ctx.Input; ctx.SetOutput(confirm); });

        // Cancelled.
        Check("save: cancelled", !await tab.SaveAsInteractiveAsync());
        if (asked is null) { Fail("save: asked where", "no question"); return; }
        Equal("save: the name suggested", "Pasted", asked.Name);
        Equal("save: EVE Console suggested", SaveKind.App, asked.Suggested.Kind);
        Same("save: where it can go", [SaveKind.App, SaveKind.GameNew, SaveKind.GameNew, SaveKind.GameNew, SaveKind.GameNew, SaveKind.GameNew], asked.Targets.Select(t => t.Kind));
        var echo = asked.Targets.First(t => t.CharacterId == 90_970_001);
        var foxtrot = asked.Targets.First(t => t.CharacterId == 90_970_002);
        Check("save: a pilot signed out, or without the scope, offered but not open",
            !echo.Enabled && echo.Why == FittingText.SaveWhyTokenExpired && !foxtrot.Enabled && foxtrot.Why == FittingText.SaveWhyNoScope);

        // In EVE Console.
        answer = new SaveChoice("Saved Here", asked.Targets[0]);
        Check("save: in EVE Console", await tab.SaveAsInteractiveAsync());
        Check("save: recorded", tab.CanSave && !tab.TabDirty && tab.SaveLocationText == FittingText.SavedInConsole && tab.TabTitle == "Saved Here");
        await using (var db = await w.Db.CreateDbContextAsync())
            Check("save: one row", await db.SavedFits.CountAsync(f => f.Name == "Saved Here") == 1);
        await vm.AddAsync(vm.Catalog!.Find(S.Plate)!);
        Check("save: changed again", await Until(() => tab.TabDirty));
        await tab.SaveCommand.Execute().ToTask();
        Check("save: saved over", !tab.TabDirty && vm.Status == string.Format(FittingText.StatusSavedInApp, "Saved Here"));

        // The same name again, from another tab: asked first.
        var other = await NewTabAsync(vm);
        confirm = false;
        answer = new SaveChoice("Saved Here", new SaveTarget(SaveKind.App, ""));
        Check("save: not over another, when told not to", !await other.SaveAsInteractiveAsync());
        Equal("save: asked", string.Format(FittingText.ConfirmOverwriteApp, "Saved Here"), question);
        confirm = true;
        Check("save: over another, when told to", await other.SaveAsInteractiveAsync());
        await using (var db = await w.Db.CreateDbContextAsync())
            Check("save: still one", await db.SavedFits.CountAsync(f => f.Name == "Saved Here") == 1);

        // In the game, as Pilot Alpha's: then saved over it there.
        var alpha = w.Fake.Alpha.Id;
        other.SelectedSkillSource = vm.SkillSources.First(s => s.CharacterId == alpha);
        Check("save: nothing to save on a tab with no hull", !await new FitTabViewModel(vm, null).SaveAsInteractiveAsync());
        answer = null;
        await other.SaveAsInteractiveAsync();
        Equal("save: where it was saved suggested again", SaveKind.App, asked!.Suggested.Kind);
        var fresh = await NewTabAsync(vm);
        fresh.SelectedSkillSource = other.SelectedSkillSource;
        await fresh.SaveAsInteractiveAsync();
        Check("save: the pilot's fittings suggested for a fit saved nowhere",
            asked.Suggested.Kind == SaveKind.GameNew && asked.Suggested.CharacterId == alpha && asked.Name == string.Format(FittingText.NewFitName, "Testbed Cruiser"));
        fresh.FitName = " ";
        await fresh.SaveAsInteractiveAsync();
        Equal("save: a fit with no name suggested one", string.Format(FittingText.DefaultFitName, "Testbed Cruiser"), asked.Name);
        vm.CloseTab(fresh);
        vm.SelectedTab = other;
        var target = asked.Targets.First(t => t.CharacterId == alpha);
        var before = w.Fake.Alpha.Fittings.Count;
        answer = new SaveChoice("Game Fit", target);
        Check("save: in the game", await other.SaveAsInteractiveAsync(), vm.Status);
        Check("save: one more fitting there", w.Fake.Alpha.Fittings.Count == before + 1);
        Check("save: recorded as the game's", other.HasGameSource && other.SaveLocationText == string.Format(FittingText.SavedInGame, "Pilot Alpha")
            && other.GameSourceText.Length > 0, other.SaveLocationText);
        await vm.AddAsync(vm.Catalog.Find(S.Plate)!);
        await Until(() => other.TabDirty);
        await other.SaveCommand.Execute().ToTask();
        Check("save: replaced in the game", w.Fake.Alpha.Fittings.Count == before + 1 && w.Fake.Alpha.Fittings.Count(f => f.Name == "Game Fit") == 1,
            $"{w.Fake.Alpha.Fittings.Count} / {vm.Status}");
        Equal("save: said", string.Format(FittingText.StatusUpdatedInGame, "Game Fit", "Pilot Alpha"), vm.Status);

        // The same name as new: asked, and the old one replaced.
        confirm = false;
        answer = new SaveChoice("Game Fit", target);
        Check("save: not over the game's, when told not to", !await other.SaveAsInteractiveAsync());
        Equal("save: asked", string.Format(FittingText.ConfirmOverwriteGame, "Game Fit", "Pilot Alpha"), question);
        confirm = true;
        Check("save: over the game's", await other.SaveAsInteractiveAsync());
        Check("save: still one there", w.Fake.Alpha.Fittings.Count(f => f.Name == "Game Fit") == 1);
        answer = new SaveChoice("Game Fit", asked.Targets.First(t => t.Kind == SaveKind.GameUpdate));
        Check("save: over the fitting it came from", await other.SaveAsInteractiveAsync());
        confirm = false;
        Check("save: not, when told not to", !await other.SaveAsInteractiveAsync());
        confirm = true;

        // Pilots it cannot be written to.
        foreach (var (id, why) in new[] { (90_970_001L, string.Format(FittingText.StatusTokenExpired, "Pilot Echo")),
                                          (90_970_002L, string.Format(FittingText.StatusNoWriteScope, "Pilot Foxtrot")),
                                          (90_970_999L, FittingText.StatusCharacterNotInApp) })
        {
            answer = new SaveChoice("Nowhere", new SaveTarget(SaveKind.GameNew, "", id));
            Check($"save: not to {id}", !await other.SaveAsInteractiveAsync());
            Equal($"save: why not to {id}", why, vm.Status);
        }
        await other.CloseCommand.Execute().ToTask();
    }

    private static async Task<FitTabViewModel> NewTabAsync(FittingViewModel vm)
    {
        await vm.AddAsync(vm.Catalog!.Find(S.Hull)!);
        await vm.AddAsync(vm.Catalog.Find(S.Gun)!);
        return vm.SelectedTab!;
    }

    private static async Task OpenAsync(World w, FittingViewModel vm)
    {
        Step("OpenAsync");
        // The picker lists EVE Console's fits and the game's.
        var local = await vm.LocalFitsAsync();
        Same("open: the fits saved here", ["Saved Here"], local.Select(f => f.Data.Name));
        FitSelectorViewModel? picker = null;
        string? pick = null;
        using var handler = vm.PickFit.RegisterHandler(async ctx =>
        {
            picker = ctx.Input;
            await Until(() => !picker.IsLoading, 15);
            ctx.SetOutput(pick is null ? null : Fits(picker.RootNodes).FirstOrDefault(e => e.Data.Name == pick));
        });

        await vm.OpenFitCommand.Execute().ToTask();
        if (picker is null) { Fail("open: the picker shown", vm.Status); return; }
        Check("open: the picker lists both", Fits(picker.RootNodes).Any(f => f.Source == FitSource.App) && Fits(picker.RootNodes).Any(f => f.Data.Name == "Game Fit"),
            picker.StatusText);
        Check("open: owners to choose", picker.Owners.Count >= 2 && picker.WindowTitle == FittingText.TitleOpenFit && picker.AllowsDelete);
        var tabs = vm.AllTabs.Count();
        pick = "Saved Here";
        await vm.OpenFitCommand.Execute().ToTask();
        Check("open: a fit saved here", vm.AllTabs.Count() == tabs + 1 && vm.SelectedTab?.TabTitle == "Saved Here" && vm.SelectedTab.CanSave
            && vm.Status == string.Format(FittingText.StatusOpened, "Saved Here"));
        var savedTab = vm.SelectedTab!;

        pick = "Game Fit";
        await vm.OpenFitCommand.Execute().ToTask();
        Check("open: a fitting from the game, saved back to it", vm.SelectedTab is { HasGameSource: true } t && t.SelectedSkillSource?.CharacterId == w.Fake.Alpha.Id
            && vm.Status == string.Format(FittingText.StatusImportedFromGame, "Game Fit"), vm.Status);

        // Deleted in the picker: the tab showing it is no longer saved anywhere.
        pick = null;
        await vm.OpenFitCommand.Execute().ToTask();
        var node = Nodes(picker!.RootNodes).First(n => n.Entry?.Source == FitSource.App);
        picker.SelectedNode = node;
        Check("open: a fit saved here may be deleted", picker.CanDeleteSelected && picker.CanConfirm);
        await picker.DeleteSelectedAsync();
        Check("open: deleted", !savedTab.CanSave && vm.Status == string.Format(FittingText.StatusDeleted, "Saved Here"));
        Equal("open: none saved here", 0, (await vm.LocalFitsAsync()).Count);

        // An assembled ship from the asset lists.
        ExistingShipsViewModel? ships = null;
        int? choose = null;
        using var shipHandler = vm.PickShip.RegisterHandler(async ctx =>
        {
            ships = ctx.Input;
            await Until(() => !ships.IsLoading, 15);
            ctx.SetOutput(choose is { } id ? ships.Rows.FirstOrDefault(r => r.Ship.ItemId == id)?.Ship : null);
        });
        await vm.OpenShipCommand.Execute().ToTask();
        Check("ships: listed", ships is { Rows.Count: >= 2 } && ships.CountText.Length > 0 && ships.Status.Length > 0, ships?.Status ?? "");
        choose = 9_700_001;
        await vm.OpenShipCommand.Execute().ToTask();
        Check("ships: opened, flown by its owner", vm.SelectedTab?.TabTitle == "Alpha's Testbed" && vm.SelectedTab.SelectedSkillSource?.CharacterId == w.Fake.Alpha.Id,
            vm.Status);
    }

    private static IEnumerable<FitTreeNode> Nodes(IEnumerable<FitTreeNode> nodes) => nodes.SelectMany(n => Nodes(n.Children).Prepend(n));
    private static IEnumerable<FitEntry> Fits(IEnumerable<FitTreeNode> nodes) => Nodes(nodes).Select(n => n.Entry).OfType<FitEntry>();

    private static async Task ModesAndBoostsAsync(World w, FittingViewModel vm)
    {
        Step("ModesAndBoostsAsync");
        // A tactical destroyer: a mode to choose.
        await vm.AddAsync(vm.Catalog!.Find(S.Destroyer)!);
        var tab = vm.SelectedTab!;
        Check("modes: the hull's own", tab.HasModes && tab.Modes.Select(m => m.TypeId).SequenceEqual([S.DefenseMode, S.SharpMode]) && tab.SelectedMode?.TypeId == S.DefenseMode,
            string.Join(", ", tab.Modes.Select(m => m.TypeId)));
        await Settle();
        var sig = tab.Stats?.Signature;
        tab.SelectedMode = tab.Modes[1];
        tab.SelectedMode = null;
        Check("modes: chosen", tab.SelectedMode?.TypeId == S.SharpMode);
        Check("modes: the figures follow", await Until(() => tab.Stats?.Signature != sig), $"{sig} -> {tab.Stats?.Signature}");

        // A fit with a burst boosts it, and its own burst does too.
        var booster = World.Fit(S.Hull, World.On(S.Burst));
        var row = tab.AddBooster("Booster", "EVE Console", booster, null);
        Check("boosts: from another fit", await Until(() => tab.HasBoostLines), string.Join("; ", tab.BoostLines));
        row.Pilot = null;
        row.Pilot = vm.SkillSources[1];
        row.IsOn = false;
        Check("boosts: switched off", await Until(() => !tab.HasBoostLines));
        row.RemoveCommand!.Execute().Subscribe();
        Check("boosts: removed", tab.Boosters.Count == 0);
        tab.BoostsItself = false;
        Shown(tab, "a destroyer in a mode");

        // A saved booster chosen in the picker.
        await vm.AddAsync(vm.Catalog.Find(S.Hull)!);
        var b = vm.SelectedTab!;
        await vm.AddAsync(vm.Catalog.Find(S.Burst)!);
        await vm.AddAsync(vm.Catalog.Find(S.Drone)!);
        b.FitName = "Burst Fit";
        using (vm.AskSave.RegisterHandler(ctx => ctx.SetOutput(new SaveChoice("Burst Fit", ctx.Input.Targets[0]))))
            await b.SaveAsInteractiveAsync();
        using (vm.PickFit.RegisterHandler(async ctx =>
        {
            await Until(() => !ctx.Input.IsLoading, 15);
            ctx.SetOutput(Fits(ctx.Input.RootNodes).FirstOrDefault(e => e.Data.Name == "Burst Fit"));
        }))
            await tab.AddBoosterCommand.Execute().ToTask();
        Check("boosts: a saved fit chosen", tab.Boosters.Count == 1 && tab.Boosters[0].Name == "Burst Fit" && tab.Boosters[0].Fit.Drones[0].Active == 1);
        Check("boosts: its burst arrives", await Until(() => tab.HasBoostLines));
        using (vm.PickFit.RegisterHandler(async ctx =>
        {
            await Until(() => !ctx.Input.IsLoading, 15);
            ctx.SetOutput(Fits(ctx.Input.RootNodes).FirstOrDefault(e => e.Data.Name == "Game Fit"));
        }))
            await tab.AddBoosterCommand.Execute().ToTask();
        Check("boosts: a fitting from the game, flown by its pilot", tab.Boosters.Count == 2 && tab.Boosters[1].Pilot?.CharacterId == w.Fake.Alpha.Id);

        // Game data read again: every fit worked out afresh.
        await vm.ReloadGameDataAsync();
        Check("tool: read again", vm.IsReady && vm.AllTabs.All(t => t.HasStats));
    }
}
