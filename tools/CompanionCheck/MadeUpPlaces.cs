using System.Globalization;
using System.Text.Json;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Battle;
using EveConsole.Services.Intel;
using EveConsole.Tools.FakeEsi;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>What there is to look up of New Eden: three systems in a row, who was seen in them, a fight, a way, what industry costs there and what points are worth.</summary>
internal static class MadeUpPlaces
{
    public const int Near = 30_000_001, Middle = 30_000_002, Far = 30_000_003;
    public const int Navy = 1_000_035, Mission = 1_000_036;
    private const long Red = 98_000_020, Green = 98_000_021;

    public static void Fill(AppDbContext db, DateTimeOffset now)
    {
        Space(db, now);
        Intel(db, now);
        Fight(db, now);
        Points(db, now);
    }

    /// <summary>What the game and zKillboard say of Other Pilot, whom nobody here has any more of than a name.</summary>
    public static void Answer(FakeWeb web)
    {
        web.Esi("characters/{}", FakeAuth.None, null, c => c.Id(0) != 90_000_009 ? FakeResponse.Error(404, "Character not found") : FakeResponse.Json(new
        {
            name = "Other Pilot", corporation_id = 98_000_009, birthday = AppClock.UtcNow.AddYears(-9), bloodline_id = 1, race_id = 1, gender = "female", security_status = -4.7, description = "Hello <b>there</b>.",
        }));
        web.Esi("characters/{}/corporationhistory", FakeAuth.None, null, c => FakeResponse.Json(c.Id(0) != 90_000_009 ? [] : new[]
        {
            new { corporation_id = 98_000_009, record_id = 2, start_date = AppClock.UtcNow.AddDays(-400) }, new { corporation_id = (int)Red, record_id = 1, start_date = AppClock.UtcNow.AddDays(-900) },
        }));
        web.Map("zkillboard.com", HttpMethod.Get, "api/stats/characterID/{}", _ => FakeResponse.Text("""
            {"id": 90000009, "shipsDestroyed": 1234, "shipsLost": 210, "pointsDestroyed": 9000, "pointsLost": 1500, "iskDestroyed": 98700000000, "iskLost": 12300000000,
             "rankings": {"recent": {"all": {"metrics": {"shipsDestroyed": 45, "shipsLost": 6}}}}}
            """, "application/json"));
    }

    private static void Space(AppDbContext db, DateTimeOffset now)
    {
        db.SdeConstellations.Add(new SdeConstellation { ConstellationId = 20_000_001, RegionId = 10_000_001, Name = "Example Constellation" });
        db.SdeSolarSystems.Add(new SdeSolarSystem { SolarSystemId = Far, Name = "Elsewhere", RegionId = 10_000_001, ConstellationId = 20_000_001, Security = 0.3 });
        foreach (var (id, at, to) in new[] { (50_000_001, Near, 50_000_002), (50_000_002, Middle, 50_000_001), (50_000_003, Middle, 50_000_004), (50_000_004, Far, 50_000_003) })
            db.SdeStargates.Add(new SdeStargate { StargateId = id, SolarSystemId = at, DestinationStargateId = to });

        db.CharacterStatuses.Add(new CharacterStatus { CharacterId = World.Pilot, Online = true, SolarSystemId = Near, ShipTypeId = 587, OnlineCheckedAt = now, LocationCheckedAt = now });
        db.CharacterStatuses.Add(new CharacterStatus { CharacterId = MadeUp.Second, Online = false, SolarSystemId = Middle, OnlineCheckedAt = now, LocationCheckedAt = now });
        db.SavedRoutes.Add(new SavedRoute { Id = 1, Name = "Out and back", Stops = $"{Near},{Far}", ReturnsToStart = true, Preference = "Shortest", ShipSize = "large", Jumps = 4, UpdatedAt = now });

        for (var day = 1; day <= 40; day++)
        {
            var date = now.AddDays(-day).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            db.MapSystemDailies.Add(new MapSystemDaily { Day = date, SystemId = Far, ShipJumps = 900 + (day % 7 * 60), ShipKills = day % 5, Hours = 24 });
            foreach (var (activity, index) in new[] { ("manufacturing", 0.052), ("reaction", 0.021), ("invention", 0.034), ("copying", 0.012), ("researching_material_efficiency", 0.041), ("researching_time_efficiency", 0.044) })
                db.MapIndustryIndices.Add(new MapIndustryIndex { Bucket = date + " 11", SystemId = Far, Activity = activity, CostIndex = index - (day * 0.0002) });
        }
        foreach (var (activity, index) in new[] { ("manufacturing", 0.0525), ("reaction", 0.021), ("invention", 0.034), ("copying", 0.012), ("researching_material_efficiency", 0.041), ("researching_time_efficiency", 0.044) })
            db.IndustryCostIndices.Add(new IndustryCostIndex { SolarSystemId = Far, Activity = activity, CostIndex = index });
    }

    private static void Intel(AppDbContext db, DateTimeOffset now)
    {
        void Report(int id, int minutes, int system, string name, string text, int kind = IntelReportKind.Sighting, params (long Id, string Name)[] pilots)
        {
            db.IntelReports.Add(new IntelReport
            {
                Id = id, ReportedAt = IntelLastSeenWriter.Format(now.AddMinutes(-minutes)), ChannelName = "Example Intel", ReporterName = "Example Scout", SystemId = system, SystemName = name,
                PlayerCount = pilots.Length, Message = text, Kind = kind, ChatMessageId = id,
            });
            foreach (var p in pilots) db.IntelReportCharacters.Add(new IntelReportCharacter { IntelReportId = id, CharacterId = p.Id, CharacterName = p.Name, ShipTypeId = 587, ShipName = "Rifter" });
        }
        Report(1, 2, Far, "Elsewhere", "Elsewhere  Other Pilot  Rifter", pilots: (90_000_009, "Other Pilot"));
        Report(2, 3, Middle, "Sample", "Sample clr", IntelReportKind.Clear);
        db.IntelLastSeens.Add(new IntelLastSeen
        {
            CharacterId = 90_000_009, Name = "Other Pilot", SeenAt = IntelLastSeenWriter.Format(now.AddMinutes(-2)), Source = IntelLastSeenSource.Report, SystemId = Far, ReportId = 1, ShipTypeId = 587, ShipName = "Rifter",
            CorporationId = 98_000_009, WrittenAt = IntelLastSeenWriter.Format(now),
        });
    }

    /// <summary>Six ships lost in half an hour by twenty-two pilots of two corporations, some hours ago.</summary>
    private static void Fight(AppDbContext db, DateTimeOffset now)
    {
        void Named(long id, string name, string category) => db.UniverseNames.Add(new UniverseName { EntityId = id, Name = name, Category = category, PulledAt = now });
        Named(Red, "Red Example Corporation", "corporation");
        Named(Green, "Green Example Corporation", "corporation");
        for (var i = 0; i < 11; i++)
        {
            Named(91_000_100 + i, $"Red Pilot {i + 1}", "character");
            Named(91_000_200 + i, $"Green Pilot {i + 1}", "character");
        }
        for (var kill = 0; kill < 6; kill++)
        {
            var (id, isRed) = (101 + kill, kill % 3 == 0);
            db.KillMailDetails.Add(new KillMailDetail
            {
                KillMailId = id, KillMailHash = $"example{id}", KillMailTime = now.AddHours(-7).AddMinutes(kill * 5), SolarSystemId = Far, VictimShipTypeId = 587, VictimDamageTaken = 4_000,
                VictimCharId = (isRed ? 91_000_100 : 91_000_200) + kill, VictimCorpId = isRed ? Red : Green,
            });
            for (var i = 0; i < 11; i++)
                db.KillMailAttackers.Add(new KillMailAttacker { KillMailId = id, CharacterId = (isRed ? 91_000_200 : 91_000_100) + i, CorporationId = isRed ? Green : Red, DamageDone = 100 + (i * 50), FinalBlow = i == 0, ShipTypeId = 587 });
        }
        var battle = new BattleDefinition { Windows = [new(Far, now.AddHours(-8), now.AddHours(-6))] };
        db.SavedBattles.Add(new SavedBattle { Id = 1, Name = "The fight at Elsewhere", Definition = JsonSerializer.Serialize(battle), UpdatedAt = now.AddHours(-5) });
    }

    private static void Points(AppDbContext db, DateTimeOffset now)
    {
        foreach (var (id, name, worth) in new[] { (Navy, "Example Navy", 812.4), (Mission, "Example Missions", 1_430) })
        {
            db.SdeNpcCorporations.Add(new SdeNpcCorporation { CorporationId = id, Name = name });
            db.LpCorpValues.Add(new LpCorpValue { CorporationId = id, IskPerLp = worth, MedianIskPerLp = worth * 0.8, ValuedOffers = 40, TotalOffers = 55, BestIskPerLp = worth * 2.5, BestTypeId = 587, ComputedAt = now.AddHours(-3) });
            for (var day = 60; day > 0; day--)
                db.LpCorpValueSnapshots.Add(new LpCorpValueSnapshot { CorporationId = id, Date = now.AddDays(-day).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), IskPerLp = worth - (day * 2), MedianIskPerLp = (worth - day) * 0.8, ValuedOffers = 40, ComputedAt = now.AddDays(-day) });
        }
        db.EsiLoyaltyPoints.Add(new LoyaltyPoint { CharacterId = World.Pilot, CorporationId = Navy, Points = 125_000 });
    }
}
