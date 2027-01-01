using Avalonia.Controls;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;

// Market Orders, over the orders the two pilots and their corporation have in the fake game: one sell undercut and one bid beaten in
// the book put beside them, the price to set, the filters, the past ones, and the item opened in Pilot Alpha's market window.
static partial class Use
{
    private const int OrdersConfig = 990_601;

    private static async Task MarketOrdersAsync(Tool t)
    {
        var vm  = (MarketOrdersViewModel)t.Vm;
        var bid = W.Alpha.Orders.Single(o => o.TypeId == FakeWorld.MinA && o.IsBuyOrder == true && o.LocationId == FakeWorld.Hub);
        var ask = W.Alpha.Orders.First(o => o.TypeId == FakeWorld.Part && o.IsBuyOrder != true);
        bool wasPersonal;
        BuildCost? hadCost;
        const decimal cost = 1_234.5m;
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            wasPersonal = await db.Corporations.Where(c => c.Id == FakeWorld.CorpId).Select(c => c.IsPersonal).SingleAsync();
            await db.Corporations.Where(c => c.Id == FakeWorld.CorpId).ExecuteUpdateAsync(u => u.SetProperty(c => c.IsPersonal, false));
            hadCost = await db.BuildCosts.AsNoTracking().FirstOrDefaultAsync(b => b.TypeId == FakeWorld.Part);
            await db.BuildCosts.Where(b => b.TypeId == FakeWorld.Part).ExecuteDeleteAsync();
            db.BuildCosts.Add(new BuildCost { TypeId = FakeWorld.Part, TotalCost = cost, UpdatedAt = DateTime.UtcNow });
            await db.MarketRawOrders.Where(o => o.ConfigId == OrdersConfig).ExecuteDeleteAsync();
            MarketRawOrder Theirs(long id, int type, bool buy, double price, long at) => new()
            {
                ConfigId = OrdersConfig, OrderId = id, TypeId = type, IsBuyOrder = buy, Price = price, VolumeRemain = 5, VolumeTotal = 5, MinVolume = 1,
                LocationId = at, SystemId = FakeWorld.SysAlpha, Range = "station", Issued = DateTimeOffset.UtcNow, Duration = 90, FetchedAt = DateTimeOffset.UtcNow,
            };
            // Dearer and cheaper than anything the fake market has there, so these are the best whichever sources are set up.
            db.MarketRawOrders.AddRange(Theirs(9_960_001, FakeWorld.Part, false, 0.5, ask.LocationId), Theirs(9_960_002, FakeWorld.MinA, true, 98_760_000, FakeWorld.Hub));
            await db.SaveChangesAsync();
        }
        try
        {
            await Ui.Wait(vm.LoadAsync(), "reading the orders", 30);
            List<OpenOrderRowVm> Open() => [.. vm.OpenView.Cast<OpenOrderRowVm>()];
            OpenOrderRowVm? Row(long id) => Open().FirstOrDefault(r => r.OrderId == id);
            var all = W.Alpha.Orders.Concat(W.Bravo.Orders).Concat(W.Corp.Orders).Select(o => o.OrderId).ToHashSet();
            var corps = W.Corp.Orders.Select(o => o.OrderId).ToHashSet();
            Check.That(vm.Owner.Label == MarketText.ScopeAllCharsCorps && Open().Count > 0 && Open().All(r => r.Holder.IsPersonal) && !Open().Any(r => corps.Contains(r.OrderId)),
                $"opens on {vm.Owner.Label}, with a corporation's that isn't personal: {Open().Any(r => corps.Contains(r.OrderId))}");
            static string Said(MarketOrdersViewModel m) => string.Join(" | ", m.Headline.Select(f => $"{f.Caption}: {f.Figure} {f.Detail}"));
            var own = Said(vm);
            vm.Owner = vm.Owners[0];
            Check.That(Said(vm) != own, $"the totals don't follow whose orders are shown: {own}");
            Check.That(all.IsSubsetOf(Open().Select(r => r.OrderId)) && Open().DistinctBy(r => r.OrderId).Count() == Open().Count, $"{Open().Count} open orders shown, {all.Count} in the game");

            Check.That(Row(bid.OrderId) is { State: OrderState.Beaten } b && b.StateText == MarketText.OrderStateOutbid && b.PriceToSet == 98_770_000m && b.PriceToCopy == "98770000",
                $"the bid that was beaten: {Row(bid.OrderId)?.StateText}, {Row(bid.OrderId)?.PriceToCopy}");
            Check.That(Row(ask.OrderId) is { State: OrderState.Beaten } a && a.StateText == MarketText.OrderStateUndercut && a.PriceToCopy == "0.49",
                $"the ask that was undercut: {Row(ask.OrderId)?.StateText}, {Row(ask.OrderId)?.PriceToCopy}");
            Check.That(vm.Headline[0].IsWarn && vm.Headline[0].Figure == $"{Open().Count(r => r.Order.NeedsAttention)}" && vm.Headline[1].Figure == $"{Open().Count(r => r.State == OrderState.Beaten)}", $"the figures above the orders: {Said(vm)}");
            Check.That(Open()[0].State == OrderState.Beaten, "what needs attention doesn't come first");
            Check.That(Row(ask.OrderId) is { BuildCost: cost } made && made.BuildCostText == $"{cost:N2}", $"what the item costs to build: {Row(ask.OrderId)?.BuildCostText}");
            var corp = Row(W.Corp.Orders[0].OrderId);
            Check.That(corp is { Holder.IsCorporation: true, PlacedBy: "Pilot Alpha" }, $"the corporation's order is placed by {corp?.PlacedBy}");
            Check.That(corp?.OwnerPicture == $"corporations/{corp?.Holder.OwnerId}/logo?size=32" && corp?.PlacedByPicture == $"characters/{corp?.Holder.PlacedById}/portrait?size=32"
                && Row(ask.OrderId) is { } mine && mine.OwnerPicture == $"characters/{mine.Holder.OwnerId}/portrait?size=32", $"the pictures beside who holds and placed an order: {corp?.OwnerPicture}, {corp?.PlacedByPicture}");

            // The order picked, beside the table: what it is behind, and the best of the book at its station.
            vm.Selected = Row(ask.OrderId);
            await Ui.Expect(() => vm.Details is { Groups.Count: > 1 }, "the best orders at the station don't come", 15);
            Check.That(vm.Details is { } about && about.TypeId == FakeWorld.Part && about.Groups[0].Lines.Any(l => l.Label == MarketText.ColPriceToSet && l.Value == Row(ask.OrderId)!.PriceToSetText)
                && about.Groups[1].Title == MarketText.DetailBestSells && about.Groups[1].Lines[0].Label == "0.50",
                $"the details of the ask that was undercut: {string.Join(" | ", vm.Details?.Groups.SelectMany(g => g.Lines).Select(l => $"{l.Label} {l.Value}") ?? [])}");
            Check.That(Ui.All<RowDetails>(Ui.Main).Any(d => ReferenceEquals(d.DataContext, vm.Details) && d.IsEffectivelyVisible), "the order's details aren't on screen");
            Check.That(Ui.All<TimeBar>(Ui.Main).Any(b => b.IsEffectivelyVisible && b.Left is >= 0 and <= 100), "no bar shows how long an order has left");
            await Ui.Settle(300);
            Ui.Shot(Ui.Main, "market-orders-details");
            vm.Details!.Close();
            Check.That(vm.Details is null && vm.Selected is null, "closing the details leaves them");

            // Marked personal, its orders come under the first choice too, on rows that were already there.
            await using (var db = await Ui.Db.CreateDbContextAsync())
                await db.Corporations.Where(c => c.Id == FakeWorld.CorpId).ExecuteUpdateAsync(u => u.SetProperty(c => c.IsPersonal, true));
            vm.Owner = vm.Owners[1];
            await Ui.Wait(vm.LoadAsync(), "reading the orders once the corporation is personal", 30);
            Check.That(vm.Owner == vm.Owners[1] && all.IsSubsetOf(Open().Select(r => r.OrderId)), $"with the corporation personal, {Open().Count} orders shown");
            await Ui.Settle(300);
            Ui.Shot(Ui.Main, "market-orders-open");

            vm.Side = vm.Sides.First(s => s.Value == true);
            Check.That(Open().Count > 0 && Open().All(r => r.IsBuy), "filtering to buy orders shows others");
            vm.State = vm.States.First(s => s.Value == "attention");
            Check.That(Open().Any(r => r.OrderId == bid.OrderId) && Open().All(r => r is { IsBuy: true, Order.NeedsAttention: true }), "filtering to those needing attention shows others");
            vm.Owner = vm.Owners.First(o => o.Value == ("character", FakeWorld.AlphaId));
            vm.Station = vm.Stations.First(s => s.Value == FakeWorld.Hub);
            vm.ItemName = "alpha";
            Check.That(Open().Select(r => r.OrderId).SequenceEqual([bid.OrderId]), $"every filter at once leaves {Open().Count}");
            await Ui.Wait(vm.LoadAsync(), "reading the orders again", 30);
            Check.That(vm.Station.Value == FakeWorld.Hub && vm.Owner.Value.Id == FakeWorld.AlphaId && Open().Count == 1, "a refresh dropped the filters");

            // The right-click menu: the placer is the one logged in, so the item opens for them alone.
            var view = Ui.Main.GetVisualDescendants().OfType<MarketOrdersView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, vm));
            if (Check.That(view is not null, "Market Orders is not on screen"))
            {
                var items = view!.MenuFor(Row(bid.OrderId)!).Items.OfType<MenuItem>().ToList();
                Check.Equal(3, items.Count, "what the right-click menu offers");
                await Ui.Expect(() => items[1].IsEnabled && (items[1].Header as string)?.Contains("Pilot Alpha", StringComparison.Ordinal) == true, $"the menu says: {items[1].Header}", 15);
            }
            var (online, offline) = await vm.GameCharactersAsync(Row(bid.OrderId)!);
            if (Check.That(offline is null && online.Count == 1, "Pilot Alpha isn't who the item can be opened for"))
            {
                var (said, worked) = await vm.OpenInGameAsync(Row(bid.OrderId)!, online[0]);
                Check.That(worked, $"opening it in the game: {said}");
            }

            vm.ItemName = "";
            vm.Side = vm.Sides[0]; vm.State = vm.States[0]; vm.Owner = vm.Owners[0]; vm.Station = vm.Stations[0];
            vm.TabIndex = 1;
            vm.Period = vm.Periods.First(p => p.Value == 0);
            List<PastOrderRowVm> Past() => [.. vm.PastView.Cast<PastOrderRowVm>()];
            var ended = W.Alpha.OrderHistory.Concat(W.Bravo.OrderHistory).Concat(W.Corp.OrderHistory).Select(o => o.OrderId).ToHashSet();
            await Ui.Expect(() => ended.IsSubsetOf(Past().Select(r => r.OrderId)), $"{Past().Count} past orders shown, {ended.Count} in the game", 20);
            vm.Result = vm.Results.First(r => r.Value == OrderOutcome.Filled);
            Check.That(Past().Count > 0 && Past().All(r => r.Order.Outcome == OrderOutcome.Filled), "filtering to filled orders shows others");
            Check.That(vm.Headline is [{ IsGood: true }, _, { Detail.Length: > 0 }] && vm.Headline[2].Figure == $"{Past().Count}", $"the figures above the past orders: {Said(vm)}");
            await Ui.Settle(300);
            Ui.Shot(Ui.Main, "market-orders-past");
            vm.Result = vm.Results[0];
            vm.TabIndex = 0;
        }
        finally
        {
            await using var db = await Ui.Db.CreateDbContextAsync();
            await db.MarketRawOrders.Where(o => o.ConfigId == OrdersConfig).ExecuteDeleteAsync();
            await db.Corporations.Where(c => c.Id == FakeWorld.CorpId).ExecuteUpdateAsync(u => u.SetProperty(c => c.IsPersonal, wasPersonal));
            await db.BuildCosts.Where(b => b.TypeId == FakeWorld.Part).ExecuteDeleteAsync();
            if (hadCost is not null) { db.BuildCosts.Add(hadCost); await db.SaveChangesAsync(); }
        }
    }
}
