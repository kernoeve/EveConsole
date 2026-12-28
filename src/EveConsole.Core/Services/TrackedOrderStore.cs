using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>An order as the add/edit dialog left it.</summary>
/// <param name="BuyerId">Zero when the buyer was typed rather than picked — an order predating
/// the picker, or a name the search could not reach.</param>
public record OrderDialogResult(int TypeId, string TypeName, int Units, string Buyer,
    string? EstimatedDate, double PurchasePrice, string Status, bool IsPriority = false,
    long BuyerId = 0, string BuyerType = "",
    /// <summary>The order's contracts, oldest first: those the match found, and any typed in by
    /// hand when it could not — several for an order delivered over several contracts. Empty
    /// removes them all.</summary>
    IReadOnlyList<int>? LinkedContractIds = null,
    /// <summary>Overrides the automatic settled date when the real one differs.</summary>
    string? CompletedOn = null,
    /// <summary>Free tags on the order. Null means "not edited here" and leaves them alone.</summary>
    IReadOnlyList<string>? Labels = null,
    /// <summary>An order we buy, so its contract is one made out to us. Told to the dialog, which
    /// does not change it.</summary>
    bool IsBuy = false);

/// <summary>An order, and what it takes to show it.</summary>
/// <param name="TypeName">English; null when the game's data has none.</param>
/// <param name="Store">The store it came through; empty for one typed in.</param>
/// <param name="UnitCost">What building one costs: on the day the order settled, or today. Null when nothing says.</param>
/// <param name="CostAsSettled">The cost is that of the day it settled.</param>
public sealed record TrackedOrderInfo(TrackedOrder Order, string? TypeName, string Store, double? UnitCost, bool CostAsSettled);

/// <summary>A contract an order is linked to: its title, where it stands, and when it was accepted.</summary>
public sealed record LinkedContract(string Title, string Status, DateTimeOffset? Accepted);

/// <summary>The orders of the Order Tracker, as somebody edits them there. <see cref="OrderFulfilmentService"/> moves them on.</summary>
public sealed class TrackedOrderStore(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>Every order, and by id the contracts they are linked to that have been polled.</summary>
    public async Task<(List<TrackedOrderInfo> Orders, Dictionary<int, LinkedContract> Contracts)> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var orders = await db.TrackedOrders.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);

        var typeIds = orders.Select(o => o.TypeId).Distinct().ToList();
        // ⚠️ Includes deleted stores. A soft-deleted shop keeps its row precisely so its
        // orders can still name it; filtering them out here would undo that.
        var storeNames = await db.Stores.AsNoTracking()
            .Select(s => new { s.Id, s.Name })
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct).ConfigureAwait(false);

        var typeNames = await db.TypeNamesAsync(typeIds, ct).ConfigureAwait(false);
        var buildCosts = await db.BuildCosts.AsNoTracking().Where(b => typeIds.Contains(b.TypeId))
            .ToDictionaryAsync(b => b.TypeId, b => (double)b.TotalCost, ct).ConfigureAwait(false);

        // Build cost is a moving number, so an order that has settled is judged against what the
        // item cost on the day it settled. Otherwise the profit shown against a months-old order
        // drifts every time its materials move, and stops describing the deal that was done.
        // Orders still open keep tracking the current cost.
        var settledTypeIds = orders.Where(o => o.CompletedOn is { Length: > 0 })
                                   .Select(o => o.TypeId).Distinct().ToList();

        // ⚠️ Only the type filter is pushed into SQL. Date is stored as text, so bounding it in
        // the query would mean leaning on string.CompareTo translation — for no gain, since what
        // comes back is one row per settled type per day.
        var history = await db.TypePriceSnapshots.AsNoTracking()
            .Where(s => settledTypeIds.Contains(s.TypeId) && s.BuildCost != null)
            .Select(s => new { s.TypeId, s.Date, s.BuildCost })
            .ToListAsync(ct).ConfigureAwait(false);

        var asOf = history.GroupBy(s => s.TypeId).ToDictionary(
            g => g.Key,
            g => g.Where(s => s.BuildCost is not null)
                  .Select(s => (s.Date, Value: s.BuildCost!.Value))
                  .OrderBy(s => s.Date, StringComparer.Ordinal)
                  .ToList());

        // That day, else the next day carrying a cost, else the last one before — the shared
        // rule, so this and the Sales Tracker cannot answer the same question differently.
        //
        // This used to look only backwards, which reports nothing at all on a database whose
        // snapshots all postdate the order. That is every new install, and it is why a build
        // cost went missing and a market price took its place.
        double? CostAsOf(int typeId, string? date)
            => date is { Length: > 0 } && asOf.TryGetValue(typeId, out var rows)
                ? TypePriceHistoryService.ValueAsOf(rows, date)
                : null;

        // Every linked contract's title and where it stands, so the column can name one
        // rather than print a bare number and the tip can say what each carries. A contract
        // without a title falls back to its id alone.
        var contractIds = orders.SelectMany(OrderContractLinks.Ids).Distinct().ToList();
        var contractInfo = contractIds.Count == 0
            ? new Dictionary<int, LinkedContract>()
            : (await db.EsiContracts.AsNoTracking()
                .Where(c => contractIds.Contains(c.ContractId))
                .Select(c => new { c.ContractId, c.Title, c.Status, c.DateAccepted })
                .ToListAsync(ct).ConfigureAwait(false))
                .GroupBy(c => c.ContractId)
                .ToDictionary(g => g.Key, g => new LinkedContract(
                    Title: g.Select(x => x.Title).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? "",
                    // ⚠️ The most settled owner row: rows are only as fresh as each owner's poll.
                    Status: g.OrderBy(x => OrderFulfilmentService.Settledness(x.Status)).First().Status,
                    Accepted: g.Max(x => x.DateAccepted)));

        return ([.. orders.Select(o =>
        {
            // As of the settled day when there is one, today's cost when there is not. A settled
            // order with no snapshot that far back — an order older than price history — falls
            // back to the current cost rather than showing nothing.
            var settled = CostAsOf(o.TypeId, o.CompletedOn);
            return new TrackedOrderInfo(o, typeNames.GetValueOrDefault(o.TypeId), storeNames.GetValueOrDefault(o.StoreId, ""),
                settled ?? (buildCosts.TryGetValue(o.TypeId, out var now) ? now : null), settled is not null);
        })], contractInfo);
    }

    /// <summary>The id the new order got.</summary>
    public async Task<int> AddAsync(OrderDialogResult r, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var order = new TrackedOrder
        {
            TypeId        = r.TypeId,
            Units         = r.Units,
            Buyer         = r.Buyer,
            BuyerId       = r.BuyerId,
            BuyerType     = r.BuyerType,
            EstimatedDate = r.EstimatedDate,
            PurchasePrice = r.PurchasePrice,
            Status        = r.Status,
            IsPriority    = r.IsPriority,
            CompletedOn   = r.CompletedOn ?? SettledOn(r.Status, null),
            // ⚠️ Kept. The dialog offers the box on a new order as on an edited one, and a
            // contract typed in here was silently dropped — the order then waited to be
            // matched against a contract the user had already named. Bare ids: the pass
            // counts what each carries.
            LinkedContracts  = OrderContractLinks.Format((r.LinkedContractIds ?? []).Select(id => new ContractLink(id, null))),
            LinkedContractId = r.LinkedContractIds is { Count: > 0 } typed ? typed[0] : null,
            // ⚠️ From the same pool as the store's, so a code identifies one order whichever
            // way it arrived. An order typed in after a conversation is still an order
            // somebody may ask about by number.
            OrderRef      = await OrderReference.NewAsync(db, ct).ConfigureAwait(false),
            CreatedAt     = AppClock.UtcNow,
        };
        db.TrackedOrders.Add(order);
        if (r.LinkedContractIds is { Count: > 0 } taken)
            await TakeContractsAsync(db, taken, orderId: 0, r.TypeId, ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return order.Id;
    }

    /// <summary>False when the order is gone.</summary>
    public async Task<bool> SaveAsync(int orderId, OrderDialogResult r, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var o = await db.TrackedOrders.FindAsync([orderId], ct).ConfigureAwait(false);
        if (o is null) return false;

        o.TypeId        = r.TypeId;
        o.Units         = r.Units;
        o.Buyer         = r.Buyer;
        o.BuyerId       = r.BuyerId;
        o.BuyerType     = r.BuyerType;
        o.EstimatedDate = r.EstimatedDate;
        o.PurchasePrice = r.PurchasePrice;
        // A date typed into the dialog wins outright; otherwise the automatic stamp applies.
        o.CompletedOn   = r.CompletedOn
                       ?? SettledOn(r.Status, o.Status == r.Status ? o.CompletedOn : null);
        o.Status        = r.Status;
        o.IsPriority    = r.IsPriority;

        // Contracts typed in by hand join those the poll found — the point of the field is the
        // case where the automatic match cannot see one, usually because it was cut before
        // the order was entered — and any taken out of the box are let go. The ones kept
        // keep the units the pass counted; a new one is a bare id until the pass counts it.
        var typed   = r.LinkedContractIds ?? [];
        var current = OrderContractLinks.Of(o);
        if (!typed.SequenceEqual(current.Select(l => l.ContractId)))
        {
            var added = typed.Where(id => current.All(l => l.ContractId != id)).ToList();
            var next  = current.Where(l => typed.Contains(l.ContractId))
                               .Concat(added.Select(id => new ContractLink(id, null)))
                               .ToList();
            o.LinkedContracts  = OrderContractLinks.Format(next);
            o.LinkedContractId = next.Count > 0 ? next[0].ContractId : null;
            // Unlinking drops the date the contracts supplied — unless the user typed one
            // in this same edit, which is an explicit instruction to keep that date.
            if (next.Count == 0 && r.CompletedOn is null) o.CompletedOn = null;
            if (added.Count > 0) await TakeContractsAsync(db, added, o.Id, o.TypeId, ct).ConfigureAwait(false);
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task DeleteAsync(int orderId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var o = await db.TrackedOrders.FindAsync([orderId], ct).ConfigureAwait(false);
        if (o is null) return;
        db.TrackedOrders.Remove(o);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The settled date for a hand-set status: today when the user marks an order completed or
    /// cancelled, nothing while it is pending.
    ///
    /// <para>⚠️ An existing date is kept rather than re-stamped, so editing something else about a
    /// completed order does not move the day it was settled — and a date the fulfilment poll took
    /// from a contract's acceptance survives an unrelated edit.</para>
    /// </summary>
    private static string? SettledOn(string status, string? existing)
        => status is "completed" or "canceled"
            ? existing ?? AppClock.LocalDateTime.ToString("yyyy-MM-dd")
            : null;

    /// <summary>
    /// Contracts attached by hand: each comes off any other PENDING order that holds every unit
    /// of it, to be matched or forecast afresh at the next pass. One with units to spare stays
    /// where it is as well — a contract of two can carry two orders for one.
    ///
    /// <para>⚠️ Attaching by hand is usually a correction — the match put the contract on the
    /// wrong order, or could not see it at all — and the pass honours every link it finds, so
    /// leaving a full one in place would have the new link count nothing, the units all being
    /// spoken for. A settled order is left alone: reopening history is the user's call, not a
    /// side effect of an edit.</para>
    /// </summary>
    private static async Task TakeContractsAsync(
        AppDbContext db, IReadOnlyCollection<int> contractIds, int orderId, int typeId, CancellationToken ct)
    {
        var others = (await db.TrackedOrders
                .Where(x => x.Id != orderId && x.Status == "pending" && x.LinkedContractId != null)
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(x => OrderContractLinks.Ids(x).Any(contractIds.Contains))
            .ToList();
        if (others.Count == 0) return;

        var offered = await db.EsiContractItems.AsNoTracking()
            .Where(i => contractIds.Contains(i.ContractId) && i.TypeId == typeId && i.IsIncluded)
            .GroupBy(i => i.ContractId)
            .Select(g => new { ContractId = g.Key, Units = g.Sum(i => i.Quantity) })
            .ToDictionaryAsync(x => x.ContractId, x => x.Units, ct).ConfigureAwait(false);

        foreach (var id in contractIds)
        {
            // What the others hold of it; a link not yet counted holds all of it.
            var held = others.Where(x => x.TypeId == typeId)
                .SelectMany(x => OrderContractLinks.Of(x).Where(l => l.ContractId == id))
                .Sum(l => l.Units is int units ? (long)units : long.MaxValue / 4);
            if (offered.GetValueOrDefault(id) - held > 0) continue;

            foreach (var other in others.Where(x => x.TypeId == typeId))
            {
                var links = OrderContractLinks.Of(other);
                var left  = links.Where(l => l.ContractId != id).ToList();
                if (left.Count == links.Count) continue;
                other.LinkedContracts  = OrderContractLinks.Format(left);
                other.LinkedContractId = left.Count > 0 ? left[0].ContractId : null;
            }
        }
    }
}
