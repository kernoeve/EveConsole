using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using EveConsole.Services;

namespace EveConsole.Controls;

/// <summary>
/// A page of another site, in the system's own browser engine, with its address above it.
///
/// <para>⚠️ The page is a stranger's. It runs in the engine's own processes and is given nothing of
/// the app's: no script is run in it, no message from it is listened to, it can go only to web
/// addresses, and what it stores is forgotten when it closes.</para>
/// </summary>
public partial class WebPageView : UserControl
{
    public static readonly StyledProperty<string?> AddressProperty = AvaloniaProperty.Register<WebPageView, string?>(nameof(Address));

    private NativeWebView? _web;

    public WebPageView() => InitializeComponent();

    /// <summary>The page to show. Null shows nothing, and lets the engine go.</summary>
    public string? Address { get => GetValue(AddressProperty); set => SetValue(AddressProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AddressProperty) Open(WebPages.AddressOf(Address));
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
                windows.UserDataFolder         = Path.Combine(AppConfig.AppDataDir, "Web Pages");
                windows.IsInPrivateModeEnabled = true;
                break;
            case AppleWKWebViewEnvironmentRequestedEventArgs apple:
                apple.NonPersistentDataStore = true;
                break;
        }
    }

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
        AddressText.Text        = page?.AbsoluteUri ?? "";
        BackButton.IsEnabled    = _web?.CanGoBack == true;
        ForwardButton.IsEnabled = _web?.CanGoForward == true;
    }

    private void OnBack(object? sender, RoutedEventArgs e) => _web?.GoBack();
    private void OnForward(object? sender, RoutedEventArgs e) => _web?.GoForward();

    private void OnReload(object? sender, RoutedEventArgs e)
    {
        if (_web is { } web) web.Refresh();
        else Open(WebPages.AddressOf(Address));   // It stopped: begun again.
    }
}
