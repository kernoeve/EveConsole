using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// What our own purchases paid for each item: total ISK over total units bought in the period
/// (Settings → Market, 30 days by default), market buys and single-type contracts together.
/// Only items we bought get one; everything else has none, and callers fall back to the market.
/// Ore, ice and compressed gas also count toward what they refine into (<see cref="Refined"/>).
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

    /// <summary>What a bought type turns into: units per batch and the loss on the way.</summary>
    public sealed record Refining(int PortionSize, double Yield, IReadOnlyList<(int TypeId, int Quantity)> Outputs);

    private const int AsteroidCategory   = 25;    // ore, moon ore, ice; compressed or not
    private const int CompressedGasGroup = 4168;  // decompresses into the gas it came from

    /// <summary>
    /// Each purchase of ore, ice or compressed gas as purchases of what it turns into, at the
    /// yields the rest of the app assumes (MaterialSubstitutionService: 90.63% refining, 95%
    /// gas decompression).
    ///
    /// <para>Ore gives several things at once, so the price paid is split between them by what
    /// each share is worth on the market now: an ore whose output is 80% Tritanium by value puts
    /// 80% of its cost on the Tritanium. If any output has no market price the split can't be made
    /// and the purchase adds nothing; one output takes the whole cost and needs no price.</para>
    /// </summary>
    public static IEnumerable<Purchase> Refined(
        IEnumerable<Purchase> purchases,
        IReadOnlyDictionary<int, Refining> refining,
        IReadOnlyDictionary<int, double> prices)
    {
        foreach (var p in purchases)
        {
            if (p.Units <= 0 || p.Cost <= 0 || !refining.TryGetValue(p.TypeId, out var r)) continue;

            var batches = (double)p.Units / Math.Max(1, r.PortionSize);
            var outs = r.Outputs
                .Select(o => (o.TypeId, Units: (long)Math.Round(batches * o.Quantity * r.Yield)))
                .Where(o => o.Units > 0)
                .ToList();
            if (outs.Count == 0) continue;

            var weights = outs.Count == 1
                ? [1.0]
                : outs.Select(o => prices.TryGetValue(o.TypeId, out var v) && v > 0 ? o.Units * v : 0).ToArray();
            if (weights.Any(w => w <= 0)) continue;

            var sum = weights.Sum();
            for (var i = 0; i < outs.Count; i++)
                yield return new Purchase(outs[i].TypeId, outs[i].Units, p.Cost * weights[i] / sum);
        }
    }

    private static async Task<Dictionary<int, Refining>> LoadRefiningAsync(
        AppDbContext db, HashSet<int> bought, CancellationToken ct)
    {
        if (bought.Count == 0) return [];
        var ids = bought.ToList();

        var sources = await db.SdeTypes.AsNoTracking()
            .Where(t => ids.Contains(t.TypeId)
                     && (t.GroupId == CompressedGasGroup
                         || db.SdeGroups.Any(g => g.GroupId == t.GroupId && g.CategoryId == AsteroidCategory)))
            .Select(t => new { t.TypeId, t.GroupId, t.PortionSize })
            .ToListAsync(ct);
        if (sources.Count == 0) return [];

        var sourceIds = sources.Select(s => s.TypeId).ToList();
        var materials = (await db.SdeTypeMaterials.AsNoTracking()
                .Where(m => sourceIds.Contains(m.TypeId) && m.Quantity > 0)
                .Select(m => new { m.TypeId, m.MaterialTypeId, m.Quantity })
                .ToListAsync(ct))
            .GroupBy(m => m.TypeId)
            .ToDictionary(g => g.Key, g => g.Select(m => (m.MaterialTypeId, m.Quantity)).ToList());

        var result = new Dictionary<int, Refining>();
        foreach (var s in sources)
        {
            if (!materials.TryGetValue(s.TypeId, out var outs)) continue;
            var yieldRate = s.GroupId == CompressedGasGroup
                ? MaterialSubstitutionService.DecompressionYield
                : MaterialSubstitutionService.RefiningYield;
            result[s.TypeId] = new Refining(Math.Max(1, s.PortionSize), yieldRate, outs);
        }
        return result;
    }

    /// <summary>Market value per unit, from the market and price type Net Worth uses.</summary>
    private static async Task<Dictionary<int, double>> LoadPricesAsync(
        AppDbContext db, MarketDefaultSettings? settings, HashSet<int> typeIds, CancellationToken ct)
    {
        if (settings?.AssetValueConfigId is not { } cfg || typeIds.Count == 0) return [];
        var ids = typeIds.ToList();
        var rows = await db.MarketItemPrices.AsNoTracking()
            .Where(m => m.ConfigId == cfg && ids.Contains(m.TypeId))
            .Select(m => new { m.TypeId, m.BuyPrice, m.SellPrice, m.Midpoint })
            .ToListAsync(ct);
        return rows.ToDictionary(m => m.TypeId, m => settings.AssetValuePriceType switch
        {
            MarketPriceType.Buy  => m.BuyPrice,
            MarketPriceType.Sell => m.SellPrice,
            _                    => m.Midpoint,
        });
    }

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

        // ── Refined ───────────────────────────────────────────────────────────
        // Minerals, moon materials, ice products and gas mostly arrive as ore or compressed gas
        // bought at a hub, so those purchases also count toward what they turn into.
        var refining = await LoadRefiningAsync(db, purchases.Select(p => p.TypeId).ToHashSet(), ct);
        if (refining.Count > 0)
        {
            var outputs = refining.Values.SelectMany(r => r.Outputs.Select(o => o.TypeId)).ToHashSet();
            var prices = await LoadPricesAsync(db, settings, outputs, ct);
            purchases.AddRange(Refined(purchases, refining, prices).ToList());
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
