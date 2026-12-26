using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using EveConsole.Controls;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Intel;
using ReactiveUI;

namespace EveConsole.ViewModels;

/// <summary>
/// The Universe Map tool: any number of map and system tabs, shown one at a time or two side by
/// side.
///
/// <para>Tabs live in two panes, left and right, laid out as the Fitting tool's are. Dragging a
/// tab to the right half splits the tool 50/50; a tab can be dragged back and forth between the
/// halves or along its own strip, and the split closes when one side runs out of tabs.</para>
///
/// <para>A universe tab is a whole map with its own overlay and zoom. A system tab is a system's
/// page. Double-clicking a system on a map opens its page in a tab; the region and constellation
/// links on a page go back to a map tab — the one used last — framed on that area, adding one if
/// none is open.</para>
///
/// <para>While the tool is on screen it keeps the maps live: who is where is read every
/// <see cref="LiveEvery"/> and drawn on every map tab, and an overlay counting intel or kills is
/// re-read every <see cref="OverlayEvery"/>.</para>
/// </summary>
public sealed class MapToolViewModel : ReactiveObject, IDisposable
{
    private readonly UniverseMapService         _map;
    private readonly MapStatsService?           _stats;
    private readonly AppPreferencesService?     _prefs;
    private readonly Func<SystemPageViewModel>  _newSystemPage;
    private readonly LiveIntelService?          _live;
    private readonly AppErrorLogger?            _errors;
    private readonly JumpBridgeService?         _bridges;
    private readonly RoutePlannerService?       _routes;
    private readonly JumpPlannerViewModel?      _jumpPlanner;
    private readonly CharacterWhereabouts?      _whereabouts;
    private readonly GameData?                  _gameData;
    private readonly EveScoutService?           _eveScout;
    private readonly SovCampaignService?        _campaigns;
    private readonly RaidableSkyhookService?    _skyhooks;

    public static readonly TimeSpan LiveEvery    = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan OverlayEvery = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan PageEvery    = TimeSpan.FromSeconds(30);

    public MapToolViewModel(
        UniverseMapService        map,
        MapStatsService?          stats,
        AppPreferencesService?    prefs,
        Func<SystemPageViewModel> newSystemPage,
        LiveIntelService?         live,
        AppErrorLogger?           errors  = null,
        JumpBridgeService?        bridges = null,
        RoutePlannerService?      routes  = null,
        JumpPlannerViewModel?     jumpPlanner = null,
        CharacterWhereabouts?     whereabouts = null,
        GameData?                 gameData = null,
        EveScoutService?          eveScout = null,
        SovCampaignService?       campaigns = null,
        IntelZoneService?         zones = null,
        RaidableSkyhookService?   skyhooks = null,
        SavedRouteStore?          savedRoutes = null)
    {
        _savedRoutes   = savedRoutes;
        _eveScout      = eveScout;
        _campaigns     = campaigns;
        _skyhooks      = skyhooks;
        if (eveScout is not null) _life.Follow(() => eveScout.Changed += OnHolesChanged, () => eveScout.Changed -= OnHolesChanged);
        _errors        = errors;
        _bridges       = bridges;
        _routes        = routes;
        _jumpPlanner   = jumpPlanner;
        _whereabouts   = whereabouts;
        _gameData      = gameData;
        if (bridges is not null) _life.Follow(() => bridges.Changed += OnBridgesChanged, () => bridges.Changed -= OnBridgesChanged);
        _map           = map;
        _stats         = stats;
        _prefs         = prefs;
        _newSystemPage = newSystemPage;
        _live          = live;
        _zones         = zones;

        LeftPane    = new MapPaneViewModel(this, false);
        RightPane   = new MapPaneViewModel(this, true);
        _activePane = LeftPane;
        LeftPane.IsActive = true;

        NewUniverseTabCommand = ReactiveCommand.Create(() => { NewUniverseTab(); });
        ShowBridgesTabCommand = ReactiveCommand.Create(() => { ShowBridgesTab(); });
        ShowRouteTabCommand   = ReactiveCommand.Create(() => { ShowRouteTab(); });
        ShowJumpPlannerTabCommand = ReactiveCommand.Create(() => { ShowJumpPlannerTab(); });
        ShowJumpRangeTabCommand   = ReactiveCommand.Create(() => { ShowJumpRangeTab(); });
        ShowCampaignsTabCommand   = ReactiveCommand.Create(() => { ShowCampaignsTab(); });

        // The avoid list is ringed on every map, whoever changed it.
        Action onAvoided = () => OnUi.Post(() =>
        {
            var ids = RouteAvoidList.Ids;
            foreach (var tab in AllTabs.OfType<UniverseTabViewModel>()) tab.Map.Avoided = ids;
            _jumpPlanner?.AvoidListChanged();
        });
        _life.Follow(() => RouteAvoidList.Changed += onAvoided, () => RouteAvoidList.Changed -= onAvoided);
        if (_routes is not null) _ = ReadAvoidedAreasAsync(_routes);

        // Typing refreshes the suggestions; picking one opens it. Throttled: each keystroke is a
        // query.
        this.WhenAnyValue(x => x.SearchText)
            .Skip(1)
            .Throttle(TimeSpan.FromMilliseconds(180))
            .SelectMany(t => Observable.FromAsync(() => RefreshSuggestionsAsync(t)))
            .Subscribe();

        this.WhenAnyValue(x => x.SelectedPlace)
            .Where(p => p is not null)
            .Subscribe(p => OnUi.Post(() => OpenPlace(p!)));

        // The tool opens on New Eden, as the single map did.
        NewUniverseTab();
        _ = ReloadHolesAsync();
    }

    private readonly SavedRouteStore? _savedRoutes;

    // Which systems the avoided constellations and regions hold: the list says so once they are read.
    private async Task ReadAvoidedAreasAsync(RoutePlannerService routes)
    {
        try { await Task.Run(() => routes.ReadAvoidedAreasAsync()); }
        catch (Exception ex) { _errors?.Log(nameof(MapToolViewModel), "avoided areas", ex); }
    }

    // ── Panes and tabs ───────────────────────────────────────────────────────

    public MapPaneViewModel LeftPane  { get; }
    public MapPaneViewModel RightPane { get; }

    public IEnumerable<MapTabViewModel> AllTabs => LeftPane.Tabs.Concat(RightPane.Tabs);

    public bool IsSplit => RightPane.Tabs.Count > 0;
    public bool HasTab  => LeftPane.Tabs.Count > 0;

    private MapPaneViewModel _activePane;
    /// <summary>The side last clicked: new tabs open there.</summary>
    public MapPaneViewModel ActivePane
    {
        get => _activePane;
        set
        {
            if (value == _activePane) return;
            _activePane.IsActive = false;
            _activePane = value;
            value.IsActive = true;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(SelectedTab));
        }
    }

    public MapTabViewModel? SelectedTab
    {
        get => _activePane.SelectedTab;
        set
        {
            if (value is null) return;
            value.Pane.SelectedTab = value;
            value.LastActive = ++_activations;
            if (value.Pane != _activePane) { ActivePane = value.Pane; return; }
            this.RaisePropertyChanged();
        }
    }

    /// <summary>Counts selections, so "the map tab used last" can be told without a clock.</summary>
    private long _activations;

    public ReactiveCommand<Unit, Unit> NewUniverseTabCommand { get; }
    public ReactiveCommand<Unit, Unit> ShowBridgesTabCommand { get; }

    public bool HasBridges => _bridges is not null;

    public ReactiveCommand<Unit, Unit> ShowRouteTabCommand       { get; }
    public ReactiveCommand<Unit, Unit> ShowJumpPlannerTabCommand { get; }
    public ReactiveCommand<Unit, Unit> ShowJumpRangeTabCommand   { get; }

    public bool HasRoutes      => _routes is not null;
    public bool HasCampaigns   => _campaigns is not null;

    public ReactiveCommand<Unit, Unit> ShowCampaignsTabCommand { get; }

    /// <summary>The sovereignty campaigns tab: one, brought forward if open.</summary>
    public CampaignsTabViewModel? ShowCampaignsTab()
    {
        if (_campaigns is null) return null;
        if (AllTabs.OfType<CampaignsTabViewModel>().FirstOrDefault() is { } open)
        {
            SelectedTab = open;
            return open;
        }
        var tab = new CampaignsTabViewModel(this);
        Add(tab);
        tab.Show(_campaignList);
        _ = ReloadCampaignsAsync();
        return tab;
    }

    // ── Skyhooks that can be raided ──────────────────────────────────────────

    private DateTimeOffset _skyhookMarksDue;

    /// <summary>Reads the skyhooks and marks them on every map, while a map or a system's page on screen shows them.</summary>
    public async Task ReloadSkyhooksAsync()
    {
        if (_skyhooks is null) return;
        try
        {
            var wanted = await OnUi.InvokeAsync(() => AllTabs.Any(t => t is UniverseTabViewModel { Map.ShowSkyhooks: true } or SystemTabViewModel { IsSelected: true }));
            if (wanted) await Task.Run(() => _skyhooks.GetAsync(CancellationToken.None), CancellationToken.None);
            await OnUi.InvokeAsync(MarkSkyhooks);
        }
        catch (Exception ex) { _errors?.Log(nameof(MapToolViewModel), "skyhooks", ex); }
    }

    /// <summary>Marks the skyhooks as they stand now. UI thread.</summary>
    private void MarkSkyhooks()
    {
        if (_skyhooks is null) return;
        var now = AppClock.UtcNow;
        // Windows open and close by the clock, between two reads. The hover's minutes want one a minute anyway.
        var next = _skyhooks.Last.NextChange(now);
        _skyhookMarksDue = next < now.AddMinutes(1) ? next.Value : now.AddMinutes(1);
        foreach (var t in AllTabs.OfType<UniverseTabViewModel>()) t.ApplySkyhooks(_skyhooks.Last, true);
    }

    // ── Sovereignty campaigns ────────────────────────────────────────────────

    private IReadOnlyList<SovCampaign> _campaignList = [];
    private readonly NewestRead _campaignReads = new();   // as _bridgeReads

    /// <summary>Reads the campaigns (at most once a minute; the service keeps the last) and puts
    /// them on every map and the campaigns tab.</summary>
    public async Task ReloadCampaignsAsync()
    {
        if (_campaigns is null) return;
        try
        {
            var started = _campaignReads.Start();
            var list = await Task.Run(() => _campaigns.GetAsync(CancellationToken.None), CancellationToken.None);
            await OnUi.InvokeAsync(() =>
            {
                if (!_campaignReads.Take(started)) return;
                _campaignList = list;
                foreach (var t in AllTabs.OfType<UniverseTabViewModel>()) t.ApplyCampaigns(list, true);
                foreach (var t in AllTabs.OfType<CampaignsTabViewModel>()) t.Show(list);
            });
        }
        catch (Exception ex) { _errors?.Log(nameof(MapToolViewModel), "sov campaigns", ex); }
    }

    /// <summary>
    /// Campaign marks for one map: one on each campaign's system, ringed once its fight has
    /// started, and one on each region holding any, for the zoomed-out tier.
    /// </summary>
    internal static Dictionary<int, MapCampaignMark> BuildCampaigns(IReadOnlyList<SovCampaign> campaigns, MapGraph graph)
    {
        var marks = new Dictionary<int, MapCampaignMark>();
        if (campaigns.Count == 0) return marks;
        var now     = AppClock.UtcNow;
        var nodes   = graph.Nodes.Where(n => !n.IsRegion || !graph.IsContinuous).GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        var regions = graph.Nodes.Where(n => n.IsRegion && graph.IsContinuous).GroupBy(n => n.RegionId).ToDictionary(g => g.Key, g => g.First());

        foreach (var g in campaigns.GroupBy(c => c.SystemId))
            if (nodes.TryGetValue(g.Key, out var node))
                marks[g.Key] = new MapCampaignMark(string.Format(MapText.CampaignTitle, node.Label),
                    string.Join("\n", g.Select(c => CampaignText.Line(c, now) + "\n" + CampaignText.Times(c))),
                    g.Any(c => c.IsRunning(now)));

        foreach (var region in regions.Values)
        {
            var inside = campaigns.Where(c => c.RegionId == region.RegionId).ToList();
            if (inside.Count == 0) continue;
            marks[region.Id] = new MapCampaignMark(string.Format(MapText.CampaignRegionTitle, region.Label),
                string.Join("\n", inside.Select(c => string.Format(MapText.CampaignRegionLine,
                    SdeNames.SolarSystem(c.SystemId, c.SystemName), CampaignText.Line(c, now)))),
                inside.Any(c => c.IsRunning(now)));
        }
        return marks;
    }
    public bool HasJumpPlanner => _jumpPlanner is not null;

    /// <summary>The route planner tab: one, brought forward if open.</summary>
    public RouteTabViewModel? ShowRouteTab()
    {
        if (_routes is null) return null;
        if (AllTabs.OfType<RouteTabViewModel>().FirstOrDefault() is { } open)
        {
            SelectedTab = open;
            return open;
        }
        var tab = new RouteTabViewModel(this, _routes, _map, _whereabouts, _gameData, _stats, _savedRoutes, _errors);
        Add(tab);
        return tab;
    }

    /// <summary>Adds a system to the route planner's stops, opening the planner if it isn't: what a map's right-click does.</summary>
    public void AddRouteStop(int systemId, string englishName, string region) =>
        ShowRouteTab()?.AddStop(new PlaceMatch(englishName, region, 0, systemId));

    /// <summary>The capital jump planner, which was a tool of its own: one tab, brought forward if open.</summary>
    public JumpPlannerTabViewModel? ShowJumpPlannerTab()
    {
        if (_jumpPlanner is null) return null;
        if (AllTabs.OfType<JumpPlannerTabViewModel>().FirstOrDefault() is { } open)
        {
            SelectedTab = open;
            return open;
        }
        var tab = new JumpPlannerTabViewModel(this, _jumpPlanner);
        Add(tab);
        return tab;
    }

    /// <summary>What a jump drive reaches from a system: one tab, brought forward if open.</summary>
    public JumpRangeTabViewModel? ShowJumpRangeTab()
    {
        if (_jumpPlanner is null) return null;
        if (AllTabs.OfType<JumpRangeTabViewModel>().FirstOrDefault() is { } open)
        {
            SelectedTab = open;
            return open;
        }
        var tab = new JumpRangeTabViewModel(this, _jumpPlanner.Service, _map, _whereabouts);
        Add(tab);
        return tab;
    }

    /// <summary>The jump range on the maps, and the tab it is from.</summary>
    private (MapTabViewModel Owner, MapJumpRange Range)? _jumpRange;

    /// <summary>Puts the jump range tab's systems on every map, or takes them off (null). UI thread.</summary>
    public void SetJumpRange(MapTabViewModel owner, MapJumpRange? range)
    {
        if (range is null && _jumpRange?.Owner != owner) return;
        _jumpRange = range is null ? null : (owner, range);
        foreach (var t in AllTabs.OfType<UniverseTabViewModel>()) t.Map.JumpRange = range;
    }

    /// <summary>The routes on the maps, by the tab that planned them. A tab's route goes when it
    /// clears it, turns Show on map off, or closes.</summary>
    private readonly Dictionary<MapTabViewModel, IReadOnlyList<MapRouteStep>> _routeByTab = new();
    private IReadOnlyList<IReadOnlyList<MapRouteStep>> _routeList = [];

    /// <summary>Puts a tool's route on every map, or takes it off (null or empty). UI thread.</summary>
    public void SetRoute(MapTabViewModel owner, IReadOnlyList<MapRouteStep>? steps)
    {
        if (steps is { Count: > 0 }) _routeByTab[owner] = steps;
        else if (!_routeByTab.Remove(owner)) return;
        PushRoutes();
    }

    /// <summary>The map's own Clear route: every route off every map, until a tool plans again.</summary>
    private void ClearAllRoutes()
    {
        if (_routeByTab.Count == 0) return;
        _routeByTab.Clear();
        PushRoutes();
    }

    private void PushRoutes()
    {
        _routeList = [.. _routeByTab.Values];
        foreach (var t in AllTabs.OfType<UniverseTabViewModel>()) t.Map.Routes = _routeList;
    }

    /// <summary>The jump bridges tab: there is only ever one, brought forward if open.</summary>
    public BridgesTabViewModel? ShowBridgesTab()
    {
        if (_bridges is null) return null;
        if (AllTabs.OfType<BridgesTabViewModel>().FirstOrDefault() is { } open)
        {
            SelectedTab = open;
            return open;
        }
        var tab = new BridgesTabViewModel(this, _bridges, _map);
        Add(tab);
        if (_bridgeList is { } list) tab.Show(list);
        else _ = ReloadBridgesAsync();
        return tab;
    }

    /// <summary>Adds a map of New Eden to the active side and shows it.</summary>
    public UniverseTabViewModel NewUniverseTab()
    {
        var map = new UniverseViewModel(_map, _stats, _prefs,
                                        _bridges is null ? null : ct => _bridges.GetZonesAsync(ct))
                  { OpenSystemRequested = OpenSystem };
        var tab = new UniverseTabViewModel(this, map);
        Add(tab);
        if (_snapshot is { } live) tab.ApplyLive(live);
        map.Bridges = _bridgeLines;
        map.Routes  = _routeList;
        map.JumpRange = _jumpRange?.Range;
        map.ClearRoutesRequested = ClearAllRoutes;
        tab.ApplyHoles(_holeList, _stormList, _eveScout?.Enabled == true);
        tab.ApplyCampaigns(_campaignList, _campaigns is not null);
        tab.ApplySkyhooks(_skyhooks?.Last ?? RaidableSkyhookList.Empty, _skyhooks is not null);
        return tab;
    }

    private SystemTabViewModel NewSystemTab(int systemId)
    {
        var page = _newSystemPage();
        page.ExtrasSource = LoadExtrasAsync;
        var tab = new SystemTabViewModel(this, page, systemId);
        Add(tab);
        _ = tab.LoadAsync();
        return tab;
    }

    private void Add(MapTabViewModel tab)
    {
        tab.Pane = _activePane;
        _activePane.Tabs.Add(tab);
        SelectedTab = tab;
        PanesChanged();
    }

    private readonly ToolLife _life = new();
    private void OnHolesChanged()   => _ = ReloadHolesAsync();
    private void OnBridgesChanged() => _ = ReloadBridgesAsync();

    /// <summary>
    /// A copy of the map closed: it stops following the holes, bridges and avoid list, its live
    /// loop stops, and each of its own tabs closes as closing it would (their clocks stop).
    /// </summary>
    public void Dispose()
    {
        _life.Dispose();
        SetOnScreen(false);
        foreach (var tab in AllTabs.ToList()) tab.OnClosed();
    }

    public void CloseTab(MapTabViewModel tab)
    {
        var pane = tab.Pane;
        if (!TakeOut(tab)) return;
        // A planning tool's route goes with it, and the jump range with its tab.
        SetRoute(tab, null);
        SetJumpRange(tab, null);
        tab.OnClosed();
        if (pane == _activePane) this.RaisePropertyChanged(nameof(SelectedTab));
        PanesChanged();
    }

    /// <summary>Moves a tab to a side, at a position in its strip (the end if none).</summary>
    public void MoveTab(MapTabViewModel tab, MapPaneViewModel to, int? index = null)
    {
        var from = tab.Pane;
        var i    = from.Tabs.IndexOf(tab);
        if (i < 0) return;

        var at = Math.Clamp(index ?? to.Tabs.Count, 0, to.Tabs.Count);
        if (from == to)
        {
            if (at > i) at--;
            if (at != i) from.Tabs.Move(i, at);
        }
        else
        {
            TakeOut(tab);
            tab.Pane = to;
            to.Tabs.Insert(at, tab);
        }

        SelectedTab = tab;
        PanesChanged();
    }

    private static bool TakeOut(MapTabViewModel tab)
    {
        var pane = tab.Pane;
        var i    = pane.Tabs.IndexOf(tab);
        if (i < 0) return false;

        pane.Tabs.RemoveAt(i);
        if (pane.SelectedTab == tab)
            pane.SelectedTab = pane.Tabs.Count == 0 ? null : pane.Tabs[Math.Min(i, pane.Tabs.Count - 1)];
        return true;
    }

    /// <summary>
    /// Keeps the two sides consistent after any change: the left side is never the empty one
    /// (the right side's tabs move over when it empties, keeping the one on show), and the active
    /// side is never an empty right side.
    /// </summary>
    private void PanesChanged()
    {
        if (LeftPane.Tabs.Count == 0 && RightPane.Tabs.Count > 0)
        {
            var showing = RightPane.SelectedTab;
            var moving  = RightPane.Tabs.ToList();
            RightPane.Tabs.Clear();
            RightPane.SelectedTab = null;
            foreach (var t in moving)
            {
                t.Pane = LeftPane;
                LeftPane.Tabs.Add(t);
            }
            LeftPane.SelectedTab = showing;
        }
        if (RightPane.Tabs.Count == 0 && _activePane == RightPane) ActivePane = LeftPane;

        this.RaisePropertyChanged(nameof(IsSplit));
        this.RaisePropertyChanged(nameof(HasTab));
        this.RaisePropertyChanged(nameof(SelectedTab));
        this.RaisePropertyChanged(nameof(ShowSplitDropZone));
    }

    private bool _isDraggingTab;
    public bool IsDraggingTab
    {
        get => _isDraggingTab;
        set
        {
            this.RaiseAndSetIfChanged(ref _isDraggingTab, value);
            this.RaisePropertyChanged(nameof(ShowSplitDropZone));
        }
    }

    /// <summary>The "drop here for side by side" target: only while a tab is being dragged, the
    /// tool is not split yet, and the left side would still have a tab after the move.</summary>
    public bool ShowSplitDropZone => _isDraggingTab && !IsSplit && LeftPane.Tabs.Count > 1;

    // ── Navigation ───────────────────────────────────────────────────────────

    /// <summary>
    /// Shows a system's page: its tab if one is open, a new tab on the active side if not. Every
    /// way into a system — a double-click on a map, the search, a link in another tool — comes
    /// through here, so a system never has two tabs.
    /// </summary>
    public void OpenSystem(int systemId)
    {
        if (systemId <= 0) return;
        if (AllTabs.OfType<SystemTabViewModel>().FirstOrDefault(t => t.SystemId == systemId) is { } open)
        {
            SelectedTab = open;
            return;
        }
        NewSystemTab(systemId);
    }

    /// <summary>The map tab used last, brought to the front — or a new one if none is open.</summary>
    public UniverseTabViewModel ShowUniverseTab()
    {
        var tab = AllTabs.OfType<UniverseTabViewModel>().MaxBy(t => t.LastActive) ?? NewUniverseTab();
        SelectedTab = tab;
        return tab;
    }

    /// <summary>A map tab framed on a region: the one used last (see <see cref="ShowUniverseTab"/>).</summary>
    public Task FocusRegionAsync(int regionId) => ShowUniverseTab().Map.FocusRegionAsync(regionId);

    /// <param name="englishName">⚠️ The English name; the map finds constellations by it.</param>
    public Task FocusConstellationAsync(string englishName) =>
        ShowUniverseTab().Map.FocusConstellationAsync(englishName);

    // ── Search ───────────────────────────────────────────────────────────────

    /// <summary>Regions, constellations and systems matching what is typed.</summary>
    public ObservableCollection<PlaceMatch> Places { get; } = [];

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set => this.RaiseAndSetIfChanged(ref _searchText, value);
    }

    private PlaceMatch? _selectedPlace;
    public PlaceMatch? SelectedPlace
    {
        get => _selectedPlace;
        set => this.RaiseAndSetIfChanged(ref _selectedPlace, value);
    }

    private async Task RefreshSuggestionsAsync(string text)
    {
        try
        {
            var matches = await _map.SearchPlacesAsync(text, shownNames: true, ct: CancellationToken.None, constellations: true);
            await OnUi.InvokeAsync(() =>
            {
                Places.Clear();
                foreach (var m in matches) Places.Add(m);
            });
        }
        catch
        {
            // A failed lookup leaves the old suggestions; the next keystroke asks again.
        }
    }

    /// <summary>
    /// Opens what the search found, in a new tab: a system's page, or a map framed on a region
    /// or constellation. A system already open is brought forward instead (see
    /// <see cref="OpenSystem"/>).
    /// </summary>
    private void OpenPlace(PlaceMatch place)
    {
        if (place.IsSystem) OpenSystem(place.SystemId);
        else
        {
            var map = NewUniverseTab().Map;
            _ = place.IsConstellation
                ? map.FocusConstellationAsync(place.Name)
                : map.FocusRegionAsync(place.RegionId);
        }

        // Emptied so the next search starts clean and picking the same place again still works.
        SelectedPlace = null;
        SearchText    = "";
    }

    // ── Live ─────────────────────────────────────────────────────────────────

    private LiveMapSnapshot? _snapshot;

    /// <summary>Who is where, as last read — for the system pages.</summary>
    public LiveMapSnapshot? Snapshot => _snapshot;
    private CancellationTokenSource? _liveCts;

    /// <summary>The shared intel snapshot the map subscribes to: the route planner's hostiles column
    /// reads it too. Null without intel (a check building the tool by hand).</summary>
    public IntelSnapshotService? IntelSnapshots => _live?.Snapshots;

    private IDisposable? _intelSubscription;
    private IntelSnapshot? _pendingIntel;
    private int _buildingIntel;

    /// <summary>Starts reading who is where while the tool is on screen, and stops when it is
    /// not — nothing is read for a map nobody is looking at.</summary>
    public void SetOnScreen(bool onScreen)
    {
        if (onScreen)
        {
            if (_liveCts is not null || _live is null) return;
            _liveCts = new CancellationTokenSource(); // NOSONAR - ApplyIntelAsync reads it off the UI thread, so it is cancelled and let go; disposed, that read would throw
            // ⚠️ Subscribed, not polled: the snapshot refreshes every few seconds while anyone
            // subscribes, and at once when intel is written on any PC, and hands each new one here.
            _live.Snapshots.Changed += OnIntelChanged;
            _intelSubscription = _live.Snapshots.Subscribe();
            if (_live.Snapshots.Current.Version > 0) OnIntelChanged(_live.Snapshots.Current);
            _ = LiveLoopAsync(_liveCts.Token);
        }
        else
        {
            if (_live is not null) _live.Snapshots.Changed -= OnIntelChanged;
            _intelSubscription?.Dispose();
            _intelSubscription = null;
            _liveCts?.Cancel();
            _liveCts = null;
        }
    }

    /// <summary>
    /// A new intel snapshot, on whatever thread it was read on: made into the map's form off the UI
    /// thread (it names hulls from the database), then drawn on every map. One at a time; a snapshot
    /// arriving while one is being made waits, and only the newest waiting one is made.
    /// </summary>
    private void OnIntelChanged(IntelSnapshot snapshot)
    {
        Volatile.Write(ref _pendingIntel, snapshot);
        if (Interlocked.Exchange(ref _buildingIntel, 1) == 0) _ = Task.Run(ApplyIntelAsync, CancellationToken.None);
    }

    private async Task ApplyIntelAsync()
    {
        try
        {
            while (Interlocked.Exchange(ref _pendingIntel, null) is { } snapshot && _live is not null && _liveCts is { } cts)
            {
                try
                {
                    var map = await _live.ToMapAsync(snapshot, cts.Token);
                    var ownMoved = OwnSignature(snapshot) != _ownSignature;
                    _ownSignature = OwnSignature(snapshot);
                    await OnUi.InvokeAsync(() =>
                    {
                        _snapshot = map;
                        foreach (var tab in AllTabs.OfType<UniverseTabViewModel>()) tab.ApplyLive(map);
                        foreach (var tab in AllTabs.OfType<RouteTabViewModel>()) tab.ApplyIntel(snapshot);
                    });
                    // Where the user's characters are is where the alert zone is drawn round.
                    if (ownMoved) _zoneDirty = true;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    if (ex.Message != _lastLiveError)
                    {
                        _lastLiveError = ex.Message;
                        _errors?.Log(nameof(MapToolViewModel), "live map", ex);
                    }
                }
            }
        }
        finally
        {
            Volatile.Write(ref _buildingIntel, 0);
            // One that arrived between the last look and letting go is made now.
            if (Volatile.Read(ref _pendingIntel) is not null && Interlocked.Exchange(ref _buildingIntel, 1) == 0)
                _ = Task.Run(ApplyIntelAsync, CancellationToken.None);
        }
    }

    private string _ownSignature = "";

    private static string OwnSignature(IntelSnapshot snapshot) =>
        string.Join(",", snapshot.Own.OrderBy(o => o.CharacterId).Select(o => $"{o.CharacterId}:{o.SystemId}"));

    // ── The intel alarms' reach ──────────────────────────────────────────────

    private readonly IntelZoneService? _zones;
    private DateTimeOffset _zoneDue = DateTimeOffset.MinValue;   // the loop's own; others set _zoneDirty
    private volatile bool _zoneDirty = true;

    /// <summary>How often the alert zone is read again when nothing moved: alarms are edited rarely.</summary>
    public static readonly TimeSpan ZoneEvery = TimeSpan.FromSeconds(30);

    /// <summary>A map switched its alert zone outline on: read it on the next tick.</summary>
    internal void ZoneWanted() => _zoneDirty = true;

    /// <summary>Reads the intel alarms' watched systems and hands them to every map showing the outline;
    /// nothing is read while none does.</summary>
    private async Task RefreshZoneAsync(CancellationToken ct)
    {
        if (_zones is null || (!_zoneDirty && AppClock.UtcNow < _zoneDue)) return;
        var wanted = await OnUi.InvokeAsync(() => AllTabs.OfType<UniverseTabViewModel>().Any(t => t.Map.ShowAlertZones));
        if (!wanted) return;
        _zoneDue   = AppClock.UtcNow + ZoneEvery;
        _zoneDirty = false;
        var zone = await Task.Run(() => _zones.ZoneAsync(ct), ct);
        await OnUi.InvokeAsync(() =>
        {
            foreach (var tab in AllTabs.OfType<UniverseTabViewModel>()) tab.Map.AlertZone = zone;
        });
    }

    // ── Jump bridges ─────────────────────────────────────────────────────────

    private JumpBridgeList?               _bridgeList;
    private IReadOnlyList<MapBridgeLine>? _bridgeLines;

    /// <summary>Reads the bridges and hands them to every map and to the bridges tab. On start,
    /// once a minute with the overlays, and at once after a bridge is added or removed.</summary>
    public Task ReloadBridgesAsync() =>
        _bridges is null ? Task.CompletedTask : ReloadBridgesAsync(() => Task.Run(() => _bridges.GetAsync(CancellationToken.None), CancellationToken.None));

    // ⚠️ Reloads overlap: the minute's own and one after each change. Started in order but finished
    // in any, so the older list is dropped, or a bridge just removed came back for a minute.
    private readonly NewestRead _bridgeReads = new();

    internal async Task ReloadBridgesAsync(Func<Task<JumpBridgeList>> read)
    {
        try
        {
            var started = _bridgeReads.Start();
            var list  = await read();
            var lines = BridgeLines(list);
            await OnUi.InvokeAsync(() =>
            {
                if (!_bridgeReads.Take(started)) return;
                _bridgeList  = list;
                _bridgeLines = lines;
                foreach (var tab in AllTabs.OfType<UniverseTabViewModel>()) tab.Map.Bridges = lines;
                foreach (var tab in AllTabs.OfType<BridgesTabViewModel>()) tab.Show(list);
            });
        }
        catch (Exception ex)
        {
            _errors?.Log(nameof(MapToolViewModel), "jump bridges", ex);
        }
    }

    internal static List<MapBridgeLine> BridgeLines(JumpBridgeList list) => list.Bridges.Select(b =>
    {
        var a = SdeNames.SolarSystem(b.SystemA, b.NameA);
        var z = SdeNames.SolarSystem(b.SystemB, b.NameB);
        var lines = b.Gates.Select(g => g.FuelExpires is { } fuel
                ? $"{g.Name} · {string.Format(MapText.BridgeFuelUntil, fuel.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture))}"
                : g.Name)
            .ToList();
        if (b.FromEsi && !b.BothEnds)
            lines.Add(string.Format(MapText.BridgeOneGate, b.Gates[0].SystemId == b.SystemA ? a : z));
        if (b.IsManual)
            lines.Add(b.Note is { Length: > 0 } note ? $"{MapText.BridgeAddedByHand} · {note}" : MapText.BridgeAddedByHand);
        lines.Add(BridgeRowVm.AccessText(b));
        // Each half in the zone of its end: the zone a jump LANDING there is in — for the half
        // at A, the jump from B.
        var intoA = b.Directions?.FirstOrDefault(d => d.ToSystemId == b.SystemA)?.Zone ?? 0;
        var intoB = b.Directions?.FirstOrDefault(d => d.ToSystemId == b.SystemB)?.Zone ?? 0;
        return new MapBridgeLine(b.SystemA, b.SystemB, string.Format(MapText.BridgeTitle, a, z),
                                 string.Join("\n", lines), Complete: !b.FromEsi || b.BothEnds || b.IsManual,
                                 ZoneFrom: intoA, ZoneTo: intoB);
    }).ToList();

    private async Task LiveLoopAsync(CancellationToken ct)
    {
        var overlayDue = AppClock.UtcNow + OverlayEvery;
        var pagesDue   = AppClock.UtcNow + PageEvery;
        await ReloadCampaignsAsync();
        await ReloadBridgesAsync();
        await ReloadSkyhooksAsync();
        using var timer = new PeriodicTimer(LiveEvery);
        do
        {
            try
            {
                // Who is where arrives by subscription (OnIntelChanged); this loop keeps the slower
                // things: the alert zone, the system pages, and the overlays.
                await RefreshZoneAsync(ct);
                if (AppClock.UtcNow >= _skyhookMarksDue) await ReloadSkyhooksAsync();

                if (AppClock.UtcNow >= pagesDue)
                {
                    pagesDue = AppClock.UtcNow + PageEvery;
                    // Only a page on screen: a tab behind another one is refreshed when it is
                    // next shown, rather than read every 30 s for nobody.
                    var pages = await OnUi.InvokeAsync(() =>
                        AllTabs.OfType<SystemTabViewModel>().Where(t => t.IsSelected).Select(t => t.Page).ToList());
                    foreach (var page in pages) await Task.Run(page.RefreshAsync, ct);
                }

                if (AppClock.UtcNow >= overlayDue)
                {
                    overlayDue = AppClock.UtcNow + OverlayEvery;
                    var maps = await OnUi.InvokeAsync(() =>
                        AllTabs.OfType<UniverseTabViewModel>().Select(t => t.Map).ToList());
                    // ⚠️ Off the UI thread. SQLite's async calls complete inline, so awaited from
                    // here a 30-day kill count would hold the window still once a minute; the
                    // overlay publishes its result back to the UI thread itself.
                    foreach (var map in maps) await Task.Run(map.RefreshLiveOverlayAsync, ct);
                    await ReloadBridgesAsync();
                    await ReloadHolesAsync();
                    await ReloadCampaignsAsync();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                // A failed read leaves the marks as they were and the next tick tries again: the
                // map is a view and must not stop because one read did. Logged once per distinct
                // failure, not every five seconds.
                if (ex.Message != _lastLiveError)
                {
                    _lastLiveError = ex.Message;
                    _errors?.Log(nameof(MapToolViewModel), "live map", ex);
                }
            }
        }
        while (await WaitAsync(timer, ct));
    }

    private string? _lastLiveError;

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    // ── Thera and Turnur ─────────────────────────────────────────────────────

    private IReadOnlyList<EveConsole.Models.EveScoutConnection> _holeList = [];
    private IReadOnlyList<EveConsole.Models.EveScoutStorm>      _stormList = [];
    private readonly NewestRead _holeReads = new();   // as _bridgeReads

    /// <summary>Reads the stored EVE-Scout list and puts it on every map. Off, or empty: no marks.</summary>
    public async Task ReloadHolesAsync()
    {
        if (_eveScout is null) return;
        try
        {
            var started = _holeReads.Start();
            var enabled = _eveScout.Enabled;
            var list   = enabled ? await Task.Run(() => _eveScout.GetOpenAsync(CancellationToken.None), CancellationToken.None) : [];
            var storms = enabled ? await Task.Run(() => _eveScout.GetStormsAsync(CancellationToken.None), CancellationToken.None) : [];
            await OnUi.InvokeAsync(() =>
            {
                if (!_holeReads.Take(started)) return;
                _holeList  = list;
                _stormList = storms;
                foreach (var tab in AllTabs.OfType<UniverseTabViewModel>()) tab.ApplyHoles(list, storms, enabled);
            });
        }
        catch (Exception ex) { _errors?.Log(nameof(MapToolViewModel), "wormholes", ex); }
    }

    /// <summary>
    /// Storm marks for one map: a ⚡ on each system with a storm, and on each region holding any,
    /// for the zoomed-out tier. The storm's own name is EVE-Scout's (English).
    /// </summary>
    internal static Dictionary<int, MapHoleMark> BuildStorms(IReadOnlyList<EveConsole.Models.EveScoutStorm> storms, MapGraph graph)
    {
        var marks = new Dictionary<int, MapHoleMark>();
        if (storms.Count == 0) return marks;
        var nodes   = graph.Nodes.Where(n => !n.IsRegion || !graph.IsContinuous).GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        var regions = graph.Nodes.Where(n => n.IsRegion && graph.IsContinuous).GroupBy(n => n.RegionId).ToDictionary(g => g.Key, g => g.First());

        foreach (var g in storms.GroupBy(s => s.SystemId))
            if (nodes.TryGetValue(g.Key, out var node))
                marks[g.Key] = new MapHoleMark("⚡", string.Format(MapText.StormTitle, node.Label),
                    string.Join("\n", g.Select(StormLine)));

        foreach (var region in regions.Values)
        {
            var inside = storms.Where(s => nodes.TryGetValue(s.SystemId, out var n) && n.RegionId == region.RegionId).ToList();
            if (inside.Count == 0) continue;
            marks[region.Id] = new MapHoleMark("⚡", string.Format(MapText.StormRegionTitle, region.Label),
                string.Join("\n", inside.Select(s => string.Format(MapText.HoleRegionLine,
                    SdeNames.SolarSystem(s.SystemId, s.SystemName), s.DisplayName))));
        }
        return marks;
    }

    /// <summary>One storm, as its hover and the system page say it.</summary>
    internal static string StormLine(EveConsole.Models.EveScoutStorm s) =>
        string.Format(MapText.StormLine, s.DisplayName, s.HoursInSystem);

    /// <summary>The largest ship a hole takes, in the interface language (EVE-Scout's size word).</summary>
    internal static string HoleSize(string size) => size.ToLowerInvariant() switch
    {
        "small"   => MapText.ShipSizeSmall,
        "medium"  => MapText.ShipSizeMedium,
        "large"   => MapText.ShipSizeLarge,
        "xlarge"  => MapText.ShipSizeXLarge,
        "capital" => MapText.ShipSizeCapital,
        _         => size,
    };

    /// <summary>How long a hole has left, in whole hours; "" when EVE-Scout does not say.</summary>
    internal static string HoleLeft(DateTimeOffset? expires) =>
        expires is not { } end ? ""
        : (end - AppClock.UtcNow).TotalHours < 1 ? MapText.HoleUnderHour
        : string.Format(MapText.HoleHoursLeft, (int)(end - AppClock.UtcNow).TotalHours);

    /// <summary>
    /// What a system page shows from the map: the system's Ansiblex zone, its jump bridges, its
    /// Thera and Turnur holes, and who is placed there now. From what the map already holds
    /// where it can; the zones are the bridge service's, cached half an hour.
    /// </summary>
    public async Task<SystemMapExtras> LoadExtrasAsync(int systemId, CancellationToken ct)
    {
        SystemZone? zone = null;
        IReadOnlyList<JumpBridge> bridges = [];
        if (_bridges is not null)
        {
            var zones = await Task.Run(() => _bridges.GetZonesAsync(ct), ct);
            zone = zones.TryGetValue(systemId, out var z) ? z : null;
            var list = _bridgeList ?? await Task.Run(() => _bridges.GetAsync(ct), ct);
            bridges = [.. list.Bridges.Where(b => b.SystemA == systemId || b.SystemB == systemId)];
        }
        var holes  = _holeList.Where(c => c.HubSystemId == systemId || c.OtherSystemId == systemId).ToList();
        var storms = _stormList.Where(s => s.SystemId == systemId).ToList();
        var fights = _campaignList.Where(c => c.SystemId == systemId).ToList();
        var live   = _snapshot;
        // Not waited for long: the rest of the page's lines come with this, and the next refresh has what came late.
        if (_skyhooks is not null)
            await Task.WhenAny(Task.Run(() => _skyhooks.GetAsync(CancellationToken.None), CancellationToken.None), Task.Delay(TimeSpan.FromSeconds(3), ct));
        var hooks = _skyhooks?.Last.Current(AppClock.UtcNow).Where(s => s.SystemId == systemId).ToList();
        return new SystemMapExtras(zone, bridges, holes,
            live?.Hostiles.GetValueOrDefault(systemId),
            live?.Own.GetValueOrDefault(systemId) ?? [], storms, fights, hooks);
    }

    /// <summary>
    /// The marks and lines for one map: a mark on every system with a hole to Thera or Turnur,
    /// one on Turnur listing all of its own, a summary on each region for the zoomed-out tier, and
    /// a line from Turnur to each system — Thera is in wormhole space, off the map, so its holes
    /// are marks only.
    /// </summary>
    internal static (Dictionary<int, MapHoleMark> Marks, List<MapHoleLink> Links) BuildHoles(
        IReadOnlyList<EveConsole.Models.EveScoutConnection> holes, MapGraph graph)
    {
        var marks = new Dictionary<int, MapHoleMark>();
        var links = new List<MapHoleLink>();
        if (holes.Count == 0) return (marks, links);

        var nodes   = graph.Nodes.Where(n => !n.IsRegion || !graph.IsContinuous).GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        var regions = graph.Nodes.Where(n => n.IsRegion && graph.IsContinuous).GroupBy(n => n.RegionId).ToDictionary(g => g.Key, g => g.First());
        var now     = AppClock.UtcNow;

        static bool IsThera(EveConsole.Models.EveScoutConnection c) => c.HubSystemId == 31000005;   // Thera
        static string Glyph(IEnumerable<EveConsole.Models.EveScoutConnection> cs) =>
            (cs.Any(IsThera) ? "Θ" : "") + (cs.Any(c => !IsThera(c)) ? "T" : "");
        string Hub(EveConsole.Models.EveScoutConnection c) => SdeNames.SolarSystem(c.HubSystemId, c.HubSystemName);
        string Other(EveConsole.Models.EveScoutConnection c) => SdeNames.SolarSystem(c.OtherSystemId, c.OtherSystemName);
        string Size(string s) => HoleSize(s);
        string Left(EveConsole.Models.EveScoutConnection c) => HoleLeft(c.ExpiresAt);

        // Each system with holes: what they are, seen from that system.
        foreach (var g in holes.GroupBy(c => c.OtherSystemId))
        {
            if (!nodes.TryGetValue(g.Key, out var node)) continue;
            marks[g.Key] = new MapHoleMark(Glyph(g), string.Format(MapText.HoleTitle, node.Label),
                string.Join("\n", g.Select(c => string.Format(MapText.HoleLine, Hub(c), c.OtherSignature, c.HubSignature, Size(c.MaxShipSize), Left(c)))));
        }

        // The hubs the map shows (Turnur): every hole out of it, and a line to each.
        foreach (var g in holes.GroupBy(c => c.HubSystemId))
        {
            if (!nodes.TryGetValue(g.Key, out var hub)) continue;
            marks[g.Key] = new MapHoleMark(Glyph(g), string.Format(MapText.HoleHubTitle, hub.Label, g.Count()),
                string.Join("\n", g.Select(c => string.Format(MapText.HoleHubLine, Other(c),
                    c.OtherRegionId is int rid ? SdeNames.Region(rid, c.OtherRegionName) : c.OtherRegionName,
                    c.HubSignature, c.OtherSignature, Size(c.MaxShipSize), Left(c)))));
            foreach (var c in g)
                if (nodes.ContainsKey(c.OtherSystemId)) links.Add(new MapHoleLink(g.Key, c.OtherSystemId));
        }

        // Regions, for the zoomed-out tier: which of their systems have holes.
        foreach (var region in regions.Values)
        {
            var inside = holes.Where(c => nodes.TryGetValue(c.OtherSystemId, out var n) && n.RegionId == region.RegionId).ToList();
            if (inside.Count == 0) continue;
            marks[region.Id] = new MapHoleMark(Glyph(inside), string.Format(MapText.HoleRegionTitle, region.Label),
                string.Join("\n", inside.Select(c => string.Format(MapText.HoleRegionLine, Other(c), Hub(c)))));
        }
        return (marks, links);
    }

    // ── Markers from a snapshot ──────────────────────────────────────────────

    /// <summary>Most pilots listed in one hover. The rest are counted, not named.</summary>
    private const int MaxListed = 20;

    /// <summary>
    /// The marks for one map: a system's own, and on each region the sum of its systems, so the
    /// zoomed-out map still says where somebody is.
    /// </summary>
    internal static Dictionary<int, MapMarkers> BuildMarkers(LiveMapSnapshot live, MapGraph graph)
    {
        var nodes   = graph.Nodes.Where(n => !n.IsRegion || !graph.IsContinuous).ToDictionary(n => n.Id);
        var regions = graph.Nodes.Where(n => n.IsRegion && graph.IsContinuous).ToDictionary(n => n.RegionId);
        var result  = new Dictionary<int, MapMarkers>();

        var now      = live.At;
        var officers = live.Officers ?? new Dictionary<int, IReadOnlyList<OfficerSighting>>();
        foreach (var id in live.Hostiles.Keys.Union(live.Own.Keys).Union(officers.Keys).Union(live.Clears.Keys))
        {
            if (!nodes.TryGetValue(id, out var node)) continue;

            live.Hostiles.TryGetValue(id, out var h);
            live.Own.TryGetValue(id, out var o);
            officers.TryGetValue(id, out var f);
            live.Clears.TryGetValue(id, out var clear);

            var hostileRows = h is null ? null : HostileRows(h, now);
            var ownRows     = o is null ? null : OwnRows(o);
            var officerRows = f is null ? null : OfficerRows(f, now);
            var (title, detail) = h is not null
                ? (h.Count > 0 ? string.Format(MapText.LiveHostilesTitle, h.Count, node.Label) : string.Format(MapText.LiveFactsTitle, node.Label),
                   hostileRows is null ? null : string.Join("\n", hostileRows.Select(r => r.Text)))
                : clear is not null
                ? (string.Format(MapText.LiveClearTitle, node.Label), string.Format(MapText.LiveClearDetail, Ago(clear.At, now)))
                : ((string?)null, (string?)null);
            result[id] = new MapMarkers(
                h?.Count ?? 0, title, detail,
                o?.Count ?? 0,
                o is null ? null : string.Format(MapText.LiveOwnTitle, o.Count, node.Label),
                ownRows is null ? null : string.Join("\n", ownRows.Select(r => r.Text)),
                hostileRows, ownRows,
                Reported: h is { Facts: not null } || h is { Count: 0 },
                Officers:      f?.Count ?? 0,
                OfficerTitle:  f is null ? null : string.Format(MapText.LiveOfficersTitle, f.Count, node.Label),
                OfficerDetail: officerRows is null ? null : string.Join("\n", officerRows.Select(r => r.Text)),
                OfficerRows:   officerRows,
                State:     h is not null ? StateOf(h) : clear is not null ? MapMarkState.Clear : MapMarkState.Hostile,
                // "!" with nobody counted keeps the theme's danger colour: there is nobody to take a tier from.
                Tint:      h is null || h.Count == 0 ? null : IntelTierColors.Colour(h.Tier),
                Freshness: h?.Freshness ?? clear?.Freshness ?? 1.0);
        }

        // Regions: the sum, and which systems it is in.
        foreach (var region in regions.Values)
        {
            var hostile = live.Hostiles.Values
                .Where(h => nodes.TryGetValue(h.SystemId, out var n) && n.RegionId == region.RegionId)
                .OrderByDescending(h => h.Count).ToList();
            var own = live.Own
                .Where(kv => nodes.TryGetValue(kv.Key, out var n) && n.RegionId == region.RegionId)
                .OrderByDescending(kv => kv.Value.Count).ToList();
            var spawns = officers
                .Where(kv => nodes.TryGetValue(kv.Key, out var n) && n.RegionId == region.RegionId)
                .OrderByDescending(kv => kv.Value.Max(o => o.LastKill)).ToList();
            if (hostile.Count == 0 && own.Count == 0 && spawns.Count == 0) continue;

            var hCount = hostile.Sum(h => h.Count);
            var counted = hostile.Where(h => h.Count > 0).ToList();
            var oCount = own.Sum(kv => kv.Value.Count);
            var fCount = spawns.Sum(kv => kv.Value.Count);
            result[region.Id] = new MapMarkers(
                hCount,
                hCount == 0 ? null : string.Format(MapText.LiveHostilesTitle, hCount, region.Label),
                hCount == 0 ? null : string.Join("\n", hostile.Take(MaxListed)
                    .Select(h => string.Format(MapText.LiveSystemCount, nodes[h.SystemId].Label, h.Count))),
                oCount,
                oCount == 0 ? null : string.Format(MapText.LiveOwnTitle, oCount, region.Label),
                oCount == 0 ? null : string.Join("\n", own.Take(MaxListed)
                    .Select(kv => string.Format(MapText.LiveSystemCount, nodes[kv.Key].Label, kv.Value.Count))),
                Officers:      fCount,
                OfficerTitle:  fCount == 0 ? null : string.Format(MapText.LiveOfficersTitle, fCount, region.Label),
                OfficerDetail: fCount == 0 ? null : string.Join("\n", spawns.Take(MaxListed)
                    .SelectMany(kv => kv.Value.Select(o => string.Format(MapText.LiveOfficerRegionLine,
                        nodes[kv.Key].Label, o.Name, Ago(o.LastKill, now))))),
                // The region's mark: the worst tier in it, as fresh as its freshest news, hollow only when
                // every count in it is no visual.
                State:     counted.Count > 0 && counted.All(h => h.State == IntelSystemState.NoVisual) ? MapMarkState.NoVisual : MapMarkState.Hostile,
                Tint:      counted.Count == 0 ? null : IntelTierColors.Colour(counted.Min(h => h.Tier)),
                Freshness: counted.Count == 0 ? 1.0 : counted.Max(h => h.Freshness));
        }

        return result;
    }

    private static MapMarkState StateOf(SystemHostiles h) => h.State switch
    {
        IntelSystemState.NoVisual  => MapMarkState.NoVisual,
        IntelSystemState.FlagsOnly => MapMarkState.FlagsOnly,
        IntelSystemState.Clear     => MapMarkState.Clear,
        _                          => h.Count > 0 ? MapMarkState.Hostile : MapMarkState.FlagsOnly,
    };

    /// <summary>
    /// The camped gates for one map: each active camp on the line of its gate, in the worst tier among its
    /// campers, fading as it ages, with a hover saying where, how many kills, when the last, and what the
    /// campers brought.
    /// </summary>
    internal static List<MapCampMark> BuildCamps(LiveMapSnapshot live, MapGraph graph)
    {
        var nodes = graph.Nodes.Where(n => !n.IsRegion || !graph.IsContinuous).GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        var marks = new List<MapCampMark>();
        foreach (var c in live.Camps)
        {
            if (!nodes.TryGetValue(c.SystemId, out var node)) continue;
            var gate = nodes.TryGetValue(c.GateSystemId, out var far) ? far.Label
                     : live.Intel?.SystemName(c.GateSystemId) ?? c.GateSystemId.ToString(CultureInfo.InvariantCulture);
            var lines = new List<string>
            {
                string.Format(MapText.CampKillsLine, c.Camp.KillMailIds.Count, Ago(c.Camp.LastKill, live.At), c.Camp.Attackers.Count),
                string.Format(MapText.LiveTierLine, IntelWords.TierName(c.Tier)),
            };
            if (IntelWords.Flags(0, c.Camp) is { Length: > 0 } flags) lines.Add(flags);
            marks.Add(new MapCampMark(c.SystemId, c.GateSystemId, c.Camp.KillMailIds.Count, IntelTierColors.Colour(c.Tier), c.Freshness,
                                      string.Format(MapText.CampTitle, gate, node.Label), string.Join("\n", lines)));
        }
        return marks;
    }

    /// <summary>
    /// The reported directions for one map: solid from where pilots came from to where they were seen,
    /// dashed from there to where they were said to be heading; in the report's worst tier, fading with it.
    /// Newest first, and capped only after keeping the arrows with both ends on this map: capped first, a
    /// region's map lost its own arrows to newer reports elsewhere. A region's map keeps the newest
    /// <see cref="IntelMapView.MaxArrows"/>; the whole-universe map keeps more, and its canvas draws the
    /// newest <see cref="IntelMapView.MaxArrows"/> of those on screen.
    /// </summary>
    internal static List<MapIntelArrow> BuildArrows(LiveMapSnapshot live, MapGraph graph)
    {
        var nodes = graph.Nodes.Where(n => !n.IsRegion || !graph.IsContinuous).GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        string Name(int id) => nodes.TryGetValue(id, out var n) ? n.Label
                             : live.Intel?.SystemName(id) ?? id.ToString(CultureInfo.InvariantCulture);
        var cap = graph.IsContinuous ? IntelMapView.MaxArrowsListed : IntelMapView.MaxArrows;
        var arrows = new List<MapIntelArrow>();
        foreach (var a in live.Arrows)
        {
            if (arrows.Count >= cap) break;
            if (!nodes.ContainsKey(a.FromSystemId) || !nodes.ContainsKey(a.ToSystemId)) continue;
            var e = a.Event;
            var who = e.Pilots.Select(p => p.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Take(5).ToList();
            var lines = new List<string>
            {
                a.Heading ? string.Format(MapText.ArrowHeadingLine, Name(a.FromSystemId), Name(a.ToSystemId), Ago(a.At, live.At))
                          : string.Format(MapText.ArrowMoveLine, Name(a.FromSystemId), Name(a.ToSystemId), Ago(a.At, live.At)),
            };
            if (who.Count > 0) lines.Add(string.Join(", ", who));
            if (e.Count > 0) lines.Add(string.Format(MapText.LiveUnidentified, e.Count));
            if (!string.IsNullOrWhiteSpace(e.Message)) lines.Add(e.Message!);
            arrows.Add(new MapIntelArrow(a.FromSystemId, a.ToSystemId, a.Heading, IntelTierColors.Colour(a.Tier), a.Freshness,
                string.Format(a.Heading ? MapText.ArrowHeadingTitle : MapText.ArrowMoveTitle, Name(a.FromSystemId), Name(a.ToSystemId)),
                string.Join("\n", lines)));
        }
        return arrows;
    }

    /// <summary>
    /// A hover's lines for one system's officer spawns: who, and when it last killed — in EVE time
    /// to the minute and how long ago, since freshness is the whole question: officers despawn
    /// at downtime, and one that killed an hour ago is a better lead than one from this morning.
    /// Each line carries the officer's type, so its picture goes in front.
    /// </summary>
    private static List<MapMarkRow> OfficerRows(IReadOnlyList<OfficerSighting> officers, DateTimeOffset now) =>
        officers.Take(MaxListed).Select(o => new MapMarkRow(
            string.Format(MapText.LiveOfficerLine, o.Name,
                o.LastKill.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Ago(o.LastKill, now), o.VictimShip ?? MapText.LiveShipUnknown, o.Kills),
            ShipTypeId: o.TypeId, ShipAt: 0)).ToList();

    /// <summary>
    /// The NPC marks for one map: ♦ rat activity, and the NPC capitals of the classes
    /// <paramref name="kinds"/> lets through. A system's own, and on each region which of its
    /// systems have them. Built apart from the other live marks so the map's switches apply to the
    /// counts and hovers, not only to whether a tag is drawn.
    /// </summary>
    internal static Dictionary<int, MapNpcMarks> BuildNpcMarks(LiveMapSnapshot live, MapGraph graph,
        bool diamondsOn, IReadOnlySet<NpcCapitalKind> kinds)
    {
        var nodes   = graph.Nodes.Where(n => !n.IsRegion || !graph.IsContinuous).ToDictionary(n => n.Id);
        var regions = graph.Nodes.Where(n => n.IsRegion && graph.IsContinuous).ToDictionary(n => n.RegionId);
        var result  = new Dictionary<int, MapNpcMarks>();
        var now     = live.At;

        var diamonds = diamondsOn && live.Diamonds is { } d ? d : new Dictionary<int, IReadOnlyList<DiamondActivity>>();
        var capitals = (live.Capitals ?? new Dictionary<int, IReadOnlyList<NpcCapitalSighting>>())
            .Select(kv => (kv.Key, List: (IReadOnlyList<NpcCapitalSighting>)kv.Value.Where(c => kinds.Contains(c.Kind)).ToList()))
            .Where(x => x.List.Count > 0)
            .ToDictionary(x => x.Key, x => x.List);

        foreach (var id in diamonds.Keys.Union(capitals.Keys))
        {
            if (!nodes.TryGetValue(id, out var node)) continue;
            diamonds.TryGetValue(id, out var runs);
            capitals.TryGetValue(id, out var caps);

            var dRows = runs is null ? null : DiamondRows(runs, now);
            var cRows = caps is null ? null : CapitalRows(caps, now);
            var kills = runs?.Sum(r => r.Kills) ?? 0;
            result[id] = new MapNpcMarks(
                kills,
                runs is null ? null : string.Format(MapText.LiveDiamondTitle, node.Label, kills),
                dRows is null ? null : string.Join("\n", dRows.Select(r => r.Text)), dRows,
                caps is null ? null : CapitalGlyph(caps.Max(c => c.Kind)),
                caps is null ? null : string.Format(MapText.LiveCapitalsTitle, caps.Count, node.Label),
                cRows is null ? null : string.Join("\n", cRows.Select(r => r.Text)), cRows);
        }

        // Regions: which of their systems, so the zoomed-out map still says where.
        foreach (var region in regions.Values)
        {
            bool Inside(int systemId) => nodes.TryGetValue(systemId, out var n) && n.RegionId == region.RegionId;
            var dIn = diamonds.Where(kv => Inside(kv.Key)).OrderByDescending(kv => kv.Value.Max(r => r.Last)).ToList();
            var cIn = capitals.Where(kv => Inside(kv.Key)).OrderByDescending(kv => kv.Value.Max(c => c.LastKill)).ToList();
            if (dIn.Count == 0 && cIn.Count == 0) continue;

            var kills = dIn.SelectMany(kv => kv.Value).Sum(r => r.Kills);
            var hulls = cIn.Sum(kv => kv.Value.Count);
            result[region.Id] = new MapNpcMarks(
                kills,
                dIn.Count == 0 ? null : string.Format(MapText.LiveDiamondTitle, region.Label, kills),
                dIn.Count == 0 ? null : string.Join("\n", dIn.Take(MaxListed).SelectMany(kv => kv.Value.Select(r =>
                    string.Format(MapText.LiveDiamondRegionLine, nodes[kv.Key].Label, r.Faction, r.Kills, Ago(r.Last, now))))),
                null,
                cIn.Count == 0 ? null : CapitalGlyph(cIn.SelectMany(kv => kv.Value).Max(c => c.Kind)),
                cIn.Count == 0 ? null : string.Format(MapText.LiveCapitalsTitle, hulls, region.Label),
                cIn.Count == 0 ? null : string.Join("\n", cIn.Take(MaxListed).SelectMany(kv => kv.Value.Select(c =>
                    string.Format(MapText.LiveCapitalRegionLine, nodes[kv.Key].Label, c.Name, Ago(c.LastKill, now))))),
                null);
        }
        return result;
    }

    /// <summary>The capital tag's letter: the biggest class seen.</summary>
    private static string CapitalGlyph(NpcCapitalKind kind) => kind switch
    {
        NpcCapitalKind.Titan        => MapText.NpcGlyphTitan,
        NpcCapitalKind.Supercarrier => MapText.NpcGlyphSuper,
        _                           => MapText.NpcGlyphDread,
    };

    /// <summary>
    /// A hover's lines for one system's ♦ rat activity: per faction, how many players it has
    /// killed, over how long and when it last did, with the hull it was seen in most in front; then
    /// the hulls by name.
    /// </summary>
    private static List<MapMarkRow> DiamondRows(IReadOnlyList<DiamondActivity> runs, DateTimeOffset now)
    {
        var rows = new List<MapMarkRow>();
        foreach (var r in runs)
        {
            var span   = r.Last - r.First;
            var period = span.TotalHours < 24
                ? string.Format(MapText.LivePeriodHours, Math.Max(1, (int)Math.Round(span.TotalHours)))
                : string.Format(MapText.LivePeriodDays, span.TotalDays);
            var text = r.Kills == 1 && !r.Earlier
                ? string.Format(MapText.LiveDiamondLineOne, r.Faction, EveTime(r.Last), Ago(r.Last, now))
                : string.Format(r.Earlier ? MapText.LiveDiamondLineEarlier : MapText.LiveDiamondLine,
                    r.Faction, r.Kills, period, EveTime(r.First), EveTime(r.Last), Ago(r.Last, now));
            rows.Add(new MapMarkRow(text,
                ShipTypeId: r.Hulls.Count > 0 ? r.Hulls[0].TypeId : 0, ShipAt: r.Hulls.Count > 0 ? 0 : -1));
            if (r.Hulls.Count > 0)
                rows.Add(new MapMarkRow(string.Format(MapText.LiveDiamondHulls, string.Join(", ", r.Hulls.Take(8).Select(h => h.Name)))));
        }
        return rows;
    }

    /// <summary>A hover's lines for one system's NPC capitals: faction and hull, its kills here since
    /// downtime and when it last killed, its picture in front.</summary>
    private static List<MapMarkRow> CapitalRows(IReadOnlyList<NpcCapitalSighting> caps, DateTimeOffset now) =>
        caps.Take(MaxListed).Select(c => new MapMarkRow(
            string.Format(MapText.LiveCapitalLine, c.Faction, c.Name, EveTime(c.LastKill), Ago(c.LastKill, now), c.Kills),
            ShipTypeId: c.TypeId, ShipAt: 0)).ToList();

    private static string EveTime(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"12 min ago", "3 h 5 min ago" past the hour, or "2 d 4 h ago" past a day.</summary>
    internal static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var hours = (int)Math.Max(0, (now - at).TotalHours);
        if (hours >= 24) return string.Format(MapText.LiveDaysAgo, hours / 24, hours % 24);
        return AgoShort(at, now);
    }

    private static string AgoShort(DateTimeOffset at, DateTimeOffset now)
    {
        var minutes = (int)Math.Max(0, (now - at).TotalMinutes);
        return minutes == 0  ? MapText.LiveJustNow
             : minutes < 60  ? string.Format(MapText.LiveMinutesAgo, minutes)
             : string.Format(MapText.LiveHoursAgo, minutes / 60, minutes % 60);
    }

    /// <summary>A hover's lines for one system's hostiles, each carrying the pilot and ship so
    /// the map can put the portrait and the ship's icon in front of it.</summary>
    private static List<MapMarkRow> HostileRows(SystemHostiles h, DateTimeOffset now)
    {
        // When, and how it was seen, first; then what was said about the system — a spike or bubbles
        // changes how to go in.
        var said = new List<MapMarkRow> { new(string.Format(MapText.LiveNewestLine, Ago(h.NewestAt, now))) };
        if (h.State == EveConsole.Services.Intel.IntelSystemState.NoVisual) said.Add(new MapMarkRow(MapText.LiveNoVisualLine));
        if (h.Count > 0) said.Add(new MapMarkRow(string.Format(MapText.LiveTierLine, IntelWords.TierName(h.Tier))));
        if (h.Facts is { } facts) said.Add(new MapMarkRow(facts));
        var rows = said.Concat(h.Pilots.Take(MaxListed).Select(p =>
        {
            var ship    = p.Ship is { Length: > 0 } s ? s : MapText.LiveShipUnknown;
            var minutes = (int)Math.Max(0, (now - p.At).TotalMinutes);
            var ago     = minutes == 0 ? MapText.LiveJustNow : string.Format(MapText.LiveMinutesAgo, minutes);
            var source  = p.FromKillmail ? MapText.LiveSourceKillmail
                        : p.NoVisual     ? MapText.LiveSourceIntelNoVisual
                        :                  MapText.LiveSourceIntel;
            var (text, at) = WithShipAt(MapText.LiveHostileLine, ship, p.Name, ShipMark, ago, source);
            return new MapMarkRow(text, p.CharacterId, p.ShipTypeId ?? 0, at, p.CorporationId, p.AllianceId);
        })).ToList();

        if (h.Pilots.Count > MaxListed)
            rows.Add(new MapMarkRow(string.Format(MapText.LiveMore, h.Pilots.Count - MaxListed)));
        if (h.Unidentified > 0)
            rows.Add(new MapMarkRow(string.Format(MapText.LiveUnidentified, h.Unidentified)));
        if (h.Ships is { } ships)
            rows.Add(new MapMarkRow(string.Format(MapText.LiveShipsRow, ships)));
        return rows;
    }

    private static List<MapMarkRow> OwnRows(IReadOnlyList<OwnPilot> own) => own.Take(MaxListed).Select(o =>
    {
        var ship = o.Hull is { Length: > 0 } hull
            ? (o.ShipName is { Length: > 0 } name && name != hull ? $"{hull} ({name})" : hull)
            : MapText.LiveShipUnknown;
        var where = !o.Docked            ? MapText.LiveInSpace
                  : o.Place is { } place ? string.Format(MapText.LiveDockedAt, place)
                  :                        MapText.LiveDocked;
        var (text, at) = WithShipAt(MapText.LiveOwnLine, ship, o.Name, ShipMark, where);
        return new MapMarkRow(text, o.CharacterId, o.ShipTypeId ?? 0, at, o.CorporationId, o.AllianceId);
    }).ToList();

    /// <summary>Stands in for the ship's name while a line is formatted, to find where it lands.</summary>
    private const string ShipMark = "\u0001";

    /// <summary>
    /// Formats a hover line and says where the ship's name starts in it, so the map can put the
    /// ship's icon just before the name. Found by formatting with a mark in the name's place — a
    /// translation may put the words in any order.
    /// </summary>
    private static (string Text, int ShipAt) WithShipAt(string format, string ship, params object[] args)
    {
        var marked = string.Format(format, args);
        var at     = marked.IndexOf(ShipMark, StringComparison.Ordinal);
        return (marked.Replace(ShipMark, ship), at);
    }
}

/// <summary>One side of the map tool: a strip of tabs and the one on show.</summary>
public sealed class MapPaneViewModel(MapToolViewModel tool, bool isRight) : ReactiveObject
{
    public MapToolViewModel Tool    { get; } = tool;
    public bool             IsRight { get; } = isRight;

    public ObservableCollection<MapTabViewModel> Tabs { get; } = [];

    private MapTabViewModel? _selectedTab;
    public MapTabViewModel? SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (_selectedTab is not null) _selectedTab.IsSelected = false;
            this.RaiseAndSetIfChanged(ref _selectedTab, value);
            if (value is not null) value.IsSelected = true;
        }
    }

    private bool _isActive;
    public bool IsActive
    {
        get => _isActive;
        set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }
}

/// <summary>A tab of the map tool: a map, or a system's page.</summary>
public abstract class MapTabViewModel : ReactiveObject
{
    protected MapTabViewModel(MapToolViewModel tool)
    {
        Tool          = tool;
        CloseCommand  = ReactiveCommand.Create(() => Tool.CloseTab(this));
        SelectCommand = ReactiveCommand.Create(() => { Tool.SelectedTab = this; });
    }

    public MapToolViewModel  Tool { get; }
    public MapPaneViewModel  Pane { get; internal set; } = null!;

    public abstract string TabTitle { get; }

    /// <summary>A map tab or a system tab, for the glyph in front of the title.</summary>
    public abstract string TabGlyph { get; }

    public ReactiveCommand<Unit, Unit> CloseCommand  { get; }
    public ReactiveCommand<Unit, Unit> SelectCommand { get; }

    /// <summary>Called once the tab has been closed: what it started, it stops.</summary>
    public virtual void OnClosed() { }

    /// <summary>When this tab was last selected, in selections (see MapToolViewModel).</summary>
    public long LastActive { get; internal set; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }
}

/// <summary>A whole map of New Eden, with its own overlay and zoom.</summary>
public sealed class UniverseTabViewModel : MapTabViewModel
{
    public UniverseTabViewModel(MapToolViewModel tool, UniverseViewModel map) : base(tool)
    {
        Map = map;
        map.WhenAnyValue(m => m.Title).Subscribe(_ => this.RaisePropertyChanged(nameof(TabTitle)));
        // The alert zone is read only while some map shows it: switched on, it is read at once.
        map.AlertZonesWanted = tool.ZoneWanted;
        map.SkyhooksWanted   = () => _ = tool.ReloadSkyhooksAsync();
        if (tool.HasRoutes) map.AddRouteStop = n => tool.AddRouteStop(n.Id, n.Name, n.RegionLabel);

        // A map that arrives after the marks were read (the graph loads a moment after the tab
        // opens) gets them as soon as it can place them.
        map.WhenAnyValue(m => m.Graph).Where(g => g is not null)
           .Subscribe(_ =>
           {
               if (_live is { } live) ApplyLive(live);
               if (_holes is { } holes) ApplyHoles(holes, _storms, Map.HolesAvailable);
               ApplyCampaigns(_campaigns, Map.CampaignsAvailable);
               ApplySkyhooks(_skyhooks, Map.SkyhooksAvailable);
           });

        // Any NPC switch rebuilds the NPC marks at once, rather than at the next refresh.
        map.WhenAnyValue(m => m.ShowDiamonds, m => m.ShowNpcCapitals, m => m.ShowNpcTitans,
                         m => m.ShowNpcSupers, m => m.ShowNpcDreads)
           .Skip(1)
           .Subscribe(_ => ApplyNpcSwitches());
    }

    public UniverseViewModel Map { get; }

    public override string TabTitle => Map.Title;
    public override string TabGlyph => "◎";

    private LiveMapSnapshot? _live;
    private IReadOnlyList<EveConsole.Models.EveScoutConnection>? _holes;
    private IReadOnlyList<EveConsole.Models.EveScoutStorm>       _storms = [];

    private IReadOnlyList<SovCampaign> _campaigns = [];

    /// <summary>Puts the sovereignty campaigns on this map, as soon as it can place them. UI thread.</summary>
    public void ApplyCampaigns(IReadOnlyList<SovCampaign> campaigns, bool available)
    {
        _campaigns = campaigns;
        Map.CampaignsAvailable = available;
        if (Map.Graph is { } graph) Map.Campaigns = MapToolViewModel.BuildCampaigns(campaigns, graph);
    }

    private RaidableSkyhookList _skyhooks = RaidableSkyhookList.Empty;

    /// <summary>Puts the skyhooks that can be raided on this map, as soon as it can place them. UI thread.</summary>
    public void ApplySkyhooks(RaidableSkyhookList list, bool available)
    {
        _skyhooks = list;
        var now = AppClock.UtcNow;
        Map.SkyhooksAvailable = available;
        Map.SkyhookSummary    = SkyhookText.Summary(list, now);
        Map.SkyhookWarning    = SkyhookText.Warning(list, now);
        if (Map.Graph is { } graph) Map.Skyhooks = SkyhookText.Marks(list, graph, now);
    }

    /// <summary>Puts Thera and Turnur's holes and the storms on this map, as soon as it can place
    /// them. UI thread.</summary>
    public void ApplyHoles(IReadOnlyList<EveConsole.Models.EveScoutConnection> holes,
                           IReadOnlyList<EveConsole.Models.EveScoutStorm> storms, bool available)
    {
        _holes  = holes;
        _storms = storms;
        Map.HolesAvailable = available;
        if (Map.Graph is { } graph)
        {
            var (marks, links) = MapToolViewModel.BuildHoles(holes, graph);
            Map.Holes     = marks;
            Map.HoleLinks = links;
            Map.Storms    = MapToolViewModel.BuildStorms(storms, graph);
        }
    }

    /// <summary>Draws a snapshot on this map. UI thread.</summary>
    public void ApplyLive(LiveMapSnapshot live)
    {
        _live = live;
        if (Map.Graph is not { } graph) return;
        Map.Markers     = MapToolViewModel.BuildMarkers(live, graph);
        Map.NpcMarks    = MapToolViewModel.BuildNpcMarks(live, graph, Map.ShowDiamonds, Map.NpcCapitalKinds);
        Map.CampedGates = MapToolViewModel.BuildCamps(live, graph);
        Map.IntelArrows = MapToolViewModel.BuildArrows(live, graph);
    }

    /// <summary>The NPC marks again with the map's switches as they are now. UI thread.</summary>
    private void ApplyNpcSwitches()
    {
        if (_live is { } live && Map.Graph is { } graph)
            Map.NpcMarks = MapToolViewModel.BuildNpcMarks(live, graph, Map.ShowDiamonds, Map.NpcCapitalKinds);
    }
}



/// <summary>The capital jump planner, moved into the map tool from a tool of its own.</summary>
public sealed class JumpPlannerTabViewModel : MapTabViewModel
{
    private readonly IDisposable _follow;

    public JumpPlannerTabViewModel(MapToolViewModel tool, JumpPlannerViewModel planner) : base(tool)
    {
        Planner = planner;
        // The planner publishes its finished route as MapRoute (null when cleared); the maps
        // follow it, and Show on map. The planner outlives the tab, so a route planned before is
        // shown again when the tab is reopened.
        _follow = planner.WhenAnyValue(p => p.MapRoute, p => p.ShowOnMap)
                         .Subscribe(_ => OnUi.Post(Push));
    }

    public JumpPlannerViewModel Planner { get; }

    private void Push()
    {
        var legs = Planner.Legs;
        if (!Planner.ShowOnMap || Planner.MapRoute is null || legs.Count == 0)
        {
            Tool.SetRoute(this, null);
            return;
        }
        // Every leg is a jump drive's: dashed all the way.
        var steps = new List<MapRouteStep> { new(legs[0].FromSystemId, legs[0].FromRegionId, false) };
        steps.AddRange(legs.Select(l => new MapRouteStep(l.ToSystemId, l.ToRegionId, true)));
        Tool.SetRoute(this, steps);
    }

    public override void OnClosed() => _follow.Dispose();

    public override string TabTitle => MapText.JumpPlannerTab;
    public override string TabGlyph => "⤴";
}

/// <summary>One system's page.</summary>
public sealed class SystemTabViewModel : MapTabViewModel
{
    public SystemTabViewModel(MapToolViewModel tool, SystemPageViewModel page, int systemId) : base(tool)
    {
        Page     = page;
        SystemId = systemId;
        page.WhenAnyValue(p => p.Name).Subscribe(_ => this.RaisePropertyChanged(nameof(TabTitle)));
        this.WhenAnyValue(t => t.IsSelected).Skip(1).Where(s => s)
            .Subscribe(shown => _ = Task.Run(page.RefreshAsync));
    }

    public SystemPageViewModel Page     { get; }
    public int                 SystemId { get; }

    public override string TabTitle => Page.Name.Length > 0 ? Page.Name : MapText.StatusLoadingSystem;
    public override string TabGlyph => "●";

    public async Task LoadAsync()
    {
        try { await Page.LoadAsync(SystemId); }
        catch
        {
            // The page reports its own failures in its status; a tab must not take the app down.
        }
    }

    public override string ToString() => TabTitle;
}
