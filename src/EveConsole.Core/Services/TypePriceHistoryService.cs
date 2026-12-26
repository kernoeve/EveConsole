using System.Globalization;
using EveConsole.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What one of an item was worth on a day; null where there was no such value.</summary>
public sealed class TypeDayValues
{
    /// <summary>yyyy-MM-dd.</summary>
    public string  Date            { get; set; } = "";
    public double? MarketValue     { get; set; }
    public double? BuildCost       { get; set; }
    public double? ContractPrice   { get; set; }
    public double? ReprocessValue  { get; set; }
    public double? AcquisitionCost { get; set; }
}

// Records a daily point-in-time snapshot of each type's market value, build cost, contract price
// and reprocessing value. Like NetWorthService, the current UTC day's rows are recomputed/overwritten each time
// prices refresh; once the day rolls over, prior days are left untouched (a frozen history).
//
// Market value uses the configured asset-value market config (Settings → Market) and its price
// type. Build cost and contract price are config-independent per-type values; the reprocessing
// value is what ReprocessingValueService last worked out, which runs just before this. A row is
// written for every type that has any of the four on the day (union of the four source tables).
public class TypePriceHistoryService(IDbContextFactory<AppDbContext> dbFactory, ReprocessingYields yields, AppErrorLogger errorLogger)
{
    /// <summary>An item's values on every day kept, the oldest first.</summary>
    public async Task<List<TypeDayValues>> DailyAsync(int typeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Database.SqlQuery<TypeDayValues>(
            $"""
            SELECT "Date", "MarketValue", "BuildCost", "ContractPrice", "ReprocessValue", "AcquisitionCost"
            FROM "TypePriceSnapshots"
            WHERE "TypeId" = {typeId}
            ORDER BY "Date"
            """).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task RecalculateAsync(CancellationToken ct = default)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);

            // Today's acquisition costs first, so the snapshot below records them. Their own
            // failure is logged and the snapshot goes ahead with whatever the table last held: the
            // market, build, contract and reprocessing history should not stop for it.
            try { await AcquisitionCosts.RecalculateAsync(db, await yields.LoadAsync(ct), ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errorLogger.Log("TypePriceHistoryService", "Acquisition costs", ex); }

            var settings = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);
            int? configId = settings?.AssetValueConfigId;

            // Map the configured price type to the corresponding MarketItemPrices column.
            var marketCol = (settings?.AssetValuePriceType) switch
            {
                "Buy"  => "mp.\"BuyPrice\"",
                "Sell" => "mp.\"SellPrice\"",
                _      => "mp.\"Midpoint\"",
            };

            var today = AppClock.UtcDateTime.ToString("yyyy-MM-dd");

            // ⚠️ Passed as a DateTimeOffset, not as text. ComputedAt is a timestamptz on a
            // server, and PostgreSQL will not implicitly read text into one inside INSERT ...
            // SELECT: "column ComputedAt is of type timestamp with time zone but expression is of
            // type text". It went unnoticed because SQLite keeps dates as TEXT, so a hand-built
            // string was indistinguishable from the real thing there.
            //
            // Date stays a string: that column really is text in both engines, holding a day.
            var now   = AppClock.UtcNow;

            // ⚠️ ON CONFLICT rather than INSERT OR REPLACE, which is SQLite's alone. Both
            // engines have understood this form since SQLite 3.24, and it says what the older
            // spelling only implied: a replace DELETES the row and inserts a new one, so any
            // column not listed silently reverts to its default. Here every column is listed, so
            // the two agree — but the upsert states that rather than relying on it.
            //
            // One statement upserts the whole current-day slice. Prices of 0 (and absent
            // rows) become NULL. The contract expression is ContractPricing.EffectivePriceSql, so
            // the contract price check in Settings → Market applies here as everywhere else.
            var sql = $"""
                INSERT INTO "TypePriceSnapshots"
                    ("TypeId", "Date", "MarketValue", "BuildCost", "ContractPrice", "ReprocessValue",
                     "AcquisitionCost", "ComputedAt")
                SELECT ids."TypeId", @today,
                       NULLIF({marketCol}, 0),
                       NULLIF(CAST(bc."TotalCost" AS DOUBLE PRECISION), 0),
                       {ContractPricing.EffectivePriceSql},
                       NULLIF(CAST(rv."Value" AS DOUBLE PRECISION), 0),
                       NULLIF(CAST(ac."UnitCost" AS DOUBLE PRECISION), 0),
                       @now
                FROM (
                    SELECT "TypeId" FROM "MarketItemPrices" WHERE "ConfigId" = @cfg
                    UNION SELECT "TypeId" FROM "BuildCosts"
                    UNION SELECT "TypeId" FROM "ContractPrices"
                    UNION SELECT "TypeId" FROM "ReprocessingValues"
                    UNION SELECT "TypeId" FROM "AcquisitionCosts"
                ) ids
                LEFT JOIN "MarketItemPrices"       mp ON mp."ConfigId" = @cfg AND mp."TypeId" = ids."TypeId"
                LEFT JOIN "BuildCosts"             bc ON bc."TypeId"   = ids."TypeId"
                LEFT JOIN "ContractPrices"         cp ON cp."TypeId"   = ids."TypeId"
                LEFT JOIN "MarketDefaultSettings" mds ON mds."Id"     = 1
                LEFT JOIN "AcquisitionCosts"       ac ON ac."TypeId"   = ids."TypeId"
                LEFT JOIN "ReprocessingValues" rv ON rv."TypeId"   = ids."TypeId"
                ON CONFLICT ("TypeId", "Date") DO UPDATE SET
                    "MarketValue"     = excluded."MarketValue",
                    "BuildCost"       = excluded."BuildCost",
                    "ContractPrice"   = excluded."ContractPrice",
                    "ReprocessValue"  = excluded."ReprocessValue",
                    "AcquisitionCost" = excluded."AcquisitionCost",
                    "ComputedAt"      = excluded."ComputedAt"
                """;

            await db.Database.ExecuteSqlRawAsync(sql, // NOSONAR - only a column picked from a fixed switch and the shared ContractPricing SQL constant are interpolated
            [
                AppDb.Param("@today", today),
                AppDb.Param("@now",   now),
                AppDb.Param("@cfg",   (object?)configId ?? DBNull.Value),
            ], ct);

            await CopyRunsAsync(db, today, now, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log("TypePriceHistoryService", "Recalculate", ex);
        }
    }

    /// <summary>
    /// A blueprint copy's day, per RUN: its build cost is what inventing a run costs, its contract
    /// price what a run costs on contract. See <see cref="ProductionCalculatorService.CopyRunPricesAsync"/>.
    ///
    /// <para>⚠️ Written over the statement above. A copy has no build cost in BuildCosts — that
    /// table is for things built, and its readers value assets and fill market gaps from it — and
    /// ContractPrices holds a whole copy's price, so a T2 copy's chart showed no build line and a
    /// contract line that was however many runs the copies on offer carried.</para>
    /// </summary>
    private async Task CopyRunsAsync(AppDbContext db, string today, DateTimeOffset now, CancellationToken ct)
    {
        var copies = await new ProductionCalculatorService(dbFactory).CopyRunPricesAsync(ct: ct);

        const int Chunk = 300;   // three parameters a row, well inside either engine's limit
        foreach (var chunk in copies.Chunk(Chunk))
        {
            var values = new List<string>();
            var ps     = new List<object> { AppDb.Param("@today", today), AppDb.Param("@now", now) };
            for (var i = 0; i < chunk.Length; i++)
            {
                var (typeId, (build, contract)) = (chunk[i].Key, chunk[i].Value);
                values.Add($"(@t{i}, @today, NULL, @b{i}, @c{i}, NULL, @now)");
                ps.Add(AppDb.Param($"@t{i}", typeId));
                ps.Add(AppDb.Param($"@b{i}", build    is > 0m ? (double)build.Value    : DBNull.Value));
                ps.Add(AppDb.Param($"@c{i}", contract is > 0m ? (double)contract.Value : DBNull.Value));
            }

            var sql = $"""
                INSERT INTO "TypePriceSnapshots"
                    ("TypeId", "Date", "MarketValue", "BuildCost", "ContractPrice", "ReprocessValue", "ComputedAt")
                VALUES {string.Join(", ", values)}
                ON CONFLICT ("TypeId", "Date") DO UPDATE SET
                    "BuildCost"     = excluded."BuildCost",
                    "ContractPrice" = excluded."ContractPrice",
                    "ComputedAt"    = excluded."ComputedAt"
                """;
            await db.Database.ExecuteSqlRawAsync(sql, ps, ct); // NOSONAR - only @t0, @b0... placeholder names are interpolated; every value is a parameter
        }
    }

    /// <summary>
    /// The value that stood on a given day, from a type's snapshots.
    ///
    /// <para>Snapshots exist only for days the app was running, so any lookup by date has to cope
    /// with the day simply not being there. The order is: that exact day, else <b>the next day that
    /// has one</b>, else the most recent day before.</para>
    ///
    /// <para>Looking forward first is what makes a new database usable. Every snapshot it holds is
    /// dated from the day the app was installed, so a sale from last month has nothing before it —
    /// only after. Carrying backwards alone returned nothing, and the caller then fell back to
    /// market value, quietly reporting a market price where a build cost belonged. The same gap
    /// opens for an established install whenever the app is closed for a few days.</para>
    ///
    /// <para>Falling back to the last day before covers the other end: a sale later than every
    /// snapshot, which happens between a sale landing and that night's snapshot being written.</para>
    /// </summary>
    /// <param name="ascending">The type's snapshots that actually carry a value, oldest first.
    /// Rows with none must be filtered out by the caller — a day whose build cost was never
    /// computed is a day with no answer, not an answer of zero.</param>
    public static double? ValueAsOf(IReadOnlyList<(string Date, double Value)> ascending, string date)
    {
        if (ascending.Count == 0 || date.Length == 0) return null;

        foreach (var row in ascending)
            if (string.CompareOrdinal(row.Date, date) >= 0)
                return row.Value;      // the day itself, or the first one after it

        return ascending[^1].Value;    // nothing on or after: the last day that stood
    }
}
