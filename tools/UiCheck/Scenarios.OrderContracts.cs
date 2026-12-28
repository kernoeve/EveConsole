using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using EveConsole.Models;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;

// ── The contract an order is on, found by searching ──────────────────────────
// Guards the picker in the order dialog: the contract that fits is offered first and marked, a word narrows it
// to who it is with, and picking one puts its number on the order and says what it is.
static partial class Scenarios
{
    private static async Task OrderContractSearch()
    {
        const long pilot = 990_000_341, alt = 990_000_342, seller = 990_000_343;
        const int  item = 990_341, other = 990_342;
        try
        {
            await using (var db = await Ui.Db.CreateDbContextAsync())
            {
                db.Characters.Add(new Character { Id = pilot, Name = "Harness Trader", RefreshToken = "made-up" });
                db.UniverseNames.Add(new UniverseName { EntityId = alt, Name = "Harness Builder", Category = "character" });
                db.UniverseNames.Add(new UniverseName { EntityId = seller, Name = "Harness Stranger", Category = "character" });
                db.SdeTypes.Add(new SdeType { TypeId = item, GroupId = 990_311, Name = "Harness Hangar Bay", Published = true, PortionSize = 1, Volume = 5 });
                db.SdeTypes.Add(new SdeType { TypeId = other, GroupId = 990_311, Name = "Harness Girder", Published = true, PortionSize = 1, Volume = 5 });
                foreach (var (id, from, type, units, price) in new (int, long, int, int, decimal)[]
                         { (990_341_01, alt, item, 233, 3_035_990_000m), (990_341_02, seller, item, 10, 90_000_000m), (990_341_03, seller, other, 4, 1_000m) })
                {
                    db.EsiContracts.Add(new ContractRecord
                    {
                        ContractId = id, OwnerId = pilot, OwnerType = "character", IssuerId = from, AssigneeId = pilot, Type = "item_exchange",
                        Status = "outstanding", Availability = "personal", Price = price, ItemsPulled = true,
                        DateIssued = DateTimeOffset.UtcNow.AddDays(-1), DateExpired = DateTimeOffset.UtcNow.AddDays(13),
                    });
                    db.EsiContractItems.Add(new ContractItem { ContractId = id, RecordId = id, TypeId = type, Quantity = units, IsIncluded = true });
                }
                db.TrackedOrders.Add(new TrackedOrder
                {
                    TypeId = item, Units = 233, Buyer = "Somebody Else", Side = "buy", PurchasePrice = 3_035_990_000,
                    Status = "pending", OrderRef = "HRNS34", CreatedAt = DateTimeOffset.UtcNow.AddDays(-3),
                });
                await db.SaveChangesAsync();
            }

            Ui.CloseTool("order_tracker");
            var (_, _, found) = await Ui.OpenTool("order_tracker");
            if (found is not OrderTrackerViewModel vm) { Check.Fail("the Order Tracker did not open"); return; }
            await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the orders");
            vm.Selected = vm.Rows.FirstOrDefault(r => r.OrderRef == "HRNS34");
            if (!Check.That(vm.Selected is not null, "the order is not listed")) return;

            var edit = vm.EditCommand.Execute().ToTask();
            await Ui.Expect(() => Ui.Windows.OfType<OrderEditDialog>().Any(), "the order dialog did not open");
            if (Ui.Windows.OfType<OrderEditDialog>().FirstOrDefault() is not { } dialog) return;
            var search  = Ui.Named<TextBox>(dialog, "ContractSearchBox")!;
            var ids     = Ui.Named<TextBox>(dialog, "ContractBox")!;
            var results = Ui.Named<ListBox>(dialog, "ContractResultsList")!;
            var box     = Ui.Named<Border>(dialog, "ContractResultsBox")!;
            List<ContractChoice> Shown() => box.IsVisible ? [.. (results.ItemsSource ?? Array.Empty<ContractChoice>()).Cast<ContractChoice>()] : [];
            string Ids() => string.Join(",", Shown().Select(c => c.Contract.ContractId));

            Check.That(!box.IsVisible, "the contracts are open before the box is clicked into");
            search.Focus();
            await Ui.Expect(() => Ids() == "99034101,99034102", $"offered for the item: '{Ids()}', not the one that fits and then the other");
            Check.That(Shown() is [{ IsExact: true }, { IsExact: false }], "the contract with the order's item, units and price is not the one marked");
            search.BringIntoView();
            await Ui.Settle();
            Ui.Shot(dialog, "scenario-order-contracts");

            await Ui.Type(search, "stranger");
            Check.Equal("99034102,99034103", Ids(), "contracts from 'stranger', the ordered item's first");
            await Ui.Type(search, "nobody at all");
            Check.That(!box.IsVisible && Ui.Named<TextBlock>(dialog, "NoContractsText") is { IsVisible: true }, "a search that finds nothing does not say so");

            await Ui.Type(search, "builder");
            await Ui.Select(results, Shown().FirstOrDefault());
            Check.Equal("99034101", ids.Text, "the number of the contract picked");
            Check.That(!box.IsVisible && string.IsNullOrEmpty(search.Text), "the picker did not close after a pick");
            Check.That(Ui.Named<TextBlock>(dialog, "LinkedContractsText") is { IsVisible: true, Text: { } said } && said.Contains("Harness Builder", StringComparison.Ordinal), "the picked contract is not described");
            Ui.Shot(dialog, "scenario-order-contract-picked");

            await Ui.Click(Ui.Named<Button>(dialog, "OkButton"), "Save");
            await Ui.Wait(edit, "saving the order");
            // Saving starts a matching pass, which counts what the contract carries. Waited for: the order is
            // deleted below, and must not go from under it.
            var links = "";
            for (var i = 0; i < 100 && links != "99034101:233"; i++)
            {
                await Ui.Settle(100);
                await using var after = await Ui.Db.CreateDbContextAsync();
                links = (await after.TrackedOrders.AsNoTracking().FirstAsync(o => o.OrderRef == "HRNS34")).LinkedContracts;
            }
            Check.Equal("99034101:233", links, "the contract the order was saved on, with its units counted");
            await Ui.Settle(300);
        }
        finally
        {
            // What the later passes count is left as it was.
            await using var db = await Ui.Db.CreateDbContextAsync();
            await db.TrackedOrders.Where(o => o.OrderRef == "HRNS34").ExecuteDeleteAsync();
            await db.EsiContractItems.Where(i => i.TypeId == item || i.TypeId == other).ExecuteDeleteAsync();
            await db.EsiContracts.Where(c => c.OwnerId == pilot).ExecuteDeleteAsync();
            await db.Characters.Where(c => c.Id == pilot).ExecuteDeleteAsync();
        }
    }
}
