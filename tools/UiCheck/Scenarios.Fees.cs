using Avalonia.Controls;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.Extensions.DependencyInjection;

// ── Profit after what selling took ───────────────────────────────────────────
// Guards the Sales Tracker's fees and its Acquisition cost basis on screen, the rates typed in Industry Opportunities
// being the ones Trade Opportunities shows, and the Production Calculator's own two percentages coming off its profit.
static partial class Scenarios
{
    /// <summary>One cheap order in front of dearer ones: what they cost together, a mark that says why the row wants checking,
    /// and the box that leaves such rows out.</summary>
    private static async Task TradeMarks()
    {
        const int item = 990_321, config = 990_321;
        const long source = 1_099_900_000_321, dest = 1_099_900_000_322;
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.SdeTypes.Add(new SdeType { TypeId = item, GroupId = 990_311, Name = "Harness Cargo", Published = true, PortionSize = 1, Volume = 5 });
            foreach (var (id, at, buy, price, units) in new (long, long, bool, double, int)[]
                     { (1, source, false, 100, 1), (2, source, false, 900, 50), (3, source, false, 990, 50), (4, dest, true, 1_000, 200) })
                db.MarketRawOrders.Add(new MarketRawOrder
                {
                    ConfigId = config, OrderId = 990_321_000 + id, TypeId = item, IsBuyOrder = buy, Price = price, VolumeRemain = units, VolumeTotal = units,
                    MinVolume = 1, LocationId = at, Range = "station", Issued = DateTimeOffset.UtcNow, Duration = 90, FetchedAt = DateTimeOffset.UtcNow.AddMinutes(-12),
                });
            await db.SaveChangesAsync();
        }
        await Ui.Services.GetRequiredService<SellingCosts>().SetAsync(5, 0);
        Ui.CloseTool("trade");
        var (window, view, found) = await Ui.OpenTool("trade");
        if (found is not TradeOpportunitiesViewModel vm || view is null || window is null) { Check.Fail("Trade Opportunities did not open"); return; }
        await vm.InitializeAsync();
        vm.SourceStation = vm.Stations.Single(s => s.LocationId == source);
        vm.DestinationStation = vm.Stations.Single(s => s.LocationId == dest);
        vm.CalculateCommand.Execute().Subscribe();
        await Ui.Expect(() => vm.Results.Count == 1, $"the trade is not listed: {vm.StatusText}");
        Check.Equal("51 for 45100", string.Join("|", vm.Results.Select(r => $"{r.Quantity} for {r.TotalCost:0}")), "what is taken: nothing at 990 for 950");
        Check.That(vm.Results[0].HasDoubts, "a price with no history is not marked");
        Check.That(Ui.All<TextBlock>(view).Any(t => t.Text == "⚠" && t.IsEffectivelyVisible && t.FontSize == 12), "the mark does not show");
        // What it comes to, above the list: 51 sold at 1,000 less 5% tax, for 45,100.
        Check.That(vm.Headline is [{ Figure: "3.4K", IsGood: true }, { Figure: "45.1K" }, { Figure: "7.4%" }, { Filled: > 0 and < 0.01 }, { TypeId: item, Figure: "Harness Cargo", Gain: "3.4K" }, { IsWarn: true }],
                   $"the figures above the list: {string.Join(" | ", vm.Headline.Select(f => $"{f.Caption} {f.Figure} {f.Detail}{f.Gain}"))}");
        Check.That(Ui.All<TextBlock>(view).Any(t => t.Text == "45.1K" && t.IsEffectivelyVisible && t.FontSize == EveConsole.Themes.FontSizes.Figure), "the figures are not drawn above the list");
        Check.Equal(2, Ui.All<TypeIcon>(view).Count(i => i.TypeId == item && i.IsEffectivelyVisible), "the item's picture, in its row and beside its name above");
        Ui.Shot(window, "scenario-trade-marks");
        Check.That(vm.PricesRead.Length > 0 && Ui.All<TextBlock>(view).Any(x => x.Text == vm.PricesRead && x.IsEffectivelyVisible && x.Bounds.Width > 20),
                   $"how old the prices are isn't shown: '{vm.PricesRead}' {string.Join(" ", Ui.All<TextBlock>(view).Where(x => x.Text == vm.PricesRead).Select(x => $"{x.Bounds} {x.IsEffectivelyVisible}"))}");
        // The row picked, beside the table: this trade, and why to look twice.
        var panel = Ui.All<RowDetails>(view).Single();
        Check.That(!panel.IsVisible, "the details show with no row picked");
        vm.SelectedRow = vm.Results[0];
        await Ui.Settle(300);
        Check.That(panel.IsEffectivelyVisible && vm.Details is { HasNotes: true, Groups.Count: > 0 } && Ui.All<TextBlock>(panel).Any(x => x.Text == "Harness Cargo" && x.IsEffectivelyVisible), "picking a row doesn't show its details");
        Check.That(vm.Details!.Groups[0].Lines.Any(l => l.Label == MarketText.DetailBuyAt && l.Value == $"{IskText.Exact(100)} – {IskText.Exact(900)}"),
                   $"what the first and last unit cost: {string.Join(" | ", vm.Details.Groups[0].Lines.Select(l => $"{l.Label} {l.Value}"))}");
        Ui.Shot(window, "scenario-trade-details");
        vm.Details.Close();
        await Ui.Settle(200);
        Check.That(!panel.IsVisible && vm.SelectedRow is null, "closing the details leaves them, or the row picked");

        // The less used filters are away until asked for, and the button says when one of them is on.
        var more = Ui.All<MoreFilters>(view).Single();
        var hide = Ui.All<CheckBox>(view).Single(b => b.Content as string == MarketText.HideDoubtful);
        Check.That(more.IsChecked != true && !hide.IsEffectivelyVisible && more.Content is string closed && closed.StartsWith(CommonText.MoreFilters, StringComparison.Ordinal), $"the less used filters to begin with: {more.Content}");
        more.IsChecked = true;
        await Ui.Settle(200);
        Check.That(hide.IsEffectivelyVisible && UiState.GetBool("more_filters.trade", false), "asked for, the filters don't show, or it isn't kept");
        Ui.Shot(window, "scenario-trade-more-filters");
        more.IsChecked = false;
        vm.HideDoubtful = true;
        await Ui.Expect(() => vm.Results.Count == 0 && vm.StatusText.Contains(string.Format(MarketText.DoubtfulHidden, 1), StringComparison.Ordinal), $"the marked row was not hidden and counted: {vm.StatusText}");
        Check.That(!vm.HasHeadline, "figures are left above an empty list");
        Check.That(vm.MoreInUse == 1 && more.Content is string on && on.StartsWith(string.Format(CommonText.MoreFiltersInUse, 1), StringComparison.Ordinal), $"a filter in use behind the button isn't said: {more.Content}");
        vm.HideDoubtful = false;
        await Ui.Expect(() => vm.Results.Count == 1, "the marked row did not come back");
        await Ui.Services.GetRequiredService<SellingCosts>().SetAsync(null, null);
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.MarketRawOrders.RemoveRange(db.MarketRawOrders.Where(o => o.ConfigId == config));
            await db.SaveChangesAsync();
        }
    }

    private static async Task ProfitAfterFees()
    {
        const long pilot = 990_000_311;
        try { await FeesOnScreen(pilot); }
        finally
        {
            // Another character changes what the worklist checks after this one count.
            await using var db = await Ui.Db.CreateDbContextAsync();
            db.Characters.RemoveRange(db.Characters.Where(c => c.Id == pilot));
            await db.SaveChangesAsync();
        }
    }

    private static async Task FeesOnScreen(long pilot)
    {
        const long sale = 990_311_001;
        const int  item  = 990_311;
        var day = DateTimeOffset.UtcNow.AddDays(-2);
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.Characters.Add(new Character { Id = pilot, Name = "Harness Seller" });
            db.SdeTypes.Add(new SdeType { TypeId = item, GroupId = 990_311, Name = "Harness Module", Published = true, PortionSize = 1, Volume = 5 });
            db.EsiWalletTransactions.Add(new WalletTransaction
            {
                TransactionId = sale, OwnerId = pilot, OwnerType = "character", Date = day, ClientId = 990_000_312, LocationId = 990_000_313,
                Quantity = 1, TypeId = item, UnitPrice = 10_000_000, IsPersonal = true,
            });
            db.EsiWalletJournal.AddRange(
                new WalletJournalEntry { EsiId = sale, OwnerId = pilot, OwnerType = "character", Date = day, RefType = "market_transaction", Amount = 10_000_000, ContextId = sale },
                new WalletJournalEntry { EsiId = sale + 1, OwnerId = pilot, OwnerType = "character", Date = day, RefType = "transaction_tax", Amount = -337_500 });
            db.TypePriceSnapshots.Add(new TypePriceSnapshot
            {
                TypeId = item, Date = day.UtcDateTime.ToString("yyyy-MM-dd"), MarketValue = 9_000_000, BuildCost = 6_000_000,
            });
            await db.SaveChangesAsync();
        }

        var (window, view, found) = await Ui.OpenTool("sales_tracker");
        if (found is not SalesTrackerViewModel vm || view is null || window is null) { Check.Fail("the Sales Tracker did not open"); return; }
        DataChanges.Announce(DataArea.Owners);   // open since before there was a sale, it reads again on this
        await Ui.Expect(() => vm.Rows.Any(r => r.SaleId == sale), "the sale is not listed");
        await Ui.SelectTab(view, SalesText.TabDetail);
        await Ui.Settle();
        var row = vm.Rows.FirstOrDefault(r => r.SaleId == sale);
        Check.Equal("637.5K", (row?.FeesRaw / 1000)?.ToString("0.0") + "K", "the sale's fees: its tax, and 3 % where no order says");
        Check.Equal(3_362_500, row?.ProfitRaw, "its profit on build cost");
        // Picked: this sale beside the list, still picked and brought up to date when the list is filled again.
        var beside = Ui.All<RowDetails>(view).Single();
        Check.That(!beside.IsVisible, "the sale's details show with none picked");
        vm.SelectedRow = row;
        await Ui.Settle(300);
        string Sale() => string.Join(" | ", vm.Details?.Groups.SelectMany(g => g.Lines).Select(l => $"{l.Label} {l.Value}") ?? []);
        Check.That(beside.IsEffectivelyVisible && vm.Details!.Groups[0].Lines.Any(l => l.Label == SalesText.ColProfit && l.Value == IskText.Exact(3_362_500) && l.IsGood), $"the details of the sale picked: {Sale()}");
        Check.That(Ui.All<DataGrid>(view).Single(g => g.Name == "SalesGrid").SelectedItem == row, "the sale picked is not the one lit in the list");
        Ui.Shot(window, "scenario-fees-sale-details");
        double Profit() => vm.Rows.Where(r => r.CostRaw is not null).Sum(r => r.ProfitRaw);
        string Above() => string.Join(" | ", vm.Headline.Select(f => $"{f.Caption}: {f.Figure} {f.Detail}"));
        Check.That(vm.Headline.Count >= 4 && vm.Headline[0].Figure == IskText.Short(vm.Rows.Sum(r => r.TotalRaw)) && vm.Headline[1].Figure == IskText.Short(Profit())
                   && vm.Headline[1].IsGood == Profit() >= 0, $"with a profit of {Profit()}, the figures above the sales: {Above()}");
        Check.That(Ui.All<HeadlineFigures>(view).Any(f => f.IsEffectivelyVisible && f.Bounds.Height > 20), "the figures above the sales are not drawn");
        await Ui.Select(Ui.All<ComboBox>(view).First(c => c.SelectedItem as string == SalesText.BasisBuild), SalesText.BasisAcquisition);
        await Ui.Expect(() => row?.ProfitRaw is 362_500, $"profit on acquisition cost is {row?.ProfitRaw}, with market value standing in");
        Check.Equal(IskText.Short(Profit()), vm.Headline[1].Figure, "the profit above the sales, on the other basis");
        await Ui.Settle(200);
        Check.That(vm.SelectedRow?.SaleId == sale && vm.Details is { HasNotes: true } again && again.Groups[0].Lines.Any(l => l.Label == SalesText.ColProfit && l.Value == IskText.Exact(362_500)),
            $"on the other basis, the details are left as they were: {Sale()}");
        var moreSales = Ui.All<MoreFilters>(view).Single();
        var profitless = Ui.All<CheckBox>(view).Single(b => b.IsChecked == vm.ShowNotForProfit && b.Content as string == SalesText.ShowNotForProfit);
        Check.That(moreSales.IsChecked != true && !profitless.IsEffectivelyVisible && vm.MoreInUse == 0, $"the less used sale filters to begin with: {vm.MoreInUse} in use");
        vm.ShowNotForProfit = true;
        Check.Equal(1, vm.MoreInUse, "sale filters in use behind the button");
        vm.ShowNotForProfit = false;
        vm.SelectedType = vm.SaleTypeOptions.First(o => o.Kind == "Contract");
        await Ui.Settle(200);
        Check.That(vm.SelectedRow is null && !beside.IsVisible, "a sale filtered out stays picked");
        vm.SelectedType = vm.SaleTypeOptions[0];
        await Ui.Settle(200);
        vm.SelectedRow = vm.Rows.First(r => r.SaleId == sale);
        await Ui.Settle(200);
        vm.Details?.Close();
        await Ui.Settle(200);
        Check.That(vm.SelectedRow is null && !beside.IsVisible, "closing the sale's details leaves them, or the sale picked");
        row = vm.Rows.First(r => r.SaleId == sale);
        Check.That(vm.StatusText.Contains(string.Format(SalesText.CostFromMarketCount, 1)) || row!.CostIsMarket, "market value standing in is not said");
        Ui.Shot(window, "scenario-fees-sales");
        await Ui.SelectTab(view, SalesText.TabPeriods);
        await Ui.Settle();
        Ui.Shot(window, "scenario-fees-periods");

        // Typed in one tool, used by the other.
        var (opsWindow, opsView, ops) = await Ui.OpenTool("industry_opps");
        if (ops is not IndustryOpportunitiesViewModel industry || opsView is null || opsWindow is null) { Check.Fail("Industry Opportunities did not open"); return; }
        await Ui.Expect(() => industry.Selling.TaxHint.Length > 0, "no rate from the wallet is shown in the empty box");
        await Ui.UntilNotBusy(industry);
        var moreOps = Ui.All<MoreFilters>(opsView).First();
        Check.That(!Ui.All<TextBox>(opsView).Any(b => b.Name == "TaxBox" && b.IsEffectivelyVisible), "the less used filters show before they are asked for");
        moreOps.IsChecked = true;
        await Ui.Settle(200);
        await Ui.Type(Ui.Named<TextBox>(opsView, "TaxBox")!, "4.5");
        industry.RefreshCommand.Execute().Subscribe();
        await Ui.UntilNotBusy(industry);
        Check.That(industry.HasHeadline == industry.Results.Count > 0 && (industry.Results.Count == 0 || industry.Headline[0].Figure == $"{industry.Results.Count:N0}"),
            $"with {industry.Results.Count} item(s) listed, the first figure is {industry.Headline.FirstOrDefault()?.Figure}");
        Ui.Shot(opsWindow, "scenario-fees-industry");
        await Ui.Expect(() => !industry.IsCalculating, "the calculation did not end");
        await IndustryPickedAsync(industry, opsView, opsWindow, item);
        moreOps.IsChecked = false;
        await Ui.Expect(() => Ui.Services.GetRequiredService<AppPreferencesService>().Get("selling.sales_tax_pct") == "4.5", "the tax typed was not kept");
        var (tradeWindow, _, trade) = await Ui.OpenTool("trade");
        await Ui.Expect(() => (trade as TradeOpportunitiesViewModel)?.Selling.TaxPct == "4.5", "the other tool does not show it");
        if (tradeWindow is not null) Ui.Shot(tradeWindow, "scenario-fees-trade");
        await Ui.Services.GetRequiredService<SellingCosts>().SetAsync(null, null);

        var (calcWindow, calcView, calc) = await Ui.OpenTool("prod_calc");
        if (calc is not ProductionCalculatorViewModel || calcView is null || calcWindow is null) { Check.Fail("the Production Calculator did not open"); return; }
        var tax = Ui.Named<NumericUpDown>(calcView, "SalesTaxPctBox")!;
        Check.Equal(0m, tax.Value, "the tax until one is set");
        tax.Value = 3.6m;
        await Ui.Settle();
        Check.Equal("3.6", UiState.Get(UiState.ProdCalcSalesTaxPct), "the tax kept for next time");
        Ui.Shot(calcWindow, "scenario-fees-calculator");
        tax.Value = 0;
    }

    /// <summary>A row picked in either tab is beside the lists; a new calculation, or closing it, takes it away.</summary>
    private static async Task IndustryPickedAsync(IndustryOpportunitiesViewModel vm, Control view, Window window, int item)
    {
        var made = new IndustryRow { TypeId = item, TypeName = "Harness Module", TypeNameEn = "Harness Module", BuildCost = 6_000_000, SellPrice = 10_000_000, ProfitPerUnit = 3_500_000, Margin = .583, Kept = .95, BuildSeconds = 3600 };
        vm.Results.Add(made);
        await Ui.SelectTab(view, IndustryText.OppsTabDetail);
        await Ui.Settle(200);
        var panel = Ui.All<RowDetails>(view).Single();
        Check.That(!panel.IsVisible, "the item's details show with none picked");
        vm.SelectedRow = made;
        await Ui.Settle(300);
        Check.That(panel.IsEffectivelyVisible && vm.Details!.Groups[0].Lines.Any(l => l.Label == MarketText.DetailSellingFees && l.Value == IskText.Exact(500_000)),
            $"the item picked: {string.Join(" | ", vm.Details?.Groups[0].Lines.Select(l => $"{l.Label} {l.Value}") ?? [])}");
        Ui.Shot(window, "scenario-fees-industry-details");
        vm.PickInSummary(new IndustryRow { TypeId = item, TypeName = "Harness Module", TypeNameEn = "Harness Module", BuildCost = 1, SellPrice = 2, Kept = 1 });
        await Ui.Settle(200);
        Check.That(vm.SelectedRow is null && vm.Details is not null, "a row picked in the Summary leaves the list's own picked, or shows nothing");
        vm.Details?.Close();
        await Ui.Settle(200);
        Check.That(!panel.IsVisible && vm.Picked is null, "closing the item's details leaves them");
        vm.Results.Remove(made);
        var (behind, groups) = (vm.MoreInUse, vm.GroupsInUse);
        vm.HideDoubtful = !vm.HideDoubtful;
        Check.Equal(behind + (vm.HideDoubtful ? 1 : -1), vm.MoreInUse, "item filters in use behind the button");
        vm.HideDoubtful = !vm.HideDoubtful;
        Check.Equal(0, groups, "kinds of item chosen, to begin with");
        await Ui.UntilNotBusy(vm);
    }
}
