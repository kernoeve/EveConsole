using System.Globalization;
using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

// ⚠️ EF1002 and EF1003 (SQL built by interpolation or concatenation) are suppressed for this file, for what is
// concatenated: the const fragments below (OrdersFrom, RegionExpr, PlayerOrders, MgTopCte), an int
// region id, TRUE/FALSE from a bool, and SqlDate's date, formatted yyyy-MM-dd
// with the invariant culture. Nothing a user types, or a server sends, reaches these strings.
// Anything added here that concatenates something else does NOT inherit that argument.
#pragma warning disable EF1002, EF1003

/// <summary>Player orders open now, as last read, and what they are worth.</summary>
public sealed class OrderTotals
{
    public long SellCount { get; set; } public double SellIsk { get; set; } public long SellTypes { get; set; }
    public long BuyCount  { get; set; } public double BuyIsk  { get; set; } public long BuyTypes  { get; set; }
}

public sealed class SalesTotals
{
    public double Units { get; set; } public double Isk { get; set; } public long Types { get; set; }
}

public sealed class TypeOrderIsk
{
    // ⚠️ Read as a bool, which is what the column is. It was a long, because on
    // SQLite a boolean IS an integer and 0/1 read back happily; PostgreSQL hands over a
    // real boolean and refuses: "Reading as System.Int64 is not supported for fields
    // having DataTypeName boolean".
    public int TypeId { get; set; } public bool IsBuyOrder { get; set; } public double Isk { get; set; }
}

public sealed class GroupSalesIsk
{
    public int GroupId { get; set; } public string Name { get; set; } = ""; public double Isk { get; set; }
}

public sealed class DaySalesIsk
{
    /// <summary>yyyy-MM-dd.</summary>
    public string Date { get; set; } = ""; public double Isk { get; set; }
}

/// <summary>The markets of a region, or of all of them, on one page.</summary>
/// <param name="TypeNames">English names of the ten items worth most on each side: the only ones a chart names.</param>
/// <param name="ByGroup">Sales by top-level market group.</param>
public sealed record MarketSummary(OrderTotals Orders, SalesTotals Sales, List<TypeOrderIsk> OrdersByType,
    Dictionary<int, string> TypeNames, List<GroupSalesIsk> ByGroup, List<DaySalesIsk> ByDay);

/// <summary>What is on offer and what has been sold, of an item or a market group.</summary>
/// <param name="Name">English; null when the game's data has none.</param>
public sealed record MarketTotalsRow(int Id, string? Name, double SellUnits, double SellIsk,
    double BuyUnits, double BuyIsk, double SalesUnits, double SalesIsk);

/// <summary>One side of the order book, added up for an item.</summary>
/// <param name="Name">English; null when the game's data has none.</param>
public sealed record TypeOrdersRow(int TypeId, string? Name, double Units, double Isk);

/// <summary>
/// The public order books and the price history, added up by region. Orders map to a region via the
/// order's solar system, or — for player structures (null-sec), where the order has no system id —
/// via the structure's system.
/// </summary>
public sealed class MarketTotalsService(IDbContextFactory<AppDbContext> dbFactory)
{
    // Region derivation: order → system → region, else order → structure → system → region.
    private const string OrdersFrom =
        "FROM \"MarketRawOrders\" o " +
        "LEFT JOIN \"SdeSolarSystems\" ssSys ON ssSys.\"SolarSystemId\" = o.\"SystemId\" " +
        "LEFT JOIN \"EsiStructureNames\" sn   ON sn.\"StructureId\"     = o.\"LocationId\" " +
        "LEFT JOIN \"SdeSolarSystems\" ssStr  ON ssStr.\"SolarSystemId\" = sn.\"SolarSystemId\"";
    private const string RegionExpr = "COALESCE(ssSys.\"RegionId\", ssStr.\"RegionId\")";
    // Exclude NPC market orders: NPC seeded/buy orders use a 365-day duration, while player
    // orders cap at 90 days (no order falls between 91 and 364), so this keeps players only.
    private const string PlayerOrders = "o.\"Duration\" <= 90";

    // Maps every market group to its top-level ancestor (TopId/TopName).
    private const string MgTopCte =
        "WITH RECURSIVE mg_top(\"MarketGroupId\", \"TopId\", \"TopName\") AS (" +
        "SELECT \"MarketGroupId\", \"MarketGroupId\", \"Name\" FROM \"SdeMarketGroups\" WHERE \"ParentGroupId\" IS NULL " +
        "UNION ALL " +
        "SELECT g.\"MarketGroupId\", t.\"TopId\", t.\"TopName\" FROM \"SdeMarketGroups\" g " +
        "JOIN mg_top t ON g.\"ParentGroupId\" = t.\"MarketGroupId\") ";

    /// <summary>The regions there are orders or history of, with their English names.</summary>
    public async Task<List<(int RegionId, string? Name)>> RegionsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ids = await db.Database.SqlQueryRaw<int>(
            $"SELECT DISTINCT {RegionExpr} AS \"Value\" {OrdersFrom} WHERE {RegionExpr} IS NOT NULL " +
            "UNION SELECT DISTINCT \"RegionId\" AS \"Value\" FROM \"MarketTypeHistories\"").ToListAsync(ct).ConfigureAwait(false);
        var names = await db.RegionNamesAsync(ct).ConfigureAwait(false);
        return [.. ids.Select(id => (id, names.GetValueOrDefault(id)))];
    }

    /// <param name="regionId">Null for every region.</param>
    /// <param name="days">How far back sales are counted; null for all there are. Orders are those open now.</param>
    public async Task<MarketSummary> SummaryAsync(int? regionId, int? days, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ordersWhere = OrdersWhere(regionId);
        var salesWhere  = SalesWhere(regionId, days);

        // Every SUM is wrapped: an ungrouped SUM over zero matching rows is NULL, not zero,
        // and these columns map to non-nullable properties. COUNT is left alone — it already
        // returns zero. Before this the whole summary threw on any empty order book, which
        // every new install has until the first market poll lands.
        var orders = (await db.Database.SqlQueryRaw<OrderTotals>(
            "SELECT " +
            "COALESCE(SUM(CASE WHEN o.\"IsBuyOrder\" = FALSE THEN 1 ELSE 0 END), 0)                        AS SellCount, " +
            "COALESCE(SUM(CASE WHEN o.\"IsBuyOrder\" = FALSE THEN o.\"Price\" * o.\"VolumeRemain\" ELSE 0 END), 0) AS SellIsk, " +
            "COUNT(DISTINCT CASE WHEN o.\"IsBuyOrder\" = FALSE THEN o.\"TypeId\" END)                          AS SellTypes, " +
            "COALESCE(SUM(CASE WHEN o.\"IsBuyOrder\" = TRUE THEN 1 ELSE 0 END), 0)                        AS BuyCount, " +
            "COALESCE(SUM(CASE WHEN o.\"IsBuyOrder\" = TRUE THEN o.\"Price\" * o.\"VolumeRemain\" ELSE 0 END), 0) AS BuyIsk, " +
            "COUNT(DISTINCT CASE WHEN o.\"IsBuyOrder\" = TRUE THEN o.\"TypeId\" END)                          AS BuyTypes " +
            OrdersFrom + " " + ordersWhere).ToListAsync(ct).ConfigureAwait(false)).FirstOrDefault() ?? new OrderTotals();

        var sales = (await db.Database.SqlQueryRaw<SalesTotals>(
            "SELECT COALESCE(SUM(h.\"Volume\"), 0) AS \"Units\", COALESCE(SUM(h.\"Volume\" * h.\"Average\"), 0) AS Isk, " +
            "COUNT(DISTINCT CASE WHEN h.\"Volume\" > 0 THEN h.\"TypeId\" END) AS Types " +
            "FROM \"MarketTypeHistories\" h " + salesWhere).ToListAsync(ct).ConfigureAwait(false)).FirstOrDefault() ?? new SalesTotals();

        // From the same order book as the totals above, so the slices of a chart sum to them.
        var byType = await db.Database.SqlQueryRaw<TypeOrderIsk>(
            "SELECT o.\"TypeId\" AS \"TypeId\", o.\"IsBuyOrder\" AS \"IsBuyOrder\", SUM(o.\"Price\" * o.\"VolumeRemain\") AS Isk " +
            OrdersFrom + " " + ordersWhere + " GROUP BY o.\"TypeId\", o.\"IsBuyOrder\"").ToListAsync(ct).ConfigureAwait(false);
        var names = await db.TypeNamesAsync(byType.GroupBy(x => x.IsBuyOrder)
            .SelectMany(side => side.OrderByDescending(x => x.Isk).Take(10)).Select(x => x.TypeId), ct).ConfigureAwait(false);

        var byGroup = await db.Database.SqlQueryRaw<GroupSalesIsk>(
            MgTopCte +
            "SELECT mt.\"TopId\" AS \"GroupId\", mt.\"TopName\" AS \"Name\", SUM(h.\"Volume\" * h.\"Average\") AS Isk " +
            HistoryByGroupFrom + salesWhere + "GROUP BY mt.\"TopId\", mt.\"TopName\"").ToListAsync(ct).ConfigureAwait(false);

        var byDay = await db.Database.SqlQueryRaw<DaySalesIsk>(
            "SELECT h.\"Date\" AS \"Date\", SUM(h.\"Volume\" * h.\"Average\") AS Isk FROM \"MarketTypeHistories\" h " +
            salesWhere + "GROUP BY h.\"Date\" ORDER BY h.\"Date\"").ToListAsync(ct).ConfigureAwait(false);

        return new MarketSummary(orders, sales, byType, names, byGroup, byDay);
    }

    /// <summary>One row for each top-level market group, the most sold first.</summary>
    public async Task<List<MarketTotalsRow>> ByGroupAsync(int? regionId, int? days, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var orders = await db.Database.SqlQueryRaw<GroupOrderAgg>(
            MgTopCte +
            "SELECT mt.\"TopId\" AS \"GroupId\", mt.\"TopName\" AS GroupName, " +
            "SUM(CASE WHEN o.\"IsBuyOrder\" = FALSE THEN o.\"VolumeRemain\" ELSE 0 END)           AS SellUnits, " +
            "SUM(CASE WHEN o.\"IsBuyOrder\" = FALSE THEN o.\"Price\" * o.\"VolumeRemain\" ELSE 0 END) AS SellIsk, " +
            "SUM(CASE WHEN o.\"IsBuyOrder\" = TRUE THEN o.\"VolumeRemain\" ELSE 0 END)           AS BuyUnits, " +
            "SUM(CASE WHEN o.\"IsBuyOrder\" = TRUE THEN o.\"Price\" * o.\"VolumeRemain\" ELSE 0 END) AS BuyIsk " +
            OrdersFrom + " " +
            "JOIN \"SdeTypes\" ty ON ty.\"TypeId\" = o.\"TypeId\" " +
            "JOIN mg_top mt ON mt.\"MarketGroupId\" = ty.\"MarketGroupId\" " +
            OrdersWhere(regionId) + " GROUP BY mt.\"TopId\", mt.\"TopName\"").ToListAsync(ct).ConfigureAwait(false);
        var sales = await db.Database.SqlQueryRaw<GroupSalesAgg>(
            MgTopCte +
            "SELECT mt.\"TopId\" AS \"GroupId\", mt.\"TopName\" AS GroupName, " +
            "SUM(h.\"Volume\") AS \"Units\", SUM(h.\"Volume\" * h.\"Average\") AS Isk " +
            HistoryByGroupFrom + SalesWhere(regionId, days) + "GROUP BY mt.\"TopId\", mt.\"TopName\"").ToListAsync(ct).ConfigureAwait(false);

        var names = new Dictionary<int, string>();
        foreach (var o in orders) names[o.GroupId] = o.GroupName;
        foreach (var s in sales)  names.TryAdd(s.GroupId, s.GroupName);
        var oByG = orders.ToDictionary(o => o.GroupId);
        var sByG = sales.ToDictionary(s => s.GroupId);

        return [.. names.Select(g =>
        {
            oByG.TryGetValue(g.Key, out var o); sByG.TryGetValue(g.Key, out var s);
            return new MarketTotalsRow(g.Key, g.Value, o?.SellUnits ?? 0, o?.SellIsk ?? 0, o?.BuyUnits ?? 0, o?.BuyIsk ?? 0,
                s?.Units ?? 0, s?.Isk ?? 0);
        }).OrderByDescending(g => g.SalesIsk)];
    }

    /// <summary>One row for each item with orders or sales, the most sold first.</summary>
    public async Task<List<MarketTotalsRow>> ByTypeAsync(int? regionId, int? days, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var orders = await db.Database.SqlQueryRaw<TypeOrderAgg>(
            $"""
            SELECT o."TypeId" AS "TypeId",
                   SUM(CASE WHEN o."IsBuyOrder" = FALSE THEN o."VolumeRemain" ELSE 0 END)           AS SellUnits,
                   SUM(CASE WHEN o."IsBuyOrder" = FALSE THEN o."Price" * o."VolumeRemain" ELSE 0 END) AS SellIsk,
                   SUM(CASE WHEN o."IsBuyOrder" = TRUE THEN o."VolumeRemain" ELSE 0 END)           AS BuyUnits,
                   SUM(CASE WHEN o."IsBuyOrder" = TRUE THEN o."Price" * o."VolumeRemain" ELSE 0 END) AS BuyIsk
            {OrdersFrom}
            {OrdersWhere(regionId)}
            GROUP BY o."TypeId"
            """).ToListAsync(ct).ConfigureAwait(false);
        var sales = await db.Database.SqlQueryRaw<TypeSalesAgg>(
            "SELECT h.\"TypeId\" AS \"TypeId\", SUM(h.\"Volume\") AS \"Units\", SUM(h.\"Volume\" * h.\"Average\") AS Isk " +
            "FROM \"MarketTypeHistories\" h " + SalesWhere(regionId, days) + "GROUP BY h.\"TypeId\"").ToListAsync(ct).ConfigureAwait(false);

        var typeIds = orders.Select(o => o.TypeId).Concat(sales.Select(s => s.TypeId)).Distinct().ToList();
        var names   = await db.TypeNamesAsync(typeIds, ct).ConfigureAwait(false);
        var oByT = orders.ToDictionary(o => o.TypeId);
        var sByT = sales.ToDictionary(s => s.TypeId);

        return [.. typeIds.Select(id =>
        {
            oByT.TryGetValue(id, out var o); sByT.TryGetValue(id, out var s);
            return new MarketTotalsRow(id, names.GetValueOrDefault(id), o?.SellUnits ?? 0, o?.SellIsk ?? 0, o?.BuyUnits ?? 0, o?.BuyIsk ?? 0,
                s?.Units ?? 0, s?.Isk ?? 0);
        }).OrderByDescending(t => t.SalesIsk)];
    }

    /// <summary>The orders to buy, or those to sell, added up by item, the most ISK first.</summary>
    public async Task<List<TypeOrdersRow>> OrdersByTypeAsync(int? regionId, bool buy, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.Database.SqlQueryRaw<TypeUnitIskAgg>(
            "SELECT o.\"TypeId\" AS \"TypeId\", SUM(o.\"VolumeRemain\") AS \"Units\", " +
            "SUM(o.\"Price\" * o.\"VolumeRemain\") AS Isk " +
            // ⚠️ Quoted, and TRUE rather than 1: PostgreSQL folds an unquoted identifier to lower case, and
            // there a boolean cannot be compared to an integer at all.
            OrdersFrom + " " + OrdersWhere(regionId) + " AND o.\"IsBuyOrder\" = " + (buy ? "TRUE" : "FALSE") +
            " GROUP BY o.\"TypeId\"").ToListAsync(ct).ConfigureAwait(false);
        var names = await db.TypeNamesAsync(rows.Select(x => x.TypeId), ct).ConfigureAwait(false);
        return [.. rows.Select(x => new TypeOrdersRow(x.TypeId, names.GetValueOrDefault(x.TypeId), x.Units, x.Isk))
            .OrderByDescending(x => x.Isk)];
    }

    // ── The parts of the queries ────────────────────────────────────────────

    // History by top-level market group, after MgTopCte.
    private const string HistoryByGroupFrom =
        "FROM \"MarketTypeHistories\" h " +
        "JOIN \"SdeTypes\" ty ON ty.\"TypeId\" = h.\"TypeId\" " +
        "JOIN mg_top mt ON mt.\"MarketGroupId\" = ty.\"MarketGroupId\" ";

    private static string OrdersWhere(int? regionId) => regionId is int r
        ? $"WHERE {PlayerOrders} AND {RegionExpr} = {r}"
        : $"WHERE {PlayerOrders} AND {RegionExpr} IS NOT NULL";

    private static string SalesWhere(int? regionId, int? days)
    {
        var conditions = new List<string>();
        if (regionId is int r) conditions.Add($"h.\"RegionId\" = {r}");
        if (days is int d)     conditions.Add($"h.\"Date\" >= '{SqlDate(AppClock.UtcDateTime.AddDays(-d))}'");
        return conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) + " " : "";
    }

    // ⚠️ Invariant culture: this goes into raw SQL as a literal, and a culture-formatted date is
    // how the Overview's killmail panel broke on Linux — see CorpActivityService.SqlCutoffLiteral.
    // Date-only here, so no AM/PM to catch it, but the same class of fault and the same cost.
    private static string SqlDate(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed class TypeUnitIskAgg
    {
        public int TypeId { get; set; } public double Units { get; set; } public double Isk { get; set; }
    }
    private sealed class GroupOrderAgg
    {
        public int GroupId { get; set; } public string GroupName { get; set; } = "";
        public double SellUnits { get; set; } public double SellIsk { get; set; }
        public double BuyUnits  { get; set; } public double BuyIsk  { get; set; }
    }
    private sealed class GroupSalesAgg
    {
        public int GroupId { get; set; } public string GroupName { get; set; } = "";
        public double Units { get; set; } public double Isk { get; set; }
    }
    private sealed class TypeOrderAgg
    {
        public int TypeId { get; set; }
        public double SellUnits { get; set; } public double SellIsk { get; set; }
        public double BuyUnits  { get; set; } public double BuyIsk  { get; set; }
    }
    private sealed class TypeSalesAgg
    {
        public int TypeId { get; set; } public double Units { get; set; } public double Isk { get; set; }
    }
}
