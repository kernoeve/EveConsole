using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;

namespace EveConsole.Views;

/// <summary>
/// What every table's column headers do, switched on for all of them in App.axaml.
///
/// <para>A header over numbers stands at the right, as they do: it is marked "num" when its column's cells are, or are
/// marked "numbers", which says it for cells that place their own text (<see cref="SelectableCell"/>). And
/// no column starts narrower than its own header, whatever the language: the widths are written for English.</para>
/// </summary>
public static class ColumnHeaders
{
    public static readonly AttachedProperty<bool> FitProperty =
        AvaloniaProperty.RegisterAttached<DataGridColumnHeader, bool>("Fit", typeof(ColumnHeaders));

    /// <summary>On a column: the least its header needs, once it has been drawn. A width that is only this was nobody's choice.</summary>
    public static readonly AttachedProperty<double> NeededProperty = AvaloniaProperty.RegisterAttached<DataGridColumn, double>("Needed", typeof(ColumnHeaders));
    public static double GetNeeded(DataGridColumn column) => column.GetValue(NeededProperty);
    public static void SetNeeded(DataGridColumn column, double value) => column.SetValue(NeededProperty, value);

    /// <summary>The most a header may widen its column by. One longer than this is cut, with its words still in a language's file to shorten.</summary>
    private const double MostWider = 90;

    /// <summary>Beside the words: the sort arrow's column (DataGridSortIconMinWidth in App.axaml), and the lines between headers.</summary>
    private const double SortArrow = 17;

    static ColumnHeaders()
    {
        FitProperty.Changed.AddClassHandler<DataGridColumnHeader>((header, e) =>
        {
            header.Loaded -= OnLoaded;
            if (e.NewValue is not true) return;
            header.Loaded += OnLoaded;
            if (header.IsLoaded) Apply(header);
        });
        ContentControl.ContentProperty.Changed.AddClassHandler<DataGridColumnHeader>((header, _) =>
        {
            if (header.IsLoaded) Apply(header);
        });
    }

    public static bool GetFit(DataGridColumnHeader header) => header.GetValue(FitProperty);
    public static void SetFit(DataGridColumnHeader header, bool value) => header.SetValue(FitProperty, value);

    private static void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is DataGridColumnHeader header) Apply(header);
    }

    // ⚠️ By what the header shows: which column it belongs to is not public. Columns with the same words are treated
    // alike, and marked as numbers only when they all are.
    private static void Apply(DataGridColumnHeader header)
    {
        if (!GetFit(header) || header.Content is null || header.FindAncestorOfType<DataGrid>() is not { } grid) return;
        List<DataGridColumn> mine = [.. grid.Columns.Where(c => Equals(c.Header, header.Content))];
        header.Classes.Set("num", mine.Count > 0 && mine.All(c => c.CellStyleClasses.Contains("num") || c.CellStyleClasses.Contains("numbers")));

        // As drawn, not as the header says: a view's own styles may reach the words inside it.
        if (header.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text is { Length: > 0 }) is not { TextWrapping: TextWrapping.NoWrap } words) return;
        using var text = new TextLayout(words.Text, new Typeface(words.FontFamily, words.FontStyle, words.FontWeight, words.FontStretch), words.FontSize, null, letterSpacing: words.LetterSpacing);
        var needed = Math.Ceiling(text.Width + words.Margin.Left + words.Margin.Right + header.Padding.Left + header.Padding.Right + SortArrow);
        // ⚠️ With a column that takes what is left over, the table takes room for it from the others, down to the least
        // each may be. So there the least goes up as well, or the width given here is taken back.
        var shares = grid.Columns.Any(c => c.Width.IsStar);
        foreach (var column in mine)
        {
            if (column.Width.IsAuto || needed - (column.Width.IsAbsolute ? column.Width.Value : column.ActualWidth) > MostWider) continue;
            SetNeeded(column, needed);
            if (column.Width.IsAbsolute && column.Width.Value < needed) column.Width = new DataGridLength(needed);
            if (shares && column.MinWidth < needed && needed <= column.MaxWidth) column.MinWidth = needed;
        }
    }
}
