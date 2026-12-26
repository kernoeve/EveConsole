using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>Why a figure worked out from a market price may not hold.</summary>
public enum DoubtKind { NoHistory, Thin, OddPrice, OneOrder, Old, CostIncomplete }

/// <param name="Reason">In plain words, with the numbers it rests on, so it can be checked.</param>
public sealed record Doubt(DoubtKind Kind, string Reason);

/// <summary>What an item sold in a region, from the history already read.</summary>
/// <param name="DaysSold">Days of the last 30 with any sale.</param>
/// <param name="UnitsInDays">Units over the number of days asked for, which need not be 30.</param>
/// <param name="Known">False when the item's history has never been read there.</param>
/// <param name="ReadAt">Null when that was not noted.</param>
/// <param name="HadData">False when the last read found no history at all.</param>
public sealed record RecentSales(double Units, double Isk, int DaysSold, double UnitsInDays, bool Known, DateTimeOffset? ReadAt, bool HadData)
{
    public static readonly RecentSales NotRead = new(0, 0, 0, 0, false, null, false);

    /// <summary>By volume, over the last 30 days; 0 with no sales.</summary>
    public double Average => Units > 0 ? Isk / Units : 0;
}

/// <summary>The orders a price rests on: those within <see cref="MarketDoubts.Near"/> of it.</summary>
public sealed record NearOrders(int Count, long Units);

/// <summary>A price at one place, and what is known about it.</summary>
/// <param name="Orders">Null where the price came without orders.</param>
/// <param name="Sells">Whether the user sells here: how much sells matters only then.</param>
public sealed record PricedAt(string Place, double Price, RecentSales Sales, NearOrders? Orders, DateTimeOffset? ReadAt, bool Sells);

/// <summary>
/// Which figures should be looked at before they are relied on, and why. One place for it, so an item can't be marked in one
/// tool and clean in another. A mark changes neither the profit nor the order of a list.
///
/// <para>The limits were tried on a full database: they mark a fifth of what shows a profit in the largest market, and more
/// where little is traded. Not settings, until someone needs other ones.</para>
/// </summary>
public static class MarketDoubts
{
    /// <summary>Sold on fewer of the last 30 days than this is thin. Days, not units: a capital ship sells one at a time.</summary>
    public const int FewDays = 5;
    /// <summary>This many times the 30-day average, or that far below it, is odd.</summary>
    public const double OddRatio = 1.5;
    /// <summary>How close to the price another order must be to bear it out.</summary>
    public const double Near = 0.10;
    /// <summary>One order alone is no doubt while it asks about what the item sold for lately.</summary>
    public const double BorneOut = 0.20;
    public static readonly TimeSpan OldPrices  = TimeSpan.FromHours(24);
    public static readonly TimeSpan OldHistory = TimeSpan.FromDays(3);

    public static List<Doubt> Of(PricedAt at, DateTimeOffset now)
    {
        var found = new List<Doubt>();
        void Add(DoubtKind kind, string text, params object[] args) => found.Add(new Doubt(kind, string.Format(text, [at.Place, .. args])));

        var s = at.Sales;
        if (!s.Known) Add(DoubtKind.NoHistory, MarketText.DoubtNotRead);
        else if (s.Units <= 0) Add(DoubtKind.NoHistory, MarketText.DoubtNothingSold);
        else
        {
            if (at.Sells && s.DaysSold < FewDays) Add(DoubtKind.Thin, MarketText.DoubtThin, s.DaysSold, $"{s.Units:N0}");
            if (at.Price > s.Average * OddRatio || at.Price < s.Average / OddRatio)
                Add(DoubtKind.OddPrice, MarketText.DoubtOddPrice, $"{at.Price / s.Average * 100:N0}", IskText.Exact(s.Average));
        }

        var borneOut = s.Average > 0 && Math.Abs(at.Price / s.Average - 1) <= BorneOut;
        if (at.Orders is { Count: 1 } one && !borneOut) Add(DoubtKind.OneOrder, MarketText.DoubtOneOrder, $"{one.Units:N0}");

        if (at.ReadAt is { } read && now - read > OldPrices) Add(DoubtKind.Old, MarketText.DoubtOldPrices, When(read));
        // An item that never sold is looked up again far less often; what is said of it above covers that.
        if (s is { HadData: true, ReadAt: { } history } && now - history > OldHistory) Add(DoubtKind.Old, MarketText.DoubtOldHistory, When(history));
        return found;
    }

    public static Doubt CostIncomplete => new(DoubtKind.CostIncomplete, MarketText.DoubtCostIncomplete);

    /// <summary>One reason to a line, for a tooltip; or in one line, for a copied row.</summary>
    public static string Text(IReadOnlyList<Doubt> doubts, string between = "\n") => string.Join(between, doubts.Select(d => d.Reason));

    private static string When(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm");
}
