using System.Text.Json;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A park read in from a file, and what is left to do for it.</summary>
/// <param name="LinkedStructureIds">Its structures with a facility behind them, whose fitting has yet to be settled.</param>
/// <param name="NewFacilityIds">The facilities the import is the first to mention: worth asking ESI about.</param>
public sealed record ImportedPark(ParkChoice Park, List<int> LinkedStructureIds, List<long> NewFacilityIds);

// A park to and from a file, to share it.
public sealed partial class IndyParkStore
{
    private static readonly JsonSerializerOptions ExportJson = new() { WriteIndented = true };

    public async Task ExportAsync(int parkId, Stream stream)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var park       = await db.IndyParks.AsNoTracking().FirstOrDefaultAsync(p => p.Id == parkId).ConfigureAwait(false);
        if (park is null) return;
        var structures = await db.IndyStructures.AsNoTracking().Where(s => s.ParkId == parkId).OrderBy(s => s.Id).ToListAsync().ConfigureAwait(false);
        var structIds  = structures.Select(s => s.Id).ToList();
        var rigs       = await db.IndyStructureRigs.AsNoTracking().Where(r => structIds.Contains(r.StructureId)).ToListAsync().ConfigureAwait(false);
        var services   = await db.IndyStructureServices.AsNoTracking().Where(s => structIds.Contains(s.StructureId)).ToListAsync().ConfigureAwait(false);
        var catAsgn    = await db.IndyCategoryAssignments.AsNoTracking().Where(a => a.ParkId == parkId).ToListAsync().ConfigureAwait(false);
        var itemExc    = await db.IndyItemExceptions.AsNoTracking().Where(e => e.ParkId == parkId).ToListAsync().ConfigureAwait(false);

        var dto = new ParkExportDto(
            park.Name,
            structures.Select((s, i) => new StructureExportDto(
                s.DisplayName, s.StructureTypeKey, s.SystemName, s.SecurityClass,
                Enumerable.Range(0, 3).Select(slot =>
                    rigs.FirstOrDefault(r => r.StructureId == s.Id && r.SlotIndex == slot)?.RigTypeId ?? 0
                ).ToList(),
                s.RealStructureId, s.RealStructureName,
                services.Where(v => v.StructureId == s.Id).Select(v => v.TypeId).ToList()
            )).ToList(),
            catAsgn.Select(a => new CategoryAssignmentExportDto(
                a.CategoryKey,
                a.StructureId is int sid ? structures.FindIndex(s => s.Id == sid) : (int?)-1
            )).ToList(),
            itemExc.Select(e => new ItemExceptionExportDto(
                e.TypeId, e.TypeName,
                e.StructureId is int sid ? structures.FindIndex(s => s.Id == sid) : (int?)-1
            )).ToList()
        );

        await JsonSerializer.SerializeAsync(stream, dto, ExportJson).ConfigureAwait(false);
    }

    /// <summary>Adds the park a file describes. Null when the file isn't one.</summary>
    public async Task<ImportedPark?> ImportAsync(Stream stream)
    {
        ParkExportDto? dto;
        try { dto = await JsonSerializer.DeserializeAsync<ParkExportDto>(stream).ConfigureAwait(false); }
        catch { return null; }
        if (dto is null) return null;

        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);

        // Imported into an empty list, it is the first park, and so the default — as when added.
        var park = new IndyPark { Name = dto.Name, IsDefault = !await db.IndyParks.AnyAsync().ConfigureAwait(false) };
        db.IndyParks.Add(park);
        await db.SaveChangesAsync().ConfigureAwait(false);

        var structureIds = new List<int>();
        var pendingRigs  = new List<(IndyStructure Structure, List<int> RigTypeIds, List<int> ServiceTypeIds)>();

        foreach (var s in dto.Structures)
        {
            var structure = new IndyStructure
            {
                ParkId            = park.Id,
                DisplayName       = s.DisplayName,
                StructureTypeKey  = s.StructureTypeKey,
                SystemName        = s.SystemName,
                SecurityClass     = s.SecurityClass,
                // Carried so an imported park is usable immediately: without the link there is
                // no real facility behind it, so nothing can check materials or read its rigs.
                RealStructureId   = s.RealStructureId,
                RealStructureName = s.RealStructureName,
            };
            db.IndyStructures.Add(structure);
            pendingRigs.Add((structure, s.RigTypeIds, s.ServiceTypeIds ?? []));
        }

        // One write for every structure, then one for every rig slot — not two per structure in
        // the loop. A park with a dozen facilities took the write lock two dozen times in a row,
        // and anything else saving during that stretch queued behind all of them.
        await db.SaveChangesAsync().ConfigureAwait(false);   // assigns the ids the rigs need
        structureIds.AddRange(pendingRigs.Select(p => p.Structure.Id));

        // ── The facilities the park is linked to ───────────────────────────────
        //
        // A park shared with someone else names structures they have very likely never met, and a
        // link to an id with no row behind it is a link to nothing: the fitting push refuses to
        // invent a structure record (IndyStructureLinkService.ParkToRealAsync), so the facility
        // would be missing from the Structure Browser and the park's rigs would never reach it.
        //
        // So the import seeds the row itself, the same way the Structure Browser's add-by-id does
        // for a structure ESI cannot resolve — id, the name the export carried, the hull the park
        // entry names, and marked as the user's rather than ESI's.
        //
        // ⚠️ The system is deliberately NOT taken from the park entry. A park's structures need not
        // all be in the park's own system: of the fourteen entries in one real park, two link to
        // structures in two other systems. So SolarSystemId, the owner and the position
        // stay empty until something that actually knows — ESI, or the EVE Ref snapshot — fills
        // them in. The caller asks ESI about them (ImportedPark.NewFacilityIds).
        var linkedIds = pendingRigs
            .Select(p => p.Structure)
            .Where(s => s.RealStructureId is > 0)
            .ToList();

        // The facilities this import is the first to mention. Only these are seeded, and only
        // these are worth an ESI call — a structure already in the table has been through the
        // lookup once and is kept current by the sweep like any other.
        var newFacilityIds = new List<long>();

        if (linkedIds.Count > 0)
        {
            var wanted = linkedIds.Select(s => s.RealStructureId!.Value).Distinct().ToList();
            var known  = await db.Structures.AsNoTracking()
                .Where(s => wanted.Contains(s.StructureId))
                .Select(s => s.StructureId)
                .ToListAsync().ConfigureAwait(false);

            newFacilityIds.AddRange(wanted.Except(known));

            foreach (var missing in newFacilityIds)
            {
                var named = linkedIds.First(s => s.RealStructureId == missing);
                db.Structures.Add(new Structure
                {
                    StructureId = missing,
                    Name        = named.RealStructureName,
                    TypeId      = IndyBulkAddService.TypeIdForKey(named.StructureTypeKey),
                    UpdatedBy   = StructureSource.User,
                    UpdatedAt   = AppClock.UtcNow,
                });
            }

            if (newFacilityIds.Count > 0) await db.SaveChangesAsync().ConfigureAwait(false);
        }

        foreach (var (structure, rigTypeIds, serviceTypeIds) in pendingRigs)
        {
            for (int slot = 0; slot < 3; slot++)
            {
                db.IndyStructureRigs.Add(new IndyStructureRig
                {
                    StructureId = structure.Id,
                    SlotIndex   = slot,
                    RigTypeId   = slot < rigTypeIds.Count ? rigTypeIds[slot] : 0,
                });
            }

            foreach (var typeId in serviceTypeIds.Where(t => t > 0).Distinct())
                db.IndyStructureServices.Add(new IndyStructureService
                {
                    StructureId = structure.Id,
                    TypeId      = typeId,
                });
        }
        await db.SaveChangesAsync().ConfigureAwait(false);

        foreach (var a in dto.Assignments)
        {
            db.IndyCategoryAssignments.Add(new IndyCategoryAssignment
            {
                ParkId      = park.Id,
                CategoryKey = a.CategoryKey,
                StructureId = a.StructureIndex is >= 0 and int idx && idx < structureIds.Count
                              ? structureIds[idx] : null,
            });
        }
        // Seed any missing category assignments
        foreach (var (key, _) in IndyCategories.All)
        {
            if (!dto.Assignments.Any(a => a.CategoryKey == key))
                db.IndyCategoryAssignments.Add(new IndyCategoryAssignment { ParkId = park.Id, CategoryKey = key });
        }
        await db.SaveChangesAsync().ConfigureAwait(false);

        foreach (var e in dto.ItemExceptions)
        {
            db.IndyItemExceptions.Add(new IndyItemException
            {
                ParkId      = park.Id,
                TypeId      = e.TypeId,
                TypeName    = e.TypeName,
                StructureId = e.StructureIndex is >= 0 and int idx && idx < structureIds.Count
                              ? structureIds[idx] : null,
            });
        }
        await db.SaveChangesAsync().ConfigureAwait(false);

        DataChanges.Announce(DataArea.IndyParks);
        return new ImportedPark(new ParkChoice(park.Id, park.Name, park.IsDefault), [.. linkedIds.Select(s => s.Id)], newFacilityIds);
    }
}

// ── Export DTOs (file format) ─────────────────────────────────────────────────

file record ParkExportDto(
    string Name,
    List<StructureExportDto> Structures,
    List<CategoryAssignmentExportDto> Assignments,
    List<ItemExceptionExportDto> ItemExceptions
);

file record StructureExportDto(
    string DisplayName,
    string StructureTypeKey,
    string SystemName,
    string SecurityClass,
    List<int> RigTypeIds,
    // Optional with defaults so files written before the link existed still deserialise. They
    // import unlinked, which is exactly what they were.
    long? RealStructureId = null,
    string RealStructureName = "",
    // Likewise: a file written before services were exported imports with none, which is what it
    // described. Null rather than an empty list so the two cases stay distinguishable.
    List<int>? ServiceTypeIds = null
);

file record CategoryAssignmentExportDto(string CategoryKey, int? StructureIndex);
file record ItemExceptionExportDto(int TypeId, string TypeName, int? StructureIndex);
