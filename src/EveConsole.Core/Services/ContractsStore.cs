using EveConsole.Data;
using EveConsole.Localization;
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

/// <summary>
/// The unit prices the contract items are valued at: the asset-value market source on its
/// price type, and the app's build cost. Loaded once per contract load for every type on any
/// item, so building a detail pane stays a lookup.
/// </summary>
public sealed record ContractItemValues(IReadOnlyDictionary<int, double> MarketUnit, IReadOnlyDictionary<int, double> BuildUnit)
{
    public static readonly ContractItemValues None = new(new Dictionary<int, double>(), new Dictionary<int, double>());

    internal static async Task<ContractItemValues> LoadAsync(AppDbContext db, IReadOnlyCollection<int> typeIds, CancellationToken ct = default)
    {
        if (typeIds.Count == 0) return None;
        var market = new Dictionary<int, double>();
        var settings = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct).ConfigureAwait(false);
        if (settings?.AssetValueConfigId is int configId)
        {
            var priceType = settings.AssetValuePriceType;
            market = await db.MarketItemPrices.AsNoTracking()
                .Where(p => p.ConfigId == configId && typeIds.Contains(p.TypeId))
                .ToDictionaryAsync(p => p.TypeId, p => priceType switch
                {
                    "Buy"  => p.BuyPrice,
                    "Sell" => p.SellPrice,
                    _      => p.Midpoint,
                }, ct).ConfigureAwait(false);
        }
        var build = await db.BuildCosts.AsNoTracking()
            .Where(b => typeIds.Contains(b.TypeId) && b.TotalCost > 0)
            .ToDictionaryAsync(b => b.TypeId, b => (double)b.TotalCost, ct).ConfigureAwait(false);
        return new ContractItemValues(market, build);
    }
}

/// <summary>What the items on some contracts are called, in English, and worth.</summary>
public sealed record ContractItemFacts(Dictionary<int, string> TypeNames, ContractItemValues Values);

/// <summary>The orders a page of public contracts can be read in.</summary>
public enum ContractSort { PriceLowHigh, PriceHighLow, Newest, Oldest, RewardHighLow, VolumeHighLow, Contents }

/// <summary>Which contracts a page of the public ones is of, and in what order.</summary>
/// <param name="ContractId">That one alone.</param>
/// <param name="Type">ESI's type; empty for every type.</param>
/// <param name="Active">Those still open, or those that are not; null for both.</param>
/// <param name="ItemName">With an item whose name, in English or as shown, holds this.</param>
/// <param name="MarketGroupIds">With an item in one of these; empty for any item.</param>
public sealed record PublicContractFilter(int? ContractId, int? RegionId, string Type, bool? Active, string ItemName,
    IReadOnlyList<int> MarketGroupIds, ContractSort Sort);

/// <summary>One page of the public contracts.</summary>
/// <param name="Total">How many the filter lets through, on every page.</param>
/// <param name="Page">The page this is: the last, when there are fewer pages than asked for.</param>
/// <param name="ItemTypes">The items on them, by type.</param>
public sealed record PublicContractPage(int Total, int Page, List<ContractRecord> Contracts, Dictionary<int, List<ContractItem>> Items,
    Dictionary<int, ItemInfo> ItemTypes, ContractItemValues Values);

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

    /// <summary>The contracts of the user's characters and corporations: one row per party that can see one.</summary>
    public async Task<(List<ContractRecord> Contracts, Dictionary<int, List<ContractItem>> Items)> OwnedAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var contracts = await db.EsiContracts.AsNoTracking()
            .Where(c => c.OwnerType == "character" || c.OwnerType == "corporation")
            .ToListAsync(ct).ConfigureAwait(false);
        return (contracts, await ItemsAsync(db, contracts, ct).ConfigureAwait(false));
    }

    public async Task<ContractItemFacts> ItemFactsAsync(IEnumerable<ContractItem> items, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ids = items.Select(i => i.TypeId).Distinct().ToList();
        return new ContractItemFacts(await db.TypeNamesAsync(ids, ct).ConfigureAwait(false),
                                     await ContractItemValues.LoadAsync(db, ids, ct).ConfigureAwait(false));
    }

    /// <summary>The regions there are public contracts of.</summary>
    public async Task<List<int>> PublicRegionsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.EsiContracts.Where(c => c.OwnerType == "public")
            .Select(c => c.RegionId).Distinct().ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A page of the public contracts. Filtering, sorting and paging all run against the whole table in the
    /// database, so only the page's own rows are read.
    /// </summary>
    public async Task<PublicContractPage> PublicPageAsync(PublicContractFilter filter, int page, int pageSize, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var (where, ps) = FilterSql(filter);

        // Filter values (type name, region) are passed as parameters via `ps`; only the
        // placeholder string, the fixed sort expression and computed integers are interpolated,
        // so this is not an injection vector despite EF1002.
#pragma warning disable EF1002, EF1003
        // Count of the WHOLE filtered set (no ORDER BY/LIMIT so EF can wrap it in COUNT).
        int total = await db.EsiContracts   // NOSONAR - the WHERE is FilterSql's fixed SQL: chosen values are parameters, ids are integers.
            .FromSqlRaw($"SELECT * FROM \"EsiContracts\" AS c WHERE {where}", ps)
            .AsNoTracking().CountAsync(ct).ConfigureAwait(false);

        int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        if (page > pages) page = pages;
        int offset = (page - 1) * pageSize;

        // One page, sorted DB-side.
        var contracts = total == 0
            ? new List<ContractRecord>()
            : await db.EsiContracts.FromSqlRaw(   // NOSONAR - FilterSql's WHERE (values as parameters), a sort from SortSql, paging as ints.
                    $"SELECT * FROM \"EsiContracts\" AS c WHERE {where} " +
                    $"ORDER BY {SortSql(filter.Sort)} LIMIT {pageSize} OFFSET {offset}", ps)
                .AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002, EF1003

        var items = await ItemsAsync(db, contracts, ct).ConfigureAwait(false);
        var ids   = items.Values.SelectMany(i => i).Select(i => i.TypeId).Distinct().ToList();
        return new PublicContractPage(total, page, contracts, items,
            await db.ItemsAsync(ids, ct).ConfigureAwait(false),
            await ContractItemValues.LoadAsync(db, ids, ct).ConfigureAwait(false));
    }

    // Matches the Contents column: the title if any, else the first item's type name (included
    // items first, then by record). The subquery is a PK-indexed seek per row, so it's cheap.
    private const string ContentsSortExpr =
        "COALESCE(NULLIF(TRIM(c.\"Title\"), ''), " +
        "(SELECT t.\"Name\" FROM \"EsiContractItems\" i JOIN \"SdeTypes\" t ON t.\"TypeId\" = i.\"TypeId\" " +
        "WHERE i.\"ContractId\" = c.\"ContractId\" ORDER BY i.\"IsIncluded\" DESC, i.\"RecordId\" LIMIT 1), '')";

    /// <summary>The ORDER BY of each order: fixed text, nothing entered by anyone.</summary>
    private static string SortSql(ContractSort sort) => sort switch
    {
        ContractSort.PriceLowHigh  => "CAST(c.\"Price\" AS DOUBLE PRECISION) ASC, c.\"ContractId\" DESC",
        ContractSort.PriceHighLow  => "CAST(c.\"Price\" AS DOUBLE PRECISION) DESC, c.\"ContractId\" DESC",
        ContractSort.Newest        => "c.\"DateIssued\" DESC",
        ContractSort.Oldest        => "c.\"DateIssued\" ASC",
        ContractSort.RewardHighLow => "CAST(c.\"Reward\" AS DOUBLE PRECISION) DESC, c.\"ContractId\" DESC",
        ContractSort.VolumeHighLow => "CAST(c.\"Volume\" AS DOUBLE PRECISION) DESC, c.\"ContractId\" DESC",
        _                          => ContentsSortExpr + " ASC, c.\"ContractId\" DESC",
    };

    // Builds the WHERE clause + positional parameters ({0},{1}…) from the current filters. Item-based
    // filters (type name, category) use EXISTS against the item table; the category set is a bounded
    // list of the picked category's market-group ids, inlined as safe integer literals.
    private static (string Where, object[] Parameters) FilterSql(PublicContractFilter filter)
    {
        var parts = new List<string> { "c.\"OwnerType\" = 'public'" };
        var ps    = new List<object>();

        if (filter.ContractId is { } only)
        {
            parts.Add($"c.\"ContractId\" = {{{ps.Count}}}");
            ps.Add(only);
        }

        if (filter.RegionId is { } rid)
        {
            parts.Add($"c.\"RegionId\" = {{{ps.Count}}}");
            ps.Add(rid);
        }

        if (filter.Type.Length > 0)
        {
            parts.Add($"c.\"Type\" = {{{ps.Count}}}");
            ps.Add(filter.Type);
        }

        // A real date, not a string formatted the way SQLite happens to store one. Postgres has a
        // real timestamptz column and refuses "timestamp with time zone > text"; SQLite binds a
        // DateTimeOffset to exactly this format anyway, so both get what they expect.
        var now = AppClock.UtcNow;
        if (filter.Active == true)
        {
            parts.Add($"c.\"Status\" = 'outstanding' AND (c.\"DateExpired\" IS NULL OR c.\"DateExpired\" > {{{ps.Count}}})");
            ps.Add(now);
        }
        else if (filter.Active == false)
        {
            parts.Add($"NOT (c.\"Status\" = 'outstanding' AND (c.\"DateExpired\" IS NULL OR c.\"DateExpired\" > {{{ps.Count}}}))");
            ps.Add(now);
        }

        if (filter.ItemName.Length > 0)
        {
            // The English name, or the name the screen shows: the types whose name in the
            // interface language holds the text are added by id, as integer literals.
            var shownIds = SdeNames.Find(SdeNameKind.Type, filter.ItemName);
            var orShown  = shownIds.Count == 0 ? ""
                : $" OR i.\"TypeId\" IN ({string.Join(",", shownIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)))})";
            parts.Add($"EXISTS (SELECT 1 FROM \"EsiContractItems\" i JOIN \"SdeTypes\" t ON t.\"TypeId\" = i.\"TypeId\" "
                    + $"WHERE i.\"ContractId\" = c.\"ContractId\" AND (t.\"Name\" LIKE {{{ps.Count}}}{orShown}))");
            ps.Add($"%{filter.ItemName}%");
        }

        if (filter.MarketGroupIds.Count > 0)
            parts.Add($"EXISTS (SELECT 1 FROM \"EsiContractItems\" i JOIN \"SdeTypes\" t ON t.\"TypeId\" = i.\"TypeId\" "
                    + $"WHERE i.\"ContractId\" = c.\"ContractId\" AND t.\"MarketGroupId\" IN ({string.Join(",", filter.MarketGroupIds)}))");

        return (string.Join(" AND ", parts), ps.ToArray());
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
