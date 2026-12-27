namespace EveConsole.Services;

/// <summary>What a sale's profit is worked out against.</summary>
public enum SaleCostBasis { BuildCost, MarketValue, AcquisitionCost }

/// <summary>What a sale cost, for its profit.</summary>
public static class SaleCosts
{
    /// <summary>
    /// What it cost, on a basis; null where nothing is known. The second: some or all of it is market value, for want of the figure asked for.
    ///
    /// <para>On the build basis, anything without a build cost falls back to market value. Minerals, ore, gas,
    /// isotopes and meta modules are not manufactured, so they have no build cost at all, and leaving them at "—"
    /// quietly dropped them out of every profit figure, which for a trader is most of what they sell. What was paid
    /// falls back the same way, item by item, before it gets here.</para>
    /// </summary>
    public static (double? Cost, bool IsMarket) On(SaleCostBasis basis, double? build, double? market, double? acquired, bool acquiredGaps) => basis switch
    {
        SaleCostBasis.BuildCost       => (build ?? market, build is null && market is not null),
        SaleCostBasis.AcquisitionCost => (acquired, acquiredGaps),
        _                             => (market, false),
    };

    public static (double? Cost, bool IsMarket) On(this Sale sale, SaleCostBasis basis) => On(basis, sale.Build, sale.Market, sale.Acquired, sale.AcquiredGaps);
}

/// <summary>What the for-profit share is a share of.</summary>
public enum ShareBasis { Cost, SaleIsk, Units }

/// <summary>
/// One sale as the By period summary reads it.
///
/// <para>⚠️ The not-for-profit mark is the only thing here with a meaning: it decides which side of
/// every figure a sale lands on. The split keys are just text — a tag, a buyer's name — and are
/// counted, never interpreted.</para>
/// </summary>
internal readonly record struct PeriodSale(DateTime Day, bool NotForProfit, double Sale, double? Cost, IReadOnlyList<string> Keys, long Units = 1, double Fees = 0);

/// <summary>The sums for one period, or one split of it, on both sides of the for-profit mark.</summary>
internal sealed class PeriodFigures
{
    public int    Count, FpCount, NfpCount, Uncosted;
    /// <summary>Units sold: what the screen counts. A sale of three hulls is three.</summary>
    public long   Units, FpUnits, NfpUnits;
    public double Sales, FpSales, NfpSales;
    /// <summary>What selling took, of every for-profit sale.</summary>
    public double FpFees;
    /// <summary>Cost, and what was kept (sale ISK less fees) of the same sales: only sales with a cost basis. Profit is
    /// the one less the other, so a sale with no cost cannot add a profit that never existed.</summary>
    public double FpCost, FpCostedKept, NfpCost;

    public double Cost => FpCost + NfpCost;

    public void Add(PeriodSale s)
    {
        Count++;
        Units += s.Units;
        Sales += s.Sale;
        if (s.Cost is null) Uncosted++;
        if (s.NotForProfit)
        {
            NfpCount++; NfpUnits += s.Units; NfpSales += s.Sale;
            if (s.Cost is double c) NfpCost += c;
        }
        else
        {
            FpCount++; FpUnits += s.Units; FpSales += s.Sale; FpFees += s.Fees;
            if (s.Cost is double c) { FpCost += c; FpCostedKept += s.Sale - s.Fees; }
        }
    }

    /// <summary>Profit on the for-profit sales with a cost, or null when none had one.</summary>
    public double? FpProfit => FpCost > 0 || FpCostedKept > 0 ? FpCostedKept - FpCost : null;

    /// <summary>That profit over its cost, as the Detail grid's Profit % is.</summary>
    public double? FpProfitPct => FpCost > 0 ? (FpCostedKept - FpCost) / FpCost : null;

    /// <summary>The for-profit part of the whole, 0 to 1, or null when there is no whole.</summary>
    public double? Share(ShareBasis basis) => basis switch
    {
        ShareBasis.Cost    => Cost > 0 ? FpCost / Cost : null,
        ShareBasis.SaleIsk => Sales > 0 ? FpSales / Sales : null,
        _                  => Units > 0 ? (double)FpUnits / Units : null,
    };
}
