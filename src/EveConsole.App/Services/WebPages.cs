using Avalonia.Platform;

namespace EveConsole.Services;

/// <summary>
/// Pages of other sites shown inside the app, and which sites the user lets it show.
///
/// <para>⚠️ An address among the articles was put there by somebody else, and opening it tells that
/// site who is reading: their network address, when, and which page. So a site is asked for nothing
/// until the user has said once that its pages may be shown. That is kept on this computer.</para>
/// </summary>
public static class WebPages
{
    private static readonly Lazy<bool> Installed = new(FindEngine);

    /// <summary>Whether this computer has a browser engine to show one with. Without it a page opens in the user's browser.</summary>
    public static bool IsAvailable => AvailableOverride ?? Installed.Value;

    /// <summary>Test seam: a computer with an engine, or without one. While it is set no engine is started.</summary>
    public static bool? AvailableOverride { get; set; }

    private static bool FindEngine()
    {
        // Not on Linux: which engine is there, and whether it can sit inside a window, differs by desktop.
        WebViewAdapterType? type = OperatingSystem.IsWindows() ? WebViewAdapterType.WebView2 : OperatingSystem.IsMacOS() ? WebViewAdapterType.WkWebView : null;
        if (type is not { } wanted) return false;
        try { return WebViewAdapterInfo.GetAdapterInfo(wanted) is { IsSupported: true, IsInstalled: true }; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException or TypeInitializationException)
        {
            return false;   // An old or a broken engine: as good as none.
        }
    }

    /// <summary>The address, when it is one of a page on the web.</summary>
    public static Uri? AddressOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;

    public static bool IsAllowed(Uri address) => Sites().Contains(address.IdnHost);

    public static void Allow(Uri address) => UiState.Set(UiState.PageSites, string.Join(' ', Sites().Append(address.IdnHost).Distinct()));

    private static string[] Sites() => (UiState.Get(UiState.PageSites) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
