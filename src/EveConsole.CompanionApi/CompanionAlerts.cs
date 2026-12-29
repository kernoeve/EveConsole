using System.Text.Json;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>
/// Which of the Overview's alerts are news: those that were not there at the last look, or stand for more than they did then.
///
/// <para>⚠️ What there was at the last look is the database's. Any PC on it may answer the phones next, and EVE Console may have been closed
/// for a while: what has come up since is told then, and nothing twice. The same for what is over, which stays there for a while: the PC that
/// sees it first may not be the one the phone asks.</para>
/// </summary>
public sealed class CompanionAlerts(CompanionFeed feed, AppPreferencesService preferences, IEnumerable<ICompanionScreen> screens)
{
    internal const string Key = "companion.alerts_seen";
    /// <summary>With nobody looking for longer than this, all there is would be news at once: it begins anew instead.</summary>
    private static readonly TimeSpan Forgotten = TimeSpan.FromDays(2);

    /// <param name="Since">When it was last news, or null for what was there when it began.</param>
    /// <param name="Over">When it was found gone, with nothing left to count.</param>
    private sealed record Seen(long Count, IReadOnlyList<string> States, DateTimeOffset? Since, DateTimeOffset? Over = null);
    private sealed record Look(DateTimeOffset At, Dictionary<string, Seen> Topics);

    /// <param name="IsNew">Found just now, and not at an earlier look or by another PC.</param>
    internal sealed record Found(NewsItem Item, bool IsNew);
    internal sealed record Gone(string Id, DateTimeOffset At, bool IsNew);

    /// <summary>What there is that was news at one time or is now, and what was and is over.</summary>
    internal async Task<(IReadOnlyList<Found> There, IReadOnlyList<Gone> Over)> LookAsync(CancellationToken ct = default)
    {
        var last = Read(await preferences.ReadFreshAsync(Key, ct).ConfigureAwait(false));
        var (alerts, isAll) = await feed.AlertsAsync(ct).ConfigureAwait(false);
        var now = AppClock.UtcNow;
        var known = last?.Topics ?? [];
        var began = last is null || now - last.At > Forgotten;

        var there = new List<Found>();
        var seen  = new Dictionary<string, Seen>(StringComparer.Ordinal);
        foreach (var about in alerts.Where(a => a.Topic.Length > 0).GroupBy(a => a.Topic, StringComparer.Ordinal))
        {
            var before = known.GetValueOrDefault(about.Key);
            var count  = about.Where(a => a.State.Length == 0).Sum(a => a.Count);
            var states = about.Select(a => a.State).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            var isNew  = !began && (before is null || count > before.Count || states.Except(before.States, StringComparer.Ordinal).Any());
            var since  = isNew ? now : before?.Since;
            seen[about.Key] = new(count, states, since);
            if (since is { } at) there.Add(new(Item(about.Key, [.. about], at), isNew));
        }

        var over = new List<Gone>();
        foreach (var (topic, before) in known)
        {
            if (seen.ContainsKey(topic)) continue;
            // ⚠️ Not over when it could not be looked up: it would be news again as soon as it can.
            if (before.Over is null && !isAll) { seen[topic] = before; continue; }
            // One that never was news is on no phone.
            if (before.Since is null || now - before.Over > CompanionNews.KeptFor) continue;
            var at = before.Over ?? now;
            seen[topic] = new(0, [], before.Since, at);
            over.Add(new(IdOf(topic), at, before.Over is null));
        }
        await preferences.SetAsync(Key, JsonSerializer.Serialize(new Look(now, seen))).ConfigureAwait(false);
        return (there, over);
    }

    private static string IdOf(string topic) => "overview:" + topic;

    private NewsItem Item(string topic, IReadOnlyList<OverviewAlert> alerts, DateTimeOffset at)
    {
        var opens = CompanionFeed.Opens(alerts[0]);
        var name  = screens.FirstOrDefault(s => s.Id == opens?.Split('/')[0])?.Name;
        return new(IdOf(topic), NewsKinds.Alert, name ?? OverviewText.Alerts, string.Join('\n', alerts.Select(a => a.Message)), at, opens);
    }

    private static Look? Read(string? kept)
    {
        if (kept is null) return null;
        try { return JsonSerializer.Deserialize<Look>(kept) is { Topics: not null } look && look.Topics.Values.All(s => s is { States: not null }) ? look : null; }
        catch (JsonException) { return null; }   // NOSONAR - written by another version: it begins anew
    }
}
