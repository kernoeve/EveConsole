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

public record LocationOption(long Id, string Name, int RegionId, string Region)
{
    /// <summary>A place with no region to show. ⚠️ A constructor of its own, not optional
    /// arguments: EF's query expressions cannot call a constructor that leaves any out.</summary>
    public LocationOption(long id, string name) : this(id, name, 0, "") { }

    /// <summary>A system's region, shown to the right of it in every system picker; "" otherwise.</summary>
    public string RegionLabel => RegionId > 0 ? SdeNames.Region(RegionId, Region) : Region;
}

/// <summary>A search result as a list shows it: the place, and a system's region beside it.</summary>
public sealed record ShownPlace(string Name, string Region)
{
    public override string ToString() => Name;
}

public record InvTypeResult(int TypeId, string Name);

/// <param name="Contracts">Contracts we are BUYING through: what they ask for.</param>
/// <param name="SellOrders">Units still listed on our own open sell orders.</param>
/// <param name="ContractsSelling">What our own outstanding contracts hand over.</param>
public record InvAvailability(long Assets, long IndustryJobs, long BuyOrders, long Contracts = 0,
                              long SellOrders = 0, long ContractsSelling = 0)
{
    public long Total => Assets + IndustryJobs + BuyOrders + Contracts + SellOrders + ContractsSelling;
}

/// <param name="IsBlueprint">⚠️ Which image the icon comes from. EVE's image server serves a
/// blueprint under /bp and everything else under /icon, and asking for the wrong one gets a
/// blank rather than a fallback.</param>
/// <param name="Print">⚠️ Copy for a blueprint: a level of one counts copy runs, originals count
/// nothing, so a row for one is about copies — the light-blue picture and "(Copy)". None for a
/// reaction formula (always an original) and for anything else. See PrintLabel.</param>
public record InvTypeMeta(
    string Name, double Volume, double? MarketPrice, double? BuildPrice, bool IsBlueprint = false,
    PrintKind Print = PrintKind.None);

public class InvLevelService(IDbContextFactory<AppDbContext> dbFactory)
{
    // ── Group CRUD ────────────────────────────────────────────────────────────

    // ── Collection CRUD ───────────────────────────────────────────────────────

    public async Task<List<InvLevelCollection>> LoadCollectionsAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.InvLevelCollections.OrderBy(c => c.Name).ToListAsync(ct);
    }

    public async Task<InvLevelCollection> AddCollectionAsync(string name, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var c = new InvLevelCollection { Name = name };
        db.InvLevelCollections.Add(c);
        await db.SaveChangesAsync(ct);
        return c;
    }

    public async Task RenameCollectionAsync(int id, string name, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.InvLevelCollections.Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, name), ct);
    }

    public async Task DeleteCollectionAsync(int id, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        // Orphan groups (move to Default / no collection)
        await db.InvLevelGroups.Where(g => g.CollectionId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.CollectionId, (int?)null), ct);
        await db.InvLevelCollections.Where(c => c.Id == id).ExecuteDeleteAsync(ct);
    }

    // ── Group CRUD ────────────────────────────────────────────────────────────

    public async Task<List<InvLevelGroup>> LoadGroupsAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.InvLevelGroups.OrderBy(g => g.Name).ToListAsync(ct);
    }

    /// <summary>
    /// Everything the dialog decides, copied onto a group.
    ///
    /// <para>⚠️ ONE mapping, deliberately. There were three — add, update, and a literal in the
    /// view model that rebuilt the row after an edit — and a field missing from the third silently
    /// reverted the other two. The row kept the stale value, and the Multiplier setter then
    /// re-saved the whole group FROM THE ROW, writing it back over what had just been stored.
    /// Packaged-only never saved for exactly that reason, and scope had the same bug before it.
    /// A new flag added here reaches all three.</para>
    /// </summary>
    public static void ApplyTo(InvLevelGroup g, InvGroupDialogResult r)
    {
        g.Name                   = r.Name;
        g.CollectionId           = r.CollectionId;
        g.Scope                  = r.Scope;
        g.LocationId             = r.LocationId;
        g.LocationName           = r.LocationName;
        g.Multiplier             = r.Multiplier;
        g.IncludeAssets          = r.IncludeAssets;
        g.IncludeIndustryJobs    = r.IncludeIndustryJobs;
        g.IncludeMarketBuyOrders = r.IncludeMarketBuyOrders;
        g.IncludeContractsBuying = r.IncludeContractsBuying;
        g.IncludeMarketSellOrders = r.IncludeMarketSellOrders;
        g.IncludeContractsSelling = r.IncludeContractsSelling;
        g.PackagedOnly           = r.PackagedOnly;
    }

    public async Task<InvLevelGroup> AddGroupAsync(InvGroupDialogResult r, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var g = new InvLevelGroup();
        ApplyTo(g, r);
        db.InvLevelGroups.Add(g);
        await db.SaveChangesAsync(ct);
        return g;
    }

    public async Task UpdateGroupAsync(int groupId, InvGroupDialogResult r, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var g = await db.InvLevelGroups.FindAsync([groupId], ct);
        if (g is null) return;
        ApplyTo(g, r);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteGroupAsync(int groupId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.InvLevelItems.Where(i => i.GroupId == groupId).ExecuteDeleteAsync(ct);
        await db.InvLevelGroups.Where(g => g.Id == groupId).ExecuteDeleteAsync(ct);
    }

    // ── Item CRUD ─────────────────────────────────────────────────────────────

    public async Task<List<InvLevelItem>> LoadItemsAsync(int groupId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.InvLevelItems.Where(i => i.GroupId == groupId).ToListAsync(ct);
    }

    /// <summary>
    /// Adds an item to a group at the target the caller asked for.
    ///
    /// <para>The target used to be hardcoded to 1, so the quantity typed into the add dialog was
    /// collected, passed along and then discarded — every item landed at 1 whatever was entered.
    /// Callers with no opinion still get 1 from the default.</para>
    /// </summary>
    public async Task<InvLevelItem?> AddItemAsync(
        int groupId, int typeId, int targetQty = 1, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        if (await db.InvLevelItems.AnyAsync(i => i.GroupId == groupId && i.TypeId == typeId, ct))
            return null;
        var item = new InvLevelItem
        {
            GroupId = groupId, TypeId = typeId, TargetQuantity = Math.Max(1, targetQty),
        };
        db.InvLevelItems.Add(item);
        await db.SaveChangesAsync(ct);
        return item;
    }

    public async Task UpdateItemTargetAsync(int itemId, int targetQty, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.InvLevelItems.Where(i => i.Id == itemId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.TargetQuantity, targetQty), ct);
    }

    public async Task DeleteItemAsync(int itemId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.InvLevelItems.Where(i => i.Id == itemId).ExecuteDeleteAsync(ct);
    }

    // ── Item type search ──────────────────────────────────────────────────────

    /// <summary>
    /// Published types whose name contains <paramref name="text"/> — in English or as the screen
    /// names them, since a name may be typed either way. The results carry the English; the
    /// picker shows each in the interface language.
    /// </summary>
    public async Task<IReadOnlyList<InvTypeResult>> SearchTypesAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        await SdeNames.EnsureLoadedAsync(ct);
        var shown = SdeNames.Find(SdeNameKind.Type, text).Select(id => (int)id).ToList();
        await using var db = dbFactory.CreateDbContext();
        return await db.SdeTypes
            .Where(t => (EF.Functions.Like(t.Name, $"%{text}%") || shown.Contains(t.TypeId)) && t.Published)
            .OrderBy(t => t.Name)
            .Take(40)
            .Select(t => new InvTypeResult(t.TypeId, t.Name))
            .ToListAsync(ct);
    }

    // ── Location search ───────────────────────────────────────────────────────

    public async Task<IReadOnlyList<LocationOption>> SearchLocationsAsync(
        string scope, string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        await using var db = dbFactory.CreateDbContext();

        if (scope == "Station")
        {
            // NPC stations from SDE — by the English or by the name the screen shows for one. The
            // structures below are player-named, and have only the one name to search.
            await SdeNames.EnsureLoadedAsync(ct);
            var shown = SdeNames.Find(SdeNameKind.Station, text).Select(id => (int)id).ToList();

            var npc = await db.SdeStations
                .Where(s => EF.Functions.Like(s.Name, $"%{text}%") || shown.Contains(s.StationId))
                .OrderBy(s => s.Name).Take(shown.Count == 0 ? 40 : 200)
                .Select(s => new LocationOption(s.StationId, s.Name))
                .ToListAsync(ct);

            // Player structures from ESI name cache
            var player = await db.EsiStructureNames
                .Where(s => EF.Functions.Like(s.Name, $"%{text}%"))
                .OrderBy(s => s.Name).Take(40)
                .Select(s => new LocationOption(s.StructureId, s.Name))
                .ToListAsync(ct);

            // Corp-owned structures
            var corp = await db.EsiCorpStructures
                .Where(s => EF.Functions.Like(s.Name, $"%{text}%"))
                .OrderBy(s => s.Name).Take(40)
                .Select(s => new LocationOption(s.StructureId, s.Name))
                .ToListAsync(ct);

            var hits = npc
                .Concat(player)
                .Concat(corp)
                .GroupBy(l => l.Id)
                .Select(g => g.First());
            return shown.Count == 0
                ? hits.OrderBy(l => l.Name).Take(50).ToList()
                : RankStations(hits, text).Take(50).ToList();
        }

        // Systems and regions are SDE names, so they are found by the name the screen shows as
        // well as by the English.
        await SdeNames.EnsureLoadedAsync(ct);
        var systems = scope == "System" ? SdeNames.Find(SdeNameKind.SolarSystem, text).Select(id => (int)id).ToList() : [];
        var regions = scope == "Region" ? SdeNames.Find(SdeNameKind.Region, text).Select(id => (int)id).ToList() : [];

        return scope switch
        {
            "System" => await db.SdeSolarSystems
                .Where(s => (EF.Functions.Like(s.Name, $"%{text}%") || systems.Contains(s.SolarSystemId)) && !s.IsWormhole)
                .OrderBy(s => s.Name).Take(40)
                // The region comes along: every system picker shows it beside the name.
                .Join(db.SdeRegions, s => s.RegionId, r => r.RegionId,
                      (s, r) => new LocationOption(s.SolarSystemId, s.Name, s.RegionId, r.Name))
                .ToListAsync(ct),

            "Region" => await db.SdeRegions
                .Where(r => (EF.Functions.Like(r.Name, $"%{text}%") || regions.Contains(r.RegionId)) && !r.IsWormhole)
                .OrderBy(r => r.Name).Take(40)
                .Select(r => new LocationOption(r.RegionId, r.Name))
                .ToListAsync(ct),

            _ => []
        };
    }

    /// <summary>
    /// Stations ranked again on whichever of each one's two names holds the text: the name itself
    /// first, then names starting with it, then the rest, shorter before longer — the ranking the
    /// Corp Activity pickers use. The SQL orders by the English only, which would put a name typed
    /// as the screen shows it wherever its English happens to sort, and past the cut.
    /// </summary>
    private static IEnumerable<LocationOption> RankStations(IEnumerable<LocationOption> rows, string text) =>
        rows.Select(r => (Row: r, Name: r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                                            ? r.Name : SdeNames.Location(r.Id, r.Name)))
            .OrderBy(x => x.Name.Equals(text, StringComparison.OrdinalIgnoreCase)     ? 0
                        : x.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1
                        : 2)
            .ThenBy(x => x.Name.Length)
            .ThenBy(x => x.Name, StringComparer.CurrentCulture)
            .Select(x => x.Row);

    // ── Scope resolution ──────────────────────────────────────────────────────

    /// <summary>
    /// A scope's place as the screen names it: a region, a solar system or an NPC station in the
    /// interface language, a player structure as it is (players name those).
    ///
    /// <para>⚠️ Display only. The English is what a group, a posting or the worklist saves, and
    /// what goes back into it — call this where the name becomes text, never on what is stored.</para>
    /// </summary>
    /// <param name="scope">The saved key — "Station", "System", "Region" or "Everywhere".</param>
    public static string ScopePlaceName(string scope, long? locationId, string english) => scope switch
    {
        "System"  when locationId is > 0 => SdeNames.SolarSystem(locationId.Value, english),
        "Region"  when locationId is > 0 => SdeNames.Region(locationId.Value, english),
        // One column holds a station or a structure; Location tells them apart by the id.
        "Station" when locationId is > 0 => SdeNames.Location(locationId.Value, english),
        _                                => english,
    };

    // Resolve the set of location IDs a group's scope covers — NPC stations + player/corp
    // structures, plus the solar-system id itself so items floating in space (or in a ship in
    // space, e.g. a titan a character is logged off in) are included. Null = Everywhere.
    private static Task<HashSet<long>?> ResolveScopeFilterAsync(
        AppDbContext db, InvLevelGroup group, CancellationToken ct)
        => ResolveScopeFilterAsync(db, group.Scope, group.LocationId, ct);

    /// <summary>
    /// Every location id that counts as inside a scope, or null for Everywhere.
    ///
    /// <para>Shared rather than duplicated: "which structures are in this region" is the kind of
    /// question two callers can easily answer differently — one remembering player structures and
    /// the other not — and then disagree about whether the same pile of material exists.</para>
    /// </summary>
    public static async Task<HashSet<long>?> ResolveScopeFilterAsync(
        AppDbContext db, string scope, long? locationId, CancellationToken ct)
    {
        // A region resolves through five queries, and inside a worklist build the same scope is
        // resolved by five or six generators. Once per build, per (scope, location) — and handed
        // out as a COPY, because callers union their own extra stations onto the set they get.
        var resolved = await Worklist.BuildCache.GetOrAddAsync(
            $"ScopeFilter:{scope}:{locationId}", () => ResolveScopeFilterUncachedAsync(db, scope, locationId, ct));
        return resolved is null ? null : new HashSet<long>(resolved);
    }

    private static async Task<HashSet<long>?> ResolveScopeFilterUncachedAsync(
        AppDbContext db, string scope, long? locationId, CancellationToken ct)
    {
        if (scope == "Station" && locationId.HasValue)
            return [locationId.Value];

        if (scope == "System" && locationId.HasValue)
        {
            int sysId = (int)locationId.Value;
            var ids = new HashSet<long> { sysId };
            ids.UnionWith(await db.SdeStations
                .Where(s => s.SolarSystemId == sysId).Select(s => (long)s.StationId).ToListAsync(ct));
            // ⚠️ The same three structure sources AssetLocations resolves an asset's system from,
            // or a scope and the assets in it disagree about where a structure is: one the
            // Structure Browser described by hand was in no scope at all.
            ids.UnionWith(await db.Structures
                .Where(s => s.SolarSystemId == sysId).Select(s => s.StructureId).ToListAsync(ct));
            ids.UnionWith(await db.EsiStructureNames
                .Where(s => s.SolarSystemId == sysId).Select(s => s.StructureId).ToListAsync(ct));
            ids.UnionWith(await db.EsiCorpStructures
                .Where(s => s.SystemId == sysId).Select(s => s.StructureId).ToListAsync(ct));
            return ids;
        }

        if (scope == "Region" && locationId.HasValue)
        {
            int regionId = (int)locationId.Value;
            var sysIds = await db.SdeSolarSystems
                .Where(s => s.RegionId == regionId).Select(s => s.SolarSystemId).ToListAsync(ct);
            var ids = new HashSet<long>(sysIds.Select(s => (long)s));
            ids.UnionWith(await db.SdeStations
                .Where(s => sysIds.Contains(s.SolarSystemId)).Select(s => (long)s.StationId).ToListAsync(ct));
            ids.UnionWith(await db.Structures
                .Where(s => sysIds.Contains(s.SolarSystemId)).Select(s => s.StructureId).ToListAsync(ct));
            ids.UnionWith(await db.EsiStructureNames
                .Where(s => sysIds.Contains(s.SolarSystemId)).Select(s => s.StructureId).ToListAsync(ct));
            ids.UnionWith(await db.EsiCorpStructures
                .Where(s => sysIds.Contains(s.SystemId)).Select(s => s.StructureId).ToListAsync(ct));
            return ids;
        }

        return null; // Everywhere
    }

    // Earliest active-job completion (EndDate) per product type, scoped like LoadAvailableAsync's
    // "in build" — so the completion date lines up with the in-build count.
    public async Task<Dictionary<int, DateTimeOffset>> LoadEarliestJobEndAsync(
        InvLevelGroup group, IReadOnlyList<int> typeIds, CancellationToken ct = default)
    {
        if (typeIds.Count == 0) return [];
        await using var db = dbFactory.CreateDbContext();
        var stationFilter = await ResolveScopeFilterAsync(db, group, ct);

        var q = db.EsiIndustryJobs
            .Where(j => (j.ActivityId == 1 || j.ActivityId == 9 || j.ActivityId == 11)
                     && j.Status == "active"
                     && j.ProductTypeId.HasValue
                     && typeIds.Contains(j.ProductTypeId!.Value));
        if (stationFilter != null)
            q = q.Where(j => stationFilter.Contains(j.FacilityId));

        var rows = await q
            .Select(j => new { Type = j.ProductTypeId!.Value, j.EndDate })
            .ToListAsync(ct);

        return rows.GroupBy(r => r.Type).ToDictionary(g => g.Key, g => g.Min(r => r.EndDate));
    }

    // ── Availability aggregation ──────────────────────────────────────────────

    /// <summary>
    /// The owners this tool speaks for: characters we hold a token for, and the corporations the
    /// user has marked personal on the Characters tool.
    ///
    /// <para>⚠️ Required, not a refinement. A director's token pulls the WHOLE corporation's
    /// assets, jobs and orders, and a member corp's hangars are not stock the user can build
    /// from or sell. Measured here: of the fuel blocks on hand, 849,225 units belonged to a corp
    /// the user is merely a member of against 397,025 that were actually theirs — so a stockpile
    /// read as comfortably supplied was in fact three times smaller than it looked.</para>
    ///
    /// <para>Same rule the Order Tracker's fulfilment matching and the Worklist's industry
    /// assignment already use, so the tools agree about what "we have" means.</para>
    /// </summary>
    /// <summary>
    /// Where the units of an item that a group counts as assets are, the most first. What is in a courier is at no place, and
    /// is left out; so are blueprints, whose level counts runs.
    /// </summary>
    public async Task<List<(string Place, long Units)>> PlacesOfAsync(string scope, long? locationId, bool packagedOnly, int typeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if ((await BlueprintTypeIdsAsync(db, [typeId], ct).ConfigureAwait(false)).Count > 0) return [];
        var owned  = await OwnedIdsAsync(db, ct).ConfigureAwait(false);
        var within = await ResolveScopeFilterAsync(db, scope, locationId, ct).ConfigureAwait(false);
        var found  = (await db.EsiAssets.AsNoTracking().Where(a => a.TypeId == typeId && owned.Contains(a.OwnerId))
                .Select(a => new { a.RootLocationId, a.Quantity, a.IsSingleton }).ToListAsync(ct).ConfigureAwait(false))
            .Where(a => (within is null || within.Contains(a.RootLocationId)) && !(packagedOnly && a.IsSingleton))
            .GroupBy(a => a.RootLocationId).Select(g => (Id: g.Key, Units: g.Sum(a => (long)a.Quantity))).OrderByDescending(g => g.Units).ToList();

        var ids     = found.Select(f => f.Id).ToList();
        var names   = await db.PlaceNamesAsync(ids, ct).ConfigureAwait(false);
        // In space, an asset is at the solar system itself.
        var systems = await db.SystemsAsync(ids.Where(id => id is > 0 and <= int.MaxValue && !names.ContainsKey(id)).Select(id => (int)id), ct).ConfigureAwait(false);
        return [.. found.Select(f => (
            names.TryGetValue(f.Id, out var name) ? SdeNames.Location(f.Id, name)
            : f.Id is > 0 and <= int.MaxValue && systems.TryGetValue((int)f.Id, out var system) ? SdeNames.SolarSystem(f.Id, system.Name)
            : string.Format(AssetsText.InvDetailPlaceUnknown, f.Id), f.Units))];
    }

    private static Task<HashSet<long>> OwnedIdsAsync(AppDbContext db, CancellationToken ct)
        => Worklist.BuildCache.GetOrAddAsync("InvLevel.OwnedIds", () => OwnedIdsUncachedAsync(db, ct));

    private static async Task<HashSet<long>> OwnedIdsUncachedAsync(AppDbContext db, CancellationToken ct)
    {
        var ids = await db.Characters.AsNoTracking()
            .Where(c => c.RefreshToken != "").Select(c => c.Id).ToListAsync(ct);

        // Corporation ids are int on the entity and long on every table that references one.
        ids.AddRange(await db.Corporations.AsNoTracking()
            .Where(c => c.IsPersonal).Select(c => (long)c.Id).ToListAsync(ct));

        return ids.ToHashSet();
    }

    /// <summary>
    /// Which of these types are blueprints.
    ///
    /// <para>Asked as "does anything have a blueprint activity" rather than by category, because
    /// that is the same table every other blueprint decision in the app is made from.</para>
    /// </summary>
    /// <summary>Runs left on each copy of these blueprint types, one entry per print: a print in
    /// two owners' snapshots takes the runs of the owner polled last.</summary>
    private static async Task<Dictionary<long, long>> RunsByItemAsync(
        AppDbContext db, IReadOnlyCollection<int> bpTypeIds, CancellationToken ct)
    {
        var clocks = await HaulLag.AssetClocksAsync(db, ct);
        return (await db.EsiBlueprints.AsNoTracking()
                .Where(b => bpTypeIds.Contains(b.TypeId) && b.Runs > 0)
                .Select(b => new { b.ItemId, b.OwnerId, b.Runs })
                .ToListAsync(ct))
            .GroupBy(b => b.ItemId)
            .ToDictionary(g => g.Key, g => (long)g.OrderByDescending(b => clocks.GetValueOrDefault(b.OwnerId)).First().Runs);
    }

    private static async Task<HashSet<int>> BlueprintTypeIdsAsync(
        AppDbContext db, IReadOnlyList<int> typeIds, CancellationToken ct) =>
        [.. await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => typeIds.Contains(p.TypeId))
            .Select(p => p.TypeId)
            .Distinct()
            .ToListAsync(ct)];

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068", Justification = "The token comes before optional parameters added after it; callers pass it by position, so moving it would change every call.")]
    public async Task<Dictionary<int, InvAvailability>> LoadAvailableAsync(
        InvLevelGroup group, IReadOnlyList<int> typeIds, CancellationToken ct = default,
        bool packagedOnly = false)
    {
        if (typeIds.Count == 0) return [];
        var all = await LoadAvailableAsync([(group, typeIds)], ct, packagedOnly);
        return all.GetValueOrDefault(group.Id) ?? [];
    }

    /// <summary>
    /// Availability for several groups at once, keyed by group id.
    /// </summary>
    /// <remarks>
    /// ⚠️ This is the shape the worklist must call. The single-group form above was called once
    /// per inventory rule from inside the demand gatherer, and each call is ten or so queries —
    /// owner ids, scope, assets, runs, delivery lag, jobs, orders, contracts — of which only the
    /// scope depends on the group. With twenty-eight rules that was close to three hundred round
    /// trips per generator, and three generators gather demand: measured at 180 ms a round trip
    /// over a remote link, minutes of the worklist's load were this method being asked the same
    /// questions twenty-eight times.
    ///
    /// <para>Every row is now loaded once for the union of every group's types, and each group's
    /// filters — its types, its scope, its Include flags, its packaging — are applied in memory,
    /// exactly as the per-group queries applied them. The single-group form is this with one
    /// request, so there is one implementation and the two cannot drift.</para>
    ///
    /// <para>The scope is resolved once per distinct (scope, location) rather than per group,
    /// since rules routinely share one.</para>
    /// </remarks>
    /// <param name="withScopeStations">Also count assets at the worklist's "Also count these
    /// stations", for a group whose own scope leaves them out. ⚠️ The worklist only: its Asset Scope
    /// said a trade hub's stock counted, and items with an inventory rule never saw it, so 1,642 Core
    /// Temperature Regulators in Jita were built again. The inventory tool shows the group's own scope.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068", Justification = "The token comes before optional parameters added after it; callers pass it by position, so moving it would change every call.")]
    public Task<Dictionary<int, Dictionary<int, InvAvailability>>> LoadAvailableAsync(
        IReadOnlyList<(InvLevelGroup Group, IReadOnlyList<int> TypeIds)> requests,
        CancellationToken ct = default, bool packagedOnly = false, bool withScopeStations = false)
    {
        // Three generators gather the same demand from the same rules, so they ask this with
        // the same groups and the same types. Keyed by exactly that, so a different request —
        // the inventory tool asking for one group — is its own load. Results are records the
        // callers only read.
        var key = "InvLevel.Available:" + (packagedOnly ? "P:" : "A:") + (withScopeStations ? "S:" : "")
                + string.Join("|", requests.OrderBy(r => r.Group.Id)
                      .Select(r => $"{r.Group.Id}=" + string.Join(",", r.TypeIds.Distinct().OrderBy(t => t))));
        return Worklist.BuildCache.GetOrAddAsync(key, () => LoadAvailableUncachedAsync(requests, packagedOnly, withScopeStations, ct));
    }

    private async Task<Dictionary<int, Dictionary<int, InvAvailability>>> LoadAvailableUncachedAsync(
        IReadOnlyList<(InvLevelGroup Group, IReadOnlyList<int> TypeIds)> requests,
        bool packagedOnly, bool withScopeStations, CancellationToken ct)
    {
        var result = new Dictionary<int, Dictionary<int, InvAvailability>>();
        requests = requests.Where(r => r.TypeIds.Count > 0).ToList();
        if (requests.Count == 0) return result;

        await using var db = dbFactory.CreateDbContext();

        var allTypes    = requests.SelectMany(r => r.TypeIds).Distinct().ToList();
        var ownerFilter = await OwnedIdsAsync(db, ct);

        var anyAssets    = requests.Any(r => r.Group.IncludeAssets);
        var anyJobs      = requests.Any(r => r.Group.IncludeIndustryJobs);
        var anyOrders    = requests.Any(r => r.Group.IncludeMarketBuyOrders);
        var anyContracts = requests.Any(r => r.Group.IncludeContractsBuying);
        var anySells     = requests.Any(r => r.Group.IncludeMarketSellOrders);
        var anySelling   = requests.Any(r => r.Group.IncludeContractsSelling);

        // ── Scope, once per distinct scope rather than per group ────────────
        var scopeFilters = new Dictionary<(string, long?), HashSet<long>?>();
        foreach (var (group, _) in requests)
        {
            var key = (group.Scope, group.LocationId);
            if (!scopeFilters.ContainsKey(key))
                scopeFilters[key] = await ResolveScopeFilterAsync(db, group, ct);
        }

        // ── Assets: every row for the union, filtered per group below ───────
        var bpTypeIds = anyAssets || anySelling ? await BlueprintTypeIdsAsync(db, allTypes, ct) : [];

        List<(long ItemId, int TypeId, int Quantity, long RootLocationId, bool IsSingleton)> assetRows = [];
        Dictionary<long, long> runsByItem = [];
        List<DeliveredPrint>  deliveredPrints = [];
        List<ContractMove>    contractMoves   = [];
        if (anyAssets)
        {
            assetRows = (await db.EsiAssets
                .Where(a => allTypes.Contains(a.TypeId) && ownerFilter.Contains(a.OwnerId))
                .Select(a => new { a.ItemId, a.TypeId, a.Quantity, a.RootLocationId, a.IsSingleton })
                .ToListAsync(ct))
                .Select(a => (a.ItemId, a.TypeId, a.Quantity, a.RootLocationId, a.IsSingleton))
                .ToList();

            // ⚠️ A blueprint level is written in RUNS, not copies, and the assets table cannot
            // answer in runs: a copy is one row of quantity 1 whether it carries two runs or
            // twenty. Counted that way, four Ark copies holding twenty runs between them read as
            // "4" against a target of five and asked for a fifth that was not needed.
            //
            // ⚠️ Copies ONLY. An original is unlimited runs and satisfies nothing here, which
            // looks wrong until you ask what a blueprint level is kept for: invention runs off a
            // copy and cannot touch the original, however many runs the original is good for. A
            // group holding a BPO and no copies is genuinely empty, and cutting copies is the
            // answer — the same reason the purchase pass counts only copies against a shelf.
            runsByItem = bpTypeIds.Count == 0
                ? []
                // ⚠️ By item, one copy each: a print in two owners' snapshots (it changed hands
                // between their polls) is one print, and keyed straight it threw. The owner polled
                // last has its runs as they are now.
                : await RunsByItemAsync(db, bpTypeIds, ct);

            // ⚠️ Plus the copies delivered jobs have made that the blueprint poll has not seen
            // yet, in runs, as the level is written. See DeliveryLag. Delivered items, and what
            // contracts and hauls have moved, are in the asset rows already (AssetActivity).
            if (bpTypeIds.Count > 0)
                deliveredPrints = await DeliveryLag.PrintsAsync(db, ct, bpTypeIds.ToList());

            // And what is still in a courier: in no asset row, but ours. See ContractLag.
            contractMoves = await ContractLag.InTransitAsync(db, ct, allTypes);
        }

        // ── Industry jobs: active manufacturing (1) and reactions (9, plus legacy 11) ──
        // Count the UNITS that will be produced = Runs × output-per-run, so the total is
        // consistent with asset quantities. Reactions and multi-output blueprints (e.g.
        // capital components, ammo) produce many units per run, so counting runs alone
        // undercounts — and reactions were previously excluded entirely.
        //
        // ⚠️ And copying (5), in copy RUNS: a level of a blueprint counts runs, and a copy job of
        // one copy at 600 runs is 600 runs on their way. Left out, a copy job raised for a short
        // level was raised again on the next refresh, for the same shortfall, while it ran.
        List<(int BlueprintTypeId, int ProductTypeId, int Runs, long FacilityId, int CopyRuns)> jobRows = [];
        Dictionary<(int, int), int> qtyMap = [];
        if (anyJobs)
        {
            jobRows = (await db.EsiIndustryJobs
                .Where(j => (j.ActivityId == 1 || j.ActivityId == 5 || j.ActivityId == 9 || j.ActivityId == 11)
                         && j.Status == "active"
                         && j.ProductTypeId.HasValue
                         && allTypes.Contains(j.ProductTypeId!.Value)
                         && ownerFilter.Contains(j.OwnerId))
                .Select(j => new { j.BlueprintTypeId, ProductTypeId = j.ProductTypeId!.Value, j.Runs, j.FacilityId,
                                   j.ActivityId, j.LicensedRuns })
                .ToListAsync(ct))
                .Select(j => (j.BlueprintTypeId, j.ProductTypeId, j.Runs, j.FacilityId,
                              CopyRuns: j.ActivityId == 5 ? Math.Max(1, j.LicensedRuns ?? 1) : 0))
                .ToList();

            if (jobRows.Count > 0)
            {
                // Output units per run, keyed by (blueprint, product). Use the job's own
                // blueprint so the count matches exactly what that job will deliver.
                var bpIds = jobRows.Select(j => j.BlueprintTypeId).Distinct().ToList();
                qtyMap = (await db.SdeBlueprintProducts.AsNoTracking()
                        .Where(p => bpIds.Contains(p.TypeId)
                                 && (p.Activity == "manufacturing" || p.Activity == "reaction"))
                        .Select(p => new { p.TypeId, p.ProductTypeId, p.Quantity })
                        .ToListAsync(ct))
                    .GroupBy(p => (p.TypeId, p.ProductTypeId))
                    .ToDictionary(g => g.Key, g => g.First().Quantity);
            }
        }

        // ── Market buy orders — active, not historical ───────────────────────
        List<(long OrderId, string OwnerType, int TypeId, int VolumeRemain, long LocationId)> orderRows = [];
        if (anyOrders)
            orderRows = (await db.EsiMarketOrders
                .Where(o => o.IsBuyOrder && !o.IsHistory && allTypes.Contains(o.TypeId)
                         && ownerFilter.Contains(o.OwnerId))
                .Select(o => new { o.OrderId, o.OwnerType, o.TypeId, o.VolumeRemain, o.LocationId })
                .ToListAsync(ct))
                .Select(o => (o.OrderId, o.OwnerType, o.TypeId, o.VolumeRemain, o.LocationId))
                .ToList();

        // ── Contracts we are buying through ──────────────────────────────────
        // Outstanding item exchanges of ours that ASK for the item, so accepting them brings it in.
        //
        // ⚠️ Requested, not offered. IsIncluded true means the issuer is handing the item over;
        // false means they want it delivered to them. This counts the false rows on contracts our
        // own characters and personal corporations issued, which is the contract-window equivalent
        // of a market buy order and the only shape that adds stock we do not already have.
        //
        // ⚠️ Ours only, by the same owner filter every block here uses — a contract sitting in a
        // corporation the player merely belongs to is somebody else's supply.
        //
        // ⚠️ Not scoped by station. A contract's end location is where it is collected, and the
        // item lands wherever the acceptor is told to put it; a location-scoped group would
        // otherwise silently drop every contract whose pickup happens to sit elsewhere.
        List<(int TypeId, long Quantity)> contractLines = [];
        if (anyContracts)
        {
            var mine = await db.EsiContracts.AsNoTracking()
                .Where(c => c.Status == "outstanding"
                         && c.Type == "item_exchange"
                         && ownerFilter.Contains(c.OwnerId)
                         && ownerFilter.Contains(c.IssuerId))
                .Select(c => c.ContractId)
                .Distinct()
                .ToListAsync(ct);

            if (mine.Count > 0)
                contractLines = (await db.EsiContractItems.AsNoTracking()
                    .Where(i => mine.Contains(i.ContractId)
                             && !i.IsIncluded
                             && allTypes.Contains(i.TypeId))
                    .Select(i => new { i.TypeId, i.Quantity })
                    .ToListAsync(ct))
                    .Select(i => (i.TypeId, i.Quantity))
                    .ToList();
        }

        // ── Market sell orders — active, ours ────────────────────────────────
        // ⚠️ What is still listed, not what was: VolumeRemain. The units sold have left already,
        // and the units listed have left the hangar into the market's escrow, so no asset row
        // counts them twice.
        List<(long OrderId, string OwnerType, int TypeId, int VolumeRemain, long LocationId)> sellRows = [];
        if (anySells)
            sellRows = (await db.EsiMarketOrders
                .Where(o => !o.IsBuyOrder && !o.IsHistory && allTypes.Contains(o.TypeId)
                         && ownerFilter.Contains(o.OwnerId))
                .Select(o => new { o.OrderId, o.OwnerType, o.TypeId, o.VolumeRemain, o.LocationId })
                .ToListAsync(ct))
                .Select(o => (o.OrderId, o.OwnerType, o.TypeId, o.VolumeRemain, o.LocationId))
                .ToList();

        // ── Contracts we are selling through ─────────────────────────────────
        // The other half of the contracts above: the lines our own outstanding item exchanges and
        // auctions HAND OVER (IsIncluded). Like a listed sell order, they have left the hangar —
        // a contract takes its goods out of the asset list the moment it is made — and are ours
        // until somebody accepts.
        //
        // ⚠️ Scoped by the contract's start location, unlike buying: that is where these goods
        // physically sit, and where a station-scoped group would have counted them before the
        // contract was made.
        List<(int TypeId, long Quantity, bool IsSingleton, bool IsCopy, long Runs, long? Site)> sellingLines = [];
        if (anySelling)
        {
            var selling = await db.EsiContracts.AsNoTracking()
                .Where(c => c.Status == "outstanding"
                         && (c.Type == "item_exchange" || c.Type == "auction")
                         && ownerFilter.Contains(c.OwnerId)
                         && ownerFilter.Contains(c.IssuerId))
                .Select(c => new { c.ContractId, c.StartLocationId })
                .ToListAsync(ct);
            var siteOf = selling.GroupBy(c => c.ContractId).ToDictionary(g => g.Key, g => g.First().StartLocationId);
            var ids    = siteOf.Keys.ToList();

            if (ids.Count > 0)
                sellingLines = (await db.EsiContractItems.AsNoTracking()
                    .Where(i => ids.Contains(i.ContractId)
                             && i.IsIncluded
                             && allTypes.Contains(i.TypeId))
                    .Select(i => new { i.ContractId, i.TypeId, i.Quantity, i.IsSingleton, i.IsBlueprintCopy, i.Runs })
                    .ToListAsync(ct))
                    .Select(i => (i.TypeId, i.Quantity, i.IsSingleton, i.IsBlueprintCopy == true,
                                  (long)(i.Runs ?? 0), siteOf.GetValueOrDefault(i.ContractId)))
                    .ToList();
        }

        List<long> scopeStations = withScopeStations
            ? await db.WorklistIndyScopeStations.AsNoTracking().Select(s => s.LocationId).ToListAsync(ct)
            : [];

        // ── Per group: the same filters the per-group queries applied, in memory ──
        foreach (var (group, typeIds) in requests)
        {
            var wanted        = typeIds.ToHashSet();
            var stationFilter = scopeFilters[(group.Scope, group.LocationId)];

            // Stock only: a job or an order is measured where the group says, wherever its output goes.
            var assetFilter = stationFilter is null || scopeStations.Count == 0
                ? stationFilter
                : [.. stationFilter, .. scopeStations];

            var assets    = new Dictionary<int, long>();
            var jobs      = new Dictionary<int, long>();
            var orders    = new Dictionary<int, long>();
            var contracts = new Dictionary<int, long>();

            if (group.IncludeAssets)
            {
                var rows = assetRows.Where(a => wanted.Contains(a.TypeId));
                if (assetFilter != null)
                    rows = rows.Where(a => assetFilter.Contains(a.RootLocationId));

                // Packaged only: skip assembled and fitted hulls. The group setting is the usual
                // source; the parameter is how the sale posting tool overrides it per posting.
                //
                // ⚠️ Blueprints are exempt, and that is not a nicety. Singleton on a blueprint does
                // not mean "assembled" — it means the item does not stack, which is true of every copy
                // and every researched original. Filtering on it would empty a blueprint group
                // outright, and a group of T2 copies is exactly where somebody would think to tick a
                // box about packaging.
                if (packagedOnly || group.PackagedOnly)
                    rows = rows.Where(a => !a.IsSingleton || bpTypeIds.Contains(a.TypeId));

                foreach (var g in rows.GroupBy(r => r.TypeId))
                {
                    if (!bpTypeIds.Contains(g.Key))
                    {
                        assets[g.Key] = g.Sum(r => (long)r.Quantity);
                        continue;
                    }

                    // ⚠️ A row the blueprints endpoint never returned counts for nothing rather
                    // than for one. Runs are the unit here, that row's run count is unknown, and
                    // guessing at it would report stock the group may not have — where a plain
                    // count at least could not be wrong about what it was counting.
                    assets[g.Key] = g.Sum(r => runsByItem.GetValueOrDefault(r.ItemId));
                }

                foreach (var p in deliveredPrints)
                {
                    if (!wanted.Contains(p.TypeId)) continue;
                    if (!ownerFilter.Contains(p.OwnerId)) continue;
                    if (assetFilter != null && !assetFilter.Contains(p.Site)) continue;
                    assets[p.TypeId] = assets.GetValueOrDefault(p.TypeId) + (long)p.Copies * p.RunsEach;
                }

                // Couriers' cargo last, and never below zero — see ContractLag. The same packaging rule
                // as the rows above. ⚠️ Blueprint types are left to the snapshot: they are counted
                // in runs here, and a contract line says how many copies, never their runs.
                foreach (var m in contractMoves)
                {
                    if (!wanted.Contains(m.TypeId) || bpTypeIds.Contains(m.TypeId)) continue;
                    if (!ownerFilter.Contains(m.OwnerId)) continue;
                    if (assetFilter != null && !assetFilter.Contains(m.Site)) continue;
                    if ((packagedOnly || group.PackagedOnly) && m.IsSingleton) continue;
                    assets[m.TypeId] = Math.Max(0, assets.GetValueOrDefault(m.TypeId) + m.Units);
                }
            }

            if (group.IncludeIndustryJobs)
            {
                // Scope by FacilityId (the structure the job runs in), NOT OutputLocationId —
                // the latter is the delivery hangar/container sub-location, which does not
                // resolve to a structure and would drop every job from location-scoped groups.
                foreach (var j in jobRows)
                {
                    if (!wanted.Contains(j.ProductTypeId)) continue;
                    if (stationFilter != null && !stationFilter.Contains(j.FacilityId)) continue;

                    // A copy job's Runs is how many copies it makes; each carries CopyRuns.
                    long perRun = j.CopyRuns > 0 ? j.CopyRuns
                        : qtyMap.TryGetValue((j.BlueprintTypeId, j.ProductTypeId), out var qy)
                            ? Math.Max(1, qy) : 1;
                    long units = (long)j.Runs * perRun;
                    jobs[j.ProductTypeId] = jobs.TryGetValue(j.ProductTypeId, out var cur) ? cur + units : units;
                }
            }

            if (group.IncludeMarketBuyOrders)
            {
                var rows = orderRows.Where(o => wanted.Contains(o.TypeId));
                if (stationFilter != null)
                    rows = rows.Where(o => stationFilter.Contains(o.LocationId));

                // ⚠️ One order, two rows. A corporation order placed by a character comes back
                // from both the character endpoint and the corporation one, and both are stored —
                // 25 open buy orders here are duplicated that way. Summing VolumeRemain straight
                // off the table therefore counts the same order twice: 12,886 units of
                // Fullerite-C32 on order read as 25,772, and a rule saw stock arriving that does
                // not exist.
                //
                // Deduplicated by OrderId, preferring the corporation's row — the same rule
                // MaterialPurchaseGenerator and InventoryLevelGenerator already apply.
                foreach (var g in rows
                             .GroupBy(o => o.OrderId)
                             .Select(g => g.Any(o => o.OwnerType == "corporation") ? g.First(o => o.OwnerType == "corporation") : g.First())
                             .GroupBy(o => o.TypeId))
                    orders[g.Key] = g.Sum(o => (long)o.VolumeRemain);
            }

            if (group.IncludeContractsBuying)
                foreach (var g in contractLines.Where(i => wanted.Contains(i.TypeId)).GroupBy(i => i.TypeId))
                    contracts[g.Key] = g.Sum(i => i.Quantity);

            var sells = new Dictionary<int, long>();
            if (group.IncludeMarketSellOrders)
            {
                var rows = sellRows.Where(o => wanted.Contains(o.TypeId));
                if (stationFilter != null)
                    rows = rows.Where(o => stationFilter.Contains(o.LocationId));

                // One order, two rows, as with buy orders above: the corporation's row wins.
                foreach (var g in rows
                             .GroupBy(o => o.OrderId)
                             .Select(g => g.Any(o => o.OwnerType == "corporation") ? g.First(o => o.OwnerType == "corporation") : g.First())
                             .GroupBy(o => o.TypeId))
                    sells[g.Key] = g.Sum(o => (long)o.VolumeRemain);
            }

            var selling = new Dictionary<int, long>();
            if (group.IncludeContractsSelling)
            {
                var rows = sellingLines.Where(i => wanted.Contains(i.TypeId));
                if (stationFilter != null)
                    rows = rows.Where(i => i.Site is long site && stationFilter.Contains(site));

                // The asset rules: assembled skipped when the group wants packaged only, and a
                // blueprint counted in the runs its copies carry — an original counts for nothing.
                foreach (var i in rows)
                {
                    long units;
                    if (bpTypeIds.Contains(i.TypeId))
                        units = i.IsCopy ? i.Runs * Math.Max(1, i.Quantity) : 0;
                    else if ((packagedOnly || group.PackagedOnly) && i.IsSingleton)
                        continue;
                    else
                        units = i.Quantity;
                    selling[i.TypeId] = selling.GetValueOrDefault(i.TypeId) + units;
                }
            }

            result[group.Id] = typeIds.Distinct().ToDictionary(
                id => id,
                id => new InvAvailability(
                    assets.GetValueOrDefault(id),
                    jobs.GetValueOrDefault(id),
                    orders.GetValueOrDefault(id),
                    contracts.GetValueOrDefault(id),
                    sells.GetValueOrDefault(id),
                    selling.GetValueOrDefault(id)));
        }

        return result;
    }


    // ── Type metadata lookup ──────────────────────────────────────────────────

    public async Task<Dictionary<int, InvTypeMeta>> GetTypeMetaAsync(
        IEnumerable<int> typeIds, CancellationToken ct = default)
    {
        var ids = typeIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        await using var db = dbFactory.CreateDbContext();

        var types = await db.SdeTypes
            .Where(t => ids.Contains(t.TypeId))
            .Select(t => new { t.TypeId, t.Name, Volume = t.PackagedVolume > 0 ? t.PackagedVolume : t.Volume })
            .ToListAsync(ct);

        // Which are prints, and which of those formulas. ⚠️ Not any blueprint-product row: a relic
        // has invention rows only, is no blueprint, and its picture is an ordinary icon.
        var activities = (await db.SdeBlueprintProducts.AsNoTracking()
                .Where(p => ids.Contains(p.TypeId))
                .Select(p => new { p.TypeId, p.Activity })
                .Distinct()
                .ToListAsync(ct))
            .GroupBy(p => p.TypeId)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Activity).ToHashSet());
        bool IsPrint(int id)   => activities.TryGetValue(id, out var a) && (a.Contains("manufacturing") || a.Contains("reaction"));
        bool IsFormula(int id) => activities.TryGetValue(id, out var a) && a.Contains("reaction");

        var buildCosts = await db.BuildCosts
            .Where(b => ids.Contains(b.TypeId))
            .ToDictionaryAsync(b => b.TypeId, b => (double)b.TotalCost, ct);

        // Market value follows the configured Default Pricing (Asset Value) source, which
        // already gap-fills missing prices with build cost × markup. Fall back to that same
        // build-cost markup in code, then to the ESI average, so the column is never blank
        // just because ESI has no average price for an item (e.g. low-volume faction hulls).
        var defaults    = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        int?   cfgId    = defaults?.AssetValueConfigId;
        string priceKind = defaults?.AssetValuePriceType ?? MarketPriceType.Sell;
        double markup   = 1.0 + (double)(defaults?.MissingPriceMarkupPct ?? 0) / 100.0;

        var configPrices = new Dictionary<int, double>();
        if (cfgId.HasValue)
        {
            var rows = await db.MarketItemPrices.AsNoTracking()
                .Where(p => ids.Contains(p.TypeId) && p.ConfigId == cfgId.Value)
                .ToListAsync(ct);
            foreach (var p in rows)
                configPrices[p.TypeId] = priceKind switch
                {
                    MarketPriceType.Buy      => p.BuyPrice,
                    MarketPriceType.Midpoint => p.Midpoint,
                    _                        => p.SellPrice,
                };
        }

        var avgPrices = await db.EsiAdjustedPrices
            .Where(p => ids.Contains(p.TypeId))
            .ToDictionaryAsync(p => p.TypeId, p => p.AveragePrice, ct);

        double? MarketValue(int typeId)
        {
            if (configPrices.TryGetValue(typeId, out var cp) && cp > 0) return cp;
            if (buildCosts.TryGetValue(typeId, out var bc) && bc > 0)   return bc * markup;
            if (avgPrices.TryGetValue(typeId, out var ap) && ap > 0)    return ap;
            return null;
        }

        return types.ToDictionary(
            t => t.TypeId,
            t => new InvTypeMeta(
                t.Name,
                t.Volume,
                MarketValue(t.TypeId),
                buildCosts.TryGetValue(t.TypeId, out var bc) && bc > 0 ? bc : null,
                IsPrint(t.TypeId),
                IsPrint(t.TypeId) && !IsFormula(t.TypeId) ? PrintKind.Copy : PrintKind.None));
    }

    public async Task<Dictionary<int, string>> GetTypeNamesAsync(
        IEnumerable<int> typeIds, CancellationToken ct = default)
    {
        var meta = await GetTypeMetaAsync(typeIds, ct);
        return meta.ToDictionary(kv => kv.Key, kv => kv.Value.Name);
    }
}
