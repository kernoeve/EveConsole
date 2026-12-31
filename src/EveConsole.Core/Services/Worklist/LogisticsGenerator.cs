using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services.Worklist;

/// <summary>Why a station wants something, which is also how urgent moving it is.</summary>
public enum HaulReason { Unblocking, Restock, Refine, Surplus }

/// <summary>
/// One station's need for one item, and what is asking for it.
///
/// <para>The same figures the hauling plan is built from, reported rather than acted on. Anything
/// computed separately would drift from what the tool actually does the first time either
/// changed, so this is the planner's own working shown.</para>
/// </summary>
/// <param name="OrderJobs">Materials for builds a customer order is waiting on.</param>
/// <param name="Jobs">Materials for builds nothing is waiting on — restocking production.</param>
/// <param name="InventoryLevels">The share of job demand that traces back to a stock target
/// rather than to an order.</param>
/// <param name="StationLevels">What a station level says should sit here regardless of jobs.</param>
/// <summary>
/// One reason a station wants something: what is being made, and how much of this material it
/// eats.
///
/// <para><b>⚠️ The driver is the product, not a queued EVE job.</b> Nothing here has been started
/// — these are builds the worklist is suggesting — so the thing to name is what would be made.
/// A row saying "Nidhoggur ×2 needs 1,200,000 Tritanium" answers the question people actually ask
/// of a need, which is not "how much" but "what for".</para>
/// </summary>
/// <param name="DriverKind">What sort of demand: a build, an invention, a blueprint the job needs
/// present, or a station level that asks for stock regardless of any job.</param>
public sealed record NeedDriver(
    int            DriverTypeId,
    string         DriverName,
    NeedDriverKind DriverKind,
    long           Units,
    long           Qty)
{
    /// <summary>The sort of demand, as shown.</summary>
    public string Kind => DriverKind switch
    {
        NeedDriverKind.Build              => WorklistText.DriverBuild,
        NeedDriverKind.BlueprintFor       => WorklistText.DriverBlueprintFor,
        NeedDriverKind.Invention          => WorklistText.DriverInvention,
        NeedDriverKind.CopiesForInvention => WorklistText.DriverCopiesForInvention,
        NeedDriverKind.KeptForCopying     => WorklistText.DriverKeptForCopying,
        _                                 => WorklistText.DriverStationLevel,
    };

    /// <summary>What to show: the product and how many of it, or the plain reason when there is
    /// no product behind it. The product as the screen names it; DriverName stays English.</summary>
    public string Label => DriverTypeId <= 0
        ? Kind
        : Units > 1 ? $"{PrintLabel.Name(DriverTypeId, DriverName, Print)} ×{Units:N0}"
                    : PrintLabel.Name(DriverTypeId, DriverName, Print);

    /// <summary>When what is being made is itself a blueprint (a T2 print invented): a copy.</summary>
    public PrintKind Print { get; init; }
}

/// <summary>
/// What a haul plan worked from, by station and item: the station's own need, what it could spare
/// beyond that, and what it still can once the plan's hauls have taken their share.
/// </summary>
public sealed record HaulPlanFacts(
    IReadOnlyDictionary<(long Station, int TypeId), long> Need,
    IReadOnlyDictionary<(long Station, int TypeId), long> Spare,
    IReadOnlyDictionary<(long Station, int TypeId), long> SpareLeft)
{
    public static readonly HaulPlanFacts None = new(
        new Dictionary<(long, int), long>(), new Dictionary<(long, int), long>(), new Dictionary<(long, int), long>());
}

/// <summary>
/// What sort of demand a <see cref="NeedDriver"/> is.
///
/// <para>⚠️ The key drivers are merged on, not the words shown. Those come from
/// <see cref="NeedDriver.Kind"/>, and two kinds that happen to read alike in some language must
/// still be counted apart.</para>
/// </summary>
public enum NeedDriverKind { Build, BlueprintFor, Invention, CopiesForInvention, StationLevel, KeptForCopying }

/// <summary>Work that wants an original of some blueprint: where, how urgently, and to make what.</summary>
public readonly record struct WantedPrint(long Site, int Priority, int ProductTypeId, long Units);

/// <summary>A free original outside the park, and the site it should go to.</summary>
public sealed record SpareOriginalMove(long From, long To, int TypeId, int Priority, int ProductTypeId, long Units);

public sealed record StationNeed(
    long   StationId,
    string StationName,
    int    TypeId,
    string TypeName,
    long   OnHand,
    long   OrderJobs,
    long   Jobs,
    long   InventoryLevels,
    long   StationLevels,
    double UnitPrice  = 0,
    double UnitVolume = 0,
    IReadOnlyList<NeedDriver>? Drivers = null,

    /// <param name="InBuild">Units already coming out of a running job that delivers HERE.</param>
    long   InBuild = 0,

    /// <param name="Print">A blueprint's kind: see <see cref="PrintLabel"/>.</param>
    PrintKind Print = PrintKind.None)
{
    /// <summary>What is asking for this, largest first. Empty when nothing itemised it.</summary>
    public IReadOnlyList<NeedDriver> Why => Drivers ?? [];

    public long Total     => OrderJobs + Jobs + InventoryLevels + StationLevels;

    /// <summary>
    /// ⚠️ Against what is HERE, and deliberately not against what is being built.
    ///
    /// <para>Station Needs answers "what does this station hold against what it wants", and a job
    /// three days from delivering does not fill a hangar today.</para>
    /// </summary>
    public long Shortfall => Math.Max(0, Total - OnHand);

    /// <summary>
    /// ⚠️ The same gap with production counted, which is the question the Item Needs tab asks.
    ///
    /// <para>Titanium Carbide sat 16 million below its target with 19 million already in the
    /// reactors: short by the station's reckoning, and not actually short at all. Reading the one
    /// number as the other is how a satisfied item looks like a crisis — and why no job was raised
    /// for it, correctly.</para>
    /// </summary>
    public long ShortAfterBuild => Math.Max(0, Total - OnHand - InBuild);

    /// <summary>What closing the gap costs, and what it takes to carry. Priced and sized on the
    /// shortfall rather than the total, since the total is mostly stock already sitting there.</summary>
    public double ShortfallValue  => Shortfall * UnitPrice;
    public double ShortfallVolume => Shortfall * UnitVolume;
}

/// <summary>
/// Moving material to where it is needed.
///
/// <para>The other generators end at "this job cannot start, its inputs are elsewhere". That is a
/// diagnosis, not work. This turns it into the trip that fixes it.</para>
///
/// <para><b>One task per pair of stations.</b> A hauler flying from Jita to a staging system carries
/// everything that system needs from Jita, so the task lists items rather than being one task each —
/// twenty rows for one round trip would be twenty times the reading for the same flying. Volume
/// is deliberately ignored: how many trips it takes is the hauler's problem, and splitting by
/// capacity would guess at ships and rigs the tool knows nothing about.</para>
///
/// <para><b>A task is worth its best cargo.</b> If any part of a run unblocks a job, the whole
/// run carries that urgency even when the rest is routine restocking. The trip happens once.</para>
///
/// <para>Sources are ranked by distance — same system first, then gates — and a station is never
/// drawn below what it needs itself, so filling one structure cannot empty another.</para>
/// </summary>
public class LogisticsGenerator(
    IDbContextFactory<AppDbContext> dbFactory,
    IndustryBlueprintService        blueprints,
    IndustryAssignmentService       assignment,
    IndustryDemandService           demands,
    InventionService                invention,
    JumpDistanceService             jumps,
    ProductionCalculatorService     production,
    WorklistSettings                settings,
    AppErrorLogger                  errorLogger) : IWorklistGenerator
{
    public string Id          => "logistics";
    public string DisplayName => WorklistText.SourceLogistics;

    /// <summary>
    /// What the last plan worked from: each station's own need, and what each station could spare
    /// before the plan's hauls and after them. Null until a plan has run.
    ///
    /// <para>⚠️ For the Bottlenecks Hauling analysis, which has to agree with this plan about what
    /// can move. Reckoned on its own from the asset table it counted every unit in a hangar as a
    /// pickup, so it reported trips this plan will never raise — components the station holding
    /// them needs four times over — while the one trip holding up 132 jobs, already raised, was
    /// left off the card altogether.</para>
    /// </summary>
    public HaulPlanFacts? LastFacts { get; private set; }

    /// <param name="Priority">Inherited from whatever asked for it. A haul feeding an urgent
    /// order has to outrank one feeding a routine top-up, and the reason alone cannot say that:
    /// both are Unblocking.</param>
    /// <param name="Level">The part of Qty that is a station level rather than job demand. The
    /// deadbands apply to that part alone: a level may sit ten percent light without anyone
    /// minding, but a job needs every unit it consumes.</param>
    /// <param name="OrderJobs">Of Qty, materials for builds a customer order waits on.</param>
    /// <param name="Jobs">Of Qty, materials for builds nothing waits on.</param>
    /// <param name="RuleJobs">Of Qty, the share of job demand tracing to a stock target.</param>
    private sealed record Want(long Qty, HaulReason Reason, int Priority, long Level,
                               long OrderJobs = 0, long Jobs = 0, long RuleJobs = 0);

    /// <summary>
    /// Registers what a station wants and why. A named delegate rather than an Action of nine
    /// arguments, so the attribution can be passed by name at the call sites that care and
    /// left out entirely by the ones that do not.
    /// </summary>
    private delegate void NeedFn(long station, int typeId, long qty, HaulReason why,
                                 int priority = 0, long level = 0,
                                 long orderJobs = 0, long jobs = 0, long ruleJobs = 0,
                                 int driverTypeId = 0, long driverUnits = 0,
                                 NeedDriverKind? driverKind = null);

    public async Task<List<WorklistItem>> GenerateAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var parkId = await WorklistSettings.ResolveParkIdAsync(db, settings.IndustryParkId, ct);
        if (parkId <= 0) return [];

        // ⚠️ Not caught here. Caught, logged and answered with nothing, a failure took every haul
        // off the list without a word on screen — a duplicated container in a hold emptied it for
        // hours while the four sections beside it said why. WorklistService logs a generator that
        // throws and names it at the top of the list, as it does for the rest.
        return await BuildAsync(db, parkId, ct);
    }

    private async Task<List<WorklistItem>> BuildAsync(
        AppDbContext db, int parkId, CancellationToken ct)
    {
        var (want, stock, drivers, ctx, spareOriginals) = await GatherAsync(db, parkId, ct);
        if (ctx is null) return [];

        var systems = await SystemsAsync(db, ct);
        var places  = await PlaceNamesAsync(db, ct);

        // ── The legs ticked off since the asset poll ─────────────────────────────
        //
        // ⚠️ Planned as not yet flown, then taken off the plan. Planned from the stock as it now
        // stands instead — part on a shelf, part in a hold, part delivered — the allocation came
        // out differently and the loop's stops reshuffled under a pilot who had done exactly what
        // it asked. See HaulLag.Basis. Rewound, a refresh gives the plan it gave before, less what
        // has been done, until an asset poll brings in new facts.
        var ships = (await db.CharacterStatuses.AsNoTracking()
                .Select(s => new { s.CharacterId, s.ShipItemId, s.ShipTypeId, s.SolarSystemId })
                .ToListAsync(ct))
            .ToDictionary(s => s.CharacterId);
        var basis = await HaulLag.BasisAsync(db, ships.ToDictionary(kv => kv.Key, kv => kv.Value.ShipItemId), ct,
            replanned: m => m.FromHold || systems.GetValueOrDefault(m.FromId) == systems.GetValueOrDefault(m.ToId));
        foreach (var (site, typeId, units) in basis.Rewind)
            stock[(site, typeId)] = Math.Max(0, stock.GetValueOrDefault((site, typeId)) + units);

        // What a lane pilot's hauler holds with no tick saying where — loaded without one, or
        // there before: stock in their hold, which the plan sends wherever it is wanted in the
        // system they are in before anything is fetched from a shelf. Only the lane's pilots, and
        // only in a hauler: the ammunition in a combat ship's hold is not freight.
        var lanePilots = settings.HaulLaneFor(HaulLane.InSystem).CharacterIds.ToHashSet();
        var hullIds    = ships.Values.Select(s => s.ShipTypeId ?? 0).Where(t => t > 0).Distinct().ToList();
        var hullGroup  = await db.SdeTypes.AsNoTracking().Where(t => hullIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.GroupId, ct);
        var loose = basis.Loose
            .Where(l => lanePilots.Contains(l.PilotId)
                        && ships.GetValueOrDefault(l.PilotId) is { SolarSystemId: > 0, ShipTypeId: int hull }
                        && HaulHulls.Groups.Contains(hullGroup.GetValueOrDefault(hull)))
            .ToList();
        foreach (var (pilot, typeId, units) in loose)
        {
            var hold = HaulLoopPlanner.HoldOf(pilot);
            stock[(hold, typeId)] = stock.GetValueOrDefault((hold, typeId)) + units;
            systems[hold] = ships[pilot].SolarSystemId!.Value;
        }

        // A courier's cargo counts as in its destination's system, for the allocation's distances.
        foreach (var site in stock.Keys.Select(k => k.Station).Where(IsInTransit).Distinct().ToList())
            systems[site] = systems.GetValueOrDefault(ArrivesAt(site));

        // In a hangar here, but another owner's until a Transfer task is done: not to be picked up.
        var toHandOver = await TransferGenerator.ToHandOverAsync(db, assignment, settings, ct);

        var moves = new List<Move>(await RefiningMovesAsync(db, ctx, parkId, stock, toHandOver, ct));
        moves.AddRange(await AllocateAsync(want, stock, toHandOver, systems, ct));
        moves.AddRange(spareOriginals.Select(m => new Move(m.From, m.To, m.TypeId, 1, HaulReason.Unblocking, m.Priority)));
        moves.AddRange(SurplusMoves(await SurplusHomesAsync(db, ct), want, stock, toHandOver));

        // Covered by a courier still on its way: nothing to fly until it lands — a want at its
        // destination is met then, and one further on is a leg from there, planned once it has.
        moves.RemoveAll(m => IsInTransit(m.From));

        // A hold's cargo nobody wants still takes up room in it: the loop is planned in what is left.
        var unplanned = new Dictionary<long, double>();
        if (loose.Count > 0)
        {
            var (_, looseVol) = await PriceAndVolumeAsync(db, loose.Select(l => l.TypeId).Distinct().ToList(), ct);
            foreach (var (pilot, typeId, units) in loose)
            {
                var sent = moves.Where(m => m.From == HaulLoopPlanner.HoldOf(pilot) && m.TypeId == typeId).Sum(m => m.Qty);
                unplanned[pilot] = unplanned.GetValueOrDefault(pilot) + Math.Max(0, units - sent) * looseVol.GetValueOrDefault(typeId);
            }
        }

        // Done since the poll: off the plan. Aboard: out of the pilot's hold, to where it is going.
        moves = TakeOff(moves, basis.Hauled);
        foreach (var a in basis.Aboard)
        {
            var hold = HaulLoopPlanner.HoldOf(a.PilotId);
            if (!systems.ContainsKey(hold)) systems[hold] = systems.GetValueOrDefault(a.To);
            moves.Add(new Move(hold, a.To, a.TypeId, a.Units, HaulReason.Unblocking,
                               want.GetValueOrDefault((a.To, a.TypeId))?.Priority ?? 0));
        }

        // Each hold named for its pilot.
        var holders = moves.Where(m => m.From < 0).Select(m => -m.From).Distinct().ToList();
        if (holders.Count > 0)
        {
            var pilots = await db.Characters.AsNoTracking()
                .Where(c => holders.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Name, ct);
            foreach (var id in holders)
                places[HaulLoopPlanner.HoldOf(id)] = string.Format(WorklistText.HaulInHold, pilots.GetValueOrDefault(id, id.ToString()));
        }

        // Named from the moves themselves, not from the demand that produced most of them.
        // Surplus exists precisely where nothing is wanted, so its types are never in `want` —
        // and a run mixing restocking with surplus takes the restock label while listing the
        // surplus items as bare type ids.
        var names = await NamesAsync(db, moves.Select(m => m.TypeId).Distinct().ToList(), ct);

        // ⚠️ Drivers travel with the moves now. They are what the row's own tooltip means by
        // "Jobs are waiting on this" — the builds that asked for the material — and without them
        // the expansion could only list stopped worklist ROWS, which is a narrower set: a planned
        // build that has not become a row of its own asked for the haul and then did not appear
        // in the panel explaining it.
        var driverNames = await NamesAsync(db,
            drivers.Values.SelectMany(l => l).Select(d => d.DriverTypeId).Where(t => t > 0)
                   .Distinct().ToList(), ct);

        // Everything each build wants at its station, by item — its materials and its print — so
        // a trip can say what a build it is for would still lack once the cargo is down.
        var buildNeeds = drivers
            .SelectMany(kv => kv.Value.Where(d => d.DriverTypeId > 0)
                                      .Select(d => (kv.Key.Station, kv.Key.TypeId, d.DriverTypeId, d.Qty)))
            .GroupBy(x => (x.Station, x.DriverTypeId))
            .ToDictionary(g => g.Key, g => g.GroupBy(x => x.TypeId).ToDictionary(t => t.Key, t => t.Sum(x => x.Qty)));
        var needTypes = buildNeeds.Values.SelectMany(n => n.Keys).Distinct().ToList();
        var needNames = await NamesAsync(db, needTypes, ct);
        var (_, needVolumes) = await PriceAndVolumeAsync(db, needTypes, ct);

        // Whether a blueprint the plan moves is a copy or an original, for its picture and name.
        //
        // ⚠️ The plan moves a TYPE: stock is counted by type at a station, originals and copies
        // alike. What is wanted at the far end says which: copies for invention, and a print a
        // build consumes (a copy bought by the run) are copies; a print a build runs on is an
        // original where one is owned. Anything else — stock going home — is what stands free at
        // the source. Reaction formulas are not labelled: they are always originals.
        var printFacts = await PrintFactsAsync(ctx, ct);
        PrintKind PrintAt(long to, int typeId, long from) => printFacts.At(drivers, to, typeId, from);

        // ⚠️ Against what this build wants, not everything the station does. Measured against the
        // station, its levels and every other job included, a site holding 141M Isogen against a
        // want of 154M told each of twenty-odd builds it lacked 13M Isogen, while any one of them
        // fitted. What the queue comes to in total is not what stops a job: see
        // IndustryJobGenerator. Other trips bound for the same station are not counted: they are
        // what the reader still has to fly.
        List<WorklistLine> MissingAfter(int driver, IEnumerable<long> stations,
                                        IReadOnlyDictionary<(long Station, int TypeId), long> dropped) =>
            [.. stations.Distinct()
                .SelectMany(st => buildNeeds.GetValueOrDefault((st, driver))?.Select(n => (st, n.Key, n.Value)) ?? [])
                .Select(x => (x.st, x.Key, Short: x.Value
                                                  - stock.GetValueOrDefault((x.st, x.Key))
                                                  - dropped.GetValueOrDefault((x.st, x.Key))))
                .Where(x => x.Short > 0)
                .GroupBy(x => x.Key)
                .Select(g => new WorklistLine(g.Key,
                                 needNames.GetValueOrDefault(g.Key, string.Format(WorklistText.TypeWithId, g.Key)),
                                 g.Sum(x => x.Short))
                             { Volume = g.Sum(x => x.Short) * needVolumes.GetValueOrDefault(g.Key),
                               Print  = PrintAt(g.First().st, g.Key, 0) })
                .OrderByDescending(l => l.Volume)
                .ThenBy(l => l.TypeName)];

        // ⚠️ Whether a build wanting this much lacks it before the cargo lands. A build is waiting on
        // a trip only for something it is short of: a Heavy Water run taking surplus to the fuel
        // block yard listed every fuel block build there, though the yard held all the Heavy Water
        // they wanted and their jobs were Ready.
        bool ShortBefore(long station, int typeId, long wanted) =>
            wanted > stock.GetValueOrDefault((station, typeId));

        // ⚠️ Capital hulls apart from all of it: nobody loads one, so no ship, contract, staging
        // station or loop can take one. Each is its own task for a pilot to fly, and only to
        // somewhere it can dock, which surplus going home had no reason to know.
        var docking = await CapitalDocking.LoadAsync(db, ct);
        var hullMoves = moves.Where(m => docking.IsHull(m.TypeId) && m.From != m.To && m.Qty > 0
                                         && docking.CanDock(m.TypeId, m.To)).ToList();
        moves.RemoveAll(m => docking.IsHull(m.TypeId));
        var hullTrips = (await TripsAsync(db, hullMoves.Select(m => (m.From, m.To)), systems, ct))
            .ToDictionary(kv => kv.Key, kv => kv.Value with
            {
                Method = HaulMethod.Fly, PilotId = 0, PilotName = "", Pilots = 0,
                ShipTypeId = 0, ShipName = "", Capacity = 0, ContractM3 = 0,
            });

        // Which kind of trip each pair of stations is, and how its lane is set to make it.
        IEnumerable<(long, long)> Pairs() => moves.Where(m => m.From != m.To && m.Qty > 0).Select(m => (m.From, m.To));
        var trips = await TripsAsync(db, Pairs(), systems, ct);

        // Trips between systems that stop short, at a staging or drop-off station, and the trips
        // they then are.
        var routed = Reroute(moves, trips, systems);
        if (!ReferenceEquals(routed, moves))
        {
            moves = routed;
            trips = await TripsAsync(db, Pairs(), systems, ct);
        }

        // Moves inside one system become that system's loop, planned as one errand; the rest stay
        // one task per pair of stations.
        bool InSystem(Move m) => trips.TryGetValue((m.From, m.To), out var t) && t.Lane == HaulLane.InSystem;
        var local = moves.Where(m => m.From != m.To && m.Qty > 0 && InSystem(m)).ToList();
        var loops = await LoopsAsync(db, local, trips, systems, names, places, drivers, driverNames, unplanned, MissingAfter, ShortBefore, PrintAt, ct);

        // A service's trip is sized by the contract, and that by its volume.
        var between = moves.Where(m => !InSystem(m)).ToList();
        var (_, tripVolumes) = await PriceAndVolumeAsync(db, between.Select(m => m.TypeId).Distinct().ToList(), ct);
        var flown = hullMoves
            .GroupBy(m => m.TypeId)
            .SelectMany(g => Tasks([.. g], names, places, drivers, driverNames, hullTrips, [], MissingAfter, ShortBefore, PrintAt)
                .Select(t => t with
                {
                    Key    = $"{t.Key}:hull{g.Key}",
                    Title  = string.Format(WorklistText.HaulTitleFlyHull,
                                           SdeNames.Type(g.Key, t.TypeName), t.Lines.Sum(l => l.Quantity)),
                    Detail = Sentences.Join(t.MarkedDetail, WorklistText.HaulHullFlyDetail),
                }));

        return [.. Tasks(between, names, places, drivers, driverNames, trips, tripVolumes, MissingAfter, ShortBefore, PrintAt), .. loops, .. flown];
    }

    /// <summary>
    /// Trips between systems that do not go all the way to the station that wants the cargo.
    ///
    /// <para><b>Long distance</b>, with a station set to deliver to: every source's cargo goes
    /// there, as one trip — a hub's purchases brought in to one staging station by a service or a
    /// jump freighter, rather than one trip per structure that asked. Not when the cargo is for
    /// that station anyway, or already sits in its system.</para>
    ///
    /// <para><b>Nearby</b>, into a system with a drop-off station: when one source would call at
    /// more than one of the system's stations, it all goes to the drop-off instead — bridged or
    /// jumped to the fortress, and handed out from there by the in-system loop. A source with one
    /// station to go to there still goes straight to it; a system with no drop-off always does.</para>
    ///
    /// <para>Once the cargo lands, it is stock at the staging or drop-off station like any other,
    /// and the next refresh plans the rest of its way from there. Until then the trip carries
    /// where each line is bound (<see cref="Move.Bound"/>), for the jobs waiting on it.</para>
    /// </summary>
    private List<Move> Reroute(List<Move> moves, Dictionary<(long From, long To), Trip> trips, Dictionary<long, int> systems)
    {
        var deliverTo = settings.HaulDeliverTo;
        var drops     = settings.HaulDropStations;
        if (deliverTo <= 0 && drops.Count == 0) return moves;

        HaulLane? Lane(Move m) => trips.TryGetValue((m.From, m.To), out var t) ? t.Lane : null;
        int System(long id) => systems.GetValueOrDefault(id);

        // How many of a system's stations each source's nearby trips would call at.
        var calls = moves
            .Where(m => m.Qty > 0 && m.From != m.To && Lane(m) == HaulLane.Nearby)
            .GroupBy(m => (m.From, System: System(m.To)))
            .ToDictionary(g => g.Key, g => g.Select(m => m.To).Distinct().Count());

        var changed = false;
        var routed  = moves.Select(m =>
        {
            if (m.Qty <= 0 || m.From == m.To) return m;

            if (Lane(m) == HaulLane.LongDistance && deliverTo > 0 && m.To != deliverTo
                && (System(deliverTo) == 0 || System(m.From) != System(deliverTo)))
            {
                changed = true;
                return m with { To = deliverTo, Bound = m.To };
            }

            if (Lane(m) == HaulLane.Nearby
                && drops.TryGetValue(System(m.To), out var drop) && drop != m.From && m.To != drop
                && calls.GetValueOrDefault((m.From, System(m.To))) > 1)
            {
                changed = true;
                return m with { To = drop, Bound = m.To };
            }
            return m;
        }).ToList();

        return changed ? routed : moves;
    }

    /// <summary>
    /// The plan less the legs already hauled: each taken off the move it was part of — the same
    /// two places and item — and what is left of it off any other move of that item to the same
    /// place, the plan having found it a different source since. Never below nothing.
    /// </summary>
    private static List<Move> TakeOff(List<Move> moves, IReadOnlyList<HaulLag.Leg> hauled)
    {
        if (hauled.Count == 0) return moves;
        var left = moves.Select(m => m.Qty).ToArray();
        foreach (var leg in hauled)
        {
            var units = leg.Units;
            foreach (var exact in new[] { true, false })
                for (var i = 0; i < moves.Count && units > 0; i++)
                {
                    var m = moves[i];
                    if (m.To != leg.To || m.TypeId != leg.TypeId || left[i] <= 0) continue;
                    if (exact != (m.From == leg.From)) continue;
                    var take = Math.Min(units, left[i]);
                    left[i] -= take;
                    units   -= take;
                }
        }
        return [.. moves.Select((m, i) => m with { Qty = left[i] }).Where(m => m.Qty > 0)];
    }

    /// <summary>
    /// Every move inside one system as a loop: the stops in the order to fly them, with what comes
    /// off and goes on at each. See <see cref="HaulLoopPlanner"/> for how the order is chosen.
    ///
    /// <para><b>One loop per pilot on hand.</b> When two or more of the lane's pilots are online
    /// and in the system, the work is shared between them, each planned from their own dock in
    /// their own ship — two freighters each flying half the stops, rather than one flying all of
    /// them while the other waits. With one or none there, it is one loop for whoever is (or the
    /// lane's first pilot), from where they are docked if that is in the system.</para>
    ///
    /// <para><b>Facing.</b> A structure with no facing recorded is taken to face its closest
    /// stargate, which is how most structures beside a gate are anchored; a recorded facing wins.</para>
    /// </summary>
    private async Task<List<WorklistItem>> LoopsAsync(
        AppDbContext db, List<Move> moves, Dictionary<(long From, long To), Trip> trips,
        Dictionary<long, int> systems, Dictionary<int, string> names, Dictionary<long, string> places,
        Dictionary<(long Station, int TypeId), List<NeedDriver>> drivers, Dictionary<int, string> driverNames,
        IReadOnlyDictionary<long, double> unplannedM3,
        Func<int, IEnumerable<long>, IReadOnlyDictionary<(long Station, int TypeId), long>, List<WorklistLine>> missingAfter,
        Func<long, int, long, bool> shortBefore, Func<long, int, long, PrintKind> printAt, CancellationToken ct)
    {
        var items = new List<WorklistItem>();
        if (moves.Count == 0) return items;

        var (prices, volumes) = await PriceAndVolumeAsync(db, moves.Select(m => m.TypeId).Distinct().ToList(), ct);

        // The lane's pilots: who they are, whether they are on and where, and what they fly.
        //
        // ⚠️ ONLY the pilots listed for the lane in Config → Hauling. A character who happens to be
        // online in the system and sitting in a freighter is not flying this loop unless the user
        // said so; every pilot below is drawn from this list.
        var lane   = settings.HaulLaneFor(HaulLane.InSystem);
        var ids    = lane.CharacterIds.ToList();
        var known  = await db.Characters.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var status = (await db.CharacterStatuses.AsNoTracking()
                .Where(x => ids.Contains(x.CharacterId))
                .Select(x => new { x.CharacterId, x.Online, x.SolarSystemId, x.StationId, x.StructureId, x.ShipTypeId, x.ShipItemId,
                                   x.UndockedFromId, x.UndockedSystemId })
                .ToListAsync(ct))
            .ToDictionary(x => x.CharacterId);

        var hullIds = status.Values.Where(x => x.ShipTypeId != null).Select(x => x.ShipTypeId!.Value)
            .Append(lane.ShipTypeId).Where(t => t > 0).Distinct().ToList();
        var hulls   = await db.SdeTypes.AsNoTracking()
            .Where(t => hullIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => (t.Name, t.Capacity), ct);
        var hullGroups = await db.SdeTypes.AsNoTracking()
            .Where(t => hullIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.GroupId, ct);
        var aligns  = await AlignSecondsAsync(db, hullIds, ct);

        // ⚠️ Where the pilots are, as well as where the cargo is: a loop starting from a structure
        // with nothing left to move there — the stop just ticked off — still turns round to leave
        // it. Without its position the first leg went free of any turn, and the loop another way.
        var (positions, facing) = await GeometryAsync(db,
            moves.SelectMany(m => new[] { m.From, m.To })
                 .Concat(status.Values.SelectMany(s => new[] { s.StructureId ?? s.StationId ?? 0, s.UndockedFromId ?? 0 }))
                 .Where(id => id > 0).Distinct().ToList(), ct);

        // ⚠️ Sitting in something that hauls. A pilot docked in a shuttle or a combat ship is on
        // and in the system but is not flying this loop, and a share of it planned in a 10 m³
        // hold is work nobody will do. Only when the lane plans in the pilot's current ship — a
        // hull chosen for the lane is what they would fly, whatever they are in now.
        bool InHauler(long id) =>
            !lane.UsesCurrentShip
            || status.GetValueOrDefault(id)?.ShipTypeId is int hull
               && HaulHulls.Groups.Contains(hullGroups.GetValueOrDefault(hull));

        // Each pilot's hold, once: their ship as it is fitted and as they fly it.
        var holds = new Dictionary<long, double>();
        foreach (var id in ids.Where(known.ContainsKey))
        {
            var st   = status.GetValueOrDefault(id);
            var hull = lane.UsesCurrentShip ? st?.ShipTypeId ?? 0 : lane.ShipTypeId;
            var bare = hull > 0 && hulls.TryGetValue(hull, out var hb) ? hb.Capacity : 0;
            holds[id] = lane.CargoM3 > 0 ? lane.CargoM3
                      : await HaulHold.FittedAsync(dbFactory, id, hull, lane.UsesCurrentShip ? st?.ShipItemId : null, ct) ?? bare;
        }

        // ⚠️ Where the loop starts: docked here, or — in space — off the undock of the structure
        // last left, if that is in this system. In space used to mean "anywhere": the first leg
        // was charged no turn, so a pilot who undocked from the stop just ticked off was sent on
        // by a different road from the one the plan had them on.
        LoopPilot Pilot(long id, int sys)
        {
            var st    = status.GetValueOrDefault(id);
            var dock  = st?.StructureId ?? st?.StationId;
            var hull  = lane.UsesCurrentShip ? st?.ShipTypeId ?? 0 : lane.ShipTypeId;
            var (shipName, bare) = hull > 0 && hulls.TryGetValue(hull, out var h) ? h : ("", 0d);
            var (start, docked) =
                dock is { } d && st?.SolarSystemId == sys                                       ? (d, true)
                : dock is null && st?.SolarSystemId == sys && st.UndockedSystemId == sys
                  && st.UndockedFromId is { } left                                              ? (left, false)
                :                                                                                 ((long?)null, true);
            return new LoopPilot(
                id, known.GetValueOrDefault(id, ""), start, docked,
                hull, shipName,
                holds.TryGetValue(id, out var hold) ? hold : lane.CargoM3 > 0 ? lane.CargoM3 : bare,
                aligns.GetValueOrDefault(hull, DefaultAlignSeconds),
                unplannedM3.GetValueOrDefault(id));
        }

        string Place(long id) => places.GetValueOrDefault(id, string.Format(WorklistText.LocationWithId, id));
        string Name(int typeId) => names.GetValueOrDefault(typeId, string.Format(WorklistText.TypeWithId, typeId));

        // ── Each leg stays with the pilot it was given ──────────────────────────
        //
        // ⚠️ A leg — everything from one structure to another — is pinned to its pilot until its
        // cargo stops appearing, which is the loop being done for that leg: no "loop finished" has
        // to be detected, and a loop left half flown keeps its other half with the same pilot. A
        // pilot two stops in used to find, after a refresh, the rest of their loop reshuffled with
        // the other pilot's — the split had been made afresh from where everyone then was.
        //
        // New legs (fresh job output) are placed on whoever finishes soonest with them, alongside
        // what each already has. A leg whose pilot is no longer on hand — offline, out of the
        // system, out of a hauler — goes to one who is. ⚠️ A hauled leg lingers until the asset
        // list sees it moved, up to an hour; until then it stays in its pilot's loop.
        var pins    = settings.LoopShares;
        var newPins = new Dictionary<string, long>();

        foreach (var sys in moves.GroupBy(m => systems.GetValueOrDefault(m.From)).OrderBy(g => g.Key))
        {
            var trip = trips[(sys.First().From, sys.First().To)];

            // On, in this system and in a hauler, in the lane's order. Two or more share the work;
            // otherwise the one who is here flies it, or failing that the lane's first pilot.
            var here = ids.Where(id => known.ContainsKey(id)
                                       && status.GetValueOrDefault(id) is { Online: true } s
                                       && s.SolarSystemId == sys.Key
                                       && InHauler(id)).ToList();
            var crew = here.Count > 0                ? here.Select(id => Pilot(id, sys.Key)).ToList()
                     : trip.PilotId > 0              ? [Pilot(trip.PilotId, sys.Key)]
                     :                                 [new LoopPilot(0, "", null, true, 0, "", 0, DefaultAlignSeconds, 0)];

            // A pilot with cargo aboard for this system flies it, whether or not they would
            // otherwise be on hand: it is in their hold and nobody else can put it down.
            foreach (var holder in sys.Where(m => m.From < 0).Select(m => -m.From).Distinct())
                if (known.ContainsKey(holder) && crew.All(c => c.Id != holder))
                {
                    crew.RemoveAll(c => c.Id == 0);
                    crew.Add(Pilot(holder, sys.Key));
                }

            var cargo = sys
                .GroupBy(m => (m.From, m.To, m.TypeId))
                .Select(g => new HaulLoopPlanner.Cargo(g.Key.From, g.Key.To, g.Key.TypeId, g.Sum(m => m.Qty),
                                                       volumes.GetValueOrDefault(g.Key.TypeId), g.Max(m => m.Priority)))
                .ToList();

            var pinned = cargo.Select(c => (c.From, c.To)).Distinct()
                .Where(k => pins.ContainsKey($"{sys.Key}:{k.From}:{k.To}"))
                .ToDictionary(k => k, k => pins[$"{sys.Key}:{k.From}:{k.To}"]);

            // Cargo aboard goes with the pilot whose hold it is in, always.
            foreach (var (from, to) in cargo.Where(c => c.Aboard).Select(c => (c.From, c.To)).Distinct())
                pinned[(from, to)] = -from;

            var shares = Share(cargo, crew, positions, facing, pinned);

            for (var p = 0; p < crew.Count; p++)
                if (crew[p].Id > 0)
                    foreach (var (from, to) in shares[p].Select(c => (c.From, c.To)).Distinct())
                        newPins[$"{sys.Key}:{from}:{to}"] = crew[p].Id;

            for (var p = 0; p < crew.Count; p++)
            {
                var mine = shares[p];
                if (mine.Count == 0) continue;
                var pilot = crew[p];

                var plan  = HaulLoopPlanner.Make(mine, positions, facing, pilot.Start, pilot.Room, pilot.Align, pilot.Docked);
                var pairs = mine.Select(c => (c.From, c.To)).ToHashSet();
                var moved = sys.Where(m => pairs.Contains((m.From, m.To))).ToList();

                var stops = plan.Stops.Select(st => new WorklistHaulStop(
                        st.StationId, Place(st.StationId), st.TurnBefore,
                        st.DropOff.Select(c => new WorklistStopLine(c.TypeId, Name(c.TypeId), c.Quantity,
                                                                    c.Quantity * c.UnitM3, c.From, Place(c.From))
                                               { Value = c.Quantity * prices.GetValueOrDefault(c.TypeId),
                                                 Print = printAt(c.To, c.TypeId, c.From) }).ToList(),
                        st.PickUp.Select(c => new WorklistStopLine(c.TypeId, Name(c.TypeId), c.Quantity,
                                                                   c.Quantity * c.UnitM3, c.To, Place(c.To))
                                              { Value = c.Quantity * prices.GetValueOrDefault(c.TypeId),
                                                Print = printAt(c.To, c.TypeId, c.From) }).ToList()))
                    .ToList();

                var manifest = moved.GroupBy(m => m.TypeId)
                    .Select(g => (TypeId: g.Key, Qty: g.Sum(m => m.Qty), Print: printAt(g.First().To, g.Key, g.First().From)))
                    .OrderByDescending(x => x.Qty)
                    .ToList();

                // Asked for wherever the loop drops something, as a trip's are at its one destination.
                // Each with what it would still lack once the whole loop is down, fewest first.
                var loopDrop = moved.GroupBy(m => (m.To, m.TypeId))
                    .ToDictionary(g => (Station: g.Key.To, g.Key.TypeId), g => g.Sum(m => m.Qty));
                // Only builds short of something the loop drops: enough of it there already, and it
                // is not what the build waits on. Nothing left missing once the loop is done, and it
                // starts then.
                var wanters = moved
                    .SelectMany(m => drivers.GetValueOrDefault((m.To, m.TypeId), [])
                        .Where(d => shortBefore(m.To, m.TypeId, d.Qty))
                        .Select(d => (Station: m.To, Driver: d)))
                    .Where(x => x.Driver.DriverTypeId > 0)
                    .GroupBy(x => x.Driver.DriverTypeId)
                    .Select(g => (g, Missing: missingAfter(g.Key, g.Select(x => x.Station), loopDrop)))
                    .Select(x => new WorklistWaitingJob(
                        Key: "", Title: driverNames.GetValueOrDefault(x.g.Key, string.Format(WorklistText.TypeWithId, x.g.Key)),
                        TypeId: x.g.Key,
                        TypeName: driverNames.GetValueOrDefault(x.g.Key, string.Format(WorklistText.TypeWithId, x.g.Key)),
                        Unblocked: x.Missing.Count == 0, StillShortOf: [], WantsUnits: x.g.Sum(y => y.Driver.Qty),
                        ByLoop: true, Missing: x.Missing,
                        Print: printAt(0, x.g.Key, 0) == PrintKind.None ? PrintKind.None : PrintKind.Copy))
                    .OrderBy(w => w.MissingLines.Count)
                    .ThenByDescending(w => w.WantsUnits)
                    .ToList();

                var reason = moved.Min(m => m.Reason);
                var first  = stops.Count > 0 ? stops[0].StationId : moved[0].From;
                var later  = plan.Later.Sum(c => c.Quantity * c.UnitM3);

                items.Add(new WorklistItem
                {
                    // The system and the pilot: the same errand however its stops change, and a
                    // second pilot's half is an errand of its own, snoozed and aged on its own.
                    Key          = pilot.Id > 0 ? $"haulloop:{sys.Key}:{pilot.Id}" : $"haulloop:{sys.Key}",
                    Source       = Id,
                    Kind         = WorklistKind.Haul,
                    // ⚠️ One item: its name. "1 item(s)" hid 945 million Tritanium for 132 stopped jobs.
                    Title        = manifest.Count == 1 ? PrintLabel.Name(manifest[0].TypeId, Name(manifest[0].TypeId), manifest[0].Print)
                                                       : string.Format(WorklistText.HaulTitleItems, manifest.Count),
                    Detail       = Because(reason)
                                 + (later > 0 ? " " + string.Format(WorklistText.HaulLoopMore, stops.Count, later) : "")
                                 + (plan.TooBig.Count > 0 ? " " + string.Format(WorklistText.HaulLoopTooBig, plan.TooBig.Count) : ""),
                    Readiness    = WorklistReadiness.Ready,
                    LocationId   = first,
                    LocationName = Place(first),
                    Lines        = manifest.Select(c => new WorklistLine(c.TypeId, Name(c.TypeId), c.Qty) { Print = c.Print }).ToList(),
                    Print        = manifest[0].Print,
                    Stops        = stops,
                    LoopTurns    = plan.Turns,
                    LoopSystemId = sys.Key,
                    WaitingJobs  = wanters,
                    TypeId       = manifest[0].TypeId,
                    TypeName     = names.GetValueOrDefault(manifest[0].TypeId, ""),
                    CharacterId    = pilot.Id,
                    CharacterName  = pilot.Name,
                    Lane           = HaulLane.InSystem,
                    HaulJumps      = 0,
                    HaulMethod     = HaulMethod.Fly,
                    HaulShipTypeId = pilot.ShipTypeId,
                    HaulShipName   = pilot.ShipName,
                    HaulCapacity   = pilot.Capacity,
                    HaulPilots     = crew.Count,
                    Priority     = Math.Max(
                        moved.Max(m => m.Priority),
                        reason switch
                        {
                            HaulReason.Unblocking => WorklistPriority.HaulForWork,
                            HaulReason.Restock    => WorklistPriority.HaulRestock,
                            HaulReason.Refine     => WorklistPriority.HaulToRefine,
                            _                     => WorklistPriority.HaulSurplus,
                        }),
                });
            }
        }

        // Written only when something changed: a refresh that moves nothing writes nothing. Legs
        // no longer on the list fall out here, which is how a finished leg lets go of its pilot.
        //
        // A failed write is logged, not thrown: the pins are already in the preferences held in
        // memory, so this session keeps them, and losing a hauling plan over one is the wrong trade.
        if (!newPins.OrderBy(kv => kv.Key).SequenceEqual(pins.OrderBy(kv => kv.Key)))
        {
            try { await settings.SetLoopSharesAsync(newPins); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errorLogger.Log(nameof(LogisticsGenerator), "loop shares", ex); }
        }

        return items;
    }

    /// <summary>One pilot of an in-system loop: where they start, and the ship they fly it in.</summary>
    /// <param name="Docked">At <paramref name="Start"/>, rather than in space off its undock.</param>
    /// <param name="UnplannedM3">What their hold carries that no stop puts down.</param>
    private sealed record LoopPilot(
        long Id, string Name, long? Start, bool Docked, int ShipTypeId, string ShipName, double Capacity, double Align,
        double UnplannedM3)
    {
        /// <summary>The hold the loop is planned in: the ship's, less what is in it to stay.
        /// Zero — no hold known — plans without a limit.</summary>
        public double Room => Capacity > 0 ? Math.Max(1, Capacity - UnplannedM3) : 0;
    }

    /// <summary>
    /// Where each structure is, and the point its undock faces: the facing recorded in the
    /// Structure Browser, or else the closest stargate in its system.
    ///
    /// <para>⚠️ The closest gate is a default, not a measurement — "90% of the time" is the user's
    /// own figure for structures anchored beside a gate. NPC stations have no position on file and
    /// are charged no turn.</para>
    /// </summary>
    private static async Task<(Dictionary<long, (double X, double Y, double Z)> Positions,
                               Dictionary<long, (double X, double Y, double Z)> Facing)>
        GeometryAsync(AppDbContext db, List<long> stations, CancellationToken ct)
    {
        var built = await db.Structures.AsNoTracking()
            .Where(x => stations.Contains(x.StructureId))
            .Select(x => new { x.StructureId, x.SolarSystemId, x.X, x.Y, x.Z, x.FacesTowardId })
            .ToListAsync(ct);
        var positions = built.Where(x => x.X != 0 || x.Y != 0 || x.Z != 0)
            .ToDictionary(x => x.StructureId, x => (x.X, x.Y, x.Z));

        // A recorded facing names another structure or a stargate; either way a point to aim at.
        var aims  = built.Where(x => x.FacesTowardId != 0).Select(x => x.FacesTowardId).Distinct().ToList();
        var aimAt = (await db.Structures.AsNoTracking()
                .Where(x => aims.Contains(x.StructureId))
                .Select(x => new { Id = x.StructureId, x.X, x.Y, x.Z }).ToListAsync(ct))
            .Concat(await db.SdeCelestials.AsNoTracking()
                .Where(c => aims.Contains(c.ItemId))
                .Select(c => new { Id = c.ItemId, c.X, c.Y, c.Z }).ToListAsync(ct))
            .Where(x => x.X != 0 || x.Y != 0 || x.Z != 0)
            .GroupBy(x => x.Id)
            .ToDictionary(g => g.Key, g => (g.First().X, g.First().Y, g.First().Z));

        var sysIds = built.Select(x => x.SolarSystemId).Distinct().ToList();
        var gates  = await db.SdeCelestials.AsNoTracking()
            .Where(c => c.Kind == 2 && sysIds.Contains(c.SolarSystemId))
            .Select(c => new { c.SolarSystemId, c.X, c.Y, c.Z })
            .ToListAsync(ct);

        var facing = new Dictionary<long, (double X, double Y, double Z)>();
        foreach (var x in built)
        {
            if (x.FacesTowardId != 0 && aimAt.TryGetValue(x.FacesTowardId, out var aim)) { facing[x.StructureId] = aim; continue; }
            if (!positions.ContainsKey(x.StructureId)) continue;

            var closest = gates.Where(g => g.SolarSystemId == x.SolarSystemId)
                .OrderBy(g => (g.X - x.X) * (g.X - x.X) + (g.Y - x.Y) * (g.Y - x.Y) + (g.Z - x.Z) * (g.Z - x.Z))
                .FirstOrDefault();
            if (closest is not null) facing[x.StructureId] = (closest.X, closest.Y, closest.Z);
        }

        return (positions, facing);
    }

    /// <summary>
    /// Shares a system's cargo between the pilots on hand, by pair of structures — everything
    /// from one structure to another rides with the same pilot.
    ///
    /// <para>Aims to finish soonest: the longer of the loops as short as it can be, then the two
    /// together. Largest pairs are placed first on whoever would finish soonest with them, then
    /// single pairs are moved across while that helps. Every guess is priced by planning the loop
    /// for real, which at a dozen structures is cheap.</para>
    ///
    /// <para>⚠️ A pair in <paramref name="pinned"/> whose pilot is on hand stays theirs and is
    /// never moved: only new pairs, and those whose pilot has gone, are placed.</para>
    /// </summary>
    private static List<List<HaulLoopPlanner.Cargo>> Share(
        List<HaulLoopPlanner.Cargo> cargo, List<LoopPilot> crew,
        IReadOnlyDictionary<long, (double X, double Y, double Z)> positions,
        IReadOnlyDictionary<long, (double X, double Y, double Z)> facing,
        IReadOnlyDictionary<(long From, long To), long> pinned)
    {
        if (crew.Count <= 1) return [cargo];

        var pairs = cargo.GroupBy(c => (c.From, c.To))
            .Select(g => g.ToList())
            .OrderByDescending(g => g.Sum(c => c.Quantity * c.UnitM3))
            .ThenBy(g => g[0].From).ThenBy(g => g[0].To)
            .ToList();
        var owner = Enumerable.Repeat(-1, pairs.Count).ToArray();

        // Pinned pairs first, with the pilot they were given, where that pilot is still flying.
        var held = new bool[pairs.Count];
        for (var k = 0; k < pairs.Count; k++)
            if (pinned.TryGetValue((pairs[k][0].From, pairs[k][0].To), out var pilotId)
                && crew.FindIndex(c => c.Id == pilotId) is var at and >= 0)
            {
                owner[k] = at;
                held[k]  = true;
            }

        double Cost(int p)
        {
            var mine = pairs.Where((_, k) => owner[k] == p).SelectMany(x => x).ToList();
            if (mine.Count == 0) return 0;
            var pilot = crew[p];
            var plan  = HaulLoopPlanner.Make(mine, positions, facing, pilot.Start, pilot.Room, pilot.Align, pilot.Docked);
            // Cargo the stops could not reach is not free: a hold's worth is another sitting.
            var later = plan.Later.Sum(c => c.Quantity * c.UnitM3);
            return plan.Seconds + (pilot.Room > 0 ? later / pilot.Room * 300 : 0);
        }

        var costs = Enumerable.Range(0, crew.Count).Select(Cost).ToArray();
        for (var k = 0; k < pairs.Count; k++)
        {
            if (held[k]) continue;
            int best = 0; double bestEnd = double.PositiveInfinity;
            for (var p = 0; p < crew.Count; p++)
            {
                owner[k] = p;
                var end = Cost(p);
                if (end < bestEnd - 1e-9) { bestEnd = end; best = p; }
            }
            owner[k] = best;
            costs[best] = bestEnd;
        }

        // Single moves across while they shorten the longest loop, or the total at an equal longest.
        for (var pass = 0; pass < 3; pass++)
        {
            var improved = false;
            for (var k = 0; k < pairs.Count; k++)
            {
                if (held[k]) continue;
                var from = owner[k];
                for (var p = 0; p < crew.Count; p++)
                {
                    if (p == from) continue;
                    var before = (Max: costs.Max(), Sum: costs.Sum());
                    owner[k] = p;
                    var trial = (double[])costs.Clone();
                    trial[from] = Cost(from);
                    trial[p]    = Cost(p);
                    var after = (Max: trial.Max(), Sum: trial.Sum());
                    if (after.Max < before.Max - 1 || (Math.Abs(after.Max - before.Max) <= 1 && after.Sum < before.Sum - 1))
                    {
                        costs = trial; from = p; improved = true;
                    }
                    else owner[k] = from;
                }
            }
            if (!improved) break;
        }

        return [.. Enumerable.Range(0, crew.Count)
            .Select(p => pairs.Where((_, k) => owner[k] == p).SelectMany(x => x).ToList())];
    }

    /// <summary>An align time for a ship nobody named, or one the SDE cannot size: roughly an
    /// industrial's. Only ever compares orders against each other.</summary>
    private const double DefaultAlignSeconds = 10;

    /// <summary>
    /// How long each hull takes to align, unskilled: ln 4 × mass × inertia modifier ÷ 10⁶.
    ///
    /// <para>The same time is what a full turn costs the loop, which is why it matters here: a
    /// freighter aligns in tens of seconds and a T1 industrial in a few, so the same structures
    /// can come out in a different order for each.</para>
    /// </summary>
    private static async Task<Dictionary<int, double>> AlignSecondsAsync(
        AppDbContext db, List<int> hullIds, CancellationToken ct)
    {
        if (hullIds.Count == 0) return [];

        const int InertiaModifier = 70;
        var mass = await db.SdeTypes.AsNoTracking()
            .Where(t => hullIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Mass, ct);
        var agility = await db.SdeTypeDogmaAttributes.AsNoTracking()
            .Where(a => hullIds.Contains(a.TypeId) && a.AttributeId == InertiaModifier)
            .ToDictionaryAsync(a => a.TypeId, a => a.Value, ct);

        return hullIds
            .Where(id => mass.GetValueOrDefault(id) > 0 && agility.GetValueOrDefault(id) > 0)
            .ToDictionary(id => id, id => Math.Log(4) * mass[id] * agility[id] / 1_000_000);
    }

    /// <summary>
    /// How one pair of stations is travelled: its lane, the gates between them, and the lane's
    /// method, lead pilot and ship.
    /// </summary>
    /// <param name="ContractM3">For a service: the most one courier contract may hold.</param>
    private sealed record Trip(
        HaulLane Lane, int Jumps, HaulMethod Method,
        long PilotId, string PilotName, int Pilots,
        int ShipTypeId, string ShipName, double Capacity, double ContractM3);

    /// <summary>
    /// Sorts each pair of stations into its lane and stamps the lane's set-up on it.
    ///
    /// <para>Lanes are by gate jumps — jump bridges are not in the gate graph — so a hub a bridge
    /// brings close still reads by its gate distance. Anything without a known route, an
    /// unresolved structure or a wormhole, is long distance: a trip whose length nobody can say
    /// is not one to plan as a quick hop.</para>
    ///
    /// <para>⚠️ The current ship is the LEAD pilot's, read from the status the poller keeps: the
    /// trip is sized for what they are actually sitting in, which is what "use current hull" was
    /// asked to mean. Someone docked in a capsule sizes nothing, rather than a guess.</para>
    /// </summary>
    private async Task<Dictionary<(long From, long To), Trip>> TripsAsync(
        AppDbContext db, IEnumerable<(long From, long To)> pairs, Dictionary<long, int> systems,
        CancellationToken ct)
    {
        var near  = settings.HaulNearJumps;
        var lanes = new[] { HaulLane.InSystem, HaulLane.Nearby, HaulLane.LongDistance }
            .ToDictionary(l => l, settings.HaulLaneFor);

        // Who is set for each lane and still set up here, in the order given.
        var pilotIds = lanes.Values.SelectMany(l => l.CharacterIds).Distinct().ToList();
        var known    = await db.Characters.AsNoTracking()
            .Where(c => pilotIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var crew = lanes.ToDictionary(kv => kv.Key, kv => kv.Value.CharacterIds.Where(known.ContainsKey).ToList());

        var leads  = crew.Values.Where(c => c.Count > 0).Select(c => c[0]).Distinct().ToList();
        var aboard = await db.CharacterStatuses.AsNoTracking()
            .Where(x => leads.Contains(x.CharacterId) && x.ShipTypeId != null)
            .Select(x => new { x.CharacterId, x.ShipTypeId, x.ShipItemId })
            .ToListAsync(ct);
        var flying   = aboard.ToDictionary(x => x.CharacterId, x => x.ShipTypeId!.Value);
        var shipItem = aboard.ToDictionary(x => x.CharacterId, x => x.ShipItemId);

        var hullIds = lanes.Values.Select(l => l.ShipTypeId).Where(t => t > 0).Concat(flying.Values).Distinct().ToList();
        var hulls   = await db.SdeTypes.AsNoTracking()
            .Where(t => hullIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => (t.Name, t.Capacity), ct);

        // Each lane's hold, once: the lead pilot's ship as it is fitted and as they fly it.
        var laneHull = new Dictionary<HaulLane, (int Hull, string Name, double Hold)>();
        foreach (var (lane, set) in lanes)
        {
            var lead = crew[lane].Count > 0 ? crew[lane][0] : 0;
            var hull = !set.NeedsShip       ? 0
                     : !set.UsesCurrentShip ? set.ShipTypeId
                     : flying.GetValueOrDefault(lead);
            var (shipName, bare) = hull > 0 && hulls.TryGetValue(hull, out var h) ? h : ("", 0d);

            // A hold typed for the lane wins; then the fitted, skilled ship; the bare hull last.
            var hold = !set.NeedsShip      ? 0
                     : set.CargoM3 > 0     ? set.CargoM3
                     : await HaulHold.FittedAsync(dbFactory, lead, hull,
                           set.UsesCurrentShip ? shipItem.GetValueOrDefault(lead) : null, ct) ?? bare;
            laneHull[lane] = (hull, shipName, hold);
        }

        var distances = new Dictionary<int, Dictionary<int, int>>();
        var trips     = new Dictionary<(long From, long To), Trip>();

        foreach (var (from, to) in pairs.Distinct())
        {
            var a = systems.GetValueOrDefault(from);
            var b = systems.GetValueOrDefault(to);

            int gates;
            if (a != 0 && a == b)       gates = 0;
            else if (a == 0 || b == 0)  gates = -1;
            else
            {
                if (!distances.TryGetValue(b, out var d))
                    distances[b] = d = await jumps.JumpsFromAsync(b, ct: ct);
                gates = d.TryGetValue(a, out var g) ? g : -1;
            }

            var lane = gates == 0                 ? HaulLane.InSystem
                     : gates > 0 && gates <= near ? HaulLane.Nearby
                     :                              HaulLane.LongDistance;

            var set    = lanes[lane];
            var pilots = crew[lane];
            var lead   = pilots.Count > 0 ? pilots[0] : 0;

            var (hull, shipName, hold) = laneHull[lane];

            trips[(from, to)] = new Trip(
                lane, gates, set.Method,
                lead, lead > 0 ? known[lead] : "", pilots.Count,
                hull, shipName, hold, set.ContractM3);
        }

        return trips;
    }

    /// <summary>
    /// What every station wants and what it already holds — the input both the hauling plan and
    /// the needs report are built from, gathered once here so neither can drift from the other.
    /// </summary>
    private async Task<(Dictionary<(long Station, int TypeId), Want> Want,
                        Dictionary<(long Station, int TypeId), long> Stock,
                        Dictionary<(long Station, int TypeId), List<NeedDriver>> Drivers,
                        ProductionContext? Ctx,
                        List<SpareOriginalMove> SpareOriginals)>
        GatherAsync(AppDbContext db, int parkId, CancellationToken ct)
    {
        var ctx = await production.LoadContextAsync(parkId, ct);

        var candidates = await assignment.LoadCandidatesAsync(ct);
        if (candidates.Count == 0) return ([], [], [], null, []);
        var corps   = await assignment.UsableCorporationsAsync(settings.IncludeNonPersonalCorps, ct);
        var reaches = candidates
            .Select(c => WorklistIndyCharReach.Of(c, corps))
            .ToList();

        var scope   = await ScopeAsync(db, ct);
        var wrapped = await AssetExclusions.UnusableItemIdsAsync(db, ct);

        // Everything reachable, by where it is. The same rule the shortfall checks use, so the
        // two agree about what exists.
        var reachable = (await (scope is null
                    ? db.EsiAssets.AsNoTracking()
                    : db.EsiAssets.AsNoTracking().Where(a => scope.Contains(a.RootLocationId)))
                .Select(a => new { a.ItemId, a.RootLocationId, a.TypeId, a.OwnerType, a.OwnerId, a.Quantity })
                .ToListAsync(ct))
            .Where(a => !wrapped.Excludes(a.ItemId, a.OwnerId))
            // Every personal asset, whoever holds it. The scope is the player's own property, and
            // which characters are set up to run jobs says nothing about what they own — filtering
            // personal stock to the industry list hid 8,985 of 11,624 rows, including blueprints
            // bought by the trading alt and waiting in Jita to be moved.
            //
            // Corp stock is still filtered, because that genuinely is not all the player's: a main
            // in a large alliance corp exposes hangars belonging to other people.
            .Where(a => a.OwnerType != "corporation" || corps is null || corps.Contains(a.OwnerId))
            .ToList();

        var stock = reachable
            .GroupBy(a => (Station: a.RootLocationId, a.TypeId))
            .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity));

        // What delivered jobs, contracts and hauls have done since the asset poll is in the rows
        // already (AssetActivity): output at the station its job ran in, nothing at a station for
        // goods already on a contract, goods a courier has just delivered where it delivered them.
        //
        // ⚠️ A courier's cargo still on the way is in no row: stock at a place of its own beside
        // where it is going (InTransitTo). It covers wants there — nothing is bought or hauled for
        // it again — but nothing is ever picked up from it. Never below zero. See CourierCargoLag.
        foreach (var m in await ContractLag.InTransitAsync(db, ct))
        {
            if (scope is not null && !scope.Contains(m.Site)) continue;
            if (m.OwnerType == "corporation" && corps is not null && !corps.Contains(m.OwnerId)) continue;
            var site = InTransitTo(m.Site);
            stock[(site, m.TypeId)] = Math.Max(0, stock.GetValueOrDefault((site, m.TypeId)) + m.Units);
        }

        // The same view of stock the demand service nets against — running jobs included, so a
        // sub-assembly already in a machine has nothing hauled for it — and the same loader the
        // job and purchase generators use, so all three agree on what exists.
        var inScope = await ScopeStock.LoadAsync(db, scope, wrapped, corps, ct);

        var want    = new Dictionary<(long Station, int TypeId), Want>();
        var drivers = new Dictionary<(long Station, int TypeId), List<NeedDriver>>();
        var docking = await CapitalDocking.LoadAsync(db, ct);

        void Need(long station, int typeId, long qty, HaulReason why, int priority = 0, long level = 0,
                  long orderJobs = 0, long jobs = 0, long ruleJobs = 0,
                  int driverTypeId = 0, long driverUnits = 0, NeedDriverKind? driverKind = null)
        {
            if (station <= 0 || qty <= 0) return;
            var key = (station, typeId);

            // ⚠️ Kept alongside the running total, not derived from it afterwards. By the time a
            // want is a number the job that asked for it is gone — the totals are what the
            // hauling plan plans from, and a total cannot say who wanted it. Recorded here, at
            // the one place every demand passes through, or not at all.
            if (driverKind is { } kind)
            {
                if (!drivers.TryGetValue(key, out var list)) drivers[key] = list = [];
                var at = list.FindIndex(d => d.DriverTypeId == driverTypeId && d.DriverKind == kind);
                if (at >= 0) list[at] = list[at] with { Qty = list[at].Qty + qty,
                                                        Units = Math.Max(list[at].Units, driverUnits) };
                else list.Add(new NeedDriver(driverTypeId, "", kind, driverUnits, qty));
            }

            // ⚠️ After the driver and before the want: the build still lacks the hull, which is
            // what a trip bringing its other parts has to say, but no trip can bring it. A want
            // here would also have taken the hull away from a place that could use it.
            if (!docking.CanDock(typeId, station)) return;

            var had = want.GetValueOrDefault(key);
            want[key] = new Want(
                had is null ? qty : had.Qty + qty,
                had is null ? why : (HaulReason)Math.Min((int)had.Reason, (int)why),
                had is null ? priority : Math.Max(had.Priority, priority),
                had is null ? level : had.Level + level,
                (had?.OrderJobs ?? 0) + orderJobs,
                (had?.Jobs      ?? 0) + jobs,
                (had?.RuleJobs  ?? 0) + ruleJobs);
        }

        var owned     = await assignment.PrintOwnershipAsync(settings.IncludeNonPersonalCorps, ct);
        var allPrints = await blueprints.LoadAllAsync(ct);
        var meMap     = IndustryBlueprintService.BestMeByProduct(allPrints, ctx.BlueprintByProduct, owned);

        // Prints the blueprints table does not list but assets do. Without them a copy sitting in
        // a structure that table omits is invisible here, so no move is ever raised for it — the
        // job stays blocked for want of a print the player already owns and could simply carry.
        var printsInAssets = await blueprints.OwnedInAssetsAsync(
            ctx.BlueprintByProduct.Values.Select(b => b.TypeId).Distinct().ToList(), owned, ct);

        var printsForBuilds = new Dictionary<int, WantedPrint>();
        var printsForCopies = new Dictionary<int, WantedPrint>();

        await AddJobDemandAsync(db, ctx, meMap, allPrints, owned, printsInAssets,
                                scope, wrapped, corps, inScope, Need, printsForBuilds, printsForCopies, ct);
        await AddStationLevelDemandAsync(db, Need, ct);
        await AddCharacterLevelDemandAsync(db, Need, ct);

        var copyLabSite = (await InventionService.LabsAsync(db, parkId, ct)).Copying?.Site;
        if (copyLabSite is { } copyLab)
            KeepCopyLabOriginals(allPrints, owned, copyLab, Need);

        var parkSites = (await db.IndyStructures.AsNoTracking()
                .Where(s => s.ParkId == parkId && s.RealStructureId != null)
                .Select(s => s.RealStructureId!.Value)
                .ToListAsync(ct))
            .ToHashSet();

        var spareOriginals = SpareOriginalMoves(
            allPrints.Where(owned.Owns), parkSites, copyLabSite, scope, printsForBuilds, printsForCopies);

        // ⚠️ Off the stock the allocation works from, or it could also take the same print for
        // another want, and said as the trip's reason the way any print's want is.
        foreach (var m in spareOriginals)
        {
            stock[(m.From, m.TypeId)] = Math.Max(0, stock.GetValueOrDefault((m.From, m.TypeId)) - 1);

            // ⚠️ Merged as Need merges: the build's own print want has usually said this already,
            // and a second "blueprint for" counted it as wanting two prints, so a trip bringing the
            // print and every material still reported the build as one print short.
            if (!drivers.TryGetValue((m.To, m.TypeId), out var why)) drivers[(m.To, m.TypeId)] = why = [];
            var said = why.FindIndex(d => d.DriverTypeId == m.ProductTypeId && d.DriverKind == NeedDriverKind.BlueprintFor);
            if (said >= 0) why[said] = why[said] with { Units = Math.Max(why[said].Units, m.Units) };
            else why.Add(new NeedDriver(m.ProductTypeId, "", NeedDriverKind.BlueprintFor, m.Units, 1));
        }

        return (want, stock, drivers, ctx, spareOriginals);
    }

    /// <summary>
    /// Every station's demand, itemised by what is asking for it.
    ///
    /// <para>Runs the same gathering the hauling plan is built from and reports the result instead
    /// of allocating against it, so the two can never disagree about what a station needs. What
    /// it does <i>not</i> apply is the deadband: this answers "what does this station want",
    /// where the plan answers "is it far enough short to be worth a trip".</para>
    /// </summary>
    public async Task<List<StationNeed>> NeedsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var parkId = await WorklistSettings.ResolveParkIdAsync(db, settings.IndustryParkId, ct);
        if (parkId <= 0) return [];

        try
        {
            var (want, stock, drivers, ctx, _) = await GatherAsync(db, parkId, ct);
            if (want.Count == 0 || ctx is null) return [];
            var printFacts = await PrintFactsAsync(ctx, ct);

            var places = await PlaceNamesAsync(db, ct);

            // ⚠️ Driver types too. A need's own type is in `want`, but the thing that ASKED for it
            // usually is not — nobody hauls a Nidhoggur to the station that is building one — so
            // naming only the wanted types left every driver reading as a bare id.
            var typeIds = want.Keys.Select(k => k.TypeId)
                .Concat(drivers.Values.SelectMany(l => l).Select(d => d.DriverTypeId))
                .Where(t => t > 0).Distinct().ToList();
            var names  = await NamesAsync(db, typeIds, ct);
            var (prices, volumes) = await PriceAndVolumeAsync(db, typeIds, ct);
            // Units already coming out of a running job, by where that job delivers.
            //
            // ⚠️ Keyed on FacilityId, not summed per type. Item Needs groups stations under an
            // item, so a type-wide figure repeated on every row would multiply itself down the
            // group; attributed to the structure the job runs in, the rows add up.
            //
            // ⚠️ Runs × output-per-run, not runs. A reaction formula returns 10,000 units a run,
            // so counting runs would report 1,891 units in build where 18,910,000 are.
            var activeJobs = await db.EsiIndustryJobs.AsNoTracking()
                .Where(j => j.Status == "active" && j.ProductTypeId != null && j.FacilityId > 0)
                .Select(j => new { j.BlueprintTypeId, ProductTypeId = j.ProductTypeId!.Value, j.Runs, j.FacilityId })
                .ToListAsync(ct);

            var perRun = (await db.SdeBlueprintProducts.AsNoTracking()
                    .Where(p => p.Activity == "manufacturing" || p.Activity == "reaction")
                    .Select(p => new { p.TypeId, p.ProductTypeId, p.Quantity })
                    .ToListAsync(ct))
                .GroupBy(p => (p.TypeId, p.ProductTypeId))
                .ToDictionary(g => g.Key, g => Math.Max(1, g.First().Quantity));

            // ⚠️ Per TYPE, not per facility. A job delivers where it runs, and the station that
            // WANTS the material is usually a different one — Titanium Carbide is reacted at the
            // Reactor and consumed at T2 Adv component-Ammo, so keying on the job's facility
            // matched nothing and the column read blank against 18.9 million units in the ovens.
            // Only items made and consumed in the same structure ever lined up, which is why
            // Titanium Chromide looked right and Titanium Carbide did not.
            var inBuildByType = activeJobs
                .GroupBy(j => j.ProductTypeId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(j => (long)j.Runs
                                  * perRun.GetValueOrDefault((j.BlueprintTypeId, j.ProductTypeId), 1)));

            // ⚠️ Then shared out across that type's station rows, in proportion to how short each
            // one is. Item Needs groups stations under an item, so the type's whole figure repeated
            // on every row would multiply itself down the group; apportioned, the rows still add up
            // to what is actually being made.
            var shortByType = want
                .GroupBy(kv => kv.Key.TypeId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(kv => Math.Max(0, kv.Value.OrderJobs + kv.Value.Jobs
                                               + kv.Value.RuleJobs + kv.Value.Level
                                               - stock.GetValueOrDefault(kv.Key))));

            long ShareOfBuild((long Station, int TypeId) key, Want w)
            {
                var total = inBuildByType.GetValueOrDefault(key.TypeId);
                if (total <= 0) return 0;

                var allShort = shortByType.GetValueOrDefault(key.TypeId);
                if (allShort <= 0) return 0;

                var mine = Math.Max(0, w.OrderJobs + w.Jobs + w.RuleJobs + w.Level
                                     - stock.GetValueOrDefault(key));

                return (long)((double)total * mine / allShort);
            }


            return want
                .Select(kv => new StationNeed(
                    kv.Key.Station,
                    places.GetValueOrDefault(kv.Key.Station, string.Format(WorklistText.LocationWithId, kv.Key.Station)),
                    kv.Key.TypeId,
                    names.GetValueOrDefault(kv.Key.TypeId, string.Format(WorklistText.TypeWithId, kv.Key.TypeId)),
                    stock.GetValueOrDefault(kv.Key),
                    kv.Value.OrderJobs,
                    kv.Value.Jobs,
                    kv.Value.RuleJobs,
                    kv.Value.Level,
                    prices.GetValueOrDefault(kv.Key.TypeId),
                    volumes.GetValueOrDefault(kv.Key.TypeId),
                    drivers.GetValueOrDefault(kv.Key, [])
                        .Select(d => d with
                        {
                            DriverName = d.DriverTypeId > 0
                                ? names.GetValueOrDefault(d.DriverTypeId,
                                                          string.Format(WorklistText.TypeWithId, d.DriverTypeId))
                                : "",
                        })
                        .Select(d => d with { Print = printFacts.OfBuild(d.DriverTypeId) })
                        .OrderByDescending(d => d.Qty)
                        .ToList(),
                    ShareOfBuild(kv.Key, kv.Value),
                    // A print kept where it stands (an original at the copy lab) is judged there.
                    printFacts.At(drivers, kv.Key.Station, kv.Key.TypeId, kv.Key.Station)))
                .OrderBy(n => n.StationName).ThenBy(n => n.TypeName)
                .ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(LogisticsGenerator), $"Needs for park {parkId}", ex);
            return [];
        }
    }

    /// <summary>
    /// Unit price and packaged volume for a set of types.
    ///
    /// <para>Priced at whatever the asset valuation is configured to use, so a shortfall and the
    /// hangar it is measured against are never valued two different ways. Packaged volume is the
    /// honest figure: nothing here is assembled.</para>
    /// </summary>
    private static async Task<(Dictionary<int, double> Prices, Dictionary<int, double> Volumes)>
        PriceAndVolumeAsync(AppDbContext db, List<int> typeIds, CancellationToken ct)
    {
        if (typeIds.Count == 0) return ([], []);

        var volumes = await db.SdeTypes.AsNoTracking()
            .Where(t => typeIds.Contains(t.TypeId))
            // ⚠️ PACKAGED, not assembled. A ship comes out of a job packaged and is hauled
            // that way: a Vexor is 10,000 m³ packaged against 115,000 assembled, so every
            // figure here was more than eleven times too large. Zero means the SDE gives no
            // packaged figure, which is most items -- for those the two are the same.
            .Select(t => new { t.TypeId, t.PackagedVolume, t.Volume })
            .ToDictionaryAsync(t => t.TypeId, t => t.PackagedVolume > 0 ? t.PackagedVolume : t.Volume, ct);

        var settings = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings?.AssetValueConfigId is not int configId) return ([], volumes);

        var prices = (await db.MarketItemPrices.AsNoTracking()
                .Where(p => p.ConfigId == configId && typeIds.Contains(p.TypeId))
                .ToListAsync(ct))
            .ToDictionary(p => p.TypeId, p => settings.AssetValuePriceType switch
            {
                MarketPriceType.Buy  => p.BuyPrice,
                MarketPriceType.Sell => p.SellPrice,
                _                    => p.Midpoint,
            });

        return (prices, volumes);
    }

    /// <summary>One item moving between two stations.</summary>
    /// <summary>Below every pilot's hold (HaulLoopPlanner.HoldOf): the places courier cargo on
    /// its way sits, one per destination.</summary>
    private const long InTransitBase = 4_000_000_000_000_000;

    /// <summary>Where a courier's cargo bound for <paramref name="site"/> is counted until it lands.</summary>
    private static long InTransitTo(long site) => -(InTransitBase + site);

    private static bool IsInTransit(long id) => id <= -InTransitBase;

    private static long ArrivesAt(long transit) => -transit - InTransitBase;

    /// <param name="Bound">Where it is going in the end, when this trip stops short of it at a
    /// staging or drop-off station (see Reroute); 0 when <paramref name="To"/> is the end.</param>
    private sealed record Move(long From, long To, int TypeId, long Qty, HaulReason Reason, int Priority = 0, long Bound = 0)
    {
        /// <summary>The station the cargo is for: the trip's end, or past it.</summary>
        public long FinalTo => Bound != 0 ? Bound : To;
    }

    // ── Demand ────────────────────────────────────────────────────────────────

    /// <summary>
    /// What the jobs planned at each park facility will consume there.
    ///
    /// <para>The whole shortfall's worth, not only the part that could start now. A job split
    /// five ways still wants all five jobs' material eventually, and hauling it in one trip beats
    /// five.</para>
    /// </summary>
    private async Task AddJobDemandAsync(
        AppDbContext db, ProductionContext ctx, Dictionary<int, int> meMap,
        IReadOnlyList<BlueprintStock> allPrints, PrintOwnership owned,
        Dictionary<int, int> printsInAssets,
        HashSet<long>? scope, HashSet<long> wrapped, HashSet<long>? corps, ScopeStock inScope,
        NeedFn need,
        Dictionary<int, WantedPrint> printsForBuilds, Dictionary<int, WantedPrint> printsForCopies,
        CancellationToken ct)
    {
        var rules = await db.WorklistInvRules.AsNoTracking()
            .Where(r => r.Enabled && r.Action == "Build")
            .ToListAsync(ct);

        var groups = await db.InvLevelGroups.AsNoTracking()
            .Where(g => rules.Select(r => r.GroupId).Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, ct);

        // The same demand the job generator works from, so the two cannot disagree about what is
        // being built. Working it out separately here left materials unhauled for jobs the list
        // was suggesting: an item covered by a parent build has no shortfall of its own, so the
        // old per-rule reading of it came out as zero.
        var demand = await demands.GatherAsync(db, ctx, rules, groups, scope, wrapped, corps, inScope, ct);

        var takenByInvention = await AddInventionDemandAsync(db, ctx, demand, allPrints, owned, printsInAssets, corps, need, printsForCopies, ct);

        foreach (var (typeId, d) in demand.OrderBy(d => d.Key))
        {
            var entry = new ProductionQueueEntry
            {
                TypeId   = typeId,
                Quantity = (int)Math.Clamp(d.Units, 1, int.MaxValue),
                MeLevel  = meMap.TryGetValue(typeId, out var me) ? me : 10,
            };

            PlanJob? root;
            try
            {
                root = production.Calculate([entry], ctx, meOverrides: meMap)
                                 .AllJobs.FirstOrDefault(j => j.OutputTypeId == typeId);
            }
            catch (OperationCanceledException) { throw; }
            catch { continue; }

            // A hull that cannot dock where it is wanted is built where it is wanted.
            if (root is null || (d.BoundSite ?? root.StationId) is not { } site) continue;

            // Only this job's own inputs. Its sub-assemblies are separate jobs at their own
            // facilities, and they appear in the demand list in their own right.
            //
            // Each material inherits the job's own mix of reasons, so a component built half for
            // a customer order and half to restock puts half its minerals under each. Demand a
            // parent build passes down counts as a job rather than as the order or rule at the
            // top: what this station is waiting on is the parent, and naming the distant cause
            // would make every raw mineral in the tree read as order work.
            foreach (var m in root.Materials)
            {
                var (order, rule, parent) = d.SplitOf(m.TotalQty);
                need(site, m.MaterialTypeId, m.TotalQty, HaulReason.Unblocking, d.Priority, 0,
                     orderJobs: order, jobs: parent, ruleJobs: rule,
                     driverTypeId: typeId, driverUnits: d.Units, driverKind: NeedDriverKind.Build);
            }

            // The print is a precondition exactly as the materials are, so it is wanted here on
            // the same terms and rides the same hauling run. It is absent from root.Materials
            // because a job consumes none of it — but a job with every input present and no
            // blueprint is just as stuck, and nothing else in the tool would ever move one.
            //
            // In practice this is quiet: a print normally already sits at the structure that
            // builds from it, so the want is met by stock and no move comes of it.
            if (ctx.BlueprintByProduct.TryGetValue(typeId, out var builtFrom))
                printsForBuilds.TryAdd(builtFrom.TypeId, new WantedPrint(site, d.Priority, typeId, d.Units));

            if (ctx.BlueprintByProduct.TryGetValue(typeId, out var bpProd)
                && !OriginalBusyAt(allPrints, owned, bpProd.TypeId, site))
            {
                var prints = PrintsWanted(allPrints, owned, takenByInvention, printsInAssets, bpProd,
                                 IndustryJobSplit.RunsFor(d.Units, Math.Max(1, bpProd.Quantity)));
                var (bpOrder, bpRule, bpParent) = d.SplitOf(prints);
                need(site, bpProd.TypeId, prints, HaulReason.Unblocking, d.Priority,
                     orderJobs: bpOrder, jobs: bpParent, ruleJobs: bpRule,
                     driverTypeId: typeId, driverUnits: d.Units, driverKind: NeedDriverKind.BlueprintFor);
            }
        }
    }

    /// <summary>
    /// What the invention line will consume at the lab: datacores, decryptors, and source copies.
    ///
    /// <para>Registered here rather than in the invention generator because hauling is decided in
    /// one place. Without it the invention jobs sit permanently Blocked on datacores that nothing
    /// ever moves or buys — the tool would name the problem and never route round it, which is
    /// precisely the failure the worklist exists to prevent.</para>
    ///
    /// <para>The batch size is not worked out again here. It comes from the same
    /// <see cref="InventionService.PlanDemandAsync"/> the generator plans from, so the datacores
    /// hauled are the datacores the suggested jobs will eat.</para>
    /// </summary>
    /// <returns>Copy runs those jobs will take, by the copy: a build may not count on them.</returns>
    private async Task<Dictionary<long, int>> AddInventionDemandAsync(
        AppDbContext db, ProductionContext ctx, Dictionary<int, BuildDemand> demand,
        IReadOnlyList<BlueprintStock> allPrints, PrintOwnership owned,
        Dictionary<int, int> printsInAssets, HashSet<long>? corps,
        NeedFn need, Dictionary<int, WantedPrint> printsForCopies, CancellationToken ct)
    {
        var candidates = (await assignment.LoadCandidatesAsync(ct))
            .Where(c => c.Runs(IndustryPool.Science)).ToList();
        if (candidates.Count == 0) return [];

        var (lab, copyLab) = await InventionService.LabsAsync(
            db, await WorklistSettings.ResolveParkIdAsync(db, settings.IndustryParkId, ct), ct);
        if (lab is null) return [];

        var printsByType = allPrints.GroupBy(p => p.TypeId).ToDictionary(g => g.Key, g => g.ToList());

        var needs = await invention.PlanNeedsAsync(
            demand, await demands.BlueprintLevelsAsync(db, ct), ctx, printsByType, owned,
            await invention.DecryptorsAsync(ct), settings, candidates, ct);

        foreach (var n in needs)
        {
            // Split per material, not once for the batch. The breakdown has to sum to the quantity
            // it describes, and apportioning the attempt count instead reported 162 datacores
            // wanted where the jobs will eat 648.
            foreach (var m in n.Plan.Materials)
            {
                var (order, rule, parent) = n.Demand.SplitOf(m.Quantity);
                need(lab.Value.Site, m.TypeId, m.Quantity, HaulReason.Unblocking, n.Demand.Priority,
                     0, orderJobs: order, jobs: parent, ruleJobs: rule,
                     driverTypeId: n.Recipe.ProductTypeId, driverUnits: n.Demand.Units,
                     driverKind: NeedDriverKind.Invention);
            }

            // Source copies are wanted at the lab in their own right. One per concurrent job,
            // since a copy is locked while its invention job runs — the same rule that governs
            // manufacturing prints, and the reason a batch cannot all run at once off one copy.
            var source = n.Recipe.SourceBlueprintTypeId;
            var copies = SourceCopiesWanted(allPrints, owned, printsInAssets, source, n.Plan.CopyRunsNeeded)
                       - BusyCopiesAt(allPrints, owned, source, lab.Value.Site);

            if (copies > 0)
            {
                var (cOrder, cRule, cParent) = n.Demand.SplitOf(copies);
                need(lab.Value.Site, source, copies, HaulReason.Unblocking,
                     n.Demand.Priority, 0, orderJobs: cOrder, jobs: cParent, ruleJobs: cRule,
                     driverTypeId: n.Recipe.ProductTypeId, driverUnits: n.Demand.Units,
                     driverKind: NeedDriverKind.CopiesForInvention);
            }

            // And an original where the park copies, when the copies owned fall short and a copy
            // job has to be run — the invention generator copies only from an original standing
            // at the copy lab, so one anywhere else needs this trip first.
            var mine = allPrints.Where(p => p.TypeId == source && owned.Owns(p)).ToList();

            if (copyLab is { } toCopy && mine.Where(p => !p.IsOriginal).Sum(p => (long)p.Runs) < n.Plan.CopyRunsNeeded)
                printsForCopies.TryAdd(source, new WantedPrint(toCopy.Site, n.Demand.Priority, n.Recipe.ProductTypeId, n.Demand.Units));

            if (copyLab is { } cl
                && mine.Any(p => p.IsOriginal)
                // ⚠️ None there at all, busy or free: a busy one is copying already, and a free one
                // is held there by KeepCopyLabOriginals — wanting one more on top sent a second.
                && !mine.Any(p => p.IsOriginal && p.LocationId == cl.Site)
                && mine.Where(p => !p.IsOriginal).Sum(p => (long)p.Runs) < n.Plan.CopyRunsNeeded)
            {
                var (oOrder, oRule, oParent) = n.Demand.SplitOf(1);
                need(cl.Site, source, 1, HaulReason.Unblocking,
                     n.Demand.Priority, 0, orderJobs: oOrder, jobs: oParent, ruleJobs: oRule,
                     driverTypeId: n.Recipe.ProductTypeId, driverUnits: n.Demand.Units,
                     driverKind: NeedDriverKind.BlueprintFor);
            }
        }

        return copyLab is not null && settings.IsSourceEnabled(InventionGenerator.SourceId)
            ? InventionService.SourceRunsTaken(needs, printsByType, owned, lab.Value.Site)
            : [];
    }

    /// <summary>
    /// Whether an original of this blueprint is at the site already, busy in a job there.
    ///
    /// <para>⚠️ The site HAS its original, then; nothing is to be brought. Stock comes from assets,
    /// and a print installed in a job is not in them — so the site read as empty and the planner
    /// fetched another: a free original pulled out of the copy lab to a factory whose own was
    /// building, and one sent to the copy lab because the one there was making copies. A busy
    /// print comes back to the same hangar when its job ends.</para>
    /// </summary>
    private static bool OriginalBusyAt(
        IReadOnlyList<BlueprintStock> allPrints, PrintOwnership owned, int typeId, long site) =>
        allPrints.Any(p => p.TypeId == typeId && p.IsOriginal && p.LockedInJob
                        && p.LocationId == site && owned.Owns(p));

    /// <summary>
    /// Copies of this blueprint at the site already, busy in a job there.
    ///
    /// <para>⚠️ Subtracted from the copies the lab wants, for the reason <see cref="OriginalBusyAt"/>
    /// gives: a copy in an invention job is not in assets, so the lab read as short, and with no
    /// free copy anywhere the only free prints of the type were originals at a factory — which the
    /// plan then hauled to the lab as if they were copies.</para>
    /// </summary>
    private static long BusyCopiesAt(
        IReadOnlyList<BlueprintStock> allPrints, PrintOwnership owned, int typeId, long site) =>
        allPrints.Count(p => p.TypeId == typeId && !p.IsOriginal && p.LockedInJob
                          && p.LocationId == site && owned.Owns(p));

    /// <summary>
    /// Where each free original goes: a newly bought one landing at a staging station, say, or one
    /// finished at a research lab.
    ///
    /// <para>⚠️ Separate from every want. A site whose own original is busy asks for nothing, which
    /// left a new original where it landed with nothing asking for it. And a want is met from any
    /// print of the type, so it could have been answered with a copy from next door instead.</para>
    ///
    /// <para>⚠️ Only the copy lab keeps its originals (user rule). Anywhere else is fair game unless a
    /// job is running on the print, research labs inside the park included.</para>
    ///
    /// <para>To the factory while anything is queued to build from it, since that is what holds up
    /// jobs; otherwise to the copy lab if copies are short. With no work for it, it stays put.</para>
    ///
    /// <para>⚠️ To the lab only from outside the park. Nothing comes back out of the copy lab, so a
    /// factory's idle original sent there because no build was queued that hour would never return:
    /// a Chimera print did exactly that in the first live run, and every other would have followed.</para>
    /// </summary>
    /// <param name="scope">Stations that count, or null for all: a print beyond them is not in reach.</param>
    public static List<SpareOriginalMove> SpareOriginalMoves(
        IEnumerable<BlueprintStock> ownedPrints, IReadOnlySet<long> parkSites, long? copyLab,
        IReadOnlySet<long>? scope,
        IReadOnlyDictionary<int, WantedPrint> forBuilds, IReadOnlyDictionary<int, WantedPrint> forCopies)
    {
        var moves = new List<SpareOriginalMove>();

        foreach (var p in ownedPrints.OrderBy(p => p.ItemId))
        {
            if (!p.IsOriginal || p.LockedInJob || p.LocationId <= 0) continue;
            if (p.LocationId == copyLab) continue;
            if (scope is not null && !scope.Contains(p.LocationId)) continue;

            if (!forBuilds.TryGetValue(p.TypeId, out var wanted) && !forCopies.TryGetValue(p.TypeId, out wanted))
                continue;

            if (p.LocationId == wanted.Site) continue;   // already where the work is
            if (wanted.Site == copyLab && parkSites.Contains(p.LocationId)) continue;

            moves.Add(new SpareOriginalMove(p.LocationId, wanted.Site, p.TypeId, wanted.Priority, wanted.ProductTypeId, wanted.Units));
        }

        return moves;
    }

    /// <summary>
    /// Keeps the copy lab's originals where they are.
    ///
    /// <para>An original at the copy lab is there to be copied from, and taking it to a factory
    /// stops the copying. So each free one there is wanted where it stands, and is not spare for
    /// another site — unless it is the only original of its type owned: then a factory that has
    /// none takes it, as before, rather than nothing being built at all. With several originals all
    /// at the lab, one of them may still go.</para>
    ///
    /// <para>Free ones only: a busy one is not in stock, and wanting it would send another.</para>
    /// </summary>
    private static void KeepCopyLabOriginals(
        IReadOnlyList<BlueprintStock> allPrints, PrintOwnership owned, long copyLab, NeedFn need)
    {
        foreach (var type in allPrints.Where(p => p.IsOriginal && owned.Owns(p)).GroupBy(p => p.TypeId))
        {
            var freeHere = type.Count(p => p.LocationId == copyLab && !p.LockedInJob);
            var keep     = Math.Min(freeHere, type.Count() - 1);
            // ⚠️ As a level: held there whatever jobs there are. Registered with neither, the plan held
            // it back but Station Needs showed the row as wanting nothing, for no reason.
            if (keep > 0) need(copyLab, type.Key, keep, HaulReason.Restock, level: keep,
                               driverKind: NeedDriverKind.KeptForCopying);
        }
    }

    /// <summary>
    /// How many prints of one blueprint the structure needs to have.
    ///
    /// <para>An original is one and done: it survives every job, so a second would be moved for
    /// nothing. Copies are consumed, and a print is locked for the duration of the job it is in,
    /// so a shortfall wanting more runs than one copy carries needs one copy per job.</para>
    ///
    /// <para>Zero when the player owns none. There is nothing to haul, and acquiring it is
    /// Material Purchases' business — asking for a move of something that does not exist would
    /// put an impossible task on the list beside the purchase that fixes it.</para>
    /// </summary>
    private static long PrintsWanted(
        IReadOnlyList<BlueprintStock> allPrints, PrintOwnership owned, Dictionary<long, int> takenByInvention,
        Dictionary<int, int> printsInAssets,
        SdeBlueprintProduct bpProd, long runsNeeded)
    {
        var mine = allPrints.Where(p => p.TypeId == bpProd.TypeId && owned.Owns(p)).ToList();

        // ⚠️ Assets are the fallback, not an addition. The blueprints table does not cover every
        // structure the assets table does, so a copy there reads as owning none and no move is
        // ever raised — the job sits blocked for a print already in a hangar. Counted at one run
        // apiece because an asset row carries no run count: the conservative reading, which asks
        // for the copies rather than assuming one of them covers the batch.
        if (mine.Count == 0)
        {
            var inAssets = printsInAssets.GetValueOrDefault(bpProd.TypeId);
            return inAssets == 0 ? 0 : Math.Min(inAssets, Math.Max(1, runsNeeded));
        }

        if (mine.Any(p => p.IsOriginal)) return 1;

        // Best copies first, matching the order the job generator would reach for them in, so the
        // count here is the count it will actually use.
        long wanted = 0, covered = 0;
        foreach (var copy in mine.OrderByDescending(p => p.Me).ThenByDescending(p => p.Runs))
        {
            if (covered >= runsNeeded) break;
            var runs = copy.Runs - takenByInvention.GetValueOrDefault(copy.ItemId);
            if (runs <= 0) continue;
            covered += runs;
            wanted++;
        }
        return wanted;
    }

    /// <summary>
    /// How many copies of an invention source blueprint the lab needs to have.
    ///
    /// <para>⚠️ Copies ONLY. <see cref="PrintsWanted"/> answers one for any owned original, which
    /// is right for a build and wrong here: nothing can be invented from an original, so asking
    /// the lab for "one print" let the original stand in for the copies, and the copies stayed
    /// where they were. The original is wanted at the copy lab instead, by the caller.</para>
    ///
    /// <para>Zero when only originals are owned — the copies have to be made first.</para>
    /// </summary>
    private static long SourceCopiesWanted(
        IReadOnlyList<BlueprintStock> allPrints, PrintOwnership owned,
        Dictionary<int, int> printsInAssets, int sourceTypeId, long runsNeeded)
    {
        var mine = allPrints.Where(p => p.TypeId == sourceTypeId && owned.Owns(p)).ToList();

        // The same fallback as PrintsWanted: no blueprint rows at all, prints only in assets.
        if (mine.Count == 0)
        {
            var inAssets = printsInAssets.GetValueOrDefault(sourceTypeId);
            return inAssets == 0 ? 0 : Math.Min(inAssets, Math.Max(1, runsNeeded));
        }

        long wanted = 0, covered = 0;
        foreach (var copy in mine.Where(p => !p.IsOriginal).OrderByDescending(p => p.Runs))
        {
            if (covered >= runsNeeded) break;
            covered += copy.Runs;
            wanted++;
        }
        return wanted;
    }

    /// <summary>
    /// Station levels: keep this group's stock at this station.
    ///
    /// <para>The station is the scope, whatever scope the group itself carries — the row exists
    /// to say "here", so counting stock elsewhere against it would defeat the point.</para>
    /// </summary>
    /// <para>The level itself is registered, not the shortfall against it. Everything in
    /// <c>want</c> means "the total this station should hold" — a job registers what it consumes,
    /// not what it is missing — and the spare calculation subtracts it from stock to decide what
    /// may be taken away. Registering a gap here broke that in both directions: a station already
    /// at its level registered nothing, so all of its stock read as spare and got hauled off, and
    /// one below its level registered only the difference, so part of what it did have could be
    /// taken while it was still short.</para>
    private static async Task AddStationLevelDemandAsync(
        AppDbContext db, NeedFn need, CancellationToken ct)
    {
        var levels = await db.WorklistStationLevels.AsNoTracking()
            .Where(l => l.Enabled).ToListAsync(ct);
        if (levels.Count == 0) return;

        var groupIds = levels.Select(l => l.GroupId).Distinct().ToList();

        // The multiplier is part of the target everywhere else it is read — see InvRuleShortfall —
        // so a group set to keep two of everything keeps two here too.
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
                var qty = (long)i.TargetQuantity * mult;
                need(level.LocationId, i.TypeId, qty, HaulReason.Restock, level: qty,
                     driverKind: NeedDriverKind.StationLevel);
            }
        }
    }

    /// <summary>
    /// A character level is a station level as far as hauling goes: what it keeps with its
    /// character has to be at that station first, on top of any level the station has. Handing it
    /// over there is a Transfer task's (see <see cref="TransferGenerator"/>).
    /// </summary>
    private static async Task AddCharacterLevelDemandAsync(
        AppDbContext db, NeedFn need, CancellationToken ct)
    {
        foreach (var ((_, station, typeId), qty) in await CharacterLevelTargets.LoadAsync(db, ct))
            need(station, typeId, qty, HaulReason.Restock, level: qty, driverKind: NeedDriverKind.StationLevel);
    }

    /// <summary>
    /// Ore, ice and gas sitting anywhere but the facility that processes it.
    ///
    /// <para>Modelled as moves rather than as a need, because the quantity is whatever exists —
    /// a refinery does not want "200,000 Veldspar", it wants all of it. Moon ore is separated
    /// from asteroid ore by group, since the rigs are separate and so is the park assignment.</para>
    /// </summary>
    private static async Task<List<Move>> RefiningMovesAsync(
        AppDbContext db, ProductionContext ctx, int parkId,
        Dictionary<(long Station, int TypeId), long> stock,
        Dictionary<(long Station, int TypeId), long> toHandOver, CancellationToken ct)
    {
        // ⚠️ Shared with RefiningGenerator, which raises the task once this haul has landed. Two
        // copies of the routing could disagree, and the failure would be silent: material hauled
        // to a facility the other generator never looks at, sitting there with nothing ever saying
        // to process it.
        var target = await RefiningRoutes.TargetsAsync(db, parkId, ct);
        if (target.Values.All(v => v is null)) return [];

        // Classify by SDE group so ice and moon ore separate from ordinary ore.
        var held = stock.Keys.Select(k => k.TypeId).Distinct().ToList();
        var kinds = await db.SdeTypes.AsNoTracking()
            .Where(t => held.Contains(t.TypeId))
            .Join(db.SdeGroups, t => t.GroupId, g => g.GroupId,
                  (t, g) => new { t.TypeId, g.CategoryId, g.GroupId })
            .ToListAsync(ct);

        var routeOf = kinds.ToDictionary(k => k.TypeId, k => RefiningRoutes.Route(k.CategoryId, k.GroupId));

        var moves = new List<Move>();
        foreach (var ((station, typeId), all) in stock)
        {
            var qty = all - toHandOver.GetValueOrDefault((station, typeId));
            if (qty <= 0 || station < 0) continue;   // a pilot's hold: only ever sent where it is wanted
            if (!routeOf.TryGetValue(typeId, out var key) || key is null) continue;
            if (target.GetValueOrDefault(key) is not { } to) continue;
            if (station == to) continue;   // already where it is processed

            moves.Add(new Move(station, to, typeId, qty, HaulReason.Refine));
        }

        return moves;
    }

    // Routing, and where the park does each kind of processing, live in RefiningRoutes — shared
    // with RefiningGenerator so the haul and the task that follows it cannot disagree.


    // ── Matching ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Fills each station's wants from the nearest station that can spare the material.
    ///
    /// <para>A source is only offered what it holds beyond its own need and its level, so satisfying
    /// one structure never starves another. Same system first, then gate distance, then station id
    /// so two equally good sources always resolve the same way.</para>
    ///
    /// <para>What a transfer has still to hand over is no source. Where nothing else covers a want
    /// it does, with nothing to fly: once handed over it is the corporation's stock, and the next
    /// plan fetches it.</para>
    /// </summary>
    private async Task<List<Move>> AllocateAsync(
        Dictionary<(long Station, int TypeId), Want> want,
        Dictionary<(long Station, int TypeId), long> stock,
        Dictionary<(long Station, int TypeId), long> toHandOver,
        Dictionary<long, int> systems, CancellationToken ct)
    {
        var moves = new List<Move>();
        if (want.Count == 0) { LastFacts = HaulPlanFacts.None; return moves; }

        // ⚠️ Spare stock: what a station holds beyond its own jobs AND its level. A level protects
        // what a station already holds, so one large need elsewhere cannot wipe out every buffer in
        // the region. What it does not do is pull stock in while a job wants it: see below.
        var spare = new Dictionary<(long Station, int TypeId), long>();
        // ⚠️ The station's own need is met first from what can be reached: what is still to be handed
        // over may be a while, and the trip would leave the station short until then.
        var spareLater = new Dictionary<(long Station, int TypeId), long>();
        foreach (var (key, qty) in stock)
        {
            var free = qty - (want.GetValueOrDefault(key)?.Qty ?? 0);
            if (free <= 0) continue;
            var now = Math.Max(0, free - toHandOver.GetValueOrDefault(key));
            if (now > 0) spare[key] = now;
            if (free > now) spareLater[key] = free - now;
        }
        var spareBefore = new Dictionary<(long Station, int TypeId), long>(spare);

        // What each station is getting from the jobs' pass, for what its level still lacks after.
        var received = new Dictionary<(long Station, int TypeId), long>();

        var jumpCache = new Dictionary<int, Dictionary<int, int>>();

        // Destinations in a fixed order so the same inputs always produce the same plan.
        var restockBand = settings.RestockBandPercent / 100.0;

        // Which sources are already carrying something to each destination this run.
        //
        // The cost the player actually pays is a trip, not a unit. Once a run from A to B exists,
        // putting the next item on it is free, while sourcing that item from C makes a second
        // trip for the same errand. Wants are walked destination by destination — the ordering
        // below guarantees it — so this only has to remember the current one.
        var suppliers = new HashSet<long>();
        long currentDest = 0;

        // Moves what it can of a gap to a station, and says how much it could not.
        async Task<long> FillAsync(long dest, int typeId, long gap, HaulReason reason, int priority)
        {
            if (dest != currentDest) { suppliers.Clear(); currentDest = dest; }

            var destSystem = systems.GetValueOrDefault(dest);
            if (destSystem != 0 && !jumpCache.ContainsKey(destSystem))
                jumpCache[destSystem] = await jumps.JumpsFromAsync(destSystem, ct: ct);
            var distances = jumpCache.GetValueOrDefault(destSystem) ?? [];

            // Ordered by what it costs the player to act on, which is trips rather than jumps.
            //
            // 1. A source holding the whole amount first. Splitting a hundred units across ten
            //    stations that each hold ten is ten stops for one line of cargo, and the nearest
            //    of them being nearest changes nothing about that.
            // 2. Then one already sending something else to this destination, so the item rides
            //    a run that is happening anyway instead of starting another.
            // 3. Then distance, then indifference — between two equal sources take from the one
            //    with no use for the item rather than one holding it to a level, since the second
            //    is only spare until its own consumption catches up and the next refresh would
            //    ask for it back.
            //
            // 0. Before all of them, a pilot's hold in the same system: it is aboard already. A
            //    hold serves no other system — the pilot is not going there. And a courier's cargo
            //    on its way, wherever it is going: it is coming anyway, and planning from anything
            //    else would buy or haul the same goods a second time.
            var need = gap;
            var sources = spare
                .Where(s => s.Key.TypeId == typeId && s.Key.Station != dest && s.Value > 0)
                .Where(s => s.Key.Station > 0 || IsInTransit(s.Key.Station)
                            || systems.GetValueOrDefault(s.Key.Station) == destSystem && destSystem != 0)
                .OrderByDescending(s => s.Key.Station < 0)
                .ThenByDescending(s => s.Value >= need)
                .ThenByDescending(s => suppliers.Contains(s.Key.Station))
                .ThenBy(s => Distance(distances, systems, s.Key.Station))
                .ThenBy(s => want.ContainsKey((s.Key.Station, typeId)) ? 1 : 0)
                .ThenBy(s => s.Key.Station)
                .ToList();

            foreach (var s in sources)
            {
                if (gap <= 0) break;
                var take = Math.Min(gap, s.Value);
                moves.Add(new Move(s.Key.Station, dest, typeId, take, reason, priority));
                spare[s.Key] -= take;
                gap -= take;
                suppliers.Add(s.Key.Station);
                received[(dest, typeId)] = received.GetValueOrDefault((dest, typeId)) + take;
            }

            foreach (var key in spareLater.Where(s => s.Key.TypeId == typeId && s.Key.Station != dest && s.Value > 0)
                                          .Select(s => s.Key).OrderBy(k => k.Station).ToList())
            {
                if (gap <= 0) break;
                var take = Math.Min(gap, spareLater[key]);
                spareLater[key] -= take;
                gap -= take;
                received[(dest, typeId)] = received.GetValueOrDefault((dest, typeId)) + take;
            }
            return gap;
        }

        // Items a job still lacks after every source has given what it can.
        var stillWanted = new HashSet<int>();

        // ── Jobs first, by how urgent they are ────────────────────────────
        //
        // Most urgent destination first, and only then by id.
        //
        // This used to walk by station id alone. That is deterministic, which was the point, but
        // it decides who gets scarce stock by which structure happens to have the smaller number:
        // 460 Capital Ship Maintenance Bays existed, two sites wanted 1,190 between them, and the
        // lower-id site took 299 to fill itself while the site building a customer's Avatar got
        // the 161 left over. Priority already encodes what matters — the Avatar's materials carry
        // the order's own rank — and it was simply not being consulted.
        //
        // Ranked per destination rather than per want, because the loop must still visit a
        // destination's wants together: the supplier-reuse rule below assumes it, and interleaving
        // destinations would turn one run into several.
        var jobWants = want.Where(k => k.Value.Qty > k.Value.Level).ToList();
        var destRank = jobWants
            .GroupBy(k => k.Key.Station)
            .ToDictionary(g => g.Key, g => g.Max(x => x.Value.Priority));

        foreach (var ((dest, typeId), w) in jobWants
                     .OrderByDescending(k => destRank[k.Key.Station])
                     .ThenBy(k => k.Key.Station)
                     .ThenBy(k => k.Key.TypeId))
        {
            var gap = w.Qty - w.Level - stock.GetValueOrDefault((dest, typeId));
            if (gap > 0 && await FillAsync(dest, typeId, gap, w.Reason, w.Priority) > 0)
                stillWanted.Add(typeId);
        }

        // ── Then station levels, from what is left ────────────────────────
        //
        // ⚠️ Always last, and only for what is surplus: no job anywhere still wants it, whether that
        // job could start today or not. Filled ahead of them, 2,500 Power Cores "kept" at a yard with
        // no use for them pulled in 979 more, while the jobs stopped at the next structure got none.
        foreach (var ((dest, typeId), w) in want
                     .Where(k => k.Value.Level > 0 && !stillWanted.Contains(k.Key.TypeId))
                     .OrderBy(k => k.Key.Station)
                     .ThenBy(k => k.Key.TypeId))
        {
            var have = stock.GetValueOrDefault((dest, typeId)) + received.GetValueOrDefault((dest, typeId));
            var gap  = w.Qty - have;
            if (gap <= 0) continue;

            // A level is allowed to run a little light before it is worth a trip, or a station
            // told to hold a thousand raises a haul for the twelve units something just consumed.
            // The fill still tops the station all the way back up rather than leaving it parked at
            // the trigger.
            var jobPart = w.Qty - w.Level;
            if (have >= jobPart + w.Level * (1 - restockBand)) continue;

            await FillAsync(dest, typeId, gap, HaulReason.Restock, 0);
        }

        LastFacts = new HaulPlanFacts(
            want.ToDictionary(kv => kv.Key, kv => kv.Value.Qty), spareBefore,
            spare.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value));
        return moves;
    }

    /// <summary>Gate distance, with unreachable sources sorted last rather than dropped — a long
    /// haul is still an answer, and pretending the material is not there is not.</summary>
    private static int Distance(
        Dictionary<int, int> distances, Dictionary<long, int> systems, long station)
    {
        var sys = systems.GetValueOrDefault(station);
        if (sys == 0) return int.MaxValue - 1;
        return distances.TryGetValue(sys, out var d) ? d : int.MaxValue - 1;
    }

    /// <summary>
    /// Spare stock with nowhere to be, sent to the station that collects its group.
    ///
    /// <para>Only what no station wants. Capital parts belong at the capital shipyard once every
    /// waiting job is served, not instead of serving them.</para>
    /// </summary>
    private List<Move> SurplusMoves(
        Dictionary<int, (long Station, string Group)> homes,
        Dictionary<(long Station, int TypeId), Want> want,
        Dictionary<(long Station, int TypeId), long> stock,
        Dictionary<(long Station, int TypeId), long> toHandOver)
    {
        var moves = new List<Move>();
        if (homes.Count == 0) return moves;

        var surplusBand = settings.SurplusBandPercent / 100.0;

        // Demand still *unmet* for each type anywhere, rather than demand at all. Every station
        // level now registers its target, so "is any of this wanted" would be true for every type
        // a level covers and surplus would never sweep again. What matters is whether somewhere is
        // actually short: once every station holds what it should, the rest is genuinely spare.
        var unmet = new Dictionary<int, long>();
        foreach (var (key, w) in want)
        {
            var short_ = w.Qty - stock.GetValueOrDefault(key);
            if (short_ > 0) unmet[key.TypeId] = unmet.GetValueOrDefault(key.TypeId) + short_;
        }

        foreach (var ((station, typeId), qty) in stock.OrderBy(s => s.Key.Station).ThenBy(s => s.Key.TypeId))
        {
            if (station < 0) continue;   // a pilot's hold: only ever sent where it is wanted
            if (!homes.TryGetValue(typeId, out var home)) continue;
            if (station == home.Station) continue;
            if (unmet.GetValueOrDefault(typeId) > 0) continue;

            // Only what this station holds above its own level. Sweeping the lot would empty a
            // station that has been told to keep some of this, which is the same mistake the
            // spare calculation makes if a level is not registered.
            var mine = want.GetValueOrDefault((station, typeId));
            var free = qty - toHandOver.GetValueOrDefault((station, typeId)) - (mine?.Qty ?? 0);
            if (free <= 0) continue;

            // And not until it is over by enough to be worth the trip, for the same reason the
            // restock side has a band: a station a few units above its level should be left
            // alone rather than trickling them away one refresh at a time. Draining still goes
            // back to the level, so crossing the band once actually resolves it.
            if (mine is { Level: > 0 } && free <= mine.Level * surplusBand) continue;

            moves.Add(new Move(station, home.Station, typeId, free, HaulReason.Surplus));
        }

        return moves;
    }

    private static async Task<Dictionary<int, (long Station, string Group)>> SurplusHomesAsync(
        AppDbContext db, CancellationToken ct)
    {
        var levels = await db.WorklistStationLevels.AsNoTracking()
            .Where(l => l.Enabled && l.AcceptsSurplus).ToListAsync(ct);
        if (levels.Count == 0) return [];

        var groups = await db.InvLevelGroups.AsNoTracking()
            .Where(g => levels.Select(l => l.GroupId).Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => g.Name, ct);

        var homes = new Dictionary<int, (long, string)>();

        // Lowest row id wins if two stations claim the same group's surplus, so the answer is
        // stable rather than whichever row was read first.
        foreach (var level in levels.OrderBy(l => l.Id))
        {
            var items = await db.InvLevelItems.AsNoTracking()
                .Where(i => i.GroupId == level.GroupId).Select(i => i.TypeId).ToListAsync(ct);
            foreach (var typeId in items)
                homes.TryAdd(typeId, (level.LocationId, groups.GetValueOrDefault(level.GroupId, "")));
        }

        return homes;
    }

    /// <summary>
    /// What the plan needs to tell a blueprint copy from an original: see <see cref="At"/>.
    /// </summary>
    private sealed record PrintFacts(HashSet<int> PrintIds, HashSet<int> OwnsOriginal, HashSet<(long Site, int TypeId)> OriginalAt)
    {
        /// <summary>
        /// Whether the blueprint wanted at <paramref name="to"/> is a copy or an original.
        ///
        /// <para>⚠️ The plan moves a TYPE: stock is counted by type at a station, originals and
        /// copies alike. What is wanted at the far end says which: copies for invention, and a print
        /// a build consumes (a copy bought by the run) are copies; a print a build runs on is an
        /// original where one is owned. Anything else — stock going home, an original kept at the
        /// copy lab — is an original where one stands free at <paramref name="from"/>, else a
        /// copy. Not a blueprint, or a reaction formula (always an original): None.</para>
        /// </summary>
        public PrintKind At(Dictionary<(long Station, int TypeId), List<NeedDriver>> drivers, long to, int typeId, long from)
        {
            if (!PrintIds.Contains(typeId)) return PrintKind.None;
            var kinds = drivers.GetValueOrDefault((to, typeId))?.Select(d => d.DriverKind).ToHashSet() ?? [];
            if (kinds.Contains(NeedDriverKind.CopiesForInvention) || kinds.Contains(NeedDriverKind.Build)) return PrintKind.Copy;
            if (kinds.Contains(NeedDriverKind.BlueprintFor))
                return OwnsOriginal.Contains(typeId) ? PrintKind.Original : PrintKind.Copy;
            return OriginalAt.Contains((from, typeId)) ? PrintKind.Original : PrintKind.Copy;
        }

        /// <summary>A build that is itself a blueprint — a T2 print invented — makes copies.</summary>
        public PrintKind OfBuild(int driverTypeId) => PrintIds.Contains(driverTypeId) ? PrintKind.Copy : PrintKind.None;
    }

    private async Task<PrintFacts> PrintFactsAsync(ProductionContext ctx, CancellationToken ct)
    {
        var formulas = ctx.BpProducts.Where(p => p.Activity == "reaction").Select(p => p.TypeId).ToHashSet();
        var owners   = await assignment.PrintOwnershipAsync(settings.IncludeNonPersonalCorps, ct);
        var prints   = await blueprints.LoadAllAsync(ct);
        return new PrintFacts(
            ctx.BpTypeIds.Where(id => !formulas.Contains(id)).ToHashSet(),
            prints.Where(p => p.IsOriginal && owners.Owns(p)).Select(p => p.TypeId).ToHashSet(),
            prints.Where(p => p.IsOriginal && !p.LockedInJob && owners.Owns(p)).Select(p => (p.LocationId, p.TypeId)).ToHashSet());
    }

    // ── Output ────────────────────────────────────────────────────────────────

    private List<WorklistItem> Tasks(
        List<Move> moves, Dictionary<int, string> names, Dictionary<long, string> places,
        Dictionary<(long Station, int TypeId), List<NeedDriver>> drivers,
        Dictionary<int, string> driverNames,
        Dictionary<(long From, long To), Trip> trips,
        Dictionary<int, double> volumes,
        Func<int, IEnumerable<long>, IReadOnlyDictionary<(long Station, int TypeId), long>, List<WorklistLine>> missingAfter,
        Func<long, int, long, bool> shortBefore, Func<long, int, long, PrintKind> printAt)
    {
        var items = new List<WorklistItem>();

        foreach (var run in moves
                     .Where(m => m.From != m.To && m.Qty > 0)
                     .GroupBy(m => (m.From, m.To))
                     .OrderBy(g => g.Key.From).ThenBy(g => g.Key.To))
        {
            // ⚠️ A service's trip too big for one contract is still one task, with its lines marked
            // by contract. A task per contract counted one errand several times over, and each said
            // it freed the same sixty jobs, since what a load frees is decided by the whole trip.
            List<List<Move>> split = trips.GetValueOrDefault(run.Key) is { Method: HaulMethod.Service, ContractM3: > 0 } t
                ? Contracts([.. run], volumes, t.ContractM3)
                : [[.. run]];
            var parts = split.Count;

            var cargo  = run.GroupBy(m => m.TypeId)
                            .Select(g => (TypeId: g.Key, Qty: g.Sum(x => x.Qty), Print: printAt(g.First().FinalTo, g.Key, g.First().From)))
                            .OrderByDescending(x => x.Qty)
                            .ToList();
            var reason = run.Min(m => m.Reason);   // the best cargo sets the worth of the run

            var trip = trips.GetValueOrDefault(run.Key);
            var from = places.GetValueOrDefault(run.Key.From, string.Format(WorklistText.LocationWithId, run.Key.From));
            var to   = places.GetValueOrDefault(run.Key.To,   string.Format(WorklistText.LocationWithId, run.Key.To));

            // What asked for this cargo at the destination. The planner recorded it when the need
            // was raised — see the note on Need — because by the time a want is a number the build
            // that asked for it is gone, and a total cannot say who wanted it.
            //
            // ⚠️ Products, not worklist rows. A driver is a build the worklist is SUGGESTING; it
            // may never have become a row of its own, which is exactly the case the expansion was
            // silent about. WorklistService replaces any of these it can match to a real stopped
            // job, because that one can say whether this load actually starts it.
            //
            // A trip stopping short at a staging or drop-off station is still for the jobs at the
            // stations past it: each line's own end.
            //
            // Each with what it would still lack at its station once this cargo is down, fewest
            // first: the ones this trip all but starts lead.
            var tripDrop = run.GroupBy(m => (m.FinalTo, m.TypeId))
                .ToDictionary(g => (Station: g.Key.FinalTo, g.Key.TypeId), g => g.Sum(m => m.Qty));
            //
            // Only builds short of something this trip brings: enough of it there already, and it is
            // not what the build waits on. Nothing left missing once it is down, and the build
            // starts on arrival.
            var wanters = run.Select(m => (m.FinalTo, m.TypeId)).Distinct()
                .SelectMany(k => drivers.GetValueOrDefault(k, [])
                    .Where(d => shortBefore(k.FinalTo, k.TypeId, d.Qty))
                    .Select(d => (Station: k.FinalTo, Driver: d)))
                .Where(x => x.Driver.DriverTypeId > 0)
                .GroupBy(x => x.Driver.DriverTypeId)
                .Select(g => (g, Missing: missingAfter(g.Key, g.Select(x => x.Station), tripDrop)))
                .Select(x => new WorklistWaitingJob(
                    Key:   "",
                    Title: driverNames.GetValueOrDefault(x.g.Key, string.Format(WorklistText.TypeWithId, x.g.Key)),
                    TypeId:   x.g.Key,
                    TypeName: driverNames.GetValueOrDefault(x.g.Key, string.Format(WorklistText.TypeWithId, x.g.Key)),
                    Unblocked:    x.Missing.Count == 0,
                    StillShortOf: [],
                    WantsUnits:   x.g.Sum(y => y.Driver.Qty),
                    Units:        x.g.Max(y => y.Driver.Units),
                    Missing:      x.Missing,
                    // A build that is itself a blueprint — a T2 print invented — makes copies.
                    Print:        printAt(0, x.g.Key, 0) == PrintKind.None ? PrintKind.None : PrintKind.Copy))
                .OrderBy(w => w.MissingLines.Count)
                .ThenByDescending(w => w.WantsUnits)
                .ToList();

            items.Add(new WorklistItem
            {
                // Keyed on the pair, not the cargo: it is one trip, and a key that changed as
                // items were added or removed would reset its age every refresh.
                Key          = $"haul:{run.Key.From}:{run.Key.To}",
                Source       = Id,
                Kind         = WorklistKind.Haul,
                Title        = parts > 1 ? string.Format(WorklistText.HaulTitleItemsContracts, cargo.Count, parts)
                             // One item: its name, as the loop's are.
                             : cargo.Count == 1 ? PrintLabel.Name(cargo[0].TypeId, names.GetValueOrDefault(cargo[0].TypeId, string.Format(WorklistText.TypeWithId, cargo[0].TypeId)), cargo[0].Print)
                             : string.Format(WorklistText.HaulTitleItems, cargo.Count),
                // The manifest lives on the row's own lines now. Repeating four of them here and
                // hiding the rest behind "and 9 more" was a worse answer to the same question.
                Detail       = Because(reason) + Onward(run.Select(m => m.FinalTo).Where(t => t != run.Key.To).Distinct(), places),
                Readiness    = WorklistReadiness.Ready,
                LocationId      = run.Key.From,
                LocationName    = from,
                DestinationId   = run.Key.To,
                DestinationName = to,
                // The lane's lead pilot, so a haul shows under whoever flies it — and is no longer
                // hidden by a character filter for want of anyone's name on it.
                CharacterId     = trip?.PilotId ?? 0,
                CharacterName   = trip?.PilotName ?? "",
                Lane            = trip?.Lane ?? HaulLane.LongDistance,
                HaulJumps       = trip?.Jumps ?? -1,
                HaulMethod      = trip?.Method ?? HaulMethod.Service,
                HaulShipTypeId  = trip?.ShipTypeId ?? 0,
                HaulShipName    = trip?.ShipName ?? "",
                HaulCapacity    = trip?.Capacity ?? 0,
                HaulPilots      = trip?.Pilots ?? 0,
                Lines        = parts > 1
                    ? [.. split.SelectMany((contract, n) => contract
                          .GroupBy(m => m.TypeId)
                          .OrderByDescending(g => g.Sum(m => m.Qty))
                          .Select(g => new WorklistLine(
                              g.Key,
                              names.GetValueOrDefault(g.Key, string.Format(WorklistText.TypeWithId, g.Key)),
                              g.Sum(m => m.Qty))
                              { Print = printAt(g.First().FinalTo, g.Key, g.First().From), Contract = n + 1 }))]
                    : [.. cargo.Select(c => new WorklistLine(
                          c.TypeId,
                          names.GetValueOrDefault(c.TypeId, string.Format(WorklistText.TypeWithId, c.TypeId)),
                          c.Qty) { Print = c.Print })],
                Print        = cargo[0].Print,
                Landings     = [.. tripDrop.Select(kv => new WorklistDelivered(kv.Key.Station, kv.Key.TypeId, kv.Value))],
                WaitingJobs  = wanters,
                TypeId       = cargo[0].TypeId,
                TypeName     = names.GetValueOrDefault(cargo[0].TypeId, ""),
                // A run is worth its best cargo, and that now includes whose order the cargo
                // serves: a trip carrying material for the order due first outranks one carrying
                // material for the order due next month, though both are Unblocking.
                //
                // ⚠️ Job material ranks WITH the work it is for, not above it. Whether this load
                // actually starts a stopped job is decided after every generator has run — see
                // PromoteUnblockingHauls — and only that earns HaulUnblocking. Stamped here, it
                // put every pre-positioning trip for a suggested build level with the few that
                // restart something.
                Priority     = Math.Max(
                    run.Max(m => m.Priority),
                    reason switch
                    {
                        HaulReason.Unblocking => WorklistPriority.HaulForWork,
                        HaulReason.Restock    => WorklistPriority.HaulRestock,
                        HaulReason.Refine     => WorklistPriority.HaulToRefine,
                        _                     => WorklistPriority.HaulSurplus,
                    }),
            });
        }

        return items;
    }

    /// <summary>
    /// A service's trip as the contracts it takes, none holding more than <paramref name="most"/>
    /// m³: the cargo that matters most first, so the first contract made carries it, and a line
    /// that does not fit whole cut where the contract fills.
    ///
    /// <para>Filled in turn rather than packed: as few contracts as the volume allows, and the
    /// same cargo in the same contract on every refresh. An item bigger than a contract on its
    /// own — which no service would take — goes alone, whole, last, for the reader to see.</para>
    /// </summary>
    private static List<List<Move>> Contracts(List<Move> run, IReadOnlyDictionary<int, double> volumes, double most)
    {
        var lines = run
            .GroupBy(m => m.TypeId)
            .Select(g => (TypeId: g.Key, Moves: g.ToList(), Unit: volumes.GetValueOrDefault(g.Key),
                          Reason: g.Min(m => m.Reason), Priority: g.Max(m => m.Priority), Qty: g.Sum(m => m.Qty)))
            .OrderBy(l => l.Reason).ThenByDescending(l => l.Priority)
            .ThenByDescending(l => l.Qty * l.Unit).ThenBy(l => l.TypeId)
            .ToList();
        if (lines.Sum(l => l.Qty * l.Unit) <= most) return [run];

        var parts = new List<List<Move>> { new() };
        var alone = new List<List<Move>>();
        var room  = most;
        foreach (var line in lines)
        {
            if (line.Unit > most) { alone.Add(line.Moves); continue; }
            foreach (var m in line.Moves)
            {
                var left = m.Qty;
                while (left > 0)
                {
                    // ⚠️ The epsilon: 350,000 m³ of 0.01 m³ items is a whole number of them, which
                    // a floating-point quotient can land a hair under.
                    var fits = line.Unit <= 0 ? left : Math.Min(left, (long)Math.Floor(room / line.Unit + 1e-9));
                    if (fits <= 0)
                    {
                        parts.Add([]);
                        room = most;
                        continue;
                    }
                    parts[^1].Add(m with { Qty = fits });
                    room -= fits * line.Unit;
                    left -= fits;
                }
            }
        }
        return [.. parts.Where(p => p.Count > 0), .. alone];
    }

    /// <summary>Where a trip that stops short goes on to, as a sentence after its reason; empty
    /// for a trip that goes all the way.</summary>
    private static string Onward(IEnumerable<long> beyond, Dictionary<long, string> places)
    {
        var names = beyond
            .Select(id => places.GetValueOrDefault(id, string.Format(WorklistText.LocationWithId, id)))
            .OrderBy(n => n, StringComparer.CurrentCulture)
            .ToList();
        if (names.Count == 0) return "";
        var list = names.Count <= 3
            ? string.Join(", ", names)
            : string.Format(WorklistText.HaulOnwardMore, string.Join(", ", names.Take(3)), names.Count - 3);
        return " " + string.Format(WorklistText.HaulOnwardTo, list);
    }

    private static string Because(HaulReason r) => r switch
    {
        HaulReason.Unblocking => WorklistText.HaulWhyForWork,
        HaulReason.Restock    => WorklistText.HaulWhyRestock,
        HaulReason.Refine     => WorklistText.HaulWhyRefine,
        _                     => WorklistText.HaulWhySurplus,
    };

    /// <summary>Structure names carry their system already; the title only needs the tail.</summary>
    private static string Short(string place)
    {
        var dash = place.IndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 ? place[(dash + 3)..] : place;
    }

    // ── Lookups ───────────────────────────────────────────────────────────────

    private async Task<HashSet<long>?> ScopeAsync(AppDbContext db, CancellationToken ct)
    {
        var scope = await InvLevelService.ResolveScopeFilterAsync(
            db, settings.IndustryScope, settings.IndustryScopeId, ct);
        if (scope is not null)
            scope.UnionWith(await db.WorklistIndyScopeStations.AsNoTracking()
                .Select(s => s.LocationId).ToListAsync(ct));
        return scope;
    }

    private static async Task<Dictionary<int, string>> NamesAsync(
        AppDbContext db, List<int> typeIds, CancellationToken ct) =>
        await db.SdeTypes.AsNoTracking()
            .Where(t => typeIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

    /// <summary>Station or structure id to the system it sits in, for ranking sources.</summary>
    private static async Task<Dictionary<long, int>> SystemsAsync(AppDbContext db, CancellationToken ct)
    {
        var map = (await db.SdeStations.AsNoTracking()
                .Select(s => new { Id = (long)s.StationId, s.SolarSystemId })
                .ToListAsync(ct))
            .ToDictionary(s => s.Id, s => s.SolarSystemId);

        // The same three structure sources AssetLocations resolves an asset's system from, in the
        // same order of preference, so a haul is ranked by the same geography the stock is filed
        // under. Structures first: it is the one that can hold a place ESI never gave us.
        foreach (var s in await db.Structures.AsNoTracking()
                     .Where(s => s.SolarSystemId != 0)
                     .Select(s => new { s.StructureId, s.SolarSystemId }).ToListAsync(ct))
            map[s.StructureId] = s.SolarSystemId;

        foreach (var s in await db.EsiStructureNames.AsNoTracking()
                     .Where(s => s.SolarSystemId != 0)
                     .Select(s => new { s.StructureId, s.SolarSystemId }).ToListAsync(ct))
            map.TryAdd(s.StructureId, s.SolarSystemId);

        foreach (var s in await db.EsiCorpStructures.AsNoTracking()
                     .Where(s => s.SystemId != 0)
                     .Select(s => new { s.StructureId, s.SystemId }).ToListAsync(ct))
            map.TryAdd(s.StructureId, s.SystemId);

        // Assets in space report the solar system itself as their root, so a system is its own
        // location. Without this they rank as unreachable and sort behind every real station.
        foreach (var id in await db.SdeSolarSystems.AsNoTracking()
                     .Select(s => s.SolarSystemId).ToListAsync(ct))
            map.TryAdd(id, id);

        return map;
    }

    /// <summary>Places as the screen names them. Only ever text — a haul's two ends and a need's
    /// station, with Station Needs grouping and sorting on what it shows; trips and needs are
    /// keyed on the ids.</summary>
    private static async Task<Dictionary<long, string>> PlaceNamesAsync(
        AppDbContext db, CancellationToken ct)
    {
        var map = (await db.SdeStations.AsNoTracking()
                .Select(s => new { Id = (long)s.StationId, s.Name }).ToListAsync(ct))
            .ToDictionary(s => s.Id, s => SdeNames.Station(s.Id, s.Name));

        foreach (var s in await db.EsiStructureNames.AsNoTracking()
                     .Where(s => s.Name != "")
                     .Select(s => new { s.StructureId, s.Name }).ToListAsync(ct))
            map[s.StructureId] = s.Name;

        // Anything in space — an anchored container, a ship left on grid — roots to the system
        // rather than a station. Saying "in space" beats printing a bare id, and it tells the
        // reader why the pickup has no station name. Already a sentence in the interface
        // language, so the system is named in it too.
        foreach (var s in await db.SdeSolarSystems.AsNoTracking()
                     .Select(s => new { s.SolarSystemId, s.Name }).ToListAsync(ct))
            map.TryAdd(s.SolarSystemId, string.Format(WorklistText.PlaceInSpace, SdeNames.SolarSystem(s.SolarSystemId, s.Name)));

        return map;
    }
}
