using EveConsole.Data;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Pi;

/// <summary>Everything a plan is made from, read once and used for each change to it.</summary>
/// <param name="Made">What the colonies there are make beyond what they use, by type: units a day.</param>
public sealed record PiPlanBasis(PiTemplateFigures.Setting On, IReadOnlyList<PiPlanPilot> Pilots, IReadOnlyDictionary<int, double> Made,
                                 IReadOnlyList<PiLibraryTemplate> Library)
{
    public PiPlan Plan(IReadOnlyDictionary<int, double> wanted, IReadOnlyList<PiFinderSystem> area, PiPlanOptions options, CancellationToken ct = default)
        => PiPlanner.Plan(wanted, Made, Pilots, area, Library, options, On, ct);
}

/// <summary>
/// Reads what <see cref="PiPlanner"/> needs, and what the Worklist and the saved production plans take of
/// what planets make.
///
/// <para>⚠️ Reads only: nothing here changes a target, a plan or the Worklist.</para>
/// </summary>
public sealed class PiPlannerService(IDbContextFactory<AppDbContext> dbFactory, PiService pi, PiTemplateLibrary library, WorklistService worklist,
                                     ProductionPlanStore plans, ProductionPlanner planner)
{
    // A build takes seconds and the PC's whole attention: the last one is good for this long.
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    public async Task<PiPlanBasis> BasisAsync(CancellationToken ct = default)
    {
        var on       = await library.SettingAsync(ct).ConfigureAwait(false);
        var pilots   = await pi.CharactersAsync(ct).ConfigureAwait(false);
        var colonies = await pi.ColoniesAsync(on.At, ct).ConfigureAwait(false);
        return new PiPlanBasis(on,
            [.. pilots.Select(p => new PiPlanPilot(p.CharacterId, p.Name, p.ColoniesFree, p.Skills.MaxUpgradeLevel, [.. p.Colonies.Select(c => (c.PlanetId, c.SolarSystemId))]))],
            Made(colonies.Select(c => c.Forecast)), await library.ListAsync(ct).ConfigureAwait(false));
    }

    /// <summary>What colonies make a day beyond what they, taken together, use.</summary>
    public static IReadOnlyDictionary<int, double> Made(IEnumerable<PiColonyForecast> colonies) => colonies.SelectMany(c => c.Flows)
        .GroupBy(f => f.TypeId).Select(g => (Type: g.Key, Net: g.Sum(f => f.ExportedPerDay - f.ImportedPerDay))).Where(x => x.Net > 0).ToDictionary(x => x.Type, x => x.Net);

    /// <summary>What the Worklist has to be bought now that planets make, by type: units in all.</summary>
    public async Task<IReadOnlyDictionary<int, long>> WorklistNeedsAsync(CancellationToken ct = default)
    {
        var run = worklist.Latest is { } last && AppClock.UtcNow - last.GeneratedAt < Fresh ? last : await worklist.BuildAsync(ct).ConfigureAwait(false);
        return await OfPlanetsAsync(run.AllItems.Where(i => i.Kind == WorklistKind.Buy)
            .SelectMany(i => i.Lines.Count > 0 ? i.Lines.Select(l => (l.TypeId, l.Quantity)) : [(i.TypeId, i.Quantity)]), ct).ConfigureAwait(false);
    }

    public Task<List<PlanListed>> SavedPlansAsync(CancellationToken ct = default) => plans.ListAsync(ct);

    /// <summary>What a saved production plan takes that planets make, by type: units in all. Null when it is gone.</summary>
    public async Task<IReadOnlyDictionary<int, long>?> PlanNeedsAsync(long planId, CancellationToken ct = default)
    {
        if (await plans.OpenAsync(planId, ct).ConfigureAwait(false) is not { } saved) return null;
        int park;
        await using (var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            // One deleted since the plan was saved gives way to the usual one, as when the plan is opened.
            var own = saved.Content.ParkId is { } id && await db.IndyParks.AnyAsync(p => p.Id == id, ct).ConfigureAwait(false) ? id : 0;
            park = await WorklistSettings.ResolveParkIdAsync(db, own, ct).ConfigureAwait(false);
        }
        var made = await planner.PlanAsync(saved.Content, park, ProductionCalculatorService.MissingMode.Station, ct).ConfigureAwait(false);
        return await OfPlanetsAsync(made.Plan.RawMaterials.Select(m => (m.TypeId, m.Quantity)), ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<int, long>> OfPlanetsAsync(IEnumerable<(int TypeId, long Quantity)> items, CancellationToken ct)
    {
        var sd = await pi.StaticDataAsync(ct).ConfigureAwait(false);
        return items.Where(i => i.Quantity > 0 && sd.TierOf(i.TypeId) is > PiTier.P0).GroupBy(i => i.TypeId).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
    }
}
