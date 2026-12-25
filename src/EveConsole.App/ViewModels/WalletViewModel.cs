using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using SkiaSharp;
using Avalonia.Media;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

// ── Row view-models ───────────────────────────────────────────────────────────

public class WalletOwnerOption
{
    public string  Label     { get; }
    public long?   OwnerId   { get; }
    public string? OwnerType { get; }
    public bool    IsCorp    { get; }

    public WalletOwnerOption(string label, long? ownerId, string? ownerType, bool isCorp)
    {
        Label     = label;
        OwnerId   = ownerId;
        OwnerType = ownerType;
        IsCorp    = isCorp;
    }

    public override string ToString() => Label;
}

public class WalletJournalRowVm
{
    public string          DateText     { get; }
    public DateTimeOffset  DateRaw      { get; }
    public string          RefTypeText  { get; }
    public string          Description  { get; }
    public string          AmountText   { get; }
    public IBrush          AmountColor  { get; }
    public string          BalanceText  { get; }
    public string          OwnerText    { get; }
    public string          DivisionText { get; }
    public decimal         AmountRaw    { get; }
    public decimal         BalanceRaw   { get; }

    // ── Links ─────────────────────────────────────────────────────────────────
    //
    // The owner is the wallet's own character or corporation, so the kind is known outright
    // rather than guessed from the id.
    private readonly long   _ownerId;
    private readonly string _ownerType;

    public bool HasOwnerLink => _ownerId > 0 && OwnerText.Length > 0;
    public void OpenOwner() => EntityNavigator.Instance.Entity(
        _ownerType == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot, _ownerId);

    public WalletJournalRowVm(WalletJournalEntry e,
        IReadOnlyDictionary<long, string>        ownerNames,
        IReadOnlyDictionary<(long, int), string> divisionNames)
    {
        DateRaw      = e.Date;
        DateText     = e.Date.ToLocalTime().ToString(CommonText.DateMonthDayTime);
        RefTypeText  = FormatRefType(e.RefType);
        Description  = e.Description ?? e.Reason ?? "";
        AmountRaw    = e.Amount;
        AmountText   = FormatAmount(e.Amount);
        AmountColor  = e.Amount >= 0 ? Palette.Good : Palette.Bad;
        BalanceRaw   = e.Balance;
        BalanceText  = IskText.Short(e.Balance);
        OwnerText    = ownerNames.TryGetValue(e.OwnerId, out var n) ? n : "";
        _ownerId     = e.OwnerId;
        _ownerType   = e.OwnerType;
        DivisionText = e.Division is > 0
            ? (divisionNames.TryGetValue((e.OwnerId, e.Division.Value), out var dn) ? dn
               : e.Division.Value == 1 ? FinanceText.MasterWallet : string.Format(FinanceText.DivisionShort, e.Division))
            : "";
    }

    private static string FormatRefType(string s) => RefTypes.Label(s);

    private static string FormatAmount(decimal v)
    {
        var sign = v >= 0 ? "+" : "-";
        var abs  = Math.Abs(v);
        if (abs >= 1_000_000_000m) return $"{sign}{abs / 1_000_000_000m:F2}B";
        if (abs >= 1_000_000m)     return $"{sign}{abs / 1_000_000m:F2}M";
        if (abs >= 1_000m)         return $"{sign}{abs / 1_000m:F1}K";
        return $"{sign}{abs:N0}";
    }
}

public class WalletTransactionRowVm
{
    public string  DateText     { get; }
    public string  TypeName     { get; }
    public string  Quantity     { get; }
    public string  UnitPrice    { get; }
    public string  Total        { get; }
    public IBrush  TotalColor   { get; }
    public string  Direction    { get; }
    public string  OwnerText    { get; }
    public string  DivisionText { get; }
    public string  LocationName { get; }
    public int     QuantityRaw  { get; }
    public decimal UnitPriceRaw { get; }
    public decimal TotalRaw     { get; }

    // ── Links ─────────────────────────────────────────────────────────────────
    private readonly int    _typeId;
    private readonly long   _locationId;
    private readonly long   _ownerId;
    private readonly string _ownerType;

    public bool HasItemLink     => _typeId     > 0 && TypeName.Length     > 0;
    public bool HasLocationLink => _locationId > 0 && LocationName.Length > 0;
    public bool HasOwnerLink    => _ownerId    > 0 && OwnerText.Length    > 0;

    public void OpenItem() => EntityNavigator.Instance.Item(_typeId);

    /// <summary>⚠️ Station versus structure by int range: SdeStations keys on an int, so an id
    /// above that range cannot be a station.</summary>
    public void OpenLocation()
    {
        if (_locationId <= 0) return;
        if (_locationId <= int.MaxValue)
            EntityNavigator.Instance.Entity(EntityKind.Station, _locationId);
        else
            EntityNavigator.Instance.Structure(_locationId);
    }

    public void OpenOwner() => EntityNavigator.Instance.Entity(
        _ownerType == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot, _ownerId);

    public WalletTransactionRowVm(WalletTransaction t,
        IReadOnlyDictionary<int, string>         typeNames,
        IReadOnlyDictionary<long, string>        ownerNames,
        IReadOnlyDictionary<long, string>        locationNames,
        IReadOnlyDictionary<(long, int), string> divisionNames)
    {
        DateText     = t.Date.ToLocalTime().ToString(CommonText.DateMonthDayTime);
        // In the interface language: the grid is all that reads it, and the filter matches both.
        TypeName     = typeNames.TryGetValue(t.TypeId, out var n) ? SdeNames.Type(t.TypeId, n) : string.Format(CommonText.TypeNumbered, t.TypeId);
        QuantityRaw  = t.Quantity;
        Quantity     = t.Quantity.ToString("N0");
        UnitPriceRaw = t.UnitPrice;
        UnitPrice    = IskText.Short(t.UnitPrice);
        var gross    = (decimal)t.Quantity * t.UnitPrice;
        TotalRaw     = t.IsBuy ? -gross : gross;
        Total        = IskText.Short(gross);
        TotalColor   = t.IsBuy ? Palette.Bad : Palette.Good;
        Direction    = t.IsBuy ? FinanceText.DirBuy : FinanceText.DirSell;
        OwnerText    = ownerNames.TryGetValue(t.OwnerId, out var on) ? on : "";
        DivisionText = t.Division is > 0
            ? (divisionNames.TryGetValue((t.OwnerId, t.Division.Value), out var dn) ? dn
               : t.Division.Value == 1 ? FinanceText.MasterWallet : string.Format(FinanceText.DivisionShort, t.Division))
            : "";
        // An NPC station in the interface language, a structure as named: the grid is all that
        // reads it, and the filter matches both.
        LocationName = locationNames.TryGetValue(t.LocationId, out var ln) ? SdeNames.Location(t.LocationId, ln) : "";
        _typeId      = t.TypeId;
        _locationId  = t.LocationId;
        _ownerId     = t.OwnerId;
        _ownerType   = t.OwnerType;
    }
}

public class WalletDivisionRowVm
{
    public int    Division    { get; }
    public string Name        { get; }
    public string BalanceText { get; }

    public WalletDivisionRowVm(int division, string name, decimal balance)
    {
        Division    = division;
        Name        = name;
        BalanceText = IskText.Short(balance) + " ISK";
    }
}

// ── Main view-model ───────────────────────────────────────────────────────────

public class WalletViewModel : ReactiveObject, IDisposable
{
    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly WalletLedger   _ledger;
    private readonly OwnerDirectory _owners;
    private readonly AppErrorLogger _errorLogger;
    private bool _initialized;

    // ── Owners ────────────────────────────────────────────────────────────────

    /// <summary>Synced in place when characters or corporations change (<see cref="OwnerList"/>),
    /// so the owner picked stays picked.</summary>
    public ObservableCollection<WalletOwnerOption> Owners { get; } = [];

    private WalletOwnerOption? _selectedOwner;
    public WalletOwnerOption? SelectedOwner
    {
        get => _selectedOwner;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedOwner, value);
            this.RaisePropertyChanged(nameof(ShowDivisions));
            if (_initialized) _ = LoadAsync();
        }
    }

    public bool ShowDivisions => _selectedOwner?.IsCorp == true;

    // ── Balance ───────────────────────────────────────────────────────────────

    private string _balanceText = "—";
    public string BalanceText
    {
        get => _balanceText;
        private set => this.RaiseAndSetIfChanged(ref _balanceText, value);
    }

    // ── Period ────────────────────────────────────────────────────────────────

    public IReadOnlyList<ActivityPeriodOption> Periods { get; }

    private ActivityPeriodOption _selectedPeriod;
    public ActivityPeriodOption SelectedPeriod
    {
        get => _selectedPeriod;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedPeriod, value);
            if (_initialized) _ = LoadAsync();
        }
    }

    // ── Overview charts ───────────────────────────────────────────────────────

    private IEnumerable<ISeries> _incomeSeries  = [];
    public IEnumerable<ISeries> IncomeSeries
    {
        get => _incomeSeries;
        private set => this.RaiseAndSetIfChanged(ref _incomeSeries, value);
    }

    private IEnumerable<ISeries> _expenseSeries = [];
    public IEnumerable<ISeries> ExpenseSeries
    {
        get => _expenseSeries;
        private set => this.RaiseAndSetIfChanged(ref _expenseSeries, value);
    }

    private string _incomeTotalText = "";
    public string IncomeTotalText
    {
        get => _incomeTotalText;
        private set => this.RaiseAndSetIfChanged(ref _incomeTotalText, value);
    }

    private string _expenseTotalText = "";
    public string ExpenseTotalText
    {
        get => _expenseTotalText;
        private set => this.RaiseAndSetIfChanged(ref _expenseTotalText, value);
    }

    private bool _hasIncomeData;
    public bool HasIncomeData
    {
        get => _hasIncomeData;
        private set => this.RaiseAndSetIfChanged(ref _hasIncomeData, value);
    }

    private bool _hasExpenseData;
    public bool HasExpenseData
    {
        get => _hasExpenseData;
        private set => this.RaiseAndSetIfChanged(ref _hasExpenseData, value);
    }

    // ── Grids (server-side paged) ───────────────────────────────────────────────

    public ObservableCollection<WalletJournalRowVm>     JournalRows     { get; } = new();
    public ObservableCollection<WalletTransactionRowVm> TransactionRows { get; } = new();
    public ObservableCollection<WalletDivisionRowVm>    DivisionRows    { get; } = new();

    public GridPager JournalPager { get; }
    public GridPager TxnPager     { get; }

    public IReadOnlyList<GridSortOption> JournalSortOptions { get; } =
    [
        new(FinanceText.SortDateNewest,   "\"Date\" DESC"),
        new(FinanceText.SortDateOldest,   "\"Date\" ASC"),
        new(FinanceText.SortAmountHighLow,   "CAST(\"Amount\" AS DOUBLE PRECISION) DESC"),
        new(FinanceText.SortAmountLowHigh,   "CAST(\"Amount\" AS DOUBLE PRECISION) ASC"),
        new(FinanceText.SortBalanceHighLow,  "CAST(\"Balance\" AS DOUBLE PRECISION) DESC"),
    ];
    private GridSortOption _selectedJournalSort;
    public GridSortOption SelectedJournalSort
    {
        get => _selectedJournalSort;
        set { this.RaiseAndSetIfChanged(ref _selectedJournalSort, value ?? JournalSortOptions[0]); ReloadJournal(); }
    }

    public IReadOnlyList<GridSortOption> TxnSortOptions { get; } =
    [
        new(FinanceText.SortDateNewest,     "\"Date\" DESC"),
        new(FinanceText.SortDateOldest,     "\"Date\" ASC"),
        new(FinanceText.SortTotalHighLow,      "(\"Quantity\" * CAST(\"UnitPrice\" AS DOUBLE PRECISION)) DESC"),
        new(FinanceText.SortTotalLowHigh,      "(\"Quantity\" * CAST(\"UnitPrice\" AS DOUBLE PRECISION)) ASC"),
        new(FinanceText.SortUnitPriceHighLow, "CAST(\"UnitPrice\" AS DOUBLE PRECISION) DESC"),
        new(FinanceText.SortQuantityHighLow,   "\"Quantity\" DESC"),
    ];
    private GridSortOption _selectedTxnSort;
    public GridSortOption SelectedTxnSort
    {
        get => _selectedTxnSort;
        set { this.RaiseAndSetIfChanged(ref _selectedTxnSort, value ?? TxnSortOptions[0]); ReloadTxn(); }
    }

    // ── Journal filters ───────────────────────────────────────────────────────

    private string _journalTypeFilter  = "";
    private string _journalOwnerFilter = "";
    private string _journalDivFilter   = "";
    private DateTime? _journalFromDate;
    private DateTime? _journalThruDate;

    public string JournalTypeFilter
    {
        get => _journalTypeFilter;
        set { this.RaiseAndSetIfChanged(ref _journalTypeFilter, value); _ = DebounceJournalAsync(); }
    }
    public string JournalOwnerFilter
    {
        get => _journalOwnerFilter;
        set { this.RaiseAndSetIfChanged(ref _journalOwnerFilter, value); _ = DebounceJournalAsync(); }
    }
    public string JournalDivFilter
    {
        get => _journalDivFilter;
        set { this.RaiseAndSetIfChanged(ref _journalDivFilter, value); _ = DebounceJournalAsync(); }
    }
    public DateTime? JournalFromDate
    {
        get => _journalFromDate;
        set { this.RaiseAndSetIfChanged(ref _journalFromDate, value); ReloadJournal(); }
    }
    public DateTime? JournalThruDate
    {
        get => _journalThruDate;
        set { this.RaiseAndSetIfChanged(ref _journalThruDate, value); ReloadJournal(); }
    }

    public ReactiveCommand<Unit, Unit> ClearJournalFiltersCommand { get; }

    // ── Transaction filters ───────────────────────────────────────────────────

    private string _txnItemFilter     = "";
    private string _txnDirectionFilter = "All";
    private string _txnLocationFilter = "";
    private string _txnOwnerFilter    = "";
    private string _txnDivFilter      = "";

    public IReadOnlyList<Choice<string>> DirectionOptions { get; } =
    [
        new("All",  FinanceText.DirAll),
        new("Buy",  FinanceText.DirBuy),
        new("Sell", FinanceText.DirSell),
    ];

    public string TxnItemFilter
    {
        get => _txnItemFilter;
        set { this.RaiseAndSetIfChanged(ref _txnItemFilter, value); _ = DebounceTxnAsync(); }
    }
    public Choice<string> TxnDirectionFilter
    {
        get => DirectionOptions.FirstOrDefault(o => o.Value == _txnDirectionFilter) ?? DirectionOptions[0];
        set
        {
            if (value is null) { this.RaisePropertyChanged(); return; }
            _txnDirectionFilter = value.Value;
            this.RaisePropertyChanged();
            ReloadTxn();
        }
    }
    public string TxnLocationFilter
    {
        get => _txnLocationFilter;
        set { this.RaiseAndSetIfChanged(ref _txnLocationFilter, value); _ = DebounceTxnAsync(); }
    }
    public string TxnOwnerFilter
    {
        get => _txnOwnerFilter;
        set { this.RaiseAndSetIfChanged(ref _txnOwnerFilter, value); _ = DebounceTxnAsync(); }
    }
    public string TxnDivFilter
    {
        get => _txnDivFilter;
        set { this.RaiseAndSetIfChanged(ref _txnDivFilter, value); _ = DebounceTxnAsync(); }
    }

    public ReactiveCommand<Unit, Unit> ClearTxnFiltersCommand { get; }

    // Reload helpers — reset to page 1 and re-query one grid; text filters are debounced.
    private void ReloadJournal() { if (_initialized) { JournalPager.Reset(); _ = LoadJournalPageAsync(); } }
    private void ReloadTxn()     { if (_initialized) { TxnPager.Reset();     _ = LoadTxnPageAsync(); } }

    private int _journalGen;
    private async Task DebounceJournalAsync()
    {
        if (!_initialized) return;
        int gen = ++_journalGen;
        try { await Task.Delay(350); } catch { return; }
        if (gen == _journalGen) ReloadJournal();
    }

    private int _txnGen;
    private async Task DebounceTxnAsync()
    {
        if (!_initialized) return;
        int gen = ++_txnGen;
        try { await Task.Delay(350); } catch { return; }
        if (gen == _txnGen) ReloadTxn();
    }

    // ── Status ────────────────────────────────────────────────────────────────

    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        private set => this.RaiseAndSetIfChanged(ref _isLoading, value);
    }

    private string _statusText = "";
    public string StatusText
    {
        get => _statusText;
        private set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    // ── Constructor ───────────────────────────────────────────────────────────

    public WalletViewModel(WalletLedger ledger, OwnerDirectory owners, AppErrorLogger errorLogger)
    {
        _ledger      = ledger;
        _owners      = owners;
        _errorLogger = errorLogger;

        Periods =
        [
            new(FinanceText.Last24Hours,  24),
            new(FinanceText.Last7Days,    168),
            new(FinanceText.Last30Days,   720),
            new(FinanceText.Last90Days,   2160),
        ];
        _selectedPeriod = Periods[2];

        JournalPager = new GridPager(LoadJournalPageAsync);
        TxnPager     = new GridPager(LoadTxnPageAsync);
        _selectedJournalSort = JournalSortOptions[0];
        _selectedTxnSort     = TxnSortOptions[0];

        RefreshCommand             = ReactiveCommand.CreateFromTask(LoadAsync);
        ClearJournalFiltersCommand = ReactiveCommand.Create(() =>
        {
            _journalTypeFilter  = ""; this.RaisePropertyChanged(nameof(JournalTypeFilter));
            _journalOwnerFilter = ""; this.RaisePropertyChanged(nameof(JournalOwnerFilter));
            _journalDivFilter   = ""; this.RaisePropertyChanged(nameof(JournalDivFilter));
            _journalFromDate    = null; this.RaisePropertyChanged(nameof(JournalFromDate));
            _journalThruDate    = null; this.RaisePropertyChanged(nameof(JournalThruDate));
            ReloadJournal();
        });
        ClearTxnFiltersCommand = ReactiveCommand.Create(() =>
        {
            _txnItemFilter      = ""; this.RaisePropertyChanged(nameof(TxnItemFilter));
            _txnDirectionFilter = "All"; this.RaisePropertyChanged(nameof(TxnDirectionFilter));
            _txnLocationFilter  = ""; this.RaisePropertyChanged(nameof(TxnLocationFilter));
            _txnOwnerFilter     = ""; this.RaisePropertyChanged(nameof(TxnOwnerFilter));
            _txnDivFilter       = ""; this.RaisePropertyChanged(nameof(TxnDivFilter));
            ReloadTxn();
        });
        _ = InitAsync();
    }

    // ── Initialisation ────────────────────────────────────────────────────────

    private async Task InitAsync()
    {
        _life.OnChanged(DataArea.Owners, () => _ = LoadOwnersAsync());
        await LoadOwnersAsync();
    }

    private async Task LoadOwnersAsync()
    {
        try
        {
            var chars = await _owners.CharactersAsync();
            var corps = await _owners.CorporationsAsync();

            var options = new List<WalletOwnerOption>
            {
                new(FinanceText.OwnerAllCharsCorps, null, null, false)
            };
            foreach (var c in chars)
                options.Add(new WalletOwnerOption(c.Name, c.Id, "character", false));
            foreach (var corp in corps)
                options.Add(new WalletOwnerOption($"{corp.Name} [{corp.Ticker}]", corp.Id, "corporation", true));

            ListSync.Sync(Owners, options, o => (o.OwnerType, o.OwnerId));
            // First load: everybody. After that the selection is the user's; only when the owner
            // they had picked is gone does it fall back to everybody.
            if (_selectedOwner is null || !Owners.Contains(_selectedOwner))
            {
                _selectedOwner = Owners[0];
                this.RaisePropertyChanged(nameof(SelectedOwner));
            }
        }
        catch (Exception ex)
        {
            _errorLogger.Log("WalletViewModel", "LoadOwnersAsync", ex);
            StatusText = AppErrorLogger.Line("Error preparing the wallet view", ex);
        }

        _initialized = true;
        await LoadAsync();
    }

    // ── Load ──────────────────────────────────────────────────────────────────

    private async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var owner  = _selectedOwner;
            var cutoff = AppClock.UtcNow.AddHours(-_selectedPeriod.Hours);

            StatusText = FinanceText.LoadingBalances;
            BalanceText = IskText.Short((decimal)await _ledger.BalanceAsync(KeyOf(owner))) + " ISK";

            StatusText = FinanceText.BuildingCharts;
            await BuildChartsAsync(owner, cutoff);

            if (owner?.IsCorp == true)
            {
                StatusText = FinanceText.LoadingDivisions;
                await LoadDivisionsAsync(owner);
            }
            else
            {
                DivisionRows.Clear();
            }

            StatusText = "";
        }
        catch (Exception ex)
        {
            _errorLogger.Log("WalletViewModel", "LoadAsync", ex);
            StatusText = AppErrorLogger.Line("Error loading wallet data", ex);
        }
        finally { IsLoading = false; }

        // The Journal and Market Transactions grids are independently server-side paged: on an
        // owner/period change reset both to page 1 and reload the first page.
        JournalPager.Reset();
        TxnPager.Reset();
        await LoadJournalPageAsync();
        await LoadTxnPageAsync();
    }

    // ── Journal page ────────────────────────────────────────────────────────────
    // Filters, sort and paging all run in SQL against the whole (owner + period) set, so they
    // apply to every row — not just a loaded window. Filter values are parameters; only computed
    // integers / the trusted sort expression are interpolated (hence the EF1002 suppression).
    private async Task LoadJournalPageAsync()
    {
        if (!_initialized) return;
        try
        {
            var owner  = _selectedOwner;
            var cutoff = AppClock.UtcNow.AddHours(-_selectedPeriod.Hours);
            var page = await _ledger.JournalPageAsync(
                new WalletJournalFilter(KeyOf(owner), cutoff, _journalTypeFilter, _journalOwnerFilter, _journalDivFilter,
                                        _journalFromDate is { } from ? UtcMidnight(from) : null,
                                        _journalThruDate is { } thru ? UtcMidnight(thru.AddDays(1)) : null),
                _selectedJournalSort.Sql, JournalPager.CurrentPage, GridPager.PageSize);
            JournalPager.TotalCount = page.Total;
            JournalPager.ClampToRange();
            JournalRows.Clear();
            foreach (var r in page.Entries) JournalRows.Add(new WalletJournalRowVm(r, page.OwnerNames, page.Divisions));
        }
        catch (Exception ex)
        {
            _errorLogger.Log("WalletViewModel", "LoadJournalPageAsync", ex);
            StatusText = AppErrorLogger.Line("Error loading the journal", ex);
        }
    }

    // Treats a picked calendar date as UTC midnight — a DateTimeOffset with a zero offset can't be
    // built directly from the Local-kind DateTime the date picker returns, so use components.
    private static DateTimeOffset UtcMidnight(DateTime d) =>
        new(d.Year, d.Month, d.Day, 0, 0, 0, TimeSpan.Zero);

    // ── Transactions page ─────────────────────────────────────────────────────────
    private async Task LoadTxnPageAsync()
    {
        if (!_initialized) return;
        try
        {
            var owner  = _selectedOwner;
            var cutoff = AppClock.UtcNow.AddHours(-_selectedPeriod.Hours);
            var page = await _ledger.TransactionPageAsync(
                new WalletTransactionFilter(KeyOf(owner), cutoff, _txnItemFilter,
                                            _txnDirectionFilter == "Buy" ? true : _txnDirectionFilter == "Sell" ? false : null,
                                            _txnLocationFilter, _txnOwnerFilter, _txnDivFilter),
                _selectedTxnSort.Sql, TxnPager.CurrentPage, GridPager.PageSize);
            TxnPager.TotalCount = page.Total;
            TxnPager.ClampToRange();

            // Item names in the interface language before the rows are built: at once in English,
            // and otherwise a wait for the one background load, the first time.
            await SdeNames.EnsureLoadedAsync();

            TransactionRows.Clear();
            foreach (var r in page.Entries)
                TransactionRows.Add(new WalletTransactionRowVm(r, page.TypeNames, page.OwnerNames, page.PlaceNames, page.Divisions));
        }
        catch (Exception ex)
        {
            _errorLogger.Log("WalletViewModel", "LoadTxnPageAsync", ex);
            StatusText = AppErrorLogger.Line("Error loading transactions", ex);
        }
    }

    private async Task BuildChartsAsync(WalletOwnerOption? owner, DateTimeOffset cutoff)
    {
        var byType = await _ledger.TotalsByTypeAsync(KeyOf(owner), cutoff);

        // The same categories as the Overview and the Income & Expense tool, each direction on
        // its own side — see WalletCategorizer. This used to be a third copy of that code.
        var cats = WalletCategorizer.Categorize(byType);
        decimal Of(string name, bool income) => cats.Where(c => c.Name == name && c.IsIncome == income).Sum(c => c.Amount);
        var mktSell      = Of(FinanceText.SliceMarketSales,       true);
        var npcBounty    = Of(FinanceText.SliceNpcBounties,       true);
        var contractInc  = Of(FinanceText.SliceContractSales,     true);
        var otherIncome  = Of(FinanceText.SliceOtherIncome,       true);
        var mktBuy       = Of(FinanceText.SliceMarketPurchases,   false);
        var contractExp  = Of(FinanceText.SliceContractPurchases, false);
        var brokerFees   = Of(FinanceText.SliceBrokerFees,        false);
        var txnTax       = Of(FinanceText.SliceTransactionTax,    false);
        var indyTax      = Of(FinanceText.SliceIndustryTax,       false);
        var otherExpense = Of(FinanceText.SliceOtherExpenses,     false);

        BuildPieCharts(mktSell, npcBounty, contractInc, otherIncome,
                       mktBuy, brokerFees, txnTax, indyTax, otherExpense, contractExp);
    }

    private void BuildPieCharts(
        decimal mktSell,   decimal npcBounty,  decimal contractInc, decimal otherIncome,
        decimal mktBuy,    decimal brokerFee,  decimal txnTax,      decimal indyTax,
        decimal otherExpense, decimal contractExp)
    {
        static ISeries Slice(string name, decimal value, SKColor color) =>
            new PieSeries<double>
            {
                Name            = name,
                Values          = [(double)value],
                Fill            = new SolidColorPaint(color),
                Stroke          = null,
                Pushout         = 3,
                InnerRadius     = 40,
                AnimationsSpeed = TimeSpan.Zero,
                EasingFunction  = null,
                ToolTipLabelFormatter = cp =>
                    $"{name}: {IskText.Short((decimal)cp.Coordinate.PrimaryValue)} ISK"
            };

        var incSlices = new List<ISeries>();
        if (mktSell     > 0) incSlices.Add(Slice(FinanceText.SliceMarketSales,      mktSell,     new SKColor(200, 168,  75)));
        if (npcBounty   > 0) incSlices.Add(Slice(FinanceText.SliceNpcBounties,      npcBounty,   new SKColor(110, 190, 100)));
        if (contractInc > 0) incSlices.Add(Slice(FinanceText.SliceContractSales,    contractInc, new SKColor( 91, 155, 213)));
        if (otherIncome > 0) incSlices.Add(Slice(FinanceText.SliceOtherIncome,      otherIncome, new SKColor(155, 120, 200)));

        var expSlices = new List<ISeries>();
        if (mktBuy      > 0) expSlices.Add(Slice(FinanceText.SliceMarketPurchases,   mktBuy,       new SKColor(200,  90,  90)));
        if (contractExp > 0) expSlices.Add(Slice(FinanceText.SliceContractPurchases, contractExp,  new SKColor(200, 120, 160)));
        if (brokerFee   > 0) expSlices.Add(Slice(FinanceText.SliceBrokerFees,        brokerFee,    new SKColor(220, 150,  60)));
        if (txnTax      > 0) expSlices.Add(Slice(FinanceText.SliceTransactionTax,    txnTax,       new SKColor(180, 180,  60)));
        if (indyTax     > 0) expSlices.Add(Slice(FinanceText.SliceIndustryTax,       indyTax,      new SKColor(100, 170, 200)));
        if (otherExpense > 0) expSlices.Add(Slice(FinanceText.SliceOtherExpenses,    otherExpense, new SKColor(160, 100, 120)));

        IncomeSeries   = incSlices.Count > 0 ? incSlices : [];
        ExpenseSeries  = expSlices.Count > 0 ? expSlices : [];
        HasIncomeData  = incSlices.Count > 0;
        HasExpenseData = expSlices.Count > 0;

        var incTotal = mktSell + npcBounty + contractInc + otherIncome;
        var expTotal = mktBuy + contractExp + brokerFee + txnTax + indyTax + otherExpense;
        IncomeTotalText  = incTotal  > 0 ? IskText.Short(incTotal)  + " ISK" : "";
        ExpenseTotalText = expTotal  > 0 ? IskText.Short(expTotal)  + " ISK" : "";
    }

    /// <summary>Whose wallet a choice is: null for everybody's.</summary>
    private static (string OwnerType, long OwnerId)? KeyOf(WalletOwnerOption? owner) =>
        owner is { OwnerId: { } id, OwnerType: { } type } ? (type, id) : null;

    private async Task LoadDivisionsAsync(WalletOwnerOption owner)
    {
        var (divNames, balances) = await _ledger.DivisionsAsync(owner.OwnerId!.Value);

        DivisionRows.Clear();
        for (int i = 1; i <= 7; i++)
        {
            if (!balances.ContainsKey(i) && !divNames.ContainsKey(i)) continue;
            divNames.TryGetValue(i, out var rawName);
            var name = string.IsNullOrWhiteSpace(rawName)
                ? (i == 1 ? FinanceText.MasterWallet : string.Format(FinanceText.DivisionNumbered, i))
                : rawName;
            var balance = balances.TryGetValue(i, out var b) ? b : 0m;
            DivisionRows.Add(new WalletDivisionRowVm(i, name, balance));
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────
}
