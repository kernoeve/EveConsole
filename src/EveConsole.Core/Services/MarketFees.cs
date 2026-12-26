using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What selling takes off a price, as fractions: 0.0336 is 3.36 %.</summary>
/// <param name="SalesTax">Taken from every market sale.</param>
/// <param name="BrokerFee">Taken when a sell order is placed, so never from a sale to somebody's buy order. With the
/// surcharge a player structure's market adds.</param>
public sealed record MarketFeeRates(double SalesTax, double BrokerFee)
{
    /// <summary>With no skill trained and no standing: what stands in until the wallet shows what is really paid.</summary>
    public static readonly MarketFeeRates Untrained = new(0.075, 0.03);

    /// <summary>What is kept of a price of 1.</summary>
    public double Kept(bool toBuyOrder) => Math.Max(0, 1 - SalesTax - (toBuyOrder ? 0 : BrokerFee));
}

/// <summary>
/// The fees the user's own sales paid, read from the wallet journal and the user's own orders.
///
/// <para>Sales tax is exact: the journal writes it straight after its sale, in the same second. So are a contract's fees,
/// which carry its id. A broker fee is paid when an order is placed, once for the whole order, and names nothing; but it
/// is written in the very second the order was issued, which gives the rate paid at that place, and a sale's share is
/// that rate on its price.</para>
///
/// <para>⚠️ A fee for changing an order's price is in no sale's share: the journal can't say which sales it was for.</para>
/// </summary>
public sealed class MarketFees
{
    private const string Sale = "market_transaction", Tax = "transaction_tax", Broker = "brokers_fee", Surcharge = "market_provider_tax";
    private static readonly string[] MarketTypes   = [Sale, Tax, Broker, Surcharge];
    private static readonly string[] ContractTypes =
        ["contract_brokers_fee", "contract_brokers_fee_corp", "contract_sales_tax", "contract_sales_tax_corp"];

    internal sealed record Entry(long Id, long OwnerId, string OwnerType, int? Division, DateTimeOffset Date, string Type, double Amount, long? ContextId);
    internal sealed record Order(long OrderId, long OwnerId, string OwnerType, int TypeId, long LocationId, DateTimeOffset Issued, double Value);

    private sealed record Rate(DateTimeOffset When, long LocationId, double Value);

    private readonly Dictionary<(long Owner, string Type, long Transaction), double> _tax = [];
    // By time, once read. The broker's are also kept by the place they were paid at.
    private readonly Dictionary<(long Owner, string Type), List<Rate>> _taxRates = [], _brokerRates = [];
    private readonly Dictionary<(long Owner, string Type, long Location), List<Rate>> _brokerRatesAt = [];
    private readonly Dictionary<long, double> _contracts = [];
    private readonly HashSet<(long Owner, string Type)> _ownersWithOrders = [];
    private readonly HashSet<(long Owner, string Type, int TypeId, long Location)> _ordered = [];

    /// <summary>The latest entries that show the usual rates: far more than the fifty <see cref="Latest"/> goes by, as many a fee is for a buy order.</summary>
    private const int LatestEntries = 5_000;

    /// <summary>With <paramref name="latestOnly"/>, enough for <see cref="Latest"/> and no more: a wallet read for years holds hundreds of thousands.</summary>
    public static async Task<MarketFees> LoadAsync(AppDbContext db, bool latestOnly = false, CancellationToken ct = default)
    {
        string[] types = latestOnly ? MarketTypes : [.. MarketTypes, .. ContractTypes];
        var wanted  = db.EsiWalletJournal.AsNoTracking().Where(j => types.Contains(j.RefType));
        // By id: the game counts them up over all wallets, and SQLite can't order by a date.
        if (latestOnly) wanted = wanted.OrderByDescending(j => j.EsiId).Take(LatestEntries);
        var journal = await wanted
            .Select(j => new { j.EsiId, j.OwnerId, j.OwnerType, j.Division, j.Date, j.RefType, j.Amount, j.ContextId }).ToListAsync(ct).ConfigureAwait(false);
        var orders = await db.EsiMarketOrders.AsNoTracking().Where(o => !o.IsBuyOrder)
            .Select(o => new { o.OrderId, o.OwnerId, o.OwnerType, o.TypeId, o.LocationId, o.Issued, o.Price, o.VolumeTotal }).ToListAsync(ct).ConfigureAwait(false);
        return new MarketFees(
            journal.Select(j => new Entry(j.EsiId, j.OwnerId, j.OwnerType, j.Division, j.Date, j.RefType, (double)j.Amount, j.ContextId)),
            // One order is listed twice while it is both open and in the history.
            orders.DistinctBy(o => (o.OwnerId, o.OwnerType, o.OrderId, o.Issued))
                  .Select(o => new Order(o.OrderId, o.OwnerId, o.OwnerType, o.TypeId, o.LocationId, o.Issued, (double)o.Price * o.VolumeTotal)));
    }

    internal MarketFees(IEnumerable<Entry> journal, IEnumerable<Order> sellOrders)
    {
        var entries = journal.ToList();
        foreach (var e in entries.Where(e => e.ContextId is not null && ContractTypes.Contains(e.Type)))
            _contracts[e.ContextId!.Value] = _contracts.GetValueOrDefault(e.ContextId.Value) - e.Amount;

        foreach (var wallet in entries.Where(e => e.Type is Sale or Tax).GroupBy(e => (e.OwnerId, e.OwnerType, e.Division)))
            PairTax([.. wallet.OrderBy(e => e.Id)]);

        // ⚠️ Only a second with one order and one fee: with two of either there is no telling which paid what.
        var bySecond = entries.Where(e => e.Type is Broker or Surcharge).ToLookup(e => (e.OwnerId, e.OwnerType, e.Date));
        foreach (var placed in sellOrders.GroupBy(o => (o.OwnerId, o.OwnerType, o.Issued)))
        {
            var orders = placed.ToList();
            foreach (var o in orders)
            {
                _ownersWithOrders.Add((o.OwnerId, o.OwnerType));
                _ordered.Add((o.OwnerId, o.OwnerType, o.TypeId, o.LocationId));
            }
            var fees = bySecond[placed.Key].ToList();
            if (orders.Count == 1 && orders[0].Value > 0 && fees.Count(f => f.Type == Broker) == 1)
                Add(_brokerRates, (orders[0].OwnerId, orders[0].OwnerType),
                    new Rate(orders[0].Issued, orders[0].LocationId, -fees.Sum(f => f.Amount) / orders[0].Value));
        }

        foreach (var rates in _taxRates.Values.Concat(_brokerRates.Values)) rates.Sort((a, b) => a.When.CompareTo(b.When));
        foreach (var ((owner, type), rates) in _brokerRates)
            foreach (var place in rates.GroupBy(r => r.LocationId)) _brokerRatesAt[(owner, type, place.Key)] = [.. place];
    }

    private void PairTax(List<Entry> wallet)
    {
        for (var i = 0; i < wallet.Count; i++)
        {
            var sale = wallet[i];
            if (sale.Type != Sale || sale.Amount <= 0 || sale.ContextId is not { } id) continue;
            var tax = wallet.Skip(i + 1).TakeWhile(e => e.Date == sale.Date).FirstOrDefault(e => e.Type == Tax);
            if (tax is null) continue;
            _tax[(sale.OwnerId, sale.OwnerType, id)] = -tax.Amount;
            Add(_taxRates, (sale.OwnerId, sale.OwnerType), new Rate(sale.Date, 0, -tax.Amount / sale.Amount));
        }
    }

    private static void Add(Dictionary<(long, string), List<Rate>> to, (long, string) owner, Rate rate)
    {
        if (!to.TryGetValue(owner, out var list)) to[owner] = list = [];
        list.Add(rate);
    }

    /// <summary>What a contract cost to put up; 0 when the journal has nothing for it.</summary>
    public double OfContract(long contractId) => _contracts.GetValueOrDefault(contractId);

    /// <summary>What a market sale paid: its tax, and its share of the broker fee.</summary>
    public double OfSale(long ownerId, string ownerType, long transactionId, DateTimeOffset when, int typeId, long locationId, double total)
    {
        var owner = (ownerId, ownerType);
        var tax = _tax.TryGetValue((ownerId, ownerType, transactionId), out var paid)
            ? paid : total * (Usual(Near(_taxRates.GetValueOrDefault(owner), when)) ?? MarketFeeRates.Untrained.SalesTax);

        // An owner whose orders are known, and who never offered this here, sold it to somebody's buy order: nothing was placed.
        if (_ownersWithOrders.Contains(owner) && !_ordered.Contains((ownerId, ownerType, typeId, locationId))) return tax;
        return tax + total * (Usual(Near(_brokerRatesAt.GetValueOrDefault((ownerId, ownerType, locationId)), when)) ?? Usual(Near(_brokerRates.GetValueOrDefault(owner), when)) ?? MarketFeeRates.Untrained.BrokerFee);
    }

    /// <summary>What the user usually pays lately, whoever of them sells; what no entry shows is as if untrained.</summary>
    public MarketFeeRates Latest() => new(
        Usual(_taxRates.Values.SelectMany(r => r).OrderByDescending(r => r.When).Take(50)) ?? MarketFeeRates.Untrained.SalesTax,
        Usual(_brokerRates.Values.SelectMany(r => r).OrderByDescending(r => r.When).Take(50)) ?? MarketFeeRates.Untrained.BrokerFee);

    /// <summary>The fifteen nearest in time. ⚠️ Found in the ordered list, not by ordering it: this is asked for every sale there is.</summary>
    private static List<Rate> Near(List<Rate>? rates, DateTimeOffset when)
    {
        const int most = 15;
        if (rates is null || rates.Count <= most) return rates ?? [];
        var (from, to) = (0, rates.Count);
        while (from < to)
        {
            var middle = (from + to) / 2;
            if (rates[middle].When < when) from = middle + 1; else to = middle;
        }
        // from..to grows to whichever side is nearer.
        to = from;
        while (to - from < most)
        {
            if (to == rates.Count || (from > 0 && when - rates[from - 1].When <= rates[to].When - when)) from--;
            else to++;
        }
        return rates.GetRange(from, most);
    }

    /// <summary>
    /// The rate met most often, to a hundredth of a percent, or null for none; the highest of those met equally often.
    /// ⚠️ Not the average: among the fees for placing an order are smaller ones for changing its price, each different.
    /// </summary>
    private static double? Usual(IEnumerable<Rate> rates) =>
        rates.GroupBy(r => Math.Round(r.Value, 4)).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key)
             .Select(g => (double?)Math.Round(g.Average(r => r.Value), 6)).FirstOrDefault();
}

/// <summary>
/// The rates profit is worked out with where nothing has been sold yet: Trade Opportunities, Industry Opportunities and
/// the scheduled post of it. In the database, so a post sent by the background worker or another PC uses what was typed.
/// </summary>
public sealed class SellingCosts(IDbContextFactory<AppDbContext> dbFactory, AppPreferencesService prefs)
{
    // Percent, as typed; -1 for not set, since 0 is a rate somebody may mean.
    private const decimal NotSet = -1;
    private static readonly Setting<decimal> TaxPct = Setting.Decimal("selling.sales_tax_pct", NotSet);
    private static readonly Setting<decimal> FeePct = Setting.Decimal("selling.broker_fee_pct", NotSet);

    /// <summary>The percentages typed; null for one left to follow the wallet.</summary>
    public async Task<(decimal? TaxPct, decimal? FeePct)> TypedAsync(CancellationToken ct = default)
    {
        // As the database has them now: another PC may have changed them since this one started.
        await prefs.ReadFreshAsync(TaxPct.Key, ct).ConfigureAwait(false);
        await prefs.ReadFreshAsync(FeePct.Key, ct).ConfigureAwait(false);
        return (Typed(TaxPct), Typed(FeePct));

        decimal? Typed(Setting<decimal> s) => prefs.Get(s) is >= 0 and var pct ? pct : null;
    }

    public async Task SetAsync(decimal? taxPct, decimal? feePct)
    {
        await prefs.SetAsync(TaxPct, taxPct ?? NotSet).ConfigureAwait(false);
        await prefs.SetAsync(FeePct, feePct ?? NotSet).ConfigureAwait(false);
    }

    /// <summary>What the wallet shows is usually paid.</summary>
    public async Task<MarketFeeRates> FromWalletAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return (await MarketFees.LoadAsync(db, latestOnly: true, ct).ConfigureAwait(false)).Latest();
    }

    /// <summary>The rates to use: what was typed, and the wallet's for what wasn't.</summary>
    public async Task<MarketFeeRates> RatesAsync(CancellationToken ct = default)
    {
        var (tax, fee) = await TypedAsync(ct).ConfigureAwait(false);
        var wallet = tax is null || fee is null ? await FromWalletAsync(ct).ConfigureAwait(false) : MarketFeeRates.Untrained;
        return new MarketFeeRates(tax is { } t ? (double)t / 100 : wallet.SalesTax, fee is { } f ? (double)f / 100 : wallet.BrokerFee);
    }
}
