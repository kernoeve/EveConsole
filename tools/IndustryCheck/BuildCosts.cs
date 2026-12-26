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
            Check("incomplete: nothing whose materials all have a price", part is { Incomplete: false } && frig is { Incomplete: false } && poly is { Incomplete: false });
            Check("incomplete: the silo, which counts the one it takes at nothing", costs.GetValueOrDefault(Map.Silo) is { Incomplete: true });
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
            // Without a price of its own, Mineral C leaves the frigate and the navy hull too cheap; what takes none of it is whole.
            await w.ReadAsync(db => db.MarketItemPrices.Where(p => p.TypeId == Map.MinC).ExecuteDeleteAsync());
            await svc.RecalculateAllAsync();
            var lacking = await CostsAsync(w);
            Check("incomplete: whatever a mineral with no price goes into", lacking[Map.Frig].Incomplete && lacking[Map.Navy].Incomplete
                  && !lacking[Map.Part].Incomplete && !lacking[Map.Polymer].Incomplete);
            // ⚠️ Stored as pinned, all of it material. The chain recompute used to cost the polymer
            // again from its recipe and store 9.45 over the override.
            Check("build override: the polymer pinned at 5", costs.GetValueOrDefault(Map.Polymer) is { TotalCost: 5m, MaterialCost: 5m, JobCost: 0m, Bought: false },
                  $"{costs.GetValueOrDefault(Map.Polymer)?.TotalCost}");
            Check("contract override: the navy copy at two million", costs.GetValueOrDefault(Map.Navy)?.TotalCost == 2_001_177m, $"{costs.GetValueOrDefault(Map.Navy)?.TotalCost}");
        }

        // ═════ Hauling: a flat ISK per m³ on what is bought ═══════════════════════
        //
        // At 100 ISK/m³ and 0.01 m³ each, every mineral costs 1 ISK more, a datacore (0.1 m³) 10.
        // Mineral B is given 5 m³ unpacked, 0.01 packaged: packaged is what it is hauled at.
        {
            static void Haul(Seed s, string rate) => s.Pref(BuildCostService.HaulKey, rate);
            static void Packaged(Seed s)
            {
                var b = s.Db.SdeTypes.Single(t => t.TypeId == Map.MinB);
                (b.Volume, b.PackagedVolume) = (5, 0.01);
            }
            static async Task<Dictionary<int, BuildCost>> CostedAsync(World w)
            {
                await w.Get<BuildCostService>().RecalculateAllAsync();
                return await CostsAsync(w);
            }
            static bool Same(Dictionary<int, BuildCost> a, Dictionary<int, BuildCost> b) =>
                a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var o)
                    && (o.TotalCost, o.MaterialCost, o.JobCost, o.Bought) == (kv.Value.TotalCost, kv.Value.MaterialCost, kv.Value.JobCost, kv.Value.Bought));

            await using var plainWorld = await newWorld(Packaged);
            var plain = await CostedAsync(plainWorld);
            foreach (var none in new[] { "0", "nonsense", "-5" })
            {
                await using var z = await newWorld(s => { Packaged(s); Haul(s, none); });
                Check($"hauling \"{none}\": every stored cost as without it", Same(plain, await CostedAsync(z)));
            }

            await using var w = await newWorld(s => { Packaged(s); Haul(s, "100"); });
            var costs = await CostedAsync(w);
            string Got(int t) => $"{costs.GetValueOrDefault(t)?.TotalCost} {costs.GetValueOrDefault(t)?.MaterialCost}";

            // 874 + 437 minerals for a hundred components: 13.11 more each, all of it materials.
            Check("hauling: the component's minerals", costs[Map.Part] is { TotalCost: 127.84m, MaterialCost: 117.99m, JobCost: 9.85m }, Got(Map.Part));
            // Down a chain, once: 27 + 14 + 90 minerals, and nothing for the 10 m³ components built.
            Check("hauling: the frigate's minerals through the chain", costs[Map.Frig].TotalCost == plain[Map.Frig].TotalCost + 131m, Got(Map.Frig));
            Check("hauling: a reaction's inputs", costs[Map.Polymer].TotalCost == plain[Map.Polymer].TotalCost + 1m, Got(Map.Polymer));
            // 35 + 18 + 198 minerals; the bought copy is priced by the run and hauls for nothing.
            Check("hauling: none on a blueprint copy", costs[Map.Navy].TotalCost == 1_001_177m + 251m, Got(Map.Navy));
            // Its own product has no price, and hauling does not give it one.
            Check("hauling: no price stays no price", costs[Map.Silo].MaterialCost == 5_346m + 891m, Got(Map.Silo));

            // The calculator says the same, for a faction hull and an invented module as well.
            var calc = w.Get<ProductionCalculatorService>();
            foreach (var (type, me) in new[] { (Map.Frig, 10), (Map.Navy, 0), (Map.ModII, 3) })
            {
                var plan = await calc.CalculateAsync([new ProductionQueueEntry { TypeId = type, Quantity = 1, MeLevel = me }], Map.Park, inventionCost: true);
                Check($"hauling: the calculator agrees on {type}", costs[type].TotalCost == Math.Round(plan.NetCost, 2, MidpointRounding.AwayFromZero),
                      $"{costs[type].TotalCost} vs {plan.NetCost}");
            }
            var frig = await calc.CalculateAsync([new ProductionQueueEntry { TypeId = Map.Frig, Quantity = 1, MeLevel = 10 }], Map.Park);
            Check("hauling: what the product sells for is untouched", frig.FinalProducts.Single().MarketUnitPrice == 50_000m);
            Check("hauling: shown in the material's price", frig.RawMaterials.Single(r => r.TypeId == Map.MinB).UnitPrice == 13m);

            // An invention: two datacores an attempt, 10 ISK more each, over 0.439167 × 10 runs.
            var before = (await plainWorld.Get<ProductionCalculatorService>().CopyRunPricesAsync([Map.ModIIPrint]))[Map.ModIIPrint].Build;
            var after  = (await calc.CopyRunPricesAsync([Map.ModIIPrint]))[Map.ModIIPrint].Build;
            Check("hauling: an invented copy's datacores", after is { } a && before is { } b
                  && Math.Abs((double)(a - b) - 20 / (0.34 * (1 + 5 / 40.0 + 5 / 30.0) * 10)) < 1e-6, $"{before} {after}");

            // The park comparison prices an invention's materials the same way.
            async Task<decimal> InventionAsync(World world) =>
                (await new ParkComparisonService(world.Get<ProductionCalculatorService>(), world.Factory).CompareAsync(
                    [new ParkCompareJob(Map.ModIPrint, "Test Module I Blueprint", 1, 0, CompareOp.Invention)],
                    [(Map.Park, "Test Park", 0)])).Single().Materials;
            var (bare, hauled) = (await InventionAsync(plainWorld), await InventionAsync(w));
            Check("hauling: in the park comparison's invention", bare > 0m && hauled == bare * 1.01m, $"{bare} {hauled}");
        }
        {
            // Price sources: a market override and what we paid both gain it; a pinned build cost does not.
            await using var w = await newWorld(s =>
            {
                s.Pref(BuildCostService.HaulKey, "100");
                s.Override(Map.Polymer, build: 5m);
                s.Override(Map.MinC, market: 4m);
                s.Db.AcquisitionCosts.Add(new AcquisitionCost { TypeId = Map.MinA, UnitCost = 5.5, Units = 100, TotalCost = 550, Purchases = 1, Days = 30, UpdatedAt = DateTimeOffset.UtcNow });
            });
            await w.Get<BuildCostService>().RecalculateAllAsync();
            Check("hauling: a pinned build cost is stored as pinned", (await CostsAsync(w))[Map.Polymer] is { TotalCost: 5m, MaterialCost: 5m });
            var calc = w.Get<ProductionCalculatorService>();
            var dread = await calc.CalculateAsync([new ProductionQueueEntry { TypeId = Map.Dread, Quantity = 1, MeLevel = 10 }], Map.Park);
            Check("hauling: and used as pinned", dread.RawMaterials.Single(r => r.TypeId == Map.Polymer).UnitPrice == 5m);
            var frig = await calc.CalculateAsync([new ProductionQueueEntry { TypeId = Map.Frig, Quantity = 1, MeLevel = 10 }], Map.Park, acquisitionCost: true);
            Check("hauling: on a market override", frig.RawMaterials.Single(r => r.TypeId == Map.MinC).UnitPrice == 5m);
            Check("hauling: on what we paid", frig.RawMaterials.Single(r => r.TypeId == Map.MinA).UnitPrice == 6.5m);
        }
        // Buy or build: the component at 100 on the market, 10 m³. The decision is made a run at a
        // time, where building takes about 124. At 1 ISK/m³ it arrives at 110 and is bought; at 3 it
        // arrives at 130 and is built, for 114.73 and 13.11 minerals' worth of hauling at 0.03.
        foreach (var (rate, bought) in new[] { ("1", true), ("3", false) })
        {
            await using var w = await newWorld(s =>
            {
                s.Pref(BuildCostService.HaulKey, rate);
                var d = s.Db.MarketDefaultSettings.Single();
                (d.PurchaseWhenCheaper, d.PurchaseThresholdPct) = (true, 100m);
                s.Db.MarketItemPrices.Single(p => p.TypeId == Map.Part).SellPrice = 100;
            });
            // Two at once, as a changed rate during a market refresh would: one waits for the other.
            var svc = w.Get<BuildCostService>();
            // And what follows each is done before the next thing starts: a slow one, one that fails, a last one.
            var told = new List<string>();
            svc.AfterRecalculate += async _ => { told.Add("slow"); await Task.Delay(200); told.Add("slow done"); };
            svc.AfterRecalculate += _ => { told.Add("fails"); throw new InvalidOperationException("made-up failure after recalculating"); };
            svc.AfterRecalculate += _ => { told.Add("last"); return Task.CompletedTask; };
            await Task.WhenAll(svc.RecalculateAllAsync(), svc.RecalculateAllAsync());
            string[] turn = ["slow", "slow done", "fails", "last"];
            Check($"hauling at {rate}: what follows runs in turn, for one recalculation and then the other", told.SequenceEqual([.. turn, .. turn]), string.Join(", ", told));
            var part = (await CostsAsync(w))[Map.Part];
            Check($"hauling at {rate}: the component is {(bought ? "bought delivered" : "built")}",
                  part.Bought == bought && (bought ? part.TotalCost == 110m : part.TotalCost == 115.12m), $"{part.Bought} {part.TotalCost}");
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
