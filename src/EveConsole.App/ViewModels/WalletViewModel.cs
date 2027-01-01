using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI.Reactive;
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

    /// <summary>Which entry it is: the same one can be in two wallets of the user's.</summary>
    public (long, long, int?) Key { get; }
    public string   Reason { get; }
    public decimal? Tax    { get; }

    public bool HasOwnerLink => _ownerId > 0 && OwnerText.Length > 0;
    public void OpenOwner() => EntityNavigator.Instance.Entity(
        _ownerType == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot, _ownerId);

    public WalletJournalRowVm(WalletJournalEntry e,
        IReadOnlyDictionary<long, string>        ownerNames,
        IReadOnlyDictionary<(long, int), string> divisionNames)
    {
        Key          = (e.EsiId, e.OwnerId, e.Division);
        Reason       = e.Description is null ? "" : e.Reason ?? "";   // without a description the reason is shown as one
        Tax          = e.Tax;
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

    public int  TypeId     => _typeId;
    public long LocationId => _locationId;
    public (long, long) Key { get; }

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
        Key          = (t.TransactionId, t.OwnerId);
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
    private readonly MarketDetailsService _market;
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

    // ── What it comes to ──────────────────────────────────────────────────────

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What the owner has, and what came in and went out over the period.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(decimal balance, decimal income, decimal expenses, string period)
    {
        var net = income - expenses;
        return
        [
            new(FinanceText.ColBalance, IskText.Short(balance)),
            new(FinanceText.Income,     IskText.Short(income)) { Tip = period },
            new(FinanceText.Expenses,   IskText.Short(expenses)) { Tip = period },
            new(FinanceText.HeadNet,    IskText.Short(net), net > 0 ? FigureTone.Good : net < 0 ? FigureTone.Bad : FigureTone.Plain) { Tip = period },
        ];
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

    // ── The row picked ────────────────────────────────────────────────────────

    private bool _filling;   // a page being put in lets go of the row picked

    private WalletJournalRowVm? _selectedJournal;
    public WalletJournalRowVm? SelectedJournal
    {
        get => _selectedJournal;
        set
        {
            if (_filling) return;
            var same = value is not null && _selectedJournal?.Key == value.Key;
            this.RaiseAndSetIfChanged(ref _selectedJournal, value);
            if (!same || JournalDetails is null) JournalDetails = value is null ? null : DetailsOf(value);
        }
    }

    private RowDetailsViewModel? _journalDetails;
    /// <summary>The whole of the entry picked, beside the journal; null with none picked.</summary>
    public RowDetailsViewModel? JournalDetails { get => _journalDetails; private set => this.RaiseAndSetIfChanged(ref _journalDetails, value); }

    private RowDetailsViewModel DetailsOf(WalletJournalRowVm r)
    {
        List<RowDetailLine> lines =
        [
            new(FinanceText.ColAmount,          $"{r.AmountRaw:+#,0.00;-#,0.00;0} ISK", r.AmountRaw < 0 ? FigureTone.Bad : FigureTone.Good),
            new(FinanceText.DetailBalanceAfter, $"{r.BalanceRaw:N2} ISK"),
        ];
        if (r.Tax is { } tax and not 0)  lines.Add(new(FinanceText.DetailTax,    $"{tax:N2} ISK"));
        if (r.OwnerText.Length > 0)      lines.Add(new(FinanceText.ColOwner,     r.OwnerText) { Open = r.HasOwnerLink ? r.OpenOwner : null });
        if (r.DivisionText.Length > 0)   lines.Add(new(FinanceText.DetailDivision, r.DivisionText));
        if (r.Reason.Length > 0)         lines.Add(new(FinanceText.DetailReason, r.Reason));
        return new(0, r.RefTypeText, () => SelectedJournal = null) { Under = r.DateText, Text = r.Description, Groups = [new(FinanceText.DetailThisEntry, lines)] };
    }

    private WalletTransactionRowVm? _selectedTxn;
    public WalletTransactionRowVm? SelectedTxn
    {
        get => _selectedTxn;
        set
        {
            if (_filling) return;
            var same = value is not null && _selectedTxn?.Key == value.Key;
            this.RaiseAndSetIfChanged(ref _selectedTxn, value);
            if (same && TxnDetails is not null) return;
            TxnDetails = value is null ? null : DetailsOf(value);
            if (value is not null) _ = ReadPricesAsync(TxnDetails!, value);
        }
    }

    private RowDetailsViewModel? _txnDetails;
    /// <summary>What is known about the transaction picked and its item; null with none picked.</summary>
    public RowDetailsViewModel? TxnDetails { get => _txnDetails; private set => this.RaiseAndSetIfChanged(ref _txnDetails, value); }

    private RowDetailsViewModel DetailsOf(WalletTransactionRowVm r)
    {
        var bought = r.TotalRaw < 0;
        List<RowDetailLine> lines =
        [
            new(bought ? MarketText.HeadBought : MarketText.HeadSold, r.Quantity),
            new(FinanceText.ColUnitPrice, $"{r.UnitPriceRaw:N2} ISK"),
            new(FinanceText.ColTotal,     $"{Math.Abs(r.TotalRaw):N2} ISK", bought ? FigureTone.Bad : FigureTone.Good),
        ];
        if (r.LocationName.Length > 0) lines.Add(new(FinanceText.ColLocation, r.LocationName) { Open = r.HasLocationLink ? r.OpenLocation : null });
        if (r.OwnerText.Length > 0)    lines.Add(new(FinanceText.ColOwner,    r.OwnerText)    { Open = r.HasOwnerLink ? r.OpenOwner : null });
        if (r.DivisionText.Length > 0) lines.Add(new(FinanceText.DetailDivision, r.DivisionText));
        return new(r.TypeId, r.TypeName, () => SelectedTxn = null) { Under = r.DateText, Groups = [new(FinanceText.DetailThisTransaction, lines)] };
    }

    private async Task ReadPricesAsync(RowDetailsViewModel details, WalletTransactionRowVm r)
    {
        try
        {
            // Off the UI thread: SQLite answers on whatever thread asks.
            if (await Task.Run(() => _market.PricesAtAsync(r.LocationId, r.TypeId, RowDetailsViewModel.ChartDays)) is { } prices)
                details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errorLogger.Log(nameof(WalletViewModel), nameof(ReadPricesAsync), ex); }
    }

    /// <summary>How many of the filters under More filters are doing something.</summary>
    public int JournalMoreInUse => Set(_journalOwnerFilter) + Set(_journalDivFilter) + (_journalFromDate is null ? 0 : 1) + (_journalThruDate is null ? 0 : 1);
    public int TxnMoreInUse     => Set(_txnLocationFilter) + Set(_txnOwnerFilter) + Set(_txnDivFilter);
    private static int Set(string filter) => string.IsNullOrWhiteSpace(filter) ? 0 : 1;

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
        set { this.RaiseAndSetIfChanged(ref _journalOwnerFilter, value); this.RaisePropertyChanged(nameof(JournalMoreInUse)); _ = DebounceJournalAsync(); }
    }
    public string JournalDivFilter
    {
        get => _journalDivFilter;
        set { this.RaiseAndSetIfChanged(ref _journalDivFilter, value); this.RaisePropertyChanged(nameof(JournalMoreInUse)); _ = DebounceJournalAsync(); }
    }
    public DateTime? JournalFromDate
    {
        get => _journalFromDate;
        set { this.RaiseAndSetIfChanged(ref _journalFromDate, value); this.RaisePropertyChanged(nameof(JournalMoreInUse)); ReloadJournal(); }
    }
    public DateTime? JournalThruDate
    {
        get => _journalThruDate;
        set { this.RaiseAndSetIfChanged(ref _journalThruDate, value); this.RaisePropertyChanged(nameof(JournalMoreInUse)); ReloadJournal(); }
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
        set { this.RaiseAndSetIfChanged(ref _txnLocationFilter, value); this.RaisePropertyChanged(nameof(TxnMoreInUse)); _ = DebounceTxnAsync(); }
    }
    public string TxnOwnerFilter
    {
        get => _txnOwnerFilter;
        set { this.RaiseAndSetIfChanged(ref _txnOwnerFilter, value); this.RaisePropertyChanged(nameof(TxnMoreInUse)); _ = DebounceTxnAsync(); }
    }
    public string TxnDivFilter
    {
        get => _txnDivFilter;
        set { this.RaiseAndSetIfChanged(ref _txnDivFilter, value); this.RaisePropertyChanged(nameof(TxnMoreInUse)); _ = DebounceTxnAsync(); }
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

    public WalletViewModel(WalletLedger ledger, OwnerDirectory owners, MarketDetailsService market, AppErrorLogger errorLogger)
    {
        _ledger      = ledger;
        _owners      = owners;
        _market      = market;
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
            this.RaisePropertyChanged(nameof(JournalMoreInUse));
            ReloadJournal();
        });
        ClearTxnFiltersCommand = ReactiveCommand.Create(() =>
        {
            _txnItemFilter      = ""; this.RaisePropertyChanged(nameof(TxnItemFilter));
            _txnDirectionFilter = "All"; this.RaisePropertyChanged(nameof(TxnDirectionFilter));
            _txnLocationFilter  = ""; this.RaisePropertyChanged(nameof(TxnLocationFilter));
            _txnOwnerFilter     = ""; this.RaisePropertyChanged(nameof(TxnOwnerFilter));
            _txnDivFilter       = ""; this.RaisePropertyChanged(nameof(TxnDivFilter));
            this.RaisePropertyChanged(nameof(TxnMoreInUse));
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
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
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
            var balance = (decimal)await _ledger.BalanceAsync(KeyOf(owner));

            StatusText = FinanceText.BuildingCharts;
            var period = _selectedPeriod.ToString();
            var (income, expenses) = await BuildChartsAsync(owner, cutoff);
            Headline = HeadlineOf(balance, income, expenses, period);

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
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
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
            var picked = _selectedJournal?.Key;
            _filling = true;
            try
            {
                JournalRows.Clear();
                foreach (var r in page.Entries) JournalRows.Add(new WalletJournalRowVm(r, page.OwnerNames, page.Divisions));
            }
            finally { _filling = false; }
            SelectedJournal = picked is null ? null : JournalRows.FirstOrDefault(r => r.Key == picked);
        }
        catch (Exception ex)
        {
            _errorLogger.Log("WalletViewModel", "LoadJournalPageAsync", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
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

            var picked = _selectedTxn?.Key;
            _filling = true;
            try
            {
                TransactionRows.Clear();
                foreach (var r in page.Entries)
                    TransactionRows.Add(new WalletTransactionRowVm(r, page.TypeNames, page.OwnerNames, page.PlaceNames, page.Divisions));
            }
            finally { _filling = false; }
            SelectedTxn = picked is null ? null : TransactionRows.FirstOrDefault(r => r.Key == picked);
        }
        catch (Exception ex)
        {
            _errorLogger.Log("WalletViewModel", "LoadTxnPageAsync", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
        }
    }

    private async Task<(decimal Income, decimal Expenses)> BuildChartsAsync(WalletOwnerOption? owner, DateTimeOffset cutoff)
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

        return BuildPieCharts(mktSell, npcBounty, contractInc, otherIncome,
                              mktBuy, brokerFees, txnTax, indyTax, otherExpense, contractExp);
    }

    private (decimal Income, decimal Expenses) BuildPieCharts(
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
        return (incTotal, expTotal);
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
