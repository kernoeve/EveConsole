using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>Which notifications: null for any.</summary>
/// <param name="SenderType">"corporation" or "character".</param>
/// <param name="From">First moment, and <paramref name="Until"/> the first one after the end.</param>
public sealed record NotificationFilter(
    long? CharacterId = null, IReadOnlyCollection<string>? Types = null, string? SenderType = null,
    DateTimeOffset? From = null, DateTimeOffset? Until = null, bool UnreadOnly = false);

/// <summary>One page of notifications, each once however many characters it came to.</summary>
/// <param name="Unread">How many the filter leaves that nobody has read, whether or not only those were asked for.</param>
/// <param name="Total">How many there are in all, not only on this page.</param>
/// <param name="Rows">Read when everybody it came to has read it.</param>
/// <param name="Recipients">Who each on the page came to.</param>
public sealed record NotificationPage(
    int Unread, int Total, List<CharacterNotification> Rows, List<(long NotificationId, long CharacterId)> Recipients);

/// <summary>What is known of the things notifications name, by id. What nothing knows is missing.</summary>
/// <param name="Categories">What each character, corporation, alliance… is, in ESI's words.</param>
/// <param name="Ours">Those of them that are the user's own.</param>
/// <param name="OrePerM3">ISK for a cubic metre of ore, reprocessed.</param>
public sealed record NotificationFacts(
    Dictionary<long, string> Categories, HashSet<long> Ours, Dictionary<int, string> TypeNames, Dictionary<int, double> OrePerM3,
    Dictionary<int, (string Name, double Security)> Systems,
    Dictionary<long, (string Name, int TypeId)> Stations, Dictionary<long, (string Name, int TypeId)> Structures);

/// <summary>The characters' in-game notifications.</summary>
/// <remarks>
/// ⚠️ The orders these take are SQL, spliced in: they come from a screen's fixed list, never from what somebody typed.
/// </remarks>
public sealed class NotificationLog(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>In an order, stands for the notification's type by the ranks given with it.</summary>
    public const string TypeOrder = "{type-order}";

    /// <summary>The types there are, as ESI names them.</summary>
    public async Task<List<string>> TypesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.EsiNotifications.Select(n => n.Type).Distinct().ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Where one falls in the order, from 1, or null when the filter leaves it out.</summary>
    public async Task<long?> PositionAsync(
        long notificationId, NotificationFilter filter, string orderBy, IReadOnlyList<(string Type, int Rank)> typeRanks, CancellationToken ct = default)
    {
        var (where, ps) = Where(filter, filter.UnreadOnly);
        var (sort, sortPs) = Sort(orderBy, typeRanks, ps);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // Counted the way the page orders (one row per notification, the same sort), so the page it is counted onto is
        // the page it is served on.
#pragma warning disable EF1002, EF1003
        var position = await db.Database.SqlQueryRaw<long>(   // NOSONAR - Where and Sort give fixed SQL with chosen values and type names as parameters; the id is a long.
                "SELECT x.\"rn\" AS \"Value\" FROM (" +
                $"SELECT g.\"NotificationId\", ROW_NUMBER() OVER (ORDER BY {sort}) AS \"rn\" FROM (" +
                $"SELECT \"NotificationId\", \"Type\", \"Timestamp\" FROM \"EsiNotifications\" WHERE {where} " +
                "GROUP BY \"NotificationId\", \"Type\", \"Timestamp\") g" +
                $") x WHERE x.\"NotificationId\" = {notificationId}", sortPs)
            .ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002, EF1003
        return position.Count > 0 ? position[0] : null;
    }

    /// <summary>One page; a page past the end is the last one.</summary>
    public async Task<NotificationPage> PageAsync(
        NotificationFilter filter, string orderBy, IReadOnlyList<(string Type, int Rank)> typeRanks, int page, int pageSize, CancellationToken ct = default)
    {
        var (baseWhere, _) = Where(filter, unreadOnly: false);
        var (where, ps)    = Where(filter, filter.UnreadOnly);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // The same notification is delivered to several characters and shown once, so counts and pages are over the
        // notification's own id.
#pragma warning disable EF1002, EF1003
        var unread = await db.EsiNotifications   // NOSONAR - the WHERE is fixed SQL with every chosen value a parameter.
            .FromSqlRaw($"SELECT * FROM \"EsiNotifications\" WHERE {baseWhere} AND \"IsRead\" = FALSE", ps)
            .AsNoTracking().Select(n => n.NotificationId).Distinct().CountAsync(ct).ConfigureAwait(false);

        var total = await db.EsiNotifications   // NOSONAR - the WHERE is fixed SQL with every chosen value a parameter.
            .FromSqlRaw($"SELECT * FROM \"EsiNotifications\" WHERE {where}", ps)
            .AsNoTracking().Select(n => n.NotificationId).Distinct().CountAsync(ct).ConfigureAwait(false);
        if (total == 0) return new NotificationPage(unread, 0, [], []);

        // ⚠️ Every selected column is either aggregated or grouped. SQLite allows a bare column beside a GROUP BY and picks
        // it from an arbitrary row in the group; PostgreSQL rejects it outright unless the grouping key is the table's
        // primary key, and NotificationId is not: a notification has one row per recipient.
        //
        // Adding them to the key rather than wrapping them in an aggregate is not a workaround: they are genuinely
        // identical across a notification's rows, because it is one notification delivered to several characters. Only
        // CharacterId and IsRead actually vary, and those two are the ones that stay aggregated.
        var (sort, sortPs) = Sort(orderBy, typeRanks, ps);
        var rows = await db.EsiNotifications.FromSqlRaw(   // NOSONAR - Where and Sort give fixed SQL with chosen values and type names as parameters; paging is ints.
                "SELECT MIN(\"CharacterId\") AS \"CharacterId\", \"NotificationId\", \"Type\", \"SenderId\", " +
                "\"SenderType\", \"Timestamp\", " + AppDb.AllTrue("\"IsRead\"") + " AS \"IsRead\", \"Text\" FROM \"EsiNotifications\" " +
                $"WHERE {where} " +
                "GROUP BY \"NotificationId\", \"Type\", \"SenderId\", \"SenderType\", " +
                "\"Timestamp\", \"Text\" " +
                $"ORDER BY {sort} " +
                $"LIMIT {pageSize} OFFSET {Paging.Offset(total, page, pageSize)}", sortPs)
            .AsNoTracking().ToListAsync(ct).ConfigureAwait(false);

        // Everybody each came to, within the filter but not its unread toggle.
        var ids        = rows.Select(r => r.NotificationId).Distinct().ToList();
        var recipients = ids.Count == 0 ? [] : await db.EsiNotifications.FromSqlRaw(   // NOSONAR - fixed SQL with chosen values as parameters; the ids are the database's longs.
                $"SELECT * FROM \"EsiNotifications\" WHERE {baseWhere} AND \"NotificationId\" IN ({string.Join(",", ids)})", ps)
            .AsNoTracking().Select(n => new { n.NotificationId, n.CharacterId }).ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002, EF1003

        return new NotificationPage(unread, total, rows, [.. recipients.Select(x => (x.NotificationId, x.CharacterId))]);
    }

    private static (string Where, object[] Parameters) Where(NotificationFilter f, bool unreadOnly)
    {
        var parts = new List<string> { "1=1" };
        var ps    = new List<object>();
        if (f.CharacterId is { } character) { parts.Add($"\"CharacterId\" = {{{ps.Count}}}"); ps.Add(character); }
        if (f.Types is { } types)
        {
            var marks = new List<string>();
            foreach (var t in types) { marks.Add($"{{{ps.Count}}}"); ps.Add(t); }
            parts.Add($"\"Type\" IN ({string.Join(", ", marks)})");
        }
        if (f.SenderType is { } sender) { parts.Add($"\"SenderType\" = {{{ps.Count}}}"); ps.Add(sender); }
        if (f.From  is { } from)        { parts.Add($"\"Timestamp\" >= {{{ps.Count}}}"); ps.Add(from); }
        if (f.Until is { } until)       { parts.Add($"\"Timestamp\" < {{{ps.Count}}}");  ps.Add(until); }
        if (unreadOnly) parts.Add("\"IsRead\" = FALSE");
        return (string.Join(" AND ", parts), ps.ToArray());
    }

    /// <summary>The order as SQL, and the parameters with the ranks' added after them. A type without a rank sorts last.
    /// ⚠️ The type names are ESI's text, so they go in as parameters, never into the SQL itself.</summary>
    private static (string Sql, object[] Parameters) Sort(string orderBy, IReadOnlyList<(string Type, int Rank)> typeRanks, object[] ps)
    {
        if (!orderBy.Contains(TypeOrder, StringComparison.Ordinal)) return (orderBy, ps);
        if (typeRanks.Count == 0) return (orderBy.Replace(TypeOrder, "\"Type\"", StringComparison.Ordinal), ps);

        var all   = new List<object>(ps);
        var whens = new System.Text.StringBuilder();
        foreach (var (type, rank) in typeRanks)
        {
            whens.Append($" WHEN {{{all.Count}}} THEN {rank}");
            all.Add(type);
        }
        var order = $"CASE \"Type\"{whens} ELSE {typeRanks.Max(r => r.Rank) + 1} END";
        return (orderBy.Replace(TypeOrder, order, StringComparison.Ordinal), [.. all]);
    }

    /// <summary>Everything the database knows of the things some notifications name, in one pass.</summary>
    public async Task<NotificationFacts> FactsAsync(
        IReadOnlyCollection<long> entities, IReadOnlyCollection<int> types, IReadOnlyCollection<int> ores, IReadOnlyCollection<int> systems,
        IReadOnlyCollection<long> stations, IReadOnlyCollection<long> structures, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        Dictionary<long, string> categories = [];
        HashSet<long>            ours       = [];
        if (entities.Count > 0)
        {
            var ids = entities.ToList();
            foreach (var u in await db.UniverseNames.AsNoTracking().Where(u => ids.Contains(u.EntityId))
                         .Select(u => new { u.EntityId, u.Category }).ToListAsync(ct).ConfigureAwait(false))
                categories[u.EntityId] = u.Category;
            foreach (var id in await db.Characters.AsNoTracking().Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct).ConfigureAwait(false))
            {
                categories[id] = "character";
                ours.Add(id);
            }
            var intIds = ids.Where(i => i <= int.MaxValue).Select(i => (int)i).ToList();
            foreach (var id in await db.Corporations.AsNoTracking().Where(c => intIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct).ConfigureAwait(false))
            {
                categories[id] = "corporation";
                ours.Add(id);
            }
        }

        Dictionary<int, double> orePerM3 = [];
        if (ores.Count > 0)
        {
            // The reprocessed value of a unit (ReprocessingValueService: the app's yields and asset-value prices, the same
            // Item Valuation uses) over the unit's volume. An ore with no value yet (prices not read) has none.
            var ids     = ores.ToList();
            var perUnit = await db.ReprocessingItemValues.AsNoTracking().Where(v => ids.Contains(v.TypeId))
                .ToDictionaryAsync(v => v.TypeId, v => v.Value, ct).ConfigureAwait(false);
            var volume  = await db.SdeTypes.AsNoTracking().Where(t => ids.Contains(t.TypeId))
                .ToDictionaryAsync(t => t.TypeId, t => t.Volume, ct).ConfigureAwait(false);
            orePerM3 = ids.Where(id => perUnit.ContainsKey(id) && volume.GetValueOrDefault(id) > 0)
                .ToDictionary(id => id, id => perUnit[id] / volume[id]);
        }

        Dictionary<int, (string, double)> systemInfo = [];
        if (systems.Count > 0)
        {
            var ids = systems.ToList();
            systemInfo = (await db.SdeSolarSystems.AsNoTracking().Where(s => ids.Contains(s.SolarSystemId))
                    .Select(s => new { s.SolarSystemId, s.Name, s.Security }).ToListAsync(ct).ConfigureAwait(false))
                .ToDictionary(s => s.SolarSystemId, s => (s.Name, s.Security));
        }

        Dictionary<long, (string, int)> stationInfo = [];
        if (stations.Count > 0)
        {
            var ids = stations.Select(i => (int)i).ToList();
            stationInfo = (await db.SdeStations.AsNoTracking().Where(s => ids.Contains(s.StationId))
                    .Select(s => new { s.StationId, s.Name, s.StationTypeId }).ToListAsync(ct).ConfigureAwait(false))
                .ToDictionary(s => (long)s.StationId, s => (s.Name, s.StationTypeId ?? 0));
        }

        Dictionary<long, (string Name, int TypeId)> structureInfo = [];
        if (structures.Count > 0)
        {
            var ids = structures.ToList();
            foreach (var s in await db.Structures.AsNoTracking().Where(s => ids.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name, s.TypeId }).ToListAsync(ct).ConfigureAwait(false))
                structureInfo[s.StructureId] = (s.Name, s.TypeId);
            foreach (var s in await db.EsiStructureNames.AsNoTracking().Where(s => ids.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name, s.TypeId }).ToListAsync(ct).ConfigureAwait(false))
                if (!structureInfo.TryGetValue(s.StructureId, out var have) || have.Name.Length == 0)
                    structureInfo[s.StructureId] = (s.Name, have.TypeId > 0 ? have.TypeId : s.TypeId);
        }

        return new NotificationFacts(categories, ours, await db.TypeNamesAsync(types, ct).ConfigureAwait(false),
            orePerM3, systemInfo, stationInfo, structureInfo);
    }
}
