using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What to buy at one place and sell at another: the two are picked first, and below them is what is worth carrying, with the hold a freighter's.</summary>
public sealed class TradeScreen(TradeOpportunitiesService trades, MarketSources sources, MarketGroupLists lists, BatchAddService groups, AppErrorLogger errors) : ICompanionScreen
{
    // What the desktop's tool starts with.
    private const double CargoM3 = 60_000;
    private const int    CapDays = 30;
    private const string ToBuyOrders = "buy", Undercut = "sell", From = "from", To = "to";

    public string Id   => "trade";
    public string Name => ShellText.NavTradeOpportunities;
    public string Icon => "swap";
    public string Heading => ShellText.NavGroupMarket;

    private sealed record Place(long Id, string Name, bool IsOwn);

    // Read out of every order there is, and seldom others: not for each question of a phone.
    private readonly Slowly<List<Place>> _places = new(TimeSpan.FromMinutes(10), "the places to trade between", errors);
    private readonly Slowly<TradePlan> _plans = new(TimeSpan.FromMinutes(10), "trade opportunities", errors);

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is not null) throw new GoneException();
        var (places, _, isReading) = await _places.GetAsync("", PlacesAsync, ask.Fresh, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        if (places is null) return new(AppClock.UtcNow, [], Empty: isReading ? PhoneText.WorkingOut : PhoneText.WorkingOutFailed, MoreSoon: isReading);
        if (places.Count == 0) return new(AppClock.UtcNow, [], Empty: PhoneText.NoMarkets);

        var (from, to) = (At(From), At(To));
        List<ScreenChoice> options = [.. places.Select(p => new ScreenChoice(IdOf(p), p.Name, p.IsOwn ? PhoneText.TradeOwnMarkets : PhoneText.TradeOtherPlaces))];
        List<ScreenPick> picks = [new(From, PhoneText.TradeFrom, options, from is null ? null : IdOf(from)), new(To, PhoneText.TradeTo, options, to is null ? null : IdOf(to))];
        if (from is null || to is null) return new(AppClock.UtcNow, [], Picks: picks, Empty: MarketText.ErrSelectBothStations);
        if (from == to)                 return new(AppClock.UtcNow, [], Picks: picks, Empty: MarketText.ErrSameStation);
        return await PlanAsync(from, to, ask, ct).ConfigureAwait(false) with { Picks = picks };

        Place? At(string end) => ask.Picks?.GetValueOrDefault(end) is { } id ? places.Find(p => IdOf(p) == id) : null;
    }

    private static string IdOf(Place p) => p.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Wherever orders are read, those the user has set up as a market first: around a trade hub there are hundreds.</summary>
    private async Task<List<Place>> PlacesAsync()
    {
        var own = (await sources.StoredAsync().ConfigureAwait(false)).Sources.SelectMany(s => new[] { s.LocationId, s.StationFilter ?? 0 }).ToHashSet();
        return
        [
            .. (await trades.StationsAsync().ConfigureAwait(false)).Select(s => new Place(s.LocationId, SdeNames.Location(s.LocationId, s.Name ?? string.Format(MarketText.StationUnknown, s.LocationId)), own.Contains(s.LocationId)))
                .OrderBy(p => !p.IsOwn).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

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

        var screen = new ScreenReply(at, [], Show: show, Choices: [new(ToBuyOrders, PhoneText.TradeToBuyOrders), new(Undercut, PhoneText.TradeUndercut)],
            Empty: plan is not null ? MarketText.StatusNoOpportunities : isMaking ? PhoneText.WorkingOut : PhoneText.WorkingOutFailed, MoreSoon: isMaking);
        if (plan is null || plan.Lines.Count == 0) return screen;
        return Say.Listed(screen with
        {
            Find     = "here",
            Note     = Say.Lines(string.Format(PhoneText.TradeLimits, CargoM3, CapDays), PriceAges.Of((from.Name, plan.SourceReadAt), (to.Name, plan.DestReadAt)),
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
