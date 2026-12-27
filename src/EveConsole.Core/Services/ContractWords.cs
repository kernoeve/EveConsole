using EveConsole.Localization;
using EveConsole.Models;

namespace EveConsole.Services;

/// <summary>A contract in the interface language: its type, where it stands, what is on it.</summary>
public static class ContractWords
{
    public static string TypeLabel(string type) => type switch
    {
        "item_exchange" => MarketText.ContractTypeItemExchange,
        "auction"       => MarketText.ContractTypeAuction,
        "courier"       => MarketText.ContractTypeCourier,
        "loan"          => MarketText.ContractTypeLoan,
        ""              => "",
        _               => string.Join(" ", type.Split('_')
                               .Select(w => w.Length > 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w)),
    };

    /// <summary>A status as a person reads it. ESI's own word, humanised, for one not listed.</summary>
    public static string StatusLabel(string status) => status switch
    {
        "outstanding"         => MarketText.ContractStatusOutstanding,
        "in_progress"         => MarketText.ContractStatusInProgress,
        "finished"            => MarketText.ContractStatusFinished,
        "finished_issuer"     => MarketText.ContractStatusFinishedIssuer,
        "finished_contractor" => MarketText.ContractStatusFinishedContractor,
        "cancelled"           => MarketText.ContractStatusCancelled,
        "rejected"            => MarketText.ContractStatusRejected,
        "failed"              => MarketText.ContractStatusFailed,
        "deleted"             => MarketText.ContractStatusDeleted,
        "reversed"            => MarketText.ContractStatusReversed,
        _ => string.Join(" ", status.Split('_')
                 .Select(w => w.Length > 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w)),
    };

    // A stored status only reflects the last time we saw the contract. Public listings and
    // owned contracts that age off ESI are retained as "outstanding" forever; if their expiry
    // has passed they're really gone, so present them as Expired.
    public static bool IsExpired(string status, DateTimeOffset? expired) =>
        status == "outstanding" && expired is { } e && e < AppClock.UtcNow;

    /// <summary>
    /// Still to be dealt with: outstanding and not yet expired, or accepted and in progress.
    ///
    /// <para>⚠️ In progress counts until its completion deadline — accepted plus the days it allows —
    /// and not after. Like an outstanding one, a contract that ages off ESI keeps the last status we
    /// saw, so a courier delivered or failed out of sight would otherwise stay "active" for good.
    /// One with no acceptance date stored counts, since nothing says it is over.</para>
    /// </summary>
    public static bool IsActive(ContractRecord c, DateTimeOffset now) => c.Status switch
    {
        "outstanding" => c.DateExpired is null || c.DateExpired > now,
        "in_progress" => c.DateAccepted is not { } accepted || c.DaysToComplete <= 0
                         || accepted.AddDays(c.DaysToComplete) > now,
        _             => false,
    };

    public static string EffectiveStatusLabel(string status, DateTimeOffset? expired) =>
        IsExpired(status, expired) ? MarketText.ContractExpired : StatusLabel(status);

    public static string Date(DateTimeOffset? d) =>
        d.HasValue ? d.Value.ToLocalTime().ToString(CommonText.DateMonthDayYearTime) : "—";

    /// <summary>An item's name as the screen shows it, in the interface language. ⚠️ Display only:
    /// the English map it is read from is what anything that matches goes on using.</summary>
    public static string ItemName(int typeId, IReadOnlyDictionary<int, string> typeNames) =>
        typeNames.TryGetValue(typeId, out var english)
            ? SdeNames.Type(typeId, english)
            : string.Format(CommonText.TypeNumbered, typeId);

    /// <summary>What sets an item on a contract apart from any other of its type: a blueprint's kind and what it can do, a ship that is put together.</summary>
    public static string ItemNotes(ContractItem item)
    {
        var notes = new List<string>();
        if (IsCopy(item)) notes.Add(MarketText.ContractItemBpc);
        else if (item.RawQuantity == -1) notes.Add(MarketText.ContractItemBpo);
        if (item.Runs is > 0) notes.Add(string.Format(MarketText.ContractItemRuns, item.Runs));
        if (item.MaterialEfficiency is > 0 || item.TimeEfficiency is > 0) notes.Add($"ME {item.MaterialEfficiency ?? 0} / TE {item.TimeEfficiency ?? 0}");
        if (item.IsSingleton) notes.Add(MarketText.ContractItemAssembled);
        return string.Join(CommonText.ListSeparator, notes);
    }

    public static bool IsCopy(ContractItem item) => item.IsBlueprintCopy == true || item.RawQuantity is < -1;

    /// <summary>What a contract is about: its title, or else its items, briefly. With the item it starts with; 0 when it starts with none.</summary>
    public static (string Text, int TypeId) Contents(ContractRecord c, IReadOnlyList<ContractItem> items, IReadOnlyDictionary<int, string> typeNames)
    {
        var included = items.Where(i => i.IsIncluded).ToList();
        if (!string.IsNullOrWhiteSpace(c.Title)) return (c.Title!, 0);
        return included.Count switch
        {
            1   => ($"{ItemName(included[0].TypeId, typeNames)} ×{included[0].Quantity:N0}", included[0].TypeId),
            > 1 => (string.Format(MarketText.ContractContentsAndMore, ItemName(included[0].TypeId, typeNames), included.Count - 1), included[0].TypeId),
            _   => (items.Count > 0 ? string.Format(MarketText.ContractContentsItems, items.Count) : c.Type == "courier" ? MarketText.ContractContentsCourier : "—", 0),
        };
    }

    /// <summary>Whose contract it is: the corporation's when somebody issued it on its behalf, not theirs who clicked.</summary>
    public static long From(ContractRecord c) => c.ForCorporation && c.IssuerCorporationId != 0 ? c.IssuerCorporationId : c.IssuerId;

    /// <summary>Somebody on a contract, by name where it is known.</summary>
    public static string Party(long id, IReadOnlyDictionary<long, string> names) => names.TryGetValue(id, out var name) && name.Length > 0 ? name : $"ID {id}";

    /// <summary>A start or end location as shown: an NPC station in the interface language, a structure as its owner named it.</summary>
    public static string Place(long? id, IReadOnlyDictionary<long, string> places) =>
        id is not > 0 ? "—" : places.TryGetValue(id.Value, out var name) && !string.IsNullOrEmpty(name) ? SdeNames.Location(id.Value, name) : string.Format(MarketText.LocationNumbered, id);

    public static string Availability(string stored) => stored switch
    {
            "public"   => MarketText.AvailabilityPublic,
            "personal" => MarketText.AvailabilityPrivate,
            "corporation" => MarketText.AvailabilityCorporation,
            "alliance"    => MarketText.AvailabilityAlliance,
            ""         => "",
            _          => StatusLabel(stored),
    };
}
