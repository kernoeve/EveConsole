using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Worklist;

/// <summary>One industry job that produced, or will produce, something the operation sells.</summary>
/// <param name="Item">Its product's English name, or null where the game's data has none.</param>
/// <param name="IsFinalProduct">An inventory rule marks its product as one.</param>
/// <param name="IsOrdered">A customer has ordered its product, now or before.</param>
/// <param name="BuildCost">Of the whole job, at the prices of the day it ended.</param>
/// <param name="MarketValue">What the output would have fetched that day, not what anybody paid.</param>
public sealed record FinalProductJob(
    int JobId, int TypeId, string? Item, bool IsFinalProduct, bool IsOrdered, string Status,
    int Runs, long Units, DateTime Started, DateTime Completed,
    double BuildCost, double MarketValue, PrintKind Print);

/// <summary>What the work was ultimately for: the jobs that made the things the operation sells.</summary>
public sealed class FinalProductsService(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<FinalProductJob>> JobsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // ── What counts as a final product ────────────────────────────────────
        var finalGroups = await db.WorklistInvRules.AsNoTracking()
            .Where(r => r.Enabled && r.IsFinalProduct)
            .Select(r => r.GroupId)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);

        var finalTypes = finalGroups.Count == 0
            ? []
            : await db.InvLevelItems.AsNoTracking()
                .Where(i => finalGroups.Contains(i.GroupId))
                .Select(i => i.TypeId)
                .Distinct()
                .ToListAsync(ct).ConfigureAwait(false);

        var orderTypes = await db.TrackedOrders.AsNoTracking()
            .Select(o => o.TypeId)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);

        var finalSet = finalTypes.ToHashSet();
        var orderSet = orderTypes.ToHashSet();

        var typeIds = finalSet.Union(orderSet).ToList();
        if (typeIds.Count == 0) return [];

        // ── The jobs ──────────────────────────────────────────────────────────
        // Cancelled jobs produced nothing and cost nothing worth reporting; everything else,
        // finished or still running, belongs on the record.
        var jobs = await db.EsiIndustryJobs.AsNoTracking()
            .Where(j => j.ProductTypeId != null
                     && typeIds.Contains(j.ProductTypeId!.Value)
                     && j.Status != "cancelled")
            .Select(j => new
            {
                j.JobId, j.ProductTypeId, j.Runs, j.Status, j.ActivityId,
                j.StartDate, j.EndDate, j.CompletedDate,
            })
            .ToListAsync(ct).ConfigureAwait(false);

        if (jobs.Count == 0) return [];

        var names = await db.TypeNamesAsync(typeIds, ct).ConfigureAwait(false);

        // A run is not a unit. Reactions especially produce in batches, and pricing a job by its
        // run count would understate every one of them.
        var perRun = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => typeIds.Contains(p.ProductTypeId)
                     && (p.Activity == "manufacturing" || p.Activity == "reaction"))
            .GroupBy(p => p.ProductTypeId)
            .Select(g => new { TypeId = g.Key, Qty = g.Max(x => x.Quantity) })
            .ToDictionaryAsync(x => x.TypeId, x => Math.Max(1, x.Qty), ct).ConfigureAwait(false);

        // ── Prices, by day ────────────────────────────────────────────────────
        // ⚠️ Only the type filter goes into SQL. Date is stored as text and the as-of rule is a
        // walk rather than a comparison, so the series come back whole and are searched here.
        var snaps = await db.TypePriceSnapshots.AsNoTracking()
            .Where(s => typeIds.Contains(s.TypeId))
            .Select(s => new { s.TypeId, s.Date, s.MarketValue, s.BuildCost })
            .ToListAsync(ct).ConfigureAwait(false);

        var buildBy = snaps
            .Where(s => s.BuildCost != null)
            .GroupBy(s => s.TypeId)
            .ToDictionary(g => g.Key, g => g
                .Select(s => (s.Date, Value: s.BuildCost!.Value))
                .OrderBy(s => s.Date, StringComparer.Ordinal)
                .ToList());

        var marketBy = snaps
            .Where(s => s.MarketValue != null)
            .GroupBy(s => s.TypeId)
            .ToDictionary(g => g.Key, g => g
                .Select(s => (s.Date, Value: s.MarketValue!.Value))
                .OrderBy(s => s.Date, StringComparer.Ordinal)
                .ToList());

        var today = AppClock.UtcDateTime.Date;
        var list  = new List<FinalProductJob>(jobs.Count);

        foreach (var j in jobs)
        {
            ct.ThrowIfCancellationRequested();

            var typeId = j.ProductTypeId!.Value;

            // Finished when it says so, otherwise when it is due. A running job's figures are as
            // good as today's prices.
            var completed = (j.CompletedDate ?? j.EndDate).UtcDateTime.Date;

            // ⚠️ The same rule the Sales Tracker uses: the day itself, else the next day carrying
            // a figure, else the last one before it. A price file with a gap on the day a job
            // landed is normal, and looking only backwards reports nothing at all on a database
            // whose snapshots all postdate the job.
            var asOf  = (completed > today ? today : completed).ToString("yyyy-MM-dd");
            var units = (long)j.Runs * perRun.GetValueOrDefault(typeId, 1);

            var unitBuild  = buildBy.TryGetValue(typeId, out var bs)
                           ? TypePriceHistoryService.ValueAsOf(bs, asOf) : null;
            var unitMarket = marketBy.TryGetValue(typeId, out var ms)
                           ? TypePriceHistoryService.ValueAsOf(ms, asOf) : null;

            list.Add(new FinalProductJob(
                j.JobId, typeId,
                names.GetValueOrDefault(typeId),
                finalSet.Contains(typeId), orderSet.Contains(typeId),
                j.Status,
                j.Runs, units,
                j.StartDate.UtcDateTime.Date, completed,
                (unitBuild  ?? 0) * units,
                (unitMarket ?? 0) * units,
                // A final product that is itself a blueprint: copying and invention make copies,
                // research works on the original. See PrintLabel.
                j.ActivityId switch
                {
                    5 or 8 => PrintKind.Copy,
                    3 or 4 => PrintKind.Original,
                    _      => PrintKind.None,
                }));
        }

        return list;
    }
}
