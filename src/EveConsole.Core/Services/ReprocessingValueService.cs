using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Services;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "The recalculation gate holds no unmanaged resources, and the service lives as long as the app.")]
public class ReprocessingValueService(
    IServiceScopeFactory    scopeFactory,
    ReprocessingYields      yields,
    TypePriceHistoryService history,
    AppErrorLogger          errorLogger)
{
    // One at a time: a price refresh, a changed setting and a trained skill each start one, and two at once would
    // both write every row.
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The yields the stored values were last worked out at, by this client.</summary>
    private string? _signature;

    /// <summary>The yields changed: works the values out again, and today's row of each item's history. The days before stay as they were.</summary>
    public async Task RecalculateForYieldsAsync(CancellationToken ct = default)
    {
        await RecalculateAllAsync(ct).ConfigureAwait(false);
        await history.RecalculateAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The same, when a character's yields are used and a skill, an implant or the facility has changed them.</summary>
    public async Task FollowYieldsAsync(CancellationToken ct = default)
    {
        if (yields.Source != YieldSource.Character) return;
        try
        {
            if ((await yields.LoadAsync(ct).ConfigureAwait(false)).Signature == _signature) return;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { errorLogger.Log("ReprocessingValueService", "FollowYieldsAsync", ex); return; }
        await RecalculateForYieldsAsync(ct).ConfigureAwait(false);
    }

    public async Task RecalculateAllAsync(CancellationToken ct = default)
    {
        try { await _gate.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        try
        {
            var rates = await yields.LoadAsync(ct);
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var settings = await db.MarketDefaultSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == 1, ct);
            if (settings?.AssetValueConfigId is not int configId) return;

            var priceType = settings.AssetValuePriceType;
            var rawPrices = await db.MarketItemPrices.AsNoTracking()
                .Where(p => p.ConfigId == configId)
                .ToListAsync(ct);
            var priceMap = rawPrices.ToDictionary(p => p.TypeId, p => priceType switch
            {
                MarketPriceType.Buy  => p.BuyPrice,
                MarketPriceType.Sell => p.SellPrice,
                _                   => p.Midpoint,
            });

            var allMaterials = await db.SdeTypeMaterials.AsNoTracking().ToListAsync(ct);
            var inputTypeIds = allMaterials.Select(m => m.TypeId).Distinct().ToList();

            var typeData = await db.SdeTypes.AsNoTracking()
                .Where(t => inputTypeIds.Contains(t.TypeId))
                .Select(t => new { t.TypeId, t.PortionSize, t.GroupId })
                .ToListAsync(ct);

            var portionSizes = typeData.ToDictionary(t => t.TypeId, t => (double)t.PortionSize);
            var groupIds     = typeData.ToDictionary(t => t.TypeId, t => t.GroupId);

            var allGroupIds   = groupIds.Values.Distinct().ToList();
            var groupCategory = await db.SdeGroups.AsNoTracking()
                .Where(g => allGroupIds.Contains(g.GroupId))
                .ToDictionaryAsync(g => g.GroupId, g => g.CategoryId, ct);

            var newValues = new List<ReprocessingItemValue>();
            foreach (var group in allMaterials.GroupBy(m => m.TypeId))
            {
                var typeId    = group.Key;
                var portionSz = portionSizes.TryGetValue(typeId, out var ps) ? ps : 1.0;

                var grpId  = groupIds.TryGetValue(typeId, out var gid) ? gid : 0;
                var catId  = groupCategory.TryGetValue(grpId, out var cid) ? cid : 0;
                double yield = rates.For(typeId, grpId, catId);

                double perUnit = 0;
                foreach (var mat in group)
                {
                    if (!priceMap.TryGetValue(mat.MaterialTypeId, out var p) || p <= 0) continue;
                    perUnit += (mat.Quantity / portionSz) * p * yield;
                }
                if (perUnit > 0)
                    newValues.Add(new ReprocessingItemValue { TypeId = typeId, Value = perUnit });
            }

            await db.ReprocessingItemValues.ExecuteDeleteAsync(ct);
            db.ReprocessingItemValues.AddRange(newValues);
            await db.SaveChangesAsync(ct);
            _signature = rates.Signature;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { errorLogger.Log("ReprocessingValueService", "RecalculateAllAsync", ex); }
        finally { _gate.Release(); }
    }
}
