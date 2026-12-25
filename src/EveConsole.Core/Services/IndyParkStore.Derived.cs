using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

// What a structure's link and its system decide for it, and putting the stored rows right when they say otherwise.
public sealed partial class IndyParkStore
{
    /// <summary>
    /// An NPC station's services as the Upwell service modules that do the same job, so a park
    /// says what the station is good for in the same terms as its structures.
    ///
    /// <para>Only services with an Upwell equivalent appear. A laboratory stands for both labs,
    /// since an NPC lab researches, copies and invents; no NPC station offers reactions or a
    /// capital shipyard, and so none is given one.</para>
    /// </summary>
    private static readonly (int ServiceId, int ModuleTypeId)[] NpcServiceModules =
    [
        (StationServiceIds.Factory,           35878),   // Standup Manufacturing Plant I
        (StationServiceIds.Laboratory,        35891),   // Standup Research Lab I
        (StationServiceIds.Laboratory,        35886),   // Standup Invention Lab I
        (StationServiceIds.ReprocessingPlant, 35899),   // Standup Reprocessing Facility I
        (StationServiceIds.Refinery,          35899),
        (StationServiceIds.Market,            35892),   // Standup Market Hub I
        (StationServiceIds.Cloning,           35894),   // Standup Cloning Center I
        (StationServiceIds.JumpCloneFacility, 35894),
    ];

    /// <summary>
    /// The system each structure is in, where that can be known: a linked facility's own system,
    /// otherwise the system its name names. Structures with neither are left out, which is what
    /// leaves their security class to be chosen by hand.
    ///
    /// <para>⚠️ A linked facility wins over the typed name. The link says which structure this
    /// is, and that structure is in exactly one system — so the name is corrected to it, not the
    /// other way round.</para>
    /// </summary>
    private static async Task<Dictionary<int, ParkSystem>> ResolveSystemsAsync(
        AppDbContext db, IReadOnlyList<IndyStructure> structures)
    {
        // Linked facility → system, from whichever table knows the facility. NPC stations are in
        // the SDE; player structures in the formal table, the name cache or the corp's own list.
        var facilityIds = structures.Where(s => s.RealStructureId is > 0)
                                    .Select(s => s.RealStructureId!.Value).Distinct().ToList();
        var facilitySystem = new Dictionary<long, int>();

        var stationIds = facilityIds.Where(f => f <= int.MaxValue).Select(f => (int)f).ToList();
        if (stationIds.Count > 0)
            foreach (var st in await db.SdeStations.AsNoTracking()
                         .Where(s => stationIds.Contains(s.StationId))
                         .Select(s => new { s.StationId, s.SolarSystemId }).ToListAsync().ConfigureAwait(false))
                facilitySystem[st.StationId] = st.SolarSystemId;

        var playerIds = facilityIds.Where(f => f > int.MaxValue).ToList();
        if (playerIds.Count > 0)
        {
            foreach (var r in await db.Structures.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId) && s.SolarSystemId > 0)
                         .Select(s => new { s.StructureId, s.SolarSystemId }).ToListAsync().ConfigureAwait(false))
                facilitySystem.TryAdd(r.StructureId, r.SolarSystemId);

            foreach (var r in await db.EsiStructureNames.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId) && s.SolarSystemId > 0)
                         .Select(s => new { s.StructureId, s.SolarSystemId }).ToListAsync().ConfigureAwait(false))
                facilitySystem.TryAdd(r.StructureId, r.SolarSystemId);

            foreach (var r in await db.EsiCorpStructures.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId) && s.SystemId > 0)
                         .Select(s => new { s.StructureId, s.SystemId }).ToListAsync().ConfigureAwait(false))
                facilitySystem.TryAdd(r.StructureId, r.SystemId);
        }

        // Unlinked → the system of that exact name. Names are unique; case is not trusted.
        var typedNames = structures
            .Where(s => s.RealStructureId is not > 0 && !string.IsNullOrWhiteSpace(s.SystemName))
            .Select(s => s.SystemName.Trim().ToLowerInvariant()).Distinct().ToList();

        var systemIds = facilitySystem.Values.Distinct().ToList();
        // In the database: EF Core translates only the parameterless ToLower (to SQL LOWER).
#pragma warning disable CA1311
        var known = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => systemIds.Contains(s.SolarSystemId) || typedNames.Contains(s.Name.ToLower()))
            .Select(s => new { s.SolarSystemId, s.Name, s.Security })
            .ToListAsync().ConfigureAwait(false);
#pragma warning restore CA1311

        var byId   = known.ToDictionary(s => s.SolarSystemId);
        var byName = known.GroupBy(s => s.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());

        var result = new Dictionary<int, ParkSystem>();
        foreach (var s in structures)
        {
            var sys = s.RealStructureId is > 0
                ? (facilitySystem.TryGetValue(s.RealStructureId.Value, out var sid) ? byId.GetValueOrDefault(sid) : null)
                : byName.GetValueOrDefault((s.SystemName ?? "").Trim().ToLowerInvariant());

            if (sys is not null)
                result[s.Id] = new ParkSystem(
                    sys.SolarSystemId, sys.Name, SecurityClassFor(sys.SolarSystemId, sys.Security));
        }

        return result;
    }

    /// <summary>What a linked facility is: its name, the park's key for its hull (null where the
    /// park has none), and for an NPC station the operation that decides its services.</summary>
    private sealed record ResolvedFacility(string? Name, string? TypeKey, int? OperationId);

    /// <summary>
    /// What each linked structure's facility is, from whichever table knows it. Unlinked
    /// structures are left out.
    ///
    /// <para>A facility no table knows keeps the name it was linked under and gets no hull, so its
    /// type stays the park's to choose.</para>
    /// </summary>
    private static async Task<Dictionary<int, ResolvedFacility>> ResolveFacilitiesAsync(
        AppDbContext db, IReadOnlyList<IndyStructure> structures)
    {
        var linked = structures.Where(s => s.RealStructureId is > 0).ToList();
        if (linked.Count == 0) return [];

        var ids   = linked.Select(s => s.RealStructureId!.Value).Distinct().ToList();
        var known = new Dictionary<long, (string? Name, int TypeId, int? OperationId, bool Npc)>();

        var stationIds = ids.Where(f => f <= int.MaxValue).Select(f => (int)f).ToList();
        if (stationIds.Count > 0)
            foreach (var st in await db.SdeStations.AsNoTracking()
                         .Where(s => stationIds.Contains(s.StationId))
                         .Select(s => new { s.StationId, s.Name, s.OperationId }).ToListAsync().ConfigureAwait(false))
                known[st.StationId] = (st.Name, 0, st.OperationId, true);

        // Player structures, the formal table first: the first name found is kept, and a later
        // source can still supply a hull an earlier one lacked.
        void Merge(long id, string name, int typeId)
        {
            known.TryGetValue(id, out var k);
            known[id] = (string.IsNullOrWhiteSpace(k.Name) ? name : k.Name,
                         k.TypeId > 0 ? k.TypeId : typeId, null, false);
        }

        var playerIds = ids.Where(f => f > int.MaxValue).ToList();
        if (playerIds.Count > 0)
        {
            foreach (var r in await db.Structures.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name, s.TypeId }).ToListAsync().ConfigureAwait(false))
                Merge(r.StructureId, r.Name, r.TypeId);

            foreach (var r in await db.EsiStructureNames.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name, s.TypeId }).ToListAsync().ConfigureAwait(false))
                Merge(r.StructureId, r.Name, r.TypeId);

            foreach (var r in await db.EsiCorpStructures.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name, s.TypeId }).ToListAsync().ConfigureAwait(false))
                Merge(r.StructureId, r.Name, r.TypeId);
        }

        var result = new Dictionary<int, ResolvedFacility>();
        foreach (var s in linked)
        {
            var found = known.TryGetValue(s.RealStructureId!.Value, out var f);
            var name  = found && !string.IsNullOrWhiteSpace(f.Name) ? f.Name
                      : string.IsNullOrWhiteSpace(s.RealStructureName) ? null
                      : s.RealStructureName;
            var key   = !found ? null : f.Npc ? NpcStationKey : IndyBulkAddService.KeyForTypeId(f.TypeId);

            result[s.Id] = new ResolvedFacility(name, key, found && f.Npc ? f.OperationId : null);
        }
        return result;
    }

    /// <summary>
    /// Writes back what a structure's link and system decide for it wherever the stored row
    /// disagrees, and updates the loaded rows to match: a linked facility's name and hull, the
    /// system name and security class, and for an NPC station its services and empty rigs.
    ///
    /// <para>Nothing is written for a park that already agrees, which is every park after the
    /// first load.</para>
    /// </summary>
    private static async Task CorrectDerivedAsync(
        AppDbContext                      db,
        List<IndyStructure>               structures,
        Dictionary<int, ParkSystem>   systems,
        Dictionary<int, ResolvedFacility> facilities)
    {
        void Derive(IndyStructure s)
        {
            if (facilities.TryGetValue(s.Id, out var f))
            {
                if (f.Name is { } name)   { s.DisplayName = name; s.RealStructureName = name; }
                if (f.TypeKey is { } key) s.StructureTypeKey = key;
            }
            if (systems.TryGetValue(s.Id, out var r))
            {
                s.SystemName    = r.Name;
                s.SecurityClass = r.SecurityClass;
            }
            // After the hull, which the link may just have made an NPC station.
            if (s.StructureTypeKey == NpcStationKey) s.FacilityTax = NpcFacilityTax;
        }

        var changed = new List<int>();
        var retyped = new List<int>();
        foreach (var s in structures)
        {
            var before = (s.DisplayName, s.RealStructureName, s.StructureTypeKey, s.SystemName, s.SecurityClass, s.FacilityTax);
            Derive(s);
            if (before != (s.DisplayName, s.RealStructureName, s.StructureTypeKey, s.SystemName, s.SecurityClass, s.FacilityTax))
                changed.Add(s.Id);
            if (before.StructureTypeKey != s.StructureTypeKey)
                retyped.Add(s.Id);
        }

        var npc    = structures.Where(s => s.StructureTypeKey == NpcStationKey).ToList();
        var npcIds = npc.Select(s => s.Id).ToList();
        if (changed.Count == 0 && npc.Count == 0) return;

        if (changed.Count > 0)
            foreach (var entity in await db.IndyStructures.Where(s => changed.Contains(s.Id)).ToListAsync().ConfigureAwait(false))
                Derive(entity);

        // Rigs a structure cannot carry come off: all of an NPC station's, and those that do not
        // fit a hull the link has just changed — as choosing another type by hand does. A hull
        // with no rig list at all (the SDE not imported) is left alone rather than stripped.
        var typeOf = structures.ToDictionary(s => s.Id, s => s.StructureTypeKey);
        var rigsOf = retyped.Count > 0 ? await RigsByHullAsync(db).ConfigureAwait(false) : [];
        foreach (var rig in await db.IndyStructureRigs
                     .Where(r => r.RigTypeId > 0 && (retyped.Contains(r.StructureId) || npcIds.Contains(r.StructureId)))
                     .ToListAsync().ConfigureAwait(false))
        {
            var key  = typeOf[rig.StructureId];
            var fits = rigsOf.GetValueOrDefault(key) ?? [];
            if (key == NpcStationKey || (fits.Count > 0 && fits.All(o => o.TypeId != rig.RigTypeId)))
                rig.RigTypeId = 0;
        }

        // An NPC station's services are the station's own: what its operation offers, as the
        // Upwell modules that do the same job — and none while it is not linked to a station.
        if (npc.Count > 0)
        {
            var opIds = npc.Select(s => facilities.GetValueOrDefault(s.Id)?.OperationId)
                           .OfType<int>().Distinct().ToList();

            var offered = (await db.SdeStationOperationServices.AsNoTracking()
                    .Where(o => opIds.Contains(o.OperationId)).ToListAsync().ConfigureAwait(false))
                .GroupBy(o => o.OperationId)
                .ToDictionary(g => g.Key, g => g.Select(o => o.ServiceId).ToHashSet());

            var stored = (await db.IndyStructureServices.AsNoTracking()
                    .Where(v => npcIds.Contains(v.StructureId)).ToListAsync().ConfigureAwait(false))
                .GroupBy(v => v.StructureId)
                .ToDictionary(g => g.Key, g => g.Select(v => v.TypeId).ToHashSet());

            foreach (var s in npc)
            {
                var services = facilities.GetValueOrDefault(s.Id)?.OperationId is int op
                            && offered.TryGetValue(op, out var ids)
                    ? ids
                    : new HashSet<int>();

                var wanted = NpcServiceModules.Where(m => services.Contains(m.ServiceId))
                                              .Select(m => m.ModuleTypeId).ToHashSet();

                if ((stored.GetValueOrDefault(s.Id) ?? new HashSet<int>()).SetEquals(wanted)) continue;

                await db.IndyStructureServices.Where(v => v.StructureId == s.Id).ExecuteDeleteAsync().ConfigureAwait(false);
                foreach (var typeId in wanted)
                    db.IndyStructureServices.Add(new IndyStructureService { StructureId = s.Id, TypeId = typeId });
            }
        }

        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The system of that whole name, ignoring case, or null. A name in the interface language is the same system,
    /// and the answer carries its English, which is what the park saves and is matched by.
    /// </summary>
    public async Task<ParkSystem?> FindSystemAsync(string name)
    {
        var text = name.Trim();
        if (text.Length == 0) return null;

        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var lower = text.ToLowerInvariant();
        // In the database: EF Core translates only the parameterless ToLower (to SQL LOWER),
        // not a culture overload or a StringComparison.
#pragma warning disable CA1311, CA1862
        var sys = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => s.Name.ToLower() == lower)
            .Select(s => new { s.SolarSystemId, s.Name, s.Security })
            .FirstOrDefaultAsync().ConfigureAwait(false);
#pragma warning restore CA1311, CA1862

        if (sys is null)
        {
            await SdeNames.EnsureLoadedAsync().ConfigureAwait(false);
            if (ShownSystemId(text) is int shownId)
                sys = await db.SdeSolarSystems.AsNoTracking()
                    .Where(s => s.SolarSystemId == shownId)
                    .Select(s => new { s.SolarSystemId, s.Name, s.Security })
                    .FirstOrDefaultAsync().ConfigureAwait(false);
        }

        return sys is null ? null : new ParkSystem(sys.SolarSystemId, sys.Name, SecurityClassFor(sys.SolarSystemId, sys.Security));
    }

    /// <summary>The one system whose name in the interface language is <paramref name="text"/>,
    /// ignoring case. Null when none is — part of a name is still being typed — and when two are,
    /// since that says nothing about which was meant.</summary>
    private static int? ShownSystemId(string text)
    {
        var ids = SdeNames.Find(SdeNameKind.SolarSystem, text)
            .Where(id => string.Equals(SdeNames.SolarSystem(id, ""), text, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();
        return ids.Count == 1 ? (int)ids[0] : null;
    }

    /// <summary>
    /// A system's security class from its id and true security. One rule for bulk add, the
    /// system box and the loader, so the three cannot disagree about a border system.
    ///
    /// <para>⚠️ Low sec is any true security above 0.0, not a rounded one. A few systems (thirteen
    /// in the current SDE) sit between 0.0 and 0.05; the game shows them as 0.1 and treats them as
    /// low sec, but rounded to one decimal they read 0.0 and were classed null sec — the wrong rig
    /// bonus, and since the class follows the system and is locked, one nobody could correct.</para>
    /// </summary>
    internal static string SecurityClassFor(int systemId, double security)
    {
        // Wormhole systems sit above 30000000 in their own id range and take no rig bonus band.
        if (systemId >= 31000000) return "wormhole";
        if (SecurityLevel.Rounded(security) >= 0.5) return "highsec";
        return security > 0.0 ? "lowsec" : "nullsec";
    }
}
