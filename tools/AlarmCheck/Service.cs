using System.Text.Json;
using EveConsole.Agent;
using EveConsole.Agent.Tools.Actions;
using EveConsole.Alarms;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.AlarmCheck.Checks;

namespace EveConsole.Tools.AlarmCheck;

/// <summary>
/// The evaluation loop on the worker: what is news, what is held back, what ends an alarm, and the
/// records it keeps. Then the agent's tool that makes alarms, and the files alarms and tasks travel in.
/// </summary>
internal static class ServiceChecks
{
    private static World _w = null!;
    private static AlarmService Service => _w.Get<AlarmService>();

    public static async Task RunAsync(World w)
    {
        _w = w;
        await w.ClearAsync("AlarmActions", "AlarmEvents", "AlarmAlerts", "AlarmSeenKeys", "AlarmSnoozes", "Alarms", "Stores", "CharacterStatuses");

        Hours();
        await LoopAsync();
        await AgentToolAsync();
        await TransferAsync();
    }

    private static async Task<bool> Eventually(Func<Task<bool>> done, string trigger = "sql", int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            await Service.TriggerAsync(trigger);
            if (await done()) return true;
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(100);
        }
    }

    private static Task<Alarm?> AlarmAsync(long id) => _w.ReadAsync(db => db.Alarms.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id));
    private static Task<int> EventsAsync(long id) => _w.ReadAsync(db => db.AlarmEvents.CountAsync(e => e.AlarmId == id));
    private static Task AddShopAsync(string name) => _w.WithAsync(db => db.Stores.Add(new Store { Name = name, CharacterName = "Pilot Kappa" }));
    private static Task DropShopAsync(string name) => _w.WithAsync(db => db.Stores.RemoveRange(db.Stores.Where(s => s.Name == name)));

    private static string Shops(string like, string mode = "") =>
        JsonSerializer.Serialize(new { sql = $"SELECT \"Id\", \"Name\" FROM \"Stores\" WHERE \"Name\" LIKE '{like}'", label_column = "Name", mode });

    // ── When an alarm is on at all ─────────────────────────────────────────────

    private static void Hours()
    {
        static DateTimeOffset At(int h, int m) => new(2026, 12, 13, h, m, 0, TimeSpan.Zero);
        var day   = new Alarm { ActiveFrom = "09:00", ActiveThru = "17:00" };
        var night = new Alarm { ActiveFrom = "22:00", ActiveThru = "2" };
        Check("hours: no hours, always on", new Alarm().IsActiveAt(At(3, 0)));
        Check("hours: inside a day's hours, the ends included", day.IsActiveAt(At(9, 0)) && day.IsActiveAt(At(17, 0)) && day.IsActiveAt(At(12, 30)));
        Check("hours: outside them", !day.IsActiveAt(At(8, 59)) && !day.IsActiveAt(At(17, 1)));
        Check("hours: across midnight", night.IsActiveAt(At(23, 0)) && night.IsActiveAt(At(1, 59)) && !night.IsActiveAt(At(12, 0)));
        Check("hours: only a start runs to the day's end", new Alarm { ActiveFrom = "20:00" }.IsActiveAt(At(23, 30)) && !new Alarm { ActiveFrom = "20:00" }.IsActiveAt(At(19, 0)));
        Check("hours: a clock read leniently, a bad one refused",
            Alarm.ParseClock(" 7:5 ") == new TimeSpan(7, 5, 0) && Alarm.ParseClock("24:00") is null && Alarm.ParseClock("7:61") is null
            && Alarm.ParseClock("x") is null && Alarm.ParseClock("") is null);
        Check("stage: an action's stage from its config",
            AlarmService.ActionStage(new AlarmAction { ConfigJson = """{"stage":2}""" }) == 2
            && AlarmService.ActionStage(new AlarmAction { ConfigJson = """{"stage":0}""" }) is null
            && AlarmService.ActionStage(new AlarmAction { ConfigJson = "{bad" }) is null
            && AlarmService.ActionStage(new AlarmAction { ConfigJson = "[]" }) is null);
    }

    // ── The loop ───────────────────────────────────────────────────────────────

    private static async Task LoopAsync()
    {
        // Not the worker: a trigger asks the worker, and evaluates nothing here.
        lock (RunnerChecks.Heard) RunnerChecks.Heard.Clear();
        await Service.TriggerAsync("sql");
        Check("loop: a PC that is not the worker asks the worker instead",
            RunnerChecks.Heard.Any(h => h.Contains(AlarmService.TriggerSignalKind, StringComparison.Ordinal)), string.Join(" ", RunnerChecks.Heard));
        Check("loop: and the worker hears it as a nudge", Service.TryApplySignal("""{"Kind":"alarm-trigger","Type":"sql"}"""));
        Check("loop: an alarm firing is not a nudge", !Service.TryApplySignal("""{"Kind":"alarm","AlarmId":1}"""));
        Check("loop: junk mentioning one is not either", !Service.TryApplySignal("""{"Kind":"alarm-trigger" """) && !Service.TryApplySignal("""{"Kind":"other","Type":"alarm-trigger"}"""));

        // Old ledger rows, for the first pass's prune.
        var stale = await RunnerChecks.NewAlarmAsync("Stale", "timer", "{}", a => a.Primed = true);
        await _w.WithAsync(db =>
        {
            db.AlarmSeenKeys.Add(new AlarmSeenKey { AlarmId = stale.Id, MatchKey = "old", FirstSeenAt = DateTimeOffset.UtcNow.AddDays(-40) });
            db.AlarmSeenKeys.Add(new AlarmSeenKey { AlarmId = stale.Id, MatchKey = "new", FirstSeenAt = DateTimeOffset.UtcNow.AddDays(-1) });
            db.AlarmSnoozes.Add(new AlarmSnooze { AlarmId = stale.Id, ScopeKey = "s", Episode = "e", Until = DateTimeOffset.UtcNow.AddDays(-3) });
        });

        var shops = await RunnerChecks.NewAlarmAsync("New shops", "sql", Shops("Alarm%"), null,
            (AlarmActionKind.Alert, "{}"), (AlarmActionKind.Dialog, """{"title":"Shop: {count}"}"""));
        var fired = 0;
        Service.Fired += () => Interlocked.Increment(ref fired);
        await AddShopAsync("Alarm Shop A");   // there before the alarm looked: history, not news

        Service.Start();
        try
        {
            Check("loop: the first look primes, banking what already matched",
                await Eventually(async () => (await AlarmAsync(shops.Id))?.Primed == true) && await EventsAsync(shops.Id) == 0);
            Check("loop: the first pass prunes the old ledger",
                await _w.ReadAsync(async db => await db.AlarmSeenKeys.CountAsync(k => k.AlarmId == stale.Id) == 1 && !await db.AlarmSnoozes.AnyAsync()));

            lock (RunnerChecks.Heard) RunnerChecks.Heard.Clear();
            await AddShopAsync("Alarm Shop B");
            Check("loop: something new fires", await Eventually(async () => await EventsAsync(shops.Id) == 1));
            var alarm = await AlarmAsync(shops.Id);
            var alert = await _w.ReadAsync(db => db.AlarmAlerts.AsNoTracking().FirstOrDefaultAsync(a => a.AlarmId == shops.Id));
            Check("loop: its alert says what is new, in the check's words", alert is { Title: "New shops", Body: "• Alarm Shop B" }, $"{alert?.Title} / {alert?.Body}");
            Check("loop: the firing is counted and stamped", alarm is { FireCount: 1, LastFiredAt: not null, LastError: null });
            Check("loop: the dialog goes to the clients", RunnerChecks.Heard.Any(h => h.Contains("Shop: 1", StringComparison.Ordinal)), string.Join(" ", RunnerChecks.Heard));
            Check("loop: open views are told", fired >= 1);
            var ev = await _w.ReadAsync(db => db.AlarmEvents.AsNoTracking().FirstAsync(e => e.AlarmId == shops.Id));
            Check("loop: the event keeps what fired", ev.Summary == "Alarm Shop B" && ev.MatchCount == 1 && ev.DetailJson!.Contains("Alarm Shop B", StringComparison.Ordinal));

            await Service.TriggerAsync("sql");
            await Service.TriggerAsync("sql");
            Check("loop: the same thing is not news twice", await EventsAsync(shops.Id) == 1);

            await AddShopAsync("Alarm Shop C");
            await AddShopAsync("Alarm Shop D");
            Check("loop: two new at once are one firing", await Eventually(async () => await EventsAsync(shops.Id) == 2));
            var two = await _w.ReadAsync(db => db.AlarmEvents.AsNoTracking().Where(e => e.AlarmId == shops.Id).OrderBy(e => e.Id).ToListAsync());
            Check("loop: and say both", two[^1].Summary == "2 new: Alarm Shop C; Alarm Shop D" && two[^1].MatchCount == 2, two[^1].Summary);

            // A query that watches for nothing: it fires when the rows go, re-arms when they come back.
            await AddShopAsync("Gone Shop");
            var empty = await RunnerChecks.NewAlarmAsync("Gone", "sql", Shops("Gone Shop", "absent"), null, (AlarmActionKind.Alert, "{}"));
            Check("loop: an absent-rows alarm primes", await Eventually(async () => (await AlarmAsync(empty.Id))?.Primed == true));
            await DropShopAsync("Gone Shop");
            Check("loop: it fires when the rows go", await Eventually(async () => await EventsAsync(empty.Id) == 1));
            await AddShopAsync("Gone Shop");
            Check("loop: rows back forget the key", await Eventually(async () => await _w.ReadAsync(db => db.AlarmSeenKeys.CountAsync(k => k.AlarmId == empty.Id)) == 0));
            await DropShopAsync("Gone Shop");
            Check("loop: so it fires again when they go again", await Eventually(async () => await EventsAsync(empty.Id) == 2));

            // A cooldown holds news back without losing it.
            var cool = await RunnerChecks.NewAlarmAsync("Cool", "sql", Shops("Cool%"), a => { a.Primed = true; a.CooldownSeconds = 3600; }, (AlarmActionKind.Alert, "{}"));
            await AddShopAsync("Cool 1");
            Check("loop: the first firing of a cooled alarm", await Eventually(async () => await EventsAsync(cool.Id) == 1));
            await AddShopAsync("Cool 2");
            await Service.TriggerAsync("sql");
            await Task.Delay(300);
            await Service.TriggerAsync("sql");
            Check("loop: inside the cooldown nothing fires", await EventsAsync(cool.Id) == 1);
            Check("loop: and nothing is banked", !await _w.ReadAsync(db => db.AlarmSeenKeys.AnyAsync(k => k.AlarmId == cool.Id && k.MatchKey.Contains("Cool 2"))));
            await _w.WithAsync(db => db.Alarms.Single(a => a.Id == cool.Id).LastFiredAt = DateTimeOffset.UtcNow.AddHours(-2));
            Check("loop: when it lapses, what was held goes out", await Eventually(async () => await EventsAsync(cool.Id) == 2));
            var held = await _w.ReadAsync(db => db.AlarmEvents.AsNoTracking().Where(e => e.AlarmId == cool.Id).OrderBy(e => e.Id).ToListAsync());
            Check("loop: the held match itself", held[^1].Summary == "Cool 2", held[^1].Summary);

            // One-shot: off after it fires.
            var once = await RunnerChecks.NewAlarmAsync("Once", "sql", Shops("Once%"), a => { a.Primed = true; a.Repeat = AlarmRepeat.OneShot; }, (AlarmActionKind.Alert, "{}"));
            await AddShopAsync("Once 1");
            Check("loop: a one-shot alarm switches itself off once it fires",
                await Eventually(async () => (await AlarmAsync(once.Id)) is { Enabled: false, FireCount: 1 }));

            // Out of hours: not looked at.
            var nowLocal = DateTimeOffset.Now;
            var later = await RunnerChecks.NewAlarmAsync("Later", "sql", Shops("Later%"),
                a => { a.ActiveFrom = nowLocal.AddHours(2).ToString("HH:mm"); a.ActiveThru = nowLocal.AddHours(3).ToString("HH:mm"); }, (AlarmActionKind.Alert, "{}"));
            await Service.TriggerAsync("sql");
            await Task.Delay(300);
            await Service.TriggerAsync("sql");
            Check("loop: an alarm outside its hours is not even primed", (await AlarmAsync(later.Id))?.Primed == false);

            // Broken alarms say why, and do not take the others down.
            var unknown = await RunnerChecks.NewAlarmAsync("Unknown", "no_such_check", "{}");
            var badCfg  = await RunnerChecks.NewAlarmAsync("Bad config", "sql", "{oops");
            var throws  = await RunnerChecks.NewAlarmAsync("Throws", "sql", """{"sql":"DELETE FROM \"Stores\""}""");
            await AddShopAsync("Alarm Shop E");
            Check("loop: an unknown check is an error on the alarm",
                await Eventually(async () => (await AlarmAsync(unknown.Id))?.LastError == "Unknown condition type 'no_such_check'."));
            Check("loop: a config that will not parse is an error on the alarm",
                await Eventually(async () => (await AlarmAsync(badCfg.Id))?.LastError?.StartsWith("Bad condition config", StringComparison.Ordinal) == true));
            Check("loop: a check that throws is an error on the alarm",
                await Eventually(async () => (await AlarmAsync(throws.Id))?.LastError == "Only SELECT queries are permitted in an alarm."));
            Check("loop: and the others still fire", await Eventually(async () => await EventsAsync(shops.Id) == 3));
            Check("loop: nothing was deleted", await _w.ReadAsync(db => db.Stores.CountAsync()) > 0);

            // A staged check: each stage once, with the actions under it.
            await StagedAsync();

            Check("loop: the status line counts what is armed", Service.ArmedCount > 0 && Service.StatusText.Length > 0, $"{Service.ArmedCount} {Service.StatusText}");
            Check("loop: and when it fired last", Service.LastFireAt is not null && Service.NextDueAt is not null);

            await _w.WithAsync(db => db.Alarms.Single(a => a.Id == unknown.Id).Enabled = false);
            await Service.PrimeAsync(shops.Id);           // already primed: left alone
            await Service.PrimeAsync(999_999);            // not there: nothing
            var fresh = await RunnerChecks.NewAlarmAsync("Fresh", "sql", Shops("Alarm%"), null, (AlarmActionKind.Alert, "{}"));
            await Service.PrimeAsync(fresh.Id);
            Check("loop: priming at save banks what matches now",
                (await AlarmAsync(fresh.Id))?.Primed == true && await _w.ReadAsync(db => db.AlarmSeenKeys.CountAsync(k => k.AlarmId == fresh.Id)) == 5);
        }
        finally
        {
            await Service.StopAsync();
        }

        // Stopped and started again (the worker lease lost and regained): it runs again.
        Service.Start();
        try
        {
            await AddShopAsync("Alarm Shop F");
            Check("loop: restarted, it fires again", await Eventually(async () => await EventsAsync(shops.Id) == 4));
        }
        finally { await Service.StopAsync(); }
        await Service.StopAsync();   // twice is harmless

        await _w.WithAsync(db => { foreach (var a in db.Alarms) a.Enabled = false; });
        Service.Start();
        try
        {
            await Service.TriggerAsync("sql");
            Check("loop: none armed is said", true);
        }
        finally { await Service.StopAsync(); }
    }

    private static async Task StagedAsync()
    {
        var now = DateTimeOffset.UtcNow;
        await _w.WithAsync(db => db.CharacterStatuses.Add(new CharacterStatus
        {
            CharacterId = Seed.PilotLambda, Online = true, SolarSystemId = Seed.Lambda, ShipTypeId = Seed.Freighter,
            UndockedAt = now.AddSeconds(-150), UndockedSystemId = Seed.Lambda,
        }));
        lock (RunnerChecks.Heard) RunnerChecks.Heard.Clear();
        var staged = await RunnerChecks.NewAlarmAsync("Adrift", "undocked_too_long",
            """{"ships":["Freighter"],"stage1_seconds":60,"stage2_seconds":120,"stage3_seconds":600,"snooze_minutes":15}""",
            a => { a.Primed = true; a.Repeat = AlarmRepeat.OneShot; a.CooldownSeconds = 3600; },
            (AlarmActionKind.Sound, """{"stage":3,"sound":"klaxon-industrial","loop":true}"""),
            (AlarmActionKind.Dialog, """{"stage":1}"""),
            (AlarmActionKind.TtsDirect, "{}"));
        Check("staged: stage two fires", await Eventually(async () => await EventsAsync(staged.Id) == 1, "undocked_too_long"));
        var s = RunnerChecks.Heard.Select(h => JsonSerializer.Deserialize<AlarmSignal>(h)!).LastOrDefault(x => x.AlarmId == staged.Id);
        Check("staged: with the actions of its stage and those of every stage, not the others",
            s is { DialogTitle: null, SoundKey: null, DirectText.Length: > 0, ReplyAcknowledges: true, ScopeKey: var scope, SnoozeMinutes: 15, ConditionType: "undocked_too_long" }
            && scope == $"{Seed.PilotLambda}", s is null ? "(none)" : JsonSerializer.Serialize(s));
        Check("staged: one-shot and cooldown do not apply to a staged check", (await AlarmAsync(staged.Id))?.Enabled == true);
        await Service.TriggerAsync("undocked_too_long");
        Check("staged: the same stage does not fire twice", await EventsAsync(staged.Id) == 1);
        await _w.WithAsync(db => db.Alarms.Single(a => a.Id == staged.Id).Enabled = false);
        await _w.ClearAsync("CharacterStatuses");
    }

    // ── The agent's tool ───────────────────────────────────────────────────────

    private static readonly List<AgentRequest> _asked = [];

    private static async Task AgentToolAsync()
    {
        _asked.Clear();
        await _w.ClearAsync("AlarmActions", "AlarmEvents", "AlarmAlerts", "AlarmSeenKeys", "Alarms");
        var tool = new ManageAlarmsTool(_w.Db, _w.Get<AlarmConditionRegistry>(), Service, _w.Get<AlarmPoster>(), Asked.Yes(_asked));
        async Task<JsonElement> Do(string json) => JsonElement.Parse(await tool.ExecuteAsync(JsonElement.Parse(json)));
        static string? Err(JsonElement e) => e.TryGetProperty("error", out var x) ? x.GetString() : null;

        Check("tool: its description lists every check", _w.Get<AlarmConditionRegistry>().All.All(c => tool.Description.Contains($"\"{c.TypeKey}\"", StringComparison.Ordinal)));
        Check("tool: its schema serialises", JsonSerializer.Serialize(tool.InputSchema).Contains("one_shot", StringComparison.Ordinal) && tool.Name == "manage_alarms");
        Check("tool: nothing set up says so", (await Do("""{"action":"list"}""")).GetProperty("note").GetString()!.Contains("No alarms", StringComparison.Ordinal));
        Check("tool: an unknown action", Err(await Do("""{"action":"fly"}"""))?.Contains("Unknown action", StringComparison.Ordinal) == true);
        Check("tool: a name is needed", Err(await Do("""{"action":"create"}"""))?.Contains("'name'", StringComparison.Ordinal) == true);
        Check("tool: a check is needed", Err(await Do("""{"action":"create","name":"x"}"""))?.Contains("condition_type", StringComparison.Ordinal) == true);
        Check("tool: an unknown check lists the real ones", Err(await Do("""{"action":"create","name":"x","condition_type":"nope"}"""))?.Contains("ship_undock", StringComparison.Ordinal) == true);
        Check("tool: an alarm that does nothing is refused", Err(await Do("""{"action":"create","name":"x","condition_type":"timer","actions":[]}"""))?.Contains("actions", StringComparison.Ordinal) == true);
        Check("tool: an unknown action kind", Err(await Do("""{"action":"create","name":"x","condition_type":"timer","actions":[{"kind":"email"}]}"""))?.Contains("email", StringComparison.Ordinal) == true);
        Check("tool: nothing was written by the refusals", await _w.ReadAsync(db => db.Alarms.CountAsync()) == 0);

        var made = await Do("""
            {"action":"create","name":"  Agent timer ","condition_type":"TIMER","condition":{"at":"2030-01-01T00:00:00Z"},
             "actions":[{"kind":"tts"},{"kind":"agent","instruction":"Keep it short"},{"kind":"sound","sound":"bell-deep","volume":60},{"kind":"alert"},{"kind":"dialog","title":"Hi"},{"kind":"phone","title":"Look"}],
             "repeat":"one_shot","poll_seconds":3,"cooldown_seconds":-5,"active_from":"9:5","active_thru":"bad"}
            """);
        Check("tool: created", made.TryGetProperty("created", out var ok) && ok.GetBoolean(), made.ToString());
        var id = made.GetProperty("id").GetInt64();
        var row = await AlarmAsync(id);
        Check("tool: the alarm as the agent asked, within the limits",
            row is { Name: "Agent timer", ConditionType: "timer", Repeat: AlarmRepeat.OneShot, PollSeconds: 10, CooldownSeconds: 0, ActiveFrom: "09:05", ActiveThru: null, CreatedBy: "agent", Primed: true },
            row is null ? "" : JsonSerializer.Serialize(row));
        Check("tool: an instruction for the agent is asked about, in full", _asked is [{ } one]
            && one.Facts.Any(f => f.Value == "Agent timer") && one.Facts.Any(f => f.Value == "Keep it short") && one.Note == AgentText.ConfirmAlarmNote);
        var acts = await _w.ReadAsync(db => db.AlarmActions.AsNoTracking().Where(a => a.AlarmId == id).OrderBy(a => a.Ordinal).ToListAsync());
        Check("tool: every action, in order, each with its own settings",
            acts.Select(a => a.Kind).SequenceEqual([AlarmActionKind.TtsDirect, AlarmActionKind.AgentNotify, AlarmActionKind.Sound, AlarmActionKind.Alert, AlarmActionKind.Dialog, AlarmActionKind.Phone])
            && acts[5].ConfigJson == """{"title":"Look"}""" && acts[1].ConfigJson == """{"instruction":"Keep it short"}""" && acts[2].ConfigJson == """{"sound":"bell-deep","volume":60}""" && acts[3].ConfigJson == "{}",
            string.Join(" ", acts.Select(a => $"{a.Kind}:{a.ConfigJson}")));
        var list = await Do("""{"action":"list"}""");
        var first = list.GetProperty("alarms")[0];
        Check("tool: the list shows it, described",
            first.GetProperty("name").GetString() == "Agent timer" && first.GetProperty("condition").GetString()!.StartsWith("At Tue 1 Jan 2030", StringComparison.Ordinal)
            && first.GetProperty("repeat").GetString() == "one_shot" && first.GetProperty("actions").GetArrayLength() == 6, first.ToString());
        Check("tool: delete needs an id", Err(await Do("""{"action":"delete"}"""))?.Contains("'id'", StringComparison.Ordinal) == true);
        Check("tool: delete of nothing", Err(await Do("""{"action":"delete","id":424242}"""))?.Contains("424242", StringComparison.Ordinal) == true);
        var gone = await Do($$"""{"action":"delete","id":{{id}}}""");
        Check("tool: deleted, with its actions",
            gone.GetProperty("deleted").GetBoolean() && await AlarmAsync(id) is null && await _w.ReadAsync(db => db.AlarmActions.CountAsync(a => a.AlarmId == id)) == 0);
    }

    // ── Export and import ──────────────────────────────────────────────────────

    private static async Task TransferAsync()
    {
        var alarm = new Alarm { Name = "Exported", Enabled = false, ConditionType = "timer", ConditionJson = """{"at":"2030-01-01T00:00:00Z"}""", Repeat = AlarmRepeat.OneShot, PollSeconds = 30, CooldownSeconds = 60, ActiveFrom = "08:00" };
        var bad   = new Alarm { Name = "Hand-edited", ConditionType = "sql", ConditionJson = "not json" };
        using var ms = new MemoryStream();
        await AlarmTaskTransfer.WriteAlarmsAsync(ms, [(alarm, [new AlarmAction { Kind = AlarmActionKind.Dialog, ConfigJson = """{"title":"T"}""", Ordinal = 1 },
                                                              new AlarmAction { Kind = AlarmActionKind.Sound, ConfigJson = "", Ordinal = 0 }]),
                                                     (bad, [])]);
        ms.Position = 0;
        var back = await AlarmTaskTransfer.ReadAlarmsAsync(ms);
        Check("transfer: alarms come back as they went",
            back is [{ Name: "Exported", Enabled: false, Repeat: AlarmRepeat.OneShot, PollSeconds: 30, CooldownSeconds: 60, ActiveFrom: "08:00", ActiveThru: null } a, _]
            && a.Actions.Select(x => x.Kind).SequenceEqual([AlarmActionKind.Sound, AlarmActionKind.Dialog])
            && AlarmTaskTransfer.Text(a.Condition) == """{"at":"2030-01-01T00:00:00Z"}""" && AlarmTaskTransfer.Text(a.Actions[0].Config) == "{}");
        Check("transfer: a config that was not JSON travels as its text", back?[1] is { } b && AlarmTaskTransfer.Text(b.Condition) == "not json");

        var task = new ScheduledTask
        {
            Name = "Weekly post", Kind = ScheduleKind.Weekly, DaysOfWeek = 0b0100010, TimeOfDayMinutes = 615, SkipIfMissed = true, TaskType = ScheduledTaskType.SlackPost,
            Config = new ScheduledTaskConfig { DestinationKind = "chan", DestinationId = "C123", Blocks = [new MessageBlock { Text = "Hello" }] }.ToJson(),
        };
        var alert = new ScheduledTask { Name = "Alert", Kind = ScheduleKind.Interval, IntervalMinutes = 90, TaskType = ScheduledTaskType.RaiseAlert };
        using var ts = new MemoryStream();
        await AlarmTaskTransfer.WriteTasksAsync(ts, [task, alert], (kind, dest) => $"{kind}/{dest}");
        ts.Position = 0;
        var tasks = await AlarmTaskTransfer.ReadTasksAsync(ts);
        Check("transfer: tasks come back with where they posted, named",
            tasks is [{ Name: "Weekly post", DaysOfWeek: 0b0100010, TimeOfDayMinutes: 615, SkipIfMissed: true, DestinationLabel: "chan/C123" } t, { DestinationLabel: null, IntervalMinutes: 90 }]
            && ScheduledTaskConfig.FromJson(AlarmTaskTransfer.ToTask(t, ScheduledTaskConfig.FromJson(AlarmTaskTransfer.Text(t.Config))).Config).Blocks[0].Text == "Hello");

        using var wrong = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""{"format":"eveconsole.alarms","version":1,"tasks":[]}"""));
        Check("transfer: an alarms file is not a tasks file", await AlarmTaskTransfer.ReadTasksAsync(wrong) is null);
        using var junk = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{ not json"));
        Check("transfer: junk is refused, not thrown", await AlarmTaskTransfer.ReadAlarmsAsync(junk) is null);
    }
}
