using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using EveConsole.Auth;
using EveConsole.Models;

namespace EveConsole.Api;

/// <summary>
/// Typed HTTP client for the Eve ESI REST API.
/// Singleton — holds per-character token state; tokens are lazy-refreshed on first use.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public partial class EsiClient
{
    private readonly HttpClient      _http;
    private readonly EsiAuthService  _auth;
    private readonly ConcurrentDictionary<long, TokenSet> _tokens     = new();
    private readonly ConcurrentDictionary<long, TokenSet> _corpTokens = new();

    // Owners whose refresh token the SSO has refused (invalid_grant). Kept so the next call for
    // that owner fails at once and in words, without another round trip to the SSO — a refused
    // token stays refused. Cleared by RegisterCharacter/RegisterCorporation: a re-authorisation
    // is the only thing that mends it.
    private readonly ConcurrentDictionary<long, Refused> _revokedCharacters = new();
    private readonly ConcurrentDictionary<long, Refused> _revokedCorps      = new();

    /// <summary>The token the SSO refused, and its words for why.</summary>
    private sealed record Refused(string Token, string Why);

    // ── The HTTP gate, in two lanes ─────────────────────────────────────────
    //
    // Limits simultaneous ESI HTTP calls app-wide, so a burst from many characters and corps
    // polling at once cannot exhaust ESI's per-client error limit.
    //
    // ⚠️ A person clicking on a mail must not wait behind the poller. This used to be one
    // semaphore of two, first come first served, and on a slow link with a deep poll cycle a
    // body fetch queued behind every asset page ahead of it: "Loading…" for a minute, which
    // the user cannot tell from a failure, and by the time it answered they had clicked
    // something else. Background work now takes a slot from its own smaller gate FIRST, so
    // polling can hold at most two of the three HTTP slots, and an interactive call always
    // finds the third free or about to be. Total concurrency rises from two to three, which
    // the error limit has ample room for.
    //
    // Which lane a call is on is carried by an AsyncLocal rather than an argument. The ESI
    // surface is wide and every method would otherwise need the flag threaded through. The
    // polling loop marks itself once at the top and the mark flows down every await from
    // there; a UI-driven call into the same service runs on the UI's own async chain and
    // never sees it. Interactive is the default, so nothing is demoted by accident — only
    // the loops that declare themselves background are.
    private readonly SemaphoreSlim _httpGate       = new(3, 3);
    private readonly SemaphoreSlim _backgroundGate = new(2, 2);
    private static readonly AsyncLocal<bool> _isBackground = new();

    // What the gate is doing right now, for the status bar: how many calls hold a slot, and
    // how many are waiting for one. Both lanes together.
    private int _activeCalls, _queuedCalls;
    public int ActiveCalls => Volatile.Read(ref _activeCalls);
    public int QueuedCalls => Volatile.Read(ref _queuedCalls);

    /// <summary>
    /// Marks everything awaited from here until disposal as background for the ESI gate:
    /// it will never hold more than two of the three HTTP slots, leaving one for whatever
    /// the user is doing. Use at the top of a polling loop, not around individual calls.
    /// </summary>
    public static IDisposable Background()
    {
        var previous = _isBackground.Value;
        _isBackground.Value = true;
        return new LaneRestore(previous);
    }

    /// <summary>Whether the code running now is in the background lane — what the governor in
    /// <see cref="EsiBudgetHandler"/> holds back, and the only thing it does.</summary>
    internal static bool IsBackgroundLane => _isBackground.Value;

    private sealed class LaneRestore(bool previous) : IDisposable
    {
        public void Dispose() => _isBackground.Value = previous;
    }

    /// <summary>
    /// Takes an HTTP slot for the current lane. Dispose to give it back. The background lane
    /// holds its own gate for as long as it holds the HTTP one, which is what caps it at two.
    /// </summary>
    private async Task<IDisposable> AcquireSlotAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _queuedCalls);
        try
        {
            if (!_isBackground.Value)
            {
                await _httpGate.WaitAsync(ct);
                Interlocked.Increment(ref _activeCalls);
                return new SlotRelease(this, _httpGate, null);
            }

            await _backgroundGate.WaitAsync(ct);
            try { await _httpGate.WaitAsync(ct); }
            catch { _backgroundGate.Release(); throw; }
            Interlocked.Increment(ref _activeCalls);
            return new SlotRelease(this, _httpGate, _backgroundGate);
        }
        finally { Interlocked.Decrement(ref _queuedCalls); }
    }

    private sealed class SlotRelease(EsiClient owner, SemaphoreSlim http, SemaphoreSlim? background) : IDisposable
    {
        public void Dispose()
        {
            Interlocked.Decrement(ref owner._activeCalls);
            http.Release();
            background?.Release();
        }
    }

    // ESI global error limit block — set on HTTP 420 or when error budget is nearly exhausted.
    // Written by authenticated-endpoint responses; checked by all callers including market refresh.
    private long _errorLimitBlockedTicks; // UTC ticks; 0 = not blocked

    // Set by EveServerStatusService from ESI's public /status/ endpoint. While Tranquility
    // is down every authenticated call fails anyway, and each failure spends error-limit
    // budget, so the whole client stands down until the server is back. The status check
    // itself uses its own HttpClient and is unaffected — see EveServerStatusService.
    private volatile bool _serverOffline;
    public bool ServerOffline
    {
        get => _serverOffline;
        set
        {
            if (value || _serverOffline) Interlocked.Exchange(ref _lastOfflineTicks, AppClock.UtcNow.UtcTicks);
            _serverOffline = value;
        }
    }

    private long _lastOfflineTicks;   // when Tranquility was last known to be down; 0 = never

    // The gateway goes on refusing calls here and there for a while after the server is back.
    private static readonly TimeSpan DowntimeTail = TimeSpan.FromMinutes(5);

    /// <summary>Whether a call that failed at that time failed because Tranquility was down: it was
    /// down then, went down since, or had only just come back.</summary>
    internal bool WasDowntime(DateTimeOffset failedAt) =>
        _serverOffline || failedAt.UtcTicks - Interlocked.Read(ref _lastOfflineTicks) < DowntimeTail.Ticks;

    private bool IsErrorLimited
    {
        get
        {
            var ticks = Interlocked.Read(ref _errorLimitBlockedTicks);
            return ticks > 0 && AppClock.UtcNow.UtcTicks < ticks;
        }
    }

    /// <summary>Callers should hold off entirely: either ESI's error budget is nearly
    /// spent, or Tranquility is down. Both mean "do not spend a request right now".</summary>
    internal bool IsErrorLimitBlocked => _serverOffline || IsErrorLimited;

    /// <summary>Whole seconds until the error-limit block lifts; 0 when not blocked.</summary>
    private int ErrorLimitSecondsRemaining
    {
        get
        {
            var ticks = Interlocked.Read(ref _errorLimitBlockedTicks);
            if (ticks == 0) return 0;
            var left = new DateTimeOffset(ticks, TimeSpan.Zero) - AppClock.UtcNow;
            return Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
        }
    }

    // ── Per-route rate limits, shared by every caller ─────────────────────────
    //
    // ESI limits some routes per group of routes, and says so with X-Ratelimit-Group and a 429
    // carrying Retry-After. The budget is the application's, not the caller's: a poll and an
    // agent call on the same route draw on the same allowance. The polling service kept the
    // only record of refusals, keyed by its own endpoint names, so an agent call had no way to
    // know a route was blocked and no way to say it had been refused — the poller and the agent
    // could take turns exhausting one route and each blame the other. The record lives here now,
    // keyed by the route's shape, and every request path checks it before sending and writes to
    // it after. A blocked route answers with a 429 of its own, Retry-After and all, without a
    // request leaving the machine; callers already know what a 429 means.
    //
    // ⚠️ By route template and by group. The group is what ESI actually limits, but a refusal
    // does not always name one, and a route that was refused is a route to leave alone either way.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _routeBlocks = new();
    private readonly ConcurrentDictionary<string, string>         _routeGroups = new();
    private const string GroupPrefix = "group:";

    [GeneratedRegex("^v[0-9]+$")] private static partial Regex VersionSegment { get; }

    /// <summary>
    /// The shape of a route: numeric segments and killmail hashes replaced, query and any
    /// version prefix dropped, so characters/123/assets/?page=2 and characters/456/assets/ are
    /// one route — as they are to ESI.
    /// </summary>
    internal static string RouteTemplate(string path)
    {
        var p = path;
        var scheme = p.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            var slash = p.IndexOf('/', scheme + 3);
            p = slash >= 0 ? p[(slash + 1)..] : "";
        }
        var q = p.IndexOf('?');
        if (q >= 0) p = p[..q];

        var segments = p.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (segments.Count > 0 && (segments[0] == "latest" || segments[0] == "dev" || VersionSegment.IsMatch(segments[0])))
            segments.RemoveAt(0);
        for (var i = 0; i < segments.Count; i++)
            if (segments[i].All(char.IsDigit) || (segments[i].Length == 40 && segments[i].All(Uri.IsHexDigit)))
                segments[i] = "{}";
        return string.Join('/', segments).ToLowerInvariant();
    }

    /// <summary>Seconds a route must still wait after a refusal, or null when it may be called.</summary>
    internal int? RouteBlockedFor(string path)
    {
        var template = RouteTemplate(path);
        var until    = DateTimeOffset.MinValue;
        if (_routeBlocks.TryGetValue(template, out var byRoute)) until = byRoute;
        if (_routeGroups.TryGetValue(template, out var group)
            && _routeBlocks.TryGetValue(GroupPrefix + group, out var byGroup) && byGroup > until)
            until = byGroup;

        var wait = until - AppClock.UtcNow;
        return wait > TimeSpan.Zero ? (int)Math.Ceiling(wait.TotalSeconds) : null;
    }

    /// <summary>What a response said about its route's limit, whoever asked.</summary>
    private void RecordRouteLimit(string path, int statusCode, string? group, int? retryAfter, int? errorLimitReset)
    {
        var template = RouteTemplate(path);
        if (group is not null) _routeGroups[template] = group;
        if (statusCode != 429) return;

        var until = AppClock.UtcNow.AddSeconds((retryAfter ?? errorLimitReset ?? 60) + 1);
        _routeBlocks[template] = until;
        if (group is not null) _routeBlocks[GroupPrefix + group] = until;
    }

    private static string RouteBlockedMessage(int wait)
        => $"This route was rate-limited by ESI a moment ago; not called. Retry after {wait} s.";

    /// <summary>
    /// Raised on a 502, 503 or 504 from any call — the shape of Tranquility's daily downtime,
    /// which arrives at the calls a good half minute before the status endpoint admits it. The
    /// status service listens, checks at once, and stands the client down.
    /// </summary>
    public event Action<int>? GatewayFailure;

    private void UpdateErrorLimitState(int statusCode, int? errorLimitRemain, int? errorLimitReset)
    {
        if (statusCode is 502 or 503 or 504) GatewayFailure?.Invoke(statusCode);

        if (statusCode == 420)
            Interlocked.Exchange(ref _errorLimitBlockedTicks,
                AppClock.UtcNow.AddSeconds((errorLimitReset ?? 30) + 1).UtcTicks);
        else if (errorLimitRemain.HasValue && errorLimitRemain.Value < 20 && errorLimitReset.HasValue)
            Interlocked.Exchange(ref _errorLimitBlockedTicks,
                AppClock.UtcNow.AddSeconds(errorLimitReset.Value).UtcTicks);
        else if (errorLimitRemain.HasValue && errorLimitRemain.Value > 30)
            Interlocked.Exchange(ref _errorLimitBlockedTicks, 0L);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition      = JsonIgnoreCondition.WhenWritingNull,
    };

    public EsiClient(IHttpClientFactory httpFactory, EsiAuthService auth)
    {
        _http = httpFactory.CreateClient("esi");
        _auth = auth;
    }

    // -----------------------------------------------------------------------
    // Token management
    // -----------------------------------------------------------------------

    /// <summary>
    /// Register a character whose token will be lazy-refreshed on first API call.
    /// Use this on startup to restore characters from DB without hitting the network.
    /// </summary>
    public void RegisterCharacter(long characterId, string refreshToken)
    {
        if (StillRefused(_revokedCharacters, characterId, refreshToken)) return;
        _tokens[characterId] = new TokenSet("", refreshToken, DateTimeOffset.UnixEpoch);
    }

    /// <summary>Register a freshly-obtained token set (e.g. after a live login).</summary>
    public void SetTokens(long characterId, TokenSet tokens)
    {
        _revokedCharacters.TryRemove(characterId, out _);
        _tokens[characterId] = tokens;
    }

    /// <summary>
    /// Register a corporation whose token will be lazy-refreshed on first API call.
    /// The refresh token must belong to a character with the director/accountant role.
    /// </summary>
    public void RegisterCorporation(long corpId, string refreshToken)
    {
        if (StillRefused(_revokedCorps, corpId, refreshToken)) return;
        _corpTokens[corpId] = new TokenSet("", refreshToken, DateTimeOffset.UnixEpoch);
    }

    /// <summary>Register a freshly-obtained corp token set.</summary>
    public void SetCorpTokens(long corpId, TokenSet tokens)
    {
        _revokedCorps.TryRemove(corpId, out _);
        _corpTokens[corpId] = tokens;
    }

    // -----------------------------------------------------------------------
    // Character endpoints
    // -----------------------------------------------------------------------

    public Task<EsiCharacterPublic?> GetCharacterPublicAsync(long characterId, CancellationToken ct = default)
        => GetAsync<EsiCharacterPublic>($"characters/{characterId}/", ct);

    public Task<EsiSkills?> GetSkillsAsync(long characterId, CancellationToken ct = default)
        => GetAuthAsync<EsiSkills>(characterId, $"characters/{characterId}/skills/", ct);

    public Task<List<EsiSkillQueueItem>?> GetSkillQueueAsync(long characterId, CancellationToken ct = default)
        => GetAuthAsync<List<EsiSkillQueueItem>>(characterId, $"characters/{characterId}/skillqueue/", ct);

    public Task<double> GetWalletBalanceAsync(long characterId, CancellationToken ct = default)
        => GetAuthAsync<double>(characterId, $"characters/{characterId}/wallet/", ct);

    // -----------------------------------------------------------------------
    // Universe / static data endpoints (no auth)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Resolves up to 1000 IDs (types, characters, corps, etc.) to their names.
    /// Results are keyed by id in the returned list.
    /// </summary>
    public async Task<List<EsiUniverseName>> GetNamesAsync(IReadOnlyList<int> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return [];
        var response = await _http.PostAsJsonAsync("universe/names/", ids, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<EsiUniverseName>>(JsonOptions, ct) ?? [];
    }

    /// <summary>
    /// Resolves up to 1000 int64 IDs to names — handles character IDs above int.MaxValue.
    /// </summary>
    public async Task<List<EsiUniverseNameLong>> GetNamesAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return [];
        var response = await _http.PostAsJsonAsync("universe/names/", ids, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<EsiUniverseNameLong>>(JsonOptions, ct) ?? [];
    }

    private sealed record EsiSearchResult(
        [property: JsonPropertyName("character")]   List<int>? Character,
        [property: JsonPropertyName("corporation")] List<int>? Corporation,
        [property: JsonPropertyName("alliance")]    List<int>? Alliance);

    private sealed record EsiUniverseIdsResult(
        [property: JsonPropertyName("characters")]   List<EsiIdItem>? Characters,
        [property: JsonPropertyName("corporations")] List<EsiIdItem>? Corporations,
        [property: JsonPropertyName("alliances")]    List<EsiIdItem>? Alliances);

    private sealed record EsiIdItem(
        [property: JsonPropertyName("id")]   int    Id,
        [property: JsonPropertyName("name")] string Name);

    /// <summary>
    /// Resolves an exact name to its EVE entity via the public POST /universe/ids/ endpoint.
    /// Returns a flat list of (Id, Name, Category) — category is "character", "corporation", or "alliance".
    /// </summary>
    public async Task<List<(long Id, string Name, string Category)>> LookupEntityIdsAsync(
        IReadOnlyList<string> names, CancellationToken ct = default)
    {
        if (names.Count == 0) return [];
        try
        {
            var response = await _http.PostAsJsonAsync("universe/ids/", names, JsonOptions, ct);
            if (!response.IsSuccessStatusCode) return [];
            var result = await response.Content.ReadFromJsonAsync<EsiUniverseIdsResult>(JsonOptions, ct);
            if (result is null) return [];
            var all = new List<(long, string, string)>();
            foreach (var c in result.Characters   ?? []) all.Add((c.Id, c.Name, "character"));
            foreach (var c in result.Corporations ?? []) all.Add((c.Id, c.Name, "corporation"));
            foreach (var c in result.Alliances    ?? []) all.Add((c.Id, c.Name, "alliance"));
            return all;
        }
        catch { return []; }
    }

    private sealed record EsiAffiliationRaw(
        [property: JsonPropertyName("character_id")]   long  CharacterId,
        [property: JsonPropertyName("corporation_id")] long  CorporationId,
        [property: JsonPropertyName("alliance_id")]    long? AllianceId);

    /// <summary>
    /// Who a character flies for, via the public POST /characters/affiliation/ endpoint — no
    /// auth, and up to 1,000 ids per call. Returns nothing rather than throwing, since every
    /// caller treats an unknown affiliation as simply unknown.
    /// </summary>
    public async Task<List<(long CharacterId, long CorporationId, long? AllianceId)>>
        GetAffiliationsAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return [];
        try
        {
            var response = await _http.PostAsJsonAsync("characters/affiliation/", ids, JsonOptions, ct);
            if (!response.IsSuccessStatusCode) return [];

            var result = await response.Content
                .ReadFromJsonAsync<List<EsiAffiliationRaw>>(JsonOptions, ct);

            return result?.Select(r => (r.CharacterId, r.CorporationId, r.AllianceId)).ToList() ?? [];
        }
        catch { return []; }
    }

    /// <summary>Everyone whose name holds the text, and the structures of that name the character may dock at, in one call. Null when ESI didn't answer.</summary>
    public async Task<EsiSearchIds?> SearchAsync(long charId, string text, CancellationToken ct = default)
    {
        var r = await ExecuteAuthAsync<EsiSearchIds>(charId,
            $"characters/{charId}/search/?categories=character,corporation,alliance,structure&search={Uri.EscapeDataString(text)}&strict=false", ct);
        return r.IsSuccess ? r.Data ?? new EsiSearchIds(null, null, null, null) : null;
    }

    public async Task<List<int>> SearchCharacterIdsAsync(long charId, string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return [];
        var url = $"characters/{charId}/search/?categories=character&search={Uri.EscapeDataString(name)}&strict=false";
        try
        {
            var result = await GetAuthAsync<EsiSearchResult>(charId, url, ct);
            return result?.Character ?? [];
        }
        catch { return []; }
    }

    public async Task<List<int>> SearchCorporationIdsAsync(long charId, string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return [];
        var url = $"characters/{charId}/search/?categories=corporation&search={Uri.EscapeDataString(name)}&strict=false";
        try
        {
            var result = await GetAuthAsync<EsiSearchResult>(charId, url, ct);
            return result?.Corporation ?? [];
        }
        catch { return []; }
    }

    /// <summary>
    /// Public, unauthenticated GET returning the payload or null. Wraps the internal
    /// paged/result plumbing for the many endpoints that need neither — character,
    /// corporation and alliance public info among them.
    /// </summary>
    public async Task<T?> GetPublicAsync<T>(string path, CancellationToken ct = default)
    {
        var r = await ExecutePublicAsync<T>(path, ct);
        return r.IsSuccess ? r.Data : default;
    }

    public async Task<List<int>> SearchAllianceIdsAsync(long charId, string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return [];
        var url = $"characters/{charId}/search/?categories=alliance&search={Uri.EscapeDataString(name)}&strict=false";
        try
        {
            var result = await GetAuthAsync<EsiSearchResult>(charId, url, ct);
            return result?.Alliance ?? [];
        }
        catch { return []; }
    }

    // -----------------------------------------------------------------------
    // Universe location endpoints
    // -----------------------------------------------------------------------

    /// <summary>
    /// Resolves an NPC station ID to its detail (no auth required).
    /// Use for station IDs below ~1,000,000,000,000.
    /// </summary>
    public async Task<EsiStationDetail?> GetStationAsync(long stationId, CancellationToken ct = default)
    {
        try { return await GetAsync<EsiStationDetail>($"universe/stations/{stationId}/", ct); }
        catch { return null; }
    }

    /// <summary>
    /// Resolves a player-owned structure ID (>= 1,000,000,000,000) to its detail (auth required).
    /// The character must have docking access to the structure.
    /// </summary>
    public Task<EsiCallResult<EsiStructureDetail>> GetStructureAsync(long charId, long structureId, CancellationToken ct = default)
        => ExecuteAuthAsync<EsiStructureDetail>(charId, $"universe/structures/{structureId}/", ct);

    // -----------------------------------------------------------------------
    // Sovereignty endpoints (no auth)
    // -----------------------------------------------------------------------

    public async Task<List<EsiSovSystem>?> GetSovSystemsAsync(CancellationToken ct = default)
    {
        // ⚠️ An ABSOLUTE url, because this endpoint is not under /latest/.
        //
        // CCP retired /sovereignty/map and /sovereignty/structures at compatibility date
        // 2026-05-19 and replaced both with /sovereignty/systems, per ESI's own changelog:
        // "Rework of Sovereignty systems. This unifies /sovereignty/map and
        // /sovereignty/structures." The replacement lives at the ROOT — /latest/ is the legacy
        // prefix and answers 404 for it — so BaseAddress cannot reach it and the url is given
        // in full. Verified against the live API: 200 with 1.2MB at the client-wide pin.
        //
        // ⚠️ No catch. The caller records the reason and puts it on screen: this failing
        // silently is how a removed endpoint came to look like a misconfigured scope for weeks.
        using var request = new HttpRequestMessage(
            HttpMethod.Get, "https://esi.evetech.net/sovereignty/systems");

        var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var payload = await response.Content.ReadFromJsonAsync<EsiSovSystems>(JsonOptions, ct);
        return payload?.SolarSystems ?? [];
    }

    /// <summary>
    /// Sovereignty by system, from the endpoint that replaced /sovereignty/structures.
    ///
    /// <para>The ADM is <c>claim.alliance.development.activity_defense_multiplier</c>. Every
    /// layer is optional: an unclaimed system carries <c>claim.unclaimed</c>, and an NPC-held
    /// one carries <c>claim.faction</c> with no development block at all.</para>
    /// </summary>
    public sealed class EsiSovSystems
    {
        [System.Text.Json.Serialization.JsonPropertyName("solar_systems")]
        public List<EsiSovSystem> SolarSystems { get; set; } = [];
    }

    public sealed class EsiSovSystem
    {
        [System.Text.Json.Serialization.JsonPropertyName("solar_system_id")]
        public int          SolarSystemId { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("claim")]
        public EsiSovClaim? Claim         { get; set; }

        /// <summary>The ADM, or null where the system has no alliance development.</summary>
        public double? Adm => Claim?.Alliance?.Development?.ActivityDefenseMultiplier;
    }

    public sealed class EsiSovClaim
    {
        [System.Text.Json.Serialization.JsonPropertyName("alliance")]
        public EsiSovAlliance? Alliance { get; set; }
        /// <summary>An NPC holder. Exactly one of alliance, faction or unclaimed is present.</summary>
        [System.Text.Json.Serialization.JsonPropertyName("faction")]
        public EsiSovFaction?  Faction  { get; set; }
    }

    public sealed class EsiSovFaction
    {
        [System.Text.Json.Serialization.JsonPropertyName("faction_id")]
        public int FactionId { get; set; }
    }

    /// <summary>The structure holding an alliance's claim. Its window is left out while the hub is
    /// in an active campaign.</summary>
    public sealed class EsiSovHub
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")]
        public long                    Id                  { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("vulnerability_window")]
        public EsiSovVulnerability?    VulnerabilityWindow { get; set; }
    }

    public sealed class EsiSovVulnerability
    {
        [System.Text.Json.Serialization.JsonPropertyName("start")]
        public DateTimeOffset? Start { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("end")]
        public DateTimeOffset? End   { get; set; }
    }

    public sealed class EsiSovAlliance
    {
        [System.Text.Json.Serialization.JsonPropertyName("alliance_id")]
        public long                 AllianceId  { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("corporation_id")]
        public long?                CorporationId { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("sovereignty_hub")]
        public EsiSovHub?           SovereigntyHub { get; set; }
        /// <summary>The alliance's capital system. Since 2026-09-22 an Ansiblex jump's capacitor
        /// cost grows with the distance from here to where the jump lands.</summary>
        [System.Text.Json.Serialization.JsonPropertyName("is_capital_system")]
        public bool                 IsCapitalSystem { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("development")]
        public EsiSovDevelopment?   Development { get; set; }
    }

    public sealed class EsiSovDevelopment
    {
        [System.Text.Json.Serialization.JsonPropertyName("activity_defense_multiplier")]
        public double? ActivityDefenseMultiplier { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("military_level")]
        public int?    MilitaryLevel             { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("industrial_level")]
        public int?    IndustrialLevel           { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("strategic_level")]
        public int?    StrategicLevel            { get; set; }
    }

    /// <summary>
    /// Searches for stations and structures matching the query string.
    /// Requires a character with access to the relevant structures.
    /// </summary>
    public async Task<EsiLocationSearch?> SearchLocationsAsync(long charId, string query, CancellationToken ct = default)
    {
        try
        {
            return await GetAuthAsync<EsiLocationSearch>(charId,
                $"characters/{charId}/search/?categories=station,structure&search={Uri.EscapeDataString(query)}",
                ct);
        }
        catch { return null; }
    }

    // -----------------------------------------------------------------------
    // Corporation endpoints
    // -----------------------------------------------------------------------

    public Task<EsiCorporation?> GetCorporationPublicAsync(int corpId, CancellationToken ct = default)
        => GetAsync<EsiCorporation>($"corporations/{corpId}/", ct);

    /// <summary>
    /// Returns null on HTTP error (caller should not cache the result).
    /// Returns an empty list when ESI responds 200 with no data (item has no history in region).
    /// </summary>
    // Returns (data, statusCode). data is null on any non-success; statusCode is 0 when the call
    // was skipped because we're error-limit blocked. Callers use the status to tell a terminal 4xx
    // (this type simply has no market history here) from a transient failure worth retrying.
    public async Task<(List<EsiMarketHistoryEntry>? Data, int Status)> GetMarketHistoryAsync(
        int regionId, int typeId, CancellationToken ct = default)
    {
        if (IsErrorLimitBlocked) return (null, 0);
        var historyPath = $"markets/{regionId}/history/?type_id={typeId}";
        if (RouteBlockedFor(historyPath) is not null) return (null, 429);

        HttpResponseMessage response;
        using (await AcquireSlotAsync(ct))
            response = await _http.GetAsync(historyPath, ct);

        // Feed the shared error-limit tracker so the background history sweep self-throttles
        // and can never push us over ESI's error limit — even when it runs on its own.
        var headers = response.Headers;
        int? remain = headers.TryGetValues("X-Esi-Error-Limit-Remain", out var rv)
                      && int.TryParse(rv.FirstOrDefault(), out var r) ? r : null;
        int? reset  = headers.TryGetValues("X-Esi-Error-Limit-Reset", out var sv)
                      && int.TryParse(sv.FirstOrDefault(), out var s) ? s : null;
        UpdateErrorLimitState((int)response.StatusCode, remain, reset);
        RecordRouteLimit(historyPath, (int)response.StatusCode,
            headers.TryGetValues("X-Ratelimit-Group", out var gv) ? gv.FirstOrDefault() : null,
            headers.TryGetValues("Retry-After", out var ra) && int.TryParse(ra.FirstOrDefault(), out var raSecs) ? raSecs : null,
            reset);

        if (!response.IsSuccessStatusCode) return (null, (int)response.StatusCode);
        var data = await response.Content.ReadFromJsonAsync<List<EsiMarketHistoryEntry>>(JsonOptions, ct) ?? [];
        return (data, (int)response.StatusCode);
    }

    // -----------------------------------------------------------------------
    // HTTP helpers
    // -----------------------------------------------------------------------

    // Kill mail detail — public endpoint, no auth required
    public Task<EsiKillMailFull?> GetKillMailAsync(int killMailId, string hash, CancellationToken ct = default)
        => GetAsync<EsiKillMailFull>($"killmails/{killMailId}/{hash}/", ct);

    /// <summary>
    /// The same kill mail, with the status and rate-limit headers the caller needs to pace itself.
    ///
    /// <para>Backfilling kill mails is the one place that walks thousands of ids in a row, so it is
    /// the one place that must be able to tell "not found" from "you are being refused". The
    /// throwing form above cannot: it raises the same exception either way, which is how a rate
    /// limit turned into a tight retry loop against ESI.</para>
    /// </summary>
    internal Task<EsiCallResult<EsiKillMailFull>> GetKillMailResultAsync(
        int killMailId, string hash, CancellationToken ct = default)
        => ExecutePublicAsync<EsiKillMailFull>($"killmails/{killMailId}/{hash}/", ct);

    /// <summary>
    /// Every player structure whose owner has made it public, as bare ids. Public, no auth.
    ///
    /// <para>The only way to learn of a structure nobody here has bumped into: everything else we
    /// know about structures arrives incidentally, from a killmail, a contract or an asset
    /// location, so that coverage stops where our characters have been.</para>
    ///
    /// <para>⚠️ The converse also holds — a structure we merely have docking rights to is NOT
    /// listed unless its owner also made it public. This supplements the incidental sources, it
    /// does not replace them.</para>
    ///
    /// <para>Null on error rather than throwing: a missed refresh of a slow-moving list is not
    /// worth failing a polling cycle over.</para>
    /// </summary>
    public async Task<List<long>?> GetPublicStructureIdsAsync(CancellationToken ct = default)
    {
        try { return await GetAsync<List<long>>("universe/structures/", ct); }
        catch { return null; }
    }

    // Moon detail (public). Returns null on error. name is e.g. "Jita IV - Moon 4".
    public async Task<EsiMoonDetail?> GetMoonAsync(int moonId, CancellationToken ct = default)
    {
        try { return await GetAsync<EsiMoonDetail>($"universe/moons/{moonId}/", ct); }
        catch { return null; }
    }

    private async Task<T?> GetAsync<T>(string endpoint, CancellationToken ct)
    {
        var response = await _http.GetAsync(endpoint, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
    }

    private async Task<T?> GetAuthAsync<T>(long characterId, string endpoint, CancellationToken ct)
    {
        var token = await EnsureValidTokenAsync(characterId, ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
    }

    // -----------------------------------------------------------------------
    // Internal polling API — returns rich result with rate-limit headers.
    // Does not throw on non-2xx; caller inspects EsiCallResult.IsSuccess.
    // -----------------------------------------------------------------------

    internal async Task<EsiCallResult<T>> ExecuteAuthAsync<T>(
        long characterId, string path, CancellationToken ct, int page = 0)
    {
        // ⚠️ The same stand-down the public and raw paths already make. This one did not, so
        // while the app was sitting out a 420 every authenticated call still went to the wire —
        // each one another error against a budget that was exhausted, which is what keeps it
        // exhausted. The caller gets the reason in words, the way a route block is reported,
        // instead of a bare failure it cannot tell from a dropped connection.
        if (IsErrorLimitBlocked)
            return new EsiCallResult<T>
            {
                StatusCode        = _serverOffline ? 503 : 420,
                RetryAfterSeconds = ErrorLimitSecondsRemaining,
                NotSent           = true,
                Error             = _serverOffline
                    ? "Tranquility is offline; ESI is paused."
                    : $"ESI error limit reached; calls are paused for {ErrorLimitSecondsRemaining}s.",
            };
        if (RouteBlockedFor(path) is { } wait)
            return new EsiCallResult<T> { StatusCode = 429, RetryAfterSeconds = wait, Error = RouteBlockedMessage(wait) };
        try
        {
            var token = await EnsureValidTokenAsync(characterId, ct);
            var url = page > 0
                ? $"{path}{(path.Contains('?') ? '&' : '?')}page={page}"
                : path;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

            HttpResponseMessage response;
            using (await AcquireSlotAsync(ct))
                response = await _http.SendAsync(request, ct);
            var headers  = response.Headers;

            int? TryGetInt(string name) =>
                headers.TryGetValues(name, out var vals)
                && int.TryParse(vals.FirstOrDefault(), out var v) ? v : null;

            string? TryGetStr(string name) =>
                headers.TryGetValues(name, out var vals) ? vals.FirstOrDefault() : null;

            int totalPages = TryGetInt("X-Pages") ?? 1;
            int statusCode = (int)response.StatusCode;

            T? data = default;
            string? error = null;
            if (response.IsSuccessStatusCode)
                data = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
            else
                error = await response.Content.ReadAsStringAsync(ct);

            var errorLimitRemain = TryGetInt("X-Esi-Error-Limit-Remain");
            var errorLimitReset  = TryGetInt("X-Esi-Error-Limit-Reset");
            UpdateErrorLimitState(statusCode, errorLimitRemain, errorLimitReset);
            RecordRouteLimit(path, statusCode, TryGetStr("X-Ratelimit-Group"), TryGetInt("Retry-After"), errorLimitReset);

            return new EsiCallResult<T>
            {
                Data               = data,
                StatusCode         = statusCode,
                TotalPages         = totalPages,
                RateLimitGroup     = TryGetStr("X-Ratelimit-Group"),
                RateLimitRemaining = TryGetInt("X-Ratelimit-Remaining"),
                RateLimitLimit     = TryGetInt("X-Ratelimit-Limit"),
                ErrorLimitRemain   = errorLimitRemain,
                ErrorLimitReset    = errorLimitReset,
                RetryAfterSeconds  = TryGetInt("Retry-After"),
                // Off Content rather than the response headers: Expires is a content header, and
                // response.Headers does not carry it.
                Expires            = response.Content.Headers.Expires,
                LastModified       = response.Content.Headers.LastModified,
                ETag               = headers.ETag?.Tag,
                Error              = error,
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (EsiTokenRevokedException ex)
        {
            // Nothing was sent and nothing will be until the owner is re-authorised. Reported the
            // way an error-limit pause is, so the pollers neither record it nor advance on it.
            return new EsiCallResult<T> { StatusCode = 401, NotSent = true, Error = $"Token refused by SSO ({ex.Description}); re-authorise this owner." };
        }
        catch (EsiOwnerNotRegisteredException ex)
        {
            // Also nothing sent: this process holds no token for the owner — retired, or never
            // authorised here — which a caller that took the id off a data row cannot know.
            return new EsiCallResult<T> { StatusCode = 401, NotSent = true, Error = ex.Message };
        }
        catch (Exception ex)
        {
            return new EsiCallResult<T> { StatusCode = 0, Error = ex.Message };
        }
    }

    /// <summary>
    /// Fetches all pages of a public (no-auth) ESI endpoint.
    /// Used for regional market orders: GET /markets/{region_id}/orders/
    /// </summary>
    internal async Task<EsiCallResult<List<T>>> ExecutePublicAllPagesAsync<T>(
        string path, CancellationToken ct)
    {
        var firstPage = await ExecutePublicAsync<List<T>>(path, ct, page: 1);
        if (!firstPage.IsSuccess || firstPage.TotalPages <= 1)
        {
            return new EsiCallResult<List<T>>
            {
                Data       = firstPage.Data ?? [],
                StatusCode = firstPage.StatusCode,
                TotalPages = firstPage.TotalPages,
                Expires    = firstPage.Expires,
                Error      = firstPage.Error,
                NotSent    = firstPage.NotSent,
            };
        }

        var allItems = new List<T>(firstPage.Data ?? []);
        bool complete = true;
        bool throttled = false;
        var  latest    = firstPage;

        for (int p = 2; p <= firstPage.TotalPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            var page = await ExecutePublicAsync<List<T>>(path, ct, page: p);
            latest = page;

            if (page.IsSuccess && page.Data is not null)
            {
                allItems.AddRange(page.Data);
                continue;
            }

            complete = false;   // a page dropped — Data is now an incomplete set

            // ⚠️ Stop rather than firing the remaining pages into the same wall. The error budget
            // this spends is global, so a public endpoint paging into a limit takes the
            // authenticated ones down with it.
            if (page.StatusCode is 420 or 429) { throttled = true; break; }
        }

        return new EsiCallResult<List<T>>
        {
            Data       = allItems,
            StatusCode = throttled ? latest.StatusCode : firstPage.StatusCode,
            TotalPages = firstPage.TotalPages,
            Expires    = firstPage.Expires,
            Complete   = complete,

            // ⚠️ From the last page: the first page's numbers describe the budget before it was
            // spent, which is the one reading that always looks fine.
            RateLimitGroup     = latest.RateLimitGroup     ?? firstPage.RateLimitGroup,
            RateLimitRemaining = latest.RateLimitRemaining ?? firstPage.RateLimitRemaining,
            RateLimitLimit     = latest.RateLimitLimit     ?? firstPage.RateLimitLimit,
            ErrorLimitRemain   = latest.ErrorLimitRemain   ?? firstPage.ErrorLimitRemain,
            ErrorLimitReset    = latest.ErrorLimitReset    ?? firstPage.ErrorLimitReset,
            RetryAfterSeconds  = latest.RetryAfterSeconds  ?? firstPage.RetryAfterSeconds,
        };
    }

    private async Task<EsiCallResult<T>> ExecutePublicAsync<T>(
        string path, CancellationToken ct, int page = 0)
    {
        // ⚠️ Public calls stand down with the rest while Tranquility is offline. They went to the
        // wire before — a market refresh due in the downtime window failed page by page and
        // logged every one — and the error budget they spend is the same budget.
        if (_serverOffline)
            return new EsiCallResult<T> { StatusCode = 503, NotSent = true, Error = "Tranquility is offline; ESI is paused." };
        if (RouteBlockedFor(path) is { } wait)
            return new EsiCallResult<T> { StatusCode = 429, RetryAfterSeconds = wait, Error = RouteBlockedMessage(wait) };
        try
        {
            var url      = page > 0 ? $"{path}?page={page}" : path;
            var response = await _http.GetAsync(url, ct);

            int? TryGetInt(string name) =>
                response.Headers.TryGetValues(name, out var vals)
                && int.TryParse(vals.FirstOrDefault(), out var v) ? v : null;

            int totalPages = TryGetInt("X-Pages") ?? 1;
            int statusCode = (int)response.StatusCode;

            T?      data  = default;
            string? error = null;
            if (response.IsSuccessStatusCode)
            {
                // A 204, or a success with an empty body, is a valid "no content" response (e.g. a
                // public contract with no retrievable items). Treat it as empty rather than letting
                // the JSON reader throw "input does not contain any JSON tokens".
                if (statusCode != 204)
                {
                    var body = await response.Content.ReadAsStringAsync(ct);
                    if (!string.IsNullOrWhiteSpace(body))
                        data = JsonSerializer.Deserialize<T>(body, JsonOptions);
                }
            }
            else
                error = await response.Content.ReadAsStringAsync(ct);

            // Public calls spend the same error budget as authenticated ones, and until this was
            // added they neither reported into it nor were bound by it. That let the killmail
            // backfill — a public endpoint — take 607 rejections in seven minutes while the rest
            // of the app believed the budget was untouched.
            var errorLimitRemain = TryGetInt("X-Esi-Error-Limit-Remain");
            var errorLimitReset  = TryGetInt("X-Esi-Error-Limit-Reset");
            UpdateErrorLimitState(statusCode, errorLimitRemain, errorLimitReset);
            string? TryGetStr(string name) =>
                response.Headers.TryGetValues(name, out var vals) ? vals.FirstOrDefault() : null;
            RecordRouteLimit(path, statusCode, TryGetStr("X-Ratelimit-Group"), TryGetInt("Retry-After"), errorLimitReset);

            return new EsiCallResult<T>
            {
                Data              = data,
                StatusCode        = statusCode,
                TotalPages        = totalPages,
                Error             = error,
                ErrorLimitRemain  = errorLimitRemain,
                ErrorLimitReset   = errorLimitReset,
                RetryAfterSeconds = TryGetInt("Retry-After"),
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (EsiTokenRevokedException ex)
        {
            // Nothing was sent and nothing will be until the owner is re-authorised. Reported the
            // way an error-limit pause is, so the pollers neither record it nor advance on it.
            return new EsiCallResult<T> { StatusCode = 401, NotSent = true, Error = $"Token refused by SSO ({ex.Description}); re-authorise this owner." };
        }
        catch (EsiOwnerNotRegisteredException ex)
        {
            // Also nothing sent: this process holds no token for the owner — retired, or never
            // authorised here — which a caller that took the id off a data row cannot know.
            return new EsiCallResult<T> { StatusCode = 401, NotSent = true, Error = ex.Message };
        }
        catch (Exception ex)
        {
            return new EsiCallResult<T> { StatusCode = 0, Error = ex.Message };
        }
    }

    /// <summary>What a request the agent composed came back with, as text.</summary>
    public sealed record RawResult(int StatusCode, string Body, int? ErrorLimitRemain, DateTimeOffset? Expires, string? Error,
                                   int TotalPages = 1, int? RetryAfterSeconds = null)
    {
        public bool IsSuccess => StatusCode is >= 200 and < 300;
    }

    /// <summary>
    /// A request the agent composed — path, optional JSON body, optional character to sign it as —
    /// returned as the raw response text rather than deserialised into a type.
    ///
    /// <para>⚠️ Through this client and not an HttpClient of its own, and that is the point. The
    /// error budget, the concurrency gate, the compatibility date and the token refresh all live
    /// here; an agent that reached ESI directly would spend the same 100-errors-a-minute budget
    /// as the polling without the polling knowing, which is exactly how the killmail backfill
    /// once took 607 rejections while the rest of the app believed the budget untouched.</para>
    ///
    /// <para>Refused outright while the client is error-limited or the server is offline, with a
    /// status of 0 and a reason — a call that cannot succeed should not cost an error.</para>
    /// </summary>
    public async Task<RawResult> RequestRawAsync(
        HttpMethod method, string path, string? jsonBody, long? characterId, CancellationToken ct = default)
    {
        if (IsErrorLimitBlocked)
            return new RawResult(0, "", null, null,
                _serverOffline ? "Tranquility is offline; ESI is paused."
                               : "ESI error limit reached; calls are paused until it resets.");
        if (RouteBlockedFor(path) is { } wait)
            return new RawResult(429, "", null, null, RouteBlockedMessage(wait), RetryAfterSeconds: wait);
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (jsonBody is not null)
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            if (characterId is { } charId)
            {
                var token = await EnsureValidTokenAsync(charId, ct);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            }

            HttpResponseMessage response;
            using (await AcquireSlotAsync(ct))
                response = await _http.SendAsync(request, ct);
            using (response)
            {
                int? TryGetInt(string name) =>
                    response.Headers.TryGetValues(name, out var vals)
                    && int.TryParse(vals.FirstOrDefault(), out var v) ? v : null;

                var statusCode       = (int)response.StatusCode;
                var body             = await response.Content.ReadAsStringAsync(ct);
                var errorLimitRemain = TryGetInt("X-Esi-Error-Limit-Remain");
                var errorLimitReset  = TryGetInt("X-Esi-Error-Limit-Reset");
                UpdateErrorLimitState(statusCode, errorLimitRemain, errorLimitReset);
                RecordRouteLimit(path, statusCode,
                    response.Headers.TryGetValues("X-Ratelimit-Group", out var g) ? g.FirstOrDefault() : null,
                    TryGetInt("Retry-After"), errorLimitReset);

                return new RawResult(statusCode, body, errorLimitRemain, response.Content.Headers.Expires,
                                     response.IsSuccessStatusCode ? null : body,
                                     TryGetInt("X-Pages") ?? 1,
                                     TryGetInt("Retry-After"));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new RawResult(0, "", null, null, ex.Message);
        }
    }

    /// <summary>
    /// Every page of a character endpoint. See the corporation variant for what
    /// <paramref name="stopAfterPage"/> is for.
    /// </summary>
    internal async Task<EsiCallResult<List<T>>> ExecuteAllPagesAsync<T>(
        long characterId, string path, CancellationToken ct,
        Func<List<T>, bool>? stopAfterPage = null)
    {
        var firstPage = await ExecuteAuthAsync<List<T>>(characterId, path, ct, page: 1);
        if (!firstPage.IsSuccess || firstPage.TotalPages <= 1)
        {
            return new EsiCallResult<List<T>>
            {
                Data               = firstPage.Data ?? [],
                StatusCode         = firstPage.StatusCode,
                NotSent            = firstPage.NotSent,
                TotalPages         = firstPage.TotalPages,
                RateLimitGroup     = firstPage.RateLimitGroup,
                RateLimitRemaining = firstPage.RateLimitRemaining,
                RateLimitLimit     = firstPage.RateLimitLimit,
                ErrorLimitRemain   = firstPage.ErrorLimitRemain,
                ErrorLimitReset    = firstPage.ErrorLimitReset,
                Expires            = firstPage.Expires,
                LastModified       = firstPage.LastModified,
                RetryAfterSeconds  = firstPage.RetryAfterSeconds,
                Error              = firstPage.Error,
            };
        }

        var allItems = new List<T>(firstPage.Data ?? []);
        bool complete  = true;
        bool throttled = false;
        var  latest    = firstPage;

        var stopped = stopAfterPage is not null && firstPage.Data is not null && stopAfterPage(firstPage.Data);

        for (int p = 2; !stopped && p <= firstPage.TotalPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            var page = await ExecuteAuthAsync<List<T>>(characterId, path, ct, page: p);
            latest = page;

            if (page.IsSuccess && page.Data is not null)
            {
                allItems.AddRange(page.Data);
                if (stopAfterPage is not null && stopAfterPage(page.Data)) break;
                continue;
            }

            complete = false;   // a page dropped — Data is now an incomplete set

            // ⚠️ Stop rather than firing the remaining pages into the same wall — see the corp
            // variant below for what that cost.
            if (page.StatusCode is 420 or 429) { throttled = true; break; }
        }

        return new EsiCallResult<List<T>>
        {
            Data = allItems,

            // ⚠️ The last page's rate-limit state, not the first page's: the first is the budget
            // before any of it was spent, which is the one number guaranteed to look healthy.
            StatusCode         = throttled ? latest.StatusCode : firstPage.StatusCode,
            TotalPages         = firstPage.TotalPages,
            Complete           = complete,
            RateLimitGroup     = latest.RateLimitGroup     ?? firstPage.RateLimitGroup,
            RateLimitRemaining = latest.RateLimitRemaining ?? firstPage.RateLimitRemaining,
            RateLimitLimit     = latest.RateLimitLimit     ?? firstPage.RateLimitLimit,
            ErrorLimitRemain   = latest.ErrorLimitRemain   ?? firstPage.ErrorLimitRemain,
            ErrorLimitReset    = latest.ErrorLimitReset    ?? firstPage.ErrorLimitReset,
            RetryAfterSeconds  = latest.RetryAfterSeconds  ?? firstPage.RetryAfterSeconds,
            Expires            = firstPage.Expires,
            LastModified       = firstPage.LastModified,
        };
    }

    // -----------------------------------------------------------------------
    // Internal polling API — corporation (separate token dict; IDs can overlap)
    // -----------------------------------------------------------------------

    internal async Task<EsiCallResult<T>> ExecuteCorpAuthAsync<T>(
        long corpId, string path, CancellationToken ct, int page = 0,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        // The same stand-down the character path makes above, for the same reason: the error
        // budget a corporation call spends while paused is the one everything else is waiting on.
        if (IsErrorLimitBlocked)
            return new EsiCallResult<T>
            {
                StatusCode        = _serverOffline ? 503 : 420,
                RetryAfterSeconds = ErrorLimitSecondsRemaining,
                NotSent           = true,
                Error             = _serverOffline
                    ? "Tranquility is offline; ESI is paused."
                    : $"ESI error limit reached; calls are paused for {ErrorLimitSecondsRemaining}s.",
            };
        if (RouteBlockedFor(path) is { } wait)
            return new EsiCallResult<T> { StatusCode = 429, RetryAfterSeconds = wait, Error = RouteBlockedMessage(wait) };
        try
        {
            var token = await EnsureValidCorpTokenAsync(corpId, ct);
            var url = page > 0
                ? $"{path}{(path.Contains('?') ? '&' : '?')}page={page}"
                : path;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            if (extraHeaders is not null)
                foreach (var (k, v) in extraHeaders)
                    request.Headers.TryAddWithoutValidation(k, v);

            HttpResponseMessage response;
            using (await AcquireSlotAsync(ct))
                response = await _http.SendAsync(request, ct);
            var headers  = response.Headers;

            int? TryGetInt(string name) =>
                headers.TryGetValues(name, out var vals)
                && int.TryParse(vals.FirstOrDefault(), out var v) ? v : null;

            string? TryGetStr(string name) =>
                headers.TryGetValues(name, out var vals) ? vals.FirstOrDefault() : null;

            int totalPages = TryGetInt("X-Pages") ?? 1;
            int statusCode = (int)response.StatusCode;

            T? data = default;
            string? error = null;
            if (response.IsSuccessStatusCode)
                data = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
            else
                error = await response.Content.ReadAsStringAsync(ct);

            var esiErrorRemain = TryGetInt("X-Esi-Error-Limit-Remain");
            var esiErrorReset  = TryGetInt("X-Esi-Error-Limit-Reset");
            UpdateErrorLimitState(statusCode, esiErrorRemain, esiErrorReset);
            RecordRouteLimit(path, statusCode, TryGetStr("X-Ratelimit-Group"), TryGetInt("Retry-After"), esiErrorReset);

            return new EsiCallResult<T>
            {
                Data               = data,
                StatusCode         = statusCode,
                TotalPages         = totalPages,
                RateLimitGroup     = TryGetStr("X-Ratelimit-Group"),
                RateLimitRemaining = TryGetInt("X-Ratelimit-Remaining"),
                RateLimitLimit     = TryGetInt("X-Ratelimit-Limit"),
                ErrorLimitRemain   = esiErrorRemain,
                ErrorLimitReset    = esiErrorReset,
                RetryAfterSeconds  = TryGetInt("Retry-After"),
                // ⚠️ Off Content, not the response headers: Expires is a content header
                // and response.Headers does not carry it. Missing here, every corporation
                // endpoint lost its cache expiry and fell back to a fixed interval.
                Expires            = response.Content.Headers.Expires,
                LastModified       = response.Content.Headers.LastModified,
                ETag               = headers.ETag?.Tag,
                Error              = error,
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (EsiTokenRevokedException ex)
        {
            // Nothing was sent and nothing will be until the owner is re-authorised. Reported the
            // way an error-limit pause is, so the pollers neither record it nor advance on it.
            return new EsiCallResult<T> { StatusCode = 401, NotSent = true, Error = $"Token refused by SSO ({ex.Description}); re-authorise this owner." };
        }
        catch (EsiOwnerNotRegisteredException ex)
        {
            // Also nothing sent: this process holds no token for the owner — retired, or never
            // authorised here — which a caller that took the id off a data row cannot know.
            return new EsiCallResult<T> { StatusCode = 401, NotSent = true, Error = ex.Message };
        }
        catch (Exception ex)
        {
            return new EsiCallResult<T> { StatusCode = 0, Error = ex.Message };
        }
    }

    /// <summary>
    /// Every page of a corporation endpoint.
    ///
    /// <para><paramref name="stopAfterPage"/> ends the walk early when the caller can tell there is
    /// nothing further worth having. ⚠️ Not an optimisation for its own sake: corp killmails are
    /// returned newest first and the whole history is re-offered on every poll, so without it a
    /// corporation with a long history re-downloaded every page every five minutes and discarded
    /// almost all of it — which is what was spending the route's rate limit.</para>
    ///
    /// <para>Stopping deliberately still counts as complete. The caller asked to stop; that is not
    /// the same as a page having failed.</para>
    /// </summary>
    internal async Task<EsiCallResult<List<T>>> ExecuteCorpAllPagesAsync<T>(
        long corpId, string path, CancellationToken ct,
        IReadOnlyDictionary<string, string>? extraHeaders = null,
        Func<List<T>, bool>? stopAfterPage = null)
    {
        var firstPage = await ExecuteCorpAuthAsync<List<T>>(corpId, path, ct, page: 1, extraHeaders: extraHeaders);
        if (!firstPage.IsSuccess || firstPage.TotalPages <= 1)
        {
            return new EsiCallResult<List<T>>
            {
                Data               = firstPage.Data ?? [],
                StatusCode         = firstPage.StatusCode,
                NotSent            = firstPage.NotSent,
                TotalPages         = firstPage.TotalPages,
                RateLimitGroup     = firstPage.RateLimitGroup,
                RateLimitRemaining = firstPage.RateLimitRemaining,
                RateLimitLimit     = firstPage.RateLimitLimit,
                ErrorLimitRemain   = firstPage.ErrorLimitRemain,
                ErrorLimitReset    = firstPage.ErrorLimitReset,
                Expires            = firstPage.Expires,
                LastModified       = firstPage.LastModified,
                RetryAfterSeconds  = firstPage.RetryAfterSeconds,
                Error              = firstPage.Error,
            };
        }

        var allItems = new List<T>(firstPage.Data ?? []);
        bool complete  = true;
        bool throttled = false;
        var  latest    = firstPage;   // whose rate-limit state describes where we actually are

        // The caller may already have everything on page one, in which case there is no walk.
        var stopped = stopAfterPage is not null && firstPage.Data is not null && stopAfterPage(firstPage.Data);

        for (int p = 2; !stopped && p <= firstPage.TotalPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            var page = await ExecuteCorpAuthAsync<List<T>>(corpId, path, ct, page: p, extraHeaders: extraHeaders);
            latest = page;

            if (page.IsSuccess && page.Data is not null)
            {
                allItems.AddRange(page.Data);
                if (stopAfterPage is not null && stopAfterPage(page.Data)) break;
                continue;
            }

            complete = false;   // a page dropped — Data is now an incomplete set

            // ⚠️ Stop, rather than firing every remaining page into the same wall. This loop used
            // to carry on after a 429, so an endpoint with many pages — corp killmails is the
            // worst of them — turned one refusal into one per remaining page, and every one of
            // those spends from the error budget that all the other endpoints share.
            if (page.StatusCode is 420 or 429) { throttled = true; break; }
        }

        return new EsiCallResult<List<T>>
        {
            Data = allItems,

            // ⚠️ The LAST page's rate-limit state, not the first page's. Reporting the first was
            // reporting the budget as it stood before spending any of it — the freshest number
            // available — so the poller's own throttle never saw the limit being approached and
            // never held the endpoint back. A 429 on page nine was recorded as a success with
            // plenty left.
            StatusCode         = throttled ? latest.StatusCode : firstPage.StatusCode,
            TotalPages         = firstPage.TotalPages,
            Complete           = complete,
            RateLimitGroup     = latest.RateLimitGroup     ?? firstPage.RateLimitGroup,
            RateLimitRemaining = latest.RateLimitRemaining ?? firstPage.RateLimitRemaining,
            RateLimitLimit     = latest.RateLimitLimit     ?? firstPage.RateLimitLimit,
            ErrorLimitRemain   = latest.ErrorLimitRemain   ?? firstPage.ErrorLimitRemain,
            ErrorLimitReset    = latest.ErrorLimitReset    ?? firstPage.ErrorLimitReset,
            RetryAfterSeconds  = latest.RetryAfterSeconds  ?? firstPage.RetryAfterSeconds,
            Expires            = firstPage.Expires,
            LastModified       = firstPage.LastModified,
        };
    }

    // -----------------------------------------------------------------------
    // Authenticated write endpoints (POST / PUT) — used for Eve Mail
    // -----------------------------------------------------------------------

    /// <summary>
    /// Authenticated POST returning a typed response body.
    /// Returns (statusCode, data) — does not throw on non-2xx.
    /// </summary>
    internal async Task<(int StatusCode, T? Data)> PostAuthAsync<T>(
        long characterId, string path, object body, CancellationToken ct)
    {
        try
        {
            var token = await EnsureValidTokenAsync(characterId, ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            request.Content = JsonBody(body);

            HttpResponseMessage response;
            using (await AcquireSlotAsync(ct))
                response = await _http.SendAsync(request, ct);

            var statusCode = (int)response.StatusCode;
            T? data = default;
            if (response.IsSuccessStatusCode)
                data = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
            return (statusCode, data);
        }
        catch (OperationCanceledException) { throw; }
        catch { return (0, default); }
    }

    /// <summary>
    /// <see cref="PostAuthAsync{T}"/> with a corporation's own token — the asset names of a
    /// corporation's ships. Stands down while ESI is paused, as every corporation call does.
    /// </summary>
    internal async Task<(int StatusCode, T? Data)> PostCorpAuthAsync<T>(
        long corpId, string path, object body, CancellationToken ct)
    {
        if (IsErrorLimitBlocked) return (_serverOffline ? 503 : 420, default);
        try
        {
            var token = await EnsureValidCorpTokenAsync(corpId, ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            request.Content = JsonBody(body);

            HttpResponseMessage response;
            using (await AcquireSlotAsync(ct))
                response = await _http.SendAsync(request, ct);

            var statusCode = (int)response.StatusCode;
            T? data = default;
            if (response.IsSuccessStatusCode)
                data = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
            return (statusCode, data);
        }
        catch (OperationCanceledException) { throw; }
        catch { return (0, default); }
    }

    /// <summary>
    /// A JSON request body that declares its length.
    ///
    /// <para><b>⚠️ Not <c>JsonContent.Create</c>.</b> JsonContent cannot compute its length up
    /// front, so HttpClient sends it with <c>Transfer-Encoding: chunked</c> and no
    /// <c>Content-Length</c> — and ESI does not read a chunked request body. It answers as though
    /// nothing was sent at all: <c>'recipients' is required, 'subject' is required, 'body' is
    /// required, 'mail' is required</c>, naming every field of a payload that was in fact
    /// complete and correctly serialised.</para>
    ///
    /// <para>That cost an afternoon to find, because every symptom pointed at the payload. The
    /// same request from curl worked, which was the clue: curl sets Content-Length. Serialising
    /// to a string first does the same here.</para>
    ///
    /// <para>⚠️ Every authenticated POST and PUT must go through this. The app had exactly one
    /// such call when this was found — sending mail — so nothing else had ever exercised the
    /// path, and the next one added would have hit the same wall.</para>
    /// </summary>
    private static StringContent JsonBody(object body) =>
        new(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");

    /// <summary>
    /// Authenticated POST that keeps ESI's own explanation when it refuses.
    ///
    /// <para><b>⚠️ The error body is the whole point.</b> A bare status code says a request was
    /// rejected but not which part of it was wrong, and ESI always answers a 400 with
    /// <c>{"error": "..."}</c> naming the field. Discarding that turned a one-line diagnosis into
    /// an investigation — measured on the first mail a store ever tried to send.</para>
    /// </summary>
    internal async Task<(int StatusCode, string? Error, int? RateRemaining)> PostAuthRawAsync(
        long characterId, string path, object body, CancellationToken ct)
    {
        try
        {
            var token = await EnsureValidTokenAsync(characterId, ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            request.Content = JsonBody(body);

            HttpResponseMessage response;
            using (await AcquireSlotAsync(ct))
                response = await _http.SendAsync(request, ct);

            var statusCode = (int)response.StatusCode;

            // ⚠️ Read on every response, success or not. This is the only truthful figure for
            // what is left of the rate limit — an estimate kept locally cannot know what another
            // client on the same token has already spent.
            var remaining =
                response.Headers.TryGetValues("X-Ratelimit-Remaining", out var rv)
                && int.TryParse(rv.FirstOrDefault(), out var r) ? r : (int?)null;

            if (response.IsSuccessStatusCode) return (statusCode, null, remaining);

            // Capped: an error body is a sentence, and anything longer is a page of HTML from a
            // proxy that has no business filling the log.
            var text = await response.Content.ReadAsStringAsync(ct);
            return (statusCode, text.Length > 400 ? text[..400] : text, remaining);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return (0, ex.Message, null); }
    }

    /// <summary>Authenticated DELETE. Returns the status code, 0 when nothing was sent or the call failed.</summary>
    internal async Task<int> DeleteAuthAsync(long characterId, string path, CancellationToken ct)
    {
        try
        {
            var token = await EnsureValidTokenAsync(characterId, ct);
            using var request = new HttpRequestMessage(HttpMethod.Delete, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

            HttpResponseMessage response;
            using (await AcquireSlotAsync(ct))
                response = await _http.SendAsync(request, ct);
            return (int)response.StatusCode;
        }
        catch (OperationCanceledException) { throw; }
        catch { return 0; }
    }

    /// <summary>
    /// Authenticated PUT with JSON body. Returns true on 2xx.
    /// </summary>
    internal async Task<bool> PutAuthAsync(
        long characterId, string path, object body, CancellationToken ct)
    {
        try
        {
            var token = await EnsureValidTokenAsync(characterId, ct);
            using var request = new HttpRequestMessage(HttpMethod.Put, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            request.Content = JsonBody(body);

            HttpResponseMessage response;
            using (await AcquireSlotAsync(ct))
                response = await _http.SendAsync(request, ct);

            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private async Task<TokenSet> EnsureValidCorpTokenAsync(long corpId, CancellationToken ct)
    {
        if (_revokedCorps.TryGetValue(corpId, out var refused))
            throw new EsiTokenRevokedException("invalid_grant", refused.Why);
        if (!_corpTokens.TryGetValue(corpId, out var tokens))
            throw new EsiOwnerNotRegisteredException(
                $"No token registered for corporation {corpId}. Call RegisterCorporation() first.");

        if (tokens.IsExpired)
        {
            try { tokens = await _auth.RefreshAsync(tokens.RefreshToken, ct); }
            catch (EsiTokenRevokedException ex)
            {
                Revoke(_revokedCorps, _corpTokens, corpId, "corporation", ex);
                throw;
            }
            _corpTokens[corpId] = tokens;
            NotifyScopes(corpId, "corporation", tokens);
        }
        return tokens;
    }

    private async Task<TokenSet> EnsureValidTokenAsync(long characterId, CancellationToken ct)
    {
        if (_revokedCharacters.TryGetValue(characterId, out var refused))
            throw new EsiTokenRevokedException("invalid_grant", refused.Why);
        if (!_tokens.TryGetValue(characterId, out var tokens))
            throw new EsiOwnerNotRegisteredException(
                $"No token registered for character {characterId}. Call RegisterCharacter() or SetTokens() first.");

        if (tokens.IsExpired)
        {
            try { tokens = await _auth.RefreshAsync(tokens.RefreshToken, ct); }
            catch (EsiTokenRevokedException ex)
            {
                Revoke(_revokedCharacters, _tokens, characterId, "character", ex);
                throw;
            }
            _tokens[characterId] = tokens;
            NotifyScopes(characterId, "character", tokens);
        }
        return tokens;
    }

    /// <summary>
    /// Raised whenever a token is refreshed, carrying the scopes the new one actually holds.
    ///
    /// <para>A delegate rather than a database write because this class holds tokens in a
    /// dictionary and knows nothing about persistence — the same arrangement the killmail and
    /// mining hooks use. Wired up in <c>App.axaml.cs</c>.</para>
    ///
    /// <para>It exists so a character recorded before scopes were read honestly corrects itself.
    /// Tokens are refreshed lazily, on the first call after the roughly twenty-minute expiry, so
    /// every character in regular use is put right within the hour without anyone re-authorising
    /// anything.</para>
    ///
    /// <para>The refresh token the SSO handed back rides along. It has been the same one every
    /// time so far, but the OAuth contract allows a new one, and a rotated token this class held
    /// only in memory would be gone at the next start — the character silently unauthorised.</para>
    /// </summary>
    public Func<long, string, string[], string, Task>? AfterTokenRefreshed { get; set; }

    private void NotifyScopes(long ownerId, string ownerType, TokenSet tokens)
    {
        if (AfterTokenRefreshed is not { } hook) return;

        var scopes = JwtHelper.GetScopes(tokens.AccessToken);
        if (scopes.Length == 0) return;   // unreadable claim: leave the stored list alone

        // Fire-and-forget: a refresh happens on the path of an API call, and bookkeeping must
        // never delay or fail it. Errors are swallowed here for the same reason.
        _ = Task.Run(async () =>
        {
            try { await hook(ownerId, ownerType, scopes, tokens.RefreshToken); } catch { }
        });
    }

    /// <summary>
    /// Raised once when the SSO refuses an owner's refresh token, with the SSO's reason. Wired
    /// in <c>App.axaml.cs</c> to retire the token in the database — cleared, so every roster
    /// query that selects on it drops the owner — and to record why, so Settings and the status
    /// bar can say so. Like <see cref="AfterTokenRefreshed"/>, a delegate: this class does not
    /// know about persistence.
    /// </summary>
    public Func<long, string, string, Task>? TokenRevoked { get; set; }

    /// <summary>
    /// The same news for this process's own views, synchronously and before the database is
    /// touched: a Settings window that is open should change the moment the refusal lands, not
    /// after a reload. (ownerId, ownerType, reason.)
    /// </summary>
    public event Action<long, string, string>? OwnerRevoked;

    /// <summary>Owners this client has seen refused since it started. The status bar's cue to
    /// read the database again, which is where the count every client agrees on lives.</summary>
    public int RevokedThisSession => _revokedCharacters.Count + _revokedCorps.Count;

    /// <summary>
    /// Whether a registration should leave the stand-down in place. Only a DIFFERENT token
    /// lifts it: a re-authorisation always mints a new one. The same token again is a view
    /// model that loaded before the retire was written re-registering what it read — and an
    /// empty one is the retired row itself — and either would have sent the client back to
    /// the SSO with a token already refused, for another refusal and another log entry.
    /// </summary>
    private static bool StillRefused(ConcurrentDictionary<long, Refused> revoked, long ownerId, string refreshToken)
    {
        if (!revoked.TryGetValue(ownerId, out var r)) return false;
        if (refreshToken.Length == 0 || refreshToken == r.Token) return true;
        revoked.TryRemove(ownerId, out _);
        return false;
    }

    private void Revoke(ConcurrentDictionary<long, Refused> revoked, ConcurrentDictionary<long, TokenSet> tokens,
                        long ownerId, string ownerType, EsiTokenRevokedException ex)
    {
        // First refusal only: with several pollers sharing an owner, the second and later arrive
        // while the first is still being written up, and one entry per owner is the point.
        tokens.TryRemove(ownerId, out var dead);
        if (!revoked.TryAdd(ownerId, new Refused(dead?.RefreshToken ?? "", ex.Description))) return;

        OwnerRevoked?.Invoke(ownerId, ownerType, ex.Message);
        // ⚠️ Announced once the refusal is written: lists offering only working owners drop it,
        // on every client — this may be a headless worker nobody is looking at.
        if (TokenRevoked is not { } hook) { Services.DataChanges.Announce(Services.DataArea.Owners); return; }
        _ = Task.Run(async () =>
        {
            try { await hook(ownerId, ownerType, ex.Message); } catch { }
            Services.DataChanges.Announce(Services.DataArea.Owners);
        });
    }
}
