using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Intel;
using ReactiveUI;

namespace EveConsole.ViewModels;

/// <summary>One of the capsuleer's characters, as the route planner offers them: whose alliance
/// decides which jump bridges are open, and where they are now.</summary>
public sealed record RouteCharacter(long Id, string Name, long? AllianceId, int? SystemId, string SystemName, bool Online)
{
    public string Label => Online && SystemId is int id
        ? string.Format(MapText.RouteCharacterAt, Name, SdeNames.SolarSystem(id, SystemName))
        : Name;
    public override string ToString() => Label;
}

/// <summary>
/// The map tool's route planner: from a system to a system, by way of any stops between, through stargates, the jump bridges
/// the chosen character's alliance may use, and Thera and Turnur's wormholes, keeping out of the
/// avoid list. The route is listed jump by jump, drawn on a map tab, can be saved under a name, and can be sent to the
/// game's autopilot.
/// </summary>
public sealed class RouteTabViewModel : MapTabViewModel
{
    private readonly RoutePlannerService             _planner;
    private readonly UniverseMapService              _map;
    private readonly CharacterWhereabouts?          _whereabouts;
    private readonly GameData?                      _gameData;
    private readonly MapStatsService?                _stats;

    public RouteTabViewModel(MapToolViewModel tool, RoutePlannerService planner, UniverseMapService map,
                             CharacterWhereabouts? whereabouts, GameData? gameData, MapStatsService? stats,
                             SavedRouteStore? saved = null, AppErrorLogger? errors = null) : base(tool)
    {
        _planner = planner;
        _map     = map;
        _whereabouts = whereabouts;
        _gameData    = gameData;
        _stats   = stats;

        Preferences =
        [
            new(RoutePreference.Shortest,   MapText.RouteShortest),
            new(RoutePreference.Safer,      MapText.RouteSafer),
            new(RoutePreference.LessSecure, MapText.RouteLessSecure),
        ];
        _preference = Preferences[0];

        ShipSizes =
        [
            new("small",   MapText.ShipSizeSmall),
            new("medium",  MapText.ShipSizeMedium),
            new("large",   MapText.ShipSizeLarge),
            new("xlarge",  MapText.ShipSizeXLarge),
        ];
        _shipSize = ShipSizes[2];

        PlanCommand           = ReactiveCommand.CreateFromTask(async () => { await PlanAsync(); });
        SwapCommand           = ReactiveCommand.Create(TurnRound);
        AddStopCommand        = ReactiveCommand.Create(AddPickedStop);
        BestOrderCommand      = ReactiveCommand.CreateFromTask(BestOrderAsync);
        FromHereCommand       = ReactiveCommand.Create(FromHere);
        ClearCommand          = ReactiveCommand.Create(ClearRoute);
        AddAvoidCommand       = ReactiveCommand.Create(AddAvoid);
        ToggleAvoidListCommand = ReactiveCommand.Create(() => { ShowAvoidList = !ShowAvoidList; });
        foreach (var c in new IHandleObservableErrors[] { PlanCommand, BestOrderCommand })
            c.ThrownExceptions.Subscribe(ex => Message = string.Format(CommonText.ErrorWithMessage, ex.Message));

        // Suggestions for the pickers: systems, each with its region, and constellations and regions too for the avoid list.
        this.WhenAnyValue(x => x.FromText).Skip(1).Throttle(TimeSpan.FromMilliseconds(180))
            .SelectMany(t => Observable.FromAsync(() => SuggestAsync(t, FromPlaces))).Subscribe();
        this.WhenAnyValue(x => x.ToText).Skip(1).Throttle(TimeSpan.FromMilliseconds(180))
            .SelectMany(t => Observable.FromAsync(() => SuggestAsync(t, ToPlaces))).Subscribe();
        this.WhenAnyValue(x => x.AvoidText).Skip(1).Throttle(TimeSpan.FromMilliseconds(180))
            .SelectMany(t => Observable.FromAsync(() => SuggestAsync(t, AvoidPlaces, areas: true))).Subscribe();
        this.WhenAnyValue(x => x.StopText).Skip(1).Throttle(TimeSpan.FromMilliseconds(180))
            .SelectMany(t => Observable.FromAsync(() => SuggestAsync(t, StopPlaces))).Subscribe();
        this.WhenAnyValue(x => x.StopPick).Where(p => p is not null)
            .Subscribe(_ => OnUi.Post(AddPickedStop));

        // What is on screen against the saved route in use.
        this.WhenAnyValue(x => x.From, x => x.To, x => x.ReturnsToStart, x => x.Preference, x => x.UseBridges, x => x.UseWormholes, x => x.ShipSize)
            .Subscribe(_ => TripChanged());
        Stops.CollectionChanged += (_, _) => TripChanged();
        if (saved is not null)
            Saved = new SavedRoutesViewModel(saved, errors) { Current = CurrentTripAsync, Open = OpenSavedAsync, ListRead = TripChanged };
        this.WhenAnyValue(x => x.AvoidPick).Where(p => p is not null)
            .Subscribe(_ => OnUi.Post(AddAvoid));

        RouteAvoidList.Changed += OnAvoidChanged;
        _ = ShowAvoidAsync();
        _ = LoadCharactersAsync();

        // Who is online changes as characters log in and out: the pick list and "Here" follow it.
        _characterRefresh = Observable.Interval(TimeSpan.FromSeconds(30))
            .Subscribe(tick => _ = LoadCharactersAsync());
    }

    private readonly IDisposable _characterRefresh;

    private void OnAvoidChanged() => OnUi.Post(() => _ = ShowAvoidAsync());

    /// <summary>Closed: the refresh stops and the avoid list is no longer followed. The map tool
    /// takes the route off the maps.</summary>
    public override void OnClosed()
    {
        _characterRefresh.Dispose();
        RouteAvoidList.Changed -= OnAvoidChanged;
    }

    public override string TabTitle => MapText.RoutePlannerTab;
    public override string TabGlyph => "➜";

    // ── Who and where ────────────────────────────────────────────────────────

    public ObservableCollection<RouteCharacter> Characters { get; } = [];

    private RouteCharacter? _character;
    public RouteCharacter? Character
    {
        get => _character;
        set
        {
            this.RaiseAndSetIfChanged(ref _character, value);
            this.RaisePropertyChanged(nameof(CanStartHere));
        }
    }

    public bool CanStartHere => Character is { Online: true, SystemId: not null };

    private async Task LoadCharactersAsync()
    {
        if (_whereabouts is null) return;
        try
        {
            var list = (await _whereabouts.AllAsync())
                           .Select(c => new RouteCharacter(c.Id, c.Name, c.AllianceId, c.SystemId, c.System, c.Online))
                           .OrderByDescending(c => c.Online).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                           .ToList();
            await OnUi.InvokeAsync(() =>
            {
                // ⚠️ Changed entry by entry, never cleared and refilled: a ComboBox whose list is
                // emptied loses its selection. Unchanged — the usual case every 30 s — touches nothing.
                if (Characters.SequenceEqual(list)) return;
                var keep = Character?.Id;
                for (var i = 0; i < list.Count; i++)
                {
                    if (i < Characters.Count) { if (Characters[i] != list[i]) Characters[i] = list[i]; }
                    else Characters.Add(list[i]);
                }
                while (Characters.Count > list.Count) Characters.RemoveAt(Characters.Count - 1);
                Character = Characters.FirstOrDefault(c => c.Id == keep) ?? Characters.FirstOrDefault();
                if (From is null && CanStartHere) FromHere();
            });
        }
        catch (Exception ex) { Message = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    public ObservableCollection<PlaceMatch> FromPlaces  { get; } = [];
    public ObservableCollection<PlaceMatch> ToPlaces    { get; } = [];
    public ObservableCollection<PlaceMatch> AvoidPlaces { get; } = [];

    private string _fromText = "";
    public string FromText { get => _fromText; set => this.RaiseAndSetIfChanged(ref _fromText, value); }

    private string _toText = "";
    public string ToText { get => _toText; set => this.RaiseAndSetIfChanged(ref _toText, value); }

    private PlaceMatch? _from;
    public PlaceMatch? From { get => _from; set => this.RaiseAndSetIfChanged(ref _from, value); }

    private PlaceMatch? _to;
    public PlaceMatch? To { get => _to; set => this.RaiseAndSetIfChanged(ref _to, value); }

    /// <summary>Starts the route where the chosen character is.</summary>
    private void FromHere()
    {
        if (Character is not { SystemId: int id } c) return;
        var place = new PlaceMatch(c.SystemName, "", 0, id);
        FromPlaces.Clear();
        FromPlaces.Add(place);
        From     = place;
        FromText = place.Label;
    }

    /// <summary>Plans to the given system: what "route to here" elsewhere in the map tool does.</summary>
    public void SetDestination(int systemId, string englishName)
    {
        var place = new PlaceMatch(englishName, "", 0, systemId);
        ToPlaces.Clear();
        ToPlaces.Add(place);
        To     = place;
        ToText = place.Label;
    }

    private async Task SuggestAsync(string text, ObservableCollection<PlaceMatch> into, bool areas = false)
    {
        try
        {
            var found = (await _map.SearchPlacesAsync(text, shownNames: true, constellations: areas)).Where(p => p.IsSystem || areas).ToList();
            await OnUi.InvokeAsync(() =>
            {
                into.Clear();
                foreach (var p in found) into.Add(p);
            });
        }
        catch
        {
            // The old suggestions stay; the next keystroke asks again.
        }
    }

    // ── How ──────────────────────────────────────────────────────────────────

    public IReadOnlyList<Choice<RoutePreference>> Preferences { get; }

    private Choice<RoutePreference> _preference;
    public Choice<RoutePreference> Preference
    {
        get => _preference;
        set { if (value is not null) this.RaiseAndSetIfChanged(ref _preference, value); }
    }

    private bool _useBridges = true;
    public bool UseBridges { get => _useBridges; set => this.RaiseAndSetIfChanged(ref _useBridges, value); }

    private bool _useWormholes = true;
    /// <summary>Thera and Turnur's connections, as EVE-Scout lists them.</summary>
    public bool UseWormholes { get => _useWormholes; set => this.RaiseAndSetIfChanged(ref _useWormholes, value); }

    /// <summary>The largest wormhole size the ship needs: EVE-Scout's words, shown as hull classes.</summary>
    public IReadOnlyList<Choice<string>> ShipSizes { get; }

    private Choice<string> _shipSize;
    public Choice<string> ShipSize
    {
        get => _shipSize;
        set { if (value is not null) this.RaiseAndSetIfChanged(ref _shipSize, value); }
    }

    // ── Avoid list ───────────────────────────────────────────────────────────

    public ObservableCollection<AvoidRowVm> Avoid { get; } = [];

    private bool _showAvoidList;
    public bool ShowAvoidList { get => _showAvoidList; set => this.RaiseAndSetIfChanged(ref _showAvoidList, value); }

    private string _avoidSummary = "";
    public string AvoidSummary { get => _avoidSummary; private set => this.RaiseAndSetIfChanged(ref _avoidSummary, value); }

    private string _avoidText = "";
    public string AvoidText { get => _avoidText; set => this.RaiseAndSetIfChanged(ref _avoidText, value); }

    private PlaceMatch? _avoidPick;
    public PlaceMatch? AvoidPick { get => _avoidPick; set => this.RaiseAndSetIfChanged(ref _avoidPick, value); }

    private void AddAvoid()
    {
        if (AvoidPick is not { } p) return;
        RouteAvoidList.Add(p.IsSystem ? p.SystemId : p.IsConstellation ? p.ConstellationId : p.RegionId);
        AvoidPick = null;
        AvoidText = "";
    }

    /// <summary>The list with names and regions, read from the SDE.</summary>
    private async Task ShowAvoidAsync()
    {
        var entries = RouteAvoidList.Entries;
        var rows = new List<AvoidRowVm>();
        if (_gameData is not null && entries.Count > 0)
        {
            try
            {
                var systems = await _gameData.SystemsAsync(entries.Where(e => AvoidRules.KindOf(e) is AvoidKind.System or AvoidKind.AllowedSystem).Select(Math.Abs));
                var constellations = await _gameData.ConstellationNamesAsync(entries.Where(e => AvoidRules.KindOf(e) == AvoidKind.Constellation));
                var regions = await _gameData.RegionNamesAsync();
                foreach (var e in entries)
                    switch (AvoidRules.KindOf(e))
                    {
                        case AvoidKind.Constellation when constellations.TryGetValue(e, out var c):
                            rows.Add(new AvoidRowVm(e, SdeNames.Constellation(e, c), MapText.AvoidConstellation, ""));
                            break;
                        case AvoidKind.Region when regions.TryGetValue(e, out var r):
                            rows.Add(new AvoidRowVm(e, SdeNames.Region(e, r), MapText.GoToRegion, ""));
                            break;
                        case AvoidKind.System or AvoidKind.AllowedSystem when systems.TryGetValue(Math.Abs(e), out var s):
                            rows.Add(new AvoidRowVm(e, s.Shown, e < 0 ? MapText.AvoidAllowed : s.ShownRegion, s.Security.ToString("0.0", CultureInfo.CurrentCulture)));
                            break;
                    }
            }
            catch { /* the list shows what it can */ }
        }
        await OnUi.InvokeAsync(() =>
        {
            Avoid.Clear();
            // Regions first, then constellations, systems, and last the systems allowed all the same.
            foreach (var r in rows.OrderByDescending(r => AvoidRules.KindOf(r.Entry) is var kind && kind == AvoidKind.AllowedSystem ? -1 : (int)kind)
                                  .ThenBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase)) Avoid.Add(r);
            AvoidSummary = string.Format(MapText.AvoidSummary, RouteAvoidList.Ids.Count);
        });
    }

    // ── The route ────────────────────────────────────────────────────────────

    public ObservableCollection<RouteStepRowVm> Steps { get; } = [];

    private RoutePlan? _plan;
    public bool HasRoute => _plan is { NoRoute: false, Steps.Count: > 0 };

    private string _summary = "";
    public string Summary { get => _summary; private set => this.RaiseAndSetIfChanged(ref _summary, value); }

    private string _message = "";
    public string Message { get => _message; private set => this.RaiseAndSetIfChanged(ref _message, value); }

    public ReactiveCommand<Unit, Unit> PlanCommand           { get; }
    public ReactiveCommand<Unit, Unit> SwapCommand           { get; }
    public ReactiveCommand<Unit, Unit> FromHereCommand       { get; }
    public ReactiveCommand<Unit, Unit> ClearCommand          { get; }

    private bool _showOnMap = UiState.GetBool(UiState.RouteShowOnMap, true);
    /// <summary>Whether the route is drawn on the map tabs. Remembered.</summary>
    public bool ShowOnMap
    {
        get => _showOnMap;
        set
        {
            this.RaiseAndSetIfChanged(ref _showOnMap, value);
            UiState.SetBool(UiState.RouteShowOnMap, value);
            PushRoute();
        }
    }

    /// <summary>The route on the maps, or off them, as Show on map and the plan say.</summary>
    private void PushRoute() =>
        Tool.SetRoute(this, ShowOnMap && _plan is { NoRoute: false } plan
            ? plan.Steps.Select(s => new Controls.MapRouteStep(s.SystemId, s.RegionId, s.Hop is RouteHop.Bridge or RouteHop.Wormhole)).ToList()
            : null);

    /// <summary>Clears the route here and on the map. Where it starts stays: usually where the
    /// pilot is.</summary>
    private void ClearRoute()
    {
        _run++;   // one still being planned isn't wanted any more
        _plan = null;
        Steps.Clear();
        Summary = Message = "";
        To = null;
        ToText = "";
        Stops.Clear();
        Options.Clear();
        LegsText = OptionsNote = "";
        Saved?.Cleared();
        this.RaisePropertyChanged(nameof(HasRoute));
        PushRoute();
    }
    public ReactiveCommand<Unit, Unit> AddAvoidCommand       { get; }
    public ReactiveCommand<Unit, Unit> ToggleAvoidListCommand { get; }

    // ── Stops ────────────────────────────────────────────────────────────────

    /// <summary>The stops between the start and the destination, in order.</summary>
    public ObservableCollection<RouteStopVm> Stops { get; } = [];

    public ObservableCollection<PlaceMatch> StopPlaces { get; } = [];

    private string _stopText = "";
    public string StopText { get => _stopText; set => this.RaiseAndSetIfChanged(ref _stopText, value); }

    private PlaceMatch? _stopPick;
    public PlaceMatch? StopPick { get => _stopPick; set => this.RaiseAndSetIfChanged(ref _stopPick, value); }

    private bool _returnsToStart;
    /// <summary>The route ends where it began.</summary>
    public bool ReturnsToStart { get => _returnsToStart; set => this.RaiseAndSetIfChanged(ref _returnsToStart, value); }

    private bool _keepLast = true;
    /// <summary>Best order leaves the last stop last.</summary>
    public bool KeepLast { get => _keepLast; set => this.RaiseAndSetIfChanged(ref _keepLast, value); }

    public ReactiveCommand<Unit, Unit> AddStopCommand   { get; }
    public ReactiveCommand<Unit, Unit> BestOrderCommand { get; }

    /// <summary>The start, the stops and the destination: those that are chosen.</summary>
    private List<PlaceMatch> Places() =>
        [.. new[] { From }.Concat(Stops.Select(s => s.Place)).Append(To).Where(p => p is { IsSystem: true }).Select(p => p!)];

    private void Show(IReadOnlyList<PlaceMatch> places)
    {
        SetEnd(places.Count > 0 ? places[0] : null, FromPlaces, p => From = p, s => FromText = s);
        SetEnd(places.Count > 1 ? places[^1] : null, ToPlaces, p => To = p, s => ToText = s);
        Stops.Clear();
        for (var i = 1; i < places.Count - 1; i++) Stops.Add(new RouteStopVm(this, places[i]));
    }

    private static void SetEnd(PlaceMatch? place, ObservableCollection<PlaceMatch> offered, Action<PlaceMatch?> set, Action<string> setText)
    {
        offered.Clear();
        if (place is not null) offered.Add(place);
        set(place);
        setText(place?.Label ?? "");
    }

    private void AddPickedStop()
    {
        if (StopPick is not { IsSystem: true } p) return;
        AddStop(p);
        StopPick = null;
        StopText = "";
    }

    /// <summary>Adds a stop after the others, before the destination. False when the route has as many as it can.</summary>
    public bool AddStop(PlaceMatch place)
    {
        if (Places().Count >= RoutePlannerService.MaxStops)
        {
            Message = string.Format(MapText.RouteTooManyStops, RoutePlannerService.MaxStops);
            return false;
        }
        Stops.Add(new RouteStopVm(this, place));
        return true;
    }

    /// <summary>Adds the systems named in a text, one to a line or between commas, and says which names aren't systems.</summary>
    public async Task AddPastedAsync(string? text)
    {
        Message = "";
        var names = (text ?? "").Split(['\n', '\r', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => System.Text.RegularExpressions.Regex.Replace(n, @"^\d+[.)]\s+", "")).Where(n => n.Length > 0).ToList();
        if (names.Count == 0) { Message = MapText.RouteNothingToPaste; return; }

        var (added, unknown) = (0, new List<string>());
        foreach (var name in names)
        {
            var hit = (await _map.SearchPlacesAsync(name, shownNames: true)).FirstOrDefault(p => p.IsSystem
                && (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Label, name, StringComparison.OrdinalIgnoreCase)));
            if (hit is null) unknown.Add(name.Length > 40 ? name[..40] + "…" : name);
            else if (AddStop(hit)) added++;
            else return;   // full, and said so
        }
        if (unknown.Count > 0)
            Message = string.Format(MapText.RoutePasteUnknown, added, string.Join(CommonText.ListSeparator, unknown.Take(10)) + (unknown.Count > 10 ? "…" : ""));
    }

    public void RemoveStop(RouteStopVm stop) => Stops.Remove(stop);

    public void MoveStop(RouteStopVm stop, int to)
    {
        var from = Stops.IndexOf(stop);
        if (from >= 0 && to >= 0 && to < Stops.Count && to != from) Stops.Move(from, to);
    }

    /// <summary>The same way back: the last stop is where it starts, and the start its end.</summary>
    private void TurnRound()
    {
        if (Stops.Count > 0) { var places = Places(); places.Reverse(); Show(places); return; }
        var (from, to, fromText, toText) = (From, To, FromText, ToText);
        (From, To) = (to, from);
        (FromText, ToText) = (toText, fromText);
    }

    private async Task BestOrderAsync()
    {
        var places = Places();
        if (places.Count < 3) { Message = MapText.RouteOrderNeedsStops; return; }
        var ids = places.Select(p => p.SystemId).ToList();
        if (ReturnsToStart) ids.Add(ids[0]);
        var lastStays = ReturnsToStart || KeepLast;
        var (order, isBest) = await Task.Run(() => _planner.BestOrderAsync(ids, Request(Preference.Value), lastStays));

        var same = order.SequenceEqual(Enumerable.Range(0, order.Length));
        if (!same) Show([.. order.Take(places.Count).Select(i => places[i])]);
        if (await PlanAsync() && HasRoute)
            Message = !isBest ? string.Format(MapText.RouteOrderGood, StopOrder.ExactUpTo) : same ? MapText.RouteOrderAlready : MapText.RouteOrderBest;
    }

    // ── Saved routes ─────────────────────────────────────────────────────────

    public SavedRoutesViewModel? Saved { get; }

    private RouteTrip Trip() => new([.. Places().Select(p => p.SystemId)], ReturnsToStart, Preference.Value, UseBridges, UseWormholes, ShipSize.Value);

    private void TripChanged() => Saved?.Shows(Trip());

    private async Task<(RouteTrip Trip, int Jumps)?> CurrentTripAsync()
    {
        // ⚠️ Not HasRoute alone: the route before is still shown while the stops now chosen can't be planned.
        return await PlanAsync() && HasRoute ? (Trip(), _plan!.Jumps) : null;
    }

    private async Task OpenSavedAsync(NamedRoute route)
    {
        var run   = ++_run;
        var trip  = route.Trip;
        var known = _gameData is null ? [] : await _gameData.SystemsAsync(trip.Stops.Distinct());
        if (run != _run) return;   // another was opened meanwhile
        Preference     = Preferences.FirstOrDefault(p => p.Value == trip.Preference) ?? Preferences[0];
        ShipSize       = ShipSizes.FirstOrDefault(s => s.Value == trip.ShipSize) ?? ShipSizes[2];
        UseBridges     = trip.UseBridges;
        UseWormholes   = trip.UseWormholes;
        ReturnsToStart = trip.ReturnsToStart;
        Show([.. trip.Stops.Where(known.ContainsKey).Select(id => new PlaceMatch(known[id].Name, known[id].ShownRegion, known[id].RegionId, id))]);

        if (await PlanAsync() && HasRoute && _plan!.Jumps > route.Jumps)
            Message = string.Format(MapText.SavedRouteLonger, route.Jumps, _plan.Jumps);
    }

    // ── Planning ─────────────────────────────────────────────────────────────

    /// <summary>The shortest way and the safer one, and the less secure when that is asked for: what each is like, to pick from.</summary>
    public ObservableCollection<RouteOptionVm> Options { get; } = [];

    private string _optionsNote = "";
    /// <summary>Said in place of the choice when there is none: the shortest way is the safer one too.</summary>
    public string OptionsNote { get => _optionsNote; private set => this.RaiseAndSetIfChanged(ref _optionsNote, value); }

    private string _legsText = "";
    /// <summary>The jumps from each stop to the next, for a route with stops.</summary>
    public string LegsText { get => _legsText; private set => this.RaiseAndSetIfChanged(ref _legsText, value); }

    private RouteRequest Request(RoutePreference preference) =>
        new(0, 0, preference, RouteAvoidList.Entries, UseBridges, Character?.AllianceId, UseWormholes, ShipSize.Value);

    private int _run;

    /// <summary>False when it can't be planned, or another plan was asked for meanwhile: the latest is shown, however long an older one takes.</summary>
    private async Task<bool> PlanAsync()
    {
        var run    = ++_run;
        var places = Places();
        if (From is not { IsSystem: true } || places.Count < 2)
        {
            Message = MapText.RoutePickBoth;
            return false;
        }
        if (places.Count > RoutePlannerService.MaxStops)
        {
            Message = string.Format(MapText.RouteTooManyStops, RoutePlannerService.MaxStops);
            return false;
        }

        var stops = places.Select(p => p.SystemId).ToList();
        if (ReturnsToStart) stops.Add(stops[0]);
        var wanted   = Preference.Value;
        var requests = new[] { RoutePreference.Shortest, RoutePreference.Safer, wanted }.Distinct().Select(Request).ToList();
        var plans    = new List<RoutePlan>();
        foreach (var r in requests) plans.Add(await Task.Run(() => _planner.PlanTripAsync(stops, r)));
        var plan = plans[requests.FindIndex(r => r.Preference == wanted)];

        // Hostiles placed now, from the shared intel snapshot as the route's character sees them, and
        // the last hour's kills, beside each system.
        var intel = Tool.IntelSnapshots is { } snapshots
            ? await Task.Run(() => snapshots.FreshAsync(LiveIntelService.MaxAge))
            : null;
        var characterId = Character?.Id;
        var systems = plans.SelectMany(p => p.Steps).Select(s => s.SystemId).Distinct().ToList();
        var marks = intel is null ? new Dictionary<int, IntelRouteMark>()
                  : await Task.Run(() => IntelMapView.Route(intel, systems, characterId, AppClock.UtcNow));
        var activity = _stats is null ? new Dictionary<int, MapStatsService.SystemActivity>()
                     : await Task.Run(() => _stats.GetActivityAsync(MapStatsService.BucketOf(AppClock.UtcNow.AddHours(-1))));
        int Kills(int id) => activity.TryGetValue(id, out var k) ? k.ShipKills + k.PodKills : 0;

        if (run != _run) return false;
        _plan = plan;
        Steps.Clear();
        var n = 0;
        foreach (var s in plan.Steps)
            Steps.Add(new RouteStepRowVm(this, s, n++, marks.GetValueOrDefault(s.SystemId), Kills(s.SystemId), intel?.At ?? AppClock.UtcNow));
        this.RaisePropertyChanged(nameof(HasRoute));

        PushRoute();
        Options.Clear();
        OptionsNote = "";
        if (plan.NoRoute)
        {
            Summary = LegsText = "";
            Message = plan.Blocked is { } leg && stops.Count > 2
                ? string.Format(MapText.RouteLegNotFound, LabelOf(places, leg.From), LabelOf(places, leg.To))
                : MapText.RouteNotFound;
            return true;
        }

        Summary  = SummaryOf(plan);
        LegsText = plan.LegJumps.Count < 2 ? "" : string.Join("   ", plan.LegJumps.Select((jumps, i) =>
            string.Format(MapText.RouteLegJumps, i + 1, LabelOf(places, stops[i]), LabelOf(places, stops[i + 1]), jumps)));

        if (plans.TrueForAll(p => p.SameWayAs(plan))) OptionsNote = MapText.RouteSameWay;
        else
            for (var i = 0; i < plans.Count; i++)
            {
                var preference = Preferences.First(p => p.Value == requests[i].Preference);
                var passed = plans[i].Steps.Select(s => s.SystemId).Distinct().ToList();
                Options.Add(new RouteOptionVm(preference.Label, SummaryOf(plans[i]),
                    string.Format(MapText.RouteOptionDanger, passed.Count(marks.ContainsKey), passed.Sum(Kills)), requests[i].Preference == wanted,
                    ReactiveCommand.CreateFromTask(async () => { Preference = preference; await PlanAsync(); })));
            }

        var notes = new List<string>();
        if (plan.AvoidedOnTheWay > 0) notes.Add(string.Format(MapText.RouteThroughAvoided, plan.AvoidedOnTheWay));
        if (plan.Steps.Any(s => s.Bridge is { AccessKnown: false })) notes.Add(MapText.RouteBridgeAccessUnknown);
        Message = string.Join("\n", notes);
        return true;
    }

    private static string LabelOf(List<PlaceMatch> places, int systemId) => places.First(p => p.SystemId == systemId).Label;

    private static string SummaryOf(RoutePlan plan) => string.Format(MapText.RouteSummary, plan.Jumps, plan.BridgeJumps,
        plan.Steps.Count(s => s.Hop == RouteHop.Wormhole), plan.Steps.Min(s => s.Security).ToString("0.0", CultureInfo.CurrentCulture));

    private int _intelBusy;

    /// <summary>
    /// A new intel snapshot (UI thread, from the map tool's subscription): the hostiles column follows
    /// it while a route is shown, worked out off the UI thread. A snapshot arriving while one is being
    /// worked out is skipped; the next one, seconds later, catches up.
    /// </summary>
    public void ApplyIntel(IntelSnapshot snapshot)
    {
        if (_plan is not { NoRoute: false } plan || Steps.Count == 0) return;
        if (Interlocked.Exchange(ref _intelBusy, 1) == 1) return;
        var characterId = Character?.Id;
        var systems = plan.Steps.Select(s => s.SystemId).ToList();
        _ = Task.Run(() =>
        {
            try
            {
                var marks = IntelMapView.Route(snapshot, systems, characterId, AppClock.UtcNow);
                OnUi.Post(() =>
                {
                    // A route planned again meanwhile has rows of its own.
                    if (!ReferenceEquals(_plan, plan)) return;
                    foreach (var row in Steps) row.ApplyIntel(marks.GetValueOrDefault(row.Step.SystemId), snapshot.At);
                });
            }
            catch (Exception ex) { OnUi.Post(() => Message = string.Format(CommonText.ErrorWithMessage, ex.Message)); }
            finally { Volatile.Write(ref _intelBusy, 0); }
        });
    }

    /// <summary>The characters logged in now, read when asked: Set destination offers these.</summary>
    public async Task<List<RouteCharacter>> OnlineCharactersAsync()
    {
        await LoadCharactersAsync();
        return [.. Characters.Where(c => c.Online).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Sends the route to the game's autopilot for each of the given characters — one,
    /// or everyone online — and says what came of it.</summary>
    public async Task SendToAsync(IReadOnlyList<RouteCharacter> characters)
    {
        if (_plan is not { NoRoute: false } plan) return;
        if (characters.Count == 0) { Message = MapText.RouteNobodyOnline; return; }

        var problems = new List<string>();
        foreach (var c in characters)
            if (await Task.Run(() => _planner.SendToAutopilotAsync(c.Id, plan)) is { } problem)
                problems.Add($"{c.Name}: {AutopilotText.Why(problem)}");

        Message = problems.Count == 0
            ? string.Format(MapText.RouteSent, string.Join(", ", characters.Select(c => c.Name)), RoutePlannerService.Waypoints(plan).Count)
            : string.Format(MapText.RouteNotSent, string.Join("; ", problems));
    }
}

/// <summary>A stop between the start and the destination.</summary>
public sealed class RouteStopVm
{
    public RouteStopVm(RouteTabViewModel tab, PlaceMatch place)
    {
        Place         = place;
        RemoveCommand = ReactiveCommand.Create(() => tab.RemoveStop(this));
        UpCommand     = ReactiveCommand.Create(() => tab.MoveStop(this, tab.Stops.IndexOf(this) - 1));
        DownCommand   = ReactiveCommand.Create(() => tab.MoveStop(this, tab.Stops.IndexOf(this) + 1));
    }

    public PlaceMatch Place { get; }
    public string Label  => Place.Label;
    public string Detail => Place.Detail;
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }
    public ReactiveCommand<Unit, Unit> UpCommand     { get; }
    public ReactiveCommand<Unit, Unit> DownCommand   { get; }
}

/// <summary>One way to fly the same stops, and what it is like: picked with a click.</summary>
public sealed record RouteOptionVm(string Label, string Summary, string Danger, bool IsUsed, ReactiveCommand<Unit, Unit> UseCommand);

/// <summary>A line of the avoid list: a system with its region, a whole constellation or region, or a system allowed inside one.</summary>
/// <param name="entry">As <see cref="RouteAvoidList.Entries"/> gives it.</param>
public sealed class AvoidRowVm(int entry, string label, string detail, string securityText)
{
    public int    Entry        { get; } = entry;
    public string Label        { get; } = label;
    public string Detail       { get; } = detail;
    public string SecurityText { get; } = securityText;
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; } = ReactiveCommand.Create(() => RouteAvoidList.Remove(entry));
}

/// <summary>One system of the planned route.</summary>
public sealed class RouteStepRowVm : ReactiveObject
{
    public RouteStepRowVm(RouteTabViewModel tab, RouteStep s, int number, IntelRouteMark? intel, int kills, DateTimeOffset now)
    {
        Step        = s;
        Number      = number == 0 ? "" : number.ToString(CultureInfo.CurrentCulture);
        Label       = SdeNames.SolarSystem(s.SystemId, s.Name);
        RegionLabel = SdeNames.Region(s.RegionId, s.Region);
        Security    = s.Security;
        SecurityText = s.Security.ToString("0.0", CultureInfo.CurrentCulture);
        Kills       = kills;
        ApplyIntel(intel, now);
        Via = s.Hop switch
        {
            RouteHop.Start    => MapText.RouteViaStart,
            RouteHop.Gate     => MapText.RouteViaGate,
            RouteHop.Bridge   => s.Bridge is { } b
                ? (b.Zone == 0 ? MapText.RouteViaBridge : string.Format(MapText.RouteViaBridgeZone, b.Zone, b.Multiplier))
                : MapText.RouteViaBridge,
            RouteHop.Wormhole => s.Wormhole is { } w
                ? string.Format(MapText.RouteViaWormhole, w.Signature, w.LandsOn)
                : MapText.RouteViaWormholeShort,
            _ => "",
        };
        IsJump  = s.Hop is RouteHop.Bridge or RouteHop.Wormhole;
        IsAvoided = s.IsAvoided;
        OpenCommand = ReactiveCommand.Create(() => tab.Tool.OpenSystem(s.SystemId));
        ToggleAvoidCommand = ReactiveCommand.Create(() => RouteAvoidList.Toggle(s.SystemId));
    }

    public RouteStep Step        { get; }
    public string    Number      { get; }
    public string    Label       { get; }
    public string    RegionLabel { get; }
    public double    Security    { get; }
    public string    SecurityText { get; }
    public string    Via         { get; }
    public bool      IsJump      { get; }
    /// <summary>Asked for, not just on the way.</summary>
    public bool      IsStop      => Step.IsStop;
    /// <summary>On the avoid list: a stop asked for all the same, or the way to one.</summary>
    public bool      IsAvoided   { get; }
    public int       Kills       { get; }
    public string    KillsText    => Kills    > 0 ? Kills.ToString(CultureInfo.CurrentCulture)    : "";

    // ── Hostiles, from the intel snapshot, followed while the route is shown ──

    private IntelRouteMark? _intel;
    private DateTimeOffset _intelAt;

    /// <summary>Takes the system's intel as it now stands; null when intel holds nothing live there.</summary>
    public void ApplyIntel(IntelRouteMark? intel, DateTimeOffset now)
    {
        if (intel == _intel && now == _intelAt) return;
        _intel   = intel;
        _intelAt = now;
        this.RaisePropertyChanged(nameof(Hostiles));
        this.RaisePropertyChanged(nameof(HostilesText));
        this.RaisePropertyChanged(nameof(HasHostiles));
        this.RaisePropertyChanged(nameof(HostileBrush));
        this.RaisePropertyChanged(nameof(HostilesTip));
    }

    /// <summary>Pilots placed here and counted, not blue and not ours.</summary>
    public int Hostiles => _intel?.Hostiles ?? 0;

    /// <summary>The count; "!" where something was said (bubbles, a camp) and nobody counted.</summary>
    public string HostilesText => _intel is not { } i ? ""
        : i.Hostiles > 0 ? i.Hostiles.ToString(CultureInfo.CurrentCulture)
        : "!";

    public bool HasHostiles => _intel is not null;

    /// <summary>In the worst standings tier there, as on the map.</summary>
    public Avalonia.Media.IBrush HostileBrush => _intel is { } i ? IntelTierColors.Of(i.Tier) : IntelTierColors.Neutral;

    /// <summary>Whose standings, how new, no visual, a camp: what the number does not say.</summary>
    public string? HostilesTip
    {
        get
        {
            if (_intel is not { } i) return null;
            var lines = new List<string>
            {
                string.Format(MapText.LiveTierLine, IntelWords.TierName(i.Tier)),
                string.Format(MapText.LiveNewestLine, MapToolViewModel.Ago(i.NewestAt, _intelAt)),
            };
            if (i.NoVisual) lines.Add(MapText.LiveNoVisualLine);
            if (i.Camp) lines.Add(MapText.RouteIntelCamp);
            if (i.State == IntelSystemState.FlagsOnly && EveConsole.Services.IntelDisplay.Facts(
                    i.Row.Facts.Aggregate(0, (f, x) => f | (int)x.Flag), i.Row.Gate) is { } facts)
                lines.Add(facts);
            return string.Join("\n", lines);
        }
    }

    /// <summary>High, low or null security, for the colour of the number.</summary>
    public bool IsHighSec => Security >= 0.45;
    public bool IsLowSec  => Security is > 0 and < 0.45;
    public bool IsNullSec => Security <= 0;

    public ReactiveCommand<Unit, Unit> OpenCommand        { get; }
    public ReactiveCommand<Unit, Unit> ToggleAvoidCommand { get; }
}
