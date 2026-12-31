using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using EveConsole.Controls;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>One candidate in the buyer picker. Subtitle disambiguates two similar names the way
/// the entity browser's own dropdown does.</summary>
public record BuyerResultVm(long Id, string Name, string Subtitle, string EntityType)
{
    // AutoComplete-style lists write ToString() back into the box; the bare name is what belongs.
    public override string ToString() => Name;
}

// One row on the Order Tracker grid.
public class TrackedOrderRowVm : ReactiveObject
{
    public int Id { get; }

    private Bitmap? _icon;
    /// <summary>The ordered item's picture, once the batch that fetches them has it.</summary>
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
    public Task LoadIconAsync() => ItemIcons.LoadAsync(TypeId, bmp => Icon = bmp);
    public DateTimeOffset Created { get; } public long CreatedSort { get; } public string CreatedText { get; }

    /// <summary>The item as the grid shows it, sorts it and copies it. The English is
    /// <see cref="TypeEnglish"/>, which the filter also searches and the dialog is handed.</summary>
    public int    TypeId  { get; } public string Type   { get; }
    public string TypeEnglish { get; }
    public int    Units   { get; } public string UnitsText { get; }
    public string Buyer   { get; }

    /// <summary>The picked buyer. Zero on an order whose buyer was typed, which is every order
    /// made before the field became a picker — those show the name without a link.</summary>
    public long   BuyerId   { get; }
    public string BuyerType { get; }

    /// <summary>
    /// Who the contract is made out to, when that is not the buyer.
    ///
    /// <para>Blank on most orders, and blank means "the buyer" rather than "unknown" — a contract
    /// with nobody named goes to whoever ordered.</para>
    /// </summary>
    public long   ContractToId   { get; }
    public string ContractTo     { get; }
    public string ContractToType { get; }

    public bool HasContractToLink => ContractToId > 0 && ContractTo.Length > 0;

    public void OpenContractTo() => EntityNavigator.Instance.Entity(
        ContractToType == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot, ContractToId);

    public bool HasTypeLink  => TypeId  > 0 && Type.Length  > 0;
    public bool HasBuyerLink => BuyerId > 0 && Buyer.Length > 0;

    public void OpenType()  => EntityNavigator.Instance.Item(TypeId);
    public void OpenBuyer() => EntityNavigator.Instance.Entity(
        BuyerType == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot, BuyerId);

    public string EstDate { get; }

    /// <summary>When the order was settled — from the contract's acceptance date, or today when
    /// the status was set by hand.</summary>
    public string CompletedOn { get; }
    public bool   IsPriority   { get; }
    /// <summary>A star rather than True/False: the column is scanned, not read.</summary>
    public string PriorityMark { get; }
    public double PurchaseRaw { get; } public string Purchase { get; }

    /// <summary>Sell — we sell to the buyer — or Buy, off a store's Buy listing: the other party
    /// sells to us, and the price is what we pay.</summary>
    public bool   IsBuy    { get; }
    public string SideText { get; }

    /// <summary>A buy order whose contracts ask more than was quoted: the price is marked, and the
    /// tip says by how much, before anyone accepts them.</summary>
    public bool   AsksMore    { get; }
    public string PurchaseTip { get; }
    public IBrush PurchaseColor => AsksMore ? Palette.Bad : Palette.TextPrimary;

    public string StatusRaw   { get; } public string Status   { get; }
    public double BuildRaw  { get; } public string Build  { get; }
    /// <summary>Which day's cost the Build cell is quoting — the settled day, or today.</summary>
    public string BuildBasis { get; } = "";
    public double ProfitRaw { get; } public string Profit { get; }
    public double ProfitPctRaw { get; } public string ProfitPct { get; }

    /// <summary>
    /// Where the units are coming from, as worked out by OrderFulfilmentService — and for a job or
    /// a contract, which one. Read-only: the tool does not set these, the poll does.
    /// </summary>
    /// <summary>
    /// Kept apart on purpose. A job and a contract are different facts about the same order — what
    /// is making it and what delivered it — and folding them into one field meant linking the
    /// contract erased the job that built the thing.
    /// </summary>
    public string IndyJob      { get; }
    public string Contract     { get; }
    public string FromStock    { get; }

    /// <summary>On hand against ordered, as "19/50". Shown beside the tick, which stays an
    /// all-or-nothing answer — the count is what an order sitting at 19 of 50 has to say for
    /// itself, and an empty box said the same thing as none at all.</summary>
    public string StockText    { get; }
    public int    StockOnHand  { get; }

    /// <summary>Units the linked jobs will produce. ⚠️ Units, not a job number: "Job 664321882"
    /// told nobody anything, and on an order for fifty the useful question is how many of the
    /// fifty are actually being made.</summary>
    public int    UnitsInBuild { get; }

    /// <summary>Ordered less what is on the shelf and in build. Zero when the order is fully
    /// accounted for; the grid shows it in red when it is not.</summary>
    public int    Shortfall     { get; }
    public string ShortfallText { get; }
    public IBrush ShortColor    => Palette.Bad;

    public int?   LinkedJobId      { get; }
    public int?   LinkedContractId { get; }

    /// <summary>
    /// Everything the grid draws, as one string.
    ///
    /// <para>⚠️ Compared on refresh so an unchanged row keeps its object and the control never
    /// redraws it. The rows are rebuilt from the database each time, so identity alone says
    /// nothing — two objects for the same order differ by reference and match in every way a
    /// reader can see.</para>
    ///
    /// <para>Composed rather than hashed: a collision here would leave a stale row on screen,
    /// and there are tens of orders, not millions.</para>
    /// </summary>
    public string Signature { get; private set; } = "";
    public bool   HasContractLink => LinkedContractId is > 0;

    public void OpenContract()
    {
        if (LinkedContractId is > 0 and { } id) EntityNavigator.Instance.Contract(id);
    }

    /// <summary>
    /// Which store took this order, or "" for one entered by hand.
    ///
    /// <para>⚠️ Empty on an order whose store was deleted BEFORE stores were soft-deleted — that
    /// row is genuinely gone and its name is unrecoverable. Everything since keeps its name.</para>
    /// </summary>
    public string Store { get; private set; } = "";

    /// <summary>
    /// The order's code — what a buyer quotes to ask about it or cancel it.
    ///
    /// <para>⚠️ Shared by every row of one order: three items ordered together are three rows
    /// under one code. Blank only on orders that predate codes being issued.</para>
    /// </summary>
    public string OrderRef { get; private set; } = "";

    /// <summary>Tags on this order, for display and for filtering.</summary>
    public IReadOnlyList<string> LabelList { get; private set; } = [];

    /// <summary>The same labels as coloured chips, so the grid draws them like the editor does.</summary>
    public List<LabelChip> LabelChips { get; private set; } = [];

    /// <summary>The column's text — the tags, comma-separated.</summary>
    public string Labels => string.Join(", ", LabelList);

    public void SetLabels(IReadOnlyList<string> labels)
    {
        LabelList  = labels;
        LabelChips = LabelPalette.Chips(labels);
    }

    /// <summary>Units the buyer has accepted, as "1/2" — delivered of ordered. Blank until the
    /// first is; every unit on an order completed.</summary>
    public int    Delivered      { get; }
    public string DeliveredText  { get; }

    /// <summary>Units on contracts made out and waiting for the buyer to accept.</summary>
    public int    OnContract     { get; }
    public string OnContractText { get; }

    /// <summary>Every contract on the order, a line each with the units it carries and where it
    /// stands.</summary>
    public string ContractTip    { get; }

    /// <summary>The order's contracts, oldest first — what the edit dialog shows.</summary>
    public IReadOnlyList<int> ContractIds { get; }

    public TrackedOrderRowVm(TrackedOrder o, string typeName, double? buildCost,
                             string storeName = "",
                             string contractLabel = "", string buildAsOf = "",
                             string contractTip = "")
    {
        Store    = storeName;
        OrderRef = o.OrderRef;
        Id             = o.Id;
        ContractToId   = o.ContractToId;
        ContractTo     = o.ContractToName;
        ContractToType = o.ContractToType;
        Created     = o.CreatedAt;
        CreatedSort = o.CreatedAt.UtcTicks;
        CreatedText = OrderSummaryRowVm.CreatedText(o.CreatedAt);
        TypeId      = o.TypeId;   Type  = SdeNames.Type(o.TypeId, typeName);
        TypeEnglish = typeName;
        Units       = o.Units;    UnitsText = o.Units.ToString("N0");
        Buyer       = o.Buyer;
        BuyerId     = o.BuyerId;
        BuyerType   = o.BuyerType;
        EstDate     = o.EstimatedDate ?? "";
        CompletedOn = o.CompletedOn ?? "";
        IsBuy       = o.IsBuy;
        SideText    = o.IsBuy ? SalesText.ListingBuy : SalesText.ListingSell;
        AsksMore    = o.AsksMore;
        PurchaseRaw = o.PurchasePrice;
        Purchase    = MarketFmt.Isk(o.PurchasePrice) + (AsksMore ? " ⚠" : "");
        PurchaseTip = AsksMore
            ? string.Format(SalesText.TipContractsAskMore, MarketFmt.Isk(o.ContractedPrice), MarketFmt.Isk(o.PurchasePrice))
            : "";
        StatusRaw   = o.Status;
        IsPriority  = o.IsPriority;
        PriorityMark = o.IsPriority ? "★" : "";
        Status      = TrackedOrderWords.Status(o.Status);

        LinkedJobId      = o.LinkedJobId;
        LinkedContractId = o.LinkedContractId;
        ContractIds      = OrderContractLinks.Ids(o);
        Contract    = contractLabel;
        ContractTip = contractTip.Length > 0 ? contractTip : SalesText.TipOpenContract;
        FromStock   = o.FulfilmentSource == OrderFulfilmentService.SourceStock ? "✓" : "";

        // Delivered and waiting on the buyer, apart: the two things contracts say about an order.
        Delivered      = o.Status == "completed" ? o.Units : Math.Min(o.Units, o.UnitsDelivered);
        DeliveredText  = Delivered > 0 ? $"{Delivered:N0}/{o.Units:N0}" : "";
        OnContract     = o.Status == "pending" ? o.UnitsContracted : 0;
        OnContractText = OnContract > 0 ? OnContract.ToString("N0") : "";

        // ⚠️ Only what is still to come from the shelf or a build, and only while the order is
        // being worked. Units on a contract are already made out to the buyer, and a settled
        // order is history: "19/50" and a red shortfall for either is a question about supply
        // nobody needs to answer, and on a contracted row it contradicts the contract beside it.
        // ⚠️ Nothing at all on a buy order: its goods are coming in, and "0/5" with a red
        // shortfall would read as stock we owe somebody.
        var (toSupply, onHand, inBuild, shortBy) = TrackedOrderWords.Supply(o);
        var open     = toSupply > 0;

        // ⚠️ In build too, and the sort values with the text. "2 in build" stayed on an order
        // whose contract carried both hulls, telling the user it still waited on jobs that were
        // by then building for the orders behind it — and a row settled before the pass cleared
        // these still carries whatever it last forecast.
        StockOnHand  = onHand;
        UnitsInBuild = inBuild;

        StockText = open ? $"{onHand:N0}/{toSupply:N0}" : "";
        IndyJob   = UnitsInBuild > 0 ? string.Format(SalesText.UnitsInBuild, UnitsInBuild) : "";

        // Never below zero: a job that overshoots the order is not a negative shortfall, it is
        // simply covered, and "-6" in a column headed Short reads as a fault.
        Shortfall     = shortBy;
        ShortfallText = Shortfall > 0 ? Shortfall.ToString("N0") : "";

        BuildRaw = buildCost ?? 0;
        Build    = buildCost is double b ? MarketFmt.Isk(b) : "—";
        // Two settled orders for the same item can legitimately show different costs, so the cell
        // says which day it is quoting.
        BuildBasis = buildAsOf.Length > 0
            ? string.Format(SalesText.TipBuildCostAsOf, buildAsOf)
            : SalesText.TipBuildCostCurrent;
        var (profit, pct) = TrackedOrderWords.Profit(o, buildCost);
        ProfitRaw = profit ?? double.MinValue;
        Profit    = profit is double p ? MarketFmt.Isk(p) : "—";
        ProfitPctRaw = pct ?? double.MinValue;
        ProfitPct    = pct is double pp ? $"{pp:N1}%" : "—";

        // Last, once every field above is set. Taken half way through the constructor it would
        // compare values that are still empty, and a row whose only change was one of them
        // would never redraw.
        Signature = string.Join("\u001f",
            Type, Units, Buyer, EstDate, CompletedOn, PriorityMark, Status,
            StockText, IndyJob, ShortfallText, Contract, ContractTip, FromStock,
            DeliveredText, OnContractText, SideText, PurchaseTip,
            Purchase, Build, BuildBasis, Profit, ProfitPct,
            string.Join(",", LabelList));
    }

    public OrderDialogResult ToDialog() =>
        new(TypeId, TypeEnglish, Units, Buyer, string.IsNullOrEmpty(EstDate) ? null : EstDate,
            PurchaseRaw, StatusRaw, IsPriority, BuyerId, BuyerType, ContractIds,
            string.IsNullOrEmpty(CompletedOn) ? null : CompletedOn,
            LabelList.ToList(), IsBuy);
}

public record OrderStatusFilter(string Label, string? Value) { public override string ToString() => Label; }

// Order Tracker — user-entered outgoing orders (items promised to buyers), with build cost and
// profit vs the agreed purchase price. Fully user-driven; nothing is pulled from ESI.
public class OrderTrackerViewModel : ReactiveObject, IDisposable
{
    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly TrackedOrderStore _orders;
    private readonly OrderContractFinder _contracts;
    private readonly GameData _game;
    private readonly EntityBrowserService            _entities;
    private readonly AppErrorLogger                  _errorLogger;
    private readonly OrderFulfilmentService? _fulfilment;

    private readonly List<TrackedOrderRowVm> _all = new();

    public BulkObservableCollection<TrackedOrderRowVm> Rows { get; } = [];

    // Set by the view — shows the add/edit dialog (null initial = add) and returns the result.
    public Func<OrderDialogResult?, Task<OrderDialogResult?>>? ShowOrderDialog { get; set; }

    private TrackedOrderRowVm? _selected;
    public TrackedOrderRowVm? Selected { get => _selected; set { if (_filling || value == _selected) return; this.RaiseAndSetIfChanged(ref _selected, value); ShowPicked(); } }
    private bool _filling;

    // ── The order picked, beside the table ────────────────────────────────────

    private readonly MarketDetailsService _market;

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the order picked, beside the table; null for none.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }
    private int _detailsOf;

    /// <summary>Called again when the list has been read again, and keeps the panel then.</summary>
    private void ShowPicked()
    {
        if (_selected is not { } r) { Details = null; return; }
        if (Details is { } shown && _detailsOf == r.Id && shown.TypeId == r.TypeId && shown.Notes == r.PurchaseTip) { shown.Groups = GroupsOf(r); return; }
        _detailsOf = r.Id;
        Details = new(r.TypeId, r.Type, () => Selected = null)
        {
            Under = string.Join(" · ", new[] { r.SideText, r.Buyer }.Where(s => s.Length > 0)), Notes = r.PurchaseTip, Groups = GroupsOf(r),
        };
        _ = ReadPricesAsync(Details);
    }

    private static List<RowDetailGroup> GroupsOf(TrackedOrderRowVm r)
    {
        static void Line(List<RowDetailLine> to, string label, string value, FigureTone tone = FigureTone.Plain, Action? open = null)
        {
            if (value.Length > 0) to.Add(new(label, value, tone) { Open = open });
        }

        List<RowDetailLine> order = [];
        Line(order, SalesText.ColStatus,     r.Status);
        Line(order, SalesText.ColUnits,      r.UnitsText);
        Line(order, SalesText.ColOrder,      r.OrderRef);
        Line(order, SalesText.ColCreated,    r.CreatedText);
        Line(order, SalesText.ColEstDate,    r.EstDate);
        Line(order, SalesText.ColCompleted,  r.CompletedOn);
        Line(order, SalesText.ColBuyer,      r.Buyer,      open: r.HasBuyerLink      ? r.OpenBuyer      : null);
        Line(order, SalesText.ColContractTo, r.ContractTo, open: r.HasContractToLink ? r.OpenContractTo : null);
        Line(order, SalesText.ColStore,      r.Store);
        Line(order, SalesText.ColLabels,     r.Labels);

        List<RowDetailLine> supply = [];
        Line(supply, SalesText.ColOnHand,     r.StockText);
        Line(supply, SalesText.ColIndyJob,    r.IndyJob);
        Line(supply, SalesText.ColShort,      r.ShortfallText, FigureTone.Bad);
        Line(supply, SalesText.ColOnContract, r.OnContractText);
        Line(supply, SalesText.ColDelivered,  r.DeliveredText);
        Line(supply, SalesText.ColContract,   r.Contract,      open: r.HasContractLink ? r.OpenContract : null);

        List<RowDetailLine> money = [];
        Line(money, SalesText.ColPurchasePrice, r.Purchase, r.AsksMore ? FigureTone.Bad : FigureTone.Plain);
        if (r.Units > 1) Line(money, SalesText.DetailEach, IskText.Exact(r.PurchaseRaw / r.Units));
        Line(money, SalesText.ColBuildCost,     r.Build);
        Line(money, SalesText.ColProfit,        r.ProfitRaw > double.MinValue ? $"{r.Profit} ({r.ProfitPct})" : r.Profit,
             r.ProfitRaw <= double.MinValue ? FigureTone.Plain : r.ProfitRaw < 0 ? FigureTone.Bad : FigureTone.Good);

        List<RowDetailGroup> groups = [new(SalesText.OrdersDetailOrder, order)];
        if (supply.Count > 0) groups.Add(new(SalesText.OrdersDetailSupply, supply));
        groups.Add(new(SalesText.OrdersDetailMoney, money));
        return groups;
    }

    private async Task ReadPricesAsync(RowDetailsViewModel details)
    {
        try
        {
            if (await Task.Run(() => _market.PricesInScopeAsync("Everywhere", null, details.TypeId, RowDetailsViewModel.ChartDays)) is { } prices)
                details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errorLogger.Log(nameof(OrderTrackerViewModel), nameof(ReadPricesAsync), ex); }
    }

    // ── What the open orders come to ──────────────────────────────────────────

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>Of every order still open, whatever the filters list.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(List<TrackedOrderRowVm> orders)
    {
        var open = orders.Where(r => r.StatusRaw == "pending").ToList();
        if (open.Count == 0) return [];
        var lacking = open.Where(r => r.Shortfall > 0).ToList();
        var costed  = open.Where(r => r.ProfitRaw > double.MinValue).ToList();
        var profit  = costed.Sum(r => r.ProfitRaw);
        List<HeadlineFigure> figures =
        [
            new(SalesText.OrdersHeadOpen,  $"{open.Count:N0}"),
            new(SalesText.OrdersHeadShort, $"{lacking.Count:N0}", lacking.Count > 0 ? FigureTone.Bad : FigureTone.Good)
                { Detail = lacking.Count > 0 ? Plurals.Format(SalesText.ResourceManager, nameof(SalesText.ContractUnitsOther), lacking.Sum(r => r.Shortfall)) : "" },
        ];
        if (open.Where(r => !r.IsBuy).Sum(r => r.PurchaseRaw) is > 0 and var selling) figures.Add(new(SalesText.OrdersHeadSelling, IskText.Short(selling)));
        if (open.Where(r => r.IsBuy).Sum(r => r.PurchaseRaw) is > 0 and var buying)   figures.Add(new(SalesText.OrdersHeadBuying,  IskText.Short(buying)));
        if (costed.Count > 0)
            figures.Add(new(SalesText.ColProfit, IskText.Short(profit), profit < 0 ? FigureTone.Bad : FigureTone.Good)
                { Tip = costed.Count < open.Count ? string.Format(SalesText.TipOrdersHeadUncosted, open.Count - costed.Count) : null });
        return figures;
    }

    // ── Filters ───────────────────────────────────────────────────────────────
    public IReadOnlyList<OrderStatusFilter> StatusFilters { get; } =
    [
        new(SalesText.FilterActive,    "pending"),
        new(SalesText.FilterCompleted, "completed"),
        new(SalesText.FilterCanceled,  "canceled"),
        new(SalesText.FilterAll,       null),
    ];
    private OrderStatusFilter _statusFilter;
    public OrderStatusFilter StatusFilter
    {
        get => _statusFilter;
        set { this.RaiseAndSetIfChanged(ref _statusFilter, value ?? StatusFilters[0]); ApplyFilters(); }
    }

    private string _createdFrom = "";
    public string CreatedFrom { get => _createdFrom; set { this.RaiseAndSetIfChanged(ref _createdFrom, value); ApplyFilters(); } }
    private string _createdThru = "";
    public string CreatedThru { get => _createdThru; set { this.RaiseAndSetIfChanged(ref _createdThru, value); ApplyFilters(); } }
    private string _typeFilter = "";
    public string TypeFilter { get => _typeFilter; set { this.RaiseAndSetIfChanged(ref _typeFilter, value); ApplyFilters(); } }
    private string _buyerFilter = "";
    public string BuyerFilter { get => _buyerFilter; set { this.RaiseAndSetIfChanged(ref _buyerFilter, value); ApplyFilters(); } }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    public ReactiveCommand<Unit, Unit> AddCommand    { get; }
    public ReactiveCommand<Unit, Unit> EditCommand   { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }
    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    /// <summary>Shown in the filter for "do not filter" and "anything tagged at all".</summary>
    public static string AnyLabel    => WorklistText.FilterAny;
    public static string HasAnyLabel => SalesText.FilterLabelled;

    public BulkObservableCollection<string> LabelOptions { get; } = [AnyLabel, HasAnyLabel];

    private string _labelFilter = AnyLabel;
    public string LabelFilter
    {
        get => _labelFilter;
        set { this.RaiseAndSetIfChanged(ref _labelFilter, value ?? AnyLabel); ApplyFilters(); }
    }

    private readonly OrderLabelService _labels;

    public OrderTrackerViewModel(TrackedOrderStore orders,
                                 OrderContractFinder contracts,
                                 GameData game,
                                 OrderLabelService labels,
                                 EntityBrowserService entities,
                                 AppErrorLogger errorLogger,
                                 MarketDetailsService market,
                                 OrderFulfilmentService? fulfilment = null)
    {
        _market        = market;
        _orders        = orders;
        _contracts     = contracts;
        _game          = game;
        _labels        = labels;
        _entities      = entities;
        _errorLogger   = errorLogger;
        _fulfilment    = fulfilment;
        _statusFilter  = StatusFilters[0];   // Active (pending)

        AddCommand    = ReactiveCommand.CreateFromTask(AddAsync);
        EditCommand   = ReactiveCommand.CreateFromTask(EditAsync);
        DeleteCommand = ReactiveCommand.CreateFromTask(DeleteAsync);
        // The rows the fulfilment poll touches — a linked contract, an order it completed — are
        // written straight to the database, so this is how they reach the grid without a restart.
        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);

        foreach (var c in new[] { AddCommand, EditCommand, DeleteCommand, RefreshCommand })
            c.ThrownExceptions.Subscribe(ex => errorLogger.Log(nameof(OrderTrackerViewModel), "command", ex));

        // ⚠️ There was no automatic refresh at all. Everything that moves an order moves it in
        // the database — the fulfilment poll linking a contract, a store taking an order by mail
        // — and none of it went through this view model, so the grid was only ever as current as
        // the last time somebody pressed Refresh or reopened the tab.
        //
        // A minute is the backstop; a fulfilment pass that changed anything reloads the grid at
        // once, below, and an order added or edited here reloads it itself.
        _life.Keep(Observable.Interval(TimeSpan.FromSeconds(60))
            .ObserveOnUi("OrderTracker.AutoRefresh")
            .SubscribeAsyncSafe(_ => LoadAsync(), errorLogger, "OrderTracker.AutoRefresh"));
        if (fulfilment is not null)
        {
            Action onPass = () => OnUi.Post(() => _ = LoadAsync());
            _life.Follow(() => fulfilment.PassChanged += onPass, () => fulfilment.PassChanged -= onPass);
        }

        _ = LoadAsync();
    }

    /// <summary>⚠️ Guards against a slow load overlapping the next tick. Two passes filling the
    /// same collection would fight over it, and the second would finish with rows the first was
    /// still building.</summary>
    private bool _loading;

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var (orders, contractInfo) = await _orders.ListAsync();

            // The rows name their items in the interface language, and this first runs at start.
            await SdeNames.EnsureLoadedAsync();

            string Named(int id) => TrackedOrderWords.Contract(id, contractInfo);

            _all.Clear();
            foreach (var (o, typeName, storeName, unit, settled) in orders)
            {
                double? build = unit > 0 ? unit * o.Units : null;

                // One contract is named as it always was; several are counted and listed, and the
                // tip says what each carries and where it stands.
                var links = OrderContractLinks.Of(o);
                var label = links.Count switch
                {
                    0 => "",
                    1 => Named(links[0].ContractId),
                    _ => string.Format(SalesText.ContractsListed, links.Count, string.Join(", ", links.Select(l => l.ContractId))),
                };
                var tip = links.Count == 0 ? "" : TrackedOrderWords.Contracts(links, contractInfo)
                    + (o.LinkedContractId is { } open ? string.Format(SalesText.TipClickToOpenContract, open) : "");

                // ⚠️ Named, not positional. storeName, contractLabel and buildAsOf are three
                // optional strings in a row: passing them in the wrong order compiles perfectly
                // and puts the store's name in the Contract column, which is exactly what
                // happened when the Store column was added.
                _all.Add(new TrackedOrderRowVm(
                    o, typeName ?? string.Format(SalesText.TypeNumbered, o.TypeId), build,
                    storeName:     storeName,
                    contractLabel: label,
                    buildAsOf:     settled ? o.CompletedOn ?? "" : "",
                    contractTip:   tip));
            }
            // ⚠️ A contract linked since the last look is an order and a sale that have only just
            // become the same thing; this is where they find out about each other's labels. Same
            // call the Sales Tracker makes, and idempotent, so whichever is opened first does it.
            await _labels.SyncByContractAsync();

            _ = Task.WhenAll(_all.Select(r => r.LoadIconAsync()));   // one batch, off the cache after the first time

            // One query for every row's labels rather than one per row.
            var labels = await _labels.ForOrdersAsync(_all.Select(r => r.Id).ToList());
            foreach (var row in _all)
                row.SetLabels(labels.GetValueOrDefault(row.Id, []));

            var known = await _labels.AllAsync();
            await OnUi.InvokeAsync(() =>
            {
                var keep = LabelFilter;
                List<string> options = [AnyLabel, HasAnyLabel, .. known];
                if (options.SequenceEqual(LabelOptions)) return;   // refilling it for nothing leaves the box blank
                LabelOptions.ResetTo(options);
                // Held even when the label has just stopped existing, so a filter does not
                // silently widen to everything the moment its last order is untagged.
                _labelFilter = LabelOptions.Contains(keep) ? keep : AnyLabel;
                this.RaisePropertyChanged(nameof(LabelFilter));
            });

            _all.Sort((a, b) => b.CreatedSort.CompareTo(a.CreatedSort));
            ApplyFilters();
        }
        catch (Exception ex)
        {
            _errorLogger.Log("OrderTrackerViewModel", "Load", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
        }
        finally { _loading = false; }
    }

    /// <summary>How many of the filters behind "More filters" are set.</summary>
    public int MoreInUse => new[] { CreatedFrom.Length > 0 || CreatedThru.Length > 0, BuyerFilter.Length > 0, LabelFilter != AnyLabel }.Count(set => set);

    private void ApplyFilters()
    {
        this.RaisePropertyChanged(nameof(MoreInUse));
        IEnumerable<TrackedOrderRowVm> q = _all;

        if (_statusFilter?.Value is string s) q = q.Where(r => r.StatusRaw == s);
        if (TryDate(_createdFrom, out var from)) q = q.Where(r => r.Created.UtcDateTime.Date >= from);
        if (TryDate(_createdThru, out var thru)) q = q.Where(r => r.Created.UtcDateTime.Date <= thru);
        // The name the grid shows or the English one: names get pasted from websites and chat.
        if (!string.IsNullOrWhiteSpace(_typeFilter))
            q = q.Where(r => SdeNames.Matches(SdeNameKind.Type, r.TypeId, r.TypeEnglish, _typeFilter));
        if (!string.IsNullOrWhiteSpace(_buyerFilter))
            q = q.Where(r => r.Buyer.Contains(_buyerFilter, StringComparison.OrdinalIgnoreCase));

        // Filtered off the rows' own labels rather than by querying again: they were loaded with
        // the rows, and a filter that went back to the database on every keystroke elsewhere in
        // this bar would be the slow part of a fast panel.
        if (_labelFilter == HasAnyLabel)
            q = q.Where(r => r.LabelList.Count > 0);
        else if (_labelFilter != AnyLabel && !string.IsNullOrWhiteSpace(_labelFilter))
            q = q.Where(r => r.LabelList.Any(
                    l => string.Equals(l, _labelFilter, StringComparison.OrdinalIgnoreCase)));

        // Rebuilding the rows drops the DataGrid's selection, which greys out Edit and Delete. A
        // reload replaces every row object, so the order has to be found again by id.
        var keepId = Selected?.Id;

        var list = q.ToList();

        // In place where the rows and their order have not changed, so a timed refresh does not
        // blank the grid and throw away the reader's scroll position. Falls back to a single
        // reset when the shape of the list changes.
        _filling = true;
        Rows.SyncTo(list, r => r.Id, r => r.Signature);
        _filling = false;

        if (keepId is { } id) Selected = Rows.FirstOrDefault(r => r.Id == id);
        Headline = HeadlineOf(_all);
        StatusText = Plurals.Format(SalesText.ResourceManager, nameof(SalesText.OrdersShownOther), list.Count);
    }

    private static bool TryDate(string s, out DateTime date)
    {
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) { date = d.Date; return true; }
        date = default; return false;
    }

    // ── CRUD ──────────────────────────────────────────────────────────────────
    /// <summary>
    /// Puts one label on several orders at once — the grid's right-click.
    ///
    /// <para>Takes the rows given rather than the single Selected row, because tagging a
    /// selection is the whole point: labelling twenty orders one at a time is not a feature
    /// anybody would use.</para>
    /// </summary>
    public async Task AddLabelToAsync(IReadOnlyList<TrackedOrderRowVm> rows, string label)
    {
        var clean = OrderLabelService.Clean(label);
        if (clean.Length == 0 || rows.Count == 0) return;

        try
        {
            await _labels.AddAsync(rows.Select(r => r.Id).ToList(), clean);
            await LoadAsync();
            StatusText = string.Format(SalesText.StatusLabelled, rows.Count, clean);
        }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(OrderTrackerViewModel), nameof(AddLabelToAsync), ex);
            StatusText = string.Format(SalesText.StatusLabelFailed, ex.Message);
        }
    }

    /// <summary>Takes one label off several orders — the other half of the right-click.</summary>
    public async Task RemoveLabelFromAsync(IReadOnlyList<TrackedOrderRowVm> rows, string label)
    {
        var clean = OrderLabelService.Clean(label);
        if (clean.Length == 0 || rows.Count == 0) return;

        try
        {
            // ⚠️ A removal, not a replace of what is left. Only a removal can be carried across
            // to the sale sharing this order's contract — "here is the new set" cannot, because
            // this box never showed what the sale carried.
            await _labels.RemoveAsync(rows.Select(r => r.Id).ToList(), clean);

            await LoadAsync();
            StatusText = string.Format(SalesText.StatusLabelRemoved, clean, rows.Count);
        }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(OrderTrackerViewModel), nameof(RemoveLabelFromAsync), ex);
        }
    }

    /// <summary>The labels a picker should offer.</summary>
    public Task<List<string>> KnownLabelsAsync() => _labels.AllAsync();

    private async Task AddAsync()
    {
        if (ShowOrderDialog is null) return;
        var r = await ShowOrderDialog(null);
        if (r is null) return;
        try
        {
            var id = await _orders.AddAsync(r);
            _fulfilment?.Nudge();   // a new order is matched against stock, jobs and contracts now, not at the next pass

            // ⚠️ After the save, because the labels key off the id the insert just assigned.
            if (r.Labels is { Count: > 0 }) await _labels.SetAsync(id, r.Labels);

            await LoadAsync();
        }
        catch (Exception ex) { _errorLogger.Log("OrderTrackerViewModel", "Add", ex); StatusText = AppErrorLogger.Line(CommonText.CouldNotAdd, ex); }
    }

    private async Task EditAsync()
    {
        if (ShowOrderDialog is null || Selected is null) return;
        var r = await ShowOrderDialog(Selected.ToDialog());
        if (r is null) return;
        try
        {
            var id = Selected.Id;
            if (!await _orders.SaveAsync(id, r)) return;
            _fulfilment?.Nudge();

            // Null means the dialog did not touch them; a list — empty included — is what the
            // box was left holding, so clearing every chip really does clear the labels.
            if (r.Labels is not null) await _labels.SetAsync(id, r.Labels);

            await LoadAsync();
        }
        catch (Exception ex) { _errorLogger.Log("OrderTrackerViewModel", "Edit", ex); StatusText = AppErrorLogger.Line(CommonText.CouldNotSave, ex); }
    }


    private async Task DeleteAsync()
    {
        if (Selected is null) return;
        try
        {
            await _orders.DeleteAsync(Selected.Id);
            await LoadAsync();
        }
        catch (Exception ex) { _errorLogger.Log("OrderTrackerViewModel", "Delete", ex); StatusText = AppErrorLogger.Line(CommonText.CouldNotDelete, ex); }
    }

    /// <summary>The contracts the add/edit dialog searches; none, and logged, when they cannot be read.</summary>
    public async Task<List<OrderContract>> ContractsAsync(bool incoming)
    {
        try { return await _contracts.ListAsync(incoming); }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(OrderTrackerViewModel), nameof(ContractsAsync), ex);
            return [];
        }
    }

    /// <summary>Type search for the add/edit dialog: best match first (<see cref="GameData.FindItemsAsync"/>).</summary>
    public async Task<List<TypeResultVm>> SearchTypesAsync(string text) =>
        [.. (await _game.FindItemsAsync(text, limit: TypeSearchLimit)).Select(r => new TypeResultVm(r.TypeId, r.Name))];

    /// <summary>
    /// ⚠️ Deep enough that a short common word still reaches the item wanted. At the old fifty
    /// an entry like "Ammo" was buried under every longer name sharing the word, and there was no
    /// way to type past it — the list simply did not go that far.
    /// </summary>
    private const int TypeSearchLimit = 200;

    /// <summary>
    /// Buyer candidates: characters and corporations, from what the app already knows.
    ///
    /// <para>⚠️ Local only — Characters, Corporations and the shared UniverseNames cache. No ESI
    /// search: a buyer is somebody you have dealt with, so they are almost always already named
    /// somewhere in the database, and reaching out on every keystroke would put an ESI round trip
    /// behind a text box. A name the search cannot reach is still typeable; it simply saves
    /// without an id and does not link.</para>
    /// </summary>
    /// <summary>
    /// Who the order is for: any character or corporation in the game, not only the ones this
    /// install has already met.
    ///
    /// <para>⚠️ Searching our own records and the resolved-name cache was the whole bug. Those
    /// hold entities the app has had some other reason to look up, so a real pilot who had never
    /// appeared in a killmail, contract or chat log simply was not found — and anyone can be a
    /// buyer. EntityBrowserService.SearchWithEsiAsync asks ESI when the cache falls short and
    /// writes what it finds back, so the second search for a name is local.</para>
    ///
    /// <para>Both kinds, merged: a buyer is as often a corporation as a character, and which one
    /// it is is not something the typist should have to declare first.</para>
    /// </summary>
    public async Task<List<BuyerResultVm>> SearchBuyersAsync(string text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length < 3) return [];

        var chars = await _entities.SearchWithEsiAsync(EntityKind.Pilot,      trimmed);
        var corps = await _entities.SearchWithEsiAsync(EntityKind.PlayerCorp, trimmed);

        return chars.Select(m => new BuyerResultVm(m.Id, m.Name, SalesText.BuyerCharacter,   "character"))
            .Concat(corps.Select(m => new BuyerResultVm(m.Id, m.Name, SalesText.BuyerCorporation, "corporation")))
            .GroupBy(b => b.Id).Select(g => g.First())
            // ⚠️ Re-ranked across both lists. Each arrives sorted within itself, so simply
            // concatenating them puts every character ahead of a corporation that matches better.
            .OrderBy(b => GameData.Rank(b.Name, trimmed))
            .ThenBy(b => b.Name.Length)
            .ThenBy(b => b.Name)
            .Take(50)
            .ToList();
    }
}
