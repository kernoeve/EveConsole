using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>The kinds of work a park sends to one of its structures: the key a park saves, and the words shown.</summary>
public static class IndyCategories
{
    public static readonly IReadOnlyList<(string Key, string Label)> All =
    [
        // Manufacturing
        ("large_ships",        IndustryText.CategoryLargeShips),
        ("medium_ships",       IndustryText.CategoryMediumShips),
        ("small_ships",        IndustryText.CategorySmallShips),
        ("capital_ships",      IndustryText.CategoryCapitalShips),
        ("adv_large_ships",    IndustryText.CategoryAdvLargeShips),
        ("adv_medium_ships",   IndustryText.CategoryAdvMediumShips),
        ("adv_small_ships",    IndustryText.CategoryAdvSmallShips),
        ("capital_components", IndustryText.CategoryCapitalComponents),
        ("adv_components",     IndustryText.CategoryAdvComponents),
        ("cap_adv_components", IndustryText.CategoryCapAdvComponents),
        ("drones_fighters",    IndustryText.CategoryDronesFighters),
        ("ammo_charges",       IndustryText.CategoryAmmoCharges),
        ("modules_equipment",  IndustryText.CategoryModulesEquipment),
        // Named for what it actually routes: structures, their components, deployables and fuel
        // blocks. It never carried ammo — that is "Ammo and Charges" above — and the old label
        // had players assigning it as though it did.
        ("structure_ammo",     IndustryText.CategoryStructuresFuel),
        // Reactions
        ("react_composite",    IndustryText.CategoryCompositeReactions),
        ("react_biochemical",  IndustryText.CategoryMoonReactions),
        ("react_bio_gas",      IndustryText.CategoryBioGasReactions),
        // "react_structure" was listed here and nothing ever mapped to it — no rig, no item, in
        // any of the three matchers. A facility assigned to it received no work, and its name
        // read like the home for structures, so it drew the assignment that belonged above.
        // Science. Separate entries rather than one "science" row because they are separately
        // rigged and usually separately housed — a copy farm and an invention structure are
        // rigged differently, and a park that could only name one would send work to the wrong
        // facility.
        ("bp_research",        IndustryText.CategoryBpResearch),
        ("bp_copying",         IndustryText.CategoryBpCopying),
        ("bp_invention",       IndustryText.CategoryBpInvention),
        // Reprocessing. Split three ways because the rigs are: there is an Asteroid Ore, a Moon
        // Ore and an Ice Grading Processor, and a refinery carrying two of the three refines the
        // third at no bonus. A park that could name only one facility would route ore to a
        // structure rigged for ice.
        //
        // Gas is the odd one out and has no rig at all — compressed gas decompresses one for one
        // at any refinery. It is listed so the park can still say where that happens, since the
        // hauling has to be aimed somewhere.
        ("refine_ore",         IndustryText.CategoryRefineOre),
        ("refine_moon_ore",    IndustryText.CategoryRefineMoonOre),
        ("refine_ice",         IndustryText.CategoryRefineIce),
        ("decompress_gas",     IndustryText.CategoryDecompressGas),
    ];

    /// <summary>
    /// The old single reprocessing key, still honoured when none of the four specific ones is
    /// assigned. Parks built before the split named one facility for all of it, and that answer
    /// is still better than none.
    /// </summary>
    public const string LegacyReprocessingKey = "reprocessing";
}
