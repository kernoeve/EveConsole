using System.Collections.Concurrent;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// Names of characters, corporations, alliances, moons and places, for the screens that show ids ESI gave
/// (contracts, notifications). One for the whole app, so a name asked for by two of them is fetched once.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "The gate is a SemaphoreSlim used only with WaitAsync, which never makes a wait handle; there is nothing to free.")]
public class ContractNameResolver
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly EsiClient                       _esi;
    private readonly AppErrorLogger                  _errorLogger;
    /// <summary>
    /// Concurrent because one resolver instance serves the Contracts tab and the Overview's
    /// notification detail, and the latter formats four notifications at once. As a plain
    /// Dictionary, simultaneous writes corrupted it — and a torn dictionary does not merely throw
    /// once, it goes on losing entries and returning wrong names for the life of the app.
    /// </summary>
    private readonly ConcurrentDictionary<long, string> _names = new();

    /// <summary>What each resolved id is, as the name cache or ESI said — "character",
    /// "corporation", "alliance", "faction". Kept apart from the persisted copy because that write
    /// can fail, and the answer is still right for this session.</summary>
    private readonly ConcurrentDictionary<long, string> _categories = new();

    /// <summary>
    /// What an id resolved as, or null when nothing said. Asked after <see cref="ResolveAsync"/>.
    ///
    /// <para>⚠️ Better than any id-range guess: older alliances and corporations were numbered
    /// from the character range, so only the category tells a logo from a portrait.</para>
    /// </summary>
    public string? CategoryOf(long id) =>
        _categories.TryGetValue(id, out var c) && c.Length > 0 && c != "_unresolved" ? c : null;

    /// <summary>
    /// Only one resolve runs at a time.
    ///
    /// <para>The concurrent dictionary makes each individual write safe; it does not make the
    /// method's check-fetch-store cycle atomic. Two callers still both find an id missing, both
    /// wait on the database and ESI, and both fetch it — which matters here because the
    /// bad-id binary split deliberately spends 400s against ESI's shared error limit, and paying
    /// that twice for the same ids is exactly what the limit exists to discourage. Holding the
    /// gate across the whole cycle means the second caller finds the answer already cached.</para>
    /// </summary>
    private readonly SemaphoreSlim _resolveGate = new(1, 1);

    public ContractNameResolver(IDbContextFactory<AppDbContext> dbFactory, EsiClient esi, AppErrorLogger errorLogger)
    {
        _dbFactory   = dbFactory;
        _esi         = esi;
        _errorLogger = errorLogger;
    }

    // Resolves character / corp / alliance IDs to names. Order: in-memory cache → persistent
    // UniverseNames table → local Characters/Corporations → ESI. Names are immutable, so anything
    // fetched from ESI is written to UniverseNames and never fetched again (this session or future).
    public async Task<IReadOnlyDictionary<long, string>> ResolveAsync(IEnumerable<long> ids)
    {
        await _resolveGate.WaitAsync().ConfigureAwait(false);
        try
        {
        var need = ids.Where(id => id > 0 && !_names.ContainsKey(id)).Distinct().ToList();
        if (need.Count > 0)
        {
            await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);

            // 1. Persistent name cache — populated across sessions.
            foreach (var u in await db.UniverseNames.AsNoTracking()
                         .Where(u => need.Contains(u.EntityId))
                         .Select(u => new { u.EntityId, u.Name, u.Category })
                         .ToListAsync().ConfigureAwait(false))
            {
                _names[u.EntityId] = u.Name;
                if (u.Category.Length > 0) _categories[u.EntityId] = u.Category;
            }

            // 2. Local (authoritative) tables for anything the cache missed.
            var miss = need.Where(id => !_names.ContainsKey(id)).ToList();
            if (miss.Count > 0)
            {
                foreach (var kv in await db.Characters.Where(c => miss.Contains(c.Id))
                             .ToDictionaryAsync(c => c.Id, c => c.Name).ConfigureAwait(false))
                {
                    _names[kv.Key]      = kv.Value;
                    _categories[kv.Key] = "character";
                }

                var intMiss = miss.Where(id => id <= int.MaxValue).Select(id => (int)id).ToList();
                foreach (var kv in await db.Corporations.Where(c => intMiss.Contains(c.Id))
                             .ToDictionaryAsync(c => (long)c.Id, c => c.Name).ConfigureAwait(false))
                {
                    _names[kv.Key]      = kv.Value;
                    _categories[kv.Key] = "corporation";
                }
            }

            // 3. ESI for the remainder (int64-capable). universe/names returns 404 for the WHOLE
            // batch if any single id is invalid (a deleted entity), so a naive batch of 1000 blanks
            // everyone when one id is bad. universe/names rejects such a batch with 400 (or 404 on
            // older gateways). Resolve with binary-split fallback: on 400/404, split and recurse to
            // isolate the bad id(s); a genuinely-invalid id (isolated to size 1) is cached with an
            // empty name so it isn't re-fetched. Transient failures (420/5xx/network) skip the chunk
            // without blacklisting, to be retried on a later load.
            var fetch = need.Where(id => !_names.ContainsKey(id)).Distinct().ToList();
            var resolved = new List<UniverseName>();

            async Task ResolveChunkAsync(List<long> chunk)
            {
                if (chunk.Count == 0) return;
                if (chunk.Count > 1000)
                {
                    for (int i = 0; i < chunk.Count; i += 1000)
                        await ResolveChunkAsync(chunk.Skip(i).Take(1000).ToList()).ConfigureAwait(false);
                    return;
                }

                // Splitting bad-id batches generates 400s that count against ESI's shared error
                // limit — back off rather than push over it (bounded: the limit resets ~60s).
                for (int waited = 0; _esi.IsErrorLimitBlocked && waited < 40; waited++)
                    try { await Task.Delay(2000).ConfigureAwait(false); } catch { return; }

                try
                {
                    foreach (var n in await _esi.GetNamesAsync(chunk).ConfigureAwait(false))
                    {
                        _names[n.Id] = n.Name;
                        if (n.Category is { Length: > 0 }) _categories[n.Id] = n.Category;
                        resolved.Add(new UniverseName { EntityId = n.Id, Name = n.Name, Category = n.Category });
                    }
                }
                catch (System.Net.Http.HttpRequestException ex)
                    when (ex.StatusCode is System.Net.HttpStatusCode.NotFound
                                        or System.Net.HttpStatusCode.BadRequest)
                {
                    if (chunk.Count == 1)
                    {
                        // Definitively invalid id (deleted character etc.) — cache empty so we
                        // stop retrying it this session and in future ones.
                        _names[chunk[0]] = "";
                        resolved.Add(new UniverseName { EntityId = chunk[0], Name = "", Category = "_unresolved" });
                        return;
                    }
                    int mid = chunk.Count / 2;
                    await ResolveChunkAsync(chunk.Take(mid).ToList()).ConfigureAwait(false);
                    await ResolveChunkAsync(chunk.Skip(mid).ToList()).ConfigureAwait(false);
                }
                catch (Exception ex) { _errorLogger.Log("ContractNameResolver", "GetNames", ex); }
            }

            await ResolveChunkAsync(fetch).ConfigureAwait(false);

            // Persist newly-resolved names so future sessions skip the ESI round-trip.
            if (resolved.Count > 0)   // NOSONAR - the local function ResolveChunkAsync above fills "resolved"; the analyser does not follow it.
            {
                try
                {
                    var have = (await db.UniverseNames.AsNoTracking()
                            .Where(u => resolved.Select(r => r.EntityId).Contains(u.EntityId))
                            .Select(u => u.EntityId).ToListAsync().ConfigureAwait(false))
                        .ToHashSet();
                    var fresh = resolved.Where(r => !have.Contains(r.EntityId))
                        .GroupBy(r => r.EntityId).Select(g => g.First()).ToList();
                    if (fresh.Count > 0)
                    {
                        db.UniverseNames.AddRange(fresh);
                        await db.SaveChangesAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception ex) { _errorLogger.Log("ContractNameResolver", "PersistNames", ex); }
            }
        }

        var map = new Dictionary<long, string>();
        foreach (var id in ids.Where(id => id > 0).Distinct())
            map[id] = _names.TryGetValue(id, out var n) ? n : "";
        return map;
        }
        finally { _resolveGate.Release(); }
    }

    // Resolves moon IDs to names via /universe/moons/{id}/ (universe/names can't) — cached in
    // UniverseNames (category "moon"), one ESI call per new moon.
    public async Task<IReadOnlyDictionary<int, string>> ResolveMoonsAsync(IEnumerable<int> moonIds)
    {
        var ids = moonIds.Where(m => m > 0).Distinct().ToList();
        var result = new Dictionary<int, string>();
        if (ids.Count == 0) return result;

        var longIds = ids.Select(i => (long)i).ToList();
        await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        foreach (var kv in await db.UniverseNames.AsNoTracking()
                     .Where(u => longIds.Contains(u.EntityId))
                     .ToDictionaryAsync(u => (int)u.EntityId, u => u.Name).ConfigureAwait(false))
            result[kv.Key] = kv.Value;

        var fresh = new List<UniverseName>();
        foreach (var m in ids.Where(i => !result.ContainsKey(i)))
        {
            try
            {
                var moon = await _esi.GetMoonAsync(m).ConfigureAwait(false);
                if (moon is { Name.Length: > 0 })
                {
                    result[m] = moon.Name;
                    fresh.Add(new UniverseName { EntityId = m, Name = moon.Name, Category = "moon" });
                }
            }
            catch (Exception ex) { _errorLogger.Log("ContractNameResolver", "GetMoon", ex); }
        }

        if (fresh.Count > 0)
        {
            try
            {
                // INSERT OR IGNORE rather than read-then-add. The old form asked which ids were
                // already stored and inserted the rest, which is only safe if nothing else writes
                // in between — and something does: two resolvers running together both saw a moon
                // missing and both tried to add it, failing on the primary key a millisecond
                // apart. Letting the database settle it removes the window entirely.
                //
                // Every NOT NULL column is named. PulledAt is the only nullable one, and it is
                // given a value rather than skipped so the row records when it was fetched.
                foreach (var f in fresh.GroupBy(x => x.EntityId).Select(g => g.First()))
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"""
                         INSERT INTO "UniverseNames" ("EntityId", "Name", "Category", "PulledAt")
                         VALUES ({f.EntityId}, {f.Name}, {f.Category}, {AppClock.UtcNow:o}) ON CONFLICT DO NOTHING
                         """).ConfigureAwait(false);
            }
            catch (Exception ex) { _errorLogger.Log("ContractNameResolver", "PersistMoons", ex); }
        }
        return result;
    }

    // Resolves station / structure location IDs to names.
    public async Task<IReadOnlyDictionary<long, string>> ResolveLocationsAsync(IEnumerable<long> ids)
    {
        var result = new Dictionary<long, string>();
        var idList = ids.Where(id => id > 0).Distinct().ToList();
        if (idList.Count == 0) return result;

        await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);

        var stationIds = idList.Where(id => id < 100_000_000L).Select(id => (int)id).ToList();
        if (stationIds.Count > 0)
            foreach (var kv in await db.SdeStations.Where(s => stationIds.Contains(s.StationId))
                         .ToDictionaryAsync(s => (long)s.StationId, s => s.Name).ConfigureAwait(false))
                result[kv.Key] = kv.Value;

        var structIds = idList.Where(id => id >= 100_000_000L).ToList();
        if (structIds.Count > 0)
            foreach (var kv in await db.EsiStructureNames.Where(s => structIds.Contains(s.StructureId))
                         .ToDictionaryAsync(s => s.StructureId, s => s.Name).ConfigureAwait(false))
                result[kv.Key] = kv.Value;

        return result;
    }

    /// <summary>
    /// What a station or structure is, for its picture: an NPC station's type from the SDE, a
    /// structure's as ESI named it (an Astrahus, a Keepstar). 0 when neither knows it.
    /// </summary>
    public async Task<int> LocationTypeAsync(long id)
    {
        if (id <= 0) return 0;
        await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        if (id < 100_000_000L)
        {
            var station = (int)id;
            return await db.SdeStations.AsNoTracking().Where(s => s.StationId == station)
                       .Select(s => s.StationTypeId).FirstOrDefaultAsync().ConfigureAwait(false) ?? 0;
        }
        return await db.EsiStructureNames.AsNoTracking().Where(s => s.StructureId == id)
                   .Select(s => s.TypeId).FirstOrDefaultAsync().ConfigureAwait(false);
    }
}
