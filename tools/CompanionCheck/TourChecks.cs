extern alias phone;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using EveConsole.Companion;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using phone::EveConsole.Mobile;
using static EveConsole.Tools.CompanionCheck.Checks;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>Through each of the PC's screens on the phone: every choice of it, and what its first row opens into.</summary>
internal static partial class ScreenChecks
{
    private static async Task TourAsync(World w, PhoneViewModel app)
    {
        Check("the first screens are at the bottom, with the way to the rest", app.HasTabs && app.Tabs.Count == 5 && app.Tabs[0].IsChosen, string.Join(", ", app.Tabs.Select(t => t.Name)));
        var overview = app.Screen;
        var ids = w.Services.GetServices<ICompanionScreen>().Select(s => s.Id).ToList();
        foreach (var id in ids)
        {
            app.ShowHome();
            app.Go(id);
            if (app.Screen is not ScreenViewModel screen) { Check($"{id} opens", false, $"{app.Screen}"); continue; }
            await LoadedAsync(screen);
            Check($"{id}: there is something on it, and nothing in the way", screen.Warning.Length == 0 && (screen.Items.Count > 0 || screen.Empty.Length > 0), $"{screen.Warning} {screen.Empty}");
            Shot($"{id}-1");
            foreach (var choice in screen.Choices.ToList())
            {
                await choice.Choose.RunAsync();
                await LoadedAsync(screen);
                Check($"{id}: {choice.Name}", screen.Warning.Length == 0 && choice.IsChosen && (screen.Items.Count > 0 || screen.Empty.Length > 0), $"{screen.Warning}");
                Shot($"{id}-{choice.Id}");
            }
            if (screen.Choices.Count > 0) { await screen.Choices[0].Choose.RunAsync(); await LoadedAsync(screen); }
            if (screen.Items.OfType<RowVm>().FirstOrDefault(r => r.CanOpen) is not { } row) continue;
            await row.Open.RunAsync();
            if (app.Screen is ScreenViewModel page) await LoadedAsync(page);
            await SettleAsync();
            Check($"{id}: a row opens", app.Screen is PageViewModel { HasBack: true, Warning: "", Items.Count: > 0 } and not null && app.Screen != screen, $"{app.Screen} {(app.Screen as PageViewModel)?.Warning}");
            Shot($"{id}-row");
            Check($"{id}: and back", app.Back() && app.Screen == screen);
        }

        // ── Alarms ──
        var alarms = await OnAsync(app, "alarms", "alarms");
        Check("an alarm says whether it is on", alarms.Rows() is [{ Title: "Structure under attack", Strength: < 1 }, { Title: "Tea is ready", Strength: 1 }] or [{ Title: "Tea is ready", Strength: 1 }, { Title: "Structure under attack", Strength: < 1 }],
            string.Join(" | ", alarms.Rows().Select(r => $"{r.Title} {r.Under}")));
        await alarms.Rows().First(r => r.Title == "Tea is ready").Open.RunAsync();
        await SettleAsync();
        await TapAsync("Act");
        await UntilAsync(() => app.Screen is RowViewModel { Items: [RowVm { Strength: < 1 }, ..] });
        await using (var db = await w.OpenAsync())
            Check("and is turned off from the phone", !(await db.Alarms.SingleAsync(a => a.Id == 1)).Enabled && app.Screen is RowViewModel { Items: [RowVm { Strength: < 1 }, ..] });

        // ── The worklist: put off, brought back, a haul ticked off ──
        var work = await OnAsync(app, "worklist", "ready");
        var before = work.Rows().Count;
        await work.Rows().First(r => r.Title.StartsWith("Buy", StringComparison.Ordinal)).Open.RunAsync();
        await SettleAsync();
        await TapAsync("Act");
        await UntilAsync(() => app.Screen == work);
        Check("a task put off is off the list, and its page closed", app.Screen == work && work.Rows().Count == before - 1, $"{before} {work.Rows().Count}");
        work = await OnAsync(app, "worklist", "snoozed");
        Check("and among those put off", work.Rows() is [{ Title: "Buy 1,000,000 Tritanium" }], string.Join(" | ", work.Rows().Select(r => r.Title)));
        work = await OnAsync(app, "worklist", "ready");
        await work.Rows().First(r => r.Title.Contains('→') && r.Title.Contains("Sample")).Open.RunAsync();
        await SettleAsync();
        var trip = (RowViewModel)app.Screen!;
        var buttons = trip.Items.OfType<ButtonsVm>().ToList();
        var ticking = buttons[^1].All[0].Do.RunAsync();
        await SettleAsync();
        Check("ticking a haul off asks first", app.Question is { Length: > 0 });
        Shot("worklist-ask");
        await TapAsync("Yes");
        await ticking;
        await UntilAsync(() => app.Screen == work);
        await using (var db = await w.OpenAsync())
            Check("and writes down what was carried, once", (await db.HaulMarks.ToListAsync()) is { Count: 2 } marks && marks.TrueForAll(m => m.DeliveredAt is not null), $"{await db.HaulMarks.CountAsync()}");
        Check("and it is off the list", app.Screen == work && !work.Rows().Any(r => r.Title.Contains('→') && r.Title.Contains("Sample")), string.Join(" | ", work.Rows().Select(r => r.Title)));

        // ── Finding, and going about ──
        var orders = await OnAsync(app, "orders", "buy");
        orders.IsFinding = true;
        orders.FindText = "trit";
        await SettleAsync();
        Check("the list is searched on the phone", orders.Rows() is [{ Title: "Tritanium" }], string.Join(" | ", orders.Rows().Select(r => r.Title)));
        orders.FindText = "no such thing";
        Check("and says when there is nothing", orders is { Items.Count: 0, Empty.Length: > 0 });
        orders.IsFinding = false;
        Check("and is whole again after", orders.Rows().Count == 2);

        var people = await OnAsync(app, "characters", "queue");
        Check("whose queue has stopped comes first", people.Rows() is [{ IsBad: true }, { IsBad: true }, { Title: "Example Pilot", IsBad: false }], string.Join(" | ", people.Rows().Select(r => $"{r.Title} {r.Value}")));

        // ── A chart is touched ──
        var sales = await OnAsync(app, "sales", "30");
        var chart = sales.Items.OfType<ChartVm>().Single();
        var (last, then) = (chart.Day, chart.Lines[0].Value);
        var plot  = _window.GetVisualDescendants().OfType<ChartPlot>().Single();
        var spot  = plot.TranslatePoint(new Point(plot.Bounds.Width * 0.4, plot.Bounds.Height / 2), _window)!.Value;
        _window.MouseDown(spot, MouseButton.Left);
        _window.MouseUp(spot, MouseButton.Left);
        await SettleAsync();
        Check("a chart shows the day touched, not the last", chart.At is > 5 and < 15 && chart.Day != last && chart.Day.Length > 0 && then.Length > 0, $"{chart.At} {chart.Day} {last}");
        Shot("sales-touched");
        Check("what sold for less than it cost is marked", sales.Rows().Any(r => r.IsBad) && sales.Rows().Any(r => r.IsGood));

        var structures = await OnAsync(app, "structures");
        Check("the structure that runs dry first is first", structures.Rows() is [{ Title: "Example - Moon 3", IsBad: true }, ..], string.Join(" | ", structures.Rows().Select(r => $"{r.Title} {r.Value}")));

        // ── Found on the PC, where the phone has only the first of them ──
        var assets = await OnAsync(app, "assets");
        Check("the most valuable place is first", assets.Rows() is [{ Title: MadeUp.StationName }, { Title: MadeUp.OtherName }], string.Join(" | ", assets.Rows().Select(r => r.Title)));
        assets.IsFinding = true;
        assets.FindText = "trit";
        await UntilAsync(() => assets.Rows() is [{ Title: "Tritanium" }, ..]);
        Check("something the user has is found wherever it is", assets.Rows() is [{ Title: "Tritanium" }, { Title: "Tritanium" }], string.Join(" | ", assets.Rows().Select(r => r.Title)));
        Shot("assets-found");
        assets.IsFinding = false;

        var levels = await OnAsync(app, "levels");
        Check("a group short of something says how much of it there is", levels.Rows() is [{ Title: "Small ships", IsBad: false }, { Title: "Minerals for a month", IsGood: true }], string.Join(" | ", levels.Rows().Select(r => $"{r.Title} {r.Value} {r.Under}")));

        var mail = await OnAsync(app, "mail", "unread");
        Check("a mail three of us got is one mail, unread while one has not read it", mail.Rows() is [{ Title: "Those ships" }, { Title: "Fleet on Friday" }], string.Join(" | ", mail.Rows().Select(r => r.Title)));
        await mail.Rows()[0].Open.RunAsync();
        await LoadedAsync((ScreenViewModel)app.Screen!);
        Check("and is read without the game's markup", ((PageViewModel)app.Screen!).Items.OfType<TextVm>().Any(t => t.Text == "are the Rifters ready yet? I am at the station until this evening."),
            string.Join(" | ", ((PageViewModel)app.Screen!).Items.OfType<TextVm>().Select(t => t.Text)));
        await using (var db = await w.OpenAsync())
            Check("which leaves it unread in the game", !(await db.EsiMailHeaders.SingleAsync(m => m.MailId == 1)).IsRead);

        var contracts = await OnAsync(app, "contracts", "active");
        Check("the contracts are the user's own", contracts.Rows().Count == 2, string.Join(" | ", contracts.Rows().Select(r => r.Title)));

        app.ShowHome();
        Check("and the Overview is where the back button ends", app.Screen == overview && !app.Back());
        await SettleAsync();
        await TapTabAsync(app, 4);
        // With these checks' own one, under a heading of its own.
        Check("the menu has the rest of them", app.Screen is MoreViewModel more && more.Groups.Sum(g => g.Screens.Count) == ids.Count - 3 + 1);
        Check("under the headings the PC has them under", app.Screen is MoreViewModel { Groups: [{ Name: "General" }, { Name: "Communication" }, ..] all } && all.All(g => g.HasName && g.Screens.Count > 0) && all.Count == 10, string.Join(" | ", ((MoreViewModel)app.Screen!).Groups.Select(g => $"{g.Name} {g.Screens.Count}")));
        Shot("more");
        await TapTabAsync(app, 0);
        await UntilAsync(() => app.Screen is OverviewViewModel { HasFigures: true });
    }

    private static async Task TapTabAsync(PhoneViewModel app, int which)
    {
        await SettleAsync();
        var tab = _window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("tab")).ElementAt(which);
        var at  = tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), _window)!.Value;
        _window.MouseDown(at, MouseButton.Left);
        _window.MouseUp(at, MouseButton.Left);
        await SettleAsync();
        Check($"{app.Tabs[which].Name} is marked at the bottom", app.Tabs[which].IsChosen);
    }

    private static async Task<ScreenViewModel> OnAsync(PhoneViewModel app, string id, string? choice = null)
    {
        app.ShowHome();
        app.Go(id);
        var screen = (ScreenViewModel)app.Screen!;
        await LoadedAsync(screen);
        if (choice is null) return screen;
        await screen.Choices.First(c => c.Id == choice).Choose.RunAsync();
        await LoadedAsync(screen);
        return screen;
    }

    private static List<RowVm> Rows(this PageViewModel page) => [.. page.Items.OfType<RowVm>()];

    internal static async Task LoadedAsync(ScreenViewModel screen)
    {
        for (var i = 0; i < 300 && (screen.IsLoading || screen.Shown is null) && screen.Warning.Length == 0; i++) await SettleAsync();
        await SettleAsync();
    }
}
