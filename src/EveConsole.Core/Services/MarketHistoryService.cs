using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using ReactiveUI.Reactive;

namespace EveConsole.Services;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public class MarketHistoryService : ReactiveObject
{
    private static readonly TimeSpan CacheAge      = TimeSpan.FromHours(24);  // items that trade
    private static readonly TimeSpan EmptyCacheAge = TimeSpan.FromDays(7);    // marketable but no history

    // Gap between successive ESI history fetches during a background sweep. 50 ms keeps
    // us to ~20 calls/sec — comfortably inside ESI limits even on a cold full sweep.
    private const int SweepFetchDelayMs = 50;

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly EsiClient                       _esi;
    private readonly AppErrorLogger                  _errorLogger;
    private readonly TimerSettingsService            _timerSettings;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private string _statusText = "Price history: not started";
    public string StatusText
    {
        get => _statusText;
        private set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    private bool _isSweeping;
    public bool IsSweeping
    {
        get => _isSweeping;
        private set => this.RaiseAndSetIfChanged(ref _isSweeping, value);
    }

    // ── Per-region sweep progress (for the Price History monitor) ───────────────

    public record RegionSweepStatus(int RegionId, string RegionName, int Refreshed, int Queue)
    {
        public int Total => Refreshed + Queue; // types that trade in the region
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, RegionSweepStatus> _statusMap = new();

    private volatile IReadOnlyList<RegionSweepStatus> _sweepStatuses = [];
    /// <summary>Live per-region counts: how many types are refreshed (&lt;24h) vs queued.</summary>
    public IReadOnlyList<RegionSweepStatus> SweepStatuses => _sweepStatuses;

    private void SetStatus(int regionId, string name, int refreshed, int queue)
    {
        _statusMap[regionId] = new RegionSweepStatus(regionId, name, refreshed, Math.Max(0, queue));
        _sweepStatuses = _statusMap.Values.OrderBy(s => s.RegionName).ToList();
    }

    /// <summary>
    /// Recomputes the per-region refreshed/queue counts from the DB without any ESI calls.
    /// Cheap — used to populate the monitor when the settings panel opens or on a timer.
    /// </summary>
    public async Task RefreshStatusesAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var regions = await db.PriceHistoryRegions.AsNoTracking()
            .Select(r => new { r.RegionId, r.RegionName }).ToListAsync(ct);
        var configRegion = await BuildConfigRegionMapAsync(db, ct);
        var marketable   = await GetMarketableTypeIdsAsync(db, ct);

        // Drop regions no longer configured.
        foreach (var id in _statusMap.Keys.Where(k => regions.All(r => r.RegionId != k)).ToList())
            _statusMap.TryRemove(id, out _);

        foreach (var region in regions)
        {
            var cfgIds = configRegion.Where(kv => kv.Value == region.RegionId).Select(kv => kv.Key).ToList();
            var typeIds = await GetRegionTypeIdsAsync(db, region.RegionId, cfgIds, marketable, ct);
            var freshSet = await GetFreshTypeIdsAsync(db, region.RegionId, ct);
            int refreshed = typeIds.Count(t => freshSet.Contains(t));
            SetStatus(region.RegionId, region.RegionName, refreshed, typeIds.Count - refreshed);
        }
    }

    public MarketHistoryService(
        IDbContextFactory<AppDbContext> dbFactory,
        EsiClient                       esi,
        AppErrorLogger                  errorLogger,
        TimerSettingsService            timerSettings)
    {
        _dbFactory     = dbFactory;
        _esi           = esi;
        _errorLogger   = errorLogger;
        _timerSettings = timerSettings;
    }

    // ── The regions whose history is kept ───────────────────────────────────────

    public async Task<List<PriceHistoryRegion>> RegionsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.PriceHistoryRegions.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The regions, for Settings: The Forge and Domain when there are none, as a new database starts with.</summary>
    public async Task<List<PriceHistoryRegion>> RegionsOrFirstAsync()
    {
        if (await RegionsAsync().ConfigureAwait(false) is { Count: > 0 } regions) return regions;
        await AddRegionsAsync(new() { RegionId = 10000002, RegionName = "The Forge" },
                              new() { RegionId = 10000043, RegionName = "Domain" }).ConfigureAwait(false);
        return await RegionsAsync().ConfigureAwait(false);
    }

    public async Task AddRegionsAsync(params PriceHistoryRegion[] regions)
    {
        await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        db.PriceHistoryRegions.AddRange(regions);
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    public async Task RemoveRegionAsync(int regionId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.PriceHistoryRegions.Where(r => r.RegionId == regionId).ExecuteDeleteAsync().ConfigureAwait(false);
    }

    // ── Background sweep loop ───────────────────────────────────────────────────

    public void Start()
    {
        if (_loopTask is not null) return;
        _cts      = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token), _cts.Token);
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync();
        if (_loopTask is not null)
            try { await _loopTask; } catch (OperationCanceledException) { }

        // ⚠️ Cleared, not merely cancelled. A CancellationTokenSource stays cancelled once it
        // has been, so restarting onto the same one hands the loop a token that is already dead:
        // it returns on its first await and never runs again. Stop used to be called only on the
        // way out, where that could not matter. The worker lease can be lost and regained, so it
        // has to be an undoable thing now.
        _cts.Dispose();
        _cts      = null;
        _loopTask = null;
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        // Background for the ESI gate: never holds the slot kept for whatever the user is doing.
        using var _ = EsiClient.Background();

        // Let the first market refresh populate raw orders (so we know which types trade)
        // before the initial sweep.
        try { await Task.Delay(TimeSpan.FromSeconds(90), ct); }
        catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            try { await SweepAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                StatusText = $"Price history: error — {ex.Message[..Math.Min(60, ex.Message.Length)]}";
                _errorLogger.Log("MarketHistoryService", "SweepAsync", ex);
            }

            // How often we CHECK for lapsed items — distinct from the 24h per-item cache.
            // A scan that finds nothing stale is cheap, so we check frequently (default 10m):
            // items lapse their 24h freshness at staggered times, so frequent checks keep them
            // current and naturally spread the polls across the day instead of bursting daily.
            int intervalSeconds = _timerSettings.GetInterval("market.history", 600);
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
                await timer.WaitForNextTickAsync(ct);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// Refreshes 30-day market history for every type that currently has orders in each
    /// tracked Price-History region, skipping anything fetched within the last 24 hours.
    /// This is what lets the opportunity tools read history straight from the DB.
    /// </summary>
    public async Task SweepAsync(CancellationToken ct = default)
    {
        IsSweeping = true;
        try { await SweepCoreAsync(ct); }
        finally { IsSweeping = false; }
    }

    private async Task SweepCoreAsync(CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var regions = await db.PriceHistoryRegions.AsNoTracking()
            .Select(r => new { r.RegionId, r.RegionName })
            .ToListAsync(ct);
        if (regions.Count == 0)
        {
            StatusText = "Price history: no regions tracked";
            return;
        }

        int fetched = 0;
        // Map each enabled pricing config to its region. Region configs store the region in
        // LocationId; player-structure configs resolve through the structure's solar system.
        var configRegion = await BuildConfigRegionMapAsync(db, ct);
        var marketable   = await GetMarketableTypeIdsAsync(db, ct);

        // Build a per-region work list of stale types — the complete marketable set (not just
        // items with live orders), minus anything still fresh.
        var work = new List<RegionWork>();
        foreach (var region in regions)
        {
            var cfgIds  = configRegion.Where(kv => kv.Value == region.RegionId)
                                      .Select(kv => kv.Key).ToList();
            var typeIds = await GetRegionTypeIdsAsync(db, region.RegionId, cfgIds, marketable, ct);
            var freshTypes = await GetFreshTypeIdsAsync(db, region.RegionId, ct);

            var rw = new RegionWork(region.RegionId, region.RegionName, typeIds,
                new Queue<int>(typeIds.Where(t => !freshTypes.Contains(t))));
            work.Add(rw);
            SetStatus(rw.RegionId, rw.Name, typeIds.Count - rw.Stale.Count, rw.Stale.Count);
        }

        // Round-robin across regions — one item per region per cycle — so no region starves.
        // (Sequential per-region processing let the first/one region consume the whole
        // session, leaving others like The Forge with almost no history.)
        int sinceStatus = 0;
        while (!ct.IsCancellationRequested && work.Any(w => w.Stale.Count > 0))
        {
            foreach (var rw in work)
            {
                if (ct.IsCancellationRequested) break;
                if (rw.Stale.Count == 0) continue;

                // Pause rather than burn through the queue while ESI is error-limited.
                while (_esi.IsErrorLimitBlocked && !ct.IsCancellationRequested)
                {
                    StatusText = "Price history: paused — ESI error limit";
                    try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { break; }
                }
                if (ct.IsCancellationRequested) break;

                int typeId = rw.Stale.Dequeue();
                if (await EnsureFreshAsync(rw.RegionId, typeId, ct)) fetched++;
                SetStatus(rw.RegionId, rw.Name, rw.Total - rw.Stale.Count, rw.Stale.Count);

                if ((++sinceStatus & 31) == 0)
                    StatusText = $"Price history: {fetched:N0} fetched, {work.Sum(w => w.Stale.Count):N0} queued…";

                try { await Task.Delay(SweepFetchDelayMs, ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        // Accurate final counts from the DB (failed fetches stay queued for the next run).
        foreach (var rw in work)
        {
            var freshNow = await GetFreshTypeIdsAsync(db, rw.RegionId, ct);
            int refreshedNow = rw.TypeIds.Count(t => freshNow.Contains(t));
            SetStatus(rw.RegionId, rw.Name, refreshedNow, rw.TypeIds.Count - refreshedNow);
        }

        StatusText = $"Price history: {fetched:N0} fetched — {AppClock.Now:t}";
    }

    // Per-region stale queue used to round-robin the sweep.
    private sealed class RegionWork(int regionId, string name, List<int> typeIds, Queue<int> stale)
    {
        public int        RegionId => regionId;
        public string     Name     => name;
        public List<int>  TypeIds  => typeIds;
        public Queue<int> Stale    => stale;
        public int        Total    => typeIds.Count;
    }

    // Type IDs whose history is still fresh for a region: within 24h if the item trades,
    // or within 7 days if the last fetch found no history (marketable but untraded here).
    // EF Core's SQLite provider cannot translate a DateTimeOffset comparison in a Where,
    // so pull the region's fetch records and apply the cutoff in memory.
    private static async Task<HashSet<int>> GetFreshTypeIdsAsync(
        AppDbContext db, int regionId, CancellationToken ct)
    {
        var now = AppClock.UtcNow;
        var rows = await db.MarketHistoryFetches.AsNoTracking()
            .Where(f => f.RegionId == regionId)
            .Select(f => new { f.TypeId, f.FetchedAt, f.HadData })
            .ToListAsync(ct);
        return rows
            .Where(f => now - f.FetchedAt < (f.HadData ? CacheAge : EmptyCacheAge))
            .Select(f => f.TypeId)
            .ToHashSet();
    }

    // The complete set of types worth history for a region: every marketable item (published
    // with a market group) PLUS anything with live orders or already-stored history there.
    // This is deliberately NOT limited to items with current orders — an item may have no
    // orders today yet have traded in the past, and we want a complete market view.
    private static async Task<List<int>> GetRegionTypeIdsAsync(
        AppDbContext db, int regionId, List<int> cfgIds, HashSet<int> marketable, CancellationToken ct)
    {
        var set = new HashSet<int>(marketable);

        if (cfgIds.Count > 0)
            set.UnionWith(await db.MarketRawOrders.AsNoTracking()
                .Where(o => cfgIds.Contains(o.ConfigId)).Select(o => o.TypeId).Distinct().ToListAsync(ct));

        set.UnionWith(await db.MarketTypeHistories.AsNoTracking()
            .Where(h => h.RegionId == regionId).Select(h => h.TypeId).Distinct().ToListAsync(ct));

        return set.ToList();
    }

    // Marketable universe: published items sold on the market (have a market group).
    private static async Task<HashSet<int>> GetMarketableTypeIdsAsync(AppDbContext db, CancellationToken ct)
        => (await db.SdeTypes.AsNoTracking()
                .Where(t => t.Published && t.MarketGroupId != null)
                .Select(t => t.TypeId).ToListAsync(ct))
            .ToHashSet();

    // Resolves each enabled market pricing config to a region id.
    private static async Task<Dictionary<int, int>> BuildConfigRegionMapAsync(AppDbContext db, CancellationToken ct)
    {
        var configs = await db.MarketPricingConfigs.AsNoTracking()
            .Where(c => c.IsEnabled)
            .Select(c => new { c.Id, c.Method, c.LocationId })
            .ToListAsync(ct);

        var map = new Dictionary<int, int>();
        foreach (var c in configs)
        {
            int? region = c.Method == MarketMethod.EsiRegion ? (int)c.LocationId : null;

            if (region is null)
            {
                // Player structure: resolve through its solar system.
                region = await db.EsiStructureNames.AsNoTracking()
                    .Where(sn => sn.StructureId == c.LocationId && sn.SolarSystemId != 0)
                    .Join(db.SdeSolarSystems.AsNoTracking(),
                          sn => sn.SolarSystemId, ss => ss.SolarSystemId, (sn, ss) => (int?)ss.RegionId)
                    .FirstOrDefaultAsync(ct);

                // Fallback: LocationId is itself a region id (e.g. Fuzzwork region configs).
                if ((region is null or 0) &&
                    await db.SdeRegions.AsNoTracking().AnyAsync(r => r.RegionId == c.LocationId, ct))
                    region = (int)c.LocationId;
            }

            if (region is > 0) map[c.Id] = region.Value;
        }
        return map;
    }

    /// <summary>
    /// Ensures history for (regionId, typeId) is no older than 24 hours.
    /// Returns true if an ESI call was made (fetched), false if it was already fresh.
    /// Only records the fetch timestamp when ESI responds successfully.
    /// </summary>
    public async Task<bool> EnsureFreshAsync(int regionId, int typeId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var fetch = await db.MarketHistoryFetches.FindAsync([regionId, typeId], ct);

        if (fetch is not null &&
            AppClock.UtcNow - fetch.FetchedAt < (fetch.HadData ? CacheAge : EmptyCacheAge))
            return false; // already fresh

        var (entries, status) = await _esi.GetMarketHistoryAsync(regionId, typeId, ct);

        if (entries is null)
        {
            // Terminal 4xx (not rate-limit): ESI has no market history for this (region, type) —
            // e.g. a non-market type. Record the attempt as "no data" so the longer EmptyCacheAge
            // backoff applies instead of re-requesting (and erroring on) it every single sweep.
            if (status is >= 400 and < 500 and not (420 or 429))
            {
                if (fetch is null)
                {
                    fetch = new MarketHistoryFetch { RegionId = regionId, TypeId = typeId };
                    db.MarketHistoryFetches.Add(fetch);
                }
                fetch.FetchedAt = AppClock.UtcNow;
                fetch.HadData   = false;
                await db.SaveChangesAsync(ct);
                return true;
            }
            // Transient (error-limit blocked / 420 / 429 / 5xx) — don't record, retry next sweep.
            return true;
        }

        // Accumulate history rather than replace it. ESI only returns a rolling window
        // (~13 months); older rows we've previously stored would be lost on a full replace.
        // Instead, refresh only the window ESI actually returned (delete + reinsert from its
        // oldest returned date forward — settled past days are immutable, only the newest
        // day changes) and KEEP everything older that we've accumulated over time.
        if (entries.Count > 0)
        {
            var minDate = entries.Min(e => e.Date); // oldest date in ESI's current window

            #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
            await db.MarketTypeHistories
                .Where(h => h.RegionId == regionId && h.TypeId == typeId
                         && string.Compare(h.Date, minDate) >= 0)
                .ExecuteDeleteAsync(ct);
            #pragma warning restore CA1309

            db.MarketTypeHistories.AddRange(entries.Select(e => new MarketTypeHistory
            {
                RegionId   = regionId,
                TypeId     = typeId,
                Date       = e.Date,
                Average    = e.Average,
                Highest    = e.Highest,
                Lowest     = e.Lowest,
                Volume     = e.Volume,
                OrderCount = e.OrderCount,
            }));
        }
        // entries.Count == 0 → ESI has no history right now; leave any accumulated rows intact.

        if (fetch is null)
        {
            fetch = new MarketHistoryFetch { RegionId = regionId, TypeId = typeId };
            db.MarketHistoryFetches.Add(fetch);
        }
        fetch.FetchedAt = AppClock.UtcNow;
        // Items that returned no history (marketable but untraded here) are re-checked on the
        // longer EmptyCacheAge instead of every 24h, to bound wasted empty fetches.
        fetch.HadData   = entries.Count > 0;

        await db.SaveChangesAsync(ct);
        return true;
    }

    // Cutoff (ISO yyyy-MM-dd) for the trailing 30-CALENDAR-day window. Dates are stored as
    // ISO strings, so lexicographic comparison is a valid date comparison. Using a calendar
    // window — not the 30 most recent rows — matters for illiquid items: an item that trades
    // a couple of times a month would otherwise sum ~30 *trading days* spanning a year and
    // hugely overcount its "30-day" volume.
    private static string ThirtyDayCutoff() => AppClock.UtcDateTime.AddDays(-30).ToString("yyyy-MM-dd");

    /// <summary>
    /// ISK value traded over the last 30 calendar days. Reads the background-swept cache.
    /// </summary>
    public async Task<double> Get30DayIskVolumeAsync(int regionId, int typeId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(CancellationToken.None);
        var cutoff = ThirtyDayCutoff();
        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var recent = await db.MarketTypeHistories
            .Where(h => h.RegionId == regionId && h.TypeId == typeId
                     && string.Compare(h.Date, cutoff) >= 0)
            .Select(h => new { h.Volume, h.Average })
            .ToListAsync(CancellationToken.None);
        #pragma warning restore CA1309
        return recent.Sum(h => (double)h.Volume * h.Average);
    }

    /// <summary>
    /// What each type sold in a region lately, whether its history was ever read, and when. Every type asked for is in the
    /// answer. For a list: one read in slices, not one per type.
    /// </summary>
    /// <param name="days">What <see cref="RecentSales.UnitsInDays"/> counts; the rest is over 30 days.</param>
    public async Task<Dictionary<int, RecentSales>> RecentSalesAsync(
        int regionId, IReadOnlyCollection<int> typeIds, int days = 30, CancellationToken ct = default)
    {
        var result = new Dictionary<int, RecentSales>();
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var cutoff     = ThirtyDayCutoff();
        var daysCutoff = AppClock.UtcDateTime.AddDays(-Math.Max(1, days)).ToString("yyyy-MM-dd");
        var from       = string.CompareOrdinal(cutoff, daysCutoff) <= 0 ? cutoff : daysCutoff;   // the earlier of the two
        foreach (var slice in typeIds.Distinct().Chunk(1000))
        {
            #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
            var rows = (await db.MarketTypeHistories
                .Where(h => h.RegionId == regionId && slice.Contains(h.TypeId) && string.Compare(h.Date, from) >= 0)
                .Select(h => new { h.TypeId, h.Date, h.Volume, h.Average })
                .ToListAsync(ct)).ToLookup(h => h.TypeId);
            #pragma warning restore CA1309
            var reads = await db.MarketHistoryFetches.AsNoTracking()
                .Where(f => f.RegionId == regionId && slice.Contains(f.TypeId)).ToDictionaryAsync(f => f.TypeId, ct);
            // Read before the reads were noted down: its history is there, if not of late.
            var unnoted = slice.Where(id => !reads.ContainsKey(id) && !rows.Contains(id)).ToList();
            var before = unnoted.Count == 0 ? [] : (await db.MarketTypeHistories
                .Where(h => h.RegionId == regionId && unnoted.Contains(h.TypeId)).Select(h => h.TypeId).Distinct().ToListAsync(ct)).ToHashSet();

            foreach (var id in slice)
            {
                var in30 = rows[id].Where(h => string.CompareOrdinal(h.Date, cutoff) >= 0).ToList();
                var read = reads.GetValueOrDefault(id);
                result[id] = new RecentSales(
                    in30.Sum(h => (double)h.Volume), in30.Sum(h => (double)h.Volume * h.Average), in30.Count(h => h.Volume > 0),
                    rows[id].Where(h => string.CompareOrdinal(h.Date, daysCutoff) >= 0).Sum(h => (double)h.Volume),
                    read is not null || rows.Contains(id) || before.Contains(id), read?.FetchedAt, read?.HadData ?? false);
            }
        }
        return result;
    }

    /// <summary>
    /// Total units traded over the last 30 calendar days.
    /// </summary>
    public async Task<double> Get30DayUnitVolumeAsync(int regionId, int typeId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(CancellationToken.None);
        var cutoff = ThirtyDayCutoff();
        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var recent = await db.MarketTypeHistories
            .Where(h => h.RegionId == regionId && h.TypeId == typeId
                     && string.Compare(h.Date, cutoff) >= 0)
            .Select(h => h.Volume)
            .ToListAsync(CancellationToken.None);
        #pragma warning restore CA1309
        return recent.Sum(v => (double)v);
    }

    /// <summary>
    /// Returns all cached history rows newest-first.
    /// </summary>
    public async Task<List<MarketTypeHistory>> GetHistoryAsync(int regionId, int typeId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(CancellationToken.None);
        return await db.MarketTypeHistories
            .Where(h => h.RegionId == regionId && h.TypeId == typeId)
            .OrderByDescending(h => h.Date)
            .ToListAsync(CancellationToken.None);
    }
}
