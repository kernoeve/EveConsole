using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Controls;
using EveConsole.Services;
using EveConsole.ViewModels;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// The universe map's own screen: what the side pane says of a region and of a system picked, on
/// the universe map and on a region's; a region's map opened, left by its border and returned to
/// by its crumb; framing a region, a constellation and a set of systems; every overlay painted at
/// both levels without an error; and the switches for what is drawn on top.
/// </summary>
internal static class UniverseChecks
{
    private static async Task<bool> Until(Func<bool> done, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(20);
        }
        return true;
    }

    private static bool Failed(UniverseViewModel map) =>
        map.Status.StartsWith(CommonText.ErrorWithMessage.Split("{0}")[0], StringComparison.Ordinal) && CommonText.ErrorWithMessage.Split("{0}")[0].Length > 0;

    /// <summary>On the UI thread, on the map tool's first map.</summary>
    public static async Task RunAsync(UniverseViewModel map)
    {
        var opened = new List<int>();
        var oldOpen = map.OpenSystemRequested;
        map.OpenSystemRequested = opened.Add;
        var oldOverlay = map.SelectedOverlay;
        try
        {
            await map.GoUniverseCommand.Execute().ToTask();
            Check("universe: on the whole map", map.Level == MapLevel.Universe && map.Graph is { IsContinuous: true } && map.Crumbs.Count == 1 && map.Crumbs[0].IsLast);
            await DetailAsync(map);
            await RegionAsync(map, opened);
            await FramingAsync(map);
            await OverlaysAsync(map);
            Switches(map);
        }
        finally
        {
            map.OpenSystemRequested = oldOpen;
            map.SelectedOverlay = oldOverlay;
            await map.GoUniverseCommand.Execute().ToTask();
        }
    }

    // What the side pane says of what is picked, and nothing once nothing is.
    private static async Task DetailAsync(UniverseViewModel map)
    {
        map.SelectedId = RegA;
        Check("detail: a region picked on the universe map", await Until(() => map.DetailTitle == "Reg-Alpha"), map.DetailTitle);
        var rows = map.DetailRows.ToDictionary(r => r.Label, r => r.Value);
        Check("detail: the region's systems and constellations", rows.GetValueOrDefault(MapText.DetailSystems) == "5" && rows.ContainsKey(MapText.DetailConstellations)
                                                                 && rows.ContainsKey(MapText.DetailAvgSecurity) && rows.ContainsKey(MapText.DetailRegionGateways),
            string.Join(", ", map.DetailRows.Select(r => $"{r.Label}={r.Value}")));

        // A system on the universe map: the universe map shows each region's systems as well.
        map.SelectedId = S1;
        Check("detail: a system picked on the universe map", await Until(() => map.DetailTitle == "Hs-One"), map.DetailTitle);
        rows = map.DetailRows.ToDictionary(r => r.Label, r => r.Value);
        Check("detail: the system's constellation and region", rows.GetValueOrDefault(MapText.Constellation) == "Con-Alpha" && rows.GetValueOrDefault(MapText.Region) == "Reg-Alpha"
                                                               && rows.ContainsKey(MapText.DetailSecurity) && rows.ContainsKey(MapText.DetailStargates),
            string.Join(", ", map.DetailRows.Select(r => $"{r.Label}={r.Value}")));

        map.SelectedId = 99;
        Check("detail: something the map does not know empties the pane", await Until(() => map.DetailTitle == "" && map.DetailRows.Count == 0), map.DetailTitle);
        map.SelectedId = RegB;
        Check("detail: another region", await Until(() => map.DetailTitle == "Reg-Beta"));
        map.SelectedId = 0;
        Check("detail: nothing picked", await Until(() => map.DetailTitle == "" && map.DetailRows.Count == 0));
    }

    // A region's own map: its systems, the next region's border system, crumbs back.
    private static async Task RegionAsync(UniverseViewModel map, List<int> opened)
    {
        await map.ShowRegionAsync(RegA);
        Check("region: its map", map.Level == MapLevel.Region && map.Graph is { IsContinuous: false } g && g.Nodes.Count(n => !n.IsOutsideRegion) == 5 && map.SelectedId == 0,
            $"{map.Level} {map.Graph?.Nodes.Count}");
        Check("region: the crumbs, the region last", map.Crumbs.Count == 2 && map.Crumbs[1].Text == "Reg-Alpha" && map.Crumbs[1].IsLast && !map.Crumbs[0].IsLast);
        Check("region: the status counts the border system", map.Status.Length > 0 && !Failed(map), map.Status);

        map.SelectedId = S2;
        Check("region: a system picked on it", await Until(() => map.DetailTitle == "Ls-Two"), map.DetailTitle);
        map.SelectedId = 0;

        // Its border system leads to the next region's map; a system of its own opens its page.
        await map.DrillDownCommand.Execute(S4).ToTask();
        Check("region: the border system opens the next region", map.Level == MapLevel.Region && map.Crumbs.LastOrDefault()?.Text == "Reg-Beta"
                                                                 && map.Graph!.Nodes.Any(n => n.Id == S4 && !n.IsOutsideRegion),
            $"{map.Level} [{string.Join(", ", map.Crumbs.Select(c => c.Text))}] {map.Status}");
        await map.DrillDownCommand.Execute(S5).ToTask();
        Check("region: a system of its own opens its page", opened.SequenceEqual([S5]));
        await map.DrillDownCommand.Execute(12345).ToTask();
        Check("region: a system not on it", map.Status == MapText.StatusSystemNotFound, map.Status);

        await map.RefreshCommand.Execute().ToTask();
        Check("region: refreshed, still the region", map.Level == MapLevel.Region && map.Crumbs.LastOrDefault()?.Text == "Reg-Beta",
            $"{map.Level} [{string.Join(", ", map.Crumbs.Select(c => c.Text))}] {map.Status}");
        await map.JumpToRegionAsync("reg-alpha");
        Check("region: another by name, any case", map.Crumbs.LastOrDefault()?.Text == "Reg-Alpha");
        await map.JumpToRegionAsync("Nowhere");
        Check("region: a name that is no region", map.Crumbs.LastOrDefault()?.Text == "Reg-Alpha");

        // The region's crumb goes back to the universe map, framed on it.
        await map.Crumbs[1].GoCommand.Execute().ToTask();
        Check("region: its crumb returns to the universe map, framed on the region",
            map.Level == MapLevel.Universe && map.Graph is { IsContinuous: true } && map.FocusBounds is not null && map.Title == "Reg-Alpha", $"{map.Level} {map.Title}");
        await map.RefreshCommand.Execute().ToTask();
        Check("universe: refreshed", map.Level == MapLevel.Universe && map.Title == MapText.CrumbUniverse);
    }

    // Framing a region, a constellation and a set of systems on the universe map.
    private static async Task FramingAsync(UniverseViewModel map)
    {
        map.FocusBounds = null;
        await map.DrillDownCommand.Execute(RegB).ToTask();
        Check("frame: a region opened on the universe map is zoomed to", map.FocusBounds is { } b && b.Width > 0 && map.Title == "Reg-Beta" && map.Level == MapLevel.Universe, map.Title);
        map.FocusBounds = null;
        await map.FocusRegionAsync(RegA);
        Check("frame: a region by id", map.FocusBounds is not null && map.Title == "Reg-Alpha");
        map.FocusBounds = null;
        await map.FocusRegionAsync(12345);
        await map.FocusRegionAsync("Nowhere");
        Check("frame: no region, no move", map.FocusBounds is null);

        await map.ShowRegionAsync(RegA);
        await map.FocusConstellationAsync("Con-Alpha");
        Check("frame: a constellation, back on the universe map", map.Level == MapLevel.Universe && map.FocusBounds is not null && map.Title == "Con-Alpha", map.Title);
        map.FocusBounds = null;
        await map.FocusConstellationAsync("");
        await map.FocusConstellationAsync("Con-Nowhere");
        Check("frame: no constellation, no move", map.FocusBounds is null);

        map.FocusSystems([S1, S2]);
        Check("frame: a set of systems", map.FocusBounds is { } r && r.Width > 0);
        map.FocusBounds = null;
        map.FocusSystems([12345]);
        Check("frame: systems not on the map, no move", map.FocusBounds is null);
    }

    // Every overlay, at both levels: painted, each place styled, no error.
    private static async Task OverlaysAsync(UniverseViewModel map)
    {
        foreach (var level in new[] { MapLevel.Universe, MapLevel.Region })
        {
            if (level == MapLevel.Region) await map.ShowRegionAsync(RegB);
            foreach (var mode in map.OverlayModes)
            {
                var before = map.Overlay;
                // The one already shown is not painted again.
                var same = map.SelectedOverlay == mode;
                map.SelectedOverlay = mode;
                var painted = same || await Until(() => !ReferenceEquals(map.Overlay, before) || Failed(map), 15);
                Check($"overlay {mode.Key} ({level}): painted", painted && !Failed(map) && map.Overlay is { Count: > 0 }, map.Status);
                Check($"overlay {mode.Key} ({level}): named", mode.Label.Length > 0 && mode.Name.Length > 0 && mode.ToString() == mode.Label);
            }
            await map.RefreshLiveOverlayAsync();
        }
        map.SelectedOverlay = map.OverlayModes.First(m => m.Key == "km:ship:7");
        await Until(() => map.Overlay is not null);
        var kills = map.Overlay;
        await map.RefreshLiveOverlayAsync();
        Check("overlay: a live one read again", !ReferenceEquals(kills, map.Overlay));
        await map.GoUniverseCommand.Execute().ToTask();
    }

    // What is drawn on top, each switch followed by what it shows.
    private static void Switches(UniverseViewModel map)
    {
        var side = map.ShowSidePanel;
        map.ShowSidePanel = !side;
        Check("switch: the side panel", map.ShowSidePanel == !side);
        map.ShowSidePanel = side;

        map.ShowBridges = false;
        Check("switch: bridges off", map.VisibleBridges is null);
        map.ShowBridges = true;
        Check("switch: bridges on", ReferenceEquals(map.VisibleBridges, map.Bridges));

        map.ShowHoles = false;
        Check("switch: holes off", map.VisibleHoles is null && map.VisibleHoleLinks is null);
        map.ShowHoles = true;
        Check("switch: holes on", ReferenceEquals(map.VisibleHoles, map.Holes) && ReferenceEquals(map.VisibleHoleLinks, map.HoleLinks));

        map.ShowStorms = false;
        Check("switch: storms off", map.VisibleStorms is null);
        map.ShowStorms = true;
        Check("switch: storms on", ReferenceEquals(map.VisibleStorms, map.Storms));

        map.ShowCampaigns = false;
        Check("switch: campaigns off", map.VisibleCampaigns is null);
        map.ShowCampaigns = true;
        Check("switch: campaigns on", ReferenceEquals(map.VisibleCampaigns, map.Campaigns));

        map.ShowGateCamps = false;
        Check("switch: gate camps off", map.VisibleCampedGates is null);
        map.ShowGateCamps = true;
        Check("switch: gate camps on", ReferenceEquals(map.VisibleCampedGates, map.CampedGates));

        map.IntelArrows = [new MapIntelArrow(S1, S2, false, Avalonia.Media.Colors.Red, 1, "", ""), new MapIntelArrow(S2, S3, true, Avalonia.Media.Colors.Red, 1, "", "")];
        map.ShowIntelMoves = false;
        map.ShowIntelHeadings = true;
        Check("switch: intel headings only", map.VisibleIntelArrows is [{ Dashed: true }]);
        map.ShowIntelMoves = true;
        map.ShowIntelHeadings = false;
        Check("switch: intel moves only", map.VisibleIntelArrows is [{ Dashed: false }]);
        map.ShowIntelHeadings = true;
        Check("switch: both", map.VisibleIntelArrows?.Count == 2);
        map.IntelArrows = null;

        var wanted = 0;
        var oldWanted = map.AlertZonesWanted;
        map.AlertZonesWanted = () => wanted++;
        map.AlertZone = new HashSet<int> { S1 };
        map.ShowAlertZones = true;
        Check("switch: alert zones on, and asked for", wanted == 1 && map.VisibleAlertZone?.Contains(S1) == true);
        map.ShowAlertZones = false;
        Check("switch: alert zones off", map.VisibleAlertZone is null && wanted == 1);
        map.AlertZonesWanted = oldWanted;

        var kinds = map.NpcCapitalKinds.Count;
        foreach (var (get, set, what) in new (Func<bool>, Action<bool>, string)[]
                 {
                     (() => map.ShowDiamonds, v => map.ShowDiamonds = v, "♦ kills"),
                     (() => map.ShowNpcCapitals, v => map.ShowNpcCapitals = v, "NPC capitals"),
                     (() => map.ShowNpcTitans, v => map.ShowNpcTitans = v, "NPC titans"),
                     (() => map.ShowNpcSupers, v => map.ShowNpcSupers = v, "NPC supercarriers"),
                     (() => map.ShowNpcDreads, v => map.ShowNpcDreads = v, "NPC dreadnoughts"),
                 })
        {
            var was = get();
            set(!was);
            Check($"switch: {what}", get() == !was);
            set(was);
        }
        Check("switch: the capital kinds put back", map.NpcCapitalKinds.Count == kinds);

        // A route cleared: by the tool when it listens, on the map itself when nothing does.
        var cleared = 0;
        var oldClear = map.ClearRoutesRequested;
        map.ClearRoutesRequested = () => cleared++;
        map.ClearRouteCommand.Execute().Subscribe();
        Check("route: cleared by the tool", cleared == 1);
        map.ClearRoutesRequested = null;
        map.Routes = [[new MapRouteStep(S1, RegA, false), new MapRouteStep(S2, RegA, false)]];
        Check("route: shown", map.HasRoute);
        map.ClearRoute();
        Check("route: cleared on the map", map.Routes is null && !map.HasRoute);
        map.ClearRoutesRequested = oldClear;
    }
}
