using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The buy orders the user means to keep up, those that want something done first.</summary>
public sealed class StandingOrdersScreen(StandingBuyOrderService standing) : ICompanionScreen
{
    private const string Everything = "all", Wanting = "wanting";

    public string Id   => "standing";
    public string Name => ShellText.NavStandingBuyOrders;
    public string Icon => "tag";
    public string Heading => ShellText.NavGroupMarket;

    private readonly Kept<List<StandingBuyOrderRow>> _all = new(TimeSpan.FromMinutes(1));

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var (all, at) = await _all.GetAsync(standing.BuildGridRowsAsync, ask.Fresh, ct).ConfigureAwait(false);
        var wanting   = all.Where(r => StandingOrderWords.Severity(r) < 2).ToList();
        var show      = ask.Show == Wanting ? Wanting : Everything;
        return Say.Listed(new(at, [], Show: show, Find: "here", Empty: all.Count == 0 ? MarketText.StatusNoStandingOrders : MarketText.StatusAllHealthy,
                Choices: all.Count == 0 ? null : [new(Everything, Say.Count(PhoneText.StandingAll, all.Count)), new(Wanting, Say.Count(PhoneText.StandingWanting, wanting.Count))]),
            (show == Wanting ? wanting : all).OrderBy(StandingOrderWords.Severity).ThenBy(Item, StringComparer.CurrentCulture), Row);
    }

    private static string Item(StandingBuyOrderRow r) => SdeNames.Type(r.TypeId, r.TypeName);

    private static ScreenRow Row(StandingBuyOrderRow r)
    {
        static string? Isk(double? price) => price is > 0 and { } p ? IskText.Price(p) : null;
        var isThere = r.MatchStatus == "matched";
        var note    = StandingOrderWords.Note(r);
        return new(Item(r), Say.Lines(SdeNames.Location(r.LocationId, r.LocationName), isThere ? note : null), StandingOrderWords.Status(r), isThere ? $"{r.VolumeRemain:N0} / {r.VolumeTotal:N0}" : null,
            StandingOrderWords.Severity(r) switch { 0 => "bad", 1 => "warn", _ => "good" }, Say.Type(r.TypeId), More: Say.Filled(
                Say.Text("", note),
                Say.Facts("", (MarketText.ColOurBid, Isk((double?)r.OurBestPrice)), (PhoneText.OrdersBestOther, r.IsLocationTracked ? Isk((double?)r.CompetingBestBid) ?? "—" : MarketText.OrderStateUnknown),
                    (AssetsText.GroupMarketValue, Isk(r.MarketValue)), (AssetsText.AssetColBuildCost, Isk(r.BuildCost))),
                Say.Facts("", (MarketText.ColRemaining, isThere ? $"{r.VolumeRemain:N0} / {r.VolumeTotal:N0}" : null), (MarketText.ColExpires, r.ExpiresAt is { } ends ? Say.When(ends) : null),
                    (MarketText.ColHeldBy, r.OwnerDisplay), (MarketText.ColPlacedBy, r.PlacedByName)),
                Say.Text("", r.IsLocationTracked ? null : MarketText.TipStationNotTracked)));
    }
}
