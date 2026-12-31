using EveConsole.Themes;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services.ClientLayouts;
using EveConsole.ViewModels;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>What the controls on a panel need from outside it.</summary>
public sealed record PanelSurroundings(MainWindowViewModel? MainScreen, string MonitorKey, MonitorFocus Focus);

/// <summary>
/// One top-level panel on screen, with everything docked inside it drawn in this one window: any
/// panels within it, and the controls. A panel holding nothing shows its name and size.
///
/// <para>⚠️ Everything here acts on this window's own handle. It stays out of Alt-Tab, and clicking
/// it doesn't take focus, so a game client keeps its keys. When panels get things to type in, an
/// item that needs typing will have to take focus for itself; the app never hands it back to a
/// client, because clicking back into the game is the user's own action.</para>
/// </summary>
public partial class ClientPanelWindow : Window
{
    private LayoutRect _rect;
    private IReadOnlyList<PlacedPart>? _parts;
    private PanelSurroundings? _around;
    private bool _hasHoles;

    /// <summary>A click anywhere on the panel, whatever ends up handling it.</summary>
    public event Action? Pressed;

    /// <summary>The click let go, which is when a button acts.</summary>
    public event Action? Released;

    /// <summary>Asked for by <see cref="BringForwardWithClients"/>; the host raises the monitor.</summary>
    public event Action? MonitorForwardRequested;

    /// <summary>
    /// This panel, the others on its monitor and that monitor's clients in front, as a click on the
    /// panel does: for a tool shown in the panel from the main window, which would otherwise come
    /// forward alone, over clients still behind other windows. Focus stays where it was.
    /// </summary>
    public void BringForwardWithClients()
    {
        if (MonitorForwardRequested is null)
        {
            BringForward();
            BringPopupsForward();
        }
        else MonitorForwardRequested();
    }

    public ClientPanelWindow()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, (_, _) => Pressed?.Invoke(), RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => Released?.Invoke(), RoutingStrategies.Tunnel, handledEventsToo: true);
        ScalingChanged += (_, _) => BuildParts();
        Deactivated += (_, _) => StayOutOfTheWay();
        Closed += (_, _) => EveConsole.Services.UiScaleService.Changed -= OnUiScaleChanged;
        EveConsole.Services.UiScaleService.Changed += OnUiScaleChanged;
    }

    /// <summary>
    /// Drawn at the new scale at once. The layout is placed again for it too, which sizes this
    /// window and what's in it afresh.
    /// </summary>
    private void OnUiScaleChanged() => BuildParts();

    /// <summary>
    /// Takes the keyboard, for a tool or menu in this panel the user has just clicked, as a window
    /// of tabs would. Only until something else is clicked: from then on the panel goes back to
    /// never taking focus, so a click on the rest of it leaves a game client with its keys. Nothing
    /// here ever hands focus back to a client.
    /// </summary>
    public void TakeFocus()
    {
        if (OperatingSystem.IsLinux() && TryGetPlatformHandle()?.Handle is { } own)
        {
            X11Windows.SetTakesFocus(own.ToInt64(), true);
            if (!IsActive) Activate();
            return;
        }
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle) return;
        var style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        if ((style & WS_EX_NOACTIVATE) != 0) SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(style & ~WS_EX_NOACTIVATE));
        if (!IsActive) Activate();
    }

    /// <summary>
    /// In front of other programs' windows, still without taking focus. Clicking won't do this by
    /// itself: a window that never activates doesn't get raised either.
    /// ⚠️ Through always-on-top and straight back, and it doesn't stay on top. HWND_TOP does nothing
    /// here, because Windows ignores it from a program that isn't the one in front.
    /// <para>⚠️ This panel only (SWP_NOOWNERZORDER). Every panel, on every monitor, is owned by the
    /// one hidden window Avalonia parks out-of-taskbar windows under, and Windows moves an owner
    /// with its owned windows: raising one monitor's panels raised all of them, over whatever was
    /// in front on the other monitors (Slack, say). Activating a client then had the taskbar find a
    /// marked panel on top of every monitor, and it dropped everywhere.</para>
    /// </summary>
    public void BringForward()
    {
        // X11: to the top, asked of the window manager as a pager would, which doesn't take focus
        // and doesn't stay on top either.
        if (OperatingSystem.IsLinux() && TryGetPlatformHandle()?.Handle is { } own) { X11Windows.RaiseOwn(own.ToInt64()); return; }
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle) return;
        const uint flags = SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        SetWindowPos(handle, HWND_TOPMOST, 0, 0, 0, 0, flags);
        SetWindowPos(handle, HWND_NOTOPMOST, 0, 0, 0, 0, flags);
    }

    /// <summary>
    /// What has dropped down or opened from this panel, back in front of it, once every panel on the
    /// monitor has been brought forward.
    /// <para>⚠️ Windows doesn't carry them along: <see cref="BringForward"/> moves the panel's window
    /// alone, and the clients then go right beneath it, over anything the panel had open. Avalonia 11
    /// kept every popup on top of everything, so it didn't show; from Avalonia 12 they are ordinary
    /// windows, and a click inside a dropped panel put it behind the game client, as if it had closed.</para>
    /// </summary>
    public void BringPopupsForward()
    {
        if (!OperatingSystem.IsWindows()) return;
        const uint flags = SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        foreach (var popup in PopupHandles(OpenedPopups))
        {
            SetWindowPos(popup, HWND_TOPMOST, 0, 0, 0, 0, flags);
            SetWindowPos(popup, HWND_NOTOPMOST, 0, 0, 0, 0, flags);
        }
    }

    /// <summary>
    /// What this panel has open, right above it and under whatever is over the panel: for something
    /// opened by itself rather than by a click, which would otherwise come up over the main window.
    /// </summary>
    public void KeepPopupsWithPanel()
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle) return;
        const uint flags = SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        foreach (var popup in PopupHandles(OpenedPopups))
        {
            var above = GetWindow(handle, GW_HWNDPREV);
            // ⚠️ Not beneath one kept on top: that could keep this on top too.
            if (above != IntPtr.Zero && (GetWindowLongPtr(above, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0) above = HWND_NOTOPMOST;
            if (above != popup) SetWindowPos(popup, above, 0, 0, 0, 0, flags);
            handle = popup;
        }
    }

    /// <summary>Whether a window is this panel's, or one of what it has open.</summary>
    public bool IsOrHolds(IntPtr window) =>
        window != IntPtr.Zero && (TryGetPlatformHandle()?.Handle == window || PopupHandles(OpenedPopups).Contains(window));

    /// <summary>In the order opened, each before what was opened from it. One kept on top stays as it is.</summary>
    private IEnumerable<IntPtr> PopupHandles(IReadOnlyList<Popup> popups)
    {
        foreach (var popup in popups)
        {
            if (!popup.Topmost && popup.Child is { } child && GetTopLevel(child) is { } top && top != this
                && top.TryGetPlatformHandle()?.Handle is { } handle)
                yield return handle;
            foreach (var inner in PopupHandles(popup.OpenedPopups)) yield return inner;
        }
    }

    /// <summary>The controls whose dropped panel is pinned, by part, so building the panel again keeps them down.</summary>
    private readonly HashSet<string> _pinned = [];

    /// <param name="around">Where controls get their values and actions.</param>
    public void Show(PlacedPanel panel, PanelSurroundings around)
    {
        var moved = panel.Rect != _rect;
        var changed = !ReferenceEquals(panel.Parts, _parts) || !ReferenceEquals(around.MainScreen, _around?.MainScreen);
        _rect = panel.Rect;
        _parts = panel.Parts;
        _around = around;
        // A tool's tab finds what to do through its window, as in a window of tabs.
        DataContext = around.MainScreen;

        Surface.Look = panel.Look;
        Label.Children.Clear();
        if ((panel.Parts?.Count ?? 0) == 0) AddLabel(Label, panel.Name, _rect);

        if (!IsVisible)
        {
            Position = new PixelPoint(_rect.X, _rect.Y);
            Width = _rect.Width;
            Height = _rect.Height;
            Show();
            StayOutOfTheWay();
            // X11: the window manager may only mark a panel shown without focus once it has mapped.
            if (OperatingSystem.IsLinux()) Avalonia.Threading.DispatcherTimer.RunOnce(StayOutOfTheWay, TimeSpan.FromMilliseconds(500));
        }
        PutInPlace();
        if (moved || changed)
        {
            BuildParts();
            CutHolesForClients();
        }
    }

    /// <summary>
    /// A client sitting inside this panel has to show through it and get its own clicks, whichever
    /// of them is in front, so this window simply has no surface there. Our own window only: the
    /// client isn't touched.
    /// </summary>
    private void CutHolesForClients()
    {
        var holes = _parts?.Where(p => p.Kind == PlacedPartKind.Client && !p.Rect.IsEmpty).ToList() ?? [];
        if (OperatingSystem.IsLinux() && TryGetPlatformHandle()?.Handle is { } own)
        {
            // X11's shape extension: the window's outline and where it takes clicks, both.
            if (holes.Count == 0 && !_hasHoles) return;
            X11Windows.SetHoles(own.ToInt64(), _rect.Width, _rect.Height,
                [.. holes.Select(h => new LayoutRect(h.Rect.X - _rect.X, h.Rect.Y - _rect.Y, h.Rect.Width, h.Rect.Height))]);
            _hasHoles = holes.Count > 0;
            return;
        }
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle) return;
        if (holes.Count == 0)
        {
            if (_hasHoles) _ = SetWindowRgn(handle, IntPtr.Zero, true);
            _hasHoles = false;
            return;
        }

        var region = CreateRectRgn(0, 0, _rect.Width, _rect.Height);
        foreach (var hole in holes)
        {
            var cut = CreateRectRgn(hole.Rect.X - _rect.X, hole.Rect.Y - _rect.Y, hole.Rect.Right - _rect.X, hole.Rect.Bottom - _rect.Y);
            _ = CombineRgn(region, region, cut, RGN_DIFF);
            DeleteObject(cut);
        }
        // Windows owns the region once it is set; one it refused is still ours to free.
        if (SetWindowRgn(handle, region, true) == 0) { DeleteObject(region); return; }
        _hasHoles = true;
    }

    private void BuildParts()
    {
        Parts.Children.Clear();
        if (_parts == null) return;
        // ⚠️ The layout is in the screen's pixels, already sized for the UI scale (see
        // ClientLayoutCalculator.Calculate), so each part goes at exactly its pixels, and only what
        // it draws inside them is at the UI scale. Not the whole window scaled, as other windows
        // are (UiScaleService is off for this one): that also grew the window's frame, which is the
        // layout's, and pushed what was docked on the right off the end.
        var scale = RenderScaling;
        var uiScale = EveConsole.Services.UiScaleService.Scale;
        foreach (var part in _parts)
        {
            var view = BuildPart(part);
            if (view == null) continue;
            var host = new EveConsole.Services.UiScaleHost(view)
            {
                Scale = uiScale,
                Width = part.Rect.Width / scale,
                Height = part.Rect.Height / scale,
            };
            Canvas.SetLeft(host, (part.Rect.X - _rect.X) / scale);
            Canvas.SetTop(host, (part.Rect.Y - _rect.Y) / scale);
            Parts.Children.Add(host);
        }
    }

    private Control? BuildPart(PlacedPart part)
    {
        switch (part.Kind)
        {
            case PlacedPartKind.Panel:
                var panel = new Panel();
                panel.Children.Add(new ClientPanelSurface { Look = part.Look });
                if (part.Bare)
                {
                    var label = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    AddLabel(label, part.Name, part.Rect);
                    panel.Children.Add(label);
                }
                return panel;

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.Mumble:
                return new PanelMumbleControl(_around?.MainScreen, part.Options);

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.Worklist:
                if (_around?.MainScreen is not { } main) return null;
                var worklist = new PanelWorklistVm(main.WorklistVm, main.CharacterVm.Characters, _around.Focus, _around.MonitorKey)
                {
                    OpenWorklist = () => main.ShowTool("worklist"),
                };
                if (PanelControls.WorklistModeOf(part.Options) != WorklistControlMode.SingleLine)
                    return new PanelWorklistControl { DataContext = worklist };
                var line = new PanelWorklistLine(worklist) { IsPinned = _pinned.Contains(part.Id) };
                line.PinnedChanged += pinned =>
                {
                    if (pinned) _pinned.Add(part.Id);
                    else _pinned.Remove(part.Id);
                };
                return line;

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.Intel:
                return _around?.MainScreen is not { } intelMain ? null : BuildIntel(intelMain, part.Options, _around);

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.Menu:
                return _around?.MainScreen is not { } menuMain ? null : new PanelMenuControl(menuMain, part.Options, _around.MonitorKey);

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.ToolContainer:
                return _around?.MainScreen is not { } toolsMain ? null : new PanelToolContainer(toolsMain, part.Id, part.Options, _around.MonitorKey);

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.Agent:
                return _around?.MainScreen is not { } agentMain ? null : new PanelAgentControl(agentMain);

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) is { } sectionKind && PanelControls.OverviewSectionOf(sectionKind) is { } section:
                return _around?.MainScreen is not { } sectionMain ? null : new PanelOverviewSection(sectionMain, section);

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.GroupChatRoom:
                return _around?.MainScreen is not { } roomMain ? null : new PanelGroupChatControl(new PanelGroupChatVm(roomMain.GroupChatVm, part.Options?.GroupChatRoom));

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.DirectMessageChat:
                return _around?.MainScreen is not { } dmChatMain ? null : new PanelDmControl(new PanelDmVm(dmChatMain.MessagesVm));

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.Alerts:
                return _around?.MainScreen is not { } alertsMain ? null : new PanelAlertsControl(alertsMain);

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.DirectMessages:
                return _around?.MainScreen is not { } dmMain ? null : PanelChatLine.Messages(dmMain);

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) == PanelControlKind.GroupChat:
                return _around?.MainScreen is not { } groupMain ? null : PanelChatLine.GroupChat(groupMain);

            case PlacedPartKind.Control when PanelControls.Parse(part.Control) is { } kind && ClientPanelItemView.Shows(kind):
                // The background process line starts at the left: its text grows and shrinks as the
                // processes come and go, and centered it moved about (user, 2026-11-13).
                var across = kind == PanelControlKind.EsiStatus ? HorizontalAlignment.Left : HorizontalAlignment.Center;
                var control = new ClientPanelItemView
                {
                    DataContext = _around?.MainScreen,
                    HorizontalAlignment = across,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                control.ShowOnly(kind);

                // Centered (or at the left, above) in the room the layout gave it, and made smaller to
                // fit when the room is smaller than it — never larger. ⚠️ Not clipped: a gear too tall
                // for a thin bar, or for one whose edge keeps some of its height, was cut off at the top
                // and the side.
                var room = new Panel { Background = Brushes.Transparent };
                room.Children.Add(new Viewbox
                {
                    Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                    HorizontalAlignment = across, Child = control,
                });
                return room;

            // A client's place is a hole in this window, and an empty cell is just more of the panel.
            default:
                return null;
        }
    }

    /// <summary>
    /// An Intel control: live intel with jumps from the character in this monitor's client, as a
    /// list or as one line that drops the list down. Its links open where any tool opens and bring
    /// that window forward over the clients, putting the dropped list away. Its icons open the Intel
    /// tool, and the tool's Paste tab with this panel's character and system chosen.
    /// </summary>
    private Control BuildIntel(MainWindowViewModel main, ControlOptions? options, PanelSurroundings around)
    {
        var vm = new PanelIntelVm(main.IntelSnapshots, main.IntelDistances, main.CharacterVm.Characters,
                                  around.Focus, around.MonitorKey, options);
        PanelIntelLine? line = null;
        vm.Actions = new IntelRowActions
        {
            ShowOnMap = id =>
            {
                main.ShowTool("universe");
                main.MapVm.ShowUniverseTab().Map.FocusSystems([id]);
            },
            AfterNavigate = () =>
            {
                line?.PutAway();
                OnUi.Post(main.BringForwardLastOpened, Avalonia.Threading.DispatcherPriority.Background);
            },
            OpenInTool = id =>
            {
                line?.PutAway();
                main.ShowTool("intel");
                main.IntelVm.ShowSystem(id);
            },
            Watch = main.IntelWatch,
        };
        vm.OpenTool = () =>
        {
            line?.PutAway();
            main.ShowTool("intel");
        };
        // The panel never takes keyboard input: its paste icon opens the tool's Paste tab, with this
        // panel's character and the system it is in already chosen, and the pasting happens there.
        vm.OpenPaste = (characterId, systemId) =>
        {
            line?.PutAway();
            main.ShowTool("intel");
            main.IntelVm.ShowPaste(characterId, systemId);
        };
        vm.OpenChatLogSettings = () =>
        {
            line?.PutAway();
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen != null) main.OpenSettingsOnMonitor?.Invoke(screen.WorkingArea, SettingsText.TabChatLogs);
        };
        if (PanelControls.IntelModeOf(options) == IntelControlMode.SingleLine) return line = new PanelIntelLine(vm);
        return new PanelIntelControl { DataContext = vm };
    }

    /// <summary>Name and size, on one line if the panel is too thin for two.</summary>
    private static void AddLabel(StackPanel into, string name, LayoutRect rect)
    {
        var thin = rect.Height < 40;
        into.Orientation = thin ? Orientation.Horizontal : Orientation.Vertical;
        into.Spacing = thin ? 8 : 2;
        into.Children.Add(new TextBlock
        {
            Text = name.Length > 0 ? name : ClientLayoutsText.PanelDefaultName,
            FontSize = FontSizes.Body,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("TextSecondaryBrush"),
        });
        into.Children.Add(new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentCulture, ClientLayoutsText.CanvasSize, rect.Width, rect.Height),
            FontSize = FontSizes.Small,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("TextFaintBrush"),
        });
    }

    /// <summary>
    /// Exact real pixels, whatever the monitor's scaling makes of Avalonia's units.
    /// ⚠️ SWP_NOSENDCHANGING is what allows a thin bar: without it Windows holds the window to a
    /// minimum height, and a 25 px bar comes out 39 px and overlaps what's next to it. Neither
    /// MinHeight nor answering WM_GETMINMAXINFO lifted that.
    /// </summary>
    /// <summary>Placed again where it already should be: after the window manager's rules for it changed (ClientPanelHost.ApplyDocks).</summary>
    public void PlaceAgain() => PutInPlace();

    private void PutInPlace()
    {
        if (OperatingSystem.IsLinux())
        {
            // X11 has no minimum height to get round. Avalonia is told the size in its own units,
            // so it lays out for it; the window manager is asked for the exact pixels as a pager,
            // since it keeps a window placing itself out of the taskbar's space, which a layout
            // covering the taskbar uses (X11Windows.PlaceOwn).
            var scale = RenderScaling;
            Width = _rect.Width / scale;
            Height = _rect.Height / scale;
            if (TryGetPlatformHandle()?.Handle is { } own) X11Windows.PlaceOwn(own.ToInt64(), _rect);
            else Position = new PixelPoint(_rect.X, _rect.Y);
            return;
        }
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle) return;
        const uint flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING;
        SetWindowPos(handle, IntPtr.Zero, _rect.X, _rect.Y, _rect.Width, _rect.Height, flags);
    }

    private void StayOutOfTheWay()
    {
        // X11: the input hint off, so the window manager doesn't give a panel the keyboard when it
        // is clicked. Out of the taskbar and Alt-Tab already, by ShowInTaskbar in the XAML.
        if (OperatingSystem.IsLinux() && TryGetPlatformHandle()?.Handle is { } own)
        {
            X11Windows.SetTakesFocus(own.ToInt64(), false);
            X11Windows.ClearAttention(own.ToInt64());
            return;
        }
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle) return;
        var style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
    }

    private const int GWL_EXSTYLE = -20, RGN_DIFF = 4;
    private const uint GW_HWNDPREV = 3;
    private const long WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_TOPMOST = 0x00000008;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200, SWP_NOSENDCHANGING = 0x0400;
    private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint which);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr h, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr into, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr gdiObject);
}
