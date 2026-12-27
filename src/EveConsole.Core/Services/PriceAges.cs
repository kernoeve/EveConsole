using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>"Prices read: Jita 12 min ago · Dodixie 3 h 5 min ago", for the tools that work from them.</summary>
public static class PriceAges
{
    /// <summary>Places with no reading are left out; empty when none has one.</summary>
    public static string Of(params (string Place, DateTimeOffset? ReadAt)[] places)
    {
        var now = AppClock.UtcNow;
        var ages = places.Where(p => p.ReadAt is not null)
            .Select(p => string.Format(MarketText.PriceAge, p.Place, Ago(p.ReadAt!.Value, now))).ToList();
        return ages.Count == 0 ? "" : string.Format(MarketText.PricesRead, string.Join(" · ", ages));
    }

    /// <summary>"12 min ago", "3 h 5 min ago" past the hour, or "2 d 4 h ago" past a day.</summary>
    public static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var hours = (int)Math.Max(0, (now - at).TotalHours);
        return hours >= 24 ? string.Format(MapText.LiveDaysAgo, hours / 24, hours % 24) : AgoShort(at, now);
    }

    /// <summary>In hours however long ago.</summary>
    public static string AgoShort(DateTimeOffset at, DateTimeOffset now)
    {
        var minutes = (int)Math.Max(0, (now - at).TotalMinutes);
        return minutes == 0  ? MapText.LiveJustNow
             : minutes < 60  ? string.Format(MapText.LiveMinutesAgo, minutes)
             : string.Format(MapText.LiveHoursAgo, minutes / 60, minutes % 60);
    }
}
