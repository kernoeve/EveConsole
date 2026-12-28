using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A contract an order could be linked to, and what it is found by.</summary>
/// <param name="Party">Who is at the other end: who it goes to on one we sell by, who made it on one we buy by.</param>
/// <param name="Units">How many of each item it hands over, by type.</param>
/// <param name="ItemNames">What those are called, in English and as the screen names them.</param>
/// <param name="Contents">What it holds, briefly: its one item with the number of them, or the first and how many more.</param>
/// <param name="OrderRefs">The orders it is already on, by their codes.</param>
public sealed record OrderContract(int ContractId, bool Incoming, string Party, string Title, string Status, double Price,
    DateTimeOffset Issued, IReadOnlyDictionary<int, long> Units, IReadOnlyList<string> ItemNames, string Contents,
    IReadOnlyList<string> OrderRefs)
{
    /// <summary>Its contents and its price, in one line. The whole price: it is what tells two alike apart.</summary>
    public string Headline => string.Format(SalesText.FoundContractHeadline, Contents, IskText.Full(Price));

    /// <summary>Who with, where it stands, when it was made, its number.</summary>
    public string Detail => string.Format(Incoming ? SalesText.FoundContractFrom : SalesText.FoundContractTo,
        Party, ContractWords.StatusLabel(Status), Issued.ToLocalTime().ToString(CommonText.DateMonthDayYear), ContractId);

    /// <summary>Which orders have it already, or nothing.</summary>
    public string OnOrders => OrderRefs.Count == 0 ? ""
        : string.Format(SalesText.FoundContractOnOrder, string.Join(CommonText.ListSeparator, OrderRefs));

    /// <summary>The ordered item, at the order's number of units and its price.</summary>
    public bool IsExact(int typeId, int units, double price) =>
        typeId > 0 && price > 0 && Units.GetValueOrDefault(typeId) == units && Math.Abs(Price - price) < 0.01;
}

/// <summary>
/// Finds the contract an order is on, for linking the two by hand when
/// <see cref="OrderFulfilmentService"/> cannot tell they belong together.
/// </summary>
public sealed class OrderContractFinder(IDbContextFactory<AppDbContext> dbFactory, ContractNameResolver names)
{
    /// <summary>How far back a search reaches, the newest first. An older one is still linked by its number.</summary>
    private const int Newest = 1000;

    /// <summary>
    /// Our item exchanges an order could be on, the newest first: those made out to us for an order we
    /// buy, those we issued for one we sell. Not those withdrawn or gone past their expiry — the
    /// order would let go of one again at the next pass.
    /// </summary>
    public async Task<List<OrderContract>> ListAsync(bool incoming, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ours  = await OrderFulfilmentService.OurIdsAsync(db, ct).ConfigureAwait(false);
        var us    = ours.Characters.Concat(ours.Corporations).ToList();
        var corps = ours.Corporations.Select(id => (int)id).ToList();
        var chars = ours.Characters.ToList();

        // ⚠️ A store may have its Buy contracts made out to somebody who is not one of us, a corporation
        // whose contracts we only see. The match takes those, so they are found here too.
        if (incoming)
            us.AddRange(await db.Stores.AsNoTracking().Where(s => s.BuyAssigneeId != 0)
                .Select(s => s.BuyAssigneeId).ToListAsync(ct).ConfigureAwait(false));

        var open = db.EsiContracts.AsNoTracking()
            .Where(c => c.OwnerType != "public" && c.Type == "item_exchange"
                     && (c.Status == "outstanding" || c.Status == "in_progress" || c.Status == "finished" || c.Status == "rejected"));
        open = incoming
            ? open.Where(c => c.AssigneeId != null && us.Contains(c.AssigneeId.Value))
            : open.Where(c => chars.Contains(c.IssuerId) || corps.Contains(c.IssuerCorporationId));

        // ⚠️ The newest by number, which grows with time: SQLite cannot be asked to order by a date.
        // A contract is a row for each of us who can see it, so the numbers first and then their rows.
        var ids = await open.Select(c => c.ContractId).Distinct().OrderByDescending(id => id).Take(Newest)
            .ToListAsync(ct).ConfigureAwait(false);
        if (ids.Count == 0) return [];

        var now = AppClock.UtcNow;
        var contracts = (await db.EsiContracts.AsNoTracking()
                .Where(c => c.OwnerType != "public" && ids.Contains(c.ContractId)).ToListAsync(ct).ConfigureAwait(false))
            // The most settled row speaks for it: each is only as fresh as its owner's last poll.
            .GroupBy(c => c.ContractId).Select(g => g.OrderBy(c => OrderFulfilmentService.Settledness(c.Status)).First())
            .Where(c => c.Status is "outstanding" or "in_progress" or "finished" or "rejected" && !ContractWords.IsExpired(c.Status, c.DateExpired))
            .OrderByDescending(c => c.ContractId)
            .ToList();

        ids = contracts.Select(c => c.ContractId).ToList();
        var items = (await db.EsiContractItems.AsNoTracking()
                .Where(i => ids.Contains(i.ContractId) && i.IsIncluded).ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(i => i.ContractId);
        var typeNames = await db.TypeNamesAsync(items.SelectMany(g => g).Select(i => i.TypeId).Distinct().ToList(), ct).ConfigureAwait(false);
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);

        var refs = (await db.TrackedOrders.AsNoTracking().Where(o => o.LinkedContractId != null)
                .ToListAsync(ct).ConfigureAwait(false))
            .SelectMany(o => OrderContractLinks.Ids(o).Select(id => (Id: id, Ref: o.OrderRef.Length > 0 ? o.OrderRef : o.Buyer)))
            .Where(x => x.Ref.Length > 0)
            .ToLookup(x => x.Id, x => x.Ref);

        long PartyOf(ContractRecord c) => incoming ? ContractWords.From(c) : c.AssigneeId ?? 0;
        var parties = await names.ResolveAsync(contracts.Select(PartyOf)).ConfigureAwait(false);

        return [.. contracts.Select(c =>
        {
            var held = items[c.ContractId].OrderBy(i => i.RecordId).ToList();
            var party = PartyOf(c);
            return new OrderContract(c.ContractId, incoming,
                Party:     party > 0 ? ContractWords.Party(party, parties) : MarketText.AvailabilityPublic,
                Title:     c.Title ?? "",
                Status:    c.Status,
                Price:     (double)c.Price,
                Issued:    c.DateIssued,
                Units:     held.GroupBy(i => i.TypeId).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity)),
                ItemNames: [.. held.Select(i => i.TypeId).Distinct().SelectMany(id => new[] { typeNames.GetValueOrDefault(id, ""), ContractWords.ItemName(id, typeNames) }).Distinct()],
                Contents:  ContentsOf(held, typeNames, c.Title),
                OrderRefs: [.. refs[c.ContractId].Distinct()]);
        })];
    }

    /// <summary>⚠️ One item over several stacks is one item: 233 parts in three stacks read as "and 2 more".</summary>
    private static string ContentsOf(List<ContractItem> held, IReadOnlyDictionary<int, string> typeNames, string? title)
    {
        var types = held.GroupBy(i => i.TypeId).Select(g => (Type: g.Key, Units: g.Sum(i => i.Quantity))).ToList();
        return types.Count switch
        {
            0 => string.IsNullOrWhiteSpace(title) ? "—" : title,
            1 => $"{ContractWords.ItemName(types[0].Type, typeNames)} ×{types[0].Units:N0}",
            _ => string.Format(MarketText.ContractContentsAndMore, ContractWords.ItemName(types[0].Type, typeNames), types.Count - 1),
        };
    }

    /// <summary>
    /// The contracts that answer what was typed, the likeliest for this order first: its item, units
    /// and price; then its item and units; then its item; then the rest, the newest first in each.
    ///
    /// <para>Every word has to be found somewhere — an item, who the contract is with, its title, its
    /// number, an order it is on. With nothing typed, those holding the ordered item are offered, or
    /// the newest when no item is chosen yet.</para>
    /// </summary>
    public static List<OrderContract> Search(IEnumerable<OrderContract> contracts, string? text,
        int typeId, int units, double price, int limit = 50)
    {
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int Rank(OrderContract c) =>
            c.IsExact(typeId, units, price) ? 0
            : typeId > 0 && c.Units.GetValueOrDefault(typeId) == units ? 1
            : c.Units.ContainsKey(typeId) ? 2 : 3;

        return contracts
            .Where(c => words.Length > 0
                ? words.All(w => Holds(c, w))
                : typeId <= 0 || c.Units.ContainsKey(typeId))
            .OrderBy(Rank).ThenByDescending(c => c.ContractId)
            .Take(limit)
            .ToList();
    }

    private static bool Holds(OrderContract c, string word)
    {
        bool In(string s) => s.Contains(word, StringComparison.CurrentCultureIgnoreCase);
        return In(c.Party) || In(c.Title) || c.ItemNames.Any(In) || c.OrderRefs.Any(In)
            || c.ContractId.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(word, StringComparison.Ordinal);
    }
}
