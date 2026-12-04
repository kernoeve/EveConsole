using System.Globalization;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using EveConsole.ViewModels;

DbEngine.Pin(DbBackend.Sqlite);

var checks = 0;
void Check(string name, string expected, IEnumerable<WorklistRowVm> rows)
{
    var actual = WorklistViewModel.FormatBuyList(rows);
    if (actual != expected)
        throw new Exception($"{name}: expected [{expected}], got [{actual}]");
    checks++;
}

WorklistRowVm Row(int typeId, string name, long quantity, long station = 1,
    WorklistKind kind = WorklistKind.Buy, string? tag = null, PrintKind print = PrintKind.None) =>
    new(new WorklistItem
    {
        Key = $"buy:{station}:{typeId}", Source = "check", Title = name,
        TypeId = typeId, TypeName = name, Quantity = quantity, LocationId = station,
        Kind = kind, TitleTag = tag, Print = print, Detail = "Required for production."
    }, 0);

var trit = Row(34, "Tritanium", 150_000);
var moreTrit = Row(34, "Tritanium", 42_000, station: 2);
var pyerite = Row(35, "Pyerite", 8_500);

Check("empty", "", []);
Check("combine stations and sort names",
    "Pyerite\t8500" + Environment.NewLine + "Tritanium\t192000", [trit, pyerite, moreTrit]);
Check("use only supplied filtered rows", "Tritanium\t150000", [trit]);
Check("skip non-purchases and invalid quantities", "", [
    Row(34, "Tritanium", 12, kind: WorklistKind.Haul),
    Row(34, "Tritanium", 12, kind: WorklistKind.Job),
    Row(34, "Tritanium", 0), Row(34, "Tritanium", -1),
    Row(0, "Unknown", 1), Row(34, " ", 1)
]);
Check("skip blueprint runs including reaction formulas", "", [
    Row(100, "Blueprint", 20, tag: "BPO/BPC"),
    Row(101, "Formula", 20, tag: "BPO/BPC"),
    Row(102, "Copy", 20, print: PrintKind.Copy)
]);
if (trit.Children.Count == 0) throw new Exception("Expanded-row fixture has no children");
Check("expanded details do not double count", "Tritanium\t150000", [trit, .. trit.Children]);
Check("64-bit totals", "Tritanium\t4294967294",
    [Row(34, "Tritanium", int.MaxValue), Row(34, "Tritanium", int.MaxValue)]);

var culture = CultureInfo.CurrentCulture;
try
{
    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
    Check("culture-independent multibuy text", "Tritanium\t150000", [trit]);
}
finally { CultureInfo.CurrentCulture = culture; }

// A price change on an order already placed — raising an outbid bid — is not a purchase.
Check("price updates on existing orders are left out", "Pyerite\t8500", [
    pyerite,
    new(new WorklistItem
    {
        Key = "outbid:34:1", Source = "outbid", Title = "Tritanium — raise bid",
        TypeId = 34, TypeName = "Tritanium", Kind = WorklistKind.Buy, Detail = "Outbid."
    }, 0)
]);

// ── Inventory level groups: what each item lacks to reach its target ───────
void CheckInv(string name, string expected, IEnumerable<InvItemRow> items)
{
    var actual = InvGroupRow.FormatShoppingList(items);
    if (actual != expected)
        throw new Exception($"{name}: expected [{expected}], got [{actual}]");
    checks++;
}

InvItemRow Inv(int typeId, string name, int target, long have, int multiplier = 1, bool blueprint = false,
    long onOrder = 0)
{
    var row = new InvItemRow(
        new EveConsole.Models.InvLevelItem { Id = typeId, GroupId = 1, TypeId = typeId, TargetQuantity = target },
        new InvTypeMeta(name, 0.01, null, null, blueprint, blueprint ? PrintKind.Copy : PrintKind.None),
        null!, () => Task.CompletedTask, multiplier);
    row.UpdateAvailable(new InvAvailability(have, 0, onOrder));
    return row;
}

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
try
{
    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
    CheckInv("inventory: culture-independent quantities", "Tritanium\t150000", [Inv(34, "Tritanium", 150_000, 0)]);
}
finally { CultureInfo.CurrentCulture = culture; }

Console.WriteLine($"PASS: {checks} buy-list checks");
