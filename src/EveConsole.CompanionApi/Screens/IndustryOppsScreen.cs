using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What is worth building: by kind, what sold at a profit over the last 30 days, priced and filtered as it was last left on the PC.</summary>
public sealed class IndustryOppsScreen(IndustryOpportunitiesService industry, AppErrorLogger errors) : ICompanionScreen
{
    public string Id   => "industryopps";
    public string Name => ShellText.NavIndustryOpportunities;
    public string Icon => "trend";
    public string Heading => ShellText.NavGroupIndustry;

    private readonly Slowly<IndustryOppsResult> _found = new(TimeSpan.FromMinutes(30), "industry opportunities", errors);

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var markets = await IndustryOpportunitiesService.LoadMarketConfigsAsync().ConfigureAwait(false);
        if (markets.Count == 0) return new(AppClock.UtcNow, [], Empty: PhoneText.NoMarkets);

        var left   = UiState.GetLong(UiState.IndustryOppsPriceAt, 0);
        var market = markets.Find(m => m.ConfigId == left) ?? markets[0];
        var query  = new IndustryOppsQuery
        {
            Mode         = Enum.TryParse<IndustryMode>(UiState.Get(UiState.IndustryOppsMode), out var mode) ? mode : IndustryMode.BuildAndSellOrder,
            ConfigId     = market.ConfigId,
            BpoOnly      = UiState.GetBool(UiState.IndustryOppsBpoOnly, true),
            OwnedOnly    = UiState.GetBool(UiState.IndustryOppsOwnedOnly, false),
            OwnedInvents = UiState.GetBool(UiState.IndustryOppsOwnedInvents, false),
        };
        var which = string.Create(CultureInfo.InvariantCulture, $"{query.Mode} {query.ConfigId} {query.BpoOnly} {query.OwnedOnly} {query.OwnedInvents}");
        var (found, at, isMaking) = await _found.GetAsync(which, async () => await industry.CalculateAllAsync(query).ConfigureAwait(false) ?? throw new InvalidOperationException("no such market"),
            ask.Fresh, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        if (found is null) return new(at, [], Empty: isMaking ? PhoneText.WorkingOut : PhoneText.WorkingOutFailed, MoreSoon: isMaking);

        var hides    = UiState.GetBool(UiState.IndustryOppsHideDoubts, false);
        var kinds    = IndustryOppsSections.All.Select(s => (s.Key, s.Title, Rows: IndustryOppsSections.Rows(found.Rows.Where(r => !hides || !r.HasDoubts), s))).Where(k => k.Rows.Count > 0).ToList();
        var chosen   = kinds.Find(k => k.Key == ask.Show) is { Key: not null } asked ? asked : kinds.FirstOrDefault();
        var place    = SdeNames.Location(market.LocationId, market.Name);
        return Say.Listed(new(at, [], Show: chosen.Key, Find: "here", Empty: IndustryText.OppsSummaryEmpty, MoreSoon: isMaking,
                Choices: kinds.Count > 0 ? [.. kinds.Select(k => new ScreenChoice(k.Key, Say.Count(k.Title, k.Rows.Count)))] : null,
                Note: Say.Lines(string.Format(PhoneText.OppsPricedAt, place), PriceAges.Of((place, found.PricesReadAt)))),
            chosen.Rows ?? [], Row);
    }

    private static ScreenRow Row(IndustryRow r) => new(r.TypeName,
        Say.Dots($"{IndustryText.ColMargin30d} {r.Margin30dDisplay}", string.Format(PhoneText.UnitsSold, r.UnitVol30d)), IskText.Short(r.Profit30d), r.HasDoubts ? "⚠" : null,
        r.HasDoubts ? "warn" : "good", Say.Type(r.TypeId), More: Say.Filled(
            Say.Text("", MarketDoubts.Text(r.Doubts)),
            Say.Facts("", (IndustryText.ColBuildCost, IskText.Price(r.BuildCost)), (IndustryText.ColSellPrice, r.SellPriceDisplay), (IndustryText.ColProfitUnit, IskText.Price(r.ProfitPerUnit)), (IndustryText.ColMargin, r.MarginDisplay)),
            Say.Facts(IndustryText.OppsSales30dLabel, (IndustryText.OppsColUnits, r.UnitVol30dDisplay), (IndustryText.OppsColAvg, r.AvgPrice30dDisplay), (IndustryText.OppsColSales, IskText.Short(r.IskVol30d)),
                (IndustryText.OppsColProfit, IskText.Short(r.Profit30d))),
            Say.Facts("", (IndustryText.ColBuildTime, r.BuildTimeDisplay), (IndustryText.ColProfitSlotDay, r.SlotDays > 0 ? IskText.Short(r.ProfitPerSlotDay) : null)),
            Say.Text("", r.HasSellOrders ? null : IndustryText.OppsReportHistoryPriced)));
}
