using EveConsole.Api;
using EveConsole.Data;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>What a route favours: the fewest jumps, high security, or low and null security.</summary>
public enum RoutePreference { Shortest, Safer, LessSecure }

/// <summary>How a step of a route was reached.</summary>
public enum RouteHop { Start, Gate, Bridge, Wormhole }

/// <summary>
/// The jump bridge a step was reached by: the Ansiblex in the system before it (null for a bridge
/// added by hand, which has no structure to name), its zone and capacitor multiplier for the
/// jump, and whether who may use it is known at all.
/// </summary>
public sealed record RouteBridge(long? StructureId, string GateName, int Zone, int Multiplier, bool AccessKnown);

/// <summary>The Thera or Turnur wormhole a step was reached by, as EVE-Scout lists it: the
/// signature to warp to in the system before, the one it lands on, and when it closes.</summary>
public sealed record RouteWormhole(string Signature, string LandsOn, string Type, string MaxShipSize, DateTimeOffset? ExpiresAt);

/// <summary>One system on a route, and how it was reached.</summary>
/// <param name="IsStop">Asked for, not just on the way: the first and the last are stops too.</param>
/// <param name="IsAvoided">On the avoid list, by itself or by its constellation or region.</param>
public sealed record RouteStep(
    int SystemId, string Name, int RegionId, string Region, double Security, RouteHop Hop,
    RouteBridge? Bridge = null, RouteWormhole? Wormhole = null, bool IsStop = false, bool IsAvoided = false);

/// <summary>What to plan: from and to, the preference, where to keep out of (<see cref="AvoidRules"/>), whether jump
/// bridges may be used and by which alliance (null: none), and whether Thera and Turnur's
/// wormholes may, for a ship of which size (EVE-Scout's words: small … capital).</summary>
public sealed record RouteRequest(
    int FromSystemId, int ToSystemId, RoutePreference Preference,
    IReadOnlyCollection<int> Avoid, bool UseBridges, long? AllianceId,
    bool UseWormholes = false, string ShipSize = "large");

/// <summary>A planned route, start first; empty with <see cref="NoRoute"/> set when there is none.</summary>
/// <param name="NoRoute">One of the legs has no way through: <see cref="Blocked"/> says which, and there are no steps.</param>
public sealed record RoutePlan(IReadOnlyList<RouteStep> Steps, bool NoRoute)
{
    /// <summary>The jumps from each stop to the next, in order.</summary>
    public IReadOnlyList<int> LegJumps { get; init; } = [];
    public (int From, int To)? Blocked { get; init; }

    public int Jumps       => Math.Max(0, Steps.Count - 1);
    public int BridgeJumps => Steps.Count(s => s.Hop == RouteHop.Bridge);
    /// <summary>Systems on the avoid list it goes through without having been asked to: the way in or out of a stop inside an
    /// avoided constellation or region.</summary>
    public int AvoidedOnTheWay => Steps.Count(s => s is { IsAvoided: true, IsStop: false });

    public bool SameWayAs(RoutePlan other) => Steps.Select(s => (s.SystemId, s.Hop)).SequenceEqual(other.Steps.Select(s => (s.SystemId, s.Hop)));
}

/// <summary>
/// Plans a route through stargates and the jump bridges the map knows, as the game's own
/// autopilot cannot: it knows no Ansiblex. The gate graph is the SDE's; the bridges are
/// <see cref="JumpBridgeService"/>'s, ESI-read and hand-added alike.
///
/// <para>⚠️ A bridge may be jumped only by the alliance holding sovereignty in the system the jump
/// starts from (rules since 2026-09-22), so each way across is judged on its own against the
/// pilot's alliance. A way whose holder is not known — sovereignty not yet read — is allowed and
/// marked, rather than silently dropped. Capitals cannot use bridges at all bar Rorquals and
/// freighters; this plans for ships that take gates.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "The SemaphoreSlim never hands out its wait handle, so it holds nothing to release; one is made for the app and kept for its life.")]
public sealed class RoutePlannerService(
    IDbContextFactory<AppDbContext> dbFactory,
    SystemGraph                     graph,
    JumpBridgeService?              bridges  = null,
    Autopilot?                      autopilot = null,
    EveScoutService?                eveScout = null)
{
    /// <summary>What a jump into a system the preference shuns costs, against 1 for any jump —
    /// enough that a route keeps to the preferred space whenever it can, as the game's own
    /// "safer" and "less secure" settings do.</summary>
    private const double Shunned = 1000;

    /// <summary>What a jump into an avoided constellation or region costs, where a stop inside it leaves no other way: enough that as
    /// few of its systems as possible are gone through.</summary>
    private const double Unwanted = 1_000_000;

    /// <summary>Stands for no way at all, when an order of stops is weighed.</summary>
    private const double NoWay = 1_000_000_000_000;

    /// <summary>How many stops one route may have.</summary>
    public const int MaxStops = 50;

    /// <summary>High security as the game shows it: 0.5 and above, after rounding.</summary>
    public static bool IsHighSec(double security) => security >= 0.45;

    private sealed record SystemInfo(string Name, int ConstellationId, int RegionId, string Region, double Security);
    private Dictionary<int, SystemInfo>? _systems;
    private readonly SemaphoreSlim _load = new(1, 1);

    private async Task<Dictionary<int, SystemInfo>> SystemsAsync(CancellationToken ct)
    {
        if (_systems is { } ready) return ready;
        await _load.WaitAsync(ct);
        try
        {
            if (_systems is { } again) return again;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var regions = await db.SdeRegions.AsNoTracking().ToDictionaryAsync(r => r.RegionId, r => r.Name, ct);
            _systems = (await db.SdeSolarSystems.AsNoTracking()
                    .Select(s => new { s.SolarSystemId, s.Name, s.ConstellationId, s.RegionId, s.Security }).ToListAsync(ct))
                .ToDictionary(s => s.SolarSystemId,
                              s => new SystemInfo(s.Name, s.ConstellationId, s.RegionId, regions.GetValueOrDefault(s.RegionId, ""), s.Security));
            return _systems;
        }
        finally { _load.Release(); }
    }

    /// <summary>A way out of a system that is not a stargate: a bridge, or a wormhole.</summary>
    private sealed record Link(int To, RouteBridge? Bridge, RouteWormhole? Wormhole);

    /// <summary>
    /// Whether a pilot of <paramref name="allianceId"/> may jump a bridge the way
    /// <paramref name="way"/> describes. A known holder: only that alliance (and nobody where nobody
    /// holds the system). A holder not yet known: allowed for a pilot in an alliance, since the
    /// route says so; a pilot in none could not use any bridge. The one rule for every planner and
    /// every travel distance.
    /// </summary>
    public static bool BridgeUsable(BridgeDirection? way, long? allianceId) =>
        way is not null ? way.AllianceId != 0 && way.AllianceId == allianceId
                        : allianceId is not null;

    /// <summary>The ways across every known bridge and open Thera/Turnur hole, from each system,
    /// as the request may use them.</summary>
    private async Task<Dictionary<int, List<Link>>> OtherLinksAsync(RouteRequest req, CancellationToken ct)
    {
        var links = new Dictionary<int, List<Link>>();
        void Add(int from, Link link)
        {
            if (!links.TryGetValue(from, out var list)) links[from] = list = [];
            list.Add(link);
        }

        // A wormhole goes both ways, and takes the ship sizes its mass allows.
        if (req.UseWormholes && eveScout is not null)
            foreach (var c in await eveScout.GetOpenAsync(ct))
            {
                if (!EveScoutService.Fits(c.MaxShipSize, req.ShipSize)) continue;
                Add(c.HubSystemId,   new Link(c.OtherSystemId, null, new RouteWormhole(c.HubSignature,   c.OtherSignature, c.WormholeType, c.MaxShipSize, c.ExpiresAt)));
                Add(c.OtherSystemId, new Link(c.HubSystemId,   null, new RouteWormhole(c.OtherSignature, c.HubSignature,   c.WormholeType, c.MaxShipSize, c.ExpiresAt)));
            }

        if (!req.UseBridges || bridges is null) return links;

        foreach (var b in (await bridges.GetAsync(ct)).Bridges)
            foreach (var (from, to) in new[] { (b.SystemA, b.SystemB), (b.SystemB, b.SystemA) })
            {
                var way  = b.Directions?.FirstOrDefault(d => d.FromSystemId == from);
                var gate = b.Gates.FirstOrDefault(g => g.SystemId == from);

                if (!BridgeUsable(way, req.AllianceId)) continue;

                Add(from, new Link(to, new RouteBridge(gate?.StructureId, gate?.Name ?? "", way?.Zone ?? 0, way?.Multiplier ?? 0, way is not null), null));
            }
        return links;
    }

    /// <summary>Lets the avoid list say which systems its constellations and regions hold.</summary>
    public Task ReadAvoidedAreasAsync(CancellationToken ct = default) => RouteAvoidList.ReadPlacesAsync(dbFactory, ct);

    /// <summary>All that a search needs to know, read once for a route however many stops it has.</summary>
    private sealed record Network(Dictionary<int, SystemInfo> Systems, IReadOnlyDictionary<int, int[]> Gates, Dictionary<int, List<Link>> Links,
                                  RoutePreference Preference, AvoidRules Avoid)
    {
        /// <summary>The avoided constellation or region a system is in; 0 for none.</summary>
        public int AreaOf(int id) => Systems.TryGetValue(id, out var s) ? Avoid.AreaOf(id, s.ConstellationId, s.RegionId) : 0;

        public double CostInto(int id)
        {
            if (!Systems.TryGetValue(id, out var s)) return 1;
            return Preference switch
            {
                RoutePreference.Safer      => IsHighSec(s.Security) ? 1 : 1 + Shunned,
                RoutePreference.LessSecure => IsHighSec(s.Security) ? 1 + Shunned : 1,
                _                          => 1,
            };
        }
    }

    private async Task<Network> NetworkAsync(RouteRequest how, CancellationToken ct) =>
        new(await SystemsAsync(ct), await graph.AdjacencyAsync(ct), await OtherLinksAsync(how, ct), how.Preference, new AvoidRules(how.Avoid));

    /// <summary>
    /// The cheapest way from one system to every other, or as far as <paramref name="to"/>. An avoided system can be arrived in and not
    /// gone through, so a stop on the list is still reached; one in <paramref name="openAreas"/> can be gone through, at a price.
    /// </summary>
    private static (Dictionary<int, (double Cost, int Bridges)> Reached, Dictionary<int, (int From, Link? Via)> Came) Search(
        Network net, int start, int? to, HashSet<int> openAreas)
    {
        // Dijkstra. Ties go to fewer bridge and wormhole jumps: a gate is the safer bet than a
        // bridge whose access list nobody has seen, or a hole that may have closed.
        var dist = new Dictionary<int, (double Cost, int Bridges)> { [start] = (0, 0) };
        var prev = new Dictionary<int, (int From, Link? Via)>();
        var queue = new PriorityQueue<int, (double, int)>();
        queue.Enqueue(start, (0, 0));

        while (queue.TryDequeue(out var at, out var key))
        {
            if (dist.TryGetValue(at, out var best) && (key.Item1 > best.Cost || (key.Item1 == best.Cost && key.Item2 > best.Bridges))) continue; // NOSONAR - jump costs are whole numbers, so their sums are exact
            if (at == to) break;
            if (at != start && (net.Avoid.IsAlone(at) || (net.AreaOf(at) is var area and not 0 && !openAreas.Contains(area)))) continue;

            IEnumerable<(int To, Link? Via)> next =
                (net.Gates.TryGetValue(at, out var gates) ? gates.Select(g => (g, (Link?)null)) : [])
                .Concat(net.Links.TryGetValue(at, out var ol) ? ol.Select(x => (x.To, (Link?)x)) : []);

            foreach (var (into, via) in next)
            {
                var cost    = key.Item1 + net.CostInto(into) + (openAreas.Count > 0 && openAreas.Contains(net.AreaOf(into)) ? Unwanted : 0);
                var bridgeN = key.Item2 + (via is null ? 0 : 1);
                if (dist.TryGetValue(into, out var known) && (known.Cost < cost || (known.Cost == cost && known.Bridges <= bridgeN))) continue; // NOSONAR - jump costs are whole numbers, so their sums are exact
                dist[into] = (cost, bridgeN);
                prev[into] = (at, via);
                queue.Enqueue(into, (cost, bridgeN));
            }
        }
        return (dist, prev);
    }

    /// <summary>The avoided areas a leg starts or ends in: it has to get out of one and into the other.</summary>
    private static HashSet<int> OpenAreas(Network net, int from, int to) => [.. new[] { net.AreaOf(from), net.AreaOf(to) }.Where(a => a != 0)];

    public Task<RoutePlan> PlanAsync(RouteRequest req, CancellationToken ct = default) =>
        PlanTripAsync([req.FromSystemId, req.ToSystemId], req, ct);

    /// <summary>A route through every stop in the order given, planned leg by leg. A round trip ends with the stop it began with.</summary>
    /// <param name="how">How to go; its own two ends aren't used.</param>
    public async Task<RoutePlan> PlanTripAsync(IReadOnlyList<int> stops, RouteRequest how, CancellationToken ct = default)
    {
        var net  = await NetworkAsync(how, ct);
        var legs = new List<int>();
        var path = new List<RouteStep>();
        RouteStep Step(int id, RouteHop hop, Link? via, bool stop)
        {
            var s = net.Systems[id];
            return new RouteStep(id, s.Name, s.RegionId, s.Region, s.Security, hop, via?.Bridge, via?.Wormhole, stop, net.Avoid.IsAlone(id) || net.AreaOf(id) != 0);
        }

        for (var i = 1; i < stops.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (from, to) = (stops[i - 1], stops[i]);
            if (!net.Systems.ContainsKey(from) || !net.Systems.ContainsKey(to)) return new RoutePlan([], true) { Blocked = (from, to) };
            if (path.Count == 0) path.Add(Step(from, RouteHop.Start, null, true));

            var (reached, came) = Search(net, from, to, OpenAreas(net, from, to));
            if (!reached.ContainsKey(to)) return new RoutePlan([], true) { Blocked = (from, to) };

            var leg = new List<RouteStep>();
            for (var at = to; at != from; at = came[at].From)
            {
                var via = came[at].Via;
                leg.Add(Step(at, via is null ? RouteHop.Gate : via.Bridge is not null ? RouteHop.Bridge : RouteHop.Wormhole, via, at == to));
            }
            leg.Reverse();
            path.AddRange(leg);
            legs.Add(leg.Count);
        }
        return new RoutePlan(path, false) { LegJumps = legs };
    }

    /// <summary>The order to visit the stops in for the least travel under the chosen preference, as places in the list given, and
    /// whether that is known to be the best there is. The first stays first.</summary>
    public async Task<(int[] Order, bool IsBest)> BestOrderAsync(IReadOnlyList<int> stops, RouteRequest how, bool lastStays, CancellationToken ct = default)
    {
        var net  = await NetworkAsync(how, ct);
        var cost = new double[stops.Count, stops.Count];
        for (var i = 0; i < stops.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            // One search answers for every stop, but for those that open an avoided area of their own.
            foreach (var group in Enumerable.Range(0, stops.Count).GroupBy(j => net.AreaOf(stops[j])))
            {
                var (reached, _) = Search(net, stops[i], null, OpenAreas(net, stops[i], stops[group.First()]));
                foreach (var j in group) cost[i, j] = reached.TryGetValue(stops[j], out var r) ? r.Cost : NoWay;
            }
        }
        return StopOrder.Find(cost, lastStays);
    }

    // ── The autopilot ────────────────────────────────────────────────────────

    /// <summary>
    /// What the game is told to fly, in order: each stop, and each Ansiblex on the way to it.
    /// The game knows no bridges or wormholes, so a waypoint on each bridge is what brings the
    /// autopilot to it; the jump itself is the pilot's. Between them the game picks the gates by
    /// its own route settings. A bridge added by hand names no structure, and a wormhole is a
    /// signature: the system it is in stands in.
    /// </summary>
    public static List<long> Waypoints(RoutePlan plan)
    {
        var ids = new List<long>();
        for (var i = 1; i < plan.Steps.Count; i++)
        {
            if (plan.Steps[i].Hop is RouteHop.Bridge or RouteHop.Wormhole) Next(plan.Steps[i].Bridge?.StructureId ?? plan.Steps[i - 1].SystemId);
            if (plan.Steps[i].IsStop || i == plan.Steps.Count - 1) Next(plan.Steps[i].SystemId);
        }
        // Already there: still what was asked for.
        if (plan.Steps.Count == 1) ids.Add(plan.Steps[0].SystemId);
        return ids;

        void Next(long at) { if (ids.Count == 0 || ids[^1] != at) ids.Add(at); }
    }

    /// <summary>
    /// Sets the route in the game for one character: the first waypoint replaces whatever was
    /// there, the rest follow it. Null when it went through; otherwise why not.
    /// The character must be logged in for the game to take it.
    /// </summary>
    public async Task<AutopilotProblem?> SendToAutopilotAsync(long characterId, RoutePlan plan, CancellationToken ct = default) =>
        autopilot is null
            ? new AutopilotProblem(false, CommonText.EsiNotAvailable)
            : await autopilot.SendAsync(characterId, Waypoints(plan), addToRoute: false, [.. plan.Steps.Select(s => s.SystemId)], ct);
}
