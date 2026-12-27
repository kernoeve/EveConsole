using EveConsole.Localization;
using EveConsole.Models;

namespace EveConsole.Services;

/// <summary>A tracked order in the interface language, and what its row makes of it.</summary>
public static class TrackedOrderWords
{
    public static string Status(string stored) => stored switch
    {
        "pending"             => SalesText.OrderStatusPending,
        "completed"           => SalesText.OrderStatusCompleted,
        "canceled"            => SalesText.OrderStatusCanceled,
        { Length: > 0 } other => char.ToUpper(other[0]) + other[1..],
        _                     => "",
    };

    /// <summary>What is still to come from the shelf or a build, and how much of it there is. All zero once the order is settled or on contracts, and on
    /// one we buy: its goods are coming in, so it wants nothing of ours.</summary>
    /// <param name="ToSupply">Units nobody has been handed or made a contract for yet.</param>
    /// <param name="Short">Those neither on hand nor in build.</param>
    public readonly record struct Needs(int ToSupply, int OnHand, int InBuild, int Short);

    public static Needs Supply(TrackedOrder o) => o.IsBuy || OrderContractLinks.StillToSupply(o) is not (> 0 and var units) ? default
        : new(units, o.StockOnHand, o.UnitsInBuild, Math.Max(0, units - o.StockOnHand - o.UnitsInBuild));

    /// <summary>What is left over the cost of building it, and as a percentage; on one we buy, what the goods are worth to build less what we pay.</summary>
    public static (double? Isk, double? Percent) Profit(TrackedOrder o, double? buildCost)
    {
        if (buildCost is not { } build) return (null, null);
        var isk = o.IsBuy ? build - o.PurchasePrice : o.PurchasePrice - build;
        return (isk, build != 0 ? isk / (o.IsBuy ? Math.Max(1, o.PurchasePrice) : build) * 100 : null);
    }

    public static string Contract(int id, IReadOnlyDictionary<int, LinkedContract> known) =>
        known.TryGetValue(id, out var c) && c.Title.Length > 0 ? $"{c.Title} ({id})" : string.Format(SalesText.ContractNumbered, id);

    /// <summary>An order's contracts, a line each: what it carries and where it stands.</summary>
    public static string Contracts(IEnumerable<ContractLink> links, IReadOnlyDictionary<int, LinkedContract> known) => string.Join("\n", links.Select(l =>
        string.Format(SalesText.TipContractLine, Contract(l.ContractId, known),
            l.Units is { } units ? Plurals.Format(SalesText.ResourceManager, nameof(SalesText.ContractUnitsOther), units) : SalesText.ContractUnitsUncounted,
            !known.TryGetValue(l.ContractId, out var c) ? SalesText.ContractNotPolled : c.Status switch
            {
                "finished"                     => c.Accepted is { } at ? string.Format(SalesText.ContractAcceptedOn, at.UtcDateTime) : SalesText.ContractAccepted,
                "outstanding" or "in_progress" => SalesText.ContractWaiting,
                "rejected"                     => SalesText.ContractDeclined,
                var other                      => other,
            })));
}
