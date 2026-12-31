using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Worklist;

/// <summary>What each character level keeps with its character: the group's levels, at a station.</summary>
public static class CharacterLevelTargets
{
    /// <summary>
    /// Units of each type to keep with each character at each station, from the enabled character
    /// levels: the group's target times its multiplier, as a station level reads it. Two levels of
    /// one character and station that share a type add up.
    /// </summary>
    public static async Task<Dictionary<(long CharacterId, long Station, int TypeId), long>> LoadAsync(
        AppDbContext db, CancellationToken ct)
    {
        var targets = new Dictionary<(long, long, int), long>();
        var levels = await db.WorklistCharacterLevels.AsNoTracking().Where(l => l.Enabled).ToListAsync(ct);
        if (levels.Count == 0) return targets;

        var groupIds = levels.Select(l => l.GroupId).Distinct().ToList();
        var multipliers = await db.InvLevelGroups.AsNoTracking()
            .Where(g => groupIds.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => Math.Max(1, g.Multiplier), ct);
        var byGroup = (await db.InvLevelItems.AsNoTracking()
                .Where(i => groupIds.Contains(i.GroupId)).ToListAsync(ct))
            .GroupBy(i => i.GroupId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var level in levels)
        {
            if (!byGroup.TryGetValue(level.GroupId, out var items)) continue;
            var mult = multipliers.GetValueOrDefault(level.GroupId, 1);
            foreach (var i in items)
            {
                var key = (level.CharacterId, level.LocationId, i.TypeId);
                targets[key] = targets.GetValueOrDefault(key) + (long)i.TargetQuantity * mult;
            }
        }
        return targets;
    }
}

/// <summary>
/// Items at the right station held by the wrong owner.
///
/// <para>A character builds only with what is in its own hangar or its corporation's. So material
/// is kept in one corporation, the default one (<see cref="WorklistSettings.DefaultCorporationId"/>),
/// where every alt in it can use it. Two kinds of task come out of that:</para>
/// <list type="bullet">
/// <item><b>To the corporation.</b> A Worklist item (of an order or an inventory level) that a
/// character holds — in its hangar, or a container there — goes to the
/// default corporation, at a station where it has a hangar. What the character's levels keep with
/// it stays. With <see cref="WorklistSettings.DefaultCorpFromOtherCorps"/>, the player's other
/// corporations give theirs too.</item>
/// <item><b>To a character.</b> A character level short at its station is given what it lacks
/// from the default corporation's hangar there. It's how an alt outside that corporation gets
/// material to build with; hauling brings it to the station first (the level counts there as a
/// station level would).</item>
/// </list>
///
/// <para>⚠️ Never touched: blueprints (what an alt outside the corporation holds is what it can
/// build), assembled ships, anything fitted to a ship or in one of its bays (the fuel bay among
/// them), the fuels in a ship's cargo hold (see <see cref="ShipFuel"/>), and anything in asset
/// safety. The rest of a docked ship's cargo hold is given like a hangar's, less what a
/// haul puts down out of it (<see cref="WithoutCarried"/>). An item two owners' snapshots both list counts where the newest
/// one has it, or a hold just unloaded into the corporation's hangar would be "given" twice.</para>
///
/// <para>Done when the next asset polls show it moved: like every task, it simply stops appearing.</para>
/// </summary>
public class TransferGenerator(
    IDbContextFactory<AppDbContext> dbFactory,
    IndustryAssignmentService       assignment,
    WorklistSettings                settings) : IWorklistGenerator
{
    public const string SourceId = "transfers";
    public string Id          => SourceId;
    public string DisplayName => WorklistText.SourceTransfers;

    private const int ShipCategory      = 6;
    private const int BlueprintCategory = 9;

    /// <summary>A ship's cargo hold, the one place in a ship whose contents are given: anything else
    /// in a ship is fitted to it or in a bay of its own, the fuel bay among them.</summary>
    private const string CargoFlag = "Cargo";

    /// <summary>
    /// What a ship carries in its cargo hold as fuel, left with it (the user's rule, 2026-11-09):
    /// Liquid Ozone and Strontium Clathrates, and the four isotopes. A cyno ship's ozone lights its
    /// cyno, a capital's isotopes jump it, and there is often more in the hold than the fuel bay takes.
    /// </summary>
    private static readonly HashSet<int> ShipFuel = [16273, 16275, 16274, 17887, 17888, 17889];

    private sealed record Row(long ItemId, long OwnerId, bool IsCorp, int TypeId, long Station, long Quantity, long Ship)
    {
        /// <summary>In the cargo hold of <see cref="Ship"/>, rather than in the hangar.</summary>
        public bool InShip => Ship != 0;
    }

    private sealed record Pilot(long Id, string Name, long Corp);

    /// <summary>What there is to hand over, and between whom: what the tasks are made from.</summary>
    private sealed record Holdings(
        long Home, HashSet<int> Types, List<Pilot> Characters, HashSet<long> HomeStations,
        Dictionary<(long CharacterId, long Station, int TypeId), long> Targets, List<Row> Rows,
        Dictionary<(long OwnerId, long Station, int TypeId), long> Held,
        Dictionary<(long OwnerId, long Station, int TypeId), long> InFlownHold, double SurplusBand)
    {
        /// <summary>
        /// What each owner gives the default corporation, by station and item. What a character's
        /// level keeps stays, and the rest goes back once it is more than the surplus band over that
        /// level — then all of it, down to the level. Nothing kept is nothing over: all of it goes.
        /// </summary>
        public IEnumerable<(long OwnerId, long Station, int TypeId, long Give)> ToHome()
        {
            if (Home == 0) yield break;
            var ours = Characters.Select(c => c.Id).ToHashSet();
            foreach (var ((owner, station, typeId), units) in Held)
            {
                if (owner == Home || !HomeStations.Contains(station)) continue;
                var keep = ours.Contains(owner) ? Targets.GetValueOrDefault((owner, station, typeId)) : 0;
                if (units > keep * (1 + SurplusBand) && units > keep) yield return (owner, station, typeId, units - keep);
            }
        }
    }

    /// <summary>
    /// The units a transfer to the default corporation still has to hand over, by station and item:
    /// in a hangar, but someone else's, so no hauler can pick them up until the transfer is done.
    ///
    /// <para>⚠️ For the hauling plan, and from the same reckoning as the tasks, so an item is never
    /// both one pilot's to hand over and another's to carry off: 5,400 Reinforced Carbon Fiber in a
    /// pilot's own hangar was a stop on another corporation's hauling loop, which could not touch it.
    /// Where no transfer is raised, as at a station the corporation has no hangar in, nothing is
    /// held back: goods bought by a trading alt are fetched as they always were.</para>
    ///
    /// <para>Not what is in a ship's hold, which the plan's stock never counts at a station.</para>
    /// </summary>
    internal static async Task<Dictionary<(long Station, int TypeId), long>> ToHandOverAsync(
        AppDbContext db, IndustryAssignmentService assignment, WorklistSettings settings, CancellationToken ct)
    {
        if (settings.DefaultCorporationId == 0 || await LoadAsync(db, assignment, settings, ct) is not { } all) return [];
        var inHangar = all.Rows.Where(r => !r.InShip)
            .GroupBy(r => (r.OwnerId, r.Station, r.TypeId))
            .ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
        return all.ToHome()
            .Select(x => (x.Station, x.TypeId, Units: Math.Min(x.Give, inHangar.GetValueOrDefault((x.OwnerId, x.Station, x.TypeId)))))
            .Where(x => x.Units > 0)
            .GroupBy(x => (x.Station, x.TypeId))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Units));
    }

    /// <summary>Null when there is nothing a transfer could be about.</summary>
    private static async Task<Holdings?> LoadAsync(
        AppDbContext db, IndustryAssignmentService assignment, WorklistSettings settings, CancellationToken ct)
    {
        var home    = settings.DefaultCorporationId;
        var targets = await CharacterLevelTargets.LoadAsync(db, ct);
        if (home == 0 && targets.Count == 0) return null;

        var types = await WorklistTypesAsync(db, ct);
        if (types.Count == 0) return null;

        var characters = (await db.Characters.AsNoTracking()
                .Select(c => new { c.Id, c.Name, Corp = (long)c.CorporationId }).ToListAsync(ct))
            .Select(c => new Pilot(c.Id, c.Name, c.Corp)).ToList();
        var corps   = await assignment.UsableCorporationsAsync(settings.IncludeNonPersonalCorps, ct);

        // The default corporation's hangars: wherever it holds anything at all.
        var homeStations = home == 0 ? [] : (await db.EsiAssets.AsNoTracking()
                .Where(a => a.OwnerType == "corporation" && a.OwnerId == home)
                .Select(a => a.RootLocationId).Distinct().ToListAsync(ct))
            .ToHashSet();
        // ⚠️ Only inside the Worklist's asset scope — its region or other choice, and the extra
        // stations — as every other task. Held anywhere else, an item is not the Worklist's to move.
        var scope = await InvLevelService.ResolveScopeFilterAsync(db, settings.IndustryScope, settings.IndustryScopeId, ct);
        if (scope is not null)
        {
            scope.UnionWith(await db.WorklistIndyScopeStations.AsNoTracking().Select(s => s.LocationId).ToListAsync(ct));
            homeStations.IntersectWith(scope);
        }
        var stations = homeStations.Concat(targets.Keys.Select(k => k.Station))
            .Where(s => scope is null || scope.Contains(s)).ToHashSet();
        if (stations.Count == 0) return null;

        var rows = await RowsAsync(db, types, stations, home, settings.DefaultCorpFromOtherCorps, corps, ct);
        var ships = await ShipsAsync(db, ct);
        rows = await StillAboardAsync(db, rows, ships, ct);
        var held = rows.GroupBy(r => (r.OwnerId, r.Station, r.TypeId))
                       .ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
        // Only the ship its pilot is in: the hold a haul puts cargo down out of.
        var flown = rows.Where(r => r.InShip && (ships.GetValueOrDefault(r.OwnerId) is not { } ship || ship == r.Ship))
                        .GroupBy(r => (r.OwnerId, r.Station, r.TypeId))
                        .ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
        return new Holdings(home, types, characters, homeStations, targets, rows, held, flown, settings.CharacterSurplusBandPercent / 100.0);
    }

    /// <summary>The ship each pilot is sitting in; null where it is not known.</summary>
    private static async Task<Dictionary<long, long?>> ShipsAsync(AppDbContext db, CancellationToken ct) =>
        (await db.CharacterStatuses.AsNoTracking().Select(s => new { s.CharacterId, s.ShipItemId }).ToListAsync(ct))
            .ToDictionary(s => s.CharacterId, s => s.ShipItemId);

    /// <summary>
    /// The rows less what has been ticked off as put down out of a hold since its pilot's asset poll:
    /// delivered on a haul, it would otherwise be asked for as a transfer until the next poll.
    /// </summary>
    private static async Task<List<Row>> StillAboardAsync(
        AppDbContext db, List<Row> rows, Dictionary<long, long?> ships, CancellationToken ct)
    {
        if (!rows.Any(r => r.InShip)) return rows;
        var marks = await db.HaulMarks.AsNoTracking().ToListAsync(ct);
        if (marks.Count == 0) return rows;
        var clocks = await HaulLag.AssetClocksAsync(db, ct);

        var kept = rows.Where(r => !r.InShip).ToList();
        foreach (var hold in rows.Where(r => r.InShip).GroupBy(r => (r.OwnerId, r.Ship)))
        {
            var (pilot, ship) = hold.Key;
            if ((ships.GetValueOrDefault(pilot) is { } current && current != ship) || !clocks.TryGetValue(pilot, out var polled))
            {
                kept.AddRange(hold);
                continue;
            }
            // What was picked up since the poll is in none of these rows, so it has no part in this.
            var mine = marks.Where(m => m.PilotId == pilot && (m.FromHold || m.PickedAt <= polled)).ToList();
            var left = HaulLag.HoldNow(hold.Select(r => (r.Ship, r.TypeId, r.Quantity)), mine, polled);
            foreach (var r in hold)
            {
                var units = Math.Clamp(left.GetValueOrDefault(r.TypeId), 0, r.Quantity);
                left[r.TypeId] = left.GetValueOrDefault(r.TypeId) - units;
                if (units > 0) kept.Add(r with { Quantity = units });
            }
        }
        return kept;
    }

    /// <summary>
    /// A transfer less what a haul on the list puts down out of the same pilot's hold, or null when
    /// that is all of it. It is on its way to where it is wanted, and handing it over at the station
    /// the pilot happened to be polled in is a task that undoes the other: one G-O Trigger Neurolink
    /// Conduit, picked up out of the corporation's hangar for the next stop of a loop, was asked for
    /// back at the stop before it.
    /// </summary>
    /// <param name="carried">Units each type the hauls put down out of the pilot's hold.</param>
    internal static WorklistItem? WithoutCarried(WorklistItem item, IReadOnlyDictionary<int, long> carried)
    {
        if (item.TransferHold is not { } hold) return item;
        long Moving(int typeId) => Math.Min(hold.Units.GetValueOrDefault(typeId), carried.GetValueOrDefault(typeId));

        IReadOnlyList<WorklistLine> was = item.Lines.Count > 0
            ? item.Lines : [new WorklistLine(item.TypeId, item.TypeName, item.Quantity)];
        if (was.All(l => Moving(l.TypeId) == 0)) return item;

        var lines = was.Select(l => l with { Quantity = l.Quantity - Moving(l.TypeId) }).Where(l => l.Quantity > 0).ToList();
        if (lines.Count == 0) return null;

        var left = hold.Units.Where(u => u.Value > Moving(u.Key)).ToDictionary(u => u.Key, u => u.Value - Moving(u.Key));
        // Said only while something in a hold is still to be handed over; another ship's may be.
        var some = hold.OtherShips || lines.Any(l => left.ContainsKey(l.TypeId));
        return WithLines(item with
        {
            Detail       = some ? item.MarkedDetail : hold.DetailWithout,
            TransferHold = hold with { Units = left },
        }, lines, hold.ToName);
    }

    /// <summary>The task for these lines: one is the task's own item, more are listed under it.</summary>
    private static WorklistItem WithLines(WorklistItem item, List<WorklistLine> lines, string toName)
    {
        var one    = lines.Count == 1 ? lines[0] : null;
        var phrase = one is not null
            ? string.Format(WorklistText.TransferOneLine, one.Quantity, one.TypeName)
            : Plurals.Format(WorklistText.ResourceManager, nameof(WorklistText.TransferTypesOther), lines.Count);
        return item with
        {
            // The station in the title: the row is read without being opened, and a transfer
            // is done where the goods are.
            Title    = string.Format(WorklistText.TransferTitle, phrase, toName, item.LocationName),
            TypeId   = one?.TypeId ?? 0,
            TypeName = one?.TypeName ?? "",
            Quantity = one?.Quantity ?? 0,
            Lines    = one is null ? lines : [],
            IconUrl  = one is null ? item.IconUrl : null,
        };
    }

    public async Task<List<WorklistItem>> GenerateAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        if (await LoadAsync(db, assignment, settings, ct) is not { } all) return [];
        var (home, types, characters, _, targets, rows, held, flownHold, _) = all;
        var corpOf      = characters.ToDictionary(c => c.Id, c => c.Corp);
        var restockBand = settings.CharacterRestockBandPercent / 100.0;
        var ships  = await ShipsAsync(db, ct);
        var inHold = rows.Where(r => r.InShip).Select(r => (r.OwnerId, r.Station)).ToHashSet();

        var names     = await NamesAsync(db, ct);
        var typeNames = await db.SdeTypes.AsNoTracking()
            .Where(t => types.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => SdeNames.Type(t.TypeId, t.Name), ct);
        var clocks = await HaulLag.AssetClocksAsync(db, ct);

        string NameOf(long id, bool corp) => names.GetValueOrDefault(id,
            string.Format(corp ? WorklistText.CorpWithId : WorklistText.CharacterWithId, id));
        string PlaceOf(long id) => names.GetValueOrDefault(id, string.Format(WorklistText.LocationWithId, id));
        string TypeOf(int id) => typeNames.GetValueOrDefault(id, string.Format(WorklistText.TypeWithId, id));

        // Who does a corporation's part: a character of ours in it, the first by name.
        long MemberOf(long corp) => characters.Where(c => c.Corp == corp).OrderBy(c => c.Name, StringComparer.CurrentCulture)
                                              .Select(c => c.Id).FirstOrDefault();

        var items = new List<WorklistItem>();

        WorklistItem Task(long from, bool fromCorp, long to, bool toCorp, long station, long doer,
                          List<WorklistLine> lines, string detail, int priority)
        {
            var asOf = new[] { from, to }.Select(o => clocks.GetValueOrDefault(o)).Where(t => t != default).DefaultIfEmpty().Min();
            return WithLines(new WorklistItem
            {
                Key           = $"transfer:{from}:{to}:{station}",
                Source        = Id,
                Kind          = WorklistKind.Transfer,
                Title         = "",   // with its lines, below
                Detail        = detail,
                CharacterId   = doer,
                CharacterName = doer == 0 ? "" : NameOf(doer, false),
                LocationId    = station,
                LocationName  = PlaceOf(station),
                Priority      = priority,
                IconUrl       = toCorp ? WorklistIcons.CorporationLogo(to) : WorklistIcons.Portrait(to),
                DataAsOf      = asOf == default ? null : asOf,
            }, lines, NameOf(to, toCorp));
        }

        // ── To the default corporation ────────────────────────────────────────
        if (home != 0)
        {
            foreach (var group in all.ToHome().GroupBy(x => (x.OwnerId, x.Station)))
            {
                var (owner, station) = group.Key;
                var isCorp = !corpOf.ContainsKey(owner);
                var lines = group
                    .Select(x => new WorklistLine(x.TypeId, TypeOf(x.TypeId), x.Give))
                    .OrderBy(l => l.TypeName, StringComparer.CurrentCulture)
                    .ToList();

                var place = PlaceOf(station);
                var corp  = NameOf(home, true);
                long doer;
                string detail;
                if (isCorp)
                {
                    doer   = MemberOf(owner);
                    detail = string.Format(WorklistText.TransferCorpToCorp,
                        doer == 0 ? NameOf(owner, true) : NameOf(doer, false), NameOf(owner, true), corp, place);
                }
                else if (corpOf.GetValueOrDefault(owner) == home)
                {
                    doer   = owner;
                    detail = string.Format(WorklistText.TransferToCorpInCorp, NameOf(owner, false), corp, place);
                }
                else
                {
                    doer   = owner;
                    detail = string.Format(WorklistText.TransferToCorpContract, NameOf(owner, false), corp, place);
                }

                // Said, since the hold has to be opened to find them.
                var plain = detail;
                if (inHold.Contains((owner, station))) detail += " " + WorklistText.TransferSomeInHold;

                var task = Task(owner, isCorp, home, true, station, doer, lines, detail, WorklistPriority.TransferToCorp);
                var inFlown = flownHold.Where(h => h.Key.OwnerId == owner && h.Key.Station == station)
                                       .ToDictionary(h => h.Key.TypeId, h => h.Value);
                items.Add(inFlown.Count == 0 ? task : task with
                {
                    TransferHold = new TransferHold(owner, inFlown, NameOf(home, true), plain,
                        rows.Any(r => r.InShip && r.OwnerId == owner && r.Station == station
                                   && ships.GetValueOrDefault(owner) is { } ship && r.Ship != ship)),
                });
            }
        }

        // ── To a character, for its character level ───────────────────────────
        if (home != 0)
        {
            var corpLeft = held.Where(h => h.Key.OwnerId == home)
                               .ToDictionary(h => (h.Key.Station, h.Key.TypeId), h => h.Value);

            foreach (var group in targets.GroupBy(t => (t.Key.CharacterId, t.Key.Station)).OrderBy(g => g.Key.CharacterId))
            {
                var (who, station) = group.Key;
                if (!corpOf.ContainsKey(who)) continue;   // a character no longer here

                var lines = new List<WorklistLine>();
                foreach (var (key, target) in group.OrderBy(g => g.Key.TypeId))
                {
                    // Left alone until it is more than the restock band under its level, then
                    // given enough to fill it all the way back up.
                    var has  = held.GetValueOrDefault((who, station, key.TypeId));
                    if (has >= target * (1 - restockBand)) continue;
                    var lack = target - has;
                    var there = corpLeft.GetValueOrDefault((station, key.TypeId));
                    var give  = Math.Min(lack, there);
                    if (give <= 0) continue;
                    corpLeft[(station, key.TypeId)] = there - give;
                    lines.Add(new WorklistLine(key.TypeId, TypeOf(key.TypeId), give));
                }
                if (lines.Count == 0) continue;
                lines = [.. lines.OrderBy(l => l.TypeName, StringComparer.CurrentCulture)];

                var place = PlaceOf(station);
                var corp  = NameOf(home, true);
                var inHome = corpOf[who] == home;
                var doer   = inHome ? who : MemberOf(home);
                var detail = inHome
                    ? string.Format(WorklistText.TransferFromCorpSelf, NameOf(who, false), corp, place)
                    : string.Format(WorklistText.TransferFromCorpContract,
                          doer == 0 ? corp : NameOf(doer, false), corp, NameOf(who, false), place);

                items.Add(Task(home, true, who, false, station, doer, lines, detail, WorklistPriority.TransferToCharacter));
            }
        }

        return items;
    }

    /// <summary>
    /// The Worklist's items: every item in the groups its inventory rules, station levels and
    /// character levels use, and every item of a customer order still to be supplied.
    /// </summary>
    private static async Task<HashSet<int>> WorklistTypesAsync(AppDbContext db, CancellationToken ct)
    {
        var groupIds = (await db.WorklistInvRules.AsNoTracking().Where(r => r.Enabled).Select(r => r.GroupId).ToListAsync(ct))
            .Concat(await db.WorklistStationLevels.AsNoTracking().Where(l => l.Enabled).Select(l => l.GroupId).ToListAsync(ct))
            .Concat(await db.WorklistCharacterLevels.AsNoTracking().Where(l => l.Enabled).Select(l => l.GroupId).ToListAsync(ct))
            .Distinct().ToList();

        var types = (await db.InvLevelItems.AsNoTracking()
                .Where(i => groupIds.Contains(i.GroupId)).Select(i => i.TypeId).ToListAsync(ct))
            .ToHashSet();

        foreach (var o in (await db.TrackedOrders.AsNoTracking()
                     .Where(o => o.Status == "pending" && o.Side != StorePosting.Buy).ToListAsync(ct))
                 .Where(o => OrderContractLinks.StillToSupply(o) > 0))
            types.Add(o.TypeId);

        return types;
    }

    /// <summary>
    /// The holdings that can be transferred, at the stations asked about: characters', the default
    /// corporation's, and the player's other corporations' when they give too. Each placed at its
    /// station, and marked when it's in a ship's cargo hold.
    /// </summary>
    private static async Task<List<Row>> RowsAsync(
        AppDbContext db, HashSet<int> types, HashSet<long> stations, long home, bool givers,
        HashSet<long>? corps, CancellationToken ct)
    {
        var typeList    = types.ToList();
        var stationList = stations.ToList();
        var raw = await db.EsiAssets.AsNoTracking()
            .Where(a => typeList.Contains(a.TypeId) && stationList.Contains(a.RootLocationId))
            .Select(a => new { a.ItemId, a.OwnerId, a.OwnerType, a.TypeId, a.LocationId, a.LocationType,
                               a.LocationFlag, a.Quantity, a.IsSingleton, a.RootLocationId })
            .ToListAsync(ct);

        raw = [.. raw.Where(a => a.OwnerType != "corporation"
                              || a.OwnerId == home
                              || (givers && (corps is null || corps.Contains(a.OwnerId))))];
        if (raw.Count == 0) return [];

        // What each item sits in, up its chain, to see a ship's fit or asset safety above it.
        var parents = new Dictionary<long, (long LocationId, string LocationType, string Flag, int TypeId)>();
        var frontier = raw.Where(a => a.LocationType == "item").Select(a => a.LocationId).Distinct().ToList();
        for (var depth = 0; depth < 8 && frontier.Count > 0; depth++)
        {
            var found = await db.EsiAssets.AsNoTracking()
                .Where(a => frontier.Contains(a.ItemId))
                .Select(a => new { a.ItemId, a.LocationId, a.LocationType, a.LocationFlag, a.TypeId })
                .ToListAsync(ct);
            foreach (var f in found) parents.TryAdd(f.ItemId, (f.LocationId, f.LocationType, f.LocationFlag, f.TypeId));
            frontier = [.. found.Where(f => f.LocationType == "item" && !parents.ContainsKey(f.LocationId))
                                .Select(f => f.LocationId).Distinct()];
        }

        var lookUp = typeList.Concat(parents.Values.Select(p => p.TypeId)).Distinct().ToList();
        var categoryOf = await db.SdeTypes.AsNoTracking()
            .Where(t => lookUp.Contains(t.TypeId))
            .Join(db.SdeGroups.AsNoTracking(), t => t.GroupId, g => g.GroupId, (t, g) => new { t.TypeId, g.CategoryId })
            .ToDictionaryAsync(x => x.TypeId, x => x.CategoryId, ct);

        // An item two snapshots list is where the newest has it.
        var clocks = await HaulLag.AssetClocksAsync(db, ct);
        var newest = raw.GroupBy(a => a.ItemId).Where(g => g.Count() > 1)
            .ToDictionary(g => g.Key, g => g.MaxBy(a => clocks.GetValueOrDefault(a.OwnerId))!.OwnerId);

        var rows = new List<Row>(raw.Count);
        foreach (var a in raw)
        {
            if (newest.TryGetValue(a.ItemId, out var keeper) && keeper != a.OwnerId) continue;
            var category = categoryOf.GetValueOrDefault(a.TypeId);
            if (category == BlueprintCategory) continue;
            if (category == ShipCategory && a.IsSingleton) continue;
            if (a.LocationFlag == "AssetSafety") continue;

            // Up the chain: fitted to a ship, in one of its bays, a fuel in its hold, or in asset
            // safety, is never moved.
            var keep = true;
            var ship = 0L;
            var (loc, locType, flag) = (a.LocationId, a.LocationType, a.LocationFlag);
            for (var depth = 0; depth < 8 && locType == "item" && parents.TryGetValue(loc, out var p); depth++)
            {
                if (categoryOf.GetValueOrDefault(p.TypeId) == ShipCategory)
                {
                    // ⚠️ The cargo hold only, and not its fuel: the fuel bay's isotopes are the
                    // ship's own jump fuel, the other bays are packed for the ship's work, and a
                    // cyno ship's ozone in its hold lights its cyno.
                    if (flag != CargoFlag || ShipFuel.Contains(a.TypeId)) { keep = false; break; }
                    ship = loc;
                }
                if (p.Flag == "AssetSafety") { keep = false; break; }
                (loc, locType, flag) = (p.LocationId, p.LocationType, p.Flag);
            }
            if (!keep) continue;

            rows.Add(new Row(a.ItemId, a.OwnerId, a.OwnerType == "corporation", a.TypeId, a.RootLocationId, a.Quantity, ship));
        }
        return rows;
    }

    private static async Task<Dictionary<long, string>> NamesAsync(AppDbContext db, CancellationToken ct)
    {
        var map = (await db.SdeStations.AsNoTracking()
                .Select(s => new { Id = (long)s.StationId, s.Name }).ToListAsync(ct))
            .ToDictionary(s => s.Id, s => SdeNames.Station(s.Id, s.Name));
        foreach (var s in await db.EsiStructureNames.AsNoTracking().Where(s => s.Name != "")
                     .Select(s => new { s.StructureId, s.Name }).ToListAsync(ct))
            map[s.StructureId] = s.Name;
        foreach (var c in await db.Characters.AsNoTracking().Select(c => new { c.Id, c.Name }).ToListAsync(ct))
            map[c.Id] = c.Name;
        foreach (var c in await db.Corporations.AsNoTracking().Select(c => new { Id = (long)c.Id, c.Name }).ToListAsync(ct))
            map[c.Id] = c.Name;
        return map;
    }
}
