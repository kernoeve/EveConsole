using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services.Intel;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What a saved route holds: its stops, the start first, and how it is planned.</summary>
public sealed record RouteTrip(IReadOnlyList<int> Stops, bool ReturnsToStart, RoutePreference Preference, bool UseBridges, bool UseWormholes, string ShipSize)
{
    public bool SameAs(RouteTrip other) => Stops.SequenceEqual(other.Stops) && this with { Stops = other.Stops } == other;
}

/// <summary>A route saved under a name, and how many jumps it was then.</summary>
public sealed record NamedRoute(long Id, string Name, RouteTrip Trip, int Jumps);

/// <summary>Routes saved under a name. In the database, so every PC on a shared one offers the same list.</summary>
public sealed class SavedRouteStore(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<NamedRoute>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.SavedRoutes.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        return [.. rows.Select(r => new NamedRoute(r.Id, r.Name, new RouteTrip(CharacterRouteStore.Decode(r.Stops), r.ReturnsToStart,
                Enum.TryParse<RoutePreference>(r.Preference, out var p) ? p : RoutePreference.Shortest, r.UseBridges, r.UseWormholes, r.ShipSize), r.Jumps))
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Saves over route <paramref name="id"/>, or as a new one when null or since deleted. Returns its id.</summary>
    public async Task<long> SaveAsync(long? id, string name, RouteTrip trip, int jumps, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = id is { } existing ? await db.SavedRoutes.FirstOrDefaultAsync(r => r.Id == existing, ct).ConfigureAwait(false) : null;
        // The name of one that is there stays: another PC may have given it a new one since.
        if (row is null) db.SavedRoutes.Add(row = new SavedRoute { Name = name });
        row.Stops          = CharacterRouteStore.Encode(trip.Stops);
        row.ReturnsToStart = trip.ReturnsToStart;
        row.Preference     = trip.Preference.ToString();
        row.UseBridges     = trip.UseBridges;
        row.UseWormholes   = trip.UseWormholes;
        row.ShipSize       = trip.ShipSize;
        row.Jumps          = jumps;
        row.UpdatedAt      = AppClock.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return row.Id;
    }

    public async Task RenameAsync(long id, string name, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.SavedRoutes.Where(r => r.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Name, name).SetProperty(r => r.UpdatedAt, AppClock.UtcNow), ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.SavedRoutes.Where(r => r.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }
}
