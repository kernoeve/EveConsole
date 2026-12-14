using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// Order and sale labels (OrderLabelService): the list the picker offers, labels set, added and
/// removed on orders and on sales, a spelling already in use winning, and a label on either side
/// of a contract carried to the other.
/// </summary>
internal static class OrderLabelChecks
{
    private const int A = 71_001, B = 71_002, C = 71_003, Loose = 71_004;
    private const int ContractOne = 81_000_001, ContractTwo = 81_000_002;

    public static async Task RunAsync(World world)
    {
        await world.ClearAsync("OrderLabels", "SaleLabels");
        var labels = world.Get<OrderLabelService>();
        static (string, long) Sale(long id, string kind = "Contract") => (kind, id);

        await world.WithAsync(db =>
        {
            // Orders A and B are delivered by one contract; C by that one and a second; Loose by none.
            TrackedOrder Order(int id, params int[] contracts) => new()
            {
                Id = id, TypeId = 34, Units = 1, Buyer = $"Buyer {id}", Status = "pending", CreatedAt = DateTimeOffset.UtcNow,
                LinkedContracts = OrderContractLinks.Format(contracts.Select(c => new ContractLink(c, null))),
                LinkedContractId = contracts.Length > 0 ? contracts[0] : null,
            };
            db.TrackedOrders.AddRange(Order(A, ContractOne), Order(B, ContractOne), Order(C, ContractTwo, ContractOne), Order(Loose));
            db.Stores.Add(new Store { Id = 71_001, Name = "Label Shop", OrderLabels = "Shop Tag, , shop tag,Second" });
        });
        Task<Dictionary<int, List<string>>> OnOrders() => labels.ForOrdersAsync([A, B, C, Loose]);
        Task<Dictionary<(string, long), List<string>>> OnSales() => labels.ForSalesAsync([Sale(ContractOne), Sale(ContractTwo), Sale(5, "Market")]);
        static string Show<TKey>(Dictionary<TKey, List<string>> d) where TKey : notnull =>
            string.Join("; ", d.OrderBy(kv => kv.Key.ToString()).Select(kv => $"{kv.Key}={string.Join("|", kv.Value)}"));

        try
        {
            Check("split: commas, blanks and case-only repeats", OrderLabelService.Split(" a, ,A ,b,, c ").SequenceEqual(["a", "b", "c"]));
            Equal("clean: a comma can never be in a label", "x y", OrderLabelService.Clean(" x,y "));
            Check("picker: a shop's labels before any order has one", (await labels.AllAsync()).SequenceEqual(["Second", "Shop Tag"]));
            Check("nothing asked, nothing read", (await labels.ForOrdersAsync([])).Count == 0 && (await labels.ForSalesAsync([])).Count == 0);

            // Added to an order on a contract: the contract's sale and its other orders have it too.
            await labels.AddAsync([A], "Capital Program");
            var on = await OnOrders();
            Check("add: the order, and every order on its contract", Show(on) == $"{A}=Capital Program; {B}=Capital Program; {C}=Capital Program", Show(on));
            Check("add: the contract's sale", Show(await OnSales()) == "(Contract, 81000001)=Capital Program", Show(await OnSales()));

            await labels.AddAsync([Loose, A], "capital program");
            Check("add: the spelling in use wins, once each", Show(await OnOrders()).Split("Capital Program").Length == 5 && !Show(await OnOrders()).Contains("capital program", StringComparison.Ordinal),
                  Show(await OnOrders()));
            await labels.AddAsync([A], " , ");
            await labels.AddAsync([], "Ignored");
            Check("add: nothing to add, nothing added", !(await labels.AllAsync()).Contains("Ignored"));

            // A label put on the second contract's sale reaches the order it delivers, and only that.
            await labels.AddToSalesAsync([Sale(ContractTwo), Sale(ContractTwo), Sale(5, "Market")], "Rush");
            on = await OnOrders();
            Check("sale: added to a contract, its orders have it", on[C].Contains("Rush") && !on[A].Contains("Rush") && !on[Loose].Contains("Rush"), Show(on));
            Check("sale: and a market sale has it, alone", (await OnSales())[Sale(5, "Market")].SequenceEqual(["Rush"]));
            await labels.AddToSalesAsync([Sale(ContractTwo)], "rush");
            Check("sale: added again, still once", (await OnSales())[Sale(ContractTwo)].Count(l => l.Equals("rush", StringComparison.OrdinalIgnoreCase)) == 1);
            await labels.AddToSalesAsync([], "Nothing");
            await labels.RemoveFromSalesAsync([Sale(ContractTwo)], "");

            await labels.RemoveFromSalesAsync([Sale(ContractTwo), Sale(5, "Market")], "Rush");
            Check("sale: taken off, off its orders too", !(await OnOrders())[C].Contains("Rush") && !(await OnSales()).ContainsKey(Sale(5, "Market")));

            // Set on one order: what it gained and lost travels, not the whole set.
            await labels.AddToSalesAsync([Sale(ContractTwo)], "Second Only");
            await labels.SetAsync(B, ["Hauled", "Capital Program", "hauled", " "]);
            on = await OnOrders();
            Check("set: the new label reaches the contract's orders", on[A].Contains("Hauled") && on[C].Contains("Hauled"), Show(on));
            // C is on the second contract as well; what that contract carries B never showed, and keeps.
            Check("set: a label the box never showed is kept", on[C].Contains("Second Only") && !on[B].Contains("Second Only")
                                                               && (await OnSales())[Sale(ContractTwo)].Contains("Second Only"), Show(on));
            await labels.SetAsync(B, ["Hauled"]);
            on = await OnOrders();
            Check("set: one dropped is dropped across the contract", !on[A].Contains("Capital Program") && !on[C].Contains("Capital Program") && on[Loose].Contains("Capital Program"), Show(on));
            Check("set: and off the sale", !(await OnSales())[Sale(ContractOne)].Contains("Capital Program"));
            await labels.SetAsync(Loose, ["Solo"]);
            Check("set: an order on no contract", (await OnOrders())[Loose].SequenceEqual(["Solo"]));

            await labels.RemoveAsync([C], "Hauled");
            on = await OnOrders();
            Check("remove: off the order, its contracts and their orders", !on.GetValueOrDefault(A, []).Contains("Hauled") && !on.GetValueOrDefault(C, []).Contains("Hauled"), Show(on));
            await labels.RemoveAsync([C], "  ");
            await labels.RemoveAsync([], "Solo");

            Check("filter: orders with a label", (await labels.OrdersWithAsync(" Solo ")).SetEquals([Loose]));
            Check("filter: orders with any label", (await labels.OrdersWithAsync(null)).Contains(Loose));

            // Labels put on one side by hand, before the link: the sync joins the two halves.
            await world.ClearAsync("OrderLabels", "SaleLabels");
            await world.WithAsync(db =>
            {
                db.OrderLabels.Add(new OrderLabel { OrderId = A, Label = "From Order" });
                db.SaleLabels.Add(new SaleLabel { Kind = "Contract", SaleId = ContractTwo, Label = "From Sale" });
            });
            await labels.SyncByContractAsync();
            on = await OnOrders();
            Check("sync: an order's label to its contract's orders and sale", on[B].Contains("From Order") && on[C].Contains("From Order")
                                                                              && (await OnSales())[Sale(ContractOne)].Contains("From Order"), Show(on));
            Check("sync: a sale's label to its orders", on[C].Contains("From Sale") && !on[A].Contains("From Sale"), Show(on));
            await labels.SyncByContractAsync();
            Check("sync: twice is once", (await OnOrders())[C].Count == 2, Show(await OnOrders()));

            await using (var db = await world.Db.CreateDbContextAsync())
            {
                await labels.ApplyStoreLabelsAsync(db, "Shop Tag, Second", [Loose]);
                await labels.ApplyStoreLabelsAsync(db, null, [Loose]);
            }
            Check("shop: its labels on a new order", (await OnOrders())[Loose].SequenceEqual(["Second", "Shop Tag"]));
            Check("picker: orders, sales and shops in one list", (await labels.AllAsync()).SequenceEqual(["From Order", "From Sale", "Second", "Shop Tag"]),
                  string.Join("|", await labels.AllAsync()));
        }
        finally
        {
            await world.ClearAsync("OrderLabels", "SaleLabels");
            await world.WithAsync(db =>
            {
                db.TrackedOrders.RemoveRange(db.TrackedOrders.Where(o => o.Id >= A && o.Id <= Loose));
                db.Stores.RemoveRange(db.Stores.Where(s => s.Id == 71_001));
            });
        }
    }
}
