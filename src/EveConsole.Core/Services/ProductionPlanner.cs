using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A plan worked out with its own choices, and what each item of it could be decided differently for.</summary>
/// <param name="CantBuild">Queued items nothing builds any more, by their names: left out of the plan, and said so.</param>
/// <param name="Unused">Choices for items the plan has no use for as it stands. They are kept.</param>
/// <param name="DecryptorNames">Every decryptor's English name.</param>
public sealed record PlannedPlan(ProductionPlan Plan, List<PlanComponent> Components, List<string> CantBuild, int Unused,
                                 IReadOnlyDictionary<int, string> DecryptorNames);

/// <summary>
/// Works out a production plan with the choices made in it: <see cref="ProductionCalculatorService"/> does the planning, and this adds what
/// each choice needs around it — the blueprints owned, a character's skills, and what each component costs to buy and to build.
/// </summary>
public sealed class ProductionPlanner(IDbContextFactory<AppDbContext> dbFactory, ProductionCalculatorService calculator)
{
    /// <summary>Whether what is missing is counted at each place, or against everything owned anywhere.</summary>
    public static readonly Setting<bool> MissingByStation = Setting.Bool("prodcalc.raw_missing_by_station", true);

    private readonly IndustryBlueprintService _prints = new(dbFactory);
    private readonly IndustryTimeService      _times  = new(dbFactory);

    /// <summary>What a plan is worked out from: read once, and used for the plan and everything compared beside it.</summary>
    private sealed record Basis(ProductionContext Context, IndustryTimeService.TimeContext Time, Dictionary<int, BlueprintStock> BestPrints, PlanTimes? Times);

    private async Task<Basis> LoadAsync(PlanContent content, int parkId, CancellationToken ct)
    {
        var context = await calculator.LoadContextAsync(parkId, ct).ConfigureAwait(false);
        var time    = await _times.LoadAsync(parkId, ct).ConfigureAwait(false);
        var choices = content.Choices;
        Dictionary<int, BlueprintStock> best = [];
        if (choices.OwnedMe || choices.TimesFor is not null)
            best = (await _prints.LoadAllAsync(ct).ConfigureAwait(false)).GroupBy(p => p.TypeId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.Me).ThenByDescending(p => p.Te).ThenByDescending(p => p.IsOriginal).First());
        PlanTimes? times = null;
        if (choices.TimesFor is { } pilot)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            times = new PlanTimes(await SkillLevels.LoadAsync(db, pilot, ct).ConfigureAwait(false), best.ToDictionary(p => p.Key, p => p.Value.Te));
        }
        return new Basis(context, time, best, times);
    }

    public async Task<PlannedPlan> PlanAsync(PlanContent content, int parkId, ProductionCalculatorService.MissingMode missing, CancellationToken ct = default)
    {
        var basis    = await LoadAsync(content, parkId, ct).ConfigureAwait(false);
        var buildable = content.Items.Where(i => basis.Context.BlueprintByProduct.ContainsKey(i.TypeId)).ToList();
        var cantBuild = content.Items.Except(buildable).Select(i => i.Name).ToList();

        var (plan, components, unused) = await Task.Run(() =>
        {
            var made  = Calculate(basis, content, buildable);
            var parts = Components(basis, content, buildable, made, ct);
            return (made, parts, Unused(content.Choices, parts, made));
        }, ct).ConfigureAwait(false);
        await calculator.ApplyAvailabilityAsync(plan, missing, ct).ConfigureAwait(false);
        return new PlannedPlan(plan, components, cantBuild, unused, basis.Context.Decryptors.ToDictionary(d => d.TypeId, d => d.Name));
    }

    private ProductionPlan Calculate(Basis basis, PlanContent content, List<PlanItem> items)
    {
        var plan = calculator.Calculate([.. items.Select(Entry)], basis.Context, content.IncludeCopies, MeOf(basis, content),
                                        bpcFollowsToggle: true, inventionCost: true, acquisitionCost: content.AtOwnCost, choices: content.Choices);
        ProductionCalculatorService.ApplyDurations(plan, basis.Time, basis.Times);
        plan.TakeOffSelling(content.SalesTaxPct + content.FeePct);
        return plan;
    }

    private static ProductionQueueEntry Entry(PlanItem i) => new() { TypeId = i.TypeId, TypeName = i.Name, Quantity = i.Quantity, MeLevel = i.Me };

    /// <summary>The ME of each component that isn't the usual one: typed in, or the best blueprint owned. Never a queued item's, which has its own.</summary>
    private static Dictionary<int, int> MeOf(Basis basis, PlanContent content)
    {
        var me = new Dictionary<int, int>();
        if (content.Choices.OwnedMe)
            foreach (var (blueprint, print) in basis.BestPrints)
                foreach (var made in basis.Context.BpProducts.Where(p => p.TypeId == blueprint)) me[made.ProductTypeId] = print.Me;
        foreach (var (item, typed) in content.Choices.Me) me[item] = typed;
        foreach (var item in content.Items) me.Remove(item.TypeId);
        return me;
    }

    /// <summary>Every item of the plan that a blueprint or formula makes, with what buying and building one costs at the plan's own prices.</summary>
    private List<PlanComponent> Components(Basis basis, PlanContent content, List<PlanItem> items, ProductionPlan plan, CancellationToken ct)
    {
        var ctx    = basis.Context;
        var me     = MeOf(basis, content);
        var queued = items.Select(i => i.TypeId).ToHashSet();
        var jobs   = plan.AllJobs.Where(j => !j.IsScience).ToDictionary(j => j.OutputTypeId);
        var bought = plan.RawMaterials.ToDictionary(r => r.TypeId);
        var result = new List<PlanComponent>();
        foreach (var id in jobs.Keys.Concat(bought.Keys).Distinct())
        {
            ct.ThrowIfCancellationRequested();
            if (!ctx.BlueprintByProduct.TryGetValue(id, out var print)) continue;
            var job       = jobs.GetValueOrDefault(id);
            var isProduct = queued.Contains(id);
            var needed    = job?.QuantityNeeded ?? bought[id].Quantity;
            var reaction  = print.Activity == "reaction";
            decimal build = 0;
            if (!isProduct)
            {
                // As the component it is, in a plan of its own: what one costs with its leftovers taken off, whether the plan builds it or not.
                var alone = calculator.Calculate([new ProductionQueueEntry { TypeId = id, Quantity = needed, MeLevel = ComponentMe(ctx, content.Choices, me, id) }],
                                                 ctx, content.IncludeCopies, me, bpcFollowsToggle: true, inventionCost: true, acquisitionCost: content.AtOwnCost,
                                                 choices: content.Choices, asParts: true);
                build = alone.FinalProducts[0].UnitCost;
                // Kept with the plan's own, so a locked plan can still change its mind about this item at the prices of that day.
                foreach (var (type, price) in alone.Prices)
                    plan.Prices[type] = plan.Prices.TryGetValue(type, out var known)
                        ? known with { Left = known.Left > 0 ? known.Left : price.Left } : price with { Out = 0 };
            }
            else build = plan.FinalProducts.First(f => f.TypeId == id).UnitCost;

            result.Add(new PlanComponent
            {
                TypeId      = id,
                TypeName    = ctx.TypeNames.GetValueOrDefault(id, ""),
                IsProduct   = isProduct,
                Needed      = needed,
                IsBuilt     = job is not null,
                BuyUnit     = isProduct ? plan.FinalProducts.First(f => f.TypeId == id).MarketUnitPrice : content.Choices.InputPrice(id) ?? plan.Prices[id].In,
                BuildUnit   = build,
                Me          = job?.MeLevel ?? ComponentMe(ctx, content.Choices, me, id),
                HasMe       = !reaction,
                MeIsOwned   = !reaction && !isProduct && me.ContainsKey(id) && !content.Choices.Me.ContainsKey(id),
                IsInvented  = !reaction && ctx.InventionRecipes.ContainsKey(print.TypeId),
                DecryptorId = DecryptorOf(ctx, content.Choices, print.TypeId, id).TypeId,
            });
        }
        return result;
    }

    private static int ComponentMe(ProductionContext ctx, PlanChoices choices, Dictionary<int, int> me, int typeId) =>
        me.TryGetValue(typeId, out var own) ? own
        : choices.Decryptors.ContainsKey(typeId) && ctx.BlueprintByProduct.TryGetValue(typeId, out var print) && ctx.InventionRecipes.ContainsKey(print.TypeId)
            ? InventionService.BaseInventedMe + DecryptorOf(ctx, choices, print.TypeId, typeId).MeModifier
        : ProductionCalculatorService.DefaultMe(ctx, typeId);

    private static Decryptor DecryptorOf(ProductionContext ctx, PlanChoices choices, int blueprintTypeId, int productTypeId) =>
        !ctx.InventionRecipes.ContainsKey(blueprintTypeId) ? Decryptor.None
        : choices.Decryptors.TryGetValue(productTypeId, out var chosen) ? ctx.Decryptors.FirstOrDefault(d => d.TypeId == chosen) ?? Decryptor.None
        : InventionService.DecryptorFor(productTypeId, ctx, ctx.Decryptors, ctx.ShipDecryptor, ctx.OtherDecryptor);

    /// <summary>How many of the plan's choices are for something it neither makes nor buys as it stands.</summary>
    private static int Unused(PlanChoices choices, List<PlanComponent> components, ProductionPlan plan)
    {
        var used = components.Select(c => c.TypeId).Concat(plan.RawMaterials.Select(r => r.TypeId)).ToHashSet();
        return choices.Build.Keys.Concat(choices.Me.Keys).Concat(choices.Decryptors.Keys).Concat(choices.Paid.Keys).Distinct().Count(id => !used.Contains(id));
    }

    /// <summary>
    /// Every decryptor for one invented item of the plan, none among them, each worked out as if it were the choice: for as many as the plan
    /// makes, at the ME it leaves the copy with. Most profitable an hour first.
    /// </summary>
    public async Task<List<PlanDecryptor>> CompareDecryptorsAsync(PlanContent content, int parkId, int typeId, long quantity, CancellationToken ct = default)
    {
        var basis = await LoadAsync(content, parkId, ct).ConfigureAwait(false);
        var ctx   = basis.Context;
        if (!ctx.BlueprintByProduct.TryGetValue(typeId, out var print) || !ctx.InventionRecipes.TryGetValue(print.TypeId, out var recipe)) return [];
        var me = MeOf(basis, content);
        me.Remove(typeId);
        return await Task.Run(() => ctx.Decryptors.Prepend(Decryptor.None).Select(d =>
        {
            ct.ThrowIfCancellationRequested();
            var choices = content.Choices with { Decryptors = new(content.Choices.Decryptors) { [typeId] = d.TypeId } };
            var inventedMe = InventionService.BaseInventedMe + d.MeModifier;
            var plan = calculator.Calculate([new ProductionQueueEntry { TypeId = typeId, Quantity = Math.Max(1, quantity), MeLevel = inventedMe }], ctx, true, me,
                                            bpcFollowsToggle: true, inventionCost: true, acquisitionCost: content.AtOwnCost, choices: choices);
            ProductionCalculatorService.ApplyDurations(plan, basis.Time, basis.Times);
            var made   = plan.FinalProducts[0];
            var profit = made.MarketUnitPrice * (1 - (content.SalesTaxPct + content.FeePct) / 100m) - made.UnitCost;
            // Its own jobs only: what the components take is the same whichever is chosen, but for the few an ME saves.
            var own    = plan.AllJobs.Where(j => j.OutputTypeId == typeId || j.IsScience && (j.OutputTypeId == print.TypeId || j.OutputTypeId == recipe.SourceBlueprintTypeId)).ToList();
            var hours  = own.All(j => j.DurationSeconds is > 0) ? own.Sum(j => j.DurationSeconds!.Value) / 3600 : 0;
            return new PlanDecryptor
            {
                TypeId = d.TypeId, TypeName = d.IsNone ? "" : d.Name,
                Chance = InventionService.Chance(recipe, d, ScienceCost.SkillsAtFive(recipe)),
                Runs   = Math.Max(1, recipe.BaseRunsPerSuccess + d.RunModifier),
                Me     = inventedMe, Te = InventionService.BaseInventedTe + d.TeModifier,
                UnitCost = made.UnitCost, UnitProfit = profit,
                ProfitPerHour = hours > 0 ? profit * made.QuantityProduced / (decimal)hours : null,
            };
        }).OrderByDescending(d => d.ProfitPerHour ?? d.UnitProfit).ToList(), ct).ConfigureAwait(false);
    }

    /// <summary>The characters a plan's job times can be for.</summary>
    public async Task<List<Choice<long>>> CharactersAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var all = await db.Characters.AsNoTracking().Select(c => new { c.Id, c.Name }).ToListAsync(ct).ConfigureAwait(false);
        return [.. all.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(c => new Choice<long>(c.Id, c.Name))];
    }

    /// <summary>The same plan with everything but what is queued bought instead of built.</summary>
    public static PlanContent AllBought(PlanContent content, PlannedPlan planned) =>
        content with { Choices = content.Choices with { Build = planned.Components.Where(c => !c.IsProduct).ToDictionary(c => c.TypeId, _ => false) } };
}
