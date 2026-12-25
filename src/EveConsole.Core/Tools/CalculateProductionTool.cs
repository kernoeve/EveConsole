using System.Text.Json;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Agent.Tools.Data;

/// <summary>What building something takes and costs, worked out by the Production Calculator itself.</summary>
public sealed class CalculateProductionTool(IDbContextFactory<AppDbContext> dbFactory, ProductionCalculatorService production) : IAgentTool
{
    private const int MostItems = 20;

    public string Name => "calculate_production";
    public string Description =>
        "What it takes and costs to build items, from the app's Production Calculator: every job down the chain in the player's own "
        + "industry park with its rigs, taxes and system cost, the materials to buy with prices and what is already owned, the total "
        + "cost and the profit against the market. Names as in the game, in English. Use it for any \"what would it cost to build\" question.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            items = new
            {
                type = "array",
                description = $"What to build, up to {MostItems} items.",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        name     = new { type = "string",  description = "The item's name." },
                        quantity = new { type = "integer", description = "How many. 1 when left out." },
                        me       = new { type = "integer", description = "The blueprint's material efficiency, 0 to 10. The usual one for the item when left out." },
                    },
                    required = new[] { "name" },
                },
            },
            park = new { type = "string", description = "The industry park to build in, by name. The default one when left out." },
            include_jobs = new { type = "boolean", description = "Also list every job. Off by default: a capital ship has hundreds." },
        },
        required = new[] { "items" },
    };

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        if (!input.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() is 0 or > MostItems)
            return Error($"Give between 1 and {MostItems} items.");

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var queue = new List<ProductionQueueEntry>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) return Error("Each item is an object with a name.");
            var (type, problem) = await NamedType.FindAsync(db, Text(item, "name"), ct).ConfigureAwait(false);
            if (type is not { } t) return Error(problem);
            if ((await production.BuildableNamesAsync([t.Id], ct).ConfigureAwait(false)).Count == 0)
                return Error($"{t.Name} is not something that can be built or reacted.");

            var quantity = Number(item, "quantity") ?? 1;
            if (quantity is < 1 or > 1_000_000_000) return Error($"{t.Name}: the quantity has to be between 1 and 1,000,000,000.");
            var me = Number(item, "me");
            queue.Add(new ProductionQueueEntry
            {
                TypeId = t.Id, TypeName = t.Name, Quantity = quantity,
                MeLevel = me is { } given ? (int)Math.Clamp(given, 0, 10) : await production.GetDefaultMeAsync(t.Id, ct).ConfigureAwait(false),
            });
        }

        var parks = await db.IndyParks.AsNoTracking().OrderBy(p => p.Id).ToListAsync(ct).ConfigureAwait(false);
        if (parks.Count == 0) return Error("No industry park is set up in EVE Console yet, so there is nowhere to plan the jobs.");
        var wanted = Text(input, "park").Trim();
        var park = wanted.Length == 0
            ? parks.Find(p => p.IsDefault) ?? parks[0]
            : parks.Find(p => p.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (park is null) return Error($"No industry park is called \"{wanted}\". There are: {string.Join(", ", parks.Select(p => p.Name))}.");

        // As the calculator's own screen asks, so the two give the same figures.
        var plan = await production.CalculateAsync(queue, park.Id, ct: ct, bpcFollowsToggle: true, inventionCost: true).ConfigureAwait(false);
        await production.ApplyAvailabilityAsync(plan, ProductionCalculatorService.MissingMode.Assets, ct).ConfigureAwait(false);
        await production.ApplyDurationsAsync(plan, park.Id, ct).ConfigureAwait(false);

        var withJobs = input.TryGetProperty("include_jobs", out var j) && j.ValueKind == JsonValueKind.True;
        return JsonSerializer.Serialize(new
        {
            park = park.Name,
            products = plan.FinalProducts.Select(p => new
            {
                name = p.TypeName, requested = p.QuantityRequested, produced = p.QuantityProduced, me = p.MeLevel,
                material_cost = Isk(p.TotalMaterialCost), job_cost = Isk(p.TotalJobCost), total_cost = Isk(p.TotalCost), unit_cost = Isk(p.UnitCost),
                market_unit_price = Isk(p.MarketUnitPrice), profit = Isk(p.Profit),
            }),
            totals = new
            {
                materials = Isk(plan.TotalRawMaterialCost), jobs = Isk(plan.TotalJobCost), leftover_value = Isk(plan.TotalLeftoverValue),
                net_cost = Isk(plan.NetCost), market_value = Isk(plan.TotalMarketValue), profit = Isk(plan.TotalProfit),
                material_volume_m3 = Math.Round(plan.TotalRawMaterialVolume, 1),
                job_hours = Math.Round(plan.TotalJobSeconds / 3600, 1), longest_chain_hours = Math.Round(plan.LongestChainSeconds / 3600, 1),
            },
            materials_to_buy = plan.RawMaterials.Select(m => new
            {
                name = m.TypeName, quantity = m.Quantity, unit_price = Isk(m.UnitPrice), total = Isk(m.TotalCost), owned = m.Available, missing = m.Missing,
            }),
            jobs = withJobs ? plan.AllJobs.Select(b => new
            {
                makes = b.OutputTypeName, kind = b.Kind.ToString(), runs = b.Runs, structure = b.StructureName, system = b.SystemName,
                job_cost = Isk(b.JobCost), hours = b.DurationSeconds is { } s ? Math.Round(s / 3600, 1) : (double?)null,
            }) : null,
            notes = plan.Warnings.Concat(plan.PricingWarnings).Concat(plan.SkippedBpcs).Select(n => n.Text).ToList(),
        });
    }

    private static decimal Isk(decimal value) => Math.Round(value, 2);

    internal static string Error(string why) => JsonSerializer.Serialize(new { error = why });

    internal static string Text(JsonElement input, string name) =>
        input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    internal static long? Number(JsonElement input, string name) =>
        input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && Math.Abs(d) < 1e15 ? (long)d : null;
}
