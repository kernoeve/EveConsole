using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>Which journal entries. A null owner is all of the user's; the words are matched anywhere in the name, blank for any.</summary>
/// <param name="From">First moment, and <paramref name="Until"/> the first one after the end, within what <paramref name="Since"/> allows.</param>
public sealed record WalletJournalFilter(
    (string OwnerType, long OwnerId)? Owner, DateTimeOffset Since,
    string RefType = "", string OwnerName = "", string Division = "", DateTimeOffset? From = null, DateTimeOffset? Until = null);

/// <summary>Which market transactions, as <see cref="WalletJournalFilter"/>.</summary>
/// <param name="Bought">True for what was bought, false for what was sold, null for both.</param>
public sealed record WalletTransactionFilter(
    (string OwnerType, long OwnerId)? Owner, DateTimeOffset Since,
    string Item = "", bool? Bought = null, string Place = "", string OwnerName = "", string Division = "");

/// <param name="Total">How many there are in all, not only on this page.</param>
/// <param name="OwnerNames">Empty when one owner was asked for: every row is that owner's.</param>
/// <param name="Divisions">Corporation wallet divisions' names, by corporation and number.</param>
public sealed record WalletJournalPage(
    int Total, List<WalletJournalEntry> Entries,
    Dictionary<long, string> OwnerNames, Dictionary<(long, int), string> Divisions);

public sealed record WalletTransactionPage(
    int Total, List<WalletTransaction> Entries, Dictionary<int, string> TypeNames,
    Dictionary<long, string> OwnerNames, Dictionary<long, string> PlaceNames, Dictionary<(long, int), string> Divisions);

/// <summary>One side of the journal, paged.</summary>
/// <param name="Sum">Of every entry, not only the page's.</param>
public sealed record WalletFlowPage(
    int Total, decimal Sum, List<WalletJournalEntry> Entries,
    Dictionary<long, string> OwnerNames, Dictionary<(long, int), string> Divisions);

/// <summary>What came in and went out over a range, by the game's entry type and by day.</summary>
public sealed record WalletFlows(
    int Owners, Dictionary<string, RefTypeFlow> ByType, Dictionary<string, (decimal Income, decimal Expense)> ByDay);

/// <summary>
/// Balances, journal and market transactions of the user's characters and corporations.
/// <para>Everything pages in the database: a month on a busy corporation is a hundred thousand rows.</para>
/// </summary>
/// <remarks>⚠️ The orders these take are SQL, spliced in: they come from a screen's fixed list, never from what somebody typed.</remarks>
public sealed class WalletLedger(IDbContextFactory<AppDbContext> dbFactory)
{
    // ── Owners ────────────────────────────────────────────────────────────────

    private static async Task<(List<long> CharIds, List<long> PersonalCorpIds)> AllOwnerIdsAsync(AppDbContext db, CancellationToken ct)
    {
        var charIds         = await db.Characters.Select(c => c.Id).ToListAsync(ct).ConfigureAwait(false);
        var personalCorpIds = await db.Corporations.Where(c => c.IsPersonal).Select(c => (long)c.Id).ToListAsync(ct).ConfigureAwait(false);
        return (charIds, personalCorpIds);
    }

    /// <summary>Every wallet income and expense count: characters still signed in, and personal corporations.</summary>
    private static async Task<List<(string OwnerType, long OwnerId)>> SignedInOwnersAsync(AppDbContext db, CancellationToken ct)
    {
        var charIds = await db.Characters.AsNoTracking().Where(c => c.RefreshToken != "").Select(c => c.Id).ToListAsync(ct).ConfigureAwait(false);
        var corpIds = await db.Corporations.AsNoTracking().Where(c => c.IsPersonal).Select(c => (long)c.Id).ToListAsync(ct).ConfigureAwait(false);
        return [.. charIds.Select(id => ("character", id)), .. corpIds.Select(id => ("corporation", id))];
    }

    private static async Task<Dictionary<long, string>> OwnerNamesAsync(AppDbContext db, IEnumerable<long> ownerIds, CancellationToken ct)
    {
        var ids    = ownerIds.Distinct().ToList();
        var result = await db.Characters.AsNoTracking().Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        var corpIds = ids.Where(id => id <= int.MaxValue).Select(id => (int)id).ToList();
        foreach (var c in await db.Corporations.AsNoTracking().Where(c => corpIds.Contains(c.Id))
                     .Select(c => new { c.Id, c.Name }).ToListAsync(ct).ConfigureAwait(false))
            result[c.Id] = c.Name;
        return result;
    }

    /// <summary>Names of the wallet divisions of one corporation, or of the user's own ones.</summary>
    private static async Task<Dictionary<(long, int), string>> DivisionNamesAsync(
        AppDbContext db, (string OwnerType, long OwnerId)? owner, CancellationToken ct)
    {
        var corps = owner is { OwnerType: "corporation", OwnerId: var one } ? [one]
            : await db.Corporations.AsNoTracking().Where(c => c.IsPersonal).Select(c => (long)c.Id).ToListAsync(ct).ConfigureAwait(false);
        var divisions = await db.EsiCorpDivisions.AsNoTracking()
            .Where(d => corps.Contains(d.CorporationId) && d.DivisionType == "wallet").ToListAsync(ct).ConfigureAwait(false);
        return divisions.Where(d => !string.IsNullOrWhiteSpace(d.Name)).ToDictionary(d => (d.CorporationId, d.Division), d => d.Name);
    }

    // ── Balances ──────────────────────────────────────────────────────────────

    /// <summary>What one owner has, or all of the user's together.</summary>
    public async Task<double> BalanceAsync((string OwnerType, long OwnerId)? owner, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<(string OwnerType, long OwnerId)> owners;
        if (owner is { } one) owners = [one];
        else
        {
            var (charIds, corpIds) = await AllOwnerIdsAsync(db, ct).ConfigureAwait(false);
            owners = [.. charIds.Select(id => ("character", id)), .. corpIds.Select(id => ("corporation", id))];
        }

        var total = 0.0;
        // The balance is TEXT in SQLite: it must be cast to add it up.
        foreach (var (type, id) in owners)
            total += await db.Database.SqlQuery<double>(
                $"""
                 SELECT COALESCE(SUM(CAST("Balance" AS DOUBLE PRECISION)), 0.0) AS "Value"
                 FROM "EsiWalletBalances"
                 WHERE "OwnerId" = {id} AND "OwnerType" = {type}
                 """).SingleAsync(ct).ConfigureAwait(false);
        return total;
    }

    /// <summary>A corporation's wallet divisions: what it calls them, and what each holds.</summary>
    public async Task<(Dictionary<int, string> Names, Dictionary<int, decimal> Balances)> DivisionsAsync(long corporationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var names = await db.EsiCorpDivisions.AsNoTracking()
            .Where(d => d.CorporationId == corporationId && d.DivisionType == "wallet")
            .ToDictionaryAsync(d => d.Division, d => d.Name, ct).ConfigureAwait(false);
        var balances = await db.EsiWalletBalances.AsNoTracking()
            .Where(b => b.OwnerId == corporationId && b.OwnerType == "corporation")
            .ToDictionaryAsync(b => b.Division, b => b.Balance, ct).ConfigureAwait(false);
        return (names, balances);
    }

    // ── What came in and went out ─────────────────────────────────────────────

    /// <summary>
    /// Totals by the game's entry type since <paramref name="since"/>. ISK moved between the user's own wallets is left
    /// out, also for one owner: a transfer from an alt is no more that character's income than it is the user's. See
    /// <see cref="WalletJournalTotals"/>.
    /// </summary>
    public async Task<Dictionary<string, RefTypeFlow>> TotalsByTypeAsync(
        (string OwnerType, long OwnerId)? owner, DateTimeOffset since, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<(string OwnerType, long OwnerId)> owners;
        if (owner is { } one) owners = [one];
        else
        {
            var (charIds, corpIds) = await AllOwnerIdsAsync(db, ct).ConfigureAwait(false);
            owners = [.. charIds.Select(id => ("character", id)), .. corpIds.Select(id => ("corporation", id))];
        }
        return await WalletJournalTotals.ByRefTypeAsync(db, owners, since, ct: ct).ConfigureAwait(false);
    }

    /// <summary>The same by type and by day, for one owner or everyone signed in.</summary>
    public async Task<WalletFlows> FlowsAsync(
        (string OwnerType, long OwnerId)? owner, DateTimeOffset from, DateTimeOffset? until, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var owners = owner is { } one ? [one] : await SignedInOwnersAsync(db, ct).ConfigureAwait(false);
        return new WalletFlows(owners.Count,
            await WalletJournalTotals.ByRefTypeAsync(db, owners, from, until: until, ct: ct).ConfigureAwait(false),
            await WalletJournalTotals.ByDayAsync(db, owners, from, until: until, ct: ct).ConfigureAwait(false));
    }

    /// <summary>One page of the income (amounts above zero) or the expense (below), for one owner or everyone signed in.</summary>
    public async Task<WalletFlowPage> FlowPageAsync(
        (string OwnerType, long OwnerId)? owner, DateTimeOffset? from, DateTimeOffset? until, bool income,
        string orderBy, int page, int pageSize, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var (where, ps) = await FlowWhereAsync(db, owner, from, until, income, ct).ConfigureAwait(false);
        var pars = ps.ToArray();

#pragma warning disable EF1002, EF1003
        // Spliced: the owner ids and the internal-transfer filter are the database's own integers and this class's own
        // SQL; every value that varies is a parameter.
        var totals = await db.Database.SqlQueryRaw<TotalRow>(
            $"SELECT COUNT(*) AS \"Count\", COALESCE(SUM(CAST(\"Amount\" AS DOUBLE PRECISION)), 0.0) AS \"Sum\" FROM \"EsiWalletJournal\" WHERE {where}",
            pars).SingleAsync(ct).ConfigureAwait(false);
        var entries = totals.Count == 0 ? [] : await db.EsiWalletJournal.FromSqlRaw(   // NOSONAR - owner ids are the database's integers, the sort is one of a fixed list, paging is ints; chosen values are parameters.
                $"SELECT * FROM \"EsiWalletJournal\" WHERE {where} ORDER BY {orderBy} LIMIT {pageSize} OFFSET {Paging.Offset(totals.Count, page, pageSize)}",
                pars).AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002, EF1003

        return new WalletFlowPage((int)totals.Count, (decimal)totals.Sum, entries,
            await OwnerNamesAsync(db, entries.Select(e => e.OwnerId), ct).ConfigureAwait(false),
            await DivisionNamesAsync(db, null, ct).ConfigureAwait(false));
    }

    private sealed class TotalRow { public long Count { get; set; } public double Sum { get; set; } }

    /// <summary>The owner or owners, the dates, the sign, and no transfers between the user's own wallets.</summary>
    private static async Task<(string Where, List<object> Parameters)> FlowWhereAsync(
        AppDbContext db, (string OwnerType, long OwnerId)? owner, DateTimeOffset? from, DateTimeOffset? until, bool income, CancellationToken ct)
    {
        var parts = new List<string>();
        var ps    = new List<object>();

        var owners = owner is { } one ? [one] : await SignedInOwnersAsync(db, ct).ConfigureAwait(false);
        var chars  = owners.Where(o => o.OwnerType == "character").Select(o => o.OwnerId).ToList();
        var corps  = owners.Where(o => o.OwnerType == "corporation").Select(o => o.OwnerId).ToList();
        var conds  = new List<string>();
        if (chars.Count > 0) conds.Add($"(\"OwnerType\" = 'character' AND \"OwnerId\" IN ({string.Join(",", chars)}))");
        if (corps.Count > 0) conds.Add($"(\"OwnerType\" = 'corporation' AND \"OwnerId\" IN ({string.Join(",", corps)}))");
        parts.Add(conds.Count > 0 ? "(" + string.Join(" OR ", conds) + ")" : "1=0");

        if (from  is { } first) { parts.Add($"\"Date\" >= {{{ps.Count}}}"); ps.Add(first); }
        if (until is { } end)   { parts.Add($"\"Date\" < {{{ps.Count}}}");  ps.Add(end); }

        parts.Add(income ? "CAST(\"Amount\" AS DOUBLE PRECISION) > 0" : "CAST(\"Amount\" AS DOUBLE PRECISION) < 0");

        // The same exclusion the totals make, so the two agree to the ISK.
        var where = string.Join(" AND ", parts)
                  + WalletJournalTotals.ExcludeInternalTransfers(await WalletJournalTotals.PlayerPartyIdsAsync(db, ct).ConfigureAwait(false));
        return (where, ps);
    }

    // ── Journal ───────────────────────────────────────────────────────────────

    /// <summary>One page of the journal; a page past the end is the last one.</summary>
    public async Task<WalletJournalPage> JournalPageAsync(WalletJournalFilter filter, string orderBy, int page, int pageSize, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var (where, ps) = await JournalWhereAsync(db, filter, ct).ConfigureAwait(false);
        var pars = ps.ToArray();
        var baseSql = $"SELECT * FROM \"EsiWalletJournal\" WHERE {where}";

#pragma warning disable EF1002, EF1003
        var total = await db.EsiWalletJournal.FromSqlRaw(baseSql, pars).AsNoTracking().CountAsync(ct).ConfigureAwait(false);   // NOSONAR - JournalWhereAsync: fixed SQL, chosen values as parameters, owner ids as integers.
        var entries = total == 0 ? [] : await db.EsiWalletJournal.FromSqlRaw(   // NOSONAR - the same WHERE, a sort from a fixed list and paging as ints.
                baseSql + $" ORDER BY {orderBy} LIMIT {pageSize} OFFSET {Paging.Offset(total, page, pageSize)}",
                pars).AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002, EF1003

        return new WalletJournalPage(total, entries,
            filter.Owner is null ? await OwnerNamesAsync(db, entries.Select(r => r.OwnerId), ct).ConfigureAwait(false) : [],
            await DivisionNamesAsync(db, filter.Owner, ct).ConfigureAwait(false));
    }

    private static async Task<(string Where, List<object> Parameters)> JournalWhereAsync(
        AppDbContext db, WalletJournalFilter f, CancellationToken ct)
    {
        var parts = new List<string>();
        var ps    = new List<object>();

        if (f.Owner is { } one)
        {
            int ti = ps.Count; ps.Add(one.OwnerType);  parts.Add($"\"OwnerType\" = {{{ti}}}");
            int oi = ps.Count; ps.Add(one.OwnerId);    parts.Add($"\"OwnerId\" = {{{oi}}}");
        }
        else
        {
            var (charIds, corpIds) = await AllOwnerIdsAsync(db, ct).ConfigureAwait(false);
            var conds = new List<string>();
            // ⚠️ Quoted. An unquoted identifier is folded to lower case by PostgreSQL, and
            // the column is OwnerType, so the query failed with 'column "ownertype" does not
            // exist' — the lower-case spelling in the error being the tell. SQLite is
            // case-insensitive about it, which is why these two survived the quoting pass.
            if (charIds.Count > 0) conds.Add($"(\"OwnerType\"='character' AND \"OwnerId\" IN ({string.Join(",", charIds)}))");
            if (corpIds.Count > 0) conds.Add($"(\"OwnerType\"='corporation' AND \"OwnerId\" IN ({string.Join(",", corpIds)}))");
            parts.Add(conds.Count > 0 ? "(" + string.Join(" OR ", conds) + ")" : "1=0");
        }

        int ci = ps.Count; ps.Add(f.Since); parts.Add($"\"Date\" >= {{{ci}}}");

        var typeF = f.RefType.Trim();
        if (typeF.Length > 0)
        {
            int i = ps.Count; ps.Add("%" + typeF.Replace(' ', '_') + "%");
            parts.Add($"\"RefType\" LIKE {{{i}}}");
        }

        var ownerF = f.OwnerName.Trim();
        if (ownerF.Length > 0)
        {
            int i = ps.Count; ps.Add("%" + ownerF + "%");
            int j = ps.Count; ps.Add("%" + ownerF + "%");
            parts.Add($"\"OwnerId\" IN (SELECT \"Id\" FROM \"Characters\" WHERE \"Name\" LIKE {{{i}}} "
                    + $"UNION SELECT \"Id\" FROM \"Corporations\" WHERE \"Name\" LIKE {{{j}}})");
        }

        var divF = f.Division.Trim();
        if (divF.Length > 0)
        {
            int i = ps.Count; ps.Add("%" + divF + "%");
            int j = ps.Count; ps.Add("%" + divF + "%");
            parts.Add($"(\"Division\" IN (SELECT \"Division\" FROM \"EsiCorpDivisions\" WHERE \"DivisionType\"='wallet' AND \"Name\" LIKE {{{i}}}) "
                    + $"OR CAST(\"Division\" AS TEXT) LIKE {{{j}}})");
        }

        if (f.From  is { } from)  { int i = ps.Count; ps.Add(from);  parts.Add($"\"Date\" >= {{{i}}}"); }
        if (f.Until is { } until) { int i = ps.Count; ps.Add(until); parts.Add($"\"Date\" < {{{i}}}"); }

        return (string.Join(" AND ", parts), ps);
    }

    // ── Market transactions ───────────────────────────────────────────────────

    /// <summary>One page of the market transactions; a page past the end is the last one.</summary>
    public async Task<WalletTransactionPage> TransactionPageAsync(
        WalletTransactionFilter filter, string orderBy, int page, int pageSize, CancellationToken ct = default)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var (baseInner, ps) = await TransactionBaseAsync(db, filter, ct).ConfigureAwait(false);
        var where   = TransactionWhere(filter, ps);
        var pars    = ps.ToArray();
        var wrapped = $"SELECT * FROM ({baseInner}) x WHERE {where}";

#pragma warning disable EF1002, EF1003
        var total = await db.EsiWalletTransactions.FromSqlRaw(wrapped, pars).AsNoTracking().CountAsync(ct).ConfigureAwait(false);   // NOSONAR - TransactionBaseAsync/TransactionWhere: fixed SQL, chosen values as parameters, ids as integers.
        var entries = total == 0 ? [] : await db.EsiWalletTransactions.FromSqlRaw(   // NOSONAR - the same query, a sort from a fixed list and paging as ints.
                wrapped + $" ORDER BY {orderBy} LIMIT {pageSize} OFFSET {Paging.Offset(total, page, pageSize)}",
                pars).AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002, EF1003

        return new WalletTransactionPage(total, entries,
            await db.TypeNamesAsync(entries.Select(r => r.TypeId), ct).ConfigureAwait(false),
            filter.Owner is null ? await OwnerNamesAsync(db, entries.Select(r => r.OwnerId), ct).ConfigureAwait(false) : [],
            await db.PlaceNamesAsync(entries.Select(r => r.LocationId), ct).ConfigureAwait(false),
            await DivisionNamesAsync(db, filter.Owner, ct).ConfigureAwait(false));
    }

    // Base row set (owner + period), deduplicated across owners so a shared TransactionId shows once.
    private static async Task<(string Sql, List<object> Parameters)> TransactionBaseAsync(
        AppDbContext db, WalletTransactionFilter f, CancellationToken ct)
    {
        var ps = new List<object>();
        if (f.Owner is { } one)
        {
            int oi = ps.Count; ps.Add(one.OwnerId);
            int ti = ps.Count; ps.Add(one.OwnerType);
            int ci = ps.Count; ps.Add(f.Since);
            return ($"SELECT * FROM \"EsiWalletTransactions\" WHERE \"OwnerId\" = {{{oi}}} AND \"OwnerType\" = {{{ti}}} AND \"Date\" >= {{{ci}}}", ps);
        }

        var (charIds, corpIds) = await AllOwnerIdsAsync(db, ct).ConfigureAwait(false);
        var conds = new List<string>();
        if (charIds.Count > 0) conds.Add($"(\"OwnerType\"='character' AND \"OwnerId\" IN ({string.Join(",", charIds)}))");
        if (corpIds.Count > 0) conds.Add($"(\"OwnerType\"='corporation' AND \"OwnerId\" IN ({string.Join(",", corpIds)}))");
        string ownerCond = conds.Count > 0 ? "(" + string.Join(" OR ", conds) + ")" : "1=0";
        int cix = ps.Count; ps.Add(f.Since);

        // Corp row wins over the character copy of the same transaction. The inner query is
        // named ("d"): PostgreSQL before 16 refuses a subquery in FROM that has no alias.
        string sql =
            "SELECT \"TransactionId\",\"OwnerId\",\"OwnerType\",\"Division\",\"Date\",\"ClientId\"," +
            "\"LocationId\",\"Quantity\",\"TypeId\",\"UnitPrice\",\"IsBuy\",\"IsPersonal\",\"JournalRefId\" " +
            "FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY \"TransactionId\" " +
            "ORDER BY CASE WHEN \"OwnerType\"='corporation' THEN 0 ELSE 1 END) AS rn " +
            $"FROM \"EsiWalletTransactions\" WHERE {ownerCond} AND \"Date\" >= {{{cix}}}) d WHERE rn = 1";
        return (sql, ps);
    }

    private static string TransactionWhere(WalletTransactionFilter f, List<object> ps)
    {
        var parts = new List<string>();

        var itemF = f.Item.Trim();
        if (itemF.Length > 0)
        {
            // The English name, or the name the grid shows: the types whose name in the interface
            // language holds the text are added by id, as integer literals.
            var shownIds = SdeNames.Find(SdeNameKind.Type, itemF);
            var orShown  = shownIds.Count == 0 ? ""
                : $" OR x.\"TypeId\" IN ({string.Join(",", shownIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)))})";
            int i = ps.Count; ps.Add("%" + itemF + "%");
            parts.Add($"(x.\"TypeId\" IN (SELECT \"TypeId\" FROM \"SdeTypes\" WHERE \"Name\" LIKE {{{i}}}){orShown})");
        }

        if (f.Bought is true)       parts.Add("x.\"IsBuy\" = TRUE");
        else if (f.Bought is false) parts.Add("x.\"IsBuy\" = FALSE");

        var locF = f.Place.Trim();
        if (locF.Length > 0)
        {
            // The English name, or the name the grid shows: the NPC stations whose name in the
            // interface language holds the text are added by id, as integer literals.
            var shownIds = SdeNames.Find(SdeNameKind.Station, locF);
            var orShown  = shownIds.Count == 0 ? ""
                : $" OR x.\"LocationId\" IN ({string.Join(",", shownIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)))})";
            int i = ps.Count; ps.Add("%" + locF + "%");
            int j = ps.Count; ps.Add("%" + locF + "%");
            parts.Add($"(x.\"LocationId\" IN (SELECT \"StationId\" FROM \"SdeStations\" WHERE \"Name\" LIKE {{{i}}} "
                    + $"UNION SELECT \"StructureId\" FROM \"EsiStructureNames\" WHERE \"Name\" LIKE {{{j}}}){orShown})");
        }

        var ownerF = f.OwnerName.Trim();
        if (ownerF.Length > 0)
        {
            int i = ps.Count; ps.Add("%" + ownerF + "%");
            int j = ps.Count; ps.Add("%" + ownerF + "%");
            parts.Add($"x.\"OwnerId\" IN (SELECT \"Id\" FROM \"Characters\" WHERE \"Name\" LIKE {{{i}}} "
                    + $"UNION SELECT \"Id\" FROM \"Corporations\" WHERE \"Name\" LIKE {{{j}}})");
        }

        var divF = f.Division.Trim();
        if (divF.Length > 0)
        {
            int i = ps.Count; ps.Add("%" + divF + "%");
            int j = ps.Count; ps.Add("%" + divF + "%");
            parts.Add($"(x.\"Division\" IN (SELECT \"Division\" FROM \"EsiCorpDivisions\" WHERE \"DivisionType\"='wallet' AND \"Name\" LIKE {{{i}}}) "
                    + $"OR CAST(x.\"Division\" AS TEXT) LIKE {{{j}}})");
        }

        return parts.Count > 0 ? string.Join(" AND ", parts) : "1=1";
    }
}
