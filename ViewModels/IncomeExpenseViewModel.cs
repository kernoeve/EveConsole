using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using EveConsole.Data;
using EveConsole.Services;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using SkiaSharp;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

public class IncomeExpenseRowVm
{
    public string Name   { get; }
    public string Amount { get; }
    public IncomeExpenseRowVm(WalletCategory c) { Name = c.Name; Amount = MarketFmt.Isk((double)c.Amount); }
}

// Income & Expense — income category totals on the left, expense on the right, plus a daily
// line chart of total income, total expense, and running cashflow (net). Scoped to authenticated
// characters and personal corporations, over the selected period. Two of these exist: the
// Overview's section, which follows its period selector, and the Summary tab of the Income &
// Expense tool, scoped by that tool's owner and dates (see SetScope).
public class IncomeExpenseViewModel : ReactiveObject, IDisposable
{
    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AppErrorLogger _errorLogger;

    public ObservableCollection<IncomeExpenseRowVm> IncomeRows  { get; } = new();
    public ObservableCollection<IncomeExpenseRowVm> ExpenseRows { get; } = new();

    private string _incomeTotal = "—";  public string IncomeTotal  { get => _incomeTotal;  private set => this.RaiseAndSetIfChanged(ref _incomeTotal, value); }
    private string _expenseTotal = "—"; public string ExpenseTotal { get => _expenseTotal; private set => this.RaiseAndSetIfChanged(ref _expenseTotal, value); }
    private string _netTotal = "—";     public string NetTotal     { get => _netTotal;     private set => this.RaiseAndSetIfChanged(ref _netTotal, value); }

    // Days of history to show — driven by the Overview period dropdown, for the Overview's own
    // section. The tool's Summary is scoped by SetScope instead.
    private int _days = 90;
    public void SetPeriodDays(int days) { _days = Math.Max(1, days); _ = LoadAsync(); }

    // The tool's scope: one wallet or all of them, from one date up to (not including) another.
    private readonly bool _scoped;
    private (string OwnerType, long OwnerId)? _owner;
    private DateTimeOffset? _from;
    private DateTimeOffset? _until;

    /// <summary>The section's own title bar: the Overview shows it, the tool's Summary tab does not,
    /// since the tool above it already says what it is and over what.</summary>
    public bool ShowHeader => !_scoped;

    /// <summary>One wallet (or every one, given null), between two moments: <paramref name="from"/>
    /// inclusive, <paramref name="until"/> exclusive — either open when null.</summary>
    public void SetScope((string OwnerType, long OwnerId)? owner, DateTimeOffset? from, DateTimeOffset? until)
    {
        _owner = owner; _from = from; _until = until;
        _ = LoadAsync();
    }

    // Full category lists (largest first) and how many rows the view has room to show. Extra
    // categories beyond the limit are rolled into a single "Other" line. The view drives the
    // limit from the height of the list area (see IncomeExpenseView code-behind).
    private List<WalletCategory> _incFull = new();
    private List<WalletCategory> _expFull = new();
    private int _maxRows = 6;

    public void SetMaxRows(int max)
    {
        max = Math.Max(1, max);
        if (max == _maxRows) return;
        _maxRows = max;
        ApplyMaxRows();
    }

    private void ApplyMaxRows()
    {
        Fill(IncomeRows,  _incFull, isIncome: true);
        Fill(ExpenseRows, _expFull, isIncome: false);
    }

    private void Fill(ObservableCollection<IncomeExpenseRowVm> target, List<WalletCategory> full, bool isIncome)
    {
        target.Clear();
        if (full.Count <= _maxRows)
        {
            foreach (var c in full) target.Add(new IncomeExpenseRowVm(c));
            return;
        }
        int show = Math.Max(1, _maxRows - 1);   // leave a slot for the rolled-up "Other"
        for (int i = 0; i < show; i++) target.Add(new IncomeExpenseRowVm(full[i]));
        var otherSum = full.Skip(show).Sum(c => c.Amount);
        target.Add(new IncomeExpenseRowVm(new WalletCategory(FinanceText.CategoryOther, otherSum, isIncome, new SKColor(120, 120, 130))));
    }

    private ISeries[] _series = [];
    public ISeries[] Series { get => _series; private set => this.RaiseAndSetIfChanged(ref _series, value); }

    public Axis[] XAxes { get; } =
    [
        new Axis
        {
            Labeler    = v => { var t = (long)v; return t < DateTime.MinValue.Ticks || t > DateTime.MaxValue.Ticks ? "" : new DateTime(t).ToString(CommonText.DateMonthDay); },
            UnitWidth  = TimeSpan.FromDays(1).Ticks,
            MinStep    = TimeSpan.FromDays(1).Ticks,
            TextSize   = 11,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];
    public Axis[] YAxes { get; } =
    [
        new Axis
        {
            Labeler         = FormatIskAxis,
            TextSize        = 11,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }
    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    /// <param name="scoped">The tool's Summary: nothing loads until <see cref="SetScope"/> says what to.</param>
    public IncomeExpenseViewModel(IDbContextFactory<AppDbContext> dbFactory, AppErrorLogger errorLogger, bool scoped = false)
    {
        _scoped = scoped;
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

        _dbFactory      = dbFactory;
        _errorLogger    = errorLogger;

        _life.Keep(Observable.Interval(TimeSpan.FromMinutes(5))
            .ObserveOnUi("IncomeExpense.AutoRefresh")
            .Subscribe(tick => { if (!_scoped || _from is not null || _until is not null || _owner is not null) _ = LoadAsync(); }));

        if (!scoped) _ = LoadAsync();
    }

    // ⚠️ A load asked for while one runs is run after it, not dropped: the tool changes its scope
    // while the previous one is still loading, and dropping that would leave the old figures up.
    private bool _reloadPending;

    private async Task LoadAsync()
    {
        if (IsLoading) { _reloadPending = true; return; }
        IsLoading = true;
        StatusText = CommonText.Loading;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            var owners = _owner is { } one ? [one] : await AllOwnersAsync(db);

            var days   = _days;
            var until  = _until;
            var cutoff = _scoped ? _from ?? OpenStart : DateTimeOffset.UtcNow.AddDays(-days);

            // Both leave out ISK moved between the player's own wallets — see WalletJournalTotals
            // for what that is and what it was doing to these figures.
            var refTotals = await WalletJournalTotals.ByRefTypeAsync(db, owners, cutoff, until: until);
            var dailyMap  = await WalletJournalTotals.ByDayAsync(db, owners, cutoff, until: until);

            var cats = WalletCategorizer.CategorizeDetailed(refTotals);
            _incFull = cats.Where(c => c.IsIncome).OrderByDescending(c => c.Amount).ToList();
            _expFull = cats.Where(c => !c.IsIncome).OrderByDescending(c => c.Amount).ToList();
            ApplyMaxRows();

            var incomeTotal  = _incFull.Sum(c => c.Amount);
            var expenseTotal = _expFull.Sum(c => c.Amount);
            IncomeTotal  = MarketFmt.Isk((double)incomeTotal);
            ExpenseTotal = MarketFmt.Isk((double)expenseTotal);
            NetTotal     = MarketFmt.Isk((double)(incomeTotal - expenseTotal));

            // The chart runs over the range asked for; an open start begins at the first day with
            // anything on it, rather than in the year one.
            var start = cutoff == OpenStart
                ? (dailyMap.Count == 0 ? DateTime.UtcNow.Date : DateTime.Parse(dailyMap.Keys.Min()!, System.Globalization.CultureInfo.InvariantCulture))
                : cutoff.UtcDateTime.Date;
            var end = until is { } u ? u.UtcDateTime.Date.AddDays(-1) : DateTime.UtcNow.Date;
            BuildChart(dailyMap, start, end);
            StatusText = owners.Count == 0 ? FinanceText.NoCharacters
                       : _scoped ? ""
                       : Plurals.Format(FinanceText.ResourceManager, nameof(FinanceText.LastDaysNoteOther), days);
        }
        catch (Exception ex)
        {
            _errorLogger.Log("IncomeExpenseViewModel", "Load", ex);
            StatusText = AppErrorLogger.Line("Error loading data", ex);
        }
        finally { IsLoading = false; }

        if (_reloadPending) { _reloadPending = false; _ = LoadAsync(); }
    }

    /// <summary>A range with no start begins here: before any wallet journal there could be. Not
    /// DateTimeOffset.MinValue, which PostgreSQL's timestamp cannot hold.</summary>
    public static readonly DateTimeOffset OpenStart = new(2003, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Every wallet the player has: authenticated characters and personal corporations.
    /// The Income &amp; Expense tool lists the same ones in its owner picker.</summary>
    public static async Task<List<(string OwnerType, long OwnerId)>> AllOwnersAsync(AppDbContext db)
    {
        var charIds = await db.Characters.AsNoTracking().Where(c => c.RefreshToken != "").Select(c => c.Id).ToListAsync();
        var corpIds = await db.Corporations.AsNoTracking().Where(c => c.IsPersonal).Select(c => c.Id).ToListAsync();
        return [.. charIds.Select(id => ("character", (long)id)).Concat(corpIds.Select(id => ("corporation", (long)id)))];
    }

    private void BuildChart(Dictionary<string, (decimal Income, decimal Expense)> dailyMap, DateTime start, DateTime end)
    {
        var incPts  = new List<DateTimePoint>();
        var expPts  = new List<DateTimePoint>();
        var cashPts = new List<DateTimePoint>();

        decimal cash = 0m;
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            var (inc, exp) = dailyMap.GetValueOrDefault(d.ToString("yyyy-MM-dd"));
            cash += inc - exp;
            incPts.Add(new DateTimePoint(d, (double)inc));
            expPts.Add(new DateTimePoint(d, (double)exp));
            cashPts.Add(new DateTimePoint(d, (double)cash));
        }

        Series =
        [
            Line(FinanceText.SeriesIncome,   incPts,  new SKColor(0x70, 0xad, 0x47)),
            Line(FinanceText.SeriesExpense,  expPts,  new SKColor(0xe0, 0x52, 0x52)),
            Line(FinanceText.SeriesCashflow, cashPts, new SKColor(0xc8, 0xa8, 0x4b), thickness: 3),
        ];
    }

    private static LineSeries<DateTimePoint> Line(string name, List<DateTimePoint> pts, SKColor color, float thickness = 1.5f) =>
        new()
        {
            Name           = name,
            Values         = pts,
            Stroke         = new SolidColorPaint(color) { StrokeThickness = thickness },
            Fill           = null,
            GeometryFill   = null,
            GeometryStroke = null,
            GeometrySize   = 0,
            LineSmoothness = 0.2,
            YToolTipLabelFormatter = p => $"{name}: {p.Coordinate.PrimaryValue:N0} ISK",
        };

    private static string FormatIskAxis(double v)
    {
        var a = Math.Abs(v);
        return a switch
        {
            >= 1_000_000_000_000 => $"{v / 1_000_000_000_000:F1}T",
            >= 1_000_000_000     => $"{v / 1_000_000_000:F1}B",
            >= 1_000_000         => $"{v / 1_000_000:F1}M",
            >= 1_000             => $"{v / 1_000:F1}K",
            _                    => $"{v:F0}",
        };
    }
}
