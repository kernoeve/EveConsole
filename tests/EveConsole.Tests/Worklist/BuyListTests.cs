using System.Globalization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using EveConsole.ViewModels;

namespace EveConsole.Tests.Worklist;

/// <summary>The text the Worklist and the inventory levels copy out for a multibuy.</summary>
public class BuyListTests
{
    private readonly WorklistRowVm _trit = Row(34, "Tritanium", 150_000);
    private readonly WorklistRowVm _moreTrit = Row(34, "Tritanium", 42_000, station: 2);
    private readonly WorklistRowVm _pyerite = Row(35, "Pyerite", 8_500);

    [Fact]
    public void Stations_are_added_together_and_items_sorted()
    {
        CheckBuy("empty", "", []);
        CheckBuy("combine stations and sort names",
            "Pyerite\t8500" + Environment.NewLine + "Tritanium\t192000", [_trit, _pyerite, _moreTrit]);
        CheckBuy("use only supplied filtered rows", "Tritanium\t150000", [_trit]);
    }

    [Fact]
    public void Only_purchases_are_listed_and_counted_once()
    {
        CheckBuy("skip non-purchases and invalid quantities", "", [
            Row(34, "Tritanium", 12, kind: WorklistKind.Haul),
            Row(34, "Tritanium", 12, kind: WorklistKind.Job),
            Row(34, "Tritanium", 0), Row(34, "Tritanium", -1),
            Row(0, "Unknown", 1), Row(34, " ", 1)
        ]);
        CheckBuy("skip blueprint runs including reaction formulas", "", [
            Row(100, "Blueprint", 20, tag: "BPO/BPC"),
            Row(101, "Formula", 20, tag: "BPO/BPC"),
            Row(102, "Copy", 20, print: PrintKind.Copy)
        ]);
        Assert.NotEmpty(_trit.Children);
        CheckBuy("expanded details do not double count", "Tritanium\t150000", [_trit, .. _trit.Children]);
        CheckBuy("64-bit totals", "Tritanium\t4294967294",
            [Row(34, "Tritanium", int.MaxValue), Row(34, "Tritanium", int.MaxValue)]);
    }

    [Fact]
    public void Price_changes_on_placed_orders_are_left_out()
    {
        // A price change on an order already placed — raising an outbid bid — is not a purchase.
        CheckBuy("price updates on existing orders are left out", "Pyerite\t8500", [
            _pyerite,
            new(new WorklistItem
            {
                Key = "outbid:34:1", Source = "outbid", Title = "Tritanium — raise bid",
                TypeId = 34, TypeName = "Tritanium", Kind = WorklistKind.Buy, Detail = "Outbid."
            }, 0)
        ]);
    }

    [Fact]
    public void An_inventory_group_lists_what_it_lacks()
    {
        CheckInv("inventory: empty", "", []);
        CheckInv("inventory: only what is short, by how much, sorted by name",
            "Isogen\t250" + Environment.NewLine + "Tritanium\t4000",
            [Inv(34, "Tritanium", 10_000, 6_000), Inv(37, "Isogen", 1_000, 750), Inv(35, "Pyerite", 500, 900)]);
        CheckInv("inventory: at target exactly is not short", "", [Inv(34, "Tritanium", 500, 500)]);
        CheckInv("inventory: the group multiplier raises the target", "Tritanium\t1500",
            [Inv(34, "Tritanium", 1_000, 500, multiplier: 2)]);
        CheckInv("inventory: what is already on order counts", "Tritanium\t100",
            [Inv(34, "Tritanium", 1_000, 600, onOrder: 300)]);
        CheckInv("inventory: blueprints (copy runs) are left out", "",
            [Inv(691, "Rifter Blueprint", 10, 0, blueprint: true)]);
        // A collection hands over every group's items: the same item short in two groups is one line.
        CheckInv("inventory collection: shortfalls of one item across groups add up", "Tritanium\t700",
            [Inv(34, "Tritanium", 1_000, 600), Inv(34, "Tritanium", 500, 200), Inv(34, "Tritanium", 100, 400)]);
    }

    [Fact]
    public void Quantities_are_written_the_same_in_every_language()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            CheckBuy("culture-independent multibuy text", "Tritanium\t150000", [_trit]);
            CheckInv("inventory: culture-independent quantities", "Tritanium\t150000", [Inv(34, "Tritanium", 150_000, 0)]);
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    private static void CheckBuy(string what, string expected, IEnumerable<WorklistRowVm> rows) =>
        Expect.Same(WorklistViewModel.FormatBuyList(rows), expected, what);

    private static void CheckInv(string what, string expected, IEnumerable<InvItemRow> items) =>
        Expect.Same(InvGroupRow.FormatShoppingList(items), expected, what);

    private static WorklistRowVm Row(int typeId, string name, long quantity, long station = 1,
        WorklistKind kind = WorklistKind.Buy, string? tag = null, PrintKind print = PrintKind.None) =>
        new(new WorklistItem
        {
            Key = $"buy:{station}:{typeId}", Source = "check", Title = name,
            TypeId = typeId, TypeName = name, Quantity = quantity, LocationId = station,
            Kind = kind, TitleTag = tag, Print = print, Detail = "Required for production."
        }, 0);

    private static InvItemRow Inv(int typeId, string name, int target, long have, int multiplier = 1, bool blueprint = false,
        long onOrder = 0)
    {
        var row = new InvItemRow(
            new InvLevelItem { Id = typeId, GroupId = 1, TypeId = typeId, TargetQuantity = target },
            new InvTypeMeta(name, 0.01, null, null, blueprint, blueprint ? PrintKind.Copy : PrintKind.None),
            null!, () => Task.CompletedTask, multiplier);
        row.UpdateAvailable(new InvAvailability(have, 0, onOrder));
        return row;
    }
}
