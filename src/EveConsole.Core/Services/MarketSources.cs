using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A source of market prices, as the pickers offer it.</summary>
/// <param name="Method">One of <see cref="MarketMethod"/>.</param>
/// <param name="Name">As stored; <paramref name="Shown"/> is as Settings names it.</param>
public sealed record MarketSource(int Id, string Name, string Shown, string Method, long LocationId, bool IsEnabled);

/// <summary>The sources of market prices set up in Settings, in their order there.</summary>
public sealed class MarketSources(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<MarketSource>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.MarketPricingConfigs.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.LocationName, c.Method, c.LocationId, c.IsEnabled })
            .ToListAsync(ct).ConfigureAwait(false);
        var places = await MarketSourceNames.PlacesAsync(db, rows.Select(c => c.LocationId), ct).ConfigureAwait(false);
        return [.. rows.Select(c => new MarketSource(c.Id, c.LocationName,
            MarketSourceNames.Shown(c.LocationId, c.LocationName, places.GetValueOrDefault(c.LocationId)), c.Method, c.LocationId, c.IsEnabled))];
    }
}

/// <summary>
/// A market source's name as the screens show it. The name is the user's to edit and is shown as
/// stored — except while it is still exactly the English name of the NPC station or region the
/// source reads, as picking one leaves it: that is shown in the interface language.
///
/// <para>⚠️ Display only. A source is saved, remembered and matched by its stored name.</para>
/// </summary>
public static class MarketSourceNames
{
    /// <summary>The English names of the NPC stations and regions among these location ids, by id:
    /// what a stored name is held against.</summary>
    public static async Task<Dictionary<long, string>> PlacesAsync(
        AppDbContext db, IEnumerable<long> locationIds, CancellationToken ct = default)
    {
        var ids        = locationIds.Distinct().ToList();
        var stationIds = ids.Where(id => id is >= 60_000_000 and <= 63_999_999).Select(id => (int)id).ToList();
        var regionIds  = ids.Where(id => id is >= 10_000_000 and <= 10_999_999).Select(id => (int)id).ToList();

        var places = new Dictionary<long, string>();
        if (stationIds.Count > 0)
            foreach (var s in await db.SdeStations.AsNoTracking().Where(s => stationIds.Contains(s.StationId))
                         .Select(s => new { s.StationId, s.Name }).ToListAsync(ct))
                places[s.StationId] = s.Name;
        if (regionIds.Count > 0)
            foreach (var r in await db.SdeRegions.AsNoTracking().Where(r => regionIds.Contains(r.RegionId))
                         .Select(r => new { r.RegionId, r.Name }).ToListAsync(ct))
                places[r.RegionId] = r.Name;
        return places;
    }

    /// <summary>The name shown for a source reading <paramref name="locationId"/>, stored as
    /// <paramref name="stored"/>; <paramref name="placeEnglish"/> is that place's English name, when
    /// it is a station or region.</summary>
    public static string Shown(long locationId, string stored, string? placeEnglish) =>
        placeEnglish is not null && stored == placeEnglish ? SdeNames.Location(locationId, stored) : stored;
}
