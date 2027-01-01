using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What an item sold for in a region, day by day.</summary>
public sealed record RegionPrices(int RegionId, string RegionName, IReadOnlyList<MarketTypeHistory> Days);

/// <summary>One order of a market's book.</summary>
public sealed record BookOrder(long OrderId, double Price, long Units, bool IsOurs);

/// <summary>What a table's details panel shows of the market round one item. Reads what is kept here; asks the game nothing.</summary>
public sealed class MarketDetailsService(IDbContextFactory<AppDbContext> dbFactory, TradeOpportunitiesService trades)
{
    /// <summary>The item's last <paramref name="days"/> days where a station or structure is; null when nothing says which region that is.</summary>
    public async Task<RegionPrices?> PricesAtAsync(long locationId, int typeId, int days, CancellationToken ct = default) =>
        await trades.RegionOfAsync(locationId, ct).ConfigureAwait(false) is { } region ? await PricesInAsync(region, typeId, days, ct).ConfigureAwait(false) : null;

    /// <summary>Jita's region: what an item sells for where nothing says which market is meant.</summary>
    private const int TheForge = 10_000_002;

    /// <summary>The same for an inventory group's scope: a station, a system or a region; everywhere is Jita's.</summary>
    public async Task<RegionPrices?> PricesInScopeAsync(string scope, long? locationId, int typeId, int days, CancellationToken ct = default)
    {
        if (locationId is not { } id || scope == "Everywhere") return await PricesInAsync(TheForge, typeId, days, ct).ConfigureAwait(false);
        if (scope == "Station") return await PricesAtAsync(id, typeId, days, ct).ConfigureAwait(false);
        var region = (int)id;
        if (scope == "System")
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            region = await db.SdeSolarSystems.AsNoTracking().Where(s => s.SolarSystemId == region).Select(s => s.RegionId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        }
        return region > 0 ? await PricesInAsync(region, typeId, days, ct).ConfigureAwait(false) : null;
    }

    public async Task<RegionPrices> PricesInAsync(int regionId, int typeId, int days, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var from = AppClock.UtcDateTime.AddDays(-days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var rows = await db.MarketTypeHistories.AsNoTracking()
            .Where(h => h.RegionId == regionId && h.TypeId == typeId && string.Compare(h.Date, from) >= 0)
            .OrderBy(h => h.Date).ToListAsync(ct).ConfigureAwait(false);
        #pragma warning restore CA1309
        var name = await db.SdeRegions.AsNoTracking().Where(r => r.RegionId == regionId).Select(r => r.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return new RegionPrices(regionId, SdeNames.Region(regionId, name ?? ""), rows);
    }

    /// <summary>What building one costs, as last worked out; null for what isn't built.</summary>
    public async Task<BuildCost?> BuildCostAsync(int typeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.BuildCosts.AsNoTracking().FirstOrDefaultAsync(b => b.TypeId == typeId, ct).ConfigureAwait(false);
    }

    /// <summary>The best orders for an item at one place, on one side of the market, the best first.</summary>
    public async Task<List<BookOrder>> BestAtAsync(long locationId, int typeId, bool buying, int most, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.MarketRawOrders.AsNoTracking()
            .Where(o => o.LocationId == locationId && o.TypeId == typeId && o.IsBuyOrder == buying)
            .Select(o => new { o.OrderId, o.Price, o.VolumeRemain, o.FetchedAt }).ToListAsync(ct).ConfigureAwait(false);
        var ours = (await db.EsiMarketOrders.AsNoTracking().Where(o => !o.IsHistory && o.TypeId == typeId).Select(o => o.OrderId).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        // Two market sources can cover one place: an order is in the book once, as last read.
        var once = rows.GroupBy(o => o.OrderId).Select(g => g.MaxBy(o => o.FetchedAt)!).Select(o => new BookOrder(o.OrderId, o.Price, o.VolumeRemain, ours.Contains(o.OrderId)));
        return [.. (buying ? once.OrderByDescending(o => o.Price) : once.OrderBy(o => o.Price)).Take(most)];
    }
}
