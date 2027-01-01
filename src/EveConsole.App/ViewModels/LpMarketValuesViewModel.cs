using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Models;
using EveConsole.Services;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI.Reactive;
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

    public string Logo => $"corporations/{CorporationId}/logo?size=64";

    public string IskPerLpText => LpValueService.Shown(IskPerLp);
    public string MedianText   => LpValueService.Shown(MedianIskPerLp);
    public string BestText     => LpValueService.Shown(BestIskPerLp);

    /// <summary>Highlighted when the median sits well below the mean. Both cover the same
    /// offers, so a wide gap is not a discrepancy — it says the store's average is being
    /// carried by a few unusually good offers rather than by the catalogue at large.</summary>
    public IBrush MedianColor =>
        MedianIsFar ? Palette.Warn : Palette.TextMuted;
    public bool MedianIsFar => Math.Abs(IskPerLp - MedianIskPerLp) > Math.Max(50, Math.Abs(MedianIskPerLp));

    public string CoverageText => TotalOffers == 0
        ? "—"
        : $"{ValuedOffers:N0} / {TotalOffers:N0}";

    /// <summary>An average resting on a small slice of the catalogue is worth less trust,
    /// so the coverage is dimmed when most offers could not be priced.</summary>
    public IBrush CoverageColor =>
        CoverageIsThin ? Palette.Warn : Palette.TextMuted;
    public bool CoverageIsThin => TotalOffers > 0 && ValuedOffers * 2 < TotalOffers;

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
    private readonly LpValueService _valueService;

    public ObservableCollection<LpCorpValueVm> Corps { get; } = [];

    public static LpHistoryPeriod[] Periods { get; } =
    [
        new(MarketText.PeriodPast30Days,  30),
        new(MarketText.PeriodPast90Days,  90),
        new(MarketText.PeriodPast365Days, 365),
        new(MarketText.PeriodAllTime,     -1),
    ];

    public LpMarketValuesViewModel(LpValueService valueService)
    {
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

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

    public bool CanRecalculate => !IsRecalculating;

    public async Task RecalculateAsync()
    {
        if (IsRecalculating) return;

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

    private LpCorpValueVm? _selectedCorp;
    public LpCorpValueVm? SelectedCorp
    {
        get => _selectedCorp;
        // The grid lets go of its row while the list is filled again.
        set { if (_filling) return; this.RaiseAndSetIfChanged(ref _selectedCorp, value); ShowPicked(); }
    }
    private bool _filling;

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the corporation picked, beside the list; null with none picked.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }

    private void ShowPicked() => Details = _selectedCorp is not { } c ? null : new(0, c.CorporationName, () => SelectedCorp = null)
    {
        Portrait = c.Logo, Under = string.Format(MarketText.LpDetailUpdated, c.UpdatedText), Groups = DetailsOf(c),
        OpenText = MarketText.LpDetailHistory, OpenOwn = () => ShowHistoryFor(c.CorporationId),
    };

    private static List<RowDetailGroup> DetailsOf(LpCorpValueVm c)
    {
        List<RowDetailLine> rates =
        [
            new(MarketText.LpDetailMean, c.IskPerLpText),
            new(MarketText.ColMedian,    c.MedianText, c.MedianIsFar ? FigureTone.Warn : FigureTone.Plain),
            new(MarketText.ColBestOffer, c.BestText, FigureTone.Good),
        ];
        if (c.BestTypeId > 0 && c.BestOfferName.Length > 0)
            rates.Add(new(MarketText.ColBestItem, c.BestOfferName) { Open = () => EntityNavigator.Instance.Item(c.BestTypeId) });
        rates.Add(new(MarketText.ColCounted, c.CoverageText, c.CoverageIsThin ? FigureTone.Warn : FigureTone.Plain));
        List<RowDetailGroup> groups = [new(MarketText.LpDetailRates, rates)];
        if (c.LpHeld > 0) groups.Add(new(MarketText.LpDetailHolding, [new(MarketText.ColYourLp, c.HeldText), new(MarketText.ColHoldingWorth, c.HoldingValueText, FigureTone.Good)]));
        return groups;
    }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What the stores pay, and what the LP held is worth.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(List<LpCorpValueVm> rows)
    {
        if (rows.Count == 0) return [];
        List<HeadlineFigure> figures = [new(MarketText.LpHeadCorps, $"{rows.Count:N0}")];
        if (rows.MaxBy(r => r.IskPerLp) is { IskPerLp: > 0 } top) figures.Add(new(MarketText.LpHeadBestRate, top.IskPerLpText) { Detail = top.CorporationName });
        var held = rows.Where(r => r.LpHeld > 0).ToList();
        if (held.Count == 0) return figures;
        figures.Add(new(MarketText.ColYourLp, IskText.Short((double)held.Sum(r => (long)r.LpHeld))));
        figures.Add(new(MarketText.ColHoldingWorth, IskText.Short(held.Where(r => r.HoldingValue > 0).Sum(r => r.HoldingValue)), FigureTone.Good));
        if (held.MaxBy(r => r.BestIskPerLp) is { BestIskPerLp: > 0, BestTypeId: > 0 } best)
            figures.Add(new(MarketText.LpHeadBestUse, best.BestOfferName) { TypeId = best.BestTypeId, Gain = $"{best.BestText} {MarketText.ColIskLp}", Tip = best.CorporationName });
        return figures;
    }

    // ── Current values ────────────────────────────────────────────────────────

    public async Task LoadAsync()
    {
        try
        {
            var (values, names, typeNames, held) = await _valueService.CurrentAsync();
            if (values.Count == 0)
            {
                await OnUi.InvokeAsync(() =>
                {
                    Corps.Clear();
                    Headline = [];
                    this.RaisePropertyChanged(nameof(HasCorps));
                    Status = MarketText.StatusNoLpValues;
                });
                return;
            }

            // The rows carry the corporations' and items' names as shown (display only: they are
            // opened and matched by id), so they wait for the interface language's first.
            await SdeNames.EnsureLoadedAsync();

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

            await OnUi.InvokeAsync(() =>
            {
                int? picked = _selectedCorp?.CorporationId, shown = _selectedHistoryCorp?.CorporationId;
                _filling = true;
                Corps.Clear();
                foreach (var r in rows) Corps.Add(r);
                _filling = false;
                this.RaisePropertyChanged(nameof(HasCorps));
                Headline     = HeadlineOf(rows);
                SelectedCorp = rows.FirstOrDefault(r => r.CorporationId == picked);

                // The History tab stays on its corporation: the box lets go of it as its list empties.
                HistoryCorps.Clear();
                foreach (var r in rows.OrderBy(r => r.CorporationName, StringComparer.CurrentCulture)) HistoryCorps.Add(r);
                SelectedHistoryCorp = HistoryCorps.FirstOrDefault(r => r.CorporationId == shown) ?? HistoryCorps.FirstOrDefault();

                Status = string.Format(MarketText.StatusCorpsValued, rows.Count, rows.Max(r => r.ComputedAt).ToLocalTime());
            });
        }
        catch (Exception ex)
        {
            await OnUi.InvokeAsync(() => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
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
            var rows = await _valueService.HistoryAsync(corp.CorporationId, period.Days > 0 ? AppClock.UtcDateTime.AddDays(-period.Days) : null);

            await OnUi.InvokeAsync(() =>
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
            await OnUi.InvokeAsync(() => HistoryStatus = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }
}
