using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>An item as a list needs it. <see cref="Name"/> is the English; <see cref="Shown"/> is what the screen says.</summary>
/// <param name="Volume">What one takes up in a hold: packaged, where it has a packaged size.</param>
public sealed record ItemInfo(int TypeId, string Name, int GroupId, int? MarketGroupId, double Volume)
{
    public string Shown => SdeNames.Type(TypeId, Name);
}

/// <summary>An item found by its name.</summary>
public sealed record ItemMatch(int TypeId, string Name)
{
    public string Shown => SdeNames.Type(TypeId, Name);
}

/// <summary>A solar system with the region it is in. The names are English; the others are what the screen says.</summary>
public sealed record SystemInfo(int SystemId, string Name, double Security, int RegionId, string Region)
{
    public string Shown       => SdeNames.SolarSystem(SystemId, Name);
    public string ShownRegion => SdeNames.Region(RegionId, Region);
}

/// <summary>An NPC station or a player structure, and the system it is in.</summary>
/// <param name="Name">English for a station; empty for a structure ESI has not named.</param>
/// <param name="SystemId">0 when a structure's is not known.</param>
/// <param name="Status">Whether ESI would tell us about it: what an unnamed one is called says why.</param>
public sealed record PlaceInfo(long PlaceId, string Name, int SystemId, StructureStatus Status)
{
    public bool   IsStation => PlaceId < GameData.FirstStructureId;
    public string Shown     => SdeNames.Location(PlaceId, Name);
}

/// <summary>Which items a search offers. Only published ones, whichever is asked for.</summary>
public enum ItemsOffered
{
    Any,
    OnTheMarket,
    /// <summary>What a manufacturing or reaction job makes.</summary>
    Made,
    /// <summary>What a job makes, and the blueprints, for copying, invention and research.</summary>
    MadeOrBlueprint,
}

/// <summary>
/// What the game's own data says: names, sizes and where things are. Screens ask here, and a service
/// that has a context open already asks it directly (<see cref="GameDataQueries"/>).
/// </summary>
public sealed class GameData(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>An id below this is an NPC station's; from here up, a structure's.</summary>
    public const long FirstStructureId = 100_000_000;

    public async Task<Dictionary<int, ItemInfo>> ItemsAsync(IEnumerable<int> typeIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.ItemsAsync(typeIds, ct).ConfigureAwait(false);
    }

    /// <summary>The item each name is, in English or as the screen shows it, ignoring case. A name that is neither is left out.</summary>
    public async Task<Dictionary<string, int>> ItemsNamedAsync(IEnumerable<string> names, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await CourierCargoStore.ResolveAsync(db, names, ct).ConfigureAwait(false);
    }

    /// <summary>English names. One that is not there has no name in the game's data.</summary>
    public async Task<Dictionary<int, string>> TypeNamesAsync(IEnumerable<int> typeIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.TypeNamesAsync(typeIds, ct).ConfigureAwait(false);
    }

    public async Task<Dictionary<int, SystemInfo>> SystemsAsync(IEnumerable<int> systemIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SystemsAsync(systemIds, ct).ConfigureAwait(false);
    }

    /// <summary>Systems named as the screen names them, in the order given. One the game's data lacks is left out.</summary>
    public Task<List<IndexSystem>> SystemsInOrderAsync(IReadOnlyList<int> systemIds, CancellationToken ct = default) =>
        SystemIndexReport.LookUpAsync(dbFactory, systemIds, ct);

    /// <summary>Up to 30 systems whose name starts with <paramref name="text"/>, or whose name on the screen holds it.</summary>
    public Task<List<IndexSystem>> FindSystemsAsync(string text, CancellationToken ct = default) =>
        SystemIndexReport.SearchAsync(dbFactory, text, ct);

    /// <summary>Every region's English name.</summary>
    public async Task<Dictionary<int, string>> RegionNamesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.RegionNamesAsync(ct).ConfigureAwait(false);
    }

    public async Task<Dictionary<int, string>> ConstellationNamesAsync(IEnumerable<int> constellationIds, CancellationToken ct = default)
    {
        var ids = constellationIds.Distinct().ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SdeConstellations.AsNoTracking().Where(c => ids.Contains(c.ConstellationId))
            .Select(c => new { c.ConstellationId, c.Name }).ToDictionaryAsync(c => c.ConstellationId, c => c.Name, ct).ConfigureAwait(false);
    }

    /// <summary>The English names of the regions with a market: those outside wormhole space.</summary>
    public async Task<Dictionary<int, string>> KnownSpaceRegionNamesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SdeRegions.AsNoTracking().Where(r => !r.IsWormhole)
            .Select(r => new { r.RegionId, r.Name }).ToDictionaryAsync(r => r.RegionId, r => r.Name, ct).ConfigureAwait(false);
    }

    /// <summary>Every group of the market's tree, by id.</summary>
    public async Task<Dictionary<int, SdeMarketGroup>> MarketGroupsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SdeMarketGroups.AsNoTracking().ToDictionaryAsync(g => g.MarketGroupId, ct).ConfigureAwait(false);
    }

    /// <summary>English names of NPC stations and names of player structures.</summary>
    public async Task<Dictionary<long, string>> PlaceNamesAsync(IEnumerable<long> placeIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.PlaceNamesAsync(placeIds, ct).ConfigureAwait(false);
    }

    /// <summary>NPC stations whose name holds <paramref name="text"/>, in English or as the screen shows it: English names by id.</summary>
    public async Task<Dictionary<long, string>> FindStationsAsync(string text, int limit = 30, CancellationToken ct = default)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var shown = SdeNames.Find(SdeNameKind.Station, text).Select(id => (int)id).ToList();
        var lower = text.Trim().ToLowerInvariant();

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // EF Core translates only the parameterless ToLower, so the text is folded the same way first.
#pragma warning disable CA1311, CA1862
        return await db.SdeStations.AsNoTracking()
            .Where(s => s.Name.ToLower().Contains(lower) || shown.Contains(s.StationId))
            .OrderBy(s => s.Name.Length).ThenBy(s => s.Name).Take(limit)
            .Select(s => new { s.StationId, s.Name })
            .ToDictionaryAsync(s => (long)s.StationId, s => s.Name, ct).ConfigureAwait(false);
#pragma warning restore CA1311, CA1862
    }

    /// <summary>NPC stations and player structures, with the system each is in.</summary>
    public async Task<Dictionary<long, PlaceInfo>> PlacesAsync(IEnumerable<long> placeIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.PlacesAsync(placeIds, ct).ConfigureAwait(false);
    }

    /// <summary>Every published item, on the market or not.</summary>
    public async Task<List<ItemInfo>> PublishedItemsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SdeTypes.AsNoTracking().Where(t => t.Published)
            .Select(t => new ItemInfo(t.TypeId, t.Name, t.GroupId, t.MarketGroupId, t.PackagedVolume > 0 ? t.PackagedVolume : t.Volume))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The published items right in one group of the market's tree, by the name shown.</summary>
    public async Task<List<ItemMatch>> ItemsInMarketGroupAsync(int marketGroupId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var items = await db.SdeTypes.AsNoTracking().Where(t => t.Published && t.MarketGroupId == marketGroupId)
            .Select(t => new ItemMatch(t.TypeId, t.Name)).ToListAsync(ct).ConfigureAwait(false);
        return [.. items.OrderBy(i => i.Shown, StringComparer.CurrentCulture)];
    }

    /// <summary>
    /// Items whose name holds <paramref name="text"/>, in English or as the screen shows it: the exact name first,
    /// then the names that start with it, then the rest, the shorter first.
    /// <para>⚠️ Ranked in the database, before the limit. The first so many of the alphabet, ranked afterwards, can
    /// lack the one looked for: "Nanite Repair Paste" is nowhere near the front of everything with "paste" in it.</para>
    /// </summary>
    public async Task<List<ItemMatch>> FindItemsAsync(
        string? text, ItemsOffered offered = ItemsOffered.Any, int limit = 100, CancellationToken ct = default)
    {
        var typed = text?.Trim() ?? "";
        if (typed.Length < 2) return [];

        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        // What the English column can't match. Empty in English.
        var shown = SdeNames.Find(SdeNameKind.Type, typed).Select(id => (int)id).ToList();
        var lower = typed.ToLowerInvariant();

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var types = db.SdeTypes.AsNoTracking().Where(t => t.Published);
        if (offered == ItemsOffered.OnTheMarket) types = types.Where(t => t.MarketGroupId != null);
        if (offered == ItemsOffered.Made)
            types = types.Where(t => db.SdeBlueprintProducts.Any(p => p.ProductTypeId == t.TypeId
                                         && (p.Activity == "manufacturing" || p.Activity == "reaction")));
        if (offered == ItemsOffered.MadeOrBlueprint)
            types = types.Where(t => db.SdeBlueprints.Any(b => b.TypeId == t.TypeId)
                                  || db.SdeBlueprintProducts.Any(p => p.ProductTypeId == t.TypeId
                                         && (p.Activity == "manufacturing" || p.Activity == "reaction")));

        // EF Core translates only the parameterless ToLower, so the text is folded the same way first.
#pragma warning disable CA1311, CA1862
        var found = await types
            .Where(t => t.Name.ToLower().Contains(lower) || shown.Contains(t.TypeId))
            .OrderBy(t => t.Name.ToLower() == lower ? 0 : t.Name.ToLower().StartsWith(lower) ? 1 : 2)
            .ThenBy(t => t.Name.Length).ThenBy(t => t.Name)
            .Take(limit)
            .Select(t => new ItemMatch(t.TypeId, t.Name))
            .ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore CA1311, CA1862

        // The database could rank only by the English. Each counts by whichever of its names answers better.
        return shown.Count == 0 ? found :
        [
            .. found.OrderBy(i => Math.Min(Rank(i.Name, typed), Rank(i.Shown, typed)))
                    .ThenBy(i => i.Shown.Length)
                    .ThenBy(i => i.Shown, StringComparer.CurrentCulture),
        ];
    }

    /// <summary>How well a name answers what was typed: 0 is the name itself, 1 starts with it, 2 has it somewhere.</summary>
    internal static int Rank(string name, string typed) =>
        name.Equals(typed, StringComparison.OrdinalIgnoreCase)     ? 0 :
        name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
}

/// <summary>The lookups of <see cref="GameData"/>, on a context the caller has open.</summary>
public static class GameDataQueries
{
    public static async Task<Dictionary<int, ItemInfo>> ItemsAsync(this AppDbContext db, IEnumerable<int> typeIds, CancellationToken ct = default)
    {
        var ids = typeIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await db.SdeTypes.AsNoTracking()
            .Where(t => ids.Contains(t.TypeId))
            .Select(t => new ItemInfo(t.TypeId, t.Name, t.GroupId, t.MarketGroupId, t.PackagedVolume > 0 ? t.PackagedVolume : t.Volume))
            .ToDictionaryAsync(t => t.TypeId, ct).ConfigureAwait(false);
    }

    public static async Task<Dictionary<int, string>> TypeNamesAsync(this AppDbContext db, IEnumerable<int> typeIds, CancellationToken ct = default)
    {
        var ids = typeIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await db.SdeTypes.AsNoTracking()
            .Where(t => ids.Contains(t.TypeId))
            .Select(t => new { t.TypeId, t.Name })
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct).ConfigureAwait(false);
    }

    public static async Task<Dictionary<int, SystemInfo>> SystemsAsync(this AppDbContext db, IEnumerable<int> systemIds, CancellationToken ct = default)
    {
        var ids = systemIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await (
            from s in db.SdeSolarSystems.AsNoTracking()
            where ids.Contains(s.SolarSystemId)
            join r in db.SdeRegions.AsNoTracking() on s.RegionId equals r.RegionId into regions
            from r in regions.DefaultIfEmpty()
            select new SystemInfo(s.SolarSystemId, s.Name, s.Security, s.RegionId, r == null ? "" : r.Name))
            .ToDictionaryAsync(s => s.SystemId, ct).ConfigureAwait(false);
    }

    public static Task<Dictionary<int, string>> RegionNamesAsync(this AppDbContext db, CancellationToken ct = default) =>
        db.SdeRegions.AsNoTracking().Select(r => new { r.RegionId, r.Name }).ToDictionaryAsync(r => r.RegionId, r => r.Name, ct);

    public static async Task<Dictionary<long, string>> PlaceNamesAsync(this AppDbContext db, IEnumerable<long> placeIds, CancellationToken ct = default)
    {
        var names = new Dictionary<long, string>();
        var ids = placeIds.Where(id => id > 0).Distinct().ToList();

        var stations = ids.Where(id => id < GameData.FirstStructureId).Select(id => (int)id).ToList();
        if (stations.Count > 0)
            foreach (var s in await db.SdeStations.AsNoTracking().Where(s => stations.Contains(s.StationId))
                         .Select(s => new { s.StationId, s.Name }).ToListAsync(ct).ConfigureAwait(false))
                names[s.StationId] = s.Name;

        var structures = ids.Where(id => id >= GameData.FirstStructureId).ToList();
        if (structures.Count > 0)
            foreach (var s in await db.EsiStructureNames.AsNoTracking().Where(s => structures.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name }).ToListAsync(ct).ConfigureAwait(false))
                names[s.StructureId] = s.Name;

        return names;
    }

    public static async Task<Dictionary<long, PlaceInfo>> PlacesAsync(this AppDbContext db, IEnumerable<long> placeIds, CancellationToken ct = default)
    {
        var places = new Dictionary<long, PlaceInfo>();
        var ids = placeIds.Where(id => id > 0).Distinct().ToList();

        var stations = ids.Where(id => id < GameData.FirstStructureId).Select(id => (int)id).ToList();
        if (stations.Count > 0)
            foreach (var s in await db.SdeStations.AsNoTracking().Where(s => stations.Contains(s.StationId))
                         .Select(s => new { s.StationId, s.Name, s.SolarSystemId }).ToListAsync(ct).ConfigureAwait(false))
                places[s.StationId] = new PlaceInfo(s.StationId, s.Name, s.SolarSystemId, StructureStatus.Resolved);

        var structures = ids.Where(id => id >= GameData.FirstStructureId).ToList();
        if (structures.Count > 0)
            foreach (var s in await db.EsiStructureNames.AsNoTracking().Where(s => structures.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name, s.SolarSystemId, s.Status }).ToListAsync(ct).ConfigureAwait(false))
                places[s.StructureId] = new PlaceInfo(s.StructureId, s.Name, s.SolarSystemId, (StructureStatus)s.Status);

        return places;
    }
}
