namespace EveConsole.Services;

/// <summary>
/// The order to visit stops in for the least cost, given what each leg costs. The first stop stays first. Up to
/// <see cref="ExactUpTo"/> stops to arrange every order is weighed; beyond that it is a good order, not provably the best, and never
/// a worse one than was given.
/// </summary>
public static class StopOrder
{
    /// <summary>How many stops can be arranged and the answer still be the best there is.</summary>
    public const int ExactUpTo = 12;

    /// <param name="cost">What it costs from one stop to another: legs differ by direction.</param>
    /// <param name="lastStays">Whether the last stop is held in place too.</param>
    /// <returns>The stops' indices in the order to visit them.</returns>
    public static (int[] Order, bool IsBest) Find(double[,] cost, bool lastStays)
    {
        var n     = cost.GetLength(0);
        var typed = Enumerable.Range(0, n).ToArray();
        var free  = n - 1 - (lastStays && n > 1 ? 1 : 0);
        if (free <= 0 || (free == 1 && !lastStays)) return (typed, true);

        var found = free <= ExactUpTo ? Exact(cost, free, lastStays) : Improve(cost, typed, lastStays);
        // The order given stands unless another is really shorter.
        return (Total(cost, found) < Total(cost, typed) ? found : typed, free <= ExactUpTo);
    }

    public static double Total(double[,] cost, IReadOnlyList<int> order)
    {
        double sum = 0;
        for (var i = 1; i < order.Count; i++) sum += cost[order[i - 1], order[i]];
        return sum;
    }

    // The cheapest way to have visited each set of stops and be at one of them (Held and Karp). Stop k of the free ones is index k + 1.
    private static int[] Exact(double[,] cost, int free, bool lastStays)
    {
        var sets = 1 << free;
        var best = new double[sets, free];
        var from = new int[sets, free];
        for (var set = 1; set < sets; set++)
            for (var at = 0; at < free; at++)
            {
                if ((set & (1 << at)) == 0) continue;
                var before = set & ~(1 << at);
                (best[set, at], from[set, at]) = (before == 0 ? cost[0, at + 1] : double.PositiveInfinity, -1);
                for (var prev = 0; prev < free; prev++)
                {
                    if ((before & (1 << prev)) == 0) continue;
                    var c = best[before, prev] + cost[prev + 1, at + 1];
                    if (c < best[set, at]) (best[set, at], from[set, at]) = (c, prev);
                }
            }

        var all  = sets - 1;
        var end  = Enumerable.Range(0, free).MinBy(k => best[all, k] + (lastStays ? cost[k + 1, free + 1] : 0));
        var path = new List<int>();
        for (int set = all, at = end; at >= 0;)
        {
            path.Add(at + 1);
            var prev = from[set, at];
            set &= ~(1 << at);
            at = prev;
        }
        path.Add(0);
        path.Reverse();
        if (lastStays) path.Add(free + 1);
        return [.. path];
    }

    // The nearest stop next, and the order as typed, each improved by turning stretches round and moving stops until neither helps.
    private static int[] Improve(double[,] cost, int[] typed, bool lastStays)
    {
        var last  = typed.Length - 1 - (lastStays ? 1 : 0);
        var near  = new List<int> { 0 };
        var left  = Enumerable.Range(1, last).ToHashSet();
        while (left.Count > 0)
        {
            var next = left.MinBy(k => cost[near[^1], k]);
            left.Remove(next);
            near.Add(next);
        }
        if (lastStays) near.Add(typed.Length - 1);

        var a = Polish(cost, typed, last);
        var b = Polish(cost, [.. near], last);
        return Total(cost, a) <= Total(cost, b) ? a : b;
    }

    private static int[] Polish(double[,] cost, int[] order, int last)
    {
        var now = Total(cost, order);
        for (var better = true; better;)
        {
            better = false;
            for (var i = 1; i <= last; i++)
                for (var j = 1; j <= last; j++)
                {
                    if (i == j) continue;
                    if (i < j) better |= Try([.. order[..i], .. order[i..(j + 1)].Reverse(), .. order[(j + 1)..]]);
                    var moved = order.ToList();
                    moved.RemoveAt(i);
                    moved.Insert(j, order[i]);
                    better |= Try([.. moved]);
                }
        }
        return order;

        bool Try(int[] other)
        {
            var c = Total(cost, other);
            if (c >= now) return false;
            (order, now) = (other, c);
            return true;
        }
    }
}
