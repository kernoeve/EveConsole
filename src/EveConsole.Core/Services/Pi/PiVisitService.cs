using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Pi;

/// <summary>Where some of an item is.</summary>
public sealed record PiStockPlace(int TypeId, long PlaceId, string Place, long Units);

/// <summary>What is due on the colonies now, with what there is of the input it takes.</summary>
public sealed record PiDueWork(IReadOnlyList<PiSystemVisit> Visits, IReadOnlyList<PiInputSupply> Supply, IReadOnlyList<PiStockPlace> Stock);

/// <summary>A login planned ahead.</summary>
public sealed record PiLoginPlan(DateTimeOffset At, int Days, IReadOnlyList<PiSystemVisit> Visits, IReadOnlyList<PiInputSupply> Supply,
                                 IReadOnlyList<PiStockPlace> Stock, IReadOnlyDictionary<int, double> Prices,
                                 IReadOnlyDictionary<int, string> Names, PiStaticData Static);

/// <summary>
/// The visits to every colony, now and at a login ahead, with what the player already has of the
/// input they take. The PI tool's Visits tab, the Worklist's PI tasks and its purchases all read
/// from here.
/// </summary>
public sealed class PiVisitService(IDbContextFactory<AppDbContext> dbFactory, PiService pi, IndustryAssignmentService assignment,
                                   WorklistSettings worklist)
{
    public PiService Pi => pi;

    /// <summary>What is due now, once for all of a Worklist build.</summary>
    public Task<PiDueWork> DueAsync(CancellationToken ct = default)
        => BuildCache.GetOrAddAsync("PiVisits.Due", async () =>
        {
            var colonies = await pi.ColoniesAsync(AppClock.UtcNow, ct).ConfigureAwait(false);
            var sd       = await pi.StaticDataAsync(ct).ConfigureAwait(false);
            var visits   = PiVisitPlanner.Due(colonies, pi.Settings.Thresholds, sd);
            var (supply, stock) = await SupplyAsync(visits, colonies, ct).ConfigureAwait(false);
            return new PiDueWork(visits, supply, stock);
        });

    /// <summary>What a login at <paramref name="at"/> would find, and what leaves the colonies
    /// running for <paramref name="days"/> days.</summary>
    public async Task<PiLoginPlan> AtLoginAsync(DateTimeOffset at, int days, CancellationToken ct = default)
    {
        var colonies = await pi.ColoniesAsync(at, ct).ConfigureAwait(false);
        var sd       = await pi.StaticDataAsync(ct).ConfigureAwait(false);
        var visits   = PiVisitPlanner.AtLogin(colonies, days, pi.Settings.Thresholds, sd);
        var (supply, stock) = await SupplyAsync(visits, colonies, ct).ConfigureAwait(false);

        var types = visits.SelectMany(v => v.Planets)
            .SelectMany(p => p.TakeOff.Keys.Concat(p.Bring.Items.Select(i => i.TypeId))).Distinct().ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return new PiLoginPlan(at, days, visits, supply, stock,
                               types.Count == 0 ? [] : await TypeValuation.PricesAsync(db, types, ct).ConfigureAwait(false),
                               await pi.TypeNamesAsync(types, ct).ConfigureAwait(false), sd);
    }

    private async Task<(List<PiInputSupply>, List<PiStockPlace>)> SupplyAsync(
        IReadOnlyList<PiSystemVisit> visits, IReadOnlyList<PiColonyStatus> colonies, CancellationToken ct)
    {
        var types = visits.SelectMany(v => v.Planets).SelectMany(p => p.Bring.Items).Select(i => i.TypeId).Distinct().ToList();
        var stock = await StockAsync(types, ct).ConfigureAwait(false);
        var held  = stock.GroupBy(s => s.TypeId).ToDictionary(g => g.Key, g => g.Sum(s => s.Units));
        return (PiVisitPlanner.Supply(visits, colonies, held), stock);
    }

    /// <summary>
    /// What the player's characters and corporations hold of each type, by place, most first.
    /// Counted as the Worklist counts its materials: not in a ship or an asset safety wrap, and
    /// only the corporations whose hangars are the player's own.
    /// </summary>
    private async Task<List<PiStockPlace>> StockAsync(List<int> types, CancellationToken ct)
    {
        if (types.Count == 0) return [];
        var corps = await assignment.UsableCorporationsAsync(worklist.IncludeNonPersonalCorps, ct).ConfigureAwait(false);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var reach = new ProductionCalculatorService.AssetReach(null, await AssetExclusions.UnusableItemIdsAsync(db, ct).ConfigureAwait(false), corps);
        var piles = (await db.EsiAssets.AsNoTracking()
                .Where(a => types.Contains(a.TypeId))
                .Select(a => new { a.ItemId, a.TypeId, a.RootLocationId, a.OwnerType, a.OwnerId, a.Quantity })
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(a => reach.Counts(a.ItemId, a.RootLocationId, a.OwnerType, a.OwnerId))
            .GroupBy(a => (a.TypeId, a.RootLocationId))
            .Select(g => (g.Key.TypeId, Place: g.Key.RootLocationId, Units: g.Sum(a => (long)a.Quantity)))
            .ToList();
        var names = await db.PlaceNamesAsync(piles.Select(p => p.Place), ct).ConfigureAwait(false);
        return piles
            .OrderByDescending(p => p.Units)
            .Select(p => new PiStockPlace(p.TypeId, p.Place, names.TryGetValue(p.Place, out var name) ? SdeNames.Location(p.Place, name) : "", p.Units))
            .ToList();
    }
}
