namespace EveConsole.Services;

/// <summary>
/// ISK as the screens and reports write it. One place, so the same amount reads the same in every tool: there were
/// thirty of these, and some never shortened a loss.
///
/// <para>⚠️ In the user's own number format. What another program or another player reads (a price list, a fit) goes
/// through its own invariant one.</para>
/// </summary>
public static class IskText
{
    /// <summary>An amount in passing: 1.27B, 11.24M, 840.5K, 612.</summary>
    public static string Short(double v) => Write(v, (1, "", 0), (1e3, "K", 1), (1e6, "M", 2), (1e9, "B", 2), (1e12, "T", 2));

    public static string Short(decimal v) => Short((double)v);

    /// <summary><see cref="Short(double)"/>, and a dash for nothing: for a table where most cells are empty.</summary>
    public static string ShortOrDash(decimal v) => v == 0 ? "—" : Short(v);

    /// <summary>What one of something costs, where the cents of a cheap one matter: 3.71B, 18.35K, 2,401.5, 5.23.</summary>
    public static string Price(double v) => MarketFmt.Num(v);

    /// <summary><see cref="Price"/>, and a dash where there is none.</summary>
    public static string PriceOrDash(double v) => v > 0 ? Price(v) : "—";

    /// <summary>How far one price is from another: +1.2M, -340.</summary>
    public static string PriceDifference(double v) => (v >= 0 ? "+" : "") + Price(v);

    /// <summary>To the cent up to a million, for columns that are compared line by line.</summary>
    public static string Exact(double v) => Write(v, (1, "", 2), (1e6, "M", 2), (1e9, "B", 2), (1e12, "T", 2));

    /// <summary>All of it, with the unit: what a tooltip says.</summary>
    public static string Full(double v) => $"{v:N2} ISK";

    /// <summary>Beside a chart's axis, where there is little room.</summary>
    public static string Axis(double v) => Write(v, (1, "", 0), (1e3, "K", 1), (1e6, "M", 1), (1e9, "B", 1), (1e12, "T", 1));

    /// <summary>In the largest unit it reaches once rounded, so 999,999 is 1.00M and not 1,000.0K.</summary>
    private static string Write(double v, params ReadOnlySpan<(double Size, string Letter, int Places)> units)
    {
        for (var i = units.Length - 1; ; i--)
        {
            // Rounded as the unit below would show it: that is what must not reach a thousand.
            var asWritten = i == 0 ? v : Rounded(v, units[i - 1]) * units[i - 1].Size;
            if (i > 0 && Math.Abs(asWritten) < units[i].Size) continue;
            return (Rounded(v, units[i]) + 0.0).ToString($"N{units[i].Places}") + units[i].Letter;   // + 0.0: no "-0"
        }
    }

    private static double Rounded(double v, (double Size, string Letter, int Places) unit) =>
        Math.Round(v / unit.Size, unit.Places, MidpointRounding.AwayFromZero);
}
