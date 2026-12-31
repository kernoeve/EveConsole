using EveConsole.Localization;

namespace EveConsole.Services.Worklist;

/// <summary>
/// Whether the player can act on an item right now.
///
/// This is the reason the tool exists: the cost being paid today is logging in to do something
/// and only then discovering the inputs are three jumps away. An item that cannot say whether
/// it is actionable has not solved anything.
/// </summary>
public enum WorklistReadiness
{
    /// <summary>Log in and do it.</summary>
    Ready,

    /// <summary>Something has to happen first, named in <see cref="WorklistItem.BlockedBy"/>.</summary>
    Blocked,

    /// <summary>Only time stands in the way — a job finishing, an order expiring.</summary>
    Waiting,
}

/// <summary>
/// What kind of doing a task is, independent of which generator raised it.
///
/// <para>Separated from the description so the list can be scanned by activity. Five sources
/// between them produced eight different verbs for four actual kinds of work — "Run job" and
/// "Start job" are both a job, "Place buy order", "Increase buy order", "Raise bid" and "Acquire
/// BPO/BPC" are all buying — and reading the kind out of prose is work the reader should not have
/// to do.</para>
/// </summary>
/// <summary>
/// ⚠️ Order matters: <see cref="WorklistItem.Kind"/>'s ordinal is what groups sort by, so this
/// reads top to bottom as the list does. Refining and decompressing sit next to hauling because
/// they are the same sort of errand — material you already own, in the wrong form rather than the
/// wrong place.
/// </summary>
/// <para>Transfer is beside Haul: the item is at the right station already, held by the wrong owner,
/// a character or corporation that the one who needs it can't take it from.</para>
public enum WorklistKind { Buy, Haul, Transfer, Refine, Decompress, Job, CorpProject, AssetSafety, SkillQueue, Pi, Structure }

/// <summary>What stops a task now, which is what the summary at the top of the list divides by.</summary>
public enum WorklistStop { None, NoSlot, NotDue, Materials, PrintsInUse, NoPrintHere, Other }

/// <summary>
/// One item on a task that moves or acquires several things at once.
///
/// <para><see cref="Volume"/> and <see cref="Value"/> are filled in by
/// <c>WorklistService.ApplyVolumeAsync</c> off the same single price and volume lookup the task's
/// own totals come from — a generator that priced its own lines would be a second opinion about
/// the same numbers, and the manifest's figures have to add up to the row's.</para>
/// </summary>
/// <summary>
/// One material a job could not get enough of.
/// </summary>
/// <param name="MustBuy">⚠️ The whole distinction this tab turns on. True means none is owned
/// anywhere — a purchase or a build. False means it exists and is somewhere else, which is a
/// hauling problem wearing a shortage's clothes, and treating the two alike would send somebody
/// shopping for material already sitting in their own hangar.</param>
/// <param name="Short">How many more this job needed than it could get.</param>
/// <param name="Wanted">How many the job needed in total, which is what makes a shortfall
/// legible: three short of four is a different situation from three short of thirty thousand.</param>
public sealed record WorklistShortage(
    int TypeId, string TypeName, long Short, long Wanted, bool MustBuy)
{
    /// <summary>A print short here is a copy bought by the run: see <see cref="PrintLabel"/>.</summary>
    public PrintKind Print { get; init; }
}

/// <summary>
/// One stopped job that is waiting on something a haul is carrying.
/// </summary>
/// <param name="Unblocked">⚠️ True only when this haul covers EVERYTHING the job is short of.
/// A job short of three things is not restarted by a delivery of one of them, however much of it
/// arrives — which is what "restarts N jobs" claimed, and what checking the jobs behind the number
/// kept disproving.</param>
/// <param name="StillShortOf">What it would go on waiting for once this haul lands, not counting
/// anything the haul is carrying. Empty when the only thing in its way is the queue.</param>
/// <param name="WithOtherLoops">Not started by this loop alone, but by it and the other pilots'
/// loops in the same system together: what it lacks here, one of them drops.</param>
/// <param name="ByLoop">Judged against an in-system loop's whole run — everything every stop puts
/// down — so it starts when the loop is done rather than when one load lands.</param>
/// <param name="Missing">On a planned build: what its station would still lack of each thing the
/// build needs there once this cargo is down, this cargo's own items included where the drop does
/// not cover them — how many, and their m³.</param>
public sealed record WorklistWaitingJob(
    string Key, string Title, int TypeId, string TypeName,
    bool Unblocked, IReadOnlyList<string> StillShortOf,
    long WantsUnits = 0, bool WithOtherLoops = false, bool ByLoop = false,
    IReadOnlyList<WorklistLine>? Missing = null, PrintKind Print = PrintKind.None,
    long Units = 0, bool ThenNoSlot = false, bool ThenNoPrint = false)
{
    public IReadOnlyList<WorklistLine> MissingLines => Missing ?? [];

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EveConsole.Services.EntityNavigator.Instance.Item(TypeId);

    /// <summary>
    /// What this delivery does for the job, in the fewest words that are true.
    ///
    /// <para>⚠️ Every case is stated. A tick on the ones this restarts and a blank on the rest
    /// would read as "checked" and "not checked", when the blank is the more important finding:
    /// the job is waiting on this crate AND on something else, so the trip will not start it.</para>
    /// </summary>
    public string StatusText =>
        ThenNoSlot                ? WorklistText.WaitThenNoSlot
        : ThenNoPrint             ? WorklistText.WaitThenNoPrint
        : Unblocked               ? (ByLoop ? WorklistText.WaitStartsAfterLoop : WorklistText.WaitStartsOnArrival)
        : WithOtherLoops          ? WorklistText.WaitStartsWithOtherLoop
        // ⚠️ How many different things it still lacks, not how many units it wants. "Wants 14,938"
        // added up everything on the trip it asked for, minerals and parts alike, and said nothing
        // about whether the drop is the last thing it is waiting on.
        : IsPlanned               ? (MissingLines.Count == 0
                                        ? WorklistText.WaitNothingElseMissing
                                        : Plurals.Format(WorklistText.ResourceManager, nameof(WorklistText.WaitNeedsMoreOther),
                                                         MissingLines.Count))
        // Counted off the same list the tooltip on it shows, this cargo's items included where
        // the drop does not cover them: "also short of" left those out of the count.
        //
        // ⚠️ Never "queued behind another job". A job's shortages are already what is left once
        // the jobs planned before it have taken their share, so what it lacks can always be named
        // — and the label went on any job with nothing recorded, an Avatar waiting on a dozen
        // parts included, with nothing queued about it.
        : Plurals.Format(WorklistText.ResourceManager, nameof(WorklistText.WaitNeedsMoreOther),
                         Math.Max(MissingLines.Count, StillShortOf.Count));

    /// <summary>
    /// ⚠️ A planned build rather than a stopped worklist row — the planner recorded it as the
    /// reason for the trip, but it never became a task of its own, so nothing can be said about
    /// whether this load starts it. Listing it anyway is the point: the row's own tooltip says
    /// jobs are waiting on this, and these are them.
    /// </summary>
    public bool IsPlanned => Key.Length == 0;

    public string StatusTip =>
        IsPlanned ? WorklistText.WaitTipPlanned
        : Unblocked ? (ByLoop ? WorklistText.WaitTipStartsAfterLoop : WorklistText.WaitTipStarts)
        : (StillShortOf.Count > 6
              ? string.Format(WorklistText.WaitTipStillShortMore,
                              string.Join(CommonText.ListSeparator, StillShortOf.Take(6)), StillShortOf.Count - 6)
              : string.Format(WorklistText.WaitTipStillShort, string.Join(CommonText.ListSeparator, StillShortOf)))
          ;

}

/// <summary>Output of a finished job: what, how much, and the facility it lands in.</summary>
public sealed record WorklistDelivered(long Site, int TypeId, long Units);

/// <summary>One material a stopped job wants: how much for the whole row, and how much is at its
/// site after the jobs that can really start.</summary>
public sealed record WorklistBillLine(int TypeId, string TypeName, long Wanted, long Here)
{
    public PrintKind Print { get; init; }
}

/// <summary>One planet of a Planetary Industry visit: what to do there, and the goods.</summary>
/// <param name="WhatToDo">In sentences, most urgent first.</param>
public sealed record WorklistPlanet(int PlanetId, string Name, string WhatToDo,
                                    IReadOnlyList<WorklistLine> TakeOff, IReadOnlyList<WorklistLine> Bring);

public sealed record WorklistLine(int TypeId, string TypeName, long Quantity)
{
    /// <summary>Where this line is and who has it, when its task is on no one station or pilot: a
    /// delivery's output.</summary>
    public string Place { get; init; } = "";

    /// <summary>Which contract of a courier trip this goes in, from one. Zero on anything else.</summary>
    public int Contract { get; init; }

    /// <summary>A blueprint's kind, for its picture and its name's suffix: see <see cref="PrintLabel"/>.</summary>
    public PrintKind Print { get; init; }

    public double Volume { get; init; }
    public double Value  { get; init; }

    /// <summary>Blank rather than "0 ISK" when unpriced: a manifest line whose type has no price
    /// on file is not worth nothing, it is worth an amount nobody has quoted.</summary>
    public string ValueText  => Value  > 0 ? IskText.Short(Value) : "";
    public string VolumeText => Volume > 0 ? M3(Volume) : "";

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EveConsole.Services.EntityNavigator.Instance.Item(TypeId);

    private static string M3(double v) => v >= 1_000_000 ? $"{v / 1_000_000:N1}M m³"
                                        : v >= 1_000     ? $"{v / 1_000:N0}k m³"
                                        : $"{v:N0} m³";
}

/// <summary>One item handled at a loop stop, and the other end of its trip: where it is going
/// for a pick-up, where it came from for a drop-off.</summary>
public sealed record WorklistStopLine(int TypeId, string TypeName, long Quantity, double Volume,
                                      long OtherId, string OtherName)
{
    /// <summary>A blueprint's kind, for its picture and its name's suffix: see <see cref="PrintLabel"/>.</summary>
    public PrintKind Print { get; init; }

    /// <summary>What it is worth, at the prices the rest of the list uses; 0 when unpriced.</summary>
    public double Value { get; init; }

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EveConsole.Services.EntityNavigator.Instance.Item(TypeId);
}

/// <summary>
/// One stop on an in-system loop, in the order to fly it: what comes off, then what goes on.
/// </summary>
/// <param name="TurnBefore">Getting here meant undocking away from it and turning round first.</param>
public sealed record WorklistHaulStop(long StationId, string StationName, bool TurnBefore,
                                      IReadOnlyList<WorklistStopLine> DropOff,
                                      IReadOnlyList<WorklistStopLine> PickUp);

/// <summary>What of a transfer is in the hold of the ship its pilot is flying, for the pass that
/// takes off what a haul puts down out of it: see <see cref="TransferGenerator.WithoutCarried"/>.</summary>
/// <param name="DetailWithout">The task's detail with no word of a hold.</param>
/// <param name="OtherShips">Some of it is in the hold of another of the pilot's ships too.</param>
internal sealed record TransferHold(long PilotId, IReadOnlyDictionary<int, long> Units, string ToName,
                                    string DetailWithout, bool OtherShips);

/// <summary>
/// One suggested piece of work.
///
/// Never stored. Every refresh regenerates the whole list from live data, so an item stops
/// appearing the moment its condition clears — that is the completion mechanism, and it means
/// there is no task state to drift out of step with the game.
///
/// <para><see cref="Key"/> carries the weight of that design. It must be derived purely from
/// what the item is about, so the same suggestion produces the same key on every refresh;
/// snoozing and "how long has this been sitting here" are both keyed off it. Anything varying
/// per run — a timestamp, a row id, a quantity that drifts — must stay out of it.</para>
/// </summary>
public sealed record WorklistItem
{
    /// <summary>Stable across refreshes. See the note on the type.</summary>
    public required string Key { get; init; }

    /// <summary>Which generator produced this, for grouping and filtering.</summary>
    public required string Source { get; init; }

    /// <summary>What sort of doing this is. Shown in its own column, so the title need not
    /// repeat it — "Run job — 40 × Capital Cargo Bay" becomes Job / "40 × Capital Cargo Bay".</summary>
    public required WorklistKind Kind { get; init; }

    public required string Title  { get; init; }

    /// <summary>The specifics — quantity, price, how far off it is.</summary>
    public string Detail { get => ItemRef.Plain(_detail); init => _detail = value; }
    private readonly string _detail = "";

    /// <summary><see cref="Detail"/> with the items its writer marked (see <see cref="ItemRef"/>),
    /// for the tooltip, and for a pass adding to it, which must not lose them.</summary>
    public string MarkedDetail => _detail;

    public WorklistReadiness Readiness { get; init; } = WorklistReadiness.Ready;

    /// <summary>What is in the way. Only meaningful when not <see cref="WorklistReadiness.Ready"/>.</summary>
    public string BlockedBy { get => ItemRef.Plain(_blockedBy); init => _blockedBy = value; }
    private readonly string _blockedBy = "";

    /// <summary><see cref="BlockedBy"/> with its items marked: see <see cref="MarkedDetail"/>.</summary>
    public string MarkedBlockedBy => _blockedBy;

    /// <summary>
    /// Blocked specifically because no blueprint is free — not for want of material, a character,
    /// or anything else.
    ///
    /// <para>⚠️ A flag rather than a reading of <see cref="BlockedBy"/>. That text is written for
    /// a person and gets reworded; anything counting print shortages by matching words in it would
    /// go quietly wrong the first time one of them changed, and a bottleneck report that silently
    /// counts nothing is worse than one that is absent.</para>
    /// </summary>
    public bool BlockedByPrint { get; init; }

    /// <summary>
    /// Of those, no usable print at the site at all, rather than every one there in use: one is
    /// answered by moving or buying a print, the other only by waiting or owning more.
    /// </summary>
    public bool PrintMissing { get; init; }

    /// <summary>What stops this now. A wait with no slot pool is a wait for a time, not a slot.</summary>
    public WorklistStop Stop => Readiness switch
    {
        WorklistReadiness.Ready   => WorklistStop.None,
        WorklistReadiness.Waiting => Pool is null ? WorklistStop.NotDue : WorklistStop.NoSlot,
        _ => BlockedByPrint       ? PrintMissing ? WorklistStop.NoPrintHere : WorklistStop.PrintsInUse
           : Shortages.Count > 0  ? WorklistStop.Materials
           :                        WorklistStop.Other,
    };

    /// <summary>
    /// What this job is short of, itemised.
    ///
    /// <para>⚠️ Structured rather than read back out of <see cref="BlockedBy"/>. The generator
    /// already knows exactly which materials fell short and whether each is owned elsewhere or not
    /// owned at all — it then flattens all of it into a sentence, and everything downstream that
    /// wanted the detail had to parse prose or go without.</para>
    /// </summary>
    public IReadOnlyList<WorklistShortage> Shortages { get; init; } = [];

    /// <summary>Runs on a job row.</summary>
    public int Runs { get; init; }

    /// <summary>
    /// Everything a job stopped for materials wants, short or not, for working out how many of its
    /// runs a load would start: see <see cref="ArrivalPlan"/>.
    /// </summary>
    public IReadOnlyList<WorklistBillLine> Bill { get; init; } = [];

    /// <summary>A slot and a print were there for this job when it was planned: only its materials
    /// stop it.</summary>
    public bool HasSlot { get; init; }

    /// <summary>With its materials here it would still want a print, there being a slot for it.</summary>
    public bool ThenNeedsPrint { get; init; }

    /// <summary>
    /// Where a haul's cargo ends up, which is not always where the trip stops: cargo landed at a
    /// staging station is still for the jobs past it. Empty means <see cref="Deliveries"/>.
    /// </summary>
    public IReadOnlyList<WorklistDelivered> Landings { get; init; } = [];

    /// <summary>
    /// The stopped jobs waiting on something this haul carries, and whether it finishes their wait.
    ///
    /// <para>⚠️ Both, because they are different facts and only one of them is a promise. A haul
    /// bringing one of the three things a job is short of is genuinely relevant to that job — it is
    /// worth seeing on the row — but it does not restart it, and a list that showed only the count
    /// could not tell those apart.</para>
    /// </summary>
    public IReadOnlyList<WorklistWaitingJob> WaitingJobs { get; init; } = [];

    /// <summary>
    /// Stopped jobs this task would restart, where the task is not itself a job.
    ///
    /// <para>⚠️ A haul is worth what it unblocks, and nothing in a haul knows that: the
    /// logistics generator sees a shortfall at a station, not the four jobs standing idle
    /// for want of the same crate. Filled in after every generator has run, by the one place
    /// that can see both halves.</para>
    /// </summary>
    public int Unblocks { get; init; }

    /// <summary>
    /// Where the planner reached this, counting from one.
    ///
    /// <para>⚠️ The whole point of ranking work by what it unblocks was invisible without
    /// this. The picker walks items in value order, but nothing it decided reached the row:
    /// the list sorted on priority and then, with every blocked reaction tied on priority,
    /// fell through to the TITLE. So the reader saw the plan in alphabetical order, and the
    /// job the planner actually chose sat forty rows below one it had ranked last.</para>
    ///
    /// <para>Zero on everything not planned in an ordered pass, which sorts last.</para>
    /// </summary>
    public int PlanSequence { get; init; }

    /// <summary>TEMPORARY — the sort keys the planner used, so the order can be audited on
    /// screen instead of reasoned about. Remove with the diagnostic columns.</summary>
    public int    SortPriority     { get; init; }
    public int    SortBlockedFinal { get; init; }
    public int    SortBlocked      { get; init; }
    public double SortCoverage     { get; init; }

    /// <summary>How many items downstream wait on this one — see BuildDemand.Blocks.</summary>
    public int Blocks { get; init; }

    // Who and where. Both may be unset when a generator cannot route the item — an unrouted
    // item is still worth showing, with the gap made obvious rather than hidden.
    public long   CharacterId   { get; init; }
    public string CharacterName { get; init; } = "";
    public long   LocationId    { get; init; }
    public string LocationName  { get; init; } = "";

    /// <summary>Where the thing is going. Only a haul has two ends; everything else happens in
    /// one place and leaves this empty.</summary>
    public long   DestinationId   { get; init; }
    public string DestinationName { get; init; } = "";

    // ── A haul's kind of trip, and how its lane is set to make it ─────────────
    //
    // Stamped by the logistics generator from the lane's settings, so the row can say how the
    // trip will be made without the list knowing anything about settings.

    /// <summary>In system, nearby or long distance. <see cref="HaulLane.None"/> on anything not a haul.</summary>
    public HaulLane Lane { get; init; }

    /// <summary>Gates between the two ends: 0 in one system, -1 when no route is known.</summary>
    public int HaulJumps { get; init; }

    public HaulMethod HaulMethod { get; init; }

    /// <summary>The hull the trip is sized for — the lane's chosen hull or the pilot's current
    /// one. Empty when there is none to size by: a hauling service, or no pilot set.</summary>
    public int    HaulShipTypeId { get; init; }
    public string HaulShipName   { get; init; } = "";

    /// <summary>The hold the trip is sized with, in m³; 0 when unknown.</summary>
    public double HaulCapacity { get; init; }

    /// <summary>Pilots set for the lane. More than one shares the trips.</summary>
    public int HaulPilots { get; init; }

    /// <summary>
    /// An in-system loop's stops, in flying order. Empty on every other task, including a haul
    /// between two systems, which is one trip with one destination.
    /// </summary>
    public IReadOnlyList<WorklistHaulStop> Stops { get; init; } = [];

    /// <summary>Of a loop's stops, how many are reached by turning round after undocking.</summary>
    public int LoopTurns { get; init; }

    /// <summary>The system an in-system loop flies in — which its other pilots' loops share. 0 on
    /// everything else.</summary>
    public int LoopSystemId { get; init; }

    /// <summary>
    /// What this haul puts down, and where.
    ///
    /// <para>⚠️ The one reading of "where does this cargo go". A trip has one destination and a
    /// loop has one per stop; everything judging a delivery against the jobs waiting at its
    /// destination reads this rather than <see cref="DestinationId"/>, which a loop leaves empty.</para>
    /// </summary>
    public IEnumerable<(long Destination, int TypeId, long Quantity)> Deliveries() =>
        Stops.Count > 0
            ? Stops.SelectMany(s => s.DropOff.Select(l => (s.StationId, l.TypeId, l.Quantity)))
            : Kind != WorklistKind.Haul || DestinationId <= 0 ? []
            : Lines.Count > 0 ? Lines.Select(l => (DestinationId, l.TypeId, l.Quantity))
            : [(DestinationId, TypeId, Quantity)];

    /// <summary>
    /// What this haul puts down out of a pilot's hold rather than off a shelf, whoever's it is.
    /// </summary>
    public IEnumerable<(long PilotId, int TypeId, long Quantity)> OutOfHold() =>
        Stops.Count > 0
            ? Stops.SelectMany(s => s.DropOff).Where(l => l.OtherId < 0).Select(l => (-l.OtherId, l.TypeId, l.Quantity))
            : LocationId < 0 ? Deliveries().Select(d => (-LocationId, d.TypeId, d.Quantity)) : [];

    /// <summary>A transfer's part in its pilot's hold; null on anything else.</summary>
    internal TransferHold? TransferHold { get; init; }

    /// <summary>An in-system loop: one errand of several stops rather than one trip.</summary>
    public bool IsLoop => Stops.Count > 0;

    /// <summary>A hauling service's trip: ticked off as handed to a courier, not as flown.</summary>
    public bool IsCourierTrip => !IsLoop && HaulMethod == HaulMethod.Service;

    /// <summary>
    /// A trip as one stop at its destination, everything on it put down there out of its source,
    /// so ticking it off records it picked up and delivered at once — see
    /// <see cref="WorklistService.MarkHauledAsync"/>.
    ///
    /// <para>A hauling service's trip is ticked off as Contracted instead: handed to a courier,
    /// its cargo recorded with the courier contract — see <see cref="WorklistService.MarkContractedAsync"/>.</para>
    /// </summary>
    public WorklistHaulStop? TripStop(IReadOnlyList<WorklistLine> lines) =>
        Kind == WorklistKind.Haul && !IsLoop && lines.Count > 0
        && LocationId > 0 && DestinationId > 0
            ? new WorklistHaulStop(DestinationId, DestinationName, false,
                  [.. lines.Select(l => new WorklistStopLine(l.TypeId, l.TypeName, l.Quantity, 0,
                                                                   LocationId, LocationName) { Print = l.Print })],
                  [])
            : null;

    public int    TypeId   { get; init; }
    public string TypeName { get; init; } = "";

    /// <summary>Units this task concerns, for the tasks that are about one item. Multi-item tasks
    /// carry <see cref="Lines"/> instead and leave this at zero.</summary>
    public long Quantity { get; init; }

    /// <summary>
    /// Everything a multi-item task covers, shown by expanding the row.
    ///
    /// <para>Held apart from the description because a hauler needs a manifest, not a sentence.
    /// Empty for tasks about a single item, and the row then has nothing to expand.</para>
    /// </summary>
    public IReadOnlyList<WorklistLine> Lines { get; init; } = [];

    /// <summary>A Planetary Industry visit, planet by planet; <see cref="Lines"/> then has the same goods added up.</summary>
    public IReadOnlyList<WorklistPlanet> Planets { get; init; } = [];

    /// <summary>Something to know about the task itself rather than its work, as a row of its own.</summary>
    public string Note { get; init; } = "";

    /// <summary>Keys of tasks this one replaced. Its age carries on from theirs, and their snooze
    /// where every one of them was snoozed; where only some were, the task says so.</summary>
    public IReadOnlyList<string> FormerKeys { get; init; } = [];

    /// <summary>What a delivery of finished jobs hands over, and where: what it makes available to a
    /// job waiting there, which a task on no station cannot say through its own location.</summary>
    public IReadOnlyList<WorklistDelivered> Delivers { get; init; } = [];

    /// <summary>
    /// Total m³ of what this task moves or buys. Filled by the service rather than by generators,
    /// so the volumes come from one lookup and cannot disagree between sources.
    /// </summary>
    public double Volume { get; init; }

    /// <summary>
    /// What the task's contents are worth, at the same prices the asset valuation uses. Filled by
    /// the service alongside <see cref="Volume"/>, from the same one lookup.
    /// </summary>
    public double Value { get; init; }

    /// <summary>
    /// Which slot pool a job occupies. Null for everything that is not a job — the three pools
    /// are separate capacity and a summary that lumped them would hide which one is full.
    /// </summary>
    public IndustryPool? Pool { get; init; }

    /// <summary>
    /// Material efficiency of the blueprint this job would actually install, or null where no
    /// blueprint is involved.
    ///
    /// <para>The materials were planned at this figure rather than at a default, so it is the
    /// number that explains the quantities on the row — a job planned against an ME10 original
    /// asks for less than the same job against a fresh copy, and without it the difference looks
    /// arbitrary.</para>
    /// </summary>
    public int? BlueprintMe { get; init; }

    /// <summary>
    /// Time efficiency of the same blueprint. Shown beside the ME because the pair is how a print
    /// is described everywhere else — and it is the figure behind the job's duration, just as ME
    /// is the one behind its materials.
    /// </summary>
    public int? BlueprintTe { get; init; }

    /// <summary>Higher sorts first. Generators set this relative to their own items; the
    /// service does not renormalise across sources.</summary>
    public int Priority { get; init; }

    /// <summary>
    /// Marks items that are the same real-world purchase and should be shown as one.
    ///
    /// <para>Two generators can independently want the same thing at the same station — the job
    /// materials need 33,013 Dysprosium at Jita and an inventory rule wants another 109,268 — and
    /// as separate rows that reads as two errands when it is one order. The service folds every
    /// item sharing a key into a single task.</para>
    ///
    /// <para>⚠️ Their quantities are NOT added. Each generator has already subtracted the same
    /// stock from its own demand, so adding the two answers credits that stock twice — see
    /// <see cref="GrossDemand"/>.</para>
    ///
    /// <para>Null means never merge, which is the default and the right answer for anything that
    /// is not simply "acquire this many of this type here": a BPO/BPC bought on contract, or an
    /// order-maintenance task like raising a bid, which has no quantity to add up.</para>
    /// </summary>
    public string? MergeKey { get; init; }

    /// <summary>
    /// What this demand needs in total, before any supply is counted against it — and
    /// <see cref="SupplyCredited"/> is what it then subtracted.
    ///
    /// <para><b>⚠️ Why the merge cannot just add quantities.</b> Demands are additive; the stock
    /// that fills them is not. A job needing 540,933 gas and a rule wanting 500,000 on the shelf
    /// are two demands on one pile, and each generator independently subtracted the whole pile —
    /// the same 125,298 on hand, the same 12,886 on order, the same 333,374 recoverable from
    /// compressed. Adding the two answers gave 97,817 where the real requirement was 569,375: the
    /// entire supply had been credited twice.</para>
    ///
    /// <para>So a merging item reports both halves and the service nets once. Null on anything
    /// that cannot express itself that way, which falls back to adding — right for a lone item,
    /// and no worse than what it did before for anything else.</para>
    /// </summary>
    public long? GrossDemand { get; init; }

    /// <summary>
    /// The supply this item already subtracted from <see cref="GrossDemand"/> to reach its
    /// <see cref="Quantity"/> — on hand, on order, and anything recoverable.
    ///
    /// <para>⚠️ Counted ONCE across a merge, at the largest figure any contributor claimed, not
    /// summed. Two views of one pile are still one pile. Where the contributors' scopes differ the
    /// largest view is an approximation — it is the pile most of them can reach — but it can never
    /// credit more stock than genuinely exists, which is the direction that matters.</para>
    /// </summary>
    public long? SupplyCredited { get; init; }

    /// <summary>
    /// How stale the data behind this item is. Detection runs off polled ESI data, so a
    /// suggestion can be minutes behind reality — showing the age is what stops the tool
    /// from recreating the very problem it was built to remove.
    /// </summary>
    public DateTimeOffset? DataAsOf { get; init; }

    /// <summary>Set by the service from stored state, not by generators.</summary>
    public DateTimeOffset? FirstSeenAt  { get; init; }
    public DateTimeOffset? SnoozedUntil { get; init; }

    public bool IsSnoozed => SnoozedUntil is { } s && s > AppClock.UtcNow;

    /// <summary>
    /// The key under which quantity purchases of one type at one station combine. Station and
    /// type, and nothing else — buying the same thing somewhere else is a different errand, and
    /// which generator asked for it is exactly the distinction the reader does not care about.
    /// </summary>
    public static string BuyMergeKey(long locationId, int typeId) => $"buy:{locationId}:{typeId}";

    /// <summary>
    /// A short marker kept on the front of the title through a merge, for the one distinction the
    /// item name and the kind column cannot carry between them.
    ///
    /// <para>Only "BPO/BPC" uses it: a blueprint is acquired on contract rather than ordered on
    /// the market, and merging a job's demand for one with a stocking rule's must not lose that.
    /// Null everywhere else.</para>
    /// </summary>
    public string? TitleTag { get; init; }

    /// <summary>
    /// The row's icon when the task has no item type of its own to show — a character's portrait
    /// for a skill queue or a free colony slot, the planet for an extractor restart, the station
    /// for asset safety, the ore for a refine. An image server URL (see <see cref="WorklistIcons"/>).
    /// A task with a <see cref="TypeId"/> shows that type instead: what it moves or makes.
    /// </summary>
    public string? IconUrl { get; init; }

    /// <summary>
    /// Which of <see cref="TypeId"/>'s pictures the row shows: null for its icon, "bp" or "bpc"
    /// for a blueprint's original or copy — a blueprint has no icon, and the image server refuses
    /// one. Set where the generator knows; a blueprint it did not is caught by the row falling back.
    /// </summary>
    public string? TypeImage { get; init; }

    /// <summary>
    /// The type the row's picture shows when it is not <see cref="TypeId"/>, drawn as
    /// <see cref="TypeImage"/>. An invention row is about the item that is short — a hull, say —
    /// but the job makes that item's blueprint copy, and the copy is what it shows. Zero for the
    /// row's own type.
    /// </summary>
    public int PictureTypeId { get; init; }

    /// <summary>
    /// What the row's item is when it is a blueprint: a copy or an original, which decides its
    /// picture and its name's suffix (see <see cref="PrintLabel"/>). None for anything else, and
    /// for a reaction formula, always an original.
    /// </summary>
    public PrintKind Print { get; init; }
}

/// <summary>Image server URLs for the worklist's icons, at the size the rows draw them.</summary>
public static class WorklistIcons
{
    public static string Type(int typeId)            => $"https://images.evetech.net/types/{typeId}/icon?size=32";
    /// <summary>A blueprint's picture, an original's or a copy's: blueprints have no icon.</summary>
    public static string Blueprint(int typeId, bool copy) => $"https://images.evetech.net/types/{typeId}/{(copy ? "bpc" : "bp")}?size=32";
    /// <summary>A station or structure type's picture: the render, not the generic station glyph.</summary>
    public static string Render(int typeId)          => $"https://images.evetech.net/types/{typeId}/render?size=32";
    public static string Portrait(long characterId)  => $"https://images.evetech.net/characters/{characterId}/portrait?size=32";
    public static string CorporationLogo(long corporationId) => $"https://images.evetech.net/corporations/{corporationId}/logo?size=32";
}

/// <summary>
/// A source of worklist items.
///
/// Generators are deliberately dumb about presentation and about each other: each answers "what
/// should be done, given current state" for its own slice, and the service handles ordering,
/// snoozing and age. A generator that throws is reported and skipped rather than taking the
/// whole list down with it — a broken rule should cost you one section, not the tool.
/// </summary>
public interface IWorklistGenerator
{
    /// <summary>Stable identifier, used as the item <see cref="WorklistItem.Source"/>.</summary>
    string Id { get; }

    /// <summary>Shown as the section heading.</summary>
    string DisplayName { get; }

    Task<List<WorklistItem>> GenerateAsync(CancellationToken ct = default);
}
