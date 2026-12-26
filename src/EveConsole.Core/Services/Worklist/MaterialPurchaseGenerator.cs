using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services.Worklist;

/// <summary>
/// Everything industry has to acquire, from every demand it serves, counted once.
///
/// <para><b>Why one source and not two.</b> Customer orders and inventory targets are additive —
/// an order for an Avatar and a standing target of one Avatar means building two — but the stock
/// that fills them is not. When each side reported its own shortfall, both subtracted the same
/// twelve Nano Regulation Gates from their own demand, and neither ever asked for the twenty-three
/// actually needed. Netting supply against pooled demand is the only arrangement that gives the
/// right answer, and it can only be done in one place — the demand service the job generator
/// plans from, so what is bought is the material of what will actually be built.</para>
///
/// <para><b>Netted at every level, running jobs included.</b> A component on the shelf, or in a
/// machine, needs none of its materials bought. This generator used to plan one tree from the
/// top-level shortfall and net only the raw materials at the bottom against assets, so a
/// component's inputs were asked for whether or not the component existed — and starting one of
/// its own recommended jobs made the purchases GROW: the inputs left the hangar, the output was
/// not yet in any asset row, and the next refresh bought the inputs over again. 80 billion ISK of
/// orders became 155 billion over an afternoon of starting exactly what the list said to.</para>
///
/// <para><b>Sized against the prints on hand.</b> Materials are planned at the efficiency of the
/// blueprint that would really be used, at every level of the tree rather than only the top. The
/// same Avatar planned at default efficiency asks for 17 gates where the ME8 original actually
/// owned needs 18, and buying 17 leaves the job unable to start.</para>
///
/// <para>Items covered by a Build rule are never bought. That rule is a standing decision to make
/// the thing, so its shortfall is answered by a job; a build job and a buy order for one pile of
/// material are contradictory instructions.</para>
/// </summary>
public class MaterialPurchaseGenerator(

    IDbContextFactory<AppDbContext> dbFactory,
    IndustryAssignmentService       assignment,
    IndustryBlueprintService        blueprints,
    IndustryDemandService           demands,
    InventionService                invention,
    MaterialSubstitutionService     substitution,
    ProductionCalculatorService     production,
    WorklistMarketAltService        marketAlts,
    WorklistSettings                settings,
    OutbidOrderService              outbidOrders,
    EveConsole.Services.Pi.PiVisitService visits,
    AppErrorLogger                  errorLogger) : IWorklistGenerator
{
    public string Id          => "material_purchases";
    public string DisplayName => WorklistText.SourceMaterialPurchases;

    public async Task<List<WorklistItem>> GenerateAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // What the colonies due a visit are to be brought and is on none of the player's others.
        // It is an input like any other, so it goes through the same netting as the builds' below.
        var forColonies = settings.IsSourceEnabled(PiGenerator.SourceId) ? await visits.DueAsync(ct) : null;
        var colonyNeeds = (forColonies?.Supply ?? []).Where(s => s.Wanted > s.OnColonies).ToList();

        var parkId = await WorklistSettings.ResolveParkIdAsync(db, settings.IndustryParkId, ct);
        var candidates = parkId > 0 ? await assignment.LoadCandidatesAsync(ct) : [];
        if (candidates.Count == 0) return await ColonyInputTasksAsync(db, colonyNeeds, ct);

        var ctx     = await production.LoadContextAsync(parkId, ct);
        var corps   = await assignment.UsableCorporationsAsync(settings.IncludeNonPersonalCorps, ct);

        // ── Prints that are made rather than bought ───────────────────────────
        //
        // ⚠️ An inventable blueprint is NOT a purchase task. A missing Ark Blueprint was raised
        // here as "BPO/BPC × 2" alongside the invention and copy jobs the invention generator
        // raises for the same shortfall — two plans for one gap, and the wrong one first: a T2
        // print is invented off its T1 original, not shopped for.
        //
        // ⚠️ Only stood down on when invention can actually run. With no scientist assigned or a
        // park that has not said where copying and invention happen, that generator produces
        // nothing at all — and standing down into silence would leave a blocked T2 job with no
        // task against it whatsoever. Then buying really is the only way to get one, and the
        // purchase row is the honest answer.
        var canInvent = await InventionService.CanPlanAsync(
            db, parkId, candidates.Any(c => c.Runs(IndustryPool.Science)), ct);

        var inventable = canInvent
            ? await InventionService.InventedBlueprintIdsAsync(db, ct)
            : [];

        // ⚠️ The same stand-down for T1 copies a Build rule's level or an order wants: the
        // invention generator copies them from an owned original, when the park has said where
        // copying happens and somebody can run it. Otherwise they are bought, here.
        var canCopy = candidates.Any(c => c.Runs(IndustryPool.Science))
                   && await InventionService.LabAsync(db, parkId, InventionService.CopyingCategory, ct) is not null;
        var copyable = await InventionGenerator.CopyablePrintsAsync(db, ctx, ct);

        var scope   = await ScopeAsync(db, parkId, ct);
        var wrapped = await AssetExclusions.UnusableItemIdsAsync(db, ct);
        var reach   = new ProductionCalculatorService.AssetReach(scope, wrapped, corps);

        var allPrints = await blueprints.LoadAllAsync(ct);
        var owned     = await assignment.PrintOwnershipAsync(settings.IncludeNonPersonalCorps, ct);
        var meMap     = IndustryBlueprintService.BestMeByProduct(
                            allPrints, ctx.BlueprintByProduct, owned);

        // ── What has to be produced, from both demands ────────────────────────
        //
        // The same demand the job generator turns into jobs, so the two agree about what is
        // being built: pooled across orders and inventory rules, cascaded down the tree, and
        // netted at EVERY level against what is on hand and what running jobs will deliver.
        // Planned at the efficiency of the prints actually owned, since that is what the jobs
        // will take.
        var rules = await db.WorklistInvRules.AsNoTracking()
            .Where(r => r.Enabled && r.Action == "Build")
            .ToListAsync(ct);
        var groups = await db.InvLevelGroups.AsNoTracking()
            .Where(g => rules.Select(r => r.GroupId).Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, ct);

        var inScope = await ScopeStock.LoadAsync(db, scope, wrapped, corps, ct);
        var demand  = await demands.GatherAsync(
            db, ctx, rules, groups, scope, wrapped, corps, inScope, ct, meMap);

        // ⚠️ Invention is checked before giving up on an empty demand. A level on a T2 blueprint
        // is invention work with no build behind it, so a park whose only shortfall is "3 runs of
        // Ymir Blueprint" has no build demand at all and still needs its datacores bought.
        var inventionNeeds = canInvent
            ? await InventionNeedsAsync(db, ctx, demand, allPrints, owned, candidates, ct)
            : [];
        // The copy runs those attempts take: no build has them, so they don't count as owned below.
        var takenByInvention = inventionNeeds.Count > 0 && settings.IsSourceEnabled(InventionGenerator.SourceId)
                            && await InventionService.LabAsync(db, parkId, InventionService.InventionCategory, ct) is { } lab
            ? InventionService.SourceRunsTaken(inventionNeeds, allPrints.GroupBy(p => p.TypeId).ToDictionary(g => g.Key, g => g.ToList()), owned, lab.Site)
            : [];

        // What the shelves want of each print, and what customer orders want of things no job
        // makes — prints, and items nothing manufactures. Neither is build demand, so neither
        // may be lost to an empty one.
        var shelfWant  = await BlueprintShelfWantAsync(db, ctx, ct);
        var orderWants = await OrderWantsAsync(db, ctx, ct);

        if (demand.Count == 0 && inventionNeeds.Count == 0
            && shelfWant.Buy.Count == 0 && shelfWant.Build.Count == 0 && orderWants.Count == 0
            && colonyNeeds.Count == 0) return [];

        // What those builds consume that is bought: each item's own inputs, for the units the
        // cascade left to build. Its sub-assemblies are rows of the demand in their own right.
        Dictionary<int, IndustryDemandService.RawNeed> raw;
        try
        {
            raw = await demands.RawMaterialsAsync(ctx, demand.Values, meMap, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(MaterialPurchaseGenerator), $"Park {parkId}", ex);
            return [];
        }

        // ⚠️ And what invention eats: datacores and decryptors. They are bought exactly as a
        // mineral is — nothing makes them — but they are not inputs of any build, so the line
        // above never sees them. The invention rows said "Not at the lab: Datacore …" and the
        // logistics pass asked for a haul, which raises nothing when none is owned anywhere: the
        // jobs sat blocked with no task that could ever unblock them. Added here they go through
        // the same netting as every material below — stock anywhere in reach (a haul's business,
        // not a purchase), open orders, and the started jobs' takings.
        foreach (var n in inventionNeeds)
            foreach (var (typeId, qty) in n.Plan.Materials)
            {
                if (qty <= 0) continue;
                if (!raw.TryGetValue(typeId, out var need))
                    raw[typeId] = need = new IndustryDemandService.RawNeed();
                need.Units += qty;
                need.Consumers.Add(new IndustryDemandService.RawConsumer(
                    n.Recipe.ProductTypeId,
                    ctx.TypeNames.GetValueOrDefault(n.Recipe.ProductTypeId,
                        string.Format(WorklistText.TypeWithId, n.Recipe.ProductTypeId)),
                    n.Plan.Attempts, qty));
            }

        // And what colonies due a visit take. ⚠️ Less what lies outside the industry scope: the pilot
        // fetches it wherever it is, while the builds count only what is in reach of them.
        foreach (var s in colonyNeeds)
        {
            var units = s.Wanted - s.OnColonies
                      - forColonies!.Stock.Where(p => p.TypeId == s.TypeId && scope is not null && !scope.Contains(p.PlaceId)).Sum(p => p.Units);
            if (units <= 0) continue;
            if (!raw.TryGetValue(s.TypeId, out var need))
                raw[s.TypeId] = need = new IndustryDemandService.RawNeed();
            need.Units += units;
            need.Consumers.Add(ForColonies(units));
        }

        // Things wanted in their own right — by an order or a tripped rule — are what prints are
        // acquired for here. A sub-assembly's missing print is raised by the job generator on
        // the job that cannot start without it.
        var queue = new List<ProductionQueueEntry>();
        foreach (var d in demand.Values.Where(d => d.IsRoot).OrderBy(d => d.TypeId))
            queue.Add(new ProductionQueueEntry
            {
                TypeId   = d.TypeId,
                TypeName = ctx.TypeNames.GetValueOrDefault(d.TypeId, string.Format(WorklistText.TypeWithId, d.TypeId)),
                Quantity = Math.Clamp(d.Units, 1, int.MaxValue),
                MeLevel  = meMap.TryGetValue(d.TypeId, out var me)
                             ? me
                             : ProductionCalculatorService.DefaultMe(ctx, d.TypeId),
            });

        // ── Supply against those needs ────────────────────────────────────────

        var rawIds = raw.Keys.ToList();

        // On hand, anywhere in reach. RootLocationId is the terminal station reached by walking
        // the container chain, so this counts materials sitting in cans and ship holds too.
        var onHand = (await db.EsiAssets.AsNoTracking()
                .Where(a => rawIds.Contains(a.TypeId))
                .Select(a => new { a.ItemId, a.TypeId, a.RootLocationId, a.OwnerType, a.OwnerId, a.Quantity })
                .ToListAsync(ct))
            .Where(a => reach.Counts(a.ItemId, a.RootLocationId, a.OwnerType, a.OwnerId))
            .GroupBy(a => a.TypeId)
            .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity));

        // ⚠️ What has happened since the asset poll is in these rows already (AssetActivity): a
        // bought material somebody made anyway, one bought on a contract, on the shelf; one put
        // on a contract, or taken by a job that has started, not. Before the rows were written as
        // it happened, a started job's inputs still counted for up to an hour and covered a
        // shortfall they no longer could. Only a courier's cargo is in no row. Never below zero.
        foreach (var m in await ContractLag.InTransitAsync(db, ct, rawIds))
        {
            if (scope is not null && !scope.Contains(m.Site)) continue;
            if (m.OwnerType == "corporation" && corps is not null && !corps.Contains(m.OwnerId)) continue;
            onHand[m.TypeId] = Math.Max(0, onHand.GetValueOrDefault(m.TypeId) + m.Units);
        }

        long Missing(int typeId) =>
            Math.Max(0, raw[typeId].Units - Math.Max(0, onHand.GetValueOrDefault(typeId)));

        // Anything a Build rule covers is made, not bought — unless nothing can make it, in which
        // case buying is the only way it ever arrives.
        var buildManaged = await BuildManagedTypesAsync(db, ctx, ct);

        // Blueprints the builds themselves ask to buy — BPC-only items carry their copies as a
        // material with a real quantity, at every level of the tree, and that quantity is RUNS:
        // the calculator adds one copy per run ("1 BPC per run @ contract price"), so a
        // sub-component needing seven units puts seven runs of its print in the tree.
        //
        // ⚠️ Handed to the print path below, not raised by the material loop. The material loop
        // nets a need against what assets hold, and for a print that is a COUNT OF COPIES —
        // seven runs needed less one copy owned read as six to buy, when the one copy might be
        // good for ten. PrintTasks does the subtraction in runs on both sides, which is the only
        // arithmetic that means anything for a copy. It used to be the other way round — the
        // print path skipped anything the tree already asked for, on the reasoning that the
        // tree's quantity was the better one — and the tree's quantity IS better, which is why it
        // now feeds the path that knows what to subtract from it.
        var treeNeed = rawIds
            .Where(t => ctx.BpTypeIds.Contains(t) && raw[t].Units > 0)
            .ToDictionary(t => t, t => (Runs: raw[t].Units, For: WantedBy(raw[t])));

        var buyAt   = settings.IndustryBuyLocationId;
        // Only ever the tasks' text, so as the screen names it; the setting keeps the English.
        var buyName = SdeNames.Location(buyAt, settings.IndustryBuyLocationName);
        var alt     = buyAt > 0 ? (await marketAlts.GetByLocationAsync(ct)).GetValueOrDefault(buyAt) : null;

        // Prints the blueprints table does not know about but the assets table does. Without this
        // a copy sitting in a structure the blueprints feed omits reads as no copy at all, and the
        // tool asks you to buy one you already own.
        var queueBpIds = queue
            .Select(q => ctx.BlueprintByProduct.TryGetValue(q.TypeId, out var b) ? b.TypeId : 0)
            .Where(id => id > 0).Distinct().ToList();
        // Prints ordered by customers, in runs: each copy at the print's full licensed runs.
        var orderPrints = await OrderPrintRunsAsync(db, ctx, orderWants, ct);

        var inAssets = await blueprints.OwnedInAssetsAsync(
            queueBpIds.Concat(shelfWant.Build.Keys).Concat(orderPrints.Keys).Distinct().ToList(), owned, ct);

        // And prints contracts have moved since the polls: on a courier, or bought and not seen
        // yet. A print bought and on its way was asked for again the moment it left the hangar.
        // See ContractLag. ⚠️ Kept apart: the blueprints table is not written as things happen,
        // and the assets are (AssetActivity) — so where a type's count comes from the assets,
        // only a courier's cargo is still missing from it, and the rest would count twice.
        var printIds = queueBpIds.Concat(treeNeed.Keys).Concat(shelfWant.Buy.Keys)
            .Concat(shelfWant.Build.Keys).Concat(orderPrints.Keys).Distinct().ToList();
        var printMoves = new Dictionary<int, (long All, long InTransit)>();
        foreach (var m in await ContractLag.MovesAsync(db, ct, printIds))
        {
            if (scope is not null && !scope.Contains(m.Site)) continue;
            if (m.OwnerType == "corporation" && corps is not null && !corps.Contains(m.OwnerId)) continue;
            var (all, transit) = printMoves.GetValueOrDefault(m.TypeId);
            printMoves[m.TypeId] = (all + m.Units, transit + (m.InTransit ? m.Units : 0));
        }

        var items = new List<WorklistItem>();
        items.AddRange(PrintTasks(ctx, queue, allPrints, owned, takenByInvention, treeNeed, inventable, inAssets, printMoves, shelfWant.Buy,
                                  new MadePrints(shelfWant.Build, orderPrints, copyable, canCopy),
                                  buyAt, buyName, alt));

        // Customer orders for items nothing manufactures: bought, like any material.
        items.AddRange(await OrderBuyTasksAsync(db, ctx, orderWants, reach, scope, corps, buyAt, buyName, alt, ct));

        var shortIds = rawIds.Where(t => Missing(t) > 0).ToList();

        var onOrder = await OnOrderAsync(db, shortIds, ct);

        // Ore, ice and gas already held count toward what they turn into, so a shortfall covered
        // by unrefined stock does not become a purchase.
        var subs      = await substitution.LoadAsync(ct);
        var subsStock = await SubstituteStockAsync(db, subs, shortIds, reach, scope, corps, ct);

        // Production already running that will yield the material itself — a bought intermediate
        // somebody is building anyway. Assets alone under-count what is coming: a reaction three
        // days from delivery is material as surely bought as one on an open order, and buying
        // against it orders the same units twice.
        var inFlight = await InFlightOutputAsync(db, ctx, shortIds, scope, ct);

        // Materials the plan would still be missing if none of our orders existed — the ones an
        // order is actually needed for. See the note where these are reported.
        var needed = new HashSet<int>();

        // Minerals, ice products and gas that ore, ice or compressed gas could supply: held back
        // from the loop and routed together below, because one batch of ore answers several of
        // them at once. Null when the setting is off, and they are bought as they are.
        var refinable = settings.BuyRefined ? new Dictionary<int, ShortRow>() : null;

        foreach (var typeId in shortIds.OrderBy(t => ctx.TypeNames.GetValueOrDefault(t, "")))
        {
            if (buildManaged.Contains(typeId)) continue;

            // Every print goes through PrintTasks — see treeNeed. This loop cannot value a copy.
            if (ctx.BpTypeIds.Contains(typeId)) continue;

            var need     = raw[typeId];
            var have     = onHand.GetValueOrDefault(typeId);
            var taken    = 0L;   // a started job's materials are out of the rows already (AssetActivity)
            var missing  = Missing(typeId);
            var ordered  = onOrder.GetValueOrDefault(typeId);
            var building = inFlight.GetValueOrDefault(typeId);
            var held     = subsStock.GetValueOrDefault(typeId);
            var short_   = missing - ordered - building - held.Units;

            // ⚠️ Everything except the orders. An order covering the last of a shortfall is the
            // reason that shortfall is not a task, which makes it the one order whose failing
            // matters most — and subtracting it here would hide exactly that case.
            if (missing - building - held.Units > 0) needed.Add(typeId);

            if (short_ <= 0) continue;

            var row = new ShortRow(typeId, need, have, taken, ordered, building, held.Units, held.Note, short_);
            if (refinable is not null && subs.ContainsKey(typeId)) { refinable[typeId] = row; continue; }

            items.Add(MaterialTask(row, short_, 0, ""));
        }

        if (refinable is { Count: > 0 })
        {
            var surplus = await SurplusAsync(db, subs, raw, onHand, reach, ct);
            var sale    = await SalePricesAsync(db, subs, ct);
            // The compressed forms, for when no haul cost is entered and compressed is always taken.
            var compressed = (await db.SdeCompressibleTypes.AsNoTracking()
                    .Select(c => c.CompressedTypeId).ToListAsync(ct))
                .ToHashSet();
            items.AddRange(RefinedRoutes(ctx, subs, refinable, surplus, sale, compressed, buyAt, buyName, alt, MaterialTask));
        }

        // Orders failing to buy what the plan still needs. Reported alongside the purchase tasks
        // rather than instead of them: an order can be losing while it is the only thing covering
        // the shortfall, and a shortfall can want a second order placed while the first is also
        // underbid. Keyed by type and station, so an order the inventory rules also depend on is
        // one task, not one per reason it is wanted.
        items.AddRange((await outbidOrders.FindAsync(needed, ct)).Select(OutbidOrderService.Task));

        return items;

        // A purchase of the material itself. Units covered by a suggested ore, ice or compressed
        // gas purchase (RefinedRoutes) come off it and count as supply, so it merges with other
        // demands for the same material correctly.
        WorklistItem MaterialTask(ShortRow r, long quantity, long refinedCover, string refinedNote)
        {
            var typeId   = r.TypeId;
            var need     = r.Need;
            var have     = r.Have;
            var taken    = r.Taken;
            var ordered  = r.Ordered;
            var building = r.Building;
            return BuyTask(typeId, ctx.TypeNames.GetValueOrDefault(typeId, string.Format(WorklistText.TypeWithId, typeId)), quantity, need,
                           (have - taken) + ordered + building + r.Held + refinedCover,
                           OnHandText(WantedBy(need), need.Units, have, taken)
                           + (ordered  > 0 ? CommonText.ClauseSeparator + string.Format(WorklistText.OnOrder, ordered) : "")
                           + (building > 0 ? CommonText.ClauseSeparator + string.Format(WorklistText.InProduction, building) : "")
                           + r.HeldNote + refinedNote,
                           buyAt, buyName, alt);
        }
    }

    /// <summary>The colonies as a consumer. No type: they are many, and not builds with runs.</summary>
    private static IndustryDemandService.RawConsumer ForColonies(long units) => new(0, WorklistText.WantedByColonies, 0, units);

    /// <summary>
    /// Input for colonies due a visit, where nothing is set up to build with: no park, or nobody
    /// assigned to industry. Nothing else wants it then, and nothing limits where it may lie.
    /// </summary>
    private async Task<List<WorklistItem>> ColonyInputTasksAsync(
        AppDbContext db, List<EveConsole.Services.Pi.PiInputSupply> needs, CancellationToken ct)
    {
        needs = needs.Where(n => n.Missing > 0).ToList();
        if (needs.Count == 0) return [];

        var typeIds = needs.Select(n => n.TypeId).ToList();
        var names   = await db.SdeTypes.AsNoTracking().Where(t => typeIds.Contains(t.TypeId)).ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);
        var onOrder = await OnOrderAsync(db, typeIds, ct);
        var buyAt   = settings.IndustryBuyLocationId;
        var buyName = SdeNames.Location(buyAt, settings.IndustryBuyLocationName);
        var alt     = buyAt > 0 ? (await marketAlts.GetByLocationAsync(ct)).GetValueOrDefault(buyAt) : null;

        var items = new List<WorklistItem>();
        foreach (var n in needs)
        {
            var ordered = onOrder.GetValueOrDefault(n.TypeId);
            if (n.Missing <= ordered) continue;
            var need = new IndustryDemandService.RawNeed { Units = n.Wanted - n.OnColonies };
            need.Consumers.Add(ForColonies(need.Units));
            items.Add(BuyTask(n.TypeId, names.GetValueOrDefault(n.TypeId, string.Format(WorklistText.TypeWithId, n.TypeId)),
                              n.Missing - ordered, need, n.InAssets + ordered,
                              string.Format(WorklistText.PurchaseNeedOnHand, WantedBy(need), need.Units, n.InAssets)
                              + (ordered > 0 ? CommonText.ClauseSeparator + string.Format(WorklistText.OnOrder, ordered) : ""),
                              buyAt, buyName, alt));
        }
        return items;
    }

    /// <summary>A purchase of one material, at the materials buying station.</summary>
    private WorklistItem BuyTask(int typeId, string typeName, long quantity, IndustryDemandService.RawNeed need, long supply,
                                 string detail, long buyAt, string buyName, WorklistMarketAlt? alt) => new()
    {
        Key            = $"industry_buy:{typeId}",
        Source         = Id,
        // The amount belongs in the title — "buy this" without a number is not yet an
        // instruction — but the name leads, because the column sorts on this string and
        // a leading count sorts by digit, scattering an item's rows across the list.
        Kind           = WorklistKind.Buy,
        // Named as the screen shows it; TypeName below stays English.
        Title          = $"{SdeNames.Type(typeId, typeName)} × {quantity:N0}",
        Quantity       = quantity,
        // Prints merge too. A job needing copies and a stocking rule wanting some on the
        // shelf are one trip to the contract window, exactly as two demands for the same
        // mineral are one order — the contract-versus-market distinction only matters
        // against a market row for the same type, and a blueprint never has one.
        MergeKey       = WorklistItem.BuyMergeKey(buyAt, typeId),
        // Both halves of the subtraction, so a merge with an inventory rule wanting the
        // same material nets the shared stock once rather than once per demand. What the
        // started jobs already took is not supply, so it is left out of the credit.
        GrossDemand    = need.Units,
        SupplyCredited = supply,
        Detail         = detail + " — " + string.Format(WorklistText.ShortByTail, quantity),
        Readiness      = alt is null ? WorklistReadiness.Blocked : WorklistReadiness.Ready,
        BlockedBy      = alt is null
            ? (buyAt > 0 ? string.Format(WorklistText.BlockedNoMarketAltAt, buyName)
                         : WorklistText.BlockedNoBuyLocation)
            : "",
        CharacterId    = alt?.CharacterId   ?? 0,
        CharacterName  = alt?.CharacterName ?? "",
        LocationId     = buyAt,
        LocationName   = buyName,
        TypeId         = typeId,
        TypeName       = typeName,
        Priority       = WorklistPriority.ServesOther,
    };

    /// <summary>One material's shortfall and the supply already netted from it.</summary>
    private sealed record ShortRow(
        int TypeId, IndustryDemandService.RawNeed Need, long Have, long Taken, long Ordered, long Building,
        long Held, string HeldNote, long Short);

    /// <summary>
    /// Mineral, ice product and gas shortfalls routed through <see cref="RefineBuyPlanner"/>: a
    /// purchase for each ore, ice or compressed gas worth buying instead, and the material itself
    /// for whatever is still cheaper bought as it is.
    ///
    /// <para>Priced at the materials market (Settings → Market, manufacturing prices), the same
    /// figures the production calculator costs these materials at, with the haul rate and the
    /// leftover share from the Market tab of the worklist settings.</para>
    /// </summary>
    /// <summary>
    /// What ore, ice and gas turn into that we already hold more of than the plan uses, in reach.
    /// Leftover of these is worth nothing to the route planner: more Tritanium is no use to someone
    /// sitting on a surplus of it, so an ore is not chosen for it.
    /// </summary>
    private static async Task<HashSet<int>> SurplusAsync(
        AppDbContext db, Dictionary<int, List<Substitute>> subs,
        Dictionary<int, IndustryDemandService.RawNeed> raw, Dictionary<int, long> onHand,
        ProductionCalculatorService.AssetReach reach, CancellationToken ct)
    {
        var products = subs.Keys.ToList();
        var others = products.Where(t => !raw.ContainsKey(t)).ToList();
        var held = (await db.EsiAssets.AsNoTracking()
                .Where(a => others.Contains(a.TypeId))
                .Select(a => new { a.ItemId, a.TypeId, a.RootLocationId, a.OwnerType, a.OwnerId, a.Quantity })
                .ToListAsync(ct))
            .Where(a => reach.Counts(a.ItemId, a.RootLocationId, a.OwnerType, a.OwnerId))
            .GroupBy(a => a.TypeId)
            .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity));

        return products
            .Where(t => raw.TryGetValue(t, out var need)
                ? onHand.GetValueOrDefault(t) > need.Units
                : held.GetValueOrDefault(t) > 0)
            .ToHashSet();
    }

    /// <summary>
    /// What refine outputs would sell for at the materials market: its highest buy order. Leftover
    /// is credited at this, so an output nobody is buying counts for nothing (RefineBuyPlanner).
    /// </summary>
    private static async Task<Dictionary<int, double>> SalePricesAsync(
        AppDbContext db, Dictionary<int, List<Substitute>> subs, CancellationToken ct)
    {
        var cfg = (await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(ct))?.ManufacturingConfigId;
        if (cfg is null) return [];
        var ids = subs.Keys.ToList();
        return await db.MarketItemPrices.AsNoTracking()
            .Where(p => p.ConfigId == cfg && p.FromMarketData && ids.Contains(p.TypeId))
            .ToDictionaryAsync(p => p.TypeId, p => p.BuyPrice, ct);
    }

    private IEnumerable<WorklistItem> RefinedRoutes(
        ProductionContext ctx, Dictionary<int, List<Substitute>> subs, Dictionary<int, ShortRow> rows,
        HashSet<int> surplus, Dictionary<int, double> sale, HashSet<int> compressed,
        long buyAt, string buyName, WorklistMarketAlt? alt,
        Func<ShortRow, long, long, string, WorklistItem> MaterialTaskFor)
    {
        double Price(int typeId) => (double)ctx.UnitCosts.GetValueOrDefault(typeId);

        // No haul cost entered: compressed is always taken, since on a long haul it nearly always
        // wins and there is nothing to weigh it against. Only compressed forms are offered, and the
        // material itself is bought only when nothing compressed yields it. With a cost entered,
        // compressed, uncompressed and the material itself are compared delivered.
        var haul       = settings.BuyHaulIskPerM3;
        var directLast = haul is null;
        bool Offered(int sourceTypeId) => !directLast
            || compressed.Contains(sourceTypeId)
            || ctx.TypeGroupMap.TryGetValue(sourceTypeId, out var g) && g.GroupId == ReprocessingYields.CompressedGasGroupId
            || ctx.TypeNames.GetValueOrDefault(sourceTypeId, "").StartsWith("Compressed ", StringComparison.Ordinal);

        // Every source of any short material, with ALL of its outputs, so what a batch gives beyond
        // the shortfall is known and counted as leftover.
        var candidates = rows.Keys.SelectMany(t => subs[t]).Select(s => s.SourceTypeId).Where(Offered).ToHashSet();
        var sources = subs
            .SelectMany(kv => kv.Value.Where(s => candidates.Contains(s.SourceTypeId))
                                      .Select(s => (Product: kv.Key, Sub: s)))
            .GroupBy(x => x.Sub.SourceTypeId)
            .Select(g =>
            {
                var first = g.First().Sub;
                return new RefineBuyPlanner.Source(
                    g.Key, first.PortionSize,
                    g.Select(x => (x.Product, (double)x.Sub.PerPortion * x.Sub.Yield)).ToList(),
                    Price(g.Key), ctx.TypeVolumes.GetValueOrDefault(g.Key));
            })
            .ToList();

        var outputIds = sources.SelectMany(s => s.Outputs.Select(o => o.TypeId)).Concat(rows.Keys).ToHashSet();
        var prices    = outputIds.ToDictionary(t => t, Price);
        var volumes   = outputIds.ToDictionary(t => t, t => ctx.TypeVolumes.GetValueOrDefault(t));

        var plan = RefineBuyPlanner.Choose(
            rows.ToDictionary(r => r.Key, r => r.Value.Short), sources, prices, volumes,
            haul ?? 0, settings.LeftoverValuePercent / 100.0, surplus, sale, directLast);

        var yieldOf = sources.ToDictionary(s => s.TypeId,
            s => subs.Values.SelectMany(l => l).First(x => x.SourceTypeId == s.TypeId).Yield);

        string Name(int typeId) => SdeNames.Type(typeId,
            ctx.TypeNames.GetValueOrDefault(typeId, string.Format(WorklistText.TypeWithId, typeId)));
        string Listed(IReadOnlyDictionary<int, long> units) => string.Join(CommonText.ListSeparator,
            units.Where(u => u.Value > 0).OrderByDescending(u => u.Value * prices.GetValueOrDefault(u.Key))
                 .Select(u => $"{u.Value:N0} {ItemRef.Of(u.Key, Name(u.Key))}"));

        // The builds wanting any of these materials, as one list for WantedBy.
        IndustryDemandService.RawNeed Combined(IEnumerable<int> typeIds)
        {
            var all = new IndustryDemandService.RawNeed();
            foreach (var t in typeIds)
                if (rows.TryGetValue(t, out var r)) all.Consumers.AddRange(r.Need.Consumers);
            return all;
        }

        var items = new List<WorklistItem>();
        foreach (var p in plan.Picks)
        {
            var typeName = ctx.TypeNames.GetValueOrDefault(p.TypeId, string.Format(WorklistText.TypeWithId, p.TypeId));
            var wanted   = p.Gives.ToDictionary(g => g.Key, g => g.Value - p.Leftover.GetValueOrDefault(g.Key));

            items.Add(new WorklistItem
            {
                Key            = $"industry_buy_refined:{p.TypeId}",
                Source         = Id,
                Kind           = WorklistKind.Buy,
                Title          = $"{SdeNames.Type(p.TypeId, typeName)} × {p.Units:N0}",
                Quantity       = p.Units,
                MergeKey       = WorklistItem.BuyMergeKey(buyAt, p.TypeId),
                GrossDemand    = p.Units,
                SupplyCredited = 0,
                // What it is for first: the builds behind the shortfalls it fills, and the
                // shortfalls in full; then what it gives.
                Detail         = string.Format(WorklistText.RefinedBuyFor, WantedBy(Combined(wanted.Keys)),
                                     Listed(wanted.Keys.Where(rows.ContainsKey).ToDictionary(t => t, t => rows[t].Short)))
                               + " "
                               + string.Format(WorklistText.RefinedBuyGives, Listed(wanted),
                                     yieldOf.GetValueOrDefault(p.TypeId) * 100)
                               + (p.Leftover.Values.Any(v => v > 0)
                                     ? CommonText.ClauseSeparator + string.Format(WorklistText.RefinedBuyLeftover, Listed(p.Leftover))
                                     : "")
                               + " — " + string.Format(directLast ? WorklistText.RefinedBuyCostNoHaul : WorklistText.RefinedBuyCost,
                                                       p.Cost, p.DirectCost),
                Readiness      = alt is null ? WorklistReadiness.Blocked : WorklistReadiness.Ready,
                BlockedBy      = alt is null
                    ? (buyAt > 0 ? string.Format(WorklistText.BlockedNoMarketAltAt, buyName)
                                 : WorklistText.BlockedNoBuyLocation)
                    : "",
                CharacterId    = alt?.CharacterId   ?? 0,
                CharacterName  = alt?.CharacterName ?? "",
                LocationId     = buyAt,
                LocationName   = buyName,
                TypeId         = p.TypeId,
                TypeName       = typeName,
                Priority       = WorklistPriority.ServesOther,
            });
        }

        // The rest bought as it is: a whole shortfall nothing beat, or the part the picks leave.
        foreach (var (typeId, r) in rows.OrderBy(kv => ctx.TypeNames.GetValueOrDefault(kv.Key, "")))
        {
            var direct = plan.Direct.GetValueOrDefault(typeId);
            if (direct <= 0) continue;
            var cover = Math.Min(r.Short, plan.Covered.GetValueOrDefault(typeId));
            items.Add(MaterialTaskFor(r, direct, cover,
                cover > 0 ? CommonText.ClauseSeparator + string.Format(WorklistText.RefinedBuyCoveredBy, cover) : ""));
        }

        return items;
    }

    /// <summary>
    /// The builds that actually consume this material, so a row can say why it is wanted.
    ///
    /// <para>Taken from the builds that asked for it rather than from the top of the demand.
    /// Naming the first few things wanted would put "2 Avatar" against every line, including
    /// materials no Avatar touches — a plausible sentence that happens to be false, which is
    /// worse than no explanation at all.</para>
    /// </summary>
    private static string WantedBy(IndustryDemandService.RawNeed need)
    {
        // Named as the screen shows them: this is only ever the opening of a row's detail.
        var users = need.Consumers
            .GroupBy(c => c.TypeId)
            .Select(g => (Name: g.Key == 0 ? g.First().Name : string.Format(WorklistText.NameRuns, ItemRef.Of(g.Key, g.First().Name), g.Sum(c => c.Runs)),
                          Units: g.Sum(c => c.Units)))
            .OrderByDescending(u => u.Units)
            .ToList();
        if (users.Count == 0) return WorklistText.WantedByPlannedBuilds;

        var named = users.Take(2)
            .Select(u => u.Name)
            .ToList();
        var more = users.Count - named.Count;

        // One or two builds by name; any more only counted.
        return named.Count == 1
            ? string.Format(WorklistText.WantedForOne, named[0])
            : more > 0
                ? string.Format(WorklistText.WantedForTwoMore, named[0], named[1], more)
                : string.Format(WorklistText.WantedForTwo, named[0], named[1]);
    }

    /// <summary>
    /// A purchase's opening clause: what it is for, how much is needed, and how much is on hand —
    /// naming the scope, and the stock already eaten by jobs the asset poll has not seen, where
    /// they apply. A whole clause per case, since the pieces do not join the same way in every
    /// language.
    /// </summary>
    private string OnHandText(string wantedBy, long need, long have, long taken)
    {
        var place = settings.IndustryScopePlace;
        return (place.Length > 0, taken > 0) switch
        {
            (false, false) => string.Format(WorklistText.PurchaseNeedOnHand, wantedBy, need, have),
            (true,  false) => string.Format(WorklistText.PurchaseNeedOnHandIn, wantedBy, need, have, place),
            (false, true)  => string.Format(WorklistText.PurchaseNeedOnHandTaken, wantedBy, need, have, taken),
            (true,  true)  => string.Format(WorklistText.PurchaseNeedOnHandInTaken, wantedBy, need, have, place, taken),
        };
    }

    /// <summary>Shortfalls against inventory targets, for groups whose rule says to build.</summary>
    /// <summary>
    /// What the stocking rules want of each blueprint, <b>before</b> any stock is deducted.
    ///
    /// <para>⚠️ Gross on purpose. <see cref="InvRuleShortfall"/> subtracts what is on hand and
    /// returns nothing at all once stock covers the target — correct for a rule read on its own,
    /// wrong here, because the same copies are also about to be spent by jobs. The subtraction has
    /// to happen once, against both demands together, so this hands over the raw target and lets
    /// <see cref="PrintTasks"/> do the arithmetic.</para>
    ///
    /// <para>Rules at different stations take the larger target rather than the sum: a print is
    /// bought once and moved, so two stations each wanting one is one print to acquire, not two.</para>
    ///
    /// <para>Buy and Build rules apart. A Build rule's print is made — copied or invented — and is
    /// only bought here when it cannot be; see <see cref="MadePrints"/>.</para>
    /// </summary>
    private async Task<(Dictionary<int, long> Buy, Dictionary<int, long> Build)> BlueprintShelfWantAsync(
        AppDbContext db, ProductionContext ctx, CancellationToken ct)
    {
        var buy   = new Dictionary<int, long>();
        var build = new Dictionary<int, long>();

        var rules = await db.WorklistInvRules.AsNoTracking()
            .Where(r => r.Enabled)
            .ToListAsync(ct);
        if (rules.Count == 0) return (buy, build);

        var groupIds = rules.Select(r => r.GroupId).Distinct().ToList();
        var groups = await db.InvLevelGroups.AsNoTracking()
            .Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, ct);
        var items = await db.InvLevelItems.AsNoTracking()
            .Where(i => groupIds.Contains(i.GroupId)).ToListAsync(ct);

        foreach (var rule in rules)
        {
            if (!groups.TryGetValue(rule.GroupId, out var group)) continue;

            foreach (var gi in items.Where(i => i.GroupId == group.Id))
            {
                if (!ctx.BpTypeIds.Contains(gi.TypeId)) continue;

                var target = (long)gi.TargetQuantity * Math.Max(1, group.Multiplier);
                if (target <= 0) continue;

                var want   = rule.Action == "Build" ? build : buy;
                var wanted = InvRuleShortfall.FillLevel(target, rule.FillTargetPercent);
                if (wanted > want.GetValueOrDefault(gi.TypeId)) want[gi.TypeId] = wanted;
            }
        }

        return (buy, build);
    }

    /// <summary>
    /// Prints that would be made rather than bought, and when they cannot be.
    ///
    /// <para>A T2 print is invented — <c>inventable</c> already stands this generator down on it
    /// whenever invention can run. A T1 print is copied from an owned original by the invention
    /// generator (its CopyAsksAsync), when the park has a copy lab and somebody can run science.
    /// When neither holds there is no job that will ever answer the level or the order, and the
    /// print is bought.</para>
    /// </summary>
    /// <param name="Shelf">Copy runs Build rules want kept, gross.</param>
    /// <param name="Orders">Copy runs customer orders want: copies at full licensed runs.</param>
    private sealed record MadePrints(
        Dictionary<int, long> Shelf, Dictionary<int, long> Orders, HashSet<int> Copyable, bool CanCopy)
    {
        public bool Copied(int bpTypeId, bool anyOriginal) => anyOriginal && CanCopy && Copyable.Contains(bpTypeId);
    }

    /// <summary>
    /// Pending customer orders for things no job makes: prints, and items nothing manufactures.
    /// Units still to supply, how many orders, keyed by type. Empty when orders are not planned.
    ///
    /// <para>⚠️ The build side drops these as bought-not-built (IndustryDemandService skips any
    /// order no blueprint produces), so without this an order for a faction module, a mineral or
    /// a copy produced no task at all.</para>
    /// </summary>
    private async Task<Dictionary<int, (long Units, int Count, int Rank)>> OrderWantsAsync(
        AppDbContext db, ProductionContext ctx, CancellationToken ct)
    {
        if (!settings.PlanCustomerOrders) return [];

        var orders = (await db.TrackedOrders.AsNoTracking()
                .Where(o => o.Status == "pending" && o.Side != StorePosting.Buy).ToListAsync(ct))
            .Where(o => OrderContractLinks.StillToSupply(o) > 0)
            .ToList();

        // Ranked among every order, as the build side ranks them, so the due-first order's
        // purchase outranks the next one's.
        var rankOf = IndustryDemandService.Ranked(orders)
            .Select((o, i) => (o.Id, Rank: i)).ToDictionary(x => x.Id, x => x.Rank);

        return orders
            .Where(o => !ctx.BlueprintByProduct.ContainsKey(o.TypeId))
            .GroupBy(o => o.TypeId)
            .ToDictionary(g => g.Key, g => (g.Sum(o => (long)OrderContractLinks.StillToSupply(o)), g.Count(),
                                            g.Min(o => rankOf.GetValueOrDefault(o.Id, int.MaxValue))));
    }

    /// <summary>The ordered prints, in copy runs: a copy ordered is a copy at full licensed runs.</summary>
    private static async Task<Dictionary<int, long>> OrderPrintRunsAsync(
        AppDbContext db, ProductionContext ctx, Dictionary<int, (long Units, int Count, int Rank)> orderWants,
        CancellationToken ct)
    {
        var prints = orderWants.Keys.Where(ctx.BpTypeIds.Contains).ToList();
        if (prints.Count == 0) return [];

        var maxRuns = await db.SdeBlueprints.AsNoTracking()
            .Where(b => prints.Contains(b.TypeId))
            .ToDictionaryAsync(b => b.TypeId, b => Math.Max(1, b.MaxProductionLimit), ct);
        return prints.ToDictionary(p => p, p => orderWants[p].Units * maxRuns.GetValueOrDefault(p, 1));
    }

    /// <summary>
    /// A purchase for each customer order of an item nothing manufactures, netted against what
    /// is on hand in reach and already on order.
    ///
    /// <para>Merged by station and type with any other purchase of the same thing — a build's
    /// material, an inventory rule — so the shared stock is netted once (GrossDemand and
    /// SupplyCredited).</para>
    /// </summary>
    private static async Task<List<WorklistItem>> OrderBuyTasksAsync(
        AppDbContext db, ProductionContext ctx, Dictionary<int, (long Units, int Count, int Rank)> orderWants,
        ProductionCalculatorService.AssetReach reach, IReadOnlySet<long>? scope, IReadOnlySet<long>? corps,
        long buyAt, string buyName, WorklistMarketAlt? alt, CancellationToken ct)
    {
        var typeIds = orderWants.Keys.Where(t => !ctx.BpTypeIds.Contains(t)).ToList();
        if (typeIds.Count == 0) return [];

        var onHand = (await db.EsiAssets.AsNoTracking()
                .Where(a => typeIds.Contains(a.TypeId))
                .Select(a => new { a.ItemId, a.TypeId, a.RootLocationId, a.OwnerType, a.OwnerId, a.Quantity })
                .ToListAsync(ct))
            .Where(a => reach.Counts(a.ItemId, a.RootLocationId, a.OwnerType, a.OwnerId))
            .GroupBy(a => a.TypeId)
            .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity));
        foreach (var m in await ContractLag.InTransitAsync(db, ct, typeIds))
        {
            if (scope is not null && !scope.Contains(m.Site)) continue;
            if (m.OwnerType == "corporation" && corps is not null && !corps.Contains(m.OwnerId)) continue;
            onHand[m.TypeId] = Math.Max(0, onHand.GetValueOrDefault(m.TypeId) + m.Units);
        }

        var onOrder = await OnOrderAsync(db, typeIds, ct);

        var items = new List<WorklistItem>();
        foreach (var typeId in typeIds.OrderBy(t => ctx.TypeNames.GetValueOrDefault(t, "")))
        {
            var (units, count, rank) = orderWants[typeId];
            var have    = onHand.GetValueOrDefault(typeId);
            var ordered = onOrder.GetValueOrDefault(typeId);
            var short_  = units - have - ordered;
            if (short_ <= 0) continue;

            var typeName = ctx.TypeNames.GetValueOrDefault(typeId, string.Format(WorklistText.TypeWithId, typeId));
            items.Add(new WorklistItem
            {
                Key            = $"order_buy:{typeId}",
                Source         = "material_purchases",
                Kind           = WorklistKind.Buy,
                Title          = $"{SdeNames.Type(typeId, typeName)} × {short_:N0}",
                Quantity       = short_,
                MergeKey       = WorklistItem.BuyMergeKey(buyAt, typeId),
                GrossDemand    = units,
                SupplyCredited = have + ordered,
                Detail         = string.Format(WorklistText.ReasonPendingOrders, count, units) + " "
                               + string.Format(WorklistText.OrderNothingMakesIt, have)
                               + (ordered > 0 ? CommonText.ClauseSeparator + string.Format(WorklistText.OnOrder, ordered) : "")
                               + " — " + string.Format(WorklistText.ShortByTail, short_),
                Readiness      = alt is null ? WorklistReadiness.Blocked : WorklistReadiness.Ready,
                BlockedBy      = alt is null
                    ? (buyAt > 0 ? string.Format(WorklistText.BlockedNoMarketAltAt, buyName)
                                 : WorklistText.BlockedNoBuyLocation)
                    : "",
                CharacterId    = alt?.CharacterId   ?? 0,
                CharacterName  = alt?.CharacterName ?? "",
                LocationId     = buyAt,
                LocationName   = buyName,
                TypeId         = typeId,
                TypeName       = typeName,
                Priority       = WorklistPriority.ForOrder(rank),
            });
        }
        return items;
    }

    /// <summary>
    /// Every blueprint that has to be acquired: what the jobs need, plus what the shelf wants,
    /// less what is already owned — worked out once, here.
    ///
    /// <para>⚠️ This is the only place blueprint demand is totalled, and
    /// <see cref="InventoryLevelGenerator"/> deliberately skips blueprint types so it stays that
    /// way. Two Avatar copies, two builds queued and a standing target of one used to produce
    /// nothing at all: the job side subtracted the two copies from its two, the stocking side
    /// subtracted the same two copies from its one, and both fell to zero. One pile of supply
    /// cannot be spent twice. Summed and subtracted once it is 2 + 1 − 2 = 1, which is the print
    /// actually missing.</para>
    ///
    /// <para>Jobs take from stock first and the shelf gets the remainder, which is why the sum is
    /// taken before the subtraction rather than after: the copies are consumed by the builds, and
    /// it is the standing target that ends up short.</para>
    /// </summary>
    private static List<WorklistItem> PrintTasks(
        ProductionContext ctx, List<ProductionQueueEntry> queue,
        List<BlueprintStock> allPrints, PrintOwnership owned, Dictionary<long, int> takenByInvention,
        Dictionary<int, (long Runs, string For)> treeNeed, HashSet<int> inventable,
        Dictionary<int, int> ownedInAssets, Dictionary<int, (long All, long InTransit)> printMoves, Dictionary<int, long> shelfWant,
        MadePrints made, long buyAt, string buyName, WorklistMarketAlt? alt)
    {
        var items = new List<WorklistItem>();

        // What the queued builds need, one print per run — a copy is spent by the job that uses
        // it, so two builds need two.
        var jobNeed = new Dictionary<int, long>();
        var forWhat = new Dictionary<int, string>();
        foreach (var entry in queue.OrderBy(q => q.TypeId))
        {
            if (!ctx.BlueprintByProduct.TryGetValue(entry.TypeId, out var bp)) continue;
            jobNeed[bp.TypeId] = jobNeed.GetValueOrDefault(bp.TypeId)
                               + IndustryJobSplit.RunsFor(entry.Quantity, Math.Max(1, bp.Quantity));
            // Only ever read out in the row's detail, so named as the screen shows it.
            forWhat.TryAdd(bp.TypeId, ItemRef.Of(entry.TypeId, entry.TypeName));
        }

        // What the material tree asks for, in runs, at every level — the queue above only sees
        // the root product's own print, and a Revelation's seven Capital Absorption Thruster
        // Arrays need seven runs of a print the queue never names. Where both count the same
        // print — a BPC-only root product is in both — they are counting the same job, so the
        // larger is taken rather than the sum. The tree's figure is already net of sub-assemblies
        // on hand, so it is the more exact of the two whenever they differ.
        foreach (var (bpTypeId, (runs, @for)) in treeNeed)
        {
            jobNeed[bpTypeId] = Math.Max(jobNeed.GetValueOrDefault(bpTypeId), runs);
            forWhat.TryAdd(bpTypeId, @for);
        }

        // The union, so a blueprint that is only stocked — nothing queued to build with it — is
        // still acquired. Iterating the queue alone would lose it the moment this became the one
        // place the demand is totalled.
        foreach (var bpTypeId in jobNeed.Keys.Concat(shelfWant.Keys).Concat(made.Shelf.Keys).Concat(made.Orders.Keys)
                                             .Distinct().OrderBy(id => id))
        {
            // Invented, not bought — except what a customer ordered. Invention plans from build
            // demand and levels, never from an order for the print itself, so that is still bought.
            var invented = inventable.Contains(bpTypeId);
            if (invented && !made.Orders.ContainsKey(bpTypeId)) continue;

            // Supply from both tables. The blueprints table does not cover every structure the
            // assets table does — this corporation has 5,518 blueprint rows and none at the staging structure,
            // where assets list two Avatar copies — and "absent from that table" is not the same
            // fact as "not owned".
            var mine = allPrints.Where(p => p.TypeId == bpTypeId && owned.Owns(p)).ToList();

            var anyOriginal = mine.Any(p => p.IsOriginal);

            // ⚠️ RUNS, not copies, on both sides of the subtraction. A copy is not one blueprint's
            // worth of anything: it carries runs, and a run is what a job spends and what a
            // stocking rule on a blueprint asks for. Two Ark copies of two and three runs are five
            // runs of production; counted as "2 owned" against a demand of four they asked the
            // contract window for two more prints that were not needed.
            var held = mine.Where(p => !p.IsOriginal).Sum(p => (long)p.Runs - takenByInvention.GetValueOrDefault(p.ItemId));

            // ⚠️ The assets fallback carries no runs, ME or TE — those rows can be counted and not
            // planned against. One run apiece is a floor, and deliberately the same floor the old
            // count-only arithmetic assumed, so nothing gets worse where the blueprints table is
            // the one with the gap.
            if (mine.Count == 0) held = ownedInAssets.GetValueOrDefault(bpTypeId);

            // ⚠️ Added whichever table spoke: a print in a courier is in neither. The same floor
            // of one run apiece, since neither a cargo line nor a contract line carries runs. The
            // assets have the rest of what contracts did already; the blueprints table does not.
            var moved = printMoves.GetValueOrDefault(bpTypeId);
            held = Math.Max(0, held + (mine.Count == 0 ? moved.InTransit : moved.All));

            var jobs  = invented ? 0 : jobNeed.GetValueOrDefault(bpTypeId);    // runs the queued builds spend

            // A Build rule's level and a customer order are copied when they can be — the
            // invention generator raises that job — and bought only when they cannot.
            var copied = made.Copied(bpTypeId, anyOriginal);

            // Runs the stocking rules want kept. Two rules are two statements of one shelf.
            var shelf  = invented ? 0 : Math.Max(shelfWant.GetValueOrDefault(bpTypeId),
                                                 copied ? 0 : made.Shelf.GetValueOrDefault(bpTypeId));
            var orders = copied ? 0 : made.Orders.GetValueOrDefault(bpTypeId);   // runs customers ordered

            // An original is never spent by the job it runs, so one covers every run there will
            // ever be — but it does not fill a shelf target, which asks for copies to be there.
            // Invention is the reason that distinction matters: it runs off a copy and cannot
            // touch the original, however many runs the original is good for.
            var demand = (anyOriginal ? 0 : jobs) + shelf + orders;

            var stillNeeded = Math.Max(0, demand - held);
            if (stillNeeded <= 0) continue;

            var bpName = ctx.TypeNames.GetValueOrDefault(
                             bpTypeId, string.Format(WorklistText.BlueprintWithId, bpTypeId));
            var price  = ctx.BpcPerRun.TryGetValue(bpTypeId, out var opts) && opts.Count > 0
                ? " " + string.Format(WorklistText.PrintContractPrice, opts.Min(o => o.PerRun))
                : "";

            // Spelled out, because the number is a subtraction the reader cannot see.
            var parts = new List<string>(3);
            if (jobs  > 0) parts.Add(forWhat.TryGetValue(bpTypeId, out var usedFor)
                                         ? string.Format(WorklistText.PrintRunsFor, jobs, usedFor)
                                         : string.Format(WorklistText.PrintRunsForQueued, jobs));
            if (shelf > 0) parts.Add(string.Format(WorklistText.PrintRunsToStock, shelf));
            if (orders > 0) parts.Add(string.Format(WorklistText.PrintRunsForOrders, orders));

            // Runs are bought as copies: the copy's picture and "(Copy)". A reaction formula is
            // always an original, and is neither labelled nor drawn as a copy.
            var isFormula = ctx.BpProducts.Any(p => p.TypeId == bpTypeId && p.Activity == "reaction");
            var print     = isFormula ? PrintKind.None : PrintKind.Copy;

            var haveText = CommonText.ClauseSeparator + (anyOriginal ? WorklistText.PrintOriginalOwned
                                 : held > 0    ? string.Format(WorklistText.PrintCopiesOwned, held)
                                               : WorklistText.PrintNoneOwned);

            items.Add(new WorklistItem
            {
                Key           = $"industry_print:{bpTypeId}",
                Source        = "material_purchases",
                Kind          = WorklistKind.Buy,
                Title         = string.Format(WorklistText.PrintTitle, PrintLabel.Name(bpTypeId, bpName, print), stillNeeded),
                TitleTag      = "BPO/BPC",
                TypeImage     = isFormula ? "bp" : "bpc",
                Print         = print,
                Quantity      = stillNeeded,
                MergeKey      = WorklistItem.BuyMergeKey(buyAt, bpTypeId),
                Detail        = $"{string.Join(" + ", parts)}{haveText} — "
                              + string.Format(WorklistText.PrintShortRuns, stillNeeded) + price,
                Readiness     = WorklistReadiness.Ready,
                CharacterId   = alt?.CharacterId   ?? 0,
                CharacterName = alt?.CharacterName ?? "",
                LocationId    = buyAt,
                LocationName  = buyName,
                TypeId        = bpTypeId,
                TypeName      = bpName,
                Priority      = WorklistPriority.ServesOther,
            });
        }

        return items;
    }

    /// <summary>
    /// Units of each material that live jobs will deliver.
    ///
    /// <para>Counted in units rather than runs, because a reaction run yields thousands and a
    /// component run yields one; comparing runs against a material shortfall would be comparing
    /// different things. "ready" counts too — the job is finished and the units exist, they are
    /// just not collected.</para>
    /// </summary>
    private static async Task<Dictionary<int, long>> InFlightOutputAsync(
        AppDbContext db, ProductionContext ctx, List<int> typeIds,
        HashSet<long>? scope, CancellationToken ct)
    {
        if (typeIds.Count == 0) return [];

        var jobs = await db.EsiIndustryJobs.AsNoTracking()
            .Where(j => (j.Status == "active" || j.Status == "paused" || j.Status == "ready")
                        && j.ProductTypeId != null && typeIds.Contains(j.ProductTypeId!.Value))
            .Select(j => new { j.ProductTypeId, j.Runs, j.FacilityId })
            .ToListAsync(ct);

        return jobs
            .Where(j => scope is null || scope.Contains(j.FacilityId))
            .GroupBy(j => j.ProductTypeId!.Value)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(j => (long)j.Runs
                                * Math.Max(1, ctx.BlueprintByProduct.TryGetValue(g.Key, out var bp)
                                                  ? bp.Quantity : 1)));
    }

    /// <summary>
    /// How much of each shortfall is already covered in an unrefined form, and by what.
    ///
    /// <para>Counts what is on order as well as what is held. An open buy order for compressed
    /// gas is as surely incoming as one for the gas itself, and ignoring it raised a second
    /// purchase for material already bought — the same double-buy the direct on-order check
    /// exists to prevent, one conversion removed.</para>
    /// </summary>
    private static async Task<Dictionary<int, (long Units, string Note)>> SubstituteStockAsync(
        AppDbContext db, Dictionary<int, List<Substitute>> subs,
        List<int> shortTypeIds, ProductionCalculatorService.AssetReach reach,
        IReadOnlySet<long>? scope, IReadOnlySet<long>? corps, CancellationToken ct)
    {
        var wanted = shortTypeIds.Where(subs.ContainsKey).ToList();
        if (wanted.Count == 0) return [];

        var sourceIds = wanted.SelectMany(w => subs[w]).Select(s => s.SourceTypeId).Distinct().ToList();

        var held = (await db.EsiAssets.AsNoTracking()
                .Where(a => sourceIds.Contains(a.TypeId))
                .Select(a => new { a.ItemId, a.TypeId, a.RootLocationId, a.OwnerType, a.OwnerId, a.Quantity })
                .ToListAsync(ct))
            .Where(a => reach.Counts(a.ItemId, a.RootLocationId, a.OwnerType, a.OwnerId))
            .GroupBy(a => a.TypeId)
            .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity));

        // And a courier's cargo, exactly as the material's own stock is counted: compressed ore on
        // its way yields as surely as compressed ore in a hangar, and leaving it out asked for its
        // minerals the moment it left. What contracts did otherwise is in the rows already
        // (AssetActivity). Never below zero. See ContractLag.
        foreach (var m in await ContractLag.InTransitAsync(db, ct, sourceIds))
        {
            if (scope is not null && !scope.Contains(m.Site)) continue;
            if (m.OwnerType == "corporation" && corps is not null && !corps.Contains(m.OwnerId)) continue;
            held[m.TypeId] = Math.Max(0, held.GetValueOrDefault(m.TypeId) + m.Units);
        }

        var ordered = await OnOrderAsync(db, sourceIds, ct);

        var result = new Dictionary<int, (long, string)>();

        foreach (var typeId in wanted)
        {
            long total = 0;
            var  from  = new List<string>();

            // Each source is counted in full against every product it yields. One batch of ice
            // gives all of its outputs at once, so there is nothing to apportion. Named, and
            // listed, as the screen shows them — this is only ever a clause of the row's detail.
            foreach (var s in subs[typeId].OrderBy(s => SdeNames.Type(s.SourceTypeId, s.SourceName)))
            {
                var have  = held.GetValueOrDefault(s.SourceTypeId);
                var due   = ordered.GetValueOrDefault(s.SourceTypeId);
                var units = have + due;
                if (units <= 0) continue;

                var gives = s.From(units);
                if (gives <= 0) continue;

                var shown = ItemRef.Of(s.SourceTypeId, s.SourceName);
                total += gives;
                from.Add(due > 0
                    ? string.Format(WorklistText.HeldAndOnOrder, have, shown, due)
                    : $"{units:N0} {shown}");
            }

            if (total <= 0) continue;

            // A clause of the detail's list, so it opens with the list's own comma.
            var named = string.Join(CommonText.ListSeparator, from.Take(3));
            result[typeId] = (total, CommonText.ClauseSeparator + (from.Count > 3
                ? string.Format(WorklistText.RecoverableFromMore, total, named, from.Count - 3)
                : string.Format(WorklistText.RecoverableFrom, total, named)));
        }

        return result;
    }

    /// <summary>
    /// The invention the worklist will plan, from the same <see cref="InventionService.PlanDemandAsync"/>
    /// the invention generator and the logistics pass use — so the datacores bought are the
    /// datacores the suggested jobs will eat and the hauls will carry, to the unit.
    /// </summary>
    private async Task<List<InventionService.InventionNeed>> InventionNeedsAsync(
        AppDbContext db, ProductionContext ctx, Dictionary<int, BuildDemand> demand,
        List<BlueprintStock> allPrints, PrintOwnership owned,
        List<IndustryCandidate> candidates, CancellationToken ct)
    {
        var scientists = candidates.Where(c => c.Runs(IndustryPool.Science)).ToList();
        if (scientists.Count == 0) return [];

        return await invention.PlanNeedsAsync(
            demand, await demands.BlueprintLevelsAsync(db, ct), ctx,
            allPrints.GroupBy(p => p.TypeId).ToDictionary(g => g.Key, g => g.ToList()), owned,
            await invention.DecryptorsAsync(ct), settings, scientists, ct);
    }

    private async Task<HashSet<long>?> ScopeAsync(AppDbContext db, int parkId, CancellationToken ct)
    {
        var scope = await InvLevelService.ResolveScopeFilterAsync(
            db, settings.IndustryScope, settings.IndustryScopeId, ct);
        if (scope is not null)
        {
            scope.UnionWith(await db.WorklistIndyScopeStations.AsNoTracking()
                .Select(s => s.LocationId).ToListAsync(ct));

            // The park's own facilities are always in scope, as the job generator has them: a
            // job's inputs sitting in the structure it runs in cannot sensibly be called out of
            // reach, and the jobs running there are the ones whose output has to count.
            scope.UnionWith(await db.IndyStructures.AsNoTracking()
                .Where(s => s.ParkId == parkId && s.RealStructureId != null)
                .Select(s => s.RealStructureId!.Value).ToListAsync(ct));
        }
        return scope;
    }

    /// <summary>
    /// Types a Build rule has taken responsibility for, so this generator leaves them alone.
    ///
    /// <para>⚠️ Only the ones something can actually make. A group is a list of items and a rule
    /// applies to all of them, so a Build rule routinely covers something with no blueprint at
    /// all — a planetary product like Self-Harmonizing Power Core sitting in a group beside
    /// components that are built. Claiming those here dropped them from the worklist entirely:
    /// nothing bought them because a Build rule covered them, and no job could be made because
    /// nothing manufactures them. No row, no warning, and the job generator's own comment on
    /// skipping them says "a Buy rule's job, not this" — the rule that had just been switched
    /// away.</para>
    ///
    /// <para>Tested against the same index the job generator uses, so the two agree by
    /// construction rather than by both remembering to. This does not second-guess a rule: a
    /// buildable item under a Buy rule is still bought, which is a legitimate choice, and a
    /// buildable item under a Build rule is still left to the job side. Only the impossible case
    /// falls back.</para>
    /// </summary>
    private static async Task<HashSet<int>> BuildManagedTypesAsync(
        AppDbContext db, ProductionContext ctx, CancellationToken ct) =>
        (await db.InvLevelItems.AsNoTracking()
            .Where(i => db.WorklistInvRules.Any(r => r.Enabled && r.Action == "Build"
                                                  && r.GroupId == i.GroupId))
            .Select(i => i.TypeId)
            .ToListAsync(ct))
        .Where(ctx.BlueprintByProduct.ContainsKey)
        .ToHashSet();

    /// <summary>Open buy orders, deduped the way the rest of the tool does: a corp order placed
    /// by one of our characters comes back from both endpoints under the same id.</summary>
    private static async Task<Dictionary<int, long>> OnOrderAsync(
        AppDbContext db, List<int> typeIds, CancellationToken ct) =>
        (await db.EsiMarketOrders.AsNoTracking()
                .Where(o => o.IsBuyOrder && !o.IsHistory && typeIds.Contains(o.TypeId))
                .Select(o => new { o.OrderId, o.OwnerType, o.TypeId, o.VolumeRemain })
                .ToListAsync(ct))
            .GroupBy(o => o.OrderId)
            .Select(g => g.FirstOrDefault(o => o.OwnerType == "corporation") ?? g.First())
            .GroupBy(o => o.TypeId)
            .ToDictionary(g => g.Key, g => g.Sum(o => (long)o.VolumeRemain));
}
