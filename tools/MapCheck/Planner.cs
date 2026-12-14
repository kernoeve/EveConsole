using System.Reactive.Threading.Tasks;
using EveConsole.Controls;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// The jump planner's screen model: waypoints typed in, a route planned between them, a midpoint
/// swapped from the map by a click or a drag, and what the screen says at each step.
/// </summary>
internal static class PlannerChecks
{
    public static async Task RunAsync(World w)
    {
        var vm = new JumpPlannerViewModel(w.Get<JumpPlannerService>());
        for (var i = 0; i < 100 && vm.Ships.Count < 2; i++) await Task.Delay(100);
        Check("screen: the hulls, longest range first, the first chosen", vm.Ships.Select(s => s.TypeId).SequenceEqual([TCovert, TJumpFreighter]) && vm.SelectedShip?.TypeId == TCovert
                                                                         && vm.SelectedMidpoints == vm.MidpointOptions[0], $"{vm.Ships.Count}");
        vm.SelectedShip = vm.Ships.First(s => s.TypeId == TJumpFreighter);
        Check("screen: the range with the skill", vm.RangeText == string.Format(MapText.RangePerJump, 10.0, 5.0, 5));
        vm.SelectedMidpoints = null;
        Check("screen: a list letting go of its choice is no choice", vm.SelectedMidpoints == vm.MidpointOptions[0]);
        Check("screen: the midpoint options name themselves", vm.MidpointOptions[3].ToString() == MapText.MidpointsKeepstarSystems);

        async Task Run(System.Reactive.Unit _ = default) => await vm.PlanCommand.Execute().ToTask();
        await Run();
        Check("plan: nothing to plan", vm.StatusText == MapText.StatusAddAtLeastStartAndDestination);

        async Task Add(string text) { vm.SystemSearch = text; await vm.AddWaypointCommand.Execute().ToTask(); }
        await Add("   ");
        Check("add: nothing typed, nothing added", vm.Waypoints.Count == 0);
        await Add("nowhere at all");
        Check("add: not a system, said so", vm.StatusText == string.Format(MapText.StatusNotASystem, "nowhere at all") && vm.Waypoints.Count == 0);
        await Add("ls-two");
        Check("add: the start, any case", vm.Waypoints.Single() is { Id: S2, IsPinned: false } && vm.StatusText == MapText.StatusAddDestination && vm.SystemSearch == "");
        await Add("Ns-Five");
        Check("add: the destination", vm.Waypoints.Count == 2 && vm.StatusText == MapText.StatusReadyToPlan);
        Check("waypoint: low sec, shown with its region", vm.Waypoints[0] is { Unreachable: false, SecurityText: "0.30" } && vm.Waypoints[0].Detail == "Reg-Alpha · 0.30");

        await Run();
        Check("plan: two jumps at 10 ly, the destination marked", vm.Legs.Count == 2 && vm.Legs.Select(l => l.IsWaypoint).SequenceEqual([false, true]) && vm.StatusText == MapText.StatusRoutePlanned,
            vm.StatusText);
        Check("plan: the totals", vm.TotalsText == Plurals.Format(MapText.ResourceManager, nameof(MapText.RouteTotalsOther), 2, 11.0, 66.0, "Test Isotopes", 10.0), vm.TotalsText);
        var leg = vm.Legs[0];
        Check("leg: shown", leg is { Number: 1, FromLabel: "Ls-Two", ToLabel: "Ns-Three", HasFromLink: true, HasToLink: true, HasRegionLink: true, FuelText: "24", SecurityText: "-0.40" }
                           && leg.DistanceText == $"{4.0:N3} ly" && leg.FromRegionLabel == "Reg-Alpha" && leg.ToRegionLabel == "Reg-Alpha");
        Check("map: the route's three systems", vm.MapRoute?.Select(n => n.Id).SequenceEqual([S2, S3, S5]) == true && vm.MapRoute[0].IsWaypoint && !vm.MapRoute[1].IsWaypoint);
        Check("map: the systems around it, not on it, and the gates among them",
            vm.MapDots is { Count: > 0 } dots && dots.All(d => d.Id is not (S2 or S3 or S5)) && dots.Any(d => d.Id == S4) && vm.MapLinks is { Count: > 0 } && vm.RegionHues is { Count: 5 },
            $"{vm.MapDots?.Count} {vm.MapLinks?.Count}");

        // A click on the planner's own midpoint offers the others in reach of both its neighbours.
        var middle = vm.MapRoute![1];
        await vm.NodeClickedCommand.Execute(middle).ToTask();
        Check("click: the other stops for Ns-Three", vm.IsPickingAlternative && vm.Alternatives.Select(a => a.Id).SequenceEqual([S4])
                                                       && vm.AlternativesTitle == string.Format(MapText.AlternativesTitle, "Ns-Three"), vm.StatusText);
        await vm.CancelAlternativeCommand.Execute().ToTask();
        Check("click: cancelled", !vm.IsPickingAlternative && vm.Alternatives.Count == 0);
        await vm.NodeClickedCommand.Execute(vm.MapRoute[0]).ToTask();
        Check("click: a stop the user asked for is not offered", !vm.IsPickingAlternative);

        await vm.NodeClickedCommand.Execute(middle).ToTask();
        vm.SelectedAlternative = vm.Alternatives[0];
        await vm.ApplyAlternativeCommand.Execute().ToTask();
        Check("pick: Ns-Four pinned between the two, and the route planned through it",
            vm.Waypoints.Select(x => (x.Id, x.IsPinned)).SequenceEqual([(S2, false), (S4, true), (S5, false)]) && vm.Legs.Select(l => l.ToSystemId).SequenceEqual([S4, S5]),
            string.Join(",", vm.Waypoints.Select(x => x.Name)));
        Check("pick: a pinned stop says so", vm.Waypoints[1].Detail == string.Format(MapText.WaypointDetailPinned, "Reg-Beta", "-0.50"));
        await vm.ApplyAlternativeCommand.Execute().ToTask();   // nothing picked: nothing done
        Check("pick: twice is nothing", vm.Waypoints.Count == 3);

        // Dragging the pinned stop lights where it could go, priced against the stop it replaces.
        var pinned = vm.MapRoute!.Single(n => n.Id == S4);
        Check("map: a pinned stop is not one asked for", pinned is { IsPinned: true, IsWaypoint: false });
        await vm.DragStartedCommand.Execute(pinned).ToTask();
        var lit = vm.MapCandidates;
        var dLy = 11 - (Math.Sqrt(68) + Math.Sqrt(13));
        Check("drag: Ns-Three lit, with what it saves",
            lit is not null && lit.ContainsKey(S3) && lit[S3].CostText == string.Format(MapText.CandidateCostVs, dLy.ToString("N2", System.Globalization.CultureInfo.InvariantCulture),
                (JumpPlannerService.FuelFor(11, 10, 4) - JumpPlannerService.FuelFor(Math.Sqrt(68) + Math.Sqrt(13), 10, 4)).ToString("N0", System.Globalization.CultureInfo.InvariantCulture), "Ns-Four"),
            lit is null ? "(none)" : string.Join(" | ", lit.Values.Select(c => $"{c.Id} {c.CostText}")));
        await vm.DragStartedCommand.Execute(vm.MapRoute[0]).ToTask();
        Check("drag: a stop asked for does not move", vm.MapCandidates is null);

        await vm.NodeMovedCommand.Execute(new JumpMapDrop(pinned, 0, 0, null)).ToTask();
        Check("drop: on nothing, cancelled", vm.StatusText == MapText.StatusMoveCancelled && vm.MapCandidates is null);
        await vm.NodeMovedCommand.Execute(new JumpMapDrop(pinned, 0, 0, S6)).ToTask();
        Check("drop: out of reach, refused", vm.StatusText == string.Format(MapText.StatusCannotMoveThere, "Ns-Four"));
        await vm.NodeMovedCommand.Execute(new JumpMapDrop(pinned, 0, 0, S3)).ToTask();
        Check("drop: on Ns-Three, the pinned stop swapped where it stands",
            vm.Waypoints.Select(x => (x.Id, x.IsPinned)).SequenceEqual([(S2, false), (S3, true), (S5, false)]) && vm.Legs.Count == 2 && vm.StatusText == MapText.StatusRoutePlanned,
            string.Join(",", vm.Waypoints.Select(x => x.Name)) + " " + vm.StatusText);

        // Order, removal, and the plans that cannot be made.
        vm.MoveWaypoint(vm.Waypoints[0], vm.Waypoints[2]);
        Check("move: a stop to another place", vm.Waypoints[2].Id == S2 && vm.StatusText == MapText.StatusWaypointOrderChanged);
        vm.MoveWaypoint(vm.Waypoints[0], vm.Waypoints[0]);
        await vm.RemoveWaypointCommand.Execute(vm.Waypoints.First(x => x.IsPinned)).ToTask();
        Check("remove", vm.Waypoints.Select(x => x.Id).SequenceEqual([S5, S2]));
        await Add("Hs-One");
        await Run();
        Check("plan: a high-sec stop, refused", vm.StatusText == string.Format(MapText.StatusHighSecUnreachable, "Hs-One"));
        await vm.RemoveWaypointCommand.Execute(vm.Waypoints.Last()).ToTask();
        await Add("Ns-Six");
        vm.JdcLevel = 0;
        await Run();
        Check("plan: a leg out of reach, said which", vm.StatusText.StartsWith(string.Format(MapText.StatusLegProblem, "Ls-Two", "Ns-Six", ""), StringComparison.Ordinal), vm.StatusText);
        vm.SelectedShip = null;
        await Run();
        Check("plan: no hull", vm.StatusText == MapText.StatusPickShip && vm.RangeText == "");

        await vm.ClearCommand.Execute().ToTask();
        Check("clear", vm.Waypoints.Count == 0 && vm.Legs.Count == 0 && vm.MapRoute is null && vm.TotalsText == "" && vm.StatusText == MapText.StatusAddStartAndDestination);

        var found = (await vm.SystemPopulator("ns-f", CancellationToken.None)).Cast<SystemMatch>().ToList();
        Check("the picker: systems by name, with security", found.Select(f => f.Label).SequenceEqual(["Ns-Five", "Ns-Four"]) && found[0].SecurityText == "-0.6" && found[0].ToString() == "Ns-Five"
                                                             && found[0].RegionLabel == "Reg-Beta");
        var high = new WaypointVm(S1, "Hs-One", "Reg-Alpha", 0.9, regionId: RegA);
        Check("waypoint: high sec, no drive", high.Unreachable && high.Detail == string.Format(MapText.WaypointDetailHighSec, "Reg-Alpha", "0.90"));
        var showing = vm.ShowOnMap;
        vm.ShowOnMap = !showing;
        Check("show on map: kept", vm.ShowOnMap != showing);
        vm.ShowOnMap = showing;
    }
}
