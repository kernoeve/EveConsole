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

    /// <summary>An address as somebody types one: "example.com/page" is that page, over https. Null when it is none.</summary>
    public static Uri? FromTyped(string? typed)
    {
        var text = typed?.Trim() ?? "";
        if (text.Length == 0 || text.Any(char.IsWhiteSpace)) return null;
        var page = AddressOf(text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text);
        // ⚠️ None that carries a sign-in: what looks like the site in "https://site@elsewhere" is not where it goes.
        return page is { UserInfo.Length: 0 } && (page.IdnHost.Contains('.') || page.IsLoopback) ? page : null;
    }

    public static bool IsAllowed(Uri address) => Sites().Contains(address.IdnHost);

    public static void Allow(Uri address) => UiState.Set(UiState.PageSites, string.Join(' ', Sites().Append(address.IdnHost).Distinct()));

    // ── What pages keep ──────────────────────────────────────────────────────

    private static string StoresFolder => Path.Combine(AppConfig.AppDataDir, "Web Pages");

    /// <summary>
    /// Which store pages keep their sign-ins and settings in: this computer's, and nothing to do with
    /// the user's own browser. A new one is begun when they are cleared, since the engine may not have
    /// let go of the old one yet.
    /// </summary>
    public static Guid Store
    {
        get
        {
            if (Guid.TryParse(UiState.Get(UiState.PageStore), out var kept)) return kept;
            var made = Guid.NewGuid();
            UiState.Set(UiState.PageStore, made.ToString());
            return made;
        }
    }

    /// <summary>The store's folder, for an engine that is told where to write.</summary>
    public static string StoreFolder => Path.Combine(StoresFolder, Store.ToString("N"));

    /// <summary>Every page showing is to be closed: what it keeps is being cleared.</summary>
    public static event Action? Clearing;

    /// <summary>Signs out of every site shown in the app, forgets what they kept, and asks again before showing each.</summary>
    public static async Task ClearAsync()
    {
        Clearing?.Invoke();
        UiState.Set(UiState.PageSites, null);
        UiState.Set(UiState.PageStore, Guid.NewGuid().ToString());
        // The engine's processes end a moment after the last page does, and hold their files until then.
        for (var tries = 0; tries < 10 && !await Task.Run(DeleteOldStores); tries++) await Task.Delay(500);
    }

    /// <summary>Deletes the stores no longer used. False while one is still held; the next page shown tries again.</summary>
    public static bool DeleteOldStores()
    {
        if (!Directory.Exists(StoresFolder)) return true;
        var gone = true;
        foreach (var folder in Directory.GetDirectories(StoresFolder).Where(f => !string.Equals(f, StoreFolder, StringComparison.OrdinalIgnoreCase)))
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { gone = false; }
        }
        return gone;
    }

    private static string[] Sites() => (UiState.Get(UiState.PageSites) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
