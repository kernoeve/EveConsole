using System.Collections.ObjectModel;
using System.Globalization;
using ReactiveUI.Reactive;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "The token source is cancelled and replaced on every load and holds no unmanaged resources; disposing it when a copy's tab closes could make a late binding update throw.")]
public class AssetBrowserViewModel : ReactiveObject
{
    private readonly AssetList _assets;
    private readonly MarketDetailsService _market;
    private readonly AppErrorLogger _errors;
    private CancellationTokenSource _cts = new();
    private const int PageSize = 5000;
    private int _offset;
    private string? _sortColumn;
    private bool    _sortDescending;

    private readonly List<ColumnFilter> _activeFilters = [];

    /// <summary>Filters saved under a name, and the one in use.</summary>
    public SavedFiltersViewModel Saved { get; }

    // ── Scope: whose assets at all, before any filter ─────────────────────────
    //
    // Every filter row sits inside it: WHERE <scope> AND (<filters>). "Personal" is the user's
    // own characters and the corporations marked personal; "Everything" adds no clause at all.

    public sealed record ScopeOption(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    public static readonly IReadOnlyList<ScopeOption> AllScopes =
    [
        new("all",      AssetsText.ScopeEverything),
        new("personal", AssetsText.ScopePersonal),
    ];

    public IReadOnlyList<ScopeOption> ScopeOptions => AllScopes;

    // ── Group by: the Detailed View's rows under headings ────────────────────
    //
    // None is the grid as it always was, a page at a time. Any other grouping reads every matching
    // row at once — a group's count and totals are of all of it, not of the page loaded — and shows
    // the groups, each opening onto what is in it.

    public static readonly IReadOnlyList<Choice<AssetGroupBy>> GroupByOptions =
    [
        new(AssetGroupBy.None,     AssetsText.GroupByNone),
        new(AssetGroupBy.Owner,    AssetsText.GroupByOwner),
        new(AssetGroupBy.System,   AssetsText.GroupBySystem),
        new(AssetGroupBy.Station,  AssetsText.GroupByStation),
        new(AssetGroupBy.Location, AssetsText.GroupByLocation),
    ];

    public IReadOnlyList<Choice<AssetGroupBy>> GroupByChoices => GroupByOptions;

    private Choice<AssetGroupBy> _groupBy = GroupByOptions[0];

    /// <summary>The chosen grouping, remembered on this machine; a change reloads the grid.</summary>
    public Choice<AssetGroupBy> GroupBy
    {
        get => _groupBy;
        set
        {
            if (value is null || value.Value == _groupBy.Value) return;
            this.RaiseAndSetIfChanged(ref _groupBy, value);
            this.RaisePropertyChanged(nameof(IsGrouped));
            UiState.Set(UiState.AssetGroupBy, value.Value.ToString());
            _expanded.Clear();
            _cts.Cancel();
            _cts.Dispose();
            _cts = new CancellationTokenSource();
            _ = LoadAsync(_cts.Token);
        }
    }

    public bool IsGrouped => _groupBy.Value != AssetGroupBy.None;

    /// <summary>What the Detailed View shows: <see cref="Rows"/>, or the groups flattened.
    /// ⚠️ Replaced whole, never filled a row at a time: a grouped view can be tens of thousands of
    /// rows, and a bound collection raising a change per row freezes the UI.</summary>
    private IReadOnlyList<GridRow> _displayRows = [];
    public IReadOnlyList<GridRow> DisplayRows
    {
        get => _displayRows;
        private set => this.RaiseAndSetIfChanged(ref _displayRows, value);
    }

    private List<AssetGroupRow> _groups = [];

    // The groups open, by their path's key, so a sort or a filter keeps them open.
    private readonly HashSet<string> _expanded = [];

    public void ToggleGroup(AssetGroupRow group)
    {
        group.IsExpanded = !group.IsExpanded;
        if (group.IsExpanded) _expanded.Add(group.Key); else _expanded.Remove(group.Key);
        DisplayRows = AssetGroups.Flatten(_groups);
    }

    public void ExpandAll()   => SetAllExpanded(true);
    public void CollapseAll() => SetAllExpanded(false);

    private void SetAllExpanded(bool open)
    {
        _expanded.Clear();
        foreach (var g in AssetGroups.All(_groups))
        {
            g.IsExpanded = open;
            if (open) _expanded.Add(g.Key);
        }
        DisplayRows = AssetGroups.Flatten(_groups);
    }

    private ScopeOption _scope = AllScopes[1];

    /// <summary>The chosen scope, remembered on this machine; a change reloads every tab.</summary>
    public ScopeOption Scope
    {
        get => _scope;
        set
        {
            if (value is null || ReferenceEquals(value, _scope)) return;
            this.RaiseAndSetIfChanged(ref _scope, value);
            UiState.Set(UiState.AssetScope, value.Key);
            _cts.Cancel();
            _cts.Dispose();
            _cts = new CancellationTokenSource();
            _ = LoadAsync(_cts.Token);
        }
    }

    /// <summary>What the lists show: the scope, the filters within it, and the order.</summary>
    private AssetQuery Query => new(_scope.Key == "personal", [.. _activeFilters], _sortColumn, _sortDescending);

    public static readonly List<string> FilterableColumns =
    [
        "Owner Type", "Owner Name", "Type Name", "Group", "Category",
        "Quantity", "ME", "TE", "Runs", "Value Per Unit", "Value", "Build Cost", "Volume", "Total Volume", "ISK/m³",
        "Location Name", "Container", "Flag", "Solar System", "Region Name", "Security", "Location Type",
        "Is Singleton", "Is Blueprint Copy",
        "Owner Id", "Item Id", "Type Id", "Location Id",
    ];

    /// <summary>
    /// The columns read by magnitude, which are right-justified so their digits line up.
    ///
    /// <para>⚠️ Ids are in here too. They are numbers and they align like numbers; that they are
    /// labels rather than quantities does not make a ragged right edge easier to scan.</para>
    ///
    /// <para>⚠️ Security is NOT, despite being a number. It is one signed digit and a decimal
    /// beside a system name, read as a property of that name rather than compared down the column
    /// — and pushed to the right edge it separates from the thing it describes.</para>
    /// </summary>
    public static readonly HashSet<string> NumericColumns =
    [
        "Quantity", "Item Count", "ME", "TE", "Runs",
        "Value Per Unit", "Value", "Total Value", "Build Cost", "ISK/m³",
        "Volume", "Total Volume",
        "Owner Id", "Item Id", "Type Id", "Location Id", "Solar System Id", "Region Id",
        "Root Location Id",
    ];

    public static readonly HashSet<string> HiddenColumns =
    [
        "Owner Id", "Root Location Id",
        // Carried so the names above them can be links; never a column of their own.
        "Solar System Id", "Region Id", "Is Station",
        // Carried so the names above them can be shown in the interface language (ShowNames).
        "Group Id", "Category Id", "Container Type Ids",
    ];

    /// <summary>
    /// The words shown for each column, in the interface language.
    ///
    /// <para>⚠️ A column's NAME is its SQL alias and stays English in every language: the filters,
    /// the sort, the links, the alignment above and the agent's filters all go by it. Only what a
    /// header, the column picker or a copied header row shows is looked up here.</para>
    /// </summary>
    private static readonly Dictionary<string, string> ColumnLabels = new()
    {
        ["Item Id"]           = AssetsText.AssetColItemId,
        ["Type Id"]           = AssetsText.AssetColTypeId,
        ["Type Name"]         = AssetsText.AssetColTypeName,
        ["Group"]             = AssetsText.AssetColGroup,
        ["Category"]          = AssetsText.AssetColCategory,
        ["Quantity"]          = AssetsText.AssetColQuantity,
        ["ME"]                = AssetsText.AssetColMe,
        ["TE"]                = AssetsText.AssetColTe,
        ["Runs"]              = AssetsText.AssetColRuns,
        ["Owner Type"]        = AssetsText.AssetColOwnerType,
        ["Owner Name"]        = AssetsText.AssetColOwnerName,
        ["Owner Id"]          = AssetsText.AssetColOwnerId,
        ["Location Id"]       = AssetsText.AssetColLocationId,
        ["Location Name"]     = AssetsText.AssetColLocationName,
        ["Location Type"]     = AssetsText.AssetColLocationType,
        ["Root Location Id"]  = AssetsText.AssetColRootLocationId,
        ["Container"]         = AssetsText.ColContainer,
        ["Flag"]              = AssetsText.ColFlag,
        ["Solar System"]      = AssetsText.AssetColSolarSystem,
        ["Solar System Id"]   = AssetsText.AssetColSolarSystemId,
        ["Region Name"]       = AssetsText.AssetColRegionName,
        ["Region Id"]         = AssetsText.AssetColRegionId,
        ["Security"]          = AssetsText.AssetColSecurity,
        ["Is Station"]        = AssetsText.AssetColIsStation,
        ["Volume"]            = AssetsText.AssetColVolume,
        ["Total Volume"]      = AssetsText.AssetColTotalVolume,
        ["Value Per Unit"]    = AssetsText.AssetColValuePerUnit,
        ["Value"]             = AssetsText.ColValue,
        ["Total Value"]       = AssetsText.AssetColTotalValue,
        ["ISK/m³"]            = AssetsText.AssetColIskPerM3,
        ["Build Cost"]        = AssetsText.AssetColBuildCost,
        ["Item Count"]        = AssetsText.AssetColItemCount,
        ["Is Singleton"]      = AssetsText.AssetColIsSingleton,
        ["Is Blueprint Copy"] = AssetsText.AssetColIsBlueprintCopy,
        ["Since Poll"]        = AssetsText.AssetColSincePoll,
    };

    /// <summary>What a column is called on screen; a column with no label of its own shows its name.</summary>
    public static string ColumnLabel(string column) =>
        ColumnLabels.TryGetValue(column, out var label) ? label : column;

    /// <summary>The filter row's column picker: the alias as the value, its label as the words.</summary>
    public static readonly IReadOnlyList<Choice<string>> FilterableColumnChoices =
        FilterableColumns.Select(c => new Choice<string>(c, ColumnLabel(c))).ToList();

    public string? SortColumn    => _sortColumn;
    public bool    SortDescending => _sortDescending;

    // ── Reactive state ────────────────────────────────────────────────────────

    public ObservableCollection<GridRow> Rows { get; } = [];

    private List<string> _columns = [];
    public List<string> Columns
    {
        get => _columns;
        private set => this.RaiseAndSetIfChanged(ref _columns, value);
    }

    private string _statusText = CommonText.Loading;
    public string StatusText
    {
        get => _statusText;
        private set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    private bool _hasMore;
    public bool HasMore
    {
        get => _hasMore;
        private set => this.RaiseAndSetIfChanged(ref _hasMore, value);
    }

    // ── Aggregation tab data ───────────────────────────────────────────────────

    public ObservableCollection<GridRow> LocationRows { get; } = [];
    private List<string> _locationColumns = [];
    public List<string> LocationColumns
    {
        get => _locationColumns;
        private set => this.RaiseAndSetIfChanged(ref _locationColumns, value);
    }

    public ObservableCollection<GridRow> SystemRows { get; } = [];
    private List<string> _systemColumns = [];
    public List<string> SystemColumns
    {
        get => _systemColumns;
        private set => this.RaiseAndSetIfChanged(ref _systemColumns, value);
    }

    public ObservableCollection<GridRow> RegionRows { get; } = [];
    private List<string> _regionColumns = [];
    public List<string> RegionColumns
    {
        get => _regionColumns;
        private set => this.RaiseAndSetIfChanged(ref _regionColumns, value);
    }

    // Set by MainWindow to open an item in the Item Browser when the user right-clicks a row.
    public Action<int, string>? OpenInItemBrowser { get; set; }

    // ── Constructor ───────────────────────────────────────────────────────────

    public AssetBrowserViewModel(AssetList assets, SavedFilterStore savedFilters, AppErrorLogger errorLogger, MarketDetailsService market)
    {
        _assets = assets;
        _market = market;
        _errors = errorLogger;
        Saved   = new SavedFiltersViewModel(savedFilters, errorLogger, "assets", FilterableColumns, EsiExplorerViewModel.Operators);
        var remembered = UiState.Get(UiState.AssetScope);
        _scope = AllScopes.FirstOrDefault(s => s.Key == remembered) ?? AllScopes[1];
        var grouping = UiState.Get(UiState.AssetGroupBy);
        _groupBy = GroupByOptions.FirstOrDefault(g => g.Value.ToString() == grouping) ?? GroupByOptions[0];
        _displayRows = Rows;
        _ = LoadAsync(_cts.Token);   // a filter applied before it is in takes its place
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task ApplyFiltersAsync(
        IReadOnlyList<(string? Column, FilterOp? Op, string? Value)> filters)
    {
        _activeFilters.Clear();
        foreach (var (col, op, val) in filters)
        {
            if (!string.IsNullOrWhiteSpace(col) && op is not null && !string.IsNullOrWhiteSpace(val))
                _activeFilters.Add(new ColumnFilter(col, op, val));
        }
        Saved.Applied(_activeFilters);
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        await LoadAsync(_cts.Token);
    }

    public async Task ClearFiltersAsync()
    {
        _activeFilters.Clear();
        Saved.Cleared();
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        await LoadAsync(_cts.Token);
    }

    // Called by agent tools — applies simple "contains" filters without needing the View's
    // filter-row UI controls.  The column names must be values from FilterableColumns.
    public Task ApplyAgentFilterAsync(IReadOnlyList<(string Column, string Value)> filters)
    {
        var containsOp = EsiExplorerViewModel.Operators[0]; // "Contains" / LIKE
        return ApplyFiltersAsync(filters
            .Select(f => ((string?)f.Column, (FilterOp?)containsOp, (string?)f.Value))
            .ToList());
    }

    public async Task SortAsync(string column)
    {
        if (_sortColumn == column)
            _sortDescending = !_sortDescending;
        else
        {
            _sortColumn     = column;
            _sortDescending = false;
        }
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        await LoadAsync(_cts.Token);
    }

    public async Task LoadMoreAsync()
    {
        if (!HasMore) return;
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        try
        {
            await AppendPageAsync(ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await OnUi.InvokeAsync(() => StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    // ── Data loading ──────────────────────────────────────────────────────────

    private async Task LoadAsync(CancellationToken ct = default)
    {
        _offset = 0;

        await OnUi.InvokeAsync(() =>
        {
            Rows.Clear();
            _leaves     = [];
            _groups     = [];
            DisplayRows = Rows;
            Columns    = [];
            HasMore    = false;
            StatusText = CommonText.Loading;
            LocationRows.Clear(); LocationColumns = [];
            SystemRows.Clear();   SystemColumns   = [];
            RegionRows.Clear();   RegionColumns   = [];
        });

        try
        {
            // The names in the interface language, before any row is built (ShowNames): at once
            // in English, and otherwise a wait for the one background load, the first time.
            await SdeNames.EnsureLoadedAsync(ct);

            if (IsGrouped) await LoadGroupedAsync(_groupBy.Value, ct);
            else           await AppendPageAsync(ct);
            await LoadTotalsAsync(ct);
            await OnUi.InvokeAsync(() => { if (!ct.IsCancellationRequested) { ShowHeadline(); PickAgain(); } });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await OnUi.InvokeAsync(() => StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    private async Task LoadTotalsAsync(CancellationToken ct)
    {
        await LoadTotalsAsync(AssetTotals.Location, LocationRows, cols => LocationColumns = cols, ct);
        await LoadTotalsAsync(AssetTotals.System,   SystemRows,   cols => SystemColumns   = cols, ct);
        await LoadTotalsAsync(AssetTotals.Region,   RegionRows,   cols => RegionColumns   = cols, ct);
    }

    private async Task LoadTotalsAsync(AssetTotals by, ObservableCollection<GridRow> collection, Action<List<string>> setColumns, CancellationToken ct)
    {
        var (columns, rows) = await _assets.TotalsAsync(Query, by, ct);
        await OnUi.InvokeAsync(() =>
        {
            collection.Clear();
            foreach (var r in rows) collection.Add(new GridRow(r));
            setColumns(columns);
        });
    }

    /// <summary>
    /// Every matching row, under its groups. The rows are read and named exactly as a page is; the
    /// grouping, the counts and the totals are then worked out here.
    /// </summary>
    private async Task LoadGroupedAsync(AssetGroupBy by, CancellationToken ct)
    {
        var (columns, rows) = await _assets.AllAsync(Query, ct);
        var leaves = rows.Select(r => new AssetLeaf(new GridRow(r.Shown), r.ItemId, r.OwnerId, r.OwnerType, r.RootId, r.SystemId,
                                                    r.Flag, r.Quantity, r.Value, r.Volume)).ToList();

        // The Location grouping walks each item up through what holds it, as far as that goes.
        Func<AssetLeaf, List<(string Key, string Label)>>? containers = null;
        if (by == AssetGroupBy.Location)
        {
            containers = await ContainerPathsAsync(ct);
            // An office is what holds the divisions, no level of its own (see ContainerPath), so nothing to list beside them.
            leaves.RemoveAll(l => l.Flag == AssetGroups.OfficeFlag);
        }

        static (string, string) Owner(AssetLeaf l) => ($"o{l.OwnerType}{l.OwnerId}", l.Row["Owner Name"]);
        // A place the app could not name is told apart by its id: several of them read as one
        // "<Unknown Structure>" over and over.
        static (string, string) Place(AssetLeaf l)
        {
            var name = l.Row["Location Name"];
            return ($"l{l.RootId}",
                    name == AssetsText.LocUnknownStation || name == AssetsText.LocUnknownStructure
                 || name == AssetsText.LocUnknownSystem  || name == AssetsText.LocUnresolved
                        ? string.Format(AssetsText.GroupPlaceWithId, name, l.RootId)
                        : name);
        }
        static (string, string) System(AssetLeaf l)
        {
            var name   = l.Row["Solar System"];
            var region = l.Row["Region Name"];
            return ($"s{l.SystemId}",
                    name.Length == 0 ? AssetsText.LocUnknownSystem
                  : region.Length == 0 ? name : string.Format(AssetsText.GroupSystemInRegion, name, region));
        }

        List<(string Key, string Label)> PathOf(AssetLeaf l) => by switch
        {
            AssetGroupBy.Owner   => [Owner(l)],
            AssetGroupBy.System  => [System(l)],
            AssetGroupBy.Station => [Place(l)],
            // A running job's blueprint and what it makes are in no hangar until it is delivered.
            _ when l.Flag == AssetText.IndustryJobFlag => [Place(l), Owner(l), ("jobs", AssetsText.GroupIndustryJobs)],
            _                    => [Place(l), Owner(l), .. containers!(l)],
        };

        var groups = AssetGroups.Build(leaves, PathOf, _expanded);
        var shown  = AssetGroups.Flatten(groups);

        await OnUi.InvokeAsync(() =>
        {
            _stacks     = leaves.Count;
            _leaves     = [.. leaves.Select(l => l.Row)];
            _groups     = groups;
            Columns     = columns;
            DisplayRows = shown;
            HasMore     = false;
            StatusText  = leaves.Count == 0 ? AssetsText.StatusNoAssets
                        : Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.StatusAssetsTotalOther), leaves.Count);
        });
    }

    /// <summary>
    /// Each item's containers, below the station and the owner (AssetGroups.ContainerPath): the
    /// asset table as a parent map, the corporations' division names and the container types' names.
    /// </summary>
    private async Task<Func<AssetLeaf, List<(string Key, string Label)>>> ContainerPathsAsync(CancellationToken ct)
    {
        var (assets, names, divisions) = await _assets.ContainersAsync(ct);

        string TypeName(int typeId) =>
            SdeNames.Type(typeId, names.GetValueOrDefault(typeId, string.Format(AssetsText.GroupTypeWithId, typeId)));

        string DivisionName(long corp, string flag) =>
            flag == "CorpDeliveries" ? AssetsText.GroupDeliveries
          : divisions.TryGetValue((corp, flag), out var name) ? name
          : string.Format(AssetsText.DivisionNumbered, flag[^1] - '0');

        return leaf => AssetGroups.ContainerPath(leaf.ItemId, leaf.OwnerId, leaf.RootId, leaf.Flag,
                                                 assets, TypeName, DivisionName);
    }

    private async Task AppendPageAsync(CancellationToken ct)
    {
        var page  = await _assets.PageAsync(Query, _offset, PageSize, ct);
        var total = page.Total;

        var newColumns = _offset == 0 ? page.Columns : null;
        var newRows    = page.Rows.Select(r => new GridRow(r)).ToList();
        if (_offset == 0) _asOfText = await AsOfTextAsync(ct);

        _offset += newRows.Count;
        var loadedCount = _offset;
        var asOf        = _asOfText;

        await OnUi.InvokeAsync(() =>
        {
            _stacks = total;
            foreach (var r in newRows)
                Rows.Add(r);

            if (newColumns is not null)
                Columns = newColumns;

            HasMore    = loadedCount < total;
            var shown  = total == 0         ? AssetsText.StatusNoAssets
                : loadedCount < total ? Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.StatusShowingAssetsOther), total, loadedCount)
                                      : Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.StatusAssetsTotalOther), total);
            StatusText = asOf.Length == 0 ? shown : $"{shown}  ·  {asOf}";
        });
    }

    // ── What the list comes to ────────────────────────────────────────────────

    private long _stacks;

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What everything the scope and the filters let through is worth, and the room it takes.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private void ShowHeadline()
    {
        if (_stacks == 0) { Headline = []; return; }
        // Added up from the regions' totals: read once, for that tab.
        double Sum(string column) => RegionRows.Sum(r => NumberText.TryParse(r[column], out double v) ? v : 0);
        Headline =
        [
            new(AssetsText.AssetColTotalValue,  IskText.Short(Sum("Total Value"))),
            new(AssetsText.AssetColTotalVolume, $"{InvItemRow.FormatVolume(Sum("Total Volume"))} m³"),
            new(AssetsText.AssetsHeadStacks,    $"{_stacks:N0}"),
            new(AssetsText.AssetsHeadPlaces,    $"{LocationRows.Count:N0}"),
        ];
    }

    // ── The stack picked, beside the table ────────────────────────────────────

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the stack picked, and where else the item is; null for none.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }
    private GridRow? _picked;
    private RowDetailGroup? _where;
    private List<GridRow> _leaves = [];   // every stack, when they are under groups

    private static bool Same(GridRow a, GridRow b) => a["Item Id"] == b["Item Id"] && a["Owner Id"] == b["Owner Id"] && a["Flag"] == b["Flag"];

    /// <summary>Shows the stack beside the table; null closes the panel.</summary>
    public void Pick(GridRow? row)
    {
        if (row is null || !int.TryParse(row["Type Id"], NumberStyles.Any, CultureInfo.CurrentCulture, out var typeId) || typeId <= 0) { _picked = null; Details = null; return; }
        if (_picked is { } before && Details is not null && Same(before, row)) return;
        _picked = row;
        _where  = null;
        Details = new(typeId, row["Type Name"], () => Pick(null)) { Under = string.Join(" · ", new[] { row["Group"], row["Category"] }.Where(s => s.Length > 0)), Groups = GroupsOf(row) };
        _ = ReadDetailsAsync(Details, typeId);
    }

    /// <summary>The list has been read again: the same stack's new figures, or no panel once it is gone.</summary>
    private void PickAgain()
    {
        if (_picked is not { } was || Details is not { } details) return;
        // Not among the rows read so far is not gone, while there are more to read.
        var now = (IsGrouped ? _leaves : (IEnumerable<GridRow>)Rows).FirstOrDefault(r => Same(r, was));
        if (now is null) { if (!HasMore) Pick(null); return; }
        _picked = now;
        details.Groups = GroupsOf(now);
        _ = ReadDetailsAsync(details, details.TypeId);
    }

    private List<RowDetailGroup> GroupsOf(GridRow r)
    {
        List<RowDetailLine> lines = [];
        void Line(string column, string unit = "") { if (r[column] is { Length: > 0 } value) lines.Add(new(ColumnLabel(column), value + unit)); }
        Line("Quantity");
        Line("ME"); Line("TE"); Line("Runs");
        Line("Value Per Unit");
        if (r["Build Cost"] is { Length: > 0 } cost) lines.Add(new(AssetsText.AssetsDetailBuildEach, cost));   // the column is of one, too
        Line("Value");
        Line("Total Volume", " m³");
        lines.Add(new(ColumnLabel("Owner Name"), r["Owner Name"]) { Open = () => OpenOwner(r) });
        lines.Add(new(ColumnLabel("Location Name"), r["Location Name"]) { Open = () => OpenLocation(r) });
        Line("Container");
        if (r["Solar System"].Length > 0) lines.Add(new(ColumnLabel("Solar System"), r["Solar System"]) { Open = () => OpenSystem(r) });
        List<RowDetailGroup> groups = [new(AssetsText.AssetsDetailStack, lines)];
        if (_where is not null) groups.Add(_where);
        return groups;
    }

    /// <summary>As many places as the panel names.</summary>
    private const int PlacesShown = 8;

    private async Task ReadDetailsAsync(RowDetailsViewModel details, int typeId)
    {
        try
        {
            var personal = _scope.Key == "personal";
            var (stacks, prices) = await Task.Run(async () => (_assets.OfType(typeId, personal), await _market.PricesInScopeAsync("Everywhere", null, typeId, RowDetailsViewModel.ChartDays)));
            if (!ReferenceEquals(Details, details) || _picked is not { } row) return;

            var places = stacks.GroupBy(s => s.LocationId)
                .Select(g => (Name: AssetText.LocationLabel(SdeNames.Location(g.Key, g.First().Location)), Units: g.Sum(s => s.Quantity), Value: g.Sum(s => s.Value)))
                .OrderByDescending(p => p.Units).ToList();
            List<RowDetailLine> lines = [new(AssetsText.AssetsDetailInAll, $"{places.Sum(p => p.Units):N0}"), .. places.Take(PlacesShown).Select(p => new RowDetailLine(p.Name, $"{p.Units:N0}"))];
            if (places.Count > PlacesShown) lines.Add(new(string.Format(AssetsText.AssetsDetailMorePlaces, places.Count - PlacesShown), $"{places.Skip(PlacesShown).Sum(p => p.Units):N0}"));
            _where = new(AssetsText.InvDetailWhere, lines);
            details.Groups = GroupsOf(row);
            if (prices is not null) details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errors.Log(nameof(AssetBrowserViewModel), nameof(ReadDetailsAsync), ex); }
    }

    // ── Row links ─────────────────────────────────────────────────────────────
    //
    // A GridRow is a string dictionary, so ids arrive as text. Every hidden id column is
    // COALESCEd to 0 rather than left null, so a missing one parses to zero and EntityNavigator
    // ignores it. ⚠️ A column absent from this grid also reads as "" — the aggregate tabs have no
    // Type Name or Owner Name — which parses to zero for the same reason and does nothing.
    private static long Id(GridRow row, string col) =>
        long.TryParse(row[col], out var v) ? v : 0;

    public static void OpenType(GridRow row)
        => EntityNavigator.Instance.Item((int)Id(row, "Type Id"));

    /// <summary>Owner is a character or a corporation, and the row says which.</summary>
    public static void OpenOwner(GridRow row)
        => EntityNavigator.Instance.Entity(
            row["Owner Type"] == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot,
            Id(row, "Owner Id"));

    /// <summary>NPC station to the entity browser, player structure to its own tool. The query
    /// reports which from RootLocationType rather than this guessing at the id.</summary>
    public static void OpenLocation(GridRow row)
    {
        // The detail grid names the column "Location Id"; the By Location tab aliases
        // "Root Location Id" to the same name, so one lookup serves both.
        var id = Id(row, "Location Id");
        if (row["Is Station"] == "1") EntityNavigator.Instance.Entity(EntityKind.Station, id);
        else                          EntityNavigator.Instance.Structure(id);
    }

    public static void OpenSystem(GridRow row)
        => EntityNavigator.Instance.System((int)Id(row, "Solar System Id"));

    public static void OpenRegion(GridRow row)
        => EntityNavigator.Instance.Region((int)Id(row, "Region Id"));

    private string _asOfText = "";

    /// <summary>
    /// When the asset lists were current — ESI's own time for the copies the polls fetched, the
    /// oldest and newest of them — and how many rows have been written since by what happened in
    /// the game (AssetActivity). Empty before any poll has recorded one.
    /// </summary>
    private async Task<string> AsOfTextAsync(CancellationToken ct)
    {
        try
        {
            if (await _assets.AsOfAsync(ct) is not var (oldest, newest, written)) return "";

            string Time(DateTimeOffset t) => t.ToLocalTime().ToString(
                t.ToLocalTime().Date == AppClock.LocalToday ? "t" : "g", CultureInfo.CurrentCulture);
            var asOf = oldest == newest || Time(oldest) == Time(newest)
                ? string.Format(AssetsText.StatusAsOf, Time(oldest))
                : string.Format(AssetsText.StatusAsOfRange, Time(oldest), Time(newest));
            return written == 0 ? asOf
                : asOf + "  ·  " + Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.StatusSincePollOther), written);
        }
        catch (OperationCanceledException) { throw; }
        catch { return ""; }   // a database without the table yet: nothing to say
    }
}
