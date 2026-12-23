using System.Collections.Concurrent;
using System.Text.Json;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.Services;

public record PollingResult(
    bool    Success,
    int     StatusCode,
    string? ErrorMessage       = null,
    string? RateLimitGroup     = null,
    int?    RateLimitRemaining = null,
    int?    RetryAfterSeconds  = null,
    int?    ErrorLimitRemain   = null,
    int?    ErrorLimitReset    = null,
    /// <summary>When the server says its copy goes stale. Drives when this is next polled.</summary>
    DateTimeOffset? Expires    = null,
    /// <summary>The server's ETag, sent back as If-None-Match on the next call.</summary>
    string? ETag               = null,
    /// <summary>No request was made: the client was standing down. Not logged, not recorded, still owed.</summary>
    bool    NotSent            = false);

public record EndpointInfo(string Key, string DisplayName, int MinSeconds, int DefaultSeconds);

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public class EsiPollingService : ReactiveObject
{
    private readonly IServiceScopeFactory    _scopeFactory;
    private readonly EsiClient               _esi;
    private readonly ApiActivityLog          _log;
    private readonly AppErrorLogger          _errorLogger;
    private readonly KillMailService         _killMailService;
    private readonly TimerSettingsService    _timerSettings;
    private readonly NetWorthService         _netWorth;
    private readonly AppPreferencesService   _prefs;
    private readonly EveMailService          _mailService;
    private readonly StructureSyncService    _structureSync;
    private readonly IndyStructureLinkService _indyLink;
    private readonly EveRefStructureService   _eveRefStructures;
    private readonly EveConsole.Services.Pi.PiService _pi;
    private readonly AssetActivity _assetActivity;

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
    private readonly ConcurrentDictionary<long, string>           _charNames      = new();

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

    private record EndpointDef(
        string Key,
        int    MinCacheSeconds,
        int    DefaultIntervalSeconds,
        Func<long, AppDbContext, CancellationToken, Task<PollingResult>> Handler);

    private readonly List<EndpointDef> _characterEndpoints;
    private readonly List<EndpointDef> _corpEndpoints;

    private static readonly Dictionary<string, string> s_displayNames = new()
    {
        ["char.skills"]           = DataText.EndpointSkills,
        ["char.skillqueue"]       = DataText.EndpointSkillQueue,
        ["char.wallet.balance"]   = DataText.EndpointWalletBalance,
        ["char.wallet.journal"]   = DataText.EndpointWalletJournal,
        ["char.wallet.txns"]      = DataText.EndpointWalletTransactions,
        ["char.industry.jobs"]    = DataText.EndpointIndustryJobs,
        ["char.orders.active"]    = DataText.EndpointActiveOrders,
        ["char.orders.history"]   = DataText.EndpointOrderHistory,
        ["char.assets"]           = DataText.EndpointAssets,
        ["char.blueprints"]       = DataText.EndpointBlueprints,
        ["char.contracts"]        = DataText.EndpointContracts,
        ["char.attributes"]       = DataText.EndpointAttributes,
        ["char.clones"]           = DataText.EndpointClones,
        ["char.implants"]         = DataText.EndpointImplants,
        ["char.fatigue"]          = DataText.EndpointJumpFatigue,
        ["char.mining"]           = DataText.EndpointMiningLedger,
        ["char.notifications"]    = DataText.EndpointNotifications,
        ["char.contacts"]         = DataText.EndpointContacts,
        ["char.killmails"]        = DataText.EndpointKillMails,
        ["char.planets"]          = DataText.EndpointPlanetaryInteraction,
        ["char.planets.layouts"]  = DataText.EndpointColonyLayouts,
        ["char.agents_research"]  = DataText.EndpointAgentResearch,
        ["char.loyalty"]          = DataText.EndpointLoyaltyPoints,
        ["char.medals"]           = DataText.EndpointMedals,
        ["char.standings"]        = DataText.EndpointStandings,
        ["char.titles"]           = DataText.EndpointTitles,
        ["char.roles"]            = DataText.EndpointRoles,
        ["char.fittings"]         = DataText.EndpointFittings,
        ["char.mail"]             = DataText.EndpointEveMail,
        ["char.online"]           = DataText.EndpointOnlineStatus,
        ["char.location"]         = DataText.EndpointLocation,
        ["char.ship"]             = DataText.EndpointCurrentShip,
        ["corp.wallet.balances"]  = DataText.EndpointWalletBalances,
        ["corp.divisions"]        = DataText.EndpointDivisions,
        ["corp.wallet.journal"]   = DataText.EndpointWalletJournal,
        ["corp.wallet.txns"]      = DataText.EndpointWalletTransactions,
        ["corp.industry.jobs"]    = DataText.EndpointIndustryJobs,
        ["corp.orders.active"]    = DataText.EndpointActiveOrders,
        ["corp.orders.history"]   = DataText.EndpointOrderHistory,
        ["corp.assets"]           = DataText.EndpointAssets,
        ["corp.blueprints"]       = DataText.EndpointBlueprints,
        ["corp.contracts"]        = DataText.EndpointContracts,
        ["corp.contacts"]         = DataText.EndpointContacts,
        ["corp.killmails"]        = DataText.EndpointKillMails,
        ["corp.standings"]        = DataText.EndpointStandings,
        ["corp.structures"]       = DataText.EndpointStructures,
        ["corp.starbases"]        = DataText.EndpointStarbases,
        ["corp.skyhooks"]         = DataText.EndpointSkyhooks,
        ["char.mercdens"]         = DataText.EndpointMercenaryDens,
        ["char.mercops"]          = DataText.EndpointMercenaryOperations,
        ["corp.facilities"]       = DataText.EndpointFacilities,
        ["corp.members"]          = DataText.EndpointMembers,
        ["corp.membertracking"]   = DataText.EndpointMemberTracking,
        ["corp.roles"]            = DataText.EndpointRoles,
        ["corp.titles"]           = DataText.EndpointTitles,
        ["corp.medals"]           = DataText.EndpointMedals,
        ["corp.projects"]           = DataText.EndpointCorpProjects,
        ["corp.mining.extractions"] = DataText.EndpointMiningExtractions,
        ["corp.mining.observers"]   = DataText.EndpointMiningObservers,
        ["market.refresh"]        = DataText.EndpointMarketPriceRefresh,
        ["build.costs"]           = DataText.EndpointBuildCostCalculation,
        ["contract.public"]       = DataText.EndpointPublicContracts,
        ["contract.items"]        = DataText.EndpointContractItems,
    };

    public EsiPollingService(IServiceScopeFactory scopeFactory, EsiClient esi, ApiActivityLog log, AppErrorLogger errorLogger, TimerSettingsService timerSettings, NetWorthService netWorth, KillMailService killMailService, AppPreferencesService prefs, EveMailService mailService, StructureSyncService structureSync, IndyStructureLinkService indyLink, EveRefStructureService eveRefStructures, EveConsole.Services.Pi.PiService pi, AssetActivity assetActivity)
    {
        _scopeFactory       = scopeFactory;
        _esi                = esi;
        _log                = log;
        _errorLogger        = errorLogger;
        _timerSettings      = timerSettings;
        _netWorth           = netWorth;
        _killMailService    = killMailService;
        _prefs              = prefs;
        _mailService        = mailService;
        _structureSync      = structureSync;
        _indyLink           = indyLink;
        _eveRefStructures   = eveRefStructures;
        _pi                 = pi;
        _assetActivity      = assetActivity;
        _characterEndpoints = BuildEndpoints();
        _corpEndpoints      = BuildCorpEndpoints();
        CharacterEndpointInfos = _characterEndpoints
            .Select(e => new EndpointInfo(e.Key, s_displayNames.GetValueOrDefault(e.Key, e.Key), e.MinCacheSeconds, e.DefaultIntervalSeconds))
            .ToList();
        CorpEndpointInfos = _corpEndpoints
            .Select(e => new EndpointInfo(e.Key, s_displayNames.GetValueOrDefault(e.Key, e.Key), e.MinCacheSeconds, e.DefaultIntervalSeconds))
            .ToList();
    }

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

    // ── Main loop ────────────────────────────────────────────────────────────

    // Full structure sweep (all location-ID sources + nearest-celestial backfill) cadence. The
    // per-poll asset resolution (FetchAssetsAsync) keeps asset structures current continuously; this
    // periodic sweep folds in contracts, market, wallet, and industry, and re-checks structures whose
    // 30-day freshness has lapsed (catching unanchors → 404 → Unanchored status).
    private static readonly TimeSpan StructureSweepInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// How long after startup the first sweep runs. Short, because an hour of uptime before the
    /// app notices a structure is a long time to sit waiting — but not zero: the first poll cycle
    /// should land first, so the sweep has the new assets and contracts to work from and is not
    /// competing with the busiest moment of startup.
    /// </summary>
    private static readonly TimeSpan StructureSweepStartupDelay = TimeSpan.FromMinutes(3);

    private DateTimeOffset _lastStructureSweepUtc = DateTimeOffset.MinValue;

    // ── Structure sweep, reported to Background Processes ────────────────────
    // Structure work runs as a side task of the polling loop rather than as a declared endpoint,
    // so it appears in neither the call schedule nor the activity log except during the brief
    // bursts when it is actually resolving. These make it visible.

    private DateTimeOffset? _structureSweepAt;
    /// <summary>When the structure sweep last completed. Null before the first one.</summary>
    public DateTimeOffset? StructureSweepAt
    {
        get => _structureSweepAt;
        private set => this.RaiseAndSetIfChanged(ref _structureSweepAt, value);
    }

    /// <summary>When the next loop-driven sweep is due.</summary>
    public DateTimeOffset StructureSweepNextAt => _lastStructureSweepUtc == DateTimeOffset.MinValue
        ? DateTimeOffset.UtcNow
        : _lastStructureSweepUtc + StructureSweepInterval;

    private string _structureSweepSummary = DataText.StructureSweepNotRun;
    public string StructureSweepSummary
    {
        get => _structureSweepSummary;
        private set => this.RaiseAndSetIfChanged(ref _structureSweepSummary, value);
    }

    private string _publicStructureSummary = DataText.NotRunYet;
    public string PublicStructureSummary
    {
        get => _publicStructureSummary;
        private set => this.RaiseAndSetIfChanged(ref _publicStructureSummary, value);
    }

    private bool _structureSweepRunning;
    public bool StructureSweepRunning
    {
        get => _structureSweepRunning;
        private set => this.RaiseAndSetIfChanged(ref _structureSweepRunning, value);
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

        // ⚠️ Backdated so the first sweep is due StructureSweepStartupDelay from now, not a full
        // hour. This used to be set to UtcNow with a comment claiming the app kicked a sweep at
        // startup — nothing did, so a fresh launch went an hour before noticing any new structure.
        _lastStructureSweepUtc =
            DateTimeOffset.UtcNow - StructureSweepInterval + StructureSweepStartupDelay;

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

                if (DateTimeOffset.UtcNow - _lastStructureSweepUtc >= StructureSweepInterval)
                {
                    _lastStructureSweepUtc = DateTimeOffset.UtcNow;
                    await ForceResolveStructureNamesAsync(ct);
                }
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
            _charNames[ch.Id] = ch.Name;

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

    // Character endpoints that need a scope beyond the base set. A token authorized before the
    // scope existed won't have it, so we skip the call instead of 401ing on it every cycle —
    // the character must be re-added to grant the scope.
    private static readonly Dictionary<string, string> s_charEndpointScopes = new()
    {
        ["char.roles"]    = "esi-characters.read_corporation_roles.v1",
        ["char.online"]   = "esi-location.read_online.v1",
        ["char.location"] = "esi-location.read_location.v1",
        ["char.ship"]     = "esi-location.read_ship_type.v1",
        // Both PI calls: the colony list and each colony's layout.
        ["char.planets"]         = "esi-planets.manage_planets.v1",
        ["char.planets.layouts"] = "esi-planets.manage_planets.v1",
        ["char.mercdens"]        = "esi-structures.read_character.v1",
        ["char.mercops"]         = "esi-activities.read_character.v1",
    };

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

    private readonly ConcurrentDictionary<long, bool> _onlineState = new();

    // (characterId, endpointKey) pairs already fetched since startup.
    private readonly ConcurrentDictionary<(long, string), bool> _offlineFixTaken = new();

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

    private readonly ConcurrentDictionary<long, bool> _undockSeen = new();
    private readonly ConcurrentDictionary<long, bool> _moveSeen   = new();

    private async Task ProcessCharacterAsync(Character character, DateTimeOffset now, CancellationToken ct)
    {
        var netWorthDirty = false;

        foreach (var ep in _characterEndpoints)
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
    private async Task<PollingResult?> CallEndpointAsync(Character character, EndpointDef ep, DateTimeOffset now, CancellationToken ct)
    {
        if (s_charEndpointScopes.TryGetValue(ep.Key, out var reqScope) && !character.HasScope(reqScope))
            return null;

        // A character whose PI box is clear is not in the PI tool: no layouts are read for it,
        // and skipping here, before the call, keeps it out of the activity log too.
        if (ep.Key == PiLayoutsKey && _piOff.Contains(character.Id))
            return null;

        // Skip before the call so no API-activity record is written for a request that was
        // never made. Offline characters still get one fix per app run so their last-known
        // location and ship are recorded.
        if (s_onlineOnlyEndpoints.Contains(ep.Key)
            && _onlineState.TryGetValue(character.Id, out var isOnline) && !isOnline
            && _offlineFixTaken.ContainsKey((character.Id, ep.Key)))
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

        var name = _charNames.TryGetValue(character.Id, out var n) ? n : character.Id.ToString();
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
                                     result.Expires, ETagFor(callKey), ct);

        UpdateRateLimitState(ep.Key, result);
        handle.Complete(result.Success, result.StatusCode, result.ErrorMessage);
        if (result.Success) Polled(ep.Key);

        if (!result.Success && result.StatusCode > 0)
            _errorLogger.Log("EsiPollingService", $"{ep.Key}:{character.Id}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                $"HTTP {result.StatusCode}", result.ErrorMessage);

        if (result.Success && s_onlineOnlyEndpoints.Contains(ep.Key))
            _offlineFixTaken[(character.Id, ep.Key)] = true;

        return result;
    }

    private bool ErrorLimited()
        => Interlocked.Read(ref _errorLimitBlockedUntilTicks) is var bt and > 0 && DateTimeOffset.UtcNow.UtcTicks < bt;

    /// <summary>Fires <see cref="CharacterUndocked"/> and <see cref="CharacterMoved"/> once for a
    /// pass that saw the undock or the move — after the pass, so the ship poll that follows the
    /// location poll has had its turn.</summary>
    private void RaiseUndockIfSeen(long characterId)
    {
        if (_undockSeen.TryRemove(characterId, out _) && CharacterUndocked is { } undocked)
        {
            try { undocked(characterId); }
            catch (Exception ex) { _errorLogger.Log("EsiPollingService", $"undock of {characterId}", ex); }
        }
        if (_moveSeen.TryRemove(characterId, out _) && CharacterMoved is { } moved)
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
        var lane     = _characterEndpoints.Where(e => s_sessionEndpoints.Contains(e.Key)).ToList();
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
                        foreach (var ch in roster) _charNames[ch.Id] = ch.Name;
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
        if (result.ETag is { Length: > 0 } tag) _etags[callKey] = tag;
    }

    /// <summary>
    /// The last ETag each endpoint gave us, so the next call can ask "has this changed?" rather
    /// than fetch it again.
    ///
    /// <para>Alongside <c>_expiresAt</c> rather than passed to the handlers: a handler is a
    /// lambda of (ownerId, db, ct), and threading a new argument through all of them would touch
    /// every endpoint to serve the few that send long cache headers.</para>
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _etags = new();

    /// <summary>The stored ETag for a call, or null when there is none yet.</summary>
    public string? ETagFor(string callKey) =>
        _etags.TryGetValue(callKey, out var tag) ? tag : null;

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
            if (r.ETag is { Length: > 0 } t) _etags[key] = t;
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

    private static PollingResult FromResult<T>(EsiCallResult<T> r) =>
        new(r.IsSuccess, r.StatusCode,
            r.IsSuccess ? null : r.Error,
            r.RateLimitGroup, r.RateLimitRemaining, r.RetryAfterSeconds,
            r.ErrorLimitRemain, r.ErrorLimitReset, r.Expires, r.ETag, r.NotSent);

    // Walks the parent-chain for every asset and returns {ItemId → (RootLocationId, RootLocationType)}.
    // A terminal is reached when LocationType is not 'item', or when the LocationId is not found
    // among the asset ItemIds (meaning it's an external player structure > 1T, or an unknown ref).
    //
    // A structure you own is the awkward case. It appears in your own asset list as an item
    // anchored in space, so a plain walk climbs straight through it and roots everything inside
    // to the solar system — 6,391 rows on the account this was found on, all of it real dockable
    // stock that no station-keyed query could then see. An owned structure is a location, not a
    // step on the way to one, so the walk stops there.
    private const string AnchoredInSpace = "AutoFit";

    private static Dictionary<long, (long RootId, string RootType)> ComputeRootLocations(
        IReadOnlyList<EsiAsset> assets)
    {
        var byId   = assets.ToDictionary(a => a.ItemId);
        var result = new Dictionary<long, (long, string)>(assets.Count);

        foreach (var asset in assets)
        {
            var current = asset;
            int depth   = 0;
            while (true)
            {
                // Reached an owned structure by climbing into it: that structure is the location.
                // Typed "other", the same as an external player structure, so it resolves through
                // the structure-name cache like any other dockable place.
                //
                // Only when climbing — a structure asked about itself really is in space. And only
                // for AutoFit, which is what anchored structures and starbases carry; a ship in
                // space carries ActiveShip and genuinely is in space.
                if (current.ItemId != asset.ItemId
                    && current.LocationType == "solar_system"
                    && current.LocationFlag == AnchoredInSpace)
                {
                    result[asset.ItemId] = (current.ItemId, "other");
                    break;
                }

                if (current.LocationType is "station" or "solar_system" or "other")
                {
                    result[asset.ItemId] = (current.LocationId, current.LocationType);
                    break;
                }
                if (current.LocationType == "item" && byId.TryGetValue(current.LocationId, out var parent))
                {
                    if (++depth > 12) { result[asset.ItemId] = (current.LocationId, "unknown"); break; }
                    current = parent;
                    continue;
                }
                // LocationId not in our asset list — external structure if > 1T, else unknown.
                var rootType = current.LocationId > 1_000_000_000_000L ? "other" : "unknown";
                result[asset.ItemId] = (current.LocationId, rootType);
                break;
            }
        }
        return result;
    }

    // ── Endpoint handlers ────────────────────────────────────────────────────

    private async Task<PollingResult> FetchSkillsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<EsiSkills>(charId, $"characters/{charId}/skills/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiSkills.Where(s => s.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiSkills.AddRange(r.Data!.Skills.Select(s => new StoredSkill
        {
            CharacterId        = charId,
            SkillId            = s.SkillId,
            TrainedSkillLevel  = s.TrainedSkillLevel,
            ActiveSkillLevel   = s.ActiveSkillLevel,
            SkillpointsInSkill = s.SkillpointsInSkill,
        }));
        await db.SaveChangesAsync(ct);

        // The pilot's own totals, which the Characters summary shows. They were set only when
        // the pilot was picked on the sign-in screen, so every other pilot read 0 SP.
        long total = r.Data.TotalSp;
        int  unallocated = r.Data.UnallocatedSp;
        await db.Characters.Where(c => c.Id == charId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.TotalSp, total).SetProperty(c => c.UnallocatedSp, unallocated), ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchSkillQueueAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiSkillQueueItem>>(charId,
            $"characters/{charId}/skillqueue/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiSkillQueue.Where(s => s.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiSkillQueue.AddRange(r.Data!.Select(s => new StoredSkillQueueEntry
        {
            CharacterId    = charId,
            QueuePosition  = s.QueuePosition,
            SkillId        = s.SkillId,
            FinishedLevel  = s.FinishedLevel,
            TrainingStartSp = s.TrainingStartSp,
            LevelStartSp   = s.LevelStartSp,
            LevelEndSp     = s.LevelEndSp,
            StartDate      = s.StartDate,
            FinishDate     = s.FinishDate,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchWalletBalanceAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<double>(charId, $"characters/{charId}/wallet/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var existing = await db.EsiWalletBalances.FindAsync([charId, "character", 0], ct);
        if (existing is null)
        {
            db.EsiWalletBalances.Add(new CharacterWalletBalance
            {
                OwnerId   = charId,
                OwnerType = "character",
                Division  = 0,
                Balance   = (decimal)r.Data,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            existing.Balance   = (decimal)r.Data;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    // ── Wallet backfill state (interruption hardening) ──────────────────────────
    // The fast "stop at the first already-stored page" catch-up assumes our stored history is
    // contiguous. A poll interrupted mid-way (error / rate-limit / shutdown) can break that
    // assumption and leave a hole that a later fast catch-up would skip forever. These markers make
    // the fetch re-page the whole ESI window until one full pass completes cleanly.

    private static async Task<bool> IsBackfillCompleteAsync(
        AppDbContext db, long ownerId, string ownerType, string kind, int division, CancellationToken ct)
        => await db.WalletBackfillStates.AsNoTracking().AnyAsync(
            s => s.OwnerId == ownerId && s.OwnerType == ownerType && s.Kind == kind
              && s.Division == division && s.Complete, ct);

    private static async Task SetBackfillCompleteAsync(
        AppDbContext db, long ownerId, string ownerType, string kind, int division, bool complete, CancellationToken ct)
    {
        var row = await db.WalletBackfillStates.FirstOrDefaultAsync(
            s => s.OwnerId == ownerId && s.OwnerType == ownerType && s.Kind == kind && s.Division == division, ct);
        if (row is null)
            db.WalletBackfillStates.Add(new WalletBackfillState
            {
                OwnerId = ownerId, OwnerType = ownerType, Kind = kind, Division = division, Complete = complete,
            });
        else
            row.Complete = complete;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task<PollingResult> FetchWalletJournalAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        // Fetch page-by-page. Once a clean full pass is confirmed we stop at the first all-stored
        // page (fast catch-up); until then (first run / after an interruption) we page the whole
        // window so any hole left by a partial poll is filled.
        var existingIds = await db.EsiWalletJournal
            .Where(w => w.OwnerId == charId && w.OwnerType == "character")
            .Select(w => w.EsiId)
            .ToHashSetAsync(ct);

        bool fullScan   = !await IsBackfillCompleteAsync(db, charId, "character", "journal", 0, ct);
        bool interrupted = false, reachedEnd = false;
        PollingResult? lastResult = null;

        for (int page = 1; ; page++)
        {
            ct.ThrowIfCancellationRequested();
            var r = await _esi.ExecuteAuthAsync<List<EsiWalletJournalEntry>>(
                charId, $"characters/{charId}/wallet/journal/", ct, page: page);
            lastResult = FromResult(r);
            if (!r.IsSuccess || r.Data is null) { interrupted = true; break; }
            if (r.Data.Count == 0) { reachedEnd = true; break; }

            // ⚠️ Once per id. ESI can send the same entry twice in one page, and two objects with
            // one key cannot be added to the same save: it threw, nothing from the page was kept,
            // and the next poll met the same page again — the character's wallet never filled
            // (issue #153). The corporation fetches below have always done this.
            var newEntries = r.Data
                .DistinctBy(e => e.Id)
                .Where(e => !existingIds.Contains(e.Id))
                .Select(e => new WalletJournalEntry
                {
                    EsiId          = e.Id,
                    OwnerId        = charId,
                    OwnerType      = "character",
                    Date           = e.Date,
                    RefType        = e.RefType,
                    FirstPartyId   = e.FirstPartyId,
                    SecondPartyId  = e.SecondPartyId,
                    Amount         = (decimal)(e.Amount ?? 0),
                    Balance        = (decimal)(e.Balance ?? 0),
                    Description    = e.Description,
                    Reason         = e.Reason,
                    Tax            = e.Tax.HasValue ? (decimal)e.Tax.Value : null,
                    TaxReceiverId  = e.TaxReceiverId,
                    ContextId      = e.ContextId,
                    ContextIdType  = e.ContextIdType,
                })
                .ToList();

            if (newEntries.Count > 0)
            {
                db.EsiWalletJournal.AddRange(newEntries);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                foreach (var e in newEntries) existingIds.Add(e.EsiId);
            }

            // Fast catch-up (only once fully backfilled): all entries on this page already stored,
            // so everything older is stored too.
            if (!fullScan && newEntries.Count == 0) { reachedEnd = true; break; }

            // Reached the last page ESI has.
            if (page >= r.TotalPages) { reachedEnd = true; break; }
        }

        if (interrupted)
            await SetBackfillCompleteAsync(db, charId, "character", "journal", 0, false, ct);
        else if (reachedEnd && fullScan)
            await SetBackfillCompleteAsync(db, charId, "character", "journal", 0, true, ct);

        return lastResult ?? new PollingResult(true, 200);
    }

    private async Task<PollingResult> FetchWalletTransactionsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        // ESI wallet/transactions uses from_id cursor pagination (not X-Pages).
        // Each call returns at most 2500 entries ordered newest-first.
        // Cursor backwards by passing from_id = oldest transaction ID in the last batch.
        var existingIds = await db.EsiWalletTransactions
            .Where(w => w.OwnerId == charId && w.OwnerType == "character")
            .Select(w => w.TransactionId)
            .ToHashSetAsync(ct);

        bool fullScan   = !await IsBackfillCompleteAsync(db, charId, "character", "transactions", 0, ct);
        bool interrupted = false, reachedEnd = false;
        PollingResult? lastResult = null;
        long? fromId = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var path = fromId.HasValue
                ? $"characters/{charId}/wallet/transactions/?from_id={fromId.Value}"
                : $"characters/{charId}/wallet/transactions/";

            var r = await _esi.ExecuteAuthAsync<List<EsiWalletTransaction>>(charId, path, ct);
            lastResult = FromResult(r);
            if (!r.IsSuccess || r.Data is null) { interrupted = true; break; }
            if (r.Data.Count == 0) { reachedEnd = true; break; }

            // ⚠️ Once per id, as the journal above (issue #153): the most active trader's market
            // transactions never loaded, because one page carried a transaction twice.
            var newEntries = r.Data
                .DistinctBy(t => t.TransactionId)
                .Where(t => !existingIds.Contains(t.TransactionId))
                .Select(t => new WalletTransaction
                {
                    TransactionId = t.TransactionId,
                    OwnerId       = charId,
                    OwnerType     = "character",
                    Date          = t.Date,
                    ClientId      = t.ClientId,
                    LocationId    = t.LocationId,
                    Quantity      = t.Quantity,
                    TypeId        = t.TypeId,
                    UnitPrice     = (decimal)t.UnitPrice,
                    IsBuy         = t.IsBuy,
                    IsPersonal    = t.IsPersonal,
                    JournalRefId  = t.JournalRefId,
                })
                .ToList();

            if (newEntries.Count > 0)
            {
                db.EsiWalletTransactions.AddRange(newEntries);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                foreach (var e in newEntries) existingIds.Add(e.TransactionId);
            }

            // < 2500 means we've reached the end of ESI's window — a natural stop for any pass.
            if (r.Data.Count < 2500) { reachedEnd = true; break; }
            // Fast catch-up (only once fully backfilled): caught up with stored data.
            if (!fullScan && newEntries.Count == 0) { reachedEnd = true; break; }

            fromId = r.Data.Min(t => t.TransactionId);
        }

        if (interrupted)
            await SetBackfillCompleteAsync(db, charId, "character", "transactions", 0, false, ct);
        else if (reachedEnd && fullScan)
            await SetBackfillCompleteAsync(db, charId, "character", "transactions", 0, true, ct);

        // An order closed, or something bought: into the assets now. See AssetActivity.
        await _assetActivity.RefreshAsync(ct);

        return lastResult ?? new PollingResult(true, 200);
    }

    // ESI's industry-jobs feed only carries jobs within roughly the past 90 days. A long job (e.g.
    // capital ME/TE research) can outlive that window and drop out of the feed while its last-seen
    // status is still "active" — leaving a finished, since-delivered job stuck showing as active /
    // ready-to-deliver forever, because the upsert above only touches jobs ESI still returns.
    //
    // Reconcile that: a stored job whose timer has elapsed but that a COMPLETE pull no longer returns
    // has left the active set — it was delivered (or cancelled) and aged out. Mark it delivered so it
    // stops surfacing as active. Gated on `complete` so a silently-dropped page can never be mistaken
    // for a vanished job.
    private static void ReconcileVanishedJobs(
        IEnumerable<IndustryJob> stored, HashSet<int> returnedIds, bool complete)
    {
        if (!complete) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var row in stored)
        {
            if (!returnedIds.Contains(row.JobId)
                && row.EndDate < now
                && row.Status is "active" or "paused" or "ready")
            {
                row.Status = "delivered";
            }
        }
    }

    private async Task<PollingResult> FetchIndustryJobsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiIndustryJob>>(charId,
            $"characters/{charId}/industry/jobs/?include_completed=true", ct);
        if (!r.IsSuccess) return FromResult(r);

        // Upsert: ESI only returns jobs within the past 90 days; older rows are kept as-is.
        // Status, PauseDate, CompletedDate, CompletedCharacterId, SuccessfulRuns are mutable.
        var existingMap = (await db.EsiIndustryJobs
            .Where(j => j.OwnerId == charId && j.OwnerType == "character")
            .ToListAsync(ct))
            .ToDictionary(j => j.JobId);

        foreach (var j in r.Data!)
        {
            if (existingMap.TryGetValue(j.JobId, out var row))
            {
                row.Status               = j.Status;
                row.PauseDate            = j.PauseDate;
                row.CompletedDate        = j.CompletedDate;
                row.CompletedCharacterId = j.CompletedCharacterId;
                row.SuccessfulRuns       = j.SuccessfulRuns;
            }
            else
            {
                db.EsiIndustryJobs.Add(new IndustryJob
                {
                    JobId                = j.JobId,
                    OwnerId              = charId,
                    OwnerType            = "character",
                    InstallerId          = j.InstallerId,
                    FacilityId           = j.FacilityId,
                    StationId            = j.StationId,
                    ActivityId           = j.ActivityId,
                    BlueprintId          = j.BlueprintId,
                    BlueprintTypeId      = j.BlueprintTypeId,
                    BlueprintLocationId  = j.BlueprintLocationId,
                    OutputLocationId     = j.OutputLocationId,
                    Runs                 = j.Runs,
                    Cost                 = (decimal)j.Cost,
                    LicensedRuns         = j.LicensedRuns,
                    Probability          = j.Probability,
                    ProductTypeId        = j.ProductTypeId,
                    Status               = j.Status,
                    Duration             = j.Duration,
                    StartDate            = j.StartDate,
                    EndDate              = j.EndDate,
                    PauseDate            = j.PauseDate,
                    CompletedDate        = j.CompletedDate,
                    CompletedCharacterId = j.CompletedCharacterId,
                    SuccessfulRuns       = j.SuccessfulRuns,
                });
            }
        }

        // Single-page fetch: complete only if the endpoint didn't paginate beyond page 1.
        ReconcileVanishedJobs(existingMap.Values,
            r.Data!.Select(j => j.JobId).ToHashSet(), r.Complete && r.TotalPages <= 1);

        await db.SaveChangesAsync(ct);
        // What a job or contract has done to a hangar, into the assets now rather than at the
        // next asset poll. See AssetActivity.
        await _assetActivity.RefreshAsync(ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchActiveOrdersAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiMarketOrder>>(charId,
            $"characters/{charId}/orders/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiMarketOrders
            .Where(o => o.OwnerId == charId && o.OwnerType == "character" && !o.IsHistory)
            .ExecuteDeleteAsync(ct);

        db.EsiMarketOrders.AddRange(r.Data!.Select(o => new MarketOrder
        {
            OrderId      = o.OrderId,
            OwnerId      = charId,
            OwnerType    = "character",
            TypeId       = o.TypeId,
            LocationId   = o.LocationId,
            VolumeTotal  = o.VolumeTotal,
            VolumeRemain = o.VolumeRemain,
            MinVolume    = o.MinVolume,
            Price        = (decimal)o.Price,
            IsBuyOrder   = o.IsBuyOrder,
            Duration     = o.Duration,
            Issued       = o.Issued,
            Range        = o.Range,
            Escrow       = o.Escrow.HasValue ? (decimal)o.Escrow.Value : null,
            IsCorporation = o.IsCorporation,
            RegionId     = o.RegionId,
            State        = o.State,
            IsHistory    = false,
        }));
        await db.SaveChangesAsync(ct);
        // When each order was first and last seen, and what placing or closing one has done to a
        // hangar, into the assets now. See AssetActivity.
        await AssetActivity.SeeOrdersAsync(db, charId, "character", r.Data!.Select(o => o.OrderId).ToList(), r.LastModified, ct);
        await _assetActivity.RefreshAsync(ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchOrderHistoryAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAllPagesAsync<EsiMarketOrder>(charId,
            $"characters/{charId}/orders/history/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var existingIds = await db.EsiMarketOrders
            .Where(o => o.OwnerId == charId && o.OwnerType == "character" && o.IsHistory)
            .Select(o => o.OrderId)
            .ToHashSetAsync(ct);

        var newOrders = r.Data!
            .Where(o => !existingIds.Contains(o.OrderId))
            .Select(o => new MarketOrder
            {
                OrderId      = o.OrderId,
                OwnerId      = charId,
                OwnerType    = "character",
                TypeId       = o.TypeId,
                LocationId   = o.LocationId,
                VolumeTotal  = o.VolumeTotal,
                VolumeRemain = o.VolumeRemain,
                MinVolume    = o.MinVolume,
                Price        = (decimal)o.Price,
                IsBuyOrder   = o.IsBuyOrder,
                Duration     = o.Duration,
                Issued       = o.Issued,
                Range        = o.Range,
                State        = o.State,
                IsHistory    = true,
            });

        db.EsiMarketOrders.AddRange(newOrders);
        await db.SaveChangesAsync(ct);
        // An order closed, or something bought: into the assets now. See AssetActivity.
        await _assetActivity.RefreshAsync(ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchAssetsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAllPagesAsync<EsiAsset>(charId,
            $"characters/{charId}/assets/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var roots  = ComputeRootLocations(r.Data!);
        var places = await AssetLocations.LoadAsync(db, ct);

        // ⚠️ Delete and replace in ONE transaction. ExecuteDeleteAsync commits on its own, so
        // without this the character's assets are simply absent from the database between the
        // two statements — and anything reading in that window sees a hangar with nothing in it.
        // Measured: an order filled from stock was downgraded to "waiting on materials" by a
        // fulfilment pass that landed in the gap, and the store mailed the buyer about it.
        //
        // No extra lock time worth speaking of: the delete and the insert already ran back to
        // back, each taking the write lock in turn. This merges them rather than adding anything.
        // ⚠️ Held from before the transaction to its commit: see AssetActivity.HoldAsync.
        using var hold = await _assetActivity.HoldAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiAssets
            .Where(a => a.OwnerId == charId && a.OwnerType == "character")
            .ExecuteDeleteAsync(ct);
        db.EsiAssets.AddRange(r.Data!.Select(a =>
        {
            var root  = roots[a.ItemId];
            var place = places.Resolve(root.RootId, root.RootType);
            return new CharacterAsset
            {
                ItemId           = a.ItemId,
                OwnerId          = charId,
                OwnerType        = "character",
                TypeId           = a.TypeId,
                LocationId       = a.LocationId,
                LocationType     = a.LocationType,
                LocationFlag     = a.LocationFlag,
                Quantity         = a.Quantity,
                IsSingleton      = a.IsSingleton,
                IsBlueprintCopy  = a.IsBlueprintCopy,
                RootLocationId   = root.RootId,
                RootLocationType = root.RootType,
                SolarSystemId    = place.SolarSystemId,
                RegionId         = place.RegionId,
            };
        }));
        await db.SaveChangesAsync(ct);

        // Kept as ESI gave it, with when its copy was current, and what has happened in the
        // game since written on top — in this transaction, so nothing reads the rows without.
        await _assetActivity.TakePollAsync(db, charId, "character", r.LastModified ?? DateTimeOffset.UtcNow, ct);
        await tx.CommitAsync(ct);
        hold.Dispose();

        // ESI's assets endpoint omits the hull of the character's ACTIVE ship while they are in
        // space in it (a titan a character is logged off in) — though it still lists what is
        // INSIDE it, fittings and cargo, under the ship's item id; and a docked active ship is
        // listed whole, hull and contents. Pull the hull via the ship + location endpoints and
        // synthesize an asset for it so every asset-consuming tool counts it. Best-effort: never
        // fail the assets poll over it.
        //
        // ⚠️ Only with both location scopes, as the ship and location polls themselves: a sign-in
        // without them is answered 403 twice every assets poll, and each 403 spends ESI's error
        // limit, which every character and the whole app share.
        try
        {
            var who = await db.Characters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == charId, ct);
            if (who is not null
                && who.HasScope(s_charEndpointScopes["char.ship"])
                && who.HasScope(s_charEndpointScopes["char.location"]))
            {
                var shipR = await _esi.ExecuteAuthAsync<EsiCharacterShip>(charId, $"characters/{charId}/ship/", ct);
                var locR  = await _esi.ExecuteAuthAsync<EsiCharacterLocation>(charId, $"characters/{charId}/location/", ct);
                if (shipR.IsSuccess && shipR.Data is { } ship && ship.ShipItemId > 0
                    && locR.IsSuccess && locR.Data is { } loc)
                {
                    (long rootId, string rootType) =
                          loc.StructureId is long stru ? (stru,        "other")
                        : loc.StationId  is int  sta   ? ((long)sta,   "station")
                        :                                ((long)loc.SolarSystemId, "solar_system");

                    // Guard against the rare case ESI does list the active ship (avoid a PK clash).
                    if (!await db.EsiAssets.AnyAsync(a => a.ItemId == ship.ShipItemId, ct))
                    {
                        var place = places.Resolve(rootId, rootType);
                        db.EsiAssets.Add(new CharacterAsset
                        {
                            ItemId           = ship.ShipItemId,
                            OwnerId          = charId,
                            OwnerType        = "character",
                            TypeId           = ship.ShipTypeId,
                            LocationId       = rootId,
                            LocationType     = rootType,
                            LocationFlag     = "ActiveShip",
                            Quantity         = 1,
                            IsSingleton      = true,
                            IsBlueprintCopy  = false,
                            RootLocationId   = rootId,
                            RootLocationType = rootType,
                            SolarSystemId    = place.SolarSystemId,
                            RegionId         = place.RegionId,
                        });
                        await db.SaveChangesAsync(ct);
                        await AssetActivity.KeepRowAsync(db, charId, "character", ship.ShipItemId, ct);
                    }
                }
            }
        }
        catch { /* active ship is a bonus; never fail the assets poll over it */ }

        // A LocationId > 1T is a real player structure only if it doesn't appear as an
        // ItemId in this asset list. Office folders, CorpSAG divisions, ships, and
        // containers all have their own ItemId > 1T and will self-exclude here.
        var ownItemIds = new HashSet<long>(r.Data!
            .Where(a => a.ItemId > 1_000_000_000_000L)
            .Select(a => a.ItemId));
        var structureIds = r.Data!
            .Where(a => a.LocationId > 1_000_000_000_000L)
            .Select(a => a.LocationId)
            .Distinct()
            .Where(id => !ownItemIds.Contains(id))
            .ToList();
        await ResolveNewStructureNamesAsync(charId, structureIds, db, ct);
        await AssetLocations.BackfillAsync(db, charId, "character", ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchBlueprintsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAllPagesAsync<EsiBlueprintData>(charId,
            $"characters/{charId}/blueprints/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiBlueprints
            .Where(b => b.OwnerId == charId && b.OwnerType == "character")
            .ExecuteDeleteAsync(ct);
        db.EsiBlueprints.AddRange(r.Data!.Select(b => new CharacterBlueprint
        {
            ItemId             = b.ItemId,
            OwnerId            = charId,
            OwnerType          = "character",
            TypeId             = b.TypeId,
            LocationId         = b.LocationId,
            LocationFlag       = b.LocationFlag,
            Quantity           = b.Quantity,
            TimeEfficiency     = b.TimeEfficiency,
            MaterialEfficiency = b.MaterialEfficiency,
            Runs               = b.Runs,
        }));
        await db.SaveChangesAsync(ct);
        await AssetActivity.RecordBlueprintsAsync(db, charId, "character", r.LastModified, ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchContractsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAllPagesAsync<EsiContractData>(charId,
            $"characters/{charId}/contracts/", ct);
        if (!r.IsSuccess) return FromResult(r);

        // Upsert: update existing rows (status/acceptance can change) and insert new ones.
        // Contracts no longer returned by ESI are retained.
        var existing = (await db.EsiContracts
                .Where(c => c.OwnerId == charId && c.OwnerType == "character")
                .ToListAsync(ct))
            .ToDictionary(c => c.ContractId);

        // When this character's contracts were last seen as they stood, for any that have moved
        // on since — the only date a deletion ever gets. See ContractRecord.StatusChangedAfter.
        var lastSeen = await ContractLag.LastSeenAsync(db, charId, "character", "char.contracts", ct);

        foreach (var c in r.Data!)
        {
            if (existing.TryGetValue(c.ContractId, out var row))
            {
                if (row.Status != c.Status) row.StatusChangedAfter = lastSeen;
                row.Status        = c.Status;
                row.AcceptorId    = c.AcceptorId;
                row.DateAccepted  = c.DateAccepted;
                row.DateCompleted = c.DateCompleted;
                row.DateExpired   = c.DateExpired;
            }
            else
            {
                db.EsiContracts.Add(new ContractRecord
                {
                    ContractId          = c.ContractId,
                    OwnerId             = charId,
                    OwnerType           = "character",
                    IssuerId            = c.IssuerId,
                    IssuerCorporationId = c.IssuerCorporationId,
                    AssigneeId          = c.AssigneeId,
                    AcceptorId          = c.AcceptorId,
                    StartLocationId     = c.StartLocationId,
                    EndLocationId       = c.EndLocationId,
                    Type                = c.Type,
                    Status              = c.Status,
                    Title               = c.Title,
                    ForCorporation      = c.ForCorporation,
                    Availability        = c.Availability,
                    DateIssued          = c.DateIssued,
                    DateExpired         = c.DateExpired,
                    DateAccepted        = c.DateAccepted,
                    DateCompleted       = c.DateCompleted,
                    DaysToComplete      = c.DaysToComplete,
                    Price               = (decimal)c.Price,
                    Reward              = (decimal)c.Reward,
                    Collateral          = (decimal)c.Collateral,
                    Buyout              = (decimal)c.Buyout,
                    Volume              = (decimal)c.Volume,
                });
            }
        }
        await db.SaveChangesAsync(ct);
        // What a job or contract has done to a hangar, into the assets now rather than at the
        // next asset poll. See AssetActivity.
        await _assetActivity.RefreshAsync(ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchAttributesAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<EsiCharacterAttributesData>(charId,
            $"characters/{charId}/attributes/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var existing = await db.EsiCharacterAttributes.FindAsync([charId], ct);
        if (existing is null)
        {
            db.EsiCharacterAttributes.Add(new StoredCharacterAttributes
            {
                CharacterId              = charId,
                Charisma                 = r.Data!.Charisma,
                Intelligence             = r.Data.Intelligence,
                Memory                   = r.Data.Memory,
                Perception               = r.Data.Perception,
                Willpower                = r.Data.Willpower,
                BonusRemaps              = r.Data.BonusRemaps,
                LastRemapDate            = r.Data.LastRemapDate,
                AccruingRemapCooldownDate = r.Data.AccruingRemapCooldownDate,
                UpdatedAt                = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            existing.Charisma                 = r.Data!.Charisma;
            existing.Intelligence             = r.Data.Intelligence;
            existing.Memory                   = r.Data.Memory;
            existing.Perception               = r.Data.Perception;
            existing.Willpower                = r.Data.Willpower;
            existing.BonusRemaps              = r.Data.BonusRemaps;
            existing.LastRemapDate            = r.Data.LastRemapDate;
            existing.AccruingRemapCooldownDate = r.Data.AccruingRemapCooldownDate;
            existing.UpdatedAt                = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchClonesAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<EsiClonesData>(charId,
            $"characters/{charId}/clones/", ct);
        if (!r.IsSuccess) return FromResult(r);

        // Update clone state (single row per character)
        var cs = await db.EsiCloneStates.FindAsync([charId], ct);
        if (cs is null)
        {
            db.EsiCloneStates.Add(new CharacterCloneState
            {
                CharacterId           = charId,
                HomeLocationId        = r.Data!.HomeLocation?.LocationId,
                HomeLocationType      = r.Data.HomeLocation?.LocationType,
                LastCloneJumpDate     = r.Data.LastCloneJumpDate,
                LastStationChangeDate = r.Data.LastStationChangeDate,
                UpdatedAt             = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            cs.HomeLocationId        = r.Data!.HomeLocation?.LocationId;
            cs.HomeLocationType      = r.Data.HomeLocation?.LocationType;
            cs.LastCloneJumpDate     = r.Data.LastCloneJumpDate;
            cs.LastStationChangeDate = r.Data.LastStationChangeDate;
            cs.UpdatedAt             = DateTimeOffset.UtcNow;
        }

        // Replace jump clones (clone IDs change when clones are destroyed/created)
        var existingCloneIds = await db.EsiJumpClones
            .Where(c => c.CharacterId == charId)
            .Select(c => c.JumpCloneId)
            .ToListAsync(ct);

        // Remove clones that no longer exist
        var incomingCloneIds = r.Data!.JumpClones.Select(c => c.JumpCloneId).ToHashSet();
        var removedCloneIds = existingCloneIds.Where(id => !incomingCloneIds.Contains(id)).ToList();
        if (removedCloneIds.Count > 0)
        {
            await db.EsiJumpCloneImplants.Where(i => removedCloneIds.Contains(i.JumpCloneId)).ExecuteDeleteAsync(ct);
            await db.EsiJumpClones.Where(c => removedCloneIds.Contains(c.JumpCloneId)).ExecuteDeleteAsync(ct);
        }

        // Upsert remaining clones
        foreach (var clone in r.Data!.JumpClones)
        {
            var existing = await db.EsiJumpClones.FindAsync([clone.JumpCloneId], ct);
            if (existing is null)
            {
                db.EsiJumpClones.Add(new StoredJumpClone
                {
                    JumpCloneId  = clone.JumpCloneId,
                    CharacterId  = charId,
                    LocationId   = clone.LocationId,
                    LocationType = clone.LocationType,
                    Name         = clone.Name,
                });
            }
            else
            {
                existing.LocationId   = clone.LocationId;
                existing.LocationType = clone.LocationType;
                existing.Name         = clone.Name;
            }

            // Replace implants for this clone
            await db.EsiJumpCloneImplants
                .Where(i => i.JumpCloneId == clone.JumpCloneId)
                .ExecuteDeleteAsync(ct);

            db.EsiJumpCloneImplants.AddRange(clone.Implants.Select(typeId =>
                new StoredJumpCloneImplant { JumpCloneId = clone.JumpCloneId, TypeId = typeId }));
        }

        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    // ── Live session state ───────────────────────────────────────────────────
    // Current online / location / ship per character, stored in CharacterStatuses.
    // Unlike the other endpoints these overwrite rather than accumulate — only the
    // present state matters. Location and ship are skipped while a character is
    // offline, which is what keeps the call volume reasonable at a five-second cadence.

    private static async Task<CharacterStatus> GetOrCreateStatusAsync(
        AppDbContext db, long charId, CancellationToken ct)
    {
        var status = await db.CharacterStatuses.FindAsync([charId], ct);
        if (status is null)
        {
            status = new CharacterStatus { CharacterId = charId };
            db.CharacterStatuses.Add(status);
        }
        return status;
    }

    /// <summary>
    /// How stale a "checked at" stamp may get before it is written for its own sake.
    ///
    /// <para>⚠️ These three endpoints poll every few seconds and the answer is the same almost
    /// every time — a character sits in one system, in one ship, logged in. The row was written
    /// anyway, because the stamp was set to UtcNow unconditionally and EF then saw a modified
    /// entity every pass. With five characters online that is roughly 1.3 writes a second and
    /// 110,000 a day, each one taking the exclusive write lock to record that nothing happened.
    /// </para>
    ///
    /// <para>The stamp cannot simply stop being written: consumers tell live data from stale by
    /// it, so a character parked for an hour would read as an hour out of date. Writing it only
    /// when it has drifted this far keeps freshness accurate to within the window, and errs
    /// toward looking staler than it is rather than fresher.</para>
    /// </summary>
    private static readonly TimeSpan StampWriteEvery = TimeSpan.FromMinutes(5);

    /// <summary>True when the stamp is old enough to be worth a write on its own. Null counts as
    /// due, which is what makes a newly created status row save immediately.</summary>
    private static bool StampDue(DateTimeOffset? checkedAt) =>
        checkedAt is null || DateTimeOffset.UtcNow - checkedAt.Value >= StampWriteEvery;

    private async Task<PollingResult> FetchOnlineAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<EsiCharacterOnline>(charId,
            $"characters/{charId}/online/", ct);
        if (!r.IsSuccess || r.Data is null) return FromResult(r);

        var status = await GetOrCreateStatusAsync(db, charId, ct);

        // Written only when something actually moved, or when the stamp has drifted — see
        // StampWriteEvery. Online state is the same on the overwhelming majority of passes.
        var changed = status.Online     != r.Data.Online
                   || status.LastLogin  != r.Data.LastLogin
                   || status.LastLogout != r.Data.LastLogout
                   || status.LoginCount != r.Data.Logins;

        if (changed || StampDue(status.OnlineCheckedAt))
        {
            status.Online          = r.Data.Online;
            status.LastLogin       = r.Data.LastLogin;
            status.LastLogout      = r.Data.LastLogout;
            status.LoginCount      = r.Data.Logins;
            status.OnlineCheckedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        // ⚠️ Everything below runs whether or not the row was written. It is in-memory state that
        // decides which endpoints run next, and skipping it on an unchanged pass would stop
        // location and ship polling for a character who is still online.
        // Cached so the endpoint loop can skip location/ship without a DB read.
        var wasOnline = _onlineState.TryGetValue(charId, out var prev) && prev;
        _onlineState[charId] = r.Data.Online;

        // Location and ship are deliberately NOT cleared on logout. Last-known
        // position is the whole point for cross-alt planning ("which of my
        // characters is nearest system X"), which has to work for logged-off alts.
        // Consumers distinguish live from stale via Online and LocationCheckedAt.

        // On the online→offline transition, drop the once-per-run guard so location
        // and ship are read one final time. ESI still answers both while offline, and
        // the last in-session poll could be a whole interval — and several jumps —
        // out of date, so this captures where they actually logged off.
        if (wasOnline && !r.Data.Online)
        {
            _offlineFixTaken.TryRemove((charId, "char.location"), out _);
            _offlineFixTaken.TryRemove((charId, "char.ship"), out _);
        }

        return FromResult(r);
    }

    private async Task<PollingResult> FetchLocationAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var status = await GetOrCreateStatusAsync(db, charId, ct);

        var r = await _esi.ExecuteAuthAsync<EsiCharacterLocation>(charId,
            $"characters/{charId}/location/", ct);
        if (!r.IsSuccess || r.Data is null) return FromResult(r);

        // A docked character reports the same three values every ten seconds; only a jump or a
        // dock changes any of them. See StampWriteEvery.
        var changed = status.SolarSystemId != r.Data.SolarSystemId
                   || status.StationId     != r.Data.StationId
                   || status.StructureId   != r.Data.StructureId;

        if (changed || StampDue(status.LocationCheckedAt))
        {
            // Docked last time, in space now: an undock, recorded before the docked location is
            // overwritten, because what it left is the fact worth keeping. The row persists, so
            // this holds across a restart too; a character never polled has null ids and is not
            // "docked", so a first poll cannot manufacture one.
            if (status.IsDocked && r.Data.StationId is null && r.Data.StructureId is null)
            {
                status.UndockedAt         = DateTimeOffset.UtcNow;
                status.UndockedFromId     = status.StructureId ?? status.StationId;
                status.UndockedSystemId   = status.SolarSystemId;
                // The ship they left in, as of the ship poll's last word: what the Ship Undocks
                // alarm judges, so a later change of ship cannot re-judge this undock.
                status.UndockedShipTypeId = status.ShipTypeId;
                status.UndockedShipItemId = status.ShipItemId;
                status.UndockedShipName   = status.ShipName;
                _undockSeen[charId]       = true;
                _moveSeen[charId]         = true;
            }

            // A change of system is travel, whatever carried them; where from is kept so the
            // stargate map can say whether a gate could have.
            if (status.SolarSystemId is { } previous && previous != r.Data.SolarSystemId)
            {
                status.SystemChangedAt  = DateTimeOffset.UtcNow;
                status.PreviousSystemId = previous;
                _moveSeen[charId]       = true;
            }

            status.SolarSystemId     = r.Data.SolarSystemId;
            status.StationId         = r.Data.StationId;
            status.StructureId       = r.Data.StructureId;
            status.LocationCheckedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return FromResult(r);
    }

    private async Task<PollingResult> FetchShipAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var status = await GetOrCreateStatusAsync(db, charId, ct);

        var r = await _esi.ExecuteAuthAsync<EsiCharacterShip>(charId,
            $"characters/{charId}/ship/", ct);
        if (!r.IsSuccess || r.Data is null) return FromResult(r);

        // The ship only changes when the character boards another one. See StampWriteEvery.
        var changed = status.ShipTypeId != r.Data.ShipTypeId
                   || status.ShipItemId != r.Data.ShipItemId
                   || status.ShipName   != r.Data.ShipName;

        if (changed || StampDue(status.ShipCheckedAt))
        {
            status.ShipTypeId    = r.Data.ShipTypeId;
            status.ShipItemId    = r.Data.ShipItemId;
            status.ShipName      = r.Data.ShipName;
            status.ShipCheckedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return FromResult(r);
    }

    private async Task<PollingResult> FetchImplantsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<int>>(charId,
            $"characters/{charId}/implants/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiImplants.Where(i => i.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiImplants.AddRange(r.Data!.Select(typeId =>
            new StoredImplant { CharacterId = charId, TypeId = typeId }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchFatigueAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<EsiFatigueData>(charId,
            $"characters/{charId}/fatigue/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var existing = await db.EsiCharacterFatigues.FindAsync([charId], ct);
        if (existing is null)
        {
            db.EsiCharacterFatigues.Add(new StoredCharacterFatigue
            {
                CharacterId              = charId,
                LastJumpDate             = r.Data!.LastJumpDate,
                JumpFatigueExpireDate    = r.Data.JumpFatigueExpireDate,
                LastUpdateDate           = r.Data.LastUpdateDate,
                UpdatedAt                = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            existing.LastJumpDate          = r.Data!.LastJumpDate;
            existing.JumpFatigueExpireDate = r.Data.JumpFatigueExpireDate;
            existing.LastUpdateDate        = r.Data.LastUpdateDate;
            existing.UpdatedAt             = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    // ── Mercenary dens ───────────────────────────────────────────────────────

    /// <summary>
    /// The character's mercenary dens and each one's detail: state, infomorphs, development and
    /// anarchy. ESI keeps them an hour, and the route allows 30 calls a character per 15 minutes,
    /// so one pass an hour of a list and a detail a den.
    ///
    /// <para>The first refused detail ends the pass: the rest would be refused too. A den keeps
    /// what was read of it before; one gone from the list goes. Each reading keeps the infomorphs
    /// of the one before it, which is how fast they build.</para>
    /// </summary>
    private async Task<PollingResult> FetchMercenaryDensAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<EsiMercenaryDenListing>(charId,
            $"https://esi.evetech.net/characters/{charId}/structures/mercenary-dens", ct);
        if (!r.IsSuccess) return FromResult(r);

        var listed = r.Data?.MercenaryDens ?? [];
        var now    = DateTimeOffset.UtcNow;
        var read   = new List<EsiMercenaryDenDetail>();
        foreach (var den in listed)
        {
            var d = await _esi.ExecuteAuthAsync<EsiMercenaryDenDetail>(charId,
                $"https://esi.evetech.net/characters/{charId}/structures/mercenary-dens/{den.Id}", ct);
            if (!d.IsSuccess || d.Data is null) break;
            read.Add(d.Data);
        }

        var stored = await db.EsiMercenaryDens.Where(x => x.CharacterId == charId).ToListAsync(ct);
        var ids    = listed.Select(x => x.Id).ToHashSet();
        db.EsiMercenaryDens.RemoveRange(stored.Where(x => !ids.Contains(x.DenId)));
        foreach (var den in listed.Where(x => stored.All(s => s.DenId != x.Id)))
            db.EsiMercenaryDens.Add(new CharMercenaryDen { CharacterId = charId, DenId = den.Id, PlanetId = den.PlanetId });
        await db.SaveChangesAsync(ct);

        var rows = await db.EsiMercenaryDens.Where(x => x.CharacterId == charId).ToListAsync(ct);
        foreach (var d in read)
        {
            if (rows.FirstOrDefault(x => x.DenId == d.Id) is not { } row) continue;
            if (row.PulledAt is { } before)
            {
                row.PrevInfomorphs = row.Infomorphs;
                row.PrevPulledAt   = before;
            }
            row.TypeId               = d.TypeId;
            row.PlanetId             = d.Skyhook.PlanetId;
            row.SkyhookId            = d.Skyhook.Id;
            row.SkyhookCorporationId = d.Skyhook.CorporationId;
            row.State                = d.State;
            row.Infomorphs           = d.Infomorphs.Amount;
            row.DevelopmentAmount    = d.Evolution.Development.Amount;
            row.DevelopmentLevel     = EvolutionLevel(d.Evolution.Development.Level);
            row.AnarchyAmount        = d.Evolution.Anarchy.Amount;
            row.AnarchyLevel         = EvolutionLevel(d.Evolution.Anarchy.Level);
            row.ReinforcedUntil      = d.ReinforcementTimer?.End;
            row.PulledAt             = now;
        }
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    /// <summary>ESI's "Level0"–"Level4" as 0–4; -1 for anything else ("Unspecified").</summary>
    internal static int EvolutionLevel(string? level) =>
        level is { Length: 6 } && level.StartsWith("Level", StringComparison.Ordinal) && char.IsDigit(level[5])
            ? level[5] - '0' : -1;

    /// <summary>
    /// The mercenary tactical operations open to the character, and each one's detail. An
    /// operation keeps the time it was first seen; one gone from the list goes.
    /// </summary>
    private async Task<PollingResult> FetchMercenaryOperationsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<EsiMtoListing>(charId,
            $"https://esi.evetech.net/characters/{charId}/mercenary-tactical-operations", ct);
        if (!r.IsSuccess) return FromResult(r);

        var listed = r.Data?.Operations ?? [];
        var stored = await db.EsiMercenaryOperations.Where(x => x.CharacterId == charId).ToListAsync(ct);
        var ids    = listed.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        db.EsiMercenaryOperations.RemoveRange(stored.Where(x => !ids.Contains(x.OperationId)));

        var now = DateTimeOffset.UtcNow;
        foreach (var op in listed)
        {
            var row = stored.FirstOrDefault(x => x.OperationId == op.Id);
            // A finished or lapsed operation does not change: read once.
            if (row is { State: "Completed" or "Expired" or "Removed" }) continue;
            var d = await _esi.ExecuteAuthAsync<EsiMtoDetail>(charId,
                $"https://esi.evetech.net/characters/{charId}/mercenary-tactical-operations/{Uri.EscapeDataString(op.Id)}", ct);
            if (!d.IsSuccess || d.Data is not { } detail) break;
            if (row is null)
            {
                row = new CharMercenaryOperation { CharacterId = charId, OperationId = op.Id, SeenAt = now };
                db.EsiMercenaryOperations.Add(row);
            }
            row.DenId         = detail.MercenaryDenId;
            row.DungeonTypeId = detail.DungeonTypeId;
            row.State         = detail.State;
            row.Expires       = detail.Expires;
        }
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchMiningAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAllPagesAsync<EsiMiningData>(charId,
            $"characters/{charId}/mining/", ct);
        if (!r.IsSuccess) return FromResult(r);

        // Upsert: ESI only returns ~30 days; older rows are preserved as-is.
        // Quantity on today's entry changes throughout the day as mining continues.
        var existing = await db.EsiMining
            .Where(m => m.CharacterId == charId)
            .ToListAsync(ct);

        var existingMap = existing.ToDictionary(m => (m.Date, m.SolarSystemId, m.TypeId));

        foreach (var m in r.Data!)
        {
            if (existingMap.TryGetValue((m.Date, m.SolarSystemId, m.TypeId), out var row))
                row.Quantity = m.Quantity;
            else
                db.EsiMining.Add(new CharacterMiningEntry
                {
                    CharacterId   = charId,
                    Date          = m.Date,
                    SolarSystemId = m.SolarSystemId,
                    TypeId        = m.TypeId,
                    Quantity      = m.Quantity,
                });
        }

        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchNotificationsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiNotificationData>>(charId,
            $"characters/{charId}/notifications/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var existingIds = await db.EsiNotifications
            .Where(n => n.CharacterId == charId)
            .Select(n => n.NotificationId)
            .ToHashSetAsync(ct);

        var newNotifs = r.Data!
            .Where(n => !existingIds.Contains(n.NotificationId))
            .Select(n => new CharacterNotification
            {
                NotificationId = n.NotificationId,
                CharacterId    = charId,
                Type           = n.Type,
                SenderId       = n.SenderId,
                SenderType     = n.SenderType,
                Timestamp      = n.Timestamp,
                IsRead         = n.IsRead ?? false,
                Text           = n.Text,
            });

        db.EsiNotifications.AddRange(newNotifs);
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchContactsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAllPagesAsync<EsiContactData>(charId,
            $"characters/{charId}/contacts/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiContacts
            .Where(c => c.OwnerId == charId && c.OwnerType == "character")
            .ExecuteDeleteAsync(ct);

        db.EsiContacts.AddRange(r.Data!.Select(c => new ContactEntry
        {
            OwnerId     = charId,
            OwnerType   = "character",
            ContactId   = c.ContactId,
            ContactType = c.ContactType,
            Standing    = c.Standing,
            IsWatched   = c.IsWatched ?? false,
            IsBlocked   = c.IsBlocked ?? false,
        }));
        await db.SaveChangesAsync(ct);

        await FetchAllianceContactsAsync(charId, db, ct);
        return FromResult(r);
    }

    // When each alliance's contacts were last read, and one gate per alliance: every member
    // character's contacts poll offers to read them, and only the first in a while needs to.
    private static readonly ConcurrentDictionary<long, DateTimeOffset> _allianceContactsRead = new();
    private static readonly ConcurrentDictionary<long, SemaphoreSlim>  _allianceContactsGate = new();
    private static readonly TimeSpan AllianceContactsEvery = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The alliance's contacts, read through one of its member characters, stored with
    /// <c>OwnerType = "alliance"</c> beside the characters' and corporations' own.
    ///
    /// <para>⚠️ Where coalition standings live. Blues are usually set once, on the alliance, not
    /// on every pilot or corporation — and only character and corporation contacts were read, so
    /// an ally blue only by the alliance's standing showed on the live map as hostile, and the
    /// intel alarm would have called them in as they killed a target. Everything that asks "is
    /// this one blue" reads EsiContacts by standing, whoever set it, so these count at once.</para>
    ///
    /// <para>Best effort, and never the character poll's failure: a character without the
    /// alliance scope (granted with the others since it was added) or a refused read leaves
    /// the alliance's stored contacts as they were.</para>
    ///
    /// <para>⚠️ Replaced in one transaction. Deleting and then inserting left a moment with no
    /// alliance blues at all, and a map or alarm reading then would see every ally as hostile.</para>
    /// </summary>
    private async Task FetchAllianceContactsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var allianceId = await db.Characters.AsNoTracking()
            .Where(c => c.Id == charId).Select(c => c.AllianceId).FirstOrDefaultAsync(ct);
        if (allianceId is not > 0) return;
        long alliance = allianceId.Value;

        var gate = _allianceContactsGate.GetOrAdd(alliance, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, ct)) return;   // another member is reading them now
        try
        {
            if (_allianceContactsRead.TryGetValue(alliance, out var last)
                && DateTimeOffset.UtcNow - last < AllianceContactsEvery)
                return;

            var r = await _esi.ExecuteAllPagesAsync<EsiContactData>(charId,
                $"alliances/{alliance}/contacts/", ct);
            if (!r.IsSuccess || r.Data is null) return;

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.EsiContacts
                .Where(c => c.OwnerId == alliance && c.OwnerType == "alliance")
                .ExecuteDeleteAsync(ct);
            db.EsiContacts.AddRange(r.Data.Select(c => new ContactEntry
            {
                OwnerId     = alliance,
                OwnerType   = "alliance",
                ContactId   = c.ContactId,
                ContactType = c.ContactType,
                Standing    = c.Standing,
            }));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            _allianceContactsRead[alliance] = DateTimeOffset.UtcNow;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _errorLogger?.Log(nameof(EsiPollingService), $"alliance contacts for {alliance}", ex.Message); // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
        }
        finally { gate.Release(); }
    }

    private async Task<PollingResult> FetchKillMailsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        // What we already hold, read before paging — see the corporation variant. ⚠️ Nothing here
        // deletes: these two calls exist to DISCOVER killmails, and a killmail already stored is
        // simply not re-added. Stopping the walk early therefore cannot lose history; it only
        // declines to re-download it.
        var existingIds = await db.EsiKillMailRefs
            .Where(k => k.OwnerId == charId && k.OwnerType == "character")
            .Select(k => k.KillMailId)
            .ToHashSetAsync(ct);

        var r = await _esi.ExecuteAllPagesAsync<EsiKillMailRef>(charId,
            $"characters/{charId}/killmails/recent/", ct,
            stopAfterPage: page => page.All(k => existingIds.Contains(k.KillMailId)));
        if (!r.IsSuccess) return FromResult(r);

        var newRefs = r.Data!
            .Where(k => !existingIds.Contains(k.KillMailId))
            .Select(k => new KillMailRef
            {
                OwnerId      = charId,
                OwnerType    = "character",
                KillMailId   = k.KillMailId,
                KillMailHash = k.KillMailHash,
            });

        db.EsiKillMailRefs.AddRange(newRefs);
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchPlanetsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiPlanetaryColony>>(charId,
            $"characters/{charId}/planets/", ct);
        if (!r.IsSuccess) return FromResult(r);

        // ⚠️ One transaction: deleting and then inserting outside one leaves a moment with no
        // colonies at all, and the PI tool reading then would show the character with none.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.EsiPlanetaryColonies.Where(p => p.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiPlanetaryColonies.AddRange(r.Data!.DistinctBy(p => p.PlanetId).Select(p => new PlanetaryColony
        {
            CharacterId   = charId,
            PlanetId      = p.PlanetId,
            PlanetType    = p.PlanetType,
            SolarSystemId = p.SolarSystemId,
            LastUpdate    = p.LastUpdate,
            NumPins       = p.NumPins,
            UpgradeLevel  = p.UpgradeLevel,
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return FromResult(r);
    }

    /// <summary>
    /// Each colony's layout — pins, contents, routes and links — read on every pass.
    ///
    /// <para>⚠️ Every colony, every time: not only those whose last_update on the colony list has
    /// moved. Reading only those left a layout wrong for good whenever one read went wrong — a
    /// cached copy from before the save, stored under the save's date, matched the list ever after
    /// and was never asked for again (2026-10-23: extractors restarted from the game's colony list
    /// still read stopped). Read every pass, anything wrong is put right on the next. It is cheap:
    /// at most six colonies a character every ten minutes, a few percent of the char-industry
    /// allowance it shares with jobs and mining.</para>
    ///
    /// <para>What has not changed is not written again: a layout whose save date is the one stored
    /// and whose ETag is the one last stored only has its read time moved. The first pass after a
    /// start writes each colony once, which also replaces any wrong copy kept from before.</para>
    ///
    /// <para>⚠️ Not for a character whose PI box is clear: they are not in the PI tool, so their
    /// layouts are not wanted. Their colony list is still read — it is one cheap call, and
    /// existed before PI did.</para>
    ///
    /// <para>Each colony is replaced in one transaction (PiLayoutStore), and the tax rates are
    /// then learned again for the character, since a new snapshot can be exactly what an export
    /// in the journal was waiting for.</para>
    /// </summary>
    /// <summary>How long after a colony's save a layout made before it is taken for a stale
    /// cached copy (FetchPlanetLayoutsAsync). ESI caches a layout for ten minutes.</summary>
    private static readonly TimeSpan StaleLayoutWindow = TimeSpan.FromMinutes(30);

    /// <summary>The ETag of the layout last stored for each colony, (character, planet): what lets
    /// a pass leave an unchanged layout as it is. Kept in memory only, so a start writes each once.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(long, int), string> _layoutETags = new();

    private async Task<PollingResult> FetchPlanetLayoutsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        if (!await EveConsole.Services.Pi.PiCharacters.IsOnAsync(db, charId, ct))
            return new PollingResult(true, 200);

        var colonies = await db.EsiPlanetaryColonies.AsNoTracking()
            .Where(c => c.CharacterId == charId).ToListAsync(ct);
        var stored = await db.EsiPlanetaryLayouts.AsNoTracking()
            .Where(l => l.CharacterId == charId).ToListAsync(ct);

        // A colony given up in the game: its layout goes too.
        var current = colonies.Select(c => c.PlanetId).ToHashSet();
        foreach (var gone in stored.Where(l => !current.Contains(l.PlanetId)))
            await EveConsole.Services.Pi.PiLayoutStore.DeleteAsync(db, charId, gone.PlanetId, ct);

        // Compared in memory: ⚠️ DateTimeOffset comparisons do not translate on SQLite.
        var storedAt = stored.ToDictionary(l => l.PlanetId, l => l.LastUpdate);
        var due = colonies;

        PollingResult? last = null;
        if (due.Count > 0)
        {
            var sd = await _pi.StaticDataAsync(ct);
            foreach (var colony in due)
            {
                ct.ThrowIfCancellationRequested();
                var r = await _esi.ExecuteAuthAsync<EsiPlanetLayout>(charId,
                    $"characters/{charId}/planets/{colony.PlanetId}/", ct);
                last = FromResult(r);
                // The rest wait for the next cycle: a failure here is ESI's, and asking again at
                // once for the next colony would only spend more of the error budget.
                if (!r.IsSuccess || r.Data is null) break;

                // ⚠️ A layout ESI made before the colony's last save is the colony as it was:
                // the list and the layout are cached apart, so a list read just after the owner
                // reset the extractors can name the new save while the layout still answers with
                // the old one. Stored under the new date, it was never read again — stopped
                // extractors and full storage the owner had already dealt with, until they next
                // looked at the planet. Left due, it is read again when the cached copy expires.
                // Only for a recent save: well past one, no cached copy can predate it, and a
                // layout is never held back for good.
                if (r.LastModified is { } made && made < colony.LastUpdate
                    && DateTimeOffset.UtcNow - colony.LastUpdate < StaleLayoutWindow)
                {
                    _errorLogger.Warn(nameof(EsiPollingService), $"PI layout for {charId}",
                        $"Planet {colony.PlanetId}: ESI answered with a layout made {made:u}, before the colony was saved at "
                        + $"{colony.LastUpdate:u}. Not stored; read again on the next pass.");
                    continue;
                }

                // Unchanged since it was stored: only the read time moves.
                var layoutKey = (charId, colony.PlanetId);
                if (r.ETag is { Length: > 0 } tag && _layoutETags.TryGetValue(layoutKey, out var storedTag) && storedTag == tag
                    && storedAt.TryGetValue(colony.PlanetId, out var storedUpdate) && storedUpdate == colony.LastUpdate)
                {
                    var readAt = DateTimeOffset.UtcNow;
                    await db.EsiPlanetaryLayouts
                        .Where(l => l.CharacterId == charId && l.PlanetId == colony.PlanetId)
                        .ExecuteUpdateAsync(u => u.SetProperty(l => l.FetchedAt, readAt), ct);
                    continue;
                }

                await EveConsole.Services.Pi.PiLayoutStore.ReplaceAsync(db, colony, r.Data, sd,
                    DateTimeOffset.UtcNow, ct);
                if (r.ETag is { Length: > 0 } stored2) _layoutETags[layoutKey] = stored2;
                else                                    _layoutETags.TryRemove(layoutKey, out _);
            }
        }

        // Best effort: a fault in learning a tax rate is not a failed poll.
        try
        {
            var sd = await _pi.StaticDataAsync(ct);
            await EveConsole.Services.Pi.PiTaxLearning.LearnAsync(db, charId, sd, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(EsiPollingService), $"PI tax learning for {charId}", ex);
        }

        return last ?? new PollingResult(true, 200);
    }

    private async Task<PollingResult> FetchAgentResearchAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiAgentResearch>>(charId,
            $"characters/{charId}/agents_research/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiAgentResearch.Where(a => a.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiAgentResearch.AddRange(r.Data!.Select(a => new AgentResearch
        {
            CharacterId     = charId,
            AgentId         = a.AgentId,
            SkillTypeId     = a.SkillTypeId,
            StartedAt       = a.StartedAt,
            PointsPerDay    = a.PointsPerDay,
            RemainderPoints = a.RemainderPoints,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchLoyaltyPointsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiLoyaltyPoint>>(charId,
            $"characters/{charId}/loyalty/points/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiLoyaltyPoints.Where(l => l.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiLoyaltyPoints.AddRange(r.Data!.Select(l => new LoyaltyPoint
        {
            CharacterId   = charId,
            CorporationId = l.CorporationId,
            Points        = l.LoyaltyPoints,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchMedalsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiMedalData>>(charId,
            $"characters/{charId}/medals/", ct);
        if (!r.IsSuccess) return FromResult(r);

        // Replace all medals for this character on each refresh
        await db.EsiMedals.Where(m => m.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiMedals.AddRange(r.Data!.Select(m => new CharacterMedal
        {
            CharacterId   = charId,
            MedalId       = m.MedalId,
            CorporationId = m.CorporationId,
            IssuerId      = m.IssuerId,
            Date          = m.Date,
            Reason        = m.Reason,
            Status        = m.Status,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchStandingsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiStandingData>>(charId,
            $"characters/{charId}/standings/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiStandings
            .Where(s => s.OwnerId == charId && s.OwnerType == "character")
            .ExecuteDeleteAsync(ct);

        db.EsiStandings.AddRange(r.Data!.Select(s => new StandingEntry
        {
            OwnerId   = charId,
            OwnerType = "character",
            FromId    = s.FromId,
            FromType  = s.FromType,
            Standing  = s.Standing,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchTitlesAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiTitleData>>(charId,
            $"characters/{charId}/titles/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiTitles.Where(t => t.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiTitles.AddRange(r.Data!.Select(t => new CharacterTitle
        {
            CharacterId = charId,
            TitleId     = t.TitleId,
            Name        = t.Name,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchRolesAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<EsiRolesData>(charId,
            $"characters/{charId}/roles/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var oldRoles = await db.EsiRoles.Where(rr => rr.CharacterId == charId)
            .Select(rr => rr.Role).ToListAsync(ct);
        await db.EsiRoles.Where(rr => rr.CharacterId == charId).ExecuteDeleteAsync(ct);

        var roles = new List<CharacterRole>();
        AddRoles(roles, charId, r.Data!.Roles,       "role");
        AddRoles(roles, charId, r.Data.RolesAtHq,    "role_at_hq");
        AddRoles(roles, charId, r.Data.RolesAtBase,  "role_at_base");
        AddRoles(roles, charId, r.Data.RolesAtOther, "role_at_other");

        db.EsiRoles.AddRange(roles);
        await db.SaveChangesAsync(ct);

        // When a character's roles change, re-derive corp endpoint access for every corp that
        // polls under this character's token — a lost role starts skipping, a gained one re-opens.
        var newRoles = roles.Select(rr => rr.Role).ToHashSet();
        if (!newRoles.SetEquals(oldRoles))
        {
            var denied = ComputeDeniedCorpEndpoints(newRoles);
            await db.Corporations.Where(c => c.AuthCharacterId == charId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.DeniedEndpoints, denied), ct);
        }
        return FromResult(r);
    }

    private static void AddRoles(List<CharacterRole> list, long charId, List<string>? roles, string roleType)
    {
        if (roles is null) return;
        list.AddRange(roles.Select(role => new CharacterRole
        {
            CharacterId = charId,
            Role        = role,
            RoleType    = roleType,
        }));
    }

    private async Task<PollingResult> FetchFittingsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteAuthAsync<List<EsiFittingData>>(charId,
            $"characters/{charId}/fittings/", ct);
        if (!r.IsSuccess) return FromResult(r);

        // Remove fittings that are no longer present
        var incomingIds = r.Data!.Select(f => f.FittingId).ToHashSet();
        var removedIds  = await db.EsiFittings
            .Where(f => f.CharacterId == charId && !incomingIds.Contains(f.FittingId))
            .Select(f => f.FittingId)
            .ToListAsync(ct);

        if (removedIds.Count > 0)
        {
            await db.EsiFittingItems.Where(i => removedIds.Contains(i.FittingId)).ExecuteDeleteAsync(ct);
            await db.EsiFittings
                .Where(f => f.CharacterId == charId && removedIds.Contains(f.FittingId))
                .ExecuteDeleteAsync(ct);
        }

        // Upsert current fittings
        foreach (var f in r.Data!)
        {
            var existing = await db.EsiFittings
                .FindAsync([charId, f.FittingId], ct);

            if (existing is null)
            {
                db.EsiFittings.Add(new StoredFitting
                {
                    FittingId   = f.FittingId,
                    CharacterId = charId,
                    Name        = f.Name,
                    Description = f.Description,
                    ShipTypeId  = f.ShipTypeId,
                });
            }
            else
            {
                existing.Name        = f.Name;
                existing.Description = f.Description;
                existing.ShipTypeId  = f.ShipTypeId;
            }

            // Replace items for this fitting
            await db.EsiFittingItems.Where(i => i.FittingId == f.FittingId).ExecuteDeleteAsync(ct);
            db.EsiFittingItems.AddRange(f.Items.Select(item => new FittingItem
            {
                FittingId = f.FittingId,
                TypeId    = item.TypeId,
                Flag      = item.Flag,
                Quantity  = item.Quantity,
            }));
        }

        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    // ── Eve Mail ─────────────────────────────────────────────────────────────

    private async Task<PollingResult> FetchMailAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var headersResult = await _mailService.FetchHeadersAsync(charId, db, ct);
        if (!headersResult.Success) return headersResult;
        return await _mailService.FetchLabelsAsync(charId, db, ct);
    }

    // ── Character endpoint registry ──────────────────────────────────────────

    private List<EndpointDef> BuildEndpoints() => [
        new("char.skills",          120,   900,  FetchSkillsAsync),
        new("char.skillqueue",      120,   900,  FetchSkillQueueAsync),
        new("char.wallet.balance",  120,   900,  FetchWalletBalanceAsync),
        new("char.wallet.journal",  3600, 7200,  FetchWalletJournalAsync),
        new("char.wallet.txns",     3600, 7200,  FetchWalletTransactionsAsync),
        new("char.industry.jobs",   300,   900,  FetchIndustryJobsAsync),
        new("char.orders.active",   1200,  3600, FetchActiveOrdersAsync),
        new("char.orders.history",  3600,  7200, FetchOrderHistoryAsync),
        new("char.assets",          3600,  7200, FetchAssetsAsync),
        new("char.blueprints",      3600,  7200, FetchBlueprintsAsync),
        new("char.contracts",       300,   900,  FetchContractsAsync),
        new("char.attributes",      120,   3600, FetchAttributesAsync),
        new("char.clones",          120,   3600, FetchClonesAsync),
        new("char.implants",        120,   3600, FetchImplantsAsync),
        new("char.fatigue",         300,   900,  FetchFatigueAsync),
        new("char.mining",          600,   1800, FetchMiningAsync),
        new("char.notifications",   600,   1800, FetchNotificationsAsync),
        new("char.contacts",        300,   1800, FetchContactsAsync),
        new("char.killmails",       300,   900,  FetchKillMailsAsync),
        new("char.planets",         600,   1800, FetchPlanetsAsync),
        // ⚠️ After the colony list, which is what tells it which layouts have changed. Ten
        // minutes, the layout's own cache — and it calls ESI only for a colony whose last_update
        // moved, so most cycles cost no call at all.
        new("char.planets.layouts", 600,    600, FetchPlanetLayoutsAsync),
        new("char.agents_research", 3600,  7200, FetchAgentResearchAsync),
        new("char.loyalty",         3600,  7200, FetchLoyaltyPointsAsync),
        new("char.medals",          3600, 14400, FetchMedalsAsync),
        new("char.standings",       3600,  7200, FetchStandingsAsync),
        new("char.titles",          3600,  7200, FetchTitlesAsync),
        new("char.roles",           3600,  7200, FetchRolesAsync),
        new("char.fittings",        300,   1800, FetchFittingsAsync),
        // Mercenary dens: an hour, what ESI keeps them; the route allows 30 calls in 15 minutes.
        new("char.mercdens",        3600,  3600, FetchMercenaryDensAsync),
        new("char.mercops",         300,    900, FetchMercenaryOperationsAsync),
        // ⚠️ 30s, which is what ESI actually caches this at (x-server-cache-ttl on
        // /characters/{id}/mail). It was 300 — an order of magnitude over-conservative, and it
        // put a five-minute floor under how fast a store could answer a buyer for no reason at
        // all. The rate limit is the real constraint: 600 calls per 15 minutes on the
        // char-social group, which a minute's cadence per character sits comfortably inside.
        new("char.mail",             30,    600, FetchMailAsync),
        // Live session state. Much faster cadence than everything else here — these
        // endpoints cache for 5s (location, ship) and 60s (online) rather than minutes —
        // and polled on their own lane, see RunSessionLoopAsync.
        new("char.online",          60,      60, FetchOnlineAsync),
        new("char.location",         5,       5, FetchLocationAsync),
        new("char.ship",             5,       5, FetchShipAsync),
    ];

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
        var denied = ParseDenied(corp.DeniedEndpoints);

        foreach (var ep in _corpEndpoints)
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
                                         result.Expires, ETagFor(callKey), ct);

            UpdateRateLimitState(ep.Key, result);
            handle.Complete(result.Success, result.StatusCode, result.ErrorMessage);
            if (result.Success) Polled(ep.Key);

            if (!result.Success && result.StatusCode > 0)
                _errorLogger.Log("EsiPollingService", $"{ep.Key}:{corp.Id}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                    $"HTTP {result.StatusCode}", result.ErrorMessage);

            // Self-heal: a role-denied 403 means the auth char can't reach this endpoint — record
            // it so this and future cycles skip the call instead of re-tripping the same 403.
            if (IsRoleDenied(result.StatusCode, result.ErrorMessage) && denied.Add(ep.Key))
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

    // ── Corp endpoint handlers ───────────────────────────────────────────────

    private async Task<PollingResult> FetchCorpWalletBalancesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAuthAsync<List<EsiCorpWalletBalance>>(
            corpId, $"corporations/{corpId}/wallets/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiWalletBalances
            .Where(b => b.OwnerId == corpId && b.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiWalletBalances.AddRange(r.Data!.Select(b => new CharacterWalletBalance
        {
            OwnerId   = corpId,
            OwnerType = "corporation",
            Division  = b.Division,
            Balance   = (decimal)b.Balance,
            UpdatedAt = DateTimeOffset.UtcNow,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpDivisionsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAuthAsync<EsiCorpDivisionsResponse>(
            corpId, $"corporations/{corpId}/divisions/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiCorpDivisions
            .Where(d => d.CorporationId == corpId)
            .ExecuteDeleteAsync(ct);

        var entries = new List<CorpDivision>();
        foreach (var w in r.Data!.Wallet ?? [])
            entries.Add(new CorpDivision { CorporationId = corpId, Division = w.Division, DivisionType = "wallet", Name = w.Name ?? "" });
        foreach (var h in r.Data.Hangar ?? [])
            entries.Add(new CorpDivision { CorporationId = corpId, Division = h.Division, DivisionType = "hangar", Name = h.Name ?? "" });

        db.EsiCorpDivisions.AddRange(entries);
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpWalletJournalAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // ESI IDs are unique per corp across divisions; load once and share.
        // Query all corp journal IDs up front to prevent change-tracker conflicts on the shared PK.
        var existingIds = await db.EsiWalletJournal
            .Where(e => e.OwnerId == corpId && e.OwnerType == "corporation")
            .Select(e => e.EsiId)
            .ToHashSetAsync(ct);

        PollingResult? lastResult = null;

        for (int division = 1; division <= 7; division++)
        {
            bool fullScan   = !await IsBackfillCompleteAsync(db, corpId, "corporation", "journal", division, ct);
            bool interrupted = false, reachedEnd = false;

            for (int page = 1; ; page++)
            {
                ct.ThrowIfCancellationRequested();
                var r = await _esi.ExecuteCorpAuthAsync<List<EsiWalletJournalEntry>>(
                    corpId, $"corporations/{corpId}/wallets/{division}/journal/", ct, page: page);
                lastResult = FromResult(r);
                if (!r.IsSuccess || r.Data is null) { interrupted = true; break; }
                if (r.Data.Count == 0) { reachedEnd = true; break; }

                var newEntries = r.Data
                    .DistinctBy(e => e.Id)
                    .Where(e => !existingIds.Contains(e.Id))
                    .Select(e => new WalletJournalEntry
                    {
                        EsiId          = e.Id,
                        OwnerId        = corpId,
                        OwnerType      = "corporation",
                        Division       = division,
                        Date           = e.Date,
                        RefType        = e.RefType,
                        FirstPartyId   = e.FirstPartyId,
                        SecondPartyId  = e.SecondPartyId,
                        Amount         = (decimal)(e.Amount ?? 0),
                        Balance        = (decimal)(e.Balance ?? 0),
                        Description    = e.Description,
                        Reason         = e.Reason,
                        Tax            = e.Tax.HasValue ? (decimal)e.Tax.Value : null,
                        TaxReceiverId  = e.TaxReceiverId,
                        ContextId      = e.ContextId,
                        ContextIdType  = e.ContextIdType,
                    })
                    .ToList();

                if (newEntries.Count > 0)
                {
                    db.EsiWalletJournal.AddRange(newEntries);
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    foreach (var e in newEntries) existingIds.Add(e.EsiId);
                }

                if (!fullScan && newEntries.Count == 0) { reachedEnd = true; break; }
                if (page >= r.TotalPages) { reachedEnd = true; break; }
            }

            if (interrupted)
                await SetBackfillCompleteAsync(db, corpId, "corporation", "journal", division, false, ct);
            else if (reachedEnd && fullScan)
                await SetBackfillCompleteAsync(db, corpId, "corporation", "journal", division, true, ct);
        }

        return lastResult ?? new PollingResult(true, 200);
    }

    private async Task<PollingResult> FetchCorpWalletTransactionsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // Corp wallet transactions use from_id cursor pagination per division, same as character.
        var existingIds = await db.EsiWalletTransactions
            .Where(t => t.OwnerId == corpId && t.OwnerType == "corporation")
            .Select(t => t.TransactionId)
            .ToHashSetAsync(ct);

        PollingResult? lastResult = null;

        for (int division = 1; division <= 7; division++)
        {
            bool fullScan   = !await IsBackfillCompleteAsync(db, corpId, "corporation", "transactions", division, ct);
            bool interrupted = false, reachedEnd = false;
            long? fromId = null;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var path = fromId.HasValue
                    ? $"corporations/{corpId}/wallets/{division}/transactions/?from_id={fromId.Value}"
                    : $"corporations/{corpId}/wallets/{division}/transactions/";

                var r = await _esi.ExecuteCorpAuthAsync<List<EsiWalletTransaction>>(corpId, path, ct);
                lastResult = FromResult(r);
                if (!r.IsSuccess || r.Data is null) { interrupted = true; break; }
                if (r.Data.Count == 0) { reachedEnd = true; break; }

                var newEntries = r.Data
                    .DistinctBy(t => t.TransactionId)
                    .Where(t => !existingIds.Contains(t.TransactionId))
                    .Select(t => new WalletTransaction
                    {
                        TransactionId = t.TransactionId,
                        OwnerId       = corpId,
                        OwnerType     = "corporation",
                        Division      = division,
                        Date          = t.Date,
                        ClientId      = t.ClientId,
                        LocationId    = t.LocationId,
                        Quantity      = t.Quantity,
                        TypeId        = t.TypeId,
                        UnitPrice     = (decimal)t.UnitPrice,
                        IsBuy         = t.IsBuy,
                        IsPersonal    = t.IsPersonal,
                        JournalRefId  = t.JournalRefId,
                    })
                    .ToList();

                if (newEntries.Count > 0)
                {
                    db.EsiWalletTransactions.AddRange(newEntries);
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    foreach (var e in newEntries) existingIds.Add(e.TransactionId);
                }

                if (r.Data.Count < 2500) { reachedEnd = true; break; }
                if (!fullScan && newEntries.Count == 0) { reachedEnd = true; break; }

                fromId = r.Data.Min(t => t.TransactionId);
            }

            if (interrupted)
                await SetBackfillCompleteAsync(db, corpId, "corporation", "transactions", division, false, ct);
            else if (reachedEnd && fullScan)
                await SetBackfillCompleteAsync(db, corpId, "corporation", "transactions", division, true, ct);
        }

        // An order closed, or something bought: into the assets now. See AssetActivity.
        await _assetActivity.RefreshAsync(ct);

        return lastResult ?? new PollingResult(true, 200);
    }

    private async Task<PollingResult> FetchCorpIndustryJobsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiIndustryJob>(
            corpId, $"corporations/{corpId}/industry/jobs/?include_completed=true", ct);
        if (!r.IsSuccess) return FromResult(r);

        var existingMap = (await db.EsiIndustryJobs
            .Where(j => j.OwnerId == corpId && j.OwnerType == "corporation")
            .ToListAsync(ct))
            .ToDictionary(j => j.JobId);

        foreach (var j in r.Data!)
        {
            if (existingMap.TryGetValue(j.JobId, out var row))
            {
                row.Status               = j.Status;
                row.PauseDate            = j.PauseDate;
                row.CompletedDate        = j.CompletedDate;
                row.CompletedCharacterId = j.CompletedCharacterId;
                row.SuccessfulRuns       = j.SuccessfulRuns;
            }
            else
            {
                db.EsiIndustryJobs.Add(new IndustryJob
                {
                    JobId                = j.JobId,
                    OwnerId              = corpId,
                    OwnerType            = "corporation",
                    InstallerId          = j.InstallerId,
                    FacilityId           = j.FacilityId,
                    StationId            = j.StationId,
                    ActivityId           = j.ActivityId,
                    BlueprintId          = j.BlueprintId,
                    BlueprintTypeId      = j.BlueprintTypeId,
                    BlueprintLocationId  = j.BlueprintLocationId,
                    OutputLocationId     = j.OutputLocationId,
                    Runs                 = j.Runs,
                    Cost                 = (decimal)j.Cost,
                    LicensedRuns         = j.LicensedRuns,
                    Probability          = j.Probability,
                    ProductTypeId        = j.ProductTypeId,
                    Status               = j.Status,
                    Duration             = j.Duration,
                    StartDate            = j.StartDate,
                    EndDate              = j.EndDate,
                    PauseDate            = j.PauseDate,
                    CompletedDate        = j.CompletedDate,
                    CompletedCharacterId = j.CompletedCharacterId,
                    SuccessfulRuns       = j.SuccessfulRuns,
                });
            }
        }

        ReconcileVanishedJobs(existingMap.Values,
            r.Data!.Select(j => j.JobId).ToHashSet(), r.Complete);

        await db.SaveChangesAsync(ct);
        // What a job or contract has done to a hangar, into the assets now rather than at the
        // next asset poll. See AssetActivity.
        await _assetActivity.RefreshAsync(ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpActiveOrdersAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiMarketOrder>(
            corpId, $"corporations/{corpId}/orders/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiMarketOrders
            .Where(o => o.OwnerId == corpId && o.OwnerType == "corporation" && !o.IsHistory)
            .ExecuteDeleteAsync(ct);

        db.EsiMarketOrders.AddRange(r.Data!.Select(o => new MarketOrder
        {
            OrderId      = o.OrderId,
            OwnerId      = corpId,
            OwnerType    = "corporation",
            TypeId       = o.TypeId,
            LocationId   = o.LocationId,
            VolumeTotal  = o.VolumeTotal,
            VolumeRemain = o.VolumeRemain,
            MinVolume    = o.MinVolume,
            Price        = (decimal)o.Price,
            IsBuyOrder   = o.IsBuyOrder,
            Duration     = o.Duration,
            Issued       = o.Issued,
            Range        = o.Range,
            Escrow       = o.Escrow.HasValue ? (decimal)o.Escrow.Value : null,
            IsCorporation = o.IsCorporation,
            RegionId     = o.RegionId,
            State        = o.State,
            IsHistory    = false,
        }));
        await db.SaveChangesAsync(ct);
        // When each order was first and last seen, and what placing or closing one has done to a
        // hangar, into the assets now. See AssetActivity.
        await AssetActivity.SeeOrdersAsync(db, corpId, "corporation", r.Data!.Select(o => o.OrderId).ToList(), r.LastModified, ct);
        await _assetActivity.RefreshAsync(ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpOrderHistoryAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiMarketOrder>(
            corpId, $"corporations/{corpId}/orders/history/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var existingIds = await db.EsiMarketOrders
            .Where(o => o.OwnerId == corpId && o.OwnerType == "corporation" && o.IsHistory)
            .Select(o => o.OrderId)
            .ToHashSetAsync(ct);

        db.EsiMarketOrders.AddRange(r.Data!
            .Where(o => !existingIds.Contains(o.OrderId))
            .Select(o => new MarketOrder
            {
                OrderId      = o.OrderId,
                OwnerId      = corpId,
                OwnerType    = "corporation",
                TypeId       = o.TypeId,
                LocationId   = o.LocationId,
                VolumeTotal  = o.VolumeTotal,
                VolumeRemain = o.VolumeRemain,
                MinVolume    = o.MinVolume,
                Price        = (decimal)o.Price,
                IsBuyOrder   = o.IsBuyOrder,
                Duration     = o.Duration,
                Issued       = o.Issued,
                Range        = o.Range,
                State        = o.State,
                IsHistory    = true,
            }));
        await db.SaveChangesAsync(ct);
        // An order closed, or something bought: into the assets now. See AssetActivity.
        await _assetActivity.RefreshAsync(ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpAssetsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiAsset>(
            corpId, $"corporations/{corpId}/assets/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var roots  = ComputeRootLocations(r.Data!);
        var places = await AssetLocations.LoadAsync(db, ct);

        // ⚠️ Delete and replace in ONE transaction, exactly as FetchAssetsAsync does for a
        // character — and for the same reason, which this side went without until it bit.
        // ExecuteDeleteAsync commits on its own, so between the two statements the corp owns
        // nothing at all as far as the database is concerned.
        //
        // Measured: every standing delivery project reported "project not active" at once.
        // A delivery project names an office_id, and the lookup from office to station is
        // built from these very rows (TypeId 27); a read landing in the gap found no offices,
        // so no delivery config resolved to a station and none of them matched. Nothing was
        // wrong with the projects — the app had briefly lost the ability to recognise them.
        // ⚠️ Held from before the transaction to its commit: see AssetActivity.HoldAsync.
        using var hold = await _assetActivity.HoldAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiAssets
            .Where(a => a.OwnerId == corpId && a.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiAssets.AddRange(r.Data!.Select(a =>
        {
            var root  = roots[a.ItemId];
            var place = places.Resolve(root.RootId, root.RootType);
            return new CharacterAsset
            {
                ItemId           = a.ItemId,
                OwnerId          = corpId,
                OwnerType        = "corporation",
                TypeId           = a.TypeId,
                LocationId       = a.LocationId,
                LocationType     = a.LocationType,
                LocationFlag     = a.LocationFlag,
                Quantity         = a.Quantity,
                IsSingleton      = a.IsSingleton,
                IsBlueprintCopy  = a.IsBlueprintCopy,
                RootLocationId   = root.RootId,
                RootLocationType = root.RootType,
                SolarSystemId    = place.SolarSystemId,
                RegionId         = place.RegionId,
            };
        }));
        await db.SaveChangesAsync(ct);

        // Kept as ESI gave it, with when its copy was current, and what has happened in the
        // game since written on top — in this transaction, so nothing reads the rows without.
        await _assetActivity.TakePollAsync(db, corpId, "corporation", r.LastModified ?? DateTimeOffset.UtcNow, ct);
        await tx.CommitAsync(ct);
        hold.Dispose();

        // The fuel in the corp's structures, for Corp Structures' burn rates. Every structure the
        // corp owns is read, so one whose bay has run dry loses its rows.
        var fuelBays = r.Data!.Where(a => a.LocationFlag == "StructureFuel").ToList();
        var owned    = await db.EsiCorpStructures.Where(s => s.CorporationId == corpId)
                           .Select(s => s.StructureId).ToListAsync(ct);
        await CorpFuelBays.RecordAsync(db, corpId,
            owned.Concat(fuelBays.Select(a => a.LocationId)).Distinct().ToList(),
            fuelBays.Select(a => (a.LocationId, a.TypeId, (long)a.Quantity)),
            DateTimeOffset.UtcNow, ct);

        // Corp offices (OfficeFolder, TypeId=27) and SAG divisions appear as items in the
        // asset list with their own ItemId > 1T. A LocationId > 1T is the actual structure
        // only if it doesn't appear as any ItemId — the chain walks itself:
        // item→CorpSAG→OfficeFolder→structure, and only the structure escapes the filter.
        var ownItemIds = new HashSet<long>(r.Data!
            .Where(a => a.ItemId > 1_000_000_000_000L)
            .Select(a => a.ItemId));
        var structureIds = r.Data!
            .Where(a => a.LocationId > 1_000_000_000_000L)
            .Select(a => a.LocationId)
            .Distinct()
            .Where(id => !ownItemIds.Contains(id))
            .ToList();
        if (structureIds.Count > 0)
        {
            var corp = await db.Corporations.FindAsync([(int)corpId], ct);
            if (corp?.AuthCharacterId > 0)
                await ResolveNewStructureNamesAsync(corp.AuthCharacterId, structureIds, db, ct);
        }
        await AssetLocations.BackfillAsync(db, corpId, "corporation", ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpBlueprintsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiBlueprintData>(
            corpId, $"corporations/{corpId}/blueprints/", ct);
        if (!r.IsSuccess) return FromResult(r);

        // ⚠️ The same delete-then-insert window as the assets above. Blueprint supply nets job
        // and shelf demand against what is owned by reading EsiBlueprints and EsiAssets
        // together, so an empty moment here reads as "we own none of it" and would raise a
        // purchase for prints already sitting in the hangar.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiBlueprints
            .Where(b => b.OwnerId == corpId && b.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiBlueprints.AddRange(r.Data!.Select(b => new CharacterBlueprint
        {
            ItemId             = b.ItemId,
            OwnerId            = corpId,
            OwnerType          = "corporation",
            TypeId             = b.TypeId,
            LocationId         = b.LocationId,
            LocationFlag       = b.LocationFlag,
            Quantity           = b.Quantity,
            TimeEfficiency     = b.TimeEfficiency,
            MaterialEfficiency = b.MaterialEfficiency,
            Runs               = b.Runs,
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await AssetActivity.RecordBlueprintsAsync(db, corpId, "corporation", r.LastModified, ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpContractsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiContractData>(
            corpId, $"corporations/{corpId}/contracts/", ct);
        if (!r.IsSuccess) return FromResult(r);

        // Upsert: update existing rows, insert new ones, retain contracts no longer returned.
        var existing = (await db.EsiContracts
                .Where(c => c.OwnerId == corpId && c.OwnerType == "corporation")
                .ToListAsync(ct))
            .ToDictionary(c => c.ContractId);

        // As the character poll: when these were last seen as they stood, for the ones that have
        // moved on. See ContractRecord.StatusChangedAfter.
        var lastSeen = await ContractLag.LastSeenAsync(db, corpId, "corporation", "corp.contracts", ct);

        foreach (var c in r.Data!)
        {
            if (existing.TryGetValue(c.ContractId, out var row))
            {
                if (row.Status != c.Status) row.StatusChangedAfter = lastSeen;
                row.Status        = c.Status;
                row.AcceptorId    = c.AcceptorId;
                row.DateAccepted  = c.DateAccepted;
                row.DateCompleted = c.DateCompleted;
                row.DateExpired   = c.DateExpired;
            }
            else
            {
                db.EsiContracts.Add(new ContractRecord
                {
                    ContractId          = c.ContractId,
                    OwnerId             = corpId,
                    OwnerType           = "corporation",
                    IssuerId            = c.IssuerId,
                    IssuerCorporationId = c.IssuerCorporationId,
                    AssigneeId          = c.AssigneeId,
                    AcceptorId          = c.AcceptorId,
                    StartLocationId     = c.StartLocationId,
                    EndLocationId       = c.EndLocationId,
                    Type                = c.Type,
                    Status              = c.Status,
                    Title               = c.Title,
                    ForCorporation      = c.ForCorporation,
                    Availability        = c.Availability,
                    DateIssued          = c.DateIssued,
                    DateExpired         = c.DateExpired,
                    DateAccepted        = c.DateAccepted,
                    DateCompleted       = c.DateCompleted,
                    DaysToComplete      = c.DaysToComplete,
                    Price               = (decimal)c.Price,
                    Reward              = (decimal)c.Reward,
                    Collateral          = (decimal)c.Collateral,
                    Buyout              = (decimal)c.Buyout,
                    Volume              = (decimal)c.Volume,
                });
            }
        }
        await db.SaveChangesAsync(ct);
        // What a job or contract has done to a hangar, into the assets now rather than at the
        // next asset poll. See AssetActivity.
        await _assetActivity.RefreshAsync(ct);

        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpContactsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiContactData>(
            corpId, $"corporations/{corpId}/contacts/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiContacts
            .Where(c => c.OwnerId == corpId && c.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiContacts.AddRange(r.Data!.Select(c => new ContactEntry
        {
            OwnerId     = corpId,
            OwnerType   = "corporation",
            ContactId   = c.ContactId,
            ContactType = c.ContactType,
            Standing    = c.Standing,
            IsWatched   = c.IsWatched ?? false,
            IsBlocked   = c.IsBlocked ?? false,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpKillMailsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // ⚠️ Read what we already hold BEFORE paging, not after. ESI re-offers the corporation's
        // whole killmail history on every poll, newest first, and this ran every five minutes: it
        // downloaded every page, then threw away all but the handful it had not seen. For a
        // corporation with a long history that was the entire rate limit for the route, spent on
        // data already in the database — a steady 429 every cycle, for one corporation, for days.
        var existingIds = await db.EsiKillMailRefs
            .Where(k => k.OwnerId == corpId && k.OwnerType == "corporation")
            .Select(k => k.KillMailId)
            .ToHashSetAsync(ct);

        // Newest first, so a page with nothing new means every page after it is older and older
        // still — all of it already stored. Steady state is one page.
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiKillMailRef>(
            corpId, $"corporations/{corpId}/killmails/recent/", ct,
            stopAfterPage: page => page.All(k => existingIds.Contains(k.KillMailId)));
        if (!r.IsSuccess) return FromResult(r);

        db.EsiKillMailRefs.AddRange(r.Data!
            .Where(k => !existingIds.Contains(k.KillMailId))
            .Select(k => new KillMailRef
            {
                OwnerId      = corpId,
                OwnerType    = "corporation",
                KillMailId   = k.KillMailId,
                KillMailHash = k.KillMailHash,
            }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpStandingsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiStandingData>(
            corpId, $"corporations/{corpId}/standings/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiStandings
            .Where(s => s.OwnerId == corpId && s.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiStandings.AddRange(r.Data!.Select(s => new StandingEntry
        {
            OwnerId   = corpId,
            OwnerType = "corporation",
            FromId    = s.FromId,
            FromType  = s.FromType,
            Standing  = s.Standing,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    /// <summary>
    /// Ceiling on newly-discovered public structures per sweep. A guard rail against some future
    /// world where the list is enormous, NOT the pacing mechanism — the resolver's own 200 ms
    /// gap between structures is that, and it is already slower per call than the contract poll's
    /// 100-150 ms. High enough to clear a normal backlog in one sweep: the 744 unknown at the
    /// time of writing cost about two and a half minutes, against a structure sweep that is
    /// already the longest thing polling does.
    ///
    /// <para>The real safety is elsewhere and does not depend on this number: refusals count
    /// toward ESI's error limit, and the resolve loop stops the moment that limit is blocked.</para>
    /// </summary>
    private const int PublicStructureBatch = 1000;

    /// <summary>Between sweeps. The public list changes on the order of days, not minutes.</summary>
    private static readonly TimeSpan PublicStructureSweepEvery = TimeSpan.FromHours(24);

    /// <summary>
    /// How many likely refusals one sweep may ask about — see <see cref="SweepPublicStructuresAsync"/>.
    ///
    /// <para>Under the 30 errors that move the governor off Normal (<see cref="EsiBudget.SpacedBelow"/>),
    /// with room for whatever else fails in the same minute. Slow on purpose: at this rate a fresh
    /// install's ~1,500 takes a couple of months, and each answer is then good for 30 days.</para>
    /// </summary>
    private const int LikelyRefusedPerSweep = 25;

    /// <summary>
    /// Walks the public structure list and hands anything unknown to the normal resolver.
    ///
    /// <para>Every other source of structures is incidental — a killmail, a contract, an asset
    /// location — so what we know stops where our characters have been. This is the one source
    /// that is not about us, and it is where the structures on the map come from for space nobody
    /// here has visited.</para>
    ///
    /// <para>⚠️ Public is not the same as accessible, in either direction. A structure we can dock
    /// at but whose owner has not made it public will not appear, and a public structure may still
    /// refuse the name lookup — which the resolver already records as a failure with a 30-day
    /// backoff, so a refusal costs one call a month rather than one a cycle.</para>
    ///
    /// <para>⚠️ Structures EVE Ref has seen, but lists as not public and could not name, go to the
    /// back and are asked about only <see cref="LikelyRefusedPerSweep"/> at a time. Measured on a
    /// fresh install: 426 of its 433 refusals were in that group, and none of its 912 successes.
    /// Asked all at once, they spent ESI's error budget for most of the first hour — the governor
    /// stepping in every minute and slowing everything else the app was fetching. Asked a few a
    /// day, a character later given docking rights is still found.</para>
    ///
    /// <para>⚠️ So it waits for EVE Ref's first download, which runs later in the same cycle: on a
    /// fresh install the sweep came first and had nothing to sort by. Not stamped while waiting,
    /// so it runs on the next cycle instead of a day later.</para>
    /// </summary>
    private async Task SweepPublicStructuresAsync(AppDbContext db, CancellationToken ct)
    {
        var lastSwept = _prefs.GetLong(AppPreferencesService.PublicStructureSweepKey, 0);
        var now       = DateTimeOffset.UtcNow;

        if (lastSwept > 0 &&
            now - DateTimeOffset.FromUnixTimeSeconds(lastSwept) < PublicStructureSweepEvery)
            return;

        if (!await db.EveRefStructures.AnyAsync(ct)) return;

        var ids = await _esi.GetPublicStructureIdsAsync(ct);
        if (ids is null || ids.Count == 0) return;

        // Stamp the sweep even if the batch below is capped or the resolve loop stops early on
        // the error limit: the timer's job is the daily cadence, and any remainder is picked up
        // on the next sweep.
        await _prefs.SetLongAsync(AppPreferencesService.PublicStructureSweepKey,
                                  now.ToUnixTimeSeconds());

        // Only ones we have never resolved at all. The resolver filters again itself, but doing
        // it here is what keeps the batch to structures that are genuinely new rather than
        // handing it 885 ids it will mostly discard.
        var known = (await db.EsiStructureNames
            .Select(s => s.StructureId).ToListAsync(ct)).ToHashSet();

        // ⚠️ Recent failures are excluded HERE as well as in the resolver. A public structure can
        // still refuse the lookup, and those refusals never produce a row in EsiStructureNames —
        // so without this they would look "unknown" forever and fill the daily batch with the
        // same doomed ids, starving the ones that would actually resolve.
        var failBackoff = DateTimeOffset.UtcNow.AddDays(-30);
        var recentlyFailed = (await db.EsiStructureNameFailures
            .Select(f => new { f.StructureId, f.FailedAt })
            .ToListAsync(ct))
            .Where(f => f.FailedAt > failBackoff)
            .Select(f => f.StructureId)
            .ToHashSet();

        var candidates = ids.Where(id => !known.Contains(id) && !recentlyFailed.Contains(id)).ToList();

        var likelyRefused = (await db.EveRefStructures
            .Where(e => !e.IsPublic && e.Name == "")
            .Select(e => e.StructureId).ToListAsync(ct)).ToHashSet();

        var unknown = candidates.Where(id => !likelyRefused.Contains(id))
            .Concat(candidates.Where(likelyRefused.Contains).Take(LikelyRefusedPerSweep))
            .Take(PublicStructureBatch)
            .ToList();

        PublicStructureSummary =
            string.Format(DataText.PublicStructuresSummary, ids.Count, ids.Count(known.Contains), unknown.Count);

        if (unknown.Count == 0) return;

        StatusText = $"Polling: Resolving {unknown.Count} public structure(s)…";

        var primary = await db.Characters
            .Where(c => c.RefreshToken != "")
            .Select(c => c.Id).FirstOrDefaultAsync(ct);

        await ResolveNewStructureNamesAsync(primary, unknown, db, ct);
    }

    /// <summary>Structures being looked up right now, by any caller (see ResolveNewStructureNamesAsync).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, byte> _structuresInFlight = new();

    /// <summary>Released when disposed.</summary>
    private sealed class StructureClaim(System.Collections.Concurrent.ConcurrentDictionary<long, byte> claims, long id) : IDisposable
    {
        public void Dispose() => claims.TryRemove(id, out _);
    }

    /// <summary>The structure to look up, or null when another caller is looking it up already.</summary>
    private StructureClaim? ClaimStructure(long id) =>
        _structuresInFlight.TryAdd(id, 0) ? new StructureClaim(_structuresInFlight, id) : null;

    // Fetches and caches names for structure IDs missing from EsiStructureNames or older than 30 days.
    // Tries primaryAuthCharId first, then falls back to any other character in the DB.
    // ESI requires esi-universe.read_structures.v1 and docking access to the structure.
    /// <param name="force">
    /// Ignores both skip lists — the freshness window and the failure backoff. Set only for a
    /// user-initiated pull: both gates exist to stop the automatic sweep spending calls on answers
    /// it already has or cannot get, and neither can know that the user just granted themselves
    /// docking rights. A forced call is the user asserting the world changed since we last looked.
    /// </param>
    private async Task ResolveNewStructureNamesAsync(
        long primaryAuthCharId, IReadOnlyList<long> candidateIds, AppDbContext db, CancellationToken ct,
        bool force = false)
    {
        if (candidateIds.Count == 0) return;

        // ⚠️ Nothing our assets prove is not a structure, whoever asks. Each asset poll judges by
        // its own owner's items, so a ship whose asset row is another snapshot's — a character's
        // active ship, a corporation's hangar holding something inside it — passed the "not one of
        // our ItemIds" test, was asked about, failed, and got a NotFound row that the hourly
        // hygiene pass deleted again: the same Sigil removed and reported every hour. Checked here,
        // the one door every caller comes through.
        candidateIds = await _structureSync.RejectNonStructuresAsync(db, candidateIds, ct);
        if (candidateIds.Count == 0) return;

        // Pull only the ID + timestamp columns and do the date comparison in memory —
        // EF Core's SQLite provider cannot translate DateTimeOffset comparisons to SQL.
        var cutoff = DateTimeOffset.UtcNow.AddDays(-30);
        var fresh = (await db.EsiStructureNames
            .Where(s => candidateIds.Contains(s.StructureId))
            .Select(s => new { s.StructureId, s.PulledAt, s.Status })
            .ToListAsync(ct))
            // Fresh only if fully resolved recently — rows from the old name-only resolver (Status 0)
            // are re-queried once to backfill owner/type/position.
            .Where(s => s.PulledAt > cutoff && s.Status == (int)StructureStatus.Resolved)
            .Select(s => s.StructureId)
            .ToHashSet();

        // Also skip structures we recently failed to resolve (no docking rights / gone), so
        // we don't re-poll them every cycle. Retried only after a 30-day backoff, in case
        // access is later granted. (DateTimeOffset filter done in memory — SQLite can't
        // translate it.)
        var failBackoff = DateTimeOffset.UtcNow.AddDays(-30);
        var recentlyFailed = (await db.EsiStructureNameFailures
            .Where(f => candidateIds.Contains(f.StructureId))
            .Select(f => new { f.StructureId, f.FailedAt })
            .ToListAsync(ct))
            .Where(f => f.FailedAt > failBackoff)
            .Select(f => f.StructureId)
            .ToHashSet();

        var toResolve = candidateIds
            .Where(id => force || (!fresh.Contains(id) && !recentlyFailed.Contains(id)))
            .Distinct().ToList();
        if (toResolve.Count == 0) return;

        // If a preferred structure-name character is configured, use only that character.
        // Otherwise try the primary auth char first, then fall back to all others.
        var preferredCharId = _prefs.GetLong(AppPreferencesService.StructureNameCharKey, 0);
        // Authorised characters only. One without a token — never authorised, or retired after
        // the SSO refused it — cannot be asked, and asking through all twelve of them was one
        // "all 12 character(s) failed" per structure, every sweep, with no call ever sent.
        var allCharIds = await db.Characters.Where(c => c.RefreshToken != "").Select(c => c.Id).ToListAsync(ct);
        var charIds = new List<long>();
        if (preferredCharId > 0)
        {
            if (allCharIds.Contains(preferredCharId)) charIds.Add(preferredCharId); // single designated character only
        }
        else
        {
            if (primaryAuthCharId > 0 && allCharIds.Contains(primaryAuthCharId)) charIds.Add(primaryAuthCharId);
            charIds.AddRange(allCharIds.Where(id => id != primaryAuthCharId));
        }

        if (charIds.Count == 0) return;

        foreach (var structId in toResolve)
        {
            ct.ThrowIfCancellationRequested();

            // Skip if the ESI error limit is currently exhausted — avoid piling on more failures.
            if (_esi.IsErrorLimitBlocked) break;

            // ⚠️ One lookup of a structure at a time, app-wide. Two characters' asset polls that
            // both hold items in the same citadel ran this together, each found no row and each
            // added one, and the second save failed on the unique key: the whole assets poll
            // for that character was lost. Whoever is second skips it; the row is there next time.
            using var claim = ClaimStructure(structId);
            if (claim is null) continue;

            var ownerName = charIds.Count > 0 && _charNames.TryGetValue(charIds[0], out var n) ? n : "structure-names";
            using var handle = _log.StartCall(ownerName, $"universe/structures/{structId}/");

            EsiStructureDetail? detail = null;
            EsiCallResult<EsiStructureDetail>? lastResult = null;
            foreach (var charId in charIds)
            {
                lastResult = await _esi.GetStructureAsync(charId, structId, ct);

                // 420 = global error limit exhausted; 429 = per-route limit. Both warrant immediate stop.
                if (lastResult.StatusCode is 420 or 429)
                {
                    var delaySecs = lastResult.RetryAfterSeconds ?? lastResult.ErrorLimitReset ?? 30;
                    await Task.Delay(TimeSpan.FromSeconds(delaySecs), ct);
                    break; // don't try remaining characters — the limit is app-wide
                }

                if (lastResult.IsSuccess && lastResult.Data is not null) { detail = lastResult.Data; break; }
            }

            if (detail is null)
            {
                var sc = lastResult?.StatusCode ?? 0;

                // Nothing was sent — every character is stood down, or ESI is paused — so there
                // is nothing to record and nothing to log; the structure is asked for next sweep.
                if (lastResult?.NotSent == true) continue;   // disposal drops the in-progress row without a log entry

                handle.Complete(false, sc, $"all {charIds.Count} character(s) failed");

                // 403 (no docking rights) and 404 (structure gone) are persistent — flag the
                // structure so we stop re-polling it until the backoff expires. 502 is a
                // transient ESI error, so don't flag it.
                if (sc is 403 or 404)
                {
                    var fail = await db.EsiStructureNameFailures.FindAsync([structId], ct);
                    if (fail is null)
                    {
                        fail = new StructureNameFailure { StructureId = structId };
                        db.EsiStructureNameFailures.Add(fail);
                    }
                    fail.FailedAt   = DateTimeOffset.UtcNow;
                    fail.StatusCode = sc;

                    // Record the structure itself with a status so the Structure Browser still lists
                    // it (403 = no docking rights; 404 = gone). Don't clobber a previously-resolved
                    // name/details — a 404 after unanchor keeps the last known info.
                    var srow = await db.EsiStructureNames.FindAsync([structId], ct);
                    if (srow is null)
                    {
                        srow = new StructureName { StructureId = structId };
                        db.EsiStructureNames.Add(srow);
                    }
                    if (srow.Status != (int)StructureStatus.Resolved || sc == 404)
                        srow.Status = sc == 403 ? (int)StructureStatus.NoAccess : (int)StructureStatus.NotFound;

                    await db.SaveChangesAsync(ct);
                }
                // 403/404/502 are expected ESI responses — not app errors.
                else if (sc is not (420 or 429))
                    _errorLogger.Log( // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                        "GetStructureAsync",
                        $"StructureId={structId}",
                        $"HTTP {sc}: all {charIds.Count} character(s) failed",
                        lastResult?.Error);
            }
            else
            {
                // The detail came from lastResult.Data, so lastResult is always set here.
                handle.Complete(true, lastResult!.StatusCode);

                // The owning corp's alliance (public endpoint) — for the Structure Browser filter.
                long allianceId = 0;
                if (detail.OwnerId is > 0 and <= int.MaxValue)
                {
                    try { allianceId = (await _esi.GetCorporationPublicAsync((int)detail.OwnerId, ct))?.AllianceId ?? 0; }
                    catch { /* alliance is best-effort; leave 0 on failure */ }
                }

                var entry = await db.EsiStructureNames.FindAsync([structId], ct);
                if (entry is null)
                {
                    entry = new StructureName { StructureId = structId };
                    db.EsiStructureNames.Add(entry);
                }
                entry.Name          = detail.Name;
                entry.SolarSystemId = detail.SolarSystemId;
                entry.OwnerId       = detail.OwnerId;
                entry.AllianceId    = allianceId;
                entry.TypeId        = detail.TypeId ?? 0;
                entry.X             = detail.Position?.X ?? 0;
                entry.Y             = detail.Position?.Y ?? 0;
                entry.Z             = detail.Position?.Z ?? 0;
                entry.Status        = (int)StructureStatus.Resolved;
                entry.PulledAt      = DateTimeOffset.UtcNow;

                // Access regained — clear any prior failure flag.
                var oldFail = await db.EsiStructureNameFailures.FindAsync([structId], ct);
                if (oldFail is not null) db.EsiStructureNameFailures.Remove(oldFail);

                await db.SaveChangesAsync(ct);
            }

            // Pace calls to avoid burning through ESI's error rate limit.
            await Task.Delay(200, ct);
        }
    }

    // Local-only (no ESI): compute nearest celestials for any pending structures. Cheap and
    // idempotent — the Structure Browser calls this on refresh so nearest fills after an SDE import
    // without needing a full ESI resolve pass.
    public async Task RefreshNearestCelestialsAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await BackfillNearestCelestialsAsync(db, ct);
    }

    // Labels each resolved structure with the nearest planet/moon/stargate in its system (3D
    // distance). Only fills structures that have a position but no nearest yet; no-ops until the SDE
    // celestial table is populated (a re-import). Structures don't move, so this runs once per row.
    private async Task BackfillNearestCelestialsAsync(AppDbContext db, CancellationToken ct)
    {
        var pending = await db.EsiStructureNames
            .Where(s => s.NearestCelestialId == 0 && (s.X != 0 || s.Y != 0 || s.Z != 0))
            .ToListAsync(ct);
        if (pending.Count == 0) return;

        foreach (var group in pending.GroupBy(s => s.SolarSystemId))
        {
            if (group.Key == 0) continue;
            var cels = await db.SdeCelestials.AsNoTracking()
                .Where(c => c.SolarSystemId == group.Key).ToListAsync(ct);
            if (cels.Count == 0) continue;   // celestials not imported for this system yet

            foreach (var s in group)
            {
                SdeCelestial? best = null;
                double bestD = double.MaxValue;
                foreach (var c in cels)
                {
                    double dx = c.X - s.X, dy = c.Y - s.Y, dz = c.Z - s.Z;
                    double d = dx * dx + dy * dy + dz * dz;
                    if (d < bestD) { bestD = d; best = c; }
                }
                if (best is not null)
                {
                    s.NearestCelestialId = best.ItemId;
                    s.NearestCelestial   = best.Name;
                }
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Tries one structure now, on demand, and reports the status it ended on.
    ///
    /// <para>Forced past both skip lists: a 403 parks a structure for thirty days and a success
    /// parks it for thirty more, which is right for the sweep but wrong for a button whose whole
    /// purpose is to ask again. Everything else — the failure row, the status, the celestial —
    /// is written by the same resolver the sweep uses, so a manual pull and an automatic one
    /// leave the row in the same state.</para>
    /// </summary>
    public async Task<StructureStatus> RetryStructureAsync(long structureId, CancellationToken ct = default)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            await ResolveNewStructureNamesAsync(0, [structureId], db, ct, force: true);
            await BackfillNearestCelestialsAsync(db, ct);
            await _structureSync.SyncAsync(ct);

            var row = await db.EsiStructureNames.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StructureId == structureId, ct);

            return row is null ? StructureStatus.Pending : (StructureStatus)row.Status;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(EsiPollingService), nameof(RetryStructureAsync), ex);
            return StructureStatus.Pending;
        }
    }

    /// <summary>
    /// Imports EVE Ref's structure snapshot, no more than once a day.
    ///
    /// <para>Gated on its own watermark rather than the sweep's cadence: the sweep runs hourly and
    /// this is a third-party file that is neither ours to hammer nor changing that fast.</para>
    /// </summary>
    private async Task<(int Seen, int Filled)> SweepEveRefStructuresAsync(CancellationToken ct)
    {
        var last = _prefs.GetLong(AppPreferencesService.EveRefStructureFetchKey, 0);
        var now  = DateTimeOffset.UtcNow;

        if (last > 0 && now - DateTimeOffset.FromUnixTimeSeconds(last) < TimeSpan.FromDays(1))
            return (0, 0);

        var (imported, filled) = await _eveRefStructures.RefreshAsync(ct);

        // Stamped only on a real answer, so a failed fetch is retried on the next sweep rather
        // than parked for a day.
        if (imported > 0)
            await _prefs.SetLongAsync(AppPreferencesService.EveRefStructureFetchKey,
                                      now.ToUnixTimeSeconds());

        return (imported, filled);
    }

    /// <summary>
    /// Asks ESI about one structure and hands back what it said, without committing anything to
    /// the app's own table.
    ///
    /// <para>Split from <see cref="RetryStructureAsync"/> so "add by location ID" can show the
    /// caller what an id turns out to be before they accept it. A typed id can be a typo, and
    /// there is no way to remove a structure from the table once it is in — so the look is
    /// deliberately separate from the commit.</para>
    ///
    /// <para>Writing to EsiStructureNames is not a commitment: that table is ESI's cache, and
    /// caching an answer we just paid a call for is the point of it.</para>
    /// </summary>
    public async Task<StructureName?> LookupStructureAsync(long structureId, CancellationToken ct = default)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            await ResolveNewStructureNamesAsync(0, [structureId], db, ct, force: true);
            await BackfillNearestCelestialsAsync(db, ct);

            return await db.EsiStructureNames.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StructureId == structureId, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(EsiPollingService), nameof(LookupStructureAsync), ex);
            return null;
        }
    }

    /// <summary>Copies what ESI resolved into the app's own structure table. Exposed so the
    /// Structure Browser can commit an added id without taking a second dependency on the sync
    /// service — this class already owns it.</summary>
    public Task<int> SyncStructuresAsync(CancellationToken ct = default) => _structureSync.SyncAsync(ct);

    /// <summary>
    /// Resolves these structure ids now and copies the answers into the browser's table, awaited,
    /// so a caller that has just introduced ids nothing else knows about can hand back a finished
    /// picture rather than one that fills in later.
    ///
    /// <para>⚠️ Not <see cref="ForceResolveStructureNamesAsync"/> with a shorter list. That one
    /// gathers every id from every source and then runs the public-structure sweep and the
    /// celestial backfill behind it — minutes of work whose result the caller does not need, with
    /// the handful of ids it does care about buried inside. This resolves exactly what it is
    /// given.</para>
    ///
    /// <para>Freshness and the 30-day refusal backoff still apply, so calling it for a structure
    /// that has just been asked about costs nothing, and one we have no docking rights to is not
    /// re-asked on every import.</para>
    /// </summary>
    public async Task ResolveStructuresNowAsync(IReadOnlyList<long> structureIds, CancellationToken ct = default)
    {
        var ids = structureIds.Distinct().ToList();
        if (ids.Count == 0) return;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // The resolver reads freshness off these rows, and the periodic sweep finds any that
            // stayed unresolved and retries them later.
            var known = new HashSet<long>(await db.EsiStructureNames
                .Where(s => ids.Contains(s.StructureId))
                .Select(s => s.StructureId).ToListAsync(ct));

            var epoch = DateTimeOffset.FromUnixTimeSeconds(0);
            foreach (var id in ids.Where(id => !known.Contains(id)))
                db.EsiStructureNames.Add(new StructureName
                {
                    StructureId = id, Status = (int)StructureStatus.Pending, PulledAt = epoch,
                });
            await db.SaveChangesAsync(ct);

            StatusText = $"Resolving {ids.Count} structure(s)…";
            await ResolveNewStructureNamesAsync(0, ids, db, ct);

            // ⚠️ The copy is part of the job. Without it the answers sit in the ESI table and the
            // browser, which reads the app's own, still shows nothing — which is the whole
            // complaint this method exists to answer.
            await _structureSync.SyncAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _errorLogger.Log("EsiPollingService", nameof(ResolveStructuresNowAsync), ex);
        }
    }

    public async Task ForceResolveStructureNamesAsync(CancellationToken ct = default)
    {
        StatusText = "Resolving structure names…";
        StructureSweepRunning = true;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // A LocationId > 1T is a real player structure only if it doesn't appear as
            // an ItemId in EsiAssets. Office folders, CorpSAG divisions, ships, and
            // containers all have ItemId > 1T and self-exclude. The chain walks itself:
            // item→CorpSAG→OfficeFolder→structure; only the terminal structure escapes.
            const long T = EveIds.PlayerStructureThreshold;
            var ids = new HashSet<long>();

            // Assets — a location ID > 1T is a real external structure only if it is NOT itself an
            // owned ItemId (offices, CorpSAG divisions, ships, containers all self-exclude).
            var knownItemIds = new HashSet<long>(await db.EsiAssets
                .Where(a => a.ItemId > T).Select(a => a.ItemId).ToListAsync(ct));
            foreach (var id in await db.EsiAssets.Where(a => a.LocationId > T)
                .Select(a => a.LocationId).Distinct().ToListAsync(ct))
                if (!knownItemIds.Contains(id)) ids.Add(id);

            // Corp structures.
            foreach (var id in await db.EsiCorpStructures.Select(s => s.StructureId).Distinct().ToListAsync(ct))
                ids.Add(id);

            // Contracts (incl. public) — start/end locations are always stations or structures.
            foreach (var id in await db.EsiContracts.Where(c => c.StartLocationId != null && c.StartLocationId > T)
                .Select(c => c.StartLocationId!.Value).Distinct().ToListAsync(ct)) ids.Add(id);
            foreach (var id in await db.EsiContracts.Where(c => c.EndLocationId != null && c.EndLocationId > T)
                .Select(c => c.EndLocationId!.Value).Distinct().ToListAsync(ct)) ids.Add(id);

            // Industry job facilities and blueprint/output locations.
            //
            // ⚠️ The same self-exclusion the assets branch above uses, and for a stronger reason:
            // a job's blueprint and output locations are CONTAINERS by nature. ESI answers with the
            // corp office or division the prints came from and the output went to, not the
            // structure around them — twelve of the ids reachable this way are Offices, category 3.
            // Anything that is itself an owned item is not the structure it sits in.
            foreach (var id in await db.EsiIndustryJobs.Where(j => j.StationId > T)
                .Select(j => j.StationId).Distinct().ToListAsync(ct))
                if (!knownItemIds.Contains(id)) ids.Add(id);
            foreach (var id in await db.EsiIndustryJobs.Where(j => j.BlueprintLocationId > T)
                .Select(j => j.BlueprintLocationId).Distinct().ToListAsync(ct))
                if (!knownItemIds.Contains(id)) ids.Add(id);
            foreach (var id in await db.EsiIndustryJobs.Where(j => j.OutputLocationId > T)
                .Select(j => j.OutputLocationId).Distinct().ToListAsync(ct))
                if (!knownItemIds.Contains(id)) ids.Add(id);

            // Market orders and wallet transactions.
            foreach (var id in await db.EsiMarketOrders.Where(o => o.LocationId > T)
                .Select(o => o.LocationId).Distinct().ToListAsync(ct)) ids.Add(id);
            foreach (var id in await db.EsiWalletTransactions.Where(w => w.LocationId > T)
                .Select(w => w.LocationId).Distinct().ToListAsync(ct)) ids.Add(id);

            // Facilities an Indy Parks entry is linked to. Unlike everything above, these need not
            // be anywhere in our own data at all — a park imported from someone else names their
            // structures, and this is the only place those ids appear.
            foreach (var id in await db.IndyStructures.Where(s => s.RealStructureId != null && s.RealStructureId > T)
                .Select(s => s.RealStructureId!.Value).Distinct().ToListAsync(ct)) ids.Add(id);

            // Any already-tracked structure that isn't fully resolved yet (old name-only rows, or
            // placeholders whose source data has since rolled out of the other tables).
            foreach (var id in await db.EsiStructureNames
                .Where(s => s.Status != (int)StructureStatus.Resolved)
                .Select(s => s.StructureId).ToListAsync(ct)) ids.Add(id);

            // Drop anything our own assets identify as something other than a structure before it
            // is seeded. The heuristic above cannot catch a ship whose own asset row arrived on a
            // different page, and an Asset Safety Wrap almost always does.
            ids = (await _structureSync.RejectNonStructuresAsync(db, ids, ct)).ToHashSet();

            // Seed placeholder rows so newly-seen structures appear in the browser (as Pending)
            // even before their details resolve.
            var existing = new HashSet<long>(await db.EsiStructureNames.Select(s => s.StructureId).ToListAsync(ct));
            var epoch    = DateTimeOffset.FromUnixTimeSeconds(0);
            foreach (var id in ids)
                if (!existing.Contains(id))
                    db.EsiStructureNames.Add(new StructureName
                    {
                        StructureId = id, Status = (int)StructureStatus.Pending, PulledAt = epoch,
                    });
            await db.SaveChangesAsync(ct);

            var structureIds = ids.ToList();
            StatusText = $"Polling: Resolving {structureIds.Count} structure(s)…";
            await ResolveNewStructureNamesAsync(0, structureIds, db, ct);

            // Last, and on its own daily timer: everything above is a structure we have touched,
            // this is the one source that finds structures we have not. Kept after the others so
            // a large public backlog never delays resolving the ones we actually use.
            await SweepPublicStructuresAsync(db, ct);

            await BackfillNearestCelestialsAsync(db, ct);

            // Clear out anything already in the table that our assets identify as not a structure,
            // before the sync copies it into the table the user is about to curate by hand.
            var removedWhat = new List<string>();
            var purged = await _structureSync.PurgeNonStructuresAsync(removedWhat, ct);
            if (purged > 0)
                _errorLogger.Log(nameof(EsiPollingService), "Structure hygiene", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                    $"Removed {purged:N0} row(s) our assets identify as ships, containers or " +
                     "asset-safety wraps rather than structures: " +
                     (removedWhat.Count > 0 ? string.Join("; ", removedWhat) : "id not in assets"));

            // Copy what ESI resolved into the app's own table, which is what the Structure Browser
            // reads and edits. One direction only — nothing the user types can travel back into
            // the polled table.
            var synced = await _structureSync.SyncAsync(ct);

            // Assets supersede hand-entered fittings. Once the game says what is fitted, a typed
            // answer can only agree redundantly or contradict it, so it goes.
            var superseded = await _structureSync.ClearSupersededFittingsAsync(ct);

            // EVE Ref's snapshot, for the structures ESI will not describe. Daily: it is
            // published hourly, but a name or system changes on the scale of months and the file
            // is ~855 KB. Runs before the Indy Parks step so a system it supplies is in place
            // before anything reads the structure table.
            var (everefSeen, everefFilled) = await SweepEveRefStructuresAsync(ct);

            // Bring linked Indy Parks entries into agreement with the structures they describe.
            // Runs after the others on purpose: it decides direction from what assets say, so
            // it must see the same picture they have just settled.
            var linked = await _indyLink.SyncAllAsync(ct);

            // Counted after the work, from the table itself, so the figures describe what is
            // actually there rather than what this pass happened to touch.
            var total    = await db.Structures.CountAsync(ct);
            var resolved = await db.Structures.CountAsync(s => s.TypeId != 0, ct);

            // ⚠️ Reported here, not to the error log. Both of these change data behind the user's
            // back — a hand-entered fitting deleted, a park's rigs rewritten — so they have to be
            // visible somewhere, but neither is a fault and filing them as errors makes that log
            // useless for finding the things that are. Only mentioned when non-zero: a summary
            // that always ends "0 superseded · 0 linked" trains people to stop reading it.
            var parts = new List<string>
            {
                string.Format(DataText.StructureSweepCounts, structureIds.Count, synced, purged, total, resolved),
            };
            if (superseded > 0)   parts.Add(string.Format(DataText.StructureSweepSuperseded, superseded));
            if (everefSeen > 0)   parts.Add(string.Format(DataText.StructureSweepEveRef, everefSeen, everefFilled));
            if (linked > 0)       parts.Add(string.Format(DataText.StructureSweepLinked, linked));

            StructureSweepSummary = string.Join(" · ", parts);

            StructureSweepAt = DateTimeOffset.UtcNow;

            StatusText = structureIds.Count == 0
                ? "Polling: No structure IDs found in assets"
                : $"Polling: Structure names resolved ({structureIds.Count} IDs)";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            StatusText = "Polling: Structure name resolve failed";
            StructureSweepSummary = string.Format(DataText.StructureSweepFailed, ex.Message);
            _errorLogger.Log("EsiPollingService", "ForceResolveStructureNamesAsync", ex);
        }
        finally { StructureSweepRunning = false; }
    }

    private async Task<PollingResult> FetchCorpStructuresAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiCorpStructureEntry>(
            corpId, $"corporations/{corpId}/structures/", ct);
        if (!r.IsSuccess) return FromResult(r);

        // One transaction for the structures and their services, so a reader never sees the one
        // replaced and the other not yet — nor the corp with no structures at all in between.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiCorpStructureServices.Where(s => s.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpStructureServices.AddRange(r.Data!
            .SelectMany(s => (s.Services ?? [])
                .DistinctBy(v => v.Name)
                .Select(v => new CorpStructureService
                {
                    CorporationId = corpId,
                    StructureId   = s.StructureId,
                    Name          = v.Name,
                    State         = v.State,
                })));

        await db.EsiCorpStructures.Where(s => s.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpStructures.AddRange(r.Data!.Select(s => new CorpStructure
        {
            CorporationId      = corpId,
            StructureId        = s.StructureId,
            // The name ESI sends with the list. Kept, so a rename is picked up on the next poll;
            // the jump bridges read their destination from it ("A » B - label").
            Name               = s.Name ?? "",
            TypeId             = s.TypeId,
            SystemId           = s.SystemId,
            ProfileId          = s.ProfileId,
            State              = s.State,
            StateTimerStart    = s.StateTimerStart,
            StateTimerEnd      = s.StateTimerEnd,
            UnanchorsAt        = s.UnanchorsAt,
            FuelExpires        = s.FuelExpires,
            NextReinforceApply = s.NextReinforceApply,
            NextReinforceHour  = s.NextReinforceHour,
            ReinforceHour      = s.ReinforceHour,
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // A structure gone from the list takes its fuel readings with it. Towers' bays are the
        // starbase poll's to clear.
        var standing = r.Data!.Select(s => s.StructureId).ToList();
        var towers   = await db.EsiCorpStarbases.Where(b => b.CorporationId == corpId)
                           .Select(b => b.StarbaseId).ToListAsync(ct);
        await db.EsiCorpFuelBays
            .Where(b => b.CorporationId == corpId
                     && !standing.Contains(b.LocationId) && !towers.Contains(b.LocationId))
            .ExecuteDeleteAsync(ct);

        var corp = await db.Corporations.FindAsync([(int)corpId], ct);
        if (corp?.AuthCharacterId > 0)
        {
            var structureIds = r.Data!.Select(s => s.StructureId).ToList();
            await ResolveNewStructureNamesAsync(corp.AuthCharacterId, structureIds, db, ct);
        }

        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpStarbasesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiCorpStarbaseEntry>(
            corpId, $"corporations/{corpId}/starbases/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiCorpStarbases.Where(s => s.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpStarbases.AddRange(r.Data!.Select(s => new CorpStarbase
        {
            CorporationId   = corpId,
            StarbaseId      = s.StarbaseId,
            TypeId          = s.TypeId,
            SystemId        = s.SystemId,
            MoonId          = s.MoonId,
            State           = s.State,
            UnanchorAt      = s.UnanchorAt,
            ReinforcedUntil = s.ReinforcedUntil,
            OnlinedSince    = s.OnlinedSince,
        }));
        await db.SaveChangesAsync(ct);

        await FetchStarbaseDetailsAsync(corpId, r.Data!, db, ct);
        return FromResult(r);
    }

    /// <summary>
    /// Each tower's settings and fuel, one call a tower.
    ///
    /// <para>The detail wants a Director where the list wants less, so the list can succeed and
    /// every detail fail. The first refusal ends the round — the rest would be refused too, and
    /// each one spends the error budget everything else shares. What was read before stays, and the
    /// round's result stays the list's: a missing role here must not mark the starbase list denied.</para>
    /// </summary>
    private async Task FetchStarbaseDetailsAsync(
        long corpId, List<EsiCorpStarbaseEntry> towers, AppDbContext db, CancellationToken ct)
    {
        var now      = DateTimeOffset.UtcNow;
        var details  = new List<CorpStarbaseDetail>();
        var fuel     = new List<(long, int, long)>();
        var readIds  = new List<long>();

        foreach (var t in towers)
        {
            var d = await _esi.ExecuteCorpAuthAsync<EsiCorpStarbaseDetail>(
                corpId, $"corporations/{corpId}/starbases/{t.StarbaseId}/?system_id={t.SystemId}", ct);
            if (!d.IsSuccess || d.Data is not { } s) break;

            readIds.Add(t.StarbaseId);
            details.Add(new CorpStarbaseDetail
            {
                CorporationId            = corpId,
                StarbaseId               = t.StarbaseId,
                AllowAllianceMembers     = s.AllowAllianceMembers,
                AllowCorporationMembers  = s.AllowCorporationMembers,
                Anchor                   = s.Anchor,
                Unanchor                 = s.Unanchor,
                Online                   = s.Online,
                Offline                  = s.Offline,
                FuelBayTake              = s.FuelBayTake,
                FuelBayView              = s.FuelBayView,
                AttackIfAtWar            = s.AttackIfAtWar,
                AttackIfSecurityDropping = s.AttackIfSecurityDropping,
                AttackSecurityThreshold  = s.AttackSecurityThreshold,
                AttackStandingThreshold  = s.AttackStandingThreshold,
                UseAllianceStandings     = s.UseAllianceStandings,
                PulledAt                 = now,
            });
            fuel.AddRange((s.Fuels ?? []).Select(f => (t.StarbaseId, f.TypeId, (long)f.Quantity)));
        }

        // Towers no longer anchored lose their settings and their bays.
        var anchored = towers.Select(t => t.StarbaseId).ToHashSet();
        var gone = (await db.EsiCorpStarbaseDetails.Where(d => d.CorporationId == corpId)
                .Select(d => d.StarbaseId).ToListAsync(ct))
            .Where(id => !anchored.Contains(id)).ToList();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (gone.Count > 0)
        {
            await db.EsiCorpStarbaseDetails
                .Where(d => d.CorporationId == corpId && gone.Contains(d.StarbaseId)).ExecuteDeleteAsync(ct);
            await db.EsiCorpFuelBays
                .Where(b => b.CorporationId == corpId && gone.Contains(b.LocationId)).ExecuteDeleteAsync(ct);
        }
        if (readIds.Count > 0)
        {
            await db.EsiCorpStarbaseDetails
                .Where(d => d.CorporationId == corpId && readIds.Contains(d.StarbaseId)).ExecuteDeleteAsync(ct);
            db.EsiCorpStarbaseDetails.AddRange(details);
            await db.SaveChangesAsync(ct);
            await CorpFuelBays.RecordAsync(db, corpId, readIds, fuel, now, ct);
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// The corporation's skyhooks and each one's detail: state, whether it is producing, its
    /// reagents, its reinforcement timer and theft window, and its workforce (lowered by a
    /// mercenary den attached to it). Both want a Station_Manager.
    ///
    /// <para>The first refused detail ends the pass, as with towers. A skyhook keeps the last
    /// detail read; one gone from the list goes, with its reagents.</para>
    /// </summary>
    private async Task<PollingResult> FetchCorpSkyhooksAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAuthAsync<EsiSkyhookListing>(
            corpId, $"https://esi.evetech.net/corporations/{corpId}/structures/skyhooks", ct);
        if (!r.IsSuccess) return FromResult(r);

        var listed = r.Data?.Skyhooks ?? [];
        var read   = new List<EsiSkyhookDetail>();
        foreach (var s in listed)
        {
            var d = await _esi.ExecuteCorpAuthAsync<EsiSkyhookDetail>(
                corpId, $"https://esi.evetech.net/corporations/{corpId}/structures/skyhooks/{s.Id}", ct);
            if (!d.IsSuccess || d.Data is null) break;
            read.Add(d.Data);
        }

        var now    = DateTimeOffset.UtcNow;
        var ids    = listed.Select(s => s.Id).ToList();
        var stored = await db.EsiCorpSkyhooks.Where(s => s.CorporationId == corpId).ToListAsync(ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.EsiCorpSkyhookReagents
            .Where(x => x.CorporationId == corpId && !ids.Contains(x.SkyhookId)).ExecuteDeleteAsync(ct);
        db.EsiCorpSkyhooks.RemoveRange(stored.Where(s => !ids.Contains(s.SkyhookId)));
        foreach (var s in listed.Where(x => stored.All(st => st.SkyhookId != x.Id)))
        {
            var row = new CorpSkyhook { CorporationId = corpId, SkyhookId = s.Id, PlanetId = s.PlanetId };
            db.EsiCorpSkyhooks.Add(row);
            stored.Add(row);
        }
        foreach (var d in read)
        {
            var row = stored.First(s => s.SkyhookId == d.Id);
            row.PlanetId           = d.PlanetId;
            row.State              = d.State;
            row.IsActive           = d.IsActive;
            row.EffectiveWorkforce = d.EffectiveWorkforce;
            row.ReinforcedUntil    = d.ReinforcementTimer?.End;
            row.TheftStart         = d.TheftVulnerability?.Start;
            row.TheftEnd           = d.TheftVulnerability?.End;
            row.PulledAt           = now;
        }
        await db.SaveChangesAsync(ct);

        var readIds = read.Select(d => d.Id).ToList();
        if (readIds.Count > 0)
        {
            await db.EsiCorpSkyhookReagents
                .Where(x => x.CorporationId == corpId && readIds.Contains(x.SkyhookId)).ExecuteDeleteAsync(ct);
            db.EsiCorpSkyhookReagents.AddRange(read.SelectMany(d => (d.Reagents ?? [])
                .GroupBy(g => g.TypeId).Select(g => g.First())
                .Select(g => new CorpSkyhookReagent
                {
                    CorporationId  = corpId,
                    SkyhookId      = d.Id,
                    TypeId         = g.TypeId,
                    SecuredStock   = g.SecuredStock,
                    UnsecuredStock = g.UnsecuredStock,
                    LastCycle      = g.LastCycle,
                })));
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpFacilitiesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAuthAsync<List<EsiCorpFacilityEntry>>(
            corpId, $"corporations/{corpId}/facilities/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiCorpFacilities.Where(f => f.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpFacilities.AddRange(r.Data!.Select(f => new CorpFacility
        {
            CorporationId = corpId,
            FacilityId    = f.FacilityId,
            TypeId        = f.TypeId,
            SystemId      = f.SystemId,
            RegionId      = f.RegionId,
            TaxRate       = f.TaxRate,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpMembersAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAuthAsync<List<long>>(
            corpId, $"corporations/{corpId}/members/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiCorpMembers.Where(m => m.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpMembers.AddRange(r.Data!.Select(charId => new CorpMember
        {
            CorporationId = corpId,
            CharacterId   = charId,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    /// <summary>
    /// Corp member tracking. Stores the current values, and — because ESI only ever reports
    /// the LAST logon rather than a history — also appends a row to EsiCorpMemberSessions
    /// whenever a member's logon timestamp differs from the one already recorded. That is
    /// the only way to build the dated login history that per-month reporting needs; it is
    /// necessarily forward-only and cannot reconstruct months that predate it, and a member
    /// who logs in and out again between two polls is missed entirely.
    /// </summary>
    private async Task<PollingResult> FetchCorpMemberTrackingAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAuthAsync<List<EsiMemberTrackingEntry>>(
            corpId, $"corporations/{corpId}/membertracking/", ct);
        if (!r.IsSuccess) return FromResult(r);

        var now      = DateTimeOffset.UtcNow;
        var existing = await db.EsiCorpMemberTracking
            .Where(t => t.CorporationId == corpId)
            .ToDictionaryAsync(t => t.CharacterId, ct);

        // Logons already recorded, so a re-poll cannot insert the same one twice.
        var knownLogons = (await db.EsiCorpMemberSessions
                .Where(s => s.CorporationId == corpId)
                .Select(s => new { s.CharacterId, s.LogonDate })
                .ToListAsync(ct))
            .Select(s => (s.CharacterId, s.LogonDate))
            .ToHashSet();

        foreach (var m in r.Data!)
        {
            if (!existing.TryGetValue(m.CharacterId, out var row))
            {
                row = new CorpMemberTracking { CorporationId = corpId, CharacterId = m.CharacterId };
                db.EsiCorpMemberTracking.Add(row);
                existing[m.CharacterId] = row;
            }

            row.StartDate  = m.StartDate;
            row.LogonDate  = m.LogonDate;
            row.LogoffDate = m.LogoffDate;
            row.LocationId = m.LocationId;
            row.ShipTypeId = m.ShipTypeId;
            row.BaseId     = m.BaseId;
            row.UpdatedAt  = now;

            if (m.LogonDate is { } logon && knownLogons.Add((m.CharacterId, logon)))
                db.EsiCorpMemberSessions.Add(new CorpMemberSession
                {
                    CorporationId = corpId,
                    CharacterId   = m.CharacterId,
                    LogonDate     = logon,
                    LogoffDate    = m.LogoffDate,
                    LocationId    = m.LocationId,
                    ShipTypeId    = m.ShipTypeId,
                    RecordedAt    = now,
                });
        }

        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpRolesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAuthAsync<List<EsiCorpRoleEntry>>(
            corpId, $"corporations/{corpId}/roles/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiCorpMemberRoles.Where(rr => rr.CorporationId == corpId).ExecuteDeleteAsync(ct);

        var rows = new List<CorpMemberRole>();
        foreach (var entry in r.Data!)
        {
            void Add(List<string>? roles, string roleType)
            {
                if (roles is null) return;
                rows.AddRange(roles.Select(role => new CorpMemberRole
                {
                    CorporationId = corpId,
                    CharacterId   = entry.CharacterId,
                    Role          = role,
                    RoleType      = roleType,
                }));
            }
            Add(entry.Roles,          "role");
            Add(entry.RolesAtHq,      "role_at_hq");
            Add(entry.RolesAtBase,    "role_at_base");
            Add(entry.RolesAtOther,   "role_at_other");
        }

        db.EsiCorpMemberRoles.AddRange(rows);
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpTitlesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAuthAsync<List<EsiCorpTitleEntry>>(
            corpId, $"corporations/{corpId}/titles/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiCorpTitles.Where(t => t.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpTitles.AddRange(r.Data!.Select(t => new CorpTitle
        {
            CorporationId = corpId,
            TitleId       = t.TitleId,
            Name          = t.Name,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private async Task<PollingResult> FetchCorpMedalsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiCorpMedalEntry>(
            corpId, $"corporations/{corpId}/medals/", ct);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiCorpMedals.Where(m => m.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpMedals.AddRange(r.Data!.Select(m => new CorpMedal
        {
            CorporationId = corpId,
            MedalId       = m.MedalId,
            Title         = m.Title,
            Description   = m.Description,
            CreatorId     = m.CreatorId,
            CreatedAt     = m.CreatedAt,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    // New API: no /latest/ prefix — use absolute URL so HttpClient.BaseAddress is bypassed.
    private const string NewApiBase = "https://esi.evetech.net/";

    private async Task<PollingResult> FetchCorpMiningExtractionsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // 404 = corp has no active moon extractions (legitimate empty state)
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiCorpMiningExtractionEntry>(
            corpId, $"{NewApiBase}corporation/{corpId}/mining/extractions", ct,
            extraHeaders: s_miningHeaders);
        if (r.StatusCode == 404) return new PollingResult(true, 404, null);
        if (!r.IsSuccess) return FromResult(r);

        await db.EsiCorpMiningExtractions.Where(e => e.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpMiningExtractions.AddRange(r.Data!.Select(e => new CorpMiningExtraction
        {
            CorporationId       = corpId,
            MoonId              = e.MoonId,
            StructureId         = e.StructureId,
            ExtractionStartTime = e.ExtractionStartTime,
            ChunkArrivalTime    = e.ChunkArrivalTime,
            NaturalDecayTime    = e.NaturalDecayTime,
        }));
        await db.SaveChangesAsync(ct);
        return FromResult(r);
    }

    private static readonly IReadOnlyDictionary<string, string> s_miningHeaders =
        new Dictionary<string, string> { ["X-Compatibility-Date"] = "2026-06-09" };

    private static string? ExtractConfigType(JsonElement cfg)
    {
        // The API encodes the type as the first (and only) property name of the config object,
        // e.g. { "deliver_item": { ... } } → config type is "deliver_item".
        // Fall back to a "type" string property if that pattern changes.
        if (cfg.ValueKind == JsonValueKind.Object)
        {
            using var en = cfg.EnumerateObject();
            if (en.MoveNext()) return en.Current.Name;
        }
        if (cfg.TryGetProperty("type", out var v) && v.ValueKind == JsonValueKind.String)
            return v.GetString();
        return null;
    }

    private async Task<PollingResult> FetchCorpMiningObserversAndLedgerAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var observersUrl = $"{NewApiBase}corporation/{corpId}/mining/observers";
        var r = await _esi.ExecuteCorpAllPagesAsync<EsiCorpMiningObserverEntry>(
            corpId, observersUrl, ct, extraHeaders: s_miningHeaders);
        if (!r.IsSuccess)
        {
            _errorLogger.Log("EsiPollingService", "FetchCorpMiningObserversAndLedgerAsync", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                $"GET {observersUrl} → HTTP {r.StatusCode}: {r.Error}");
            return FromResult(r);
        }

        var observers = r.Data!.DistinctBy(o => o.ObserverId).ToList();

        // Every ledger is fetched before the database is touched, so the transaction below never
        // waits on ESI. An observer whose ledger fails keeps what is stored for it.
        var ledgers = new List<(long ObserverId, List<CorpMiningLedgerEntry> Days)>();
        foreach (var observer in observers)
        {
            var ledger = await _esi.ExecuteCorpAllPagesAsync<EsiCorpMiningLedgerEntry>(
                corpId, $"{NewApiBase}corporation/{corpId}/mining/observers/{observer.ObserverId}", ct,
                extraHeaders: s_miningHeaders);
            if (!ledger.IsSuccess) continue;
            ledgers.Add((observer.ObserverId, MiningLedgerDays(corpId, observer.ObserverId, ledger.Data!)));
        }

        // ⚠️ One transaction: ExecuteDelete commits on its own, and without this a reader could
        // land between an observer's days being deleted and their replacements going in.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiCorpMiningObservers.Where(o => o.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpMiningObservers.AddRange(observers.Select(o => new CorpMiningObserver
        {
            CorporationId = corpId,
            ObserverId    = o.ObserverId,
            ObserverType  = o.ObserverType,
            LastUpdated   = o.LastUpdated,
        }));

        foreach (var (observerId, days) in ledgers)
            await ReplaceMiningLedgerDaysAsync(db, corpId, observerId, days, ct);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return FromResult(r);
    }

    /// <summary>
    /// An observer's ledger as ESI sent it, one entry per character, the corp they were in, ore
    /// and day.
    ///
    /// <para>⚠️ ESI's last_updated is a bare date, and the JSON reader makes it midnight in THIS
    /// machine's zone — 06:00 UTC on a machine six hours behind, 22:00 the day before on one two
    /// hours ahead. It is part of the key, so it is taken as that date at 00:00 UTC, the same from
    /// every machine and either side of a clock change.</para>
    ///
    /// <para>A row repeated across pages is the same row, so the larger quantity is kept rather
    /// than the two added.</para>
    /// </summary>
    internal static List<CorpMiningLedgerEntry> MiningLedgerDays(
        long corpId, long observerId, IEnumerable<EsiCorpMiningLedgerEntry> rows) =>
        rows.GroupBy(l => (l.CharacterId, l.RecordedCorporationId, l.TypeId,
                           Day: new DateTimeOffset(l.LastUpdated.Year, l.LastUpdated.Month, l.LastUpdated.Day,
                                                   0, 0, 0, TimeSpan.Zero)))
            .Select(g => new CorpMiningLedgerEntry
            {
                CorporationId         = corpId,
                ObserverId            = observerId,
                CharacterId           = g.Key.CharacterId,
                RecordedCorporationId = g.Key.RecordedCorporationId,
                TypeId                = g.Key.TypeId,
                LastUpdated           = g.Key.Day,
                Quantity              = g.Max(l => l.Quantity),
            })
            .ToList();

    /// <summary>
    /// Replaces the days an observer's ledger covers and keeps every day before them, for the
    /// caller to save. ESI goes back about 90 days, so a day it has stopped sending is history
    /// only this table still holds. From the earliest day it did send, its answer is the whole
    /// truth, and a row stored for one of those days that it no longer lists goes. An empty
    /// ledger replaces nothing.
    /// </summary>
    internal static async Task ReplaceMiningLedgerDaysAsync(
        AppDbContext db, long corpId, long observerId, List<CorpMiningLedgerEntry> days, CancellationToken ct)
    {
        if (days.Count == 0) return;
        var from = days.Min(d => d.LastUpdated);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM "EsiCorpMiningLedgerDays"
            WHERE "CorporationId" = {corpId} AND "ObserverId" = {observerId} AND "LastUpdated" >= {from}
            """, ct);
        db.EsiCorpMiningLedgerDays.AddRange(days);
    }

    // This endpoint uses X-Compatibility-Date header (new ESI versioning) instead of a /v1/ URL prefix.
    private static readonly IReadOnlyDictionary<string, string> s_projectsHeaders =
        new Dictionary<string, string> { ["X-Compatibility-Date"] = "2026-06-09" };

    private async Task<PollingResult> FetchCorpProjectsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // ── Page through project list (limit=100 reduces list-page call count) ──
        // ⚠️ This endpoint answers 200 with an Expires one YEAR ahead once a corporation has
        // projects, which stopped three of them updating until September 2027 before there was a
        // ceiling on deferral. A cache that long means "ask whether it changed", so the first
        // page carries If-None-Match and a 304 ends the poll without walking the pages at all.
        // ESI does not count 304s against the error limit, so this is cheaper than polling.
        var projectsKey = $"corp.projects:{corpId}:corporation";
        var knownETag   = ETagFor(projectsKey) is { } tag && tag != ProjectsUnfinished ? tag : null;

        var allProjects = new List<EsiCorpProjectEntry>();
        string? beforeCursor = null;
        EsiCallResult<EsiCorpProjectsPage>? lastListResult = null;
        int? rateLimitRemaining = null;
        var  firstPage = true;

        // The first page's cache headers: what the next poll revalidates (see the return).
        DateTimeOffset? listExpires = null;
        string?         listETag    = null;

        do
        {
            var listUrl = beforeCursor != null
                ? $"https://esi.evetech.net/corporations/{corpId}/projects?state=All&limit=100&before={Uri.EscapeDataString(beforeCursor)}"
                : $"https://esi.evetech.net/corporations/{corpId}/projects?state=All&limit=100";

            // ⚠️ Only the first page is revalidated. An ETag identifies the response to ONE
            // request, so a later page's cursor makes it a different resource and sending the
            // first page's tag there would be asking the wrong question.
            var headers = firstPage && knownETag is not null
                ? new Dictionary<string, string>(s_projectsHeaders) { ["If-None-Match"] = knownETag }
                : s_projectsHeaders;

            lastListResult = await _esi.ExecuteCorpAuthAsync<EsiCorpProjectsPage>(
                corpId, listUrl, ct, extraHeaders: headers);
            firstPage = false;

            // ⚠️ Tested before IsSuccess, which spans 200-299 and so counts 304 as a failure.
            // Unchanged is a good answer: keep what is stored and report success, or the call is
            // logged as an error and the schedule never advances.
            if (lastListResult.IsNotModified)
                return new PollingResult(true, 304, null,
                    lastListResult.RateLimitGroup, lastListResult.RateLimitRemaining,
                    lastListResult.RetryAfterSeconds, lastListResult.ErrorLimitRemain,
                    lastListResult.ErrorLimitReset, lastListResult.Expires,
                    lastListResult.ETag ?? knownETag);

            if (!lastListResult.IsSuccess)
            {
                if (lastListResult.StatusCode == 404)
                    return new PollingResult(true, 404, null);
                _errorLogger.Log("EsiPollingService", $"corp.projects.url:{corpId}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                    $"HTTP {lastListResult.StatusCode}", lastListResult.Error);
                return FromResult(lastListResult);
            }

            if (beforeCursor is null)
            {
                listExpires = lastListResult.Expires;
                listETag    = lastListResult.ETag;
            }

            if (lastListResult.RateLimitRemaining.HasValue)
                rateLimitRemaining = lastListResult.RateLimitRemaining;

            if (lastListResult.Data?.Projects != null)
                allProjects.AddRange(lastListResult.Data.Projects);

            beforeCursor = lastListResult.Data?.Cursor?.Before;
        }
        while (beforeCursor != null);

        if (allProjects.Count == 0)
            return FromResult(lastListResult!);

        // ── Load existing rows ─────────────────────────────────────────────
        var existingProjects = await db.EsiCorpProjects
            .Where(p => p.CorporationId == corpId)
            .ToDictionaryAsync(p => p.ProjectId, ct);

        var existingContribs = await db.EsiCorpProjectContributors
            .Where(c => c.CorporationId == corpId)
            .ToDictionaryAsync(c => (c.ProjectId, c.CharacterId), ct);

        // Whether this corporation's token may read contributors at all. The list and the
        // details answer without any role; the contributors endpoint has answered 403 for a
        // corporation whose character reads everything else about its projects. ⚠️ That 403
        // used to be the poll's result, which the self-heal read as "corp.projects is denied"
        // and stopped polling the projects themselves. It is its own key in the denied list
        // now, recomputed with the rest whenever the character's roles change.
        var contributorsDenied = ParseDenied(await db.Corporations
                .Where(c => c.Id == corpId).Select(c => c.DeniedEndpoints).FirstOrDefaultAsync(ct))
            .Contains(ContributorsDeniedKey);

        // Track the most recent result so the outer UpdateRateLimitState gets fresh group info.
        PollingResult latestResult = FromResult(lastListResult!);

        // Whether every project that wanted a detail or contributors call got it: only then may
        // the next poll take a 304 on the list (see the return).
        var finished = true;

        foreach (var project in allProjects)
        {
            existingProjects.TryGetValue(project.Id, out var row);

            // Always update cheap list-level fields for existing rows — no extra API calls.
            if (row is not null)
            {
                row.Name            = project.Name;
                row.State           = project.State;
                row.LastModified    = project.LastModified;
                row.ProgressCurrent = project.Progress?.Current ?? 0;
                row.ProgressDesired = project.Progress?.Desired ?? 0;
                row.RewardInitial   = project.Reward?.Initial ?? 0;
                row.RewardRemaining = project.Reward?.Remaining ?? 0;
                row.UpdatedAt       = DateTimeOffset.UtcNow;

                // Static = terminal-state project whose detail + contributors were fully fetched,
                // or whose contributors this corporation's token cannot read (see below).
                // DetailUnavailable = listed but its detail endpoint 404s (not visible to us).
                // Either way the per-project detail/contributor calls are pointless — skip them
                // (cheap list fields above are still kept current).
                //
                // ⚠️ Except a project made static without its contributors, once the token can
                // read them: fetched one more time to fill them in, then static for good.
                var contributorsOwed = row.ContributorsPending && !contributorsDenied;
                if ((row.IsStatic && !contributorsOwed) || row.DetailUnavailable)
                    continue;
            }

            // Stop spending tokens when approaching the rate-limit group budget (600/15 min).
            // Progress is saved at the end; next cycle skips static entries and continues further.
            if (rateLimitRemaining.HasValue && rateLimitRemaining.Value < 30)
            {
                finished = false;
                break;
            }

            // ── Fetch project detail ───────────────────────────────────────
            var detailUrl    = $"https://esi.evetech.net/corporations/{corpId}/projects/{project.Id}";
            var detailResult = await _esi.ExecuteCorpAuthAsync<EsiCorpProjectDetail>(
                corpId, detailUrl, ct, extraHeaders: s_projectsHeaders);

            if (detailResult.RateLimitRemaining.HasValue)
                rateLimitRemaining = detailResult.RateLimitRemaining;
            latestResult = FromResult(detailResult);

            if (!detailResult.IsSuccess)
            {
                if (detailResult.StatusCode is 420 or 429) { finished = false; break; } // rate-limited — stop cleanly

                // 404 = the detail endpoint doesn't serve this project (not visible to us). It's
                // listed but perpetually 404s, so mark it DetailUnavailable and stop retrying —
                // otherwise it fires a 404 every cycle and eats into ESI's error limit. Store the
                // list data we do have so the row exists. Other statuses are transient: retry.
                if (detailResult.StatusCode == 404)
                {
                    if (row is null)
                    {
                        row = new CorpProject
                        {
                            CorporationId   = corpId,
                            ProjectId       = project.Id,
                            Name            = project.Name,
                            State           = project.State,
                            LastModified    = project.LastModified,
                            ProgressCurrent = project.Progress?.Current ?? 0,
                            ProgressDesired = project.Progress?.Desired ?? 0,
                            RewardInitial   = project.Reward?.Initial ?? 0,
                            RewardRemaining = project.Reward?.Remaining ?? 0,
                            UpdatedAt       = DateTimeOffset.UtcNow,
                        };
                        db.EsiCorpProjects.Add(row);
                        existingProjects[project.Id] = row;
                    }
                    row.DetailUnavailable = true;
                    continue;
                }

                _errorLogger.Log("EsiPollingService", $"corp.projects.detail:{corpId}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                    $"HTTP {detailResult.StatusCode} project={project.Id}", detailResult.Error);
                finished = false;
                continue; // non-fatal — try the next project
            }

            var detail = detailResult.Data;

            // ── Upsert project row ─────────────────────────────────────────
            if (row is not null)
            {
                row.Description      = detail?.Details?.Description ?? row.Description;
                row.Career           = detail?.Details?.Career ?? row.Career;
                row.Created          = detail?.Details?.Created ?? row.Created;
                row.RewardPerContrib = detail?.Contribution?.RewardPerContribution ?? row.RewardPerContrib;
                row.CreatorId        = detail?.Creator?.Id ?? row.CreatorId;
                row.CreatorName      = detail?.Creator?.Name ?? row.CreatorName;
                if (detail?.Configuration.HasValue == true)
                {
                    var cfg = detail.Configuration.Value;
                    row.ConfigurationJson = cfg.GetRawText();
                    row.ConfigType = ExtractConfigType(cfg);
                    if (row.ConfigType is null)
                        _errorLogger.Log("EsiPollingService", "corp.projects.config", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                            $"project={project.Id} config_json={row.ConfigurationJson}", null);
                }
            }
            else
            {
                row = new CorpProject
                {
                    CorporationId    = corpId,
                    ProjectId        = project.Id,
                    Name             = project.Name,
                    State            = project.State,
                    LastModified     = project.LastModified,
                    ProgressCurrent  = project.Progress?.Current ?? 0,
                    ProgressDesired  = project.Progress?.Desired ?? 0,
                    RewardInitial    = project.Reward?.Initial ?? 0,
                    RewardRemaining  = project.Reward?.Remaining ?? 0,
                    Description      = detail?.Details?.Description ?? "",
                    Career           = detail?.Details?.Career ?? "",
                    Created          = detail?.Details?.Created,
                    RewardPerContrib  = detail?.Contribution?.RewardPerContribution ?? 0,
                    CreatorId         = detail?.Creator?.Id,
                    CreatorName       = detail?.Creator?.Name ?? "",
                    ConfigurationJson = detail?.Configuration.HasValue == true
                                        ? detail.Configuration.Value.GetRawText() : null,
                    ConfigType        = detail?.Configuration.HasValue == true
                                        ? ExtractConfigType(detail.Configuration.Value) : null,
                    UpdatedAt         = DateTimeOffset.UtcNow,
                };
                db.EsiCorpProjects.Add(row);
                existingProjects[project.Id] = row;
            }

            // ── Fetch contributors (paginated) ─────────────────────────────
            string? contribCursor = null;
            bool allContribsFetched = true;

            do
            {
                if (contributorsDenied || (rateLimitRemaining.HasValue && rateLimitRemaining.Value < 30))
                {
                    allContribsFetched = false;
                    break;
                }

                var contribUrl = contribCursor != null
                    ? $"https://esi.evetech.net/corporations/{corpId}/projects/{project.Id}/contributors?before={Uri.EscapeDataString(contribCursor)}"
                    : $"https://esi.evetech.net/corporations/{corpId}/projects/{project.Id}/contributors";

                var cr = await _esi.ExecuteCorpAuthAsync<EsiCorpProjectContributorsPage>(
                    corpId, contribUrl, ct, extraHeaders: s_projectsHeaders);

                if (cr.RateLimitRemaining.HasValue)
                    rateLimitRemaining = cr.RateLimitRemaining;

                if (cr.StatusCode == 403)
                {
                    // Not this poll's verdict — the list and details were served — but the
                    // token's answer for as long as it is this token: remembered, said once,
                    // and no contributor is asked for again until the character's roles change.
                    contributorsDenied = true;
                    await RecordDeniedAsync(db, corpId, ContributorsDeniedKey, ct);
                    _errorLogger.Log("EsiPollingService", $"corp.projects.contributors:{corpId}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                        "HTTP 403 — project contributors are not visible to this corporation's token; skipped until its roles change");
                    allContribsFetched = false;
                    break;
                }
                latestResult = FromResult(cr);

                if (!cr.IsSuccess)
                {
                    allContribsFetched = false;
                    break;
                }

                if (cr.Data?.Contributors != null)
                {
                    foreach (var c in cr.Data.Contributors)
                    {
                        if (existingContribs.TryGetValue((project.Id, c.Id), out var ec))
                        {
                            ec.Name        = c.Name;
                            ec.Contributed = c.Contributed;
                        }
                        else
                        {
                            var nc = new CorpProjectContributor
                            {
                                CorporationId = corpId,
                                ProjectId     = project.Id,
                                CharacterId   = c.Id,
                                Name          = c.Name,
                                Contributed   = c.Contributed,
                            };
                            db.EsiCorpProjectContributors.Add(nc);
                            existingContribs[(project.Id, c.Id)] = nc;
                        }
                    }
                }

                contribCursor = cr.Data?.Cursor?.Before;
            }
            while (contribCursor != null);
            if (!allContribsFetched) finished = false;

            // Once a terminal-state project has been fully fetched, mark it static so future
            // cycles skip the detail and contributor calls for it entirely.
            //
            // ⚠️ Also when its contributors are denied to this corporation's token. Waiting for
            // contributors that cannot be read meant a finished project was never static, and its
            // detail was asked for again on every poll: one corporation with 316 closed and
            // completed projects and that denial spent ~318 corp-project calls an hour, against
            // an allowance of 600 per 15 minutes, and held the bucket in pacing after each poll.
            // The detail is stored by now; the contributors are owed, and fetched once the token
            // can read them (ContributorsPending, checked above).
            if (project.State != "Active")
            {
                if (allContribsFetched)
                {
                    row.IsStatic            = true;
                    row.ContributorsPending = false;
                }
                else if (contributorsDenied)
                {
                    row.IsStatic            = true;
                    row.ContributorsPending = true;
                }
            }
        }

        await db.SaveChangesAsync(ct);

        // ⚠️ The list's ETag and expiry, not the last detail or contributors call's. The stored
        // ETag goes back as If-None-Match on the list's first page; a detail's tag there never
        // matches, so with any project still active the list was downloaded in full every time
        // and never answered 304. The rate-limit state stays the latest call's.
        //
        // ⚠️ Only when the walk finished. Stopped early (the rate-limit budget, a 420/429, a
        // failed detail, contributors not all read), the list's tag would turn the next poll into
        // a 304 and the projects left over would wait for the list itself to change. The mark
        // replaces the stored tag, in memory and in the call record, and sends no If-None-Match.
        return finished && latestResult.Success
            ? latestResult with { Expires = listExpires, ETag = listETag }
            : latestResult with { ETag = ProjectsUnfinished };
    }

    /// <summary>Stored in place of the projects list's ETag when a poll did not finish its walk.</summary>
    private const string ProjectsUnfinished = "\"unfinished\"";

    // ── Corp endpoint registry ───────────────────────────────────────────────

    private List<EndpointDef> BuildCorpEndpoints() => [
        new("corp.wallet.balances",    120,   900,  FetchCorpWalletBalancesAsync),
        new("corp.divisions",          3600, 86400, FetchCorpDivisionsAsync),
        new("corp.wallet.journal",     3600,  7200, FetchCorpWalletJournalAsync),
        new("corp.wallet.txns",        3600,  7200, FetchCorpWalletTransactionsAsync),
        new("corp.industry.jobs",       300,   900, FetchCorpIndustryJobsAsync),
        new("corp.orders.active",      1200,  3600, FetchCorpActiveOrdersAsync),
        new("corp.orders.history",     3600,  7200, FetchCorpOrderHistoryAsync),
        new("corp.assets",             3600,  7200, FetchCorpAssetsAsync),
        new("corp.blueprints",         3600,  7200, FetchCorpBlueprintsAsync),
        new("corp.contracts",           300,   900, FetchCorpContractsAsync),
        new("corp.contacts",            300,  1800, FetchCorpContactsAsync),
        new("corp.killmails",           300,   900, FetchCorpKillMailsAsync),
        new("corp.standings",          3600,  7200, FetchCorpStandingsAsync),
        new("corp.structures",          300,  3600, FetchCorpStructuresAsync),
        new("corp.starbases",          3600,  7200, FetchCorpStarbasesAsync),
        new("corp.skyhooks",           3600,  3600, FetchCorpSkyhooksAsync),
        new("corp.facilities",         3600, 86400, FetchCorpFacilitiesAsync),
        new("corp.members",             600,  3600, FetchCorpMembersAsync),
        // Polled often: each poll can only see the CURRENT logon, so a longer interval
        // means more logins collapse into one observation and never reach the history.
        new("corp.membertracking",      600,   900, FetchCorpMemberTrackingAsync),
        new("corp.roles",              3600,  7200, FetchCorpRolesAsync),
        new("corp.titles",             3600, 86400, FetchCorpTitlesAsync),
        new("corp.medals",             3600, 86400, FetchCorpMedalsAsync),
        new("corp.projects",             3600,  7200, FetchCorpProjectsAsync),
        new("corp.mining.extractions",   3600,  7200, FetchCorpMiningExtractionsAsync),
        new("corp.mining.observers",     3600,  7200, FetchCorpMiningObserversAndLedgerAsync),
    ];

    // ── Corp endpoint role gating ────────────────────────────────────────────
    // Which in-corp roles grant access to each corp endpoint. A Director can read everything,
    // so Director is treated as a universal grant below. Endpoints absent from this map require
    // no special role (any corp member can read them, e.g. contracts / contacts / members /
    // standings / medals). This lets us skip endpoints the auth character can never poll
    // instead of repeatedly eating 403 "Character does not have required role(s)" errors.
    private static readonly Dictionary<string, string[]> s_corpEndpointRoles = new()
    {
        ["corp.wallet.balances"]    = ["Accountant", "Junior_Accountant"],
        ["corp.divisions"]          = ["Accountant", "Junior_Accountant"],
        ["corp.wallet.journal"]     = ["Accountant", "Junior_Accountant"],
        ["corp.wallet.txns"]        = ["Accountant", "Junior_Accountant"],
        ["corp.industry.jobs"]      = ["Factory_Manager"],
        ["corp.orders.active"]      = ["Accountant", "Trader"],
        ["corp.orders.history"]     = ["Accountant", "Trader"],
        ["corp.assets"]             = ["Director"],
        ["corp.blueprints"]         = ["Director"],
        ["corp.killmails"]          = ["Director"],
        ["corp.structures"]         = ["Station_Manager"],
        ["corp.starbases"]          = ["Config_Starbase_Equipment_Roles"],
        ["corp.skyhooks"]           = ["Station_Manager"],
        ["corp.facilities"]         = ["Factory_Manager"],
        ["corp.roles"]              = ["Director", "Personnel_Manager"],
        ["corp.titles"]             = ["Director"],
        // corp.projects is readable without a special role (observed: a Personnel_Manager with no
        // project role reads it fine), so it's intentionally NOT gated here — leaving it in the map
        // would wrongly deny and permanently skip it. A genuine 403 still self-heals.
        ["corp.mining.extractions"] = ["Station_Manager"],
        ["corp.mining.observers"]   = ["Accountant"],
    };

    // Build the comma-separated list of corp endpoint keys the given roles cannot access.
    // A Director (or an empty/unknown role set that still contains Director) can access all.
    public static string ComputeDeniedCorpEndpoints(IEnumerable<string> roles)
    {
        var have = roles as HashSet<string> ?? new HashSet<string>(roles);
        if (have.Contains("Director")) return "";

        var denied = s_corpEndpointRoles
            .Where(kv => kv.Value.Length > 0 && !kv.Value.Any(have.Contains))
            .Select(kv => kv.Key)
            .OrderBy(k => k, StringComparer.Ordinal);
        return string.Join(',', denied);
    }

    private static HashSet<string> ParseDenied(string? csv) =>
        string.IsNullOrEmpty(csv)
            ? new HashSet<string>()
            : new HashSet<string>(csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>The denied-list key for a corporation's project contributors: a part of the
    /// corp.projects poll, denied on its own so the projects keep polling without it.</summary>
    private const string ContributorsDeniedKey = "corp.projects.contributors";

    /// <summary>Adds one key to a corporation's denied list, as the poll loop does for a whole
    /// endpoint, reading the row afresh so a key another cycle just wrote is kept.</summary>
    private static async Task RecordDeniedAsync(AppDbContext db, long corpId, string key, CancellationToken ct)
    {
        var current = await db.Corporations.Where(c => c.Id == corpId)
            .Select(c => c.DeniedEndpoints).FirstOrDefaultAsync(ct);
        var denied = ParseDenied(current);
        if (!denied.Add(key)) return;
        var csv = string.Join(',', denied.OrderBy(k => k, StringComparer.Ordinal));
        await db.Corporations.Where(c => c.Id == corpId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.DeniedEndpoints, csv), ct);
    }

    // A 403 that names a missing role — the endpoint is out of reach for this corp's auth char.
    /// <summary>
    /// A 403 is this token's answer for as long as it is this token: a role the character lacks,
    /// a scope the grant predates, a corporation the character has left. ⚠️ It used to have to
    /// SAY "role" — and the newer endpoints answer a bare "Forbidden", so the corp projects call
    /// for one corporation tripped the same 403 every cycle for a week, twice an hour, and never
    /// once got itself skipped. The denial is recomputed whenever the character's roles change,
    /// so a fix on the other side is picked up.
    /// </summary>
    private static bool IsRoleDenied(int statusCode, string? error) => statusCode == 403;
}
