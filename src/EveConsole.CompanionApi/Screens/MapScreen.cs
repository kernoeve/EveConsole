using System.Globalization;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Intel;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Companion;

/// <summary>
/// The Universe Map without the map: where the characters are, what there is to know of any system, and the way to it. A phone is no place
/// to drag New Eden about on, and what is looked up on the way is a system by its name.
/// </summary>
public sealed class MapScreen(SystemViewService systems, CharacterWhereabouts whereabouts, IntelSnapshotService intel, IntelDistanceService distances, SavedRouteStore saved,
                              RoutePlannerService planner, MapStatsService stats, IDbContextFactory<AppDbContext> dbFactory) : ICompanionScreen
{
    private const int MostStructures = 30, ChartDays = 30;

    public string Id   => "map";
    public string Name => ShellText.NavUniverseMap;
    public string Icon => "map";
    public string Heading => ShellText.NavGroupStructures;

    /// <summary>The page about a system, for every screen that names one.</summary>
    public static string Page(int system) => string.Create(CultureInfo.InvariantCulture, $"map/{system}");
    private static string Way(long character, int to) => string.Create(CultureInfo.InvariantCulture, $"map/way-{character}-{to}");

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page)
        {
            var parts = page.Split('-');
            long Number(int at) => at < parts.Length && long.TryParse(parts[at], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new GoneException();
            return parts[0] switch
            {
                "way"   => await WayAsync(Number(1), (int)Number(2), ask.Show, ct).ConfigureAwait(false),
                "route" => await SavedAsync(Number(1), ask.Show, ct).ConfigureAwait(false),
                _       => await SystemAsync((int)Number(0), ct).ConfigureAwait(false),
            };
        }
        if (ask.Find is { Length: > 1 } find)
            return Say.Listed(new(AppClock.UtcNow, [], Find: "pc", Empty: PhoneText.MapNoSystem), await SystemIndexReport.SearchAsync(dbFactory, find, ct).ConfigureAwait(false),
                s => new(s.Name, s.Region, Opens: Page(s.SystemId)));

        var own    = await PlacesAsync(ct).ConfigureAwait(false);
        var routes = await saved.ListAsync(ct).ConfigureAwait(false);
        var ids    = own.Select(c => c.SystemId!.Value).Concat(routes.SelectMany(r => r.Trip.Stops)).Distinct().ToList();
        var named  = (await SystemIndexReport.LookUpAsync(dbFactory, ids, ct).ConfigureAwait(false)).ToDictionary(s => s.SystemId);
        string Called(int id) => named.TryGetValue(id, out var s) ? s.Name : string.Format(MapText.SystemNumbered, id);
        return new(AppClock.UtcNow, Say.Filled(
        [
            new(PhoneText.MapCharacters, [.. own.Select(c => new ScreenRow(c.Name, Say.Lines(Called(c.SystemId!.Value), named.GetValueOrDefault(c.SystemId.Value)?.Region), c.Online ? PhoneText.MapOnline : null,
                Tone: c.Online ? "good" : "dim", Picture: Say.Portrait(c.Id), Opens: Page(c.SystemId.Value)))]),
            new(PhoneText.MapRoutes, [.. routes.Select(r => new ScreenRow(r.Name, string.Join(" → ", r.Trip.Stops.Select(Called)), IntelRows.Jumps(r.Jumps), Opens: string.Create(CultureInfo.InvariantCulture, $"map/route-{r.Id}")))]),
        ]), Find: "pc", Empty: PhoneText.MapHello);
    }

    /// <summary>The characters whose place is known, those logged in first. Where the chat log knows better than the last poll, that is where they are.</summary>
    private async Task<List<CharacterPlace>> PlacesAsync(CancellationToken ct)
    {
        var now = (await intel.FreshAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false)).Own.ToDictionary(o => o.CharacterId, o => o.SystemId);
        return [.. (await whereabouts.AllAsync(ct).ConfigureAwait(false))
            .Select(c => now.TryGetValue(c.Id, out var system) ? c with { SystemId = system, Online = true } : c).Where(c => c.SystemId is not null)
            .OrderByDescending(c => c.Online).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    // ── A system ─────────────────────────────────────────────────────────────

    private async Task<ScreenReply> SystemAsync(int id, CancellationToken ct)
    {
        var s          = await systems.GetHeaderAsync(id, ct).ConfigureAwait(false) ?? throw new GoneException();
        var gates      = await systems.GetGatesAsync(id, ct).ConfigureAwait(false);
        var structures = await systems.GetStructuresAsync(id, ct).ConfigureAwait(false);
        var sov        = await systems.GetSovStructuresAsync(id, ct).ConfigureAwait(false);
        var incursion  = await systems.GetIncursionAsync(s.ConstellationId, ct).ConfigureAwait(false);
        var days       = (await systems.GetHistoryAsync(id, ct).ConfigureAwait(false)).TakeLast(ChartDays).ToList();
        var holder     = s.AllianceName.Length > 0 ? s.AllianceName : s.CorporationName;
        static string Both(int hour, int day) => $"{hour:N0} / {day:N0}";

        List<ScreenSection?> sections =
        [
            new("",
            [
                new(PhoneText.MapSecurity, Value: SecurityLevel.Text(s.Security)),
                new(PhoneText.MapJumpsDay, Value: $"{s.Jumps24h:N0}"),
                new(PhoneText.MapKillsDay, Value: $"{s.ShipKills24h:N0}", Tone: s.ShipKills1h > 0 ? "bad" : null),
            ], "figures"),
            await IntelAsync(id, ct).ConfigureAwait(false),
            await AwayAsync(id, ct).ConfigureAwait(false),
            Say.Facts("", (MapText.Region, SdeNames.Region(s.RegionId, s.Region)), (MapText.Constellation, SdeNames.Constellation(s.ConstellationId, s.Constellation)),
                (MapText.Sovereignty, holder), ("ADM", s.Adm is { } adm ? $"{adm:N1}" : null), (MapText.LocalPirates, SdeNames.Faction(s.LocalPirateFactionId, s.LocalPirates))),
            Say.Facts(PhoneText.MapHourDay, (IntelText.ColJumps, Both(s.Jumps1h, s.Jumps24h)), (MapText.ShipKills, Both(s.ShipKills1h, s.ShipKills24h)),
                (MapText.PodKills, Both(s.PodKills1h, s.PodKills24h)), (MapText.NpcKills, Both(s.NpcKills1h, s.NpcKills24h))),
            incursion is null ? null : new(PhoneText.MapIncursion, [new(SdeNames.Faction(incursion.FactionId, incursion.FactionName), incursion.HasBoss ? MapText.NodeBossUp : null, $"{incursion.Influence * 100:N0}%", IncursionWords.State(incursion.State), Tone: "bad")]),
            days.Count > 1 ? new(IntelText.ColJumps, [], Chart: new([.. days.Select(d => new DateTimeOffset(d.Day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))], [new(IntelText.ColJumps, [.. days.Select(d => (double?)d.Jumps)])])) : null,
            new(PhoneText.MapGates, [.. gates.Select(g => new ScreenRow(SdeNames.SolarSystem(g.SystemId, g.Name), g.OutOfRegion ? SdeNames.Region(g.RegionId, g.RegionName) : null, SecurityLevel.Text(g.Security), Opens: Page(g.SystemId)))]),
            s.Industry.Count == 0 ? null : new(ShellText.NavSystemIndex, [.. s.Industry.Where(i => i.Index > 0).Select(i => new ScreenRow(SystemIndexReport.ActivityName(i.Activity), Value: SystemIndexReport.Pct(i.Index), Opens: SystemIndexScreen.Page(id)))]),
            new(PhoneText.MapSovStructures, [.. sov.Select(x => new ScreenRow(SdeNames.Type(x.TypeId, x.TypeName), Say.Lines(x.Owner, x.Window), x.Adm is { } level ? $"ADM {level:N1}" : null,
                Tone: x.State == SystemViewService.SovStructureState.Vulnerable ? "warn" : null, Picture: Say.Type(x.TypeId)))]),
            new(Say.Count(PhoneText.MapStructures, structures.Count), [.. structures.Take(MostStructures).Select(x => new ScreenRow(x.Name, Say.Lines(SdeNames.Type(x.TypeId, x.TypeName), x.Owner), Picture: x.TypeId > 0 ? Say.Type(x.TypeId) : null))]),
        ];
        return new(AppClock.UtcNow, Say.Filled(sections), Title: SdeNames.SolarSystem(id, s.Name), AskAgain: 60);
    }

    /// <summary>Who is in the system by what was reported, however far it is from anybody.</summary>
    private async Task<ScreenSection?> IntelAsync(int id, CancellationToken ct)
    {
        var snapshot = await intel.FreshAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        var now      = AppClock.UtcNow;
        var view     = IntelLens.Project(snapshot, new IntelViewer { SystemCap = int.MaxValue }, distances, now);
        return view.Systems.FirstOrDefault(s => s.SystemId == id) is { } here ? new(ShellText.NavIntel, [IntelRows.System(here, view, snapshot, now, false)]) : null;
    }

    /// <summary>How far each character is, nearest first, and the way from there.</summary>
    private async Task<ScreenSection> AwayAsync(int id, CancellationToken ct)
    {
        var rows = new List<(int Jumps, ScreenRow Row)>();
        foreach (var c in await PlacesAsync(ct).ConfigureAwait(false))
        {
            var hops = await distances.JumpsFromAsync(c.SystemId!.Value, IntelGraphMode.Travel, c.AllianceId, ct).ConfigureAwait(false);
            if (!hops.TryGetValue(id, out var hop)) continue;
            rows.Add((hop.Jumps, new(c.Name, hop.ViaWormhole ? MapText.RouteViaWormholeShort : null, hop.Jumps == 0 ? PhoneText.MapHere : IntelRows.Jumps(hop.Jumps), Tone: c.Online ? null : "dim",
                Picture: Say.Portrait(c.Id), Opens: hop.Jumps == 0 ? null : Way(c.Id, id))));
        }
        return new(PhoneText.MapDistance, [.. rows.OrderBy(r => r.Jumps).Select(r => r.Row)]);
    }

    // ── A way ────────────────────────────────────────────────────────────────

    private async Task<ScreenReply> WayAsync(long character, int to, string? show, CancellationToken ct)
    {
        var from = (await PlacesAsync(ct).ConfigureAwait(false)).Find(c => c.Id == character) ?? throw new GoneException();
        var trip = new RouteTrip([from.SystemId!.Value, to], false, RoutePreference.Shortest, true, true, "large");
        return await PlanAsync(from.Name, trip, from, show, ct).ConfigureAwait(false);
    }

    private async Task<ScreenReply> SavedAsync(long id, string? show, CancellationToken ct)
    {
        var route = (await saved.ListAsync(ct).ConfigureAwait(false)).Find(r => r.Id == id) ?? throw new GoneException();
        var first = (await PlacesAsync(ct).ConfigureAwait(false)).FirstOrDefault();
        return await PlanAsync(route.Name, route.Trip, first, show, ct).ConfigureAwait(false);
    }

    /// <param name="who">Whose alliance decides which jump bridges are open.</param>
    private async Task<ScreenReply> PlanAsync(string title, RouteTrip trip, CharacterPlace? who, string? show, CancellationToken ct)
    {
        var prefer = Enum.TryParse<RoutePreference>(show, out var asked) ? asked : trip.Preference;
        List<int> stops = trip.ReturnsToStart && trip.Stops.Count > 1 ? [.. trip.Stops, trip.Stops[0]] : [.. trip.Stops];
        if (stops.Count < 2) throw new GoneException();
        await RouteAvoidList.ReadPlacesAsync(dbFactory, ct).ConfigureAwait(false);
        var plan   = await planner.PlanTripAsync(stops, new RouteRequest(0, 0, prefer, RouteAvoidList.Entries, trip.UseBridges, who?.AllianceId, trip.UseWormholes, trip.ShipSize), ct).ConfigureAwait(false);
        var screen = new ScreenReply(AppClock.UtcNow, [], Title: title, Show: prefer.ToString(), Empty: MapText.RouteNotFound,
            Choices: [new(nameof(RoutePreference.Shortest), MapText.RouteShortest), new(nameof(RoutePreference.Safer), MapText.RouteSafer), new(nameof(RoutePreference.LessSecure), MapText.RouteLessSecure)]);
        if (plan.NoRoute || plan.Steps.Count == 0) return screen;

        var now   = AppClock.UtcNow;
        var marks = IntelMapView.Route(await intel.FreshAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false), plan.Steps.Select(s => s.SystemId), who?.Id, now);
        var kills = await stats.GetActivityAsync(MapStatsService.BucketOf(now.AddHours(-1)), ct).ConfigureAwait(false);
        ScreenRow Step(RouteStep s)
        {
            var mark = marks.GetValueOrDefault(s.SystemId);
            var lost = kills.TryGetValue(s.SystemId, out var k) ? k.ShipKills + k.PodKills : 0;
            return new(SdeNames.SolarSystem(s.SystemId, s.Name), Say.Lines(Say.Dots(s.Hop is RouteHop.Gate or RouteHop.Start ? null : RouteWords.Via(s), SdeNames.Region(s.RegionId, s.Region)),
                    Say.Dots(mark is { Hostiles: > 0 } ? string.Format(PhoneText.MapHostiles, mark.Hostiles) : null, mark is { Camp: true } ? MapText.IntelFlagCamp : null, lost > 0 ? string.Format(PhoneText.MapLostLately, lost) : null)),
                SecurityLevel.Text(s.Security), Tone: mark is { Camp: true } or { Tier: StandingTier.Red or StandingTier.Orange } ? "bad" : mark is not null || lost > 0 ? "warn" : null, Opens: Page(s.SystemId));
        }
        return screen with
        {
            Sections = [new("", [.. plan.Steps.Select(Step)])],
            Note     = Say.Lines(RouteWords.Summary(plan), plan.Steps.Any(s => s.Bridge is { AccessKnown: false }) ? MapText.RouteBridgeAccessUnknown : null),
        };
    }
}
