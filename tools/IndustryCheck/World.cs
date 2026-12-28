using System.Net;
using System.Text;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The made-up industry every scenario starts from, and the ids it is drawn with.
///
/// <para>Three systems joined by gates in a line: Sys-Kilo (the market hub), Sys-Lima (the park's
/// factory and refinery, high security) and Sys-Mike (a second yard, low security). Every station
/// is an NPC station. The park's structures are linked to them, so jobs have somewhere real to run
/// and stock somewhere real to be counted.</para>
///
/// <para>Recipes, each small enough to work out by hand:</para>
/// <list type="bullet">
/// <item>Component: one a run, from 10 Mineral A and 5 Mineral B. Its print is on the market (an original).</item>
/// <item>Frigate: one a run, from 3 Components and 100 Mineral C. Original on the market.</item>
/// <item>Navy Frigate: a faction hull, meta 4, its print never on the market: built off a bought copy.</item>
/// <item>Module I, and Module II invented from it (34%, ten runs a success, two datacores an attempt).</item>
/// <item>Polymer: a reaction, 200 a run from 100 Mineral A and 100 Mineral B.</item>
/// <item>Dreadnought: a capital, from 50 Components and 10 Polymer.</item>
/// <item>Silo: a print that lists its own product as a material, which nothing may cost.</item>
/// </list>
/// </summary>
static class Map
{
    public const int Region = 10_910_001, Constellation = 20_910_001;
    public const int SysHub = 30_910_001, SysYard = 30_910_002, SysLow = 30_910_003;

    public const long Hub = 60_910_001;      // Sys-Kilo: the market hub
    public const long Yard = 60_910_011;     // Sys-Lima: the factory
    public const long LowYard = 60_910_021;  // Sys-Mike: a low-security yard

    // Types.
    public const int MinA = 910_001, MinB = 910_002, MinC = 910_003, Datacore = 910_004;
    public const int Part = 910_050, PartPrint = 910_051;
    public const int Frig = 910_060, FrigPrint = 910_061;
    public const int Navy = 910_070, NavyPrint = 910_071;
    public const int ModI = 910_080, ModIPrint = 910_081, ModII = 910_082, ModIIPrint = 910_083;
    public const int Polymer = 910_090, Formula = 910_091;
    public const int Dread = 910_100, DreadPrint = 910_101;
    public const int Silo = 910_110, SiloPrint = 910_111;
    public const int Rig = 910_200, Raitaru = 910_300;
    public const int Decryptor = 910_400;
    public const int Junk = 910_500;   // something nothing builds and no market prices
    public const int Encryption = 910_600, Science = 910_601, CapSkill = 910_602;   // skills

    public const long PilotA = 90_910_001, PilotB = 90_910_002;
    public const int  OwnCorp = 98_910_001;
    public const int  Park = 1;
    public const int  Factory = 1, LowFactory = 2, Refinery = 3, Lab = 4;

    public static readonly (long Id, int System, string Name)[] Stations =
    [
        (Hub,     SysHub,  "Sys-Kilo I - Hub"),
        (Yard,    SysYard, "Sys-Lima I - Yard"),
        (LowYard, SysLow,  "Sys-Mike I - Low Yard"),
    ];

    public static string NameOf(long station) => Stations.First(s => s.Id == station).Name;

    /// <summary>Builds the world once; each scenario copies the file.</summary>
    public static async Task CreateTemplateAsync(string path)
    {
        await using var db = new AppDbContext(World.Options(path));
        await db.Database.EnsureCreatedAsync();

        foreach (var (id, name, sec) in new[] { (SysHub, "Sys-Kilo", 0.9), (SysYard, "Sys-Lima", 0.7), (SysLow, "Sys-Mike", 0.3) })
            db.SdeSolarSystems.Add(new SdeSolarSystem { SolarSystemId = id, Name = name, RegionId = Region, ConstellationId = Constellation, Security = sec });
        var gate = 50_910_000;
        foreach (var (a, b) in new[] { (SysHub, SysYard), (SysYard, SysLow) })
        {
            var ab = ++gate; var ba = ++gate;
            db.SdeStargates.Add(new SdeStargate { StargateId = ab, SolarSystemId = a, DestinationStargateId = ba });
            db.SdeStargates.Add(new SdeStargate { StargateId = ba, SolarSystemId = b, DestinationStargateId = ab });
        }
        foreach (var (id, sys, name) in Stations)
            db.SdeStations.Add(new SdeStation { StationId = (int)id, SolarSystemId = sys, Name = name, RegionId = Region, ConstellationId = Constellation });

        db.SdeCategories.AddRange(
            new SdeCategory { CategoryId = 4,  Name = "Material",  Published = true },
            new SdeCategory { CategoryId = 6,  Name = "Ship",      Published = true },
            new SdeCategory { CategoryId = 7,  Name = "Module",    Published = true },
            new SdeCategory { CategoryId = 9,  Name = "Blueprint", Published = true },
            new SdeCategory { CategoryId = 16, Name = "Skill",     Published = true },
            new SdeCategory { CategoryId = 17, Name = "Commodity", Published = true },
            new SdeCategory { CategoryId = 23, Name = "Starbase",  Published = true },
            new SdeCategory { CategoryId = 65, Name = "Structure", Published = true },
            new SdeCategory { CategoryId = 66, Name = "Structure Module", Published = true });
        db.SdeGroups.AddRange(
            new SdeGroup { GroupId = 18,   CategoryId = 4,  Name = "Mineral",    Published = true },
            new SdeGroup { GroupId = 333,  CategoryId = 17, Name = "Datacores",  Published = true },
            new SdeGroup { GroupId = 334,  CategoryId = 17, Name = "Construction Components", Published = true },
            new SdeGroup { GroupId = 25,   CategoryId = 6,  Name = "Frigate",    Published = true },
            new SdeGroup { GroupId = 485,  CategoryId = 6,  Name = "Dreadnought", Published = true },
            new SdeGroup { GroupId = 9901, CategoryId = 7,  Name = "Test Modules", Published = true },
            new SdeGroup { GroupId = 974,  CategoryId = 4,  Name = "Hybrid Polymers", Published = true },
            new SdeGroup { GroupId = 917,  CategoryId = 9,  Name = "Test Blueprints", Published = true },
            new SdeGroup { GroupId = 1304, CategoryId = 17, Name = "Generic Decryptor", Published = true },
            new SdeGroup { GroupId = 404,  CategoryId = 23, Name = "Silo", Published = true },
            new SdeGroup { GroupId = 1404, CategoryId = 65, Name = "Engineering Complex", Published = true },
            new SdeGroup { GroupId = 1708, CategoryId = 66, Name = "Structure Engineering Rig M - Material Efficiency", Published = true },
            new SdeGroup { GroupId = 9902, CategoryId = 17, Name = "Test Junk", Published = true },
            new SdeGroup { GroupId = 270,  CategoryId = 16, Name = "Science", Published = true });

        SdeType T(int id, int group, string name, double volume, int? marketGroup = null, int? meta = null, bool published = true) =>
            new() { TypeId = id, GroupId = group, Name = name, Volume = volume, Published = published, PortionSize = 1,
                    MarketGroupId = marketGroup, MetaGroupId = meta };
        db.SdeTypes.AddRange(
            T(MinA, 18, "Test Mineral A", 0.01), T(MinB, 18, "Test Mineral B", 0.01), T(MinC, 18, "Test Mineral C", 0.01),
            T(Datacore, 333, "Test Datacore", 0.1),
            T(Part, 334, "Test Component", 10, marketGroup: 9_100), T(PartPrint, 917, "Test Component Blueprint", 0.01, marketGroup: 2),
            T(Frig, 25, "Test Frigate", 2_500, marketGroup: 9_200), T(FrigPrint, 917, "Test Frigate Blueprint", 0.01, marketGroup: 2),
            T(Navy, 25, "Test Navy Frigate", 2_500, meta: 4), T(NavyPrint, 917, "Test Navy Frigate Blueprint", 0.01),
            T(ModI, 9901, "Test Module I", 5, meta: 1), T(ModIPrint, 917, "Test Module I Blueprint", 0.01, marketGroup: 2),
            T(ModII, 9901, "Test Module II", 5, meta: 2), T(ModIIPrint, 917, "Test Module II Blueprint", 0.01),
            T(Polymer, 974, "Test Polymer", 1), T(Formula, 917, "Test Polymer Reaction Formula", 0.01, marketGroup: 2),
            T(Dread, 485, "Test Dreadnought", 1_000_000), T(DreadPrint, 917, "Test Dreadnought Blueprint", 0.01, marketGroup: 2),
            T(Silo, 404, "Test Silo", 4_000), T(SiloPrint, 917, "Test Silo Blueprint", 0.01, marketGroup: 2),
            T(Rig, 1708, "Standup M-Set Advanced Component Manufacturing Efficiency I", 10),
            T(Raitaru, 1404, "Raitaru", 1_000),
            T(Decryptor, 1304, "Test Accelerant Decryptor", 1),
            T(Junk, 9902, "Test Junk", 1),
            T(Encryption, 270, "Test Encryption Methods", 0.01), T(Science, 270, "Test Engineering", 0.01),
            T(CapSkill, 270, "Test Capital Construction", 0.01));

        // The market tree: "Manufacture & Research > Components" holds the component, so it is
        // costed in batches of a hundred; ships are not.
        db.SdeMarketGroups.AddRange(
            new SdeMarketGroup { MarketGroupId = 9_000, Name = "Manufacture & Research" },
            new SdeMarketGroup { MarketGroupId = 9_100, ParentGroupId = 9_000, Name = "Components" },
            new SdeMarketGroup { MarketGroupId = 9_200, Name = "Ships" });

        void Makes(int print, string activity, int product, int qty, params (int Mat, int Qty)[] mats)
        {
            db.SdeBlueprintProducts.Add(new SdeBlueprintProduct { TypeId = print, Activity = activity, ProductTypeId = product, Quantity = qty, Probability = 1 });
            foreach (var (mat, q) in mats)
                db.SdeBlueprintMaterials.Add(new SdeBlueprintMaterial { TypeId = print, Activity = activity, MaterialTypeId = mat, Quantity = q });
        }
        Makes(PartPrint,  "manufacturing", Part,    1,   (MinA, 10), (MinB, 5));
        Makes(FrigPrint,  "manufacturing", Frig,    1,   (Part, 3), (MinC, 100));
        Makes(NavyPrint,  "manufacturing", Navy,    1,   (Part, 4), (MinC, 200));
        Makes(ModIPrint,  "manufacturing", ModI,    1,   (MinA, 20));
        Makes(ModIIPrint, "manufacturing", ModII,   1,   (ModI, 1), (MinB, 5));
        Makes(Formula,    "reaction",      Polymer, 200, (MinA, 100), (MinB, 100));
        Makes(DreadPrint, "manufacturing", Dread,   1,   (Part, 50), (Polymer, 10));
        Makes(SiloPrint,  "manufacturing", Silo,    1,   (Silo, 1), (MinA, 1_000));

        // Invention: Module I's print to Module II's, 34%, ten runs a success, two datacores an attempt.
        db.SdeBlueprintProducts.Add(new SdeBlueprintProduct { TypeId = ModIPrint, Activity = "invention", ProductTypeId = ModIIPrint, Quantity = 10, Probability = 0.34 });
        db.SdeBlueprintMaterials.Add(new SdeBlueprintMaterial { TypeId = ModIPrint, Activity = "invention", MaterialTypeId = Datacore, Quantity = 2 });
        // Encryption and one science skill for the invention, and a skill the capital needs that
        // nobody has.
        db.SdeBlueprintSkills.AddRange(
            new SdeBlueprintSkill { TypeId = ModIPrint, Activity = "invention", SkillTypeId = Encryption, Level = 1 },
            new SdeBlueprintSkill { TypeId = ModIPrint, Activity = "invention", SkillTypeId = Science, Level = 1 },
            new SdeBlueprintSkill { TypeId = DreadPrint, Activity = "manufacturing", SkillTypeId = CapSkill, Level = 1 });
        db.SdeBlueprints.AddRange(
            new SdeBlueprint { TypeId = ModIPrint, MaxProductionLimit = 300 },
            new SdeBlueprint { TypeId = PartPrint, MaxProductionLimit = 1_000 },
            new SdeBlueprint { TypeId = FrigPrint, MaxProductionLimit = 10 });

        // Seconds a run, before any bonus.
        db.HoboBlueprintActivities.AddRange(
            new HoboBlueprintActivity { TypeId = PartPrint,  Activity = "manufacturing", Time = 600 },
            new HoboBlueprintActivity { TypeId = FrigPrint,  Activity = "manufacturing", Time = 3_600 },
            new HoboBlueprintActivity { TypeId = Formula,    Activity = "reaction",      Time = 10_800 },
            new HoboBlueprintActivity { TypeId = ModIPrint,  Activity = "copying",       Time = 480 },
            new HoboBlueprintActivity { TypeId = ModIPrint,  Activity = "invention",     Time = 3_000 });

        // The rig: 2% material efficiency, 1.9 times that in low security. The Raitaru's role
        // bonus to time: 15% off.
        db.SdeTypeDogmaAttributes.AddRange(
            new SdeTypeDogmaAttribute { TypeId = Rig, AttributeId = 2594, Value = -2.0 },
            new SdeTypeDogmaAttribute { TypeId = Rig, AttributeId = 2593, Value = -20.0 },
            new SdeTypeDogmaAttribute { TypeId = Rig, AttributeId = 2356, Value = 1.9 },
            new SdeTypeDogmaAttribute { TypeId = Raitaru, AttributeId = 2602, Value = 0.85 },
            new SdeTypeDogmaAttribute { TypeId = Decryptor, AttributeId = 1112, Value = 1.9 },
            new SdeTypeDogmaAttribute { TypeId = Decryptor, AttributeId = 1113, Value = 2 },
            new SdeTypeDogmaAttribute { TypeId = Decryptor, AttributeId = 1114, Value = 10 },
            new SdeTypeDogmaAttribute { TypeId = Decryptor, AttributeId = 1124, Value = 1 });

        db.Corporations.Add(new Corporation { Id = OwnCorp, Name = "Test Corp", Ticker = "TST", IsPersonal = true });
        db.Characters.Add(new Character { Id = PilotA, Name = "Pilot A", CorporationId = OwnCorp });
        db.Characters.Add(new Character { Id = PilotB, Name = "Pilot B", CorporationId = OwnCorp });
        db.WorklistIndyChars.Add(new WorklistIndyChar { CharacterId = PilotA, CharacterName = "Pilot A", Manufacturing = true, Reactions = true, Science = true });

        // The park: a rigged Raitaru in Sys-Lima, the catch-all and the components' yard; a second
        // in low-security Sys-Mike; an Athanor for reactions; a lab. All linked to a station.
        db.IndyParks.Add(new IndyPark { Id = Park, Name = "Test Park", IsDefault = true, DefaultStructureId = Factory });
        db.IndyStructures.AddRange(
            new IndyStructure { Id = Factory, ParkId = Park, DisplayName = "Factory", StructureTypeKey = "raitaru", SystemName = "Sys-Lima",
                                SecurityClass = "highsec", FacilityTax = 1m, RealStructureId = Yard, RealStructureName = NameOf(Yard) },
            new IndyStructure { Id = LowFactory, ParkId = Park, DisplayName = "Low Factory", StructureTypeKey = "raitaru", SystemName = "Sys-Mike",
                                SecurityClass = "lowsec", FacilityTax = 0m, RealStructureId = LowYard, RealStructureName = NameOf(LowYard) },
            new IndyStructure { Id = Refinery, ParkId = Park, DisplayName = "Refinery", StructureTypeKey = "athanor", SystemName = "Sys-Lima",
                                SecurityClass = "highsec", FacilityTax = 0m, RealStructureId = Yard, RealStructureName = NameOf(Yard) },
            new IndyStructure { Id = Lab, ParkId = Park, DisplayName = "Lab", StructureTypeKey = "raitaru", SystemName = "Sys-Lima",
                                SecurityClass = "highsec", FacilityTax = 0m, RealStructureId = Yard, RealStructureName = NameOf(Yard) });
        db.IndyStructureRigs.AddRange(
            new IndyStructureRig { Id = 1, StructureId = Factory, SlotIndex = 0, RigTypeId = Rig },
            new IndyStructureRig { Id = 2, StructureId = LowFactory, SlotIndex = 0, RigTypeId = Rig });
        db.IndyCategoryAssignments.AddRange(
            new IndyCategoryAssignment { Id = 1, ParkId = Park, CategoryKey = "adv_components", StructureId = Factory },
            new IndyCategoryAssignment { Id = 2, ParkId = Park, CategoryKey = "react_composite", StructureId = Refinery },
            new IndyCategoryAssignment { Id = 3, ParkId = Park, CategoryKey = "bp_invention", StructureId = Lab },
            new IndyCategoryAssignment { Id = 4, ParkId = Park, CategoryKey = "bp_copying", StructureId = Lab },
            // Listed, and nothing chosen for it yet: falls through to the catch-all.
            new IndyCategoryAssignment { Id = 5, ParkId = Park, CategoryKey = "capital_ships", StructureId = null });

        // System cost indices, and the adjusted prices every job's value is measured in.
        db.IndustryCostIndices.AddRange(
            new IndustryCostIndex { SolarSystemId = SysYard, Activity = "manufacturing", CostIndex = 0.05 },
            new IndustryCostIndex { SolarSystemId = SysYard, Activity = "reaction",      CostIndex = 0.02 },
            new IndustryCostIndex { SolarSystemId = SysYard, Activity = "invention",     CostIndex = 0.04 },
            new IndustryCostIndex { SolarSystemId = SysYard, Activity = "copying",       CostIndex = 0.03 },
            new IndustryCostIndex { SolarSystemId = SysLow,  Activity = "manufacturing", CostIndex = 0.10 });
        db.EsiAdjustedPrices.AddRange(
            new EsiAdjustedPrice { TypeId = MinA, AdjustedPrice = 5 },
            new EsiAdjustedPrice { TypeId = MinB, AdjustedPrice = 10 },
            new EsiAdjustedPrice { TypeId = MinC, AdjustedPrice = 2 },
            new EsiAdjustedPrice { TypeId = Part, AdjustedPrice = 200 },
            new EsiAdjustedPrice { TypeId = ModI, AdjustedPrice = 150 },
            new EsiAdjustedPrice { TypeId = Polymer, AdjustedPrice = 20 });

        // The manufacturing market: config 1, sell prices.
        db.MarketPricingConfigs.Add(new MarketPricingConfig { Id = 1, Method = "Test", LocationName = "Sys-Kilo", LocationId = Hub, PriceType = "Sell", IsEnabled = true });
        db.MarketDefaultSettings.Add(new MarketDefaultSettings
        {
            Id = 1, AssetValueConfigId = 1, AssetValuePriceType = "Sell", ManufacturingConfigId = 1, ManufacturingPriceType = "Sell",
            MissingPriceMarkupPct = 10m, ContractCheckEnabled = true, ContractCheckPct = 50m, ContractMinCountEnabled = false, ContractMinCount = 3,
        });
        foreach (var (typeId, sell) in new (int, double)[]
                 { (MinA, 6), (MinB, 12), (MinC, 3), (Datacore, 1_000), (Part, 400), (Frig, 50_000), (Navy, 5_000_000), (ModI, 900), (Decryptor, 30_000) })
            db.MarketItemPrices.Add(new MarketItemPrice { ConfigId = 1, TypeId = typeId, SellPrice = sell, BuyPrice = sell / 2, Midpoint = sell * 0.75 });

        // The navy hull's copy: a million a run at ME0.
        db.ContractBpcPrices.Add(new ContractBpcPrice { TypeId = NavyPrint, Me = 0, BestPerRun = 1_000_000m, Avg30PerRun = 900_000m, ActiveCount = 2, UpdatedAt = DateTimeOffset.UtcNow });

        await db.SaveChangesAsync();
    }
}

/// <summary>What a scenario adds: stock, rules, jobs, prints, skills.</summary>
sealed class Seed(AppDbContext db)
{
    private static long _item = 2_000_000_000;
    private static int  _id   = 1_000;

    public AppDbContext Db => db;
    public static int NextId() => Interlocked.Increment(ref _id);

    public long Asset(long site, int typeId, int qty, long owner = Map.PilotA, string ownerType = "character")
    {
        var id = Interlocked.Increment(ref _item);
        db.EsiAssets.Add(new CharacterAsset
        {
            ItemId = id, OwnerId = owner, OwnerType = ownerType, TypeId = typeId, Quantity = qty,
            LocationId = site, LocationType = "station", LocationFlag = "Hangar", RootLocationId = site, RootLocationType = "station",
        });
        return id;
    }

    public int Group(string name, params (int TypeId, int Target)[] items)
    {
        var id = NextId();
        db.InvLevelGroups.Add(new InvLevelGroup { Id = id, Name = name, Multiplier = 1 });
        foreach (var (typeId, target) in items)
            db.InvLevelItems.Add(new InvLevelItem { Id = NextId(), GroupId = id, TypeId = typeId, TargetQuantity = target });
        return id;
    }

    /// <summary>A stock rule: keep these at their targets, by building or by buying.</summary>
    public int Rule(string action, bool final, params (int TypeId, int Target)[] items)
    {
        var group = Group(action + " stock", items);
        db.WorklistInvRules.Add(new WorklistInvRule
        {
            Id = NextId(), GroupId = group, Action = action, Enabled = true, ThresholdPercent = 100, FillTargetPercent = 100,
            IsFinalProduct = final,
        });
        return group;
    }

    public long Print(long site, int typeId, bool original, int runs = 10, int me = 10, int te = 20, long owner = Map.PilotA)
    {
        var id = Interlocked.Increment(ref _item);
        db.EsiBlueprints.Add(new CharacterBlueprint
        {
            ItemId = id, OwnerId = owner, OwnerType = "character", TypeId = typeId, LocationId = site, LocationFlag = "Hangar",
            Quantity = original ? -1 : -2, Runs = original ? -1 : runs, MaterialEfficiency = me, TimeEfficiency = te,
        });
        db.EsiAssets.Add(new CharacterAsset
        {
            ItemId = id, OwnerId = owner, OwnerType = "character", TypeId = typeId, Quantity = 1, IsSingleton = true,
            IsBlueprintCopy = original ? null : true, LocationId = site, LocationType = "station", LocationFlag = "Hangar",
            RootLocationId = site, RootLocationType = "station",
        });
        return id;
    }

    public void Skill(long pilot, int skill, int level) =>
        db.EsiSkills.Add(new StoredSkill { CharacterId = pilot, SkillId = skill, TrainedSkillLevel = level, ActiveSkillLevel = level });

    public void Job(long site, int printType, int productType, int runs, int activity = 1, string status = "active", long installer = Map.PilotA,
                    DateTimeOffset? end = null)
    {
        var now = DateTimeOffset.UtcNow;
        db.EsiIndustryJobs.Add(new IndustryJob
        {
            JobId = NextId(), OwnerId = installer, OwnerType = "character", InstallerId = installer,
            FacilityId = site, StationId = site, ActivityId = activity, BlueprintTypeId = printType,
            BlueprintLocationId = site, OutputLocationId = site, Runs = runs, ProductTypeId = productType, Status = status,
            StartDate = now.AddHours(-1), EndDate = end ?? now.AddDays(1),
        });
    }

    public void Pref(string key, string value) => db.AppPreferences.Add(new AppPreference { Key = key, Value = value });

    public void Override(int typeId, decimal? build = null, decimal? market = null, decimal? contract = null) =>
        db.PriceOverrides.Add(new PriceOverride { TypeId = typeId, TypeName = "", BuildCost = build, MarketValue = market, ContractValue = contract, UpdatedAt = DateTimeOffset.UtcNow });
}

/// <summary>One scenario's database and every service the checks drive, wired as the app wires them.</summary>
sealed class World : IAsyncDisposable
{
    public required string Path { get; init; }
    public required CheckDbFactory Factory { get; init; }
    public required ServiceProvider Services { get; init; }
    public required FakeHttp Http { get; init; }

    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    public static DbContextOptions<AppDbContext> Options(string path) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False", AppDb.KeepCollectionParameter)
            .Options;

    public static async Task<World> CreateAsync(string template, string dir, Action<Seed>? seed = null)
    {
        var path = System.IO.Path.Combine(dir, $"{Guid.NewGuid():N}.db");
        File.Copy(template, path);
        var options = Options(path);

        if (seed is not null)
        {
            await using var db = new AppDbContext(options);
            seed(new Seed(db));
            await db.SaveChangesAsync();
        }

        var factory = new CheckDbFactory(options);
        var http    = new FakeHttp();
        var services = new ServiceCollection();
        services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        services.AddScoped(_ => new AppDbContext(options));
        services.AddSingleton<IHttpClientFactory>(http);
        services.AddSingleton<AppErrorLogger>();
        services.AddSingleton<AppPreferencesService>();
        services.AddSingleton<ApiActivityLog>();
        services.AddSingleton<InvLevelService>();
        services.AddSingleton<ProductionCalculatorService>();
        services.AddSingleton<ProductionPlanner>();
        services.AddSingleton<SystemGraph>();
        services.AddSingleton<MarketCompetitionService>();
        services.AddSingleton<MarketOrdersService>();
        services.AddSingleton<StandingBuyOrderService>();
        services.AddSingleton<BuildCostService>();
        services.AddSingleton<OrderFulfilmentService>();
        services.AddSingleton<OrderContractFinder>();
        services.AddSingleton<ContractNameResolver>();
        services.AddSingleton<EveConsole.Api.EsiClient>();
        services.AddSingleton(_ => http.CreateClient("auth"));
        services.AddSingleton<EveConsole.Auth.EsiAuthService>();
        services.AddSingleton<WorklistMarketAltService>();
        services.AddSingleton<WorklistSettings>();
        services.AddSingleton<WorklistCorpAltService>();
        services.AddSingleton<IndustryAssignmentService>(sp => new IndustryAssignmentService(factory, sp.GetRequiredService<AppErrorLogger>()));
        services.AddSingleton<IndustryBlueprintService>();
        services.AddSingleton<IndustryTimeService>();
        services.AddSingleton<IndustryDemandService>();
        services.AddSingleton<ReprocessingYields>();
        services.AddSingleton<MaterialSubstitutionService>();
        services.AddSingleton<OutbidOrderService>();
        services.AddSingleton<JumpDistanceService>();
        services.AddSingleton<ItemContentionService>(sp => new ItemContentionService(factory, sp.GetRequiredService<WorklistSettings>(), sp.GetRequiredService<LogisticsGenerator>()));
        services.AddSingleton<InventionService>();
        services.AddSingleton<IndustryJobGenerator>();
        services.AddSingleton<EveConsole.Services.Pi.PiTaxService>();
        services.AddSingleton<EveConsole.Services.Pi.PiSettings>();
        services.AddSingleton<EveConsole.Services.Pi.PiService>();
        services.AddSingleton<EveConsole.Services.Pi.PiVisitService>();
        services.AddSingleton<MaterialPurchaseGenerator>();
        services.AddSingleton<IWorklistGenerator, PiGenerator>();
        services.AddSingleton<InventionGenerator>();
        services.AddSingleton<LogisticsGenerator>();
        services.AddSingleton<CompletedJobsGenerator>();
        services.AddSingleton<InventoryLevelGenerator>();
        services.AddSingleton<IWorklistGenerator>(sp => sp.GetRequiredService<InventoryLevelGenerator>());
        services.AddSingleton<IWorklistGenerator>(sp => sp.GetRequiredService<MaterialPurchaseGenerator>());
        services.AddSingleton<IWorklistGenerator>(sp => sp.GetRequiredService<LogisticsGenerator>());
        services.AddSingleton<IWorklistGenerator>(sp => sp.GetRequiredService<IndustryJobGenerator>());
        services.AddSingleton<IWorklistGenerator>(sp => sp.GetRequiredService<CompletedJobsGenerator>());
        services.AddSingleton<IWorklistGenerator>(sp => sp.GetRequiredService<InventionGenerator>());
        // The generators Generators.cs is about, and the readings the Bottlenecks tab takes of a run.
        services.AddSingleton<IWorklistGenerator, TransferGenerator>();
        services.AddSingleton<IWorklistGenerator, RefiningGenerator>();
        services.AddSingleton<IWorklistGenerator, AssetSafetyGenerator>();
        services.AddSingleton<IWorklistGenerator, StandingBuyOrderGenerator>();
        services.AddSingleton<BottleneckService>();
        services.AddSingleton(sp => new HaulPressureService(factory, sp.GetRequiredService<WorklistSettings>(), sp.GetRequiredService<LogisticsGenerator>()));
        services.AddSingleton<WorklistService>();
        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<AppPreferencesService>().LoadAsync();

        return new World { Path = path, Factory = factory, Services = provider, Http = http };
    }

    /// <summary>More stock or settings, between two runs.</summary>
    public async Task AddAsync(Action<Seed> seed)
    {
        await using var db = Factory.CreateDbContext();
        seed(new Seed(db));
        await db.SaveChangesAsync();
        await Get<AppPreferencesService>().LoadAsync();
    }

    public async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var db = Factory.CreateDbContext();
        return await read(db);
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        try { File.Delete(Path); }
        catch (IOException) { /* still held: the scratch folder goes at the end */ }
    }
}

/// <summary>A context per call over the throwaway database, as the app's factory gives them.</summary>
sealed class CheckDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext() => new(options);
}

/// <summary>
/// The "esi" client the build costs fetch through, answering from a table of canned bodies by path.
/// A path with no body is a 500, which is how a fetch that fails is made.
/// </summary>
sealed class FakeHttp : IHttpClientFactory
{
    public Dictionary<string, string> Bodies { get; } = [];
    public List<string> Asked { get; } = [];

    public HttpClient CreateClient(string name) =>
        new(new Handler(this)) { BaseAddress = new Uri("https://esi.invalid/latest/") };

    private sealed class Handler(FakeHttp owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath.Replace("/latest/", "");
            lock (owner.Asked) owner.Asked.Add(path);
            return Task.FromResult(owner.Bodies.TryGetValue(path, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }
}
