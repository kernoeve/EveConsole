using System.Collections.ObjectModel;
using System.Reactive;
using Avalonia.Collections;
using EveConsole.Services;
using ReactiveUI;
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
    public double BestSell      { get; init; }
    public double DestPrice     { get; init; }   // buy order price OR cheapest dest sell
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

    /// <summary>Single-click opens the Item Browser. Double-clicking the row still routes
    /// through the tool's own RequestItemNavigation, which keeps the trade context.</summary>
    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EntityNavigator.Instance.Item(TypeId);
}

public class TradeOpportunitiesViewModel : ReactiveObject
{
    private readonly TradeOpportunitiesService _trades;
    private readonly MarketGroupLists     _groupLists;
    private readonly MarketHistoryService _historyService;
    private readonly BatchAddService      _batchSvc;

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
        set => this.RaiseAndSetIfChanged(ref _minIskVolume, value);
    }

    private string _minUnitVolume = "";
    public string MinUnitVolume
    {
        get => _minUnitVolume;
        set => this.RaiseAndSetIfChanged(ref _minUnitVolume, value);
    }

    // Each buy is capped at what the destination's region sold in this many days; empty for no
    // cap. Thirty to start: a month's sales is about what a sell order there can expect to move.
    private string _capDays = "30";
    public string CapDays
    {
        get => _capDays;
        set => this.RaiseAndSetIfChanged(ref _capDays, value);
    }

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
    /// summary below stays the whole list's — the filter only narrows what is looked at.</summary>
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

    private string _summaryVolume  = "";
    private string _summaryCost    = "";
    private string _summaryProfit  = "";

    public string SummaryVolume { get => _summaryVolume;  private set => this.RaiseAndSetIfChanged(ref _summaryVolume, value); }
    public string SummaryCost   { get => _summaryCost;    private set => this.RaiseAndSetIfChanged(ref _summaryCost,   value); }
    public string SummaryProfit { get => _summaryProfit;  private set => this.RaiseAndSetIfChanged(ref _summaryProfit, value); }

    private bool _hasSummary;
    public bool HasSummary { get => _hasSummary; private set => this.RaiseAndSetIfChanged(ref _hasSummary, value); }

    private bool _isCalculating;
    public bool IsCalculating { get => _isCalculating; private set => this.RaiseAndSetIfChanged(ref _isCalculating, value); }

    // ── Command ───────────────────────────────────────────────────────────────

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CalculateCommand { get; }

    // ── Construction ──────────────────────────────────────────────────────────

    public TradeOpportunitiesViewModel(TradeOpportunitiesService trades, MarketGroupLists groupLists, MarketHistoryService historyService, BatchAddService batchSvc)
    {
        _trades         = trades;
        _groupLists     = groupLists;
        _historyService = historyService;
        _batchSvc       = batchSvc;
        _selectedMode   = ModeOptions[0];
        ResultsView     = new DataGridCollectionView(Results);
        NameFilter      = new ItemNameFilter<TradeRow>(ResultsView, Results, r => r.TypeName);
        Results.CollectionChanged += (_, _) => NameFilter.Update();
        CalculateCommand           = ReactiveCommand.CreateFromTask(CalculateAsync);
        AddExcludedGroupCommand    = ReactiveCommand.CreateFromTask(AddExcludedGroupAsync);
        RemoveExcludedGroupCommand = ReactiveCommand.CreateFromTask<ExcludedMarketGroupVm>(RemoveExcludedGroupAsync);
    }

    public async Task InitializeAsync()
    {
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

        Results.Clear();
        HasSummary = false;
        SummaryVolume = SummaryCost = SummaryProfit = "";
        StatusText = MarketText.StatusCalculating;
        IsCalculating = true;

        try
        {
            var candidates = await _trades.CandidatesAsync(
                SourceStation.LocationId, DestinationStation.LocationId, SelectedMode.Kind == TradeMode.UndercutSellOrder,
                await GetExcludedGroupIdsRecursiveAsync());

            bool needsVolume  = minIskVol.HasValue || minUnitVol.HasValue;
            // Always looked up: the 30-day destination columns show it whether or not a volume
            // filter is set. Without it the columns read 0, and only a filter makes that an error.
            int? destRegionId = await _trades.RegionOfAsync(DestinationStation.LocationId);

            if (needsVolume && !destRegionId.HasValue)
            {
                StatusText = MarketText.ErrNoDestinationRegion;
                return;
            }

            await SdeNames.EnsureLoadedAsync();   // the rows carry the names shown
            var list = await BuildShoppingListAsync(candidates, cargoM3, iskCap, destRegionId, minIskVol, minUnitVol, capDays);
            // Default display order — highest total profit first. Column headers allow re-sorting.
            foreach (var r in list.OrderByDescending(r => r.TotalProfit)) Results.Add(r);

            var totalVol    = list.Sum(r => r.TotalVolume);
            var totalCost   = list.Sum(r => r.TotalCost);
            var totalProfit = list.Sum(r => r.TotalProfit);

            if (list.Count > 0)
            {
                SummaryVolume  = cargoM3 is { } hold ? $"{totalVol:N1} / {hold:N0} m³" : $"{totalVol:N1} m³";
                SummaryCost    = IskText.Exact(totalCost);
                SummaryProfit  = IskText.Exact(totalProfit);
                HasSummary     = true;
                StatusText     = Plurals.Format(MarketText.ResourceManager,
                                     nameof(MarketText.StatusItemTypesLoadedOther), list.Count, totalVol);
            }
            else
            {
                StatusText = MarketText.StatusNoOpportunities;
            }
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
        finally
        {
            IsCalculating = false;
        }
    }

    // ── Core algorithm ────────────────────────────────────────────────────────

    private async Task<List<TradeRow>> BuildShoppingListAsync(
        List<TradeCandidate> candidates, double? cargoM3, double? iskCap,
        int? destRegionId, double? minIskVol30d, double? minUnitVol30d, int? capDays = 30)
    {
        var result    = new List<TradeRow>();
        var remainM3  = cargoM3 ?? double.MaxValue;
        var remainIsk = iskCap ?? double.MaxValue;

        // Units that fit in what is left; no limit at all when there is none. ⚠️ Not a bare cast:
        // double.MaxValue over a price is far past long's range.
        static long Fits(double? limit, double left, double each) =>
            limit is null || each <= 0 ? long.MaxValue : (long)Math.Floor(left / each);

        foreach (var c in candidates)
        {
            if (remainM3 < c.M3PerUnit) continue;
            if (remainIsk < c.BestSell) break; // can't afford even 1 unit — done

            // The destination's 30-day volumes, for the columns and the filters alike — read from
            // history cached by the background sweep (MarketHistoryService), no ESI calls here.
            double iskVol = 0, unitVol = 0, capUnits = 0;
            var known = false;
            if (destRegionId.HasValue)
            {
                (unitVol, iskVol, known, capUnits) = await _historyService.Get30DayVolumesAsync(destRegionId.Value, c.TypeId, capDays ?? 30);
                if (minIskVol30d.HasValue  && iskVol  < minIskVol30d.Value)  continue;
                if (minUnitVol30d.HasValue && unitVol < minUnitVol30d.Value) continue;
            }

            var maxByM3  = Fits(cargoM3, remainM3,  c.M3PerUnit);
            var maxByIsk = Fits(iskCap,  remainIsk, c.BestSell);
            var qty      = Math.Min(c.MaxQty, Math.Min(maxByM3, maxByIsk));
            // No more than the destination's region took in the days set (30 to start): buying
            // 1,000 of something that moved 3 a month is stock for years. Only where the history
            // has been read — an item it has not reached yet is not capped to nothing; one read
            // with no trades in the window is, and drops out. No days set: no cap.
            if (known && capDays is not null) qty = Math.Min(qty, (long)capUnits);
            if (qty <= 0) continue;

            var vol    = qty * c.M3PerUnit;
            var cost   = qty * c.BestSell;
            var profit = qty * c.ProfitPerUnit;

            result.Add(new TradeRow
            {
                TypeId        = c.TypeId,
                TypeName      = SdeNames.Type(c.TypeId, c.TypeName),   // shown only; the row goes by TypeId
                BestSell      = c.BestSell,
                DestPrice     = c.DestPrice,
                ProfitPerUnit = c.ProfitPerUnit,
                M3PerUnit     = c.M3PerUnit,
                ProfitPerM3   = c.ProfitPerM3,
                Quantity      = qty,
                TotalVolume   = vol,
                TotalCost     = cost,
                TotalProfit   = profit,
                DestUnitVol30d = unitVol,
                DestIskVol30d  = iskVol,
            });

            remainM3  -= vol;
            remainIsk -= cost;

            if (cargoM3 is not null && remainM3 < 1) break; // cargo full
        }

        return result;
    }
}
