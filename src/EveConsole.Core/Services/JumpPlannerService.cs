using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>A hull that can light a jump drive, with what the drive costs to use.</summary>
/// <param name="FatigueShare">How much of a jump's distance counts towards its pilot's fatigue.</param>
public sealed record JumpShip(
    int    TypeId,
    string Name,
    double BaseRangeLy,
    double FuelPerLy,
    int    FuelTypeId,
    string FuelTypeName,
    double FatigueShare = 1)
{
    /// <summary>The hull and its isotope as the interface names them; Name and FuelTypeName stay
    /// English.</summary>
    public string Label     => SdeNames.Type(TypeId, Name);
    public string FuelLabel => SdeNames.Type(FuelTypeId, FuelTypeName);

    public override string ToString() => Label;
}

/// <summary>One of the user's characters as a jump route starts from them: their fatigue as the game last told it, and the two skills.</summary>
/// <param name="FatigueEnds">When it will have run down, or null when they have none or it isn't known.</param>
/// <param name="ReadyAt">When their drive can be used again after the last jump.</param>
/// <param name="ReadAt">When this was read, or null when it never was.</param>
/// <param name="JumpDriveCalibration">The skill's level, 0 when it isn't trained, or null when their skills aren't known.</param>
public sealed record JumpPilot(
    long Id, string Name, DateTimeOffset? FatigueEnds, DateTimeOffset? ReadyAt, DateTimeOffset? ReadAt,
    int? JumpDriveCalibration, int? JumpFuelConservation)
{
    public JumpState StateAt(DateTimeOffset now) => new(Left(FatigueEnds, now), Left(ReadyAt, now));

    private static TimeSpan Left(DateTimeOffset? until, DateTimeOffset now) => until > now ? until.Value - now : TimeSpan.Zero;
}

/// <summary>
/// Which systems a route is allowed to stop in. The endpoints are never filtered — you jump
/// from where you are — only the midpoints chosen for you.
/// </summary>
public enum JumpMidpoints
{
    /// <summary>Anywhere a jump drive can go.</summary>
    Any,

    /// <summary>Only systems with an NPC station, so the ship can dock between jumps.</summary>
    StationSystems,

    /// <summary>Systems with a known Fortizar or Keepstar — the structures big enough to dock a
    /// capital and worth staging out of. Between <see cref="StationSystems"/> and
    /// <see cref="KeepstarSystems"/> in strictness, and a subset of the former.</summary>
    CitadelSystems,

    /// <summary>Only systems with a known Keepstar. A subset of <see cref="CitadelSystems"/>,
    /// and usually collapses the route to one path.</summary>
    KeepstarSystems,
}

/// <summary>A system a jump drive reaches from where it is, and how far it is.</summary>
public sealed record JumpRangeSystem(int Id, string Name, string Region, int RegionId, double Security, double Ly)
{
    public string Label       => SdeNames.SolarSystem(Id, Name);
    public string RegionLabel => SdeNames.Region(RegionId, Region);
}

/// <summary>Everything in range of one system, or why nothing can be.</summary>
public sealed record JumpRangeResult(double RangeLy, IReadOnlyList<JumpRangeSystem> Systems, string? Problem);

/// <summary>One jump in a planned route.</summary>
public sealed record JumpLeg(
    int    FromSystemId,
    string FromSystem,
    string FromRegion,
    int    FromRegionId,
    double FromSecurity,
    int    ToSystemId,
    string ToSystem,
    string ToRegion,
    int    ToRegionId,
    double ToSecurity,
    double DistanceLy,
    double Fuel);

/// <summary>A system's place on CCP's 2D map layout, already flipped for screen coordinates.</summary>
public sealed record MapPoint(int Id, double X, double Y, double Security);

/// <summary>A system that could replace a midpoint, with how far it is either side of it.</summary>
public sealed record JumpAlternative(
    int Id, string Name, string Region, double Security,
    double InLy, double OutLy, double MapX, double MapY, int RegionId = 0)
{
    /// <summary>The system as the interface names it; Name and Region stay English.</summary>
    public string Label  => SdeNames.SolarSystem(Id, Name);
    public string Detail => string.Format(MapText.AlternativeDetail, SdeNames.Region(RegionId, Region), InLy, OutLy);
    public override string ToString() => Label;
}

public sealed record JumpRoute(
    IReadOnlyList<JumpLeg> Legs,
    double TotalDistanceLy,
    double TotalFuel,
    string FuelTypeName,
    double MaxRangeLy,
    string? Problem = null)
{
    public bool Ok => Problem is null && Legs.Count > 0;
}

/// <summary>
/// Plans capital jump routes: which systems to jump through, how far each leg is, and what it
/// costs in isotopes.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public sealed class JumpPlannerService
{
    /// <summary>Metres in a light year. Positions in the SDE are metres.</summary>
    private const double MetresPerLightYear = 9.4607304725808e15;

    /// <summary>Jump Drive Calibration: +20% range per level, so level 5 doubles the hull's range.</summary>
    private const double RangePerJdcLevel = 0.20;

    /// <summary>Jump Fuel Conservation: -10% isotopes per level.</summary>
    private const double FuelSavedPerJfcLevel = 0.10;

    /// <summary>
    /// A jump drive cannot enter high security space. EVE displays security rounded to one
    /// decimal, so 0.45 already reads as 0.5 and is closed to capitals — the cut is on the
    /// displayed value, not the raw one.
    /// </summary>
    private const double HighSecFloor = 0.45;

    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    public JumpPlannerService(IDbContextFactory<AppDbContext> dbFactory) => _dbFactory = dbFactory;

    // Dogma attributes describing a jump drive.
    private const int AttrJumpRange    = 867;   // base range, light years
    private const int AttrFuelPerLy    = 868;   // isotopes consumed per light year
    private const int AttrFuelTypeId   = 866;   // which isotope
    private const int AttrFatigueShare = 1971;  // the share of a jump that counts as fatigue; absent where all of it does

    private const int JumpDriveCalibrationId = 21611, JumpFuelConservationId = 21610;

    private sealed record Node(int Id, string Name, string Region, int RegionId, double Security, double X, double Y, double Z);

    /// <summary>
    /// The three Jove regions — UUA-F4, J7HZ-F and A821-A — 230 systems no stargate reaches and
    /// no player has ever entered. They read as ordinary null sec in the SDE, so nothing else
    /// filters them out.
    ///
    /// <para>⚠️ Listed by id rather than derived from "no gate leaves the region", because
    /// Pochven matches that test too: equally gate-isolated, but reached by filament. The
    /// difference is not present in the topology. Faction will not serve either — J7HZ-F and
    /// A821-A are flagged Jove Empire, UUA-F4 carries no faction at all.</para>
    ///
    /// <para>The universe map deliberately still draws them: showing space that exists but
    /// cannot be reached is honest cartography. Routing through it is not.</para>
    /// </summary>
    private static readonly HashSet<int> JoveRegionIds = [10_000_004, 10_000_017, 10_000_019];

    /// <summary>
    /// Pochven and Yasna Zakh (Zarzakh): null-sec by their security, but no cynosural field can
    /// be lit in either, so a jump drive can never land there. Without this the planner took
    /// both for ordinary null sec.
    /// </summary>
    private static readonly HashSet<int> NoCynoRegionIds = [10_000_070, 10_001_000];

    private List<Node>? _systems;
    private Dictionary<int, MapPoint>? _mapPoints;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static double MaxRange(double baseRangeLy, int jdcLevel) =>
        baseRangeLy * (1.0 + RangePerJdcLevel * Math.Clamp(jdcLevel, 0, 5));

    public static double FuelFor(double distanceLy, double fuelPerLy, int jfcLevel) =>
        distanceLy * fuelPerLy * (1.0 - FuelSavedPerJfcLevel * Math.Clamp(jfcLevel, 0, 5));

    /// <summary>Hulls with a jump drive, cheapest range first. Structures are excluded — a
    /// jump bridge carries the same attributes but is not something you fly.</summary>
    public async Task<List<JumpShip>> GetShipsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var attrs = await (
            from a in db.SdeTypeDogmaAttributes.AsNoTracking()
            where a.AttributeId == AttrJumpRange
               || a.AttributeId == AttrFuelPerLy
               || a.AttributeId == AttrFuelTypeId
               || a.AttributeId == AttrFatigueShare
            select new { a.TypeId, a.AttributeId, a.Value }).ToListAsync(ct);

        var byType = attrs.GroupBy(a => a.TypeId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(x => x.AttributeId, x => x.Value));

        var typeIds = byType.Keys.ToList();

        // Category 6 is Ships. The same attributes appear on Ansiblex and Jump Bridge
        // structures, which would otherwise show up in the picker.
        var ships = await (
            from t in db.SdeTypes.AsNoTracking()
            join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
            where typeIds.Contains(t.TypeId) && t.Published && g.CategoryId == 6
            select new { t.TypeId, t.Name }).ToListAsync(ct);

        var fuelNames = await db.SdeTypes.AsNoTracking()
            .Where(t => t.Name.EndsWith("Isotopes"))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

        var result = new List<JumpShip>();
        foreach (var s in ships)
        {
            var a = byType[s.TypeId];
            if (!a.TryGetValue(AttrJumpRange, out var range) || range <= 0) continue;

            var fuelPerLy = a.GetValueOrDefault(AttrFuelPerLy);
            var fuelType  = (int)a.GetValueOrDefault(AttrFuelTypeId);

            result.Add(new JumpShip(s.TypeId, s.Name, range, fuelPerLy, fuelType,
                fuelNames.GetValueOrDefault(fuelType, MapText.FuelIsotopes), a.GetValueOrDefault(AttrFatigueShare, 1)));
        }

        return result.OrderByDescending(s => s.BaseRangeLy).ThenBy(s => s.Name).ToList();
    }

    /// <summary>
    /// The user's characters, by name, with their fatigue and jump skills as last read.
    ///
    /// <para>⚠️ ESI's two dates are not what they are called: "last_update_date" is when the last jump was made, and "last_jump_date" is
    /// when its cooldown ends. The gap between them is that jump's cooldown to the second.</para>
    /// </summary>
    public async Task<List<JumpPilot>> PilotsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await (from c in db.Characters.AsNoTracking()
                          join f in db.EsiCharacterFatigues.AsNoTracking() on c.Id equals f.CharacterId into fs
                          from f in fs.DefaultIfEmpty()
                          orderby c.Name
                          select new { c.Id, c.Name, Fatigue = f, HasSkills = db.EsiSkills.Any(s => s.CharacterId == c.Id) })
                         .ToListAsync(ct).ConfigureAwait(false);
        var skills = await SkillLevels.LoadAsync(db, rows.Select(r => r.Id).ToList(), [JumpDriveCalibrationId, JumpFuelConservationId], ct)
                                      .ConfigureAwait(false);
        return [.. rows.Select(r =>
        {
            int? Level(int skill) => r.HasSkills ? skills.GetValueOrDefault(r.Id)?.GetValueOrDefault(skill) ?? 0 : null;
            return new JumpPilot(r.Id, r.Name, r.Fatigue?.JumpFatigueExpireDate, r.Fatigue?.LastJumpDate, r.Fatigue?.UpdatedAt,
                                 Level(JumpDriveCalibrationId), Level(JumpFuelConservationId));
        })];
    }

    /// <summary>
    /// Systems a jump drive can reach. Loaded once — roughly four thousand rows that only
    /// change when CCP adds space.
    /// </summary>
    private async Task<List<Node>> SystemsAsync(CancellationToken ct)
    {
        if (_systems is { } cached) return cached;

        await _gate.WaitAsync(ct);
        try
        {
            if (_systems is { } raced) return raced;

            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var rows = await (
                from s in db.SdeSolarSystems.AsNoTracking()
                join r in db.SdeRegions.AsNoTracking() on s.RegionId equals r.RegionId
                where !s.IsWormhole && s.Security < HighSecFloor
                select new { s.SolarSystemId, s.Name, s.RegionId, Region = r.Name,
                             s.Security, s.X, s.Y, s.Z })
                .ToListAsync(ct);

            // ⚠️ Jove space is excluded here and nowhere else would catch it. Routing is by 3D
            // distance and ignores gates entirely, so the 230 Jove systems — sitting inside the
            // cluster at null-sec security, with no gate in or out — were perfectly good
            // midpoints as far as the search was concerned, and no player can go there.
            _systems = rows
                .Where(r => !JoveRegionIds.Contains(r.RegionId) && !NoCynoRegionIds.Contains(r.RegionId))
                .Select(r => new Node(r.SolarSystemId, r.Name, r.Region, r.RegionId, r.Security, r.X, r.Y, r.Z))
                .ToList();

            return _systems;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Every system by name, for the pickers — including high sec, so a route that
    /// starts there can say why it cannot be flown rather than not finding the system. Finds the
    /// name the interface shows as well as the English, and ranks by the one shown; the names
    /// returned are English.</summary>
    public async Task<List<(int Id, string Name, string Region, int RegionId, double Security)>> SearchSystemsAsync(
        string term, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(term) || term.Length < 2) return [];

        // ⚠️ Lower-cased on both sides deliberately. string.Contains translates to SQLite's
        // instr(), which is case-sensitive — "UALX" found the system and "ualx" found nothing.
        // Lowering both makes it instr(lower(Name), lower(term)), which is case-insensitive
        // without exposing LIKE's % and _ wildcards to whatever the user typed.
        var needle = term.ToLowerInvariant();

        // Systems whose shown name holds the text, by id — the SQL can only see the English.
        // Always empty in English.
        await SdeNames.EnsureLoadedAsync(ct);
        var shownIds = SdeNames.Find(SdeNameKind.SolarSystem, term).Select(id => (int)id).ToList();

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        #pragma warning disable CA1311, CA1862 // EF Core translates ToLower and the one-argument Contains to SQL; the culture and StringComparison overloads do not translate.
        var systems = shownIds.Count == 0
            ? db.SdeSolarSystems.AsNoTracking().Where(s => s.Name.ToLower().Contains(needle))
            : db.SdeSolarSystems.AsNoTracking()
                .Where(s => s.Name.ToLower().Contains(needle) || shownIds.Contains(s.SolarSystemId));
        #pragma warning restore CA1311, CA1862

        var hits = await (
            from s in systems
            join r in db.SdeRegions.AsNoTracking() on s.RegionId equals r.RegionId
            select new { s.SolarSystemId, s.Name, Region = r.Name, s.RegionId, s.Security })
            .Take(60).ToListAsync(ct);

        // In English the shown name is the English, and this is the order it always was.
        string Shown(int id, string name) => SdeNames.SolarSystem(id, name);

        return hits
            .OrderBy(h => h.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase)
                       || Shown(h.SolarSystemId, h.Name).StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(h => Shown(h.SolarSystemId, h.Name).Length)
            .ThenBy(h => Shown(h.SolarSystemId, h.Name), StringComparer.CurrentCulture)
            .Select(h => (h.SolarSystemId, h.Name, h.Region, h.RegionId, h.Security))
            .ToList();
    }

    /// <summary>
    /// Systems allowed as midpoints under a given restriction. Keepstars come from structures
    /// we have actually seen, so this is only as complete as the structure data — a Keepstar
    /// nobody has resolved a name for is invisible here, which narrows routes rather than
    /// inventing them.
    /// </summary>
    /// <summary>
    /// Systems a route is allowed to stop at, or null for no restriction.
    ///
    /// <para>⚠️ "Station systems" means somewhere you can dock — NPC station OR player structure.
    /// It was NPC stations only, which made it a strict subset of the Keepstar option and gave the
    /// nonsense result that a route could be found through Keepstars but not through "stations":
    /// sov null has few NPC stations and a great many citadels. Both options now read from the
    /// same facility lookup, so Keepstar systems are necessarily a subset of station systems.</para>
    /// </summary>
    private async Task<HashSet<int>?> MidpointSetAsync(JumpMidpoints restriction, CancellationToken ct)
    {
        if (restriction == JumpMidpoints.Any) return null;   // null means "no restriction"

        var facilities = await FacilitiesAsync(ct);

        return restriction switch
        {
            JumpMidpoints.StationSystems =>
                facilities.Where(kv => kv.Value.NpcStation || kv.Value.PlayerStructures > 0)
                          .Select(kv => kv.Key).ToHashSet(),

            JumpMidpoints.CitadelSystems =>
                facilities.Where(kv => kv.Value.Fortizar || kv.Value.Keepstar)
                          .Select(kv => kv.Key).ToHashSet(),

            _ => facilities.Where(kv => kv.Value.Keepstar)
                           .Select(kv => kv.Key).ToHashSet(),
        };
    }

    /// <summary>
    /// What a system offers to a capital pilot picking a midpoint. NPC stations can always be
    /// docked at; a player structure may or may not let you in, but its presence still matters —
    /// and a Fortizar or Keepstar is what makes a system a real staging option.
    /// </summary>
    public sealed record SystemFacilities(
        bool NpcStation, int PlayerStructures, bool Fortizar, bool Keepstar)
    {
        /// <summary>Compact badge line for the map tooltip. Empty when the system has nothing.</summary>
        public string Badges
        {
            get
            {
                var parts = new List<string>(4);
                // The hulls' own names, as the interface shows them.
                if (Keepstar)         parts.Add(SdeNames.Type(IndustryMe.KeepstarTypeId, "Keepstar"));
                if (Fortizar)         parts.Add(SdeNames.Type(IndustryMe.FortizarTypeId, "Fortizar"));
                if (NpcStation)       parts.Add(MapText.BadgeNpcStation);
                if (PlayerStructures > 0 && !Keepstar && !Fortizar)
                    parts.Add(Plurals.Format(MapText.ResourceManager,
                                             nameof(MapText.BadgePlayerStructuresOther), PlayerStructures));
                else if (PlayerStructures > 1)
                    parts.Add(string.Format(MapText.BadgeMoreStructures, PlayerStructures - 1));
                return string.Join(" · ", parts);
            }
        }
    }

    private Dictionary<int, SystemFacilities>? _facilities;
    private readonly SemaphoreSlim _facilityGate = new(1, 1);

    /// <summary>
    /// Docking and staging options per system. Player structures come from the ones we have
    /// resolved names for, so this under-reports rather than inventing: a structure nobody in the
    /// app has ever seen is not known to exist.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, SystemFacilities>> FacilitiesAsync(
        CancellationToken ct = default)
    {
        if (_facilities is { } cached) return cached;

        await _facilityGate.WaitAsync(ct);
        try
        {
            if (_facilities is { } raced) return raced;

            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var npc = (await db.SdeStations.AsNoTracking()
                .Select(s => s.SolarSystemId).Distinct().ToListAsync(ct)).ToHashSet();

            // ⚠️ Scoped to the Citadel group FIRST, then matched by name. Matching on name alone
            // also catches "Fortizar Wreck", "Fortizar Blueprint", "Fortizar Upwell Quantum Core"
            // and a BPC token — 23 type ids where only 9 are structures anyone can dock at. None
            // of the junk happens to appear in EsiStructureNames today, so this changes no count;
            // it stops one appearing from silently marking a system as staging-capable.
            //
            // The group is resolved through Keepstar rather than hard-coded, and holds Astrahus,
            // Fortizar with its five faction variants, Keepstar and the Palatine. Astrahus is
            // deliberately neither: it still counts as a player structure, just not as a place to
            // stage a capital.
            var citadelGroup = await db.SdeTypes.AsNoTracking()
                .Where(t => t.Name == "Keepstar")
                .Select(t => t.GroupId)
                .FirstOrDefaultAsync(ct);

            var citadelTypes = await db.SdeTypes.AsNoTracking()
                .Where(t => t.GroupId == citadelGroup)
                .Select(t => new { t.TypeId, t.Name })
                .ToListAsync(ct);

            var fortTypes = citadelTypes.Where(t => t.Name.Contains("Fortizar"))
                                        .Select(t => t.TypeId).ToHashSet();

            // Contains, not equals: the Palatine Keepstar is one too.
            var keepTypes = citadelTypes.Where(t => t.Name.Contains("Keepstar"))
                                        .Select(t => t.TypeId).ToHashSet();

            var structures = await db.EsiStructureNames.AsNoTracking()
                .Select(s => new { s.SolarSystemId, s.TypeId })
                .ToListAsync(ct);

            var bySystem = structures.GroupBy(s => s.SolarSystemId)
                .ToDictionary(g => g.Key, g => (
                    Count: g.Count(),
                    Fort:  g.Any(s => fortTypes.Contains(s.TypeId)),
                    Keep:  g.Any(s => keepTypes.Contains(s.TypeId))));

            var all = new Dictionary<int, SystemFacilities>();
            foreach (var id in npc.Concat(bySystem.Keys).Distinct())
            {
                var s = bySystem.GetValueOrDefault(id);
                all[id] = new SystemFacilities(npc.Contains(id), s.Count, s.Fort, s.Keep);
            }

            _facilities = all;
            return all;
        }
        finally { _facilityGate.Release(); }
    }

    private Dictionary<string, double>? _regionHues;
    private readonly SemaphoreSlim _hueGate = new(1, 1);

    /// <summary>
    /// A hue per region, chosen so that regions sharing a border are far apart on the colour
    /// wheel. Used to colour system names on the map, where the point is to make a border
    /// visible without having to already know where it is.
    ///
    /// <para>⚠️ Assigned against the actual adjacency graph, NOT hashed from the name. Hashing
    /// is stable and cheap but blind: measured over the 161 adjacent region pairs it put 24 of
    /// them within 25° of each other, including Stain/Period Basis on an identical hue and
    /// Esoteria/Paragon Soul one degree apart — every one of them a border the colour exists to
    /// show. Greedy assignment in name order is deterministic, so the palette is still stable
    /// between launches.</para>
    /// </summary>
    public async Task<IReadOnlyDictionary<string, double>> RegionHuesAsync(CancellationToken ct = default)
    {
        if (_regionHues is { } cached) return cached;

        await _hueGate.WaitAsync(ct);
        try
        {
            if (_regionHues is { } raced) return raced;

            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var borders = await db.Database.SqlQueryRaw<RegionBorder>("""
                SELECT DISTINCT sa."RegionId" AS "FromId", sb."RegionId" AS "ToId"
                FROM "SdeStargates" a
                JOIN "SdeStargates"   b  ON b."StargateId"    = a."DestinationStargateId"
                JOIN "SdeSolarSystems" sa ON sa."SolarSystemId" = a."SolarSystemId"
                JOIN "SdeSolarSystems" sb ON sb."SolarSystemId" = b."SolarSystemId"
                WHERE sa."RegionId" <> sb."RegionId"
                """).ToListAsync(ct);

            var names = await db.SdeRegions.AsNoTracking()
                .Select(r => new { r.RegionId, r.Name })
                .ToListAsync(ct);

            var nameById = names.ToDictionary(r => r.RegionId, r => r.Name);

            var neighbours = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var b in borders)
            {
                if (!nameById.TryGetValue(b.FromId, out var a) ||
                    !nameById.TryGetValue(b.ToId,   out var c)) continue;

                (neighbours.TryGetValue(a, out var la) ? la : neighbours[a] = []).Add(c);
                (neighbours.TryGetValue(c, out var lc) ? lc : neighbours[c] = []).Add(a);
            }

            // Name order, so the result is identical every run regardless of query ordering.
            var ordered = names.Select(r => r.Name)
                               .Distinct(StringComparer.Ordinal)
                               .OrderBy(n => n, StringComparer.Ordinal)
                               .ToList();

            var hues = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var region in ordered)
            {
                var taken = neighbours.GetValueOrDefault(region, [])
                    .Where(hues.ContainsKey)
                    .Select(n => hues[n])
                    .ToList();

                if (taken.Count == 0) { hues[region] = HueFor(region); continue; }

                // The hue furthest from every neighbour already placed. Whole-degree steps are
                // finer than the eye needs and cost nothing at 70 regions.
                double best = 0, bestGap = -1;
                for (var h = 0; h < 360; h++)
                {
                    var gap = taken.Min(t => HueGap(h, t));
                    if (gap > bestGap) { bestGap = gap; best = h; }
                }

                hues[region] = best;
            }

            _regionHues = hues;
            return hues;
        }
        finally { _hueGate.Release(); }
    }

    /// <summary>Shortest way round the colour wheel between two hues, in degrees.</summary>
    private static double HueGap(double a, double b)
    {
        var d = Math.Abs(a - b) % 360;
        return Math.Min(d, 360 - d);
    }

    /// <summary>Starting hue for a region with no already-placed neighbours. FNV-1a rather than
    /// string.GetHashCode(), which .NET randomises per process — that would repaint the map on
    /// every launch.</summary>
    private static double HueFor(string region)
    {
        uint hash = 2166136261;
        foreach (var ch in region)
        {
            hash ^= ch;
            hash *= 16777619;
        }
        return hash % 360;
    }

    private sealed class RegionBorder
    {
        public int FromId { get; set; }
        public int ToId   { get; set; }
    }

    private Dictionary<int, (string Name, string Region, int RegionId)>? _systemNames;
    private readonly SemaphoreSlim _nameGate = new(1, 1);

    /// <summary>
    /// Name and region for every system, including the high-sec ones a jump drive cannot enter —
    /// those are still drawn on the map as context and still worth identifying under the pointer.
    /// English, with the region's id so the map can show its name.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, (string Name, string Region, int RegionId)>> SystemNamesAsync(
        CancellationToken ct = default)
    {
        if (_systemNames is { } cached) return cached;

        await _nameGate.WaitAsync(ct);
        try
        {
            if (_systemNames is { } raced) return raced;

            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var rows = await (
                from s in db.SdeSolarSystems.AsNoTracking()
                join r in db.SdeRegions.AsNoTracking() on s.RegionId equals r.RegionId
                select new { s.SolarSystemId, s.Name, Region = r.Name, s.RegionId })
                .ToListAsync(ct);

            _systemNames = rows.ToDictionary(r => r.SolarSystemId, r => (r.Name, r.Region, r.RegionId));
            return _systemNames;
        }
        finally { _nameGate.Release(); }
    }

    private List<(int A, int B)>? _links;
    private readonly SemaphoreSlim _linkGate = new(1, 1);

    /// <summary>
    /// Stargate connections, one entry per pair. Drawn faintly under a jump route so the gate
    /// network is visible behind it — a jump ignores gates, but seeing them is how you tell
    /// where a midpoint actually sits in the cluster.
    /// </summary>
    public async Task<IReadOnlyList<(int A, int B)>> StargateLinksAsync(CancellationToken ct = default)
    {
        if (_links is { } cached) return cached;

        await _linkGate.WaitAsync(ct);
        try
        {
            if (_links is { } raced) return raced;

            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var pairs = await db.Database.SqlQueryRaw<StargateLink>("""
                SELECT a."SolarSystemId" AS "FromId", b."SolarSystemId" AS "ToId"
                FROM "SdeStargates" a
                JOIN "SdeStargates" b ON b."StargateId" = a."DestinationStargateId"
                """).ToListAsync(ct);

            // Each gate is published from both ends; keep one edge per pair.
            var seen = new HashSet<(int, int)>();
            var list = new List<(int A, int B)>(pairs.Count / 2);
            foreach (var p in pairs)
            {
                var key = p.FromId < p.ToId ? (p.FromId, p.ToId) : (p.ToId, p.FromId);
                if (seen.Add(key)) list.Add(key);
            }

            _links = list;
            return list;
        }
        finally { _linkGate.Release(); }
    }

    private sealed class StargateLink
    {
        public int FromId { get; set; }
        public int ToId   { get; set; }
    }

    /// <summary>
    /// Where each system sits on CCP's published 2D map layout — the arrangement the in-game map
    /// draws — for plotting a route. Y is negated because position2D grows northward while screen
    /// Y grows downward, matching what <c>UniverseMapService</c> does for the same reason.
    ///
    /// <para>Positions only. Jump distances are true 3D and are never taken from here.</para>
    /// </summary>
    public async Task<IReadOnlyDictionary<int, MapPoint>> MapPointsAsync(CancellationToken ct = default)
    {
        if (_mapPoints is { } cached) return cached;

        await _gate.WaitAsync(ct);
        try
        {
            if (_mapPoints is { } raced) return raced;

            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var rows = await db.SdeSolarSystems.AsNoTracking()
                .Where(s => s.X2D != null && s.Y2D != null)
                .Select(s => new { s.SolarSystemId, s.X2D, s.Y2D, s.Security })
                .ToListAsync(ct);

            _mapPoints = rows.ToDictionary(
                r => r.SolarSystemId,
                r => new MapPoint(r.SolarSystemId, r.X2D!.Value, -r.Y2D!.Value, r.Security));

            return _mapPoints;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Other systems that could stand in for a midpoint — reachable from the leg before it and
    /// from the leg after, so swapping one in leaves the rest of the route intact. This is what
    /// backs picking an alternative jump point by hand, and what a midpoint dragged on the map
    /// is snapped to. Never one in <paramref name="avoid"/>.
    /// </summary>
    public async Task<List<JumpAlternative>> AlternativesAsync(
        int previousSystemId, int nextSystemId, double maxRangeLy,
        JumpMidpoints restriction = JumpMidpoints.Any, IReadOnlyCollection<int>? avoid = null, CancellationToken ct = default)
    {
        var nodes    = await SystemsAsync(ct);
        var allowed  = await MidpointSetAsync(restriction, ct);
        var points   = await MapPointsAsync(ct);
        var byId     = nodes.ToDictionary(n => n.Id);

        if (!byId.TryGetValue(previousSystemId, out var prev) ||
            !byId.TryGetValue(nextSystemId, out var next)) return [];

        var result = new List<JumpAlternative>();
        foreach (var n in nodes)
        {
            if (n.Id == prev.Id || n.Id == next.Id || avoid?.Contains(n.Id) == true) continue;
            if (allowed is not null && !allowed.Contains(n.Id)) continue;

            var inLy = DistanceLy(prev, n);
            if (inLy > maxRangeLy) continue;

            var outLy = DistanceLy(n, next);
            if (outLy > maxRangeLy) continue;

            var p = points.GetValueOrDefault(n.Id);
            result.Add(new JumpAlternative(n.Id, n.Name, n.Region, n.Security, inLy, outLy,
                                           p?.X ?? 0, p?.Y ?? 0, n.RegionId));
        }

        return result.OrderBy(r => r.InLy + r.OutLy).ToList();
    }

    /// <summary>
    /// Every system a jump drive of <paramref name="rangeLy"/> reaches from one system, nearest
    /// first, landing only where <paramref name="landing"/> allows. A drive cannot be used in
    /// high sec, nor anywhere a cyno cannot be lit, so a start there is a problem rather than an
    /// empty list.
    /// </summary>
    public async Task<JumpRangeResult> InRangeAsync(
        int fromSystemId, double rangeLy, JumpMidpoints landing = JumpMidpoints.Any, CancellationToken ct = default)
    {
        var nodes = await SystemsAsync(ct);
        var start = nodes.FirstOrDefault(n => n.Id == fromSystemId);
        if (start is null)
        {
            // Not a place a drive can be used: say which kind of not.
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var s = await db.SdeSolarSystems.AsNoTracking().Where(x => x.SolarSystemId == fromSystemId)
                .Select(x => new { x.Name, x.Security }).FirstOrDefaultAsync(ct);
            var name = s is null ? "" : SdeNames.SolarSystem(fromSystemId, s.Name);
            return new JumpRangeResult(rangeLy, [],
                s is { Security: >= HighSecFloor } ? string.Format(MapText.JumpRangeHighSec, name)
                                                   : string.Format(MapText.JumpRangeNoDrive, name));
        }

        var allowed = await MidpointSetAsync(landing, ct);
        var list = new List<JumpRangeSystem>();
        foreach (var n in nodes)
        {
            if (n.Id == start.Id || (allowed is not null && !allowed.Contains(n.Id))) continue;
            var ly = DistanceLy(start, n);
            if (ly <= rangeLy) list.Add(new JumpRangeSystem(n.Id, n.Name, n.Region, n.RegionId, n.Security, ly));
        }
        return new JumpRangeResult(rangeLy, [.. list.OrderBy(x => x.Ly)], null);
    }

    private static double DistanceLy(Node a, Node b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz) / MetresPerLightYear;
    }

    /// <summary>
    /// The fewest jumps from one system to another within a given range, breaking ties on the
    /// shorter total distance.
    ///
    /// <para>Breadth-first over jump reachability, neighbours computed as each system is
    /// expanded rather than building the whole graph up front: at four thousand systems a
    /// complete adjacency matrix is sixteen million distance calculations for a route that
    /// usually touches a handful.</para>
    ///
    /// <para>Nothing in <paramref name="avoid"/> is stopped in on the way; the two ends are the user's own choice.</para>
    /// </summary>
    public async Task<JumpRoute> PlanAsync(
        int fromSystemId, int toSystemId, JumpShip ship, int jdcLevel, int jfcLevel,
        JumpMidpoints midpoints = JumpMidpoints.Any,
        IReadOnlyCollection<int>? avoid = null,
        CancellationToken ct = default)
    {
        var range   = MaxRange(ship.BaseRangeLy, jdcLevel);
        var nodes   = await SystemsAsync(ct);
        var allowed = await MidpointSetAsync(midpoints, ct);
        var byId    = nodes.ToDictionary(n => n.Id);

        if (!byId.TryGetValue(fromSystemId, out var start))
            return Empty(range, ship, MapText.RouteStartHighSec);
        if (!byId.TryGetValue(toSystemId, out var goal))
            return Empty(range, ship, MapText.RouteDestinationHighSec);
        if (fromSystemId == toSystemId)
            return Empty(range, ship, MapText.RouteSameSystem);

        var avoided = (avoid ?? []).Where(id => id != goal.Id && id != start.Id).ToHashSet();

        // Distance travelled so far, and where each system was reached from.
        var bestJumps   = new Dictionary<int, int> { [start.Id] = 0 };
        var bestDist    = new Dictionary<int, double> { [start.Id] = 0 };
        var cameFrom    = new Dictionary<int, int>();
        var frontier    = new List<Node> { start };
        var jumps       = 0;

        while (frontier.Count > 0 && !ct.IsCancellationRequested)
        {
            jumps++;
            var next = new List<Node>();

            foreach (var node in frontier)
            {
                var soFar = bestDist[node.Id];

                foreach (var candidate in nodes)
                {
                    if (candidate.Id == node.Id || avoided.Contains(candidate.Id)) continue;

                    // Restrictions apply to stopping places, not to the destination: a route
                    // may end anywhere even when its midpoints must have a station.
                    if (allowed is not null
                        && candidate.Id != goal.Id
                        && !allowed.Contains(candidate.Id)) continue;

                    var d = DistanceLy(node, candidate);
                    if (d > range) continue;

                    var total = soFar + d;

                    // A system already reached in fewer jumps stays as it is; reached in the
                    // same number, keep whichever got there over less distance.
                    if (bestJumps.TryGetValue(candidate.Id, out var seenJumps))
                    {
                        if (seenJumps < jumps) continue;
                        if (seenJumps == jumps && bestDist[candidate.Id] <= total) continue;
                    }
                    else
                    {
                        next.Add(candidate);
                    }

                    bestJumps[candidate.Id] = jumps;
                    bestDist[candidate.Id]  = total;
                    cameFrom[candidate.Id]  = node.Id;
                }
            }

            if (bestJumps.ContainsKey(goal.Id)) break;
            frontier = next;
        }

        // Kept from going by the avoid list alone is worth knowing: a shorter list, not a better hull, is the way out.
        if (!cameFrom.ContainsKey(goal.Id) && avoided.Count > 0
            && await PlanAsync(fromSystemId, toSystemId, ship, jdcLevel, jfcLevel, midpoints, null, ct) is { Ok: true })
            return Empty(range, ship, string.Format(MapText.RouteNoneAvoided, range));

        if (!cameFrom.ContainsKey(goal.Id))
            return Empty(range, ship, midpoints switch
            {
                JumpMidpoints.KeepstarSystems =>
                    string.Format(MapText.RouteNoneKeepstar, range),
                JumpMidpoints.StationSystems =>
                    string.Format(MapText.RouteNoneStations, range),
                _ =>
                    string.Format(MapText.RouteNone, range),
            });

        // Walk the chain back to the start.
        var path = new List<int> { goal.Id };
        var cur  = goal.Id;
        while (cameFrom.TryGetValue(cur, out var prev))
        {
            path.Add(prev);
            cur = prev;
        }
        path.Reverse();

        var legs = new List<JumpLeg>(path.Count - 1);
        double totalDist = 0, totalFuel = 0;
        for (var i = 0; i < path.Count - 1; i++)
        {
            var a = byId[path[i]];
            var b = byId[path[i + 1]];
            var d = DistanceLy(a, b);
            var f = FuelFor(d, ship.FuelPerLy, jfcLevel);

            totalDist += d;
            totalFuel += f;

            legs.Add(new JumpLeg(a.Id, a.Name, a.Region, a.RegionId, a.Security,
                                 b.Id, b.Name, b.Region, b.RegionId, b.Security, d, f));
        }

        return new JumpRoute(legs, totalDist, totalFuel, ship.FuelTypeName, range);
    }

    private static JumpRoute Empty(double range, JumpShip ship, string problem) =>
        new([], 0, 0, ship.FuelTypeName, range, problem);
}
