using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services.Fitting;

namespace EveConsole.Tools.FittingCheck;

/// <summary>
/// The made-up game data the fitting engine works on. Attributes and effects carry the names the
/// engine looks them up by (as the game's own data names them); every type, group and value is
/// invented, chosen so the figures in the checks can be worked by hand.
///
/// <para>A few ids are the game's own because the app reads them by id: mass, capacity, volume,
/// radius, skill level and the first required-skill attribute; the slot effects and rig size,
/// which the structure fitting picker filters on; the character type; the "Ship Modifiers" group
/// tactical modes live in; and the two skills that make a harvester an ice one.</para>
/// </summary>
internal static class Sde
{
    // ── Categories (the game's numbering, which the engine reads) and made-up groups ─────────
    public const int CatOwner = 1, CatMaterial = 4, CatShip = 6, CatModule = 7, CatCharge = 8, CatSkill = 16, CatDrone = 18,
        CatImplant = 20, CatSubsystem = 32, CatStructure = 65, CatStructureModule = 66, CatFighter = 87;

    public const int GCruiser = 970_010, GStrategic = 970_011, GCarrier = 970_012, GDestroyer = 970_013, GCitadel = 970_014;
    public const int GSkills = 970_016, GGun = 970_030, GLauncher = 970_031, GSmart = 970_032, GHardener = 970_040, GProp = 970_041;
    public const int GBooster = 970_042, GEwar = 970_043, GRemote = 970_044, GMiner = 970_045, GStrike = 970_046, GBurst = 970_047;
    public const int GLow = 970_050, GRig = 970_060, GStructureModule = 970_066, GSub = 970_070, GAmmo = 970_080, GMissile = 970_081;
    public const int GCapCharge = 970_082, GPaste = 970_083, GDrone = 970_090, GFighter = 970_095, GImplant = 970_097;
    public const int GMaterial = 970_099, GModes = DogmaData.GroupShipModifiers, GCloak = 330;

    // ── Types ────────────────────────────────────────────────────────────────────────────────
    public const int Character = DogmaEngine.CharacterTypeId;
    public const int Hull = 970_100, Strategic = 970_110, Carrier = 970_120, Destroyer = 970_130, Citadel = 970_140, Unpublished = 970_150;
    public const int DefenseMode = 970_131, SharpMode = 970_132, OtherMode = 970_133;
    public const int SkGunnery = 970_200, SkMissiles = 970_201, SkDrones = 970_202, SkNav = 970_203, SkIce = 16281;

    public const int Gun = 970_300, Launcher = 970_301, Smartbomb = 970_302, Restricted = 970_303, Miner = 970_430, IceMiner = 970_431, GasMiner = 970_432;
    public const int Hardener = 970_400, Afterburner = 970_401, Mwd = 970_402, ShieldBooster = 970_403, AncillaryBooster = 970_404, CapBooster = 970_405;
    public const int Web = 970_410, Point = 970_411, Neut = 970_412, Nos = 970_413, Ecm = 970_414, Damp = 970_415, Td = 970_416, Gd = 970_417;
    public const int Painter = 970_418, BurstJammer = 970_419;
    public const int RemoteShield = 970_420, RemoteArmor = 970_421, AncillaryRemoteArmor = 970_422, RemoteHull = 970_423, CapTransmitter = 970_424;
    public const int Lance = 970_440, OldDoomsday = 970_441, Mjd = 970_442, Wdfg = 970_443, Entosis = 970_444, BreachControl = 970_445, Cloak = 970_446, Burst = 970_450, Portal = 970_447;
    public const int HeatSink = 970_500, Plate = 970_501, Eanm = 970_502, ArmorRepairer = 970_503, AncillaryArmorRepairer = 970_504;
    public const int HullRepairer = 970_505, Rah = 970_506, Oddity = 970_507, HullEnergizer = 970_508, NoSlot = 970_510;
    public const int Rig = 970_600, LargeRig = 970_601;
    public const int StructureLauncher = 970_660, StructureRig = 970_661, StructureRigWrongSize = 970_662, StructureService = 970_663;
    public const int SubA = 970_700, SubB = 970_701, SubA2 = 970_702, SubOther = 970_703, SubHidden = 970_704;
    public const int Slug = 970_800, SlugLarge = 970_801, SlugFat = 970_802, Crystal = 970_803;
    public const int Missile = 970_810, Bomb = 970_811, Pod = 970_812, CapCharge = 970_820, Paste = 970_830;
    public const int Drone = 970_900, MiningDrone = 970_901, LogiDrone = 970_902, WebDrone = 970_903;
    public const int Fighter = 970_950, HeavyFighter = 970_951;
    public const int Implant = 970_970, Booster = 970_971, Ore = 970_990;

    /// <summary>The fleet buffs (dbuffs) the burst and the checks use.</summary>
    public const int BuffResist = 10, BuffShield = 11, BuffRof = 12, BuffBroken = 13;

    /// <summary>Fighter abilities as the game's tables list them.</summary>
    public const int AbilityPulse = 1, AbilityBurn = 2, AbilityRockets = 3;

    // ── Building ─────────────────────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, int> AttrIds = new()
    {
        ["mass"] = DogmaData.AttrMass, ["capacity"] = DogmaData.AttrCapacity, ["volume"] = DogmaData.AttrVolume,
        ["radius"] = DogmaData.AttrRadius, ["skillLevel"] = DogmaData.AttrSkillLevel, ["requiredSkill1"] = 182,
        ["rigSize"] = 1547,
    };
    private static readonly Dictionary<string, int> EffectIds = new()
    {
        ["hiPower"] = 12, ["loPower"] = 11, ["medPower"] = 13, ["rigSlot"] = 2663, ["serviceSlot"] = 6306, ["subSystem"] = 3772,
    };

    /// <summary>Attributes whose modifiers are penalized when they stack: resistances, damage,
    /// speed and signature, as the game marks them.</summary>
    private static readonly HashSet<string> NotStackable =
    [
        "shieldEmDamageResonance", "shieldThermalDamageResonance", "shieldKineticDamageResonance", "shieldExplosiveDamageResonance",
        "armorEmDamageResonance", "armorThermalDamageResonance", "armorKineticDamageResonance", "armorExplosiveDamageResonance",
        "emDamageResonance", "thermalDamageResonance", "kineticDamageResonance", "explosiveDamageResonance",
        "damageMultiplier", "maxVelocity", "signatureRadius", "speed",
    ];

    /// <summary>Defaults other than zero.</summary>
    private static readonly Dictionary<string, double> Defaults = new()
    {
        ["shieldEmDamageResonance"] = 1, ["shieldThermalDamageResonance"] = 1, ["shieldKineticDamageResonance"] = 1, ["shieldExplosiveDamageResonance"] = 1,
        ["armorEmDamageResonance"] = 1, ["armorThermalDamageResonance"] = 1, ["armorKineticDamageResonance"] = 1, ["armorExplosiveDamageResonance"] = 1,
        ["emDamageResonance"] = 1, ["thermalDamageResonance"] = 1, ["kineticDamageResonance"] = 1, ["explosiveDamageResonance"] = 1,
        ["hullEmDamageResonance"] = 1, ["hullThermalDamageResonance"] = 1, ["hullKineticDamageResonance"] = 1, ["hullExplosiveDamageResonance"] = 1,
        ["damageMultiplier"] = 1, ["remoteRepairImpedance"] = 1, ["remoteCapacitorImpedance"] = 1, ["maxVelocityMultiplier"] = 1,
        ["missileDamageMultiplier"] = 1, ["chargeRate"] = 1, ["warpSpeedMultiplier"] = 1,
    };

    private static int _nextAttr = 970_000, _nextEffect = 970_000;

    private static AppDbContext _db = null!;

    public static int A(string name)
    {
        if (AttrIds.TryGetValue(name, out var id)) return id;
        AttrIds[name] = id = _nextAttr++;
        return id;
    }

    private static readonly HashSet<string> Written = [];

    private static void Attribute(string name, int? min = null, int? max = null)
    {
        if (!Written.Add(name)) return;
        _db.SdeDogmaAttributes.Add(new SdeDogmaAttribute
        {
            AttributeId = A(name), Name = name, DisplayName = name, DefaultValue = Defaults.GetValueOrDefault(name),
            Stackable = !NotStackable.Contains(name), HighIsGood = true, Published = true, MinAttributeId = min, MaxAttributeId = max,
        });
    }

    public static int E(string name) => EffectIds[name];

    /// <summary>One modifier of an effect: what it changes, on which domain, how, by which attribute.</summary>
    private sealed record Mod(string Func, string Domain, int Op, string Modified, string Modifying, int? Group = null, int? Skill = null);

    private static int Effect(string name, int category, string? duration = null, string? discharge = null,
        string? range = null, string? falloff = null, Mod[]? mods = null)
    {
        if (EffectIds.TryGetValue(name, out var existing) && Written.Contains("fx:" + name)) return existing;
        Written.Add("fx:" + name);
        var id = EffectIds.TryGetValue(name, out var fixedId) ? fixedId : EffectIds[name] = _nextEffect++;
        foreach (var a in new[] { duration, discharge, range, falloff }.OfType<string>()) Attribute(a);
        _db.SdeDogmaEffects.Add(new SdeDogmaEffect
        {
            EffectId = id, Name = name, DisplayName = name, EffectCategory = category,
            DurationAttributeId = duration is null ? null : A(duration), DischargeAttributeId = discharge is null ? null : A(discharge),
            RangeAttributeId = range is null ? null : A(range), FalloffAttributeId = falloff is null ? null : A(falloff),
        });
        mods ??= [];
        for (var i = 0; i < mods.Length; i++)
        {
            Attribute(mods[i].Modified);
            Attribute(mods[i].Modifying);
            _db.SdeDogmaEffectModifiers.Add(new SdeDogmaEffectModifier
            {
                EffectId = id, Ordinal = i, Func = mods[i].Func, Domain = mods[i].Domain, Operation = mods[i].Op,
                ModifiedAttributeId = A(mods[i].Modified), ModifyingAttributeId = A(mods[i].Modifying),
                GroupId = mods[i].Group, SkillTypeId = mods[i].Skill,
            });
        }
        return id;
    }

    private static void Group(int id, int category, string name, bool published = true) =>
        _db.SdeGroups.Add(new SdeGroup { GroupId = id, CategoryId = category, Name = name, Published = published });

    /// <summary>A type: its row, its dogma attributes and its effects, the first effect given as
    /// <paramref name="defaultEffect"/> marked as the one it cycles.</summary>
    private static void Type(int id, int group, string name, (string Attr, double Value)[] attrs, string[]? effects = null,
        string? defaultEffect = null, double mass = 0, double capacity = 0, double volume = 0, bool published = true, int? market = null)
    {
        _db.SdeTypes.Add(new SdeType
        {
            TypeId = id, GroupId = group, Name = name, Published = published, PortionSize = 1,
            Mass = mass, Capacity = capacity, Volume = volume, MarketGroupId = market,
        });
        foreach (var (attr, value) in attrs)
        {
            Attribute(attr);
            _db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = id, AttributeId = A(attr), Value = value });
        }
        foreach (var fx in effects ?? [])
            _db.SdeTypeDogmaEffects.Add(new SdeTypeDogmaEffect { TypeId = id, EffectId = EffectIds[fx], IsDefault = fx == defaultEffect });
    }

    private const int Passive = 0, Active = 1, Targeted = 2, Online = 4, Overload = 5;
    private const int PreAssign = -1, PreMul = 0, PreDiv = 1, ModAdd = 2, ModSub = 3, PostMul = 4, PostDiv = 5, PostPercent = 6, PostAssign = 7;

    // ── The data ─────────────────────────────────────────────────────────────────────────────

    public static void Seed(AppDbContext db)
    {
        _db = db;
        db.SdeBuildInfos.Add(new SdeBuildInfo { Id = 1, BuildNumber = 4242, ReleaseDate = DateTimeOffset.UtcNow, ImportedAt = DateTimeOffset.UtcNow });

        foreach (var (id, name) in new[] { (CatOwner, "Owner"), (CatMaterial, "Material"), (CatShip, "Ship"), (CatModule, "Module"),
                     (CatCharge, "Charge"), (CatSkill, "Skill"), (CatDrone, "Drone"), (CatImplant, "Implant"), (CatSubsystem, "Subsystem"),
                     (CatStructure, "Structure"), (CatStructureModule, "Structure Module"), (CatFighter, "Fighter") })
            db.SdeCategories.Add(new SdeCategory { CategoryId = id, Name = name, Published = true });
        db.SdeMarketGroups.AddRange(
            new SdeMarketGroup { MarketGroupId = 970_001, Name = "Test Ship Equipment", Description = "made up" },
            new SdeMarketGroup { MarketGroupId = 970_002, ParentGroupId = 970_001, Name = "Test Turrets", Description = "made up", HasTypes = true });

        Group(1, CatOwner, "Character", published: false);
        Group(GCruiser, CatShip, "Test Cruiser"); Group(GStrategic, CatShip, "Test Strategic Cruiser"); Group(GCarrier, CatShip, "Test Carrier");
        Group(GDestroyer, CatShip, "Test Tactical Destroyer"); Group(GCitadel, CatStructure, "Test Citadel"); Group(GModes, CatShip, "Ship Modifiers");
        Group(GSkills, CatSkill, "Test Skills");
        Group(GGun, CatModule, "Test Turret"); Group(GLauncher, CatModule, "Test Launcher"); Group(GSmart, CatModule, "Test Smart Bomb");
        Group(GHardener, CatModule, "Test Shield Hardener"); Group(GProp, CatModule, "Test Propulsion Module"); Group(GBooster, CatModule, "Test Shield Booster");
        Group(GEwar, CatModule, "Test Electronic Warfare"); Group(GRemote, CatModule, "Test Remote Repairer"); Group(GMiner, CatModule, "Test Mining Laser");
        Group(GStrike, CatModule, "Test Superweapon"); Group(GBurst, CatModule, "Test Command Burst"); Group(GLow, CatModule, "Test Low Slot Module");
        Group(GRig, CatModule, "Test Rig"); Group(GCloak, CatModule, "Cloaking Device"); Group(GStructureModule, CatStructureModule, "Test Structure Module");
        Group(GSub, CatSubsystem, "Test Subsystem"); Group(GAmmo, CatCharge, "Test Hybrid Charge"); Group(GMissile, CatCharge, "Test Missile");
        Group(GCapCharge, CatCharge, "Test Capacitor Booster Charge"); Group(GPaste, CatCharge, "Test Nanite Paste");
        Group(GDrone, CatDrone, "Test Combat Drone"); Group(GFighter, CatFighter, "Test Fighter"); Group(GImplant, CatImplant, "Test Implant");
        Group(GMaterial, CatMaterial, "Test Mineral");

        // A clamped attribute and its limits: the value never goes above the one or below the other.
        Attribute("testCap");
        Attribute("testFloor");
        Attribute("testClamped", max: A("testCap"));
        Attribute("testFloored", min: A("testFloor"));

        Effects();
        Ships();
        Skills();
        HighSlots();
        MidSlots();
        LowSlots();
        RigsAndSubsystems();
        Charges();
        DronesAndFighters();
        Others();
        Buffs();
        // The attributes the type rows carry, and every attribute with a default of its own.
        foreach (var name in new[] { "volume", "capacity", "radius", "skillLevel", "requiredSkill1", "emDamage", "thermalDamage", "kineticDamage", "explosiveDamage" }.Concat(Defaults.Keys))
            Attribute(name);
        Attribute("warpScrambleStatus");
        Attribute("maxVelocityMultiplier");
        Attribute("canFitShipGroup01");
        Attribute("canFitShipType1");
        Attribute("crystalVolatilityChance");
        Attribute("capacitorNeed");
        Attribute("chargeSize");
        Attribute("chargeGroup1");
        Attribute("fitsToShipType");
        Attribute("subSystemSlot");
        Attribute("maxGroupFitted");
        Attribute("maxTypeFitted");
        Attribute("boosterness");
        foreach (var n in new[] { "fighterSquadronIsSupport", "fighterSquadronIsStandupLight", "fighterSquadronIsStandupSupport", "fighterSquadronIsStandupHeavy" })
            Attribute(n);

        // A German name, as the game client's other languages give them.
        db.SdeNames.Add(new SdeName { Kind = SdeNameKind.Type, Id = Gun, Lang = "de", Name = "Testschienenkanone" });
    }

    private static void Effects()
    {
        foreach (var slot in new[] { "hiPower", "medPower", "loPower", "rigSlot", "subSystem", "serviceSlot" })
            Effect(slot, Passive);
        Effect("online", Active);   // filed as active, as the game files it, with no duration: never a cycling effect
        Effect("turretFitted", Passive);
        Effect("launcherFitted", Passive);
        Effect("skillEffect", Passive);
        Effect("targetAttack", Targeted, duration: "speed");
        Effect("useMissiles", Active, duration: "speed");
        Effect("empWave", Active, duration: "duration", discharge: "capacitorNeed");
        Effect("testShieldHardening", Active, duration: "duration", discharge: "capacitorNeed",
            mods: [new Mod("ItemModifier", "shipID", PostPercent, "shieldKineticDamageResonance", "kineticDamageResistanceBonus")]);
        Effect("moduleBonusAfterburner", Active, duration: "duration", discharge: "capacitorNeed");
        Effect("moduleBonusMicrowarpdrive", Active, duration: "duration", discharge: "capacitorNeed");
        Effect("testOverloadSpeed", Overload, mods: [new Mod("ItemModifier", "itemID", PostPercent, "speedFactor", "overloadSpeedFactorBonus")]);
        Effect("shieldBoosting", Active, duration: "duration", discharge: "capacitorNeed");
        Effect("fueledShieldBoosting", Active, duration: "duration");
        Effect("powerBooster", Active, duration: "duration");
        Effect("remoteWebifierFalloff", Targeted, duration: "duration", range: "maxRange", falloff: "falloffEffectiveness");
        Effect("remoteWebifierEntity", Targeted, duration: "duration", range: "maxRange");
        Effect("warpDisrupt", Targeted, duration: "duration", range: "maxRange");
        Effect("energyNeutralizerFalloff", Targeted, duration: "duration", discharge: "capacitorNeed", range: "maxRange", falloff: "falloffEffectiveness");
        Effect("energyNosferatuFalloff", Targeted, duration: "duration", range: "maxRange");
        Effect("remoteECMFalloff", Targeted, duration: "duration", range: "maxRange", falloff: "falloffEffectiveness");
        Effect("ECMBurstJammer", Active, duration: "duration");
        Effect("remoteSensorDampFalloff", Targeted, duration: "duration", range: "maxRange");
        Effect("shipModuleTrackingDisruptor", Targeted, duration: "duration", range: "maxRange");
        Effect("shipModuleGuidanceDisruptor", Targeted, duration: "duration", range: "maxRange");
        Effect("remoteTargetPaintFalloff", Targeted, duration: "duration", range: "maxRange");
        Effect("shipModuleRemoteShieldBooster", Targeted, duration: "duration");
        Effect("shipModuleRemoteArmorRepairer", Targeted, duration: "duration");
        Effect("shipModuleAncillaryRemoteArmorRepairer", Targeted, duration: "duration");
        Effect("shipModuleRemoteHullRepairer", Targeted, duration: "duration");
        Effect("shipModuleRemoteCapacitorTransmitter", Targeted, duration: "duration");
        Effect("miningLaser", Targeted, duration: "duration");
        Effect("miningClouds", Targeted, duration: "duration");
        Effect("mining", Targeted, duration: "duration");
        Effect("doomsdayBeamDOT", Targeted, duration: "duration");
        Effect("superWeaponEm", Active, duration: "duration");
        Effect("microJumpDrive", Active, duration: "duration");
        Effect("warpDisruptSphere", Active, duration: "duration");
        Effect("emergencyHullEnergizer", Active, duration: "duration");
        Effect("entosisLink", Targeted, duration: "duration");
        Effect("moduleBonusBreacherPodDamageControl", Active, duration: "duration");
        Effect("cloaking", Active, duration: "duration");
        Effect("jumpPortalGeneration", Active, duration: "duration");
        Effect("moduleBonusWarfareLinkShield", Active, duration: "duration");
        Effect("bombLaunching", Passive);
        Effect("dotMissileLaunching", Passive);
        Effect("shieldBoostAmplifierPassive", Passive);   // carries no modifiers: an effect the engine passes over
        Effect("armorRepair", Active, duration: "duration", discharge: "capacitorNeed");
        Effect("fueledArmorRepair", Active, duration: "duration");
        Effect("structureRepair", Active, duration: "duration");
        Effect("adaptiveArmorHardener", Active, duration: "duration");
        Effect("slotModifier", Passive);
        Effect("hardPointModifierEffect", Passive);
        Effect("missileKineticDmgBonus2", Passive);
        Effect("selfRof", Passive);
        Effect("droneDmgBonus", Passive);
        foreach (var n in new[] { "fighterAbilityAttackM", "fighterAbilityMissiles", "fighterAbilityMicroWarpDrive", "fighterAbilityLaunchBomb", "fighterAbilityKamikaze" })
            Effect(n, Passive, duration: n switch
            {
                "fighterAbilityAttackM" => "fighterAbilityAttackMissileDuration",
                "fighterAbilityMissiles" => "fighterAbilityMissilesDuration",
                "fighterAbilityLaunchBomb" => "fighterAbilityLaunchBombDuration",
                _ => null,
            });

        // Bonuses described by modifiers, as most of the game's are.
        Effect("testSkillLevels", Passive, mods:
        [
            new Mod("ItemModifier", "itemID", PostMul, "rofBonus", "skillLevel"),
            new Mod("ItemModifier", "itemID", PostMul, "damageMultiplierBonus", "skillLevel"),
            new Mod("ItemModifier", "itemID", PostMul, "velocityBonus", "skillLevel"),
        ]);
        Effect("testNavigationSkill", Passive, mods: [new Mod("ItemModifier", "shipID", PostPercent, "maxVelocity", "velocityBonus")]);
        Effect("testHullGunBonus", Passive, mods: [new Mod("LocationRequiredSkillModifier", "shipID", PostPercent, "damageMultiplier", "shipBonusGun", Skill: SkGunnery)]);
        Effect("testHeatSink", Online, mods: [new Mod("LocationRequiredSkillModifier", "shipID", PostMul, "damageMultiplier", "damageMultiplier", Skill: SkGunnery)]);
        Effect("testPlate", Passive, mods:
        [
            new Mod("ItemModifier", "shipID", ModAdd, "armorHP", "armorHPBonusAdd"),
            new Mod("ItemModifier", "shipID", ModAdd, "mass", "massAddition"),
        ]);
        Effect("testArmorHardening", Online, mods:
        [
            new Mod("ItemModifier", "shipID", PostPercent, "armorEmDamageResonance", "emDamageResistanceBonus"),
            new Mod("ItemModifier", "shipID", PostPercent, "armorThermalDamageResonance", "thermalDamageResistanceBonus"),
            new Mod("ItemModifier", "shipID", PostPercent, "armorKineticDamageResonance", "kineticDamageResistanceBonus"),
            new Mod("ItemModifier", "shipID", PostPercent, "armorExplosiveDamageResonance", "explosiveDamageResistanceBonus"),
        ]);
        // Every operation the SDE numbers, once each, on a ship attribute of its own.
        Effect("testOperations", Passive, mods:
        [
            new Mod("ItemModifier", "shipID", ModSub, "hp", "hpReduction"),
            new Mod("ItemModifier", "shipID", PostDiv, "agility", "agilityDivisor"),
            new Mod("ItemModifier", "shipID", PreAssign, "warpSpeedMultiplier", "warpSpeedAssigned"),
            new Mod("ItemModifier", "shipID", PostAssign, "scanResolution", "scanResolutionAssigned"),
            new Mod("ItemModifier", "shipID", PreDiv, "maxTargetRange", "targetRangeDivisor"),
            new Mod("ItemModifier", "shipID", PreMul, "testClamped", "testClampFactor"),
            new Mod("ItemModifier", "shipID", PreMul, "testFloored", "testClampFactor"),
            new Mod("ItemModifier", "targetID", PostPercent, "maxVelocity", "testProjected"),
            new Mod("UnknownModifier", "shipID", PostPercent, "maxVelocity", "testProjected"),
        ]);
        Effect("testRigSpeed", Passive, mods: [new Mod("ItemModifier", "shipID", PostPercent, "maxVelocity", "velocityBonus")]);
        Effect("testImplantSpeed", Passive, mods: [new Mod("ItemModifier", "shipID", PostPercent, "maxVelocity", "velocityBonus")]);
        Effect("testImplantMissiles", Passive, mods: [new Mod("OwnerRequiredSkillModifier", "charID", PostPercent, "kineticDamage", "missileDamageBonus", Skill: SkMissiles)]);
        Effect("testBoosterLocation", Passive, mods: [new Mod("LocationModifier", "charID", PostPercent, "testBoosterSeen", "testBoosterMark")]);
        Effect("testLauncherGroup", Passive, mods: [new Mod("LocationGroupModifier", "shipID", PostPercent, "speed", "launcherSpeedBonus", Group: GLauncher)]);
        Effect("testChargeOnHolder", Passive, mods: [new Mod("ItemModifier", "otherID", PostPercent, "maxRange", "chargeRangeBonus")]);
        Effect("testModeSignature", Passive, mods: [new Mod("ItemModifier", "shipID", PostMul, "signatureRadius", "modeSignatureMultiplier")]);
    }

    private static void Ships()
    {
        Type(Character, 1, "Character", [("maxLockedTargets", 4), ("maxActiveDrones", 5), ("missileDamageMultiplier", 1)], published: false);

        (string, double)[] cruiser =
        [
            ("hiSlots", 4), ("medSlots", 4), ("lowSlots", 3), ("rigSlots", 2), ("cpuOutput", 300), ("powerOutput", 800),
            ("upgradeCapacity", 400), ("turretSlotsLeft", 2), ("launcherSlotsLeft", 1), ("droneCapacity", 50), ("droneBandwidth", 25),
            ("agility", 0.5), ("maxVelocity", 200), ("signatureRadius", 100),
            ("shieldCapacity", 1000), ("armorHP", 800), ("hp", 600),
            ("shieldEmDamageResonance", 1), ("shieldThermalDamageResonance", 0.8), ("shieldKineticDamageResonance", 0.6), ("shieldExplosiveDamageResonance", 0.5),
            ("armorEmDamageResonance", 0.5), ("armorThermalDamageResonance", 0.65), ("armorKineticDamageResonance", 0.75), ("armorExplosiveDamageResonance", 0.9),
            ("emDamageResonance", 0.5), ("thermalDamageResonance", 0.5), ("kineticDamageResonance", 0.5), ("explosiveDamageResonance", 0.5),
            ("capacitorCapacity", 1000), ("rechargeRate", 300_000), ("shieldRechargeRate", 1_000_000), ("maxTargetRange", 50_000),
            ("scanResolution", 250), ("maxLockedTargets", 6), ("warpSpeedMultiplier", 3), ("baseWarpSpeed", 1), ("rigSize", 2),
            ("remoteCapacitorImpedance", 0.5), ("shipBonusGun", 5), ("scanRadarStrength", 10), ("scanLadarStrength", 10),
            ("scanMagnetometricStrength", 10), ("scanGravimetricStrength", 10), ("testClamped", 60), ("testCap", 100), ("testFloored", 4), ("testFloor", 5),
        ];
        Type(Hull, GCruiser, "Testbed Cruiser", cruiser, ["testHullGunBonus"], mass: 10_000_000, capacity: 400, volume: 100_000, market: 970_001);
        Type(Strategic, GStrategic, "Testbed Strategic", [("hiSlots", 0), ("medSlots", 1), ("lowSlots", 1), ("maxSubSystems", 5),
            ("cpuOutput", 400), ("powerOutput", 900), ("shieldCapacity", 500)], mass: 12_000_000, capacity: 300);
        Type(Carrier, GCarrier, "Testbed Carrier", [("hiSlots", 2), ("medSlots", 2), ("lowSlots", 2), ("fighterCapacity", 20_000),
            ("fighterTubes", 3), ("fighterLightSlots", 2), ("fighterHeavySlots", 1), ("fighterSupportSlots", 0), ("shieldCapacity", 50_000)],
            mass: 1_000_000_000, capacity: 1000);
        Type(Destroyer, GDestroyer, "Testbed Destroyer", [("hiSlots", 3), ("medSlots", 3), ("lowSlots", 3), ("signatureRadius", 60)], mass: 2_000_000);
        Type(DefenseMode, GModes, "Testbed Destroyer Defense Mode", [("modeSignatureMultiplier", 0.5)], ["testModeSignature"], published: false);
        Type(SharpMode, GModes, "Testbed Destroyer Sharpshooter Mode", [("modeSignatureMultiplier", 2)], ["testModeSignature"], published: false);
        Type(OtherMode, GModes, "Testbed Other Defense Mode", [("modeSignatureMultiplier", 3)], ["testModeSignature"], published: false);
        Type(Citadel, GCitadel, "Testbed Citadel", [("hiSlots", 2), ("medSlots", 2), ("lowSlots", 1), ("rigSlots", 3), ("serviceSlots", 2),
            ("rigSize", 4), ("shieldCapacity", 1_000_000), ("shieldRechargeRate", 999_999_999_999)]);
        Type(Unpublished, GCruiser, "Testbed Prototype", [("hiSlots", 1)], published: false);
    }

    private static void Skills()
    {
        Type(SkGunnery, GSkills, "Test Gunnery", [("rofBonus", -2)], ["testSkillLevels", "selfRof", "skillEffect"]);
        Type(SkMissiles, GSkills, "Test Missile Operation", [("damageMultiplierBonus", 5)], ["testSkillLevels", "missileKineticDmgBonus2"]);
        Type(SkDrones, GSkills, "Test Drone Operation", [("damageMultiplierBonus", 5)], ["testSkillLevels", "droneDmgBonus"]);
        Type(SkNav, GSkills, "Test Navigation", [("velocityBonus", 5)], ["testSkillLevels", "testNavigationSkill"]);
        Type(SkIce, GSkills, "Test Ice Harvesting", []);
    }

    private static void HighSlots()
    {
        Type(Gun, GGun, "Test Railgun", [("cpu", 30.004), ("power", 150), ("speed", 5000), ("damageMultiplier", 2), ("chargeGroup1", GAmmo),
            ("chargeSize", 1), ("chargeRate", 1), ("reloadTime", 10_000), ("requiredSkill1", SkGunnery), ("maxRange", 20_000)],
            ["hiPower", "turretFitted", "online", "targetAttack"], "targetAttack", capacity: 1, volume: 5, market: 970_002);
        Type(Launcher, GLauncher, "Test Launcher", [("cpu", 40), ("power", 100), ("speed", 10_000), ("reloadTime", 10_000), ("chargeGroup1", GMissile)],
            ["hiPower", "launcherFitted", "online", "useMissiles"], "useMissiles", capacity: 0.5, volume: 5);
        Type(Smartbomb, GSmart, "Test Smartbomb", [("cpu", 10), ("power", 50), ("emDamage", 50), ("duration", 10_000), ("capacitorNeed", 100)],
            ["hiPower", "online", "empWave"], "empWave", volume: 5);
        Type(Restricted, GGun, "Test Carrier Cannon", [("canFitShipGroup01", GCarrier), ("canFitShipType1", Destroyer)], ["hiPower"]);
        Type(Miner, GMiner, "Test Miner", [("miningAmount", 100), ("duration", 60_000), ("miningCritChance", 0.01), ("miningCritBonusYield", 2),
            ("miningWasteProbability", 10), ("miningWastedVolumeMultiplier", 0.5)], ["hiPower", "miningLaser"], "miningLaser");
        Type(IceMiner, GMiner, "Test Ice Harvester", [("miningAmount", 1000), ("duration", 200_000), ("requiredSkill1", SkIce)], ["hiPower", "miningLaser"], "miningLaser");
        Type(GasMiner, GMiner, "Test Gas Scoop", [("miningAmount", 10), ("duration", 30_000)], ["hiPower", "miningClouds"], "miningClouds");
        Type(Lance, GStrike, "Test Lance", [("emDamage", 1000), ("duration", 300_000), ("doomsdayDamageCycleTime", 1000), ("doomsdayDamageDuration", 5000),
            ("doomsdayDamageRadius", 2000), ("doomsdayImmobilityDuration", 30_000), ("speedFactor", -100), ("siegeModeWarpStatus", 1)],
            ["hiPower", "doomsdayBeamDOT"], "doomsdayBeamDOT");
        Type(OldDoomsday, GStrike, "Test Old Doomsday", [("emDamage", 500), ("duration", 600_000)], ["hiPower", "superWeaponEm"], "superWeaponEm");
        Type(Entosis, GStrike, "Test Entosis Link", [("scanRadarStrengthPercent", 100), ("scanLadarStrengthPercent", 100),
            ("scanMagnetometricStrengthPercent", 100), ("scanGravimetricStrengthPercent", 100), ("siegeModeWarpStatus", 1), ("duration", 60_000)],
            ["hiPower", "entosisLink"], "entosisLink");
        Type(Burst, GBurst, "Test Shield Burst", [("warfareBuff1ID", BuffShield), ("warfareBuff1Value", 10), ("warfareBuff2ID", BuffResist),
            ("warfareBuff2Value", -10), ("duration", 60_000)], ["hiPower", "moduleBonusWarfareLinkShield"], "moduleBonusWarfareLinkShield");
        // No effect marked as its default: the one cycling effect it has is taken for it.
        Type(Portal, GStrike, "Test Portal Generator", [("capacitorNeed", 500), ("duration", 30_000)], ["hiPower", "online", "jumpPortalGeneration"]);
        Type(Cloak, GCloak, "Test Cloak", [("duration", 5000)], ["hiPower", "cloaking"], "cloaking");
        Type(RemoteShield, GRemote, "Test Remote Shield Booster", [("shieldBonus", 200), ("duration", 5000)], ["hiPower", "shipModuleRemoteShieldBooster"], "shipModuleRemoteShieldBooster");
        Type(RemoteArmor, GRemote, "Test Remote Armor Repairer", [("armorDamageAmount", 150), ("duration", 5000)], ["hiPower", "shipModuleRemoteArmorRepairer"], "shipModuleRemoteArmorRepairer");
        Type(AncillaryRemoteArmor, GRemote, "Test Ancillary Remote Armor Repairer", [("armorDamageAmount", 100), ("chargedArmorDamageMultiplier", 3),
            ("duration", 5000), ("chargeGroup1", GPaste)], ["hiPower", "shipModuleAncillaryRemoteArmorRepairer"], "shipModuleAncillaryRemoteArmorRepairer", capacity: 0.08);
        Type(RemoteHull, GRemote, "Test Remote Hull Repairer", [("structureDamageAmount", 80), ("duration", 4000)], ["hiPower", "shipModuleRemoteHullRepairer"], "shipModuleRemoteHullRepairer");
        Type(CapTransmitter, GRemote, "Test Capacitor Transmitter", [("powerTransferAmount", 300), ("duration", 5000)], ["hiPower", "shipModuleRemoteCapacitorTransmitter"], "shipModuleRemoteCapacitorTransmitter");
    }

    private static void MidSlots()
    {
        Type(Hardener, GHardener, "Test Shield Hardener", [("cpu", 20), ("power", 1), ("kineticDamageResistanceBonus", -50), ("duration", 10_000),
            ("capacitorNeed", 10), ("maxTypeFitted", 2)], ["medPower", "online", "testShieldHardening"], "testShieldHardening");
        Type(Afterburner, GProp, "Test Afterburner", [("cpu", 25), ("power", 50), ("speedFactor", 100), ("speedBoostFactor", 10_000_000),
            ("massAddition", 5_000_000), ("duration", 10_000), ("capacitorNeed", 20), ("overloadSpeedFactorBonus", 50), ("maxGroupFitted", 1)],
            ["medPower", "online", "moduleBonusAfterburner", "testOverloadSpeed"], "moduleBonusAfterburner");
        Type(Mwd, GProp, "Test Microwarpdrive", [("cpu", 25), ("power", 150), ("speedFactor", 500), ("speedBoostFactor", 10_000_000),
            ("massAddition", 5_000_000), ("signatureRadiusBonus", 500), ("duration", 10_000), ("capacitorNeed", 100), ("maxGroupFitted", 1)],
            ["medPower", "online", "moduleBonusMicrowarpdrive"], "moduleBonusMicrowarpdrive");
        Type(ShieldBooster, GBooster, "Test Shield Booster", [("shieldBonus", 100), ("duration", 5000), ("capacitorNeed", 50)],
            ["medPower", "online", "shieldBoosting"], "shieldBoosting");
        Type(AncillaryBooster, GBooster, "Test Ancillary Shield Booster", [("shieldBonus", 150), ("duration", 5000), ("chargeGroup1", GCapCharge),
            ("reloadTime", 60_000)], ["medPower", "online", "fueledShieldBoosting"], "fueledShieldBoosting", capacity: 10);
        Type(CapBooster, GBooster, "Test Capacitor Booster", [("duration", 10_000), ("chargeGroup1", GCapCharge), ("reloadTime", 10_000)],
            ["medPower", "online", "powerBooster"], "powerBooster", capacity: 10);
        Type(Web, GEwar, "Test Webifier", [("speedFactor", -60), ("maxRange", 10_000), ("falloffEffectiveness", 5000), ("duration", 5000)],
            ["medPower", "remoteWebifierFalloff"], "remoteWebifierFalloff");
        Type(Point, GEwar, "Test Disruptor", [("warpScrambleStrength", 1), ("maxRange", 20_000), ("duration", 5000)], ["medPower", "warpDisrupt"], "warpDisrupt");
        Type(Neut, GEwar, "Test Neutralizer", [("energyNeutralizerAmount", 100), ("duration", 10_000), ("maxRange", 15_000), ("capacitorNeed", 50)],
            ["hiPower", "energyNeutralizerFalloff"], "energyNeutralizerFalloff");
        Type(Nos, GEwar, "Test Nosferatu", [("powerTransferAmount", 20), ("duration", 5000), ("maxRange", 8000)], ["hiPower", "energyNosferatuFalloff"], "energyNosferatuFalloff");
        Type(Ecm, GEwar, "Test Jammer", [("scanRadarStrengthBonus", 3), ("scanLadarStrengthBonus", 2), ("scanMagnetometricStrengthBonus", 1),
            ("scanGravimetricStrengthBonus", 0.5), ("duration", 20_000), ("maxRange", 30_000), ("falloffEffectiveness", 10_000)], ["medPower", "remoteECMFalloff"], "remoteECMFalloff");
        Type(BurstJammer, GEwar, "Test Burst Jammer", [("ecmBurstRange", 6000), ("duration", 30_000), ("scanRadarStrengthBonus", 1)], ["medPower", "ECMBurstJammer"], "ECMBurstJammer");
        Type(Damp, GEwar, "Test Dampener", [("maxTargetRangeBonus", -30), ("scanResolutionBonus", -20), ("duration", 5000), ("maxRange", 40_000)],
            ["medPower", "remoteSensorDampFalloff"], "remoteSensorDampFalloff");
        Type(Td, GEwar, "Test Tracking Disruptor", [("maxRangeBonus", -10), ("falloffBonus", -11), ("trackingSpeedBonus", -12), ("duration", 5000)],
            ["medPower", "shipModuleTrackingDisruptor"], "shipModuleTrackingDisruptor");
        Type(Gd, GEwar, "Test Guidance Disruptor", [("missileVelocityBonus", -1), ("explosionDelayBonus", -2), ("aoeVelocityBonus", -3),
            ("aoeCloudSizeBonus", 4), ("duration", 5000)], ["medPower", "shipModuleGuidanceDisruptor"], "shipModuleGuidanceDisruptor");
        Type(Painter, GEwar, "Test Painter", [("signatureRadiusBonus", 25), ("duration", 5000)], ["medPower", "remoteTargetPaintFalloff"], "remoteTargetPaintFalloff");
        Type(Mjd, GProp, "Test Micro Jump Drive", [("signatureRadiusBonusPercent", 500), ("duration", 12_000)], ["medPower", "microJumpDrive"], "microJumpDrive");
        Type(Wdfg, GEwar, "Test Field Generator", [("signatureRadiusBonus", 100), ("disallowAssistance", 1), ("massBonusPercentage", 10),
            ("speedFactorBonus", -50), ("speedBoostFactorBonus", 0), ("duration", 10_000)], ["hiPower", "warpDisruptSphere"], "warpDisruptSphere");
    }

    private static void LowSlots()
    {
        Type(HeatSink, GLow, "Test Heat Sink", [("cpu", 20), ("power", 1), ("damageMultiplier", 1.1)], ["loPower", "online", "testHeatSink"]);
        Type(Plate, GLow, "Test Armor Plate", [("cpu", 1), ("power", 50), ("armorHPBonusAdd", 400), ("massAddition", 1_000_000)], ["loPower", "online", "testPlate"]);
        Type(Eanm, GLow, "Test Armor Membrane", [("cpu", 30.456), ("power", 1), ("emDamageResistanceBonus", -20), ("thermalDamageResistanceBonus", -20),
            ("kineticDamageResistanceBonus", -20), ("explosiveDamageResistanceBonus", -20)], ["loPower", "online", "testArmorHardening"]);
        Type(ArmorRepairer, GLow, "Test Armor Repairer", [("armorDamageAmount", 200), ("duration", 10_000), ("capacitorNeed", 80)], ["loPower", "online", "armorRepair"], "armorRepair");
        Type(AncillaryArmorRepairer, GLow, "Test Ancillary Armor Repairer", [("armorDamageAmount", 100), ("chargedArmorDamageMultiplier", 3),
            ("duration", 10_000), ("chargeGroup1", GPaste), ("reloadTime", 60_000)], ["loPower", "online", "fueledArmorRepair"], "fueledArmorRepair", capacity: 0.08);
        Type(HullRepairer, GLow, "Test Hull Repairer", [("structureDamageAmount", 50), ("duration", 5000)], ["loPower", "online", "structureRepair"], "structureRepair");
        Type(Rah, GLow, "Test Reactive Hardener", [("armorEmDamageResonance", 0.85), ("armorThermalDamageResonance", 0.85), ("armorKineticDamageResonance", 0.85),
            ("armorExplosiveDamageResonance", 0.85), ("resistanceShiftAmount", 6), ("duration", 10_000)], ["loPower", "online", "adaptiveArmorHardener"], "adaptiveArmorHardener");
        Type(Oddity, GLow, "Test Oddity", [("hpReduction", 100), ("agilityDivisor", 2), ("warpSpeedAssigned", 5), ("scanResolutionAssigned", 400),
            ("targetRangeDivisor", 2), ("testClampFactor", 2), ("testProjected", 1000)], ["loPower", "testOperations", "shieldBoostAmplifierPassive"]);
        Type(HullEnergizer, GLow, "Test Hull Energizer", [("hullEmDamageResonance", 0.1), ("hullThermalDamageResonance", 0.2),
            ("hullKineticDamageResonance", 0.3), ("hullExplosiveDamageResonance", 0.4), ("duration", 10_000)], ["loPower", "emergencyHullEnergizer"], "emergencyHullEnergizer");
        Type(BreachControl, GLow, "Test Breach Control", [("duration", 30_000)], ["loPower", "moduleBonusBreacherPodDamageControl"], "moduleBonusBreacherPodDamageControl");
        Type(NoSlot, GLow, "Test Loose Module", [("cpu", 1)]);
    }

    private static void RigsAndSubsystems()
    {
        Type(Rig, GRig, "Test Speed Rig", [("upgradeCost", 100), ("rigSize", 2), ("velocityBonus", 10)], ["rigSlot", "testRigSpeed"]);
        Type(LargeRig, GRig, "Test Large Speed Rig", [("upgradeCost", 150), ("rigSize", 3), ("velocityBonus", 15)], ["rigSlot", "testRigSpeed"]);

        Type(StructureLauncher, GStructureModule, "Test Structure Launcher", [("cpu", 50)], ["hiPower"]);
        Type(StructureRig, GStructureModule, "Test Structure Rig", [("rigSize", 4)], ["rigSlot"]);
        Type(StructureRigWrongSize, GStructureModule, "Test Huge Structure Rig", [("rigSize", 5)], ["rigSlot"]);
        Type(StructureService, GStructureModule, "Test Structure Service", [], ["serviceSlot"]);

        Type(SubA, GSub, "Test Subsystem Core", [("fitsToShipType", Strategic), ("subSystemSlot", 125), ("hiSlotModifier", 3), ("medSlotModifier", 1),
            ("lowSlotModifier", 0), ("turretHardPointModifier", 2), ("launcherHardPointModifier", 1)], ["subSystem", "slotModifier", "hardPointModifierEffect"]);
        Type(SubB, GSub, "Test Subsystem Defense", [("fitsToShipType", Strategic), ("subSystemSlot", 126), ("hiSlotModifier", 0), ("medSlotModifier", 0),
            ("lowSlotModifier", 2), ("turretHardPointModifier", 0), ("launcherHardPointModifier", 0)], ["subSystem", "slotModifier", "hardPointModifierEffect"]);
        Type(SubA2, GSub, "Test Subsystem Core Two", [("fitsToShipType", Strategic), ("subSystemSlot", 125)], ["subSystem"]);
        Type(SubOther, GSub, "Test Subsystem Elsewhere", [("fitsToShipType", Hull), ("subSystemSlot", 125)], ["subSystem"]);
        Type(SubHidden, GSub, "Test Subsystem Unreleased", [("fitsToShipType", Strategic), ("subSystemSlot", 127)], ["subSystem"], published: false);
    }

    private static void Charges()
    {
        Type(Slug, GAmmo, "Test Slug S", [("thermalDamage", 10), ("kineticDamage", 20), ("chargeSize", 1), ("chargeRangeBonus", 50)],
            ["testChargeOnHolder"], volume: 0.01);
        Type(SlugLarge, GAmmo, "Test Slug L", [("thermalDamage", 40), ("kineticDamage", 80), ("chargeSize", 2)], volume: 0.01);
        Type(SlugFat, GAmmo, "Test Slug Oversized", [("kineticDamage", 30), ("chargeSize", 1)], volume: 5);
        Type(Crystal, GAmmo, "Test Crystal", [("emDamage", 30), ("chargeSize", 1), ("crystalVolatilityChance", 0.1)], volume: 0.01);
        Type(Missile, GMissile, "Test Missile", [("kineticDamage", 100), ("requiredSkill1", SkMissiles)], volume: 0.05);
        Type(Bomb, GMissile, "Test Bomb", [("emDamage", 1000), ("explosionRange", 15_000)], ["bombLaunching"], volume: 0.05);
        Type(Pod, GMissile, "Test Breacher Pod", [("dotDuration", 50_000), ("dotMaxDamagePerTick", 1000), ("dotMaxHPPercentagePerTick", 1)],
            ["dotMissileLaunching"], volume: 0.05);
        Type(CapCharge, GCapCharge, "Test Cap Charge", [("capacitorBonus", 400)], volume: 5);
        Type(Paste, GPaste, "Test Paste", [], volume: 0.01);
    }

    private static void DronesAndFighters()
    {
        Type(Drone, GDrone, "Test Drone", [("speed", 4000), ("damageMultiplier", 1.5), ("thermalDamage", 20), ("droneBandwidthUsed", 10),
            ("requiredSkill1", SkDrones)], ["targetAttack"], "targetAttack", volume: 10);
        Type(MiningDrone, GDrone, "Test Mining Drone", [("miningAmount", 50), ("duration", 60_000), ("droneBandwidthUsed", 5)], ["mining"], "mining", volume: 5);
        Type(LogiDrone, GDrone, "Test Logistics Drone", [("armorDamageAmount", 30), ("duration", 5000), ("droneBandwidthUsed", 10)],
            ["shipModuleRemoteArmorRepairer"], "shipModuleRemoteArmorRepairer", volume: 10);
        Type(WebDrone, GDrone, "Test Web Drone", [("speedFactor", -20), ("duration", 5000), ("maxRange", 5000), ("droneBandwidthUsed", 10)],
            ["remoteWebifierEntity"], "remoteWebifierEntity", volume: 10);

        Type(Fighter, GFighter, "Test Light Fighter", [("fighterSquadronIsLight", 1), ("fighterSquadronMaxSize", 9), ("fighterRefuelingTime", 20_000),
            ("fighterAbilityAttackMissileDuration", 4000), ("fighterAbilityAttackMissileDamageKin", 10), ("fighterAbilityAttackMissileDamageMultiplier", 2),
            ("fighterAbilityMissilesDuration", 10_000), ("fighterAbilityMissilesDamageExp", 100), ("fighterAbilityMissilesDamageMultiplier", 1)],
            ["fighterAbilityAttackM", "fighterAbilityMicroWarpDrive", "fighterAbilityMissiles"], volume: 1000);
        Type(HeavyFighter, GFighter, "Test Heavy Fighter", [("fighterSquadronIsHeavy", 1), ("fighterSquadronMaxSize", 3),
            ("fighterAbilityLaunchBombType", Bomb), ("fighterAbilityLaunchBombDuration", 60_000), ("fighterAbilityKamikazeDamageEM", 5000)],
            ["fighterAbilityLaunchBomb", "fighterAbilityKamikaze"], volume: 3000);

        _db.SdeFighterAbilities.AddRange(
            new SdeFighterAbility { AbilityId = AbilityPulse, Name = "Test Pulse Attack", Tooltip = "Fires at the target.", TargetMode = "itemTargeted" },
            new SdeFighterAbility { AbilityId = AbilityBurn, Name = "Test Burn", Tooltip = "Goes fast.", TargetMode = "untargeted" },
            new SdeFighterAbility { AbilityId = AbilityRockets, Name = "Test Rockets", Tooltip = "Fires <b>rockets</b>.<br>Twice.\n\n\nThen rearms.",
                TargetMode = "itemTargeted", DisallowInHighSec = true });
        _db.SdeFighterTypeAbilities.AddRange(
            new SdeFighterTypeAbility { TypeId = Fighter, Slot = 0, AbilityId = AbilityPulse },
            new SdeFighterTypeAbility { TypeId = Fighter, Slot = 1, AbilityId = AbilityBurn, CooldownSeconds = 60 },
            new SdeFighterTypeAbility { TypeId = Fighter, Slot = 2, AbilityId = AbilityRockets, ChargeCount = 3, RearmSeconds = 10 });
    }

    private static void Others()
    {
        Type(Implant, GImplant, "Test Implant", [("velocityBonus", 5), ("missileDamageBonus", 10)], ["testImplantSpeed", "testImplantMissiles"]);
        Type(Booster, GImplant, "Test Booster", [("velocityBonus", 10), ("boosterness", 1), ("testBoosterMark", 50), ("launcherSpeedBonus", -20)],
            ["testImplantSpeed", "testBoosterLocation", "testLauncherGroup"]);
        Type(Ore, GMaterial, "Test Ore", [], volume: 0.1);
    }

    private static void Buffs()
    {
        _db.SdeDbuffs.AddRange(
            new SdeDbuff { DbuffId = BuffResist, Name = "Test Shield Resistance", AggregateMode = "Minimum", Operation = "PostPercent", ShowInUi = "ShowInverted" },
            new SdeDbuff { DbuffId = BuffShield, Name = "Test Shield Extension", AggregateMode = "Maximum", Operation = "PostPercent", ShowInUi = "ShowNormal" },
            new SdeDbuff { DbuffId = BuffRof, Name = "Test Rate of Fire", AggregateMode = "Minimum", Operation = "PostPercent", ShowInUi = "Hide" },
            new SdeDbuff { DbuffId = BuffBroken, Name = "Test Unknown Operation", AggregateMode = "Maximum", Operation = "Sideways", ShowInUi = "ShowNormal" });
        _db.SdeDbuffModifiers.AddRange(
            new SdeDbuffModifier { DbuffId = BuffResist, Ordinal = 0, Kind = "item", AttributeId = A("shieldKineticDamageResonance") },
            new SdeDbuffModifier { DbuffId = BuffShield, Ordinal = 0, Kind = "item", AttributeId = A("shieldCapacity") },
            new SdeDbuffModifier { DbuffId = BuffRof, Ordinal = 0, Kind = "locationRequiredSkill", AttributeId = A("speed"), SkillTypeId = SkGunnery },
            new SdeDbuffModifier { DbuffId = BuffRof, Ordinal = 1, Kind = "locationGroup", AttributeId = A("speed"), GroupId = GLauncher },
            new SdeDbuffModifier { DbuffId = BuffRof, Ordinal = 2, Kind = "location", AttributeId = A("testBuffSeen") },
            new SdeDbuffModifier { DbuffId = BuffRof, Ordinal = 3, Kind = "somethingElse", AttributeId = A("testBuffSeen") });
        Attribute("testBuffSeen");
        Attribute("testBoosterSeen");
        Attribute("warfareBuff3ID");
        Attribute("warfareBuff3Value");
        Attribute("warfareBuff4ID");
        Attribute("warfareBuff4Value");
    }
}
