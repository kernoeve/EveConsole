using System.Collections.Concurrent;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using EveConsole.Services.Polling;
using ReactiveUI;

namespace EveConsole.Services;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public class EsiPollingService : ReactiveObject
{
    private readonly IServiceScopeFactory    _scopeFactory;
    private readonly EsiClient               _esi;
    private readonly ApiActivityLog          _log;
    private readonly AppErrorLogger          _errorLogger;
    private readonly KillMailService         _killMailService;
    private readonly EsiEndpoints            _endpoints;
    private readonly PollingState            _state;
    private readonly TimerSettingsService    _timerSettings;
    private readonly NetWorthService         _netWorth;

    private static readonly HashSet<string> s_netWorthCharEndpoints = [
        "char.wallet.balance", "char.industry.jobs", "char.orders.active", "char.assets", "char.contracts"
    ];
    private static readonly HashSet<string> s_netWorthCorpEndpoints = [
        "corp.wallet.balances", "corp.industry.jobs", "corp.orders.active", "corp.assets", "corp.contracts"
    ];

    public IReadOnlyList<EndpointInfo> CharacterEndpointInfos { get; private set; } = [];
    public IReadOnlyList<EndpointInfo> CorpEndpointInfos      { get; private set; } = [];

    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastCallTimes  = new();

    /// <summary>
    /// When the server said each cached response goes stale, by the same key as
    /// <see cref="_lastCallTimes"/>. Absent until an endpoint has answered once with an
    /// <c>Expires</c>, and absent permanently for anything that never sends one.
    /// </summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _expiresAt = new();

    /// <summary>
    /// How long after a cached copy lapses to wait before asking for the next one.
    ///
    /// <para>Small but not zero. Client and server clocks disagree by seconds, and an
    /// <c>Expires</c> that has only just passed by our reckoning may not have passed by theirs —
    /// which would spend a call to be handed the same copy and a stale expiry to wait on again.
    /// A few seconds of deliberate lateness costs nothing against a cache measured in minutes.</para>
    /// </summary>
    private static readonly TimeSpan ExpiryGrace = TimeSpan.FromSeconds(15);

    /// <summary>Never re-poll one key faster than this, whatever a header claims.</summary>
    /// <remarks>
    /// A guard against a hot loop, not a rate policy. An <c>Expires</c> already in the past —
    /// a clock far out of step, a malformed header, an error response — would otherwise make the
    /// endpoint due on every cycle.
    /// </remarks>
    private static readonly TimeSpan MinimumSpacing = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The longest expiry worth believing.
    /// </summary>
    /// <remarks>
    /// <para>⚠️ There was no limit at all, and one endpoint used it to stop for a year.
    /// /corporations/{id}/projects answers 200 with Expires exactly 365 days out for every
    /// corporation that actually has projects, so the Call Schedule tab read "next poll
    /// 1 September 2027" and that data simply stopped updating. The app was doing as it was told;
    /// nothing told it that some instructions are not worth obeying.</para>
    ///
    /// <para>⚠️ Past this the header is DISBELIEVED, not trimmed to it. Trimming half-obeys a
    /// value already judged wrong, and left corp projects six hours stale against an endpoint
    /// whose own configured cycle is sixty minutes. An expiry we do not believe should count for
    /// nothing at all, which means falling back to the interval exactly as for an endpoint that
    /// sends no expiry.</para>
    ///
    /// <para>Six hours, measured rather than picked: across the whole call log corp.projects is
    /// the only endpoint that has ever answered with a window beyond two hours, so this governs
    /// that one endpoint and leaves every other schedule alone. A genuinely long cache is still
    /// obeyed up to here, and revalidated by ETag above it — where the server offers one, which
    /// for this endpoint it does not.</para>
    /// </remarks>
    private static readonly TimeSpan LongestCredibleExpiry = TimeSpan.FromHours(6);

    /// <summary>
    /// Whether an endpoint is due.
    ///
    /// <para>The server's expiry wins where there is one, and the configured interval governs
    /// everything else. That is deliberate rather than a compromise: for a cached endpoint the
    /// cache <i>is</i> the rate limit, and no interval can beat it — polling on a clock of our
    /// own only changes where in the window the call lands, which is the whole problem. One
    /// call just after each lapse is both the freshest and the cheapest schedule there is.</para>
    ///
    /// <para>Taking the later of the two instead would keep the drift forever: a poll landing
    /// fifty minutes into a sixty-minute window sets the next one an hour out, by which point
    /// the cache has rolled again and the data is fifty minutes old — the same miss, every time.
    /// Re-phasing costs one short cycle, once.</para>
    /// </summary>
    private bool IsDue(string callKey, string endpointKey, int minCacheSeconds, int defaultInterval, DateTimeOffset now)
    {
        if (!_lastCallTimes.TryGetValue(callKey, out var lastCalled)) return true;

        DateTimeOffset? expires = _expiresAt.TryGetValue(callKey, out var e) ? e : null;
        var due = NextDueAt(endpointKey, minCacheSeconds, defaultInterval, lastCalled, expires);
        return due is null || now >= due.Value;
    }

    /// <summary>
    /// When an endpoint next becomes due, by the rule described above.
    ///
    /// <para>⚠️ Public because the schedule display needs the same answer, and used to work it
    /// out for itself as last-called plus the interval. That showed an hour's wait against a copy
    /// the server said would lapse in twenty-nine minutes, and made a manual poll look like it
    /// had pushed the next one an hour out when it had done nothing of the kind. One rule, asked
    /// twice, rather than two rules that agree only while nobody edits either.</para>
    ///
    /// <para>Null means never called, which is due now.</para>
    /// </summary>
    public DateTimeOffset? NextDueAt(string endpointKey, int minCacheSeconds, int defaultInterval,
                                     DateTimeOffset? lastCalled, DateTimeOffset? expiresAt)
    {
        if (lastCalled is not { } last) return null;

        var interval = TimeSpan.FromSeconds(_timerSettings.GetInterval(endpointKey, defaultInterval));

        // ⚠️ Grace and floor scale with the endpoint's own cache. Fifteen seconds of lateness is
        // nothing against an hourly cache and three whole copies of a five-second one, and a
        // sixty-second floor under a five-second endpoint is a schedule, not a guard: it held
        // location and ship to a call a minute, so a docked character read as in space for
        // most of one.
        var due = expiresAt.HasValue
            ? expiresAt.Value + GraceFor(minCacheSeconds)
            : last + interval;

        // ⚠️ Applied to the stored value at READ time rather than when it is written, so a record
        // already carrying an absurd expiry is corrected without anyone repairing rows. The
        // corporations stuck until 2027 come back on the next cycle.
        //
        // The horizon rises with a long configured interval, so an endpoint somebody set to poll
        // daily is not dragged forward to six hours by a header nobody believes either.
        var horizon = interval > LongestCredibleExpiry ? interval : LongestCredibleExpiry;
        if (expiresAt.HasValue && due > last + horizon) due = last + interval;

        // The hot-loop guard applies to the answer, not only to the interval branch: an expiry
        // already in the past would otherwise read as due on every cycle.
        var floor = last + FloorFor(minCacheSeconds);
        return due < floor ? floor : due;
    }

    /// <summary>A fifth of the cache, from one second up to <see cref="ExpiryGrace"/>.</summary>
    private static TimeSpan GraceFor(int minCacheSeconds)
        => TimeSpan.FromSeconds(Math.Clamp(minCacheSeconds * 0.2, 1, ExpiryGrace.TotalSeconds));

    /// <summary>The cache itself for a short one, <see cref="MinimumSpacing"/> for the rest.</summary>
    private static TimeSpan FloorFor(int minCacheSeconds)
        => TimeSpan.FromSeconds(Math.Clamp(minCacheSeconds, 1, MinimumSpacing.TotalSeconds));
    private readonly ConcurrentDictionary<string, GroupState>     _rateLimits     = new();
    private readonly ConcurrentDictionary<string, string>         _endpointGroups = new(); // endpoint→group

    /// <summary>
    /// When a specific endpoint may next be called, after it was refused.
    ///
    /// <para>⚠️ A safety net under the group-level block, because that one is conditional on a
    /// header. UpdateRateLimitState only recorded a block when the response carried
    /// X-Ratelimit-Group — so a 429 that arrived without it recorded nothing at all, the endpoint
    /// came due again on its ordinary interval, and was refused again. That is a refusal every
    /// cycle for as long as the condition lasts, which is precisely what corp killmails did for
    /// two days.</para>
    /// </summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset>  _endpointBlocks = new();

    // UTC ticks; 0 = not blocked. Written/read via Interlocked so parallel tasks see updates safely.
    private long _errorLimitBlockedUntilTicks;
    private CancellationTokenSource? _cts;
    private Task? _pollingTask;
    private Task? _sessionTask;

    private string _statusText = "Polling: Not started";
    public string StatusText
    {
        get => _statusText;
        private set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    private record GroupState(int Remaining, int Limit, DateTimeOffset? BlockedUntil);


    public EsiPollingService(IServiceScopeFactory scopeFactory, EsiClient esi, ApiActivityLog log, AppErrorLogger errorLogger,
        TimerSettingsService timerSettings, NetWorthService netWorth, KillMailService killMailService,
        EsiEndpoints endpoints, StructureLookup structures, PollingState state)
    {
        _scopeFactory    = scopeFactory;
        _esi             = esi;
        _log             = log;
        _errorLogger     = errorLogger;
        _timerSettings   = timerSettings;
        _netWorth        = netWorth;
        _killMailService = killMailService;
        _endpoints       = endpoints;
        _state           = state;
        Structures       = structures;
        Structures.Working += what => StatusText = what;
        CharacterEndpointInfos = [.. endpoints.Character.Select(EsiEndpoints.InfoOf)];
        CorpEndpointInfos      = [.. endpoints.Corporation.Select(EsiEndpoints.InfoOf)];
    }

    /// <summary>The structures' names and places, swept from this loop once an hour.</summary>
    public StructureLookup Structures { get; }

    // ── Lifecycle ────────────────────────────────────────────────────────────

    public void Start()
    {
        // ⚠️ Guarded. Without it a second Start overwrites _cts and abandons the first loop,
        // still running on a token nothing holds any more: two polling loops in one process,
        // doubling ESI traffic and racing each other's writes. That is the exact failure the
        // worker lease exists to prevent, and it would have been reachable from inside a single
        // client the moment the lease started driving Start.
        if (_cts is not null) return;

        _cts         = new CancellationTokenSource();
        _pollingTask = Task.Run(() => RunPollingLoopAsync(_cts.Token), _cts.Token);
        _sessionTask = Task.Run(() => RunSessionLoopAsync(_cts.Token), _cts.Token);
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync();
        if (_pollingTask is not null)
            try { await _pollingTask; } catch (OperationCanceledException) { }
        if (_sessionTask is not null)
            try { await _sessionTask; } catch (OperationCanceledException) { }
        _cts?.Dispose();
        _cts         = null;
        _pollingTask = null;
        _sessionTask = null;
        StatusText = "Polling: Stopped";
    }

    private async Task RunPollingLoopAsync(CancellationToken ct)
    {
        // ⚠️ Everything under this loop is background for the ESI gate — the character and corp
        // cycles, the kill mail fetch, the structure sweep — and may hold at most two of its
        // three HTTP slots, so whatever the user is clicking on is never queued behind a poll.
        // Marked here, once, rather than around each call: the mark flows down every await.
        // A UI-driven call into this same service arrives on the UI's own async chain and is
        // NOT covered by it, which is the intent — a "refresh now" is the user waiting.
        using var _ = EsiClient.Background();

        await LoadLastCallTimesAsync(ct);
        await LoadCharacterTokensAsync(ct);
        await LoadCorpTokensAsync(ct);
        StatusText = "Polling: Running";

        Structures.StartClock();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Tranquility down: every authenticated call would fail and spend
                // error-limit budget doing it. Idle instead of running the cycle. The
                // status check itself is a separate public endpoint on its own client,
                // so it keeps polling and will lift this on its own.
                if (_esi.ServerOffline)
                {
                    StatusText = "Polling: Paused — Tranquility is offline";
                    await Task.Delay(TimeSpan.FromSeconds(20), ct);
                    continue;
                }

                await Task.WhenAll(
                    RunOneCycleAsync(ct),
                    RunCorpCycleAsync(ct),
                    _killMailService.FetchMissingAsync(ct: ct));

                await Structures.SweepIfDueAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var msg = ex.Message;
                StatusText = $"Polling: Error — {msg[..Math.Min(60, msg.Length)]}";
                _errorLogger.Log("EsiPollingService", "RunPollingLoopAsync", ex);
            }

            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        }
    }

    private async Task RunOneCycleAsync(CancellationToken ct)
    {
        List<Character> characters;
        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            characters = await db.Characters
                .Where(c => c.RefreshToken != "")
                .AsNoTracking()
                .ToListAsync(ct);
            _piOff = await EveConsole.Services.Pi.PiCharacters.OffAsync(db, ct);
        }

        if (characters.Count == 0) return;

        foreach (var ch in characters)
            _state.PilotNames[ch.Id] = ch.Name;

        var now = DateTimeOffset.UtcNow;
        if (Interlocked.Read(ref _errorLimitBlockedUntilTicks) is var bt and > 0 && now.UtcTicks < bt)
            return;

        // Stagger character tasks — prevents simultaneous bursts at startup when all endpoints are due.
        await Task.WhenAll(characters.Select(async (ch, i) =>
        {
            if (i > 0) await Task.Delay(i * 200, ct);
            await ProcessCharacterAsync(ch, now, ct);
        }));
    }

    private const string PiLayoutsKey = "char.planets.layouts";

    /// <summary>Characters whose PI box is clear, re-read at the start of every cycle.</summary>
    private HashSet<long> _piOff = [];

    // Endpoints not worth re-polling while a character is logged off. ESI still
    // answers them when offline — it reports where the character logged off — so
    // each one is fetched ONCE per app run even for offline characters, giving every
    // alt a last-known position, and skipped thereafter until they log back in.
    // An idle account therefore costs one /online/ call a minute, not three calls
    // every ten seconds.
    private static readonly HashSet<string> s_onlineOnlyEndpoints =
        ["char.location", "char.ship"];

    /// <summary>
    /// Raised, with the character id, once a pass has seen that character go from docked to in
    /// space — after the pass, not at the moment the location poll noticed, so the ship poll
    /// that follows it by half a second has had its turn and an alarm reads the hull they are
    /// actually in. What lets an undock alarm fire within a second of the poll instead of at
    /// its own next interval.
    /// </summary>
    public event Action<long>? CharacterUndocked;

    /// <summary>
    /// Raised, with the character id, once a pass has seen that character change system or
    /// undock — after the pass, like <see cref="CharacterUndocked"/>. What lets an intel alarm
    /// drawn around characters look again the moment what it watches has moved.
    /// </summary>
    public event Action<long>? CharacterMoved;

    /// <summary>Raised, with the endpoint key, after every successful poll of a character or
    /// corporation endpoint. What lets the fulfilment pass run the moment jobs, contracts or
    /// assets have arrived rather than at its own next interval.</summary>
    public event Action<string>? EndpointPolled;

    private void Polled(string endpointKey)
    {
        if (EndpointPolled is not { } handler) return;
        try { handler(endpointKey); }
        catch (Exception ex) { _errorLogger.Log("EsiPollingService", $"after {endpointKey}", ex); }
    }

    private async Task ProcessCharacterAsync(Character character, DateTimeOffset now, CancellationToken ct)
    {
        var netWorthDirty = false;

        foreach (var ep in _endpoints.Character)
        {
            ct.ThrowIfCancellationRequested();

            // The session lane's, on its own clock — see RunSessionLoopAsync.
            if (s_sessionEndpoints.Contains(ep.Key)) continue;

            // Re-check global error limit — a parallel task may have tripped it since cycle start.
            if (ErrorLimited()) return;

            var result = await CallEndpointAsync(character, ep, now, ct);
            if (result is null) continue;

            if (result.Success && s_netWorthCharEndpoints.Contains(ep.Key))
                netWorthDirty = true;

            await Task.Delay(500, ct);
        }

        if (netWorthDirty)
            _ = _netWorth.RecalculateAsync(character.Id, "character", ct);

        RaiseUndockIfSeen(character.Id);
    }

    /// <summary>
    /// One endpoint for one character, if it is due and allowed: the call, its record, its log
    /// line and the rate-limit bookkeeping. Null when nothing was called — not due, a scope the
    /// token lacks, an offline character already fixed once, or a block still standing.
    /// </summary>
    private async Task<PollingResult?> CallEndpointAsync(Character character, PolledEndpoint ep, DateTimeOffset now, CancellationToken ct)
    {
        if (EsiEndpoints.CharacterScopes.TryGetValue(ep.Key, out var reqScope) && !character.HasScope(reqScope))
            return null;

        // A character whose PI box is clear is not in the PI tool: no layouts are read for it,
        // and skipping here, before the call, keeps it out of the activity log too.
        if (ep.Key == PiLayoutsKey && _piOff.Contains(character.Id))
            return null;

        // Skip before the call so no API-activity record is written for a request that was
        // never made. Offline characters still get one fix per app run so their last-known
        // location and ship are recorded.
        if (s_onlineOnlyEndpoints.Contains(ep.Key)
            && _state.Online.TryGetValue(character.Id, out var isOnline) && !isOnline
            && _state.OfflineFixTaken.ContainsKey((character.Id, ep.Key)))
            return null;

        var callKey = $"{ep.Key}:{character.Id}:character";

        if (!IsDue(callKey, ep.Key, ep.MinCacheSeconds, ep.DefaultIntervalSeconds, now))
            return null;

        if (_endpointGroups.TryGetValue(ep.Key, out var groupName) &&
            _rateLimits.TryGetValue(groupName, out var gs) &&
            gs.BlockedUntil.HasValue && now < gs.BlockedUntil.Value)
            return null;

        // And the endpoint's own block, which is set whether or not the refusal named a group.
        if (_endpointBlocks.TryGetValue(ep.Key, out var until) && now < until)
            return null;

        // Standing down — Tranquility offline, or the error budget spent. The cycle carries on
        // through its list at no cost, and every call it would have made is still due afterwards.
        if (ErrorLimited() || _esi.ServerOffline) return null;

        using var scope  = _scopeFactory.CreateScope();
        var callDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var name = _state.PilotNames.TryGetValue(character.Id, out var n) ? n : character.Id.ToString();
        using var handle = _log.StartCall(name, ep.Key);

        PollingResult result;
        try
        {
            result = await ep.Handler(character.Id, callDb, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            result = new PollingResult(false, 0, ex.InnerException?.Message ?? ex.Message);
            _errorLogger.Log("EsiPollingService", $"{ep.Key}:{character.Id}", ex);
        }

        // Never sent — the client is standing down — so nothing happened worth recording: not an
        // error, not the endpoint's last call, not a schedule advanced. It is still owed, and the
        // handle's disposal takes it off the in-progress list without an entry in the log.
        if (result.NotSent) return result;

        var callTime = DateTimeOffset.UtcNow;
        _lastCallTimes[callKey] = callTime;
        RecordExpiry(callKey, result);
        await PersistCallRecordAsync(character.Id, "character", ep.Key, callTime, result.StatusCode,
                                     result.Expires, _state.ETagFor(callKey), ct);

        UpdateRateLimitState(ep.Key, result);
        handle.Complete(result.Success, result.StatusCode, result.ErrorMessage);
        if (result.Success) Polled(ep.Key);

        if (!result.Success && result.StatusCode > 0)
            _errorLogger.Log("EsiPollingService", $"{ep.Key}:{character.Id}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                $"HTTP {result.StatusCode}", result.ErrorMessage);

        if (result.Success && s_onlineOnlyEndpoints.Contains(ep.Key))
            _state.OfflineFixTaken[(character.Id, ep.Key)] = true;

        return result;
    }

    private bool ErrorLimited()
        => Interlocked.Read(ref _errorLimitBlockedUntilTicks) is var bt and > 0 && DateTimeOffset.UtcNow.UtcTicks < bt;

    /// <summary>Fires <see cref="CharacterUndocked"/> and <see cref="CharacterMoved"/> once for a
    /// pass that saw the undock or the move — after the pass, so the ship poll that follows the
    /// location poll has had its turn.</summary>
    private void RaiseUndockIfSeen(long characterId)
    {
        if (_state.UndockSeen.TryRemove(characterId, out _) && CharacterUndocked is { } undocked)
        {
            try { undocked(characterId); }
            catch (Exception ex) { _errorLogger.Log("EsiPollingService", $"undock of {characterId}", ex); }
        }
        if (_state.MoveSeen.TryRemove(characterId, out _) && CharacterMoved is { } moved)
        {
            try { moved(characterId); }
            catch (Exception ex) { _errorLogger.Log("EsiPollingService", $"move of {characterId}", ex); }
        }
    }

    // ── The session lane ──────────────────────────────────────────────────────
    //
    // ⚠️ Online, location and ship on their own clock. They used to sit at the end of the main
    // cycle's endpoint list, behind its ten-second sleep and half a second of pacing after every
    // other call — and the due rule's sixty-second floor, a hot-loop guard sized for hourly
    // endpoints, held each of them to about one call a minute besides. So a character who had
    // docked read as in space for the best part of a minute, and the wake-up call for a
    // freighter on a tether went off after its pilot was safely inside. ESI caches these three
    // for five seconds (sixty for online); asked a second after each copy lapses they are as
    // fresh as ESI allows, and cheap: two small calls per online character every six seconds.

    private static readonly HashSet<string> s_sessionEndpoints = ["char.online", "char.location", "char.ship"];
    private static readonly TimeSpan SessionTick        = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SessionRosterEvery = TimeSpan.FromSeconds(30);

    private async Task RunSessionLoopAsync(CancellationToken ct)
    {
        var lane     = _endpoints.Character.Where(e => s_sessionEndpoints.Contains(e.Key)).ToList();
        var roster   = new List<Character>();
        var rosterAt = DateTimeOffset.MinValue;

        using var timer = new PeriodicTimer(SessionTick);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!_esi.ServerOffline && !ErrorLimited())
                {
                    var now = DateTimeOffset.UtcNow;
                    if (now - rosterAt >= SessionRosterEvery)
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                        roster = await db.Characters.Where(c => c.RefreshToken != "").AsNoTracking().ToListAsync(ct);
                        foreach (var ch in roster) _state.PilotNames[ch.Id] = ch.Name;
                        rosterAt = now;
                    }

                    // Characters side by side; within one, online first so the gate below it
                    // reads this tick's answer, then location, then ship.
                    await Task.WhenAll(roster.Select(async ch =>
                    {
                        foreach (var ep in lane)
                        {
                            ct.ThrowIfCancellationRequested();
                            await CallEndpointAsync(ch, ep, now, ct);
                        }
                        RaiseUndockIfSeen(ch.Id);
                    }));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _errorLogger.Log("EsiPollingService", "RunSessionLoopAsync", ex);
            }

            try { await timer.WaitForNextTickAsync(ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    // ── DB helpers ───────────────────────────────────────────────────────────

    // Clears in-memory last-call timestamps for the given endpoint key across all owners.
    // The next poll cycle will treat the endpoint as never-run and fire it immediately.
    public void ResetCallTime(string endpointKey)
    {
        var prefix = endpointKey + ":";
        foreach (var key in _lastCallTimes.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            _lastCallTimes.TryRemove(key, out _);

        // The stored expiry has to go too. Left in place it would hold the endpoint back until
        // the server's window lapses, which is exactly what a reset is asking to bypass.
        foreach (var key in _expiresAt.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            _expiresAt.TryRemove(key, out _);
    }

    /// <summary>
    /// Keeps the expiry a successful call reported, and drops it when one fails.
    ///
    /// <para>Dropped on failure because a 4xx or 5xx carries no useful expiry, and holding the
    /// previous one would park the endpoint until a window that has nothing to do with the
    /// error. Without a stored expiry the configured interval takes over, which is the right
    /// retry behaviour.</para>
    /// </summary>
    private void RecordExpiry(string callKey, PollingResult result)
    {
        if (result.Success && result.Expires is { } e) _expiresAt[callKey] = e;
        else                                           _expiresAt.TryRemove(callKey, out _);

        // ⚠️ Kept on a 304 as well as a 200. A revalidation that answers "unchanged" usually
        // repeats the same ETag, but it is not obliged to send one at all, and dropping ours on
        // an absent header would turn every later call back into a full download.
        if (result.ETag is { Length: > 0 } tag) _state.KeepETag(callKey, tag);
    }

    private async Task LoadLastCallTimesAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var records = await db.EsiCallRecords.AsNoTracking().ToListAsync(ct);
        foreach (var r in records)
        {
            var key = $"{r.Endpoint}:{r.OwnerId}:{r.OwnerType}";
            _lastCallTimes[key] = r.LastCalledAt;

            // Survives a restart, so the app comes back already in phase with the server rather
            // than re-learning every schedule from a cold poll of everything.
            if (r.ExpiresAt is { } e) _expiresAt[key] = e;
            if (r.ETag is { Length: > 0 } t) _state.KeepETag(key, t);
        }
    }

    private async Task PersistCallRecordAsync(
        long ownerId, string ownerType, string endpoint,
        DateTimeOffset calledAt, int statusCode, DateTimeOffset? expiresAt, string? etag,
        CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var existing = await db.EsiCallRecords
            .FindAsync([ownerId, ownerType, endpoint], ct);

        if (existing is null)
        {
            db.EsiCallRecords.Add(new ApiCallRecord
            {
                OwnerId        = ownerId,
                OwnerType      = ownerType,
                Endpoint       = endpoint,
                LastCalledAt   = calledAt,
                LastStatusCode = statusCode,
                ExpiresAt      = expiresAt,
                ETag           = etag,
            });
        }
        else
        {
            existing.LastCalledAt   = calledAt;
            existing.LastStatusCode = statusCode;
            existing.ExpiresAt      = expiresAt;

            // ⚠️ Only when we have one. Overwriting a good ETag with null on a call that did
            // not carry one would quietly disable revalidation for that endpoint.
            if (etag is { Length: > 0 }) existing.ETag = etag;
        }

        await db.SaveChangesAsync(ct);
    }

    private void UpdateRateLimitState(string endpointKey, PollingResult result)
    {
        // ⚠️ Outside the group check below, and that is the whole point of it being here. A refusal
        // is a refusal whether or not the response troubled to say which group it belonged to.
        if (result.StatusCode is 420 or 429)
        {
            var wait = result.RetryAfterSeconds ?? result.ErrorLimitReset ?? 60;
            _endpointBlocks[endpointKey] = DateTimeOffset.UtcNow.AddSeconds(wait);
        }
        else
        {
            _endpointBlocks.TryRemove(endpointKey, out _);
        }

        if (result.RateLimitGroup is not null)
        {
            _endpointGroups[endpointKey] = result.RateLimitGroup;

            DateTimeOffset? blockedUntil = null;
            if (result.StatusCode is 420 or 429)
            {
                var waitSecs = result.RetryAfterSeconds ?? result.ErrorLimitReset ?? 60;
                blockedUntil = DateTimeOffset.UtcNow.AddSeconds(waitSecs);
            }

            _rateLimits[result.RateLimitGroup] = new GroupState(
                result.RateLimitRemaining ?? 0,
                100,
                blockedUntil);
        }

        // Global ESI error limit — Interlocked so all parallel polling tasks see the block immediately.
        if (result.StatusCode == 420)
        {
            // Error limit exhausted — block for the full reset window plus a small buffer.
            var resetSecs = result.ErrorLimitReset ?? 30;
            Interlocked.Exchange(ref _errorLimitBlockedUntilTicks,
                DateTimeOffset.UtcNow.AddSeconds(resetSecs + 1).UtcTicks);
        }
        else if (result.ErrorLimitRemain.HasValue && result.ErrorLimitRemain.Value < 20 &&
                 result.ErrorLimitReset.HasValue)
        {
            // Pre-emptively throttle when approaching the error limit.
            Interlocked.Exchange(ref _errorLimitBlockedUntilTicks,
                DateTimeOffset.UtcNow.AddSeconds(result.ErrorLimitReset.Value).UtcTicks);
        }
        else if (result.ErrorLimitRemain.HasValue && result.ErrorLimitRemain.Value > 30)
        {
            Interlocked.Exchange(ref _errorLimitBlockedUntilTicks, 0L);
        }
    }

    // ── Token loading ────────────────────────────────────────────────────────

    private async Task LoadCharacterTokensAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var chars = await db.Characters
            .Where(c => c.RefreshToken != "")
            .AsNoTracking()
            .ToListAsync(ct);

        foreach (var ch in chars)
            _esi.RegisterCharacter(ch.Id, ch.RefreshToken);
    }

    private async Task LoadCorpTokensAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var corps = await db.Corporations
            .Where(c => c.RefreshToken != "")
            .AsNoTracking()
            .ToListAsync(ct);

        foreach (var corp in corps)
            _esi.RegisterCorporation(corp.Id, corp.RefreshToken);
    }

    // ── Corp polling cycle ───────────────────────────────────────────────────

    private async Task RunCorpCycleAsync(CancellationToken ct)
    {
        List<Corporation> corps;
        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            corps = await db.Corporations
                .Where(c => c.RefreshToken != "")
                .AsNoTracking()
                .ToListAsync(ct);
        }

        if (corps.Count == 0) return;

        var now = DateTimeOffset.UtcNow;
        if (Interlocked.Read(ref _errorLimitBlockedUntilTicks) is var bt and > 0 && now.UtcTicks < bt)
            return;

        // Stagger corp tasks — prevents simultaneous bursts at startup.
        await Task.WhenAll(corps.Select(async (corp, i) =>
        {
            if (i > 0) await Task.Delay(i * 300, ct);
            await ProcessCorpAsync(corp, now, ct);
        }));
    }

    private async Task ProcessCorpAsync(Corporation corp, DateTimeOffset now, CancellationToken ct)
    {
        var netWorthDirty = false;

        // Endpoints the auth character has no role to poll — skipped so we stop hammering them.
        var denied = EsiEndpoints.ParseDenied(corp.DeniedEndpoints);

        foreach (var ep in _endpoints.Corporation)
        {
            ct.ThrowIfCancellationRequested();
            if (_esi.ServerOffline) break;   // standing down; the rest of the cycle is still due afterwards

            if (denied.Contains(ep.Key))
                continue;

            var callKey = $"{ep.Key}:{corp.Id}:corporation";

            if (!IsDue(callKey, ep.Key, ep.MinCacheSeconds, ep.DefaultIntervalSeconds, now))
                continue;

            if (_endpointGroups.TryGetValue(ep.Key, out var groupName) &&
                _rateLimits.TryGetValue(groupName, out var gs) &&
                gs.BlockedUntil.HasValue && now < gs.BlockedUntil.Value)
                continue;

            // Re-check global error limit — a parallel task may have tripped it since cycle start.
            if (Interlocked.Read(ref _errorLimitBlockedUntilTicks) is var bt and > 0 && DateTimeOffset.UtcNow.UtcTicks < bt)
                return;

            using var scope  = _scopeFactory.CreateScope();
            var callDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            using var handle = _log.StartCall(corp.Name, ep.Key);

            PollingResult result;
            try
            {
                result = await ep.Handler(corp.Id, callDb, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                result = new PollingResult(false, 0, ex.InnerException?.Message ?? ex.Message);
                _errorLogger.Log("EsiPollingService", $"{ep.Key}:{corp.Id}", ex);
            }

            if (result.NotSent) continue;   // standing down: nothing happened, and the call is still owed

            var callTime = DateTimeOffset.UtcNow;
            _lastCallTimes[callKey] = callTime;
            RecordExpiry(callKey, result);
            await PersistCallRecordAsync(corp.Id, "corporation", ep.Key, callTime, result.StatusCode,
                                         result.Expires, _state.ETagFor(callKey), ct);

            UpdateRateLimitState(ep.Key, result);
            handle.Complete(result.Success, result.StatusCode, result.ErrorMessage);
            if (result.Success) Polled(ep.Key);

            if (!result.Success && result.StatusCode > 0)
                _errorLogger.Log("EsiPollingService", $"{ep.Key}:{corp.Id}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                    $"HTTP {result.StatusCode}", result.ErrorMessage);

            // Self-heal: a role-denied 403 means the auth char can't reach this endpoint — record
            // it so this and future cycles skip the call instead of re-tripping the same 403.
            if (EsiEndpoints.IsRoleDenied(result.StatusCode, result.ErrorMessage) && denied.Add(ep.Key))
            {
                corp.DeniedEndpoints = string.Join(',', denied.OrderBy(k => k, StringComparer.Ordinal));
                var csv = corp.DeniedEndpoints;
                await callDb.Corporations.Where(c => c.Id == corp.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.DeniedEndpoints, csv), ct);
            }

            if (result.Success && s_netWorthCorpEndpoints.Contains(ep.Key))
                netWorthDirty = true;

            await Task.Delay(500, ct);
        }

        if (netWorthDirty)
            _ = _netWorth.RecalculateAsync(corp.Id, "corporation", ct);
    }

}
