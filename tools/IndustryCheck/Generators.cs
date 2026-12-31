using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;
using static Checks;

/// <summary>
/// The Worklist's other generators — stock moved between a character and the default corporation,
/// ore waiting at the refinery, wraps in asset safety, standing buy orders that need a hand — then
/// the readings the Bottlenecks tab takes of a run, and the two ways a haul is ticked off (flown,
/// or handed to a courier). Every figure worked from the seed beside it.
/// </summary>
static class GeneratorChecks
{
    static List<WorklistItem> From(WorklistRun run, string source) =>
        run.Sections.Where(s => s.SourceId == source).SelectMany(s => s.Items).ToList();

    static string Dump(IEnumerable<WorklistItem> items) => string.Join(" | ", items.Select(i =>
        $"{i.Key} {i.Readiness} q{i.Quantity} c{i.CharacterId} '{i.Title}' '{i.BlockedBy}'"
        + (i.Lines.Count > 0 ? " lines=" + string.Join(",", i.Lines.Select(l => $"{l.TypeId}x{l.Quantity}")) : "")));

    static async Task<WorklistRun> BuildAsync(World w)
    {
        var run = await w.Get<WorklistService>().BuildAsync();
        foreach (var s in run.Sections.Where(s => s.Error is not null))
            Fail($"worklist section {s.SourceId} failed", s.Error!);
        return run;
    }

    static string Inv(long v) => v.ToString(CultureInfo.InvariantCulture);

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await TransfersAsync(newWorld);
        await CarriedTransfersAsync(newWorld);
        await RefiningAsync(newWorld);
        await AssetSafetyAsync(newWorld);
        await StandingBuyOrdersAsync(newWorld);
        await BottlenecksAndHaulMarksAsync(newWorld);
    }

    // ═════ Transfers ═══════════════════════════════════════════════════════════════
    //
    // Test Corp is the default corporation and has a hangar at the yard (it holds 200 Mineral A
    // there). Pilot A keeps 30 components at the yard, which a stock rule lists: all 30 go to the
    // corporation, by Pilot A, who is in it. Pilot B's character level keeps 50 Mineral A with
    // Pilot B at the yard and Pilot B has none: 50 of the corporation's 200 go to Pilot B.
    static async Task TransfersAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s =>
        {
            s.Pref(WorklistSettings.DefaultCorpKey, Inv(Map.OwnCorp));
            s.Rule("Build", false, (Map.Part, 20));
            s.Asset(Map.Yard, Map.Part, 30);
            s.Asset(Map.Yard, Map.MinA, 200, owner: Map.OwnCorp, ownerType: "corporation");
            var kept = s.Group("Pilot B's kit", (Map.MinA, 50));
            s.Db.WorklistCharacterLevels.Add(new WorklistCharacterLevel
            {
                Id = Seed.NextId(), GroupId = kept, LocationId = Map.Yard, LocationName = Map.NameOf(Map.Yard),
                CharacterId = Map.PilotB, CharacterName = "Pilot B",
            });
        });
        var run = await BuildAsync(w);
        var moves = From(run, TransferGenerator.SourceId);
        var toCorp = moves.FirstOrDefault(i => i.Key == $"transfer:{Map.PilotA}:{Map.OwnCorp}:{Map.Yard}");
        Check("transfers: Pilot A gives the 30 components to the corporation",
              toCorp is { Kind: WorklistKind.Transfer, TypeId: Map.Part, Quantity: 30, CharacterId: Map.PilotA, LocationId: Map.Yard }, Dump(moves));
        Check("transfers: in the corporation, so a plain transfer", toCorp?.Detail.Contains("Pilot A", StringComparison.Ordinal) == true
              && toCorp.Priority == WorklistPriority.TransferToCorp, toCorp?.Detail ?? "");
        var toB = moves.FirstOrDefault(i => i.Key == $"transfer:{Map.OwnCorp}:{Map.PilotB}:{Map.Yard}");
        Check("transfers: Pilot B is given the 50 Mineral A its level keeps",
              toB is { TypeId: Map.MinA, Quantity: 50, CharacterId: Map.PilotB } && toB.Priority == WorklistPriority.TransferToCharacter, Dump(moves));
        Check("transfers: nothing else moves", moves.Count == 2, Dump(moves));

        // Pilot B now holds 46: within the 10% restock band of 50, so nothing is given; and 60,
        // over the 10% surplus band, would send the 10 over back.
        await w.AddAsync(s => s.Asset(Map.Yard, Map.MinA, 46, owner: Map.PilotB));
        var banded = From(await BuildAsync(w), TransferGenerator.SourceId);
        Check("transfers: 46 of 50 is inside the restock band", banded.All(i => !i.Key.EndsWith($":{Map.PilotB}:{Map.Yard}", StringComparison.Ordinal)), Dump(banded));
        await w.AddAsync(s => s.Asset(Map.Yard, Map.MinA, 14, owner: Map.PilotB));
        var over = From(await BuildAsync(w), TransferGenerator.SourceId);
        Check("transfers: 60 of 50 sends the 10 over back to the corporation",
              over.FirstOrDefault(i => i.Key == $"transfer:{Map.PilotB}:{Map.OwnCorp}:{Map.Yard}") is { TypeId: Map.MinA, Quantity: 10, CharacterId: Map.PilotB }, Dump(over));

        // No default corporation and no character levels: nothing at all.
        await w.Get<WorklistSettings>().SetDefaultCorporationAsync(0);
        await w.AddAsync(s => s.Db.WorklistCharacterLevels.RemoveRange(s.Db.WorklistCharacterLevels));
        var none = From(await BuildAsync(w), TransferGenerator.SourceId);
        Check("transfers: none without a default corporation or a level", none.Count == 0, Dump(none));
    }

    // ═════ Transfers out of a hold a haul is emptying ════════════════════════════════
    //
    // Pilot A sits in a ship at the hub, where the corporation has a hangar, with 30 Mineral A and
    // 5 Mineral B in the hold. The 30 were picked up for the yard: a haul puts them down there, so
    // only the 5 are to hand over. Anything no haul is taking stays a task.
    static async Task CarriedTransfersAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        var polled = DateTimeOffset.UtcNow.AddMinutes(-10);
        void Hold(Seed s)
        {
            s.Pref(WorklistSettings.DefaultCorpKey, Inv(Map.OwnCorp));
            s.Rule("Build", false, (Map.MinA, 1), (Map.MinB, 1));
            s.Asset(Map.Hub, Map.MinC, 1, owner: Map.OwnCorp, ownerType: "corporation");
            var ship = s.Asset(Map.Hub, Map.Frig, 1);
            s.Db.EsiAssets.Local.Single(a => a.ItemId == ship).IsSingleton = true;
            foreach (var (typeId, qty) in new[] { (Map.MinA, 30), (Map.MinB, 5) })
            {
                var item  = s.Asset(Map.Hub, typeId, qty);
                var cargo = s.Db.EsiAssets.Local.Single(a => a.ItemId == item);
                (cargo.LocationId, cargo.LocationType, cargo.LocationFlag) = (ship, "item", "Cargo");
            }
            s.Db.CharacterStatuses.Add(new CharacterStatus { CharacterId = Map.PilotA, Online = true, SolarSystemId = Map.SysHub, ShipTypeId = Map.Frig, ShipItemId = ship });
            s.Db.AssetSnapshots.Add(new AssetSnapshot { OwnerId = Map.PilotA, OwnerType = "character", Kind = "assets", AsOf = polled, PolledAt = polled });
        }
        void PickedUp(Seed s) => s.Db.HaulMarks.Add(new HaulMark
        {
            PilotId = Map.PilotA, FromId = Map.Hub, ToId = Map.Yard, TypeId = Map.MinA, Units = 30,
            OwnerType = "corporation", OwnerId = Map.OwnCorp, PickedAt = polled.AddMinutes(-10),
        });
        var hold = WorklistText.TransferSomeInHold;

        await using (var w = await newWorld(Hold))
        {
            var moves = From(await BuildAsync(w), TransferGenerator.SourceId);
            Check("carried: with no haul taking it, all of the hold is to hand over",
                  moves is [{ Lines: [{ TypeId: Map.MinA, Quantity: 30 }, { TypeId: Map.MinB, Quantity: 5 }] } t] && t.Detail.EndsWith(hold, StringComparison.Ordinal), Dump(moves));

            await w.AddAsync(PickedUp);
            var run = await BuildAsync(w);
            moves = From(run, TransferGenerator.SourceId);
            Check("carried: the haul puts down the 30 at the yard", run.AllItems.SelectMany(i => i.OutOfHold()).ToList() is [(Map.PilotA, Map.MinA, 30)], Dump(run.AllItems));
            Check("carried: only the 5 nothing is taking are to hand over",
                  moves is [{ TypeId: Map.MinB, Quantity: 5, Lines: [] } b] && b.Detail.EndsWith(hold, StringComparison.Ordinal)
                  && b.Title.Contains("Test Mineral B", StringComparison.Ordinal), Dump(moves));

            // More of the same in the hangar is still to hand over.
            await w.AddAsync(s => s.Asset(Map.Hub, Map.MinA, 12));
            moves = From(await BuildAsync(w), TransferGenerator.SourceId);
            Check("carried: what is in the hangar still is",
                  moves is [{ Lines: [{ TypeId: Map.MinA, Quantity: 12 }, { TypeId: Map.MinB, Quantity: 5 }] }], Dump(moves));

            // Put down, and the pilot not polled since: the poll still has it in the hold.
            await w.AddAsync(s => s.Db.HaulMarks.Single().DeliveredAt = polled.AddMinutes(5));
            run = await BuildAsync(w);
            moves = From(run, TransferGenerator.SourceId);
            Check("carried: put down, it does not come back before the next poll",
                  !run.AllItems.SelectMany(i => i.OutOfHold()).Any()
                  && moves is [{ Lines: [{ TypeId: Map.MinA, Quantity: 12 }, { TypeId: Map.MinB, Quantity: 5 }] }], Dump(moves));
        }

        // Nothing but what the haul is taking: no task at all.
        await using (var w = await newWorld(s =>
        {
            Hold(s);
            PickedUp(s);
            s.Db.EsiAssets.Remove(s.Db.EsiAssets.Local.Single(a => a.TypeId == Map.MinB));
        }))
        {
            var moves = From(await BuildAsync(w), TransferGenerator.SourceId);
            Check("carried: all of it on its way, no transfer", moves.Count == 0, Dump(moves));

            // The hold is another ship's: not what the pilot is carrying.
            await w.AddAsync(s => s.Db.CharacterStatuses.Single().ShipItemId = 1);
            moves = From(await BuildAsync(w), TransferGenerator.SourceId);
            Check("carried: another ship's hold is not the one being emptied", moves is [{ TypeId: Map.MinA, Quantity: 30 }], Dump(moves));
        }
    }

    // ═════ Refining ════════════════════════════════════════════════════════════════
    //
    // The park reprocesses at the Refinery (linked to the yard). There: 250 Test Ore, reprocessed
    // in batches of 100, and 7 compressed gas, decompressed a unit at a time; at the hub, ore the
    // park never meant to refine. One refine task of 200 (two whole batches; 50 stay put) and one
    // decompression of 7, both at the yard; nothing for the hub.
    const int Ore = 910_700, Gas = 910_710;

    static void OreTypes(Seed s)
    {
        s.Db.SdeCategories.Add(new SdeCategory { CategoryId = 25, Name = "Asteroid", Published = true });
        s.Db.SdeGroups.Add(new SdeGroup { GroupId = 9903, CategoryId = 25, Name = "Test Ore Group", Published = true });
        s.Db.SdeGroups.Add(new SdeGroup { GroupId = 4168, CategoryId = 2, Name = "Compressed Gas", Published = true });
        s.Db.SdeTypes.Add(new SdeType { TypeId = Ore, GroupId = 9903, Name = "Compressed Test Ore", Volume = 0.01, Published = true, PortionSize = 100 });
        s.Db.SdeTypes.Add(new SdeType { TypeId = Gas, GroupId = 4168, Name = "Test Compressed Gas", Volume = 0.1, Published = true, PortionSize = 1 });
        s.Db.SdeTypeMaterials.Add(new SdeTypeMaterial { TypeId = Ore, MaterialTypeId = Map.MinA, Quantity = 400 });
        s.Db.SdeTypeMaterials.Add(new SdeTypeMaterial { TypeId = Ore, MaterialTypeId = Map.MinB, Quantity = 200 });
    }

    static async Task RefiningAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        {
            await using var w = await newWorld(s =>
            {
                OreTypes(s);
                s.Db.IndyCategoryAssignments.Add(new IndyCategoryAssignment { Id = 50, ParkId = Map.Park, CategoryKey = "reprocessing", StructureId = Map.Refinery });
                s.Asset(Map.Yard, Ore, 250);
                s.Asset(Map.Yard, Gas, 7);
                s.Asset(Map.Hub, Ore, 1_000);
            });
            var tasks = From(await BuildAsync(w), "refining");
            var refine = tasks.FirstOrDefault(i => i.Key == $"refining:refine:{Map.Yard}");
            Check("refining: 200 of the 250 ore, whole batches only", refine is { Kind: WorklistKind.Refine, Quantity: 200, LocationId: Map.Yard, Readiness: WorklistReadiness.Ready }
                  && refine.Lines.SingleOrDefault() is { TypeId: Ore, Quantity: 200 }, Dump(tasks));
            Check("refining: the title names the ore and the units", refine?.Title == string.Format(WorklistText.RefineTitleOne, "Compressed Test Ore", 200L), refine?.Title ?? "");
            var gas = tasks.FirstOrDefault(i => i.Key == $"refining:decompress:{Map.Yard}");
            Check("refining: all 7 gas, a unit at a time", gas is { Kind: WorklistKind.Decompress, Quantity: 7 }, Dump(tasks));
            Check("refining: nothing at the hub", tasks.Count == 2, Dump(tasks));
        }

        // ═════ Buying ore for its minerals ═════════════════════════════════════════════
        //
        // Keep 20 components, nothing on hand, buying refined material switched on and no haul
        // cost entered: compressed ore is always taken where it yields what is short. The job
        // wants 175 Mineral A and 88 Mineral B; a batch of 100 ore gives 400 × 0.9063 = 362 A and
        // 200 × 0.9063 = 181 B, so one batch covers both, leaving 187 A and 93 B over.
        {
            await using var w = await newWorld(s =>
            {
                OreTypes(s);
                s.Pref(WorklistSettings.IndustryBuyLocationKey, Inv(Map.Hub));
                s.Pref(WorklistSettings.IndustryBuyLocationNameKey, Map.NameOf(Map.Hub));
                s.Pref(WorklistSettings.BuyRefinedKey, "1");
                s.Db.WorklistMarketAlts.Add(new WorklistMarketAlt { LocationId = Map.Hub, LocationName = Map.NameOf(Map.Hub), CharacterId = Map.PilotB, CharacterName = "Pilot B" });
                s.Db.MarketItemPrices.Add(new MarketItemPrice { ConfigId = 1, TypeId = Ore, SellPrice = 20, BuyPrice = 10, Midpoint = 15 });
                s.Rule("Build", false, (Map.Part, 20));
                s.Print(Map.Yard, Map.PartPrint, original: true);
            });
            var buys = From(await BuildAsync(w), "material_purchases");
            var ore = buys.FirstOrDefault(i => i.Key == $"industry_buy_refined:{Ore}");
            Check("refined: one batch of ore bought for both minerals", ore is { Kind: WorklistKind.Buy, Quantity: 100, TypeId: Ore, CharacterId: Map.PilotB, LocationId: Map.Hub }, Dump(buys));
            Check("refined: it says what is left over", ore?.Detail.Contains("187", StringComparison.Ordinal) == true && ore.Detail.Contains("93", StringComparison.Ordinal), ore?.Detail ?? "");
            Check("refined: the minerals themselves are not bought", buys.All(i => i.Key is not ("industry_buy:910001" or "industry_buy:910002")), Dump(buys));
        }
    }

    // ═════ Asset safety ════════════════════════════════════════════════════════════
    //
    // Pilot A has a wrap in asset safety holding 500 Mineral A and 12 components, and was told its
    // window opened yesterday and closes in 18 days, delivering to the hub if left: one task, to
    // pick a station now. Pilot B has a wrap nobody was told about: no window on record, no task.
    static long FileTime(DateTimeOffset at) => at.UtcDateTime.ToFileTimeUtc();

    static async Task AssetSafetyAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        var now  = DateTimeOffset.UtcNow;
        var full = new DateTimeOffset(DateTime.FromFileTimeUtc(FileTime(now.AddDays(18))));
        long wrapA = 0;
        await using var w = await newWorld(s =>
        {
            CharacterAsset Wrap(long owner)
            {
                var id = s.Asset(AssetSafetyGenerator.SafetyLocationId, AssetSafetyGenerator.WrapTypeId, 1, owner: owner);
                var row = s.Db.ChangeTracker.Entries<CharacterAsset>().Single(e => e.Entity.ItemId == id).Entity;
                row.LocationFlag = "AssetSafety"; row.LocationType = "solar_system";
                return row;
            }
            void In(CharacterAsset wrap, int typeId, int qty)
            {
                var id = s.Asset(wrap.ItemId, typeId, qty, owner: wrap.OwnerId);
                var row = s.Db.ChangeTracker.Entries<CharacterAsset>().Single(e => e.Entity.ItemId == id).Entity;
                row.LocationType = "item"; row.LocationFlag = "AssetSafety";
            }
            var a = Wrap(Map.PilotA);
            wrapA = a.ItemId;
            In(a, Map.MinA, 500);
            In(a, Map.Part, 12);
            In(Wrap(Map.PilotB), Map.MinB, 40);

            s.Db.EsiNotifications.Add(new CharacterNotification
            {
                NotificationId = 9_100_000_001, CharacterId = Map.PilotA, Type = AssetSafetyGenerator.SafetyNotification,
                SenderId = Map.OwnCorp, SenderType = "corporation", Timestamp = now.AddDays(-2),
                Text = $"assetSafetyDurationFull: 18144000000000\nassetSafetyFullTimestamp: {FileTime(full)}\n"
                     + $"assetSafetyMinimumTimestamp: {FileTime(now.AddDays(-1))}\nisCorpOwned: false\nitemID: 1090000000099\n"
                     + $"newStationID: {Map.Hub}\nsolarSystemID: {Map.SysYard}\nstructureID: &id001 1090000000099\nstructureName: A Lost Structure\n",
            });
        });
        var tasks = From(await BuildAsync(w), "asset_safety");
        var a = tasks.SingleOrDefault();
        Check("asset safety: one task, Pilot A's", tasks.Count == 1 && a is { Kind: WorklistKind.AssetSafety, CharacterId: Map.PilotA, LocationId: Map.Hub, Readiness: WorklistReadiness.Ready },
              Dump(tasks));
        Check("asset safety: keyed on the owner and the deadline", a?.Key == $"asset_safety:{Map.PilotA}:{full.UtcTicks}", a?.Key ?? "");
        Check("asset safety: what the wrap holds, the most first",
              a?.Lines is [{ TypeId: Map.MinA, Quantity: 500 }, { TypeId: Map.Part, Quantity: 12 }], Dump(tasks));
        Check("asset safety: the station it lands in, named", a?.Title.StartsWith(Map.NameOf(Map.Hub), StringComparison.Ordinal) == true, a?.Title ?? "");

        // The window not yet open: listed as waiting, with the date it opens.
        await w.AddAsync(s =>
        {
            var n = s.Db.EsiNotifications.Single();
            n.Text = n.Text!.Replace($"assetSafetyMinimumTimestamp: {FileTime(now.AddDays(-1))}", $"assetSafetyMinimumTimestamp: {FileTime(now.AddDays(3))}", StringComparison.Ordinal);
        });
        var waiting = From(await BuildAsync(w), "asset_safety").SingleOrDefault();
        Check("asset safety: before the window opens it waits", waiting is { Readiness: WorklistReadiness.Waiting } && waiting.BlockedBy.Length > 0, waiting?.BlockedBy ?? "");

        // Matching: the newest wrap takes the newest event; two wraps of one event far apart are not one event.
        var events = new List<AssetSafetyGenerator.SafetyEvent>
        {
            new(Map.PilotA, false, now.AddDays(-2), now.AddDays(-1), full, Map.Hub, 1),
            new(Map.PilotA, false, now.AddDays(-5), now.AddDays(-4), full.AddDays(-3), Map.Yard, 2),
        };
        var matched = AssetSafetyGenerator.Match(new Dictionary<(long, bool), List<long>> { [(Map.PilotA, false)] = [wrapA, wrapA - 10] },
                                                 events, new Dictionary<long, long> { [Map.PilotA] = Map.OwnCorp });
        Check("asset safety: the newest wrap is the newest event's", matched.GetValueOrDefault(wrapA)?.Structure == 1 && matched.GetValueOrDefault(wrapA - 10)?.Structure == 2);
        Check("asset safety: the window's end read off the text", AssetSafetyGenerator.WindowEnd($"assetSafetyFullTimestamp: {FileTime(full)}\n") == full
              && AssetSafetyGenerator.WindowEnd("") is null);
    }

    // ═════ Standing buy orders ═════════════════════════════════════════════════════
    //
    // Three standing orders at the hub, whose market alt is Pilot B. Mineral A: no order of ours
    // there, so one is to place, by Pilot B. Mineral B: Pilot A's order has 5 of 100 left, under
    // the 10% top-up line, so Pilot A tops it up. Datacores: Pilot A bids 900 and someone else
    // 1,000, so Pilot A raises it.
    static async Task StandingBuyOrdersAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        var now = DateTimeOffset.UtcNow;
        await using var w = await newWorld(s =>
        {
            s.Db.WorklistMarketAlts.Add(new WorklistMarketAlt { LocationId = Map.Hub, LocationName = Map.NameOf(Map.Hub), CharacterId = Map.PilotB, CharacterName = "Pilot B" });
            foreach (var (typeId, name) in new[] { (Map.MinA, "Test Mineral A"), (Map.MinB, "Test Mineral B"), (Map.Datacore, "Test Datacore") })
                s.Db.StandingBuyOrders.Add(new StandingBuyOrder { TypeId = typeId, TypeName = name, LocationId = Map.Hub, LocationName = Map.NameOf(Map.Hub), CreatedAt = now });
            MarketOrder Bid(long id, int typeId, int remain, decimal price) => new()
            {
                OrderId = id, OwnerId = Map.PilotA, OwnerType = "character", TypeId = typeId, LocationId = Map.Hub, VolumeTotal = 100,
                VolumeRemain = remain, Price = price, IsBuyOrder = true, Duration = 90, Issued = now.AddDays(-1), Range = "station", RegionId = Map.Region,
            };
            s.Db.EsiMarketOrders.AddRange(Bid(7_100_001, Map.MinB, 5, 11m), Bid(7_100_002, Map.Datacore, 80, 900m));
            s.Db.MarketRawOrders.Add(new MarketRawOrder
            {
                ConfigId = 1, OrderId = 7_200_001, TypeId = Map.Datacore, IsBuyOrder = true, Price = 1_000, VolumeRemain = 50, VolumeTotal = 50,
                LocationId = Map.Hub, SystemId = Map.SysHub, Range = "station", Issued = now.AddDays(-2), Duration = 90, FetchedAt = now.AddMinutes(-5),
            });
        });
        var tasks = From(await BuildAsync(w), "standing_buy");
        WorklistItem? Of(int typeId) => tasks.FirstOrDefault(i => i.Key == $"standing_buy:{typeId}:{Map.Hub}");
        Check("standing buy: Mineral A has no order, Pilot B places one",
              Of(Map.MinA) is { Readiness: WorklistReadiness.Ready, CharacterId: Map.PilotB } a && a.Title == string.Format(WorklistText.TitlePlaceOrder, "Test Mineral A"), Dump(tasks));
        Check("standing buy: Mineral B at 5 of 100, Pilot A tops it up",
              Of(Map.MinB) is { CharacterId: Map.PilotA } b && b.Title == string.Format(WorklistText.TitleTopUpOrder, "Test Mineral B"), Dump(tasks));
        Check("standing buy: datacores outbid by 100, Pilot A raises the bid",
              Of(Map.Datacore) is { CharacterId: Map.PilotA } d && d.Title == string.Format(WorklistText.TitleRaiseBid, "Test Datacore")
              && d.Priority == WorklistPriority.Outbid, Dump(tasks));
        Check("standing buy: three tasks", tasks.Count == 3, Dump(tasks));
        Check("standing buy: dated by the market data", tasks.All(i => i.DataAsOf is not null));

        var rows = await w.Get<StandingBuyOrderService>().BuildGridRowsAsync();
        var minB = rows.FirstOrDefault(r => r.TypeId == Map.MinB);
        Check("standing buy rows: 5 of 100 is 5% and low", minB is { MatchStatus: "matched", VolumeRemain: 5, VolumeTotal: 100, IsLow: true } && Math.Abs(minB.RemainingPercentValue - 5) < 1e-9,
              $"{minB?.MatchStatus} {minB?.VolumeRemain}/{minB?.VolumeTotal} {minB?.RemainingPercentValue}");
        var core = rows.FirstOrDefault(r => r.TypeId == Map.Datacore);
        Check("standing buy rows: outbid by 100", core is { IsOutbid: true, OutbidBy: 100m, CompetingBestBid: 1_000m, IsLocationTracked: true }, $"{core?.IsOutbid} {core?.OutbidBy}");

        // Switched off, the source raises nothing.
        await w.Get<WorklistSettings>().SetSourceEnabledAsync("standing_buy", false);
        Check("standing buy: a source switched off raises nothing", From(await BuildAsync(w), "standing_buy").Count == 0);
    }

    // ═════ Bottlenecks, and ticking hauls off ══════════════════════════════════════
    //
    // The short job of Worklist.cs: 20 components at the yard want 175 Mineral A (100 there, 75 to
    // buy) and 88 Mineral B (all of it at the hub). The Bottlenecks tab reads that run: Mineral A
    // is a shortage to buy, Mineral B a haul holding the job up, one manufacturing slot.
    static async Task BottlenecksAndHaulMarksAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s =>
        {
            s.Pref(WorklistSettings.IndustryBuyLocationKey, Inv(Map.Hub));
            s.Pref(WorklistSettings.IndustryBuyLocationNameKey, Map.NameOf(Map.Hub));
            s.Db.WorklistMarketAlts.Add(new WorklistMarketAlt { LocationId = Map.Hub, LocationName = Map.NameOf(Map.Hub), CharacterId = Map.PilotB, CharacterName = "Pilot B" });
            s.Rule("Build", false, (Map.Part, 20));
            s.Print(Map.Yard, Map.PartPrint, original: true);
            s.Asset(Map.Yard, Map.MinA, 100);
            s.Asset(Map.Hub, Map.MinB, 1_000);
            // A fortnight of history: ten delivered component jobs of ten runs.
            for (var d = 1; d <= 10; d++)
                s.Db.EsiIndustryJobs.Add(new IndustryJob
                {
                    JobId = Seed.NextId(), OwnerId = Map.PilotA, OwnerType = "character", InstallerId = Map.PilotA, FacilityId = Map.Yard,
                    StationId = Map.Yard, ActivityId = 1, BlueprintTypeId = Map.PartPrint, BlueprintLocationId = Map.Yard, OutputLocationId = Map.Yard,
                    Runs = 10, ProductTypeId = Map.Part, Status = "delivered",
                    StartDate = DateTimeOffset.UtcNow.AddDays(-d - 0.5), EndDate = DateTimeOffset.UtcNow.AddDays(-d),
                });
        });
        var run   = await BuildAsync(w);
        var items = run.AllItems.ToList();

        var slots = await w.Get<BottleneckService>().SlotPressureAsync(items);
        var mfg   = slots.FirstOrDefault(s => s.Pool == IndustryPool.Manufacturing);
        Check("bottlenecks: one manufacturing slot (no skills), none in use", mfg is { Capacity: 1, InUse: 0 },
              string.Join(" | ", slots.Select(s => $"{s.Pool} {s.Capacity}/{s.InUse} w{s.Waiting} b{s.Blocked} done{s.JobsDone}")));
        Check("bottlenecks: the history is read", mfg?.JobsDone == 10, $"{mfg?.JobsDone}");

        var prints = await w.Get<BottleneckService>().BlueprintBandwidthAsync(items);
        Check("bottlenecks: the print bandwidth reads", prints.All(p => p.Prints >= 0 && p.ProductName.Length > 0),
              string.Join(" | ", prints.Select(p => $"{p.ProductName} {p.Prints} busy{p.Busy} want{p.WantedNow} blocked{p.BlockedNow}")));

        var shorts = await w.Get<ItemContentionService>().ShortagesAsync(items);
        var minA   = shorts.FirstOrDefault(s => s.TypeId == Map.MinA);
        Check("bottlenecks: Mineral A is short and must be bought", minA is { MustBuy: true, BlockedTasks: > 0 },
              string.Join(" | ", shorts.Select(s => $"{s.Name} buy{s.MustBuy} blocked{s.BlockedTasks} short{s.TotalShort}")));
        Check("bottlenecks: Mineral B is not a shortage (it is owned, at the hub)", shorts.All(s => s.TypeId != Map.MinB));

        var hauls = await w.Get<HaulPressureService>().PressuresAsync(items);
        var toYard = hauls.FirstOrDefault(h => h.StationId == Map.Yard);
        Check("bottlenecks: the component job at the yard waits on one haul (Mineral B), from one place", toYard is { TypeId: Map.Part, ItemTypes: 1, HaulTasks: 1, Sources: 1, Verdict: "Haul raised" },
              string.Join(" | ", hauls.Select(h => $"{h.StationName} stalled{h.StalledTasks} types{h.ItemTypes} haul{h.HaulTasks}")));

        var said = new BottleneckSummaryService().Summarise(items, slots, prints, shorts, hauls);
        Check("bottlenecks: the summary says something, each with a headline", said.Count > 0 && said.All(o => o.Headline.Length > 0),
              string.Join(" | ", said.Select(o => $"{o.Kind}: {o.Headline}")));
        Check("bottlenecks: an empty run says nothing", new BottleneckSummaryService().Summarise([], [], [], [], []).Count == 0);

        // ── Ticking a haul off ──
        // Flown: 88 Mineral B dropped at the yard from the hub, its pick-up never ticked: picked up
        // and delivered at once, out of Pilot A's hangar at the hub.
        var service = w.Get<WorklistService>();
        WorklistStopLine Line(int typeId, long qty, long other) => new(typeId, "", qty, 0.01, other, "");
        await service.MarkHauledAsync(Map.PilotB, new WorklistHaulStop(Map.Yard, "", false, [Line(Map.MinB, 88, Map.Hub)], []));
        var marks = await w.ReadAsync(db => db.HaulMarks.AsNoTracking().ToListAsync());
        Check("hauled: one mark of 88, delivered, from Pilot A's hangar",
              marks is [{ FromId: Map.Hub, ToId: Map.Yard, TypeId: Map.MinB, Units: 88, OwnerId: Map.PilotA, PilotId: Map.PilotB, DeliveredAt: not null }],
              string.Join(" | ", marks.Select(m => $"{m.FromId}->{m.ToId} {m.TypeId}x{m.Units} own{m.OwnerId} pilot{m.PilotId} del{m.DeliveredAt}")));

        // A pick-up ticked at the hub: aboard, not yet delivered.
        await service.MarkHauledAsync(Map.PilotB, new WorklistHaulStop(Map.Hub, "", false, [], [Line(Map.MinB, 50, Map.Yard)]));
        marks = await w.ReadAsync(db => db.HaulMarks.AsNoTracking().ToListAsync());
        Check("hauled: a pick-up is aboard, not delivered", marks.Any(m => m is { FromId: Map.Hub, ToId: Map.Yard, Units: 50, DeliveredAt: null }),
              string.Join(" | ", marks.Select(m => $"{m.FromId}->{m.ToId} {m.TypeId}x{m.Units} del{m.DeliveredAt}")));

        // And handed to a courier instead: the trip's cargo kept with the contract to come.
        await service.MarkContractedAsync(new WorklistHaulStop(Map.Yard, "", false, [Line(Map.MinB, 88, Map.Hub)], []));
        await service.MarkContractedAsync(new WorklistHaulStop(Map.Yard, "", false, [Line(Map.MinB, 88, Map.Hub)], []), [(Map.MinB, 60), (Map.MinB, 5)]);
        var cargo = await w.ReadAsync(db => db.CourierCargo.AsNoTracking().OrderBy(c => c.Id).ToListAsync());
        Check("contracted: the manifest as planned, then as confirmed",
              cargo is [{ FromId: Map.Hub, ToId: Map.Yard, TypeId: Map.MinB, Quantity: 88, OwnerId: Map.PilotA }, { Quantity: 65 }],
              string.Join(" | ", cargo.Select(c => $"{c.FromId}->{c.ToId} {c.TypeId}x{c.Quantity} own{c.OwnerId}")));
        await service.MarkContractedAsync(new WorklistHaulStop(0, "", false, [Line(Map.MinB, 88, Map.Hub)], []));
        Check("contracted: a trip with nowhere to go records nothing", await w.ReadAsync(db => db.CourierCargo.CountAsync()) == 2);
    }
}
