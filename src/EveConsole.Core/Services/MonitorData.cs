using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A corporation the loyalty point sweep has checked. The name is the game data's English one.</summary>
public sealed record LpStoreCorporation(int CorporationId, string Name, bool HasStore, int OfferCount, DateTime? LastCheckedAt);

/// <summary>A source of market prices and when it was last read.</summary>
public sealed record MarketRefresh(string Name, string Method, DateTimeOffset? LastRefreshed);

/// <summary>What the activity monitor shows from the database, beside what the running services tell it themselves.</summary>
public sealed class MonitorData(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>Every alarm, by name.</summary>
    public async Task<List<Alarm>> AlarmsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Alarms.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>How many characters, corporations and the like have their name kept here.</summary>
    public async Task<int> KnownNamesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.UniverseNames.CountAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Every corporation the sweep has checked, in no order.</summary>
    public async Task<List<LpStoreCorporation>> LpStoreCorporationsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.EsiLpStoreCorps.AsNoTracking()
            .Join(db.SdeNpcCorporations.AsNoTracking(), c => c.CorporationId, n => n.CorporationId,
                  (c, n) => new LpStoreCorporation(c.CorporationId, n.Name, c.HasStore, c.OfferCount, c.LastCheckedAt))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The sources of market prices in use, in their order in Settings.</summary>
    public async Task<List<MarketRefresh>> MarketRefreshesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.MarketPricingConfigs.AsNoTracking()
            .Where(c => c.IsEnabled)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
            .Select(c => new MarketRefresh(c.LocationName, c.Method, c.LastRefreshed))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>When each of an owner's endpoints was last read, by endpoint.</summary>
    public async Task<Dictionary<string, ApiCallRecord>> EsiCallsAsync(string ownerType, long ownerId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.EsiCallRecords.AsNoTracking()
            .Where(r => r.OwnerId == ownerId && r.OwnerType == ownerType)
            .ToDictionaryAsync(r => r.Endpoint, ct).ConfigureAwait(false);
    }
}
