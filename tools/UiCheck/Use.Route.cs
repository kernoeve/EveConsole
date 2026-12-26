using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;

// The route planner with stops between: a loop of made-up systems, the stops moved and put in the best order, two ways side by side, a
// constellation avoided and the route saved. In a window of its own, over systems added for it, so the map's own planner isn't touched.
static partial class Use
{
    private static async Task RouteStopsAsync(MapToolViewModel tool)
    {
        const int region = 10_990_501, near = 20_990_501, far = 20_990_502, first = 30_990_500;
        // One to six in a row, by three in low security or a jump further by seven and eight.
        int[] secure = [1, 2, 5, 6, 7, 8];
        (int A, int B)[] gates = [(1, 2), (2, 3), (3, 4), (3, 5), (5, 6), (2, 7), (7, 8), (8, 5), (6, 9)];
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.SdeRegions.Add(new SdeRegion { RegionId = region, Name = "Harness Loop" });
            db.SdeConstellations.AddRange(new SdeConstellation { ConstellationId = near, RegionId = region, Name = "Harness Near" },
                                          new SdeConstellation { ConstellationId = far, RegionId = region, Name = "Harness Far" });
            for (var i = 1; i <= 9; i++)
                db.SdeSolarSystems.Add(new SdeSolarSystem { SolarSystemId = first + i, Name = $"Loop {i}", RegionId = region, ConstellationId = i == 9 ? far : near,
                                                            Security = secure.Contains(i) ? 0.8 : 0.2, X = i, X2D = i, Y2D = 0 });
            var id = first * 10;
            foreach (var (a, b) in gates)
            {
                db.SdeStargates.Add(new SdeStargate { StargateId = ++id, SolarSystemId = first + a, DestinationStargateId = id + 1 });
                db.SdeStargates.Add(new SdeStargate { StargateId = ++id, SolarSystemId = first + b, DestinationStargateId = id - 1 });
            }
            await db.SaveChangesAsync();
        }

        var vm = new RouteTabViewModel(tool, new RoutePlannerService(Ui.Db, new SystemGraph(Ui.Db)), new UniverseMapService(Ui.Db), null, new GameData(Ui.Db), null, new SavedRouteStore(Ui.Db));
        var view = new RoutePlannerView { DataContext = vm };
        var window = new Window { Width = 1240, Height = 860, Content = view };
        window.Show();
        try
        {
            vm.ShowOnMap = false;
            await Ui.Wait(vm.AddPastedAsync("Loop 1\nLoop 6\nLoop 2\nLoop 5"), "pasting the stops");
            await Ui.Wait(vm.SwapCommand.Execute().ToTask(), "turning it round");
            await Ui.Wait(vm.SwapCommand.Execute().ToTask(), "and back");
            await Ui.Expect(() => vm.From?.Name == "Loop 1" && vm.To?.Name == "Loop 5" && vm.Stops.Count == 2, "the stops are not start, two between and the end");
            await Ui.Settle();
            await Ui.Click(Ui.All<Button>(view).First(b => Equals(b.Content, "▼")), "the first stop's down arrow");
            Check.Equal("Loop 2|Loop 6", string.Join('|', vm.Stops.Select(s => s.Label)), "the stops after moving one down");
            await Ui.Click(Ui.All<Button>(view).First(b => Equals(b.Content, "▼")), "the down arrow again");

            await Ui.Click(Ui.Named<Button>(view, "BestOrderButton")!, "Best order");
            await Ui.Expect(() => vm.Message == MapText.RouteOrderBest, $"the order: '{vm.Message}'");
            Check.Equal("Loop 2|Loop 6", string.Join('|', vm.Stops.Select(s => s.Label)), "the stops in the best order");
            await Ui.Expect(() => vm.Options.Count == 2 && vm.LegsText.Length > 0, $"two ways are not offered: {vm.Options.Count} '{vm.OptionsNote}'");
            await Ui.Settle();
            var shown = Ui.VisibleText(window);
            foreach (var text in new[] { vm.Summary, vm.LegsText, vm.Options[1].Summary, vm.Options[1].Danger, MapText.RouteOptionUsed, MapText.RouteBestOrder, "◆" })
                Check.That(text.Length > 0 && shown.Contains(text, StringComparison.Ordinal), $"not shown: {text}");
            Ui.Shot(window, "use-route-stops");
            await Ui.Click(Ui.All<Button>(Ui.Named<ItemsControl>(view, "OptionsList")!).Last(), "the safer way");
            await Ui.Expect(() => vm.Preference.Value == RoutePreference.Safer && vm.Options.Count == 2 && vm.Options[1].IsUsed, "a click on the safer way does not take it");

            vm.ShowAvoidList = true;
            RouteAvoidList.Add(near);
            await Ui.Expect(() => vm.Avoid.Any(a => a.Label == "Harness Near" && a.Detail == MapText.AvoidConstellation), "the constellation is not on the avoid list");
            vm.SetDestination(first + 9, "Loop 9");
            await Ui.Wait(vm.PlanCommand.Execute().ToTask(), "planning out of an avoided constellation");
            await Ui.Expect(() => vm.HasRoute && vm.Message.Contains('⚠') && vm.Steps.Any(s => s.IsAvoided && !s.IsStop), $"a way through avoided systems is not said: '{vm.Message}'");
            await Ui.Settle();
            Check.That(Ui.VisibleText(window).Contains(vm.Message, StringComparison.Ordinal), "the warning is not on screen");
            Ui.Shot(window, "use-route-avoided-area");
            RouteAvoidList.Remove(near);

            vm.Saved!.Name = "Harness rounds";
            await Ui.Wait(vm.Saved.SaveNewCommand.Execute().ToTask(), "saving the route");
            await Ui.Expect(() => vm.Saved.Selected?.Name == "Harness rounds", $"not saved: {vm.Saved.Notice}");
            await Ui.Wait(vm.ClearCommand.Execute().ToTask(), "clearing");
            var picker = Ui.Named<ComboBox>(view, "SavedRoutePicker")!;
            await Ui.Expect(() => picker.ItemCount == 1 && picker.SelectedItem is null, "the saved route is not in the list once cleared");
            picker.SelectedIndex = 0;
            await Ui.Expect(() => vm.HasRoute && vm.Stops.Count == 2 && vm.To?.Name == "Loop 9", "picking the saved route does not open it");
            vm.ReturnsToStart = true;
            await Ui.Expect(() => Ui.Named<Button>(view, "UpdateSavedRouteButton")!.IsVisible, "a changed route offers no Save changes");
            await Ui.Wait(vm.PlanCommand.Execute().ToTask(), "planning the round trip");
            await Ui.Settle();
            Ui.Shot(window, "use-route-saved");
        }
        finally
        {
            RouteAvoidList.Remove(near);
            vm.OnClosed();
            window.Close();
            await using var db = await Ui.Db.CreateDbContextAsync();
            await db.SavedRoutes.ExecuteDeleteAsync();
            await db.SdeStargates.Where(g => g.SolarSystemId > first && g.SolarSystemId < first + 10).ExecuteDeleteAsync();
            await db.SdeSolarSystems.Where(s => s.RegionId == region).ExecuteDeleteAsync();
            await db.SdeConstellations.Where(c => c.RegionId == region).ExecuteDeleteAsync();
            await db.SdeRegions.Where(r => r.RegionId == region).ExecuteDeleteAsync();
        }
    }
}
