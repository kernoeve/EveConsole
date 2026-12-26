using System.Reactive.Threading.Tasks;
using EveConsole.Controls;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Intel;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// The rest of the map tool as the screen drives it, with every service it has in the app: tabs
/// opened, moved to the other side and closed; the search; the jump bridges and sovereignty
/// campaign tabs; Thera and Turnur's holes and the storms on the map; a system's page and what
/// the map adds to it; the capital jump planner's route on the map; the live loop switched on
/// and off; and the NPC marks a snapshot draws.
/// </summary>
internal static class MapToolChecks
{
    private const int Thera = 31_000_005;

    /// <summary>What the tool is built from, resolved before the UI thread starts.</summary>
    public sealed record Parts(
        UniverseMapService Universe, MapStatsService Stats, AppPreferencesService Prefs, LiveIntelService Live,
        AppErrorLogger Errors, JumpBridgeService Bridges, RoutePlannerService Router, JumpPlannerService Planner,
        EveScoutService EveScout, SovCampaignService Campaigns, IntelZoneService Zones, RaidableSkyhookService Skyhooks, RaidableSkyhookService WellSkyhooks,
        SystemViewService SystemView, KillmailBrowserService Kills, EveConsole.Services.Online.OnlineServers Servers, SignatureStore Signatures, IDbContextFactory<AppDbContext> Db);

    public static Parts Resolve(World w) => new(
        new UniverseMapService(w.Db), w.Get<MapStatsService>(), w.Get<AppPreferencesService>(), w.Get<LiveIntelService>(),
        w.Get<AppErrorLogger>(), w.Get<JumpBridgeService>(),
        new RoutePlannerService(w.Db, w.Get<SystemGraph>(), w.Get<JumpBridgeService>()), w.Get<JumpPlannerService>(),
        w.Get<EveScoutService>(), new SovCampaignService(w.Get<IHttpClientFactory>(), w.Db),
        new IntelZoneService(w.Db, w.Get<SystemGraph>(), w.Get<AppErrorLogger>(), w.Get<IntelDistanceService>(), w.Get<IntelSnapshotService>()),
        new RaidableSkyhookService(w.Get<IHttpClientFactory>(), w.Db), new RaidableSkyhookService(w.Get<IHttpClientFactory>(), w.Db),
        w.Get<SystemViewService>(), w.Get<KillmailBrowserService>(), w.Get<EveConsole.Services.Online.OnlineServers>(), w.Get<SignatureStore>(), w.Db);

    /// <summary>Thera and Turnur's holes and a storm, stored as the EVE-Scout poll stores them, and
    /// the campaigns the made-up ESI answers with. Run before the UI thread starts.</summary>
    public static async Task SeedAsync(World w)
    {
        var now = DateTimeOffset.UtcNow;
        await w.WithAsync(db =>
        {
            // Ns-Three stands in for Turnur here: a hub the map shows, so it gets lines as well as marks.
            db.EveScoutConnections.AddRange(
                new EveScoutConnection { Id = "h1", HubSystemId = S3, HubSystemName = "Ns-Three", HubSignature = "ABC-123", OtherSystemId = S5,
                                         OtherSystemName = "Ns-Five", OtherSignature = "DEF-456", OtherRegionId = RegB, OtherRegionName = "Reg-Beta",
                                         MaxShipSize = "large", ExpiresAt = now.AddHours(5), ReadAt = now },
                new EveScoutConnection { Id = "h2", HubSystemId = Thera, HubSystemName = "Made-up Hub", HubSignature = "GHI-789", OtherSystemId = S4,
                                         OtherSystemName = "Ns-Four", OtherSignature = "JKL-012", OtherRegionId = RegB, OtherRegionName = "Reg-Beta",
                                         MaxShipSize = "xlarge", ExpiresAt = now.AddMinutes(20), ReadAt = now },
                new EveScoutConnection { Id = "h3", HubSystemId = Thera, HubSystemName = "Made-up Hub", OtherSystemId = S2,
                                         OtherSystemName = "Ls-Two", MaxShipSize = "medium", ExpiresAt = now.AddHours(-1), ReadAt = now });
            // The bridge's two gates and one whose name leads nowhere, again: the structure checks
            // emptied the corporation lists. Held by a corporation the screens do not list.
            CorpStructure Gate(long id, int system, string name) => new()
            {
                CorporationId = 98_991_003, StructureId = id, TypeId = TAnsiblex, SystemId = system, Name = name, State = "shield_vulnerable",
                FuelExpires = now.AddDays(id == 1_099_100_000_010 ? 9 : 4),
            };
            db.EsiCorpStructures.AddRange(
                Gate(1_099_100_000_010, S3, "Ns-Three » Ns-Five - Made-up Bridge"),
                Gate(1_099_100_000_011, S5, ""),
                Gate(1_099_100_000_012, S4, "Gate under construction"));
            db.EveScoutStorms.Add(new EveScoutStorm { Id = "s1", SystemId = S2, SystemName = "Ls-Two", RegionId = RegA, RegionName = "Reg-Alpha",
                                                      StormType = "made_up_a", DisplayName = "Made-up Storm", HoursInSystem = 7, ReportedAt = now, ReadAt = now });
        });

        // Who holds what: Ns-Six the alliance's capital.
        object Held(int system, long alliance, bool capital) => new
        {
            solar_system_id = system, claim = new { alliance = new { alliance_id = alliance, corporation_id = Corp, is_capital_system = capital } },
        };
        World.Web.Arm("sovereignty/systems", null, () => EveConsole.Tools.FakeEsi.FakeResponse.Json(new
        {
            solar_systems = new[] { Held(S3, Alliance1, false), Held(S4, Alliance2, false), Held(S5, Alliance1, false), Held(S6, Alliance1, true) },
        }, 3600), times: 50);

        // The campaigns: one running at Ns-Four, one coming at Ns-Six (both Reg-Beta), a freeport at Ns-Three.
        World.Web.Arm("sovereignty/campaigns", null, () => EveConsole.Tools.FakeEsi.FakeResponse.Json(new object[]
        {
            new { campaign_id = 801, event_type = "ihub_defense", solar_system_id = S4, constellation_id = 20_991_002, structure_id = 1_099_100_000_900,
                  defender_id = Alliance1, defender_score = 0.6, attackers_score = 0.4, start_time = now.AddMinutes(-65), participants = new object[] { new { alliance_id = 1 } } },
            new { campaign_id = 802, event_type = "tcu_defense", solar_system_id = S6, constellation_id = 20_991_002, structure_id = 1_099_100_000_901,
                  defender_id = Alliance2, start_time = now.AddHours(3) },
            new { campaign_id = 803, event_type = "station_freeport", solar_system_id = S3, constellation_id = 20_991_001, structure_id = 1_099_100_000_902,
                  start_time = now.AddMinutes(30) },
        }, 5), times: 50);

        // The skyhooks: two open and one to come at Ns-Four, one to come at Ns-Three, one that has ended at Ns-Five. The first answer is
        // an error, as when ESI is down.
        object Skyhook(long planet, int system, double from, double to) => new
        {
            planet_id = planet, solar_system_id = system, theft_vulnerability = new { start = now.AddMinutes(from), end = now.AddMinutes(to) },
        };
        World.Web.Arm("skyhooks/raidable", null, () => EveConsole.Tools.FakeEsi.FakeResponse.Error(503, "made-up trouble"));
        World.Web.Arm("skyhooks/raidable", null, () => EveConsole.Tools.FakeEsi.FakeResponse.Json(new
        {
            skyhooks = new[]
            {
                Skyhook(40_991_011, S4, -30, 90), Skyhook(40_991_012, S4, -60, 60), Skyhook(40_991_013, S4, 45, 165),
                Skyhook(Planet, S3, 30, 150), Skyhook(40_991_014, S5, -130, -10),
            },
        }), times: 50);
    }

    internal static async Task<bool> Until(Func<bool> done, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(20);
        }
        return true;
    }

    private static void Step(string what)
    {
        if (Environment.GetEnvironmentVariable("MAPCHECK_TRACE") == "1") Console.WriteLine($"  map tool: {what}");
    }

    /// <summary>On the UI thread.</summary>
    public static async Task RunAsync(Parts p)
    {
        var planner = new JumpPlannerViewModel(p.Planner);
        SystemPageViewModel NewPage() => new(p.SystemView, p.Kills, p.Servers, p.Signatures, p.Errors);
        var tool = new MapToolViewModel(p.Universe, p.Stats, p.Prefs, NewPage, p.Live, p.Errors, p.Bridges, p.Router,
                                        planner, new CharacterWhereabouts(p.Db), new GameData(p.Db), p.EveScout, p.Campaigns, p.Zones, p.Skyhooks, new SavedRouteStore(p.Db));
        try
        {
            Check("tool: every part present", tool.HasBridges && tool.HasRoutes && tool.HasCampaigns && tool.HasJumpPlanner && tool.HasTab && !tool.IsSplit);
            var first = (UniverseTabViewModel)tool.SelectedTab!;
            Check("tool: opens on one map", tool.AllTabs.Count() == 1 && first.TabGlyph == "◎" && first.IsSelected && tool.LeftPane.IsActive);
            Check("tool: the map's graph", await Until(() => first.Map.Graph is not null, 20));

            Step("holes");
            await HolesAsync(tool, first);
            Step("campaigns");
            await CampaignsAsync(tool, first);
            Step("skyhooks");
            await SkyhooksAsync(tool, first, p);
            Step("bridges");
            await BridgesAsync(tool, first, p.Bridges);
            await WormholePageChecks.RunAsync(p);
            Step("tabs");
            await TabsAsync(tool, first);
            Step("search");
            await SearchAsync(tool);
            Step("system page");
            await SystemPageAsync(tool);
            Step("jump planner");
            await JumpPlannerAsync(tool, planner, first);
            Step("live");
            await LiveAsync(tool, first);
            Step("universe");
            await UniverseChecks.RunAsync(first.Map);
            Step("npc marks");
            NpcMarks();
        }
        finally { tool.Dispose(); }
    }

    private static async Task HolesAsync(MapToolViewModel tool, UniverseTabViewModel tab)
    {
        await tool.ReloadHolesAsync();
        var map = tab.Map;
        Check("holes: available", map.HolesAvailable);
        Check("holes: a mark on each system with a hole open, none for one shut", await Until(() => map.Holes is { } h && h.ContainsKey(S5) && h.ContainsKey(S4) && !h.ContainsKey(S2)),
            string.Join(",", map.Holes?.Keys ?? []));
        var holes = map.Holes!;
        Check("holes: Thera's glyph, and the other hub's", holes[S4].Glyph == "Θ" && holes[S5].Glyph == "T", $"{holes[S4].Glyph} {holes[S5].Glyph}");
        Check("holes: the hub the map shows lists its holes", holes.TryGetValue(S3, out var hub) && hub.Title == string.Format(MapText.HoleHubTitle, "Ns-Three", 1)
                                                               && hub.Detail.Contains("Reg-Beta", StringComparison.Ordinal), hub?.Detail ?? "");
        Check("holes: a line from the hub", map.HoleLinks is { } links && links.Any(l => l.FromId == S3 && l.ToId == S5) && links.All(l => l.FromId != Thera));
        Check("holes: sizes and time left as said", holes[S5].Detail.Contains(MapText.ShipSizeLarge, StringComparison.Ordinal)
                                                     && holes[S4].Detail.Contains(MapText.ShipSizeXLarge, StringComparison.Ordinal)
                                                     && holes[S4].Detail.Contains(MapText.HoleUnderHour, StringComparison.Ordinal), holes[S4].Detail);
        Check("storms: a mark where one sits", map.Storms is { } st && st.TryGetValue(S2, out var storm) && storm.Glyph == "⚡"
                                               && storm.Detail == MapToolViewModel.StormLine(new EveScoutStorm { DisplayName = "Made-up Storm", HoursInSystem = 7 }));
        Check("hole sizes: each word, and one it does not know", MapToolViewModel.HoleSize("SMALL") == MapText.ShipSizeSmall && MapToolViewModel.HoleSize("medium") == MapText.ShipSizeMedium
                                                                 && MapToolViewModel.HoleSize("capital") == MapText.ShipSizeCapital && MapToolViewModel.HoleSize("huge") == "huge");
        Check("hole time left: none said, under an hour, hours", MapToolViewModel.HoleLeft(null) == "" && MapToolViewModel.HoleLeft(DateTimeOffset.UtcNow.AddMinutes(10)) == MapText.HoleUnderHour
                                                                  && MapToolViewModel.HoleLeft(DateTimeOffset.UtcNow.AddHours(5.5)) == string.Format(MapText.HoleHoursLeft, 5));

        // The region tier on a map that carries both: each region holding a hole or a storm says so.
        var graph = Graph();
        var (marks, holeLinks) = MapToolViewModel.BuildHoles(
        [
            new EveScoutConnection { HubSystemId = S3, HubSystemName = "Ns-Three", OtherSystemId = S5, OtherSystemName = "Ns-Five", OtherRegionName = "Reg-Beta", MaxShipSize = "small" },
            new EveScoutConnection { HubSystemId = Thera, HubSystemName = "Made-up Hub", OtherSystemId = S4, OtherSystemName = "Ns-Four", MaxShipSize = "medium" },
        ], graph);
        Check("holes, region tier: the region with holes", marks.ContainsKey(RegB) && marks[RegB].Title == string.Format(MapText.HoleRegionTitle, "Reg-Beta") && holeLinks.Count == 1);
        var storms = MapToolViewModel.BuildStorms([new EveScoutStorm { SystemId = S3, SystemName = "Ns-Three", DisplayName = "Made-up Storm", HoursInSystem = 2 }], graph);
        Check("storms, region tier: the region with one", storms.ContainsKey(S3) && storms.ContainsKey(RegA) && storms[RegA].Title == string.Format(MapText.StormRegionTitle, "Reg-Alpha"));
        Check("holes and storms: none, no marks", MapToolViewModel.BuildHoles([], graph).Marks.Count == 0 && MapToolViewModel.BuildStorms([], graph).Count == 0);
    }

    /// <summary>A map that carries both tiers: three systems, and their two regions.</summary>
    private static MapGraph Graph() => new(
    [
        new MapNode(RegA, "Reg-Alpha", 0, 0, 0, false, RegionId: RegA),
        new MapNode(RegB, "Reg-Beta", 10, 0, 0, false, RegionId: RegB),
        new MapNode(S3, "Ns-Three", 6, 0, -0.4, false, RegionName: "Reg-Alpha", Tier: 1, RegionId: RegA),
        new MapNode(S4, "Ns-Four", 10, 2, -0.5, false, RegionName: "Reg-Beta", Tier: 1, RegionId: RegB),
        new MapNode(S5, "Ns-Five", 13, 0, -0.6, false, RegionName: "Reg-Beta", Tier: 1, RegionId: RegB),
    ], [new MapEdge(S3, S4), new MapEdge(S4, S5)]) { IsContinuous = true };

    private static async Task CampaignsAsync(MapToolViewModel tool, UniverseTabViewModel map)
    {
        var tab = tool.ShowCampaignsTab()!;
        Check("campaigns tab: one", tool.ShowCampaignsTab() == tab && tool.SelectedTab == tab && tab.TabTitle == MapText.CampaignsTab && tab.TabGlyph == "⚔");
        Check("campaigns tab: the three campaigns", await Until(() => tab.Rows.Count == 3), $"{tab.Rows.Count}: {tab.Summary}");
        Check("campaigns tab: counted, one running", tab.HasRows && tab.Summary == string.Format(MapText.CampaignsSummary, 3, 1), tab.Summary);
        var running = tab.Rows.First(r => r.CampaignId == 801);
        Check("campaigns tab: the running one", running is { Running: true, SystemLabel: "Ns-Four", RegionLabel: "Reg-Beta", Defender: "Made-up Alliance" }
                                                 && running.Kind == MapText.CampaignKindIhub && running.State == MapText.CampaignStateRunning
                                                 && running.Scores == string.Format(MapText.CampaignScores, 60.0, 40.0) && running.When.Length > 0 && running.Start.Length > 0,
            $"{running.Defender} {running.Scores}");
        var coming = tab.Rows.First(r => r.CampaignId == 802);
        Check("campaigns tab: one to come, its defender by id until named", !coming.Running && coming.State == MapText.CampaignStateScheduled && coming.Scores == ""
                                                                            && coming.Kind == MapText.CampaignKindTcu && coming.Defender == string.Format(MapText.BridgeAllianceId, Alliance2), coming.Defender);
        Check("campaigns tab: a freeport, no defender", tab.Rows.First(r => r.CampaignId == 803) is { Defender: "" } f && f.Kind == MapText.CampaignKindFreeport);
        Check("campaigns tab: the regions to filter by", tab.Regions.Select(r => r.Value).SequenceEqual([0, RegA, RegB]), string.Join(",", tab.Regions.Select(r => r.Label)));
        tab.Region = tab.Regions.First(r => r.Value == RegB);
        Check("campaigns tab: one region", tab.Rows.Select(r => r.CampaignId).OrderBy(x => x).SequenceEqual([801L, 802L]));
        tab.Region = null!;
        Check("campaigns tab: a list letting go is no choice", tab.Region.Value == RegB);
        tab.Region = tab.Regions[0];
        Check("campaign words: a kind ESI may add later", CampaignText.Kind("made_up_defense") == "made_up_defense" && CampaignText.Kind("station_defense") == MapText.CampaignKindStation);

        Check("campaigns on the map: a mark on each, ringed once started", await Until(() => map.Map.Campaigns is { Count: >= 3 })
            && map.Map.Campaigns![S4].Running && !map.Map.Campaigns[S6].Running && map.Map.Campaigns[S4].Title == string.Format(MapText.CampaignTitle, "Ns-Four"),
            string.Join(",", map.Map.Campaigns?.Keys ?? []));
        var regionMarks = MapToolViewModel.BuildCampaigns(
            [new SovCampaign(1, "ihub_defense", S4, "Ns-Four", RegB, "Reg-Beta", 0, 0, null, "", null, null, DateTimeOffset.UtcNow.AddHours(-1), 0)], Graph());
        Check("campaigns, region tier: the region holding one", regionMarks.ContainsKey(RegB) && regionMarks[RegB].Running && !regionMarks.ContainsKey(RegA));
        Check("campaigns: none, no marks", MapToolViewModel.BuildCampaigns([], Graph()).Count == 0);

        // A row opens its system's page.
        await running.OpenCommand.Execute().ToTask();
        Check("campaigns tab: a row opens its system", tool.SelectedTab is SystemTabViewModel { SystemId: S4 });
        await tool.SelectedTab!.CloseCommand.Execute().ToTask();
        await tab.CloseCommand.Execute().ToTask();
        Check("campaigns tab: closed", !tool.AllTabs.Contains(tab));
    }

    private static async Task SkyhooksAsync(MapToolViewModel tool, UniverseTabViewModel tab, Parts p)
    {
        var map = tab.Map;
        static int Asked() => World.Web.Seen.Count(s => s.Route == "skyhooks/raidable");
        var asked = Asked();

        // Nothing shows them: nothing is read.
        map.ShowSkyhooks = false;
        await tool.ReloadSkyhooksAsync();
        Check("skyhooks: not read while no map shows them", Asked() == asked && map.SkyhooksAvailable && map.VisibleSkyhooks is null);

        // Switched on, they are asked for at once. The first answer is an error.
        map.ShowSkyhooks = true;
        Check("skyhooks: a list that can't be read is said, not shown as none", await Until(() => map.VisibleSkyhookWarning == MapText.SkyhookUnread) && map.SkyhookSummary == "", map.SkyhookWarning);
        map.ShowSkyhooks = false;
        Check("skyhooks: nothing said while they are off", map.VisibleSkyhookWarning == "");
        map.ShowSkyhooks = true;
        asked = Asked();
        await tool.ReloadSkyhooksAsync();
        Check("skyhooks: not asked again at once after an error", Asked() == asked);

        // Read by another service, past the wait: what ESI answers when it is well.
        var service = p.WellSkyhooks;
        var list = await Task.Run(() => service.GetAsync());
        Check("skyhooks: read, the soonest to close first", !list.Failed && list.Skyhooks.Select(s => s.PlanetId).SequenceEqual([40_991_014L, 40_991_012, 40_991_011, Planet, 40_991_013]),
            string.Join(",", list.Skyhooks.Select(s => s.PlanetId)));
        asked = Asked();
        await Task.Run(() => service.GetAsync());
        Check("skyhooks: read once in five minutes", Asked() == asked && service.Last == list);

        tab.ApplySkyhooks(list, true);
        var now   = AppClock.UtcNow;
        var marks = map.VisibleSkyhooks;
        Check("skyhooks on the map: where one is open or to come, none where it has ended", marks is not null && marks.ContainsKey(S3) && marks.ContainsKey(S4) && !marks.ContainsKey(S5),
            string.Join(",", marks?.Keys ?? []));
        Check("skyhooks: open and to come told apart, several counted", marks![S4] is { Open: true, Count: 3 } && marks[S3] is { Open: false, Count: 1 });
        var lines = marks[S4].Detail.Split('\n');
        Check("skyhooks: a system's, the soonest to close first and the one to come last", lines.Length == 3 && lines[0].StartsWith(string.Format(MapText.SkyhookPlanetId, 40_991_012), StringComparison.Ordinal)
            && lines[1].StartsWith("Ns-Four I", StringComparison.Ordinal) && lines[2].StartsWith(string.Format(MapText.SkyhookPlanetId, 40_991_013), StringComparison.Ordinal), marks[S4].Detail);
        Check("skyhooks: counted, with when they were read", map.SkyhookSummary == string.Format(MapText.SkyhookSummary, 2, 2, list.ReadAt!.Value.UtcDateTime) && map.SkyhookWarning == "", map.SkyhookSummary);

        // By the clock, with no other read.
        var graph = Graph();
        var later = SkyhookText.Marks(list, graph, now.AddMinutes(40));
        Check("skyhooks: one to come opens by the clock", later[S3].Open && SkyhookText.Line(list.Skyhooks[3], now.AddMinutes(40)).Contains(CampaignText.Span(TimeSpan.FromMinutes(109.9)), StringComparison.Ordinal),
            SkyhookText.Line(list.Skyhooks[3], now.AddMinutes(40)));
        Check("skyhooks: gone once all have ended", SkyhookText.Marks(list, graph, now.AddHours(4)).Count == 0);
        Check("skyhooks: the next change is the next to open", list.NextChange(now) == list.Skyhooks[3].Start && list.NextChange(now.AddHours(4)) is null);
        Check("skyhooks, region tier: a mark on each region holding any", later[RegA] is { Count: 1, Open: true } && later[RegB] is { Count: 3 } && later[RegB].Title == string.Format(MapText.SkyhookTitle, "Reg-Beta"));

        // Failing after a good read: the marks stay, and their age is said.
        var stale = list with { Failed = true };
        tab.ApplySkyhooks(stale, true);
        Check("skyhooks: old marks stay and say so", map.VisibleSkyhooks!.ContainsKey(S4) && map.VisibleSkyhookWarning.Length > 0 && SkyhookText.Warning(stale, list.ReadAt.Value.AddMinutes(14)).Contains(string.Format(MapText.DurationM, 14), StringComparison.Ordinal));
        tab.ApplySkyhooks(list, true);

        // On a system's page, from the tool's own service once its wait after the error is over.
        var page = new SystemPageViewModel(p.SystemView, p.Kills, p.Servers, p.Signatures, p.Errors)
        {
            ExtrasSource = (id, _) => Task.FromResult(new SystemMapExtras(null, [], [], null, [], Skyhooks: [.. list.Current(now).Where(s => s.SystemId == id)])),
        };
        await page.LoadAsync(S4);
        Check("system page: its skyhooks, a line each", await Until(() => page.Skyhooks.Split('\n').Length == 3), page.Skyhooks);
        await page.LoadAsync(S5);
        Check("system page: none where it has ended", await Until(() => page.Skyhooks == ""), page.Skyhooks);
    }

    private static async Task BridgesAsync(MapToolViewModel tool, UniverseTabViewModel map, JumpBridgeService bridges)
    {
        var tab = tool.ShowBridgesTab()!;
        Check("bridges tab: one", tool.ShowBridgesTab() == tab && tab.TabTitle == MapText.JumpBridgesTab && tab.TabGlyph == "⇄");
        var list = await bridges.GetAsync();
        Check("bridges tab: every bridge known", await Until(() => tab.Rows.Count == list.Bridges.Count && tab.Rows.Count > 0), $"{tab.Rows.Count} of {list.Bridges.Count}");
        Check("bridges tab: counted by where they came from",
            tab.HasRows && tab.Summary == string.Format(MapText.BridgesSummary, list.Bridges.Count, list.Bridges.Count(b => b.FromEsi), list.Bridges.Count(b => b.IsManual)), tab.Summary);
        Check("bridges tab: the gate whose name is no bridge", tab.HasUnread && tab.Unread.Any(u => u.Contains("Gate under construction", StringComparison.Ordinal)));
        var esi = tab.Rows.First(r => r.Bridge.FromEsi);
        Check("bridges tab: one from ESI, both ends, fuel, who may jump it", esi.Source == MapText.BridgeSourceEsiBoth && esi.Fuel.Length > 0 && esi.FuelLow
                                                                              && esi.Access.Contains("Made-up Alliance", StringComparison.Ordinal) && !esi.CanRemove, esi.Access);
        var manual = tab.Rows.First(r => r.Bridge.IsManual);
        Check("bridges tab: one by hand, with its note", manual.Source == MapText.BridgeSourceManual && manual.Note == "hand-made" && manual.CanRemove && manual.Fuel == "");
        Check("bridges on the map: a line for each", await Until(() => map.Map.Bridges?.Count == list.Bridges.Count)
            && map.Map.Bridges!.Any(l => l.FromId == S3 && l.ToId == S5 && l.Complete) && map.Map.Bridges!.Any(l => l.Detail.Contains(MapText.BridgeAddedByHand, StringComparison.Ordinal)));

        await tab.AddCommand.Execute().ToTask();
        Equal("bridges tab: add with nothing picked", MapText.BridgePickBoth, tab.Message);
        tab.FromText = "hs-o";
        Check("bridges tab: suggestions, systems only", await Until(() => tab.FromPlaces.Any(p => p.SystemId == S1)) && tab.FromPlaces.All(p => p.IsSystem));
        tab.ToText = "ns-si";
        Check("bridges tab: suggestions for the far end", await Until(() => tab.ToPlaces.Any(p => p.SystemId == S6)));
        tab.From = tab.FromPlaces.First(p => p.SystemId == S1);
        tab.To   = tab.ToPlaces.First(p => p.SystemId == S6);
        tab.Note = "made-up note";
        await tab.AddCommand.Execute().ToTask();
        Check("bridges tab: added, the boxes cleared", tab.Message == string.Format(MapText.BridgeAdded, "Hs-One", "Ns-Six") && tab.From is null && tab.ToText == "" && tab.Note == "", tab.Message);
        Check("bridges tab: listed, and on the map", await Until(() => tab.Rows.Any(r => r.Bridge is { SystemA: S1, SystemB: S6 }))
                                                     && await Until(() => map.Map.Bridges?.Any(l => l.FromId == S1 && l.ToId == S6) == true));
        tab.From = new PlaceMatch("Hs-One", "", RegA, S1);
        tab.To   = new PlaceMatch("Ns-Six", "", RegB, S6);
        await tab.AddCommand.Execute().ToTask();
        Equal("bridges tab: the same again is refused", MapText.BridgeNotAdded, tab.Message);

        tab.PasteText = "Ls-Two » Ns-Six - Made-up Paste\nnot a bridge at all";
        await tab.ImportCommand.Execute().ToTask();
        Check("bridges tab: a pasted list, what could not be read left in the box",
            tab.Message == string.Format(MapText.BridgesImported, 1, 0, 1) && tab.PasteText == "not a bridge at all", tab.Message);

        // A row opens either end; one added by hand goes.
        var added = await Until(() => tab.Rows.Any(r => r.Bridge is { SystemA: S1, SystemB: S6 })) ? tab.Rows.First(r => r.Bridge is { SystemA: S1, SystemB: S6 }) : null;
        if (added is not null)
        {
            await added.OpenBCommand.Execute().ToTask();
            Check("bridges tab: a row opens its far end", tool.SelectedTab is SystemTabViewModel { SystemId: S6 });
            await tool.SelectedTab!.CloseCommand.Execute().ToTask();
            await added.OpenACommand.Execute().ToTask();
            Check("bridges tab: and its near end", tool.SelectedTab is SystemTabViewModel { SystemId: S1 });
            await tool.SelectedTab!.CloseCommand.Execute().ToTask();
            await added.RemoveCommand.Execute().ToTask();
            Check("bridges tab: removed", await Until(() => tab.Rows.All(r => r.Bridge is not { SystemA: S1, SystemB: S6 })));
        }
        foreach (var b in (await bridges.GetAsync()).Bridges.Where(b => b.IsManual && b.SystemB == S6)) await bridges.RemoveAsync(b.ManualId!.Value);

        // Two reloads at once, the older one last to finish: its list is old, and is not shown.
        var fresh = await bridges.GetAsync();
        await Until(() => tab.Rows.Count == fresh.Bridges.Count);
        var slow = new TaskCompletionSource<JumpBridgeList>();
        var older = tool.ReloadBridgesAsync(() => slow.Task);
        await tool.ReloadBridgesAsync(() => Task.FromResult(fresh));
        slow.SetResult(fresh with { Bridges = [.. fresh.Bridges, fresh.Bridges[0]] });
        await older;
        Check("bridges tab: an older reload finishing last changes nothing", tab.Rows.Count == fresh.Bridges.Count && map.Map.Bridges?.Count == fresh.Bridges.Count, $"{tab.Rows.Count} of {fresh.Bridges.Count}");
        // And one that failed holds nothing back.
        var waiting = new TaskCompletionSource<JumpBridgeList>();
        var before = tool.ReloadBridgesAsync(() => waiting.Task);
        await tool.ReloadBridgesAsync(() => Task.FromException<JumpBridgeList>(new InvalidOperationException("made-up failure")));
        waiting.SetResult(fresh with { Bridges = [] });
        await before;
        Check("bridges tab: a newer reload that failed does not drop the one before it", tab.Rows.Count == 0);
        await tool.ReloadBridgesAsync();
        Check("bridges tab: and the next shows what there is", tab.Rows.Count == fresh.Bridges.Count);

        // A bridge's access in each case: no sovereignty read, nobody holding it, no capital, free.
        var one = list.Bridges.First(b => b.FromEsi);
        Check("bridge access: unknown without sovereignty", BridgeRowVm.AccessText(one with { Directions = null }) == MapText.BridgeSovUnknown);
        var dir = one.Directions![0];
        string End(int id) => id == one.SystemA ? one.NameA : one.NameB;
        Check("bridge access: nobody holds it", BridgeRowVm.AccessText(one with { Directions = [dir with { AllianceId = 0 }] })
                                                == string.Format(MapText.BridgeNoSov, End(dir.FromSystemId), End(dir.ToSystemId)));
        Check("bridge access: no capital, no zone", BridgeRowVm.AccessText(one with { Directions = [dir with { Zone = 0 }] }).Contains(MapText.BridgeZoneNoCapital, StringComparison.Ordinal));
        Check("bridge access: the home zone is free", BridgeRowVm.AccessText(one with { Directions = [dir with { Zone = 1, DistanceLy = 2 }] })
                                                      .Contains(string.Format(MapText.BridgeZoneFree, 2.0), StringComparison.Ordinal));
        Check("bridge rows: ESI with one end, and both ESI and hand", new BridgeRowVm(one with { Gates = [one.Gates[0]] }, tab).Source == MapText.BridgeSourceEsiOne
                                                                      && new BridgeRowVm(one with { ManualId = 99 }, tab).Source == MapText.BridgeSourceBoth);
        await tab.CloseCommand.Execute().ToTask();
    }

    private static async Task TabsAsync(MapToolViewModel tool, UniverseTabViewModel first)
    {
        // A system opened twice is one tab.
        tool.OpenSystem(0);
        Check("tabs: no system, no tab", tool.AllTabs.Count() == 1);
        tool.OpenSystem(S3);
        var sys = (SystemTabViewModel)tool.SelectedTab!;
        tool.SelectedTab = first;
        tool.OpenSystem(S3);
        Check("tabs: a system already open is brought forward", tool.SelectedTab == sys && tool.AllTabs.Count() == 2 && sys.TabGlyph == "●");
        Check("tabs: the system tab named once its page is in", await Until(() => sys.TabTitle == "Ns-Three") && sys.ToString() == "Ns-Three", sys.TabTitle);

        // Side by side: a tab dragged to the right.
        tool.IsDraggingTab = true;
        Check("tabs: the drop zone while dragging, with a tab to spare", tool.ShowSplitDropZone);
        tool.MoveTab(sys, tool.RightPane);
        tool.IsDraggingTab = false;
        Check("tabs: split", tool.IsSplit && sys.Pane == tool.RightPane && tool.ActivePane == tool.RightPane && tool.RightPane.IsActive && !tool.LeftPane.IsActive && !tool.ShowSplitDropZone);
        var second = tool.NewUniverseTab();
        Check("tabs: a new tab opens on the side last used", second.Pane == tool.RightPane && tool.RightPane.Tabs.Count == 2);
        tool.MoveTab(second, tool.RightPane, 0);
        Check("tabs: moved along its strip", tool.RightPane.Tabs.IndexOf(second) == 0);
        tool.MoveTab(second, tool.RightPane, 5);
        Check("tabs: to the end", tool.RightPane.Tabs.IndexOf(second) == 1);
        tool.SelectedTab = first;
        Check("tabs: choosing a tab on the left makes the left side active", tool.ActivePane == tool.LeftPane && tool.SelectedTab == first);
        Check("tabs: the map used last", tool.ShowUniverseTab() == first);

        // The left side emptied: the right side's tabs move over, keeping the one on show.
        tool.SelectedTab = second;
        tool.MoveTab(first, tool.RightPane);
        Check("tabs: the left side never the empty one", !tool.IsSplit && tool.LeftPane.Tabs.Count == 3 && tool.RightPane.Tabs.Count == 0
                                                          && tool.AllTabs.All(t => t.Pane == tool.LeftPane) && tool.ActivePane == tool.LeftPane);
        tool.MoveTab(sys, tool.RightPane);
        tool.CloseTab(sys);
        Check("tabs: the split closes with the right side's last tab", !tool.IsSplit && tool.ActivePane == tool.LeftPane && !tool.AllTabs.Contains(sys));
        tool.CloseTab(sys);   // twice: nothing
        await second.CloseCommand.Execute().ToTask();
        await first.SelectCommand.Execute().ToTask();
        Check("tabs: back to the one map", tool.AllTabs.SequenceEqual([first]) && tool.SelectedTab == first);
        tool.MoveTab(first, tool.LeftPane, 0);
        Check("tabs: moved onto itself, nothing", tool.LeftPane.Tabs.Count == 1);
    }

    private static async Task SearchAsync(MapToolViewModel tool)
    {
        var before = tool.AllTabs.Count();
        tool.SearchText = "reg-be";
        Check("search: a region", await Until(() => tool.Places.Any(p => p.IsRegion && p.RegionId == RegB)), string.Join(",", tool.Places.Select(p => p.Name)));
        tool.SelectedPlace = tool.Places.First(p => p.IsRegion && p.RegionId == RegB);
        Check("search: a region opens a map framed on it, and the box empties",
            await Until(() => tool.AllTabs.Count() == before + 1 && tool.SearchText == "" && tool.SelectedPlace is null) && tool.SelectedTab is UniverseTabViewModel);
        var regionTab = (UniverseTabViewModel)tool.SelectedTab!;
        Check("search: the map titled for the region", await Until(() => regionTab.TabTitle.Contains("Reg-Beta", StringComparison.Ordinal)), regionTab.TabTitle);

        tool.SearchText = "con-gam";
        Check("search: a constellation", await Until(() => tool.Places.Any(p => p.IsConstellation)), string.Join(",", tool.Places.Select(p => p.Name)));
        tool.SelectedPlace = tool.Places.First(p => p.IsConstellation);
        Check("search: a constellation opens a map too", await Until(() => tool.AllTabs.Count() == before + 2 && tool.SearchText == ""));
        var conTab = (UniverseTabViewModel)tool.SelectedTab!;

        tool.SearchText = "ns-fiv";
        Check("search: a system", await Until(() => tool.Places.Any(p => p.SystemId == S5)));
        tool.SelectedPlace = tool.Places.First(p => p.SystemId == S5);
        Check("search: a system opens its page", await Until(() => tool.SelectedTab is SystemTabViewModel { SystemId: S5 }));
        var sysTab = tool.SelectedTab!;

        await tool.FocusConstellationAsync("Con-Alpha");
        Check("focus: a constellation on the map used last", tool.SelectedTab == conTab);
        await tool.FocusRegionAsync(RegA);
        Check("focus: a region on it too", tool.SelectedTab == conTab);
        foreach (var t in new MapTabViewModel[] { sysTab, conTab, regionTab }) tool.CloseTab(t);
        Check("search: tabs closed again", tool.AllTabs.Count() == before);
    }

    private static async Task SystemPageAsync(MapToolViewModel tool)
    {
        // What the map adds to a system's page: its zone, its bridges, its holes, its campaigns.
        var three = await tool.LoadExtrasAsync(S3, CancellationToken.None);
        Check("page extras: the bridge at Ns-Three", three.Bridges.Any(b => b.SystemA == S3 && b.SystemB == S5));
        Check("page extras: the zone it is in", three.Zone is { AllianceId: Alliance1, CapitalSystemId: S6 } z && z.Zone > 0, $"{three.Zone}");
        Check("page extras: the hole out of it", three.Holes.Count == 1 && three.Holes[0].OtherSystemId == S5);
        Check("page extras: the campaign at it", three.Campaigns is { Count: 1 } c && c[0].CampaignId == 803);
        var two = await tool.LoadExtrasAsync(S2, CancellationToken.None);
        Check("page extras: the storm in Ls-Two, no hole open", two.Storms is { Count: 1 } && two.Holes.Count == 0 && two.Own.Count == 0 && two.Hostiles is null);

        tool.OpenSystem(S3);
        var tab = (SystemTabViewModel)tool.SelectedTab!;
        Check("system page: loaded", await Until(() => tab.Page.Name == "Ns-Three", 20), tab.Page.Name);
        Check("system page: the map's bridge on it", await Until(() => tab.Page.HasBridges, 20));
        await tab.Page.RefreshAsync();
        await tab.CloseCommand.Execute().ToTask();
    }

    private static async Task JumpPlannerAsync(MapToolViewModel tool, JumpPlannerViewModel planner, UniverseTabViewModel map)
    {
        var tab = tool.ShowJumpPlannerTab()!;
        Check("jump planner tab: one", tool.ShowJumpPlannerTab() == tab && tab.TabTitle == MapText.JumpPlannerTab && tab.TabGlyph == "⤴" && tab.Planner == planner);
        Check("jump planner: the hulls", await Until(() => planner.SelectedShip is not null));
        planner.SelectedShip = planner.Ships.First(s => s.TypeId == TJumpFreighter);
        planner.SystemSearch = "Ns-Three";
        await planner.AddWaypointCommand.Execute().ToTask();
        planner.SystemSearch = "Ns-Five";
        await planner.AddWaypointCommand.Execute().ToTask();
        planner.ShowOnMap = true;
        await planner.PlanCommand.Execute().ToTask();
        Check("jump planner: a route", await Until(() => planner.Legs.Count > 0 && planner.MapRoute is not null), planner.StatusText);
        Check("jump planner: on the map, dashed all the way", await Until(() => map.Map.Routes is { Count: 1 } r && r[0].Count == planner.Legs.Count + 1 && r[0].Skip(1).All(s => s.Jumped)),
            $"{map.Map.Routes?.Count}");
        planner.ShowOnMap = false;
        Check("jump planner: off the map", await Until(() => map.Map.Routes is not { Count: > 0 }));
        planner.ShowOnMap = true;
        Check("jump planner: on again", await Until(() => map.Map.Routes is { Count: 1 }));
        await tab.CloseCommand.Execute().ToTask();
        Check("jump planner tab: closed, its route off the map", !tool.AllTabs.Contains(tab) && map.Map.Routes is not { Count: > 0 });
        await planner.ClearCommand.Execute().ToTask();
    }

    private static async Task LiveAsync(MapToolViewModel tool, UniverseTabViewModel map)
    {
        // The avoid list ringed on every map, whoever changed it.
        RouteAvoidList.Add(S2);
        Check("avoid list: ringed on the map", await Until(() => map.Map.Avoided?.Contains(S2) == true));
        RouteAvoidList.Remove(S2);
        Check("avoid list: and taken off", await Until(() => map.Map.Avoided?.Contains(S2) != true));

        // On screen: the live loop reads the campaigns and bridges at once; the alert zone when a map wants it.
        map.Map.ShowAlertZones = true;
        tool.SetOnScreen(true);
        tool.SetOnScreen(true);   // twice: one loop
        Check("live: the bridges read on starting", await Until(() => map.Map.Bridges is { Count: > 0 }));
        Check("live: the alert zone read for the map showing it", await Until(() => map.Map.AlertZone is not null, 15));
        Check("live: the intel snapshot followed", tool.IntelSnapshots is not null);
        tool.SetOnScreen(false);
        map.Map.ShowAlertZones = false;
    }

    private static void NpcMarks()
    {
        var now = DateTimeOffset.UtcNow;
        var graph = Graph();
        var live = new LiveMapSnapshot(new Dictionary<int, SystemHostiles>(), new Dictionary<int, IReadOnlyList<OwnPilot>>(), now,
            Diamonds: new Dictionary<int, IReadOnlyList<DiamondActivity>>
            {
                [S3] = [new DiamondActivity(S3, "Made-up Raiders", 1, now.AddHours(-2), now.AddHours(-2), false, []),
                        new DiamondActivity(S3, "Made-up Pirates", 6, now.AddDays(-3), now.AddMinutes(-30), false, [(991_001, "Test Hull"), (991_002, "Other Hull")])],
                [S4] = [new DiamondActivity(S4, "Made-up Raiders", 3, now.AddHours(-5), now.AddHours(-1), true, [])],
                [99] = [new DiamondActivity(99, "Nowhere", 1, now, now, false, [])],
            },
            Capitals: new Dictionary<int, IReadOnlyList<NpcCapitalSighting>>
            {
                [S5] = [new NpcCapitalSighting("Made-up Titan", 991_200, NpcCapitalKind.Titan, "Made-up Pirates", S5, now.AddHours(-1), 2),
                        new NpcCapitalSighting("Made-up Dread", 991_201, NpcCapitalKind.Dreadnought, "Made-up Pirates", S5, now.AddHours(-3), 1)],
                [S4] = [new NpcCapitalSighting("Made-up Super", 991_202, NpcCapitalKind.Supercarrier, "", S4, now.AddDays(-2), 1)],
            });
        var all = MapToolViewModel.BuildNpcMarks(live, graph, true, new HashSet<NpcCapitalKind> { NpcCapitalKind.Titan, NpcCapitalKind.Supercarrier, NpcCapitalKind.Dreadnought });
        Check("npc marks: a system's ♦ kills summed", all.TryGetValue(S3, out var three) && three.DiamondKills == 7 && three.DiamondTitle == string.Format(MapText.LiveDiamondTitle, "Ns-Three", 7));
        Check("npc marks: a lone kill said as one, a run over days, the hulls listed",
            three!.DiamondRows!.Count == 3 && three.DiamondRows[1].ShipTypeId == 991_001 && three.DiamondRows[2].Text == string.Format(MapText.LiveDiamondHulls, "Test Hull, Other Hull"),
            string.Join(" | ", three.DiamondRows.Select(r => r.Text)));
        Check("npc marks: a run going on past what is read", all[S4].DiamondDetail!.Length > 0 && all[S4].CapitalGlyph == MapText.NpcGlyphSuper);
        Check("npc marks: the biggest capital's glyph, each capital listed", all[S5].CapitalGlyph == MapText.NpcGlyphTitan && all[S5].CapitalRows!.Count == 2 && all[S5].DiamondKills == 0);
        Check("npc marks: a system not on the map, none", !all.ContainsKey(99));
        Check("npc marks, regions: which systems", all.ContainsKey(RegA) && all.ContainsKey(RegB) && all[RegB].CapitalGlyph == MapText.NpcGlyphTitan
                                                   && all[RegB].CapitalTitle == string.Format(MapText.LiveCapitalsTitle, 3, "Reg-Beta") && all[RegA].CapitalGlyph is null);
        var dreads = MapToolViewModel.BuildNpcMarks(live, graph, false, new HashSet<NpcCapitalKind> { NpcCapitalKind.Dreadnought });
        Check("npc marks: switches followed — no ♦, only dreadnoughts", !dreads.ContainsKey(S3) && dreads[S5].CapitalGlyph == MapText.NpcGlyphDread && dreads[S5].CapitalRows!.Count == 1 && !dreads.ContainsKey(S4));
    }
}
