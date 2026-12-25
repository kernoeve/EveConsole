using System.Collections.Concurrent;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;

namespace EveConsole.Services.Polling;

/// <summary>
/// What player structures are called and where they are: the names behind the location ids that assets, contracts,
/// orders and the public list bring in, asked of ESI once and kept.
///
/// <para>Not a feed of its own. The feeds hand it the ids they meet, the poll loop has it sweep every source once an hour,
/// and the Structure Browser asks it about one at a time.</para>
/// </summary>
public sealed class StructureLookup(EsiClient esi, AppErrorLogger errorLogger, IServiceScopeFactory scopeFactory, ApiActivityLog log, AppPreferencesService prefs, StructureSyncService structureSync, IndyStructureLinkService indyLink, EveRefStructureService eveRefStructures, PollingState state) : ReactiveObject
{
    /// <summary>What it is busy with, for the polling status line.</summary>
    public event Action<string>? Working;

    private void Say(string what) => Working?.Invoke(what);

    /// <summary>The poll loop starts: the first sweep is due <see cref="SweepStartupDelay"/> from now, not a full hour.</summary>
    public void StartClock() => _lastSweepUtc = DateTimeOffset.UtcNow - SweepInterval + SweepStartupDelay;

    /// <summary>The hourly sweep, when its hour has come.</summary>
    public async Task SweepIfDueAsync(CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow - _lastSweepUtc < SweepInterval) return;
        _lastSweepUtc = DateTimeOffset.UtcNow;
        await ResolveAllAsync(ct);
    }

    // Full structure sweep (all location-ID sources + nearest-celestial backfill) cadence. The
    // per-poll asset resolution (FetchAssetsAsync) keeps asset structures current continuously; this
    // periodic sweep folds in contracts, market, wallet, and industry, and re-checks structures whose
    // 30-day freshness has lapsed (catching unanchors → 404 → Unanchored status).
    private static readonly TimeSpan SweepInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// How long after startup the first sweep runs. Short, because an hour of uptime before the
    /// app notices a structure is a long time to sit waiting — but not zero: the first poll cycle
    /// should land first, so the sweep has the new assets and contracts to work from and is not
    /// competing with the busiest moment of startup.
    /// </summary>
    private static readonly TimeSpan SweepStartupDelay = TimeSpan.FromMinutes(3);

    private DateTimeOffset _lastSweepUtc = DateTimeOffset.MinValue;

    // Structure work runs as a side task of the polling loop rather than as a declared endpoint,
    // so it appears in neither the call schedule nor the activity log except during the brief
    // bursts when it is actually resolving. These make it visible.

    private DateTimeOffset? _sweepAt;
    /// <summary>When the structure sweep last completed. Null before the first one.</summary>
    public DateTimeOffset? SweepAt
    {
        get => _sweepAt;
        private set => this.RaiseAndSetIfChanged(ref _sweepAt, value);
    }

    /// <summary>When the next loop-driven sweep is due.</summary>
    public DateTimeOffset SweepNextAt => _lastSweepUtc == DateTimeOffset.MinValue
        ? DateTimeOffset.UtcNow
        : _lastSweepUtc + SweepInterval;

    private string _sweepSummary = DataText.StructureSweepNotRun;
    public string SweepSummary
    {
        get => _sweepSummary;
        private set => this.RaiseAndSetIfChanged(ref _sweepSummary, value);
    }

    private string _publicSummary = DataText.NotRunYet;
    public string PublicSummary
    {
        get => _publicSummary;
        private set => this.RaiseAndSetIfChanged(ref _publicSummary, value);
    }

    private bool _sweepRunning;
    public bool SweepRunning
    {
        get => _sweepRunning;
        private set => this.RaiseAndSetIfChanged(ref _sweepRunning, value);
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
        var lastSwept = prefs.GetLong(AppPreferencesService.PublicStructureSweepKey, 0);
        var now       = DateTimeOffset.UtcNow;

        if (lastSwept > 0 &&
            now - DateTimeOffset.FromUnixTimeSeconds(lastSwept) < PublicStructureSweepEvery)
            return;

        if (!await db.EveRefStructures.AnyAsync(ct)) return;

        var ids = await esi.GetPublicStructureIdsAsync(ct);
        if (ids is null || ids.Count == 0) return;

        // Stamp the sweep even if the batch below is capped or the resolve loop stops early on
        // the error limit: the timer's job is the daily cadence, and any remainder is picked up
        // on the next sweep.
        await prefs.SetLongAsync(AppPreferencesService.PublicStructureSweepKey,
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

        PublicSummary =
            string.Format(DataText.PublicStructuresSummary, ids.Count, ids.Count(known.Contains), unknown.Count);

        if (unknown.Count == 0) return;

        Say($"Polling: Resolving {unknown.Count} public structure(s)…");

        var primary = await db.Characters
            .Where(c => c.RefreshToken != "")
            .Select(c => c.Id).FirstOrDefaultAsync(ct);

        await ResolveNewAsync(primary, unknown, db, ct);
    }

    /// <summary>Structures being looked up right now, by any caller (see ResolveNewAsync).</summary>
    private readonly ConcurrentDictionary<long, byte> _structuresInFlight = new();

    /// <summary>Released when disposed.</summary>
    private sealed class StructureClaim(ConcurrentDictionary<long, byte> claims, long id) : IDisposable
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
    public async Task ResolveNewAsync(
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
        candidateIds = await structureSync.RejectNonStructuresAsync(db, candidateIds, ct);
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
        var preferredCharId = prefs.GetLong(AppPreferencesService.StructureNameCharKey, 0);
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
            if (esi.IsErrorLimitBlocked) break;

            // ⚠️ One lookup of a structure at a time, app-wide. Two characters' asset polls that
            // both hold items in the same citadel ran this together, each found no row and each
            // added one, and the second save failed on the unique key: the whole assets poll
            // for that character was lost. Whoever is second skips it; the row is there next time.
            using var claim = ClaimStructure(structId);
            if (claim is null) continue;

            var ownerName = charIds.Count > 0 && state.PilotNames.TryGetValue(charIds[0], out var n) ? n : "structure-names";
            using var handle = log.StartCall(ownerName, $"universe/structures/{structId}/");

            EsiStructureDetail? detail = null;
            EsiCallResult<EsiStructureDetail>? lastResult = null;
            foreach (var charId in charIds)
            {
                lastResult = await esi.GetStructureAsync(charId, structId, ct);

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
                    errorLogger.Log( // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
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
                    try { allianceId = (await esi.GetCorporationPublicAsync((int)detail.OwnerId, ct))?.AllianceId ?? 0; }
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
        using var scope = scopeFactory.CreateScope();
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
    public async Task<StructureStatus> RetryAsync(long structureId, CancellationToken ct = default)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            await ResolveNewAsync(0, [structureId], db, ct, force: true);
            await BackfillNearestCelestialsAsync(db, ct);
            await structureSync.SyncAsync(ct);

            var row = await db.EsiStructureNames.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StructureId == structureId, ct);

            return row is null ? StructureStatus.Pending : (StructureStatus)row.Status;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(EsiPollingService), nameof(RetryAsync), ex);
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
        var last = prefs.GetLong(AppPreferencesService.EveRefStructureFetchKey, 0);
        var now  = DateTimeOffset.UtcNow;

        if (last > 0 && now - DateTimeOffset.FromUnixTimeSeconds(last) < TimeSpan.FromDays(1))
            return (0, 0);

        var (imported, filled) = await eveRefStructures.RefreshAsync(ct);

        // Stamped only on a real answer, so a failed fetch is retried on the next sweep rather
        // than parked for a day.
        if (imported > 0)
            await prefs.SetLongAsync(AppPreferencesService.EveRefStructureFetchKey,
                                      now.ToUnixTimeSeconds());

        return (imported, filled);
    }

    /// <summary>
    /// Asks ESI about one structure and hands back what it said, without committing anything to
    /// the app's own table.
    ///
    /// <para>Split from <see cref="RetryAsync"/> so "add by location ID" can show the
    /// caller what an id turns out to be before they accept it. A typed id can be a typo, and
    /// there is no way to remove a structure from the table once it is in — so the look is
    /// deliberately separate from the commit.</para>
    ///
    /// <para>Writing to EsiStructureNames is not a commitment: that table is ESI's cache, and
    /// caching an answer we just paid a call for is the point of it.</para>
    /// </summary>
    public async Task<StructureName?> LookupAsync(long structureId, CancellationToken ct = default)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            await ResolveNewAsync(0, [structureId], db, ct, force: true);
            await BackfillNearestCelestialsAsync(db, ct);

            return await db.EsiStructureNames.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StructureId == structureId, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(EsiPollingService), nameof(LookupAsync), ex);
            return null;
        }
    }

    /// <summary>Copies what ESI resolved into the app's own structure table. Exposed so the
    /// Structure Browser can commit an added id without taking a second dependency on the sync
    /// service — this class already owns it.</summary>
    public Task<int> SyncAsync(CancellationToken ct = default) => structureSync.SyncAsync(ct);

    /// <summary>
    /// Resolves these structure ids now and copies the answers into the browser's table, awaited,
    /// so a caller that has just introduced ids nothing else knows about can hand back a finished
    /// picture rather than one that fills in later.
    ///
    /// <para>⚠️ Not <see cref="ResolveAllAsync"/> with a shorter list. That one
    /// gathers every id from every source and then runs the public-structure sweep and the
    /// celestial backfill behind it — minutes of work whose result the caller does not need, with
    /// the handful of ids it does care about buried inside. This resolves exactly what it is
    /// given.</para>
    ///
    /// <para>Freshness and the 30-day refusal backoff still apply, so calling it for a structure
    /// that has just been asked about costs nothing, and one we have no docking rights to is not
    /// re-asked on every import.</para>
    /// </summary>
    public async Task ResolveNowAsync(IReadOnlyList<long> structureIds, CancellationToken ct = default)
    {
        var ids = structureIds.Distinct().ToList();
        if (ids.Count == 0) return;

        try
        {
            using var scope = scopeFactory.CreateScope();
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

            Say($"Resolving {ids.Count} structure(s)…");
            await ResolveNewAsync(0, ids, db, ct);

            // ⚠️ The copy is part of the job. Without it the answers sit in the ESI table and the
            // browser, which reads the app's own, still shows nothing — which is the whole
            // complaint this method exists to answer.
            await structureSync.SyncAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log("EsiPollingService", nameof(ResolveNowAsync), ex);
        }
    }

    public async Task ResolveAllAsync(CancellationToken ct = default)
    {
        Say("Resolving structure names…");
        SweepRunning = true;
        try
        {
            using var scope = scopeFactory.CreateScope();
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
            ids = (await structureSync.RejectNonStructuresAsync(db, ids, ct)).ToHashSet();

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
            Say($"Polling: Resolving {structureIds.Count} structure(s)…");
            await ResolveNewAsync(0, structureIds, db, ct);

            // Last, and on its own daily timer: everything above is a structure we have touched,
            // this is the one source that finds structures we have not. Kept after the others so
            // a large public backlog never delays resolving the ones we actually use.
            await SweepPublicStructuresAsync(db, ct);

            await BackfillNearestCelestialsAsync(db, ct);

            // Clear out anything already in the table that our assets identify as not a structure,
            // before the sync copies it into the table the user is about to curate by hand.
            var removedWhat = new List<string>();
            var purged = await structureSync.PurgeNonStructuresAsync(removedWhat, ct);
            if (purged > 0)
                errorLogger.Log(nameof(EsiPollingService), "Structure hygiene", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                    $"Removed {purged:N0} row(s) our assets identify as ships, containers or " +
                     "asset-safety wraps rather than structures: " +
                     (removedWhat.Count > 0 ? string.Join("; ", removedWhat) : "id not in assets"));

            // Copy what ESI resolved into the app's own table, which is what the Structure Browser
            // reads and edits. One direction only — nothing the user types can travel back into
            // the polled table.
            var synced = await structureSync.SyncAsync(ct);

            // Assets supersede hand-entered fittings. Once the game says what is fitted, a typed
            // answer can only agree redundantly or contradict it, so it goes.
            var superseded = await structureSync.ClearSupersededFittingsAsync(ct);

            // EVE Ref's snapshot, for the structures ESI will not describe. Daily: it is
            // published hourly, but a name or system changes on the scale of months and the file
            // is ~855 KB. Runs before the Indy Parks step so a system it supplies is in place
            // before anything reads the structure table.
            var (everefSeen, everefFilled) = await SweepEveRefStructuresAsync(ct);

            // Bring linked Indy Parks entries into agreement with the structures they describe.
            // Runs after the others on purpose: it decides direction from what assets say, so
            // it must see the same picture they have just settled.
            var linked = await indyLink.SyncAllAsync(ct);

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

            SweepSummary = string.Join(" · ", parts);

            SweepAt = DateTimeOffset.UtcNow;

            Say(structureIds.Count == 0
                ? "Polling: No structure IDs found in assets"
                : $"Polling: Structure names resolved ({structureIds.Count} IDs)");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Say("Polling: Structure name resolve failed");
            SweepSummary = string.Format(DataText.StructureSweepFailed, ex.Message);
            errorLogger.Log("EsiPollingService", "ResolveAllAsync", ex);
        }
        finally { SweepRunning = false; }
    }
}
