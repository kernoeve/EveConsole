using System.Globalization;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>One item of a sale: the type, how many, its market group two levels up (the name the
/// rollups use) and every market group it sits under.</summary>
public sealed record SalePart(int TypeId, string Name, long Quantity, string MarketGroup, IReadOnlyList<int> MarketGroupPath);

/// <summary>A market sale, or a contract sold for ISK. Names are as the screen shows them.</summary>
/// <param name="Kind">"Market" or "Contract".</param>
/// <param name="SaleId">A wallet transaction's id for a market sale, the contract's for the other.</param>
/// <param name="OwnerIsPersonal">Sold by a corporation that is the user's own.</param>
/// <param name="LocationIsStation">An NPC station, rather than a player structure.</param>
/// <param name="Build">What building the lot cost on the day; null when nothing says. Likewise <paramref name="Market"/>.</param>
/// <param name="Acquired">What the lot cost to buy, by the average paid per unit; the market value of any item with no such figure.</param>
/// <param name="AcquiredGaps">Some or all of <paramref name="Acquired"/> is market value, for want of what was paid.</param>
/// <param name="Fees">What selling it took: sales tax and broker fee, or the contract's own fees.</param>
/// <param name="Parts">What was sold, the most valuable first: one for a market sale.</param>
/// <param name="NotForProfit">Marked by the user as such.</param>
public sealed record Sale(DateTimeOffset When, string Kind, long SaleId, string OwnerType, long OwnerId, bool OwnerIsPersonal, string Owner,
    long LocationId, bool LocationIsStation, string Location, long BuyerId, EntityKind BuyerKind, string Buyer, string ContractTitle,
    double Total, double? Build, double? Market, double? Acquired, bool AcquiredGaps, double Fees, IReadOnlyList<SalePart> Parts, bool NotForProfit);

/// <summary>Every sale, the newest first, and the characters and corporations there are to have made them.</summary>
public sealed record SalesLoadResult(
    List<Sale> Sales,
    IReadOnlyList<(long Id, string Name)> Chars,
    IReadOnlyList<(long Id, string Name)> Corps);

/// <summary>
/// The user's sales, for the Sales Tracker and the two Sale Listing tools: market sales (wallet
/// transactions) and contract sales (item-exchange contracts sold for ISK), with what each
/// cost pulled from TypePriceSnapshots (nearest day) and what selling it took from the wallet journal (MarketFees).
/// </summary>
public sealed class SalesHistory(IDbContextFactory<AppDbContext> dbFactory, CorpActivityService names, AppErrorLogger errorLogger)
{
    // ⚠️ The two date columns are CAST to TEXT because both queries read them into a string
    // and parse it. On SQLite that was free: dates ARE text there, and the cast is a no-op. On a
    // server they are timestamptz, and reading one as a string throws outright — "Reading as
    // System.String is not supported for fields having DataTypeName timestamp with time zone".
    //
    // Safe to parse on both because the connection pins datestyle=ISO, so PostgreSQL renders
    // exactly the layout DateTimeOffset.TryParse expects. That is the same guarantee the monthly
    // bucketing relies on, and it is why it is pinned in the connection string rather than left
    // to the server's locale.
    // Market sales: one row per sell transaction. Location = station/structure; buyer = the client.
    private const string MarketSql =
        """
        SELECT t."TransactionId" AS "SaleId", t."OwnerId" AS "OwnerId", t."OwnerType" AS "OwnerType",
               CAST(t."Date" AS TEXT) AS DateStr, t."TypeId" AS "TypeId", t."Quantity" AS "Quantity",
               CAST(t."UnitPrice" AS DOUBLE PRECISION) AS "UnitPrice", t."ClientId" AS "BuyerId",
               t."LocationId" AS "LocationId",
               -- Which tool the location link opens. An NPC station is an entity; a player
               -- structure has a browser of its own. Decided by which table actually named it
               -- rather than by the id, because the ranges are not a reliable tell.
               (SELECT COUNT(*) FROM "SdeStations" WHERE "StationId" = t."LocationId") AS IsStation,
               COALESCE((SELECT "Name" FROM "SdeStations"       WHERE "StationId"   = t."LocationId"),
                        (SELECT "Name" FROM "EsiStructureNames" WHERE "StructureId" = t."LocationId")) AS Location
        FROM "EsiWalletTransactions" t
        WHERE t."IsBuy" = FALSE
          -- A corp trade a character executes is stored under both the character (is_personal=0)
          -- and the corporation. Keep the corp row; drop the character's duplicate.
          AND (t."OwnerType" = 'corporation' OR t."IsPersonal" = TRUE)
        """;

    // Contract sales: item-exchange contracts finished for ISK, issued BY the tracked owner (so an
    // accepted purchase is excluded). Buyer = the acceptor; location = the items' location.
    private const string ContractSql =
        """
        SELECT c."ContractId" AS "SaleId", c."OwnerId" AS "OwnerId", c."OwnerType" AS "OwnerType",
               CAST(c."DateCompleted" AS TEXT) AS DateStr, CAST(c."Price" AS DOUBLE PRECISION) AS "Price", COALESCE(c."AcceptorId", 0) AS "BuyerId",
               c."StartLocationId" AS "LocationId", COALESCE(c."Title", '') AS "Title",
               (SELECT COUNT(*) FROM "SdeStations" WHERE "StationId" = c."StartLocationId") AS IsStation,
               COALESCE((SELECT "Name" FROM "SdeStations"       WHERE "StationId"   = c."StartLocationId"),
                        (SELECT "Name" FROM "EsiStructureNames" WHERE "StructureId" = c."StartLocationId")) AS Location
        FROM "EsiContracts" c
        WHERE c."Type" = 'item_exchange' AND c."Status" = 'finished' AND CAST(c."Price" AS DOUBLE PRECISION) > 0
          AND ( (c."OwnerType" = 'character'   AND c."IssuerId" = c."OwnerId" AND c."ForCorporation" = FALSE)
             OR (c."OwnerType" = 'corporation' AND c."IssuerCorporationId" = c."OwnerId") )
        """;

    private const string ContractItemSql =
        """
        SELECT ci."ContractId" AS "ContractId", ci."TypeId" AS "TypeId", ci."Quantity" AS "Quantity"
        FROM "EsiContractItems" ci
        JOIN "EsiContracts" c ON c."ContractId" = ci."ContractId"
        WHERE ci."IsIncluded" = TRUE
          AND c."Type" = 'item_exchange' AND c."Status" = 'finished' AND CAST(c."Price" AS DOUBLE PRECISION) > 0
          AND ( (c."OwnerType" = 'character'   AND c."IssuerId" = c."OwnerId" AND c."ForCorporation" = FALSE)
             OR (c."OwnerType" = 'corporation' AND c."IssuerCorporationId" = c."OwnerId") )
        """;

    public async Task<SalesLoadResult> LoadAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var market    = await db.Database.SqlQueryRaw<MarketSaleDto>(MarketSql).ToListAsync(ct).ConfigureAwait(false);
        var contracts = (await db.Database.SqlQueryRaw<ContractSaleDto>(ContractSql).ToListAsync(ct).ConfigureAwait(false))
                        .DistinctBy(c => c.SaleId).ToList();
        var citems    = await db.Database.SqlQueryRaw<ContractItemDto>(ContractItemSql).ToListAsync(ct).ConfigureAwait(false);

        // Item names.
        var typeIds = market.Select(m => m.TypeId).Concat(citems.Select(i => i.TypeId)).Distinct().ToList();
        var items   = await db.ItemsAsync(typeIds, ct).ConfigureAwait(false);

        // Market group two levels up (item → its group [1 up] → that group's parent [2 up]),
        // e.g. Revelation → Amarr → "Standard Dreadnoughts". Used by the Sales Tracker rollups.
        var mgAll = await db.SdeMarketGroups.AsNoTracking()
            .ToDictionaryAsync(g => g.MarketGroupId, g => new { g.ParentGroupId, g.Name }, ct).ConfigureAwait(false);

        // ⚠️ The item, market-group and NPC station names on these rows are only ever shown — in the
        // grids, and in the rollups and pies, which group by what the reader sees — so they are put
        // in the interface language here, where the rows are built. The ids travel with them for
        // the links. A player structure keeps the name its owner gave it.
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);

        // Which table named the place (IsStation) decides, as it does for the link.
        static string Place(long id, bool isStation, string? name) =>
            name is null ? "" : isStation ? SdeNames.Station(id, name) : name;

        string GroupTwoUp(int typeId)
        {
            if (items.GetValueOrDefault(typeId)?.MarketGroupId is not { } own) return "—";
            if (!mgAll.TryGetValue(own, out var mg)) return "—";
            if (mg.ParentGroupId is int pid && mgAll.TryGetValue(pid, out var parent))
                return SdeNames.MarketGroup(pid, parent.Name);
            return SdeNames.MarketGroup(own, mg.Name);   // item's group is already top-level
        }

        // Every market group an item sits under, its own first, up to the root: what the item
        // group filter matches against, so picking "Capital Ships" takes every hull below it.
        var paths = new Dictionary<int, int[]>();
        int[] PathOf(int typeId)
        {
            if (paths.TryGetValue(typeId, out var known)) return known;
            var path = new List<int>();
            var at = items.GetValueOrDefault(typeId)?.MarketGroupId;
            // Bounded: the tree is a few levels deep, and a cycle in bad data must not hang the load.
            while (at is int id && path.Count < 16 && !path.Contains(id) && mgAll.TryGetValue(id, out var g))
            {
                path.Add(id);
                at = g.ParentGroupId;
            }
            return paths[typeId] = [.. path];
        }

        // Nearest-day price snapshots for the sold types (resolved in memory — a correlated
        // "nearest date" subquery can't reference the outer sale date in SQLite).
        var snaps = await db.TypePriceSnapshots.AsNoTracking().Where(s => typeIds.Contains(s.TypeId))
            .Select(s => new { s.TypeId, s.Date, s.BuildCost, s.MarketValue, s.AcquisitionCost }).ToListAsync(ct).ConfigureAwait(false);

        // Build, market and acquisition are resolved separately, each from the days that actually carry that
        // figure. They used to be read off one nearest-by-distance row, so a snapshot with a market
        // value and no build cost — every day before build costs were first calculated — answered
        // "no build cost" and the caller showed a market price in its place. They are three
        // series that happen to share a table, not one record.
        static List<(string Date, double Value)> Series(
            IEnumerable<(string Date, double? Value)> rows) =>
            rows.Where(r => r.Value is not null)
                .Select(r => (r.Date, r.Value!.Value))
                .OrderBy(r => r.Date, StringComparer.Ordinal)
                .ToList();

        var buildByType = snaps.GroupBy(s => s.TypeId).ToDictionary(
            g => g.Key, g => Series(g.Select(s => (s.Date, s.BuildCost))));
        var marketByType = snaps.GroupBy(s => s.TypeId).ToDictionary(
            g => g.Key, g => Series(g.Select(s => (s.Date, s.MarketValue))));

        var acquiredByType = snaps.GroupBy(s => s.TypeId).ToDictionary(
            g => g.Key, g => Series(g.Select(s => (s.Date, s.AcquisitionCost))));

        (double? Build, double? Market, double? Acquired) Snap(int typeId, DateTimeOffset when)
        {
            var day = when.UtcDateTime.ToString("yyyy-MM-dd");
            return (
                buildByType.TryGetValue(typeId, out var b)
                    ? TypePriceHistoryService.ValueAsOf(b, day) : null,
                marketByType.TryGetValue(typeId, out var m)
                    ? TypePriceHistoryService.ValueAsOf(m, day) : null,
                acquiredByType.TryGetValue(typeId, out var a)
                    ? TypePriceHistoryService.ValueAsOf(a, day) : null);
        }

        var fees = await MarketFees.LoadAsync(db, ct: ct).ConfigureAwait(false);

        // Owner names + the personal-corp flag.
        var allChars = await db.Characters.AsNoTracking().Select(c => new { c.Id, c.Name }).ToListAsync(ct).ConfigureAwait(false);
        var allCorps = await db.Corporations.AsNoTracking().Select(c => new { c.Id, c.Name, c.IsPersonal }).ToListAsync(ct).ConfigureAwait(false);
        var charNames    = allChars.ToDictionary(c => (long)c.Id, c => c.Name);
        var corpNames    = allCorps.ToDictionary(c => (long)c.Id, c => c.Name);
        var corpPersonal = allCorps.ToDictionary(c => (long)c.Id, c => c.IsPersonal);
        bool IsPersonal(long id, string type) => type == "corporation" && corpPersonal.TryGetValue(id, out var p) && p;

        // Ours on both sides is not a sale (NotASale). A character, or a corporation marked
        // personal, is the user; a corporation that is not personal is a separate party.
        var ours = allChars.Select(c => (long)c.Id)
            .Concat(allCorps.Where(c => c.IsPersonal).Select(c => (long)c.Id))
            .ToHashSet();

        string OwnerName(long id, string type) => type == "corporation"
            ? (corpNames.TryGetValue(id, out var cn) ? cn : string.Format(SalesText.CorpNumbered, id))
            : (charNames.TryGetValue(id, out var pn) ? pn : string.Format(SalesText.CharNumbered, id));
        string TypeName(int id) => items.GetValueOrDefault(id)?.Shown ?? string.Format(SalesText.TypeNumbered, id);

        SalePart Part(int id, long quantity) => new(id, TypeName(id), quantity, GroupTwoUp(id), PathOf(id));

        // Buyer names — external players. Resolve from local caches, fall back to ESI once and
        // persist to the shared UniverseNames cache so later loads stay offline.
        var buyerIds = market.Select(m => m.BuyerId)
            .Concat(contracts.Select(c => c.BuyerId)).Where(id => id > 0).Distinct().ToList();
        var buyerNames = await ResolveBuyersAsync(db, buyerIds, charNames, corpNames, ct).ConfigureAwait(false);
        string BuyerName(long id) => id <= 0 ? "" : (buyerNames.TryGetValue(id, out var n) ? n : id.ToString());

        // Which browser page a buyer's name should open. The cached category is authoritative
        // where we have one; our own characters and corporations answer for themselves; and the
        // fallback is EVE's id ranges, which are stable and are the only thing left when a name
        // came back from a bulk resolve that did not record a category.
        var buyerCats = await db.UniverseNames.AsNoTracking()
            .Where(u => buyerIds.Contains(u.EntityId) && u.Category != "")
            .ToDictionaryAsync(u => u.EntityId, u => u.Category, ct).ConfigureAwait(false);

        EntityKind BuyerKind(long id) =>
            buyerCats.TryGetValue(id, out var cat) && cat.Length > 0 ? EntityLinks.KindOf(id, cat)
          : charNames.ContainsKey(id) ? EntityKind.Pilot
          : corpNames.ContainsKey(id) ? EntityKind.PlayerCorp
          : EntityLinks.KindOf(id);

        // Rows the user has marked as not for profit. Loaded as a flag rather than filtered out
        // here, because the Sales Tracker grid can still be asked to show them; every consumer
        // that reckons profit filters on it.
        var excluded = (await db.SaleExclusions.AsNoTracking()
                .Select(x => new { x.Kind, x.SaleId }).ToListAsync(ct).ConfigureAwait(false))
            .Select(x => (x.Kind, x.SaleId))
            .ToHashSet();

        var itemsByContract = citems.GroupBy(i => i.ContractId).ToDictionary(g => g.Key, g => g.ToList());
        var sales = new List<Sale>(market.Count + contracts.Count);

        foreach (var m in market)
        {
            if (NotASale(m.OwnerId, m.BuyerId, ours)) continue;
            var when = ParseDate(m.DateStr);
            var (bu, mv, ac) = Snap(m.TypeId, when);
            var total = m.Quantity * m.UnitPrice;
            sales.Add(new Sale(
                when, "Market", m.SaleId, m.OwnerType, m.OwnerId, IsPersonal(m.OwnerId, m.OwnerType), OwnerName(m.OwnerId, m.OwnerType),
                m.LocationId, m.IsStation > 0, Place(m.LocationId, m.IsStation > 0, m.Location),
                m.BuyerId, BuyerKind(m.BuyerId), BuyerName(m.BuyerId), "",
                total, bu is double b ? b * m.Quantity : null, mv is double v ? v * m.Quantity : null,
                (ac ?? mv) is double p ? p * m.Quantity : null, ac is null && mv is not null,
                fees.OfSale(m.OwnerId, m.OwnerType, m.SaleId, when, m.TypeId, m.LocationId, total),
                [Part(m.TypeId, m.Quantity)], excluded.Contains(("Market", m.SaleId))));
        }

        // CCP's adjusted prices: the last word on what an item is worth when no snapshot has one.
        var adjusted = await db.EsiAdjustedPrices.AsNoTracking().Where(p => typeIds.Contains(p.TypeId))
            .ToDictionaryAsync(p => p.TypeId, p => p.AdjustedPrice, ct).ConfigureAwait(false);

        // What one line of a contract is worth, only to decide which item the contract is named
        // after: market value, else build cost, else the adjusted price.
        double Worth(ContractItemDto i, DateTimeOffset when)
        {
            var (bu, mv, _) = Snap(i.TypeId, when);
            var unit = mv ?? bu ?? (adjusted.TryGetValue(i.TypeId, out var a) ? a : 0);
            return unit * i.Quantity;
        }

        foreach (var c in contracts)
        {
            if (NotASale(c.OwnerId, c.BuyerId, ours)) continue;
            var when = ParseDate(c.DateStr);
            // ⚠️ The most valuable item leads. Its name heads the row ("Avatar +3 more items"), and
            // its type and market group are the ones the Sales Tracker files the whole sale under.
            // It used to be whichever item the database returned first, so a titan sold with its
            // rigs went down as a rig sale.
            var its  = itemsByContract.TryGetValue(c.SaleId, out var list)
                ? list.OrderByDescending(i => Worth(i, when)).ThenBy(i => i.TypeId).ToList() : [];
            var build = SumOrNull(its.Select(i => Snap(i.TypeId, when).Build is double b ? b * i.Quantity : (double?)null));
            var mkt   = SumOrNull(its.Select(i => Snap(i.TypeId, when).Market is double m ? m * i.Quantity : (double?)null));
            // Item by item, so one with no figure of its own doesn't put market value in place of the others' too.
            var acq   = its.Select(i => (i.Quantity, Snap: Snap(i.TypeId, when))).ToList();
            var paid  = SumOrNull(acq.Select(i => (i.Snap.Acquired ?? i.Snap.Market) is double p ? p * i.Quantity : (double?)null));
            sales.Add(new Sale(
                when, "Contract", c.SaleId, c.OwnerType, c.OwnerId, IsPersonal(c.OwnerId, c.OwnerType), OwnerName(c.OwnerId, c.OwnerType),
                c.LocationId, c.IsStation > 0, Place(c.LocationId, c.IsStation > 0, c.Location),
                c.BuyerId, BuyerKind(c.BuyerId), BuyerName(c.BuyerId), c.Title ?? "",
                c.Price, build, mkt, paid, acq.Any(i => i.Snap is { Acquired: null, Market: not null }), fees.OfContract(c.SaleId), [.. its.Select(i => Part(i.TypeId, i.Quantity))], excluded.Contains(("Contract", c.SaleId))));
        }

        return new SalesLoadResult(
            sales.OrderByDescending(x => x.When.UtcTicks).ToList(),
            allChars.Select(c => ((long)c.Id, c.Name)).ToList(),
            allCorps.Select(c => ((long)c.Id, c.Name)).ToList());
    }

    /// <summary>Marks sales as not for profit, or takes the mark off, by their kind and id.</summary>
    public async Task SetNotForProfitAsync(IReadOnlyCollection<(string Kind, long SaleId)> sales, bool notForProfit, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        foreach (var (kind, saleId) in sales)
        {
            if (notForProfit)
            {
                // INSERT OR IGNORE: marking something already marked is not an error, and
                // a selection can legitimately contain a mix.
                await db.Database.ExecuteSqlAsync(
                    $"""INSERT INTO "SaleExclusions" ("Kind","SaleId","MarkedAt") VALUES ({kind},{saleId},{AppClock.UtcNow}) ON CONFLICT DO NOTHING""", ct).ConfigureAwait(false);
            }
            else
            {
                await db.Database.ExecuteSqlAsync(
                    $"""DELETE FROM "SaleExclusions" WHERE "Kind" = {kind} AND "SaleId" = {saleId}""", ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<Dictionary<long, string>> ResolveBuyersAsync(
        AppDbContext db, List<long> ids, Dictionary<long, string> chars, Dictionary<long, string> corps, CancellationToken ct)
    {
        var resolvedNames = new Dictionary<long, string>();
        if (ids.Count == 0) return resolvedNames;

        foreach (var u in await db.UniverseNames.AsNoTracking().Where(u => ids.Contains(u.EntityId)).ToListAsync(ct).ConfigureAwait(false))
            resolvedNames[u.EntityId] = u.Name;
        foreach (var id in ids)
            if (!resolvedNames.ContainsKey(id) && chars.TryGetValue(id, out var cn)) resolvedNames[id] = cn;
        foreach (var id in ids)
            if (!resolvedNames.ContainsKey(id) && corps.TryGetValue(id, out var on)) resolvedNames[id] = on;

        var missing = ids.Where(id => !resolvedNames.ContainsKey(id)).ToList();
        if (missing.Count == 0) return resolvedNames;

        try
        {
            var resolved = await names.ResolveNamesAsync(missing, ct).ConfigureAwait(false);
            foreach (var kv in resolved)
            {
                resolvedNames[kv.Key] = kv.Value;
                // INSERT OR IGNORE: the Sales Tracker and Sale Listing tools (and their refresh
                // timers) load concurrently, so two loads can resolve the same buyer at
                // once — a plain Add + SaveChanges then races on the unique EntityId. This makes the
                // shared-cache write idempotent and race-safe.
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO \"UniverseNames\" (\"EntityId\", \"Name\", \"Category\") VALUES ({kv.Key}, {kv.Value}, '') ON CONFLICT DO NOTHING", ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { errorLogger.Log(nameof(SalesHistory), "ResolveBuyers", ex); }

        return resolvedNames;
    }

    /// <summary>
    /// Whether ISK moving from <paramref name="buyer"/> to <paramref name="seller"/> is only the
    /// user paying themselves: the same party on both sides, or both sides <paramref name="ours"/>
    /// (the user's characters and personal corporations).
    ///
    /// <para>Such a trade is usually a zero-ISK move and never reached here; one with a price, a
    /// test or a transfer between the user's own wallets, counted as a sale with a profit that
    /// never left the user. A corporation that is not personal is another party: what it sells to
    /// the user, or buys from them, is a sale. Selling to itself is not.</para>
    /// </summary>
    internal static bool NotASale(long seller, long buyer, IReadOnlySet<long> ours) =>
        buyer > 0 && (buyer == seller || (ours.Contains(seller) && ours.Contains(buyer)));

    // Sum of the present values; null only when every item lacked a snapshot.
    private static double? SumOrNull(IEnumerable<double?> values)
    {
        double sum = 0; var any = false;
        foreach (var v in values) if (v.HasValue) { sum += v.Value; any = true; }
        return any ? sum : null;
    }

    private static DateTimeOffset ParseDate(string s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d : DateTimeOffset.MinValue;

    private sealed class MarketSaleDto
    {
        public long SaleId { get; set; } public long OwnerId { get; set; } public string OwnerType { get; set; } = "";
        public string DateStr { get; set; } = ""; public int TypeId { get; set; } public int Quantity { get; set; }
        public double UnitPrice { get; set; } public long BuyerId { get; set; } public string? Location { get; set; }
        public long LocationId { get; set; } public int IsStation { get; set; }
    }
    private sealed class ContractSaleDto
    {
        public long SaleId { get; set; } public long OwnerId { get; set; } public string OwnerType { get; set; } = "";
        public string DateStr { get; set; } = ""; public double Price { get; set; }
        public long BuyerId { get; set; } public string? Location { get; set; }
        public long LocationId { get; set; } public int IsStation { get; set; }
        public string? Title { get; set; }
    }
    private sealed class ContractItemDto
    {
        public long ContractId { get; set; } public int TypeId { get; set; } public long Quantity { get; set; }
    }
}
