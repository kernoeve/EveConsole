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

// ── Buying minerals as ore (RefineBuyPlanner) ───────────────────────────────
// Tritanium 34 at 4 ISK, Pyerite 35 at 8, Mexallon 36 at 60, each 0.01 m³. Ore A (900) gives
// mostly Tritanium, ore B (901) Tritanium and a lot of Mexallon, compressed gas (902) gives gas
// 903. Ore batches are 100 units at 0.001 m³ a unit.
{
    void Plan(string name, bool ok, string got)
    {
        if (!ok) throw new Exception($"{name}: got {got}");
        checks++;
    }
    string Show(RefineBuyPlanner.Plan p) =>
        string.Join(" ", p.Picks.Select(x => $"{x.TypeId}x{x.Units}")) + " | direct "
        + string.Join(" ", p.Direct.Select(d => $"{d.Key}:{d.Value}"));

    var prices  = new Dictionary<int, double> { [34] = 4, [35] = 8, [36] = 60, [903] = 1000 };
    var volumes = new Dictionary<int, double> { [34] = 0.01, [35] = 0.01, [36] = 0.01, [903] = 5 };
    RefineBuyPlanner.Source Ore(int id, double price, params (int, double)[] outs) => new(id, 100, outs, price, 0.001);
    var oreA = Ore(900, 20, (34, 360), (35, 40));
    var oreB = Ore(901, 20, (34, 120), (36, 30));
    var gas  = new RefineBuyPlanner.Source(902, 1, [(903, 0.95)], 1040, 0.5);

    // No haul, ore priced at what it refines into: not worth the trouble, the mineral is bought.
    var parity = Ore(904, 14.5, (34, 362.52));
    var p0 = RefineBuyPlanner.Choose(new Dictionary<int, long> { [34] = 100_000 }, [parity], prices, volumes, 0, 0.5);
    Plan("refine: at price parity with no haul, buy the mineral", p0.Picks.Count == 0 && p0.Direct[34] == 100_000, Show(p0));

    // A long haul (1,000 ISK/m³) makes Tritanium cost 14 delivered; the same ore wins outright.
    var p1 = RefineBuyPlanner.Choose(new Dictionary<int, long> { [34] = 100_000 }, [parity], prices, volumes, 1000, 0.5);
    Plan("refine: a long haul favours the compressed ore, whole batches",
        p1.Picks.Count == 1 && p1.Picks[0].Units == 27_600 && !p1.Direct.ContainsKey(34) && p1.Picks[0].Gives[34] >= 100_000,
        Show(p1));

    // One need: the ore that is mostly Tritanium beats the one that is mostly Mexallon at a 50%
    // leftover credit, though at full credit the Mexallon ore's by-product would pay for it.
    var tritOnly = new Dictionary<int, long> { [34] = 100_000 };
    var p2 = RefineBuyPlanner.Choose(tritOnly, [oreA, oreB], prices, volumes, 1000, 0.5);
    Plan("refine: one need, favour the ore that is mostly it", p2.Picks.Count == 1 && p2.Picks[0].TypeId == 900, Show(p2));
    var p3 = RefineBuyPlanner.Choose(tritOnly, [oreA, oreB], prices, volumes, 1000, 1.0);
    Plan("refine: at full leftover credit only the price matters", p3.Picks.Count == 1 && p3.Picks[0].TypeId == 901, Show(p3));

    // Two needs in ore B's proportion: B alone is cheaper than A for the Tritanium plus B for the
    // Mexallon, the case that picking one need at a time gets wrong.
    var both = RefineBuyPlanner.Choose(new Dictionary<int, long> { [34] = 12_000, [36] = 3_000 },
        [oreA, oreB], prices, volumes, 1000, 0.5);
    Plan("refine: an ore giving both needs wins over one ore per need",
        both.Picks.Count == 1 && both.Picks[0].TypeId == 901 && both.Direct.Count == 0, Show(both));
    Plan("refine: what a pick gives beyond the needs is its leftover",
        both.Picks[0].Leftover.Values.All(v => v < 200), string.Join(",", both.Picks[0].Leftover));

    // Gas: compressed loses 5%, so a little more is bought than the gas needed.
    var g = RefineBuyPlanner.Choose(new Dictionary<int, long> { [903] = 1_000 }, [gas], prices, volumes, 1000, 0.5);
    Plan("decompress: 5% more compressed gas than the gas needed",
        g.Picks.Count == 1 && g.Picks[0].Units == 1_053 && g.Picks[0].Gives[903] >= 1_000, Show(g));

    // Pyerite wanted, Tritanium in surplus. Ore T (906) is mostly Tritanium and cheap per Pyerite
    // only while its Tritanium earns credit; ore P (907) is mostly Pyerite. With Tritanium worth
    // nothing to us, the Pyerite ore wins.
    var oreT = Ore(906, 9, (34, 800), (35, 100));
    var oreP = Ore(907, 13, (34, 100), (35, 150));
    var pyeOnly = new Dictionary<int, long> { [35] = 30_000 };
    var pt = RefineBuyPlanner.Choose(pyeOnly, [oreT, oreP], prices, volumes, 1000, 0.5);
    Plan("refine: with Tritanium credited, the Tritanium ore is cheaper per Pyerite",
        pt.Picks.Count == 1 && pt.Picks[0].TypeId == 906, Show(pt));
    var ps = RefineBuyPlanner.Choose(pyeOnly, [oreT, oreP], prices, volumes, 1000, 0.5, new HashSet<int> { 34 });
    Plan("refine: Tritanium in surplus earns no credit, so the Pyerite ore wins",
        ps.Picks.Count == 1 && ps.Picks[0].TypeId == 907, Show(ps));

    // Ore R (908) is cheap only for a by-product (909) listed at 2,500 with nobody buying it.
    // Credited at what it would SELL for, the buy orders, it counts for nothing and the Pyerite ore
    // wins; credited at the sell price it would have won.
    var oreR = Ore(908, 14, (34, 750), (35, 150), (909, 10));
    var listed = new Dictionary<int, double>(prices) { [909] = 2_500 };
    var bids   = new Dictionary<int, double> { [34] = 3.9, [35] = 7.9, [36] = 59 };   // no bid on 909
    var pr = RefineBuyPlanner.Choose(pyeOnly, [oreR, oreP], listed, volumes, 1000, 0.5, new HashSet<int> { 34 });
    Plan("refine: credited at the asking price, the by-product carries the ore", pr.Picks.Count == 1 && pr.Picks[0].TypeId == 908, Show(pr));
    var pb = RefineBuyPlanner.Choose(pyeOnly, [oreR, oreP], listed, volumes, 1000, 0.5, new HashSet<int> { 34 }, bids);
    Plan("refine: a by-product nobody buys counts for nothing", pb.Picks.Count == 1 && pb.Picks[0].TypeId == 907, Show(pb));

    // No haul cost entered: compressed is always taken. At parity with no haul the mineral would
    // be bought (p0); with directLast the ore is taken anyway, and a need no source yields (36
    // here) is still bought as it is.
    var dl = RefineBuyPlanner.Choose(new Dictionary<int, long> { [34] = 100_000, [36] = 500 }, [parity], prices, volumes,
        0, 0.5, directLast: true);
    Plan("refine: no haul cost entered, compressed always wins",
        dl.Picks.Count == 1 && dl.Picks[0].TypeId == 904 && !dl.Direct.ContainsKey(34), Show(dl));
    Plan("refine: no haul cost entered, a need nothing yields is still bought", dl.Direct.GetValueOrDefault(36) == 500, Show(dl));

    // A need with no market price is left alone.
    var np = RefineBuyPlanner.Choose(new Dictionary<int, long> { [99] = 10 }, [Ore(905, 1, (99, 100))], prices, volumes, 1000, 0.5);
    Plan("refine: an unpriced need stays a plain purchase", np.Picks.Count == 0 && np.Direct[99] == 10, Show(np));
}

Console.WriteLine($"PASS: {checks} buy-list checks");
