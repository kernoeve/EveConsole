using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EveConsole.Auth;
using EveConsole.Localization;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

public record SlackAuthResult(bool Ok, string? User, string? Team, string? Error, string? UserId = null);

// Ts is the posted message's id — persist it (with Channel) to thread replies under it later.
public record SlackPostResult(bool Ok, string? Channel, string? Ts, string? Error);

public class SlackChannel
{
    public string Id        { get; init; } = "";
    public string Name      { get; init; } = "";
    public bool   IsPrivate { get; init; }
    // Your own DM-with-yourself — Slack's "note to self" conversation. Other people's DMs aren't
    // surfaced (conversations.list gives no name for them without the users:read scope).
    public bool   IsSelfDm  { get; init; }
    public override string ToString() => IsSelfDm ? $"📝 {Name}" : IsPrivate ? $"🔒 {Name}" : $"# {Name}";
}
/// <summary>
/// Somewhere a post can go: a workspace channel, or one of the named webhooks.
///
/// <para>⚠️ One list, one field. A channel picker beside a webhook box made the reader work out
/// which of the two won — and the answer, that a webhook silently overrode the channel, was
/// written in help text rather than shown. Choosing one thing from one list cannot be ambiguous.</para>
/// </summary>
/// <param name="CanMention">The webhook has the user's own ID, so a post there can mention them.</param>
public sealed record SlackDestination(string Kind, string Id, string Label, string Url = "", bool CanMention = false)
{
    public const string KindChannel = "chan";
    public const string KindWebhook = "hook";

    /// <summary>A Discord webhook, in the Scheduler's one list of places a task can post.
    /// ⚠️ Its own kind, never <see cref="KindWebhook"/>: a Slack webhook cannot carry a chart and
    /// a Discord one can, and the id is a row in a different table.</summary>
    public const string KindDiscord = "discord";

    /// <summary>A SLACK webhook. A Discord webhook is <see cref="IsDiscord"/>, and is not this.</summary>
    public bool IsWebhook => Kind == KindWebhook;
    public bool IsDiscord => Kind == KindDiscord;
    public bool IsNtfy    => Kind == AlarmDestination.KindNtfy;

    /// <summary>It shows a picture only by its address, so its pictures go through the online services.</summary>
    public bool NeedsHostedPictures => IsWebhook || IsNtfy;

    /// <summary>What the dropdown shows. Webhooks are prefixed so one is never read as a channel
    /// of the same name — they land in different workspaces and behave differently.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// Posts to Slack on the capsuleer's behalf using a user token (xoxp-), so messages appear as
/// them rather than as an app. The token is created by the user in their own workspace
/// (api.slack.com/apps → User Token Scopes → Install), so no client secret ships with EVE Console.
/// Slack returns HTTP 200 even for failures, with {"ok":false,"error":"..."} — always check "ok".
/// </summary>

public partial class SlackService
{
    public const string TokenKey    = "slack.user_token";
    private const string RefreshKey = "slack.refresh_token";
    private const string ExpiresKey = "slack.token_expires_at";
    private const string TeamKey    = "slack.team_name";
    private const string SelfIdKey  = "slack.self_user_id";

    // Areas of the app that post to Slack; each maps to its own configured channel.
    public const string AreaCorpTop10   = "corp_top10";
    public const string AreaCorpMonthly = "corp_monthly";
    public const string AreaSalePosting = "sale_posting";

    private static string ChanIdKey(string area)   => $"slack.channel.{area}.id";
    private static string ChanNameKey(string area) => $"slack.channel.{area}.name";
    private static string LastPostKey(string area) => $"slack.lastpost.{area}";
    private static string WebhookKey(string area)  => $"slack.webhook.{area}";

    /// <summary>
    /// The incoming-webhook URL for an area, or empty when this area posts as the user.
    ///
    /// <para>⚠️ A webhook is bound to ONE channel by whoever created it — the URL carries the
    /// destination, so nothing here chooses where it lands. That is the point of it: an alliance
    /// workspace will hand out a webhook where it would never hand out a user token.</para>
    /// </summary>
    // — Named webhooks ———————————————————————————————————————

    /// <summary>Every webhook the user has named, in the order they will appear in a dropdown.</summary>
    public async Task<List<Models.SlackWebhook>> WebhooksAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
            .ToListAsync(db.SlackWebhooks.OrderBy(w => w.Name), ct);
    }

    public async Task<Models.SlackWebhook> AddWebhookAsync(string name, string url, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var row = new Models.SlackWebhook { Name = (name ?? "").Trim(), Url = (url ?? "").Trim() };
        db.SlackWebhooks.Add(row);
        await db.SaveChangesAsync(ct);
        DataChanges.Announce(DataArea.AlarmDestinations);
        return row;
    }

    public async Task<Models.SlackWebhook?> FindWebhookAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.SlackWebhooks.FindAsync([id], ct);
    }

    /// <summary>A member's id as Slack writes one, for a mention.</summary>
    public static bool IsMemberId(string id) => MemberIdPattern.IsMatch(id);

    [System.Text.RegularExpressions.GeneratedRegex("^[UW][A-Z0-9]{6,20}$")]
    private static partial System.Text.RegularExpressions.Regex MemberIdPattern { get; }

    /// <summary>Whom an alarm, or a scheduled post that asks for it, mentions through a webhook; empty for nobody.</summary>
    public async Task SetMentionAsync(int id, string memberId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await db.SlackWebhooks.Where(w => w.Id == id).ExecuteUpdateAsync(s => s.SetProperty(w => w.MentionId, memberId), ct);
        DataChanges.Announce(DataArea.AlarmDestinations);
    }

    public async Task RemoveWebhookAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var row = await db.SlackWebhooks.FindAsync([id], ct);
        if (row is null) return;
        db.SlackWebhooks.Remove(row);
        await db.SaveChangesAsync(ct);
        DataChanges.Announce(DataArea.AlarmDestinations);
    }

    private static string WebhookIdKey(string area) => $"slack.webhook_id.{area}";

    /// <summary>
    /// Which named webhook an area posts through, if any.
    ///
    /// <para>⚠️ The ID, not the URL. Two webhooks can legitimately carry the same URL — the same
    /// hook named twice, or one copied while being renamed — and a URL cannot tell them apart.
    /// Keying on it made the picker show whichever row happened to be first and made "is this in
    /// use" answer yes for every row sharing the string.</para>
    /// </summary>
    public int? WebhookId(string area)
        => int.TryParse(_prefs.Get(WebhookIdKey(area)), out var id) && id > 0 ? id : null;

    public Task SetWebhookIdAsync(string area, int? id)
        => _prefs.SetAsync(WebhookIdKey(area), id?.ToString());

    // Webhook URLs by id. Read on every post, so it is cached; the settings screen drops it
    // whenever the list changes.
    private Dictionary<int, string>? _hookUrls;

    public void InvalidateWebhooks() => _hookUrls = null;

    private Dictionary<int, string> HookUrls()
    {
        if (_hookUrls is not null) return _hookUrls;
        using var db = _dbFactory.CreateDbContext();
        return _hookUrls = db.SlackWebhooks.ToDictionary(w => w.Id, w => w.Url);
    }

    /// <summary>
    /// Where this area's webhook posts, or empty when it does not use one.
    ///
    /// <para>Falls back to a URL stored directly against the area. That is how it worked before
    /// webhooks were named, and a configuration written then still posts where it did.</para>
    /// </summary>
    public string WebhookUrl(string area)
    {
        if (WebhookId(area) is int id && HookUrls().TryGetValue(id, out var url))
            return url.Trim();

        return (_prefs.Get(WebhookKey(area)) ?? "").Trim();
    }

    public Task SetWebhookUrlAsync(string area, string? url) =>
        _prefs.SetAsync(WebhookKey(area), (url ?? "").Trim());

    /// <summary>Whether this area posts through a webhook rather than as the connected user.</summary>
    public bool UsesWebhook(string area) => WebhookUrl(area).Length > 0;

    private readonly IHttpClientFactory     _httpFactory;
    private readonly AppPreferencesService  _prefs;
    private readonly AppErrorLogger         _errors;
    private readonly SlackAuthService       _auth;

    private readonly Microsoft.EntityFrameworkCore.IDbContextFactory<Data.AppDbContext> _dbFactory;

    public SlackService(IHttpClientFactory httpFactory, AppPreferencesService prefs,
                        AppErrorLogger errors, SlackAuthService auth,
                        Microsoft.EntityFrameworkCore.IDbContextFactory<Data.AppDbContext> dbFactory)
    {
        _httpFactory = httpFactory;
        _prefs       = prefs;
        _errors      = errors;
        _auth        = auth;
        _dbFactory   = dbFactory;
    }

    public string? Token       => _prefs.Get(TokenKey);
    public bool    HasToken    => !string.IsNullOrWhiteSpace(Token);
    public string? TeamName    => _prefs.Get(TeamKey);
    public string? SelfUserId  => _prefs.Get(SelfIdKey);
    public string? ChannelId(string area)   => _prefs.Get(ChanIdKey(area));
    public string? ChannelName(string area) => _prefs.Get(ChanNameKey(area));

    /// <summary>True when both a token and a channel for this area are set.</summary>
    /// <summary>
    /// Whether this area can post at all — as the connected user, or through a webhook.
    ///
    /// <para>⚠️ Either route counts. This gates the Post buttons, and while it asked only about a
    /// token a webhook-only setup could be configured, tested successfully, and still have no
    /// button to press — the one workspace a webhook exists to reach was the one the app would
    /// not offer to post to.</para>
    /// </summary>
    public bool IsConfigured(string area)
        => UsesWebhook(area)
        || (HasToken && !string.IsNullOrWhiteSpace(ChannelId(area)));

    public Task SetTokenAsync(string? token)
        => _prefs.SetAsync(TokenKey, string.IsNullOrWhiteSpace(token) ? null : token.Trim());

    /// <summary>When this area last posted successfully — used to warn about accidental reposts.</summary>
    public DateTimeOffset? LastPostAt(string area)
        => DateTimeOffset.TryParse(_prefs.Get(LastPostKey(area)), out var t) ? t : null;

    public Task SetLastPostAsync(string area, DateTimeOffset when)
        => _prefs.SetAsync(LastPostKey(area), when.ToString("o"));

    /// <summary>Runs the PKCE browser flow and stores the resulting user token.</summary>
    public async Task<SlackAuthResult> ConnectAsync(CancellationToken ct = default)
    {
        try
        {
            var tokens = await _auth.LoginAsync(ct);
            await StoreAsync(tokens);
            // auth.test confirms the token works and gives us the display name to show.
            return await TestAuthAsync(ct: ct);
        }
        catch (OperationCanceledException) { return new SlackAuthResult(false, null, null, SettingsText.OperationCancelled); }
        catch (Exception ex)
        {
            _errors.Log("SlackService", "Connect", ex);
            return new SlackAuthResult(false, null, null, ex.Message);
        }
    }

    /// <summary>Clears the stored token and its refresh state.</summary>
    public async Task DisconnectAsync()
    {
        await _prefs.SetAsync(TokenKey,   null);
        await _prefs.SetAsync(RefreshKey, null);
        await _prefs.SetAsync(ExpiresKey, null);
        await _prefs.SetAsync(TeamKey,    null);
        await _prefs.SetAsync(SelfIdKey,  null);
    }

    private async Task StoreAsync(SlackTokenSet t)
    {
        await _prefs.SetAsync(TokenKey,   t.AccessToken);
        await _prefs.SetAsync(RefreshKey, t.RefreshToken);
        await _prefs.SetAsync(ExpiresKey, t.ExpiresAt?.ToString("o"));
        if (t.TeamName is not null) await _prefs.SetAsync(TeamKey, t.TeamName);
    }

    /// <summary>
    /// Renews the token when it's rotating and close to expiry. Non-rotating tokens (the usual
    /// case for a loopback redirect) have no refresh token and are left alone.
    /// </summary>
    private async Task EnsureFreshTokenAsync(CancellationToken ct)
    {
        var refresh = _prefs.Get(RefreshKey);
        if (string.IsNullOrEmpty(refresh)) return;
        if (!DateTimeOffset.TryParse(_prefs.Get(ExpiresKey), out var expiresAt)) return;
        if (AppClock.UtcNow < expiresAt.AddMinutes(-5)) return;

        try { await StoreAsync(await _auth.RefreshAsync(refresh, ct)); }
        catch (Exception ex) { _errors.Log("SlackService", "RefreshToken", ex); }
    }

    public async Task SetChannelAsync(string area, SlackChannel? channel)
    {
        await _prefs.SetAsync(ChanIdKey(area),   channel?.Id);
        await _prefs.SetAsync(ChanNameKey(area), channel?.Name);
    }

    // ── API ──────────────────────────────────────────────────────────────────

    /// <summary>Validates a token and returns who it posts as. Pass a token to test before saving.</summary>
    public async Task<SlackAuthResult> TestAuthAsync(string? token = null, CancellationToken ct = default)
    {
        try
        {
            if (token is null) await EnsureFreshTokenAsync(ct);
            using var client = Client(token);
            using var res    = await client.PostAsync("auth.test", null, ct);
            using var doc    = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;

            if (!IsOk(root)) return new SlackAuthResult(false, null, null, Err(root));

            // user_id identifies your own self-DM ("note to self") in the channel picker — it needs
            // no extra scope, auth.test always returns it.
            var userId = Str(root, "user_id");
            if (userId is not null) await _prefs.SetAsync(SelfIdKey, userId);
            return new SlackAuthResult(true, Str(root, "user"), Str(root, "team"), null, userId);
        }
        catch (Exception ex) { return new SlackAuthResult(false, null, null, ex.Message); }
    }

    /// <summary>Public + private channels the user can see, plus their own self-DM, for the
    /// channel pickers. Other people's DMs aren't listed — conversations.list gives no name for
    /// them without the users:read scope.</summary>
    public async Task<(List<SlackChannel> Channels, string? Error)> ListChannelsAsync(CancellationToken ct = default)
    {
        var all    = new List<SlackChannel>();
        var selfId = SelfUserId;
        try
        {
            await EnsureFreshTokenAsync(ct);
            using var client = Client(null);
            string? cursor = null;
            do
            {
                var url = "conversations.list?types=public_channel,private_channel,im"
                        + "&exclude_archived=true&limit=200"
                        + (string.IsNullOrEmpty(cursor) ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");

                using var res = await client.GetAsync(url, ct);
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                if (!IsOk(root)) return (all, Err(root));

                if (root.TryGetProperty("channels", out var chans))
                    foreach (var c in chans.EnumerateArray())
                    {
                        bool isIm = c.TryGetProperty("is_im", out var im) && im.ValueKind == JsonValueKind.True;
                        if (isIm)
                        {
                            // A DM's "user" is the other party — only your own self-DM is nameable
                            // without users:read, so that's the only DM we surface.
                            if (selfId is null || Str(c, "user") != selfId) continue;
                            all.Add(new SlackChannel { Id = Str(c, "id") ?? "", Name = SettingsText.SlackNoteToSelf, IsSelfDm = true });
                            continue;
                        }
                        all.Add(new SlackChannel
                        {
                            Id        = Str(c, "id")   ?? "",
                            Name      = Str(c, "name") ?? "",
                            IsPrivate = c.TryGetProperty("is_private", out var p) && p.ValueKind == JsonValueKind.True,
                        });
                    }

                cursor = root.TryGetProperty("response_metadata", out var meta)
                      && meta.TryGetProperty("next_cursor", out var nc) ? nc.GetString() : null;
            }
            while (!string.IsNullOrEmpty(cursor));

            return (all.Where(c => c.Id.Length > 0)
                       .OrderBy(c => c.IsSelfDm ? 0 : 1).ThenBy(c => c.Name)
                       .ToList(), null);
        }
        catch (Exception ex) { return (all, ex.Message); }
    }

    /// <summary>
    /// Posts as the token's user. Pass threadTs to reply under an existing message; broadcast also
    /// surfaces that reply in the channel (edits never resurface a message, threaded broadcasts do).
    /// Pass blocks for rich formatting Slack's legacy mrkdwn text field can't do (e.g. underline) —
    /// text is still sent as the notification/accessibility fallback Slack recommends alongside it.
    /// </summary>
    public async Task<SlackPostResult> PostMessageAsync(
        string channelId, string text, string? threadTs = null, bool broadcast = false,
        object? blocks = null, CancellationToken ct = default)
    {
        try
        {
            await EnsureFreshTokenAsync(ct);
            var payload = new Dictionary<string, object?>
            {
                ["channel"] = channelId,
                ["text"]    = text,
            };
            if (blocks is not null) payload["blocks"] = blocks;
            if (!string.IsNullOrEmpty(threadTs))
            {
                payload["thread_ts"] = threadTs;
                if (broadcast) payload["reply_broadcast"] = true;
            }

            using var client  = Client(null);
            using var content = new StringContent(
                JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var res = await client.PostAsync("chat.postMessage", content, ct);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;

            if (!IsOk(root))
            {
                var err = Err(root);
                _errors.Log("SlackService", $"chat.postMessage channel={channelId}", err ?? "unknown error"); // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                return new SlackPostResult(false, null, null, err);
            }
            return new SlackPostResult(true, Str(root, "channel"), Str(root, "ts"), null);
        }
        catch (Exception ex)
        {
            _errors.Log("SlackService", $"chat.postMessage channel={channelId}", ex);
            return new SlackPostResult(false, null, null, ex.Message);
        }
    }

    /// <summary>
    /// Posts whatever this area is configured for: a webhook when one is set, otherwise the
    /// connected user's token.
    ///
    /// <para>⚠️ The two are not equivalent, and the difference is threading. A webhook returns no
    /// message id, so nothing posted through one can be replied to — a sale posting that would
    /// have put its detail in a thread posts it as a second message instead. Everything else is
    /// the same, including block formatting.</para>
    /// </summary>
    public async Task<SlackPostResult> PostAreaAsync(
        string area, string text, string? threadTs = null, bool broadcast = false,
        object? blocks = null, CancellationToken ct = default)
    {
        var hook = WebhookUrl(area);
        if (hook.Length == 0)
            return await PostMessageAsync(ChannelId(area) ?? "", text, threadTs, broadcast, blocks, ct);

        // ⚠️ threadTs is dropped rather than sent. A webhook has never returned an id for anything,
        // so any value reaching here came from a different post — threading onto it would attach
        // this message under an unrelated parent.
        return await PostWebhookAsync(hook, text, blocks, ct);
    }

    /// <summary>
    /// Posts to an incoming webhook.
    ///
    /// <para>⚠️ No bearer token, and no JSON envelope to check: a webhook answers with the literal
    /// body "ok" and an HTTP status, not with Slack's usual <c>{"ok":true}</c>. Parsing the reply
    /// as JSON throws on success.</para>
    /// </summary>
    private static readonly TimeSpan MaxWebhookWait = TimeSpan.FromSeconds(30);

    public async Task<SlackPostResult> PostWebhookAsync(
        string url, string text, object? blocks = null, CancellationToken ct = default)
    {
        try
        {
            var payload = new Dictionary<string, object?> { ["text"] = text };
            if (blocks is not null) payload["blocks"] = blocks;

            // ⚠️ A bare client, not Client(): a webhook URL is its own credential and carries the
            // whole destination. Sending an Authorization header alongside it is at best noise and
            // at worst a token posted to a workspace that is not the token's own.
            using var client = _httpFactory.CreateClient();
            var       json   = JsonSerializer.Serialize(payload);
            Task<HttpResponseMessage> PostAsync() => client.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"), ct);

            var first = await PostAsync();
            // Too fast: once more after the wait Slack asks for, about a second as a rule.
            if (first.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                && (first.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1)) is var wait && wait <= MaxWebhookWait)
            {
                first.Dispose();
                await Task.Delay(wait, ct);
                first = await PostAsync();
            }
            using var res  = first;
            var       body = (await res.Content.ReadAsStringAsync(ct)).Trim();

            if (res.IsSuccessStatusCode && body.Equals("ok", StringComparison.OrdinalIgnoreCase))
                return new SlackPostResult(true, null, null, null);

            // Webhook errors are plain words — invalid_payload, channel_not_found, no_service.
            var err = body.Length > 0 ? body : $"HTTP {(int)res.StatusCode}";
            _errors.Log("SlackService", "incoming webhook", err); // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
            return new SlackPostResult(false, null, null, err);
        }
        catch (Exception ex)
        {
            _errors.Log("SlackService", "incoming webhook", ex);
            return new SlackPostResult(false, null, null, ex.Message);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Uploads a file and shares it into a channel. Returns null on success, or why it failed.
    ///
    /// <para>⚠️ A CHANNEL only. An incoming webhook posts JSON and cannot carry a file at all,
    /// so anything wanting to send one has to be sent as the token's user instead. The caller is
    /// expected to have decided that already; this refuses rather than guessing.</para>
    ///
    /// <para>Three steps, which is what Slack now requires: ask for a URL, PUT the bytes at it,
    /// then tell Slack the upload finished and where to share it. The old single-call files.upload
    /// is retired.</para>
    /// </summary>
    public async Task<string?> UploadFileAsync(
        string channelId, byte[] content, string filename, string? title = null,
        string? comment = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(channelId)) return SettingsText.SlackNoChannel;
        if (content.Length == 0)                  return SettingsText.SlackNothingToUpload;

        try
        {
            using var client = Client(null);

            // 1. Somewhere to put it.
            var getUrl = $"https://slack.com/api/files.getUploadURLExternal" +
                         $"?filename={Uri.EscapeDataString(filename)}&length={content.Length}";

            using var getRes  = await client.GetAsync(getUrl, ct);
            using var getDoc  = JsonDocument.Parse(await getRes.Content.ReadAsStringAsync(ct));
            var       getRoot = getDoc.RootElement;

            if (!IsOk(getRoot))
            {
                var why = Err(getRoot, "files.getUploadURLExternal");

                // ⚠️ Slack answers "missing_scope", which says nothing about what to do. A
                // token issued before files:write was requested cannot gain it by being used;
                // the connection has to be made again.
                return why.Contains("missing_scope", StringComparison.OrdinalIgnoreCase)
                    ? SettingsText.SlackNoUploadRight
                    : why;
            }

            var uploadUrl = getRoot.GetProperty("upload_url").GetString() ?? "";
            var fileId    = getRoot.GetProperty("file_id").GetString() ?? "";
            if (uploadUrl.Length == 0 || fileId.Length == 0)
                return SettingsText.SlackNoUploadUrl;

            // 2. The bytes. ⚠️ No bearer token on this one: the URL is its own credential, and
            // it is not a slack.com host.
            using (var raw  = _httpFactory.CreateClient())
            using (var body = new ByteArrayContent(content))
            {
                body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using var putRes = await raw.PostAsync(uploadUrl, body, ct);
                if (!putRes.IsSuccessStatusCode)
                    return string.Format(SettingsText.SlackUploadRejected, (int)putRes.StatusCode);
            }

            // 3. Finish it, and say where it goes.
            var files = new[] { new Dictionary<string, string?> { ["id"] = fileId, ["title"] = title ?? filename } };
            var done  = new Dictionary<string, object?>
            {
                ["files"]      = files,
                ["channel_id"] = channelId,
            };
            if (!string.IsNullOrWhiteSpace(comment)) done["initial_comment"] = comment;

            using var doneContent = new StringContent(
                JsonSerializer.Serialize(done), Encoding.UTF8, "application/json");
            using var doneRes = await client.PostAsync(
                "https://slack.com/api/files.completeUploadExternal", doneContent, ct);

            using var doneDoc = JsonDocument.Parse(await doneRes.Content.ReadAsStringAsync(ct));
            return IsOk(doneDoc.RootElement) ? null : Err(doneDoc.RootElement, "files.completeUploadExternal");
        }
        catch (Exception ex)
        {
            _errors.Log("SlackService", "file upload", ex);
            return ex.Message;
        }
    }

    private string Err(JsonElement root, string call)
    {
        var reason = root.TryGetProperty("error", out var e) ? e.GetString() ?? "unknown" : "unknown";
        _errors.Log("SlackService", call, reason);
        return reason;
    }

    private HttpClient Client(string? token)
    {
        var client = _httpFactory.CreateClient("slack");
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", (token ?? Token ?? "").Trim());
        return client;
    }

    private static bool IsOk(JsonElement root)
        => root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement el, string name)
        => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Slack error codes are terse (invalid_auth, not_in_channel, channel_not_found…) — surface as-is.
    private static string? Err(JsonElement root) => Str(root, "error") ?? SettingsText.SlackUnknownError;
}
