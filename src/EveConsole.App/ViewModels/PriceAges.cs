using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.ViewModels;

/// <summary>"Prices read: Jita 12 min ago · Dodixie 3 h 5 min ago", for the tools that work from them.</summary>
public static class PriceAges
{
    /// <summary>Places with no reading are left out; empty when none has one.</summary>
    public static string Of(params (string Place, DateTimeOffset? ReadAt)[] places)
    {
        var now = AppClock.UtcNow;
        var ages = places.Where(p => p.ReadAt is not null)
            .Select(p => string.Format(MarketText.PriceAge, p.Place, MapToolViewModel.Ago(p.ReadAt!.Value, now))).ToList();
        return ages.Count == 0 ? "" : string.Format(MarketText.PricesRead, string.Join(" · ", ages));
    }
}
