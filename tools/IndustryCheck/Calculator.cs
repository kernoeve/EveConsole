using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using static Checks;

/// <summary>
/// The Production Calculator: material quantities with ME, rigs and role bonuses; job costs from
/// the system cost index, the facility tax and the SCC surcharge; copies bought on contract and
/// invented; reactions; the helpers the queue and the batch-add dialog use; availability.
/// </summary>
static class CalculatorChecks
{
    static ProductionQueueEntry Q(int typeId, long qty, int me = 10) => new() { TypeId = typeId, Quantity = qty, MeLevel = me };
    static PlanJob? JobOf(ProductionPlan p, int typeId) => p.AllJobs.FirstOrDefault(j => j.OutputTypeId == typeId);
    static long MatOf(PlanJob? j, int typeId) => j?.Materials.Where(m => m.MaterialTypeId == typeId).Sum(m => m.TotalQty) ?? -1;
    static long RawOf(ProductionPlan p, int typeId) => p.RawMaterials.Where(r => r.TypeId == typeId).Sum(r => r.Quantity);
    static string Raw(ProductionPlan p) => string.Join(", ", p.RawMaterials.Select(r => $"{r.TypeId}×{r.Quantity}@{r.UnitPrice}"));
    static bool Near(double a, double b, double tol = 1e-6) => Math.Abs(a - b) <= tol;

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        // ═════ A component in a rigged engineering complex ═════════════════════════
        //
        // Component ×20 at ME10, in the Factory: a Raitaru (1% material role bonus) with a 2% rig
        // for advanced components, high security. Factor 0.90 × 0.98 × 0.99 = 0.87318.
        //   Mineral A: 10 × 20 × 0.87318 = 174.636 → 174.64 → 175
        //   Mineral B:  5 × 20 × 0.87318 =  87.318 →  87.32 →  88
        // Job value at adjusted prices: (10 × 5 + 5 × 10) × 20 = 2,000.
        //   gross  = round(2,000 × 0.05 index × 0.97 Upwell role) = 97
        //   taxes  = round(2,000 × (1% facility + 4% SCC))        = 100
        // Materials at sell: 175 × 6 + 88 × 12 = 1,050 + 1,056 = 2,106. Net 2,303, 115.15 a unit.
        {
            await using var w = await newWorld(null);
            var calc = w.Get<ProductionCalculatorService>();
            var plan = await calc.CalculateAsync([Q(Map.Part, 20)], Map.Park);
            var job  = JobOf(plan, Map.Part);

            Check("part: one job of 20 runs", plan.AllJobs.Count == 1 && job?.Runs == 20, $"{plan.AllJobs.Count} jobs, {job?.Runs} runs");
            Check("part: in the factory its category is assigned to",
                  job is { StructureName: "Factory", StationId: Map.Yard, SolarSystemId: Map.SysYard, CategoryKey: "adv_components" },
                  $"{job?.StructureName} {job?.StationId} {job?.SolarSystemId} {job?.CategoryKey}");
            Check("part: ME10, the rig's 2% and the role's 1%",
                  job is not null && job.MeLevel == 10 && Near(job.RigBonusPct, 2.0) && Near(job.RoleBonusPct, 1.0) && Near(job.CombinedFactor, 0.87318),
                  $"{job?.MeLevel} {job?.RigBonusPct} {job?.RoleBonusPct} {job?.CombinedFactor}");
            Check("part: 175 Mineral A", MatOf(job, Map.MinA) == 175, $"{MatOf(job, Map.MinA)}");
            Check("part: 88 Mineral B", MatOf(job, Map.MinB) == 88, $"{MatOf(job, Map.MinB)}");
            Check("part: per-run quantities shown rounded up", job?.Materials.Single(m => m.MaterialTypeId == Map.MinA).EffQtyPerRun == 9);
            Check("part: both minerals are bought", job?.Materials.All(m => m.IsBought) == true);
            Check("part: job cost 97 gross + 100 taxes", job is { JobGross: 97m, JobCost: 197m }, $"{job?.JobGross} {job?.JobCost}");
            Check("part: the index is the factory system's manufacturing one",
                  job is { CostIndexActivity: "manufacturing", CostIndexSystemId: Map.SysYard } && Near(job.IndexWeight, 2_000 * 0.97));
            Check("part: materials 2,106", job?.MaterialCost == 2_106m && plan.TotalRawMaterialCost == 2_106m, $"{job?.MaterialCost} {plan.TotalRawMaterialCost}");
            Check("part: net 2,303", plan.TotalJobCost == 197m && plan.NetCost == 2_303m, $"{plan.TotalJobCost} {plan.NetCost}");
            var fp = plan.FinalProducts.SingleOrDefault();
            Check("part: 115.15 a unit against 400 on the market",
                  fp is { QuantityRequested: 20, QuantityProduced: 20, TotalCost: 2_303m, UnitCost: 115.15m, MarketUnitPrice: 400m, MarketTotalValue: 8_000m },
                  $"{fp?.UnitCost} {fp?.MarketUnitPrice}");
            Check("part: shipping list 175 + 88 at 0.01 m³", Near(plan.TotalRawMaterialVolume, 2.63) && Near(job!.InputVolume, 2.63) && Near(job.OutputVolume, 200));
            Check("part: no warnings", plan.Warnings.Count == 0 && plan.PricingWarnings.Count == 0 && plan.SkippedBpcs.Count == 0,
                  string.Join("; ", plan.Warnings.Select(x => x.Text)));
            Check("part: the root is the part", plan.RootTypeIds.SequenceEqual([Map.Part]));
            Check("part: the formula shows the factor and total", job!.Materials[0].FormulaDisplay.Contains("175"), job.Materials[0].FormulaDisplay);

            // Durations: 600 s × TE20 0.80 × Industry V 0.80 × Advanced Industry V 0.85 × Raitaru 0.85
            // × the rig's 20% = 221.952 s a run; 4,439.04 s for twenty.
            await calc.ApplyDurationsAsync(plan, Map.Park);
            Check("part: 221.952 s a run", job.DurationSeconds is { } d && Near(d, 4_439.04, 1e-6), $"{job.DurationSeconds}");
            Check("part: the plan's slot time is the one job", Near(plan.TotalJobSeconds, 4_439.04, 1e-6) && Near(plan.LongestChainSeconds, 4_439.04, 1e-6));

            // Availability, by station: 100 Mineral A at the yard, 500 more at the hub (which does
            // not count against a job at the yard), and Mineral B nowhere.
            await w.AddAsync(s => { s.Asset(Map.Yard, Map.MinA, 100); s.Asset(Map.Hub, Map.MinA, 500); s.Asset(Map.Hub, Map.MinB, 50); });
            await calc.ApplyAvailabilityAsync(plan, ProductionCalculatorService.MissingMode.Station);
            var rawA = plan.RawMaterials.Single(r => r.TypeId == Map.MinA);
            var rawB = plan.RawMaterials.Single(r => r.TypeId == Map.MinB);
            Check("availability by station: 100 of 175 Mineral A at the yard", rawA is { AvailabilityKnown: true, Available: 100, Missing: 75 }, $"{rawA.Available} {rawA.Missing}");
            Check("availability by station: no Mineral B at the yard", rawB is { Available: 0, Missing: 88 });
            Check("availability by station: the job row counts the yard", job.Materials.Single(m => m.MaterialTypeId == Map.MinA) is { AvailabilityKnown: true, Available: 100 });

            await calc.ApplyAvailabilityAsync(plan, ProductionCalculatorService.MissingMode.Assets);
            Check("availability anywhere: 600 Mineral A covers it", plan.RawMaterials.Single(r => r.TypeId == Map.MinA) is { Available: 600, Missing: 0 });
            Check("availability anywhere: 50 of 88 Mineral B", plan.RawMaterials.Single(r => r.TypeId == Map.MinB) is { Available: 50, Missing: 38 });

            // Reach limited to the hub: the yard's 100 no longer count.
            await calc.ApplyAvailabilityAsync(plan, ProductionCalculatorService.MissingMode.Assets,
                reach: new ProductionCalculatorService.AssetReach([Map.Hub], null));
            Check("availability in reach: only the hub's 500", plan.RawMaterials.Single(r => r.TypeId == Map.MinA) is { Available: 500, Missing: 0 });

            // An empty plan has nothing to look up.
            var empty = new ProductionPlan();
            await calc.ApplyAvailabilityAsync(empty, ProductionCalculatorService.MissingMode.Station);
            Check("availability: an empty plan stays empty", empty.RawMaterials.Count == 0);
        }

        // ═════ A frigate: a chain, at the catch-all ════════════════════════════════
        //
        // Frigate ×2 at ME10. Nobody assigned small ships, so it goes to the park's catch-all, the
        // Factory, where the component rig does not apply: factor 0.90 × 0.99 = 0.891.
        //   Component: 3 × 2 × 0.891 = 5.346 → 6, built: a job of 6 runs at 0.87318
        //     Mineral A 10 × 6 × 0.87318 = 52.39 → 53;  Mineral B 5 × 6 × 0.87318 = 26.20 → 27
        //   Mineral C: 100 × 2 × 0.891 = 178.2 → 179
        // Frigate job value: (3 × 200 + 100 × 2) × 2 = 1,600 → gross round(77.6) = 78, taxes 80.
        // Component job value: 100 × 6 = 600 → gross round(29.1) = 29, taxes 30.
        // Raw: 53 × 6 + 27 × 12 + 179 × 3 = 318 + 324 + 537 = 1,179. Jobs 158 + 59 = 217. Net 1,396.
        {
            await using var w = await newWorld(null);
            var calc = w.Get<ProductionCalculatorService>();
            var plan = await calc.CalculateAsync([Q(Map.Frig, 2)], Map.Park);
            var frig = JobOf(plan, Map.Frig);
            var part = JobOf(plan, Map.Part);

            Check("frigate: two jobs, the frigate first", plan.AllJobs.Count == 2 && plan.AllJobs[0].OutputTypeId == Map.Frig);
            Check("frigate: planned at the catch-all", frig is { StructureName: "Factory", IsFinalProduct: true } && Near(frig.RigBonusPct, 0) && Near(frig.CombinedFactor, 0.891));
            Check("frigate: warned that small ships are unassigned",
                  plan.Warnings.SingleOrDefault()?.Text == string.Format(IndustryText.WarnUnassignedPlannedIn, "Test Frigate", "small_ships", "Factory"),
                  string.Join("; ", plan.Warnings.Select(x => x.Text)));
            Check("frigate: 6 components, built not bought", MatOf(frig, Map.Part) == 6 && frig!.Materials.Single(m => m.MaterialTypeId == Map.Part).IsBought == false);
            Check("frigate: 179 Mineral C", MatOf(frig, Map.MinC) == 179);
            Check("frigate: a 6-run component job beneath it", part is { Runs: 6, IsFinalProduct: false } && frig!.ChildTypeIds.SequenceEqual([Map.Part]) && part.ParentTypeIds.SequenceEqual([Map.Frig]));
            Check("frigate: the component job's 53 and 27", MatOf(part, Map.MinA) == 53 && MatOf(part, Map.MinB) == 27, $"{MatOf(part, Map.MinA)} {MatOf(part, Map.MinB)}");
            Check("frigate: job costs 158 and 59", frig!.JobCost == 158m && part?.JobCost == 59m, $"{frig.JobCost} {part?.JobCost}");
            Check("frigate: raw 1,179", plan.TotalRawMaterialCost == 1_179m, Raw(plan));
            Check("frigate: net 1,396, 698 each", plan.NetCost == 1_396m && plan.FinalProducts.Single().UnitCost == 698m, $"{plan.NetCost}");
            Check("frigate: the component is an intermediate, none left over",
                  plan.Intermediates.SingleOrDefault() is { TypeId: Map.Part, QuantityNeeded: 6, QuantityProduced: 6, Leftover: 0 } && plan.Leftovers.Count == 0);
            Check("frigate: the component valued at market without a build cost", plan.Intermediates.Single().BuildUnitValue == 400m);

            // The longest chain is the component job and then the frigate's.
            await calc.ApplyDurationsAsync(plan, Map.Park);
            // Frigate: 3,600 × 0.8 × 0.68 × 0.85 (no rig for ships) = 1,664.64 s a run, 3,329.28 for two.
            // Component: 221.952 × 6 = 1,331.712.
            Check("frigate: durations", Near(frig.DurationSeconds ?? 0, 3_329.28, 1e-6) && Near(part!.DurationSeconds ?? 0, 1_331.712, 1e-6),
                  $"{frig.DurationSeconds} {part?.DurationSeconds}");
            Check("frigate: the chain is both, end to end", Near(plan.LongestChainSeconds, 3_329.28 + 1_331.712, 1e-6) && Near(plan.TotalJobSeconds, plan.LongestChainSeconds, 1e-6));

            // A print on hand at ME0: the component is costed at ME0 wherever it sits in the tree.
            //   Mineral A: 10 × 6 × (1.0 × 0.98 × 0.99) = 58.21 → 59.
            var ctx = await calc.LoadContextAsync(Map.Park);
            var me0 = calc.Calculate([Q(Map.Frig, 2)], ctx, meOverrides: new Dictionary<int, int> { [Map.Part] = 0 });
            Check("frigate: an ME override reaches the component", JobOf(me0, Map.Part) is { MeLevel: 0 } p0 && MatOf(p0, Map.MinA) == 59, $"{MatOf(JobOf(me0, Map.Part), Map.MinA)}");

            // A frigate and a navy hull share one component job: 3 × 0.891 = 2.673 → 3 for the
            // frigate, 4 × 0.99 = 3.96 → 4 for the navy hull (ME0), 7 runs in all, and the
            // materials worked out for the whole job: 10 × 7 × 0.87318 = 61.12 → 62 and
            // 5 × 7 × 0.87318 = 30.56 → 31. Each product carries its share, 3/7 and 4/7.
            var shared = calc.Calculate([Q(Map.Frig, 1), Q(Map.Navy, 1, me: 0)], ctx);
            var sharedPart = JobOf(shared, Map.Part);
            Check("shared: one component job of 7", sharedPart is { Runs: 7 } && MatOf(sharedPart, Map.MinA) == 62 && MatOf(sharedPart, Map.MinB) == 31,
                  $"{sharedPart?.Runs} {MatOf(sharedPart, Map.MinA)} {MatOf(sharedPart, Map.MinB)}");
            Check("shared: the two products' costs add up to the plan's", shared.FinalProducts.Count == 2
                  && Math.Abs(shared.FinalProducts.Sum(f => f.TotalCost) - shared.NetCost) < 0.0001m,
                  $"{shared.FinalProducts.Sum(f => f.TotalCost)} {shared.NetCost}");
            var frigShare = shared.FinalProducts.Single(f => f.TypeId == Map.Frig);
            // The frigate: Mineral C 100 × 0.891 = 89.1 → 90, 270 ISK, its own job
            // ((3 × 200 + 100 × 2) = 800 → round(38.8) = 39 + 40 = 79) and 3/7 of the component
            // job (62 × 6 + 31 × 12 = 744 materials; value 700 → round(33.95) = 34 + 35 = 69).
            Check("shared: the frigate carries 3/7 of the component job",
                  Math.Abs(frigShare.TotalCost - (270m + 79m + (744m + 69m) * 3m / 7m)) < 0.001m, $"{frigShare.TotalCost}");

            // The helpers the batch-add dialog uses.
            var direct = await calc.GetDirectMaterialsAsync(Map.PartPrint, 20, 10);
            Check("direct materials: ME10 straight off the print", direct.GetValueOrDefault(Map.MinA).Qty == 180 && direct.GetValueOrDefault(Map.MinB).Qty == 90
                                                                  && direct[Map.MinA].Name == "Test Mineral A");
            var simple = await calc.GetChainMaterialsAsync(Map.Frig, 2, 10, null);
            // Without a park, per run rounded and no bonuses: components ceil(2.7) = 3 a run × 2 = 6;
            // Mineral C 90 × 2 = 180; under the components ceil(9) × 6 = 54 and ceil(4.5) × 6 = 30.
            Check("chain materials without a park", simple.GetValueOrDefault(Map.MinA).Qty == 54 && simple.GetValueOrDefault(Map.MinB).Qty == 30
                                                    && simple.GetValueOrDefault(Map.MinC).Qty == 180 && !simple.ContainsKey(Map.Part),
                  string.Join(", ", simple.Select(kv => $"{kv.Key}×{kv.Value.Qty}")));
            var parked = await calc.GetChainMaterialsAsync(Map.Frig, 2, 10, Map.Park);
            Check("chain materials with the park are the plan's", parked.GetValueOrDefault(Map.MinA).Qty == 53 && parked.GetValueOrDefault(Map.MinC).Qty == 179);
        }

        // ═════ What the queue starts an item with ═════════════════════════════════
        {
            await using var w = await newWorld(null);
            var calc = w.Get<ProductionCalculatorService>();
            Check("queue defaults: a component, ME10, its own original", await calc.QueueDefaultsAsync(Map.Part) == (10, false));
            Check("queue defaults: a faction hull, ME0 and a copy", await calc.QueueDefaultsAsync(Map.Navy) == (0, true));
            Check("queue defaults: a T2 module, ME3 and an invented copy", await calc.QueueDefaultsAsync(Map.ModII) == (3, true));
            Check("queue defaults: a reaction, ME0 and no copy", await calc.QueueDefaultsAsync(Map.Polymer) == (0, false));
            Check("queue defaults: nothing builds it", await calc.QueueDefaultsAsync(Map.Junk) == (10, false));
            Check("default ME of a capital", await calc.GetDefaultMeAsync(Map.Dread) == 10);
            var built = await calc.BuildableNamesAsync([Map.Part, Map.MinA, Map.PartPrint, Map.Polymer, Map.Part]);
            Check("buildable: the component and the polymer, by name", built.Count == 2 && built[Map.Part] == "Test Component" && built[Map.Polymer] == "Test Polymer");

            var ctx = await calc.LoadContextAsync(Map.Park);
            Check("default ME from a context", ProductionCalculatorService.DefaultMe(ctx, Map.ModII) == 3
                                               && ProductionCalculatorService.DefaultMe(ctx, Map.Navy) == 0
                                               && ProductionCalculatorService.DefaultMe(ctx, Map.Junk) == 10);

            // Copy prices: the navy hull's copy is a contract million a run at ME0; the T2 module's
            // is its invention, worked out, with no contract.
            var copies = await calc.CopyRunPricesAsync();
            Check("copy prices: the faction copy's contract", copies.TryGetValue(Map.NavyPrint, out var navy) && navy == (null, 1_000_000m), $"{navy}");
            Check("copy prices: the invented copy is priced by invention", copies.TryGetValue(Map.ModIIPrint, out var mod) && mod.Build > 0 && mod.Contract is null, $"{mod}");
            Check("copy prices: originals have none", !copies.ContainsKey(Map.PartPrint));
            var some = await calc.CopyRunPricesAsync([Map.NavyPrint]);
            Check("copy prices: only the ones asked for", some.Keys.SequenceEqual([Map.NavyPrint]));
        }

        // ═════ A faction hull, built off a bought copy ═════════════════════════════
        //
        // Navy Frigate ×1, ME0 (no original exists), catch-all: factor 1.0 × 0.99.
        //   Components 4 × 0.99 = 3.96 → 4;  Mineral C 200 × 0.99 = 198.
        // The copy: one run, at the contract's best per run (1,000,000; the 30-day average of
        // 900,000 is not undercut by half), bought.
        {
            await using var w = await newWorld(null);
            var calc = w.Get<ProductionCalculatorService>();
            var plan = await calc.CalculateAsync([Q(Map.Navy, 1, me: 0)], Map.Park);
            var navy = JobOf(plan, Map.Navy);
            var copy = navy?.Materials.SingleOrDefault(m => m.MaterialTypeId == Map.NavyPrint);
            Check("navy: 4 components and 198 Mineral C", MatOf(navy, Map.Part) == 4 && MatOf(navy, Map.MinC) == 198);
            Check("navy: one run of a bought copy at a million", copy is { TotalQty: 1, IsBought: true, UnitPrice: 1_000_000m }, $"{copy?.UnitPrice}");
            Check("navy: the copy is on the shopping list as a copy",
                  plan.RawMaterials.SingleOrDefault(r => r.TypeId == Map.NavyPrint) is { Quantity: 1, Print: PrintKind.Copy, TotalCost: 1_000_000m });
            Check("navy: no pricing warning for a live contract", plan.PricingWarnings.Count == 0);

            // On the calculator screen the box decides: unticked, the copy is left out and said so.
            var without = await calc.CalculateAsync([Q(Map.Navy, 1, me: 0)], Map.Park, includeBpcCost: false, bpcFollowsToggle: true);
            Check("navy: copy left out at the user's word", RawOf(without, Map.NavyPrint) == 0
                  && without.SkippedBpcs.SingleOrDefault()?.Text == string.Format(IndustryText.BpcCostLeftOut, "Test Navy Frigate Blueprint"));
            var with = await calc.CalculateAsync([Q(Map.Navy, 1, me: 0)], Map.Park, includeBpcCost: true, bpcFollowsToggle: true);
            Check("navy: and in when ticked", RawOf(with, Map.NavyPrint) == 1 && with.SkippedBpcs.Count == 0);
            // A BPO item asked for with the box ticked pays for a copy run too, at no recorded price.
            var partCopy = await calc.CalculateAsync([Q(Map.Part, 1)], Map.Park, includeBpcCost: true);
            Check("part with copy cost: a copy line, and a note that it was never priced",
                  RawOf(partCopy, Map.PartPrint) == 1 && partCopy.PricingWarnings.SingleOrDefault()?.Text == string.Format(IndustryText.BpcPriceNeverSeen, "Test Component Blueprint"));
        }

        // A copy only ever seen on an ended contract: priced at the last one, and said to be stale.
        {
            var seen = new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
            await using var w = await newWorld(s =>
            {
                s.Db.ContractBpcPrices.RemoveRange(s.Db.ContractBpcPrices);
                s.Db.ContractBpcPrices.Add(new ContractBpcPrice { TypeId = Map.NavyPrint, Me = 0, LastPerRun = 800_000m, LastSeenAt = seen, UpdatedAt = seen });
            });
            var plan = await w.Get<ProductionCalculatorService>().CalculateAsync([Q(Map.Navy, 1, me: 0)], Map.Park);
            Check("stale copy: priced at its last contract", plan.RawMaterials.Single(r => r.TypeId == Map.NavyPrint).UnitPrice == 800_000m);
            Check("stale copy: and said to be", plan.PricingWarnings.SingleOrDefault()?.Text
                  == string.Format(IndustryText.BpcPriceStale, "Test Navy Frigate Blueprint", 800_000m, seen.UtcDateTime),
                  string.Join("; ", plan.PricingWarnings.Select(x => x.Text)));
        }

        // ═════ Overrides ═════════════════════════════════════════════════════════
        //
        // The component pinned at a build cost of 250: a leaf, bought at that, no job beneath the
        // frigate. Mineral C pinned at a market value of 4. Frigate ×2: 6 × 250 + 179 × 4 = 2,216.
        {
            await using var w = await newWorld(s => { s.Override(Map.Part, build: 250m); s.Override(Map.MinC, market: 4m); });
            var calc = w.Get<ProductionCalculatorService>();
            var plan = await calc.CalculateAsync([Q(Map.Frig, 2)], Map.Park);
            Check("override: the pinned component is not built", JobOf(plan, Map.Part) is null && plan.AllJobs.Count == 1);
            Check("override: bought at its pinned cost", plan.RawMaterials.SingleOrDefault(r => r.TypeId == Map.Part) is { Quantity: 6, UnitPrice: 250m });
            Check("override: Mineral C at its pinned price", plan.RawMaterials.Single(r => r.TypeId == Map.MinC).UnitPrice == 4m);
            Check("override: raw 2,216", plan.TotalRawMaterialCost == 2_216m, Raw(plan));
            // A requested product's own build pin does not stop it being built.
            var own = await calc.CalculateAsync([Q(Map.Part, 1)], Map.Park);
            Check("override: a requested product is still built", JobOf(own, Map.Part) is not null);
        }

        // ═════ Another yard: an item exception, low security ════════════════════════
        //
        // The component made at the low-security Factory instead: the rig's 2% × 1.9 = 3.8%, no
        // tax, a 0.10 index. Factor 0.90 × 0.962 × 0.99 = 0.857142.
        //   Mineral A 10 × 20 × 0.857142 = 171.43 → 172;  Mineral B 85.71 → 86
        //   gross round(2,000 × 0.10 × 0.97) = 194, taxes round(2,000 × 0.04) = 80.
        {
            await using var w = await newWorld(s =>
                s.Db.IndyItemExceptions.Add(new IndyItemException { Id = 1, ParkId = Map.Park, TypeId = Map.Part, TypeName = "Test Component", StructureId = Map.LowFactory }));
            var plan = await w.Get<ProductionCalculatorService>().CalculateAsync([Q(Map.Part, 20)], Map.Park);
            var job  = JobOf(plan, Map.Part);
            Check("low yard: the exception wins", job is { StructureName: "Low Factory", StationId: Map.LowYard, SolarSystemId: Map.SysLow });
            Check("low yard: the rig counts 1.9 times", job is not null && Near(job.RigBonusPct, 3.8) && Near(job.CombinedFactor, 0.857142));
            Check("low yard: 172 and 86", MatOf(job, Map.MinA) == 172 && MatOf(job, Map.MinB) == 86, $"{MatOf(job, Map.MinA)} {MatOf(job, Map.MinB)}");
            Check("low yard: 194 + 80", job is { JobGross: 194m, JobCost: 274m }, $"{job?.JobGross} {job?.JobCost}");
        }

        // ═════ A reaction ═══════════════════════════════════════════════════════
        //
        // Polymer ×300 (asked for at ME10, which a formula cannot have): 200 a run, so 2 runs and
        // 100 over. Reactions take no ME and the Athanor
        // has no material role bonus: 200 Mineral A and 200 Mineral B.
        // Value (100 × 5 + 100 × 10) × 2 = 3,000: gross round(3,000 × 0.02 × 0.97) = 58,
        // taxes 3,000 × 4% = 120. Raw 200 × 6 + 200 × 12 = 3,600. Net 3,778 for 400.
        {
            await using var w = await newWorld(null);
            var calc = w.Get<ProductionCalculatorService>();
            var plan = await calc.CalculateAsync([Q(Map.Polymer, 300, me: 10)], Map.Park);
            var job  = JobOf(plan, Map.Polymer);
            Check("reaction: two runs at the refinery", job is { Runs: 2, IsReaction: true, Kind: PlanJobKind.Reaction, MeLevel: 0, StructureName: "Refinery" },
                  $"{job?.Runs} {job?.MeLevel} {job?.StructureName}");
            Check("reaction: 200 of each, no ME", MatOf(job, Map.MinA) == 200 && MatOf(job, Map.MinB) == 200 && Near(job!.CombinedFactor, 1.0));
            Check("reaction: 58 + 120", job is { JobGross: 58m, JobCost: 178m } && job.CostIndexActivity == "reaction", $"{job?.JobGross} {job?.JobCost}");
            var fp = plan.FinalProducts.Single();
            Check("reaction: 400 made for 3,778", fp is { QuantityProduced: 400, TotalCost: 3_778m, UnitCost: 9.445m }, $"{fp.TotalCost}");
            // The plan's net takes the 100 spare back off at the unit cost: 3,778 − 944.5.
            Check("reaction: net of the spare 100", plan.TotalLeftoverValue == 944.5m && plan.NetCost == 2_833.5m, $"{plan.TotalLeftoverValue} {plan.NetCost}");
            Check("reaction: the 100 over is a leftover of the product",
                  plan.Leftovers.SingleOrDefault() is { TypeId: Map.Polymer, Quantity: 100 } l && l.Source == IndustryText.SourceFinalProduct && l.UnitPrice == 3_778m / 400m);
        }

        // ═════ A T2 module, invented ═══════════════════════════════════════════════
        //
        // Module II ×100 with invention costed. At all-V skills the chance is
        // 0.34 × (1 + 5/40 + 5/30) = 0.439167; a hundred runs is ten successes (ten runs a copy),
        // so ceil(10 / 0.439167) = 23 attempts, 46 datacores, and a copy job of 23 runs off the
        // original.
        // Fees, 2% of the value made per run: the invention at Module II's value (150 + 5 × 10 =
        // 200) × 0.02 × 23 = 92 → round(92 × 0.04 index) = 4 + round(92 × 4% SCC) = 4 → 8; the copy
        // at Module I's (20 × 5 = 100) × 0.02 × 23 = 46 → round(1.38) = 1 + round(1.84) = 2 → 3.
        {
            await using var w = await newWorld(null);
            var calc = w.Get<ProductionCalculatorService>();
            var plan = await calc.CalculateAsync([Q(Map.ModII, 100, me: 2)], Map.Park, inventionCost: true);
            var inv  = JobOf(plan, Map.ModIIPrint);
            var copy = JobOf(plan, Map.ModIPrint);
            var t2   = JobOf(plan, Map.ModII);
            Check("invention: an invention job of 23 attempts", inv is { Kind: PlanJobKind.Invention, Runs: 23, QuantityPerRun: 10, StructureName: "Lab" },
                  $"{inv?.Kind} {inv?.Runs} {inv?.QuantityPerRun} {inv?.StructureName}");
            Check("invention: the chance", inv?.Invention is { } pi && Near(pi.Chance, 0.34 * (1 + 5 / 40.0 + 5 / 30.0)), $"{inv?.Invention?.Chance}");
            Check("invention: 46 datacores", MatOf(inv, Map.Datacore) == 46 && RawOf(plan, Map.Datacore) == 46);
            Check("invention: 23 runs copied off the original", copy is { Kind: PlanJobKind.Copying, Runs: 23 } && MatOf(inv, Map.ModIPrint) == 23);
            Check("invention: the T2 job takes the invented copy, not bought",
                  t2?.Materials.SingleOrDefault(m => m.MaterialTypeId == Map.ModIIPrint) is { TotalQty: 100, IsBought: false });
            Check("invention: the T1 module built beneath it", JobOf(plan, Map.ModI) is { Runs: 100 });
            Check("invention: fees 8 and 3", inv is { JobCost: 8m, JobGross: 4m, CostIndexActivity: "invention" } && copy is { JobCost: 3m, CostIndexActivity: "copying" },
                  $"{inv?.JobCost} {copy?.JobCost}");
            Check("invention: the spare runs are a leftover copy", plan.Intermediates.Any(i => i.TypeId == Map.ModIIPrint && i.Print == PrintKind.Copy));
            await calc.ApplyDurationsAsync(plan, Map.Park);
            Check("invention: science durations from the lab", inv!.DurationSeconds > 0 && copy!.DurationSeconds > 0, $"{inv?.DurationSeconds} {copy?.DurationSeconds}");

            // Without invention costed, the copy is free and no science job is planned.
            var plain = await calc.CalculateAsync([Q(Map.ModII, 100, me: 2)], Map.Park);
            Check("invention off: no science jobs", plain.AllJobs.All(j => j.Kind is PlanJobKind.Manufacturing));
        }

        // ═════ A capital, and recipes that go wrong ════════════════════════════════
        {
            await using var w = await newWorld(null);
            var calc = w.Get<ProductionCalculatorService>();
            // Capital ships are listed with no structure: the catch-all, and no warning, since the
            // category is known. Components ceil(50 × 0.891) = 45; Polymer ceil(10 × 0.891) = 9, so
            // one reaction run of 200 and 191 over — with no price, worth nothing.
            var plan = await calc.CalculateAsync([Q(Map.Dread, 1)], Map.Park);
            Check("capital: at the catch-all, no warning", JobOf(plan, Map.Dread)?.StructureName == "Factory" && plan.Warnings.Count == 0,
                  string.Join("; ", plan.Warnings.Select(x => x.Text)));
            Check("capital: 45 components, 9 polymer", MatOf(JobOf(plan, Map.Dread), Map.Part) == 45 && MatOf(JobOf(plan, Map.Dread), Map.Polymer) == 9);
            Check("capital: 191 polymer left, at no value",
                  plan.Leftovers.SingleOrDefault(l => l.TypeId == Map.Polymer) is { Quantity: 191, TotalValue: 0m } l && l.Source == IndustryText.SourceIntermediate);

            // A print that needs its own product: bought as a material, never recursed into.
            var silo = await calc.CalculateAsync([Q(Map.Silo, 1)], Map.Park);
            Check("self-making: one job, its own product bought", silo.AllJobs.Count == 1 && RawOf(silo, Map.Silo) == 1 && RawOf(silo, Map.MinA) == 891,
                  Raw(silo));
            // A starbase structure is equipment to the rigs, and nobody assigned equipment.
            Check("self-making: unassigned, planned at the catch-all",
                  silo.Warnings.SingleOrDefault()?.Text == string.Format(IndustryText.WarnUnassignedPlannedIn, "Test Silo", "modules_equipment", "Factory"));

            // Something no blueprint makes is a raw material, at no price.
            var junk = await calc.CalculateAsync([Q(Map.Junk, 5)], Map.Park);
            Check("raw: nothing builds it", junk.AllJobs.Count == 0 && RawOf(junk, Map.Junk) == 5 && junk.NetCost == 0m && junk.RootTypeIds.Count == 0);
        }

        // ═════ No catch-all ══════════════════════════════════════════════════════
        {
            await using var w = await newWorld(s => s.Db.IndyParks.Single().DefaultStructureId = null);
            var plan = await w.Get<ProductionCalculatorService>().CalculateAsync([Q(Map.Frig, 1), Q(Map.Silo, 1)], Map.Park);
            Check("no catch-all: the frigate planned nowhere, said so",
                  plan.Warnings.Any(x => x.Text == string.Format(IndustryText.WarnUnassignedUnplanned, "Test Frigate", "small_ships"))
                  && plan.Warnings.Any(x => x.Text == string.Format(IndustryText.WarnUnassignedUnplanned, "Test Silo", "modules_equipment")),
                  string.Join("; ", plan.Warnings.Select(x => x.Text)));
            var frig = JobOf(plan, Map.Frig);
            // Only the SCC surcharge is left: (3 × 200 + 100 × 2) × 4% = 32.
            Check("no catch-all: no structure, no index, no tax", frig is { Structure: null, StationId: null, JobGross: 0m, JobCost: 32m, StructureName: "" },
                  $"{frig?.JobGross} {frig?.JobCost}");

            // Availability: an unlinked job's materials are unknown, never guessed.
            await w.Get<ProductionCalculatorService>().ApplyAvailabilityAsync(plan, ProductionCalculatorService.MissingMode.Station);
            Check("no catch-all: availability unknown", plan.RawMaterials.Single(r => r.TypeId == Map.MinC) is { AvailabilityKnown: false, Missing: 0 }
                  && frig!.Materials.All(m => !m.AvailabilityKnown));
        }

        // ═════ Missing prices: build cost × the markup ═════════════════════════════
        {
            await using var w = await newWorld(s =>
            {
                s.Db.MarketItemPrices.RemoveRange(s.Db.MarketItemPrices.Where(p => p.TypeId == Map.MinC));
                s.Db.BuildCosts.Add(new BuildCost { TypeId = Map.MinC, TypeName = "Test Mineral C", TotalCost = 2m, UpdatedAt = DateTime.UtcNow });
                s.Db.AcquisitionCosts.Add(new AcquisitionCost { TypeId = Map.MinA, UnitCost = 5.5, Units = 100, TotalCost = 550, Purchases = 1, Days = 30, UpdatedAt = DateTimeOffset.UtcNow });
            });
            var calc = w.Get<ProductionCalculatorService>();
            var plan = await calc.CalculateAsync([Q(Map.Frig, 2)], Map.Park);
            // No market price for Mineral C: its build cost of 2 × the 10% markup = 2.2.
            Check("missing price: build cost plus markup", plan.RawMaterials.Single(r => r.TypeId == Map.MinC).UnitPrice == 2.2m,
                  $"{plan.RawMaterials.Single(r => r.TypeId == Map.MinC).UnitPrice}");
            var paid = await calc.CalculateAsync([Q(Map.Frig, 2)], Map.Park, acquisitionCost: true);
            Check("acquisition cost: Mineral A at what we paid", paid.RawMaterials.Single(r => r.TypeId == Map.MinA).UnitPrice == 5.5m
                  && paid.RawMaterials.Single(r => r.TypeId == Map.MinB).UnitPrice == 12m);
        }
    }
}
