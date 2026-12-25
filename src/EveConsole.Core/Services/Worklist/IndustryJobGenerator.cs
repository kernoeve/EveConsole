using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services.Worklist;

/// <summary>
/// Jobs to start, and who should start them.
///
/// Demand comes from two places and is pooled per item, because they are additive but the
/// production is not: inventory rules marked Build, and pending customer orders. An order for an
/// Avatar beside a standing target of one means building two, and planning each separately would
/// make two one-run jobs where the split logic should decide the shape. Whoever is waiting only
/// changes the urgency and the wording.
///
/// Each item's total becomes one or more jobs, assigned to the least capable character who can
/// actually run them — the alt who can build titans should not be filled with work anyone could
/// do, because that capacity is the one thing that cannot be substituted.
///
/// <para><b>A shortfall is not a job.</b> Twenty-five thousand units is a job of 25,000 runs only
/// if a print will carry that many and the player is content to wait a week for any of it. So the
/// shortfall is split: capped by the configured maximum job length, by the blueprint's own run
/// limit, and by the licensed runs left on a copy — then handed out one print per job, since a
/// print is locked for the duration of the job it is in. The pieces can land on different
/// characters and different slots, which is the point.</para>
///
/// <para>Readiness earns its keep here. A job whose materials are not at the structure is
/// Blocked and says what is missing; one that is ready to go but has no free slot is Waiting;
/// only a job that could be started right now is Ready. Because materials are drawn down job by
/// job, a shortfall with enough on hand for two of its five jobs reports exactly that — two
/// Ready, three waiting on materials — rather than one blocked lump. That distinction is the
/// whole reason the tool exists: logging in to start a job and finding the inputs elsewhere is
/// the cost being paid today.</para>
/// </summary>
public class IndustryJobGenerator(
    IDbContextFactory<AppDbContext> dbFactory,
    IndustryAssignmentService       assignment,
    IndustryBlueprintService        blueprints,
    IndustryTimeService             times,
    IndustryDemandService           demands,
    InvLevelService                 invLevels,
    ProductionCalculatorService     production,
    InventionService                invention,
    WorklistSettings                settings) : IWorklistGenerator
{
    public string Id          => "industry_jobs";
    public string DisplayName => WorklistText.SourceIndustryJobs;

    /// <summary>
    /// Time efficiency assumed for runs that have no print at all — a fully researched original,
    /// which is what would be bought. Optimistic, and said so on the row: an assumed duration is
    /// better than a run that never appears in the list.
    /// </summary>
    private const int FullyResearchedTe = 20;

    public async Task<List<WorklistItem>> GenerateAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var parkId = await WorklistSettings.ResolveParkIdAsync(db, settings.IndustryParkId, ct);

        // No early exit on an empty rule set: customer orders are demand in their own right, so
        // a player who tracks orders and keeps no inventory targets still gets jobs.
        var rules = await db.WorklistInvRules.AsNoTracking()
            .Where(r => r.Enabled && r.Action == "Build")
            .ToListAsync(ct);

        // ⚠️ Without a park or anyone to run jobs, every industry generator stands down — jobs,
        // purchases, invention, copies — and Build rules and orders that are waiting got no row at
        // all. One row says why, so a silent list is never the answer to a missing setting.
        if (parkId <= 0) return await SetupMissingAsync(db, rules.Count, WorklistText.IndustrySetupNoPark, ct);

        var candidates = await assignment.LoadCandidatesAsync(ct);
        if (candidates.Count == 0) return await SetupMissingAsync(db, rules.Count, WorklistText.IndustrySetupNoCharacters, ct);

        // Loaded once per run and passed down. Calculate() is pure given a context, so each item
        // costs only arithmetic — and a field would race, since generators run in parallel and
        // two refreshes can overlap.
        var ctx     = await production.LoadContextAsync(parkId, ct);
        var timeCtx = await times.LoadAsync(parkId, ct);

        // Structures by the real facility they are linked to, so a planned job's station can be
        // turned back into the park row whose rigs and security class decide its run time. Only
        // linked structures can be checked for materials either — an unlinked one models rigs
        // but points at no real place, so nothing can be counted there.
        var linked = await db.IndyStructures.AsNoTracking()
            .Where(s => s.ParkId == parkId && s.RealStructureId != null)
            .ToListAsync(ct);
        var structureBySite = linked
            .GroupBy(s => s.RealStructureId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var siteIds = structureBySite.Keys.ToList();

        // Everything sitting in the park's real facilities, in one read. A split turns a handful
        // of items into hundreds of jobs, and a per-job asset query made the generator take
        // seconds; the park's own stock is a few thousand rows, so it is cheaper to hold all of
        // it than to ask repeatedly.
        // Asset safety is excluded everywhere below. A wrap has to be unpacked wherever the game
        // put it and hauled back, so its contents cannot fill a job — and the flag sits only on
        // the wrap itself, so the whole container chain beneath it has to be found.
        var wrapped = await AssetExclusions.UnusableItemIdsAsync(db, ct);

        // Corp stock only counts for corporations the enabled characters are actually in. Being
        // able to see a corporation's hangars is not the same as being able to build from them:
        // a main in a large alliance corp exposes tens of thousands of rows that are other
        // people's, and treating them as material makes every shortfall look filled.
        var corps = await assignment.UsableCorporationsAsync(settings.IncludeNonPersonalCorps, ct);

        // Wider than the candidates above on purpose: this only answers "does the player have one
        // of these at all", which decides whether a blocked job reads as "move it" or "buy one".
        var printOwner = await assignment.PrintOwnershipAsync(settings.IncludeNonPersonalCorps, ct);

        bool Ours(string ownerType, long ownerId) =>
            ownerType != "corporation" || corps is null || corps.Contains(ownerId);

        var siteAssets = (await db.EsiAssets.AsNoTracking()
                .Where(a => siteIds.Contains(a.RootLocationId))
                .Select(a => new { a.ItemId, a.RootLocationId, a.TypeId, a.OwnerId, a.OwnerType, a.Quantity })
                .ToListAsync(ct))
            .Where(a => !wrapped.Excludes(a.ItemId, a.OwnerId) && Ours(a.OwnerType, a.OwnerId))
            .ToList();

        // How far to look before calling something missing. Stock outside this counts as absent,
        // which is the point: material in another region is not material this job can use, and
        // treating it as present would suppress a purchase that genuinely needs making.
        //
        // The extra stations sit on top, because a trade hub is deliberately outside the home
        // region and stock waiting there is still stock in hand.
        var scope = await InvLevelService.ResolveScopeFilterAsync(
            db, settings.IndustryScope, settings.IndustryScopeId, ct);
        if (scope is not null)
        {
            scope.UnionWith(await db.WorklistIndyScopeStations.AsNoTracking()
                .Select(s => s.LocationId).ToListAsync(ct));
            // The park's own facilities are always in scope. A job's inputs sitting in the
            // structure it runs in cannot sensibly be called out of reach.
            scope.UnionWith(siteIds);
        }

        // Split by whose it is, because the two are looked up differently: corp stock at a
        // facility serves any alt whose config includes it, whoever the holding corp is, while
        // personal stock only serves the character it belongs to.
        var stock = new SiteStock(
            siteAssets.Where(a => a.OwnerType == "corporation")
                      .GroupBy(a => (a.RootLocationId, a.TypeId, a.OwnerId))
                      .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity)),
            siteAssets.Where(a => a.OwnerType != "corporation")
                      .GroupBy(a => (a.RootLocationId, a.TypeId, a.OwnerId))
                      .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity)));

        // ⚠️ What has happened since the asset poll — a job started (its materials gone) or
        // delivered (its output here), a contract, a haul — is in the rows already: written on
        // top of the poll as it happens, see AssetActivity. A component delivered ten minutes ago
        // is exactly what the next job at this site is waiting for. Not what a courier is still
        // carrying, which is in no row: a job starts on what is on the shelf.

        // Everything in scope, wherever it sits — assets and running jobs. Separate from the
        // per-site view above and asking a different question: the site view decides whether a
        // job can start now, this one decides whether the material exists at all — a haul or a
        // purchase. Shared with the hauling and purchasing generators, so all three net against
        // the same view of what exists.
        var inScope = await ScopeStock.LoadAsync(db, scope, wrapped, corps, ct);
        var docking = await CapitalDocking.LoadAsync(db, ct);

        // Rig bonuses key off the item's category, which needs the SDE group tree.
        var typeToGroup = ctx.TypeGroupMap.ToDictionary(kv => kv.Key, kv => kv.Value.GroupId);
        var groupInfo   = ctx.GroupCatMap.ToDictionary(
            kv => kv.Key,
            kv => new IndyRigMatching.GroupInfo(kv.Value.GroupId, kv.Value.CategoryId, kv.Value.Name));

        var groups = await db.InvLevelGroups.AsNoTracking()
            .Where(g => rules.Select(r => r.GroupId).Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, ct);

        var demand = await demands.GatherAsync(db, ctx, rules, groups, scope, wrapped, corps, inScope, ct);
        if (demand.Count == 0) return [];

        var items     = new List<WorklistItem>();
        var slotsLeft = candidates.ToDictionary(
            c => c.Config.CharacterId,
            c => new Dictionary<IndustryPool, int>(c.FreeSlots));

        // Materials already spoken for by jobs planned earlier in this pass, keyed by site and
        // type. Without it every job in a split would compare against the same untouched pile
        // and all five would report Ready off one job's worth of stock.
        var ledgerSeed = new Dictionary<(long Site, int TypeId), long>();

        // Jobs that have already started have eaten their materials, and the assets say so: they
        // are taken out of the rows as the job is seen to start (AssetActivity). Nothing to seed.

        // ⚠️ One ledger per corporation the job's character is in. A character builds from its own
        // corporation's hangar and its own: an alt outside the main corporation, building from its
        // own hangar, takes nothing from the corporation's pile, and counted in one ledger its jobs
        // made the corporation's stock look short for everyone else. Characters of one corporation
        // still share one, as they share that hangar.
        var ledgers = new Dictionary<long, Dictionary<(long Site, int TypeId), long>>();
        Dictionary<(long Site, int TypeId), long> LedgerOf(IndustryCandidate who) =>
            ledgers.TryGetValue(who.CorporationId, out var ledger)
                ? ledger
                : ledgers[who.CorporationId] = new Dictionary<(long Site, int TypeId), long>(ledgerSeed);

        // Planning is pure given the context, so the same item at the same size and ME always
        // costs the same. A split is mostly equal-sized jobs off one print, so this collapses a
        // nine-job reaction into two plans instead of nine.
        var planCache = new Dictionary<(int TypeId, long Qty, int Me), Dictionary<int, long>>();


        // Which blueprint makes each item is the calculator's choice, not a fresh one. Some
        // products have an unpublished "Test Reaction Blueprint" alongside the real formula with
        // a tiny output quantity — Tungsten Carbide's yields 20 a run against the real 10,000 —
        // and picking differently from the calculator would plan materials off one blueprint
        // while counting runs off another. It filters those out; reusing its index makes the two
        // agree by construction rather than by both remembering to.
        var demanded = demand.Keys.ToList();
        var bpIds = demanded
            .Select(id => ctx.BlueprintByProduct.GetValueOrDefault(id))
            .OfType<SdeBlueprintProduct>()
            .Select(p => p.TypeId).Distinct().ToList();

        var bpSkills = (await db.SdeBlueprintSkills.AsNoTracking()
                .Where(s => bpIds.Contains(s.TypeId))
                .ToListAsync(ct))
            .GroupBy(s => (s.TypeId, s.Activity))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<SdeBlueprintSkill>)g.ToList());
        var names = await invLevels.GetTypeNamesAsync(demanded, ct);

        var printsByType = await blueprints.LoadAsync(bpIds, ct);

        // Less the copy runs invention will take, where the worklist plans invention.
        var labs       = await InventionService.LabsAsync(db, parkId, ct);
        var scientists = candidates.Where(c => c.Runs(IndustryPool.Science)).ToList();
        if (labs is { Invention: { } lab, Copying: not null } && scientists.Count > 0 && settings.IsSourceEnabled(InventionGenerator.SourceId))
        {
            var needs = await invention.PlanNeedsAsync(
                demand, await demands.BlueprintLevelsAsync(db, ct), ctx, printsByType, printOwner,
                await invention.DecryptorsAsync(ct), settings, scientists, ct);
            var taken = InventionService.SourceRunsTaken(needs, printsByType, printOwner, lab.Site);
            foreach (var prints in printsByType.Values)
                for (var i = 0; i < prints.Count; i++)
                    if (taken.TryGetValue(prints[i].ItemId, out var runs)) prints[i] = prints[i] with { ForInvention = runs };
        }

        // ── Who gets the next job ─────────────────────────────────────────────
        //
        // ⚠️ Re-picked after EVERY job, not sorted once. Sorting once and satisfying each item in
        // full let whichever shelf happened to be emptiest claim a whole scarce component run:
        // six Neurolink cells all went to Phoenix Navy Issues while a Standard Phoenix, a
        // Thanatos and a Moros Navy sat blocked. By the second job the Navy Issue was no longer
        // the emptiest shelf, and nothing was looking.
        //
        // ⚠️ One JOB at a time, not one run. A job is the unit of work — a capital component job
        // may carry a hundred and forty runs, and splitting it to balance shelves to the unit
        // would trade a real efficiency for a tidier number. Plan a whole job, then look again.
        //
        // Orders always outrank shelf-keeping, and priority orders outrank other orders: that is
        // what Priority already encodes, so it stays the first comparison. Coverage only decides
        // between things of equal standing — which in practice is the stock-keeping tier, where
        // the question "who is emptiest" is the whole point.
        var queue = demand.Values
            .Select(x => new PlanState(x))
            .ToList();

        // Every item by type, so a candidate can ask how its dependents are doing right now.
        var byType = queue.ToDictionary(s => s.Demand.TypeId);

        // ── Stock needed where it stands ─────────────────────────────────────
        //
        // What each site's own work will eat, of the stock already there: the materials of every
        // item the park builds at that site, against what the site holds. That stock is not there
        // to be hauled to another site's job.
        //
        // ⚠️ "Owned somewhere in scope" made a material a hauling problem even when every unit of
        // it was waiting for jobs where it stood. 15,868 Auto-Integrity Preservation Seals at the
        // large-ship yard were spoken for by the battleships planned there, and every capital at
        // the capital yard read "Materials not at … : Auto-Integrity Preservation Seal" — a haul
        // nobody could make, so no seal was ever built for them and the capitals stayed stopped.
        var heldForSite = new Dictionary<int, List<(long Site, long Held)>>();
        {
            var localNeed = new Dictionary<(long Site, int TypeId), long>();
            foreach (var s in queue)
            {
                if (s.Demand.Units <= 0 || !ctx.BlueprintByProduct.ContainsKey(s.Demand.TypeId)) continue;
                var plan = await PlanRootJobAsync(ctx, s.Demand.TypeId, s.Demand.Units, ct: ct);
                if (plan?.StationId is not long site) continue;
                foreach (var m in plan.Materials)
                    localNeed[(site, m.MaterialTypeId)] = localNeed.GetValueOrDefault((site, m.MaterialTypeId)) + (long)m.TotalQty;
            }

            var atSite = new Dictionary<(long Site, int TypeId), long>();
            foreach (var ((site, typeId, _), q) in stock.Corp)     atSite[(site, typeId)] = atSite.GetValueOrDefault((site, typeId)) + q;
            foreach (var ((site, typeId, _), q) in stock.Personal) atSite[(site, typeId)] = atSite.GetValueOrDefault((site, typeId)) + q;

            foreach (var ((site, typeId), need) in localNeed)
            {
                var held = Math.Min(need, atSite.GetValueOrDefault((site, typeId)));
                if (held <= 0) continue;
                if (!heldForSite.TryGetValue(typeId, out var list)) heldForSite[typeId] = list = [];
                list.Add((site, held));
            }
        }

        // Of what the queued work actually eats from this item, how much cannot be met.
        //
        // ⚠️ Against the NEED, never the shelf level. Pressurized Oxidizers holds 8 against a
        // level of 950,000, so a level-deficit stays near 1.0 for nineteen jobs and out-ranks
        // everything for all of them, long after the work in front of it has been fed — the rest
        // of that level is shelf, and refilling a shelf stops nobody. Reinforced Carbon Fiber is
        // the same error from the other end: 55% of its level, 795,615 units on hand, nothing
        // stopped for want of it.
        //
        // ⚠️ ShelfHave already includes the output of jobs already running in game, so work in
        // flight counts as arriving rather than as still missing.
        static double Starving(PlanState s)
        {
            var wanted = s.Demand.OrderUnits + s.Demand.ParentUnits;
            if (wanted <= 0) return 0;

            // ⚠️ Accounted, not Planned — the same reason as StillShort above. This scales both
            // blocked counts, so measuring it on Planned pinned them at their opening value for
            // every blocked row of an item and undid the per-row re-evaluation entirely.
            var have = s.Demand.ShelfHave + (s.Demand.Units - s.Remaining);
            return Math.Clamp(1.0 - (double)have / wanted, 0.0, 1.0);
        }

        // How many jobs are stopped for want of this item, AS THINGS STAND THIS PASS.
        //
        // ⚠️ Recomputed, not read off the demand record. Each job planned feeds the need, and
        // once enough is planned to cover it nothing is waiting on this item any more — so its
        // claim on the next slot has to fall to zero even though its shelf is still far from
        // full. A fixed count is what let one item take twenty consecutive slots.
        // Whether a dependent still has work nobody has written down.
        //
        // ⚠️ ACCOUNTED, like every other sort key here. One rule, and this is the one place it
        // was broken: Planned only moves for work that can actually start, so on a chain whose
        // rows are all blocked it never moves at all, and every count built on it freezes.
        // Capital Ship Maintenance Bay carried fin 11 and blkd 11 on all ten of its rows while
        // its coverage climbed from 29.9% to 97.0% beside them.
        //
        // The division that matters is not "said" versus "made" for these columns — they are
        // sort keys, and a sort key has to move as the list grows or it is not sorting anything.
        // Planned keeps its job in the stock and material arithmetic, where crediting a job
        // nobody can run would be a lie about the shelf.
        static bool StillShort(PlanState s) => s.Remaining > 0;

        // Whether a dependent still has work that cannot run: either not yet written down, or
        // written down and blocked.
        //
        // ⚠️ Deliberately NOT StillShort, which is the wrong question to ask about an ancestor.
        // Remaining falls the moment a shortfall is REPORTED, blocked or not — right for a count
        // that has to decay as the list grows, wrong for "is anything above me still stuck".
        // Three Ark runs and a Salvation sat on the list blocked for want of Tungsten Carbide,
        // and because their units had been reported their Remaining read zero: the hulls dropped
        // out of the ancestry of their own bottleneck. Tungsten scored fin 0 with thirteen jobs
        // stopped behind it and sat a band below items holding up one job each.
        //
        // Planned only moves for work that can actually start, which is exactly the question.
        static bool StillWaiting(PlanState s) => s.Planned < s.Demand.Units;

        int BlockedNow(PlanState s)
        {
            var starving = Starving(s);
            if (starving <= 0) return 0;

            var n = 0;
            foreach (var t in s.Demand.Dependents)
                if (byType.TryGetValue(t, out var dep) && StillShort(dep)) n++;

            // ⚠️ Scaled by how much of the need is still unmet, so the count falls with EVERY
            // job rather than in one step at the end. Twenty-three dependents share one shortfall:
            // planning a quarter of it feeds roughly a quarter of them, and the item's claim on
            // the next slot should shrink accordingly. Counting them all until the last unit is
            // planned, then dropping to nothing, is what let one item hold the top of the list
            // for seven consecutive passes with an unchanging 23 beside it.
            return (int)Math.Ceiling(n * starving);
        }

        // For each blocked final job planned so far, what it must have BUILT: its shortages that
        // cannot be hauled to it. Gathered at the top of every pass from the rows the last pass
        // wrote, so a part's claim reflects the jobs actually stopped. See FinalBottleneck.
        var blockedFinalNeeds = new List<HashSet<int>>();
        var rowsSeen = 0;

        // What the operation sells: a final product, or anything a customer has ordered — the
        // ordered item is the product being sold, whether or not a rule calls it final. Only for
        // what holds jobs up; the stock bands still go by the rule's flag.
        static bool Sold(PlanState s) => s.Demand.IsFinal || s.Demand.OrderUnits > 0;
        void NoteBlockedFinals()
        {
            for (; rowsSeen < items.Count; rowsSeen++)
            {
                var row = items[rowsSeen];
                if (row.Readiness != WorklistReadiness.Blocked || row.Shortages.Count == 0) continue;
                if (!byType.TryGetValue(row.TypeId, out var final) || !Sold(final)) continue;
                var needs = row.Shortages.Where(m => m.MustBuy).Select(m => m.TypeId).ToHashSet();
                if (needs.Count > 0) blockedFinalNeeds.Add(needs);
            }
        }

        // Each item's dependents as a set, for the held-up test above. Fixed for the run.
        var dependentSets = new Dictionary<int, IReadOnlySet<int>>();
        IReadOnlySet<int> DependentsOf(PlanState s) =>
            dependentSets.TryGetValue(s.Demand.TypeId, out var set)
                ? set
                : dependentSets[s.Demand.TypeId] = s.Demand.Dependents as IReadOnlySet<int> ?? s.Demand.Dependents.ToHashSet();

        // How much finished output stands behind this item — what the operation sells or flies,
        // rather than every task of any kind.
        //
        // ⚠️ A final product counts ITSELF. Dependents are the things that CONSUME an item, and
        // nothing consumes a hull, so counting only dependents scored every finished product zero
        // on the one key meant to protect it. Its components each scored one for blocking it — so
        // the parts outranked the ship, and the moment they were made the hull dropped level with
        // any intermediate being built to top up a shelf. The flag exists precisely to stop a
        // titan queueing behind stock work.
        //
        // ⚠️ And only the final JOBS that are blocked for want of it, or of something made from
        // it — never every final it happens to feed, and never on its own low coverage. A part
        // no planned final job is short of stops nothing today. See FinalBottleneck for the
        // Core Temperature Regulator and Tungsten Carbide cases.
        double BlockedFinalNow(PlanState s)
        {
            var starving = Starving(s);
            return starving <= 0 ? 0 : ((Sold(s) ? 1 : 0) + JobsHeldUpNow(s)) * starving;
        }

        // How many blocked sold jobs this item holds up, this pass — read by the sort key above
        // and by the band in LivePriority, so counted once a pass and cleared at its top.
        var jobsHeldUpThisPass = new Dictionary<int, int>();
        int JobsHeldUpNow(PlanState s)
        {
            if (jobsHeldUpThisPass.TryGetValue(s.Demand.TypeId, out var n)) return n;
            return jobsHeldUpThisPass[s.Demand.TypeId] = FinalBottleneck.JobsHeldUp(
                s.Demand.TypeId,
                Starving(s),
                DependentsOf(s),
                blockedFinalNeeds,
                // An item with no demand of its own here is not short of anything this run.
                t => byType.TryGetValue(t, out var m) ? Starving(m) : 0.0);
        }

        // What the item's OWN shelf justifies, measured where that shelf stands NOW.
        //
        // ⚠️ OwnPriority is stamped once, during the demand walk, from the coverage the item had
        // before anything was planned. It was the last key here still frozen: an item that fell
        // out of the serving band settled on whatever number its coverage bought at that moment
        // and held it for every remaining row, so its jobs arrived as a block at 78, or at 71,
        // instead of sliding down the band as the shelf filled and letting other items in
        // between. Recomputing it is what lets several items rise together rather than one
        // running to completion first.
        //
        // Two bands are deliberately left alone. An order's is not a shelf measurement and does
        // not decay with stock — it expires through orderStillShort instead. Housekeeping means
        // the rule declined to fire at all, and an item whose shelf is comfortably full has no
        // claim to the bottom of the stock band either.
        int OwnLive(PlanState s)
        {
            var own = s.Demand.OwnPriority;

            // An order's band is not a shelf measurement and does not decay with stock; it
            // expires through orderStillShort instead.
            if (own >= WorklistPriority.OrderDriven) return own;

            // No shelf rule covers this item, so there is no band for it to sit in.
            var level = s.Demand.ShelfLevel;
            if (level <= 0) return own;

            // ⚠️ THE SHELF IS FILLED LAST. Stock on hand and in build is allocated to the orders
            // and jobs that consume this item first; only what survives that is on the shelf.
            //
            // 561 Capital Ship Maintenance Bays against a level of 500 reads as full until you
            // notice the capitals above want far more than 561 of them. Every one is spoken for,
            // the shelf holds none — and because the rule was evaluated on the raw figure it
            // declined to fire, so the item never received a band at all and fell to
            // Housekeeping with all of that work still in front of it.
            //
            // Measured here rather than at the rule, because what the jobs above consume is only
            // known once the tree has been walked, and by then the rule has already been asked.
            var accounted = s.Demand.Units - s.Remaining;
            var consuming = s.Demand.OrderUnits + s.Demand.ParentUnits;
            var onShelf   = Math.Max(0, s.Demand.ShelfHave + accounted - consuming);

            // Below a final, the shelf alone says too little: see ForStockCoverage.
            if (!s.Demand.IsFinal)
                return WorklistPriority.ForStockCoverage(s.Demand.ShelfHave + accounted, consuming, level);

            return WorklistPriority.ForFinalStock(Math.Clamp(100.0 * onShelf / level, 0.0, 100.0));
        }

        // What this item is worth to the most urgent thing STILL waiting on it.
        //
        // ⚠️ Re-evaluated every pass, like coverage and the blocked counts. Priority is stamped
        // once during the demand walk and inherited down the whole tree, so without this an item
        // keeps an order's urgency after that order's chain has been planned out — and holds the
        // top of the list on the strength of work that is no longer outstanding. Falling back to
        // what the item's own demand justifies is what lets the urgency expire.
        int LivePriority(PlanState s)
        {
            // ⚠️ An item's demand is a MIXTURE and its priority is one number, which is the
            // whole fault. Reinforced Carbon Fiber holds 795,615 units: the Ravens and
            // Apocalypses waiting on it are already fed, and every further unit is shelf — its
            // level asks for 1,450,000. Both halves shared the 220 the orders conferred, so
            // twenty jobs of pure shelf-filling sat at order priority ahead of everything else.
            //
            // Inherited urgency lasts exactly as long as the order-driven portion is short. Once
            // enough is on hand or planned to feed the work above, what remains is a stocking
            // job and falls back to what the item's own demand justifies.
            // Against the ORDER-DRIVEN units only. What the shelf also wants is a stocking job
            // and has never been what the order was waiting for.
            var forOrders = s.Demand.OrderDriven;
            var orderStillShort = forOrders > 0 && s.Demand.ShelfHave + s.Planned < forOrders;

            // ⚠️ The same test for what the chain above wants. An item's demand is a MIXTURE and
            // its priority is one number: Reinforced Carbon Fiber feeds the capital chain AND
            // carries a level of its own asking for a million more. Once enough is on hand or
            // planned to feed everything above it, every further unit is buffer — and buffer
            // work does not get to keep the priority the chain conferred, or twenty reaction
            // jobs rebuilding a stockpile sit level with the parts a titan is waiting for.
            var forParents = s.Demand.ParentUnits;
            // ⚠️ Against ACCOUNTED units, like Coverage — not Planned. This decides an ORDERING
            // question, and a blocked row has said its part for the chain as much as a startable
            // one has. Measured on Planned it could never expire on an item whose rows are
            // blocked, because Planned is exactly what a blocked row does not move: Pressurized
            // Oxidizers held 80 for its entire run of jobs, and the shelf-refilling tail that
            // ought to have dropped into the stock band never did.
            var accountedForChain = s.Demand.Units - s.Remaining;
            var chainStillShort =
                forParents > 0 && s.Demand.ShelfHave + accountedForChain < forParents;

            // ⚠️ ONLY order urgency expires. Returning OwnPriority outright for anything not
            // order-driven threw away every other kind of inherited priority with it, and an
            // item nothing had ordered kept only what its own rule justified — nothing, for a
            // component with no shelf level of its own.
            //
            // Genetic Lock Preserver sat at Housekeeping 30 with sixteen final products waiting
            // on it and nineteen tasks stopped behind it. The neurolink chain feeds every
            // capital hull we build; it is the biggest bottleneck on the board and it was at the
            // floor, beneath work blocking nothing, because no customer had ordered it by name.
            var best = OwnLive(s);

            foreach (var t in s.Demand.Dependents)
            {
                if (!byType.TryGetValue(t, out var dep) || !StillWaiting(dep)) continue;

                // ⚠️ The ancestor's OWN priority, not its inherited one. Dependents is closed over
                // the whole chain above an item, so the highest own-priority among the ancestors
                // still asking for something IS the inherited value — computed here, every pass,
                // rather than read from a number stamped in whatever order the walk happened to
                // visit things. That stamp is why priority stopped partway down a deep tree.
                var candidate = OwnLive(dep);

                if (candidate >= WorklistPriority.OrderDriven)
                {
                    // Order urgency, and only order urgency, lapses once the order-driven portion
                    // of THIS item is fed. Reinforced Carbon Fiber holds 795,615 units: the Ravens
                    // and Apocalypses are satisfied and every further unit is shelf, so it must
                    // stop borrowing their 220. An order carries its whole tree at its own number,
                    // uncapped, because the whole tree is genuinely that urgent.
                    if (!orderStillShort) continue;
                }
                else
                {
                    // Nothing above is still short of this, so what is left is the item's own
                    // buffer. It falls back to what its own level justifies.
                    if (!chainStillShort) continue;

                    // ⚠️ A FINAL's band only while a sold job is actually stopped for this item,
                    // or for something made from it. Core Temperature Regulators kept 80 for
                    // feeding Capital Core Temperature Regulators the hulls' levels still wanted,
                    // with every capital regulator job waiting on its blueprint and no hull short
                    // of one — and took the fiber ahead of conduits a hull would need next. A band
                    // from a stock rule below the final band still comes down as before.
                    if (candidate >= WorklistPriority.ServesOther && JobsHeldUpNow(s) == 0) continue;

                    // ⚠️ An item with a level of its own is ranked on its own coverage. Handed down
                    // from an emptier stock item above it, Core Temperature Regulators at 85% took the
                    // number of a capital part at 38% and went ahead of conduits at 17%. Only an item
                    // with no level has nothing else to go on. A sold job stopped for it still counts.
                    if (candidate < WorklistPriority.ServesOther && s.Demand.ShelfLevel > 0) continue;

                    // ⚠️ Capped at ServesOther. Serving a hull is worth less than being the hull,
                    // or the parts sort above the ship and the emptiest hull on the board drags
                    // every shared component up to its own number.
                    candidate = Math.Min(candidate, WorklistPriority.ServesOther);
                }

                if (candidate > best) best = candidate;
            }

            return best;
        }

        // How full this item is against everything asked of it — the work AND the shelf.
        //
        // ⚠️ A share, never a unit count. Units are not comparable between items: fifty thousand
        // oxidizers and one Neurolink Protection Cell are not two numbers to sort.
        static double Coverage(PlanState s)
        {
            var total = s.Demand.ShelfLevel + s.Demand.OrderUnits + s.Demand.ParentUnits;
            if (total <= 0) return 1.0;

            // ⚠️ ACCOUNTED, not planned. Planned is what will really fill the shelf, and the
            // material and stock arithmetic must keep using it — crediting a blocked job with
            // stock it cannot make would send the next real job to whoever looks emptiest after
            // that fiction.
            //
            // Ordering asks a different question: how much of this item is still unsaid. A
            // blocked row has said its part. Measured on Planned, a blocked item looked exactly
            // as starved after its rows were written as before, so the picker chose it again on
            // the very next pass and its rows came out as one undifferentiated block — never
            // interleaving with the work the planner would really have recommended between them.
            // A waiting job already behaves this way; it counts because it is not blocked.
            var accounted = s.Demand.Units - s.Remaining;

            return (double)(s.Demand.ShelfHave + accounted) / total;
        }

        // Prints already planned against in this pass. See where it is applied for why the real
        // LockedInJob flag is not enough on its own.
        var printsCommitted = new HashSet<long>();

        // ⚠️ The ones among them that are not working yet: free in EVE, spoken for by a job with no
        // slot, or by one short of every material. Whatever queues behind those is held up by the
        // slot or the material. Only a print running, or going to a job that can start now, is in
        // use, and "the blueprint is busy" may be said only when that is all of them.
        var printsNoSlot = new HashSet<long>();
        var printsShort  = new HashSet<long>();

        // Slots spoken for by jobs that only a print is stopping: a print arriving starts them, so
        // the jobs behind them cannot count on those slots either. See where it is read.
        var slotsSpoken = new Dictionary<(long Character, IndustryPool Pool), int>();

        // Counts the passes, so a row can say where the plan reached it. See
        // WorklistItem.PlanSequence for why the value has to travel with the item.
        var planSeq = 0;

        while (true)
        {
            NoteBlockedFinals();
            jobsHeldUpThisPass.Clear();

            var state = queue
                .Where(s => !s.Done)
                // ⚠️ Priority first, and every key below it re-evaluated on every pass. An
                // order outranks work nobody is waiting for, and that is deliberate; what is not
                // deliberate is an item keeping an order's urgency after the order is settled.
                // All four keys move as jobs are planned — see LivePriority, BlockedNow and
                // Coverage. A key that is stamped once and never revisited hands the top of the
                // list to whichever item won the first pass.
                .OrderByDescending(LivePriority)
                .ThenByDescending(BlockedFinalNow)
                .ThenByDescending(BlockedNow)
                .ThenBy(Coverage)
                .ThenBy(s => s.Demand.TypeId)
                .FirstOrDefault();

            if (state is null) break;

            // ⚠️ Finished unless this visit makes progress. The body below leaves by a dozen
            // routes — no print, no site, nothing affordable — and any one of them returning to
            // the picker with the item still outstanding would choose it again forever. Opting IN
            // to another visit is the only version of this that cannot spin.
            state.Done = true;
            var seq = ++planSeq;

            // TEMPORARY: captured before this pass changes anything, so a row shows the
            // numbers that actually chose it.
            var dbgPrio  = LivePriority(state);
            var dbgFinal = (int)Math.Ceiling(BlockedFinalNow(state));
            var dbgBlock = BlockedNow(state);
            var dbgCover = Coverage(state);

            // The body sees a demand for what is still outstanding, so a second visit plans the
            // rest rather than the whole thing again.
            var d = state.Demand with { Units = state.Remaining };
        {
                var product = ctx.BlueprintByProduct.GetValueOrDefault(d.TypeId);
                if (product is null) continue;   // nothing makes it — a Buy rule's job, not this

                var name       = names.GetValueOrDefault(d.TypeId, string.Format(WorklistText.TypeWithId, d.TypeId));
                // For the titles, which are screen text. TypeName goes on carrying the English.
                var shown      = SdeNames.Type(d.TypeId, name);
                var isReaction = product.Activity == "reaction";
                var pool       = isReaction ? IndustryPool.Reaction : IndustryPool.Manufacturing;
                var required   = bpSkills.GetValueOrDefault((product.TypeId, product.Activity), []);
                var eligible   = IndustryAssignmentService.EligibleFor(candidates, pool, required);

                // An inventory level is more urgent the emptier it is, so the priority carries
                // how far below target it has fallen rather than treating every shortfall alike.
                //
                // ⚠️ The LIVE value, the same one the ordering uses. Blocked rows took the stamped
                // walk priority instead, which is uncapped and never expires, so an item read 84
                // while it could not start and 80 once it could — the same work, ranked above
                // itself for being stuck. Their prio column shows this number directly, since a
                // row that was never planned has no sort keys of its own.
                var priority = LivePriority(state);

                var head = d.Head;

                if (eligible.Count == 0)
                {
                    items.Add(Unstartable(d.TypeId, name, priority, pool, d.Units,
                        string.Format(WorklistText.JobDetailBuild, head, d.Units),
                        required.Count > 0
                            ? WorklistText.BlockedNoSkilledCharacter
                            : WorklistText.BlockedNoCharacterRunsActivity));
                    continue;
                }

                // Where the park sends this job. Facility assignment is by category, not by
                // quantity, so one probe at the full shortfall settles it for every split.
                // The site's name only goes into the rows' text, so the facility the park links to
                // is named as the screen names it. The park's own label for its structure, the
                // fallback, is the user's words and stays as they are.
                var probe    = await PlanRootJobAsync(ctx, d.TypeId, d.Units, ct: ct);
                var siteId   = d.BoundSite ?? probe?.StationId;
                var siteName = d.BoundSite is { } boundTo && boundTo != probe?.StationId
                                   ? structureBySite.GetValueOrDefault(boundTo)?.DisplayName
                                     ?? string.Format(WorklistText.LocationWithId, boundTo)
                             : probe?.StationName.Length > 0 ? SdeNames.Location(probe.StationId ?? 0, probe.StationName)
                             : probe?.StructureName ?? "";

                if (siteId is null)
                {
                    items.Add(Unstartable(d.TypeId, name, priority, pool, d.Units,
                        string.Format(WorklistText.JobDetailBuild, head, d.Units),
                        siteName.Length > 0
                            ? string.Format(WorklistText.BlockedSiteNotLinked, siteName)
                            : WorklistText.BlockedNoLinkedStructure));
                    continue;
                }

                structureBySite.TryGetValue(siteId.Value, out var structure);
                var catKey = IndyRigMatching.ItemCategoryKey(
                                 d.TypeId, isReaction, typeToGroup, groupInfo);

                var reaches = eligible
                    .Select(c => WorklistIndyCharReach.Of(c, corps))
                    .ToList();

                // Below a final, no more than the jobs are short of while they are short at all. The
                // rest gets another visit, whatever becomes of this job: see UnitsForNextJob.
                var unitsNext = state.Demand.IsFinal
                    ? d.Units
                    : WorklistPriority.UnitsForNextJob(
                          d.Units,
                          state.Demand.ShelfHave + (state.Demand.Units - state.Remaining),
                          state.Demand.OrderUnits + state.Demand.ParentUnits,
                          state.Demand.ShelfLevel);
                var cappedForJobs = unitsNext < d.Units;

                var runsNeeded = IndustryJobSplit.RunsFor(unitsNext, Math.Max(1, product.Quantity));

                // ⚠️ Minus the prints this pass has already committed. UsableAt filters on
                // LockedInJob, which is what EVE says right now — it knows nothing about a job
                // this run has just planned. That was harmless while an item was visited once and
                // the split handed each print one job; with the item revisited between jobs the
                // same free BPO was offered again, and a second Chimera was recommended against
                // the one original that exists.
                var usable = IndustryBlueprintService.UsableAt(
                    printsByType.GetValueOrDefault(product.TypeId, []), siteId.Value, reaches);

                var prints = usable.Where(p => !printsCommitted.Contains(p.ItemId)).ToList();

                // ⚠️ Having no usable print is NOT a reason to stop planning. Both of these cases
                // used to bail out here with a single "N needed" row: no runs, no ME, no sequence,
                // no sort keys. The work never became jobs at all — Capital Doomsday Weapon Mount
                // sat as "857 needed" while Capital Clone Vat Bay beside it was properly broken
                // into runs, purely because one had a free print and the other did not.
                //
                // A blueprint is just another thing a job waits on. The split below plans the
                // whole shortfall against whatever prints exist; with none, every run comes back
                // unassigned, and the block that handles unassigned runs sizes them against the
                // print that WOULD be used — the best owned, or the default research level for one
                // that would be bought — and emits real job rows carrying the reason. That path
                // already distinguishes "busy in a job", "none free here" and "none owned".

                var split = IndustryJobSplit.Plan(
                    runsNeeded,
                    print => IndustryTimeService.PerRunSeconds(
                                 timeCtx, product.TypeId, isReaction, print.Te,
                                 structure, catKey, eligible[0].Skills),
                    settings.MaxJobDaysFor(pool),
                    prints);

                // What a job stopped for materials wants, for what a haul would do for it.
                List<WorklistBillLine> BillOf(Dictionary<int, long> mats, IndustryCandidate who,
                                              Dictionary<(long, int), long> taken) =>
                    [.. mats.Select(m => new WorklistBillLine(
                            m.Key, ctx.TypeNames.GetValueOrDefault(m.Key, string.Format(WorklistText.TypeWithId, m.Key)),
                            m.Value,
                            Math.Max(0, stock.Reachable(siteId.Value, m.Key, who) - taken.GetValueOrDefault((siteId.Value, m.Key))))
                        { Print = ctx.BpTypeIds.Contains(m.Key) ? PrintKind.Copy : PrintKind.None })];

                // Why a job cannot start for its materials, named by what would fix it.
                string MaterialsWhy(IReadOnlyList<MissingMaterial> short_)
                {
                    // Named as the screen shows them: these only go into the sentence. The
                    // shortages recorded with the row keep the English.
                    string Item(int typeId, string english) =>
                        ItemRef.Of(typeId, english, ctx.BpTypeIds.Contains(typeId) ? PrintKind.Copy : PrintKind.None);
                    var haul = short_.Where(m => !m.MustBuy).Select(m => Item(m.TypeId, m.Name)).ToList();
                    var buy  = short_.Where(m =>  m.MustBuy && !m.CannotDock).Select(m => Item(m.TypeId, m.Name)).ToList();
                    var hull = short_.Where(m =>  m.CannotDock).Select(m => Item(m.TypeId, m.Name)).ToList();

                    if (hull.Count > 0)
                    {
                        var built = string.Format(WorklistText.BlockedHullCannotDock, Names(hull), siteName);
                        return haul.Count + buy.Count == 0
                            ? built
                            : built + "; " + MaterialsWhy([.. short_.Where(m => !m.CannotDock)]);
                    }

                    // With the scope's name where there is one: "not owned" means nothing
                    // owned in that region, which is not the same claim as nothing anywhere.
                    var scopePlace = settings.IndustryScopePlace;
                    return buy.Count == 0
                        ? string.Format(WorklistText.BlockedMaterialsNotAt, siteName, Names(haul))
                        : haul.Count == 0
                            ? scopePlace.Length > 0
                                ? string.Format(WorklistText.BlockedNotOwnedIn, scopePlace, Names(buy))
                                : string.Format(WorklistText.BlockedNotOwned, Names(buy))
                            : scopePlace.Length > 0
                                ? string.Format(WorklistText.BlockedNotOwnedInElsewhere,
                                                scopePlace, Names(buy), Names(haul))
                                : string.Format(WorklistText.BlockedNotOwnedElsewhere, Names(buy), Names(haul));
                }

                // ⚠️ One job, then back to the picker. The split still plans the whole remaining
                // shortfall — that is what sizes this job and what the "of N" wording counts —
                // but only the first is taken, because by the time it is installed this item may
                // no longer be the emptiest shelf in the yard.
                for (var i = 0; i < split.Jobs.Count && i < 1; i++)
                {
                    var job = split.Jobs[i];

                    // ⚠️ Spoken for, whatever becomes of the row below. One print runs one job at
                    // a time, so once this pass has planned against it — startable, waiting on a
                    // slot, or blocked for material — it is not available to plan against twice.
                    printsCommitted.Add(job.Print.ItemId);

                    // Whoever can reach this print, can run this activity, and has a slot free.
                    // Reach is checked per print because a copy in a personal hangar is usable
                    // by exactly one alt, whatever the corp hangar holds.
                    var owner = eligible.FirstOrDefault(c =>
                        WorklistIndyCharReach.Of(c, corps).CanUse(job.Print)
                        && slotsLeft[c.Config.CharacterId].GetValueOrDefault(pool) > 0);

                    var busy = owner is null;
                    owner ??= eligible.FirstOrDefault(c =>
                        WorklistIndyCharReach.Of(c, corps).CanUse(job.Print))
                        ?? eligible[0];

                    // What earlier jobs of this pass have taken from the piles this character uses.
                    var committed = LedgerOf(owner);

                    var perRun = (long)Math.Max(1, product.Quantity);

                    // Materials for this job at this print's ME, against what is left at the site
                    // after the jobs already planned in this pass.
                    var needed  = await MaterialsFor(job.Runs);
                    var missing = MissingAtSite(
                        stock, inScope, ctx, owner, needed, siteId.Value, committed, heldForSite, docking);

                    // ── How much of this job can actually start ───────────────────────
                    //
                    // ⚠️ The whole point of this branch. Sizing a job to the entire shortfall and
                    // then refusing to start it means nothing is built until every last unit of
                    // material is on hand — and with orders still arriving, that moment may never
                    // come. Production stalls behind a job that was never startable, and the
                    // components waiting on it stall behind that.
                    //
                    // So a job the materials cannot cover is cut where the materials run out:
                    // one row that can be installed now, and one for the rest that names what is
                    // missing. Nothing is lost — the second row is the same work, still counted.
                    var runnable = missing.Count == 0
                        ? job.Runs
                        : await AffordableRunsAsync(job.Runs);

                    // ⚠️ Only a job that can start is cut to its materials. One waiting on a slot
                    // needs a slot, and by the time it has one the stock will have moved: if a run
                    // of it could go today, the slot is what stops it. It reads as short of materials
                    // only when not one run could go, which a slot would not change.
                    if (busy && runnable > 0) runnable = job.Runs;

                    if (runnable <= 0) printsShort.Add(job.Print.ItemId);
                    else if (busy)     printsNoSlot.Add(job.Print.ItemId);

                    // What the startable half takes. Used only to measure the remainder honestly:
                    // those materials are spoken for by the first row, so counting them as available
                    // to the second would understate the shortage.
                    var claimed = committed;

                    if (runnable > 0)
                    {
                        var mats = runnable == job.Runs ? needed : await MaterialsFor(runnable);

                        if (runnable < job.Runs)
                        {
                            claimed = new Dictionary<(long, int), long>(committed);
                            foreach (var (typeId, qty) in mats)
                                claimed[(siteId.Value, typeId)] =
                                    claimed.GetValueOrDefault((siteId.Value, typeId)) + qty;
                        }

                        // Waiting rather than Ready when every slot is busy: real information,
                        // and different from being unable to do it at all.
                        var readiness = busy ? WorklistReadiness.Waiting : WorklistReadiness.Ready;
                        var blockedBy = busy ? WorklistText.WaitingAllSlotsBusy : "";

                        // A slot is only taken by a job that can actually start.
                        if (!busy) slotsLeft[owner.Config.CharacterId][pool] -= 1;

                        // ⚠️ Materials are reserved only by a job that can start. They used to be reserved
                        // by any job planned, including one waiting on a slot, so with reaction slots
                        // full the queue spent the stock on paper and the jobs behind it read "short of
                        // materials" while the materials sat in the hangar, beside jobs that could not
                        // have used them. A job is short of what the jobs really starting leave it.
                        if (!busy)
                            foreach (var (typeId, qty) in mats)
                                committed[(siteId.Value, typeId)] =
                                    committed.GetValueOrDefault((siteId.Value, typeId)) + qty;

                        Emit(runnable, readiness, blockedBy, "",
                             runnable < job.Runs
                                 ? " " + string.Format(WorklistText.JobCutToMaterials, job.Runs - runnable)
                                 : "");
                    }

                    // ── The rest, if the materials did not reach ──────────────────────
                    if (runnable < job.Runs)
                    {
                        // Named by what would fix it. "Not here" and "not owned" both stop the
                        // job, but one is answered by a hauler and the other by a wallet.
                        //
                        // ⚠️ Measured against the remainder, not the whole job. Once the runnable
                        // half has claimed its share, what is short is what the rest still needs
                        // — and naming a material the first row just consumed all of would send
                        // someone hunting for a shortage that the plan itself created.
                        var restRuns = job.Runs - runnable;
                        var restMats = await MaterialsFor(restRuns);
                        var short_   = MissingAtSite(
                            stock, inScope, ctx, owner, restMats, siteId.Value, claimed, heldForSite, docking);

                        var why = MaterialsWhy(short_);

                        // ⚠️ A distinct key, so this and the startable half snooze and age
                        // separately. The startable half keeps the original key: it is the row
                        // that was already there, and moving it would reset its age and silently
                        // drop a snooze the moment materials ran short.
                        Emit(restRuns, WorklistReadiness.Blocked, why,
                             runnable > 0 ? ":short" : "",
                             runnable > 0 ? " " + WorklistText.JobRestWaiting : "",
                             // ⚠️ The same list the sentence above was built from, kept whole.
                             // What is short and whether it is owned at all is the input to every
                             // material bottleneck question, and it was being thrown away here.
                             // A print short here is a copy bought by the run (see PrintLabel).
                             short_.Select(m => new WorklistShortage(
                                        m.TypeId, m.Name, m.Short, m.Wanted, m.MustBuy)
                                        { Print = ctx.BpTypeIds.Contains(m.TypeId) ? PrintKind.Copy : PrintKind.None })
                                   .ToList(),
                             BillOf(restMats, owner, claimed));
                    }

                    // Builds one row for part or all of this planned job.
                    void Emit(int runs, WorklistReadiness readiness, string blockedBy,
                              string keySuffix, string extraDetail,
                              IReadOnlyList<WorklistShortage>? shortages = null,
                              IReadOnlyList<WorklistBillLine>? bill = null)
                    {
                        var produced = runs * perRun;

                        // Name first. The column sorts on this string, and a leading run count
                        // sorts by digit — scattering the several jobs of one split across the
                        // whole list.
                        var runsText = product.Quantity > 1
                            ? string.Format(WorklistText.JobTitleRunsMaking, shown, runs, produced)
                            : string.Format(WorklistText.JobTitleRuns, shown, runs);

                        // Which piece of a split this is, named only on a real split.
                        var shortText = split.Jobs.Count > 1
                            ? string.Format(WorklistText.JobDetailShortOf, head, d.Units, job.Index, job.Of)
                            : string.Format(WorklistText.JobDetailShort, head, d.Units);

                        // Scaled: job.Seconds covers the whole planned job, and a row for part of
                        // it that quoted the whole duration would be wrong in the direction that
                        // matters — it would look like the longer job someone was trying to avoid.
                        var seconds  = job.Runs > 0 ? job.Seconds * runs / job.Runs : 0;
                        var duration = IndustryJobSplit.Duration(seconds);
                        var durText  = duration.Length > 0 ? $" ~{duration}." : "";

                        // Points at the rows rather than replacing them. This used to be the ONLY
                        // mention of those runs, which is how a need for 3,375 showed up as one
                        // 40-run task; they are their own blocked rows now, and this says so.
                        var leftover = i == split.Jobs.Count - 1 && split.RunsUnassigned > 0
                            ? " " + string.Format(WorklistText.JobRunsNoFreePrint, split.RunsUnassigned)
                            : "";

                        // Named only on a real split. A job well under the configured length looks
                        // like a miscalculation unless it says what stopped it, and the usual
                        // answer is the blueprint's own run cap rather than the clock.
                        var capText = split.Jobs.Count == 1 && split.RunsUnassigned == 0 ? "" : job.Cap switch
                        {
                            SplitCap.GameLimit => " " + WorklistText.JobCapGameLimit,
                            SplitCap.CopyRuns  => " " + WorklistText.JobCapCopyRuns,
                            SplitCap.JobLength => " " + string.Format(WorklistText.JobCapJobLength,
                                                                      settings.MaxJobDaysFor(pool)),
                            _                  => "",
                        };

                        items.Add(new WorklistItem
                        {
                            // No character in the key. Assignment can legitimately move between
                            // refreshes as slots free up, and a key that moved with it would reset
                            // the item's age and silently drop its snooze. The index keeps the
                            // pieces of one split independently snoozable.
                            Key           = $"industry_job:{d.TypeId}:{job.Index}{keySuffix}",
                            Pool          = pool,
                            // The print the materials above were planned against, so the row can say
                            // what its quantities and its duration were worked out from.
                            BlueprintMe   = job.Print.Me,
                            BlueprintTe   = job.Print.Te,
                            Source        = Id,
                            Kind          = WorklistKind.Job,
                            Title         = runsText,
                            Quantity      = produced,
                            Detail        = shortText
                                          + " " + string.Format(WorklistText.PrintAt, job.Print.Describe(), siteName)
                                          + $"{durText}{capText}{(cappedForJobs ? " " + WorklistText.JobSizedToJobsShort : "")}{extraDetail}{leftover}",
                            Readiness     = readiness,
                            BlockedBy     = blockedBy,
                            Shortages     = shortages ?? [],
                            Bill          = bill ?? [],
                            Runs          = runs,
                            HasSlot       = !busy,
                            // ⚠️ Only a job that can start names a character. An owner is still picked
                            // above — material reach is per character, so the check needs one — but
                            // reporting it on a job that cannot run reads as an instruction, and the
                            // fallback owner is whoever comes first in the eligible list. Every
                            // blocked and waiting job in the run landed on that same alt, a queue
                            // they could never work through and which says nothing about who will
                            // actually take the job once it frees up.
                            CharacterId   = readiness == WorklistReadiness.Ready ? owner.Config.CharacterId   : 0,
                            CharacterName = readiness == WorklistReadiness.Ready ? owner.Config.CharacterName : "",
                            LocationId    = siteId.Value,
                            LocationName  = siteName,
                            TypeId        = d.TypeId,
                            TypeName      = name,
                            Priority      = priority,
                            Blocks        = d.Blocks,
                            PlanSequence  = seq,
                            SortPriority     = dbgPrio,
                            SortBlockedFinal = dbgFinal,
                            SortBlocked      = dbgBlock,
                            SortCoverage     = dbgCover,
                        });

                        // ⚠️ Progress recorded here, at the one place a job is actually planned,
                        // and only for work that will actually happen. The shelf is that much
                        // fuller, which is what sends the next job somewhere else — and asking
                        // for another visit only when something was planned is what stops the
                        // picker returning to the same item forever.
                        //
                        // ⚠️ Accounted for either way, credited only if it will happen. These are
                        // two different questions and they were answered by one branch.
                        //
                        // Planned is what raises coverage, so a row saying "these 40 runs have no
                        // material" must not move it: crediting work nobody can do sends the next
                        // real job to whoever looks emptiest AFTER that fiction.
                        //
                        // ⚠️ Remaining is not that. It is what is still UNREPORTED, and a blocked
                        // row has reported its units — they are on the list, with a reason. Leaving
                        // them in brought the picker back to the same item to describe the identical
                        // remainder again: one Capital Clone Vat Bay shortfall put "12 run(s)" and
                        // "140 run(s)" under sequence 240 and the very same pair under 250. The
                        // jobs in this list have to add up to what is being asked for.
                        var accounted = (long)runs * Math.Max(1, product.Quantity);
                        state.Remaining -= accounted;

                        if (readiness != WorklistReadiness.Blocked)
                        {
                            state.Planned += accounted;

                            // Another visit only where something real happened. An item whose
                            // whole remainder came back blocked has had its say.
                            if (state.Remaining > 0) state.Done = false;
                        }
                    }

                    // Materials for a given run count on this print, cached across the search.
                    async Task<Dictionary<int, long>> MaterialsFor(int runs)
                    {
                        var qty = runs * perRun;
                        var key = (d.TypeId, qty, job.Print.Me);
                        if (!planCache.TryGetValue(key, out var mats))
                            planCache[key] = mats =
                                await MaterialsForAsync(ctx, d.TypeId, qty, job.Print.Me, ct);
                        return mats;
                    }

                    /// <summary>
                    /// The largest run count below <paramref name="ceiling"/> whose materials are
                    /// all on hand, or zero if not even one run is covered.
                    ///
                    /// <para>⚠️ Searched rather than divided. Material efficiency rounds per JOB,
                    /// not per run, so the amount a job consumes is not proportional to its runs
                    /// and "available ÷ per-run" is wrong in both directions. It is monotonic
                    /// though — more runs never need less of anything — which is what makes a
                    /// bisection correct, at a dozen or so probes against a plan already in
                    /// memory.</para>
                    /// </summary>
                    async Task<int> AffordableRunsAsync(int ceiling)
                    {
                        var lo = 0;         // known covered
                        var hi = ceiling;   // known short — the caller established this

                        while (hi - lo > 1)
                        {
                            var mid  = lo + (hi - lo) / 2;
                            var mats = await MaterialsFor(mid);
                            if (MissingAtSite(stock, inScope, ctx, owner, mats,
                                              siteId.Value, committed, heldForSite, docking).Count == 0)
                                lo = mid;
                            else
                                hi = mid;
                        }

                        return lo;
                    }
                }

                // ── Runs that no print could carry ────────────────────────────────
                //
                // ⚠️ These are tasks, not a footnote. They used to be one sentence appended to the
                // last row — "3,335 further run(s) need a print" — which meant the list showed 40
                // units of work against a need for 3,375 and nothing said where the rest went. The
                // jobs in this list have to add up to what is being asked for, or the list cannot
                // be used to plan anything.
                //
                // Blocked, obviously: there is no free blueprint. But blocked and absent are very
                // different things — the first is work waiting on one purchase or one job
                // finishing, and the second is invisible.
                // ⚠️ Only when this visit planned nothing else. The printed loop above and this
                // block both ran on every pass, so one visit produced two rows carrying one
                // sequence and one coverage figure — and because both are capped by the same
                // job-length arithmetic they came out the same size, reading as a duplicate:
                // "Genetic Mutation Inhibitor — 1,498 run(s)" twice at sequence 35, identical
                // down to the volume. Reactions never showed it because a reaction with no free
                // formula has no printed job to pair with.
                //
                // The rest is not lost by waiting: it stays in Remaining, and the visit asks for
                // another turn. One job, then back to the picker — the same rule as everywhere
                // else here.
                if (split.RunsUnassigned > 0 && split.Jobs.Count > 0)
                    state.Done = false;

                // ⚠️ Not "had its say" when this job was only the jobs' share, even if it came back
                // blocked: the rest has not been said at all, and would drop off the list.
                if (cappedForJobs && state.Remaining > 0)
                    state.Done = false;

                if (split.RunsUnassigned > 0 && split.Jobs.Count == 0)
                {
                    // The print these runs would use if one were free: the best owned, wherever it
                    // is and whatever it is doing. Its real ME and TE, rather than an assumption —
                    // the BPO sitting in a job right now is the one that will run them.
                    var reference = printsByType.GetValueOrDefault(product.TypeId, [])
                        .OrderByDescending(b => b.IsOriginal)
                        .ThenByDescending(b => b.Me)
                        .ThenByDescending(b => b.Te)
                        .ThenBy(b => b.ItemId)
                        .FirstOrDefault();

                    // Nothing owned: assume the print that would be bought, fully researched.
                    // Optimistic on purpose — an assumed figure that flattered a blueprint nobody
                    // has is better than no row at all, and the row says the assumption out loud.
                    var refTe = reference?.Te ?? FullyResearchedTe;

                    // ⚠️ The same default the planner itself uses, not a literal 10. It carries the
                    // exceptions — titans, supercarriers and Keepstars are ME9, because that is
                    // where their research stops — so a row for a print nobody owns quotes the
                    // efficiency the job would really run at.
                    var refMe = reference?.Me ?? ProductionCalculatorService.DefaultMe(ctx, d.TypeId);

                    var refSecs = IndustryTimeService.PerRunSeconds(
                        timeCtx, product.TypeId, isReaction, refTe, structure, catKey,
                        eligible[0].Skills);

                    // The same two ceilings a real job gets. Without them one row would claim a
                    // job EVE would refuse to install.
                    var refCap = long.MaxValue;
                    if (refSecs is > 0)
                    {
                        refCap = Math.Max(1, (long)Math.Ceiling(
                            IndustryJobSplit.GameMaxJobSeconds / refSecs.Value));
                        var days = settings.MaxJobDaysFor(pool);
                        if (days > 0)
                        {
                            var byClock = Math.Max(1, (long)(days * 86400.0 / refSecs.Value));
                            if (byClock < refCap) refCap = byClock;
                        }
                    }

                    // ⚠️ What really stops these runs, counted over every print at the site. The
                    // wording used to come from the one best print, so with twenty-six formulas free
                    // and two running, the job queued behind them read "busy" whenever that one
                    // happened to be a running one. Slots ran out long before the formulas did, and
                    // the tab counting print shortages believed the sentence.
                    //
                    // In use means running, or going to a job that can start now. Anything less and
                    // a blueprint is sitting there, whatever else is holding the job up.
                    var running = printsByType.GetValueOrDefault(product.TypeId, [])
                        .Count(b => b.LockedInJob && b.LocationId == siteId.Value && reaches.Any(r => r.CanUse(b)));
                    var noSlot   = usable.Count(p => printsNoSlot.Contains(p.ItemId));
                    var onMats   = usable.Count(p => printsShort.Contains(p.ItemId));
                    var starting = usable.Count - noSlot - onMats;
                    var noneHere = running + usable.Count == 0;
                    var allInUse = !noneHere && noSlot == 0 && onMats == 0;
                    // Copies here, and every run of them for invention.
                    var forInvention = noneHere && printsByType.GetValueOrDefault(product.TypeId, [])
                        .Any(b => b.ForInvention > 0 && b.LocationId == siteId.Value && reaches.Any(r => r.CanUse(b)));

                    var assumed = " " + (reference is null
                        ? string.Format(WorklistText.JobSizedFullyResearched, FullyResearchedTe)
                        : string.Format(WorklistText.JobSizedAgainst, reference.Describe()));

                    // ⚠️ ONE row per visit, then back to the picker — the same rule the printed
                    // path follows. Emitting every piece in one loop stamped them all with the
                    // sequence and sort keys of a single pass, so a type's blocked rows arrived
                    // as one undifferentiated block: coverage never moved between them, the
                    // blocked counts never moved between them, and they could not interleave
                    // with the other work the planner would really have recommended in between.
                    //
                    // The piece counter lives on the plan state so it survives the visits, which
                    // is also what keeps the row keys unique and the MaxUnprintedRows ceiling
                    // meaningful across them.
                    {
                        var left  = split.RunsUnassigned;
                        var piece = ++state.UnprintedPieces;
                        var committed = LedgerOf(eligible[0]);

                        // ⚠️ A real job's worth, always. There used to be a ceiling of twelve rows
                        // per item, with the twelfth absorbing every run still outstanding — one
                        // Pressurized Oxidizers row for 568 runs beside twenty-odd of 250, a size
                        // no formula can hold.
                        //
                        // Having no free formula is only the REASON these are blocked. It has no
                        // bearing on how the work divides: the jobs are the jobs, sized by what a
                        // formula can carry, and they stay blocked until one frees up. A summary
                        // row in their place is the same mistake as the "N needed" rows this
                        // block replaced — and it costs the sequencing too, since a row standing
                        // for eleven jobs can only hold one set of coverage and blocked counts.
                        var runs = Math.Min(left, refCap);

                        // ⚠️ Reported, therefore accounted for. This block touched nothing on the
                        // plan state at all, so its runs stayed outstanding and every later visit
                        // emitted them again — the same "12 run(s)" and "140 run(s)" once per pass,
                        // and then a third time as a bare "152 needed" once every print was
                        // committed. Not credited to Planned: no print means no shelf.
                        state.Remaining -= runs * (long)Math.Max(1, product.Quantity);

                        // ⚠️ What this job ALSO lacks, recorded even though a print is what stops
                        // it today. A blocked row that never says what it is waiting for is
                        // invisible to the passes that rank hauls and purchases by the work they
                        // release: a market order that would supply this job showed "frees"
                        // blank, and sorted below purchases nothing was waiting on.
                        //
                        // Materials at the reference print's efficiency — the one these runs
                        // would use if a copy were free — so the shortfall is the real one and
                        // not a default-ME guess.
                        var npMats = await MaterialsForAsync(
                            ctx, d.TypeId, runs * (long)Math.Max(1, product.Quantity), refMe, ct);

                        var npShort = MissingAtSite(
                            stock, inScope, ctx, eligible[0], npMats, siteId.Value, committed, heldForSite, docking);

                        // Whether a run of it could go on what is here. Short of the whole job but not
                        // of a run is not short: see the printed path above.
                        var npOneRun = await MaterialsForAsync(
                            ctx, d.TypeId, (long)Math.Max(1, product.Quantity), refMe, ct);
                        var npOut = MissingAtSite(
                            stock, inScope, ctx, eligible[0], npOneRun, siteId.Value, committed, heldForSite, docking).Count > 0;

                        // ⚠️ A print is the answer only if there is a slot to run it in, after the jobs
                        // ahead of this one have theirs. With reaction slots at 181/181, a job whose
                        // formulas were all running read "blueprints all in use" and told the reader
                        // to buy a formula that could not have started. Slots come first.
                        //
                        // ⚠️ Materials before a print only when not one run could go. Ten Charons, one
                        // BPO in use, materials for eight: all ten wait on the BPO. Which of them the
                        // materials reach is a question for months from now, when that BPO gets there,
                        // and by then the stock will have moved. Such a job says nothing about them.
                        var wantsPrint = noneHere || allInUse;
                        var slotFor = !wantsPrint ? null : eligible.FirstOrDefault(c =>
                            slotsLeft[c.Config.CharacterId].GetValueOrDefault(pool)
                            - slotsSpoken.GetValueOrDefault((c.Config.CharacterId, pool)) > 0);
                        var onPrint = slotFor is not null && !npOut;
                        if (onPrint)
                            slotsSpoken[(slotFor!.Config.CharacterId, pool)] =
                                slotsSpoken.GetValueOrDefault((slotFor!.Config.CharacterId, pool)) + 1;

                        // ⚠️ Its materials held, when only a busy print stops it and that print frees
                        // soon. Unheld, they went to whatever ranked below and could start: the
                        // conduits and seals planned ahead of the Core Temperature Regulators had
                        // their blueprints in jobs ending within hours, claimed no fiber, and the
                        // regulators took every unit at the site. One job's worth per print that
                        // frees in time, and only what the site holds — the rest is still a
                        // shortage to report.
                        var heldNote = "";
                        var holdHours = settings.HoldForBusyPrintHours;
                        if (holdHours > 0 && allInUse && onPrint)
                        {
                            var freeBy   = DateTimeOffset.UtcNow.AddHours(holdHours);
                            var freeSoon = printsByType.GetValueOrDefault(product.TypeId, [])
                                .Count(b => b.LockedInJob && b.LocationId == siteId.Value
                                         && b.BusyUntil is { } until && until <= freeBy
                                         && reaches.Any(r => r.CanUse(b)));
                            if (state.HeldForPrints < freeSoon)
                            {
                                state.HeldForPrints++;
                                foreach (var (typeId, qty) in npMats)
                                {
                                    var here = stock.Reachable(siteId.Value, typeId, eligible[0])
                                             - committed.GetValueOrDefault((siteId.Value, typeId));
                                    var take = Math.Min(qty, Math.Max(0, here));
                                    if (take > 0)
                                        committed[(siteId.Value, typeId)] = committed.GetValueOrDefault((siteId.Value, typeId)) + take;
                                }
                                heldNote = " " + string.Format(WorklistText.JobHeldForBusyPrint,
                                    holdHours.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture));
                            }
                        }

                        // Anything but a print reads the way a job with its print does: short of
                        // materials, or else waiting on a slot.
                        var waiting = !onPrint && (wantsPrint || noSlot > 0) && !npOut;
                        var why = onPrint && reference is null ? WorklistText.BlockedNoBlueprintOwned
                            : onPrint && forInvention ? WorklistText.BlockedCopiesForInvention
                            : onPrint && noneHere   ? string.Format(WorklistText.BlockedNoBlueprintFreeAt, siteName, reference!.Describe())
                            : onPrint               ? string.Format(WorklistText.BlockedAllPrintsInUse, running, starting)
                            : waiting               ? WorklistText.WaitingAllSlotsBusy
                            : npShort.Count > 0     ? MaterialsWhy(npShort)
                            :                         WorklistText.BlockedPrintHeldForMaterials;

                        // Credited as any job waiting on a slot is: it will happen. Its materials are
                        // not reserved: see the printed path above.
                        if (waiting) state.Planned += runs * (long)Math.Max(1, product.Quantity);

                        items.Add(new WorklistItem
                        {
                            Key           = $"industry_job:{d.TypeId}:np{piece}",
                            Pool          = pool,
                            BlueprintMe   = refMe,
                            BlueprintTe   = reference?.Te,
                            Source        = Id,
                            Kind          = WorklistKind.Job,
                            Title         = product.Quantity > 1
                                ? string.Format(WorklistText.JobTitleRunsMaking,
                                                shown, runs, runs * (long)Math.Max(1, product.Quantity))
                                : string.Format(WorklistText.JobTitleRuns, shown, runs),
                            Quantity      = runs * (long)Math.Max(1, product.Quantity),
                            Detail        = string.Format(WorklistText.JobDetailShort, head, d.Units)
                                          + (noneHere ? " " + string.Format(WorklistText.JobNeedsBlueprintAt, siteName) : "")
                                          + assumed + heldNote,
                            Readiness      = waiting ? WorklistReadiness.Waiting : WorklistReadiness.Blocked,
                            BlockedBy      = why,
                            BlockedByPrint = onPrint,
                            PrintMissing   = onPrint && noneHere,
                            Runs           = (int)runs,
                            HasSlot        = false,
                            // Its free print goes to the job ahead of it once materials come, too.
                            ThenNeedsPrint = slotFor is not null || noSlot == 0 && onMats > 0,
                            Bill           = waiting || onPrint ? [] : BillOf(npMats, eligible[0], committed),
                            Shortages      = waiting || onPrint ? [] : [.. npShort.Select(m => new WorklistShortage(
                                                    m.TypeId, m.Name, m.Short, m.Wanted, m.MustBuy)
                                                    { Print = ctx.BpTypeIds.Contains(m.TypeId) ? PrintKind.Copy : PrintKind.None })],
                            LocationId    = siteId.Value,
                            LocationName  = siteName,
                            TypeId        = d.TypeId,
                            TypeName      = name,
                            Priority      = priority,
                            Blocks        = d.Blocks,
                            PlanSequence  = seq,
                            SortPriority     = dbgPrio,
                            SortBlockedFinal = dbgFinal,
                            SortBlocked      = dbgBlock,
                            SortCoverage     = dbgCover,
                        });

                        // Another visit while anything is still unreported. Not credited to
                        // Planned — no print means no shelf — so this is the only thing asking
                        // the picker to come back for the rest.
                        if (state.Remaining > 0) state.Done = false;
                    }
                }
        }
        }


        // ⚠️ Nothing demanded may vanish without saying so.
        //
        // Tungsten Carbide was 508,190 against a 20,000,000 Build rule, with seventeen free
        // formula BPOs sitting in the very structure the park assigns react_composite to — and it
        // produced no row of any kind: not ready, not waiting, not blocked. It was only noticed by
        // running out of the material. A walk this deep has many ways to drop an entry, and every
        // one of them was silent, so the tool answered a question it had not been asked ("here is
        // what to do") while quietly not answering the one it had ("what about this?").
        //
        // This does not fix whatever dropped it. It makes the drop impossible to miss, and names
        // the type, so the next occurrence is a lead rather than an absence.
        var accounted = items.Select(i => i.TypeId).ToHashSet();

        foreach (var s in queue.Where(s => !accounted.Contains(s.Demand.TypeId))
                               .OrderByDescending(s => s.Demand.Units))
        {
            var name = names.GetValueOrDefault(s.Demand.TypeId, string.Format(WorklistText.TypeWithId, s.Demand.TypeId));
            var made = ctx.BlueprintByProduct.ContainsKey(s.Demand.TypeId);

            items.Add(Unstartable(
                s.Demand.TypeId, name, LivePriority(s),
                ctx.BlueprintByProduct.GetValueOrDefault(s.Demand.TypeId)?.Activity == "reaction"
                    ? IndustryPool.Reaction : IndustryPool.Manufacturing,
                s.Demand.Units,
                string.Format(WorklistText.JobDetailShort, s.Demand.Head, s.Demand.Units),
                made
                    ? WorklistText.BlockedPlannerSilent
                    : WorklistText.BlockedNothingMakesIt));
        }

        return items;
    }



    /// <summary>
    /// One item's progress through the planner: what is left to plan, and what has been.
    ///
    /// <para>Exists because demand is no longer walked once in a fixed order. Each visit plans a
    /// single job and hands the floor back, so an item has to remember where it got to — and the
    /// picker has to know how full its shelf is NOW rather than how full it was before anything
    /// was allocated.</para>
    /// </summary>
    private sealed class PlanState(BuildDemand demand)
    {
        public BuildDemand Demand { get; } = demand;

        /// <summary>Units still to plan. Starts at the whole shortfall.</summary>
        public long Remaining { get; set; } = demand.Units;

        /// <summary>Units planned so far, which is what raises this item's coverage.</summary>
        public long Planned { get; set; }

        /// <summary>No further visit is useful — finished, or unable to go further.</summary>
        public bool Done { get; set; }

        /// <summary>Jobs waiting on a busy print that have had their materials held.</summary>
        public int HeldForPrints { get; set; }

        /// <summary>
        /// How many rows have been emitted for runs no print could carry.
        ///
        /// <para>Carried across visits because those rows are emitted one per visit, like every
        /// other job, and it is what keeps their keys unique across those visits.</para>
        /// </summary>
        public int UnprintedPieces { get; set; }
    }

    /// <summary>A shortfall that cannot become a job at all, reported once with the reason.</summary>
    /// <param name="pool">Carried so a blocked job still counts under its own slot type in the
    /// summary. A job that cannot start is still a manufacturing job.</param>
    /// <param name="units">What the job would produce. ⚠️ Carried purely so the row can be priced
    /// and measured: <c>WorklistService.ApplyVolumeAsync</c> skips anything with no quantity, so
    /// these rows used to sit with a blank value and volume column while every startable job
    /// beside them had both. What is blocked is worth knowing the size of — that is most of why
    /// it is worth unblocking.</param>
    /// <param name="onPrint">⚠️ True where the blueprint is what is missing. Not inferable from
    /// the wording: the reason is prose written for a person, and the Bottlenecks tab counts
    /// print shortages off this flag. Left false and a genuine print block is invisible there —
    /// which is how "every copy is installed, so nothing can start" came to report nothing
    /// blocked by a print at all.</param>
    private WorklistItem Unstartable(
        int typeId, string name, int priority, IndustryPool pool, long units,
        string detail, string blockedBy, long locationId = 0, string locationName = "",
        bool onPrint = false) =>
        new()
        {
            BlockedByPrint = onPrint,
            Key          = $"industry_job:{typeId}:0",
            Source       = Id,
            Kind         = WorklistKind.Job,

            // ⚠️ The amount belongs in the title. There is no run count — that is the whole
            // point of the row, nothing can be started — but a bare name beside a filled-in
            // value and volume column reads as a malformed row rather than a blocked one.
            // Named as the screen shows it; TypeName below keeps the English.
            Title        = units > 0 ? string.Format(WorklistText.JobTitleNeeded, SdeNames.Type(typeId, name), units)
                                     : SdeNames.Type(typeId, name),
            Quantity     = units,
            Detail       = detail,
            Readiness    = WorklistReadiness.Blocked,
            BlockedBy    = blockedBy,
            LocationId   = locationId,
            LocationName = locationName,
            TypeId       = typeId,
            TypeName     = name,
            Priority     = priority,
            Pool         = pool,
        };

    /// <summary>
    /// Exactly what one job consumes, at the ME and rig bonuses that will actually apply.
    ///
    /// Planned through <see cref="ProductionCalculatorService"/> against the configured park, so
    /// the figures match what the Production Calculator would quote for the same build. Base SDE
    /// quantities were tried first and were wrong in the direction that matters: over-stating a
    /// requirement produces a job reported as blocked for materials that are sitting in the
    /// station. On an expensive, rarely-run build the difference is not a rounding error, and
    /// waiting on a job that could have started is the exact cost this tool exists to remove.
    ///
    /// <para>The ME is the chosen print's own, not a default. Picking a TE0 ME7 copy and then
    /// checking materials at ME10 asks for less than the job will actually eat.</para>
    /// </summary>
    private async Task<Dictionary<int, long>> MaterialsForAsync(
        ProductionContext ctx, int productTypeId, long quantity, int? me, CancellationToken ct)
    {
        var root = await PlanRootJobAsync(ctx, productTypeId, quantity, me, ct);
        return root is null
            ? []
            : root.Materials
                  .GroupBy(m => m.MaterialTypeId)
                  .ToDictionary(g => g.Key, g => (long)g.Sum(m => m.TotalQty));
    }

    /// <summary>
    /// The root job of a plan for one item: its own inputs, and the facility the park assigns it
    /// to. Sub-components the plan would build are separate jobs with their own worklist items.
    /// </summary>
    private Task<PlanJob?> PlanRootJobAsync(
        ProductionContext ctx, int productTypeId, long quantity, int? me = null,
        CancellationToken ct = default)
    {
        var entry = new ProductionQueueEntry
        {
            TypeId   = productTypeId,
            Quantity = (int)Math.Clamp(quantity, 1, int.MaxValue),
            MeLevel  = me ?? ProductionCalculatorService.DefaultMe(ctx, productTypeId),
        };

        // Synchronous under an async signature, kept so the callers' shape survives if the
        // calculation ever needs to load anything.
        return Task.FromResult(production.Calculate([entry], ctx)
                                         .AllJobs.FirstOrDefault(j => j.OutputTypeId == productTypeId));
    }

    /// <summary>
    /// Which of the needed materials are not within the chosen character's reach at the build
    /// site, named rather than counted — "short Tritanium" tells you what to move.
    ///
    /// Reach is deliberately per character. Materials pooled in a corp hangar serve every alt in
    /// that corp, while a player who keeps stock in personal hangars needs the personal side
    /// counted instead; assuming either would suggest jobs that cannot start.
    ///
    /// <para><paramref name="committed"/> holds what jobs already planned in this pass will
    /// consume. Two jobs off one pile are not both startable on one job's worth of material, and
    /// drawing the pile down as it is spent is what lets a five-job split report the first two
    /// Ready and the rest waiting.</para>
    /// </summary>
    private static List<MissingMaterial> MissingAtSite(
        SiteStock stock, ScopeStock inScope, ProductionContext ctx, IndustryCandidate who,
        Dictionary<int, long> needed, long siteId, Dictionary<(long, int), long> committed,
        IReadOnlyDictionary<int, List<(long Site, long Held)>> heldForSite, CapitalDocking docking)
    {
        if (needed.Count == 0) return [];

        var missing = new List<MissingMaterial>();

        // What other sites still need of the stock standing there, beyond what their planned jobs
        // have already claimed (that is in `spoken`): not there to haul here.
        long HeldElsewhere(int typeId)
        {
            if (!heldForSite.TryGetValue(typeId, out var held)) return 0;
            long sum = 0;
            foreach (var (site, h) in held)
                if (site != siteId) sum += Math.Max(0, h - committed.GetValueOrDefault((site, typeId)));
            return sum;
        }

        // ⚠️ What earlier jobs in this pass already claimed, scope-wide.
        //
        // The site figure netted this off and the scope figure did not, so a material with a
        // small pool spread over many one-unit jobs could never read as a purchase: every hull
        // wants one Neurolink Protection Cell, three exist, and each job in turn compared its
        // one against the same untouched three and was told to go and haul it. The tenth job
        // was as haulable as the first. Nothing owns what has already been promised away.
        var spoken = new Dictionary<int, long>();
        foreach (var ((_, t), q) in committed)
            spoken[t] = spoken.GetValueOrDefault(t) + q;

        foreach (var (typeId, wanted) in needed.OrderBy(n => n.Key))
        {
            var here = stock.Reachable(siteId, typeId, who)
                     - committed.GetValueOrDefault((siteId, typeId));
            if (here >= wanted) continue;

            // ⚠️ A hull that cannot dock here is not fetched from anywhere, however many are owned.
            // Told "elsewhere", the reader looks for a trip that cannot be flown.
            var cannotDock = !docking.CanDock(typeId, siteId);

            missing.Add(new MissingMaterial(
                ctx.TypeNames.GetValueOrDefault(typeId, string.Format(WorklistText.TypeWithId, typeId)),
                typeId,
                // ⚠️ How much short, not merely that it is. Without the amount, "blocked on this"
                // reads the same whether the job wanted two more than it had or ten thousand more
                // than exists — and those call for entirely different answers.
                Short: Math.Max(0, wanted - here),
                Wanted: wanted,
                // Owned in scope and free is a hauling problem. Not owned in scope, or owned only
                // where other work still needs it, is one of making or buying more — only the
                // first can be answered by a hauler.
                MustBuy: cannotDock
                       || inScope.Reachable(typeId, who)
                          - spoken.GetValueOrDefault(typeId)
                          - HeldElsewhere(typeId) < wanted,
                CannotDock: cannotDock));
        }

        return missing;
    }

    private sealed record MissingMaterial(
        string Name, int TypeId, long Short, long Wanted, bool MustBuy, bool CannotDock = false);


    /// <summary>Names for a message, capped so a job short of thirty things stays readable.</summary>
    private static string Names(IReadOnlyList<string> names) =>
        names.Count > 4
            ? string.Format(WorklistText.NamesAndMore, string.Join(CommonText.ListSeparator, names.Take(4)), names.Count - 4)
            : string.Join(CommonText.ListSeparator, names);

    /// <summary>What is on hand at the park's facilities, indexed by who can reach it. Materials
    /// in a corp hangar serve every alt in that corporation; personal stock serves only its
    /// owner.</summary>
    /// <summary>
    /// The one row for industry that cannot plan at all, when there is something to plan: Build
    /// rules, or customer orders the Worklist is set to plan. Nothing when there is neither — an
    /// unused feature is not a fault.
    /// </summary>
    private async Task<List<WorklistItem>> SetupMissingAsync(
        AppDbContext db, int buildRules, string reason, CancellationToken ct)
    {
        var orders = settings.PlanCustomerOrders
            ? (await db.TrackedOrders.AsNoTracking()
                   .Where(o => o.Status == "pending" && o.Side != StorePosting.Buy).ToListAsync(ct))
              .Count(o => OrderContractLinks.StillToSupply(o) > 0)
            : 0;
        if (buildRules == 0 && orders == 0) return [];

        return [new WorklistItem
        {
            Key       = "industry_setup",
            Source    = Id,
            Kind      = WorklistKind.Job,
            Pool      = IndustryPool.Manufacturing,
            Title     = WorklistText.IndustrySetupTitle,
            Detail    = string.Format(WorklistText.IndustrySetupDetail, buildRules, orders) + " " + reason,
            Readiness = WorklistReadiness.Blocked,
            BlockedBy = reason,
            Priority  = WorklistPriority.ServesOther,
        }];
    }

    private sealed record SiteStock(
        Dictionary<(long Site, int TypeId, long OwnerId), long> Corp,
        Dictionary<(long Site, int TypeId, long OwnerId), long> Personal)
    {
        /// <summary>
        /// Everything at this site the given character could actually put into a job: their own
        /// hangar and their corporation's. A fact about who they are, not a setting — the scope
        /// has already decided what is the player's, and this only asks who can physically
        /// reach it.
        /// </summary>
        public long Reachable(long siteId, int typeId, IndustryCandidate who) =>
            Corp.GetValueOrDefault((siteId, typeId, who.CorporationId))
          + Personal.GetValueOrDefault((siteId, typeId, who.Config.CharacterId));
    }
}
