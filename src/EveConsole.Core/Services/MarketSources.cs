using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A source of market prices, as the pickers offer it.</summary>
/// <param name="Method">One of <see cref="MarketMethod"/>.</param>
/// <param name="Name">As stored; <paramref name="Shown"/> is as Settings names it.</param>
public sealed record MarketSource(int Id, string Name, string Shown, string Method, long LocationId, bool IsEnabled);

/// <summary>What Settings saves of a source.</summary>
/// <param name="LocationId">Null when what was typed is no id: the one stored is kept.</param>
public sealed record MarketSourceEdit(int Id, string Method, string LocationName, long? LocationId, string PriceType,
    long? AuthCharId, bool IsEnabled, long? StationFilter, bool UsePercentileFilter, double PercentilePercent);

/// <summary>The sources of market prices set up in Settings, in their order there, and the default pricing that uses them.</summary>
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

    // ── For Settings, which edits them ──────────────────────────────────────

    /// <summary>The sources as stored, and the English names of the stations and regions they read.</summary>
    public async Task<(List<MarketPricingConfig> Sources, Dictionary<long, string> Places)> StoredAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.MarketPricingConfigs.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        return (rows, await MarketSourceNames.PlacesAsync(db, rows.Select(r => r.LocationId), ct).ConfigureAwait(false));
    }

    public async Task<MarketPricingConfig?> FindAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.MarketPricingConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false);
    }

    /// <summary>Stores a new source, which has its id afterwards.</summary>
    public async Task<MarketPricingConfig> AddAsync(MarketPricingConfig config)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        db.MarketPricingConfigs.Add(config);
        await db.SaveChangesAsync().ConfigureAwait(false);
        return config;
    }

    /// <summary>Writes these sources as edited, together. One removed since is left out.</summary>
    public async Task SaveAsync(IReadOnlyList<MarketSourceEdit> edits)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        foreach (var r in edits)
        {
            if (await db.MarketPricingConfigs.FindAsync(r.Id).ConfigureAwait(false) is not { } config) continue;

            config.Method               = r.Method;
            config.LocationName         = r.LocationName;
            if (r.LocationId is { } id) config.LocationId = id;
            config.PriceType            = r.PriceType;
            config.AuthCharId           = r.AuthCharId;
            config.IsEnabled            = r.IsEnabled;
            config.StationFilter        = r.StationFilter;
            config.UsePercentileFilter  = r.UsePercentileFilter;
            config.PercentilePercent    = r.PercentilePercent;
        }
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    /// <summary>Takes a source away with the prices and orders read for it.</summary>
    public async Task RemoveAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        if (await db.MarketPricingConfigs.FindAsync(id).ConfigureAwait(false) is not { } config) return;

        await db.MarketItemPrices.Where(p => p.ConfigId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        // Its orders too: left behind, they went on being read by what lists every source's orders.
        await MarketPricingService.DeleteRawOrdersAsync(id, db).ConfigureAwait(false);
        db.MarketPricingConfigs.Remove(config);
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    /// <summary>The stations and structures something is on sale at, in what a source last read.</summary>
    public async Task<List<long>> SellLocationsAsync(int configId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.MarketRawOrders.AsNoTracking()
            .Where(o => o.ConfigId == configId && !o.IsBuyOrder)
            .Select(o => o.LocationId).Distinct().OrderBy(id => id)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The default pricing; null when none was ever saved.</summary>
    public async Task<MarketDefaultSettings?> DefaultsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(d => d.Id == 1, ct).ConfigureAwait(false);
    }

    /// <summary>Writes the whole of the default pricing.</summary>
    public async Task SaveDefaultsAsync(MarketDefaultSettings d)
    {
        // ⚠️ The yes-or-no ones go in as bool, never 1/0: BOOLEAN on PostgreSQL, which refuses an integer
        // and so failed the whole save there. SQLite stores a bool as 1/0 anyway.
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "MarketDefaultSettings"
                ("Id", "AssetValueConfigId", "AssetValuePriceType",
                 "ManufacturingConfigId", "ManufacturingPriceType", "MissingPriceMarkupPct",
                 "FilterLowballBuyOrders", "LowballBuyOrderThresholdPct",
                 "PurchaseWhenCheaper", "PurchaseThresholdPct",
                 "ContractAverageDays", "ContractCheckEnabled", "ContractCheckPct",
                 "ContractMinCountEnabled", "ContractMinCount",
                 "NetWorthBuildCapEnabled", "NetWorthBuildCapPct", "AcquisitionDays",
                 "IgnoreContractPrices")
            VALUES
                (1, {d.AssetValueConfigId}, {d.AssetValuePriceType},
                 {d.ManufacturingConfigId}, {d.ManufacturingPriceType}, {d.MissingPriceMarkupPct},
                 {d.FilterLowballBuyOrders}, {d.LowballBuyOrderThresholdPct},
                 {d.PurchaseWhenCheaper}, {d.PurchaseThresholdPct},
                 {d.ContractAverageDays}, {d.ContractCheckEnabled}, {d.ContractCheckPct},
                 {d.ContractMinCountEnabled}, {d.ContractMinCount},
                 {d.NetWorthBuildCapEnabled}, {d.NetWorthBuildCapPct}, {d.AcquisitionDays},
                 {d.IgnoreContractPrices})
            ON CONFLICT("Id") DO UPDATE SET
                "IgnoreContractPrices"         = excluded."IgnoreContractPrices",
                "AcquisitionDays"              = excluded."AcquisitionDays",
                "ContractAverageDays"          = excluded."ContractAverageDays",
                "ContractCheckEnabled"         = excluded."ContractCheckEnabled",
                "ContractCheckPct"             = excluded."ContractCheckPct",
                "ContractMinCountEnabled"      = excluded."ContractMinCountEnabled",
                "ContractMinCount"             = excluded."ContractMinCount",
                "NetWorthBuildCapEnabled"      = excluded."NetWorthBuildCapEnabled",
                "NetWorthBuildCapPct"          = excluded."NetWorthBuildCapPct",
                "AssetValueConfigId"          = excluded."AssetValueConfigId",
                "AssetValuePriceType"         = excluded."AssetValuePriceType",
                "ManufacturingConfigId"        = excluded."ManufacturingConfigId",
                "ManufacturingPriceType"       = excluded."ManufacturingPriceType",
                "MissingPriceMarkupPct"        = excluded."MissingPriceMarkupPct",
                "FilterLowballBuyOrders"       = excluded."FilterLowballBuyOrders",
                "LowballBuyOrderThresholdPct"  = excluded."LowballBuyOrderThresholdPct",
                "PurchaseWhenCheaper"          = excluded."PurchaseWhenCheaper",
                "PurchaseThresholdPct"         = excluded."PurchaseThresholdPct"
            """).ConfigureAwait(false);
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
                         .Select(s => new { s.StationId, s.Name }).ToListAsync(ct).ConfigureAwait(false))
                places[s.StationId] = s.Name;
        if (regionIds.Count > 0)
            foreach (var r in await db.SdeRegions.AsNoTracking().Where(r => regionIds.Contains(r.RegionId))
                         .Select(r => new { r.RegionId, r.Name }).ToListAsync(ct).ConfigureAwait(false))
                places[r.RegionId] = r.Name;
        return places;
    }

    /// <summary>The name shown for a source reading <paramref name="locationId"/>, stored as
    /// <paramref name="stored"/>; <paramref name="placeEnglish"/> is that place's English name, when
    /// it is a station or region.</summary>
    public static string Shown(long locationId, string stored, string? placeEnglish) =>
        placeEnglish is not null && stored == placeEnglish ? SdeNames.Location(locationId, stored) : stored;
}
