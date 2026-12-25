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
    public static string Short(double v) => Tier(v, "N2", 1e6) ?? (Math.Abs(v) >= 1e3 ? $"{v / 1e3:N1}K" : Whole(v));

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
    public static string Exact(double v) => Tier(v, "N2", 1e6) ?? $"{v:N2}";

    /// <summary>All of it, with the unit: what a tooltip says.</summary>
    public static string Full(double v) => $"{v:N2} ISK";

    /// <summary>Beside a chart's axis, where there is little room.</summary>
    public static string Axis(double v) => Tier(v, "N1", 1e3) ?? Whole(v);

    private static string Whole(double v) => (Math.Round(v) + 0.0).ToString("N0");

    private static string? Tier(double v, string places, double from)
    {
        var a = Math.Abs(v);
        return a < from ? null
             : a >= 1e12 ? (v / 1e12).ToString(places) + "T"
             : a >= 1e9  ? (v / 1e9).ToString(places) + "B"
             : a >= 1e6  ? (v / 1e6).ToString(places) + "M"
             :             (v / 1e3).ToString(places) + "K";
    }
}
