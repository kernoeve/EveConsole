using EveConsole.Data;
using EveConsole.Models;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// The made-up cluster the map tools work on. Positions are in light-years along X (and a little
/// Y), so every distance below can be worked by hand:
///
/// <code>
///   Hs-One (0,0)  Ls-Two (2,0)  Ns-Three (6,0)  Ns-Hidden (8,0)  W-Deep (9,-0.5)  Ns-Four (10,2)  Ns-Five (13,0)  Ns-Six (30,0)
///   Hs-Eight (1,0,3)  Hs-Nine (3,0,3)                     Ns-Eleven (50,0) in a region of its own
/// </code>
///
/// Gates: One–Two–Three–Four–Five–Six, and the high-sec way round One–Eight–Nine–Three. Ns-Hidden
/// sits in a region nobody can enter, and W-Deep is a wormhole system: both lie on the straight
/// line a jump drive would take, so a route through either is a route through a trap.
/// </summary>
internal static class Seed
{
    public const double Ly = 9.4607304725808e15;

    public const int RegA = 10_991_001, RegB = 10_991_002, RegC = 10_991_003;
    public const int RegHidden = 10_000_004;   // the id of a region the game closes to players
    public const int RegDeep = 11_000_100;     // wormhole space

    public const int S1 = 30_991_001, S2 = 30_991_002, S3 = 30_991_003, S4 = 30_991_004, S5 = 30_991_005, S6 = 30_991_006;
    public const int S8 = 30_991_008, S9 = 30_991_009, SHidden = 30_991_010, S11 = 30_991_011, SDeep = 31_991_001;

    public const int Station = 60_991_001;
    public const long Astrahus = 1_099_100_000_001, KeepstarAt4 = 1_099_100_000_002, FortizarAt5 = 1_099_100_000_003;

    // Types.
    public const int CatShip = 6, CatStructure = 65, CatModule = 66, CatCharge = 8, CatStarbase = 23, CatMaterial = 4;
    public const int GroupCitadel = 1657, GroupEngineering = 1404, GroupJumpBridge = 1408, GroupJf = 902, GroupBlops = 898;
    public const int GroupService = 1415, GroupLauncher = 1562, GroupStructureModule = 1563, GroupMissile = 1548;
    public const int GroupFuelBlock = 1136, GroupTower = 365, GroupBattery = 990_172, GroupIce = 423;

    public const int TAstrahus = 991_101, TFortizar = 991_102, TKeepstar = 991_103, TSotiyo = 991_105, TAnsiblex = 35841;
    public const int TJumpFreighter = 991_001, TCovert = 991_002, TUnpublished = 991_003;
    public const int TIsotopes = 991_010, TOtherIsotopes = 991_011;
    public const int TCitadel = 991_120, TRefinery = 991_121;
    public const int TManufacturing = 991_130, TCloning = 991_131, TReprocessing = 991_132;
    public const int TLauncher = 991_140, TWeb = 991_141, TDamageControl = 991_142, TPowerModule = 991_143;
    public const int TMissile = 991_150, TFuelBlock = 991_160, TStrontium = 16275;
    public const int TTower = 991_170, TBattery = 991_171;

    public const int Moon = 40_991_001, Planet = 40_991_010;

    public const long Corp = 98_991_001, PilotA = 91_991_001;
    public const long Alliance1 = 99_991_001, Alliance2 = 99_991_002;

    public static readonly (int Id, string Name, int Region, int Con, double Sec, double X, double Y, double Z, bool Wormhole)[] Systems =
    [
        (S1, "Hs-One",     RegA, 20_991_001,  0.9,  0, 0, 0, false),
        (S2, "Ls-Two",     RegA, 20_991_001,  0.3,  2, 0, 0, false),
        (S3, "Ns-Three",   RegA, 20_991_001, -0.4,  6, 0, 0, false),
        (S4, "Ns-Four",    RegB, 20_991_002, -0.5, 10, 2, 0, false),
        (S5, "Ns-Five",    RegB, 20_991_002, -0.6, 13, 0, 0, false),
        (S6, "Ns-Six",     RegB, 20_991_002, -0.7, 30, 0, 0, false),
        (S8, "Hs-Eight",   RegA, 20_991_001,  0.7,  1, 0, 3, false),
        (S9, "Hs-Nine",    RegA, 20_991_001,  0.6,  3, 0, 3, false),
        (SHidden, "Ns-Hidden", RegHidden, 20_991_004, -0.1, 8, 0, 0, false),
        (S11, "Ns-Eleven", RegC, 20_991_003, -0.2, 50, 0, 0, false),
        (SDeep, "W-Deep",  RegDeep, 21_991_005, -1.0, 9, -0.5, 0, true),
    ];

    public static readonly (int A, int B)[] Gates = [(S1, S2), (S2, S3), (S3, S4), (S4, S5), (S5, S6), (S1, S8), (S8, S9), (S9, S3)];

    public static void Universe(AppDbContext db)
    {
        db.SdeRegions.AddRange(
            new SdeRegion { RegionId = RegA, Name = "Reg-Alpha", X = 0, Z = 0 },
            new SdeRegion { RegionId = RegB, Name = "Reg-Beta", X = 10 * Ly, Z = 0 },
            new SdeRegion { RegionId = RegC, Name = "Reg-Gamma", X = 50 * Ly, Z = 0 },
            new SdeRegion { RegionId = RegHidden, Name = "Reg-Hidden", X = 8 * Ly, Z = 0 },
            new SdeRegion { RegionId = RegDeep, Name = "Reg-Deep", IsWormhole = true });
        db.SdeConstellations.AddRange(
            new SdeConstellation { ConstellationId = 20_991_001, RegionId = RegA, Name = "Con-Alpha" },
            new SdeConstellation { ConstellationId = 20_991_002, RegionId = RegB, Name = "Con-Beta" },
            new SdeConstellation { ConstellationId = 20_991_003, RegionId = RegC, Name = "Con-Gamma" },
            new SdeConstellation { ConstellationId = 20_991_004, RegionId = RegHidden, Name = "Con-Hidden" },
            new SdeConstellation { ConstellationId = 21_991_005, RegionId = RegDeep, Name = "Con-Deep", IsWormhole = true });
        foreach (var s in Systems)
            db.SdeSolarSystems.Add(new SdeSolarSystem
            {
                SolarSystemId = s.Id, Name = s.Name, RegionId = s.Region, ConstellationId = s.Con, Security = s.Sec,
                IsWormhole = s.Wormhole, X = s.X * Ly, Y = s.Y * Ly, Z = s.Z * Ly,
                X2D = s.Wormhole ? null : s.X * Ly, Y2D = s.Wormhole ? null : s.Y * Ly,
                SecurityClass = s.Sec >= 0.45 ? "B" : s.Sec > 0 ? "C" : "D",
            });
        var gateId = 50_991_000;
        foreach (var (a, b) in Gates)
        {
            db.SdeStargates.Add(new SdeStargate { StargateId = ++gateId, SolarSystemId = a, DestinationStargateId = gateId + 1 });
            db.SdeStargates.Add(new SdeStargate { StargateId = ++gateId, SolarSystemId = b, DestinationStargateId = gateId - 1 });
        }

        // An NPC station in Ls-Two with a factory and a market.
        db.SdeStations.Add(new SdeStation { StationId = Station, SolarSystemId = S2, Name = "Ls-Two I - Made-up Yard", RegionId = RegA, ConstellationId = 20_991_001, OperationId = 990_001 });
        db.SdeStationOperationServices.AddRange(
            new SdeStationOperationService { OperationId = 990_001, ServiceId = 14 },
            new SdeStationOperationService { OperationId = 990_001, ServiceId = 7 });

        db.SdeCelestials.AddRange(
            new SdeCelestial { ItemId = Moon, SolarSystemId = S3, Kind = 8, Name = "Ns-Three I - Moon 1" },
            new SdeCelestial { ItemId = Planet, SolarSystemId = S3, Kind = 7, Name = "Ns-Three II" },
            new SdeCelestial { ItemId = 40_991_011, SolarSystemId = S4, Kind = 7, Name = "Ns-Four I" });

        db.SdeCategories.AddRange(
            new SdeCategory { CategoryId = CatMaterial, Name = "Material", Published = true },
            new SdeCategory { CategoryId = CatShip, Name = "Ship", Published = true },
            new SdeCategory { CategoryId = CatCharge, Name = "Charge", Published = true },
            new SdeCategory { CategoryId = CatStarbase, Name = "Starbase", Published = true },
            new SdeCategory { CategoryId = CatStructure, Name = "Structure", Published = true },
            new SdeCategory { CategoryId = CatModule, Name = "Structure Module", Published = true });
        SdeGroup G(int id, int cat, string name) => new() { GroupId = id, CategoryId = cat, Name = name, Published = true };
        db.SdeGroups.AddRange(
            G(GroupCitadel, CatStructure, "Citadel"), G(GroupEngineering, CatStructure, "Engineering Complex"),
            G(GroupJumpBridge, CatStructure, "Jump Bridge"), G(GroupJf, CatShip, "Jump Freighter"), G(GroupBlops, CatShip, "Covert Hull"),
            G(GroupService, CatModule, "Structure Service Module"), G(GroupLauncher, CatModule, "Structure Launcher"),
            G(GroupStructureModule, CatModule, "Structure Utility"), G(GroupMissile, CatCharge, "Structure Missile"),
            G(GroupFuelBlock, CatMaterial, "Fuel Block"), G(GroupIce, CatMaterial, "Ice Product"),
            G(GroupTower, CatStarbase, "Control Tower"), G(GroupBattery, CatStarbase, "Test Battery"),
            G(990_999, CatMaterial, "Wreckage"));
        SdeType T(int id, int group, string name, bool published = true) => new() { TypeId = id, GroupId = group, Name = name, Published = published, PortionSize = 1, Volume = 5 };
        db.SdeTypes.AddRange(
            T(TAstrahus, GroupCitadel, "Astrahus"), T(TFortizar, GroupCitadel, "Fortizar"), T(TKeepstar, GroupCitadel, "Keepstar"),
            T(991_104, 990_999, "Fortizar Wreck"), T(TSotiyo, GroupEngineering, "Sotiyo"), T(TAnsiblex, GroupJumpBridge, "Test Jump Bridge"),
            T(TJumpFreighter, GroupJf, "Test Jump Freighter"), T(TCovert, GroupBlops, "Test Covert Hull"), T(TUnpublished, GroupJf, "Test Unreleased Hull", published: false),
            T(TIsotopes, GroupIce, "Test Isotopes"), T(TOtherIsotopes, GroupIce, "Other Isotopes"),
            T(TCitadel, GroupCitadel, "Test Citadel"), T(TRefinery, GroupCitadel, "Test Refinery"),
            T(TManufacturing, GroupService, "Test Manufacturing Plant"), T(TCloning, GroupService, "Test Cloning Center"),
            T(TReprocessing, GroupService, "Test Reprocessing Facility"),
            T(TLauncher, GroupLauncher, "Test Launcher"), T(TWeb, GroupStructureModule, "Test Web"),
            T(TDamageControl, GroupStructureModule, "Test Damage Control"), T(TPowerModule, GroupStructureModule, "Test Power Module"),
            T(TMissile, GroupMissile, "Test Missile"), T(TFuelBlock, GroupFuelBlock, "Test Fuel Block"), T(TStrontium, GroupIce, "Test Strontium"),
            T(TTower, GroupTower, "Test Control Tower"), T(TBattery, GroupBattery, "Test Battery Array"));

        void A(int type, int attr, double value) => db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = type, AttributeId = attr, Value = value });
        // Jump drives: 867 range, 868 fuel a light-year, 866 the isotope.
        A(TJumpFreighter, 867, 5); A(TJumpFreighter, 868, 10); A(TJumpFreighter, 866, TIsotopes);
        // 1971: how much of a jump counts as fatigue. The covert hull has none, so it counts in full.
        A(TJumpFreighter, 1971, 0.1);
        A(TCovert, 867, 8); A(TCovert, 868, 5); A(TCovert, 866, TOtherIsotopes);
        A(TUnpublished, 867, 9);
        A(TAnsiblex, 867, 5);   // a jump bridge has a range too, and is no ship
        // The citadel's slots, its service modules' fuel, and its 25% off service fuel (by an effect).
        A(TCitadel, 14, 2); A(TCitadel, 13, 1); A(TCitadel, 12, 1); A(TCitadel, 1137, 1); A(TCitadel, 2056, 2);
        A(TManufacturing, 2109, 12); A(TCloning, 2109, 10); A(TReprocessing, 2109, 10);
        A(TCitadel, 990_500, -25);
        db.SdeTypeDogmaEffects.Add(new SdeTypeDogmaEffect { TypeId = TCitadel, EffectId = 990_001 });
        db.SdeDogmaEffectModifiers.Add(new SdeDogmaEffectModifier
        {
            EffectId = 990_001, Ordinal = 0, Func = "LocationGroupModifier", Domain = "shipID",
            ModifiedAttributeId = 2109, ModifyingAttributeId = 990_500, GroupId = GroupService,
        });
        // Service modules carry the service-slot effect the map's badges look for.
        foreach (var m in new[] { TManufacturing, TCloning, TReprocessing })
            db.SdeTypeDogmaEffects.Add(new SdeTypeDogmaEffect { TypeId = m, EffectId = 6306 });
        A(TTower, 1031, 2);   // a medium tower

        db.Characters.Add(new Character { Id = PilotA, Name = "Pilot Alpha", CorporationId = (int)Corp, RefreshToken = "made-up", LastUpdated = DateTimeOffset.UtcNow });
        db.Corporations.Add(new Corporation { Id = (int)Corp, Name = "Made-up Holdings", Ticker = "MUH", StructureAlerts = true, LastUpdated = DateTimeOffset.UtcNow });
        db.UniverseNames.Add(new UniverseName { EntityId = Alliance1, Name = "Made-up Alliance", Category = "alliance" });

        // Structures the map knows of (the shared name cache), and the user's own structure list.
        StructureName N(long id, int system, int type, string name) => new()
        {
            StructureId = id, SolarSystemId = system, TypeId = type, Name = name, NearestCelestial = "", PulledAt = DateTimeOffset.UtcNow,
        };
        db.EsiStructureNames.AddRange(
            N(Astrahus, S3, TAstrahus, "Ns-Three - Made-up Astrahus"),
            N(KeepstarAt4, S4, TKeepstar, "Ns-Four - Made-up Keepstar"),
            N(FortizarAt5, S5, TFortizar, "Ns-Five - Made-up Fortizar"));
        db.Structures.AddRange(
            new Structure { StructureId = KeepstarAt4, Name = "Ns-Four - Made-up Keepstar", SolarSystemId = S4, TypeId = TKeepstar, UpdatedAt = DateTimeOffset.UtcNow },
            new Structure { StructureId = Astrahus, Name = "Ns-Three - Made-up Astrahus", SolarSystemId = S3, TypeId = TAstrahus, UpdatedAt = DateTimeOffset.UtcNow },
            new Structure { StructureId = 1_099_100_000_004, Name = "Ns-Six - Made-up Sotiyo", SolarSystemId = S6, TypeId = TSotiyo, UpdatedAt = DateTimeOffset.UtcNow },
            new Structure { StructureId = 1_099_100_000_005, Name = "Ns-Five - unknown kind", SolarSystemId = S5, TypeId = 0, UpdatedAt = DateTimeOffset.UtcNow });
    }
}
