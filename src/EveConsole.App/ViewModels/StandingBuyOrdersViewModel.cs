using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI;
using ReactiveUI.Reactive;
using Avalonia.Media;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>One row in the Standing Buy Orders grid.</summary>
public class StandingBuyOrderRowVm(StandingBuyOrderRow r)
{
    public long   DbId         { get; } = r.DbId;
    public int    TypeId       { get; } = r.TypeId;

    /// <summary>The item as the screen names it — here, on the Overview panel, and in both grids'
    /// sorts and copies. Nothing reads it back: the order keeps the English, and the link goes by
    /// id.</summary>
    public string TypeName     => SdeNames.Type(r.TypeId, r.TypeName);

    /// <summary>The station as the screen names it, likewise; a structure as its owner named it.
    /// The order keeps the English, and the link goes by id.</summary>
    public string LocationName { get; } = SdeNames.Location(r.LocationId, r.LocationName);
    public string Owner        { get; } = r.OwnerDisplay;

    // ── Links ─────────────────────────────────────────────────────────────────
    public bool HasItemLink     => r.TypeId     > 0 && r.TypeName.Length     > 0;
    public bool HasLocationLink => r.LocationId > 0 && r.LocationName.Length > 0;
    /// <summary>Only where one owner holds the order — see StandingBuyOrderRow.OwnerId.</summary>
    public bool HasOwnerLink    => r.OwnerId    > 0 && r.OwnerDisplay.Length > 0;

    public void OpenItem() => EntityNavigator.Instance.Item(r.TypeId);

    /// <summary>⚠️ Station versus structure by int range: SdeStations keys on an int, so an id
    /// above that range cannot be a station.</summary>
    public void OpenLocation()
    {
        if (r.LocationId <= 0) return;
        if (r.LocationId <= int.MaxValue)
            EntityNavigator.Instance.Entity(EntityKind.Station, r.LocationId);
        else
            EntityNavigator.Instance.Structure(r.LocationId);
    }

    public void OpenOwner() => EntityNavigator.Instance.Entity(
        r.OwnerType == "corporation" ? EntityKind.PlayerCorp : EntityKind.Pilot, r.OwnerId);

    /// <summary>Per-order breakdown for aggregated rows; null so Avalonia shows no
    /// tooltip at all rather than an empty box on single-order rows.</summary>
    public string? OwnerTooltip { get; } =
        string.IsNullOrWhiteSpace(r.OwnerTooltip) ? null : r.OwnerTooltip;
    public string Price        { get; } = r.PriceText;
    public string Remaining    { get; } = r.RemainingText;
    public string RemainingPct { get; } = r.RemainingPercentText;
    public string Expiry       { get; } = r.ExpiryText;

    // What the texts above are sorted by.
    public decimal PriceSort        { get; } = r.OurBestPrice ?? -1;
    public decimal StationBidSort   { get; } = r.CompetingBestBid ?? -1;
    public long    RemainingSort    { get; } = r.MatchStatus == "matched" ? r.VolumeRemain : -1;
    public double  RemainingPctSort { get; } = r.RemainingPercentValue;
    public DateTimeOffset ExpiresAt { get; } = r.ExpiresAt ?? DateTimeOffset.MaxValue;

    /// <summary>How much of its time an order has left, 0 to 100; null for one that isn't there.</summary>
    public double? TimeLeft { get; } = r.TimeRemainingPercentValue >= 0 ? r.TimeRemainingPercentValue : null;
    public long    LocationId { get; } = r.LocationId;
    public decimal Escrow     { get; } = r.Escrow;

    /// <summary>Highest competing bid at the same station, or "—" when the station
    /// isn't a tracked market source.</summary>
    public string StationBid { get; } = r.CompetingBidText;

    public bool IsOutbid { get; } = r.IsOutbid;

    /// <summary>What to raise an outbid order to.</summary>
    public bool    HasPriceToSet  => r.BeatingPrice is not null;
    public decimal PriceToSet     { get; } = r.BeatingPrice ?? -1;
    public string  PriceToSetText { get; } = r.BeatingPrice is { } p ? $"{p:N2}" : "";
    /// <summary>As the game's own field takes it: no separators, and a point for the cents.</summary>
    public string  PriceToCopy    { get; } = r.BeatingPrice is { } p ? p.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>Our price goes amber when someone is paying more — until it is raised,
    /// sellers fill their order instead of ours. Amber rather than red: like low volume
    /// and near expiry, it is a standing order that needs adjusting, not one that is
    /// absent. Red stays reserved for an order that isn't there at all.</summary>
    public IBrush PriceColor { get; } = r.IsOutbid ? Palette.Warn : Palette.TextPrimary;

    public IBrush StationBidColor { get; } = r.IsOutbid ? Palette.Warn
                                           : r.IsLocationTracked ? Palette.TextPrimary : Palette.TextFaint;

    /// <summary>What a unit costs to build; "—" for an item that is not built or not yet costed.</summary>
    public string BuildCostText { get; } = r.BuildCost is { } b ? $"{b:N2}" : "—";
    public double BuildCost     { get; } = r.BuildCost ?? -1;

    /// <summary>What a unit is worth, as the asset valuation prices it; "—" with no price.</summary>
    public string MarketValueText { get; } = r.MarketValue is { } v ? $"{v:N2}" : "—";
    public double MarketValue     { get; } = r.MarketValue ?? -1;

    /// <summary>
    /// The best bid at the station — ours or anyone's, whichever is higher — as a share of the
    /// market value: how close the buying price sits to what the item is worth. Empty without a
    /// value or a bid.
    /// </summary>
    public double BidVsValue { get; } = BestBid(r) is { } bid && r.MarketValue is { } mv and > 0 ? (double)bid / mv : -1;
    public string BidVsValueText => BidVsValue >= 0 ? $"{BidVsValue:P1}" : "";

    /// <summary>Over 100%: the station is paying more than the item is worth.</summary>
    public IBrush BidVsValueColor => BidVsValue > 1 ? Palette.Warn : Palette.TextPrimary;

    private static decimal? BestBid(StandingBuyOrderRow r) =>
        (r.OurBestPrice, r.CompetingBestBid) switch
        {
            ({ } ours, { } theirs) => Math.Max(ours, theirs),
            ({ } ours, null)       => ours,
            (null, { } theirs)     => theirs,
            _                      => null,
        };

    public string? PriceTooltip { get; } = !r.IsLocationTracked
        ? MarketText.TipStationNotTracked
        : r.IsOutbid
            ? string.Format(MarketText.TipOutbidBy, r.OutbidBy, r.CompetingBestBid)
            : r.CompetingBestBid is null
                ? MarketText.TipNoOtherBids
                : null;

    /// <summary>"Outbid" beats "Active" because it is the more actionable truth: the
    /// order is live, but nothing will fill it until the price moves. It also carries
    /// that state onto the Overview panel, which has no price column of its own.
    /// Volume and expiry stay out of here — those are already shown as their own
    /// columns, whereas the competing bid is not.</summary>
    public string Status { get; } = StandingOrderWords.Status(r);

    /// <summary>Colour cue: red when the order isn't there at all, amber when it is
    /// but is running out — either of volume or of time — green otherwise.</summary>
    /// <summary>Amber covers every "the order is there but wants adjusting" case —
    /// outbid, running low, nearing expiry. Red means the order does not exist.</summary>
    public IBrush StatusColor { get; } = r.MatchStatus switch
    {
        "matched" when r.IsOutbid || r.IsLow || r.IsExpiringSoon => Palette.Warn,
        "matched"                                               => Palette.Good,
        _                                                       => Palette.Bad,
    };

    /// <summary>Expiry gets its own colour so a healthy-volume order that is about to
    /// lapse is visible in the column that explains why. The Overview's panel shows it.</summary>
    public IBrush ExpiryColor { get; } = r.IsExpiringSoon ? Palette.Warn : Palette.TextMuted;

    /// <summary>Sort key tracking the status colour — red, then orange, then healthy.
    /// Derived here rather than in the caller so it cannot drift from StatusColor.</summary>
    public int SeverityRank { get; } = StandingOrderWords.Severity(r);

    public bool IsLow          { get; } = r.IsLow;
    public bool IsExpiringSoon { get; } = r.IsExpiringSoon;
    public bool IsMissing      { get; } = r.MatchStatus != "matched";

    /// <summary>Written out so the reason for a highlight never depends on reading
    /// colour. Both conditions can apply at once, so they are combined rather than
    /// one shadowing the other.</summary>
    public string Note { get; } = StandingOrderWords.Note(r);
}

/// <summary>
/// Standing Buy Orders: define the buy orders you want kept up at a station or
/// structure, and see whether they are actually there.
///
/// The counterpart to the Standing Projects sub-tab in Corp Activity — same idea of
/// declaring intent and matching it against live data.
/// </summary>
public class StandingBuyOrdersViewModel : ReactiveObject
{
    private readonly StandingBuyOrderService _service;

    /// <summary>Exposed for the dialog, which reuses this service's item and station
    /// search helpers — same arrangement as CorpActivityViewModel.Service.</summary>
    public CorpActivityService SearchService { get; }

    /// <summary>Set by the view; shows the add/edit dialog and returns the result.</summary>
    public Func<StandingBuyOrder?, Task<StandingBuyOrder?>>? ShowDialog { get; set; }

    /// <summary>Set by the view; confirms a delete before it happens.</summary>
    public Func<Task<bool>>? ConfirmDelete { get; set; }

    public ObservableCollection<StandingBuyOrderRowVm> Rows { get; } = [];

    public StandingBuyOrdersViewModel(StandingBuyOrderService service, CorpActivityService searchService, MarketDetailsService market, AppErrorLogger errors)
    {
        _market       = market;
        _errors       = errors;
        _service      = service;
        SearchService = searchService;
        AlertFilter   = new AlertFilterVm(Show);

        AddCommand     = ReactiveCommand.CreateFromTask(AddAsync);
        EditCommand    = ReactiveCommand.CreateFromTask(EditAsync);
        DeleteCommand  = ReactiveCommand.CreateFromTask(DeleteAsync);
        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);

        foreach (var c in new IReactiveCommand[] { AddCommand, EditCommand, DeleteCommand, RefreshCommand })
            c.ThrownExceptions.Subscribe(ex => StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message));

        _ = LoadAsync();
    }

    public ReactiveCommand<Unit, Unit> AddCommand     { get; }
    public ReactiveCommand<Unit, Unit> EditCommand    { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand  { get; }
    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    private StandingBuyOrderRowVm? _selected;
    public StandingBuyOrderRowVm? Selected
    {
        get => _selected;
        set
        {
            if (_filling || value == _selected) return;   // emptied to be filled again, the list lets go of its row
            this.RaiseAndSetIfChanged(ref _selected, value);
            ShowPicked();
        }
    }
    private bool _filling;

    // ── The order picked, beside the table ────────────────────────────────────

    private readonly MarketDetailsService _market;
    private readonly AppErrorLogger       _errors;

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the order picked, beside the table; null for none.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }
    private RowDetailGroup? _bids;

    /// <summary>How many of the bids at a station the panel lists.</summary>
    private const int BidsShown = 6;

    /// <summary>Called again when the list has been read again, and keeps the panel then.</summary>
    private void ShowPicked()
    {
        if (_selected is not { } r) { _bids = null; Details = null; return; }
        if (Details is { } shown && _detailsOf == r.DbId && shown.TypeId == r.TypeId && shown.Notes == r.Note) shown.Groups = GroupsOf(r);
        else
        {
            _bids   = null;
            Details = new(r.TypeId, r.TypeName, () => Selected = null) { Under = r.LocationName, Notes = r.Note, Groups = GroupsOf(r) };
        }
        _detailsOf = r.DbId;
        _ = ReadMarketAsync(Details, r);
    }
    private long _detailsOf;

    private List<RowDetailGroup> GroupsOf(StandingBuyOrderRowVm r)
    {
        List<RowDetailLine> order =
        [
            new(MarketText.ColStatus, r.Status, r.SeverityRank switch { 0 => FigureTone.Bad, 1 => FigureTone.Warn, _ => FigureTone.Good }),
        ];
        void Line(string label, string value, FigureTone tone = FigureTone.Plain) { if (value.Length > 0) order.Add(new(label, value, tone)); }
        Line(MarketText.ColOurBid,         r.Price,      r.IsOutbid ? FigureTone.Warn : FigureTone.Plain);
        Line(MarketText.ColStationBestBid, r.StationBid);
        Line(MarketText.ColPriceToSet,     r.PriceToSetText);
        Line(MarketText.ColRemaining,      r.RemainingPct.Length > 0 ? $"{r.Remaining} ({r.RemainingPct})" : r.Remaining, r.IsLow ? FigureTone.Warn : FigureTone.Plain);
        if (r.Escrow > 0) Line(MarketText.OrdersIskEscrow, IskText.Short(r.Escrow));
        Line(MarketText.ColExpires,        r.Expiry,     r.IsExpiringSoon ? FigureTone.Warn : FigureTone.Plain);
        if (r.Owner.Length > 0) order.Add(new(MarketText.ColHeldBy, r.Owner) { Open = r.HasOwnerLink ? r.OpenOwner : null });
        if (r.HasLocationLink)  order.Add(new(MarketText.ColLocation, r.LocationName) { Open = r.OpenLocation });

        List<RowDetailGroup> groups =
        [
            new(MarketText.DetailThisOrder, order),
            new(MarketText.StandDetailWorth,
            [
                new(MarketText.ColMarketValue,   r.MarketValueText),
                new(IndustryText.ColBuildCost,   r.BuildCostText),
                new(MarketText.ColBidVsValue,    r.BidVsValueText.Length > 0 ? r.BidVsValueText : "—", r.BidVsValue > 1 ? FigureTone.Warn : FigureTone.Plain),
            ]),
        ];
        if (_bids is not null) groups.Add(_bids);
        return groups;
    }

    private async Task ReadMarketAsync(RowDetailsViewModel details, StandingBuyOrderRowVm r)
    {
        try
        {
            var (best, prices) = await Task.Run(async () =>
                (await _market.BestAtAsync(r.LocationId, r.TypeId, buying: true, BidsShown), await _market.PricesAtAsync(r.LocationId, r.TypeId, RowDetailsViewModel.ChartDays)));
            if (!ReferenceEquals(Details, details) || _selected is not { } now) return;
            _bids = best.Count == 0 ? null : new(MarketText.DetailBestBuys,
                [.. best.Select(o => o.IsOurs ? new RowDetailLine(string.Format(MarketText.DetailYours, $"{o.Price:N2}"), $"{o.Units:N0}", FigureTone.Good) : new RowDetailLine($"{o.Price:N2}", $"{o.Units:N0}"))]);
            details.Groups = GroupsOf(now);
            if (prices is not null) details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errors.Log(nameof(StandingBuyOrdersViewModel), nameof(ReadMarketAsync), ex); }
    }

    // ── What the list comes to ────────────────────────────────────────────────

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>Of every order defined, whatever the list is narrowed to.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(List<StandingBuyOrderRow> rows)
    {
        if (rows.Count == 0) return [];
        var missing = rows.Count(r => r.MatchStatus != "matched");
        var outbid  = rows.Count(r => r.IsOutbid);
        var ending  = rows.Count(r => r.IsLow || r.IsExpiringSoon);
        return
        [
            new(MarketText.OrderStateMissing, $"{missing:N0}", missing > 0 ? FigureTone.Bad : FigureTone.Good) { Detail = string.Format(MarketText.HeadOfLimit, $"{rows.Count:N0}") },
            new(MarketText.OrderStateOutbid,  $"{outbid:N0}",  outbid  > 0 ? FigureTone.Warn : FigureTone.Good),
            new(MarketText.StandHeadEnding,   $"{ending:N0}",  ending  > 0 ? FigureTone.Warn : FigureTone.Good) { Tip = MarketText.TipStandHeadEnding },
            new(MarketText.OrdersIskEscrow,   IskText.Short(rows.Sum(r => r.Escrow))),
        ];
    }

    private string _statusText = "";
    public string StatusText
    {
        get => _statusText;
        private set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    /// <summary>On while the list is only what an Overview alert is about.</summary>
    public AlertFilterVm AlertFilter { get; }

    /// <summary>Lists the orders the alert counts, and nothing else, until its filter is taken off.</summary>
    public Task ShowAlertAsync()
    {
        AlertFilter.Begin(AlertSubject.StandingBuyOrders);
        return LoadAsync();
    }

    private List<StandingBuyOrderRow> _read = [];

    private void Show()
    {
        // The rule itself, on the orders just read: the same one the Overview counts by.
        if (AlertFilter.IsOn) AlertFilter.Found(AlertRows.StandingBuyOrders(_read));
        var keep = Selected?.DbId;
        _filling = true;
        Rows.Clear();
        foreach (var r in _read)
            if (AlertFilter.Ids?.Contains(r.DbId) ?? true) Rows.Add(new StandingBuyOrderRowVm(r));

        _filling = false;
        // Keep the selection across a refresh so editing then refreshing doesn't
        // dump the user back at the top of the grid.
        if (keep is { } id) Selected = Rows.FirstOrDefault(r => r.DbId == id);
        Headline = HeadlineOf(_read);
    }

    private async Task LoadAsync()
    {
        StatusText = CommonText.Loading;

        var rows = await _service.BuildGridRowsAsync();

        // The rows name their items in the interface language, and this first runs at start.
        await SdeNames.EnsureLoadedAsync();

        _read = rows;
        Show();

        if (rows.Count == 0)
        {
            StatusText = MarketText.StatusNoStandingOrders;
            return;
        }

        // Counted per condition, not partitioned: one order can be both outbid and
        // running low, and each is a separate thing to go and fix. So these can sum
        // to more than the number of rows, unlike the Overview alert, which reports
        // each order once under its most urgent reason.
        var missing  = rows.Count(r => r.MatchStatus != "matched");
        var outbid   = rows.Count(r => r.IsOutbid);
        var low      = rows.Count(r => r.IsLow);
        var expiring = rows.Count(r => r.IsExpiringSoon);

        var parts = new List<string> { string.Format(MarketText.StatusCountDefined, rows.Count) };
        if (missing > 0)  parts.Add(string.Format(MarketText.StatusCountMissing, missing));
        if (outbid > 0)   parts.Add(string.Format(MarketText.StatusCountOutbid, outbid));
        if (low > 0)      parts.Add(string.Format(MarketText.StatusCountRunningLow, low));
        if (expiring > 0) parts.Add(string.Format(MarketText.StatusCountExpiringSoon, expiring));
        if (missing == 0 && outbid == 0 && low == 0 && expiring == 0) parts.Add(MarketText.StatusAllHealthy);

        StatusText = string.Join("  ·  ", parts);
    }

    private Task AddAsync() => AddWithAsync(null);
    /// <summary>What adding from another tool did: how many were added, how many were already
    /// standing orders at that station, and where; null when the station was asked for and not given.</summary>
    public sealed record AddedFromElsewhere(int Added, int AlreadyThere, long LocationId, string LocationName);

    /// <summary>
    /// "Add to Standing Buy Orders" from another tool: every item, at the station of the standing
    /// buy order added last — no dialog, and the user stays where they are. With no order yet,
    /// <paramref name="askStation"/> is shown for the first item (filled in) and its station is
    /// used for the rest. Each can be moved here afterwards.
    /// </summary>
    public async Task<AddedFromElsewhere?> AddItemsAsync(IReadOnlyList<int> typeIds,
        Func<StandingBuyOrder, Task<StandingBuyOrder?>> askStation)
    {
        if (typeIds.Count == 0) return null;
        var added = 0;
        var already = 0;
        var queue = typeIds.Distinct().ToList();

        (long Id, string Name)? station = await _service.LastLocationAsync();
        if (station is null)
        {
            // ⚠️ The English name, as an order keeps it: the tool asking may show it translated.
            var first  = queue[0];
            var picked = await askStation(new StandingBuyOrder { TypeId = first, TypeName = await _service.TypeNameAsync(first) ?? "" });
            if (picked is null) return null;
            if (await _service.AddAsync(picked)) added++; else already++;
            station = (picked.LocationId, picked.LocationName);
            queue.RemoveAt(0);
        }

        foreach (var typeId in queue)
        {
            var order = new StandingBuyOrder
            {
                TypeId       = typeId,
                TypeName     = await _service.TypeNameAsync(typeId) ?? "",
                LocationId   = station.Value.Id,
                LocationName = station.Value.Name,
            };
            if (await _service.AddAsync(order)) added++; else already++;
        }

        await LoadAsync();
        return new AddedFromElsewhere(added, already, station.Value.Id, station.Value.Name);
    }

    private async Task AddWithAsync(StandingBuyOrder? start)
    {
        if (ShowDialog is null) return;
        var result = await ShowDialog(start);
        if (result is null) return;

        if (!await _service.AddAsync(result))
        {
            StatusText = string.Format(MarketText.StatusStandingOrderExists,
                                       SdeNames.Type(result.TypeId, result.TypeName),
                                       SdeNames.Location(result.LocationId, result.LocationName));
            return;
        }
        await LoadAsync();
    }

    private async Task EditAsync()
    {
        if (ShowDialog is null || Selected is null) return;

        var existing = (await _service.GetAllAsync()).FirstOrDefault(o => o.Id == Selected.DbId);
        if (existing is null) return;

        var result = await ShowDialog(existing);
        if (result is null) return;

        await _service.UpdateAsync(result);
        await LoadAsync();
    }

    private async Task DeleteAsync()
    {
        if (Selected is null) return;
        if (ConfirmDelete is not null && !await ConfirmDelete()) return;

        await _service.DeleteAsync(Selected.DbId);
        Selected = null;
        await LoadAsync();
    }
}
