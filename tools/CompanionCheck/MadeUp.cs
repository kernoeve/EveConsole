using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>Enough of invented people's doings for each of the phone's screens to have something on it.</summary>
internal static class MadeUp
{
    public const long Second = 90_000_002, Third = 90_000_003;
    public const int  Corp = 98_000_001, Station = 60_000_001, OtherStation = 60_000_002;
    public const string StationName = "Example VI - Moon 1 - Example Works", OtherName = "Sample II - Sample Trade Post";

    public static void Fill(AppDbContext db, DateTimeOffset now)
    {
        db.Corporations.Add(new Corporation { Id = Corp, Name = "Example Corporation", Ticker = "EXMPL", AuthCharacterId = World.Pilot, LastUpdated = now });
        db.Characters.Add(new Character { Id = Second, Name = "Second Example", CorporationId = Corp, RefreshToken = "example", LastUpdated = now });
        db.Characters.Add(new Character { Id = Third, Name = "Third Example With A Rather Long Name", CorporationId = Corp, RefreshToken = "example", LastUpdated = now });

        db.SdeGroups.Add(new SdeGroup { GroupId = 255, CategoryId = 16, Name = "Gunnery", Published = true });
        foreach (var (id, group, name) in new[] { (34, 18, "Tritanium"), (35, 18, "Pyerite"), (587, 25, "Rifter"), (691, 105, "Rifter Blueprint"), (3300, 255, "Gunnery"), (3301, 255, "Small Hybrid Turret"), (11399, 1034, "Morphite") })
            db.SdeTypes.Add(new SdeType { TypeId = id, GroupId = group, Name = name, Volume = 0.01, PortionSize = 1 });
        db.SdeStations.Add(new SdeStation { StationId = Station, Name = StationName, SolarSystemId = 30_000_001, RegionId = 10_000_001, Security = 0.9 });
        db.SdeStations.Add(new SdeStation { StationId = OtherStation, Name = OtherName, SolarSystemId = 30_000_002, RegionId = 10_000_001, Security = 0.5 });

        // ── Alarms ──
        db.Alarms.Add(new Alarm { Id = 1, Name = "Tea is ready", ConditionType = "timer", ConditionJson = "{\"at\":\"18:00\"}", FireCount = 3, LastFiredAt = now.AddHours(-5), CreatedBy = "user" });
        db.Alarms.Add(new Alarm { Id = 2, Name = "Structure under attack", ConditionType = "sql", ConditionJson = "{}", Enabled = false, CreatedBy = "user" });
        db.AlarmEvents.Add(new AlarmEvent { AlarmId = 1, FiredAt = now.AddHours(-5), Summary = "It is 18:00", MatchCount = 1 });

        // ── Skills: one trains, one stands still, one has nothing ──
        for (var i = 0; i < 4; i++)
            db.EsiSkillQueue.Add(new StoredSkillQueueEntry
            {
                CharacterId = World.Pilot, QueuePosition = i, SkillId = i % 2 == 0 ? 3300 : 3301, FinishedLevel = 2 + i / 2,
                StartDate = now.AddHours(i * 30 - 10), FinishDate = now.AddHours(i * 30 + 20), LevelEndSp = 1000,
            });
        db.EsiSkillQueue.Add(new StoredSkillQueueEntry { CharacterId = Second, QueuePosition = 0, SkillId = 3300, FinishedLevel = 5 });

        // ── Jobs ──
        void Job(int id, int activity, int? makes, double begun, double ends, string status, DateTimeOffset? done = null) =>
            db.EsiIndustryJobs.Add(new IndustryJob
            {
                JobId = id, OwnerId = World.Pilot, OwnerType = "character", InstallerId = World.Pilot, FacilityId = Station, StationId = Station, ActivityId = activity, BlueprintId = id,
                BlueprintTypeId = 691, ProductTypeId = makes, Runs = 10, Cost = 1_234_567, Status = status, StartDate = now.AddHours(begun), EndDate = now.AddHours(ends), CompletedDate = done, Duration = 3600,
            });
        Job(1, 1, 587, -30, 12, "active");
        Job(2, 1, 587, -30, -1, "active");
        Job(3, 5, null, -2, 60, "active");
        Job(4, 1, 587, -200, -100, "delivered", now.AddHours(-90));

        // ── Orders ──
        void Order(long id, bool buy, int type, decimal price, int left, int total, double days, bool past = false) =>
            db.EsiMarketOrders.Add(new MarketOrder
            {
                OrderId = id, OwnerId = World.Pilot, OwnerType = "character", TypeId = type, LocationId = Station, VolumeRemain = left, VolumeTotal = total, Price = price, IsBuyOrder = buy, Duration = 90,
                Issued = now.AddDays(days - 90), Range = "station", RegionId = 10_000_001, IsHistory = past, State = past ? "expired" : null,
            });
        Order(1, false, 587, 512_000, 12, 40, 60);
        Order(2, true, 34, 4.05m, 900_000, 1_000_000, 80);
        Order(3, true, 35, 9.1m, 1_000, 500_000, 70);
        Order(4, false, 34, 5.2m, 100, 1_000, -2, past: true);
    }
}

/// <summary>A task of each sort the Worklist has a shape for.</summary>
internal sealed class MadeUpTasks : IWorklistGenerator
{
    public string Id => "made-up";
    public string DisplayName => "Made up";

    public Task<List<WorklistItem>> GenerateAsync(CancellationToken ct = default) => Task.FromResult<List<WorklistItem>>(
    [
        new()
        {
            Key = "made-up:buy", Source = Id, Kind = WorklistKind.Buy, Title = "Buy 1,000,000 Tritanium", Detail = "Two jobs need it. None is on order.", CharacterId = World.Pilot, CharacterName = "Example Pilot",
            LocationId = MadeUp.Station, LocationName = MadeUp.StationName, TypeId = 34, TypeName = "Tritanium", Quantity = 1_000_000, Value = 4_050_000, Priority = 50,
        },
        new()
        {
            Key = "made-up:trip", Source = Id, Kind = WorklistKind.Haul, Title = "Haul 2 items", CharacterId = World.Pilot, CharacterName = "Example Pilot", LocationId = MadeUp.Station, LocationName = MadeUp.StationName,
            DestinationId = MadeUp.OtherStation, DestinationName = MadeUp.OtherName, Lane = HaulLane.LongDistance, HaulJumps = 7, Volume = 12_500, Value = 80_000_000, Priority = 40, HaulMethod = HaulMethod.Fly,
            Lines = [new(34, "Tritanium", 250_000) { Volume = 2_500, Value = 1_000_000 }, new(587, "Rifter", 4) { Volume = 10_000, Value = 79_000_000 }],
            WaitingJobs = [new("job", "Build Rifter", 587, "Rifter", true, [], Units: 10)],
        },
        new()
        {
            Key = "made-up:loop", Source = Id, Kind = WorklistKind.Haul, Title = "Loop", CharacterId = MadeUp.Second, CharacterName = "Second Example", LocationId = MadeUp.Station, LocationName = MadeUp.StationName, Lane = HaulLane.InSystem, Priority = 30, Volume = 100,
            Stops =
            [
                new(MadeUp.Station, MadeUp.StationName, false, [], [new(35, "Pyerite", 500, 5, MadeUp.OtherStation, MadeUp.OtherName)]),
                new(MadeUp.OtherStation, MadeUp.OtherName, false, [new(35, "Pyerite", 500, 5, MadeUp.Station, MadeUp.StationName)], []),
            ],
        },
        new()
        {
            Key = "made-up:job", Source = Id, Kind = WorklistKind.Job, Title = "Build 10 Rifter", Detail = "Waits for its materials.", Readiness = WorklistReadiness.Blocked, BlockedBy = "Short of Morphite",
            CharacterId = World.Pilot, CharacterName = "Example Pilot", LocationId = MadeUp.Station, LocationName = MadeUp.StationName, TypeId = 587, TypeName = "Rifter", Quantity = 10, Priority = 20,
        },
    ]);
}
