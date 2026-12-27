using EveConsole.Localization;
using EveConsole.Models;

namespace EveConsole.Services;

/// <summary>A store and what goes on in it, in the interface language.</summary>
public static class StoreWords
{
    public static string Name(Store s) => s.Name.Length > 0 ? s.Name : SalesText.StoreUnnamed;

    /// <summary>Which ways in are open.</summary>
    public static string State(Store s) => (s.Enabled, s.WebEnabled) switch
    {
        (true,  true)  => SalesText.StoreOpenMailAndWeb,
        (true,  false) => SalesText.StoreOpenMail,
        (false, true)  => SalesText.StoreOpenWeb,
        _              => SalesText.StoreClosed,
    };

    public static string Direction(StoreMail m) => m.Direction == "in" ? SalesText.MailReceived : SalesText.MailSent;
    public static string Party(StoreMail m)     => m.PartyName.Length > 0 ? m.PartyName : m.PartyId.ToString();
    public static bool   IsProblem(StoreMail m) => m.Outcome is "rejected" or "error" or "failed";

    public static string Kind(StoreWebEvent e)  => e.Kind switch { "order" => SalesText.EventOrder, "cancel" => SalesText.EventCancel, "visit" => SalesText.EventVisit, _ => e.Kind };
    public static string Buyer(StoreWebEvent e) => e.BuyerName.Length > 0 ? e.BuyerName : e.BuyerId.ToString();
    public static string Outcome(StoreWebEvent e) => e.Outcome switch
    {
        "booked"   => SalesText.OutcomeBooked,
        "applied"  => SalesText.OutcomeApplied,
        "review"   => SalesText.OutcomeNeedsDecision,
        "rejected" => SalesText.OutcomeDeclined,
        "error"    => SalesText.OutcomeFailed,
        "noted"    => SalesText.OutcomeNoted,
        _          => e.Outcome,
    };
    /// <summary>Waiting on the owner: an order the checks would not book on their own.</summary>
    public static bool IsHeld(StoreWebEvent e)    => e.Kind == "order" && e.Outcome is "review" or "error";
    public static bool IsProblem(StoreWebEvent e) => e.Outcome is "review" or "rejected" or "error";
}
