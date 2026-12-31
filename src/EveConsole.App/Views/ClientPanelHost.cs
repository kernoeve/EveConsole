using System.Runtime.InteropServices;
using Avalonia.Threading;
using EveConsole.Services;
using EveConsole.Services.ClientLayouts;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>
/// Keeps the panel windows in step with what <see cref="ClientLayoutService"/> says should show.
///
/// <para>A panel that should hide is hidden rather than closed: its window stays loaded so it can
/// come back at once when a client returns. They only close when placement is turned off, when a
/// layout no longer has them, or when the app exits.</para>
///
/// <para>A monitor's panels come forward together when one of them is clicked or when a client on
/// that monitor comes to the front, and that monitor's other clients come up beneath them. Nothing
/// here gives a client focus: after a panel click, whichever window had the keyboard keeps it until
/// the user clicks a client.</para>
///
/// <para>On a monitor set to use all of itself, it also has the taskbar move behind that monitor's
/// clients and panels. Both are marked, as the taskbar goes by whichever of them is on top. ⚠️
/// Except while one of our own ordinary windows (the main window, a window of tabs) is in front of
/// them on that monitor: see <see cref="Reconcile"/>.</para>
/// </summary>
public sealed class ClientPanelHost
{
    private readonly AppErrorLogger _errorLogger;
    private readonly Dictionary<(string Monitor, string Panel), ClientPanelWindow> _windows = [];
    private Dictionary<long, ClientOnMonitor> _clients = [];
    private readonly MonitorFocus _focus = new();
    private ForegroundWatch? _foreground;
    private MainWindowViewModel? _mainScreen;
    private bool _taskbarFailed;
    private int _raisingClients;

    /// <summary>The panels on screen, by window handle: their monitor, and whether it uses all of itself.</summary>
    private readonly Dictionary<long, (string Monitor, bool Cover)> _panels = [];

    /// <summary>What the taskbar was last told about each window, so only changes are sent.</summary>
    private readonly Dictionary<long, bool> _marked = [];

    /// <summary>Covered monitors with one of our ordinary windows in front of their layout.</summary>
    private HashSet<string> _oursOnTop = [];

    /// <summary>Each monitor's bounds, by key, read again whenever the layout is placed.</summary>
    private Dictionary<string, LayoutRect> _monitors = [];

    private bool _reconcilePosted;
    private readonly DispatcherTimer _reconcileAgain;

    /// <summary>
    /// Linux: monitors whose layout is in front, so their panels are kept above the desktop's
    /// panel when the layout covers the taskbar. In front from a client there coming to the front
    /// or a panel there being clicked, until another window takes the front there.
    /// </summary>
    private readonly HashSet<string> _layoutInFront = [];

    /// <summary>Linux: what each panel was last told about keeping above, so only changes are sent.</summary>
    private readonly Dictionary<long, bool> _keptAbove = [];

    public ClientPanelHost(ClientLayoutService service, AppErrorLogger errorLogger)
    {
        _errorLogger = errorLogger;
        service.PanelsChanged += states => OnUi.Post(() => Update(states));
        service.ClientsChanged += clients => OnUi.Post(() => UpdateClients(clients));
        // ⚠️ Built stopped: this constructor of DispatcherTimer starts it.
        _reconcileAgain = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) =>
        {
            _reconcileAgain!.Stop();
            Reconcile();
        });
        _reconcileAgain.Stop();
        FrontWindows.OursRaised += () => OnUi.Post(ScheduleReconcile);
    }

    /// <summary>What panel items read and act through. Set before placement starts.</summary>
    public void UseMainScreen(MainWindowViewModel mainScreen) => _mainScreen = mainScreen;

    private void Update(IReadOnlyList<PanelState> states)
    {
        var wanted = states.ToDictionary(s => (s.MonitorKey, s.Panel.Id));
        foreach (var key in _windows.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            Forget(_windows[key]);
            _windows[key].Close();
            _windows.Remove(key);
        }

        foreach (var (key, state) in wanted)
        {
            _windows.TryGetValue(key, out var window);
            if (!state.Show)
            {
                // A hidden window loses its mark (the shell drops it), so it's sent again on showing.
                if (window is not null) Forget(window);
                window?.Hide();
                continue;
            }
            if (window == null)
            {
                _windows[key] = window = new ClientPanelWindow();
                var monitor = key.MonitorKey;
                window.Pressed += () => BringMonitorForward(monitor);
                // A button's work runs on the release, and may bring the main window forward again.
                window.Released += ScheduleReconcile;
                window.MonitorForwardRequested += () => BringMonitorForward(monitor);
            }
            window.Show(state.Panel, new PanelSurroundings(_mainScreen, key.MonitorKey, _focus));
            if (window.TryGetPlatformHandle()?.Handle is { } handle)
                _panels[handle.ToInt64()] = (key.MonitorKey, state.CoverTaskbar);
        }
        _foreground ??= new ForegroundWatch(ForegroundChanged, ScheduleReconcile, ex => _errorLogger.Log(nameof(ClientPanelHost), "window watch", ex));
        _monitors = ClientWindows.FindMonitors().ToDictionary(m => m.Key, m => m.Bounds);
        ScheduleReconcile();
    }

    private void Forget(ClientPanelWindow window)
    {
        if (window.TryGetPlatformHandle()?.Handle is not { } handle) return;
        _panels.Remove(handle.ToInt64());
        _marked.Remove(handle.ToInt64());
        // A hidden X window loses its state, so a panel shown again is told afresh.
        _keptAbove.Remove(handle.ToInt64());
        _dockState.Remove(handle.ToInt64());
    }

    private void UpdateClients(IReadOnlyCollection<ClientOnMonitor> wanted)
    {
        var now = wanted.ToDictionary(c => c.Handle);
        _focus.Update(wanted);

        // One already at the front won't be reported again, such as a client that has just arrived
        // on this monitor after login.
        var front = ForegroundWatch.Current;
        var newHere = now.TryGetValue(front, out var inFront)
            && (!_clients.TryGetValue(front, out var was) || was.MonitorKey != inFront.MonitorKey);
        _clients = now;
        ScheduleReconcile();
        if (newHere)
        {
            _layoutInFront.Add(inFront.MonitorKey);
            _focus.Foreground(front);
            BringPanelsForward(inFront.MonitorKey);
        }
    }

    /// <summary>
    /// Puts the taskbar right on every covered monitor, soon: once at the next quiet moment, and once
    /// more a little after, since the taskbar can decide before a window has finished coming forward.
    /// Asked for on every focus change, every restack and every placement; the asks fold into one.
    /// </summary>
    private void ScheduleReconcile()
    {
        if (!_reconcilePosted)
        {
            _reconcilePosted = true;
            OnUi.Post(() => { _reconcilePosted = false; Reconcile(); }, DispatcherPriority.Background);
        }
        _reconcileAgain.Stop();
        _reconcileAgain.Start();
    }

    /// <summary>
    /// A covered monitor's clients and panels are marked full screen, so the taskbar moves behind
    /// them, except while one of our own ordinary windows (the main window, a window of tabs, a
    /// dialog) is in front of them there. Then they're unmarked, and the taskbar comes back.
    ///
    /// <para>⚠️ Why ours only. Marked for good, they kept the taskbar hidden under the main window:
    /// Windows doesn't bring it back going from a marked window to an unmarked one of the same
    /// process on the same monitor (a known Windows bug: the shell only looks again when the
    /// foreground moves to another process), and our panels are marked and share our process. Another program's window in front of a
    /// layout, Windows already handles: it shows the taskbar for that by itself.</para>
    /// </summary>
    private void Reconcile()
    {
        // ⚠️ Not twice at once. The call to the taskbar is cross-process COM, which can pump messages,
        // so a WinEvent report can arrive in the middle of ApplyMarks; it waits its turn instead.
        if (_reconciling)
        {
            ScheduleReconcile();
            return;
        }
        _reconciling = true;
        try { ReconcileNow(); }
        finally { _reconciling = false; }
    }

    private bool _reconciling;

    private void ReconcileNow()
    {
        var covered = _panels.Values.Where(p => p.Cover).Select(p => p.Monitor)
            .Concat(_clients.Values.Where(c => c.CoverTaskbar).Select(c => c.MonitorKey))
            .Distinct()
            .Where(_monitors.ContainsKey)
            .ToDictionary(k => k, k => _monitors[k]);
        var layout = _panels.ToDictionary(p => p.Key, p => p.Value.Monitor);
        foreach (var client in _clients.Values) layout[client.Handle] = client.MonitorKey;

        try { _oursOnTop = FrontWindows.OursOnTop(covered, layout); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { _oursOnTop = []; }
        ApplyMarks();

        // X11: KWin marks a panel as wanting attention whenever it refuses it focus, not only when
        // it is first shown, and every such click or raise comes through here.
        if (OperatingSystem.IsLinux())
        {
            foreach (var panel in _panels.Keys) X11Windows.ClearAttention(panel);
            if (TaskbarCover.Way == TaskbarCoverWay.KeepAbove) ApplyKeepAbove();
            else if (TaskbarCover.Way == TaskbarCoverWay.DockWhileInFront) ApplyDocks();
        }
    }

    /// <summary>
    /// Linux's taskbar cover on KDE Plasma: there is no taskbar to tell, as on Windows, and each
    /// desktop's panel decides for itself. KWin puts a window kept above over its panels, so a
    /// covering monitor's panels are kept above while its layout is in front, and not otherwise:
    /// kept above for good, they would sit over every other program there.
    ///
    /// <para>⚠️ Panels only. Clients stay where they are in the stack, beneath the desktop's panel:
    /// keeping a client above would be setting something on its window. A client reaching into the
    /// taskbar's space has that part covered by the desktop's panel.</para>
    /// </summary>
    private void ApplyKeepAbove()
    {
        foreach (var gone in _keptAbove.Keys.Where(h => !_panels.ContainsKey(h)).ToList()) _keptAbove.Remove(gone);
        foreach (var (handle, panel) in _panels)
        {
            var want = panel.Cover && _layoutInFront.Contains(panel.Monitor);
            if (_keptAbove.TryGetValue(handle, out var was) && was == want) continue;
            X11Windows.SetKeepAbove(handle, want);
            _keptAbove[handle] = want;
        }
    }

    /// <summary>
    /// Linux's taskbar cover on Xfce: a covering monitor's panels are docks, which xfwm4 lets into
    /// its panels' reserved space (holding ordinary windows, and ones kept above, out of it) and
    /// stacks over them; kept below while their layout isn't in front, under everything, so Xfce's
    /// panels and other programs come back over them. A panel just made a dock is placed again: as
    /// an ordinary window, it was held out of that space when it was first shown.
    /// </summary>
    private void ApplyDocks()
    {
        foreach (var gone in _dockState.Keys.Where(h => !_panels.ContainsKey(h)).ToList()) _dockState.Remove(gone);
        foreach (var (handle, panel) in _panels)
        {
            var want = (Dock: panel.Cover, Below: panel.Cover && !_layoutInFront.Contains(panel.Monitor));
            var had = _dockState.GetValueOrDefault(handle);
            if (_dockState.ContainsKey(handle) && had == want) continue;
            X11Windows.SetDock(handle, want.Dock, want.Below);
            _dockState[handle] = want;
            if (want.Dock && !had.Dock) WindowOf(handle)?.PlaceAgain();
        }
    }

    /// <summary>Linux on Xfce: what each panel was last told, dock and kept below, so only changes are sent.</summary>
    private readonly Dictionary<long, (bool Dock, bool Below)> _dockState = [];

    private ClientPanelWindow? WindowOf(long handle) =>
        _windows.Values.FirstOrDefault(w => w.TryGetPlatformHandle()?.Handle.ToInt64() == handle);

    /// <summary>
    /// Linux: a window came to the front. A client takes its monitor's layout to the front; a panel
    /// changes nothing; anything else takes the front from the layout on its own monitor, or from
    /// every layout when X can't say where it is (a native Wayland window).
    /// </summary>
    private void NoteFront(long window)
    {
        if (_clients.TryGetValue(window, out var client)) { _layoutInFront.Add(client.MonitorKey); return; }
        if (_panels.ContainsKey(window)) return;
        if (X11Windows.CenterOf(window) is not { } middle) { _layoutInFront.Clear(); return; }
        foreach (var (key, bounds) in _monitors)
            if (middle.X >= bounds.X && middle.X < bounds.Right && middle.Y >= bounds.Y && middle.Y < bounds.Bottom)
                _layoutInFront.Remove(key);
    }

    /// <summary>
    /// Sends the taskbar the marks <see cref="Reconcile"/> worked out. Only what changed: each call
    /// makes the taskbar look again, on every monitor.
    ///
    /// <para>⚠️ Unmarks first, so a monitor giving up its layout gets its taskbar back before another
    /// loses its own.</para>
    /// </summary>
    private void ApplyMarks()
    {
        var want = new Dictionary<long, (bool On, bool Own)>();
        foreach (var (handle, panel) in _panels) want[handle] = (panel.Cover && !_oursOnTop.Contains(panel.Monitor), true);
        foreach (var client in _clients.Values) want[client.Handle] = (client.CoverTaskbar && !_oursOnTop.Contains(client.MonitorKey), false);

        // Gone from the layout: unmarked if it was marked, then forgotten. A closed window fails
        // quietly, which is fine.
        foreach (var gone in _marked.Keys.Where(h => !want.ContainsKey(h)).ToList())
        {
            if (_marked[gone]) MarkFullScreen(gone, false, own: false);
            _marked.Remove(gone);
        }

        foreach (var (handle, w) in want.OrderBy(w => w.Value.On))
        {
            // Told once on first sight even when not wanted: that clears a mark an earlier run of the
            // app left behind (one that crashed), and gives a panel its "never full screen" property.
            if (_marked.TryGetValue(handle, out var was) && was == w.On) continue;
            MarkFullScreen(handle, w.On, w.Own);
            _marked[handle] = w.On;
        }
    }

    private void ForegroundChanged(long window)
    {
        if (OperatingSystem.IsLinux()) NoteFront(window);
        // At once, not posted behind whatever the UI is busy with: a client clicked while the main
        // window was in front has to lose the taskbar now. Then again shortly, for anything that
        // settles after (see ScheduleReconcile).
        Reconcile();
        ScheduleReconcile();
        if (!_clients.TryGetValue(window, out var client)) return;
        _focus.Foreground(window);
        BringLayoutForward(window, client.MonitorKey);

        // ⚠️ X11: the window manager reports the new active window before it raises it, so the
        // panels just brought forward end up under the client clicked. Once more when it has.
        if (OperatingSystem.IsLinux())
            DispatcherTimer.RunOnce(() =>
            {
                if (ForegroundWatch.Current == window && _clients.TryGetValue(window, out var still))
                    BringLayoutForward(window, still.MonitorKey);
            }, TimeSpan.FromMilliseconds(150));
    }

    private void BringLayoutForward(long window, string monitor)
    {
        BringPanelsForward(monitor);

        // Beneath the one that just came forward, which itself isn't touched and stays on top of them.
        RaiseClients(window, [.. _clients.Values
            .Where(c => c.MonitorKey == monitor && c.Handle != window)
            .Select(c => c.Handle)]);
    }

    /// <summary>Returns the panel that ended up lowest, or null if none are showing.</summary>
    private ClientPanelWindow? BringPanelsForward(string monitor)
    {
        ClientPanelWindow? lowest = null;
        foreach (var (key, window) in _windows)
        {
            if (key.Monitor != monitor || !window.IsVisible) continue;
            window.BringForward();
            lowest ??= window;
        }
        // After all of the panels, since what one has open can reach over another.
        foreach (var (key, window) in _windows)
            if (key.Monitor == monitor && window.IsVisible) window.BringPopupsForward();
        return lowest;
    }

    /// <summary>A panel was clicked.</summary>
    private void BringMonitorForward(string monitor)
    {
        _layoutInFront.Add(monitor);
        var lowest = BringPanelsForward(monitor)?.TryGetPlatformHandle()?.Handle;
        // The layout now over whatever of ours was in front there: the taskbar steps aside again.
        ScheduleReconcile();
        if (lowest is not { } panel) return;
        // ⚠️ Not beneath a panel that is a dock (Xfce's cover): xfwm4 takes "beneath a dock" as
        // "to the bottom", and passes the focus on when the client it lowers had it, as EVE did;
        // the layout then lost the front at once. Nor raised instead: xfwm4 gives focus to a
        // window it raises, and a client's focus is never ours to change. Docks stand over every
        // ordinary window anyway; clients stay where they are among the rest.
        if (_dockState.TryGetValue(panel.ToInt64(), out var state) && state.Dock) return;
        RaiseClients(panel.ToInt64(), [.. _clients.Values.Where(c => c.MonitorKey == monitor).Select(c => c.Handle)]);
    }

    /// <summary>
    /// On a worker because each client has to answer, and one that is busy loading mustn't hold up
    /// the app; clicks during that wait don't queue up behind it.
    /// </summary>
    private void RaiseClients(long beneath, List<long> clients)
    {
        if (clients.Count == 0 || Interlocked.Exchange(ref _raisingClients, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                ClientWindows.PutBeneath(beneath, clients);
            }
            finally
            {
                Volatile.Write(ref _raisingClients, 0);
                OnUi.Post(ScheduleReconcile);
            }
        });
    }

    /// <summary>
    /// The taskbar not moving is a look problem, not a reason to stop placing clients, so a failure
    /// is logged once and the rest carries on.
    /// </summary>
    private void MarkFullScreen(long handle, bool fullScreen, bool own)
    {
        if (_taskbarFailed) return;
        try
        {
            TaskbarHint.MarkFullScreen(handle, fullScreen, own);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            _taskbarFailed = true;
            _errorLogger.Log("ClientLayouts", "moving the taskbar behind a full monitor layout", ex);
        }
    }

    /// <summary>The app is exiting. Clients stay where they are, and the taskbar goes back to normal.</summary>
    public void CloseAll()
    {
        _foreground?.Dispose();
        _foreground = null;
        _reconcileAgain.Stop();
        _focus.Update([]);
        // Nothing left in the layout: every window still marked is unmarked as gone.
        _clients = [];
        _panels.Clear();
        ApplyMarks();
        foreach (var window in _windows.Values) window.Close();
        _windows.Clear();
        _marked.Clear();
        _keptAbove.Clear();
        _dockState.Clear();
        _layoutInFront.Clear();
    }
}
