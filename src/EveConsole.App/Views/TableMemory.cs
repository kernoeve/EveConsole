using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>
/// A table whose columns stay as they were left: their order, their widths and which are hidden, on this computer.
///
/// <para>Give the DataGrid a <c>views:TableMemory.Name</c>, unique in the app and never changed. A right-click on its headers
/// lists the columns to show; a button with <c>views:TableMemory.For</c> set to the grid opens the same list.</para>
///
/// <para>⚠️ Only what differs from the view's own layout is kept, so a column added later appears, where the view puts it.</para>
/// </summary>
public sealed class TableMemory
{
    private TableMemory() { }

    /// <summary>What the layout is kept under.</summary>
    public static readonly AttachedProperty<string?> NameProperty = AvaloniaProperty.RegisterAttached<TableMemory, DataGrid, string?>("Name");
    public static string? GetName(DataGrid e) => e.GetValue(NameProperty);
    public static void SetName(DataGrid e, string? v) => e.SetValue(NameProperty, v);

    /// <summary>On a button: the table whose columns it lists.</summary>
    public static readonly AttachedProperty<DataGrid?> ForProperty = AvaloniaProperty.RegisterAttached<TableMemory, Button, DataGrid?>("For");
    public static DataGrid? GetFor(Button e) => e.GetValue(ForProperty);
    public static void SetFor(Button e, DataGrid? v) => e.SetValue(ForProperty, v);

    /// <summary>On a column whose header is a symbol or empty: its name in the list of columns.</summary>
    public static readonly AttachedProperty<string?> TitleProperty = AvaloniaProperty.RegisterAttached<TableMemory, DataGridColumn, string?>("Title");
    public static string? GetTitle(DataGridColumn e) => e.GetValue(TitleProperty);
    public static void SetTitle(DataGridColumn e, string? v) => e.SetValue(TitleProperty, v);

    /// <summary>On a column few want to see: hidden until it is ticked in the list.</summary>
    public static readonly AttachedProperty<bool> StartsHiddenProperty = AvaloniaProperty.RegisterAttached<TableMemory, DataGridColumn, bool>("StartsHidden");
    public static bool GetStartsHidden(DataGridColumn e) => e.GetValue(StartsHiddenProperty);
    public static void SetStartsHidden(DataGridColumn e, bool v) => e.SetValue(StartsHiddenProperty, v);

    private static readonly AttachedProperty<Layout?> LayoutProperty = AvaloniaProperty.RegisterAttached<TableMemory, DataGrid, Layout?>("Layout");

    static TableMemory()
    {
        NameProperty.Changed.AddClassHandler<DataGrid>((grid, _) =>
        {
            grid.AttachedToVisualTree -= OnAttached;
            grid.AttachedToVisualTree += OnAttached;
        });
        ForProperty.Changed.AddClassHandler<Button>((button, _) =>
        {
            button.Click -= OnButton;
            button.Click += OnButton;
        });
    }

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // The columns are not there yet when the name is set, and a tab left and come back to attaches again.
        if (sender is DataGrid grid && GetName(grid) is { Length: > 0 } name && grid.GetValue(LayoutProperty) is null && grid.Columns.Count > 0)
            grid.SetValue(LayoutProperty, new Layout(grid, name));
    }

    /// <summary>For a view that makes a table's columns in code: called each time it has made them.</summary>
    public static void Rebuilt(DataGrid grid)
    {
        if (GetName(grid) is not { Length: > 0 } name) return;
        if (grid.GetValue(LayoutProperty) is { } layout) layout.Take();
        else grid.SetValue(LayoutProperty, new Layout(grid, name));
    }

    private static void OnButton(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && GetFor(button)?.GetValue(LayoutProperty) is { } layout) layout.Menu().Open(button);
    }

    /// <summary>The list of a table's columns, to show and hide; null for a table that keeps nothing.</summary>
    public static ContextMenu? MenuOf(DataGrid grid) => grid.GetValue(LayoutProperty)?.Menu();

    /// <summary>What is kept: the columns' keys in the order shown, those hidden, the widths set by hand, and those shown that start hidden.</summary>
    private sealed record Kept(List<string>? Order, List<string>? Hidden, Dictionary<string, string>? Widths, List<string>? Shown = null);

    private sealed class Layout
    {
        private sealed record Column(string Key, DataGridColumn Of, DataGridLength Width, bool Visible, bool StartsHidden);

        private readonly DataGrid     _grid;
        private readonly string       _key;
        private readonly List<Column> _columns = [];   // as the view has them
        private bool _onHeader;

        /// <summary>What the view gives the column, or its header where that is wider: the words differ by language.</summary>
        private static DataGridLength AtFirst(Column c) =>
            c.Width.IsAbsolute && ColumnHeaders.GetNeeded(c.Of) is var needed && needed > c.Width.Value ? new DataGridLength(needed) : c.Width;

        public Layout(DataGrid grid, string name)
        {
            _grid    = grid;
            _key     = "table." + name;
            Take();
            grid.ColumnReordered += (_, _) => Save();
            // A width is dragged on the header, which says nothing when it is let go.
            grid.AddHandler(InputElement.PointerPressedEvent, (_, e) => _onHeader = HeaderAt(e.Source) is not null, RoutingStrategies.Tunnel, handledEventsToo: true);
            grid.AddHandler(InputElement.PointerReleasedEvent, (_, _) => { if (_onHeader) OnUi.Post(Save); _onHeader = false; },
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            grid.AddHandler(Control.ContextRequestedEvent, (_, e) =>
            {
                if (HeaderAt(e.Source) is not { } header) return;
                e.Handled = true;
                Menu().Open(header);
            }, RoutingStrategies.Tunnel);
        }

        /// <summary>The table's columns as they are now, put as they were left.</summary>
        public void Take()
        {
            _columns.Clear();
            foreach (var (c, i) in _grid.Columns.Select((c, i) => (c, i)))
            {
                var key = KeyOf(c) ?? $"#{i}";
                for (var n = 2; _columns.Any(o => o.Key == key); n++) key = $"{KeyOf(c)}#{n}";
                _columns.Add(new Column(key, c, c.Width, c.IsVisible, GetStartsHidden(c)));
            }
            _grid.CanUserReorderColumns = true;
            Apply(Read());
        }

        private static DataGridColumnHeader? HeaderAt(object? source) => (source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true);

        /// <summary>What stays the same whatever the language and the order: what the column sorts by, or shows.</summary>
        private static string? KeyOf(DataGridColumn c) =>
            c.Tag is string { Length: > 0 } tag ? tag
            : c.SortMemberPath is { Length: > 0 } sort ? sort
            : (c as DataGridBoundColumn)?.Binding switch
            {
                CompiledBinding { Path: { } path } => path.ToString(),
                ReflectionBinding { Path: { Length: > 0 } path } => path,
                _ => null,
            };

        private Kept? Read()
        {
            if (UiState.Get(_key) is not { Length: > 0 } json) return null;
            try { return JsonSerializer.Deserialize<Kept>(json); }
            catch (JsonException) { return null; }   // not ours: the view's own layout, until a column is next moved
        }

        private void Apply(Kept? kept)
        {
            foreach (var c in _columns)
            {
                c.Of.IsVisible = c.Visible && (c.StartsHidden ? kept?.Shown?.Contains(c.Key) == true : kept?.Hidden?.Contains(c.Key) != true);
                var width = kept?.Widths?.GetValueOrDefault(c.Key) is { } text && Parse(text) is { } parsed ? parsed : AtFirst(c);
                if (c.Of.Width != width) c.Of.Width = width;
            }

            List<Column> order = [];
            foreach (var key in kept?.Order ?? [])
                if (_columns.FirstOrDefault(c => c.Key == key) is { } known && !order.Contains(known)) order.Add(known);
            // One that isn't in the kept order is new: after the column the view has it after.
            for (var i = 0; i < _columns.Count; i++)
                if (!order.Contains(_columns[i])) order.Insert(i == 0 ? 0 : order.IndexOf(_columns[i - 1]) + 1, _columns[i]);
            for (var i = 0; i < order.Count; i++)
                if (order[i].Of.DisplayIndex != i) order[i].Of.DisplayIndex = i;
        }

        private void Save()
        {
            if (!_columns.TrueForAll(c => _grid.Columns.Contains(c.Of))) return;   // being made again
            var order  = _columns.OrderBy(c => c.Of.DisplayIndex).Select(c => c.Key).ToList();
            var hidden = _columns.Where(c => c.Visible && !c.StartsHidden && !c.Of.IsVisible).Select(c => c.Key).ToList();
            var shown  = _columns.Where(c => c.StartsHidden && c.Of.IsVisible).Select(c => c.Key).ToList();
            var widths = _columns.Where(c => !Same(c.Of.Width, AtFirst(c))).ToDictionary(c => c.Key, c => Text(c.Of.Width));
            var kept   = new Kept(order.SequenceEqual(_columns.Select(c => c.Key)) ? null : order, hidden.Count == 0 ? null : hidden, widths.Count == 0 ? null : widths, shown.Count == 0 ? null : shown);
            UiState.Set(_key, kept is { Order: null, Hidden: null, Widths: null, Shown: null } ? null : JsonSerializer.Serialize(kept));
        }

        private static bool Same(DataGridLength a, DataGridLength b) => a.UnitType == b.UnitType && Math.Abs(a.Value - b.Value) < 0.5;

        private static string Text(DataGridLength w) => FormattableString.Invariant($"{w.Value:0.##}{(w.IsStar ? "*" : "")}");

        private static DataGridLength? Parse(string text) =>
            double.TryParse(text.TrimEnd('*'), System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0
                ? new DataGridLength(n, text.EndsWith('*') ? DataGridLengthUnitType.Star : DataGridLengthUnitType.Pixel) : null;

        public ContextMenu Menu()
        {
            var menu  = new ContextMenu();
            var boxes = new List<(MenuItem Box, Column Of)>();
            foreach (var c in _columns.Where(c => c.Visible).OrderBy(c => c.Of.DisplayIndex))
            {
                if ((GetTitle(c.Of) ?? c.Of.Header as string) is not { Length: > 0 } title) continue;
                var box = new MenuItem
                {
                    Header = title.Replace("_", "__", StringComparison.Ordinal), ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = c.Of.IsVisible, StaysOpenOnClick = true,
                };
                box.Click += (_, _) => { c.Of.IsVisible = box.IsChecked; Save(); Limit(); };
                boxes.Add((box, c));
                menu.Items.Add(box);
            }
            Limit();

            menu.Items.Add(new Separator());
            var reset = new MenuItem { Header = CommonText.ColumnsReset };
            reset.Click += (_, _) => { Apply(null); Save(); };
            menu.Items.Add(reset);
            return menu;

            // The last one stays: a table with no columns has no headers to bring one back from.
            void Limit()
            {
                var shown = boxes.Count(b => b.Box.IsChecked);
                foreach (var (box, _) in boxes) box.IsEnabled = shown > 1 || !box.IsChecked;
            }
        }
    }
}
