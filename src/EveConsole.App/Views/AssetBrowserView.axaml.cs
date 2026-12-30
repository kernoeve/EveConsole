using EveConsole.Themes;
using System.Globalization;
using System.Reactive.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ReactiveUI.Avalonia.Reactive;
using Avalonia.VisualTree;
using EveConsole.ViewModels;
using EveConsole.Services;
using ReactiveUI.Reactive;
using EveConsole.Localization;

namespace EveConsole.Views;

public partial class AssetBrowserView : ReactiveUserControl<AssetBrowserViewModel>
{
    private record FilterRowUi(ComboBox ColPicker, ComboBox OpPicker, TextBox ValBox, StackPanel Row);

    /// <summary>What the first filter row starts on. Must be a value from FilterableColumns.</summary>
    private const string DefaultFilterColumn = "Type Name";

    /// <summary>The column picker's entry for <see cref="DefaultFilterColumn"/>. ⚠️ Picked by the
    /// column's name, never by its label, which follows the interface language.</summary>
    private static Choice<string> DefaultFilterChoice =>
        AssetBrowserViewModel.FilterableColumnChoices.First(c => c.Value == DefaultFilterColumn);
    private readonly List<FilterRowUi> _filterControls = [];

    private bool _handlersAdded;
    private bool _initialized;

    private readonly Dictionary<DataGrid, (string? Col, bool Desc)> _aggSort = [];

    private readonly CellSelectionService _selectionSvc = new();
    private DataGrid? _cellGrid;
    private GridRow?  _anchorRow;
    private string?   _anchorCol;
    private GridRow?  _currentRow;
    private string?   _currentCol;
    private bool      _isDragging;

    private const string RowSelectorTag = "__rowsel__";

    public AssetBrowserView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ViewModel is null) return;

        AssetGrid.ItemsSource = ViewModel.DisplayRows;

        ViewModel.Saved.OnScreen      = FiltersOnScreen;
        ViewModel.Saved.Show          = ShowFiltersAsync;
        ViewModel.Saved.ConfirmDelete = message => OnUi.InvokeAsync(async () =>
            TopLevel.GetTopLevel(this) is Window owner
                && await new ConfirmDialog(message, title: AssetsText.TitleDeleteSavedFilter).ShowDialog<bool>(owner));

        if (!_handlersAdded)
        {
            AssetGrid.AddHandler(
                ScrollViewer.ScrollChangedEvent,
                new EventHandler<ScrollChangedEventArgs>(OnGridScrollChanged),
                RoutingStrategies.Bubble);

            AssetGrid.Sorting    += OnDetailSorting;
            LocationGrid.Sorting += OnLocationSorting;
            SystemGrid.Sorting   += OnSystemSorting;
            RegionGrid.Sorting   += OnRegionSorting;

            foreach (var grid in new[] { AssetGrid, LocationGrid, SystemGrid, RegionGrid })
            {
                grid.AddHandler(InputElement.PointerMovedEvent,
                    new EventHandler<PointerEventArgs>(OnGridPointerMoved), RoutingStrategies.Tunnel);
                grid.AddHandler(InputElement.PointerReleasedEvent,
                    new EventHandler<PointerReleasedEventArgs>(OnGridPointerReleased), RoutingStrategies.Tunnel);
            }

            _handlersAdded = true;
        }

        ViewModel.WhenAnyValue(vm => vm.Columns)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(cols => RegenerateColumns(AssetGrid, cols));

        // Replaced whole as groups open and close (see DisplayRows), so the grid is handed each.
        ViewModel.WhenAnyValue(vm => vm.DisplayRows)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(rows => { if (AssetGrid.Columns.Count > 0) AssetGrid.ItemsSource = rows; });

        LocationGrid.ItemsSource = ViewModel.LocationRows;
        ViewModel.WhenAnyValue(vm => vm.LocationColumns)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(cols => RegenerateColumns(LocationGrid, cols, noHide: true));

        SystemGrid.ItemsSource = ViewModel.SystemRows;
        ViewModel.WhenAnyValue(vm => vm.SystemColumns)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(cols => RegenerateColumns(SystemGrid, cols, noHide: true));

        RegionGrid.ItemsSource = ViewModel.RegionRows;
        ViewModel.WhenAnyValue(vm => vm.RegionColumns)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(cols => RegenerateColumns(RegionGrid, cols, noHide: true));

        AttachContextMenu(AssetGrid, withItemBrowser: true);
        AttachContextMenu(LocationGrid);
        AttachContextMenu(SystemGrid);
        AttachContextMenu(RegionGrid);

        if (!_initialized)
        {
            AddFilterRow(withRemove: false);
            _initialized = true;
        }
    }

    // ── Row icons ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The row's type id, or 0 where the grid has none.
    ///
    /// <para>⚠️ Parsed with AllowThousands. Every integer in these grids is formatted "N0" before
    /// it reaches the row, so the id arrives as "28,851" rather than 28851 and a plain int.Parse
    /// quietly fails on every row.</para>
    /// </summary>
    private static int TypeIdOf(GridRow? row) =>
        row is not null
        && int.TryParse(row["Type Id"], NumberStyles.Any, CultureInfo.InvariantCulture, out var id)
        && id > 0 ? id : 0;

    private static bool IsBlueprintCopy(GridRow row) => row["Is Blueprint Copy"] is "1";

    /// <summary>
    /// Fetches an item's picture and hands it to the cell.
    ///
    /// <para>⚠️ Three variants, and the image server does not fall back between them: /bpc for a
    /// copy, /bp for an original, /icon for everything else. Asking for the wrong one returns
    /// nothing at all rather than a placeholder.</para>
    ///
    /// <para>The blueprint variants are tried before /icon rather than decided from a category the
    /// detailed grid does not always carry: a 404 costs one request, once, and the cache keeps the
    /// answer either way.</para>
    /// </summary>
    private static async Task LoadRowIconAsync(Image target, int typeId, bool isCopy)
    {
        var variants = isCopy ? new[] { "bpc", "bp", "icon" } : ["icon", "bp"];

        foreach (var variant in variants)
        {
            var bmp = await EveImageCache.GetAsync(
                $"https://images.evetech.net/types/{typeId}/{variant}?size=32");

            if (bmp is null) continue;
            OnUi.Post(() => target.Source = bmp);
            return;
        }
    }

    private void RegenerateColumns(DataGrid grid, IReadOnlyList<string> columns, bool noHide = false)
    {
        grid.ItemsSource = null;
        grid.Columns.Clear();

        // ⚠️ The row marker carries the item's own icon where there is one. It used to be a grey
        // caret, which said only "this is a row" — true of every row, and therefore nothing. The
        // aggregate tabs have no Type Id to draw, so they keep the caret.
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Header        = "",
            Tag           = RowSelectorTag,
            IsReadOnly    = true,
            Width         = new DataGridLength(26),
            CanUserSort   = false,
            CanUserResize = false,
            CellTemplate  = new FuncDataTemplate<GridRow>((row, scope) =>
            {
                // A group's own row: its opener, where the item's icon would be.
                if (row is AssetGroupRow group)
                {
                    var opener = new TextBlock
                    {
                        Text                = group.IsExpanded ? "▾" : "▸",
                        // ⚠️ Never shortened, as cells otherwise are: cut, a lone arrow is not there at all.
                        TextTrimming        = TextTrimming.None,
                        VerticalAlignment   = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        FontSize            = FontSizes.Title,
                        Foreground          = Palette.TextPrimary,
                        Background          = Brushes.Transparent,
                        Cursor              = new Cursor(StandardCursorType.Hand),
                    };
                    opener.PointerPressed += (_, e) => { ViewModel?.ToggleGroup(group); e.Handled = true; };
                    return opener;
                }

                var typeId = TypeIdOf(row);
                if (typeId <= 0)
                    return new TextBlock
                    {
                        Text                = "▶",
                        TextTrimming        = TextTrimming.None,
                        VerticalAlignment   = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        FontSize            = FontSizes.Small,
                        Foreground          = Palette.TextFaint,
                    };

                var img = new Image
                {
                    Width               = 18,
                    Height              = 18,
                    VerticalAlignment   = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };

                // Fire and forget: the cache answers instantly once warm, and a row scrolled away
                // before the fetch lands simply sets a Source nobody is looking at.
                _ = LoadRowIconAsync(img, typeId, IsBlueprintCopy(row!));
                return img;
            }),
        });

        foreach (var col in columns)
        {
            if (!noHide && AssetBrowserViewModel.HiddenColumns.Contains(col)) continue;
            var captured = col;
            // Five columns name something with a page of its own. Every grid is given the same
            // map; the aggregate tabs simply do not have all five columns, so the rest never
            // apply there.
            Action<GridRow>? onClick = captured switch
            {
                "Type Name"     => OpenType,
                "Owner Name"    => OpenOwner,
                "Location Name" => OpenLocation,
                "Solar System"  => OpenSystem,
                "Region Name"   => OpenRegion,
                _               => null,
            };

            // The header shows the column's label; the Tag keeps its name, which the sort, the
            // selection and the copy go by.
            var isNumber = AssetBrowserViewModel.NumericColumns.Contains(captured);
            var column = new DataGridTemplateColumn
            {
                Header      = ColumnHeader(captured),
                Tag         = captured,
                IsReadOnly  = true,
                CanUserSort = true,
                ClipboardContentBinding = GridRowCopy.Binding(captured),
                CellTemplate = new FuncDataTemplate<GridRow>(
                    (_, _) => new SelectableCell(grid, captured, _selectionSvc, onClick, isNumber)),
            };
            if (isNumber) column.CellStyleClasses.Add("numbers");
            grid.Columns.Add(column);
        }

        if (ViewModel is null) return;
        grid.ItemsSource = grid == AssetGrid      ? ViewModel.DisplayRows
                         : grid == LocationGrid   ? ViewModel.LocationRows
                         : grid == SystemGrid     ? ViewModel.SystemRows
                                                  : ViewModel.RegionRows;
    }

    /// <summary>A column's label and its sort arrow; on the blueprint columns with why a cell can be blank.</summary>
    private static object ColumnHeader(string column, string arrow = "")
    {
        var label = AssetBrowserViewModel.ColumnLabel(column) + arrow;
        if (!AssetList.BlueprintColumns.Contains(column)) return label;

        var text = new TextBlock { Text = label };
        ToolTip.SetTip(text, AssetsText.TipAssetBlueprintColumns);
        return text;
    }

    private void AttachContextMenu(DataGrid grid, bool withItemBrowser = false)
    {
        var copy = new MenuItem { Header = AssetsText.Copy };
        copy.Click += (_, _) => ExecuteCopy(grid, includeHeaders: false);

        var copyH = new MenuItem { Header = AssetsText.MenuCopyWithHeaders };
        copyH.Click += (_, _) => ExecuteCopy(grid, includeHeaders: true);

        var menu = new ContextMenu { Items = { copy, copyH } };

        if (withItemBrowser)
        {
            var openItem = new MenuItem { Header = AssetsText.MenuOpenInItemBrowser };
            openItem.Click += (_, _) =>
            {
                if (ViewModel?.OpenInItemBrowser is null || _anchorRow is null) return;
                var typeIdStr = _anchorRow["Type Id"];
                if (!int.TryParse(typeIdStr, out var typeId) || typeId <= 0) return;
                ViewModel.OpenInItemBrowser(typeId, _anchorRow["Type Name"]);
            };
            menu.Items.Insert(0, openItem);
            menu.Items.Insert(1, new Separator());
        }

        grid.ContextMenu = menu;
    }

    private void OnGridScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (ViewModel is null || !ViewModel.HasMore) return;
        if (e.Source is not ScrollViewer sv) return;
        if (e.OffsetDelta.Y == 0 && e.ExtentDelta.Y == 0) return;
        if (sv.Offset.Y >= sv.Extent.Height - sv.Viewport.Height - 300)
            _ = ViewModel.LoadMoreAsync();
    }

    private async void OnDetailSorting(object? sender, DataGridColumnEventArgs e)
    {
        if (ViewModel is null) return;
        var col = (e.Column.Tag as string) ?? "";
        if (string.IsNullOrEmpty(col) || col == RowSelectorTag) return;
        e.Handled = true;
        await ViewModel.SortAsync(col);
        UpdateSortHeaders(AssetGrid);
    }

    private void OnLocationSorting(object? sender, DataGridColumnEventArgs e) => ClientSort(LocationGrid, e);
    private void OnSystemSorting  (object? sender, DataGridColumnEventArgs e) => ClientSort(SystemGrid,   e);
    private void OnRegionSorting  (object? sender, DataGridColumnEventArgs e) => ClientSort(RegionGrid,   e);

    private void ClientSort(DataGrid grid, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        var colName = e.Column.Tag as string ?? "";
        if (string.IsNullOrEmpty(colName) || colName == RowSelectorTag) return;

        _aggSort.TryGetValue(grid, out var prev);
        bool desc = prev.Col == colName && !prev.Desc;
        _aggSort[grid] = (colName, desc);

        var items = (grid.ItemsSource as IEnumerable<GridRow>)?.ToList();
        if (items is null || items.Count == 0) return;

        var sample  = items.FirstOrDefault(r => r[colName].Length > 0)?[colName] ?? "";
        bool numeric = NumberText.TryParse(sample, out double _);

        var sorted = numeric
            ? (desc ? items.OrderByDescending(r => ParseNum(r[colName])) : items.OrderBy(r => ParseNum(r[colName])))
            : (desc ? items.OrderByDescending(r => r[colName])           : items.OrderBy(r => r[colName]));

        grid.ItemsSource = null;
        grid.ItemsSource = sorted.ToList();

        _selectionSvc.Clear();
        _anchorRow = null; _anchorCol = null; _currentRow = null; _currentCol = null;

        foreach (var c in grid.Columns)
        {
            var tag = c.Tag as string ?? "";
            if (tag == RowSelectorTag) continue;
            c.Header = ColumnHeader(tag, tag == colName ? (desc ? " ▼" : " ▲") : "");
        }
    }

    // The cells as the grid wrote them, in the interface's number format — "1 234,5" in French.
    private static double ParseNum(string s) =>
        NumberText.TryParse(s, out double v) ? v : double.MinValue;

    private void UpdateSortHeaders(DataGrid grid)
    {
        if (ViewModel is null) return;
        foreach (var c in grid.Columns)
        {
            var name = c.Tag as string ?? "";
            if (name == RowSelectorTag) continue;
            c.Header = ColumnHeader(name, ViewModel.SortColumn == name ? (ViewModel.SortDescending ? " ▼" : " ▲") : "");
        }
    }

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        _cellGrid = null; _anchorRow = null; _anchorCol = null;
        _currentRow = null; _currentCol = null; _isDragging = false;
        _selectionSvc.Clear();
    }

    private void OnDetailCellPointerPressed(object? sender, DataGridCellPointerPressedEventArgs e)
        => TrackCell(AssetGrid, e);

    private void OnAggCellPointerPressed(object? sender, DataGridCellPointerPressedEventArgs e)
        => TrackCell((sender as DataGrid)!, e);

    private void TrackCell(DataGrid grid, DataGridCellPointerPressedEventArgs e)
    {
        var props = e.PointerPressedEventArgs.GetCurrentPoint(null).Properties;
        if (!props.IsLeftButtonPressed) return;

        var row    = e.Row?.DataContext as GridRow;
        var colTag = e.Column?.Tag as string;
        if (row is null || colTag is null) return;

        bool shift = (e.PointerPressedEventArgs.KeyModifiers & KeyModifiers.Shift) != 0;
        _isDragging = true;

        if (colTag == RowSelectorTag)
        {
            var dataCols = grid.Columns
                .Select(c => c.Tag as string ?? "")
                .Where(t => t.Length > 0 && t != RowSelectorTag)
                .ToList();
            if (dataCols.Count == 0) return;

            if (shift && _cellGrid == grid && _anchorRow is not null)
            {
                _currentRow = row;
                _currentCol = dataCols[^1];
            }
            else
            {
                _cellGrid   = grid;
                _anchorRow  = row;
                _anchorCol  = dataCols[0];
                _currentRow = row;
                _currentCol = dataCols[^1];
            }
        }
        else
        {
            if (shift && _cellGrid == grid && _anchorRow is not null)
            {
                _currentRow = row;
                _currentCol = colTag;
            }
            else
            {
                _cellGrid   = grid;
                _anchorRow  = row;
                _anchorCol  = colTag;
                _currentRow = row;
                _currentCol = colTag;
            }
        }
        RefreshSelectionService();
    }

    private void OnGridPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging || _cellGrid is null || sender is not DataGrid grid || grid != _cellGrid) return;
        if (!e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed) { _isDragging = false; return; }

        var pos = e.GetPosition(grid);
        var (dataRow, colTag) = HitTestCell(grid, pos);
        if (dataRow is null || colTag is null || colTag == RowSelectorTag) return;

        _currentRow = dataRow;
        _currentCol = colTag;
        RefreshSelectionService();
    }

    private void OnGridPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _isDragging = false;
    }

    private static (GridRow? Row, string? ColTag) HitTestCell(DataGrid grid, Point pos)
    {
        if (grid.InputHitTest(pos) is not Control hit) return (null, null);

        GridRow? row = null;
        string?  col = null;
        Visual?  cur = hit;

        while (cur is not null)
        {
            if (row is null && cur is Control ctrl && ctrl.DataContext is GridRow gr) row = gr;
            if (col is null && cur is SelectableCell sc) col = sc.ColName;
            if (row is not null && col is not null) break;
            cur = cur.GetVisualParent();
        }
        return (row, col);
    }

    private void RefreshSelectionService()
    {
        if (_cellGrid is null || _anchorRow is null || _anchorCol is null)
        {
            _selectionSvc.Clear();
            return;
        }

        var allCols = _cellGrid.Columns
            .Select(c => c.Tag as string ?? "")
            .Where(h => h.Length > 0 && h != RowSelectorTag)
            .ToList();
        var allRows = (_cellGrid.ItemsSource as IEnumerable<GridRow>)?.ToList();
        if (allRows is null || allCols.Count == 0) { _selectionSvc.Clear(); return; }

        int ac = allCols.IndexOf(_anchorCol);
        int ar = allRows.IndexOf(_anchorRow);
        if (ac < 0 || ar < 0) { _selectionSvc.Clear(); return; }

        int cc = allCols.IndexOf(_currentCol  ?? _anchorCol);
        int cr = allRows.IndexOf(_currentRow  ?? _anchorRow);
        if (cc < 0) cc = ac;
        if (cr < 0) cr = ar;

        _selectionSvc.Set(_cellGrid, allRows, allCols,
            Math.Min(ar, cr), Math.Max(ar, cr),
            Math.Min(ac, cc), Math.Max(ac, cc));
    }

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || (e.KeyModifiers & KeyModifiers.Control) == 0) return;
        e.Handled = true;
        if (sender is DataGrid grid)
            ExecuteCopy(grid, includeHeaders: false);
    }

    private void ExecuteCopy(DataGrid grid, bool includeHeaders)
    {
        if (_cellGrid != grid || _anchorRow is null || _anchorCol is null) return;

        var allCols = grid.Columns
            .Select(c => c.Tag as string ?? "")
            .Where(h => h.Length > 0 && h != RowSelectorTag)
            .ToList();
        if (allCols.Count == 0) return;

        var allRows = (grid.ItemsSource as IEnumerable<GridRow>)?.ToList();
        if (allRows is null) return;

        int ac = allCols.IndexOf(_anchorCol);
        int cc = allCols.IndexOf(_currentCol ?? _anchorCol);
        int c0 = Math.Min(ac, cc); if (c0 < 0) c0 = 0;
        int c1 = Math.Max(ac, cc); if (c1 < 0) c1 = c0;
        var colRange = allCols.Skip(c0).Take(c1 - c0 + 1).ToList();

        int ar = allRows.IndexOf(_anchorRow);
        int cr = allRows.IndexOf(_currentRow ?? _anchorRow);

        string text;
        if (ar < 0 || cr < 0)
        {
            text = _anchorRow[_anchorCol];
        }
        else
        {
            int r0 = Math.Min(ar, cr), r1 = Math.Max(ar, cr);
            var sb = new StringBuilder();
            if (includeHeaders) sb.AppendLine(string.Join("\t", colRange.Select(AssetBrowserViewModel.ColumnLabel)));
            for (int r = r0; r <= r1; r++)
                sb.AppendLine(string.Join("\t", colRange.Select(c => allRows[r][c])));
            text = sb.ToString().TrimEnd();
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        _ = clipboard?.SetTextAsync(text);
    }

    private FilterRowUi CreateFilterRow(bool withRemove)
    {
        var colPicker = new ComboBox
        {
            Width             = 155,
            FontSize          = FontSizes.Body,
            ItemsSource       = AssetBrowserViewModel.FilterableColumnChoices,
            PlaceholderText   = AssetsText.HintColumn,
            MaxDropDownHeight = 300,

            // The first row starts on Type Name — searching for an item is what this tool is
            // opened for. Added rows start empty instead: they exist to narrow a search that is
            // already running, so repeating the first row's column would only be in the way.
            SelectedItem      = withRemove ? null : DefaultFilterChoice,
        };

        var opPicker = new ComboBox
        {
            Width             = 155,
            FontSize          = FontSizes.Body,
            ItemsSource       = EsiExplorerViewModel.Operators,
            SelectedIndex     = 0,
            MaxDropDownHeight = 300,
        };

        var valBox = new TextBox
        {
            PlaceholderText = AssetsText.HintValue,
            Width           = 200,
            FontSize        = FontSizes.Body,
        };
        valBox.KeyDown += OnFilterKeyDown;

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(colPicker);
        row.Children.Add(opPicker);
        row.Children.Add(valBox);

        var controls = new FilterRowUi(colPicker, opPicker, valBox, row);

        if (withRemove)
        {
            var removeBtn = new Button
            {
                Content           = "×",
                FontSize          = FontSizes.Lead,
                Padding           = new Thickness(8, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var captured = controls;
            removeBtn.Click += (_, _) => RemoveFilterRow(captured);
            row.Children.Add(removeBtn);
        }

        return controls;
    }

    private void AddFilterRow(bool withRemove)
    {
        var controls = CreateFilterRow(withRemove);
        _filterControls.Add(controls);
        FilterRowsPanel.Children.Add(controls.Row);
        AddFilterButton.IsEnabled = _filterControls.Count < 10;
    }

    private void RemoveFilterRow(FilterRowUi controls)
    {
        FilterRowsPanel.Children.Remove(controls.Row);
        _filterControls.Remove(controls);
        AddFilterButton.IsEnabled = _filterControls.Count < 10;
    }

    private void ResetFilterRows()
    {
        while (_filterControls.Count > 1)
        {
            var last = _filterControls[^1];
            FilterRowsPanel.Children.Remove(last.Row);
            _filterControls.RemoveAt(_filterControls.Count - 1);
        }
        if (_filterControls.Count > 0)
        {
            // Back to the starting state, which includes the default column — clearing to an
            // empty picker would leave the tool needing one more click than a fresh open.
            _filterControls[0].ColPicker.SelectedItem = DefaultFilterChoice;
            _filterControls[0].OpPicker.SelectedIndex  = 0;
            _filterControls[0].ValBox.Text              = "";
        }
        AddFilterButton.IsEnabled = true;
    }

    private void OnApplyFilterClick(object? sender, RoutedEventArgs e)
    {
        _ = ViewModel?.ApplyFiltersAsync(FilterRows());
    }

    private void OnSavedFiltersOpened(object? sender, EventArgs e) => _ = ViewModel?.Saved.RefreshAsync();

    private List<(string? Column, FilterOp? Op, string? Value)> FilterRows() =>
        _filterControls
            .Select(fc => (
                // The column's name, not the label the picker shows: it goes into the SQL.
                (fc.ColPicker.SelectedItem as Choice<string>)?.Value,
                fc.OpPicker.SelectedItem as FilterOp,
                fc.ValBox.Text))
            .ToList();

    /// <summary>The rows with a column and a value: those that filter anything.</summary>
    private IReadOnlyList<ColumnFilter> FiltersOnScreen() =>
        [.. FilterRows().Where(f => !string.IsNullOrWhiteSpace(f.Column) && f.Op is not null && !string.IsNullOrWhiteSpace(f.Value))
                        .Select(f => new ColumnFilter(f.Column!, f.Op!, f.Value!))];

    /// <summary>Puts a saved filter's rows in place of those on screen, and applies them.</summary>
    private Task ShowFiltersAsync(IReadOnlyList<ColumnFilter> filters)
    {
        ResetFilterRows();
        for (var i = 0; i < filters.Count; i++)
        {
            if (i > 0) AddFilterRow(withRemove: true);
            var row = _filterControls[i];
            row.ColPicker.SelectedItem = AssetBrowserViewModel.FilterableColumnChoices.FirstOrDefault(c => c.Value == filters[i].Column);
            row.OpPicker.SelectedItem  = filters[i].Op;
            row.ValBox.Text            = filters[i].Value;
        }
        return ViewModel?.ApplyFiltersAsync(FilterRows()) ?? Task.CompletedTask;
    }

    private void OnClearFilterClick(object? sender, RoutedEventArgs e)
    {
        ResetFilterRows();
        _ = ViewModel?.ClearFiltersAsync();
    }

    private void OnAddFilterClick(object? sender, RoutedEventArgs e)
    {
        if (_filterControls.Count >= 10) return;
        AddFilterRow(withRemove: true);
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            OnApplyFilterClick(sender, e);
    }

    private void OnAssetGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        // A group's row opens or closes it.
        if (_anchorRow is AssetGroupRow group) { ViewModel?.ToggleGroup(group); return; }
        if (ViewModel?.OpenInItemBrowser is null || _anchorRow is null) return;
        var typeIdStr = _anchorRow["Type Id"];
        if (!int.TryParse(typeIdStr, out var typeId) || typeId <= 0) return;
        ViewModel.OpenInItemBrowser(typeId, _anchorRow["Type Name"]);
    }

    private void OnExpandAllClick(object? sender, RoutedEventArgs e)   => ViewModel?.ExpandAll();
    private void OnCollapseAllClick(object? sender, RoutedEventArgs e) => ViewModel?.CollapseAll();

    private void OnLoadMoreClick(object? sender, RoutedEventArgs e)
    {
        _ = ViewModel?.LoadMoreAsync();
    }

    // ── Row links ─────────────────────────────────────────────────────────────
    //
    // A GridRow is a string dictionary, so ids arrive as text. Every hidden id column is
    // COALESCEd to 0 rather than left null, so a missing one parses to zero and EntityNavigator
    // ignores it. ⚠️ A column absent from this grid also reads as "" — the aggregate tabs have no
    // Type Name or Owner Name — which parses to zero for the same reason and does nothing.
    private static long Id(GridRow row, string col) =>
        long.TryParse(row[col], out var v) ? v : 0;

    private static void OpenType(GridRow row)
        => EntityNavigator.Instance.Item((int)Id(row, "Type Id"));

    /// <summary>Owner is a character or a corporation, and the row says which.</summary>
    private static void OpenOwner(GridRow row)
        => EntityNavigator.Instance.Entity(
            row["Owner Type"] == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot,
            Id(row, "Owner Id"));

    /// <summary>NPC station to the entity browser, player structure to its own tool. The query
    /// reports which from RootLocationType rather than this guessing at the id.</summary>
    private static void OpenLocation(GridRow row)
    {
        // The detail grid names the column "Location Id"; the By Location tab aliases
        // "Root Location Id" to the same name, so one lookup serves both.
        var id = Id(row, "Location Id");
        if (row["Is Station"] == "1") EntityNavigator.Instance.Entity(EntityKind.Station, id);
        else                          EntityNavigator.Instance.Structure(id);
    }

    private static void OpenSystem(GridRow row)
        => EntityNavigator.Instance.System((int)Id(row, "Solar System Id"));

    private static void OpenRegion(GridRow row)
        => EntityNavigator.Instance.Region((int)Id(row, "Region Id"));
}
