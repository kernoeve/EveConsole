using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Pi;

/// <summary>Reads what <see cref="PiPlanetFinder"/> needs: the systems of an area and their planets.</summary>
public sealed class PiPlanetFinderService(IDbContextFactory<AppDbContext> dbFactory, SystemGraph graph, PiService pi)
{
    private const int PlanetKind = 0;

    private (PiStaticData Data, PiPlanetFinder Finder)? _finder;

    public async Task<PiPlanetFinder> FinderAsync(CancellationToken ct = default)
    {
        var sd = await pi.StaticDataAsync(ct).ConfigureAwait(false);
        if (_finder is { } kept && ReferenceEquals(kept.Data, sd)) return kept.Finder;
        var made = new PiPlanetFinder(sd);
        _finder = (sd, made);
        return made;
    }

    /// <summary>English names of every product the finder knows, and of the planet types.</summary>
    public async Task<Dictionary<int, string>> NamesAsync(PiPlanetFinder finder, CancellationToken ct = default)
    {
        var sd = await pi.StaticDataAsync(ct).ConfigureAwait(false);
        return await pi.TypeNamesAsync([.. finder.Products.Select(p => p.TypeId), .. sd.PlanetTypes.Keys], ct).ConfigureAwait(false);
    }

    /// <summary>The systems up to so many gate jumps away, the nearest first. Only the system itself
    /// where no gate leads out of it.</summary>
    public async Task<IReadOnlyList<PiFinderSystem>> NearAsync(int systemId, int jumps, CancellationToken ct = default)
    {
        var distance = await graph.DistancesWithinAsync(systemId, jumps, ct).ConfigureAwait(false);
        var ids      = distance.Keys.ToList();
        return await ReadAsync(q => q.Where(s => ids.Contains(s.SolarSystemId)), distance, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<PiFinderSystem>> RegionAsync(int regionId, CancellationToken ct = default) =>
        ReadAsync(q => q.Where(s => s.RegionId == regionId), null, ct);

    private async Task<IReadOnlyList<PiFinderSystem>> ReadAsync(
        Func<IQueryable<Models.SdeSolarSystem>, IQueryable<Models.SdeSolarSystem>> area, Dictionary<int, int>? distance, CancellationToken ct)
    {
        var sd = await pi.StaticDataAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var systems = await area(db.SdeSolarSystems.AsNoTracking())
            .Select(s => new { s.SolarSystemId, s.Name, s.Security, s.RegionId }).ToListAsync(ct).ConfigureAwait(false);
        var regions = await db.RegionNamesAsync(ct).ConfigureAwait(false);

        // ⚠️ Only the types something can be extracted from: a shattered planet has a type of its own,
        // and no command center lands on it.
        var typeIds = sd.PlanetTypes.Keys.ToList();
        var planets = await (
            from c in db.SdeCelestials.AsNoTracking()
            join s in area(db.SdeSolarSystems.AsNoTracking()) on c.SolarSystemId equals s.SolarSystemId
            where c.Kind == PlanetKind && typeIds.Contains(c.TypeId)
            select new { c.ItemId, c.Name, c.SolarSystemId, c.TypeId, c.Radius }).ToListAsync(ct).ConfigureAwait(false);
        var bySystem = planets.ToLookup(p => p.SolarSystemId);

        return [.. systems
            .Select(s => new PiFinderSystem(s.SolarSystemId, s.Name, s.Security, s.RegionId, regions.GetValueOrDefault(s.RegionId, ""),
                distance is null ? null : distance.GetValueOrDefault(s.SolarSystemId),
                [.. bySystem[s.SolarSystemId].OrderBy(p => p.ItemId)
                    .Select(p => new PiFinderPlanet((int)p.ItemId, p.Name, p.TypeId, sd.PlanetTypes[p.TypeId], p.Radius ?? 0))]))
            .Where(s => s.Planets.Count > 0)
            .OrderBy(s => s.Jumps ?? 0).ThenBy(s => s.Name, StringComparer.Ordinal)];
    }
}
