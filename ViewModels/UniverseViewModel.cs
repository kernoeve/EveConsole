using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using EveConsole.Controls;
using EveConsole.Services;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

public enum MapLevel { Universe, Region, System }

/// <summary>One hop in the "Universe › The Forge › Jita" trail.</summary>
public class CrumbVm : ReactiveObject
{
    public string                      Text      { get; }
    public ReactiveCommand<Unit, Unit> GoCommand { get; }
    public bool                        IsLast    { get; }

    public CrumbVm(string text, bool isLast, Func<Task> go)
    {
        Text      = text;
        IsLast    = isLast;
        GoCommand = ReactiveCommand.CreateFromTask(go);
        GoCommand.ThrownExceptions.Subscribe(_ => { });
    }
}

/// <summary>
/// One map overlay. <see cref="Key"/> is what is saved and switched on; <see cref="Label"/> is
/// what the pick list shows, in the interface's language.
///
/// <para>⚠️ <see cref="Name"/> stays English. It is what the AI agent asks for an overlay by
/// (set_map_overlay, matched in MainWindowViewModel) and what the reply to the model names, and
/// the model works in English whatever the interface language — matched against the label, the
/// agent would find no overlay at all once the interface is translated.</para>
/// </summary>
public class OverlayModeVm(string label, string key, string name)
{
    public string Label { get; } = label;
    public string Key   { get; } = key;
    public string Name  { get; } = name;
    public override string ToString() => Label;
}

/// <summary>
/// One legend row. Carries a list of swatches rather than a single colour because security is a
/// stepped ramp — showing one sample per band claimed 1.0 cyan stood for all of high sec and
/// left out the greens entirely.
/// </summary>
public class LegendEntryVm
{
    public string               Label    { get; }
    public IReadOnlyList<IBrush> Swatches { get; }

    public LegendEntryVm(string label, Color color) : this(label, [color]) { }

    public LegendEntryVm(string label, IEnumerable<Color> colors)
    {
        Label    = label;
        Swatches = colors.Select(c => (IBrush)new SolidColorBrush(c)).ToList();
    }
}

/// <summary>A label/value line in the detail pane. A named tuple will not do here — tuple
/// element names exist only at compile time, so a binding would look for Item1/Item2.</summary>
public class DetailRowVm(string label, string value)
{
    public string Label { get; } = label;
    public string Value { get; } = value;
}


public class UniverseViewModel : ReactiveObject
{
    private readonly UniverseMapService     _map;
    private readonly MapStatsService?       _stats;

    /// <summary>Remembers the overlay across sessions — the tool is normally opened to look at
    /// the same thing as last time, not to be reset to Security.</summary>
    // Local: which overlay is showing is a fact about this window, not about the map.

    /// <summary>Each claimed system's Ansiblex zone, for the Sovereignty zones overlay.</summary>
    private readonly Func<System.Threading.CancellationToken, Task<IReadOnlyDictionary<int, SystemZone>>>? _zones;

    public UniverseViewModel(
        UniverseMapService     map,
        MapStatsService?       stats = null,
        AppPreferencesService? prefs = null,
        Func<System.Threading.CancellationToken, Task<IReadOnlyDictionary<int, SystemZone>>>? zones = null)
    {
        _map   = map;
        _stats = stats;
        _zones = zones;

        // The label shown, the key saved and switched on, and the English name the AI agent asks
        // for it by (see OverlayModeVm).
        OverlayModes =
        [
            new(MapText.OverlaySecurity,              "security",       "Security"),
            new(MapText.OverlayConstellation,         "constellation",  "Constellation"),   // regions, at universe level
            new(MapText.OverlaySovereignty,           "sovereignty",    "Sovereignty"),
            new(MapText.OverlaySovereigntyAdm,        "adm",            "Sovereignty ADM"),
            // Ansiblex zones: each claimed system by its distance from its holder's capital.
            new(MapText.OverlaySovZones,              "sovzones",       "Sovereignty zones"),
            // Each claimed system by what the capsuleer's side thinks of its holder.
            new(MapText.OverlaySovStandings,          "sovstandings",   "Sovereignty standings"),
            new(MapText.OverlayIndustryManufacturing, "industry:manufacturing",                   "Industry — manufacturing"),
            new(MapText.OverlayIndustryReactions,     "industry:reaction",                        "Industry — reactions"),
            new(MapText.OverlayIndustryMeResearch,    "industry:researching_material_efficiency", "Industry — ME research"),
            new(MapText.OverlayIndustryTeResearch,    "industry:researching_time_efficiency",     "Industry — TE research"),
            new(MapText.OverlayIndustryCopying,       "industry:copying",                         "Industry — copying"),
            new(MapText.OverlayIndustryInvention,     "industry:invention",                       "Industry — invention"),
            // Ship and pod kills are counted from stored killmails, not from CCP's system_kills
            // tally. That endpoint re-reports the same kills in consecutive hourly snapshots, so
            // every window summed from it comes out roughly double — see GetKillCountsAsync.
            // Jumps and NPC kills stay on CCP's figures: NPC kills generate no killmails at all,
            // and there is no second source for jumps.
            new(MapText.OverlayShipKills24h,          "km:ship:1",      "Ship kills (24h)"),
            new(MapText.OverlayShipKills7d,           "km:ship:7",      "Ship kills (7d)"),
            new(MapText.OverlayShipKills30d,          "km:ship:30",     "Ship kills (30d)"),
            new(MapText.OverlayPodKills24h,           "km:pod:1",       "Pod kills (24h)"),
            new(MapText.OverlayPodKills7d,            "km:pod:7",       "Pod kills (7d)"),
            new(MapText.OverlayPodKills30d,           "km:pod:30",      "Pod kills (30d)"),
            // Intel: the live one shows who is believed to be somewhere right now, so it drops
            // sightings a later one has superseded. The paths keep those, which is what turns a
            // gang's trail through several systems into something you can see.
            new(MapText.OverlayIntel15m,              "intel:15",       "Intel (15m)"),
            new(MapText.OverlayIntelPaths15m,         "intelpath:15",   "Intel paths (15m)"),
            new(MapText.OverlayIntelPaths1h,          "intelpath:60",   "Intel paths (1h)"),
            new(MapText.OverlayIntelPaths24h,         "intelpath:1440", "Intel paths (24h)"),
            new(MapText.OverlayShipJumps24h,          "act:jumps:1",    "Ship jumps (24h)"),
            new(MapText.OverlayShipJumps7d,           "act:jumps:7",    "Ship jumps (7d)"),
            new(MapText.OverlayNpcKills24h,           "act:npc:1",      "NPC kills (24h)"),
            new(MapText.OverlayFactionWarfare,        "fw",             "Faction warfare"),
            new(MapText.OverlayIncursions,            "incursions",     "Incursions"),
            new(MapText.OverlayPlanetaryPower,        "prod:power",     "Planetary power"),
            new(MapText.OverlayPlanetaryWorkforce,    "prod:workforce", "Planetary workforce"),
            new(MapText.OverlayStations,              "stations",       "Stations (NPC/player)"),
            new(MapText.OverlayPlanets,               "cel:0",          "Planets"),
            new(MapText.OverlayMoons,                 "cel:1",          "Moons"),
            new(MapText.OverlayAsteroidBelts,         "cel:3",          "Asteroid belts"),
        ];
        // An overlay that has since been renamed or removed falls back to the first one rather
        // than leaving the selection empty.
        var savedKey = UiState.Get(UiState.UniverseOverlay, prefs);
        _selectedOverlay = OverlayModes.FirstOrDefault(m => m.Key == savedKey) ?? OverlayModes[0];

        DrillDownCommand  = ReactiveCommand.CreateFromTask<int>(DrillDownAsync);
        GoUniverseCommand = ReactiveCommand.CreateFromTask(ShowUniverseAsync);
        RefreshCommand    = ReactiveCommand.CreateFromTask(RefreshAsync);

        // Without these, a command that throws breaks its pipeline and RxApp's default handler
        // rethrows on the UI thread, taking the app down over what should be a status message.
        DrillDownCommand .ThrownExceptions.Subscribe(ex => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        GoUniverseCommand.ThrownExceptions.Subscribe(ex => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        RefreshCommand   .ThrownExceptions.Subscribe(ex => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));

        // Re-paint on overlay change without refetching geometry, and remember the choice.
        this.WhenAnyValue(x => x.SelectedOverlay)
            .Skip(1)
            .SelectMany(m => Guarded(async () =>
            {
                // Saved before the repaint, so a repaint that fails does not also lose the
                // choice the user just made.
                if (m is not null) UiState.Set(UiState.UniverseOverlay, m.Key);
                await ReapplyOverlayAsync();
            }))
            .Subscribe();

        // Selecting a node just updates the detail pane; drilling down is a double-click.
        this.WhenAnyValue(x => x.SelectedId)
            .Skip(1)
            .Throttle(TimeSpan.FromMilliseconds(60))
            .SelectMany(_ => Guarded(LoadDetailAsync))
            .Subscribe();

        _initialLoad = Guarded(ShowUniverseAsync).ToTask();
    }

    /// <summary>
    /// The first load, started by the constructor. Framing a region waits for it rather than
    /// loading again: a tab opened on a region would otherwise have that load finish afterwards
    /// and throw the framing away.
    /// </summary>
    private readonly Task _initialLoad;

    /// <summary>
    /// Runs work without ever letting it break the calling pipeline: an Rx pipeline that sees an
    /// exception unsubscribes for good, so the control would go dead for the rest of the session.
    /// Failures land in <see cref="Status"/> instead.
    /// </summary>
    private IObservable<Unit> Guarded(Func<Task> work) => Observable.FromAsync(async () =>
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            await OnUiAsync(() => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
        return Unit.Default;
    });

    /// <summary>
    /// Applies UI state on the UI thread. Everything here runs after an await, so it would
    /// otherwise be on a thread-pool thread — fatal for the ObservableCollections bound to
    /// ItemsControls.
    /// </summary>
    private static Task OnUiAsync(Action action) =>
        Dispatcher.UIThread.InvokeAsync(action).GetTask();

    // ── State ────────────────────────────────────────────────────────────────

    private MapLevel _level = MapLevel.Universe;
    public MapLevel Level
    {
        get => _level;
        private set => this.RaiseAndSetIfChanged(ref _level, value);
    }

    private MapGraph? _graph;
    public MapGraph? Graph
    {
        get => _graph;
        private set => this.RaiseAndSetIfChanged(ref _graph, value);
    }

    private IReadOnlyDictionary<int, MapNodeStyle>? _overlay;
    public IReadOnlyDictionary<int, MapNodeStyle>? Overlay
    {
        get => _overlay;
        private set => this.RaiseAndSetIfChanged(ref _overlay, value);
    }

    private int _selectedId;
    public int SelectedId
    {
        get => _selectedId;
        set => this.RaiseAndSetIfChanged(ref _selectedId, value);
    }

    private string _status = "";
    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    private string _detailTitle = "";
    public string DetailTitle
    {
        get => _detailTitle;
        private set => this.RaiseAndSetIfChanged(ref _detailTitle, value);
    }

    public ObservableCollection<DetailRowVm>   DetailRows { get; } = [];
    public ObservableCollection<CrumbVm>       Crumbs     { get; } = [];
    public ObservableCollection<LegendEntryVm> Legend     { get; } = [];

    /// <summary>
    /// What the marks beside each system box mean.
    ///
    /// <para>Built once and never cleared, unlike <see cref="Legend"/>, which is rebuilt whenever
    /// the overlay changes — the badges do not change with the overlay, so neither does this. It
    /// exists at all because a row of small coloured squares with nothing explaining them is
    /// decoration rather than information.</para>
    ///
    /// <para>Read from the canvas's own tables, so a colour cannot be changed in one place and
    /// explained differently in the other.</para>
    /// </summary>
    public IReadOnlyList<LegendEntryVm> DockLegend { get; } =
        MapCanvas.DockLegend
            .Select(d => new LegendEntryVm(d.Label, ((ISolidColorBrush)d.Brush).Color))
            .ToList();

    public IReadOnlyList<LegendEntryVm> ServiceLegend { get; } =
        MapCanvas.ServiceLegend
            .Select(s => new LegendEntryVm(s.Label, ((ISolidColorBrush)s.Brush).Color))
            .ToList();

    public IReadOnlyList<OverlayModeVm> OverlayModes { get; }

    private OverlayModeVm _selectedOverlay;
    public OverlayModeVm SelectedOverlay
    {
        get => _selectedOverlay;
        set
        {
            // A detaching ComboBox sets null; that is not a choice (and .Key would throw).
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _selectedOverlay, value);
        }
    }

    public ReactiveCommand<int,  Unit> DrillDownCommand  { get; }
    public ReactiveCommand<Unit, Unit> GoUniverseCommand { get; }
    public ReactiveCommand<Unit, Unit> RefreshCommand    { get; }

    private int    _regionId;
    private string _regionName = "";
    private List<RegionSummary> _regions = [];

    // ── In the map tool ──────────────────────────────────────────────────────

    /// <summary>
    /// Opens a system's page. Set by the map tool, which opens it in a tab of its own — the map
    /// stays where it was, in its own tab, instead of being replaced by the page.
    /// </summary>
    public Action<int>? OpenSystemRequested { get; set; }

    /// <summary>What the tab is called: New Eden, or the region or constellation it was last
    /// framed on.</summary>
    private string _title = MapText.CrumbUniverse;
    public string Title
    {
        get => _title;
        private set => this.RaiseAndSetIfChanged(ref _title, value);
    }

    /// <summary>
    /// Whether the details and legend on the right are shown. Hidden, the map takes the whole
    /// tab — worth most on one side of a split. Each tab has its own; the last choice is what a
    /// new tab starts with.
    /// </summary>
    private bool _showSidePanel = UiState.GetBool(UiState.UniverseSidePanel, true);
    public bool ShowSidePanel
    {
        get => _showSidePanel;
        set
        {
            this.RaiseAndSetIfChanged(ref _showSidePanel, value);
            UiState.SetBool(UiState.UniverseSidePanel, value);
        }
    }

    /// <summary>Whether jump bridges are drawn. On by default; the last choice is kept.</summary>
    private bool _showBridges = UiState.GetBool(UiState.UniverseBridges, true);
    public bool ShowBridges
    {
        get => _showBridges;
        set
        {
            this.RaiseAndSetIfChanged(ref _showBridges, value);
            UiState.SetBool(UiState.UniverseBridges, value);
            this.RaisePropertyChanged(nameof(VisibleBridges));
        }
    }

    /// <summary>Every known jump bridge, pushed in by the map tool.</summary>
    private IReadOnlyList<MapBridgeLine>? _bridges;
    public IReadOnlyList<MapBridgeLine>? Bridges
    {
        get => _bridges;
        set
        {
            this.RaiseAndSetIfChanged(ref _bridges, value);
            this.RaisePropertyChanged(nameof(VisibleBridges));
        }
    }

    // ── Thera and Turnur ─────────────────────────────────────────────────────

    private IReadOnlyDictionary<int, MapHoleMark>? _holes;
    /// <summary>Wormhole marks per system and region, pushed in by the map tool.</summary>
    public IReadOnlyDictionary<int, MapHoleMark>? Holes
    {
        get => _holes;
        set { this.RaiseAndSetIfChanged(ref _holes, value); this.RaisePropertyChanged(nameof(VisibleHoles)); }
    }

    private IReadOnlyList<MapHoleLink>? _holeLinks;
    public IReadOnlyList<MapHoleLink>? HoleLinks
    {
        get => _holeLinks;
        set { this.RaiseAndSetIfChanged(ref _holeLinks, value); this.RaisePropertyChanged(nameof(VisibleHoleLinks)); }
    }

    private bool _holesAvailable;
    /// <summary>EVE-Scout is being read: the toggle is offered only then.</summary>
    public bool HolesAvailable
    {
        get => _holesAvailable;
        set => this.RaiseAndSetIfChanged(ref _holesAvailable, value);
    }

    private bool _showHoles = UiState.GetBool(UiState.UniverseWormholes, true);
    public bool ShowHoles
    {
        get => _showHoles;
        set
        {
            this.RaiseAndSetIfChanged(ref _showHoles, value);
            UiState.SetBool(UiState.UniverseWormholes, value);
            this.RaisePropertyChanged(nameof(VisibleHoles));
            this.RaisePropertyChanged(nameof(VisibleHoleLinks));
        }
    }

    private IReadOnlyDictionary<int, MapHoleMark>? _storms;
    /// <summary>Metaliminal storm marks per system and region, pushed in by the map tool.</summary>
    public IReadOnlyDictionary<int, MapHoleMark>? Storms
    {
        get => _storms;
        set { this.RaiseAndSetIfChanged(ref _storms, value); this.RaisePropertyChanged(nameof(VisibleStorms)); }
    }

    private bool _showStorms = UiState.GetBool(UiState.UniverseStorms, true);
    public bool ShowStorms
    {
        get => _showStorms;
        set
        {
            this.RaiseAndSetIfChanged(ref _showStorms, value);
            UiState.SetBool(UiState.UniverseStorms, value);
            this.RaisePropertyChanged(nameof(VisibleStorms));
        }
    }

    public IReadOnlyDictionary<int, MapHoleMark>? VisibleStorms => _showStorms ? _storms : null;

    private IReadOnlyDictionary<int, MapCampaignMark>? _campaigns;
    /// <summary>Sovereignty campaign marks per system and region, pushed in by the map tool.</summary>
    public IReadOnlyDictionary<int, MapCampaignMark>? Campaigns
    {
        get => _campaigns;
        set { this.RaiseAndSetIfChanged(ref _campaigns, value); this.RaisePropertyChanged(nameof(VisibleCampaigns)); }
    }

    private bool _campaignsAvailable;
    public bool CampaignsAvailable
    {
        get => _campaignsAvailable;
        set => this.RaiseAndSetIfChanged(ref _campaignsAvailable, value);
    }

    private bool _showCampaigns = UiState.GetBool(UiState.UniverseCampaigns, true);
    public bool ShowCampaigns
    {
        get => _showCampaigns;
        set
        {
            this.RaiseAndSetIfChanged(ref _showCampaigns, value);
            UiState.SetBool(UiState.UniverseCampaigns, value);
            this.RaisePropertyChanged(nameof(VisibleCampaigns));
        }
    }

    public IReadOnlyDictionary<int, MapCampaignMark>? VisibleCampaigns => _showCampaigns ? _campaigns : null;

    // ── NPC marks ────────────────────────────────────────────────────────────
    //
    // Built by the map tool's tab from the live snapshot with these switches applied, so turning
    // a class of capital off takes it out of the counts and the hover, not just the tag. Each is
    // kept, and every map starts with the last choice.

    private IReadOnlyDictionary<int, MapNpcMarks>? _npcMarks;
    /// <summary>♦ rat activity and NPC capitals per system and region, pushed in by the map tool.</summary>
    public IReadOnlyDictionary<int, MapNpcMarks>? NpcMarks
    {
        get => _npcMarks;
        set => this.RaiseAndSetIfChanged(ref _npcMarks, value);
    }

    private bool _showDiamonds = UiState.GetBool(UiState.UniverseDiamonds, true);
    /// <summary>Whether ♦ rat activity is marked.</summary>
    public bool ShowDiamonds
    {
        get => _showDiamonds;
        set { this.RaiseAndSetIfChanged(ref _showDiamonds, value); UiState.SetBool(UiState.UniverseDiamonds, value); }
    }

    private bool _showNpcCapitals = UiState.GetBool(UiState.UniverseNpcCapitals, true);
    /// <summary>Whether NPC capitals are marked at all; the three below choose which.</summary>
    public bool ShowNpcCapitals
    {
        get => _showNpcCapitals;
        set { this.RaiseAndSetIfChanged(ref _showNpcCapitals, value); UiState.SetBool(UiState.UniverseNpcCapitals, value); }
    }

    private bool _showNpcTitans = UiState.GetBool(UiState.UniverseNpcTitans, true);
    public bool ShowNpcTitans
    {
        get => _showNpcTitans;
        set { this.RaiseAndSetIfChanged(ref _showNpcTitans, value); UiState.SetBool(UiState.UniverseNpcTitans, value); }
    }

    private bool _showNpcSupers = UiState.GetBool(UiState.UniverseNpcSupers, true);
    public bool ShowNpcSupers
    {
        get => _showNpcSupers;
        set { this.RaiseAndSetIfChanged(ref _showNpcSupers, value); UiState.SetBool(UiState.UniverseNpcSupers, value); }
    }

    private bool _showNpcDreads = UiState.GetBool(UiState.UniverseNpcDreads, true);
    public bool ShowNpcDreads
    {
        get => _showNpcDreads;
        set { this.RaiseAndSetIfChanged(ref _showNpcDreads, value); UiState.SetBool(UiState.UniverseNpcDreads, value); }
    }

    /// <summary>The capital classes the switches let through; empty when capitals are off.</summary>
    public IReadOnlySet<NpcCapitalKind> NpcCapitalKinds
    {
        get
        {
            var kinds = new HashSet<NpcCapitalKind>();
            if (!_showNpcCapitals) return kinds;
            if (_showNpcTitans) kinds.Add(NpcCapitalKind.Titan);
            if (_showNpcSupers) kinds.Add(NpcCapitalKind.Supercarrier);
            if (_showNpcDreads) kinds.Add(NpcCapitalKind.Dreadnought);
            return kinds;
        }
    }

    public IReadOnlyDictionary<int, MapHoleMark>? VisibleHoles     => _showHoles ? _holes : null;
    public IReadOnlyList<MapHoleLink>?            VisibleHoleLinks => _showHoles ? _holeLinks : null;

    /// <summary>The jump range tab's systems, ringed on the map; null for none. Pushed in by the map tool.</summary>
    private MapJumpRange? _jumpRange;
    public MapJumpRange? JumpRange
    {
        get => _jumpRange;
        set { this.RaiseAndSetIfChanged(ref _jumpRange, value); this.RaisePropertyChanged(nameof(HasJumpRange)); }
    }
    public bool HasJumpRange => _jumpRange is not null;

    /// <summary>The route avoid list, ringed on the map. Pushed in by the map tool.</summary>
    private IReadOnlyCollection<int>? _avoided = RouteAvoidList.Ids;
    public IReadOnlyCollection<int>? Avoided
    {
        get => _avoided;
        set => this.RaiseAndSetIfChanged(ref _avoided, value);
    }

    /// <summary>The planned routes drawn on this map, one per planning tool, pushed in by the map
    /// tool; null or empty for none.</summary>
    private IReadOnlyList<IReadOnlyList<MapRouteStep>>? _routes;
    public IReadOnlyList<IReadOnlyList<MapRouteStep>>? Routes
    {
        get => _routes;
        set
        {
            this.RaiseAndSetIfChanged(ref _routes, value);
            this.RaisePropertyChanged(nameof(HasRoute));
        }
    }

    public bool HasRoute => _routes is { Count: > 0 };

    /// <summary>Set by the map tool: takes the routes off every map, since they belong to the
    /// planning tools rather than to one map.</summary>
    public Action? ClearRoutesRequested { get; set; }

    /// <summary>Takes the routes off the map.</summary>
    public void ClearRoute()
    {
        if (ClearRoutesRequested is { } clear) clear();
        else Routes = null;
    }

    private ReactiveCommand<Unit, Unit>? _clearRouteCommand;
    public ReactiveCommand<Unit, Unit> ClearRouteCommand => _clearRouteCommand ??= ReactiveCommand.Create(ClearRoute);

    /// <summary>Frames the systems of a route the map shows. UI thread.</summary>
    public void FocusSystems(IReadOnlyCollection<int> systemIds)
    {
        if (Graph is not { } g) return;
        var members = g.Nodes.Where(n => n.Tier == 1 && systemIds.Contains(n.Id)).ToList();
        if (members.Count == 0) return;
        double minX = members.Min(n => n.X), maxX = members.Max(n => n.X);
        double minY = members.Min(n => n.Y), maxY = members.Max(n => n.Y);
        var w = Math.Max(maxX - minX, 1e15);
        var h = Math.Max(maxY - minY, 1e15);
        FocusBounds = null;
        FocusBounds = new Rect(minX - w * 0.1, minY - h * 0.1, w * 1.2, h * 1.2);
    }

    /// <summary>What the canvas draws: the bridges, or none while they are switched off.</summary>
    public IReadOnlyList<MapBridgeLine>? VisibleBridges => _showBridges ? _bridges : null;

    // ── Intel layers ─────────────────────────────────────────────────────────
    //
    // The marks themselves (tier colours, fade, the clear and no-visual states) are always drawn;
    // these are what the map draws besides them, each with its own switch, kept per PC.

    private IReadOnlyList<MapCampMark>? _campedGates;
    /// <summary>Active gate camps, pushed in by the map tool.</summary>
    public IReadOnlyList<MapCampMark>? CampedGates
    {
        get => _campedGates;
        set { this.RaiseAndSetIfChanged(ref _campedGates, value); this.RaisePropertyChanged(nameof(VisibleCampedGates)); }
    }

    private bool _showGateCamps = UiState.GetBool(UiState.UniverseGateCamps, true);
    /// <summary>Camped gates drawn on their lines. On by default.</summary>
    public bool ShowGateCamps
    {
        get => _showGateCamps;
        set
        {
            this.RaiseAndSetIfChanged(ref _showGateCamps, value);
            UiState.SetBool(UiState.UniverseGateCamps, value);
            this.RaisePropertyChanged(nameof(VisibleCampedGates));
        }
    }

    public IReadOnlyList<MapCampMark>? VisibleCampedGates => _showGateCamps ? _campedGates : null;

    private IReadOnlyList<MapIntelArrow>? _intelArrows;
    /// <summary>Every reported direction, moves and headings, pushed in by the map tool.</summary>
    public IReadOnlyList<MapIntelArrow>? IntelArrows
    {
        get => _intelArrows;
        set { this.RaiseAndSetIfChanged(ref _intelArrows, value); this.RaisePropertyChanged(nameof(VisibleIntelArrows)); }
    }

    private bool _showIntelMoves = UiState.GetBool(UiState.UniverseIntelMoves, true);
    /// <summary>Solid arrows from where a reported pilot came from. On by default.</summary>
    public bool ShowIntelMoves
    {
        get => _showIntelMoves;
        set
        {
            this.RaiseAndSetIfChanged(ref _showIntelMoves, value);
            UiState.SetBool(UiState.UniverseIntelMoves, value);
            this.RaisePropertyChanged(nameof(VisibleIntelArrows));
        }
    }

    private bool _showIntelHeadings = UiState.GetBool(UiState.UniverseIntelHeadings, true);
    /// <summary>Dashed arrows to where a reported pilot was said to be heading. On by default.</summary>
    public bool ShowIntelHeadings
    {
        get => _showIntelHeadings;
        set
        {
            this.RaiseAndSetIfChanged(ref _showIntelHeadings, value);
            UiState.SetBool(UiState.UniverseIntelHeadings, value);
            this.RaisePropertyChanged(nameof(VisibleIntelArrows));
        }
    }

    /// <summary>The arrows the canvas draws: moves, headings, both or neither, as switched.</summary>
    public IReadOnlyList<MapIntelArrow>? VisibleIntelArrows =>
        _intelArrows is null || (!_showIntelMoves && !_showIntelHeadings) ? null
        : _showIntelMoves && _showIntelHeadings ? _intelArrows
        : [.. _intelArrows.Where(a => a.Dashed ? _showIntelHeadings : _showIntelMoves)];

    private IReadOnlyCollection<int>? _alertZone;
    /// <summary>The systems the intel alarms watch, pushed in by the map tool while any map shows them.</summary>
    public IReadOnlyCollection<int>? AlertZone
    {
        get => _alertZone;
        set { this.RaiseAndSetIfChanged(ref _alertZone, value); this.RaisePropertyChanged(nameof(VisibleAlertZone)); }
    }

    private bool _showAlertZones = UiState.GetBool(UiState.UniverseAlertZones, false);
    /// <summary>The intel alarms' watched systems outlined. Off by default.</summary>
    public bool ShowAlertZones
    {
        get => _showAlertZones;
        set
        {
            this.RaiseAndSetIfChanged(ref _showAlertZones, value);
            UiState.SetBool(UiState.UniverseAlertZones, value);
            this.RaisePropertyChanged(nameof(VisibleAlertZone));
            if (value) AlertZonesWanted?.Invoke();
        }
    }

    public IReadOnlyCollection<int>? VisibleAlertZone => _showAlertZones ? _alertZone : null;

    /// <summary>Set by the map tool: asks for the alert zone to be read now, when the outline is switched on.</summary>
    public Action? AlertZonesWanted { get; set; }
    /// <summary>Hostiles and own characters, per system and per region. Pushed in by the map
    /// tool, which reads them once for every open tab.</summary>
    private IReadOnlyDictionary<int, MapMarkers>? _markers;
    public IReadOnlyDictionary<int, MapMarkers>? Markers
    {
        get => _markers;
        set => this.RaiseAndSetIfChanged(ref _markers, value);
    }

    /// <summary>Where this tab's map is looking. Kept here, not in the canvas, so the tab keeps
    /// its place when its view is rebuilt.</summary>
    private MapCamera? _camera;
    public MapCamera? Camera
    {
        get => _camera;
        set => this.RaiseAndSetIfChanged(ref _camera, value);
    }

    /// <summary>
    /// Re-reads the overlay if it measures something that changes minute to minute — intel and
    /// kills. Called on a timer by the map tool; the others (security, sovereignty, industry) are
    /// left alone rather than rebuilt for nothing.
    /// </summary>
    public Task RefreshLiveOverlayAsync()
    {
        var key = SelectedOverlay.Key;
        return key.StartsWith("intel", StringComparison.Ordinal) || key.StartsWith("km:", StringComparison.Ordinal)
            ? ReapplyOverlayAsync()
            : Task.CompletedTask;
    }

    // ── Navigation ───────────────────────────────────────────────────────────

    public async Task ShowUniverseAsync()
    {
        await OnUiAsync(() => Status = MapText.StatusLoadingUniverse);

        // First run at startup, usually before the SDE names are in: waited for once, so the
        // overlay captions and the crumbs do not stay English. The canvas redraws its own labels
        // whenever names arrive.
        await SdeNames.EnsureLoadedAsync();

        if (_regions.Count == 0) _regions = await _map.GetRegionsAsync();

        var graph = await _map.GetContinuousGraphAsync();
        var (styles, legend) = await BuildContinuousOverlayAsync(graph);
        var badges = _badges ?? await _map.GetSystemBadgesAsync();

        await OnUiAsync(() =>
        {
            // Back to all of New Eden: the view is framed afresh, not left where it was.
            Camera     = null;
            Title      = MapText.CrumbUniverse;
            Level      = MapLevel.Universe;
            Graph      = graph;
            Overlay    = styles;
            Badges     = badges;
            SelectedId = 0;

            Replace(Legend, legend);
            BuildCrumbs();
            DetailTitle = "";
            DetailRows.Clear();

            var regions = graph.Nodes.Count(n => n.Tier == 0);
            var systems = graph.Nodes.Count - regions;
            Status = string.Format(MapText.StatusUniverse, regions, systems);
        });
    }

    public async Task ShowRegionAsync(int regionId)
    {
        if (_regions.Count == 0) _regions = await _map.GetRegionsAsync();

        var name = _regions.FirstOrDefault(r => r.RegionId == regionId)?.Name
                   ?? regionId.ToString();

        // The English is the crumb's key (FocusRegionAsync finds the region by it); people read this.
        var shown = SdeNames.Region(regionId, name);

        await OnUiAsync(() => Status = string.Format(MapText.StatusLoadingPlace, shown));

        var graph = await _map.GetRegionGraphAsync(regionId);
        var (styles, legend) = await BuildOverlayAsync(graph, byRegion: false);

        await OnUiAsync(() =>
        {
            _regionId   = regionId;
            _regionName = name;

            Level      = MapLevel.Region;
            Graph      = graph;
            Overlay    = styles;
            SelectedId = 0;

            Replace(Legend, legend);
            BuildCrumbs();
            DetailTitle = "";
            DetailRows.Clear();

            var inside  = graph.Nodes.Count(n => !n.IsOutsideRegion);
            var outside = graph.Nodes.Count - inside;
            Status = outside > 0
                ? string.Format(MapText.StatusRegionSystemsAdjacent, shown, inside, outside)
                : string.Format(MapText.StatusRegionSystems, shown, inside);
        });
    }

    /// <summary>What each system offers, drawn on its box whatever the overlay is showing.
    /// Loaded once — stations and structure types do not change between refreshes.</summary>
    private IReadOnlyDictionary<int, MapBadges>? _badges;
    public IReadOnlyDictionary<int, MapBadges>? Badges
    {
        get => _badges;
        private set => this.RaiseAndSetIfChanged(ref _badges, value);
    }

    /// <summary>Area of the map to zoom to, consumed by the canvas and reset to null.</summary>
    private Rect? _focusBounds;
    public Rect? FocusBounds
    {
        get => _focusBounds;
        set => this.RaiseAndSetIfChanged(ref _focusBounds, value);
    }

    /// <summary>
    /// Returns to the universe map framed on one region, rather than opening a separate map of
    /// it. Bounds come from where that region's systems actually are, so the framing matches the
    /// territory instead of a fixed zoom around a centre point.
    /// </summary>
    /// <param name="regionName">⚠️ The English name, which the graph's systems carry — never the
    /// one shown.</param>
    public async Task FocusRegionAsync(string regionName)
    {
        await _initialLoad;
        if (Level != MapLevel.Universe || Graph is not { IsContinuous: true })
            await ShowUniverseAsync();

        if (Graph is not { } g) return;

        var members = g.Nodes.Where(n => n.Tier == 1 && n.RegionName == regionName).ToList();
        if (members.Count == 0) return;

        double minX = members.Min(n => n.X), maxX = members.Max(n => n.X);
        double minY = members.Min(n => n.Y), maxY = members.Max(n => n.Y);

        // A hair of padding, and a floor so a one-system region still gets a sane zoom rather
        // than an infinite one.
        var w = Math.Max(maxX - minX, 1e15);
        var h = Math.Max(maxY - minY, 1e15);

        await OnUiAsync(() =>
        {
            // Cleared first so asking for the same region twice still moves the map: the canvas
            // resets the property when it consumes it, but this side would otherwise not change.
            FocusBounds = null;
            FocusBounds = new Rect(minX, minY, w, h);
            Status      = string.Format(MapText.StatusPlaceSystems, members[0].RegionLabel, members.Count);
            Title       = members[0].RegionLabel;
        });
    }

    /// <summary>
    /// <see cref="FocusRegionAsync"/> for callers that hold a region id rather than its name —
    /// a killmail row, an agent tool. The graph is keyed by region name, so the id is resolved
    /// here rather than making every caller do it.
    /// </summary>
    public async Task FocusRegionAsync(int regionId)
    {
        if (_regions.Count == 0) _regions = await _map.GetRegionsAsync();

        var region = _regions.FirstOrDefault(r => r.RegionId == regionId);
        if (region is null) return;

        await FocusRegionAsync(region.Name);
    }

    /// <summary>
    /// <see cref="FocusRegionAsync"/> one level down: frames a single constellation.
    ///
    /// <para>Same mechanism — find the member systems, hand their bounds to the canvas — but a
    /// constellation is a handful of systems inside a region, so the padding floor is an order of
    /// magnitude tighter. Reusing the region floor would zoom out to most of the region and make
    /// the two links indistinguishable.</para>
    /// </summary>
    /// <param name="constellationName">⚠️ The English name, as for <see cref="FocusRegionAsync(string)"/>.</param>
    public async Task FocusConstellationAsync(string constellationName)
    {
        if (constellationName.Length == 0) return;

        await _initialLoad;
        if (Level != MapLevel.Universe || Graph is not { IsContinuous: true })
            await ShowUniverseAsync();

        if (Graph is not { } g) return;

        var members = g.Nodes.Where(n => n.Tier == 1 && n.ConstellationName == constellationName).ToList();
        if (members.Count == 0) return;

        double minX = members.Min(n => n.X), maxX = members.Max(n => n.X);
        double minY = members.Min(n => n.Y), maxY = members.Max(n => n.Y);

        var w = Math.Max(maxX - minX, 1e14);
        var h = Math.Max(maxY - minY, 1e14);

        await OnUiAsync(() =>
        {
            // Cleared first for the same reason FocusRegionAsync does it: the canvas consumes the
            // property, so asking twice for the same target must still register as a change.
            FocusBounds = null;
            FocusBounds = new Rect(minX, minY, w, h);
            Status      = string.Format(MapText.StatusPlaceSystems, members[0].ConstellationLabel, members.Count);
            Title       = members[0].ConstellationLabel;
        });
    }

    private async Task DrillDownAsync(int id)
    {
        var node = Graph?.Nodes.FirstOrDefault(n => n.Id == id);

        // A region on the continuous map is a label for territory you reach by zooming, not a
        // door to a separate map — so opening one zooms to it rather than navigating anywhere.
        // Deliberately the same framing the breadcrumb uses, so arriving at a region and
        // returning to it leave the map in the same place.
        // ⚠️ On the universe map only: a region's own map leaves its systems at tier 0 as well, and
        // a system opened there was taken for a region and sent back to the universe map.
        if (node is { Tier: 0 } && Level == MapLevel.Universe)
        {
            await FocusRegionAsync(node.Name);
            return;
        }

        // Retained for the region map, which the system page still returns to.
        if (node is { IsOutsideRegion: true })
        {
            var target = _regions.FirstOrDefault(r => r.Name == node.RegionName);
            if (target is not null) await ShowRegionAsync(target.RegionId);
            return;
        }

        // The page opens in a tab of its own; this map stays as it is.
        if (node is not null && OpenSystemRequested is { } open)
            await OnUiAsync(() => open(id));
        else if (node is null)
            await OnUiAsync(() => Status = MapText.StatusSystemNotFound);
    }

    private async Task RefreshAsync()
    {
        _regions = [];
        if (Level == MapLevel.Region) await ShowRegionAsync(_regionId);
        else                          await ShowUniverseAsync();
    }

    public async Task JumpToRegionAsync(string name)
    {
        if (_regions.Count == 0) _regions = await _map.GetRegionsAsync();

        var r = _regions.FirstOrDefault(
            x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (r is not null && r.RegionId != _regionId) await ShowRegionAsync(r.RegionId);
    }

    /// <summary>Caller must already be on the UI thread — Crumbs is bound to an ItemsControl.</summary>
    private void BuildCrumbs()
    {
        Crumbs.Clear();
        Crumbs.Add(new CrumbVm(MapText.CrumbUniverse, Level == MapLevel.Universe, ShowUniverseAsync));

        if (Level == MapLevel.Universe) return;

        // The region map is no longer a step on the way down, and the crumb no longer opens one.
        // It returns to the single universe map, zoomed to that region — going back should undo
        // the zoom that got you here, not swap you onto a different map of the same place.
        // Shown in the interface language; the English is what finds the region again.
        if (_regionName.Length > 0)
        {
            var name = _regionName;
            Crumbs.Add(new CrumbVm(SdeNames.Region(_regionId, name), Level == MapLevel.Region,
                                   () => FocusRegionAsync(name)));
        }
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    // ── Detail pane ──────────────────────────────────────────────────────────

    private async Task LoadDetailAsync()
    {
        var id = SelectedId;
        if (id == 0)
        {
            await OnUiAsync(() => { DetailTitle = ""; DetailRows.Clear(); });
            return;
        }

        string title;
        var rows = new List<DetailRowVm>();

        // ⚠️ By what was picked, not by the level alone: the universe map shows its regions' systems
        // too, and a system picked there was looked up as a region, found nothing, and left the
        // pane on whatever was picked before it.
        if (Level == MapLevel.Universe && Graph?.Nodes.FirstOrDefault(n => n.Id == id) is not { Tier: 1 })
        {
            var d = await _map.GetRegionDetailAsync(id);
            if (d is null) { await ClearDetailAsync(id); return; }
            title = SdeNames.Region(d.RegionId, d.Name);
            rows.Add(new(MapText.DetailSystems,        d.Systems.ToString("N0")));
            rows.Add(new(MapText.DetailConstellations, d.Constellations.ToString("N0")));
            rows.Add(new(MapText.DetailNpcStations,    d.Stations.ToString("N0")));
            rows.Add(new(MapText.DetailAvgSecurity,    d.AvgSecurity.ToString("F2")));
            rows.Add(new(MapText.DetailRegionGateways, d.Gateways.ToString("N0")));
        }
        else
        {
            var d = await _map.GetSystemDetailAsync(id);
            if (d is null) { await ClearDetailAsync(id); return; }
            title = SdeNames.SolarSystem(d.SystemId, d.Name);
            rows.Add(new(MapText.DetailSecurity, d.Security.ToString("F2")));
            if (!string.IsNullOrEmpty(d.SecurityClass))
                rows.Add(new(MapText.DetailSecurityClass, d.SecurityClass));
            rows.Add(new(MapText.Constellation,     SdeNames.Constellation(d.ConstellationId, d.Constellation)));
            rows.Add(new(MapText.Region,            SdeNames.Region(d.RegionId, d.Region)));
            rows.Add(new(MapText.DetailStargates,   d.Gates.ToString("N0")));
            rows.Add(new(MapText.DetailNpcStations, d.Stations.ToString("N0")));
            rows.Add(new(MapText.Planets,           d.Planets.ToString("N0")));
            rows.Add(new(MapText.Moons,             d.Moons.ToString("N0")));
        }

        await OnUiAsync(() =>
        {
            // The selection may have moved on while the queries ran.
            if (SelectedId != id) return;
            DetailTitle = title;
            Replace(DetailRows, rows);
        });
    }

    /// <summary>Nothing known of what was picked: the pane empties rather than go on describing
    /// the place picked before it.</summary>
    private Task ClearDetailAsync(int id) => OnUiAsync(() =>
    {
        if (SelectedId != id) return;
        DetailTitle = "";
        DetailRows.Clear();
    });

    // ── Overlays ─────────────────────────────────────────────────────────────

    private async Task ReapplyOverlayAsync()
    {
        var graph = Graph;
        if (graph is null) return;

        var (styles, legend) = graph.IsContinuous
            ? await BuildContinuousOverlayAsync(graph)
            : await BuildOverlayAsync(graph, Level == MapLevel.Universe);

        await OnUiAsync(() =>
        {
            Overlay = styles;
            Replace(Legend, legend);
        });
    }

    /// <summary>
    /// Styles for a graph carrying both zoom tiers.
    ///
    /// <para>Every overlay builder takes a whole-graph "these nodes are regions" flag, which a
    /// continuous graph cannot answer — it holds both. Rather than rewrite eight builders to ask
    /// per node, the graph is split by tier and each half goes through the existing path with the
    /// flag it expects. The two style maps then merge without collision, because region ids and
    /// system ids occupy disjoint ranges.</para>
    ///
    /// <para>The legend comes from the system half when it has one: a region-level legend is
    /// often empty (sovereignty has no meaning for a whole region) and the system half is what
    /// the user is reading by the time the detail matters.</para>
    /// </summary>
    private async Task<(Dictionary<int, MapNodeStyle> Styles, List<LegendEntryVm> Legend)>
        BuildContinuousOverlayAsync(MapGraph g)
    {
        var regionOnly = new MapGraph(g.Nodes.Where(n => n.Tier == 0).ToList(), []);
        // The system tier keeps its gate links: an overlay judging a system by its neighbours
        // (faction warfare's front lines) reads them.
        var systemOnly = new MapGraph(g.Nodes.Where(n => n.Tier == 1).ToList(), g.Edges.Where(e => e.Tier == 1).ToList());

        var (regionStyles, regionLegend) = await BuildOverlayAsync(regionOnly, byRegion: true);
        var (systemStyles, systemLegend) = await BuildOverlayAsync(systemOnly, byRegion: false);

        foreach (var (id, style) in systemStyles) regionStyles[id] = style;

        return (regionStyles, systemLegend.Count > 0 ? systemLegend : regionLegend);
    }

    /// <summary>Pure: builds the style map and legend without touching bound state, so the
    /// caller decides when to publish them on the UI thread.</summary>
    private async Task<(Dictionary<int, MapNodeStyle> Styles, List<LegendEntryVm> Legend)>
        BuildOverlayAsync(MapGraph g, bool byRegion)
    {
        var styles = new Dictionary<int, MapNodeStyle>(g.Nodes.Count);
        var legend = new List<LegendEntryVm>();

        switch (SelectedOverlay.Key)
        {
            case "constellation":
                BuildConstellationOverlay(g, styles, byRegion);
                break;

            case "sovereignty":
                await BuildSovereigntyOverlayAsync(g, styles, legend, byRegion);
                break;

            case "adm":
                await BuildAdmOverlayAsync(g, styles, legend, byRegion);
                break;

            case "sovzones":
                await BuildSovZonesOverlayAsync(g, styles, legend, byRegion);
                break;

            case "sovstandings":
                await BuildSovStandingsOverlayAsync(g, styles, legend, byRegion);
                break;

            case { } k when k.StartsWith("industry:", StringComparison.Ordinal):
                await BuildIndustryOverlayAsync(g, styles, legend, k[9..], byRegion);
                break;

            case { } k when k.StartsWith("act:", StringComparison.Ordinal):
            {
                var parts = k.Split(':');
                await BuildActivityOverlayAsync(g, styles, legend, parts[1], int.Parse(parts[2]), byRegion);
                break;
            }

            case "fw":
                await BuildFactionWarfareOverlayAsync(g, styles, legend, byRegion);
                break;

            case "incursions":
                await BuildIncursionOverlayAsync(g, styles, legend, byRegion);
                break;

            case "stations":
                await BuildStationOverlayAsync(g, styles, legend, byRegion);
                break;

            case { } k when k.StartsWith("cel:", StringComparison.Ordinal):
            {
                var kind = int.Parse(k[4..]);
                var family = kind switch
                {
                    0 => nameof(MapText.CountPlanetsOther),
                    1 => nameof(MapText.CountMoonsOther),
                    _ => nameof(MapText.CountBeltsOther),
                };
                var counts = await _map.GetCelestialCountsAsync(kind, byRegion);
                BuildCountOverlay(g, styles, legend, counts, Counted(family));
                break;
            }

            case { } k when k.StartsWith("intel:", StringComparison.Ordinal) || k.StartsWith("intelpath:", StringComparison.Ordinal):
            {
                var paths   = k.StartsWith("intelpath:", StringComparison.Ordinal);
                var minutes = int.Parse(k[(k.IndexOf(':') + 1)..]);
                var counts  = await _map.GetIntelCountsAsync(minutes, paths, byRegion);
                BuildCountOverlay(g, styles, legend, counts, Counted(paths
                    ? nameof(MapText.CountPlayersReportedOther)
                    : nameof(MapText.CountPlayersOther)));
                break;
            }

            case { } k when k.StartsWith("prod:", StringComparison.Ordinal):
            {
                var workforce = k == "prod:workforce";
                var totals    = await _map.GetProductionTotalsAsync(workforce, byRegion);
                // Amounts, not things counted: the same words whatever the number.
                BuildCountOverlay(g, styles, legend, totals,
                    n => string.Format(workforce ? MapText.CountWorkforce : MapText.CountPower, n));
                break;
            }

            case { } k when k.StartsWith("km:", StringComparison.Ordinal):
            {
                var parts = k.Split(':');                       // km:ship:7
                var pods  = parts[1] == "pod";
                var kind  = pods ? UniverseMapService.KillKind.Pods
                                 : UniverseMapService.KillKind.Ships;
                var counts = await _map.GetKillCountsAsync(int.Parse(parts[2]), byRegion, kind);
                BuildCountOverlay(g, styles, legend, counts, Counted(pods
                    ? nameof(MapText.CountPodKillsOther)
                    : nameof(MapText.CountShipKillsOther)));
                break;
            }

            default:
                BuildSecurityOverlay(g, styles, legend, byRegion);
                break;
        }

        return (styles, legend);
    }

    // The ramp itself lives in SecurityColors, so every grid that shows a security value
    // colours it exactly the way this map does.
    private static readonly (double Sec, Color Color)[] SecurityRamp = SecurityColors.Ramp;

    private static Color SecurityColor(double security) => SecurityColors.Of(security);

    private static void BuildSecurityOverlay(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend, bool byRegion)
    {
        foreach (var n in g.Nodes)
            styles[n.Id] = new MapNodeStyle(
                SecurityColor(n.Security),
                // Two decimals: null-sec systems all sit just below zero, and one decimal
                // collapses most of them onto an indistinguishable "-0.0".
                Caption: n.Security.ToString("F2"),
                Detail: string.Format(byRegion ? MapText.NodeSecurityRegionAverage : MapText.NodeSecurity,
                                      n.Security));

        // Every stop in the ramp, grouped by the band it belongs to, so the legend shows the
        // colours actually on the map — greens included — instead of one sample per band.
        legend.Add(new LegendEntryVm(MapText.LegendHighSec,
            SecurityRamp.Where(r => r.Sec >= 0.5).Select(r => r.Color)));
        legend.Add(new LegendEntryVm(MapText.LegendLowSec,
            SecurityRamp.Where(r => r.Sec is < 0.5 and > 0.0).Select(r => r.Color)));
        legend.Add(new LegendEntryVm(MapText.LegendNullSec,
            [SecurityRamp[^1].Color]));
    }

    private static void BuildConstellationOverlay(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, bool byRegion)
    {
        // Regions have no constellation of their own, so at universe level each region becomes
        // its own group — same idea one level up, and it makes region boundaries readable.
        Func<MapNode, int> group = byRegion ? n => n.Id : n => n.ConstellationId;

        // Distinct hues spaced by the golden angle, which keeps adjacent groups visually
        // separated no matter how many there are.
        var hue = g.Nodes.Select(group).Where(c => c != 0).Distinct()
            .Select((id, i) => (id, h: i * 137.508 % 360))
            .ToDictionary(x => x.id, x => x.h);

        foreach (var n in g.Nodes)
        {
            var key = group(n);
            var color = key != 0 && hue.TryGetValue(key, out var h)
                // Systems outside the region are washed out so the region under inspection
                // still reads as the subject of the map.
                ? FromHsv(h, n.IsOutsideRegion ? 0.20 : 0.55, n.IsOutsideRegion ? 0.45 : 0.90)
                : Color.Parse("#6a6a80");

            styles[n.Id] = new MapNodeStyle(
                color,
                // Naming the constellation makes the grouping readable without having to trace
                // which blobs of colour belong together.
                Caption: byRegion ? null : n.ConstellationLabel,
                Detail: byRegion
                    ? string.Format(MapText.NodeSecurityRegionAverage, n.Security)
                    : string.Format(MapText.NodeConstellationSecurity, n.ConstellationLabel, n.Security));
        }
    }

    /// <summary>
    /// Long alliance names would make the node boxes enormous, so the caption is trimmed. The
    /// full name stays on the hover tooltip, so nothing is lost.
    ///
    /// 16 is measured, not guessed: swept across all 70 known-space regions at the zoom where
    /// boxes replace dots, 16 characters is the widest cap that collides nowhere, while 18
    /// starts overlapping in Omist. Median holder name is 15 characters, so most fit whole.
    /// </summary>
    private const int HolderCaptionChars = 16;

    private static string ShortHolder(string name) =>
        name.Length <= HolderCaptionChars ? name : name[..(HolderCaptionChars - 1)] + "…";

    /// <summary>
    /// Colours each system by who holds it, and names the holder in the caption. ADM is a
    /// separate overlay: it answers a different question, and showing it here meant the
    /// sovereignty map never actually told you whose space you were looking at.
    /// </summary>
    private async Task BuildSovereigntyOverlayAsync(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend, bool byRegion)
    {
        if (_stats is null) return;

        var sov = await _stats.GetSovereigntyOverlayAsync();

        // A distinct hue per alliance, ordered by how much space they hold so the largest
        // blocs get stable colours rather than shuffling as the map is redrawn.
        var ranked = sov.Values
            .Where(s => s.AllianceId is not null)
            .GroupBy(s => s.AllianceId!.Value)
            .OrderByDescending(x => x.Count()).ThenBy(x => x.Key)
            .Select((x, i) => (Alliance: x.Key, Hue: i * 137.508 % 360))
            .ToDictionary(x => x.Alliance, x => x.Hue);

        var unclaimed = Color.Parse("#3a3a48");

        foreach (var n in g.Nodes)
        {
            // At universe level a node is a region, which has no single holder — the overlay
            // only means anything system by system.
            if (byRegion)
            {
                styles[n.Id] = new MapNodeStyle(unclaimed, Detail: MapText.TipOpenRegionForSovereignty);
                continue;
            }

            if (!sov.TryGetValue(n.Id, out var s) || s.AllianceId is null)
            {
                // A faction holding the space names it; nobody holding it reads as unclaimed —
                // the service leaves the holder empty then, rather than writing a word to match.
                var holder = s is not null && s.Holder.Length > 0
                    ? s.FactionId is { } faction ? SdeNames.Faction(faction, s.Holder) : s.Holder
                    : null;
                styles[n.Id] = new MapNodeStyle(
                    unclaimed,
                    Caption: holder,
                    Detail: holder ?? MapText.SovUnclaimed);
                continue;
            }

            var color = FromHsv(ranked.GetValueOrDefault(s.AllianceId.Value), 0.55, 0.85);
            styles[n.Id] = new MapNodeStyle(
                color,
                Caption: ShortHolder(s.Holder),
                Detail: s.Adm is { } a ? string.Format(MapText.NodeHolderAdm, s.Holder, a) : s.Holder);
        }

        // The biggest holders, since a legend of 79 alliances would be useless.
        foreach (var top in sov.Values.Where(s => s.AllianceId is not null)
                     .GroupBy(s => s.AllianceId!.Value)
                     .OrderByDescending(x => x.Count()).Take(6))
            legend.Add(new LegendEntryVm(
                $"{ShortHolder(top.First().Holder)} ({top.Count()})",
                FromHsv(ranked.GetValueOrDefault(top.Key), 0.55, 0.85)));

        var held = sov.Values.Count(s => s.AllianceId is not null);
        legend.Add(new LegendEntryVm(string.Format(MapText.LegendSovSummary, ranked.Count, held), unclaimed));
        legend.Add(new LegendEntryVm(MapText.LegendUnclaimedNpc, unclaimed));
    }

    /// <summary>
    /// Sovereignty by standing: each claimed system in the game's standing colours by what the
    /// capsuleer's side thinks of its holder — the holder's alliance, else its corporation —
    /// with the capsuleer's own space green. NPC and unclaimed space stay grey.
    /// </summary>
    private async Task BuildSovStandingsOverlayAsync(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend, bool byRegion)
    {
        if (_stats is null) return;
        var sov       = await _stats.GetSovereigntyOverlayAsync();
        var standings = await _stats.GetStandingsAsync();
        var corps     = await _stats.GetLatestSovereigntyAsync();

        var unclaimed = Color.Parse("#3a3a48");
        var bands = new (string Label, Color Fill)[]
        {
            (MapText.StandingOwn,       Color.Parse("#3fb950")),
            (MapText.StandingExcellent, Color.Parse("#1f5fd6")),
            (MapText.StandingGood,      Color.Parse("#5aa2ff")),
            (MapText.StandingNeutral,   Color.Parse("#7b7b8c")),
            (MapText.StandingBad,       Color.Parse("#f08a2e")),
            (MapText.StandingTerrible,  Color.Parse("#e5484d")),
        };
        var counts = new int[bands.Length];

        foreach (var n in g.Nodes)
        {
            if (byRegion)
            {
                styles[n.Id] = new MapNodeStyle(unclaimed, Detail: MapText.TipOpenRegionForSovereignty);
                continue;
            }
            if (!sov.TryGetValue(n.Id, out var s) || s.AllianceId is not { } alliance)
            {
                var holder = s is not null && s.Holder.Length > 0
                    ? s.FactionId is { } faction ? SdeNames.Faction(faction, s.Holder) : s.Holder
                    : null;
                styles[n.Id] = new MapNodeStyle(unclaimed, Caption: holder, Detail: holder ?? MapText.SovUnclaimed);
                continue;
            }

            var corp = corps.TryGetValue(n.Id, out var row) ? row.CorporationId : null;
            int band;
            double? value = null;
            if (standings.OwnAlliances.Contains(alliance) || corp is { } c0 && standings.OwnCorporations.Contains(c0)) band = 0;
            else
            {
                value = standings.Standing.TryGetValue(alliance, out var a) ? a
                      : corp is { } c && standings.Standing.TryGetValue(c, out var cs) ? cs : null;
                band = value switch
                {
                    >= 5   => 1,
                    > 0    => 2,
                    <= -5  => 5,
                    < 0    => 4,
                    _      => 3,
                };
            }
            counts[band]++;
            styles[n.Id] = new MapNodeStyle(bands[band].Fill,
                Caption: ShortHolder(s.Holder),
                Detail: value is { } v
                    ? string.Format(MapText.NodeStanding, s.Holder, bands[band].Label, v)
                    : $"{s.Holder} · {bands[band].Label}");
        }

        for (var i = 0; i < bands.Length; i++)
            legend.Add(new LegendEntryVm(string.Format(MapText.LegendStandingCount, bands[i].Label, counts[i]), bands[i].Fill));
        legend.Add(new LegendEntryVm(MapText.LegendUnclaimedNpc, unclaimed));
        legend.Add(new LegendEntryVm(MapText.LegendStandingNote, unclaimed));
    }

    /// <summary>
    /// Ansiblex zones: each claimed system coloured by how far it lies from its holder's capital
    /// system — the zone a bridge jump landing there is charged at since 2026-09-22 — with the
    /// zone and the holder in the caption. The colours are the bridge halves' own.
    /// </summary>
    private async Task BuildSovZonesOverlayAsync(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend, bool byRegion)
    {
        if (_zones is null) return;
        var zones = await _zones(System.Threading.CancellationToken.None);

        var unclaimed = Color.Parse("#3a3a48");
        var noCapital = Color.Parse("#6b6b80");

        foreach (var n in g.Nodes)
        {
            // A region has no single holder or zone; the overlay is read system by system.
            if (byRegion)
            {
                styles[n.Id] = new MapNodeStyle(unclaimed, Detail: MapText.TipOpenRegionForSovereignty);
                continue;
            }

            if (!zones.TryGetValue(n.Id, out var z))
            {
                styles[n.Id] = new MapNodeStyle(unclaimed, Detail: MapText.SovUnclaimed);
                continue;
            }

            var holder = z.AllianceName;
            styles[n.Id] = z.Zone == 0
                ? new MapNodeStyle(noCapital,
                    Caption: string.Format(MapText.SovZoneCaption, "?", ShortHolder(holder)),
                    Detail:  string.Format(MapText.NodeSovNoCapital, holder))
                : new MapNodeStyle(MapCanvas.ZoneColors[z.Zone],
                    Caption: string.Format(MapText.SovZoneCaption, z.Zone, ShortHolder(holder)),
                    Detail:  string.Format(MapText.NodeSovZone, holder, z.Zone, z.DistanceLy ?? 0,
                                           SdeNames.SolarSystem(z.CapitalSystemId, z.CapitalName),
                                           JumpBridgeService.ZoneMultiplier(z.Zone)));
        }

        legend.Add(new LegendEntryVm(MapText.LegendZone1, MapCanvas.ZoneColors[1]));
        legend.Add(new LegendEntryVm(MapText.LegendZone2, MapCanvas.ZoneColors[2]));
        legend.Add(new LegendEntryVm(MapText.LegendZone3, MapCanvas.ZoneColors[3]));
        legend.Add(new LegendEntryVm(MapText.LegendZone4, MapCanvas.ZoneColors[4]));
        legend.Add(new LegendEntryVm(MapText.LegendZone5, MapCanvas.ZoneColors[5]));
        legend.Add(new LegendEntryVm(MapText.LegendZoneNoCapital, noCapital));
        legend.Add(new LegendEntryVm(MapText.LegendUnclaimedNpc, unclaimed));
    }

    /// <summary>
    /// Activity Defense Multiplier on its own, on the shared heat scale: light green at 1
    /// rising to red at 6.
    /// </summary>
    private async Task BuildAdmOverlayAsync(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend, bool byRegion)
    {
        if (_stats is null) return;

        var adm = await _stats.GetLatestAdmAsync();

        var values = byRegion && adm.Count > 0
            ? await _map.GetRegionAveragesAsync(adm)
            : byRegion ? [] : adm;

        foreach (var n in g.Nodes)
        {
            if (!values.TryGetValue(n.Id, out var v))
            {
                styles[n.Id] = new MapNodeStyle(HeatNone, Detail: MapText.NodeNoSovStructure);
                continue;
            }

            // Anchored to ADM's own 1-6 range rather than to the values present, so a region
            // that happens to be uniformly high still reads high instead of being rescaled
            // back down to the middle of the ramp.
            styles[n.Id] = new MapNodeStyle(
                Heat((v - 1.0) / 5.0),
                Caption: v.ToString("F1"),
                Detail: string.Format(byRegion ? MapText.NodeAdmRegionAverage : MapText.NodeAdm, v));
        }

        AddHeatLegend(legend, "1.0", "6.0");
    }

    /// <summary>An industry activity as the cost-index tooltip names it; ESI's own word, spaced
    /// out, for one not listed.</summary>
    private static string IndexActivityName(string activity) => activity switch
    {
        "manufacturing"                   => MapText.IndexActivityManufacturing,
        "reaction"                        => MapText.IndexActivityReaction,
        "researching_material_efficiency" => MapText.IndexActivityMeResearch,
        "researching_time_efficiency"     => MapText.IndexActivityTeResearch,
        "copying"                         => MapText.IndexActivityCopying,
        "invention"                       => MapText.IndexActivityInvention,
        _                                 => activity.Replace('_', ' '),
    };

    /// <summary>
    /// Colours by industry cost index for one activity. The index is a small fraction — a busy
    /// manufacturing hub sits a few percent — so the ramp is scaled to the values actually
    /// present rather than to a fixed 0-100%.
    /// </summary>
    private async Task BuildIndustryOverlayAsync(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend,
        string activity, bool byRegion)
    {
        if (_stats is null) return;

        var idx = await _stats.GetLatestIndustryAsync(activity);

        // Regions have no index of their own; averaging their systems is the honest summary.
        var values = byRegion ? new Dictionary<int, double>() : idx;
        if (byRegion && idx.Count > 0)
        {
            var byRegionAvg = await _map.GetRegionAveragesAsync(idx);
            values = byRegionAvg;
        }

        // Scaled to what is on screen, so a region's own spread is visible rather than being
        // flattened against the universe-wide peak.
        var max = VisibleMax(g, values);

        foreach (var n in g.Nodes)
        {
            var v = values.GetValueOrDefault(n.Id);
            var t = max > 0 ? v / max : 0;
            styles[n.Id] = new MapNodeStyle(
                v > 0 ? Heat(t) : HeatNone,
                Caption: v > 0 ? $"{v * 100:F2}%" : "—",
                Detail: v > 0
                    ? string.Format(byRegion ? MapText.NodeIndexRegionAverage : MapText.NodeIndex,
                                    IndexActivityName(activity), v * 100)
                    : MapText.NodeNoIndex);
        }

        AddHeatLegend(legend, MapText.LegendLowest,
            max > 0
                ? string.Format(byRegion ? MapText.LegendHighestRegionShown : MapText.LegendHighestSystemShown,
                                max * 100)
                : MapText.LegendNoData);
    }

    /// <summary>
    /// Jumps and NPC kills, from CCP's own hourly counts.
    ///
    /// Only these two measures are served from here. Ship and pod kills used to be as well, but
    /// CCP's snapshots overlap — the same kills appear in consecutive hourly files — so summing
    /// a window from them roughly doubles the real figure. Those two now come from stored
    /// killmails instead (UniverseMapService.GetKillCountsAsync, which documents the evidence).
    ///
    /// The same overlap almost certainly affects these two as well; there is simply no second
    /// source to cross-check them against. NPC kills produce no killmails at all, and nobody
    /// publishes jump counts. Read them as relative activity, not as exact totals.
    /// </summary>
    private async Task BuildActivityOverlayAsync(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend,
        string measure, int days, bool byRegion)
    {
        if (_stats is null) return;

        // Always through the windowed accessor: hourly rows survive only a day by default, so
        // reading them directly for a 7-day window would return a day and look convincing.
        var activity = await _stats.GetActivityWindowAsync(days);

        var jumps = measure == "jumps";

        var bySystem = activity.ToDictionary(
            kv => kv.Key,
            kv => jumps ? kv.Value.ShipJumps : kv.Value.NpcKills);

        var counts = byRegion
            ? await _map.GetRegionSumsAsync(bySystem)
            : bySystem;

        BuildCountOverlay(g, styles, legend, counts, Counted(jumps
            ? nameof(MapText.CountJumpsOther)
            : nameof(MapText.CountNpcKillsOther)));
    }

    /// <summary>
    /// Faction warfare: colour by who holds the system, caption by how contested it is.
    /// </summary>
    private async Task BuildFactionWarfareOverlayAsync(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend, bool byRegion)
    {
        if (_stats is null) return;

        var fw       = await _stats.GetLatestFactionWarfareAsync();
        var tiers    = FwTiers(fw, g);
        // As shown — only ever the tooltip and legend text, looked up by id.
        var factions = (await _stats.GetFactionNamesAsync())
            .ToDictionary(kv => kv.Key, kv => SdeNames.Faction(kv.Key, kv.Value));
        var neutral  = Color.Parse("#2e2e3a");

        // Only four militias hold faction-warfare space, so fixed hues read better than
        // generated ones and stay recognisable between sessions.
        var hues = fw.Values.Select(f => f.OccupierFactionId).Distinct().OrderBy(x => x)
            .Select((id, i) => (id, h: i * 90.0 + 15))
            .ToDictionary(x => x.id, x => x.h);

        foreach (var n in g.Nodes)
        {
            if (byRegion || !fw.TryGetValue(n.Id, out var f))
            {
                styles[n.Id] = new MapNodeStyle(neutral, Detail: byRegion
                    ? MapText.TipOpenRegionForFw
                    : MapText.NodeNotFwSpace);
                continue;
            }

            var contested = f.VictoryPointsThreshold > 0
                ? 100.0 * f.VictoryPoints / f.VictoryPointsThreshold
                : 0;

            // The militia's hue; how bright, by where the war is — the front line bright,
            // command operations softer, the rearguard dim. Being fought over is the dashed
            // outline, so it shows whatever the shade, and the caption says how far along.
            var tier   = tiers.GetValueOrDefault(n.Id, FwTier.Rearguard);
            var (s, v) = FwShade(tier);
            var fought = f.ContestedState is "contested" or "vulnerable";

            styles[n.Id] = new MapNodeStyle(
                FromHsv(hues.GetValueOrDefault(f.OccupierFactionId), s, v),
                Caption: contested > 0 ? $"{contested:F0}%" : FwTierLabel(tier),
                Detail: $"{factions.GetValueOrDefault(f.OccupierFactionId, MapText.FactionUnknown)} · " +
                        $"{FwTierLabel(tier)} · {ContestedLabel(f.ContestedState)}" +
                        (f.VictoryPointsThreshold > 0
                            ? " · " + string.Format(MapText.NodeVictoryPoints,
                                                    f.VictoryPoints, f.VictoryPointsThreshold)
                            : ""),
                Dashed: fought);
        }

        foreach (var (id, h) in hues)
            legend.Add(new LegendEntryVm(factions.GetValueOrDefault(id, string.Format(MapText.FactionNumbered, id)),
                FromHsv(h, 0.85, 1.0)));
        foreach (var t in new[] { FwTier.Frontline, FwTier.Command, FwTier.Rearguard })
        {
            var (_, v) = FwShade(t);
            legend.Add(new LegendEntryVm(string.Format(MapText.LegendFwTier, FwTierLabel(t), tiers.Values.Count(x => x == t)),
                FromHsv(0, 0, v * 0.85)));
        }
        legend.Add(new LegendEntryVm(string.Format(MapText.LegendFwContested,
            fw.Values.Count(f => f.ContestedState is "contested" or "vulnerable")), neutral));
        legend.Add(new LegendEntryVm(MapText.LegendNotFwSpace, neutral));
    }

    /// <summary>Where a faction-warfare system stands in the war.</summary>
    internal enum FwTier { Frontline, Command, Rearguard }

    /// <summary>
    /// Each faction-warfare system's place in the war, from who occupies it and its gates: a
    /// front line borders a system occupied by another militia; command operations border their
    /// own militia's front line; everything else a militia holds is its rearguard. Read off the
    /// map's own gate links.
    /// </summary>
    internal static Dictionary<int, FwTier> FwTiers(IReadOnlyDictionary<int, EveConsole.Models.MapFactionWarfare> fw, MapGraph g)
    {
        var tiers = new Dictionary<int, FwTier>();
        if (fw.Count == 0) return tiers;

        var next = new Dictionary<int, List<int>>();
        void Link(int a, int b)
        {
            if (!next.TryGetValue(a, out var l)) next[a] = l = [];
            l.Add(b);
        }
        foreach (var e in g.Edges)
            if (fw.ContainsKey(e.FromId) && fw.ContainsKey(e.ToId)) { Link(e.FromId, e.ToId); Link(e.ToId, e.FromId); }
        IEnumerable<int> Near(int id) => next.TryGetValue(id, out var l) ? l : [];

        foreach (var (id, f) in fw)
            if (Near(id).Any(n => fw[n].OccupierFactionId != f.OccupierFactionId)) tiers[id] = FwTier.Frontline;
        foreach (var (id, f) in fw)
        {
            if (tiers.ContainsKey(id)) continue;
            tiers[id] = Near(id).Any(n => tiers.TryGetValue(n, out var t) && t == FwTier.Frontline
                                          && fw[n].OccupierFactionId == f.OccupierFactionId)
                ? FwTier.Command : FwTier.Rearguard;
        }
        return tiers;
    }

    private static string FwTierLabel(FwTier tier) => tier switch
    {
        FwTier.Frontline => MapText.FwFrontline,
        FwTier.Command   => MapText.FwCommandOps,
        _                => MapText.FwRearguard,
    };

    /// <summary>Saturation and brightness by tier: the front line bright, the rearguard dim.</summary>
    private static (double S, double V) FwShade(FwTier tier) => tier switch
    {
        FwTier.Frontline => (0.85, 1.00),
        FwTier.Command   => (0.55, 0.75),
        _                => (0.35, 0.50),
    };

    /// <summary>A faction-warfare system's state as shown; ESI's own word for one not listed.
    /// The overlay compares ESI's word, never this.</summary>
    private static string ContestedLabel(string state) => state switch
    {
        "captured"    => MapText.FwCaptured,
        "contested"   => MapText.FwContested,
        "uncontested" => MapText.FwUncontested,
        "vulnerable"  => MapText.FwVulnerable,
        _             => state,
    };

    /// <summary>An incursion's state as shown; ESI's own word for one not listed. The colours are
    /// keyed on ESI's word, never on this.</summary>
    private static string IncursionStateLabel(string state) => state switch
    {
        "established" => MapText.IncursionEstablished,
        "mobilizing"  => MapText.IncursionMobilizing,
        "withdrawing" => MapText.IncursionWithdrawing,
        _             => state,
    };

    /// <summary>
    /// Incursions are scoped to a constellation, not a system, so every system in an affected
    /// constellation is coloured and the staging system is called out.
    /// </summary>
    private async Task BuildIncursionOverlayAsync(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend, bool byRegion)
    {
        if (_stats is null) return;

        var inc      = await _stats.GetLatestIncursionsAsync();
        var factions = await _stats.GetFactionNamesAsync();
        var places   = await _stats.GetConstellationPlacesAsync(inc.Keys);
        var quiet    = Color.Parse("#2a2a34");
        var staging  = Color.Parse("#ff4f4f");

        var stateColor = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            ["established"] = Color.Parse("#c8543f"),
            ["mobilizing"]  = Color.Parse("#e0913c"),
            ["withdrawing"] = Color.Parse("#9a7a5a"),
        };

        string Faction(int id) => SdeNames.Faction(id, factions.GetValueOrDefault(id, ""));
        string Line(EveConsole.Models.MapIncursion i) =>
            string.Format(MapText.IncursionLine,
                places.TryGetValue(i.ConstellationId, out var p) ? SdeNames.Constellation(i.ConstellationId, p.Name) : "",
                IncursionStateLabel(i.State), i.Influence * 100, Faction(i.FactionId))
            + (i.HasBoss ? " · " + MapText.NodeBossUp : "");
        // The worst first: an established incursion is the one to know about.
        static int Rank(string state) => state.ToLowerInvariant() switch { "established" => 0, "mobilizing" => 1, "withdrawing" => 2, _ => 3 };

        foreach (var n in g.Nodes)
        {
            // Zoomed out: each region with incursions in it, coloured by the most advanced one,
            // its hover listing them all.
            if (byRegion)
            {
                var here = inc.Values.Where(i => places.TryGetValue(i.ConstellationId, out var p) && p.RegionId == n.RegionId)
                                     .OrderBy(i => Rank(i.State)).ToList();
                styles[n.Id] = here.Count == 0
                    ? new MapNodeStyle(quiet, Detail: MapText.NodeNoIncursion)
                    : new MapNodeStyle(stateColor.GetValueOrDefault(here[0].State, quiet),
                          Caption: IncursionStateLabel(here[0].State),
                          Detail: string.Join("\n", here.Select(Line)));
                continue;
            }

            if (n.ConstellationId == 0 || !inc.TryGetValue(n.ConstellationId, out var i))
            {
                styles[n.Id] = new MapNodeStyle(quiet, Detail: MapText.NodeNoIncursion);
                continue;
            }

            var isStaging = n.Id == i.StagingSystemId;
            styles[n.Id] = new MapNodeStyle(
                isStaging ? staging : stateColor.GetValueOrDefault(i.State, quiet),
                Caption: isStaging ? MapText.NodeStaging : $"{i.Influence * 100:F0}%",
                Detail: IncursionStateLabel(i.State) +
                        (isStaging ? " · " + MapText.NodeStagingSystem : "") +
                        " · " + string.Format(MapText.NodeInfluence, i.Influence * 100) +
                        (i.HasBoss ? " · " + MapText.NodeBossUp : "") +
                        " · " + Faction(i.FactionId));
        }

        legend.Add(new LegendEntryVm(MapText.LegendStagingSystem, staging));
        foreach (var (state, c) in stateColor) legend.Add(new LegendEntryVm(IncursionStateLabel(state), c));
        legend.Add(new LegendEntryVm(string.Format(MapText.LegendIncursionsActive, inc.Count), quiet));
    }

    // ── Shared heat scale ────────────────────────────────────────────────────
    //
    // One scale for every numeric overlay — indices, ADM, kills, jumps, stations — so a colour
    // means the same thing whichever one is selected. Light green at the low end rising to red
    // at the high end, and no tint at all for zero, which keeps "nothing here" visually
    // distinct from "a little of something" instead of being the bottom of the ramp.

    private static readonly Color HeatNone = Color.Parse("#2b2b35");
    private static readonly Color HeatLow  = Color.Parse("#a9e3a0");
    private static readonly Color HeatMid  = Color.Parse("#e9d24d");
    private static readonly Color HeatHigh = Color.Parse("#d43f2f");

    private static Color Heat(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t < 0.5
            ? Lerp(HeatLow, HeatMid, t * 2)
            : Lerp(HeatMid, HeatHigh, (t - 0.5) * 2);
    }

    private static void AddHeatLegend(List<LegendEntryVm> legend, string low, string high)
    {
        legend.Add(new LegendEntryVm(low,  HeatLow));
        legend.Add(new LegendEntryVm("",   HeatMid));
        legend.Add(new LegendEntryVm(high, HeatHigh));
        legend.Add(new LegendEntryVm(MapText.LegendNone, HeatNone));
    }

    /// <summary>
    /// Largest value among the nodes the map is actually about.
    ///
    /// Scaling to the whole universe made every region except the busiest look uniformly cold —
    /// a null-sec region topping out at 6.4% manufacturing rendered green-yellow because Jita sits
    /// at 17%, using two colour bands across all its systems instead of five. Anchoring to what is on
    /// screen spreads the ramp across the map in front of you, and the legend names the value
    /// it corresponds to so the absolute number is never lost.
    ///
    /// Gateway systems are excluded even though they are drawn: they belong to the neighbouring
    /// region, and a single border system next to a trade hub would otherwise flatten the whole
    /// region's scale — the very problem this is fixing. They clamp to the top of the ramp.
    /// </summary>
    private static double VisibleMax(MapGraph g, IReadOnlyDictionary<int, double> values)
    {
        double max = 0;
        foreach (var n in g.Nodes)
            if (!n.IsOutsideRegion && values.TryGetValue(n.Id, out var v) && v > max) max = v;
        return max;
    }

    private static int VisibleMax(MapGraph g, IReadOnlyDictionary<int, int> values)
    {
        var max = 0;
        foreach (var n in g.Nodes)
            if (!n.IsOutsideRegion && values.TryGetValue(n.Id, out var v) && v > max) max = v;
        return max;
    }

    /// <summary>
    /// Docking infrastructure, split into the two kinds because they are known to very different
    /// degrees: the SDE lists every NPC station, while player structures are only those this app
    /// has actually seen through an authenticated request. Showing one total would hide that.
    /// The heat follows the combined count; the caption gives both.
    /// </summary>
    private async Task BuildStationOverlayAsync(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend, bool byRegion)
    {
        var npc     = await _map.GetStationCountsAsync(byRegion);
        var players = await _map.GetPlayerStructureCountsAsync(byRegion);

        var totals = new Dictionary<int, int>();
        foreach (var n in g.Nodes)
        {
            var t = npc.GetValueOrDefault(n.Id) + players.GetValueOrDefault(n.Id);
            if (t > 0) totals[n.Id] = t;
        }

        var max = VisibleMax(g, totals);

        foreach (var n in g.Nodes)
        {
            var s = npc.GetValueOrDefault(n.Id);
            var p = players.GetValueOrDefault(n.Id);
            var t = s + p;
            var heat = max > 0 && t > 0 ? Math.Log(1 + t) / Math.Log(1 + max) : 0;

            styles[n.Id] = new MapNodeStyle(
                t > 0 ? Heat(heat) : HeatNone,
                Caption: t > 0 ? $"{s}/{p}" : "—",
                Detail: t > 0
                    ? Plurals.Format(MapText.ResourceManager, nameof(MapText.CountNpcStationsOther), s) + " · " +
                      Plurals.Format(MapText.ResourceManager, nameof(MapText.CountKnownStructuresOther), p)
                    : MapText.NodeNoStations);
        }

        AddHeatLegend(legend, MapText.LegendNpcPlayer,
            max > 0 ? string.Format(MapText.LegendMostShown, max) : MapText.LegendNoData);
    }

    /// <summary>A counted phrase from one of MapText's plural families, named by its Other entry.</summary>
    private static Func<int, string> Counted(string otherKey) =>
        n => Plurals.Format(MapText.ResourceManager, otherKey, n);

    /// <param name="describe">The tooltip's line for a count, e.g. "3 moons".</param>
    private static void BuildCountOverlay(
        MapGraph g, Dictionary<int, MapNodeStyle> styles, List<LegendEntryVm> legend,
        Dictionary<int, int> counts, Func<int, string> describe)
    {
        var max = VisibleMax(g, counts);

        foreach (var n in g.Nodes)
        {
            var c = counts.GetValueOrDefault(n.Id);
            // Log scale: a handful of systems carry most of the activity, and a linear ramp
            // leaves everything else indistinguishable at the bottom.
            var t = max > 0 && c > 0 ? Math.Log(1 + c) / Math.Log(1 + max) : 0;
            styles[n.Id] = new MapNodeStyle(
                c > 0 ? Heat(t) : HeatNone,
                Caption: c > 0 ? c.ToString("N0") : "—",
                Detail: describe(c));
        }

        AddHeatLegend(legend, MapText.LegendLowest,
            max > 0 ? string.Format(MapText.LegendHighestShown, max) : MapText.LegendNoData);
    }

    private static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    private static Color FromHsv(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60  => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _     => (c, 0d, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}
