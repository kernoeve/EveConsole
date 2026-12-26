using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using static EveConsole.Tests.Expect;

namespace EveConsole.Tests.Sales;

// What selling took, read out of a wallet journal: the tax written after its sale, a contract's own fees, and the
// broker fee as the rate paid for placing orders there. Then what is left as profit, on each thing it can be based on.
public class MarketFeesTests
{
    private const long Seller = 11, Trader = 12, Market = 6001, Elsewhere = 6002;
    private const int Module = 501, Hull = 502;
    private static readonly DateTimeOffset Day = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    private static MarketFees.Entry Entry(long id, string type, double amount, DateTimeOffset at, long? context = null, long owner = Seller) =>
        new(id, owner, "character", null, at, type, amount, context);

    private static MarketFees.Order Order(long id, int type, double value, DateTimeOffset at, long location = Market, long owner = Seller) =>
        new(id, owner, "character", type, location, at, value);

    [Fact]
    public void A_sale_pays_its_own_tax_and_its_share_of_the_broker_fee()
    {
        var placed = Day.AddDays(-2);
        var fees = new MarketFees(
        [
            Entry(1, "brokers_fee", -1_500_000, placed), Entry(2, "market_provider_tax", -500_000, placed),   // 2 % of 100M
            Entry(10, "market_transaction", 10_000_000, Day, context: 900),
            Entry(11, "market_transaction", 20_000_000, Day, context: 901),   // two sales in one second, their taxes after each
            Entry(12, "transaction_tax", -675_000, Day),
            Entry(20, "market_transaction", 10_000_000, Day.AddHours(1), context: 902),
            Entry(21, "transaction_tax", -337_500, Day.AddHours(1)),
        ], [Order(1, Module, 100_000_000, placed)]);

        Near(fees.OfSale(Seller, "character", 902, Day.AddHours(1), Module, Market, 10_000_000), 337_500 + 200_000, "3.375 % tax and 2 % of the price");
        Near(fees.OfSale(Seller, "character", 999, Day.AddHours(1), Module, Market, 10_000_000), 337_500 + 200_000, "a sale the journal lacks: the usual rates");
        Near(fees.OfContract(77), 0, "a contract the journal has nothing for");
        var latest = fees.Latest();
        Near(latest.SalesTax, 0.03375, "the wallet's usual tax");
        Near(latest.BrokerFee, 0.02, "and broker fee");
    }

    [Fact]
    public void Sold_to_a_buy_order_no_broker_fee_is_paid()
    {
        var fees = new MarketFees([Entry(1, "market_transaction", 1000, Day, 900), Entry(2, "transaction_tax", -75, Day)],
                                  [Order(1, Module, 5000, Day.AddDays(-1)), Order(2, Hull, 5000, Day.AddDays(-1), Elsewhere)]);
        Near(fees.OfSale(Seller, "character", 900, Day, Hull, Market, 1000), 75, "never offered there: tax only");
        Near(fees.OfSale(Seller, "character", 900, Day, Module, Market, 1000), 75 + 30, "offered there, the rate unknown: 3 %");
        Near(fees.OfSale(Trader, "character", 1, Day, Module, Market, 1000), 75 + 30, "somebody with no orders or journal known: as if untrained");
    }

    [Fact]
    public void A_changed_price_does_not_pass_for_a_rate()
    {
        var entries = new List<MarketFees.Entry>();
        var orders  = new List<MarketFees.Order>();
        void Placed(int n, double fee) { var at = Day.AddDays(-n); entries.Add(Entry(n, "brokers_fee", -fee, at)); orders.Add(Order(n, Module, 1000, at)); }
        Placed(1, 3.1); Placed(2, 15); Placed(3, 7.4); Placed(4, 15);
        // Two orders in one second: whose fee is whose isn't known, so neither says a rate.
        entries.Add(Entry(9, "brokers_fee", -900, Day)); orders.Add(Order(9, Module, 1000, Day)); orders.Add(Order(10, Module, 2000, Day));

        Near(new MarketFees(entries, orders).Latest().BrokerFee, 0.015, "the rate met most often");
        var untrained = new MarketFees([], []).Latest();
        Near(untrained.SalesTax, 0.075, "an empty wallet: the untrained tax");
        Near(untrained.BrokerFee, 0.03, "and fee");
        Near(new MarketFeeRates(0.0336, 0.015).Kept(toBuyOrder: true), 0.9664, "into a buy order: tax only");
        Near(new MarketFeeRates(0.0336, 0.015).Kept(toBuyOrder: false), 0.9514, "an order of one's own: both");
    }

    [Fact]
    public void A_sale_goes_by_the_rates_paid_nearest_to_it()
    {
        var entries = new List<MarketFees.Entry>();
        var orders  = new List<MarketFees.Order>();
        // Twenty days at 1 %, then twenty at 2 %, and one order at 5 % somewhere else; not in order of time.
        foreach (var n in Enumerable.Range(0, 40).OrderBy(n => n * 7 % 40))
        {
            var at = Day.AddDays(n);
            entries.Add(Entry(n, "brokers_fee", n < 20 ? -10 : -20, at));
            orders.Add(Order(n, Module, 1000, at));
        }
        entries.Add(Entry(99, "brokers_fee", -50, Day.AddDays(3.5))); orders.Add(Order(99, Module, 1000, Day.AddDays(3.5), Elsewhere));
        var fees = new MarketFees(entries, orders);
        double At(double day, long where = Market) => fees.OfSale(Seller, "character", 1, Day.AddDays(day), Module, where, 1000) - 75;

        Near(At(-9), 10, "before the first");
        Near(At(4.2), 10, "among the early ones");
        Near(At(30.4), 20, "among the late ones");
        Near(At(99), 20, "after the last");
        Near(At(30, Elsewhere), 50, "the rate of the place itself, however far off in time");
    }

    [Fact]
    public void A_contract_pays_its_own_fees()
    {
        var fees = new MarketFees(
        [
            Entry(1, "contract_brokers_fee", -10_000, Day, 77), Entry(2, "contract_sales_tax", -5_000, Day, 77),
            Entry(3, "contract_brokers_fee", -99, Day, 78), Entry(4, "contract_price", 1_000_000, Day, 77),
        ], []);
        Near(fees.OfContract(77), 15_000, "both, and nothing else that names it");
    }

    // The issue's example: a module bought for 8M, costing 6M to build, sold for 10M.
    [Fact]
    public void Profit_is_after_fees_on_every_basis()
    {
        var row = SaleRowVm.Of(Sale(10_000_000, build: 6_000_000, market: 9_000_000, acquired: 8_000_000, gaps: false, fees: 500_000));
        Near(Profit(row, SaleCostBasis.BuildCost), 3_500_000, "build");
        Near(Profit(row, SaleCostBasis.MarketValue), 500_000, "market");
        Near(Profit(row, SaleCostBasis.AcquisitionCost), 1_500_000, "acquisition cost");
        Near(row.ProfitPctRaw, 1_500_000.0 / 8_000_000 * 100, "over that cost");
        Check(!row.CostIsMarket && !row.Acquired.Contains('*'), "nothing said of market value");
        Near(new SaleListingRowVm(row, SaleCostBasis.BuildCost).ProfitRaw, 3_500_000, "the Sale Listing agrees");
        Same(SaleRowVm.Of(Sale(1, null, null, null, false, 0)).Profit, "—", "no cost, no profit");
    }

    [Fact]
    public void Market_value_standing_in_for_a_cost_says_so()
    {
        var row = SaleRowVm.Of(Sale(10_000_000, build: null, market: 9_000_000, acquired: 9_000_000, gaps: true, fees: 0));
        Near(Profit(row, SaleCostBasis.AcquisitionCost), 1_000_000, "worked out on market value");
        Check(row.CostIsMarket && row.Acquired.EndsWith('*') && row.ProfitTip!.Contains(SalesText.TipCostIsMarket), "and said: " + row.ProfitTip);
        row.ApplyBasis(SaleCostBasis.MarketValue);
        Check(!row.CostIsMarket, "not when market is what was asked for");
    }

    [Fact]
    public void The_period_summary_takes_fees_off()
    {
        var f = SalesPeriods.Total(
        [
            new PeriodSale(Day.Date, false, 110, 100, [], Fees: 4),
            new PeriodSale(Day.Date, false, 40, null, [], Fees: 2),    // no cost: no profit, its fees still paid
            new PeriodSale(Day.Date, true, 50, 60, [], Fees: 3),       // not for profit
        ]);
        Near(f.FpProfit, 6, "110 less 4 less 100");
        Near(f.FpFees, 6, "the for-profit sales' fees");
        var row = new PeriodRowVm("2026-09", "2026-09", f, ShareBasis.Cost);
        Check(SalesPeriods.Csv([row], [], [], "").Split('\n')[1].StartsWith("2026-09,,3,200,160,0.625,2,150,6,100,6,"), SalesPeriods.Csv([row], [], [], ""));
    }

    [Fact]
    public void An_industry_row_is_after_fees_and_its_build_cost_is_not()
    {
        var row = new IndustryRow { BuildCost = 1000, SellPrice = 2000, Kept = 0.95, UnitVol30d = 10, IskVol30d = 15_000 };
        Near(row.Margin30d, (1500 * 0.95 - 1000) / 1000, "margin on what it really sold for, less fees");
        Near(row.Profit30d, 15_000 * 0.95 - 10_000, "profit on all of them");
        Near(row.BuildCost, 1000, "the build cost as it was");
    }

    [Fact]
    public void The_calculator_takes_selling_off_the_profit_alone()
    {
        var plan = new ProductionPlan { NetCost = 700, FinalProducts = [new PlanFinalProduct { MarketTotalValue = 1000, TotalCost = 700, UnitCost = 70 }] };
        Same(plan.TotalProfit, 300m, "nothing asked for: as before");
        plan.TakeOffSelling(5);
        Same(plan.TotalProfit, 250m, "5 % of the value off the profit");
        Same(plan.TotalMargin, 25m, "and the margin");
        Same(plan.FinalProducts[0].Profit, 250m, "and the product's own");
        Same((plan.NetCost, plan.FinalProducts[0].TotalCost, plan.FinalProducts[0].UnitCost), (700m, 700m, 70m), "every cost as it was");
    }

    [Fact]
    public void A_percentage_typed()
    {
        Check(SellingCostsViewModel.TryPct(" 3.6 % ", out var pct) && pct == 3.6m, "with its sign or without");
        Check(SellingCostsViewModel.TryPct("", out pct) && pct is null, "nothing typed: go by the wallet");
        Check(SellingCostsViewModel.TryPct("0", out pct) && pct == 0, "none is a rate");
        Check(!SellingCostsViewModel.TryPct("x", out _) && !SellingCostsViewModel.TryPct("-1", out _) && !SellingCostsViewModel.TryPct("101", out _), "not one");
    }

    private static double Profit(SaleRowVm row, SaleCostBasis basis) { row.ApplyBasis(basis); return row.ProfitRaw; }

    private static Sale Sale(double total, double? build, double? market, double? acquired, bool gaps, double fees) =>
        new(Day, "Market", 1, "character", Seller, true, "Seller", Market, true, "Station", 1, EntityKind.Pilot, "Buyer", "",
            total, build, market, acquired, gaps, fees, [], false);
}
