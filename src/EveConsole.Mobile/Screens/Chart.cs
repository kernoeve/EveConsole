using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using EveConsole.Companion;
using EveConsole.Services;

namespace EveConsole.Mobile;

/// <summary>One line of a chart by name, with what it stood at on the day pointed at.</summary>
public sealed class ChartLineVm(string name, int number) : Observable
{
    public string Name   => name;
    /// <summary>It has the second of the two colours.</summary>
    public bool   IsSecond => number % 2 == 1;
    private string _value = "";
    public string Value { get => _value; set => Set(ref _value, value); }
}

/// <summary>Lines over time: the last day's figures until another is touched.</summary>
public sealed class ChartVm : Observable, IItem
{
    public ChartVm(string signature, ScreenChart chart)
    {
        (Signature, Chart) = (signature, chart);
        Lines = [.. chart.Lines.Select((l, i) => new ChartLineVm(l.Name, i))];
        Point(chart.Times.Count - 1);
    }

    public string Signature { get; }
    public ScreenChart Chart { get; }
    public IReadOnlyList<ChartLineVm> Lines { get; }

    private int _at = -1;
    /// <summary>Which of the times is pointed at.</summary>
    public int At { get => _at; private set => Set(ref _at, value); }
    private string _day = "";
    public string Day { get => _day; private set => Set(ref _day, value); }

    public void Point(int at)
    {
        if (at == _at || at < 0 || at >= Chart.Times.Count) return;
        At  = at;
        Day = Written(at);
        for (var i = 0; i < Lines.Count; i++) Lines[i].Value = Of(i, at) is { } v ? Figure(v) : "—";
    }

    /// <summary>Short, but not so short that a few percent all read the same.</summary>
    private static string Figure(double v) => Math.Abs(v) < 10 ? v.ToString("0.##", CultureInfo.CurrentCulture) : IskText.Short(v);

    public double? Of(int line, int at) => Chart.Lines[line].Values is { } all && at < all.Count ? all[at] : null;

    /// <summary>A day, or a month where that is what each stands for, in the phone's own way of writing it.</summary>
    public string Written(int at)
    {
        var how = CultureInfo.CurrentCulture.DateTimeFormat;
        return Chart.Times[at].ToString((Chart.Look == "months" ? how.YearMonthPattern : how.MonthDayPattern).Replace("MMMM", "MMM", StringComparison.Ordinal), CultureInfo.CurrentCulture);
    }
}

/// <summary>The lines themselves. The names, the figures and the colours' meaning are beside it, not in it.</summary>
public sealed class ChartPlot : Control
{
    public static readonly StyledProperty<ChartVm?> PlotProperty = AvaloniaProperty.Register<ChartPlot, ChartVm?>(nameof(Plot));
    public ChartVm? Plot { get => GetValue(PlotProperty); set => SetValue(PlotProperty, value); }

    static ChartPlot() => AffectsRender<ChartPlot>(PlotProperty);

    public ChartPlot() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    private const double Under = 20, Letters = 11, Room = 4;
    private double _left;

    private IBrush Brush(string name) => this.TryFindResource(name, ActualThemeVariant, out var found) && found is IBrush brush ? brush : Brushes.Gray;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Point(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) Point(e);
    }

    private void Point(PointerEventArgs e)
    {
        if (Plot is not { Chart.Times.Count: > 1 } plot) return;
        var share = (e.GetPosition(this).X - _left) / Math.Max(1, Bounds.Width - _left - Room);
        plot.Point((int)Math.Round(Math.Clamp(share, 0, 1) * (plot.Chart.Times.Count - 1)));
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // ⚠️ All of it, or a finger between the lines touches nothing.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Plot is not { Chart.Times.Count: > 1 } plot) return;
        var values = plot.Chart.Lines.SelectMany(l => l.Values).OfType<double>().Where(double.IsFinite).ToList();
        if (values.Count == 0) return;

        var (low, high) = (values.Min(), values.Max());
        // From nothing, unless all of it is far from there: then what changes would be a flat line.
        if (low > 0 && low < high * 0.6) low = 0;
        if (high < 0) high = 0;
        if (high - low < 1) high = low + 1;
        var step = Step((high - low) / 3);
        (low, high) = (Math.Floor(low / step) * step, Math.Ceiling(high / step) * step);

        var ink    = Brush("TextMutedBrush");
        var grid   = new Pen(Brush("BorderSubtleBrush"));
        var scale  = Enumerable.Range(0, (int)Math.Round((high - low) / step) + 1).Select(i => low + step * i).ToList();
        var labels = scale.Select(v => Text(IskText.Axis(v), ink)).ToList();
        _left = labels.Max(l => l.Width) + 8;
        var (width, height) = (Bounds.Width - _left - Room, Bounds.Height - Under - Room);
        if (width <= 0 || height <= 0) return;
        double X(int i)    => _left + width * i / (plot.Chart.Times.Count - 1);
        double Y(double v) => Room + height * (1 - (v - low) / (high - low));

        for (var i = 0; i < scale.Count; i++)
        {
            var y = Y(scale[i]);
            context.DrawLine(grid, new(_left, y), new(_left + width, y));
            context.DrawText(labels[i], new(_left - 8 - labels[i].Width, Math.Clamp(y - labels[i].Height / 2, 0, Bounds.Height)));
        }
        var last = plot.Chart.Times.Count - 1;
        foreach (var i in last > 3 ? new[] { 0, last / 2, last } : [0, last])
        {
            var day = Text(plot.Written(i), ink);
            context.DrawText(day, new(Math.Clamp(X(i) - day.Width / 2, _left, Bounds.Width - day.Width), Bounds.Height - day.Height));
        }

        if (plot.At >= 0) context.DrawLine(new Pen(ink, 1, DashStyle.Dash), new(X(plot.At), Room), new(X(plot.At), Room + height));
        var ground  = Brush("SurfacePanelBrush");
        for (var l = plot.Chart.Lines.Count - 1; l >= 0; l--)
        {
            var pen  = new Pen(Brush(plot.Lines[l].IsSecond ? "ChartTwoBrush" : "ChartOneBrush"), 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var line = new StreamGeometry();
            using (var draw = line.Open())
            {
                var on = false;
                for (var i = 0; i <= last; i++)
                {
                    if (plot.Of(l, i) is not { } v || !double.IsFinite(v)) { if (on) draw.EndFigure(false); on = false; continue; }
                    if (on) draw.LineTo(new(X(i), Y(v))); else draw.BeginFigure(new(X(i), Y(v)), false);
                    on = true;
                }
                if (on) draw.EndFigure(false);
            }
            context.DrawGeometry(null, pen, line);
            if (plot.At >= 0 && plot.Of(l, plot.At) is { } here && double.IsFinite(here)) context.DrawEllipse(pen.Brush, new Pen(ground, 2), new(X(plot.At), Y(here)), 5, 5);
        }
    }

    /// <summary>The round number next to this one that a scale is read by: 1, 2 or 5 and what follows.</summary>
    private static double Step(double about)
    {
        var size = Math.Pow(10, Math.Floor(Math.Log10(about)));
        return (about / size) switch { < 1.5 => 1, < 3.5 => 2, < 7.5 => 5, _ => 10 } * size;
    }

    private static FormattedText Text(string text, IBrush ink) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, Letters, ink);
}
