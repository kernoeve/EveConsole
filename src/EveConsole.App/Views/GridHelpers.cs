using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using EveConsole.Themes;
using EveConsole.ViewModels;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Views;

// Fires on the UI thread approximately every second.  One shared timer for all subscribers.
internal static class ClockService
{
    private static readonly System.Timers.Timer _timer;

    public static event Action? Tick;

    static ClockService()
    {
        _timer = new System.Timers.Timer(1000) { AutoReset = true };
        _timer.Elapsed += (_, _) =>
            OnUi.Post(() => Tick?.Invoke());
        _timer.Start();
    }
}

// Shared time-remaining calculation used by SelectableCell and the detail panel.
internal static class TimeRemainingHelper
{
    /// <summary>How much of a running job's time is left, 0 to 100; null for one that is done.</summary>
    public static double? Left(GridRow row)
    {
        if (row["Status"].ToLowerInvariant() is not ("active" or "paused")
            || When(row["Start Date Raw"]) is not { } start || When(row["End Date Raw"]) is not { } end || end <= start) return null;
        var left = (end - AppClock.UtcNow) / (end - start) * 100;
        return left > 0 ? Math.Min(left, 100) : null;
    }

    private static DateTimeOffset? When(string raw) => DateTimeOffset.TryParse(raw, null,
        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at) ? at : null;

    public static string Compute(GridRow row)
    {
        var status = row["Status"].ToLowerInvariant();
        if (status is "delivered" or "cancelled" or "reverted") return "";
        if (status == "ready") return CommonText.JobReady;

        var raw = row["End Date Raw"];
        if (string.IsNullOrEmpty(raw)) return row["Time Remaining"];

        // ⚠️ AssumeUniversal, not RoundtripKind. A raw date that reaches here without an offset
        //  14 which is what Npgsql produced before the formatter was taught about DateTime  14 is UTC,
        // because that is what this app stores. Read as local it put six hours on every job.
        if (!DateTimeOffset.TryParse(raw, null,
                System.Globalization.DateTimeStyles.AssumeUniversal
              | System.Globalization.DateTimeStyles.AdjustToUniversal, out var end))
            return row["Time Remaining"];

        var rem = end.ToUniversalTime() - AppClock.UtcNow;
        if (rem <= TimeSpan.Zero) return CommonText.JobReady;

        if (rem.TotalDays >= 1)  return string.Format(CommonText.DurationDaysHoursMinutes, (int)rem.TotalDays, rem.Hours, rem.Minutes);
        if (rem.TotalHours >= 1) return string.Format(CommonText.DurationHoursMinutes, (int)rem.TotalHours, rem.Minutes);
        if (rem.TotalMinutes >= 1) return string.Format(CommonText.DurationMinutesSeconds, (int)rem.TotalMinutes, rem.Seconds);
        return string.Format(CommonText.DurationSeconds, rem.Seconds);
    }
}

// Tracks a rectangular cell selection (r0..r1, c0..c1) for one DataGrid.
internal sealed class CellSelectionService
{
    public event Action? Changed;

    private DataGrid?                 _grid;
    private int                       _r0, _r1, _c0, _c1;
    private Dictionary<GridRow, int>? _rowIdx;
    private Dictionary<string, int>?  _colIdx;
    private int                       _rowCount;
    private List<string>              _cols = [];   // the columns can be moved and hidden

    public void Set(DataGrid grid,
                    List<GridRow> rows, List<string> cols,
                    int r0, int r1, int c0, int c1)
    {
        bool rebuild = _grid != grid || _rowIdx is null || _colIdx is null
                    || _rowCount != rows.Count || !_cols.SequenceEqual(cols);
        _grid     = grid;
        _r0 = r0; _r1 = r1; _c0 = c0; _c1 = c1;
        _rowCount = rows.Count;

        if (rebuild)
        {
            _cols   = cols;
            _rowIdx = new(rows.Count);
            for (int i = 0; i < rows.Count; i++) _rowIdx[rows[i]] = i;
            _colIdx = new(cols.Count);
            for (int i = 0; i < cols.Count; i++) _colIdx[cols[i]] = i;
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        _grid = null;
        Changed?.Invoke();
    }

    public bool IsSelected(DataGrid grid, GridRow? row, string col)
    {
        if (_grid != grid || _rowIdx is null || _colIdx is null || row is null) return false;
        if (!_rowIdx.TryGetValue(row, out int r) || r < _r0 || r > _r1) return false;
        if (!_colIdx.TryGetValue(col, out int c) || c < _c0 || c > _c1) return false;
        return true;
    }
}

// Data cell.  "Time Remaining" cells also subscribe to ClockService and
// recompute their value live every second without mutating the GridRow.
/// <summary>
/// Marks a grid row as needing attention. The view model sets the column to "1" and
/// every cell in that row renders orange.
///
/// Orange matches the standing-projects and standing-buy-order panels — the row is
/// telling you something is worth fixing, not that it has failed.
/// </summary>
/// <summary>
/// What Ctrl+C copies from a column built over a <see cref="GridRow"/>: the text its cell shows.
/// ⚠️ A template column copies nothing unless told what — every such column came across as ""
/// (issue #106). The binding is to the row itself, read through a converter, since a binding path
/// through the indexer would have to survive column names like "ISK/m³".
/// </summary>
internal static class GridRowCopy
{
    public static BindingBase Binding(string column) => new Binding
    {
        Converter = new FuncValueConverter<GridRow?, string>(row =>
            row is null ? "" : column == "Time Remaining" ? TimeRemainingHelper.Compute(row) : row[column]),
    };
}

internal static class GridWarning
{
    /// <summary>Hidden column; not listed in DisplayColumns, so it never renders.</summary>
    public const string ColumnName = "Row Warning";

    public static readonly IBrush Brush = new SolidColorBrush(Color.Parse("#e0902e"));
}

/// <summary>
/// A picture before a cell's text: a drawn mark (a path on a 16-unit grid), or an image fetched
/// for the row by URL. Either returns null for a row with nothing to show.
/// </summary>
internal sealed record CellIcon(Func<GridRow, string?>? Glyph = null, Func<GridRow, string?>? Url = null);

internal sealed class SelectableCell : Border
{
    private static readonly IBrush SelectionBrush =
        new SolidColorBrush(Color.FromArgb(120, 51, 153, 255));

    private readonly DataGrid             _grid;
    private readonly string               _col;
    private readonly CellSelectionService _svc;
    private readonly TextBlock            _tb;
    private readonly bool                 _isTimeRemaining;

    public string ColName => _col;

    /// <summary>Where this cell's text goes when clicked. Null for an ordinary cell.</summary>
    private readonly Action<GridRow>? _onClick;

    /// <summary>Under a countdown, as in <see cref="TimeBar"/>.</summary>
    private readonly ProgressBar? _bar;

    private readonly CellIcon? _icon;
    private readonly Image? _picture;
    private readonly Avalonia.Controls.Shapes.Path? _glyph;

    /// <summary>
    /// The row's picture, once per row rather than on every Refresh: Refresh runs on each
    /// selection change and, for a countdown, every second.
    ///
    /// <para>⚠️ The grid recycles cells as it scrolls, so a picture that arrives after the cell
    /// has moved on to another row is dropped, not shown on the wrong one.</para>
    /// </summary>
    private async Task ShowIconAsync()
    {
        if (_icon is null || _picture is null || _glyph is null) return;
        var row = DataContext as GridRow;
        _picture.Source = null;
        _picture.IsVisible = false;
        _glyph.IsVisible = false;
        if (row is null or { IsGroupHeader: true }) return;

        if (_icon.Glyph?.Invoke(row) is { Length: > 0 } glyph)
        {
            _glyph.Data = PathGeometryConverter.Instance.Convert(glyph, typeof(Geometry), null,
                                                                 System.Globalization.CultureInfo.InvariantCulture) as Geometry;
            _glyph.IsVisible = _glyph.Data is not null;
            return;
        }

        if (_icon.Url?.Invoke(row) is not { Length: > 0 } url) return;
        // Space kept from the start, so the text doesn't jump right when the picture lands.
        _picture.IsVisible = true;
        var bmp = await EveConsole.Services.EveImageCache.GetAsync(url);
        if (DataContext == row) _picture.Source = bmp;
    }

    /// <param name="rightAlign">Right-justifies the text, for a column read by magnitude.
    /// ⚠️ Set on the TEXT rather than on the cell. Aligning the DataGridCell's content right would
    /// shrink this Border to the width of its text, and the Border IS the click target the
    /// selection service uses -- so the numbers would line up and half of each cell would stop
    /// responding to a click, which costs Copy on exactly the columns people copy most.</param>
    /// <param name="onClick">Makes the cell a link. ⚠️ Built into the cell rather than wrapping it
    /// in a link Button, because a Button swallows the pointer press the selection service needs —
    /// a linked column would lose cell selection and therefore Copy. The tap both selects and
    /// navigates, which is what clicking a name is asking for anyway.</param>
    /// <param name="icon">A picture before the text, for a column naming something that has one.</param>
    public SelectableCell(DataGrid grid, string col, CellSelectionService svc,
                          Action<GridRow>? onClick = null, bool rightAlign = false, CellIcon? icon = null)
    {
        _grid            = grid;
        _col             = col;
        _svc             = svc;
        _onClick         = onClick;
        _isTimeRemaining = col == "Time Remaining";
        _tb = new TextBlock
        {
            // On the right, numbers end where their header's words do, before its sort arrow.
            Padding             = new Thickness(6, 0, rightAlign ? 10 : 6, 0),
            VerticalAlignment   = VerticalAlignment.Center,
            FontSize            = FontSizes.Body,

            // Stretch as well as align: a TextBlock sized to its own text has nothing to align
            // within, so TextAlignment alone would do nothing.
            HorizontalAlignment = rightAlign ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            TextAlignment       = rightAlign ? TextAlignment.Right         : TextAlignment.Left,
        };
        _icon = icon;
        if (_isTimeRemaining)
        {
            _bar = new ProgressBar { Minimum = 0, Maximum = 100, MinWidth = 0, MinHeight = 0, Height = 3, Margin = new Thickness(6, 0, 8, 0), Foreground = Palette.Info };
            var time = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), VerticalAlignment = VerticalAlignment.Center, Children = { _tb, _bar } };
            Grid.SetRow(_bar, 1);
            Child = time;
        }
        else if (icon is null) Child = _tb;
        else
        {
            _picture = new Image { Width = 16, Height = 16, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _glyph = new Avalonia.Controls.Shapes.Path
            {
                Width = 16, Height = 16, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                StrokeThickness = 1.15, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            };
            // The worklist's kind marks' colour, from the theme.
            _glyph.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, _glyph.GetResourceObservable("BorderStrongBrush"));
            var panel = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_picture, Dock.Left);
            DockPanel.SetDock(_glyph, Dock.Left);
            panel.Children.Add(_picture);
            panel.Children.Add(_glyph);
            panel.Children.Add(_tb);
            Child = panel;
            DataContextChanged += (_, _) => _ = ShowIconAsync();
        }

        // ⚠️ Transparent, never null. A Border with no Background is not hit-tested in Avalonia:
        // the pointer passes straight through it to the DataGridCell behind, so Tapped and
        // PointerEntered on this cell never fire at all. That is what made every linked column
        // in the Industry Jobs grid a link that did nothing — and what stopped HitTestCell
        // finding a cell to name a column with while dragging a selection.
        Background = Brushes.Transparent;
        DataContextChanged += (_, _) => Refresh();

        if (_onClick is not null)
        {
            Cursor = new Cursor(StandardCursorType.Hand);
            // Not marked handled: the grid still needs the tap to select the cell.
            // A group's row names a group, not the thing the column links to.
            Tapped         += (_, _) => { if (DataContext is GridRow { IsGroupHeader: false } r) _onClick(r); };
            PointerEntered += (_, _) => _tb.TextDecorations = TextDecorations.Underline;
            PointerExited  += (_, _) => _tb.TextDecorations = null;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _svc.Changed += Refresh;
        if (_isTimeRemaining) ClockService.Tick += Refresh;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _svc.Changed -= Refresh;
        if (_isTimeRemaining) ClockService.Tick -= Refresh;
        base.OnDetachedFromVisualTree(e);
    }

    private void Refresh()
    {
        var row = DataContext as GridRow;
        _tb.Text = _isTimeRemaining && row is not null
            ? TimeRemainingHelper.Compute(row)
            : row?[_col] ?? "";

        if (_bar is not null)
        {
            var left = row is null ? null : TimeRemainingHelper.Left(row);
            _bar.IsVisible = left is not null;
            _bar.Value     = left ?? 0;
        }

        // A flagged row paints all of its text, not just the cell that explains why.
        // Every cell in the row reads the same GridRow, so setting it here is enough.
        //
        // ⚠ Clear the property rather than assigning null. Avalonia treats a null
        // Foreground as a local value of "no brush", which renders the text invisible;
        // it does not fall back to the inherited colour. Assigning null here blanked
        // the entire grid.
        if (row is not null && row[GridWarning.ColumnName] == "1")
            _tb.Foreground = GridWarning.Brush;
        else
            _tb.ClearValue(TextBlock.ForegroundProperty);

        // A group's own row reads as the heading over the rows below it, and each row sits as deep
        // as its groups do.
        _tb.FontWeight = row is { IsGroupHeader: true } ? FontWeight.SemiBold : FontWeight.Normal;
        _tb.Padding    = row is { Indent: > 0 } && row.IndentColumn == _col
            ? new Thickness(6 + 16 * row.Indent, 0, 6, 0)
            : new Thickness(6, 0);

        // ⚠️ Transparent rather than null when unselected — see the constructor. Null would take
        // the cell out of hit testing again the first time anything refreshed it.
        Background = _svc.IsSelected(_grid, row, _col) ? SelectionBrush : Brushes.Transparent;
    }
}
