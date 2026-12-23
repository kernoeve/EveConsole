using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The made-up map every scenario starts from, and the ids it is drawn with.
///
/// <para>Five systems: Alpha, Bravo, Charlie and Delta joined by gates in a line, so Charlie is one
/// jump from Bravo and Delta and two from Alpha; Echo has no gates at all and is out of reach. Every
/// station is an NPC station (ids in the NPC range), which a capital hull can dock at.</para>
/// </summary>
static class Map
{
    public const int Region = 10_900_001, Constellation = 20_900_001;
    public const int SysA = 30_900_001, SysB = 30_900_002, SysC = 30_900_003, SysD = 30_900_004, SysE = 30_900_005;

    // Stations, by the system they are in.
    public const long HubA   = 60_900_001;   // Alpha: the market hub
    public const long DepotA = 60_900_002;   // Alpha: a second station in the hub's system
    public const long YardB  = 60_900_011;   // Bravo: the park's factory in the job scenarios
    public const long YardC  = 60_900_021;   // Charlie
    public const long AnnexC = 60_900_022;   // Charlie: a second station there
    public const long PostD  = 60_900_031;   // Delta
    public const long FarE   = 60_900_041;   // Echo: no gate route

    // Types.
    public const int MinA = 900_001, MinB = 900_002, MinC = 900_003;      // 0.01 m³ minerals
    public const int Crate = 900_010;                                     // 1,000 m³
    public const int Huge  = 900_011;                                     // 400,000 m³: bigger than a contract
    public const int Ore = 900_020, Ice = 900_021;                        // raw material
    public const int Dread = 900_030;                                     // a capital hull
    public const int Hauler = 900_040, Shuttle = 900_041;                 // a hauler, and something that is not
    public const int Part = 900_050, PartPrint = 900_051;                 // a component and its blueprint
    public const int MinAPrint = 900_052;                                 // an unpublished print that "makes" MinA

    public const long PilotA = 90_900_001, PilotB = 90_900_002;
    public const int  OwnCorp = 98_900_001, OtherCorp = 98_900_002;
    public const int  Park = 1;
    public const int  FactoryStructure = 1;   // the park's IndyStructure linked to YardB

    public static readonly (long Id, int System, string Name)[] Stations =
    [
        (HubA,   SysA, "Sys-Alpha I - Hub"),
        (DepotA, SysA, "Sys-Alpha II - Depot"),
        (YardB,  SysB, "Sys-Bravo I - Yard"),
        (YardC,  SysC, "Sys-Charlie I - Yard"),
        (AnnexC, SysC, "Sys-Charlie II - Annex"),
        (PostD,  SysD, "Sys-Delta I - Post"),
        (FarE,   SysE, "Sys-Echo I - Far Post"),
    ];

    public static string NameOf(long station) => Stations.First(s => s.Id == station).Name;

    /// <summary>Builds the map once; each scenario copies the file.</summary>
    public static async Task CreateTemplateAsync(string path)
    {
        await using var db = new AppDbContext(World.Options(path));
        await db.Database.EnsureCreatedAsync();

        var systems = new[] { (SysA, "Sys-Alpha"), (SysB, "Sys-Bravo"), (SysC, "Sys-Charlie"), (SysD, "Sys-Delta"), (SysE, "Sys-Echo") };
        foreach (var (id, name) in systems)
            db.SdeSolarSystems.Add(new SdeSolarSystem { SolarSystemId = id, Name = name, RegionId = Region, ConstellationId = Constellation, Security = 0.5 });

        // A gate each way between neighbours: A-B, B-C, C-D.
        var gate = 50_900_000;
        foreach (var (a, b) in new[] { (SysA, SysB), (SysB, SysC), (SysC, SysD) })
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
            new SdeCategory { CategoryId = 9,  Name = "Blueprint", Published = true },
            new SdeCategory { CategoryId = 17, Name = "Commodity", Published = true },
            new SdeCategory { CategoryId = 25, Name = "Asteroid",  Published = true });
        db.SdeGroups.AddRange(
            new SdeGroup { GroupId = 18,  CategoryId = 4,  Name = "Mineral",   Published = true },
            new SdeGroup { GroupId = 462, CategoryId = 25, Name = "Test Ore Group", Published = true },
            new SdeGroup { GroupId = 465, CategoryId = 25, Name = "Ice",       Published = true },
            new SdeGroup { GroupId = 485, CategoryId = 6,  Name = "Dreadnought", Published = true },
            new SdeGroup { GroupId = 28,  CategoryId = 6,  Name = "Hauler",    Published = true },
            new SdeGroup { GroupId = 31,  CategoryId = 6,  Name = "Shuttle",   Published = true },
            new SdeGroup { GroupId = 334, CategoryId = 17, Name = "Construction Components", Published = true },
            new SdeGroup { GroupId = 917, CategoryId = 9,  Name = "Test Blueprints", Published = true });

        // A market group on the print makes it one bought as an original, rather than a copy
        // the build consumes.
        SdeType T(int id, int group, string name, double volume, bool published = true, int? marketGroup = null) =>
            new() { TypeId = id, GroupId = group, Name = name, Volume = volume, Published = published, PortionSize = 1,
                    MarketGroupId = marketGroup };
        db.SdeTypes.AddRange(
            T(MinA, 18, "Test Mineral A", 0.01), T(MinB, 18, "Test Mineral B", 0.01), T(MinC, 18, "Test Mineral C", 0.01),
            T(Crate, 18, "Test Crate", 1_000), T(Huge, 18, "Test Monolith", 400_000),
            T(Ore, 462, "Test Ore", 0.1), T(Ice, 465, "Test Ice", 1_000),
            T(Dread, 485, "Test Dreadnought", 1_000_000),
            T(Hauler, 28, "Test Hauler", 20_000), T(Shuttle, 31, "Test Shuttle", 500),
            T(Part, 334, "Test Component", 10), T(PartPrint, 917, "Test Component Blueprint", 0.01, marketGroup: 2),
            T(MinAPrint, 917, "Test Mineral A Blueprint", 0.01, published: false));

        // The component: one a run, from ten of Mineral A and five of Mineral B.
        db.SdeBlueprintProducts.Add(new SdeBlueprintProduct { TypeId = PartPrint, Activity = "manufacturing", ProductTypeId = Part, Quantity = 1, Probability = 1 });
        db.SdeBlueprintMaterials.Add(new SdeBlueprintMaterial { TypeId = PartPrint, Activity = "manufacturing", MaterialTypeId = MinA, Quantity = 10 });
        db.SdeBlueprintMaterials.Add(new SdeBlueprintMaterial { TypeId = PartPrint, Activity = "manufacturing", MaterialTypeId = MinB, Quantity = 5 });
        // Unpublished, so never planned from, but a running job off it still has an output per run.
        db.SdeBlueprintProducts.Add(new SdeBlueprintProduct { TypeId = MinAPrint, Activity = "manufacturing", ProductTypeId = MinA, Quantity = 100, Probability = 1 });

        db.Corporations.Add(new Corporation { Id = OwnCorp,   Name = "Test Corp",  Ticker = "TST", IsPersonal = true });
        db.Corporations.Add(new Corporation { Id = OtherCorp, Name = "Other Corp", Ticker = "OTH", IsPersonal = false });
        db.Characters.Add(new Character { Id = PilotA, Name = "Pilot A", CorporationId = OwnCorp });
        db.Characters.Add(new Character { Id = PilotB, Name = "Pilot B", CorporationId = OwnCorp });

        // Someone to run jobs, or the plan has nothing to plan for. No science: invention stays out.
        db.WorklistIndyChars.Add(new WorklistIndyChar { CharacterId = PilotA, CharacterName = "Pilot A", Manufacturing = true, Reactions = true, Science = false });

        db.IndyParks.Add(new IndyPark { Id = Park, Name = "Test Park", IsDefault = true });
        await db.SaveChangesAsync();
    }
}

/// <summary>What a scenario adds to the map: stock, levels, jobs, prints.</summary>
sealed class Seed(AppDbContext db)
{
    private static long _item = 1_000_000_000;
    private static int  _id   = 100;

    public AppDbContext Db => db;

    public static int NextId() => Interlocked.Increment(ref _id);

    public long Asset(long site, int typeId, int qty, long owner = Map.PilotA, string ownerType = "character")
    {
        var id = Interlocked.Increment(ref _item);
        db.EsiAssets.Add(new CharacterAsset
        {
            ItemId = id, OwnerId = owner, OwnerType = ownerType, TypeId = typeId, Quantity = qty,
            LocationId = site, LocationType = "station", LocationFlag = "Hangar",
            RootLocationId = site, RootLocationType = "station",
        });
        return id;
    }

    /// <summary>An inventory level group of (type, target) items; its id.</summary>
    public int Group(string name, int multiplier, params (int TypeId, int Target)[] items)
    {
        var id = NextId();
        db.InvLevelGroups.Add(new InvLevelGroup { Id = id, Name = name, Multiplier = multiplier });
        foreach (var (typeId, target) in items)
            db.InvLevelItems.Add(new InvLevelItem { Id = NextId(), GroupId = id, TypeId = typeId, TargetQuantity = target });
        return id;
    }

    /// <summary>A station level: keep the group's stock at the station.</summary>
    public int Level(long station, int group, bool acceptsSurplus = false, bool enabled = true)
    {
        var id = NextId();
        db.WorklistStationLevels.Add(new WorklistStationLevel
        {
            Id = id, GroupId = group, LocationId = station, LocationName = Map.NameOf(station),
            AcceptsSurplus = acceptsSurplus, Enabled = enabled,
        });
        return id;
    }

    /// <summary>A stock level of one item at the given target, for a build rule.</summary>
    public void BuildRule(int typeId, int target, double threshold = 100)
    {
        var group = Group("Built stock", 1, (typeId, target));
        db.WorklistInvRules.Add(new WorklistInvRule
        {
            Id = NextId(), GroupId = group, Action = "Build", Enabled = true,
            ThresholdPercent = threshold, FillTargetPercent = 100,
        });
    }

    /// <summary>Links the park to a factory at <paramref name="site"/>, its default structure.</summary>
    public void Factory(long site)
    {
        db.IndyStructures.Add(new IndyStructure
        {
            Id = Map.FactoryStructure, ParkId = Map.Park, DisplayName = "Factory", StructureTypeKey = "raitaru",
            SystemName = "Sys-Bravo", SecurityClass = "highsec", RealStructureId = site, RealStructureName = Map.NameOf(site),
        });
        var park = db.IndyParks.Single(p => p.Id == Map.Park);
        park.DefaultStructureId = Map.FactoryStructure;
    }

    /// <summary>A park facility for one processing route (or "reprocessing" for all of them).</summary>
    public void Processing(string categoryKey, long site)
    {
        var id = NextId();
        db.IndyStructures.Add(new IndyStructure
        {
            Id = id, ParkId = Map.Park, DisplayName = "Refinery " + id, StructureTypeKey = "athanor",
            RealStructureId = site, RealStructureName = Map.NameOf(site),
        });
        db.IndyCategoryAssignments.Add(new IndyCategoryAssignment { Id = NextId(), ParkId = Map.Park, CategoryKey = categoryKey, StructureId = id });
    }

    /// <summary>
    /// A print the player owns, as both polls list it: a blueprint row, and an asset row with the
    /// same item id. One installed in a job (<paramref name="busy"/>) is in no asset list.
    /// </summary>
    public long Print(long site, int typeId, bool original, int runs = 10, long owner = Map.PilotA, int me = 10, bool busy = false)
    {
        var id = Interlocked.Increment(ref _item);
        db.EsiBlueprints.Add(new CharacterBlueprint
        {
            ItemId = id, OwnerId = owner, OwnerType = "character", TypeId = typeId, LocationId = site,
            LocationFlag = "Hangar", Quantity = original ? -1 : -2, Runs = original ? -1 : runs,
            MaterialEfficiency = me, TimeEfficiency = 20,
        });
        if (!busy)
            db.EsiAssets.Add(new CharacterAsset
            {
                ItemId = id, OwnerId = owner, OwnerType = "character", TypeId = typeId, Quantity = 1, IsSingleton = true,
                IsBlueprintCopy = original ? null : true, LocationId = site, LocationType = "station", LocationFlag = "Hangar",
                RootLocationId = site, RootLocationType = "station",
            });
        return id;
    }

    public void Pref(string key, string value) => db.AppPreferences.Add(new AppPreference { Key = key, Value = value });

    /// <summary>When the owner's asset list was current: what in-flight cargo and ticks are measured against.</summary>
    public void AssetClock(long owner, DateTimeOffset asOf) =>
        db.AssetSnapshots.Add(new AssetSnapshot { OwnerId = owner, OwnerType = "character", Kind = "assets", AsOf = asOf, PolledAt = asOf });

    public void Status(long pilot, int system, long? station, int? shipType, bool online = true, long? shipItem = null) =>
        db.CharacterStatuses.Add(new CharacterStatus
        {
            CharacterId = pilot, Online = online, SolarSystemId = system, StationId = station,
            ShipTypeId = shipType, ShipItemId = shipItem,
        });

    /// <summary>A ship of the pilot's, assembled, and cargo in its hold.</summary>
    public long Ship(long site, int hullType, params (int TypeId, int Qty)[] cargo)
    {
        var ship = Interlocked.Increment(ref _item);
        db.EsiAssets.Add(new CharacterAsset
        {
            ItemId = ship, OwnerId = Map.PilotA, OwnerType = "character", TypeId = hullType, Quantity = 1, IsSingleton = true,
            LocationId = site, LocationType = "station", LocationFlag = "Hangar", RootLocationId = site, RootLocationType = "station",
        });
        foreach (var (typeId, qty) in cargo)
            db.EsiAssets.Add(new CharacterAsset
            {
                ItemId = Interlocked.Increment(ref _item), OwnerId = Map.PilotA, OwnerType = "character", TypeId = typeId,
                Quantity = qty, LocationId = ship, LocationType = "item", LocationFlag = "Cargo",
                RootLocationId = site, RootLocationType = "station",
            });
        return ship;
    }

    /// <summary>Goods entered as a courier's cargo, ticked but not yet matched to a contract: out.</summary>
    public void Courier(long from, long to, int typeId, long qty, long owner = Map.PilotA) =>
        db.CourierCargo.Add(new CourierCargo
        {
            ContractId = 0, FromId = from, ToId = to, TypeId = typeId, Quantity = qty,
            OwnerType = "character", OwnerId = owner, AddedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
        });

    /// <summary>A leg ticked off at a loop's stop: picked up, and delivered if given.</summary>
    public void Tick(long pilot, long from, long to, int typeId, long units, DateTimeOffset picked, DateTimeOffset? delivered) =>
        db.HaulMarks.Add(new HaulMark
        {
            PilotId = pilot, FromId = from, ToId = to, TypeId = typeId, Units = units,
            OwnerType = "character", OwnerId = pilot, PickedAt = picked, DeliveredAt = delivered,
        });

    /// <summary>A running job: <paramref name="runs"/> of the print's output, delivering at the facility.</summary>
    public void Job(long facility, int printType, int productType, int runs, long printItem = 0, string status = "active")
    {
        var now = DateTimeOffset.UtcNow;
        db.EsiIndustryJobs.Add(new IndustryJob
        {
            JobId = NextId(), OwnerId = Map.PilotA, OwnerType = "character", InstallerId = Map.PilotA,
            FacilityId = facility, StationId = facility, ActivityId = 1, BlueprintId = printItem,
            BlueprintTypeId = printType, BlueprintLocationId = facility, OutputLocationId = facility,
            Runs = runs, ProductTypeId = productType, Status = status,
            StartDate = now.AddHours(-1), EndDate = now.AddDays(1),
        });
    }

    /// <summary>Prices for the asset valuation: a config, the sell side, and these prices.</summary>
    public void Prices(params (int TypeId, double Sell)[] prices)
    {
        db.MarketDefaultSettings.Add(new MarketDefaultSettings { Id = 1, AssetValueConfigId = 1, AssetValuePriceType = MarketPriceType.Sell });
        foreach (var (typeId, sell) in prices)
            db.MarketItemPrices.Add(new MarketItemPrice { ConfigId = 1, TypeId = typeId, SellPrice = sell, BuyPrice = sell / 2, Midpoint = sell * 0.75 });
    }

    public void CharacterLevel(long station, int group, long character) =>
        db.WorklistCharacterLevels.Add(new WorklistCharacterLevel
        {
            Id = NextId(), GroupId = group, LocationId = station, LocationName = Map.NameOf(station),
            CharacterId = character, Enabled = true,
        });

    public void ScopeStation(long station) =>
        db.WorklistIndyScopeStations.Add(new WorklistIndyScopeStation { Id = NextId(), LocationId = station, LocationName = Map.NameOf(station) });
}

/// <summary>One scenario's database and the generator over it.</summary>
sealed class World : IAsyncDisposable
{
    public required string Path { get; init; }
    public required CheckDbFactory Factory { get; init; }
    public required AppPreferencesService Prefs { get; init; }
    public required WorklistSettings Settings { get; init; }
    public required LogisticsGenerator Gen { get; init; }
    public required ServiceProvider Services { get; init; }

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

        var factory  = new CheckDbFactory(options);
        var services = new ServiceCollection()
            .AddScoped(_ => new AppDbContext(options))
            .BuildServiceProvider();
        var scopes   = services.GetRequiredService<IServiceScopeFactory>();

        var errors   = new AppErrorLogger(scopes);
        var prefs    = new AppPreferencesService(scopes);
        await prefs.LoadAsync();
        var settings = new WorklistSettings(prefs);
        var production = new ProductionCalculatorService(factory);

        var gen = new LogisticsGenerator(
            factory,
            new IndustryBlueprintService(factory),
            new IndustryAssignmentService(factory, errors),
            new IndustryDemandService(new InvLevelService(factory), production, settings),
            new InventionService(factory),
            new JumpDistanceService(factory),
            production,
            settings,
            errors);

        return new World { Path = path, Factory = factory, Prefs = prefs, Settings = settings, Gen = gen, Services = services };
    }

    /// <summary>More stock or settings, between two runs of the same generator.</summary>
    public async Task AddAsync(Action<Seed> seed)
    {
        await using var db = Factory.CreateDbContext();
        seed(new Seed(db));
        await db.SaveChangesAsync();
        await Prefs.LoadAsync();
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
