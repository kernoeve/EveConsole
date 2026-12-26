using EveConsole.Localization;

namespace EveConsole.Services;

// Which market number to compare the build cost against.
public enum IndustryMode { BuildAndSellOrder, BuildAndSellToBuyOrder }

// A market pricing config the user can price against (reuses the Market Sources configs).
public record IndustryMarketConfig(int ConfigId, string Name, string Method, long LocationId);

/// <summary>One item worth building: what it costs, sells for and earns.</summary>
public class IndustryRow
{
    public int    TypeId           { get; init; }
    public string TypeName         { get; init; } = "";
    /// <summary>The English name, which another tool is handed along with the id.</summary>
    public string TypeNameEn       { get; init; } = "";

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EntityNavigator.Instance.Item(TypeId);

    public double BuildCost        { get; init; }
    public double SellPrice        { get; init; }   // market number we sell into (sell or buy order)
    public bool   HasSellOrders    { get; init; } = true; // false → priced from 30-day history avg
    public double ProfitPerUnit    { get; init; }
    public double Margin           { get; init; }   // profit / build cost
    /// <summary>What is kept of a price of 1 once the fees of selling are taken: what every profit here is worked out on.
    /// Prices and <see cref="BuildCost"/> are as they are, fees in neither.</summary>
    public double Kept             { get; init; } = 1;
    public double BuildSeconds     { get; init; }   // to build ONE unit (ties up the slot this long)
    public double SlotDays         { get; init; }   // BuildSeconds / 86400
    public double ProfitPerSlotDay { get; init; }
    /// <summary>What the item is: its meta group (0 for none), market group, and inventory
    /// group and category, the group by its English name. What the Detail tab's filters and the
    /// Summary tab's sections go by.</summary>
    public int    MetaGroupId      { get; init; }
    public int?   MarketGroupId    { get; init; }
    public int    GroupId          { get; init; }
    public int    CategoryId       { get; init; }
    public string GroupName        { get; init; } = "";

    /// <summary>Why its figures should be looked at before they are relied on; none when nothing says so.</summary>
    public IReadOnlyList<Doubt> Doubts { get; init; } = [];
    public bool   HasDoubts   => Doubts.Count > 0;
    public int    DoubtCount  => Doubts.Count;
    public string DoubtTip    => MarketDoubts.Text(Doubts);
    public string DoubtInLine => MarketDoubts.Text(Doubts, "; ");

    public double UnitVol30d       { get; init; }   // units traded in the config region, last 30d
    public double IskVol30d        { get; init; }   // ISK traded in the config region, last 30d

    // What the last 30 days actually paid, beside what the order book says now. With no sales
    // there is no price to judge by: the margin is NaN (shown "–", sorted below every number,
    // never passing a filter) and the profit 0.
    public bool   HasSales30d      => UnitVol30d > 0;
    public double AvgPrice30d      => HasSales30d ? IskVol30d / UnitVol30d : 0;   // volume-weighted
    public double Margin30d        => HasSales30d ? (AvgPrice30d * Kept - BuildCost) / BuildCost : double.NaN;
    public double Profit30d        => HasSales30d ? IskVol30d * Kept - BuildCost * UnitVol30d : 0;   // every unit sold, built at BuildCost

    public string BuildCostDisplay     => IskText.Exact(BuildCost);
    // "*" marks a sell price derived from 30-day history because there are no sell orders.
    public string SellPriceDisplay     => HasSellOrders ? IskText.Exact(SellPrice) : IskText.Exact(SellPrice) + " *";
    public string ProfitUnitDisplay    => IskText.Exact(ProfitPerUnit);
    public string MarginDisplay        => $"{Margin * 100:N1}%";
    public string BuildTimeDisplay      => FormatDuration(BuildSeconds);
    public string SlotDaysDisplay       => $"{SlotDays:N2}";
    public string ProfitPerSlotDayDisplay => IskText.Exact(ProfitPerSlotDay);
    public string UnitVol30dDisplay     => $"{UnitVol30d:N0}";
    public string IskVol30dDisplay      => IskText.Exact(IskVol30d);
    public string AvgPrice30dDisplay    => HasSales30d ? IskText.Exact(AvgPrice30d) : "–";
    public string Margin30dDisplay      => HasSales30d ? $"{Margin30d * 100:N1}%" : "–";
    public string Profit30dDisplay      => HasSales30d ? IskText.Exact(Profit30d) : "–";

    private static string FormatDuration(double seconds)
    {
        if (seconds <= 0) return "–";
        var ts = TimeSpan.FromSeconds(seconds);
        if (ts.TotalDays  >= 1) return string.Format(PiText.DurationDaysHours, (int)ts.TotalDays, ts.Hours);
        if (ts.TotalHours >= 1) return string.Format(CommonText.DurationHoursMinutes, (int)ts.TotalHours, ts.Minutes);
        if (ts.TotalMinutes >= 1) return string.Format(CommonText.DurationMinutesSeconds, (int)ts.TotalMinutes, ts.Seconds);
        return string.Format(CommonText.DurationSeconds, (int)ts.TotalSeconds);
    }
}
