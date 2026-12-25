using System.Text.Json;
using EveConsole.Agent.Tools.Data;
using EveConsole.Services;
using static Checks;

/// <summary>calculate_production, as the in-app agent and MCP programs ask it: the calculator's own figures (worked out in
/// CalculatorChecks), by the items' names, and an answer in words to what it cannot do.</summary>
static class AgentToolChecks
{
    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(null);
        var tool = new CalculateProductionTool(w.Factory, w.Get<ProductionCalculatorService>());
        async Task<JsonElement> Ask(object input)
        {
            using var doc = JsonDocument.Parse(await tool.ExecuteAsync(JsonSerializer.SerializeToElement(input)));
            return doc.RootElement.Clone();
        }
        static string Problem(JsonElement e) => e.TryGetProperty("error", out var p) ? p.GetString() ?? "" : "";

        var plan = await Ask(new { items = new[] { new { name = "test component", quantity = 20, me = 10 } } });
        Check("tool: the default park, by name", Problem(plan) == "" && plan.GetProperty("park").GetString() == "Test Park", plan.ToString());
        if (Problem(plan).Length > 0) return;
        var totals = plan.GetProperty("totals");
        Check("tool: materials 2,106 and jobs 197", totals.GetProperty("materials").GetDecimal() == 2_106m && totals.GetProperty("jobs").GetDecimal() == 197m, totals.ToString());
        Check("tool: net 2,303", totals.GetProperty("net_cost").GetDecimal() == 2_303m, totals.ToString());
        var product = plan.GetProperty("products")[0];
        Check("tool: 115.15 a unit, 400 on the market", product.GetProperty("unit_cost").GetDecimal() == 115.15m && product.GetProperty("market_unit_price").GetDecimal() == 400m, product.ToString());
        Check("tool: 175 and 88 to buy", plan.GetProperty("materials_to_buy").EnumerateArray().Select(m => (m.GetProperty("name").GetString(), m.GetProperty("quantity").GetInt64()))
            .Order().SequenceEqual([("Test Mineral A", 175L), ("Test Mineral B", 88L)]), plan.GetProperty("materials_to_buy").ToString());
        Check("tool: jobs only when asked for", plan.GetProperty("jobs").ValueKind == JsonValueKind.Null);

        plan = await Ask(new { items = new[] { new { name = "Test Component", quantity = 20, me = 10 } }, park = "test park", include_jobs = true });
        Check("tool: its one job of 20 runs, in the Factory", plan.GetProperty("jobs").EnumerateArray().Single() is var job
            && job.GetProperty("runs").GetInt64() == 20 && job.GetProperty("structure").GetString() == "Factory", plan.GetProperty("jobs").ToString());

        foreach (var (what, input, says) in new (string, object, string)[]
        {
            ("nothing asked for",       new { },                                                              "items"),
            ("an empty list",           new { items = Array.Empty<object>() },                                "items"),
            ("not an object",           new { items = new[] { "Test Component" } },                           "object"),
            ("a name of nothing",       new { items = new[] { new { name = "Test Nonesuch" } } },             "Test Nonesuch"),
            ("something nothing makes", new { items = new[] { new { name = "Test Mineral A" } } },            "Test Mineral A"),
            ("none of it",              new { items = new[] { new { name = "Test Component", quantity = 0 } } }, "quantity"),
            ("a park there is not",     new { items = new[] { new { name = "Test Component" } }, park = "Elsewhere" }, "Test Park"),
        })
        {
            var said = Problem(await Ask(input));
            Check($"tool: {what} is said to be", said.Contains(says, StringComparison.Ordinal), said);
        }
    }
}
