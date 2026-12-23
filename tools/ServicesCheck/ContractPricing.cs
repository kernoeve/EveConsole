using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// Contract prices (ContractsService.RecomputePricingAsync) from made-up contracts: an item's
/// cheapest ask now and the average of each day's cheapest over the period, from sell contracts
/// of that one item only; a blueprint copy's price per run by its ME, kept from older contracts
/// when nothing is up now; and what is left out: other kinds of contract, mixed or wanted items,
/// contracts whose items were never read, one contract seen under two owners counted once.
/// </summary>
internal static class ContractPricingChecks
{
    private const int Item = 8_100_001, OldItem = 8_100_002, Mixed = 8_100_003, Print = 8_100_010;

    public static async Task RunAsync(World world)
    {
        await world.ClearAsync("EsiContractItems", "EsiContracts", "ContractPrices", "ContractBpcPrices");
        var service = world.Get<ContractsService>();
        var today = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
        DateTimeOffset Day(int k) => today.AddDays(k).AddHours(12);

        await world.WithAsync(db =>
        {
            var record = 0L;
            void Contract(int id, decimal price, DateTimeOffset issued, DateTimeOffset? expired, DateTimeOffset? completed, string status,
                          (int Type, long Qty, bool Included, int? Runs, int? Me)[] items, string type = "item_exchange", bool pulled = true, long owner = 1)
            {
                db.EsiContracts.Add(new ContractRecord
                {
                    ContractId = id, OwnerId = owner, OwnerType = "public", Type = type, Status = status, Availability = "public",
                    DateIssued = issued, DateExpired = expired, DateCompleted = completed, Price = price, ItemsPulled = pulled,
                });
                if (owner != 1) return;
                foreach (var (t, q, inc, runs, me) in items)
                    db.EsiContractItems.Add(new ContractItem
                    {
                        ContractId = id, RecordId = ++record, TypeId = t, Quantity = q, IsIncluded = inc,
                        IsBlueprintCopy = runs is not null ? true : null, Runs = runs, MaterialEfficiency = me,
                    });
            }
            // The item: two up now at 100 and 90 a unit, one sold earlier at 50 a unit.
            Contract(1, 1000, Day(-2), Day(5), null, "outstanding", [(Item, 10, true, null, null)]);
            Contract(2, 900, Day(-2), Day(5), null, "outstanding", [(Item, 10, true, null, null)]);
            Contract(2, 900, Day(-2), Day(5), null, "outstanding", [], owner: 2);
            Contract(3, 500, Day(-10), null, Day(-8), "finished", [(Item, 4, true, null, null), (Item, 6, true, null, null)]);
            // Left out: two items, something wanted back, a courier, items never read.
            Contract(4, 10, Day(-1), Day(5), null, "outstanding", [(Item, 10, true, null, null), (Mixed, 1, true, null, null)]);
            Contract(5, 10, Day(-1), Day(5), null, "outstanding", [(Item, 10, true, null, null), (Mixed, 1, false, null, null)]);
            Contract(6, 10, Day(-1), Day(5), null, "outstanding", [(Item, 10, true, null, null)], type: "courier");
            Contract(7, 10, Day(-1), Day(5), null, "outstanding", [(Item, 10, true, null, null)], pulled: false);
            // Expired unsold at 70 a unit: in the average for its two days, not up now.
            Contract(8, 700, Day(-5), Day(-4), null, "outstanding", [(Item, 10, true, null, null)]);
            // Another item, sold only long ago: no price, as the market covers it.
            Contract(9, 100, Day(-60), null, Day(-50), "finished", [(OldItem, 1, true, null, null)]);
            // Copies: ME 10 up now at 100,000 a run; ME 5 sold long ago at 50,000 a run; mixed MEs not priced.
            Contract(10, 1_000_000, Day(-1), Day(5), null, "outstanding", [(Print, 1, true, 10, 10)]);
            Contract(11, 500_000, Day(-60), null, Day(-50), "finished", [(Print, 2, true, 5, 5)]);
            Contract(12, 300_000, Day(-1), Day(5), null, "outstanding", [(Print, 1, true, 3, 0), (Print, 1, true, 3, 4)]);
        });

        var after = 0;
        Task After(CancellationToken _) { after++; return Task.CompletedTask; }
        static Task Throws(CancellationToken _) => throw new InvalidOperationException("made-up failure after pricing");
        service.AfterPricing += After;
        service.AfterPricing += Throws;
        try { await service.RecomputePricingAsync(CancellationToken.None); }
        finally { service.AfterPricing -= After; service.AfterPricing -= Throws; }
        Equal("what runs after pricing ran, a failure there kept in", 1, after);

        // In turn: one that fails or takes its time does not cost the next, which waits for it. None once stopping.
        var told = new List<string>();
        using var stop = new CancellationTokenSource();
        async Task Slow(CancellationToken _) { await Task.Delay(100); told.Add("slow done"); }
        Task Last(CancellationToken _) { told.Add("last"); stop.Cancel(); return Task.CompletedTask; }
        Task Never(CancellationToken _) { told.Add("after stopping"); return Task.CompletedTask; }
        service.AfterPricing += Throws; service.AfterPricing += Slow; service.AfterPricing += Last; service.AfterPricing += Never;
        try { await service.RecomputePricingAsync(stop.Token); }
        finally { service.AfterPricing -= Throws; service.AfterPricing -= Slow; service.AfterPricing -= Last; service.AfterPricing -= Never; }
        Equal("what runs after pricing goes in turn, and stops when stopping", "slow done, last", string.Join(", ", told));

        var prices = await world.ReadAsync(db => db.ContractPrices.AsNoTracking().ToListAsync());
        var bpcs = await world.ReadAsync(db => db.ContractBpcPrices.AsNoTracking().OrderBy(b => b.Me).ToListAsync());
        Check("items: only the one with a price now or in the period", prices.Select(p => p.TypeId).SequenceEqual([Item]), string.Join(", ", prices.Select(p => p.TypeId)));
        var item = prices.FirstOrDefault(p => p.TypeId == Item);
        // Three days at 50, two at 70 and three at 90: 70.
        Check("items: the cheapest up now, the average of each day's cheapest, the contracts in the period",
            item is { BestPrice: 90m, ActiveCount: 2, Avg30Best: 70m, SampleDays: 8, ContractCount30: 4 },
            $"best {item?.BestPrice}, active {item?.ActiveCount}, average {item?.Avg30Best} over {item?.SampleDays} day(s), {item?.ContractCount30} contract(s)");

        Check("copies: one row per ME priced alone", bpcs.Select(b => (b.TypeId, b.Me)).SequenceEqual([(Print, 5), (Print, 10)]), string.Join(", ", bpcs.Select(b => b.Me)));
        var now = bpcs.FirstOrDefault(b => b.Me == 10);
        Check("copies: priced per run", now is { BestPerRun: 100_000m, Avg30PerRun: 100_000m, LastPerRun: 100_000m, ActiveCount: 1, ContractCount30: 1 },
            $"best {now?.BestPerRun}, average {now?.Avg30PerRun}, last {now?.LastPerRun}");
        var old = bpcs.FirstOrDefault(b => b.Me == 5);
        Check("copies: one only seen long ago kept, from its last contract", old is { BestPerRun: null, Avg30PerRun: null, LastPerRun: 50_000m, ActiveCount: 0, ContractCount30: 0 }
            && old.LastSeenAt == Day(-50), $"best {old?.BestPerRun}, last {old?.LastPerRun} at {old?.LastSeenAt}");
        Has("status: what was priced", service.StatusText, "priced 1 types, 2 BPCs (1 from older contracts)");

        // Run again: the tables replaced, not added to.
        await service.RecomputePricingAsync(CancellationToken.None);
        Check("again: replaced, not added to", await world.ReadAsync(db => Task.FromResult(db.ContractPrices.Count() == 1 && db.ContractBpcPrices.Count() == 2)));
        await world.ClearAsync("EsiContractItems", "EsiContracts", "ContractPrices", "ContractBpcPrices");
    }
}
