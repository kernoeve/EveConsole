using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

// Shared rule for turning a ContractPrice row into a single usable value.
public static class ContractPricing
{
    /// <summary>
    /// The contract price checks from Settings → Market (MarketDefaultSettings), each switched on
    /// and off by itself. <see cref="Enabled"/>: the lowest contract gives way to the average when
    /// it is more than <see cref="ThresholdPct"/>% above it. <see cref="MinCountEnabled"/>: an
    /// item's price counts only once <see cref="MinCount"/> different contracts have been seen in
    /// the averaging period. Both off: the lowest contract as it stands.
    ///
    /// <para>The period itself (30 days by default) is not here: it shapes the average and the
    /// count when ContractsService builds the rows, so by the time a row is read it is settled.</para>
    ///
    /// <para>⚠️ The average alone cannot catch a lone overpriced contract: with one listing, that
    /// listing is every day's cheapest, so the average is the same figure. A crate with no
    /// market and one 500M ask was valued at 500M everywhere. The minimum is what stops it.</para>
    /// </summary>
    public sealed record Rule(bool Enabled, decimal ThresholdPct, bool MinCountEnabled, int MinCount)
    {
        public static readonly Rule Default = new(true, 50m, true, 3);

        internal decimal Factor => 1m + ThresholdPct / 100m;

        /// <summary>
        /// Whether an item's contract price may stand in for a missing market price — false when
        /// Settings → Market says not to (IgnoreContractPrices). ⚠️ Read by the places that USE a
        /// contract price as a value, never by <see cref="EffectivePrice"/>: the price is still
        /// worked out and kept in the history, so switching back loses nothing. Blueprint copies
        /// are not affected; they have no market price to stand in for.
        /// </summary>
        public bool InPlaceOfMarket { get; init; } = true;
    }

    /// <summary>The averaging period's bounds: a day at least, a year at most.</summary>
    public const int MinAverageDays = 1, MaxAverageDays = 365, DefaultAverageDays = 30;

    public static int AverageDaysOf(MarketDefaultSettings? d) =>
        Math.Clamp(d?.ContractAverageDays is > 0 and var n ? n : DefaultAverageDays, MinAverageDays, MaxAverageDays);

    /// <summary>The rule as saved; the default when nothing is.</summary>
    public static async Task<Rule> RuleAsync(AppDbContext db, CancellationToken ct = default)
    {
        var d = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        return RuleOf(d);
    }

    public static Rule RuleOf(MarketDefaultSettings? d) =>
        d is null ? Rule.Default
                  : new Rule(d.ContractCheckEnabled, d.ContractCheckPct, d.ContractMinCountEnabled, d.ContractMinCount)
                    { InPlaceOfMarket = !d.IgnoreContractPrices };

    // The price to use for an item sold on contracts: the lowest currently-active contract price,
    // unless the check is on and that is more than the threshold above the average of the
    // daily-best price — in which case the (steadier) average is used instead. Falls back to
    // whichever side is present when the other is missing. Returns null when neither is
    // available, or when the minimum is on and too few contracts have been seen to trust either.
    public static decimal? EffectivePrice(ContractPrice cp, Rule rule)
    {
        if (rule.MinCountEnabled && cp.ContractCount30 is { } seen && seen < rule.MinCount) return null;
        return Pick(cp.BestPrice, cp.Avg30Best, rule);
    }

    // Same best-vs-average rule for a BPC's per-run price, then the last price seen at any age.
    //
    // The minimum applies here as to any item (the user's rule, 2026-11-30): it decides whether
    // there IS a contract value, and covers the last-seen price too — that is one contract's ask
    // as well, and letting it through would hand a lone listing straight back. What a copy is
    // worth without a contract value is each caller's fallback, not this method's: build costs
    // use the copy's own cost (copying for a T1 print, invention for T2/T3); faction copies have
    // none, as there is no original to copy from.
    //
    // ⚠️ Recent prices are still favoured; the last-seen price applies only when there is nothing
    // recent at all. Every consumer of BPC prices — build costs, the production calculator,
    // killmail valuation, LP valuation, the item browser — reads through this one method.
    public static decimal? EffectivePerRun(ContractBpcPrice cp, Rule rule)
    {
        if (rule.MinCountEnabled && cp.ContractCount30 is { } seen && seen < rule.MinCount) return null;
        if (cp.BestPerRun is null && cp.Avg30PerRun is null) return cp.LastPerRun;
        return Pick(cp.BestPerRun, cp.Avg30PerRun, rule);
    }

    private static decimal? Pick(decimal? best, decimal? avg, Rule rule)
    {
        if (best is null) return avg;
        if (avg  is null) return best;
        return rule.Enabled && best.Value > rule.Factor * avg.Value ? avg : best;
    }

    /// <summary>
    /// <see cref="EffectivePrice"/> as a SQL expression, for queries that price in the database.
    /// Needs <c>cp</c> joined to "ContractPrices" and <c>mds</c> to "MarketDefaultSettings"
    /// (Id = 1); either may be missing, and a missing settings row is the default rule.
    /// </summary>
    public const string EffectivePriceSql = """
        (CASE
            WHEN cp."TypeId" IS NULL THEN NULL
            WHEN COALESCE(mds."ContractMinCountEnabled", TRUE) = TRUE
             AND cp."ContractCount30" < COALESCE(mds."ContractMinCount", 3) THEN NULL
            WHEN cp."BestPrice" IS NULL THEN CAST(cp."Avg30Best" AS DOUBLE PRECISION)
            WHEN cp."Avg30Best" IS NULL THEN CAST(cp."BestPrice" AS DOUBLE PRECISION)
            WHEN COALESCE(mds."ContractCheckEnabled", TRUE) = TRUE
             AND CAST(cp."BestPrice" AS DOUBLE PRECISION)
                 > (1.0 + COALESCE(CAST(mds."ContractCheckPct" AS DOUBLE PRECISION), 50.0) / 100.0)
                   * CAST(cp."Avg30Best" AS DOUBLE PRECISION)
                 THEN CAST(cp."Avg30Best" AS DOUBLE PRECISION)
            ELSE CAST(cp."BestPrice" AS DOUBLE PRECISION)
        END)
        """;

    /// <summary>
    /// True when the only figure available is the fallback: nothing listed now, and nothing in
    /// the last 30 days. The price is still usable — it is just not going to move.
    /// </summary>
    /// <remarks>False when the minimum refuses the row: then there is no price to call stale.</remarks>
    public static bool IsStale(ContractBpcPrice cp, Rule rule) =>
        cp.BestPerRun is null && cp.Avg30PerRun is null && cp.LastPerRun is not null
        && EffectivePerRun(cp, rule) is not null;
}
