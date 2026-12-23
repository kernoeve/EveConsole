using System.Net.Http;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.AlarmCheck.Checks;

namespace EveConsole.Tools.AlarmCheck;

/// <summary>
/// The scheduler: when a task is due, what it is due again after, and what a run does. A task one
/// day late posts a monthly report into the wrong month; one that runs twice posts it twice.
///
/// <para>Every schedule is on EVE time (UTC), on purpose: a corporation's members are in many time
/// zones, and the game's own day turns over at 11:00 EVE for all of them. So the PC's own time zone,
/// and its daylight-saving changes, must not move a run — checked below across a spring and an
/// autumn change.</para>
/// </summary>
internal static class ScheduleChecks
{
    private static World _w = null!;

    // Sunday 13 December 2026, EVE time.
    private static readonly DateTime Sun = new(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc);

    public static async Task RunAsync(World w)
    {
        _w = w;
        Due();
        Upcoming();
        Describe();
        await ServiceAsync();
        Calendar();
    }

    private static ScheduledTask Weekly(int mask, int minutes, DateTime? last = null) => new()
    {
        Kind = ScheduleKind.Weekly, DaysOfWeek = mask, TimeOfDayMinutes = minutes, LastRunUtc = last is { } l ? new DateTimeOffset(l, TimeSpan.Zero) : null,
    };

    private static ScheduledTask Monthly(int day, int minutes, bool skip = false, DateTime? last = null) => new()
    {
        Kind = ScheduleKind.Monthly, DayOfMonth = day, TimeOfDayMinutes = minutes, SkipIfMissed = skip,
        LastRunUtc = last is { } l ? new DateTimeOffset(l, TimeSpan.Zero) : null,
    };

    private const int Mon = 1 << 1, Thu = 1 << 4;

    // ── Due ────────────────────────────────────────────────────────────────────

    private static void Due()
    {
        var monThu = Weekly(Mon | Thu, 11 * 60);
        Check("weekly: not on a day not ticked", !ScheduleDue.IsDue(monThu, Sun.AddHours(12)));
        Check("weekly: not before its time", !ScheduleDue.IsDue(monThu, Sun.AddDays(1).AddHours(10).AddMinutes(59)));
        Check("weekly: at its time", ScheduleDue.IsDue(monThu, Sun.AddDays(1).AddHours(11)));
        Check("weekly: and after it, the same day", ScheduleDue.IsDue(monThu, Sun.AddDays(1).AddHours(23)));
        var ran = Weekly(Mon | Thu, 11 * 60, Sun.AddDays(1).AddHours(11));
        Check("weekly: not twice the same day", !ScheduleDue.IsDue(ran, Sun.AddDays(1).AddHours(18)));
        Check("weekly: a day missed entirely is gone: not on Tuesday for Monday", !ScheduleDue.IsDue(Weekly(Mon, 11 * 60, Sun.AddDays(-6)), Sun.AddDays(2).AddHours(12)));
        Check("weekly: switched off is never due", !ScheduleDue.IsDue(new ScheduledTask { Enabled = false, Kind = ScheduleKind.Weekly }, Sun.AddHours(23)));
        Check("unknown kind: never due", !ScheduleDue.IsDue(new ScheduledTask { Kind = "fortnightly" }, Sun));

        // Monthly: from the day onward, once in the month; or only on the day if missed runs are skipped.
        Check("monthly: due from its day", ScheduleDue.IsDue(Monthly(13, 8 * 60), Sun.AddHours(8)));
        Check("monthly: caught up later in the month", ScheduleDue.IsDue(Monthly(10, 8 * 60), Sun.AddHours(1)));
        Check("monthly: not when missed runs are skipped", !ScheduleDue.IsDue(Monthly(10, 8 * 60, skip: true), Sun.AddHours(1)));
        Check("monthly: once a month", !ScheduleDue.IsDue(Monthly(10, 8 * 60, last: Sun.AddDays(-3)), Sun.AddHours(9)));
        Check("monthly: and again the next", ScheduleDue.IsDue(Monthly(10, 8 * 60, last: Sun.AddDays(-3)), new DateTime(2027, 1, 10, 8, 0, 0, DateTimeKind.Utc)));
        Check("monthly: the same month a year on is a new month", ScheduleDue.IsDue(Monthly(10, 8 * 60, last: Sun.AddDays(-3)), Sun.AddYears(1)));
        Check("monthly: the 31st in February is its last day",
            ScheduleDue.IsDue(Monthly(31, 0), new DateTime(2027, 2, 28, 0, 0, 0, DateTimeKind.Utc))
            && !ScheduleDue.IsDue(Monthly(31, 0), new DateTime(2027, 2, 27, 23, 59, 0, DateTimeKind.Utc))
            && ScheduleDue.IsDue(Monthly(31, 0), new DateTime(2028, 2, 29, 0, 0, 0, DateTimeKind.Utc))
            && !ScheduleDue.IsDue(Monthly(31, 0), new DateTime(2028, 2, 28, 23, 0, 0, DateTimeKind.Utc)));

        var feb29 = new ScheduledTask { Kind = ScheduleKind.Yearly, MonthOfYear = 2, DayOfMonth = 29, TimeOfDayMinutes = 60 };
        Check("yearly: 29 February in a common year is the 28th", ScheduleDue.IsDue(feb29, new DateTime(2027, 2, 28, 1, 0, 0, DateTimeKind.Utc)));
        Check("yearly: and the 29th in a leap year", !ScheduleDue.IsDue(feb29, new DateTime(2028, 2, 28, 23, 0, 0, DateTimeKind.Utc))
                                                    && ScheduleDue.IsDue(feb29, new DateTime(2028, 2, 29, 1, 0, 0, DateTimeKind.Utc)));
        feb29.LastRunUtc = new DateTimeOffset(2027, 2, 28, 1, 0, 0, TimeSpan.Zero);
        Check("yearly: once a year", !ScheduleDue.IsDue(feb29, new DateTime(2027, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
        feb29.SkipIfMissed = true;
        Check("yearly: skipped when missed", !ScheduleDue.IsDue(feb29, new DateTime(2028, 3, 1, 0, 0, 0, DateTimeKind.Utc)));
        Check("yearly: a month out of range is December", ScheduleDue.IsDue(new ScheduledTask { Kind = ScheduleKind.Yearly, MonthOfYear = 13, DayOfMonth = 1 }, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));

        var hourly = new ScheduledTask { Kind = ScheduleKind.Interval, IntervalMinutes = 60 };
        Check("interval: never run is due at once", ScheduleDue.IsDue(hourly, Sun));
        hourly.LastRunUtc = new DateTimeOffset(Sun, TimeSpan.Zero);
        Check("interval: not before its gap", !ScheduleDue.IsDue(hourly, Sun.AddMinutes(59)));
        Check("interval: after the PC slept for two days, one run, not forty-eight", ScheduleDue.IsDue(hourly, Sun.AddDays(2)));
        Check("interval: a gap of nothing is a minute", ScheduleDue.IsDue(new ScheduledTask { Kind = ScheduleKind.Interval, IntervalMinutes = 0, LastRunUtc = new DateTimeOffset(Sun, TimeSpan.Zero) }, Sun.AddMinutes(1)));
    }

    // ── What the calendar shows coming ─────────────────────────────────────────

    private static void Upcoming()
    {
        var mon = Sun.AddDays(1);
        var runs = ScheduleDue.Upcoming(Weekly(Mon | Thu, 11 * 60), Sun, mon, mon.AddDays(14));
        Check("upcoming: weekly on its days at its time",
            runs.SequenceEqual([mon.AddHours(11), mon.AddDays(3).AddHours(11), mon.AddDays(7).AddHours(11), mon.AddDays(10).AddHours(11)]),
            string.Join(", ", runs.Select(r => r.ToString("ddd d HH:mm"))));

        var due = ScheduleDue.Upcoming(Weekly(127, 60), Sun.AddHours(5), Sun, Sun.AddDays(2));
        Check("upcoming: due now shows now, and today is not shown twice",
            due.SequenceEqual([Sun.AddHours(5), Sun.AddDays(1).AddHours(1)]), string.Join(", ", due.Select(r => r.ToString("ddd d HH:mm"))));

        var month = ScheduleDue.Upcoming(Monthly(31, 9 * 60), new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                                         new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        Check("upcoming: the 31st, each month's last day where it has none",
            month.Select(d => d.ToString("MM-dd")).SequenceEqual(["01-31", "02-28", "03-31", "04-30"]), string.Join(", ", month.Select(d => d.ToString("MM-dd"))));

        var interval = new ScheduledTask { Kind = ScheduleKind.Interval, IntervalMinutes = 90, LastRunUtc = new DateTimeOffset(Sun.AddMinutes(-30), TimeSpan.Zero) };
        var every = ScheduleDue.Upcoming(interval, Sun, Sun.AddHours(2), Sun.AddHours(6));
        Check("upcoming: an interval from its last run, from the window's start",
            every.SequenceEqual([Sun.AddHours(2.5), Sun.AddHours(4), Sun.AddHours(5.5)]), string.Join(", ", every.Select(r => r.ToString("HH:mm"))));
        Check("upcoming: nothing for a task switched off, or a window gone by",
            ScheduleDue.Upcoming(new ScheduledTask { Enabled = false }, Sun, Sun, Sun.AddDays(1)).Count == 0
            && ScheduleDue.Upcoming(Weekly(127, 0), Sun.AddDays(2), Sun, Sun.AddDays(1)).Count == 0);

        // Across the weekends European and American clocks change in 2027 (28 March, 14 March,
        // 31 October, 7 November): every day still has exactly one run, at 01:30 EVE.
        foreach (var start in new[] { new DateTime(2027, 3, 12), new DateTime(2027, 3, 26), new DateTime(2027, 10, 29), new DateTime(2027, 11, 5) })
        {
            var from = DateTime.SpecifyKind(start, DateTimeKind.Utc);
            var daily = ScheduleDue.Upcoming(Weekly(127, 90), from, from, from.AddDays(4));
            Check($"daylight saving: a daily run stays on EVE time across {start:d MMM}",
                daily.Count == 4 && daily.All(d => d.TimeOfDay == new TimeSpan(1, 30, 0)) && daily.Select(d => d.Date).Distinct().Count() == 4,
                string.Join(", ", daily.Select(d => d.ToString("d HH:mm"))));
        }
    }

    private static void Describe()
    {
        Check("describe: every day", ScheduleDue.Describe(Weekly(127, 11 * 60 + 5)) == string.Format(AlarmsText.ScheduleWeeklyAt, AlarmsText.ScheduleEveryDay, "11:05 EVE"));
        Check("describe: named days", ScheduleDue.Describe(Weekly(Mon | Thu, 0)) == string.Format(AlarmsText.ScheduleWeeklyAt, $"{AlarmsText.DayMon}, {AlarmsText.DayThu}", "00:00 EVE"));
        Check("describe: no days", ScheduleDue.Describe(Weekly(0, 0)).Contains(AlarmsText.ScheduleNoDays, StringComparison.Ordinal));
        Check("describe: hours", ScheduleDue.Describe(new ScheduledTask { Kind = ScheduleKind.Interval, IntervalMinutes = 120 }) == string.Format(AlarmsText.ScheduleEveryHours, 2));
        Check("describe: minutes", ScheduleDue.Describe(new ScheduledTask { Kind = ScheduleKind.Interval, IntervalMinutes = 45 }) == string.Format(AlarmsText.ScheduleEveryMinutes, 45));
        Check("describe: monthly", ScheduleDue.Describe(Monthly(5, 600)) == string.Format(AlarmsText.ScheduleMonthlyAt, 5, "10:00 EVE"));
        for (var m = 1; m <= 12; m++)
            Check($"describe: yearly in month {m}", ScheduleDue.Describe(new ScheduledTask { Kind = ScheduleKind.Yearly, MonthOfYear = m, DayOfMonth = 1 }).Length > 0);
        Check("describe: an unknown kind", ScheduleDue.Describe(new ScheduledTask { Kind = "x" }) == "—");
    }

    // ── Running, on the check's own clock ──────────────────────────────────────

    private static async Task ServiceAsync()
    {
        var scheduler = _w.Get<SchedulerService>();
        var clock = Sun.AddDays(1).AddHours(10);   // Monday 10:00
        SchedulerService.ClockForChecks = () => clock;
        var changed = 0;
        scheduler.TasksChanged += () => changed++;

        var posts = new List<string>();
        World.Web.Map("hooks.slack.com", HttpMethod.Post, "services/made/up/hook", call =>
        {
            lock (posts) posts.Add(call.Body);
            return FakeResponse.Text("ok");
        });
        World.Web.Map("discord.com", HttpMethod.Post, "api/webhooks/{}/{}", call =>
        {
            lock (posts) posts.Add("discord:" + call.Body);
            return new FakeResponse { Status = 204, Body = "" };
        });

        await _w.ClearAsync("AlarmAlerts", "ScheduledTasks", "SlackWebhooks", "DiscordWebhooks");
        ScheduledTask? alert = null, monthly = null, interval = null, slack = null, discord = null, empty = null;
        await _w.WithAsync(db =>
        {
            db.SlackWebhooks.Add(new SlackWebhook { Id = 1, Name = "Made-up channel", Url = "https://hooks.slack.com/services/made/up/hook" });
            db.DiscordWebhooks.Add(new DiscordWebhook { Id = 1, Name = "Made-up server", Url = "https://discord.com/api/webhooks/123456/made-up-token" });
            db.ScheduledTasks.Add(alert = new ScheduledTask
            {
                Name = "Fuel reminder", Kind = ScheduleKind.Weekly, DaysOfWeek = Mon | Thu, TimeOfDayMinutes = 11 * 60, TaskType = ScheduledTaskType.RaiseAlert,
                Config = new ScheduledTaskConfig { AlertText = "  Check the fuel bays  " }.ToJson(),
            });
            db.ScheduledTasks.Add(monthly = new ScheduledTask
            {
                Name = "", Kind = ScheduleKind.Monthly, DayOfMonth = 1, TimeOfDayMinutes = 0, SkipIfMissed = true, TaskType = ScheduledTaskType.RaiseAlert,
                Config = new ScheduledTaskConfig { AlertText = "Monthly" }.ToJson(),
            });
            db.ScheduledTasks.Add(interval = new ScheduledTask
            {
                Name = "Hourly", Kind = ScheduleKind.Interval, IntervalMinutes = 60, TaskType = ScheduledTaskType.RaiseAlert,
                Config = new ScheduledTaskConfig { AlertText = "Tick", AlertTitle = "Hourly tick" }.ToJson(),
                LastRunUtc = new DateTimeOffset(clock.AddMinutes(50), TimeSpan.Zero),
            });
            db.ScheduledTasks.Add(slack = new ScheduledTask
            {
                Name = "Slack post", Kind = ScheduleKind.Weekly, DaysOfWeek = Mon, TimeOfDayMinutes = 12 * 60, TaskType = ScheduledTaskType.SlackPost,
                Config = new ScheduledTaskConfig { DestinationKind = SlackDestination.KindWebhook, DestinationId = "1", Blocks = [new MessageBlock { Text = "Good morning, made-up corp." }] }.ToJson(),
            });
            db.ScheduledTasks.Add(discord = new ScheduledTask
            {
                Name = "Discord post", Kind = ScheduleKind.Weekly, DaysOfWeek = Mon, TimeOfDayMinutes = 12 * 60, TaskType = ScheduledTaskType.SlackPost,
                Config = new ScheduledTaskConfig { DestinationKind = SlackDestination.KindDiscord, DestinationId = "1", Blocks = [new MessageBlock { Text = "Hello, made-up server." }] }.ToJson(),
            });
            db.ScheduledTasks.Add(empty = new ScheduledTask
            {
                Name = "Says nothing", Kind = ScheduleKind.Weekly, DaysOfWeek = Mon, TimeOfDayMinutes = 12 * 60, TaskType = ScheduledTaskType.RaiseAlert,
                Config = new ScheduledTaskConfig().ToJson(),
            });
        });

        async Task<ScheduledTask> Task_(int id) => await _w.ReadAsync(db => db.ScheduledTasks.AsNoTracking().FirstAsync(t => t.Id == id));
        Task<List<AlarmAlert>> Alerts() => _w.ReadAsync(db => db.AlarmAlerts.AsNoTracking().OrderBy(a => a.Id).ToListAsync());

        await scheduler.RunDueAsync();
        Check("run: nothing at 10:00 on Monday", (await Alerts()).Count == 0 && changed == 0);

        clock = Sun.AddDays(1).AddHours(11).AddMinutes(1);
        await scheduler.RunDueAsync();
        var a = await Alerts();
        Check("run: the weekly alert at 11:01, its words trimmed, titled by the task",
            a.Count == 1 && a[0].Title == "Fuel reminder" && a[0].Body == "Check the fuel bays" && a[0].CreatedAt == new DateTimeOffset(clock, TimeSpan.Zero),
            string.Join(" | ", a.Select(x => $"{x.Title}: {x.Body}")));
        var ran = await Task_(alert!.Id);
        Check("run: its last run and result are kept", ran.LastRunUtc == new DateTimeOffset(clock, TimeSpan.Zero) && ran.LastResult == AlarmsText.RunAlertRaised);
        Check("run: open views are told", changed == 1);

        clock = Sun.AddDays(1).AddHours(11).AddMinutes(55);
        await scheduler.RunDueAsync();
        Check("run: the interval task an hour after its last run, and nothing twice",
            (await Alerts()).Select(x => x.Title).SequenceEqual(["Fuel reminder", "Hourly tick"]), string.Join(", ", (await Alerts()).Select(x => x.Title)));

        clock = Sun.AddDays(1).AddHours(12).AddMinutes(1);
        await scheduler.RunDueAsync();
        var slackRun = await Task_(slack!.Id);
        Check("run: a Slack webhook post goes out", posts.Any(p => p.Contains("Good morning, made-up corp.", StringComparison.Ordinal)) && slackRun.LastRunUtc is not null,
            $"{slackRun.LastResult} | {string.Join(" ", posts)}");
        var discordRun = await Task_(discord!.Id);
        Check("run: a Discord webhook post goes out", posts.Any(p => p.StartsWith("discord:", StringComparison.Ordinal) && p.Contains("Hello, made-up server.", StringComparison.Ordinal)),
            $"{discordRun.LastResult} | {string.Join(" ", posts)}");
        var nothing = await Task_(empty!.Id);
        Check("run: an alert with no words says so, and counts as run", nothing.LastResult == AlarmsText.RunNoAlertText && nothing.LastRunUtc is not null);

        // The PC sleeps from Monday afternoon to Thursday morning: Thursday's run is at Thursday's time, once.
        var before = (await Alerts()).Count(x => x.Title == "Fuel reminder");
        clock = Sun.AddDays(4).AddHours(9);
        await scheduler.RunDueAsync();
        Check("sleep: woken before Thursday's time, nothing owed for the days asleep", (await Alerts()).Count(x => x.Title == "Fuel reminder") == before);
        Check("sleep: but one hourly run for the whole sleep", (await Alerts()).Count(x => x.Title == "Hourly tick") == 2);
        clock = Sun.AddDays(4).AddHours(11);
        await scheduler.RunDueAsync();
        await scheduler.RunDueAsync();
        Check("sleep: Thursday's run at its time, once", (await Alerts()).Count(x => x.Title == "Fuel reminder") == before + 1);

        // A monthly task on the 1st, skipped if missed: asleep over the 1st, it waits for next month.
        clock = new DateTime(2027, 1, 2, 9, 0, 0, DateTimeKind.Utc);
        await scheduler.RunDueAsync();
        Check("sleep: a monthly run skipped if missed is not run late", (await Task_(monthly!.Id)).LastRunUtc is null);
        clock = new DateTime(2027, 2, 1, 0, 5, 0, DateTimeKind.Utc);
        await scheduler.RunDueAsync();
        var m = await Alerts();
        Check("run: on the day, and with no name the alert has the default title",
            (await Task_(monthly.Id)).LastRunUtc is not null && m[^1].Title is { Length: > 0 } t && t != "" && m.Any(x => x.Body == "Monthly"), m[^1].Title);

        // One task run by hand, and the kinds of failure it reports.
        var now = clock;
        Check("run one: an unknown type is noted, not failed",
            await scheduler.RunOneAsync(new ScheduledTask { TaskType = "carrier_pigeon" }, now) is (true, var u) && u == string.Format(AlarmsText.RunUnknownType, "carrier_pigeon"));
        Check("run one: a post with no sections", await scheduler.RunOneAsync(new ScheduledTask { TaskType = ScheduledTaskType.SlackPost, Config = "{}" }, now) is (true, var e) && e == AlarmsText.RunNoSections);
        var noHook = new ScheduledTaskConfig { DestinationKind = SlackDestination.KindDiscord, DestinationId = "x", Blocks = [new MessageBlock { Text = "hi" }] }.ToJson();
        Check("run one: a Discord post with no webhook fails", await scheduler.RunOneAsync(new ScheduledTask { TaskType = ScheduledTaskType.SlackPost, Config = noHook }, now) is (false, _));
        var goneHook = new ScheduledTaskConfig { DestinationKind = SlackDestination.KindDiscord, DestinationId = "99", Blocks = [new MessageBlock { Text = "hi" }] }.ToJson();
        Check("run one: a Discord webhook deleted since fails",
            await scheduler.RunOneAsync(new ScheduledTask { TaskType = ScheduledTaskType.SlackPost, Config = goneHook }, now) is (false, var g) && g.Contains(AlarmsText.RunWebhookDeleted, StringComparison.Ordinal));
        var goneSlack = new ScheduledTaskConfig { DestinationKind = SlackDestination.KindWebhook, DestinationId = "99", Blocks = [new MessageBlock { Text = "hi" }] }.ToJson();
        Check("run one: a Slack webhook deleted since fails", await scheduler.RunOneAsync(new ScheduledTask { TaskType = ScheduledTaskType.SlackPost, Config = goneSlack }, now) is (false, _));
        var emptyText = new ScheduledTaskConfig { DestinationKind = SlackDestination.KindWebhook, DestinationId = "1", Blocks = [new MessageBlock { Text = "" }] }.ToJson();
        Check("run one: a post that renders to nothing posts nothing", await scheduler.RunOneAsync(new ScheduledTask { TaskType = ScheduledTaskType.SlackPost, Config = emptyText }, now) is (true, _));
        var staticOnly = new ScheduledTaskConfig { DestinationKind = SlackDestination.KindWebhook, DestinationId = "1", SkipIfNoDynamicContent = true, Blocks = [new MessageBlock { Text = "only words" }] }.ToJson();
        Check("run one: a post of words alone is skipped when only news is wanted",
            await scheduler.RunOneAsync(new ScheduledTask { TaskType = ScheduledTaskType.SlackPost, Config = staticOnly }, now) is (true, var sk) && sk == AlarmsText.RunNothingDynamic);

        scheduler.Start();
        scheduler.Start();   // twice is one loop
        scheduler.Stop();
        scheduler.Stop();
        SchedulerService.ClockForChecks = null;
    }

    // ── The calendar ───────────────────────────────────────────────────────────

    private static void Calendar()
    {
        var opened = new List<int>();
        var cal = new SchedulerCalendarViewModel(opened.Add);
        cal.SetTasks(
        [
            new ScheduledTask { Id = 1, Name = "Daily", Kind = ScheduleKind.Weekly, DaysOfWeek = 127, TimeOfDayMinutes = 23 * 60 + 59 },
            new ScheduledTask { Id = 2, Name = "Often", Kind = ScheduleKind.Interval, IntervalMinutes = 20, TaskType = ScheduledTaskType.RaiseAlert },
            new ScheduledTask { Id = 3, Name = "Off", Enabled = false, Kind = ScheduleKind.Weekly },
        ]);
        cal.SetMonthHeight(600);
        Check("calendar: a month of days, with the daily task on them",
            cal.IsMonth && cal.MonthCells.Count >= 28 && cal.MonthCells.Count(c => c.Chips.Any(x => x.Name == "Daily")) >= 1, $"{cal.MonthCells.Count}");
        Check("calendar: a task switched off is not shown", cal.MonthCells.All(c => c.Chips.All(x => x.Name != "Off")));
        // ⚠️ A day with several runs in it, not the first day shown: today may have one run left (the
        // check failed at 23:56, when the next run was already tomorrow), and one run has no count.
        var chip = cal.MonthCells.SelectMany(c => c.Chips).FirstOrDefault(x => x.Name == "Often" && x.CountText.Length > 0);
        Check("calendar: a task many times a day is one chip with a count",
              chip is { IsAlert: true } && cal.MonthCells.All(c => c.Chips.Count(x => x.Name == "Often") <= 1), chip?.CountText ?? "(none)");
        chip?.OpenCommand.Execute().Subscribe();
        Check("calendar: a chip opens its task", opened.Contains(2));
        var title = cal.Title;
        cal.NextCommand.Execute().Subscribe();
        Check("calendar: next month", cal.Title != title);
        cal.PreviousCommand.Execute().Subscribe();
        cal.ShowWeekCommand.Execute().Subscribe();
        Check("calendar: a week of hours", cal.IsWeek && cal.IsHourGrid && cal.DayHeaders.Count == 7 && cal.HourRows.Count == 24, $"{cal.DayHeaders.Count} {cal.HourRows.Count}");
        cal.NextCommand.Execute().Subscribe();
        cal.ShowDayCommand.Execute().Subscribe();
        Check("calendar: a day of hours", cal.IsDay && cal.DayHeaders.Count == 1);
        cal.PreviousCommand.Execute().Subscribe();
        cal.TodayCommand.Execute().Subscribe();
        cal.ShowMonthCommand.Execute().Subscribe();
        cal.MonthCells.FirstOrDefault()?.OpenCommand.Execute().Subscribe();
        Check("calendar: a day's cell opens that day", cal.IsDay);
    }
}
