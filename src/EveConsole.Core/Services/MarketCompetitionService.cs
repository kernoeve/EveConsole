using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>Someone else's best order against one of ours: what they ask or bid, and where it was placed. A buy order placed
/// elsewhere can still reach a station, by its range.</summary>
public sealed record RivalOrder(decimal Price, long LocationId, string Range);

/// <summary>
/// The best competing order per (type, location), and which locations we can actually see.
///
/// The distinction between "nobody else is bidding" and "we cannot see this station" is the
/// whole reason this is a type rather than a dictionary: the second silently reads as the first,
/// and the first is good news.
/// </summary>
public sealed class CompetingOrders
{
    private readonly Dictionary<(int TypeId, long LocationId), RivalOrder> _best;
    private readonly HashSet<long> _tracked;

    internal CompetingOrders(Dictionary<(int, long), RivalOrder> best, HashSet<long> tracked)
    {
        _best    = best;
        _tracked = tracked;
    }

    /// <summary>Whether the public book covers this station at all. False means unknown, not clear.</summary>
    public bool IsTracked(long locationId) => _tracked.Contains(locationId);

    /// <summary>The highest bid, or the lowest asking price, from someone other than us. Null when there is
    /// no other order, or when the location is untracked — check <see cref="IsTracked"/> to tell those apart.</summary>
    public RivalOrder? Best(int typeId, long locationId) => _best.GetValueOrDefault((typeId, locationId));

    /// <summary>Its price alone.</summary>
    public decimal? BestPrice(int typeId, long locationId) => Best(typeId, locationId)?.Price;
}

/// <summary>
/// Reads the public order book for competition checks.
///
/// Shared because more than one feature needs the same answer — Market Orders, the Standing Buy Orders
/// tool and the worklist's inventory-level rules all ask "am I being outbid here" — and two
/// implementations of that would eventually disagree about the things it is easy to get
/// wrong: excluding our own orders, treating an untracked station as uncontested, and missing a bid
/// placed elsewhere that reaches the station.
/// </summary>
public class MarketCompetitionService(IDbContextFactory<AppDbContext> dbFactory, SystemGraph graph)
{
    /// <summary>The widest a buy order can be, in jumps, short of its whole region.</summary>
    private const int WidestRange = 40;

    /// <param name="ourOrderIds">Our own order ids. They appear in the public book too, so
    /// without excluding them every order compares against itself and never looks outbid.</param>
    public async Task<CompetingOrders> LoadBuyAsync(
        IReadOnlyList<int> typeIds, IReadOnlyList<long> locationIds,
        IReadOnlyCollection<long> ourOrderIds, CancellationToken ct = default)
    {
        if (typeIds.Count == 0 || locationIds.Count == 0) return new CompetingOrders([], []);

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Every bid placed at one of the stations, and every one whose range could reach another.
        var rows = await db.MarketRawOrders.AsNoTracking()
            .Where(m => m.IsBuyOrder && typeIds.Contains(m.TypeId) && (locationIds.Contains(m.LocationId) || m.Range != "station"))
            .Select(m => new { m.OrderId, m.TypeId, m.LocationId, m.SystemId, m.Range, m.Price })
            .ToListAsync(ct);
        var ours   = ourOrderIds as HashSet<long> ?? ourOrderIds.ToHashSet();
        var rivals = rows.Where(m => !ours.Contains(m.OrderId)).DistinctBy(m => m.OrderId).ToList();

        var best = new Dictionary<(int, long), RivalOrder>();
        void Bid(int typeId, long at, double price, long from, string range)
        {
            if (!best.TryGetValue((typeId, at), out var b) || (decimal)price > b.Price) best[(typeId, at)] = new RivalOrder((decimal)price, from, range);
        }
        var here = locationIds.ToHashSet();
        foreach (var m in rivals)
            if (here.Contains(m.LocationId)) Bid(m.TypeId, m.LocationId, m.Price, m.LocationId, m.Range);

        // ⚠️ NPC stations only: a bid placed elsewhere can't be sold to from inside a player's structure.
        var stations = locationIds.Where(id => id < GameData.FirstStructureId).ToList();
        var ranged   = rivals.Where(m => m.Range != "station").ToList();
        if (stations.Count > 0 && ranged.Count > 0)
        {
            // The book of a structure doesn't say which system it is in.
            var places    = await db.PlacesAsync(stations.Concat(ranged.Where(m => m.SystemId == 0).Select(m => m.LocationId)), ct);
            int SystemOf(long place, int known) => known > 0 ? known : places.GetValueOrDefault(place)?.SystemId ?? 0;
            var systems   = await db.SystemsAsync(stations.Select(s => SystemOf(s, 0)).Concat(ranged.Select(m => SystemOf(m.LocationId, m.SystemId))), ct);
            foreach (var station in stations)
            {
                if (!systems.TryGetValue(SystemOf(station, 0), out var system)) continue;
                Dictionary<int, int>? jumps = null;
                foreach (var m in ranged)
                {
                    // Never across the edge of a region, however few the jumps.
                    if (m.LocationId == station || !systems.TryGetValue(SystemOf(m.LocationId, m.SystemId), out var from) || from.RegionId != system.RegionId) continue;
                    if (best.TryGetValue((m.TypeId, station), out var b) && (decimal)m.Price <= b.Price) continue;
                    var reaches = m.Range switch
                    {
                        "region"      => true,
                        "solarsystem" => from.SystemId == system.SystemId,
                        _             => int.TryParse(m.Range, out var range)
                                         && (jumps ??= await graph.DistancesWithinAsync(system.SystemId, WidestRange, ct)).TryGetValue(from.SystemId, out var away)
                                         && away <= range,
                    };
                    if (reaches) Bid(m.TypeId, station, m.Price, m.LocationId, m.Range);
                }
            }
        }
        return new CompetingOrders(best, await TrackedAsync(db, locationIds, ct));
    }

    /// <summary>The lowest asking price at each station. A cheaper one elsewhere is another trip for the buyer, so it isn't counted.</summary>
    /// <param name="ourOrderIds">As for <see cref="LoadBuyAsync"/>.</param>
    public async Task<CompetingOrders> LoadSellAsync(
        IReadOnlyList<int> typeIds, IReadOnlyList<long> locationIds,
        IReadOnlyCollection<long> ourOrderIds, CancellationToken ct = default)
    {
        if (typeIds.Count == 0 || locationIds.Count == 0) return new CompetingOrders([], []);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.MarketRawOrders.AsNoTracking()
            .Where(m => !m.IsBuyOrder && typeIds.Contains(m.TypeId) && locationIds.Contains(m.LocationId))
            .Select(m => new { m.OrderId, m.TypeId, m.LocationId, m.Range, m.Price })
            .ToListAsync(ct);
        var ours = ourOrderIds as HashSet<long> ?? ourOrderIds.ToHashSet();
        var best = rows.Where(m => !ours.Contains(m.OrderId))
            .GroupBy(m => (m.TypeId, m.LocationId))
            .ToDictionary(g => g.Key, g => g.MinBy(m => m.Price)!)
            .ToDictionary(g => g.Key, g => new RivalOrder((decimal)g.Value.Price, g.Value.LocationId, g.Value.Range));
        return new CompetingOrders(best, await TrackedAsync(db, locationIds, ct));
    }

    // A location with any rows at all is being tracked, even when this particular item has
    // no other bidder — otherwise "no rows for this type" and "no data for this station"
    // would be indistinguishable.
    private static async Task<HashSet<long>> TrackedAsync(AppDbContext db, IReadOnlyList<long> locationIds, CancellationToken ct) =>
        await db.MarketRawOrders.AsNoTracking()
            .Where(m => locationIds.Contains(m.LocationId))
            .Select(m => m.LocationId).Distinct()
            .ToHashSetAsync(ct);
}
