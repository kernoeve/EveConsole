using EveConsole.Models;

namespace EveConsole.Services;

/// <summary>
/// Everything a production plan needs that does not depend on what is being built — the
/// blueprint index, the park's structures and rigs, cost indices, market prices.
///
/// <para>Loading this is the expensive part of a plan: several full-table reads, around 360ms,
/// and identical for every item. Splitting it out lets a caller that needs thousands of plans —
/// <see cref="BuildCostService"/> re-costing every buildable item — pay for it once instead of
/// once per item, which is the difference between seconds and twenty minutes.</para>
///
/// <para>Treat it as read-only. Anything a plan mutates (unit prices and BPC prices, which price
/// overrides rewrite per queue) is copied by the caller before use.</para>
/// </summary>
public sealed class ProductionContext
{
    public required int ParkId { get; init; }

    // ── Blueprint index ──────────────────────────────────────────────────────
    public required List<SdeBlueprintProduct>            BpProducts         { get; init; }
    public required List<int>                            BpTypeIds          { get; init; }
    public required Dictionary<int, SdeBlueprintProduct> BlueprintByProduct { get; init; }
    public required Dictionary<int, List<SdeBlueprintMaterial>> MaterialsByBp { get; init; }
    public required HashSet<int>                         MarketBlueprints   { get; init; }
    public required HashSet<int>                         InventedFromMarket { get; init; }

    // ── Type names, groups, categories ───────────────────────────────────────
    public required Dictionary<int, string> TypeNames        { get; init; }

    /// <summary>Packaged volume per unit, m ³, for working out what a shopping list ships as.</summary>
    public required Dictionary<int, double> TypeVolumes      { get; init; }
    public required Dictionary<int, TypeGroup> TypeGroupMap  { get; init; }
    public required Dictionary<int, GroupCat> GroupCatMap    { get; init; }
    public required HashSet<int>            T2TypeIds        { get; init; }
    public required HashSet<int>            TitanKeepstarIds { get; init; }

    // ── Park, structures, rigs ───────────────────────────────────────────────
    public required List<IndyStructure>                  Structures       { get; init; }
    public required List<IndyStructureRig>               Rigs             { get; init; }
    public required List<IndyCategoryAssignment>         Assignments      { get; init; }
    public required Dictionary<int, IndyStructure?>      ItemOverrides    { get; init; }
    public required Dictionary<string, IndyStructure?>   StructByCategory { get; init; }

    /// <summary>
    /// Catch-all facility for items no category assignment covers. Null when the park has
    /// not nominated one, in which case such jobs plan with no structure and no bonuses.
    /// Either way the calculation completes — it never aborts over an unclassified item.
    /// </summary>
    public IndyStructure? DefaultStructure { get; init; }

    public required Dictionary<int, double> MfgRigBonusAttr    { get; init; }
    public required Dictionary<int, double> RxnRigBonusAttr    { get; init; }
    public required Dictionary<int, double> RigLowsecMultAttr  { get; init; }
    public required Dictionary<int, double> RigNullsecMultAttr { get; init; }
    public required Dictionary<int, string> RigCategoryKeys    { get; init; }

    // ── Cost indices ─────────────────────────────────────────────────────────
    public required Dictionary<string, int> SystemIds { get; init; }
    public required Dictionary<int, Dictionary<string, double>> CiLookup { get; init; }

    // ── Prices ───────────────────────────────────────────────────────────────
    public required double                          MarkupFactor    { get; init; }
    public required Dictionary<int, decimal>        UnitCosts       { get; init; }
    /// <summary>What our own purchases paid per unit (AcquisitionCosts), for the items we bought.
    /// Read in place of <see cref="UnitCosts"/> only when a plan asks for acquisition cost.</summary>
    public Dictionary<int, decimal> AcquisitionCosts { get; init; } = [];
    public required Dictionary<int, List<(int Me, decimal PerRun)>> BpcPerRun { get; init; }

    /// <summary>
    /// What hauling a bought material to the build site costs, ISK per m³: the build cost setting
    /// (<see cref="BuildCostService.HaulKey"/>). 0, the default, leaves every price as it is.
    /// </summary>
    public decimal HaulIskPerM3 { get; init; }

    /// <summary>Volume a unit is hauled at, m³: packaged where a type has one. Empty at a rate of 0.</summary>
    public Dictionary<int, double> HaulVolumes { get; init; } = [];

    /// <summary>
    /// What a unit bought at <paramref name="price"/> costs at the build site, hauling included.
    /// ⚠️ For what is bought, never for what is built (its materials already paid) or sold.
    ///
    /// <para>No price stays no price: hauling alone would read as a cost and hide the gap. A
    /// blueprint copy is priced by the run, so a volume per unit does not apply to it.</para>
    /// </summary>
    public decimal Delivered(int typeId, decimal price) =>
        HaulIskPerM3 <= 0m || price <= 0m || MaterialsByBp.ContainsKey(typeId)
            ? price
            : price + (decimal)HaulVolumes.GetValueOrDefault(typeId) * HaulIskPerM3;

    /// <summary>
    /// Blueprints whose only price comes from a contract that has already ended, and when that
    /// was. The plan is still costed with it — a month-old price beats none — but it is
    /// worth saying, because the figure will not move again until somebody lists one.
    /// </summary>
    public required Dictionary<int, DateTimeOffset?> StaleBpcTypes { get; init; }
    public required HashSet<int>                    BoughtSet       { get; init; }
    public required Dictionary<int, PriceOverride>  Overrides       { get; init; }
    public required Dictionary<int, double>         AdjPrices       { get; init; }
    public required Dictionary<int, decimal>        BuildCostLookup { get; init; }

    /// <summary>
    /// Items to cost as BPC purchases even though a BPO exists for them.
    ///
    /// <para>Empty by default, and left empty by the Production Calculator's own screen — there,
    /// including the blueprint is the user's checkbox to tick. The background build-cost pass
    /// fills it with titans, the Keepstar and the Fortizar, whose BPOs cost more than anyone
    /// building one would ever spend, so a stored cost that assumes a free BPO is a stored cost
    /// nobody can build against.</para>
    /// </summary>
    public HashSet<int> AlwaysBpcTypes { get; set; } = [];

    // ── Science: what an invented copy costs ─────────────────────────────────
    // See ScienceCost. Read by the plans that price a T2 copy at its invention and by the park
    // comparison's science lines, so a science job costs the same wherever it is asked about.

    /// <summary>Invention recipes keyed by the blueprint they invent.</summary>
    public required Dictionary<int, Worklist.InventionRecipe> InventionRecipes { get; init; }

    /// <summary>Sources an attempt uses up whole — the T3 relics — rather than one run of a copy.</summary>
    public required HashSet<int>             RelicSources { get; init; }
    public required List<Worklist.Decryptor> Decryptors   { get; init; }

    /// <summary>The Worklist's decryptor choices, by name: what invention is planned with.</summary>
    public required string ShipDecryptor  { get; init; }
    public required string OtherDecryptor { get; init; }

    /// <summary>Lab rig type → its job cost reduction, a fraction.</summary>
    public required Dictionary<int, double>    LabRigCost { get; init; }

    /// <summary>Structure type key, lower case → its job cost multiplier.</summary>
    public required Dictionary<string, double> HullCost   { get; init; }

    /// <summary>Type id → its SDE group. Named rather than anonymous so it can cross a method.</summary>
    public readonly record struct TypeGroup(int TypeId, int GroupId);

    /// <summary>Group id → its category and name.</summary>
    public readonly record struct GroupCat(int GroupId, int CategoryId, string Name);
}
