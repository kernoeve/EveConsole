namespace EveConsole.Services;

/// <summary>
/// The prices a market order may have. The game takes four significant digits and no more: 1,234,000 but not 1,234,500. Anything
/// between is rounded by it, which can put an order on the wrong side of the one it was to beat.
/// </summary>
public static class PriceStep
{
    private const decimal Smallest = 0.01m;

    /// <summary>The distance to the next price up from here.</summary>
    public static decimal At(decimal price)
    {
        var step = Smallest;
        // 99.99 is the last price with four digits at a hundredth; from 100.00 a step is a tenth.
        for (var top = 100m; price >= top; top *= 10) step *= 10;
        return step;
    }

    /// <summary>The nearest price that beats this one: above it to buy, below it to sell. Null when there is none, as below 0.01.</summary>
    public static decimal? Beating(decimal price, bool buying)
    {
        var step = At(price);
        if (buying) return (Math.Floor(price / step) + 1) * step;
        var under = (Math.Ceiling(price / step) - 1) * step;
        // Just under a power of ten the steps are ten times finer: 999.9 beats 1,000, not 999.
        var finer = At(under);
        if (finer < step) under = (Math.Ceiling(price / finer) - 1) * finer;
        return under >= Smallest ? under : null;
    }
}
