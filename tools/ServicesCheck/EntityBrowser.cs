using System.Globalization;
using EveConsole.Api;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// What the NPC Entities and Player Entities tools read (EntityBrowserService), on a made-up
/// corner of the SDE and the made-up ESI: an alliance's corporations, a corporation's alliance
/// history and a pilot's corporation history with the names resolved and kept; an NPC
/// corporation's agents, stations, market orders and their regions, LP store, profile and page;
/// a faction's corporations, its page and its warfare systems from the newest snapshot only.
/// </summary>
internal static class EntityBrowserChecks
{
    private const int Faction = FakeWorld.Faction, Rival = 500_902;
    private const int Navy = FakeWorld.NpcCorp, Militia = FakeWorld.OtherCorp;
    private const int RegionOne = 19_900_001, RegionTwo = 19_900_002, Constellation = 29_900_001;
    private const int SysOne = 39_900_001, SysTwo = 39_900_002, Unnamed = 39_900_099;
    private const int Station = 69_900_001, Depot = 69_900_002;
    private const int Widget = 9_990_001, Unlisted = 9_990_002, Division = 901;

    public static async Task RunAsync(World world)
    {
        var now = DateTimeOffset.UtcNow;
        var esi = world.Get<EsiClient>();
        var browser = new EntityBrowserService(world.Db, esi);

        // ESI: the alliance's corporations; the corporation's alliances, the last one ended by
        // leaving and the first one closed; and a pilot's corporations back to the NPC one.
        World.Web.Esi("alliances/{}/corporations", FakeAuth.None, null, c => c.Id(0) == FakeWorld.AllianceId
            ? FakeResponse.Json(new[] { FakeWorld.CorpId, FakeWorld.OtherCorp }) : FakeResponse.Error(404, "Alliance not found"));
        World.Web.Esi("corporations/{}/alliancehistory", FakeAuth.None, null, c => c.Id(0) == FakeWorld.CorpId
            ? FakeResponse.Json(new object[]
            {
                new { alliance_id = FakeWorld.AllianceId, record_id = 3, start_date = now.AddDays(-100) },
                new { record_id = 2, start_date = now.AddDays(-300) },
                new { alliance_id = FakeWorld.AllianceId, record_id = 1, start_date = now.AddDays(-500), is_deleted = true },
            })
            : FakeResponse.Error(404, "Corporation not found"));
        World.Web.Esi("characters/{}/corporationhistory", FakeAuth.None, null, c => c.Id(0) == FakeWorld.AlphaId
            ? FakeResponse.Json(new object[]
            {
                new { corporation_id = FakeWorld.CorpId, record_id = 2, start_date = now.AddDays(-50) },
                new { corporation_id = FakeWorld.NpcCorp, record_id = 1, start_date = now.AddDays(-400) },
            })
            : FakeResponse.Error(404, "Character not found"));

        await world.WithAsync(db =>
        {
            db.SdeRegions.AddRange(new SdeRegion { RegionId = RegionOne, Name = "Test Region" }, new SdeRegion { RegionId = RegionTwo, Name = "Second Region" });
            db.SdeConstellations.Add(new SdeConstellation { ConstellationId = Constellation, RegionId = RegionOne, Name = "Test Constellation" });
            db.SdeSolarSystems.AddRange(
                new SdeSolarSystem { SolarSystemId = SysOne, ConstellationId = Constellation, RegionId = RegionOne, Name = "Test-Sys", Security = 0.8 },
                new SdeSolarSystem { SolarSystemId = SysTwo, ConstellationId = Constellation, RegionId = RegionTwo, Name = "Other-Sys", Security = 0.4 });
            db.SdeFactions.AddRange(
                new SdeFaction { FactionId = Faction, Name = "Test Faction", Description = "A made-up faction.", MilitiaCorporationId = Militia, SolarSystemId = SysOne },
                new SdeFaction { FactionId = Rival, Name = "Rival Faction", Description = "" });
            db.SdeNpcCorporations.AddRange(
                new SdeNpcCorporation
                {
                    CorporationId = Navy, Name = "Test Navy", FactionId = Faction, StationId = Station, Ticker = "TN",
                    Description = "A made-up navy.", TaxRate = 0.11, MinSecurity = -2, MinimumJoinStanding = 3,
                },
                new SdeNpcCorporation { CorporationId = Militia, Name = "Made-up Militia", FactionId = Faction });
            db.SdeStations.AddRange(
                new SdeStation { StationId = Station, Name = "Test-Sys I - Navy Station", SolarSystemId = SysOne, ConstellationId = Constellation, RegionId = RegionOne, CorporationId = Navy, Security = 0.8 },
                new SdeStation { StationId = Depot, Name = "Other-Sys II - Navy Depot", SolarSystemId = SysTwo, ConstellationId = Constellation, RegionId = RegionTwo, CorporationId = Navy, Security = 0.4 });
            db.SdeCorpDivisions.Add(new SdeCorpDivision { DivisionId = Division, Name = "Testing" });
            db.SdeAgents.AddRange(
                new SdeAgent { AgentId = 3_099_001, Name = "Agent Low", CorporationId = Navy, LocationId = Station, DivisionId = Division, Level = 2 },
                new SdeAgent { AgentId = 3_099_002, Name = "Agent High", CorporationId = Navy, LocationId = Station, DivisionId = Division, Level = 4 },
                new SdeAgent { AgentId = 3_099_003, Name = "Agent Far", CorporationId = Navy, LocationId = Depot, DivisionId = Division, Level = 1 });
            db.SdeTypes.Add(new SdeType { TypeId = Widget, GroupId = 1, Name = "Navy Widget", Published = true, PortionSize = 1 });
            MarketRawOrder Order(long id, int type, bool buy, double price, int duration) => new()
            {
                ConfigId = 1, OrderId = id, TypeId = type, IsBuyOrder = buy, Price = price, VolumeRemain = 1, VolumeTotal = 1, MinVolume = 1,
                LocationId = Station, SystemId = SysOne, Range = "station", Issued = now, Duration = duration, FetchedAt = now,
            };
            // The NPC's own run for a year; a player's for 90 days at most, and are not counted.
            db.MarketRawOrders.AddRange(Order(1, Widget, false, 100, 365), Order(2, Widget, false, 120, 365), Order(3, Unlisted, true, 5, 365), Order(4, Widget, false, 1, 90));
            db.EsiLpStoreOffers.AddRange(
                new LpStoreOffer { OfferId = 1, CorporationId = Navy, TypeId = Widget, Quantity = 1, LpCost = 1000, IskCost = 50_000 },
                new LpStoreOffer { OfferId = 2, CorporationId = Navy, TypeId = Unlisted, Quantity = 5, LpCost = 500, IskCost = 0 });
            db.EsiLpStoreOfferItems.Add(new LpStoreOfferItem { CorporationId = Navy, OfferId = 1, TypeId = Widget, Quantity = 2 });
            MapFactionWarfare Fw(string bucket, int system, int owner, int occupier, string state, int points) => new()
            {
                Bucket = bucket, SystemId = system, OwnerFactionId = owner, OccupierFactionId = occupier, ContestedState = state,
                VictoryPoints = points, VictoryPointsThreshold = 3000,
            };
            db.MapFactionWarfares.AddRange(
                Fw("2026-01-01T00", SysOne, Faction, Faction, "uncontested", 1),
                Fw("2026-01-01T01", SysOne, Faction, Rival, "captured", 3000),
                Fw("2026-01-01T01", SysTwo, Rival, Faction, "contested", 1500),
                Fw("2026-01-01T01", Unnamed, Faction, Faction, "vulnerable", 2800),
                Fw("2026-01-01T01", SysTwo + 1, Faction, Faction, "uncontested", 0),
                Fw("2026-01-01T01", SysTwo + 2, Faction, Faction, "something new", 0),
                Fw("2026-01-01T01", SysTwo + 3, Rival, Rival, "uncontested", 0));
        });

        string Date(DateTimeOffset at) => at.ToLocalTime().ToString(CommonText.DateFull);
        string Days(int n) => string.Format(CorpText.HistoryDays, n);

        // ── An alliance's corporations, a corporation's alliances, a pilot's corporations ──
        var corps = await browser.AllianceCorpsAsync(FakeWorld.AllianceId);
        Check("alliance: its corporations by name", corps.Select(c => (c.Id, c.Name)).SequenceEqual([(FakeWorld.OtherCorp, "Elsewhere Holdings"), (FakeWorld.CorpId, "Made-Up Industries")]),
            string.Join(", ", corps.Select(c => c.Name)));
        Check("alliance: the names kept", await world.ReadAsync(db => Task.FromResult(db.UniverseNames.Any(n => n.EntityId == FakeWorld.OtherCorp && n.Category == "corporation"))));
        Check("alliance: one ESI does not know has none", (await browser.AllianceCorpsAsync(99_900_999)).Count == 0);

        var alliances = await browser.CorpAllianceHistoryAsync(FakeWorld.CorpId);
        if (Equal("alliance history: rows", 3, alliances.Count))
        {
            Check("alliance history: the alliance now, newest first", alliances[0] == alliances[0] with
            {
                Alliance = "Fictional Alliance", From = Date(now.AddDays(-100)), Until = CorpText.HistoryPresent, Duration = Days(100), Closed = false, LinkId = FakeWorld.AllianceId,
            }, alliances[0].ToString());
            Check("alliance history: the time in none, ended by joining", alliances[1] is { LinkId: 0 } r1 && r1.Alliance == CorpText.HistoryNoAlliance
                && r1.Until == Date(now.AddDays(-100)) && r1.Duration == Days(200), alliances[1].ToString());
            Check("alliance history: a closed alliance said to be closed", alliances[2] is { Closed: true, Alliance: "Fictional Alliance" } && alliances[2].Duration == Days(200), alliances[2].ToString());
        }
        Check("alliance history: one ESI does not know has none", (await browser.CorpAllianceHistoryAsync(98_900_999)).Count == 0);

        var history = await browser.CharacterCorpHistoryAsync(FakeWorld.AlphaId);
        Check("pilot history: the corporations, newest first, the NPC one named",
            history.Select(h => (h.Alliance, h.LinkId, h.Until)).SequenceEqual([("Made-Up Industries", (long)FakeWorld.CorpId, CorpText.HistoryPresent), ("Test Navy", (long)FakeWorld.NpcCorp, Date(now.AddDays(-50)))]),
            string.Join(" | ", history));
        Check("pilot history: how long each lasted", history.Select(h => h.Duration).SequenceEqual([Days(50), Days(350)]) && history[1].End is not null && history[0].End is null);
        Check("pilot history: one ESI does not know has none", (await browser.CharacterCorpHistoryAsync(FakeWorld.ZuluId)).Count == 0);

        var offline = new EntityBrowserService(world.Db);
        Check("without ESI: no alliance corporations, alliances, corporations or profile",
            (await offline.AllianceCorpsAsync(FakeWorld.AllianceId)).Count == 0 && (await offline.CorpAllianceHistoryAsync(FakeWorld.CorpId)).Count == 0
            && (await offline.CharacterCorpHistoryAsync(FakeWorld.AlphaId)).Count == 0 && await offline.NpcCorpProfileAsync(Militia) is null);

        // ── An NPC corporation ──
        Check("npc: known as one", await browser.IsNpcCorpAsync(Navy) && !await browser.IsNpcCorpAsync(FakeWorld.CorpId));
        var agents = await browser.NpcCorpAgentsAsync(Navy);
        Check("npc: its agents, highest level first, with division and station",
            agents.Select(a => (a.Name, a.Level, a.Division, a.Station)).SequenceEqual(
                [("Agent High", 4, "Testing", "Test-Sys I - Navy Station"), ("Agent Low", 2, "Testing", "Test-Sys I - Navy Station"), ("Agent Far", 1, "Testing", "Other-Sys II - Navy Depot")]),
            string.Join(" | ", agents));
        var here = await browser.StationAgentsAsync(Station);
        Check("station: its agents, with their corporation", here.Select(a => (a.Name, a.Subtitle)).SequenceEqual([("Agent High", "Test Navy"), ("Agent Low", "Test Navy")]), string.Join(" | ", here));

        var stations = await browser.NpcCorpStationsAsync(Navy);
        Check("npc: its stations by region, with their agents",
            stations.Select(s => (s.Name, s.System, s.Region, s.Agents)).SequenceEqual(
                [("Other-Sys II - Navy Depot", "Other-Sys", "Second Region", 1), ("Test-Sys I - Navy Station", "Test-Sys", "Test Region", 2)]),
            string.Join(" | ", stations));
        Equal("npc: the militia it is", "Test Faction", await browser.MilitiaFactionAsync(Militia));
        Equal("npc: not a militia", null, await browser.MilitiaFactionAsync(Navy));

        var orders = await browser.NpcCorpOrdersAsync(Navy);
        var unlisted = string.Format(CommonText.TypeNumbered, Unlisted);
        Check("npc: its orders by item, a player's left out",
            orders.Select(o => (o.Item, o.IsBuyOrder, o.LowPrice, o.HighPrice)).OrderBy(o => o.Item, StringComparer.Ordinal)
                  .SequenceEqual(new[] { ("Navy Widget", false, 100.0, 120.0), (unlisted, true, 5.0, 5.0) }.OrderBy(o => o.Item1, StringComparer.Ordinal)),
            string.Join(" | ", orders));
        Equal("npc: the regions whose market was read", (1, 2), await browser.NpcCorpOrderCoverageAsync(Navy));

        var offers = await browser.NpcCorpLpOffersAsync(Navy);
        Check("npc: its LP store by LP, with what each needs",
            offers.Select(o => (o.Item, o.LpCost, o.Required)).SequenceEqual([(unlisted, 500, "—"), ("Navy Widget", 1000, $"{2:N0} × Navy Widget")]),
            string.Join(" | ", offers));
        Check("npc: none for a corporation without a store", (await browser.NpcCorpLpOffersAsync(Militia)).Count == 0);

        // The profile ESI has, fetched once and kept.
        var profile = await browser.NpcCorpProfileAsync(Militia);
        Check("npc: the profile from ESI", profile is { Ticker: "ELSE", MemberCount: 7, TaxRate: 0.1 }, $"{profile?.Ticker} {profile?.MemberCount} {profile?.TaxRate}");
        Check("npc: and kept", await world.ReadAsync(db => Task.FromResult(db.EsiNpcCorpProfiles.Count(p => p.CorporationId == Militia) == 1))
            && (await offline.NpcCorpProfileAsync(Militia))?.Ticker == "ELSE");

        // One ESI does not know (or ESI down): no profile, and its page still shown from the SDE.
        Check("npc: no profile where ESI has none", await browser.NpcCorpProfileAsync(Navy) is null);
        var navy = await browser.DetailAsync(EntityKind.NpcCorp, Navy);
        string? Fact(EntityDetail? d, string label) => d?.Facts.FirstOrDefault(f => f.Label == label)?.Value;
        if (Check("npc page: shown without its ESI profile", navy is not null))
        {
            Check("npc page: named, with its faction", navy!.Name == "Test Navy" && navy.Subtitle == CorpText.SubtitleNpcCorp + " · Test Faction" && navy.Description == "A made-up navy.",
                $"{navy.Name} / {navy.Subtitle} / {navy.Description}");
            Check("npc page: its facts",
                Fact(navy, CorpText.FactTicker) == "TN" && Fact(navy, CorpText.FactHeadquarters) == "Test-Sys I - Navy Station"
                && Fact(navy, CorpText.FactStations) == "2" && Fact(navy, CorpText.FactAgents) == "3"
                && Fact(navy, CorpText.FactTaxRate) == 0.11.ToString("P1", CultureInfo.CurrentCulture)
                && Fact(navy, CorpText.FactToJoin) == string.Format(CorpText.FactToJoinValue, 3, -2.0)
                && Fact(navy, CorpText.FactLpStore) == string.Format(CorpText.FactLpOffers, 2)
                && Fact(navy, CorpText.FactYourLp) == "—" && Fact(navy, CorpText.FactIskPerLp) == "—",
                string.Join(" | ", navy.Facts.Select(f => $"{f.Label}={f.Value}")));
            Check("npc page: its faction and headquarters link on", navy.Facts.Any(f => f.LinkKind == EntityKind.Faction && f.LinkId == Faction)
                && navy.Facts.Any(f => f.LinkKind == EntityKind.Station && f.LinkId == Station));
        }
        var militia = await browser.DetailAsync(EntityKind.NpcCorp, Militia);
        Check("npc page: what the SDE lacks, from the profile", Fact(militia, CorpText.FactTicker) == "ELSE" && Fact(militia, CorpText.FactMembers) == "7"
            && Fact(militia, CorpText.FactTaxRate) == 0.1.ToString("P1", CultureInfo.CurrentCulture) && Fact(militia, CorpText.FactToJoin) is null
            && Fact(militia, CorpText.FactLpStore) == CorpText.FactLpStoreNone && Fact(militia, CorpText.FactHeadquarters) is null,
            string.Join(" | ", militia?.Facts.Select(f => $"{f.Label}={f.Value}") ?? []));
        Check("npc page: none for one the SDE does not have", await browser.DetailAsync(EntityKind.NpcCorp, 1_000_999) is null);

        // ── A faction ──
        var members = await browser.FactionCorpsAsync(Faction);
        Check("faction: its corporations by name, with their stations",
            members.Select(m => (m.Name, m.Subtitle)).SequenceEqual([
                ("Made-up Militia", Plurals.Format(CorpText.ResourceManager, nameof(CorpText.CorpStationsOther), 0)),
                ("Test Navy", Plurals.Format(CorpText.ResourceManager, nameof(CorpText.CorpStationsOther), 2))]),
            string.Join(" | ", members));
        var faction = await browser.DetailAsync(EntityKind.Faction, Faction);
        Check("faction page: its militia, home and corporations", faction is { Name: "Test Faction" }
            && Fact(faction, CorpText.FactMilitiaCorp) == "Made-up Militia" && Fact(faction, CorpText.FactHomeSystem) == "Test-Sys"
            && Fact(faction, CorpText.FactCorporations) == "2", string.Join(" | ", faction?.Facts.Select(f => $"{f.Label}={f.Value}") ?? []));
        var rival = await browser.DetailAsync(EntityKind.Faction, Rival);
        Check("faction page: no militia", Fact(rival, CorpText.FactMilitiaCorp) == "—" && Fact(rival, CorpText.FactCorporations) == "0");

        var war = await browser.FactionWarfareAsync(Faction);
        Check("warfare: the newest snapshot only, the systems taken or fought over first",
            war.Select(w => (w.System, w.State, w.Role)).SequenceEqual([
                ("Other-Sys", "contested", CorpText.FwRoleOccupier), ("Test-Sys", "captured", CorpText.FwRoleOwner),
                (string.Format(CorpText.FallbackSystemName, SysTwo + 1), "uncontested", CorpText.FwRoleOwner),
                (string.Format(CorpText.FallbackSystemName, SysTwo + 2), "something new", CorpText.FwRoleOwner),
                (string.Format(CorpText.FallbackSystemName, Unnamed), "vulnerable", CorpText.FwRoleOwner)]),
            string.Join(" | ", war.Select(w => $"{w.System} {w.State} {w.Role}")));
        Check("warfare: the states worded", war.Select(w => w.Contested).Order(StringComparer.Ordinal).SequenceEqual(
            new[] { MapText.FwContested, MapText.FwCaptured, MapText.FwUncontested, "something new", MapText.FwVulnerable }.Order(StringComparer.Ordinal)));
        var taken = war.Single(w => w.State == "captured");
        Check("warfare: a system taken from its owner", taken.IsOccupied && taken.Owner == "Test Faction" && taken.Occupier == "Rival Faction" && taken.Points == 3000);
        Check("warfare: a system held by its owner is not taken", !war.Single(w => w.State == "vulnerable").IsOccupied);
    }
}
