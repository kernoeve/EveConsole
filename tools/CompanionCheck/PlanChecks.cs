extern alias phone;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using phone::EveConsole.Mobile;
using static EveConsole.Tools.CompanionCheck.Checks;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>What the tools for planning say on the phone: skills, fits, builds, and what is worth making, carrying or ordering.</summary>
internal static partial class ScreenChecks
{
    private static string Said(this PageViewModel page) => string.Join(" | ", page.Items.OfType<RowVm>().Select(r => $"{r.Title}: {r.Text} = {r.Row.Value} {r.Under}"));
    private static string Said(this FiguresVm figures) => string.Join(" ", figures.All.Select(f => $"{f.Name}={f.Value}"));

    private static async Task<ScreenViewModel> IntoAsync(PhoneViewModel app, PageViewModel page, string row, string? choice = null)
    {
        if (!page.Rows().Exists(r => r.Title == row)) throw new InvalidOperationException($"no {row}: {page.Said()} {page.Warning}");
        await page.Rows().First(r => r.Title == row).Open.RunAsync();
        var screen = (ScreenViewModel)app.Screen!;
        await LoadedAsync(screen);
        if (choice is null) return screen;
        await screen.Choices.First(c => c.Id == choice).Choose.RunAsync();
        await LoadedAsync(screen);
        return screen;
    }

    private static async Task PickAsync(PhoneViewModel app, ScreenViewModel screen, int which, string what, Func<PickViewModel, Task>? first = null)
    {
        await screen.Picks[which].Open.RunAsync();
        await SettleAsync();
        var list = (PickViewModel)app.Screen!;
        if (first is not null) await first(list);
        await list.Rows().First(r => r.Title == what).Open.RunAsync();
        if (app.Screen != screen) throw new InvalidOperationException($"{what} was picked, and the list is still there");
        await LoadedAsync(screen);
    }

    private static async Task PlansAsync(World w, PhoneViewModel app)
    {
        // ── Skill plans ──
        var plans = await OnAsync(app, "skillplans");
        Check("a skill plan says how far it has come", plans.Rows() is [{ Title: "All done", Row.Tone: "good" }, { Title: "Better guns", Row.Value.Length: > 0, Under.Length: > 0 } guns] && guns.Text == string.Format(PhoneText.SkillPlanTrained, 1, 5), plans.Said());
        var guns5 = await IntoAsync(app, plans, "Better guns");
        Check("what is left of it comes first, in its order", guns5.Rows().Select(r => r.Title).SequenceEqual(["Gunnery IV", "Small Hybrid Turret II", "Small Hybrid Turret III", "Gunnery V", "Gunnery III"]), guns5.Said());
        Shot("skillplans-page");

        // ── A fit ──
        var fits = await OnAsync(app, "fittings");
        var fit  = await IntoAsync(app, fits, "Example fit");
        var figures = fit.Items.OfType<FiguresVm>().First();
        Check("a fit says what does not fit", fit.Rows().Exists(r => r.Title == PhoneText.FitPower && r.Row is { Tone: "bad", Value: "35.0 / 30.0" }), fit.Said());
        Check("and what is on it, alike ones together", fit.Rows().Exists(r => r.Title == "Example Gun" && r.Row.Value == "× 2") && fit.Rows().Exists(r => r.Title == "Example Shield Extender" && r.Row.Value is null), fit.Said());
        Check("and how much it takes", fit.Rows().Exists(r => r.Title == FittingText.LayerShield && r.Row.Value == "450" && r.Text!.Contains("25%")) && figures.All[1].Value != "0", $"{figures.Said()} {fit.Said()}");
        await fit.Choices[1].Choose.RunAsync();
        await LoadedAsync(fit);
        Check("with a pilot's skills too", fit.Choices[1].IsChosen && fit.Warning.Length == 0 && fit.Rows().Exists(r => r.Title == "Example Gun"), fit.Warning);
        var gun = await IntoAsync(app, fit, "Example Gun");
        Check("a module of it leads to the item", gun is { Screen: "items", Title: "Example Gun" }, gun.Title);

        // ── A build ──
        var builds = await OnAsync(app, "production");
        Check("a saved plan is listed with what it cost then", builds.Rows() is [{ Title: "Ships for the shop", Row.Value: "80.00M" }], builds.Said());
        var build = await IntoAsync(app, builds, "Ships for the shop");
        Check("open, it is worked out at today's prices", build.Items.OfType<FiguresVm>().First() is { } now && now.All[0].Value is not "0" && now.All[2].Value is not "0", build.Items.OfType<FiguresVm>().First().Said());
        Check("with what is missing for it", build.Rows().Exists(r => r.Title == "Tritanium" && r.Row.Tone == "warn" && r.Under == string.Format(PhoneText.ProductionMissing, 3_202_400)), build.Said());
        Shot("production-page");
        await build.Choices.First(c => c.Id == "jobs").Choose.RunAsync();
        await LoadedAsync(build);
        Check("and its jobs", build.Rows() is [{ Title: "Rifter", Text: { } where }] && where.Contains("Example Works"), build.Said());
        Shot("production-jobs");
        UiState.Set(UiState.ProdCalcQueue, ProductionPlanStore.Encode(MadeUpPlans.Plan(3)));
        builds = await OnAsync(app, "production");
        await builds.RefreshAsync(true);
        build  = await IntoAsync(app, builds, PhoneText.ProductionOpen);
        Check("what stands in the PC's calculator is there as well", build.Rows().Exists(r => r.Title == "Rifter" && r.Text == "× 3") && build.Rows().Exists(r => r.Title == "Tritanium" && r.Row.Tone == "good"), build.Said());

        // ── What is worth making ──
        UiState.SetLong(UiState.IndustryOppsPriceAt, 90);
        var worth = await OnAsync(app, "industryopps");
        await worth.RefreshAsync(true);
        Check("what sold at a profit is worth making", worth.Rows() is [{ Title: "Rifter", Row.Value.Length: > 1 }] && worth.Choices.Count == 1, $"{worth.Empty} {worth.Said()}");
        Shot("industryopps-page");
        await worth.Rows()[0].Open.RunAsync();
        await SettleAsync();
        Check("with the figures behind it", app.Screen is RowViewModel { Items.Count: > 2 });
        Shot("industryopps-figures");

        // ── What is worth carrying ──
        var trade = await OnAsync(app, "trade");
        Check("what is worth carrying asks for both places first", trade is { HasPicks: true, HasChoices: false, Items.Count: 0, Empty.Length: > 0 } && trade.Picks.Select(p => p.Picked).Distinct().Count() == 1, trade.Said());
        Shot("trade-first");
        await PickAsync(app, trade, 0, MadeUp.StationName, async list =>
        {
            Check("places set up as a market come first in the list", !list.IsFinding && list.Items is [HeadingVm { Text: "Your markets" }, RowVm { Title: MadeUp.StationName }, HeadingVm { Text: "Other stations" }, ..], list.Said());
            Shot("trade-pick");
            list.FindText = "sample";
            await SettleAsync();
            Check("and one is found by part of its name", list.Rows() is [{ Title: MadeUp.OtherName }], list.Said());
            list.FindText = "";
            await SettleAsync();
        });
        Check("one of them is not enough", trade.Picks[0].Picked == MadeUp.StationName && trade is { Items.Count: 0, Empty.Length: > 0 }, trade.Said());
        await PickAsync(app, trade, 1, MadeUp.StationName);
        Check("nor is the same twice", trade is { Items.Count: 0 } && trade.Empty.Contains("different", StringComparison.Ordinal), trade.Empty);
        await PickAsync(app, trade, 1, MadeUp.OtherName);
        var carry = trade;
        Check("what the buy orders there take at a profit", carry.Rows().Exists(r => r.Title == "Pyerite" && r.Row.Value is { Length: > 1 }) && carry.Rows().Exists(r => r.Title == "Morphite" && r.Row.Tone == "warn"), $"{carry.Empty} {carry.Said()}");
        Shot("trade-page");
        await carry.Rows()[0].Open.RunAsync();
        await SettleAsync();
        Shot("trade-figures");
        app.Back();
        await carry.Choices[1].Choose.RunAsync();
        await LoadedAsync(carry);
        Check("or an own order", carry.Choices[1].IsChosen && carry.Warning.Length == 0, carry.Said());
        Check("the places stay picked when the app is started again", app.Store.Picks("trade", null) is { Count: 2 }, string.Join(" ", app.Store.Picks("trade", null)));

        // ── More to choose from than fits side by side ──
        var many = await OnAsync(app, ManyScreen.Name_);
        Check("many choices are a list to pick from", many is { HasChoices: false, HasPicks: true } && many.Picks[0] is { Picked: "Choice 1", HasName: false } && many.Rows() is [{ Title: "Shows 1" }], many.Said());
        await PickAsync(app, many, 0, "Choice 9", list =>
        {
            Check("with something to find it by, and what is picked marked", list.IsFinding && list.Rows() is [{ Row.Value: "✓" }, { Row.Value: null }, ..], list.Said());
            Shot("many-pick");
            return Task.CompletedTask;
        });
        Check("and the one picked is shown", many.Picks[0].Picked == "Choice 9" && many.Rows() is [{ Title: "Shows 9" }], many.Said());
        Shot("many-choices");

        // ── What to order again ──
        var standing = await OnAsync(app, "standing");
        Check("a standing order that is missing comes first", standing.Rows() is [{ Title: "Morphite", Row.Tone: "bad" }, { Title: "Pyerite", Row.Tone: "warn" }, { Title: "Tritanium", Row.Tone: "good" }], standing.Said());
        var levels = await OnAsync(app, "marketlevels");
        Check("levels of a market say how full they are", levels.Rows() is [{ Title: "Small ships", Row.Value: "30%" }, { Title: "Minerals", Row.Tone: "warn" }], levels.Said());
        app.ShowHome();
        await using var db = await w.OpenAsync();
        var errors = await db.AppErrors.AsNoTracking().Where(e => e.Source == "CompanionServer").Select(e => e.Message).ToListAsync();
        Check("and nothing of it went wrong", errors.Count == 0, string.Join(" | ", errors));
    }
}
