using System.Collections.ObjectModel;
using System.Reactive;
using Avalonia.Collections;
using EveConsole.Services;
using ReactiveUI.Reactive;
using EveConsole.Localization;
using EveConsole.Models;

namespace EveConsole.ViewModels;

public enum TradeMode { SellToBuyOrder, UndercutSellOrder }
public record TradeModeOption(string Label, TradeMode Kind);

/// <summary>A market group left out of the search. <paramref name="Name"/> is the name shown, in the
/// interface language; the list is saved and matched by id.</summary>
public record ExcludedMarketGroupVm(int MarketGroupId, string Name);

public class TradeRow
{
    public int    TypeId        { get; init; }
    public string TypeName      { get; init; } = "";
    // Both averages over the units listed, worked out from the orders themselves, so units times price is the cost.
    public double BestSell      { get; init; }
    public double DestPrice     { get; init; }   // buy orders' price OR cheapest dest sell
    public double ProfitPerUnit { get; init; }
    public double M3PerUnit     { get; init; }
    public double ProfitPerM3   { get; init; }
    public long   Quantity      { get; init; }
    public double TotalVolume   { get; init; }
    public double TotalCost     { get; init; }
    public double TotalProfit   { get; init; }
    // Units and ISK traded in the destination's region over the last 30 days — how much the
    // market there takes, for judging how far a sell order will have to undercut. From the
    // cached history (MarketHistoryService); 0 where none has been read for the type.
    public double DestUnitVol30d { get; init; }
    public double DestIskVol30d  { get; init; }

    /// <summary>Profit on what a unit costs to buy here, as Industry Opportunities gives profit on
    /// what it costs to build: 0.25 is 25 %.</summary>
    public double Margin => BestSell > 0 ? ProfitPerUnit / BestSell : 0;

    public string BestSellDisplay    => IskText.Exact(BestSell);
    public string MarginDisplay      => $"{Margin * 100:N1}%";
    public string DestPriceDisplay   => IskText.Exact(DestPrice);
    public string ProfitUnitDisplay  => IskText.Exact(ProfitPerUnit);
    public string ProfitM3Display    => IskText.Exact(ProfitPerM3);
    public string QuantityDisplay    => $"{Quantity:N0}";
    public string TotalVolumeDisplay => $"{TotalVolume:N1}";
    public string TotalCostDisplay   => IskText.Exact(TotalCost);
    public string TotalProfitDisplay => IskText.Exact(TotalProfit);
    public string DestUnitVol30dDisplay => $"{DestUnitVol30d:N0}";
    public string DestIskVol30dDisplay  => IskText.Exact(DestIskVol30d);

    /// <summary>What the first and the last unit cost.</summary>
    public double FirstBuy { get; init; }
    public double LastBuy  { get; init; }

    /// <summary>Where the units come from more than one price.</summary>
    public string? AverageTip { get; init; }

    /// <summary>Why its figures should be looked at before they are relied on; none when nothing says so.</summary>
    public IReadOnlyList<Doubt> Doubts { get; init; } = [];
    public bool   HasDoubts   => Doubts.Count > 0;
    public int    DoubtCount  => Doubts.Count;
    public string DoubtTip    => MarketDoubts.Text(Doubts);
    public string DoubtInLine => MarketDoubts.Text(Doubts, "; ");

    public static TradeRow Of(TradeLine line) => new()
    {
        TypeId         = line.Item.TypeId,
        TypeName       = SdeNames.Type(line.Item.TypeId, line.Item.TypeName),   // shown only; the row goes by TypeId
        BestSell       = line.Cost / line.Units,
        DestPrice      = line.Sales / line.Units,
        ProfitPerUnit  = line.Profit / line.Units,
        M3PerUnit      = line.Item.M3PerUnit,
        ProfitPerM3    = line.Profit / line.Units / line.Item.M3PerUnit,
        Quantity       = line.Units,
        TotalVolume    = line.Units * line.Item.M3PerUnit,
        TotalCost      = line.Cost,
        TotalProfit    = line.Profit,
        DestUnitVol30d = line.DestSales.Units,
        DestIskVol30d  = line.DestSales.Isk,
        FirstBuy       = line.FirstBuy,
        LastBuy        = line.LastBuy,
        AverageTip     = line.LastBuy > line.FirstBuy
            ? string.Format(MarketText.TipAverageOfOrders, IskText.Exact(line.FirstBuy), IskText.Exact(line.LastBuy)) : null,
        Doubts         = line.Doubts,
    };

    /// <summary>Single-click opens the Item Browser. Double-clicking the row still routes
    /// through the tool's own RequestItemNavigation, which keeps the trade context.</summary>
    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EntityNavigator.Instance.Item(TypeId);
}

public class TradeOpportunitiesViewModel : ReactiveObject
{
    private readonly TradeOpportunitiesService _trades;
    private readonly MarketGroupLists     _groupLists;
    private readonly BatchAddService      _batchSvc;
    private readonly MarketDetailsService _market;
    private readonly AppErrorLogger       _errors;

    // ── Mode ──────────────────────────────────────────────────────────────────

    public List<TradeModeOption> ModeOptions { get; } = [
        new(MarketText.ModeSellToBuyOrder,    TradeMode.SellToBuyOrder),
        new(MarketText.ModeUndercutSellOrder, TradeMode.UndercutSellOrder),
    ];

    private TradeModeOption _selectedMode;
    public TradeModeOption SelectedMode
    {
        get => _selectedMode;
        set => this.RaiseAndSetIfChanged(ref _selectedMode, value);
    }

    // ── Station dropdowns ─────────────────────────────────────────────────────

    public ObservableCollection<StationOption> Stations { get; } = [];

    /// <summary>What the two station boxes find as they are typed in: a station by the name they
    /// show, or by its English — which is what gets pasted from other sites.</summary>
    public Avalonia.Controls.AutoCompleteFilterPredicate<object?> StationFilter { get; } = (text, item) =>
        item is StationOption s && SdeNames.Matches(SdeNameKind.Station, s.LocationId, s.Name, text ?? "");

    private StationOption? _sourceStation;
    public StationOption? SourceStation
    {
        get => _sourceStation;
        set => this.RaiseAndSetIfChanged(ref _sourceStation, value);
    }

    private StationOption? _destinationStation;
    public StationOption? DestinationStation
    {
        get => _destinationStation;
        set => this.RaiseAndSetIfChanged(ref _destinationStation, value);
    }

    // ── Parameters ────────────────────────────────────────────────────────────

    private string _cargoM3 = "60000";
    public string CargoM3
    {
        get => _cargoM3;
        set => this.RaiseAndSetIfChanged(ref _cargoM3, value);
    }

    private string _iskCap = "";
    public string IskCap
    {
        get => _iskCap;
        set => this.RaiseAndSetIfChanged(ref _iskCap, value);
    }

    private string _minIskVolume = "";
    public string MinIskVolume
    {
        get => _minIskVolume;
        set { this.RaiseAndSetIfChanged(ref _minIskVolume, value); this.RaisePropertyChanged(nameof(MoreInUse)); }
    }

    private string _minUnitVolume = "";
    public string MinUnitVolume
    {
        get => _minUnitVolume;
        set { this.RaiseAndSetIfChanged(ref _minUnitVolume, value); this.RaisePropertyChanged(nameof(MoreInUse)); }
    }

    // Each buy is capped at what the destination's region sold in this many days; empty for no
    // cap. Thirty to start: a month's sales is about what a sell order there can expect to move.
    private const string CapDaysAtFirst = "30";
    private string _capDays = CapDaysAtFirst;
    public string CapDays
    {
        get => _capDays;
        set { this.RaiseAndSetIfChanged(ref _capDays, value); this.RaisePropertyChanged(nameof(MoreInUse)); }
    }

    /// <summary>How many of the filters behind "More filters" change what is listed.</summary>
    public int MoreInUse => new[]
    {
        !string.IsNullOrWhiteSpace(MinIskVolume), !string.IsNullOrWhiteSpace(MinUnitVolume), (CapDays ?? "").Trim() != CapDaysAtFirst,
        HideDoubtful, ExcludedMarketGroups.Count > 0,
    }.Count(set => set);

    // ── Excluded market groups (and everything nested under them) ────────────

    public ObservableCollection<ExcludedMarketGroupVm> ExcludedMarketGroups { get; } = [];

    public Func<Task<MarketGroupPickerResult?>>? ShowMarketGroupPickerDialog { get; set; }

    public BatchAddService GetBatchAddService() => _batchSvc;

    public ReactiveCommand<Unit, Unit>                     AddExcludedGroupCommand    { get; }
    public ReactiveCommand<ExcludedMarketGroupVm, Unit>    RemoveExcludedGroupCommand { get; }

    private async Task AddExcludedGroupAsync()
    {
        if (ShowMarketGroupPickerDialog is null) return;
        var pick = await ShowMarketGroupPickerDialog();
        if (pick is null) return;
        if (ExcludedMarketGroups.Any(g => g.MarketGroupId == pick.MarketGroupId)) return;

        ExcludedMarketGroups.Add(new ExcludedMarketGroupVm(pick.MarketGroupId,
            SdeNames.MarketGroup(pick.MarketGroupId, pick.GroupName)));
        await SaveExcludedGroupsAsync();
    }

    private async Task RemoveExcludedGroupAsync(ExcludedMarketGroupVm group)
    {
        ExcludedMarketGroups.Remove(group);
        await SaveExcludedGroupsAsync();
    }

    private async Task LoadExcludedGroupsAsync()
    {
        // The names are shown once and kept, so they wait for the interface language's first.
        await SdeNames.EnsureLoadedAsync();

        var groups = await _groupLists.ReadAsync(MarketGroupList.TradeExcluded);
        if (groups.Count == 0) return;

        ExcludedMarketGroups.Clear();
        foreach (var (id, name) in groups) ExcludedMarketGroups.Add(new ExcludedMarketGroupVm(id, SdeNames.MarketGroup(id, name)));
    }

    private Task SaveExcludedGroupsAsync() =>
        _groupLists.SaveAsync(MarketGroupList.TradeExcluded, ExcludedMarketGroups.Select(g => g.MarketGroupId));

    private async Task<HashSet<int>> GetExcludedGroupIdsRecursiveAsync()
    {
        var result = new HashSet<int>();
        foreach (var g in ExcludedMarketGroups)
            result.UnionWith(await _batchSvc.GetDescendantGroupIdsAsync(g.MarketGroupId));
        return result;
    }

    // ── Item navigation callback (set by MainWindow) ──────────────────────────

    public Action<int, string>? ItemNavigationRequested { get; set; }

    public void RequestItemNavigation(int typeId, string typeName)
        => ItemNavigationRequested?.Invoke(typeId, typeName);

    // ── Results ───────────────────────────────────────────────────────────────

    public ObservableCollection<TradeRow> Results { get; } = [];

    /// <summary>The results as the grid shows them: filtered by name, sorted by its headers. The
    /// figures above stay the whole list's — the filter only narrows what is looked at.</summary>
    public DataGridCollectionView ResultsView { get; }

    /// <summary>Narrows the results to the items whose name contains what was typed, as it is
    /// typed. See <see cref="ItemNameFilter{T}"/>.</summary>
    public ItemNameFilter<TradeRow> NameFilter { get; }

    // The button is named through its own entry, so the hint cannot drift from its label.
    private string _statusText = string.Format(MarketText.StatusSelectStations, MarketText.Calculate);
    public string StatusText
    {
        get => _statusText;
        private set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What the list comes to, above it; empty until something is worked out.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(List<TradeRow> rows, double? hold, double? budget)
    {
        if (rows.Count == 0) return [];
        double volume = rows.Sum(r => r.TotalVolume), cost = rows.Sum(r => r.TotalCost), profit = rows.Sum(r => r.TotalProfit);
        var best   = rows.MaxBy(r => r.TotalProfit)!;
        var marked = rows.Count(r => r.HasDoubts);

        List<HeadlineFigure> figures =
        [
            new(Plurals.Format(MarketText.ResourceManager, nameof(MarketText.HeadProfitFromOther), rows.Count), IskText.Short(profit), FigureTone.Good),
            new(MarketText.HeadToSpend, IskText.Short(cost))
            {
                Detail = budget is { } most ? string.Format(MarketText.HeadOfLimit, IskText.Short(most)) : "",
                Filled = cost / budget,
            },
            new(MarketText.HeadReturn, $"{(cost > 0 ? profit / cost : 0):P1}"),
            hold is { } room
                ? new(MarketText.HeadCargo, string.Format(MarketText.HeadPctFull, volume / room))
                      { Detail = string.Format(MarketText.HeadVolumeOfHold, volume, room), Filled = volume / room }
                : new(MarketText.HeadCargo, $"{volume:N0} m³"),
            new(MarketText.HeadBestItem, best.TypeName) { TypeId = best.TypeId, Gain = IskText.Short(best.TotalProfit) },
        ];
        if (marked > 0)
            figures.Add(HeadlineFigure.Marked(marked));
        return figures;
    }

    // ── The row picked, beside the table ──────────────────────────────────────

    private int? _destRegion;   // where the list was worked out for, whatever the boxes say since

    private TradeRow? _selectedRow;
    public TradeRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (value == _selectedRow) return;
            this.RaiseAndSetIfChanged(ref _selectedRow, value);
            Details = value is null ? null : DetailsOf(value);
            if (Details is { } details) _ = ReadPricesAsync(details, value!);
        }
    }

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the row picked; null for none.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }

    private RowDetailsViewModel DetailsOf(TradeRow r) => new(r.TypeId, r.TypeName, () => SelectedRow = null)
    {
        Notes  = r.DoubtTip,
        Groups =
        [
            new(MarketText.DetailThisTrade,
            [
                new(MarketText.ColQty,         r.QuantityDisplay),
                new(MarketText.DetailBuyAt,    r.LastBuy > r.FirstBuy ? $"{IskText.Exact(r.FirstBuy)} – {IskText.Exact(r.LastBuy)}" : r.BestSellDisplay),
                new(MarketText.DetailSellAt,   r.DestPriceDisplay),
                new(MarketText.ColTotalCost,   r.TotalCostDisplay),
                new(MarketText.ColTotalProfit, r.TotalProfitDisplay, FigureTone.Good),
                new(IndustryText.ColMargin,    r.MarginDisplay),
                new(AssetsText.ColItemVolume,  $"{r.TotalVolumeDisplay} m³"),
                new(MarketText.ColProfitM,     r.ProfitM3Display),
            ]),
        ],
    };

    private async Task ReadPricesAsync(RowDetailsViewModel details, TradeRow r)
    {
        if (_destRegion is not { } region) return;
        try
        {
            var prices = await _market.PricesInAsync(region, r.TypeId, RowDetailsViewModel.ChartDays);
            List<RowDetailLine> lines = [new(MarketText.DetailUnitsSold, r.DestUnitVol30dDisplay), new("ISK", IskText.Short(r.DestIskVol30d))];
            if (r.DestUnitVol30d > 0)
            {
                double average = r.DestIskVol30d / r.DestUnitVol30d, days = r.Quantity / (r.DestUnitVol30d / 30);
                lines.Add(new(MarketText.DetailAveragePrice, IskText.Exact(average)));
                lines.Add(new(MarketText.DetailAgainstAverage, (r.DestPrice / average - 1).ToString("+0.0%;-0.0%;0.0%")));
                lines.Add(new(MarketText.DetailTimeToSell, days < 1 ? MarketText.DetailUnderADay
                    : Plurals.Format(MarketText.ResourceManager, nameof(MarketText.DetailAboutDaysOther), (int)Math.Ceiling(days))));
            }
            details.Groups = [.. details.Groups, new(string.Format(MarketText.DetailSoldIn, prices.RegionName), lines)];
            details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errors.Log(nameof(TradeOpportunitiesViewModel), nameof(ReadPricesAsync), ex); }
    }

    private bool _isCalculating;
    public bool IsCalculating { get => _isCalculating; private set => this.RaiseAndSetIfChanged(ref _isCalculating, value); }

    // ── Command ───────────────────────────────────────────────────────────────

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CalculateCommand { get; }

    // ── Construction ──────────────────────────────────────────────────────────

    public TradeOpportunitiesViewModel(TradeOpportunitiesService trades, MarketGroupLists groupLists, BatchAddService batchSvc, SellingCosts selling,
                                       MarketDetailsService market, AppErrorLogger errors)
    {
        _market         = market;
        _errors         = errors;
        Selling         = new SellingCostsViewModel(selling);
        _trades         = trades;
        _groupLists     = groupLists;
        _batchSvc       = batchSvc;
        _selectedMode   = ModeOptions[0];
        ResultsView     = new DataGridCollectionView(Results);
        NameFilter      = new ItemNameFilter<TradeRow>(ResultsView, Results, r => r.TypeName);
        Results.CollectionChanged += (_, _) => NameFilter.Update();
        ExcludedMarketGroups.CollectionChanged += (_, _) => this.RaisePropertyChanged(nameof(MoreInUse));
        CalculateCommand           = ReactiveCommand.CreateFromTask(CalculateAsync);
        AddExcludedGroupCommand    = ReactiveCommand.CreateFromTask(AddExcludedGroupAsync);
        RemoveExcludedGroupCommand = ReactiveCommand.CreateFromTask<ExcludedMarketGroupVm>(RemoveExcludedGroupAsync);
    }

    /// <summary>What selling takes off: the sales tax, and the broker fee where an order is placed.</summary>
    public SellingCostsViewModel Selling { get; }

    private int _hidden, _run;
    private bool _hideDoubtful = UiState.GetBool(UiState.TradeHideDoubts, false);
    /// <summary>Leaves out what is marked, and the hold and budget to the rest: so a list already shown is worked out again.</summary>
    public bool HideDoubtful
    {
        get => _hideDoubtful;
        set
        {
            if (value == _hideDoubtful) return;
            this.RaiseAndSetIfChanged(ref _hideDoubtful, value);
            UiState.SetBool(UiState.TradeHideDoubts, value);
            this.RaisePropertyChanged(nameof(MoreInUse));
            if (Results.Count > 0 || _hidden > 0) CalculateCommand.Execute().Subscribe();
        }
    }

    private string _pricesRead = "";
    /// <summary>How old the prices at each end are; empty until something is worked out.</summary>
    public string PricesRead { get => _pricesRead; private set => this.RaiseAndSetIfChanged(ref _pricesRead, value); }

    public async Task InitializeAsync()
    {
        await Selling.LoadAsync();
        await LoadStationsAsync();
        await LoadExcludedGroupsAsync();
    }

    // ── Station loading ───────────────────────────────────────────────────────

    private async Task LoadStationsAsync()
    {
        // Sorted by the names shown, so they are waited for first (at once in English).
        await SdeNames.EnsureLoadedAsync();

        // A location with no name is named here, not in the SQL, so the words can be translated;
        // and sorted here, so it sorts by the words shown.
        var found = (await _trades.StationsAsync())
            .Select(s => new StationOption(s.LocationId, s.Name ?? string.Format(MarketText.StationUnknown, s.LocationId))).ToList();
        var sorted = found.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (sorted.Select(s => (s.LocationId, s.DisplayName)).SequenceEqual(Stations.Select(s => (s.LocationId, s.DisplayName)))) return;

        // The list is emptied, and the boxes let go of what was chosen with it: both are chosen again.
        var (from, to) = (SourceStation?.LocationId, DestinationStation?.LocationId);
        Stations.Clear();
        foreach (var s in sorted) Stations.Add(s);
        SourceStation      = Stations.FirstOrDefault(s => s.LocationId == from);
        DestinationStation = Stations.FirstOrDefault(s => s.LocationId == to);
    }

    // ── Calculate ─────────────────────────────────────────────────────────────

    private async Task CalculateAsync()
    {
        if (SourceStation is null || DestinationStation is null)
        {
            StatusText = MarketText.ErrSelectBothStations;
            return;
        }
        if (SourceStation.LocationId == DestinationStation.LocationId)
        {
            StatusText = MarketText.ErrSameStation;
            return;
        }
        // Optional, like the ISK cap: left empty, every profitable item is listed at what is on
        // offer, as Industry Opportunities lists everything worth building.
        double? cargoM3 = null;
        if (!string.IsNullOrWhiteSpace(CargoM3))
        {
            if (!double.TryParse(CargoM3, out var cargo) || cargo <= 0)
            {
                StatusText = MarketText.ErrInvalidCargo;
                return;
            }
            cargoM3 = cargo;
        }

        double? iskCap = null;
        if (!string.IsNullOrWhiteSpace(IskCap))
        {
            if (!double.TryParse(IskCap, out var cap) || cap <= 0)
            {
                StatusText = MarketText.ErrInvalidIskCap;
                return;
            }
            iskCap = cap;
        }

        double? minIskVol = null;
        if (!string.IsNullOrWhiteSpace(MinIskVolume))
        {
            if (!double.TryParse(MinIskVolume, out var mv) || mv < 0)
            {
                StatusText = MarketText.ErrInvalidMinIskVolume;
                return;
            }
            minIskVol = mv;
        }

        double? minUnitVol = null;
        if (!string.IsNullOrWhiteSpace(MinUnitVolume))
        {
            if (!double.TryParse(MinUnitVolume, out var uv) || uv < 0)
            {
                StatusText = MarketText.ErrInvalidMinUnitVolume;
                return;
            }
            minUnitVol = uv;
        }

        int? capDays = null;
        if (!string.IsNullOrWhiteSpace(CapDays))
        {
            if (!int.TryParse(CapDays, out var days) || days <= 0)
            {
                StatusText = MarketText.ErrInvalidCapDays;
                return;
            }
            capDays = days;
        }

        if (await Selling.SaveAsync() is { } wrong)
        {
            StatusText = wrong;
            return;
        }

        SelectedRow = null;
        Results.Clear();
        Headline = [];
        PricesRead = "";
        _hidden = 0;
        StatusText = MarketText.StatusCalculating;
        IsCalculating = true;
        // Ticking a filter works it out again, perhaps before the last one is done: only the latest fills the list.
        var run = ++_run;

        try
        {
            await SdeNames.EnsureLoadedAsync();   // the rows carry the names shown
            var plan = await _trades.PlanAsync(new TradeQuery(
                SourceStation.LocationId, SourceStation.DisplayName, DestinationStation.LocationId, DestinationStation.DisplayName,
                SelectedMode.Kind == TradeMode.UndercutSellOrder, await GetExcludedGroupIdsRecursiveAsync(),
                cargoM3, iskCap, minIskVol, minUnitVol, capDays, HideDoubtful));
            if (run != _run) return;
            if (plan is null)
            {
                StatusText = MarketText.ErrNoDestinationRegion;
                return;
            }

            _hidden = plan.Hidden;
            _destRegion = plan.DestRegion;
            PricesRead = PriceAges.Of((SourceStation.DisplayName, plan.SourceReadAt), (DestinationStation.DisplayName, plan.DestReadAt));
            var list = plan.Lines.Select(TradeRow.Of).ToList();
            // Default display order — highest total profit first. Column headers allow re-sorting.
            foreach (var r in list.OrderByDescending(r => r.TotalProfit)) Results.Add(r);

            Headline   = HeadlineOf(list, cargoM3, iskCap);
            StatusText = list.Count == 0 ? MarketText.StatusNoOpportunities
                       : Plurals.Format(MarketText.ResourceManager, nameof(MarketText.StatusItemTypesLoadedOther), list.Count, list.Sum(r => r.TotalVolume));
            if (plan.Hidden > 0) StatusText += " · " + string.Format(MarketText.DoubtfulHidden, plan.Hidden);
        }
        catch (Exception ex)
        {
            if (run == _run) StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
        finally
        {
            if (run == _run) IsCalculating = false;
        }
    }
}
