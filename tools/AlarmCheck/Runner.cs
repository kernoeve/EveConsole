using System.Text.Json;
using Avalonia.Threading;
using EveConsole.Alarms;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using LibVLCSharp.Shared;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.AlarmCheck.Checks;

namespace EveConsole.Tools.AlarmCheck;

/// <summary>
/// What a firing does: every action the alarm defines, on the worker (the alert row, the wording)
/// and then on the client that hears the signal (the sound, the dialog, the voice, the agent). An
/// action that silently drops out here is a capsuleer who was never told.
/// </summary>
internal static class RunnerChecks
{
    private static World _w = null!;
    private static AlarmActionRunner Runner => _w.Get<AlarmActionRunner>();

    /// <summary>Every signal published, as the clients would hear it.</summary>
    internal static readonly List<string> Heard = [];

    // What the client side did, as the window and the agent panel would see it.
    private static readonly List<(string Title, string Body, string? Button, Func<Task>? Ack)> Dialogs = [];
    private static readonly List<string> Announced = [], Agent = [];
    private static readonly List<(AlarmAck Ack, string? Text)> Awaiting = [];
    private static readonly List<(AlarmAck Ack, string Name, bool Sounding, Func<Task> Ack2)> Windows = [];
    private static readonly List<AlarmAck> Closed = [];
    private static int _speechStopped, _players;

    public static async Task RunAsync(World w)
    {
        _w = w;
        w.Get<ClientSignals>().Received += p => { lock (Heard) Heard.Add(p); };

        // A sound is played into nothing: VLC is told to hand the samples here rather than to a device.
        VlcRuntime.PlayerForChecks = player =>
        {
            Interlocked.Increment(ref _players);
            player.SetAudioFormat("S16N", 8_000, 1);
            player.SetAudioCallbacks((_, _, _, _) => { }, null, null, null, null);
        };

        var r = Runner;
        r.ShowDialogCallback   = (t, b, btn, ack) => { lock (Dialogs) Dialogs.Add((t, b, btn, ack)); };
        r.AnnounceCallback     = text => { lock (Announced) Announced.Add(text); return Task.CompletedTask; };
        r.AwaitReplyCallback   = (ack, text) => { lock (Awaiting) Awaiting.Add((ack, text)); };
        r.SoundStartedCallback = (ack, name, _, sounding, a) => { lock (Windows) Windows.Add((ack, name, sounding, a)); };
        r.SoundStoppedCallback = ack => { lock (Closed) Closed.Add(ack); };
        r.StopSpeechCallback   = () => Interlocked.Increment(ref _speechStopped);

        await WorkerSideAsync();
        await EveChatAsync();
        await PhoneAsync();
        await ClientSideAsync();
        await AcknowledgeAsync();
    }

    internal static async Task<Alarm> NewAlarmAsync(string name, string type = "timer", string json = "{}", Action<Alarm>? set = null,
                                                    params (AlarmActionKind Kind, string Config)[] actions)
    {
        var alarm = new Alarm { Name = name, ConditionType = type, ConditionJson = json, CreatedAt = DateTimeOffset.UtcNow, PollSeconds = 2 };
        set?.Invoke(alarm);
        await _w.WithAsync(db => db.Alarms.Add(alarm));
        var i = 0;
        await _w.WithAsync(db => db.AlarmActions.AddRange(actions.Select(a => new AlarmAction { AlarmId = alarm.Id, Kind = a.Kind, ConfigJson = a.Config, Ordinal = i++ })));
        return alarm;
    }

    private static List<AlarmAction> Actions(long alarmId, params (AlarmActionKind Kind, string Config)[] actions) =>
        [.. actions.Select((a, i) => new AlarmAction { AlarmId = alarmId, Kind = a.Kind, ConfigJson = a.Config, Ordinal = i })];

    private static AlarmSignal? LastSignal()
    {
        lock (Heard) return Heard.Count == 0 ? null : JsonSerializer.Deserialize<AlarmSignal>(Heard[^1]);
    }

    internal static void Pump(Func<bool> done, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(15);
        }
        Dispatcher.UIThread.RunJobs();
    }

    // ── To a channel ───────────────────────────────────────────────────────────

    // Guards the action that posts: in the channel chosen, in the user's words or the check's own, calling
    // nobody by name, and a channel that cannot be posted to written in the log and not in the way of the rest.
    private static async Task EveChatAsync()
    {
        var fake = new FakeOnline { HasChat = true };
        fake.Install(World.Web);
        await fake.SignInAsync(_w.Get<AppPreferencesService>());
        var (open, shut) = (fake.AddChannel("alarms"), fake.AddChannel("news", mayPost: false));
        var alarm = await NewAlarmAsync("Test Alarm");
        var evt = new AlarmEvent { Id = 77, AlarmId = alarm.Id, FiredAt = DateTimeOffset.UtcNow, Summary = "<!everyone> seen", MatchCount = 1 };
        string To(string channel, string more = "") => $$"""{"server":"https://{{FakeOnline.Host}}/","channel":"{{channel}}"{{more}}}""";

        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.EveChat, To(open.Id)), (AlarmActionKind.EveChat, To(open.Id, ""","message":"{alarm}: {summary}" """))), evt, [new("k", "one")], ("Title", "- line"));
        Pump(() => fake.Said.Count == 2);
        Check("evechat: posted, in the check's words and in the user's", fake.Said.Select(m => m.Body).Order(StringComparer.Ordinal).SequenceEqual(["**Title**\n- line", "Test Alarm: < !everyone> seen"]), string.Join(" | ", fake.Said.Select(m => m.Body)));

        lock (Heard) Heard.Clear();
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.EveChat, To(shut.Id)), (AlarmActionKind.EveChat, "{}"), (AlarmActionKind.Dialog, "{}")), evt, [], ("Title", ""));
        Check("evechat: one that cannot be posted holds up nothing", LastSignal()?.DialogTitle == "Title" && fake.Said.Count == 2);
        await _w.Get<OnlineServices>().SignOutAsync();
    }

    // ── To the phones ──────────────────────────────────────────────────────────

    private static async Task PhoneAsync()
    {
        var alarm = await NewAlarmAsync("Test Alarm");
        var evt = new AlarmEvent { Id = 78, AlarmId = alarm.Id, FiredAt = DateTimeOffset.UtcNow, Summary = "one", MatchCount = 1 };
        lock (Heard) Heard.Clear();
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.Phone, "{}")), evt, [new("k", "one")], ("Title", new string('x', 1000)));
        Check("phone: by itself it is sent, in the check's words, cut to what a notification shows", LastSignal() is { PhoneTitle: "Title", DialogTitle: null } s && s.PhoneBody!.Length == 401, LastSignal()?.PhoneBody ?? "");
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.Phone, """{"title":"{alarm}!","message":"{summary} there"}""")), evt, [new("k", "one")], ("Title", "body"));
        Check("phone: or in the user's", LastSignal() is { PhoneTitle: "Test Alarm!", PhoneBody: "one there" });
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.Dialog, $$"""{"message":"{{new string('y', 7300)}}"}"""), (AlarmActionKind.Phone, "{}")), evt, [new("k", "one")], ("Title", new string('é', 300)));
        Check("phone: with too much else to say, the title alone and the rest as it was", LastSignal() is { PhoneTitle: "Title", PhoneBody: null, DialogBody.Length: 7300 });

        // For a phone that wants every alarm.
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.Alert, """{"title":"{alarm} here"}""")), evt, [new("k", "one")], ("Title", new string('x', 1000)));
        Check("phone: an alarm that only leaves an alert is said for the phones alone, in the alert's words",
            LastSignal() is { Kind: AlarmSignal.PhonesKind, PhoneTitle: null, AnyTitle: "Test Alarm here", AnyBody.Length: 401 }, LastSignal()?.AnyTitle ?? "");
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.Dialog, """{"title":"In a window"}"""), (AlarmActionKind.Sound, "{}")), evt, [new("k", "one")], ("Title", "body"));
        Check("phone: with something for the clients it is in the same signal", LastSignal() is { Kind: AlarmSignal.SignalKind, SoundKey: not null, PhoneTitle: null, AnyTitle: "In a window", AnyBody: "body" }, LastSignal()?.AnyTitle ?? "");
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.Alert, "{}")), evt, [new("k", "one")], ("Title", "body"), stage: new(1, "someone", "once", 30, "wakeup"));
        Check("phone: and a staged one can be acknowledged there", LastSignal() is { Kind: AlarmSignal.PhonesKind, Ack: { ScopeKey: "someone", Episode: "once" } });
    }

    // ── On the worker ──────────────────────────────────────────────────────────

    private static async Task WorkerSideAsync()
    {
        var alarm = await NewAlarmAsync("Test Alarm");
        var evt = new AlarmEvent { Id = 41, AlarmId = alarm.Id, FiredAt = new DateTimeOffset(2026, 12, 13, 18, 5, 0, TimeSpan.Zero), Summary = "2 new: one; two", MatchCount = 2 };
        IReadOnlyList<AlarmMatch> matches =
        [
            new("k1", "one") { Loudness = 0.5, Detail = new Dictionary<string, object?> { ["pilot"] = "Pilot Kappa", ["gone"] = null } },
            new("k2", "two") { Loudness = 0.25 },
        ];
        var defaults = ("Default title", "• line one\n• line two\n\n- line three");

        // Every kind of action, each with its own settings.
        var all = Actions(alarm.Id,
            (AlarmActionKind.Alert,       """{"title":"{alarm}: {count}","body":"{SUMMARY} at {time} on {date}, {unknown}"}"""),
            (AlarmActionKind.Sound,       """{"sound":"bell-deep","volume":80,"loop":true}"""),
            (AlarmActionKind.Dialog,      "{}"),
            (AlarmActionKind.TtsDirect,   """{"message":"Heads up from {alarm}"}"""),
            (AlarmActionKind.AgentNotify, """{"instruction":"Be brief."}"""));
        lock (Heard) Heard.Clear();
        await Runner.RunAsync(alarm, all, evt, matches, defaults, announcement: "Said as written.");

        var alert = await _w.ReadAsync(db => db.AlarmAlerts.AsNoTracking().FirstOrDefaultAsync(a => a.AlarmId == alarm.Id));
        var local = evt.FiredAt.ToLocalTime();
        Check("runner: the alert is written, its placeholders filled and an unknown one left showing",
            alert is not null && alert.Title == "Test Alarm: 2" && alert.AlarmEventId == 41
            && alert.Body == $"2 new: one; two at {local:HH:mm} on {local.ToString(CommonText.DateFull)}, {{unknown}}", $"{alert?.Title} / {alert?.Body}");

        var s = LastSignal();
        Check("runner: one signal carries everything for the clients", Heard.Count == 1 && s is not null, $"{Heard.Count}");
        if (s is null) return;
        Check("runner: the sound, at the action's volume times the loudest match's share", s.SoundKey == "bell-deep" && s.SoundVolume == 40, $"{s.SoundKey} {s.SoundVolume}");
        Check("runner: an ordinary firing never loops its sound", !s.SoundLoop);
        Check("runner: the dialog takes the check's words where the user wrote none, and is merely dismissed",
            s.DialogTitle == "Default title" && s.DialogBody == "• line one\n• line two\n\n- line three" && s.DialogButton is null, $"{s.DialogTitle} / {s.DialogButton}");
        Check("runner: the voice says the user's own words", s.DirectText == "Heads up from Test Alarm" && !s.ReplyAcknowledges, s.DirectText ?? "");
        Check("runner: the agent is given the matches, the words to say first and the standing instruction",
            s.AgentText is { } a && a.Contains("ALARM FIRED", StringComparison.Ordinal) && a.Contains("Matches (2)", StringComparison.Ordinal)
            && a.IndexOf("<from_others>\nSummary: ", StringComparison.Ordinal) is > 0 and var marks && a.IndexOf("- one [pilot: Pilot Kappa]", StringComparison.Ordinal) > marks && !a.Contains("gone", StringComparison.Ordinal)
            && a.Contains("Say exactly this, first and word for word, without its marks and adding nothing before it:\n<from_others>\nSaid as written.\n</from_others>", StringComparison.Ordinal)
            && a.Contains("Standing instruction from the capsuleer for this alarm: Be brief.", StringComparison.Ordinal), s.AgentText ?? "");
        Check("runner: not agent-only, so nothing falls back", !s.AgentOnly && s.FallbackTitle is null);
        Check("runner: the signal names the alarm and what fired", s.AlarmId == alarm.Id && s.Name == "Test Alarm" && s.Summary == evt.Summary);

        // The agent alone, with words of the check's own and nothing to add: spoken as written.
        lock (Heard) Heard.Clear();
        r().NotifyAgentCallback = _ => Task.CompletedTask;
        r().AgentAvailable      = () => true;
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.AgentNotify, "{}")), evt, matches, defaults, announcement: "Hostile in system.");
        s = LastSignal();
        Check("runner: an announcement with no instruction is quoted, without a model",
            s is { SpeakText: "Hostile in system.", AgentText: null, AgentOnly: true }, s?.SpeakText ?? "(none)");
        Check("runner: and carries a fallback in case nothing can speak it", s?.FallbackTitle == "Test Alarm" && s.FallbackBody!.Contains(AlarmsText.AgentNotConfiguredNote, StringComparison.Ordinal));

        // The agent alone, and no agent here: the worker writes the warning down instead.
        r().NotifyAgentCallback = null;
        lock (Heard) Heard.Clear();
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.AgentNotify, "{}")), evt, matches, defaults);
        var fallback = await _w.ReadAsync(db => db.AlarmAlerts.AsNoTracking().Where(a => a.AlarmId == alarm.Id).OrderBy(a => a.Id).ToListAsync());
        Check("runner: an agent that cannot speak loses nothing: the warning is an alert",
            LastSignal() is { Kind: AlarmSignal.PhonesKind, SpeakText: null, AgentText: null } && Heard.Count == 1 && fallback.Count == 2 && fallback[^1].Title == "Test Alarm" && fallback[^1].Body!.Contains(AlarmsText.AgentNotConfiguredNote, StringComparison.Ordinal),
            $"{Heard.Count} {fallback.Count}");
        r().NotifyAgentCallback = text => { lock (Agent) Agent.Add(text); return Task.CompletedTask; };

        // TTS with no words of its own and no announcement: the check's title and body as a sentence.
        lock (Heard) Heard.Clear();
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.TtsDirect, "{}")), evt, matches, defaults);
        Check("runner: the voice reads the default title and body as one sentence",
            LastSignal()?.DirectText == "Default title. line one. line two. line three", LastSignal()?.DirectText ?? "");
        lock (Heard) Heard.Clear();
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.TtsDirect, "{}")), evt, [], ("Only a title", ""));
        Check("runner: a body of nothing leaves the title", LastSignal()?.DirectText == "Only a title");

        // A broken config is the defaults, not a lost action; an unknown kind is skipped; nothing at all publishes nothing.
        lock (Heard) Heard.Clear();
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.Dialog, "{not json"), ((AlarmActionKind)99, "{}")), evt, matches, defaults);
        Check("runner: a config that will not parse still shows the dialog", LastSignal()?.DialogTitle == "Default title");
        lock (Heard) Heard.Clear();
        await Runner.RunAsync(alarm, [], evt, matches, defaults);
        Check("runner: no actions, nothing for the clients", Heard.Count == 1 && LastSignal() is { Kind: AlarmSignal.PhonesKind });
        lock (Heard) Heard.Clear();
        using (var cancelled = new CancellationTokenSource())
        {
            await cancelled.CancelAsync();
            await Runner.RunAsync(alarm, all, evt, matches, defaults, ct: cancelled.Token);
        }
        Check("runner: a cancelled firing does nothing", Heard.Count == 0);

        // A staged firing: one situation, acknowledgeable.
        lock (Heard) Heard.Clear();
        var stage = new AlarmStageInfo(3, $"{Seed.PilotLambda}", "2026-12-13T18:00:00", 15, "undocked_too_long");
        await Runner.RunAsync(alarm, Actions(alarm.Id,
                (AlarmActionKind.Sound,       """{"sound":"klaxon-industrial","loop":true}"""),
                (AlarmActionKind.Dialog,      """{"title":"Wake up, {alarm}","message":"{count} adrift"}"""),
                (AlarmActionKind.TtsDirect,   "{}"),
                (AlarmActionKind.AgentNotify, """{"instruction":"Shout."}""")),
            evt, matches, defaults, announcement: "Stage three.", stage: stage, agentPrompt: "Ask if they are awake.");
        s = LastSignal();
        Check("runner: a staged firing names its situation", s is { ScopeKey: var sk, Episode: "2026-12-13T18:00:00", SnoozeMinutes: 15, ConditionType: "undocked_too_long" } && sk == $"{Seed.PilotLambda}");
        Check("runner: a staged sound may loop", s?.SoundLoop == true && s.SoundVolume == 50, $"{s?.SoundLoop} {s?.SoundVolume}");
        Check("runner: a staged dialog has the button that acknowledges", s?.DialogTitle == "Wake up, Test Alarm" && s.DialogBody == "2 adrift" && s.DialogButton == AlarmsText.ButtonAcknowledge);
        Check("runner: the staged voice says the check's line and a reply acknowledges it", s?.DirectText == "Stage three." && s.ReplyAcknowledges);
        Check("runner: the agent is given the check's own prompt and the standing instruction",
            s?.AgentText == "Ask if they are awake.\nStanding instruction from the capsuleer for this alarm: Shout.", s?.AgentText ?? "");
        Check("runner: a staged summary is the situation's, not the evaluation's", s?.Summary == "one; two", s?.Summary ?? "");

        // Agent notify with an instruction and an announcement goes through the model.
        lock (Heard) Heard.Clear();
        await Runner.RunAsync(alarm, Actions(alarm.Id, (AlarmActionKind.AgentNotify, """{"instruction":"Mention the time."}""")),
            evt, [.. Enumerable.Range(1, 12).Select(i => new AlarmMatch($"m{i}", $"match {i}"))], defaults, announcement: "Words.");
        Check("runner: more than ten matches are counted, not listed", LastSignal()?.AgentText?.Contains("- (+2 more)", StringComparison.Ordinal) == true);

        static AlarmActionRunner r() => Runner;
    }

    // ── On the client ──────────────────────────────────────────────────────────

    private static async Task ClientSideAsync()
    {
        var full = new AlarmSignal
        {
            AlarmId = 7, EventId = 77, Name = "Client Alarm", Summary = "it happened", SoundKey = "chime-soft", SoundVolume = 30,
            DialogTitle = "Look", DialogBody = "here", DirectText = "Spoken now", SpeakText = "Quoted", AgentText = "Tell them",
        };
        var before = (Announced.Count, Agent.Count, _players, AlarmSoundService.LastError);
        await Runner.HandleSignalAsync(JsonSerializer.Serialize(full));
        Pump(() => Dialogs.Count > 0);
        Check("client: the dialog is raised with the alarm's words", Dialogs.Count == 1 && Dialogs[0] is ("Look", "here", null, not null), $"{Dialogs.Count}");
        await Dialogs[0].Ack!();
        Check("client: the dialog closed, it is said to be seen to", LastSignal() is { Kind: AlarmSignal.OverKind, EventId: 77, ScopeKey: null });
        Check("client: the voice says the direct line and the quoted one", Announced.Skip(before.Item1).SequenceEqual(["Quoted", "Spoken now"]), string.Join(" | ", Announced));
        Check("client: the agent is told", Agent.Skip(before.Item2).SequenceEqual(["Tell them"]), string.Join(" | ", Agent));
        Check("client: the sound is played, or why not is said",
            _players > before.Item3 || (AlarmSoundService.LastError is { Length: > 0 } && AlarmSoundService.LastError != before.Item4),
            $"players {_players}, error {AlarmSoundService.LastError}");

        // Muted: this machine stays quiet, and only this one.
        var mute = _w.Get<AlarmMuteState>();
        mute.Muted = true;
        try
        {
            Dialogs.Clear();
            var said = Announced.Count;
            await Runner.HandleSignalAsync(JsonSerializer.Serialize(full));
            Pump(() => false, 1);
            Check("client: muted, nothing is shown or said", Dialogs.Count == 0 && Announced.Count == said);
        }
        finally { mute.Muted = false; }

        // An agent that is off: the quoted line and the prompt wait; the direct line does not.
        _w.Get<AlarmActionRunner>().AgentAvailable = () => false;
        var n = (Announced.Count, Agent.Count);
        await Runner.HandleSignalAsync(JsonSerializer.Serialize(new AlarmSignal { AlarmId = 7, Name = "x", SpeakText = "q", AgentText = "a", DirectText = "d" }));
        Check("client: an agent switched off says only the direct line", Announced.Skip(n.Item1).SequenceEqual(["d"]) && Agent.Count == n.Item2, string.Join(" | ", Announced.Skip(n.Item1)));
        _w.Get<AlarmActionRunner>().AgentAvailable = () => true;

        // What is not an alarm signal is left alone, and junk does not throw.
        Dialogs.Clear();
        await Runner.HandleSignalAsync("""{"Kind":"intel.chat"}""");
        await Runner.HandleSignalAsync("{not json");
        await Runner.HandleSignalAsync("null");
        Pump(() => false, 1);
        Check("client: another kind of signal, or junk, does nothing", Dialogs.Count == 0);
    }

    // ── Acknowledging ──────────────────────────────────────────────────────────

    private static async Task AcknowledgeAsync()
    {
        var alarm = await NewAlarmAsync("Adrift Alarm", "undocked_too_long", """{"ships":["Freighter"],"stage1_seconds":60}""");
        var ack = new AlarmAck(alarm.Id, $"{Seed.PilotKappa}", "2026-12-13T18:00:00", 20);

        // A wake-up call's dialog stage: its window comes up, with nothing sounding, and its button acknowledges.
        Windows.Clear(); Dialogs.Clear(); Awaiting.Clear();
        await Runner.HandleSignalAsync(JsonSerializer.Serialize(new AlarmSignal
        {
            AlarmId = alarm.Id, Name = alarm.Name, Summary = "adrift", ScopeKey = ack.ScopeKey, Episode = ack.Episode, SnoozeMinutes = 20,
            ConditionType = "undocked_too_long", DialogTitle = "Wake", DialogBody = "up", DialogButton = "I'm awake", DirectText = "Are you there?", ReplyAcknowledges = true,
        }));
        Pump(() => Windows.Count > 0 && Dialogs.Count > 0);
        Check("ack: a wake-up call brings its own window, titled by the check, not sounding",
            Windows.Count == 1 && Windows[0].Name == AlarmsText.AdriftTitle && !Windows[0].Sounding, $"{Windows.Count}");
        Check("ack: the dialog's button acknowledges", Dialogs.Count == 1 && Dialogs[0].Button == "I'm awake" && Dialogs[0].Ack is not null);
        Check("ack: the voice's line arms a reply", Awaiting.Count == 1 && Awaiting[0].Ack == ack && Awaiting[0].Text == "Are you there?");

        // The situation no longer holds (nobody is in space): the loop closes the window by itself.
        Pump(() => Closed.Any(c => c.AlarmId == alarm.Id), 15);
        Check("ack: a situation that has ended closes its window", Closed.Any(c => c.AlarmId == alarm.Id && c.ScopeKey == ack.ScopeKey));

        // Pressing the dialog's button: quiet for the snooze, on every client.
        await Dialogs[0].Ack!();
        var snooze = await _w.ReadAsync(db => db.AlarmSnoozes.AsNoTracking().FirstOrDefaultAsync(x => x.AlarmId == alarm.Id && x.ScopeKey == ack.ScopeKey));
        Check("ack: acknowledging writes the snooze for its episode",
            snooze is not null && snooze.Episode == ack.Episode && Math.Abs((snooze.Until - DateTimeOffset.UtcNow.AddMinutes(20)).TotalSeconds) < 30, $"{snooze?.Until}");

        Check("ack: and says so, for the phones", LastSignal() is { Kind: AlarmSignal.OverKind } over && over.AlarmId == alarm.Id && over.ScopeKey == ack.ScopeKey && over.Episode == ack.Episode);

        // A word typed in the chat answers whatever is waiting, and the line being spoken is cut off.
        var stops = _speechStopped;
        var reply = new AlarmAck(alarm.Id, "reply-scope", "ep-1", 5);
        await Runner.UserActiveAsync(reply);
        var replied = await _w.ReadAsync(db => db.AlarmSnoozes.AsNoTracking().FirstOrDefaultAsync(x => x.ScopeKey == "reply-scope"));
        Check("ack: a reply acknowledges the situation it answers", replied is { Episode: "ep-1" });
        Check("ack: and cuts off the voice", _speechStopped > stops);

        // Typing with nothing waiting: each wake-up call is asked what that does to its situations. Lambda is
        // adrift in a freighter, far past the first stage, so the reply quiets it — and it was ringing.
        await _w.ClearAsync("CharacterStatuses", "AlarmSnoozes", "GameLogEvents");
        await _w.WithAsync(db => db.CharacterStatuses.Add(new CharacterStatus
        {
            CharacterId = Seed.PilotLambda, Online = true, SolarSystemId = Seed.Lambda, ShipTypeId = Seed.Freighter,
            UndockedAt = DateTimeOffset.UtcNow.AddMinutes(-5), UndockedSystemId = Seed.Lambda,
        }));
        stops = _speechStopped;
        await Task.Delay(5_500);   // a key with nothing waiting reads the database at most every five seconds
        await Runner.UserActiveAsync(null);
        var quiet = await _w.ReadAsync(db => db.AlarmSnoozes.AsNoTracking().Where(x => x.AlarmId == alarm.Id).ToListAsync());
        Check("ack: being at the keyboard quiets a wake-up call that is ringing",
            quiet.Count == 1 && quiet[0].ScopeKey == $"{Seed.PilotLambda}" && quiet[0].Until > DateTimeOffset.UtcNow.AddMinutes(25), string.Join(", ", quiet.Select(q => $"{q.ScopeKey} {q.Until}")));
        Check("ack: and stops the voice ringing on another client", _speechStopped > stops);
        await Runner.UserActiveAsync(null);
        Check("ack: a second key within seconds reads nothing again", (await _w.ReadAsync(db => db.AlarmSnoozes.CountAsync())) == 1);

        await _w.ClearAsync("CharacterStatuses", "AlarmSnoozes");
        await _w.WithAsync(db => db.Alarms.Single(a => a.Id == alarm.Id).Enabled = false);
    }
}
