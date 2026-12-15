namespace EveConsole.Services.ClientLayouts;

/// <summary>A panel on screen, whether it should be showing, and whether its monitor's taskbar should move behind it.</summary>
public readonly record struct PanelState(string MonitorKey, PlacedPanel Panel, bool Show, bool CoverTaskbar);

/// <summary>
/// A client, the monitor it's on, whether that monitor's layout covers the taskbar, who is logged in
/// on it, and the characters the layout gives that client's place (<see cref="GroupNames"/>).
/// </summary>
/// <param name="Group">Those characters, one per line: a string rather than a list, so two of these are equal when they say the same.</param>
public readonly record struct ClientOnMonitor(long Handle, string MonitorKey, bool CoverTaskbar, string? Character = null, string? Group = null)
{
    public IReadOnlyList<string> GroupNames => Group is { Length: > 0 } g ? g.Split('\n') : [];

    /// <summary>For <see cref="Group"/>.</summary>
    public static string GroupOf(IEnumerable<string> names) => string.Join('\n', names.Order(StringComparer.CurrentCultureIgnoreCase));
}

/// <summary>Something the user should know about what placement did or didn't do.</summary>
/// <param name="Wanted">For a size not allowed: the size of the client's place.</param>
/// <param name="Got">For a size not allowed: the size the client kept.</param>
/// <param name="Suggested">For a size not allowed: the largest of the display's resolutions that fits its place, if one does.</param>
public sealed record ClientLayoutNotice(DateTimeOffset At, PlacementNoticeKind Kind, string? Character,
    LayoutRect? Wanted = null, LayoutRect? Got = null, (int Width, int Height)? Suggested = null);

/// <summary>
/// Keeps this desktop's clients in their places while placement is on: it looks at client windows
/// a few times a second, applies the rules and carries out the moves. Every client runs its own,
/// because clients are on a particular desktop; only one copy per desktop acts (DeviceIdentity).
///
/// <para>The rules live in <see cref="ClientPlacementEngine"/> and are used only on this loop's
/// thread, so callers ask for a reload or an apply rather than touching them.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public sealed class ClientLayoutService(ClientLayoutStore store, AppErrorLogger errorLogger)
{
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LookAtMonitors = TimeSpan.FromSeconds(3);
    private const int NoticesKept = 30;

    private readonly object _gate = new();
    private readonly List<ClientLayoutNotice> _notices = [];
    private IReadOnlyList<PanelState> _panels = [];
    private HashSet<ClientOnMonitor> _clients = [];
    private IReadOnlyList<string> _seen = [];
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _wantReload = true;
    private bool _wantApply;
    private string? _lastError;

    /// <summary>
    /// Placement is for a desktop with a person at it, where we can see the windows: Windows, or
    /// Linux with an X server (an X11 session, or XWayland under Wayland; see <see cref="X11Windows"/>).
    /// </summary>
    public static bool IsSupported =>
        !AppRuntime.IsHeadless && (OperatingSystem.IsWindows() || (OperatingSystem.IsLinux() && X11Windows.IsAvailable));

    /// <summary>Raised off the UI thread whenever which panels should show has changed.</summary>
    public event Action<IReadOnlyList<PanelState>>? PanelsChanged;

    /// <summary>Raised off the UI thread when which clients are on which monitors with a layout has changed.</summary>
    public event Action<IReadOnlyCollection<ClientOnMonitor>>? ClientsChanged;

    /// <summary>Raised off the UI thread when a notice is added, or the list is cleared.</summary>
    public event Action? NoticesChanged;

    /// <summary>Raised off the UI thread when a new name has been seen in a client window.</summary>
    public event Action? SeenCharactersChanged;

    public IReadOnlyList<ClientLayoutNotice> Notices
    {
        get { lock (_gate) return [.. _notices]; }
    }

    public IReadOnlyList<string> SeenCharacters => _seen;

    public void Start()
    {
        if (!IsSupported || _loop != null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => RunAsync(token), token);
        UiScaleService.Changed += OnUiScaleChanged;
    }

    /// <summary>
    /// What is docked is sized by the UI scale, so a new scale is a new layout: panels and the
    /// clients beside them are placed again for it, as Apply would.
    /// </summary>
    private void OnUiScaleChanged() => RequestApply();

    public async Task StopAsync()
    {
        UiScaleService.Changed -= OnUiScaleChanged;
        var cts = _cts;
        var loop = _loop;
        _cts = null;
        _loop = null;
        if (cts == null || loop == null) return;
        await cts.CancelAsync().ConfigureAwait(false);
        try { await loop.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        cts.Dispose();
        // Off the UI thread: each helper may take a moment to go (WineHelpers.StopAll).
        // CancellationToken.None: stopping is never to be cut short, and the loop's own token is already cancelled here.
        if (OperatingSystem.IsLinux()) await Task.Run(WineHelpers.StopAll, CancellationToken.None).ConfigureAwait(false);
        DeviceIdentity.ReleasePlacement();
        PanelsChanged?.Invoke([]);
        ClientsChanged?.Invoke([]);
    }

    /// <summary>Saved state changed in a way that takes effect at once, such as the on/off switch.</summary>
    public void RequestReload()
    {
        lock (_gate) _wantReload = true;
    }

    /// <summary>The user pressed Apply, and what it applies is already saved.</summary>
    public void RequestApply()
    {
        lock (_gate)
        {
            _wantReload = true;
            _wantApply = true;
            _notices.Clear();
        }
        NoticesChanged?.Invoke();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        ClientPlacementEngine? engine = null;
        DesktopPlan? plan = null;
        var groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AppliedDesktop applied = new();
        IReadOnlyList<DesktopMonitor> monitors = [];
        var monitorsRead = DateTime.MinValue;
        string deviceId = "";
        var seenSaved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The first look of this run, when the app has just started.
        var starting = true;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool reload, apply;
                lock (_gate)
                {
                    reload = _wantReload;
                    apply = _wantApply;
                    _wantReload = _wantApply = false;
                }

                var now = DateTime.UtcNow;
                var replan = false;
                if (reload)
                {
                    var device = await store.ThisDeviceAsync(ct).ConfigureAwait(false);
                    deviceId = device.Id;
                    foreach (var name in ClientLayoutStore.ReadSeenCharacters(device.SeenCharacters)) seenSaved.Add(name);
                    _seen = [.. seenSaved];
                    SeenCharactersChanged?.Invoke();

                    var on = device.PlacementOn && DeviceIdentity.TryHoldPlacement();
                    if (!device.PlacementOn) DeviceIdentity.ReleasePlacement();
                    if (!on) engine = null;
                    else if (engine == null)
                    {
                        engine = new ClientPlacementEngine();
                        // ⚠️ Starting the app places the clients already running, as Apply does:
                        // the layout is laid out — panels and all — and clients left where they
                        // were read as the layout not being applied. Only at start, with placement
                        // on and held by this copy at once: switching placement on later, or taking
                        // it over from another copy that closed, still moves nobody who is flying.
                        if (starting) apply = true;
                    }
                    starting = false;
                    applied = AppliedDesktop.Read(device.Applied);
                    replan = true;
                    if (device.PlacementOn && !on)
                        lock (_gate) _wantReload = true;   // another copy holds it; try again next time
                }

                if (engine == null)
                {
                    Publish([]);
                    PublishClients([]);
                    await Task.Delay(LookAtMonitors, ct).ConfigureAwait(false);
                    continue;
                }

                if (now - monitorsRead >= LookAtMonitors || replan)
                {
                    // KDE: where its panels are drawn, read again when old, which FindMonitors
                    // takes off the work area; a panel changed is a monitor changed, and replanned.
                    await KdePanels.RefreshIfStaleAsync(ct).ConfigureAwait(false);
                    var current = ClientWindows.FindMonitors();
                    monitorsRead = now;
                    if (!monitors.SequenceEqual(current))
                    {
                        monitors = current;
                        replan = true;
                    }
                }
                if (replan)
                {
                    plan = ClientLayoutPlanner.Build(applied, monitors, UiScaleService.Scale, TaskbarCover.Available);
                    engine.UsePlan(plan.Placement);
                    // Everyone set for the same place, by each of them.
                    groups = plan.Placement.Positions
                        .GroupBy(p => p.Value)
                        .SelectMany(g => g.Select(p => (p.Key, Group: ClientOnMonitor.GroupOf(g.Select(x => x.Key)))))
                        .ToDictionary(x => x.Key, x => x.Group, StringComparer.OrdinalIgnoreCase);
                }

                var windows = ClientWindows.FindClients();
                var step = apply ? engine.Apply(windows, now) : engine.Step(windows, now);
                foreach (var move in step.Moves) ClientWindows.Move(move);
                AddNotices(step.Notices);

                if (plan != null)
                {
                    Publish([.. plan.Panels.SelectMany(m =>
                    {
                        var show = ClientLayoutPlanner.PanelsShow(m.Start, engine.ClientsOn(m.Bounds));
                        return m.Panels.Select(p => new PanelState(m.Key, p, show && !p.Rect.IsEmpty, m.CoverTaskbar));
                    })]);
                    PublishClients([.. plan.Panels.SelectMany(m => engine.ClientHandlesOn(m.Bounds).Select(h =>
                    {
                        var character = engine.CharacterOn(h);
                        return new ClientOnMonitor(h, m.Key, m.CoverTaskbar, character,
                            character != null && groups.TryGetValue(character, out var group) ? group : null);
                    }))]);
                }

                if (engine.SeenCharacters.Any(n => !seenSaved.Contains(n)))
                {
                    seenSaved.UnionWith(engine.SeenCharacters);
                    _seen = [.. seenSaved];
                    SeenCharactersChanged?.Invoke();
                    await store.SaveSeenCharactersAsync(deviceId, seenSaved, ct).ConfigureAwait(false);
                }
                _lastError = null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Reported once, not twice a second, and the loop carries on: a database that is
                // away for a moment shouldn't end placement until the next restart.
                if (_lastError != ex.Message)
                {
                    _lastError = ex.Message;
                    errorLogger.Log("ClientLayouts", "keeping clients in place", ex);
                }
            }
            await Task.Delay(Look, ct).ConfigureAwait(false);
        }
    }

    private void Publish(IReadOnlyList<PanelState> panels)
    {
        if (_panels.SequenceEqual(panels)) return;
        _panels = panels;
        PanelsChanged?.Invoke(panels);
    }

    private void PublishClients(HashSet<ClientOnMonitor> clients)
    {
        if (_clients.SetEquals(clients)) return;
        _clients = clients;
        ClientsChanged?.Invoke(clients);
    }

    /// <summary>
    /// The largest resolution the game will offer that fits a place. The game has no size of its
    /// own to type in, only a list, and under Wine that list is the display's modes.
    /// </summary>
    private static (int Width, int Height)? ResolutionFor(LayoutRect place)
    {
        if (!OperatingSystem.IsLinux()) return null;
        foreach (var mode in X11Windows.DisplayModes())
            if (mode.Width <= place.Width && mode.Height <= place.Height) return mode;
        return null;
    }

    private void AddNotices(List<PlacementNotice> notices)
    {
        // Worked out before taking the lock: asking the display for its modes is a round trip.
        var adding = new List<ClientLayoutNotice>();
        foreach (var n in notices)
        {
            var fits = n.Wanted is { } wanted ? ResolutionFor(wanted) : null;
            // Already at the largest resolution that fits its place: nothing is left to change.
            if (n.Kind == PlacementNoticeKind.SizeNotAllowed && n.Got is { } got && fits == (got.Width, got.Height)) continue;
            adding.Add(new ClientLayoutNotice(DateTimeOffset.Now, n.Kind, n.Character, n.Wanted, n.Got, fits));
        }
        if (adding.Count == 0) return;
        lock (_gate)
        {
            _notices.AddRange(adding);
            if (_notices.Count > NoticesKept) _notices.RemoveRange(0, _notices.Count - NoticesKept);
        }
        NoticesChanged?.Invoke();
    }
}
