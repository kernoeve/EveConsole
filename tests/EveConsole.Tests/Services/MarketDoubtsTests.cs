using EveConsole.Services;

namespace EveConsole.Tests.Services;

// Which prices get a mark, and why: each reason alone, a sound price with none. And what a trade really costs: units taken
// from the orders themselves, the cheapest first, for as long as one makes a profit.
public class MarketDoubtsTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    private static RecentSales Sold(double units = 300, double average = 100, int days = 30, bool known = true, DateTimeOffset? read = null, bool hadData = true) =>
        new(units, units * average, days, units, known, read ?? Now.AddHours(-2), hadData);

    private static DoubtKind[] Marks(double price = 100, RecentSales? sales = null, NearOrders? orders = null, DateTimeOffset? read = null, bool sells = true) =>
        [.. MarketDoubts.Of(new PricedAt("Market", price, sales ?? Sold(), orders ?? new NearOrders(4, 90), read ?? Now.AddHours(-1), sells), Now).Select(d => d.Kind)];

    [Fact]
    public void A_price_many_orders_and_a_month_of_sales_bear_out_has_no_mark() => Assert.Empty(Marks());

    [Theory]
    [InlineData(4, true, true)]
    [InlineData(5, true, false)]
    [InlineData(1, false, false)]   // where it is bought, how little is sold is no matter
    public void Few_days_with_sales_is_thin_where_the_user_sells(int days, bool sells, bool marked) =>
        Assert.Equal(marked ? [DoubtKind.Thin] : [], Marks(sales: Sold(units: 5, days: days), sells: sells));

    [Theory]
    [InlineData(151, true)]
    [InlineData(149, false)]
    [InlineData(66, true)]
    [InlineData(67, false)]
    public void Half_as_much_again_as_it_sold_for_is_odd_and_so_is_as_far_below(double price, bool marked) =>
        Assert.Equal(marked ? [DoubtKind.OddPrice] : [], Marks(price));

    [Fact]
    public void One_order_alone_is_marked_unless_it_asks_what_the_item_sells_for()
    {
        Assert.Equal([DoubtKind.OneOrder], Marks(130, orders: new NearOrders(1, 7)));
        Assert.Empty(Marks(115, orders: new NearOrders(1, 7)));
        Assert.Equal([DoubtKind.NoHistory, DoubtKind.OneOrder], Marks(100, RecentSales.NotRead, new NearOrders(1, 7)));
    }

    [Fact]
    public void Never_read_and_nothing_sold_are_told_apart()
    {
        string Reason(RecentSales s) => MarketDoubts.Of(new PricedAt("Market", 100, s, null, Now, true), Now).Single().Reason;
        var notRead = Reason(RecentSales.NotRead);
        var nothing = Reason(Sold(units: 0, days: 0, hadData: false, read: Now.AddDays(-20)));
        Assert.NotEqual(notRead, nothing);
        Assert.All([notRead, nothing], r => Assert.StartsWith("Market", r, StringComparison.Ordinal));
    }

    [Fact]
    public void Prices_past_a_day_and_history_past_three_are_old()
    {
        Assert.Equal([DoubtKind.Old], Marks(read: Now.AddHours(-25)));
        Assert.Equal([DoubtKind.Old], Marks(sales: Sold(read: Now.AddDays(-4))));
        Assert.Empty(Marks(read: Now.AddHours(-23), sales: Sold(read: Now.AddDays(-2))));
    }

    [Fact]
    public void One_cheap_order_in_front_of_dear_ones_is_one_unit_at_the_cheap_price()
    {
        var steps = TradeSteps.At([(900, 500), (10, 1), (990, 100), (1_100, 50)], price: 1_000, kept: 0.95);
        Assert.Equal([new TradeStep(1, 10, 1_000), new TradeStep(500, 900, 1_000)], steps);   // 990 leaves nothing of 950
    }

    [Fact]
    public void Buy_orders_are_met_from_the_dearest_down_while_there_is_a_profit()
    {
        var steps = TradeSteps.Match([(100, 30), (120, 50), (160, 10)], [(130, 100), (150, 40), (90, 1_000)], kept: 1);
        Assert.Equal([new TradeStep(30, 100, 150), new TradeStep(10, 120, 150), new TradeStep(40, 120, 130)], steps);
        Assert.Empty(TradeSteps.Match([(100, 5)], [(100, 5)], 1));
        Assert.Empty(TradeSteps.Match([], [(100, 5)], 1));
    }

    [Fact]
    public void The_hold_goes_to_the_units_that_make_the_most_of_it_whichever_item_they_are_of()
    {
        static TradeCandidate Item(int id, double m3, params TradeStep[] steps) =>
            new(id, $"Item {id}", m3, 1, steps, steps[0].Buy, steps[0].Sell, new NearOrders(2, 2), new NearOrders(2, 2));
        var first  = Item(1, 1, new TradeStep(10, 10, 100), new TradeStep(500, 95, 100));
        var second = Item(2, 2, new TradeStep(20, 50, 150));

        var taken = TradeSteps.Fill([first, second], cargoM3: 60, iskCap: null, _ => long.MaxValue);
        Assert.Equal([new TradeStep(10, 10, 100), new TradeStep(10, 95, 100)], taken[1]);   // the dear ones last, in what is left
        Assert.Equal([new TradeStep(20, 50, 150)], taken[2]);

        taken = TradeSteps.Fill([first, second], cargoM3: null, iskCap: 1_200, id => id == 1 ? 12 : long.MaxValue);
        Assert.Equal([new TradeStep(10, 10, 100), new TradeStep(1, 95, 100)], taken[1]);
        Assert.Equal(20, taken[2].Single().Units);
    }
}
