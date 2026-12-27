using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>An indy park, as the pickers offer it.</summary>
public sealed record ParkChoice(int Id, string Name, bool IsDefault);

/// <summary>A structure's system as the SDE has it, with the security class that follows.</summary>
public sealed record ParkSystem(int SystemId, string Name, string SecurityClass);

/// <summary>A service module in a park's structure. The name is English, and null where the game's data has none.</summary>
public sealed record ParkService(int TypeId, string? Name);

/// <summary>One structure of a park, with what its link and its system say about it.</summary>
/// <param name="SystemId">The system it is in, where that is known: its security class then follows from it.</param>
/// <param name="LinkedTypeKey">The hull of the facility it is linked to, where the park has a key for it.</param>
/// <param name="FittingFromAssets">The game describes its fitting, so it isn't entered by hand.</param>
public sealed record ParkStructure(
    IndyStructure Row, int? SystemId, string? LinkedTypeKey,
    List<IndyStructureRig> Rigs, List<ParkService> Services, bool FittingFromAssets);

/// <summary>A park with all it holds.</summary>
public sealed record ParkDetail(
    IndyPark Park, List<ParkStructure> Structures, List<IndyCategoryAssignment> Assignments, List<IndyItemException> Exceptions);

/// <summary>What the park's structures can be fitted with: the rigs by structure type key, and the service modules every Upwell hull takes.</summary>
public sealed record ParkFittingOptions(Dictionary<string, List<ItemMatch>> RigsByHull, List<ItemMatch> Services);

/// <summary>
/// The indy parks set up in the app: their structures, what each is fitted with, and which does what work.
/// <see cref="DataArea.IndyParks"/> says when one is added, deleted or renamed.
/// </summary>
public sealed partial class IndyParkStore(IDbContextFactory<AppDbContext> dbFactory)
{
    public const string NpcStationKey = "npc_station";

    /// <summary>The facility tax at every NPC station, in percent — fixed by the game, not set by
    /// an owner, so an NPC station's tax is this and cannot be edited.</summary>
    public const decimal NpcFacilityTax = 0.25m;

    /// <summary>Every structure has this many rig slots, each with a row of its own, 0 where it is empty.</summary>
    public const int RigSlots = 3;

    public async Task<List<ParkChoice>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.IndyParks.AsNoTracking().OrderBy(p => p.Name)
            .Select(p => new ParkChoice(p.Id, p.Name, p.IsDefault)).ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The parks with a structure whose gap makes costs or jobs wrong, by <see cref="ParkGaps"/>' rules.</summary>
    public async Task<HashSet<int>> IncompleteAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var structures = await db.IndyStructures.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var systems    = await ResolveSystemsAsync(db, structures).ConfigureAwait(false);
        var facilities = await ResolveFacilitiesAsync(db, structures).ConfigureAwait(false);
        var serviced   = (await db.IndyStructureServices.AsNoTracking().Select(v => v.StructureId).Distinct().ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        return [.. structures.Where(s => !HasSystem(s.RealStructureId, systems.GetValueOrDefault(s.Id)?.SystemId, s.SystemName)
                                      || ParkGaps.NoServices(facilities.GetValueOrDefault(s.Id)?.TypeKey ?? s.StructureTypeKey, serviced.Contains(s.Id) ? 1 : 0))
                             .Select(s => s.ParkId)];
    }

    /// <summary>Whether the costs find a structure's system. A linked facility the app can't see may still carry the name it was imported with.</summary>
    public static bool HasSystem(long? linkedId, int? systemId, string systemName) =>
        systemId is not null || (linkedId is not null && !string.IsNullOrWhiteSpace(systemName));

    // ── What can be fitted ────────────────────────────────────────────────

    public async Task<ParkFittingOptions> FittingOptionsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        return new ParkFittingOptions(await RigsByHullAsync(db).ConfigureAwait(false), await ServiceModulesAsync(db).ConfigureAwait(false));
    }

    /// <summary>The rigs each hull can fit, by structure type key. An NPC station fits none.</summary>
    private static async Task<Dictionary<string, List<ItemMatch>>> RigsByHullAsync(AppDbContext db)
    {
        const int attrRigSize   = 1547;
        const int attrMfgME     = 2594;
        const int attrMfgTE     = 2593;
        const int attrMfgCost   = 2595;
        const int attrRxnME     = 2714;
        const int attrReprYield = 717;    // refiningYieldMultiplier — reprocessing rigs

        return new()
        {
            ["raitaru"] = await RigsAsync(db, attrRigSize, 2, [attrMfgME, attrMfgTE, attrMfgCost]).ConfigureAwait(false),
            ["azbel"]   = await RigsAsync(db, attrRigSize, 3, [attrMfgME, attrMfgTE, attrMfgCost]).ConfigureAwait(false),
            ["sotiyo"]  = await RigsAsync(db, attrRigSize, 4, [attrMfgME, attrMfgTE, attrMfgCost]).ConfigureAwait(false),
            ["athanor"] = await RigsAsync(db, attrRigSize, 2, [attrRxnME, attrReprYield]).ConfigureAwait(false),
            ["tatara"]  = await RigsAsync(db, attrRigSize, 3, [attrRxnME, attrReprYield]).ConfigureAwait(false),
        };
    }

    private static Task<List<ItemMatch>> RigsAsync(AppDbContext db, int sizeAttrId, double sizeValue, int[] bonusAttrIds) =>
        db.SdeTypes.AsNoTracking()
            .Where(t => t.Published)
            .Where(t => !t.Name.EndsWith("Output Rig") && !t.Name.Contains("Outpost Rig"))
            .Where(t => db.SdeTypeDogmaAttributes.Any(a =>
                a.TypeId == t.TypeId && a.AttributeId == sizeAttrId && a.Value == sizeValue))   // NOSONAR - SQL equality on the whole-number rig size the SDE stores.
            .Where(t => db.SdeTypeDogmaAttributes.Any(a =>
                a.TypeId == t.TypeId && bonusAttrIds.Contains(a.AttributeId)))
            .OrderBy(t => t.Name)
            .Select(t => new ItemMatch(t.TypeId, t.Name))
            .ToListAsync();

    /// <summary>
    /// Service modules, shared by every Upwell hull.
    ///
    /// <para>Unlike rigs there is no size restriction to apply — a service module declares the
    /// serviceSlot effect and that is the whole test, which is also how the Structure Browser's
    /// picker decides. NPC stations get none: their services are not something anyone fits.</para>
    /// </summary>
    private static async Task<List<ItemMatch>> ServiceModulesAsync(AppDbContext db)
    {
        const int effServiceSlot = 6306;   // dogma effect, verified against the SDE
        const int structureModuleCategory = 66;

        var found = await (from te in db.SdeTypeDogmaEffects.AsNoTracking()
                           join t in db.SdeTypes.AsNoTracking()  on te.TypeId  equals t.TypeId
                           join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                           where te.EffectId == effServiceSlot
                                 && t.Published
                                 && g.CategoryId == structureModuleCategory
                           select new ItemMatch(t.TypeId, t.Name)).ToListAsync().ConfigureAwait(false);
        return [.. found.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
    }

    // ── Parks ─────────────────────────────────────────────────────────────

    public async Task<ParkChoice> AddAsync(string name)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);

        // The first park is the default. With one park there is nothing else it could be, and
        // everything that plans against "the default park" would otherwise find none at all.
        var park = new IndyPark { Name = name, IsDefault = !await db.IndyParks.AnyAsync().ConfigureAwait(false) };
        db.IndyParks.Add(park);
        await db.SaveChangesAsync().ConfigureAwait(false);

        foreach (var (key, _) in IndyCategories.All)
            db.IndyCategoryAssignments.Add(new IndyCategoryAssignment { ParkId = park.Id, CategoryKey = key });
        await db.SaveChangesAsync().ConfigureAwait(false);

        DataChanges.Announce(DataArea.IndyParks);
        return new ParkChoice(park.Id, park.Name, park.IsDefault);
    }

    /// <summary>What deleting a park takes with it: how many structures, and, when it is the default, the park that becomes it.</summary>
    public async Task<(int Structures, ParkChoice? Heir)> DeletionOfAsync(int parkId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var structures = await db.IndyStructures.CountAsync(s => s.ParkId == parkId).ConfigureAwait(false);

        // ⚠️ The default is passed on, never left with the deleted park. Everything that plans
        // against "the default park" — the Worklist on <Default>, the build-cost engine — would
        // otherwise find none while other parks still exist. It goes to the first park left, by
        // name, which is also the one the list lands on.
        var isDefault = await db.IndyParks.Where(p => p.Id == parkId).Select(p => p.IsDefault).FirstOrDefaultAsync().ConfigureAwait(false);
        var heir = isDefault
            ? await db.IndyParks.Where(p => p.Id != parkId).OrderBy(p => p.Name)
                .Select(p => new ParkChoice(p.Id, p.Name, p.IsDefault)).FirstOrDefaultAsync().ConfigureAwait(false)
            : null;
        return (structures, heir);
    }

    /// <summary>Deletes a park and all it holds; <paramref name="heirId"/> becomes the default.</summary>
    public async Task DeleteAsync(int parkId, int? heirId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var structIds = await db.IndyStructures.Where(s => s.ParkId == parkId).Select(s => s.Id).ToListAsync().ConfigureAwait(false);

        // ⚠️ One transaction, not six. Each ExecuteDelete takes the write lock on its own, so a
        // park deleted while the pollers are busy could fail partway and leave a park stripped of
        // its assignments but still listed. It also took the lock once per structure for the rigs,
        // which is where a fourteen-facility park spent its time.
        await using var tx = await db.Database.BeginTransactionAsync().ConfigureAwait(false);

        await db.IndyCategoryAssignments.Where(a => a.ParkId == parkId).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.IndyItemExceptions.Where(e => e.ParkId == parkId).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.IndyStructureRigs.Where(r => structIds.Contains(r.StructureId)).ExecuteDeleteAsync().ConfigureAwait(false);
        // Services were never deleted here, so every park removed since they were added left its
        // service rows behind, orphaned against structure ids that no longer exist.
        await db.IndyStructureServices.Where(v => structIds.Contains(v.StructureId)).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.IndyStructures.Where(s => s.ParkId == parkId).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.IndyParks.Where(p => p.Id == parkId).ExecuteDeleteAsync().ConfigureAwait(false);

        // In the same transaction, so there is never a moment with parks and no default.
        if (heirId is not null)
            await db.IndyParks.Where(p => p.Id == heirId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDefault, true)).ConfigureAwait(false);

        await tx.CommitAsync().ConfigureAwait(false);
        DataChanges.Announce(DataArea.IndyParks);
    }

    /// <summary>False when the park is gone.</summary>
    public async Task<bool> SetDefaultAsync(int parkId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.IndyParks.Where(p => p.IsDefault)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDefault, false)).ConfigureAwait(false);
        var park = await db.IndyParks.FindAsync(parkId).ConfigureAwait(false);
        if (park is null) return false;
        park.IsDefault = true;
        await db.SaveChangesAsync().ConfigureAwait(false);

        DataChanges.Announce(DataArea.IndyParks);
        return true;
    }

    /// <summary>False when there was nothing to change.</summary>
    public async Task<bool> RenameAsync(int parkId, string name)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var park = await db.IndyParks.FindAsync(parkId).ConfigureAwait(false);
        if (park is null || park.Name == name) return false;
        park.Name = name;
        await db.SaveChangesAsync().ConfigureAwait(false);

        DataChanges.Announce(DataArea.IndyParks);
        return true;
    }

    /// <summary>A park with all it holds, or null when it is gone.</summary>
    public async Task<ParkDetail?> LoadAsync(int parkId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var park = await db.IndyParks.AsNoTracking().FirstOrDefaultAsync(p => p.Id == parkId).ConfigureAwait(false);
        if (park is null) return null;

        var structures = await db.IndyStructures.AsNoTracking()
            .Where(s => s.ParkId == parkId).OrderBy(s => s.Id).ToListAsync().ConfigureAwait(false);

        // What each structure's link and system decide for it — the facility's name and hull, the
        // system and its security class, and an NPC station's services. A stored value that
        // disagrees is put right here rather than only on screen: rig strength, job costs and the
        // planners all read what is stored.
        var systems    = await ResolveSystemsAsync(db, structures).ConfigureAwait(false);
        var facilities = await ResolveFacilitiesAsync(db, structures).ConfigureAwait(false);
        await CorrectDerivedAsync(db, structures, systems, facilities).ConfigureAwait(false);

        var structIds = structures.Select(s => s.Id).ToList();
        var rigs = (await db.IndyStructureRigs.AsNoTracking()
            .Where(r => structIds.Contains(r.StructureId)).ToListAsync().ConfigureAwait(false)).ToLookup(r => r.StructureId);

        var services = await db.IndyStructureServices.AsNoTracking()
            .Where(s => structIds.Contains(s.StructureId)).ToListAsync().ConfigureAwait(false);
        var serviceNames = await db.TypeNamesAsync(services.Select(s => s.TypeId)).ConfigureAwait(false);
        var servicesOf = services.ToLookup(s => s.StructureId, s => new ParkService(s.TypeId, serviceNames.GetValueOrDefault(s.TypeId)));

        // Which linked structures the game is describing for us. Read once for the whole park
        // rather than per structure, and by the same test the sync uses to pick a direction.
        var linkedIds = structures.Where(s => s.RealStructureId != null)
                                  .Select(s => s.RealStructureId!.Value).ToList();
        var assetFed = linkedIds.Count == 0
            ? []
            : (await db.EsiAssets.AsNoTracking()
                .Where(a => linkedIds.Contains(a.LocationId) && a.LocationFlag.Contains("Slot"))
                .Select(a => a.LocationId).Distinct().ToListAsync().ConfigureAwait(false)).ToHashSet();

        var assignments = await db.IndyCategoryAssignments.AsNoTracking()
            .Where(a => a.ParkId == parkId).ToListAsync().ConfigureAwait(false);
        var exceptions = await db.IndyItemExceptions.AsNoTracking()
            .Where(e => e.ParkId == parkId).OrderBy(e => e.TypeName).ToListAsync().ConfigureAwait(false);

        return new ParkDetail(park,
            [.. structures.Select(s => new ParkStructure(
                s, systems.GetValueOrDefault(s.Id)?.SystemId, facilities.GetValueOrDefault(s.Id)?.TypeKey,
                [.. rigs[s.Id]], [.. servicesOf[s.Id]],
                s.RealStructureId is { } realId && assetFed.Contains(realId)))],
            assignments, exceptions);
    }

    /// <summary>The structures of a park with no facility behind them, by name, and how many have one.</summary>
    public async Task<(List<string> Unlinked, int Linked)> LinksAsync(int parkId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var unlinked = await db.IndyStructures.AsNoTracking()
            .Where(s => s.ParkId == parkId && s.RealStructureId == null)
            .Select(s => s.DisplayName).ToListAsync().ConfigureAwait(false);
        var linked = await db.IndyStructures.CountAsync(s => s.ParkId == parkId && s.RealStructureId != null).ConfigureAwait(false);
        return (unlinked, linked);
    }

    // ── Structures ────────────────────────────────────────────────────────

    /// <summary>Adds a structure with its rig slots empty, and returns it with its id.</summary>
    public async Task<IndyStructure> AddStructureAsync(IndyStructure structure)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await AddStructuresAsync(db, [structure]).ConfigureAwait(false);
        return structure;
    }

    /// <summary>Adds structures found in a system, each linked to the one it stands for.</summary>
    public async Task AddFoundAsync(int parkId, int systemId, string systemName, IReadOnlyList<BulkAddCandidate> found)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);

        // The class drives rig strength.
        var security = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => s.SolarSystemId == systemId)
            .Select(s => (double?)s.Security)
            .FirstOrDefaultAsync().ConfigureAwait(false);
        var securityClass = SecurityClassFor(systemId, security ?? 0);

        await AddStructuresAsync(db, [.. found.Select(c => new IndyStructure
        {
            ParkId            = parkId,
            DisplayName       = c.Name,
            StructureTypeKey  = c.TypeKey,
            SystemName        = systemName,
            SecurityClass     = securityClass,
            RealStructureId   = c.StructureId,
            RealStructureName = c.Name,
        })]).ConfigureAwait(false);
    }

    private static async Task AddStructuresAsync(AppDbContext db, IReadOnlyList<IndyStructure> added)
    {
        // Two writes, not two per structure. Adding a dozen facilities used to take the write
        // lock twenty-four times in a row, and anything else saving during that window — a
        // throttled rename, a polling write — queued behind every one of them.
        db.IndyStructures.AddRange(added);
        await db.SaveChangesAsync().ConfigureAwait(false);   // ids are assigned here, so rigs need a second pass

        foreach (var s in added)
            for (int slot = 0; slot < RigSlots; slot++)
                db.IndyStructureRigs.Add(new IndyStructureRig { StructureId = s.Id, SlotIndex = slot, RigTypeId = 0 });
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    /// <summary>Deletes a structure. What was sent to it is left with none; everything else in the park stays as it is.</summary>
    public async Task DeleteStructureAsync(int structureId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync().ConfigureAwait(false);
        await db.IndyCategoryAssignments.Where(a => a.StructureId == structureId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.StructureId, (int?)null)).ConfigureAwait(false);
        await db.IndyItemExceptions.Where(e => e.StructureId == structureId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.StructureId, (int?)null)).ConfigureAwait(false);
        await db.IndyStructureRigs.Where(r => r.StructureId == structureId).ExecuteDeleteAsync().ConfigureAwait(false);
        // Service modules were never deleted here, so every structure removed since they existed
        // left its service rows behind against an id nothing uses — as the park delete once did.
        await db.IndyStructureServices.Where(s => s.StructureId == structureId).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.IndyStructures.Where(s => s.Id == structureId).ExecuteDeleteAsync().ConfigureAwait(false);
        await tx.CommitAsync().ConfigureAwait(false);
    }

    /// <summary>Saves everything of a structure but the park it belongs to.</summary>
    public async Task SaveStructureAsync(IndyStructure edited)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var entity = await db.IndyStructures.FindAsync(edited.Id).ConfigureAwait(false);
        if (entity is null) return;
        entity.DisplayName       = edited.DisplayName;
        entity.StructureTypeKey  = edited.StructureTypeKey;
        entity.SystemName        = edited.SystemName;
        entity.SecurityClass     = edited.SecurityClass;
        entity.FacilityTax       = edited.FacilityTax;
        entity.RealStructureId   = edited.RealStructureId;
        entity.RealStructureName = edited.RealStructureName;
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    /// <summary>The facility that takes what no category does. Null when the park has no structures left.</summary>
    public async Task SetDefaultStructureAsync(int parkId, int? structureId)
    {
        // One statement: a park opened and deleted at once can go between a read and a save.
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.IndyParks.Where(p => p.Id == parkId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DefaultStructureId, structureId)).ConfigureAwait(false);
    }

    /// <summary>Puts a rig in a slot, or empties it with 0. False when the structure is gone.</summary>
    public async Task<bool> SaveRigAsync(int structureId, int slotIndex, int rigTypeId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var entity = await db.IndyStructureRigs.FirstOrDefaultAsync(r =>
            r.StructureId == structureId && r.SlotIndex == slotIndex).ConfigureAwait(false);
        if (entity is null) return false;
        entity.RigTypeId = rigTypeId;
        await db.SaveChangesAsync().ConfigureAwait(false);
        return true;
    }

    public async Task AddServiceAsync(int structureId, int typeId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        db.IndyStructureServices.Add(new IndyStructureService { StructureId = structureId, TypeId = typeId });
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    public async Task RemoveServiceAsync(int structureId, int typeId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.IndyStructureServices
            .Where(s => s.StructureId == structureId && s.TypeId == typeId)
            .ExecuteDeleteAsync().ConfigureAwait(false);
    }

    public async Task ClearServicesAsync(int structureId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.IndyStructureServices.Where(v => v.StructureId == structureId).ExecuteDeleteAsync().ConfigureAwait(false);
    }

    // ── What each does ────────────────────────────────────────────────────

    // ⚠️ Written without reading first. A row read while another save is under way still holds the
    // old structure, and EF writes nothing when that is the one being saved: the other save, a blank
    // from a drop-down whose list was replaced, was then the one that stayed.
    public async Task AssignAsync(int parkId, string categoryKey, int? structureId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        if (await db.IndyCategoryAssignments.Where(a => a.ParkId == parkId && a.CategoryKey == categoryKey)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.StructureId, structureId)).ConfigureAwait(false) > 0) return;

        // A park made before the category was.
        db.IndyCategoryAssignments.Add(new IndyCategoryAssignment { ParkId = parkId, CategoryKey = categoryKey, StructureId = structureId });
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    /// <summary>Adds an item that goes its own way, to no structure yet, and returns it with its id.</summary>
    public async Task<IndyItemException> AddExceptionAsync(int parkId, int typeId, string typeName)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var entity = new IndyItemException { ParkId = parkId, TypeId = typeId, TypeName = typeName };
        db.IndyItemExceptions.Add(entity);
        await db.SaveChangesAsync().ConfigureAwait(false);
        return entity;
    }

    public async Task AssignExceptionAsync(int exceptionId, int? structureId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.IndyItemExceptions.Where(e => e.Id == exceptionId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.StructureId, structureId)).ConfigureAwait(false);
    }

    public async Task DeleteExceptionAsync(int exceptionId)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.IndyItemExceptions.Where(e => e.Id == exceptionId).ExecuteDeleteAsync().ConfigureAwait(false);
    }
}
