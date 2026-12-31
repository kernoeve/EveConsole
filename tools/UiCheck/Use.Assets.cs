using Avalonia.Controls;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;

// ── Assets, grouped ──────────────────────────────────────────────────────────
// Guards the arrow each group opens by: drawn, whole, and turning as the group opens. It was once shortened to
// nothing by the tables' own style, and the groups looked like plain rows.
static partial class Use
{
    private static async Task AssetsAsync(Tool t)
    {
        var vm   = (AssetBrowserViewModel)t.Vm;
        var grid = Ui.Named<DataGrid>(t.View, "AssetGrid")!;
        List<TextBlock> Arrows(string arrow) => [.. Ui.All<TextBlock>(grid).Where(b => b.IsEffectivelyVisible && b.Text == arrow)];
        // Shortened to nothing it is still there, with its text, and its line is empty.
        bool Drawn(TextBlock b) => b.Bounds.Height > 0 && b.TextLayout.TextLines.All(l => l.Length > 0);

        // A corporation's office with a stack in its first division, taken out again at the end.
        const long office = 1_050_000_090_001, station = 60_900_001;
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            CharacterAsset Row(long id, int type, int quantity, long at, string atType, string flag, bool single) => new()
            {
                ItemId = id, OwnerId = FakeWorld.CorpId, OwnerType = "corporation", TypeId = type, Quantity = quantity,
                LocationId = at, LocationType = atType, LocationFlag = flag, IsSingleton = single,
                RootLocationId = station, RootLocationType = "station",
            };
            db.EsiAssets.AddRange(Row(office, 27, 1, station, "station", "OfficeFolder", true),
                                  Row(office + 1, FakeWorld.MinA, 77, office, "item", "CorpSAG1", false));
            await db.SaveChangesAsync();
        }

        var scope = vm.Scope;
        vm.Scope = vm.ScopeOptions.First(s => s.Key == "all");   // the corporation is not marked personal
        vm.GroupBy = vm.GroupByChoices.First(c => c.Value == AssetGroupBy.Location);
        await Ui.Expect(() => vm.DisplayRows.Count > 0 && vm.DisplayRows.All(r => r is AssetGroupRow), "grouping by location shows no groups", 20);
        await Ui.Expect(() => Arrows("▸").Count > 0, "the groups have no arrow");
        Check.That(Arrows("▸").All(Drawn), "a closed group's arrow is not drawn");
        Ui.Shot(t.Window, "assets-grouped");

        var rows = vm.DisplayRows.Count;
        vm.ToggleGroup((AssetGroupRow)vm.DisplayRows[0]);
        await Ui.Expect(() => vm.DisplayRows.Count > rows && Arrows("▾").Count == 1, "opening a group does not turn its arrow");
        Check.That(Arrows("▾").All(Drawn), "an open group's arrow is not drawn");
        vm.ExpandAll();
        await Ui.Expect(() => vm.DisplayRows.Any(r => r is not AssetGroupRow), "Expand all shows no items");
        await Ui.Settle(300);
        Ui.Shot(t.Window, "assets-grouped-open");

        // A running job's rows are in no hangar: under a group of their own, not loose among the divisions. An office is
        // no row at all, since its divisions are shown in its place.
        AssetGroupRow? group = null;
        var jobs = 0;
        var stacked = false;
        foreach (var row in vm.DisplayRows)
        {
            if (row is AssetGroupRow g) { group = g; continue; }
            if (row["Flag"] == AssetText.IndustryJobFlag)
            {
                jobs++;
                Check.That(group!.Key.EndsWith("/jobs", StringComparison.Ordinal), $"{row["Type Name"]} of a running job is under '{group.Key}'");
            }
            stacked |= row["Quantity"] == "77" && group!.Key.EndsWith("CorpSAG1", StringComparison.Ordinal);
            Check.That(row["Flag"] != "OfficeFolder", "an office is listed beside its own divisions");
        }
        Check.That(jobs > 0, "no running job's rows to group");
        Check.That(stacked, "the stack in the office's first division is not under that division");
        await using (var db = await Ui.Db.CreateDbContextAsync())
            await db.EsiAssets.Where(a => a.ItemId == office || a.ItemId == office + 1).ExecuteDeleteAsync();

        vm.Scope = scope;
        vm.GroupBy = vm.GroupByChoices.First(c => c.Value == AssetGroupBy.None);
        await Ui.Expect(() => vm.DisplayRows.Count > 0 && vm.DisplayRows.All(r => r is not AssetGroupRow), "no grouping still shows groups", 20);
        await Ui.UntilNotBusy(vm, 20);
        await Ui.Settle(300);

        // The ids are there for who asks, and what the list comes to is above it.
        DataGridColumn Column(string tag) => grid.Columns.First(c => c.Tag as string == tag);
        Check.That(!Column("Item Id").IsVisible && Column("Type Name").IsVisible, "the ids are shown to start with");
        var tick = TableMemory.MenuOf(grid)!.Items.OfType<MenuItem>().First(i => i.Header as string == AssetBrowserViewModel.ColumnLabel("Item Id"));
        void Tick(bool on) { tick.IsChecked = on; tick.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); }
        Tick(true);
        Check.That(Column("Item Id").IsVisible && UiState.Get("table.assets")?.Contains("Item Id") == true, "an id ticked is not shown, or not kept");
        Tick(false);
        Check.That(vm.HasHeadline && vm.Headline.Any(f => f.Caption == EveConsole.Localization.AssetsText.AssetColTotalValue), "nothing above the assets");

        var stack = vm.DisplayRows.First(r => r["Type Id"] == FakeWorld.MinA.ToString(System.Globalization.CultureInfo.InvariantCulture));
        vm.Pick(stack);
        await Ui.Settle(200);
        Picked(t, () => vm.Details, FakeWorld.MinA, EveConsole.Localization.AssetsText.AssetsDetailStack);
        await Ui.Expect(() => vm.Details?.Groups.Any(g => g.Title == EveConsole.Localization.AssetsText.InvDetailWhere && g.Lines.Count > 1) == true, "the panel does not say where else the item is");
        await PanelClosesAsync(t, () => vm.Details);
    }
}
