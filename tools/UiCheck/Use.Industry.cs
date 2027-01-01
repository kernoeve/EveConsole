using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using EveConsole.Themes;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;

// ─────────────────────────────────────────────────────────────────────────────
//  The use pass's facts for the industry screens that plan from what the set-up tools made
//  (Use.Facts.cs): the Worklist, configured through its own settings tabs, then read row by row
//  against the made-up world.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Use
{
    /// <summary>A station or structure as a settings picker finds it, by part of its name.</summary>
    private static async Task<SdeStationResult?> StationAsync(Func<string?, CancellationToken, Task<IEnumerable<object>>> search, string text, long id)
    {
        var hits = await search(text, CancellationToken.None);
        return hits.OfType<SdeStationResult>().FirstOrDefault(h => h.StationId == id);
    }

    /// <summary>Units of a type the two pilots hold, wherever: the corporation's stock is not
    /// personal in the made-up world, so it counts for neither the levels nor the Worklist.</summary>
    private static long Owned(int type) =>
        W.Alpha.Assets.Concat(W.Bravo.Assets).Where(a => a.TypeId == type).Sum(a => (long)a.Quantity);

    // ── Worklist ─────────────────────────────────────────────────────────────
    // Set up through its own tabs: buy at the hub, Pilot Alpha the hub's market alt, the stock
    // group "Harness stock" (inv_levels) built to, kept at the yard too, and kept with Pilot Bravo
    // at the hub; the park (indy_parks) runs everything at the made-up citadel. Then what that
    // asks for, row by row; the Bottlenecks, Station Needs and Final Products tabs; a filter, a
    // snooze, and a loop stop ticked off as hauled.
    private static async Task WorklistAsync(Tool t)
    {
        // The rows' own words and colours first, on findings written for them (Use.Worklist.cs).
        await WorklistRowsAsync();

        var vm = (WorklistViewModel)t.Vm;
        await Ui.UntilNotBusy(vm, 60);

        var industry = vm.IndustryVm;
        var hub = await StationAsync(industry.LocationPopulator, "Hub", FakeWorld.Hub);
        if (!Check.That(hub is not null, "the buy-location search did not find the hub")) return;
        industry.SelectedBuyLocation = hub;
        await Ui.Expect(() => industry.BuyLocationText.Length > 0 || industry.SelectedBuyLocation is SdeStationResult { StationId: FakeWorld.Hub },
            "the buy location did not stay on the hub");

        var alts = vm.MarketAltsVm;
        alts.SelectedLocation = await StationAsync(alts.LocationPopulator, "Hub", FakeWorld.Hub);
        alts.SelectedCharacter = alts.Characters.FirstOrDefault(c => c.Id == FakeWorld.AlphaId);
        await Ui.Wait(alts.AddCommand.Execute().ToTask(), "adding a market alt");
        await Ui.Expect(() => alts.MarketAlts.Count == 1, $"{alts.MarketAlts.Count} market alt(s) listed, not the one added: {alts.Status}");

        var rules = vm.RulesVm;
        rules.SelectedGroup = rules.Groups.FirstOrDefault(g => g.Name == "Harness stock");
        rules.Action = rules.Actions.First(a => a.Value == "Build");
        await Ui.Wait(rules.AddCommand.Execute().ToTask(), "adding a rule", 60);
        if (!await Ui.Expect(() => rules.Rules.Count == 1 && rules.Rules[0].GroupName == "Harness stock",
                $"the build rule for Harness stock is not listed: {rules.Status}")) return;
        Check.Equal(rules.Actions.First(a => a.Value == "Build").Label, rules.Rules[0].Action, "the rule's action");

        var levels = vm.StationLevelsVm;
        levels.SelectedGroup = levels.Groups.FirstOrDefault(g => g.Name == "Harness stock");
        levels.SelectedLocation = await StationAsync(levels.LocationPopulator, "Yard", FakeWorld.Yard);
        await Ui.Wait(levels.AddCommand.Execute().ToTask(), "adding a station level", 60);
        await Ui.Expect(() => levels.Levels.Count == 1, $"{levels.Levels.Count} station level(s), not the one at the yard: {levels.Status}");

        var mine = vm.CharacterLevelsVm;
        mine.SelectedGroup = mine.Groups.FirstOrDefault(g => g.Name == "Harness stock");
        mine.SelectedLocation = await StationAsync(mine.LocationPopulator, "Hub", FakeWorld.Hub);
        mine.SelectedCharacter = mine.Characters.FirstOrDefault(c => c.Id == FakeWorld.BravoId);
        await Ui.Wait(mine.AddCommand.Execute().ToTask(), "adding a character level", 60);
        await Ui.Expect(() => mine.Levels.Count == 1, $"{mine.Levels.Count} character level(s), not Pilot Bravo's: {mine.Status}");

        var corp = vm.CorpAltsVm;
        await corp.LoadAsync();   // the corporations with standing projects, which corp_activity made
        await Ui.Expect(() => corp.Corps.Count > 0 && corp.Characters.Count > 0, "the corporation alts tab lists no corporation or character");
        corp.SelectedCorp = corp.Corps.FirstOrDefault();
        corp.SelectedCharacter = corp.Characters.FirstOrDefault(c => c.Id == FakeWorld.AlphaId);
        await Ui.Wait(corp.AddCommand.Execute().ToTask(), "adding a corporation alt", 60);
        await Ui.Expect(() => corp.Alts.Count == 1, $"{corp.Alts.Count} corporation alt(s), not the one added: {corp.Status}");

        // Everything, the blocked rows too.
        vm.ShowNotReady = true;
        WorklistRowVm? Row(Func<WorklistRowVm, bool> match) => vm.Rows.FirstOrDefault(r => !r.IsChild && match(r));
        // The corporation's Mineral Alpha delivery, which no project asks for: Pilot Alpha's, the
        // corporation's alt.
        await Ui.Expect(() => Row(r => r.Item.Kind == WorklistKind.CorpProject && r.Item.TypeId == FakeWorld.MinA)
                                 is { Item.CharacterId: FakeWorld.AlphaId, Item.Readiness: WorklistReadiness.Ready },
            $"no ready standing-project task for Mineral Alpha with Pilot Alpha: {string.Join(" | ", vm.Rows.Where(r => !r.IsChild && r.Item.Kind == WorklistKind.CorpProject).Select(r => $"{r.Item.Title} c{r.Item.CharacterId} {r.Item.Readiness}"))}", 60);
        if (!await Ui.Expect(() => !vm.IsLoading && Row(r => r.Item.Kind == WorklistKind.Job && r.Item.TypeId == FakeWorld.Part) is not null,
                $"no Test Component job after the build rule: {string.Join(" | ", vm.Rows.Where(r => !r.IsChild).Select(r => r.Item.Title))}", 60)) return;

        // The component is built at the citadel, where the park puts every category.
        var job = Row(r => r.Item.Kind == WorklistKind.Job && r.Item.TypeId == FakeWorld.Part)!;
        Check.Equal(FakeWorld.Citadel, job.Item.LocationId, "where the component job runs");
        // Its print: the one original not already there is Pilot Bravo's at the yard, hauled in.
        Check.That(W.Bravo.Assets.Any(a => a.TypeId == FakeWorld.PartPrint && a.LocationId == FakeWorld.Yard), "the world has no print at the yard");
        Check.That(Row(r => r.Item.Kind == WorklistKind.Haul && r.Item.LocationId == FakeWorld.Yard && r.Item.DestinationId == FakeWorld.Citadel
                             && r.Item.Lines.Any(l => l.TypeId == FakeWorld.PartPrint)) is not null,
            "no haul of the yard's component print to the citadel");
        // Buying is Pilot Alpha's, at the hub: the market alt set above.
        var buys = vm.Rows.Where(r => !r.IsChild && r.Item.Kind == WorklistKind.Buy).ToList();
        Check.That(buys.Count > 0 && buys.All(b => b.Item.CharacterId == FakeWorld.AlphaId && b.Item.LocationId == FakeWorld.Hub),
            $"buy rows not all Pilot Alpha's at the hub: {string.Join(" | ", buys.Select(b => $"{b.Item.Title} c{b.Item.CharacterId} @{b.Item.LocationId}"))}");
        // The group keeps three haulers; the pilots own the rest.
        var haulers = Row(r => r.Item.Kind == WorklistKind.Buy && r.Item.TypeId == FakeWorld.Hauler);
        Check.Equal(3 - Owned(FakeWorld.Hauler), haulers?.Item.Quantity ?? -1, "Testhaulers to buy");
        Check.That(buys.Any(b => b.Item.TypeId == FakeWorld.MinB || b.Item.Title.Contains("Mineral Bravo", StringComparison.Ordinal)),
            "the component job's Mineral Bravo is not to buy");
        Check.That(WorklistViewModel.FormatBuyList(buys).Contains("Mineral Bravo", StringComparison.Ordinal), "the buy list copied does not name Mineral Bravo");

        // Every row with something inside opens, and closes again.
        foreach (var r in vm.Rows.Where(r => !r.IsChild && r.CanExpand).ToList())
        {
            r.IsExpanded = true;
            await Ui.Expect(() => r.Children.Count == 0 || vm.Rows.Contains(r.Children[0]), $"opening '{r.Item.Title}' showed none of its {r.Children.Count} line(s)", 5);
        }
        await Ui.Settle(200);
        foreach (var r in vm.Rows.Where(r => !r.IsChild && r.IsExpanded).ToList()) r.IsExpanded = false;

        // A filter narrows the list, and clearing it brings every row back.
        var all = vm.Rows.Count(r => !r.IsChild);
        vm.CharacterFilter = "Pilot Bravo";
        await Ui.Expect(() => vm.Rows.Count(r => !r.IsChild) < all && vm.Rows.Where(r => !r.IsChild).All(r => r.CharacterName.Contains("Pilot Bravo", StringComparison.Ordinal)),
            $"filtered to Pilot Bravo: {string.Join(" | ", vm.Rows.Where(r => !r.IsChild).Select(r => r.CharacterName))}");
        Check.That(vm.HasFilters, "a filter is set but the tool says none is");
        await Ui.Wait(vm.ClearFiltersCommand.Execute().ToTask(), "clearing the filters");
        await Ui.Expect(() => vm.Rows.Count(r => !r.IsChild) == all, $"{vm.Rows.Count(r => !r.IsChild)} row(s) after clearing the filter, not {all}");

        await PanelWorklistAsync(vm);
        await PanelWorklistLineAsync(vm);

        // Snoozed, a row leaves the list.
        if (haulers is not null)
        {
            var key = haulers.Key;
            await Ui.Wait(vm.SnoozeCommand.Execute(key).ToTask(), "snoozing the Testhauler purchase", 60);
            await Ui.Expect(() => !vm.IsLoading && vm.Rows.All(r => r.Key != key), "the snoozed Testhauler purchase is still listed", 30);
        }

        // A loop stop ticked off as hauled: recorded, against the pilot flying it.
        var loop = Row(r => r.IsLoop);
        if (Check.That(loop is not null, "no in-system loop to tick off"))
        {
            loop!.IsExpanded = true;
            var stop = loop.Children.FirstOrDefault(c => c.CanMarkHauled);
            if (Check.That(stop is not null, "the loop has no stop to tick off"))
            {
                var marks = await HaulMarkCountAsync();
                Check.That(vm.ContractedEditor(stop!) is null, "a flown loop stop offered the courier manifest");
                await Ui.Wait(vm.MarkHauledAsync(stop!), "ticking off a loop stop", 60);
                Check.That(await HaulMarkCountAsync() > marks, "ticking off a stop recorded no haul");
            }
        }

        // Bottlenecks: the component waits on minerals nobody owns, so both are shortages.
        await Ui.Wait(vm.RefreshBottlenecksCommand!.Execute().ToTask(), "reading the bottlenecks", 60);
        Check.That(vm.SlotPressure.Count > 0, "the bottlenecks list no slot pool");
        Check.That(vm.ItemShortages.Any(s => !s.IsChild && s.Item.Contains("Mineral Alpha", StringComparison.Ordinal))
                && vm.ItemShortages.Any(s => !s.IsChild && s.Item.Contains("Mineral Bravo", StringComparison.Ordinal)),
            $"the shortages are not Mineral Alpha and Mineral Bravo: {string.Join(", ", vm.ItemShortages.Select(s => s.Item))}");
        Check.That(vm.Observations.Count > 0 && vm.Observations.All(o => o.Headline.Length > 0), "the bottleneck summary says nothing");
        foreach (var s in vm.ItemShortages.Where(s => s.CanExpand).ToList()) s.IsExpanded = true;
        await Ui.Settle(200);

        // Station Needs: the yard keeps the group, so 5,000 Mineral Alpha are wanted there against
        // what Pilot Bravo holds at the yard.
        vm.OuterTabIndex = 1;
        StationNeedRowVm? Need(long station, int type) =>
            vm.Needs.FirstOrDefault(n => !n.IsChild && n.Station.Length > 0 && n.ExpandKey == $"{station}/{type}");
        if (await Ui.Expect(() => !vm.NeedsLoading && Need(FakeWorld.Yard, FakeWorld.MinA) is not null,
                $"no need for Mineral Alpha at the yard: {vm.NeedsStatus}", 30))
        {
            var need = Need(FakeWorld.Yard, FakeWorld.MinA)!;
            var held = W.Bravo.Assets.Where(a => a.TypeId == FakeWorld.MinA).Sum(a => (long)a.Quantity);
            Check.Equal(held, need.OnHandRaw, "Mineral Alpha on hand at the yard");
            Check.That(need.TotalRaw >= 5_000 && need.ShortRaw == need.TotalRaw - held,
                $"Mineral Alpha at the yard: wanted {need.TotalRaw}, short {need.ShortRaw}, held {held}");
            foreach (var n in vm.Needs.Where(n => !n.IsChild && n.Children.Count > 0).ToList()) n.IsExpanded = true;
            await Ui.Settle(200);
        }
        vm.OuterTabIndex = 2;
        await Ui.Settle(300);

        // Final products: the rule marked final, the tab reads the component's job history.
        rules.Rules[0].IsFinal = true;
        await Ui.Expect(() => FinalRuleSaved(), "marking the rule final was not saved", 10);
        vm.OuterTabIndex = 4;
        await Ui.Until(() => !vm.FinalProductsVm.IsLoading, 20);
        await Ui.Wait(vm.FinalProductsVm.RefreshCommand.Execute().ToTask(), "reading the final products", 30);
        await Ui.Until(() => !vm.FinalProductsVm.IsLoading, 20);
        // Every component job on record that was not cancelled: the pilots' and the corporation's.
        var made = W.Alpha.Jobs.Concat(W.Bravo.Jobs).Concat(W.Corp.Jobs).Count(j => j.ProductTypeId == FakeWorld.Part && j.Status != "cancelled");
        Check.Equal(made, vm.FinalProductsVm.Jobs.Count, $"final-product jobs ({vm.FinalProductsVm.StatusText})");
        Check.That(vm.FinalProductsVm.Jobs.All(j => j.TypeId == FakeWorld.Part), "a final-product job is not for the component");
        vm.OuterTabIndex = 0;

        await WorklistTopAsync(vm);
    }

    // The worklist on a client panel: with no client, a client whose character is not in the
    // app, one with nothing to do and one with the pilot's tasks grouped by kind, as the tool
    // groups them; a group closed and opened, kept closed across a rebuild; a task opened to its
    // lines; the pilot followed as another client comes to the front.
    private static async Task PanelWorklistAsync(WorklistViewModel vm)
    {
        const string M1 = "M1";
        var pilots = new System.Collections.ObjectModel.ObservableCollection<Character>
        {
            new() { Id = FakeWorld.AlphaId, Name = "Pilot Alpha" },
            new() { Id = 9_000_999, Name = "Pilot Idle" },
        };
        var focus = new EveConsole.Services.ClientLayouts.MonitorFocus();
        using var panel = new PanelWorklistVm(vm, pilots, focus, M1);
        var opened = 0;
        panel.OpenWorklist = () => opened++;
        panel.Start();
        panel.Start();
        Check.That(panel.Note == ClientLayoutsText.WorklistNoClient && panel.LineName == ClientLayoutsText.WorklistNoClientShort && panel.Rows.Count == 0,
            $"a panel with no client: '{panel.Note}', {panel.Rows.Count} row(s)");
        await Ui.Wait(panel.OpenWorklistCommand.Execute().ToTask(), "opening the worklist from the panel");
        Check.Equal(1, opened, "the worklist opened from the panel");

        focus.Update([new(1, M1, false, "Pilot Zed")]);
        Check.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, ClientLayoutsText.WorklistNotInApp, "Pilot Zed"), panel.Note, "a client whose character is not in the app");
        Check.That(panel.Names.SequenceEqual(["Pilot Zed"]) && panel.LineName == "Pilot Zed", $"the names on the panel: {string.Join(", ", panel.Names)}");

        focus.Update([new(1, M1, false, "Pilot Zed"), new(2, M1, false, "Pilot Idle"), new(3, M1, false, "Pilot Alpha")]);
        Check.That(panel.Names.SequenceEqual(["Pilot Alpha", "Pilot Idle", "Pilot Zed"]), $"the names in order: {string.Join(", ", panel.Names)}");
        panel.SelectedName = null;
        panel.SelectedName = "Pilot Idle";
        await Ui.Expect(() => panel.SelectedName == "Pilot Idle", "choosing a pilot on the panel");
        Check.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, ClientLayoutsText.WorklistNothing, "Pilot Idle"), panel.Note, "a pilot with nothing to do");

        focus.Foreground(3);
        var mine = vm.PoolRows.Count(r => r.Item.CharacterId == FakeWorld.AlphaId);
        if (!Check.That(mine > 0, "Pilot Alpha has no tasks to show")) return;
        await Ui.Expect(() => panel.SelectedName == "Pilot Alpha" && panel.Note == "" && panel.Rows.Count > 0, $"the panel did not follow Pilot Alpha's client: '{panel.Note}'");
        var groups = panel.Rows.OfType<PanelWorklistGroupVm>().ToList();
        Check.Equal(mine, groups.Sum(g => g.Members.Count), "Pilot Alpha's tasks, grouped");
        Check.That(groups.SelectMany(g => g.Members).All(r => r.Item.CharacterId == FakeWorld.AlphaId), "a task on the panel is not Pilot Alpha's");
        Check.That(groups.Select(g => g.Label).Distinct().Count() == groups.Count && groups.All(g => g.IsExpanded),
            $"the groups: {string.Join(", ", groups.Select(g => $"{g.Label} {g.IsExpanded}"))}");
        Check.That(panel.Counts.Select(c => (c.Kind, c.Count)).SequenceEqual(groups.Select(g => (g.Label, g.Members.Count))), "the counts by kind");
        Check.Equal(groups[0].Members.Count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), groups[0].CountText, "a group's count");

        // A group closed and opened.
        var group = groups[0];
        var all = panel.Rows.Count;
        group.IsExpanded = false;
        group.IsExpanded = false;
        Check.Equal(all - group.Members.Count, panel.Rows.Count, "the rows with a group closed");
        group.IsExpanded = true;
        Check.Equal(all, panel.Rows.Count, "the rows with the group opened again");
        Check.That(panel.Rows.IndexOf(group.Members[0]) == panel.Rows.IndexOf(group) + 1, "the group's first task is not under it");

        // Closed, and kept closed when the list is rebuilt.
        group.IsExpanded = false;
        pilots.Add(new Character { Id = FakeWorld.BravoId, Name = "Pilot Bravo" });
        var again = panel.Rows.OfType<PanelWorklistGroupVm>().FirstOrDefault(g => g.Label == group.Label);
        Check.That(again is { IsExpanded: false } && again != group && !panel.Rows.Contains(again.Members[0]), "a closed group opened again when the list was rebuilt");
        again?.IsExpanded = true;

        // A task opened to its lines, and closed.
        if (panel.Rows.OfType<WorklistRowVm>().FirstOrDefault(r => !r.IsChild && r.CanExpand && r.Children.Count > 0) is { } task)
        {
            task.IsExpanded = true;
            Check.That(panel.Rows.IndexOf(task.Children[0]) == panel.Rows.IndexOf(task) + 1, $"opening '{task.Item.Title}' on the panel showed none of its lines");
            pilots.Add(new Character { Id = 9_000_998, Name = "Pilot Other" });
            var kept = panel.Rows.OfType<WorklistRowVm>().FirstOrDefault(r => r.Key == task.Key);
            Check.That(kept is { IsExpanded: true } && panel.Rows.Contains(kept.Children[0]), "an open task closed when the list was rebuilt");
            kept?.IsExpanded = false;
            Check.That(kept is null || !panel.Rows.Contains(kept.Children[0]), "closing a task left its lines");
        }
        panel.Dispose();
    }

    // The worklist as one line on a client panel: clicked, the list drops down; a click in it (a heading, a
    // task's arrow) leaves it down; a click elsewhere on the panel puts it away, but not once it is pinned,
    // nor does building the panel again; and the line puts it away, pinned or not, and lets go of it.
    // ⚠️ Headless draws a popup inside its window, so what Windows does with a popup's own window (a click
    // in the list put it behind the game client, once) can't show here: see ClientPanelWindow.BringPopupsForward.
    private static async Task PanelWorklistLineAsync(WorklistViewModel vm)
    {
        const string M1 = "M1";
        if (!vm.PoolRows.Any(r => r.Item.CharacterId == FakeWorld.AlphaId)) return;
        var focus = new EveConsole.Services.ClientLayouts.MonitorFocus();
        focus.Update([new(1, M1, false, "Pilot Alpha")]);
        focus.Foreground(1);
        var options = new EveConsole.Services.ClientLayouts.ControlOptions { WorklistMode = nameof(EveConsole.Services.ClientLayouts.WorklistControlMode.SingleLine) };
        EveConsole.Services.ClientLayouts.PlacedPanel Panel(int width) => new("p", "Panel", new(0, 0, width, 700), null,
            [new(EveConsole.Services.ClientLayouts.PlacedPartKind.Control, "line", "", new(0, 0, 600, 30),
                 Control: nameof(EveConsole.Services.ClientLayouts.PanelControlKind.Worklist), Options: options)]);

        var window = new ClientPanelWindow();
        try
        {
            window.Show(Panel(900), new PanelSurroundings(Ui.Vm, M1, focus));
            await Ui.Settle();
            PanelWorklistLine? Line() => Ui.All<PanelWorklistLine>(window).FirstOrDefault();
            PanelWorklistControl? List() => Ui.All<PanelWorklistControl>(window).FirstOrDefault();
            Button? Pin() => List() is { } l ? Ui.Named<Button>(l, "PinButton") : null;
            bool Down() => Line()?.IsDropped == true;
            async Task At(double x, double y)
            {
                window.MouseMove(new Avalonia.Point(x, y), Avalonia.Input.RawInputModifiers.None);
                window.MouseDown(new Avalonia.Point(x, y), Avalonia.Input.MouseButton.Left);
                window.MouseUp(new Avalonia.Point(x, y), Avalonia.Input.MouseButton.Left);
                await Ui.Settle();
            }
            Task OnLine() => At(300, 15);
            Task Elsewhere() => At(850, 650);

            await OnLine();
            if (!Check.That(Down() && List() is not null, "clicking the line dropped no list down")) return;
            var heading = Ui.All<Button>(List()!).FirstOrDefault(b => b.DataContext is PanelWorklistGroupVm);
            var group = heading?.DataContext as PanelWorklistGroupVm;
            await Ui.PointerClick(heading, "a heading in the dropped list");
            Check.That(group is { IsExpanded: false } && Down(), $"a click on a heading: closed {group?.IsExpanded == false}, list still down {Down()}");
            await Ui.PointerClick(Ui.All<Button>(List()!).FirstOrDefault(b => b.DataContext == group), "the heading again");
            var arrow = Ui.All<Button>(List()!).FirstOrDefault(b => b.IsVisible && b.DataContext is WorklistRowVm { IsChild: false, CanExpand: true });
            var task = arrow?.DataContext as WorklistRowVm;
            await Ui.PointerClick(arrow, "a task's arrow in the dropped list");
            Check.That(task is { IsExpanded: true } && Down(), $"a click on a task's arrow: opened {task?.IsExpanded}, list still down {Down()}");
            Ui.Shot(window, "panel-worklist-unpinned");
            await Elsewhere();
            Check.That(!Down(), "a click elsewhere on the panel left the unpinned list down");

            await OnLine();
            await Ui.PointerClick(Pin(), "the pin");
            Check.That(Line() is { IsPinned: true } && Down(), "the pin did not go in");
            Check.Equal(ClientLayoutsText.WorklistUnpin, ToolTip.GetTip(Pin()!) as string, "the pin's tip while it is in");
            Ui.Shot(window, "panel-worklist-pinned");
            await Elsewhere();
            Check.That(Down(), "a click elsewhere put the pinned list away");
            var before = Line();
            window.Show(Panel(901), new PanelSurroundings(Ui.Vm, M1, focus));
            await Ui.Expect(() => Line() is { IsPinned: true } && Line() != before && Down(), "the pinned list did not come back when the panel was built again");
            window.Hide();
            await Ui.Settle();
            Check.That(!Down(), "the pinned list stayed up without its panel");
            window.Show();
            await Ui.Expect(Down, "the pinned list did not come back with its panel");

            await Ui.PointerClick(Pin(), "the pin, to unpin");
            Check.That(Line() is { IsPinned: false } && Down(), "unpinning put the list away at once, or did not unpin it");
            await Elsewhere();
            Check.That(!Down(), "a click elsewhere left the list down after it was unpinned");

            await OnLine();
            await Ui.PointerClick(Pin(), "the pin once more");
            await OnLine();
            Check.That(Line() is { IsPinned: false } && !Down(), "the line did not put the pinned list away, or it is still pinned");
        }
        finally { window.Close(); }
    }

    // ── Corporation activity ─────────────────────────────────────────────────
    // The made-up corporation's master wallet, month by month, as the world's journal adds up;
    // the month's top ratters and industry and its one kill; the citadel's mining ledger; and the
    // standing projects: one delivery matched to the active project for it, one system matched
    // to the active clear-out, one that no project covers (left for the Worklist), a clone, an
    // edit and a delete.
    private static async Task CorpActivityAsync(Tool t)
    {
        var vm = (CorpActivityViewModel)t.Vm;
        if (!await Ui.Expect(() => vm.SelectedCorp?.Id == FakeWorld.CorpId, $"the corporation picked is {vm.SelectedCorp?.Id}, not the made-up one", 30)) return;
        await Ui.Expect(() => !vm.IsLoading && vm.WalletMonths.Count > 0, "the wallet months did not load", 60);
        // ⚠️ Loaded again here, as its Refresh button does, once any load already running is done.
        // The tab may have last loaded before the first pass brought the corporation's kill, and it
        // reloads in full only every five minutes: whether the kill was on it hung on timing, and
        // failed every build once the run grew.
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "refreshing the tab", 60);

        var journal = W.Corp.Journal.Values.SelectMany(j => j).ToList();
        foreach (var month in journal.GroupBy(j => j.Date.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)))
        {
            var row = vm.WalletMonths.FirstOrDefault(m => m.Month == month.Key);
            if (!Check.That(row is not null, $"no wallet row for {month.Key}: {string.Join(", ", vm.WalletMonths.Select(m => m.Month))}")) continue;
            decimal In(params string[] types) => (decimal)month.Where(j => types.Contains(j.RefType) && j.Amount > 0).Sum(j => j.Amount!.Value);
            decimal Out(params string[] types) => (decimal)-month.Where(j => types.Contains(j.RefType) && j.Amount < 0).Sum(j => j.Amount!.Value);
            Check.Equal(Isk(In("bounty_prizes")), row!.RattingTaxText, $"{month.Key}: ratting tax");
            Check.Equal(Isk(In("player_donation", "corporate_reward_payout")), row.DonationsText, $"{month.Key}: donations");
            Check.Equal(Isk(In("mining_tax")), row.MiningTaxText, $"{month.Key}: mining tax");
            Check.Equal(Isk(In("industry_job_tax")), row.IndustryTaxText, $"{month.Key}: industry tax");
            Check.Equal(Isk(In("contract_price")), row.ContractIncText, $"{month.Key}: contract income");
            Check.Equal(Isk(In("market_transaction")), row.MarketIncText, $"{month.Key}: market income");
            Check.Equal(Isk(Out("market_transaction")), row.MarketExpText, $"{month.Key}: market spending");
            Check.Equal(Isk(Out("corporation_account_withdrawal")), row.AcctWithdrawText, $"{month.Key}: withdrawals");
            Check.Equal(Isk(Out("project_payouts")), row.ProjectPayoutsText, $"{month.Key}: project payouts");
        }

        // A month's top ten, from the same lines: ratting by the pilot paid the bounty,
        // donations by the pilot giving.
        // ⚠️ The month the kill and the last bounty fell in, four hours ago, not the one it is now: in
        // the first hours of a month those are last month's, and this month's lists are rightly empty.
        var lately = W.Now.AddHours(-4);
        var start  = new DateTime(lately.Year, lately.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end    = start.AddMonths(1);
        vm.SelectedTop10Year  = start.Year;
        vm.SelectedTop10Month = vm.Top10Months[start.Month - 1];
        List<string> Ranked(string refType, Func<JournalEntry, long?> who) => [.. journal
            .Where(j => j.RefType == refType && j.Date >= start && j.Date < end && j.Amount > 0)
            .GroupBy(who).OrderByDescending(g => g.Sum(j => j.Amount!.Value))
            .Select(g => g.Key == FakeWorld.AlphaId ? "Pilot Alpha" : g.Key == FakeWorld.BravoId ? "Pilot Bravo" : $"{g.Key}")];
        await Ui.Expect(() => !vm.IsTop10Loading && vm.TopRatters.Count > 0, "the top ten did not load", 30);
        Check.Equal(string.Join(", ", Ranked("bounty_prizes", j => j.SecondPartyId)), string.Join(", ", vm.TopRatters.Select(r => r.CharacterName)), "the month's top ratters");
        Check.Equal(string.Join(", ", Ranked("industry_job_tax", j => j.FirstPartyId)), string.Join(", ", vm.TopIndustry.Select(r => r.CharacterName)), "the month's top industry");
        // ⚠️ Read again until the kill is there, for up to a minute. The corporation's kill reaches the
        // database when polling gets to it, and this screen was first loaded by the pass that opens
        // every tool: when polling got there after that, as on every afternoon run on 2026-12-14
        // (the kill list polled at 19:35, the screen loaded at 19:34), the lists were the ones
        // loaded before it and this failed on data the database by then held.
        for (var tries = 0; tries < 12 && !vm.TopKillers.Any(k => k.CharacterName == "Pilot Alpha"); tries++)
        {
            await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the corporation's activity again", 30);
            await Ui.Until(() => vm.TopKillers.Any(k => k.CharacterName == "Pilot Alpha"), 5);
        }
        Check.That(vm.TopKillers.Any(k => k.CharacterName == "Pilot Alpha"), $"Pilot Alpha's kill is not in the top killers: {string.Join(", ", vm.TopKillers.Select(k => k.CharacterName))}");
        Check.That(vm.KillCharRows.FirstOrDefault(k => k.CharacterName == "Pilot Alpha") is { KillsRaw: 1, LossesRaw: 0 },
            $"Pilot Alpha's kills and losses: {string.Join(", ", vm.KillCharRows.Select(k => $"{k.CharacterName} {k.KillsRaw}/{k.LossesRaw}"))}");

        foreach (var format in vm.ExportFormats)
        {
            var summary = vm.BuildMonthlySummaryExport(format.Value);
            Check.That(summary.Length > 0, $"the month's summary as {format.Label} is empty");
        }
        // In boxes: every line of the post is in one, under the section's own name, and the reader's name for it is only in the post.
        var titles = Ui.Services.GetRequiredService<CorpReportTitles>();
        await titles.SetOverrideAsync(CorpReportTitles.SummaryGroup, "income", ":moneybag: Coming in");
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the summary with another heading", 30);
        await Ui.Expect(() => vm.SummaryLines.Any(l => l.Label == ":moneybag: Coming in"), "the summary has not got its new heading", 20);
        var boxes = vm.SummaryPairs.SelectMany(s => new[] { s.Left, s.Right }).OfType<MonthSummaryBoxVm>().ToList();
        Check.Equal(vm.SummaryLines.Count, boxes.Sum(b => 1 + b.Rows.Count + (b.HasMain ? 1 : 0)), "the lines in the summary's boxes");
        Check.Equal(string.Join(", ", CorpReportTitles.SummarySections.Select(s => s.Title).Order()), string.Join(", ", boxes.Select(b => b.Title).Order()), "the summary's boxes");
        Check.That(boxes[0].MainLabel == CorpText.SummaryRowTotalIncome && boxes[0].Rows.Count == 6, $"the first box is not the income: {boxes[0].MainLabel}, {boxes[0].Rows.Count} row(s)");
        string[] lessIsBetter = [.. vm.SummaryLines.Where(l => l.LessIsBetter).Select(l => l.Label)];
        Check.Equal(string.Join(", ", [.. boxes[1].Rows.Select(l => l.Label), CorpText.SummaryRowTotalExpenses, CorpText.SummaryRowLosses, CorpText.SummaryRowIskLost]), string.Join(", ", lessIsBetter), "the lines where a fall is good");
        Check.That(new MonthSummaryLineVm { Change = "-1", LessIsBetter = true }.ChangeBrush == Palette.Good && new MonthSummaryLineVm { Change = "+1", LessIsBetter = true }.ChangeBrush == Palette.Bad
                && new MonthSummaryLineVm { Change = "-1" }.ChangeBrush == Palette.Bad && new MonthSummaryLineVm { Change = "+1" }.ChangeBrush == Palette.Good, "a change is not colored by whether it is good");
        Check.That(vm.BuildMonthlySummaryExport("Slack").Contains(":moneybag: Coming in", StringComparison.Ordinal), "the post lost the reader's heading");
        await titles.SetOverrideAsync(CorpReportTitles.SummaryGroup, "income", null);

        Check.That(vm.BuildTop10Export().Contains("Pilot Alpha", StringComparison.Ordinal) && vm.BuildTop10ExportNoIsk().Contains("Pilot Alpha", StringComparison.Ordinal),
            "the top-ten post does not name Pilot Alpha");

        // The citadel's ledger: each pilot's ore, as mined.
        await Ui.Expect(() => vm.MiningLedgerRows.Count > 0, "the mining ledger is empty", 20);
        foreach (var line in W.Corp.MiningLedger)
        {
            var who = line.CharacterId == FakeWorld.AlphaId ? "Pilot Alpha" : "Pilot Bravo";
            Check.That(vm.MiningLedgerRows.Any(r => r.CharacterName == who && r.TypeId == line.TypeId && r.Quantity == line.Quantity),
                $"the ledger has no {line.Quantity} ore for {who}: {string.Join(" | ", vm.MiningLedgerRows.Select(r => $"{r.CharacterName} {r.TypeId} {r.Quantity}"))}");
        }

        await CorpShownAsync(t.View, vm);
        await ProjectConfigurationsAsync(vm);

        // ── Standing projects ──
        vm.ShowStandingProjectsTab();
        vm.ConfirmDelete = () => Task.FromResult(true);
        var asked = new Queue<CorpStandingProject>();
        vm.ShowStandingProjectDialog = _ => Task.FromResult<CorpStandingProject?>(asked.Count > 0 ? asked.Dequeue() : null);
        async Task AddAsync(CorpStandingProject p, string what)
        {
            var before = vm.StandingProjectRows.Count;
            asked.Enqueue(p);
            await Ui.Wait(vm.AddStandingProjectCommand.Execute().ToTask(), what);
            await Ui.Expect(() => vm.StandingProjectRows.Count == before + 1, $"{what}: {vm.StandingProjectRows.Count} standing project(s), not {before + 1}", 20);
        }
        await AddAsync(new CorpStandingProject
        {
            ProjectType = "deliver_item", ItemTypeId = FakeWorld.Part, ItemTypeName = "Test Component",
            StationId = FakeWorld.Citadel, StationName = FakeWorld.CitadelName,
        }, "adding components to the citadel");
        await AddAsync(new CorpStandingProject { ProjectType = "destroy_npc", ScopeType = "system", SolarSystemId = FakeWorld.SysBravo, SolarSystemName = "Sys-Bravo" },
            "adding rats in Sys-Bravo");
        await AddAsync(new CorpStandingProject
        {
            ProjectType = "deliver_item", ItemTypeId = FakeWorld.MinA, ItemTypeName = "Mineral Alpha",
            StationId = FakeWorld.Hub, StationName = "Sys-Alpha I - Hub",
        }, "adding Mineral Alpha to the hub");

        var stock = W.Corp.Projects.First(p => p.Name == "Stock the citadel");
        var clear = W.Corp.Projects.First(p => p.Name == "Clear Sys-Bravo");
        StandingProjectRowVm? Standing(string what) => vm.StandingProjectRows.FirstOrDefault(r => r.DescriptionText.Contains(what, StringComparison.Ordinal));
        var parts = Standing("Test Component");
        Check.Equal(stock.Name, parts?.ProjectStatusText ?? "", "the components standing project matched to");
        Check.Equal((stock.ProgressDesired - stock.ProgressCurrent).ToString("N0"), parts?.RemainingText ?? "", "the components still wanted");
        var rats = Standing("Sys-Bravo");
        Check.Equal(clear.Name, rats?.ProjectStatusText ?? "", "the Sys-Bravo standing project matched to");
        Check.Equal((clear.ProgressDesired - clear.ProgressCurrent).ToString("N0"), rats?.RemainingText ?? "", "the rats still wanted");
        Check.Equal(EveConsole.Localization.CorpText.StatusProjectNotActive, Standing("Mineral Alpha")?.ProjectStatusText ?? "", "Mineral Alpha at the hub, which no project asks for");

        // Cloned, edited, deleted.
        vm.SelectedMaintainRow = Standing("Mineral Alpha");
        var count = vm.StandingProjectRows.Count;
        asked.Enqueue(new CorpStandingProject { ProjectType = "deliver_item", ItemTypeId = FakeWorld.MinB, ItemTypeName = "Mineral Bravo", StationId = FakeWorld.Hub, StationName = "Sys-Alpha I - Hub" });
        await Ui.Wait(vm.CloneStandingProjectCommand.Execute().ToTask(), "cloning a standing project");
        await Ui.Expect(() => vm.StandingProjectRows.Count == count + 1 && Standing("Mineral Bravo") is not null, "the clone is not listed", 20);
        asked.Enqueue(new CorpStandingProject { ProjectType = "deliver_item", ItemTypeId = FakeWorld.FuelBlock, ItemTypeName = "Test Fuel Block", StationId = FakeWorld.Citadel, StationName = FakeWorld.CitadelName });
        await Ui.Wait(Standing("Mineral Bravo")!.EditCommand.Execute().ToTask(), "editing the clone");
        await Ui.Expect(() => Standing("Test Fuel Block")?.ProjectStatusText == "Fuel the citadel" && Standing("Mineral Bravo") is null,
            $"the edited project is not fuel matched to 'Fuel the citadel': {Standing("Test Fuel Block")?.ProjectStatusText}", 20);
        await Ui.Wait(Standing("Test Fuel Block")!.DeleteCommand.Execute().ToTask(), "deleting a standing project");
        await Ui.Expect(() => Standing("Test Fuel Block") is null && vm.StandingProjectRows.Count == count, "the deleted standing project is still listed", 20);
        await Ui.Wait(vm.RefreshMaintainCommand.Execute().ToTask(), "refreshing the standing projects", 30);

        // Its item sent on to the standing buy orders.
        IReadOnlyList<int>? sent = null;
        vm.AddToStandingBuyOrders = ids => sent = ids;
        vm.SelectedMaintainRow = Standing("Test Component");
        await Ui.Wait(vm.AddMaintainItemToBuyOrdersCommand.Execute().ToTask(), "sending the item to the standing buy orders");
        Check.That(sent is [FakeWorld.Part], "the standing project's item was not sent to the standing buy orders");
        vm.ShowStandingProjectDialog = null;
        vm.AddToStandingBuyOrders = null;
        vm.SelectedOuterTabIndex = 0;
    }

    // What the tool shows of all that: the one period over Wallet, Mining and Killmails, the Wallet
    // tab's five choices, the figures above each list, and what is beside a pilot or a project picked.
    private static async Task CorpShownAsync(Control view, CorpActivityViewModel vm)
    {
        const int Wallet = 2, Mining = 3, Kills = 4, Projects = 5;
        string Of(IReadOnlyList<HeadlineFigure> head) => string.Join(" | ", head.Select(f => $"{f.Caption} {f.Figure} {f.Detail}"));
        DataGrid? Grid(string name) => Ui.All<DataGrid>(view).FirstOrDefault(g => TableMemory.GetName(g) == name && g.IsEffectivelyVisible);

        vm.SelectedOuterTabIndex = 0;
        await Ui.Settle();
        Check.That(!vm.ShowsPeriod && vm.ActivityHead.Count == 5, $"the last day's figures: {Of(vm.ActivityHead)}");

        // The whole year, so that every line of the made-up journal is in it.
        vm.SelectedOuterTabIndex = Wallet;
        vm.SelectedPeriod = vm.TaxPeriods[^1];
        await Ui.Expect(() => vm.WalletHead.Count == 5 && vm.WalletHead[0].Figure == IskText.ShortOrDash(vm.IncomeTypeRows.Sum(r => r.AmountRaw)),
            $"income above the wallet is not the {vm.IncomeTypeRows.Sum(r => r.AmountRaw):N0} of the list below: {Of(vm.WalletHead)}", 30);
        Check.That(vm.ShowsPeriod, "the period is not shown on the Wallet tab");
        Check.Equal(IskText.ShortOrDash(vm.ExpenseTypeRows.Sum(r => Math.Abs(r.AmountRaw))), vm.WalletHead[1].Figure, "expenses above the wallet");
        var payers = vm.RattingTaxRows.Concat(vm.IndustryTaxRows).Concat(vm.DonationRows).GroupBy(r => r.EntityId).ToList();
        Check.Equal(payers.Count.ToString("N0"), vm.WalletHead[3].Figure, "how many paid in");
        Check.Equal(payers.MaxBy(g => g.Sum(r => r.AmountRaw))!.First().Name, vm.WalletHead[4].Figure, "who paid in most");

        for (var i = 0; i < vm.WalletChoices.Count; i++)
        {
            vm.WalletChoice = i;
            await Ui.Settle();
            var grid = Grid(vm.ShowWalletTypes ? "corp_wallet_types" : "corp_wallet_payers");
            Check.That(grid is not null && Grid(vm.ShowWalletTypes ? "corp_wallet_payers" : "corp_wallet_types") is null, $"{vm.WalletChoices[i]}: not its own list alone");
            object own = i switch { 0 => vm.IncomeTypeRows, 1 => vm.ExpenseTypeRows, 2 => vm.RattingTaxRows, 3 => vm.IndustryTaxRows, _ => vm.DonationRows };
            Check.That(ReferenceEquals(grid?.ItemsSource, own), $"{vm.WalletChoices[i]}: another choice's rows");
            Check.That(vm.WalletChartTitle.Length > 0 && vm.WalletSeries.Any(), $"{vm.WalletChoices[i]}: no chart");
        }

        // A pilot picked: what they did in the period, beside the list, and still there after a refresh.
        vm.WalletChoice = 2;
        await Ui.Settle();
        var ratters = Grid("corp_wallet_payers");
        var alpha   = vm.RattingTaxRows.FirstOrDefault(r => r.EntityId == FakeWorld.AlphaId);
        if (Check.That(ratters is not null && alpha is not null, "Pilot Alpha has no ratting tax to pick"))
        {
            ratters!.SelectedItem = alpha;
            await Ui.Expect(() => vm.Details is { HasChart: true, Groups.Count: 4 }, "nothing beside the pilot picked", 20);
            string Line(string label) => vm.Details?.Groups.SelectMany(g => g.Lines).FirstOrDefault(l => l.Label == label)?.Value ?? "";
            Check.Equal("Pilot Alpha", vm.Details?.Name ?? "", "who is beside the list");
            Check.Equal(IskText.ShortOrDash(alpha!.AmountRaw), Line(CorpText.SummaryRowRattingTax), "their ratting tax");
            Check.Equal(IskText.ShortOrDash(vm.IndustryTaxRows.Where(r => r.EntityId == FakeWorld.AlphaId).Sum(r => r.AmountRaw)), Line(CorpText.SummaryRowIndustryTax), "their industry tax");
            Check.Equal("1", Line(CorpText.SummaryRowKills), "their kills");
            Check.Equal(IskText.ShortOrDash((decimal)vm.MiningLedgerRows.Where(r => r.CharacterId == FakeWorld.AlphaId).Sum(r => r.ReprocessedValue)), Line(CorpText.SummaryRowMinedValue), "what they mined");
            Check.That(Ui.All<RowDetails>(view).Any(d => d.IsEffectivelyVisible && d.Bounds.Width > 100), "the panel is not drawn");
            Check.That(vm.Details?.Portrait is not null && !vm.IsProjectShown, "the panel has no portrait, or a project's progress");

            await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "refreshing with a pilot picked", 60);
            await Ui.Expect(() => (ratters.SelectedItem as TaxPayerRowVm)?.EntityId == FakeWorld.AlphaId && vm.Details?.Name == "Pilot Alpha", "the refresh dropped the pilot picked", 10);
        }

        // Mining: a pilot's ore of one kind once, the days under Detail; leaving the Wallet closed the panel.
        vm.SelectedOuterTabIndex = Mining;
        await Ui.Settle();
        Check.That(vm.Details is null, "another tab still shows the pilot");
        Check.Equal(IskText.ShortOrDash((decimal)vm.MiningDetailRows.Sum(r => r.ReprocessedValue)), vm.MiningHead.FirstOrDefault()?.Figure ?? "", "the mined value above the ledger");
        Check.That(vm.MiningLedgerRows.GroupBy(r => (r.CharacterId, r.TypeId)).All(g => g.Count() == 1) && vm.MiningLedgerRows.Sum(r => r.Quantity) == vm.MiningDetailRows.Sum(r => r.Quantity),
            "the ledger's summary is not one line for each pilot and ore");

        vm.SelectedOuterTabIndex = Kills;
        await Ui.Settle();
        Check.That(vm.KillsHead.Count == 5 && vm.KillsHead[0].Figure == vm.KillDetailRows.Count(k => !k.IsLoss).ToString("N0"), $"the figures above the kills: {Of(vm.KillsHead)}");
        var worth = vm.KillDetailRows.Where(k => !k.IsLoss).Sum(k => k.IskValue);
        Check.That(vm.KillCharRows.FirstOrDefault(k => k.CharacterId == FakeWorld.AlphaId)?.DestroyedRaw == worth, "what Pilot Alpha destroyed is not what the kill was worth");

        // A project: its progress and who worked on it, in the same place.
        vm.SelectedOuterTabIndex = Projects;
        vm.ProjectsInnerTabIndex = 0;
        await Ui.Settle();
        Check.Equal(vm.ActiveProjects.Count.ToString("N0"), vm.ProjectsHead.FirstOrDefault()?.Figure ?? "", "active projects, above the list");
        if (vm.ActiveProjects.FirstOrDefault() is { } first)
        {
            vm.SelectedActiveProject = first;
            await Ui.Expect(() => vm.IsProjectShown && vm.Details?.Name == first.Name && vm.Details.Groups.Count > 0, "nothing beside the project picked", 20);
            Check.That(Ui.All<ProgressBar>(view).Any(b => b.IsEffectivelyVisible && Math.Abs(b.Value - first.Percent) < 0.01), "no bar for how far the project is");
        }
        vm.SelectedOuterTabIndex = 0;
        await Ui.Settle();
        Check.That(vm.Details is null && vm.SelectedProject is null, "another tab still shows the project");
        vm.SelectedPeriod = vm.TaxPeriods[1];
    }

    // A project's configuration, as the detail panel words each kind ESI has: what to deliver and
    // where (a station, a structure, an office), what to build, kill, lose, insure, mine, scan,
    // capture or repair, and for whom; a kind not known yet shown field by field; a manual
    // project with nothing to show; and a configuration that cannot be read showing nothing.
    private static async Task ProjectConfigurationsAsync(CorpActivityViewModel vm)
    {
        var sys = $$"""[ { "solar_system_id": {{FakeWorld.SysBravo}} } ]""";
        var who = $$"""[ { "character_id": {{FakeWorld.AlphaId}} }, { "corporation_id": {{FakeWorld.CorpId}} } ]""";
        var cases = new (string Type, string Inner, string[] Labels, string? Value)[]
        {
            ("deliver_item", $$"""{ "items": [ { "type_id": {{FakeWorld.MinA}} } ], "docking_locations": [ { "station_id": {{FakeWorld.Hub}} }, { "structure_id": {{FakeWorld.Citadel}} } ] }""",
                [CorpText.ConfigItems, CorpText.ConfigDestinations], null),
            ("deliver_item", $$"""{ "items": [ { "group_id": 18 } ], "office_id": 4040 }""", [CorpText.ConfigItems, CorpText.ConfigDestination], "4040"),
            ("manufacture_item", $$"""{ "items": [ { "type_id": {{FakeWorld.Hull}} } ], "docking_locations": [ { "station_id": {{FakeWorld.Hub}} } ], "owner": "corporation" }""",
                [CorpText.ConfigItems, CorpText.ConfigLocations, CorpText.ConfigOwner], "corporation"),
            ("destroy_npc", $$"""{ "locations": {{sys}} }""", [CorpText.ConfigLocations], "Sys-Bravo"),
            ("destroy_ship", $$"""{ "locations": {{sys}}, "ships": [ { "type_id": {{FakeWorld.Hull}} } ], "identities": {{who}} }""",
                [CorpText.ConfigLocations, CorpText.ConfigShipTypes, CorpText.ConfigTargets], "Pilot Alpha"),
            ("damage_ship", $$"""{ "locations": {{sys}}, "identities": [] }""", [CorpText.ConfigLocations], null),
            ("lost_ship", $$"""{ "ships": [ { "type_id": {{FakeWorld.Hull}} } ], "locations": {{sys}}, "identities": {{who}} }""",
                [CorpText.ConfigShipTypes, CorpText.ConfigLocations, CorpText.ConfigKilledBy], null),
            ("ship_insurance", $$"""{ "conflict_type": "war", "locations": [ { "region_id": {{FakeWorld.Region}} } ], "identities": {{who}} }""",
                [CorpText.ConfigConflictType, CorpText.ConfigLocations, CorpText.ConfigKilledBy], "war"),
            ("mine_material", $$"""{ "locations": [ { "constellation_id": {{FakeWorld.Constellation}} } ], "materials": [ { "type_id": {{FakeWorld.Ore}} } ] }""",
                [CorpText.ConfigLocations, CorpText.ConfigMaterials], null),
            ("salvage_wreck", $$"""{ "locations": {{sys}} }""", [CorpText.ConfigLocations], null),
            ("scan_signature", $$"""{ "locations": {{sys}}, "signatures": [ { "signature_type_id": 5 }, { "other": 1 } ] }""",
                [CorpText.ConfigLocations, CorpText.ConfigSignatureTypes], "5"),
            ("capture_fw_complex", """{ "factions": [ { "faction_id": 500001 } ], "archetypes": [ { "archetype_id": 7 } ] }""",
                [CorpText.ConfigFactions, CorpText.ConfigArchetypes], "7"),
            ("defend_fw_complex", $$"""{ "locations": {{sys}} }""", [CorpText.ConfigLocations], null),
            ("remote_repair_armor", $$"""{ "identities": {{who}} }""", [CorpText.ConfigTargets], null),
            ("remote_boost_shield", $$"""{ "locations": {{sys}} }""", [CorpText.ConfigLocations], null),
            ("earn_loyalty_points", $$"""{ "corporations": [ { "corporation_id": {{FakeWorld.CorpId}} } ] }""", [CorpText.ConfigCorporations], null),
            ("unknown", """{ "type": "something new" }""", [CorpText.ConfigSubType], "something new"),
            ("build_gate", $$"""{ "label": "Gate One", "parts": [ { "type_id": {{FakeWorld.MinA}}, "note": "x" }, 3 ], "count": 2, "empty": [] }""",
                ["label", "parts", "count"], "Gate One"),
            ("manual", "{}", [], null),
        };

        var n = 0;
        foreach (var (type, inner, labels, value) in cases)
        {
            n++;
            var project = new CorpProject
            {
                CorporationId = FakeWorld.CorpId, ProjectId = $"config-{n}", Name = $"Config {n}", State = "Completed",
                LastModified = DateTimeOffset.UtcNow, ProgressCurrent = 1, ProgressDesired = 2, ConfigType = type,
                ConfigurationJson = $$"""{ "{{type}}": {{inner}} }""",
            };
            var row = new CorpProjectRowVm(project);
            vm.SelectedHistoryProject = row;
            var what = $"a {type} project's configuration";
            await Ui.Expect(() => vm.ProjectInfoFields.Any(f => f.Value == project.Name)
                                  && vm.ProjectConfigFields.Select(f => f.Label).SequenceEqual(labels) && vm.HasProjectConfig == labels.Length > 0,
                $"{what}: {string.Join(" | ", vm.ProjectConfigFields.Select(f => $"{f.Label}={f.Value}"))}", 20);
            if (value is not null)
                Check.That(vm.ProjectConfigFields.Any(f => f.Value.Contains(value, StringComparison.Ordinal)), $"{what} does not show '{value}'");
            Check.That(row.ConfigType.Length > 0 && vm.ProjectInfoFields.Any(f => f.Value == row.ConfigType), $"{what}: the kind is not named");
            if (type == "build_gate") Check.Equal("Build Gate", row.ConfigType, "a kind not known yet, named");
        }
        Check.Equal("—", new CorpProjectRowVm(new CorpProject { Name = "No kind" }).ConfigType, "a project with no kind");

        // Unreadable, or filed under another kind: nothing shown.
        foreach (var (json, what) in new[] { ("{ not json", "an unreadable configuration"), ("""{ "manual": {} }""", "a configuration under another kind") })
        {
            var project = new CorpProject
            {
                CorporationId = FakeWorld.CorpId, ProjectId = $"config-{++n}", Name = $"Config {n}", State = "Completed",
                LastModified = DateTimeOffset.UtcNow, ConfigType = "destroy_npc", ConfigurationJson = json,
            };
            vm.SelectedHistoryProject = new CorpProjectRowVm(project);
            await Ui.Expect(() => vm.ProjectInfoFields.Any(f => f.Value == project.Name) && vm.ProjectConfigFields.Count == 0 && !vm.HasProjectConfig,
                $"{what} showed {vm.ProjectConfigFields.Count} field(s)", 20);
        }
        vm.SelectedHistoryProject = null;
    }

    // ── Planetary industry ───────────────────────────────────────────────────
    // Pilot Alpha's one colony, opened: its map drawn with the command centre and the extractor
    // and the link between them, its extractor and its command centre; the characters tab; and
    // the colony opened by id, as an Overview alert does.
    private static async Task PlanetaryIndustryAsync(Tool t)
    {
        var vm = (PlanetaryIndustryViewModel)t.Vm;
        var colonies = W.Alpha.Colonies.Count + W.Bravo.Colonies.Count;
        if (!await Ui.Expect(() => vm.Colonies.Count == colonies, $"{vm.Colonies.Count} colonies listed, not the world's {colonies}: {vm.Status}", 30)) return;
        var row = vm.Colonies.First();
        Check.Equal("Pilot Alpha", row.CharacterName, "whose colony it is");
        Check.Equal(FakeWorld.Planet, row.PlanetId, "the colony's planet");
        string Figure(string caption) => vm.Headline.FirstOrDefault(f => f.Caption == caption)?.Figure ?? "none";
        Check.That(Figure(PiText.ColColonies) == $"{colonies:N0}" && Figure(PiText.HeadStopped) != "none", $"the figures above the colonies: {string.Join(" | ", vm.Headline.Select(f => $"{f.Caption}: {f.Figure}"))}");

        vm.Selected = row;
        await Ui.Settle(200);
        Picked(t, () => vm.Details, row.Colony.PlanetTypeId, PiText.DetailDue, PiText.DetailMoney);
        Check.That(vm.Details!.OpenText == PiText.OpenColony && (row.ExtractorsLeft is > 0 and <= 100) == !row.Attention.ExtractorsStopped, $"the colony picked: its button says '{vm.Details.OpenText}', {row.ExtractorsLeft} % of its extractors' time left");
        await Ui.Wait(vm.RefreshAsync(), "reading the colonies again", 20);
        Check.That(vm.Selected is { } again && again.PlanetId == row.PlanetId && vm.Details is not null, "reading the colonies again let go of the one picked");
        await PanelClosesAsync(t, () => vm.Details);
        row = vm.Colonies.First();
        vm.Selected = row;
        vm.OpenSelected();
        var detail = vm.Detail;
        if (!Check.That(detail is not null, "opening the colony showed no detail")) return;
        Check.Equal(2, detail!.Map.Pins.Count, "pins on the colony's map (command centre and extractor)");
        Check.Equal(1, detail.Map.Links.Count, "links on the colony's map");
        Check.That(detail.HasExtractors && detail.Extractors.Count == 1, $"{detail.Extractors.Count} extractor(s), not the one running");
        Check.That(detail.CommandCenterText.Length > 0, "the colony's command centre says nothing");
        Check.That(detail.Title.Length > 0 && detail.Subtitle.Contains("Pilot Alpha", StringComparison.Ordinal), $"the detail's heading: '{detail.Title}' / '{detail.Subtitle}'");

        // CPU and powergrid are not in the made-up world for its structures, so the tab says nothing of them.
        Check.That(!detail.HasCapacity && detail.StorageAhead.Text.Length > 0, $"the colony without the structures' figures: '{detail.CpuText}', storage '{detail.StorageAhead.Text}'");
        await PiVisitsAsync(vm, t.View);
        await PiFinderAsync(vm, t.View);
        await PiPlannerAsync(vm, t.View);

        vm.ShowCharacters();
        await Ui.Expect(() => vm.Characters.Any(c => c.CharacterId == FakeWorld.AlphaId), "the characters tab does not list Pilot Alpha", 20);
        vm.ShowColony(FakeWorld.AlphaId, FakeWorld.Planet);
        await Ui.Expect(() => vm.Detail?.PlanetId == FakeWorld.Planet, "showing Pilot Alpha's colony by id did not open it", 20);
        vm.ShowColony(null, null);
        await Ui.Settle(200);
    }

    internal const int PiPlant = 900_220, PiPad = 900_221, PiInput = 900_222, PiOutput = 900_223, PiSchematic = 990,
                       PiAlgae = 900_224, PiSlag = 900_225, PiIngots = 900_226, PiDevice = 900_227;

    // ── Planetary industry: Find planets ─────────────────────────────────────
    // Two systems a jump apart, algae in one and slag in the other: what each makes, what each lacks
    // for the device neither can make, and the tab as it was left when the tool is opened again.
    private static async Task PiFinderAsync(PlanetaryIndustryViewModel vm, Control view)
    {
        var f = vm.Finder;
        vm.SelectedTabIndex = PlanetaryIndustryViewModel.TabFinder;
        string Say() => $"{f.Status} / {string.Join(" | ", f.Systems.Select(s => $"{s.SystemName} {s.JumpsText} {s.TypesText}: {s.ResultText}"))}";
        // With nothing searched for before, it starts where the colonies are.
        if (!await Ui.Expect(() => f.Systems.Count == 2, $"the systems around the colonies: {Say()}", 30)) return;
        Check.That(f.SystemText.StartsWith("Sys-Alpha", StringComparison.Ordinal) && f.Product?.Value == 0, $"the search starts at '{f.SystemText}', for '{f.Product}'");
        Check.That(f.Systems[0] is { SystemName: "Sys-Alpha", JumpsText: "0", Rank: 2 } && f.Systems[1] is { SystemName: "Sys-Bravo", JumpsText: "1", Rank: 1 }, $"what each system makes: {Say()}");
        Check.That(f.System == f.Systems[0] && f.Planets.Count == 1 && f.Planets[0] is { GivesText: "Test Algae", MakesText: "Test Biocells", PlanetType: "Temperate", ColoniesText: "Pilot Alpha" }
                   && f.Planets[0].HighTechText.Length > 0, $"the planet of Sys-Alpha: {string.Join(" | ", f.Planets.Select(p => $"{p.PlanetName} {p.PlanetType} {p.GivesText} {p.MakesText} {p.HighTechText} {p.ColoniesText}"))}");
        Check.That(f.MadeHere.Select(p => p.Name).SequenceEqual(["Test Alloy", "Test Biocells"]), $"made in Sys-Alpha: {string.Join(", ", f.MadeHere.Select(p => p.Name))}");

        f.Product = f.Products.First(p => p.Value == PiDevice);
        await Ui.Settle(200);
        Check.That(f.Needs.Contains("Test Algae", StringComparison.Ordinal) && f.Needs.Contains("Test Slag", StringComparison.Ordinal), $"what the device takes: '{f.Needs}'");
        Check.That(f.Systems[0].SystemName == "Sys-Alpha" && f.Systems[0].ResultText.Contains("Test Slag", StringComparison.Ordinal)
                   && f.Systems[1].ResultText.Contains("Test Algae", StringComparison.Ordinal) && f.Systems[1].ResultText.Contains(PiText.FinderNoHighTech, StringComparison.Ordinal), $"what each lacks for the device: {Say()}");
        if (TopLevel.GetTopLevel(view) is { } window) Ui.Shot(window, "pi-finder");
        f.CompleteOnly = true;
        await Ui.Settle(100);
        Check.That(f.Systems.Count == 0 && f.Planets.Count == 0 && f.MadeHeading.Length == 0, $"no system makes the device: {Say()}");

        f.Product = f.Products.First(p => p.Value == PiIngots);
        await Ui.Settle(200);
        Check.That(f.Systems.Count == 1 && f.Systems[0] is { SystemName: "Sys-Bravo", Fewest: 1 } && f.Planets.Count == 1 && f.Planets[0].RadiusText == $"{4_200:N0}", $"only Sys-Bravo makes ingots: {Say()}");
        f.CompleteOnly = false;
        f.LookFor(new PiFinderProductRow(PiOutput, "", "", 1));
        Check.That(f.Product?.Value == PiOutput && f.Systems is [{ SystemName: "Sys-Alpha", Fewest: 1 }, _], $"looking for the alloy: {Say()}");

        f.Jumps = 0;
        await Ui.Expect(() => f.Systems.Count == 1, $"no jumps away is the system itself: {Say()}", 20);
        f.SearchText = "sys-b";
        await Ui.Expect(() => f.ShowSuggestions && f.Suggestions.Count == 1, $"typing a system: {f.Suggestions.Count} suggestion(s)", 20);
        await Ui.Wait(f.TakeFirstCommand.Execute().ToTask(), "taking the first suggestion");
        await Ui.Expect(() => f.Systems is [{ SystemName: "Sys-Bravo" }] && f.SearchText.Length == 0 && !f.ShowSuggestions, $"around Sys-Bravo: {Say()}", 20);
        f.Region = f.Regions.First(r => r.Value == FakeWorld.Region);
        await Ui.Expect(() => f.Systems.Count == 2 && !f.AroundSystem && f.Systems.All(s => s.JumpsText.Length == 0), $"the whole region: {Say()}", 20);

        // Kept on this PC: a copy of the tool opens on the same search.
        Check.Equal($"{PiOutput},{FakeWorld.Region},{FakeWorld.SysBravo},0,0", UiState.Get(UiState.PiFinder), "the search as it is kept");
        UiState.Set(UiState.PiFinder, null);
    }

    // ── Planetary industry: Visits ───────────────────────────────────────────
    // Pilot Alpha's second colony, a factory planet saved an hour and a half ago with 200 biocells,
    // forty an hour: two cycles have drawn theirs, and it runs dry three and a half hours from now.
    // That is the time to log in by. Then 960 a day, less what is there at the time chosen.
    private static async Task PiVisitsAsync(PlanetaryIndustryViewModel vm, Control view)
    {
        const int planet = FakeWorld.Planet + 1;
        var saved = DateTimeOffset.UtcNow.AddMinutes(-90);
        var layout = new EsiPlanetLayout(
            [],
            [
                new EsiPlanetPin(1, FakeWorld.CommandCenter, 1.2, 0.4, null, null, null, null, [], null, null),
                new EsiPlanetPin(2, PiPlant, 1.21, 0.41, PiSchematic, null, null, null, [], null, null),
                new EsiPlanetPin(3, PiPad, 1.22, 0.42, null, null, null, null, [new EsiPlanetContent(PiInput, 200)], null, null),
            ],
            [new EsiPlanetRoute(1, 3, 2, PiInput, 40, null), new EsiPlanetRoute(2, 2, 3, PiOutput, 5, null)]);
        // In the made-up world as well as stored: the poll may come round while this runs, and what
        // the game does not list it takes away.
        var known = new Colony(planet, "temperate", FakeWorld.SysAlpha, FakeWorld.AlphaId, saved.UtcDateTime, 3, 1);
        W.Layouts[planet] = layout;
        W.Alpha.Colonies.Add(known);
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var colony = new PlanetaryColony { CharacterId = FakeWorld.AlphaId, PlanetId = planet, PlanetType = "temperate", SolarSystemId = FakeWorld.SysAlpha,
                                               LastUpdate = saved, NumPins = 3, UpgradeLevel = 1 };
            db.EsiPlanetaryColonies.Add(colony);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await EveConsole.Services.Pi.PiLayoutStore.ReplaceAsync(db, colony, layout, null, saved);
        }

        var v = vm.Visits;
        PiVisitRow? Row() => v.Visits.FirstOrDefault(r => r.PlanetName.Length > 0 && r.BringText.Contains("Test Biocells", StringComparison.Ordinal));
        long Bring() => v.Bring.FirstOrDefault(g => g.TypeId == PiInput)?.Units ?? 0;
        v.Days = 7;
        vm.SelectedTabIndex = PlanetaryIndustryViewModel.TabVisits;
        await Ui.Wait(vm.RefreshAsync(), "reading the colonies with the factory planet", 30);
        await Ui.Expect(() => Bring() == 7 * 960, $"a login when the factory runs dry: {Bring()} biocells to bring, not seven days of 960", 20);
        var dry = saved.AddHours(5);
        Check.That(v.Coming.Count == 2 && Math.Abs((v.Coming[0].At - dry).TotalSeconds) < 2 && v.Coming[0].SureText == PiText.TimeEstimate && v.Coming[1].SureText == PiText.TimeExact,
            $"what is coming: {string.Join(" | ", v.Coming.Select(c => $"{c.WhenText} {c.What} {c.SureText}"))}");
        Check.That(v.LogInByText.Contains(v.Coming[0].WhenText, StringComparison.Ordinal) && v.LogInByText.Contains("Pilot Alpha", StringComparison.Ordinal), $"the time to log in by: '{v.LogInByText}'");
        Check.Equal(2, v.Visits.Count, "planets with something to do in seven days: the factory and the extractor");
        Check.That(Row() is { RestartText.Length: 0 } factory && factory.TakeOffText.Contains("Test Alloy", StringComparison.Ordinal), $"the factory's visit: take off '{Row()?.TakeOffText}'");
        Check.That(v.Fetch.SingleOrDefault(g => g.TypeId == PiOutput)?.Units == 25, $"alloys to take off after five cycles: {v.Fetch.FirstOrDefault(g => g.TypeId == PiOutput)?.Units}");
        Check.That(v.Bring[0].Missing == 7 * 960 && v.BringTotal.Length > 0, $"nobody owns any: {v.Bring[0].MissingText} missing, total '{v.BringTotal}'");
        await Ui.Settle(300);
        if (TopLevel.GetTopLevel(view) is { } window)
        {
            Ui.Shot(window, "pi-visits");
            if (Ui.Named<Button>(view, "CopyBring") is { } copy)
            {
                copy.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Ui.Settle(200);
                Check.Equal("Test Biocells\t6720", (await window.Clipboard!.TryGetTextAsync() ?? "").Trim(), "the copied list");
            }
            else Check.Fail("no button to copy what to bring");
        }

        v.Days = 1;
        await Ui.Expect(() => Bring() == 960 && v.Visits.Count == 1, $"for one day: {Bring()} biocells, {v.Visits.Count} planet(s)", 20);
        await Ui.Wait(v.NowCommand.Execute().ToTask(), "planning for now");
        await Ui.Expect(() => Bring() == 960 - 120, $"now, with 120 still there: {Bring()} biocells", 20);
        v.Date = DateTimeOffset.Now.AddDays(-3);
        await Ui.Settle(400);
        Check.Equal(840L, Bring(), "a time already past counts as now");
        v.Date = new DateTimeOffset(DateTimeOffset.Now.AddDays(1).Date);
        await Ui.Expect(() => Bring() == 960 && v.Visits.Count == 2, $"tomorrow, for one day: {Bring()} biocells, {v.Visits.Count} planet(s)", 20);
        await Ui.Wait(v.LogInByCommand.Execute().ToTask(), "back to the time to log in by");
        await Ui.Expect(() => v.Visits.Count == 1, "back at the time to log in by, still tomorrow's visits", 20);
        v.Character = v.Characters.Last();
        await Ui.Expect(() => v.Visits.All(r => r.CharacterName == "Pilot Alpha"), "one character's visits list another's", 10);
        v.Days = 7;
        await Ui.Settle(300);

        // The colony itself: its storage over time, and what its structures take.
        vm.ShowColony(FakeWorld.AlphaId, planet);
        if (await Ui.Expect(() => vm.Detail?.PlanetId == planet, $"the factory planet did not open: {string.Join(", ", vm.Colonies.Select(c => c.PlanetId))} listed, {vm.Detail?.PlanetId} open; {vm.Status}", 20))
        {
            var d = vm.Detail!;
            Check.That(d.HasCapacity && d.CpuText.Contains($"{4_100:N0}", StringComparison.Ordinal) && d.CpuText.Contains($"{7_057:N0}", StringComparison.Ordinal)
                       && d.PowerText.Contains($"{1_400:N0}", StringComparison.Ordinal) && d.FirstText.StartsWith(PiText.CapacityCpuFirst, StringComparison.Ordinal),
                $"CPU and powergrid: '{d.CpuText}' '{d.PowerText}' '{d.FirstText}'");
            Check.That(d.StorageAhead is { HasChart: true, HasLegend: false, IsFull: false } && d.StorageAhead.Text == PiText.StorageNeverFills, $"the storage ahead: '{d.StorageAhead.Text}'");
            await Ui.Settle(400);
            if (TopLevel.GetTopLevel(view) is { } shown)
            {
                Ui.Named<Control>(view, "StorageChart")?.BringIntoView();
                await Ui.Settle(300);
                Ui.Shot(shown, "pi-storage-ahead");
            }
            await PiTemplatesAsync(vm, view);
        }

        W.Alpha.Colonies.Remove(known);
        W.Layouts.TryRemove(planet, out _);
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            await EveConsole.Services.Pi.PiLayoutStore.DeleteAsync(db, FakeWorld.AlphaId, planet);
            await db.EsiPlanetaryColonies.Where(c => c.PlanetId == planet).ExecuteDeleteAsync();
        }
        await Ui.Wait(vm.RefreshAsync(), "reading the colonies without the factory planet", 30);
    }

    // ── Standing buy orders ──────────────────────────────────────────────────
    // Mineral Alpha kept bought at the hub, where Pilot Alpha's buy order for it stands: matched,
    // with what it has left. The component, which nobody bids for there: missing. Mineral Bravo
    // sent over as another tool does, landing at the hub too; moved by an edit, then deleted.
    private static async Task StandingBuyOrdersAsync(Tool t)
    {
        var vm = (StandingBuyOrdersViewModel)t.Vm;
        vm.ConfirmDelete = () => Task.FromResult(true);
        var asked = new Queue<StandingBuyOrder>();
        vm.ShowDialog = _ => Task.FromResult<StandingBuyOrder?>(asked.Count > 0 ? asked.Dequeue() : null);
        StandingBuyOrderRowVm? Row(int type) => vm.Rows.FirstOrDefault(r => r.TypeId == type);
        async Task AddAsync(int type, string name)
        {
            asked.Enqueue(new StandingBuyOrder { TypeId = type, TypeName = name, LocationId = FakeWorld.Hub, LocationName = "Sys-Alpha I - Hub" });
            await Ui.Wait(vm.AddCommand.Execute().ToTask(), $"adding {name}");
            await Ui.Expect(() => Row(type) is not null, $"{name} is not listed after adding it: {vm.StatusText}", 20);
        }
        await AddAsync(FakeWorld.MinA, "Mineral Alpha");
        await AddAsync(FakeWorld.Part, "Test Component");

        var bid = W.Alpha.Orders.Concat(W.Bravo.Orders).Single(o => o.TypeId == FakeWorld.MinA && o.IsBuyOrder == true && o.LocationId == FakeWorld.Hub);
        Check.Equal($"{bid.VolumeRemain:N0} / {bid.VolumeTotal:N0}", Row(FakeWorld.MinA)?.Remaining ?? "", "Mineral Alpha's standing order: what is left");
        Check.That(Row(FakeWorld.MinA)?.Status != EveConsole.Localization.MarketText.OrderStateMissing, "Mineral Alpha's standing order is not matched to Pilot Alpha's bid");
        Check.Equal(EveConsole.Localization.MarketText.OrderStateMissing, Row(FakeWorld.Part)?.Status ?? "", "the component's standing order, which nobody bids for");

        string? Above(string caption) => vm.Headline.FirstOrDefault(f => f.Caption == caption)?.Figure;
        Check.Equal($"{vm.Rows.Count(r => r.Status == EveConsole.Localization.MarketText.OrderStateMissing):N0}", Above(EveConsole.Localization.MarketText.OrderStateMissing), "missing orders above the list");
        Check.Equal(IskText.Short(bid.Escrow ?? 0), Above(EveConsole.Localization.MarketText.OrdersIskEscrow), "ISK in escrow above the list");
        vm.Selected = Row(FakeWorld.MinA);
        await Ui.Settle(300);
        Picked(t, () => vm.Details, FakeWorld.MinA, EveConsole.Localization.MarketText.DetailThisOrder, EveConsole.Localization.MarketText.StandDetailWorth);
        await Ui.Expect(() => vm.Details?.Groups.Any(g => g.Title == EveConsole.Localization.MarketText.DetailBestBuys) == true, "no bids at the station beside the order picked");
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "refreshing with an order picked", 30);
        Check.That(vm.Selected?.TypeId == FakeWorld.MinA && vm.Details?.TypeId == FakeWorld.MinA, "a refresh lets go of the order picked");
        await PanelClosesAsync(t, () => vm.Details);
        Check.That(vm.Selected is null, "the order is still picked once its panel is closed");

        var added = await vm.AddItemsAsync([FakeWorld.MinB], o => Task.FromResult<StandingBuyOrder?>(o));
        Check.That(added is not null, "sending Mineral Bravo over added nothing");
        if (await Ui.Expect(() => Row(FakeWorld.MinB) is not null, "Mineral Bravo, sent from another tool, is not listed", 20))
        {
            Check.Equal("Sys-Alpha I - Hub", Row(FakeWorld.MinB)!.LocationName, "where Mineral Bravo landed (the last order's station)");
            vm.Selected = Row(FakeWorld.MinB);
            // The dialog edits the order it is given, as the real one does.
            vm.ShowDialog = o => { if (o is not null) { o.LocationId = FakeWorld.Yard; o.LocationName = "Sys-Bravo I - Yard"; } return Task.FromResult(o); };
            await Ui.Wait(vm.EditCommand.Execute().ToTask(), "moving Mineral Bravo to the yard");
            await Ui.Expect(() => Row(FakeWorld.MinB)?.LocationName == "Sys-Bravo I - Yard", $"Mineral Bravo is at {Row(FakeWorld.MinB)?.LocationName}, not the yard", 20);
            vm.Selected = Row(FakeWorld.MinB);
            await Ui.Wait(vm.DeleteCommand.Execute().ToTask(), "deleting Mineral Bravo");
            await Ui.Expect(() => Row(FakeWorld.MinB) is null, "Mineral Bravo is still listed after deleting it", 20);
        }
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "refreshing the standing buy orders", 30);
        vm.ShowDialog = null;
        vm.ConfirmDelete = null;
    }

    /// <summary>ISK as the corporation's wallet months show it.</summary>
    private static string Isk(decimal v)
    {
        if (v == 0) return "—";
        var abs = Math.Abs(v);
        if (abs >= 1_000_000_000m) return $"{v / 1_000_000_000m:F2}B";
        if (abs >= 1_000_000m)     return $"{v / 1_000_000m:F2}M";
        if (abs >= 1_000m)         return $"{v / 1_000m:F1}K";
        return $"{v:N0}";
    }

    private static bool FinalRuleSaved()
    {
        using var db = Ui.Db.CreateDbContext();
        return db.WorklistInvRules.Any(r => r.IsFinalProduct);
    }

    private static async Task<int> HaulMarkCountAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        return await db.HaulMarks.CountAsync();
    }
}
