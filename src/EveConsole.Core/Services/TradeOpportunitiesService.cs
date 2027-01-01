using EveConsole.Data;

namespace EveConsole.Services;

/// <summary>What can be bought at one market to sell at another, from the orders already read.</summary>
public sealed class TradeOpportunitiesService(SellingCosts selling, MarketHistoryService history)
{
    /// <summary>Every place with orders. The name is null where it is not known.</summary>
    public async Task<List<(long LocationId, string? Name)>> StationsAsync(CancellationToken ct = default)
    {
        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.Command(StationsSql);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var found = new List<(long, string?)>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            found.Add((reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        return found;
    }

    /// <summary>What to buy and take over, within the hold, the budget and what the destination sells. Null when a filter needs
    /// the destination's region and nothing says which that is.</summary>
    public async Task<TradePlan?> PlanAsync(TradeQuery q, CancellationToken ct = default)
    {
        var destRegion = await RegionOfAsync(q.DestId, ct).ConfigureAwait(false);
        if ((q.MinIskVol30d ?? q.MinUnitVol30d) is not null && destRegion is null) return null;
        var sourceRegion = await RegionOfAsync(q.SourceId, ct).ConfigureAwait(false);

        var (candidates, sourceRead, destRead) = await CandidatesAsync(q, ct).ConfigureAwait(false);
        List<int> ids = [.. candidates.Select(c => c.TypeId)];
        // From the history the background sweep keeps: no ESI calls here.
        var atDest   = await SalesInAsync(destRegion, ids, q.CapDays ?? 30, ct).ConfigureAwait(false);
        var atSource = sourceRegion == destRegion ? atDest : await SalesInAsync(sourceRegion, ids, 30, ct).ConfigureAwait(false);

        var now  = AppClock.UtcNow;
        var kept = new List<TradeCandidate>();
        var why  = new Dictionary<int, List<Doubt>>();
        var hidden = 0;
        foreach (var c in candidates)
        {
            var sold = atDest[c.TypeId];
            if (sold.Isk < q.MinIskVol30d || sold.Units < q.MinUnitVol30d) continue;
            // No more than the destination's region took in the days set: buying 1,000 of something that moved 3 a month is
            // stock for years. Only where the history has been read: an item it has not reached yet is not capped to nothing.
            if (Most(c.TypeId) <= 0) continue;
            List<Doubt> doubts =
            [
                .. MarketDoubts.Of(new PricedAt(q.SourceName, c.BestBuy, atSource[c.TypeId], c.AtSource, sourceRead, Sells: false), now),
                .. MarketDoubts.Of(new PricedAt(q.DestName, c.BestSell, sold, c.AtDest, destRead, Sells: true), now),
            ];
            if (q.HideDoubtful && doubts.Count > 0) { hidden++; continue; }
            why[c.TypeId] = doubts;
            kept.Add(c);
        }

        long Most(int typeId) =>
            q.CapDays is not null && atDest[typeId] is { Known: true } s ? (long)s.UnitsInDays : long.MaxValue;

        var taken = TradeSteps.Fill(kept, q.CargoM3, q.IskCap, Most);
        var lines = kept.Where(c => taken.ContainsKey(c.TypeId)).Select(c =>
        {
            var steps = taken[c.TypeId];
            var sales = steps.Sum(s => s.Units * s.Sell);
            return new TradeLine(c, steps.Sum(s => s.Units), steps.Sum(s => s.Units * s.Buy), sales, sales * c.Kept,
                steps[0].Buy, steps[^1].Buy, atDest[c.TypeId], why[c.TypeId]);
        });
        return new TradePlan([.. lines], hidden, sourceRead, destRead, destRegion);
    }

    private async Task<Dictionary<int, RecentSales>> SalesInAsync(int? region, List<int> ids, int days, CancellationToken ct) =>
        region is { } r ? await history.RecentSalesAsync(r, ids, days, ct).ConfigureAwait(false) : ids.ToDictionary(id => id, _ => RecentSales.NotRead);

    private sealed record Order(long Id, bool AtSource, double Price, long Units, DateTimeOffset ReadAt);

    /// <summary>Every item with a unit that makes a profit, and when each place's orders were read.</summary>
    private async Task<(List<TradeCandidate> Items, DateTimeOffset? SourceRead, DateTimeOffset? DestRead)> CandidatesAsync(TradeQuery q, CancellationToken ct)
    {
        var exclusionClause = q.ExcludedMarketGroups.Count > 0
            ? $"""AND (t."MarketGroupId" IS NULL OR t."MarketGroupId" NOT IN ({string.Join(",", q.ExcludedMarketGroups)})) """
            : "";
        var kept = (await selling.RatesAsync(ct).ConfigureAwait(false)).Kept(toBuyOrder: !q.Undercut);

        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.Command(OrdersSql(q.Undercut).Replace("/*EXCLUSION*/", exclusionClause));
        cmd.AddWithValue("@sourceId", q.SourceId);
        cmd.AddWithValue("@destId",   q.DestId);
        cmd.AddWithValue("@kept",     kept);
        cmd.AddWithValue("@above",    1 + MarketDoubts.Near);
        cmd.AddWithValue("@below",    1 - MarketDoubts.Near);

        var byType = new Dictionary<int, (string Name, double M3, List<Order> Orders)>();
        using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var id = reader.GetInt32(0);
                if (!byType.TryGetValue(id, out var item)) byType[id] = item = (reader.GetString(1), reader.GetDouble(2), []);
                item.Orders.Add(new Order(reader.GetInt64(4), reader.GetInt32(3) == 0, reader.GetDouble(5), reader.GetInt64(6),
                    await reader.GetFieldValueAsync<DateTimeOffset>(7, ct).ConfigureAwait(false)));
            }

        var items = new List<TradeCandidate>();
        DateTimeOffset? sourceRead = null, destRead = null;
        foreach (var (id, (name, m3, all)) in byType)
        {
            // An order two of the user's market sources both read is one order: its latest reading.
            var orders = all.GroupBy(o => o.Id).Select(g => g.MaxBy(o => o.ReadAt)!).ToList();
            var asks = orders.Where(o => o.AtSource).ToList();
            var dest = orders.Where(o => !o.AtSource).ToList();
            if (asks.Count == 0 || dest.Count == 0) continue;
            sourceRead = Later(sourceRead, asks.Max(o => o.ReadAt));
            destRead   = Later(destRead, dest.Max(o => o.ReadAt));

            double bestBuy = asks.Min(o => o.Price), bestSell = q.Undercut ? dest.Min(o => o.Price) : dest.Max(o => o.Price);
            var steps = q.Undercut
                ? TradeSteps.At(asks.Select(o => (o.Price, o.Units)), bestSell, kept)
                : TradeSteps.Match(asks.Select(o => (o.Price, o.Units)), dest.Select(o => (o.Price, o.Units)), kept);
            if (steps.Count == 0) continue;
            items.Add(new TradeCandidate(id, name, m3, kept, steps, bestBuy, bestSell,
                NearTo([.. asks.Where(o => o.Price <= bestBuy * (1 + MarketDoubts.Near))]),
                NearTo([.. dest.Where(o => q.Undercut ? o.Price <= bestSell * (1 + MarketDoubts.Near) : o.Price >= bestSell * (1 - MarketDoubts.Near))])));
        }
        return (items, sourceRead, destRead);

        static NearOrders NearTo(List<Order> near) => new(near.Count, near.Sum(o => o.Units));
        static DateTimeOffset Later(DateTimeOffset? a, DateTimeOffset b) => a is { } known && known > b ? known : b;
    }

    /// <summary>The region a station or structure is in, or null when nothing here says.</summary>
    public async Task<int?> RegionOfAsync(long locationId, CancellationToken ct = default)
    {
        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);

        using var cmd = conn.CreateCommand();

        // NPC station: resolve via the station's solar system. SdeStations.RegionId is
        // populated now (by the importer, and by a startup repair for databases imported
        // before that fix), but the join is kept deliberately — it is correct whatever
        // state the column is in.
        cmd.CommandText = AppDb.CaseInsensitiveLike("""
            SELECT ss."RegionId"
            FROM "SdeStations"     s
            JOIN "SdeSolarSystems" ss ON ss."SolarSystemId" = s."SolarSystemId"
            WHERE s."StationId" = @id AND s."SolarSystemId" != 0
            """);
        cmd.AddWithValue("@id", (int)Math.Min(locationId, int.MaxValue));
        var region = ToRegionId(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        if (region.HasValue) return region;

        // Player structure path 1: resolved name record already has SolarSystemId
        cmd.CommandText = AppDb.CaseInsensitiveLike("""
            SELECT ss."RegionId"
            FROM "EsiStructureNames" sn
            JOIN "SdeSolarSystems"   ss ON ss."SolarSystemId" = sn."SolarSystemId"
            WHERE sn."StructureId" = @sid AND sn."SolarSystemId" != 0
            """);
        cmd.Parameters.Clear();
        cmd.AddWithValue("@sid", locationId);
        region = ToRegionId(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        if (region.HasValue) return region;

        // Player structure path 2: derive from any cached order at that location
        cmd.CommandText = AppDb.CaseInsensitiveLike("""
            SELECT ss."RegionId"
            FROM "MarketRawOrders" o
            JOIN "SdeSolarSystems" ss ON ss."SolarSystemId" = o."SystemId"
            WHERE o."LocationId" = @lid AND o."SystemId" != 0
            LIMIT 1
            """);
        cmd.Parameters.Clear();
        cmd.AddWithValue("@lid", locationId);
        region = ToRegionId(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        if (region.HasValue) return region;

        return null;
    }

    // Treats NULL/DBNull and a 0 region id as "unresolved" so callers fall through.
    private static int? ToRegionId(object? scalar)
    {
        if (scalar is null or DBNull) return null;
        var id = Convert.ToInt32(scalar);
        return id != 0 ? id : null;
    }

    // ── SQL ───────────────────────────────────────────────────────────────────

    private const string StationsSql = """
        SELECT o."LocationId",
               COALESCE(s."Name", sn."Name") AS "StationName"
        FROM (
            SELECT DISTINCT "LocationId" FROM "MarketRawOrders"
        ) o
        LEFT JOIN "SdeStations"       s  ON s."StationId"   = CAST(o."LocationId" AS BIGINT)
        LEFT JOIN "EsiStructureNames" sn ON sn."StructureId" = o."LocationId"
        """;

    /// <summary>
    /// The orders of every item whose best unit makes a profit: those a unit can make one with, and those near the best price
    /// at each end, which say whether that price stands alone. Side 0 is the source.
    /// </summary>
    private static string OrdersSql(bool undercut) => $$"""
        WITH src AS (
            SELECT "TypeId", MIN("Price") AS Best
            FROM "MarketRawOrders"
            WHERE "LocationId" = @sourceId AND "IsBuyOrder" = FALSE
            GROUP BY "TypeId"
        ),
        dst AS (
            SELECT "TypeId", {{(undercut ? "MIN" : "MAX")}}("Price") AS Best
            FROM "MarketRawOrders"
            WHERE "LocationId" = @destId AND "IsBuyOrder" = {{(undercut ? "FALSE" : "TRUE")}}
            GROUP BY "TypeId"
        ),
        pair AS (
            SELECT s."TypeId", t."Name", t."Volume", s.Best AS SrcBest, d.Best AS DstBest
            FROM src s
            JOIN dst d ON d."TypeId" = s."TypeId"
            JOIN "SdeTypes" t ON t."TypeId" = s."TypeId"
            WHERE d.Best * @kept > s.Best AND t."Volume" > 0
            /*EXCLUSION*/
        )
        SELECT p."TypeId", p."Name", CAST(p."Volume" AS DOUBLE PRECISION), 0, o."OrderId", CAST(o."Price" AS DOUBLE PRECISION), o."VolumeRemain", o."FetchedAt"
        FROM pair p
        JOIN "MarketRawOrders" o ON o."TypeId" = p."TypeId"
        WHERE o."LocationId" = @sourceId AND o."IsBuyOrder" = FALSE
          AND (o."Price" < p.DstBest * @kept OR o."Price" <= p.SrcBest * @above)
        UNION ALL
        SELECT p."TypeId", p."Name", CAST(p."Volume" AS DOUBLE PRECISION), 1, o."OrderId", CAST(o."Price" AS DOUBLE PRECISION), o."VolumeRemain", o."FetchedAt"
        FROM pair p
        JOIN "MarketRawOrders" o ON o."TypeId" = p."TypeId"
        WHERE o."LocationId" = @destId
          AND {{(undercut
                  ? """o."IsBuyOrder" = FALSE AND o."Price" <= p.DstBest * @above"""
                  : """o."IsBuyOrder" = TRUE AND (o."Price" * @kept > p.SrcBest OR o."Price" >= p.DstBest * @below)""")}}
        """;
}
