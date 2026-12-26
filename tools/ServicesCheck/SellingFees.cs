using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// Profit after what selling took, from the wallet up: a market sale's tax and broker fee, a contract's own fees, the
/// cost by what was paid with market value where nothing says, and an Industry Opportunities row at the wallet's rates
/// and at typed ones, its build cost the same throughout.
/// </summary>
internal static class SellingFeesChecks
{
    private const long Pilot = 90_000_801, Buyer = 90_000_802, Station = 60_000_801;
    private const int  Module = 700_801, Loot = 700_802, Group = 700_810, Region = 10_000_801, Config = 801, Contract = 800_001;
    private static readonly DateTimeOffset Sold = new(2026, 9, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Tables =
        ["EsiWalletTransactions", "EsiWalletJournal", "EsiMarketOrders", "EsiContracts", "EsiContractItems", "TypePriceSnapshots",
         "BuildCosts", "MarketPricingConfigs", "MarketRawOrders", "MarketItemPrices", "MarketTypeHistories"];

    public static async Task RunAsync(World world)
    {
        await world.ClearAsync(Tables);
        await SeedAsync(world);

        var sales = (await world.Get<SalesHistory>().LoadAsync()).Sales.ToDictionary(s => s.SaleId);
        Equal("three sales", 3, sales.Count);

        // A module that cost 8M to buy and 6M to build, sold for 10M: 3.36 % tax as the journal has it, and 2 % for the order.
        var market = SaleRowVm.Of(sales[1]);
        Equal("a market sale's fees", 336_000.0 + 200_000, market.FeesRaw);
        Equal("its profit on build cost", 10_000_000.0 - 536_000 - 6_000_000, Profit(market, SaleCostBasis.BuildCost));
        Equal("on what was paid", 10_000_000.0 - 536_000 - 8_000_000, Profit(market, SaleCostBasis.AcquisitionCost));
        Check("with nothing standing in for it", !market.CostIsMarket);

        // Loot, never bought: market value, and it says so. Never offered for sale there, so no broker fee.
        var loot = SaleRowVm.Of(sales[2]);
        Equal("loot sold to a buy order pays tax alone", 33_600.0, loot.FeesRaw);
        Equal("its cost is market value", 1_000_000.0 - 33_600 - 900_000, Profit(loot, SaleCostBasis.AcquisitionCost));
        Check("and says so", loot.CostIsMarket);

        // One module and two of the loot, on a contract that cost 60,000 to put up.
        var contract = SaleRowVm.Of(sales[Contract]);
        Equal("a contract's own fees, not the market's", 60_000.0, contract.FeesRaw);
        Equal("its cost item by item: what was paid, and market value for the other", 12_000_000.0 - 60_000 - (8_000_000 + 2 * 900_000),
              Profit(contract, SaleCostBasis.AcquisitionCost));
        Check("and says part of it is", contract.CostIsMarket);

        var opps  = world.Get<IndustryOpportunitiesService>();
        var costs = world.Get<SellingCosts>();
        await costs.SetAsync(null, null);
        var query = new IndustryOppsQuery { ConfigId = Config, Mode = IndustryMode.BuildAndSellOrder, BpoOnly = false };
        async Task<IndustryRow?> RowAsync(IndustryOppsQuery q) => (await opps.CalculateAllAsync(q))?.Rows.SingleOrDefault(r => r.TypeId == Module);

        var row = await RowAsync(query);
        Near("industry: profit at the wallet's own rates", 10_000_000 * (1 - 0.0336 - 0.02) - 6_000_000, row?.ProfitPerUnit);
        await costs.SetAsync(10, 5);
        row = await RowAsync(query);
        Near("industry: at the rates typed", 2_500_000, row?.ProfitPerUnit);
        Near("industry: margin", 2_500_000.0 / 6_000_000, row?.Margin);
        Near("industry: per slot-day, a half-day job", 5_000_000, row?.ProfitPerSlotDay);
        Near("industry: 30-day margin", (9_000_000 * 0.85 - 6_000_000) / 6_000_000, row?.Margin30d);
        Near("industry: 30-day profit", 10 * (9_000_000 * 0.85 - 6_000_000), row?.Profit30d);
        Near("industry: build cost untouched", 6_000_000, row?.BuildCost);
        row = await RowAsync(query with { Mode = IndustryMode.BuildAndSellToBuyOrder });
        Near("industry: into a buy order, tax alone", 9_500_000 * 0.90 - 6_000_000, row?.ProfitPerUnit);
        Check("industry: a minimum margin is of the profit after fees",
              await RowAsync(query with { MinMargin = 0.42 }) is null && await RowAsync(query with { MinMargin = 0.41 }) is not null);
        await costs.SetAsync(35, 6);
        Check("industry: no profit left, not listed", await RowAsync(query) is null);
        await costs.SetAsync(0, 0);
        await ReliedOnAsync(world, opps, query, RowAsync);
        await costs.SetAsync(null, null);

        await world.ClearAsync(Tables);
        await world.WithAsync(db =>
        {
            db.Characters.RemoveRange(db.Characters.Where(c => c.Id == Pilot));
            db.SdeTypes.RemoveRange(db.SdeTypes.Where(t => t.TypeId == Module || t.TypeId == Loot));
            db.SdeGroups.RemoveRange(db.SdeGroups.Where(g => g.GroupId == Group));
            db.SdeRegions.RemoveRange(db.SdeRegions.Where(r => r.RegionId == Region));
        });
    }

    /// <summary>A price worked out from build cost is not the market's, and a row that rests on little says so.</summary>
    private static async Task ReliedOnAsync(World world, IndustryOpportunitiesService opps, IndustryOppsQuery query, Func<IndustryOppsQuery, Task<IndustryRow?>> rowAsync)
    {
        Task PriceAsync(Action<MarketItemPrice> change) => world.WithAsync(db => change(db.MarketItemPrices.Single(p => p.ConfigId == Config && p.TypeId == Module)));
        var toBuyers = query with { Mode = IndustryMode.BuildAndSellToBuyOrder };

        var row = await rowAsync(query);
        Check("reliance: a market price near what it sold for has no mark", row is { HasDoubts: false, HasSellOrders: true }, row?.DoubtInLine ?? "");
        Check("reliance: this source has no orders to count", await opps.CalculateAllAsync(query) is { HasOrders: false, PricesReadAt: not null });

        // The market had bids alone: the sell price was filled in from build cost.
        await PriceAsync(p => p.SellEstimated = true);
        row = await rowAsync(query);
        Check("reliance: an estimated sell price gives way to the 30-day average", row is { HasSellOrders: false, SellPrice: 9_000_000 }, $"{row?.SellPrice}");
        Check("reliance: its bid still stands", await rowAsync(toBuyers) is { SellPrice: 9_500_000 });
        // Nothing from the market at all.
        await PriceAsync(p => { p.SellEstimated = false; p.FromMarketData = false; });
        Check("reliance: a price made from build cost is no sell order", await rowAsync(query) is { HasSellOrders: false, SellPrice: 9_000_000 });
        Check("reliance: and no buyer either", await rowAsync(toBuyers) is null);

        // With orders: one alone, far above what it sells for; then a second near it.
        await PriceAsync(p => { p.FromMarketData = true; p.SellPrice = 20_000_000; });
        void Ask(EveConsole.Data.AppDbContext db, long id, double price) => db.MarketRawOrders.Add(new MarketRawOrder
        {
            ConfigId = Config, OrderId = id, TypeId = Module, Price = price, VolumeRemain = 3, VolumeTotal = 3, LocationId = Station, Range = "region",
            Issued = DateTimeOffset.UtcNow, Duration = 90, FetchedAt = DateTimeOffset.UtcNow,
        });
        await world.WithAsync(db => Ask(db, 1, 20_000_000));
        row = await rowAsync(query);
        Equal("reliance: an odd price on one order", "OddPrice OneOrder", string.Join(' ', row?.Doubts.Select(d => d.Kind) ?? []));
        await world.WithAsync(db => { Ask(db, 2, 21_000_000); db.BuildCosts.Single(b => b.TypeId == Module).Incomplete = true; });
        row = await rowAsync(query);
        Equal("reliance: two orders, and a material without a price", "OddPrice CostIncomplete", string.Join(' ', row?.Doubts.Select(d => d.Kind) ?? []));
        var post = IndustryOppsReport.Export([row!], IndustryOppsReport.DefaultColumns, "Made up", true);
        Check("reliance: marked in a post, which says what the mark is", post.Contains("Made-up Module ⚠") && post.Contains(EveConsole.Localization.IndustryText.OppsReportDoubts), post);
    }

    private static Task SeedAsync(World world) => world.WithAsync(db =>
    {
        db.Characters.Add(new Character { Id = Pilot, Name = "Selling Pilot" });
        db.SdeRegions.Add(new SdeRegion { RegionId = Region, Name = "Made-up Region" });
        db.SdeGroups.Add(new SdeGroup { GroupId = Group, CategoryId = 7, Name = "Made-up Modules", Published = true });
        db.SdeTypes.AddRange(
            new SdeType { TypeId = Module, GroupId = Group, Name = "Made-up Module", Published = true, PortionSize = 1, Volume = 5, MetaGroupId = 1 },
            new SdeType { TypeId = Loot, GroupId = Group, Name = "Made-up Loot", Published = true, PortionSize = 1, Volume = 5 });

        // The order: 2 % of its 50M, in the second it was placed.
        var placed = Sold.AddDays(-3);
        db.EsiMarketOrders.Add(new MarketOrder
        {
            OrderId = 1, OwnerId = Pilot, OwnerType = "character", TypeId = Module, LocationId = Station, Price = 10_000_000, VolumeTotal = 5,
            VolumeRemain = 4, Issued = placed, Duration = 90, Range = "region",
        });
        var id = 800_100L;
        void Journal(string type, decimal amount, DateTimeOffset at, long? context = null) => db.EsiWalletJournal.Add(new WalletJournalEntry
        {
            EsiId = ++id, OwnerId = Pilot, OwnerType = "character", Date = at, RefType = type, Amount = amount, ContextId = context,
        });
        void Transaction(long sale, int type, decimal price, DateTimeOffset at) => db.EsiWalletTransactions.Add(new WalletTransaction
        {
            TransactionId = sale, OwnerId = Pilot, OwnerType = "character", Date = at, ClientId = Buyer, LocationId = Station, Quantity = 1,
            TypeId = type, UnitPrice = price, IsPersonal = true,
        });
        Journal("brokers_fee", -1_000_000, placed);
        Transaction(1, Module, 10_000_000, Sold);
        Journal("market_transaction", 10_000_000, Sold, 1);
        Journal("transaction_tax", -336_000, Sold);
        Transaction(2, Loot, 1_000_000, Sold.AddHours(1));
        Journal("market_transaction", 1_000_000, Sold.AddHours(1), 2);
        Journal("transaction_tax", -33_600, Sold.AddHours(1));

        db.EsiContracts.Add(new ContractRecord
        {
            ContractId = Contract, OwnerId = Pilot, OwnerType = "character", IssuerId = Pilot, AcceptorId = Buyer, StartLocationId = Station,
            Type = "item_exchange", Status = "finished", Price = 12_000_000, DateIssued = Sold.AddDays(-1), DateCompleted = Sold,
        });
        db.EsiContractItems.AddRange(
            new ContractItem { ContractId = Contract, RecordId = 1, TypeId = Module, Quantity = 1, IsIncluded = true },
            new ContractItem { ContractId = Contract, RecordId = 2, TypeId = Loot, Quantity = 2, IsIncluded = true });
        Journal("contract_brokers_fee", -10_000, Sold.AddDays(-1), Contract);
        Journal("contract_sales_tax", -50_000, Sold, Contract);

        var day = Sold.UtcDateTime.ToString("yyyy-MM-dd");
        db.TypePriceSnapshots.AddRange(
            new TypePriceSnapshot { TypeId = Module, Date = day, MarketValue = 9_500_000, BuildCost = 6_000_000, AcquisitionCost = 8_000_000 },
            new TypePriceSnapshot { TypeId = Loot, Date = day, MarketValue = 900_000 });

        db.BuildCosts.Add(new BuildCost { TypeId = Module, TypeName = "Made-up Module", TotalCost = 6_000_000, BuildSeconds = 43_200 });
        db.MarketPricingConfigs.Add(new MarketPricingConfig { Id = Config, LocationName = "Made-up Market", Method = MarketMethod.EsiRegion, LocationId = Region });
        db.MarketItemPrices.Add(new MarketItemPrice { ConfigId = Config, TypeId = Module, SellPrice = 10_000_000, BuyPrice = 9_500_000, Midpoint = 9_750_000, FromMarketData = true, FetchedAt = DateTimeOffset.UtcNow });
        for (var d = 1; d <= 10; d++)
            db.MarketTypeHistories.Add(new MarketTypeHistory
            {
                RegionId = Region, TypeId = Module, Date = DateTime.UtcNow.AddDays(-d).ToString("yyyy-MM-dd"), Average = 9_000_000, Highest = 9_000_000,
                Lowest = 9_000_000, Volume = 1, OrderCount = 1,
            });
    });

    private static double Profit(SaleRowVm row, SaleCostBasis basis) { row.ApplyBasis(basis); return row.ProfitRaw; }

    private static void Near(string what, double expected, double? actual) =>
        Check(what, actual is double a && Math.Abs(a - expected) < 0.01, $"{actual} instead of {expected}");
}
