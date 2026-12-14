using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>A drawable point on a map — a region on the universe map, a system on a region map.</summary>
public sealed record MapNode(
    int    Id,
    string Name,
    double X,
    double Y,
    double Security,
    bool   IsWormhole,
    int?   FactionId = null,
    string SecurityClass = "",
    /// <summary>Set on a region map for systems that belong to a neighbouring region and are
    /// only drawn because a gate reaches them.</summary>
    bool   IsOutsideRegion = false,
    string RegionName = "",
    /// <summary>Zero on the universe map, where the nodes are regions.</summary>
    int    ConstellationId = 0,
    string ConstellationName = "",
    /// <summary>Which zoom tier this node belongs to on a continuous map: 0 draws when zoomed
    /// out, 1 when zoomed in. Both tiers live in one graph so zooming reveals detail rather
    /// than navigating to a different map.</summary>
    int    Tier = 0,
    /// <summary>The region a system belongs to — the one <see cref="RegionName"/> names — and a
    /// region node's own id.</summary>
    int    RegionId = 0)
{
    /// <summary>A region rather than a system: the universe map's nodes, and the zoomed-out tier
    /// of the continuous one.</summary>
    public bool IsRegion => Id == RegionId;

    // ⚠️ What the map draws, in the interface language, and nothing else. Name, RegionName and
    // ConstellationName stay English: the map view model finds regions and constellations by them.
    public string Label              => IsRegion ? SdeNames.Region(Id, Name) : SdeNames.SolarSystem(Id, Name);
    public string RegionLabel        => SdeNames.Region(RegionId, RegionName);
    public string ConstellationLabel => SdeNames.Constellation(ConstellationId, ConstellationName);
}

/// <summary>
/// The largest hull that can dock somewhere in a system. Ranked, so "the best in the system" is a
/// MAX rather than a pile of booleans. See <see cref="UniverseMapService"/> for how a structure is
/// classified.
/// </summary>
public enum DockClass
{
    /// <summary>Nothing here we can dock at, or nothing we can identify.</summary>
    None = 0,

    /// <summary>Astrahus, Raitaru, Athanor, Azbel, Tatara. No capitals.</summary>
    Subcap = 1,

    /// <summary>Fortizar, Sotiyo, and every NPC station: capitals yes, supers no.</summary>
    Capital = 2,

    /// <summary>Keepstar. The only place a super or titan can dock.</summary>
    Super = 3,
}

/// <summary>
/// Services a system offers, merged across NPC stations and player structures.
///
/// <para>⚠️ Deliberately not the full service list. Measured against the SDE, Office Rental,
/// Market, Fitting and Reprocessing Plant are present at 1,753-1,754 of the 1,754 systems that
/// have an NPC station at all, so badging them would colour every box in high-sec identically and
/// say nothing. What survives is what varies — and everything on the player side, since in null
/// and wormhole space there are no NPC stations and a fitted module is the whole story.</para>
/// </summary>
[Flags]
public enum SystemServices
{
    None          = 0,
    Manufacturing = 1 << 0,
    Research      = 1 << 1,
    Reprocessing  = 1 << 2,

    /// <summary>Player structures only — no NPC station reacts.</summary>
    Reactions     = 1 << 3,
    Cloning       = 1 << 4,
    Market        = 1 << 5,
}

/// <summary>
/// What a system offers, drawn on its box whatever the overlay is showing. Facts about the place
/// rather than a reading of it, which is why they are not part of <see cref="MapNodeStyle"/> —
/// changing overlay must not take them away.
///
/// <para>Docking leads because it decides whether a system is somewhere you can bring the ship
/// you are flying; services answer what you could do once there.</para>
/// </summary>
public sealed record MapBadges(DockClass Dock, SystemServices Services)
{
    public bool Any => Dock != DockClass.None || Services != SystemServices.None;
}

/// <summary>An undirected jump between two nodes. Stored once per pair, low id first.</summary>
public sealed record MapEdge(int FromId, int ToId, int Tier = 0);

public sealed record MapGraph(IReadOnlyList<MapNode> Nodes, IReadOnlyList<MapEdge> Edges)
{
    /// <summary>True when the graph carries both zoom tiers, so the canvas should switch between
    /// them on zoom instead of drawing everything.</summary>
    public bool IsContinuous { get; init; }
}

/// <summary>A searchable place: a region or a system, with what is needed to navigate to it.
/// SystemId is 0 for a region.</summary>
public sealed record PlaceMatch(string Name, string Detail, int RegionId, int SystemId, int ConstellationId = 0)
{
    /// <summary>The name in the interface language, for the jump box. <see cref="Name"/> stays
    /// English: the AI agent names places by it (open_map).</summary>
    public string Label => SystemId > 0        ? SdeNames.SolarSystem(SystemId, Name)
                         : ConstellationId > 0 ? SdeNames.Constellation(ConstellationId, Name)
                         :                       SdeNames.Region(RegionId, Name);

    public bool IsSystem        => SystemId > 0;
    public bool IsConstellation => SystemId == 0 && ConstellationId > 0;
    public bool IsRegion        => SystemId == 0 && ConstellationId == 0;

    public override string ToString() => Label;
}

public sealed record RegionSummary(
    int RegionId, string Name, bool IsWormhole, int SystemCount,
    /// <summary>False for Anoikis, abyssal and VR-* regions, which have no place on the map.</summary>
    bool IsKnownSpace);

/// <summary>
/// Map geometry for the Universe tool.
///
/// Two different coordinate sources are used on purpose. Regions are placed by projecting
/// their galactic position (X, -Z), because CCP publishes no 2D layout above system level.
/// Systems are placed by CCP's own published 2D layout (X2D/Y2D) — the arrangement the
/// in-game map draws — which is dramatically more readable than projecting them: measured
/// across eight dense regions, a raw projection leaves 4-12 pairs of systems overlapping,
/// while CCP's layout leaves none. X2D/Y2D covers New Eden only, so wormhole and abyssal
/// systems fall back to the projection.
/// </summary>
public class UniverseMapService(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>
    /// Region ids below this are New Eden proper (70 regions, including Pochven). Above it are
    /// Anoikis (11*), abyssal (12*) and the VR-* pockets (14*), which all carry real coordinates
    /// hundreds of light years from the cluster — plotting them stretches the universe map from
    /// 78 ly wide to 1,227 ly and squashes known space into a dot.
    ///
    /// The <c>IsWormhole</c> flag is NOT a substitute: only the 11* regions set it, so filtering
    /// on it still lets the abyssal and VR-* regions through.
    /// </summary>
    private const int MaxKnownSpaceRegionId = 11_000_000;

    // The three Jove regions (UUA-F4, J7HZ-F, A821-A) are drawn like any others, and float
    // unconnected because no stargate has ever reached them. That is what they are, so the map
    // shows it. The jump planner excludes them separately — there, routing through one would
    // produce a route nobody can fly.

    /// <summary>Gates point at the gate on the far side, so joining a gate to its destination
    /// gate yields the system pair. There is no separate adjacency table.</summary>
    private const string LinkSql = """
        SELECT a."SolarSystemId" AS "FromId", b."SolarSystemId" AS "ToId"
        FROM "SdeStargates" a
        JOIN "SdeStargates" b ON b."StargateId" = a."DestinationStargateId"
        """;

    // The queries below are compile-time constants with {0}-style placeholders for their
    // values, rather than strings interpolated at the call site. Same SQL, but the values go
    // through parameters, which is what keeps EF1002 quiet and the injection surface at zero.

    private static string RegionLinksSql => $$"""
        SELECT DISTINCT
               {{AppDb.LeastFn}}(a."RegionId", b."RegionId") AS "FromId",
               {{AppDb.GreatestFn}}(a."RegionId", b."RegionId") AS "ToId"
        FROM ({{LinkSql}}) l
        JOIN "SdeSolarSystems" a ON a."SolarSystemId" = l."FromId"
        JOIN "SdeSolarSystems" b ON b."SolarSystemId" = l."ToId"
        WHERE a."RegionId" <> b."RegionId"
        """;

    private static string RegionSystemLinksSql => $$"""
        SELECT DISTINCT
               {{AppDb.LeastFn}}(l."FromId", l."ToId") AS "FromId",
               {{AppDb.GreatestFn}}(l."FromId", l."ToId") AS "ToId"
        FROM ({{LinkSql}}) l
        JOIN "SdeSolarSystems" a ON a."SolarSystemId" = l."FromId"
        JOIN "SdeSolarSystems" b ON b."SolarSystemId" = l."ToId"
        WHERE a."RegionId" = {0} OR b."RegionId" = {0}
        """;

    private const string RegionGatewayCountSql = $$"""
        SELECT 0 AS "Key", COUNT(*) AS "Total" FROM (
            SELECT DISTINCT l."FromId", l."ToId"
            FROM ({{LinkSql}}) l
            JOIN "SdeSolarSystems" a ON a."SolarSystemId" = l."FromId"
            JOIN "SdeSolarSystems" b ON b."SolarSystemId" = l."ToId"
            WHERE a."RegionId" = {0} AND b."RegionId" <> {0})
        """;

    /// <summary>Which victim hulls to count.</summary>
    public enum KillKind { All, Ships, Pods }

    /// <summary>
    /// Capsules. Both capsule hulls — the standard one and the Genolution 'Auroral' variant —
    /// sit in this one group, so ships and pods split cleanly on a single id. Verified against
    /// the SDE rather than assumed: no other group in it carries a podded victim.
    /// </summary>
    private const int CapsuleGroupId = 29;

    private static string KillCountSql(bool byRegion, KillKind kind)
    {
        // The hull join is only worth its cost when a kind is actually being filtered on.
        var join = kind == KillKind.All
            ? ""
            : """LEFT JOIN "SdeTypes" ty ON ty."TypeId" = k."VictimShipTypeId" """;

        // COALESCE, and a left join, so a hull the SDE has not heard of yet counts as a ship
        // rather than vanishing from both overlays.
        var filter = kind switch
        {
            KillKind.Pods  => $$"""AND COALESCE(ty."GroupId", 0) =  {{CapsuleGroupId}}""",
            KillKind.Ships => $$"""AND COALESCE(ty."GroupId", 0) <> {{CapsuleGroupId}}""",
            _              => "",
        };

        return byRegion
            ? $$"""
                SELECT s."RegionId" AS "Key", COUNT(*) AS "Total"
                FROM "KillMailDetails" k
                JOIN "SdeSolarSystems" s ON s."SolarSystemId" = k."SolarSystemId"
                {{join}}
                WHERE k."KillMailTime" >= {0} {{filter}}
                GROUP BY s."RegionId"
                """
            : $$"""
                SELECT k."SolarSystemId" AS "Key", COUNT(*) AS "Total"
                FROM "KillMailDetails" k
                {{join}}
                WHERE k."KillMailTime" >= {0} {{filter}}
                GROUP BY k."SolarSystemId"
                """;
    }

    private sealed class LinkRaw
    {
        public int FromId { get; set; }
        public int ToId   { get; set; }
    }

    /// <summary>
    /// Regions and systems in one list, matched and ranked on the English — the AI agent's
    /// open_map, which opens the first match. Systems carry their security and region so
    /// near-identical names can be told apart, and matches that start with the typed text rank
    /// above ones that merely contain it.
    /// </summary>
    public Task<List<PlaceMatch>> SearchPlacesAsync(
        string text, int limit = 30, CancellationToken ct = default) =>
        SearchPlacesAsync(text, shownNames: false, limit, ct);

    /// <summary>
    /// The same search. With <paramref name="shownNames"/>, for the map's jump box: it also finds
    /// a place by the name the interface shows for it, and ranks by that name.
    ///
    /// <para>⚠️ Never for the agent. It opens the FIRST match, so what it finds and in which order
    /// must not move with the interface language.</para>
    /// </summary>
    /// <param name="constellations">Constellations too, between the regions and the systems —
    /// the map tool's search opens any of the three. Off for the agent, whose open_map takes the
    /// first match and has no constellation to open.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068", Justification = "The token comes before optional parameters added after it; callers pass it by position, so moving it would change every call.")]
    public async Task<List<PlaceMatch>> SearchPlacesAsync(
        string text, bool shownNames, int limit = 30, CancellationToken ct = default,
        bool constellations = false)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 2) return [];
        var q = text.Trim();

        // ⚠️ Lower-cased on both sides: string.Contains becomes SQLite's instr(), which is
        // case-sensitive, so "jita" would find nothing while "Jita" found the system. Not a LIKE,
        // so the % and _ wildcards are never exposed to what the user typed.
        var needle = q.ToLowerInvariant();

        // Places whose shown name holds the text, by id — the SQL can only see the English.
        // Always empty in English.
        List<int> regionIds = [], systemIds = [], constellationIds = [];
        if (shownNames)
        {
            await SdeNames.EnsureLoadedAsync(ct);
            regionIds        = [.. SdeNames.Find(SdeNameKind.Region, q).Select(id => (int)id)];
            systemIds        = [.. SdeNames.Find(SdeNameKind.SolarSystem, q).Select(id => (int)id)];
            constellationIds = [.. SdeNames.Find(SdeNameKind.Constellation, q).Select(id => (int)id)];
        }

        using var db = dbFactory.CreateDbContext();

        var regionQuery = db.SdeRegions.AsNoTracking().Where(r => r.RegionId < MaxKnownSpaceRegionId);
        #pragma warning disable CA1311, CA1862 // EF Core translates ToLower and the one-argument Contains to SQL; the culture and StringComparison overloads do not translate.
        regionQuery = regionIds.Count == 0
            ? regionQuery.Where(r => r.Name.ToLower().Contains(needle))
            : regionQuery.Where(r => r.Name.ToLower().Contains(needle) || regionIds.Contains(r.RegionId));
        #pragma warning restore CA1311, CA1862

        var regions = await regionQuery
            .Select(r => new { r.Name, r.RegionId })
            .Take(limit)
            .ToListAsync(ct);

        #pragma warning disable CA1311, CA1862 // EF Core translates ToLower and the one-argument Contains to SQL; the culture and StringComparison overloads do not translate.
        var systemQuery = systemIds.Count == 0
            ? db.SdeSolarSystems.AsNoTracking().Where(s => s.Name.ToLower().Contains(needle))
            : db.SdeSolarSystems.AsNoTracking()
                .Where(s => s.Name.ToLower().Contains(needle) || systemIds.Contains(s.SolarSystemId));
        #pragma warning restore CA1311, CA1862

        var systems = await systemQuery
            .Join(db.SdeRegions.AsNoTracking(), s => s.RegionId, r => r.RegionId,
                  (s, r) => new { s.Name, s.SolarSystemId, s.RegionId, Region = r.Name, s.Security })
            .Take(limit * 2)
            .ToListAsync(ct);

        var constellationMatches = new List<PlaceMatch>();
        if (constellations)
        {
            // Known space only, like the regions: a wormhole constellation has nowhere on the map.
            var cq = db.SdeConstellations.AsNoTracking().Where(c => c.RegionId < MaxKnownSpaceRegionId);
            #pragma warning disable CA1311, CA1862 // EF Core translates ToLower and the one-argument Contains to SQL; the culture and StringComparison overloads do not translate.
            cq = constellationIds.Count == 0
                ? cq.Where(c => c.Name.ToLower().Contains(needle))
                : cq.Where(c => c.Name.ToLower().Contains(needle) || constellationIds.Contains(c.ConstellationId));
            #pragma warning restore CA1311, CA1862

            var rows = await cq
                .Join(db.SdeRegions.AsNoTracking(), c => c.RegionId, r => r.RegionId,
                      (c, r) => new { c.Name, c.ConstellationId, c.RegionId, Region = r.Name })
                .Take(limit)
                .ToListAsync(ct);

            constellationMatches = rows.Select(c => new PlaceMatch(
                c.Name, string.Format(MapText.SearchConstellationIn, SdeNames.Region(c.RegionId, c.Region)),
                c.RegionId, 0, c.ConstellationId)).ToList();
        }

        // The jump box ranks by the name it shows, the agent by the English it asked in.
        string Ranked(PlaceMatch p) => shownNames ? p.Label : p.Name;
        var byName = shownNames ? StringComparer.CurrentCulture : StringComparer.OrdinalIgnoreCase;

        return regions
            .Select(r => new PlaceMatch(r.Name, MapText.GoToRegion, r.RegionId, 0))
            .Concat(constellationMatches)
            .Concat(systems.Select(s => new PlaceMatch(
                s.Name, $"{SecurityColors.Rounded(s.Security):F1}  ·  {SdeNames.Region(s.RegionId, s.Region)}",
                s.RegionId, s.SolarSystemId)))
            .OrderByDescending(p => p.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                                 || Ranked(p).StartsWith(q, StringComparison.OrdinalIgnoreCase))
            // Regions, then constellations, then systems at equal rank.
            .ThenBy(p => p.IsRegion ? 0 : p.IsConstellation ? 1 : 2)
            .ThenBy(p => Ranked(p).Length)
            .ThenBy(p => Ranked(p), byName)
            .Take(limit)
            .ToList();
    }

    public async Task<List<RegionSummary>> GetRegionsAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        // Projected to an anonymous type and ordered in memory: EF cannot translate an OrderBy
        // that reads a property off a constructed record, so sorting after the Select throws.
        var rows = await db.SdeRegions.AsNoTracking()
            .Select(r => new
            {
                r.RegionId,
                r.Name,
                r.IsWormhole,
                Systems = db.SdeSolarSystems.Count(s => s.RegionId == r.RegionId),
            })
            .ToListAsync(ct);

        return rows
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r => new RegionSummary(
                r.RegionId, r.Name, r.IsWormhole, r.Systems,
                r.RegionId < MaxKnownSpaceRegionId))
            .ToList();
    }

    /// <summary>
    /// Region-level map of the cluster. Nodes are regions projected top-down from their galactic
    /// position; edges are regions joined by at least one gate. Known space only — see
    /// <see cref="MaxKnownSpaceRegionId"/>.
    /// </summary>
    public async Task<MapGraph> GetUniverseGraphAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        var regions = await db.SdeRegions.AsNoTracking()
            .Where(r => r.RegionId < MaxKnownSpaceRegionId)
            .Select(r => new { r.RegionId, r.Name, r.IsWormhole, r.FactionId, r.X, r.Z })
            .ToListAsync(ct);

        var systemSecurity = await db.SdeSolarSystems.AsNoTracking()
            .GroupBy(s => s.RegionId)
            .Select(g => new { RegionId = g.Key, Avg = g.Average(s => s.Security) })
            .ToDictionaryAsync(g => g.RegionId, g => g.Avg, ct);

        // (X, -Z) is CCP's documented top-down projection; Y is the out-of-plane axis. Negating
        // Z is what puts galactic north at the top of the screen, since screen Y grows downward.
        var nodes = regions.Select(r => new MapNode(
            r.RegionId, r.Name, r.X, -r.Z,
            systemSecurity.GetValueOrDefault(r.RegionId), r.IsWormhole, r.FactionId,
            RegionId: r.RegionId)).ToList();

        var known = nodes.Select(n => n.Id).ToHashSet();

        var links = await db.Database.SqlQueryRaw<LinkRaw>(RegionLinksSql).ToListAsync(ct);

        var edges = links
            .Where(l => known.Contains(l.FromId) && known.Contains(l.ToId))
            .Select(l => new MapEdge(l.FromId, l.ToId))
            .Distinct()
            .ToList();

        return new MapGraph(nodes, edges);
    }

    /// <summary>
    /// What each system offers, for the badges on its box.
    ///
    /// <para>⚠️ Player structures are classified by TYPE, which is all anyone can know about
    /// someone else's structure: ESI publishes a structure's name, owner, position and type, and
    /// nothing about its fitted services. The type is enough for the question that matters most —
    /// what can dock — and it is honest about the rest rather than guessing.</para>
    ///
    /// <para>Structures come from the ones this app has resolved a name for, so a system with a
    /// citadel nobody here has seen shows nothing. Under-reporting, never inventing.</para>
    /// </summary>
    /// <summary>The serviceSlot effect — what makes a module a service module.</summary>
    private const int EffServiceSlot = 6306;

    /// <summary>SDE category 65 — Structure. The same test the non-structure purge uses.</summary>
    private const int StructureCategory = 65;

    /// <summary>Hull groups you can dock at. The other four in the structure category — cyno
    /// beacon, cyno jammer, jump bridge and moon drill — are anchorables, not places to dock.</summary>
    private static readonly string[] DockableGroups = ["Citadel", "Engineering Complex", "Refinery"];

    /// <summary>
    /// What can dock at a hull.
    ///
    /// <para>⚠️ By hull, and there is no attribute for it. An earlier version read the hull's
    /// <c>rigSize</c> on the reasoning that the three Upwell sizes are the docking classes. They
    /// are not: rigSize governs which RIGS fit, and a Sotiyo is size 4 while taking capitals and no
    /// supers. That version told the map a system could dock titans when all it holds is a
    /// Sotiyo.</para>
    ///
    /// <para>Only a Keepstar takes supers and titans; a Fortizar, a Sotiyo and an NPC station take
    /// capitals; every other dockable hull is subcapital. <see cref="Worklist.CapitalDocking"/> holds
    /// the same rule for moving hulls. Matching on the name covers the faction
    /// variants — five faction Fortizars and the Palatine Keepstar — and the whole category is 18
    /// published hulls, so the set this has to be right about is small and enumerable.</para>
    /// </summary>
    private static DockClass DockOf(string hullName, string groupName) =>
          hullName.Contains("Keepstar")      ? DockClass.Super
        : hullName.Contains("Fortizar")
          || hullName.Contains("Sotiyo")     ? DockClass.Capital
        : DockableGroups.Contains(groupName) ? DockClass.Subcap
        : DockClass.None;

    /// <summary>
    /// NPC station services worth badging, by SDE service id.
    ///
    /// <para>⚠️ Reprocessing takes BOTH ids. "Reprocessing Plant" (5) sits at 1,753 systems and
    /// "Refinery" (6) at 405; they are separate services in the SDE and a station with either can
    /// reprocess, so reporting only the rare one would be tidier and wrong.</para>
    /// </summary>
    private static readonly (int[] Ids, SystemServices Service)[] NpcServiceMap =
    [
        ([14],    SystemServices.Manufacturing),  // Factory
        ([15],    SystemServices.Research),       // Laboratory
        ([5, 6],  SystemServices.Reprocessing),   // Reprocessing Plant, Refinery
        ([10, 24],SystemServices.Cloning),        // Cloning, Jump Clone Facility
        ([7],     SystemServices.Market),         // Market
        // Reactions has no NPC equivalent — station services predate them.
    ];

    /// <summary>
    /// Which service a Standup module provides, matched on its name.
    ///
    /// <para>⚠️ Name matching, and the one place in this file that is not attribute-driven. A
    /// service module declares that it OCCUPIES a service slot but nothing about what it does, so
    /// there is no attribute to read. The saving grace is that the set is small, closed and
    /// enumerable: sixteen published modules, all checked against the SDE. Verify with the
    /// serviceSlot effect query if CCP adds one.</para>
    /// </summary>
    private static SystemServices ServiceOfModule(string name) => name switch
    {
        _ when name.Contains("Reactor")       => SystemServices.Reactions,
        _ when name.Contains("Reprocessing")  => SystemServices.Reprocessing,
        _ when name.Contains("Manufacturing")
            || name.Contains("Shipyard")      => SystemServices.Manufacturing,
        _ when name.Contains("Research")
            || name.Contains("Invention")     => SystemServices.Research,
        _ when name.Contains("Cloning")       => SystemServices.Cloning,
        _ when name.Contains("Market")        => SystemServices.Market,
        // Moon drills, cyno generators and jammers are service modules too, and none of them is
        // something you travel to a system for.
        _                                     => SystemServices.None,
    };

    public async Task<Dictionary<int, MapBadges>> GetSystemBadgesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        var badges = new Dictionary<int, MapBadges>();

        void Add(int systemId, DockClass dock, SystemServices services)
        {
            var b = badges.GetValueOrDefault(systemId) ?? new MapBadges(DockClass.None, SystemServices.None);
            badges[systemId] = b with
            {
                // Best wins: a system with a Keepstar and an Astrahus is a Keepstar system.
                Dock     = (DockClass)Math.Max((int)b.Dock, (int)dock),
                Services = b.Services | services,
            };
        }

        // ── NPC stations ─────────────────────────────────────────────────────
        // Every NPC station takes capitals; none takes a super.
        var stations = await db.SdeStations.AsNoTracking()
            .Select(s => new { s.SolarSystemId, s.OperationId })
            .ToListAsync(ct);

        var opServices = (await db.SdeStationOperationServices.AsNoTracking().ToListAsync(ct))
            .GroupBy(o => o.OperationId)
            .ToDictionary(g => g.Key, g => g.Select(o => o.ServiceId).ToHashSet());

        foreach (var st in stations)
        {
            var services = SystemServices.None;
            if (st.OperationId is { } op && opServices.TryGetValue(op, out var ids))
                foreach (var (mapIds, service) in NpcServiceMap)
                    if (mapIds.Any(ids.Contains)) services |= service;

            Add(st.SolarSystemId, DockClass.Capital, services);
        }

        // ── Player structures ────────────────────────────────────────────────
        // ⚠️ Our own table, not the polled one: it carries hand-entered structures ESI will not
        // describe, and its type is what the docking class is read from.
        var hulls = await (
            from t in db.SdeTypes.AsNoTracking()
            join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
            where g.CategoryId == StructureCategory
            select new { t.TypeId, HullName = t.Name, GroupName = g.Name }).ToListAsync(ct);

        var dockOfType = hulls.ToDictionary(h => h.TypeId, h => DockOf(h.HullName, h.GroupName));

        var structures = await db.Structures.AsNoTracking()
            .Where(s => s.TypeId != 0)
            .Select(s => new { s.StructureId, s.SolarSystemId, s.TypeId })
            .ToListAsync(ct);

        var systemOf = structures.ToDictionary(s => s.StructureId, s => s.SolarSystemId);

        foreach (var s in structures)
            if (dockOfType.TryGetValue(s.TypeId, out var dock) && dock != DockClass.None)
                Add(s.SolarSystemId, dock, SystemServices.None);

        // ── Player service modules ───────────────────────────────────────────
        // Two sources, same meaning: what the game reports fitted, and what the user recorded for
        // a structure nobody here can see inside.
        var moduleNames = await (
            from te in db.SdeTypeDogmaEffects.AsNoTracking()
            join t  in db.SdeTypes.AsNoTracking() on te.TypeId equals t.TypeId
            where te.EffectId == EffServiceSlot
            select new { t.TypeId, t.Name }).ToListAsync(ct);

        var serviceOfType = moduleNames.ToDictionary(m => m.TypeId, m => ServiceOfModule(m.Name));

        var fittedFromAssets = await db.EsiAssets.AsNoTracking()
            .Where(a => a.LocationFlag.StartsWith("ServiceSlot"))
            .Select(a => new { a.LocationId, a.TypeId })
            .ToListAsync(ct);

        foreach (var a in fittedFromAssets)
            if (systemOf.TryGetValue(a.LocationId, out var sys)
                && serviceOfType.TryGetValue(a.TypeId, out var svc) && svc != SystemServices.None)
                Add(sys, DockClass.None, svc);

        var fittedByHand = await db.StructureFittings.AsNoTracking()
            .Where(f => f.Band == "Service" && f.TypeId != 0)
            .Select(f => new { f.StructureId, f.TypeId })
            .ToListAsync(ct);

        foreach (var f in fittedByHand)
            if (systemOf.TryGetValue(f.StructureId, out var sys)
                && serviceOfType.TryGetValue(f.TypeId, out var svc) && svc != SystemServices.None)
                Add(sys, DockClass.None, svc);

        return badges;
    }

    /// <summary>
    /// The whole cluster as one map: regions to read when zoomed out, every system when zoomed
    /// in, in a single coordinate space so zooming reveals detail instead of navigating.
    ///
    /// <para>⚠️ Regions are placed at the CENTROID OF THEIR SYSTEMS in CCP's published 2D layout,
    /// not by the galactic (X, -Z) projection <see cref="GetUniverseGraphAsync"/> uses. The two
    /// are different spaces, and mixing them would put a region's box somewhere its own systems
    /// are not. Measured across the 70 known-space regions, region extents in this layout overlap
    /// in only 12 of 2,415 pairs and never by more than 8% of a region's area, so regions still
    /// read as distinct territory — which is what makes the shared space usable.</para>
    ///
    /// <para>Region ids and system ids occupy disjoint ranges, so one overlay dictionary keyed by
    /// node id serves both tiers without collision.</para>
    /// </summary>
    public async Task<MapGraph> GetContinuousGraphAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        var systems = (await (
            from s in db.SdeSolarSystems.AsNoTracking()
            join r in db.SdeRegions.AsNoTracking() on s.RegionId equals r.RegionId
            where s.RegionId < MaxKnownSpaceRegionId && s.X2D != null && s.Y2D != null
            select new
            {
                s.SolarSystemId, s.Name, s.RegionId, s.ConstellationId,
                s.Security, s.IsWormhole, s.FactionId, s.SecurityClass,
                X = s.X2D!.Value, Y = s.Y2D!.Value,
                RegionName = r.Name,
            }).ToListAsync(ct)).ToList();

        var constellationNames = await db.SdeConstellations.AsNoTracking()
            .ToDictionaryAsync(c => c.ConstellationId, c => c.Name, ct);

        // Y negated for the same reason everywhere else: position2D grows northward, screen Y
        // grows downward.
        var systemNodes = systems.Select(s => new MapNode(
            s.SolarSystemId, s.Name, s.X, -s.Y, s.Security, s.IsWormhole, s.FactionId,
            s.SecurityClass, IsOutsideRegion: false, RegionName: s.RegionName,
            ConstellationId: s.ConstellationId,
            ConstellationName: constellationNames.GetValueOrDefault(s.ConstellationId, ""),
            Tier: 1, RegionId: s.RegionId)).ToList();

        var regionMeta = await db.SdeRegions.AsNoTracking()
            .Where(r => r.RegionId < MaxKnownSpaceRegionId)
            .Select(r => new { r.RegionId, r.Name, r.IsWormhole, r.FactionId })
            .ToListAsync(ct);

        var regionNodes = regionMeta
            .Select(r =>
            {
                var members = systems.Where(s => s.RegionId == r.RegionId).ToList();
                if (members.Count == 0) return null;

                return new MapNode(
                    r.RegionId, r.Name,
                    members.Average(s => s.X), -members.Average(s => s.Y),
                    members.Average(s => s.Security), r.IsWormhole, r.FactionId,
                    Tier: 0, RegionId: r.RegionId);
            })
            .OfType<MapNode>()
            .ToList();

        var systemIds = systemNodes.Select(n => n.Id).ToHashSet();
        var regionIds = regionNodes.Select(n => n.Id).ToHashSet();

        var systemLinks = await db.Database.SqlQueryRaw<LinkRaw>(LinkSql).ToListAsync(ct);
        var regionLinks = await db.Database.SqlQueryRaw<LinkRaw>(RegionLinksSql).ToListAsync(ct);

        var edges = regionLinks
            .Where(l => regionIds.Contains(l.FromId) && regionIds.Contains(l.ToId))
            .Select(l => new MapEdge(l.FromId, l.ToId, 0))
            // ⚠️ Lower id first: every gate is listed from both ends, and without this each was an
            // edge twice — drawn twice a frame, and darker than the same gate in a region's view.
            .Concat(systemLinks
                .Where(l => systemIds.Contains(l.FromId) && systemIds.Contains(l.ToId))
                .Select(l => new MapEdge(Math.Min(l.FromId, l.ToId), Math.Max(l.FromId, l.ToId), 1)))
            .Distinct()
            .ToList();

        return new MapGraph([.. regionNodes, .. systemNodes], edges) { IsContinuous = true };
    }

    /// <summary>
    /// One region's systems and the jumps between them, plus the immediate systems just over
    /// each border so the exits are visible rather than dangling.
    /// </summary>
    public async Task<MapGraph> GetRegionGraphAsync(int regionId, CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        var all = await db.Database
            .SqlQueryRaw<LinkRaw>(RegionSystemLinksSql, regionId).ToListAsync(ct);

        var ids = all.SelectMany(l => new[] { l.FromId, l.ToId }).Distinct().ToList();

        var systems = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => ids.Contains(s.SolarSystemId) || s.RegionId == regionId)
            .Join(db.SdeRegions.AsNoTracking(), s => s.RegionId, r => r.RegionId,
                  (s, r) => new { S = s, RegionName = r.Name })
            .ToListAsync(ct);

        // The whole table is ~1,200 rows, so a lookup beats widening the join above.
        var constellationNames = await db.SdeConstellations.AsNoTracking()
            .ToDictionaryAsync(c => c.ConstellationId, c => c.Name, ct);

        var nodes = systems.Select(x => new MapNode(
            x.S.SolarSystemId, x.S.Name,
            // CCP's layout where it exists, otherwise the top-down projection. Mixing the two in
            // one view would be meaningless; verified that no region contains both mapped and
            // unmapped systems, so a given map only ever uses one source.
            //
            // ⚠️ The two sources disagree on the sign of the vertical axis. position2D grows
            // NORTHWARD (Branch and Venal hold the largest Y2D), while the projection's -Z grows
            // SOUTHWARD. Screen Y grows downward, so position2D must be negated to match.
            x.S.X2D ?? x.S.X,
            x.S.Y2D is double y2d ? -y2d : -x.S.Z,
            x.S.Security, x.S.IsWormhole, x.S.FactionId, x.S.SecurityClass,
            IsOutsideRegion: x.S.RegionId != regionId,
            RegionName: x.RegionName,
            ConstellationId: x.S.ConstellationId,
            ConstellationName: constellationNames.GetValueOrDefault(x.S.ConstellationId, ""),
            RegionId: x.S.RegionId)).ToList();

        var present = nodes.Select(n => n.Id).ToHashSet();
        var edges = all
            .Where(l => present.Contains(l.FromId) && present.Contains(l.ToId))
            .Select(l => new MapEdge(l.FromId, l.ToId))
            .ToList();

        return new MapGraph(PlaceGateways(nodes, edges), edges);
    }

    /// <summary>
    /// Moves each out-of-region system from its true position to just outside the border system
    /// it connects to.
    ///
    /// Their real coordinates can be most of a region away, and since the view is framed to fit
    /// every node, one distant neighbour is enough to squash the region under inspection into a
    /// corner. Keeping the true <em>direction</em> but replacing the true distance with roughly
    /// one system's spacing preserves the sense of which way the exit leads while letting the
    /// region fill the canvas — the same thing dotlan does with its grey border boxes.
    /// </summary>
    private static List<MapNode> PlaceGateways(List<MapNode> nodes, List<MapEdge> edges)
    {
        var insideIds = nodes.Where(n => !n.IsOutsideRegion).Select(n => n.Id).ToHashSet();
        var outside   = nodes.Where(n => n.IsOutsideRegion).ToList();
        if (outside.Count == 0) return nodes;

        var byId = nodes.ToDictionary(n => n.Id);

        // Typical distance between neighbouring systems in this region, used as the offset so
        // the boxes sit a natural jump away at any region's scale.
        var intra = edges
            .Where(e => insideIds.Contains(e.FromId) && insideIds.Contains(e.ToId))
            .Select(e => Distance(byId[e.FromId], byId[e.ToId]))
            .Where(d => d > 0)
            .OrderBy(d => d)
            .ToList();

        var step = intra.Count > 0
            ? intra[intra.Count / 2] * 1.3
            : Spread(nodes.Where(n => !n.IsOutsideRegion)) * 0.25;
        if (step <= 0) step = 1;

        // Anchor each gateway to the border system(s) it actually connects to.
        var anchors = outside.ToDictionary(
            n => n.Id,
            n => edges
                .Where(e => e.FromId == n.Id || e.ToId == n.Id)
                .Select(e => e.FromId == n.Id ? e.ToId : e.FromId)
                .Where(insideIds.Contains)
                .Select(id => byId[id])
                .ToList());

        var insideNodes = nodes.Where(n => !n.IsOutsideRegion).ToList();
        var cx = insideNodes.Average(n => n.X);
        var cy = insideNodes.Average(n => n.Y);

        var moved  = new Dictionary<int, MapNode>();
        var taken  = new List<(double X, double Y)>();
        var clear  = step * 0.85;

        foreach (var group in outside.GroupBy(n => string.Join(",", anchors[n.Id]
                                                   .Select(a => a.Id).OrderBy(i => i))))
        {
            var anchorList = anchors[group.First().Id];
            if (anchorList.Count == 0) continue;   // unreachable from this region; leave it be

            var ax = anchorList.Average(a => a.X);
            var ay = anchorList.Average(a => a.Y);

            // Bearing blends where the neighbour really lies with "away from the middle of the
            // region". True bearing alone regularly pointed along the border and dropped the box
            // onto another system.
            var placed = group
                .Select(n => (Node: n, Angle: Bearing(n, ax, ay, cx, cy)))
                .OrderBy(x => x.Angle)
                .ToList();

            // Several regions can share one border system, so fan out anything too close.
            const double minGap = 0.55;   // radians, ~31 degrees
            for (var i = 1; i < placed.Count; i++)
                if (placed[i].Angle - placed[i - 1].Angle < minGap)
                    placed[i] = (placed[i].Node, placed[i - 1].Angle + minGap);

            foreach (var (node, angle) in placed)
            {
                // Look for somewhere with room, preferring the truthful bearing and only
                // rotating away from it when the whole ray stays blocked — which happens in
                // dense regions like Domain, where pushing straight out just meets more systems.
                var best      = (X: ax + Math.Cos(angle) * step, Y: ay + Math.Sin(angle) * step);
                var bestClear = double.MinValue;

                foreach (var offset in AngleOffsets)
                {
                    var a = angle + offset;
                    var found = false;

                    for (var mult = 1.0; mult <= 3.0; mult += 0.2)
                    {
                        var x = ax + Math.Cos(a) * step * mult;
                        var y = ay + Math.Sin(a) * step * mult;

                        var room = Math.Min(
                            insideNodes.Min(s => Hypot(s.X - x, s.Y - y)),
                            taken.Count == 0 ? double.MaxValue
                                             : taken.Min(t => Hypot(t.X - x, t.Y - y)));

                        if (room > bestClear) { bestClear = room; best = (x, y); }
                        if (room >= clear)    { found = true; break; }
                    }

                    if (found) break;
                }

                taken.Add(best);
                moved[node.Id] = node with { X = best.X, Y = best.Y };
            }
        }

        return nodes.Select(n => moved.GetValueOrDefault(n.Id, n)).ToList();
    }

    /// <summary>Rotations tried when the preferred bearing is blocked, nearest first so the
    /// placement stays as close to the true direction as the space allows.</summary>
    private static readonly double[] AngleOffsets =
        [0, 0.35, -0.35, 0.7, -0.7, 1.05, -1.05, 1.4, -1.4];

    /// <summary>Direction to push a gateway: mostly where the neighbouring region actually is,
    /// nudged away from the region's centre so the box lands outside rather than among the
    /// systems.</summary>
    private static double Bearing(MapNode gate, double ax, double ay, double cx, double cy)
    {
        var (tx, ty) = Normalize(gate.X - ax, gate.Y - ay);
        var (ox, oy) = Normalize(ax - cx, ay - cy);
        var x = tx + ox * 0.6;
        var y = ty + oy * 0.6;
        if (Hypot(x, y) < 1e-9) { x = ox; y = oy; }
        if (Hypot(x, y) < 1e-9) { x = 0;  y = -1; }   // degenerate: send it north
        return Math.Atan2(y, x);
    }

    private static (double X, double Y) Normalize(double x, double y)
    {
        var len = Hypot(x, y);
        return len < 1e-9 ? (0, 0) : (x / len, y / len);
    }

    private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    private static double Distance(MapNode a, MapNode b) => Math.Sqrt(
        (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>Largest axis of a node set's bounding box; 0 when there is nothing to measure.</summary>
    private static double Spread(IEnumerable<MapNode> nodes)
    {
        var list = nodes.ToList();
        if (list.Count < 2) return 0;
        return Math.Max(list.Max(n => n.X) - list.Min(n => n.X),
                        list.Max(n => n.Y) - list.Min(n => n.Y));
    }

    // ── Overlay data ─────────────────────────────────────────────────────────

    private sealed class CountRaw
    {
        public int Key   { get; set; }
        public int Total { get; set; }
    }

    /// <summary>
    /// Killmails per system (or per region) over the last <paramref name="days"/> days, from our
    /// own stored kills, optionally split into ships and pods.
    ///
    /// This is the accurate source for ship and pod kills, and CCP's system_kills counter is
    /// not. That endpoint is documented as "the last hour ending at Last-Modified", but it
    /// demonstrably re-reports the same kills across consecutive hourly snapshots — one system on
    /// 2026-08-03 had one burst of 14 ship kills inside hour 15, reported as 12 at 15:44 and a
    /// further 15 at 16:44, summing to 31 for a day zKillboard and our own killmails both put
    /// at 18. Any multi-hour total built from those snapshots is therefore inflated, roughly
    /// doubled, and no fixed divisor corrects it.
    ///
    /// The trade here is coverage rather than accuracy: a loss nobody publishes never reaches
    /// zKillboard, so this undercounts where CCP's counter would not — chiefly solo high-sec
    /// losses to NPCs. Measured against CCP's own figure once its overlap is accounted for,
    /// that gap runs around 17%.
    /// </summary>
    public async Task<Dictionary<int, int>> GetKillCountsAsync(
        int days, bool byRegion, KillKind kind = KillKind.All, CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        // KillMailTime is a DateTimeOffset, which SQLite cannot compare in a LINQ Where — EF
        // throws "could not be translated". The stored format is sortable, so compare as text.
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);

        // Built into a variable rather than interpolated at the call: SqlQueryRaw warns (EF1002)
        // on an interpolated argument. The only interpolated part is a compile-time constant.
        var sql = KillCountSql(byRegion, kind);

        var rows = await db.Database
            .SqlQueryRaw<CountRaw>(sql, cutoff)
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.Key, r => r.Total);
    }

    /// <summary>
    /// NPC station count per system (or per region).
    ///
    /// Region comes from joining through the solar system rather than from
    /// <c>SdeStations.RegionId</c>. That column is populated now — by the importer, and by a
    /// startup repair for databases imported before the fix — but the join is kept because it
    /// is correct whatever state the column is in. Reading it directly is what made the
    /// original bug invisible: a zero there is a legitimate-looking id, so grouping on it
    /// returned an empty result instead of failing.
    /// </summary>
    public async Task<Dictionary<int, int>> GetStationCountsAsync(
        bool byRegion, CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();
        var q = db.SdeStations.AsNoTracking();

        if (!byRegion)
            return await q.GroupBy(s => s.SolarSystemId)
                          .Select(g => new { g.Key, Total = g.Count() })
                          .ToDictionaryAsync(g => g.Key, g => g.Total, ct);

        return await q.Join(db.SdeSolarSystems.AsNoTracking(),
                            st => st.SolarSystemId, s => s.SolarSystemId, (st, s) => s.RegionId)
                      .GroupBy(rid => rid)
                      .Select(g => new { g.Key, Total = g.Count() })
                      .ToDictionaryAsync(g => g.Key, g => g.Total, ct);
    }

    /// <summary>
    /// Player-owned structures per system or region, as far as this app knows them: the names
    /// cache only holds structures we have actually seen through an authenticated request, so
    /// this is a floor, not a census. Unlike NPC stations, which the SDE lists in full.
    /// </summary>
    public async Task<Dictionary<int, int>> GetPlayerStructureCountsAsync(
        bool byRegion, CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();
        var q = db.EsiStructureNames.AsNoTracking().Where(s => s.SolarSystemId > 0);

        if (!byRegion)
            return await q.GroupBy(s => s.SolarSystemId)
                          .Select(g => new { g.Key, Total = g.Count() })
                          .ToDictionaryAsync(g => g.Key, g => g.Total, ct);

        return await q.Join(db.SdeSolarSystems.AsNoTracking(),
                            st => st.SolarSystemId, s => s.SolarSystemId, (st, s) => s.RegionId)
                      .GroupBy(rid => rid)
                      .Select(g => new { g.Key, Total = g.Count() })
                      .ToDictionaryAsync(g => g.Key, g => g.Total, ct);
    }

    /// <summary>
    /// Averages a per-system value up to its region, for showing a system-level measure on the
    /// universe map. Only systems present in the input count toward the average, so a region
    /// where most systems have no reading is not dragged down by treating absent as zero.
    /// </summary>
    public async Task<Dictionary<int, double>> GetRegionAveragesAsync(
        IReadOnlyDictionary<int, double> bySystem, CancellationToken ct = default)
    {
        if (bySystem.Count == 0) return [];

        using var db = dbFactory.CreateDbContext();
        var regionOf = await db.SdeSolarSystems.AsNoTracking()
            .Select(s => new { s.SolarSystemId, s.RegionId })
            .ToDictionaryAsync(s => s.SolarSystemId, s => s.RegionId, ct);

        return bySystem
            .Where(kv => regionOf.ContainsKey(kv.Key))
            .GroupBy(kv => regionOf[kv.Key])
            .ToDictionary(g => g.Key, g => g.Average(kv => kv.Value));
    }

    /// <summary>
    /// Totals a per-system count up to its region, for showing system activity on the universe
    /// map. Summed rather than averaged — a region's activity is what happened across all of
    /// it, unlike an index, which only makes sense as an average.
    /// </summary>
    public async Task<Dictionary<int, int>> GetRegionSumsAsync(
        IReadOnlyDictionary<int, int> bySystem, CancellationToken ct = default)
    {
        if (bySystem.Count == 0) return [];

        using var db = dbFactory.CreateDbContext();
        var regionOf = await db.SdeSolarSystems.AsNoTracking()
            .Select(s => new { s.SolarSystemId, s.RegionId })
            .ToDictionaryAsync(s => s.SolarSystemId, s => s.RegionId, ct);

        return bySystem
            .Where(kv => regionOf.ContainsKey(kv.Key))
            .GroupBy(kv => regionOf[kv.Key])
            .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value));
    }

    /// <summary>
    /// Celestials of one kind per system, or summed per region. Kind: 0 planet, 1 moon,
    /// 2 stargate, 3 asteroid belt, 4 star.
    /// </summary>
    public async Task<Dictionary<int, int>> GetCelestialCountsAsync(
        int kind, bool byRegion, CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();
        var q = db.SdeCelestials.AsNoTracking().Where(c => c.Kind == kind);

        if (!byRegion)
            return await q.GroupBy(c => c.SolarSystemId)
                          .Select(g => new { g.Key, Total = g.Count() })
                          .ToDictionaryAsync(g => g.Key, g => g.Total, ct);

        return await q.Join(db.SdeSolarSystems.AsNoTracking(),
                            c => c.SolarSystemId, s => s.SolarSystemId, (c, s) => s.RegionId)
                      .GroupBy(rid => rid)
                      .Select(g => new { g.Key, Total = g.Count() })
                      .ToDictionaryAsync(g => g.Key, g => g.Total, ct);
    }

    /// <summary>
    /// Players reported in each system by the intel channels.
    ///
    /// <paramref name="includeObsolete"/> is the difference between two questions. False asks
    /// "who is there now": only sightings nothing has superseded, which is what the live
    /// overlay wants. True asks "where has anyone been reported": every sighting in the window
    /// including the retired ones, which traces the path a gang took as it was called through
    /// system after system.
    ///
    /// <para>A count is of people, not of reports: every hostile pilot named in the window once,
    /// however many reports named them, and of the pilots counted but not named, the most any one
    /// report gave — the same "+5" reposted by three scouts is five, not fifteen. A region counts
    /// its named pilots once across all its systems. Friendlies — the user's own characters,
    /// corporations and alliances, and anyone set to positive standing — are not counted.</para>
    /// </summary>
    public async Task<Dictionary<int, int>> GetIntelCountsAsync(
        int minutes, bool includeObsolete, bool byRegion, CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        // ReportedAt is an ISO-8601 string, sortable, and compared as text for the same reason
        // killmail times are — SQLite cannot translate a DateTimeOffset comparison.
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-minutes)
            .UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");

        // Sightings only: a clear is a row in the same table and counts nobody.
        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var q = db.IntelReports.AsNoTracking()
            .Where(r => r.Kind == IntelReportKind.Sighting && string.Compare(r.ReportedAt, cutoff) >= 0);
        #pragma warning restore CA1309

        if (!includeObsolete) q = q.Where(r => !r.Obsolete);

        var reports = await q.Select(r => new { r.Id, r.SystemId, r.PlayerCount }).ToListAsync(ct);
        if (reports.Count == 0) return [];
        var named = await q.Join(db.IntelReportCharacters.AsNoTracking(), r => r.Id, c => c.IntelReportId,
                                 (r, c) => new { c.IntelReportId, c.CharacterId })
                           .ToListAsync(ct);

        // Friendlies, by character and by what they fly for.
        var friends  = await LiveIntelService.FriendlyAsync(db, ct);
        var pilotIds = named.Select(n => n.CharacterId).Distinct().ToList();
        var flyFor   = pilotIds.Count == 0 ? [] : await db.CharacterAffiliations.AsNoTracking()
            .Where(a => pilotIds.Contains(a.CharacterId))
            .ToDictionaryAsync(a => a.CharacterId, a => (a.CorporationId, a.AllianceId), ct);
        bool Friendly(long id) =>
            friends.Characters.Contains(id)
            || (flyFor.TryGetValue(id, out var a)
                && ((a.CorporationId > 0 && friends.Corporations.Contains(a.CorporationId))
                    || (a.AllianceId > 0 && friends.Alliances.Contains(a.AllianceId))));

        var namedIn = named.GroupBy(n => n.IntelReportId).ToDictionary(g => g.Key, g => g.Select(x => x.CharacterId).ToList());
        var region  = byRegion
            ? await db.SdeSolarSystems.AsNoTracking()
                .Where(s => reports.Select(r => r.SystemId).Distinct().Contains(s.SolarSystemId))
                .ToDictionaryAsync(s => s.SolarSystemId, s => s.RegionId, ct)
            : null;

        // Per system: the most unnamed any one report gave. Per place (system or region): the
        // distinct hostile pilots named, plus those.
        var unnamed = reports.GroupBy(r => r.SystemId).ToDictionary(
            g => g.Key,
            g => g.Max(r => Math.Max(0, r.PlayerCount - (namedIn.GetValueOrDefault(r.Id)?.Count ?? 0))));
        int PlaceOf(int systemId) => region is null ? systemId : region.GetValueOrDefault(systemId);

        var result = new Dictionary<int, int>();
        foreach (var place in reports.GroupBy(r => PlaceOf(r.SystemId)))
        {
            if (place.Key == 0) continue;
            var pilots = place.SelectMany(r => namedIn.GetValueOrDefault(r.Id) ?? []).Distinct().Count(id => !Friendly(id));
            var extra  = place.Select(r => r.SystemId).Distinct().Sum(s => unnamed[s]);
            if (pilots + extra > 0) result[place.Key] = pilots + extra;
        }
        return result;
    }

    /// <summary>
    /// Planetary power or workforce, pooled per system or summed per region. Both are produced
    /// per planet but pooled per system — the pool is what sovereignty upgrades draw on — so
    /// the system total is the meaningful figure, not the per-planet one.
    ///
    /// Reads zero everywhere until an SDE import has run since planetary resources were added.
    /// </summary>
    public async Task<Dictionary<int, int>> GetProductionTotalsAsync(
        bool workforce, bool byRegion, CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        // Joined through the celestial rather than trusting the resource row to know its system:
        // SdePlanetResources is keyed by planet id alone.
        var q = db.SdePlanetResources.AsNoTracking()
            .Join(db.SdeCelestials.AsNoTracking().Where(c => c.Kind == 0),
                  r => r.PlanetId, c => c.ItemId,
                  (r, c) => new { c.SolarSystemId, Value = workforce ? r.Workforce : r.Power });

        if (!byRegion)
            return await q.GroupBy(x => x.SolarSystemId)
                          .Select(g => new { g.Key, Total = g.Sum(x => x.Value) })
                          .Where(g => g.Total > 0)
                          .ToDictionaryAsync(g => g.Key, g => g.Total, ct);

        return await q.Join(db.SdeSolarSystems.AsNoTracking(),
                            x => x.SolarSystemId, s => s.SolarSystemId,
                            (x, s) => new { s.RegionId, x.Value })
                      .GroupBy(x => x.RegionId)
                      .Select(g => new { g.Key, Total = g.Sum(x => x.Value) })
                      .Where(g => g.Total > 0)
                      .ToDictionaryAsync(g => g.Key, g => g.Total, ct);
    }

    public sealed record SystemDetail(
        int    SystemId,
        string Name,
        double Security,
        string SecurityClass,
        string Constellation,
        string Region,
        int    RegionId,
        int    Gates,
        int    Stations,
        int    Planets,
        int    Moons,
        int    ConstellationId = 0);

    public async Task<SystemDetail?> GetSystemDetailAsync(int systemId, CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        var s = await db.SdeSolarSystems.AsNoTracking()
            .FirstOrDefaultAsync(x => x.SolarSystemId == systemId, ct);
        if (s is null) return null;

        var constellation = await db.SdeConstellations.AsNoTracking()
            .Where(c => c.ConstellationId == s.ConstellationId)
            .Select(c => c.Name).FirstOrDefaultAsync(ct) ?? "";
        var region = await db.SdeRegions.AsNoTracking()
            .Where(r => r.RegionId == s.RegionId)
            .Select(r => r.Name).FirstOrDefaultAsync(ct) ?? "";

        var gates    = await db.SdeStargates.AsNoTracking().CountAsync(g => g.SolarSystemId == systemId, ct);
        var stations = await db.SdeStations.AsNoTracking().CountAsync(x => x.SolarSystemId == systemId, ct);

        // Kind: 0 planet, 1 moon, 2 stargate.
        var celestials = await db.SdeCelestials.AsNoTracking()
            .Where(c => c.SolarSystemId == systemId && c.Kind < 2)
            .GroupBy(c => c.Kind)
            .Select(g => new { g.Key, Total = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Total, ct);

        return new SystemDetail(
            s.SolarSystemId, s.Name, s.Security, s.SecurityClass,
            constellation, region, s.RegionId, gates, stations,
            celestials.GetValueOrDefault(0), celestials.GetValueOrDefault(1),
            ConstellationId: s.ConstellationId);
    }

    // ── System view ──────────────────────────────────────────────────────────

    public sealed record NeighbourRow(int SystemId, string Name, double Security, string RegionName, bool OutOfRegion);
    public sealed record StationRow(long StationId, string Name, string TypeName);
    public sealed record StructureRow(long StructureId, string Name, string TypeName, string Owner, string NearestCelestial);
    public sealed record CelestialRow(string Kind, int Count);
    public sealed record KillRow(int KillMailId, DateTimeOffset When, string ShipName, string VictimName);

    public sealed record SystemView(
        SystemDetail                  Detail,
        IReadOnlyList<NeighbourRow>   Neighbours,
        IReadOnlyList<StationRow>     Stations,
        IReadOnlyList<StructureRow>   Structures,
        IReadOnlyList<CelestialRow>   Celestials,
        IReadOnlyList<KillRow>        RecentKills);

    /// <summary>
    /// Everything the system page shows that comes from the SDE and our own stored data.
    /// Statistics (sovereignty, indices, activity) are layered on by the caller, which already
    /// holds the map-stats service.
    /// </summary>
    public async Task<SystemView?> GetSystemViewAsync(int systemId, CancellationToken ct = default)
    {
        var detail = await GetSystemDetailAsync(systemId, ct);
        if (detail is null) return null;

        using var db = dbFactory.CreateDbContext();

        var homeRegion = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => s.SolarSystemId == systemId)
            .Select(s => s.RegionId).FirstOrDefaultAsync(ct);

        // Neighbours come from the same gate self-join the maps use.
        var neighbourIds = await db.Database.SqlQueryRaw<LinkRaw>(NeighbourSql, systemId).ToListAsync(ct);
        var ids = neighbourIds.Select(l => l.ToId).Distinct().ToList();

        var neighbours = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => ids.Contains(s.SolarSystemId))
            .Join(db.SdeRegions.AsNoTracking(), s => s.RegionId, r => r.RegionId,
                  (s, r) => new { s.SolarSystemId, s.Name, s.Security, s.RegionId, RegionName = r.Name })
            .ToListAsync(ct);

        var stations = await db.SdeStations.AsNoTracking()
            .Where(s => s.SolarSystemId == systemId)
            .Join(db.SdeTypes.AsNoTracking(), s => s.StationTypeId, t => t.TypeId,
                  (s, t) => new { s.StationId, s.Name, TypeName = t.Name })
            .ToListAsync(ct);

        var structures = await db.EsiStructureNames.AsNoTracking()
            .Where(s => s.SolarSystemId == systemId)
            .ToListAsync(ct);

        var typeNames = await db.SdeTypes.AsNoTracking()
            .Where(t => structures.Select(s => s.TypeId).Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

        var ownerIds = structures.SelectMany(s => new[] { s.OwnerId, s.AllianceId })
                                 .Where(id => id > 0).Distinct().ToList();
        var ownerNames = await db.UniverseNames.AsNoTracking()
            .Where(n => ownerIds.Contains(n.EntityId))
            .ToDictionaryAsync(n => n.EntityId, n => n.Name, ct);

        var celestials = await db.SdeCelestials.AsNoTracking()
            .Where(c => c.SolarSystemId == systemId)
            .GroupBy(c => c.Kind)
            .Select(g => new { Kind = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var kills = await db.Database.SqlQueryRaw<KillRaw>(RecentKillsSql, systemId).ToListAsync(ct);

        return new SystemView(
            detail,
            neighbours
                .Select(n => new NeighbourRow(n.SolarSystemId, n.Name, n.Security, n.RegionName,
                                              n.RegionId != homeRegion))
                .OrderBy(n => n.Name).ToList(),
            stations.Select(s => new StationRow(s.StationId, s.Name, s.TypeName))
                    .OrderBy(s => s.Name).ToList(),
            structures.Select(s => new StructureRow(
                    s.StructureId,
                    string.IsNullOrEmpty(s.Name) ? $"Structure {s.StructureId}" : s.Name,
                    typeNames.GetValueOrDefault(s.TypeId, "Unknown type"),
                    ownerNames.GetValueOrDefault(s.AllianceId > 0 ? s.AllianceId : s.OwnerId, ""),
                    s.NearestCelestial))
                .OrderBy(s => s.Name).ToList(),
            celestials.Select(c => new CelestialRow(
                    c.Kind switch { 0 => "Planets", 1 => "Moons", 2 => "Stargates", _ => "Other" },
                    c.Count))
                .OrderBy(c => c.Kind).ToList(),
            kills.Select(k => new KillRow(
                    k.KillMailId,
                    DateTimeOffset.TryParse(k.KillMailTime, out var t) ? t : default,
                    k.ShipName ?? "Unknown ship",
                    k.VictimName ?? "NPC"))
                .ToList());
    }

    private sealed class KillRaw
    {
        public int     KillMailId   { get; set; }
        public string  KillMailTime { get; set; } = "";
        public string? ShipName     { get; set; }
        public string? VictimName   { get; set; }
    }

    private const string NeighbourSql = $$"""
        SELECT DISTINCT a."SolarSystemId" AS "FromId", b."SolarSystemId" AS "ToId"
        FROM "SdeStargates" a
        JOIN "SdeStargates" b ON b."StargateId" = a."DestinationStargateId"
        WHERE a."SolarSystemId" = {0}
        """;

    private const string RecentKillsSql = """
        SELECT k."KillMailId", CAST(k."KillMailTime" AS TEXT) AS "KillMailTime",
               t."Name" AS "ShipName", u."Name" AS "VictimName"
        FROM "KillMailDetails" k
        LEFT JOIN "SdeTypes"      t ON t."TypeId"   = k."VictimShipTypeId"
        LEFT JOIN "UniverseNames" u ON u."EntityId" = k."VictimCharId"
        WHERE k."SolarSystemId" = {0}
        ORDER BY k."KillMailTime" DESC
        LIMIT 25
        """;

    public sealed record RegionDetail(
        int    RegionId,
        string Name,
        int    Systems,
        int    Constellations,
        int    Stations,
        double AvgSecurity,
        int    Gateways);

    public async Task<RegionDetail?> GetRegionDetailAsync(int regionId, CancellationToken ct = default)
    {
        using var db = dbFactory.CreateDbContext();

        var r = await db.SdeRegions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.RegionId == regionId, ct);
        if (r is null) return null;

        var systems = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => s.RegionId == regionId)
            .Select(s => s.Security).ToListAsync(ct);

        var constellations = await db.SdeConstellations.AsNoTracking()
            .CountAsync(c => c.RegionId == regionId, ct);

        // Via the system, not SdeStations.RegionId — see GetStationCountsAsync.
        var stations = await db.SdeStations.AsNoTracking()
            .Join(db.SdeSolarSystems.AsNoTracking(),
                  st => st.SolarSystemId, s => s.SolarSystemId, (st, s) => s.RegionId)
            .CountAsync(rid => rid == regionId, ct);

        var gateways = await db.Database
            .SqlQueryRaw<CountRaw>(RegionGatewayCountSql, regionId).FirstOrDefaultAsync(ct);

        return new RegionDetail(
            r.RegionId, r.Name, systems.Count, constellations, stations,
            systems.Count > 0 ? systems.Average() : 0,
            gateways?.Total ?? 0);
    }
}
