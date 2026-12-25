using System.Text.Json;
using EveConsole.Agent.Tools.Data;
using EveConsole.Services.Fitting;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.FittingCheck.Checks;

namespace EveConsole.Tools.FittingCheck;

/// <summary>calculate_fitting, as the in-app agent and MCP programs ask it: the engine's own figures (worked by hand in
/// StatsChecks) for a fit given as EFT text, and an answer in words to what is not one.</summary>
internal static class AgentToolChecks
{
    public static async Task RunAsync(World w)
    {
        var tool = new CalculateFittingTool(w.Db, w.Get<FittingWorkshop>());
        async Task<JsonElement> Ask(object input)
        {
            using var doc = JsonDocument.Parse(await tool.ExecuteAsync(JsonSerializer.SerializeToElement(input)));
            return doc.RootElement.Clone();
        }
        static string Problem(JsonElement e) => e.TryGetProperty("error", out var p) ? p.GetString() ?? "" : "";
        static double Num(JsonElement e, params string[] path) => path.Aggregate(e, (x, name) => x.GetProperty(name)).GetDouble();

        var bare = await Ask(new { eft = "[Testbed Cruiser, Bare]" });
        Equal("tool: no problem with a bare hull", "", Problem(bare));
        if (Problem(bare).Length > 0) return;
        Equal("tool: its CPU", 300, Num(bare, "cpu", "has"));
        Equal("tool: its high slots", 4, Num(bare, "slots", "high", "has"));
        Near("tool: its EHP", Math.Round(1000 / 0.725 + 800 / 0.7 + 1200, 2), Num(bare, "tank", "effective_hp"));
        Equal("tool: its speed", 250, Num(bare, "speed_m_s"));
        Equal("tool: nothing over", 0, bare.GetProperty("does_not_fit").GetArrayLength());

        var fit = FormatChecks.RoundTrip();
        await w.Data.LoadTypesAsync(fit.AllTypeIds());
        var eft = EftFormat.Write(fit, w.Data);
        var full = await Ask(new { eft });
        var parsed = (await EftFormat.ParseAsync(eft, w.Data)).Fit;
        LaunchLimits.LaunchAll(parsed);
        var (engine, _) = await w.RunAsync(parsed);
        LaunchLimits.Apply(parsed, engine);
        var (_, s) = await w.RunAsync(parsed);
        Near("tool: a full fit's damage is the engine's", Math.Round(s.Weapons().Sum(x => x.Dps.Total), 2), Num(full, "damage", "total_dps"));
        Check("tool: with its drones out", Num(full, "damage", "drone_dps") > 0, full.GetProperty("damage").ToString());
        var none = await Ask(new { eft, skill_level = 0 });
        Check("tool: less with no skills", Num(none, "damage", "total_dps") < Num(full, "damage", "total_dps"), none.GetProperty("damage").ToString());

        await using var db = await w.Db.CreateDbContextAsync();
        var pilot = await db.Characters.AsNoTracking().Select(c => c.Name).FirstAsync();
        Equal("tool: a pilot of the player's, in any case", pilot, (await Ask(new { eft, character_name = pilot.ToUpperInvariant() })).GetProperty("pilot").GetString());

        Same("tool: a module there is not is named", ["Test Nonesuch"], (await Ask(new { eft = "[Testbed Cruiser, Odd]\n\nTest Nonesuch" })).GetProperty("names_not_known").EnumerateArray().Select(x => x.GetString()));
        foreach (var (what, input) in new (string, object)[]
        {
            ("nothing given", new { }), ("not a fit", new { eft = "a fast one please" }), ("no such hull", new { eft = "[Nonesuch, X]" }),
            ("no such pilot", new { eft, character_name = "Nobody At All" }), ("far too long", new { eft = "[Testbed Cruiser, X]" + new string('\n', 30_000) + "x" }),
        })
            Check($"tool: {what} is said to be", Problem(await Ask(input)).Length > 0);
    }
}
