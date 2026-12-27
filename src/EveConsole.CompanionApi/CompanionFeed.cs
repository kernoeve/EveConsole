using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What the phone app is shown, put together from what the desktop's own screens read.</summary>
public sealed class CompanionFeed(OverviewData overview, OverviewAlerts alerts, AlertSettingsStore alertSettings)
{
    /// <summary>A week, a month: what the phone offers. Anything else is brought within a year.</summary>
    private const int MostHours = 24 * 366;

    /// <summary>The Overview: every alert switched on in Settings, and the activity of the last <paramref name="hours"/>.</summary>
    public async Task<OverviewReply> OverviewAsync(int hours, CancellationToken ct)
    {
        hours = Math.Clamp(hours, 1, MostHours);
        var now = AppClock.UtcNow;
        var (characters, corporations) = await overview.OwnersAsync(ct).ConfigureAwait(false);
        var owners = characters.Select(id => ("character", id)).Concat(corporations.Select(id => ("corporation", id))).ToList();

        var rules = await alertSettings.LoadAsync(ct).ConfigureAwait(false) ?? new AlertSettings();
        // ⚠️ As on the PC, which looks at nothing before a character is signed in.
        var found = owners.Count == 0 ? [] : await alerts.EvaluateAsync(characters, rules, ct).ConfigureAwait(false);
        var a = await overview.ActivityAsync(owners, now.AddHours(-hours), ct: ct).ConfigureAwait(false);

        return new(now, hours, owners.Count > 0,
            [.. found.Select(x => new AlertItem(x.Message, x.Place == OverviewAlertPlace.None ? "" : x.Place.ToString(), x.CharacterId ?? 0, x.CharacterName, x.DismissKey))],
            new(a.Sold, a.Sales, a.Bought, a.Purchases, a.SellOrders, a.SellOrdersIsk, a.BuyOrders, a.BuyOrdersIsk, a.Contracts, a.JobsRunning, a.JobsDelivered, a.Kills, a.Losses));
    }

    public Task<bool> DismissAlertAsync(string key, CancellationToken ct) => alerts.DismissAsync(key, ct);
}
