using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>The tasks the Scheduler tool makes and changes. Running them is <see cref="SchedulerService"/>'s.</summary>
public sealed class ScheduledTaskStore(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>Every task, by name.</summary>
    public async Task<List<ScheduledTask>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.ScheduledTasks.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<ScheduledTask?> FindAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.ScheduledTasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
    }

    /// <summary>Writes a task as the editor has it, a new one when its id is 0; when it last ran is left alone. Returns its id.</summary>
    public async Task<int> SaveAsync(ScheduledTask edited, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        ScheduledTask row;
        if (edited.Id == 0)
        {
            row = new ScheduledTask();
            db.ScheduledTasks.Add(row);
        }
        else
        {
            row = await db.ScheduledTasks.FirstAsync(t => t.Id == edited.Id, ct).ConfigureAwait(false);
        }

        row.Name             = edited.Name;
        row.Enabled          = edited.Enabled;
        row.Kind             = edited.Kind;
        row.IntervalMinutes  = edited.IntervalMinutes;
        row.DaysOfWeek       = edited.DaysOfWeek;
        row.TimeOfDayMinutes = edited.TimeOfDayMinutes;
        row.DayOfMonth       = edited.DayOfMonth;
        row.MonthOfYear      = edited.MonthOfYear;
        row.SkipIfMissed     = edited.SkipIfMissed;
        row.TaskType         = edited.TaskType;
        row.Config           = edited.Config;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return row.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = await db.ScheduledTasks.FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (row is null) return;
        db.ScheduledTasks.Remove(row);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Adds the tasks not here already, a task being the same when its name, type and settings are. Returns how many were added.</summary>
    public async Task<int> AddNewAsync(IEnumerable<ScheduledTask> tasks, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var here = (await db.ScheduledTasks.AsNoTracking().ToListAsync(ct).ConfigureAwait(false))
                   .Select(t => (t.Name, t.TaskType, t.Config)).ToHashSet();
        var added = 0;
        foreach (var t in tasks)
        {
            if (!here.Add((t.Name, t.TaskType, t.Config))) continue;
            db.ScheduledTasks.Add(t);
            added++;
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return added;
    }

    /// <summary>Counts a run started by hand as the task's last one.</summary>
    public async Task RecordRunAsync(int id, DateTime ranUtc, string result, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = await db.ScheduledTasks.FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (row is null) return;
        row.LastRunUtc = ranUtc;
        row.LastResult = result;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
