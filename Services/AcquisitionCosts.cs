using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// What our own purchases paid for each item: total ISK over total units bought in the period
/// (Settings → Market, 30 days by default), market buys and single-type contracts together.
/// Only items we bought get one; everything else has none, and callers fall back to the market.
///
/// <para>Rebuilt whole before each daily price snapshot, which records the day's figure for the
/// Item Browser's history (TypePriceHistoryService).</para>
///
/// <para>⚠️ Purchases from ourselves are not acquisitions. Buying from an alt's sell order, or
/// accepting a contract a corp member of ours put up, moves items between our own wallets; counted,
/// it would put an internal transfer price into what things cost us. Any counterparty that is one
/// of our characters or corporations is left out.</para>
/// </summary>
public static class AcquisitionCosts
{
    public const int MinDays = 1, MaxDays = 365, DefaultDays = 30;

    public static int DaysOf(MarketDefaultSettings? d) =>
        Math.Clamp(d?.AcquisitionDays is > 0 and var n ? n : DefaultDays, MinDays, MaxDays);

    /// <summary>One bought lot: a market transaction or a contract.</summary>
    public sealed record Purchase(int TypeId, long Units, double Cost);

    /// <summary>Total over units per type, purchases of one type summed.</summary>
    public static Dictionary<int, (double UnitCost, long Units, double Total, int Count)> Average(
        IEnumerable<Purchase> purchases) =>
        purchases
            .Where(p => p.TypeId > 0 && p.Units > 0 && p.Cost > 0)
            .GroupBy(p => p.TypeId)
            .ToDictionary(g => g.Key, g =>
            {
                var units = g.Sum(p => p.Units);
                var total = g.Sum(p => p.Cost);
                return (total / units, units, total, g.Count());
            });

    public static async Task RecalculateAsync(AppDbContext db, CancellationToken ct = default)
    {
        var settings = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(d => d.Id == 1, ct);
        var days  = DaysOf(settings);
        var since = DateTimeOffset.UtcNow.AddDays(-days);

        var ourChars = (await db.Characters.AsNoTracking().Select(c => (long)c.Id).ToListAsync(ct)).ToHashSet();
        var ourCorps = (await db.Corporations.AsNoTracking().Select(c => (long)c.Id).ToListAsync(ct)).ToHashSet();
        bool Ours(long? id) => id is { } v && (ourChars.Contains(v) || ourCorps.Contains(v));

        var purchases = new List<Purchase>();

        // ── Market buys ───────────────────────────────────────────────────────
        // ⚠️ Raw SQL for the date: a DateTimeOffset in a LINQ Where does not translate on SQLite.
        // A character's purchase for the corporation is in the corporation's transactions too, so
        // the character's copy (not personal) is skipped, and the same transaction id is taken once.
        var bought = await db.Database.SqlQueryRaw<MarketBuy>(
                """
                SELECT "TransactionId", "OwnerType", "IsPersonal", "ClientId", "TypeId", "Quantity", "UnitPrice"
                FROM "EsiWalletTransactions" WHERE "IsBuy" = {0} AND "Date" >= {1}
                """, true, since)
            .ToListAsync(ct);
        foreach (var t in bought
                     .Where(t => t.OwnerType == "corporation" || t.IsPersonal)
                     .GroupBy(t => t.TransactionId).Select(g => g.First()))
        {
            if (Ours(t.ClientId)) continue;
            purchases.Add(new Purchase(t.TypeId, t.Quantity, (double)t.UnitPrice * t.Quantity));
        }

        // ── Contracts ─────────────────────────────────────────────────────────
        // A contract of one item type that changed hands in the period, between us and someone
        // else: one we accepted, paying its price for the items it offered; or one we put up
        // asking for items and paying the reward for them. Blueprint copies are left out — a copy
        // is bought for its runs, and a price per copy is not a price per unit.
        var contracts = (await db.EsiContracts.AsNoTracking()
                .Where(c => c.Type == "item_exchange" && c.Status == "finished" && c.ItemsPulled)
                .Select(c => new { c.ContractId, c.IssuerId, c.IssuerCorporationId, c.ForCorporation,
                                   c.AcceptorId, c.Price, c.Reward, c.DateAccepted, c.DateCompleted })
                .ToListAsync(ct))
            .Where(c => (c.DateCompleted ?? c.DateAccepted) is { } done && done >= since)
            .GroupBy(c => c.ContractId).Select(g => g.First())
            .ToList();
        if (contracts.Count > 0)
        {
            var ids = contracts.Select(c => c.ContractId).ToList();
            var items = (await db.EsiContractItems.AsNoTracking()
                    .Where(i => ids.Contains(i.ContractId))
                    .Select(i => new { i.ContractId, i.TypeId, i.Quantity, i.IsIncluded, i.IsBlueprintCopy })
                    .ToListAsync(ct))
                .GroupBy(i => i.ContractId)
                .ToDictionary(g => g.Key, g => g.ToList());

            foreach (var c in contracts)
            {
                if (!items.TryGetValue(c.ContractId, out var lines) || lines.Count == 0) continue;
                if (lines.Any(l => l.IsBlueprintCopy == true)) continue;
                if (lines.Select(l => l.TypeId).Distinct().Count() != 1) continue;

                var issuerOurs   = Ours(c.IssuerId) || (c.ForCorporation && Ours(c.IssuerCorporationId));
                var acceptorOurs = Ours(c.AcceptorId);
                if (issuerOurs == acceptorOurs) continue;   // between ourselves, or not ours at all

                var typeId = lines[0].TypeId;
                if (acceptorOurs && lines.All(l => l.IsIncluded) && c.Price > 0)
                    purchases.Add(new Purchase(typeId, lines.Sum(l => l.Quantity), (double)c.Price));
                else if (issuerOurs && lines.All(l => !l.IsIncluded) && c.Reward > 0 && c.Price == 0)
                    purchases.Add(new Purchase(typeId, lines.Sum(l => l.Quantity), (double)c.Reward));
            }
        }

        // ── Replace ───────────────────────────────────────────────────────────
        var now  = DateTimeOffset.UtcNow;
        var rows = Average(purchases).Select(kv => new AcquisitionCost
        {
            TypeId = kv.Key, UnitCost = kv.Value.UnitCost, Units = kv.Value.Units,
            TotalCost = kv.Value.Total, Purchases = kv.Value.Count, Days = days, UpdatedAt = now,
        }).ToList();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.AcquisitionCosts.ExecuteDeleteAsync(ct);
        if (rows.Count > 0)
        {
            db.AcquisitionCosts.AddRange(rows);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        await tx.CommitAsync(ct);
    }

    private sealed class MarketBuy
    {
        public long    TransactionId { get; set; }
        public string  OwnerType     { get; set; } = "";
        public bool    IsPersonal    { get; set; }
        public long    ClientId      { get; set; }
        public int     TypeId        { get; set; }
        public int     Quantity      { get; set; }
        public decimal UnitPrice     { get; set; }
    }
}
