using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What an open order needs, the most urgent first.</summary>
public enum OrderState
{
    /// <summary>Someone sells for less, or bids more, where this one is.</summary>
    Beaten,
    Expiring,
    Low,
    /// <summary>Nobody does better.</summary>
    Best,
    /// <summary>The station isn't one of the market sources, so there is nothing to compare with. Never the same as <see cref="Best"/>.</summary>
    Unknown,
}

public enum OrderOutcome { Filled, Expired, Cancelled }

/// <summary>Whose an order is. <paramref name="PlacedById"/> is who has to log in to change it, 0 where that isn't known; for a
/// character's own order it is the owner.</summary>
/// <param name="IsPersonal">A character's, or a corporation's that is marked personal.</param>
public sealed record OrderHolder(long OwnerId, string OwnerType, string OwnerName, long PlacedById, string PlacedByName, bool PlacedByUs, bool IsPersonal)
{
    public bool IsCorporation => OwnerType == "corporation";
}

/// <summary>One open order of the user's.</summary>
/// <param name="Rival">The best order of anyone else's against it; null when there is none, or none can be known.</param>
/// <param name="BeatingPrice">The nearest price the game takes that beats the rival's.</param>
/// <param name="TimeLeftPercent">Of the order's whole duration.</param>
/// <param name="BuildCost">What a unit costs to build now; null for an item that isn't built.</param>
public sealed record OpenOrder(
    long OrderId, bool IsBuy, int TypeId, string TypeName, long LocationId, string LocationName, OrderHolder Holder,
    decimal Price, long VolumeRemain, long VolumeTotal, string Range, decimal Escrow,
    DateTimeOffset Issued, DateTimeOffset ExpiresAt, double TimeLeftPercent,
    OrderState State, bool IsLow, bool IsExpiring, bool IsTracked, RivalOrder? Rival, string RivalLocationName, decimal? BeatingPrice, decimal? BuildCost)
{
    public bool    IsBeaten => State == OrderState.Beaten;
    /// <summary>How far the rival is ahead; 0 or less when it isn't.</summary>
    public decimal? Behind  => Rival is null ? null : IsBuy ? Rival.Price - Price : Price - Rival.Price;
    public decimal IskLeft  => Price * VolumeRemain;
    public bool NeedsAttention => State is OrderState.Beaten or OrderState.Expiring or OrderState.Low;
}

/// <summary>One order that has ended.</summary>
/// <param name="Opened">When it was placed, as far as is known: ESI gives the last price change, which this can be.</param>
/// <param name="Ended">When it ended, to within a poll; null where the app never saw it open.</param>
/// <param name="BuildCost">What a unit costs to build now, not when the order ran; null for an item that isn't built.</param>
public sealed record PastOrder(
    long OrderId, bool IsBuy, int TypeId, string TypeName, long LocationId, string LocationName, OrderHolder Holder,
    decimal Price, long VolumeTraded, long VolumeTotal, OrderOutcome Outcome, DateTimeOffset Opened, DateTimeOffset? Ended, decimal? BuildCost)
{
    public decimal Isk => Price * VolumeTraded;
}

/// <param name="OrdersAt">The oldest of the owners' order lists; null before the first.</param>
/// <param name="MarketAt">The oldest of the market sources compared with; null when there is none.</param>
public sealed record OpenOrders(IReadOnlyList<OpenOrder> Orders, DateTimeOffset? OrdersAt, DateTimeOffset? MarketAt);

/// <summary>
/// Every market order of the user's characters and corporations, open and past, each once, with how the open ones stand against
/// everyone else's. The comparison is <see cref="MarketCompetitionService"/>'s and the limits for low and expiring are Standing Buy
/// Orders', so the tools that show an order say the same about it.
/// </summary>
public sealed class MarketOrdersService(IDbContextFactory<AppDbContext> dbFactory, MarketCompetitionService competition)
{
    public async Task<OpenOrders> OpenAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.EsiMarketOrders.AsNoTracking().Where(o => !o.IsHistory).ToListAsync(ct).ConfigureAwait(false);
        // One that has ended stays in the open list until that is fetched again, which can be an hour.
        var openIds = rows.Select(o => o.OrderId).Distinct().ToList();
        var ended   = await db.EsiMarketOrders.AsNoTracking().Where(o => o.IsHistory && openIds.Contains(o.OrderId))
            .Select(o => o.OrderId).ToHashSetAsync(ct).ConfigureAwait(false);
        var orders  = Once(rows.Where(o => !ended.Contains(o.OrderId)));

        var ours = openIds.ToHashSet();
        async Task<CompetingOrders> RivalsAsync(bool buying)
        {
            var side  = orders.Where(o => o.IsBuyOrder == buying).ToList();
            var types = side.Select(o => o.TypeId).Distinct().ToList();
            var at    = side.Select(o => o.LocationId).Distinct().ToList();
            return await (buying ? competition.LoadBuyAsync(types, at, ours, ct) : competition.LoadSellAsync(types, at, ours, ct)).ConfigureAwait(false);
        }
        var bids = await RivalsAsync(true).ConfigureAwait(false);
        var asks = await RivalsAsync(false).ConfigureAwait(false);
        RivalOrder? RivalOf(MarketOrder o) => (o.IsBuyOrder ? bids : asks).Best(o.TypeId, o.LocationId);

        var names = await NamesAsync(db, rows, orders.Select(o => RivalOf(o)?.LocationId ?? 0), ct).ConfigureAwait(false);
        var build = await BuildCostsAsync(db, orders, ct).ConfigureAwait(false);
        var now   = AppClock.UtcNow;
        var open  = orders.Select(o =>
        {
            var rival    = RivalOf(o);
            var tracked  = (o.IsBuyOrder ? bids : asks).IsTracked(o.LocationId);
            var expires  = o.Issued.AddDays(o.Duration);
            var time     = o.Duration > 0 ? Math.Max(0, (expires - now).TotalDays / o.Duration * 100) : 0;
            var beaten   = rival is not null && (o.IsBuyOrder ? rival.Price > o.Price : rival.Price < o.Price);
            var low      = o.VolumeTotal > 0 && (double)o.VolumeRemain / o.VolumeTotal * 100 < StandingBuyOrderService.LowRemainingThresholdPercent;
            var expiring = time < StandingBuyOrderService.LowTimeThresholdPercent;
            var state    = beaten ? OrderState.Beaten : expiring ? OrderState.Expiring : low ? OrderState.Low
                         : tracked ? OrderState.Best : OrderState.Unknown;
            return new OpenOrder(o.OrderId, o.IsBuyOrder, o.TypeId, names.Type(o.TypeId), o.LocationId, names.Place(o.LocationId), names.Holder(o),
                o.Price, o.VolumeRemain, o.VolumeTotal, o.Range, o.Escrow ?? 0, o.Issued, expires, time, state, low, expiring, tracked,
                rival, rival is null || rival.LocationId == o.LocationId ? "" : names.Place(rival.LocationId),
                rival is null ? null : PriceStep.Beating(rival.Price, o.IsBuyOrder), build(o.TypeId));
        }).ToList();

        // The lists as they were in the game when they were read, not when the app asked.
        var lists = await db.AssetSnapshots.AsNoTracking().Where(s => s.Kind == "orders").Select(s => s.AsOf).ToListAsync(ct).ConfigureAwait(false);
        var held  = orders.Select(o => o.LocationId).Distinct().ToList();
        var books = await db.MarketRawOrders.AsNoTracking().Where(m => held.Contains(m.LocationId))
            .Select(m => new { m.ConfigId, m.FetchedAt }).Distinct().ToListAsync(ct).ConfigureAwait(false);
        return new OpenOrders(open, lists.Count == 0 ? null : lists.Min(),
            books.Count == 0 ? null : books.GroupBy(b => b.ConfigId).Min(g => g.Max(b => b.FetchedAt)));
    }

    /// <summary>The orders that have ended, the last placed first.</summary>
    /// <param name="since">Only those last changed since then.</param>
    public async Task<List<PastOrder>> PastAsync(DateTimeOffset? since = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var all    = await db.EsiMarketOrders.AsNoTracking().Where(o => o.IsHistory).ToListAsync(ct).ConfigureAwait(false);
        // Here and not in the query: SQLite can't compare a DateTimeOffset.
        var rows   = all.Where(o => since is null || o.Issued >= since).ToList();
        var orders = Once(rows);
        var names  = await NamesAsync(db, rows, [], ct).ConfigureAwait(false);
        var build  = await BuildCostsAsync(db, orders, ct).ConfigureAwait(false);
        var seen   = await db.MarketOrderSightings.AsNoTracking().ToDictionaryAsync(s => s.OrderId, ct).ConfigureAwait(false);
        var known  = new DateTimeOffset(2003, 1, 1, 0, 0, 0, TimeSpan.Zero);   // before it, "open since before the app looked"

        return [.. orders.Select(o =>
        {
            // ⚠️ ESI calls a filled order expired: only what is left says which it was.
            var outcome = o.VolumeRemain == 0 ? OrderOutcome.Filled : o.State == "cancelled" ? OrderOutcome.Cancelled : OrderOutcome.Expired;
            var sight   = seen.GetValueOrDefault(o.OrderId);
            var opened  = sight is not null && sight.FirstSeenAt > known && sight.FirstSeenAt < o.Issued ? sight.FirstSeenAt : o.Issued;
            DateTimeOffset? ended = outcome == OrderOutcome.Expired ? o.Issued.AddDays(o.Duration)
                                  : sight is not null && sight.LastSeenAt > opened ? sight.LastSeenAt : null;
            return new PastOrder(o.OrderId, o.IsBuyOrder, o.TypeId, names.Type(o.TypeId), o.LocationId, names.Place(o.LocationId), names.Holder(o),
                                 o.Price, o.VolumeTotal - o.VolumeRemain, o.VolumeTotal, outcome, opened, ended, build(o.TypeId));
        }).OrderByDescending(o => o.Opened)];
    }

    /// <summary>⚠️ A corporation's order placed by one of the user's characters comes back from both, under one id: the corporation's
    /// is kept, whose wallet it is.</summary>
    private static List<MarketOrder> Once(IEnumerable<MarketOrder> rows) =>
        [.. rows.GroupBy(o => o.OrderId).Select(g => g.FirstOrDefault(o => o.OwnerType == "corporation") ?? g.First())];

    /// <summary>What a unit of each costs to build, from the figures the rest of the app uses.</summary>
    private static async Task<Func<int, decimal?>> BuildCostsAsync(AppDbContext db, List<MarketOrder> orders, CancellationToken ct)
    {
        var types = orders.Select(o => o.TypeId).Distinct().ToList();
        var costs = await db.BuildCosts.AsNoTracking().Where(b => types.Contains(b.TypeId) && b.TotalCost > 0)
            .ToDictionaryAsync(b => b.TypeId, b => b.TotalCost, ct).ConfigureAwait(false);
        return id => costs.TryGetValue(id, out var cost) ? cost : null;
    }

    private sealed record Names(
        Dictionary<int, string> Types, Dictionary<long, string> Places, Dictionary<long, string> Characters, Dictionary<long, (string Name, bool IsPersonal)> Corporations,
        Dictionary<long, string> Others, Dictionary<long, long> PlacedBy)
    {
        public string Type(int id)   => Types.GetValueOrDefault(id, "");
        public string Place(long id) => Places.GetValueOrDefault(id, "");

        public OrderHolder Holder(MarketOrder o)
        {
            if (o.OwnerType != "corporation")
            {
                var name = Characters.GetValueOrDefault(o.OwnerId, "");
                return new OrderHolder(o.OwnerId, o.OwnerType, name, o.OwnerId, name, true, true);
            }
            var by  = o.IssuedByCharacterId ?? PlacedBy.GetValueOrDefault(o.OrderId);
            var our = Characters.TryGetValue(by, out var who);
            var (corp, personal) = Corporations.GetValueOrDefault(o.OwnerId, ("", false));
            return new OrderHolder(o.OwnerId, o.OwnerType, corp, by, who ?? Others.GetValueOrDefault(by, ""), our, personal);
        }
    }

    private static async Task<Names> NamesAsync(AppDbContext db, List<MarketOrder> rows, IEnumerable<long> otherPlaces, CancellationToken ct)
    {
        var characters = await db.Characters.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct).ConfigureAwait(false);
        var members    = rows.Where(o => o.IssuedByCharacterId is { } by && !characters.ContainsKey(by)).Select(o => o.IssuedByCharacterId!.Value).Distinct().ToList();
        return new Names(
            await db.TypeNamesAsync(rows.Select(o => o.TypeId), ct).ConfigureAwait(false),
            await db.PlaceNamesAsync(rows.Select(o => o.LocationId).Concat(otherPlaces), ct).ConfigureAwait(false),
            characters,
            await db.Corporations.AsNoTracking().ToDictionaryAsync(c => (long)c.Id, c => (c.Name, c.IsPersonal), ct).ConfigureAwait(false),
            members.Count == 0 ? [] : await db.UniverseNames.AsNoTracking().Where(n => members.Contains(n.EntityId)).ToDictionaryAsync(n => n.EntityId, n => n.Name, ct).ConfigureAwait(false),
            rows.Where(o => o.OwnerType != "corporation").GroupBy(o => o.OrderId).ToDictionary(g => g.Key, g => g.First().OwnerId));
    }
}
