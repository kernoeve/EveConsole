using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What was sold lately, and what it made: the Sales Tracker's figures over a week, a month, three or a year.</summary>
public sealed class SalesScreen(SalesHistory history) : ICompanionScreen
{
    private const int Top = 10;

    public string Id   => "sales";
    public string Name => ShellText.NavSalesTracker;
    public string Icon => "chart";
    public string Heading => ShellText.NavGroupMarket;

    // Every sale there is, with what each cost: too much to put together each minute somebody looks.
    private readonly Kept<SalesLoadResult> _sales = new(TimeSpan.FromMinutes(5));

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var days  = Say.Days(ask.Show);
        var since = AppClock.Now.Date.AddDays(1 - days);
        var all   = await _sales.GetAsync(history.LoadAsync, ask.Fresh, ct).ConfigureAwait(false);
        var sales = all.Value.Sales.Where(s => Day(s) >= since).ToList();
        var sums  = Sums(sales);

        return Say.Listed(new(all.At, Say.Filled(
        [
            new("",
            [
                new(SalesText.ColSales, Value: IskText.Short(sums.Sales), Under: $"{sums.Count:N0}"), new(SalesText.ColProfit, Value: sums.FpProfit is { } profit ? IskText.Short(profit) : "—", Under: Percent(sums.FpProfitPct)),
                new(SalesText.ColFees, Value: IskText.Short(sums.FpFees)),
            ], "figures"),
            new("", [], Chart: Chart(sales, since, days)),
            new(SalesText.ProfitByItem, TopOf(sales, s => (s.Parts.Count == 1 ? Item(s.Parts[0]) : Items(s), Picture(s)))),
            new(SalesText.ProfitByBuyer, TopOf(sales, s => (s.Buyer, Buyer(s)))),
        ]), Show: ask.Show ?? Say.MonthId, Choices: Say.Periods, Find: "here", Empty: PhoneText.SalesNone, AskAgain: 300), sales, Row);
    }

    private static DateTime Day(Sale s) => s.When.ToLocalTime().Date;

    private static PeriodFigures Sums(IEnumerable<Sale> sales)
    {
        var sums = new PeriodFigures();
        foreach (var s in sales) sums.Add(new(Day(s), s.NotForProfit, s.Total, s.On(SaleCostBasis.BuildCost).Cost, [], Fees: s.Fees));
        return sums;
    }

    /// <summary>By day for a week or a month, by week for longer.</summary>
    private static ScreenChart? Chart(List<Sale> sales, DateTime since, int days)
    {
        if (sales.Count == 0) return null;
        var step    = days > 31 ? 7 : 1;
        var periods = sales.GroupBy(s => (Day(s) - since).Days / step).ToDictionary(g => g.Key, g => Sums(g));
        var all     = Enumerable.Range(0, (days + step - 1) / step).ToList();
        return new([.. all.Select(i => new DateTimeOffset(since.AddDays(i * step)))],
        [
            new(SalesText.ColSales,  [.. all.Select(i => (double?)(periods.GetValueOrDefault(i)?.Sales ?? 0))]),
            new(SalesText.ColProfit, [.. all.Select(i => (double?)(periods.GetValueOrDefault(i)?.FpProfit ?? 0))]),
        ]);
    }

    /// <summary>The ones that made the most, as the desktop's lists have them: what was sold at cost is not among them.</summary>
    private static List<ScreenRow> TopOf(List<Sale> sales, Func<Sale, (string Name, string? Picture)> by) =>
        [.. sales.Where(s => !s.NotForProfit).GroupBy(s => by(s).Name).Select(g => (g.Key, Picture: by(g.First()).Picture, Sums: Sums(g)))
                 .Where(g => g.Sums.FpProfit is not null).OrderByDescending(g => g.Sums.FpProfit).Take(Top)
                 .Select(g => new ScreenRow(g.Key, Value: IskText.Short(g.Sums.FpProfit!.Value), Under: Percent(g.Sums.FpProfitPct), Text: Say.Dots($"{g.Sums.Count:N0} ×", IskText.Short(g.Sums.Sales)), Picture: g.Picture))];

    private static ScreenRow Row(Sale s)
    {
        var (cost, market) = s.On(SaleCostBasis.BuildCost);
        var profit = !s.NotForProfit && cost is { } c ? s.Total - s.Fees - c : (double?)null;
        var kind   = s.Kind == "Contract" ? SalesText.SaleTypeContract : SalesText.SaleTypeMarket;
        return new(Items(s), Say.Lines(Say.Dots(kind, s.Buyer), Say.Dots(s.Owner, Say.When(s.When))), IskText.Short(s.Total), profit is { } p ? IskText.PriceDifference(p) : null,
            Tone: profit switch { > 0 => "good", < 0 => "bad", _ => null }, Picture: Picture(s),
            More: Say.Filled(
                Say.Facts("",
                    (SalesText.ColDateTime, Say.When(s.When)), (SalesText.SaleType, kind), (SalesText.ColOwner, s.Owner), (SalesText.ColBuyer, s.Buyer), (SalesText.ColLocation, s.Location), (SalesText.ColContract, s.ContractTitle),
                    (SalesText.ColTotalSale, $"{s.Total:N2}"), (SalesText.ColBuildPrice, Isk(s.Build)), (SalesText.ColMarketPrice, Isk(s.Market)), (SalesText.BasisAcquisition, Isk(s.Acquired)), (SalesText.ColFees, $"{s.Fees:N2}"),
                    (SalesText.ColProfit, Isk(profit)), (SalesText.ColProfit2, profit is { } made && cost > 0 ? Percent(made / cost.Value) : null)),
                new(SalesText.ColItemS, [.. s.Parts.Select(p => new ScreenRow(Item(p), Value: $"{p.Quantity:N0}", Picture: Say.Type(p.TypeId)))])));
    }

    private static string? Isk(double? v) => v is { } isk ? $"{isk:N2}" : null;
    private static string? Percent(double? share) => share is { } s ? s.ToString("P1", CultureInfo.CurrentCulture) : null;
    private static string  Item(SalePart p) => SdeNames.Type(p.TypeId, p.Name);
    private static string? Picture(Sale s)  => s.Parts.Count > 0 ? Say.Type(s.Parts[0].TypeId) : null;
    private static string? Buyer(Sale s)    => s.BuyerKind switch { EntityKind.Pilot => Say.Portrait(s.BuyerId), EntityKind.PlayerCorp or EntityKind.NpcCorp => Say.Corporation(s.BuyerId), _ => null };

    private static string Items(Sale s) => s.Parts.Count switch
    {
        0 => s.ContractTitle.Length > 0 ? s.ContractTitle : SalesText.NoItems,
        1 when s.Parts[0].Quantity > 1 => $"{s.Parts[0].Quantity:N0} × {Item(s.Parts[0])}",
        1 => Item(s.Parts[0]),
        var n => Plurals.Format(SalesText.ResourceManager, nameof(SalesText.ItemsAndMoreOther), n - 1, Item(s.Parts[0])),
    };
}
