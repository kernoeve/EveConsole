using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Markdig.Extensions.Tables;
using EveConsole.Localization;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>
/// A table filled in cell by cell, over the <see cref="ChatBox"/> it is in. What is written goes into that box at once,
/// so nothing is lost by sending it, looking at another channel or going to another program meanwhile.
///
/// <para>⚠️ Like <see cref="NameList"/>, the view it is in hands its keys here first, through <see cref="HandleKey"/>.</para>
/// </summary>
public partial class TableEditor : UserControl
{
    private const int NewColumns = 3, NewRows = 4;   // The headings are one.

    private readonly List<List<ChatBox>> _cells = [];
    private readonly List<TableColumnAlign?> _columns = [];
    private ChatBox? _box;
    private int _from, _to;
    private bool _telling, _anew;

    public TableEditor() => InitializeComponent();

    /// <summary>The box a table is in.</summary>
    public ChatBox? Box
    {
        get => _box;
        set
        {
            if (_box is not null) { _box.TableWanted -= Open; _box.TextChanged -= OnBoxChanged; _box.GotFocus -= OnBoxFocus; }
            _box = value;
            if (_box is not null) { _box.TableWanted += Open; _box.TextChanged += OnBoxChanged; _box.GotFocus += OnBoxFocus; }
        }
    }

    public bool IsOpen => IsVisible;

    /// <summary>The cell that is written in, or null once that is over: what the icons around are for now.</summary>
    public event Action<ChatBox?>? Writing;

    /// <summary>Ctrl+Enter in a cell, which sends as it does everywhere.</summary>
    public event Action? Submitted;

    // ── Opening and closing ───────────────────────────────────────────────────

    private void Open()
    {
        if (_box is not { } box) return;
        ChatTable? table;
        if (box.TableHere is var (from, to))
        {
            table = ChatTable.Read((box.Text ?? "")[from..to], box.IsArticle);
            if (table is null) return;   // It has something no cell has a place for, and is written as it stands.
            (_from, _to, _anew) = (from, to, true);
        }
        else
        {
            table = ChatTable.Blank(NewColumns, NewRows);
            var text = table.ToMarkdown(box.IsArticle);
            Telling(() => _from = box.InsertTable(text));
            (_to, _anew) = (_from + text.Length, false);   // Putting it there is what is undone.
        }
        Show(table);
        IsVisible = true;
        Focus(0, 0);
    }

    /// <summary>Back to the text it is in. A table nobody wrote anything into is not kept.</summary>
    public void Close()
    {
        if (!IsOpen || _box is not { } box) return;
        var (from, to, empty) = (_from, _to, Now().IsEmpty);
        Leave();
        if (empty) box.RemoveTable(from, to);
        else box.GoAfter(to);
        box.Focus();
    }

    private void Leave()
    {
        IsVisible = false;
        Cells.Children.Clear();
        _cells.Clear();
        Writing?.Invoke(null);
    }

    private void OnBoxFocus(object? sender, FocusChangedEventArgs e) { if (IsOpen) Writing?.Invoke(null); }

    // Sent, or another conversation's, or changed by hand beside it: where the table was is no more known.
    private void OnBoxChanged(object? sender, TextChangedEventArgs e)
    {
        if (IsOpen && !_telling && ((_box?.Text ?? "") is var text && (text.Length < _to || text[_from.._to] != Now().ToMarkdown(_box!.IsArticle)))) Leave();
    }

    // ── The cells ─────────────────────────────────────────────────────────────

    private ChatTable Now()
    {
        var table = new ChatTable();
        table.Columns.AddRange(_columns);
        table.Rows.AddRange(_cells.Select(r => r.Select(c => c.Rich).ToList()));
        return table;
    }

    private void Tell()
    {
        if (_box is not { } box) return;
        var text = Now().ToMarkdown(box.IsArticle);
        Telling(() => box.PutTable(_from, _to, text, _anew));
        (_to, _anew) = (_from + text.Length, false);
    }

    private void Telling(Action what)
    {
        _telling = true;
        try { what(); }
        finally { _telling = false; }
    }

    /// <summary>Changes the table as a whole, and goes on in one of its cells.</summary>
    private void Change(Action<ChatTable> how, int row, int column)
    {
        var table = Now();
        how(table);
        Show(table);
        Tell();
        Focus(row, column);
    }

    private void Show(ChatTable table)
    {
        _cells.Clear();
        _columns.Clear();
        _columns.AddRange(table.Columns);
        Cells.Children.Clear();
        Cells.ColumnDefinitions = [.. Enumerable.Range(0, table.Columns.Count + 1).Select(_ => new ColumnDefinition(GridLength.Auto))];
        Cells.RowDefinitions    = [.. Enumerable.Range(0, table.Rows.Count + 1).Select(_ => new RowDefinition(GridLength.Auto))];

        for (var c = 0; c < table.Columns.Count; c++)
        {
            var column = c;
            var tools  = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            tools.Children.Add(Icon(AlignShape(table.Columns[c]), EveChatText.TableAlign, () => Change(t => t.Columns[column] = NextAlign(t.Columns[column]), RowNow, column)));
            if (table.Columns.Count > 1) tools.Children.Add(Icon(Cross, EveChatText.TableRemoveColumn, () => Change(t => t.RemoveColumn(column), RowNow, column)));
            Place(tools, 0, c);
        }
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = r;
            _cells.Add([]);
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var cell = Cell(table.Rows[r][c], r == 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, EveChatText.TableHeading, c + 1) : null, table.Columns[c]);
                _cells[r].Add(cell);
                var frame = new Border { Child = cell, Classes = { "cell" }, BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1) };
                frame.Classes.Set("head", r == 0);
                Place(frame, r + 1, c);
            }
            // The headings stay: a table begins with them.
            if (r > 0 && table.Rows.Count > 2) Place(Icon(Cross, EveChatText.TableRemoveRow, () => Change(t => t.Rows.RemoveAt(row), row, ColumnNow)), r + 1, table.Columns.Count);
        }
        AddRowButton.IsEnabled    = table.Rows.Count < ChatTable.MostRows;
        AddColumnButton.IsEnabled = table.Columns.Count < ChatTable.MostColumns;

        void Place(Control what, int row, int column)
        {
            Grid.SetRow(what, row);
            Grid.SetColumn(what, column);
            Cells.Children.Add(what);
        }
    }

    private ChatBox Cell(ChatRich said, string? hint, TableColumnAlign? align)
    {
        var cell = new ChatBox
        {
            IsCell = true, IsArticle = _box!.IsArticle, Formats = true, WritesEmojis = _box.WritesEmojis, MinWidth = 90, MaxWidth = 280, PlaceholderText = hint,
            FontWeight    = hint is null ? FontWeight.Normal : FontWeight.SemiBold,
            TextAlignment = align switch { TableColumnAlign.Center => TextAlignment.Center, TableColumnAlign.Right => TextAlignment.Right, _ => TextAlignment.Left },
        };
        cell.Load(said);
        cell.PropertyChanged += (_, e) => { if (e.Property == ChatBox.ValueProperty) Tell(); };
        cell.GotFocus        += (_, _) => Writing?.Invoke(cell);
        cell.PastingFromClipboard += OnPasting;
        return cell;
    }

    private (int Row, int Column)? Here
    {
        get
        {
            for (var r = 0; r < _cells.Count; r++)
                for (var c = 0; c < _cells[r].Count; c++) if (_cells[r][c].IsFocused) return (r, c);
            return null;
        }
    }

    private int RowNow => Here?.Row ?? 0;
    private int ColumnNow => Here?.Column ?? 0;

    private void Focus(int row, int column)
    {
        var cell = _cells[Math.Clamp(row, 0, _cells.Count - 1)][Math.Clamp(column, 0, _columns.Count - 1)];
        // ⚠️ One just made can be written in only once it has been laid out.
        if (!cell.IsEffectivelyVisible || !cell.IsMeasureValid) UpdateLayout();
        cell.Focus();
        cell.SelectAll();
        cell.BringIntoView();
    }

    private static Button Icon(string shape, string tip, Action press)
    {
        var button = new Button { Classes = { "icon" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Content = new Viewbox { Width = 11, Height = 11, Child = new Avalonia.Controls.Shapes.Path { Width = 20, Height = 20, Data = Geometry.Parse(shape) } } };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => press();
        return button;
    }

    private const string Cross = "M4 4 L16 16 M16 4 L4 16";

    private static string AlignShape(TableColumnAlign? align) => align switch
    {
        TableColumnAlign.Center => "M2 4 H18 M5 10 H15 M2 16 H18",
        TableColumnAlign.Right  => "M2 4 H18 M8 10 H18 M2 16 H18",
        _                       => "M2 4 H18 M2 10 H12 M2 16 H18",
    };

    private static TableColumnAlign? NextAlign(TableColumnAlign? align) => align switch { TableColumnAlign.Center => TableColumnAlign.Right, TableColumnAlign.Right => null, _ => TableColumnAlign.Center };

    // ── Keys, buttons and what is pasted ──────────────────────────────────────

    /// <summary>Tab, Enter, the arrows up and down, and Escape while a cell is written in. True when the key was used here.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (!IsOpen || Here is not var (row, column)) return false;
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        switch (e.Key)
        {
            case Key.Enter when control: Submitted?.Invoke(); break;
            case Key.Enter: Down(row + 1, column); break;
            case Key.Tab when e.KeyModifiers.HasFlag(KeyModifiers.Shift): if (column > 0) Focus(row, column - 1); else if (row > 0) Focus(row - 1, _columns.Count - 1); break;
            case Key.Tab when !control: if (column < _columns.Count - 1) Focus(row, column + 1); else Down(row + 1, 0); break;
            case Key.Down when row < _cells.Count - 1: Focus(row + 1, column); break;
            case Key.Up when row > 0: Focus(row - 1, column); break;
            case Key.Up or Key.Down: break;
            case Key.Escape: Close(); break;
            default: return false;
        }
        e.Handled = true;
        return true;
    }

    /// <summary>To a row, which is made when it is the one after the last.</summary>
    private void Down(int row, int column)
    {
        if (row < _cells.Count) Focus(row, column);
        else if (row < ChatTable.MostRows) Change(t => t.AddRow(row), row, column);
    }

    private void OnDone(object? sender, RoutedEventArgs e) => Close();
    private void OnAddRow(object? sender, RoutedEventArgs e) { var at = Here?.Row + 1 ?? _cells.Count; Change(t => t.AddRow(at), at, ColumnNow); }
    private void OnAddColumn(object? sender, RoutedEventArgs e) { var at = Here?.Column + 1 ?? _columns.Count; Change(t => t.AddColumn(at), RowNow, at); }

    private void OnRemove(object? sender, RoutedEventArgs e)
    {
        var (from, to) = (_from, _to);
        Leave();
        _box?.RemoveTable(from, to);
        _box?.Focus();
    }

    private async void OnPasting(object? sender, RoutedEventArgs e)
    {
        if (sender is not ChatBox cell || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        e.Handled = true;   // ⚠️ Decided before looking, as the looking waits.
        try
        {
            if (await clipboard.TryGetTextAsync() is not { Length: > 0 } text || !IsOpen || Here is not var (row, column) || _cells[row][column] != cell) return;
            var copied = ChatTable.Copied(text);
            if (copied is [[var one]]) cell.PutCopied(one);
            else Change(t => t.Put(row, column, copied), row, column);
        }
        catch (Exception ex) when (ChatComposer.IsFileTrouble(ex)) { ToolTip.SetTip(cell, ex.Message); }
    }
}
