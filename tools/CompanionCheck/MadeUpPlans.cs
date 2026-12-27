using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Fitting;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>What there is to plan with: skill plans, levels of a market, standing orders, two places to trade between, a plan to build and a fit.</summary>
internal static class MadeUpPlans
{
    public const int Gun = 9_001, Extender = 9_002;
    public const string Eft = "[Rifter, Example fit]\n\n\nExample Shield Extender\n\nExample Gun\nExample Gun\n";

    public static void Fill(AppDbContext db, DateTimeOffset now)
    {
        Skills(db, now);
        Markets(db, now);
        Industry(db, now);
        Fits(db, now);
    }

    private static void Attribute(AppDbContext db, int type, int attribute, double value) =>
        db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = type, AttributeId = attribute, Value = value });

    private static void Skills(AppDbContext db, DateTimeOffset now)
    {
        // Trained with perception and willpower; the second takes three times as long.
        foreach (var (skill, rank) in new[] { (3300, 1), (3301, 3) })
            foreach (var (attribute, value) in new[] { (275, rank), (180, 167), (181, 168) }) Attribute(db, skill, attribute, value);
        db.EsiSkills.Add(new StoredSkill { CharacterId = World.Pilot, SkillId = 3300, TrainedSkillLevel = 3, ActiveSkillLevel = 3, SkillpointsInSkill = 8_000 });
        db.EsiSkills.Add(new StoredSkill { CharacterId = World.Pilot, SkillId = 3301, TrainedSkillLevel = 1, ActiveSkillLevel = 1, SkillpointsInSkill = 750 });
        db.EsiCharacterAttributes.Add(new StoredCharacterAttributes { CharacterId = World.Pilot, Charisma = 17, Intelligence = 27, Memory = 21, Perception = 17, Willpower = 17, UpdatedAt = now });
        db.SkillPlans.Add(new SkillPlan { Id = 1, CharacterId = World.Pilot, Name = "Better guns", UpdatedAt = now });
        foreach (var (at, skill, level) in new[] { (0, 3300, 3), (1, 3300, 4), (2, 3301, 2), (3, 3301, 3), (4, 3300, 5) })
            db.SkillPlanLevels.Add(new SkillPlanLevel { PlanId = 1, Position = at, SkillId = skill, Level = level });
        db.SkillPlans.Add(new SkillPlan { Id = 2, CharacterId = World.Pilot, Name = "All done", UpdatedAt = now });
        db.SkillPlanLevels.Add(new SkillPlanLevel { PlanId = 2, Position = 0, SkillId = 3300, Level = 2 });
    }

    private static void Markets(AppDbContext db, DateTimeOffset now)
    {
        void Sale(long id, bool buys, int type, double price, int many, long at, int system) => db.MarketRawOrders.Add(new MarketRawOrder
        {
            ConfigId = 90, OrderId = id, TypeId = type, IsBuyOrder = buys, Price = price, VolumeRemain = many, VolumeTotal = many, LocationId = at, SystemId = system, Range = "region", Issued = now.AddDays(-1), Duration = 90, FetchedAt = now.AddMinutes(-12),
        });
        // Pyerite is cheap at the one and asked for at the other; Morphite too, by one order alone.
        Sale(101, false, 35, 8.2, 400_000, MadeUp.Station, 30_000_001);
        Sale(102, false, 35, 8.4, 900_000, MadeUp.Station, 30_000_001);
        Sale(103, true, 35, 11.5, 600_000, MadeUp.OtherStation, 30_000_002);
        Sale(104, true, 35, 11.4, 500_000, MadeUp.OtherStation, 30_000_002);
        Sale(105, false, 35, 13, 100_000, MadeUp.OtherStation, 30_000_002);
        Sale(106, false, 11399, 9_000, 300, MadeUp.Station, 30_000_001);
        Sale(107, true, 11399, 52_000, 40, MadeUp.OtherStation, 30_000_002);
        // And the same where builds are priced by default.
        var usual = db.MarketDefaultSettings.Single().ManufacturingConfigId ?? 0;
        foreach (var (type, buy, sell) in new[] { (34, 4.0, 5.2), (35, 8.0, 8.2), (587, 480_000, 549_000d), (11399, 8_000, 9_000) })
            foreach (var market in new[] { 90, usual })
                db.MarketItemPrices.Add(new MarketItemPrice { ConfigId = market, TypeId = type, BuyPrice = buy, SellPrice = sell, Midpoint = (buy + sell) / 2, FetchedAt = now.AddMinutes(-12), FromMarketData = true });
        foreach (var (type, average, many) in new[] { (35, 11.2, 9_000_000L), (587, 545_000, 60) })
        {
            db.MarketHistoryFetches.Add(new MarketHistoryFetch { RegionId = 10_000_001, TypeId = type, FetchedAt = now });
            for (var day = 1; day <= 30; day++)
                db.MarketTypeHistories.Add(new MarketTypeHistory
                {
                    RegionId = 10_000_001, TypeId = type, Date = now.AddDays(-day).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Average = average, Highest = average * 1.02, Lowest = average * 0.98, Volume = many, OrderCount = 20,
                });
        }

        db.MarketLevelCollections.Add(new MarketLevelCollection { Id = 1, Name = "Always on sale" });
        db.MarketLevelGroups.Add(new MarketLevelGroup { Id = 1, Name = "Small ships", CollectionId = 1, StationId = MadeUp.Station, StationName = MadeUp.StationName, MarketSourceId = 90 });
        db.MarketLevelGroups.Add(new MarketLevelGroup { Id = 2, Name = "Minerals", StationId = MadeUp.Station, StationName = MadeUp.StationName, MarketSourceId = 90, MaxPriceOverPct = 20 });
        db.MarketLevelItems.Add(new MarketLevelItem { GroupId = 1, TypeId = 587, TargetQuantity = 40 });
        db.MarketLevelItems.Add(new MarketLevelItem { GroupId = 2, TypeId = 35, TargetQuantity = 1_000_000 });
        db.MarketLevelItems.Add(new MarketLevelItem { GroupId = 2, TypeId = 11399, TargetQuantity = 1_000 });

        foreach (var (type, name) in new[] { (34, "Tritanium"), (35, "Pyerite"), (11399, "Morphite") })
            db.StandingBuyOrders.Add(new StandingBuyOrder { TypeId = type, TypeName = name, LocationId = MadeUp.Station, LocationName = MadeUp.StationName, CreatedAt = now.AddDays(-10) });
    }

    private static void Industry(AppDbContext db, DateTimeOffset now)
    {
        db.IndyParks.Add(new IndyPark { Id = 1, Name = "Example park", IsDefault = true, DefaultStructureId = 1 });
        db.IndyStructures.Add(new IndyStructure { Id = 1, ParkId = 1, DisplayName = "Example Works", StructureTypeKey = "raitaru", SystemName = "Example", SecurityClass = "highsec", FacilityTax = 1m, RealStructureId = MadeUp.Station, RealStructureName = MadeUp.StationName });
        db.SavedProductionPlans.Add(new SavedProductionPlan { Id = 1, Name = "Ships for the shop", Content = ProductionPlanStore.Encode(Plan(200)), NetCost = 80_000_000, MarketValue = 109_000_000, UpdatedAt = now.AddDays(-2) });
    }

    /// <summary>More than the minerals at hand are enough for.</summary>
    public static PlanContent Plan(int ships) => new() { Items = [new(587, "Rifter", ships, 10)], ParkId = 1, ParkName = "Example park" };

    private static void Fits(AppDbContext db, DateTimeOffset now)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in new[]
                 {
                     "hiSlots", "medSlots", "lowSlots", "cpuOutput", "powerOutput", "cpu", "power", "shieldCapacity", "armorHP", "hp", "maxVelocity", "mass", "agility", "capacitorCapacity", "rechargeRate",
                     "signatureRadius", "maxTargetRange", "maxLockedTargets", "capacity",
                 })
        {
            ids[name] = 9_100 + ids.Count;
            db.SdeDogmaAttributes.Add(new SdeDogmaAttribute { AttributeId = ids[name], Name = name, DisplayName = name, Stackable = true, HighIsGood = true, Published = true });
        }
        foreach (var layer in new[] { "shield", "armor", "" })
            foreach (var damage in new[] { "Em", "Thermal", "Kinetic", "Explosive" })
            {
                var name = $"{layer}{(layer.Length == 0 ? damage.ToLowerInvariant() : damage)}DamageResonance";
                ids[name] = 9_100 + ids.Count;
                db.SdeDogmaAttributes.Add(new SdeDogmaAttribute { AttributeId = ids[name], Name = name, DisplayName = name, DefaultValue = 1, Stackable = false, Published = true });
                if (layer.Length > 0) Attribute(db, 587, ids[name], damage switch { "Em" => layer == "shield" ? 1 : 0.4, "Thermal" => 0.75, "Kinetic" => 0.6, _ => 0.5 });
            }
        db.SdeDogmaEffects.Add(new SdeDogmaEffect { EffectId = 9_201, Name = "hiPower", EffectCategory = 0 });
        db.SdeDogmaEffects.Add(new SdeDogmaEffect { EffectId = 9_202, Name = "medPower", EffectCategory = 0 });
        void Set(int type, params (string Name, double Value)[] values) { foreach (var (name, value) in values) Attribute(db, type, ids[name], value); }
        // With less powergrid than the two guns and the extender take.
        Set(587, ("hiSlots", 3), ("medSlots", 3), ("lowSlots", 4), ("cpuOutput", 130), ("powerOutput", 30), ("shieldCapacity", 450), ("armorHP", 450), ("hp", 350), ("maxVelocity", 365), ("mass", 1_067_000), ("agility", 3.2),
            ("capacitorCapacity", 250), ("rechargeRate", 125_000), ("signatureRadius", 35), ("maxTargetRange", 22_500), ("maxLockedTargets", 4), ("capacity", 140));

        // The pilot is an item of the fit as well.
        db.SdeCategories.Add(new SdeCategory { CategoryId = 1, Name = "Owner" });
        db.SdeGroups.Add(new SdeGroup { GroupId = 1, CategoryId = 1, Name = "Character" });
        db.SdeTypes.Add(new SdeType { TypeId = DogmaEngine.CharacterTypeId, GroupId = 1, Name = "Character", PortionSize = 1 });
        db.SdeCategories.Add(new SdeCategory { CategoryId = 6, Name = "Ship", Published = true });
        db.SdeCategories.Add(new SdeCategory { CategoryId = 7, Name = "Module", Published = true });
        db.SdeGroups.Add(new SdeGroup { GroupId = 9_000, CategoryId = 7, Name = "Example Modules", Published = true });
        foreach (var (type, name, slot, cpu, power) in new[] { (Gun, "Example Gun", 9_201, 20.0, 10.0), (Extender, "Example Shield Extender", 9_202, 25.0, 15.0) })
        {
            db.SdeTypes.Add(new SdeType { TypeId = type, GroupId = 9_000, Name = name, Published = true, PortionSize = 1, Volume = 5 });
            db.SdeTypeDogmaEffects.Add(new SdeTypeDogmaEffect { TypeId = type, EffectId = slot });
            Set(type, ("cpu", cpu), ("power", power));
        }
        db.SavedFits.Add(new SavedFit { Id = 1, Name = "Example fit", ShipTypeId = 587, Eft = Eft, UpdatedAt = now });
    }
}
