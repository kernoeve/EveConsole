using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive.Linq;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EveConsole.Data;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

public enum SaleCostBasis { BuildCost, MarketValue }

// One row on a Sale Listing tool: Date, Buyer, Item, Amount, Profit, Profit %. Profit is measured
// against build cost or market value depending on the tool; positive is green, negative red.
public class SaleListingRowVm : ReactiveObject
{
    private Bitmap? _icon;
    /// <summary>The named item's picture, once the batch that fetches them has it.</summary>
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
    public Task LoadIconAsync() => ItemIcons.LoadAsync(TypeId, bmp => Icon = bmp);

    public DateTimeOffset When { get; }
    public long   WhenSort { get; }
    public string WhenText { get; }
    public string Buyer    { get; }
    public string Item     { get; }
    /// <summary>The item cell split in two: the named type, which links, and the "+3 more items"
    /// tail, which does not.</summary>
    public string ItemName  { get; }
    public string ItemExtra { get; }
    public string Owner    { get; }
    public string Location { get; }
    public string OwnerType { get; }
    public long   OwnerId   { get; }
    public bool   OwnerIsPersonal { get; }
    public string Kind      { get; }

    // ── Where each name goes when clicked ─────────────────────────────────────
    //
    // Copied off the source row rather than kept as a reference to it: a listing row outlives the
    // sales load it was built from, and holding the whole SaleRowVm to reach four ids would keep
    // every sale in the period alive for as long as the tool is open.
    public long       LocationId        { get; }
    /// <summary>NPC station rather than player structure — the two have different browsers.</summary>
    public bool       LocationIsStation { get; }
    public long       BuyerId           { get; }
    public EntityKind BuyerKind         { get; }
    public int        TypeId            { get; }

    public bool HasOwnerLink    => OwnerId    > 0 && Owner.Length    > 0;
    public bool HasLocationLink => LocationId > 0 && Location.Length > 0;
    public bool HasBuyerLink    => BuyerId    > 0 && Buyer.Length    > 0;
    public bool HasItemLink     => TypeId     > 0;

    public void OpenOwner() => EntityNavigator.Instance.Entity(
        OwnerType == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot, OwnerId);

    /// <summary>A station goes to the entity browser, a player structure to its own tool.</summary>
    public void OpenLocation()
    {
        if (LocationIsStation) EntityNavigator.Instance.Entity(EntityKind.Station, LocationId);
        else                   EntityNavigator.Instance.Structure(LocationId);
    }

    public void OpenBuyer() => EntityNavigator.Instance.Entity(BuyerKind, BuyerId);

    /// <summary>The item itself. On a multi-item contract the cell reads "Foo +3 more items";
    /// only the name is the link, because the "+3" stands for a list the row does not carry.</summary>
    public void OpenItem()  => EntityNavigator.Instance.Item(TypeId);

    public string Amount    { get; } public double AmountRaw    { get; }
    public string Profit    { get; } public double ProfitRaw    { get; }
    public string ProfitPct { get; } public double ProfitPctRaw { get; }
    public IBrush ProfitBrush { get; }

    public SaleListingRowVm(SaleRowVm s, SaleCostBasis basis)
    {
        When = s.When; WhenSort = s.WhenSort; WhenText = s.WhenText;
        Buyer = s.Buyer; Item = s.Items;
        Owner = s.Owner; Location = s.Location;
        OwnerType = s.OwnerType; OwnerId = s.OwnerId; OwnerIsPersonal = s.OwnerIsPersonal; Kind = s.Kind;
        LocationId = s.LocationId; LocationIsStation = s.LocationIsStation;
        BuyerId = s.BuyerId; BuyerKind = s.BuyerKind; TypeId = s.TypeId;

        // "Revelation +3 more items" is a link and a plain tail. Only the named type has an id
        // behind it; the rest of the contract is not on this row, so making the whole cell a link
        // would promise a page for items it cannot identify.
        var several = s.ItemMore > 0 && s.ItemHead.Length > 0;
        ItemName  = several ? s.ItemHead : Item;
        ItemExtra = several ? " " + Plurals.Format(SalesText.ResourceManager, nameof(SalesText.MoreItemsTailOther), s.ItemMore) : "";
        AmountRaw = s.TotalRaw; Amount = MarketFmt.Isk(s.TotalRaw);

        // Same fallback as the Sales Tracker: a mineral or a meta module has no build cost, and
        // without this the build-basis listing simply omits everything that is not manufactured.
        var cost = basis == SaleCostBasis.BuildCost
            ? s.BuildOrNull ?? s.MarketOrNull
            : s.MarketOrNull;
        if (cost is double c)
        {
            var profit = s.TotalRaw - c;
            ProfitRaw = profit; Profit = MarketFmt.Isk(profit);
            var pct = c != 0 ? profit / c * 100 : (double?)null;
            ProfitPctRaw = pct ?? double.MinValue;
            ProfitPct    = pct is double pp ? $"{pp:N1}%" : "—";
            ProfitBrush  = profit >= 0 ? ProfitBrushes.Green : ProfitBrushes.Red;
        }
        else
        {
            ProfitRaw = double.MinValue; Profit = "—";
            ProfitPctRaw = double.MinValue; ProfitPct = "—";
            ProfitBrush = ProfitBrushes.Gray;
        }
    }
}

// Sale Listing tool — a focused sales grid (Date / Buyer / Item / Amount / Profit / Profit %) with
// profit measured against build cost or market value. Two instances are registered (one per basis).
public class SaleListingViewModel : ReactiveObject, IDisposable
{
    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AppErrorLogger      _errorLogger;
    private readonly CorpActivityService _names;
    private readonly SaleCostBasis       _basis;

    private readonly List<SaleRowVm> _all = new();
    public ObservableCollection<SaleListingRowVm> Rows { get; } = new();

    public string Title { get; }

    // Wired by MainWindowViewModel — opens the Sales Tracker tool from the header link.
    public Action? OpenSalesTracker { get; set; }

    // ── Filters (same as Sales Tracker) ─────────────────────────────────────────
    public ObservableCollection<SalesOwnerOption> OwnerOptions { get; } =
    [
        new(SalesText.OwnerAll,                   OwnerScope.All),
        new(SalesText.OwnerCharsAndPersonalCorps, OwnerScope.CharsAndPersonalCorps),
    ];
    private SalesOwnerOption _selectedOwner;
    public SalesOwnerOption SelectedOwner
    {
        get => _selectedOwner;
        set
        {
            // A detaching ComboBox sets null; that is not a choice, and must not reset the filter.
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _selectedOwner, value);
            ApplyFilters();
        }
    }

    public IReadOnlyList<SalesTypeOption> SaleTypeOptions { get; } =
    [
        new(SalesText.TypeAll,          null),
        new(SalesText.SaleTypeMarket,   "Market"),
        new(SalesText.SaleTypeContract, "Contract"),
    ];
    private SalesTypeOption _selectedType;
    public SalesTypeOption SelectedType
    {
        get => _selectedType;
        set
        {
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _selectedType, value);
            ApplyFilters();
        }
    }

    private string _dateFrom;
    public string DateFrom { get => _dateFrom; set { this.RaiseAndSetIfChanged(ref _dateFrom, value); ApplyFilters(); } }
    private string _dateThru = "";
    public string DateThru { get => _dateThru; set { this.RaiseAndSetIfChanged(ref _dateThru, value); ApplyFilters(); } }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    public SaleListingViewModel(IDbContextFactory<AppDbContext> dbFactory, AppErrorLogger errorLogger,
        CorpActivityService names, SaleCostBasis basis)
    {
        _dbFactory   = dbFactory;
        _errorLogger = errorLogger;
        _names       = names;
        _basis       = basis;
        Title = basis == SaleCostBasis.BuildCost ? SalesText.TitleSaleListingBuild : SalesText.TitleSaleListingMarket;

        _selectedOwner = OwnerOptions[1];
        _selectedType  = SaleTypeOptions[0];
        _dateFrom      = AppClock.UtcDateTime.AddDays(-90).ToString("yyyy-MM-dd");

        _life.Keep(Observable.Interval(TimeSpan.FromMinutes(5))
            .ObserveOnUi("SaleListing.AutoRefresh")
            .Subscribe(tick => { _ = LoadAsync(); }));

        // Characters or corporations added or removed: read again now, not at the next tick.
        _life.OnChanged(DataArea.Owners, () => _ = LoadAsync());

        _ = LoadAsync();
    }

    // Set the date window to the last N days (driven by the Overview period dropdown when this
    // VM is embedded as an Overview section). Data is loaded once and filtered in memory.
    public void SetPeriodDays(int days)
    {
        _dateThru = "";
        _dateFrom = AppClock.UtcDateTime.AddDays(-days).ToString("yyyy-MM-dd");
        this.RaisePropertyChanged(nameof(DateFrom));
        this.RaisePropertyChanged(nameof(DateThru));
        ApplyFilters();
    }

    private async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusText = CommonText.Loading;
        try
        {
            var result = await SalesQuery.LoadAsync(_dbFactory, _names, _errorLogger);
            BuildOwnerOptions(result.Chars, result.Corps);
            _all.Clear();

            // These tools price future listings off past margins, so a sale the user has said
            // was not for profit has no business in them.
            _all.AddRange(result.Rows.Where(r => !r.NotForProfit));
            ApplyFilters();
        }
        catch (Exception ex)
        {
            _errorLogger.Log("SaleListingViewModel", "Load", ex);
            StatusText = AppErrorLogger.Line("Error loading sales", ex);
        }
        finally { IsLoading = false; }
    }

    private void ApplyFilters()
    {
        IEnumerable<SaleRowVm> q = _all;

        q = _selectedOwner?.Scope switch
        {
            OwnerScope.CharsAndPersonalCorps => q.Where(r => r.OwnerType == "character" || (r.OwnerType == "corporation" && r.OwnerIsPersonal)),
            OwnerScope.Specific              => q.Where(r => r.OwnerType == _selectedOwner.OwnerType && r.OwnerId == _selectedOwner.OwnerId),
            _                                => q,
        };

        if (_selectedType?.Kind is string kind)
            q = q.Where(r => r.Kind == kind);

        if (TryDate(_dateFrom, out var from)) q = q.Where(r => r.When.UtcDateTime.Date >= from);
        if (TryDate(_dateThru, out var thru)) q = q.Where(r => r.When.UtcDateTime.Date <= thru);

        var list = q.Select(r => new SaleListingRowVm(r, _basis)).ToList();
        Rows.Clear();
        foreach (var r in list) Rows.Add(r);
        _ = Task.WhenAll(list.Select(r => r.LoadIconAsync()));   // one batch, off the cache after the first time
        StatusText = list.Count == 0 ? SalesText.NoSalesMatch : Plurals.Format(SalesText.ResourceManager, nameof(SalesText.SalesCountOther), list.Count);
    }

    private static bool TryDate(string s, out DateTime date)
    {
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        { date = d.Date; return true; }
        date = default; return false;
    }

    // Every tracked character and corporation, after the fixed choices at the top. Followed on
    // every load, in place (ListSync): one added since appears without a restart, and the owner
    // picked stays picked — unless it is the one removed, when the filter falls back to the default.
    private void BuildOwnerOptions(IReadOnlyList<(long Id, string Name)> chars, IReadOnlyList<(long Id, string Name)> corps)
    {
        var wanted = OwnerOptions.Where(o => o.Scope != OwnerScope.Specific).ToList();
        wanted.AddRange(chars.OrderBy(c => c.Name).Select(c => new SalesOwnerOption(c.Name, OwnerScope.Specific, c.Id, "character")));
        wanted.AddRange(corps.OrderBy(c => c.Name).Select(c => new SalesOwnerOption(c.Name, OwnerScope.Specific, c.Id, "corporation")));
        ListSync.Sync(OwnerOptions, wanted, o => (o.Scope, o.OwnerType, o.OwnerId));

        if (!OwnerOptions.Contains(_selectedOwner))
        {
            _selectedOwner = OwnerOptions[1];
            this.RaisePropertyChanged(nameof(SelectedOwner));
        }
    }
}
