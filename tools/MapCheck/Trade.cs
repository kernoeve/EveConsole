using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// Trade Opportunities: what to buy at one market and sell at another, on made-up orders. The
/// fields it refuses, the shopping list by profit per m³ within the hold and the budget, the
/// destination's 30-day volumes capping and filtering it, a market group left out (with what is
/// under it), the other mode undercutting the destination's sell orders.
/// </summary>
internal static class TradeChecks
{
    private const int TOre = 990_811, TCrate = 990_812, TTrinket = 990_813, TBrick = 990_814;
    private const int GGoods = 990_801, GParent = 990_803, GJunk = 990_802;
    private const long Dest = 1_099_100_000_900, Nowhere = 1_099_100_000_901;

    private sealed record Parts(TradeOpportunitiesService Trades, MarketGroupLists Lists, BatchAddService Batch, SellingCosts Selling, MarketDetailsService Market, AppErrorLogger Errors);

    private static Parts? _parts;

    public static async Task SeedAsync(World w)
    {
        _parts = new Parts(w.Get<TradeOpportunitiesService>(), w.Get<MarketGroupLists>(), w.Get<BatchAddService>(), w.Get<SellingCosts>(), w.Get<MarketDetailsService>(), w.Get<AppErrorLogger>());
        await using var db = await w.Db.CreateDbContextAsync();
        // Made at start-up by the app, as it is not in the model.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "TradeOpportunitiesSettings" ("Id" INTEGER NOT NULL PRIMARY KEY, "ExcludedMarketGroupIds" TEXT NOT NULL DEFAULT '')
            """);
        await db.Database.ExecuteSqlRawAsync("""INSERT OR IGNORE INTO "TradeOpportunitiesSettings" ("Id", "ExcludedMarketGroupIds") VALUES (1, '')""");

        db.SdeMarketGroups.AddRange(
            new SdeMarketGroup { MarketGroupId = GGoods, Name = "Made-up Goods", HasTypes = true },
            new SdeMarketGroup { MarketGroupId = GParent, Name = "Made-up Oddments" },
            new SdeMarketGroup { MarketGroupId = GJunk, ParentGroupId = GParent, Name = "Made-up Trinkets", HasTypes = true });
        db.SdeTypes.AddRange(
            new SdeType { TypeId = TOre, GroupId = 990_810, Name = "Made-up Ore", Published = true, PortionSize = 1, Volume = 1, MarketGroupId = GGoods },
            new SdeType { TypeId = TCrate, GroupId = 990_810, Name = "Made-up Crate", Published = true, PortionSize = 1, Volume = 10, MarketGroupId = GGoods },
            new SdeType { TypeId = TTrinket, GroupId = 990_810, Name = "Made-up Trinket", Published = true, PortionSize = 1, Volume = 0.5, MarketGroupId = GJunk },
            new SdeType { TypeId = TBrick, GroupId = 990_810, Name = "Made-up Brick", Published = true, PortionSize = 1, Volume = 0, MarketGroupId = GGoods });

        var id = 99_100_000L;
        void Order(long at, int system, int type, bool buy, double price, int qty) =>
            db.MarketRawOrders.Add(new MarketRawOrder
            {
                ConfigId = 1, OrderId = ++id, TypeId = type, IsBuyOrder = buy, Price = price, VolumeRemain = qty, VolumeTotal = qty,
                MinVolume = 1, LocationId = at, SystemId = system, Range = "station", Issued = DateTimeOffset.UtcNow.AddDays(-1), Duration = 90,
                FetchedAt = DateTimeOffset.UtcNow,
            });
        // Bought at the yard...
        Order(Station, S2, TOre, false, 100, 600);
        Order(Station, S2, TOre, false, 110, 400);
        Order(Station, S2, TCrate, false, 1000, 50);
        Order(Station, S2, TTrinket, false, 10, 100);
        Order(Station, S2, TBrick, false, 5, 10);
        // ...sold to buy orders at the destination; a one-ISK order there counts for nothing.
        Order(Dest, S4, TOre, true, 150, 500);
        Order(Dest, S4, TOre, true, 1, 10_000);
        Order(Dest, S4, TCrate, true, 1400, 100);
        Order(Dest, S4, TTrinket, true, 20, 100);
        Order(Dest, S4, TBrick, true, 50, 10);
        // Or undercut its sell orders.
        Order(Dest, S4, TOre, false, 180, 50);
        Order(Dest, S4, TCrate, false, 900, 5);
        // A market in no known system.
        Order(Nowhere, 0, TOre, true, 150, 500);

        // The destination's region took 200 Ore in the last 30 days; Crate was looked up and never traded there;
        // Trinket was never looked up.
        var region = (await db.SdeSolarSystems.AsNoTracking().SingleAsync(s => s.SolarSystemId == S4)).RegionId;
        for (var d = 1; d <= 10; d++)
            db.MarketTypeHistories.Add(new MarketTypeHistory
            {
                RegionId = region, TypeId = TOre, Date = DateTime.UtcNow.AddDays(-d).ToString("yyyy-MM-dd"),
                Average = 150, Highest = 155, Lowest = 145, Volume = 20, OrderCount = 3,
            });
        db.MarketHistoryFetches.Add(new MarketHistoryFetch { RegionId = region, TypeId = TCrate, FetchedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
    }

    public static async Task RunAsync()
    {
        var p = _parts!;
        await p.Selling.SetAsync(0, 0);   // no fees, until they are what is checked
        var vm = new TradeOpportunitiesViewModel(p.Trades, p.Lists, p.Batch, p.Selling, p.Market, p.Errors);
        await vm.InitializeAsync();
        var source = vm.Stations.SingleOrDefault(s => s.LocationId == Station);
        var dest = vm.Stations.SingleOrDefault(s => s.LocationId == Dest);
        Check("trade: every market with orders offered, named or numbered",
              vm.Stations.Count == 3 && source is not null && dest?.DisplayName == string.Format(MarketText.StationUnknown, Dest),
              string.Join(" | ", vm.Stations.Select(s => s.DisplayName)));
        Check("trade: nothing left out to begin with", vm.ExcludedMarketGroups.Count == 0);

        async Task<string> Calc() { await vm.CalculateCommand.Execute().ToTask(); return vm.StatusText; }

        Equal("trade: both markets needed", MarketText.ErrSelectBothStations, await Calc());
        vm.SourceStation = source;
        vm.DestinationStation = source;
        Equal("trade: not the same market twice", MarketText.ErrSameStation, await Calc());
        vm.DestinationStation = dest;
        foreach (var (field, value, error) in new (string, string, string)[]
                 {
                     ("cargo", "lots", MarketText.ErrInvalidCargo), ("ISK cap", "-5", MarketText.ErrInvalidIskCap),
                     ("ISK volume", "x", MarketText.ErrInvalidMinIskVolume), ("unit volume", "-1", MarketText.ErrInvalidMinUnitVolume),
                     ("days", "0", MarketText.ErrInvalidCapDays),
                 })
        {
            Set(vm, field, value);
            Equal($"trade: a bad {field} refused", error, await Calc());
            Set(vm, field, field == "cargo" ? "60000" : field == "days" ? "30" : "");
        }

        // By profit per m³: Ore (50/m³) capped at the 200 the region took; Crate (40/m³) dropped, its
        // region having taken none; Trinket (20/m³), never looked up, not capped; Brick has no volume.
        await Calc();
        Check("trade: the shopping list, by total profit", vm.Results.Select(r => (r.TypeId, r.Quantity)).SequenceEqual([(TOre, 200L), (TTrinket, 100L)]),
              string.Join(", ", vm.Results.Select(r => $"{r.TypeName} x{r.Quantity}")));
        var ore = vm.Results.FirstOrDefault(r => r.TypeId == TOre);
        Check("trade: Ore at the best sell and best buy, the one-ISK order ignored",
              ore is { BestSell: 100, DestPrice: 150, ProfitPerUnit: 50, TotalCost: 20_000, TotalProfit: 10_000, DestUnitVol30d: 200, DestIskVol30d: 30_000 }
              && ore.MarginDisplay == "50.0%" && ore.HasItemLink, $"{ore?.BestSell} {ore?.DestPrice} {ore?.DestUnitVol30d}");
        Check("trade: the summary", Cargo(vm) == "0% full, 250 of 60,000 m³" && vm.Headline[0] is { Figure: "11.0K", Caption: "Profit from 2 items" } && !vm.IsCalculating, Said(vm));
        Check("trade: the best item and what to check first", vm.Headline is [.., { TypeId: TOre, Gain: "10.0K" }, { IsWarn: true }], Said(vm));

        // Trinket's history was never read, so nothing bears its price out.
        var unread = vm.Results.Single(r => r.TypeId == TTrinket);
        Check("trade: a price nothing bears out is marked, with the reason", unread.Doubts.Any(d => d.Kind == DoubtKind.NoHistory) && unread.DoubtTip.Contains(dest!.DisplayName),
              unread.DoubtInLine);
        Check("trade: how old the prices are", vm.PricesRead.Contains(source!.DisplayName) && vm.PricesRead.Contains(dest!.DisplayName), vm.PricesRead);
        Check("trade: no thin or odd mark on Ore at the destination", ore!.Doubts.All(d => !d.Reason.StartsWith(dest!.DisplayName, StringComparison.Ordinal)), ore.DoubtInLine);
        vm.HideDoubtful = true;
        await Calc();
        Check("trade: marked rows left out, and counted", vm.Results.All(r => !r.HasDoubts) && vm.StatusText.Contains(string.Format(MarketText.DoubtfulHidden, 2 - vm.Results.Count)), vm.StatusText);
        vm.HideDoubtful = false;
        await Calc();

        vm.NameFilter.Text = "trinket";
        Check("trade: filtered by name", vm.ResultsView.Count == 1);
        vm.NameFilter.Text = "";

        vm.CargoM3 = "100";
        await Calc();
        Check("trade: the hold full after 100 Ore", vm.Results.Select(r => (r.TypeId, r.Quantity)).SequenceEqual([(TOre, 100L)]) && Cargo(vm) == "100% full, 100 of 100 m³", Said(vm));
        vm.CargoM3 = "";
        vm.IskCap = "5000";
        await Calc();
        Check("trade: a budget: 50 Ore, nothing else affordable after", vm.Results.Select(r => (r.TypeId, r.Quantity)).SequenceEqual([(TOre, 50L)])
              && Cargo(vm) == "50 m³, " && vm.Headline[1] is { Figure: "5.0K", Detail: "of 5.0K", Filled: 1 }, Said(vm));
        vm.IskCap = "";
        vm.CapDays = "";
        await Calc();
        Check("trade: no cap by days: all the buy orders take", vm.Results.Select(r => (r.TypeId, r.Quantity)).OrderBy(x => x.TypeId)
              .SequenceEqual([(TOre, 500L), (TCrate, 50L), (TTrinket, 100L)]));
        vm.CapDays = "30";
        vm.MinUnitVolume = "1000";
        Equal("trade: nothing the destination takes enough of", MarketText.StatusNoOpportunities, await Calc());
        Check("trade: no summary then", !vm.HasHeadline && vm.Results.Count == 0);
        vm.MinUnitVolume = "";
        vm.MinIskVolume = "1000";
        await Calc();
        Check("trade: a 30-day ISK floor keeps the traded one only", vm.Results.Select(r => r.TypeId).SequenceEqual([TOre]));
        vm.MinIskVolume = "";

        vm.DestinationStation = vm.Stations.Single(s => s.LocationId == Nowhere);
        vm.MinUnitVolume = "1";
        Equal("trade: a volume floor needs the destination's region", MarketText.ErrNoDestinationRegion, await Calc());
        vm.MinUnitVolume = "";
        vm.DestinationStation = dest;

        // A market group left out, with the groups under it.
        vm.ShowMarketGroupPickerDialog = () => Task.FromResult<MarketGroupPickerResult?>(new MarketGroupPickerResult(GParent, "Made-up Oddments", 0));
        await vm.AddExcludedGroupCommand.Execute().ToTask();
        await vm.AddExcludedGroupCommand.Execute().ToTask();
        Check("trade: a group left out, once", vm.ExcludedMarketGroups.Select(g => g.MarketGroupId).SequenceEqual([GParent]));
        await Calc();
        Check("trade: what is under it left out too", vm.Results.Select(r => r.TypeId).SequenceEqual([TOre]));
        var again = new TradeOpportunitiesViewModel(p.Trades, p.Lists, p.Batch, p.Selling, p.Market, p.Errors);
        await again.InitializeAsync();
        Check("trade: kept for next time, by name", again.ExcludedMarketGroups.SingleOrDefault() is { MarketGroupId: GParent, Name: "Made-up Oddments" });
        vm.ShowMarketGroupPickerDialog = () => Task.FromResult<MarketGroupPickerResult?>(null);
        await vm.AddExcludedGroupCommand.Execute().ToTask();
        await vm.RemoveExcludedGroupCommand.Execute(vm.ExcludedMarketGroups[0]).ToTask();
        var third = new TradeOpportunitiesViewModel(p.Trades, p.Lists, p.Batch, p.Selling, p.Market, p.Errors);
        await third.InitializeAsync();
        Check("trade: taken back out", vm.ExcludedMarketGroups.Count == 0 && third.ExcludedMarketGroups.Count == 0);

        // Undercutting the destination's sell orders: Ore at 180 there, Crate already cheaper there.
        vm.SelectedMode = vm.ModeOptions.Single(m => m.Kind == TradeMode.UndercutSellOrder);
        vm.CapDays = "";
        await Calc();
        Check("trade: undercut mode: against the destination's sell orders", vm.Results.Select(r => (r.TypeId, r.DestPrice)).SequenceEqual([(TOre, 180.0)]),
              string.Join(", ", vm.Results.Select(r => $"{r.TypeName} {r.DestPrice}")));
        Check("trade: what they really cost, 600 at 100 and 400 at 110", vm.Results.SingleOrDefault() is { Quantity: 1000, TotalCost: 104_000, BestSell: 104, TotalProfit: 76_000 } all
              && all.AverageTip == string.Format(MarketText.TipAverageOfOrders, "100.00", "110.00"), $"{vm.Results.FirstOrDefault()?.TotalCost}");

        // What selling takes. Undercutting at 180 for what cost 104 on average: 10 % tax and 5 % fee leave 153.
        vm.Selling.TaxPct = "ten";
        Equal("trade: a bad sales tax refused", CommonText.ErrSalesTaxPct, await Calc());
        vm.Selling.TaxPct = "10%";
        vm.Selling.FeePct = "5";
        await Calc();
        Check("trade: an order of one's own pays tax and broker fee", vm.Results.SingleOrDefault() is { TypeId: TOre, DestPrice: 180, BestSell: 104 } own
              && Math.Abs(own.ProfitPerUnit - 49) < 0.001 && Math.Abs(own.ProfitPerM3 - 49) < 0.001 && own.MarginDisplay == "47.1%",
              string.Join(", ", vm.Results.Select(r => $"{r.TypeName} {r.ProfitPerUnit}")));
        vm.SelectedMode = vm.ModeOptions.Single(m => m.Kind != TradeMode.UndercutSellOrder);
        await Calc();
        Check("trade: a sale to a buy order pays the tax alone", vm.Results.SingleOrDefault(r => r.TypeId == TOre) is { DestPrice: 150 } sold
              && Math.Abs(sold.ProfitPerUnit - 35) < 0.001, string.Join(", ", vm.Results.Select(r => $"{r.TypeName} {r.ProfitPerUnit}")));
        vm.Selling.TaxPct = "30";
        await Calc();
        Check("trade: what fees leave no profit on is not listed", vm.Results.Select(r => r.TypeId).Order().SequenceEqual([TOre, TTrinket]),
              string.Join(", ", vm.Results.Select(r => $"{r.TypeName} {r.ProfitPerUnit}")));
        var shared = new SellingCostsViewModel(p.Selling);
        await shared.LoadAsync();
        Equal("trade: the rates kept for the other tools", "30 5", $"{shared.TaxPct} {shared.FeePct}");
        shared.TaxPct = "4";
        await p.Selling.SetAsync(12, 7);
        await shared.LoadAsync();
        Equal("trade: a rate typed and not used yet stays when the tool is shown again", "4 7", $"{shared.TaxPct} {shared.FeePct}");
        await p.Selling.SetAsync(null, null);
        Check("trade: emptied, the wallet's or the untrained ones", await p.Selling.RatesAsync() is { SalesTax: > 0, BrokerFee: > 0 });

        var navigated = 0;
        vm.ItemNavigationRequested = (_, _) => navigated++;
        vm.RequestItemNavigation(TOre, "Made-up Ore");
        Check("trade: an item opened from its row", navigated == 1);
        Check("trade: big sums in short form", new TradeRow { BestSell = 2_500_000_000, ProfitPerUnit = 1_000_000, TotalCost = 3e12 } is var big
              && big.BestSellDisplay == "2.50B" && big.ProfitUnitDisplay == "1.00M" && big.TotalCostDisplay == "3.00T");
    }

    private static string Cargo(TradeOpportunitiesViewModel vm) => vm.Headline is [_, _, _, var hold, ..] ? $"{hold.Figure}, {hold.Detail}" : "";

    private static string Said(TradeOpportunitiesViewModel vm) => string.Join(" | ", vm.Headline.Select(f => $"{f.Caption}: {f.Figure} {f.Detail}{f.Gain}"));

    private static void Set(TradeOpportunitiesViewModel vm, string field, string value)
    {
        switch (field)
        {
            case "cargo": vm.CargoM3 = value; break;
            case "ISK cap": vm.IskCap = value; break;
            case "ISK volume": vm.MinIskVolume = value; break;
            case "unit volume": vm.MinUnitVolume = value; break;
            default: vm.CapDays = value; break;
        }
    }
}
