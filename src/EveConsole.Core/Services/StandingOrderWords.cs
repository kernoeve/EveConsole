using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>How a standing buy order stands, as the screens word it.</summary>
public static class StandingOrderWords
{
    private static bool IsThere(StandingBuyOrderRow r) => r.MatchStatus == "matched";

    public static string Status(StandingBuyOrderRow r) => !IsThere(r) ? MarketText.OrderStateMissing : r.IsOutbid ? MarketText.OrderStateOutbid : MarketText.OrderStateActive;

    /// <summary>0 for an order that isn't there, 1 for one that wants something done, 2 for one that is well.</summary>
    public static int Severity(StandingBuyOrderRow r) => !IsThere(r) ? 0 : r.IsOutbid || r.IsLow || r.IsExpiringSoon ? 1 : 2;

    /// <summary>What is the matter with it, all of it; empty for nothing.</summary>
    public static string Note(StandingBuyOrderRow r)
    {
        if (!IsThere(r)) return MarketText.NoteNoLiveOrder;

        var parts = new List<string>();
        // Outbid leads: the other two mean the order is running out, this one means it is not working at all.
        if (r.IsOutbid) parts.Add(string.Format(MarketText.NoteOutbidBy, r.OutbidBy, r.CompetingBestBid));
        if (r.IsLow) parts.Add(string.Format(MarketText.NoteBelowVolume, StandingBuyOrderService.LowRemainingThresholdPercent));
        if (r.IsExpiringSoon) parts.Add(string.Format(MarketText.NoteUnderDuration, StandingBuyOrderService.LowTimeThresholdPercent));
        return parts.Count == 0 ? "" : string.Format(MarketText.NoteNeedsAttention, string.Join("; ", parts));
    }
}
