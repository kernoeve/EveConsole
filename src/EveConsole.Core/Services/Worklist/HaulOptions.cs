using EveConsole.Data;
using EveConsole.Localization;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Worklist;

/// <summary>A hull a lane can be planned in. The name is English.</summary>
public sealed record HaulHull(int TypeId, string Name, double Capacity);

/// <summary>A station a haul can be sent to, named as the screen names it.</summary>
public sealed record HaulStation(long Id, string Name, int SystemId, string SystemName);

/// <summary>What the Hauling tab offers for a lane: the hulls, and the stations a trip can end at.</summary>
public sealed class HaulOptions(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>The hulls offered — see <see cref="HaulHulls"/>. Grouped as the SDE groups them, smallest first, then by
    /// name as shown.</summary>
    public async Task<List<HaulHull>> HullsAsync(CancellationToken ct = default)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ships = await db.SdeTypes.AsNoTracking()
            .Where(t => HaulHulls.Groups.Contains(t.GroupId) && t.Published)
            .Select(t => new { t.TypeId, t.GroupId, t.Name, t.Capacity })
            .ToListAsync(ct).ConfigureAwait(false);
        return
        [
            .. ships
                .OrderBy(t => Array.IndexOf(HaulHulls.Groups, t.GroupId))
                .ThenBy(t => SdeNames.Type(t.TypeId, t.Name), StringComparer.CurrentCulture)
                .Select(t => new HaulHull(t.TypeId, t.Name, t.Capacity)),
        ];
    }

    /// <summary>
    /// The stations a trip could be sent to: the structures the Structure Browser knows and the
    /// corporation's own, and the NPC stations something of ours is in. Not every station in New
    /// Eden — a staging or drop-off station is one the operation already uses.
    /// </summary>
    public async Task<List<HaulStation>> StationsAsync(CancellationToken ct = default)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var found = new Dictionary<long, (string Name, int System)>();

        foreach (var s in await db.Structures.AsNoTracking()
                     .Where(s => s.Name != "" && s.SolarSystemId != 0)
                     .Select(s => new { s.StructureId, s.Name, s.SolarSystemId }).ToListAsync(ct).ConfigureAwait(false))
            found[s.StructureId] = (s.Name, s.SolarSystemId);

        foreach (var s in await db.EsiCorpStructures.AsNoTracking()
                     .Where(s => s.Name != "" && s.SystemId != 0)
                     .Select(s => new { s.StructureId, s.Name, s.SystemId }).ToListAsync(ct).ConfigureAwait(false))
            found.TryAdd(s.StructureId, (s.Name, s.SystemId));

        var roots = (await db.EsiAssets.AsNoTracking().Select(a => a.RootLocationId).Distinct().ToListAsync(ct).ConfigureAwait(false))
            .Where(id => id is > 0 and < int.MaxValue).Select(id => (int)id).ToList();
        foreach (var s in await db.SdeStations.AsNoTracking()
                     .Where(s => roots.Contains(s.StationId))
                     .Select(s => new { s.StationId, s.Name, s.SolarSystemId }).ToListAsync(ct).ConfigureAwait(false))
            found.TryAdd(s.StationId, (SdeNames.Station(s.StationId, s.Name), s.SolarSystemId));

        var systems = await db.SystemsAsync(found.Values.Select(v => v.System), ct).ConfigureAwait(false);

        return
        [
            .. found
                .Select(kv => new HaulStation(kv.Key, kv.Value.Name, kv.Value.System, systems.GetValueOrDefault(kv.Value.System)?.Shown ?? ""))
                .OrderBy(s => s.Name, StringComparer.CurrentCulture),
        ];
    }
}
