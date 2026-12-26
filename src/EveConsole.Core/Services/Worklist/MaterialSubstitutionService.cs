using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Worklist;

/// <summary>Stock of one thing that would become another: ore holding minerals, compressed gas
/// holding gas.</summary>
/// <param name="PortionSize">Reprocessing works in batches; a part batch yields nothing.</param>
/// <param name="PerPortion">Units of the product one batch gives at perfect yield.</param>
public sealed record Substitute(
    int SourceTypeId, string SourceName, int PortionSize, int PerPortion, double Yield)
{
    /// <summary>What a pile of the source is worth in the product, after batching and yield.</summary>
    public long From(long units) =>
        PortionSize <= 0 ? 0 : (long)(units / PortionSize * (double)PerPortion * Yield);
}

/// <summary>
/// Material a player already holds in an unrefined form.
///
/// <para>A shortfall of Tritanium is not a shortfall if the ore is sitting in the hangar, and a
/// task to buy it would be spending ISK on something already owned. Ore, ice and gas are counted
/// toward the things they turn into — compressed or not, because the choice to compress is about
/// hauling and says nothing about whether the material is there.</para>
///
/// <para>What it deliberately does not do is call the job unblocked. The material is in the wrong
/// form and probably the wrong place, so the job still cannot start; the refining and hauling
/// that would fix that are their own work. This only stops the tool from buying a second copy of
/// something already owned.</para>
/// </summary>
public class MaterialSubstitutionService(IDbContextFactory<AppDbContext> dbFactory, ReprocessingYields yields)
{
    private const int AsteroidCategory  = 25;   // ore, ice, moon ore

    // ⚠️ Groups, not the category. Gas is filed under Celestial, and so is everything else that
    // sits in space: freight and secure containers, comets, stations. Containers list the minerals
    // they reprocess into, so with the whole category in, the Pyerite to buy was reduced by the
    // hangar's containers, and the reason read "recoverable from 15 Giant Freight Container".
    private const int HarvestableCloudGroup = 711;
    private const int CompressedGasGroup    = 4168;

    /// <summary>
    /// Everything that reduces to something else, keyed by what it produces.
    ///
    /// <para>Restricted to ore, ice and gas. Every built item also lists the minerals it
    /// reprocesses into, and counting those would have the tool decide a Tritanium shortfall is
    /// covered because there are ships in the hangar to melt down.</para>
    /// </summary>
    public async Task<Dictionary<int, List<Substitute>>> LoadAsync(CancellationToken ct = default)
    {
        var rates = await yields.LoadAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var sources = await db.SdeTypes.AsNoTracking()
            .Where(t => t.GroupId == HarvestableCloudGroup || t.GroupId == CompressedGasGroup
                     || db.SdeGroups.Any(g => g.GroupId == t.GroupId && g.CategoryId == AsteroidCategory))
            .Select(t => new
            {
                t.TypeId, t.Name, t.PortionSize, t.GroupId,
                CategoryId = db.SdeGroups.Where(g => g.GroupId == t.GroupId).Select(g => g.CategoryId).FirstOrDefault(),
            })
            .ToListAsync(ct);
        if (sources.Count == 0) return [];

        var sourceIds = sources.Select(s => s.TypeId).ToList();

        var outputs = await db.SdeTypeMaterials.AsNoTracking()
            .Where(m => sourceIds.Contains(m.TypeId))
            .Select(m => new { m.TypeId, m.MaterialTypeId, m.Quantity })
            .ToListAsync(ct);

        var byType = sources.ToDictionary(s => s.TypeId);
        var result = new Dictionary<int, List<Substitute>>();

        foreach (var o in outputs)
        {
            if (!byType.TryGetValue(o.TypeId, out var src)) continue;
            if (o.Quantity <= 0) continue;

            result.TryAdd(o.MaterialTypeId, []);
            result[o.MaterialTypeId].Add(new Substitute(
                o.TypeId, src.Name, Math.Max(1, src.PortionSize), o.Quantity,
                rates.For(o.TypeId, src.GroupId, src.CategoryId)));
        }

        return result;
    }
}
