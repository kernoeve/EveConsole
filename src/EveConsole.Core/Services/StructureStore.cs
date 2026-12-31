using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>Every structure on record, with the names it needs (English).</summary>
/// <param name="Constellations">By solar system.</param>
/// <param name="Owners">Corporations' and alliances' names; one nobody could give is missing.</param>
public sealed record StructureList(
    List<Structure> Structures, Dictionary<int, SystemInfo> Systems, Dictionary<int, (int Id, string Name)> Constellations,
    Dictionary<long, string> Celestials, Dictionary<int, string> TypeNames, Dictionary<long, string> Owners);

public sealed record NearbyStructure(long StructureId, string Name, double X, double Y, double Z);

/// <summary>A stargate, named by where it goes, as the game names it.</summary>
public sealed record NearbyGate(long StargateId, int ToSystemId, string ToSystem, double X, double Y, double Z);

/// <summary>What is on record about one structure, and what else is in its system for it to face.</summary>
public sealed record StructureIdentity(
    Structure? Structure, EveRefStructure? EveRef, List<NearbyStructure> Neighbours, List<NearbyGate> Gates);

public sealed record FittedModule(string LocationFlag, int TypeId);

public sealed record StoredItem(
    long ItemId, int TypeId, long Quantity, long LocationId, string LocationFlag, long OwnerId, string OwnerType);

public sealed record StructureJob(int ActivityId, int? ProductTypeId, int Runs, string Status, DateTimeOffset StartDate, DateTimeOffset EndDate);

/// <summary>What is fitted to a structure, stored in it and built there.</summary>
/// <param name="Fitted">From assets, so only for structures of the user's own.</param>
/// <param name="HullAttributes">The hull's dogma attributes, its slot counts among them.</param>
/// <param name="HangarDivisions">By corporation too: two corporations number their divisions differently.</param>
/// <param name="TypeNames">Of every type in the rest, in English.</param>
public sealed record StructureContents(
    List<FittedModule> Fitted, List<StructureFitting> ByHand, Dictionary<int, int> HullAttributes,
    List<StoredItem> Assets, List<StructureJob> Jobs,
    Dictionary<long, string> Characters, Dictionary<long, string> Corporations,
    Dictionary<(long CorporationId, int Division), string> HangarDivisions, Dictionary<int, string> TypeNames);

/// <summary>
/// The app's own table of structures, and what is known about each.
///
/// <para>⚠️ Structures, not EsiStructureNames. That table belongs to the polling service and is
/// rewritten on every resolve; this one is ours, and holds what the user corrected by hand.</para>
/// </summary>
public sealed class StructureStore(IDbContextFactory<AppDbContext> dbFactory, EsiClient esi)
{
    private const int StructureCategory = 65;

    public async Task<StructureList> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var structures = await db.Structures.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var systemIds  = structures.Select(s => s.SolarSystemId).Distinct().ToList();

        var constellations = await (
            from s in db.SdeSolarSystems.AsNoTracking()
            where systemIds.Contains(s.SolarSystemId)
            join c in db.SdeConstellations.AsNoTracking() on s.ConstellationId equals c.ConstellationId
            select new { s.SolarSystemId, c.ConstellationId, c.Name })
            .ToDictionaryAsync(x => x.SolarSystemId, x => (x.ConstellationId, x.Name), ct).ConfigureAwait(false);

        // The nearest celestial's name is read live by its stored id, so updated names (e.g. a
        // stargate's after a re-import) show without recomputing.
        var nearIds = structures.Where(s => s.NearestCelestialId != 0).Select(s => s.NearestCelestialId).Distinct().ToList();
        var celestials = await db.SdeCelestials.AsNoTracking().Where(c => nearIds.Contains(c.ItemId))
            .ToDictionaryAsync(c => c.ItemId, c => c.Name, ct).ConfigureAwait(false);

        return new StructureList(
            structures,
            await db.SystemsAsync(systemIds, ct).ConfigureAwait(false),
            constellations,
            celestials,
            await db.TypeNamesAsync(structures.Where(s => s.TypeId > 0).Select(s => s.TypeId), ct).ConfigureAwait(false),
            await OwnerNamesAsync(db, structures, ct).ConfigureAwait(false));
    }

    /// <summary>The owners' names, those not on record asked of ESI and kept: they never change.</summary>
    private async Task<Dictionary<long, string>> OwnerNamesAsync(AppDbContext db, List<Structure> structures, CancellationToken ct)
    {
        var ids = structures.SelectMany(s => new[] { s.OwnerId, s.AllianceId }).Where(id => id > 0).Distinct().ToList();
        var names = await db.UniverseNames.AsNoTracking().Where(u => ids.Contains(u.EntityId))
            .ToDictionaryAsync(u => u.EntityId, u => u.Name, ct).ConfigureAwait(false);

        var missing = ids.Where(id => !names.ContainsKey(id)).ToList();
        if (missing.Count == 0) return names;
        try
        {
            var found = (await esi.GetNamesAsync(missing, ct).ConfigureAwait(false))
                .Where(r => !names.ContainsKey(r.Id)).DistinctBy(r => r.Id)
                .Select(r => new UniverseName { EntityId = r.Id, Name = r.Name, Category = r.Category })
                .ToList();
            if (found.Count > 0)
            {
                db.UniverseNames.AddRange(found);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                foreach (var u in found) names[u.EntityId] = u.Name;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Names are best-effort: a structure without one shows its owner's number.
            System.Diagnostics.Debug.WriteLine($"Structure owners' names: {ex.Message}");
        }
        return names;
    }

    public async Task<StructureIdentity> IdentityAsync(long structureId, int systemId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var structure = await db.Structures.AsNoTracking().FirstOrDefaultAsync(s => s.StructureId == structureId, ct).ConfigureAwait(false);
        var eveRef    = await db.EveRefStructures.AsNoTracking().FirstOrDefaultAsync(s => s.StructureId == structureId, ct).ConfigureAwait(false);
        if (systemId <= 0) return new StructureIdentity(structure, eveRef, [], []);

        // From the app's own table, which is where the facing is written, so anything offered can
        // itself be given a facing.
        var neighbours = await db.Structures.AsNoTracking()
            .Where(s => s.SolarSystemId == systemId && s.StructureId != structureId)
            .Select(s => new NearbyStructure(s.StructureId, s.Name, s.X, s.Y, s.Z))
            .ToListAsync(ct).ConfigureAwait(false);

        var gates = await (
            from g  in db.SdeStargates.AsNoTracking()
            where g.SolarSystemId == systemId
            join c  in db.SdeCelestials.AsNoTracking()   on (long)g.StargateId     equals c.ItemId
            join d  in db.SdeStargates.AsNoTracking()    on g.DestinationStargateId equals d.StargateId
            join ds in db.SdeSolarSystems.AsNoTracking() on d.SolarSystemId         equals ds.SolarSystemId
            select new NearbyGate(g.StargateId, ds.SolarSystemId, ds.Name, c.X, c.Y, c.Z))
            .ToListAsync(ct).ConfigureAwait(false);

        return new StructureIdentity(structure, eveRef, neighbours, gates);
    }

    public async Task<StructureContents> ContentsAsync(long structureId, int typeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var fitted = await db.EsiAssets.AsNoTracking()
            .Where(a => a.LocationId == structureId && a.LocationFlag.Contains("Slot"))
            .Select(a => new FittedModule(a.LocationFlag, a.TypeId))
            .ToListAsync(ct).ConfigureAwait(false);
        var byHand = await db.StructureFittings.AsNoTracking()
            .Where(f => f.StructureId == structureId).ToListAsync(ct).ConfigureAwait(false);
        var hull = await db.SdeTypeDogmaAttributes.AsNoTracking().Where(a => a.TypeId == typeId)
            .ToDictionaryAsync(a => a.AttributeId, a => (int)a.Value, ct).ConfigureAwait(false);

        // ⚠️ RootLocationId, not LocationId. An item inside a container has the CONTAINER as its
        // LocationId, so matching on that alone shows only what sits loose in the structure and
        // silently hides everything packed away. RootLocationId is the structure however deep the
        // item is nested.
        var assets = await db.EsiAssets.AsNoTracking()
            .Where(a => (a.RootLocationId == structureId || a.LocationId == structureId) && !a.LocationFlag.Contains("Slot"))
            .Select(a => new StoredItem(a.ItemId, a.TypeId, a.Quantity, a.LocationId, a.LocationFlag, a.OwnerId, a.OwnerType))
            .Take(5000)
            .ToListAsync(ct).ConfigureAwait(false);

        // ⚠️ Ordered in memory. EF Core's SQLite provider cannot translate a DateTimeOffset into an
        // ORDER BY and throws rather than degrading. Jobs at one structure are few enough that
        // fetching them all and sorting here costs nothing.
        // ⚠️ FacilityId, not StationId. StationId is 0 on every row we hold: measured across 1,470
        // jobs, FacilityId matched a structure 1,320 times and StationId never once.
        var jobs = (await db.EsiIndustryJobs.AsNoTracking()
                .Where(j => j.FacilityId == structureId)
                .Select(j => new StructureJob(j.ActivityId, j.ProductTypeId, j.Runs, j.Status, j.StartDate, j.EndDate))
                .ToListAsync(ct).ConfigureAwait(false))
            .OrderByDescending(j => j.EndDate).Take(500).ToList();

        var types = fitted.Select(f => f.TypeId).Concat(byHand.Select(f => f.TypeId)).Concat(assets.Select(a => a.TypeId))
            .Concat(jobs.Select(j => j.ProductTypeId ?? 0)).Where(id => id > 0).Distinct();

        return new StructureContents(
            fitted, byHand, hull, assets, jobs,
            await db.Characters.AsNoTracking().ToDictionaryAsync(c => (long)c.Id, c => c.Name, ct).ConfigureAwait(false),
            await db.Corporations.AsNoTracking().ToDictionaryAsync(c => (long)c.Id, c => c.Name, ct).ConfigureAwait(false),
            await db.EsiCorpDivisions.AsNoTracking().Where(d => d.DivisionType == "hangar")
                .ToDictionaryAsync(d => ((long)d.CorporationId, d.Division), d => d.Name, ct).ConfigureAwait(false),
            await db.TypeNamesAsync(types, ct).ConfigureAwait(false));
    }

    /// <summary>What a structure can be said to be in and to be: every system, and every published
    /// structure hull (an unpublished one is a test or removed hull that cannot be anchored).</summary>
    public async Task<(List<SystemInfo> Systems, List<ItemMatch> Hulls)> PickListsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var regions = await db.RegionNamesAsync(ct).ConfigureAwait(false);
        var systems = await db.SdeSolarSystems.AsNoTracking()
            .Select(s => new { s.SolarSystemId, s.Name, s.Security, s.RegionId }).ToListAsync(ct).ConfigureAwait(false);
        var hulls = await db.SdeTypes.AsNoTracking()
            .Join(db.SdeGroups.AsNoTracking().Where(g => g.CategoryId == StructureCategory),
                  t => t.GroupId, g => g.GroupId, (t, g) => new { t.TypeId, t.Name, t.Published })
            .Where(t => t.Published)
            .ToListAsync(ct).ConfigureAwait(false);
        return ([.. systems.Select(s => new SystemInfo(s.SolarSystemId, s.Name, s.Security, s.RegionId, regions.GetValueOrDefault(s.RegionId, "")))],
                [.. hulls.Select(t => new ItemMatch(t.TypeId, t.Name))]);
    }

    /// <summary>Records what is fitted in one slot by hand. A type id of 0 empties it.</summary>
    public async Task SetFittingAsync(long structureId, string band, int slot, int typeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.StructureFittings
            .FirstOrDefaultAsync(f => f.StructureId == structureId && f.Band == band && f.SlotIndex == slot, ct).ConfigureAwait(false);

        if (typeId == 0)
        {
            if (existing is not null) db.StructureFittings.Remove(existing);
        }
        else if (existing is null)
            db.StructureFittings.Add(new StructureFitting { StructureId = structureId, Band = band, SlotIndex = slot, TypeId = typeId });
        else
            existing.TypeId = typeId;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets what a structure faces. False when it is no longer on record.
    ///
    /// <para>Not stamped as a user edit: <see cref="Structure.UpdatedBy"/> says who last wrote the
    /// identity, and choosing a facing says nothing about the name or the system.</para>
    /// </summary>
    public async Task<bool> SetFacingAsync(long structureId, long towardId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Structures.Where(s => s.StructureId == structureId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.FacesTowardId, towardId), ct).ConfigureAwait(false) > 0;
    }

    /// <summary>Writes the user's notes, and what the structure is when given. False when it is no longer on record.</summary>
    public async Task<bool> SaveAsync(
        long structureId, string notes, (string Name, int SystemId, int TypeId)? identity, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var s = await db.Structures.FindAsync([structureId], ct).ConfigureAwait(false);
        if (s is null) return false;

        s.Notes = notes;
        if (identity is { } i) (s.Name, s.SolarSystemId, s.TypeId) = i;
        s.UpdatedBy = StructureSource.User;
        s.UpdatedAt = AppClock.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> HasAsync(long structureId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Structures.AnyAsync(s => s.StructureId == structureId, ct).ConfigureAwait(false);
    }

    /// <summary>Puts a structure on record by its id alone, unless it is there already.</summary>
    public async Task AddByHandAsync(long structureId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (await db.Structures.AnyAsync(s => s.StructureId == structureId, ct).ConfigureAwait(false)) return;
        db.Structures.Add(new Structure { StructureId = structureId, UpdatedBy = StructureSource.User, UpdatedAt = AppClock.UtcNow });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The names (English) behind what ESI said of a structure; null where nothing here has one.</summary>
    public async Task<(string? System, string? Type, string? Owner)> NamesOfAsync(StructureName structure, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return (await db.SdeSolarSystems.Where(s => s.SolarSystemId == structure.SolarSystemId).Select(s => s.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false),
                await db.SdeTypes.Where(t => t.TypeId == structure.TypeId).Select(t => t.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false),
                await db.UniverseNames.Where(u => u.EntityId == structure.OwnerId).Select(u => u.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false));
    }
}
