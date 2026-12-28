using System.Reactive.Threading.Tasks;
using System.Text.Json;
using EveConsole.Agent;
using EveConsole.Agent.Tools.Actions;
using EveConsole.Alarms;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.AlarmCheck.Checks;

namespace EveConsole.Tools.AlarmCheck;

/// <summary>
/// Alarms sent out of the PC, to a made-up Slack, Discord and ntfy: once each, what follows gathered, the same thing not said twice,
/// nobody mentioned but the user, and a refusal on the alarm without the address or the topic. Then the settings and the editor.
/// </summary>
internal static class SendChecks
{
    private const string SlackHook = "https://hooks.slack.com/services/made/up/alarms", DiscordHook = "https://discord.com/api/webhooks/424242/made-up-secret";
    private const string Server = "https://ntfy.example.test", Topic = "made-up-topic-nobody-guesses", Me = "123456789012345678";

    private static World _w = null!;
    private static readonly List<(string Service, JsonElement Body, string? Token)> Got = [];
    private static AlarmPoster Poster => _w.Get<AlarmPoster>();

    public static async Task RunAsync(World w)
    {
        _w = w;
        foreach (var host in new[] { "hooks.slack.com", "discord.com", "ntfy.example.test" }) World.Web.Unmap(host);
        FakeResponse Take(string service, FakeCall call, FakeResponse answer)
        {
            lock (Got) Got.Add((service, JsonElement.Parse(call.Body), call.Headers.GetValueOrDefault("Authorization")));
            return answer;
        }
        World.Web.Map("hooks.slack.com", HttpMethod.Post, "services/made/up/alarms", c => Take("slack", c, FakeResponse.Text("ok")));
        World.Web.Map("discord.com", HttpMethod.Post, "api/webhooks/{}/{}", c => Take("discord", c, FakeResponse.Text("{}", "application/json")));
        World.Web.Map("ntfy.example.test", HttpMethod.Post, "", c => Take("ntfy", c, FakeResponse.Text("{}", "application/json")));

        await w.ClearAsync("AlarmActions", "AlarmEvents", "AlarmAlerts", "AlarmSeenKeys", "Alarms", "Stores", "SlackWebhooks", "DiscordWebhooks", "NtfyTopics", "AppErrorLog");
        await w.WithAsync(db =>
        {
            db.SlackWebhooks.Add(new SlackWebhook { Id = 1, Name = "Ops", Url = SlackHook, MentionId = "U0MADEUP1" });
            db.DiscordWebhooks.Add(new DiscordWebhook { Id = 1, Name = "Guild", Url = DiscordHook, MentionId = Me });
            db.NtfyTopics.Add(new NtfyTopic { Id = 1, Name = "Phone", Server = Server, Topic = Topic, Token = "made-up-token" });
        });
        AlarmPoster.Minute = TimeSpan.FromSeconds(2);

        await EveryServiceAsync();
        await GatheredAsync();
        await RefusedAsync();
        await LimitedAsync();
        await ServiceAsync();
        await SettingsAsync();
        await EditorAsync();
        await ToolAsync();
    }

    private static List<(string Service, JsonElement Body, string? Token)> Sent(string service) { lock (Got) return [.. Got.Where(g => g.Service == service)]; }
    private static void Forget() { lock (Got) Got.Clear(); }
    private static string Text(JsonElement body, string name) => body.GetProperty(name).GetString() ?? "";

    private static async Task<bool> Until(Func<Task<bool>> done, double seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await done())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(20);
        }
        return true;
    }
    private static void Equal(string name, string expected, string actual) => Check(name, expected == actual, $"expected \"{expected}\", got \"{actual}\"");
    private static Task<bool> Until(Func<bool> done, double seconds = 15) => Until(() => Task.FromResult(done()), seconds);

    private static string To(string service, int id = 1, string more = "") => $$"""{"service":"{{service}}","destination":"{{id}}"{{more}}}""";

    private static Task FireAsync(Alarm alarm, string title, string body, AlarmStageInfo? stage, params string[] configs) =>
        _w.Get<AlarmActionRunner>().RunAsync(alarm,
            [.. configs.Select((c, i) => new AlarmAction { AlarmId = alarm.Id, Kind = AlarmActionKind.Send, ConfigJson = c, Ordinal = i })],
            new AlarmEvent { AlarmId = alarm.Id, FiredAt = DateTimeOffset.UtcNow, Summary = body, MatchCount = 1 }, [new AlarmMatch("k", body)], (title, body), stage: stage);

    private static async Task<string?> ErrorAsync(Alarm alarm) =>
        AlarmPoster.ErrorText(await _w.ReadAsync(db => db.Alarms.Where(a => a.Id == alarm.Id).Select(a => a.SendError).FirstOrDefaultAsync()));

    private static async Task EveryServiceAsync()
    {
        var alarm = await RunnerChecks.NewAlarmAsync("Everywhere");
        lock (RunnerChecks.Heard) RunnerChecks.Heard.Clear();
        await FireAsync(alarm, "Hostile <!channel> *here*", "Two in Sys-Kappa & @everyone\nhttps://example.com/a_b", null,
            To("hook"), To("discord"), To("ntfy", more: ""","priority":5"""), To("ntfy", more: ""","title":"{alarm}","message":"{summary}!" """));
        Check("send: to all three", await Until(() => Sent("slack").Count == 1 && Sent("discord").Count == 1 && Sent("ntfy").Count == 1));
        Check("send: nothing for the clients to do", RunnerChecks.Heard.TrueForAll(h => h.Contains(AlarmSignal.PhonesKind, StringComparison.Ordinal)));

        var slack = Text(Sent("slack")[0].Body, "text");
        Check("send: Slack mentions the user and nobody else", slack.StartsWith("<@U0MADEUP1> *Hostile &lt;!channel&gt; *here**\nTwo in Sys-Kappa &amp; @everyone", StringComparison.Ordinal), slack);

        var discord = Sent("discord")[0].Body;
        var said    = Text(discord, "content");
        var allowed = discord.GetProperty("allowed_mentions");
        Check("send: Discord mentions the user, and only they may be", said.StartsWith($"<@{Me}> **Hostile \\<!channel\\> \\*here\\***\n", StringComparison.Ordinal)
            && allowed.GetProperty("parse").GetArrayLength() == 0 && allowed.GetProperty("users").EnumerateArray().Select(u => u.GetString()).SequenceEqual([Me]), discord.ToString());
        Check("send: an address stays one", said.EndsWith("https://example.com/a_b", StringComparison.Ordinal), said);

        var ntfy = Sent("ntfy")[0];
        Check("send: ntfy gets the words as they are, the urgency and the token", Text(ntfy.Body, "topic") == Topic && Text(ntfy.Body, "title") == "Hostile <!channel> *here*"
            && ntfy.Body.GetProperty("priority").GetInt32() == 5 && ntfy.Token == "Bearer made-up-token", ntfy.Body.ToString());
        Check("send: a second action to the same place follows, in its own words",
            await Until(() => Sent("ntfy").Count == 2) && Text(Sent("ntfy")[1].Body, "title") == "Everywhere" && Text(Sent("ntfy")[1].Body, "message").StartsWith("Two in Sys-Kappa", StringComparison.Ordinal)
            && Sent("ntfy")[1].Body.GetProperty("priority").GetInt32() == 3);
        Check("send: no error on the alarm", await ErrorAsync(alarm) is null);
    }

    private static async Task GatheredAsync()
    {
        Forget();
        var alarm = await RunnerChecks.NewAlarmAsync("Busy");
        await FireAsync(alarm, "Busy", "first", null, To("ntfy"));
        await Until(() => Sent("ntfy").Count == 1);
        foreach (var text in new[] { "first", "second", "second", "third" }) await FireAsync(alarm, "Busy", text, null, To("ntfy"));
        await Task.Delay(300);
        Check("hold: what follows waits", Sent("ntfy").Count == 1 && Text(Sent("ntfy")[0].Body, "message") == "first");
        Check("hold: then goes as one, nothing said twice",
            await Until(() => Sent("ntfy").Count == 2) && Text(Sent("ntfy")[1].Body, "title") == "Busy (2)" && Text(Sent("ntfy")[1].Body, "message") == "second\n\nthird",
            string.Join(" | ", Sent("ntfy").Select(s => s.Body)));
        await Task.Delay(2600);
        await FireAsync(alarm, "Busy", "first", null, To("ntfy"));
        Check("hold: over, the next goes at once, even the same words", await Until(() => Sent("ntfy").Count == 3, 1.5));

        Forget();
        await FireAsync(alarm, "At once", "a", null, To("discord", more: ""","hold_minutes":0"""));
        await FireAsync(alarm, "At once", "b", null, To("discord", more: ""","hold_minutes":0"""));
        Check("hold: none, each goes", await Until(() => string.Concat(Sent("discord").Select(d => Text(d.Body, "content"))) is var all
            && all.Contains("\na", StringComparison.Ordinal) && all.Contains('b'), 3));

        // A wake-up call's stages are never gathered: the second may be the one that wakes.
        Forget();
        var stage = new AlarmStageInfo(1, "scope", "episode", 15, "undocked_too_long");
        await FireAsync(alarm, "Wake", "up", stage, To("hook"));
        await Until(() => Sent("slack").Count == 1);
        await FireAsync(alarm, "Wake", "up", stage, To("hook"));
        Check("hold: a stage goes at once, every time", await Until(() => Sent("slack").Count == 2, 1.5));

        // Two alarms to one place don't wait for each other.
        Forget();
        var other = await RunnerChecks.NewAlarmAsync("Calm");
        await Task.WhenAll(FireAsync(alarm, "x", "1", null, To("hook")), FireAsync(other, "y", "2", null, To("hook")));
        Check("hold: each alarm has its own", await Until(() => Sent("slack").Count == 2, 1.5));
    }

    private static async Task RefusedAsync()
    {
        var alarm = await RunnerChecks.NewAlarmAsync("Refused");
        World.Web.Arm("api/webhooks/{}/{}", null, () => FakeResponse.Text("""{"message":"Unknown Webhook","code":10015}""", "application/json", 404));
        World.Web.Arm("services/made/up/alarms", null, () => FakeResponse.Text("no_service", status: 404));
        World.Web.Arm("", null, () => FakeResponse.Text($$"""{"error":"forbidden {{Topic}}"}""", "application/json", 403));
        await FireAsync(alarm, "Refused", "one", null, To("discord", more: ""","hold_minutes":0"""), To("hook", more: ""","hold_minutes":0"""), To("ntfy", more: ""","hold_minutes":0"""), To("ntfy", 99, ""","hold_minutes":0"""));
        string[] expected =
        [
            string.Format(AlarmsText.SendFailed, "Guild", SettingsText.DiscordErrWebhookGone), string.Format(AlarmsText.SendFailed, "Ops", "no_service"),
            string.Format(AlarmsText.SendFailed, "Phone", SettingsText.NtfyErrRefused), AlarmsText.SendRemoved,
        ];
        Check("refused: the alarm says where and why, for each", await Until(async () => await ErrorAsync(alarm) is { } e && e.Split('\n').Order().SequenceEqual(expected.Order())), await ErrorAsync(alarm) ?? "(none)");

        var vm = NewScreen();
        await vm.LoadAsync();
        Check("refused: and its row shows it", vm.Alarms.Single(a => a.Name == "Refused") is { Error: { } shown } row && shown.Contains("no_service", StringComparison.Ordinal) && row.StatusText == AlarmsText.AlarmStatusError);
        vm.Dispose();

        await FireAsync(alarm, "Refused", "two", null, To("discord", more: ""","hold_minutes":0"""), To("hook", more: ""","hold_minutes":0"""));
        Check("refused: what works again is taken off, the rest stays", await Until(async () => (await ErrorAsync(alarm))?.Split('\n').Length == 2), await ErrorAsync(alarm) ?? "(none)");

        // As after a restart: the poster knows of no error, and one destination works.
        var fresh = new AlarmPoster(_w.Get<SlackService>(), _w.Get<DiscordService>(), _w.Get<NtfyService>(), _w.Get<Microsoft.EntityFrameworkCore.IDbContextFactory<EveConsole.Data.AppDbContext>>(), _w.Get<AppErrorLogger>());
        fresh.Post(alarm, new AlarmPost(AlarmDestination.KindNtfy, "1", "Refused", "again", 3, TimeSpan.Zero));
        Check("refused: after a restart, what works takes only its own error off", await Until(async () => await ErrorAsync(alarm) == AlarmsText.SendRemoved), await ErrorAsync(alarm) ?? "(none)");

        World.Web.Arm("", null, () => throw new HttpRequestException("cannot reach the server"));
        await FireAsync(alarm, "Refused", "three", null, To("ntfy", more: ""","hold_minutes":0"""));
        Check("refused: a server that can't be reached", await Until(async () => (await ErrorAsync(alarm))?.Contains(SettingsText.NtfyErrUnreachable, StringComparison.Ordinal) == true), await ErrorAsync(alarm) ?? "(none)");

        List<string> logged = [];
        await Until(async () => (logged = await _w.ReadAsync(db => db.AppErrors.Select(e => e.Source + e.Context + e.Message + e.InnerMessage).ToListAsync())).Count >= 4);
        Check("refused: the error log has them, without the topic or a webhook's secret",
            logged.Count >= 4 && !logged.Any(l => l.Contains("made-up-secret", StringComparison.Ordinal) || l.Contains(Topic, StringComparison.Ordinal) || l.Contains("made-up-token", StringComparison.Ordinal)), string.Join(" | ", logged));
    }

    private static async Task LimitedAsync()
    {
        var topic = (await _w.Get<NtfyService>().FindAsync(1))!;
        Task<string?> Send() => _w.Get<NtfyService>().SendAsync(topic, "t", "m", 3);
        FakeResponse Slow(string wait)
        {
            var answer = FakeResponse.Text("""{"error":"limit reached"}""", "application/json", 429);
            answer.Headers["Retry-After"] = wait;
            return answer;
        }
        Forget();
        World.Web.Arm("", null, () => Slow("1"));
        Check("limit: a short wait is waited out", await Send() is null && Sent("ntfy").Count == 1);

        World.Web.Arm("services/made/up/alarms", null, () => Slow("1"));
        Check("limit: Slack's too", (await _w.Get<SlackService>().PostWebhookAsync(SlackHook, "again")).Ok);

        World.Web.Arm("", null, () => Slow("3600"));
        var first = await Send();
        Check("limit: the day's is said, with until when", first is not null && first != SettingsText.NtfyErrLimit
            && first.StartsWith(SettingsText.NtfyErrLimitUntil[..SettingsText.NtfyErrLimitUntil.IndexOf('{', StringComparison.Ordinal)], StringComparison.Ordinal), first ?? "(none)");
        Forget();
        Check("limit: and the server is left alone until then", await Send() == first && Sent("ntfy").Count == 0);
        topic.Token = "another-token";
        Check("limit: which holds for one login only", await Send() is null);
        await _w.WithAsync(db => db.NtfyTopics.Single(t => t.Id == 1).Token = "another-token");
    }

    /// <summary>From the check that finds something to the phone, as an alarm really runs.</summary>
    private static async Task ServiceAsync()
    {
        Forget();
        var service = _w.Get<AlarmService>();
        var alarm = await RunnerChecks.NewAlarmAsync("Shops", "sql", """{"sql":"SELECT \"Id\", \"Name\" FROM \"Stores\"","label_column":"Name","mode":""}""", a => a.Primed = true,
            (AlarmActionKind.Send, To("ntfy")), (AlarmActionKind.Send, To("discord")), (AlarmActionKind.Send, To("hook")));
        await _w.WithAsync(db => db.Stores.Add(new Store { Name = "Made-up Shop", CharacterName = "Pilot Kappa" }));
        service.Start();
        Check("alarm: what it finds reaches all three", await Until(async () =>
        {
            await service.TriggerAsync("sql");
            return Sent("ntfy").Count > 0 && Sent("discord").Count > 0 && Sent("slack").Count > 0;
        }), string.Join(", ", Got.Select(g => g.Service)));
        Check("alarm: and says what", Text(Sent("ntfy")[0].Body, "title") == "Shops" || Text(Sent("ntfy")[0].Body, "message").Contains("Made-up Shop", StringComparison.Ordinal), Sent("ntfy")[0].Body.ToString());
        await service.TriggerAsync("sql");
        await Task.Delay(200);
        Check("alarm: once", Sent("ntfy").Count == 1);
        await service.StopAsync();
        await _w.WithAsync(db => db.Alarms.Single(a => a.Id == alarm.Id).Enabled = false);
    }

    private static async Task SettingsAsync()
    {
        await _w.WithAsync(db =>
        {
            var alarm = db.Alarms.Single(a => a.Name == "Busy");
            db.AlarmActions.AddRange(new[] { "ntfy", "discord", "hook" }.Select(s => new AlarmAction { AlarmId = alarm.Id, Kind = AlarmActionKind.Send, ConfigJson = To(s) }));
            foreach (var a in db.Alarms.Where(a => a.Name == "Shops").ToList()) db.AlarmActions.RemoveRange(db.AlarmActions.Where(x => x.AlarmId == a.Id));
        });

        var ntfy = new NtfySettingsViewModel(_w.Get<NtfyService>(), Poster);
        Check("ntfy: the topic listed, not shown", await Until(() => ntfy.Topics.Count == 1) && ntfy.Topics[0] == new NtfyTopicRow(1, "Phone", Server) && ntfy.Shown is null && ntfy.ShownCode is null);
        await ntfy.RemoveCommand.Execute(1).ToTask();
        Equal("ntfy: one an alarm uses is kept, and says by which", string.Format(SettingsText.DestinationUsedByAlarms, "Phone", "Busy"), ntfy.Status);
        await ntfy.AddCommand.Execute().ToTask();
        Equal("ntfy: a name is needed", SettingsText.NtfyNeedsName, ntfy.Status);
        ntfy.NewName = "Tablet"; ntfy.NewServer = "nowhere at all";
        await ntfy.AddCommand.Execute().ToTask();
        Equal("ntfy: a server is needed", SettingsText.NtfyBadServer, ntfy.Status);
        ntfy.NewServer = "ntfy.example.test"; ntfy.NewTopic = "no spaces";
        await ntfy.AddCommand.Execute().ToTask();
        Equal("ntfy: a topic it can have", SettingsText.NtfyBadTopic, ntfy.Status);
        ntfy.NewTopic = "";
        await ntfy.AddCommand.Execute().ToTask();
        var tablet = ntfy.Topics.SingleOrDefault(t => t.Name == "Tablet");
        Check("ntfy: added, a topic made for it, shown with its code", tablet is { Server: Server } && ntfy.Shown is { Topic.Length: 32 } && ntfy.ShownCode is not null && ntfy.NewName == "", ntfy.Status);
        Forget();
        await ntfy.TestCommand.Execute(tablet!.Id).ToTask();
        Check("ntfy: tested", ntfy.Status == string.Format(SettingsText.NtfyTestSent, "Tablet") && Text(Sent("ntfy").Single().Body, "topic") == ntfy.Shown!.Topic, ntfy.Status);
        await ntfy.HideCommand.Execute().ToTask();
        Check("ntfy: hidden again", ntfy.Shown is null);
        await ntfy.ShowCommand.Execute(1).ToTask();
        Check("ntfy: another shown", ntfy.Shown?.Topic == Topic);
        await _w.WithAsync(db => db.ScheduledTasks.Add(new ScheduledTask
        {
            Name = "Evening post", TaskType = ScheduledTaskType.SlackPost,
            Config = new ScheduledTaskConfig { DestinationKind = AlarmDestination.KindNtfy, DestinationId = $"{tablet.Id}" }.ToJson(),
        }));
        await ntfy.RemoveCommand.Execute(tablet.Id).ToTask();
        Check("ntfy: one a scheduled task posts to is kept", ntfy.Topics.Count == 2 && ntfy.Status == string.Format(SettingsText.DestinationUsedByTasks, "Tablet", "Evening post"), ntfy.Status);
        await _w.ClearAsync("ScheduledTasks");
        await ntfy.RemoveCommand.Execute(tablet.Id).ToTask();
        Check("ntfy: one nothing uses removed", ntfy.Topics.Count == 1 && ntfy.Status == string.Format(SettingsText.SlackWebhookRemoved, "Tablet"), ntfy.Status);

        var discord = new DiscordSettingsViewModel(_w.Get<DiscordService>(), Poster);
        Check("discord: the webhook with its mention", await Until(() => discord.Webhooks.Count == 1) && discord.Webhooks[0].MentionId == Me && !discord.Webhooks[0].Link.Contains("secret", StringComparison.Ordinal));
        discord.Webhooks[0].MentionId = "somebody";
        Check("discord: a name is no id", discord.Webhooks[0].MentionId == Me && discord.WebhookStatus == SettingsText.MentionBadDiscord, discord.WebhookStatus);
        discord.Webhooks[0].MentionId = " <@876543210987654321> ";
        Check("discord: an id, as a mention or bare", discord.Webhooks[0].MentionId == "876543210987654321"
            && await Until(async () => (await _w.Get<DiscordService>().FindAsync(1))!.MentionId == "876543210987654321"));
        await discord.RemoveWebhookCommand.Execute(1).ToTask();
        Check("discord: one an alarm uses is kept", discord.Webhooks.Count == 1 && discord.WebhookStatus == string.Format(SettingsText.DestinationUsedByAlarms, "Guild", "Busy"), discord.WebhookStatus);

        var slack = new SlackSettingsViewModel(_w.Get<SlackService>(), Poster);
        await Until(() => slack.Webhooks.Count == 1);
        slack.Webhooks[0].MentionId = "u0lower";
        Check("slack: not a member's id", slack.Webhooks[0].MentionId == "U0MADEUP1" && slack.WebhookStatus == SettingsText.MentionBadSlack, slack.WebhookStatus);
        slack.Webhooks[0].MentionId = "";
        Check("slack: none again", await Until(async () => (await _w.Get<SlackService>().FindWebhookAsync(1))!.MentionId == ""));
        await slack.RemoveWebhookCommand.Execute(1).ToTask();
        Check("slack: one an alarm uses is kept", slack.Webhooks.Count == 1 && slack.WebhookStatus == string.Format(SettingsText.DestinationUsedByAlarms, "Ops", "Busy"), slack.WebhookStatus);
    }

    private static AlarmsViewModel NewScreen() =>
        new(_w.Get<AlarmStore>(), _w.Get<AlarmNames>(), _w.Get<AlarmService>(), _w.Get<AlarmSoundService>(), _w.Get<AlarmMuteState>(), Poster);

    private static async Task EditorAsync()
    {
        var vm = NewScreen();
        await vm.LoadAsync();
        await vm.NewCommand.Execute().ToTask();
        vm.Name = "By phone";
        vm.SelectedCondition = vm.Conditions.Single(c => c.Condition.TypeKey == "timer");
        vm.Actions.Clear();
        await vm.AddActionCommand.Execute().ToTask();
        var action = vm.Actions[0];
        action.Kind = AlarmActionKind.Phone;
        Check("editor: a notification on the phone has words of its own, and only those", action is { IsPhone: true, HasText: true, IsSend: false } && vm.Actions[0].AvailableKinds.Contains(AlarmActionKind.Phone));
        action.Kind = AlarmActionKind.Send;
        Check("editor: every destination offered, ntfy first", action is { IsSend: true, HasText: true, IsSound: false }
            && action.Send.Destinations.Select(d => d.Name).SequenceEqual(["Phone", "Ops", "Guild"]) && action.Send is { Destination: null, HasPriority: false, IsGone: false });
        await vm.SaveCommand.Execute().ToTask();
        Check("editor: not saved without one", vm.StatusText == AlarmsText.ErrSendNowhere && vm.EditingId == 0, vm.StatusText);
        await action.Send.TestCommand.Execute().ToTask();
        Equal("editor: nor tested", AlarmsText.ErrSendNowhere, action.Send.Result);

        action.Send.Destination = action.Send.Destinations.Single(d => d.Kind == "discord");
        Check("editor: only ntfy has an urgency", !action.Send.HasPriority);
        action.Send.Destination = action.Send.Destinations.Single(d => d.IsNtfy);
        action.Send.Priority = action.Send.Priorities.Single(p => p.Value == 5);
        action.Send.Hold = action.Send.Holds.Single(h => h.Value == 15);
        action.Send.Destination = null;
        Check("editor: a list leaving the screen changes nothing", action.Send is { Destination.Name: "Phone", HasPriority: true });
        Forget();
        await action.Send.TestCommand.Execute().ToTask();
        Check("editor: tested", action.Send.Result == string.Format(AlarmsText.SendTestSent, action.Send.Destination!.Label) && Text(Sent("ntfy").Single().Body, "title") == "By phone"
            && Sent("ntfy")[0].Body.GetProperty("priority").GetInt32() == 5, action.Send.Result);

        foreach (var field in vm.Fields.Where(f => f.Required && string.IsNullOrEmpty(f.Text))) field.Text = "2030-01-01T00:00:00Z";
        await vm.SaveCommand.Execute().ToTask();
        var saved = await _w.ReadAsync(db => db.AlarmActions.AsNoTracking().OrderByDescending(a => a.Id).FirstAsync());
        Check("editor: saved", vm.EditingId > 0 && saved.Kind == AlarmActionKind.Send
            && saved.ConfigJson == """{"service":"ntfy","destination":"1","destination_name":"Phone","priority":5,"hold_minutes":15}""", $"{vm.StatusText} {saved.ConfigJson}");
        var id = vm.EditingId;

        // Exported, and brought back where that name has another number.
        using var file = new MemoryStream();
        vm.SetSelection(vm.Alarms.Where(a => a.Id == id));
        await vm.ExportAsync(file);
        await _w.WithAsync(db =>
        {
            db.Alarms.Remove(db.Alarms.Single(a => a.Id == id));
            db.NtfyTopics.Remove(db.NtfyTopics.Single(t => t.Id == 1));
            db.NtfyTopics.Add(new NtfyTopic { Id = 8, Name = "Phone", Server = Server, Topic = Topic, Token = "" });
        });
        file.Position = 0;
        await vm.ImportAsync(file);
        saved = await _w.ReadAsync(db => db.AlarmActions.AsNoTracking().OrderByDescending(a => a.Id).FirstAsync());
        Check("import: its destination found by name", AlarmPoster.ReadConfig(saved.ConfigJson) == ("ntfy", "8", "Phone"), saved.ConfigJson);

        // Opened again, then its destination removed on another PC.
        vm.SelectedAlarm = vm.Alarms.Single(a => a.Id == saved.AlarmId);
        Check("editor: opened again as saved", await Until(() => vm.EditingId == saved.AlarmId && vm.Actions.Count == 1)
            && vm.Actions[0].Send is { Destination.Id: "8", Priority.Value: 5, Hold.Value: 15, IsGone: false, IsReady: true });
        await _w.ClearAsync("NtfyTopics");
        await vm.LoadAsync();
        Check("editor: a removed destination says so", await Until(() => vm.Actions.Count == 1 && vm.Actions[0].Send is { IsGone: true, IsReady: false }));
        await vm.SaveCommand.Execute().ToTask();
        Equal("editor: and must be replaced", AlarmsText.ErrSendNowhere, vm.StatusText);
        vm.Dispose();
    }

    private static async Task ToolAsync()
    {
        List<AgentRequest> asked = [];
        var tool = new ManageAlarmsTool(_w.Db, _w.Get<AlarmConditionRegistry>(), _w.Get<AlarmService>(), Poster, Asked.Yes(asked));
        Task<string> Do(string to) => tool.ExecuteAsync(JsonElement.Parse(
            $$"""{"action":"create","name":"Asked for","condition_type":"timer","condition":{"at":"2030-01-01T00:00:00Z"},"actions":[{"kind":"send","to":"{{to}}","hold_minutes":3}]}"""));
        var wrong = await Do("Nobody");
        Check("tool: an unknown destination names those there are", wrong.Contains("Nobody", StringComparison.Ordinal) && wrong.Contains("Guild", StringComparison.Ordinal) && !wrong.Contains("secret", StringComparison.Ordinal), wrong);
        Check("tool: nothing asked about one that can't be made", asked.Count == 0);
        await Do("guild");
        Check("tool: asked first, saying where it goes", asked is [{ } request] && request.Facts.Any(f => f.Value.Contains("Guild", StringComparison.Ordinal))
            && request.Facts.Any(f => f.Value == AgentText.ConfirmAlarmOwnText) && request.Note == AgentText.ConfirmAlarmSendsNote);
        var made = await _w.ReadAsync(db => db.AlarmActions.AsNoTracking().OrderByDescending(a => a.Id).FirstAsync());
        Check("tool: sent where it was asked", made is { Kind: AlarmActionKind.Send, ConfigJson: """{"hold_minutes":3,"service":"discord","destination":"1","destination_name":"Guild"}""" }, made.ConfigJson);
        var vm = NewScreen();
        await vm.LoadAsync();
        vm.SelectedAlarm = vm.Alarms.Single(a => a.Id == made.AlarmId);
        Check("tool: a hold of its own shows in the editor", await Until(() => vm.EditingId == made.AlarmId && vm.Actions.Count == 1) && vm.Actions[0].Send.Hold.Value == 3 && vm.Actions[0].Send.Holds.Count == 7);
        vm.Dispose();
        await NotAgreedAsync();
        await _w.ClearAsync("SlackWebhooks", "DiscordWebhooks");
        Check("tool: nowhere to send to yet", (await Do("Guild")).Contains("Settings", StringComparison.Ordinal));
        await _w.ClearAsync("AlarmActions", "Alarms");
        await ToEveChatAsync();
    }

    private static ManageAlarmsTool Tool(AgentConfirmation confirmation) =>
        new(_w.Db, _w.Get<AlarmConditionRegistry>(), _w.Get<AlarmService>(), Poster, confirmation, _w.Get<EveChatService>());

    private static Task<string> MakeAsync(AgentConfirmation confirmation, string actions) => Tool(confirmation).ExecuteAsync(JsonElement.Parse(
        $$$"""{"action":"create","name":"Mail out","condition_type":"sql","condition":{"sql":"SELECT \"Id\" FROM \"Characters\" WHERE \"Name\" LIKE 'longer than what its description has room for'"},"actions":[{{{actions}}}]}"""));

    // Said no to, not answered, and with nobody there to ask: no alarm from any of them.
    private static async Task NotAgreedAsync()
    {
        const string Send = """{"kind":"send","to":"Guild","message":"{summary} for you"}""";
        var before = await _w.ReadAsync(db => db.Alarms.CountAsync());
        List<AgentRequest> asked = [];
        Check("tool: a no is a no", (await MakeAsync(Asked.Answer(asked, false), Send)).Contains("they said no", StringComparison.Ordinal));
        Check("tool: the whole query is shown, and the words it sends", asked is [{ } r] && r.Facts.Any(f => f.Value.Contains("has room for'", StringComparison.Ordinal))
            && r.Facts.Any(f => f.Value == "{summary} for you"));
        var slow = new AgentConfirmation(() => "Agent")
        {
            Patience = TimeSpan.FromMilliseconds(50),
            Show = (_, ct) =>
            {
                var closed = new TaskCompletionSource<bool>();
                ct.Register(() => closed.TrySetResult(false));
                return closed.Task;
            },
        };
        Check("tool: no answer is a no too", (await MakeAsync(slow, Send)).Contains("got no answer", StringComparison.Ordinal) && !slow.IsWaiting);
        Check("tool: and so is nobody to ask", (await MakeAsync(new AgentConfirmation(() => "Agent"), Send)).Contains("no window to ask in", StringComparison.Ordinal));
        Check("tool: none of them made", await _w.ReadAsync(db => db.Alarms.CountAsync()) == before);

        asked.Clear();
        await MakeAsync(Asked.Answer(asked, false), """{"kind":"tts"},{"kind":"alert"},{"kind":"agent_notify"}""");
        Check("tool: one that stays on this screen is made without asking", asked.Count == 0 && await _w.ReadAsync(db => db.Alarms.CountAsync()) == before + 1);
        await _w.WithAsync(db => db.Alarms.RemoveRange(db.Alarms.Where(a => a.Name == "Mail out")));
    }

    // By the channel's name alone: a server or an id the agent makes up counts for nothing.
    private static async Task ToEveChatAsync()
    {
        List<AgentRequest> asked = [];
        Check("tool: EVEChat, signed in nowhere", (await MakeAsync(Asked.Yes(asked), """{"kind":"evechat","to":"x"}""")).Contains("signed in", StringComparison.Ordinal) && asked.Count == 0);

        var fake = new FakeOnline { HasChat = true };
        fake.Install(World.Web);
        await fake.SignInAsync(_w.Get<AppPreferencesService>());
        var (open, _) = (fake.AddChannel("alarms"), fake.AddChannel("news", mayPost: false));
        var chat = _w.Get<EveChatService>();
        chat.Start();
        var there = await Until(() => chat.Targets().Count == 1);
        Check("tool: EVEChat, one channel to post in", there, $"{chat.Targets().Count}");
        if (there)
        {
            var name = chat.Targets()[0].Name;
            Check("tool: EVEChat, an unknown channel names those there are", (await MakeAsync(Asked.Yes(asked), """{"kind":"evechat","to":"news"}""")).Contains(name, StringComparison.Ordinal) && asked.Count == 0);
            await MakeAsync(Asked.Yes(asked), $$"""{"kind":"evechat","to":"{{name}}","server":"https://elsewhere.invalid/","channel":"made up","message":"Look"}""");
            var made = await _w.ReadAsync(db => db.AlarmActions.AsNoTracking().OrderByDescending(a => a.Id).FirstOrDefaultAsync());
            Check("tool: EVEChat, asked first and made with the channel's own id", asked is [{ } r] && r.Facts.Any(f => f.Value == $"EVEChat: {name}") && r.Facts.Any(f => f.Value == "Look")
                && made is { Kind: AlarmActionKind.EveChat } && made.ConfigJson.Contains(open.Id, StringComparison.Ordinal) && !made.ConfigJson.Contains("elsewhere", StringComparison.Ordinal), made?.ConfigJson ?? "");
        }
        await _w.Get<OnlineServices>().SignOutAsync();
        await _w.ClearAsync("AlarmActions", "Alarms");
    }
}

/// <summary>The capsuleer's answer to what the agent asks for, and what they were shown.</summary>
internal static class Asked
{
    public static AgentConfirmation Yes(List<AgentRequest> shown) => Answer(shown, true);
    public static AgentConfirmation Answer(List<AgentRequest> shown, bool yes) =>
        new(() => "Agent") { Show = (r, _) => { shown.Add(r); return Task.FromResult(yes); } };
}
