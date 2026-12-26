namespace EveConsole.Models;

/// <summary>
/// What a production plan decides item by item, where it does not follow the settings. They belong to the plan: no stored build cost,
/// Worklist task or setting is changed by them. One choice per item, wherever in the plan it is used, since the plan makes it in one job.
/// </summary>
public sealed record PlanChoices
{
    /// <summary>Build the item (true) or buy it (false). An item not listed follows the rule in Settings → Industry.</summary>
    public Dictionary<int, bool> Build { get; init; } = [];

    /// <summary>The ME to build a component at. A queued item has its own in the queue.</summary>
    public Dictionary<int, int> Me { get; init; } = [];

    /// <summary>The decryptor to invent an item's blueprint with, by the item; 0 for none.</summary>
    public Dictionary<int, int> Decryptors { get; init; } = [];

    /// <summary>What was paid for a material, typed in.</summary>
    public Dictionary<int, decimal> Paid { get; init; } = [];

    /// <summary>The prices of the day they were locked, or null when the plan follows today's.</summary>
    public Dictionary<int, PlanPrice>? Locked { get; init; }
    public DateTimeOffset? LockedAt { get; init; }

    /// <summary>Components with no ME typed in take it from the best blueprint owned, where there is one.</summary>
    public bool OwnedMe { get; init; }

    /// <summary>Whose skills the job times are for, with the TE of the blueprints owned; null for every skill at V.</summary>
    public long? TimesFor { get; init; }

    /// <summary>What an input costs by this plan's own word, a price typed in before a locked one; null when the plan says nothing.</summary>
    public decimal? InputPrice(int typeId) =>
        Paid.TryGetValue(typeId, out var paid) ? paid
        : Locked is not null && Locked.TryGetValue(typeId, out var locked) && locked.In > 0 ? locked.In : null;

    public PriceFrom? PriceSource(int typeId) =>
        Paid.ContainsKey(typeId) ? PriceFrom.Typed
        : Locked is not null && Locked.TryGetValue(typeId, out var locked) && locked.In > 0 ? PriceFrom.Locked : null;
}

/// <summary>An item's prices in a plan: bought as an input, sold as a product, and left over. Zero where the plan used none.</summary>
public sealed record PlanPrice(decimal In, decimal Out, decimal Left);

/// <summary>Where a bought item's price came from.</summary>
public enum PriceFrom { Market, OwnPurchases, Typed, Locked }

/// <summary>Whose skills and which blueprints the job times are worked out for, instead of every skill at V.</summary>
/// <param name="Te">The TE of the best blueprint owned, by blueprint.</param>
public sealed record PlanTimes(IReadOnlyDictionary<int, int> Skills, IReadOnlyDictionary<int, int> Te);

/// <summary>One item of a plan's queue.</summary>
public sealed record PlanItem(int TypeId, string Name, int Quantity, int Me);

/// <summary>Everything a production plan is: what to make, where, how it is priced, and what is decided item by item.</summary>
public sealed record PlanContent
{
    public List<PlanItem> Items { get; init; } = [];
    public int?    ParkId          { get; init; }
    /// <summary>The park's name when it was chosen, to say which one is gone once it is deleted.</summary>
    public string  ParkName        { get; init; } = "";
    public bool    IncludeCopies   { get; init; }
    public bool    AtOwnCost       { get; init; }
    public decimal SalesTaxPct     { get; init; }
    public decimal FeePct          { get; init; }
    public PlanChoices Choices     { get; init; } = new();
}

/// <summary>An item the plan makes or could make: what is decided about it, and what buying and building one cost.</summary>
public sealed class PlanComponent
{
    public int     TypeId     { get; init; }
    public string  TypeName   { get; init; } = "";
    /// <summary>Queued itself, so always built, at the queue's ME.</summary>
    public bool    IsProduct  { get; init; }
    public long    Needed     { get; init; }
    public bool    IsBuilt    { get; init; }
    public decimal BuyUnit    { get; init; }
    public decimal BuildUnit  { get; init; }
    public int     Me         { get; init; }
    /// <summary>A reaction has no ME.</summary>
    public bool    HasMe      { get; init; }
    public bool    MeIsOwned  { get; init; }
    public bool    IsInvented { get; init; }
    /// <summary>The decryptor its blueprint is invented with, 0 for none.</summary>
    public int     DecryptorId { get; init; }
}

/// <summary>What one decryptor makes of inventing an item's blueprint and building it.</summary>
public sealed class PlanDecryptor
{
    public int     TypeId     { get; init; }
    public string  TypeName   { get; init; } = "";
    public double  Chance     { get; init; }
    public int     Runs       { get; init; }
    public int     Me         { get; init; }
    public int     Te         { get; init; }
    public decimal UnitCost   { get; init; }
    public decimal UnitProfit { get; init; }
    /// <summary>Over the hours of its own building, inventing and copying; null when a time isn't known.</summary>
    public decimal? ProfitPerHour { get; init; }
}

/// <summary>A production plan kept under a name.</summary>
public class SavedProductionPlan
{
    public long    Id          { get; set; }
    public string  Name        { get; set; } = "";
    /// <summary>A <see cref="PlanContent"/> as JSON.</summary>
    public string  Content     { get; set; } = "";
    /// <summary>What it cost and was worth when saved, to show beside today's.</summary>
    public decimal NetCost     { get; set; }
    public decimal MarketValue { get; set; }
    /// <summary>Goes up with every save, to tell when another PC has saved over it.</summary>
    public int     Revision    { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
