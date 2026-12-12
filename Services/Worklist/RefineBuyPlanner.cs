namespace EveConsole.Services.Worklist;

/// <summary>
/// Which ore, ice or compressed gas to buy for a set of mineral, ice product and gas shortfalls,
/// and what is still best bought as it is.
///
/// <para>Bought at a hub and hauled a long way, raw Tritanium, Pyerite and Mexallon cost more to
/// move than to buy, and uncompressed gas is ten times the volume of compressed. So each need is
/// priced two ways, both delivered (unit price plus volume times the haul rate): bought as it is,
/// or refined out of something that yields it, at the yields the rest of the worklist assumes
/// (<see cref="MaterialSubstitutionService"/>: 90.63% refining, 95% gas decompression).</para>
///
/// <para><b>The cheapest mix, solved as a whole.</b> Batches of each source and units bought
/// directly are chosen together to cover every need at the least cost (a small linear program).
/// Choosing one need at a time cannot see that an ore giving Tritanium AND Mexallon in the right
/// proportion beats the best Tritanium ore plus the best Mexallon ore; solved together, an ore
/// that answers several needs at once wins whenever it is cheaper overall.</para>
///
/// <para><b>Leftovers count for part of their value</b> (<c>leftoverCredit</c>, 0–1). Ore wanted
/// for its Tritanium also gives Pyerite nobody asked for; at full value the planner would not
/// care how much of a batch is wanted, at none it would pay three times over for a 90% ore
/// against a 30% one. In between it prefers the ore that is mostly what is wanted and pays a
/// little more for it, within reason.</para>
/// </summary>
public static class RefineBuyPlanner
{
    /// <summary>Something that turns into the needed products.</summary>
    /// <param name="PortionSize">Units per batch; a part batch yields nothing.</param>
    /// <param name="Outputs">Units of each product one batch gives, yield already applied.</param>
    /// <param name="UnitPrice">Hub price per unit of the source.</param>
    /// <param name="UnitVolume">m³ per unit of the source.</param>
    public sealed record Source(int TypeId, int PortionSize, IReadOnlyList<(int TypeId, double PerBatch)> Outputs,
                                double UnitPrice, double UnitVolume);

    /// <summary>A source to buy: how many units, what it costs delivered, what it gives.</summary>
    /// <param name="DirectCost">What the needed part of its output would cost bought directly, delivered.</param>
    public sealed record Pick(int TypeId, long Units, double Cost, double DirectCost,
                              IReadOnlyDictionary<int, long> Gives, IReadOnlyDictionary<int, long> Leftover);

    /// <param name="Picks">Sources to buy.</param>
    /// <param name="Direct">Units of each need still best bought as it is.</param>
    /// <param name="Covered">Units of each need the picks cover.</param>
    public sealed record Plan(IReadOnlyList<Pick> Picks, IReadOnlyDictionary<int, long> Direct,
                              IReadOnlyDictionary<int, long> Covered);

    /// <summary>
    /// A source has to beat direct buying by this much to be picked. Prices move a little between
    /// refreshes, and a route that flips with every tick would replace orders already placed.
    /// </summary>
    public const double MinSaving = 0.02;

    /// <summary>What buying a material directly is priced at, times its price, when sources are
    /// always to be taken (<c>directLast</c>): out of reach of any real ore, still finite.</summary>
    private const double DirectLastFactor = 1_000;

    public static Plan Choose(
        IReadOnlyDictionary<int, long> needs,
        IReadOnlyList<Source> sources,
        IReadOnlyDictionary<int, double> prices,
        IReadOnlyDictionary<int, double> volumes,
        double haulPerM3,
        double leftoverCredit,
        IReadOnlySet<int>? worthless = null,
        IReadOnlyDictionary<int, double>? salePrices = null,
        bool directLast = false)
    {
        haulPerM3      = Math.Max(0, haulPerM3);
        leftoverCredit = Math.Clamp(leftoverCredit, 0, 1);

        double Delivered(int typeId) =>
            prices.GetValueOrDefault(typeId) + haulPerM3 * volumes.GetValueOrDefault(typeId);

        // ⚠️ Leftover we already hold more of than the plan uses is worth nothing to us. With
        // Tritanium in surplus, a Tritanium-heavy ore bought for its Pyerite was credited half the
        // value of Tritanium nobody will use, and won over the Pyerite-heavy ores on that alone.
        double Credit(int typeId) => worthless?.Contains(typeId) == true ? 0 : leftoverCredit;

        // ⚠️ And at what it would SELL for — the buy orders — not what it costs to buy. Flawed
        // Crystalline Raspite had five sell orders at 2,485 and no buy orders at all; credited at
        // half that sell price it made Raspite look like the cheapest Pyerite there is. Without a
        // buy order nothing can be had for it, and it counts for nothing.
        double Sale(int typeId) => salePrices is null
            ? prices.GetValueOrDefault(typeId)
            : salePrices.GetValueOrDefault(typeId);

        // Only needs that can be bought directly are planned: without a price there is nothing to
        // weigh a source against, and those stay plain purchases.
        var needIds = needs
            .Where(n => n.Value > 0 && prices.GetValueOrDefault(n.Key) > 0)
            .Select(n => n.Key).OrderBy(t => t).ToList();
        var rowOf = needIds.Select((t, i) => (t, i)).ToDictionary(x => x.t, x => x.i);

        var usable = sources
            .Where(s => s.UnitPrice > 0 && s.PortionSize > 0
                     && s.Outputs.Any(o => o.PerBatch > 0 && rowOf.ContainsKey(o.TypeId)))
            .GroupBy(s => s.TypeId).Select(g => g.First())
            .ToList();

        var batches = new Dictionary<int, double>();
        if (needIds.Count > 0 && usable.Count > 0)
        {
            // One variable per source (batches) and one per need (units bought directly), each
            // costed delivered, less the leftover credit on everything it gives. Crediting ALL
            // output rather than only the excess differs by a constant (the needs' own value), so
            // it picks the same mix and keeps the problem linear.
            //
            // ⚠️ A source whose credit exceeds its price would be "worth" buying without limit;
            // floored just above zero it is bought only as far as the needs go.
            int m = needIds.Count, n = usable.Count + m;
            var a = new double[n][];
            var c = new double[n];
            for (var j = 0; j < usable.Count; j++)
            {
                var s = usable[j];
                a[j] = new double[m];
                double credit = 0;
                foreach (var (typeId, per) in s.Outputs)
                {
                    if (per <= 0) continue;
                    if (rowOf.TryGetValue(typeId, out var i)) a[j][i] += per;
                    credit += per * Sale(typeId) * Credit(typeId);
                }
                var cost = s.PortionSize * (s.UnitPrice + haulPerM3 * s.UnitVolume) * (1 + MinSaving);
                c[j] = Math.Max(cost - credit, cost * 1e-6);
            }
            for (var i = 0; i < m; i++)
            {
                var j = usable.Count + i;
                a[j] = new double[m];
                a[j][i] = 1;
                var d = Delivered(needIds[i]);
                c[j] = Math.Max(d - Credit(needIds[i]) * Sale(needIds[i]), d * 1e-6);

                // With no haul cost known the sources are always taken: buying the material itself
                // is priced far out of reach, left for a need no source yields.
                if (directLast) c[j] = d * DirectLastFactor;
            }

            var x = MinCover(a, c, needIds.Select(t => (double)needs[t]).ToArray());
            for (var j = 0; j < usable.Count; j++)
                if (x[j] > 1e-7) batches[usable[j].TypeId] = x[j];
        }

        // Whole batches, rounded up: a part batch yields nothing.
        var picks   = new List<Pick>();
        var covered = new Dictionary<int, long>();
        var byId    = usable.ToDictionary(s => s.TypeId);
        foreach (var (typeId, b) in batches.OrderBy(kv => kv.Key))
        {
            var s     = byId[typeId];
            var whole = (long)Math.Ceiling(b - 1e-9);
            if (whole <= 0) continue;

            var gives = s.Outputs.Where(o => o.PerBatch > 0)
                .ToDictionary(o => o.TypeId, o => (long)Math.Floor(whole * o.PerBatch));
            var units = whole * s.PortionSize;
            picks.Add(new Pick(typeId, units, units * (s.UnitPrice + haulPerM3 * s.UnitVolume), 0, gives,
                               new Dictionary<int, long>()));
            foreach (var (t, n) in gives)
                if (needs.ContainsKey(t)) covered[t] = covered.GetValueOrDefault(t) + n;
        }

        // What each pick gives that is needed, shared out in pick order, and what is over.
        var unmet = needs.ToDictionary(n => n.Key, n => n.Value);
        for (var i = 0; i < picks.Count; i++)
        {
            var p = picks[i];
            double direct = 0;
            var over = new Dictionary<int, long>();
            foreach (var (t, n) in p.Gives)
            {
                var take = Math.Min(n, unmet.GetValueOrDefault(t));
                if (take > 0) { unmet[t] -= take; direct += take * Delivered(t); }
                if (n - take > 0) over[t] = n - take;
            }
            picks[i] = p with { DirectCost = direct, Leftover = over };
        }

        var directBuy = needs
            .Where(n => n.Value > 0)
            .Select(n => (n.Key, Units: Math.Max(0, n.Value - covered.GetValueOrDefault(n.Key))))
            .Where(x => x.Units > 0)
            .ToDictionary(x => x.Key, x => x.Units);

        return new Plan(picks, directBuy, covered);
    }

    /// <summary>
    /// The cheapest x ≥ 0 with Σⱼ a[j][i]·x[j] ≥ b[i] for every i, at cost Σⱼ c[j]·x[j] (every
    /// c[j] &gt; 0, every a ≥ 0, and a unit column for each i, so it is always feasible).
    ///
    /// <para>Solved through its dual, max b·y with a[j]·y ≤ c[j] and y ≥ 0: y = 0 is a feasible
    /// start, so a plain tableau simplex with slack variables needs no first phase. The cheapest x
    /// is then read off the objective row under the slacks. Bland's rule picks the pivots, which
    /// cannot cycle; the problems here are a few dozen rows by a hundred or so columns.</para>
    /// </summary>
    internal static double[] MinCover(double[][] a, double[] c, double[] b)
    {
        int n = a.Length, m = b.Length, cols = m + n;
        const double Eps = 1e-10;

        // Scaled to order one, so the tolerances mean the same at a thousand units as at ten
        // million. x scales with b; c only scales the objective.
        var bScale = Math.Max(1, b.Max());
        var cScale = Math.Max(1e-12, c.Max());

        var t = new double[n][];
        for (var j = 0; j < n; j++)
        {
            t[j] = new double[cols + 1];
            for (var i = 0; i < m; i++) t[j][i] = a[j][i];
            t[j][m + j] = 1;
            t[j][cols]  = c[j] / cScale;
        }
        var z = new double[cols + 1];
        for (var i = 0; i < m; i++) z[i] = -b[i] / bScale;

        var basis = Enumerable.Range(m, n).ToArray();
        for (var iter = 0; iter < 50_000; iter++)
        {
            var e = -1;
            for (var k = 0; k < cols; k++) if (z[k] < -Eps) { e = k; break; }
            if (e < 0) break;

            var lv = -1;
            var best = double.MaxValue;
            for (var r = 0; r < n; r++)
            {
                if (t[r][e] <= Eps) continue;
                var ratio = t[r][cols] / t[r][e];
                if (ratio < best - Eps || (Math.Abs(ratio - best) <= Eps && lv >= 0 && basis[r] < basis[lv]))
                { best = ratio; lv = r; }
            }
            if (lv < 0) break;   // cannot happen: every y is capped by its unit column

            var pr = t[lv];
            var pv = pr[e];
            for (var k = 0; k <= cols; k++) pr[k] /= pv;
            for (var r = 0; r < n; r++)
            {
                if (r == lv) continue;
                var f = t[r][e];
                if (f == 0) continue;
                for (var k = 0; k <= cols; k++) t[r][k] -= f * pr[k];
            }
            var fz = z[e];
            for (var k = 0; k <= cols; k++) z[k] -= fz * pr[k];
            basis[lv] = e;
        }

        var x = new double[n];
        for (var j = 0; j < n; j++) x[j] = Math.Max(0, z[m + j]) * bScale;
        return x;
    }
}
