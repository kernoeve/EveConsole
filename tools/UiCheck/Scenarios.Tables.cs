using Avalonia.Controls;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Views;

// ── Tables that stay as they were left ───────────────────────────────────────
// Guards the order, widths and hidden columns of a table coming back when its tool is opened again, and going back to how
// they were when asked.
static partial class Scenarios
{
    private static async Task TablesRemember()
    {
        const string kept = "table.trade";
        UiState.Set(kept, null);
        async Task<DataGrid?> Open()
        {
            Ui.CloseTool("trade");
            var (_, view, _) = await Ui.OpenTool("trade");
            await Ui.Settle(300);
            return view is null ? null : Ui.All<DataGrid>(view).FirstOrDefault(g => TableMemory.GetName(g) == "trade");
        }
        static string Say(DataGrid g) => string.Join(",", g.Columns.OrderBy(c => c.DisplayIndex).Select(c => $"{c.SortMemberPath}{(c.IsVisible ? "" : "-")}:{c.Width.Value:0}"));
        static DataGridColumn Of(DataGrid g, string sort) => g.Columns.Single(c => c.SortMemberPath == sort);
        static MenuItem Item(ContextMenu m, string header) => m.Items.OfType<MenuItem>().Single(i => i.Header as string == header);
        static void Click(MenuItem i) => i.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        if (await Open() is not { } grid) { Check.Fail("Trade Opportunities has no table that is remembered"); return; }
        var first = Say(grid);
        Check.That(grid.CanUserReorderColumns && UiState.Get(kept) is null, "columns can't be moved, or something is kept before anything was changed");

        // Hidden from the list of columns, as the button and a right-click on the headers show it.
        var menu = TableMemory.MenuOf(grid)!;
        var margin = Item(menu, IndustryText.ColMargin);
        margin.IsChecked = false; Click(margin);
        Check.That(!Of(grid, "Margin").IsVisible, "unticking a column leaves it shown");
        // Wider, and one moved to the front: kept when the next thing is.
        Of(grid, "TypeName").Width = new DataGridLength(333);
        Of(grid, "TotalProfit").DisplayIndex = 0;
        var units = Item(menu, MarketText.ColQty);
        units.IsChecked = false; Click(units);
        var left = Say(grid);

        if (await Open() is not { } again) { Check.Fail("Trade Opportunities did not open again"); return; }
        Check.That(!ReferenceEquals(again, grid), "it is the same table, so nothing is shown by this");
        Check.Equal(left, Say(again), "the table as it was left");
        Check.That(Of(again, "TotalProfit").DisplayIndex == 0 && !Of(again, "Margin").IsVisible && Math.Abs(Of(again, "TypeName").Width.Value - 333) < 1, $"what was changed: {Say(again)}");

        // The last column can't be hidden: there would be no header to bring one back from.
        var all = TableMemory.MenuOf(again)!;
        foreach (var i in all.Items.OfType<MenuItem>().Where(i => i.ToggleType == MenuItemToggleType.CheckBox && i.IsChecked).ToList())
            if (i.IsEnabled) { i.IsChecked = false; Click(i); }
        Check.Equal(1, again.Columns.Count(c => c.IsVisible), "columns left when all are unticked");

        Click(Item(all, CommonText.ColumnsReset));
        Check.Equal(first, Say(again), "the table put back");
        Check.That(UiState.Get(kept) is null, "something is still kept once the columns are put back");

        // What is kept can be anything by the time it is read.
        UiState.Set(kept, "{\"Order\":[\"gone\",\"TotalProfit\"],\"Widths\":{\"TypeName\":\"wide\"}}");
        if (await Open() is { } odd)
            Check.That(odd.Columns.Count(c => c.IsVisible) == again.Columns.Count(c => c.IsVisible) && Of(odd, "TypeName").Width.Value > 0, $"a layout with columns that are gone: {Say(odd)}");
        UiState.Set(kept, "not a layout");
        if (await Open() is { } bad) Check.Equal(first, Say(bad), "the table with a layout that can't be read");
        UiState.Set(kept, null);
        Ui.CloseTool("trade");
        foreach (var (tool, tab, name) in new[] { ("industry_opps", IndustryText.OppsTabDetail, "industry_opps"), ("sales_tracker", SalesText.TabDetail, "sales_tracker"), ("contracts", null, "contracts"),
                     ("contracts", MarketText.TabPublic, "contracts_public"), ("inv_levels", null, "inv_levels"),
                     ("industry", null, "industry"), ("standing_buy_orders", null, "standing_buy_orders"), ("order_tracker", null, "order_tracker"), ("assets", null, "assets"),
                     ("market_levels", null, "market_levels"), ("corp_structures", null, "corp_structures"), ("wallet", FinanceText.TabJournal, "wallet_journal"),
                     ("wallet", FinanceText.TabMarketTransactions, "wallet_transactions"), ("planetary_industry", null, "pi_colonies"),
                     ("characters", null, "characters"), ("mercenary_dens", null, "mercenary_dens"), ("sale_list_build", null, "sale_listing"), ("sale_posting", null, "sale_posting"),
                     ("lp_market_values", null, "lp_values"), ("structure_browser", null, "structures") })
            await TableRemembers(tool, tab, name);
    }

    /// <summary>Another tool's table: every column can be told from the others in its list, and one hidden stays so until put back.</summary>
    private static async Task TableRemembers(string tool, string? tab, string name)
    {
        var kept = $"table.{name}";
        UiState.Set(kept, null);
        async Task<DataGrid?> Open()
        {
            Ui.CloseTool(tool);
            var (_, view, _) = await Ui.OpenTool(tool);
            if (view is null) return null;
            if (tab is not null) await Ui.SelectTab(view, tab);
            await Ui.Settle(300);
            var table = Ui.All<DataGrid>(view).FirstOrDefault(g => TableMemory.GetName(g) == name);
            // Assets has its columns from what was read.
            if (table is not null) await Ui.Expect(() => table.Columns.Count > 3, $"{name}: no columns", 20);
            return table;
        }
        static string Say(DataGrid g) => string.Join(",", g.Columns.Select(c => $"{c.DisplayIndex}{(c.IsVisible ? "" : "-")}"));
        static List<MenuItem> Ticks(DataGrid g) => [.. TableMemory.MenuOf(g)!.Items.OfType<MenuItem>().Where(i => i.ToggleType == MenuItemToggleType.CheckBox)];

        if (await Open() is not { } grid) { Check.Fail($"{name}: no table that is remembered"); return; }
        var first  = Say(grid);
        var titles = Ticks(grid).Select(i => i.Header as string ?? "").ToList();
        Check.That(titles.Count == grid.Columns.Count && titles.All(h => h.Length > 0) && titles.Distinct().Count() == titles.Count, $"{name}: the list of its {grid.Columns.Count} columns: {string.Join(", ", titles)}");
        var last = Ticks(grid)[^1];
        last.IsChecked = false;
        last.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        grid.Columns[^2].DisplayIndex = 1;
        var next = Ticks(grid)[^3];
        next.IsChecked = false;
        next.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        var left = Say(grid);
        Check.That(left != first && UiState.Get(kept) is not null, $"{name}: hiding and moving columns did nothing, or isn't kept: {left}");

        if (await Open() is not { } again) { Check.Fail($"{name}: did not open again"); return; }
        Check.Equal(left, Say(again), $"{name}: the table as it was left");
        var reset = TableMemory.MenuOf(again)!.Items.OfType<MenuItem>().Single(i => i.Header as string == CommonText.ColumnsReset);
        reset.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Check.Equal(first, Say(again), $"{name}: the table put back");
        UiState.Set(kept, null);
        Ui.CloseTool(tool);
    }
}
