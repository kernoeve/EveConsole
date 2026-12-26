using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static Checks;

/// <summary>
/// A production plan with choices of its own: with none it is the plan the calculator always made; each choice changes what it should, all
/// the way down; prices typed in and locked; the skills of a character; an item nothing builds any more; and two plans side by side.
/// The figures without choices are worked out in <see cref="CalculatorChecks"/>.
/// </summary>
static class PlanChecks
{
    private const ProductionCalculatorService.MissingMode AtStation = ProductionCalculatorService.MissingMode.Station;

    static PlanItem Q(int typeId, int qty, int me = 10, string name = "") => new(typeId, name, qty, me);
    static PlanContent Plan(PlanChoices? choices, params PlanItem[] items) => new() { Items = [.. items], IncludeCopies = true, Choices = choices ?? new() };
    static PlanJob? JobOf(ProductionPlan p, int typeId) => p.AllJobs.FirstOrDefault(j => j.OutputTypeId == typeId);
    static long MatOf(PlanJob? j, int typeId) => j?.Materials.Where(m => m.MaterialTypeId == typeId).Sum(m => m.TotalQty) ?? -1;
    static PlanRawMaterial? RawOf(ProductionPlan p, int typeId) => p.RawMaterials.SingleOrDefault(r => r.TypeId == typeId);
    static PlanComponent? PartOf(PlannedPlan p, int typeId) => p.Components.SingleOrDefault(c => c.TypeId == typeId);

    /// <summary>Everything a plan comes to, to hold two against each other.</summary>
    static string Figures(ProductionPlan p) => string.Join(" | ",
        $"{p.NetCost} {p.TotalMarketValue} {p.TotalJobCost} {p.TotalLeftoverValue} {p.TotalJobSeconds:F3} {p.LongestChainSeconds:F3}",
        string.Join(",", p.AllJobs.OrderBy(j => j.OutputTypeId).Select(j => $"{j.OutputTypeId}:{j.Runs}:{j.MeLevel}:{j.JobCost}")),
        string.Join(",", p.RawMaterials.OrderBy(r => r.TypeId).Select(r => $"{r.TypeId}:{r.Quantity}:{r.UnitPrice}:{r.Missing}")),
        string.Join(",", p.Leftovers.OrderBy(l => l.TypeId).Select(l => $"{l.TypeId}:{l.Quantity}:{l.TotalValue}")));

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await NoChoicesAsync(newWorld);
        await BuildOrBuyAsync(newWorld);
        await MeAsync(newWorld);
        await DecryptorAsync(newWorld);
        await PricesAsync(newWorld);
        await TimesAsync(newWorld);
        await RestAsync(newWorld);
    }

    static async Task NoChoicesAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s => { s.Asset(Map.Yard, Map.MinA, 100); s.Print(Map.Yard, Map.PartPrint, original: true, me: 4, te: 6); });
        var (calc, planner) = (w.Get<ProductionCalculatorService>(), w.Get<ProductionPlanner>());
        PlanItem[] items = [Q(Map.Frig, 2), Q(Map.Navy, 1, 0), Q(Map.ModII, 100, 2), Q(Map.Dread, 1), Q(Map.Polymer, 300, 0)];
        foreach (var copies in new[] { true, false })
        {
            var asBefore = await calc.CalculateAsync([.. items.Select(i => new ProductionQueueEntry { TypeId = i.TypeId, Quantity = i.Quantity, MeLevel = i.Me })],
                                                     Map.Park, copies, bpcFollowsToggle: true, inventionCost: true);
            await calc.ApplyAvailabilityAsync(asBefore, AtStation);
            await calc.ApplyDurationsAsync(asBefore, Map.Park);
            var now = await planner.PlanAsync(Plan(null, items) with { IncludeCopies = copies }, Map.Park, AtStation);
            Check($"no choices, copies {copies}: the same plan as ever", Figures(now.Plan) == Figures(asBefore), $"\n    {Figures(now.Plan)}\n    {Figures(asBefore)}");
            Check($"no choices, copies {copies}: nothing unused, nothing left out", now is { Unused: 0, CantBuild.Count: 0 });
        }
    }

    // Frigate ×2: 6 components and 179 Mineral C, job 158. Built, the components cost 642 in minerals and a job of 59: 701 for six.
    // Bought: 6 × 400 + 179 × 3 = 2,937, and 158: 3,095.
    static async Task BuildOrBuyAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(null);
        var planner = w.Get<ProductionPlanner>();
        var built   = await planner.PlanAsync(Plan(null, Q(Map.Frig, 2)) with { IncludeCopies = false }, Map.Park, AtStation);
        var part    = PartOf(built, Map.Part);
        Check("build or buy: the component's two costs", part is { IsBuilt: true, IsProduct: false, Needed: 6, BuyUnit: 400m, HasMe: true, IsInvented: false } && Math.Abs(part.BuildUnit - 701m / 6) < 0.0001m,
              $"{part?.BuyUnit} {part?.BuildUnit}");
        Check("build or buy: the product is listed, as built", PartOf(built, Map.Frig) is { IsProduct: true, IsBuilt: true, BuyUnit: 50_000m, BuildUnit: 698m });
        Check("build or buy: a mineral is no component", PartOf(built, Map.MinC) is null);

        var buy    = new PlanChoices { Build = { [Map.Part] = false } };
        var bought = await planner.PlanAsync(Plan(buy, Q(Map.Frig, 2)) with { IncludeCopies = false }, Map.Park, AtStation);
        Check("bought: no component job, and nothing beneath it", bought.Plan.AllJobs.Count == 1 && RawOf(bought.Plan, Map.MinA) is null);
        Check("bought: 6 at 400, net 3,095", RawOf(bought.Plan, Map.Part) is { Quantity: 6, UnitPrice: 400m } && bought.Plan.NetCost == 3_095m, $"{bought.Plan.NetCost}");
        Check("bought: its build cost still known", PartOf(bought, Map.Part) is { IsBuilt: false } p && p.BuildUnit == part!.BuildUnit, $"{PartOf(bought, Map.Part)?.BuildUnit}");
        Check("bought: the profit moves by the difference", built.Plan.TotalProfit - bought.Plan.TotalProfit == 3_095m - 1_396m);

        // One component under two products: one choice for the whole plan. A product queued itself is always built.
        var shared = await planner.PlanAsync(Plan(buy, Q(Map.Frig, 1), Q(Map.Navy, 1, 0)) with { IncludeCopies = false }, Map.Park, AtStation);
        Check("shared: all seven bought in one line", RawOf(shared.Plan, Map.Part) is { Quantity: 7 } && JobOf(shared.Plan, Map.Part) is null && PartOf(shared, Map.Part) is { Needed: 7 });
        var queued = await planner.PlanAsync(Plan(buy, Q(Map.Part, 5)) with { IncludeCopies = false }, Map.Park, AtStation);
        Check("a queued item is built whatever was chosen", JobOf(queued.Plan, Map.Part) is { Runs: 5 });
        Check("a choice for something not in the plan is counted", (await planner.PlanAsync(Plan(buy, Q(Map.Polymer, 200, 0)), Map.Park, AtStation)).Unused == 1);
        Check("all bought: only what is queued is built", ProductionPlanner.AllBought(Plan(null, Q(Map.Frig, 2)), built).Choices.Build is { Count: 1 } all && !all[Map.Part]);

        // Pinned at a build cost in Price Overrides, so bought at that by the settings: the plan's own word goes before it.
        await using var pinned = await newWorld(s => s.Override(Map.Part, build: 250m));
        var over = await pinned.Get<ProductionPlanner>().PlanAsync(Plan(new PlanChoices { Build = { [Map.Part] = true } }, Q(Map.Frig, 2)) with { IncludeCopies = false }, Map.Park, AtStation);
        Check("built though pinned: the usual plan", over.Plan.NetCost == 1_396m && JobOf(over.Plan, Map.Part) is not null, $"{over.Plan.NetCost}");
    }

    static async Task MeAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s =>
        {
            s.Print(Map.Yard, Map.PartPrint, original: false, me: 6, te: 12);
            s.Print(Map.Yard, Map.PartPrint, original: true, me: 8, te: 10);
            s.Print(Map.Yard, Map.FrigPrint, original: true, me: 5, te: 0);
        });
        var planner = w.Get<ProductionPlanner>();
        async Task<PlannedPlan> With(PlanChoices c) => await planner.PlanAsync(Plan(c, Q(Map.Frig, 2)) with { IncludeCopies = false }, Map.Park, AtStation);

        var typed = await With(new PlanChoices { Me = { [Map.Part] = 0 } });
        Check("ME typed in: the component at ME0, 59 Mineral A", JobOf(typed.Plan, Map.Part) is { MeLevel: 0 } p && MatOf(p, Map.MinA) == 59 && PartOf(typed, Map.Part) is { Me: 0, MeIsOwned: false });
        var owned = await With(new PlanChoices { OwnedMe = true });
        // 10 × 6 × 0.92 × 0.98 × 0.99 = 53.55 → 54.
        Check("ME from the best print owned: 8", JobOf(owned.Plan, Map.Part) is { MeLevel: 8 } o && MatOf(o, Map.MinA) == 54 && PartOf(owned, Map.Part) is { Me: 8, MeIsOwned: true },
              $"{JobOf(owned.Plan, Map.Part)?.MeLevel} {MatOf(JobOf(owned.Plan, Map.Part), Map.MinA)}");
        Check("the product keeps the queue's ME", JobOf(owned.Plan, Map.Frig) is { MeLevel: 10 });
        Check("typed goes before owned", JobOf((await With(new PlanChoices { OwnedMe = true, Me = { [Map.Part] = 3 } })).Plan, Map.Part) is { MeLevel: 3 });
        var formula = await planner.PlanAsync(Plan(new PlanChoices { Me = { [Map.Polymer] = 10 } }, Q(Map.Dread, 1)), Map.Park, AtStation);
        Check("a reaction takes no ME", JobOf(formula.Plan, Map.Polymer) is { MeLevel: 0 } && PartOf(formula, Map.Polymer) is { HasMe: false }, $"{JobOf(formula.Plan, Map.Polymer)?.MeLevel}");
    }

    // Module II ×100. With the decryptor: chance × 1.9 = 0.834417, 11 runs a success at ME4, so ten successes in ceil(11.98) = 12 attempts.
    static async Task DecryptorAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s => s.Db.HoboBlueprintActivities.Add(new HoboBlueprintActivity { TypeId = Map.ModIIPrint, Activity = "manufacturing", Time = 1_200 }));
        var planner = w.Get<ProductionPlanner>();
        var choice  = new PlanChoices { Decryptors = { [Map.ModII] = Map.Decryptor } };
        var plan    = await planner.PlanAsync(Plan(choice, Q(Map.ModII, 100, 4)), Map.Park, AtStation);
        var inv     = JobOf(plan.Plan, Map.ModIIPrint);
        Check("decryptor: 12 attempts of 11 runs", inv is { Runs: 12, QuantityPerRun: 11 }, $"{inv?.Runs} {inv?.QuantityPerRun}");
        Check("decryptor: 12 of them and 24 datacores to buy", RawOf(plan.Plan, Map.Decryptor)?.Quantity == 12 && RawOf(plan.Plan, Map.Datacore)?.Quantity == 24);
        Check("decryptor: named on the component", PartOf(plan, Map.ModII) is { IsInvented: true, DecryptorId: Map.Decryptor } && plan.DecryptorNames[Map.Decryptor] == "Test Accelerant Decryptor");
        var none = await planner.PlanAsync(Plan(new PlanChoices { Decryptors = { [Map.ModII] = 0 } }, Q(Map.ModII, 100, 2)), Map.Park, AtStation);
        Check("no decryptor, chosen: 23 attempts", JobOf(none.Plan, Map.ModIIPrint) is { Runs: 23 } && PartOf(none, Map.ModII) is { DecryptorId: 0 });

        var table = await planner.CompareDecryptorsAsync(Plan(null, Q(Map.ModII, 100, 2)), Map.Park, Map.ModII, 100);
        var with  = table.SingleOrDefault(d => d.TypeId == Map.Decryptor);
        var bare  = table.SingleOrDefault(d => d.TypeId == 0);
        Check("comparison: both, with what each leaves the copy at", table.Count == 2 && with is { Runs: 11, Me: 4, Te: 14 } && bare is { Runs: 10, Me: 2, Te: 4 } && Math.Abs(with.Chance / bare.Chance - 1.9) < 1e-9,
              string.Join("; ", table.Select(d => $"{d.TypeId} {d.Runs} {d.Me} {d.Te} {d.Chance}")));
        Check("comparison: the costs are the plan's own", with!.UnitCost == plan.Plan.FinalProducts[0].UnitCost && bare!.UnitCost == none.Plan.FinalProducts[0].UnitCost,
              $"{with.UnitCost} {plan.Plan.FinalProducts[0].UnitCost} {bare?.UnitCost} {none.Plan.FinalProducts[0].UnitCost}");
        Check("comparison: an hourly figure, the best first", table.All(d => d.ProfitPerHour is not null) && table[0].ProfitPerHour >= table[1].ProfitPerHour);
        Check("comparison: nothing for an item not invented", (await planner.CompareDecryptorsAsync(Plan(null, Q(Map.Frig, 1)), Map.Park, Map.Frig, 1)).Count == 0);
    }

    static async Task PricesAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(null);
        var planner = w.Get<ProductionPlanner>();
        async Task<PlannedPlan> With(PlanChoices c) => await planner.PlanAsync(Plan(c, Q(Map.Frig, 2)) with { IncludeCopies = false }, Map.Park, AtStation);

        var usual = await With(new PlanChoices());
        Check("prices: from the market", usual.Plan.RawMaterials.All(r => r.PriceFrom == PriceFrom.Market));
        var paid = await With(new PlanChoices { Paid = { [Map.MinC] = 10m } });
        Check("typed in: Mineral C at 10, net 2,649", RawOf(paid.Plan, Map.MinC) is { UnitPrice: 10m, PriceFrom: PriceFrom.Typed } && paid.Plan.NetCost == 2_649m, $"{paid.Plan.NetCost}");
        Check("typed in: marked on the job that uses it", JobOf(paid.Plan, Map.Frig)!.Materials.Single(m => m.MaterialTypeId == Map.MinC).Source == $"{IndustryText.SourceBuy} · {IndustryText.PriceFromTyped}");
        Check("typed in: the price under it is kept", paid.Plan.Prices[Map.MinC].In == 3m);

        // Locked, and then every price doubles.
        var locked = new PlanChoices { Locked = usual.Plan.Prices, LockedAt = DateTimeOffset.UtcNow };
        await using (var db = w.Factory.CreateDbContext())
            await db.MarketItemPrices.ExecuteUpdateAsync(s => s.SetProperty(p => p.SellPrice, p => p.SellPrice * 2));
        var later = await With(new PlanChoices());
        var held  = await With(locked);
        Check("locked: the market has moved", later.Plan.NetCost > usual.Plan.NetCost && later.Plan.TotalMarketValue == 2 * usual.Plan.TotalMarketValue);
        Check("locked: the plan has not", held.Plan.NetCost == usual.Plan.NetCost && held.Plan.TotalMarketValue == usual.Plan.TotalMarketValue, $"{held.Plan.NetCost} {held.Plan.TotalMarketValue}");
        Check("locked: marked everywhere", held.Plan.RawMaterials.All(r => r.PriceFrom == PriceFrom.Locked));
        Check("locked: a choice made since is at that day's prices", (await With(locked with { Build = new() { [Map.Part] = false } })).Plan.NetCost == 3_095m);
        Check("locked: a typed price goes before it", RawOf((await With(locked with { Paid = new() { [Map.MinC] = 10m } })).Plan, Map.MinC) is { UnitPrice: 10m, PriceFrom: PriceFrom.Typed });
        var more = await planner.PlanAsync(Plan(locked, Q(Map.Frig, 2), Q(Map.ModI, 1)) with { IncludeCopies = false }, Map.Park, AtStation);
        Check("locked: an item added since is at today's", more.Plan.FinalProducts.Single(f => f.TypeId == Map.ModI).MarketUnitPrice == 1_800m);
    }

    // Component ×20. No skills: 600 × 0.90 (TE10) × 0.85 × 0.80 (rig) = 367.2 s a run. All V and TE20: 221.952.
    static async Task TimesAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s => { s.Print(Map.Yard, Map.PartPrint, original: true, me: 10, te: 10); s.Skill(Map.PilotB, 3380, 5); });
        var planner = w.Get<ProductionPlanner>();
        async Task<double> Seconds(long? who) =>
            (await planner.PlanAsync(Plan(new PlanChoices { TimesFor = who }, Q(Map.Part, 20)) with { IncludeCopies = false }, Map.Park, AtStation)).Plan.TotalJobSeconds;
        Check("times: all V, as ever", Math.Abs(await Seconds(null) - 4_439.04) < 1e-6);
        var (a, b) = (await Seconds(Map.PilotA), await Seconds(Map.PilotB));
        Check("times: a pilot with no skills, on the print owned", Math.Abs(a - 7_344) < 1e-6, $"{a}");
        Check("times: Industry V takes a fifth off", Math.Abs(b - 7_344 * 0.8) < 1e-6, $"{b}");
        Check("times: the characters to pick from", (await planner.CharactersAsync()).Select(c => c.Label).SequenceEqual(["Pilot A", "Pilot B"]));
    }

    static async Task RestAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s => s.Asset(Map.Yard, Map.MinA, 20));
        var planner = w.Get<ProductionPlanner>();
        var plan = await planner.PlanAsync(Plan(null, Q(Map.Frig, 2)) with { IncludeCopies = false }, Map.Park, AtStation);
        // 33 Mineral A × 6 + 27 × 12 + 179 × 3.
        Check("cash still needed: what is missing alone", plan.Plan is { CashNeeded: 1_059m, CashIsUpperBound: false }, $"{plan.Plan.CashNeeded}");

        var gone = await planner.PlanAsync(Plan(null, Q(Map.Frig, 2), Q(Map.Junk, 1, name: "Test Junk"), Q(999_999_999, 1, name: "Something gone")) with { IncludeCopies = false }, Map.Park, AtStation);
        Check("nothing builds it any more: listed, and left out", gone.CantBuild.SequenceEqual(["Test Junk", "Something gone"]) && gone.Plan.NetCost == plan.Plan.NetCost);
        var only = await planner.PlanAsync(Plan(null, Q(Map.Junk, 1, name: "Test Junk")), Map.Park, AtStation);
        Check("nothing left to build: an empty plan", only is { CantBuild.Count: 1, Components.Count: 0, Plan.NetCost: 0m });

        var selling = await planner.PlanAsync(Plan(null, Q(Map.Frig, 2)) with { IncludeCopies = false, SalesTaxPct = 4, FeePct = 1 }, Map.Park, AtStation);
        Check("what selling takes comes off the profit", selling.Plan.TotalProfit == 100_000m * 0.95m - 1_396m, $"{selling.Plan.TotalProfit}");

        var bought = await planner.PlanAsync(ProductionPlanner.AllBought(Plan(null, Q(Map.Frig, 2)) with { IncludeCopies = false }, plan), Map.Park, AtStation);
        var rows   = PlanCompareViewModel.RowsOf(plan.Plan, bought.Plan).ToDictionary(r => r.Label);
        Check("side by side: the net cost, and which is better", rows[IndustryText.KpiNetCost] is { This: "1,396 ISK", Other: "3,095 ISK", Difference: "+1,699 ISK", Good: false }, $"{rows[IndustryText.KpiNetCost]}");
        Check("side by side: less job time is better", rows[IndustryText.KpiJobTime].Good == true && rows[IndustryText.KpiMarketValue] is { Difference: "—", Good: null });
    }
}
