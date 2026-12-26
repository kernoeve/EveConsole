using EveConsole.Data;

namespace EveConsole.Services;

/// <summary>An item that sells for more at the destination than it costs at the source, the best profit for its size first.</summary>
/// <param name="TypeName">In English.</param>
/// <param name="DestPrice">The best buy order's price, or the cheapest sell order's when undercutting.</param>
/// <param name="ProfitPerUnit">After the fees of selling it. Buying from a sell order costs none.</param>
/// <param name="MaxQty">What is on offer at both ends.</param>
public sealed record TradeCandidate(
    int TypeId, string TypeName,
    double BestSell, double DestPrice,
    double ProfitPerUnit, double M3PerUnit, double ProfitPerM3,
    long MaxQty);

/// <summary>What can be bought at one market to sell at another, from the orders already read.</summary>
public sealed class TradeOpportunitiesService(SellingCosts selling)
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

    /// <param name="undercut">Sell by an order under the destination's cheapest, rather than to its buy orders.</param>
    public async Task<List<TradeCandidate>> CandidatesAsync(
        long sourceId, long destId, bool undercut, IReadOnlyCollection<int> excludedMarketGroups, CancellationToken ct = default)
    {
        var exclusionClause = excludedMarketGroups.Count > 0
            ? $"""AND (t."MarketGroupId" IS NULL OR t."MarketGroupId" NOT IN ({string.Join(",", excludedMarketGroups)})) """
            : "";

        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.Command((undercut ? UndercutSql : CandidateSql).Replace("/*EXCLUSION*/", exclusionClause));
        cmd.AddWithValue("@sourceId", sourceId);
        cmd.AddWithValue("@destId",   destId);
        cmd.AddWithValue("@kept",     (await selling.RatesAsync(ct).ConfigureAwait(false)).Kept(toBuyOrder: !undercut));

        var list = new List<TradeCandidate>();
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new TradeCandidate(
                reader.GetInt32(0), reader.GetString(1), reader.GetDouble(2), reader.GetDouble(3),
                reader.GetDouble(4), reader.GetDouble(5), reader.GetDouble(6), reader.GetInt64(7)));
        return list;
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

    // ⚠️ A property, not a const: it interpolates the engine-correct scalar-min function.
    private static string CandidateSql => $$"""
        WITH src AS (
            SELECT "TypeId",
                   MIN("Price")        AS BestSell,
                   SUM("VolumeRemain") AS AvailSell
            FROM "MarketRawOrders"
            WHERE "LocationId" = @sourceId AND "IsBuyOrder" = FALSE
            GROUP BY "TypeId"
        ),
        dst AS (
            -- Only count buy-order volume where that individual order's price
            -- exceeds the source sell price after tax — avoids mixing in junk 1-ISK orders.
            SELECT d."TypeId",
                   MAX(d."Price")        AS BestBuy,
                   SUM(d."VolumeRemain") AS AvailBuy
            FROM "MarketRawOrders" d
            JOIN src s ON s."TypeId" = d."TypeId"
                       AND d."Price" * @kept > s.BestSell
            WHERE d."LocationId" = @destId AND d."IsBuyOrder" = TRUE
            GROUP BY d."TypeId"
        )
        SELECT
            s."TypeId",
            t."Name",
            CAST(s.BestSell AS DOUBLE PRECISION)                                 AS BestSell,
            CAST(d.BestBuy  AS DOUBLE PRECISION)                                 AS BestBuy,
            CAST(d.BestBuy * @kept - s.BestSell AS DOUBLE PRECISION)             AS ProfitPerUnit,
            CAST(t."Volume" AS DOUBLE PRECISION)                                 AS M3PerUnit,
            CAST((d.BestBuy * @kept - s.BestSell) / t."Volume" AS DOUBLE PRECISION) AS ProfitPerM3,
            {{AppDb.LeastFn}}(s.AvailSell, d.AvailBuy)                             AS MaxQty
        FROM src s
        JOIN dst d ON d."TypeId" = s."TypeId"
        JOIN "SdeTypes" t ON t."TypeId" = s."TypeId"
        WHERE t."Volume" > 0
        /*EXCLUSION*/
        ORDER BY ProfitPerM3 DESC
        """;

    private const string UndercutSql = """
        WITH src AS (
            SELECT "TypeId",
                   MIN("Price")        AS BestSell,
                   SUM("VolumeRemain") AS AvailSell
            FROM "MarketRawOrders"
            WHERE "LocationId" = @sourceId AND "IsBuyOrder" = FALSE
            GROUP BY "TypeId"
        ),
        dst AS (
            SELECT "TypeId",
                   MIN("Price") AS DestSell
            FROM "MarketRawOrders"
            WHERE "LocationId" = @destId AND "IsBuyOrder" = FALSE
            GROUP BY "TypeId"
        )
        SELECT
            s."TypeId",
            t."Name",
            CAST(s.BestSell  AS DOUBLE PRECISION)                                AS BestSell,
            CAST(d.DestSell  AS DOUBLE PRECISION)                                AS DestSell,
            CAST(d.DestSell * @kept - s.BestSell AS DOUBLE PRECISION)            AS ProfitPerUnit,
            CAST(t."Volume"  AS DOUBLE PRECISION)                                AS M3PerUnit,
            CAST((d.DestSell * @kept - s.BestSell) / t."Volume" AS DOUBLE PRECISION) AS ProfitPerM3,
            s.AvailSell                                              AS MaxQty
        FROM src s
        JOIN dst d ON d."TypeId" = s."TypeId"
        JOIN "SdeTypes" t ON t."TypeId" = s."TypeId"
        WHERE d.DestSell * @kept > s.BestSell
          AND t."Volume" > 0
        /*EXCLUSION*/
        ORDER BY ProfitPerM3 DESC
        """;
}
