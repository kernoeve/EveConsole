using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using static Checks;

/// <summary>
/// Market Orders: what each open order needs, against the public book. A sell undercut at its station and not from the next one, a
/// bid beaten by one placed elsewhere whose range reaches it and by none that doesn't, a station no source covers, a corporation's
/// order that comes back twice, two of the user's own orders side by side; then those that have ended and how.
/// </summary>
static class OrderChecks
{
    private const int  FarRegion = 10_910_099, SysFar = 30_910_099;
    private const long FarStation = 60_910_099, Citadel = 1_030_910_000_001, Member = 90_910_077;
    private const int  OtherCorp = 98_910_099;

    private const long Undercut = 501, Alone = 502, Uncovered = 503, Low = 504, Expiring = 505, Twins = 506, TwinsToo = 507, Both = 508,
                       Bid = 510, BidInCitadel = 511, EqualBid = 512, Corp = 520, CorpOld = 521, CorpOther = 522, Gone = 530;

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(Seed);
        var orders = w.Get<MarketOrdersService>();
        await OpenAsync(orders);
        await PastAsync(orders);
        await RangesAsync(w);
    }

    private static MarketOrder Mine(long id, bool buy, int type, decimal price, long at, long owner = Map.PilotA, string ownerType = "character",
                                    int remain = 50, int total = 100, double age = 1, int duration = 90, string? state = null, long? by = null) => new()
    {
        OrderId = id, OwnerId = owner, OwnerType = ownerType, TypeId = type, LocationId = at, VolumeTotal = total, VolumeRemain = remain, MinVolume = 1,
        Price = price, IsBuyOrder = buy, Duration = duration, Issued = DateTimeOffset.UtcNow.AddDays(-age), Range = buy ? "station" : "region",
        Escrow = buy ? price * remain : null, IsHistory = state is not null, State = state, IssuedByCharacterId = by,
    };

    private static MarketRawOrder Theirs(long id, bool buy, int type, double price, long at, int system = Map.SysHub, string range = "station") => new()
    {
        ConfigId = 1, OrderId = id, TypeId = type, IsBuyOrder = buy, Price = price, VolumeRemain = 10, VolumeTotal = 10, MinVolume = 1,
        LocationId = at, SystemId = system, Range = range, Issued = DateTimeOffset.UtcNow, Duration = 90, FetchedAt = DateTimeOffset.UtcNow.AddMinutes(-7),
    };

    private static void Seed(Seed s)
    {
        var db = s.Db;
        db.SdeSolarSystems.Add(new SdeSolarSystem { SolarSystemId = SysFar, Name = "Sys-Far", RegionId = FarRegion, ConstellationId = 1, Security = 0.9 });
        db.SdeStations.Add(new SdeStation { StationId = (int)FarStation, SolarSystemId = SysFar, Name = "Sys-Far I", RegionId = FarRegion });
        // One gate away from the hub, over the edge of the region.
        db.SdeStargates.AddRange(new SdeStargate { StargateId = 50_910_901, SolarSystemId = Map.SysHub, DestinationStargateId = 50_910_902 },
                                 new SdeStargate { StargateId = 50_910_902, SolarSystemId = SysFar, DestinationStargateId = 50_910_901 });
        db.EsiStructureNames.Add(new StructureName { StructureId = Citadel, Name = "Sys-Kilo - Test Citadel", SolarSystemId = Map.SysHub, NearestCelestial = "", PulledAt = DateTimeOffset.UtcNow });
        db.UniverseNames.Add(new UniverseName { EntityId = Member, Name = "Test Member", Category = "character" });
        db.Corporations.Add(new Corporation { Id = OtherCorp, Name = "Other Corp", Ticker = "OTH", IsPersonal = false });
        db.BuildCosts.AddRange(new BuildCost { TypeId = Map.Frig, TotalCost = 31_234.56m, UpdatedAt = DateTime.UtcNow }, new BuildCost { TypeId = Map.Navy, TotalCost = 0, UpdatedAt = DateTime.UtcNow });
        db.AssetSnapshots.Add(new AssetSnapshot { OwnerId = Map.PilotA, OwnerType = "character", Kind = "orders", AsOf = DateTimeOffset.UtcNow.AddMinutes(-12) });

        db.EsiMarketOrders.AddRange(
            Mine(Undercut, false, Map.MinA, 6m, Map.Hub), Mine(Alone, false, Map.Navy, 5_000_000m, Map.Hub), Mine(Uncovered, false, Map.MinA, 9m, Map.LowYard),
            Mine(Low, false, Map.Frig, 50_000m, Map.Hub, remain: 5), Mine(Expiring, false, Map.ModI, 900m, Map.Hub, age: 87, remain: 5),
            Mine(Twins, false, Map.Part, 400m, Map.Hub), Mine(TwinsToo, false, Map.Part, 390m, Map.Hub, Map.PilotB), Mine(Both, false, Map.MinC, 3m, Map.Hub, remain: 5),
            Mine(Bid, true, Map.MinB, 10m, Map.Hub), Mine(BidInCitadel, true, Map.MinB, 10m, Citadel), Mine(EqualBid, true, Map.Datacore, 900m, Map.Hub),
            // The corporation's, once from it and once from the pilot who placed it; and one from before its placer was kept.
            Mine(Corp, false, Map.Polymer, 20m, Map.Hub, Map.OwnCorp, "corporation", by: Member),
            Mine(CorpOld, false, Map.Polymer, 21m, Map.Hub, Map.OwnCorp, "corporation"), Mine(CorpOld, false, Map.Polymer, 21m, Map.Hub, Map.PilotB),
            Mine(CorpOther, false, Map.Polymer, 22m, Map.Hub, OtherCorp, "corporation", by: Member),
            // Already in the history, and still in the list of open ones, which is fetched less often.
            Mine(Gone, false, Map.MinA, 6m, Map.Hub));
        db.EsiMarketOrders.AddRange(
            Mine(601, false, Map.MinA, 6m, Map.Hub, remain: 0, age: 10, state: "expired"), Mine(602, false, Map.MinB, 12m, Map.Hub, remain: 40, age: 100, state: "expired"),
            Mine(603, true, Map.MinC, 2m, Map.Hub, remain: 100, age: 5, state: "cancelled"), Mine(604, false, Map.Frig, 50_000m, Map.Hub, remain: 0, age: 400, state: "expired"));
        db.EsiMarketOrders.Add(Mine(Gone, false, Map.MinA, 6m, Map.Hub, Map.PilotB, remain: 0, state: "expired"));
        var now = DateTimeOffset.UtcNow;
        db.MarketOrderSightings.AddRange(
            new MarketOrderSighting { OrderId = 601, FirstSeenAt = now.AddDays(-20), LastSeenAt = now.AddDays(-8) },
            new MarketOrderSighting { OrderId = 603, FirstSeenAt = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), LastSeenAt = now.AddDays(-2) });

        db.MarketRawOrders.AddRange(
            Theirs(Undercut, false, Map.MinA, 6, Map.Hub), Theirs(1, false, Map.MinA, 5.5, Map.Hub), Theirs(2, false, Map.MinA, 5.8, Map.Hub),
            Theirs(3, false, Map.Navy, 1_000, Map.Yard, Map.SysYard),                       // far cheaper, at another station
            Theirs(Twins, false, Map.Part, 400, Map.Hub), Theirs(TwinsToo, false, Map.Part, 390, Map.Hub), Theirs(4, false, Map.Part, 410, Map.Hub),
            Theirs(5, false, Map.MinC, 2.5, Map.Hub),
            Theirs(Bid, true, Map.MinB, 10, Map.Hub), Theirs(6, true, Map.MinB, 9, Map.Hub), Theirs(7, true, Map.MinB, 11, Map.Yard, Map.SysYard, "1"),
            Theirs(8, true, Map.MinB, 5, Citadel, 0),
            Theirs(9, true, Map.Datacore, 900, Map.Hub));
    }

    private static async Task OpenAsync(MarketOrdersService orders)
    {
        var open = await orders.OpenAsync();
        OpenOrder Of(long id) => open.Orders.Single(o => o.OrderId == id);
        bool Is(long id, OrderState state, decimal? rival, decimal? set) => Of(id) is var o && o.State == state && o.Rival?.Price == rival && o.BeatingPrice == set;
        string Say(long id) => $"{Of(id).State} {Of(id).Rival} {Of(id).BeatingPrice}";

        Check("orders: undercut by the cheapest at the station", Is(Undercut, OrderState.Beaten, 5.5m, 5.49m) && Of(Undercut).Behind == 0.5m, Say(Undercut));
        Check("orders: a cheaper one at another station doesn't count", Is(Alone, OrderState.Best, null, null), Say(Alone));
        Check("orders: a station no source covers isn't called the best", Is(Uncovered, OrderState.Unknown, null, null) && !Of(Uncovered).IsTracked, Say(Uncovered));
        Check("orders: little left", Of(Low) is { State: OrderState.Low, NeedsAttention: true }, Say(Low));
        Check("orders: little time comes before little left", Of(Expiring) is { State: OrderState.Expiring, IsLow: true }, Say(Expiring));
        Check("orders: undercut comes first, and says it is low too", Of(Both) is { State: OrderState.Beaten, IsLow: true }, Say(Both));
        Check("orders: two of your own aren't rivals", Is(Twins, OrderState.Best, 410m, 409.9m) && Is(TwinsToo, OrderState.Best, 410m, 409.9m), Say(Twins));
        Check("orders: outbid from a station whose range reaches", Is(Bid, OrderState.Beaten, 11m, 11.01m) && Of(Bid).Rival is { LocationId: Map.Yard, Range: "1" }
              && Of(Bid).RivalLocationName == Map.NameOf(Map.Yard), Say(Bid));
        Check("orders: a range doesn't reach into a structure", Is(BidInCitadel, OrderState.Best, 5m, 5.01m), Say(BidInCitadel));
        Check("orders: the same price isn't outbid", Is(EqualBid, OrderState.Best, 900m, 900.1m), Say(EqualBid));

        Check("orders: each once, without those that have ended", open.Orders.Count == 14 && open.Orders.All(o => o.OrderId != Gone), $"{open.Orders.Count}");
        Check("orders: a corporation's, placed by a member", Of(Corp).Holder == new OrderHolder(Map.OwnCorp, "corporation", "Test Corp", Member, "Test Member", false, true), $"{Of(Corp).Holder}");
        Check("orders: a corporation's, its placer known from their own list", Of(CorpOld).Holder == new OrderHolder(Map.OwnCorp, "corporation", "Test Corp", Map.PilotB, "Pilot B", true, true), $"{Of(CorpOld).Holder}");
        Check("orders: whose are personal", !Of(CorpOther).Holder.IsPersonal && open.Orders.Where(o => o.OrderId != CorpOther).All(o => o.Holder.IsPersonal));
        Check("orders: what an item costs to build, and none where there is no figure", Of(Low).BuildCost == 31_234.56m && Of(Alone).BuildCost is null && Of(Bid).BuildCost is null,
              $"{Of(Low).BuildCost} {Of(Alone).BuildCost} {Of(Bid).BuildCost}");
        Check("orders: ISK left and escrow", Of(Undercut).IskLeft == 300m && Of(Undercut).Escrow == 0 && Of(Bid).Escrow == 500m);
        Check("orders: how old both sides are", open.OrdersAt is { } a && open.MarketAt is { } m && Near(a, 12) && Near(m, 7), $"{open.OrdersAt} {open.MarketAt}");
    }

    private static bool Near(DateTimeOffset at, double minutesAgo) => Math.Abs((DateTimeOffset.UtcNow - at).TotalMinutes - minutesAgo) < 2;

    private static async Task PastAsync(MarketOrdersService orders)
    {
        var past = await orders.PastAsync();
        PastOrder Of(long id) => past.Single(o => o.OrderId == id);
        double? Days(long id) => Of(id).Ended is { } e ? Math.Round((e - Of(id).Opened).TotalDays, 1) : null;
        Check("orders: past, one with nothing left was filled though the game says expired", Of(601) is { Outcome: OrderOutcome.Filled, VolumeTraded: 100, Isk: 600m });
        Check("orders: past, placed when the app first saw it, before the price changed", Days(601) == 12.0, $"{Days(601)}");
        Check("orders: past, one that ran out", Of(602) is { Outcome: OrderOutcome.Expired, VolumeTraded: 60 } && Days(602) == 90, $"{Of(602).Outcome} {Days(602)}");
        Check("orders: past, cancelled, open since before the app looked", Of(603).Outcome == OrderOutcome.Cancelled && Days(603) == 3, $"{Of(603).Outcome} {Days(603)}");
        Check("orders: past, what the item costs to build now", Of(604).BuildCost == 31_234.56m && Of(601).BuildCost is null);
        Check("orders: past, one never seen open has no end", Of(604) is { Outcome: OrderOutcome.Filled, Ended: null });
        Check("orders: past, only as far back as asked", (await orders.PastAsync(DateTimeOffset.UtcNow.AddDays(-90))).Select(o => o.OrderId).Order().SequenceEqual([Gone, 601L, 603L]));
    }

    // One bid at a time in the book, from elsewhere, against the hub.
    private static async Task RangesAsync(World w)
    {
        var bids = w.Get<MarketCompetitionService>();
        async Task<decimal?> SeenAsync(long at, int system, string range, long mine = Map.Hub)
        {
            await w.AddAsync(s => s.Db.MarketRawOrders.Add(Theirs(77, true, Map.Rig, 100, at, system, range)));
            try { return (await bids.LoadBuyAsync([Map.Rig], [mine], [])).BestPrice(Map.Rig, mine); }
            finally { await w.ReadAsync(db => db.MarketRawOrders.Where(o => o.OrderId == 77).ExecuteDeleteAsync()); }
        }
        Check("bids: at another station only", await SeenAsync(Map.Yard, Map.SysYard, "station") is null);
        Check("bids: another system only", await SeenAsync(Map.Yard, Map.SysYard, "solarsystem") is null);
        Check("bids: one jump reaches one away", await SeenAsync(Map.Yard, Map.SysYard, "1") == 100m);
        Check("bids: one jump doesn't reach two away", await SeenAsync(Map.LowYard, Map.SysLow, "1") is null);
        Check("bids: two do", await SeenAsync(Map.LowYard, Map.SysLow, "2") == 100m);
        Check("bids: the whole region", await SeenAsync(Map.LowYard, Map.SysLow, "region") == 100m);
        Check("bids: never over the region's edge", await SeenAsync(FarStation, SysFar, "5") is null && await SeenAsync(FarStation, SysFar, "region") is null);
        Check("bids: from a structure in the same system, whose book names no system", await SeenAsync(Citadel, 0, "solarsystem") == 100m);
        Check("bids: never into a structure", await SeenAsync(Map.Hub, Map.SysHub, "region", Citadel) is null);
    }
}
