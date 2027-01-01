using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Themes;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI.Reactive;
using SkiaSharp;

namespace EveConsole.ViewModels;

/// <summary>A line of what is known about a row.</summary>
public sealed record RowDetailLine(string Label, string Value, FigureTone Tone = FigureTone.Plain)
{
    /// <summary>Where a click on the value goes; null for one that names nothing to open.</summary>
    public Action? Open { get; init; }
    public bool IsLink => Open is not null;

    public bool IsGood => Tone == FigureTone.Good;
    public bool IsWarn => Tone == FigureTone.Warn;
    public bool IsBad  => Tone == FigureTone.Bad;
}

/// <summary>Lines that belong together, under a heading.</summary>
public sealed record RowDetailGroup(string Title, IReadOnlyList<RowDetailLine> Lines);

/// <summary>
/// What is known about the row picked in a table, beside it (<c>Views/RowDetails</c>), the same in every tool: the item, why
/// to look twice, groups of figures, and what it traded at lately. What the row itself holds is there at once; what has
/// to be read is added when it comes.
/// </summary>
public sealed class RowDetailsViewModel(int typeId, string name, Action close) : ReactiveObject
{
    public int    TypeId { get; } = typeId;
    public string Name   { get; } = name;

    /// <summary>Under the name: which row of the item it is, where there can be several.</summary>
    public string Under    { get; init; } = "";
    public bool   HasUnder => Under.Length > 0;

    /// <summary>What the row says in words, where that is a sentence of its own.</summary>
    public string Text    { get; init; } = "";
    public bool   HasText => Text.Length > 0;

    /// <summary>Why its figures should be looked at before they are relied on.</summary>
    public string Notes    { get; init; } = "";
    public bool   HasNotes => Notes.Length > 0;

    private IReadOnlyList<RowDetailGroup> _groups = [];
    public IReadOnlyList<RowDetailGroup> Groups { get => _groups; set => this.RaiseAndSetIfChanged(ref _groups, value); }

    public void Close()    => close();

    /// <summary>The button at the end: the item in the Item Browser, unless the tool has somewhere of its own to go.</summary>
    public string  OpenText { get; init; } = MarketText.MenuOpenInItemBrowser;
    public Action? OpenOwn  { get; init; }
    public bool    CanOpen  => OpenOwn is not null || TypeId > 0;
    public void Open()
    {
        if (OpenOwn is not null) OpenOwn();
        else EntityNavigator.Instance.Item(TypeId);
    }

    /// <summary>A row that is about no item has no picture.</summary>
    public bool HasPicture => TypeId > 0;

    /// <summary>For a row about somebody: a portrait's or a logo's path on EVE's image server (<c>WebImage</c>).</summary>
    public string? Portrait    { get; init; }
    public bool    HasPortrait => Portrait is not null;

    // ── What it traded at ─────────────────────────────────────────────────────

    /// <summary>As far back as the chart goes, in days.</summary>
    public const int ChartDays = 90;

    private string _chartTitle = "";
    public string ChartTitle { get => _chartTitle; private set => this.RaiseAndSetIfChanged(ref _chartTitle, value); }
    private bool _hasChart;
    public bool HasChart { get => _hasChart; private set => this.RaiseAndSetIfChanged(ref _hasChart, value); }
    private bool _hasNoHistory;
    public bool HasNoHistory { get => _hasNoHistory; private set => this.RaiseAndSetIfChanged(ref _hasNoHistory, value); }

    public ISeries[] Series { get; private set; } = [];
    public Axis[]    XAxes  { get; private set; } = [];
    public Axis[]    YAxes  { get; private set; } = [];

    /// <summary>An amount for each month as columns, for a row about somebody rather than an item.</summary>
    public void ShowMonths(string title, IReadOnlyList<(string Month, decimal Amount)> months)
    {
        ChartTitle = title;
        Series =
        [
            new ColumnSeries<double>
            {
                Values = [.. months.Select(m => (double)m.Amount)], Fill = new SolidColorPaint(Palette.Sk("Accent")), Stroke = null, MaxBarWidth = 18,
                YToolTipLabelFormatter = p => IskText.Short(p.Coordinate.PrimaryValue),
            },
        ];
        XAxes = [new Axis { Labels = [.. months.Select(m => m.Month)], LabelsRotation = -45, LabelsPaint = ChartPaint.Labels, SeparatorsPaint = null, MinStep = 1, TextSize = FontSizes.Small }];
        YAxes = [new Axis { MinLimit = 0, LabelsPaint = ChartPaint.Labels, SeparatorsPaint = ChartPaint.Separators, Labeler = v => IskText.Axis(v), TextSize = FontSizes.Small }];
        ChartPaint.TrackAxesOf(this);
        this.RaisePropertyChanged(nameof(Series));
        this.RaisePropertyChanged(nameof(XAxes));
        this.RaisePropertyChanged(nameof(YAxes));
        HasChart = true;
    }

    /// <summary>The average price each day as a line, and the units sold as columns behind it.</summary>
    public void ShowPrices(string region, IReadOnlyList<MarketTypeHistory> days)
    {
        ChartTitle = string.Format(MarketText.DetailPriceIn, region, ChartDays);
        List<(DateTime Day, MarketTypeHistory Of)> dated = [];
        foreach (var d in days)
            if (DateTime.TryParseExact(d.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
                dated.Add((day, d));
        HasNoHistory = dated.Count == 0;
        if (dated.Count == 0) return;
        dated.Sort((a, b) => a.Day.CompareTo(b.Day));

        Series =
        [
            new ColumnSeries<DateTimePoint>
            {
                Name = AssetsText.SeriesVolume, Values = [.. dated.Select(d => new DateTimePoint(d.Day, d.Of.Volume))],
                Fill = new SolidColorPaint(new SKColor(91, 155, 213, 90)), Stroke = null, ScalesYAt = 1,
                YToolTipLabelFormatter = p => string.Format(AssetsText.TipChartVolume, p.Coordinate.PrimaryValue),
            },
            new LineSeries<DateTimePoint>
            {
                Name = AssetsText.SeriesAvg, Values = [.. dated.Select(d => new DateTimePoint(d.Day, d.Of.Average))],
                Stroke = new SolidColorPaint(Palette.Sk("Accent"), 2), Fill = null, GeometryFill = null, GeometryStroke = null, LineSmoothness = 0,
                YToolTipLabelFormatter = p => string.Format(AssetsText.TipChartAvg, p.Coordinate.PrimaryValue),
            },
        ];
        XAxes = [new DateTimeAxis(TimeSpan.FromDays(1), d => d.ToString(CommonText.DateMonthDay)) { LabelsPaint = ChartPaint.Labels, SeparatorsPaint = null, MinStep = TimeSpan.FromDays(28).Ticks, TextSize = FontSizes.Small }];
        YAxes =
        [
            new Axis { LabelsPaint = ChartPaint.Labels, SeparatorsPaint = ChartPaint.Separators, Labeler = v => IskText.Short(v), TextSize = FontSizes.Small },
            new Axis { IsVisible = false, MinLimit = 0, MaxLimit = Math.Max(1, dated.Max(d => d.Of.Volume)) * 3, ShowSeparatorLines = false },   // the columns keep to the lowest third, under the line
        ];
        ChartPaint.TrackAxesOf(this);
        this.RaisePropertyChanged(nameof(Series));
        this.RaisePropertyChanged(nameof(XAxes));
        this.RaisePropertyChanged(nameof(YAxes));
        HasChart = true;
    }
}
