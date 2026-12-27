using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What a corporation has been up to: the last day, its months, where its ISK comes from and goes, who did the most, and its projects.</summary>
public sealed class CorpActivityScreen(CorpActivityService activity, CorpTop10ExcludeService left, OwnerDirectory owners) : ICompanionScreen
{
    private const int Months = 12, Days = 30, Top = 10;

    public string Id   => "corp";
    public string Name => ShellText.NavCorpActivity;
    public string Icon => "shield";
    public string Heading => ShellText.NavGroupCorp;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var corps = await owners.CorporationsAsync(ct).ConfigureAwait(false);
        if (ask.Page is null && corps.Count != 1)
            return Say.Listed(new(AppClock.UtcNow, [], Empty: PhoneText.NoCorporations), corps, c => new(c.Name, $"[{c.Ticker}]", Picture: Say.Corporation(c.Id), Opens: string.Create(CultureInfo.InvariantCulture, $"corp/{c.Id}")));

        var corp = ask.Page is null ? corps[0] : corps.Find(c => c.Id.ToString(CultureInfo.InvariantCulture) == ask.Page) ?? throw new GoneException();
        var show = ask.Show is "months" or "income" or "expense" or "top" or "projects" ? ask.Show : "day";
        var reply = new ScreenReply(AppClock.UtcNow, [], Title: ask.Page is null ? null : corp.Name, Show: show, Empty: PhoneText.CorpNothing, AskAgain: 300,
            Choices:
            [
                new("day", FinanceText.Last24Hours), new("months", PhoneText.CorpMonths), new("income", FinanceText.Income), new("expense", FinanceText.Expenses), new("top", PhoneText.CorpTop), new("projects", CorpText.SummarySectionProjects),
            ]);
        return show switch
        {
            "months"   => reply with { Sections = await MonthsAsync(corp.Id, ct).ConfigureAwait(false) },
            "income"   => reply with { Note = LastDays, Sections = Types(await activity.GetIncomeByTypeAsync(corp.Id, Days, ct).ConfigureAwait(false)) },
            "expense"  => reply with { Note = LastDays, Sections = Types(await activity.GetExpenseByTypeAsync(corp.Id, Days, ct).ConfigureAwait(false)) },
            "top"      => reply with { Note = AppClock.UtcNow.ToString(CommonText.DateMonthYear), Sections = await TopAsync(corp.Id, ct).ConfigureAwait(false) },
            "projects" => Say.Listed(reply with { Find = "here" }, await activity.GetProjectsActiveAsync(corp.Id, ct).ConfigureAwait(false), Project),
            _          => reply with { Sections = await DayAsync(corp.Id, ct).ConfigureAwait(false) },
        };
    }

    private static string LastDays => string.Format(PhoneText.LastDays, Days);

    private async Task<HashSet<long>> LeftOutAsync(CancellationToken ct)
    {
        await left.LoadAsync(ct).ConfigureAwait(false);
        return left.GetExcludeIds();
    }

    private async Task<IReadOnlyList<ScreenSection>> DayAsync(long corp, CancellationToken ct)
    {
        var skip    = await LeftOutAsync(ct).ConfigureAwait(false);
        var sums    = await activity.Get24hSummaryAsync(corp, ct).ConfigureAwait(false);
        var ratters = await activity.Get24hTopRattersAsync(corp, skip, ct).ConfigureAwait(false);
        var makers  = await activity.Get24hTopIndustryAsync(corp, skip, ct).ConfigureAwait(false);
        var miners  = await activity.Get24hTopMinersAsync(corp, skip, ct).ConfigureAwait(false);
        var kills   = await activity.Get24hKillsAsync(corp, ct).ConfigureAwait(false);
        return Say.Filled(
            new("", [new(CorpText.SummaryRowActivePlayers, Value: $"{sums.PlayerCount:N0}"), new(FinanceText.Income, Value: IskText.Short(sums.TotalIncome)), new(FinanceText.Expenses, Value: IskText.Short(sums.TotalExpense))], "figures"),
            People(CorpText.Top10TitleRatting, ratters), People(CorpText.Top10TitleIndustry, makers), People(CorpText.Top10TitleMining, miners),
            new(CorpText.TabKillsLosses, [.. kills.Select(Kill)]));

        static ScreenSection People(string title, IEnumerable<CorpActivityService.Activity24hPlayerRow> all) =>
            new(title, [.. all.Take(Top).Select(p => new ScreenRow(p.CharacterName, Value: IskText.Short(p.Value), Picture: p.CharacterId > 0 ? Say.Portrait(p.CharacterId) : null))]);
    }

    private static ScreenRow Kill(CorpActivityService.Activity24hKillRow k) =>
        new(k.ShipName, Say.Lines(Say.Dots(k.VictimName, k.VictimCorp), Say.Dots(SdeNames.SolarSystem(k.SolarSystemId, k.SystemName), Say.When(k.Time))), k.IskValue > 0 ? IskText.Short(k.IskValue) : null,
            Under: k.IsLoss ? CorpText.StintLosses : null, Tone: k.IsLoss ? "bad" : "good", Picture: Say.Type(k.VictimShipTypeId));

    private async Task<IReadOnlyList<ScreenSection>> MonthsAsync(long corp, CancellationToken ct)
    {
        var all = (await activity.GetMonthlyActivityAsync(corp, Months, ct).ConfigureAwait(false)).OrderBy(m => m.Month, StringComparer.Ordinal).ToList();
        if (all.Count == 0) return [];
        return Say.Filled(
        [
            all.Count > 1 ? new("", [], Chart: new([.. all.Select(m => At(m.Month))],
            [
                new(FinanceText.Income, [.. all.Select(m => (double?)m.TotalIncome)]), new(FinanceText.Expenses, [.. all.Select(m => (double?)m.TotalExpense)]),
            ], "months")) : null,
            new("", [.. all.AsEnumerable().Reverse().Select(Month)]),
        ]);
    }

    private static DateTimeOffset At(string month) => new(DateTime.ParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture), TimeSpan.Zero);

    private static ScreenRow Month(MonthlyActivityRow m) =>
        new(At(m.Month).ToString(CommonText.DateMonthYear), Say.Lines(Say.Dots(Say.Count(CorpText.SummaryRowKills, m.Kills), Say.Count(CorpText.SummaryRowLosses, m.Losses)), Say.Count(CorpText.SummaryRowActivePlayers, m.PlayersActive)),
            IskText.Short(m.TotalIncome - m.TotalExpense), CorpText.SummarySectionNet, Tone: m.TotalIncome >= m.TotalExpense ? "good" : "bad",
            More: Say.Filled(
                Say.Facts(CorpText.SummarySectionIncome, (CorpText.SummaryRowTotalIncome, $"{m.TotalIncome:N0}"), (CorpText.SummaryRowRattingTax, $"{m.RattingTax:N0}"), (CorpText.SummaryRowIndustryTax, $"{m.IndustryTax:N0}")),
                Say.Facts(CorpText.SummarySectionExpenses, (CorpText.SummaryRowTotalExpenses, $"{m.TotalExpense:N0}"), (CorpText.SummaryRowProjectPayouts, $"{m.ProjectPayouts:N0}")),
                Say.Facts(CorpText.SummarySectionCombat, (CorpText.SummaryRowKills, $"{m.Kills:N0}"), (CorpText.SummaryRowLosses, $"{m.Losses:N0}"), (CorpText.SummaryRowIskDestroyed, $"{m.IskDestroyed:N0}"),
                    (CorpText.SummaryRowIskLost, $"{m.IskLost:N0}"), (CorpText.SummaryRowIskEfficiency, m.IskEfficiency is { } share ? $"{share:N1}%" : null)),
                Say.Facts(CorpText.SummarySectionMining, (CorpText.SummaryRowUnitsMined, $"{m.UnitsMined:N0}"), (CorpText.SummaryRowMinedValue, $"{m.MinedValue:N0}")),
                Say.Facts(CorpText.SummarySectionMembers, (CorpText.SummaryRowActivePlayers, $"{m.PlayersActive:N0}"))));

    private static IReadOnlyList<ScreenSection> Types(List<CorpActivityService.WalletTypeRow> types)
    {
        if (types.Count == 0) return [];
        var all = types.Sum(t => Math.Abs(t.Amount));
        return
        [
            new("", [new(CorpText.SeriesTotal, Value: IskText.Short(all))], "figures"),
            new("", [.. types.OrderByDescending(t => Math.Abs(t.Amount)).Select(t => new ScreenRow(RefTypes.Label(t.RefType), $"{t.Count:N0} ×", IskText.Short(Math.Abs(t.Amount)), all > 0 ? (Math.Abs(t.Amount) / all).ToString("P1", CultureInfo.CurrentCulture) : null))]),
        ];
    }

    private async Task<IReadOnlyList<ScreenSection>> TopAsync(long corp, CancellationToken ct)
    {
        var skip  = await LeftOutAsync(ct).ConfigureAwait(false);
        var now   = AppClock.UtcNow;
        var since = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        List<(string Title, List<RankedPlayerRow> Rows, bool Isk)> lists =
        [
            (CorpText.Top10TitleRatting,   await activity.GetTopRattersAsync(corp, since, excludeIds: skip, ct: ct).ConfigureAwait(false), true),
            (CorpText.Top10TitleIndustry,  await activity.GetTopIndustryAsync(corp, since, excludeIds: skip, ct: ct).ConfigureAwait(false), true),
            (CorpText.Top10TitleMining,    await activity.GetTopMinersAsync(corp, since, excludeIds: skip, ct: ct).ConfigureAwait(false), true),
            (CorpText.Top10TitleKills,     await activity.GetTopKillersAsync(corp, since, excludeIds: skip, ct: ct).ConfigureAwait(false), false),
            (CorpText.Top10TitleSoloKills, await activity.GetTopSoloKillersAsync(corp, since, excludeIds: skip, ct: ct).ConfigureAwait(false), false),
        ];
        var names    = await activity.ResolveNamesAsync(lists.SelectMany(l => l.Rows.Take(Top)).Select(r => r.CharacterId), ct).ConfigureAwait(false);
        var projects = await activity.GetTopProjectContributorsAsync(corp, since, excludeIds: skip, ct: ct).ConfigureAwait(false);
        return Say.Filled(
        [
            .. lists.Select(l => new ScreenSection(l.Title, [.. l.Rows.Take(Top).Select(r => Person(r.Rank, r.CharacterId, names.GetValueOrDefault(r.CharacterId), l.Isk ? IskText.Short(r.Amount) : $"{r.Amount:N0}"))])),
            new(CorpText.Top10TitleProjects, [.. projects.Take(Top).Select((p, i) => Person(i + 1, p.CharacterId, p.Name, IskText.Short(p.IskPayout)))]),
        ]);

        static ScreenRow Person(int rank, long id, string? name, string value) => new($"{rank}. {name ?? string.Format(CorpText.FallbackCharacterName, id)}", Value: value, Picture: Say.Portrait(id));
    }

    private static ScreenRow Project(CorpProject p)
    {
        var done = p.ProgressDesired > 0 ? (double)p.ProgressCurrent / p.ProgressDesired : 0;
        return new(p.Name, Say.Dots($"{p.ProgressCurrent:N0} / {p.ProgressDesired:N0}", p.CreatorName), IskText.Short(p.RewardRemaining), done.ToString("P0", CultureInfo.CurrentCulture),
            More: Say.Filled(
                Say.Facts("",
                    (CorpText.FieldProgress, $"{p.ProgressCurrent:N0} / {p.ProgressDesired:N0}"), (CorpText.FieldTotalReward, $"{p.RewardInitial:N0}"), (CorpText.FieldRemainingReward, $"{p.RewardRemaining:N0}"),
                    (CorpText.FieldCareer, p.Career), (CorpText.FieldCreator, p.CreatorName), (CorpText.FieldCreated, p.Created is { } at ? Say.When(at) : null), (CorpText.FieldLastModified, Say.When(p.LastModified))),
                Say.Text(CorpText.FieldDescription, p.Description)));
    }
}
