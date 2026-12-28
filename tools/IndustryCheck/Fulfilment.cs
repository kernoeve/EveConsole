using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using static Checks;

/// <summary>
/// Where each customer order is coming from (OrderFulfilmentService): stock claimed in rank
/// order, the jobs building the rest and the date they finish, and the contracts that deliver it —
/// accepted, waiting on the buyer, turned down or withdrawn.
/// </summary>
static class FulfilmentChecks
{
    const long Outsider  = 90_910_009;    // a character the app can see but has no token for
    const int  OtherCorp = 98_910_009;    // an alliance corporation: visible, not ours
    const long BuyerOne  = 2_112_000_001;
    const long BuyerTwo  = 2_112_000_002;
    const long BuyerSix  = 2_112_000_006;

    static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    static string Day(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd");

    static void Ours(Seed s)
    {
        foreach (var c in s.Db.Characters) c.RefreshToken = "made-up-token";
        s.Db.Corporations.Add(new Corporation { Id = OtherCorp, Name = "Other Corp", Ticker = "OTH" });
    }

    static TrackedOrder Order(Seed s, int id, int typeId, int units, double daysAgo, bool priority = false, long buyer = 0,
                              string side = StorePosting.Sell, double price = 0)
    {
        var o = new TrackedOrder
        {
            Id = id, TypeId = typeId, Units = units, Buyer = $"Buyer {id}", BuyerId = buyer, BuyerType = "character",
            Status = "pending", IsPriority = priority, Side = side, PurchasePrice = price, CreatedAt = Now.AddDays(-daysAgo),
        };
        s.Db.TrackedOrders.Add(o);
        return o;
    }

    static void Contract(Seed s, int id, long to, string status, decimal price, int frigates, double issuedDaysAgo,
                         DateTimeOffset? accepted = null, DateTimeOffset? completed = null, DateTimeOffset? expires = null)
    {
        s.Db.EsiContracts.Add(new ContractRecord
        {
            ContractId = id, OwnerId = Map.PilotA, OwnerType = "character", IssuerId = Map.PilotA, IssuerCorporationId = Map.OwnCorp,
            AssigneeId = to, Type = "item_exchange", Status = status, Availability = "personal", Price = price,
            DateIssued = Now.AddDays(-issuedDaysAgo), DateAccepted = accepted, DateCompleted = completed,
            DateExpired = expires ?? Now.AddDays(14), ItemsPulled = true,
        });
        s.Db.EsiContractItems.Add(new ContractItem { ContractId = id, RecordId = id * 10L, TypeId = Map.Frig, Quantity = frigates, IsIncluded = true });
    }

    static async Task<TrackedOrder> OrderAsync(World w, int id) =>
        await w.ReadAsync(db => db.TrackedOrders.AsNoTracking().SingleAsync(o => o.Id == id));

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        // ═════ Stock, then jobs, in rank order ═════════════════════════════════════
        //
        // Three frigates are ours: two in Pilot A's hangar, one in the personal corporation's.
        // Five more sit in an alliance corporation's hangar and two are being built by a
        // character with no token — visible, not ours, not supply.
        //   #2 (priority)  1 frigate  — first in line: 1 from stock.
        //   #1 (oldest)    2 frigates — the last 2 from stock.
        //   #3             3 frigates — nothing left on the shelf; the 1-run job ending in a day
        //                  and the 2-run job ending in two: all 3, ready when the later finishes.
        //   #4             300 polymer — a 2-run reaction makes 400: covered, ready in three days.
        //   #5             5 Mineral C — nothing; its typed-in date stays.
        //   #6             4 frigates — everything is spoken for.
        //   #7             a buy order — never stock, whatever it said before.
        DateTimeOffset soon = Now.AddDays(1), later = Now.AddDays(2), polymerDone = Now.AddDays(3);
        await using (var w = await newWorld(s =>
        {
            Ours(s);
            s.Asset(Map.Hub, Map.Frig, 2);
            s.Asset(Map.Hub, Map.Frig, 1, owner: Map.OwnCorp, ownerType: "corporation");
            s.Asset(Map.Hub, Map.Frig, 5, owner: OtherCorp, ownerType: "corporation");
            s.Job(Map.Yard, Map.FrigPrint, Map.Frig, 2, end: later);
            s.Job(Map.Yard, Map.FrigPrint, Map.Frig, 1, end: soon);
            s.Job(Map.Yard, Map.FrigPrint, Map.Frig, 2, installer: Outsider, end: Now.AddHours(1));
            s.Job(Map.Yard, Map.Formula, Map.Polymer, 2, activity: 11, end: polymerDone);
            Order(s, 1, Map.Frig, 2, daysAgo: 3);
            Order(s, 2, Map.Frig, 1, daysAgo: 2, priority: true);
            Order(s, 3, Map.Frig, 3, daysAgo: 1);
            Order(s, 4, Map.Polymer, 300, daysAgo: 1);
            Order(s, 5, Map.MinC, 5, daysAgo: 1).EstimatedDate = "2099-01-01";
            Order(s, 6, Map.Frig, 4, daysAgo: 0.5);
            Order(s, 7, Map.Frig, 1, daysAgo: 0.5, side: StorePosting.Buy).StockOnHand = 3;
        }))
        {
            var service = w.Get<OrderFulfilmentService>();
            int after = 0, changes = 0;
            service.AfterPass = _ => { after++; return Task.CompletedTask; };
            service.PassChanged += () => changes++;

            await service.RunOnceAsync();

            var o1 = await OrderAsync(w, 1);
            var o2 = await OrderAsync(w, 2);
            var o3 = await OrderAsync(w, 3);
            var o4 = await OrderAsync(w, 4);
            var o5 = await OrderAsync(w, 5);
            var o6 = await OrderAsync(w, 6);
            var o7 = await OrderAsync(w, 7);
            Check("fulfilment: the priority order takes stock first", o2 is { FulfilmentSource: OrderFulfilmentService.SourceStock, StockOnHand: 1 }, $"{o2.FulfilmentSource} {o2.StockOnHand}");
            Check("fulfilment: the oldest takes the last two", o1 is { FulfilmentSource: OrderFulfilmentService.SourceStock, StockOnHand: 2 }, $"{o1.FulfilmentSource} {o1.StockOnHand}");
            var jobs = (await w.ReadAsync(db => db.EsiIndustryJobs.AsNoTracking().Where(j => j.InstallerId == Map.PilotA).ToListAsync()))
                .OrderBy(j => j.EndDate).Select(j => j.JobId).ToList();
            Check("fulfilment: three from two of our jobs, soonest first", o3 is { FulfilmentSource: OrderFulfilmentService.SourceJob, StockOnHand: 0, UnitsInBuild: 3 }
                  && o3.LinkedJobIds == $"{jobs[0]},{jobs[1]}" && o3.LinkedJobId == jobs[0], $"{o3.FulfilmentSource} {o3.UnitsInBuild} '{o3.LinkedJobIds}'");
            Check("fulfilment: dated by the job that finishes last", o3.EstimatedDate == Day(later), o3.EstimatedDate ?? "");
            Check("fulfilment: 2 reaction runs make 400, enough for 300", o4 is { FulfilmentSource: OrderFulfilmentService.SourceJob, UnitsInBuild: 300 } && o4.EstimatedDate == Day(polymerDone),
                  $"{o4.FulfilmentSource} {o4.UnitsInBuild} {o4.EstimatedDate}");
            Check("fulfilment: nothing found keeps the typed date", o5 is { FulfilmentSource: "", EstimatedDate: "2099-01-01" });
            Check("fulfilment: what is not ours is not supply", o6 is { FulfilmentSource: "", StockOnHand: 0, UnitsInBuild: 0 }, $"{o6.FulfilmentSource} {o6.StockOnHand} {o6.UnitsInBuild}");
            Check("fulfilment: a buy order holds no stock", o7 is { FulfilmentSource: "", StockOnHand: 0 });
            Check("fulfilment: counts", service.PendingCount == 7 && service.LinkedCount == 4, $"{service.PendingCount} {service.LinkedCount}");
            Check("fulfilment: status line", service.StatusText == string.Format(DataText.OrderFulfilmentLinked, 4, 7), service.StatusText);
            Check("fulfilment: told once", after == 1 && changes == 1, $"{after} {changes}");

            await service.RunOnceAsync();
            Check("fulfilment: a pass that finds nothing new tells no one", after == 2 && changes == 1, $"{after} {changes}");

            // The 1-run job delivers: its frigate is now in the hangar, and #3 takes it from stock
            // and the other two from the 2-run job.
            await w.AddAsync(s =>
            {
                s.Db.EsiIndustryJobs.Single(j => j.JobId == jobs[0]).Status = "delivered";
                s.Asset(Map.Yard, Map.Frig, 1);
            });
            await service.RunOnceAsync();
            var o3b = await OrderAsync(w, 3);
            Check("fulfilment: a delivered job's output is stock", o3b is { StockOnHand: 1, UnitsInBuild: 2, FulfilmentSource: OrderFulfilmentService.SourceJob }
                  && o3b.LinkedJobIds == $"{jobs[1]}", $"{o3b.StockOnHand} {o3b.UnitsInBuild} '{o3b.LinkedJobIds}'");
        }

        // ═════ Contracts ═══════════════════════════════════════════════════════════
        //
        // #1, two frigates for Buyer One at 100 m: one contract accepted yesterday at 45 m, one
        // outstanding at 46 m. Half delivered, half waiting on the buyer — and the price becomes
        // what the contracts charge, 91 m.
        // #2, one frigate for Buyer Two: the buyer turned the contract down. Cancelled.
        // #3, one frigate for Buyer Two, older contract withdrawn: let go, back on the shelf.
        // Two frigates on the shelf: #4 ranks first and takes one, #3 the other.
        // #4 (priority) and #5 for Buyer Six, one frigate and two: one outstanding contract of
        // two goes to the order it fits exactly, though the other ranks first.
        var accepted = Now.AddDays(-1);
        var rejected = Now.AddHours(-6);
        await using (var w = await newWorld(s =>
        {
            Ours(s);
            s.Asset(Map.Hub, Map.Frig, 2);
            Order(s, 1, Map.Frig, 2, daysAgo: 5, buyer: BuyerOne, price: 100_000_000);
            Contract(s, 101, BuyerOne, "finished", 45_000_000m, 1, issuedDaysAgo: 3, accepted: accepted);
            Contract(s, 102, BuyerOne, "outstanding", 46_000_000m, 1, issuedDaysAgo: 2);
            Contract(s, 109, BuyerOne, "outstanding", 1m, 1, issuedDaysAgo: 9);   // issued before the order: not its
            Order(s, 2, Map.Frig, 1, daysAgo: 5, buyer: BuyerTwo);
            Contract(s, 201, BuyerTwo, "rejected", 50_000_000m, 1, issuedDaysAgo: 1, completed: rejected);
            Order(s, 3, Map.Frig, 1, daysAgo: 4, buyer: BuyerTwo).LinkedContracts = "301:1";
            Contract(s, 301, BuyerTwo, "deleted", 50_000_000m, 1, issuedDaysAgo: 3);
            Order(s, 4, Map.Frig, 1, daysAgo: 4, priority: true, buyer: BuyerSix);
            Order(s, 5, Map.Frig, 2, daysAgo: 3, buyer: BuyerSix);
            Contract(s, 601, BuyerSix, "outstanding", 90_000_000m, 2, issuedDaysAgo: 1);
        }))
        {
            var service = w.Get<OrderFulfilmentService>();
            await service.RunOnceAsync();

            var o1 = await OrderAsync(w, 1);
            Check("contracts: one delivered, one waiting", o1 is { Status: "pending", UnitsDelivered: 1, UnitsContracted: 1, LinkedContractId: 102 }
                  && o1.LinkedContracts == "101:1,102:1", $"{o1.Status} {o1.UnitsDelivered} {o1.UnitsContracted} {o1.LinkedContractId} '{o1.LinkedContracts}'");
            Check("contracts: on contract, nothing held on the shelf", o1 is { FulfilmentSource: OrderFulfilmentService.SourceContract, StockOnHand: 0 }, $"{o1.FulfilmentSource} {o1.StockOnHand}");
            Check("contracts: the price is what they charge", Math.Abs(o1.PurchasePrice - 91_000_000) < 0.01, $"{o1.PurchasePrice:N2}");

            var o2 = await OrderAsync(w, 2);
            Check("contracts: turned down, cancelled", o2 is { Status: "canceled", LinkedContractId: 201 } && o2.CompletedOn == Day(rejected), $"{o2.Status} {o2.CompletedOn}");

            var o3 = await OrderAsync(w, 3);
            Check("contracts: a withdrawn contract is let go", o3 is { Status: "pending", LinkedContracts: "", LinkedContractId: null }, $"{o3.Status} '{o3.LinkedContracts}'");
            Check("contracts: and the order takes stock again", o3 is { FulfilmentSource: OrderFulfilmentService.SourceStock, StockOnHand: 1 }, $"{o3.FulfilmentSource} {o3.StockOnHand}");

            var o4 = await OrderAsync(w, 4);
            var o5 = await OrderAsync(w, 5);
            Check("contracts: the priority order takes the shelf's other frigate", o4 is { FulfilmentSource: OrderFulfilmentService.SourceStock, StockOnHand: 1 });
            Check("contracts: the exact fit wins the contract", o5 is { LinkedContracts: "601:2", UnitsContracted: 2 } && o4 is { LinkedContracts: "", UnitsContracted: 0 },
                  $"#4 '{o4.LinkedContracts}' #5 '{o5.LinkedContracts}'");

            // The buyer accepts the second contract: delivered, done, dated the day it was taken.
            await w.AddAsync(s =>
            {
                var c = s.Db.EsiContracts.Single(c => c.ContractId == 102);
                c.Status = "finished";
                c.DateAccepted = Now.AddHours(-1);
            });
            await service.RunOnceAsync();
            var done = await OrderAsync(w, 1);
            Check("contracts: every unit accepted completes the order", done is { Status: "completed", UnitsDelivered: 2, UnitsContracted: 0 }
                  && done.CompletedOn == Day(Now.AddHours(-1)), $"{done.Status} {done.UnitsDelivered} {done.CompletedOn}");
            Check("contracts: pending count", service.PendingCount == 3, $"{service.PendingCount}");
        }

        // ═════ Nothing pending ═══════════════════════════════════════════════════════
        await using (var w = await newWorld(null))
        {
            var service = w.Get<OrderFulfilmentService>();
            var changes = 0;
            service.PassChanged += () => changes++;
            await service.RunOnceAsync();
            Check("no orders: nothing changed", changes == 0 && service.PendingCount == 0, $"{changes} {service.PendingCount}");
        }

        await StoreShelfAsync(newWorld);
        await InboundAsync(newWorld);
        await SameDealBuyAsync(newWorld);
        await SameDealSellAsync(newWorld);
        await FinderAsync(newWorld);
        await LoopAsync(newWorld);
    }

    // ═════ A store's shelf ══════════════════════════════════════════════════════════
    //
    // Pilot A has 2 frigates at the hub and 3 at the yard. The store sells frigates from a posting
    // scoped to the hub. Its order for 4 is filled only from the hub's 2; an order taken outside
    // any store, for 3, has the 3 left everywhere else.
    const int StoreId = 1, PostingId = 1;

    static void Shop(Seed s, long assignee = 0)
    {
        s.Db.SalePostings.Add(new SalePosting { Id = PostingId, Name = "Hub frigates", Scope = "Station", LocationId = Map.Hub, LocationName = Map.NameOf(Map.Hub) });
        s.Db.SalePostingSections.Add(new SalePostingSection { Id = 1, PostingId = PostingId, Name = "Hulls" });
        s.Db.SalePostingItems.Add(new SalePostingItem { Id = 1, SectionId = 1, TypeId = Map.Frig });
        s.Db.Stores.Add(new Store { Id = StoreId, Name = "Test Store", CharacterId = Map.PilotA, CharacterName = "Pilot A", PostingId = PostingId, BuyAssigneeId = assignee });
    }

    static async Task StoreShelfAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s =>
        {
            Ours(s);
            Shop(s);
            s.Asset(Map.Hub, Map.Frig, 2);
            s.Asset(Map.Yard, Map.Frig, 3);
            var store = Order(s, 21, Map.Frig, 4, daysAgo: 2);
            store.StoreId = StoreId; store.PostingId = PostingId;
            Order(s, 22, Map.Frig, 3, daysAgo: 1);
        });
        await w.Get<OrderFulfilmentService>().RunOnceAsync();
        var fromStore = await OrderAsync(w, 21);
        var other     = await OrderAsync(w, 22);
        Check("store shelf: the store's order has only the hub's 2", fromStore is { StockOnHand: 2, FulfilmentSource: OrderFulfilmentService.SourceNone },
              $"{fromStore.StockOnHand} '{fromStore.FulfilmentSource}'");
        Check("store shelf: the other order has the 3 left", other is { StockOnHand: 3, FulfilmentSource: OrderFulfilmentService.SourceStock },
              $"{other.StockOnHand} '{other.FulfilmentSource}'");

        // The item's stock figure is a ceiling: one on the shelf however many are there.
        await w.AddAsync(s => s.Db.SalePostingItems.Single().InStockOverride = 1);
        await w.Get<OrderFulfilmentService>().RunOnceAsync();
        Check("store shelf: a stock override caps the shelf", (await OrderAsync(w, 21)).StockOnHand == 1, $"{(await OrderAsync(w, 21)).StockOnHand}");
    }

    // ═════ A buy order: goods coming in ═════════════════════════════════════════════
    //
    // The store buys 2 frigates from Buyer One at 100,000 (its buy listings are contracted to
    // Pilot A). Buyer One's contract to Pilot A for the 2 frigates, issued after the order and
    // asking 120,000: linked, waiting on us, flagged as asking more. Accepted: the order is done.
    static async Task InboundAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s =>
        {
            Ours(s);
            Shop(s, assignee: Map.PilotA);
            var buy = Order(s, 31, Map.Frig, 2, daysAgo: 2, buyer: BuyerOne, side: StorePosting.Buy, price: 100_000);
            buy.StoreId = StoreId;
            s.Db.EsiContracts.Add(new ContractRecord
            {
                ContractId = 301, OwnerId = Map.PilotA, OwnerType = "character", IssuerId = BuyerOne, IssuerCorporationId = OtherCorp,
                AssigneeId = Map.PilotA, Type = "item_exchange", Status = "outstanding", Availability = "personal", Price = 120_000m,
                DateIssued = Now.AddDays(-1), DateExpired = Now.AddDays(13), ItemsPulled = true,
            });
            s.Db.EsiContractItems.Add(new ContractItem { ContractId = 301, RecordId = 3_010, TypeId = Map.Frig, Quantity = 2, IsIncluded = true });
            // Issued before the order: never its contract.
            s.Db.EsiContracts.Add(new ContractRecord
            {
                ContractId = 302, OwnerId = Map.PilotA, OwnerType = "character", IssuerId = BuyerOne, IssuerCorporationId = OtherCorp,
                AssigneeId = Map.PilotA, Type = "item_exchange", Status = "outstanding", Availability = "personal", Price = 90_000m,
                DateIssued = Now.AddDays(-3), DateExpired = Now.AddDays(11), ItemsPulled = true,
            });
            s.Db.EsiContractItems.Add(new ContractItem { ContractId = 302, RecordId = 3_020, TypeId = Map.Frig, Quantity = 2, IsIncluded = true });
        });
        var service = w.Get<OrderFulfilmentService>();
        await service.RunOnceAsync();
        var o = await OrderAsync(w, 31);
        Check("inbound: the seller's contract is linked", o is { FulfilmentSource: OrderFulfilmentService.SourceContract, LinkedContractId: 301, StockOnHand: 0 },
              $"'{o.FulfilmentSource}' {o.LinkedContractId} {o.LinkedContracts}");
        Check("inbound: what the contract asks is kept beside the quote", Math.Abs(o.ContractedPrice - 120_000) < 0.01 && Math.Abs(o.PurchasePrice - 100_000) < 0.01 && o.AsksMore,
              $"{o.ContractedPrice} {o.PurchasePrice}");

        await w.AddAsync(s =>
        {
            var c = s.Db.EsiContracts.Single(c => c.ContractId == 301);
            c.Status = "finished"; c.DateAccepted = Now.AddHours(-2);
        });
        await service.RunOnceAsync();
        Check("inbound: accepted, the buy order is done", (await OrderAsync(w, 31)) is { Status: "completed", UnitsDelivered: 2 }, (await OrderAsync(w, 31)).Status);
    }

    // ═════ The same deal from somebody else ═════════════════════════════════════════
    //
    // People build and buy on alts. An order nobody it names has a contract for is matched by its
    // item, units and price, all three exactly, whoever the contract is with.
    const long Alt = 2_112_000_050, AltTwo = 2_112_000_051;
    const int  AltCorp = 98_910_050, SomeAlliance = 99_910_001;

    static void Deal(Seed s, int id, long from, long to, decimal price, int frigates, double issuedDaysAgo,
                     string status = "outstanding", string availability = "personal", bool wantsGoods = false, int fromCorp = OtherCorp)
    {
        s.Db.EsiContracts.Add(new ContractRecord
        {
            ContractId = id, OwnerId = Map.PilotA, OwnerType = "character", IssuerId = from, IssuerCorporationId = fromCorp,
            AssigneeId = to, Type = "item_exchange", Status = status, Availability = availability, Price = price,
            DateIssued = Now.AddDays(-issuedDaysAgo), DateExpired = Now.AddDays(13), ItemsPulled = true,
        });
        s.Db.EsiContractItems.Add(new ContractItem { ContractId = id, RecordId = id * 10L, TypeId = Map.Frig, Quantity = frigates, IsIncluded = true });
        if (wantsGoods)
            s.Db.EsiContractItems.Add(new ContractItem { ContractId = id, RecordId = id * 10L + 1, TypeId = Map.MinA, Quantity = 1, IsIncluded = false });
    }

    static async Task SameDealBuyAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        TrackedOrder Buy(Seed s, int id, int units, double price, long seller, double daysAgo = 5)
        {
            var o = Order(s, id, Map.Frig, units, daysAgo, buyer: seller, side: StorePosting.Buy, price: price);
            o.StoreId = StoreId;
            return o;
        }

        await using var w = await newWorld(s =>
        {
            Ours(s);
            Shop(s, assignee: Map.PilotA);
            // #51: 233 at 3,035,990,000, from the seller's alt. #52: a different price; #53: a
            // different number; #54: made before the order; #55: wants goods as well; #56: no price
            // agreed, so nothing to know it by; #57: from ourselves, moving our own goods.
            Buy(s, 51, 233, 3_035_990_000, BuyerOne);  Deal(s, 501, Alt, Map.PilotA, 3_035_990_000m, 233, 1);
            Buy(s, 52, 10, 1_000_000, BuyerOne);       Deal(s, 502, Alt, Map.PilotA, 1_000_001m, 10, 1);
            Buy(s, 53, 20, 2_000_000, BuyerOne);       Deal(s, 503, Alt, Map.PilotA, 2_000_000m, 21, 1);
            Buy(s, 54, 30, 3_000_000, BuyerOne, 2);    Deal(s, 504, Alt, Map.PilotA, 3_000_000m, 30, 3);
            Buy(s, 55, 40, 4_000_000, BuyerOne);       Deal(s, 505, Alt, Map.PilotA, 4_000_000m, 40, 1, wantsGoods: true);
            Buy(s, 56, 50, 0, BuyerOne);               Deal(s, 506, Alt, Map.PilotA, 0m, 50, 1);
            Buy(s, 57, 60, 6_000_000, BuyerOne);       Deal(s, 507, Map.PilotA, Map.PilotA, 6_000_000m, 60, 1, fromCorp: Map.OwnCorp);
            // #58 and #59, two sellers quoted the same for the same number: one contract from an alt
            // could be either's, so it is nobody's. #60 and #61, one seller twice: two contracts, one each.
            Buy(s, 58, 70, 7_000_000, BuyerOne);       Buy(s, 59, 70, 7_000_000, BuyerTwo);
            Deal(s, 508, Alt, Map.PilotA, 7_000_000m, 70, 1);
            Buy(s, 60, 80, 8_000_000, BuyerOne);       Buy(s, 61, 80, 8_000_000, BuyerOne);
            Deal(s, 510, Alt, Map.PilotA, 8_000_000m, 80, 1);  Deal(s, 511, AltTwo, Map.PilotA, 8_000_000m, 80, 1);
            // #62: the seller's own contract at another price still comes before an alt's at the exact one.
            Buy(s, 62, 90, 9_000_000, BuyerSix);       Deal(s, 512, Alt, Map.PilotA, 9_000_000m, 90, 1);
            Deal(s, 513, BuyerSix, Map.PilotA, 9_500_000m, 90, 1);
            // #63: contract 514 already filled a completed order of somebody else's.
            Buy(s, 63, 100, 10_000_000, BuyerOne);     Deal(s, 514, Alt, Map.PilotA, 10_000_000m, 100, 1, status: "finished");
            var done = Buy(s, 64, 100, 10_000_000, BuyerTwo);
            done.Status = "completed"; done.LinkedContracts = "514:100"; done.LinkedContractId = 514; done.UnitsDelivered = 100;
        });
        var service = w.Get<OrderFulfilmentService>();
        await service.RunOnceAsync();

        async Task Is(string what, int order, string links)
        {
            var o = await OrderAsync(w, order);
            Check($"same deal, buying: {what}", o.LinkedContracts == links, $"#{order} '{o.LinkedContracts}', not '{links}'");
        }
        await Is("an alt's contract for the item, units and price", 51, "501:233");
        Check("same deal, buying: and it waits on us, at the price quoted", await OrderAsync(w, 51) is { UnitsContracted: 233, AsksMore: false, Status: "pending" });
        await Is("not at another price", 52, "");
        await Is("not for another number", 53, "");
        await Is("not from before the order", 54, "");
        await Is("not one that wants goods too", 55, "");
        await Is("not without a price", 56, "");
        await Is("not our own", 57, "");
        await Is("not when it could be either of two sellers' (1)", 58, "");
        await Is("not when it could be either of two sellers' (2)", 59, "");
        var both = new[] { (await OrderAsync(w, 60)).LinkedContracts, (await OrderAsync(w, 61)).LinkedContracts };
        Check("same deal, buying: one seller's two orders take a contract each", both.Order().SequenceEqual(["510:80", "511:80"]), string.Join(" | ", both));
        await Is("the seller's own contract first, whatever its price", 62, "513:90");
        await Is("not one that filled somebody else's order", 63, "");

        // The first of the two sellers' is linked by hand, to a contract of their own: the other is then the only one left.
        await w.AddAsync(s =>
        {
            Deal(s, 509, BuyerOne, Map.PilotA, 7_000_000m, 70, 0.5);
        });
        await service.RunOnceAsync();
        await Is("the named seller's goes to them", 58, "509:70");
        await Is("which leaves the other to the one still waiting", 59, "508:70");

        await w.AddAsync(s => s.Db.EsiContracts.Single(c => c.ContractId == 501).Status = "finished");
        await service.RunOnceAsync();
        Check("same deal, buying: accepted, the order is done", await OrderAsync(w, 51) is { Status: "completed", UnitsDelivered: 233 });
    }

    static async Task SameDealSellAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s =>
        {
            Ours(s);
            // Four buyers' orders, contracted at the exact price: to the buyer's alt corporation;
            // to anyone; to a whole alliance; and one an alt turned down.
            Order(s, 71, Map.Frig, 1, daysAgo: 5, buyer: BuyerOne, price: 1_000_000);
            Deal(s, 701, Map.PilotA, AltCorp, 1_000_000m, 1, 1, fromCorp: Map.OwnCorp);
            Order(s, 72, Map.Frig, 1, daysAgo: 5, buyer: BuyerOne, price: 2_000_000);
            Deal(s, 702, Map.PilotA, 0, 2_000_000m, 1, 1, availability: "public", fromCorp: Map.OwnCorp);
            Order(s, 73, Map.Frig, 1, daysAgo: 5, buyer: BuyerOne, price: 3_000_000);
            Deal(s, 703, Map.PilotA, SomeAlliance, 3_000_000m, 1, 1, fromCorp: Map.OwnCorp);
            Order(s, 74, Map.Frig, 1, daysAgo: 5, buyer: BuyerOne, price: 4_000_000);
            Deal(s, 704, Map.PilotA, Alt, 4_000_000m, 1, 1, status: "rejected", fromCorp: Map.OwnCorp);
            // Somebody else's contract that we can see is no sale of ours.
            Order(s, 75, Map.Frig, 1, daysAgo: 5, buyer: BuyerOne, price: 5_000_000);
            Deal(s, 705, Outsider, Alt, 5_000_000m, 1, 1);
        });
        await w.Get<OrderFulfilmentService>().RunOnceAsync();
        foreach (var (what, order, links) in new[]
                 {
                     ("to the buyer's alt corporation", 71, "701:1"), ("not a public one", 72, ""), ("not one to an alliance", 73, ""),
                     ("not one turned down", 74, ""), ("not somebody else's", 75, ""),
                 })
        {
            var o = await OrderAsync(w, order);
            Check($"same deal, selling: {what}", o.LinkedContracts == links && o.Status == "pending", $"#{order} {o.Status} '{o.LinkedContracts}'");
        }
    }

    // ═════ Finding one by hand ══════════════════════════════════════════════════════
    static async Task FinderAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s =>
        {
            Ours(s);
            s.Db.UniverseNames.Add(new UniverseName { EntityId = Alt, Name = "Builder Alt", Category = "character" });
            s.Db.UniverseNames.Add(new UniverseName { EntityId = BuyerOne, Name = "Buyer One", Category = "character" });
            Deal(s, 801, Alt, Map.PilotA, 100m, 5, 3);
            s.Db.EsiContractItems.Add(new ContractItem { ContractId = 801, RecordId = 8_019, TypeId = Map.Frig, Quantity = 2, IsIncluded = true });   // a second stack
            Deal(s, 802, Alt, Map.PilotA, 200m, 5, 2, status: "deleted");
            Deal(s, 803, Map.PilotA, BuyerOne, 300m, 1, 1, fromCorp: Map.OwnCorp);
            // The corporation's older copy of a contract the character's has seen accepted.
            s.Db.EsiContracts.Add(new ContractRecord
            {
                ContractId = 803, OwnerId = Map.OwnCorp, OwnerType = "corporation", IssuerId = Map.PilotA, IssuerCorporationId = Map.OwnCorp,
                AssigneeId = BuyerOne, Type = "item_exchange", Status = "finished", Availability = "personal", Price = 300m,
                DateIssued = Now.AddDays(-1), DateExpired = Now.AddDays(13), ItemsPulled = true,
            });
            var o = Order(s, 81, Map.Frig, 1, daysAgo: 2, buyer: BuyerOne);
            o.OrderRef = "ABC123"; o.LinkedContracts = "803:1"; o.LinkedContractId = 803;
        });
        var finder = w.Get<OrderContractFinder>();
        var to   = await finder.ListAsync(incoming: true);
        var from = await finder.ListAsync(incoming: false);
        Check("finder: what is made out to us, and not what was withdrawn", to.Select(c => c.ContractId).SequenceEqual([801]), string.Join(",", to.Select(c => c.ContractId)));
        Check("finder: who made it and what it holds, stacks together", to is [{ Party: "Builder Alt" } c] && c.Units[Map.Frig] == 7 && c.Contents.EndsWith("×7"), to.FirstOrDefault()?.ToString() ?? "none");
        Check("finder: what we issued, once, as settled as anyone has seen it", from is [{ ContractId: 803, Party: "Buyer One", Status: "finished" }], string.Join(",", from.Select(c => $"{c.ContractId} {c.Party} {c.Status}")));
        Check("finder: the order it is on", from.Count == 1 && from[0].OrderRefs.SequenceEqual(["ABC123"]));
    }

    // ═════ The loop ═══════════════════════════════════════════════════════════════
    //
    // Started, it passes at once and says so; a nudge runs the next pass straight away; stopped,
    // it can be started again.
    static async Task LoopAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s => { Ours(s); s.Asset(Map.Hub, Map.Frig, 1); Order(s, 41, Map.Frig, 1, daysAgo: 1); });
        var service = w.Get<OrderFulfilmentService>();
        var passes = 0;
        service.AfterPass = _ => { Interlocked.Increment(ref passes); return Task.CompletedTask; };

        static async Task<bool> Until(Func<bool> ok)
        {
            for (var i = 0; i < 200 && !ok(); i++) await Task.Delay(50);
            return ok();
        }

        service.Nudge();   // not running yet: harmless
        service.Start();
        service.Start();   // twice is once
        // Each waited on as asserted: the loop writes them from its own thread.
        Check("loop: the first pass runs at once", await Until(() => service.LastRunAt is not null && Volatile.Read(ref passes) >= 1), $"{passes}");
        Check("loop: the next pass is due in thirty seconds", await Until(() => service.NextRunAt - service.LastRunAt == TimeSpan.FromSeconds(30)),
              $"{service.LastRunAt:O} {service.NextRunAt:O}");
        Check("loop: it says so", await Until(() => service.StatusText == string.Format(DataText.OrderFulfilmentLinked, 1, 1)), service.StatusText);
        Check("loop: the order is linked to stock", (await OrderAsync(w, 41)).FulfilmentSource == OrderFulfilmentService.SourceStock);

        var before = Volatile.Read(ref passes);
        service.Nudge();
        service.Nudge();   // a burst is one early pass
        Check("loop: a nudge runs a pass now", await Until(() => Volatile.Read(ref passes) > before), $"{passes} {before}");

        await service.StopAsync();
        await service.StopAsync();   // stopped twice is harmless
        var stopped = Volatile.Read(ref passes);
        service.Nudge();   // stopped: harmless
        service.Start();
        Check("loop: and it starts again", await Until(() => Volatile.Read(ref passes) > stopped), $"{passes} {stopped}");
        await service.StopAsync();
    }
}
