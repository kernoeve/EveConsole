using System.Linq.Expressions;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Alarms;

/// <summary>
/// A name as the alarm stores it, the English the checks match on, and as the screen shows it, in
/// the interface language: a type-ahead suggestion, and each entry of a list of names.
///
/// <para>⚠️ The box takes <see cref="ToString"/> — the English — when one is picked, so the saved
/// config keeps the name the checks match on, whatever language the list was read in.</para>
/// </summary>
/// <param name="Region">A system's region, shown to its right in the list; "" for anything else.</param>
public sealed record AlarmNameSuggestion(string English, string Shown, string Region = "")
{
    /// <summary>The English, beside the shown name, when the two differ.</summary>
    public bool IsTranslated => !string.Equals(English, Shown, StringComparison.Ordinal);

    public override string ToString() => English;
}

/// <summary>
/// The names an alarm's settings take: items, places, systems, ships and the capsuleer's own characters. For each kind,
/// what to offer while one is typed, and what a typed one names.
/// </summary>
public sealed class AlarmNames(IDbContextFactory<AppDbContext> dbFactory, GameData gameData)
{
    /// <summary>
    /// Published items, found by a name in English or as the list shows it; the one picked goes in as English.
    /// </summary>
    public async Task<List<AlarmNameSuggestion>> ItemsAsync(string? text, CancellationToken ct = default) =>
    [
        .. (await gameData.FindItemsAsync(text, limit: 50, ct: ct).ConfigureAwait(false))
            .Select(i => new AlarmNameSuggestion(i.Name, i.Shown))
            .DistinctBy(n => n.English, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>The ids of one kind whose name in the interface language contains the term: the
    /// matches a search of the English column misses. Empty in English.</summary>
    private static List<int> ShownMatches(SdeNameKind kind, string term) =>
        [.. SdeNames.Find(kind, term).Select(id => (int)id)];

    /// <summary>A name with nothing to translate — a player structure, "Pod".</summary>
    private static AlarmNameSuggestion AsIs(string name) => new(name, name);

    /// <summary>Exact match, then names starting with the term, then the rest; short before long.
    /// Judged on the English and the shown name alike, so a name typed either way leads.</summary>
    private static List<AlarmNameSuggestion> Rank(IEnumerable<AlarmNameSuggestion> names, string term) =>
        names
            .DistinctBy(n => n.English, StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => Math.Min(Closeness(n.English, term), Closeness(n.Shown, term)))
            .ThenBy(n => n.Shown.Length)
            .ThenBy(n => n.Shown, StringComparer.CurrentCulture)
            .Take(50)
            .ToList();

    private static int Closeness(string name, string term) =>
        string.Equals(name, term, StringComparison.OrdinalIgnoreCase) ? 0
        : name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 1 : 2;

    // The lookups below run in the database. EF Core translates only the parameterless ToUpper and
    // ToLower (to SQL UPPER and LOWER); a culture overload or a StringComparison would not
    // translate, so the typed text is folded the same way, invariantly, before it goes in.
#pragma warning disable CA1311, CA1862
    /// <summary>
    /// A typed item name as the alarm stores it and as the screen shows it: by its English, or by
    /// its name in the interface language or another of the game client's — "三钛合金" is stored
    /// as "Tritanium". Null for a name that names no item.
    /// </summary>
    public async Task<AlarmNameSuggestion?> ItemAsync(string name, CancellationToken ct = default)
    {
        var text = name.Trim();
        var u    = text.ToUpperInvariant();
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var type = await db.SdeTypes.AsNoTracking()
            .Where(t => t.Name.ToUpper() == u).OrderBy(t => t.TypeId)
            .Select(t => new { t.TypeId, t.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (type is null)
        {
            var ids = await OtherLanguageIdsAsync(db, text, SdeNameKind.Type, ct).ConfigureAwait(false);
            type = await db.SdeTypes.AsNoTracking()
                .Where(t => ids.Contains(t.TypeId)).OrderBy(t => t.TypeId)
                .Select(t => new { t.TypeId, t.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        }
        return type is null ? null : new AlarmNameSuggestion(type.Name, SdeNames.Type(type.TypeId, type.Name));
    }

    /// <summary>The ids of one kind that a name names in a language other than English: the
    /// interface language's in memory, ignoring case in any script, and the client's other
    /// languages from the SDE's names.</summary>
    private static async Task<List<int>> OtherLanguageIdsAsync(AppDbContext db, string name, SdeNameKind kind, CancellationToken ct)
    {
        var ids = SdeNames.Named(kind, name).ToHashSet();
        ids.UnionWith((await OtherLanguageNames.IdsAsync(db, [name], ct, kind).ConfigureAwait(false))[kind]);
        return [.. ids.Select(id => (int)id)];
    }

    /// <summary>
    /// Places an undock can be from: regions and systems from the SDE, NPC stations from the
    /// SDE, player structures from every table that names one. Lower-cased on both sides
    /// because a server's LIKE is case-sensitive and SQLite's is not. Regions, systems and NPC
    /// stations are also found and listed in the interface language; the one picked goes in as
    /// English.
    /// </summary>
    public async Task<List<AlarmNameSuggestion>> PlacesAsync(string? text, CancellationToken ct = default)
    {
        var term = text?.Trim() ?? "";
        if (term.Length < 2) return [];
        var lower = term.ToLowerInvariant();

        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var regionIds  = ShownMatches(SdeNameKind.Region, term);
        var systemIds  = ShownMatches(SdeNameKind.SolarSystem, term);
        var stationIds = ShownMatches(SdeNameKind.Station, term);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var hits = new List<AlarmNameSuggestion>();
        hits.AddRange((await db.SdeRegions.AsNoTracking()
                .Where(r => r.Name.ToLower().Contains(lower) || regionIds.Contains(r.RegionId))
                .Select(r => new { r.RegionId, r.Name }).Take(20).ToListAsync(ct).ConfigureAwait(false))
            .Select(r => new AlarmNameSuggestion(r.Name, SdeNames.Region(r.RegionId, r.Name))));
        // Systems carry their region, shown beside them as every system picker shows it.
        hits.AddRange((await db.SdeSolarSystems.AsNoTracking()
                .Where(s => s.Name.ToLower().Contains(lower) || systemIds.Contains(s.SolarSystemId))
                .Take(50)
                .Join(db.SdeRegions.AsNoTracking(), s => s.RegionId, r => r.RegionId,
                      (s, r) => new { s.SolarSystemId, s.Name, s.RegionId, Region = r.Name })
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(s => new AlarmNameSuggestion(s.Name, SdeNames.SolarSystem(s.SolarSystemId, s.Name),
                                                 SdeNames.Region(s.RegionId, s.Region))));
        hits.AddRange((await db.Structures.AsNoTracking()
            .Where(s => s.Name.ToLower().Contains(lower)).Select(s => s.Name).Take(50).ToListAsync(ct).ConfigureAwait(false)).Select(AsIs));
        hits.AddRange((await db.EsiStructureNames.AsNoTracking()
            .Where(s => s.Name.ToLower().Contains(lower)).Select(s => s.Name).Take(50).ToListAsync(ct).ConfigureAwait(false)).Select(AsIs));
        hits.AddRange((await db.EsiCorpStructures.AsNoTracking()
            .Where(s => s.Name.ToLower().Contains(lower)).Select(s => s.Name).Take(50).ToListAsync(ct).ConfigureAwait(false)).Select(AsIs));
        hits.AddRange((await db.SdeStations.AsNoTracking()
                .Where(s => s.Name.ToLower().Contains(lower) || stationIds.Contains(s.StationId))
                .Select(s => new { s.StationId, s.Name }).Take(50).ToListAsync(ct).ConfigureAwait(false))
            .Select(s => new AlarmNameSuggestion(s.Name, SdeNames.Station(s.StationId, s.Name))));
        return Rank(hits, term);
    }

    /// <summary>
    /// A typed place as the alarm stores it and as the screen shows it: a region, system or NPC
    /// station by its English or by its name in the interface language or another of the game
    /// client's, or a player structure by the name its owner gave it. Null for a name that names
    /// no place.
    /// </summary>
    public async Task<AlarmNameSuggestion?> PlaceAsync(string name, CancellationToken ct = default)
    {
        var text = name.Trim();
        var u    = text.ToUpperInvariant();
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        if (await db.SdeRegions.AsNoTracking().Where(r => r.Name.ToUpper() == u)
                .Select(r => new { r.RegionId, r.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false) is { } region)
            return new AlarmNameSuggestion(region.Name, SdeNames.Region(region.RegionId, region.Name));
        if (await db.SdeSolarSystems.AsNoTracking().Where(s => s.Name.ToUpper() == u)
                .Select(s => new { s.SolarSystemId, s.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false) is { } system)
            return new AlarmNameSuggestion(system.Name, SdeNames.SolarSystem(system.SolarSystemId, system.Name));
        if (await db.SdeStations.AsNoTracking().Where(s => s.Name.ToUpper() == u)
                .Select(s => new { s.StationId, s.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false) is { } station)
            return new AlarmNameSuggestion(station.Name, SdeNames.Station(station.StationId, station.Name));

        var structure = await db.Structures.AsNoTracking().Where(s => s.Name.ToUpper() == u).Select(s => s.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false)
                     ?? await db.EsiStructureNames.AsNoTracking().Where(s => s.Name.ToUpper() == u).Select(s => s.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false)
                     ?? await db.EsiCorpStructures.AsNoTracking().Where(s => s.Name.ToUpper() == u).Select(s => s.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (structure is not null) return AsIs(structure);

        var regionIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.Region, ct).ConfigureAwait(false);
        if (await db.SdeRegions.AsNoTracking().Where(r => regionIds.Contains(r.RegionId))
                .Select(r => new { r.RegionId, r.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false) is { } otherRegion)
            return new AlarmNameSuggestion(otherRegion.Name, SdeNames.Region(otherRegion.RegionId, otherRegion.Name));
        var systemIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.SolarSystem, ct).ConfigureAwait(false);
        if (await db.SdeSolarSystems.AsNoTracking().Where(s => systemIds.Contains(s.SolarSystemId))
                .Select(s => new { s.SolarSystemId, s.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false) is { } otherSystem)
            return new AlarmNameSuggestion(otherSystem.Name, SdeNames.SolarSystem(otherSystem.SolarSystemId, otherSystem.Name));
        var stationIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.Station, ct).ConfigureAwait(false);
        if (await db.SdeStations.AsNoTracking().Where(s => stationIds.Contains(s.StationId))
                .Select(s => new { s.StationId, s.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false) is { } otherStation)
            return new AlarmNameSuggestion(otherStation.Name, SdeNames.Station(otherStation.StationId, otherStation.Name));
        return null;
    }

    /// <summary>
    /// Solar systems only, from the SDE, each with its region beside it as every system picker
    /// shows it. Found and listed in the interface language too; the one picked goes in as
    /// English.
    /// </summary>
    public async Task<List<AlarmNameSuggestion>> SystemsAsync(string? text, CancellationToken ct = default)
    {
        var term = text?.Trim() ?? "";
        if (term.Length < 2) return [];
        var lower = term.ToLowerInvariant();

        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var systemIds = ShownMatches(SdeNameKind.SolarSystem, term);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var hits = (await db.SdeSolarSystems.AsNoTracking()
                .Where(s => s.Name.ToLower().Contains(lower) || systemIds.Contains(s.SolarSystemId))
                .Take(100)
                .Join(db.SdeRegions.AsNoTracking(), s => s.RegionId, r => r.RegionId,
                      (s, r) => new { s.SolarSystemId, s.Name, s.RegionId, Region = r.Name })
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(s => new AlarmNameSuggestion(s.Name, SdeNames.SolarSystem(s.SolarSystemId, s.Name),
                                                 SdeNames.Region(s.RegionId, s.Region)));
        return Rank(hits, term);
    }

    /// <summary>A typed system as the alarm stores it and as the screen shows it: by its English,
    /// or its name in the interface language or another of the game client's. Null for a name
    /// that names no system.</summary>
    public async Task<AlarmNameSuggestion?> SystemAsync(string name, CancellationToken ct = default)
    {
        var text = name.Trim();
        var u    = text.ToUpperInvariant();
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var system = await db.SdeSolarSystems.AsNoTracking().Where(s => s.Name.ToUpper() == u)
            .Select(s => new { s.SolarSystemId, s.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (system is null)
        {
            var ids = await OtherLanguageIdsAsync(db, text, SdeNameKind.SolarSystem, ct).ConfigureAwait(false);
            system = await db.SdeSolarSystems.AsNoTracking().Where(s => ids.Contains(s.SolarSystemId))
                .Select(s => new { s.SolarSystemId, s.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        }
        return system is null ? null : new AlarmNameSuggestion(system.Name, SdeNames.SolarSystem(system.SolarSystemId, system.Name));
    }

    /// <summary>The capsuleer's own characters: the ones an alarm can watch around. A name is
    /// a name in every language.</summary>
    public async Task<List<AlarmNameSuggestion>> CharactersAsync(string? text, CancellationToken ct = default)
    {
        var term = text?.Trim() ?? "";
        if (term.Length < 2) return [];
        var lower = term.ToLowerInvariant();

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var names = await db.Characters.AsNoTracking()
            .Where(c => c.Name.ToLower().Contains(lower)).Select(c => c.Name).Take(50).ToListAsync(ct).ConfigureAwait(false);
        return Rank(names.Select(AsIs), term);
    }

    /// <summary>One of the capsuleer's characters by name, as they spell it. Null for anyone
    /// else: an alarm can only watch where its own characters are.</summary>
    public async Task<AlarmNameSuggestion?> CharacterAsync(string name, CancellationToken ct = default)
    {
        var u = name.Trim().ToUpperInvariant();
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var found = await db.Characters.AsNoTracking().Where(c => c.Name.ToUpper() == u)
            .Select(c => c.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return found is null ? null : AsIs(found);
    }

    /// <summary>
    /// Hulls and ship classes: every published type in the Ship category and every group in it
    /// ("Cruiser", "Titan"), plus "Pod", which is what everyone calls the Capsule group. Also
    /// found and listed in the interface language; the one picked goes in as English.
    /// </summary>
    public async Task<List<AlarmNameSuggestion>> ShipsAsync(string? text, CancellationToken ct = default)
    {
        var term = text?.Trim() ?? "";
        if (term.Length < 2) return [];
        var lower = term.ToLowerInvariant();

        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var groupIds = ShownMatches(SdeNameKind.Group, term);
        var typeIds  = ShownMatches(SdeNameKind.Type, term);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var hits = new List<AlarmNameSuggestion>();
        if ("pod".StartsWith(lower, StringComparison.Ordinal)) hits.Add(AsIs("Pod"));
        hits.AddRange((await db.SdeGroups.AsNoTracking()
                .Where(g => g.CategoryId == ShipCategoryId && g.Published
                         && (g.Name.ToLower().Contains(lower) || groupIds.Contains(g.GroupId)))
                .Select(g => new { g.GroupId, g.Name }).Take(30).ToListAsync(ct).ConfigureAwait(false))
            .Select(g => new AlarmNameSuggestion(g.Name, SdeNames.Group(g.GroupId, g.Name))));
        hits.AddRange((await (from t in db.SdeTypes.AsNoTracking()
                              join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                              where g.CategoryId == ShipCategoryId && t.Published
                                    && (t.Name.ToLower().Contains(lower) || typeIds.Contains(t.TypeId))
                              select new { t.TypeId, t.Name }).Take(100).ToListAsync(ct).ConfigureAwait(false))
            .Select(t => new AlarmNameSuggestion(t.Name, SdeNames.Type(t.TypeId, t.Name))));
        return Rank(hits, term);
    }

    private const int ShipCategoryId = 6;

    /// <summary>
    /// A typed ship name as the alarm stores it and as the screen shows it: a ship class or a hull
    /// by its English or by its name in the interface language or another of the game client's,
    /// or "Pod". Null for a name that names no ship.
    /// </summary>
    public async Task<AlarmNameSuggestion?> ShipAsync(string name, CancellationToken ct = default)
    {
        var text = name.Trim();
        if (string.Equals(text, "pod", StringComparison.OrdinalIgnoreCase)) return AsIs("Pod");
        var u = text.ToUpperInvariant();
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        async Task<AlarmNameSuggestion?> ClassAsync(Expression<Func<SdeGroup, bool>> named) =>
            await db.SdeGroups.AsNoTracking().Where(g => g.CategoryId == ShipCategoryId).Where(named)
                .Select(g => new { g.GroupId, g.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false) is { } shipClass
                ? new AlarmNameSuggestion(shipClass.Name, SdeNames.Group(shipClass.GroupId, shipClass.Name)) : null;
        async Task<AlarmNameSuggestion?> HullAsync(Expression<Func<SdeType, bool>> named) =>
            await (from t in db.SdeTypes.AsNoTracking().Where(named)
                   join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                   where g.CategoryId == ShipCategoryId
                   orderby t.TypeId
                   select new { t.TypeId, t.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false) is { } hull
                ? new AlarmNameSuggestion(hull.Name, SdeNames.Type(hull.TypeId, hull.Name)) : null;

        if (await ClassAsync(g => g.Name.ToUpper() == u).ConfigureAwait(false) is { } englishClass) return englishClass;
        if (await HullAsync(t => t.Name.ToUpper() == u).ConfigureAwait(false) is { } englishHull) return englishHull;
        var classIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.Group, ct).ConfigureAwait(false);
        if (classIds.Count > 0 && await ClassAsync(g => classIds.Contains(g.GroupId)).ConfigureAwait(false) is { } otherClass) return otherClass;
        var hullIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.Type, ct).ConfigureAwait(false);
        return hullIds.Count > 0 ? await HullAsync(t => hullIds.Contains(t.TypeId)).ConfigureAwait(false) : null;
    }
#pragma warning restore CA1311, CA1862
}
