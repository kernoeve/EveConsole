namespace EveConsole.Services;

/// <summary>
/// Which structure rigs bonus which items.
///
/// ⚠ These rules also exist inside BuildCostService and ProductionCalculatorService as
/// local functions. Those two were deliberately not switched over in the same change that
/// introduced this file — they drive build costing, which cannot be functionally verified
/// without running the app, and a silent error there is worse than the duplication.
///
/// The three copies have already drifted once: the R.A.M. tools / Data Interfaces rule
/// existed in both originals but was missed here at extraction time, so the rig check
/// skipped those jobs until it was restored. Treat "they are identical" as something to
/// re-check, not to assume. If you change a rule here, change it in all three.
/// Consolidating them remains the real fix.
/// </summary>
public static class IndyRigMatching
{
    /// <summary>Group identity needed to classify an item. Mirrors what the SDE
    /// exposes via SdeTypes.GroupId → SdeGroups.</summary>
    public readonly record struct GroupInfo(int GroupId, int CategoryId, string Name);

    /// <summary>Rig type name → the item category key it bonuses. Empty when the rig
    /// isn't an industry rig at all.</summary>
    public static string RigCategoryFromName(string n)
    {
        // ⚠️ XL rigs FIRST, because they are generic where every rule below is specific and
        // none of them names its scope the same way. "Standup XL-Set Ship Manufacturing
        // Efficiency" contains none of "Capital Ship", "Basic Large Ship" or any other phrase
        // below, so it matched nothing at all and a Sotiyo fitted with it read as having no
        // industry rigs — which is what flagged a titan in a supercapital yard as unrigged.
        // Scopes are the SDE's own descriptions, not inference from the names:
        //   Ship                       "any ship"
        //   Structure and Component    "components, Upwell structures, structure modules,
        //                               starbase structures and fuel blocks"
        //   Equipment and Consumable   "ship modules, ship rigs, personal deployables,
        //                               implants and cargo containers" — no ammunition
        //   Laboratory Optimization    "invention, copying and research"
        if (n.Contains("XL-Set Ship Manufacturing"))   return "all_ships";
        if (n.Contains("Structure and Component"))     return "structures_components";
        if (n.Contains("Equipment and Consumable"))    return "modules_equipment";
        if (n.Contains("Laboratory Optimization"))     return "science";
        if (n.Contains("Reprocessing Monitor"))        return "refine_all";

        // Reprocessing rigs first: "Asteroid Ore Grading Processor" would otherwise be caught by
        // nothing, and "Moon Ore" shares no word with the manufacturing names below.
        if (n.Contains("Asteroid Ore Grading"))    return "refine_ore";
        if (n.Contains("Moon Ore Grading"))        return "refine_moon_ore";
        if (n.Contains("Ice Grading"))             return "refine_ice";
        if (n.Contains("Advanced Small Ship"))     return "adv_small_ships";
        if (n.Contains("Basic Small Ship"))        return "small_ships";
        if (n.Contains("Advanced Medium Ship"))    return "adv_medium_ships";
        if (n.Contains("Basic Medium Ship"))       return "medium_ships";
        if (n.Contains("Advanced Large Ship"))     return "adv_large_ships";
        if (n.Contains("Basic Large Ship"))        return "large_ships";
        if (n.Contains("Capital Ship"))            return "capital_ships";
        if (n.Contains("Drone and Fighter"))       return "drones_fighters";
        // Science rigs, before the manufacturing names below. Copy first: "Blueprint Copy Cost
        // Optimization" would otherwise fall through to nothing.
        if (n.Contains("Blueprint Copy"))          return "bp_copying";
        if (n.Contains("Invention"))               return "bp_invention";
        // ⚠️ ME and TE research rigs each bonus their own research only: "L-Set ME Research
        // Optimization" does nothing for a TE job. Filed together, a lab with both counted both
        // on every research job, and research there read 3.6x quicker than it ran.
        if (n.Contains("ME Research"))             return ResearchMe;
        if (n.Contains("TE Research"))             return ResearchTe;
        if (n.Contains("Research"))                return Research;
        if (n.Contains("Equipment"))               return "modules_equipment";
        if (n.Contains("Ammunition"))              return "ammo_charges";
        if (n.Contains("Basic Capital Component")) return "capital_components";
        if (n.Contains("Advanced Component"))      return "adv_components";
        if (n.Contains("Structure"))               return "structure_ammo";
        // Tatara L-Set: one generic rig applies to ALL reaction types — wildcard key.
        // Athanor M-Set: separate rigs per reaction subcategory — specific keys.
        if (n.Contains("L-Set Reactor"))           return "biochemical_reactions";
        if (n.Contains("Biochemical Reactor"))     return "react_bio_gas";
        if (n.Contains("Composite Reactor"))       return "react_composite";
        if (n.Contains("Hybrid Reactor"))          return "react_composite";
        if (n.Contains("Reactor"))                 return "biochemical_reactions";
        return "";
    }

    /// <summary>Item type → the category key whose rig would bonus it. Empty when the
    /// item doesn't fall into any rig-bonusable category.</summary>
    public static string ItemCategoryKey(
        int typeId,
        bool isReaction,
        IReadOnlyDictionary<int, int> typeToGroup,
        IReadOnlyDictionary<int, GroupInfo> groupInfo)
    {
        if (!typeToGroup.TryGetValue(typeId, out var groupId)) return "";

        if (isReaction)
            return groupId switch
            {
                712                      => "react_bio_gas",     // Biochemical Material (gas)
                428                      => "react_biochemical", // Intermediate Materials (moon)
                // 4932 Unrefined Mineral — the eight Unrefined Tritanium/Pyerite/… products.
                // Reaction-produced (verified: every one has a "… Formula" blueprint with
                // activity 'reaction') and bonused by the same composite rig as the rest.
                429 or 974 or 4096 or 4932 => "react_composite", // Composite / Hybrid Polymers
                _                        => "",
            };

        if (!groupInfo.TryGetValue(groupId, out var gc)) return "";

        return (gc.CategoryId, gc.Name) switch
        {
            // ── Category 6: Ships ────────────────────────────────────────────
            (6, "Frigate" or "Destroyer" or "Shuttle" or "Corvette" or "Rookie Ship"
               or "Hauler" or "Mining Barge")                                        => "small_ships",
            // "Special Edition Yachts" is the Victorieux, the Opux pair and the three YC128
            // campaign buses. Cruiser-hulled: every one is 115,000 m³ against a Rupture's
            // 96,000 and a Tempest's 450,000, and the group is uniform, so it classifies whole.
            (6, "Cruiser" or "Battlecruiser" or "Combat Battlecruiser"
               or "Attack Battlecruiser" or "Special Edition Yachts")                => "medium_ships",
            // ⚠️ Freighters and industrial command ships are LARGE here, and jump freighters are
            // ADVANCED large. They are capital-sized to fly and capital-priced to buy, which is
            // why they were filed under capitals, but manufacturing does not care and the rigs
            // say so in CCP's own words:
            //   Basic Large Ship     "battleships, freighters and industrial command ships"
            //   Advanced Large Ship  "Tech 2 battleships and jump freighters"
            //   Capital Ship         "capital ships"
            // Filed as capitals, a freighter job in a large-ship yard read as unrigged and was
            // costed without the bonus it was actually getting.
            (6, "Battleship" or "Freighter" or "Industrial Command Ship")            => "large_ships",
            // SDE group is "Interdictor", not "Interdiction Destroyer"
            (6, "Interceptor" or "Assault Frigate" or "Covert Ops"
               or "Electronic Attack Ship" or "Interdictor" or "Tactical Destroyer"
               or "Logistics Frigate" or "Expedition Frigate"
               or "Stealth Bomber" or "Command Destroyer" or "Exhumer")              => "adv_small_ships",
            // SDE groups are "Force Recon Ship" / "Combat Recon Ship", not "Recon Ship"
            (6, "Heavy Assault Cruiser" or "Force Recon Ship" or "Combat Recon Ship"
               or "Heavy Interdiction Cruiser" or "Logistics" or "Command Ship"
               or "Strategic Cruiser" or "Blockade Runner" or "Deep Space Transport"
               or "Flag Cruiser" or "Expedition Command Ship")                       => "adv_medium_ships",
            (6, "Marauder" or "Black Ops" or "Jump Freighter")                       => "adv_large_ships",
            (6, "Dreadnought" or "Carrier" or "Force Auxiliary" or "Capital Industrial Ship"
               or "Supercarrier" or "Titan" or "Command Carrier" or "Lancer Dreadnought")                     => "capital_ships",

            // ── Other categories ─────────────────────────────────────────────
            (7, _)          => "modules_equipment",

            // ⚠️ Category 66 holds two unlike things and they take DIFFERENT rigs.
            //
            // A structure RIG is bonused by the structure rig, not the equipment one. Measured on
            // a real job: a Standup L-Set Reprocessing Monitor II built in a Raitaru fitted with
            // nothing but Structure Manufacturing ME II and TE II came out at 0.3845 of base after
            // TE and skills, against 0.85 for the Raitaru's role alone. A rig was applied, and a
            // structure rig is the only kind fitted there.
            //
            // Every rig group in the category is named "... Rig <size> - ...", and no module,
            // weapon or service-module group contains " Rig " — so the name separates them
            // cleanly where the category cannot.
            (66, var n) when n.Contains(" Rig ")                                     => "structure_ammo",

            // The rest of category 66: service modules, weapons, fitting modules. Built at
            // engineering complexes like equipment.
            (66, _)         => "modules_equipment",
            // T3 subsystems — Loki/Tengu/Legion/Proteus. Previously unmapped, so every
            // subsystem threw "cannot be assigned to a structure" and lost its chain cost.
            (32, _)         => "modules_equipment",
            // Implants and boosters (20), starbase structures and POS modules (23), and
            // sovereignty / infrastructure hub upgrades (39). Each of these categories
            // holds nothing but its own kind, so matching the whole category is safe.
            (20, _)         => "modules_equipment",
            (23, _)         => "modules_equipment",
            (39, _)         => "modules_equipment",
            // Special Edition Assets. One manufacturable member in the whole category — the
            // Deactivated Station Key Pass — so there is nothing else a category rule can catch.
            (63, _)         => "modules_equipment",
            // Sovereignty Structures (40) and Orbitals (46) are built like structures and take
            // the structure rig. Checked against the SDE rather than assumed: category 40 has
            // three manufacturable members (Territorial Claim Unit, Sovereignty Blockade Unit,
            // Sovereignty Hub) and category 46 has two (Customs Office Gantry, Orbital Skyhook).
            // All five are structures, so neither category can catch anything of another kind.
            (40, _)         => "structure_ammo",
            (46, _)         => "structure_ammo",
            // Category 2 (Celestial) is a junk drawer — planets, suns, wrecks, wormholes,
            // 1,697 non-interactable objects. Only its container groups are manufacturable,
            // so match those by name rather than blanketing the category and quietly
            // classifying anything CCP makes buildable there in future.
            (2, var celestial) when celestial.Contains("Container") => "modules_equipment",
            // Mutaplasmids. Matched by group rather than category — category 17 also holds
            // fuel blocks and capital components, which have their own rigs below. Only
            // mutaplasmids with a blueprint ever reach here, so the "manufacturable ones"
            // qualifier takes care of itself.
            (17, "Mutaplasmids")                                    => "modules_equipment",
            // Abyssal, jump and warp matrix filaments. Four groups all named "… Filaments";
            // the other filament groups in category 17 have no manufacturable members, so
            // the name match cannot reach them.
            (17, var fil) when fil.Contains("Filament")             => "modules_equipment",
            // Individually classified. These sit in category 17's junk-drawer groups —
            // "Miscellaneous" runs to thousands of unrelated items and "Commodities" mixes
            // industry inputs with trinkets — so the type id is the only thing precise
            // enough to match on.
            _ when typeId is 76203 or 76204 or 29226 or 76375       => "structure_ammo",
            //     76203 Stellar Transmuter Datacore, 76204 Transport Relay Datacore,
            //     29226 Basic Robotics, 76375 Mutadaptive Construction Component (a
            //     Triglavian part "to build structures of various sizes", filed in Miscellaneous)
            _ when typeId == 3585                                   => "modules_equipment",
            //     3585 Mangled Sansha Data Analyzer
            _ when typeId == 29202                                  => "ammo_charges",
            //     29202 Modified Augumene Antidote
            _ when typeId is >= 88172 and <= 88177                  => "adv_components",
            //     88172-88177 Narrow/Mid/Wideband Emission Amplifiers and Limiters.
            //     A contiguous block holding exactly those six and nothing else.
            (8, _)          => "ammo_charges",
            (18, _) or (87, _)                                                       => "drones_fighters",
            _ when groupId == 1136                                                   => "structure_ammo", // Fuel Blocks
            // Group 873 "Capital Construction Components" — Capital Propulsion Engine,
            // Armor Plates and the rest of the T1 capital parts, covered by the
            // "Basic Capital Component" rig. They sit in category 17 (Commodity), so
            // the old `CategoryId == 4` guard matched no group at all and every one
            // fell through to the generic Component rule below.
            //
            // "Advanced" is excluded on purpose: group 913 "Advanced Capital
            // Construction Components" is bonused by the "Advanced Component" rig,
            // not the capital one, so it belongs in adv_components with group 334.
            _ when gc.Name.Contains("Capital") && gc.Name.Contains("Component")
                                               && !gc.Name.Contains("Advanced")       => "capital_components",
            // Group 536 "Structure Components" before the generic Component match, which would
            // otherwise claim it on the group name alone and cost a Structure Reprocessing Plant
            // with the advanced-component rig. Structures and their parts share a rig family —
            // the XL is named "Structure and Component Manufacturing Efficiency" outright.
            _ when groupId == 536                                                    => "structure_ammo",
            _ when gc.Name.Contains("Component")                                     => "adv_components",
            // ⚠️ Personal deployables (22) — mobile depots, tractor units, cyno inhibitors, warp
            // disruptors — take the EQUIPMENT rig, not the structure one. Every equipment rig, M
            // to XL, names "ship modules, ship rigs, personal deployables, implants and cargo
            // containers"; the structure rigs name structures, their modules and rigs, starbase
            // structures and fuel blocks, and no deployable. Filed with structures, a tractor
            // unit was sent to the structure yard, and its blueprint hauled there to match.
            _ when gc.CategoryId == 22                                               => "modules_equipment",
            _ when gc.CategoryId == 65                                               => "structure_ammo",
            // R.A.M. tools and Data Interfaces are built at standard facilities. This rule
            // was present in both other copies but missing here, so the rig check treated
            // those jobs as uncheckable rather than comparing them against the equipment
            // rig. See the header note on divergence.
            (17, "Tool" or "Data Interfaces")                                        => "modules_equipment",
            _                                                                        => "",
        };
    }

    /// <summary>Does a rig fitted for <paramref name="rigCategory"/> bonus an item in
    /// <paramref name="itemCategory"/>? Straight equality, except that the Tatara's
    /// generic reactor rig covers every reaction subcategory.</summary>
    /// <summary>Research as a structure's category, and the ME and TE research jobs (and rigs)
    /// within it.</summary>
    public const string Research   = "bp_research";
    public const string ResearchMe = "bp_research_me";
    public const string ResearchTe = "bp_research_te";

    /// <summary>The structure category a job's category falls under: ME and TE research are
    /// both done in the park's research structure.</summary>
    public static string StructureCategory(string itemCategory) =>
        itemCategory is ResearchMe or ResearchTe ? Research : itemCategory;

    public static bool RigApplies(string rigCategory, string itemCategory)
    {
        if (string.IsNullOrEmpty(rigCategory) || string.IsNullOrEmpty(itemCategory)) return false;
        if (rigCategory == itemCategory) return true;

        // The wildcard keys. Each stands for a rig whose bonus is written in terms of a whole
        // family, so it can never equal the specific key an item classifies to.
        return rigCategory switch
        {
            "biochemical_reactions" => itemCategory.StartsWith("react_", StringComparison.Ordinal),
            "all_ships"             => itemCategory is "small_ships"     or "medium_ships"
                                                    or "large_ships"     or "adv_small_ships"
                                                    or "adv_medium_ships" or "adv_large_ships"
                                                    or "capital_ships",
            "structures_components" => itemCategory is "structure_ammo" or "capital_components"
                                                    or "adv_components",
            "science"               => itemCategory.StartsWith("bp_", StringComparison.Ordinal),
            // A research rig answers "does this lab research?" (the structure's category), and
            // its own kind of research job; never the other kind.
            ResearchMe or ResearchTe => itemCategory == Research,
            Research                => itemCategory is ResearchMe or ResearchTe,
            "refine_all"            => itemCategory.StartsWith("refine_", StringComparison.Ordinal),
            _                       => false,
        };
    }

    /// <summary>ESI industry activity IDs.</summary>
    public static class Activity
    {
        public const int Manufacturing = 1;
        public const int Researching   = 3;   // time efficiency
        public const int ResearchingMe = 4;   // material efficiency
        public const int Copying       = 5;
        public const int Invention     = 8;
        public const int Reactions     = 9;
    }

    /// <summary>
    /// Only manufacturing and reactions are bonused by the ME rigs this check knows
    /// about. Research, copying and invention use different rigs entirely, so a job of
    /// those kinds is not something to flag as "unrigged" here — that would be a false
    /// alarm rather than a finding.
    /// </summary>
    public static bool IsRigCheckable(int activityId) =>
        activityId is Activity.Manufacturing or Activity.Reactions;
}
