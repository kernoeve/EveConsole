using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;
using EveConsole.Themes;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;

namespace EveConsole.ViewModels;

/// <summary>
/// How full a colony's storage gets from now on: a line for each store against the capacity they
/// share, 100 %, with when the first one fills and what is lost from then on. All estimated.
/// </summary>
public sealed class PiStorageAheadVm
{
    private static readonly string[] s_colors = ["Accent", "Warn", "Good", "TextFaint"];

    public ISeries[] Series { get; } = [];
    public Axis[]    XAxes  { get; } = [];
    public Axis[]    YAxes  { get; } = [];
    public RectangularSection[] Sections { get; } = [];
    public bool HasChart  { get; }
    public bool HasLegend => Series.Length > 1;
    public LiveChartsCore.Measure.LegendPosition Legend =>
        HasLegend ? LiveChartsCore.Measure.LegendPosition.Bottom : LiveChartsCore.Measure.LegendPosition.Hidden;

    /// <summary>When a store fills, then what is lost.</summary>
    public string Text    { get; }
    public bool   IsFull  { get; }

    public PiStorageAheadVm(PiColonyStatus c, DateTimeOffset now, Func<int, string> name)
    {
        var f      = c.Forecast;
        var stores = f.Storage.Where(s => s.Capacity > 0 && s.Ahead.Any(p => p.Used > 0)).ToList();

        var first = stores.Where(s => s.FullAt is not null).MinBy(s => s.FullAt);
        if (first?.FullAt is { } full)
        {
            IsFull = full <= now;
            Text   = IsFull ? string.Format(PiText.StorageFullSince, name(first.TypeId), PiFormat.When(full))
                            : string.Format(PiText.StorageFillsAt, name(first.TypeId), PiFormat.Relative(full, now), PiFormat.When(full));
            if (c.Period is { } period && period.DestroyedValue + period.RawOverflowValue is > 0 and var lost)
                Text += " " + string.Format(PiText.StorageLostUntil, PiFormat.When(period.Period.To), IskText.Short(lost));
        }
        else Text = PiText.StorageNeverFills;

        // To a day past the last change: a flat line for the rest of the month says nothing.
        var last = stores.SelectMany(s => s.Ahead.Zip(s.Ahead.Skip(1)).Where(p => Math.Abs(p.First.Used - p.Second.Used) > 0.01).Select(p => p.Second.At))
            .DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        HasChart = last > DateTimeOffset.MinValue;
        if (!HasChart) return;
        var until = last + TimeSpan.FromDays(1);

        static DateTime Local(DateTimeOffset at) => at.ToLocalTime().DateTime;
        Series = stores.Select((s, i) => (ISeries)new LineSeries<DateTimePoint>
        {
            Name           = stores.Count(o => o.TypeId == s.TypeId) > 1
                                 ? $"{name(s.TypeId)} {stores.Take(i + 1).Count(o => o.TypeId == s.TypeId)}" : name(s.TypeId),
            Values         = s.Ahead.Where(p => p.At <= until).Select(p => new DateTimePoint(Local(p.At), p.Used / s.Capacity * 100)).ToList(),
            Stroke         = new SolidColorPaint(Palette.Sk(s_colors[i % s_colors.Length])) { StrokeThickness = 2 },
            Fill           = null,
            GeometrySize   = 0,
            LineSmoothness = 0,
            XToolTipLabelFormatter = p => p.Model is { } m ? m.DateTime.ToString(CommonText.DateMonthDayTime) : "",
            YToolTipLabelFormatter = p => string.Format(PiText.Percent, p.Coordinate.PrimaryValue.ToString("0")),
        }).ToArray();

        var span = until - now;
        var step = span >= TimeSpan.FromDays(10) ? TimeSpan.FromDays(3) : span >= TimeSpan.FromDays(3) ? TimeSpan.FromDays(1) : TimeSpan.FromHours(6);
        XAxes =
        [
            new DateTimeAxis(PiEngine.SampleEvery, d => d.ToString(step >= TimeSpan.FromDays(1) ? CommonText.DateMonthDay : CommonText.DateMonthDayTime,
                                                                   System.Globalization.CultureInfo.CurrentCulture))
            {
                LabelsPaint = ChartPaint.Labels, SeparatorsPaint = ChartPaint.Separators, TextSize = FontSizes.Small, MinStep = step.Ticks,
            },
        ];
        YAxes =
        [
            new Axis
            {
                LabelsPaint = ChartPaint.Labels, SeparatorsPaint = ChartPaint.Separators, TextSize = FontSizes.Small,
                Labeler = v => string.Format(PiText.Percent, v.ToString("0")), MinLimit = 0, MaxLimit = 110, MinStep = 25,
            },
        ];
        Sections =
        [
            new RectangularSection
            {
                Yi = 100, Yj = 100,
                Stroke = new SolidColorPaint(Palette.Sk("Bad")) { StrokeThickness = 1.5f, PathEffect = new DashEffect([6, 4]) },
            },
        ];
        ChartPaint.TrackAxesOf(this);
    }
}
