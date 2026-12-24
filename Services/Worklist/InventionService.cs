using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services.Worklist;

/// <summary>
/// A decryptor and what it does to the invention it is used in.
///
/// <para>All four effects come off the item's own dogma attributes rather than a table written
/// here, including CCP's long-standing misspelling of the probability one.</para>
/// </summary>
public sealed record Decryptor(
    int TypeId, string Name, double ChanceMultiplier, int MeModifier, int TeModifier, int RunModifier)
{
    /// <summary>Inventing without one — the neutral element, so callers need no null branch.</summary>
    public static readonly Decryptor None = new(0, "no decryptor", 1.0, 0, 0, 0);

    public bool IsNone => TypeId == 0;
}

/// <summary>
/// Everything needed to invent one T2 blueprint: what it comes from, how likely it is, and what
/// the attempt consumes.
/// </summary>
/// <param name="BaseRunsPerSuccess">Runs on the copy a success produces, before any decryptor.
/// One for ships, ten for modules, ammo and drones — read from the SDE rather than assumed, since
/// the split is not exactly the one the words suggest.</param>
/// <param name="MaxCopyRuns">Licensed runs a single copy of the source blueprint can carry. This
/// one <i>is</i> a real ceiling, unlike the manufacturing run limit of the same name.</param>
/// <param name="ManufacturedTypeId">What the invented blueprint builds — the same as
/// <paramref name="ProductTypeId"/> when the demand is for that item; the hull or module when the
/// demand is for the blueprint itself (<paramref name="BlueprintTarget"/>). Decides the decryptor.</param>
/// <param name="BlueprintTarget">The demand is for the T2 blueprint itself — an inventory level
/// of BPCs — rather than for the item it builds: <paramref name="ProductTypeId"/> is then the
/// blueprint, and the shortfall is counted in copy RUNS, as every blueprint level is.</param>
public sealed record InventionRecipe(
    int    SourceBlueprintTypeId,
    string SourceBlueprintName,
    int    InventedBlueprintTypeId,
    int    ProductTypeId,
    double BaseChance,
    int    BaseRunsPerSuccess,
    IReadOnlyList<(int TypeId, long Quantity)> Datacores,
    int    EncryptionSkillId,
    IReadOnlyList<int> ScienceSkillIds,
    int    MaxCopyRuns,
    int    ManufacturedTypeId = 0,
    bool   BlueprintTarget    = false);

/// <summary>The blueprint copy one invention success produces.</summary>
public sealed record InventedPrint(int Me, int Te, int Runs);

/// <summary>What a science job leaves its print at.</summary>
public static class ResearchOutcome
{
    public const int MaxMe = 10;
    public const int MaxTe = 20;

    /// <summary>A print's levels once a job ends: one ME or 2% TE a research run, and a copy keeps
    /// its source's. Null for a job that does not change or hand back a print.</summary>
    public static (int Me, int Te)? Levels(long activityId, int me, int te, int runs) => activityId switch
    {
        3 => (me, Math.Min(MaxTe, te + 2 * runs)),
        4 => (Math.Min(MaxMe, me + runs), te),
        5 => (me, te),
        _ => null,
    };
}

/// <summary>What a given amount of T2 production actually costs in invention.</summary>
/// <param name="Attempts">Invention runs to expect to need. An expectation, not a guarantee — see
/// the note on <see cref="InventionService.Plan"/>.</param>
/// <param name="CopyRunsNeeded">Runs drawn off source copies, one per attempt.</param>
/// <param name="Materials">Datacores and decryptors for the whole batch, ready to be checked
/// against stock or turned into purchases.</param>
public sealed record InventionPlan(
    InventionRecipe Recipe,
    Decryptor       Decryptor,
    double          Chance,
    int             RunsPerBpc,
    long            SuccessesNeeded,
    long            Attempts,
    long            CopyRunsNeeded,
    long            CopiesNeeded,
    IReadOnlyList<(int TypeId, long Quantity)> Materials,
    int             InventedMe,
    int             InventedTe);

/// <summary>
/// The invention half of T2 production: which T2 items are invented, from what, at what odds, and
/// how much of everything a run of the line consumes.
///
/// <para>Kept apart from <see cref="IndustryJobGenerator"/> because invention is not a variation on
/// manufacturing. A manufacturing job of N runs produces N items; an invention job of N runs
/// produces somewhere between zero and N blueprints, each carrying several runs of its own, and the
/// thing it consumes is a licence rather than a material. Folding that into the job generator would
/// have meant a second meaning for nearly every quantity it handles.</para>
///
/// <para><b>The chance formula is additive in the skills, not multiplicative.</b> It reads
/// <c>base × (1 + enc/40 + (sci₁ + sci₂)/30) × decryptor</c>. This was settled against the player's
/// own 48 completed invention jobs rather than from memory: every one of the six distinct
/// skill-and-blueprint combinations divides out to exactly 1.5 or 1.9 — Parity and Optimized
/// Attainment — under the additive form, and to 1.47–1.87 under the multiplicative one. A rule that
/// lands on the published decryptor multipliers to six decimal places across 48 jobs is the right
/// rule.</para>
/// </summary>
public class InventionService(IDbContextFactory<AppDbContext> dbFactory)
{
    private const string InventionActivity = "invention";

    // Invention always yields ME2/TE4 before the decryptor adjusts it. Not in the SDE as a field —
    // it is a game rule — so it is named here rather than buried as a literal at the call site.
    public const int BaseInventedMe = 2;
    public const int BaseInventedTe = 4;

    // Dogma attributes on the decryptor items themselves. 1112 is spelled the way CCP spelled it.
    private const int AttrChanceMultiplier = 1112;   // inventionPropabilityMultiplier
    private const int AttrMeModifier       = 1113;
    private const int AttrTeModifier       = 1114;
    private const int AttrRunModifier      = 1124;

    /// <summary>
    /// The eight decryptors T2 invention actually uses.
    ///
    /// <para>Pinned to the group rather than found by which attributes an item carries, because
    /// forty-eight other published types carry the same four: four full racial sets left over from
    /// before decryptors were unified (Occult Parity, Cryptic Parity and so on, identical in effect
    /// and no longer obtainable), the Sleeper, Yan Jung, Takmahl and Talocan relics that drive T3
    /// invention, and the subsystem data interfaces. Offering any of those as a choice for a T2 job
    /// would be offering something that cannot be put in it.</para>
    /// </summary>
    private const int GenericDecryptorGroupId = 1304;

    /// <summary>
    /// Every decryptor, cheapest effect first. Eight of them, and the list is stable enough that
    /// callers may hold it for a whole refresh.
    /// </summary>
    public async Task<List<Decryptor>> DecryptorsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var names = await db.SdeTypes.AsNoTracking()
            .Where(t => t.GroupId == GenericDecryptorGroupId)
            .Select(t => new { t.TypeId, t.Name })
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);
        if (names.Count == 0) return [];

        var ids = names.Keys.ToList();

        var attrs = await db.SdeTypeDogmaAttributes.AsNoTracking()
            .Where(a => ids.Contains(a.TypeId)
                     && (a.AttributeId == AttrChanceMultiplier || a.AttributeId == AttrMeModifier
                      || a.AttributeId == AttrTeModifier       || a.AttributeId == AttrRunModifier))
            .Select(a => new { a.TypeId, a.AttributeId, a.Value })
            .ToListAsync(ct);

        var byType = attrs.GroupBy(a => a.TypeId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(a => a.AttributeId, a => a.Value));

        return byType
            .Select(kv => new Decryptor(
                kv.Key,
                names.GetValueOrDefault(kv.Key, $"Type {kv.Key}"),
                kv.Value.GetValueOrDefault(AttrChanceMultiplier, 1.0),
                (int)kv.Value.GetValueOrDefault(AttrMeModifier),
                (int)kv.Value.GetValueOrDefault(AttrTeModifier),
                (int)kv.Value.GetValueOrDefault(AttrRunModifier)))
            .OrderBy(d => d.ChanceMultiplier)
            .ThenBy(d => d.Name)
            .ToList();
    }

    /// <summary>
    /// Invention recipes for the given T2 products, keyed by product type id. Products that are not
    /// invented — T1, faction, anything bought — are simply absent.
    /// </summary>
    public async Task<Dictionary<int, InventionRecipe>> LoadAsync(
        IReadOnlyCollection<int> productTypeIds, CancellationToken ct = default)
    {
        if (productTypeIds.Count == 0) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // The chain runs product → its manufacturing blueprint → the invention row that produces
        // that blueprint → the T1 blueprint the invention runs from. Three hops, because the SDE
        // has no direct edge from a T2 item to the T1 blueprint it descends from.
        var mfg = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.Activity == "manufacturing" && productTypeIds.Contains(p.ProductTypeId))
            .Select(p => new { p.TypeId, p.ProductTypeId })
            .ToListAsync(ct);

        // ⚠️ A key can also be the T2 blueprint itself — an inventory level of BPCs ("five Gaia
        // Blueprints on the shelf"). Nothing manufactures a blueprint, so the product hop above
        // finds nothing for it, and such a level used to raise no science at all. It is invented
        // directly: the key is its own invented blueprint, and what it builds picks the decryptor.
        var asBlueprint = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.Activity == InventionActivity && productTypeIds.Contains(p.ProductTypeId))
            .Select(p => p.ProductTypeId)
            .Distinct()
            .ToListAsync(ct);
        var builds = (await db.SdeBlueprintProducts.AsNoTracking()
                .Where(p => p.Activity == "manufacturing" && asBlueprint.Contains(p.TypeId))
                .Select(p => new { p.TypeId, p.ProductTypeId })
                .ToListAsync(ct))
            .GroupBy(p => p.TypeId).ToDictionary(g => g.Key, g => g.First().ProductTypeId);
        if (mfg.Count == 0 && asBlueprint.Count == 0) return [];

        var t2BpIds = mfg.Select(p => p.TypeId).Concat(asBlueprint).Distinct().ToList();

        var invention = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.Activity == InventionActivity && t2BpIds.Contains(p.ProductTypeId))
            .Select(p => new { SourceBp = p.TypeId, InventedBp = p.ProductTypeId, p.Probability, p.Quantity })
            .ToListAsync(ct);
        if (invention.Count == 0) return [];

        var sourceIds = invention.Select(i => i.SourceBp).Distinct().ToList();

        var datacores = (await db.SdeBlueprintMaterials.AsNoTracking()
                .Where(m => m.Activity == InventionActivity && sourceIds.Contains(m.TypeId))
                .Select(m => new { m.TypeId, m.MaterialTypeId, m.Quantity })
                .ToListAsync(ct))
            .GroupBy(m => m.TypeId)
            .ToDictionary(g => g.Key,
                          g => (IReadOnlyList<(int, long)>)g
                               .Select(m => (m.MaterialTypeId, (long)m.Quantity)).ToList());

        var skillRows = await db.SdeBlueprintSkills.AsNoTracking()
            .Where(s => s.Activity == InventionActivity && sourceIds.Contains(s.TypeId))
            .Select(s => new { s.TypeId, s.SkillTypeId })
            .ToListAsync(ct);

        var skillIds   = skillRows.Select(s => s.SkillTypeId).Distinct().ToList();
        var skillNames = await db.SdeTypes.AsNoTracking()
            .Where(t => skillIds.Contains(t.TypeId))
            .Select(t => new { t.TypeId, t.Name })
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

        // The three invention skills split two ways and are weighted differently, so they have to
        // be told apart. The racial encryption skill is the only one whose name ends that way,
        // which is how the game groups them too.
        var skillsBySource = skillRows.GroupBy(s => s.TypeId).ToDictionary(
            g => g.Key,
            g => (
                Encryption: g.Select(s => s.SkillTypeId).FirstOrDefault(
                    id => skillNames.GetValueOrDefault(id, "")
                                    .EndsWith("Encryption Methods", StringComparison.Ordinal)),
                Science: (IReadOnlyList<int>)g.Select(s => s.SkillTypeId).Where(
                    id => !skillNames.GetValueOrDefault(id, "")
                                     .EndsWith("Encryption Methods", StringComparison.Ordinal)).ToList()));

        var maxRuns = await db.SdeBlueprints.AsNoTracking()
            .Where(b => sourceIds.Contains(b.TypeId))
            .ToDictionaryAsync(b => b.TypeId, b => b.MaxProductionLimit, ct);

        var sourceNames = await db.SdeTypes.AsNoTracking()
            .Where(t => sourceIds.Contains(t.TypeId))
            .Select(t => new { t.TypeId, t.Name })
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

        var inventionByT2Bp = invention.GroupBy(i => i.InventedBp).ToDictionary(g => g.Key, g => g.First());

        var result = new Dictionary<int, InventionRecipe>();

        // The item demands, then the blueprint ones: one shape, keyed by what was asked for.
        var wanted = mfg.Select(m => (Key: m.ProductTypeId, Bp: m.TypeId, Makes: m.ProductTypeId, Direct: false))
            .Concat(asBlueprint.Select(bp => (Key: bp, Bp: bp, Makes: builds.GetValueOrDefault(bp), Direct: true)));

        foreach (var m in wanted)
        {
            if (!inventionByT2Bp.TryGetValue(m.Bp, out var inv)) continue;

            var skills = skillsBySource.GetValueOrDefault(inv.SourceBp);

            result[m.Key] = new InventionRecipe(
                SourceBlueprintTypeId:   inv.SourceBp,
                SourceBlueprintName:     sourceNames.GetValueOrDefault(
                                             inv.SourceBp, string.Format(WorklistText.TypeWithId, inv.SourceBp)),
                InventedBlueprintTypeId: m.Bp,
                ProductTypeId:           m.Key,
                BaseChance:              inv.Probability,
                BaseRunsPerSuccess:      Math.Max(1, inv.Quantity),
                Datacores:               datacores.GetValueOrDefault(inv.SourceBp, []),
                EncryptionSkillId:       skills.Encryption,
                ScienceSkillIds:         skills.Science ?? [],
                // Twenty is the near-universal value, but a few blueprints differ and a wrong
                // ceiling here silently sizes the copy job wrong.
                MaxCopyRuns:             Math.Max(1, maxRuns.GetValueOrDefault(inv.SourceBp, 1)),
                ManufacturedTypeId:      m.Makes,
                BlueprintTarget:         m.Direct);
        }

        return result;
    }

    /// <summary>Where a science job runs: the real facility, its name, and the park row whose
    /// rigs and security class decide how long the job takes. The name is for the tasks' text
    /// only — an NPC station's as the screen names it — and nothing matches on it.</summary>
    public readonly record struct Lab(long Site, string Name, IndyStructure? Structure);

    private const int ShipCategoryId = 6;

    /// <summary>
    /// Which decryptor a product gets.
    ///
    /// <para>Ships and everything else are configured separately because they invent differently:
    /// a hull comes out at one run a success and is transformed by three more, while a module
    /// already gets ten and is not. An unrecognised name reads as no decryptor, which costs runs
    /// and never invents something that cannot be invented.</para>
    /// </summary>
    public static Decryptor DecryptorFor(
        int productTypeId, ProductionContext ctx, IReadOnlyList<Decryptor> all,
        string shipChoice, string otherChoice)
    {
        var isShip = ctx.TypeGroupMap.TryGetValue(productTypeId, out var g)
                  && ctx.GroupCatMap.TryGetValue(g.GroupId, out var cat)
                  && cat.CategoryId == ShipCategoryId;

        var wanted = isShip ? shipChoice : otherChoice;

        return wanted.Length == 0
            ? Decryptor.None
            : all.FirstOrDefault(d => d.Name == wanted) ?? Decryptor.None;
    }

    /// <summary>Park category keys for the two science activities, as Indy Parks already names
    /// them. <see cref="IndyRigMatching.RigCategoryFromName"/> derives the same keys from rig
    /// names, so a lab's rigs and its assignment agree by construction.</summary>
    public const string CopyingCategory   = "bp_copying";
    public const string InventionCategory = "bp_invention";

    /// <summary>
    /// The lab a science job runs in, read from the park's own category assignment.
    ///
    /// <para>Routed exactly as manufacturing is: Indy Parks already lets a park say which structure
    /// does Blueprint Copying and which does Blueprint Invention, and that assignment is the
    /// answer. An earlier version of this asked for the structure again as a worklist preference
    /// and fell back to the park's first linked facility — which silently planned every invention
    /// job in whichever structure happened to sort first, and modelled its rigs rather than the
    /// lab's.</para>
    ///
    /// <para>Null when the park has not assigned that activity. Guessing would put the job in a
    /// structure that may not even have a laboratory, and saying nothing is the honest answer.</para>
    /// </summary>
    public static async Task<Lab?> LabAsync(
        AppDbContext db, int parkId, string categoryKey, CancellationToken ct = default)
    {
        if (parkId <= 0) return null;

        var assignment = await db.IndyCategoryAssignments.AsNoTracking()
            .Where(a => a.ParkId == parkId && a.CategoryKey == categoryKey && a.StructureId != null)
            .Select(a => a.StructureId)
            .FirstOrDefaultAsync(ct);
        if (assignment is null) return null;

        var s = await db.IndyStructures.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == assignment && x.RealStructureId != null, ct);
        if (s is null) return null;

        var id = s.RealStructureId!.Value;

        // The linked facility's saved English, as the screen names it. The park's label for the
        // structure, the last resort, is the user's own words.
        var name = s.RealStructureName is { Length: > 0 } rn
            ? SdeNames.Location(id, rn)
            : await db.EsiCorpStructures.AsNoTracking()
                      .Where(c => c.StructureId == id).Select(c => c.Name).FirstOrDefaultAsync(ct)
              ?? s.DisplayName;

        return new Lab(id, name, s);
    }

    /// <summary>
    /// Both laboratories a T2 chain needs, together.
    ///
    /// <para>⚠️ One definition, because two callers ask the same question for opposite reasons.
    /// The invention generator needs the labs to place its jobs; the purchase generator needs to
    /// know whether that generator will run at all, because it stands down on any print invention
    /// will raise and must not stand down into silence.</para>
    /// </summary>
    public static async Task<(Lab? Invention, Lab? Copying)> LabsAsync(
        AppDbContext db, int parkId, CancellationToken ct = default)
        => (await LabAsync(db, parkId, InventionCategory, ct),
            await LabAsync(db, parkId, CopyingCategory,   ct));

    /// <summary>
    /// Whether the invention pipeline can actually raise tasks for this park.
    ///
    /// <para>The same three gates the generator opens with: somebody to run the jobs, and a park
    /// that has said where copying and invention happen. False means a T2 blueprint genuinely has
    /// to be acquired rather than made, and the purchase row for it is the honest answer.</para>
    /// </summary>
    public static async Task<bool> CanPlanAsync(
        AppDbContext db, int parkId, bool anyScientist, CancellationToken ct = default)
    {
        if (!anyScientist || parkId <= 0) return false;
        var (inventionLab, copyLab) = await LabsAsync(db, parkId, ct);
        return inventionLab is not null && copyLab is not null;
    }

    /// <summary>
    /// Every blueprint that is INVENTED rather than acquired.
    ///
    /// <para>⚠️ Asked of the SDE, not inferred from a name or a tech level. "Ark Blueprint" is the
    /// product of an invention activity off "Providence Blueprint"; that row is the fact, and it
    /// is the same row the invention planner runs from, so the two cannot disagree about which
    /// prints are made and which are bought.</para>
    ///
    /// <para>⚠️ The whole set, unfiltered. It is 1,209 rows against 4,999 blueprints, so asking
    /// for "these of mine" would send the larger side to the database as an IN list of several
    /// thousand parameters to get back the smaller one.</para>
    /// </summary>
    public static async Task<HashSet<int>> InventedBlueprintIdsAsync(
        AppDbContext db, CancellationToken ct = default) =>
        [.. await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.Activity == InventionActivity)
            .Select(p => p.ProductTypeId)
            .Distinct()
            .ToListAsync(ct)];

    /// <summary>One item's worth of invention work, with the demand entry that asked for it.</summary>
    /// <param name="ShortRuns">T2 runs the demand still wants after the runs already sitting on
    /// invented copies are netted off.</param>
    public sealed record InventionNeed(BuildDemand Demand, InventionRecipe Recipe, InventionPlan Plan, long ShortRuns);

    /// <summary>
    /// Every invented item in the demand, planned once.
    ///
    /// <para>Shared between the generator that raises the jobs and the logistics pass that hauls
    /// their datacores, because the two must agree to the unit. Working the attempt count out
    /// twice is the same mistake the job generator already made once with build demand — the
    /// comment on <c>AddJobDemandAsync</c> records what it cost — and invention is worse, since a
    /// disagreement here means hauling datacores for a batch size that is never run.</para>
    /// </summary>
    /// <param name="scientistSkills">Skill maps of the characters who could install the job. The
    /// best odds win, since that is who the generator will assign it to.</param>
    public async Task<List<InventionNeed>> PlanDemandAsync(
        IReadOnlyDictionary<int, BuildDemand>            demand,
        IReadOnlyDictionary<int, SdeBlueprintProduct>    blueprintByProduct,
        IReadOnlyDictionary<int, List<BlueprintStock>>   printsByType,
        PrintOwnership                                   owned,
        Func<int, Decryptor>                             decryptorFor,
        IReadOnlyList<IReadOnlyDictionary<int, int>>     scientistSkills,
        CancellationToken ct = default)
    {
        var recipes = await LoadAsync(demand.Keys.ToList(), ct);
        if (recipes.Count == 0 || scientistSkills.Count == 0) return [];

        var needs = new List<InventionNeed>();

        foreach (var d in demand.Values.OrderByDescending(x => x.Priority).ThenBy(x => x.TypeId))
        {
            if (!recipes.TryGetValue(d.TypeId, out var recipe)) continue;

            // A level of the blueprint itself. ⚠️ Written in RUNS, like every blueprint level
            // (InvLevelService counts a copy by the runs it carries), and already netted against
            // the runs on the shelf — so it is T2 runs exactly as a product's shortfall is, and
            // three runs short is one success when a success yields four, not three successes.
            if (recipe.BlueprintTarget)
            {
                var bpDecryptor = decryptorFor(recipe.ManufacturedTypeId);
                var bpSkills    = scientistSkills.OrderByDescending(s => Chance(recipe, bpDecryptor, s)).First();
                var bpPlan      = Plan(recipe, bpDecryptor, d.Units, bpSkills);
                if (bpPlan.Attempts > 0) needs.Add(new InventionNeed(d, recipe, bpPlan, d.Units));
                continue;
            }

            if (!blueprintByProduct.TryGetValue(d.TypeId, out var product)) continue;

            var t2Runs = IndustryJobSplit.RunsFor(d.Units, Math.Max(1, product.Quantity));

            // Runs on invented copies already owned come off the top. A blueprint is not needed
            // per shortfall — it is needed per run the shortfall has left uncovered, and an
            // original covers every run there will ever be.
            var invented = printsByType.GetValueOrDefault(recipe.InventedBlueprintTypeId, [])
                                       .Where(owned.Owns).ToList();
            if (invented.Any(b => b.IsOriginal)) continue;

            var shortRuns = t2Runs - invented.Sum(b => (long)b.Runs);
            if (shortRuns <= 0) continue;

            var decryptor = decryptorFor(d.TypeId);
            var skills    = scientistSkills
                .OrderByDescending(s => Chance(recipe, decryptor, s))
                .First();

            var plan = Plan(recipe, decryptor, shortRuns, skills);
            if (plan.Attempts <= 0) continue;

            needs.Add(new InventionNeed(d, recipe, plan, shortRuns));
        }

        return needs;
    }

    /// <summary>
    /// The invention the worklist will plan for a park, for whatever has to agree with it: the
    /// datacores bought and hauled, and the copies builds may not use. The demand is the builds'
    /// own; <paramref name="blueprintLevels"/> are the levels of T2 blueprints themselves, which
    /// builds must not see.
    /// </summary>
    public Task<List<InventionNeed>> PlanNeedsAsync(
        IReadOnlyDictionary<int, BuildDemand> demand, IReadOnlyDictionary<int, BuildDemand> blueprintLevels,
        ProductionContext ctx, IReadOnlyDictionary<int, List<BlueprintStock>> printsByType, PrintOwnership owned,
        IReadOnlyList<Decryptor> decryptors, WorklistSettings settings,
        IReadOnlyList<IndustryCandidate> scientists, CancellationToken ct = default)
    {
        var all = new Dictionary<int, BuildDemand>(demand);
        foreach (var (typeId, d) in blueprintLevels) all.TryAdd(typeId, d);
        if (all.Count == 0 || scientists.Count == 0) return Task.FromResult(new List<InventionNeed>());

        return PlanDemandAsync(
            all, ctx.BlueprintByProduct, printsByType, owned,
            typeId => DecryptorFor(typeId, ctx, decryptors, settings.ShipDecryptor, settings.OtherDecryptor),
            scientists.Select(c => (IReadOnlyDictionary<int, int>)c.Skills).ToList(), ct);
    }

    /// <summary>
    /// Runs the planned invention will take off the T1 copies owned, by the copy's item id.
    ///
    /// <para>⚠️ Invention first, builds after. An attempt takes a run off its copy just as a build
    /// does, and one 3-run copy was planned for three attempts and three builds both: whichever
    /// started first left the other without. Invention can run from nothing else, and a build can
    /// use an original or a copy that is bought, so it is the build that goes without.</para>
    ///
    /// <para>The copies in the order the invention jobs take them: at the laboratory, the fullest
    /// first; then what would be hauled there.</para>
    /// </summary>
    public static Dictionary<long, int> SourceRunsTaken(
        IEnumerable<InventionNeed> needs, IReadOnlyDictionary<int, List<BlueprintStock>> printsByType,
        PrintOwnership owned, long labSite)
    {
        var taken = new Dictionary<long, int>();
        foreach (var need in needs)
        {
            var left = need.Plan.CopyRunsNeeded;
            foreach (var copy in printsByType.GetValueOrDefault(need.Recipe.SourceBlueprintTypeId, [])
                         .Where(b => !b.IsOriginal && owned.Owns(b))
                         .OrderByDescending(b => b.LocationId == labSite)
                         .ThenByDescending(b => b.Runs)
                         .ThenBy(b => b.ItemId))
            {
                if (left <= 0) break;
                var runs = (int)Math.Min(left, copy.Runs - taken.GetValueOrDefault(copy.ItemId));
                if (runs <= 0) continue;
                taken[copy.ItemId] = taken.GetValueOrDefault(copy.ItemId) + runs;
                left -= runs;
            }
        }
        return taken;
    }

    /// <summary>
    /// The chance one invention run succeeds.
    ///
    /// <para><c>base × (1 + enc/40 + (sci₁ + sci₂)/30) × decryptor</c> — additive in the skill
    /// terms. Confirmed against 48 of the player's completed jobs; see the note on the class.</para>
    /// </summary>
    public static double Chance(
        InventionRecipe recipe, Decryptor decryptor, IReadOnlyDictionary<int, int> skills)
    {
        var enc = Math.Clamp(skills.GetValueOrDefault(recipe.EncryptionSkillId), 0, 5);
        var sci = recipe.ScienceSkillIds.Sum(id => Math.Clamp(skills.GetValueOrDefault(id), 0, 5));

        var chance = recipe.BaseChance * (1 + enc / 40.0 + sci / 30.0) * decryptor.ChanceMultiplier;

        // Capped at certainty. Nothing in the game reaches it, but a plan that divided by a chance
        // above one would ask for fewer attempts than successes.
        return Math.Clamp(chance, 0.0001, 1.0);
    }

    /// <summary>
    /// Which decryptor a job used, read back from the chance it was given: ESI never names it, but
    /// the chance is the same sum as <see cref="Chance"/>, so what it holds beyond the base and the
    /// installer's skills is the decryptor.
    ///
    /// <para>On the player's own 80 jobs, 74 land exactly on a multiplier and the rest within 2.5%,
    /// where a skill has moved since. ⚠️ Null past 3%: a wrong ME is worse than none. A multiplier of
    /// one reads as no decryptor, though Symmetry has the same one and cannot be told apart.</para>
    /// </summary>
    public static Decryptor? IdentifyDecryptor(
        double jobChance, double chanceWithout, IReadOnlyList<Decryptor> all)
    {
        if (jobChance <= 0 || chanceWithout <= 0) return null;

        var ratio = jobChance / chanceWithout;
        var best  = Decryptor.None;

        foreach (var d in all)
            if (Math.Abs(d.ChanceMultiplier - ratio) < Math.Abs(best.ChanceMultiplier - ratio)) best = d;

        return Math.Abs(best.ChanceMultiplier - ratio) / best.ChanceMultiplier <= 0.03 ? best : null;
    }

    /// <summary>What one invention success hands back, with a given decryptor.</summary>
    public static InventedPrint Outcome(int baseRuns, Decryptor decryptor) => new(
        BaseInventedMe + decryptor.MeModifier,
        BaseInventedTe + decryptor.TeModifier,
        Math.Max(1, baseRuns + decryptor.RunModifier));

    /// <summary>
    /// The blueprint copy an invention job makes on success. Null when it cannot be known: the
    /// recipe is gone, or the chance fits no decryptor for this installer's skills.
    /// </summary>
    public async Task<InventedPrint?> OutcomeOfJobAsync(
        int inventedBlueprintTypeId, long installerId, double jobChance, CancellationToken ct = default)
    {
        var recipes = await LoadAsync([inventedBlueprintTypeId], ct);
        if (!recipes.TryGetValue(inventedBlueprintTypeId, out var recipe)) return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var skills = await SkillLevels.LoadAsync(db, installerId, ct);
        if (skills.Count == 0) return null;

        var decryptor = IdentifyDecryptor(jobChance, Chance(recipe, Decryptor.None, skills), await DecryptorsAsync(ct));

        return decryptor is null ? null : Outcome(recipe.BaseRunsPerSuccess, decryptor);
    }

    /// <summary>
    /// What it takes to get <paramref name="t2RunsWanted"/> runs of T2 production out of invention.
    ///
    /// <para><b>Attempts are an expectation, not a promise.</b> Needing three successes at 45% gives
    /// seven attempts, and seven attempts will sometimes yield two. Rounding up the division is the
    /// honest middle: planning the mean is what a player does by hand, and planning a confidence
    /// bound instead would have the tool buying half again as many datacores as anyone actually
    /// buys. The shortfall reappears on the next refresh, because the worklist is regenerated from
    /// live state rather than remembered.</para>
    /// </summary>
    public static InventionPlan Plan(
        InventionRecipe recipe, Decryptor decryptor, long t2RunsWanted,
        IReadOnlyDictionary<int, int> skills)
    {
        var chance     = Chance(recipe, decryptor, skills);
        var runsPerBpc = Math.Max(1, recipe.BaseRunsPerSuccess + decryptor.RunModifier);

        var successes = t2RunsWanted <= 0 ? 0 : IndustryJobSplit.RunsFor(t2RunsWanted, runsPerBpc);
        var attempts  = successes <= 0 ? 0 : (long)Math.Ceiling(successes / chance);

        // One run comes off a source copy per attempt — the copy is returned with the rest, which
        // is why a 20-run copy feeds twenty attempts rather than one.
        var copyRuns = attempts;
        var copies   = IndustryJobSplit.RunsFor(copyRuns, recipe.MaxCopyRuns);

        var materials = recipe.Datacores
            .Select(d => (d.TypeId, d.Quantity * attempts))
            .Concat(decryptor.IsNone ? [] : new[] { (decryptor.TypeId, attempts) })
            .Where(m => m.Item2 > 0)
            .ToList();

        return new InventionPlan(
            recipe, decryptor, chance, runsPerBpc,
            successes, attempts, copyRuns, copies, materials,
            BaseInventedMe + decryptor.MeModifier,
            BaseInventedTe + decryptor.TeModifier);
    }
}
