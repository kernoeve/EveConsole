using Avalonia;
using Avalonia.Controls;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Views;

/// <summary>
/// "Set destination" and "Add waypoint" for a system, in any right-click menu that shows one. Who is logged in is read as the menu opens:
/// nobody, and both are greyed out and say so; one, and it is sent at once; more, and each opens a list of them.
/// </summary>
public static class DestinationMenu
{
    /// <summary>Those ticked last under Choose several, ticked again the next time.</summary>
    private static HashSet<long> _chosen = [];

    /// <summary>Adds the two entries to a menu being built, under a line of their own. Nothing for a system no autopilot leads to.</summary>
    public static void AddTo(IList<Control> items, Control from, int systemId, string system)
    {
        // Known space only: there are no gates into wormhole space, or beyond it.
        if (systemId is < 30_000_000 or >= 31_000_000) return;
        var set = new MenuItem { Header = MapText.RouteSetDestination, IsEnabled = false };
        var add = new MenuItem { Header = MapText.MenuAddWaypoint, IsEnabled = false };
        if (items.Count > 0) items.Add(new Separator());
        items.Add(set);
        items.Add(add);
        _ = FillAsync(from, set, add, systemId, system);
    }

    private static async Task FillAsync(Control from, MenuItem set, MenuItem add, int systemId, string system)
    {
        var autopilot = App.Services.GetRequiredService<Autopilot>();
        List<CharacterPlace> online;
        try { online = await Task.Run(() => autopilot.OnlineAsync()); }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<AppErrorLogger>().Log(nameof(DestinationMenu), "who is logged in", ex);
            return;
        }
        Fill(set, online, chosen => SendAsync(from, autopilot, chosen, systemId, system, addToRoute: false), () => ChooseAsync(from, online));
        Fill(add, online, chosen => SendAsync(from, autopilot, chosen, systemId, system, addToRoute: true), () => ChooseAsync(from, online));
    }

    private static void Fill(MenuItem item, List<CharacterPlace> online, Func<IReadOnlyList<CharacterPlace>, Task> send,
                             Func<Task<IReadOnlyList<CharacterPlace>>> choose)
    {
        if (online.Count == 0)
        {
            item.Header = string.Format(MapText.MenuNobodyLoggedIn, item.Header);
            return;
        }
        item.IsEnabled = true;
        if (online.Count == 1) { item.Click += async (_, _) => await send(online); return; }

        MenuItem Entry(string header, Func<Task> click)
        {
            var entry = new MenuItem { Header = header };
            entry.Click += async (_, _) => await click();
            return entry;
        }
        item.Items.Add(Entry(MapText.RouteAllOnline, () => send(online)));
        item.Items.Add(new Separator());
        foreach (var c in online) item.Items.Add(Entry(c.Name.Replace("_", "__", StringComparison.Ordinal), () => send([c])));
        item.Items.Add(new Separator());
        item.Items.Add(Entry(MapText.MenuChooseSeveral, async () => await send(await choose())));
    }

    private static async Task<IReadOnlyList<CharacterPlace>> ChooseAsync(Control from, List<CharacterPlace> online)
    {
        if ((TopLevel.GetTopLevel(from) as Window ?? MainWindow.From(from)) is not { } owner) return [];
        if (await new ChoosePilotsDialog(online, _chosen).ShowDialog<IReadOnlyList<CharacterPlace>?>(owner) is not { } picked) return [];
        _chosen = [.. picked.Select(c => c.Id)];
        return picked;
    }

    private static async Task SendAsync(Visual from, Autopilot autopilot, IReadOnlyList<CharacterPlace> to, int systemId, string system, bool addToRoute)
    {
        if (to.Count == 0) return;
        string said;
        var failed = false;
        try
        {
            var outcomes = await Task.Run(() => autopilot.SetAsync(to, systemId, addToRoute));
            said   = AutopilotText.Said(outcomes, system, addToRoute);
            failed = outcomes.Any(o => o.Problem is not null);
        }
        catch (Exception ex)
        {
            App.Services.GetRequiredService<AppErrorLogger>().Log(nameof(DestinationMenu), "setting a destination", ex);
            said   = string.Format(CommonText.ErrorWithMessage, ex.Message);
            failed = true;
        }
        // Why it failed takes longer to read than that it worked.
        if (MainWindow.From(from) is { } main) await main.ShowToastAsync(said, failed ? 6 : 2.2);
    }
}
