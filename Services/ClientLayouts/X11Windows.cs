using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace EveConsole.Services.ClientLayouts;

/// <summary>
/// The Linux side of <see cref="ClientWindows"/>, <see cref="ForegroundWatch"/> and the panels'
/// own window handling: X11 and the EWMH conventions every X window manager follows.
///
/// <para>⚠️ X11, not KDE or any one desktop. Under Wayland this is XWayland, which is where both
/// a game client run through Proton or Wine and the app's own Avalonia windows live by default, so
/// the same calls work on KWin, Mutter, wlroots compositors and X11 sessions alike. A client run
/// as a native Wayland window (Proton's winewayland) is invisible here, and found as no client.</para>
///
/// <para>⚠️ The same limit as <see cref="ClientWindows"/>: a client's window is only ever read, and
/// moved or restacked by asking the window manager (_NET_MOVERESIZE_WINDOW, _NET_RESTACK_WINDOW),
/// the X11 equivalent of SetWindowPos. Nothing is ever set on a client's window, and no input,
/// focus or capture. The window manager refuses a Wine client a new size (Wine gives a Fixed
/// Window client equal minimum and maximum sizes), so sizes go through <see cref="WineHelpers"/>
/// too. Properties are only ever written on our own windows (the panels).</para>
///
/// <para>One connection of our own, used under a lock from any thread. Avalonia has its own; window
/// ids are the server's, so its handles and ours name the same windows.</para>
/// </summary>
internal static class X11Windows
{
    private static readonly object Gate = new();
    private static IntPtr _display;
    private static ulong _root;
    private static bool _tried;
    private static readonly Dictionary<string, ulong> Atoms = [];

    // Kept: Xlib holds only a pointer to it.
    private static XErrorHandler? _onError;
    private static IntPtr _previousOnError;

    /// <summary>The Steam app id of EVE Online: Proton names the client's window class after it.</summary>
    private const string SteamClientClass = "steam_app_8500";

    /// <summary>True when there is an X server to talk to (an X11 session, or XWayland under Wayland).</summary>
    public static bool IsAvailable
    {
        get { lock (Gate) return Open(); }
    }

    private static bool Open()
    {
        if (_display != IntPtr.Zero) return true;
        if (_tried) return false;
        _tried = true;
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return false;
        try
        {
            _display = XOpenDisplay(IntPtr.Zero);
            if (_display == IntPtr.Zero) return false;
            _root = XDefaultRootWindow(_display);
            // ⚠️ Xlib's own error handler ends the process. A window can close between being listed
            // and being asked about, which is an error (BadWindow) and nothing more, so errors on
            // our connection are ignored; anyone else's still go to the handler that was there.
            _onError = OnError;
            _previousOnError = XSetErrorHandler(_onError);
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    private static int OnError(IntPtr display, IntPtr error)
    {
        if (display == _display || _previousOnError == IntPtr.Zero) return 0;
        return Marshal.GetDelegateForFunctionPointer<XErrorHandler>(_previousOnError)(display, error);
    }

    // ─── Clients ───────────────────────────────────────────────────────────────────────────

    public static List<ClientWindowInfo> FindClients()
    {
        var found = new List<ClientWindowInfo>();
        var processes = new HashSet<int>();
        lock (Gate)
        {
            if (!Open()) return found;
            var me = Environment.ProcessId;
            foreach (var w in Longs(_root, "_NET_CLIENT_LIST"))
            {
                var window = (ulong)w;
                var pid = PidOf(window);
                if (pid == me) continue;
                var title = Title(window);
                if (!ClientPlacementEngine.IsClientTitle(title) || !IsClientWindow(window, pid)) continue;
                if (!Geometry(window, out var rect, out var viewable)) continue;
                var hidden = HasState(window, "_NET_WM_STATE_HIDDEN");
                if (!viewable && !hidden) continue;   // withdrawn: on its way in or out
                found.Add(new ClientWindowInfo((long)window, title, rect, IsBorderless(window), hidden || !viewable));
                if (pid > 0) processes.Add(pid);
            }
        }
        // Each client's resizing helper started now, not at its first move (see WineHelpers).
        WineHelpers.Forget(WineHelpers.Known.Where(p => !processes.Contains(p)));
        foreach (var pid in processes) WineHelpers.Prepare(pid);
        return found;
    }

    /// <summary>
    /// Asks for a client's position and size, as SetWindowPos does on Windows, and as
    /// asynchronously: the next look shows what arrived. Asked of the window manager, which moves
    /// at once but won't resize a Wine client, and of the client's own Wine (WineHelpers), which
    /// resizes as the Windows build does.
    /// </summary>
    public static void Move(ClientMove move)
    {
        int pid;
        lock (Gate)
        {
            if (!Open()) return;
            var r = move.Rect;
            // Static gravity: x and y are the window's own corner, as FindClients reads it. x, y,
            // width and height given (bits 8–11), from a pager (2 << 12), which window managers
            // obey where they would second-guess an application placing itself.
            const long flags = 10 | (0xF << 8) | (2 << 12);
            SendToRoot((ulong)move.Handle, "_NET_MOVERESIZE_WINDOW", flags, r.X, r.Y, r.Width, r.Height);
            _ = XFlush(_display);
            pid = PidOf((ulong)move.Handle);
        }
        WineHelpers.TryMove(pid, move.Handle, move.Rect);
    }

    /// <summary>Puts clients directly beneath a window, in the order they already had among themselves.</summary>
    public static void PutBeneath(long window, IReadOnlyCollection<long> clients)
    {
        lock (Gate)
        {
            if (!Open()) return;
            var wanted = clients.ToHashSet();
            // Bottom to top, so reversed for top first.
            var topFirst = Longs(_root, "_NET_CLIENT_LIST_STACKING").Where(wanted.Contains).Reverse().ToList();
            var above = (ulong)window;
            foreach (var client in topFirst)
            {
                Restack((ulong)client, above, below: true);
                above = (ulong)client;
            }
            _ = XFlush(_display);
        }
    }

    /// <summary>The window with the keyboard, or 0.</summary>
    public static long ActiveWindow()
    {
        lock (Gate)
        {
            if (!Open()) return 0;
            var active = Longs(_root, "_NET_ACTIVE_WINDOW");
            return active.Count > 0 ? active[0] : 0;
        }
    }

    private static bool IsClientWindow(ulong window, int pid)
    {
        // The process first, as on Windows. Under Wine and Proton it is "exefile.exe".
        if (pid > 0)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                var name = process.ProcessName;
                if (name.Equals("exefile", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("exefile.exe", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (ArgumentException) { }          // it just exited, or lives in another pid namespace
            catch (InvalidOperationException) { }  // the same, a moment later
        }
        // ⚠️ A client in a sandbox (Flatpak Steam) reports a pid from its own namespace, which names
        // some other process here or none. Wine names the window class after the executable, and
        // Proton after the Steam app.
        var classes = Text(window, "WM_CLASS", utf8: false).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return classes.Any(c => c.Equals("exefile.exe", StringComparison.OrdinalIgnoreCase)
                             || c.Equals(SteamClientClass, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Fixed Window mode: the client asks for no frame. Wine says so in the Motif hints, which every
    /// window manager reads (flags bit 1: decorations given; decorations 0: none).
    /// </summary>
    private static bool IsBorderless(ulong window)
    {
        var hints = Longs(window, "_MOTIF_WM_HINTS");
        return hints.Count >= 3 && (hints[0] & 2) != 0 && hints[2] == 0;
    }

    // ─── Monitors ──────────────────────────────────────────────────────────────────────────

    public static List<DesktopMonitor> FindMonitors()
    {
        var found = new List<DesktopMonitor>();
        lock (Gate)
        {
            if (!Open()) return found;
            var workAreas = WorkAreas();
            IntPtr monitors;
            int count;
            try { monitors = XRRGetMonitors(_display, _root, true, out count); }
            catch (DllNotFoundException) { return found; }
            catch (EntryPointNotFoundException) { return found; }
            if (monitors == IntPtr.Zero) return found;
            try
            {
                var size = Marshal.SizeOf<XRRMonitorInfo>();
                for (var i = 0; i < count; i++)
                {
                    var m = Marshal.PtrToStructure<XRRMonitorInfo>(monitors + i * size);
                    var bounds = new LayoutRect(m.x, m.y, m.width, m.height);
                    // ⚠️ The output's name (DP-1, HDMI-A-1): what the system calls the connector,
                    // steady across restarts. X has no hardware id to offer under XWayland.
                    var key = AtomName(m.name) ?? $"{m.x},{m.y}";
                    // On KDE, also stopped short of a floating panel drawn over its edge (KdePanels).
                    found.Add(new DesktopMonitor(key, bounds, KdePanels.Trim(bounds, WorkAreaOf(bounds, workAreas)), m.primary != 0));
                }
            }
            finally { XRRFreeMonitors(monitors); }
        }
        return found;
    }

    /// <summary>
    /// What the window manager leaves free of panels and docks. Mutter gives one per monitor
    /// (_GTK_WORKAREAS_D<n>); everyone gives _NET_WORKAREA, one rectangle for the whole desktop,
    /// which is cut to each monitor.
    /// </summary>
    private static List<LayoutRect> WorkAreas()
    {
        var desktop = Longs(_root, "_NET_CURRENT_DESKTOP") is [var d, ..] ? (int)d : 0;
        var perMonitor = Rects(Longs(_root, $"_GTK_WORKAREAS_D{desktop}"));
        if (perMonitor.Count > 0) return perMonitor;
        var all = Rects(Longs(_root, "_NET_WORKAREA"));
        return all.Count > desktop ? [all[desktop]] : all.Take(1).ToList();
    }

    private static LayoutRect WorkAreaOf(LayoutRect monitor, List<LayoutRect> areas)
    {
        LayoutRect best = monitor;
        long bestArea = -1;
        foreach (var a in areas)
        {
            var x = Math.Max(a.X, monitor.X);
            var y = Math.Max(a.Y, monitor.Y);
            var right = Math.Min(a.Right, monitor.Right);
            var bottom = Math.Min(a.Bottom, monitor.Bottom);
            if (right <= x || bottom <= y) continue;
            long area = (long)(right - x) * (bottom - y);
            if (area <= bestArea) continue;
            bestArea = area;
            best = new LayoutRect(x, y, right - x, bottom - y);
        }
        return best;
    }

    private static List<LayoutRect> Rects(List<long> values)
    {
        var rects = new List<LayoutRect>();
        for (var i = 0; i + 3 < values.Count; i += 4)
            rects.Add(new LayoutRect((int)values[i], (int)values[i + 1], (int)values[i + 2], (int)values[i + 3]));
        return rects;
    }

    /// <summary>
    /// The display's modes, largest first: what a game running through Wine offers as its
    /// resolutions, since Wine lists them from here.
    /// </summary>
    public static List<(int Width, int Height)> DisplayModes()
    {
        var sizes = new HashSet<(int, int)>();
        lock (Gate)
        {
            if (!Open()) return [];
            IntPtr resources;
            try { resources = XRRGetScreenResourcesCurrent(_display, _root); }
            catch (DllNotFoundException) { return []; }
            catch (EntryPointNotFoundException) { return []; }
            if (resources == IntPtr.Zero) return [];
            try
            {
                var r = Marshal.PtrToStructure<XRRScreenResources>(resources);
                var size = Marshal.SizeOf<XRRModeInfo>();
                for (var i = 0; i < r.nmode; i++)
                {
                    var mode = Marshal.PtrToStructure<XRRModeInfo>(r.modes + i * size);
                    sizes.Add(((int)mode.width, (int)mode.height));
                }
            }
            finally { XRRFreeScreenResources(resources); }
        }
        return [.. sizes.OrderByDescending(s => (long)s.Item1 * s.Item2)];
    }

    /// <summary>
    /// The middle of a window the window manager manages, or null for one it doesn't list: under
    /// Wayland that includes every native Wayland window, which X can't see.
    /// </summary>
    public static (int X, int Y)? CenterOf(long window)
    {
        lock (Gate)
        {
            if (!Open() || window == 0 || !Longs(_root, "_NET_CLIENT_LIST").Contains(window)) return null;
            if (!Geometry((ulong)window, out var r, out _)) return null;
            return (r.X + r.Width / 2, r.Y + r.Height / 2);
        }
    }

    // ─── Our own windows (the panels) ──────────────────────────────────────────────────────

    /// <summary>
    /// Exact position and size for our own window, asked as a pager would. ⚠️ Not as the window
    /// itself: KWin keeps an application's own window out of the space its desktop panel reserves,
    /// and a layout that covers the taskbar puts panels right there.
    /// </summary>
    public static void PlaceOwn(long window, LayoutRect r)
    {
        lock (Gate)
        {
            if (!Open()) return;
            const long flags = 10 | (0xF << 8) | (2 << 12);
            SendToRoot((ulong)window, "_NET_MOVERESIZE_WINDOW", flags, r.X, r.Y, r.Width, r.Height);
            _ = XFlush(_display);
        }
    }

    /// <summary>
    /// Keeps our own window above others (_NET_WM_STATE_ABOVE), or stops. Window managers put
    /// such windows over the desktop's panel: KWin in the panel's own layer, above it. It's how a
    /// layout covers the taskbar on Linux, and only while that layout is in front (ClientPanelHost).
    /// </summary>
    public static void SetKeepAbove(long window, bool above)
    {
        lock (Gate)
        {
            if (!Open()) return;
            // _NET_WM_STATE: 1 add or 0 remove, the state, no second state, from a pager (2).
            SendToRoot((ulong)window, "_NET_WM_STATE", above ? 1 : 0, (long)Atom("_NET_WM_STATE_ABOVE"), 0, 2);
            _ = XFlush(_display);
        }
    }

    /// <summary>
    /// To the top of the stack without taking focus. As a pager's request: a window manager
    /// stops an application raising itself over the window in use, which is what a panel brought
    /// forward with its clients has to do.
    /// </summary>
    public static void RaiseOwn(long window)
    {
        lock (Gate)
        {
            if (!Open()) return;
            Restack((ulong)window, 0, below: false);
            _ = XFlush(_display);
        }
    }

    /// <summary>
    /// Whether clicking our own window gives it the keyboard (the ICCCM input hint). Off for a
    /// panel, so a game client keeps its keys; on while a tool in it is being typed into.
    /// </summary>
    public static void SetTakesFocus(long window, bool takesFocus)
    {
        lock (Gate)
        {
            if (!Open()) return;
            var existing = XGetWMHints(_display, (ulong)window);
            var hints = existing == IntPtr.Zero ? new XWMHints() : Marshal.PtrToStructure<XWMHints>(existing);
            if (existing != IntPtr.Zero) _ = XFree(existing);
            hints.flags |= InputHint;
            hints.input = takesFocus ? 1 : 0;
            _ = XSetWMHints(_display, (ulong)window, ref hints);
            _ = XFlush(_display);
        }
    }

    /// <summary>
    /// Takes the "wants attention" mark off our own window. KWin puts it on a window shown without
    /// being given focus, which every panel is on purpose, and the desktop then flags the app.
    /// </summary>
    public static void ClearAttention(long window)
    {
        lock (Gate)
        {
            if (!Open() || !HasState((ulong)window, "_NET_WM_STATE_DEMANDS_ATTENTION")) return;
            // _NET_WM_STATE: 0 to remove, the state, no second state, from a pager (2).
            SendToRoot((ulong)window, "_NET_WM_STATE", 0, (long)Atom("_NET_WM_STATE_DEMANDS_ATTENTION"), 0, 2);
            _ = XFlush(_display);
        }
    }

    // ─── GNOME's taskbar cover (TaskbarCoverWay.FullScreenStandIn) ─────────────────────────

    /// <summary>By monitor key: our stand-in window there, and whether it is showing.</summary>
    private static readonly Dictionary<string, (ulong Window, bool Shown)> StandIns = [];

    /// <summary>One of our stand-in windows, which isn't a window anyone brought to the front.</summary>
    public static bool IsStandIn(long window)
    {
        lock (Gate) return StandIns.Values.Any(s => s.Window == (ulong)window);
    }

    /// <summary>
    /// Shows or hides a monitor's stand-in: a full screen window of ours that draws nothing and
    /// takes no clicks (an empty shape), so GNOME Shell takes the monitor as being in full screen
    /// and hides its top bar there, as it does for a full screen game, while the panels and
    /// clients under it are seen and used as before. It never takes focus, so GNOME keeps it among
    /// ordinary windows rather than over them; invisible, where it stands among them doesn't matter.
    /// </summary>
    public static void ShowStandIn(string monitorKey, LayoutRect bounds, bool show)
    {
        lock (Gate)
        {
            if (!Open()) return;
            StandIns.TryGetValue(monitorKey, out var standIn);
            if (standIn.Shown == show) return;
            if (!show)
            {
                _ = XUnmapWindow(_display, standIn.Window);
                StandIns[monitorKey] = (standIn.Window, false);
                _ = XFlush(_display);
                return;
            }

            var window = standIn.Window != 0 ? standIn.Window : CreateStandIn();
            // Set each time before mapping: where it goes, and its state, which a window manager
            // reads as it takes a window on and drops when it lets one go.
            _ = XMoveResizeWindow(_display, window, bounds.X, bounds.Y, (uint)Math.Max(1, bounds.Width), (uint)Math.Max(1, bounds.Height));
            var size = new XSizeHints { flags = USPosition | USSize, x = bounds.X, y = bounds.Y, width = bounds.Width, height = bounds.Height };
            XSetWMNormalHints(_display, window, ref size);
            SetAtoms(window, "_NET_WM_STATE", "_NET_WM_STATE_FULLSCREEN", "_NET_WM_STATE_SKIP_TASKBAR", "_NET_WM_STATE_SKIP_PAGER");
            _ = XMapWindow(_display, window);
            StandIns[monitorKey] = (window, true);
            _ = XFlush(_display);
        }
    }

    /// <summary>Every stand-in gone: placement off, or the app closing.</summary>
    public static void RemoveStandIns()
    {
        lock (Gate)
        {
            if (_display == IntPtr.Zero) return;
            foreach (var standIn in StandIns.Values) _ = XDestroyWindow(_display, standIn.Window);
            StandIns.Clear();
            _ = XFlush(_display);
        }
    }

    private static ulong CreateStandIn()
    {
        var window = XCreateSimpleWindow(_display, _root, 0, 0, 1, 1, 0, 0, 0);
        SetText(window, "WM_NAME", "STRING", "EVE Console");
        SetText(window, "_NET_WM_NAME", "UTF8_STRING", "EVE Console");
        SetText(window, "WM_CLASS", "STRING", "EveConsole\0EveConsole");
        SetLongs(window, "_NET_WM_PID", XaCardinal, Environment.ProcessId);
        // No frame, and never the keyboard.
        SetLongs(window, "_MOTIF_WM_HINTS", Atom("_MOTIF_WM_HINTS"), 2, 0, 0, 0, 0);
        var hints = new XWMHints { flags = InputHint, input = 0 };
        _ = XSetWMHints(_display, window, ref hints);
        // Nothing drawn and no clicks taken, anywhere in it.
        try
        {
            XShapeCombineRectangles(_display, window, ShapeBounding, 0, 0, [], 0, ShapeSet, Unsorted);
            XShapeCombineRectangles(_display, window, ShapeInput, 0, 0, [], 0, ShapeSet, Unsorted);
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return window;
    }

    private static void SetAtoms(ulong window, string property, params string[] atoms) =>
        SetLongs(window, property, XaAtom, [.. atoms.Select(a => (long)Atom(a))]);

    private static void SetLongs(ulong window, string property, ulong type, params long[] values) =>
        _ = XChangeProperty(_display, window, Atom(property), type, 32, PropModeReplace, values, values.Length);

    private static void SetText(ulong window, string property, string type, string text)
    {
        var bytes = (type == "UTF8_STRING" ? Encoding.UTF8 : Encoding.Latin1).GetBytes(text);
        _ = XChangeProperty(_display, window, Atom(property), type == "STRING" ? XaString : Atom(type), 8, PropModeReplace, bytes, bytes.Length);
    }

    /// <summary>
    /// Cuts holes in our own window, so clients sitting in a panel show through it and get their
    /// own clicks; none clears them. Rectangles are in the window's own coordinates.
    /// </summary>
    public static void SetHoles(long window, int width, int height, IReadOnlyList<LayoutRect> holes)
    {
        lock (Gate)
        {
            if (!Open()) return;
            try
            {
                foreach (var kind in new[] { ShapeBounding, ShapeInput })
                {
                    if (holes.Count == 0)
                    {
                        XShapeCombineMask(_display, (ulong)window, kind, 0, 0, 0, ShapeSet);
                        continue;
                    }
                    var whole = new[] { new XRectangle(0, 0, width, height) };
                    XShapeCombineRectangles(_display, (ulong)window, kind, 0, 0, whole, 1, ShapeSet, Unsorted);
                    var cut = holes.Select(h => new XRectangle(h.X, h.Y, h.Width, h.Height)).ToArray();
                    XShapeCombineRectangles(_display, (ulong)window, kind, 0, 0, cut, cut.Length, ShapeSubtract, Unsorted);
                }
                _ = XFlush(_display);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
    }

    // ─── Watching ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Reports the window with the keyboard changing, and the stacking changing (which covers
    /// windows shown, hidden, minimised, restored and raised), from a thread of its own on its own
    /// connection, until disposed. The callbacks run on that thread.
    /// </summary>
    public static IDisposable? Watch(Action<long> activeChanged, Action restacked)
    {
        lock (Gate)
        {
            if (!Open()) return null;
        }
        var display = XOpenDisplay(IntPtr.Zero);
        if (display == IntPtr.Zero) return null;
        var watcher = new Watcher(display, activeChanged, restacked);
        watcher.Start();
        return watcher;
    }

    private sealed class Watcher(IntPtr display, Action<long> activeChanged, Action restacked) : IDisposable
    {
        private volatile bool _stop;
        private Thread? _thread;

        public void Start()
        {
            var root = XDefaultRootWindow(display);
            var active = XInternAtom(display, Encoding.UTF8.GetBytes("_NET_ACTIVE_WINDOW" + "\0"), false);
            var stacking = XInternAtom(display, Encoding.UTF8.GetBytes("_NET_CLIENT_LIST_STACKING" + "\0"), false);
            _ = XSelectInput(display, root, PropertyChangeMask);
            _ = XFlush(display);
            _thread = new Thread(() =>
            {
                var fd = XConnectionNumber(display);
                while (!_stop)
                {
                    if (XPending(display) == 0)
                    {
                        // Waits on the connection, waking now and then to see whether to stop.
                        var poll = new PollFd { fd = fd, events = PollIn };
                        _ = PollOne(ref poll, 1, 250);
                        continue;
                    }
                    _ = XNextEvent(display, out var e);
                    if (e.type != PropertyNotify) continue;
                    if (e.atom == active)
                    {
                        var now = ReadLongs(display, root, active);
                        activeChanged(now.Count > 0 ? now[0] : 0);
                    }
                    else if (e.atom == stacking) restacked();
                }
                _ = XCloseDisplay(display);
            })
            { IsBackground = true, Name = "X11 window watch" };
            _thread.Start();
        }

        public void Dispose() => _stop = true;
    }

    // ─── Reading and asking ────────────────────────────────────────────────────────────────

    private static void Restack(ulong window, ulong sibling, bool below) =>
        // _NET_RESTACK_WINDOW: source (2, a pager), sibling, detail (0 Above, 1 Below).
        SendToRoot(window, "_NET_RESTACK_WINDOW", 2, (long)sibling, below ? 1 : 0);

    private static void SendToRoot(ulong window, string message, params long[] data)
    {
        var e = new XEvent
        {
            type = ClientMessage,
            send_event = 1,
            display = _display,
            window = window,
            atom = Atom(message),
            format = 32,
        };
        for (var i = 0; i < data.Length && i < 5; i++) e.SetLong(i, data[i]);
        _ = XSendEvent(_display, _root, false, SubstructureNotifyMask | SubstructureRedirectMask, ref e);
    }

    private static bool Geometry(ulong window, out LayoutRect rect, out bool viewable)
    {
        rect = default;
        viewable = false;
        if (XGetWindowAttributes(_display, window, out var a) == 0) return false;
        if (!XTranslateCoordinates(_display, window, _root, 0, 0, out var x, out var y, out _)) return false;
        rect = new LayoutRect(x, y, a.width, a.height);
        viewable = a.map_state == IsViewable;
        return true;
    }

    private static int PidOf(ulong window) => Longs(window, "_NET_WM_PID") is [var pid, ..] ? (int)pid : 0;

    private static string Title(ulong window)
    {
        var title = Text(window, "_NET_WM_NAME", utf8: true);
        return title.Length > 0 ? title : Text(window, "WM_NAME", utf8: false);
    }

    private static bool HasState(ulong window, string state)
    {
        var wanted = (long)Atom(state);
        return Longs(window, "_NET_WM_STATE").Contains(wanted);
    }

    private static ulong Atom(string name)
    {
        if (Atoms.TryGetValue(name, out var atom)) return atom;
        atom = XInternAtom(_display, Encoding.UTF8.GetBytes(name + "\0"), false);
        Atoms[name] = atom;
        return atom;
    }

    private static string? AtomName(ulong atom)
    {
        if (atom == 0) return null;
        var name = XGetAtomName(_display, atom);
        if (name == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(name); }
        finally { _ = XFree(name); }
    }

    private static List<long> Longs(ulong window, string property) => ReadLongs(_display, window, Atom(property));

    /// <summary>A format-32 property: X hands those back as C longs, whatever their type.</summary>
    private static List<long> ReadLongs(IntPtr display, ulong window, ulong property)
    {
        var values = new List<long>();
        if (XGetWindowProperty(display, window, property, 0, 4096, false, AnyPropertyType,
                out _, out var format, out var count, out _, out var data) != 0 || data == IntPtr.Zero)
            return values;
        try
        {
            if (format == 32)
                for (var i = 0; i < (int)count; i++) values.Add(Marshal.ReadInt64(data, i * 8));
        }
        finally { _ = XFree(data); }
        return values;
    }

    private static string Text(ulong window, string property, bool utf8)
    {
        if (XGetWindowProperty(_display, window, Atom(property), 0, 1024, false, AnyPropertyType,
                out _, out var format, out var count, out _, out var data) != 0 || data == IntPtr.Zero)
            return "";
        try
        {
            if (format != 8 || count == 0) return "";
            var bytes = new byte[(int)count];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return (utf8 ? Encoding.UTF8 : Encoding.Latin1).GetString(bytes).TrimEnd('\0');
        }
        finally { _ = XFree(data); }
    }

    // ─── Native ────────────────────────────────────────────────────────────────────────────

    private const ulong AnyPropertyType = 0;
    private const int ClientMessage = 33, PropertyNotify = 28, IsViewable = 2;
    private const long PropertyChangeMask = 1L << 22, SubstructureNotifyMask = 1L << 19, SubstructureRedirectMask = 1L << 20;
    private const long InputHint = 1;
    private const long USPosition = 1, USSize = 2;
    private const ulong XaAtom = 4, XaCardinal = 6, XaString = 31;
    private const int PropModeReplace = 0;
    private const int ShapeBounding = 0, ShapeInput = 2, ShapeSet = 0, ShapeSubtract = 3, Unsorted = 0;
    private const short PollIn = 1;

    private delegate int XErrorHandler(IntPtr display, IntPtr error);

    /// <summary>
    /// The 192 bytes of an XEvent, with the fields of the two kinds used here: a ClientMessage sent,
    /// and a PropertyNotify received (whose atom sits where a ClientMessage has its type).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    private struct XEvent
    {
        [FieldOffset(0)] public int type;
        [FieldOffset(16)] public int send_event;
        [FieldOffset(24)] public IntPtr display;
        [FieldOffset(32)] public ulong window;
        [FieldOffset(40)] public ulong atom;
        [FieldOffset(48)] public int format;
        [FieldOffset(56)] private long l0;
        [FieldOffset(64)] private long l1;
        [FieldOffset(72)] private long l2;
        [FieldOffset(80)] private long l3;
        [FieldOffset(88)] private long l4;

        public void SetLong(int index, long value)
        {
            switch (index)
            {
                case 0: l0 = value; break;
                case 1: l1 = value; break;
                case 2: l2 = value; break;
                case 3: l3 = value; break;
                default: l4 = value; break;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XWindowAttributes
    {
        public int x, y, width, height, border_width, depth;
        public IntPtr visual;
        public ulong root;
        public int @class, bit_gravity, win_gravity, backing_store;
        public ulong backing_planes, backing_pixel;
        public int save_under;
        public ulong colormap;
        public int map_installed, map_state;
        public long all_event_masks, your_event_mask, do_not_propagate_mask;
        public int override_redirect;
        public IntPtr screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XSizeHints
    {
        public long flags;
        public int x, y, width, height, min_width, min_height, max_width, max_height, width_inc, height_inc;
        public int min_aspect_x, min_aspect_y, max_aspect_x, max_aspect_y;
        public int base_width, base_height, win_gravity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XWMHints
    {
        public long flags;
        public int input, initial_state;
        public ulong icon_pixmap, icon_window;
        public int icon_x, icon_y;
        public ulong icon_mask, window_group;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XRectangle(int left, int top, int across, int down)
    {
        public short x = (short)left, y = (short)top;
        public ushort width = (ushort)Math.Max(0, across), height = (ushort)Math.Max(0, down);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XRRMonitorInfo
    {
        public ulong name;
        public int primary, automatic, noutput;
        public int x, y, width, height, mwidth, mheight;
        public IntPtr outputs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XRRScreenResources
    {
        public ulong timestamp, configTimestamp;
        public int ncrtc;
        public IntPtr crtcs;
        public int noutput;
        public IntPtr outputs;
        public int nmode;
        public IntPtr modes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XRRModeInfo
    {
        public ulong id;
        public uint width, height;
        public ulong dotClock;
        public uint hSyncStart, hSyncEnd, hTotal, hSkew, vSyncStart, vSyncEnd, vTotal;
        public IntPtr name;
        public uint nameLength;
        public ulong modeFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int fd; public short events, revents; }

    private const string X11 = "libX11.so.6", Xrandr = "libXrandr.so.2", Xext = "libXext.so.6";

    [DllImport(X11)] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(X11)] private static extern int XCloseDisplay(IntPtr display);
    [DllImport(X11)] private static extern ulong XDefaultRootWindow(IntPtr display);
    [DllImport(X11)] private static extern ulong XInternAtom(IntPtr display, byte[] name, bool onlyIfExists);
    [DllImport(X11)] private static extern IntPtr XGetAtomName(IntPtr display, ulong atom);
    [DllImport(X11)] private static extern int XFree(IntPtr data);
    [DllImport(X11)] private static extern int XFlush(IntPtr display);
    [DllImport(X11)] private static extern IntPtr XSetErrorHandler(XErrorHandler handler);
    [DllImport(X11)] private static extern int XGetWindowProperty(IntPtr display, ulong window, ulong property, long offset, long length, bool delete, ulong type,
        out ulong actualType, out int actualFormat, out ulong count, out ulong bytesAfter, out IntPtr data);
    [DllImport(X11)] private static extern int XGetWindowAttributes(IntPtr display, ulong window, out XWindowAttributes attributes);
    [DllImport(X11)] private static extern bool XTranslateCoordinates(IntPtr display, ulong from, ulong to, int x, int y, out int toX, out int toY, out ulong child);
    [DllImport(X11)] private static extern int XSendEvent(IntPtr display, ulong window, bool propagate, long mask, ref XEvent e);
    [DllImport(X11)] private static extern int XSelectInput(IntPtr display, ulong window, long mask);
    [DllImport(X11)] private static extern int XPending(IntPtr display);
    [DllImport(X11)] private static extern int XNextEvent(IntPtr display, out XEvent e);
    [DllImport(X11)] private static extern int XConnectionNumber(IntPtr display);
    [DllImport(X11)] private static extern IntPtr XGetWMHints(IntPtr display, ulong window);
    [DllImport(X11)] private static extern int XSetWMHints(IntPtr display, ulong window, ref XWMHints hints);
    [DllImport(X11)] private static extern void XSetWMNormalHints(IntPtr display, ulong window, ref XSizeHints hints);
    [DllImport(X11)] private static extern ulong XCreateSimpleWindow(IntPtr display, ulong parent, int x, int y, uint width, uint height, uint border, ulong borderColor, ulong background);
    [DllImport(X11)] private static extern int XDestroyWindow(IntPtr display, ulong window);
    [DllImport(X11)] private static extern int XMapWindow(IntPtr display, ulong window);
    [DllImport(X11)] private static extern int XUnmapWindow(IntPtr display, ulong window);
    [DllImport(X11)] private static extern int XMoveResizeWindow(IntPtr display, ulong window, int x, int y, uint width, uint height);
    [DllImport(X11)] private static extern int XChangeProperty(IntPtr display, ulong window, ulong property, ulong type, int format, int mode, long[] data, int count);
    [DllImport(X11)] private static extern int XChangeProperty(IntPtr display, ulong window, ulong property, ulong type, int format, int mode, byte[] data, int count);
    [DllImport(Xrandr)] private static extern IntPtr XRRGetMonitors(IntPtr display, ulong window, bool active, out int count);
    [DllImport(Xrandr)] private static extern void XRRFreeMonitors(IntPtr monitors);
    [DllImport(Xrandr)] private static extern IntPtr XRRGetScreenResourcesCurrent(IntPtr display, ulong window);
    [DllImport(Xrandr)] private static extern void XRRFreeScreenResources(IntPtr resources);
    [DllImport(Xext)] private static extern void XShapeCombineRectangles(IntPtr display, ulong window, int kind, int x, int y, XRectangle[] rects, int count, int op, int ordering);
    [DllImport(Xext)] private static extern void XShapeCombineMask(IntPtr display, ulong window, int kind, int x, int y, ulong pixmap, int op);
    [DllImport("libc", EntryPoint = "poll")] private static extern int PollOne(ref PollFd fd, uint count, int timeout);
}
