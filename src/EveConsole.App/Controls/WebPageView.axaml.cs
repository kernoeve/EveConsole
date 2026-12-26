using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.VisualTree;
using EveConsole.Services;

namespace EveConsole.Controls;

/// <summary>
/// A page of another site, in the system's own browser engine, with its address above it.
///
/// <para>⚠️ The page is a stranger's. It runs in the engine's own processes and is given nothing of
/// the app's: no script is run in it, no message from it is listened to, and it can go only to web
/// addresses. What it stores is kept apart from the user's own browser: see <see cref="WebPages.Store"/>.</para>
///
/// <para>It goes on running while its tab is not the one showing, so a tab come back to has the same
/// page, at the same place, and what was playing has not begun again.</para>
/// </summary>
public partial class WebPageView : UserControl
{
    public static readonly StyledProperty<string?> AddressProperty = AvaloniaProperty.Register<WebPageView, string?>(nameof(Address));

    /// <summary>Whether another address can be typed above the page.</summary>
    public static readonly StyledProperty<bool> TakesAddressProperty = AvaloniaProperty.Register<WebPageView, bool>(nameof(TakesAddress));

    private NativeWebView? _web;
    private Uri? _at;
    private IDisposable? _held;   // While off screen: without it the page would end when it leaves the window.

    public WebPageView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WebPages.Clearing -= OnClearing;
        WebPages.Clearing += OnClearing;
        // Once the page itself is back in a window, which is after this.
        OnUi.Post(() => { if (this.IsAttachedToVisualTree()) LetGo(); });
    }

    /// <summary>⚠️ Called before the page inside leaves, which is when it has to be held already.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_web is not null) _held ??= _web.BeginReparenting(false);
        else WebPages.Clearing -= OnClearing;
    }

    private void LetGo()
    {
        _held?.Dispose();
        _held = null;
    }

    private void OnClearing()
    {
        if (_web is null) return;
        Close();
        TroubleText.IsVisible = true;
    }

    /// <summary>The page to show. Null shows nothing, and lets the engine go.</summary>
    public string? Address { get => GetValue(AddressProperty); set => SetValue(AddressProperty, value); }

    public bool TakesAddress { get => GetValue(TakesAddressProperty); set => SetValue(TakesAddressProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AddressProperty) Open(WebPages.AddressOf(Address));
        if (change.Property != TakesAddressProperty) return;
        AddressText.IsVisible = !TakesAddress;
        AddressBox.IsVisible = BrowserButton.IsVisible = TakesAddress;
        ShowWhere(_at);
    }

    private void Open(Uri? page)
    {
        TroubleText.IsVisible = false;
        if (page is null) { Close(); return; }
        if (WebPages.AvailableOverride is not null) { ShowWhere(page); return; }
        if (_web is null)
        {
            _web = new NativeWebView();
            _web.EnvironmentRequested += OnEnvironment;
            _web.NavigationStarted    += OnStarted;
            _web.NavigationCompleted  += OnCompleted;
            _web.NewWindowRequested   += OnNewWindow;
            _web.ProcessTerminated    += OnTerminated;
            Host.Children.Add(_web);
        }
        ShowWhere(page);
        _web.Navigate(page);
    }

    private void Close()
    {
        if (_web is not { } web) return;
        _web = null;
        LetGo();
        if (!this.IsAttachedToVisualTree()) WebPages.Clearing -= OnClearing;
        web.EnvironmentRequested -= OnEnvironment;
        web.NavigationStarted    -= OnStarted;
        web.NavigationCompleted  -= OnCompleted;
        web.NewWindowRequested   -= OnNewWindow;
        web.ProcessTerminated    -= OnTerminated;
        Host.Children.Clear();
        ShowWhere(null);
    }

    private static void OnEnvironment(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        switch (e)
        {
            case WindowsWebView2EnvironmentRequestedEventArgs windows:
                WebPages.DeleteOldStores();
                windows.UserDataFolder = WebPages.StoreFolder;
                break;
            case AppleWKWebViewEnvironmentRequestedEventArgs apple:
                // A store of our own is macOS 14's; before it, the only one kept is not ours to clear.
                if (OperatingSystem.IsMacOSVersionAtLeast(14)) apple.DataStoreIdentifier = WebPages.Store;
                else apple.NonPersistentDataStore = true;
                break;
        }
    }

    /// <summary>A link to another site is followed without asking, as in any browser: this is ordinary browsing,
    /// and the line above the page says where it is. What is not a page on the web is not opened at all.</summary>
    private void OnStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        if (e.Request is not { } to || to.Scheme == "about") return;
        if (WebPages.AddressOf(to.AbsoluteUri) is null) { e.Cancel = true; return; }
        TroubleText.IsVisible = false;
        ShowWhere(to);
    }

    private void OnCompleted(object? sender, WebViewNavigationCompletedEventArgs e) => ShowWhere(_web?.Source ?? e.Request);

    /// <summary>What a page would open in a window of its own is shown here instead.</summary>
    private void OnNewWindow(object? sender, WebViewNewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (WebPages.AddressOf(e.Request?.AbsoluteUri) is { } to) _web?.Navigate(to);
    }

    private void OnTerminated(object? sender, WebViewProcessTerminatedEventArgs e)
    {
        Close();
        TroubleText.IsVisible = true;
    }

    private void ShowWhere(Uri? page)
    {
        _at = page;
        AddressText.Text = page?.AbsoluteUri ?? "";
        // Not from under somebody typing the next one.
        if (!AddressBox.IsKeyboardFocusWithin) AddressBox.Text = AddressText.Text;
        BrowserButton.IsEnabled = page is not null;
        BackButton.IsEnabled    = _web?.CanGoBack == true;
        ForwardButton.IsEnabled = _web?.CanGoForward == true;
    }

    /// <summary>What somebody types themself, they mean to visit: its site is not asked about again.</summary>
    private void OnAddressKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) AddressBox.Text = AddressText.Text;
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        var page = WebPages.FromTyped(AddressBox.Text);
        NoteText.IsVisible = page is null;
        if (page is null) return;
        WebPages.Allow(page);
        AddressBox.Text = page.AbsoluteUri;
        if (Address == page.AbsoluteUri) Open(page);   // Back to where it began.
        else SetCurrentValue(AddressProperty, page.AbsoluteUri);
    }

    private void OnBrowser(object? sender, RoutedEventArgs e)
    {
        if (_at is { } page) EntityNavigator.Instance.OpenUrl?.Invoke(page.AbsoluteUri);
    }

    private void OnBack(object? sender, RoutedEventArgs e) => _web?.GoBack();
    private void OnForward(object? sender, RoutedEventArgs e) => _web?.GoForward();

    private void OnReload(object? sender, RoutedEventArgs e)
    {
        if (_web is { } web) web.Refresh();
        else Open(WebPages.AddressOf(Address));   // It stopped: begun again.
    }
}
