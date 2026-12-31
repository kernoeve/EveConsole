using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services.Worklist;

/// <summary>One generator's contribution to a run, kept separate so a failure is attributable.</summary>
public sealed record WorklistSection(string SourceId, string DisplayName,
                                     List<WorklistItem> Items, string? Error);

public sealed record WorklistRun(List<WorklistSection> Sections, DateTimeOffset GeneratedAt)
{
    /// <summary>What happened after this is not in it.</summary>
    public DateTimeOffset StartedAt { get; init; } = GeneratedAt;
    public IEnumerable<WorklistItem> AllItems => Sections.SelectMany(s => s.Items);
}

/// <summary>
/// Builds the worklist by asking every generator what needs doing, then layering on the small
/// amount of state that cannot be recomputed.
///
/// Generators run in parallel and are individually guarded: one throwing costs its own section
/// and nothing else, because a worklist that vanishes whenever a single rule has a bad day is
/// worse than one with a gap in it.
/// </summary>
public class WorklistService(
    IDbContextFactory<AppDbContext> dbFactory,
    IEnumerable<IWorklistGenerator> generators,
    WorklistSettings                settings,
    IndustryAssignmentService       assignment,
    AppErrorLogger                  errorLogger)
{
    private readonly List<IWorklistGenerator> _generators = generators.ToList();

    public IReadOnlyList<IWorklistGenerator> Generators => _generators;

    public WorklistSettings Settings => settings;

    /// <summary>For how long a task is put off.</summary>
    public const int SnoozeHours = 8;

    /// <summary>The last list built in this process, whoever asked for it; null before the first. A build takes seconds and the PC's
    /// whole attention, so a second screen shows this one while it is recent.</summary>
    public WorklistRun? Latest { get; private set; }

    public async Task<WorklistRun> BuildAsync(CancellationToken ct = default)
    {
        var startedAt = AppClock.UtcNow;

        // Every load the generators share — the production context, the delivery-lag snapshot,
        // the industry characters — is fetched once for the whole build rather than once per
        // generator. See BuildCache; it flows into the fan-out below and closes with it.
        using var _ = BuildCache.Begin();

        // The generators write each row's title and reasons as they go, with the SDE names in them
        // in the interface language — so the names have to be in before the first one runs, or a
        // list built right after start reads English until the next refresh. At once in English.
        await SdeNames.EnsureLoadedAsync(ct);

        // Newly authorised characters join the industry list here, once, before the fan-out below.
        // Inside a generator it would run once per generator in parallel, and they would race to
        // insert the same rows.
        await assignment.EnrolMissingAsync(ct);
        // Who is in which corporation decides whose hangars each character can build from.
        await assignment.RefreshMembershipAsync(ct);

        // A disabled source is skipped rather than filtered afterwards: it should cost no
        // queries at all, not run and have its output thrown away.
        var active = _generators.Where(g => settings.IsSourceEnabled(g.Id)).ToList();

        var tasks = active.Select(async g =>
        {
            try
            {
                var items = await g.GenerateAsync(ct);
                return new WorklistSection(g.Id, g.DisplayName, items, null);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errorLogger.Log("WorklistService", g.Id, ex);
                return new WorklistSection(g.Id, g.DisplayName, [], ex.Message);
            }
        });

        var sections = (await Task.WhenAll(tasks)).ToList();

        // Before the merge, because these carry no quantity and would not merge — two rows saying
        // the same bid is losing is a duplicate however the amounts work out.
        DropDuplicateOutbid(sections);

        // Before the volumes, which are of what is left to hand over.
        DropCarriedTransfers(sections);

        // Before volume and state: the merged task must be sized and aged as the one task it is,
        // not as whichever fragment happened to be written first.
        MergeDuplicatePurchases(sections);

        // After the merge, so a haul that was two rows is promoted once, as the trip it is.
        PromoteUnblockingHauls(sections);

        await ApplyVolumeAsync(sections, ct);
        await ApplyStateAsync(sections, ct);

        var run = new WorklistRun(sections, AppClock.UtcNow) { StartedAt = startedAt };
        Latest = run;
        return run;
    }

    /// <summary>
    /// Ranks each haul by the work it would restart.
    ///
    /// <para>A delivery is worth what it unblocks, and no generator can see that on its own:
    /// the logistics generator knows a station is short of something, and the industry
    /// generator knows which jobs stopped because of it, and neither knows the other. One
    /// crate of Self-Harmonizing Power Cores restarting four jobs at one station outranks a
    /// trip that restarts one, and until now they sorted identically.</para>
    ///
    /// <para>⚠️ The haul inherits the priority of the most urgent job it frees, never more.
    /// Adding a bonus per job unblocked would push a haul through the order band, where one
    /// step means one customer order — so the count breaks ties instead, below priority.</para>
    /// </summary>
    /// <summary>
    /// What a stopped job would still lack, item by item: its shortages, less what
    /// <paramref name="covered"/> says this task supplies of each. m³ is stamped on with the rest
    /// of the volumes, in ApplyVolumeAsync.
    /// </summary>
    private static List<WorklistLine> MissingLines(
        IEnumerable<WorklistShortage> outstanding, Func<IGrouping<int, WorklistShortage>, long> covered) =>
        [.. outstanding
            .GroupBy(s => s.TypeId)
            .Select(g => new WorklistLine(g.Key, g.First().TypeName,
                                          Math.Max(1, g.Sum(s => s.Short) - covered(g)))
                         { Print = g.First().Print })];

    private static void PromoteUnblockingHauls(List<WorklistSection> sections)
    {
        var all = sections.SelectMany(s => s.Items).ToList();

        PromoteUnblockingBuys(sections, all);

        // The same shortages indexed by TYPE alone, for the jobs pass: a job's output feeds
        // whoever needs it wherever they are, unlike a delivery, which is judged where it lands.
        var stoppedByType = all
            .SelectMany(x => x.Shortages.Select(h => (Job: x, h.TypeId)))
            .GroupBy(x => x.TypeId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Job).ToList());

        PromoteBlockingJobs(sections, stoppedByType);

        // A system's in-system loops taken together, where its pilots share them: what all of them
        // put down, by destination. A job one pilot's loop cannot start alone may be started by
        // the loops between them — and saying "will not start" under each would be wrong twice.
        var together = all
            .Where(i => i.Kind == WorklistKind.Haul && i.Stops.Count > 0 && i.LoopSystemId > 0)
            .GroupBy(i => i.LoopSystemId)
            .Where(g => g.Count() > 1)
            .ToDictionary(g => g.Key, g => g
                .SelectMany(i => i.Deliveries())
                .GroupBy(d => d.Destination)
                .ToDictionary(x => x.Key,
                              x => x.GroupBy(d => d.TypeId).ToDictionary(y => y.Key, y => y.Sum(d => d.Quantity))));

        var jobRows = all.Where(x => x.Kind == WorklistKind.Job && x.Source != "completed_jobs").ToLookup(x => x.TypeId);

        for (var si = 0; si < sections.Count; si++)
        {
            var section = sections[si];

            for (var n = 0; n < section.Items.Count; n++)
            {
                var haul = section.Items[n];
                if (haul.Kind != WorklistKind.Haul) continue;

                // What this one trip actually puts on the dock, by type and by how much.
                //
                // ⚠️ Quantities, not just a set of type ids. A move is capped by what the source
                // station has free, so a destination short of 5,000 units can be served by several
                // trips out of several stations, each of them its own row here. A trip carrying 200
                // of those 5,000 is worth showing against the job, but it does not start it, and a
                // test on type alone cannot tell the two apart.
                //
                // By destination: a trip has one, and an in-system loop drops at several. A job is
                // judged only against what lands where it runs.
                //
                // ⚠️ Where it ends up, not where the trip stops. Cargo landed at a staging station is
                // still for the jobs past it, and judged where it stops, it was for nobody.
                var drops = (haul.Landings.Count > 0
                        ? haul.Landings.Select(l => (Destination: l.Site, l.TypeId, Quantity: l.Units))
                        : haul.Deliveries())
                    .GroupBy(d => d.Destination)
                    .ToDictionary(g => g.Key,
                                  g => g.GroupBy(d => d.TypeId).ToDictionary(x => x.Key, x => x.Sum(d => d.Quantity)));
                if (drops.Count == 0) continue;

                // ⚠️ A planned build that is a task on the list already answers for itself. The planner
                // says what asked for the cargo; the build's rows say what is stopping it. One that
                // can start, or is waiting on a slot, is not waiting on this: the four fuel block jobs
                // at the yard were Ready and still listed under a Heavy Water run. One stopped for
                // materials is said below if this load is any of them, and otherwise is not waiting
                // on it. One held by a print says so, and says nothing of materials it may or may not
                // lack when that print gets to it. Only a build with no row at all keeps its line.
                if (haul.WaitingJobs.Any(w => w.IsPlanned))
                    section.Items[n] = haul = haul with
                    {
                        WaitingJobs = [.. haul.WaitingJobs.SelectMany(w =>
                        {
                            if (!w.IsPlanned || !jobRows.Contains(w.TypeId)) return [w];
                            var held = jobRows[w.TypeId].Where(j => j.Stop is WorklistStop.PrintsInUse or WorklistStop.NoPrintHere).ToList();
                            return held.Count == 0
                                ? Array.Empty<WorklistWaitingJob>()
                                : [w with { Unblocked = false, ThenNoPrint = true, Missing = [], Units = held.Sum(j => j.Quantity) }];
                        })],
                    };

                // ⚠️ How much of each stopped job this load starts, in runs: see ArrivalPlan. Nothing
                // to say is no reason to leave the row alone either: the generator has already put
                // the planner's own drivers on it, which is what the tooltip means by "Jobs are
                // waiting on this".
                var outcomes = ArrivalPlan.Run(all, drops);
                if (outcomes.Count == 0) continue;

                // Not by this loop alone, but by the system's loops between them?
                var withOthers = haul.LoopSystemId > 0 && together.TryGetValue(haul.LoopSystemId, out var systemDrops)
                    ? ArrivalPlan.Run(all, systemDrops).ToDictionary(o => o.First.TypeId, o => o.Starts)
                    : [];

                // A line for what starts and a line for what does not, each with how many: the
                // jobs split when the cargo lands, so the list says so before it does.
                var waiting = outcomes
                    .SelectMany(o =>
                    {
                        var j = o.First;
                        var cargo = drops.GetValueOrDefault(j.LocationId) ?? [];
                        WorklistWaitingJob Line(bool starts, long units, bool thenNoSlot = false, bool thenNoPrint = false,
                                                IReadOnlyList<WorklistLine>? missing = null, bool shared = false) =>
                            new(j.Key, j.Title, j.TypeId, j.TypeName, Print: j.Print,
                                Unblocked: starts, ThenNoSlot: thenNoSlot, ThenNoPrint: thenNoPrint, Units: units,
                                WithOtherLoops: shared, ByLoop: haul.Stops.Count > 0,
                                // Deduped on the English, then named as the screen shows them: this
                                // list is only ever read out in the row's tooltip.
                                StillShortOf: [.. (missing ?? []).Where(l => !cargo.ContainsKey(l.TypeId))
                                                                 .Select(l => SdeNames.Type(l.TypeId, l.TypeName))],
                                // m³ is stamped on with the rest of the volumes, in ApplyVolumeAsync.
                                Missing: missing);

                        var lines = new List<WorklistWaitingJob>();
                        if (o.Starts > 0) lines.Add(Line(true, o.Starts));
                        if (o.Waits  > 0) lines.Add(Line(false, o.Waits, thenNoSlot: true));
                        if (o.WaitsForPrint > 0) lines.Add(Line(false, o.WaitsForPrint, thenNoPrint: true));
                        if (o.Rest   > 0) lines.Add(Line(false, o.Rest, missing: o.Missing,
                                                         shared: withOthers.GetValueOrDefault(j.TypeId) > o.Starts));
                        return lines;
                    })
                    .OrderByDescending(w => w.Unblocked)
                    .ThenByDescending(w => w.WithOtherLoops)
                    .ThenBy(w => w.StillShortOf.Count)
                    .ThenBy(w => SdeNames.Type(w.TypeId, w.TypeName))
                    .ToList();

                var freed = waiting.Where(w => w.Unblocked).ToList();
                var jointly = waiting.Count(w => w.WithOtherLoops);

                // ⚠️ Merged, not replaced. A stopped row is the better answer where there is one —
                // only it can say whether this load actually starts the job — but the planner's
                // drivers cover builds that never became a row, and dropping those is what made
                // the panel disagree with the tooltip beside it. Matched on the product.
                var told = waiting.Select(w => w.TypeId).ToHashSet();
                var also = haul.WaitingJobs.Where(w => w.IsPlanned && !told.Contains(w.TypeId)).ToList();

                section.Items[n] = haul with
                {
                    WaitingJobs = [.. waiting, .. also],
                    Unblocks    = outcomes.Sum(o => o.Jobs),

                    // ⚠️ Priority still comes from the jobs it RESTARTS. Inheriting urgency from a
                    // job this haul only partly serves would rank the trip by work it cannot
                    // release.
                    //
                    // A trip that restarts anything goes to the top of the hauling, whatever the
                    // job's own rank: it turns an idle slot back into work for the price of one
                    // trip. That is the one thing HaulUnblocking now means — the generator no
                    // longer gives it to job material by default.
                    Priority = freed.Count > 0
                        ? Math.Max(Math.Max(haul.Priority, WorklistPriority.HaulUnblocking),
                                   outcomes.Where(o => o.Starts > 0).Max(o => o.Priority))
                        : haul.Priority,

                    // "Jobs are waiting on this" only where it is true. The generator says what
                    // the cargo is for; this is the place that knows a job is actually stopped.
                    Detail = (freed.Count > 0 ? WorklistText.HaulWhyUnblocking : haul.MarkedDetail)
                           + (freed.Count > 0
                                ? " " + (haul.Stops.Count > 0
                                    // A loop restarts them when it is done, not when any one load lands.
                                    ? Listed(WorklistText.HaulLoopRestartsJobs, WorklistText.HaulLoopRestartsJobsMore, freed)
                                    : Listed(WorklistText.HaulRestartsJobs, WorklistText.HaulRestartsJobsMore, freed))
                                : "")
                           + (jointly > 0
                                ? " " + string.Format(WorklistText.HaulRestartsWithOtherLoops, jointly)
                                : "")
                           + (waiting.Count > freed.Count + jointly
                                // "More" only after a list of jobs it does restart.
                                ? " " + string.Format(freed.Count > 0 ? WorklistText.HaulOthersWantPart
                                                                      : WorklistText.HaulJobsWantPart,
                                                      waiting.Count - freed.Count - jointly)
                                : "")

                           // ⚠️ The planner's drivers, merged in above, are counted here too, or
                           // the sentence contradicts the list underneath it: eighteen items were
                           // named while the prose said one. They are not jobs — nothing has been
                           // written down for them yet — so they are counted as what they are.
                           + (also.Count > 0
                                ? " " + string.Format(WorklistText.HaulPlannedWantIt, also.Count)
                                : ""),
                };
            }
        }
    }

    /// <summary>
    /// A count of stopped jobs and the first three of them by name, as one sentence:
    /// <paramref name="upToThree"/> when those are all of them, <paramref name="withMore"/> when
    /// more follow. In both, {0} is the count and {1} the names; {2} is how many more.
    /// </summary>
    private static string Listed(string upToThree, string withMore, IReadOnlyList<WorklistWaitingJob> jobs)
    {
        var names = string.Join(CommonText.ListSeparator, jobs.Take(3).Select(j => ItemRef.Of(j.TypeId, j.TypeName, j.Print)));
        return jobs.Count > 3
            ? string.Format(withMore, jobs.Count, names, jobs.Count - 3)
            : string.Format(upToThree, jobs.Count, names);
    }


    /// <summary>
    /// What is waiting on a JOB's output, so the row can be opened like a haul.
    ///
    /// <para>⚠️ By TYPE, not by station. A haul is judged where it lands, but a job's output feeds
    /// whoever needs it wherever they are — the Tungsten Carbide reacted at the Reactor is
    /// consumed at T2 Adv component-Ammo, and keying on the producing station would have found
    /// nothing.</para>
    ///
    /// <para>⚠️ A job never claims to START anything. Its own output is not on a dock yet, the
    /// quantity is what the planner intends rather than what exists, and the consumer may be short
    /// of three other things besides. So every entry reads as what it wants, and the promise of
    /// "starts on arrival" is left to the deliveries that can actually keep it.</para>
    /// </summary>
    private static void PromoteBlockingJobs(
        List<WorklistSection> sections,
        Dictionary<int, List<WorklistItem>> stoppedByType)
    {
        for (var si = 0; si < sections.Count; si++)
        {
            var section = sections[si];

            for (var n = 0; n < section.Items.Count; n++)
            {
                var job = section.Items[n];

                if (job.Kind is not (WorklistKind.Job or WorklistKind.Refine or WorklistKind.Decompress)
                 || job.WaitingJobs.Count > 0) continue;

                // What it makes: the task's item, or everything a delivery of finished jobs hands over.
                var makes = job.Delivers.Count > 0
                    ? job.Delivers.Select(d => d.TypeId).Distinct().ToList()
                    : job.TypeId > 0 ? [job.TypeId] : [];
                if (makes.Count == 0) continue;

                // Delivered, the output is there to use where the job ran, which is why it counts:
                // a job still to run has nothing on a dock yet, and takes nothing off.
                long Landing(int typeId, long site) =>
                    job.Delivers.Where(d => d.TypeId == typeId && d.Site == site).Sum(d => d.Units);

                var waiting = makes.SelectMany(t => stoppedByType.GetValueOrDefault(t, []))
                    // Not itself. A job is not waiting on its own output.
                    .Where(j => j.Key != job.Key)
                    .DistinctBy(j => j.Key)
                    .Select(j =>
                    {
                        var outstanding = j.Shortages.Where(s => Landing(s.TypeId, j.LocationId) < s.Short).ToList();
                        return new WorklistWaitingJob(
                            j.Key, j.Title, j.TypeId, j.TypeName, Print: j.Print,
                            Unblocked:    job.Delivers.Count > 0 && outstanding.Count == 0,
                            StillShortOf: [],
                            WantsUnits:   j.Shortages.Where(s => makes.Contains(s.TypeId)).Sum(s => s.Short),
                            Missing:      MissingLines(outstanding, g => Landing(g.Key, j.LocationId)));
                    })
                    .OrderByDescending(w => w.WantsUnits)
                    .ToList();

                if (waiting.Count == 0) continue;

                section.Items[n] = job with { WaitingJobs = waiting };
            }
        }
    }
    /// <summary>
    /// Ranks each purchase by the work it would release, exactly as hauls are ranked.
    ///
    /// <para>The two are complements and read the same shortage list from opposite ends. A haul
    /// answers a shortage of something we own elsewhere; a purchase answers one of something
    /// nobody owns, which is what <c>MustBuy</c> marks. Neither generator can see the jobs it
    /// would restart — the purchase generator knows the plan is short, the industry generator
    /// knows which jobs stopped, and neither knows the other.</para>
    ///
    /// <para>⚠️ No destination filter, unlike the haul pass. A haul lands its cargo at one
    /// station and only frees jobs there; a purchase of something nobody owns answers the
    /// shortage wherever the job is, because the alternative to buying it is not having it at
    /// all.</para>
    ///
    /// <para>⚠️ The purchase inherits the priority of the most urgent job it frees, never more,
    /// and the count breaks ties below priority rather than adding to it — the same rule the
    /// hauls follow, so a crate and a market order for the same material stay commensurable.
    /// Purchases used to carry a flat OrderDriven, which put every one of them above refining,
    /// outbid orders, standing projects and final products regardless of what was waiting.</para>
    /// </summary>
    private static void PromoteUnblockingBuys(
        List<WorklistSection> sections, List<WorklistItem> all)
    {
        // Jobs stopped for want of something nobody owns, by material. The mirror of the haul
        // rule below, which excludes exactly these for the same reason.
        var unowned = all
            .SelectMany(x => x.Shortages.Where(h => h.MustBuy)
                              .Select(h => (Job: x, h.TypeId)))
            .GroupBy(x => x.TypeId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Job).DistinctBy(j => j.Key).ToList());

        // ⚠️ And the same again over EVERY shortage, for the list rather than the ranking.
        // MustBuy does not mean "nobody owns one" — it means the stock in scope is already
        // claimed by an earlier job — so a purchase can be raised for a job whose shortage is not
        // MustBuy at all. The buy for Gel-Matrix Biopaste said "for Programmable Purification
        // Membrane" in its reason and then listed nothing underneath, because 23,229 sit in
        // the scope already spoken for. The reader still needs to see whose work it is for.
        var shortOf = all
            .SelectMany(x => x.Shortages.Select(h => (Job: x, h.TypeId)))
            .GroupBy(x => x.TypeId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Job).DistinctBy(j => j.Key).ToList());

        if (shortOf.Count == 0) return;

        for (var si = 0; si < sections.Count; si++)
        {
            var section = sections[si];

            for (var n = 0; n < section.Items.Count; n++)
            {
                var buy = section.Items[n];
                if (buy.Kind != WorklistKind.Buy) continue;

                var bought = buy.Lines.Count > 0
                    ? buy.Lines.GroupBy(l => l.TypeId)
                         .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity))
                    : new Dictionary<int, long> { [buy.TypeId] = buy.Quantity };

                var touched = bought.Keys
                .SelectMany(t => shortOf.GetValueOrDefault(t, []))
                    .DistinctBy(j => j.Key)
                    .ToList();

                if (touched.Count == 0) continue;

                // ⚠️ Same rule as the hauls below, and for the same reason: a job is released only
                // when this purchase covers every shortage it has, in full. Buying one of the three
                // things a job needs leaves it exactly as stopped as it was, and the shortages that
                // are NOT MustBuy count too — material that exists but sits at another station is
                // just as much a reason the job has not started.
                var waiting = touched
                    .Select(j =>
                    {
                        // Deduped on the English, then named as the screen shows them — the list
                        // is only read out in the row's tooltip.
                        var outstanding = j.Shortages
                            .Where(s => bought.GetValueOrDefault(s.TypeId) < s.Short)
                            .ToList();

                        return new WorklistWaitingJob(
                            j.Key, j.Title, j.TypeId, j.TypeName, Print: j.Print,
                            Unblocked: outstanding.Count == 0,
                            StillShortOf: [.. outstanding.DistinctBy(s => s.TypeName)
                                                         .Select(s => SdeNames.Type(s.TypeId, s.TypeName))],
                            Missing: MissingLines(outstanding, g => bought.GetValueOrDefault(g.Key)));
                    })
                    .OrderByDescending(w => w.Unblocked)
                    .ThenBy(w => w.StillShortOf.Count)
                    .ThenBy(w => SdeNames.Type(w.TypeId, w.TypeName))
                    .ToList();

                // ⚠️ Ranking still comes from the jobs this purchase can actually release on its
                // own — the ones short of something nobody owns. A buy that merely tops up
                // material sitting at another station releases nothing by itself; the haul does.
                var releasable = bought.Keys
                    .SelectMany(t => unowned.GetValueOrDefault(t, []))
                    .Select(j => j.Key)
                    .ToHashSet();

                var freed = waiting.Where(w => w.Unblocked && releasable.Contains(w.Key)).ToList();

                section.Items[n] = buy with
                {
                    WaitingJobs = waiting,
                    Unblocks    = freed.Count,

                    // Priority still comes from the jobs it actually releases.
                    Priority = freed.Count > 0
                        ? Math.Max(buy.Priority, freed.Max(f => touched.First(j => j.Key == f.Key).Priority))
                        : buy.Priority,

                    Detail = Sentences.Join(
                             Sentences.Join(buy.MarkedDetail,
                                 freed.Count > 0
                                     ? Listed(WorklistText.BuyReleasesJobs, WorklistText.BuyReleasesJobsMore, freed)
                                     : ""),
                             // ⚠️ "More" only after a count of released jobs. Alone it read as a
                             // further demand on top of the ones the reason lists, when the job it
                             // meant was one of them — stopped by other shortages as well. And not
                             // "short of other things": a job whose material is merely at another
                             // station waits on a haul, not on anything missing.
                             waiting.Count > freed.Count
                                 ? Plurals.Format(WorklistText.ResourceManager,
                                       freed.Count > 0 ? nameof(WorklistText.BuyOthersWaitingMoreOther)
                                                       : nameof(WorklistText.BuyOthersWaitingOther),
                                       waiting.Count - freed.Count)
                                 : ""),
                };
            }
        }
    }

    /// <summary>
    /// Takes off each transfer what a haul on the list is about to put down out of the pilot's hold.
    ///
    /// <para>⚠️ Here rather than in the transfers' generator: only the haul plan says which cargo is
    /// going anywhere. Cargo no haul puts down is still asked for, and all of it with hauling off.</para>
    /// </summary>
    private static void DropCarriedTransfers(List<WorklistSection> sections)
    {
        var carried = sections.SelectMany(s => s.Items).Where(i => i.Kind == WorklistKind.Haul)
            .SelectMany(i => i.OutOfHold())
            .GroupBy(c => c.PilotId)
            .ToDictionary(g => g.Key, g => g.GroupBy(c => c.TypeId).ToDictionary(t => t.Key, t => t.Sum(c => c.Quantity)));
        if (carried.Count == 0) return;

        foreach (var section in sections)
            for (var i = section.Items.Count - 1; i >= 0; i--)
            {
                if (section.Items[i].TransferHold is not { } hold || !carried.TryGetValue(hold.PilotId, out var moving)) continue;
                if (TransferGenerator.WithoutCarried(section.Items[i], moving) is { } left) section.Items[i] = left;
                else section.Items.RemoveAt(i);
            }
    }

    /// <summary>
    /// One row per losing bid, however many reasons there are to care about it.
    ///
    /// <para>An order can be needed by a build plan, by a stocking rule, and be a standing order
    /// the player maintains on its own terms — three sources, one price to change. Each finds it
    /// honestly and independently, which is what keeps them from having to know about each other,
    /// and the reader would get the same sentence three times.</para>
    ///
    /// <para>Matched on the order's type and station rather than on the task key, because that is
    /// what identifies the order; the sources key their tasks differently and rightly so. The most
    /// specific survivor wins: a standing order the player configured explicitly says more about
    /// what to do than a shortfall that merely happens to depend on it, so a source that names the
    /// order outright is kept over one that inferred it from a need.</para>
    /// </summary>
    private static void DropDuplicateOutbid(List<WorklistSection> sections)
    {
        var dupes = sections
            .SelectMany(s => s.Items.Select(i => (Section: s, Item: i)))
            // ⚠️ Kind as well as priority. Outbid is a plain int that no job band can reach
            // today — orders floor at 120, stock caps at 79 — but that is an accident of the
            // bands, not a rule, and this pass REMOVES rows: a job that ever landed on 100 would
            // be deleted as a duplicate of a buy at the same station.
            .Where(x => x.Item.Kind == WorklistKind.Buy && x.Item.Priority == WorklistPriority.Outbid && x.Item.TypeId > 0)
            .GroupBy(x => (x.Item.TypeId, x.Item.LocationId))
            .Where(g => g.Count() > 1);

        foreach (var group in dupes)
        {
            // Anything that is not this service's own inferred row is a source that knows the
            // order first-hand. Falls back to the first when they all are.
            var keep = group.FirstOrDefault(x => x.Item.Source != "outbid");
            if (keep.Item is null) keep = group.First();

            foreach (var x in group)
                if (!ReferenceEquals(x.Item, keep.Item)) x.Section.Items.Remove(x.Item);
        }
    }

    /// <summary>
    /// Folds purchases of the same type at the same station into one task.
    ///
    /// <para>Generators are deliberately ignorant of each other, which is what keeps them simple
    /// — but it means the job materials and an inventory rule can each raise a buy for the same
    /// thing in the same place, and the reader gets two rows for one order. Adding them up is
    /// the only place in this service that reaches across sections, and it belongs here rather
    /// than in either generator: neither can see the other's answer.</para>
    ///
    /// <para>Only items carrying a <see cref="WorklistItem.MergeKey"/> take part, so contract
    /// purchases and order-maintenance tasks are left alone.</para>
    /// </summary>
    private static void MergeDuplicatePurchases(List<WorklistSection> sections)
    {
        var groups = sections
            .SelectMany(s => s.Items.Select(i => (Section: s, Item: i)))
            .Where(x => x.Item.MergeKey is not null)
            .GroupBy(x => x.Item.MergeKey!)
            .Where(g => g.Count() > 1)
            .ToList();

        foreach (var group in groups)
        {
            // The most urgent contributor decides where the combined task lives and how it sorts.
            // Its section is also the one a reader would look in for this purchase.
            var parts = group.OrderByDescending(x => x.Item.Priority).ToList();
            var lead  = parts[0];

            // ⚠️ Demands add up; the stock that fills them does not. Every contributor has already
            // subtracted the same pile from its own demand, so summing their answers credits that
            // pile once per contributor. Measured on Fullerite-C32: a job wanting 540,933 and a
            // rule wanting 500,000 both subtracted the same 125,298 on hand, 12,886 on order and
            // 333,374 recoverable, and the row asked for 97,817 against a real requirement of
            // 569,375 — the whole supply credited twice.
            //
            // So pooled demand less supply counted once, at the largest figure any contributor
            // claimed. Falls back to the old sum when a contributor cannot report its halves,
            // which is right for anything that is genuinely a separate errand.
            var pooled = parts.All(p => p.Item.GrossDemand is not null && p.Item.SupplyCredited is not null);

            var demand = pooled ? parts.Sum(p => p.Item.GrossDemand!.Value)      : 0;
            var supply = pooled ? parts.Max(p => p.Item.SupplyCredited!.Value)   : 0;

            var total = pooled ? Math.Max(0, demand - supply)
                               : parts.Sum(p => p.Item.Quantity);

            // Each contributor's reason is kept verbatim. The point of merging is one errand, not
            // one explanation — "why am I buying this many" is the question the row has to answer.
            var reasons = string.Join("  •  ", parts.Select(p => p.Item.MarkedDetail).Where(d => d.Length > 0));

            // Blocked wins: the combined order cannot be placed if any part of it cannot be.
            var blocked = parts.FirstOrDefault(p => p.Item.Readiness == WorklistReadiness.Blocked).Item;

            // Kept through the merge: a blueprint is acquired on contract, and losing that when
            // a job's demand for one folds into a stocking rule's would send the reader to the
            // market window for something that is not on it.
            var tag = parts.Select(p => p.Item.TitleTag).FirstOrDefault(t => t is not null);

            // ⚠️ The tag is a key — the grid picks the blueprint icon by it — so the words shown
            // for it are looked up, and the tag itself is carried on unchanged.
            var tagText = tag == "BPO/BPC" ? WorklistText.TitleTagBpoBpc : tag;

            // The title is screen text; the English TypeName goes on unchanged below it.
            var shown = SdeNames.Type(lead.Item.TypeId, lead.Item.TypeName);

            // Each contributor's demand, written as the sum the detail spells out: "87 + 66".
            string Terms() => string.Join(" + ", parts.Select(p => p.Item.GrossDemand!.Value.ToString("N0")));

            var merged = lead.Item with
            {
                // Keyed off the merge key, so the combined task keeps one identity across
                // refreshes even as the contributing generators come and go. Snoozing it snoozes
                // the purchase, which is the thing the player decided to leave for later.
                Key       = $"merged:{group.Key}",
                // A zero total means every contributor was the "none owned at all" row, which
                // carries no count by design — naming a number there would invent one.
                Title     = (tag, total) switch
                {
                    (null, _) => $"{shown} × {total:N0}",
                    (_,    0) => $"{shown} — {tagText}",
                    _         => $"{shown} — {tagText} × {total:N0}",
                },
                Quantity  = total,
                // ⚠️ The contributors' own figures do not add up to this, and saying so is the
                // point. Each was computed against the whole of the shared stock, so a reader
                // adding the "short" numbers gets a figure that credits that stock once per
                // demand — which is what this row used to print. The sum is spelled out instead,
                // term by term: "153 wanted between them" alone still sent a reader adding the
                // two shortfalls (58 + 37 = 95) against a total of 124, since nothing on the row
                // said the 153 was the job's 87 and the rule's 66.
                Detail    = !pooled
                    ? string.Format(WorklistText.MergedDetail, total, reasons)
                    : supply > 0
                        ? string.Format(WorklistText.MergedDetailSumPooled, total, Terms(), demand, supply, reasons)
                        : string.Format(WorklistText.MergedDetailSum, total, Terms(), demand, reasons),
                Priority  = parts.Max(p => p.Item.Priority),
                Readiness = blocked is not null ? blocked.Readiness : lead.Item.Readiness,
                BlockedBy = blocked?.MarkedBlockedBy ?? "",
                DataAsOf  = parts.Min(p => p.Item.DataAsOf),
            };

            foreach (var part in parts) part.Section.Items.Remove(part.Item);
            lead.Section.Items.Add(merged);
        }
    }

    /// <summary>
    /// Works out how much space each task's contents take.
    ///
    /// <para>Done here rather than in the generators so every source gets the figure from one
    /// lookup. Five generators each fetching volumes would be five chances to use a different
    /// packaged size for the same item, and four more queries.</para>
    ///
    /// <para>Packaged volume is the honest figure for material being hauled or bought. An
    /// assembled ship takes far more room than its packaged form, but nothing here is assembled —
    /// these are things being moved to or made at a structure.</para>
    /// </summary>
    private async Task ApplyVolumeAsync(List<WorklistSection> sections, CancellationToken ct)
    {
        var items = sections.SelectMany(s => s.Items).ToList();

        var typeIds = items
            .SelectMany(i => i.Lines.Count > 0
                ? i.Lines.Select(l => l.TypeId)
                : i.Quantity > 0 && i.TypeId > 0 ? [i.TypeId] : Array.Empty<int>())
            // And what the jobs waiting on a haul would still lack, for its tooltip's m³.
            .Concat(items.SelectMany(i => i.WaitingJobs).SelectMany(w => w.MissingLines).Select(l => l.TypeId))
            .Distinct().ToList();
        if (typeIds.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var volumes = await db.SdeTypes.AsNoTracking()
            .Where(t => typeIds.Contains(t.TypeId))
            // ⚠️ PACKAGED, not assembled. A ship comes out of a job packaged and is hauled
            // that way: a Vexor is 10,000 m³ packaged against 115,000 assembled, so every
            // figure here was more than eleven times too large. Zero means the SDE gives no
            // packaged figure, which is most items -- for those the two are the same.
            .ToDictionaryAsync(t => t.TypeId, t => t.PackagedVolume > 0 ? t.PackagedVolume : t.Volume, ct);

        // Priced here too, off the same one lookup and at whatever the asset valuation is set to
        // use — so what a task is worth and what the hangar it comes from is worth are the same
        // number, and a summary can add them up without a second opinion about prices. Market,
        // then contracts, then blueprints as copies: see TypeValuation.
        var prices = await TypeValuation.PricesAsync(db, typeIds, ct);

        foreach (var section in sections)
        {
            for (var i = 0; i < section.Items.Count; i++)
            {
                var item = section.Items[i];

                var m3 = item.Lines.Count > 0
                    ? item.Lines.Sum(l => volumes.GetValueOrDefault(l.TypeId) * l.Quantity)
                    : item.Quantity > 0 ? volumes.GetValueOrDefault(item.TypeId) * item.Quantity : 0;

                var isk = item.Lines.Count > 0
                    ? item.Lines.Sum(l => prices.GetValueOrDefault(l.TypeId) * l.Quantity)
                    : item.Quantity > 0 ? prices.GetValueOrDefault(item.TypeId) * item.Quantity : 0;

                // Stamped onto each line as well, off the same two lookups. The manifest shows a
                // per-item value and volume, and taking them from anywhere else would let the
                // lines disagree with the total they add up to.
                List<WorklistLine> Stamped(IReadOnlyList<WorklistLine> of) => of.Select(l => l with
                {
                    Volume = volumes.GetValueOrDefault(l.TypeId) * l.Quantity,
                    Value  = prices.GetValueOrDefault(l.TypeId)  * l.Quantity,
                }).ToList();

                if (m3 > 0 || isk > 0)
                    section.Items[i] = item with
                    {
                        Volume = m3, Value = isk, Lines = Stamped(item.Lines),
                        Planets = item.Planets.Select(p => p with { TakeOff = Stamped(p.TakeOff), Bring = Stamped(p.Bring) }).ToList(),
                    };

                if (item.WaitingJobs.Any(w => w.MissingLines.Any(l => l.Volume == 0)))
                    section.Items[i] = section.Items[i] with
                    {
                        WaitingJobs = [.. item.WaitingJobs.Select(w => w.MissingLines.Count == 0 ? w : w with
                        {
                            Missing = [.. w.MissingLines.Select(l => l.Volume > 0 ? l
                                          : l with { Volume = volumes.GetValueOrDefault(l.TypeId) * l.Quantity })
                                       .OrderByDescending(l => l.Volume).ThenBy(l => l.TypeName)],
                        })],
                    };
            }
        }
    }

    /// <summary>
    /// Stamps first-seen and snooze onto freshly generated items, and records first-seen for
    /// keys never encountered before.
    ///
    /// Rows for keys that no longer generate are left alone rather than swept. They cost a few
    /// bytes, and keeping them means an item that comes back — a standing order that lapses
    /// again next month — is not misreported as brand new, nor its snooze quietly forgotten.
    /// </summary>
    private async Task ApplyStateAsync(List<WorklistSection> sections, CancellationToken ct)
    {
        var keys = sections.SelectMany(s => s.Items).SelectMany(i => i.FormerKeys.Append(i.Key)).Distinct().ToList();
        if (keys.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var states = await db.WorklistItemStates.AsNoTracking()
            .Where(s => keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, ct);

        var now      = AppClock.UtcNow;
        var newState = new List<WorklistItemState>();
        var seen     = new HashSet<string>();

        for (int si = 0; si < sections.Count; si++)
        {
            var section = sections[si];
            for (int i = 0; i < section.Items.Count; i++)
            {
                var item = section.Items[i];
                var former = item.FormerKeys.Where(states.ContainsKey).Select(k => states[k]).ToList();
                var snoozed = former.Where(f => f.SnoozedUntil > now).Select(f => f.SnoozedUntil!.Value).ToList();
                var all     = snoozed.Count > 0 && snoozed.Count == item.FormerKeys.Count;
                if (snoozed.Count > 0 && !all)
                {
                    var note = string.Format(WorklistText.PartlySnoozed, snoozed.Max().ToLocalTime().ToString(CommonText.DateMonthDayTime));
                    item = section.Items[i] = item with { Note = note, Detail = $"{item.MarkedDetail} {note}" };
                }

                if (states.TryGetValue(item.Key, out var st))
                {
                    section.Items[i] = item with
                    {
                        FirstSeenAt  = st.FirstSeenAt,
                        SnoozedUntil = st.SnoozedUntil,
                    };
                }
                else
                {
                    DateTimeOffset  since = former.Count > 0 ? former.Min(f => f.FirstSeenAt) : now;
                    DateTimeOffset? until = all ? snoozed.Min() : null;
                    section.Items[i] = item with { FirstSeenAt = since, SnoozedUntil = until };

                    // ⚠️ Only once per key. The same suggestion can appear in more than one
                    // section — the key is what makes it the same suggestion — and adding a row
                    // per appearance put two rows with one key into a single SaveChanges. That
                    // failed the whole batch on the unique constraint, so EVERY new item lost its
                    // first-seen stamp, not just the repeated one, and the "age" column stayed
                    // empty for all of them.
                    if (seen.Add(item.Key))
                        newState.Add(new WorklistItemState { Key = item.Key, FirstSeenAt = since, SnoozedUntil = until });
                }
            }
        }

        if (newState.Count == 0) return;

        db.WorklistItemStates.AddRange(newState);
        try { await db.SaveChangesAsync(ct); }
        catch
        {
            // A rebuild running at the same time — the tool and the Overview's sections both do
            // one — can insert the same key between the read above and here. Retry a row at a
            // time so one collision costs one stamp instead of the whole batch. A row that fails
            // now is one somebody else has already written, which is the outcome we wanted.
            db.ChangeTracker.Clear();

            var failed = 0;
            foreach (var row in newState)
            {
                db.WorklistItemStates.Add(row);
                try { await db.SaveChangesAsync(ct); }
                catch { failed++; db.ChangeTracker.Clear(); }
            }

            // Every single one failing is not a race, it is something else.
            if (failed == newState.Count)
                errorLogger.Log("WorklistService", "ApplyState", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                    $"None of {newState.Count} first-seen row(s) could be stored. Items will show " +
                    $"no age until this is resolved.");
        }
    }

    /// <summary>
    /// Records a loop's stop as flown: what was picked up there is in the pilot's hold, and what
    /// was put down there is delivered — until the asset poll shows it. See <see cref="HaulLag"/>.
    ///
    /// <para>A drop-off settles the pick-up it belongs to, ticked at an earlier stop; one that was
    /// never ticked there is recorded as picked up and delivered at once, so ticking only the
    /// drop-offs still moves the goods. Each mark carries the owner whose hangar the goods sit in
    /// at the pick-up — the largest holders first — so it is that owner's poll that settles it.
    /// Cargo that was in the hold with no pick-up ticked at all is put down as the pilot's own.</para>
    ///
    /// <para>A trip between systems is ticked off the same way, as one stop at its destination
    /// with everything on it coming from its source: picked up and delivered at once.</para>
    /// </summary>
    /// <param name="pilotId">Whose loop this is: whose hold the picked-up goods are in. For a
    /// trip, its lead pilot, or 0 for none.</param>
    /// <summary>
    /// Records a hauling-service trip as handed to a courier: the courier's cargo from the trip's
    /// start to its end, until the courier turns up in the contracts poll and is matched to it —
    /// at once, if it already has. See <see cref="CourierCargoLag"/>.
    ///
    /// <para>⚠️ Not an asset, and nothing is written to the assets: the goods are in no hangar
    /// while the courier has them. It is kept with the contract, where it can be corrected.</para>
    /// </summary>
    /// <param name="trip">The trip as one stop at its end, its lines coming from its start.</param>
    /// <param name="cargo">What actually went into the contract, as the reader confirmed it; null
    /// takes the trip's manifest as planned.</param>
    public async Task MarkContractedAsync(WorklistHaulStop trip, IReadOnlyList<(int TypeId, long Quantity)>? cargo = null,
                                          CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now  = AppClock.UtcNow;
        var from = trip.DropOff.Select(l => l.OtherId).FirstOrDefault(id => id > 0);
        if (from <= 0 || trip.StationId <= 0) return;

        var lines = (cargo ?? [.. trip.DropOff.Select(l => (l.TypeId, l.Quantity))])
            .Where(l => l.TypeId > 0 && l.Quantity > 0)
            .GroupBy(l => l.TypeId)
            .Select(g => (TypeId: g.Key, Quantity: g.Sum(l => l.Quantity)))
            .ToList();
        if (lines.Count == 0) return;

        // Whose hangar the goods left: the largest holder of the cargo at its start. The
        // courier's own issuer takes over once it is matched.
        var types   = lines.Select(l => l.TypeId).ToList();
        var holders = await db.EsiAssets.AsNoTracking()
            .Where(a => a.RootLocationId == from && types.Contains(a.TypeId))
            .GroupBy(a => new { a.OwnerType, a.OwnerId })
            .Select(g => new { g.Key.OwnerType, g.Key.OwnerId, Units = g.Sum(a => (long)a.Quantity) })
            .ToListAsync(ct);
        var owner = holders.OrderByDescending(h => h.Units).FirstOrDefault();

        foreach (var l in lines)
            db.CourierCargo.Add(new CourierCargo
            {
                FromId = from, ToId = trip.StationId, TypeId = l.TypeId, Quantity = l.Quantity,
                OwnerType = owner?.OwnerType ?? "character", OwnerId = owner?.OwnerId ?? 0, AddedAt = now,
            });
        await db.SaveChangesAsync(ct);
        await CourierCargoLag.AttachAsync(db, ct);
    }

    public async Task MarkHauledAsync(long pilotId, WorklistHaulStop stop, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = AppClock.UtcNow;

        // The table is an hour or two of ticks: read whole, and old ones let go of on the way.
        var marks = await db.HaulMarks.ToListAsync(ct);
        db.HaulMarks.RemoveRange(marks.Where(m => now - m.PickedAt > HaulLag.KeepFor));
        marks = [.. marks.Where(m => now - m.PickedAt <= HaulLag.KeepFor)];

        // ⚠️ Only what is aboard is put down. A pick-up the pilot's poll has since shown never came
        // aboard — ticked and not flown — is let go of, and one partly aboard keeps only that part:
        // a drop-off that settled it as well as the real one delivered the goods twice, and planned
        // the second lot onward from where it never was (HaulLag.AboardAsync).
        var aboard = await HaulLag.AboardAsync(db, marks, ct);
        foreach (var m in marks.Where(m => m.DeliveredAt is null && !m.FromHold).ToList())
        {
            var held = aboard.GetValueOrDefault(m.Id);
            if (held >= m.Units) continue;
            if (held > 0) { m.Units = held; continue; }
            db.HaulMarks.Remove(m);
            marks.Remove(m);
        }

        // Who holds this item at a site, largest first. A job's output delivered since the asset
        // poll is in nobody's hangar yet as far as the snapshot knows; the pilot stands in for it.
        async Task<List<(string Type, long Id, long Units)>> HoldersAsync(long site, int typeId) =>
            site <= 0 ? [] : (await db.EsiAssets.AsNoTracking()
                    .Where(a => a.RootLocationId == site && a.TypeId == typeId)
                    .Select(a => new { a.OwnerType, a.OwnerId, a.Quantity })
                    .ToListAsync(ct))
                .GroupBy(a => (a.OwnerType, a.OwnerId))
                .Select(g => (g.Key.OwnerType, g.Key.OwnerId, g.Sum(a => (long)a.Quantity)))
                .OrderByDescending(h => h.Item3)
                .ToList();

        async Task PickAsync(long from, long to, int typeId, long units, DateTimeOffset? delivered)
        {
            var holders = await HoldersAsync(from, typeId);
            var left    = units;
            foreach (var (type, id, held) in holders)
            {
                if (left <= 0) break;
                var take = Math.Min(left, held);
                db.HaulMarks.Add(new HaulMark { PilotId = pilotId, FromId = from, ToId = to, TypeId = typeId, Units = take,
                                                OwnerType = type, OwnerId = id, PickedAt = now, DeliveredAt = delivered });
                left -= take;
            }
            if (left > 0)
            {
                var (type, id) = holders.Count > 0 ? (holders[0].Type, holders[0].Id) : ("character", pilotId);
                db.HaulMarks.Add(new HaulMark { PilotId = pilotId, FromId = from, ToId = to, TypeId = typeId, Units = left,
                                                OwnerType = type, OwnerId = id, PickedAt = now, DeliveredAt = delivered });
            }
        }

        foreach (var l in stop.PickUp)
            await PickAsync(stop.StationId, l.OtherId, l.TypeId, l.Quantity, delivered: null);

        foreach (var l in stop.DropOff)
        {
            // What this pilot picked up for here — from where the line says, or out of their hold.
            var left = l.Quantity;
            foreach (var m in marks.Where(m => m.DeliveredAt is null && m.ToId == stop.StationId && m.TypeId == l.TypeId
                                               && (m.FromId == l.OtherId || (l.OtherId < 0 && m.PilotId == -l.OtherId)))
                                   .OrderBy(m => m.PickedAt).ToList())
            {
                if (left <= 0) break;
                if (m.Units > left)
                {
                    // Part of it put down here: the rest stays aboard as a mark of its own.
                    db.HaulMarks.Add(new HaulMark { PilotId = m.PilotId, FromId = m.FromId, ToId = m.ToId, TypeId = m.TypeId,
                                                    Units = m.Units - left, OwnerType = m.OwnerType, OwnerId = m.OwnerId,
                                                    PickedAt = m.PickedAt });
                    m.Units = left;
                }
                m.DeliveredAt = now;
                left -= m.Units;
            }

            // Its pick-up was never ticked: picked up and delivered in one.
            if (left > 0 && l.OtherId > 0)
                await PickAsync(l.OtherId, stop.StationId, l.TypeId, left, delivered: now);

            // Aboard with no pick-up ticked anywhere — loaded without one, or there before: out
            // of the pilot's own hold, into their own hangar here.
            else if (left > 0 && l.OtherId < 0)
                db.HaulMarks.Add(new HaulMark { PilotId = pilotId, FromId = l.OtherId, ToId = stop.StationId, TypeId = l.TypeId,
                                                Units = left, OwnerType = "character", OwnerId = pilotId,
                                                PickedAt = now, DeliveredAt = now });
        }

        await db.SaveChangesAsync(ct);

        // What was put down, into the assets now — out of one hangar, into the other.
        // ⚠️ Waited for: the Worklist is rebuilt the moment this returns, and built before the rows were written it
        // undid the delivery a second time (the plan's rewind takes off an arrival that was not there yet).
        await AssetActivity.NudgeAsync();
    }

    /// <summary>Hides an item until a chosen time. Pass null to un-snooze.</summary>
    public async Task SnoozeAsync(string key, DateTimeOffset? until, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var row = await db.WorklistItemStates.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null)
        {
            row = new WorklistItemState { Key = key, FirstSeenAt = AppClock.UtcNow };
            db.WorklistItemStates.Add(row);
        }

        row.SnoozedUntil = until;
        await db.SaveChangesAsync(ct);

        if (Latest is { } run)
            Latest = run with { Sections = [.. run.Sections.Select(s => s with { Items = [.. s.Items.Select(i => i.Key == key ? i with { SnoozedUntil = until } : i)] })] };
    }
}
