using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>The item exchanges an item is part of, on either side, and what it takes to show them. Names are English.</summary>
/// <param name="Contracts">Every open one, and the newest of those that ended. One of the user's own that is also
/// listed publicly is in twice: once as each.</param>
/// <param name="Items">What is in each, by contract.</param>
/// <param name="Capped">There are older ones that were left out.</param>
public sealed record ItemContracts(List<ContractRecord> Contracts, Dictionary<int, List<ContractItem>> Items,
    Dictionary<int, string> TypeNames, Dictionary<long, PlaceInfo> Places, Dictionary<int, SystemInfo> Systems,
    Dictionary<int, string> Regions, bool Capped);

/// <summary>The contracts the app holds, for the screens that list them. <see cref="ContractsService"/> is what fetches them.</summary>
public sealed class ContractsStore(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <param name="history">How many contracts that have ended to read, the newest first.</param>
    public async Task<ItemContracts> WithItemAsync(int typeId, int history, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // ⚠️ Expiry is for the caller to check, not in the query: the contract table never
        // deletes a row, and a DateTimeOffset comparison is not one SQLite can be asked for.
        // So every outstanding row comes back, the ones past their expiry counting as past, and
        // the ones that ended otherwise only the newest — a contract id grows with time.
        var withItem = db.EsiContracts.AsNoTracking()
            .Where(c => c.Type == "item_exchange"
                     && db.EsiContractItems.Any(i => i.ContractId == c.ContractId && i.TypeId == typeId));
        var open  = await withItem.Where(c => c.Status == "outstanding").ToListAsync(ct).ConfigureAwait(false);
        var ended = await withItem.Where(c => c.Status != "outstanding")
            .OrderByDescending(c => c.ContractId).Take(history + 1).ToListAsync(ct).ConfigureAwait(false);
        var capped = ended.Count > history;
        if (capped) ended.RemoveAt(ended.Count - 1);

        var records = open.Concat(ended)
            // One listing per contract and side of the owner filter: the public row, and one of
            // the player's own copies — a character's and its corporation's are the same contract.
            .GroupBy(c => (c.ContractId, Public: c.OwnerType == "public"))
            .Select(g => g.First())
            .ToList();

        var items = await ItemsAsync(db, records, ct).ConfigureAwait(false);
        var names = await db.TypeNamesAsync(items.Values.SelectMany(i => i).Select(i => i.TypeId), ct).ConfigureAwait(false);

        // Where each contract is, and the security and region of the system that is in.
        var places  = await db.PlacesAsync(records.Select(c => c.StartLocationId ?? 0), ct).ConfigureAwait(false);
        var systems = await db.SystemsAsync(places.Values.Select(p => p.SystemId).Where(id => id > 0), ct).ConfigureAwait(false);
        return new ItemContracts(records, items, names, places, systems, await db.RegionNamesAsync(ct).ConfigureAwait(false), capped);
    }

    private static async Task<Dictionary<int, List<ContractItem>>> ItemsAsync(
        AppDbContext db, IEnumerable<ContractRecord> contracts, CancellationToken ct)
    {
        var ids = contracts.Select(c => c.ContractId).Distinct().ToList();
        return ids.Count == 0 ? [] : (await db.EsiContractItems.AsNoTracking().Where(i => ids.Contains(i.ContractId))
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(i => i.ContractId).ToDictionary(g => g.Key, g => g.ToList());
    }
}
