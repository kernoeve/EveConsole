using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;
using static Checks;

/// <summary>
/// The Worklist's industry planning, through the service that builds the list: the jobs to start
/// and who starts them, what has to be bought for them, what has to be invented, what is done and
/// waiting, and what a customer order adds — each figure worked from the recipes in World.cs.
/// </summary>
static class WorklistChecks
{
    // What a run came to, for a failure's detail.
    static string Dump(IEnumerable<WorklistItem> items) => string.Join(" | ", items.Select(i =>
        $"{i.Key} {i.Readiness} q{i.Quantity} r{i.Runs} '{i.BlockedBy}'"
        + (i.Lines.Count > 0 ? " lines=" + string.Join(",", i.Lines.Select(l => $"{l.TypeId}x{l.Quantity}")) : "")
        + (i.Shortages.Count > 0 ? " short=" + string.Join(",", i.Shortages.Select(l => $"{l.TypeId}x{l.Short}/{l.Wanted}")) : "")));

    static List<WorklistItem> From(WorklistRun run, string source) =>
        run.Sections.Where(s => s.SourceId == source).SelectMany(s => s.Items).ToList();

    static WorklistItem? Row(WorklistRun run, string key) => run.AllItems.FirstOrDefault(i => i.Key == key);
    static WorklistShortage? ShortOf(WorklistItem? row, int typeId) => row?.Shortages.FirstOrDefault(s => s.TypeId == typeId);
    static WorklistBillLine? BillOf(WorklistItem? row, int typeId) => row?.Bill.FirstOrDefault(b => b.TypeId == typeId);

    /// <summary>The buy location (the hub) and a market alt there, as the Industry and Market tabs set them.</summary>
    static void Market(Seed s)
    {
        s.Pref(WorklistSettings.IndustryBuyLocationKey, Map.Hub.ToString(CultureInfo.InvariantCulture));
        s.Pref(WorklistSettings.IndustryBuyLocationNameKey, Map.NameOf(Map.Hub));
        s.Db.WorklistMarketAlts.Add(new WorklistMarketAlt { LocationId = Map.Hub, LocationName = Map.NameOf(Map.Hub), CharacterId = Map.PilotB, CharacterName = "Pilot B" });
    }

    static void History(Seed s, int print, int product, int runs, int daysAgo) => s.Db.EsiIndustryJobs.Add(new IndustryJob
    {
        JobId = Seed.NextId(), OwnerId = Map.PilotA, OwnerType = "character", InstallerId = Map.PilotA, FacilityId = Map.Yard, StationId = Map.Yard,
        ActivityId = 1, BlueprintTypeId = print, BlueprintLocationId = Map.Yard, OutputLocationId = Map.Yard, Runs = runs, ProductTypeId = product,
        Status = "delivered", StartDate = DateTimeOffset.UtcNow.AddDays(-daysAgo), EndDate = DateTimeOffset.UtcNow.AddDays(1 - daysAgo),
    });

    static async Task<WorklistRun> BuildAsync(World w)
    {
        var run = await w.Get<WorklistService>().BuildAsync();
        foreach (var s in run.Sections.Where(s => s.Error is not null))
            Fail($"worklist section {s.SourceId} failed", s.Error!);
        return run;
    }

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        // ═════ One job, short of materials ═════════════════════════════════════════
        //
        // Keep 20 components. The original is at the yard; 100 Mineral A there and 1,000 Mineral
        // B at the hub. A 20-run job wants 175 and 88 (see the calculator check): 75 Mineral A to
        // buy, all 88 Mineral B to haul from the hub.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Rule("Build", false, (Map.Part, 20));
                s.Print(Map.Yard, Map.PartPrint, original: true);
                s.Asset(Map.Yard, Map.MinA, 100);
                s.Asset(Map.Hub, Map.MinB, 1_000);
            });
            var run = await BuildAsync(w);
            var job = Row(run, "industry_job:910050:1");
            Check("short job: one job row", From(run, "industry_jobs").Count == 1 && job is not null, Dump(run.AllItems));
            Check("short job: blocked on materials, all 20 runs", job is { Readiness: WorklistReadiness.Blocked, Stop: WorklistStop.Materials, Runs: 20, Quantity: 20,
                                                                         Pool: IndustryPool.Manufacturing, BlueprintMe: 10, LocationId: Map.Yard, TypeId: Map.Part },
                  Dump(From(run, "industry_jobs")));
            Check("short job: 75 of 175 Mineral A to buy", ShortOf(job, Map.MinA) is { Short: 75, Wanted: 175, MustBuy: true });
            Check("short job: 88 Mineral B to haul", ShortOf(job, Map.MinB) is { Short: 88, Wanted: 88, MustBuy: false });
            Check("short job: the bill, wanted and here", BillOf(job, Map.MinA) is { Wanted: 175, Here: 100 } && BillOf(job, Map.MinB) is { Wanted: 88, Here: 0 });
            Check("short job: says what to buy and what to move",
                  job?.BlockedBy == string.Format(WorklistText.BlockedNotOwnedElsewhere, "Test Mineral A", "Test Mineral B"), job?.BlockedBy ?? "");

            var buy = Row(run, "industry_buy:910001");
            Check("short job: buy 75 Mineral A", buy is { Kind: WorklistKind.Buy, Quantity: 75, GrossDemand: 175, SupplyCredited: 100, LocationId: Map.Hub },
                  Dump(From(run, "material_purchases")));
            Check("short job: bought by the hub's market alt", buy is { CharacterName: "Pilot B", CharacterId: Map.PilotB, Readiness: WorklistReadiness.Ready }, $"{buy?.CharacterName} {buy?.Readiness}");
            Check("short job: nothing else to buy", From(run, "material_purchases").Count == 1, Dump(From(run, "material_purchases")));

            var haul = Row(run, $"haul:{Map.Hub}:{Map.Yard}");
            Check("short job: haul 88 Mineral B from the hub", haul?.Lines.SingleOrDefault() is { TypeId: Map.MinB, Quantity: 88 }, Dump(From(run, "logistics")));
            Check("short job: the haul restarts the job", haul?.WaitingJobs.Any(j => j.TypeId == Map.Part) == true);

            // Every row is stamped first seen, once, and keeps it.
            Check("state: first seen stamped", run.AllItems.All(i => i.FirstSeenAt is not null));
            var stamped = job?.FirstSeenAt;
            await w.Get<WorklistService>().SnoozeAsync("industry_job:910050:1", DateTimeOffset.UtcNow.AddDays(1));
            await w.Get<WorklistService>().SnoozeAsync("made-up:key", null);
            var again = await BuildAsync(w);
            Check("state: the same first-seen on the next build", Row(again, "industry_job:910050:1")?.FirstSeenAt == stamped);
            Check("state: snoozed", Row(again, "industry_job:910050:1")?.SnoozedUntil > DateTimeOffset.UtcNow);
            Check("state: a snooze for a key not listed yet makes its row", await w.ReadAsync(db => db.WorklistItemStates.AnyAsync(s => s.Key == "made-up:key")));
        }

        // ═════ Slots ═══════════════════════════════════════════════════════════════
        //
        // Two items, both with materials on hand and a print at the yard; Pilot A has one
        // manufacturing slot. One job starts, the other waits for a slot.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Rule("Build", false, (Map.Part, 20), (Map.ModI, 10));
                s.Print(Map.Yard, Map.PartPrint, original: true);
                s.Print(Map.Yard, Map.ModIPrint, original: true);
                s.Asset(Map.Yard, Map.MinA, 400);
                s.Asset(Map.Yard, Map.MinB, 100);
            });
            var run  = await BuildAsync(w);
            var jobs = From(run, "industry_jobs");
            Check("one slot: one ready, one waiting", jobs.Count(j => j.Readiness == WorklistReadiness.Ready) == 1
                                                     && jobs.Count(j => j.Readiness == WorklistReadiness.Waiting) == 1, Dump(jobs));
            var ready   = jobs.FirstOrDefault(j => j.Readiness == WorklistReadiness.Ready);
            var waiting = jobs.FirstOrDefault(j => j.Readiness == WorklistReadiness.Waiting);
            Check("one slot: the ready job is Pilot A's", ready is { CharacterName: "Pilot A", CharacterId: Map.PilotA, Stop: WorklistStop.None });
            Check("one slot: the other waits for a slot", waiting is { Stop: WorklistStop.NoSlot } && waiting.BlockedBy == WorklistText.WaitingAllSlotsBusy, waiting?.BlockedBy ?? "");
            Check("one slot: nothing to buy, nothing to haul", From(run, "material_purchases").Count == 0 && From(run, "logistics").Count == 0,
                  Dump(From(run, "material_purchases").Concat(From(run, "logistics"))));
            // Pilot A has no skills: 600 s × TE20 0.80 × 0.85 Raitaru × 0.80 rig = 326.4 s a run,
            // 6,528 s for twenty.
            Check("one slot: the duration at no skills", ready?.Key != "industry_job:910050:1"
                  || ready.Detail.Contains(IndustryJobSplit.Duration(6_528), StringComparison.Ordinal), ready?.Detail ?? "");

            // Mass Production I: a second slot, and both start.
            await w.AddAsync(s => s.Skill(Map.PilotA, 3387, 1));
            var two = From(await BuildAsync(w), "industry_jobs");
            Check("two slots: both ready", two.Count == 2 && two.All(j => j.Readiness == WorklistReadiness.Ready), Dump(two));

            // A running job in that second slot takes it again.
            await w.AddAsync(s => s.Job(Map.Yard, Map.FrigPrint, Map.Frig, 1));
            var busy = From(await BuildAsync(w), "industry_jobs");
            Check("running job holds a slot", busy.Count(j => j.Readiness == WorklistReadiness.Ready) == 1, Dump(busy));
        }

        // ═════ A chain: a frigate and its components ═══════════════════════════════
        //
        // Keep two frigates, a final product. Nothing on hand: the frigate wants 6 components and
        // 179 Mineral C; the components' 6-run job wants 53 Mineral A and 27 Mineral B.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Rule("Build", true, (Map.Frig, 2));
                s.Print(Map.Yard, Map.FrigPrint, original: true);
                s.Print(Map.Yard, Map.PartPrint, original: true);
            });
            var run  = await BuildAsync(w);
            var frig = Row(run, "industry_job:910060:1");
            var part = Row(run, "industry_job:910050:1");
            Check("chain: a frigate job of 2 runs", frig is { Runs: 2, Readiness: WorklistReadiness.Blocked }, Dump(From(run, "industry_jobs")));
            Check("chain: short 6 components and 179 Mineral C", ShortOf(frig, Map.Part) is { Short: 6 } && ShortOf(frig, Map.MinC) is { Short: 179 });
            Check("chain: a component job of 6 runs", part is { Runs: 6 } && ShortOf(part, Map.MinA) is { Short: 53 } && ShortOf(part, Map.MinB) is { Short: 27 },
                  Dump(From(run, "industry_jobs")));
            Check("chain: the final product ranks above its part", frig?.Priority > part?.Priority, $"{frig?.Priority} {part?.Priority}");
            var buys = From(run, "material_purchases");
            Check("chain: buy 53, 27 and 179", buys.Count == 3
                  && Row(run, "industry_buy:910001")?.Quantity == 53 && Row(run, "industry_buy:910002")?.Quantity == 27 && Row(run, "industry_buy:910003")?.Quantity == 179,
                  Dump(buys));

            // An open buy order for 100 Mineral C covers that much of it.
            await w.AddAsync(s => s.Db.EsiMarketOrders.Add(new MarketOrder
            {
                OrderId = 7_000_001, OwnerId = Map.PilotB, OwnerType = "character", TypeId = Map.MinC, LocationId = Map.Hub,
                VolumeTotal = 100, VolumeRemain = 100, Price = 3m, IsBuyOrder = true, Duration = 90, Issued = DateTimeOffset.UtcNow, Range = "station",
            }));
            var withOrder = await BuildAsync(w);
            Check("chain: an open buy order is counted", Row(withOrder, "industry_buy:910003")?.Quantity == 79, Dump(From(withOrder, "material_purchases")));
        }

        // ═════ Nobody can build it; no print for it ══════════════════════════════════
        //
        // Keep one dreadnought. It needs a skill nobody has; its parts do not. No prints are
        // owned, so each part job is sized against an assumed print, and the hull's copy is to buy.
        //   Components ceil(50 × 0.891) = 45 runs: 393 Mineral A, 197 Mineral B.
        //   Polymer ceil(10 × 0.891) = 9, one reaction run: 100 of each.
        {
            await using var w = await newWorld(s => { Market(s); s.Rule("Build", true, (Map.Dread, 1)); });
            var run   = await BuildAsync(w);
            var dread = Row(run, "industry_job:910100:0");
            Check("no skill: the hull cannot be started by anyone", dread is { Readiness: WorklistReadiness.Blocked, Runs: 0, Quantity: 1 }
                  && dread.BlockedBy == WorklistText.BlockedNoSkilledCharacter, Dump(From(run, "industry_jobs")));
            var part = Row(run, "industry_job:910050:np1");
            Check("no print: 45 component runs sized against an assumed print", part is { Runs: 45 } && ShortOf(part, Map.MinA)?.Short == 393 && ShortOf(part, Map.MinB)?.Short == 197,
                  Dump(From(run, "industry_jobs")));
            var poly = Row(run, "industry_job:910090:np1");
            Check("no print: one polymer reaction, 200 made", poly is { Runs: 1, Quantity: 200, Pool: IndustryPool.Reaction }, Dump(From(run, "industry_jobs")));
            Check("no print: the hull's copy to buy", Row(run, "industry_print:910101") is { Quantity: 1, Print: PrintKind.Copy }, Dump(From(run, "material_purchases")));
            Check("no print: 493 Mineral A and 297 Mineral B to buy", Row(run, "industry_buy:910001")?.Quantity == 493 && Row(run, "industry_buy:910002")?.Quantity == 297,
                  Dump(From(run, "material_purchases")));
        }

        // ═════ Invention ═══════════════════════════════════════════════════════════
        //
        // Keep ten Module II. Nobody owns its print, so it is invented off Module I's original at
        // the yard: one copy of ten runs is one success; at the base 34% (Pilot A has no
        // science skills) that is ceil(1 / 0.34) = 3 attempts, 6 datacores, 2 of them on hand.
        // Pilot A's one science slot goes to the copy job; the invention waits for it.
        // Module II at ME3 (no print): 5 × 10 × 0.97 × 0.99 = 48.02 → 49 Mineral B, 10 Module I;
        // Module I at ME10: 20 × 10 × 0.891 = 178.2 → 179 Mineral A.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Rule("Build", false, (Map.ModII, 10));
                s.Print(Map.Yard, Map.ModIPrint, original: true);
                s.Asset(Map.Yard, Map.Datacore, 2);
            });
            var run  = await BuildAsync(w);
            var inv  = Row(run, "invention:910082:0");
            var copy = Row(run, "invention_copy:910082");
            Check("invention: 3 attempts, waiting for the slot", inv is { Quantity: 3, Readiness: WorklistReadiness.Waiting, Pool: IndustryPool.Science }
                  && inv.BlockedBy == WorklistText.WaitingScienceSlotsBusy, Dump(From(run, "invention")));
            Check("invention: a copy job of 3 runs, ready, Pilot A's", copy is { Readiness: WorklistReadiness.Ready, CharacterName: "Pilot A", TypeId: Map.ModIPrint },
                  Dump(From(run, "invention")));
            Check("invention: 4 datacores to buy", Row(run, "industry_buy:910004") is { Quantity: 4, GrossDemand: 6 }, Dump(From(run, "material_purchases")));
            Check("invention: Module II at ME3, 49 Mineral B", Row(run, "industry_job:910082:np1") is { Runs: 10 } m2 && ShortOf(m2, Map.MinB)?.Short == 49,
                  Dump(From(run, "industry_jobs")));
            Check("invention: Module I, 179 Mineral A", ShortOf(Row(run, "industry_job:910080:1"), Map.MinA)?.Short == 179);
        }

        // ═════ Invention cut to the datacores on hand ══════════════════════════════
        //
        // As above, but a 3-run copy of Module I is owned instead of the original, so no copy job
        // is needed, and 4 datacores are on hand: 2 attempts' worth of the 3. Pilot A's science
        // slot is free, so those 2 start now and the third is its own row, waiting on 2 more.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Rule("Build", false, (Map.ModII, 10));
                s.Print(Map.Yard, Map.ModIPrint, original: false, runs: 3);
                s.Asset(Map.Yard, Map.Datacore, 4);
                s.Asset(Map.Yard, Map.MinA, 1_000);   // so only the print stops Module I
            });
            var run  = await BuildAsync(w);
            var now  = Row(run, "invention:910082:1");
            var rest = Row(run, "invention:910082:1:short");
            Check("datacores: 2 attempts start now, Pilot A's", now is { Readiness: WorklistReadiness.Ready, Quantity: 2, CharacterName: "Pilot A" }
                  && now.Lines.SingleOrDefault() is { TypeId: Map.Datacore, Quantity: 4 }, Dump(From(run, "invention")));
            Check("datacores: the third waits on 2 more", rest is { Readiness: WorklistReadiness.Blocked, Quantity: 1 }
                  && rest.Lines.SingleOrDefault() is { TypeId: Map.Datacore, Quantity: 2 } && rest.BlockedBy.Contains("Test Datacore", StringComparison.Ordinal),
                  Dump(From(run, "invention")));
            Check("datacores: no copy job, a copy is owned", !From(run, "invention").Any(InventionGenerator.IsCopyJob));
            Check("datacores: 2 to buy", Row(run, "industry_buy:910004") is { Quantity: 2, GrossDemand: 6 }, Dump(From(run, "material_purchases")));

            // The 3 attempts take all 3 runs of that copy, so none of Module I is built from it:
            // its 10 runs wait for another print.
            var builds = From(run, "industry_jobs").Where(i => i.TypeId == Map.ModI).ToList();
            Check("one copy: not planned for builds too", builds.Count > 0 && builds.Sum(i => i.Runs) == 10 && builds.All(i => i.Readiness == WorklistReadiness.Blocked), Dump(builds));
            Check("one copy: the build says who has it", builds.All(i => i.PrintMissing && i.BlockedBy == WorklistText.BlockedCopiesForInvention), Dump(builds));
        }

        // ═════ A copy with runs to spare after invention ════════════════════════════
        //
        // The same with 8 runs on the copy, 3 of them for the attempts: 5 runs of Module I can be
        // built from it. Module I is wanted for itself here too, 4 of them, so 14 are to build and
        // the other 9 runs of its print are to buy.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Rule("Build", false, (Map.ModII, 10), (Map.ModI, 4));
                s.Print(Map.Yard, Map.ModIPrint, original: false, runs: 8);
                s.Asset(Map.Yard, Map.Datacore, 6);
                s.Asset(Map.Yard, Map.MinA, 1_000);
            });
            var run    = await BuildAsync(w);
            var builds = From(run, "industry_jobs").Where(i => i.TypeId == Map.ModI).ToList();
            Check("copy shared: 3 attempts", From(run, "invention").Sum(i => i.Quantity) == 3, Dump(From(run, "invention")));
            Check("copy shared: 5 runs built from what is left", Row(run, "industry_job:910080:1") is { Runs: 5 } && builds.Sum(i => i.Runs) == 14, Dump(builds));
            Check("copy shared: 9 runs of the print to buy", Row(run, "industry_print:910081") is { Quantity: 9 }, Dump(From(run, "material_purchases")));
        }

        // ═════ T1 copies wanted for themselves ═══════════════════════════════════════
        //
        // A Build level of 30 copy runs of the component print, and a customer order for 2
        // copies of it. The original is owned, so it is a copy job: 30 runs for the level plus
        // 2 copies at the print's full 1,000 runs for the order — 2,030 copy runs.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Rule("Build", false, (Map.PartPrint, 30));
                s.Print(Map.Yard, Map.PartPrint, original: true);
                s.Db.TrackedOrders.Add(new TrackedOrder { Id = 9, TypeId = Map.PartPrint, Units = 2, Buyer = "Buyer Nine", Status = "pending", CreatedAt = DateTimeOffset.UtcNow });
            });
            var run  = await BuildAsync(w);
            var copy = Row(run, "invention_copy:bp:910051");
            Check("copies: one copy job, ready, Pilot A's", copy is { Readiness: WorklistReadiness.Ready, CharacterName: "Pilot A", TypeId: Map.PartPrint, LocationId: Map.Yard },
                  Dump(run.AllItems));
            Check("copies: for the order and the level", copy is not null
                  && copy.Detail.Contains(string.Format(WorklistText.ReasonPendingOrders, 1, 2), StringComparison.Ordinal)
                  && copy.Detail.Contains(string.Format(WorklistText.CopyShortRuns, 2_030), StringComparison.Ordinal), copy?.Detail ?? "");
            Check("copies: nothing to buy", From(run, "material_purchases").Count == 0, Dump(From(run, "material_purchases")));
        }

        // ═════ What the pipeline keeps running out of ═══════════════════════════════
        //
        // The frigate chain again, with history: a 9-run component job 60 days ago and a 3-run
        // frigate job 20 days ago (both delivered), a 2-run component job Pilot B is running now,
        // and a buy order for 100 Mineral C. Rates are base recipe quantities over 90 days, and
        // over the last 30:
        //   Mineral A  (9 + 2) × 10 = 110 → 1.222/day; recent 20 → 0.667/day
        //   Mineral B  (9 + 2) × 5  = 55  → 0.611/day; recent 10 → 0.333/day
        //   Mineral C  3 × 100      = 300 → 3.333/day; recent 300 → 10/day
        //   Component  3 × 3 = 9 used → 0.1/day; 9 + 2 = 11 made → 0.122/day; recent 0.3/day
        // The running job covers 2 of the 6 components, so the component job is 4 runs:
        // 40 × 0.87318 = 34.9 → 35 Mineral A and 17.5 → 18 Mineral B.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Rule("Build", true, (Map.Frig, 2));
                s.Print(Map.Yard, Map.FrigPrint, original: true);
                s.Print(Map.Yard, Map.PartPrint, original: true);
                s.Job(Map.Yard, Map.PartPrint, Map.Part, 2, installer: Map.PilotB);
                History(s, Map.PartPrint, Map.Part, 9, 60);
                History(s, Map.FrigPrint, Map.Frig, 3, 20);
                s.Db.EsiMarketOrders.Add(new MarketOrder
                {
                    OrderId = 7_000_002, OwnerId = Map.PilotB, OwnerType = "character", TypeId = Map.MinC, LocationId = Map.Hub,
                    VolumeTotal = 100, VolumeRemain = 100, Price = 3m, IsBuyOrder = true, Duration = 90, Issued = DateTimeOffset.UtcNow, Range = "station",
                });
            });
            var run = await BuildAsync(w);
            Check("contention: the running job shrinks the component job to 4", Row(run, "industry_job:910050:1") is { Runs: 4 } part
                  && ShortOf(part, Map.MinA)?.Short == 35 && ShortOf(part, Map.MinB)?.Short == 18, Dump(From(run, "industry_jobs")));

            var list = await w.Get<ItemContentionService>().ShortagesAsync(run.AllItems.ToList());
            ItemShortage? Of(int typeId) => list.FirstOrDefault(x => x.TypeId == typeId);
            static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;
            Check("contention: four materials", list.Count == 4, string.Join(", ", list.Select(x => x.Name)));
            Check("contention: the minerals that stop two tasks come first", list.Take(2).Select(x => x.TypeId).Order().SequenceEqual([Map.MinA, Map.MinB]),
                  string.Join(", ", list.Select(x => x.Name)));
            Check("contention: Mineral A's rates", Of(Map.MinA) is { BlockedTasks: 1, StalledTasks: 2, Buildable: false, TotalShort: 35, MadePerDay: 0 } a
                  && Near(a.UsedPerDay, 110.0 / 90) && Near(a.RecentUsedPerDay, 20.0 / 30), $"{Of(Map.MinA)}");
            Check("contention: Mineral B's rates", Of(Map.MinB) is { TotalShort: 18 } b && Near(b.UsedPerDay, 55.0 / 90) && Near(b.RecentUsedPerDay, 10.0 / 30));
            Check("contention: Mineral C, 100 on order", Of(Map.MinC) is { OnOrder: 100, TotalShort: 179, StalledTasks: 1, Ordered: false } c
                  && Near(c.UsedPerDay, 300.0 / 90) && Near(c.RecentUsedPerDay, 10) && c.IsWave, $"{Of(Map.MinC)}");
            Check("contention: the component is made here, one job running", Of(Map.Part) is { Buildable: true, MakingRunning: 1, MakingBlocked: 1, MakingReady: 0, TotalShort: 6 } p
                  && Near(p.UsedPerDay, 9.0 / 90) && Near(p.MadePerDay, 11.0 / 90) && Near(p.RecentUsedPerDay, 9.0 / 30), $"{Of(Map.Part)}");
            Check("contention: the tasks behind Mineral A, one hop apart", Of(Map.MinA)?.Tasks?.Select(t => (t.Hop, t.Title)).SequenceEqual(
                      [(0, "Test Component — 4 run(s)"), (1, "Test Frigate — 2 run(s)")]) == true,
                  string.Join("; ", Of(Map.MinA)?.Tasks?.Select(t => $"{t.Hop} {t.Title}") ?? []));
            Check("contention: the component's makers, running and planned", Of(Map.Part)?.Tasks?.Count(t => t.Role == "Making") == 2
                  && Of(Map.Part)!.Tasks!.Any(t => t is { State: "Running", Title: var title } && title == string.Format(WorklistText.RunsInstalled, 2)));

            // Nothing short: nothing to say.
            Check("contention: an empty list", (await w.Get<ItemContentionService>().ShortagesAsync([])).Count == 0);
        }

        // ═════ Customer orders ═════════════════════════════════════════════════════
        //
        // An order for one frigate and one for 500 Mineral C. The frigate is order work, ranked
        // above any stock-keeping: 3 components (27 Mineral A, 14 Mineral B) and 90 Mineral C.
        // Mineral C is wanted twice over — 500 for the order, 90 for the frigate — and the two
        // purchases are merged into one of 590.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Db.TrackedOrders.Add(new TrackedOrder { Id = 1, TypeId = Map.Frig, Units = 1, Buyer = "Buyer One", Status = "pending", CreatedAt = DateTimeOffset.UtcNow });
                s.Db.TrackedOrders.Add(new TrackedOrder { Id = 2, TypeId = Map.MinC, Units = 500, Buyer = "Buyer Two", Status = "pending", CreatedAt = DateTimeOffset.UtcNow });
                s.Print(Map.Yard, Map.FrigPrint, original: true);
            });
            var run  = await BuildAsync(w);
            var frig = Row(run, "industry_job:910060:1");
            Check("orders: a frigate job for the order", frig is { Runs: 1 } && frig.Priority >= WorklistPriority.OrderDriven, $"{frig?.Priority}");
            Check("orders: its components, 3 runs", Row(run, "industry_job:910050:np1") is { Runs: 3 });
            var merged = Row(run, $"merged:buy:{Map.Hub}:{Map.MinC}");
            Check("orders: one purchase of 590 Mineral C", merged is { Quantity: 590 } && From(run, "material_purchases").Count(i => i.TypeId == Map.MinC) == 1,
                  Dump(From(run, "material_purchases")));
            Check("orders: and 27 + 14 for the components", Row(run, "industry_buy:910001")?.Quantity == 27 && Row(run, "industry_buy:910002")?.Quantity == 14);

            // Orders switched off in the settings: none of it.
            await w.AddAsync(s => s.Pref(WorklistSettings.CustomerOrdersKey, "0"));
            var off = await BuildAsync(w);
            Check("orders off: no jobs or purchases for them", From(off, "industry_jobs").Count == 0 && From(off, "material_purchases").Count == 0,
                  Dump(off.AllItems));
        }

        // ═════ Running and finished jobs ════════════════════════════════════════════
        //
        // Keep 20 components; 5 are being built and a 3-run job is finished and waiting to be
        // delivered. 12 to go: 105 Mineral A, 53 Mineral B, and a copy of 12 runs to buy.
        {
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Rule("Build", false, (Map.Part, 20));
                s.Job(Map.Yard, Map.PartPrint, Map.Part, 5);
                s.Job(Map.Yard, Map.PartPrint, Map.Part, 3, status: "ready", end: DateTimeOffset.UtcNow.AddHours(-1));
            });
            var run = await BuildAsync(w);
            Check("in build: 12 runs left", Row(run, "industry_job:910050:np1") is { Runs: 12 }, Dump(From(run, "industry_jobs")));
            Check("in build: 105 and 53 to buy", Row(run, "industry_buy:910001")?.Quantity == 105 && Row(run, "industry_buy:910002")?.Quantity == 53,
                  Dump(From(run, "material_purchases")));
            Check("in build: a 12-run copy to buy", Row(run, "industry_print:910051") is { Quantity: 12 });
            var done = From(run, "completed_jobs").SingleOrDefault();
            Check("finished: one delivery for Pilot A", done is { CharacterName: "Pilot A", LocationId: Map.Yard } && done.Lines.SingleOrDefault() is { TypeId: Map.Part, Quantity: 3 },
                  Dump(From(run, "completed_jobs")));
        }

        // ═════ Nothing to plan with ═════════════════════════════════════════════════
        {
            // No park: the jobs section says so, once; nothing else plans.
            await using var w = await newWorld(s =>
            {
                Market(s);
                s.Db.IndyParks.Single().IsDefault = false;
                s.Rule("Build", false, (Map.Part, 20));
            });
            var run = await BuildAsync(w);
            var row = From(run, "industry_jobs").SingleOrDefault();
            Check("no park: one row saying so", row?.BlockedBy == WorklistText.IndustrySetupNoPark, Dump(run.AllItems));
            Check("no park: no purchases", From(run, "material_purchases").Count == 0);

            // No one set up for industry.
            await w.AddAsync(s =>
            {
                s.Db.IndyParks.Single().IsDefault = true;
                s.Db.WorklistIndyChars.RemoveRange(s.Db.WorklistIndyChars);
            });
            var none = await BuildAsync(w);
            Check("no characters: one row saying so", From(none, "industry_jobs").SingleOrDefault()?.BlockedBy == WorklistText.IndustrySetupNoCharacters,
                  Dump(none.AllItems));
        }
    }
}
