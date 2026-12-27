using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The market orders of the user's characters and corporations against everyone else's, and those that have ended.</summary>
public sealed class OrdersScreen(MarketOrdersService orders) : ICompanionScreen
{
    private const int PastDays = 30;

    public string Id   => "orders";
    public string Name => ShellText.NavMarketOrders;
    public string Icon => "tag";
    public string Heading => ShellText.NavGroupMarket;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var open    = await orders.OpenAsync(ct).ConfigureAwait(false);
        var trouble = open.Orders.Where(o => o.NeedsAttention).ToList();
        var show    = ask.Show is "attention" or "sell" or "buy" or "past" ? ask.Show : trouble.Count > 0 ? "attention" : "sell";
        var reply   = new ScreenReply(AppClock.UtcNow, [], Show: show, Find: "here", Empty: show == "past" ? MarketText.NoOrdersForSelection : MarketText.OrdersNone,
            Choices:
            [
                new("attention", Say.Count(MarketText.OrdersFilterNeedAttention, trouble.Count)), new("sell", Say.Count(MarketText.OrderSideSell, open.Orders.Count(o => !o.IsBuy))),
                new("buy", Say.Count(MarketText.OrderSideBuy, open.Orders.Count(o => o.IsBuy))), new("past", MarketText.TabPastOrders),
            ]);
        if (show == "past")
            return Say.Listed(reply with { Note = string.Format(PhoneText.LastDays, PastDays) },
                // It asks for those placed since then, and one may have stood for three months.
                (await orders.PastAsync(AppClock.UtcNow.AddDays(-PastDays - 90), ct).ConfigureAwait(false))
                    .Where(o => (o.Ended ?? o.Opened) > AppClock.UtcNow.AddDays(-PastDays)).OrderByDescending(o => o.Ended ?? o.Opened).ToList(), Past);

        var shown = show switch { "attention" => trouble, "buy" => open.Orders.Where(o => o.IsBuy), _ => open.Orders.Where(o => !o.IsBuy) };
        return Say.Listed(reply with
        {
            Note = open.OrdersAt is not { } at ? null
                : open.MarketAt is { } market ? string.Format(MarketText.OrdersDataAge, at.ToLocalTime(), market.ToLocalTime()) : string.Format(MarketText.OrdersDataAgeNoMarket, at.ToLocalTime()),
            Sections =
            [
                new("",
                [
                    new(MarketText.ColSellOrderIsk, Value: IskText.Short(open.Orders.Where(o => !o.IsBuy).Sum(o => o.IskLeft))),
                    new(MarketText.ColBuyOrderIsk, Value: IskText.Short(open.Orders.Where(o => o.IsBuy).Sum(o => o.IskLeft))),
                ], "figures"),
            ],
        }, shown.OrderBy(o => o.State).ThenBy(o => o.ExpiresAt).ToList(), Open);
    }

    private static ScreenRow Open(OpenOrder o)
    {
        var place = Place(o.LocationId, o.LocationName);
        var side  = o.IsBuy ? MarketText.OrderSideBuy : MarketText.OrderSideSell;
        var state = MarketOrderWords.State(o);
        return new(SdeNames.Type(o.TypeId, o.TypeName), Say.Lines(Say.Dots(side, state), Say.Dots(o.Holder.OwnerName, place)), IskText.Price((double)o.Price), $"{o.VolumeRemain:N0} / {o.VolumeTotal:N0}",
            Tone: o.NeedsAttention ? "warn" : o.State == OrderState.Best ? "good" : null, Picture: Say.Type(o.TypeId),
            More: Say.Filled(Say.Facts("",
                (MarketText.ColOrderSide, side), (CharactersText.ColStatus, state), (WorklistText.ColStation, place), (IndustryText.Owner, o.Holder.OwnerName), (MarketText.ColOrderPlaced, o.Holder.PlacedByName),
                (PhoneText.Price, $"{o.Price:N2}"), (PhoneText.OrdersBestOther, o.Rival is { } rival ? $"{rival.Price:N2}" : null), (MarketText.ColOrderBehind, o is { IsBeaten: true, Behind: { } behind } ? $"{behind:N2}" : null),
                (PhoneText.OrdersPriceToSet, o.BeatingPrice is { } beat ? $"{beat:N2}" : null), (IndustryText.ColBuildCost, o.BuildCost is { } cost ? $"{cost:N2}" : null),
                (MarketText.ColRemaining, $"{o.VolumeRemain:N0} / {o.VolumeTotal:N0}"), (PhoneText.Isk, IskText.Short(o.IskLeft)),
                (MarketText.ColExpires, StandingBuyOrderService.FormatExpiry(o.ExpiresAt, AppClock.UtcNow))),
                o is { IsTracked: false, Rival: null } ? Say.Text("", MarketText.TipOrdersNotTracked) : null));
    }

    private static ScreenRow Past(PastOrder o) =>
        new(SdeNames.Type(o.TypeId, o.TypeName),
            Say.Lines(Say.Dots(o.IsBuy ? MarketText.OrderSideBuy : MarketText.OrderSideSell,
                o.Outcome switch { OrderOutcome.Filled => MarketText.OrderResultFilled, OrderOutcome.Expired => MarketText.OrderResultExpired, _ => MarketText.OrderResultCancelled },
                o.Ended is { } ended ? Say.When(ended) : null), Say.Dots(o.Holder.OwnerName, Place(o.LocationId, o.LocationName))),
            IskText.Short(o.Isk), $"{o.VolumeTraded:N0} / {o.VolumeTotal:N0}", Tone: o.Outcome == OrderOutcome.Filled ? "good" : "dim", Picture: Say.Type(o.TypeId));

    private static string Place(long id, string name) => name.Length > 0 ? SdeNames.Location(id, name) : id.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
