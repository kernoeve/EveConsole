using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What buyers have ordered, what there is of it, and what it makes.</summary>
public sealed class OrderTrackerScreen(TrackedOrderStore store) : ICompanionScreen
{
    private const string Pending = "pending", Completed = "completed", Canceled = "canceled";

    public string Id   => "tracker";
    public string Name => ShellText.NavOrderTracker;
    public string Icon => "truck";
    public string Heading => ShellText.NavGroupMarket;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var (orders, contracts) = await store.ListAsync(ct).ConfigureAwait(false);
        var show = ask.Show is Completed or Canceled ? ask.Show : Pending;
        return Say.Listed(new(AppClock.UtcNow, [], Show: show, Find: "here", Empty: PhoneText.TrackerNone,
            Choices: [new(Pending, Say.Count(TrackedOrderWords.Status(Pending), orders.Count(o => o.Order.Status == Pending))), new(Completed, TrackedOrderWords.Status(Completed)), new(Canceled, TrackedOrderWords.Status(Canceled))]),
            orders.Where(o => o.Order.Status == show).OrderByDescending(o => o.Order.CreatedAt), o => Row(o, contracts));
    }

    private static ScreenRow Row(TrackedOrderInfo info, Dictionary<int, LinkedContract> contracts)
    {
        var o        = info.Order;
        var needs    = TrackedOrderWords.Supply(o);
        var cost     = info.UnitCost is > 0 and { } unit ? unit * o.Units : (double?)null;
        var profit   = TrackedOrderWords.Profit(o, cost);
        var item     = SdeNames.Type(o.TypeId, info.TypeName ?? string.Format(SalesText.TypeNumbered, o.TypeId));
        var links    = OrderContractLinks.Of(o);
        var waiting  = o.Status == Pending && o.UnitsContracted > 0 ? $"{SalesText.ColOnContract}: {o.UnitsContracted:N0}" : null;
        var building = needs.InBuild > 0 ? string.Format(SalesText.UnitsInBuild, needs.InBuild) : null;
        var stock    = needs.ToSupply > 0 ? $"{SalesText.ColOnHand}: {needs.OnHand:N0}/{needs.ToSupply:N0}" : null;
        return new($"{(o.IsPriority ? "★ " : "")}{o.Units:N0} × {item}", Say.Lines(Say.Dots(o.IsBuy ? SalesText.ListingBuy : null, o.Buyer, info.Store), Say.Dots(stock, building, waiting)),
            IskText.Short(o.PurchasePrice), o.Status == Pending ? o.EstimatedDate : o.CompletedOn,
            Tone: o.AsksMore ? "bad" : needs.Short > 0 ? "warn" : needs.ToSupply > 0 || waiting is not null || o.Status == Completed ? "good" : null, Picture: Say.Type(o.TypeId),
            More: Say.Filled(
            [
                Say.Facts("",
                    (SalesText.ColStatus, TrackedOrderWords.Status(o.Status)), (SalesText.ColSide, o.IsBuy ? SalesText.ListingBuy : SalesText.ListingSell), (SalesText.ColBuyer, o.Buyer), (SalesText.ColContractTo, o.ContractToName), (SalesText.ColStore, info.Store),
                    (SalesText.ColOrder, o.OrderRef), (SalesText.ColCreated, Say.When(o.CreatedAt)), (SalesText.ColEstDate, o.EstimatedDate), (SalesText.ColCompleted, o.CompletedOn)),
                Say.Facts("",
                    (SalesText.ColPurchasePrice, $"{IskText.Short(o.PurchasePrice)} ISK"), (SalesText.ColBuildCost, cost is { } c ? $"{IskText.Short(c)} ISK" : null),
                    (SalesText.ColProfit, profit.Isk is { } p ? Say.Dots($"{IskText.Short(p)} ISK", profit.Percent is { } pct ? $"{pct:N1}%" : null) : null)),
                Say.Facts("",
                    (SalesText.ColOnHand, needs.ToSupply > 0 ? $"{needs.OnHand:N0}/{needs.ToSupply:N0}" : null), (SalesText.ColInBuild, needs.InBuild > 0 ? $"{needs.InBuild:N0}" : null), (SalesText.ColShort, needs.Short > 0 ? $"{needs.Short:N0}" : null),
                    (SalesText.ColOnContract, o.Status == Pending && o.UnitsContracted > 0 ? $"{o.UnitsContracted:N0}" : null), (SalesText.ColDelivered, o.UnitsDelivered > 0 ? $"{o.UnitsDelivered:N0}/{o.Units:N0}" : null)),
                Say.Text("", o.AsksMore ? string.Format(SalesText.TipContractsAskMore, IskText.Short(o.ContractedPrice), IskText.Short(o.PurchasePrice)) : null),
                Say.Text(SalesText.ColContract, links.Count > 0 ? TrackedOrderWords.Contracts(links, contracts) : null),
            ]));
    }
}
