using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What the user has, and each of their corporations, over the last three months.</summary>
public sealed class NetWorthScreen(NetWorthService worth, OwnerDirectory owners) : ICompanionScreen
{
    private const int Days = 90, Before = 30;
    private const string Personal = "personal", DayFormat = "yyyy-MM-dd";

    public string Id   => "worth";
    public string Name => ShellText.NavNetWorth;
    public string Icon => "bars";
    public string Heading => ShellText.NavGroupFinance;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var corps = (await owners.CorporationsAsync(ct).ConfigureAwait(false)).Where(c => !c.IsPersonal).ToList();
        var corp  = corps.Find(c => c.Id.ToString(CultureInfo.InvariantCulture) == ask.Show);
        var now   = AppClock.UtcNow;
        var days  = await worth.HistoryAsync(corp?.Id, Day(now.AddDays(-Days)), Day(now), ct).ConfigureAwait(false);
        var reply = new ScreenReply(now, [], Show: corp is null ? Personal : ask.Show, Empty: PhoneText.WorthNone, AskAgain: 300,
            Choices: corps.Count == 0 ? null : [new(Personal, FinanceText.OwnerPersonal), .. corps.Select(c => new ScreenChoice(c.Id.ToString(CultureInfo.InvariantCulture), c.Name))]);
        if (days.Count == 0) return reply;

        var last = days[^1];
        // The first of the days since then: there may be none from the day itself.
        var from = Day(now.AddDays(-Before));
        var then = days.Find(d => string.CompareOrdinal(d.Date, from) >= 0) is { } d && d != last ? d : null;
        ScreenRow Part(string name, Func<NetWorthDay, double> of) => new(name, Value: IskText.Short(of(last)), Under: then is null || of(last) == of(then) ? null : IskText.PriceDifference(of(last) - of(then)));
        return reply with
        {
            Note     = Say.Lines(string.Format(FinanceText.AsOfDate, At(last).ToString(CommonText.DateFull)), then is null ? null : string.Format(PhoneText.WorthSince, At(then).ToString(CommonText.DateFull))),
            Sections = Say.Filled(
            [
                new("", [Part(FinanceText.LineNetWorthTotal, x => x.Total)], "figures"),
                days.Count > 1 ? new("", [], Chart: new([.. days.Select(At)], [new(FinanceText.LineNetWorthTotal, [.. days.Select(x => (double?)x.Total)])])) : null,
                new("",
                [
                    Part(FinanceText.LineAssets, x => x.Assets), Part(FinanceText.LineWallet, x => x.Wallet), Part(FinanceText.LineIndustryJobs, x => x.Industry), Part(FinanceText.LineSellOrders, x => x.SellOrders),
                    Part(FinanceText.LineBuyEscrow, x => x.BuyEscrow), Part(FinanceText.LineContractCollateral, x => x.Collateral), Part(FinanceText.LineContractValue, x => x.Contracts),
                ], "figures"),
            ]),
        };
    }

    private static string Day(DateTimeOffset at) => at.ToString(DayFormat, CultureInfo.InvariantCulture);
    private static DateTimeOffset At(NetWorthDay day) => new(DateTime.ParseExact(day.Date, DayFormat, CultureInfo.InvariantCulture), TimeSpan.Zero);
}
