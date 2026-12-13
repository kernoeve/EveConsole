using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using static Checks;

/// <summary>
/// The stored build costs: fetched from ESI's prices and cost indices, worked out for every
/// published recipe through the Production Calculator, written in one go.
/// </summary>
static class BuildCostChecks
{
    // What ESI answers, in its own shape: the world's adjusted prices and cost indices, less Sys-Mike's.
    const string Prices = """
        [{"type_id":910001,"adjusted_price":5,"average_price":5.5},{"type_id":910002,"adjusted_price":10},
         {"type_id":910003,"adjusted_price":2},{"type_id":910050,"adjusted_price":200},
         {"type_id":910080,"adjusted_price":150},{"type_id":910090,"adjusted_price":20}]
        """;
    const string Systems = """
        [{"solar_system_id":30910002,"cost_indices":[{"activity":"manufacturing","cost_index":0.05},{"activity":"reaction","cost_index":0.02},
                                                       {"activity":"invention","cost_index":0.04},{"activity":"copying","cost_index":0.03}]}]
        """;

    static void Esi(World w)
    {
        w.Http.Bodies["markets/prices/"]   = Prices;
        w.Http.Bodies["industry/systems/"] = Systems;
    }

    static async Task<Dictionary<int, BuildCost>> CostsAsync(World w) =>
        await w.ReadAsync(db => db.BuildCosts.AsNoTracking().ToDictionaryAsync(b => b.TypeId));

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        // ═════ A full pass ════════════════════════════════════════════════════════
        {
            await using var w = await newWorld(s =>
            {
                // A poisoned figure for the self-making silo, as the circular gap fill once left one.
                s.Db.BuildCosts.Add(new BuildCost { TypeId = Map.Silo, TypeName = "Test Silo", TotalCost = 1e20m, UpdatedAt = DateTime.UtcNow });
                s.Db.MarketItemPrices.Add(new MarketItemPrice { ConfigId = 1, TypeId = Map.Silo, SellPrice = 1e20, BuyPrice = 1e20, Midpoint = 1e20 });
            });
            Esi(w);
            var svc = w.Get<BuildCostService>();
            Check("build costs: not worked out yet", svc.StatusText == SettingsText.BuildCostNotCalculated);
            var after = 0;
            svc.AfterRecalculate += _ => { after++; return Task.CompletedTask; };

            await svc.RunAfterMarketRefreshAsync();

            Check("fetch: both ESI tables asked for", w.Http.Asked.Contains("markets/prices/") && w.Http.Asked.Contains("industry/systems/"),
                  string.Join(", ", w.Http.Asked));
            var adjusted = await w.ReadAsync(db => db.EsiAdjustedPrices.AsNoTracking().ToListAsync());
            Check("fetch: adjusted prices replaced from the answer", adjusted.Count == 6
                  && adjusted.Single(a => a.TypeId == Map.MinA) is { AdjustedPrice: 5, AveragePrice: 5.5 }
                  && adjusted.Single(a => a.TypeId == Map.MinB).AveragePrice == 0);
            var indices = await w.ReadAsync(db => db.IndustryCostIndices.AsNoTracking().ToListAsync());
            Check("fetch: cost indices replaced, Sys-Mike's gone", indices.Count == 4 && indices.All(i => i.SolarSystemId == Map.SysYard));

            var costs = await CostsAsync(w);
            Check("status: updated, with a count",
                  svc.StatusText.Contains(costs.Count.ToString(System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal)
                  && svc.StatusText.StartsWith(SettingsText.BuildCostUpdated.Split('{')[0], StringComparison.Ordinal), svc.StatusText);
            Check("after-recalculate subscribers told once", after == 1);

            // Component: costed as a batch of 100 runs, since it sits under Manufacture & Research >
            // Components. 10 × 100 × 0.87318 = 873.18 → 874 Mineral A; 436.59 → 437 Mineral B;
            // 874 × 6 + 437 × 12 = 10,488. Value 100 × 100 = 10,000: gross round(485) + taxes 500 = 985.
            // 11,473 for 100: 114.73 a unit, 104.88 of it materials and 9.85 jobs.
            // Built in 600 × 0.80 × 0.68 × 0.85 Raitaru × 0.80 rig = 221.952 s.
            var part = costs.GetValueOrDefault(Map.Part);
            Check("component: 114.73 a unit", part is { TotalCost: 114.73m, MaterialCost: 104.88m, JobCost: 9.85m, Bought: false, TypeName: "Test Component" },
                  $"{part?.TotalCost} {part?.MaterialCost} {part?.JobCost}");
            Check("component: 221.952 s to build one", part is not null && Math.Abs(part.BuildSeconds - 221.952) < 1e-6, $"{part?.BuildSeconds}");

            // Polymer: a reaction, 100 runs. 10,000 of each mineral = 180,000; value 1,500 × 100 =
            // 150,000: gross round(150,000 × 0.02 × 0.97) = 2,910, taxes 6,000. 188,910 for 20,000
            // units = 9.4455 → 9.45; materials 9.00; jobs 0.4455 → 0.45.
            // Time: 10,800 s × Reactions V 0.85 ÷ 200 a run = 45.9 s.
            var poly = costs.GetValueOrDefault(Map.Polymer);
            Check("polymer: 9.45 a unit", poly is { TotalCost: 9.45m, MaterialCost: 9.00m, JobCost: 0.45m }, $"{poly?.TotalCost} {poly?.MaterialCost} {poly?.JobCost}");
            Check("polymer: 45.9 s a unit", poly is not null && Math.Abs(poly.BuildSeconds - 45.9) < 1e-6, $"{poly?.BuildSeconds}");

            // The frigate is costed one at a time, and what is stored is what the calculator says.
            var calc = w.Get<ProductionCalculatorService>();
            var frigPlan = await calc.CalculateAsync([new ProductionQueueEntry { TypeId = Map.Frig, Quantity = 1, MeLevel = 10 }], Map.Park, inventionCost: true);
            var frig = costs.GetValueOrDefault(Map.Frig);
            Check("frigate: the calculator's figure", frig is not null && frig.TotalCost == Math.Round(frigPlan.NetCost, 2, MidpointRounding.AwayFromZero)
                  && frig.JobCost == Math.Round(frigPlan.TotalJobCost, 2, MidpointRounding.AwayFromZero),
                  $"{frig?.TotalCost} vs {frigPlan.NetCost}");
            // 1 hull: 3 components (27 Mineral A, 14 Mineral B) and 90 Mineral C, 162 + 168 + 270 = 600.
            Check("frigate: materials 600", frig?.MaterialCost == 600m, $"{frig?.MaterialCost}");

            // The faction hull includes its copy, a million a run. ME0 at the catch-all: 4 components
            // (a 4-run job: 35 Mineral A, 18 Mineral B = 426; value 400 → 19 + 20 = 39) and 198
            // Mineral C (594); its own job on 1,200 of value → round(58.2) = 58 + 60 = 118.
            // 1,000,000 + 426 + 594 + 39 + 118 = 1,001,177.
            var navy = costs.GetValueOrDefault(Map.Navy);
            Check("navy: the copy is in the cost", navy?.TotalCost == 1_001_177m, $"{navy?.TotalCost}");
            // The T2 module includes a run of its invention.
            var mod2 = costs.GetValueOrDefault(Map.ModII);
            var mod1 = costs.GetValueOrDefault(Map.ModI);
            Check("module II: dearer than the module I and five Mineral B it takes", mod2 is not null && mod1 is not null && mod2.TotalCost > mod1.TotalCost + 60m,
                  $"{mod2?.TotalCost} {mod1?.TotalCost}");
            Check("capital: costed", costs.GetValueOrDefault(Map.Dread) is { TotalCost: > 0m });

            // The silo makes itself: the poisoned cost and price are purged before anything reads
            // them. What is stored again is the first pass's figure, which prices the silo it eats
            // at nothing: 891 Mineral A at 6 = 5,346, and a job.
            var silo = costs.GetValueOrDefault(Map.Silo);
            Check("self-making: the poisoned figure is gone", silo is { MaterialCost: 5_346m } && silo.TotalCost < 10_000m, $"{silo?.TotalCost} {silo?.MaterialCost}");
            Check("self-making: its price purged too", !await w.ReadAsync(db => db.MarketItemPrices.AnyAsync(p => p.TypeId == Map.Silo)));
            Check("only what a published print makes", !costs.ContainsKey(Map.MinA) && !costs.ContainsKey(Map.Junk));
        }

        // ═════ Buying when cheaper, and overrides ═════════════════════════════════
        //
        // With "buy when cheaper" on, a component on the market at 100 — under its 114.73 build —
        // is bought, and stored at that. The polymer pinned at a build cost of 5.
        {
            await using var w = await newWorld(s =>
            {
                var d = s.Db.MarketDefaultSettings.Single();
                d.PurchaseWhenCheaper = true;
                d.PurchaseThresholdPct = 100m;
                s.Db.MarketItemPrices.Single(p => p.TypeId == Map.Part).SellPrice = 100;
                s.Override(Map.Polymer, build: 5m);
                s.Override(Map.NavyPrint, contract: 2_000_000m);
            });
            var svc = w.Get<BuildCostService>();
            await svc.RecalculateAllAsync();
            var costs = await CostsAsync(w);
            Check("cheaper to buy: the component is bought at 100", costs.GetValueOrDefault(Map.Part) is { Bought: true, TotalCost: 100m, JobCost: 0m },
                  $"{costs.GetValueOrDefault(Map.Part)?.TotalCost} {costs.GetValueOrDefault(Map.Part)?.Bought}");
            // ⚠️ Stored as pinned, all of it material. The chain recompute used to cost the polymer
            // again from its recipe and store 9.45 over the override.
            Check("build override: the polymer pinned at 5", costs.GetValueOrDefault(Map.Polymer) is { TotalCost: 5m, MaterialCost: 5m, JobCost: 0m, Bought: false },
                  $"{costs.GetValueOrDefault(Map.Polymer)?.TotalCost}");
            Check("contract override: the navy copy at two million", costs.GetValueOrDefault(Map.Navy)?.TotalCost == 2_001_177m, $"{costs.GetValueOrDefault(Map.Navy)?.TotalCost}");
        }

        // ═════ Where the costs are worked out ═════════════════════════════════════
        {
            // No park chosen and none marked default: nothing is costed, and the status says why.
            await using var w = await newWorld(s => s.Db.IndyParks.Single().IsDefault = false);
            var svc = w.Get<BuildCostService>();
            await svc.RecalculateAllAsync();
            Check("no park: status says so", svc.StatusText == SettingsText.BuildCostNoDefaultPark, svc.StatusText);
            Check("no park: nothing stored", (await CostsAsync(w)).Count == 0);

            // The park named in the settings is used even though it is not the default.
            await w.AddAsync(s => s.Pref(BuildCostService.ParkKey, Map.Park.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            await svc.RecalculateAllAsync();
            Check("chosen park: costed against", (await CostsAsync(w)).GetValueOrDefault(Map.Part)?.TotalCost == 114.73m);
        }

        // ═════ ESI not answering ═══════════════════════════════════════════════════
        {
            await using var w = await newWorld(null);
            var svc = w.Get<BuildCostService>();
            await svc.RunAfterMarketRefreshAsync();   // no bodies: a 500 from the first fetch
            Check("fetch failure: reported, not thrown", svc.StatusText.StartsWith(SettingsText.BuildCostError.Split('{')[0], StringComparison.Ordinal), svc.StatusText);
            Check("fetch failure: nothing costed", (await CostsAsync(w)).Count == 0);
            Check("fetch failure: the old indices kept", (await w.ReadAsync(db => db.IndustryCostIndices.CountAsync())) == 5);
        }
    }
}
