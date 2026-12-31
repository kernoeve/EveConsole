using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>
/// A control on a panel that is one line, and drops a panel down under it when clicked (or above
/// it, at the bottom of a monitor). Clicking anywhere else, a game client included, puts it away,
/// unless it is pinned: then only unpinning it, or a click on the line, lets it go.
/// </summary>
public class PanelDropLine : Border
{
    private readonly Control _line;
    private readonly Popup _drop;
    private readonly double _dropWidth;
    private ClientPanelWindow? _window;

    /// <param name="line">What shows on the panel. Stretched, so a click anywhere on the control lands on it.</param>
    /// <param name="dropped">What drops down.</param>
    protected PanelDropLine(Control line, Control dropped, double dropWidth, double dropHeight)
    {
        _line = line;
        _dropWidth = dropWidth;
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.Hand);

        _drop = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            // ⚠️ Put away from here instead (OnWindowPressed, Watch). Avalonia's own way lays a sheet
            // over the whole panel for as long as this is down, which takes every click: with the
            // dropped panel pinned, nothing else on the panel could be clicked, the line included.
            IsLightDismissEnabled = false,
            Child = new Border
            {
                Width = dropWidth,
                Height = dropHeight,
                BorderThickness = new Thickness(1),
                [!Border.BackgroundProperty] = new DynamicResourceExtension("SurfaceBaseBrush"),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderStrongBrush"),
                Child = dropped,
            },
        };
        _drop.Opened += OnDropOpened;
        _drop.Closed += OnDropClosed;

        // The popup takes no room on the line itself.
        Child = new Panel { Children = { line, _drop } };

        // ⚠️ On the line, not on this control: a press inside the dropped panel is routed up through
        // the popup to here, so a click on a dropdown in it, or a row, closed it.
        if (line is Panel { Background: null } p) p.Background = Brushes.Transparent;
        if (line is Border { Background: null } b) b.Background = Brushes.Transparent;
        line.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            // Whatever is in the panel may need the keyboard, and to know when it's clicked away from.
            _window?.TakeFocus();
            if (!_drop.IsOpen && _drop.Child is Border box) box.Width = Math.Max(_dropWidth, Bounds.Width);
            _drop.IsOpen = !_drop.IsOpen;
            // Put away by its own line, it is let go of too: the next time, it drops down unpinned.
            if (!_drop.IsOpen) IsPinned = false;
            e.Handled = true;
        };
    }

    public bool IsDropped => _drop.IsOpen;

    private bool _isPinned;

    /// <summary>Kept down whatever else is clicked. Unpinned, the next click elsewhere puts it away.</summary>
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value) return;
            _isPinned = value;
            PinnedChanged?.Invoke(value);
        }
    }

    public event Action<bool>? PinnedChanged;

    /// <summary>Puts the dropped panel away, as after following a link in it.</summary>
    public void PutAway() => _drop.IsOpen = false;

    /// <summary>The control is on screen: start whatever keeps it up to date.</summary>
    protected virtual void Shown() { }

    /// <summary>The control has left the screen.</summary>
    protected virtual void Hidden() { }

    /// <summary>The panel has just dropped down.</summary>
    protected virtual void Dropped() { }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as ClientPanelWindow;
        if (_window != null)
        {
            // A click on a game client or anything else outside the app: the panel has lost focus.
            _window.Deactivated += OnWindowDeactivated;
            _window.PropertyChanged += OnWindowChanged;
            // Handled or not: a click on another control of the panel is a click elsewhere too.
            _window.AddHandler(PointerPressedEvent, OnWindowPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        Shown();
        // Built again with the panel, as when the layout or the monitors change, while pinned.
        DropIfPinned();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window != null)
        {
            _window.Deactivated -= OnWindowDeactivated;
            _window.PropertyChanged -= OnWindowChanged;
            _window.RemoveHandler(PointerPressedEvent, OnWindowPressed);
        }
        _window = null;
        _drop.IsOpen = false;
        _watch?.Stop();
        Hidden();
    }

    /// <summary>
    /// A click on the panel this line is on. ⚠️ Clicks inside the dropped panel come through here
    /// as well, and so do those in a dropdown opened from it.
    /// </summary>
    private void OnWindowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_drop.IsOpen || IsPinned || e.Source is not Visual at) return;
        // The line's own clicks are its own.
        if (at == this || this.IsVisualAncestorOf(at) || IsIn(_drop, at)) return;
        _drop.IsOpen = false;
    }

    private static bool IsIn(Popup popup, Visual at) => popup.IsInsidePopup(at) || popup.OpenedPopups.Any(p => IsIn(p, at));

    /// <summary>The panel hidden with its layout takes the dropped panel with it, and a pinned one comes back with it.</summary>
    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (_window is { IsVisible: true }) DropIfPinned();
        else _drop.IsOpen = false;
    }

    /// <summary>Once the panel is laid out, since the dropped panel is placed by where the line is.</summary>
    private void DropIfPinned()
    {
        if (!IsPinned) return;
        OnUi.Post(() =>
        {
            if (!IsPinned || _drop.IsOpen || _window is not { IsVisible: true } window) return;
            if (_drop.Child is Border box) box.Width = Math.Max(_dropWidth, Bounds.Width);
            _drop.IsOpen = true;
            window.KeepPopupsWithPanel();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// Put away when anything but this panel comes to the front, such as a game client: looked at a few
    /// times a second while the panel is down, and when the panel window stops being active.
    /// <para>⚠️ Not just because the panel window stopped being active: a dropdown in the dropped
    /// panel opens a window of its own, which takes that, and the panel closed under the click that
    /// opened it. Nor only then: after that dropdown, the panel window may not be the active window
    /// any more, so a click on the game wouldn't say so.</para>
    /// </summary>
    private void OnWindowDeactivated(object? sender, EventArgs e) =>
        OnUi.Post(PutAwayIfElsewhere, Avalonia.Threading.DispatcherPriority.Background);

    private Avalonia.Threading.DispatcherTimer? _watch;

    private bool _panelSeen;

    private void OnDropOpened(object? sender, EventArgs e)
    {
        _panelSeen = false;
        _watch ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(250), Avalonia.Threading.DispatcherPriority.Background,
            (_, _) => Watch());
        _watch.Start();
        Dropped();
    }

    private void OnDropClosed(object? sender, EventArgs e) => _watch?.Stop();

    /// <summary>
    /// Only once the panel has been in front with this down: if Windows didn't let the panel come
    /// forward, nothing says the user went elsewhere, and a click elsewhere on the panel still puts it away.
    /// </summary>
    private void Watch()
    {
        if (PanelInFront()) _panelSeen = true;
        else if (_panelSeen && !IsPinned) _drop.IsOpen = false;
    }

    private void PutAwayIfElsewhere()
    {
        if (_drop.IsOpen && !IsPinned && !PanelInFront()) _drop.IsOpen = false;
    }

    /// <summary>This panel, or what has dropped down from it. Not the app's other windows: going to one is going elsewhere.</summary>
    private bool PanelInFront() =>
        OperatingSystem.IsWindows() && _window is { } window && window.IsOrHolds(GetForegroundWindow());

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
}
