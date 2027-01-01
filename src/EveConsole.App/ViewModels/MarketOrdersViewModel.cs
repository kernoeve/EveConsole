using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Collections;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>What both of Market Orders' lists show of an order, and what it opens.</summary>
public abstract class MarketOrderRowVm(long orderId, bool isBuy, int typeId, string typeName, long locationId, string locationName, OrderHolder holder, decimal? buildCost)
{
    public long OrderId    { get; } = orderId;
    public bool IsBuy      { get; } = isBuy;
    public int  TypeId     { get; } = typeId;
    public long LocationId { get; } = locationId;
    public OrderHolder Holder { get; } = holder;

    public string Side         { get; } = isBuy ? MarketText.OrderSideBuy : MarketText.OrderSideSell;
    public string TypeName     { get; } = SdeNames.Type(typeId, typeName.Length > 0 ? typeName : string.Format(CommonText.TypeNumbered, typeId));
    public string LocationName { get; } = locationName.Length > 0 ? SdeNames.Location(locationId, locationName) : locationId.ToString(CultureInfo.InvariantCulture);
    public string Owner        { get; } = holder.OwnerName.Length > 0 ? holder.OwnerName
        : string.Format(holder.IsCorporation ? MarketText.CorpNumbered : MarketText.CharacterNumbered, holder.OwnerId);
    public string PlacedBy     { get; } = holder.PlacedByName;
    public string? OwnerPicture    { get; } = holder.IsCorporation ? $"corporations/{holder.OwnerId}/logo?size=32" : Portrait(holder.OwnerId);
    public string? PlacedByPicture { get; } = Portrait(holder.PlacedById);
    private static string? Portrait(long character) => character > 0 ? $"characters/{character}/portrait?size=32" : null;
    public decimal BuildCost     { get; } = buildCost ?? -1;
    public string  BuildCostText { get; } = buildCost is { } b ? $"{b:N2}" : "—";

    public void OpenItem() => EntityNavigator.Instance.Item(TypeId);
    public void OpenLocation()
    {
        if (LocationId < GameData.FirstStructureId) EntityNavigator.Instance.Entity(EntityKind.Station, LocationId);
        else EntityNavigator.Instance.Structure(LocationId);
    }
    public void OpenOwner() => EntityNavigator.Instance.Entity(Holder.IsCorporation ? EntityKind.PlayerCorp : EntityKind.Pilot, Holder.OwnerId);
}

/// <summary>One open order.</summary>
public sealed class OpenOrderRowVm(OpenOrder o) : MarketOrderRowVm(o.OrderId, o.IsBuy, o.TypeId, o.TypeName, o.LocationId, o.LocationName, o.Holder, o.BuildCost)
{
    public OpenOrder Order { get; } = o;

    public OrderState State     => Order.State;
    /// <summary>The most urgent first.</summary>
    public int        StateRank => (int)Order.State;
    public string     StateText { get; } = MarketOrderWords.State(o);
    public IBrush StateColor { get; } = o.NeedsAttention ? Palette.Warn : o.State == OrderState.Best ? Palette.Good : Palette.TextFaint;

    /// <summary>All that is wrong with it, where the state names only the most urgent.</summary>
    public string? StateTip { get; } = Tip(o);

    public decimal Price     => Order.Price;
    public string  PriceText { get; } = $"{o.Price:N2}";

    public decimal  Rival      { get; } = o.Rival?.Price ?? -1;
    public string   RivalText  { get; } = o.Rival is { } r ? $"{r.Price:N2}" : "—";
    public string?  RivalTip   { get; } = !o.IsTracked && o.Rival is null ? MarketText.TipOrdersNotTracked
        : o.Rival is null ? MarketText.TipOrdersNoOther
        : o.RivalLocationName.Length > 0
            ? string.Format(MarketText.TipOrderFromElsewhere, SdeNames.Location(o.Rival.LocationId, o.RivalLocationName), RangeText(o.Rival.Range))
            : null;
    public IBrush   RivalColor { get; } = o.IsBeaten ? Palette.Warn : o.Rival is null ? Palette.TextFaint : Palette.TextPrimary;

    /// <summary>How far the best other order is ahead; empty when it isn't.</summary>
    public decimal Behind     { get; } = o.IsBeaten ? o.Behind ?? 0 : 0;
    public string  BehindText { get; } = o is { IsBeaten: true, Behind: { } b } ? $"{b:N2}" : "";

    public bool    HasPriceToSet  => Order.BeatingPrice is not null;
    public decimal PriceToSet     => Order.BeatingPrice ?? -1;
    public string  PriceToSetText { get; } = o.BeatingPrice is { } p ? $"{p:N2}" : "";
    /// <summary>As the game's own field takes it: no separators, and a point for the cents.</summary>
    public string  PriceToCopy    { get; } = o.BeatingPrice is { } p ? p.ToString("0.##", CultureInfo.InvariantCulture) : "";

    public string RemainingText { get; } = $"{o.VolumeRemain:N0} / {o.VolumeTotal:N0}";
    public double RemainingPct  { get; } = o.VolumeTotal > 0 ? (double)o.VolumeRemain / o.VolumeTotal : 0;
    public string PctText       => $"{RemainingPct:P0}";
    public IBrush RemainingColor { get; } = o.IsLow ? Palette.Warn : Palette.TextPrimary;

    public decimal IskLeft     => Order.IskLeft;
    public string  IskLeftText { get; } = IskText.Short(o.IskLeft);

    public DateTimeOffset ExpiresAt => Order.ExpiresAt;
    public string ExpiresText { get; } = StandingBuyOrderService.FormatExpiry(o.ExpiresAt, AppClock.UtcNow);

    /// <summary>What the row shows: one that reads the same is left as it is by a refresh.</summary>
    public string Signature => string.Join('|', StateText, TypeName, LocationName, Owner, Holder.IsPersonal, PlacedBy, PriceText, BuildCostText, RivalText, PriceToSetText, RemainingText, ExpiresText);

    public static string RangeText(string range) => range switch
    {
        "region"      => MarketText.OrderRangeRegion,
        "solarsystem" => MarketText.OrderRangeSystem,
        _ => int.TryParse(range, out var jumps) ? Plurals.Format(MarketText.ResourceManager, nameof(MarketText.OrderRangeJumpsOther), jumps) : range,
    };

    private static string? Tip(OpenOrder o)
    {
        List<string> parts = [];
        if (o.IsBeaten)   parts.Add($"{(o.IsBuy ? MarketText.OrderStateOutbid : MarketText.OrderStateUndercut)}: {o.Behind:N2} ISK");
        if (o.IsLow)      parts.Add(string.Format(MarketText.NoteBelowVolume, StandingBuyOrderService.LowRemainingThresholdPercent));
        if (o.IsExpiring) parts.Add(string.Format(MarketText.NoteUnderDuration, StandingBuyOrderService.LowTimeThresholdPercent));
        if (!o.IsTracked && o.Rival is null) parts.Add(MarketText.TipOrdersNotTracked);
        return parts.Count == 0 ? null : string.Join("\n", parts);
    }
}

/// <summary>One order that has ended.</summary>
public sealed class PastOrderRowVm(PastOrder o) : MarketOrderRowVm(o.OrderId, o.IsBuy, o.TypeId, o.TypeName, o.LocationId, o.LocationName, o.Holder, o.BuildCost)
{
    public PastOrder Order { get; } = o;

    public string ResultText { get; } = o.Outcome switch
    {
        OrderOutcome.Filled    => MarketText.OrderResultFilled,
        OrderOutcome.Cancelled => MarketText.OrderResultCancelled,
        _                      => MarketText.OrderResultExpired,
    };
    public IBrush ResultColor { get; } = o.Outcome == OrderOutcome.Filled ? Palette.Good : Palette.TextMuted;

    public decimal Price      => Order.Price;
    public string  PriceText  { get; } = $"{o.Price:N2}";
    public long    Traded     => Order.VolumeTraded;
    public string  TradedText { get; } = $"{o.VolumeTraded:N0} / {o.VolumeTotal:N0}";
    public decimal Isk        => Order.Isk;
    public string  IskShort   { get; } = IskText.ShortOrDash(o.Isk);

    public DateTimeOffset Placed     => Order.Opened;
    public string         PlacedText { get; } = $"{o.Opened.ToLocalTime():yyyy-MM-dd HH:mm}";
    public DateTimeOffset Ended      { get; } = o.Ended ?? DateTimeOffset.MinValue;
    public string         EndedText  { get; } = o.Ended is { } e ? $"{e.ToLocalTime():yyyy-MM-dd HH:mm}" : "";
    public TimeSpan       Took       { get; } = o.Ended is { } e ? e - o.Opened : TimeSpan.MinValue;
    public string         TookText   { get; } = o.Ended is { } e ? Length(e - o.Opened) : "";

    public string Signature => string.Join('|', ResultText, TypeName, LocationName, Owner, Holder.IsPersonal, PlacedBy, PriceText, BuildCostText, TradedText, PlacedText, EndedText);

    private static string Length(TimeSpan t) => t.TotalDays >= 1
        ? string.Format(CommonText.DurationDaysHoursMinutes, (int)t.TotalDays, t.Hours, t.Minutes)
        : string.Format(CommonText.DurationHoursMinutes, (int)t.TotalHours, t.Minutes);
}

/// <summary>
/// Market Orders: every order of the user's characters and corporations in one list, with what each needs, and those that have ended.
/// </summary>
public sealed class MarketOrdersViewModel : ReactiveObject, IDisposable
{
    /// <summary>Which side of the market; null for both.</summary>
    public IReadOnlyList<Choice<bool?>> Sides { get; } =
        [new(null, MarketText.OrdersFilterBothSides), new(true, MarketText.OrderSideBuy), new(false, MarketText.OrderSideSell)];

    /// <summary>A state, "attention" for the three that need something, or "" for all.</summary>
    public IReadOnlyList<Choice<string>> States { get; } =
    [
        new("", MarketText.FilterAllStatuses), new("attention", MarketText.OrdersFilterNeedAttention),
        new(nameof(OrderState.Beaten), $"{MarketText.OrderStateUndercut} / {MarketText.OrderStateOutbid}"),
        new(nameof(OrderState.Expiring), MarketText.OrderStateExpiring), new(nameof(OrderState.Low), MarketText.OrderStateLow),
        new(nameof(OrderState.Best), MarketText.OrderStateBest), new(nameof(OrderState.Unknown), MarketText.OrderStateUnknown),
    ];

    public IReadOnlyList<Choice<OrderOutcome?>> Results { get; } =
    [
        new(null, MarketText.OrdersFilterAllResults), new(OrderOutcome.Filled, MarketText.OrderResultFilled),
        new(OrderOutcome.Expired, MarketText.OrderResultExpired), new(OrderOutcome.Cancelled, MarketText.OrderResultCancelled),
    ];

    /// <summary>How far back the past orders go, in days; 0 for all.</summary>
    public IReadOnlyList<Choice<int>> Periods { get; } =
        [new(30, MarketText.PeriodLast30Days), new(90, MarketText.PeriodLast90Days), new(365, MarketText.PeriodLast365Days), new(0, MarketText.PeriodAllTime)];

    private static readonly (string Type, long Id) Everyone = ("", 0), Personal = ("personal", 0);

    /// <summary>Everyone, the characters and personal corporations, then each holder of an order.</summary>
    public ObservableCollection<Choice<(string Type, long Id)>> Owners { get; } =
        [new(Everyone, MarketText.OrdersFilterAllOwners), new(Personal, MarketText.ScopeAllCharsCorps)];
    public ObservableCollection<Choice<long>> Stations { get; } = [new(0, MarketText.OrdersFilterAllStations)];

    // Views, not the rows: the sort and the filter live there, so both survive a refresh and the tab being left.
    public DataGridCollectionView OpenView { get; }
    public DataGridCollectionView PastView { get; }

    private readonly MarketOrdersService _orders;
    private readonly MarketDetailsService _market;
    private readonly Autopilot           _game;
    private readonly AppErrorLogger      _errors;
    private readonly ToolLife            _life = new();
    private readonly BulkObservableCollection<OpenOrderRowVm> _open = [];
    private readonly BulkObservableCollection<PastOrderRowVm> _past = [];
    private int _reading;

    public MarketOrdersViewModel(MarketOrdersService orders, MarketDetailsService market, Autopilot game, AppErrorLogger errors)
    {
        _orders = orders;
        _market = market;
        _game   = game;
        _errors = errors;
        _side    = Sides[0];
        _state   = States[0];
        _result  = Results[0];
        _period  = Periods[1];
        _owner   = Owners[1];
        _station = Stations[0];
        OpenView = new DataGridCollectionView(_open) { Filter = o => o is OpenOrderRowVm r && Shows(r) };
        PastView = new DataGridCollectionView(_past) { Filter = o => o is PastOrderRowVm r && Shows(r) };
        Polls = new PolledReload(LoadAsync);
        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        // The market is read on its own schedule, and time runs out by itself.
        _life.Keep(Observable.Interval(TimeSpan.FromMinutes(5)).ObserveOnUi("MarketOrders.AutoRefresh").Subscribe(async _ => await LoadAsync()));
        _life.OnChanged(DataArea.Owners, () => _ = LoadAsync());
        _ = LoadAsync();
    }

    public void Dispose() => _life.Dispose();

    /// <summary>Reads again when a poll has brought orders.</summary>
    public PolledReload Polls { get; }
    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    // A pick list being refilled lets go of its choice for a moment: null is never the user's.
    private Choice<bool?> _side;
    public Choice<bool?> Side { get => _side; set => Pick(ref _side, value, nameof(Side)); }
    private Choice<string> _state;
    public Choice<string> State { get => _state; set => Pick(ref _state, value, nameof(State)); }
    private Choice<OrderOutcome?> _result;
    public Choice<OrderOutcome?> Result { get => _result; set => Pick(ref _result, value, nameof(Result)); }
    private Choice<(string Type, long Id)> _owner;
    public Choice<(string Type, long Id)> Owner { get => _owner; set => Pick(ref _owner, value, nameof(Owner)); }
    private Choice<long> _station;
    public Choice<long> Station { get => _station; set => Pick(ref _station, value, nameof(Station)); }
    private Choice<int> _period;
    public Choice<int> Period
    {
        get => _period;
        set { if (value is null || value == _period) return; this.RaiseAndSetIfChanged(ref _period, value); _ = LoadAsync(); }
    }

    private string _itemName = "";
    public string ItemName { get => _itemName; set { this.RaiseAndSetIfChanged(ref _itemName, value ?? ""); Filter(); } }

    private void Pick<T>(ref T field, T value, string property) where T : class
    {
        if (value is null || value == field) return;
        field = value;
        this.RaisePropertyChanged(property);
        Filter();
    }

    private int _tabIndex;
    /// <summary>0 for the open orders, 1 for the past ones.</summary>
    public int TabIndex
    {
        get => _tabIndex;
        set { this.RaiseAndSetIfChanged(ref _tabIndex, value); this.RaisePropertyChanged(nameof(IsPast)); Total(); Say(); Describe(); }
    }
    public bool IsPast => _tabIndex == 1;

    private OpenOrderRowVm? _selected;
    /// <summary>The open order highlighted; kept over a refresh.</summary>
    public OpenOrderRowVm? Selected { get => _selected; set { if (value == _selected) return; this.RaiseAndSetIfChanged(ref _selected, value); Describe(); } }
    private PastOrderRowVm? _selectedPast;
    public PastOrderRowVm? SelectedPast { get => _selectedPast; set { if (value == _selectedPast) return; this.RaiseAndSetIfChanged(ref _selectedPast, value); Describe(); } }

    // ── The order picked, beside the table ────────────────────────────────────

    /// <summary>How many of the orders at a station the panel lists.</summary>
    private const int BestShown = 6;

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the order picked on the tab shown; null for none.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }

    private void Describe()
    {
        Details = IsPast ? _selectedPast is { } past ? DetailsOf(past, [new(MarketText.ColOrderResult, past.ResultText), new(MarketText.ColPrice, past.PriceText), new(MarketText.ColTraded, past.TradedText),
                                                            new("ISK", past.IskShort), new(MarketText.ColOrderPlaced, past.PlacedText), new(MarketText.ColOrderEnded, past.EndedText)], past.Order.Price) : null
                : _selected is { } open ? DetailsOf(open, LinesOf(open), open.Price) : null;
        if (Details is { } details) _ = ReadMarketAsync(details, IsPast ? _selectedPast! : _selected!);
    }

    private static List<RowDetailLine> LinesOf(OpenOrderRowVm r)
    {
        List<RowDetailLine> lines =
        [
            new(MarketText.ColStatus, r.StateText, r.Order.NeedsAttention ? FigureTone.Warn : r.State == OrderState.Best ? FigureTone.Good : FigureTone.Plain),
            new(MarketText.ColPrice, r.PriceText),
            new(MarketText.ColBestOther, r.RivalText),
        ];
        if (r.BehindText.Length > 0) lines.Add(new(MarketText.ColOrderBehind, r.BehindText, FigureTone.Warn));
        if (r.HasPriceToSet) lines.Add(new(MarketText.ColPriceToSet, r.PriceToSetText));
        lines.Add(new(MarketText.ColRemaining, r.RemainingText, r.Order.IsLow ? FigureTone.Warn : FigureTone.Plain));
        lines.Add(new(MarketText.ColIskLeft, r.IskLeftText));
        if (r.IsBuy)
        {
            lines.Add(new(MarketText.OrdersIskEscrow, IskText.Short(r.Order.Escrow)));
            lines.Add(new(MarketText.DetailRange, r.Order.Range == "station" ? AssetsText.RangeStation : OpenOrderRowVm.RangeText(r.Order.Range)));
        }
        lines.Add(new(MarketText.ColOrderPlaced, r.Order.Issued.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        lines.Add(new(MarketText.ColExpires, r.ExpiresText, r.Order.IsExpiring ? FigureTone.Warn : FigureTone.Plain));
        return lines;
    }

    private RowDetailsViewModel DetailsOf(MarketOrderRowVm r, List<RowDetailLine> lines, decimal price)
    {
        if (r.BuildCost > 0)
        {
            var above = price - r.BuildCost;
            lines.Add(new(IndustryText.ColBuildCost, r.BuildCostText));
            lines.Add(new(MarketText.DetailAboveBuild, $"{IskText.Short(above)} ({(above / r.BuildCost).ToString("+0.0%;-0.0%;0.0%")})", r.IsBuy ? FigureTone.Plain : above < 0 ? FigureTone.Bad : FigureTone.Good));
        }
        return new RowDetailsViewModel(r.TypeId, r.TypeName, () => { if (IsPast) SelectedPast = null; else Selected = null; })
        {
            Under  = $"{r.Side} · {r.LocationName}",
            Groups = [new(MarketText.DetailThisOrder, lines)],
        };
    }

    private async Task ReadMarketAsync(RowDetailsViewModel details, MarketOrderRowVm r)
    {
        try
        {
            var (best, prices) = await Task.Run(async () =>
                (await _market.BestAtAsync(r.LocationId, r.TypeId, r.IsBuy, BestShown), await _market.PricesAtAsync(r.LocationId, r.TypeId, RowDetailsViewModel.ChartDays)));
            if (best.Count > 0)
                details.Groups = [.. details.Groups, new(r.IsBuy ? MarketText.DetailBestBuys : MarketText.DetailBestSells,
                    [.. best.Select(o => o.IsOurs ? new RowDetailLine(string.Format(MarketText.DetailYours, $"{o.Price:N2}"), $"{o.Units:N0}", FigureTone.Good) : new RowDetailLine($"{o.Price:N2}", $"{o.Units:N0}"))])];
            if (prices is not null) details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errors.Log(nameof(MarketOrdersViewModel), nameof(ReadMarketAsync), ex); }
    }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What needs doing and what is tied up; on the past orders, what they brought and took.</summary>
    public IReadOnlyList<HeadlineFigure> Headline { get => _headline; private set => this.RaiseAndSetIfChanged(ref _headline, value); }
    private string _nothing = "";
    /// <summary>In place of the figures, where there is no order to count.</summary>
    public string Nothing { get => _nothing; private set => this.RaiseAndSetIfChanged(ref _nothing, value); }
    private string _dataAge = "";
    /// <summary>When the orders and the market were read, which is never the same moment.</summary>
    public string DataAge { get => _dataAge; private set => this.RaiseAndSetIfChanged(ref _dataAge, value); }
    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    public async Task LoadAsync()
    {
        var mine = ++_reading;
        if (_open.Count == 0 && _past.Count == 0) StatusText = CommonText.Loading;
        try
        {
            DateTimeOffset? since = _period.Value == 0 ? null : AppClock.UtcNow.AddDays(-_period.Value);
            var (open, past) = await Task.Run(async () => (await _orders.OpenAsync(), await _orders.PastAsync(since)));
            // The rows name their items in the interface language.
            await SdeNames.EnsureLoadedAsync();
            if (mine != _reading) return;   // a later reading has started: that one is shown

            var kept = _selected?.OrderId;
            _open.SyncTo([.. open.Orders.Select(o => new OpenOrderRowVm(o)).OrderBy(r => r.StateRank).ThenByDescending(r => r.IskLeft)], r => r.OrderId, r => r.Signature);
            _past.SyncTo([.. past.Select(o => new PastOrderRowVm(o))], r => r.OrderId, r => r.Signature);
            Selected = _open.FirstOrDefault(r => r.OrderId == kept);

            DataAge   = open.OrdersAt is not { } at || open.Orders.Count == 0 ? ""
                      : open.MarketAt is { } market ? string.Format(MarketText.OrdersDataAge, at.ToLocalTime(), market.ToLocalTime())
                      : string.Format(MarketText.OrdersDataAgeNoMarket, at.ToLocalTime());
            FillChoices();
            Filter();
        }
        catch (Exception ex)
        {
            _errors.Log(nameof(MarketOrdersViewModel), nameof(LoadAsync), ex);
            if (mine == _reading) StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
    }

    private void FillChoices()
    {
        var rows = _open.Concat<MarketOrderRowVm>(_past).ToList();
        ListSync.Sync(Owners, [Owners[0], Owners[1], .. rows.DistinctBy(r => (r.Holder.OwnerType, r.Holder.OwnerId))
            .Select(r => new Choice<(string Type, long Id)>((r.Holder.OwnerType, r.Holder.OwnerId), r.Owner)).OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase)], c => c.Value);
        ListSync.Sync(Stations, [Stations[0], .. rows.DistinctBy(r => r.LocationId)
            .Select(r => new Choice<long>(r.LocationId, r.LocationName)).OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase)], c => c.Value);
        // One whose last order has gone is no longer in the list.
        if (!Owners.Contains(_owner))     { _owner   = Owners[1];   this.RaisePropertyChanged(nameof(Owner)); }
        if (!Stations.Contains(_station)) { _station = Stations[0]; this.RaisePropertyChanged(nameof(Station)); }
    }

    private bool IsOwners(MarketOrderRowVm r) => _owner.Value == Everyone
        || (_owner.Value == Personal ? r.Holder.IsPersonal : (r.Holder.OwnerType, r.Holder.OwnerId) == _owner.Value);

    private bool Passes(MarketOrderRowVm r) =>
        (_side.Value is null || r.IsBuy == _side.Value)
        && IsOwners(r)
        && (_station.Value == 0 || r.LocationId == _station.Value)
        && (_itemName.Trim().Length == 0 || r.TypeName.Contains(_itemName.Trim(), StringComparison.CurrentCultureIgnoreCase));

    private bool Shows(OpenOrderRowVm r) => Passes(r)
        && (_state.Value.Length == 0 || (_state.Value == "attention" ? r.Order.NeedsAttention : r.State.ToString() == _state.Value));

    private bool Shows(PastOrderRowVm r) => Passes(r) && (_result.Value is null || r.Order.Outcome == _result.Value);

    private void Filter()
    {
        OpenView.Refresh();
        PastView.Refresh();
        Total();
        Say();
    }

    /// <summary>For whoever is chosen, whatever else is filtered out.</summary>
    private void Total()
    {
        Headline = IsPast ? PastFigures([.. _past.Where(IsOwners).Select(r => r.Order)]) : OpenFigures([.. _open.Where(IsOwners).Select(r => r.Order)]);
        Nothing  = Headline.Count > 0 ? "" : IsPast ? MarketText.NoOrdersForSelection : MarketText.OrdersNone;
    }

    private static List<HeadlineFigure> OpenFigures(List<OpenOrder> orders)
    {
        if (orders.Count == 0) return [];
        var need = orders.Count(o => o.NeedsAttention);
        List<HeadlineFigure> figures =
        [
            new(MarketText.OrdersFilterNeedAttention, $"{need:N0}", need > 0 ? FigureTone.Warn : FigureTone.Good)
                { Detail = string.Format(MarketText.HeadOfLimit, $"{orders.Count:N0}") },
        ];
        // What the ones needing attention need, each counted once.
        foreach (var (state, name) in new[]
                 {
                     // One word for both in some languages.
                     (OrderState.Beaten, string.Join(" / ", new[] { MarketText.OrderStateUndercut, MarketText.OrderStateOutbid }.Distinct())),
                     (OrderState.Expiring, MarketText.OrderStateExpiring), (OrderState.Low, MarketText.OrderStateLow),
                 })
            if (orders.Count(o => o.State == state) is > 0 and var n)
                figures.Add(new(name, $"{n:N0}"));
        figures.Add(new(MarketText.OrdersIskSelling, IskText.Short(orders.Where(o => !o.IsBuy).Sum(o => o.IskLeft))));
        figures.Add(new(MarketText.OrdersIskEscrow, IskText.Short(orders.Where(o => o.IsBuy).Sum(o => o.Escrow))));
        return figures;
    }

    private static List<HeadlineFigure> PastFigures(List<PastOrder> orders) => orders.Count == 0 ? [] :
    [
        new(MarketText.HeadSold, IskText.Short(orders.Where(o => !o.IsBuy).Sum(o => o.Isk)), FigureTone.Good),
        new(MarketText.HeadBought, IskText.Short(orders.Where(o => o.IsBuy).Sum(o => o.Isk))),
        new(MarketText.OrderResultFilled, $"{orders.Count(o => o.Outcome == OrderOutcome.Filled):N0}")
            { Detail = string.Format(MarketText.HeadOfLimit, $"{orders.Count:N0}") },
    ];

    private void Say() => StatusText = IsPast
        ? string.Format(MarketText.OrdersShown, PastView.Count, _past.Count)
        : string.Format(MarketText.OrdersShown, OpenView.Count, _open.Count);

    /// <summary>Who could be shown the item in the game: whoever placed the order, or anyone logged in when that isn't one of the user's.</summary>
    public async Task<(IReadOnlyList<CharacterPlace> Online, string? PlacedByOffline)> GameCharactersAsync(MarketOrderRowVm row)
    {
        var online = await Task.Run(() => _game.OnlineAsync());
        if (!row.Holder.PlacedByUs) return (online, null);
        var placer = online.Where(c => c.Id == row.Holder.PlacedById).ToList();
        return (placer, placer.Count == 0 ? row.Holder.PlacedByName : null);
    }

    /// <summary>Shows the item in a character's market window in the game. What came of it, to tell the user, and whether it worked.</summary>
    public async Task<(string Said, bool Worked)> OpenInGameAsync(MarketOrderRowVm row, CharacterPlace character)
    {
        try
        {
            var problem = await Task.Run(() => _game.OpenMarketAsync(character.Id, row.TypeId));
            return problem is null
                ? (string.Format(MarketText.ToastOpenedInGame, row.TypeName, character.Name), true)
                : (string.Format(MarketText.ToastNotOpenedInGame, character.Name, AutopilotText.Why(problem)), false);
        }
        catch (Exception ex)
        {
            _errors.Log(nameof(MarketOrdersViewModel), nameof(OpenInGameAsync), ex);
            return (string.Format(CommonText.ErrorWithMessage, ex.Message), false);
        }
    }

    /// <summary>Something the view was doing went wrong: logged, as the view has no log of its own.</summary>
    public void Failed(string what, Exception ex) => _errors.Log(nameof(MarketOrdersViewModel), what, ex);
}
