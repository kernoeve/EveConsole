using EveConsole.Localization;

namespace EveConsole.Models;

public static class MarketMethod
{
    public const string Fuzzwork        = "Fuzzwork";
    public const string EsiRegion       = "Region";
    public const string PlayerStructure = "Player Structure";
}

public static class MarketPriceType
{
    public const string Midpoint = "Midpoint";
    public const string Buy      = "Buy";
    public const string Sell     = "Sell";

    /// <summary>Every key, in the order a person picks from.</summary>
    public static IReadOnlyList<string> Keys { get; } = [Buy, Midpoint, Sell];

    /// <summary>The name a person sees for a key. The midpoint of buy and sell is "Split", the
    /// word the market tools use; the key stays "Midpoint" because databases and postings hold it.</summary>
    public static string Label(string key) => key switch
    {
        Midpoint => CommonText.PriceTypeSplit,
        Buy      => CommonText.PriceTypeBuy,
        Sell     => CommonText.PriceTypeSell,
        _        => key,
    };
}

public class MarketPricingConfig
{
    public int     Id                  { get; set; }
    public string  Method              { get; set; } = MarketMethod.Fuzzwork;
    public string  LocationName        { get; set; } = "";
    public long    LocationId          { get; set; }
    public string  PriceType          { get; set; } = MarketPriceType.Midpoint; // kept for DB compat; unused
    public long?   AuthCharId          { get; set; }
    public bool    IsEnabled           { get; set; } = true;
    public int     SortOrder           { get; set; }
    public DateTimeOffset? LastRefreshed { get; set; }
    public string  LastStatus          { get; set; } = "";
    public long?   StationFilter       { get; set; }
    public bool    UsePercentileFilter { get; set; } = true;
    public double  PercentilePercent   { get; set; } = 5.0;
}

public class MarketItemPrice
{
    public int    ConfigId       { get; set; }
    public int    TypeId         { get; set; }
    public double BuyPrice       { get; set; }
    public double SellPrice      { get; set; }
    public double Midpoint       { get; set; }
    public DateTimeOffset FetchedAt { get; set; }
    // True = row came from real market orders; false = gap-filled from build cost.
    // Only false rows are overwritten when build costs change (Step 3 of FillPriceGapsAsync).
    public bool   FromMarketData { get; set; }
    // True = the market had no sell order, so the sell price is build cost plus the markup, on a row
    // that is otherwise from the market. Until the next refresh, which writes the row anew.
    public bool   SellEstimated  { get; set; }
}

public class MarketDefaultSettings
{
    public int     Id                      { get; set; } = 1; // singleton row
    public int?    AssetValueConfigId      { get; set; }
    public string  AssetValuePriceType     { get; set; } = MarketPriceType.Midpoint;
    public int?    ManufacturingConfigId   { get; set; }
    public string  ManufacturingPriceType  { get; set; } = MarketPriceType.Sell;
    public decimal MissingPriceMarkupPct         { get; set; } = 15m;
    public bool    FilterLowballBuyOrders         { get; set; } = true;
    public decimal LowballBuyOrderThresholdPct    { get; set; } = 25m;
    // When true, the build-cost calc (and Production Calc via the Bought flag) may replace building
    // a component with buying it whenever its market value is <= PurchaseThresholdPct% of its build
    // cost. Off by default: bouncy component markets and thin cheap-order quantities make this
    // unreliable. Items that simply cannot be costed are still bought regardless of this flag.
    public bool    PurchaseWhenCheaper            { get; set; } = false;
    public decimal PurchaseThresholdPct           { get; set; } = 100m;
    // Contract prices (ContractPricing.Rule). The average is taken over ContractAverageDays (read
    // when ContractsService rebuilds the prices). ContractCheckEnabled: the lowest contract gives
    // way to that average when it is more than ContractCheckPct% above it. ContractMinCountEnabled:
    // an item's contract price counts only once ContractMinCount different contracts have been
    // seen in the same period.
    public int     ContractAverageDays            { get; set; } = 30;
    public bool    ContractCheckEnabled           { get; set; } = true;
    public decimal ContractCheckPct               { get; set; } = 50m;
    public bool    ContractMinCountEnabled        { get; set; } = true;
    public int     ContractMinCount               { get; set; } = 3;
    // On: an item's contract price no longer stands in for a missing market price (asset values,
    // Net Worth, appraisals, LP and Worklist values). Contract prices are still worked out and kept
    // in the price history, so turning it off again loses nothing. Off by default.
    public bool    IgnoreContractPrices           { get; set; } = false;
    // Net Worth only: an item that can be built is valued at no more than its build cost plus
    // NetWorthBuildCapPct%, whatever its market or contract price says.
    public bool    NetWorthBuildCapEnabled        { get; set; } = true;
    public decimal NetWorthBuildCapPct            { get; set; } = 50m;
    // Acquisition cost (AcquisitionCosts): our own purchases over this many days, total ISK over
    // total units.
    public int     AcquisitionDays                { get; set; } = 30;
}

public class MarketRawOrder
{
    public int    ConfigId     { get; set; }
    public long   OrderId      { get; set; }
    public int    TypeId       { get; set; }
    public bool   IsBuyOrder   { get; set; }
    public double Price        { get; set; }
    public int    VolumeRemain { get; set; }
    public int    VolumeTotal  { get; set; }
    public int    MinVolume    { get; set; }
    public long   LocationId   { get; set; }
    public int    SystemId     { get; set; }
    public string Range        { get; set; } = "";
    public DateTimeOffset Issued    { get; set; }
    public int    Duration     { get; set; }
    public DateTimeOffset FetchedAt { get; set; }
}

// ── Market price history (on-demand cache from ESI /markets/{region}/history/) ─

public class MarketTypeHistory
{
    public int    RegionId   { get; set; }
    public int    TypeId     { get; set; }
    public string Date       { get; set; } = ""; // YYYY-MM-DD
    public double Average    { get; set; }
    public double Highest    { get; set; }
    public double Lowest     { get; set; }
    public long   Volume     { get; set; }
    public int    OrderCount { get; set; }
}

public class MarketHistoryFetch
{
    public int            RegionId  { get; set; }
    public int            TypeId    { get; set; }
    public DateTimeOffset FetchedAt { get; set; }
    // Whether the last fetch returned any history. Items that returned nothing (marketable
    // but never traded in this region) are re-checked far less often to bound wasted calls.
    public bool           HadData   { get; set; } = true;
}

public class PriceHistoryRegion
{
    public int    RegionId   { get; set; }
    public string RegionName { get; set; } = "";

    /// <summary>The region in the interface language, for the pickers to show. Not mapped (it has
    /// no setter); <see cref="RegionName"/> stays English, and is what the agent matches.</summary>
    public string DisplayName => SdeNames.Region(RegionId, RegionName);
}
