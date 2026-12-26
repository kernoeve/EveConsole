using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;
using EveConsole.Services.Worklist;

namespace EveConsole.Services;

public class ProductionCalculatorService(IDbContextFactory<AppDbContext> dbFactory)
{
    private const string MfgActivity = "manufacturing";
    private const string RxnActivity = "reaction";
    private const double UpwellRoleBonus    = 0.97;
    private const double UpwellMatBonus     = 0.01;
    private const double SccSurcharge       = 0.04;
    private const int    AttrMfgME          = 2594;
    private const int    AttrRxnME          = 2714;
    private const int    AttrRigLowsecMult  = 2356;
    private const int    AttrRigNullsecMult = 2357;
    private const int    AttrRigJobCost     = 2595;   // a lab rig's cost bonus, percent, negative
    private const int    AttrHullJobCost    = 2601;   // an engineering complex's job cost multiplier

    private static readonly HashSet<string> UpwellKeys    = ["raitaru","azbel","sotiyo","athanor","tatara","astrahus","fortizar","keepstar","draccous","horiuchi","moreau","prometheus","lancer"];
    private static readonly HashSet<string> EngComplexKeys = ["raitaru","azbel","sotiyo"];

    // What a whole job eats of one material. See IndustryMe.JobMaterialTotal — one definition,
    // shared with the build costs so the plan and the price of it cannot disagree.
    private static long JobMaterialTotal(int baseQty, double factor, long runs) =>
        IndustryMe.JobMaterialTotal(baseQty, factor, runs);

    /// <summary>
    /// Loads a plan once and reuses it. Identical for every item and responsible for nearly all
    /// of a plan's cost, so a caller costing thousands of items should load it once and pass it
    /// to <see cref="Calculate"/> rather than going through <see cref="CalculateAsync"/> each time.
    /// </summary>
    /// <summary>
    /// Everything a plan needs, for one park. Some twenty-five queries — and inside a worklist
    /// build, fetched once and shared by every generator that asks for the same park (see
    /// <see cref="Worklist.BuildCache"/>). Shareable because nothing mutates a context:
    /// <see cref="Calculate"/> copies the price table before overlaying it.
    /// </summary>
    public Task<ProductionContext> LoadContextAsync(int parkId, CancellationToken ct = default)
        => Worklist.BuildCache.GetOrAddAsync($"ProductionContext:{parkId}", () => LoadContextUncachedAsync(parkId, ct));

    private async Task<ProductionContext> LoadContextUncachedAsync(int parkId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // ── Load blueprint index ────────────────────────────────────────────
        // Published blueprints only — some products also have an unpublished "Test
        // Reaction Blueprint" with a tiny output quantity that would inflate materials.
        var bpProducts = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => (p.Activity == MfgActivity || p.Activity == RxnActivity)
                     && db.SdeTypes.Any(t => t.TypeId == p.TypeId && t.Published))
            .ToListAsync(ct);

        var blueprintByProduct = bpProducts
            .GroupBy(p => p.ProductTypeId)
            .ToDictionary(g => g.Key, g => g.First());

        var bpTypeIds = bpProducts.Select(p => p.TypeId).Distinct().ToList();

        var bpMaterials = await db.SdeBlueprintMaterials.AsNoTracking()
            .Where(m => bpTypeIds.Contains(m.TypeId) &&
                        (m.Activity == MfgActivity || m.Activity == RxnActivity))
            .ToListAsync(ct);

        var materialsByBp = bpMaterials
            .GroupBy(m => m.TypeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // BPO-sourced blueprints: buyable on the market, or invented from a buyable source
        // blueprint. Anything else is a BPC bought from contracts and added as an input material.
        var marketBlueprints = (await db.SdeTypes.AsNoTracking()
            .Where(t => bpTypeIds.Contains(t.TypeId) && t.MarketGroupId != null)
            .Select(t => t.TypeId).ToListAsync(ct)).ToHashSet();
        // BPC-only loot tiers (Storyline 3, Faction 4, Officer 5, Deadspace 6) have no obtainable BPO
        // even when the blueprint carries a market group (e.g. Imperial Navy Bastion Module Blueprint)
        // — their build consumes a purchased BPC, so drop them from the BPO set.
        var mfgProductIds = bpProducts.Where(p => p.Activity == MfgActivity)
            .Select(p => p.ProductTypeId).Distinct().ToList();
        var bpcOnlyProductIds = (await db.SdeTypes.AsNoTracking()
            .Where(t => mfgProductIds.Contains(t.TypeId) && t.MetaGroupId >= 3 && t.MetaGroupId <= 6)
            .Select(t => t.TypeId).ToListAsync(ct)).ToHashSet();
        marketBlueprints.ExceptWith(bpProducts
            .Where(p => p.Activity == MfgActivity && bpcOnlyProductIds.Contains(p.ProductTypeId))
            .Select(p => p.TypeId));
        var inventionRows = await db.SdeBlueprintProducts.AsNoTracking()
                .Where(p => p.Activity == "invention")
                .Select(p => new { p.TypeId, p.ProductTypeId }).ToListAsync(ct);
        var inventedFromMarket = inventionRows
            .Where(r => marketBlueprints.Contains(r.TypeId))
            .Select(r => r.ProductTypeId).ToHashSet();

        // ── Science: what an invented copy costs (see ScienceCost) ──────────
        var inventionService = new Worklist.InventionService(dbFactory);
        var inventionRecipes = await inventionService.LoadAsync(
            inventionRows.Select(r => r.ProductTypeId).Distinct().ToList(), ct);
        // A source that manufactures nothing is a relic, used up by the attempt rather than copied.
        var manufacturingBps = (await db.SdeBlueprintProducts.AsNoTracking()
                .Where(p => p.Activity == MfgActivity).Select(p => p.TypeId).Distinct().ToListAsync(ct))
            .ToHashSet();
        var relicSources = inventionRows.Select(r => r.TypeId)
            .Where(id => !manufacturingBps.Contains(id)).ToHashSet();
        var decryptors = await inventionService.DecryptorsAsync(ct);
        var decryptorPrefs = await db.AppPreferences.AsNoTracking()
            .Where(p => p.Key == Worklist.WorklistSettings.ShipDecryptorKey || p.Key == Worklist.WorklistSettings.OtherDecryptorKey)
            .ToDictionaryAsync(p => p.Key, p => p.Value, ct);
        // ── Type names and group/category info ─────────────────────────────
        var typeRows = await db.SdeTypes.AsNoTracking()
            .Select(t => new { t.TypeId, t.Name, t.Volume, t.PackagedVolume })
            .ToListAsync(ct);

        var typeNames   = typeRows.ToDictionary(t => t.TypeId, t => t.Name);
        var typeVolumes = typeRows.ToDictionary(t => t.TypeId, t => t.Volume);

        // Hauling, a flat ISK per m³ on what is bought. See ProductionContext.Delivered.
        var haulRate = BuildCostService.HaulRateOf(await db.AppPreferences.AsNoTracking()
            .Where(p => p.Key == BuildCostService.HaulKey).Select(p => p.Value).FirstOrDefaultAsync(ct));
        var haulVolumes = haulRate > 0m
            ? typeRows.ToDictionary(t => t.TypeId, t => t.PackagedVolume > 0 ? t.PackagedVolume : t.Volume)
            : [];

        // Named record structs rather than anonymous types: these have to survive being returned
        // from this method, which an anonymous type cannot do.
        var typeGroupMap = await db.SdeTypes.AsNoTracking()
            .Select(t => new ProductionContext.TypeGroup(t.TypeId, t.GroupId))
            .ToDictionaryAsync(t => t.TypeId, ct);

        var groupCatMap = await db.SdeGroups.AsNoTracking()
            .Select(g => new ProductionContext.GroupCat(g.GroupId, g.CategoryId, g.Name))
            .ToDictionaryAsync(g => g.GroupId, ct);

        // Classification for the default-ME rule (shared with BuildCostService via IndustryMe).
        var t2TypeIds = (await db.SdeTypes.AsNoTracking()
            .Where(t => t.MetaGroupId == 2).Select(t => t.TypeId).ToListAsync(ct)).ToHashSet();
        var titanKeepstarIds = (await db.SdeTypes.AsNoTracking()
            .Where(t => t.GroupId == IndustryMe.TitanGroupId
                     || t.GroupId == IndustryMe.SuperGroupId
                     || t.TypeId  == IndustryMe.KeepstarTypeId
                     || t.TypeId  == IndustryMe.FortizarTypeId)
            .Select(t => t.TypeId).ToListAsync(ct)).ToHashSet();

        // ── Park / structure data ──────────────────────────────────────────
        var structures  = await db.IndyStructures.AsNoTracking().Where(s => s.ParkId == parkId).ToListAsync(ct);
        var rigs        = await db.IndyStructureRigs.AsNoTracking()
            .Where(r => structures.Select(s => s.Id).Contains(r.StructureId))
            .ToListAsync(ct);
        var park          = await db.IndyParks.AsNoTracking().FirstOrDefaultAsync(p => p.Id == parkId, ct);
        var defaultStruct = park?.DefaultStructureId is { } dsId
            ? structures.FirstOrDefault(s => s.Id == dsId)
            : null;
        var assignments   = await db.IndyCategoryAssignments.AsNoTracking().Where(a => a.ParkId == parkId).ToListAsync(ct);
        var itemExceptions = await db.IndyItemExceptions.AsNoTracking().Where(e => e.ParkId == parkId).ToListAsync(ct);
        var itemOverrides  = itemExceptions
            .Where(e => e.StructureId.HasValue)
            .ToDictionary(e => e.TypeId, e => structures.FirstOrDefault(s => s.Id == e.StructureId!.Value));

        // ── Rig dogma attributes ───────────────────────────────────────────
        var rigTypeIds = rigs.Select(r => r.RigTypeId).Distinct().ToList();
        var rigAttrs   = rigTypeIds.Count > 0
            ? await db.SdeTypeDogmaAttributes.AsNoTracking()
                .Where(a => rigTypeIds.Contains(a.TypeId) &&
                            (a.AttributeId == AttrMfgME || a.AttributeId == AttrRxnME ||
                             a.AttributeId == AttrRigLowsecMult || a.AttributeId == AttrRigNullsecMult))
                .ToListAsync(ct)
            : [];

        var mfgRigBonusAttr    = new Dictionary<int, double>();
        var rxnRigBonusAttr    = new Dictionary<int, double>();
        var rigLowsecMultAttr  = new Dictionary<int, double>();
        var rigNullsecMultAttr = new Dictionary<int, double>();
        foreach (var a in rigAttrs)
        {
            if (a.AttributeId == AttrMfgME)          mfgRigBonusAttr[a.TypeId]    = Math.Abs(a.Value) / 100.0;
            if (a.AttributeId == AttrRxnME)          rxnRigBonusAttr[a.TypeId]    = Math.Abs(a.Value) / 100.0;
            if (a.AttributeId == AttrRigLowsecMult)  rigLowsecMultAttr[a.TypeId]  = a.Value;
            if (a.AttributeId == AttrRigNullsecMult) rigNullsecMultAttr[a.TypeId] = a.Value;
        }

        // Load rig names to determine which production category each rig applies to.
        // Standup rigs follow a strict "Basic/Advanced [Category]" naming convention.
        var rigTypeNames = rigTypeIds.Count > 0
            ? await db.SdeTypes.AsNoTracking()
                .Where(t => rigTypeIds.Contains(t.TypeId))
                .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct)
            : new Dictionary<int, string>();

        // ⚠️ One copy, in IndyRigMatching. This was a third private transcription of the
        // same rules, and all three had drifted: none of them knew the XL rigs, so a Sotiyo
        // costed a titan with no rig bonus at all.
        static string RigCategoryFromName(string n) => IndyRigMatching.RigCategoryFromName(n);

        var rigCategoryKeys = rigTypeIds.ToDictionary(
            id => id,
            id => rigTypeNames.TryGetValue(id, out var n) ? RigCategoryFromName(n) : "");

        // Science job cost bonuses: the lab rigs', and each hull's role multiplier.
        var labRigCost = rigTypeIds.Count > 0
            ? (await db.SdeTypeDogmaAttributes.AsNoTracking()
                    .Where(a => rigTypeIds.Contains(a.TypeId) && a.AttributeId == AttrRigJobCost)
                    .Select(a => new { a.TypeId, a.Value }).ToListAsync(ct))
                .ToDictionary(a => a.TypeId, a => Math.Abs(a.Value) / 100.0)
            : [];
        var hullCost = (await (from a in db.SdeTypeDogmaAttributes.AsNoTracking()
                               join t in db.SdeTypes.AsNoTracking() on a.TypeId equals t.TypeId
                               where a.AttributeId == AttrHullJobCost
                               select new { t.Name, a.Value }).ToListAsync(ct))
            .GroupBy(h => h.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().Value);

        // ── Per-structure cost indices ─────────────────────────────────────
        var systemNames = structures.Select(s => s.SystemName).Distinct().ToList();
        var systemIds   = await db.SdeSolarSystems.AsNoTracking()
            .Where(ss => systemNames.Contains(ss.Name))
            .ToDictionaryAsync(ss => ss.Name, ss => ss.SolarSystemId, ct);

        var costIndices = await db.IndustryCostIndices.AsNoTracking().ToListAsync(ct);
        var ciLookup    = costIndices.GroupBy(c => c.SolarSystemId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Activity, c => c.CostIndex));

        // ── Category → structure mapping ────────────────────────────────────
        // A category can be listed with no structure chosen yet — park 2 has seven such rows. The
        // null-forgiving .Value here threw "Nullable object must have a value" and took the whole
        // context load with it, so selecting a half-configured park broke the production calculator
        // and build costs outright. An unassigned category is a gap to fall back from, not an error:
        // it now resolves to no structure, exactly as an assignment pointing at a missing one does.
        var structByCategory = assignments
            .GroupBy(a => a.CategoryKey)
            .ToDictionary(g => g.Key,
                g => structures.FirstOrDefault(s => g.Any(a => a.StructureId is { } id && s.Id == id)));

        // ── Market prices ──────────────────────────────────────────────────
        var defaults       = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        var mktConfigId    = defaults?.ManufacturingConfigId;
        var mktType        = defaults?.ManufacturingPriceType ?? "Sell";
        var markupFactor   = 1.0 + (double)(defaults?.MissingPriceMarkupPct ?? 15m) / 100.0;
        var unitCosts      = new Dictionary<int, decimal>();
        if (mktConfigId.HasValue)
        {
            var prices = await db.MarketItemPrices.AsNoTracking()
                .Where(p => p.ConfigId == mktConfigId.Value).ToListAsync(ct);
            foreach (var p in prices)
                unitCosts[p.TypeId] = (decimal)(mktType switch { "Buy" => p.BuyPrice, "Sell" => p.SellPrice, _ => p.Midpoint });
        }

        // What we paid, for the items we bought: used in place of the market price above when a
        // plan asks for acquisition cost, and only for these items.
        var acquisitionCosts = await db.AcquisitionCosts.AsNoTracking()
            .Where(a => a.UnitCost > 0)
            .ToDictionaryAsync(a => a.TypeId, a => (decimal)a.UnitCost, ct);

        // Per-run BPC contract prices grouped by blueprint type → [(ME, per-run price)]. A BPC-only
        // item consumes one run of a purchased BPC; value it per run at the item's ME.
        var bpcRows = await db.ContractBpcPrices.AsNoTracking().ToListAsync(ct);
        var contractRule = await ContractPricing.RuleAsync(db, ct);

        var bpcPerRun = bpcRows
            .Select(c => new { c.TypeId, c.Me, Price = ContractPricing.EffectivePerRun(c, contractRule) })
            .Where(x => x.Price is > 0m)
            .GroupBy(x => x.TypeId)
            .ToDictionary(g => g.Key, g => g.Select(x => (Me: x.Me, PerRun: x.Price!.Value)).ToList());

        // Stale only when EVERY priced ME on record is stale. One researched copy still on contract
        // is a live price for the blueprint, and BpcPerRunAt will fall back to it across ME levels.
        // An ME the contract minimum refuses has no price at all, so it neither makes the
        // blueprint stale nor keeps it fresh.
        var staleBpc = bpcRows
            .GroupBy(c => c.TypeId)
            .Where(g => g.Where(c => ContractPricing.EffectivePerRun(c, contractRule) is not null).ToList()
                         is { Count: > 0 } priced && priced.All(c => ContractPricing.IsStale(c, contractRule)))
            .ToDictionary(g => g.Key, g => g.Max(c => c.LastSeenAt));

        // Items the build-cost calc found cheaper to BUY than build — buy them here too (raw material,
        // no job) so the two calcs agree.
        var boughtSet = (await db.BuildCosts.AsNoTracking().Where(b => b.Bought)
            .Select(b => b.TypeId).ToListAsync(ct)).ToHashSet();

        // User price overrides. Market → the item's price (PriceOf); contract → the per-run BPC
        // price; build → pin the item as a fixed-value leaf (not expanded) at the given cost, unless
        // it was cheaper to buy (already in boughtSet, priced at market). These mirror the overlays
        // BuildCostService applies so both calculators agree.
        // Applied per queue rather than here: which overrides bite depends on what was requested
        // (a requested final product's build-cost pin is skipped), so this is done in Calculate.
        var overrides   = await db.PriceOverrides.AsNoTracking().ToDictionaryAsync(o => o.TypeId, ct);

        // ── Adjusted prices (for EIV / job cost) ──────────────────────────
        var adjPrices = await db.EsiAdjustedPrices.AsNoTracking()
            .ToDictionaryAsync(p => p.TypeId, p => p.AdjustedPrice, ct);

        // ── Pre-computed build costs (used for leftover valuation and missing-price fallback) ─
        var buildCostLookup = await db.BuildCosts.AsNoTracking()
            .ToDictionaryAsync(b => b.TypeId, b => b.TotalCost, ct);

        return new ProductionContext
        {
            ParkId             = parkId,
            BpProducts         = bpProducts,
            BpTypeIds          = bpTypeIds,
            BlueprintByProduct = blueprintByProduct,
            MaterialsByBp      = materialsByBp,
            MarketBlueprints   = marketBlueprints,
            InventedFromMarket = inventedFromMarket,
            TypeNames          = typeNames,
            TypeVolumes        = typeVolumes,
            TypeGroupMap       = typeGroupMap,
            GroupCatMap        = groupCatMap,
            T2TypeIds          = t2TypeIds,
            TitanKeepstarIds   = titanKeepstarIds,
            Structures         = structures,
            Rigs               = rigs,
            Assignments        = assignments,
            ItemOverrides      = itemOverrides,
            StructByCategory   = structByCategory,
            DefaultStructure   = defaultStruct,
            MfgRigBonusAttr    = mfgRigBonusAttr,
            RxnRigBonusAttr    = rxnRigBonusAttr,
            RigLowsecMultAttr  = rigLowsecMultAttr,
            RigNullsecMultAttr = rigNullsecMultAttr,
            RigCategoryKeys    = rigCategoryKeys,
            SystemIds          = systemIds,
            CiLookup           = ciLookup,
            MarkupFactor       = markupFactor,
            UnitCosts          = unitCosts,
            AcquisitionCosts   = acquisitionCosts,
            BpcPerRun          = bpcPerRun,
            HaulIskPerM3       = haulRate,
            HaulVolumes        = haulVolumes,
            StaleBpcTypes      = staleBpc,
            BoughtSet          = boughtSet,
            Overrides          = overrides,
            AdjPrices          = adjPrices,
            BuildCostLookup    = buildCostLookup,
            InventionRecipes   = inventionRecipes,
            RelicSources       = relicSources,
            Decryptors         = decryptors,
            ShipDecryptor      = decryptorPrefs.GetValueOrDefault(Worklist.WorklistSettings.ShipDecryptorKey)
                                 ?? Worklist.WorklistSettings.DefaultShipDecryptor,
            OtherDecryptor     = decryptorPrefs.GetValueOrDefault(Worklist.WorklistSettings.OtherDecryptorKey) ?? "",
            LabRigCost         = labRigCost,
            HullCost           = hullCost,
        };
    }

    /// <summary>Loads a context and calculates in one go — the everyday entry point.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068", Justification = "The token comes before optional parameters added after it; callers pass it by position, so moving it would change every call.")]
    public async Task<ProductionPlan> CalculateAsync(
        List<ProductionQueueEntry> requests,
        int parkId,
        bool includeBpcCost = false,
        CancellationToken ct = default,
        bool bpcFollowsToggle = false,
        bool inventionCost = false,
        bool acquisitionCost = false)
        => Calculate(requests, await LoadContextAsync(parkId, ct), includeBpcCost,
                     bpcFollowsToggle: bpcFollowsToggle, inventionCost: inventionCost,
                     acquisitionCost: acquisitionCost);

    /// <summary>
    /// Plans a queue against an already-loaded context. Pure computation — no database access —
    /// so a caller with many items to cost pays the loading cost once.
    /// </summary>
    /// <param name="meOverrides">
    /// Material efficiency to use for particular products, whatever their place in the tree.
    ///
    /// <para>Without this only the item asked for carries a real ME and everything beneath it is
    /// costed at the shared default. That is fine for a quote and wrong for a purchase: planning
    /// an Avatar assumed an ME10 Enhanced Neurolink Protection Cell and asked for 17 Nano
    /// Regulation Gates, where the ME8 original actually on hand needs 18. Buying 17 leaves the
    /// job unable to start.</para>
    ///
    /// <para>Null leaves the existing behaviour untouched, which is what the Production
    /// Calculator wants — it is answering what a build would cost in general, not what this
    /// player's specific prints demand.</para>
    /// </param>
    /// <param name="inventionCost">
    /// An invented blueprint's copy costs what inventing it costs (see <see cref="ScienceCost.Invention"/>),
    /// as a BPC-only item's copy costs its contract price.
    ///
    /// <para>⚠️ Asked for, not assumed: the build costs and the Production Calculator's screen
    /// want what a T2 item costs, copy included. The Worklist plans the copy separately — the
    /// invention generator raises it — and a copy line in its job materials would read as a print
    /// to go and buy.</para>
    /// </param>
    /// <param name="acquisitionCost">
    /// Price what we buy at what our own purchases paid (<see cref="ProductionContext.AcquisitionCosts"/>)
    /// rather than at the market. Items we have not bought in the period keep the market price, and
    /// a price pinned in the overrides still wins over both.
    /// </param>
    /// <param name="choices">What the plan decides item by item (see <see cref="PlanChoices"/>); null follows the settings throughout.</param>
    /// <param name="asParts">
    /// The items asked for are costed as the components of another plan they are: a blueprint copy only where one is needed, not the
    /// final product's that <paramref name="includeBpcCost"/> adds.
    /// </param>
    public ProductionPlan Calculate(
        List<ProductionQueueEntry> requests,
        ProductionContext ctx,
        bool includeBpcCost = false,
        IReadOnlyDictionary<int, int>? meOverrides = null,
        bool bpcFollowsToggle = false,
        bool inventionCost = false,
        bool acquisitionCost = false,
        PlanChoices? choices = null,
        bool asParts = false)
    {
        // Bound back to the names the body below already uses, so the planning logic is the same
        // code it was when it and the loading lived in one method.
        var bpProducts         = ctx.BpProducts;
        var bpTypeIds          = ctx.BpTypeIds;
        var blueprintByProduct = ctx.BlueprintByProduct;
        var materialsByBp      = ctx.MaterialsByBp;
        var marketBlueprints   = ctx.MarketBlueprints;
        var inventedFromMarket = ctx.InventedFromMarket;
        var typeNames          = ctx.TypeNames;
        var typeGroupMap       = ctx.TypeGroupMap;
        var groupCatMap        = ctx.GroupCatMap;
        var t2TypeIds          = ctx.T2TypeIds;
        var titanKeepstarIds   = ctx.TitanKeepstarIds;
        var structures         = ctx.Structures;
        var rigs               = ctx.Rigs;
        var assignments        = ctx.Assignments;
        var itemOverrides      = ctx.ItemOverrides;
        var structByCategory   = ctx.StructByCategory;
        var mfgRigBonusAttr    = ctx.MfgRigBonusAttr;
        var rxnRigBonusAttr    = ctx.RxnRigBonusAttr;
        var rigLowsecMultAttr  = ctx.RigLowsecMultAttr;
        var rigNullsecMultAttr = ctx.RigNullsecMultAttr;
        var rigCategoryKeys    = ctx.RigCategoryKeys;
        var systemIds          = ctx.SystemIds;
        var ciLookup           = ctx.CiLookup;
        var markupFactor       = ctx.MarkupFactor;
        var boughtSet          = ctx.BoughtSet;
        var overrides          = ctx.Overrides;
        var adjPrices          = ctx.AdjPrices;
        var buildCostLookup    = ctx.BuildCostLookup;

        bool BlueprintIsBpoSourced(int bpTypeId) =>
            marketBlueprints.Contains(bpTypeId) || inventedFromMarket.Contains(bpTypeId);

        double SecMult(IndyStructure s, int rigTypeId) => s.SecurityClass switch
        {
            "lowsec"   => rigLowsecMultAttr.TryGetValue(rigTypeId, out var lm) ? lm : 1.9,
            "nullsec"  => rigNullsecMultAttr.TryGetValue(rigTypeId, out var nm) ? nm : 2.1,
            "wormhole" => rigNullsecMultAttr.TryGetValue(rigTypeId, out var wm) ? wm : 2.1,
            _          => 1.0,
        };

        double RigBonus(IndyStructure? s, string itemCategoryKey, Dictionary<int, double> bonusAttr)
        {
            if (s is null) return 0;
            return rigs.Where(r =>
                {
                    if (r.StructureId != s.Id || r.RigTypeId == 0) return false;

                    // ⚠️ Empty, not null, for a rig this does not classify. RigApplies takes a
                    // non-nullable string and reads an empty key as "bonuses nothing", which is
                    // the right answer; the bare GetValueOrDefault handed it a null.
                    //
                    // Wildcards live with the rules: the generic reactor rig covers every
                    // reaction, and the XL rigs cover whole families the same way.
                    var rigCat = rigCategoryKeys.GetValueOrDefault(r.RigTypeId, "");
                    return IndyRigMatching.RigApplies(rigCat, itemCategoryKey);
                })
                .Sum(r => bonusAttr.TryGetValue(r.RigTypeId, out var b) ? b * SecMult(s, r.RigTypeId) : 0.0);
        }

        double GetCostIndex(IndyStructure? s, string activity)
        {
            if (s is null) return 0;
            if (!systemIds.TryGetValue(s.SystemName, out var sysId)) return 0;
            return ciLookup.TryGetValue(sysId, out var ci) && ci.TryGetValue(activity, out var idx) ? idx : 0;
        }

        // What this plan changes, kept apart and read before the context, which is shared with every
        // other plan calculated from it and so is never written.
        //
        // ⚠️ Not copies of the context's tables. Copying the whole market price table and every
        // contract price list for each plan was most of what a plan cost in memory, and the Worklist
        // plans each of its items one at a time, several generators at once: at startup that was
        // gigabytes a second, with the UI frozen in garbage collection for minutes.
        var unitCostChanges = new Dictionary<int, decimal>();
        var bpcPerRunChanges = new Dictionary<int, List<(int Me, decimal PerRun)>>();

        // What an input costs us: what we paid when the plan asks for acquisition cost and we
        // bought some in the period, else its market price. Overrides come first either way.
        bool UnitCost(int typeId, out decimal cost) =>
            unitCostChanges.TryGetValue(typeId, out cost)
            || (acquisitionCost && ctx.AcquisitionCosts.TryGetValue(typeId, out cost))
            || ctx.UnitCosts.TryGetValue(typeId, out cost);

        decimal BpcPerRunAt(int bpTypeId, int me)
        {
            if (!bpcPerRunChanges.TryGetValue(bpTypeId, out var opts) && !ctx.BpcPerRun.TryGetValue(bpTypeId, out opts)
                || opts.Count == 0) return 0m;
            foreach (var (m, p) in opts) if (m == me) return p;   // exact ME, else the cheapest available
            return opts.Min(o => o.PerRun);
        }

        // User price overrides. Market → the item's price (PriceOf); contract → the per-run BPC
        // price; build → pin the item as a fixed-value leaf (not expanded) at the given cost, unless
        // it was cheaper to buy (already in boughtSet, priced at market). These mirror the overlays
        // BuildCostService applies so both calculators agree.
        var requestedIds = requests.Select(r => r.TypeId).ToHashSet();
        var pinnedBuild  = new HashSet<int>();
        foreach (var o in overrides.Values)
        {
            if (o.MarketValue.HasValue)   unitCostChanges[o.TypeId] = o.MarketValue.Value;
            if (o.ContractValue.HasValue) bpcPerRunChanges[o.TypeId] = [(0, o.ContractValue.Value)];
            // Pin a sub-component's build cost as a fixed-value leaf. Skip requested final products —
            // their build cost is computed from the tree, and unitCosts drives their market value read.
            // Nor one the plan itself decides: it is built for real, or bought at what it costs to buy.
            if (o.BuildCost.HasValue && !boughtSet.Contains(o.TypeId) && !requestedIds.Contains(o.TypeId)
                && choices?.Build.ContainsKey(o.TypeId) != true)
            {
                unitCostChanges[o.TypeId] = o.BuildCost.Value;   // PriceOf → pinned build cost (a consumed leaf)
                pinnedBuild.Add(o.TypeId);
            }
        }

        // Bought rather than built: the plan's own choice, else the build costs' or a pinned cost.
        bool Buys(int typeId) =>
            choices is not null && choices.Build.TryGetValue(typeId, out var build) ? !build
            : boughtSet.Contains(typeId) || pinnedBuild.Contains(typeId);

        // Returns the market price for a type, falling back to build cost × markup when no
        // market order exists for it. Returns 0 only when both market and build cost are absent.
        decimal PriceOf(int typeId)
        {
            if (UnitCost(typeId, out var p) && p > 0) return p;
            if (buildCostLookup.TryGetValue(typeId, out var bc) && bc > 0)
                return bc * (decimal)markupFactor;
            return 0m;
        }

        // What a bought input costs at the build site: its price, and hauling where a rate is set.
        // ⚠️ A pinned build cost is the user's figure for the item, hauling and all, so it stays.
        // So does what the plan itself says: a price typed in is what was paid, and a locked one was this one.
        decimal InputPriceOf(int typeId) => choices?.InputPrice(typeId) ?? TodaysPriceOf(typeId);
        decimal TodaysPriceOf(int typeId) => pinnedBuild.Contains(typeId) ? PriceOf(typeId) : ctx.Delivered(typeId, PriceOf(typeId));

        // What a finished product fetches: always the market's figure. ⚠️ Not PriceOf, which with
        // acquisition cost on would value a product we happen to have bought at what we paid.
        decimal MarketPriceOf(int typeId)
        {
            if (choices?.Locked is { } locked && locked.TryGetValue(typeId, out var was) && was.Out > 0) return was.Out;
            if ((unitCostChanges.TryGetValue(typeId, out var p) || ctx.UnitCosts.TryGetValue(typeId, out p)) && p > 0)
                return p;
            if (buildCostLookup.TryGetValue(typeId, out var bc) && bc > 0)
                return bc * (decimal)markupFactor;
            return 0m;
        }

        // What a run of an invented copy costs, once per blueprint per plan. Null when the copy is
        // not priced by invention: not invented, or pinned by a contract price override, which is
        // the user saying what the copy costs — BpcPerRunAt then reads the override.
        var inventedCopies = new Dictionary<int, InventedCopyCost?>();
        InventedCopyCost? InventedCopy(int bpTypeId)
        {
            if (overrides.TryGetValue(bpTypeId, out var o) && o.ContractValue.HasValue) return null;
            if (!inventedCopies.TryGetValue(bpTypeId, out var c))
                inventedCopies[bpTypeId] = c = ScienceCost.Invention(ctx, bpTypeId, InputPriceOf, ChosenDecryptor(ctx, bpTypeId, choices));
            return c;
        }

        // ── Helper: ItemCategoryKey ─────────────────────────────────────────
        string ItemCategoryKey(int typeId, bool isReaction)
        {
            if (!typeGroupMap.TryGetValue(typeId, out var tg)) return "";

            if (isReaction)
            {
                // Reaction category is determined by the product's SDE group.
                // "biochemical_reactions" is reserved as the rig wildcard key — not used here.
                return tg.GroupId switch
                {
                    712             => "react_bio_gas",         // Biochemical Material (gas reactions)
                    428             => "react_biochemical",     // Intermediate Materials (moon processing)
                    // 4932 Unrefined Mineral — the eight Unrefined Tritanium/Pyerite/… products,
                    // reaction-produced and bonused by the composite rig. See IndyRigMatching.
                    429 or 974 or 4096 or 4932 => "react_composite",   // Composite / Hybrid Polymers / Molecular-Forged
                    _               => "",
                };
            }

            if (!groupCatMap.TryGetValue(tg.GroupId, out var gc)) return "";
            return (gc.CategoryId, gc.Name) switch
            {
                // ── Category 6: Ships ────────────────────────────────────────────────
                (6, "Frigate" or "Destroyer" or "Shuttle" or "Corvette" or "Rookie Ship"
                   or "Hauler" or "Mining Barge")                                           => "small_ships",
                // "Special Edition Yachts" — Victorieux, the Opux pair, the YC128 buses. All
                // cruiser-hulled at 115,000 m³. See IndyRigMatching.
                (6, "Cruiser" or "Battlecruiser" or "Combat Battlecruiser"
                   or "Attack Battlecruiser" or "Special Edition Yachts")                   => "medium_ships",
                // ⚠️ Freighters and industrial command ships are LARGE here, and jump freighters are
                // ADVANCED large. They are capital-sized to fly and capital-priced to buy, which is
                // why they were filed under capitals, but manufacturing does not care and the rigs
                // say so in CCP's own words:
                //   Basic Large Ship     "battleships, freighters and industrial command ships"
                //   Advanced Large Ship  "Tech 2 battleships and jump freighters"
                //   Capital Ship         "capital ships"
                // Filed as capitals, a freighter job in a large-ship yard read as unrigged and was
                // costed without the bonus it was actually getting.
                (6, "Battleship" or "Freighter" or "Industrial Command Ship")               => "large_ships",
                // T2 frigates/destroyers; SDE group is "Interdictor" not "Interdiction Destroyer"
                (6, "Interceptor" or "Assault Frigate" or "Covert Ops"
                   or "Electronic Attack Ship" or "Interdictor" or "Tactical Destroyer"
                   or "Logistics Frigate" or "Expedition Frigate"
                   or "Stealth Bomber" or "Command Destroyer" or "Exhumer")                 => "adv_small_ships",
                // T2 cruisers; SDE groups are "Force Recon Ship" / "Combat Recon Ship" not "Recon Ship"
                (6, "Heavy Assault Cruiser" or "Force Recon Ship" or "Combat Recon Ship"
                   or "Heavy Interdiction Cruiser" or "Logistics" or "Command Ship"
                   or "Strategic Cruiser" or "Blockade Runner" or "Deep Space Transport"
                   or "Flag Cruiser" or "Expedition Command Ship")                          => "adv_medium_ships",
                (6, "Marauder" or "Black Ops" or "Jump Freighter")                          => "adv_large_ships",
                // Command Carrier (Ymir etc.) and Lancer Dreadnought are capital-class ships
                (6, "Dreadnought" or "Carrier" or "Force Auxiliary" or "Capital Industrial Ship"
                   or "Supercarrier" or "Titan" or "Command Carrier" or "Lancer Dreadnought")                        => "capital_ships",
                // ── Other categories ────────────────────────────────────────────────
                (7, _)          => "modules_equipment",

                // ⚠️ A structure RIG takes the structure rig, not the equipment one, and this
                // is the material side of it. Every rig group in category 66 is named
                // "... Rig <size> - ..."; no module, weapon or service-module group contains
                // " Rig ". See IndyRigMatching.ItemCategoryKey for the measurement.
                //
                // ⚠️ THIS MAPPING EXISTS THREE TIMES — here, in ProductionCalculatorService
                // and in IndyRigMatching — and they have to agree. Fixing one and not the
                // others is how a structure rig came to be costed against an equipment rig it
                // could never match.
                (66, var n) when n.Contains(" Rig ")                                    => "structure_ammo",

                // The rest of category 66: service modules, weapons, fitting modules.
                (66, _)         => "modules_equipment",
                // T3 subsystems — Loki/Tengu/Legion/Proteus. Previously unmapped, so every
                // subsystem threw "cannot be assigned to a structure" and lost its chain cost.
                (32, _)         => "modules_equipment",
                // Implants and boosters (20), starbase structures and POS modules (23),
                // and sovereignty / infrastructure hub upgrades (39). Each category holds
                // nothing but its own kind, so matching the whole category is safe.
                (20, _)         => "modules_equipment",
                (23, _)         => "modules_equipment",
                (39, _)         => "modules_equipment",
                // Special Edition Assets — the Deactivated Station Key Pass is the only
                // manufacturable member of the category. See IndyRigMatching.
                (63, _)         => "modules_equipment",
                // Sovereignty Structures (40) and Orbitals (46) take the structure rig. Five
                // manufacturable members between them, all structures. See IndyRigMatching.
                (40, _)         => "structure_ammo",
                (46, _)         => "structure_ammo",
                // Category 2 (Celestial) is a junk drawer — planets, suns, wrecks, 1,697
                // non-interactable objects. Only its container groups are manufacturable.
                (2, var celestial) when celestial.Contains("Container") => "modules_equipment",
                // Mutaplasmids. Matched by group, not category — category 17 also holds
                // fuel blocks and capital components, which have their own rigs below.
                (17, "Mutaplasmids")                                    => "modules_equipment",
                // Abyssal, jump and warp matrix filaments. The other filament groups in
                // category 17 have no manufacturable members, so this cannot reach them.
                (17, var fil) when fil.Contains("Filament")             => "modules_equipment",
                // Individually classified — these sit in category 17's junk-drawer groups,
                // so the type id is the only thing precise enough to match on.
                // 76203 Stellar Transmuter Datacore, 76204 Transport Relay Datacore,
                // 29226 Basic Robotics, 3585 Mangled Sansha Data Analyzer,
                // 29202 Modified Augumene Antidote.
                _ when typeId is 76203 or 76204 or 29226 or 76375       => "structure_ammo",
                _ when typeId == 3585                                   => "modules_equipment",
                _ when typeId == 29202                                  => "ammo_charges",
                // 88172-88177 Narrow/Mid/Wideband Emission Amplifiers and Limiters —
                // a contiguous block holding exactly those six and nothing else.
                _ when typeId is >= 88172 and <= 88177                  => "adv_components",
                (8, _)          => "ammo_charges",
                (18 or 87, _)   => "drones_fighters",
                _ when tg.GroupId == 1136                                 => "structure_ammo",   // Fuel Blocks
                // Capital Construction Components (group 873) are category 17, not 4 —
                // the old guard matched nothing, so capital parts were assigned to the
                // advanced-component structure. "Advanced" is excluded because group 913
                // is genuinely bonused by the advanced rig. See IndyRigMatching.
                _ when gc.Name.Contains("Capital") && gc.Name.Contains("Component")
                                                   && !gc.Name.Contains("Advanced")
                                                                          => "capital_components",
                // Group 536 "Structure Components" ahead of the generic match, which claims it
                // on the group name alone. See IndyRigMatching.
                _ when tg.GroupId == 536                                   => "structure_ammo",
                _ when gc.Name.Contains("Component")                       => "adv_components",
                // Personal deployables take the equipment rig, Upwell structures the structure
                // one. See IndyRigMatching.
                _ when gc.CategoryId == 22                                => "modules_equipment",
                _ when gc.CategoryId == 65                                => "structure_ammo",
                // R.A.M. items and Data Interfaces are manufactured at standard facilities
                _ when gc.CategoryId == 17 && gc.Name is "Tool" or "Data Interfaces" => "modules_equipment",
                _ => ""
            };
        }

        // Item-level overrides take precedence over category assignments; anything neither
        // covers falls through to the park's catch-all facility.
        //
        // The fallback is what keeps the calculation alive. A job here gets the structure's
        // role bonus, tax and system cost index but no rig bonus — RigBonus resolves the
        // item's own category against the rigs actually fitted, so an unclassified item
        // (empty key) matches nothing and scores zero. That is the intended reading of
        // "a facility not rigged for it", not a special case.
        //
        // Still null when the park nominates no catch-all, which plans with no structure
        // and no bonuses. Either way the caller records a warning rather than aborting.
        //
        // ⚠️ A category LISTED with no structure chosen falls through too. Every park lists all
        // its categories, and an unassigned one maps to null — which TryGetValue finds, so it was
        // returned as the answer and the catch-all never reached: every job in an unassigned
        // category planned with no structure, no cost index, no facility tax and no role bonus.
        IndyStructure? StructureFor(string catKey, int typeId)
        {
            if (itemOverrides.TryGetValue(typeId, out var overrideStruct) && overrideStruct is not null)
                return overrideStruct;
            if (!string.IsNullOrEmpty(catKey) && structByCategory.TryGetValue(catKey, out var s) && s is not null)
                return s;
            return ctx.DefaultStructure;
        }

        // ── Expansion state ────────────────────────────────────────────────
        var jobPool       = new Dictionary<int, PlanJob>();
        var rawPool       = new Dictionary<int, long>();
        var finalMeLevels = requests.ToDictionary(r => r.TypeId, r => r.MeLevel);

        // Tracks items whose category could not be determined or is not assigned in this park.
        // Keyed by the sentence with its English name, which sorts and de-duplicates them as the
        // sentences themselves always were.
        var unmappedItems = new SortedDictionary<string, PlanItemNote>();

        // Blueprint copies the plan could not price, or could only price from an ended contract.
        // Sorted and de-duplicated the same way, since one BPC can be reached many times.
        var bpcPriceNotes = new SortedDictionary<string, PlanItemNote>();

        // BPC-only items whose copy was left out at the user's word (bpcFollowsToggle).
        var skippedBpcs = new SortedDictionary<string, PlanItemNote>();

        static void Note(SortedDictionary<string, PlanItemNote> notes, PlanItemNote note) =>
            notes.TryAdd(note.Text, note);

        // Items currently being expanded — the ancestor chain, not a visited set. See the guard
        // inside ExpandItem for why the distinction matters.
        var expanding = new HashSet<int>();

        // Copy runs wanted of each invented blueprint, made by invention jobs once the tree is
        // expanded (see the invention pass below). Keyed by the invented blueprint.
        var inventionDemand = new Dictionary<int, long>();

        // A job's copy runs: invented ones go to the invention pass, bought ones to the raw
        // materials, where they are priced per run.
        void ConsumeCopy(int bpTypeId, long runs)
        {
            if (inventionDemand.TryGetValue(bpTypeId, out var wanted)) inventionDemand[bpTypeId] = wanted + runs;
            else ExpandItem(bpTypeId, runs, false);
        }

        // ⚠️ qty is long. A Palatine Keepstar's Tritanium alone runs past two billion, and an
        // int parameter here silently truncated the whole subtree below it.
        void ExpandItem(int typeId, long qty, bool isFinal)
        {
            // Cheaper to buy than build (per the build-cost calc), or pinned to a fixed build cost by
            // a price override → treat as a raw material with no job. The final product is always
            // built. Keeps this calc consistent with build costs.
            if (!isFinal && Buys(typeId))
            {
                rawPool[typeId] = rawPool.GetValueOrDefault(typeId, 0) + qty;
                return;
            }

            if (!blueprintByProduct.TryGetValue(typeId, out var bpProd))
            {
                rawPool[typeId] = rawPool.GetValueOrDefault(typeId, 0) + qty;
                return;
            }

            // An item already being expanded further up this branch cannot be expanded again —
            // it is bought, not built, and building it is what the caller is already doing.
            //
            // Fifty-one products in the SDE list themselves as a material of their own blueprint:
            // the legacy POS modules, Silos, Assembly Arrays, the Sovereignty Blockade Unit. With
            // no guard, expanding one recursed until the stack ran out, which took down the whole
            // application on a build-cost recalculation rather than failing the one item. Nothing
            // caught it, because a StackOverflowException cannot be caught.
            //
            // Tracked as a path rather than a visited-set: an item legitimately appears many times
            // across a tree, and marking it done on first sight would silently drop demand from
            // every later branch. Only being its own ancestor is the error.
            if (!expanding.Add(typeId))
            {
                rawPool[typeId] = rawPool.GetValueOrDefault(typeId, 0) + qty;
                return;
            }

            try
            {

            var    activity   = bpProd.Activity;
            bool   isReaction = activity == RxnActivity;
            string catKey     = ItemCategoryKey(typeId, isReaction);

            // Report items no assignment covers. They are still planned — against the park's
            // catch-all facility, with no rig bonus — so this surfaces a gap in the rules or
            // the park setup without costing the user the rest of the plan.
            // Item-level overrides satisfy the requirement regardless of category status.
            if (!itemOverrides.ContainsKey(typeId))
            {
                // Where the item was planned instead is part of each sentence, so each case is
                // a whole sentence of its own.
                var fb = ctx.DefaultStructure;

                if (string.IsNullOrEmpty(catKey))
                {
                    var name = typeNames.GetValueOrDefault(typeId, string.Format(IndustryText.TypeIdNumbered, typeId));
                    Note(unmappedItems, fb is not null
                        ? new PlanItemNote(IndustryText.WarnUnrecognizedPlannedIn, typeId, name, fb.DisplayName)
                        : new PlanItemNote(IndustryText.WarnUnrecognizedUnplanned, typeId, name));
                }
                else if (!structByCategory.ContainsKey(catKey))
                {
                    var name = typeNames.GetValueOrDefault(typeId, string.Format(IndustryText.TypeIdNumbered, typeId));
                    Note(unmappedItems, fb is not null
                        ? new PlanItemNote(IndustryText.WarnUnassignedPlannedIn, typeId, name, catKey, fb.DisplayName)
                        : new PlanItemNote(IndustryText.WarnUnassignedUnplanned, typeId, name, catKey));
                }
            }

            // Final products use the user-chosen ME (defaulted per the same rule when added to the
            // queue). Sub-components follow the shared default-ME rule (ME10 / T2 ME3 / BPC-only ME0 /
            // titan, Keepstar & Fortizar ME9 / reactions ME0) so this matches the stored build cost.
            // An override wins at any depth — it is a statement about a print actually on hand.
            // Reactions are excluded because a formula cannot be researched, so any ME on one is
            // noise rather than a bonus.
            int    meLevel    = (!isReaction && meOverrides is not null
                                 && meOverrides.TryGetValue(typeId, out var ov))
                                ? ov
                                : (isFinal && !isReaction && finalMeLevels.TryGetValue(typeId, out var ml))
                                ? ml
                                // A blueprint invented with a decryptor the plan chose comes out at that one's ME.
                                : !isReaction && ChosenDecryptor(ctx, bpProd.TypeId, choices) is { } decryptor
                                ? InventionService.BaseInventedMe + decryptor.MeModifier
                                : IndustryMe.DefaultMe(isReaction, !isReaction && !BlueprintIsBpoSourced(bpProd.TypeId),
                                      t2TypeIds.Contains(typeId), titanKeepstarIds.Contains(typeId));
            var    structure  = StructureFor(catKey, typeId);
            bool   isEngCx    = structure is not null && EngComplexKeys.Contains(structure.StructureTypeKey);
            double bpMeFactor = (100.0 - meLevel) / 100.0;
            double rigBonus   = isReaction ? RigBonus(structure, catKey, rxnRigBonusAttr)
                                           : RigBonus(structure, catKey, mfgRigBonusAttr);
            double matRoleBonus = (!isReaction && isEngCx) ? UpwellMatBonus : 0.0;
            double meFactor   = bpMeFactor * (1.0 - rigBonus) * (1.0 - matRoleBonus);

            var bpMats = materialsByBp.TryGetValue(bpProd.TypeId, out var m) ? m : [];

            if (jobPool.TryGetValue(typeId, out var existing))
            {
                long oldRuns  = existing.Runs;
                existing.QuantityNeeded += qty;
                long newRuns  = (long)Math.Ceiling((double)existing.QuantityNeeded / bpProd.Quantity);
                long extraRuns = newRuns - oldRuns;
                existing.Runs = newRuns;
                if (extraRuns > 0)
                {
                    foreach (var mat in bpMats)
                    {
                        // Recompute the whole-job total at the new run count and expand only the
                        // delta — rounding at the job level, not per run (see JobMaterialTotal).
                        long newTotal   = JobMaterialTotal(mat.Quantity, meFactor, newRuns);
                        var existingMat = existing.Materials.FirstOrDefault(m => m.MaterialTypeId == mat.MaterialTypeId);
                        long oldTotal   = existingMat?.TotalQty ?? JobMaterialTotal(mat.Quantity, meFactor, oldRuns);
                        long delta      = newTotal - oldTotal;
                        if (existingMat is not null)
                        {
                            existingMat.TotalQty = newTotal;
                            existingMat.FormulaDisplay =
                                string.Format(IndustryText.FormulaRecalc, mat.Quantity, meFactor, newRuns, newTotal);
                        }
                        if (delta > 0) ExpandItem(mat.MaterialTypeId, delta, false);
                    }
                    // If this job included its blueprint copy, keep the BPC quantity in sync as it
                    // gains runs (and add the extra copies to the raw pool).
                    var bpcMat = existing.Materials.FirstOrDefault(m => m.MaterialTypeId == bpProd.TypeId);
                    if (bpcMat is not null)
                    {
                        bpcMat.TotalQty += extraRuns;
                        ConsumeCopy(bpProd.TypeId, extraRuns);
                    }
                }
            }
            else
            {
                int runs = (int)Math.Ceiling((double)qty / bpProd.Quantity);
                var job  = new PlanJob
                {
                    OutputTypeId   = typeId,
                    OutputTypeName = typeNames.GetValueOrDefault(typeId, string.Format(CommonText.TypeNumbered, typeId)),
                    IsReaction     = isReaction,
                    Kind           = isReaction ? PlanJobKind.Reaction : PlanJobKind.Manufacturing,
                    MeLevel        = meLevel,
                    BlueprintTypeId = bpProd.TypeId,
                    Structure      = structure,
                    CategoryKey    = catKey,
                    QuantityNeeded = qty,
                    QuantityPerRun = bpProd.Quantity,
                    Runs           = runs,
                    IsFinalProduct = isFinal,
                    // English, as the park stores it: the Worklist reads the plan. The Jobs tab
                    // words it through JobTreeNode.StructureDisplayName.
                    StructureName  = structure?.DisplayName ?? "",
                    SystemName     = structure?.SystemName  ?? "",
                    // Only set when the park structure has been linked to a real facility.
                    // Left null otherwise, which the availability pass reports as unknown.
                    StationId      = structure?.RealStructureId,
                    StationName    = structure?.RealStructureName ?? "",
                    // Resolved from the same name→id map the cost-index lookup uses, so the
                    // system link and the cost index always agree about which system this is.
                    SolarSystemId  = structure is not null
                                     && systemIds.TryGetValue(structure.SystemName, out var jobSysId)
                                         ? jobSysId : 0,
                    MeReductionPct = meLevel,
                    RigBonusPct    = rigBonus * 100.0,
                    RoleBonusPct   = matRoleBonus * 100.0,
                    CombinedFactor = meFactor,
                };
                foreach (var mat in bpMats)
                {
                    int    basePerRun = mat.Quantity;
                    double perRunAdj  = Math.Round(basePerRun * meFactor, 2);
                    long   totalQty   = JobMaterialTotal(basePerRun, meFactor, runs);
                    job.Materials.Add(new PlanJobMaterial
                    {
                        MaterialTypeId = mat.MaterialTypeId,
                        TypeName       = typeNames.GetValueOrDefault(mat.MaterialTypeId, string.Format(CommonText.TypeNumbered, mat.MaterialTypeId)),
                        BaseQtyPerRun  = basePerRun,
                        EffQtyPerRun   = (int)Math.Ceiling(perRunAdj),
                        TotalQty       = totalQty,
                        IsBought       = !blueprintByProduct.ContainsKey(mat.MaterialTypeId) || Buys(mat.MaterialTypeId),
                        FormulaDisplay = string.Format(IndustryText.FormulaMaterial, basePerRun, meFactor, runs, perRunAdj, totalQty),
                    });
                    ExpandItem(mat.MaterialTypeId, totalQty, false);
                }
                // A BPC-only item (no obtainable BPO) always consumes one purchased BPC per run; a
                // BPO item only does so when the user opts in (includeBpcCost). Valued PER RUN at the
                // item's ME. It's a priced job material (not expanded into the raw pool) so its cost
                // is counted once and matches the build-cost calc.
                bool bpcOnly = !isReaction && !BlueprintIsBpoSourced(bpProd.TypeId);

                // ⚠️ An invented copy is not free. "BPO-sourced" reads a T2 blueprint as having an
                // original on the market — its T1 one does — and on that reading the copy a T2 job
                // consumes was costed at nothing. It costs its invention, and pays it as a BPC-only
                // item pays its contract: always in the build costs, the checkbox's on the screen.
                bool invented     = inventionCost && !isReaction && !bpcOnly
                                 && ctx.InventionRecipes.ContainsKey(bpProd.TypeId);
                var  inventedCopy = invented ? InventedCopy(bpProd.TypeId) : null;
                bool copyCosts    = bpcOnly || invented;

                // ⚠️ AlwaysBpcTypes is a caller's instruction, not a property of the blueprint:
                // a BPO exists, but the caller knows nobody uses it. Only the background
                // build-cost pass sets it; on this screen the checkbox is the user's to tick.
                bool alwaysBpc = !isReaction && ctx.AlwaysBpcTypes.Contains(typeId);

                // ⚠️ On the Production Calculator the checkbox decides for BPC-only items too
                // (bpcFollowsToggle): ticked when such an item is queued, and the user's to untick
                // to see the build without the copies. Everywhere else — the stored build cost,
                // the worklist — a BPC-only item always pays for its copy, as it must in fact.
                bool wantsBpc = bpcFollowsToggle
                    ? alwaysBpc || (!isReaction && includeBpcCost && (copyCosts || (isFinal && !asParts)))
                    : copyCosts || alwaysBpc || (!isReaction && isFinal && includeBpcCost);
                if (copyCosts && !wantsBpc)
                {
                    var leftOut = typeNames.GetValueOrDefault(bpProd.TypeId, string.Format(CommonText.TypeNumbered, bpProd.TypeId));
                    Note(skippedBpcs, new PlanItemNote(IndustryText.BpcCostLeftOut, bpProd.TypeId, leftOut));
                }

                if (wantsBpc)
                {
                    // Overlay the BPC's PER-RUN price (at this item's ME) into the price table so both
                    // the raw-material total and the job-material line value it identically.
                    var bpcPerRunPrice = inventedCopy?.PerRun ?? choices?.InputPrice(bpProd.TypeId) ?? BpcPerRunAt(bpProd.TypeId, meLevel);
                    unitCostChanges[bpProd.TypeId] = bpcPerRunPrice;

                    // ⚠️ Zero is the right fallback — the rest of the plan is worth having,
                    // so an unpriced blueprint must not abort it — but zero for a titan BPC is
                    // most of the build missing, and the total would otherwise read as authorita-
                    // tive. Say which figure is soft rather than leaving the user to notice.
                    // An invented copy's price is worked out, not seen on a contract: no note.
                    var bpcName = typeNames.GetValueOrDefault(bpProd.TypeId, string.Format(CommonText.TypeNumbered, bpProd.TypeId));
                    if (inventedCopy is null && bpcPerRunPrice <= 0m)
                        Note(bpcPriceNotes, new PlanItemNote(IndustryText.BpcPriceNeverSeen, bpProd.TypeId, bpcName));
                    else if (inventedCopy is null && ctx.StaleBpcTypes.TryGetValue(bpProd.TypeId, out var lastSeen))
                        Note(bpcPriceNotes, lastSeen is { } ls
                            ? new PlanItemNote(IndustryText.BpcPriceStale, bpProd.TypeId, bpcName, bpcPerRunPrice, ls.UtcDateTime)
                            : new PlanItemNote(IndustryText.BpcPriceStaleUndated, bpProd.TypeId, bpcName, bpcPerRunPrice));
                    // An invented copy is made by an invention job beneath this one, which buys the
                    // datacores and the decryptor; any other copy is bought on contract.
                    if (inventedCopy is not null) inventionDemand.TryAdd(bpProd.TypeId, 0);
                    job.Materials.Add(new PlanJobMaterial
                    {
                        MaterialTypeId = bpProd.TypeId,
                        TypeName       = string.Format(IndustryText.BpcTypeName, bpcName),
                        BlueprintName  = bpcName,
                        BaseQtyPerRun  = 1,
                        EffQtyPerRun   = 1,
                        TotalQty       = runs,
                        IsBought       = inventedCopy is null,
                        FormulaDisplay = inventedCopy is { } ic
                            ? string.Format(IndustryText.FormulaInventedBpc, ic.Chance, ic.RunsPerSuccess,
                                            ic.Decryptor.IsNone ? IndustryText.CompareNoDecryptor
                                                                : SdeNames.Type(ic.Decryptor.TypeId, ic.Decryptor.Name))
                            : string.Format(IndustryText.FormulaBpc, meLevel),
                    });
                    ConsumeCopy(bpProd.TypeId, runs);
                }
                jobPool[typeId] = job;
            }
            }
            finally { expanding.Remove(typeId); }
        }

        foreach (var req in requests)
            ExpandItem(req.TypeId, req.Quantity, true);

        // ── Invention ──────────────────────────────────────────────────────
        // The copies T2 jobs consume, made where they are made: an invention job of whole
        // attempts under each T2 job, its datacores and decryptor bought, and a copy job under it
        // drawing the T1 runs off the original. The attempts are the Worklist's — enough for the
        // successes on average — and the spare runs they make on average are the job's leftover,
        // valued at a run's invention cost. So a T2 job still carries a run's cost per run, as the
        // build cost does, while the materials are what would actually be bought.
        //
        // After the expansion, not inside it, so a copy wanted by several jobs is one job.
        var copyDemand = new Dictionary<int, long>();   // T1 copy runs, by source blueprint
        PlanJob ScienceJob(PlanJobKind kind, int outputTypeId, int blueprintTypeId, string categoryKey, long needed, long runs)
        {
            var lab = ScienceCost.StructureFor(ctx, categoryKey);
            return new PlanJob
            {
                OutputTypeId    = outputTypeId,
                OutputTypeName  = typeNames.GetValueOrDefault(outputTypeId, string.Format(CommonText.TypeNumbered, outputTypeId)),
                Kind            = kind,
                BlueprintTypeId = blueprintTypeId,
                Structure       = lab,
                CategoryKey     = categoryKey,
                QuantityNeeded  = needed,
                QuantityPerRun  = 1,
                Runs            = runs,
                StructureName   = lab?.DisplayName ?? "",
                SystemName      = lab?.SystemName  ?? "",
                StationId       = lab?.RealStructureId,
                StationName     = lab?.RealStructureName ?? "",
                SolarSystemId   = lab is not null && systemIds.TryGetValue(lab.SystemName, out var labSys) ? labSys : 0,
            };
        }

        foreach (var (bpTypeId, copyRuns) in inventionDemand)
        {
            var recipe = ctx.InventionRecipes[bpTypeId];
            var cost   = InventedCopy(bpTypeId)!;
            var plan   = InventionService.Plan(recipe, cost.Decryptor, copyRuns, ScienceCost.SkillsAtFive(recipe));
            var job    = ScienceJob(PlanJobKind.Invention, bpTypeId, recipe.SourceBlueprintTypeId,
                                    InventionService.InventionCategory, copyRuns, plan.Attempts);
            job.QuantityPerRun = plan.RunsPerBpc;
            job.Invention = new PlanInvention(plan.Chance, plan.RunsPerBpc, plan.InventedMe, plan.InventedTe,
                cost.Decryptor.TypeId, cost.Decryptor.Name, plan.Attempts * plan.Chance * plan.RunsPerBpc,
                cost.PerAttempt, cost.PerRun);

            var perAttempt = recipe.Datacores.ToDictionary(d => d.TypeId, d => d.Quantity);
            foreach (var (matId, qty) in plan.Materials)
            {
                var per = perAttempt.GetValueOrDefault(matId, 1);
                job.Materials.Add(new PlanJobMaterial
                {
                    MaterialTypeId = matId,
                    TypeName       = typeNames.GetValueOrDefault(matId, string.Format(CommonText.TypeNumbered, matId)),
                    BaseQtyPerRun  = (int)per,
                    EffQtyPerRun   = per,
                    TotalQty       = qty,
                    IsBought       = true,
                    FormulaDisplay = string.Format(IndustryText.FormulaPerAttempt, per, plan.Attempts, qty),
                });
                rawPool[matId] = rawPool.GetValueOrDefault(matId, 0) + qty;
            }

            // Each attempt takes one run of a T1 copy, or for T3 the relic itself.
            var src     = recipe.SourceBlueprintTypeId;
            var srcName = typeNames.GetValueOrDefault(src, recipe.SourceBlueprintName);
            var isRelic = ctx.RelicSources.Contains(src);
            job.Materials.Add(new PlanJobMaterial
            {
                MaterialTypeId = src,
                TypeName       = isRelic ? srcName : string.Format(IndustryText.BpcTypeName, srcName),
                BlueprintName  = isRelic ? null : srcName,
                BaseQtyPerRun  = 1,
                EffQtyPerRun   = 1,
                TotalQty       = plan.Attempts,
                IsBought       = isRelic,
                FormulaDisplay = string.Format(IndustryText.FormulaPerAttempt, 1, plan.Attempts, plan.Attempts),
            });
            if (isRelic) rawPool[src] = rawPool.GetValueOrDefault(src, 0) + plan.Attempts;
            else         copyDemand[src] = copyDemand.GetValueOrDefault(src) + plan.Attempts;

            jobPool[bpTypeId] = job;
        }

        foreach (var (src, copyRuns) in copyDemand)
            jobPool[src] = ScienceJob(PlanJobKind.Copying, src, src, InventionService.CopyingCategory, copyRuns, copyRuns);

        // Reported, not thrown. An item the rig rules don't cover is a gap in the rules,
        // not a reason to refuse the other several hundred jobs in the plan — and throwing
        // is what left BuildCostService falling back to stale estimates for 446 types.
        // These jobs were planned against the park's catch-all facility with no rig bonus.
        var planWarnings = unmappedItems.Values.ToList();

        // ── Wire parent/child relationships ────────────────────────────────
        foreach (var job in jobPool.Values)
        {
            foreach (var mat in job.Materials.Where(mat2 => !mat2.IsBought))
            {
                if (jobPool.TryGetValue(mat.MaterialTypeId, out var childJob))
                {
                    if (!job.ChildTypeIds.Contains(mat.MaterialTypeId))
                        job.ChildTypeIds.Add(mat.MaterialTypeId);
                    if (!childJob.ParentTypeIds.Contains(job.OutputTypeId))
                        childJob.ParentTypeIds.Add(job.OutputTypeId);
                }
            }
        }

        // ── Calculate costs per job ────────────────────────────────────────
        foreach (var job in jobPool.Values)
        {
            // A science job pays the science fee: 2% of the manufacturing value of what is invented
            // per attempt, or of what the copied blueprint makes per copy run. The same fees, at
            // the same labs, as ScienceCost.Invention charges a copy run.
            if (job.IsScience)
            {
                var invention = job.IsInvention;
                var fee = ScienceCost.Fee(ctx, job.Structure, job.CategoryKey,
                    invention ? IndustryTimeService.InventionActivity : IndustryTimeService.CopyingActivity,
                    ScienceCost.Eiv(ctx, invention ? job.OutputTypeId : job.BlueprintTypeId) * ScienceCost.SciencePerRun * job.Runs,
                    ScienceCost.SccSurcharge);
                foreach (var mat in job.Materials) mat.UnitPrice = mat.IsBought ? InputPriceOf(mat.MaterialTypeId) : PriceOf(mat.MaterialTypeId);
                job.MaterialCost      = job.Materials.Where(m => m.IsBought).Sum(m => m.TotalQty * m.UnitPrice);
                job.JobCost           = fee.Cost;
                job.IndexWeight       = fee.Weight;
                job.JobGross          = fee.Gross;
                job.CostIndexActivity = invention ? IndustryTimeService.InventionActivity : IndustryTimeService.CopyingActivity;
                job.CostIndexSystemId = fee.SystemId;
                continue;
            }

            string jobCatKey = ItemCategoryKey(job.OutputTypeId, job.IsReaction);
            var    structure  = StructureFor(jobCatKey, job.OutputTypeId);
            bool   isUpwell  = structure is not null && UpwellKeys.Contains(structure.StructureTypeKey);
            string activity  = job.IsReaction ? "reaction" : "manufacturing";
            double costIndex = GetCostIndex(structure, activity);
            double facTax    = structure is not null ? (double)structure.FacilityTax / 100.0 : 0;
            double roleBonus = isUpwell ? UpwellRoleBonus : 1.0;

            decimal matCost = 0;
            double  eiv     = 0;
            foreach (var mat in job.Materials)
            {
                // BPCs read the per-run overlay above.
                mat.UnitPrice = mat.IsBought ? InputPriceOf(mat.MaterialTypeId) : PriceOf(mat.MaterialTypeId);
                // Only count purchased inputs; built intermediates have their own job cost
                if (mat.IsBought) matCost += mat.TotalQty * mat.UnitPrice;
                double ap = adjPrices.GetValueOrDefault(mat.MaterialTypeId, 0.0);
                eiv += mat.BaseQtyPerRun * job.Runs * ap;
            }

            decimal jobGross = Math.Round((decimal)(eiv * costIndex * roleBonus), 0);
            decimal jobTaxes = Math.Round((decimal)(eiv * (facTax + SccSurcharge)), 0);

            job.MaterialCost      = matCost;
            job.JobCost           = jobGross + jobTaxes;
            job.IndexWeight       = eiv * roleBonus;
            job.JobGross          = jobGross;
            job.CostIndexActivity = activity;
            job.CostIndexSystemId = structure is not null && systemIds.TryGetValue(structure.SystemName, out var ciSys) ? ciSys : 0;
        }

        // Where each bought item's price came from, shown beside it wherever it is used.
        PriceFrom PriceSourceOf(int typeId) =>
            choices?.PriceSource(typeId)
            ?? (acquisitionCost && !unitCostChanges.ContainsKey(typeId) && ctx.AcquisitionCosts.ContainsKey(typeId) ? PriceFrom.OwnPurchases : PriceFrom.Market);
        foreach (var mat in jobPool.Values.SelectMany(j => j.Materials).Where(m => m.IsBought))
            mat.PriceFrom = PriceSourceOf(mat.MaterialTypeId);

        // ── Build raw materials list ────────────────────────────────────────
        // A blueprint bought here is a copy, by the run: see PrintLabel.
        var printIds = ctx.BpTypeIds.ToHashSet();
        var rawMaterials = rawPool
            .Select(kvp => new PlanRawMaterial
            {
                TypeId    = kvp.Key,
                Print     = printIds.Contains(kvp.Key) ? PrintKind.Copy : PrintKind.None,
                TypeName  = typeNames.GetValueOrDefault(kvp.Key, string.Format(CommonText.TypeNumbered, kvp.Key)),
                Quantity  = kvp.Value,
                UnitPrice = InputPriceOf(kvp.Key),
                TotalCost = kvp.Value * InputPriceOf(kvp.Key),
                PriceFrom = PriceSourceOf(kvp.Key),
            })
            .OrderByDescending(r => r.TotalCost)
            .ToList();

        // ── Build intermediates list ────────────────────────────────────────
        // Valued at build cost, the market price only for an item with none: more accurate for
        // what a component is worth to the builder than what it fetches.
        // A copy job is not one: it makes runs on a licence, used up as they are made, and the
        // original's price would read as their value.
        var intermediates = jobPool.Values
            .Where(j => !j.IsFinalProduct && !j.IsCopying)
            .Select(j =>
            {
                decimal buildVal = choices?.Locked is { } locked && locked.TryGetValue(j.OutputTypeId, out var was) && was.Left > 0 ? was.Left
                                   : buildCostLookup.TryGetValue(j.OutputTypeId, out var bc) ? bc
                                   : PriceOf(j.OutputTypeId);
                return new PlanIntermediate
                {
                    TypeId           = j.OutputTypeId,
                    Print            = j.IsInvention ? PrintKind.Copy : PrintKind.None,
                    TypeName         = j.OutputTypeName,
                    QuantityNeeded   = j.QuantityNeeded,
                    QuantityProduced = j.QuantityProduced,
                    Leftover         = j.Leftover,
                    BuildUnitValue   = buildVal,
                    // An invention job's spare runs at their mean, not rounded down: see PlanJob.QuantityProduced.
                    LeftoverValue    = j.IsInvention ? (decimal)j.LeftoverMean * buildVal : j.Leftover * buildVal,
                };
            })
            .OrderBy(i => i.TypeName)
            .ToList();

        // ── Build final products summary ────────────────────────────────────
        // Each product is charged its share of every job beneath it: raw-material costs
        // (IsBought=true) and job costs. Summing job.MaterialCost directly would double-count
        // intermediates that have market prices but are also produced.
        var leftoverValueByType = intermediates
            .Where(i => i.LeftoverValue > 0)
            .ToDictionary(i => i.TypeId, i => i.LeftoverValue);

        // ⚠️ Shared, not whole. A component two products both use is one job, and each product
        // was charged all of it: a Phoenix Navy Issue queued beside three Rorquals carried every
        // capital component they share, and read 7.6B and -79% where on its own it costs 3.1B.
        // A job is now split between the products by how much of its output each one draws,
        // following the demand down the tree; the shares of every job add up to one, so the
        // products' costs add up to the plan's. A product queued alone draws the whole of every
        // job beneath it, and its figures are what they always were.
        var demand = requests.GroupBy(r => r.TypeId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
        var shares = new Dictionary<int, Dictionary<int, double>>();   // job → product → share
        Dictionary<int, double> SharesOf(int tid, HashSet<int> path)
        {
            if (shares.TryGetValue(tid, out var known)) return known;
            var drawn = new Dictionary<int, double>();
            if (!path.Add(tid)) return drawn;   // a cycle in the tree: nothing more to follow
            if (demand.TryGetValue(tid, out var asked)) drawn[tid] = asked;
            if (jobPool.TryGetValue(tid, out var self))
                foreach (var parentId in self.ParentTypeIds.Distinct())
                {
                    if (!jobPool.TryGetValue(parentId, out var parent)) continue;
                    var used = parent.Materials.Where(m => m.MaterialTypeId == tid).Sum(m => (double)m.TotalQty);
                    if (used <= 0) continue;
                    foreach (var (product, share) in SharesOf(parentId, path))
                        drawn[product] = drawn.GetValueOrDefault(product) + used * share;
                }
            path.Remove(tid);
            var total = drawn.Values.Sum();
            return shares[tid] = total > 0 ? drawn.ToDictionary(kv => kv.Key, kv => kv.Value / total) : drawn;
        }

        var finalProducts = requests.Select(req =>
        {
            var rootJob = jobPool.GetValueOrDefault(req.TypeId);
            decimal subtreeRawMat   = 0;
            decimal subtreeJobCost  = 0;
            decimal subtreeLeftover = 0;

            foreach (var (tid, j) in jobPool)
            {
                var share = (decimal)SharesOf(tid, []).GetValueOrDefault(req.TypeId);
                if (share <= 0) continue;
                subtreeJobCost += j.JobCost * share;
                foreach (var mat in j.Materials)
                    if (mat.IsBought) subtreeRawMat += mat.TotalQty * mat.UnitPrice * share;

                // Over-production of a sub-component is stock, not cost. Excludes the product
                // itself, whose surplus is counted as produced units rather than as leftovers.
                if (tid != req.TypeId && leftoverValueByType.TryGetValue(tid, out var lv))
                    subtreeLeftover += lv * share;
            }

            // Net of leftovers, matching the Cost Summary's Net Cost. Charging the gross would
            // bill this run for components it did not consume and still has on the shelf.
            decimal totalCost = subtreeRawMat + subtreeJobCost - subtreeLeftover;
            long    produced  = rootJob?.QuantityProduced ?? req.Quantity;
            return new PlanFinalProduct
            {
                TypeId            = req.TypeId,
                TypeName          = typeNames.GetValueOrDefault(req.TypeId, string.Format(CommonText.TypeNumbered, req.TypeId)),
                QuantityRequested = req.Quantity,
                QuantityProduced  = produced,
                MeLevel           = req.MeLevel,
                TotalMaterialCost = subtreeRawMat,
                TotalJobCost      = subtreeJobCost,
                TotalCost         = totalCost,
                UnitCost          = produced > 0 ? totalCost / produced : 0,
                MarketUnitPrice   = MarketPriceOf(req.TypeId),
                MarketTotalValue  = MarketPriceOf(req.TypeId) * produced,
            };
        }).ToList();

        // ── Build leftovers list ────────────────────────────────────────────
        // Use build cost for valuation — market prices for produced items can be unreliable.
        var leftovers = new List<PlanLeftoverItem>();
        // A spare fraction of a copy run is worth something too, though it rounds down to none.
        foreach (var interm in intermediates.Where(i => i.Leftover > 0 || i.LeftoverValue > 0))
            leftovers.Add(new PlanLeftoverItem
            {
                TypeId     = interm.TypeId,
                Print      = interm.Print,
                TypeName   = interm.TypeName,
                Quantity   = interm.Leftover,
                UnitPrice  = interm.BuildUnitValue,
                TotalValue = interm.LeftoverValue,
                Source     = IndustryText.SourceIntermediate,
            });
        foreach (var fp in finalProducts.Where(f => f.QuantityProduced > f.QuantityRequested))
        {
            long overrun  = fp.QuantityProduced - fp.QuantityRequested;
            decimal uCost = fp.QuantityProduced > 0 ? fp.TotalCost / fp.QuantityProduced : 0m;
            leftovers.Add(new PlanLeftoverItem
            {
                TypeId     = fp.TypeId,
                TypeName   = fp.TypeName,
                Quantity   = overrun,
                UnitPrice  = uCost,
                TotalValue = uCost * overrun,
                Source     = IndustryText.SourceFinalProduct,
            });
        }
        leftovers = [.. leftovers.OrderByDescending(l => l.TotalValue)];

        // What each job takes in and puts out, by volume. Every job's own materials, not the
        // subtree below it: a job that consumes components built elsewhere in the plan still has
        // to have those components delivered to it, and that is what the number is for.
        foreach (var j in jobPool.Values)
        {
            j.InputVolume  = j.Materials.Sum(
                m => m.TotalQty * ctx.TypeVolumes.GetValueOrDefault(m.MaterialTypeId, 0.0));
            j.OutputVolume = j.QuantityProduced
                           * ctx.TypeVolumes.GetValueOrDefault(j.OutputTypeId, 0.0);
        }

        // The prices the plan was worked out at, for one that can be locked at them.
        var prices = new Dictionary<int, PlanPrice>();
        if (choices is not null)
        {
            var left = intermediates.ToDictionary(i => i.TypeId, i => i.BuildUnitValue);
            foreach (var id in jobPool.Values.SelectMany(j => j.Materials.Select(m => m.MaterialTypeId).Append(j.OutputTypeId)).Concat(rawPool.Keys).Distinct())
                // Not one typed in: that is kept beside these, and the price under it comes back when it is taken away.
                prices[id] = new PlanPrice(choices.Locked?.GetValueOrDefault(id) is { In: > 0 } was ? was.In : TodaysPriceOf(id), requestedIds.Contains(id) ? MarketPriceOf(id) : 0m, left.GetValueOrDefault(id));
        }

        // ── Totals ─────────────────────────────────────────────────────────
        decimal totalRawMat   = rawMaterials.Sum(r => r.TotalCost);

        // What the shopping list actually ships as, line by line and in all. Summed off the raw
        // materials rather than the whole tree: intermediates are made on site, so hauling them is
        // not part of this job.
        foreach (var r in rawMaterials)
            r.Volume = r.Quantity * ctx.TypeVolumes.GetValueOrDefault(r.TypeId, 0.0);
        double  totalRawVol   = rawMaterials.Sum(r => r.Volume);
        decimal totalJobCost  = jobPool.Values.Sum(j => j.JobCost);
        decimal totalLeftover = leftovers.Sum(l => l.TotalValue);

        return new ProductionPlan
        {
            AllJobs              = jobPool.Values.OrderByDescending(j => j.IsFinalProduct).ThenBy(j => j.OutputTypeName).ToList(),
            RootTypeIds          = requests.Where(r => jobPool.ContainsKey(r.TypeId)).Select(r => r.TypeId).ToList(),
            Warnings             = planWarnings,
            PricingWarnings      = bpcPriceNotes.Values.ToList(),
            SkippedBpcs          = skippedBpcs.Values.ToList(),
            RawMaterials         = rawMaterials,
            Intermediates        = intermediates,
            FinalProducts        = finalProducts,
            Leftovers            = leftovers,
            TotalRawMaterialCost = totalRawMat,
            TotalRawMaterialVolume = totalRawVol,
            TotalJobCost         = totalJobCost,
            TotalLeftoverValue   = totalLeftover,
            NetCost              = totalRawMat + totalJobCost - totalLeftover,
            Prices               = prices,
        };
    }

    /// <summary>The decryptor a plan's own choice invents this blueprint with, or null when it makes none and the settings decide.</summary>
    private static Decryptor? ChosenDecryptor(ProductionContext ctx, int blueprintTypeId, PlanChoices? choices) =>
        choices is { Decryptors.Count: > 0 }
        && ctx.InventionRecipes.TryGetValue(blueprintTypeId, out var recipe)
        && choices.Decryptors.TryGetValue(recipe.ManufacturedTypeId, out var chosen)
            ? ctx.Decryptors.FirstOrDefault(d => d.TypeId == chosen) ?? Decryptor.None
            : null;

    /// <summary>
    /// The default ME for a product, from a context that already holds everything the rule
    /// needs. Same answer as <see cref="GetDefaultMeAsync"/>, no database.
    /// </summary>
    /// <remarks>
    /// ⚠️ This is the one the worklist must use. The async form below is four round trips per
    /// product, and the worklist generators called it once per type in the build tree — the
    /// material-purchase generator alone sent 1,881 commands over a remote link, seven minutes
    /// of waiting for an answer that <see cref="Calculate"/> was already computing in memory
    /// from the same context (see the ME resolution there). Same rule, same inputs, same result;
    /// the async form remains for the calculator screen, which asks once, for one item, before a
    /// context exists.
    /// </remarks>
    public static int DefaultMe(ProductionContext ctx, int productTypeId)
    {
        if (!ctx.BlueprintByProduct.TryGetValue(productTypeId, out var bp)) return 10;
        var isReaction = bp.Activity == RxnActivity;
        var bpoSourced = ctx.MarketBlueprints.Contains(bp.TypeId) || ctx.InventedFromMarket.Contains(bp.TypeId);
        return IndustryMe.DefaultMe(isReaction, !isReaction && !bpoSourced,
                                    ctx.T2TypeIds.Contains(productTypeId), ctx.TitanKeepstarIds.Contains(productTypeId));
    }

    /// <summary>
    /// What one run of a blueprint copy costs, for every blueprint that is only ever had as a copy:
    /// invented ones and the BPC-only tiers. <c>Build</c> is what inventing a run costs in the
    /// default park's labs (null for a copy that is not invented); <c>Contract</c> is a run's
    /// contract price at the ME the build costs charge for it — that ME exactly, else the
    /// cheapest on record, as <see cref="Calculate"/> reads it.
    ///
    /// <para>⚠️ Per run, both, because that is what a copy is worth to the job that consumes it.
    /// The contract price per unit is a whole copy's price: a ten-run copy read as ten times what
    /// one run of it costs. A price override on the blueprint stands for both, as it does in the
    /// build costs.</para>
    ///
    /// <para>Empty when there is no default park: the build costs need one too.</para>
    /// </summary>
    public async Task<Dictionary<int, (decimal? Build, decimal? Contract)>> CopyRunPricesAsync(
        IReadOnlyCollection<int>? blueprintTypeIds = null, CancellationToken ct = default)
    {
        int parkId;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var park = await db.IndyParks.AsNoTracking().FirstOrDefaultAsync(p => p.IsDefault, ct);
            if (park is null) return [];
            parkId = park.Id;
        }
        var ctx = await LoadContextAsync(parkId, ct);

        decimal PriceOf(int typeId) =>
            ctx.Overrides.TryGetValue(typeId, out var o) && o.MarketValue is { } mv ? mv
            : ctx.UnitCosts.TryGetValue(typeId, out var p) && p > 0 ? p
            : ctx.BuildCostLookup.TryGetValue(typeId, out var bc) && bc > 0 ? bc * (decimal)ctx.MarkupFactor
            : 0m;

        var copies = ctx.BpProducts
            .Where(p => p.Activity == MfgActivity
                     && (ctx.InventionRecipes.ContainsKey(p.TypeId) || !ctx.MarketBlueprints.Contains(p.TypeId)))
            .Where(p => blueprintTypeIds is null || blueprintTypeIds.Contains(p.TypeId))
            .GroupBy(p => p.TypeId).Select(g => g.First());

        var result = new Dictionary<int, (decimal? Build, decimal? Contract)>();
        foreach (var bp in copies)
        {
            decimal? pinned = ctx.Overrides.TryGetValue(bp.TypeId, out var o) ? o.ContractValue : null;

            decimal? contract = pinned;
            if (contract is null && ctx.BpcPerRun.TryGetValue(bp.TypeId, out var opts) && opts.Count > 0)
            {
                var me = DefaultMe(ctx, bp.ProductTypeId);
                contract = opts.Where(x => x.Me == me).Select(x => (decimal?)x.PerRun).FirstOrDefault()
                        ?? opts.Min(x => x.PerRun);
            }

            decimal? build = pinned
                ?? ScienceCost.Invention(ctx, bp.TypeId, t => ctx.Delivered(t, PriceOf(t)))?.PerRun;

            if (build is not null || contract is not null) result[bp.TypeId] = (build, contract);
        }
        return result;
    }

    // Default ME to pre-select when an item is added to the production queue, per the shared rule
    // (ME10 / T2 ME3 / BPC-only ME0 / titan, Keepstar & Fortizar ME9 / reactions ME0). Users can
    // override it. ⚠️ Four queries — for one item from the calculator screen. Anything with a
    // ProductionContext in hand uses DefaultMe above.
    public async Task<int> GetDefaultMeAsync(int productTypeId, CancellationToken ct = default)
        => (await QueueDefaultsAsync(productTypeId, ct)).Me;

    /// <summary>Of these items, the ones a blueprint manufactures or a formula reacts, by their
    /// English names: what the queue can take from a tool that lists anything at all — minerals,
    /// blueprints themselves.</summary>
    public async Task<Dictionary<int, string>> BuildableNamesAsync(IReadOnlyCollection<int> typeIds, CancellationToken ct = default)
    {
        var ids = typeIds.Distinct().ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var built = db.SdeBlueprintProducts
            .Where(p => p.Activity == MfgActivity || p.Activity == RxnActivity)
            .Select(p => p.ProductTypeId);
        return await db.SdeTypes.AsNoTracking()
            .Where(t => ids.Contains(t.TypeId) && built.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);
    }

    /// <summary>
    /// What an item starts with when it is queued: its default ME, and whether building it needs a
    /// blueprint copy because no original can be had — by the same test the plan applies to the
    /// item, so a queued item that will cost a copy turns "include BPC cost" on.
    /// </summary>
    public async Task<(int Me, bool NeedsBpc)> QueueDefaultsAsync(int productTypeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var bp = await db.SdeBlueprintProducts.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProductTypeId == productTypeId
                && (p.Activity == MfgActivity || p.Activity == RxnActivity), ct);
        if (bp is null) return (10, false);
        bool isReaction = bp.Activity == RxnActivity;

        var prod = await db.SdeTypes.AsNoTracking()
            .Where(t => t.TypeId == productTypeId)
            .Select(t => new { t.MetaGroupId, t.GroupId })
            .FirstOrDefaultAsync(ct);
        int? meta  = prod?.MetaGroupId;
        int  group = prod?.GroupId ?? 0;

        // BPO-sourced if the blueprint has a market group or is invented from one; faction/loot
        // tiers (meta 3-6) are always BPC-only regardless.
        bool bpHasMarket = await db.SdeTypes.AnyAsync(t => t.TypeId == bp.TypeId && t.MarketGroupId != null, ct);
        bool inventedFromMarket = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.Activity == "invention" && p.ProductTypeId == bp.TypeId)
            .Join(db.SdeTypes, p => p.TypeId, t => t.TypeId, (p, t) => t.MarketGroupId)
            .AnyAsync(mg => mg != null, ct);
        bool lootTier = meta is >= 3 and <= 6;
        bool bpcOnly  = !isReaction && (lootTier || !(bpHasMarket || inventedFromMarket));

        bool isT2 = meta == 2;
        bool isTitanKeepstar = group == IndustryMe.TitanGroupId
                            || group == IndustryMe.SuperGroupId
                            || productTypeId == IndustryMe.KeepstarTypeId
                            || productTypeId == IndustryMe.FortizarTypeId;
        // ⚠️ The plan's own test, not bpcOnly above: that one counts the faction and loot tiers
        // in for the ME default, while the plan charges a copy only where no original is sourced.
        // An invented copy costs its invention (see Calculate's inventionCost), so a T2 item needs
        // a copy as much as a faction one does.
        bool invented = !isReaction && !bpcOnly && await db.SdeBlueprintProducts.AsNoTracking()
            .AnyAsync(p => p.Activity == "invention" && p.ProductTypeId == bp.TypeId, ct);
        bool needsBpc = !isReaction && (!(bpHasMarket || inventedFromMarket) || invented);
        return (IndustryMe.DefaultMe(isReaction, bpcOnly, isT2, isTitanKeepstar), needsBpc);
    }

    /// <summary>All-V skills, which the durations assume: the calculator plans for no character.</summary>
    private static readonly Dictionary<int, int> SkillsAtFive = new() { [3380] = 5, [3388] = 5, [45746] = 5 };

    /// <summary>
    /// Each job's duration, and the plan's slot time and longest chain.
    ///
    /// <para>The calculator plans for no particular character or print, so it assumes all-V skills
    /// and the usual research pairing, TE = 2 × ME up to 20 (ME10 / TE20), in the structure and
    /// with the rigs the plan placed each job in. The worklist's own timings, which know the
    /// character and the print, are the same formula.</para>
    /// </summary>
    public async Task ApplyDurationsAsync(ProductionPlan plan, int parkId, CancellationToken ct = default)
        => ApplyDurations(plan, await new IndustryTimeService(dbFactory).LoadAsync(parkId, ct));

    /// <inheritdoc cref="ApplyDurationsAsync"/>
    /// <param name="times">
    /// Instead of all-V skills and the usual pairing: a character's skills, and the TE of the blueprint each job would really use. An
    /// invented copy has its invention's TE, another the best owned, and one nobody owns keeps the pairing.
    /// </param>
    public static void ApplyDurations(ProductionPlan plan, IndustryTimeService.TimeContext time, PlanTimes? times = null)
    {
        var inventedTe = times is null ? [] : plan.AllJobs.Where(j => j.Invention is not null).ToDictionary(j => j.OutputTypeId, j => j.Invention!.Te);
        foreach (var job in plan.AllJobs)
        {
            var te  = job.IsReaction ? 0
                    : inventedTe.TryGetValue(job.BlueprintTypeId, out var invented) ? invented
                    : times is not null && times.Te.TryGetValue(job.BlueprintTypeId, out var owned) ? owned
                    : Math.Clamp(job.MeLevel * 2, 0, 20);
            // A science job runs off the T1 blueprint, per attempt or per copy run.
            var per = job.IsScience
                ? IndustryTimeService.PerScienceUnitSeconds(time, job.BlueprintTypeId,
                      job.IsInvention ? IndustryTimeService.InventionActivity : IndustryTimeService.CopyingActivity,
                      job.Structure, job.CategoryKey, times?.Skills ?? ScienceCost.SkillsAtFive(null))
                : IndustryTimeService.PerRunSeconds(
                      time, job.BlueprintTypeId, job.IsReaction, te, job.Structure, job.CategoryKey, times?.Skills ?? SkillsAtFive);
            job.DurationSeconds = per is { } s ? s * job.Runs : null;
        }

        var byType = plan.AllJobs.ToDictionary(j => j.OutputTypeId);
        var chain  = new Dictionary<int, double>();
        double Chain(int typeId, HashSet<int> path)
        {
            if (chain.TryGetValue(typeId, out var known)) return known;
            if (!byType.TryGetValue(typeId, out var job) || !path.Add(typeId)) return 0;
            var below = job.ChildTypeIds.Select(c => Chain(c, path)).DefaultIfEmpty(0).Max();
            path.Remove(typeId);
            return chain[typeId] = (job.DurationSeconds ?? 0) + below;
        }

        plan.TotalJobSeconds     = plan.AllJobs.Sum(j => j.DurationSeconds ?? 0);
        plan.LongestChainSeconds = plan.AllJobs.Select(j => Chain(j.OutputTypeId, [])).DefaultIfEmpty(0).Max();
    }

    // ── Batch-add helpers: direct materials (single blueprint) ────────────────

    public async Task<Dictionary<int, (long Qty, string Name)>> GetDirectMaterialsAsync(
        int blueprintTypeId,
        int runs,
        int meLevel,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var mats = await db.SdeBlueprintMaterials.AsNoTracking()
            .Where(m => m.TypeId == blueprintTypeId && m.Activity == MfgActivity)
            .ToListAsync(ct);

        var typeIds  = mats.Select(m => m.MaterialTypeId).Distinct().ToList();
        var names    = await db.SdeTypes.AsNoTracking()
            .Where(t => typeIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

        double meFactor = (100.0 - meLevel) / 100.0;
        var result = new Dictionary<int, (long, string)>();
        foreach (var m in mats)
        {
            long qty = Math.Max(runs, (long)Math.Ceiling(m.Quantity * meFactor * (double)runs));
            result[m.MaterialTypeId] = (qty, names.GetValueOrDefault(m.MaterialTypeId, string.Format(CommonText.TypeNumbered, m.MaterialTypeId)));
        }
        return result;
    }

    // ── Batch-add helpers: whole-chain raw materials ──────────────────────────

    // With a park: calls full CalculateAsync so rig bonuses are applied.
    // Without a park: simple recursive expansion using ME only (no rig bonuses).
    public async Task<Dictionary<int, (long Qty, string Name)>> GetChainMaterialsAsync(
        int productTypeId,
        int runs,
        int meLevel,
        int? parkId,
        CancellationToken ct = default)
    {
        if (parkId.HasValue)
        {
            var plan = await CalculateAsync(
                [new ProductionQueueEntry { TypeId = productTypeId, Quantity = runs, MeLevel = meLevel }],
                parkId.Value, ct: ct);
            return plan.RawMaterials.ToDictionary(
                r => r.TypeId,
                r => (r.Quantity, r.TypeName));
        }

        // No park: simple recursive expansion with ME only
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Published blueprints only (avoids junk unpublished duplicates — which would also
        // throw here on the ToDictionary duplicate key).
        var bpProducts = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.Activity == MfgActivity
                     && db.SdeTypes.Any(t => t.TypeId == p.TypeId && t.Published))
            .ToListAsync(ct);
        var byProduct = bpProducts.ToDictionary(p => p.ProductTypeId);

        var bpTypeIds = bpProducts.Select(p => p.TypeId).Distinct().ToList();
        var bpMats = await db.SdeBlueprintMaterials.AsNoTracking()
            .Where(m => bpTypeIds.Contains(m.TypeId) && m.Activity == MfgActivity)
            .ToListAsync(ct);
        var materialsByBp = bpMats.GroupBy(m => m.TypeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var rawPool = new Dictionary<int, long>();

        void ExpandSimple(int typeId, long qty)
        {
            if (!byProduct.TryGetValue(typeId, out var bpProd))
            {
                rawPool[typeId] = rawPool.GetValueOrDefault(typeId) + qty;
                return;
            }
            // Non-final items use default ME 10; final product uses caller-supplied ME
            bool isFinal = typeId == productTypeId;
            int  me      = isFinal ? meLevel : 10;
            double factor = (100.0 - me) / 100.0;
            int jobRuns   = (int)Math.Ceiling((double)qty / bpProd.Quantity);
            var mats = materialsByBp.TryGetValue(bpProd.TypeId, out var m) ? m : [];
            foreach (var mat in mats)
            {
                int effPerRun = Math.Max(1, (int)Math.Ceiling(mat.Quantity * factor));
                ExpandSimple(mat.MaterialTypeId, effPerRun * jobRuns);
            }
        }

        ExpandSimple(productTypeId, runs);

        var allTypeIds = rawPool.Keys.ToList();
        var names = await db.SdeTypes.AsNoTracking()
            .Where(t => allTypeIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

        return rawPool.ToDictionary(
            kv => kv.Key,
            kv => (kv.Value, names.GetValueOrDefault(kv.Key, string.Format(CommonText.TypeNumbered, kv.Key))));
    }

    // ── Stock availability ────────────────────────────────────────────────────

    /// <summary>
    /// Which owned stock is allowed to count as available.
    ///
    /// <para>Optional, and null means everything the player owns — what the Production Calculator
    /// asks for, since it is answering "what would this cost me". A caller deciding whether to
    /// place an order needs the narrower question: material in another region will not fill a job
    /// this week, and material in an asset safety wrap will not fill one at all.</para>
    /// </summary>
    /// <param name="Scope">Root locations that count, or null for anywhere.</param>
    /// <param name="Excluded">Item ids to ignore wherever they are — asset safety and its
    /// container chain.</param>
    /// <param name="Corporations">Corporations whose hangars count, or null for all of them.
    /// Seeing a corporation's assets is not the same as being able to use them: a character in a
    /// large alliance corp exposes tens of thousands of rows belonging to other people.</param>
    public sealed record AssetReach(
        HashSet<long>? Scope, HashSet<long>? Excluded, HashSet<long>? Corporations = null)
    {
        public bool Counts(long itemId, long rootLocationId) =>
            (Excluded is null || !Excluded.Contains(itemId))
            && (Scope is null || Scope.Contains(rootLocationId));

        /// <summary>The same test, plus whose it is. Corp-owned stock only counts for a
        /// corporation the player actually builds out of.</summary>
        public bool Counts(long itemId, long rootLocationId, string ownerType, long ownerId) =>
            Counts(itemId, rootLocationId) && (Excluded is null || !Excluded.Excludes(itemId, ownerId))
            && (ownerType != "corporation" || Corporations is null || Corporations.Contains(ownerId));
    }

    /// <summary>How the Raw Materials tab decides what is missing.</summary>
    public enum MissingMode
    {
        /// <summary>Compare against stock at each job's linked facility. Jobs sharing a
        /// structure share its pile, so their demand is summed before comparing.</summary>
        Station,

        /// <summary>Compare against every asset owned, wherever it sits.</summary>
        Assets,
    }

    /// <summary>
    /// Fills the availability fields on a finished plan from current asset holdings.
    ///
    /// Job rows are always station-based: a job's materials are compared against stock at
    /// the facility its park structure is linked to, independently of every other job —
    /// the question a job row answers is "can I start this one now".
    ///
    /// Raw material rows answer a different question — "what do I have to buy" — so there
    /// the same stock cannot be promised to two jobs. In <see cref="MissingMode.Station"/>
    /// demand is summed per structure and each structure's shortfall added up; ten jobs in
    /// one Raitaru compete for one pile. In <see cref="MissingMode.Assets"/> the plan total
    /// is compared against everything owned.
    ///
    /// Anything that cannot be answered is left unknown rather than guessed: a job whose
    /// park structure has no linked facility has no station whose stock could be counted,
    /// and reporting its full requirement as "missing" would be a fabricated number.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068", Justification = "The token comes before optional parameters added after it; callers pass it by position, so moving it would change every call.")]
    public async Task ApplyAvailabilityAsync(
        ProductionPlan plan,
        MissingMode rawMode,
        CancellationToken ct = default,
        AssetReach? reach = null)
    {
        var typeIds = plan.AllJobs.SelectMany(j => j.Materials).Select(m => m.MaterialTypeId)
            .Concat(plan.RawMaterials.Select(r => r.TypeId))
            .Distinct().ToList();
        if (typeIds.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // RootLocationId is the terminal station reached by walking the container chain, so
        // this counts materials sitting in cans and ship holds at the station too.
        var rows = (await db.EsiAssets.AsNoTracking()
                .Where(a => typeIds.Contains(a.TypeId))
                .Select(a => new { a.ItemId, a.TypeId, a.RootLocationId,
                                   a.OwnerType, a.OwnerId, a.Quantity })
                .ToListAsync(ct))
            .Where(a => reach is null
                        || reach.Counts(a.ItemId, a.RootLocationId, a.OwnerType, a.OwnerId))
            .ToList();

        var byStation = rows
            .GroupBy(a => (a.RootLocationId, a.TypeId))
            .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity));
        var everywhere = rows
            .GroupBy(a => a.TypeId)
            .ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Quantity));

        // ⚠️ No clamp. There was a Clamp(long) => int here, needed only while these fields
        // were int; once they became long it was the one thing still pinning them, which is
        // why Missing read exactly 2,147,483,647 against a demand of 868 billion Tritanium.
        long StockAt(long stationId, int typeId) =>
            byStation.TryGetValue((stationId, typeId), out var q) ? q : 0;

        // ── Job rows ─────────────────────────────────────────────────────────
        foreach (var job in plan.AllJobs)
        foreach (var mat in job.Materials)
        {
            mat.AvailabilityKnown = job.StationId.HasValue;
            mat.Available = job.StationId.HasValue ? StockAt(job.StationId.Value, mat.MaterialTypeId) : 0;
        }

        // ── Raw material rows ────────────────────────────────────────────────
        if (rawMode == MissingMode.Assets)
        {
            foreach (var raw in plan.RawMaterials)
            {
                raw.AvailabilityKnown = true;
                raw.Available = everywhere.TryGetValue(raw.TypeId, out var q) ? q : 0;
                raw.Missing   = Math.Max(0, raw.Quantity - raw.Available);
            }
            return;
        }

        // Station mode. Demand is rebuilt from the jobs rather than taken from the raw
        // material totals, because the shortfall has to be worked out structure by
        // structure before it can be added up.
        var demand = new Dictionary<(long Station, int TypeId), long>();
        var unlinked = new HashSet<int>();   // materials with demand from an unlinked job

        foreach (var job in plan.AllJobs)
        foreach (var mat in job.Materials.Where(m => m.IsBought))
        {
            if (!job.StationId.HasValue) { unlinked.Add(mat.MaterialTypeId); continue; }
            var key = (job.StationId.Value, mat.MaterialTypeId);
            demand[key] = demand.GetValueOrDefault(key) + mat.TotalQty;
        }

        var shortfall = new Dictionary<int, long>();
        var onHand    = new Dictionary<int, long>();
        foreach (var ((station, typeId), needed) in demand)
        {
            long stock = StockAt(station, typeId);
            shortfall[typeId] = shortfall.GetValueOrDefault(typeId) + Math.Max(0, needed - stock);
            // Only the part actually usable against this structure's demand, so the
            // Available column never claims more stock than the shortfall accounts for.
            onHand[typeId]    = onHand.GetValueOrDefault(typeId) + Math.Min(needed, stock);
        }

        foreach (var raw in plan.RawMaterials)
        {
            // Unknown as soon as any job needing this material has no linked facility —
            // its share of the demand cannot be checked against anything, so a total that
            // silently omitted it would read as more complete than it is.
            raw.AvailabilityKnown = !unlinked.Contains(raw.TypeId);
            raw.Available = raw.AvailabilityKnown ? onHand.GetValueOrDefault(raw.TypeId)    : 0;
            raw.Missing   = raw.AvailabilityKnown ? shortfall.GetValueOrDefault(raw.TypeId) : 0;
        }
    }
}
