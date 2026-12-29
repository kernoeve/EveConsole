using System.Text.Json;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// Says that somebody has seen to an alarm, on whichever PC or phone it was: what the other phones show of it can go.
/// <para>⚠️ Only said, like every <see cref="ClientSignals">signal</see>, and kept nowhere: what quiets an alarm is the row that was written before.</para>
/// </summary>
internal static class AlarmsOver
{
    /// <summary>A situation that was acknowledged.</summary>
    public static Task SayAsync(ClientSignals signals, long alarmId, string scopeKey, string episode) =>
        PublishAsync(signals, new() { AlarmId = alarmId, ScopeKey = scopeKey, Episode = episode });

    /// <summary>One firing of an alarm, whose window or alert was put away.</summary>
    public static Task SayAsync(ClientSignals signals, long eventId) =>
        eventId > 0 ? PublishAsync(signals, new() { EventId = eventId }) : Task.CompletedTask;

    private static Task PublishAsync(ClientSignals signals, AlarmSignal over)
    {
        over.Kind = AlarmSignal.OverKind;
        // To the end: what it is about is written already.
        return signals.PublishAsync(JsonSerializer.Serialize(over), CancellationToken.None);
    }

    /// <summary>Puts an alert away for good.</summary>
    public static async Task DismissAlertAsync(IDbContextFactory<AppDbContext> dbFactory, ClientSignals signals, long id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // ⚠️ A time, never its text: the column is a timestamp on PostgreSQL, which refuses text for one.
        DateTimeOffset? now = AppClock.UtcNow;
        await db.AlarmAlerts.Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Dismissed, true).SetProperty(a => a.DismissedAt, now), ct).ConfigureAwait(false);
        await SayAsync(signals, await db.AlarmAlerts.Where(a => a.Id == id).Select(a => a.AlarmEventId).FirstOrDefaultAsync(ct).ConfigureAwait(false)).ConfigureAwait(false);
    }
}
