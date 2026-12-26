using System.Reactive.Threading.Tasks;
using EveConsole.Controls;
using EveConsole.Localization;
using EveConsole.Models;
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
        // Until the last thing the loading does: the hulls are listed a moment before one is chosen.
        for (var i = 0; i < 100 && (vm.SelectedShip is null || vm.SelectedMidpoints is null); i++) await Task.Delay(100);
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
        await FatigueAsync(w, vm);
        var showing = vm.ShowOnMap;
        vm.ShowOnMap = !showing;
        Check("show on map: kept", vm.ShowOnMap != showing);
        vm.ShowOnMap = showing;
    }

    /// <summary>The route on the clock: with nobody, with a tired pilot whose skills are filled in, and a stop on the avoid list.</summary>
    private static async Task FatigueAsync(World w, JumpPlannerViewModel vm)
    {
        async Task Add(string text) { vm.SystemSearch = text; await vm.AddWaypointCommand.Execute().ToTask(); }
        var now = DateTimeOffset.UtcNow;
        await w.WithAsync(db =>
        {
            // As the game gives it: the "last jump" date is when the drive is ready again.
            db.EsiCharacterFatigues.Add(new StoredCharacterFatigue { CharacterId = PilotA, LastUpdateDate = now.AddMinutes(-1), LastJumpDate = now.AddMinutes(5),
                                                                     JumpFatigueExpireDate = now.AddMinutes(65), UpdatedAt = now });
            foreach (var (skill, level) in new[] { (21611, 5), (21610, 3) })
                if (db.EsiSkills.Find(PilotA, skill) is { } s) s.ActiveSkillLevel = level;
                else db.EsiSkills.Add(new StoredSkill { CharacterId = PilotA, SkillId = skill, TrainedSkillLevel = level, ActiveSkillLevel = level });
        });
        vm.SelectedShip = vm.Ships.First(s => s.TypeId == TJumpFreighter);
        vm.JdcLevel = 5;
        await Add("Ls-Two");
        await Add("Ns-Five");
        await vm.PlanCommand.Execute().ToTask();
        // 4 ly then 7, a tenth of each counted: 1.4 minutes to wait, and 14 of fatigue less those, times 1.7.
        Check("fatigue: with nobody, from none", vm.SelectedPilot?.Pilot is null && vm.StartText == MapText.JumpStartNobody
            && vm.Legs.Select(l => l.WaitText).SequenceEqual(["0:00", "1:24"]) && vm.Legs.Select(l => l.FatigueText).SequenceEqual(["14:00", "21:26"]),
            string.Join(" | ", vm.Legs.Select(l => $"{l.WaitText} {l.FatigueText}")));
        Check("fatigue: the whole route", vm.TimesText.Contains("1:24", StringComparison.Ordinal) && vm.TimesText.Contains("21:26", StringComparison.Ordinal), vm.TimesText);

        vm.JfcLevel = 5;
        vm.SelectedPilot = vm.Pilots.Single(p => p.Pilot?.Id == PilotA);
        Check("fatigue: the pilot's skills filled in", vm.JdcLevel == 5 && vm.JfcLevel == 3 && vm.SelectedPilot.ToString() == "Pilot Alpha");
        // Five minutes to wait, an hour of fatigue then, times 1.4; the next wait is a tenth of that hour.
        Check("fatigue: the pilot's own, without planning again", vm.Legs[0].Timing is { } first && Math.Abs(first.Wait.TotalMinutes - 5) < 0.5
            && Math.Abs(first.FatigueAfter.TotalMinutes - 84) < 0.5 && Math.Abs(vm.Legs[1].Timing!.Wait.TotalMinutes - 6) < 0.1 && vm.StartText.Contains("Pilot Alpha", StringComparison.Ordinal),
            $"{vm.Legs[0].WaitText} {vm.Legs[0].FatigueText} {vm.StartText}");
        vm.SelectedPilot = null;
        Check("fatigue: a list letting go of its choice is no choice", vm.SelectedPilot?.Pilot?.Id == PilotA);
        vm.JfcLevel = 4;
        await vm.PlanCommand.Execute().ToTask();
        Check("fatigue: a level changed by hand stays", vm.JfcLevel == 4 && vm.SelectedPilot?.Pilot?.Id == PilotA && vm.Legs.Count == 2);
        var again = new JumpPlannerViewModel(w.Get<JumpPlannerService>());
        for (var i = 0; i < 100 && again.SelectedPilot is null; i++) await Task.Delay(50);
        Check("fatigue: the pilot is remembered", again.SelectedPilot?.Pilot?.Id == PilotA && again.JfcLevel == 3);

        RouteAvoidList.Add(S3);
        await vm.PlanCommand.Execute().ToTask();
        Check("avoid list: the planner's own stop goes elsewhere", vm.Legs.Select(l => l.ToSystemId).SequenceEqual([S4, S5]), vm.StatusText);
        await Add("Ns-Three");
        Check("avoid list: a stop added by hand is kept and marked", vm.Waypoints[^1].IsAvoided && !vm.Waypoints[0].IsAvoided);
        RouteAvoidList.Remove(S3);

        Check("clock: past the hour", JumpLegVm.Clock(new TimeSpan(1, 5, 30)) == "1:05:30" && JumpLegVm.Clock(TimeSpan.FromSeconds(29.2)) == "0:30");
        vm.SelectedPilot = vm.Pilots[0];
        await vm.ClearCommand.Execute().ToTask();
        Check("clear: the times too", vm.TimesText == "" && vm.StartText == "");
        await w.WithAsync(db =>
        {
            db.EsiCharacterFatigues.RemoveRange(db.EsiCharacterFatigues);
            db.EsiSkills.RemoveRange(db.EsiSkills.Where(s => s.CharacterId == PilotA && (s.SkillId == 21611 || s.SkillId == 21610)));
        });
    }
}
