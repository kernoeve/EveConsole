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
    private static async Task ProfitAfterFees()
    {
        const long pilot = 990_000_311, sale = 990_311_001;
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
        await Ui.Expect(() => vm.Rows.Any(r => r.SaleId == sale), "the sale is not listed");
        await Ui.SelectTab(view, SalesText.TabDetail);
        await Ui.Settle();
        var row = vm.Rows.FirstOrDefault(r => r.SaleId == sale);
        Check.Equal("637.5K", (row?.FeesRaw / 1000)?.ToString("0.0") + "K", "the sale's fees: its tax, and 3 % where no order says");
        Check.Equal(3_362_500, row?.ProfitRaw, "its profit on build cost");
        await Ui.Select(Ui.All<ComboBox>(view).First(c => c.SelectedItem as string == SalesText.BasisBuild), SalesText.BasisAcquisition);
        await Ui.Expect(() => row?.ProfitRaw is 362_500, $"profit on acquisition cost is {row?.ProfitRaw}, with market value standing in");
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
        await Ui.Type(Ui.Named<TextBox>(opsView, "TaxBox")!, "4.5");
        industry.RefreshCommand.Execute().Subscribe();
        await Ui.UntilNotBusy(industry);
        Ui.Shot(opsWindow, "scenario-fees-industry");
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
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.Characters.RemoveRange(db.Characters.Where(c => c.Id == pilot));
            await db.SaveChangesAsync();
        }
    }
}
