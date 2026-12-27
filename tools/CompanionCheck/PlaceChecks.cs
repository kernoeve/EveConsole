extern alias phone;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using phone::EveConsole.Mobile;
using static EveConsole.Tools.CompanionCheck.Checks;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>What the tools for looking things up of New Eden say on the phone: intel, systems and ways, industry's costs, points and battles.</summary>
internal static partial class ScreenChecks
{
    private static async Task FindAsync(ScreenViewModel screen, string text)
    {
        screen.FindText = text;
        await UntilAsync(() => screen.Items.OfType<RowVm>().Any() && !screen.IsLoading && screen.Rows().Exists(r => r.Title.Contains(text, StringComparison.OrdinalIgnoreCase)));
    }

    private static async Task PlacesAsync(World w, PhoneViewModel app)
    {
        // ── Intel ──
        var intel = await OnAsync(app, "intel");
        Check("a hostile near a character is there with the jumps to it", intel.Rows().Exists(r => r is { Title: "Elsewhere", Row: { Value: "2j", Tone: "warn" or "bad" } } && r.Text!.Contains("Other Pilot") && r.Text.Contains("Rifter")), intel.Said());
        Check("and a system that was called clear", intel.Rows().Exists(r => r is { Title: "Sample", Row: { Value: "1j", Tone: "good" } }), intel.Said());
        Shot("intel-page");
        await intel.Rows().First(r => r.Title == "Elsewhere").Open.RunAsync();
        await SettleAsync();
        var opened = (PageViewModel)app.Screen!;
        Check("it opens to who and what was said", opened is RowViewModel && opened.Rows().Exists(r => r.Title == "Other Pilot") && opened.Rows().Exists(r => r.Text is { } said && said.Contains("Elsewhere  Other Pilot")), opened.Said());
        Shot("intel-system");
        await opened.Rows().First(r => r.Title == PhoneText.MapAboutSystem).Open.RunAsync();
        var fromIntel = (ScreenViewModel)app.Screen!;
        await LoadedAsync(fromIntel);
        Check("and leads to all there is about the system", fromIntel is { Screen: "map", Title: "Elsewhere" }, fromIntel.Title);
        intel = await OnAsync(app, "intel");
        await intel.Choices.First(c => c.Id == "camps").Choose.RunAsync();
        await LoadedAsync(intel);
        Check("no gate is camped", intel.Rows().Count == 0 && intel.Empty == IntelText.CampsEmpty, intel.Said());
        await intel.Choices.First(c => c.Id == "feed").Choose.RunAsync();
        await LoadedAsync(intel);
        Check("line by line, as it was written", intel.Rows().Exists(r => r.Text!.Contains("Example Scout")) && intel.Rows().Count >= 2, intel.Said());
        Shot("intel-feed");

        // ── The map ──
        var map = await OnAsync(app, "map");
        Check("the characters are where they are", map.Rows() is [{ Title: "Example Pilot", Row.Tone: "good" }, { Title: "Second Example", Row.Tone: "dim" }, { Title: "Out and back", Row.Value: "4j" }], map.Said());
        Shot("map-page");
        var trip = await IntoAsync(app, map, "Out and back");
        Check("a saved route goes there and back", trip.Rows().Select(r => r.Title).SequenceEqual(["Example", "Sample", "Elsewhere", "Sample", "Example"]), trip.Said());
        map = await OnAsync(app, "map");
        await FindAsync(map, "Else");
        var there = await IntoAsync(app, map, "Elsewhere");
        Check("a system says who is in it", there.Rows().Exists(r => r.Title == "Elsewhere" && r.Text!.Contains("Other Pilot")), there.Said());
        Check("how far everybody is", there.Rows().Exists(r => r is { Title: "Example Pilot", Row.Value: "2j" }) && there.Rows().Exists(r => r is { Title: "Second Example", Row.Value: "1j" }), there.Said());
        Check("and where its gates lead", there.Rows().Exists(r => r is { Title: "Sample", Row.Value: "0.5" }), there.Said());
        Shot("map-system");
        var way = await IntoAsync(app, there, "Example Pilot");
        Check("the way there is gate by gate", way.Rows().Select(r => r.Title).SequenceEqual(["Example", "Sample", "Elsewhere"]) && way.Rows()[2].Row.Tone is "warn" or "bad", way.Said());
        Shot("map-way");
        await way.Choices.First(c => c.Id == "Safer").Choose.RunAsync();
        await LoadedAsync(way);
        Check("or the safer one", way.Rows().Count == 3 && way.Warning.Length == 0, way.Said());

        // ── What industry costs ──
        UiState.Set(UiState.SystemIndexSystems, $"{MadeUpPlaces.Far}");
        var index = await OnAsync(app, "systemindex");
        await index.RefreshAsync(true);
        Check("the PC's list of systems", index.Rows() is [{ Title: "Elsewhere", Row.Value: "5.25%" }], index.Said());
        var costs = await IntoAsync(app, index, "Elsewhere");
        Check("each activity with how it moved", costs.Rows().Count == 7 && costs.Rows()[0].Text is { } week && week.StartsWith('+'), costs.Said());
        Check("and drawn over time", costs.Items.OfType<ChartVm>().Count() == 2);
        Shot("systemindex-page");

        // ── What points are worth ──
        var points = await OnAsync(app, "lp");
        Check("points one has come first", points.Rows() is [{ Title: "Example Navy", Under: "125,000 LP" }, { Title: "Example Missions" }], points.Said());
        Shot("lp-page");
        var navy = await IntoAsync(app, points, "Example Navy");
        Check("a corporation's figures over time", navy.Items.OfType<ChartVm>().Any() && navy.Items.OfType<FiguresVm>().First().All[2].Value == "125,000", navy.Said());
        Shot("lp-corporation");

        // ── Battles ──
        var battles = await OnAsync(app, "battles");
        Check("a saved battle", battles.Rows() is [{ Title: "The fight at Elsewhere", Text: "Elsewhere" }], battles.Said());
        var battle = await IntoAsync(app, battles, "The fight at Elsewhere");
        Check("says who fought whom", battle.Rows().Exists(r => r.Title == "Red Example Corporation") && battle.Rows().Exists(r => r.Title == "Green Example Corporation") && battle.Items.OfType<FiguresVm>().Count() == 2, battle.Said());
        Shot("battles-page");
        foreach (var (part, has) in new[] { ("ships", "Rifter"), ("pilots", "Red Pilot 11"), ("kills", "Rifter") })
        {
            await battle.Choices.First(c => c.Id == part).Choose.RunAsync();
            await LoadedAsync(battle);
            Check($"its {part}", battle.Rows().Exists(r => r.Title == has) && battle.Warning.Length == 0, battle.Said());
        }
        Shot("battles-kills");
        battles = await OnAsync(app, "battles");
        await battles.Choices.First(c => c.Id == "found").Choose.RunAsync();
        await LoadedAsync(battles);
        Check("and the fights of the last day", battles.Rows() is [{ Title: "Elsewhere" } found] && found.Text!.Contains("Red Example Corporation"), $"{battles.Empty} {battles.Said()}");
        await battles.Rows()[0].Open.RunAsync();
        battle = (ScreenViewModel)app.Screen!;
        await LoadedAsync(battle);
        Check("which open as well", battle.Title == "Elsewhere" && battle.Rows().Count >= 2, $"{battle.Title} {battle.Said()}");

        app.ShowHome();
        await using var db = await w.OpenAsync();
        var errors = await db.AppErrors.AsNoTracking().Where(e => e.Source == "CompanionServer").Select(e => e.Message).ToListAsync();
        Check("and nothing of that went wrong", errors.Count == 0, string.Join(" | ", errors));
    }
}
