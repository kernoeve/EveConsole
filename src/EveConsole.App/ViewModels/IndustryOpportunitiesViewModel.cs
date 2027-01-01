using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Collections;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

public record IndustryModeOption(string Label, IndustryMode Kind);

/// <summary>One of the Summary tab's lists: its title and its items, most 30-day profit first.</summary>
public sealed class OppsSummarySectionVm(string title, List<IndustryRow> rows)
{
    public string            Title   { get; } = title;
    public List<IndustryRow> Rows    { get; } = rows;
    public bool              IsEmpty => Rows.Count == 0;
}

public class IndustryOpportunitiesViewModel : ReactiveObject
{
    private readonly MarketGroupLists              _groupLists;
    private readonly BatchAddService               _batchSvc;
    private readonly IndustryOpportunitiesService  _service;

    // ── Mode ──────────────────────────────────────────────────────────────────

    public List<IndustryModeOption> ModeOptions { get; } =
    [
        new(IndustryText.ModeBuildSellOrder,      IndustryMode.BuildAndSellOrder),
        new(IndustryText.ModeBuildSellToBuyOrder, IndustryMode.BuildAndSellToBuyOrder),
    ];

    // ⚠️ Every choice on this screen is kept here and remembered in UiState, never left to its
    // control. The tab rebuilds its controls each time it is shown, so anything held only by a
    // control — the chosen market, the grid's sort — was lost on leaving the tab and coming back.

    private IndustryModeOption _selectedMode;
    public IndustryModeOption SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (value is null) return;
            this.RaiseAndSetIfChanged(ref _selectedMode, value);
            UiState.Set(UiState.IndustryOppsMode, value.Kind.ToString());
        }
    }

    // ── Market config (pricing source) ────────────────────────────────────────

    public ObservableCollection<IndustryMarketConfig> MarketConfigs { get; } = [];

    /// <summary>True while the market list is being rebuilt.</summary>
    private bool _reloadingConfigs;

    private IndustryMarketConfig? _selectedConfig;
    public IndustryMarketConfig? SelectedConfig
    {
        get => _selectedConfig;
        set
        {
            // ⚠️ A null while the list is rebuilt is the dropdown losing the item it showed, not
            // the user clearing the choice — it is what used to empty "Price At".
            if (value is null && _reloadingConfigs) return;
            this.RaiseAndSetIfChanged(ref _selectedConfig, value);
            if (value is not null) UiState.SetLong(UiState.IndustryOppsPriceAt, value.ConfigId);
        }
    }

    // ── Filters ────────────────────────────────────────────────────────────────

    // The two volume boxes are remembered when Calculate uses them rather than on every
    // keystroke; until then the view model, which outlives the tab, holds what was typed.
    /// <summary>Lowest margin kept, as a percentage of the build cost — the Margin column's
    /// figure. Remembered when Calculate uses it, as the volume boxes are.</summary>
    private string _minMargin = UiState.Get(UiState.IndustryOppsMinMargin) ?? "";
    public string MinMargin
    {
        get => _minMargin;
        set => this.RaiseAndSetIfChanged(ref _minMargin, value);
    }

    /// <summary>Lowest 30-day margin kept, in percent — the Margin 30d column's figure. An item
    /// that did not sell in the last 30 days has none, so it is left out while this is set.</summary>
    private string _minMargin30d = UiState.Get(UiState.IndustryOppsMinMargin30d) ?? "";
    public string MinMargin30d
    {
        get => _minMargin30d;
        set { this.RaiseAndSetIfChanged(ref _minMargin30d, value); this.RaisePropertyChanged(nameof(MoreInUse)); }
    }

    private string _minIskVolume = UiState.Get(UiState.IndustryOppsMinIskVol) ?? "";
    public string MinIskVolume
    {
        get => _minIskVolume;
        set { this.RaiseAndSetIfChanged(ref _minIskVolume, value); this.RaisePropertyChanged(nameof(MoreInUse)); }
    }

    private string _minUnitVolume = UiState.Get(UiState.IndustryOppsMinUnitVol) ?? "";
    public string MinUnitVolume
    {
        get => _minUnitVolume;
        set { this.RaiseAndSetIfChanged(ref _minUnitVolume, value); this.RaisePropertyChanged(nameof(MoreInUse)); }
    }

    /// <summary>
    /// The meta groups kept, each a tick box, remembered as they are ticked.
    ///
    /// <para>Faction starts unticked: its items are mostly ME0 copies that are often not worth
    /// building, which is why the box this replaced, "Skip faction", was on by default. Somebody
    /// who had turned that off starts with Faction ticked.</para>
    /// </summary>
    public MultiChoice MetaGroups { get; private set; } = null!;

    private void LoadMetaGroups()
    {
        var saved = UiState.Get(UiState.IndustryOppsMetaGroups);
        int[] on = saved is not null
            ? [.. saved.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out var id) ? id : -1)]
            : UiState.GetBool(UiState.IndustryOppsSkipFaction, true)
                ? OppsMetaGroups.Default
                : [.. OppsMetaGroups.All.Select(g => g.Id)];

        MetaGroups = new MultiChoice(OppsMetaGroups.All.Select(g =>
            new CategoryChoice(g.Id.ToString(), g.Label) { Selected = on.Contains(g.Id) }));
        MetaGroups.SelectionChanged += () =>
        {
            UiState.Set(UiState.IndustryOppsMetaGroups, string.Join(",", MetaGroups.SelectedKeys));
            this.RaisePropertyChanged(nameof(GroupsInUse));
            _ = ApplyDetailAsync();
        };
    }

    // Only items whose blueprint is a buyable BPO, or is invented from one (T2 from a T1
    // BPO). Excludes only items built from BPCs with no obtainable BPO — faction and
    // limited-run items — whose blueprint/contract cost we can't account for.
    private bool _bpoOnly = UiState.GetBool(UiState.IndustryOppsBpoOnly, true);
    public bool BpoOnly
    {
        get => _bpoOnly;
        set
        {
            this.RaiseAndSetIfChanged(ref _bpoOnly, value);
            UiState.SetBool(UiState.IndustryOppsBpoOnly, value);
            this.RaisePropertyChanged(nameof(MoreInUse));
        }
    }

    // Only items whose own blueprint — an original or a copy — sits with one of the user's
    // characters or personal corporations: what can be started without buying a print first
    // (issue #152). Off by default: the list is also for finding what is worth a print.
    private bool _hideDoubtful = UiState.GetBool(UiState.IndustryOppsHideDoubts, false);
    /// <summary>Leaves what is marked out of both tabs, without recalculating.</summary>
    public bool HideDoubtful
    {
        get => _hideDoubtful;
        set
        {
            if (value == _hideDoubtful) return;
            this.RaiseAndSetIfChanged(ref _hideDoubtful, value);
            UiState.SetBool(UiState.IndustryOppsHideDoubts, value);
            this.RaisePropertyChanged(nameof(MoreInUse));
            if (!_hasRefreshed) return;
            BuildSummary();
            _ = ApplyDetailAsync();
        }
    }

    private List<IndustryRow> Shown => HideDoubtful ? [.. _allRows.Where(r => !r.HasDoubts)] : _allRows;

    private string _pricesRead = "";
    /// <summary>How old the market's prices are, and what can't be told from them; empty until something is worked out.</summary>
    public string PricesRead { get => _pricesRead; private set => this.RaiseAndSetIfChanged(ref _pricesRead, value); }

    private bool _ownedOnly = UiState.GetBool(UiState.IndustryOppsOwnedOnly, false);
    public bool OwnedOnly
    {
        get => _ownedOnly;
        set
        {
            this.RaiseAndSetIfChanged(ref _ownedOnly, value);
            UiState.SetBool(UiState.IndustryOppsOwnedOnly, value);
        }
    }

    // With Owned: a blueprint we hold, original or copy, also lists what is invented from it
    // (a T1 BPO or BPC, its T2s).
    // Off by default; remembered on this PC.
    private bool _ownedInvents = UiState.GetBool(UiState.IndustryOppsOwnedInvents, false);
    public bool OwnedInvents
    {
        get => _ownedInvents;
        set
        {
            this.RaiseAndSetIfChanged(ref _ownedInvents, value);
            UiState.SetBool(UiState.IndustryOppsOwnedInvents, value);
        }
    }

    /// <summary>How many of the filters behind "More filters" change what is listed.</summary>
    public int MoreInUse => new[]
    {
        !string.IsNullOrWhiteSpace(MinIskVolume), !string.IsNullOrWhiteSpace(MinUnitVolume), !string.IsNullOrWhiteSpace(MinMargin30d),
        !BpoOnly, HideDoubtful,
    }.Count(set => set);

    /// <summary>The same for the Detail tab's own: which kinds of item it lists.</summary>
    public int GroupsInUse => new[]
    {
        !MetaGroups.SelectedKeys.Select(int.Parse).ToHashSet().SetEquals(OppsMetaGroups.Default), ExcludedMarketGroups.Count > 0, IncludedMarketGroups.Count > 0,
    }.Count(set => set);

    // ── Name filter ───────────────────────────────────────────────────────────

    /// <summary>Narrows the results to the items whose name contains what was typed, as it is
    /// typed. See <see cref="ItemNameFilter{T}"/>.</summary>
    public ItemNameFilter<IndustryRow> NameFilter { get; }

    // ── Excluded market groups (and everything nested under them) ────────────

    public ObservableCollection<ExcludedMarketGroupVm> ExcludedMarketGroups { get; } = [];

    public Func<Task<MarketGroupPickerResult?>>? ShowMarketGroupPickerDialog { get; set; }

    public BatchAddService GetBatchAddService() => _batchSvc;

    public ReactiveCommand<Unit, Unit>                  AddExcludedGroupCommand    { get; }
    public ReactiveCommand<ExcludedMarketGroupVm, Unit> RemoveExcludedGroupCommand { get; }

    // ── Included market groups: when any are chosen, only items in them (or nested under them) ──

    public ObservableCollection<ExcludedMarketGroupVm> IncludedMarketGroups { get; } = [];

    public ReactiveCommand<Unit, Unit>                  AddIncludedGroupCommand    { get; }
    public ReactiveCommand<ExcludedMarketGroupVm, Unit> RemoveIncludedGroupCommand { get; }

    private Task AddExcludedGroupAsync() => AddGroupAsync(ExcludedMarketGroups, MarketGroupList.IndustryExcluded);
    private Task AddIncludedGroupAsync() => AddGroupAsync(IncludedMarketGroups, MarketGroupList.IndustryIncluded);

    private Task RemoveExcludedGroupAsync(ExcludedMarketGroupVm group) => RemoveGroupAsync(ExcludedMarketGroups, MarketGroupList.IndustryExcluded, group);
    private Task RemoveIncludedGroupAsync(ExcludedMarketGroupVm group) => RemoveGroupAsync(IncludedMarketGroups, MarketGroupList.IndustryIncluded, group);

    private async Task AddGroupAsync(ObservableCollection<ExcludedMarketGroupVm> list, MarketGroupList which)
    {
        if (ShowMarketGroupPickerDialog is null) return;
        var pick = await ShowMarketGroupPickerDialog();
        if (pick is null) return;
        if (list.Any(g => g.MarketGroupId == pick.MarketGroupId)) return;

        list.Add(new ExcludedMarketGroupVm(pick.MarketGroupId,
            SdeNames.MarketGroup(pick.MarketGroupId, pick.GroupName)));
        await _groupLists.SaveAsync(which, list.Select(g => g.MarketGroupId));
        await ApplyDetailAsync();
    }

    private async Task RemoveGroupAsync(ObservableCollection<ExcludedMarketGroupVm> list, MarketGroupList which, ExcludedMarketGroupVm group)
    {
        list.Remove(group);
        await _groupLists.SaveAsync(which, list.Select(g => g.MarketGroupId));
        await ApplyDetailAsync();
    }

    private async Task LoadExcludedGroupsAsync()
    {
        await LoadGroupsAsync(ExcludedMarketGroups, MarketGroupList.IndustryExcluded);
        await LoadGroupsAsync(IncludedMarketGroups, MarketGroupList.IndustryIncluded);
    }

    private async Task LoadGroupsAsync(ObservableCollection<ExcludedMarketGroupVm> list, MarketGroupList which)
    {
        // The names are shown once and kept, so they wait for the interface language's first.
        await SdeNames.EnsureLoadedAsync();
        var groups = await _groupLists.ReadAsync(which);
        if (groups.Count == 0) return;

        list.Clear();
        foreach (var (id, name) in groups) list.Add(new ExcludedMarketGroupVm(id, SdeNames.MarketGroup(id, name)));
    }

    // ── Item navigation callback (set by MainWindow) ──────────────────────────

    public Action<int, string>? ItemNavigationRequested { get; set; }

    /// <summary>
    /// Sends rows to the Production Calculator's queue: a new queue (emptied first, the tool shown)
    /// or added to what is there (the tool opened if it was not, but not switched to). Returns how
    /// many went in. Set by the main window.
    /// </summary>
    public Func<IReadOnlyList<IndustryRow>, bool, Task<int>>? QueueForProduction { get; set; }

    /// <summary>Opens a new standing buy order on an item, the item filled in. Wired by the main window.</summary>
    public Action<IReadOnlyList<int>>? AddToStandingBuyOrders { get; set; }

    public void RequestItemNavigation(int typeId, string typeName)
        => ItemNavigationRequested?.Invoke(typeId, typeName);

    // ── Results ───────────────────────────────────────────────────────────────

    public ObservableCollection<IndustryRow> Results { get; } = [];

    /// <summary>
    /// The results as the grid shows them, sorted.
    ///
    /// <para>⚠️ Owned here, not by the grid. A grid bound to <see cref="Results"/> keeps its sort
    /// in a view of its own, which goes with the grid when the tab is left; bound to this, a
    /// rebuilt grid finds the sort — and draws its header arrow — from where it was left. The sort
    /// is also remembered between sessions, and starts as Profit 30d, highest first.</para>
    /// </summary>
    public DataGridCollectionView ResultsView { get; }

    private static readonly HashSet<string> SortablePaths =
        typeof(IndustryRow).GetProperties().Select(p => p.Name).ToHashSet();

    private void RestoreSort()
    {
        var saved = (UiState.Get(UiState.IndustryOppsSort) ?? "").Split(':');
        var (path, direction) = saved.Length == 2 && SortablePaths.Contains(saved[0])
            ? (saved[0], saved[1] == "asc" ? ListSortDirection.Ascending : ListSortDirection.Descending)
            : (nameof(IndustryRow.Profit30d), ListSortDirection.Descending);

        ResultsView.SortDescriptions.Add(DataGridSortDescription.FromPath(path, direction));
    }

    private void SaveSort()
    {
        // A header click clears the sort and adds the new one; only the second is worth keeping.
        if (ResultsView.SortDescriptions.FirstOrDefault() is { } sort)
            UiState.Set(UiState.IndustryOppsSort,
                $"{sort.PropertyPath}:{(sort.Direction == ListSortDirection.Ascending ? "asc" : "desc")}");
    }

    // ── The row picked, in either tab ─────────────────────────────────────────

    private readonly MarketDetailsService _market;
    private readonly AppErrorLogger       _errors;
    /// <summary>The region of the market priced at, for what sold there; null when it isn't known.</summary>
    private int? _regionId;

    private IndustryRow? _selectedRow;
    /// <summary>The row picked in the Detail tab's list.</summary>
    public IndustryRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (value == _selectedRow) return;
            this.RaiseAndSetIfChanged(ref _selectedRow, value);
            Show(value);
        }
    }

    /// <summary>A row picked in one of the Summary's lists, which have no one selection to bind.</summary>
    public void PickInSummary(IndustryRow row)
    {
        if (row == Picked) return;
        _selectedRow = null;
        this.RaisePropertyChanged(nameof(SelectedRow));
        Show(row);
    }

    /// <summary>The row the details are of.</summary>
    public IndustryRow? Picked { get; private set; }

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the row picked, beside the lists; null with none picked.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }

    private void Show(IndustryRow? row)
    {
        Picked  = row;
        Details = row is null ? null : new(row.TypeId, row.TypeName, Unpick)
        {
            Notes  = row.DoubtTip,
            Groups = [new(IndustryText.OppsDetailBuilding, BuildLines(row, null))],
        };
        if (Details is { } details) _ = ReadDetailsAsync(details, row!);
    }

    private void Unpick()
    {
        _selectedRow = null;
        this.RaisePropertyChanged(nameof(SelectedRow));
        Show(null);
    }

    private static List<RowDetailLine> BuildLines(IndustryRow r, BuildCost? cost)
    {
        List<RowDetailLine> lines = [new(IndustryText.ColBuildCost, r.BuildCostDisplay)];
        // Only while it is what the row was worked out from: costs are worked out again in the background.
        if (cost is { Bought: false } && Math.Abs((double)cost.TotalCost - r.BuildCost) < 0.01)
        {
            lines.Add(new(IndustryText.OppsDetailMaterials, IskText.Exact((double)cost.MaterialCost)));
            lines.Add(new(IndustryText.OppsDetailJobs,      IskText.Exact((double)cost.JobCost)));
        }
        lines.Add(new(IndustryText.ColSellPrice, r.SellPriceDisplay));
        if (r.Kept < 1) lines.Add(new(MarketText.DetailSellingFees, IskText.Exact(r.SellPrice * (1 - r.Kept))));
        lines.Add(new(IndustryText.ColProfitUnit,    r.ProfitUnitDisplay, r.ProfitPerUnit >= 0 ? FigureTone.Good : FigureTone.Bad));
        lines.Add(new(IndustryText.ColMargin,        r.MarginDisplay));
        lines.Add(new(IndustryText.ColBuildTime,     r.BuildTimeDisplay));
        lines.Add(new(IndustryText.ColProfitSlotDay, r.ProfitPerSlotDayDisplay));
        return lines;
    }

    private async Task ReadDetailsAsync(RowDetailsViewModel details, IndustryRow r)
    {
        try
        {
            if (await _market.BuildCostAsync(r.TypeId) is { } cost)
                details.Groups = [new(IndustryText.OppsDetailBuilding, BuildLines(r, cost))];
            if (_regionId is not { } region) return;
            var prices = await _market.PricesInAsync(region, r.TypeId, RowDetailsViewModel.ChartDays);
            List<RowDetailLine> lines = [new(MarketText.DetailUnitsSold, r.UnitVol30dDisplay)];
            if (r.HasSales30d)
            {
                lines.Add(new("ISK", IskText.Short(r.IskVol30d)));
                lines.Add(new(MarketText.DetailAveragePrice, r.AvgPrice30dDisplay));
                lines.Add(new(MarketText.DetailAgainstAverage, (r.SellPrice / r.AvgPrice30d - 1).ToString("+0.0%;-0.0%;0.0%")));
                lines.Add(new(IndustryText.OppsDetailMarginThen, r.Margin30dDisplay, r.Margin30d >= 0 ? FigureTone.Good : FigureTone.Bad));
                lines.Add(new(IndustryText.OppsDetailProfitThen, r.Profit30dDisplay, r.Profit30d >= 0 ? FigureTone.Good : FigureTone.Bad));
            }
            details.Groups = [.. details.Groups, new(string.Format(MarketText.DetailSoldIn, prices.RegionName), lines)];
            details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errors.Log(nameof(IndustryOpportunitiesViewModel), nameof(ReadDetailsAsync), ex); }
    }

    private string _statusText = IndustryText.OppsStatusStart;
    public string StatusText
    {
        get => _statusText;
        private set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    private bool _isCalculating;
    public bool IsCalculating { get => _isCalculating; private set => this.RaiseAndSetIfChanged(ref _isCalculating, value); }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What the Detail tab's list comes to, above it; empty while there is none.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(List<IndustryRow> rows)
    {
        if (rows.Count == 0) return [];
        List<HeadlineFigure> figures =
        [
            new(IndustryText.OppsHeadWorth, $"{rows.Count:N0}"),
            new(IndustryText.OppsHeadMargin, $"{rows.Select(r => r.Margin).Order().ElementAt(rows.Count / 2):P1}") { Tip = IndustryText.TipOppsHeadMargin },
        ];
        if (rows.MaxBy(r => r.ProfitPerSlotDay) is { ProfitPerSlotDay: > 0 } fast)
            figures.Add(new(IndustryText.OppsHeadSlotDay, fast.TypeName) { TypeId = fast.TypeId, Gain = IskText.Short(fast.ProfitPerSlotDay), Tip = IndustryText.TipOppsHeadSlotDay });
        if (rows.MaxBy(r => r.Profit30d) is { Profit30d: > 0 } month)
            figures.Add(new(IndustryText.OppsHeadMonth, month.TypeName) { TypeId = month.TypeId, Gain = IskText.Short(month.Profit30d), Tip = IndustryText.TipOppsHeadMonth });
        if (rows.Count(r => r.HasDoubts) is > 0 and var marked)
            figures.Add(HeadlineFigure.Marked(marked));
        return figures;
    }

    // ── Summary: the best of each kind of item ───────────────────────────────

    /// <summary>The Summary tab's lists, in the order shown, two to a row.</summary>
    public ObservableCollection<OppsSummarySectionVm> SummarySections { get; } = [];

    /// <summary>
    /// Everything the last Refresh found, in every meta group and market group: what the Summary
    /// ranks, and what the Detail tab filters by its Meta Groups and Include / Exclude choices.
    /// </summary>
    private List<IndustryRow> _allRows = [];
    private string _regionName = "";
    private bool   _needsVolume;
    /// <summary>A Refresh has run: until then there is nothing for the Detail filters to narrow.</summary>
    private bool   _hasRefreshed;

    private void BuildSummary()
    {
        SummarySections.Clear();
        foreach (var section in IndustryOppsSections.All)
            SummarySections.Add(new OppsSummarySectionVm(section.Title, IndustryOppsSections.Rows(Shown, section)));
    }

    /// <summary>
    /// The Detail grid: the last Refresh's rows, kept by the Detail tab's Meta Groups and
    /// Include / Exclude choices. Run again as those change, without recalculating.
    /// </summary>
    private async Task ApplyDetailAsync()
    {
        if (!_hasRefreshed || SelectedConfig is null) return;

        var filter = await _service.FilterAsync(new IndustryOppsQuery
        {
            MetaGroups       = [.. MetaGroups.SelectedKeys.Select(int.Parse)],
            ExcludedGroupIds = [.. ExcludedMarketGroups.Select(g => g.MarketGroupId)],
            IncludedGroupIds = [.. IncludedMarketGroups.Select(g => g.MarketGroupId)],
        });
        var rows = Shown.Where(filter.Keeps).ToList();
        int hidden = HideDoubtful ? _allRows.Count(r => r.HasDoubts && filter.Keeps(r)) : 0;

        var picked = SelectedRow;   // the list lets go of it as it is emptied
        Results.Clear();
        // ResultsView sorts them — by the sort the user left, Profit 30d if none. They come in
        // that default order anyway, so the list reads the same with the sort cleared.
        foreach (var r in rows) Results.Add(r);
        if (picked is not null) SelectedRow = rows.Contains(picked) ? picked : null;
        Headline = HeadlineOf(rows);

        int noSell = rows.Count(r => !r.HasSellOrders);
        var note   = noSell > 0 ? "  ·  " + string.Format(IndustryText.OppsNoteHistoryPriced, noSell) : "";
        // Show the volume region so it's clear the 30-day filters use the Price At region.
        var volNote = _needsVolume ? " · " + string.Format(IndustryText.OppsNoteVolumeRegion, _regionName) : "";
        StatusText = MetaGroups.AllSelected == false ? IndustryText.OppsErrNoMetaGroup
                   : rows.Count > 0
                       ? Plurals.Format(IndustryText.ResourceManager, nameof(IndustryText.OppsStatusProfitableOther),
                                        rows.Count, SelectedConfig.Name) + volNote + note
                       : IndustryText.OppsStatusNone;
        if (hidden > 0) StatusText += "  ·  " + string.Format(MarketText.DoubtfulHidden, hidden);
    }

    // ── Command ───────────────────────────────────────────────────────────────

    /// <summary>Recalculates both tabs: one calculation, which the Summary ranks and the Detail
    /// tab filters.</summary>
    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    // ── Construction ──────────────────────────────────────────────────────────

    public IndustryOpportunitiesViewModel(IndustryOpportunitiesService service, MarketGroupLists groupLists, BatchAddService batchSvc, SellingCosts selling,
                                          MarketDetailsService market, AppErrorLogger errors)
    {
        _market         = market;
        _errors         = errors;
        Selling         = new SellingCostsViewModel(selling);
        _groupLists     = groupLists;
        _batchSvc       = batchSvc;
        _service        = service;
        _selectedMode   = ModeOptions.FirstOrDefault(m => m.Kind.ToString() == UiState.Get(UiState.IndustryOppsMode))
                       ?? ModeOptions[0];

        ResultsView = new DataGridCollectionView(Results);
        NameFilter  = new ItemNameFilter<IndustryRow>(ResultsView, Results, r => r.TypeName);
        Results.CollectionChanged += (_, _) => NameFilter.Update();
        RestoreSort();
        ResultsView.SortDescriptions.CollectionChanged += (_, _) => SaveSort();
        LoadMetaGroups();
        ExcludedMarketGroups.CollectionChanged += (_, _) => this.RaisePropertyChanged(nameof(GroupsInUse));
        IncludedMarketGroups.CollectionChanged += (_, _) => this.RaisePropertyChanged(nameof(GroupsInUse));
        RefreshCommand             = ReactiveCommand.CreateFromTask(RefreshAsync);
        AddExcludedGroupCommand    = ReactiveCommand.CreateFromTask(AddExcludedGroupAsync);
        RemoveExcludedGroupCommand = ReactiveCommand.CreateFromTask<ExcludedMarketGroupVm>(RemoveExcludedGroupAsync);
        AddIncludedGroupCommand    = ReactiveCommand.CreateFromTask(AddIncludedGroupAsync);
        RemoveIncludedGroupCommand = ReactiveCommand.CreateFromTask<ExcludedMarketGroupVm>(RemoveIncludedGroupAsync);
    }

    /// <summary>What selling takes off: the sales tax, and the broker fee where an order is placed.</summary>
    public SellingCostsViewModel Selling { get; }

    public async Task InitializeAsync()
    {
        await Selling.LoadAsync();
        await LoadMarketConfigsAsync();
        await LoadExcludedGroupsAsync();

        // The first time the tool is opened it fills itself; after that Refresh is the user's.
        // ⚠️ Once a session, on this view model, which outlives the tab: this is called every
        // time the tab is shown again.
        if (!_autoRefreshed && SelectedConfig is not null)
        {
            _autoRefreshed = true;
            RefreshCommand.Execute().Subscribe();
        }
    }

    /// <summary>The one automatic Refresh has been started.</summary>
    private bool _autoRefreshed;

    // ── Market config loading ─────────────────────────────────────────────────

    private async Task LoadMarketConfigsAsync()
    {
        var fresh = await IndustryOpportunitiesService.LoadMarketConfigsAsync();

        // ⚠️ The choice is carried across by id. The list is rebuilt from new objects every time
        // the tab is shown, and the old choice is none of them — keeping the object, as this did,
        // left the dropdown showing nothing.
        var keepId = _selectedConfig?.ConfigId ?? UiState.GetLong(UiState.IndustryOppsPriceAt, 0);

        _reloadingConfigs = true;
        try
        {
            MarketConfigs.Clear();
            foreach (var c in fresh) MarketConfigs.Add(c);
        }
        finally { _reloadingConfigs = false; }

        _selectedConfig = MarketConfigs.FirstOrDefault(c => c.ConfigId == keepId) ?? MarketConfigs.FirstOrDefault();
        this.RaisePropertyChanged(nameof(SelectedConfig));
    }

    // ── Refresh ───────────────────────────────────────────────────────────────

    private async Task RefreshAsync()
    {
        if (SelectedConfig is null)
        {
            StatusText = IndustryText.OppsErrNoConfig;
            return;
        }

        double? minIskVol = null;
        if (!string.IsNullOrWhiteSpace(MinIskVolume))
        {
            if (!double.TryParse(MinIskVolume, out var mv) || mv < 0)
            {
                StatusText = IndustryText.OppsErrMinIskVolume;
                return;
            }
            minIskVol = mv;
        }

        double? minUnitVol = null;
        if (!string.IsNullOrWhiteSpace(MinUnitVolume))
        {
            if (!double.TryParse(MinUnitVolume, out var uv) || uv < 0)
            {
                StatusText = IndustryText.OppsErrMinUnitVolume;
                return;
            }
            minUnitVol = uv;
        }

        double? minMargin = null;
        if (!string.IsNullOrWhiteSpace(MinMargin))
        {
            // "15" and "15%" both mean fifteen percent.
            if (!double.TryParse(MinMargin.Trim().TrimEnd('%'), out var mm) || mm < 0)
            {
                StatusText = IndustryText.OppsErrMinMargin;
                return;
            }
            minMargin = mm / 100;
        }

        double? minMargin30d = null;
        if (!string.IsNullOrWhiteSpace(MinMargin30d))
        {
            if (!double.TryParse(MinMargin30d.Trim().TrimEnd('%'), out var mm30) || mm30 < 0)
            {
                StatusText = IndustryText.OppsErrMinMargin30d;
                return;
            }
            minMargin30d = mm30 / 100;
        }

        if (await Selling.SaveAsync() is { } wrong)
        {
            StatusText = wrong;
            return;
        }

        // Remembered once they have been used; see MinIskVolume.
        UiState.Set(UiState.IndustryOppsMinIskVol,  (MinIskVolume  ?? "").Trim());
        UiState.Set(UiState.IndustryOppsMinUnitVol, (MinUnitVolume ?? "").Trim());
        UiState.Set(UiState.IndustryOppsMinMargin,  (MinMargin     ?? "").Trim());
        UiState.Set(UiState.IndustryOppsMinMargin30d, (MinMargin30d ?? "").Trim());

        Unpick();
        Results.Clear();
        Headline = [];
        SummarySections.Clear();
        StatusText = IndustryText.OppsStatusCalculating;
        IsCalculating = true;

        try
        {
            // The filters both tabs share. Meta groups and market groups are the Detail tab's own,
            // applied to these rows afterwards: the Summary sorts every kind of item.
            var query = new IndustryOppsQuery
            {
                Mode          = SelectedMode.Kind,
                ConfigId      = SelectedConfig.ConfigId,
                MinIskVol30d  = minIskVol,
                MinUnitVol30d = minUnitVol,
                MinMargin     = minMargin,
                MinMargin30d  = minMargin30d,
                BpoOnly       = BpoOnly,
                OwnedOnly     = OwnedOnly,
                OwnedInvents  = OwnedInvents,
            };

            var result = await _service.CalculateAllAsync(query);
            if (result is null)
            {
                StatusText = IndustryText.OppsErrNoConfig;
                return;
            }
            if (result.NoRegion)
            {
                StatusText = IndustryText.OppsErrNoRegion;
                return;
            }

            _allRows     = result.Rows;
            _regionName  = result.RegionName;
            _regionId    = result.RegionId;
            _needsVolume = query.NeedsVolume;
            _hasRefreshed = true;
            PricesRead = string.Join("  ", new[]
            {
                PriceAges.Of((SelectedConfig.Name, result.PricesReadAt)), result.HasOrders ? "" : MarketText.NoOrdersToJudge,
            }.Where(t => t.Length > 0));
            BuildSummary();
            await ApplyDetailAsync();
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
}
