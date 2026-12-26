using EveConsole.Api;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// The jump planner, the gate router with its bridges, the bridge list, and the map's own
/// queries, on the made-up cluster in <see cref="Seed"/>. Every figure expected below is worked
/// from the positions there.
/// </summary>
internal static class MapChecks
{
    private static World _w = null!;
    private static string Path(IEnumerable<int> ids) => string.Join(",", ids.Select(Name));
    private static string Name(int id) => Systems.FirstOrDefault(s => s.Id == id).Name ?? id.ToString();
    private static bool Near(double a, double b, double tol = 1e-6) => Math.Abs(a - b) < tol;

    public static async Task RunAsync(World w)
    {
        _w = w;
        await JumpPlannerAsync();
        await BridgesAsync();
        await RoutesAsync();
        await UniverseAsync();
    }

    // ── Jump drives ────────────────────────────────────────────────────────────

    private static async Task JumpPlannerAsync()
    {
        var jp = _w.Get<JumpPlannerService>();

        Check("range: +20% a level of the calibration skill, five at most", Near(JumpPlannerService.MaxRange(5, 5), 10) && Near(JumpPlannerService.MaxRange(5, 9), 10) && Near(JumpPlannerService.MaxRange(5, -1), 5));
        Check("fuel: -10% a level of the conservation skill", Near(JumpPlannerService.FuelFor(4, 10, 5), 20) && Near(JumpPlannerService.FuelFor(4, 10, 0), 40));

        var ships = await jp.GetShipsAsync();
        Check("ships: hulls with a jump drive, longest range first; no structure, nothing unreleased",
            ships.Select(s => s.TypeId).SequenceEqual([TCovert, TJumpFreighter]), string.Join(", ", ships.Select(s => s.Name)));
        var jf = ships.First(s => s.TypeId == TJumpFreighter);
        Check("ships: the isotope each burns, by name", jf.FuelTypeName == "Test Isotopes" && jf.FuelPerLy == 10 && jf.ToString() == "Test Jump Freighter"
                                                       && ships[0].FuelTypeName == "Other Isotopes");

        // 5 ly: Ls-Two → Ns-Three (4) → Ns-Four (√20) → Ns-Five (√13). The way through the closed
        // region (4 + 2 + 5) and the wormhole system (4 + 3.04 + 4.03) are shorter, and not allowed.
        var plan = await jp.PlanAsync(S2, S5, jf, 0, 0);
        var walk = plan.Legs.Select(l => l.FromSystemId).Append(plan.Legs.LastOrDefault()?.ToSystemId ?? 0).ToList();
        var total = 4 + Math.Sqrt(20) + Math.Sqrt(13);
        Check("plan: 5 ly, three jumps, never through closed or wormhole space", plan.Ok && Path(walk) == "Ls-Two,Ns-Three,Ns-Four,Ns-Five", Path(walk));
        Check("plan: distance and fuel added up", Near(plan.TotalDistanceLy, total) && Near(plan.TotalFuel, total * 10) && plan.FuelTypeName == "Test Isotopes" && plan.MaxRangeLy == 5,
            $"{plan.TotalDistanceLy} {plan.TotalFuel}");
        Check("plan: each leg says where", plan.Legs[0] is { FromSystem: "Ls-Two", FromRegionId: RegA, ToSystem: "Ns-Three", DistanceLy: 4 } && plan.Legs[2].ToRegion == "Reg-Beta");

        var far = await jp.PlanAsync(S2, S5, jf, 5, 5);
        Check("plan: at 10 ly two jumps, over the least distance (Ns-Three, not Ns-Four)",
            far.Legs.Count == 2 && far.Legs[0].ToSystemId == S3 && Near(far.TotalDistanceLy, 11) && Near(far.TotalFuel, 55), $"{far.Legs.Count} {far.TotalDistanceLy}");

        var keep = await jp.PlanAsync(S2, S5, jf, 0, 0, JumpMidpoints.KeepstarSystems);
        Check("plan: Keepstar stops only, out of reach at 5 ly", !keep.Ok && keep.Problem == string.Format(MapText.RouteNoneKeepstar, 5.0), keep.Problem ?? "");
        var keepFar = await jp.PlanAsync(S2, S5, jf, 5, 0, JumpMidpoints.KeepstarSystems);
        Check("plan: Keepstar stops at 10 ly go by the Keepstar", keepFar.Ok && keepFar.Legs[0].ToSystemId == S4, keepFar.Problem ?? Path(keepFar.Legs.Select(l => l.ToSystemId)));
        var stations = await jp.PlanAsync(S2, S5, jf, 0, 0, JumpMidpoints.StationSystems);
        Check("plan: station stops: Ns-Three's Astrahus counts", stations.Ok && stations.Legs.Count == 3);
        var citadel = await jp.PlanAsync(S2, S5, jf, 0, 0, JumpMidpoints.CitadelSystems);
        Check("plan: citadel stops: an Astrahus is no citadel to stage from", !citadel.Ok && citadel.Problem == string.Format(MapText.RouteNone, 5.0), citadel.Problem ?? "");
        var stationsNone = await jp.PlanAsync(S6, S2, jf, 0, 0, JumpMidpoints.StationSystems);
        Check("plan: nothing within range", !stationsNone.Ok && stationsNone.Problem == string.Format(MapText.RouteNoneStations, 5.0));
        Check("plan: a high-sec start", (await jp.PlanAsync(S1, S5, jf, 0, 0)).Problem == MapText.RouteStartHighSec);
        Check("plan: a high-sec end", (await jp.PlanAsync(S5, S8, jf, 0, 0)).Problem == MapText.RouteDestinationHighSec);
        Check("plan: the same system", (await jp.PlanAsync(S5, S5, jf, 0, 0)).Problem == MapText.RouteSameSystem);
        Check("plan: a wormhole system is no start", (await jp.PlanAsync(SDeep, S5, jf, 0, 0)).Problem == MapText.RouteStartHighSec);

        Check("ships: how much of a jump tires, all of it where the hull doesn't say", jf.FatigueShare == 0.1 && ships[0].FatigueShare == 1);

        // The avoid list: another stop is found, the ends are the user's own, and it says when the list is what stands in the way.
        var clear = await jp.PlanAsync(S2, S5, jf, 5, 5, avoid: [S3, S2, S5]);
        Check("plan: a stop on the avoid list is gone round", clear.Ok && clear.Legs.Select(l => l.ToSystemId).SequenceEqual([S4, S5]), clear.Problem ?? "");
        var stuck = await jp.PlanAsync(S2, S5, jf, 0, 0, avoid: [S3]);
        Check("plan: no route but through the avoid list, said so", stuck.Problem == string.Format(MapText.RouteNoneAvoided, 5.0), stuck.Problem ?? "");
        Check("plan: no route at all isn't blamed on the list",
            (await jp.PlanAsync(S6, S2, jf, 0, 0, avoid: [S3])).Problem == string.Format(MapText.RouteNone, 5.0));
        Check("alternatives: none on the avoid list", (await jp.AlternativesAsync(S2, S5, 10, avoid: [S4])).All(a => a.Id != S4));

        var alts = await jp.AlternativesAsync(S2, S5, 10);
        Check("alternatives: every stop in reach of both ends, the shortest way first",
            alts.Select(a => a.Id).SequenceEqual([S3, S4]) && Near(alts[0].InLy, 4) && Near(alts[0].OutLy, 7) && alts[0].MapX == 6 * Ly && alts[1].MapY == -2 * Ly,
            string.Join(", ", alts.Select(a => $"{a.Name} {a.InLy:F2}/{a.OutLy:F2}")));
        Check("alternatives: say how far each way", alts[0].Detail == string.Format(MapText.AlternativeDetail, "Reg-Alpha", 4.0, 7.0) && alts[0].ToString() == "Ns-Three");
        Check("alternatives: keepstar stops only", (await jp.AlternativesAsync(S2, S5, 10, JumpMidpoints.KeepstarSystems)).Select(a => a.Id).SequenceEqual([S4]));
        Check("alternatives: none from a system no drive can use", (await jp.AlternativesAsync(S1, S5, 10)).Count == 0);

        var reach = await jp.InRangeAsync(S3, 5);
        Check("in range: by distance", reach.Problem is null && reach.Systems.Select(s => s.Id).SequenceEqual([S2, S4]) && Near(reach.Systems[1].Ly, Math.Sqrt(20)),
            string.Join(", ", reach.Systems.Select(s => $"{s.Name} {s.Ly:F2}")));
        Check("in range: landing at citadels only", (await jp.InRangeAsync(S3, 5, JumpMidpoints.CitadelSystems)).Systems.Select(s => s.Id).SequenceEqual([S4]));
        Check("in range: from high sec, said so", (await jp.InRangeAsync(S1, 5)).Problem == string.Format(MapText.JumpRangeHighSec, "Hs-One"));
        Check("in range: from wormhole space, no drive", (await jp.InRangeAsync(SDeep, 5)).Problem == string.Format(MapText.JumpRangeNoDrive, "W-Deep"));
        Check("in range: an unknown system", (await jp.InRangeAsync(1, 5)).Problem == string.Format(MapText.JumpRangeNoDrive, ""));
        Check("in range: the labels", reach.Systems[0] is { Label: "Ls-Two", RegionLabel: "Reg-Alpha" });

        var found = await jp.SearchSystemsAsync("NS-F");
        Check("search: any case, starting with the text first", found.Select(f => f.Name).SequenceEqual(["Ns-Five", "Ns-Four"]), string.Join(", ", found.Select(f => f.Name)));
        var inside = await jp.SearchSystemsAsync("s-t");
        Check("search: holding the text", inside.Select(f => f.Name).SequenceEqual(["Ls-Two", "Ns-Three"]), string.Join(", ", inside.Select(f => f.Name)));
        Check("search: one letter is too few", (await jp.SearchSystemsAsync("n")).Count == 0 && (await jp.SearchSystemsAsync("  ")).Count == 0);

        var fac = await jp.FacilitiesAsync();
        Check("facilities: the NPC station", fac[S2] is { NpcStation: true, PlayerStructures: 0 } && fac[S2].Badges == MapText.BadgeNpcStation);
        Check("facilities: a Keepstar", fac[S4] is { Keepstar: true, Fortizar: false } && fac[S4].Badges == "Keepstar");
        Check("facilities: an Astrahus is a player structure, not a citadel",
            fac[S3] is { PlayerStructures: 1, Fortizar: false, Keepstar: false } && fac[S3].Badges.Length > 0, fac[S3].Badges);

        var hues = await jp.RegionHuesAsync();
        var gap = Math.Abs(hues["Reg-Alpha"] - hues["Reg-Beta"]) % 360;
        Check("region colours: neighbours as far apart as can be", Near(Math.Min(gap, 360 - gap), 180), $"{hues["Reg-Alpha"]} {hues["Reg-Beta"]}");
        Check("region colours: the same every time", (await jp.RegionHuesAsync()) == hues && hues.Count == 5);

        var names = await jp.SystemNamesAsync();
        Check("system names, with their region", names[S4] == ("Ns-Four", "Reg-Beta", RegB) && names.Count == Systems.Length);
        var links = await jp.StargateLinksAsync();
        Check("gate links: one a pair, lower id first", links.Count == Gates.Length && links.All(l => l.A < l.B), $"{links.Count}");
        var points = await jp.MapPointsAsync();
        Check("map points: the 2D layout, north up", points[S4].X == 10 * Ly && points[S4].Y == -2 * Ly && !points.ContainsKey(SDeep));
    }

    // ── Jump bridges ───────────────────────────────────────────────────────────

    private static List<EsiClient.EsiSovSystem> Sov() =>
    [
        Held(S3, Alliance1, false), Held(S4, Alliance2, false), Held(S5, Alliance1, false), Held(S6, Alliance1, true),
        new EsiClient.EsiSovSystem { SolarSystemId = S11, Claim = new EsiClient.EsiSovClaim { Faction = new EsiClient.EsiSovFaction { FactionId = 500_001 } } },
    ];

    private static EsiClient.EsiSovSystem Held(int system, long alliance, bool capital) => new()
    {
        SolarSystemId = system,
        Claim = new EsiClient.EsiSovClaim { Alliance = new EsiClient.EsiSovAlliance { AllianceId = alliance, IsCapitalSystem = capital } },
    };

    public static JumpBridgeService Bridges(bool withSov, bool failing = false) => new(_w.Db,
        !withSov ? null : failing ? _ => throw new HttpRequestException("made-up outage") : _ => Task.FromResult<List<EsiClient.EsiSovSystem>?>(Sov()));

    private static async Task BridgesAsync()
    {
        Check("zones by light-year", JumpBridgeService.ZoneFor(5) == 1 && JumpBridgeService.ZoneFor(5.01) == 2 && JumpBridgeService.ZoneFor(15) == 3
                                     && JumpBridgeService.ZoneFor(20) == 4 && JumpBridgeService.ZoneFor(20.5) == 5);
        Check("zone multipliers", new[] { 0, 1, 2, 3, 4, 5, 6 }.Select(JumpBridgeService.ZoneMultiplier).SequenceEqual([0, 0, 2, 6, 9, 15, 0]));

        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Ns-Three"] = S3, ["Ns-Five"] = S5 };
        Check("name: the game's form, with a label", JumpBridgeService.ParseName("Ns-Three » Ns-Five - Made-up Bridge", ids) == (S3, S5, "Made-up Bridge"));
        Check("name: arrows of other kinds, no spaces", JumpBridgeService.ParseName("ns-three->NS-FIVE", ids) == (S3, S5, null)
                                                         && JumpBridgeService.ParseName("Ns-Three ⇄ Ns-Five", ids) == (S3, S5, null)
                                                         && JumpBridgeService.ParseName("Ns-Three <=> Ns-Five", ids) == (S3, S5, null));
        Check("name: an unknown far end is no bridge", JumpBridgeService.ParseName("Ns-Three » Nowhere", ids) is null);
        Check("name: an unknown near end is still read", JumpBridgeService.ParseName("Elsewhere » Ns-Five", ids) == (0, S5, null));
        Check("name: no arrow", JumpBridgeService.ParseName("Just a keep", ids) is null && JumpBridgeService.ParseName(null!, ids) is null);

        // Two gates of one bridge in the corporation's list — one named there, one only in the name
        // cache — and a third gate whose name leads nowhere.
        await _w.WithAsync(db =>
        {
            CorpStructure Gate(long id, int system, string name) => new()
            {
                CorporationId = Corp, StructureId = id, TypeId = TAnsiblex, SystemId = system, Name = name, State = "shield_vulnerable",
                FuelExpires = DateTimeOffset.UtcNow.AddDays(id == 1_099_100_000_010 ? 9 : 4),
            };
            db.EsiCorpStructures.AddRange(
                Gate(1_099_100_000_010, S3, "Ns-Three » Ns-Five - Made-up Bridge"),
                Gate(1_099_100_000_011, S5, ""),
                Gate(1_099_100_000_012, S4, "Gate under construction"));
            db.EsiStructureNames.Add(new StructureName { StructureId = 1_099_100_000_011, SolarSystemId = S5, TypeId = TAnsiblex, Name = "Ns-Five » Ns-Three - Made-up Bridge", NearestCelestial = "", PulledAt = DateTimeOffset.UtcNow });
        });

        var svc = Bridges(withSov: true);
        var changed = 0;
        svc.Changed += () => changed++;
        var list = await svc.GetAsync();
        var bridge = list.Bridges.SingleOrDefault();
        Check("list: the two gates make one bridge, both ends", bridge is { SystemA: S3, SystemB: S5, FromEsi: true, BothEnds: true, IsManual: false } && bridge.Gates.Count == 2,
            $"{list.Bridges.Count}");
        Check("list: names from the list, and from the cache", bridge?.Gates[0].Label == "Made-up Bridge" && bridge.Gates[1].Name.StartsWith("Ns-Five", StringComparison.Ordinal));
        Check("list: the first to run dry", bridge?.FuelExpires < DateTimeOffset.UtcNow.AddDays(5));
        Check("list: a gate whose name is no bridge is kept apart", list.Unread.Select(g => g.StructureId).SequenceEqual([1_099_100_000_012]) && list.Unread[0].OwnerName == "Made-up Holdings");

        // Zones: from the holder's capital (Ns-Six) to the jump's END.
        var toFive  = bridge?.Directions?.FirstOrDefault(d => d.FromSystemId == S3);
        var toThree = bridge?.Directions?.FirstOrDefault(d => d.FromSystemId == S5);
        Check("zones: towards Ns-Five, 17 ly from the capital", toFive is { AllianceId: Alliance1, AllianceName: "Made-up Alliance", CapitalName: "Ns-Six", Zone: 4, Multiplier: 9 } && Near(toFive.DistanceLy ?? 0, 17),
            $"{toFive}");
        Check("zones: towards Ns-Three, 24 ly", toThree is { Zone: 5, Multiplier: 15 });

        var zones = await svc.GetZonesAsync();
        Check("zones: every claimed system", zones.Count == 4 && zones[S3].Zone == 5 && zones[S6] is { Zone: 1, DistanceLy: 0 });
        Check("zones: no capital, no zone; an alliance not yet named, by its id",
            zones[S4] is { Zone: 0, DistanceLy: null, CapitalName: "" } && zones[S4].AllianceName == string.Format(MapText.BridgeAllianceId, Alliance2), $"{zones[S4]}");
        Check("zones: an NPC holder is no alliance", !zones.ContainsKey(S11));
        Check("zones: no sovereignty, none", (await Bridges(withSov: false).GetZonesAsync()).Count == 0);
        Check("zones: sovereignty that cannot be read, none", (await Bridges(withSov: true, failing: true).GetZonesAsync()).Count == 0);
        Check("list: sovereignty that cannot be read leaves the directions unknown", (await Bridges(withSov: true, failing: true).GetAsync()).Bridges.Single().Directions is null);

        // By hand.
        Check("add: a new pair", await svc.AddAsync(S9, S2, "  hand-made  "));
        Check("add: again, the other way round", !await svc.AddAsync(S2, S9));
        Check("add: one ESI already knows", !await svc.AddAsync(S5, S3));
        Check("add: a system to itself, or nothing", !await svc.AddAsync(S2, S2) && !await svc.AddAsync(0, S2));
        var manual = (await svc.GetAsync()).Bridges.Single(b => b.IsManual);
        Check("add: kept, lower id first, the note trimmed", manual is { SystemA: S2, SystemB: S9, Note: "hand-made", FromEsi: false, BothEnds: false } && changed == 1);

        var result = await svc.ImportAsync("Ls-Two » Ns-Four - Imported one\r\nns-six <-> NS-FIVE\nHs-One, Hs-Eight\nnonsense line\nLs-Two -> Ns-Four\n\nHs-One Hs-One\nNs-Three » Ns-Five");
        Check("import: the game's form, a bare pair, words with a comma",
            result is { Added: 3, AlreadyThere: 2 } && result.NotRead.SequenceEqual(["nonsense line", "Hs-One Hs-One"]),
            $"{result.Added} {result.AlreadyThere} [{string.Join("|", result.NotRead)}]");
        var after = (await svc.GetAsync()).Bridges.Where(b => b.IsManual).ToList();
        Check("import: the label kept as the note", after.Any(b => b.SystemA == S2 && b.SystemB == S4 && b.Note == "Imported one") && after.Count == 4 && changed == 2);
        Check("import: nothing new, nothing written", (await svc.ImportAsync("Ls-Two » Ns-Four")).Added == 0 && changed == 2);
        foreach (var b in after.Where(b => b.SystemA != S2 || b.SystemB != S9)) await svc.RemoveAsync(b.ManualId!.Value);
        Check("remove", (await svc.GetAsync()).Bridges.Count(b => b.IsManual) == 1 && changed == 5);
    }

    // ── Gate routes ────────────────────────────────────────────────────────────

    private static async Task RoutesAsync()
    {
        var graph = _w.Get<SystemGraph>();
        var router = new RoutePlannerService(_w.Db, graph, Bridges(withSov: true));
        RouteRequest R(int from, int to, RoutePreference p = RoutePreference.Shortest, int[]? avoid = null, bool bridges = false, long? alliance = null) =>
            new(from, to, p, avoid ?? [], bridges, alliance);

        Check("high sec from 0.45", RoutePlannerService.IsHighSec(0.45) && !RoutePlannerService.IsHighSec(0.44));
        var shortest = await router.PlanAsync(R(S1, S3));
        Check("shortest: through low sec", Path(shortest.Steps.Select(s => s.SystemId)) == "Hs-One,Ls-Two,Ns-Three" && shortest.Jumps == 2 && shortest.Steps[0].Hop == RouteHop.Start);
        var safer = await router.PlanAsync(R(S1, S3, RoutePreference.Safer));
        Check("safer: the long way round in high sec", Path(safer.Steps.Select(s => s.SystemId)) == "Hs-One,Hs-Eight,Hs-Nine,Ns-Three", Path(safer.Steps.Select(s => s.SystemId)));
        var less = await router.PlanAsync(R(S1, S9, RoutePreference.LessSecure));
        Check("less secure: out of high sec where it can", Path(less.Steps.Select(s => s.SystemId)) == "Hs-One,Ls-Two,Ns-Three,Hs-Nine", Path(less.Steps.Select(s => s.SystemId)));
        var avoid = await router.PlanAsync(R(S1, S3, avoid: [S2]));
        Check("avoid: round a system", Path(avoid.Steps.Select(s => s.SystemId)) == "Hs-One,Hs-Eight,Hs-Nine,Ns-Three");
        Check("avoid: but not the destination", (await router.PlanAsync(R(S1, S2, avoid: [S2]))).Jumps == 1);
        Check("no route: a region with no gates in", (await router.PlanAsync(R(S1, S11))).NoRoute);
        Check("no route: an unknown system", (await router.PlanAsync(R(S1, 1))).NoRoute && (await router.PlanAsync(R(1, S1))).NoRoute);
        Check("a route to where you are", (await router.PlanAsync(R(S1, S1))) is { NoRoute: false, Jumps: 0 });

        // Bridges: Ns-Three to Ns-Five by the bridge, for the alliance holding Ns-Three only.
        var bridged = await router.PlanAsync(R(S2, S5, bridges: true, alliance: Alliance1));
        Check("bridge: taken by the alliance holding the start", Path(bridged.Steps.Select(s => s.SystemId)) == "Ls-Two,Ns-Three,Ns-Five" && bridged.BridgeJumps == 1,
            Path(bridged.Steps.Select(s => s.SystemId)));
        var hop = bridged.Steps.Last();
        Check("bridge: the gate, its zone and its cost", hop is { Hop: RouteHop.Bridge, Bridge: { StructureId: 1_099_100_000_010, Zone: 4, Multiplier: 9, AccessKnown: true } }, $"{hop.Bridge}");
        Check("bridge: waypoints at the gate, then the destination", RoutePlannerService.Waypoints(bridged).SequenceEqual([1_099_100_000_010L, S5]));
        Check("bridge: not for another alliance", (await router.PlanAsync(R(S2, S5, bridges: true, alliance: Alliance2))).BridgeJumps == 0);
        Check("bridge: not for no alliance", (await router.PlanAsync(R(S2, S5, bridges: true))).BridgeJumps == 0);
        Check("bridge: not when bridges are off", (await router.PlanAsync(R(S2, S5, alliance: Alliance1))).BridgeJumps == 0);
        Check("bridge: unclaimed space at the start is nobody's to use", (await router.PlanAsync(R(S2, S9, bridges: true, alliance: Alliance1))).BridgeJumps == 0);

        // With sovereignty unknown, anyone in an alliance may try; a tie goes to the gates.
        var unknown = new RoutePlannerService(_w.Db, graph, Bridges(withSov: false));
        var tried = await unknown.PlanAsync(R(S2, S9, bridges: true, alliance: Alliance2));
        Check("bridge, access unknown: taken, and said so", tried.Steps.Count == 2 && tried.Steps[1] is { Hop: RouteHop.Bridge, Bridge: { AccessKnown: false, StructureId: null } });
        Check("bridge, access unknown: the waypoint is the system it leaves from", RoutePlannerService.Waypoints(tried).SequenceEqual([(long)S2, S9]));
        var tie = await unknown.PlanAsync(R(S1, S9, bridges: true, alliance: Alliance2));
        Check("bridge: a tie goes to the gates", tie.BridgeJumps == 0 && tie.Jumps == 2, Path(tie.Steps.Select(s => s.SystemId)));
        Check("bridge: a usable rule", RoutePlannerService.BridgeUsable(null, 5) && !RoutePlannerService.BridgeUsable(null, null)
                                       && !RoutePlannerService.BridgeUsable(new BridgeDirection(1, 2, 0, "", 0, "", null, 0), 0));

        Check("waypoints: none for an empty plan", RoutePlannerService.Waypoints(new RoutePlan([], true)).Count == 0);
        Check("autopilot: no ESI, said so", await router.SendToAutopilotAsync(PilotA, bridged) is { Detail: "ESI is not available." });
    }

    // ── The universe map ───────────────────────────────────────────────────────

    private static async Task UniverseAsync()
    {
        var map = new UniverseMapService(_w.Db);

        var regions = await map.SearchPlacesAsync("reg");
        Check("search: regions of known space, shortest first", regions.Select(p => p.Name).SequenceEqual(["Reg-Beta", "Reg-Alpha", "Reg-Gamma", "Reg-Hidden"]),
            string.Join(", ", regions.Select(p => p.Name)));
        Check("search: a region match goes to the region", regions[0] is { IsRegion: true, SystemId: 0, Detail: var d } && d == MapText.GoToRegion);
        var sys = await map.SearchPlacesAsync("NS-F");
        Check("search: systems, any case, with security and region", sys.Select(p => p.Name).SequenceEqual(["Ns-Five", "Ns-Four"]) && sys[0].IsSystem && sys[0].Detail.Contains("Reg-Beta", StringComparison.Ordinal),
            string.Join(", ", sys.Select(p => $"{p.Name} {p.Detail}")));
        var cons = await map.SearchPlacesAsync("con-", shownNames: true, constellations: true);
        Check("search: constellations, when asked, not in wormhole space", cons.Count == 4 && cons.All(c => c.IsConstellation) && cons.All(c => c.Name != "Con-Deep"),
            string.Join(", ", cons.Select(c => c.Name)));
        Check("search: too short", (await map.SearchPlacesAsync("r")).Count == 0);
        Check("search: a limit", (await map.SearchPlacesAsync("s-", limit: 2)).Count == 2);

        var all = await map.GetRegionsAsync();
        Check("regions: every one, by name, with its systems",
            all.Select(r => r.Name).SequenceEqual(["Reg-Alpha", "Reg-Beta", "Reg-Deep", "Reg-Gamma", "Reg-Hidden"]) && all[0].SystemCount == 5 && !all[2].IsKnownSpace && all[0].IsKnownSpace,
            string.Join(", ", all.Select(r => $"{r.Name} {r.SystemCount}")));

        var universe = await map.GetUniverseGraphAsync();
        Check("universe: known-space regions, top-down", universe.Nodes.Count == 4 && universe.Nodes.Single(n => n.Id == RegB).X == 10 * Ly);
        Check("universe: the one border", universe.Edges.Count == 1 && universe.Edges[0] == new MapEdge(RegA, RegB), string.Join(", ", universe.Edges));
        Check("universe: a region's security is its systems' mean", Near(universe.Nodes.Single(n => n.Id == RegB).Security, -0.6));

        var whole = await map.GetContinuousGraphAsync();
        Check("continuous: regions and systems, wormholes left out",
            whole.IsContinuous && whole.Nodes.Count(n => n.Tier == 0) == 4 && whole.Nodes.Count(n => n.Tier == 1) == 10 && whole.Nodes.All(n => n.Id != SDeep),
            $"{whole.Nodes.Count(n => n.Tier == 0)} {whole.Nodes.Count(n => n.Tier == 1)}");
        Check("continuous: each gate once, lower id first, and the region border", whole.Edges.Count(e => e.Tier == 1) == Gates.Length && whole.Edges.All(e => e.FromId < e.ToId) && whole.Edges.Count(e => e.Tier == 0) == 1,
            string.Join(", ", whole.Edges.Select(e => $"{e.FromId}-{e.ToId}/{e.Tier}")));
        Check("continuous: names its constellation", whole.Nodes.First(n => n.Id == S1) is { ConstellationName: "Con-Alpha", RegionName: "Reg-Alpha", Label: "Hs-One" });

        // Badges: the station's services, the hulls in the user's structure list, and fitted modules.
        await _w.WithAsync(db =>
        {
            db.EsiAssets.Add(new CharacterAsset { ItemId = 70_991_001, OwnerId = Corp, OwnerType = "corporation", TypeId = TReprocessing, LocationId = Astrahus, LocationType = "item", LocationFlag = "ServiceSlot0", Quantity = 1, IsSingleton = true });
            db.StructureFittings.Add(new StructureFitting { StructureId = KeepstarAt4, Band = "Service", SlotIndex = 0, TypeId = TManufacturing });
            db.StructureFittings.Add(new StructureFitting { StructureId = KeepstarAt4, Band = "Service", SlotIndex = 1, TypeId = TCloning });
        });
        var badges = await map.GetSystemBadgesAsync();
        Check("badges: an NPC station takes capitals, with its factory and market",
            badges[S2] == new MapBadges(DockClass.Capital, SystemServices.Manufacturing | SystemServices.Market), $"{badges.GetValueOrDefault(S2)}");
        Check("badges: a Keepstar takes supers; its modules entered by hand",
            badges[S4] == new MapBadges(DockClass.Super, SystemServices.Manufacturing | SystemServices.Cloning), $"{badges.GetValueOrDefault(S4)}");
        Check("badges: a Sotiyo takes capitals", badges[S6].Dock == DockClass.Capital);
        Check("badges: an Astrahus, with a module the game reports", badges[S3] == new MapBadges(DockClass.Subcap, SystemServices.Reprocessing) && badges[S3].Any, $"{badges.GetValueOrDefault(S3)}");
        Check("badges: none where there is nothing", !badges.ContainsKey(S1) && !badges.ContainsKey(S5));

        Check("overlay: stations", (await map.GetStationCountsAsync(false)).SequenceEqual([new KeyValuePair<int, int>(S2, 1)])
                                   && (await map.GetStationCountsAsync(true)).SequenceEqual([new KeyValuePair<int, int>(RegA, 1)]));
        var structures = await map.GetPlayerStructureCountsAsync(false);
        Check("overlay: player structures", structures[S3] == 1 && structures[S4] == 1 && (await map.GetPlayerStructureCountsAsync(true))[RegB] >= 2);
        Check("overlay: planets", (await map.GetCelestialCountsAsync(7, false)).OrderBy(k => k.Key).SequenceEqual([new(S3, 1), new KeyValuePair<int, int>(S4, 1)])
                                  && (await map.GetCelestialCountsAsync(7, true)).Count == 2);
        var avg = await map.GetRegionAveragesAsync(new Dictionary<int, double> { [S1] = 1, [S2] = 3, [S4] = 5 });
        Check("overlay: a region's average", Near(avg[RegA], 2) && Near(avg[RegB], 5) && (await map.GetRegionAveragesAsync(new Dictionary<int, double>())).Count == 0);
        var sums = await map.GetRegionSumsAsync(new Dictionary<int, int> { [S1] = 1, [S2] = 3, [S4] = 5 });
        Check("overlay: a region's sum", sums[RegA] == 4 && sums[RegB] == 5 && (await map.GetRegionSumsAsync(new Dictionary<int, int>())).Count == 0);

        var now = DateTimeOffset.UtcNow;
        await _w.WithAsync(db => db.KillMailDetails.AddRange(
            new KillMailDetail { KillMailId = 990_001, KillMailHash = "a", KillMailTime = now.AddHours(-2), SolarSystemId = S3, VictimShipTypeId = TJumpFreighter },
            new KillMailDetail { KillMailId = 990_002, KillMailHash = "b", KillMailTime = now.AddHours(-1), SolarSystemId = S3, VictimShipTypeId = 670 },
            new KillMailDetail { KillMailId = 990_003, KillMailHash = "c", KillMailTime = now.AddDays(-3), SolarSystemId = S4, VictimShipTypeId = 999_999 },
            new KillMailDetail { KillMailId = 990_004, KillMailHash = "d", KillMailTime = now.AddDays(-10), SolarSystemId = S5, VictimShipTypeId = TJumpFreighter }));
        await _w.WithAsync(db => db.SdeTypes.Add(new SdeType { TypeId = 670, GroupId = 29, Name = "Test Capsule", Published = true }));
        var kills = await map.GetKillCountsAsync(7, false);
        Check("kills: the last week, by system", kills.Count == 2 && kills[S3] == 2 && kills[S4] == 1, string.Join(", ", kills));
        Check("kills: by region", (await map.GetKillCountsAsync(7, true)) is var kr && kr[RegA] == 2 && kr[RegB] == 1);
        Check("kills: pods only", (await map.GetKillCountsAsync(7, false, UniverseMapService.KillKind.Pods)).SequenceEqual([new KeyValuePair<int, int>(S3, 1)]));
        var ships = await map.GetKillCountsAsync(7, false, UniverseMapService.KillKind.Ships);
        Check("kills: ships, a hull the game data does not know among them", ships[S3] == 1 && ships[S4] == 1, string.Join(", ", ships));
        Check("kills: the last day", (await map.GetKillCountsAsync(1, false)).Keys.SequenceEqual([S3]));
    }
}
