namespace EveConsole.Services;

/// <summary>Units bought from one order and sold to one: at the price asked, and at the price paid there before fees.</summary>
public sealed record TradeStep(long Units, double Buy, double Sell);

/// <summary>An item that sells for more at the destination than it costs at the source.</summary>
/// <param name="TypeName">In English.</param>
/// <param name="Kept">What is kept of a price of 1 at the destination, once selling has taken its fees.</param>
/// <param name="Steps">Every unit that makes a profit, from the orders themselves, the best first.</param>
/// <param name="BestBuy">The cheapest sell order's price at the source.</param>
/// <param name="BestSell">The highest buy order's price at the destination, or its cheapest sell order's when undercutting.</param>
public sealed record TradeCandidate(
    int TypeId, string TypeName, double M3PerUnit, double Kept, IReadOnlyList<TradeStep> Steps,
    double BestBuy, double BestSell, NearOrders AtSource, NearOrders AtDest);

/// <summary>What to take of an item. The prices are averages over the units taken, so units times price is the cost.</summary>
/// <param name="Proceeds">After the fees of selling.</param>
/// <param name="FirstBuy">What the first unit costs, <paramref name="LastBuy"/> the last.</param>
public sealed record TradeLine(
    TradeCandidate Item, long Units, double Cost, double Sales, double Proceeds, double FirstBuy, double LastBuy,
    RecentSales DestSales, IReadOnlyList<Doubt> Doubts)
{
    public double Profit => Proceeds - Cost;
}

/// <summary>What to look for. A limit that is null is none.</summary>
/// <param name="Undercut">Sell by an order under the destination's cheapest, rather than to its buy orders.</param>
/// <param name="CapDays">Take no more of an item than the destination's region sold in so many days.</param>
/// <param name="HideDoubtful">Leave marked items out, and the hold and budget to the others.</param>
public sealed record TradeQuery(
    long SourceId, string SourceName, long DestId, string DestName, bool Undercut, IReadOnlyCollection<int> ExcludedMarketGroups,
    double? CargoM3, double? IskCap, double? MinIskVol30d, double? MinUnitVol30d, int? CapDays, bool HideDoubtful);

/// <param name="Hidden">Items left out for their marks.</param>
/// <param name="SourceReadAt">When the source's orders were read; null when none were found.</param>
/// <param name="DestRegion">Null when nothing says which region the destination is in.</param>
public sealed record TradePlan(List<TradeLine> Lines, int Hidden, DateTimeOffset? SourceReadAt, DateTimeOffset? DestReadAt, int? DestRegion);

/// <summary>The arithmetic of it, with no database.</summary>
public static class TradeSteps
{
    /// <summary>
    /// Buy orders met from the dearest down with sell orders from the cheapest up, for as long as a unit makes a profit.
    /// One cheap unit in front of five hundred dear ones is one unit at the cheap price.
    /// </summary>
    public static List<TradeStep> Match(IEnumerable<(double Price, long Units)> asks, IEnumerable<(double Price, long Units)> bids, double kept)
    {
        var from = asks.Where(a => a.Units > 0).OrderBy(a => a.Price).ToList();
        var to   = bids.Where(b => b.Units > 0).OrderByDescending(b => b.Price).ToList();
        var steps = new List<TradeStep>();
        int i = 0, j = 0;
        long left = from.Count > 0 ? from[0].Units : 0, wanted = to.Count > 0 ? to[0].Units : 0;
        while (i < from.Count && j < to.Count && to[j].Price * kept > from[i].Price)
        {
            var units = Math.Min(left, wanted);
            steps.Add(new TradeStep(units, from[i].Price, to[j].Price));
            if ((left -= units) == 0 && ++i < from.Count) left = from[i].Units;
            if ((wanted -= units) == 0 && ++j < to.Count) wanted = to[j].Units;
        }
        return steps;
    }

    /// <summary>Sold by an order of one's own at <paramref name="price"/>: every ask that leaves a profit at that.</summary>
    public static List<TradeStep> At(IEnumerable<(double Price, long Units)> asks, double price, double kept) =>
        [.. asks.Where(a => a.Units > 0 && price * kept > a.Price).OrderBy(a => a.Price).Select(a => new TradeStep(a.Units, a.Price, price))];

    /// <summary>
    /// Fills the hold and the budget with the units that make the most of the space, whichever item they are of: an item's
    /// dearer units give way to a better item's first.
    /// </summary>
    /// <param name="most">Most units to take of an item.</param>
    /// <returns>By item, what was taken in each step.</returns>
    public static Dictionary<int, List<TradeStep>> Fill(IEnumerable<TradeCandidate> items, double? cargoM3, double? iskCap, Func<int, long> most)
    {
        var taken = new Dictionary<int, List<TradeStep>>();
        var leftOf = new Dictionary<int, long>();
        double m3 = cargoM3 ?? double.MaxValue, isk = iskCap ?? double.MaxValue;
        // ⚠️ Not a bare cast: double.MaxValue over a price is far past long's range.
        static long Fits(double? limit, double left, double each) =>
            limit is null || each <= 0 ? long.MaxValue : (long)Math.Floor(left / each);

        // The sort keeps an item's own steps in order: each makes no more than the one before it.
        foreach (var (item, step) in items.SelectMany(c => c.Steps.Select(s => (Item: c, Step: s)))
                     .OrderByDescending(x => (x.Step.Sell * x.Item.Kept - x.Step.Buy) / x.Item.M3PerUnit))
        {
            if (!leftOf.TryGetValue(item.TypeId, out var allowed)) allowed = most(item.TypeId);
            var units = Math.Min(Math.Min(step.Units, allowed), Math.Min(Fits(cargoM3, m3, item.M3PerUnit), Fits(iskCap, isk, step.Buy)));
            leftOf[item.TypeId] = allowed - Math.Max(0, units);
            if (units <= 0) continue;
            if (!taken.TryGetValue(item.TypeId, out var list)) taken[item.TypeId] = list = [];
            list.Add(step with { Units = units });
            m3  -= units * item.M3PerUnit;
            isk -= units * step.Buy;
        }
        return taken;
    }
}
