using EveConsole.Data;
using EveConsole.Models;

namespace EveConsole.Tools.AlarmCheck;

/// <summary>
/// The made-up universe the conditions look at: one region of three systems — Sys-Kappa and
/// Sys-Lambda joined by a gate, Sys-Mu reached by no gate from either — a station, a structure,
/// four pilots, and the hulls, guns, rounds and fuel the undock checks judge a ship by.
/// </summary>
internal static class Seed
{
    public const int Region = 10_990_001, Constellation = 20_990_001;
    public const int Kappa = 30_990_001, Lambda = 30_990_002, Mu = 30_990_003;
    public const long Station = 60_990_001, Keep = 1_099_000_000_001;

    public const long PilotKappa = 91_990_001, PilotLambda = 91_990_002, PilotMu = 91_990_003, PilotNu = 91_990_004;

    // Types: hulls, weapons, charges, fuel.
    public const int Pod = 990_001, Frigate = 990_002, Freighter = 990_003, JumpFreighter = 990_004;
    public const int Isotopes = 990_010;
    public const int Autocannon = 990_020, Laser = 990_021;
    public const int RoundsS = 990_030, RoundsM = 990_031, Crystal = 990_032;

    // Groups as the game numbers them, so the checks' group rules (pods, weapons) apply.
    public const int GroupPod = 29, GroupFrigate = 25, GroupFreighter = 513, GroupJumpFreighter = 902;
    public const int GroupProjectile = 55, GroupEnergy = 53, GroupRounds = 83, GroupCrystal = 86, GroupIce = 423;

    public static void Universe(AppDbContext db)
    {
        db.SdeRegions.Add(new SdeRegion { RegionId = Region, Name = "Reg-Kappa" });
        db.SdeConstellations.Add(new SdeConstellation { ConstellationId = Constellation, RegionId = Region, Name = "Con-Kappa" });
        foreach (var (id, name, sec) in new[] { (Kappa, "Sys-Kappa", 0.9), (Lambda, "Sys-Lambda", 0.4), (Mu, "Sys-Mu", -0.2) })
            db.SdeSolarSystems.Add(new SdeSolarSystem { SolarSystemId = id, Name = name, RegionId = Region, ConstellationId = Constellation, Security = sec });
        db.SdeStargates.Add(new SdeStargate { StargateId = 50_990_001, SolarSystemId = Kappa,  DestinationStargateId = 50_990_002 });
        db.SdeStargates.Add(new SdeStargate { StargateId = 50_990_002, SolarSystemId = Lambda, DestinationStargateId = 50_990_001 });
        db.SdeStations.Add(new SdeStation { StationId = (int)Station, SolarSystemId = Kappa, Name = "Sys-Kappa I - Test Yard", RegionId = Region, ConstellationId = Constellation });
        db.Structures.Add(new Structure { StructureId = Keep, Name = "Sys-Lambda - Test Keep", SolarSystemId = Lambda, UpdatedAt = DateTimeOffset.UtcNow });

        db.SdeCategories.AddRange(
            new SdeCategory { CategoryId = 4, Name = "Material", Published = true },
            new SdeCategory { CategoryId = 6, Name = "Ship",     Published = true },
            new SdeCategory { CategoryId = 7, Name = "Module",   Published = true },
            new SdeCategory { CategoryId = 8, Name = "Charge",   Published = true });
        db.SdeGroups.AddRange(
            new SdeGroup { GroupId = GroupPod,           CategoryId = 6, Name = "Capsule",           Published = true },
            new SdeGroup { GroupId = GroupFrigate,       CategoryId = 6, Name = "Frigate",           Published = true },
            new SdeGroup { GroupId = GroupFreighter,     CategoryId = 6, Name = "Freighter",         Published = true },
            new SdeGroup { GroupId = GroupJumpFreighter, CategoryId = 6, Name = "Jump Freighter",    Published = true },
            new SdeGroup { GroupId = GroupProjectile,    CategoryId = 7, Name = "Projectile Weapon", Published = true },
            new SdeGroup { GroupId = GroupEnergy,        CategoryId = 7, Name = "Energy Weapon",     Published = true },
            new SdeGroup { GroupId = GroupRounds,        CategoryId = 8, Name = "Projectile Ammo",   Published = true },
            new SdeGroup { GroupId = GroupCrystal,       CategoryId = 8, Name = "Frequency Crystal", Published = true },
            new SdeGroup { GroupId = GroupIce,           CategoryId = 4, Name = "Ice Product",       Published = true });

        SdeType T(int id, int group, string name) => new() { TypeId = id, GroupId = group, Name = name, Published = true, PortionSize = 1, Volume = 1 };
        db.SdeTypes.AddRange(
            T(Pod, GroupPod, "Test Capsule"), T(Frigate, GroupFrigate, "Test Frigate"), T(Freighter, GroupFreighter, "Test Freighter"),
            T(JumpFreighter, GroupJumpFreighter, "Test Jump Freighter"), T(Isotopes, GroupIce, "Test Isotopes"),
            T(Autocannon, GroupProjectile, "Test Autocannon"), T(Laser, GroupEnergy, "Test Laser"),
            T(RoundsS, GroupRounds, "Test Rounds S"), T(RoundsM, GroupRounds, "Test Rounds M"), T(Crystal, GroupCrystal, "Test Crystal S"));

        void A(int type, int attr, double value) => db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = type, AttributeId = attr, Value = value });
        // Slots (12 low, 13 med, 14 high): a pod has none.
        A(Frigate, 14, 2); A(Frigate, 13, 2); A(Frigate, 12, 2);
        A(Freighter, 12, 3);
        A(JumpFreighter, 12, 3); A(JumpFreighter, 866, Isotopes);   // 866: the isotope its jump drive burns
        // What each gun loads (604: a charge group) and its size (128).
        A(Autocannon, 604, GroupRounds); A(Autocannon, 128, 1);
        A(Laser, 604, GroupCrystal);     A(Laser, 128, 1);
        A(RoundsS, 128, 1); A(RoundsM, 128, 2); A(Crystal, 128, 1);

        Character P(long id, string name) => new() { Id = id, Name = name, CorporationId = 98_990_001, RefreshToken = "made-up-" + id, LastUpdated = DateTimeOffset.UtcNow };
        db.Characters.AddRange(P(PilotKappa, "Pilot Kappa"), P(PilotLambda, "Pilot Lambda"), P(PilotMu, "Pilot Mu"), P(PilotNu, "Pilot Nu"));
    }
}
