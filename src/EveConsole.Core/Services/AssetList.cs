using System.Data.Common;
using System.Globalization;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;

namespace EveConsole.Services;

/// <summary>Which assets, and in what order.</summary>
/// <param name="PersonalOnly">Only the user's own characters' and the corporations' marked personal.</param>
/// <param name="Filters">Within that: a row must pass every one.</param>
public sealed record AssetQuery(bool PersonalOnly, IReadOnlyList<ColumnFilter> Filters, string? SortColumn = null, bool Descending = false);

/// <summary>What the totals are of.</summary>
public enum AssetTotals { Location, System, Region }

/// <summary>A stack with every column as shown, and the values it is grouped and added up by.</summary>
public sealed record AssetRow(
    Dictionary<string, string> Shown, long ItemId, long OwnerId, string OwnerType, long RootId, long SystemId,
    string Flag, double Quantity, double Value, double Volume);

/// <summary>A stack of one type, as the query gives it: names in English, markers not yet in words.</summary>
public sealed record AssetOfType(
    string Location, long LocationId, bool IsStation, string Owner, long OwnerId, string OwnerType, string Container, string Flag,
    long Quantity, string System, int SystemId, string Region, int RegionId, double? Security, double Value);

/// <summary>One item from the asset table, as a walk up through its containers needs it.</summary>
public sealed record AssetNode(long ItemId, int TypeId, long LocationId, string Flag);

/// <summary>What a walk up through the containers needs: every asset, their types' English names, and the names corporations gave their hangar divisions.</summary>
public sealed record AssetContainers(
    Dictionary<(long ItemId, long OwnerId), AssetNode> Assets, Dictionary<int, string> TypeNames, Dictionary<(long Corp, string Flag), string> Divisions);

/// <summary>When the asset lists were current, by ESI's own time, and how many rows were written since by what happened in the game.</summary>
public sealed record AssetsAsOf(DateTimeOffset Oldest, DateTimeOffset Newest, long WrittenSince);

/// <summary>Every asset of every owner, named, placed and valued.</summary>
public sealed class AssetList
{
    private static async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        var conn = AppDb.Connect();
        try { await conn.OpenAsync(ct).ConfigureAwait(false); }
        catch { await conn.DisposeAsync().ConfigureAwait(false); throw; }
        return conn;
    }

    /// <summary>One page, as shown.</summary>
    public async Task<TablePage> PageAsync(AssetQuery query, int offset, int limit, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        int total;
        using (var count = conn.Command($"{QueryPrefix} SELECT COUNT(*) FROM Base {Where(query)}"))
        {
            AddValues(count, query);
            total = Convert.ToInt32(await count.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0);
        }
        var (columns, rows) = await RowsAsync(conn, $"{QueryPrefix} SELECT * FROM Base {Where(query)} {Order(query)} LIMIT {limit} OFFSET {offset}", query, ct).ConfigureAwait(false);
        return new TablePage(columns, rows, total);
    }

    /// <summary>Item counts, volume and value by place, the most valuable first.</summary>
    public async Task<(List<string> Columns, List<Dictionary<string, string>> Rows)> TotalsAsync(AssetQuery query, AssetTotals by, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        var where = Where(query);
        var sql = by switch
        {
            AssetTotals.Location => LocationAggSql(where),
            AssetTotals.System   => SystemAggSql(where),
            _                    => RegionAggSql(where),
        };
        return await RowsAsync(conn, QueryPrefix + sql, query, ct).ConfigureAwait(false);
    }

    private static async Task<(List<string> Columns, List<Dictionary<string, string>> Rows)> RowsAsync(
        DbConnection conn, string sql, AssetQuery query, CancellationToken ct)
    {
        using var cmd = conn.Command(sql);
        AddValues(cmd, query);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var rows = new List<Dictionary<string, string>>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) rows.Add(Shown(reader, columns));
        return (columns, rows);
    }

    private static Dictionary<string, string> Shown(DbDataReader reader, List<string> columns)
    {
        var row = new Dictionary<string, string>(columns.Count);
        for (var i = 0; i < columns.Count; i++)
            row[columns[i]] = reader.IsDBNull(i) ? "" : AssetText.FormatValue(columns[i], reader.GetValue(i));
        AssetText.ShowNames(row);
        return row;
    }

    /// <summary>Every matching row.</summary>
    public async Task<(List<string> Columns, List<AssetRow> Rows)> AllAsync(AssetQuery query, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.Command($"{QueryPrefix} SELECT * FROM Base {Where(query)} {Order(query)}");
        AddValues(cmd, query);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var at = columns.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i);

        long   Long(string c)   => at.TryGetValue(c, out var i) && !reader.IsDBNull(i) ? Convert.ToInt64(reader.GetValue(i), CultureInfo.InvariantCulture) : 0;
        string Text(string c)   => at.TryGetValue(c, out var i) && !reader.IsDBNull(i) ? Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "" : "";
        double Number(string c) => at.TryGetValue(c, out var i) && !reader.IsDBNull(i) ? RawNumber(reader.GetValue(i)) : 0;

        var rows = new List<AssetRow>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            rows.Add(new AssetRow(Shown(reader, columns),
                Long("Item Id"), Long("Owner Id"), Text("Owner Type"), Long("Root Location Id"), Long("Solar System Id"),
                Text("Flag"), Number("Quantity"), Number("Value"), Number("Total Volume")));
        return (columns, rows);
    }

    /// <summary>
    /// Every stack of one type. Read in one go, synchronously, on whatever thread asks: it is one type, a few hundred
    /// stacks at the very most (Tritanium across every owner is under three hundred), and takes tens of milliseconds on a server.
    /// </summary>
    public List<AssetOfType> OfType(int typeId, bool personalOnly, CancellationToken ct = default)
    {
        using var conn = AppDb.Connect();
        conn.Open();
        using var cmd = conn.Command($"""
            {QueryPrefix}
            SELECT "Location Name", "Root Location Id", "Is Station",
                   "Owner Name", "Owner Id", "Owner Type",
                   "Container", "Flag", "Quantity",
                   "Solar System", "Solar System Id", "Region Name", "Security", "Value",
                   "Region Id"
            FROM Base
            WHERE "Type Id" = @t{(personalOnly ? " AND " + PersonalScopeClause : "")}
            """);
        cmd.AddWithValue("@t", typeId);

        var rows = new List<AssetOfType>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            rows.Add(new AssetOfType(
                Str(0), Long(1), Long(2) == 1, Str(3), Long(4), Str(5), Str(6), Str(7), Long(8), Str(9), (int)Long(10), Str(11), (int)Long(14),
                r.IsDBNull(12) ? null : Convert.ToDouble(r.GetValue(12), CultureInfo.InvariantCulture),
                r.IsDBNull(13) ? 0    : Convert.ToDouble(r.GetValue(13), CultureInfo.InvariantCulture)));
        }
        return rows;

        string Str(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";

        // ⚠️ Convert, not GetInt64: the same column is an integer on one engine and a boolean or
        // a numeric on the other, and the industry-job branches of Base select literals.
        long Long(int i) => r.IsDBNull(i) ? 0 : Convert.ToInt64(r.GetValue(i), CultureInfo.InvariantCulture);
    }

    public async Task<AssetContainers> ContainersAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        var assets = new Dictionary<(long ItemId, long OwnerId), AssetNode>();
        using (var cmd = conn.Command("""SELECT "ItemId", "OwnerId", "TypeId", "LocationId", "LocationFlag" FROM "EsiAssets" """))
        using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                assets[(r.GetInt64(0), r.GetInt64(1))] = new AssetNode(r.GetInt64(0), r.GetInt32(2), r.GetInt64(3), r.IsDBNull(4) ? "" : r.GetString(4));

        var divisions = new Dictionary<(long Corp, string Flag), string>();
        using (var cmd = conn.Command("""SELECT "CorporationId", "Division", "Name" FROM "EsiCorpDivisions" WHERE "DivisionType" = 'hangar'"""))
        using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                if (!r.IsDBNull(2) && r.GetString(2).Length > 0)
                    divisions[(r.GetInt64(0), "CorpSAG" + Convert.ToInt32(r.GetValue(1), CultureInfo.InvariantCulture))] = r.GetString(2);

        var names = new Dictionary<int, string>();
        using (var cmd = conn.Command("""SELECT "TypeId", "Name" FROM "SdeTypes" WHERE "TypeId" IN (SELECT DISTINCT "TypeId" FROM "EsiAssets")"""))
        using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                names[r.GetInt32(0)] = r.GetString(1);
        return new AssetContainers(assets, names, divisions);
    }

    /// <summary>Null before any poll has recorded when its copy was current.</summary>
    public async Task<AssetsAsOf?> AsOfAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        DateTimeOffset? oldest = null, newest = null;
        using (var cmd = conn.Command("""SELECT "AsOf" FROM "AssetSnapshots" WHERE "Kind" = 'assets'"""))
        using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (r.IsDBNull(0)) continue;
                // ⚠️ TEXT on SQLite, a timestamp on PostgreSQL; read in memory either way.
                var at = r.GetValue(0) switch
                {
                    DateTimeOffset o => o,
                    DateTime d       => new DateTimeOffset(DateTime.SpecifyKind(d, d.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : d.Kind)),
                    var v            => DateTimeOffset.Parse(Convert.ToString(v, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
                };
                if (oldest is null || at < oldest) oldest = at;
                if (newest is null || at > newest) newest = at;
            }
        if (oldest is null || newest is null) return null;

        using var written = conn.Command("""SELECT COUNT(*) FROM "EsiAssets" WHERE "Pending" IS NOT NULL""");
        return new AssetsAsOf(oldest.Value, newest.Value, Convert.ToInt64(await written.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0));
    }

    /// <summary>A number as the reader gives it: double, decimal (Build Cost), or text on SQLite.</summary>
    private static double RawNumber(object value) => value switch
    {
        double d  => d,
        decimal m => (double)m,
        string s  => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : 0,
        _         => Convert.ToDouble(value, CultureInfo.InvariantCulture),
    };

    // ── Scope, filters and order ─────────────────────────────────────────────────

    /// <summary>
    /// "Characters and personal corps" as a condition over the Base columns — the user's own
    /// characters, and the corporations marked personal. Shared with the Item Browser's Assets tab,
    /// which filters the same rows to one type.
    ///
    /// <para>⚠️ IsPersonal stands on its own: INTEGER on SQLite, BOOLEAN on PostgreSQL, and "= 1"
    /// fails on the latter.</para>
    /// </summary>
    private const string PersonalScopeClause =
        """("Owner Type" = 'character' OR ("Owner Type" = 'corporation' AND "Owner Id" IN (SELECT "Id" FROM "Corporations" WHERE "IsPersonal")))""";

    /// <summary>
    /// The filterable columns that show an SDE name: its kind, the column its id is in, and when it
    /// is that name at all — a Location Name is a system's only for an item in space, whose place
    /// is the system, and an NPC station's only where Is Station says so.
    /// </summary>
    private static IReadOnlyList<(SdeNameKind Kind, string IdColumn, string? Guard)> ShownNameColumns(string column) => column switch
    {
        "Type Name"     => [(SdeNameKind.Type,        "Type Id",         null)],
        "Group"         => [(SdeNameKind.Group,       "Group Id",        null)],
        "Category"      => [(SdeNameKind.Category,    "Category Id",     null)],
        "Solar System"  => [(SdeNameKind.SolarSystem, "Solar System Id", null)],
        "Region Name"   => [(SdeNameKind.Region,      "Region Id",       null)],
        "Location Name" => [(SdeNameKind.SolarSystem, "Solar System Id",  "\"Root Location Id\" = \"Solar System Id\""),
                            (SdeNameKind.Station,     "Root Location Id", "\"Is Station\" = 1")],
        _               => [],
    };

    /// <summary>
    /// One filter row as SQL. On a column that shows an SDE name, a text match also finds the name
    /// the screen shows: the SQL goes on comparing the English, and the ids whose name in the
    /// interface language matches are added beside it — and excluded as well, for a negated match.
    /// </summary>
    private static string FilterClause(ColumnFilter f, int index)
    {
        var clause = SqlFilter.Clause(f.Column, f.Op, index);

        var matches = new List<string>();
        foreach (var shown in ShownNameColumns(f.Column))
        {
            IReadOnlyList<long> ids =
                  f.Op.UseLike            ? SdeNames.Find(shown.Kind, f.Value)
                : f.Op.Sql is "=" or "!=" ? SdeNames.Map(shown.Kind).Where(kv => kv.Value == f.Value).Select(kv => kv.Key).ToList()
                :                           [];
            if (ids.Count == 0) continue;

            // Integers the app computed, not typed text, so they are written into the SQL as they are.
            var list = string.Join(",", ids.Select(id => id.ToString(CultureInfo.InvariantCulture)));
            matches.Add(shown.Guard is null
                ? $"(\"{shown.IdColumn}\" IN ({list}))"
                : $"({shown.Guard} AND \"{shown.IdColumn}\" IN ({list}))");
        }
        if (matches.Count == 0) return clause;

        return f.Op.Sql is "NOT LIKE" or "!="
            ? $"({clause} AND NOT {string.Join(" AND NOT ", matches)})"
            : $"({clause} OR {string.Join(" OR ", matches)})";
    }

    /// <summary>WHERE scope AND (filter AND filter …): the filters only ever narrow within the scope.</summary>
    private static string Where(AssetQuery query)
    {
        var filters = query.Filters.Count == 0 ? "" : $"({string.Join(" AND ", query.Filters.Select(FilterClause))})";
        var parts = new[] { query.PersonalOnly ? PersonalScopeClause : "", filters }.Where(p => p.Length > 0).ToList();
        return parts.Count == 0 ? "" : $"WHERE {string.Join(" AND ", parts)}";
    }

    /// <summary>The columns only blueprints have. Sorted either way, the rows without one come last: the
    /// engines disagree about where a NULL goes, and thousands of blanks first would hide what was sorted.</summary>
    public static readonly IReadOnlySet<string> BlueprintColumns = new HashSet<string> { "ME", "TE", "Runs" };

    private static string Order(AssetQuery query) => query.SortColumn is not null
        ? $"ORDER BY \"{query.SortColumn}\" {(query.Descending ? "DESC" : "ASC")}{(BlueprintColumns.Contains(query.SortColumn) ? " NULLS LAST" : "")}"
        : "ORDER BY \"Owner Name\", \"Type Name\"";

    private static void AddValues(DbCommand cmd, AssetQuery query)
    {
        for (var i = 0; i < query.Filters.Count; i++)
            cmd.AddWithValue($"@fv{i}", SqlFilter.Value(query.Filters[i].Op, query.Filters[i].Value));
    }

    // ── SQL ───────────────────────────────────────────────────────────────────

    // Three-level CTE — shared by both the detail view and the aggregation queries:
    //   ContainerJoins — 3-hop self-join to build the Container display column.
    //   JobFacilities  — active/paused/ready industry jobs with pre-computed facility names
    //                    and item counts; used for the two UNION ALL branches in Base.
    //   Base — all display-ready columns. Aggregation queries wrap Base with GROUP BY.
    //
    // The Item Browser's Assets tab reads the same Base filtered to one type (OfTypeAsync), so the
    // two tools cannot disagree about where something is or what it is worth.
    private static readonly string QueryPrefix = $$"""
        WITH
        ContainerHops AS (
            SELECT
                a."ItemId", a."OwnerId", a."OwnerType",
                p1."TypeId" AS CP1TypeId,
                p2."TypeId" AS CP2TypeId,
                p3."TypeId" AS CP3TypeId,
                CASE
                    WHEN a."LocationType" != 'item'          THEN 0
                    WHEN a."LocationId" = a."RootLocationId"   THEN 0
                    WHEN p1."LocationId" = a."RootLocationId"  THEN 1
                    WHEN p2."LocationId" = a."RootLocationId"  THEN 2
                    WHEN p3."LocationId" = a."RootLocationId"  THEN 3
                    ELSE 0
                END AS ContainerDepth,
                -- Which hop's flag names the corp hangar division.
                --
                -- A division is not an item, so it owns no hop of its own: it is expressed as the
                -- LocationFlag of whatever sits directly inside the office. Verified against the
                -- data -- Morphite (Unlocked) -> Station Container (CorpSAG3) -> Office
                -- (OfficeFolder) -- so the flag that matters is one hop further out at each
                -- depth, which is why the path used to jump straight from Office to the
                -- container and lose the division between them.
                CASE
                    WHEN a."LocationType" != 'item'          THEN NULL
                    WHEN a."LocationId" = a."RootLocationId"   THEN NULL
                    WHEN p1."LocationId" = a."RootLocationId"  THEN a."LocationFlag"
                    WHEN p2."LocationId" = a."RootLocationId"  THEN p1."LocationFlag"
                    WHEN p3."LocationId" = a."RootLocationId"  THEN p2."LocationFlag"
                    ELSE NULL
                END AS DivFlag
            FROM "EsiAssets" a
            LEFT JOIN "EsiAssets" p1 ON p1."ItemId" = a."LocationId"  AND p1."OwnerId" = a."OwnerId" AND p1."OwnerType" = a."OwnerType"
                                   AND a."LocationType" = 'item' AND a."LocationId" != a."RootLocationId"
            LEFT JOIN "EsiAssets" p2 ON p2."ItemId" = p1."LocationId" AND p2."OwnerId" = a."OwnerId" AND p2."OwnerType" = a."OwnerType"
                                   AND p1."LocationId" != a."RootLocationId"
            LEFT JOIN "EsiAssets" p3 ON p3."ItemId" = p2."LocationId" AND p3."OwnerId" = a."OwnerId" AND p3."OwnerType" = a."OwnerType"
                                   AND p2."LocationId" != a."RootLocationId"
        ),
        -- Second pass only because SQLite cannot reference a computed alias from the same SELECT,
        -- and resolving the division name needs DivFlag to already exist.
        ContainerJoins AS (
            SELECT
                h."ItemId", h."OwnerId", h."OwnerType",
                h.CP1TypeId, h.CP2TypeId, h.CP3TypeId, h.ContainerDepth,
                -- 'CorpSAG_' is one character, so divisions 1-7 match and CorporationGoalDeliveries
                -- (which also sits under the office, but is not a hangar) does not. Falls back to
                -- the number when the corp has not named the division, or when we hold no
                -- divisions for that corp at all -- "Division 6" still beats showing nothing.
                -- That fallback is a marker (AssetText.UnnamedDivisionMarker): the label is put in as rows are read.
                CASE WHEN h.DivFlag LIKE 'CorpSAG_'
                     THEN COALESCE(NULLIF(cd."Name", ''), '{{AssetText.UnnamedDivisionMarker}}' || SUBSTR(h.DivFlag, 8))
                     ELSE NULL
                END AS DivName
            FROM ContainerHops h
            LEFT JOIN "EsiCorpDivisions" cd ON h."OwnerType"     = 'corporation'
                                         AND cd."CorporationId" = h."OwnerId"
                                         AND cd."DivisionType"  = 'hangar'
                                         AND h.DivFlag LIKE 'CorpSAG_'
                                         -- ⚠️ Compared as text, so no cast can fail. This read the digit off the flag and
                                         -- cast it to an integer, guarded by the LIKE above — but PostgreSQL does not promise
                                         -- to evaluate a join condition left to right, so a flag like AutoFit reached the cast
                                         -- with an empty substring: "22P02: invalid input syntax for type integer".
                                         -- Building the flag from the division instead compares text to text and cannot throw,
                                         -- whatever order the planner picks.
                                         AND h.DivFlag = 'CorpSAG' || CAST(cd."Division" AS TEXT)
        ),
        JobFacilities AS (
            SELECT
                j."JobId",
                j."OwnerId",
                j."OwnerType",
                j."FacilityId",
                j."BlueprintTypeId",
                j."ProductTypeId",
                j."ActivityId",
                j."Runs",
                CASE WHEN bl."Runs" IS NULL OR bl."Runs" < 0 THEN 0 ELSE 1 END AS BPIsCopy,
                bl."MaterialEfficiency" AS BPMe,
                bl."TimeEfficiency"     AS BPTe,
                CASE WHEN bl."Runs" >= 0 THEN bl."Runs" END AS BPRuns,
                CASE
                    WHEN j."ActivityId" IN (1, 9, 11) THEN
                        COALESCE((SELECT p2q."Quantity" FROM "SdeBlueprintProducts" p2q
                                  WHERE p2q."TypeId" = j."BlueprintTypeId"
                                    AND p2q."Activity" = CASE j."ActivityId"
                                        WHEN 1  THEN 'manufacturing'
                                        WHEN 9  THEN 'reaction'
                                        WHEN 11 THEN 'reaction'
                                    END
                                    AND (j."ProductTypeId" IS NULL OR p2q."ProductTypeId" = j."ProductTypeId")
                                  LIMIT 1), 1) * j."Runs"
                    WHEN j."ActivityId" IN (5, 8) THEN j."Runs"
                    ELSE NULL
                END AS ItemsProduced,
                COALESCE(NULLIF(sn_f."Name",''), st_f."Name", CAST(j."FacilityId" AS TEXT)) AS FacilityName,
                COALESCE(ss_st_f."Name", ss_sn_f."Name", '')  AS FacilitySolarSystem,
                COALESCE(r_st_f."Name",  r_sn_f."Name",  '')  AS FacilityRegion,
                -- The IDS as well as the names. Everything needed was already joined here and only the
                -- names were taken, so a job row carried system and region text with a zero id.
                -- That is a grouping key: By Location groups on it, and a structure holding both
                -- assets and a running job came out as two rows for the same Location Id, each
                -- with part of the total. The same failure as the Security rounding below.
                COALESCE(ss_st_f."SolarSystemId", ss_sn_f."SolarSystemId", 0) AS FacilitySolarSystemId,
                COALESCE(r_st_f."RegionId",       r_sn_f."RegionId",       0) AS FacilityRegionId,
                CASE WHEN st_f."StationId" IS NOT NULL THEN 1 ELSE 0 END      AS FacilityIsStation,
                CAST(ROUND(CAST(COALESCE(ss_st_f."Security", ss_sn_f."Security", 0.0) AS NUMERIC), 1) AS TEXT) AS FacilitySecurity
            FROM "EsiIndustryJobs" j
            LEFT JOIN "EsiBlueprints"     bl     ON bl."ItemId"      = j."BlueprintId"  AND bl."OwnerId" = j."OwnerId" AND bl."OwnerType" = j."OwnerType"
            LEFT JOIN "SdeStations"       st_f   ON st_f."StationId" = j."FacilityId"
            LEFT JOIN "EsiStructureNames" sn_f   ON sn_f."StructureId" = j."FacilityId"
            LEFT JOIN "SdeSolarSystems"   ss_st_f ON ss_st_f."SolarSystemId" = st_f."SolarSystemId"
            LEFT JOIN "SdeSolarSystems"   ss_sn_f ON ss_sn_f."SolarSystemId" = sn_f."SolarSystemId"
            LEFT JOIN "SdeRegions"        r_st_f ON r_st_f."RegionId" = COALESCE(st_f."RegionId", ss_st_f."RegionId")
            LEFT JOIN "SdeRegions"        r_sn_f ON r_sn_f."RegionId" = ss_sn_f."RegionId"
            WHERE j."Status" IN ('active', 'paused', 'ready')
        ),
        Base AS (
            SELECT
                a."ItemId"          AS "Item Id",
                a."TypeId"          AS "Type Id",
                COALESCE(t."Name",  CAST(a."TypeId"  AS TEXT))           AS "Type Name",
                COALESCE(g."Name",  '')                                 AS "Group",
                COALESCE(cat."Name",'')                                 AS "Category",
                a."Quantity"        AS "Quantity",
                -- From the owner's blueprint list, which is polled apart from the assets: blank until it has the
                -- item. An original's runs are NULL here, not ESI's -1, so "fewer than 10 runs" finds copies only;
                -- the screen says Original where ME is known and the runs are not (AssetText.ShowNames).
                abl."MaterialEfficiency" AS "ME",
                abl."TimeEfficiency"     AS "TE",
                CASE WHEN abl."Runs" >= 0 THEN abl."Runs" END AS "Runs",
                a."OwnerType"       AS "Owner Type",
                COALESCE(ch."Name", co."Name", CAST(a."OwnerId" AS TEXT))  AS "Owner Name",
                a."LocationId"      AS "Location Id",
                -- The fallbacks are markers, turned into labels as rows are read (see the markers above).
                CASE a."RootLocationType"
                    WHEN 'station'      THEN COALESCE(st."Name",            '{{AssetText.UnknownStationMarker}}')
                    WHEN 'solar_system' THEN COALESCE(sys."Name",           '{{AssetText.UnknownSystemMarker}}')
                    WHEN 'other'        THEN COALESCE(NULLIF(sn."Name",''), '{{AssetText.UnknownStructureMarker}}')
                    ELSE                     '{{AssetText.UnresolvedLocationMarker}}'
                END AS "Location Name",
                -- The division slots in immediately after the outermost name, which is the office
                -- whenever there is a division at all. Concatenating NULL yields NULL in SQLite,
                -- so the COALESCE is what makes the segment vanish rather than erase the path.
                CASE cj.ContainerDepth
                    WHEN 0 THEN NULL
                    WHEN 1 THEN COALESCE(ct1."Name", CAST(cj.CP1TypeId AS TEXT))
                              || COALESCE(' > ' || cj.DivName, '')
                    WHEN 2 THEN COALESCE(ct2."Name", CAST(cj.CP2TypeId AS TEXT))
                              || COALESCE(' > ' || cj.DivName, '')
                              || ' > ' || COALESCE(ct1."Name", CAST(cj.CP1TypeId AS TEXT))
                    WHEN 3 THEN COALESCE(ct3."Name", CAST(cj.CP3TypeId AS TEXT))
                              || COALESCE(' > ' || cj.DivName, '')
                              || ' > ' || COALESCE(ct2."Name", CAST(cj.CP2TypeId AS TEXT))
                              || ' > ' || COALESCE(ct1."Name", CAST(cj.CP1TypeId AS TEXT))
                    ELSE NULL
                END AS "Container",
                a."LocationFlag"    AS "Flag",
                -- Where the asset IS. Resolved by the app when the rows were written
                -- (AssetLocations), so it is one join per name whatever kind of place the root
                -- is — and a structure known only to the Structure Browser or the corporation's
                -- own structure list now has a system too, which the old three-way walk through
                -- EsiStructureNames alone never gave it.
                sys."Name"                                                  AS "Solar System",
                reg."Name"                                                  AS "Region Name",
                ROUND(CAST(sys."Security" AS NUMERIC), 1)                   AS "Security",
                -- Hidden: what the names above open. Carried in Base so the three aggregate views
                -- inherit them rather than each re-deriving the joins.
                COALESCE(a."SolarSystemId", 0)                              AS "Solar System Id",
                COALESCE(a."RegionId", 0)                                   AS "Region Id",
                -- NPC station to the entity browser, player structure to its own tool.
                -- RootLocationType already tells the two apart.
                CASE WHEN a."RootLocationType" = 'station' THEN 1 ELSE 0 END              AS "Is Station",
                -- Hidden: the ids behind Group, Category and each Container step, so those names
                -- can be shown in the interface language (ShowNames). The container ids are in the
                -- path's own order, outermost first, by the same depth rule as Container above.
                COALESCE(g."GroupId", 0)                                    AS "Group Id",
                COALESCE(cat."CategoryId", 0)                               AS "Category Id",
                CASE cj.ContainerDepth
                    WHEN 1 THEN CAST(cj.CP1TypeId AS TEXT)
                    WHEN 2 THEN CAST(cj.CP2TypeId AS TEXT) || ',' || CAST(cj.CP1TypeId AS TEXT)
                    WHEN 3 THEN CAST(cj.CP3TypeId AS TEXT) || ',' || CAST(cj.CP2TypeId AS TEXT)
                              || ',' || CAST(cj.CP1TypeId AS TEXT)
                    ELSE NULL
                END                                                         AS "Container Type Ids",
                a."LocationType"    AS "Location Type",
                t."Volume"          AS "Volume",
                t."Volume" * CAST(a."Quantity" AS DOUBLE PRECISION)                   AS "Total Volume",
                -- BPC: 0. BPO: NPC base price. Regular item: market price with build-cost fallback.
                CASE
                    WHEN a."IsBlueprintCopy" = TRUE THEN 0.0
                    WHEN a."IsBlueprintCopy" = FALSE THEN COALESCE(t."BasePrice", 0.0)
                    ELSE COALESCE(
                        NULLIF(
                            CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                CASE mds."AssetValuePriceType"
                                    WHEN 'Buy'  THEN p."BuyPrice"
                                    WHEN 'Sell' THEN p."SellPrice"
                                    ELSE             p."Midpoint"
                                END
                            ELSE NULL END,
                        0.0),
                        CASE WHEN bc."TotalCost" > 0
                             THEN bc."TotalCost" * (1.0 + COALESCE(mds."MissingPriceMarkupPct", 15.0) / 100.0)
                             ELSE NULL END
                    )
                END AS "Value Per Unit",
                CASE
                    WHEN a."IsBlueprintCopy" = TRUE THEN 0.0
                    WHEN a."IsBlueprintCopy" = FALSE THEN CAST(a."Quantity" AS DOUBLE PRECISION) * COALESCE(t."BasePrice", 0.0)
                    ELSE CAST(a."Quantity" AS DOUBLE PRECISION) * COALESCE(
                        NULLIF(
                            CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                CASE mds."AssetValuePriceType"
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
                END AS "Value",
                -- ISK/m³ at individual row level = price per unit ÷ volume per unit
                CASE
                    WHEN a."IsBlueprintCopy" = TRUE THEN NULL
                    WHEN a."IsBlueprintCopy" = FALSE AND t."BasePrice" > 0 AND t."Volume" > 0 THEN t."BasePrice" / t."Volume"
                    WHEN t."Volume" > 0 THEN
                        COALESCE(
                            NULLIF(
                                CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                    CASE mds."AssetValuePriceType"
                                        WHEN 'Buy'  THEN p."BuyPrice"  / t."Volume"
                                        WHEN 'Sell' THEN p."SellPrice" / t."Volume"
                                        ELSE             p."Midpoint"  / t."Volume"
                                    END
                                ELSE NULL END,
                            0.0),
                            CASE WHEN bc."TotalCost" > 0
                                 THEN bc."TotalCost" * (1.0 + COALESCE(mds."MissingPriceMarkupPct", 15.0) / 100.0) / t."Volume"
                                 ELSE NULL END
                        )
                    ELSE NULL
                END AS "ISK/m³",
                bc."TotalCost"      AS "Build Cost",
                -- ⚠️ Cast to INTEGER so the three UNION branches agree on a type. These two are
                -- real booleans on a server, while the branches beside them select 0, 1 or a CASE
                -- yielding an integer, and PostgreSQL will not union boolean with integer. Integer
                -- is what the rest of this query already uses — BPIsCopy is a CASE returning 0 or 1
                -- and is compared as = 1 further up.
                CAST(a."IsSingleton"     AS INTEGER) AS "Is Singleton",
                CAST(a."IsBlueprintCopy" AS INTEGER) AS "Is Blueprint Copy",
                a."OwnerId"         AS "Owner Id",
                a."RootLocationId"  AS "Root Location Id",
                -- Written since the poll, and by what (AssetActivity): "added|job 123". Put into
                -- words as rows are read, see SincePollShown.
                CASE WHEN a."Pending" IS NULL THEN NULL
                     ELSE a."Pending" || '|' || COALESCE(a."PendingFrom", '') END AS "Since Poll"
            FROM "EsiAssets" a
            LEFT JOIN ContainerJoins  cj     ON cj."ItemId"         = a."ItemId"         AND cj."OwnerId"          = a."OwnerId" AND cj."OwnerType" = a."OwnerType"
            LEFT JOIN "Characters"      ch     ON a."OwnerId"         = ch."Id"            AND a."OwnerType"         = 'character'
            LEFT JOIN "Corporations"    co     ON a."OwnerId"         = co."Id"            AND a."OwnerType"         = 'corporation'
            LEFT JOIN "SdeTypes"        t      ON a."TypeId"          = t."TypeId"
            LEFT JOIN "SdeGroups"       g      ON g."GroupId"         = t."GroupId"
            LEFT JOIN "SdeCategories"   cat    ON cat."CategoryId"    = g."CategoryId"
            LEFT JOIN "SdeStations"       st  ON a."RootLocationId" = st."StationId"   AND a."RootLocationType" = 'station'
            LEFT JOIN "EsiStructureNames" sn  ON sn."StructureId"   = a."RootLocationId" AND a."RootLocationType" = 'other'
            LEFT JOIN "SdeSolarSystems"   sys ON sys."SolarSystemId" = a."SolarSystemId"
            LEFT JOIN "SdeRegions"        reg ON reg."RegionId"      = a."RegionId"
            LEFT JOIN "SdeTypes"        ct1    ON ct1."TypeId"        = cj.CP1TypeId
            LEFT JOIN "SdeTypes"        ct2    ON ct2."TypeId"        = cj.CP2TypeId
            LEFT JOIN "SdeTypes"        ct3    ON ct3."TypeId"        = cj.CP3TypeId
            LEFT JOIN (SELECT "AssetValueConfigId", "AssetValuePriceType", "MissingPriceMarkupPct"
                       FROM "MarketDefaultSettings" WHERE "Id" = 1) mds ON 1=1
            LEFT JOIN "MarketItemPrices" p ON p."ConfigId" = mds."AssetValueConfigId" AND p."TypeId" = a."TypeId"
            LEFT JOIN "BuildCosts" bc ON bc."TypeId" = a."TypeId"
            LEFT JOIN "EsiBlueprints" abl ON abl."OwnerId" = a."OwnerId" AND abl."OwnerType" = a."OwnerType" AND abl."ItemId" = a."ItemId"
            WHERE a."TypeId" != 60  -- Exclude Asset Safety Wraps (not real items)

            UNION ALL

            -- ── Blueprint currently in an active/paused/ready industry job ────────
            SELECT
                CAST(-(jf."JobId" * 2)     AS BIGINT)                              AS "Item Id",
                jf."BlueprintTypeId"                                                 AS "Type Id",
                COALESCE(bt."Name", CAST(jf."BlueprintTypeId" AS TEXT))               AS "Type Name",
                COALESCE(bg."Name",   '')                                            AS "Group",
                COALESCE(bcat."Name", '')                                            AS "Category",
                1                                                                  AS "Quantity",
                jf.BPMe                                                            AS "ME",
                jf.BPTe                                                            AS "TE",
                jf.BPRuns                                                          AS "Runs",
                jf."OwnerType"                                                       AS "Owner Type",
                COALESCE(ch."Name", co."Name", CAST(jf."OwnerId" AS TEXT))              AS "Owner Name",
                jf."FacilityId"                                                      AS "Location Id",
                jf.FacilityName                                                    AS "Location Name",
                NULL                                                               AS "Container",
                '{{AssetText.IndustryJobFlag}}'                                              AS "Flag",
                jf.FacilitySolarSystem                                             AS "Solar System",
                jf.FacilityRegion                                                  AS "Region Name",
                -- ⚠️ ROUNDed to match the asset branch above. The aggregate views GROUP BY Security, so an
                -- unrounded -0.29999 and a rounded -0.3 became two rows for one system, identical
                -- on screen and each holding part of the total.
                ROUND(CAST(jf.FacilitySecurity AS NUMERIC), 1)                                      AS "Security",
                -- Resolved in JobFacilities, not zeroed here. These are grouping keys as well as
                -- links, and a zero split a facility that also holds assets into two rows.
                jf.FacilitySolarSystemId                                           AS "Solar System Id",
                jf.FacilityRegionId                                                AS "Region Id",
                jf.FacilityIsStation                                               AS "Is Station",
                COALESCE(bg."GroupId", 0)                                          AS "Group Id",
                COALESCE(bcat."CategoryId", 0)                                     AS "Category Id",
                NULL                                                               AS "Container Type Ids",
                'item'                                                             AS "Location Type",
                bt."Volume"                                                          AS "Volume",
                bt."Volume"                                                          AS "Total Volume",
                CASE WHEN jf.BPIsCopy = 1 THEN 0.0 ELSE COALESCE(bt."BasePrice", 0.0) END AS "Value Per Unit",
                CASE WHEN jf.BPIsCopy = 1 THEN 0.0 ELSE COALESCE(bt."BasePrice", 0.0) END AS "Value",
                NULL                                                               AS "ISK/m³",
                NULL                                                               AS "Build Cost",
                0                                                                  AS "Is Singleton",
                jf.BPIsCopy                                                        AS "Is Blueprint Copy",
                jf."OwnerId"                                                         AS "Owner Id",
                jf."FacilityId"                                                      AS "Root Location Id",
                NULL                                                                 AS "Since Poll"
            FROM JobFacilities jf
            LEFT JOIN "Characters"    ch   ON ch."Id"   = jf."OwnerId" AND jf."OwnerType" = 'character'
            LEFT JOIN "Corporations"  co   ON co."Id"   = jf."OwnerId" AND jf."OwnerType" = 'corporation'
            LEFT JOIN "SdeTypes"      bt   ON bt."TypeId"  = jf."BlueprintTypeId"
            LEFT JOIN "SdeGroups"     bg   ON bg."GroupId" = bt."GroupId"
            LEFT JOIN "SdeCategories" bcat ON bcat."CategoryId" = bg."CategoryId"

            UNION ALL

            -- ── Product being produced by active/paused/ready industry job ─────────
            SELECT
                CAST(-(jf."JobId" * 2 + 1) AS BIGINT)                              AS "Item Id",
                jf."ProductTypeId"                                                   AS "Type Id",
                COALESCE(pt."Name", CAST(jf."ProductTypeId" AS TEXT))                 AS "Type Name",
                COALESCE(pg."Name",   '')                                            AS "Group",
                COALESCE(pcat."Name", '')                                            AS "Category",
                jf.ItemsProduced                                                   AS "Quantity",
                NULL                                                               AS "ME",
                NULL                                                               AS "TE",
                NULL                                                               AS "Runs",
                jf."OwnerType"                                                       AS "Owner Type",
                COALESCE(ch."Name", co."Name", CAST(jf."OwnerId" AS TEXT))              AS "Owner Name",
                jf."FacilityId"                                                      AS "Location Id",
                jf.FacilityName                                                    AS "Location Name",
                NULL                                                               AS "Container",
                '{{AssetText.IndustryJobFlag}}'                                              AS "Flag",
                jf.FacilitySolarSystem                                             AS "Solar System",
                jf.FacilityRegion                                                  AS "Region Name",
                -- ⚠️ ROUNDed to match the asset branch above. The aggregate views GROUP BY Security, so an
                -- unrounded -0.29999 and a rounded -0.3 became two rows for one system, identical
                -- on screen and each holding part of the total.
                ROUND(CAST(jf.FacilitySecurity AS NUMERIC), 1)                                      AS "Security",
                -- Resolved in JobFacilities, not zeroed here. These are grouping keys as well as
                -- links, and a zero split a facility that also holds assets into two rows.
                jf.FacilitySolarSystemId                                           AS "Solar System Id",
                jf.FacilityRegionId                                                AS "Region Id",
                jf.FacilityIsStation                                               AS "Is Station",
                COALESCE(pg."GroupId", 0)                                          AS "Group Id",
                COALESCE(pcat."CategoryId", 0)                                     AS "Category Id",
                NULL                                                               AS "Container Type Ids",
                'item'                                                             AS "Location Type",
                pt."Volume"                                                          AS "Volume",
                pt."Volume" * CAST(jf.ItemsProduced AS DOUBLE PRECISION)                        AS "Total Volume",
                CASE
                    WHEN jf."ActivityId" IN (5, 8) THEN 0.0          -- BPCs (Copying / Invention)
                    ELSE COALESCE(
                        NULLIF(
                            CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                CASE mds."AssetValuePriceType"
                                    WHEN 'Buy'  THEN p."BuyPrice"
                                    WHEN 'Sell' THEN p."SellPrice"
                                    ELSE             p."Midpoint"
                                END
                            ELSE NULL END,
                        0.0),
                        CASE WHEN bc."TotalCost" > 0
                             THEN bc."TotalCost" * (1.0 + COALESCE(mds."MissingPriceMarkupPct", 15.0) / 100.0)
                             ELSE NULL END
                    )
                END                                                                AS "Value Per Unit",
                CASE
                    WHEN jf."ActivityId" IN (5, 8) THEN 0.0
                    ELSE CAST(jf.ItemsProduced AS DOUBLE PRECISION) * COALESCE(
                        NULLIF(
                            CASE WHEN mds."AssetValueConfigId" IS NOT NULL AND p."TypeId" IS NOT NULL THEN
                                CASE mds."AssetValuePriceType"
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
                END                                                                AS "Value",
                NULL                                                               AS "ISK/m³",
                bc."TotalCost"                                                       AS "Build Cost",
                0                                                                  AS "Is Singleton",
                CASE WHEN jf."ActivityId" IN (5, 8) THEN 1 ELSE NULL END            AS "Is Blueprint Copy",
                jf."OwnerId"                                                         AS "Owner Id",
                jf."FacilityId"                                                      AS "Root Location Id",
                NULL                                                                 AS "Since Poll"
            FROM JobFacilities jf
            LEFT JOIN "Characters"    ch   ON ch."Id"   = jf."OwnerId" AND jf."OwnerType" = 'character'
            LEFT JOIN "Corporations"  co   ON co."Id"   = jf."OwnerId" AND jf."OwnerType" = 'corporation'
            LEFT JOIN "SdeTypes"      pt   ON pt."TypeId"   = jf."ProductTypeId"
            LEFT JOIN "SdeGroups"     pg   ON pg."GroupId"  = pt."GroupId"
            LEFT JOIN "SdeCategories" pcat ON pcat."CategoryId" = pg."CategoryId"
            LEFT JOIN (SELECT "AssetValueConfigId", "AssetValuePriceType", "MissingPriceMarkupPct"
                       FROM "MarketDefaultSettings" WHERE "Id" = 1) mds ON 1=1
            LEFT JOIN "MarketItemPrices" p ON p."ConfigId" = mds."AssetValueConfigId"
                                        AND p."TypeId"   = jf."ProductTypeId"
            LEFT JOIN "BuildCosts" bc ON bc."TypeId" = jf."ProductTypeId"
            WHERE jf."ProductTypeId" IS NOT NULL
              AND jf."ActivityId"    NOT IN (3, 4)   -- ME/TE Research returns the same blueprint; no new item
              AND jf.ItemsProduced IS NOT NULL
        )
        """;

    // Aggregation queries wrap the Base CTE — same WHERE clause, different GROUP BY.
    // The {0} token is replaced by the WHERE clause from BuildWhere() at query time.
    private static string LocationAggSql(string where) => $"""
        SELECT
            "Root Location Id" AS "Location Id", "Location Name", "Solar System", "Region Name", "Security",
            "Solar System Id", "Region Id", "Is Station",
            SUM("Quantity") AS "Item Count",
            SUM("Total Volume") AS "Total Volume",
            SUM("Value") AS "Total Value",
            CASE WHEN SUM("Total Volume") > 0 THEN SUM("Value") / SUM("Total Volume") ELSE NULL END AS "ISK/m³"
        FROM Base {where}
        GROUP BY "Root Location Id", "Location Name", "Solar System", "Region Name", "Security",
                 "Solar System Id", "Region Id", "Is Station"
        ORDER BY SUM("Value") DESC NULLS LAST
        """;

    private static string SystemAggSql(string where) => $"""
        SELECT
            "Solar System", "Region Name", "Security",
            "Solar System Id", "Region Id",
            SUM("Quantity") AS "Item Count",
            SUM("Total Volume") AS "Total Volume",
            SUM("Value") AS "Total Value",
            CASE WHEN SUM("Total Volume") > 0 THEN SUM("Value") / SUM("Total Volume") ELSE NULL END AS "ISK/m³"
        FROM Base {where}
        GROUP BY "Solar System", "Region Name", "Security", "Solar System Id", "Region Id"
        ORDER BY SUM("Value") DESC NULLS LAST
        """;

    private static string RegionAggSql(string where) => $"""
        SELECT
            "Region Name",
            -- ⚠️ MAX, not MIN. A row whose region resolved to no id contributes 0, and MIN would
            -- let that one row blank the link for a region every other row identified.
            MAX("Region Id") AS "Region Id",
            MIN("Security") AS "Security",
            SUM("Quantity") AS "Item Count",
            SUM("Total Volume") AS "Total Volume",
            SUM("Value") AS "Total Value",
            CASE WHEN SUM("Total Volume") > 0 THEN SUM("Value") / SUM("Total Volume") ELSE NULL END AS "ISK/m³"
        FROM Base {where}
        GROUP BY "Region Name"
        ORDER BY SUM("Value") DESC NULLS LAST
        """;
}
