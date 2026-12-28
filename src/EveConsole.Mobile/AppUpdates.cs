using System.Text.Json;
using System.Text.Json.Serialization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Mobile;

/// <summary>
/// Whether there is a newer version of this app. One installed from a file is told so by nobody else.
/// <para>⚠️ The one thing the app asks of anybody but its own PC: GitHub, once a day while it is looked at, and never with the switch off.
/// The PC could not say: it may be the older of the two.</para>
/// </summary>
public sealed class AppUpdates : Observable
{
    private const string Repo = "kernoeve/EveConsole", Package = "EveConsole-android.apk";
    private static readonly TimeSpan AskEvery = TimeSpan.FromDays(1), AfterFailing = TimeSpan.FromHours(1);

    private readonly PhoneViewModel _app;
    private DateTimeOffset _notBefore = DateTimeOffset.MinValue;
    private bool _isAsking;

    public AppUpdates(PhoneViewModel app)
    {
        _app     = app;
        Download = new(async () =>
        {
            if (Newer is { } version && !_app.Phone.OpenPage(PackageOf(version))) await _app.TellAsync(string.Format(MobileText.UpdateNoBrowser, PageOf(version)));
        });
        Later = new(() => Keep(_app.Store.Updates() with { Dismissed = Newer?.ToString() }));
    }

    /// <summary>This app's own.</summary>
    internal static Version Current { get; set; } = Whole(typeof(AppUpdates).Assembly.GetName().Version) ?? new(0, 0, 0);
    /// <summary>What GitHub says about the latest release.</summary>
    internal static Func<Task<string>> Ask { get; set; } = AskGitHubAsync;

    public Tap Download { get; }
    /// <summary>Off the Overview, until there is one newer still.</summary>
    public Tap Later    { get; }

    public bool IsOn
    {
        get => !_app.Store.Updates().IsOff;
        set
        {
            if (value == IsOn) return;
            Keep(_app.Store.Updates() with { IsOff = !value });
            if (value) _ = LookAsync();
        }
    }

    private Version? Newer => _app.Store.Updates() is { IsOff: false, Found: { } found } && Version.TryParse(found, out var version) && version > Current ? version : null;
    public bool IsOut   => Newer is not null;
    public bool IsNews  => Newer is { } version && _app.Store.Updates().Dismissed != version.ToString();
    public string Text  => string.Format(MobileText.UpdateOut, Newer);

    /// <summary>When it was last asked is kept: an app that is opened ten times a day does not ask ten times.</summary>
    public async Task LookAsync()
    {
        var was = _app.Store.Updates();
        var now = AppClock.UtcNow;
        // A clock that was put back does not silence it for longer than that.
        if (was.IsOff || _isAsking || now < _notBefore || (now - was.Asked)?.Duration() < AskEvery) return;
        _isAsking = true;
        try
        {
            var found = Read(await Task.Run(Ask));
            Keep(_app.Store.Updates() with { Asked = now, Found = found?.ToString() ?? was.Found });
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException) { _notBefore = now + AfterFailing; }   // no way there, or no answer of use: nobody is waiting for it
        finally { _isAsking = false; }
    }

    private void Keep(UpdateState state)
    {
        _app.Store.Keep(state);
        foreach (var name in new[] { nameof(IsOn), nameof(IsOut), nameof(IsNews), nameof(Text) }) Changed(name);
    }

    /// <summary>The release's version, or null for one without this app in it: a PC's update is no news here.</summary>
    internal static Version? Read(string json)
    {
        using var release = JsonDocument.Parse(json);
        if (release.RootElement is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String
            || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        var isIn = assets.EnumerateArray().Any(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() == Package);
        return isIn && Version.TryParse(tag.GetString()!.TrimStart('v'), out var version) ? Whole(version) : null;
    }

    private static Version? Whole(Version? v) => v is null ? null : new(v.Major, v.Minor, Math.Max(v.Build, 0));

    // ⚠️ Made here, of the version alone: no address is taken from what was answered.
    private static Uri PageOf(Version version)    => new($"https://github.com/{Repo}/releases/tag/v{version}");
    private static Uri PackageOf(Version version) => new($"https://github.com/{Repo}/releases/download/v{version}/{Package}");

    private static async Task<string> AskGitHubAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("EveConsole-phone");
        return await http.GetStringAsync(new Uri($"https://api.github.com/repos/{Repo}/releases/latest")).ConfigureAwait(false);
    }
}

/// <param name="Found">The newest version that was seen on GitHub, older than this app or not.</param>
/// <param name="Dismissed">The one its owner does not want to hear of on the Overview any more.</param>
public sealed record UpdateState(bool IsOff = false, DateTimeOffset? Asked = null, string? Found = null, string? Dismissed = null);

/// <summary>⚠️ Made at build time, as <see cref="Companion.CompanionJson"/> is.</summary>
[JsonSerializable(typeof(UpdateState))]
internal sealed partial class MobileJson : JsonSerializerContext;
