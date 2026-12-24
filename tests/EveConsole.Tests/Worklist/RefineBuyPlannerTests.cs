using EveConsole.Services.Worklist;
using static EveConsole.Tests.Expect;

namespace EveConsole.Tests.Worklist;

/// <summary>
/// Buying minerals as ore. Tritanium 34 at 4 ISK, Pyerite 35 at 8, Mexallon 36 at 60, each 0.01 m³. Ore A (900)
/// gives mostly Tritanium, ore B (901) Tritanium and a lot of Mexallon, compressed gas (902) gives gas 903. Ore
/// batches are 100 units at 0.001 m³ a unit.
/// </summary>
public class RefineBuyPlannerTests
{
    private static readonly Dictionary<int, double> Prices  = new() { [34] = 4, [35] = 8, [36] = 60, [903] = 1000 };
    private static readonly Dictionary<int, double> Volumes = new() { [34] = 0.01, [35] = 0.01, [36] = 0.01, [903] = 5 };

    private static readonly RefineBuyPlanner.Source OreA   = Ore(900, 20, (34, 360), (35, 40));
    private static readonly RefineBuyPlanner.Source OreB   = Ore(901, 20, (34, 120), (36, 30));
    private static readonly RefineBuyPlanner.Source Gas    = new(902, 1, [(903, 0.95)], 1040, 0.5);
    private static readonly RefineBuyPlanner.Source Parity = Ore(904, 14.5, (34, 362.52));   // priced at what it refines into
    private static readonly RefineBuyPlanner.Source OreP   = Ore(907, 13, (34, 100), (35, 150));

    private static readonly Dictionary<int, long> TritOnly = new() { [34] = 100_000 };
    private static readonly Dictionary<int, long> PyeOnly  = new() { [35] = 30_000 };

    private static RefineBuyPlanner.Source Ore(int id, double price, params (int, double)[] outs) => new(id, 100, outs, price, 0.001);

    private static string Show(RefineBuyPlanner.Plan p) =>
        string.Join(" ", p.Picks.Select(x => $"{x.TypeId}x{x.Units}")) + " | direct "
        + string.Join(" ", p.Direct.Select(d => $"{d.Key}:{d.Value}"));

    [Fact]
    public void At_price_parity_with_no_haul_the_mineral_is_bought()
    {
        // No haul, ore priced at what it refines into: not worth the trouble, the mineral is bought.
        var p0 = RefineBuyPlanner.Choose(new Dictionary<int, long> { [34] = 100_000 }, [Parity], Prices, Volumes, 0, 0.5);
        Check("refine: at price parity with no haul, buy the mineral", p0.Picks.Count == 0 && p0.Direct[34] == 100_000, Show(p0));
    }

    [Fact]
    public void A_long_haul_favours_compressed_ore()
    {
        // A long haul (1,000 ISK/m³) makes Tritanium cost 14 delivered; the same ore wins outright.
        var p1 = RefineBuyPlanner.Choose(new Dictionary<int, long> { [34] = 100_000 }, [Parity], Prices, Volumes, 1000, 0.5);
        Check("refine: a long haul favours the compressed ore, whole batches",
            p1.Picks.Count == 1 && p1.Picks[0].Units == 27_600 && !p1.Direct.ContainsKey(34) && p1.Picks[0].Gives[34] >= 100_000,
            Show(p1));
    }

    [Fact]
    public void One_need_is_met_by_the_ore_that_is_mostly_it()
    {
        // One need: the ore that is mostly Tritanium beats the one that is mostly Mexallon at a 50%
        // leftover credit, though at full credit the Mexallon ore's by-product would pay for it.
        var p2 = RefineBuyPlanner.Choose(TritOnly, [OreA, OreB], Prices, Volumes, 1000, 0.5);
        Check("refine: one need, favour the ore that is mostly it", p2.Picks.Count == 1 && p2.Picks[0].TypeId == 900, Show(p2));
        var p3 = RefineBuyPlanner.Choose(TritOnly, [OreA, OreB], Prices, Volumes, 1000, 1.0);
        Check("refine: at full leftover credit only the price matters", p3.Picks.Count == 1 && p3.Picks[0].TypeId == 901, Show(p3));
    }

    [Fact]
    public void Two_needs_are_met_by_the_ore_that_gives_both()
    {
        // Two needs in ore B's proportion: B alone is cheaper than A for the Tritanium plus B for the
        // Mexallon, the case that picking one need at a time gets wrong.
        var both = RefineBuyPlanner.Choose(new Dictionary<int, long> { [34] = 12_000, [36] = 3_000 },
            [OreA, OreB], Prices, Volumes, 1000, 0.5);
        Check("refine: an ore giving both needs wins over one ore per need",
            both.Picks.Count == 1 && both.Picks[0].TypeId == 901 && both.Direct.Count == 0, Show(both));
        Check("refine: what a pick gives beyond the needs is its leftover",
            both.Picks[0].Leftover.Values.All(v => v < 200), string.Join(",", both.Picks[0].Leftover));
    }

    [Fact]
    public void Compressed_gas_is_bought_with_its_loss_added()
    {
        // Gas: compressed loses 5%, so a little more is bought than the gas needed.
        var g = RefineBuyPlanner.Choose(new Dictionary<int, long> { [903] = 1_000 }, [Gas], Prices, Volumes, 1000, 0.5);
        Check("decompress: 5% more compressed gas than the gas needed",
            g.Picks.Count == 1 && g.Picks[0].Units == 1_053 && g.Picks[0].Gives[903] >= 1_000, Show(g));
    }

    [Fact]
    public void A_surplus_mineral_earns_an_ore_no_credit()
    {
        // Pyerite wanted, Tritanium in surplus. Ore T (906) is mostly Tritanium and cheap per Pyerite
        // only while its Tritanium earns credit; ore P (907) is mostly Pyerite. With Tritanium worth
        // nothing to us, the Pyerite ore wins.
        var oreT = Ore(906, 9, (34, 800), (35, 100));
        var pt = RefineBuyPlanner.Choose(PyeOnly, [oreT, OreP], Prices, Volumes, 1000, 0.5);
        Check("refine: with Tritanium credited, the Tritanium ore is cheaper per Pyerite",
            pt.Picks.Count == 1 && pt.Picks[0].TypeId == 906, Show(pt));
        var ps = RefineBuyPlanner.Choose(PyeOnly, [oreT, OreP], Prices, Volumes, 1000, 0.5, new HashSet<int> { 34 });
        Check("refine: Tritanium in surplus earns no credit, so the Pyerite ore wins",
            ps.Picks.Count == 1 && ps.Picks[0].TypeId == 907, Show(ps));
    }

    [Fact]
    public void A_by_product_nobody_buys_counts_for_nothing()
    {
        // Ore R (908) is cheap only for a by-product (909) listed at 2,500 with nobody buying it.
        // Credited at what it would SELL for, the buy orders, it counts for nothing and the Pyerite ore
        // wins; credited at the sell price it would have won.
        var oreR = Ore(908, 14, (34, 750), (35, 150), (909, 10));
        var listed = new Dictionary<int, double>(Prices) { [909] = 2_500 };
        var bids   = new Dictionary<int, double> { [34] = 3.9, [35] = 7.9, [36] = 59 };   // no bid on 909
        var pr = RefineBuyPlanner.Choose(PyeOnly, [oreR, OreP], listed, Volumes, 1000, 0.5, new HashSet<int> { 34 });
        Check("refine: credited at the asking price, the by-product carries the ore", pr.Picks.Count == 1 && pr.Picks[0].TypeId == 908, Show(pr));
        var pb = RefineBuyPlanner.Choose(PyeOnly, [oreR, OreP], listed, Volumes, 1000, 0.5, new HashSet<int> { 34 }, bids);
        Check("refine: a by-product nobody buys counts for nothing", pb.Picks.Count == 1 && pb.Picks[0].TypeId == 907, Show(pb));
    }

    [Fact]
    public void With_no_haul_cost_entered_compressed_always_wins()
    {
        // No haul cost entered: compressed is always taken. At parity with no haul the mineral would
        // be bought (p0); with directLast the ore is taken anyway, and a need no source yields (36
        // here) is still bought as it is.
        var dl = RefineBuyPlanner.Choose(new Dictionary<int, long> { [34] = 100_000, [36] = 500 }, [Parity], Prices, Volumes,
            0, 0.5, directLast: true);
        Check("refine: no haul cost entered, compressed always wins",
            dl.Picks.Count == 1 && dl.Picks[0].TypeId == 904 && !dl.Direct.ContainsKey(34), Show(dl));
        Check("refine: no haul cost entered, a need nothing yields is still bought", dl.Direct.GetValueOrDefault(36) == 500, Show(dl));
    }

    [Fact]
    public void An_unpriced_need_stays_a_plain_purchase()
    {
        // A need with no market price is left alone.
        var np = RefineBuyPlanner.Choose(new Dictionary<int, long> { [99] = 10 }, [Ore(905, 1, (99, 100))], Prices, Volumes, 1000, 0.5);
        Check("refine: an unpriced need stays a plain purchase", np.Picks.Count == 0 && np.Direct[99] == 10, Show(np));
    }
}
