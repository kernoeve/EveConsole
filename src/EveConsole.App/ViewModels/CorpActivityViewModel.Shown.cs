using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using ReactiveUI.Reactive;
using static EveConsole.Services.CorpActivityService;

namespace EveConsole.ViewModels;

/// <summary>A row about a pilot, or about a corporation that pays tax: its picture and name are drawn the same in every list, and picking it shows what they did.</summary>
public interface ICorpMemberRow
{
    long   MemberId   { get; }
    string MemberName { get; }

    /// <summary>What tells the row from the others of its list, so that it can be picked again after a refresh has replaced it.</summary>
    object RowKey { get; }

    string? Picture => PathOf(MemberId);

    /// <summary>A portrait or a logo on EVE's image server, for <c>WebImage</c>.</summary>
    static string? PathOf(long id) => id <= 0 ? null : EntityLinks.KindOf(id) switch
    {
        EntityKind.Pilot or EntityKind.Agent        => $"characters/{id}/portrait?size=64",
        EntityKind.PlayerCorp or EntityKind.NpcCorp => $"corporations/{id}/logo?size=64",
        EntityKind.Alliance                         => $"alliances/{id}/logo?size=64",
        EntityKind.Faction                          => $"corporations/{id}/logo?size=64",
        _                                           => null,
    };
}

/// <summary>What Corp Activity shows of what it has loaded: the period, the Wallet tab's choice, the figures above each list, and what is beside a picked row.</summary>
public partial class CorpActivityViewModel
{
    private const int TabActivity = 0, TabMonthly = 1, TabWallet = 2, TabMining = 3, TabKills = 4, TabTop10 = 6;

    // ── One period ────────────────────────────────────────────────────────────

    private ChartPeriodOption _selectedPeriod;
    public ChartPeriodOption SelectedPeriod
    {
        get => _selectedPeriod;
        // A list that goes away hands back null, which is no choice.
        set { if (value is not null) this.RaiseAndSetIfChanged(ref _selectedPeriod, value); }
    }

    /// <summary>The tabs the period is for; the others are of a day, of months or of what is running now.</summary>
    public bool ShowsPeriod => SelectedOuterTabIndex is TabWallet or TabMining or TabKills;

    /// <summary>Whether a table with columns to choose is on the screen. The day's three lists have two columns each, and the kill list has none.</summary>
    public bool HasColumns => SelectedOuterTabIndex is TabMonthly or TabWallet or TabMining or ProjectsOuterTabIndex
                              || (SelectedOuterTabIndex == TabKills && KillsInnerTabIndex == 0);

    private int _killsInnerTabIndex;
    public int KillsInnerTabIndex
    {
        get => _killsInnerTabIndex;
        set { this.RaiseAndSetIfChanged(ref _killsInnerTabIndex, value); this.RaisePropertyChanged(nameof(HasColumns)); }
    }

    private void RaiseTabShown()
    {
        this.RaisePropertyChanged(nameof(ShowsPeriod));
        this.RaisePropertyChanged(nameof(HasColumns));
    }

    private CancellationTokenSource? _periodCts;

    /// <summary>Everything the period is for, the tab on the screen first. A period picked before this is done starts it over.</summary>
    private async Task ReloadPeriodAsync()
    {
        if (SelectedCorp is null) return;
        if (_periodCts is { } running) await running.CancelAsync();
        var cts = _periodCts = new CancellationTokenSource();
        var ct  = cts.Token;
        var id  = (long)SelectedCorp.Id;

        List<(int Tab, string Name, string Label, Func<Task> Load)> steps =
        [
            (TabWallet, "income",    CorpText.StepIncome,    () => LoadIncomeByTypeAsync(id, ct)),
            (TabWallet, "expense",   CorpText.StepExpense,   () => LoadExpenseByTypeAsync(id, ct)),
            (TabWallet, "ratting",   CorpText.StepRatting,   () => LoadRattingTabAsync(id, ct)),
            (TabWallet, "industry",  CorpText.StepIndustry,  () => LoadIndustryTabAsync(id, ct)),
            (TabWallet, "donations", CorpText.StepDonations, () => LoadDonationTabAsync(id, ct)),
            (TabWallet, "figures",   CorpText.StepWallet,    () => LoadWalletHeadAsync(id, ct)),
            (TabMining, "mining",    CorpText.StepMining,    () => LoadMiningLedgerAsync(id, ct)),
            (TabKills,  "kills",     CorpText.StepKills,     () => LoadKillsTabAsync(id, ct)),
        ];
        foreach (var s in steps.OrderBy(s => s.Tab == SelectedOuterTabIndex ? 0 : 1))
        {
            await ReloadTabSafeAsync(s.Name, s.Label, s.Load);
            if (ct.IsCancellationRequested) return;
        }
        await FreshenDetailsAsync();
    }

    // ── The Wallet tab ────────────────────────────────────────────────────────

    private const int WalletIncome = 0, WalletExpense = 1, WalletRatting = 2, WalletIndustry = 3;

    public IReadOnlyList<string> WalletChoices { get; } =
        [CorpText.WalletAllIncome, CorpText.WalletAllExpenses, CorpText.SummaryRowRattingTax, CorpText.SummaryRowIndustryTax, CorpText.SummaryRowDonations];

    private int _walletChoice;
    public int WalletChoice
    {
        get => _walletChoice;
        set
        {
            if (value < 0 || value == _walletChoice) return;
            CloseDetails();
            this.RaiseAndSetIfChanged(ref _walletChoice, value);
            foreach (var name in (string[])[nameof(ShowWalletTypes), nameof(ShowWalletPayers), nameof(ShowIncomeFilter), nameof(ShowExpenseFilter),
                                            nameof(WalletTypeRows), nameof(WalletPayerRows), nameof(WalletEntryRows), nameof(WalletChartTitle)])
                this.RaisePropertyChanged(name);
            RaiseWalletShown();
        }
    }

    /// <summary>All income and all expenses are added up by what they were for, the taxes and donations by who paid.</summary>
    public bool ShowWalletTypes   => WalletChoice is WalletIncome or WalletExpense;
    public bool ShowWalletPayers  => !ShowWalletTypes;
    public bool ShowIncomeFilter  => WalletChoice == WalletIncome;
    public bool ShowExpenseFilter => WalletChoice == WalletExpense;

    public IEnumerable<WalletTypeRowVm> WalletTypeRows => WalletChoice == WalletExpense ? ExpenseTypeRows : IncomeTypeRows;

    public IEnumerable<TaxPayerRowVm> WalletPayerRows => WalletChoice switch
    {
        WalletRatting  => RattingTaxRows,
        WalletIndustry => IndustryTaxRows,
        _              => DonationRows,
    };

    public BulkObservableCollection<WalletDetailRowVm> WalletEntryRows => WalletChoice switch
    {
        WalletIncome   => IncomeDetailRows,
        WalletExpense  => ExpenseDetailRows,
        WalletRatting  => RattingDetailRows,
        WalletIndustry => IndustryDetailRows,
        _              => DonationDetailRows,
    };

    public int WalletEntryCount => WalletEntryRows.Count;

    public string WalletChartTitle => WalletChoice switch
    {
        WalletIncome   => CorpText.IncomeByTypeLabel,
        WalletExpense  => CorpText.ExpensesByTypeLabel,
        WalletRatting  => CorpText.DailyRattingTaxLabel,
        WalletIndustry => CorpText.DailyIndustryTaxLabel,
        _              => CorpText.DailyDonationsLabel,
    };

    public IEnumerable<ISeries> WalletSeries => WalletChoice switch
    {
        WalletIncome   => IncomeSeries,
        WalletExpense  => ExpenseSeries,
        WalletRatting  => RattingDailySeries,
        WalletIndustry => IndustryDailySeries,
        _              => DonationDailySeries,
    };

    public IEnumerable<Axis> WalletXAxes => WalletChoice switch
    {
        WalletIncome   => IncomeXAxes,
        WalletExpense  => ExpenseXAxes,
        WalletRatting  => RattingDailyXAxes,
        WalletIndustry => IndustryDailyXAxes,
        _              => DonationDailyXAxes,
    };

    public IEnumerable<Axis> WalletYAxes => WalletChoice switch
    {
        WalletIncome   => IncomeYAxes,
        WalletExpense  => ExpenseYAxes,
        WalletRatting  => RattingDailyYAxes,
        WalletIndustry => IndustryDailyYAxes,
        _              => DonationDailyYAxes,
    };

    private void RaiseWalletShown()
    {
        this.RaisePropertyChanged(nameof(WalletXAxes));
        this.RaisePropertyChanged(nameof(WalletYAxes));
        this.RaisePropertyChanged(nameof(WalletSeries));
        this.RaisePropertyChanged(nameof(WalletEntryCount));
    }

    // ── The figures above each list ───────────────────────────────────────────

    private IReadOnlyList<HeadlineFigure> _activityHead = [], _monthlyHead = [], _walletHead = [], _miningHead = [], _killsHead = [], _projectsHead = [];
    public IReadOnlyList<HeadlineFigure> ActivityHead { get => _activityHead; private set => this.RaiseAndSetIfChanged(ref _activityHead, value); }
    public IReadOnlyList<HeadlineFigure> MonthlyHead  { get => _monthlyHead;  private set => this.RaiseAndSetIfChanged(ref _monthlyHead,  value); }
    public IReadOnlyList<HeadlineFigure> WalletHead   { get => _walletHead;   private set => this.RaiseAndSetIfChanged(ref _walletHead,   value); }
    public IReadOnlyList<HeadlineFigure> MiningHead   { get => _miningHead;   private set => this.RaiseAndSetIfChanged(ref _miningHead,   value); }
    public IReadOnlyList<HeadlineFigure> KillsHead    { get => _killsHead;    private set => this.RaiseAndSetIfChanged(ref _killsHead,    value); }
    public IReadOnlyList<HeadlineFigure> ProjectsHead { get => _projectsHead; private set => this.RaiseAndSetIfChanged(ref _projectsHead, value); }

    /// <summary>How it moved against the period before; nothing where that is not known or was nothing.</summary>
    internal static string Against(decimal now, decimal? before)
    {
        if (before is not > 0m) return "";
        var percent = Math.Round((now - before.Value) / before.Value * 100m);
        return string.Format(CorpText.HeadAgainstBefore, percent > 0 ? $"▲ {percent:N0}%" : percent < 0 ? $"▼ {-percent:N0}%" : "0%");
    }

    private static HeadlineFigure Isk(string caption, decimal value, string detail = "", FigureTone tone = FigureTone.Plain) =>
        new(caption, IskText.ShortOrDash(value), tone) { Detail = detail };

    private static HeadlineFigure Count(string caption, long value, string detail = "", FigureTone tone = FigureTone.Plain) =>
        new(caption, value.ToString("N0"), tone) { Detail = detail };

    private static HeadlineFigure Member(string caption, long id, string name, decimal value) =>
        new(caption, name) { Portrait = ICorpMemberRow.PathOf(id), Detail = IskText.Short(value) };

    private void ShowActivityHead(Activity24hSummary day, List<Activity24hKillRow> kills)
    {
        var losses = kills.Count(k => k.IsLoss);
        ActivityHead =
        [
            Count(CorpText.SummaryRowActivePlayers, day.PlayerCount),
            Isk(CorpText.SummarySectionIncome, day.TotalIncome, tone: FigureTone.Good),
            Isk(CorpText.SummarySectionExpenses, day.TotalExpense, tone: FigureTone.Bad),
            Count(CorpText.SummaryRowKills, kills.Count - losses),
            Count(CorpText.SummaryRowLosses, losses, tone: losses > 0 ? FigureTone.Bad : FigureTone.Plain),
        ];
    }

    /// <summary>The month under way, and what the last one came to in full: how far along the month is differs by the day, so it is not put as a percentage.</summary>
    private void ShowMonthlyHead(List<MonthlyActivityRow> rows)
    {
        var months = rows.OrderByDescending(r => r.Month, StringComparer.Ordinal).ToList();
        if (months.Count == 0) { MonthlyHead = []; return; }
        var now  = months[0];
        var last = months.Count > 1 ? months[1] : null;
        string Last(Func<MonthlyActivityRow, string> of) => last is null ? "" : string.Format(CorpText.HeadInMonth, of(last), last.Month);
        MonthlyHead =
        [
            new(CorpText.HeadMonth, now.Month),
            Isk(CorpText.SummarySectionIncome, now.TotalIncome, Last(r => IskText.ShortOrDash(r.TotalIncome)), FigureTone.Good),
            Isk(CorpText.SummarySectionExpenses, now.TotalExpense, Last(r => IskText.ShortOrDash(r.TotalExpense)), FigureTone.Bad),
            Isk(CorpText.SummaryRowMinedValue, now.MinedValue, Last(r => IskText.ShortOrDash(r.MinedValue))),
            Count(CorpText.SummaryRowKills, now.Kills, Last(r => r.Kills.ToString("N0"))),
            Count(CorpText.SummaryRowLosses, now.Losses, Last(r => r.Losses.ToString("N0"))),
            Count(CorpText.SummaryRowActivePlayers, now.PlayersActive, Last(r => r.PlayersActive.ToString("N0"))),
        ];
    }

    private async Task LoadWalletHeadAsync(long corpId, CancellationToken ct)
    {
        var sums   = await _service.GetWalletComparedAsync(corpId, SelectedPeriod.Days, ct);
        var before = sums.IncomeBefore - sums.ExpenseBefore;
        var net    = sums.Income - sums.Expense;
        var payers = RattingTaxRows.Concat(IndustryTaxRows).Concat(DonationRows)
            .GroupBy(r => r.EntityId).Select(g => (Id: g.Key, g.First().Name, Paid: g.Sum(r => r.AmountRaw)))
            .OrderByDescending(p => p.Paid).ToList();

        List<HeadlineFigure> head =
        [
            Isk(CorpText.SummarySectionIncome, sums.Income, Against(sums.Income, sums.IncomeBefore), FigureTone.Good),
            Isk(CorpText.SummarySectionExpenses, sums.Expense, Against(sums.Expense, sums.ExpenseBefore), FigureTone.Bad),
            new(CorpText.SummarySectionNet, net == 0 ? "—" : (net < 0 ? "-" : "") + IskText.Short(Math.Abs(net)), net < 0 ? FigureTone.Bad : FigureTone.Plain) { Detail = net > 0 ? Against(net, before) : "" },
            Count(CorpText.HeadPaidIn, payers.Count) with { Tip = CorpText.HeadPaidInTip },
        ];
        if (payers.Count > 0) head.Add(Member(CorpText.HeadTopPayer, payers[0].Id, payers[0].Name, payers[0].Paid));
        WalletHead = head;
    }

    private void ShowMiningHead(List<MiningLedgerRow> rows, double? before)
    {
        var value = rows.Sum(r => r.ReprocessedValue);
        List<HeadlineFigure> head =
        [
            Isk(CorpText.SummaryRowMinedValue, (decimal)value, Against((decimal)value, (decimal?)before)) with { Tip = YieldsText },
            Count(CorpText.HeadMiners, rows.Select(r => r.CharacterId).Distinct().Count()),
        ];
        if (rows.GroupBy(r => r.CharacterId).MaxBy(g => g.Sum(r => r.ReprocessedValue)) is { } miner)
            head.Add(Member(CorpText.HeadTopMiner, miner.Key, miner.First().CharacterName, (decimal)miner.Sum(r => r.ReprocessedValue)));
        if (rows.GroupBy(r => r.TypeId).MaxBy(g => g.Sum(r => r.ReprocessedValue)) is { } ore)
            head.Add(new(CorpText.HeadMostMined, SdeNames.Type(ore.Key, ore.First().TypeName)) { TypeId = ore.Key, Detail = IskText.Short((decimal)ore.Sum(r => r.ReprocessedValue)) });
        MiningHead = head;
    }

    private void ShowKillsHead(List<Activity24hKillRow> kills, (int Kills, int Losses)? before)
    {
        var losses    = kills.Count(k => k.IsLoss);
        var destroyed = kills.Where(k => !k.IsLoss).Sum(k => k.IskValue);
        var lost      = kills.Where(k => k.IsLoss).Sum(k => k.IskValue);
        KillsHead =
        [
            Count(CorpText.SummaryRowKills, kills.Count - losses, Against(kills.Count - losses, before?.Kills), FigureTone.Good),
            Count(CorpText.SummaryRowLosses, losses, Against(losses, before?.Losses), FigureTone.Bad),
            Isk(CorpText.SummaryRowIskDestroyed, destroyed),
            Isk(CorpText.SummaryRowIskLost, lost),
            new(CorpText.SummaryRowIskEfficiency, destroyed + lost > 0 ? $"{destroyed / (destroyed + lost) * 100m:F1}%" : "—"),
        ];
    }

    private void ShowProjectsHead(List<Models.CorpProject> active)
    {
        List<HeadlineFigure> head =
        [
            Count(CorpText.HeadActiveProjects, active.Count),
            Isk(CorpText.FieldTotalReward, (decimal)active.Sum(p => p.RewardInitial)),
            Isk(CorpText.FieldRemainingReward, (decimal)active.Sum(p => p.RewardRemaining)),
        ];
        if (active.Where(p => p.ProgressDesired > 0).MaxBy(p => (double)p.ProgressCurrent / p.ProgressDesired) is { } nearest)
        {
            var done = (double)nearest.ProgressCurrent / nearest.ProgressDesired;
            head.Add(new(CorpText.HeadNearestDone, $"{done * 100:F0}%") { Detail = nearest.Name, Filled = done });
        }
        ProjectsHead = head;
    }

    // ── What is beside the row ────────────────────────────────────────────────

    private RowDetailsViewModel? _details;
    public RowDetailsViewModel? Details
    {
        get => _details;
        private set { this.RaiseAndSetIfChanged(ref _details, value); this.RaisePropertyChanged(nameof(IsProjectShown)); }
    }

    /// <summary>The panel is about the project picked: its progress and who worked on it are drawn above the rest.</summary>
    public bool IsProjectShown => Details is not null && _member is null;

    /// <summary>Raised when the panel is closed, so that the lists drop their pick, and when a refresh has replaced the rows, so that they pick it again.</summary>
    public event Action? Unpicked, Refilled;

    private (long Id, string Name)? _member;
    private long _detailsRead;

    /// <summary>A row was picked in one of the lists of pilots.</summary>
    public void ShowMember(ICorpMemberRow row)
    {
        if (row.MemberId <= 0 || (_member?.Id == row.MemberId && Details is not null)) return;
        if (SelectedProject is not null) DropProject();
        _member = (row.MemberId, row.MemberName);
        var (_, _, _, period) = MemberRange();
        Details = new(0, row.MemberName, CloseDetails)
        {
            Under    = period,
            Portrait = row.Picture,
            OpenText = CorpText.TipOpenInTheEntityBrowser,
            OpenOwn  = () => OpenMember(row),
        };
        _ = FreshenDetailsAsync();
    }

    public static void OpenMember(ICorpMemberRow row)
    {
        if (row.MemberId > 0) EntityNavigator.Instance.Entity(EntityLinks.KindOf(row.MemberId), row.MemberId);
    }

    /// <summary>What the list picked from is of: the last day, the chosen month, or the period.</summary>
    private (DateTimeOffset Since, DateTimeOffset Until, DateTimeOffset? MinedSince, string Named) MemberRange()
    {
        var now = AppClock.UtcNow;
        if (SelectedOuterTabIndex == TabActivity) return (now.AddHours(-24), now, now.AddHours(-48), CorpText.HeadLast24Hours);
        if (SelectedOuterTabIndex == TabTop10)
        {
            var (since, until) = GetTop10DateRange();
            return (since, until, null, $"{SelectedTop10Month?.Name} {SelectedTop10Year}");
        }
        return (now.AddDays(-SelectedPeriod.Days), now, null, SelectedPeriod.Label);
    }

    /// <summary>What the panel says, read again: for a pilot just picked, and after a refresh or another period.</summary>
    private async Task FreshenDetailsAsync()
    {
        Refilled?.Invoke();
        if (_member is not { } member || SelectedCorp is null || Details is null) return;
        var read = ++_detailsRead;
        var (since, until, minedSince, period) = MemberRange();
        try
        {
            var did = await _service.GetMemberActivityAsync((long)SelectedCorp.Id, member.Id, since, until, minedSince);
            if (read != _detailsRead || _member?.Id != member.Id || Details is not { } shown) return;
            if (shown.Under != period)
                Details = shown = new(0, shown.Name, CloseDetails) { Under = period, Portrait = shown.Portrait, OpenText = shown.OpenText, OpenOwn = shown.OpenOwn };
            shown.Groups = GroupsOf(did, EntityLinks.KindOf(member.Id) == EntityKind.Pilot);
            if (!shown.HasChart) shown.ShowMonths(CorpText.HeadPaidByMonth, did.Months);
        }
        catch (Exception ex) { _errorLogger?.Log("CorpActivityViewModel", "What a pilot did", ex); }
    }

    private static List<RowDetailGroup> GroupsOf(MemberActivity did, bool pilot)
    {
        static RowDetailLine Paid(string label, decimal value, FigureTone tone = FigureTone.Good) =>
            new(label, IskText.ShortOrDash(value), value > 0 ? tone : FigureTone.Plain);
        List<RowDetailGroup> groups =
        [
            new(CorpText.HeadPaidToCorp,
            [
                Paid(CorpText.SummaryRowRattingTax, did.RattingTax), Paid(CorpText.SummaryRowIndustryTax, did.IndustryTax), Paid(CorpText.SummaryRowDonations, did.Donations),
            ]),
        ];
        // A corporation pays tax and gives; it does not mine, fight or work on projects.
        if (!pilot) return groups;
        groups.Add(new(CorpText.SummarySectionMining,
        [
            new(CorpText.SummaryRowMinedValue, IskText.ShortOrDash((decimal)did.MinedValue)), new(CorpText.SummaryRowUnitsMined, did.UnitsMined > 0 ? did.UnitsMined.ToString("N0") : "—"),
        ]));
        groups.Add(new(CorpText.SummarySectionCombat,
        [
            new(CorpText.SummaryRowKills, did.Kills.ToString("N0"), did.Kills > 0 ? FigureTone.Good : FigureTone.Plain),
            new(CorpText.SummaryRowLosses, did.Losses.ToString("N0"), did.Losses > 0 ? FigureTone.Bad : FigureTone.Plain),
        ]));
        groups.Add(new(CorpText.SummarySectionProjects, [Paid(CorpText.HeadPaidOutToThem, did.ProjectPayouts, FigureTone.Plain)]));
        return groups;
    }

    // ── A project ─────────────────────────────────────────────────────────────

    private string? _projectShown;

    /// <summary>The project picked, in the panel. A refresh brings the same project as a new row, which leaves the panel up.</summary>
    private void ShowProject(CorpProjectRowVm? row)
    {
        if (row is null)
        {
            if (_projectShown is null) return;
            _projectShown = null;
            Details = null;
            return;
        }
        _member = null;
        if (_projectShown == row.Source.ProjectId && Details is not null) return;
        _projectShown = row.Source.ProjectId;
        Details = new(0, row.Name, CloseDetails) { Under = row.ConfigType, Text = row.Source.Description ?? "" };
    }

    /// <summary>Its figures and what it asks for, once they are read.</summary>
    private void FillProject(Models.CorpProject p)
    {
        if (Details is not { } shown || _projectShown != p.ProjectId || SelectedProject?.Source.ProjectId != p.ProjectId) return;
        // The name, the kind and the description head the panel, and the progress is drawn.
        string[] above = [CorpText.FieldName, CorpText.FieldType, CorpText.FieldDescription, CorpText.FieldProgress];
        List<RowDetailGroup> groups = [new(CorpText.HeadProject, [.. ProjectInfoFields.Where(f => !above.Contains(f.Label)).Select(f => new RowDetailLine(f.Label, f.Value))])];
        if (ProjectConfigFields.Count > 0) groups.Add(new(CorpText.HeadProjectAsks, [.. ProjectConfigFields.Select(f => new RowDetailLine(f.Label, f.Value))]));
        shown.Groups = groups;
    }

    private void DropProject()
    {
        _selectedActiveProject = _selectedHistoryProject = null;
        this.RaisePropertyChanged(nameof(SelectedActiveProject));
        this.RaisePropertyChanged(nameof(SelectedHistoryProject));
        SelectedProject = null;
    }

    private void CloseDetails()
    {
        _member = null;
        DropProject();
        Details = null;
        Unpicked?.Invoke();
    }

    // ── The month's summary in boxes ──────────────────────────────────────────

    private IReadOnlyList<MonthSummaryStackVm> _summaryStacks = [];
    public IReadOnlyList<MonthSummaryStackVm> SummaryStacks { get => _summaryStacks; private set => this.RaiseAndSetIfChanged(ref _summaryStacks, value); }
}

/// <summary>A section of the Monthly Summary: what it adds up to, or its only line, over its rows.</summary>
public sealed class MonthSummaryBoxVm
{
    /// <summary>The section's own name. ⚠️ Not the reader's: theirs is written for the posts, with codes that are pictures only in their Slack, and the Top 10 lists leave it to the posts too.</summary>
    public string Title { get; }

    public MonthSummaryLineVm? Main { get; }
    public IReadOnlyList<MonthSummaryLineVm> Rows { get; }

    public bool    HasMain         => Main is not null;
    public string? MainLabel       => Main?.Label;
    public string? MainValue       => Main?.Value;
    public IBrush? MainBrush       => Main?.ValueBrush;
    public IBrush? MainChangeBrush => Main?.ChangeBrush;

    /// <summary>How far the main figure moved, with the percentage where there is one.</summary>
    public string MainChange => Main is null ? "" : Main.Percent.Length > 0 && Main.Change is ['+' or '-', ..] ? $"{Main.Change} ({Main.Percent})" : Main.Change;

    public MonthSummaryBoxVm(string title, IReadOnlyList<MonthSummaryLineVm> lines)
    {
        Title = title;
        Main  = lines.Count == 1 ? lines[0] : lines.FirstOrDefault(l => l.IsTotal);
        Rows  = [.. lines.Where(l => l != Main)];
    }
}

/// <summary>What stands in one column of the Monthly Summary: a box, or two short ones, the last as tall as the row leaves it.</summary>
public sealed record MonthSummaryStackVm(MonthSummaryBoxVm? Top, MonthSummaryBoxVm Last)
{
    /// <summary>The short sections two to a column (net over mining, projects over members), so that the columns come out about equally tall.</summary>
    public static IReadOnlyList<MonthSummaryStackVm> Of(IReadOnlyList<MonthSummaryLineVm> lines)
    {
        // The report writes every section, in this order.
        var starts = Enumerable.Range(0, lines.Count).Where(i => lines[i].IsHeader).Append(lines.Count).ToList();
        var box    = CorpReportTitles.SummarySections
            .Select((section, i) => (section.Key, Box: new MonthSummaryBoxVm(section.Title, [.. lines.Take(starts[i + 1]).Skip(starts[i] + 1)])))
            .ToDictionary(x => x.Key, x => x.Box);
        return
        [
            new(null, box["income"]), new(null, box["expenses"]), new(box["net"], box["mining"]),
            new(null, box["combat"]), new(box["projects"], box["members"]),
        ];
    }
}
