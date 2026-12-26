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
}
