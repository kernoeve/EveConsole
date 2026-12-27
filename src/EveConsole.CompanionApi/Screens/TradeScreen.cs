using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What to buy at one place and sell at another: the two are picked one after the other, then what is worth carrying, with the hold a freighter's.</summary>
public sealed class TradeScreen(TradeOpportunitiesService trades, MarketGroupLists lists, BatchAddService groups, AppErrorLogger errors) : ICompanionScreen
{
    // What the desktop's tool starts with.
    private const double CargoM3 = 60_000;
    private const int    CapDays = 30;
    private const string ToBuyOrders = "buy", Undercut = "sell";

    public string Id   => "trade";
    public string Name => ShellText.NavTradeOpportunities;
    public string Icon => "swap";
    public string Heading => ShellText.NavGroupMarket;

    private sealed record Place(long Id, string Name);

    private readonly Slowly<TradePlan> _plans = new(TimeSpan.FromMinutes(10), "trade opportunities", errors);

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        List<Place> places =
        [
            .. (await trades.StationsAsync(ct).ConfigureAwait(false)).Select(s => new Place(s.LocationId, SdeNames.Location(s.LocationId, s.Name ?? string.Format(MarketText.StationUnknown, s.LocationId))))
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
        if (ask.Page is null) return Pick(PhoneText.TradeFrom, places, p => string.Create(CultureInfo.InvariantCulture, $"trade/{p.Id}"));

        var ends = ask.Page.Split('-').Select(e => long.TryParse(e, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? places.Find(p => p.Id == id) : null).ToList();
        return ends switch
        {
            [{ } from]                       => Pick(string.Format(PhoneText.TradeTo, from.Name), places.Where(p => p != from), p => string.Create(CultureInfo.InvariantCulture, $"trade/{from.Id}-{p.Id}")) with { Title = from.Name },
            [{ } from, { } to] when from != to => await PlanAsync(from, to, ask, ct).ConfigureAwait(false),
            _                                => throw new GoneException(),
        };
    }

    private static ScreenReply Pick(string asks, IEnumerable<Place> places, Func<Place, string> opens) =>
        new(AppClock.UtcNow, Say.Filled(new ScreenSection(asks, [.. places.Select(p => new ScreenRow(p.Name, Opens: opens(p)))])), Find: "here", Empty: PhoneText.NoMarkets);

    private async Task<ScreenReply> PlanAsync(Place from, Place to, ScreenAsk ask, CancellationToken ct)
    {
        var show  = ask.Show == Undercut ? Undercut : ToBuyOrders;
        var hides = UiState.GetBool(UiState.TradeHideDoubts, false);
        var which = string.Create(CultureInfo.InvariantCulture, $"{from.Id} {to.Id} {show} {hides}");
        var (plan, at, isMaking) = await _plans.GetAsync(which, async () =>
        {
            var left = new HashSet<int>();
            foreach (var (id, _) in await lists.ReadAsync(MarketGroupList.TradeExcluded).ConfigureAwait(false)) left.UnionWith(await groups.GetDescendantGroupIdsAsync(id).ConfigureAwait(false));
            return await trades.PlanAsync(new(from.Id, from.Name, to.Id, to.Name, show == Undercut, left, CargoM3, null, null, null, CapDays, hides)).ConfigureAwait(false)
                ?? throw new InvalidOperationException("the destination's region isn't known");
        }, ask.Fresh, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);

        var screen = new ScreenReply(at, [], Title: to.Name, Show: show, Choices: [new(ToBuyOrders, PhoneText.TradeToBuyOrders), new(Undercut, PhoneText.TradeUndercut)],
            Empty: plan is not null ? MarketText.StatusNoOpportunities : isMaking ? PhoneText.WorkingOut : PhoneText.WorkingOutFailed, MoreSoon: isMaking);
        if (plan is null || plan.Lines.Count == 0) return screen;
        return Say.Listed(screen with
        {
            Find     = "here",
            Note     = Say.Lines($"{from.Name} → {to.Name}", string.Format(PhoneText.TradeLimits, CargoM3, CapDays), PriceAges.Of((from.Name, plan.SourceReadAt), (to.Name, plan.DestReadAt)),
                plan.Hidden > 0 ? string.Format(MarketText.DoubtfulHidden, plan.Hidden) : null),
            Sections =
            [
                new("",
                [
                    new(MarketText.ColTotalProfit, Value: IskText.Short(plan.Lines.Sum(l => l.Profit))), new(MarketText.ColTotalCost, Value: IskText.Short(plan.Lines.Sum(l => l.Cost))),
                    new(MarketText.ColVolumeM2, Value: $"{plan.Lines.Sum(l => l.Units * l.Item.M3PerUnit):N0}"),
                ], "figures"),
            ],
        }, plan.Lines.OrderByDescending(l => l.Profit), Row);
    }

    private static ScreenRow Row(TradeLine l) => new(SdeNames.Type(l.Item.TypeId, l.Item.TypeName), Say.Dots($"× {l.Units:N0}", Say.Volume(l.Units * l.Item.M3PerUnit)), IskText.Short(l.Profit),
        l.Doubts.Count > 0 ? "⚠" : null, l.Doubts.Count > 0 ? "warn" : "good", Say.Type(l.Item.TypeId), More: Say.Filled(
            Say.Text("", MarketDoubts.Text(l.Doubts)),
            Say.Facts("", (MarketText.ColUnits, $"{l.Units:N0}"), (PhoneText.TradePays, IskText.Price(l.Cost / l.Units)), (PhoneText.TradePaysMost, l.LastBuy > l.FirstBuy ? IskText.Price(l.LastBuy) : null),
                (MarketText.ColDestPrice, IskText.Price(l.Sales / l.Units))),
            Say.Facts("", (MarketText.ColTotalCost, IskText.Short(l.Cost)), (MarketText.ColTotalProfit, IskText.Short(l.Profit)), (MarketText.ColProfitUnit, IskText.Price(l.Profit / l.Units)),
                (MarketText.ColVolumeM2, $"{l.Units * l.Item.M3PerUnit:N1}")),
            Say.Facts("", (MarketText.ColDestUnitsSold30d, l.DestSales.Known ? $"{l.DestSales.Units:N0}" : null), (MarketText.ColDestIskSold30d, l.DestSales.Known ? IskText.Short(l.DestSales.Isk) : null))));
}
