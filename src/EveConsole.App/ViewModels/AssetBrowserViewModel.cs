using System.Data.Common;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;
using ReactiveUI;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "The token source is cancelled and replaced on every load and holds no unmanaged resources; disposing it when a copy's tab closes could make a late binding update throw.")]
public class AssetBrowserViewModel : ReactiveObject
{
    private readonly string _connectionString;
    private CancellationTokenSource _cts = new();
    private const int PageSize = 5000;
    private int _offset;
    private string? _sortColumn;
    private bool    _sortDescending;

    private record ActiveFilter(string Column, FilterOp Op, string Value);
    private readonly List<ActiveFilter> _activeFilters = [];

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

    /// <summary>The scope as SQL over the Base columns, or "" for everything.</summary>
    private string ScopeClause() => _scope.Key == "personal" ? PersonalScopeClause : "";

    /// <summary>
    /// "Characters and personal corps" as a condition over the Base columns — the user's own
    /// characters, and the corporations marked personal. Shared with the Item Browser's Assets tab,
    /// which filters the same rows to one type.
    ///
    /// <para>⚠️ IsPersonal stands on its own: INTEGER on SQLite, BOOLEAN on PostgreSQL, and "= 1"
    /// fails on the latter.</para>
    /// </summary>
    internal const string PersonalScopeClause =
        """("Owner Type" = 'character' OR ("Owner Type" = 'corporation' AND "Owner Id" IN (SELECT "Id" FROM "Corporations" WHERE "IsPersonal")))""";

    public static readonly List<string> FilterableColumns =
    [
        "Owner Type", "Owner Name", "Type Name", "Group", "Category",
        "Quantity", "Value Per Unit", "Value", "Build Cost", "Volume", "Total Volume", "ISK/m³",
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
        "Quantity", "Item Count",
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

    public AssetBrowserViewModel(string connectionString)
    {
        _connectionString = connectionString;
        var remembered = UiState.Get(UiState.AssetScope);
        _scope = AllScopes.FirstOrDefault(s => s.Key == remembered) ?? AllScopes[1];
        var grouping = UiState.Get(UiState.AssetGroupBy);
        _groupBy = GroupByOptions.FirstOrDefault(g => g.Value.ToString() == grouping) ?? GroupByOptions[0];
        _displayRows = Rows;
        _ = LoadAsync(CancellationToken.None);
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task ApplyFiltersAsync(
        IReadOnlyList<(string? Column, FilterOp? Op, string? Value)> filters)
    {
        _activeFilters.Clear();
        foreach (var (col, op, val) in filters)
        {
            if (!string.IsNullOrWhiteSpace(col) && op is not null && !string.IsNullOrWhiteSpace(val))
                _activeFilters.Add(new ActiveFilter(col, op, val));
        }
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        await LoadAsync(_cts.Token);
    }

    public async Task ClearFiltersAsync()
    {
        _activeFilters.Clear();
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
            await using var conn = AppDb.Connect();
            await conn.OpenAsync(ct);
            await AppendPageAsync(conn, await CountAsync(conn, ct), ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    // ── Data loading ──────────────────────────────────────────────────────────

    private async Task LoadAsync(CancellationToken ct = default)
    {
        _offset = 0;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Rows.Clear();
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

            await using var conn = AppDb.Connect();
            await conn.OpenAsync(ct);
            if (IsGrouped) await LoadGroupedAsync(conn, _groupBy.Value, ct);
            else           await AppendPageAsync(conn, await CountAsync(conn, ct), ct);
            await LoadAggregationAsync(conn, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    private async Task LoadAggregationAsync(DbConnection conn, CancellationToken ct)
    {
        var where = BuildWhere();
        await LoadAggTabAsync(conn, QueryPrefix + LocationAggSql(where), LocationRows,
            cols => LocationColumns = cols, ct);
        await LoadAggTabAsync(conn, QueryPrefix + SystemAggSql(where),   SystemRows,
            cols => SystemColumns   = cols, ct);
        await LoadAggTabAsync(conn, QueryPrefix + RegionAggSql(where),   RegionRows,
            cols => RegionColumns   = cols, ct);
    }

    private async Task LoadAggTabAsync(
        DbConnection conn, string sql,
        ObservableCollection<GridRow> collection,
        Action<List<string>> setColumns,
        CancellationToken ct)
    {
        using var cmd = conn.Command(sql);
        AddFilterParams(cmd);

        using var reader = await cmd.ExecuteReaderAsync(ct);
        var colNames = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var rows = new List<GridRow>();
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, string>(reader.FieldCount);
            for (int i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? "" : FormatValue(reader.GetName(i), reader.GetValue(i));
            ShowNames(row);
            rows.Add(new GridRow(row));
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            collection.Clear();
            foreach (var r in rows) collection.Add(r);
            setColumns(colNames);
        });
    }

    private async Task<int> CountAsync(DbConnection conn, CancellationToken ct)
    {
        using var cmd = conn.Command($"{QueryPrefix} SELECT COUNT(*) FROM Base {BuildWhere()}");
        AddFilterParams(cmd);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct) ?? 0);
    }

    /// <summary>
    /// Every matching row, under its groups. The rows are read and named exactly as a page is; the
    /// grouping, the counts and the totals are then worked out here.
    /// </summary>
    private async Task LoadGroupedAsync(DbConnection conn, AssetGroupBy by, CancellationToken ct)
    {
        var order = _sortColumn is not null
            ? $"ORDER BY \"{_sortColumn}\" {(_sortDescending ? "DESC" : "ASC")}"
            : "ORDER BY \"Owner Name\", \"Type Name\"";

        var leaves  = new List<AssetLeaf>();
        List<string> columns;
        using (var cmd = conn.Command($"{QueryPrefix} SELECT * FROM Base {BuildWhere()} {order}"))
        {
            AddFilterParams(cmd);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var at = columns.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i);

            long   Long(string c)   => at.TryGetValue(c, out var i) && !reader.IsDBNull(i) ? Convert.ToInt64(reader.GetValue(i), CultureInfo.InvariantCulture) : 0;
            string Text(string c)   => at.TryGetValue(c, out var i) && !reader.IsDBNull(i) ? Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "" : "";
            double Number(string c) => at.TryGetValue(c, out var i) && !reader.IsDBNull(i) ? RawNumber(reader.GetValue(i)) : 0;

            while (await reader.ReadAsync(ct))
            {
                var row = new Dictionary<string, string>(reader.FieldCount);
                for (int i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? "" : FormatValue(reader.GetName(i), reader.GetValue(i));
                ShowNames(row);
                leaves.Add(new AssetLeaf(new GridRow(row),
                    Long("Item Id"), Long("Owner Id"), Text("Owner Type"), Long("Root Location Id"), Long("Solar System Id"),
                    Text("Flag"), Number("Quantity"), Number("Value"), Number("Total Volume")));
            }
        }

        // The Location grouping walks each item up through what holds it, as far as that goes.
        Func<AssetLeaf, List<(string Key, string Label)>>? containers = null;
        if (by == AssetGroupBy.Location)
            containers = await ContainerPathsAsync(conn, ct);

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
            _                    => [Place(l), Owner(l), .. containers!(l)],
        };

        var groups = AssetGroups.Build(leaves, PathOf, _expanded);
        var shown  = AssetGroups.Flatten(groups);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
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
    private static async Task<Func<AssetLeaf, List<(string Key, string Label)>>> ContainerPathsAsync(
        DbConnection conn, CancellationToken ct)
    {
        var assets = new Dictionary<(long ItemId, long OwnerId), AssetNode>();
        using (var cmd = conn.Command("""SELECT "ItemId", "OwnerId", "TypeId", "LocationId", "LocationFlag" FROM "EsiAssets" """))
        using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                assets[(r.GetInt64(0), r.GetInt64(1))] = new AssetNode(r.GetInt64(0), r.GetInt32(2), r.GetInt64(3), r.IsDBNull(4) ? "" : r.GetString(4));

        var divisions = new Dictionary<(long Corp, string Flag), string>();
        using (var cmd = conn.Command("""SELECT "CorporationId", "Division", "Name" FROM "EsiCorpDivisions" WHERE "DivisionType" = 'hangar'"""))
        using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                if (!r.IsDBNull(2) && r.GetString(2).Length > 0)
                    divisions[(r.GetInt64(0), "CorpSAG" + Convert.ToInt32(r.GetValue(1), CultureInfo.InvariantCulture))] = r.GetString(2);

        var names   = new Dictionary<int, string>();
        using (var cmd = conn.Command($"""SELECT "TypeId", "Name" FROM "SdeTypes" WHERE "TypeId" IN (SELECT DISTINCT "TypeId" FROM "EsiAssets")"""))
        using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                names[r.GetInt32(0)] = r.GetString(1);

        string TypeName(int typeId) =>
            SdeNames.Type(typeId, names.GetValueOrDefault(typeId, string.Format(AssetsText.GroupTypeWithId, typeId)));

        string DivisionName(long corp, string flag) =>
            flag == "CorpDeliveries" ? AssetsText.GroupDeliveries
          : divisions.TryGetValue((corp, flag), out var name) ? name
          : string.Format(AssetsText.DivisionNumbered, flag[^1] - '0');

        return leaf => AssetGroups.ContainerPath(leaf.ItemId, leaf.OwnerId, leaf.RootId, leaf.Flag,
                                                 assets, TypeName, DivisionName);
    }

    /// <summary>A number as the reader gives it: double, decimal (Build Cost), or text on SQLite.</summary>
    private static double RawNumber(object value) => value switch
    {
        double d  => d,
        decimal m => (double)m,
        string s  => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : 0,
        _         => Convert.ToDouble(value, CultureInfo.InvariantCulture),
    };

    private async Task AppendPageAsync(DbConnection conn, int total, CancellationToken ct)
    {
        var where = BuildWhere();
        var order = _sortColumn is not null
            ? $"ORDER BY \"{_sortColumn}\" {(_sortDescending ? "DESC" : "ASC")}"
            : "ORDER BY \"Owner Name\", \"Type Name\"";

        using var cmd = conn.Command($"""
            {QueryPrefix}
            SELECT * FROM Base {where} {order}
            LIMIT {PageSize} OFFSET {_offset}
            """);
        AddFilterParams(cmd);

        using var reader = await cmd.ExecuteReaderAsync(ct);

        List<string>? newColumns = null;
        if (_offset == 0)
            newColumns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();

        var newRows = new List<GridRow>();
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, string>(reader.FieldCount);
            for (int i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? "" : FormatValue(reader.GetName(i), reader.GetValue(i));
            ShowNames(row);
            newRows.Add(new GridRow(row));
        }

        await reader.CloseAsync();
        if (_offset == 0) _asOfText = await AsOfTextAsync(conn, ct);

        _offset += newRows.Count;
        var loadedCount = _offset;
        var asOf        = _asOfText;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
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

    private string _asOfText = "";

    /// <summary>
    /// When the asset lists were current — ESI's own time for the copies the polls fetched, the
    /// oldest and newest of them — and how many rows have been written since by what happened in
    /// the game (AssetActivity). Empty before any poll has recorded one.
    /// </summary>
    private static async Task<string> AsOfTextAsync(DbConnection conn, CancellationToken ct)
    {
        try
        {
            DateTimeOffset? oldest = null, newest = null;
            using (var cmd = conn.Command("""SELECT "AsOf" FROM "AssetSnapshots" WHERE "Kind" = 'assets'"""))
            using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                {
                    if (r.IsDBNull(0)) continue;
                    // ⚠️ TEXT on SQLite, a timestamp on PostgreSQL; read in memory either way.
                    var at = r.GetValue(0) switch
                    {
                        DateTimeOffset o => o,
                        DateTime d       => new DateTimeOffset(DateTime.SpecifyKind(d, d.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : d.Kind)),
                        var v            => DateTimeOffset.Parse(Convert.ToString(v, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
                    };
                    if (oldest is null || at < oldest) oldest = at;
                    if (newest is null || at > newest) newest = at;
                }
            if (oldest is null) return "";

            long written;
            using (var cmd = conn.Command("""SELECT COUNT(*) FROM "EsiAssets" WHERE "Pending" IS NOT NULL"""))
                written = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct) ?? 0);

            string Time(DateTimeOffset t) => t.ToLocalTime().ToString(
                t.ToLocalTime().Date == AppClock.LocalToday ? "t" : "g", CultureInfo.CurrentCulture);
            var asOf = oldest == newest || Time(oldest.Value) == Time(newest!.Value)
                ? string.Format(AssetsText.StatusAsOf, Time(oldest.Value))
                : string.Format(AssetsText.StatusAsOfRange, Time(oldest.Value), Time(newest!.Value));
            return written == 0 ? asOf
                : asOf + "  ·  " + Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.StatusSincePollOther), written);
        }
        catch (OperationCanceledException) { throw; }
        catch { return ""; }   // a database without the table yet: nothing to say
    }

    // ── Markers: what Base writes where it has no name of its own to give ────────
    //
    // ⚠️ Values, not text to show. The query writes them the same in every language, so its
    // sorting, its grouping (By Location groups on the location's name) and the filters behave the
    // same whatever the interface language. They become labels only where rows are read —
    // FormatValue for these grids, ItemAssetRowVm for the Item Browser's Assets tab — and in
    // English each label reads exactly as its marker does.

    internal const string UnknownStationMarker     = "<Unknown Station>";
    internal const string UnknownSystemMarker      = "<Unknown System>";
    internal const string UnknownStructureMarker   = "<Unknown Structure>";
    internal const string UnresolvedLocationMarker = "<Unresolved - Please Refresh>";

    /// <summary>The Flag of a row in a running industry job — the blueprint, or the product not
    /// delivered yet — rather than in a hangar.</summary>
    internal const string IndustryJobFlag = "Industry Job";

    /// <summary>A corporation hangar division the corporation has not named: this, then the
    /// division's number (1–7), as one step of the Container path.</summary>
    private const string UnnamedDivisionMarker = "Division ";

    /// <summary>⚠️ How Base joins the steps of the Container path, as its SQL writes it.</summary>
    private const string ContainerSeparator = " > ";

    /// <summary>A Location Name as shown: a marker as its label, a real name as it is.</summary>
    internal static string LocationLabel(string value) => value switch
    {
        UnknownStationMarker     => AssetsText.LocUnknownStation,
        UnknownSystemMarker      => AssetsText.LocUnknownSystem,
        UnknownStructureMarker   => AssetsText.LocUnknownStructure,
        UnresolvedLocationMarker => AssetsText.LocUnresolved,
        _                        => value,
    };

    /// <summary>A Flag as shown: the job marker as its label, the game's own flags as they are.</summary>
    internal static string FlagLabel(string value) =>
        value == IndustryJobFlag ? AssetsText.FlagIndustryJob : value;

    /// <summary>A Container path as shown: each unnamed division in it as its label, every other
    /// step as the query gave it.</summary>
    internal static string ContainerLabel(string value)
    {
        if (!value.Contains(UnnamedDivisionMarker, StringComparison.Ordinal)) return value;

        var steps = value.Split(ContainerSeparator);
        for (var i = 0; i < steps.Length; i++)
            if (steps[i].StartsWith(UnnamedDivisionMarker, StringComparison.Ordinal)
                && int.TryParse(steps[i].AsSpan(UnnamedDivisionMarker.Length),
                                System.Globalization.NumberStyles.None,
                                System.Globalization.CultureInfo.InvariantCulture, out var division)
                && division is >= 1 and <= 7)
                steps[i] = string.Format(AssetsText.DivisionNumbered, division);
        return string.Join(ContainerSeparator, steps);
    }

    // ── SDE names: shown in the interface language ───────────────────────────────
    //
    // ⚠️ Display only, like the markers above. Base writes every name in English, and the filters,
    // the sort and the aggregate tabs' grouping all run on that; a row's names are put into the
    // interface language only as it is read, by the ids the row carries beside them.

    /// <summary>The names in one row, as shown: types, groups, categories, systems and regions, NPC
    /// stations, and the container types on the Container path.</summary>
    private static void ShowNames(Dictionary<string, string> row)
    {
        Show(row, "Type Name",    "Type Id",         SdeNames.Type);
        Show(row, "Group",        "Group Id",        SdeNames.Group);
        Show(row, "Category",     "Category Id",     SdeNames.Category);
        Show(row, "Solar System", "Solar System Id", SdeNames.SolarSystem);
        Show(row, "Region Name",  "Region Id",       SdeNames.Region);

        // An item in space: its place IS the solar system, and named by it. The detailed grid
        // carries the place as Root Location Id; By Location names the same id Location Id.
        var root = row.ContainsKey("Root Location Id") ? "Root Location Id" : "Location Id";
        var system = IdIn(row, "Solar System Id");
        if (system > 0 && IdIn(row, root) == system)
            Show(row, "Location Name", "Solar System Id", SdeNames.SolarSystem);

        // An NPC station, as Is Station says — the query's own tell, which the links go by too. A
        // player structure keeps the name its owner gave it.
        if (row.TryGetValue("Is Station", out var isStation) && isStation == "1")
            Show(row, "Location Name", root, SdeNames.Station);

        if (row.TryGetValue("Container", out var path) && path.Length > 0
            && row.TryGetValue("Container Type Ids", out var hops) && hops.Length > 0)
            row["Container"] = ContainerTypesShown(path, hops);

        if (row.TryGetValue("Since Poll", out var since) && since.Length > 0)
            row["Since Poll"] = SincePollShown(since);
    }

    /// <summary>
    /// "added|job 123, contract 456" as the screen says it: added or changed since the asset poll,
    /// and by what. Written in the same words in every language by AssetActivity, so the grid's
    /// filters see one value whatever the language; put into words only here.
    /// </summary>
    private static string SincePollShown(string raw)
    {
        var bar  = raw.IndexOf('|');
        var kind = bar < 0 ? raw : raw[..bar];
        var by   = bar < 0 ? "" : string.Join(", ", raw[(bar + 1)..].Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(f =>
            f.StartsWith("job ", StringComparison.Ordinal)      ? string.Format(AssetsText.SincePollJob, f[4..])
          : f.StartsWith("contract ", StringComparison.Ordinal) ? string.Format(AssetsText.SincePollContract, f[9..])
          : f.StartsWith("order ", StringComparison.Ordinal)    ? string.Format(AssetsText.SincePollOrder, f[6..])
          : f == "haul"                                         ? AssetsText.SincePollHaul
          : f == "bought"                                       ? AssetsText.SincePollBought
          : f));
        return string.Format(kind == "added" ? AssetsText.SincePollAdded : AssetsText.SincePollChanged, by);
    }

    private static void Show(Dictionary<string, string> row, string nameColumn, string idColumn,
                             Func<long, string, string> shown)
    {
        if (!row.TryGetValue(nameColumn, out var english) || english.Length == 0) return;
        var id = IdIn(row, idColumn);
        if (id > 0) row[nameColumn] = shown(id, english);
    }

    /// <summary>An id column of a row as read, or 0 where the row has none.</summary>
    private static long IdIn(Dictionary<string, string> row, string column) =>
        row.TryGetValue(column, out var text)
        && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0;

    /// <summary>
    /// A Container path with its container types in the interface language, from Base's Container
    /// and Container Type Ids — internal, like the labels above, for anything else that reads Base.
    ///
    /// <para>The path is the outermost container, then the division when there is one, then the
    /// containers inward; the ids are the containers alone, in the same order. So the first id is
    /// the first step and the others are the last steps, whatever a division's own name holds.</para>
    /// </summary>
    internal static string ContainerTypesShown(string path, string hops)
    {
        var ids   = hops.Split(',');
        var steps = path.Split(ContainerSeparator);
        if (steps.Length < ids.Length) return path;   // not the shape Base writes: left as it is

        for (var i = 0; i < ids.Length; i++)
        {
            var at = i == 0 ? 0 : steps.Length - ids.Length + i;
            if (long.TryParse(ids[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var typeId))
                steps[at] = SdeNames.Type(typeId, steps[at]);
        }
        return string.Join(ContainerSeparator, steps);
    }

    /// <summary>
    /// The filterable columns that show an SDE name: its kind, the column its id is in, and when it
    /// is that name at all — a Location Name is a system's only for an item in space, whose place
    /// is the system, and an NPC station's only where Is Station says so.
    /// </summary>
    private static IReadOnlyList<(SdeNameKind Kind, string IdColumn, string? Guard)> ShownNameColumns(string column) => column switch
    {
        "Type Name"     => [(SdeNameKind.Type,        "Type Id",         null)],
        "Group"         => [(SdeNameKind.Group,       "Group Id",        null)],
        "Category"      => [(SdeNameKind.Category,    "Category Id",     null)],
        "Solar System"  => [(SdeNameKind.SolarSystem, "Solar System Id", null)],
        "Region Name"   => [(SdeNameKind.Region,      "Region Id",       null)],
        "Location Name" => [(SdeNameKind.SolarSystem, "Solar System Id",  "\"Root Location Id\" = \"Solar System Id\""),
                            (SdeNameKind.Station,     "Root Location Id", "\"Is Station\" = 1")],
        _               => [],
    };

    /// <summary>
    /// One filter row as SQL. On a column that shows an SDE name, a text match also finds the name
    /// the screen shows: the SQL goes on comparing the English, and the ids whose name in the
    /// interface language matches are added beside it — and excluded as well, for a negated match.
    /// </summary>
    private static string FilterClause(ActiveFilter f, int index)
    {
        var clause = SqlFilter.Clause(f.Column, f.Op, index);

        var matches = new List<string>();
        foreach (var shown in ShownNameColumns(f.Column))
        {
            IReadOnlyList<long> ids =
                  f.Op.UseLike            ? SdeNames.Find(shown.Kind, f.Value)
                : f.Op.Sql is "=" or "!=" ? SdeNames.Map(shown.Kind).Where(kv => kv.Value == f.Value).Select(kv => kv.Key).ToList()
                :                           [];
            if (ids.Count == 0) continue;

            // Integers the app computed, not typed text, so they are written into the SQL as they are.
            var list = string.Join(",", ids.Select(id => id.ToString(CultureInfo.InvariantCulture)));
            matches.Add(shown.Guard is null
                ? $"(\"{shown.IdColumn}\" IN ({list}))"
                : $"({shown.Guard} AND \"{shown.IdColumn}\" IN ({list}))");
        }
        if (matches.Count == 0) return clause;

        return f.Op.Sql is "NOT LIKE" or "!="
            ? $"({clause} AND NOT {string.Join(" AND NOT ", matches)})"
            : $"({clause} OR {string.Join(" OR ", matches)})";
    }

    // ── SQL ───────────────────────────────────────────────────────────────────

    // Three-level CTE — shared by both the detail view and the aggregation queries:
    //   ContainerJoins — 3-hop self-join to build the Container display column.
    //   JobFacilities  — active/paused/ready industry jobs with pre-computed facility names
    //                    and item counts; used for the two UNION ALL branches in Base.
    //   Base — all display-ready columns. Aggregation queries wrap Base with GROUP BY.
    //
    // ⚠️ Internal because the Item Browser's Assets tab reads the same Base filtered to one type,
    // so the two tools cannot disagree about where something is or what it is worth.
    internal static readonly string QueryPrefix = $$"""
        WITH
        ContainerHops AS (
            SELECT
                a."ItemId", a."OwnerId", a."OwnerType",
                p1."TypeId" AS CP1TypeId,
                p2."TypeId" AS CP2TypeId,
                p3."TypeId" AS CP3TypeId,
                CASE
                    WHEN a."LocationType" != 'item'          THEN 0
                    WHEN a."LocationId" = a."RootLocationId"   THEN 0
                    WHEN p1."LocationId" = a."RootLocationId"  THEN 1
                    WHEN p2."LocationId" = a."RootLocationId"  THEN 2
                    WHEN p3."LocationId" = a."RootLocationId"  THEN 3
                    ELSE 0
                END AS ContainerDepth,
                -- Which hop's flag names the corp hangar division.
                --
                -- A division is not an item, so it owns no hop of its own: it is expressed as the
                -- LocationFlag of whatever sits directly inside the office. Verified against the
                -- data -- Morphite (Unlocked) -> Station Container (CorpSAG3) -> Office
                -- (OfficeFolder) -- so the flag that matters is one hop further out at each
                -- depth, which is why the path used to jump straight from Office to the
                -- container and lose the division between them.
                CASE
                    WHEN a."LocationType" != 'item'          THEN NULL
                    WHEN a."LocationId" = a."RootLocationId"   THEN NULL
                    WHEN p1."LocationId" = a."RootLocationId"  THEN a."LocationFlag"
                    WHEN p2."LocationId" = a."RootLocationId"  THEN p1."LocationFlag"
                    WHEN p3."LocationId" = a."RootLocationId"  THEN p2."LocationFlag"
                    ELSE NULL
                END AS DivFlag
            FROM "EsiAssets" a
            LEFT JOIN "EsiAssets" p1 ON p1."ItemId" = a."LocationId"  AND p1."OwnerId" = a."OwnerId" AND p1."OwnerType" = a."OwnerType"
                                   AND a."LocationType" = 'item' AND a."LocationId" != a."RootLocationId"
            LEFT JOIN "EsiAssets" p2 ON p2."ItemId" = p1."LocationId" AND p2."OwnerId" = a."OwnerId" AND p2."OwnerType" = a."OwnerType"
                                   AND p1."LocationId" != a."RootLocationId"
            LEFT JOIN "EsiAssets" p3 ON p3."ItemId" = p2."LocationId" AND p3."OwnerId" = a."OwnerId" AND p3."OwnerType" = a."OwnerType"
                                   AND p2."LocationId" != a."RootLocationId"
        ),
        -- Second pass only because SQLite cannot reference a computed alias from the same SELECT,
        -- and resolving the division name needs DivFlag to already exist.
        ContainerJoins AS (
            SELECT
                h."ItemId", h."OwnerId", h."OwnerType",
                h.CP1TypeId, h.CP2TypeId, h.CP3TypeId, h.ContainerDepth,
                -- 'CorpSAG_' is one character, so divisions 1-7 match and CorporationGoalDeliveries
                -- (which also sits under the office, but is not a hangar) does not. Falls back to
                -- the number when the corp has not named the division, or when we hold no
                -- divisions for that corp at all -- "Division 6" still beats showing nothing.
                -- That fallback is a marker (UnnamedDivisionMarker): the label is put in as rows are read.
                CASE WHEN h.DivFlag LIKE 'CorpSAG_'
                     THEN COALESCE(NULLIF(cd."Name", ''), '{{UnnamedDivisionMarker}}' || SUBSTR(h.DivFlag, 8))
                     ELSE NULL
                END AS DivName
            FROM ContainerHops h
            LEFT JOIN "EsiCorpDivisions" cd ON h."OwnerType"     = 'corporation'
                                         AND cd."CorporationId" = h."OwnerId"
                                         AND cd."DivisionType"  = 'hangar'
                                         AND h.DivFlag LIKE 'CorpSAG_'
                                         -- ⚠️ Compared as text, so no cast can fail. This read the digit off the flag and
                                         -- cast it to an integer, guarded by the LIKE above — but PostgreSQL does not promise
                                         -- to evaluate a join condition left to right, so a flag like AutoFit reached the cast
                                         -- with an empty substring: "22P02: invalid input syntax for type integer".
                                         -- Building the flag from the division instead compares text to text and cannot throw,
                                         -- whatever order the planner picks.
                                         AND h.DivFlag = 'CorpSAG' || CAST(cd."Division" AS TEXT)
        ),
        JobFacilities AS (
            SELECT
                j."JobId",
                j."OwnerId",
                j."OwnerType",
                j."FacilityId",
                j."BlueprintTypeId",
                j."ProductTypeId",
                j."ActivityId",
                j."Runs",
                CASE WHEN bl."Runs" IS NULL OR bl."Runs" < 0 THEN 0 ELSE 1 END AS BPIsCopy,
                CASE
                    WHEN j."ActivityId" IN (1, 9, 11) THEN
                        COALESCE((SELECT p2q."Quantity" FROM "SdeBlueprintProducts" p2q
                                  WHERE p2q."TypeId" = j."BlueprintTypeId"
                                    AND p2q."Activity" = CASE j."ActivityId"
                                        WHEN 1  THEN 'manufacturing'
                                        WHEN 9  THEN 'reaction'
                                        WHEN 11 THEN 'reaction'
                                    END
                                    AND (j."ProductTypeId" IS NULL OR p2q."ProductTypeId" = j."ProductTypeId")
                                  LIMIT 1), 1) * j."Runs"
                    WHEN j."ActivityId" IN (5, 8) THEN j."Runs"
                    ELSE NULL
                END AS ItemsProduced,
                COALESCE(NULLIF(sn_f."Name",''), st_f."Name", CAST(j."FacilityId" AS TEXT)) AS FacilityName,
                COALESCE(ss_st_f."Name", ss_sn_f."Name", '')  AS FacilitySolarSystem,
                COALESCE(r_st_f."Name",  r_sn_f."Name",  '')  AS FacilityRegion,
                -- The IDS as well as the names. Everything needed was already joined here and only the
                -- names were taken, so a job row carried system and region text with a zero id.
                -- That is a grouping key: By Location groups on it, and a structure holding both
                -- assets and a running job came out as two rows for the same Location Id, each
                -- with part of the total. The same failure as the Security rounding below.
                COALESCE(ss_st_f."SolarSystemId", ss_sn_f."SolarSystemId", 0) AS FacilitySolarSystemId,
                COALESCE(r_st_f."RegionId",       r_sn_f."RegionId",       0) AS FacilityRegionId,
                CASE WHEN st_f."StationId" IS NOT NULL THEN 1 ELSE 0 END      AS FacilityIsStation,
                CAST(ROUND(CAST(COALESCE(ss_st_f."Security", ss_sn_f."Security", 0.0) AS NUMERIC), 1) AS TEXT) AS FacilitySecurity
            FROM "EsiIndustryJobs" j
            LEFT JOIN "EsiBlueprints"     bl     ON bl."ItemId"      = j."BlueprintId"  AND bl."OwnerId" = j."OwnerId" AND bl."OwnerType" = j."OwnerType"
            LEFT JOIN "SdeStations"       st_f   ON st_f."StationId" = j."FacilityId"
            LEFT JOIN "EsiStructureNames" sn_f   ON sn_f."StructureId" = j."FacilityId"
            LEFT JOIN "SdeSolarSystems"   ss_st_f ON ss_st_f."SolarSystemId" = st_f."SolarSystemId"
            LEFT JOIN "SdeSolarSystems"   ss_sn_f ON ss_sn_f."SolarSystemId" = sn_f."SolarSystemId"
            LEFT JOIN "SdeRegions"        r_st_f ON r_st_f."RegionId" = COALESCE(st_f."RegionId", ss_st_f."RegionId")
            LEFT JOIN "SdeRegions"        r_sn_f ON r_sn_f."RegionId" = ss_sn_f."RegionId"
            WHERE j."Status" IN ('active', 'paused', 'ready')
        ),
        Base AS (
            SELECT
                a."ItemId"          AS "Item Id",
                a."TypeId"          AS "Type Id",
                COALESCE(t."Name",  CAST(a."TypeId"  AS TEXT))           AS "Type Name",
                COALESCE(g."Name",  '')                                 AS "Group",
                COALESCE(cat."Name",'')                                 AS "Category",
                a."Quantity"        AS "Quantity",
                a."OwnerType"       AS "Owner Type",
                COALESCE(ch."Name", co."Name", CAST(a."OwnerId" AS TEXT))  AS "Owner Name",
                a."LocationId"      AS "Location Id",
                -- The fallbacks are markers, turned into labels as rows are read (see the markers above).
                CASE a."RootLocationType"
                    WHEN 'station'      THEN COALESCE(st."Name",            '{{UnknownStationMarker}}')
                    WHEN 'solar_system' THEN COALESCE(sys."Name",           '{{UnknownSystemMarker}}')
                    WHEN 'other'        THEN COALESCE(NULLIF(sn."Name",''), '{{UnknownStructureMarker}}')
                    ELSE                     '{{UnresolvedLocationMarker}}'
                END AS "Location Name",
                -- The division slots in immediately after the outermost name, which is the office
                -- whenever there is a division at all. Concatenating NULL yields NULL in SQLite,
                -- so the COALESCE is what makes the segment vanish rather than erase the path.
                CASE cj.ContainerDepth
                    WHEN 0 THEN NULL
                    WHEN 1 THEN COALESCE(ct1."Name", CAST(cj.CP1TypeId AS TEXT))
                              || COALESCE(' > ' || cj.DivName, '')
                    WHEN 2 THEN COALESCE(ct2."Name", CAST(cj.CP2TypeId AS TEXT))
                              || COALESCE(' > ' || cj.DivName, '')
                              || ' > ' || COALESCE(ct1."Name", CAST(cj.CP1TypeId AS TEXT))
                    WHEN 3 THEN COALESCE(ct3."Name", CAST(cj.CP3TypeId AS TEXT))
                              || COALESCE(' > ' || cj.DivName, '')
                              || ' > ' || COALESCE(ct2."Name", CAST(cj.CP2TypeId AS TEXT))
                              || ' > ' || COALESCE(ct1."Name", CAST(cj.CP1TypeId AS TEXT))
                    ELSE NULL
                END AS "Container",
                a."LocationFlag"    AS "Flag",
                -- Where the asset IS. Resolved by the app when the rows were written
                -- (AssetLocations), so it is one join per name whatever kind of place the root
                -- is — and a structure known only to the Structure Browser or the corporation's
                -- own structure list now has a system too, which the old three-way walk through
                -- EsiStructureNames alone never gave it.
                sys."Name"                                                  AS "Solar System",
                reg."Name"                                                  AS "Region Name",
                ROUND(CAST(sys."Security" AS NUMERIC), 1)                   AS "Security",
                -- Hidden: what the names above open. Carried in Base so the three aggregate views
                -- inherit them rather than each re-deriving the joins.
                COALESCE(a."SolarSystemId", 0)                              AS "Solar System Id",
                COALESCE(a."RegionId", 0)                                   AS "Region Id",
                -- NPC station to the entity browser, player structure to its own tool.
                -- RootLocationType already tells the two apart.
                CASE WHEN a."RootLocationType" = 'station' THEN 1 ELSE 0 END              AS "Is Station",
                -- Hidden: the ids behind Group, Category and each Container step, so those names
                -- can be shown in the interface language (ShowNames). The container ids are in the
                -- path's own order, outermost first, by the same depth rule as Container above.
                COALESCE(g."GroupId", 0)                                    AS "Group Id",
                COALESCE(cat."CategoryId", 0)                               AS "Category Id",
                CASE cj.ContainerDepth
                    WHEN 1 THEN CAST(cj.CP1TypeId AS TEXT)
                    WHEN 2 THEN CAST(cj.CP2TypeId AS TEXT) || ',' || CAST(cj.CP1TypeId AS TEXT)
                    WHEN 3 THEN CAST(cj.CP3TypeId AS TEXT) || ',' || CAST(cj.CP2TypeId AS TEXT)
                              || ',' || CAST(cj.CP1TypeId AS TEXT)
                    ELSE NULL
                END                                                         AS "Container Type Ids",
                a."LocationType"    AS "Location Type",
                t."Volume"          AS "Volume",
                t."Volume" * CAST(a."Quantity" AS DOUBLE PRECISION)                   AS "Total Volume",
                -- BPC: 0. BPO: NPC base price. Regular item: market price with build-cost fallback.
                CASE
                    WHEN a."IsBlueprintCopy" = TRUE THEN 0.0
                    WHEN a."IsBlueprintCopy" = FALSE THEN COALESCE(t."BasePrice", 0.0)
                    ELSE COALESCE(
                        NULLIF(
                            CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                CASE mds."AssetValuePriceType"
                                    WHEN 'Buy'  THEN p."BuyPrice"
                                    WHEN 'Sell' THEN p."SellPrice"
                                    ELSE             p."Midpoint"
                                END
                            ELSE NULL END,
                        0.0),
                        CASE WHEN bc."TotalCost" > 0
                             THEN bc."TotalCost" * (1.0 + COALESCE(mds."MissingPriceMarkupPct", 15.0) / 100.0)
                             ELSE NULL END
                    )
                END AS "Value Per Unit",
                CASE
                    WHEN a."IsBlueprintCopy" = TRUE THEN 0.0
                    WHEN a."IsBlueprintCopy" = FALSE THEN CAST(a."Quantity" AS DOUBLE PRECISION) * COALESCE(t."BasePrice", 0.0)
                    ELSE CAST(a."Quantity" AS DOUBLE PRECISION) * COALESCE(
                        NULLIF(
                            CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                CASE mds."AssetValuePriceType"
                                    WHEN 'Buy'  THEN p."BuyPrice"
                                    WHEN 'Sell' THEN p."SellPrice"
                                    ELSE             p."Midpoint"
                                END
                            ELSE NULL END,
                        0.0),
                        CASE WHEN bc."TotalCost" > 0
                             THEN bc."TotalCost" * (1.0 + COALESCE(mds."MissingPriceMarkupPct", 15.0) / 100.0)
                             ELSE 0.0 END
                    )
                END AS "Value",
                -- ISK/m³ at individual row level = price per unit ÷ volume per unit
                CASE
                    WHEN a."IsBlueprintCopy" = TRUE THEN NULL
                    WHEN a."IsBlueprintCopy" = FALSE AND t."BasePrice" > 0 AND t."Volume" > 0 THEN t."BasePrice" / t."Volume"
                    WHEN t."Volume" > 0 THEN
                        COALESCE(
                            NULLIF(
                                CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                    CASE mds."AssetValuePriceType"
                                        WHEN 'Buy'  THEN p."BuyPrice"  / t."Volume"
                                        WHEN 'Sell' THEN p."SellPrice" / t."Volume"
                                        ELSE             p."Midpoint"  / t."Volume"
                                    END
                                ELSE NULL END,
                            0.0),
                            CASE WHEN bc."TotalCost" > 0
                                 THEN bc."TotalCost" * (1.0 + COALESCE(mds."MissingPriceMarkupPct", 15.0) / 100.0) / t."Volume"
                                 ELSE NULL END
                        )
                    ELSE NULL
                END AS "ISK/m³",
                bc."TotalCost"      AS "Build Cost",
                -- ⚠️ Cast to INTEGER so the three UNION branches agree on a type. These two are
                -- real booleans on a server, while the branches beside them select 0, 1 or a CASE
                -- yielding an integer, and PostgreSQL will not union boolean with integer. Integer
                -- is what the rest of this query already uses — BPIsCopy is a CASE returning 0 or 1
                -- and is compared as = 1 further up.
                CAST(a."IsSingleton"     AS INTEGER) AS "Is Singleton",
                CAST(a."IsBlueprintCopy" AS INTEGER) AS "Is Blueprint Copy",
                a."OwnerId"         AS "Owner Id",
                a."RootLocationId"  AS "Root Location Id",
                -- Written since the poll, and by what (AssetActivity): "added|job 123". Put into
                -- words as rows are read, see SincePollShown.
                CASE WHEN a."Pending" IS NULL THEN NULL
                     ELSE a."Pending" || '|' || COALESCE(a."PendingFrom", '') END AS "Since Poll"
            FROM "EsiAssets" a
            LEFT JOIN ContainerJoins  cj     ON cj."ItemId"         = a."ItemId"         AND cj."OwnerId"          = a."OwnerId" AND cj."OwnerType" = a."OwnerType"
            LEFT JOIN "Characters"      ch     ON a."OwnerId"         = ch."Id"            AND a."OwnerType"         = 'character'
            LEFT JOIN "Corporations"    co     ON a."OwnerId"         = co."Id"            AND a."OwnerType"         = 'corporation'
            LEFT JOIN "SdeTypes"        t      ON a."TypeId"          = t."TypeId"
            LEFT JOIN "SdeGroups"       g      ON g."GroupId"         = t."GroupId"
            LEFT JOIN "SdeCategories"   cat    ON cat."CategoryId"    = g."CategoryId"
            LEFT JOIN "SdeStations"       st  ON a."RootLocationId" = st."StationId"   AND a."RootLocationType" = 'station'
            LEFT JOIN "EsiStructureNames" sn  ON sn."StructureId"   = a."RootLocationId" AND a."RootLocationType" = 'other'
            LEFT JOIN "SdeSolarSystems"   sys ON sys."SolarSystemId" = a."SolarSystemId"
            LEFT JOIN "SdeRegions"        reg ON reg."RegionId"      = a."RegionId"
            LEFT JOIN "SdeTypes"        ct1    ON ct1."TypeId"        = cj.CP1TypeId
            LEFT JOIN "SdeTypes"        ct2    ON ct2."TypeId"        = cj.CP2TypeId
            LEFT JOIN "SdeTypes"        ct3    ON ct3."TypeId"        = cj.CP3TypeId
            LEFT JOIN (SELECT "AssetValueConfigId", "AssetValuePriceType", "MissingPriceMarkupPct"
                       FROM "MarketDefaultSettings" WHERE "Id" = 1) mds ON 1=1
            LEFT JOIN "MarketItemPrices" p ON p."ConfigId" = mds."AssetValueConfigId" AND p."TypeId" = a."TypeId"
            LEFT JOIN "BuildCosts" bc ON bc."TypeId" = a."TypeId"
            WHERE a."TypeId" != 60  -- Exclude Asset Safety Wraps (not real items)

            UNION ALL

            -- ── Blueprint currently in an active/paused/ready industry job ────────
            SELECT
                CAST(-(jf."JobId" * 2)     AS BIGINT)                              AS "Item Id",
                jf."BlueprintTypeId"                                                 AS "Type Id",
                COALESCE(bt."Name", CAST(jf."BlueprintTypeId" AS TEXT))               AS "Type Name",
                COALESCE(bg."Name",   '')                                            AS "Group",
                COALESCE(bcat."Name", '')                                            AS "Category",
                1                                                                  AS "Quantity",
                jf."OwnerType"                                                       AS "Owner Type",
                COALESCE(ch."Name", co."Name", CAST(jf."OwnerId" AS TEXT))              AS "Owner Name",
                jf."FacilityId"                                                      AS "Location Id",
                jf.FacilityName                                                    AS "Location Name",
                NULL                                                               AS "Container",
                '{{IndustryJobFlag}}'                                              AS "Flag",
                jf.FacilitySolarSystem                                             AS "Solar System",
                jf.FacilityRegion                                                  AS "Region Name",
                -- ⚠️ ROUNDed to match the asset branch above. The aggregate views GROUP BY Security, so an
                -- unrounded -0.29999 and a rounded -0.3 became two rows for one system, identical
                -- on screen and each holding part of the total.
                ROUND(CAST(jf.FacilitySecurity AS NUMERIC), 1)                                      AS "Security",
                -- Resolved in JobFacilities, not zeroed here. These are grouping keys as well as
                -- links, and a zero split a facility that also holds assets into two rows.
                jf.FacilitySolarSystemId                                           AS "Solar System Id",
                jf.FacilityRegionId                                                AS "Region Id",
                jf.FacilityIsStation                                               AS "Is Station",
                COALESCE(bg."GroupId", 0)                                          AS "Group Id",
                COALESCE(bcat."CategoryId", 0)                                     AS "Category Id",
                NULL                                                               AS "Container Type Ids",
                'item'                                                             AS "Location Type",
                bt."Volume"                                                          AS "Volume",
                bt."Volume"                                                          AS "Total Volume",
                CASE WHEN jf.BPIsCopy = 1 THEN 0.0 ELSE COALESCE(bt."BasePrice", 0.0) END AS "Value Per Unit",
                CASE WHEN jf.BPIsCopy = 1 THEN 0.0 ELSE COALESCE(bt."BasePrice", 0.0) END AS "Value",
                NULL                                                               AS "ISK/m³",
                NULL                                                               AS "Build Cost",
                0                                                                  AS "Is Singleton",
                jf.BPIsCopy                                                        AS "Is Blueprint Copy",
                jf."OwnerId"                                                         AS "Owner Id",
                jf."FacilityId"                                                      AS "Root Location Id",
                NULL                                                                 AS "Since Poll"
            FROM JobFacilities jf
            LEFT JOIN "Characters"    ch   ON ch."Id"   = jf."OwnerId" AND jf."OwnerType" = 'character'
            LEFT JOIN "Corporations"  co   ON co."Id"   = jf."OwnerId" AND jf."OwnerType" = 'corporation'
            LEFT JOIN "SdeTypes"      bt   ON bt."TypeId"  = jf."BlueprintTypeId"
            LEFT JOIN "SdeGroups"     bg   ON bg."GroupId" = bt."GroupId"
            LEFT JOIN "SdeCategories" bcat ON bcat."CategoryId" = bg."CategoryId"

            UNION ALL

            -- ── Product being produced by active/paused/ready industry job ─────────
            SELECT
                CAST(-(jf."JobId" * 2 + 1) AS BIGINT)                              AS "Item Id",
                jf."ProductTypeId"                                                   AS "Type Id",
                COALESCE(pt."Name", CAST(jf."ProductTypeId" AS TEXT))                 AS "Type Name",
                COALESCE(pg."Name",   '')                                            AS "Group",
                COALESCE(pcat."Name", '')                                            AS "Category",
                jf.ItemsProduced                                                   AS "Quantity",
                jf."OwnerType"                                                       AS "Owner Type",
                COALESCE(ch."Name", co."Name", CAST(jf."OwnerId" AS TEXT))              AS "Owner Name",
                jf."FacilityId"                                                      AS "Location Id",
                jf.FacilityName                                                    AS "Location Name",
                NULL                                                               AS "Container",
                '{{IndustryJobFlag}}'                                              AS "Flag",
                jf.FacilitySolarSystem                                             AS "Solar System",
                jf.FacilityRegion                                                  AS "Region Name",
                -- ⚠️ ROUNDed to match the asset branch above. The aggregate views GROUP BY Security, so an
                -- unrounded -0.29999 and a rounded -0.3 became two rows for one system, identical
                -- on screen and each holding part of the total.
                ROUND(CAST(jf.FacilitySecurity AS NUMERIC), 1)                                      AS "Security",
                -- Resolved in JobFacilities, not zeroed here. These are grouping keys as well as
                -- links, and a zero split a facility that also holds assets into two rows.
                jf.FacilitySolarSystemId                                           AS "Solar System Id",
                jf.FacilityRegionId                                                AS "Region Id",
                jf.FacilityIsStation                                               AS "Is Station",
                COALESCE(pg."GroupId", 0)                                          AS "Group Id",
                COALESCE(pcat."CategoryId", 0)                                     AS "Category Id",
                NULL                                                               AS "Container Type Ids",
                'item'                                                             AS "Location Type",
                pt."Volume"                                                          AS "Volume",
                pt."Volume" * CAST(jf.ItemsProduced AS DOUBLE PRECISION)                        AS "Total Volume",
                CASE
                    WHEN jf."ActivityId" IN (5, 8) THEN 0.0          -- BPCs (Copying / Invention)
                    ELSE COALESCE(
                        NULLIF(
                            CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                CASE mds."AssetValuePriceType"
                                    WHEN 'Buy'  THEN p."BuyPrice"
                                    WHEN 'Sell' THEN p."SellPrice"
                                    ELSE             p."Midpoint"
                                END
                            ELSE NULL END,
                        0.0),
                        CASE WHEN bc."TotalCost" > 0
                             THEN bc."TotalCost" * (1.0 + COALESCE(mds."MissingPriceMarkupPct", 15.0) / 100.0)
                             ELSE NULL END
                    )
                END                                                                AS "Value Per Unit",
                CASE
                    WHEN jf."ActivityId" IN (5, 8) THEN 0.0
                    ELSE CAST(jf.ItemsProduced AS DOUBLE PRECISION) * COALESCE(
                        NULLIF(
                            CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                CASE mds."AssetValuePriceType"
                                    WHEN 'Buy'  THEN p."BuyPrice"
                                    WHEN 'Sell' THEN p."SellPrice"
                                    ELSE             p."Midpoint"
                                END
                            ELSE NULL END,
                        0.0),
                        CASE WHEN bc."TotalCost" > 0
                             THEN bc."TotalCost" * (1.0 + COALESCE(mds."MissingPriceMarkupPct", 15.0) / 100.0)
                             ELSE 0.0 END
                    )
                END                                                                AS "Value",
                NULL                                                               AS "ISK/m³",
                bc."TotalCost"                                                       AS "Build Cost",
                0                                                                  AS "Is Singleton",
                CASE WHEN jf."ActivityId" IN (5, 8) THEN 1 ELSE NULL END            AS "Is Blueprint Copy",
                jf."OwnerId"                                                         AS "Owner Id",
                jf."FacilityId"                                                      AS "Root Location Id",
                NULL                                                                 AS "Since Poll"
            FROM JobFacilities jf
            LEFT JOIN "Characters"    ch   ON ch."Id"   = jf."OwnerId" AND jf."OwnerType" = 'character'
            LEFT JOIN "Corporations"  co   ON co."Id"   = jf."OwnerId" AND jf."OwnerType" = 'corporation'
            LEFT JOIN "SdeTypes"      pt   ON pt."TypeId"   = jf."ProductTypeId"
            LEFT JOIN "SdeGroups"     pg   ON pg."GroupId"  = pt."GroupId"
            LEFT JOIN "SdeCategories" pcat ON pcat."CategoryId" = pg."CategoryId"
            LEFT JOIN (SELECT "AssetValueConfigId", "AssetValuePriceType", "MissingPriceMarkupPct"
                       FROM "MarketDefaultSettings" WHERE "Id" = 1) mds ON 1=1
            LEFT JOIN "MarketItemPrices" p ON p."ConfigId" = mds."AssetValueConfigId"
                                        AND p."TypeId"   = jf."ProductTypeId"
            LEFT JOIN "BuildCosts" bc ON bc."TypeId" = jf."ProductTypeId"
            WHERE jf."ProductTypeId" IS NOT NULL
              AND jf."ActivityId"    NOT IN (3, 4)   -- ME/TE Research returns the same blueprint; no new item
              AND jf.ItemsProduced IS NOT NULL
        )
        """;

    // Aggregation queries wrap the Base CTE — same WHERE clause, different GROUP BY.
    // The {0} token is replaced by the WHERE clause from BuildWhere() at query time.
    private static string LocationAggSql(string where) => $"""
        SELECT
            "Root Location Id" AS "Location Id", "Location Name", "Solar System", "Region Name", "Security",
            "Solar System Id", "Region Id", "Is Station",
            SUM("Quantity") AS "Item Count",
            SUM("Total Volume") AS "Total Volume",
            SUM("Value") AS "Total Value",
            CASE WHEN SUM("Total Volume") > 0 THEN SUM("Value") / SUM("Total Volume") ELSE NULL END AS "ISK/m³"
        FROM Base {where}
        GROUP BY "Root Location Id", "Location Name", "Solar System", "Region Name", "Security",
                 "Solar System Id", "Region Id", "Is Station"
        ORDER BY SUM("Value") DESC NULLS LAST
        """;

    private static string SystemAggSql(string where) => $"""
        SELECT
            "Solar System", "Region Name", "Security",
            "Solar System Id", "Region Id",
            SUM("Quantity") AS "Item Count",
            SUM("Total Volume") AS "Total Volume",
            SUM("Value") AS "Total Value",
            CASE WHEN SUM("Total Volume") > 0 THEN SUM("Value") / SUM("Total Volume") ELSE NULL END AS "ISK/m³"
        FROM Base {where}
        GROUP BY "Solar System", "Region Name", "Security", "Solar System Id", "Region Id"
        ORDER BY SUM("Value") DESC NULLS LAST
        """;

    private static string RegionAggSql(string where) => $"""
        SELECT
            "Region Name",
            -- ⚠️ MAX, not MIN. A row whose region resolved to no id contributes 0, and MIN would
            -- let that one row blank the link for a region every other row identified.
            MAX("Region Id") AS "Region Id",
            MIN("Security") AS "Security",
            SUM("Quantity") AS "Item Count",
            SUM("Total Volume") AS "Total Volume",
            SUM("Value") AS "Total Value",
            CASE WHEN SUM("Total Volume") > 0 THEN SUM("Value") / SUM("Total Volume") ELSE NULL END AS "ISK/m³"
        FROM Base {where}
        GROUP BY "Region Name"
        ORDER BY SUM("Value") DESC NULLS LAST
        """;

    /// <summary>WHERE scope AND (filter AND filter …): the filters only ever narrow within the scope.</summary>
    private string BuildWhere()
    {
        var scope   = ScopeClause();
        var filters = _activeFilters.Count == 0
            ? ""
            : $"({string.Join(" AND ", _activeFilters.Select((f, i) => FilterClause(f, i)))})";
        var parts = new[] { scope, filters }.Where(p => p.Length > 0).ToList();
        return parts.Count == 0 ? "" : $"WHERE {string.Join(" AND ", parts)}";
    }

    private void AddFilterParams(DbCommand cmd)
    {
        for (int i = 0; i < _activeFilters.Count; i++)
        {
            var f   = _activeFilters[i];
            cmd.AddWithValue($"@fv{i}", SqlFilter.Value(f.Op, f.Value));
        }
    }

    private static string FormatValue(string column, object value)
    {
        // The query's markers, shown as labels in the interface language (see the markers above).
        if (value is string text)
            switch (column)
            {
                case "Location Name": return LocationLabel(text);
                case "Container":     return ContainerLabel(text);
                case "Flag":          return FlagLabel(text);
            }

        // ⚠️ Build Cost is read straight from the build-cost table, where it is a decimal — TEXT on
        // SQLite, numeric on PostgreSQL — not the double the computed columns beside it are. It
        // missed the branch below and was shown raw, without the commas every other ISK column
        // has. Brought to the same type first, so it is formatted the same way.
        if (value is decimal m) value = (double)m;
        else if (value is string s && column is "Build Cost" or "Value" or "Value Per Unit" or "Total Value" or "ISK/m³"
                 && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            value = parsed;

        if (value is double d)
        {
            return column switch
            {
                "Security"                                    => d.ToString("F1"),
                "Volume" or "Total Volume"                   => d.ToString("N2"),
                "Value" or "Value Per Unit" or "Total Value" or "Build Cost" => d.ToString("N2"),
                "ISK/m³"                                     => d.ToString("N2"),
                _                                            => d.ToString("N2"),
            };
        }
        if (column == "Item Count" && value is long l) return l.ToString("N0");
        return value.ToString()!;
    }
}
