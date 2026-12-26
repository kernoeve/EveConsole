using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;

// "Set destination" and "Add waypoint" on a system's right-click menu: greyed out and saying why with nobody logged in, sent at once
// for the only one who is, and a list of them for several, some ticked in the window it opens.
static partial class Use
{
    private static async Task SetDestinationAsync()
    {
        Dictionary<long, bool> before;
        await using (var db = await Ui.Db.CreateDbContextAsync())
            before = await db.CharacterStatuses.AsNoTracking().ToDictionaryAsync(s => s.CharacterId, s => s.Online);
        async Task LogIn(params long[] who)
        {
            await using var db = await Ui.Db.CreateDbContextAsync();
            await db.CharacterStatuses.ExecuteUpdateAsync(s => s.SetProperty(c => c.Online, c => who.Contains(c.CharacterId)));
        }
        static (MenuItem Set, MenuItem Add) Menu()
        {
            var items = new List<Control>();
            DestinationMenu.AddTo(items, Ui.Main, FakeWorld.SysBravo, "Sys-Bravo");
            return ((MenuItem)items[0], (MenuItem)items[1]);
        }
        static void Press(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        static string Toast() => Ui.Named<TextBlock>(Ui.Main, "AppToastText")?.Text ?? "";

        try
        {
            await LogIn();
            var (set, add) = Menu();
            var nobody = string.Format(MapText.MenuNobodyLoggedIn, MapText.RouteSetDestination);
            await Ui.Expect(() => Equals(set.Header, nobody) && !set.IsEnabled && !add.IsEnabled, "with nobody logged in the menu doesn't say so");

            await LogIn(FakeWorld.AlphaId);
            (set, add) = Menu();
            await Ui.Expect(() => set.IsEnabled && add.IsEnabled && set.Items.Count == 0, "one logged in: not a single entry to press");
            Press(set);
            var done = string.Format(MapText.DestinationSet, "Sys-Bravo", "Pilot Alpha");
            await Ui.Expect(() => Toast() == done, $"after setting it for the only one logged in: '{Toast()}'");

            await LogIn(FakeWorld.AlphaId, FakeWorld.BravoId);
            (set, add) = Menu();
            await Ui.Expect(() => add.Items.Count > 0, "two logged in: no list of them");
            Check.Equal($"{MapText.RouteAllOnline}|Pilot Alpha|Pilot Bravo|{MapText.MenuChooseSeveral}",
                string.Join('|', add.Items.OfType<MenuItem>().Select(i => i.Header)), "the list of those logged in");

            Press(add.Items.OfType<MenuItem>().Last());
            await Ui.Expect(() => Ui.Windows.OfType<ChoosePilotsDialog>().Any(), "Choose several opened no window");
            if (Ui.Windows.OfType<ChoosePilotsDialog>().FirstOrDefault() is not { } window) return;
            var send = Ui.Named<Button>(window, "SetButton")!;
            Check.That(!send.IsEnabled, "it can be sent with nobody ticked");
            foreach (var box in Ui.All<CheckBox>(window).ToList()) await Ui.Toggle(box);
            Ui.Shot(window, "use-set-destination-choose");
            await Ui.Click(send, "Send, with both ticked");
            await Ui.Expect(() => Toast().StartsWith(string.Format(MapText.WaypointAdded, "Sys-Bravo", "Pilot Alpha")[..^1], StringComparison.Ordinal), $"after adding a waypoint for both: '{Toast()}'");
            Ui.Shot(Ui.Main, "use-set-destination");
        }
        finally
        {
            await LogIn([.. before.Where(b => b.Value).Select(b => b.Key)]);
        }
    }

    // The Jump Planner with a tired pilot: a route on the clock, with the waits and the fatigue in the list, and a stop on the avoid list
    // marked. In a window of its own, over systems and a hull added for it, so the map's own planner isn't touched.
    private static async Task JumpPlannerAsync()
    {
        const int from = 30_990_401, by = 30_990_402, to = 30_990_403, region = 10_990_401, group = 990_401, hull = 990_402, isotopes = 990_403;
        const double ly = 9.4607304725808e15;
        var now = DateTimeOffset.UtcNow;
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.SdeRegions.Add(new SdeRegion { RegionId = region, Name = "Harness Reach" });
            SdeSolarSystem At(int id, string name, double x) => new() { SolarSystemId = id, Name = name, RegionId = region, Security = -0.5, X = x * ly, X2D = x * ly, Y2D = 0 };
            db.SdeSolarSystems.AddRange(At(from, "Harness One", 0), At(by, "Harness Two", 4), At(to, "Harness Three", 8));
            if (!await db.SdeGroups.AnyAsync(g => g.GroupId == group)) db.SdeGroups.Add(new SdeGroup { GroupId = group, CategoryId = 6, Name = "Harness Haulers" });
            db.SdeTypes.AddRange(new SdeType { TypeId = hull, GroupId = group, Name = "Harness Jump Hauler", Published = true },
                                 new SdeType { TypeId = isotopes, GroupId = group, Name = "Harness Isotopes" });
            foreach (var (attribute, value) in new[] { (867, 5.0), (868, 100.0), (866, isotopes), (1971, 0.1) })
                db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = hull, AttributeId = attribute, Value = value });
            var tired = await db.EsiCharacterFatigues.FindAsync(FakeWorld.AlphaId);
            if (tired is null) db.EsiCharacterFatigues.Add(tired = new StoredCharacterFatigue { CharacterId = FakeWorld.AlphaId });
            (tired.LastJumpDate, tired.JumpFatigueExpireDate, tired.UpdatedAt) = (now.AddMinutes(4), now.AddMinutes(50), now);
            await db.SaveChangesAsync();
        }

        var vm = new JumpPlannerViewModel(new JumpPlannerService(Ui.Db));
        var window = new Window { Width = 1200, Height = 760, Content = new JumpPlannerView { DataContext = vm } };
        window.Show();
        try
        {
            await Ui.Expect(() => vm.Ships.Count > 0 && vm.Pilots.Any(p => p.Pilot?.Id == FakeWorld.AlphaId), "the hull and the pilots are not listed");
            vm.SelectedShip  = vm.Ships.First(s => s.TypeId == hull);
            vm.SelectedPilot = vm.Pilots.First(p => p.Pilot?.Id == FakeWorld.AlphaId);
            vm.JdcLevel      = 0;
            RouteAvoidList.Add(to);
            foreach (var name in new[] { "Harness One", "Harness Three" })
            {
                vm.SystemSearch = name;
                await Ui.Wait(vm.AddWaypointCommand.Execute().ToTask(), "adding a stop");
            }
            await Ui.Wait(vm.PlanCommand.Execute().ToTask(), "planning");
            await Ui.Expect(() => vm.Legs.Count == 2 && vm.Legs[0].Timing is { Wait.TotalMinutes: > 3 and <= 4 }, $"the first jump doesn't wait for the drive: {vm.StatusText}");
            await Ui.Settle();
            var shown = Ui.VisibleText(window);
            foreach (var text in new[] { vm.TimesText, vm.StartText, vm.Legs[1].WaitText, vm.Legs[1].FatigueText, MapText.JumpStopAvoided })
                Check.That(text.Length > 0 && shown.Contains(text, StringComparison.Ordinal), $"not shown: {text}");
            Ui.Shot(window, "use-jump-planner");
        }
        finally
        {
            RouteAvoidList.Remove(to);
            vm.SelectedPilot = vm.Pilots[0];
            window.Close();
            await using var db = await Ui.Db.CreateDbContextAsync();
            await db.SdeTypeDogmaAttributes.Where(a => a.TypeId == hull).ExecuteDeleteAsync();
            await db.SdeTypes.Where(t => t.TypeId == hull || t.TypeId == isotopes).ExecuteDeleteAsync();
            await db.SdeSolarSystems.Where(s => s.RegionId == region).ExecuteDeleteAsync();
            await db.SdeRegions.Where(r => r.RegionId == region).ExecuteDeleteAsync();
            await db.SdeGroups.Where(g => g.GroupId == group).ExecuteDeleteAsync();
        }
    }
}
