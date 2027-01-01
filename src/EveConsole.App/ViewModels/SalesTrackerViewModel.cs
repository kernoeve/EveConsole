using EveConsole.Themes;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive.Linq;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EveConsole.Controls;
using EveConsole.Services;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI.Reactive;
using SkiaSharp;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>How wide a bucket the summary charts group into.</summary>
public sealed record SalesGrain(string Label, string Key)
{
    public override string ToString() => Label;
}

// Shared profit-colour brushes for the sales grids.
internal static class ProfitBrushes
{
    public static readonly IBrush Green = new SolidColorBrush(Color.Parse("#4caf50"));
    public static readonly IBrush Red   = new SolidColorBrush(Color.Parse("#e05252"));
    public static readonly IBrush Gray  = new SolidColorBrush(Color.Parse("#888899"));
}

// One sale on the Sales Tracker grid (a market transaction or a contract sale).
// ReactiveObject so the main grid's Profit columns refresh live when the cost basis changes.
public class SaleRowVm : ReactiveObject
{
    /// <summary>A sale of several items: the first item's name and how many more there are, so
    /// a screen can make the name a link and the rest plain. ⚠️ Not found by splitting Items: its
    /// words and their order are the translation's.</summary>
    public string ItemHead { get; init; } = "";
    public int    ItemMore { get; init; }

    private Bitmap? _icon;
    /// <summary>The named item's picture, once the batch that fetches them has it.</summary>
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
    public Task LoadIconAsync() => ItemIcons.LoadAsync(TypeId, bmp => Icon = bmp);

    public DateTimeOffset When { get; }
    public long   WhenSort { get; }
    public string WhenText { get; }
    public string Kind      { get; }   // "Market" or "Contract"
    public string KindText  => Kind == "Contract" ? SalesText.SaleTypeContract : SalesText.SaleTypeMarket;

    /// <summary>
    /// Opens the contract this sale came from, in the Contracts tool.
    ///
    /// <para>Does nothing for a market sale: <see cref="SaleId"/> is a wallet transaction id
    /// there, and passing one to the contract lookup would open somebody else's contract.</para>
    /// </summary>
    public void OpenContract()
    {
        if (Kind == "Contract" && SaleId is > 0 and <= int.MaxValue)
            EntityNavigator.Instance.Contract((int)SaleId);
    }

    /// <summary>
    /// The contract behind this sale, named the way the Order Tracker names it: the description
    /// typed on it and its id, or just the id when it carries no description.
    ///
    /// <para>Empty for a market sale. An order filling against whoever is buying has no contract
    /// and no message from either side.</para>
    /// </summary>
    public string Contract { get; } = "";

    /// <summary>Whether <see cref="Contract"/> is something the Contracts tool can open.</summary>
    public bool HasContractLink => Kind == "Contract" && SaleId is > 0 and <= int.MaxValue;

    /// <summary>
    /// Tags on this sale — the same list orders use, and the same tags where the two share a
    /// contract. See OrderLabelService.
    /// </summary>
    public IReadOnlyList<string> LabelList { get; private set; } = [];

    /// <summary>The same labels as coloured chips, drawn exactly as the Order Tracker draws them.</summary>
    public List<LabelChip> LabelChips { get; private set; } = [];

    /// <summary>The column's text — the tags, comma-separated — which is what a copied row carries.</summary>
    public string Labels => string.Join(", ", LabelList);

    public void SetLabels(IReadOnlyList<string> labels)
    {
        LabelList  = labels;
        LabelChips = LabelPalette.Chips(labels);
    }

    /// <summary>Wallet transaction id for a market sale, contract id for a contract sale.
    /// Unique only together with <see cref="Kind"/>.</summary>
    public long SaleId { get; }

    /// <summary>
    /// Marked by the user as not a profit-making sale. Such rows are left out of every profit
    /// figure — the rollups here, the Sale Listing tools, the Overview — and appear in the grid
    /// below only when it is asked to show them.
    /// </summary>
    private bool _notForProfit;
    public bool NotForProfit
    {
        get => _notForProfit;
        set
        {
            this.RaiseAndSetIfChanged(ref _notForProfit, value);
            this.RaisePropertyChanged(nameof(NotForProfitMark));
        }
    }

    /// <summary>A marker in the grid's first column, so a shown-but-not-counted row is obvious.</summary>
    public string NotForProfitMark => NotForProfit ? "∅" : "";
    public string OwnerType { get; }   // "character" or "corporation" (for filtering)
    public long   OwnerId   { get; }
    public bool   OwnerIsPersonal { get; }
    public string Owner    { get; }
    public string Location { get; }
    public string Buyer    { get; }
    public string Items    { get; }
    public string Units    { get; }
    public string Total  { get; } public double TotalRaw  { get; }
    public string Build  { get; } public double BuildRaw  { get; }
    public string Market { get; } public double MarketRaw { get; }
    /// <summary>What the lot cost to buy. "*" marks one that is market value, all or in part: see <see cref="Sale.AcquiredGaps"/>.</summary>
    public string Acquired { get; } public double AcquiredRaw { get; }
    /// <summary>What selling it took: sales tax and broker fee, or the contract's own fees.</summary>
    public string Fees { get; } public double FeesRaw { get; }
    /// <summary>What was kept of the price.</summary>
    public double KeptRaw => TotalRaw - FeesRaw;
    /// <summary>The profit's sum in words, saying so when market value stands in for the cost.</summary>
    public string? ProfitTip { get; private set; }
    /// <summary>The cost is market value, all or in part, for want of the one asked for.</summary>
    public bool CostIsMarket { get; private set; }
    /// <summary>The cost basis actually used for this row, or null where neither a build cost
    /// nor a market value was known. Set by ApplyBasis alongside the profit it produces.</summary>
    public double? CostRaw { get; private set; }

    public string Profit    { get; private set; } = "—"; public double ProfitRaw    { get; private set; } = double.MinValue;
    public string ProfitPct { get; private set; } = "—"; public double ProfitPctRaw { get; private set; } = double.MinValue;

    // Nullable cost bases (null when no snapshot was available) — used by the Sale Listing
    // tools to compute profit against build cost or market value.
    public double? BuildOrNull  { get; }
    public double? MarketOrNull { get; }
    private readonly double? _acquired;
    private readonly bool    _acquiredGaps;

    // Item type and its market group two levels up (e.g. Revelation → "Standard Dreadnoughts"),
    // used by the Sales Tracker rollup grids.
    public int    TypeId      { get; }
    public string MarketGroup { get; }

    /// <summary>Every market group the named item sits under, its own first: what the item group
    /// filter matches, so a contract is filed under its most valuable item here as everywhere.</summary>
    public IReadOnlyList<int> MarketGroupPath { get; init; } = [];

    /// <summary>What was sold, item by item: one part for a market sale, every included item for
    /// a contract. The units count on By period reads these.</summary>
    public IReadOnlyList<SalePart> Parts { get; init; } = [];

    // ── Where each name goes when clicked ─────────────────────────────────────
    //
    // Ids alongside the names, so a row is not just a sentence about a sale but a way into the
    // four things it mentions. Nothing here is displayed; it exists to make the text clickable.
    public long       LocationId        { get; }
    /// <summary>NPC station rather than player structure — the two have different browsers.</summary>
    public bool       LocationIsStation { get; }
    public long       BuyerId           { get; }
    public EntityKind BuyerKind         { get; }

    public bool HasOwnerLink    => OwnerId    > 0;
    public bool HasLocationLink => LocationId > 0 && Location.Length > 0;
    public bool HasBuyerLink    => BuyerId    > 0 && Buyer.Length    > 0;
    public bool HasItemLink     => TypeId     > 0;

    // ⚠️ Routed through the shared EntityNavigator rather than a callback threaded in from the
    // host. These rows are built from SalesHistory's sales and rendered by the Sales Tracker, both Sale
    // Listing tools and the Overview; a per-host callback would be four copies to keep in step.
    public void OpenOwner() => EntityNavigator.Instance.Entity(
        OwnerType == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot, OwnerId);

    /// <summary>A station goes to the entity browser, a player structure to its own tool.</summary>
    public void OpenLocation()
    {
        if (LocationIsStation) EntityNavigator.Instance.Entity(EntityKind.Station, LocationId);
        else                   EntityNavigator.Instance.Structure(LocationId);
    }

    public void OpenBuyer() => EntityNavigator.Instance.Entity(BuyerKind, BuyerId);

    /// <summary>The item itself. On a multi-item contract this is the first one — the "+3 more"
    /// stands for a list the row does not carry, so it is text rather than a link.</summary>
    public void OpenItem() => EntityNavigator.Instance.Item(TypeId);

    // Green when profit (for the active cost basis) is positive, red when negative, grey when unknown.
    public IBrush ProfitBrush => ProfitRaw == double.MinValue ? ProfitBrushes.Gray   // NOSONAR - MinValue is the exact "no cost basis" mark, assigned, never computed.
                               : ProfitRaw >= 0 ? ProfitBrushes.Green : ProfitBrushes.Red;

    public SaleRowVm(DateTimeOffset when, string kind, string ownerType, long ownerId, bool ownerIsPersonal,
        string owner, string location, string buyer,
        string items, string units, double total, double? build, double? market,
        int typeId = 0, string marketGroup = "—", long saleId = 0,
        long locationId = 0, bool locationIsStation = false, long buyerId = 0,
        EntityKind buyerKind = EntityKind.Pilot, string contractTitle = "",
        double? acquired = null, bool acquiredGaps = false, double fees = 0)
    {
        SaleId      = saleId;

        // Same shape as the Order Tracker's contract cell, so one contract reads the same
        // wherever it appears: its own description when it has one, its id when it does not.
        Contract = kind == "Contract" && saleId > 0
            ? (contractTitle.Length > 0 ? $"{contractTitle} ({saleId})" : string.Format(SalesText.ContractNumbered, saleId))
            : "";
        TypeId      = typeId;
        MarketGroup = marketGroup;
        LocationId        = locationId;
        LocationIsStation = locationIsStation;
        BuyerId           = buyerId;
        BuyerKind         = buyerKind;
        When     = when;
        WhenSort = when.UtcTicks;
        WhenText = when.UtcDateTime.ToString("yyyy-MM-dd HH:mm");
        Kind      = kind;
        OwnerType = ownerType;
        OwnerId   = ownerId;
        OwnerIsPersonal = ownerIsPersonal;
        Owner    = owner;
        Location = location;
        Buyer    = buyer;
        Items    = items;
        Units    = units;
        TotalRaw  = total;      Total  = MarketFmt.Isk(total);
        BuildRaw  = build  ?? 0; Build  = build  is double b ? MarketFmt.Isk(b) : "—";
        MarketRaw = market ?? 0; Market = market is double m ? MarketFmt.Isk(m) : "—";
        BuildOrNull  = build;
        MarketOrNull = market;
        _acquired    = acquired;
        _acquiredGaps = acquiredGaps;
        AcquiredRaw  = acquired ?? 0; Acquired = acquired is double a ? MarketFmt.Isk(a) + (acquiredGaps ? " *" : "") : "—";
        FeesRaw      = fees;          Fees     = MarketFmt.Isk(fees);

        ApplyBasis(SaleCostBasis.BuildCost);   // default; Sales Tracker can switch to market value
    }

    public static SaleRowVm Of(Sale s)
    {
        var first = s.Parts.Count > 0 ? s.Parts[0] : null;
        var (items, units) = s.Parts.Count switch
        {
            0 => (SalesText.NoItems, ""),
            1 => (first!.Name, first.Quantity.ToString("N0")),
            _ => (Plurals.Format(SalesText.ResourceManager, nameof(SalesText.ItemsAndMoreOther), s.Parts.Count - 1, first!.Name), SalesText.UnitsMultiple),
        };
        return new SaleRowVm(s.When, s.Kind, s.OwnerType, s.OwnerId, s.OwnerIsPersonal, s.Owner, s.Location, s.Buyer, items, units,
            s.Total, s.Build, s.Market, first?.TypeId ?? 0, first?.MarketGroup ?? "—", s.SaleId,
            s.LocationId, s.LocationIsStation, s.BuyerId, s.BuyerKind, s.ContractTitle,
            s.Acquired, s.AcquiredGaps, s.Fees)
        {
            ItemHead        = s.Parts.Count > 1 ? first!.Name : "",
            ItemMore        = Math.Max(0, s.Parts.Count - 1),
            MarketGroupPath = first?.MarketGroupPath ?? [],
            Parts           = s.Parts,
            NotForProfit    = s.NotForProfit,
        };
    }

    /// <summary>What it cost, on a basis; null where nothing is known: see <see cref="SaleCosts"/>.</summary>
    public double? CostOn(SaleCostBasis basis) => SaleCosts.On(basis, BuildOrNull, MarketOrNull, _acquired, _acquiredGaps).Cost;

    // Recompute profit (what was kept of the price − cost basis) against the basis chosen. The Sales
    // Tracker calls this when the "Profit based on" selection changes; the main grid reads Profit/
    // ProfitPct/ProfitBrush and the rollups read ProfitRaw/ProfitPctRaw.
    public void ApplyBasis(SaleCostBasis basis)
    {
        (var cost, CostIsMarket) = SaleCosts.On(basis, BuildOrNull, MarketOrNull, _acquired, _acquiredGaps);
        var profit = cost is double c ? KeptRaw - c : (double?)null;
        ProfitTip = cost is double paid
            ? string.Format(SalesText.TipProfitSum, Total, Fees, MarketFmt.Isk(paid)) + (CostIsMarket ? "\n" + SalesText.TipCostIsMarket : "")
            : null;

        // ⚠️ Kept, not just used. The charts need cost and sale as separate figures, and
        // recomputing the basis rule beside them would be a second copy of the fallback above
        // waiting to disagree with this one.
        CostRaw = cost;

        ProfitRaw = profit ?? double.MinValue;
        Profit    = profit is double p ? MarketFmt.Isk(p) : "—";
        var pct = cost is double c2 && c2 != 0 ? (KeptRaw - c2) / c2 * 100 : (double?)null;
        ProfitPctRaw = pct ?? double.MinValue;
        ProfitPct    = pct is double pp ? $"{pp:N1}%" : "—";

        // Notify so the main grid's Profit / Profit % cells (and their colour) update in place.
        this.RaisePropertyChanged(nameof(Profit));
        this.RaisePropertyChanged(nameof(ProfitRaw));
        this.RaisePropertyChanged(nameof(ProfitPct));
        this.RaisePropertyChanged(nameof(ProfitPctRaw));
        this.RaisePropertyChanged(nameof(ProfitBrush));
        this.RaisePropertyChanged(nameof(ProfitTip));
    }
}

public enum OwnerScope { All, CharsAndPersonalCorps, Specific }
public record SalesOwnerOption(string Label, OwnerScope Scope, long OwnerId = 0, string OwnerType = "")
{ public override string ToString() => Label; }
public record SalesTypeOption(string Label, string? Kind)
{ public override string ToString() => Label; }

/// <summary>The pictures the rollup rows carry: a buyer's portrait or logo, an item's icon.</summary>
public static class SaleImages
{
    public static string? Entity(EntityKind kind, long id) => id <= 0 ? null : kind switch
    {
        EntityKind.Pilot                          => $"https://images.evetech.net/characters/{id}/portrait?size=32",
        EntityKind.PlayerCorp or EntityKind.NpcCorp => $"https://images.evetech.net/corporations/{id}/logo?size=32",
        EntityKind.Alliance                       => $"https://images.evetech.net/alliances/{id}/logo?size=32",
        _                                         => null,
    };

    public static string? Type(int typeId) => typeId <= 0 ? null : $"https://images.evetech.net/types/{typeId}/icon?size=32";
}

// One row on a Sales Tracker rollup — by buyer, by market group, by item: what was sold to or
// under it, what was made on that, and the profit's share of the period's whole. Every list is
// ranked by the profit. "—" when no sale in the group had a cost basis to profit against, or
// when the period made no profit for a share to be of.
//
// ⚠️ A share of the total, not the average margin the column used to show: the margins did not
// line up with the profit beside them, and what the list is for is seeing where the profit came
// from.
public class GroupRowVm : ReactiveObject
{
    public string Name      { get; }
    public string Sales     { get; }
    public double SalesRaw  { get; }
    public string Profit    { get; }
    public double ProfitRaw { get; }
    public string Share     { get; }
    public double ShareRaw  { get; }

    private readonly string? _iconUrl;
    private Bitmap? _icon;
    /// <summary>The buyer's portrait or logo, or the item's icon — for a market group, the icon
    /// of the first item sold in it, alphabetically — once the batch that fetches them has it.</summary>
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
    public async Task LoadIconAsync()
    {
        if (_iconUrl is null) return;
        var bmp = await EveImageCache.GetAsync(_iconUrl);
        if (bmp is not null) OnUi.Post(() => Icon = bmp);
    }

    /// <summary>Where the group's name goes when clicked, or null when it names nothing with a
    /// page of its own — a market group is a category, not a thing with a page. Taken from the
    /// first sale in the group: every sale in it shares the name, so they share the id behind it.</summary>
    public Action? Open    { get; }
    public bool    HasLink => Open is not null;

    public GroupRowVm(string name, double sales, double? profit, double? share, Action? open = null, string? iconUrl = null)
    {
        Name = name; SalesRaw = sales; Sales = MarketFmt.Isk(sales); Open = open; _iconUrl = iconUrl;
        ProfitRaw = profit ?? double.MinValue;
        Profit    = profit is double p ? MarketFmt.Isk(p) : "—";
        ShareRaw  = share  ?? double.MinValue;
        Share     = share  is double s ? $"{s:N1}%" : "—";
    }
}

// Sales Tracker — lists market sales and contract sales with build/market value and build-based
// profit. Data is loaded by the shared SalesHistory.
public class SalesTrackerViewModel : ReactiveObject, IDisposable
{
    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly SalesHistory    _sales;
    private readonly BatchAddService _batchAdd;
    private readonly AppErrorLogger  _errorLogger;

    private readonly List<SaleRowVm> _all = new();

    public ObservableCollection<SaleRowVm> Rows { get; } = new();

    // Rollup grids (grouped over the filtered sales). Top Buyers ranks by ISK sold; the market
    // group and item grids rank by build-based profit.
    // — Summary charts ———————————————————————————————————

    public IReadOnlyList<SalesGrain> Grains { get; } =
    [
        new(SalesText.GrainDaily,   "d"),
        new(SalesText.GrainWeekly,  "w"),
        new(SalesText.GrainMonthly, "m"),
    ];

    private SalesGrain _grain;
    public SalesGrain Grain
    {
        get => _grain;
        set { this.RaiseAndSetIfChanged(ref _grain, value ?? Grains[0]); ApplyFilters(); }
    }

    private ISeries[] _iskSeries = [];
    public ISeries[] IskSeries { get => _iskSeries; private set => this.RaiseAndSetIfChanged(ref _iskSeries, value); }

    private ISeries[] _marginSeries = [];
    public ISeries[] MarginSeries { get => _marginSeries; private set => this.RaiseAndSetIfChanged(ref _marginSeries, value); }

    /// <summary>Sales in the filter with no cost basis on either side. They are left out of the
    /// charts so the three ISK lines still add up, and the count says so rather than the figures
    /// quietly disagreeing with the grid.</summary>
    public int Uncosted { get; private set; }
    public string UncostedNote => Uncosted > 0
        ? string.Format(SalesText.UncostedNote, Uncosted)
        : "";

    public Axis[] ChartXAxes { get; } =
    [
        new Axis
        {
            Labeler = v =>
            {
                var t = (long)v;
                return t < DateTime.MinValue.Ticks || t > DateTime.MaxValue.Ticks
                    ? "" : new DateTime(t).ToString(CommonText.DateMonthDay);
            },
            UnitWidth       = TimeSpan.FromDays(1).Ticks,
            MinStep         = TimeSpan.FromDays(1).Ticks,
            TextSize        = FontSizes.Small,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];

    public Axis[] IskYAxes { get; } =
    [
        new Axis
        {
            Labeler         = IskText.Axis,
            TextSize        = FontSizes.Small,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];

    public Axis[] MarginYAxes { get; } =
    [
        new Axis
        {
            Labeler         = v => $"{v:N0}%",
            TextSize        = FontSizes.Small,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];

    public ObservableCollection<GroupRowVm> TopBuyers    { get; } = new();
    public ObservableCollection<GroupRowVm> MarketGroups { get; } = new();
    public ObservableCollection<GroupRowVm> TopItems     { get; } = new();

    // Each list's profit as a pie: the ten largest slices and the rest as one.
    private ISeries[] _buyerPie = [], _groupPie = [], _itemPie = [];
    public ISeries[] BuyerPie { get => _buyerPie; private set => this.RaiseAndSetIfChanged(ref _buyerPie, value); }
    public ISeries[] GroupPie { get => _groupPie; private set => this.RaiseAndSetIfChanged(ref _groupPie, value); }
    public ISeries[] ItemPie  { get => _itemPie;  private set => this.RaiseAndSetIfChanged(ref _itemPie,  value); }
    public bool HasBuyerPie => BuyerPie.Length > 0;
    public bool HasGroupPie => GroupPie.Length > 0;
    public bool HasItemPie  => ItemPie.Length  > 0;

    // ── Filters ───────────────────────────────────────────────────────────────
    public ObservableCollection<SalesOwnerOption> OwnerOptions { get; } =
    [
        new(SalesText.OwnerAll,                              OwnerScope.All),
        new(SalesText.OwnerCharsAndPersonalCorps, OwnerScope.CharsAndPersonalCorps),
    ];
    private SalesOwnerOption _selectedOwner;
    public SalesOwnerOption SelectedOwner
    {
        get => _selectedOwner;
        set
        {
            // ⚠️ A null from the control is refused, not defaulted. This view is built from a
            // DataTemplate in the tab host, so switching tabs detaches the ComboBox and it pushes
            // SelectedItem=null on the way out. Substituting the default here made that a
            // one-way door: come back to the tab and the filter had quietly reset to everything.
            // Re-raising instead tells the rebuilt control what the selection actually is.
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _selectedOwner, value);
            ApplyFilters();
        }
    }

    public IReadOnlyList<SalesTypeOption> SaleTypeOptions { get; } =
    [
        new(SalesText.TypeAll, null),
        new(SalesText.SaleTypeMarket,    "Market"),
        new(SalesText.SaleTypeContract,  "Contract"),
    ];
    private SalesTypeOption _selectedType;
    public SalesTypeOption SelectedType
    {
        get => _selectedType;
        set
        {
            // Same reason as SelectedOwner: a detaching ComboBox must not be able to clear it.
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _selectedType, value);
            this.RaisePropertyChanged(nameof(MoreInUse));
            ApplyFilters();
        }
    }

    // Cost basis the profit columns / rollups are measured against.
    public IReadOnlyList<string> ProfitBasisOptions { get; } = [SalesText.BasisBuild, SalesText.BasisMarket, SalesText.BasisAcquisition];
    private string _selectedProfitBasis = SalesText.BasisBuild;
    public string SelectedProfitBasis
    {
        get => _selectedProfitBasis;
        set { this.RaiseAndSetIfChanged(ref _selectedProfitBasis, value ?? SalesText.BasisBuild); ApplyProfitBasis(); }
    }
    private SaleCostBasis CurrentBasis =>
        _selectedProfitBasis == SalesText.BasisMarket      ? SaleCostBasis.MarketValue
      : _selectedProfitBasis == SalesText.BasisAcquisition ? SaleCostBasis.AcquisitionCost
      : SaleCostBasis.BuildCost;

    private void ApplyProfitBasis()
    {
        foreach (var r in _all) r.ApplyBasis(CurrentBasis);
        ApplyFilters();
    }

    private string _dateFrom;
    public string DateFrom { get => _dateFrom; set { this.RaiseAndSetIfChanged(ref _dateFrom, value); ApplyFilters(); } }
    private string _dateThru = "";
    public string DateThru { get => _dateThru; set { this.RaiseAndSetIfChanged(ref _dateThru, value); ApplyFilters(); } }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    private readonly OrderLabelService _labels;

    public SalesTrackerViewModel(SalesHistory sales, BatchAddService batchAdd, AppErrorLogger errorLogger, OrderLabelService labels, MarketDetailsService market)
    {
        _market = market;
        ItemGroups.CollectionChanged += (_, _) => this.RaisePropertyChanged(nameof(MoreInUse));
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

        _sales       = sales;
        _batchAdd    = batchAdd;
        _errorLogger = errorLogger;
        _labels      = labels;
        _selectedOwner = OwnerOptions[1];                                  // All Characters and Personal Corps
        _selectedType  = SaleTypeOptions[0];                               // All types
        // A year, so the charts open on a trend rather than a quarter of one.
        _grain         = Grains[0];
        _dateFrom      = AppClock.UtcDateTime.Date.AddYears(-1).ToString("yyyy-MM-dd");
        _periodGrain     = Grains[2];         // monthly: what a summary is read by
        _selectedSplit   = SplitOptions[1];   // by tag
        _selectedShare   = ShareOptions[0];   // on cost
        _selectedCountBy = CountByOptions[0]; // by market group

        _life.Keep(Observable.Interval(TimeSpan.FromMinutes(5))
            .ObserveOnUi("SalesTracker.AutoRefresh")
            .Subscribe(tick => { _ = LoadAsync(); }));

        // Characters or corporations added or removed: read again now, not at the next tick.
        _life.OnChanged(DataArea.Owners, () => _ = LoadAsync());

        _ = LoadAsync();
    }

    /// <summary>
    /// Whether the grid lists sales marked as not for profit. Off by default, and it only ever
    /// affects this grid — the rollups exclude them either way.
    /// </summary>
    private bool _showNotForProfit;
    public bool ShowNotForProfit
    {
        get => _showNotForProfit;
        set { this.RaiseAndSetIfChanged(ref _showNotForProfit, value); this.RaisePropertyChanged(nameof(MoreInUse)); ApplyFilters(); }
    }

    /// <summary>How many of the filters behind "More filters" change what is listed.</summary>
    public int MoreInUse => new[] { SelectedType.Kind is not null, ShowNotForProfit, ItemGroups.Count > 0 }.Count(set => set);

    // ── The sale picked ───────────────────────────────────────────────────────

    private readonly MarketDetailsService _market;
    private bool _filling;

    private SaleRowVm? _selectedRow;
    /// <summary>The sale picked in the Detail tab's list; the same sale stays picked when the list is filled again.</summary>
    public SaleRowVm? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (_filling || value == _selectedRow) return;   // emptied to be filled again, the list lets go of its row
            this.RaiseAndSetIfChanged(ref _selectedRow, value);
            ShowPicked();
        }
    }

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the sale picked, beside the list; null with none picked.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }
    private (string Kind, long SaleId)? _detailsOf;

    private void ShowPicked()
    {
        if (_selectedRow is not { } r) { _detailsOf = null; Details = null; return; }
        var notes = r.CostIsMarket ? SalesText.TipCostIsMarket : "";
        // The same sale read again: its figures may have changed, the panel and its chart stay.
        if (Details is { } shown && _detailsOf == (r.Kind, r.SaleId) && shown.Notes == notes) { shown.Groups = GroupsOf(r); return; }
        _detailsOf = (r.Kind, r.SaleId);
        Details = new(r.TypeId, r.Items, () => SelectedRow = null) { Under = $"{r.KindText} · {r.WhenText}", Notes = notes, Groups = GroupsOf(r) };
        _ = ReadPricesAsync(Details, r);
    }

    /// <summary>As many items of a contract as the panel names.</summary>
    private const int PartsShown = 12;

    /// <summary>What a sale of several things was of; null for one of a single item.</summary>
    internal static RowDetailGroup? SoldIn(SaleRowVm r)
    {
        if (r.Parts.Count <= 1) return null;
        List<RowDetailLine> parts = [.. r.Parts.Take(PartsShown).Select(p => new RowDetailLine(p.Name, $"{p.Quantity:N0}"))];
        if (r.Parts.Count > PartsShown) parts.Add(new(Plurals.Format(SalesText.ResourceManager, nameof(SalesText.MoreItemsTailOther), r.Parts.Count - PartsShown), ""));
        return new(SalesText.DetailWhatWasSold, parts);
    }

    private List<RowDetailGroup> GroupsOf(SaleRowVm r)
    {
        var tone  = r.CostRaw is null ? FigureTone.Plain : r.ProfitRaw >= 0 ? FigureTone.Good : FigureTone.Bad;
        var units = r.Parts.Count == 1 ? r.Parts[0].Quantity : 0;
        List<RowDetailLine> sale = [];
        void Say(string label, string value, FigureTone of = FigureTone.Plain) { if (value.Length > 0) sale.Add(new(label, value, of)); }
        Say(SalesText.ColOwner,     r.Owner);
        Say(SalesText.ColBuyer,     r.Buyer);
        Say(SalesText.ColLocation,  r.Location);
        Say(SalesText.ColContract,  r.Contract);
        Say(SalesText.ColUnits,     units > 0 ? r.Units : "");
        Say(SalesText.DetailEach,   units > 1 ? IskText.Exact(r.TotalRaw / units) : "");
        Say(SalesText.ColTotalSale, IskText.Exact(r.TotalRaw));
        Say(SalesText.ColFees,      IskText.Exact(r.FeesRaw));
        Say($"{SalesText.ColCost} · {(r.CostIsMarket ? SalesText.BasisMarket : SelectedProfitBasis)}", r.CostRaw is { } cost ? IskText.Exact(cost) : "—");
        Say(SalesText.ColProfit,    r.CostRaw is null ? "—" : IskText.Exact(r.ProfitRaw), tone);
        Say(SalesText.ColProfit2,   r.ProfitPct, tone);
        List<RowDetailGroup> groups = [new(SalesText.DetailThisSale, sale)];

        if (SoldIn(r) is { } sold) groups.Add(sold);
        // A price for one item is only known where nothing else was sold with it.
        var same = r.Parts.Count == 1 ? Rows.Where(o => o.TypeId == r.TypeId && o.Parts.Count == 1 && o.Parts[0].Quantity > 0).ToList() : [];
        if (units > 0 && same.Count > 1)
        {
            var count   = same.Sum(o => o.Parts[0].Quantity);
            var average = same.Sum(o => o.TotalRaw) / count;
            List<RowDetailLine> all =
            [
                new(SalesText.ColSales, $"{same.Count:N0}"),
                new(SalesText.ColUnits, $"{count:N0}"),
                new(MarketText.DetailAveragePrice, IskText.Exact(average)),
            ];
            if (average > 0) all.Add(new(SalesText.DetailAgainstAverage, (r.TotalRaw / units / average - 1).ToString("+0.0%;-0.0%;0.0%")));
            if (same.Where(o => o.CostRaw is not null).ToList() is { Count: > 0 } costed && costed.Sum(o => o.ProfitRaw) is var profit)
                all.Add(new(SalesText.ColProfit, IskText.Exact(profit), profit >= 0 ? FigureTone.Good : FigureTone.Bad));
            groups.Add(new(SalesText.DetailItemListed, all));
        }
        return groups;
    }

    private async Task ReadPricesAsync(RowDetailsViewModel details, SaleRowVm r)
    {
        if (r.LocationId <= 0 || r.TypeId <= 0) return;
        try
        {
            if (await _market.PricesAtAsync(r.LocationId, r.TypeId, RowDetailsViewModel.ChartDays) is { } prices)
                details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errorLogger.Log(nameof(SalesTrackerViewModel), nameof(ReadPricesAsync), ex); }
    }

    /// <summary>
    /// Marks or unmarks sales, persisting the change and refreshing every derived figure.
    /// Takes the rows the user actually selected, so a multi-row selection is one action.
    /// </summary>
    public async Task SetNotForProfitAsync(IReadOnlyList<SaleRowVm> rows, bool notForProfit)
    {
        if (rows.Count == 0) return;

        var keys = rows.Select(r => (r.Kind, r.SaleId)).Distinct().ToList();

        try
        {
            await _sales.SetNotForProfitAsync(keys, notForProfit);
        }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(SalesTrackerViewModel), nameof(SetNotForProfitAsync), ex);
            return;
        }

        // Update every loaded row with the same identity, not just the selected instances — the
        // same sale can appear in more than one place once the grid is re-filtered.
        var changed = keys.ToHashSet();
        foreach (var r in _all)
            if (changed.Contains((r.Kind, r.SaleId))) r.NotForProfit = notForProfit;

        ApplyFilters();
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

        var groupIds = ItemGroupIds();
        if (groupIds.Count > 0) q = q.Where(r => r.MarketGroupPath.Any(groupIds.Contains));

        var matched = q.ToList();

        // Both sides of the for-profit mark, whatever the checkbox says: telling them apart is
        // what the By period tab is for.
        BuildPeriods(matched, groupIds);

        // ⚠️ One filtered set, used by everything on the screen. The rollups used to be built
        // from the for-profit rows whatever the checkbox said, so ticking "show not for profit"
        // changed the grid underneath three summaries that still described a different set of
        // sales. A filter that moves half the screen is worse than one that moves none of it.
        var forProfit = matched.Where(r => !r.NotForProfit).ToList();
        var excluded  = matched.Count - forProfit.Count;
        var list      = ShowNotForProfit ? matched : forProfit;

        _filling = true;
        Rows.Clear();
        foreach (var r in list) Rows.Add(r);
        _filling = false;
        var picked = _selectedRow is { } was ? Rows.FirstOrDefault(r => r.Kind == was.Kind && r.SaleId == was.SaleId && r.OwnerId == was.OwnerId) : null;
        _selectedRow = null;
        this.RaisePropertyChanged(nameof(SelectedRow));   // the list let go of it, and is told again
        _selectedRow = picked;
        this.RaisePropertyChanged(nameof(SelectedRow));
        ShowPicked();
        _ = Task.WhenAll(list.Select(r => r.LoadIconAsync()));   // one batch, off the cache after the first time

        StatusText = list.Count == 0
            ? SalesText.NoSalesMatch
            : Plurals.Format(SalesText.ResourceManager, nameof(SalesText.SalesCountOther), list.Count) +
              (excluded > 0
                  ? ShowNotForProfit
                      ? string.Format(SalesText.ExcludedShown, excluded)
                      : string.Format(SalesText.ExcludedHidden, excluded)
                  : "") +
              // Only on this basis: a profit on what was paid must not pass for one when nothing says what was.
              (CurrentBasis == SaleCostBasis.AcquisitionCost && list.Count(r => r.CostIsMarket) is > 0 and var guessed
                  ? string.Format(SalesText.CostFromMarketCount, guessed) : "");

        // Buyers and items link the same way their columns in the grid below do. Market group is
        // deliberately plain: "Standard Dreadnoughts" is a category, not a thing with a page.
        // Each row carries a picture: the buyer's portrait or logo; the item's icon; and for a
        // market group, the icon of the first item sold in it, alphabetically, since a category
        // has no picture of its own.
        //
        // Every % is a share of the period's whole profit — the sum over every sale with a cost
        // basis — so a list's shares add up to a hundred and each reads as "where the profit came
        // from". A period that made no profit has no shares to give.
        var costedProfit = list.Where(r => r.ProfitRaw != double.MinValue).Sum(r => r.ProfitRaw);   // NOSONAR - MinValue is the exact "no cost basis" mark, assigned, never computed.
        double? totalProfit = costedProfit > 0 ? costedProfit : null;

        FillGroup(TopBuyers,    list, totalProfit, r => r.Buyer,
                  r => r.HasBuyerLink ? r.OpenBuyer : null,
                  g => SaleImages.Entity(g.First().BuyerKind, g.First().BuyerId));
        FillGroup(MarketGroups, list, totalProfit, r => r.MarketGroup,
                  icon: g => SaleImages.Type(g.Where(r => r.TypeId > 0).OrderBy(r => r.Items, StringComparer.OrdinalIgnoreCase).FirstOrDefault()?.TypeId ?? 0));
        FillGroup(TopItems,     list, totalProfit, r => r.Items,
                  r => r.HasItemLink ? r.OpenItem : null,
                  g => SaleImages.Type(g.First().TypeId));

        // The same three, as pies of profit.
        BuyerPie = BuildPie(TopBuyers.Select(r => (r.Name, r.ProfitRaw)));
        GroupPie = BuildPie(MarketGroups.Select(r => (r.Name, r.ProfitRaw)));
        ItemPie  = BuildPie(TopItems.Select(r => (r.Name, r.ProfitRaw)));
        this.RaisePropertyChanged(nameof(HasBuyerPie));
        this.RaisePropertyChanged(nameof(HasGroupPie));
        this.RaisePropertyChanged(nameof(HasItemPie));

        BuildCharts(list);
        Headline = HeadlineOf(list);
    }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What the sales the filters leave come to, above the Summary and Detail tabs.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    /// <summary>Profit and margin are of the sales whose cost is known, as the charts are.</summary>
    private List<HeadlineFigure> HeadlineOf(List<SaleRowVm> rows)
    {
        if (rows.Count == 0) return [];
        List<HeadlineFigure> figures =
        [
            new(SalesText.ColSales, IskText.Short(rows.Sum(r => r.TotalRaw))),
            new(SalesText.ColFees, IskText.Short(rows.Sum(r => r.FeesRaw))),
        ];
        var costed = rows.Where(r => r.CostRaw is not null).ToList();
        if (costed.Count == 0) return figures;

        var sales  = costed.Sum(r => r.TotalRaw);
        var profit = costed.Sum(r => r.TotalRaw - r.CostRaw!.Value - r.FeesRaw);
        var tone   = profit < 0 ? FigureTone.Bad : FigureTone.Good;
        var tip    = Uncosted > 0 ? UncostedNote : null;
        figures.Insert(1, new(SalesText.SeriesNetProfit, IskText.Short(profit), tone) { Tip = tip });
        if (sales > 0) figures.Insert(2, new(SalesText.Margin, $"{profit / sales:P1}", tone) { Tip = tip });
        if (TopItems.FirstOrDefault() is { ProfitRaw: > 0 } best && costed.FirstOrDefault(r => r.Items == best.Name) is { TypeId: > 0 } sold)
            figures.Add(new(MarketText.HeadBestItem, best.Name) { TypeId = sold.TypeId, Gain = IskText.Short(best.ProfitRaw) });
        return figures;
    }

    // — Summary charts ————————————————————————————————

    /// <summary>
    /// Costs, sales and profit over time, and the margin they imply.
    ///
    /// <para>⚠️ Built only from sales whose cost is known, so the three ISK series add up: sales
    /// less costs (what selling took among them) IS the profit line, and the margin is that profit over those same sales. A sale
    /// with no cost basis on either side would otherwise land in the sales line and nowhere else,
    /// lifting both profit and margin by an amount that never existed.</para>
    ///
    /// <para>⚠️ Every bucket between the first and the last is plotted, filled with zero where
    /// nothing sold. Plotting only the days that carry a sale draws a line straight from one to
    /// the next, and a quiet fortnight then reads as a steady one.</para>
    /// </summary>
    private void BuildCharts(List<SaleRowVm> rows)
    {
        var costed = rows.Where(r => r.CostRaw is not null).ToList();

        Uncosted = rows.Count - costed.Count;
        this.RaisePropertyChanged(nameof(UncostedNote));

        if (costed.Count == 0)
        {
            IskSeries    = [];
            MarginSeries = [];
            return;
        }

        var byBucket = costed
            .GroupBy(r => Bucket(r.When.UtcDateTime.Date))
            .ToDictionary(
                g => g.Key,
                g => (Sales: g.Sum(r => r.TotalRaw), Cost: g.Sum(r => r.CostRaw!.Value + r.FeesRaw)));

        var sales  = new List<DateTimePoint>();
        var costs  = new List<DateTimePoint>();
        var profit = new List<DateTimePoint>();
        var margin = new List<DateTimePoint>();

        foreach (var d in Range(byBucket.Keys.Min(), byBucket.Keys.Max()))
        {
            var hit = byBucket.GetValueOrDefault(d);

            sales.Add(new DateTimePoint(d, hit.Sales));
            costs.Add(new DateTimePoint(d, hit.Cost));
            profit.Add(new DateTimePoint(d, hit.Sales - hit.Cost));
        }

        // ⚠️ Margin is plotted ONLY where something sold, and the line joins across the gaps.
        //
        // The other three are amounts: a day with no sales earned nothing, and a zero is the
        // truth about it. Margin is a ratio, and a day with no sales has no margin at all — not
        // a margin of zero. Filling those with zero dragged the line to the floor between every
        // pair of selling days, and filling them with null broke it into disconnected stubs, one
        // per day, which is what this chart looked like.
        //
        // Joining across them says the thing the chart is for: whether the margin being achieved
        // is rising or falling. The gaps are visible in the three charts beside it.
        foreach (var kv in byBucket.Where(k => k.Value.Sales > 0).OrderBy(k => k.Key))
            margin.Add(new DateTimePoint(
                kv.Key, (kv.Value.Sales - kv.Value.Cost) / kv.Value.Sales * 100));

        IskSeries =
        [
            Line(SalesText.SeriesGrossCosts, costs,  new SKColor(0xaa, 0x44, 0x44)),
            Line(SalesText.SeriesGrossSales, sales,  new SKColor(0x55, 0x99, 0xaa)),
            Line(SalesText.SeriesNetProfit,  profit, new SKColor(0x4a, 0x8a, 0x5a)),
        ];

        MarginSeries = [Line(SalesText.SeriesMargin, margin, new SKColor(0xc8, 0xa8, 0x4b))];
    }

    /// <summary>Every bucket start from <paramref name="first"/> to <paramref name="last"/>.</summary>
    private IEnumerable<DateTime> Range(DateTime first, DateTime last)
    {
        for (var d = first; d <= last; d = Step(d)) yield return d;
    }

    private DateTime Bucket(DateTime day) => BucketOf(day, Grain.Key);
    private DateTime Step(DateTime d)     => StepOf(d, Grain.Key);

    private static DateTime BucketOf(DateTime day, string grain) => grain switch
    {
        "m" => new DateTime(day.Year, day.Month, 1),
        // Monday, not the first row's day: a bucket that floats with the data cannot be compared
        // between two loads of the same chart.
        "w" => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
        _   => day,
    };

    private static DateTime StepOf(DateTime d, string grain) => grain switch
    {
        "m" => d.AddMonths(1),
        "w" => d.AddDays(7),
        _   => d.AddDays(1),
    };

    // ── By period ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The market groups the whole tracker is narrowed to; none is everything. A sale is in when
    /// its most valuable item sits anywhere under one of them, so "Capital Ships" takes every hull
    /// and a contract of a titan with its fittings counts as the titan.
    /// </summary>
    public ObservableCollection<ItemGroupFilter> ItemGroups { get; } = new();

    public void AddItemGroup(int marketGroupId, string name)
    {
        if (ItemGroups.Any(g => g.MarketGroupId == marketGroupId)) return;
        ItemGroups.Add(new ItemGroupFilter(marketGroupId, name));
        ApplyFilters();
    }

    public void RemoveItemGroup(ItemGroupFilter group)
    {
        if (ItemGroups.Remove(group)) ApplyFilters();
    }

    private HashSet<int> ItemGroupIds() => ItemGroups.Select(g => g.MarketGroupId).ToHashSet();

    /// <summary>The market group tree, for picking an item group: no quantity, nothing is added.</summary>
    public MarketGroupPickerViewModel NewGroupPicker() => new(_batchAdd, showQuantity: false);

    /// <summary>The By period tab's own period length: separate from the charts', which are
    /// usually wanted finer than the month a summary is read by.</summary>
    private SalesGrain _periodGrain;
    public SalesGrain PeriodGrain
    {
        get => _periodGrain;
        set
        {
            if (value is null) { this.RaisePropertyChanged(); return; }   // a detaching ComboBox, as SelectedOwner
            this.RaiseAndSetIfChanged(ref _periodGrain, value);
            ApplyFilters();
        }
    }

    public IReadOnlyList<SalesSplitOption> SplitOptions { get; } =
    [
        new(SalesText.SplitNone,        SalesSplit.None),
        new(SalesText.SplitTag,         SalesSplit.Tag),
        new(SalesText.SplitMarketGroup, SalesSplit.MarketGroup),
        new(SalesText.SplitItem,        SalesSplit.Item),
        new(SalesText.SplitBuyer,       SalesSplit.Buyer),
        new(SalesText.SplitOwner,       SalesSplit.Owner),
    ];
    private SalesSplitOption _selectedSplit;
    public SalesSplitOption SelectedSplit
    {
        get => _selectedSplit;
        set
        {
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _selectedSplit, value);
            ApplyFilters();
        }
    }

    public IReadOnlyList<ShareBasisOption> ShareOptions { get; } =
    [
        new(SalesText.ShareOnCost,    ShareBasis.Cost),
        new(SalesText.ShareOnSaleIsk, ShareBasis.SaleIsk),
        new(SalesText.ShareOnUnits,   ShareBasis.Units),
    ];
    private ShareBasisOption _selectedShare;
    public ShareBasisOption SelectedShare
    {
        get => _selectedShare;
        set
        {
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _selectedShare, value);
            ApplyFilters();
        }
    }

    /// <summary>What the units table counts by; no "None", a count needs something to count.</summary>
    public IReadOnlyList<SalesSplitOption> CountByOptions { get; } =
    [
        new(SalesText.SplitMarketGroup, SalesSplit.MarketGroup),
        new(SalesText.SplitItem,        SalesSplit.Item),
        new(SalesText.SplitTag,         SalesSplit.Tag),
        new(SalesText.SplitBuyer,       SalesSplit.Buyer),
        new(SalesText.SplitOwner,       SalesSplit.Owner),
    ];
    private SalesSplitOption _selectedCountBy;
    public SalesSplitOption SelectedCountBy
    {
        get => _selectedCountBy;
        set
        {
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _selectedCountBy, value);
            ApplyFilters();
        }
    }

    public ObservableCollection<PeriodRowVm> PeriodRows { get; } = new();
    public ObservableCollection<UnitRowVm>   UnitRows   { get; } = new();

    /// <summary>The units table's period columns. The view rebuilds its columns when this changes,
    /// before the rows that fill them arrive.</summary>
    private IReadOnlyList<string> _unitPeriods = [];
    public IReadOnlyList<string> UnitPeriods { get => _unitPeriods; private set => this.RaiseAndSetIfChanged(ref _unitPeriods, value); }

    private PeriodKpis _kpis = PeriodKpis.Empty;
    public PeriodKpis Kpis { get => _kpis; private set => this.RaiseAndSetIfChanged(ref _kpis, value); }

    private void BuildPeriods(List<SaleRowVm> rows, HashSet<int> groupIds)
    {
        var grain = _periodGrain.Key;
        var basis = _selectedShare.Basis;
        var split = _selectedSplit.Split;
        DateTime B(DateTime d) => BucketOf(d, grain);
        DateTime S(DateTime d) => StepOf(d, grain);
        var today = AppClock.UtcDateTime.Date;

        var sales  = rows.Select(r => new PeriodSale(r.When.UtcDateTime.Date, r.NotForProfit, r.TotalRaw, r.CostRaw, SplitKeys(r, split),
                                                     InGroups(r, groupIds).Sum(p => p.Quantity), r.FeesRaw)).ToList();
        var groups = SalesPeriods.Build(sales, B, S, NoKey(split));

        var lines = new List<PeriodRowVm>();
        foreach (var g in groups)
        {
            var name = SalesPeriods.PeriodName(g.Start, grain, today);
            lines.Add(new PeriodRowVm(name, name, g.Figures, basis));
            if (split != SalesSplit.None)
                foreach (var s in g.Splits) lines.Add(new PeriodRowVm(name, s.Key, s.Figures, basis, isSplit: true));
        }
        var total = SalesPeriods.Total(sales);
        if (groups.Count > 0) lines.Add(new PeriodRowVm(SalesText.Total, SalesText.Total, total, basis, isTotal: true));

        PeriodRows.Clear();
        foreach (var l in lines) PeriodRows.Add(l);

        var periods  = groups.Select(g => g.Start).ToList();
        var countBy  = _selectedCountBy.Split;
        var counted  = rows.Select(r => new PeriodUnits(r.When.UtcDateTime.Date, r.NotForProfit, UnitKeys(r, countBy, groupIds))).ToList();
        var units    = SalesPeriods.Units(counted, periods, B, NoKey(countBy));
        UnitRows.Clear();
        UnitPeriods = periods.Select(p => SalesPeriods.PeriodName(p, grain, today)).ToList();
        foreach (var u in units) UnitRows.Add(new UnitRowVm(u));

        Kpis = new PeriodKpis(
            SalesPeriods.Count(total.Units), string.Format(SalesText.KpiSoldFor, SalesPeriods.Isk(total.Sales)),
            SalesPeriods.Count(total.FpUnits),
            string.Format(SalesText.KpiForProfitSub,
                total.FpProfit is double p ? SalesPeriods.Isk(p) : "—", SalesPeriods.Pct(total.FpProfitPct)),
            SalesPeriods.Count(total.NfpUnits), string.Format(SalesText.KpiSoldFor, SalesPeriods.Isk(total.NfpSales)),
            SalesPeriods.Pct(total.Share(basis)), string.Format(SalesText.KpiShareSub, _selectedShare.Label));
    }

    /// <summary>The split a sale goes under: its tags (none, or several), else one name.</summary>
    private static IReadOnlyList<string> SplitKeys(SaleRowVm r, SalesSplit split) => split switch
    {
        SalesSplit.Tag         => r.LabelList,
        SalesSplit.MarketGroup => [r.MarketGroup],
        SalesSplit.Item        => [r.ItemHead.Length > 0 ? r.ItemHead : r.Items],
        SalesSplit.Buyer       => r.Buyer.Length > 0 ? [r.Buyer] : [],
        SalesSplit.Owner       => [r.Owner],
        _                      => [],
    };

    /// <summary>The items of a sale that are inside the chosen item groups: all of them when none
    /// is chosen. What both By period tables count as units.</summary>
    private static IReadOnlyList<SalePart> InGroups(SaleRowVm r, HashSet<int> groupIds) =>
        groupIds.Count == 0 ? r.Parts : r.Parts.Where(p => p.MarketGroupPath.Any(groupIds.Contains)).ToList();

    /// <summary>
    /// The units a sale adds to the units table, by what it is counted by. Only items in the
    /// chosen item groups count: a carrier sold with its fittings is one carrier, not one carrier
    /// and forty modules.
    /// </summary>
    private static IReadOnlyList<(string Key, long Units)> UnitKeys(SaleRowVm r, SalesSplit by, HashSet<int> groupIds)
    {
        var parts = InGroups(r, groupIds);
        if (parts.Count == 0) return [];
        long all() => parts.Sum(p => p.Quantity);
        return by switch
        {
            SalesSplit.MarketGroup => parts.Select(p => (p.MarketGroup, p.Quantity)).ToList(),
            SalesSplit.Item        => parts.Select(p => (p.Name, p.Quantity)).ToList(),
            SalesSplit.Tag         => r.LabelList.Count == 0 ? [("", all())] : r.LabelList.Select(l => (l, all())).ToList(),
            SalesSplit.Buyer       => [(r.Buyer, all())],
            _                      => [(r.Owner, all())],
        };
    }

    private static string NoKey(SalesSplit split) => split == SalesSplit.Tag ? SalesText.NoTag : "—";

    /// <summary>The summary as text, for a code block in a chat.</summary>
    public string PeriodsText() => SalesPeriods.Text(TitleLine(), SettingsLine(), PeriodRows, UnitPeriods, UnitRows, UnitsTitle());

    /// <summary>The summary as CSV, numbers unrounded.</summary>
    public string PeriodsCsv() => SalesPeriods.Csv(PeriodRows, UnitPeriods, UnitRows, UnitsTitle());

    public void NoteCopied()            => StatusText = SalesText.StatusSummaryCopied;
    public void NoteExported(string to) => StatusText = string.Format(SalesText.StatusSummaryExported, to);

    private string TitleLine()
    {
        var from   = TryDate(_dateFrom, out var f) ? f.ToString("yyyy-MM-dd") : PeriodRows.FirstOrDefault()?.Period ?? "";
        var thru   = TryDate(_dateThru, out var t) ? t.ToString("yyyy-MM-dd") : AppClock.UtcDateTime.ToString("yyyy-MM-dd");
        var groups = ItemGroups.Count == 0 ? "" : " · " + string.Join(", ", ItemGroups.Select(g => g.Name));
        return string.Format(SalesText.TextSummaryTitle, from, thru) + groups;
    }

    private string SettingsLine() =>
        string.Format(SalesText.TextSummarySettings, _periodGrain.Label, _selectedSplit.Label, _selectedShare.Label);

    private string UnitsTitle() => string.Format(SalesText.TextUnitsTitle, _selectedCountBy.Label);

    private static LineSeries<DateTimePoint> Line(string name, List<DateTimePoint> pts, SKColor color) =>
        new()
        {
            Name           = name,
            Values         = pts,
            Stroke         = new SolidColorPaint(color) { StrokeThickness = 1.5f },
            Fill           = null,
            GeometryFill   = null,
            GeometryStroke = null,
            GeometrySize   = 0,
            LineSmoothness = 0.2,
        };

    /// <summary>A group's summed profit, over the sales in it with a cost basis, and that
    /// profit's share of the period's; null for either when there is nothing to sum or to share.</summary>
    private static (double? Profit, double? Share) ProfitOf(IEnumerable<SaleRowVm> group, double? totalProfit)
    {
        var profits = group.Where(r => r.ProfitRaw != double.MinValue).Select(r => r.ProfitRaw).ToList();   // NOSONAR - MinValue is the exact "no cost basis" mark, assigned, never computed.
        double? profit = profits.Count > 0 ? profits.Sum() : null;
        double? share  = profit is double p && totalProfit is double t ? p / t * 100 : null;
        return (profit, share);
    }

    /// <summary>Groups the sales by <paramref name="key"/> and sums each group's sales and its
    /// build-based profit, ranked by the profit — the sales only break a tie. Groups with no
    /// costed sale sort last, their profit unknown rather than nil.</summary>
    private static void FillGroup(ObservableCollection<GroupRowVm> target, List<SaleRowVm> rows, double? totalProfit,
                                  Func<SaleRowVm, string> key, Func<SaleRowVm, Action?>? link = null,
                                  Func<IGrouping<string, SaleRowVm>, string?>? icon = null)
    {
        target.Clear();
        var groups = rows
            .Where(r => !string.IsNullOrEmpty(key(r)))
            .GroupBy(key)
            .Select(g =>
            {
                var (profit, share) = ProfitOf(g, totalProfit);
                return new GroupRowVm(g.Key, g.Sum(r => r.TotalRaw), profit, share, link?.Invoke(g.First()), icon?.Invoke(g));
            })
            .OrderByDescending(g => g.ProfitRaw)
            .ThenByDescending(g => g.SalesRaw)
            .ToList();
        foreach (var g in groups) target.Add(g);
        _ = Task.WhenAll(groups.Select(g => g.LoadIconAsync()));   // one batch, off the cache after the first time
    }

    /// <summary>The ten largest as slices and the rest as one, of whatever is positive: a loss
    /// has no slice to take.</summary>
    private static ISeries[] BuildPie(IEnumerable<(string Label, double Value)> items)
    {
        // The "no cost basis" mark, double.MinValue, is below zero, so "> 0" leaves it out too.
        var ordered = items.Where(i => i.Value > 0).OrderByDescending(i => i.Value).ToList();
        var slices  = ordered.Take(10).ToList();
        var rest    = ordered.Skip(10).Sum(i => i.Value);
        if (rest > 0) slices.Add((SalesText.PieOther, rest));

        var series = new List<ISeries>(slices.Count);
        for (var i = 0; i < slices.Count; i++)
        {
            var (label, value) = slices[i];
            series.Add(new PieSeries<double>
            {
                Name                  = label,
                Values                = [value],
                Fill                  = new SolidColorPaint(label == SalesText.PieOther ? ChartPalette.Other : ChartPalette.Pie[i % ChartPalette.Pie.Length]),
                Stroke                = null,
                DataLabelsPaint       = null,
                AnimationsSpeed       = TimeSpan.Zero,
                EasingFunction        = null,
                ToolTipLabelFormatter = cp => $"{label}: {MarketFmt.Isk(cp.Coordinate.PrimaryValue)}",
            });
        }
        return [.. series];
    }


    private static bool TryDate(string s, out DateTime date)
    {
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        { date = d.Date; return true; }
        date = default; return false;
    }

    /// <summary>The labels a picker should offer — the same list orders draw from.</summary>
    public Task<List<string>> KnownLabelsAsync() => _labels.AllAsync();

    /// <summary>
    /// Puts one label on several sales.
    ///
    /// <para>⚠️ It reaches the orders behind them too, wherever a sale and an order are the same
    /// contract. Labelling a sale and finding the order it fulfils untagged would make the pair
    /// disagree about the one thing they are meant to share.</para>
    /// </summary>
    public async Task AddLabelToAsync(IReadOnlyList<SaleRowVm> rows, string label)
    {
        var clean = OrderLabelService.Clean(label);
        if (clean.Length == 0 || rows.Count == 0) return;

        try
        {
            await _labels.AddToSalesAsync(rows.Select(r => (r.Kind, r.SaleId)).ToList(), clean);
            await LoadAsync();
            StatusText = string.Format(SalesText.StatusLabelledSales, rows.Count, clean);
        }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(SalesTrackerViewModel), nameof(AddLabelToAsync), ex);
            StatusText = string.Format(SalesText.StatusLabelFailed, ex.Message);
        }
    }

    /// <summary>Takes one label off several sales, and off the orders sharing their contract.</summary>
    public async Task RemoveLabelFromAsync(IReadOnlyList<SaleRowVm> rows, string label)
    {
        var clean = OrderLabelService.Clean(label);
        if (clean.Length == 0 || rows.Count == 0) return;

        try
        {
            await _labels.RemoveFromSalesAsync(rows.Select(r => (r.Kind, r.SaleId)).ToList(), clean);
            await LoadAsync();
            StatusText = string.Format(SalesText.StatusLabelRemovedSales, clean, rows.Count);
        }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(SalesTrackerViewModel), nameof(RemoveLabelFromAsync), ex);
            StatusText = string.Format(SalesText.StatusLabelRemoveFailed, ex.Message);
        }
    }

    private async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusText = CommonText.Loading;
        try
        {
            // ⚠️ Before the labels are read, not after. A contract linked since the last look is
            // an order and a sale that have only just become the same thing, and this is where
            // they find out. Idempotent, so running it every load costs nothing when nothing
            // changed. See OrderLabelService.SyncByContractAsync.
            await _labels.SyncByContractAsync();

            var result = await _sales.LoadAsync();
            BuildOwnerOptions(result.Chars, result.Corps);
            _all.Clear();
            _all.AddRange(result.Sales.Select(SaleRowVm.Of));

            var labels = await _labels.ForSalesAsync(
                _all.Select(r => (r.Kind, r.SaleId)).Distinct().ToList());
            foreach (var r in _all)
                r.SetLabels(labels.GetValueOrDefault((r.Kind, r.SaleId), []));

            foreach (var r in _all) r.ApplyBasis(CurrentBasis);
            ApplyFilters();
        }
        catch (Exception ex)
        {
            _errorLogger.Log("SalesTrackerViewModel", "Load", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
        }
        finally { IsLoading = false; }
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
