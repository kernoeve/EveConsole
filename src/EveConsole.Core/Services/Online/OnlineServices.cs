using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EveConsole.Auth;
using EveConsole.Data;
using EveConsole.Localization;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Online;

/// <summary>The character this database is signed in to the online services as.</summary>
public sealed record OnlineAccount(long CharacterId, string CharacterName);

/// <summary>What the service holds for the character, against its limits.</summary>
public sealed record OnlineUsage(long StoredBytes, long MaxStoredBytes, int UploadsToday, int MaxUploadsPerDay);

/// <summary>An upload's answer: a URL, or why not, in words fit to show.</summary>
public sealed record OnlineUpload(string? Id, string? Url, string? Error)
{
    public bool Ok => Url is not null;
}

/// <summary>A server that did not take a live connection.</summary>
public sealed class OnlineRefusedException(HttpStatusCode status, Exception inner) : Exception($"{(int)status}", inner)
{
    public HttpStatusCode Status => status;
}

/// <summary>A call's answer: what was asked for, or why not in words fit to show, and the service's code for it.</summary>
public sealed record OnlineAnswer<T>(T? Value, string? Error = null, string? Code = null) where T : class
{
    public bool Ok => Value is not null;
}

/// <summary>
/// The online services on one server, eveconsole.com's unless another is given: signing in, and
/// hosting images so a Slack webhook can show them. <see cref="CommunityService"/> has the comments
/// and shared documents, <see cref="OnlineServers"/> the servers the user added.
/// Optional, and nothing here is available until signed in.
///
/// <para>⚠️ The sign-in belongs to the database, not to the machine. Everyone attached to one
/// database is the same person on different devices, and a scheduled task may run on whichever of
/// them is up. So the key lives in AppPreferences, and is read from the database each time rather
/// than from the preferences' cache: that is filled once at startup, and a sign-in on another
/// client would not be seen until a restart.</para>
/// </summary>
public class OnlineServices(
    IHttpClientFactory              httpFactory,
    IDbContextFactory<AppDbContext> dbFactory,
    AppPreferencesService           prefs,
    OnlineSignInService             signIn,
    AppErrorLogger                  errors,
    OnlineServer?                   server = null)
{
    public OnlineServer Server { get; } = server ?? OnlineServer.EveConsole;

    // A sign-in for each server, under its address. eveconsole.com's has none, as it had before there were others.
    private string KeyPref       => "online.key" + Of;
    private string CharacterPref => "online.character_id" + Of;
    private string NamePref      => "online.character_name" + Of;
    private string Of            => Server.IsEveConsole ? "" : "@" + Server.Address;
    private const string DeclinedPref = "online.declined";

    public const string ClientName = "online-services";

    /// <summary>The client for a server the user added. ⚠️ It follows no redirects: a key goes to the address it is for and nowhere else.</summary>
    public const string ServerClientName = "online-server";
    public const string TermsUrl   = "https://eveconsole.com/services/terms";

    /// <summary>Raised after signing in or out here, so what is on screen can follow.</summary>
    public event Action? AccountChanged;

    // ── Who is signed in ─────────────────────────────────────────────────────

    private async Task<(OnlineAccount? Account, string? Key)> ReadAsync(CancellationToken ct)
    {
        string[] keys = [KeyPref, CharacterPref, NamePref];
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.AppPreferences.AsNoTracking()
            .Where(p => keys.Contains(p.Key))
            .ToDictionaryAsync(p => p.Key, p => p.Value, ct);

        if (!rows.TryGetValue(KeyPref, out var key) || key.Length == 0) return (null, null);

        _ = long.TryParse(rows.GetValueOrDefault(CharacterPref), out var id);   // 0 when none is stored.
        return (new OnlineAccount(id, rows.GetValueOrDefault(NamePref) ?? ""), key);
    }

    /// <summary>The account, or null when this database has not signed in.</summary>
    public async Task<OnlineAccount?> AccountAsync(CancellationToken ct = default) => (await ReadAsync(ct)).Account;

    private async Task ForgetAsync()
    {
        await prefs.SetAsync(KeyPref, null);
        await prefs.SetAsync(CharacterPref, null);
        await prefs.SetAsync(NamePref, null);
        AccountChanged?.Invoke();
    }

    // ── Offering it ──────────────────────────────────────────────────────────

    /// <summary>
    /// Whether to ask if the user would like these services: not signed in, and not yet said no.
    ///
    /// <para>⚠️ The answer belongs to the database, as the sign-in does, and is read from it: a no on
    /// one device is a no on them all.</para>
    /// </summary>
    public async Task<bool> ShouldOfferAsync(CancellationToken ct = default)
    {
        var key = KeyPref;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return !await db.AppPreferences.AnyAsync(p =>
            (p.Key == key && p.Value != "") || (p.Key == DeclinedPref && p.Value == "true"), ct);
    }

    /// <summary>The user said no, and is not asked again. Settings still has it.</summary>
    public Task DeclineAsync() => prefs.SetAsync(DeclinedPref, "true");

    // ── Signing in and out ───────────────────────────────────────────────────

    /// <summary>The browser sign-in, start to finish. Throws only when cancelled.</summary>
    public async Task<OnlineSignInOutcome> SignInAsync(CancellationToken ct)
    {
        try
        {
            return await signIn.SignInAsync(Server.ClientId, ExchangeAsync, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errors.Log(nameof(OnlineServices), "sign-in", ex);
            return new OnlineSignInOutcome(false, string.Format(SettingsText.OnlineSignInFailedWith, ex.Message));
        }
    }

    /// <summary>The EVE token for the service's key. The token goes no further than this call.</summary>
    private async Task<OnlineSignInOutcome> ExchangeAsync(string accessToken, CancellationToken ct)
    {
        using var http = Client();
        using var content = new StringContent(
            JsonSerializer.Serialize(new { accessToken }), Encoding.UTF8, "application/json");

        using var res = await http.PostAsync("v1/auth/eve", content, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) return new OnlineSignInOutcome(false, ErrorText(body, res.StatusCode));

        var answer = JsonSerializer.Deserialize<SignInAnswer>(body, Json);
        if (answer?.Key is not { Length: > 0 } key || answer.Character is null)
            return new OnlineSignInOutcome(false, SettingsText.OnlineErrUnreachable);

        await prefs.SetAsync(KeyPref, key);
        await prefs.SetAsync(CharacterPref, answer.Character.Id.ToString());
        await prefs.SetAsync(NamePref, answer.Character.Name);
        AccountChanged?.Invoke();

        return new OnlineSignInOutcome(true, string.Format(SettingsText.OnlinePageSignedInBody, answer.Character.Name));
    }

    /// <summary>
    /// Ends the key on the service and forgets it here.
    ///
    /// <para>⚠️ Forgotten here whatever the service says. Someone signing out with the network
    /// down should still end up signed out; the key is then simply never used again.</para>
    /// </summary>
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        var (_, key) = await ReadAsync(ct);
        if (key is not null)
        {
            try
            {
                using var http = Authorised(key);
                using var res = await http.PostAsync("v1/auth/sign-out", null, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Log(nameof(OnlineServices), "sign-out", ex);
            }
        }
        await ForgetAsync();

        // Having had it and left it is an answer too.
        if (Server.IsEveConsole) await DeclineAsync();
    }

    // ── Usage ────────────────────────────────────────────────────────────────

    /// <summary>
    /// The account's usage and limits, or null when they could not be read.
    ///
    /// <para>A key the service no longer knows is forgotten here: signed out elsewhere, or banned.
    /// The reader sees "not signed in", which is the truth, rather than a post failing later.</para>
    /// </summary>
    public async Task<OnlineUsage?> UsageAsync(CancellationToken ct = default)
    {
        var (_, key) = await ReadAsync(ct);
        if (key is null) return null;

        try
        {
            using var http = Authorised(key);
            using var res = await http.GetAsync("v1/me", ct);
            if (res.StatusCode == HttpStatusCode.Unauthorized) { await ForgetAsync(key); return null; }
            if (!res.IsSuccessStatusCode) return null;

            var me = JsonSerializer.Deserialize<MeAnswer>(await res.Content.ReadAsStringAsync(ct), Json);
            return me?.Usage is null || me.Limits is null ? null : new OnlineUsage(
                me.Usage.StoredBytes, me.Limits.MaxStoredBytes, me.Usage.UploadsToday, me.Limits.MaxUploadsPerDay);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Log(nameof(OnlineServices), "usage", ex);
            return null;
        }
    }

    /// <summary>Whether the signed-in character runs this server.</summary>
    public async Task<bool> IsAdminAsync(CancellationToken ct = default) =>
        (await CallAsync<MeAnswer>(HttpMethod.Get, "v1/me", quiet: true, ct: ct)).Value is { Admin: true };

    // ── Any other call ───────────────────────────────────────────────────────

    /// <summary>
    /// One call as the signed-in character, its answer read from JSON. Never throws for a refusal or
    /// an outage: the answer says what went wrong, in words fit to show.
    /// </summary>
    /// <param name="quiet">Leaves a call that got no answer out of the error log.</param>
    internal Task<OnlineAnswer<T>> CallAsync<T>(
        HttpMethod method, string path, object? send = null, bool quiet = false, CancellationToken ct = default) where T : class =>
        SendAsync<T>(method, path,
            () => send is null ? null : new StringContent(JsonSerializer.Serialize(send, send.GetType(), Json), Encoding.UTF8, "application/json"), quiet, ct);

    /// <summary>The same with a file as what is sent.</summary>
    internal Task<OnlineAnswer<T>> UploadAsync<T>(string path, byte[] file, string type, CancellationToken ct = default) where T : class =>
        SendAsync<T>(HttpMethod.Post, path, () =>
        {
            var content = new ByteArrayContent(file);
            content.Headers.ContentType = new MediaTypeHeaderValue(type);
            return content;
        }, quiet: false, ct);

    private async Task<OnlineAnswer<T>> SendAsync<T>(
        HttpMethod method, string path, Func<HttpContent?> send, bool quiet, CancellationToken ct) where T : class
    {
        try
        {
            var (_, key) = await ReadAsync(ct);
            if (key is null) return new OnlineAnswer<T>(null, SettingsText.OnlineErrNotSignedIn, NotSignedIn);

            using var http    = Authorised(key);
            using var request = new HttpRequestMessage(method, path) { Content = send() };

            using var res = await http.SendAsync(request, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (res.IsSuccessStatusCode)
                return JsonSerializer.Deserialize<T>(body, Json) is { } value
                    ? new OnlineAnswer<T>(value)
                    : new OnlineAnswer<T>(null, SettingsText.OnlineErrUnreachable);

            if (res.StatusCode == HttpStatusCode.Unauthorized) await ForgetAsync(key);
            return new OnlineAnswer<T>(null, ErrorText(body, res.StatusCode), CodeOf(body));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            if (!quiet) errors.Log(nameof(OnlineServices), $"{method} {path.Split('?')[0]}", ex);
            return new OnlineAnswer<T>(null, SettingsText.OnlineErrUnreachable);
        }
    }

    /// <summary>A file only the signed-in character may see, or null when there is none to be had. Never throws for an outage.</summary>
    internal async Task<byte[]?> DownloadAsync(string path, long most, CancellationToken ct = default)
    {
        try
        {
            var (_, key) = await ReadAsync(ct);
            if (key is null) return null;
            using var http = Authorised(key);
            http.MaxResponseContentBufferSize = most;
            using var res = await http.GetAsync(path, ct);
            return res.IsSuccessStatusCode ? await res.Content.ReadAsByteArrayAsync(ct) : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            errors.Log(nameof(OnlineServices), $"GET {path}", ex);
            return null;
        }
    }

    /// <summary>
    /// Opens a live connection as the signed-in character, or null when nobody is signed in.
    ///
    /// <para>⚠️ The key goes in a header, as with every call, never in the address: addresses are what
    /// gets written down on the way.</para>
    /// </summary>
    internal async Task<System.Net.WebSockets.WebSocket?> ConnectAsync(string path, CancellationToken ct)
    {
        var (_, key) = await ReadAsync(ct);
        if (key is null) return null;
        var address = new UriBuilder(new Uri(new Uri(Server.Address), path));
        address.Scheme = address.Scheme == Uri.UriSchemeHttp ? Uri.UriSchemeWs : Uri.UriSchemeWss;
        return await Connector(address.Uri, key, ct);
    }

    /// <summary>The same with more said than who it is.</summary>
    /// <exception cref="OnlineRefusedException">The server answered, and it was no.</exception>
    public async Task<System.Net.WebSockets.WebSocket?> ConnectAsync(string path, IReadOnlyDictionary<string, string> said, CancellationToken ct)
    {
        var (_, key) = await ReadAsync(ct);
        if (key is null) return null;
        var address = new UriBuilder(new Uri(new Uri(Server.Address), path));
        address.Scheme = address.Scheme == Uri.UriSchemeHttp ? Uri.UriSchemeWs : Uri.UriSchemeWss;
        var socket = new System.Net.WebSockets.ClientWebSocket();
        try
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + key);
            socket.Options.SetRequestHeader("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
            foreach (var (name, value) in said) socket.Options.SetRequestHeader(name, value);
            socket.Options.CollectHttpResponseDetails = true;
            // ⚠️ A home router forgets a connection nothing goes over, and neither end is told.
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(40);
            socket.Options.KeepAliveTimeout  = TimeSpan.FromSeconds(20);
            await socket.ConnectAsync(address.Uri, ct);
            return socket;
        }
        catch (System.Net.WebSockets.WebSocketException ex) when ((int)socket.HttpStatusCode >= 400)
        {
            var status = socket.HttpStatusCode;
            socket.Dispose();
            if (status == HttpStatusCode.Unauthorized) await ForgetAsync(key);
            throw new OnlineRefusedException(status, ex);
        }
        catch { socket.Dispose(); throw; }
    }

    /// <summary>Makes the live connection. A check puts its own server here.</summary>
    internal static Func<Uri, string, CancellationToken, Task<System.Net.WebSockets.WebSocket>> Connector { get; set; } = async (address, key, ct) =>
    {
        var socket = new System.Net.WebSockets.ClientWebSocket();
        try
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + key);
            socket.Options.SetRequestHeader("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
            await socket.ConnectAsync(address, ct);
            return socket;
        }
        catch { socket.Dispose(); throw; }
    };

    /// <summary>
    /// Forgets a key the service refused.
    ///
    /// <para>⚠️ Only while it is still the one stored. Another client on this database may have signed
    /// in again since the call went out, and that sign-in is good.</para>
    /// </summary>
    private async Task ForgetAsync(string refused)
    {
        if ((await ReadAsync(CancellationToken.None)).Key == refused) await ForgetAsync();
    }

    // ── Images ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Uploads an image and answers with its public URL.
    ///
    /// <para>Kept for the service's longest time, 12 months. Never throws for a refusal or an
    /// outage: a scheduled post reports it in its result, beside whatever did get through.</para>
    /// </summary>
    public async Task<OnlineUpload> UploadImageAsync(byte[] png, CancellationToken ct = default)
    {
        var (_, key) = await ReadAsync(ct);
        if (key is null) return new OnlineUpload(null, null, SettingsText.OnlineErrNotSignedIn);

        try
        {
            using var http = Authorised(key);
            using var content = new ByteArrayContent(png);
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");

            using var res = await http.PostAsync("v1/images", content, ct);
            var body = await res.Content.ReadAsStringAsync(ct);

            if (!res.IsSuccessStatusCode)
            {
                var error = ErrorText(body, res.StatusCode);
                errors.Log(nameof(OnlineServices), "image upload", error); // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                return new OnlineUpload(null, null, error);
            }

            var image = JsonSerializer.Deserialize<ImageAnswer>(body, Json);
            return image?.Url is { Length: > 0 } url
                ? new OnlineUpload(image.Id, url, null)
                : new OnlineUpload(null, null, SettingsText.OnlineErrUnreachable);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Log(nameof(OnlineServices), "image upload", ex);
            return new OnlineUpload(null, null, SettingsText.OnlineErrUnreachable);
        }
    }

    /// <summary>Removes an image that was uploaded and then could not be posted, so a failed post
    /// does not hold storage for a year. Best effort: it expires anyway.</summary>
    public async Task DeleteImageAsync(string id, CancellationToken ct = default)
    {
        var (_, key) = await ReadAsync(ct);
        if (key is null) return;

        try
        {
            using var http = Authorised(key);
            using var content = new StringContent(
                JsonSerializer.Serialize(new { ids = new[] { id } }), Encoding.UTF8, "application/json");
            using var res = await http.PostAsync("v1/images/delete", content, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Log(nameof(OnlineServices), "image delete", ex);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private HttpClient Client()
    {
        if (Server.IsEveConsole) return httpFactory.CreateClient(ClientName);
        var http = httpFactory.CreateClient(ServerClientName);
        http.BaseAddress = new Uri(Server.Address);
        return http;
    }

    private HttpClient Authorised(string key)
    {
        var http = Client();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return http;
    }

    /// <summary>The service's refusal in the interface language, by its code: the site's own message
    /// is English, and only shown for a code this build does not know.</summary>
    private static string ErrorText(string body, HttpStatusCode status)
    {
        var error   = ReadError(body);
        var message = error?.Message;
        return error?.Error switch
        {
            "not_signed_in"   => SettingsText.OnlineErrNotSignedIn,
            "banned"          => SettingsText.OnlineErrBanned,
            "not_member"      => CommunityText.ErrNotMember,
            "folder_closed"   => CommunityText.ErrFolderClosed,
            "bad_folder"      => CommunityText.ErrBadFolder,
            "bad_address"     => CommunityText.ErrBadAddress,
            "not_admin"       => CommunityText.ErrNotAdmin,
            "not_empty"       => CommunityText.ErrNotEmpty,
            "in_use"          => CommunityText.ErrInUse,
            "too_many"        => CommunityText.ErrTooMany,
            "storage_limit"   => SettingsText.OnlineErrStorageFull,
            "daily_limit"     => SettingsText.OnlineErrDailyLimit,
            "not_found"       => CommunityText.ErrNotThere,
            "changed"         => CommunityText.ErrChanged,
            "empty"           => CommunityText.ErrEmpty,
            "no_title"        => CommunityText.ErrNoTitle,
            "too_long"        => CommunityText.ErrTooLong,
            "too_many_links"  => CommunityText.ErrTooManyLinks,
            "bad_tags"        => CommunityText.ErrTags,
            "outside_picture" => CommunityText.ErrOutsidePicture,
            "not_a_fit"       => CommunityText.ErrNotAFit,
            "chat_off"        => EveChatText.ErrOff,
            "directs_off"     => EveChatText.ErrDirectsOff,
            "blocked"         => EveChatText.ErrBlocked,
            "you_blocked"     => EveChatText.ErrYouBlocked,
            "muted"           => EveChatText.ErrMuted,
            "read_only"       => EveChatText.ErrReadOnly,
            "not_moderator"   => EveChatText.ErrNotModerator,
            "bad_image"       => EveChatText.ErrBadImage,
            "not_an_image"    => EveChatText.ErrNotAnImage,
            "too_fast"        => EveChatText.ErrTooFast,
            "slow_mode"       => EveChatText.ErrSlowMode,
            "bad_reaction"    => EveChatText.ErrBadReaction,
            "too_many_reactions" => EveChatText.ErrTooManyReactions,
            "own_content"     => EveChatText.ErrOwnContent,
            "image_too_large" => SettingsText.OnlineErrTooLarge,
            "eve_unavailable" => SettingsText.OnlineErrEveUnavailable,
            _ => message is { Length: > 0 } ? message : string.Format(SettingsText.OnlineErrStatus, (int)status),
        };
    }

    private static ErrorAnswer? ReadError(string body)
    {
        try { return JsonSerializer.Deserialize<ErrorAnswer>(body, Json); }
        catch (JsonException) { return null; }   // A page from something in between, not the service.
    }

    private static string? CodeOf(string body) => ReadError(body)?.Error;

    /// <summary>The code of an answer that needs a sign-in first.</summary>
    public const string NotSignedIn = "not_signed_in";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record SignInAnswer(string? Key, CharacterAnswer? Character);
    private sealed record CharacterAnswer(long Id, string Name);
    private sealed record MeAnswer(UsageAnswer? Usage, LimitsAnswer? Limits, bool Admin = false);
    private sealed record UsageAnswer(long StoredBytes, int UploadsToday);
    private sealed record LimitsAnswer(long MaxStoredBytes, int MaxUploadsPerDay);
    private sealed record ImageAnswer(string? Id, string? Url);
    private sealed record ErrorAnswer(string? Error, string? Message);
}
