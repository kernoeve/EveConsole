using System.Data.Common;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What was owned on one day, by where it was. The day as yyyy-MM-dd.</summary>
/// <param name="Owners">How many owners the day is built from: a day still being written has fewer than the one before.</param>
public sealed record NetWorthDay(
    string Date, double Assets, double Industry, double Wallet,
    double SellOrders, double BuyEscrow, double Collateral, double Contracts, double Total,
    int Owners = 1);

public class NetWorthService(IDbContextFactory<AppDbContext> dbFactory, AppErrorLogger errorLogger)
{
    /// <summary>The last failure logged, so a recalculation failing the same way every poll
    /// cycle is reported once, not once per owner per cycle.</summary>
    private string? _lastFailure;

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task RecalculateAsync(long ownerId, string ownerType, CancellationToken ct = default)
    {
        try
        {
            await using var db   = await dbFactory.CreateDbContextAsync(ct);
            // ⚠️ Not cast to a provider type. On a server this connection is an
            // NpgsqlConnection, and the cast threw before a single query ran — "Unable to
            // cast object of type Npgsql.NpgsqlConnection to type
            // Microsoft.Data.Sqlite.SqliteConnection". Nothing below actually needed the derived
            // type: CreateCommand and AddWithValue are both on DbConnection/DbCommand.
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open)
                await conn.OpenAsync(ct);

            var today = AppClock.UtcDateTime.ToString("yyyy-MM-dd");

            var assets      = Math.Round(await ScalarAsync(conn, AssetValueSql,        ownerId, ownerType, ct), 2);
            var industry    = Math.Round(await ScalarAsync(conn, IndustryJobValueSql,   ownerId, ownerType, ct), 2);
            var wallet      = Math.Round(await ScalarAsync(conn, WalletBalanceSql,      ownerId, ownerType, ct), 2);
            var sellOrders  = Math.Round(await ScalarAsync(conn, SellOrderValueSql,     ownerId, ownerType, ct), 2);
            var buyEscrow   = Math.Round(await ScalarAsync(conn, BuyOrderEscrowSql,     ownerId, ownerType, ct), 2);
            var collateral  = Math.Round(await ScalarAsync(conn, ContractCollateralSql, ownerId, ownerType, ct), 2);
            var contracts   = Math.Round(await ScalarAsync(conn, ContractValueSql,      ownerId, ownerType, ct), 2);
            var total       = Math.Round(assets + industry + wallet + sellOrders + buyEscrow + collateral + contracts, 2);

            var existing = await db.NetWorthSnapshots
                .FirstOrDefaultAsync(n => n.OwnerId == ownerId && n.OwnerType == ownerType && n.Date == today, ct);

            if (existing is null)
            {
                db.NetWorthSnapshots.Add(new NetWorthSnapshot
                {
                    OwnerId            = ownerId,
                    OwnerType          = ownerType,
                    Date               = today,
                    AssetValue         = assets,
                    IndustryJobValue   = industry,
                    WalletBalance      = wallet,
                    SellOrderValue     = sellOrders,
                    BuyOrderEscrow     = buyEscrow,
                    ContractCollateral = collateral,
                    ContractValue      = contracts,
                    Total              = total,
                    ComputedAt         = AppClock.UtcNow,
                });
            }
            else
            {
                existing.AssetValue         = assets;
                existing.IndustryJobValue   = industry;
                existing.WalletBalance      = wallet;
                existing.SellOrderValue     = sellOrders;
                existing.BuyOrderEscrow     = buyEscrow;
                existing.ContractCollateral = collateral;
                existing.ContractValue      = contracts;
                existing.Total              = total;
                existing.ComputedAt         = AppClock.UtcNow;
            }

            await db.SaveChangesAsync(ct);
            _lastFailure = null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Non-fatal — the next cycle retries. ⚠️ But never silent: swallowed whole, a query
            // PostgreSQL refused kept every owner's daily snapshot from being written for a month,
            // and nothing anywhere said so.
            var key = $"{ex.GetType().Name}: {ex.Message}";
            if (key == _lastFailure) return;
            _lastFailure = key;
            errorLogger.Log("NetWorth", $"recalculating {ownerType} {ownerId}", ex);
        }
    }

    // ── Scalar query helper ───────────────────────────────────────────────────

    private static async Task<double> ScalarAsync(
        DbConnection conn, string sql, long ownerId, string ownerType, CancellationToken ct)
    {
        using var cmd = conn.Command(sql);
        cmd.AddWithValue("@ownerId",   ownerId);
        cmd.AddWithValue("@ownerType", ownerType);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is DBNull or null ? 0.0 : Convert.ToDouble(result);
    }

    // ── SQL queries ───────────────────────────────────────────────────────────

    // An item's unit value: the configured market price (which already carries contract prices
    // for items that trade only by contract), else build cost plus the missing-price markup.
    // Needs p = "MarketItemPrices", bc = "BuildCosts" and mds = "MarketDefaultSettings".
    private const string UnitValueSql = """
        COALESCE(
            NULLIF(
                CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                    CASE COALESCE(mds."AssetValuePriceType", 'Midpoint')
                        WHEN 'Buy'  THEN p."BuyPrice"
                        WHEN 'Sell' THEN p."SellPrice"
                        ELSE             p."Midpoint"
                    END
                ELSE NULL END,
            0.0),
            CASE WHEN bc."TotalCost" > 0
                 THEN bc."TotalCost" * (1.0 + COALESCE(mds."MissingPriceMarkupPct", 15.0) / 100.0)
                 ELSE 0.0 END
        )
        """;

    // The Net Worth build-cost cap (Settings → Market): build cost plus NetWorthBuildCapPct%, or
    // NULL when the cap is off or the item has no build cost of its own. ⚠️ A "bought" build cost
    // is the item's own market price (BuildCostService could not cost a build), so capping
    // against it would cap a price against itself; those rows are left uncapped.
    private const string BuildCapSql = """
        (CASE WHEN COALESCE(mds."NetWorthBuildCapEnabled", TRUE) = TRUE
                   AND bc."Bought" = FALSE
                   AND CAST(bc."TotalCost" AS DOUBLE PRECISION) > 0
              THEN CAST(bc."TotalCost" AS DOUBLE PRECISION)
                   * (1.0 + COALESCE(CAST(mds."NetWorthBuildCapPct" AS DOUBLE PRECISION), 50.0) / 100.0)
         END)
        """;

    // The unit value, held to the build-cost cap. Net Worth only: the Asset Browser, appraisals
    // and the rest keep the market's figure (the user's choice, 2026-11-30), so an item over the
    // cap reads higher there than it counts here.
    private const string CappedUnitValueSql = $"""
        (CASE WHEN {BuildCapSql} IS NOT NULL AND ({UnitValueSql}) > {BuildCapSql}
              THEN {BuildCapSql}
              ELSE ({UnitValueSql})
         END)
        """;

    // What Net Worth counts an item at: its Price Override's market value where one is set, else
    // the capped unit value. Needs po = "PriceOverrides" as well.
    //
    // ⚠️ An override is the user's own figure, so it replaces the market and contract value
    // outright and is not held to the build-cost cap (the user's rule, 2026-11-30). An override of
    // 0 counts: it is how an item is deliberately valued at nothing.
    private const string NetWorthUnitValueSql = $"""
        (CASE WHEN po."MarketValue" IS NOT NULL THEN CAST(po."MarketValue" AS DOUBLE PRECISION)
              ELSE {CappedUnitValueSql}
         END)
        """;

    // All items in EsiAssets priced via MarketDefaultSettings.
    // BPCs = 0; BPOs = SDE base price; everything else = its override, else the configured market
    // price, capped.
    private const string AssetValueSql = $"""
        SELECT COALESCE(SUM(
            CAST(a."Quantity" AS DOUBLE PRECISION) * CASE
                WHEN a."IsBlueprintCopy" = TRUE THEN 0.0
                WHEN a."IsBlueprintCopy" = FALSE THEN COALESCE(t."BasePrice", 0.0)
                ELSE {NetWorthUnitValueSql}
            END
        ), 0.0)
        FROM "EsiAssets" a
        LEFT JOIN "SdeTypes" t
               ON t."TypeId" = a."TypeId"
        LEFT JOIN "MarketDefaultSettings" mds ON mds."Id" = 1
        LEFT JOIN "MarketItemPrices" p
               ON mds."AssetValueConfigId" IS NOT NULL
              AND p."ConfigId" = mds."AssetValueConfigId"
              AND p."TypeId"   = a."TypeId"
        LEFT JOIN "BuildCosts" bc ON bc."TypeId" = a."TypeId"
        LEFT JOIN "PriceOverrides" po ON po."TypeId" = a."TypeId"
        WHERE a."OwnerId" = @ownerId AND a."OwnerType" = @ownerType
        """;

    // Active/paused/ready industry jobs: source blueprint value (BPO base price, returned on
    // completion) + product value. Copying (5) and invention (8) produce blueprint COPIES, valued
    // as BPCs from contracts (ContractPrices effective price) — NOT as the source BPO's market price.
    //
    // The product of a manufacturing or reaction job is valued as an asset is, held to the same
    // build-cost cap. (UnitValueSql's AssetValueConfigId test is redundant here — the price join
    // already requires it — but harmless.)
    private const string IndustryJobValueSql = $"""
        SELECT COALESCE(SUM(
            COALESCE(CASE WHEN ebp."Quantity" = -1 THEN COALESCE(bt."BasePrice", 0.0) ELSE 0.0 END, 0.0)
            +
            CASE
                -- ME/TE research (3, 4) produces no new item: the BPO is both input
                -- and output, so it is valued once above via the BPO base price and
                -- must not add any output value here (would double-count).
                WHEN j."ActivityId" IN (3, 4) THEN 0.0
                WHEN j."ActivityId" IN (5, 8) THEN
                    CAST(j."Runs" AS DOUBLE PRECISION) * COALESCE({ContractPricing.EffectivePriceSql}, 0.0)
                ELSE CAST(COALESCE(bp."Quantity", 1) * j."Runs" AS DOUBLE PRECISION) * {NetWorthUnitValueSql}
            END
        ), 0.0)
        FROM "EsiIndustryJobs" j
        LEFT JOIN "EsiBlueprints" ebp
               ON ebp."ItemId"    = j."BlueprintId"
              AND ebp."OwnerId"   = j."OwnerId"
              AND ebp."OwnerType" = j."OwnerType"
        LEFT JOIN "SdeTypes" bt
               ON bt."TypeId" = j."BlueprintTypeId"
        -- ⚠️ The SDE names its activities; a job numbers them. Compared as they were, the text
        -- against the number, PostgreSQL refused the whole query, and SQLite matched nothing and
        -- counted every run as making one item — a fuel block job at a fortieth of its output.
        LEFT JOIN "SdeBlueprintProducts" bp
               ON bp."TypeId"        = j."BlueprintTypeId"
              AND bp."Activity"      = CASE j."ActivityId"
                                           WHEN 1  THEN 'manufacturing'
                                           WHEN 9  THEN 'reaction'
                                           WHEN 11 THEN 'reaction'
                                       END
              AND bp."ProductTypeId" = j."ProductTypeId"
        LEFT JOIN "MarketDefaultSettings" mds ON mds."Id" = 1
        LEFT JOIN "MarketItemPrices" p
               ON mds."AssetValueConfigId" IS NOT NULL
              AND p."ConfigId" = mds."AssetValueConfigId"
              AND p."TypeId"   = j."ProductTypeId"
        LEFT JOIN "BuildCosts" bc ON bc."TypeId" = j."ProductTypeId"
        LEFT JOIN "ContractPrices" cp ON cp."TypeId" = j."ProductTypeId"
        LEFT JOIN "PriceOverrides" po ON po."TypeId" = j."ProductTypeId"
        WHERE j."OwnerId"  = @ownerId AND j."OwnerType" = @ownerType
          AND j."Status" NOT IN ('delivered', 'cancelled', 'failed', 'reverted')
        """;

    // Sum of all wallet divisions.
    // Characters have one row (Division=0); corps have up to 7 (Divisions 1-7).
    private const string WalletBalanceSql = """
        SELECT COALESCE(SUM(CAST("Balance" AS DOUBLE PRECISION)), 0.0)
        FROM "EsiWalletBalances"
        WHERE "OwnerId" = @ownerId AND "OwnerType" = @ownerType
        """;

    // ⚠️ A character's order list from ESI also holds the corporation orders that character
    // placed (is_corporation). They belong to the corporation, which counts them from its own
    // list: counted on the character too, every corp order was in Net Worth twice, and
    // "Personal" (characters + personal corporations) showed sell orders and escrow doubled.
    //
    // ⚠️ Named …Sql and joined with a single $: tools/PgSqlCheck expands such constants, so the two
    // statements below are checked against PostgreSQL whole. The $$ form they were first written
    // in left both unreadable to it and so unchecked.
    private const string NotCorpOrderOnCharacterSql = """
        ("OwnerType" = 'corporation' OR "IsCorporation" IS NOT TRUE)
        """;

    // Active sell order value = remaining quantity × listed price.
    private const string SellOrderValueSql = $"""
        SELECT COALESCE(SUM(CAST("VolumeRemain" AS DOUBLE PRECISION) * CAST("Price" AS DOUBLE PRECISION)), 0.0)
        FROM "EsiMarketOrders"
        WHERE "OwnerId"    = @ownerId AND "OwnerType" = @ownerType
          AND "IsBuyOrder" = FALSE
          AND "IsHistory"  = FALSE
          AND {NotCorpOrderOnCharacterSql}
        """;

    // Buy order escrow = ISK currently locked up in active buy orders.
    private const string BuyOrderEscrowSql = $"""
        SELECT COALESCE(SUM(CAST("Escrow" AS DOUBLE PRECISION)), 0.0)
        FROM "EsiMarketOrders"
        WHERE "OwnerId"    = @ownerId AND "OwnerType" = @ownerType
          AND "IsBuyOrder" = TRUE
          AND "IsHistory"  = FALSE
          AND {NotCorpOrderOnCharacterSql}
        """;

    // Courier contracts issued by this owner that are outstanding or in progress.
    // Collateral is the amount the courier must pay if they fail to deliver.
    private const string ContractCollateralSql = """
        SELECT COALESCE(SUM(CAST("Collateral" AS DOUBLE PRECISION)), 0.0)
        FROM "EsiContracts"
        WHERE "OwnerId"  = @ownerId AND "OwnerType" = @ownerType
          AND "Type"     = 'courier'
          AND "Status"   IN ('outstanding', 'in_progress')
          AND (
              (@ownerType = 'character'   AND "IssuerId"            = @ownerId AND "ForCorporation" = FALSE)
           OR (@ownerType = 'corporation' AND "IssuerCorporationId" = @ownerId)
          )
        """;

    // Item-exchange and auction contracts issued by this owner that are still outstanding.
    // Price = ISK the buyer pays (value of items on offer).
    private const string ContractValueSql = """
        SELECT COALESCE(SUM(CAST("Price" AS DOUBLE PRECISION)), 0.0)
        FROM "EsiContracts"
        WHERE "OwnerId"  = @ownerId AND "OwnerType" = @ownerType
          AND "Type"     IN ('item_exchange', 'auction')
          AND "Status"   = 'outstanding'
          AND (
              (@ownerType = 'character'   AND "IssuerId"            = @ownerId AND "ForCorporation" = FALSE)
           OR (@ownerType = 'corporation' AND "IssuerCorporationId" = @ownerId)
          )
        """;

    // ── History ───────────────────────────────────────────────────────────────

    /// <summary>
    /// One corporation's days, or without one the user's own: characters and personal corporations together. Both dates
    /// (yyyy-MM-dd) are included. The newest day is left out while it is still being written.
    /// </summary>
    public async Task<List<NetWorthDay>> HistoryAsync(int? corporationId, string from, string to, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);

        using var cmd = conn.Command(corporationId is null ? PersonalSql : CorpSql);
        cmd.AddWithValue("@fromDate", from);
        cmd.AddWithValue("@toDate",   to);
        if (corporationId is { } corp) cmd.AddWithValue("@corpId", corp);

        using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<NetWorthDay>();
        while (await reader.ReadAsync(ct))
            rows.Add(new NetWorthDay(
                reader.GetString(0), reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4),
                reader.GetDouble(5), reader.GetDouble(6), reader.GetDouble(7), reader.GetDouble(8),
                reader.FieldCount > 9 ? reader.GetInt32(9) : 1));

        return DropPartialDay(rows);
    }

    /// <summary>
    /// Drops the newest day while it is still being written.
    ///
    /// <para>⚠️ A day's snapshot is not one write. <see cref="RecalculateAsync"/> does one owner at a time as each
    /// owner's poll finishes, so at the midnight flip the current date exists with some owners in it and not others, and
    /// the chart plotted that as a real point. Reading at 00:05, with two of twenty-five owners written, showed net worth
    /// down 20%; by 00:07 it was whole again and the drop had never happened.</para>
    ///
    /// <para>Recognised by owner count rather than by clock: comparing against the previous day needs no assumption about
    /// how long the write takes or when it starts, and a day that is genuinely smaller (an owner removed) settles on the
    /// next day's read rather than being hidden forever.</para>
    /// </summary>
    private static List<NetWorthDay> DropPartialDay(List<NetWorthDay> rows) =>
        rows.Count >= 2 && rows[^1].Owners < rows[^2].Owners ? rows[..^1] : rows;

    private const string PersonalSql = """
        SELECT n."Date",
               ROUND(CAST(SUM(n."AssetValue") AS NUMERIC),         2),
               ROUND(CAST(SUM(n."IndustryJobValue") AS NUMERIC),   2),
               ROUND(CAST(SUM(n."WalletBalance") AS NUMERIC),       2),
               ROUND(CAST(SUM(n."SellOrderValue") AS NUMERIC),      2),
               ROUND(CAST(SUM(n."BuyOrderEscrow") AS NUMERIC),      2),
               ROUND(CAST(SUM(n."ContractCollateral") AS NUMERIC),  2),
               ROUND(CAST(SUM(n."ContractValue") AS NUMERIC),        2),
               ROUND(CAST(SUM(n."Total") AS NUMERIC),               2),
               COUNT(*)
        FROM "NetWorthSnapshots" n
        WHERE n."Date" >= @fromDate AND n."Date" <= @toDate
          AND NOT (
              n."OwnerType" = 'corporation'
              AND n."OwnerId" IN (
                  SELECT CAST("Id" AS BIGINT) FROM "Corporations" WHERE "IsPersonal" = FALSE
              )
          )
        GROUP BY n."Date"
        ORDER BY n."Date"
        """;

    private const string CorpSql = """
        SELECT "Date",
               ROUND(CAST("AssetValue" AS NUMERIC),         2),
               ROUND(CAST("IndustryJobValue" AS NUMERIC),   2),
               ROUND(CAST("WalletBalance" AS NUMERIC),       2),
               ROUND(CAST("SellOrderValue" AS NUMERIC),      2),
               ROUND(CAST("BuyOrderEscrow" AS NUMERIC),      2),
               ROUND(CAST("ContractCollateral" AS NUMERIC),  2),
               ROUND(CAST("ContractValue" AS NUMERIC),        2),
               ROUND(CAST("Total" AS NUMERIC),               2)
        FROM "NetWorthSnapshots"
        WHERE "OwnerId" = @corpId AND "OwnerType" = 'corporation'
          AND "Date" >= @fromDate AND "Date" <= @toDate
        ORDER BY "Date"
        """;
}
