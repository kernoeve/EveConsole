using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

// CRUD for user-supplied price overrides plus the type search used to add rows. Overrides are read
// by BuildCostService and ProductionCalculatorService when they recompute, so callers should trigger
// a build-cost recalculation after editing to make changes take effect everywhere.
public class PriceOverrideService(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<PriceOverride>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.PriceOverrides.AsNoTracking()
            .OrderBy(o => o.TypeName)
            .ToListAsync(ct);
    }

    // Loaded once per recalculation by the cost calculators.
    public async Task<Dictionary<int, PriceOverride>> LoadMapAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.PriceOverrides.AsNoTracking().ToDictionaryAsync(o => o.TypeId, ct);
    }

    public async Task UpsertAsync(PriceOverride row, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        var existing = await db.PriceOverrides.FirstOrDefaultAsync(o => o.TypeId == row.TypeId, ct);
        if (existing is null)
            db.PriceOverrides.Add(row);
        else
        {
            existing.TypeName      = row.TypeName;
            existing.BuildCost     = row.BuildCost;
            existing.MarketValue   = row.MarketValue;
            existing.ContractValue = row.ContractValue;
            existing.UpdatedAt     = row.UpdatedAt;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int typeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.PriceOverrides.Where(o => o.TypeId == typeId).ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<InvTypeResult>> SearchTypesAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The English, and the types whose name in the interface language holds what was typed.
        // The results carry the English name, which an override is saved with.
        var shown = SdeNames.Find(SdeNameKind.Type, text).Select(id => (int)id).ToList();
        // ⚠️ Published items, and unpublished ones that are actually about: held by one of us or
        // seen on a contract. CCP leaves some real, tradeable things unpublished — the daily SKINR
        // reward crates ("SKINR Design Element Reward", "SKINR Sequencer Reward") among them — and
        // those were valued from contracts yet could not be found here to override. Every other
        // unpublished type stays out: the SDE holds thousands of test and placeholder entries.
        //
        // ⚠️ In two steps, not an EXISTS per type: neither assets nor contract items are indexed by
        // type, and a short search matches thousands of unpublished names — a scan of each table
        // for every one of them. Here each table is read once, for the candidates as a list.
        const int Max = 40;
        var named = db.SdeTypes.AsNoTracking()
            .Where(t => EF.Functions.Like(t.Name, $"%{text}%") || shown.Contains(t.TypeId));

        var results = await named.Where(t => t.Published)
            .OrderBy(t => t.Name).Take(Max)
            .Select(t => new InvTypeResult(t.TypeId, t.Name))
            .ToListAsync(ct);

        var unpublished = await named.Where(t => !t.Published)
            .OrderBy(t => t.Name).Take(500)
            .Select(t => new { t.TypeId, t.Name })
            .ToListAsync(ct);
        if (unpublished.Count > 0)
        {
            var ids  = unpublished.Select(u => u.TypeId).ToList();
            var seen = (await db.EsiAssets.AsNoTracking().Where(a => ids.Contains(a.TypeId))
                            .Select(a => a.TypeId).Distinct().ToListAsync(ct))
                       .Concat(await db.EsiContractItems.AsNoTracking().Where(i => ids.Contains(i.TypeId))
                            .Select(i => i.TypeId).Distinct().ToListAsync(ct))
                       .ToHashSet();
            results.AddRange(unpublished.Where(u => seen.Contains(u.TypeId))
                                        .Select(u => new InvTypeResult(u.TypeId, u.Name)));
        }

        return results.OrderBy(r => r.Name, StringComparer.Ordinal).Take(Max).ToList();
    }
}
