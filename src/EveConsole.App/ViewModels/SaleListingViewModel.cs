using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive.Linq;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EveConsole.Services;
using ReactiveUI.Reactive;
using EveConsole.Localization;

namespace EveConsole.ViewModels;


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
    /// <summary>Unique only together with <see cref="Kind"/>.</summary>
    public long   SaleId    { get; }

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
    public bool   HasCost { get; }
    public double CostRaw { get; }

    public SaleListingRowVm(SaleRowVm s, SaleCostBasis basis)
    {
        When = s.When; WhenSort = s.WhenSort; WhenText = s.WhenText;
        Buyer = s.Buyer; Item = s.Items;
        Owner = s.Owner; Location = s.Location;
        OwnerType = s.OwnerType; OwnerId = s.OwnerId; OwnerIsPersonal = s.OwnerIsPersonal; Kind = s.Kind; SaleId = s.SaleId;
        LocationId = s.LocationId; LocationIsStation = s.LocationIsStation;
        BuyerId = s.BuyerId; BuyerKind = s.BuyerKind; TypeId = s.TypeId;

        // "Revelation +3 more items" is a link and a plain tail. Only the named type has an id
        // behind it; the rest of the contract is not on this row, so making the whole cell a link
        // would promise a page for items it cannot identify.
        var several = s.ItemMore > 0 && s.ItemHead.Length > 0;
        ItemName  = several ? s.ItemHead : Item;
        ItemExtra = several ? " " + Plurals.Format(SalesText.ResourceManager, nameof(SalesText.MoreItemsTailOther), s.ItemMore) : "";
        AmountRaw = s.TotalRaw; Amount = MarketFmt.Isk(s.TotalRaw);

        if (s.CostOn(basis) is double c)
        {
            var profit = s.KeptRaw - c;
            HasCost = true; CostRaw = c;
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

    private readonly SalesHistory   _sales;
    private readonly AppErrorLogger _errorLogger;
    private readonly SaleCostBasis  _basis;
    private readonly MarketDetailsService _market;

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

    private SaleListingRowVm? _selectedRow;
    public SaleListingRowVm? SelectedRow
    {
        get => _selectedRow;
        // The grid lets go of its row while the list is filled again.
        set { if (_filling) return; this.RaiseAndSetIfChanged(ref _selectedRow, value); ShowPicked(); }
    }
    private bool _filling;

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the sale picked, beside the list; null with none picked.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }
    private (string Kind, long SaleId)? _detailsOf;

    private void ShowPicked()
    {
        var sale = _selectedRow is { } row ? _all.FirstOrDefault(s => s.Kind == row.Kind && s.SaleId == row.SaleId) : null;
        if (sale is null || _selectedRow is not { } r) { _detailsOf = null; Details = null; return; }
        // The same sale read again: its figures may have changed, the panel and its chart stay.
        if (Details is { } shown && _detailsOf == (r.Kind, r.SaleId)) { shown.Groups = DetailsOf(r, sale); return; }
        _detailsOf = (r.Kind, r.SaleId);
        Details = new(r.TypeId, r.Item, () => SelectedRow = null) { Under = $"{sale.KindText} · {r.WhenText}", Groups = DetailsOf(r, sale) };
        _ = ReadPricesAsync(Details, r);
    }

    private List<RowDetailGroup> DetailsOf(SaleListingRowVm r, SaleRowVm s)
    {
        var cost  = s.CostOn(_basis);
        var tone  = cost is null ? FigureTone.Plain : r.ProfitRaw >= 0 ? FigureTone.Good : FigureTone.Bad;
        var units = s.Parts.Count == 1 ? s.Parts[0].Quantity : 0;
        List<RowDetailLine> sale = [];
        void Say(string label, string value, FigureTone of = FigureTone.Plain) { if (value.Length > 0) sale.Add(new(label, value, of)); }
        Say(SalesText.ColOwner,    r.Owner);
        Say(SalesText.ColBuyer,    r.Buyer);
        Say(SalesText.ColLocation, r.Location);
        Say(SalesText.ColUnits,    units > 0 ? s.Units : "");
        Say(SalesText.DetailEach,  units > 1 ? IskText.Exact(s.TotalRaw / units) : "");
        Say(SalesText.ColAmount,   IskText.Exact(s.TotalRaw));
        Say(SalesText.ColFees,     IskText.Exact(s.FeesRaw));
        Say(_basis == SaleCostBasis.BuildCost ? SalesText.ColBuildCost : MarketText.ColMarketValue, cost is { } c ? IskText.Exact(c) : "—");
        Say(SalesText.ColProfit,   cost is null ? "—" : IskText.Exact(r.ProfitRaw), tone);
        Say(SalesText.ColProfit2,  r.ProfitPct, tone);
        List<RowDetailGroup> groups = [new(SalesText.DetailThisSale, sale)];
        if (SalesTrackerViewModel.SoldIn(s) is { } sold) groups.Add(sold);
        return groups;
    }

    private async Task ReadPricesAsync(RowDetailsViewModel details, SaleListingRowVm r)
    {
        if (r.LocationId <= 0 || r.TypeId <= 0) return;
        try
        {
            if (await Task.Run(() => _market.PricesAtAsync(r.LocationId, r.TypeId, RowDetailsViewModel.ChartDays)) is { } prices)
                details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errorLogger.Log(nameof(SaleListingViewModel), nameof(ReadPricesAsync), ex); }
    }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What the sales listed come to.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    /// <summary>Profit is of the sales whose cost is known, and its share is of that cost, as in the columns.</summary>
    private static List<HeadlineFigure> HeadlineOf(List<SaleListingRowVm> rows)
    {
        if (rows.Count == 0) return [];
        List<HeadlineFigure> figures = [new(SalesText.ColSales, IskText.Short(rows.Sum(r => r.AmountRaw)))];
        var costed = rows.Where(r => r.HasCost).ToList();
        if (costed.Count == 0) return figures;

        var profit = costed.Sum(r => r.ProfitRaw);
        var cost   = costed.Sum(r => r.CostRaw);
        var tone   = profit < 0 ? FigureTone.Bad : FigureTone.Good;
        var tip    = costed.Count < rows.Count ? string.Format(SalesText.UncostedNote, rows.Count - costed.Count) : null;
        figures.Add(new(SalesText.ColProfit, IskText.Short(profit), tone) { Tip = tip });
        if (cost > 0) figures.Add(new(SalesText.ColProfit2, $"{profit / cost * 100:N1}%", tone) { Tip = tip });
        if (costed.Where(r => r.TypeId > 0).GroupBy(r => r.TypeId).Select(g => (g.First().ItemName, g.Key, Profit: g.Sum(r => r.ProfitRaw))).OrderByDescending(g => g.Profit).FirstOrDefault() is { Profit: > 0 } best)
            figures.Add(new(MarketText.HeadBestItem, best.ItemName) { TypeId = best.Key, Gain = IskText.Short(best.Profit) });
        return figures;
    }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    public SaleListingViewModel(SalesHistory sales, AppErrorLogger errorLogger, MarketDetailsService market, SaleCostBasis basis)
    {
        _sales       = sales;
        _errorLogger = errorLogger;
        _basis       = basis;
        _market      = market;
        Title = basis == SaleCostBasis.BuildCost ? SalesText.TitleSaleListingBuild : SalesText.TitleSaleListingMarket;

        _selectedOwner = OwnerOptions[1];
        _selectedType  = SaleTypeOptions[0];
        _dateFrom      = AppClock.UtcDateTime.AddDays(-90).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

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
        _dateFrom = AppClock.UtcDateTime.AddDays(-days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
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
            var result = await _sales.LoadAsync();
            BuildOwnerOptions(result.Chars, result.Corps);
            _all.Clear();

            // These tools price future listings off past margins, so a sale the user has said
            // was not for profit has no business in them.
            _all.AddRange(result.Sales.Where(s => !s.NotForProfit).Select(SaleRowVm.Of));
            ApplyFilters();
        }
        catch (Exception ex)
        {
            _errorLogger.Log("SaleListingViewModel", "Load", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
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
        var picked = _selectedRow is { } p ? (p.Kind, p.SaleId) : default;
        _filling = true;
        Rows.Clear();
        foreach (var r in list) Rows.Add(r);
        _filling    = false;
        Headline    = HeadlineOf(list);
        SelectedRow = list.FirstOrDefault(r => (r.Kind, r.SaleId) == picked);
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
