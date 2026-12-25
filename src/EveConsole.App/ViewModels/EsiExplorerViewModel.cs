using System.Collections.ObjectModel;
using Avalonia.Threading;
using ReactiveUI;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.ViewModels;

public record TableEntry(string DisplayName, string SqlTable, string? OrderBy = null);

public class GridRow
{
    private readonly Dictionary<string, string> _data;
    public GridRow(Dictionary<string, string> data) => _data = data;
    public string this[string col] => _data.TryGetValue(col, out var v) ? v : "";
    public IEnumerable<string> Keys => _data.Keys;

    /// <summary>Add or replace a value after construction. Used for columns that come
    /// from somewhere other than the query — the Industry Jobs rig note, for one,
    /// which needs an async lookup the synchronous reader loop can't do.</summary>
    public void Set(string col, string value) => _data[col] = value;

    /// <summary>A group's own row (the Asset Browser's grouped Detailed View) rather than a row of
    /// data: drawn heavier, and its cells are not links.</summary>
    public virtual bool IsGroupHeader => false;

    /// <summary>How deep the row sits under groups, drawn as left padding in <see cref="IndentColumn"/>.
    /// ⚠️ Padding, not spaces in the text: the text is what Copy takes.</summary>
    public int     Indent       { get; set; }
    public string? IndentColumn { get; set; }
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "The token source is cancelled and replaced on every load and holds no unmanaged resources; disposing it when a copy's tab closes could make a late binding update throw.")]
public class EsiExplorerViewModel : ReactiveObject
{
    private readonly TableBrowser _tables;
    private CancellationTokenSource _cts = new();
    private const int PageSize = 5000;
    private int _offset;
    private TableEntry? _currentEntry;
    private string?   _sortColumn;
    private bool      _sortDescending;

    private readonly List<ColumnFilter> _activeFilters = [];

    public static readonly List<FilterOp> Operators =
    [
        new(DataText.OpContains,           "LIKE",     useLike: true),
        new(DataText.OpDoesNotContain,     "NOT LIKE", useLike: true),
        new(DataText.OpEqual,              "="),
        new(DataText.OpNotEqual,           "!="),
        new(DataText.OpGreaterThan,        ">"),
        new(DataText.OpGreaterThanOrEqual, ">="),
        new(DataText.OpLessThan,           "<"),
        new(DataText.OpLessThanOrEqual,    "<="),
    ];

    // ── All tables (flat list — shared tables show full contents) ────────────

    public List<TableEntry> AllTables { get; } = [
        new(DataText.TableWalletBalances,     "EsiWalletBalances"),
        new(DataText.TableWalletJournal,      "EsiWalletJournal",      "\"Date\" DESC"),
        new(DataText.TableWalletTransactions, "EsiWalletTransactions", "\"Date\" DESC"),
        new(DataText.TableSkills,             "EsiSkills"),
        new(DataText.TableSkillQueue,         "EsiSkillQueue",         "QueuePosition"),
        new(DataText.TableAttributes,         "EsiCharacterAttributes"),
        new(DataText.TableFatigue,            "EsiCharacterFatigues"),
        new(DataText.TableCloneState,         "EsiCloneStates"),
        new(DataText.TableJumpClones,         "EsiJumpClones"),
        new(DataText.TableJumpCloneImplants,  "EsiJumpCloneImplants"),
        new(DataText.TableImplants,           "EsiImplants"),
        new(DataText.TableAssets,             "EsiAssets"),
        new(DataText.TableBlueprints,         "EsiBlueprints"),
        new(DataText.TableIndustryJobs,       "EsiIndustryJobs",       "\"StartDate\" DESC"),
        new(DataText.TableMarketOrders,       "EsiMarketOrders",       "\"Issued\" DESC"),
        new(DataText.TableContracts,          "EsiContracts",          "\"DateIssued\" DESC"),
        new(DataText.TableContacts,           "EsiContacts"),
        new(DataText.TableKillMails,          "EsiKillMailRefs"),
        new(DataText.TableStandings,          "EsiStandings"),
        new(DataText.TableMining,             "EsiMining",             "\"Date\" DESC"),
        new(DataText.TableNotifications,      "EsiNotifications",      "\"Timestamp\" DESC"),
        new(DataText.TablePlanetaryColonies,  "EsiPlanetaryColonies"),
        new(DataText.TableAgentResearch,      "EsiAgentResearch"),
        new(DataText.TableLoyaltyPoints,      "EsiLoyaltyPoints"),
        new(DataText.TableMedals,             "EsiMedals"),
        new(DataText.TableTitles,             "EsiTitles"),
        new(DataText.TableRoles,              "EsiRoles"),
        new(DataText.TableFittings,           "EsiFittings"),
        new(DataText.TableFittingItems,       "EsiFittingItems"),
        new(DataText.TableCorpDivisions,      "EsiCorpDivisions",      "Division"),
        new(DataText.TableCorpMembers,        "EsiCorpMembers"),
        new(DataText.TableCorpMemberRoles,    "EsiCorpMemberRoles"),
        new(DataText.TableCorpTitles,         "EsiCorpTitles"),
        new(DataText.TableCorpMedals,         "EsiCorpMedals"),
        new(DataText.TableCorpStructures,     "EsiCorpStructures"),
        new(DataText.TableCorpStarbases,      "EsiCorpStarbases"),
        new(DataText.TableCorpFacilities,     "EsiCorpFacilities"),
        new(DataText.TableApiCallRecords,     "EsiCallRecords",        "\"LastCalledAt\" DESC"),
    ];

    // ── Reactive state ───────────────────────────────────────────────────────

    private TableEntry? _selectedTable;
    public TableEntry? SelectedTable
    {
        get => _selectedTable;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedTable, value);
            _activeFilters.Clear();
            _sortColumn     = null;
            _sortDescending = false;
            if (value is not null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = new CancellationTokenSource();
                _ = LoadTableAsync(value, _cts.Token);
            }
        }
    }

    public ObservableCollection<GridRow> Rows { get; } = [];

    private List<string> _columns = [];
    public List<string> Columns
    {
        get => _columns;
        private set => this.RaiseAndSetIfChanged(ref _columns, value);
    }

    private string _statusText = DataText.ExplorerSelectTable;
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

    private bool _hasTable;
    /// <summary>A table is chosen, so there is something to export.</summary>
    public bool HasTable
    {
        get => _hasTable;
        private set => this.RaiseAndSetIfChanged(ref _hasTable, value);
    }

    private bool _isExporting;
    /// <summary>An export is running: the button reads Cancel, and a second cannot start.</summary>
    public bool IsExporting
    {
        get => _isExporting;
        private set { this.RaiseAndSetIfChanged(ref _isExporting, value); this.RaisePropertyChanged(nameof(ExportButtonText)); }
    }

    public string ExportButtonText => IsExporting ? DataText.ExportCancel : DataText.ExportCsv;

    // ── Constructor ──────────────────────────────────────────────────────────

    public EsiExplorerViewModel(TableBrowser tables)
    {
        _tables = tables;
    }

    // ── Filter ────────────────────────────────────────────────────────────────

    public async Task ApplyFiltersAsync(
        IReadOnlyList<(string? Column, FilterOp? Op, string? Value)> filters)
    {
        _activeFilters.Clear();
        foreach (var (col, op, val) in filters)
        {
            if (!string.IsNullOrWhiteSpace(col) && op is not null && !string.IsNullOrWhiteSpace(val))
                _activeFilters.Add(new ColumnFilter(col, op, val));
        }

        if (_currentEntry is null) return;
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        await LoadTableAsync(_currentEntry, _cts.Token);
    }

    public async Task ClearFiltersAsync()
    {
        _activeFilters.Clear();
        if (_currentEntry is null) return;
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        await LoadTableAsync(_currentEntry, _cts.Token);
    }

    // ── Sort ─────────────────────────────────────────────────────────────────

    public async Task SortAsync(string column)
    {
        if (_sortColumn == column)
            _sortDescending = !_sortDescending;
        else
        {
            _sortColumn     = column;
            _sortDescending = false;
        }

        if (_currentEntry is null) return;
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        await LoadTableAsync(_currentEntry, _cts.Token);
    }

    // ── Data loading ─────────────────────────────────────────────────────────

    private async Task LoadTableAsync(TableEntry entry, CancellationToken ct)
    {
        _currentEntry = entry;
        _offset       = 0;

        Rows.Clear();
        Columns    = [];
        HasMore    = false;
        HasTable   = true;
        StatusText = CommonText.Loading;

        try
        {
            await AppendPageAsync(entry, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    public async Task LoadMoreAsync()
    {
        if (!HasMore || _currentEntry is null) return;

        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        StatusText = CommonText.Loading;

        try
        {
            await AppendPageAsync(_currentEntry, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    private async Task AppendPageAsync(TableEntry entry, CancellationToken ct)
    {
        var page  = await _tables.PageAsync(QueryOf(entry), _offset, PageSize, ct);
        var total = page.Total;

        var newColumns = _offset == 0 ? page.Columns : null;
        var newRows    = page.Rows.Select(r => new GridRow(r)).ToList();

        _offset += newRows.Count;
        var loadedCount = _offset;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            foreach (var r in newRows)
                Rows.Add(r);

            if (newColumns is not null)
                Columns = newColumns;

            HasMore    = loadedCount < total;
            StatusText = total == 0         ? DataText.ExplorerNoRows
                : loadedCount < total ? string.Format(DataText.ExplorerShowingRows, loadedCount, total)
                                      : string.Format(DataText.ExplorerRowsTotal, total);
        });
    }

    // ── Export ────────────────────────────────────────────────────────────────

    private CancellationTokenSource? _exportCts;

    public void CancelExport() => _exportCts?.Cancel();

    /// <summary>A word from the view for the status line.</summary>
    public void ShowStatus(string text) => StatusText = text;

    /// <summary>
    /// Writes every row of the table that matches the filters, in the grid's order, as CSV — all
    /// of them, not the page the grid holds — one row at a time off the reader on a worker, so a
    /// table of a million rows never sits in memory and the window stays live. Numbers are written
    /// invariant and dates as UTC "yyyy-MM-dd HH:mm:ss", for the tools that will read the file.
    /// The filters are read once, as the export starts. True when the whole table was written.
    /// </summary>
    public async Task<bool> ExportCsvAsync(Stream stream, string fileName)
    {
        if (_currentEntry is null || IsExporting) return false;
        var entry = _currentEntry;
        var query = QueryOf(entry);
        var cts   = new CancellationTokenSource();
        _exportCts  = cts;
        IsExporting = true;
        StatusText  = DataText.ExportRunning;
        var written = 0;
        try
        {
            await Task.Run(() => _tables.ExportCsvAsync(query, stream, rows =>
            {
                written = rows;
                if (rows % 5000 == 0)
                    Dispatcher.UIThread.Post(() => { if (IsExporting) StatusText = string.Format(DataText.ExportProgress, rows); });
            }, cts.Token), CancellationToken.None);
            StatusText = string.Format(DataText.ExportDone, written, fileName);
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText = string.Format(DataText.ExportCancelled, written);
            return false;
        }
        catch (Exception ex)
        {
            StatusText = string.Format(DataText.ExportFailed, ex.Message);
            return false;
        }
        finally
        {
            IsExporting = false;
            _exportCts  = null;
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>What the grid shows: the table, narrowed by the filters, in the order of the column clicked, else the table's own.</summary>
    private TableQuery QueryOf(TableEntry entry) => new(entry.SqlTable, [.. _activeFilters], _sortColumn, _sortDescending, entry.OrderBy);
}
