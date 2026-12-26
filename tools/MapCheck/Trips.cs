using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.MapToolChecks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>Routes by way of stops: legs, round trips, the best order, whole constellations and regions avoided, and routes saved.</summary>
internal static class TripChecks
{
    private const int ConAlpha = 20_991_001, ConBeta = 20_991_002;

    private static RouteRequest How(params int[] avoid) => new(0, 0, RoutePreference.Shortest, avoid, false, null);

    private static string Way(RoutePlan plan) => string.Join(" ", plan.Steps.Select(s => (s.SystemId - 30_991_000).ToString(System.Globalization.CultureInfo.InvariantCulture) + (s.IsStop ? "*" : "")));

    public static async Task PlansAsync(RoutePlannerService router)
    {
        async Task Way_(string what, string expected, RouteRequest how, params int[] stops) => Equal($"trip: {what}", expected, Way(await router.PlanTripAsync(stops, how)));

        await Way_("no stops between, as before", "1* 2 3 4 5*", How(), S1, S5);
        await Way_("there and back", "1* 2 3 4* 3 2 1*", How(), S1, S4, S1);
        await Way_("a system passed twice", "2* 3 4* 3 9*", How(), S2, S4, S9);
        await Way_("two stops in one system", "1* 2*", How(), S1, S2, S2);
        await Way_("round a system on the list", "1* 8 9 3*", How(S2), S1, S3);
        await Way_("a stop on the list is still gone to", "1* 2* 3*", How(S2), S1, S2, S3);
        await Way_("a constellation nobody needs to enter", "1* 8 9 3*", How(ConBeta, S2), S1, S3);
        await Way_("a stop deep inside an avoided region", "1* 2 3 4 5 6*", How(RegB), S1, S6);
        await Way_("out of an avoided constellation, through as little of it as can be", "4* 3 9 8 1*", How(ConAlpha, -S8, -S9), S4, S1);

        var legs = await router.PlanTripAsync([S1, S4, S1], How());
        Check("trip: the jumps of each leg", legs.LegJumps.SequenceEqual([3, 3]) && legs.Jumps == 6 && legs.Blocked is null);
        Equal("trip: avoided systems on the way are counted, the stop is not one", 2, (await router.PlanTripAsync([S1, S6], How(RegB))).AvoidedOnTheWay);
        Equal("trip: nor is a stop on the list", 0, (await router.PlanTripAsync([S1, S2, S3], How(S2))).AvoidedOnTheWay);
        var closed = await router.PlanTripAsync([S1, S4, S11, S1], How());
        Check("trip: the leg that can't be flown is named", closed is { NoRoute: true, Steps.Count: 0 } && closed.Blocked == (S4, S11), $"{closed.Blocked}");
        Check("trip: a system avoided on the only way", (await router.PlanTripAsync([S1, S5], How(S4))).Blocked == (S1, S5));

        Check("waypoints: every stop, in order", RoutePlannerService.Waypoints(legs).SequenceEqual([S4, (long)S1]));
        Check("waypoints: one for two stops in a system", RoutePlannerService.Waypoints(await router.PlanTripAsync([S1, S2, S2, S3], How())).SequenceEqual([S2, (long)S3]));

        var (order, isBest) = await router.BestOrderAsync([S1, S5, S2, S4, S6], How(), lastStays: true);
        Check("best order: along the way, the last kept last", isBest && order.SequenceEqual([0, 2, 3, 1, 4]), string.Join(",", order));
        (order, isBest) = await router.BestOrderAsync([S3, S6, S2], How(), lastStays: false);
        Check("best order: the last may move", isBest && order.SequenceEqual([0, 2, 1]), string.Join(",", order));
        (order, _) = await router.BestOrderAsync([S1, S6, S5, S4], How(RegB), lastStays: false);
        Check("best order: inside an avoided region", order.SequenceEqual([0, 3, 2, 1]), string.Join(",", order));
    }

    /// <summary>The avoid list with areas on it, as every tool reads it.</summary>
    public static async Task AvoidListAsync(RoutePlannerService router)
    {
        await router.ReadAvoidedAreasAsync();
        try
        {
            RouteAvoidList.Add(ConAlpha);
            Check("avoid list: a constellation is one entry and all its systems", RouteAvoidList.Entries.SequenceEqual([ConAlpha]) && RouteAvoidList.Ids.Order().SequenceEqual([S1, S2, S3, S8, S9])
                && RouteAvoidList.HasArea(ConAlpha) && RouteAvoidList.Contains(S9) && !RouteAvoidList.Contains(S4));
            RouteAvoidList.Toggle(S9);
            Check("avoid list: one of them allowed", !RouteAvoidList.Contains(S9) && RouteAvoidList.Contains(S8) && RouteAvoidList.Entries.Contains(-S9));
            RouteAvoidList.Toggle(S9);
            Check("avoid list: and avoided again", RouteAvoidList.Contains(S9) && RouteAvoidList.Entries.SequenceEqual([ConAlpha]));
            RouteAvoidList.Toggle(S9);
            RouteAvoidList.Add(RegB);
            RouteAvoidList.Remove(ConAlpha);
            Check("avoid list: taken off with what was allowed inside it", RouteAvoidList.Entries.SequenceEqual([RegB]) && RouteAvoidList.Ids.Order().SequenceEqual([S4, S5, S6]));
        }
        finally { foreach (var e in RouteAvoidList.Entries) RouteAvoidList.Remove(e); }
    }

    /// <summary>The route tab with stops, on the UI thread.</summary>
    public static async Task TabAsync(MapToolViewModel tool)
    {
        tool.AddRouteStop(S5, "Ns-Five", "Reg-Beta");
        var tab = tool.AllTabs.OfType<RouteTabViewModel>().Single();
        Check("stops: added from a map", tab.Stops.Single() is { Label: "Ns-Five", Detail: "Reg-Beta" });
        Check("stops: the pilot's own system is the start", await Until(() => tab.From?.SystemId == S3));
        (tab.UseBridges, tab.UseWormholes) = (false, false);

        await tab.AddPastedAsync("ls-two\r\n2. Hs-Nine, nowhere at all\tNs-Four");
        Check("stops: pasted, and what is no system said", tab.Stops.Select(s => s.Place.SystemId).SequenceEqual([S5, S2, S9, S4])
            && tab.Message == string.Format(MapText.RoutePasteUnknown, 3, "nowhere at all"), tab.Message);
        await tab.AddPastedAsync(" \n");
        Equal("stops: nothing to paste", MapText.RouteNothingToPaste, tab.Message);

        await tab.PlanCommand.Execute().ToTask();
        Check("stops: the last is the end with no destination picked", tab.HasRoute && tab.Steps[^1].Step.SystemId == S4 && tab.Steps.Count(s => s.IsStop) == 5, Shown(tab));
        Check("stops: each leg listed", tab.LegsText.StartsWith(string.Format(MapText.RouteLegJumps, 1, "Ns-Three", "Ns-Five", 2), StringComparison.Ordinal), tab.LegsText);

        await tab.BestOrderCommand.Execute().ToTask();
        Check("best order: the last one kept", tab.To?.SystemId == S4 && tab.Message == MapText.RouteOrderBest, $"{Shown(tab)} {tab.Message}");
        var kept = tab.Steps.Count;
        tab.KeepLast = false;
        await tab.BestOrderCommand.Execute().ToTask();
        Check("best order: shorter with the last free", tab.Steps.Count < kept && tab.To?.SystemId == S5, $"{kept} {Shown(tab)}");
        await tab.BestOrderCommand.Execute().ToTask();
        Equal("best order: nothing better", MapText.RouteOrderAlready, tab.Message);

        var forward = tab.Steps.Select(s => s.Step.SystemId).ToList();
        await tab.SwapCommand.Execute().ToTask();
        await tab.PlanCommand.Execute().ToTask();
        Check("turned round", tab.From?.SystemId == S5 && tab.To?.SystemId == S3 && tab.Steps.Count == forward.Count, Shown(tab));

        // Moved, taken off, and the way back.
        var (a, b) = (tab.Stops[0], tab.Stops[1]);
        await a.DownCommand.Execute().ToTask();
        Check("stops: moved down", tab.Stops[1] == a && tab.Stops[0] == b);
        await a.UpCommand.Execute().ToTask();
        await a.UpCommand.Execute().ToTask();   // already the first
        Check("stops: and up", tab.Stops[0] == a);
        while (tab.Stops.Count > 0) await tab.Stops[0].RemoveCommand.Execute().ToTask();
        tab.ReturnsToStart = true;
        await tab.PlanCommand.Execute().ToTask();
        Check("round trip: ends where it began", tab.Steps[0].Step.SystemId == S5 && tab.Steps[^1].Step.SystemId == S5 && tab.Steps.Count == 5, Shown(tab));

        // Two ways side by side: through Ls-Two, or by the high-security gates.
        tab.ReturnsToStart = false;
        tab.SetDestination(S1, "Hs-One");
        tab.Preference = tab.Preferences.First(p => p.Value == RoutePreference.Shortest);
        await tab.PlanCommand.Execute().ToTask();
        Check("side by side: the shortest and the safer", tab.Options.Count == 2 && tab.Options[0].IsUsed && !tab.Options[1].IsUsed && tab.OptionsNote == "", $"{tab.Options.Count} {Shown(tab)}");
        var shortest = tab.Steps.Count;
        await tab.Options[1].UseCommand.Execute().ToTask();
        Check("side by side: the other taken", tab.Preference.Value == RoutePreference.Safer && tab.Options[1].IsUsed && tab.Steps.Count > shortest, Shown(tab));
        tab.SetDestination(S4, "Ns-Four");
        await tab.PlanCommand.Execute().ToTask();
        Check("side by side: said when they are the same", tab.Options.Count == 0 && tab.OptionsNote == MapText.RouteSameWay);

        // An avoided region around the start.
        tab.AvoidText = "reg-b";
        Check("avoid: regions are offered", await Until(() => tab.AvoidPlaces.Any(p => p.IsRegion && p.RegionId == RegB)));
        tab.AvoidPick = tab.AvoidPlaces.First(p => p.IsRegion && p.RegionId == RegB);
        Check("avoid: a region in one line", await Until(() => tab.Avoid.Count == 1) && tab.Avoid[0] is { Label: "Reg-Beta", SecurityText: "" } && tab.AvoidSummary == string.Format(MapText.AvoidSummary, 3), tab.AvoidSummary);
        RouteAvoidList.Toggle(S4);
        Check("avoid: with a system allowed", await Until(() => tab.Avoid.Count == 2) && tab.Avoid[1].Label == "Ns-Four" && tab.Avoid[1].Detail == MapText.AvoidAllowed);
        RouteAvoidList.Toggle(S4);
        tab.SetDestination(S6, "Ns-Six");
        await tab.FromHereCommand.Execute().ToTask();
        await tab.PlanCommand.Execute().ToTask();
        Check("avoid: through as few as can be, and said", tab.Message == string.Format(MapText.RouteThroughAvoided, 2) && tab.Steps.Count(s => s.IsAvoided && !s.IsStop) == 2 && tab.Steps[^1].IsAvoided, tab.Message);
        await tab.Avoid[0].RemoveCommand.Execute().ToTask();

        await SavedAsync(tab);
        for (var i = 0; i < RoutePlannerService.MaxStops + 3; i++) tab.AddStop(new PlaceMatch("Hs-One", "", RegA, S1));
        Check("stops: no more than fit", tab.Stops.Count + 2 == RoutePlannerService.MaxStops && tab.Message == string.Format(MapText.RouteTooManyStops, RoutePlannerService.MaxStops), $"{tab.Stops.Count}");
        await tab.CloseCommand.Execute().ToTask();
    }

    private static async Task SavedAsync(RouteTabViewModel tab)
    {
        var saved = tab.Saved!;
        saved.ConfirmDelete = _ => Task.FromResult(true);
        await tab.ClearCommand.Execute().ToTask();
        await saved.SaveNewCommand.Execute().ToTask();
        Equal("saved: a name first", MapText.SavedRouteNoName, saved.Notice);
        saved.Name = "Rounds";
        await saved.SaveNewCommand.Execute().ToTask();
        Equal("saved: nothing to save", MapText.SavedRouteNothing, saved.Notice);

        await tab.AddPastedAsync("Ls-Two, Hs-Nine");
        tab.ReturnsToStart = true;
        saved.Name = "Rounds";
        await saved.SaveNewCommand.Execute().ToTask();
        Check("saved: in the list and in use", saved.Routes.Count == 1 && saved.Selected?.Name == "Rounds" && !saved.IsChanged && saved.Selected.Jumps == tab.Steps.Count - 1, saved.Notice);
        saved.Name = "rounds";
        await saved.SaveNewCommand.Execute().ToTask();
        Equal("saved: a name once", string.Format(MapText.SavedRouteNameTaken, "rounds"), saved.Notice);

        await tab.AddPastedAsync("Ns-Four");
        Check("saved: a stop more is a change", saved.IsChanged);
        await saved.UpdateCommand.Execute().ToTask();
        Check("saved: changes saved", !saved.IsChanged && saved.Selected?.Trip.Stops.Count == 4);
        saved.Name = "Harvest";
        await saved.RenameCommand.Execute().ToTask();
        Check("saved: renamed", saved.Selected?.Name == "Harvest" && saved.Routes.Count == 1);

        // The route planned before is still on screen, but what is chosen now is no route.
        var start = tab.From;
        tab.From = null;
        await saved.UpdateCommand.Execute().ToTask();
        await saved.RefreshAsync();
        Check("saved: one without a start isn't saved over it", tab.HasRoute && saved.Notice == MapText.SavedRouteNothing && saved.Routes[0].Trip.Stops.Count == 4, saved.Notice);
        tab.From = start;

        var way = Shown(tab);
        var planning = tab.PlanCommand.Execute().ToTask();
        await tab.ClearCommand.Execute().ToTask();
        await planning;
        Check("saved: a plan asked for before clearing doesn't come back", !tab.HasRoute && tab.Steps.Count == 0);
        Check("saved: cleared, the list stays", saved.Selected is null && tab.Stops.Count == 0 && saved.Routes.Count == 1);
        tab.ReturnsToStart = false;
        saved.Selected = saved.Routes[0];
        Check("saved: opened as it was", await Until(() => tab.HasRoute && Shown(tab) == way) && tab.ReturnsToStart && !saved.IsChanged && tab.Message == "", $"{way} / {Shown(tab)} {tab.Message}");

        // The way it went is now on the avoid list.
        RouteAvoidList.Add(S8);
        await tab.ClearCommand.Execute().ToTask();
        saved.Selected = saved.Routes[0];
        await Until(() => tab.HasRoute);
        RouteAvoidList.Remove(S8);
        Check("saved: said when it is longer now", tab.Steps.Count - 1 <= saved.Selected!.Jumps
            ? tab.Message == "" : tab.Message == string.Format(MapText.SavedRouteLonger, saved.Selected.Jumps, tab.Steps.Count - 1), tab.Message);

        await saved.DeleteCommand.Execute().ToTask();
        Check("saved: deleted, the route on screen stays", saved.Routes.Count == 0 && saved.Selected is null && tab.HasRoute);
        tab.ReturnsToStart = false;
        await tab.ClearCommand.Execute().ToTask();
        tab.SetDestination(S5, "Ns-Five");
    }

    private static string Shown(RouteTabViewModel tab) => string.Join(" ", tab.Steps.Select(s => s.Label));
}
