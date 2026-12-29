using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using ReactiveUI.Avalonia.Reactive;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>Avalonia with no window: the map tool's tabs post their answers to the UI thread.</summary>
public static class Headless
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            .UseReactiveUI(_ => { });
}

/// <summary>
/// The map tool's route planner and jump range tabs as the screen drives them: a pilot online in
/// Ns-Three in a jump freighter, ranges and routes checked against the services that work them out,
/// and both put on the map tab and taken off it.
/// </summary>
internal static class TabChecks
{
    private const int JumpDriveCalibration = 21611;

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

    /// <summary>Seeds the pilot's whereabouts; run before the UI thread starts.</summary>
    public static async Task SeedAsync(World w)
    {
        await w.WithAsync(db =>
        {
            db.CharacterStatuses.Add(new CharacterStatus { CharacterId = PilotA, Online = true, SolarSystemId = S3, ShipTypeId = TJumpFreighter });
            db.EsiSkills.Add(new StoredSkill { CharacterId = PilotA, SkillId = JumpDriveCalibration, TrainedSkillLevel = 4, ActiveSkillLevel = 4 });
        });
    }

    public static async Task RunAsync(World w, MapToolViewModel tool, RoutePlannerService router, JumpPlannerService planner)
    {
        await JumpRangeAsync(tool, planner);
        await RouteAsync(tool, router);
        await TripChecks.PlansAsync(router);
        await TripChecks.AvoidListAsync(router);
        await TripChecks.TabAsync(tool);
    }

    private static UniverseViewModel Map(MapToolViewModel tool) => tool.AllTabs.OfType<UniverseTabViewModel>().First().Map;

    private static async Task JumpRangeAsync(MapToolViewModel tool, JumpPlannerService planner)
    {
        var tab = tool.ShowJumpRangeTab()!;
        Check("range tab: one", tool.ShowJumpRangeTab() == tab && tool.SelectedTab == tab && tab.TabTitle == MapText.JumpRangeTab && tab.TabGlyph.Length > 0);
        Check("range tab: the hulls and the pilot", await Until(() => tab.Ships.Count == 2 && tab.Characters.Count == 1),
            $"{tab.Ships.Count} hull(s), {tab.Characters.Count} pilot(s)");
        Check("range tab: started where the pilot is, in their hull, with their skill",
            await Until(() => tab.From?.SystemId == S3) && tab.SelectedShip?.TypeId == TJumpFreighter && tab.JdcLevel == 4 && tab.CanStartHere,
            $"{tab.From?.SystemId} {tab.SelectedShip?.TypeId} {tab.JdcLevel}");
        Equal("range tab: following them", string.Format(MapText.JumpRangeFollowing, "Pilot Alpha"), tab.FollowText);
        Equal("range tab: the pilot listed where they are", string.Format(MapText.RouteCharacterAt, "Pilot Alpha", "Ns-Three"), tab.Characters[0].ToString());
        var ship = tab.SelectedShip!;
        var range = JumpPlannerService.MaxRange(ship.BaseRangeLy, 4);
        Equal("range tab: the range per jump", string.Format(MapText.RangePerJump, range, ship.BaseRangeLy, 4), tab.RangeText);

        async Task Same(string what, JumpMidpoints landing)
        {
            var expected = (await planner.InRangeAsync(S3, range, landing)).Systems.Select(s => s.Id).ToList();
            Check($"range tab: {what}", await Until(() => tab.Rows.Select(r => r.SystemId).SequenceEqual(expected)),
                $"expected [{string.Join(", ", expected)}], got [{string.Join(", ", tab.Rows.Select(r => r.SystemId))}]");
        }
        await Same("the systems the planner finds", JumpMidpoints.Any);
        Check("range tab: said", tab.Summary == string.Format(MapText.JumpRangeSummary, tab.Rows.Count, range.ToString("0.0"), "Ns-Three") && tab.Message == "",
            tab.Summary);
        var row = tab.Rows.First(r => r.SystemId == S2);
        Check("range tab: a row", row is { Name: "Ls-Two", Region: "Reg-Alpha", Security: "0.3", IsLow: true, IsNull: false } && row.Ly == $"{4.0:0.00}" && row.Distance == 4);
        Check("range tab: ringed on the map", Map(tool).JumpRange is { OriginId: S3 } ringed && ringed.Systems.SetEquals(tab.Rows.Select(r => r.SystemId)));
        tab.Landing = tab.Landings[2];
        tab.Landing = null!;
        Check("range tab: a pick list letting go is no choice", tab.Landing == tab.Landings[2]);
        await Same("landing at citadels only", JumpMidpoints.CitadelSystems);
        tab.Landing = tab.Landings[0];
        await Same("anywhere again", JumpMidpoints.Any);

        tab.ShowOnMap = false;
        Check("range tab: off the map", Map(tool).JumpRange is null);
        tab.ShowOnMap = true;
        Check("range tab: on it again", Map(tool).JumpRange is not null);

        // Typed: suggestions; picked by hand, the pilot is no longer followed.
        tab.FromText = "ns-f";
        Check("range tab: suggestions", await Until(() => tab.FromPlaces.Select(p => p.SystemId).ToHashSet().SetEquals([S4, S5])),
            string.Join(", ", tab.FromPlaces.Select(p => p.Name)));
        tab.From = new PlaceMatch("Hs-One", "", RegA, S1);
        Check("range tab: from high sec, said why not", await Until(() => tab.Message == string.Format(MapText.JumpRangeHighSec, "Hs-One"))
            && tab.Rows.Count == 0 && tab.Summary == "" && tab.FollowText == "", tab.Message);
        Check("range tab: nothing on the map", Map(tool).JumpRange is null);
        tab.From = null;
        Check("range tab: from nowhere, nothing", await Until(() => tab.Rows.Count == 0 && tab.Summary == ""));
        await tab.FromHereCommand.Execute().ToTask();
        Check("range tab: back where the pilot is", await Until(() => tab.From?.SystemId == S3 && tab.Rows.Count > 0) && tab.FollowText.Length > 0);

        await tab.CloseCommand.Execute().ToTask();
        Check("range tab: closed, the map cleared", !tool.AllTabs.Contains(tab) && Map(tool).JumpRange is null);
    }

    private static async Task RouteAsync(MapToolViewModel tool, RoutePlannerService router)
    {
        var tab = tool.ShowRouteTab()!;
        Check("route tab: one", tool.ShowRouteTab() == tab && tab.TabTitle == MapText.RoutePlannerTab && tab.TabGlyph.Length > 0);
        Check("route tab: the pilot", await Until(() => tab.Characters.Count == 1 && tab.Character?.Id == PilotA) && tab.CanStartHere);

        await tab.PlanCommand.Execute().ToTask();
        Equal("route tab: nothing to plan", MapText.RoutePickBoth, tab.Message);

        await tab.FromHereCommand.Execute().ToTask();
        tab.SetDestination(S1, "Hs-One");
        Check("route tab: from where the pilot is, to where asked", tab.From?.SystemId == S3 && tab.To?.SystemId == S1 && tab.ToText == "Hs-One");

        async Task Same(string what, RoutePreference preference)
        {
            tab.Preference = tab.Preferences.First(p => p.Value == preference);
            await tab.PlanCommand.Execute().ToTask();
            var plan = await router.PlanAsync(new RouteRequest(tab.From!.SystemId, tab.To!.SystemId, preference, RouteAvoidList.Entries, true, null, true, "large"));
            Check($"route tab: {what}", tab.Steps.Select(s => s.Step.SystemId).SequenceEqual(plan.Steps.Select(s => s.SystemId)),
                $"expected [{string.Join(", ", plan.Steps.Select(s => s.SystemId))}], got [{string.Join(", ", tab.Steps.Select(s => s.Step.SystemId))}]");
        }
        await Same("the shortest way, as the planner finds it", RoutePreference.Shortest);
        Check("route tab: a route", tab.HasRoute && tab.Summary == string.Format(MapText.RouteSummary, 2, 0, 0, "-0.4") && tab.Message == "", tab.Summary);
        var first = tab.Steps[0];
        Check("route tab: its rows", first.Label == "Ns-Three" && first.IsNullSec && !first.IsHighSec && tab.Steps[^1].IsHighSec && tab.Steps[1].IsLowSec
            && first.KillsText == "" && !first.HasHostiles && first.HostilesText == "", $"{first.Label} {first.SecurityText}");
        Check("route tab: on the map", Map(tool).Routes is { Count: 1 } r && r[0].Select(s => s.SystemId).SequenceEqual(tab.Steps.Select(s => s.Step.SystemId)));
        tab.Preference = null!;
        await Same("the safer way", RoutePreference.Safer);
        await Same("the less secure way", RoutePreference.LessSecure);

        await tab.SwapCommand.Execute().ToTask();
        Check("route tab: swapped", tab.From?.SystemId == S1 && tab.To?.SystemId == S3 && tab.FromText == "Hs-One");

        // Avoiding Ls-Two: picked from the suggestions, listed with its region, and routed round.
        tab.AvoidText = "ls-t";
        Check("route tab: suggestions to avoid", await Until(() => tab.AvoidPlaces.Any(p => p.SystemId == S2)));
        tab.AvoidPick = tab.AvoidPlaces.First(p => p.SystemId == S2);
        Check("route tab: avoided", await Until(() => tab.Avoid.Count == 1) && tab.Avoid[0] is { Entry: S2, Label: "Ls-Two", Detail: "Reg-Alpha" }
            && tab.AvoidSummary == string.Format(MapText.AvoidSummary, 1) && tab.AvoidText == "" && tab.AvoidPick is null);
        await Same("round what is avoided", RoutePreference.Shortest);
        Check("route tab: Ls-Two not on it", tab.Steps.All(s => s.Step.SystemId != S2));
        await tab.Avoid[0].RemoveCommand.Execute().ToTask();
        Check("route tab: no longer avoided", await Until(() => tab.Avoid.Count == 0) && !RouteAvoidList.Contains(S2));
        await Same("through it again", RoutePreference.Shortest);
        await tab.Steps[1].ToggleAvoidCommand.Execute().ToTask();
        Check("route tab: avoided from its row", RouteAvoidList.Contains(tab.Steps[1].Step.SystemId) && await Until(() => tab.Avoid.Count == 1));
        RouteAvoidList.Remove(tab.Steps[1].Step.SystemId);
        await tab.ToggleAvoidListCommand.Execute().ToTask();
        Check("route tab: the avoid list shown", tab.ShowAvoidList);

        // Sent to the autopilot: no pilot online to send to, then one, with no ESI here.
        await tab.SendToAsync([]);
        Equal("route tab: nobody to send to", MapText.RouteNobodyOnline, tab.Message);
        var online = await tab.OnlineCharactersAsync();
        Check("route tab: the pilots online", online.Select(c => c.Id).SequenceEqual([PilotA]));
        await tab.SendToAsync(online);
        Check("route tab: not sent, said why", tab.Message.Length > 0 && tab.Message != MapText.RouteNobodyOnline, tab.Message);

        tab.ShowOnMap = false;
        Check("route tab: off the map", Map(tool).Routes is not { Count: > 0 });
        tab.ShowOnMap = true;
        tab.SetDestination(S11, "Ns-Eleven");
        await tab.PlanCommand.Execute().ToTask();
        Check("route tab: nowhere reachable, said", tab.Message == MapText.RouteNotFound && !tab.HasRoute && tab.Summary == "");
        await tab.ClearCommand.Execute().ToTask();
        Check("route tab: cleared", tab.Steps.Count == 0 && tab.To is null && tab.ToText == "" && tab.From is not null && Map(tool).Routes is not { Count: > 0 });
        await tab.CloseCommand.Execute().ToTask();
        Check("route tab: closed", !tool.AllTabs.Contains(tab));
    }
}
