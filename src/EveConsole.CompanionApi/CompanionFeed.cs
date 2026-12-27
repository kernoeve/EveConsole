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
            [.. found.Select(x => new AlertItem(x.Message, x.Place == OverviewAlertPlace.None ? "" : x.Place.ToString(), x.CharacterId ?? 0, x.CharacterName, x.DismissKey, Opens(x)))],
            new(a.Sold, a.Sales, a.Bought, a.Purchases, a.SellOrders, a.SellOrdersIsk, a.BuyOrders, a.BuyOrdersIsk, a.Contracts, a.JobsRunning, a.JobsDelivered, a.Kills, a.Losses));
    }

    /// <summary>The phone's screen for what an alert is about, where there is one. ⚠️ A phone looks in its menu for it: not all of them are there.</summary>
    private static string? Opens(OverviewAlert alert) => alert.Place switch
    {
        OverviewAlertPlace.Skills            => alert.CharacterId is { } id ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"characters/{id}") : "characters",
        OverviewAlertPlace.IndustryJobs      => "jobs",
        OverviewAlertPlace.StandingBuyOrders => "orders",
        OverviewAlertPlace.Contracts         => "contracts",
        OverviewAlertPlace.Mail              => "mail",
        OverviewAlertPlace.CorpStructures    => "structures",
        OverviewAlertPlace.MercenaryDens     => "dens",
        OverviewAlertPlace.Pi or OverviewAlertPlace.PiCharacters => "planets",
        OverviewAlertPlace.None when alert.DismissKey is not null => "alarms",
        _ => null,
    };

    public Task<bool> DismissAlertAsync(string key, CancellationToken ct) => alerts.DismissAsync(key, ct);
}
