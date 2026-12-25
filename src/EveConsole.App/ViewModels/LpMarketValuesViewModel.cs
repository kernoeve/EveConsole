using System.Collections.ObjectModel;
using System.Reactive;
using Avalonia.Threading;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using SkiaSharp;
using Avalonia.Media;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>One corporation's current LP value, as shown on the Current Values tab.</summary>
public record LpCorpValueVm(
    int    CorporationId,
    string CorporationName,
    double IskPerLp,
    double MedianIskPerLp,
    int    ValuedOffers,
    int    TotalOffers,
    double BestIskPerLp,
    int    BestTypeId,
    string BestOfferName,
    int    LpHeld,
    DateTimeOffset ComputedAt)
{
    /// <summary>LP stores belong to NPC corporations, so the link goes to NPC Entities.</summary>
    public bool HasCorpLink => CorporationId > 0 && CorporationName.Length > 0;
    public void OpenCorporation()
        => EntityNavigator.Instance.Entity(EntityKind.NpcCorp, CorporationId);

    public string IskPerLpText => Format(IskPerLp);
    public string MedianText   => Format(MedianIskPerLp);
    public string BestText     => Format(BestIskPerLp);

    /// <summary>Highlighted when the median sits well below the mean. Both cover the same
    /// offers, so a wide gap is not a discrepancy — it says the store's average is being
    /// carried by a few unusually good offers rather than by the catalogue at large.</summary>
    public IBrush MedianColor =>
        Math.Abs(IskPerLp - MedianIskPerLp) > Math.Max(50, Math.Abs(MedianIskPerLp))
            ? Palette.Warn : Palette.TextMuted;

    /// <summary>Values span several orders of magnitude between corporations, so the
    /// precision follows the number rather than being fixed.</summary>
    private static string Format(double v) =>
        Math.Abs(v) >= 100 ? v.ToString("N0")
        : Math.Abs(v) >= 1 ? v.ToString("N2")
                           : v.ToString("N4");

    public string CoverageText => TotalOffers == 0
        ? "—"
        : $"{ValuedOffers:N0} / {TotalOffers:N0}";

    /// <summary>An average resting on a small slice of the catalogue is worth less trust,
    /// so the coverage is dimmed when most offers could not be priced.</summary>
    public IBrush CoverageColor =>
        TotalOffers > 0 && ValuedOffers * 2 < TotalOffers ? Palette.Warn : Palette.TextMuted;

    public string HeldText  => LpHeld > 0 ? $"{LpHeld:N0}" : "—";
    public IBrush HeldColor => LpHeld > 0 ? Palette.Good : Palette.TextFaint;

    /// <summary>What the balance is worth at the mean rate, matching the headline ISK / LP
    /// column so the two agree.</summary>
    public string HoldingValueText => LpHeld > 0 && IskPerLp > 0
        ? $"{LpHeld * IskPerLp:N0} ISK"
        : "—";

    /// <summary>
    /// The same figure as a number, for the column to sort on.
    ///
    /// <para>Sorting the formatted text put "9,000,000 ISK" above "10,000,000 ISK" and a bare
    /// dash somewhere in the middle — a digit-by-digit comparison of something meant to be read
    /// as a quantity. Rows with no balance sort to the bottom rather than as zero-worth holdings,
    /// since "none held" is not the same answer as "held, worth nothing".</para>
    /// </summary>
    public double HoldingValue => LpHeld > 0 && IskPerLp > 0 ? LpHeld * IskPerLp : -1;

    public string UpdatedText => ComputedAt == default
        ? "—"
        : ComputedAt.ToLocalTime().ToString(CommonText.DateDayTime);
}

public record LpHistoryPeriod(string Label, int Days);   // Days = -1 → all time

/// <summary>
/// LP Market Values. What a loyalty point is worth at each corporation now, and how that
/// has moved.
/// </summary>
public class LpMarketValuesViewModel : ReactiveObject
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly LpValueService?                 _valueService;

    public ObservableCollection<LpCorpValueVm> Corps { get; } = [];

    public static LpHistoryPeriod[] Periods { get; } =
    [
        new(MarketText.PeriodPast30Days,  30),
        new(MarketText.PeriodPast90Days,  90),
        new(MarketText.PeriodPast365Days, 365),
        new(MarketText.PeriodAllTime,     -1),
    ];

    public LpMarketValuesViewModel(IDbContextFactory<AppDbContext> dbFactory,
                                   LpValueService? valueService = null)
    {
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

        _dbFactory      = dbFactory;
        _valueService   = valueService;
        _selectedPeriod = Periods[2];        // Past 365 Days

        // Resolved when invoked, not when constructed — MainWindowViewModel assigns the
        // action after this view model exists.
        OpenInItemBrowserCommand = ReactiveCommand.Create<int>(id => NavigateToItemAction?.Invoke(id));

        _ = LoadAsync();
    }

    // ── Manual recalculation ──────────────────────────────────────────────────
    // Values otherwise only rebuild when market prices refresh, which can be hours away.
    // The work is a few seconds over the whole catalogue, so there is no reason to make
    // someone wait for the scheduled run just to see the effect of a price change.

    private bool _isRecalculating;
    public bool IsRecalculating
    {
        get => _isRecalculating;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isRecalculating, value);
            this.RaisePropertyChanged(nameof(CanRecalculate));
        }
    }

    public bool CanRecalculate => _valueService is not null && !IsRecalculating;

    public async Task RecalculateAsync()
    {
        if (_valueService is null || IsRecalculating) return;

        IsRecalculating = true;
        Status = MarketText.StatusRecalculatingLp;
        try
        {
            await _valueService.RecalculateAsync();
            await LoadAsync();
            // Whatever corporation is on the History tab needs its series rebuilt too, or
            // it keeps showing the figures from before the run.
            await LoadHistoryAsync();
        }
        catch (Exception ex) { Status = string.Format(MarketText.StatusRecalculationFailed, ex.Message); }
        finally { IsRecalculating = false; }
    }

    /// <summary>Set by MainWindowViewModel — opens the Item Browser on a type.</summary>
    public Action<int>? NavigateToItemAction { get; set; }

    public ReactiveCommand<int, Unit> OpenInItemBrowserCommand { get; }

    private int _selectedTabIndex;
    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => this.RaiseAndSetIfChanged(ref _selectedTabIndex, value);
    }

    private string _status = CommonText.Loading;
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    public bool HasCorps => Corps.Count > 0;

    // ── Current values ────────────────────────────────────────────────────────

    public async Task LoadAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            var values = await db.LpCorpValues.AsNoTracking().ToListAsync();
            if (values.Count == 0)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Corps.Clear();
                    this.RaisePropertyChanged(nameof(HasCorps));
                    Status = MarketText.StatusNoLpValues;
                });
                return;
            }

            var corpIds = values.Select(v => v.CorporationId).ToList();
            var names = await db.SdeNpcCorporations.AsNoTracking()
                .Where(c => corpIds.Contains(c.CorporationId))
                .ToDictionaryAsync(c => c.CorporationId, c => c.Name);

            // The rows carry the corporations' and items' names as shown (display only: they are
            // opened and matched by id), so they wait for the interface language's first.
            await SdeNames.EnsureLoadedAsync();

            var typeIds = values.Select(v => v.BestTypeId).Distinct().ToList();
            var typeNames = await db.SdeTypes.AsNoTracking()
                .Where(t => typeIds.Contains(t.TypeId))
                .ToDictionaryAsync(t => t.TypeId, t => t.Name);

            // Highest balance any one character holds — LP cannot be pooled to spend.
            var held = (await db.EsiLoyaltyPoints.AsNoTracking()
                    .Where(l => corpIds.Contains(l.CorporationId)).ToListAsync())
                .GroupBy(l => l.CorporationId)
                .ToDictionary(g => g.Key, g => g.Max(l => l.Points));

            var rows = values
                .Select(v => new LpCorpValueVm(
                    v.CorporationId,
                    SdeNames.NpcCorporation(v.CorporationId,
                        names.GetValueOrDefault(v.CorporationId, string.Format(MarketText.CorpNumbered, v.CorporationId))),
                    v.IskPerLp, v.MedianIskPerLp, v.ValuedOffers, v.TotalOffers, v.BestIskPerLp,
                    v.BestTypeId,
                    typeNames.TryGetValue(v.BestTypeId, out var best) ? SdeNames.Type(v.BestTypeId, best) : "",
                    held.GetValueOrDefault(v.CorporationId),
                    v.ComputedAt))
                // Corporations you hold LP with first — those are the rates that can be
                // acted on — then by value.
                .OrderByDescending(r => r.LpHeld > 0)
                .ThenByDescending(r => r.IskPerLp)
                .ToList();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Corps.Clear();
                foreach (var r in rows) Corps.Add(r);
                this.RaisePropertyChanged(nameof(HasCorps));

                HistoryCorps.Clear();
                foreach (var r in rows.OrderBy(r => r.CorporationName, StringComparer.CurrentCulture)) HistoryCorps.Add(r);
                SelectedHistoryCorp ??= HistoryCorps.FirstOrDefault();

                Status = string.Format(MarketText.StatusCorpsValued, rows.Count, rows.Max(r => r.ComputedAt).ToLocalTime());
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    // ── History ───────────────────────────────────────────────────────────────

    public ObservableCollection<LpCorpValueVm> HistoryCorps { get; } = [];

    private LpCorpValueVm? _selectedHistoryCorp;
    public LpCorpValueVm? SelectedHistoryCorp
    {
        get => _selectedHistoryCorp;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedHistoryCorp, value);
            _ = LoadHistoryAsync();
        }
    }

    private LpHistoryPeriod _selectedPeriod;
    public LpHistoryPeriod SelectedPeriod
    {
        get => _selectedPeriod;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedPeriod, value);
            _ = LoadHistoryAsync();
        }
    }

    private string _historyStatus = "";
    public string HistoryStatus { get => _historyStatus; private set => this.RaiseAndSetIfChanged(ref _historyStatus, value); }

    private ISeries[]? _series;
    private Axis[]?    _xAxes;
    private Axis[]?    _yAxes;
    public ISeries[] Series { get => _series ?? []; private set => this.RaiseAndSetIfChanged(ref _series, value); }
    public Axis[]    XAxes  { get => _xAxes  ?? []; private set => this.RaiseAndSetIfChanged(ref _xAxes,  value); }
    public Axis[]    YAxes  { get => _yAxes  ?? []; private set => this.RaiseAndSetIfChanged(ref _yAxes,  value); }

    /// <summary>Opens the History tab on a given corporation — used by the double-click on
    /// the Current Values grid.</summary>
    public void ShowHistoryFor(int corporationId)
    {
        var match = HistoryCorps.FirstOrDefault(c => c.CorporationId == corporationId);
        if (match is not null) SelectedHistoryCorp = match;
        SelectedTabIndex = 1;
    }

    public async Task LoadHistoryAsync()
    {
        var corp   = SelectedHistoryCorp;
        var period = SelectedPeriod;
        if (corp is null) { Series = []; XAxes = []; YAxes = []; return; }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            // Dates are stored as "yyyy-MM-dd" strings and compared as such — SQLite cannot
            // translate a DateTimeOffset comparison, and the ISO form sorts correctly anyway.
            var query = db.LpCorpValueSnapshots.AsNoTracking()
                .Where(s => s.CorporationId == corp.CorporationId);

            if (period.Days > 0)
            {
                var from = AppClock.UtcDateTime.AddDays(-period.Days).ToString("yyyy-MM-dd");
#pragma warning disable CA1309 // In the database: EF Core translates only the two-argument string.Compare.
                query = query.Where(s => string.Compare(s.Date, from) >= 0);
#pragma warning restore CA1309
            }

            var rows = await query.OrderBy(s => s.Date).ToListAsync();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (rows.Count == 0)
                {
                    Series = []; XAxes = []; YAxes = [];
                    HistoryStatus = string.Format(MarketText.HistoryNoneForCorp, corp.CorporationName);
                    return;
                }

                var points = rows
                    .Select(r => new DateTimePoint(
                        DateTime.TryParse(r.Date, out var d) ? d : DateTime.MinValue, r.IskPerLp))
                    .ToList();

                Series =
                [
                    new LineSeries<DateTimePoint>
                    {
                        Name           = MarketText.SeriesIskPerLp,
                        Values         = points,
                        Stroke         = new SolidColorPaint(SKColors.Gold, 2),
                        Fill           = null,
                        GeometryFill   = null,
                        GeometryStroke = null,
                        YToolTipLabelFormatter = p => $"{p.Coordinate.PrimaryValue:N2} ISK/LP",
                    },
                ];

                XAxes =
                [
                    new DateTimeAxis(TimeSpan.FromDays(1), d => d.ToString(CommonText.DateMonthDay))
                    {
                        LabelsPaint     = ChartPaint.Labels,
                        SeparatorsPaint = ChartPaint.Separators,
                    },
                ];

                YAxes =
                [
                    new Axis
                    {
                        Name            = MarketText.SeriesIskPerLp,
                        LabelsPaint     = ChartPaint.AccentLabels,
                        SeparatorsPaint = ChartPaint.Separators,
                        Labeler         = v => Math.Abs(v) >= 100 ? v.ToString("N0") : v.ToString("N2"),
                    },
                ];

                HistoryStatus = string.Format(MarketText.HistoryRange, rows.Count, rows.Min(r => r.IskPerLp), rows.Max(r => r.IskPerLp));
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => HistoryStatus = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }
}
