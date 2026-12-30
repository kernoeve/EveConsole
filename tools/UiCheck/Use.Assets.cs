using Avalonia.Controls;
using EveConsole.ViewModels;
using EveConsole.Views;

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

        vm.GroupBy = vm.GroupByChoices.First(c => c.Value == AssetGroupBy.None);
        await Ui.Expect(() => vm.DisplayRows.Count > 0 && vm.DisplayRows.All(r => r is not AssetGroupRow), "no grouping still shows groups", 20);
    }
}
