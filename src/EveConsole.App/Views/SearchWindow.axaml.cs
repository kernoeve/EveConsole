using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>
/// The search box, over the window it was called from. ⚠️ A window of its own rather than something drawn on the other: a web page or
/// a video in a tool is drawn over anything the app draws there.
/// </summary>
public partial class SearchWindow : Window
{
    private static SearchWindow? _open;

    private readonly IInputElement? _before;
    private bool _menuOpen, _closing;

    public SearchWindow() : this(null) { }   // the designer's

    private SearchWindow(IInputElement? before)
    {
        _before = before;
        InitializeComponent();
        // Ahead of the box itself, which would take the arrows and Enter.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Opened      += (_, _) => { Place(); Box.Focus(); };
        Deactivated += (_, _) => { if (!_menuOpen) CloseOnce(giveBack: false); };
    }

    /// <summary>Has a window bring it up on the shortcut. What has the focus there gets the keys first.</summary>
    public static void ListenIn(Window window) =>
        window.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || SearchShortcut.Current is not { } keys || !keys.Matches(e) || window.DataContext is not MainWindowViewModel main) return;
            e.Handled = true;
            ShowOver(window, main);
        }, RoutingStrategies.Bubble);

    public static void ShowOver(Window over, MainWindowViewModel main)
    {
        if (_open is { } there) { there.Activate(); return; }
        var search = main.SearchVm;
        var window = new SearchWindow(over.FocusManager?.GetFocusedElement()) { DataContext = search };

        void OnOpened() => window.CloseOnce(giveBack: false);
        search.Opened += OnOpened;
        window.Closed += (_, _) =>
        {
            search.Opened -= OnOpened;
            search.Stop();
            if (_open == window) _open = null;
        };
        search.Start();

        _open = window;
        window.Show(over);
    }

    /// <summary>Under the owner's title bar, in the middle. Once open, when the UI scale has had its say about the width.</summary>
    private void Place()
    {
        if (Owner is not Window over) return;
        var scale = over.RenderScaling;
        Position = new PixelPoint(
            over.Position.X + (int)((over.Bounds.Width - Width) / 2 * scale),
            over.Position.Y + (int)(56 * scale));
    }

    private void CloseOnce(bool giveBack)
    {
        if (_closing) return;
        _closing = true;
        var owner = Owner as Window;
        Close();
        if (!giveBack) return;
        owner?.Activate();
        _before?.Focus();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (DataContext is not GlobalSearchViewModel vm) return;
        switch (e.Key)
        {
            case Key.Escape: CloseOnce(giveBack: true); break;
            case Key.Down:   vm.Move(1);  BringSelectedIntoView(); break;
            case Key.Up:     vm.Move(-1); BringSelectedIntoView(); break;
            case Key.Enter when e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta: ShowMenu(); break;
            case Key.Enter when !ClearRecentButton.IsFocused: vm.OpenSelected(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void BringSelectedIntoView()
    {
        if (DataContext is GlobalSearchViewModel { Selected: { } row } vm) List.ContainerFromIndex(vm.Rows.IndexOf(row))?.BringIntoView();
    }

    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: FoundRow row } && DataContext is GlobalSearchViewModel vm) vm.Select(row);
    }

    // On the way up: the window closes, and what is below it is not to get half a click.
    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: FoundRow row } && DataContext is GlobalSearchViewModel vm) vm.Open(row);
    }

    private void OnRowMenu(object? sender, ContextRequestedEventArgs e) { e.Handled = true; ShowMenu(); }
    private void OnMoreClick(object? sender, RoutedEventArgs e) => ShowMenu();

    /// <summary>What else can be done with the line selected.</summary>
    private void ShowMenu()
    {
        if (DataContext is not GlobalSearchViewModel { Selected: { } row } vm || Owner is not Window { DataContext: MainWindowViewModel main } owner) return;
        var at   = List.ContainerFromIndex(vm.Rows.IndexOf(row)) ?? (Control)Box;
        var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
        void Entry(string text, Action does)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => { _menuOpen = false; CloseOnce(giveBack: false); does(); };
            menu.Items.Add(item);
        }
        Entry(ShellText.SearchOpen, () => vm.Open(row));
        foreach (var (text, does) in main.OthersFor(row.Found)) Entry(text, does);
        Entry(ShellText.SearchCopyName, () => _ = owner.Clipboard?.SetTextAsync(row.Name));
        if (row.Found.SystemId > 0)
        {
            // Sent from the main window, which is still there once this one has closed.
            var more = new List<Control> { new Separator() };
            DestinationMenu.AddTo(more, owner, row.Found.SystemId, row.Found.System);
            foreach (var item in more.Skip(1)) menu.Items.Add(item);
        }
        menu.Closed += (_, _) => { _menuOpen = false; if (!IsActive) CloseOnce(giveBack: false); };
        _menuOpen = true;
        menu.Open(at);
    }
}
