using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>One thing an effect changes. <paramref name="Value"/> is as the static data has it: mostly a multiplier.</summary>
public sealed record EffectChange(int AttributeId, string Name, int UnitId, double Value);

/// <param name="TypeId">The effect beacon's type.</param>
/// <param name="Name">Its English name, such as "Class 3 Pulsar Effects".</param>
public sealed record WormholeEffect(int TypeId, string Name, IReadOnlyList<EffectChange> Changes);

/// <summary>What is particular to a system in wormhole space.</summary>
/// <param name="Class">1 to 6; 12 is Thera, 13 the small shattered systems, 14 to 18 the drifters' own; 0 when not given.</param>
/// <param name="Effect">Null when the system has none.</param>
/// <param name="EffectKnown">False when the static data was imported by a version that didn't keep the effects.</param>
public sealed record WormholeInfo(int Class, bool Shattered, WormholeEffect? Effect, bool EffectKnown);

public static class WormholeSpace
{
    /// <summary>
    /// The file mapSecondarySuns.yaml: the star behind each effect. The import keeps it whole, in a table of its own making
    /// (<see cref="SdeCompleteness"/>), so it is there only once the static data has been imported by a version that did.
    /// </summary>
    private const string Suns = "SdeMapSecondarySuns";

    private const string ShatteredLook = "SHATTEREDWORMHOLE_OVERLAY";

    /// <summary>Null for a system outside wormhole space.</summary>
    public static async Task<WormholeInfo?> ReadAsync(AppDbContext db, SdeSolarSystem system, CancellationToken ct)
    {
        if (!system.IsWormhole) return null;
        // The class is mostly the constellation's or the region's; a system with its own is one of the special ones.
        var systemClass = system.WormholeClassId
            ?? await db.SdeConstellations.AsNoTracking().Where(c => c.ConstellationId == system.ConstellationId).Select(c => c.WormholeClassId).FirstOrDefaultAsync(ct)
            ?? await db.SdeRegions.AsNoTracking().Where(r => r.RegionId == system.RegionId).Select(r => r.WormholeClassId).FirstOrDefaultAsync(ct)
            ?? 0;
        var known  = await HasSunsAsync(db, ct);
        var beacon = !known ? 0 : await db.Database.SqlQueryRaw<int>(
            $"SELECT CAST(\"EffectBeaconTypeId\" AS INTEGER) AS \"Value\" FROM \"{Suns}\" WHERE \"SolarSystemId\" = {{0}} AND \"EffectBeaconTypeId\" IS NOT NULL", system.SolarSystemId)
            .FirstOrDefaultAsync(ct);
        return new WormholeInfo(systemClass, system.VisualEffect == ShatteredLook, beacon == 0 ? null : await EffectAsync(db, beacon, ct), known);
    }

    private static async Task<WormholeEffect> EffectAsync(AppDbContext db, int typeId, CancellationToken ct)
    {
        var name    = await db.SdeTypes.AsNoTracking().Where(t => t.TypeId == typeId).Select(t => t.Name).FirstOrDefaultAsync(ct) ?? "";
        var changes = await (from a in db.SdeTypeDogmaAttributes.AsNoTracking()
                             join d in db.SdeDogmaAttributes.AsNoTracking() on a.AttributeId equals d.AttributeId
                             where a.TypeId == typeId
                             orderby a.AttributeId
                             select new { a.AttributeId, d.Name, d.DisplayName, d.UnitId, a.Value }).ToListAsync(ct);
        return new WormholeEffect(typeId, name,
            [.. changes.Select(c => new EffectChange(c.AttributeId, string.IsNullOrEmpty(c.DisplayName) ? c.Name : c.DisplayName, c.UnitId ?? 0, c.Value))]);
    }

    private static async Task<bool> HasSunsAsync(AppDbContext db, CancellationToken ct) =>
        await db.Database.SqlQueryRaw<int>(DbEngine.IsPostgres
            ? $"SELECT CAST(COUNT(*) AS INTEGER) AS \"Value\" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = '{Suns}' AND column_name IN ('SolarSystemId', 'EffectBeaconTypeId')"
            : $"SELECT COUNT(*) AS \"Value\" FROM pragma_table_info('{Suns}') WHERE name IN ('SolarSystemId', 'EffectBeaconTypeId')").SingleAsync(ct) == 2;
}
