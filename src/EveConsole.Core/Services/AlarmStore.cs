using System.Globalization;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>Every alarm by name, the last firings and the alerts still up, newest first.</summary>
public sealed record AlarmList(List<Alarm> Alarms, List<AlarmEvent> Events, List<AlarmAlert> Alerts);

/// <summary>The alarms the Alarms tool makes and changes. What a change means to the checks running is <see cref="AlarmService"/>'s to be told.</summary>
public sealed class AlarmStore(IDbContextFactory<AppDbContext> dbFactory, AlarmPoster poster)
{
    public async Task<AlarmList> LoadAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return new AlarmList(
            await db.Alarms.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct).ConfigureAwait(false),
            await db.AlarmEvents.AsNoTracking()
                .OrderByDescending(e => e.Id).Take(200).ToListAsync(ct).ConfigureAwait(false),
            await db.AlarmAlerts.AsNoTracking().Where(a => !a.Dismissed)
                .OrderByDescending(a => a.Id).Take(200).ToListAsync(ct).ConfigureAwait(false));
    }

    /// <summary>An alarm, null when it is gone, and its actions in order.</summary>
    public async Task<(Alarm? Alarm, List<AlarmAction> Actions)> FindAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return (await db.Alarms.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct).ConfigureAwait(false),
                await db.AlarmActions.AsNoTracking().Where(a => a.AlarmId == id)
                    .OrderBy(a => a.Ordinal).ToListAsync(ct).ConfigureAwait(false));
    }

    /// <summary>The alarms of <paramref name="ids"/>, or every one when there are none, each with its actions.</summary>
    public async Task<List<(Alarm Alarm, IEnumerable<AlarmAction> Actions)>> WithActionsAsync(
        IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var query   = db.Alarms.AsNoTracking();
        if (ids.Count > 0) query = query.Where(a => ids.Contains(a.Id));
        var alarms  = await query.OrderBy(a => a.Name).ToListAsync(ct).ConfigureAwait(false);
        var actions = (await db.AlarmActions.AsNoTracking().ToListAsync(ct).ConfigureAwait(false)).ToLookup(a => a.AlarmId);
        return [.. alarms.Select(a => (a, actions[a.Id]))];
    }

    /// <summary>
    /// Writes an alarm as the editor has it, a new one when its id is 0, and its actions in place of the ones it had.
    /// Returns its id.
    /// </summary>
    public async Task<long> SaveAsync(Alarm edited, IReadOnlyList<AlarmAction> actions, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        Alarm alarm;
        var isNew = edited.Id == 0;
        if (isNew)
        {
            alarm = new Alarm { CreatedAt = AppClock.Now, CreatedBy = "user" };
            db.Alarms.Add(alarm);
        }
        else
        {
            alarm = await db.Alarms.FirstAsync(a => a.Id == edited.Id, ct).ConfigureAwait(false);
        }

        var conditionChanged = alarm.ConditionType != edited.ConditionType
                            || alarm.ConditionJson != edited.ConditionJson;

        alarm.Name            = edited.Name.Trim();
        alarm.ActiveFrom      = Clock(edited.ActiveFrom);
        alarm.ActiveThru      = Clock(edited.ActiveThru);
        alarm.Enabled         = edited.Enabled;
        alarm.ConditionType   = edited.ConditionType;
        alarm.ConditionJson   = edited.ConditionJson;
        alarm.Repeat          = edited.Repeat;
        alarm.PollSeconds     = Math.Max(MinPollSeconds, edited.PollSeconds);
        alarm.CooldownSeconds = Math.Max(0, edited.CooldownSeconds);
        alarm.LastError       = null;
        alarm.SendError       = null;

        // Changing what an alarm watches for makes its old seen-keys meaningless, so it
        // re-primes against the new condition instead of firing on the whole backlog.
        if (conditionChanged && !isNew)
        {
            alarm.Primed = false;
            await db.Database.ExecuteSqlRawAsync(
                """DELETE FROM "AlarmSeenKeys" WHERE "AlarmId" = {0}""", [edited.Id], ct).ConfigureAwait(false);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        await db.Database.ExecuteSqlRawAsync(
            """DELETE FROM "AlarmActions" WHERE "AlarmId" = {0}""", [alarm.Id], ct).ConfigureAwait(false);

        foreach (var a in actions)
            db.AlarmActions.Add(new AlarmAction { AlarmId = alarm.Id, Kind = a.Kind, ConfigJson = a.ConfigJson, Ordinal = a.Ordinal });

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return alarm.Id;
    }

    /// <summary>
    /// Adds alarms from an export as new ones, actions and all, and returns their ids. One identical to an alarm here,
    /// in name, check and its settings, is skipped.
    /// </summary>
    public async Task<List<long>> AddNewAsync(IEnumerable<AlarmTaskTransfer.AlarmEntry> entries, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var here = (await db.Alarms.AsNoTracking().ToListAsync(ct).ConfigureAwait(false))
                   .Select(a => (a.Name, a.ConditionType, a.ConditionJson)).ToHashSet();
        var ids = new List<long>();
        var destinations = await poster.DestinationsAsync(ct).ConfigureAwait(false);
        foreach (var e in entries)
        {
            var conditionJson = AlarmTaskTransfer.Text(e.Condition);
            if (!here.Add((e.Name, e.ConditionType, conditionJson))) continue;

            var alarm = new Alarm
            {
                Name            = e.Name,
                Enabled         = e.Enabled,
                ConditionType   = e.ConditionType,
                ConditionJson   = conditionJson,
                Repeat          = e.Repeat,
                PollSeconds     = Math.Max(MinPollSeconds, e.PollSeconds),
                CooldownSeconds = Math.Max(0, e.CooldownSeconds),
                ActiveFrom      = Clock(e.ActiveFrom),
                ActiveThru      = Clock(e.ActiveThru),
                CreatedAt       = AppClock.Now,
                CreatedBy       = "user",
            };
            db.Alarms.Add(alarm);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            var ordinal = 0;
            foreach (var a in e.Actions ?? [])
                db.AlarmActions.Add(new AlarmAction
                {
                    AlarmId = alarm.Id, Kind = a.Kind, Ordinal = ordinal++,
                    ConfigJson = a.Kind == AlarmActionKind.Send
                        ? AlarmPoster.ForImport(AlarmTaskTransfer.Text(a.Config), destinations) : AlarmTaskTransfer.Text(a.Config),
                });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            ids.Add(alarm.Id);
        }
        return ids;
    }

    /// <summary>Everything an alarm owns, then the alarm itself; {0} is its id.</summary>
    private static readonly string[] DeleteAlarmSql =
    [
        """DELETE FROM "AlarmActions"  WHERE "AlarmId" = {0}""",
        """DELETE FROM "AlarmSeenKeys" WHERE "AlarmId" = {0}""",
        """DELETE FROM "AlarmEvents"   WHERE "AlarmId" = {0}""",
        """DELETE FROM "AlarmAlerts"   WHERE "AlarmId" = {0}""",
        """DELETE FROM "Alarms"        WHERE "Id"      = {0}""",
    ];

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        foreach (var sql in DeleteAlarmSql)
            await db.Database.ExecuteSqlRawAsync(sql, [id], ct).ConfigureAwait(false);
    }

    /// <summary>Switches an alarm on or off as it is. The checks read it again on their next turn, on whichever PC they run.</summary>
    /// <returns>False when there is no such alarm.</returns>
    public async Task<bool> SetEnabledAsync(long id, bool enabled, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Alarms.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Enabled, enabled), ct).ConfigureAwait(false) > 0;
    }

    public async Task DismissAlertAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // ⚠️ A time, never its text: the column is a timestamp on PostgreSQL, which refuses text for one.
        DateTimeOffset? now = AppClock.UtcNow;
        await db.AlarmAlerts.Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Dismissed, true).SetProperty(a => a.DismissedAt, now), ct)
            .ConfigureAwait(false);
    }

    /// <summary>The service's own tick: anything lower would be a promise it cannot keep.</summary>
    private const int MinPollSeconds = 2;

    /// <summary>A time of day as it is stored, or null for none.</summary>
    private static string? Clock(string? text) =>
        Alarm.ParseClock(text) is { } time ? time.ToString(@"hh\:mm", CultureInfo.InvariantCulture) : null;
}
