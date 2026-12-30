using EveConsole.Themes;
using System.Text;
using Avalonia;
using Avalonia.Controls;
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
using EveConsole.Services.Worklist;
using ReactiveUI.Reactive;
using EveConsole.Localization;

namespace EveConsole.Views;

public partial class IndustryBrowserView : ReactiveUserControl<IndustryBrowserViewModel>
{
    private readonly CellSelectionService _selectionSvc = new();

    private DataGrid? _cellGrid;
    private GridRow?  _anchorRow;
    private string?   _anchorCol;
    private GridRow?  _currentRow;
    private string?   _currentCol;
    private bool      _isDragging;
    private bool      _handlersAdded;

    private readonly Dictionary<DataGrid, (string? Col, bool Desc)> _sortState = [];
    private bool _detailClockActive;

    private const string RowSelectorTag = "__rowsel__";

    public IndustryBrowserView()
    {
        InitializeComponent();
        this.AfterBeingAway(Returning.Stale, () => _ = ViewModel?.ReloadAsync());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ViewModel?.SelectedRow is { } row) UpdateDetailPanel(row);   // Its time left counts again.
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ViewModel is null) return;

        ActivityPicker.ItemsSource   = IndustryBrowserViewModel.ActivityOptions;
        ActivityPicker.SelectedIndex = 0;
        StatusPicker.ItemsSource     = IndustryBrowserViewModel.StatusOptions;
        StatusPicker.SelectedIndex   = 1;
        OwnerPicker.SelectedIndex    = 0;

        if (!_handlersAdded)
        {
            JobsGrid.Sorting += OnSorting;
            JobsGrid.AddHandler(InputElement.PointerMovedEvent,
                new EventHandler<PointerEventArgs>(OnPointerMoved), RoutingStrategies.Tunnel);
            JobsGrid.AddHandler(InputElement.PointerReleasedEvent,
                new EventHandler<PointerReleasedEventArgs>(OnPointerReleased), RoutingStrategies.Tunnel);
            StatusPicker.SelectionChanged += OnStatusPickerChanged;
            WireDetailLinks();
            _handlersAdded = true;
        }

        JobsGrid.ContextMenu = BuildContextMenu();
        BuildColumns();

        ViewModel.WhenAnyValue(vm => vm.SelectedRow).Subscribe(UpdateDetailPanel);
        ViewModel.WhenAnyValue(vm => vm.OwnerOptions).Subscribe(opts =>
        {
            // Kept by value: the list is rebuilt, and the owner's name is what carries across.
            var prev = (OwnerPicker.SelectedItem as Choice<string>)?.Value;
            OwnerPicker.ItemsSource   = opts;
            OwnerPicker.SelectedIndex = opts.FindIndex(o => o.Value == prev) is > 0 and var i ? i : 0;
        });

        _ = ViewModel.LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_detailClockActive)
        {
            ClockService.Tick -= RefreshDetailTimeLeft;
            _detailClockActive = false;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void OnStatusPickerChanged(object? sender, SelectionChangedEventArgs e)
    {
        var status = (StatusPicker.SelectedItem as Choice<string>)?.Value ?? "";
        if (status is not ("active" or "paused" or "ready" or "All Statuses"))
        {
            if (FromDatePicker.SelectedDate is null)
                FromDatePicker.SelectedDate = AppClock.LocalToday.AddDays(-90);
            if (ThruDatePicker.SelectedDate is null)
                ThruDatePicker.SelectedDate = AppClock.LocalToday;
        }
    }

    private void BuildColumns()
    {
        JobsGrid.Columns.Clear();

        JobsGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "", Tag = RowSelectorTag, IsReadOnly = true,
            Width = new DataGridLength(24), CanUserSort = false, CanUserResize = false,
            CellTemplate = new FuncDataTemplate<GridRow>((_, _) =>
                new TextBlock
                {
                    Text = "▶", TextTrimming = TextTrimming.None,   // shortened, as cells otherwise are, it is not there at all
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    FontSize = FontSizes.Small, Foreground = Brushes.Gray,
                }),
        });

        foreach (var col in IndustryBrowserViewModel.DisplayColumns)
        {
            var c = col;
            // Four columns name something with a page of its own. The rest are dates, counts and
            // statuses, and stay plain.
            Action<GridRow>? onClick = c switch
            {
                "Product"   => OpenProduct,
                "Facility"  => OpenFacility,
                "Installer" => OpenInstaller,
                "Owner"     => OpenOwner,
                _           => null,
            };

            // Those four and the activity have a picture before the name.
            CellIcon? icon = c switch
            {
                "Activity"  => new CellIcon(Glyph: r => IndustryGlyphs.ForActivity(Id(r, IndustryBrowserViewModel.ColActivityId))),
                "Product"   => new CellIcon(Url: ProductPicture),
                "Facility"  => new CellIcon(Url: r => Id(r, IndustryBrowserViewModel.ColFacilityTypeId) is > 0 and var t
                                                      ? WorklistIcons.Render((int)t) : null),
                "Installer" => new CellIcon(Url: r => Id(r, IndustryBrowserViewModel.ColInstallerId) is > 0 and var i
                                                      ? WorklistIcons.Portrait(i) : null),
                "Owner"     => new CellIcon(Url: OwnerPicture),
                _           => null,
            };

            var isNumber = IndustryBrowserViewModel.NumericColumns.Contains(c);
            var column = new DataGridTemplateColumn
            {
                Header = IndustryBrowserViewModel.ColumnLabel(c), Tag = c, IsReadOnly = true, CanUserSort = true,
                ClipboardContentBinding = GridRowCopy.Binding(c),
                CellTemplate = new FuncDataTemplate<GridRow>(
                    (_, _) => new SelectableCell(JobsGrid, c, _selectionSvc, onClick, isNumber, icon)),
            };
            if (isNumber) column.CellStyleClasses.Add("numbers");
            JobsGrid.Columns.Add(column);
        }
    }

    // ── Row links ─────────────────────────────────────────────────────────────
    //
    // A GridRow is a string dictionary, so every id arrives as text. The hidden id columns are
    // COALESCEd to 0 rather than left null, so a missing one parses to zero and EntityNavigator
    // ignores it — no null handling needed here.
    //
    // ⚠️ AllowThousands, and invariant. The view model no longer puts separators on an id column,
    // but this is the place where a formatted id reads as zero and every link in the tool
    // silently stops working — a parse that tolerates both spellings costs nothing and cannot
    // regress. Same helper the Asset Browser's type id uses, for the same reason.
    private static long Id(GridRow row, string col) =>
        long.TryParse(row[col], System.Globalization.NumberStyles.Any,
                      System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;

    /// <summary>The product's picture as the detail panel picks it: a copy for copying and
    /// invention, the original for research, else the item.</summary>
    private static string? ProductPicture(GridRow row)
    {
        var typeId = (int)Id(row, IndustryBrowserViewModel.ColProductTypeId);
        if (typeId <= 0) return null;
        return Id(row, IndustryBrowserViewModel.ColActivityId) switch
        {
            5 or 8 => WorklistIcons.Blueprint(typeId, copy: true),
            3 or 4 => WorklistIcons.Blueprint(typeId, copy: false),
            _      => WorklistIcons.Type(typeId),
        };
    }

    /// <summary>The owner's portrait, or its corporation's logo.</summary>
    private static string? OwnerPicture(GridRow row)
    {
        var id = Id(row, IndustryBrowserViewModel.ColOwnerId);
        if (id <= 0) return null;
        return row[IndustryBrowserViewModel.ColOwnerType] == "corporation"
            ? WorklistIcons.CorporationLogo(id) : WorklistIcons.Portrait(id);
    }

    private static void OpenProduct(GridRow row)
        => EntityNavigator.Instance.Item((int)Id(row, IndustryBrowserViewModel.ColProductTypeId));

    private static void OpenBlueprint(GridRow row)
        => EntityNavigator.Instance.Item((int)Id(row, IndustryBrowserViewModel.ColBlueprintTypeId));

    private static void OpenInstaller(GridRow row)
        => EntityNavigator.Instance.Entity(EntityKind.Pilot,
                                           Id(row, IndustryBrowserViewModel.ColInstallerId));

    /// <summary>Owner is a character or a corporation, and the row says which.</summary>
    private static void OpenOwner(GridRow row)
        => EntityNavigator.Instance.Entity(
            row[IndustryBrowserViewModel.ColOwnerType] == "corporation"
                ? EntityKind.PlayerCorp : EntityKind.Pilot,
            Id(row, IndustryBrowserViewModel.ColOwnerId));

    /// <summary>NPC station to the entity browser, player structure to its own tool — decided by
    /// whether SdeStations named it, which the query reports rather than this guessing.</summary>
    private static void OpenFacility(GridRow row)
    {
        var id = Id(row, IndustryBrowserViewModel.ColFacilityId);
        if (row[IndustryBrowserViewModel.ColFacilityIsStation] == "1")
            EntityNavigator.Instance.Entity(EntityKind.Station, id);
        else
            EntityNavigator.Instance.Structure(id);
    }

    private static void OpenSystem(GridRow row)
        => EntityNavigator.Instance.System((int)Id(row, IndustryBrowserViewModel.ColSolarSystemId));

    private static void OpenRegion(GridRow row)
        => EntityNavigator.Instance.Region((int)Id(row, IndustryBrowserViewModel.ColRegionId));

    // ── Detail panel links ────────────────────────────────────────────────────
    //
    // These controls are named and filled imperatively rather than bound, so the links are
    // attached once at startup and read the currently selected row when clicked. ViewModel
    // .SelectedRow is the same row UpdateDetailPanel was given, so there is nothing to cache.
    private void WireDetailLinks()
    {
        Link(DetailOwner,     OpenOwner);
        Link(DetailInstaller, OpenInstaller);
        Link(DetailFacility,  OpenFacility);
        Link(DetailSystem,    OpenSystem);
        Link(DetailRegion,    OpenRegion);
        Link(DetailBlueprint, OpenBlueprint);
        Link(DetailProduct,   OpenProduct);
        Link(BlueprintImage,  OpenBlueprint);
        Link(ProductImage,    OpenProduct);
        Link(FacilityImage,   OpenFacility);
    }

    /// <summary>Makes one detail control clickable. ⚠️ No Foreground change — the detail panel
    /// already colours these deliberately, and the cursor plus the hover underline carry the
    /// affordance, matching every other link in the app. An Image gets the cursor only, having
    /// no text to underline.</summary>
    private void Link(Control c, Action<GridRow> open)
    {
        c.Cursor = new Cursor(StandardCursorType.Hand);
        c.Tapped += (_, _) => { if (ViewModel?.SelectedRow is { } row) open(row); };

        if (c is TextBlock tb)
        {
            // ⚠️ A TextBlock with no Background is not hit-tested in Avalonia — the pointer goes
            // to the panel behind it — so every name in this detail panel was a link that never
            // fired. The pictures beside them worked, which is what made it look like the links
            // were finding nothing rather than never being asked. Transparent paints nothing and
            // makes the text a target.
            tb.Background = Brushes.Transparent;
            tb.PointerEntered += (_, _) => tb.TextDecorations = TextDecorations.Underline;
            tb.PointerExited  += (_, _) => tb.TextDecorations = null;
        }
        else
        {
            c.PointerEntered += (_, _) => c.Opacity = 0.75;
            c.PointerExited  += (_, _) => c.Opacity = 1.0;
        }
    }

    private ContextMenu BuildContextMenu()
    {
        var copy  = new MenuItem { Header = IndustryText.MenuCopy };
        copy.Click  += (_, _) => ExecuteCopy(includeHeaders: false);
        var copyH = new MenuItem { Header = IndustryText.MenuCopyWithHeaders };
        copyH.Click += (_, _) => ExecuteCopy(includeHeaders: true);
        return new ContextMenu { Items = { copy, copyH } };
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => ApplyFilters();
    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        ActivityPicker.SelectedIndex = 0;
        StatusPicker.SelectedIndex   = 1;
        OwnerPicker.SelectedIndex    = 0;
        FromDatePicker.SelectedDate  = null;
        ThruDatePicker.SelectedDate  = null;
        SearchBox.Text               = "";
        ApplyFilters();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyFilters();
    }

    private void ApplyFilters()
    {
        if (ViewModel is null) return;

        // Build from the picked date's Y/M/D as UTC midnight — the picker returns a Local-kind
        // DateTime, so pairing it directly with TimeSpan.Zero throws "UTC Offset does not match".
        static DateTimeOffset? AsUtcDate(DateTime? d) => d.HasValue
            ? new DateTimeOffset(d.Value.Year, d.Value.Month, d.Value.Day, 0, 0, 0, TimeSpan.Zero) : null;

        DateTimeOffset? from = AsUtcDate(FromDatePicker.SelectedDate);
        DateTimeOffset? thru = AsUtcDate(ThruDatePicker.SelectedDate);

        _ = ViewModel.ApplyFiltersAsync(
            (ActivityPicker.SelectedItem as Choice<string>)?.Value,
            (StatusPicker.SelectedItem   as Choice<string>)?.Value,
            SearchBox.Text?.Trim(),
            from, thru,
            (OwnerPicker.SelectedItem    as Choice<string>)?.Value);
        ClearSelection();
    }

    private void OnSorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        var col = e.Column.Tag as string ?? "";
        if (string.IsNullOrEmpty(col) || col == RowSelectorTag) return;

        _sortState.TryGetValue(JobsGrid, out var prev);
        bool desc = prev.Col == col && !prev.Desc;
        _sortState[JobsGrid] = (col, desc);

        var rows = (JobsGrid.ItemsSource as IEnumerable<GridRow>)?.ToList();
        if (rows is null || rows.Count == 0) return;

        ViewModel?.Sort(rows, col, desc);
        ClearSelection();

        foreach (var c in JobsGrid.Columns)
        {
            var tag = c.Tag as string ?? "";
            if (tag == RowSelectorTag) continue;
            var label = IndustryBrowserViewModel.ColumnLabel(tag);
            c.Header = tag == col ? $"{label} {(desc ? '▼' : '▲')}" : label;
        }
    }

    private void OnCellPointerPressed(object? sender, DataGridCellPointerPressedEventArgs e)
    {
        var props = e.PointerPressedEventArgs.GetCurrentPoint(null).Properties;
        if (!props.IsLeftButtonPressed) return;

        var row    = e.Row?.DataContext as GridRow;
        var colTag = e.Column?.Tag as string;
        if (row is null || colTag is null) return;

        if (ViewModel is not null) ViewModel.SelectedRow = row;

        bool shift = (e.PointerPressedEventArgs.KeyModifiers & KeyModifiers.Shift) != 0;
        _isDragging = true;

        if (colTag == RowSelectorTag)
        {
            var dataCols = DataCols();
            if (dataCols.Count == 0) return;
            if (shift && _anchorRow is not null)
            { _currentRow = row; _currentCol = dataCols[^1]; }
            else
            { _cellGrid = JobsGrid; _anchorRow = row; _anchorCol = dataCols[0]; _currentRow = row; _currentCol = dataCols[^1]; }
        }
        else
        {
            if (shift && _anchorRow is not null)
            { _currentRow = row; _currentCol = colTag; }
            else
            { _cellGrid = JobsGrid; _anchorRow = row; _anchorCol = colTag; _currentRow = row; _currentCol = colTag; }
        }
        RefreshSelection();
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging) return;
        if (!e.GetCurrentPoint(JobsGrid).Properties.IsLeftButtonPressed) { _isDragging = false; return; }

        var (row, col) = HitTestCell(e.GetPosition(JobsGrid));
        if (row is null || col is null || col == RowSelectorTag) return;
        _currentRow = row; _currentCol = col;
        RefreshSelection();
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e) => _isDragging = false;

    private (GridRow?, string?) HitTestCell(Point pos)
    {
        if (JobsGrid.InputHitTest(pos) is not Control hit) return (null, null);
        GridRow? row = null; string? col = null;
        Visual? cur = hit;
        while (cur is not null)
        {
            if (row is null && cur is Control ctrl && ctrl.DataContext is GridRow gr) row = gr;
            if (col is null && cur is SelectableCell sc) col = sc.ColName;
            if (row is not null && col is not null) break;
            cur = cur.GetVisualParent();
        }
        return (row, col);
    }

    private void ClearSelection()
    {
        _cellGrid = null; _anchorRow = null; _anchorCol = null;
        _currentRow = null; _currentCol = null; _isDragging = false;
        _selectionSvc.Clear();
    }

    private void RefreshSelection()
    {
        if (_anchorRow is null || _anchorCol is null) { _selectionSvc.Clear(); return; }
        var cols = DataCols();
        var rows = (JobsGrid.ItemsSource as IEnumerable<GridRow>)?.ToList();
        if (rows is null || cols.Count == 0) { _selectionSvc.Clear(); return; }

        int ac = cols.IndexOf(_anchorCol), ar = rows.IndexOf(_anchorRow);
        if (ac < 0 || ar < 0) { _selectionSvc.Clear(); return; }

        int cc = cols.IndexOf(_currentCol ?? _anchorCol); if (cc < 0) cc = ac;
        int cr = rows.IndexOf(_currentRow ?? _anchorRow); if (cr < 0) cr = ar;

        _selectionSvc.Set(JobsGrid, rows, cols,
            Math.Min(ar, cr), Math.Max(ar, cr),
            Math.Min(ac, cc), Math.Max(ac, cc));
    }

    private List<string> DataCols() =>
        JobsGrid.Columns
            .Select(c => c.Tag as string ?? "")
            .Where(t => t.Length > 0 && t != RowSelectorTag)
            .ToList();

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && (e.KeyModifiers & KeyModifiers.Control) != 0)
        { e.Handled = true; ExecuteCopy(includeHeaders: false); }
    }

    private void ExecuteCopy(bool includeHeaders)
    {
        if (_anchorRow is null || _anchorCol is null) return;
        var allCols = DataCols();
        if (allCols.Count == 0) return;
        var allRows = (JobsGrid.ItemsSource as IEnumerable<GridRow>)?.ToList();
        if (allRows is null) return;

        int ac = allCols.IndexOf(_anchorCol), cc = allCols.IndexOf(_currentCol ?? _anchorCol);
        int c0 = Math.Max(0, Math.Min(ac, cc)), c1 = Math.Max(0, Math.Max(ac, cc));
        var colRange = allCols.Skip(c0).Take(c1 - c0 + 1).ToList();

        int ar = allRows.IndexOf(_anchorRow), cr = allRows.IndexOf(_currentRow ?? _anchorRow);
        string text;
        if (ar < 0 || cr < 0)
        {
            text = _anchorRow[_anchorCol];
        }
        else
        {
            int r0 = Math.Min(ar, cr), r1 = Math.Max(ar, cr);
            var sb = new StringBuilder();
            if (includeHeaders) sb.AppendLine(string.Join("\t", colRange.Select(IndustryBrowserViewModel.ColumnLabel)));
            for (int r = r0; r <= r1; r++)
                sb.AppendLine(string.Join("\t", colRange.Select(c => allRows[r][c])));
            text = sb.ToString().TrimEnd();
        }

        _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
    }

    private void UpdateDetailPanel(GridRow? row)
    {
        if (_detailClockActive)
        {
            ClockService.Tick -= RefreshDetailTimeLeft;
            _detailClockActive = false;
        }

        if (row is null)
        {
            DetailOwnerType.Text      = "";
            DetailOwner.Text          = "";
            DetailInstaller.Text      = "";
            DetailStartDate.Text      = "";
            DetailEndDate.Text        = "";
            DetailCompletedBy.Text    = "";
            DetailActivity.Text       = "";
            DetailStatus.Text         = "";
            DetailRuns.Text           = "";
            DetailItemsProduced.Text   = "";
            DetailSuccessChance.Text   = "";
            DetailChancePanel.IsVisible = false;
            DetailOutputLevels.IsVisible = false;
            DetailBlueprint.Text      = "";
            DetailProduct.Text        = "";
            DetailFacility.Text       = "";
            DetailSystem.Text = DetailRegion.Text = DetailSecurity.Text = "";
            DetailLocSep1.IsVisible = DetailLocSep2.IsVisible = false;
            DetailME.Text             = "";
            DetailTE.Text             = "";
            DetailTimeLeft.Text       = "";
            DetailCost.Text           = "";
            DetailItemsProducedImg.Text = "";
            BlueprintImage.Source     = null;
            ProductImage.Source       = null;
            FacilityImage.Source      = null;
            return;
        }

        var ownerType = row["Owner Type"];
        DetailOwnerType.Text      = ownerType == "character" ? IndustryText.OwnerTypePlayer
                                  : ownerType == "corporation" ? IndustryText.OwnerTypeCorp : ownerType;
        DetailOwner.Text          = row["Owner"];
        DetailInstaller.Text      = row["Installer"];
        DetailStartDate.Text      = row["Start Date"];
        DetailEndDate.Text        = row["End Date"];
        DetailCompletedBy.Text    = row[IndustryBrowserViewModel.ColCompletedBy];
        DetailActivity.Text       = row["Activity"];
        DetailStatus.Text         = row[IndustryBrowserViewModel.ColStatusLabel];
        DetailRuns.Text           = row["Runs"];
        DetailItemsProduced.Text  = row["Items Produced"];
        var prob = row["Probability"];
        DetailSuccessChance.Text  = double.TryParse(prob, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var p)
            ? $"{Math.Round(p * 100.0, 1):0.0}%"
            : "";
        DetailChancePanel.IsVisible = DetailSuccessChance.Text.Length > 0;
        DetailItemsProducedImg.Text = row["Items Produced"] is { Length: > 0 } ip ? $"× {ip}" : "";
        ShowOutputLevels(row);
        DetailBlueprint.Text      = row["Blueprint"];
        DetailProduct.Text        = row["Product"];
        DetailFacility.Text       = row["Facility"];
        var sys = row["Solar System"]; var reg = row["Region"]; var sec = row["Security"];
        DetailSystem.Text   = sys;
        DetailRegion.Text   = reg;
        DetailSecurity.Text = sec;
        // A separator earns its place only when there is something on both sides of it.
        DetailLocSep1.IsVisible = sys.Length > 0 && (reg.Length > 0 || sec.Length > 0);
        DetailLocSep2.IsVisible = reg.Length > 0 && sec.Length > 0;
        DetailME.Text             = row[IndustryBrowserViewModel.ColME];
        DetailTE.Text             = row[IndustryBrowserViewModel.ColTE];
        DetailCost.Text           = row["Cost"] is { Length: > 0 } c ? $"{c} ISK" : "";

        RefreshDetailTimeLeft();
        var sl = row["Status"].ToLowerInvariant();
        if (sl is "active" or "paused")
        {
            ClockService.Tick  += RefreshDetailTimeLeft;
            _detailClockActive  = true;
        }

        _ = LoadDetailImagesAsync(row);
    }

    /// <summary>
    /// The levels and runs of the print a science job hands back.
    ///
    /// <para>⚠️ Research only while the job is open. Once delivered, the print's row already holds the
    /// result, so adding the runs again would count them twice. An invented copy is known by the
    /// job's own chance, delivered or not, and is left off when that fits no decryptor.</para>
    /// </summary>
    private void ShowOutputLevels(GridRow row)
    {
        DetailOutputLevels.IsVisible = false;

        _ = NumberText.TryParse(row[IndustryBrowserViewModel.ColActivityId], out long activity);
        _ = NumberText.TryParse(row["Runs"], out long runs);
        _ = NumberText.TryParse(row[IndustryBrowserViewModel.ColME], out long me);
        _ = NumberText.TryParse(row[IndustryBrowserViewModel.ColTE], out long te);

        if (activity == 8) { _ = ShowInventedPrintAsync(row); return; }
        if (activity is 3 or 4 && row["Status"].Equals("delivered", StringComparison.OrdinalIgnoreCase)) return;

        if (Services.Worklist.ResearchOutcome.Levels(activity, (int)me, (int)te, (int)runs) is not { } levels) return;

        DetailOutputME.Text = levels.Me.ToString();
        DetailOutputTE.Text = levels.Te.ToString();
        DetailOutputLevels.IsVisible = true;

        if (activity == 5 && NumberText.TryParse(row["Max Runs"], out long each) && each > 0)
            AddRunsEach(each);
    }

    private async Task ShowInventedPrintAsync(GridRow row)
    {
        var invented = ViewModel is { } vm ? await vm.InventedPrintAsync(row) : null;

        if (invented is null || ViewModel?.SelectedRow != row) return;

        DetailOutputME.Text = invented.Me.ToString();
        DetailOutputTE.Text = invented.Te.ToString();
        DetailOutputLevels.IsVisible = true;
        AddRunsEach(invented.Runs);
    }

    /// <summary>After the count of prints, since each one carries these runs.</summary>
    private void AddRunsEach(long runs) =>
        DetailItemsProducedImg.Text = string.Join("  ·  ",
            new[] { DetailItemsProducedImg.Text ?? "", string.Format(IndustryText.OutputRunsEach, runs) }.Where(s => s.Length > 0));

    private void RefreshDetailTimeLeft()
    {
        var row = ViewModel?.SelectedRow;
        if (row is null) { DetailTimeLeft.Text = ""; return; }
        DetailTimeLeft.Text = TimeRemainingHelper.Compute(row);
    }

    private async Task LoadDetailImagesAsync(GridRow row)
    {
        // The ids as the grid wrote them, in the interface's number format.
        _ = NumberText.TryParse(row[IndustryBrowserViewModel.ColBlueprintTypeId], out long bpTypeId);
        _ = NumberText.TryParse(row[IndustryBrowserViewModel.ColProductTypeId],   out long prodTypeId);
        _ = NumberText.TryParse(row[IndustryBrowserViewModel.ColFacilityTypeId],  out long facTypeId);

        _ = NumberText.TryParse(row[IndustryBrowserViewModel.ColActivityId], out long actId);
        // Copying (5) and invention (8) output a blueprint COPY (lighter "bpc" icon); research
        // (3/4) outputs the original blueprint; everything else is a normal item.
        var prodVariant = actId switch { 5 or 8 => "bpc", 3 or 4 => "bp", _ => "icon" };

        // The print the job was started with, an original or a copy.
        var bpVariant = row[IndustryBrowserViewModel.ColBlueprintIsCopy] == "1" ? "bpc" : "bp";

        var tasks = new[]
        {
            EveImageLoader.LoadTypeAsync(bpTypeId,  bpVariant),
            EveImageLoader.LoadTypeAsync(prodTypeId, prodVariant),
            EveImageLoader.LoadTypeAsync(facTypeId,  "render"),
        };
        var imgs = await Task.WhenAll(tasks);
        Bitmap? bpImg = imgs[0], prodImg = imgs[1], facImg = imgs[2];

        if (ViewModel?.SelectedRow != row) return;

        // A reaction's formula is no blueprint, though the image server draws it as one.
        if (actId is 9 or 11 && prodImg is not null) bpImg = ViewModels.FormulaPicture.Compose(prodImg);

        BlueprintImage.Source = bpImg;
        ProductImage.Source   = prodImg;
        FacilityImage.Source  = facImg;
    }
}
