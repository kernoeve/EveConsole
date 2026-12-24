using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services.Worklist;

/// <summary>
/// The science half of T2 production: the copy jobs and invention jobs that have to happen before
/// a T2 build has a blueprint to run from.
///
/// <para>Before this, a T2 shortfall reported "No BPO or BPC owned on any character — one has to be
/// acquired" and stopped there, which is true and useless. T2 blueprints are not acquired, they are
/// made, and the making is three linked jobs deep: copy a T1 original, invent from the copies, then
/// build. This raises the first two.</para>
///
/// <para><b>Invention runs are consumed one per attempt, not one per copy.</b> A twenty-run T1 copy
/// feeds twenty attempts and comes back with whatever is left, so the copy job is usually a single
/// run and the thing that actually gets sized is the datacore order. Getting this backwards — as
/// the obvious reading of "the blueprint is consumed" suggests — would raise twenty copy jobs where
/// one is needed.</para>
///
/// <para><b>Runs, not blueprints, are the unit throughout.</b> Three successes at four runs each is
/// twelve runs of T2 production against a demand of ten, and it is the twelve that has to be netted
/// off next refresh — counting blueprints would call three copies enough for three hulls.</para>
///
/// <para>Kept out of <see cref="IndustryJobGenerator"/> because almost every quantity means
/// something different here. Its "runs" produce items; these produce chances at a blueprint.</para>
/// </summary>
public class InventionGenerator(
    IDbContextFactory<AppDbContext> dbFactory,
    IndustryAssignmentService       assignment,
    IndustryBlueprintService        blueprints,
    IndustryTimeService             times,
    IndustryDemandService           demands,
    InventionService                invention,
    InvLevelService                 invLevels,
    ProductionCalculatorService     production,
    WorklistSettings                settings) : IWorklistGenerator
{
    private const string CopyJobKey = "invention_copy:";

    /// <summary>A job copying a blueprint: its TypeId is the blueprint, where a build's is the product.</summary>
    public static bool IsCopyJob(WorklistItem item) => item.Key.StartsWith(CopyJobKey, StringComparison.Ordinal);

    public const string SourceId = "invention";

    public string Id          => SourceId;
    public string DisplayName => WorklistText.SourceInvention;

    private const int ShipCategoryId = 6;

    public async Task<List<WorklistItem>> GenerateAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var parkId = await WorklistSettings.ResolveParkIdAsync(db, settings.IndustryParkId, ct);
        if (parkId <= 0) return [];

        var candidates = await assignment.LoadCandidatesAsync(ct);
        var scientists = candidates.Where(c => c.Runs(IndustryPool.Science)).ToList();
        if (scientists.Count == 0) return [];

        var rules = await db.WorklistInvRules.AsNoTracking()
            .Where(r => r.Enabled && r.Action == "Build")
            .ToListAsync(ct);

        var ctx     = await production.LoadContextAsync(parkId, ct);
        var timeCtx = await times.LoadAsync(parkId, ct);

        var corps    = await assignment.UsableCorporationsAsync(settings.IncludeNonPersonalCorps, ct);
        var owner    = await assignment.PrintOwnershipAsync(settings.IncludeNonPersonalCorps, ct);
        var wrapped  = await AssetExclusions.UnusableItemIdsAsync(db, ct);

        var scope = await InvLevelService.ResolveScopeFilterAsync(
            db, settings.IndustryScope, settings.IndustryScopeId, ct);

        var groups = await db.InvLevelGroups.AsNoTracking()
            .Where(g => rules.Select(r => r.GroupId).Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, ct);

        var inScope = await ScopeStockAsync(db, scope, wrapped, corps, ct);
        var demand  = await demands.GatherAsync(db, ctx, rules, groups, scope, wrapped, corps, inScope, ct);
        // And levels of the T2 blueprints themselves, which the gatherer leaves out — see
        // IndustryDemandService.BlueprintLevelsAsync.
        foreach (var (typeId, d) in await demands.BlueprintLevelsAsync(db, ct)) demand.TryAdd(typeId, d);

        // Where the park says these activities happen. Both are Indy Parks categories already, so
        // a park that has assigned Blueprint Copying and Blueprint Invention needs nothing more
        // said here — and one that has not gets no jobs rather than a guess. Copying alone is
        // enough for the T1 copies below; invention needs both.
        var (inventionLab, copyLab) = await InventionService.LabsAsync(db, parkId, ct);
        if (copyLab is null) return [];

        // T1 copies wanted in their own right: a Build rule's level of the copy, or a customer
        // order for one. Invention is only one way a copy gets asked for.
        var copyAsks = await CopyAsksAsync(db, ctx, rules, groups, owner, ct);

        // Only the invented ones. Everything else is the job generator's business.
        var recipes = demand.Count > 0 && inventionLab is not null
            ? await invention.LoadAsync(demand.Keys.ToList(), ct)
            : [];
        if (recipes.Count == 0 && copyAsks.Count == 0) return [];

        var decryptors = await invention.DecryptorsAsync(ct);

        // Products, datacores and decryptors together — a decryptor is a material of the job like
        // any other, and leaving it out of the lookup printed a bare type id in the manifest.
        var names = await invLevels.GetTypeNamesAsync(
            recipes.Keys
                   .Concat(recipes.Values.SelectMany(r => r.Datacores.Select(d => d.TypeId)))
                   .Concat(decryptors.Select(d => d.TypeId))
                   .Distinct().ToList(), ct);

        // Both ends of the chain: the invented T2 blueprints (whose runs offset demand) and the
        // T1 originals and copies the attempts are made from.
        var printsByType = await blueprints.LoadAsync(
            recipes.Values.Select(r => r.InventedBlueprintTypeId)
                   .Concat(recipes.Values.Select(r => r.SourceBlueprintTypeId))
                   .Concat(copyAsks.Keys)
                   .Distinct().ToList(), ct);

        var siteStock = await SiteStockAsync(
            db, [inventionLab?.Site ?? copyLab.Value.Site, copyLab.Value.Site], wrapped, corps, ct);

        var reaches   = scientists.Select(c => WorklistIndyCharReach.Of(c, corps)).ToList();
        var slotsLeft = scientists.ToDictionary(
            c => c.Config.CharacterId, c => c.FreeSlots.GetValueOrDefault(IndustryPool.Science));

        // What copying a source blueprint asks of the pilot, from the SDE. Usually nothing.
        var sourceBps  = recipes.Values.Select(r => r.SourceBlueprintTypeId)
                                .Concat(copyAsks.Keys).Distinct().ToList();
        var copySkills = (await db.SdeBlueprintSkills.AsNoTracking()
                .Where(s => sourceBps.Contains(s.TypeId) && s.Activity == "copying")
                .ToListAsync(ct))
            .GroupBy(s => s.TypeId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<SdeBlueprintSkill>)g.ToList());

        // How much each scientist is worth at the bench: their levels in every encryption and
        // science skill the inventions in this pass turn on. Copying ranks by it upward and
        // invention by its odds downward, so the two spend opposite ends of the roster.
        var inventionSkills = recipes.Values
            .SelectMany(r => r.ScienceSkillIds.Append(r.EncryptionSkillId))
            .ToHashSet();
        var inventionWorth = scientists.ToDictionary(
            c => c.Config.CharacterId,
            c => inventionSkills.Sum(id => Math.Clamp(c.Skills.GetValueOrDefault(id), 0, 5)));

        // Datacores already spoken for by jobs planned earlier in this pass. Without it every job
        // in a split compares against the same untouched pile and all twenty report Ready off one
        // job's worth of stock.
        var committed = new Dictionary<(long Site, int TypeId), long>();

        var items = new List<WorklistItem>();

        var needs = recipes.Count == 0 ? [] : await invention.PlanDemandAsync(
            demand, ctx.BlueprintByProduct, printsByType, owner,
            typeId => DecryptorFor(typeId, ctx, decryptors),
            scientists.Select(c => (IReadOnlyDictionary<int, int>)c.Skills).ToList(), ct);

        // Copiers for a blueprint: the pilot the bench misses least first — see below.
        List<IndustryCandidate> CopiersFor(int bpTypeId)
        {
            var copyNeeds = copySkills.GetValueOrDefault(bpTypeId, []);
            return scientists
                .Where(c => c.MeetsSkills(copyNeeds))
                .OrderBy(c => inventionWorth[c.Config.CharacterId])
                .ThenByDescending(c => slotsLeft.GetValueOrDefault(c.Config.CharacterId))
                .ThenBy(c => c.Config.CharacterId)
                .ToList();
        }

        foreach (var (d, recipe, plan, shortRuns) in needs)
        {
            var name = names.GetValueOrDefault(d.TypeId, string.Format(WorklistText.TypeWithId, d.TypeId));

            // Best odds first. Invention chance is the one thing here that genuinely differs by
            // character, and a worse pilot costs datacores on every attempt. Only pilots holding
            // the skills the attempt needs — the game refuses the job without them — unless nobody
            // does, when the list stays whole and the odds say how far off it is.
            var holders = scientists.Where(c => HoldsInventionSkills(c, recipe)).ToList();
            var inventors = (holders.Count > 0 ? holders : scientists)
                .OrderByDescending(c => InventionService.Chance(recipe, plan.Decryptor, c.Skills))
                .ThenByDescending(c => slotsLeft.GetValueOrDefault(c.Config.CharacterId))
                .ThenBy(c => c.Config.CharacterId)
                .ToList();
            var best = inventors[0];

            // ⚠️ The other way round for copying. A copy job runs the same for anyone who can
            // start it — skills only shave its time — so it goes to the pilot the bench misses
            // least, and the best inventors keep their slots for the attempts. Handing copies to
            // the best inventor filled the one character every invention job wanted.
            var copiers = CopiersFor(recipe.SourceBlueprintTypeId);

            // A level of the blueprint itself is short in copy runs; one of the item, in T2 runs.
            var head = recipe.BlueprintTarget
                ? Plurals.Format(WorklistText.ResourceManager, nameof(WorklistText.InventionHeadRunsOther), d.Units, ItemRef.Of(d.TypeId, name, PrintKind.Copy))
                : string.Format(WorklistText.InventionHead, ItemRef.Of(d.TypeId, name), shortRuns);

            // ⚠️ One copy job per original. The same T1 print wanted on a shelf or by an order is
            // folded into the invention's copy job rather than raised beside it: one original can
            // run one job, and two rows for it would both read Ready.
            copyAsks.Remove(recipe.SourceBlueprintTypeId, out var ask);

            items.AddRange(CopyTasks(recipe, plan, copyLab.Value, printsByType, owner, reaches,
                                     timeCtx, copiers, slotsLeft, siteStock, Math.Max(d.Priority, ask?.Priority ?? 0),
                                     name, head, ask));

            items.AddRange(InventionTasks(recipe, plan, inventionLab!.Value, timeCtx, best, inventors,
                                          reaches, printsByType, siteStock, committed, slotsLeft,
                                          d.Priority, name, head, names));
        }

        // The T1 copies no invention asked for.
        foreach (var ask in copyAsks.Values.OrderByDescending(a => a.Priority).ThenBy(a => a.BlueprintTypeId))
            items.AddRange(StockCopyTasks(ask, copyLab.Value, printsByType, owner, timeCtx,
                                          CopiersFor(ask.BlueprintTypeId), slotsLeft));

        return items;
    }

    // ── T1 copies wanted in their own right ───────────────────────────────────

    /// <summary>
    /// Copy runs of a T1 print that a Build rule's level or a customer order still wants.
    /// </summary>
    /// <param name="ShortRuns">Copy runs still to make: the level's shortfall plus each order's
    /// missing copies at the print's full licensed runs.</param>
    /// <param name="Reserved">Copy runs already owned that the shelf and the orders hold. Invention
    /// may not spend them.</param>
    private sealed record CopyAsk(
        int BlueprintTypeId, string Name, int MaxCopyRuns, long ShortRuns, long Reserved,
        int Priority, List<string> Reasons);

    /// <summary>
    /// What T1 copies are wanted for their own sake.
    ///
    /// <para>⚠️ A level of a blueprint is a level like any other: Build means make it. A T1 copy is
    /// made by copying an original, so a short level of one is a copy job. Before this, only T2
    /// prints were kept, because invention was the only thing that raised a copy job — and a T1
    /// level under a Build rule produced nothing at all, not even a blocked row.</para>
    ///
    /// <para>Measured as the level's own tool measures it (runs, in the group's scope; see
    /// <see cref="InvLevelService.LoadAvailableAsync(IReadOnlyList{ValueTuple{InvLevelGroup, IReadOnlyList{int}}}, CancellationToken, bool, bool)"/>).
    /// A customer order for a print is copies, not runs: each missing copy is asked for at the
    /// print's full licensed runs, and the orders take owned copies before the shelf does.</para>
    ///
    /// <para>Only prints an original is owned for. Without one there is nothing to copy, and the
    /// purchase generator raises the print to buy instead — see its PrintTasks.</para>
    /// </summary>
    private async Task<Dictionary<int, CopyAsk>> CopyAsksAsync(
        AppDbContext db, ProductionContext ctx, List<WorklistInvRule> rules,
        Dictionary<int, InvLevelGroup> groups, PrintOwnership owner, CancellationToken ct)
    {
        var copyable = await CopyablePrintsAsync(db, ctx, ct);

        // Levels under a Build rule.
        var ruleGroupIds = rules.Select(r => r.GroupId).Where(groups.ContainsKey).Distinct().ToList();
        var itemsByGroup = (await db.InvLevelItems.AsNoTracking()
                .Where(i => ruleGroupIds.Contains(i.GroupId)).ToListAsync(ct))
            .Where(i => copyable.Contains(i.TypeId))
            .GroupBy(i => i.GroupId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Customer orders for a print.
        var orders = settings.PlanCustomerOrders
            ? (await db.TrackedOrders.AsNoTracking()
                   .Where(o => o.Status == "pending" && o.Side != StorePosting.Buy).ToListAsync(ct))
              .Where(o => OrderContractLinks.StillToSupply(o) > 0)
              .ToList()
            : [];
        var rankOf = IndustryDemandService.Ranked(orders)
            .Select((o, i) => (o.Id, Rank: i)).ToDictionary(x => x.Id, x => x.Rank);
        var ordersByPrint = orders.Where(o => copyable.Contains(o.TypeId))
            .GroupBy(o => o.TypeId).ToDictionary(g => g.Key, g => g.ToList());

        var printIds = itemsByGroup.Values.SelectMany(v => v).Select(i => i.TypeId)
            .Concat(ordersByPrint.Keys).Distinct().ToList();
        if (printIds.Count == 0) return [];

        var prints = await blueprints.LoadAsync(printIds, ct);
        var withOriginal = printIds
            .Where(id => prints.GetValueOrDefault(id, []).Any(b => b.IsOriginal && owner.Owns(b)))
            .ToHashSet();
        if (withOriginal.Count == 0) return [];

        var avail = await invLevels.LoadAvailableAsync(
            itemsByGroup.Where(kv => groups.ContainsKey(kv.Key))
                        .Select(kv => (groups[kv.Key], (IReadOnlyList<int>)kv.Value.Select(i => i.TypeId).Distinct().ToList()))
                        .ToList(), ct, withScopeStations: true);

        var maxRuns = await db.SdeBlueprints.AsNoTracking()
            .Where(b => printIds.Contains(b.TypeId))
            .ToDictionaryAsync(b => b.TypeId, b => Math.Max(1, b.MaxProductionLimit), ct);
        var names = await invLevels.GetTypeNamesAsync(printIds, ct);

        // What the orders take first: whole copies, the fullest ones, for as many as they ask.
        var claimed  = new Dictionary<int, long>();   // copy runs the orders hold
        var orderAsk = new Dictionary<int, (long Runs, int Priority, string Reason)>();
        foreach (var (bp, list) in ordersByPrint)
        {
            if (!withOriginal.Contains(bp)) continue;
            var copies = list.Sum(o => (long)OrderContractLinks.StillToSupply(o));
            var owned  = prints.GetValueOrDefault(bp, [])
                .Where(b => !b.IsOriginal && owner.Owns(b)).OrderByDescending(b => b.Runs).ToList();
            var taken  = owned.Take((int)Math.Min(copies, owned.Count)).ToList();
            claimed[bp] = taken.Sum(b => (long)b.Runs);

            var missing = copies - taken.Count;
            orderAsk[bp] = (missing * maxRuns.GetValueOrDefault(bp, 1),
                            missing > 0 ? WorklistPriority.ForOrder(list.Min(o => rankOf.GetValueOrDefault(o.Id, int.MaxValue))) : 0,
                            string.Format(WorklistText.ReasonPendingOrders, list.Count, copies));
        }

        var result = new Dictionary<int, CopyAsk>();
        CopyAsk At(int bp) => result.TryGetValue(bp, out var a) ? a
            : result[bp] = new CopyAsk(bp, names.GetValueOrDefault(bp, string.Format(WorklistText.BlueprintWithId, bp)),
                                       maxRuns.GetValueOrDefault(bp, 1), 0, claimed.GetValueOrDefault(bp), 0, []);

        foreach (var (bp, o) in orderAsk)
        {
            var a = At(bp);
            result[bp] = a with { ShortRuns = a.ShortRuns + o.Runs, Priority = Math.Max(a.Priority, o.Priority),
                                  Reasons = [.. a.Reasons, o.Reason] };
        }

        // The levels, after what the orders hold. Two rules on one print are two statements of one
        // shelf: the larger asks, and holds.
        var shelf = new Dictionary<int, (long Short, long Held, int Priority, string Reason)>();
        foreach (var rule in rules.OrderByDescending(r => r.ThresholdPercent).ThenBy(r => r.Id))
        {
            if (!groups.TryGetValue(rule.GroupId, out var group) || !itemsByGroup.TryGetValue(group.Id, out var groupItems)) continue;
            var groupAvail = avail.GetValueOrDefault(group.Id) ?? [];
            foreach (var gi in groupItems)
            {
                if (!withOriginal.Contains(gi.TypeId)) continue;
                var av     = groupAvail.GetValueOrDefault(gi.TypeId);
                var target = (long)gi.TargetQuantity * Math.Max(1, group.Multiplier);
                var have   = Math.Max(0, (av?.Assets ?? 0) + (av?.IndustryJobs ?? 0) - claimed.GetValueOrDefault(gi.TypeId));
                var held   = Math.Min(have, InvRuleShortfall.FillLevel(target, rule.FillTargetPercent));

                var need = InvRuleShortfall.For(rule, group, gi, av, claimed.GetValueOrDefault(gi.TypeId));
                var had  = shelf.GetValueOrDefault(gi.TypeId);
                if (need is null)
                {
                    shelf[gi.TypeId] = had with { Held = Math.Max(had.Held, held) };
                    continue;
                }
                if (had.Short >= need.Shortfall) { shelf[gi.TypeId] = had with { Held = Math.Max(had.Held, held) }; continue; }

                var band = rule.IsFinalProduct ? WorklistPriority.ForFinalStock(need.Percent) : WorklistPriority.ForStock(need.Percent);
                shelf[gi.TypeId] = (need.Shortfall, Math.Max(had.Held, held), band,
                                    $"{group.Name} · {need.StockText}.{need.FillText(rule)}");
            }
        }

        foreach (var (bp, s) in shelf)
        {
            var a = At(bp);
            result[bp] = a with
            {
                ShortRuns = a.ShortRuns + s.Short,
                Reserved  = a.Reserved + s.Held,
                Priority  = Math.Max(a.Priority, s.Priority),
                Reasons   = s.Reason is { Length: > 0 } r ? [.. a.Reasons, r] : a.Reasons,
            };
        }

        return result;
    }

    /// <summary>
    /// Blueprints a copy can be made of and that are not invented: T1 manufacturing prints. A
    /// reaction formula cannot be copied, and an invented print is made by invention.
    /// </summary>
    public static async Task<HashSet<int>> CopyablePrintsAsync(
        AppDbContext db, ProductionContext ctx, CancellationToken ct)
    {
        var invented = await InventionService.InventedBlueprintIdsAsync(db, ct);
        return ctx.BpProducts
            .Where(p => p.Activity == "manufacturing" && !invented.Contains(p.TypeId))
            .Select(p => p.TypeId)
            .ToHashSet();
    }

    /// <summary>A copy job for a T1 print no invention wanted: its level, or an order.</summary>
    private List<WorklistItem> StockCopyTasks(
        CopyAsk ask, InventionService.Lab lab, Dictionary<int, List<BlueprintStock>> printsByType,
        PrintOwnership owner, IndustryTimeService.TimeContext timeCtx,
        List<IndustryCandidate> copiers, Dictionary<long, int> slotsLeft)
    {
        if (ask.ShortRuns <= 0) return [];

        var original = OriginalFor(printsByType.GetValueOrDefault(ask.BlueprintTypeId, []), owner, lab);
        if (original is null) return [];   // the purchase generator buys it instead

        var lead = string.Join(" ", ask.Reasons) + " "
                 + string.Format(WorklistText.CopyShortRuns, ask.ShortRuns);
        return [CopyJob(ask.BlueprintTypeId, ask.Name, ask.MaxCopyRuns, ask.ShortRuns, original, lab, timeCtx,
                        copiers, slotsLeft, $"{CopyJobKey}bp:{ask.BlueprintTypeId}", lead, ask.Priority)];
    }

    // ── Invention ─────────────────────────────────────────────────────────────

    /// <summary>
    /// <paramref name="inventors"/> come best odds first: each job goes to the best of them with
    /// a slot free, and waits on the best when none has.
    /// </summary>
    private List<WorklistItem> InventionTasks(
        InventionRecipe recipe, InventionPlan plan, InventionService.Lab lab,
        IndustryTimeService.TimeContext timeCtx, IndustryCandidate best,
        List<IndustryCandidate> inventors, List<WorklistIndyCharReach> reaches,
        Dictionary<int, List<BlueprintStock>> printsByType,
        Dictionary<(long Site, int TypeId), long> stock,
        Dictionary<(long Site, int TypeId), long> committed,
        Dictionary<long, int> slotsLeft,
        int priority, string name, string head, Dictionary<int, string> names)
    {
        // What the titles and the reasons say — screen text. The rows' TypeName and their manifest
        // lines keep the English.
        // A level of the T2 print itself is invented as copies: "(Copy)" and the copy's picture.
        var print       = recipe.BlueprintTarget ? PrintKind.Copy : PrintKind.None;
        var shown       = PrintLabel.Name(recipe.ProductTypeId, name, print);
        // Drawn as the copy it is, without the suffix: these sentences say "copy" or "BPC" themselves.
        var sourceShown = ItemRef.Mark(recipe.SourceBlueprintTypeId,
                                       SdeNames.Type(recipe.SourceBlueprintTypeId, recipe.SourceBlueprintName), PrintKind.Copy);

        // The source copies standing at the lab. Nothing else can carry an attempt: the copy is
        // installed in the job and locked for its duration, so concurrent invention jobs need a
        // copy each exactly as concurrent builds need a print each.
        var atLab = printsByType.GetValueOrDefault(recipe.SourceBlueprintTypeId, [])
            .Where(b => !b.LockedInJob && !b.IsOriginal
                     && b.LocationId == lab.Site && reaches.Any(r => r.CanUse(b)))
            .OrderByDescending(b => b.Runs)
            .ThenBy(b => b.ItemId)
            .ToList();

        // Reusing the manufacturing splitter rather than a second one. The shape is identical —
        // runs to place, a per-run cost, a length limit, and one print per job whose own runs bound
        // it — and the one difference, that an original cannot be inverted from, is handled by
        // excluding originals above rather than by forking the algorithm.
        var split = IndustryJobSplit.Plan(
            plan.Attempts,
            // A laboratory rig is keyed by the activity it speeds up, not by what is being made —
            // unlike a manufacturing rig, which is keyed by the item's category. Passing the item
            // key here (or, as this first did, an empty one) matches no rig at all, so a rigged
            // lab modelled as an unrigged one and every batch came out roughly twice as long.
            print => IndustryTimeService.PerScienceUnitSeconds(
                         timeCtx, recipe.SourceBlueprintTypeId,
                         IndustryTimeService.InventionActivity, lab.Structure,
                         InventionService.InventionCategory, best.Skills),
            settings.MaxJobDaysScience,
            atLab);

        var items = new List<WorklistItem>();

        foreach (var job in split.Jobs)
        {
            // Per attempt, so a run count can be costed. Datacores scale exactly with attempts —
            // no efficiency rounding applies to invention — so unlike manufacturing, how many
            // attempts the stock covers is a division rather than a search.
            var perAttempt = plan.Recipe.Datacores
                .Select(d => (d.TypeId, Qty: (long)d.Quantity))
                .Concat(plan.Decryptor.IsNone ? [] : new[] { (plan.Decryptor.TypeId, Qty: 1L) })
                .ToList();

            List<(int TypeId, long Qty)> MatsFor(int runs) =>
                perAttempt.Select(m => (m.TypeId, Qty: m.Qty * runs)).ToList();

            // Per job, not per batch. Each job consumes only its own runs' worth, and charging the
            // whole line's datacores against the first job would block every one of them on a
            // shortfall none of them individually has.
            var mats = MatsFor(job.Runs);

            List<string> Short(IReadOnlyList<(int TypeId, long Qty)> want) =>
                want.Where(m => Available(m.TypeId) < m.Qty)
                    .Select(m => HaveOfWant(m.TypeId, Available(m.TypeId), m.Qty))
                    .ToList();

            var missing = Short(mats);

            // ⚠️ How many attempts the datacores actually cover. Waiting for a full batch means
            // inventing nothing at all until every datacore has arrived, and the copies that
            // batch would produce are what everything downstream is waiting on. Whatever can be
            // started is worth starting.
            var runnable = missing.Count == 0
                ? job.Runs
                : (int)perAttempt
                    .Select(m => m.Qty <= 0 ? job.Runs : Math.Min(job.Runs, Available(m.TypeId) / m.Qty))
                    .DefaultIfEmpty(job.Runs)
                    .Min();

            // ⚠️ In odds order. This took the first scientist with a slot in the order the
            // characters were configured, so every attempt went to whoever sorted first by name
            // while the best inventor sat idle.
            var free = inventors.FirstOrDefault(c => slotsLeft.GetValueOrDefault(c.Config.CharacterId) > 0);
            var who  = free ?? best;

            if (runnable > 0)
            {
                var runMats = runnable == job.Runs ? mats : MatsFor(runnable);

                var readiness = free is null ? WorklistReadiness.Waiting : WorklistReadiness.Ready;
                var blockedBy = free is null ? WorklistText.WaitingScienceSlotsBusy : "";

                if (free is not null)
                {
                    // Only a job that could start now claims a slot and its share of the datacores.
                    slotsLeft[who.Config.CharacterId] -= 1;
                    foreach (var m in runMats)
                        committed[(lab.Site, m.TypeId)] = committed.GetValueOrDefault((lab.Site, m.TypeId)) + m.Qty;
                }

                Emit(runnable, runMats, readiness, blockedBy, "",
                     runnable < job.Runs
                         ? " " + string.Format(WorklistText.InventionCutToDatacores, job.Runs - runnable)
                         : "");
            }

            if (runnable < job.Runs)
            {
                // ⚠️ Measured after the startable half has claimed its share — Available() reads
                // through `committed`, which the branch above has already added to. Naming a
                // datacore the first row just consumed would send someone hunting for a shortage
                // the plan itself created.
                var restRuns = job.Runs - runnable;
                var restMats = MatsFor(restRuns);

                // ⚠️ Only when the startable half did NOT claim. It claims only if a slot was
                // free; with every scientist busy nothing was committed, and measuring the
                // remainder against the full stock would report no shortage at all — printing
                // "Not at Lab: " with nothing after it.
                var unclaimed = runnable > 0 && free is null
                    ? MatsFor(runnable).ToDictionary(m => m.TypeId, m => m.Qty)
                    : [];

                var shortNames = restMats
                    .Where(m => Available(m.TypeId) - unclaimed.GetValueOrDefault(m.TypeId) < m.Qty)
                    .Select(m => HaveOfWant(
                        m.TypeId, Available(m.TypeId) - unclaimed.GetValueOrDefault(m.TypeId), m.Qty))
                    .ToList();

                Emit(restRuns, restMats, WorklistReadiness.Blocked,
                     string.Format(WorklistText.BlockedNotAt, lab.Name, string.Join(CommonText.ListSeparator, shortNames)),
                     runnable > 0 ? ":short" : "",
                     runnable > 0 ? " " + WorklistText.InventionRestWaiting : "");
            }

            void Emit(int runs, IReadOnlyList<(int TypeId, long Qty)> lineMats,
                      WorklistReadiness readiness, string blockedBy,
                      string keySuffix, string extraDetail)
            {
                // Scaled: job.Seconds covers the whole planned batch, and a row for part of it
                // that quoted the whole duration would read as the longer job it is not.
                var seconds  = job.Runs > 0 ? job.Seconds * runs / job.Runs : 0;
                var duration = IndustryJobSplit.Duration(seconds);
                var durText  = duration.Length > 0 ? $" ~{duration}." : "";
                var ofText   = split.Jobs.Count > 1
                    ? " " + string.Format(WorklistText.JobIndexOf, job.Index, job.Of)
                    : "";
                var capText  = split.Jobs.Count == 1 && split.RunsUnassigned == 0 ? "" : job.Cap switch
                {
                    SplitCap.GameLimit => " " + WorklistText.JobCapGameLimit,
                    SplitCap.CopyRuns  => " " + WorklistText.JobCapSourceCopyRuns,
                    SplitCap.JobLength => " " + string.Format(WorklistText.JobCapJobLength,
                                                              settings.MaxJobDaysScience),
                    _                  => "",
                };
                var shortText = job.Index == split.Jobs.Count && split.RunsUnassigned > 0
                    ? " " + string.Format(WorklistText.InventionAttemptsNoCopy, split.RunsUnassigned)
                    : "";

                items.Add(new WorklistItem
                {
                    Key           = $"invention:{recipe.ProductTypeId}:{job.Index}{keySuffix}",
                    Source        = Id,
                    Kind          = WorklistKind.Job,
                    Pool          = IndustryPool.Science,
                    Title         = string.Format(WorklistText.InventionTitle, shown, runs),
                    Quantity      = runs,
                    Detail        = head + ofText + " "
                                  + string.Format(WorklistText.InventionOdds,
                                                  plan.Chance, recipe.BaseChance, DecryptorText(plan.Decryptor),
                                                  plan.SuccessesNeeded, plan.RunsPerBpc,
                                                  plan.InventedMe, plan.InventedTe, plan.Attempts)
                                  + " " + string.Format(WorklistText.PrintAt,
                                                        $"{sourceShown} {job.Print.Describe()}", lab.Name)
                                  + $"{durText}{capText}{extraDetail}{shortText}",
                    Readiness     = readiness,
                    BlockedBy     = blockedBy,
                    CharacterId   = who.Config.CharacterId,
                    CharacterName = who.Config.CharacterName,
                    LocationId    = lab.Site,
                    LocationName  = lab.Name,
                    TypeId        = recipe.ProductTypeId,
                    PictureTypeId = recipe.InventedBlueprintTypeId,
                    TypeImage     = "bpc",
                    Print         = print,
                    TypeName      = name,
                    Priority      = priority,
                    Lines         = lineMats
                        .Select(m => new WorklistLine(
                            m.TypeId,
                            names.GetValueOrDefault(m.TypeId, string.Format(WorklistText.TypeWithId, m.TypeId)),
                            m.Qty))
                        .ToList(),
                });
            }
        }

        // No copy at the lab at all: the split placed nothing, but the work is still real and the
        // reader needs to know why it is not listed.
        var slotToInvent = inventors.Any(c => slotsLeft.GetValueOrDefault(c.Config.CharacterId) > 0);
        if (split.Jobs.Count == 0)
            items.Add(new WorklistItem
            {
                Key       = $"invention:{recipe.ProductTypeId}:0",
                Source    = Id,
                Kind      = WorklistKind.Job,
                Pool      = IndustryPool.Science,
                Title     = string.Format(WorklistText.InventionTitle, shown, plan.Attempts),
                Quantity  = plan.Attempts,
                Detail    = string.Format(WorklistText.InventionNoCopyDetail,
                                          head, plan.Chance, plan.SuccessesNeeded, plan.RunsPerBpc),
                // A copy would not start with no slot to run it in: slots first, as for a job.
                Readiness = slotToInvent ? WorklistReadiness.Blocked : WorklistReadiness.Waiting,
                BlockedBy      = slotToInvent ? string.Format(WorklistText.BlockedNoCopyToInvent, sourceShown, lab.Name)
                                              : WorklistText.WaitingScienceSlotsBusy,
                BlockedByPrint = slotToInvent,
                PrintMissing   = slotToInvent,
                LocationId   = lab.Site,
                LocationName = lab.Name,
                TypeId    = recipe.ProductTypeId,
                PictureTypeId = recipe.InventedBlueprintTypeId,
                TypeImage = "bpc",
                Print     = print,
                TypeName  = name,
                Priority  = priority,
            });

        return items;

        long Available(int typeId) =>
            stock.GetValueOrDefault((lab.Site, typeId))
            - committed.GetValueOrDefault((lab.Site, typeId));

        // A datacore, and how many of it the lab holds against what the job wants.
        string HaveOfWant(int typeId, long have, long want) =>
            string.Format(WorklistText.NameHaveOfWant,
                          ItemRef.Of(typeId, names.GetValueOrDefault(typeId, string.Format(WorklistText.TypeWithId, typeId))),
                          have, want);
    }

    // ── Copying ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The copy job that feeds invention, raised only when the copies on hand cannot cover the
    /// attempts. Usually one run: a copy carries up to its blueprint's licensed maximum, and
    /// twenty runs is twenty attempts.
    ///
    /// <para><paramref name="copiers"/> come least use to invention first; the job goes to the
    /// first with a slot free, and waits on the first when none has.</para>
    /// </summary>
    private List<WorklistItem> CopyTasks(
        InventionRecipe recipe, InventionPlan plan, InventionService.Lab lab,
        Dictionary<int, List<BlueprintStock>> printsByType, PrintOwnership owner,
        List<WorklistIndyCharReach> reaches, IndustryTimeService.TimeContext timeCtx,
        List<IndustryCandidate> copiers, Dictionary<long, int> slotsLeft,
        Dictionary<(long Site, int TypeId), long> stock,
        int priority, string name, string head, CopyAsk? ask = null)
    {
        var all = printsByType.GetValueOrDefault(recipe.SourceBlueprintTypeId, []);

        // Copy runs the player can already reach, wherever they sit. A copy in the wrong structure
        // is a haul, not a reason to cut another one. ⚠️ Less what a shelf level or an order of the
        // same print holds: those copies are spoken for, and invention spending them empties the
        // shelf the level is there to keep.
        var ownedCopyRuns = all.Where(b => owner.Owns(b) && !b.IsOriginal).Sum(b => (long)b.Runs);
        var spare         = Math.Max(0, ownedCopyRuns - (ask?.Reserved ?? 0));
        var forStock      = ask?.ShortRuns ?? 0;
        var shortRuns     = Math.Max(0, plan.CopyRunsNeeded - spare) + forStock;
        if (shortRuns <= 0) return [];

        var original = OriginalFor(all, owner, lab);

        // For the titles. The rows' TypeName keeps the English.
        // The job makes copies, and the row is drawn as one: "(Copy)" with the copy's picture.
        var copiesShown = PrintLabel.Name(recipe.SourceBlueprintTypeId, recipe.SourceBlueprintName, PrintKind.Copy);

        if (original is null)
            return [new WorklistItem
            {
                Key       = $"{CopyJobKey}{recipe.ProductTypeId}",
                Source    = Id,
                Kind      = WorklistKind.Job,
                Pool      = IndustryPool.Science,
                Title     = string.Format(WorklistText.CopyTitleNoOriginal, copiesShown),
                Detail    = string.Format(WorklistText.CopyNeedsRunsDetail, head, plan.CopyRunsNeeded, ownedCopyRuns),
                Readiness = WorklistReadiness.Blocked,
                BlockedBy      = WorklistText.BlockedNoBpoToCopy,
                BlockedByPrint = true,
                PrintMissing   = true,
                TypeId    = recipe.SourceBlueprintTypeId,
                TypeName  = recipe.SourceBlueprintName,
                TypeImage = "bpc",   // what the job makes: copies
                Print     = PrintKind.Copy,
                Priority  = priority,
            }];

        var lead = string.Format(WorklistText.CopyFeedsDetail, head, plan.Attempts, ownedCopyRuns)
                 + (forStock > 0 ? " " + string.Join(" ", ask!.Reasons) + " "
                                       + string.Format(WorklistText.CopyAlsoForStock, forStock)
                                 : "");
        return [CopyJob(recipe.SourceBlueprintTypeId, recipe.SourceBlueprintName, recipe.MaxCopyRuns, shortRuns,
                        original, lab, timeCtx, copiers, slotsLeft, $"{CopyJobKey}{recipe.ProductTypeId}", lead, priority)];
    }

    /// <summary>
    /// The original to copy from, looked for where the park does its copying.
    ///
    /// <para>⚠️ Taking the first one owned picked a busy original, or one in another structure,
    /// while a free one sat at the copy lab. Free at the lab first, then busy at the lab (no trip,
    /// only a wait), and only then one elsewhere, which has to be moved.</para>
    /// </summary>
    private static BlueprintStock? OriginalFor(List<BlueprintStock> all, PrintOwnership owner, InventionService.Lab lab) =>
        all.Where(b => owner.Owns(b) && b.IsOriginal)
           .OrderByDescending(b => b.LocationId == lab.Site)
           .ThenBy(b => b.LockedInJob)
           .ThenBy(b => b.ItemId)
           .FirstOrDefault();

    /// <summary>
    /// One copy job: as many copies as <paramref name="shortRuns"/> takes at the print's licensed
    /// maximum, each carrying that maximum or the whole shortfall when it is less. Copies in one job
    /// all carry the same runs, so a shortfall that does not divide evenly is rounded up a copy.
    ///
    /// <para><paramref name="copiers"/> come least use to invention first; the job goes to the
    /// first with a slot free, and waits on the first when none has.</para>
    /// </summary>
    private WorklistItem CopyJob(
        int bpTypeId, string bpName, int maxCopyRuns, long shortRuns, BlueprintStock original,
        InventionService.Lab lab, IndustryTimeService.TimeContext timeCtx,
        List<IndustryCandidate> copiers, Dictionary<long, int> slotsLeft,
        string key, string lead, int priority)
    {
        var copies   = IndustryJobSplit.RunsFor(shortRuns, maxCopyRuns);
        var perCopy  = Math.Min(shortRuns, maxCopyRuns);

        // For the titles. The rows' TypeName keeps the English.
        // The job makes copies, and the row is drawn as one: "(Copy)" with the copy's picture.
        var copiesShown = PrintLabel.Name(bpTypeId, bpName, PrintKind.Copy);

        var atCopyLab = original.LocationId == lab.Site;
        // Busy wherever it is: a running job is the wait, and any move comes after it.
        var busy      = original.LockedInJob;

        // Nobody the SDE allows to copy it: the job is listed unassigned rather than not at all.
        var free  = copiers.FirstOrDefault(c => slotsLeft.GetValueOrDefault(c.Config.CharacterId) > 0);
        var who   = free ?? copiers.FirstOrDefault();
        var ready = atCopyLab && !busy && free is not null;

        // Only a copy that could start now claims its slot, as an invention job does.
        if (ready) slotsLeft[free!.Config.CharacterId] -= 1;

        var perUnit = who is null ? null : IndustryTimeService.PerScienceUnitSeconds(
            timeCtx, bpTypeId, IndustryTimeService.CopyingActivity,
            lab.Structure, InventionService.CopyingCategory, who.Skills);

        // Copying is charged per run per copy, so a two-copy job of thirty runs costs sixty units.
        var duration = IndustryJobSplit.Duration((perUnit ?? 0) * copies * perCopy);
        var durText  = duration.Length > 0 ? $" ~{duration}." : "";

        return new WorklistItem
        {
            Key           = key,
            Source        = Id,
            Kind          = WorklistKind.Job,
            Pool          = IndustryPool.Science,
            Title         = string.Format(WorklistText.CopyTitle, copiesShown, copies, perCopy),
            Quantity      = copies,
            Detail        = lead
                          // "at the lab" only when it is: one elsewhere is what the blocked reason is about.
                          + " " + (atCopyLab ? string.Format(WorklistText.PrintAt, original.Describe(), lab.Name)
                                             : string.Format(WorklistText.PrintUsing, original.Describe()))
                          + durText,
            Readiness     = ready ? WorklistReadiness.Ready
                          : atCopyLab && (!busy || free is null) ? WorklistReadiness.Waiting
                          : WorklistReadiness.Blocked,
            BlockedBy     = busy && free is not null ? string.Format(WorklistText.BlockedBlueprintBusy, original.Describe())
                          : !atCopyLab ? string.Format(WorklistText.BlockedOriginalNotAt, lab.Name)
                          : !ready     ? WorklistText.WaitingScienceSlotsBusy
                          : "",
            BlockedByPrint = busy && free is not null,
            CharacterId   = who?.Config.CharacterId ?? 0,
            CharacterName = who?.Config.CharacterName ?? "",
            LocationId    = lab.Site,
            LocationName  = lab.Name,
            TypeId        = bpTypeId,
            TypeName      = bpName,
            TypeImage     = "bpc",   // what the job makes: copies
            Print         = PrintKind.Copy,
            Priority      = priority,
        };
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    // The game's own gate on an attempt: the encryption skill and both sciences, each trained.
    private static bool HoldsInventionSkills(IndustryCandidate c, InventionRecipe recipe) =>
        c.Skills.GetValueOrDefault(recipe.EncryptionSkillId) >= 1
        && recipe.ScienceSkillIds.All(id => c.Skills.GetValueOrDefault(id) >= 1);

    // Named as the screen shows it. ⚠️ Only here: the settings pick a decryptor by its English
    // Name (InventionService.DecryptorFor).
    private static string DecryptorText(Decryptor d) =>
        d.IsNone ? WorklistText.NoDecryptor : $"{ItemRef.Of(d.TypeId, d.Name)} ×{d.ChanceMultiplier:0.0#}";

    private Decryptor DecryptorFor(int productTypeId, ProductionContext ctx, List<Decryptor> all) =>
        InventionService.DecryptorFor(
            productTypeId, ctx, all, settings.ShipDecryptor, settings.OtherDecryptor);

    private static async Task<Dictionary<(long, int), long>> SiteStockAsync(
        AppDbContext db, long[] sites, HashSet<long> wrapped, HashSet<long>? corps,
        CancellationToken ct) =>
        (await db.EsiAssets.AsNoTracking()
                .Where(a => sites.Contains(a.RootLocationId))
                .Select(a => new { a.ItemId, a.RootLocationId, a.TypeId, a.OwnerId, a.OwnerType, a.Quantity })
                .ToListAsync(ct))
            .Where(a => !wrapped.Excludes(a.ItemId, a.OwnerId)
                     && (a.OwnerType != "corporation" || corps is null || corps.Contains(a.OwnerId)))
            .GroupBy(a => (a.RootLocationId, a.TypeId))
            .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity));

    private static async Task<ScopeStock> ScopeStockAsync(
        AppDbContext db, HashSet<long>? scope, HashSet<long> wrapped, HashSet<long>? corps,
        CancellationToken ct)
    {
        var rows = (await (scope is null
                    ? db.EsiAssets.AsNoTracking()
                    : db.EsiAssets.AsNoTracking().Where(a => scope.Contains(a.RootLocationId)))
                .Select(a => new { a.ItemId, a.TypeId, a.OwnerType, a.OwnerId, a.Quantity })
                .ToListAsync(ct))
            .Where(a => !wrapped.Excludes(a.ItemId, a.OwnerId)
                     && (a.OwnerType != "corporation" || corps is null || corps.Contains(a.OwnerId)))
            .ToList();

        return new ScopeStock(
            rows.Where(a => a.OwnerType == "corporation")
                .GroupBy(a => (a.TypeId, a.OwnerId)).ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity)),
            rows.Where(a => a.OwnerType != "corporation")
                .GroupBy(a => (a.TypeId, a.OwnerId)).ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity)));
    }
}
