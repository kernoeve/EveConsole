using System.Text;
using System.Text.Json;
using EveConsole.Agent;
using EveConsole.Alarms;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// Turns a firing into its effects. The UI-facing ones are callbacks set by MainWindow after
/// startup — the same arrangement <see cref="Agent.AgentService"/> uses for its action tools —
/// so the evaluation loop stays free of view concerns and still works headless.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public sealed class AlarmActionRunner
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AlarmSoundService               _sounds;
    private readonly AppErrorLogger                  _errors;
    private readonly ClientSignals                   _signals;
    private readonly AlarmMuteState                  _mute;
    private readonly AlarmConditionRegistry          _registry;
    private readonly AlarmPoster                     _poster;
    private readonly Online.EveChatService?          _eveChat;

    public AlarmActionRunner(
        IDbContextFactory<AppDbContext> dbFactory,
        AlarmSoundService               sounds,
        AppErrorLogger                  errors,
        ClientSignals                   signals,
        AlarmMuteState                  mute,
        AlarmConditionRegistry          registry,
        AlarmPoster                     poster,
        Online.EveChatService?          eveChat = null)
    {
        _dbFactory = dbFactory;
        _sounds    = sounds;
        _errors    = errors;
        _signals   = signals;
        _mute      = mute;
        _registry  = registry;
        _poster    = poster;
        _eveChat   = eveChat;
    }

    /// <summary>Hands the agent something to tell the user about. Set by MainWindow.</summary>
    public Func<string, Task>? NotifyAgentCallback { get; set; }

    /// <summary>Has the agent say a text exactly as given, at once, in its own voice — no model.</summary>
    public Func<string, Task>? AnnounceCallback { get; set; }

    /// <summary>
    /// Tells the agent panel that the next thing the capsuleer says, whatever it is, acknowledges
    /// this situation. Set by MainWindow. Deterministic on purpose: a wake-up call must not
    /// depend on a model remembering to call a tool.
    /// </summary>
    public Action<AlarmAck, string?>? AwaitReplyCallback { get; set; }

    /// <summary>
    /// Raises a top-most dialog: (title, message, button, on-acknowledge). The button and the
    /// callback are null for an ordinary firing, whose dialog is merely dismissed. Set by MainWindow.
    /// </summary>
    public Action<string, string, string?, Func<Task>?>? ShowDialogCallback { get; set; }

    /// <summary>
    /// A situation waits to be acknowledged — a repeating sound has started, or a wake-up call
    /// has reached a stage: show the window whose one button acknowledges it, or bring it to the
    /// front, saying whether the sound repeats yet: (situation, name, summary, sounding,
    /// acknowledge). Separate from the Dialog action, which may not have been chosen — a sound
    /// that will not stop until acknowledged must bring its own way of being acknowledged, and a
    /// wake-up call one that needs no word to the agent. Set by MainWindow.
    /// </summary>
    public Action<AlarmAck, string, string, bool, Func<Task>>? SoundStartedCallback { get; set; }

    /// <summary>The situation has ended of itself, or was answered elsewhere — close its window. Set by MainWindow.</summary>
    public Action<AlarmAck>? SoundStoppedCallback { get; set; }

    /// <summary>Cuts off what the voice is saying — a wake-up line the capsuleer has already
    /// answered by typing or speaking. Set by MainWindow.</summary>
    public Action? StopSpeechCallback { get; set; }

    /// <summary>True when the agent is configured well enough for AgentNotify to reach the user.</summary>
    public Func<bool>? AgentAvailable { get; set; }

    /// <summary>
    /// Turns a firing into its effects. Runs on the client holding the worker lease.
    ///
    /// <para>⚠️ Only the Alert and Send actions happen here. The others — a sound, a dialog, the agent
    /// speaking — happen at a person's machine, and the worker may be headless or on a server in
    /// another room. So it does the two that must happen once for all clients, resolves the wording for
    /// the rest while it still has the matches in hand, and publishes. Every client, this one
    /// included, then performs whatever it is willing to.</para>
    ///
    /// <para>That wording — titles, the announcement, the dialog's button — is in the worker's
    /// interface language, and a client set to another shows it as sent. What the agent is told
    /// around it stays English.</para>
    /// </summary>
    /// <param name="defaults">
    /// Title and body supplied by the condition, used wherever the user has not written their
    /// own. Resolved by the caller, which is what holds the registry.
    /// </param>
    public async Task RunAsync(
        Alarm                        alarm,
        IReadOnlyList<AlarmAction>   actions,
        AlarmEvent                   evt,
        IReadOnlyList<AlarmMatch>    matches,
        (string Title, string Body)  defaults,
        string?                      announcement = null,
        AlarmStageInfo?              stage        = null,
        string?                      agentPrompt  = null,
        CancellationToken            ct           = default)
    {
        // ⚠️ Every action the alarm defines runs for every match it fired on: none is kept for some news
        // and not other. Different behaviour for different news is more alarms, each with its own range
        // (user, 2026-11-13).
        // The Sound action's share of its volume: the loudest match's, when the check says how near it is.
        var loudness = matches.Count == 0 ? 1 : Math.Clamp(matches.Max(m => m.Loudness), 0, 1);

        // A staged firing is one situation; its summary is that, not the whole evaluation's.
        var signal = new AlarmSignal
        {
            AlarmId = alarm.Id,
            EventId = evt.Id,
            Name    = alarm.Name,
            Summary = stage is null ? evt.Summary : string.Join("; ", matches.Take(3).Select(m => m.Summary)),
        };

        // A staged firing carries what an acknowledgement would name, so every client can take
        // one — and ask the condition, between plays of a repeating sound, whether it still holds.
        if (stage is not null)
        {
            signal.ScopeKey      = stage.ScopeKey;
            signal.Episode       = stage.Episode;
            signal.SnoozeMinutes = stage.SnoozeMinutes;
            signal.ConditionType = stage.ConditionType;
        }

        // Whether anything other than the agent was asked for. Decides, below, if silence from the
        // agent would lose the firing altogether.
        var somethingElse = false;
        // What the alarm says where it is read rather than heard: what a phone is told that wants to hear of every alarm.
        (string Title, string Body)? said = null;

        foreach (var action in actions)
        {
            if (ct.IsCancellationRequested) break;

            JsonElement cfg;
            try { cfg = JsonElement.Parse(action.ConfigJson ?? "{}"); }
            catch { cfg = default; }

            try
            {
                switch (action.Kind)
                {
                    case AlarmActionKind.Alert:
                        // A row, so it reaches every client whether or not it was listening,
                        // muted, or even running.
                        said = await RunAlertAsync(alarm, evt, cfg, defaults, ct);
                        somethingElse = true;
                        break;

                    case AlarmActionKind.Send:
                        // Not waited for: a slow service must not hold up the sound, nor the other alarms.
                        var (service, destination, _) = AlarmPoster.ReadConfig(action.ConfigJson);
                        _poster.Post(alarm, new AlarmPost(service, destination,
                            Expand(Str(cfg, "title")   ?? defaults.Title, alarm, evt),
                            Expand(Str(cfg, "message") ?? defaults.Body,  alarm, evt),
                            Int(cfg, "priority") ?? AlarmPoster.DefaultPriority,
                            stage is not null ? TimeSpan.Zero : AlarmPoster.Minute * Math.Clamp(Int(cfg, "hold_minutes") ?? AlarmPoster.DefaultHoldMinutes, 0, 1440)));
                        somethingElse = true;
                        break;

                    case AlarmActionKind.Sound:
                        signal.SoundKey    = Str(cfg, "sound")  ?? AlarmSoundService.DefaultKey;
                        // Quieter for what is further out, when the check says how near it is: the
                        // action's volume times the loudest match's share.
                        signal.SoundVolume = (int)Math.Round((Int(cfg, "volume") ?? 100) * loudness);
                        // Only a staged firing can be acknowledged, so only one can loop.
                        signal.SoundLoop   = stage is not null && Bool(cfg, "loop");
                        somethingElse      = true;
                        break;

                    case AlarmActionKind.Dialog:
                        signal.DialogTitle  = Expand(Str(cfg, "title")   ?? defaults.Title, alarm, evt);
                        signal.DialogBody   = Expand(Str(cfg, "message") ?? defaults.Body,  alarm, evt);
                        signal.DialogButton = stage is not null ? AlarmsText.ButtonAcknowledge : null;
                        somethingElse       = true;
                        said ??= (signal.DialogTitle, signal.DialogBody);
                        break;

                    case AlarmActionKind.Phone:
                        signal.PhoneTitle = Expand(Str(cfg, "title")   ?? defaults.Title, alarm, evt);
                        signal.PhoneBody  = ForPhone(Expand(Str(cfg, "message") ?? defaults.Body, alarm, evt));
                        somethingElse     = true;
                        break;

                    case AlarmActionKind.EveChat:
                        // Here and not at the clients: it is posted once, however many are listening.
                        var post = Str(cfg, "message") is { Length: > 0 } words ? Expand(words, alarm, evt) : $"**{defaults.Title}**\n{defaults.Body}";
                        if (Str(cfg, "server") is not { } server || Str(cfg, "channel") is not { } channel) throw new InvalidOperationException(AlarmsText.ErrNoChannel);
                        // ⚠️ Not waited for: a server that does not answer would hold up the sound that wakes somebody.
                        if (_eveChat is { } chat) _ = PostAsync(chat, server, channel, post, alarm.Id);
                        somethingElse = true;
                        break;

                    case AlarmActionKind.TtsDirect:
                        // The user's own words if they wrote any, else what the check composed,
                        // else the check's default title and body read as a sentence.
                        signal.DirectText = Str(cfg, "message") is { Length: > 0 } template
                            ? Expand(template, alarm, evt)
                            : announcement ?? DefaultSpeech(defaults);
                        signal.ReplyAcknowledges = stage is not null;
                        somethingElse = true;
                        break;

                    case AlarmActionKind.AgentNotify:
                        // ⚠️ A condition that composed its own announcement is quoted, not
                        // paraphrased, and spoken without a model round trip: for intel the
                        // difference is several seconds, and the order of the facts is the point.
                        // A standing instruction on the alarm still goes through the model, with
                        // the announcement as the text it must say first. A condition that wrote
                        // the whole prompt — a wake-up call that has to let the reply come — is
                        // given to the model as written, plus the standing instruction.
                        if (agentPrompt is not null)
                        {
                            var extra = Str(cfg, "instruction");
                            signal.AgentText = string.IsNullOrWhiteSpace(extra)
                                ? agentPrompt
                                : agentPrompt + $"\nStanding instruction from the capsuleer for this alarm: {extra}";
                            signal.ReplyAcknowledges = stage is not null;
                        }
                        else if (announcement is not null && string.IsNullOrWhiteSpace(Str(cfg, "instruction")))
                            signal.SpeakText = announcement;
                        else
                            signal.AgentText = ComposeAgentPrompt(alarm, evt.Summary, matches, cfg, announcement);
                        break;
                }
            }
            catch (Exception ex)
            {
                // One failed action must not stop the others — a muted sound device should
                // never cost the user the dialog that mattered.
                _errors.Log("AlarmActionRunner", $"{action.Kind} for alarm {alarm.Id}", ex);
            }
        }

        if (signal.PhoneTitle is null)
        {
            var (title, body) = said ?? defaults;
            (signal.AnyTitle, signal.AnyBody) = (title.Length > 0 ? title : alarm.Name, ForPhone(body));
        }

        if ((signal.AgentText is not null || signal.SpeakText is not null) && !somethingElse)
        {
            signal.AgentOnly     = true;
            signal.FallbackTitle = alarm.Name;
            signal.FallbackBody  = evt.Summary + "\n\n" + AlarmsText.AgentNotConfiguredNote;
        }

        // ⚠️ The fallback is decided here rather than by each client, and only by a worker that
        // cannot speak it itself. Left to the clients, every one of them without an agent would
        // write its own copy of the same alert. This keeps a single client behaving exactly as it
        // did before — it is both worker and speaker, so it asks itself — while a headless worker
        // errs towards recording a warning that may also get spoken elsewhere. An extra row in a
        // list you can dismiss is the right way to be wrong about this.
        if (signal.AgentOnly && !CanSpeak())
        {
            await WriteAlertAsync(alarm, evt, signal.FallbackTitle!, signal.FallbackBody!, ct);
            // Without what the clients were to do: they are not asked to.
            await PublishForPhonesAsync(signal, ct);
            return;
        }

        // ⚠️ Every kind of effect, or a stage whose only action is the voice is dropped here
        // unheard — which is how stages one and two of a wake-up call went by in silence.
        if (signal.SoundKey is null && signal.DialogTitle is null && signal.AgentText is null
            && signal.SpeakText is null && signal.DirectText is null && signal.PhoneTitle is null)
        {
            await PublishForPhonesAsync(signal, ct);
            return;
        }

        var payload = JsonSerializer.Serialize(signal);
        // ⚠️ One signal for everything, and one too large is not sent at all: the phones are then told the title.
        if ((signal.PhoneBody ?? signal.AnyBody) is not null && !ClientSignals.Fits(payload))
        {
            signal.PhoneBody = signal.AnyBody = null;
            payload = JsonSerializer.Serialize(signal);
        }
        await _signals.PublishAsync(payload, ct);
    }

    /// <summary>A notification shows a few lines.</summary>
    private static string ForPhone(string body) => body.Length > 400 ? body[..400] + "…" : body;

    private Task PublishForPhonesAsync(AlarmSignal of, CancellationToken ct) => ct.IsCancellationRequested ? Task.CompletedTask : _signals.PublishAsync(JsonSerializer.Serialize(new AlarmSignal
    {
        Kind = AlarmSignal.PhonesKind, AlarmId = of.AlarmId, EventId = of.EventId, Name = of.Name, AnyTitle = of.AnyTitle, AnyBody = of.AnyBody,
        ScopeKey = of.ScopeKey, Episode = of.Episode, SnoozeMinutes = of.SnoozeMinutes, ConditionType = of.ConditionType,
    }), ct);

    private async Task PostAsync(Online.EveChatService chat, string server, string channel, string text, long alarmId)
    {
        try
        {
            if (await chat.PostAsync(server, channel, text) is { Length: > 0 } refused) throw new InvalidOperationException(refused);
        }
        catch (Exception ex) { _errors.Log("AlarmActionRunner", $"{AlarmActionKind.EveChat} for alarm {alarmId}", ex); }
    }

    /// <summary>
    /// Performs the parts of a firing that belong to this machine.
    ///
    /// <para>Reached from <see cref="ClientSignals"/>, on every client including the worker's own
    /// — which is why nothing here asks whether this process raised the alarm.</para>
    /// </summary>
    public async Task HandleSignalAsync(string payload, CancellationToken ct = default)
    {
        AlarmSignal? s;
        try { s = JsonSerializer.Deserialize<AlarmSignal>(payload); }
        catch (Exception ex)
        {
            _errors.Log("AlarmActionRunner", "reading an alarm signal", ex);
            return;
        }

        if (s is null || s.Kind != AlarmSignal.SignalKind) return;

        // Before the mute: a muted client is still a keyboard somebody can answer at.
        if (s.Ack is { } fired && s.ConditionType is { } type && _registry.Find(type) is { ActivityAcknowledges: true })
            lock (_awaitingLock) _awaiting[(fired.AlarmId, fired.ScopeKey)] = (fired, type);

        // ⚠️ Checked here, on the receiving side, and never on the worker. Muting is a fact about
        // this machine — one client can be quiet while another is not — and a worker that filtered
        // on its own setting would silence everybody's.
        if (_mute.Muted) return;

        var ack = s.Ack;

        // The window's heading: what the check says the situation is, or the alarm's name.
        var heading = s.ConditionType is { } kind && _registry.Find(kind)?.AckWindowTitle is { } title ? title : s.Name;

        // A wake-up call shows its window from the first stage, whatever the stage does, and keeps
        // it through the rest: answering it must not depend on talking to the agent. A stage that
        // sets a sound repeating brings the window below, with the sound.
        if (ack is not null && !(s.SoundKey is not null && s.SoundLoop)
            && s.ConditionType is { } watched && _registry.Find(watched) is { ActivityAcknowledges: true })
            StartLoop(ack, watched, null, 0, heading, s.Summary);

        if (s.SoundKey is not null)
        {
            if (s.SoundLoop && ack is not null && s.ConditionType is not null)
                StartLoop(ack, s.ConditionType, s.SoundKey, s.SoundVolume, heading, s.Summary);
            else
            {
                try { await _sounds.PlayAsync(s.SoundKey, s.SoundVolume, ct); }
                catch (Exception ex) { _errors.Log("AlarmActionRunner", $"sound for alarm {s.AlarmId}", ex); }
            }
        }

        if (s.DialogTitle is not null && ShowDialogCallback is { } show)
        {
            // An ordinary alarm's window only closes, and has been read by then.
            Func<Task>? onAcknowledge = ack is not null ? () => AcknowledgeAsync(ack, CancellationToken.None) : () => AlarmsOver.SayAsync(_signals, s.EventId);
            UiThread.Post(() =>
            {
                try { show(s.DialogTitle, s.DialogBody ?? "", s.DialogButton, onAcknowledge); }
                catch { /* a closed window is not an error */ }
            });
        }

        if (s.SpeakText is not null && CanSpeak() && AnnounceCallback is { } announce)
        {
            try { await announce(s.SpeakText); }
            catch (Exception ex) { _errors.Log("AlarmActionRunner", $"announcement for alarm {s.AlarmId}", ex); }
        }

        // Not gated on the agent: a voice is all this needs. The reply-acknowledgement is armed
        // all the same, since the line shows in the agent window and answering it means awake.
        if (s.DirectText is not null && AnnounceCallback is { } speak)
        {
            if (s.ReplyAcknowledges && ack is not null) AwaitReplyCallback?.Invoke(ack, s.DirectText);
            try { await speak(s.DirectText); }
            catch (Exception ex) { _errors.Log("AlarmActionRunner", $"direct speech for alarm {s.AlarmId}", ex); }
        }

        if (s.AgentText is not null && CanSpeak())
        {
            // Armed before the agent speaks, so a reply that comes mid-sentence still counts. No
            // text: the model composed the question and remembers it.
            if (s.ReplyAcknowledges && ack is not null) AwaitReplyCallback?.Invoke(ack, null);
            try { await NotifyAgentCallback!(s.AgentText); }
            catch (Exception ex) { _errors.Log("AlarmActionRunner", $"agent notify for alarm {s.AlarmId}", ex); }
        }
    }

    /// <summary>Whether this process can actually get the agent to say something.</summary>
    private bool CanSpeak() => NotifyAgentCallback is not null && AgentAvailable?.Invoke() != false;

    // ── Acknowledgement ────────────────────────────────────────────────────────

    /// <summary>
    /// Takes an acknowledgement: the situation is quiet for its snooze, on every client. The row
    /// is what the worker's condition and the other clients' repeating sounds read; the local
    /// sound stops at once rather than at its next look. False when it could not be written down.
    /// </summary>
    public async Task<bool> AcknowledgeAsync(AlarmAck ack, CancellationToken ct = default)
    {
        EndLoop((ack.AlarmId, ack.ScopeKey), tellWindow: false);

        try
        {
            await WriteSnoozeAsync(ack.AlarmId, ack.ScopeKey, ack.Episode,
                                   AppClock.UtcNow.AddMinutes(Math.Max(1, ack.SnoozeMinutes)), ct);
            await AlarmsOver.SayAsync(_signals, ack.AlarmId, ack.ScopeKey, ack.Episode);
            return true;
        }
        catch (Exception ex)
        {
            _errors.Log("AlarmActionRunner", $"acknowledging alarm {ack.AlarmId} for {ack.ScopeKey}", ex);
            return false;
        }
    }

    // ── Anything said in the agent chat ────────────────────────────────────────
    //
    // The situations of an ActivityAcknowledges check (the wake-up call) that have fired here
    // and may still be unanswered, whatever their actions were — a stage with only a dialog
    // and a sound is answered by a word in the chat as much as one the agent spoke. Left when
    // acknowledged or found over.
    private readonly object _awaitingLock = new();
    private readonly Dictionary<(long AlarmId, string ScopeKey), (AlarmAck Ack, string ConditionType)> _awaiting = new();

    private readonly SemaphoreSlim _activityGate = new(1, 1);
    private DateTimeOffset _lastActivityPass = DateTimeOffset.MinValue;

    /// <summary>
    /// How often a burst of keys with nothing ringing reads the database. A first-stage clock
    /// restarted up to this late is the price; anything ringing or asked is never held back.
    /// </summary>
    private static readonly TimeSpan ActivityPassGap = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The capsuleer is typing or speaking in the agent chat — called on the first key and the
    /// moment the microphone opens, not when a message is finally sent. Nothing about what they
    /// say is judged: being there is the answer.
    ///
    /// <para>At once, before any database: a repeating sound and its window stop, and so does a
    /// wake-up line still being spoken. Then every <see cref="IAlarmCondition.ActivityAcknowledges"/>
    /// check is asked what the activity does to each of its situations — acknowledged when a
    /// stage is due, the clock restarted when none is yet — and that is written for every
    /// client. <paramref name="replyTo"/>, the situation the agent's last line asked about, and
    /// anything that fired here which the pass did not reach, are acknowledged as a reply
    /// always was.</para>
    /// </summary>
    public async Task UserActiveAsync(AlarmAck? replyTo, CancellationToken ct = default)
    {
        KeyValuePair<(long AlarmId, string ScopeKey), (AlarmAck Ack, string ConditionType)>[] awaiting;
        lock (_awaitingLock) awaiting = _awaiting.ToArray();

        var urgent = awaiting.Length > 0 || replyTo is not null;
        if (urgent)
        {
            foreach (var kv in awaiting) EndLoop(kv.Key, tellWindow: true);
            if (replyTo is not null) EndLoop((replyTo.AlarmId, replyTo.ScopeKey), tellWindow: true);
            try { StopSpeechCallback?.Invoke(); }
            catch (Exception ex) { _errors.Log("AlarmActionRunner", "stopping speech", ex); }
        }
        else if (AppClock.UtcNow - _lastActivityPass < ActivityPassGap) return;

        // One pass at a time. A key with nothing ringing does not queue behind one.
        if (!await _activityGate.WaitAsync(urgent ? Timeout.Infinite : 0, ct)) return;
        try
        {
            _lastActivityPass = AppClock.UtcNow;
            var written = new HashSet<(long, string)>();
            var rang    = false;
            try
            {
                var types = _registry.All.Where(c => c.ActivityAcknowledges).Select(c => c.TypeKey).ToList();
                List<Alarm> alarms;
                await using (var db = await _dbFactory.CreateDbContextAsync(ct))
                    alarms = await db.Alarms.AsNoTracking()
                        .Where(a => a.Enabled && types.Contains(a.ConditionType)).ToListAsync(ct);

                var now = AppClock.UtcNow;
                foreach (var alarm in alarms)
                {
                    if (_registry.Find(alarm.ConditionType) is not { } condition) continue;
                    using var config = JsonDocument.Parse(string.IsNullOrWhiteSpace(alarm.ConditionJson) ? "{}" : alarm.ConditionJson);
                    var resets = await condition.ActivityResetsAsync(config.RootElement, new AlarmEvaluationContext
                    {
                        DbFactory = _dbFactory, ConnectionString = "", Alarm = alarm, Now = now,
                    }, ct);
                    foreach (var r in resets)
                    {
                        await WriteSnoozeAsync(alarm.Id, r.ScopeKey, r.Episode, r.Until, ct);
                        written.Add((alarm.Id, r.ScopeKey));
                        rang |= r.Ringing;
                        if (r.Ringing) await AlarmsOver.SayAsync(_signals, alarm.Id, r.ScopeKey, r.Episode);
                    }
                }
            }
            catch (Exception ex) { _errors.Log("AlarmActionRunner", "resetting wake-up calls on activity", ex); }

            // Ringing on another client, so nothing here knew to cut the voice.
            if (rang && !urgent)
            {
                try { StopSpeechCallback?.Invoke(); }
                catch (Exception ex) { _errors.Log("AlarmActionRunner", "stopping speech", ex); }
            }

            foreach (var kv in awaiting)
            {
                lock (_awaitingLock) _awaiting.Remove(kv.Key);
                if (written.Contains(kv.Key)) continue;
                var holds = false;
                try
                {
                    // Still going on and not yet acknowledged, here or on another client.
                    holds = _registry.Find(kv.Value.ConditionType) is { } condition
                         && await condition.StillHoldsAsync(kv.Key.AlarmId, kv.Key.ScopeKey, kv.Value.Ack.Episode, _dbFactory, ct);
                }
                catch (Exception ex) { _errors.Log("AlarmActionRunner", $"checking alarm {kv.Key.AlarmId} still holds", ex); }
                if (!holds) continue;
                await AcknowledgeAsync(kv.Value.Ack, ct);
                written.Add(kv.Key);
            }

            if (replyTo is not null && !written.Contains((replyTo.AlarmId, replyTo.ScopeKey)))
                await AcknowledgeAsync(replyTo, ct);
        }
        finally { _activityGate.Release(); }
    }

    /// <summary>The situation's episode is quiet until then, for the worker's condition and every client.</summary>
    private async Task WriteSnoozeAsync(long alarmId, string scopeKey, string episode, DateTimeOffset until, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var row = await db.AlarmSnoozes.FindAsync([alarmId, scopeKey], ct);
        if (row is null)
            db.AlarmSnoozes.Add(new AlarmSnooze { AlarmId = alarmId, ScopeKey = scopeKey, Episode = episode, Until = until });
        else
        {
            row.Episode = episode;
            row.Until   = until;
        }
        await db.SaveChangesAsync(ct);
    }

    // ── A situation that will not go away until someone is awake ───────────────
    //
    // One player, so one loop, over however many situations are waiting at once; a situation
    // leaves the set when it is acknowledged here, or when the condition says it no longer
    // holds — acknowledged on another client, docked, jumped, logged off. A wake-up call joins
    // at its first stage with no sound, only its window to keep or close; the stage that sets a
    // sound repeating gives it one. Between plays, not mid-note, because a klaxon cut short
    // sounds like a fault rather than a decision.
    private readonly object _loopLock = new();
    private readonly Dictionary<(long AlarmId, string ScopeKey), (string Episode, string ConditionType, string? SoundKey, int Volume)> _loops = new();
    private Task? _loopTask;
    private static readonly TimeSpan LoopGap = TimeSpan.FromSeconds(1.5);

    /// <summary>How often a situation with nothing to play asks whether it still holds.</summary>
    private static readonly TimeSpan WatchGap = TimeSpan.FromSeconds(5);

    /// <param name="soundKey">Null: watched for its window only, or keeping a sound an earlier stage started.</param>
    private void StartLoop(AlarmAck ack, string conditionType, string? soundKey, int volume, string name, string summary)
    {
        lock (_loopLock)
        {
            if (soundKey is null && _loops.TryGetValue((ack.AlarmId, ack.ScopeKey), out var was))
                (soundKey, volume) = (was.SoundKey, was.Volume);
            _loops[(ack.AlarmId, ack.ScopeKey)] = (ack.Episode, conditionType, soundKey, volume);
            if (_loopTask is null || _loopTask.IsCompleted) _loopTask = Task.Run(LoopAsync);
        }

        // One window per situation, however many stages it reaches; each brings it to the front,
        // and the one that starts the sound says so on it. The button cuts off a line still being
        // spoken, as a word in the chat does.
        var sounding = soundKey is not null;
        if (SoundStartedCallback is { } started)
            UiThread.Post(() =>
            {
                try
                {
                    started(ack, name, summary, sounding, () =>
                    {
                        try { StopSpeechCallback?.Invoke(); }
                        catch (Exception ex) { _errors.Log("AlarmActionRunner", "stopping speech", ex); }
                        return AcknowledgeAsync(ack);
                    });
                }
                catch (Exception ex) { _errors.Log("AlarmActionRunner", "sound window", ex); }
            });
    }

    /// <summary>
    /// Takes a situation out of the ring: the sound stops if it was the last, and its window is
    /// closed — unless the window is what ended it, in which case it is closing itself.
    /// </summary>
    private void EndLoop((long AlarmId, string ScopeKey) key, bool tellWindow)
    {
        bool removed;
        lock (_loopLock)
        {
            removed = _loops.Remove(key);
            if (!_loops.Values.Any(l => l.SoundKey is not null)) _sounds.Stop();
        }

        if (removed && tellWindow && SoundStoppedCallback is { } stopped)
            UiThread.Post(() =>
            {
                try { stopped(new AlarmAck(key.AlarmId, key.ScopeKey, "", 0)); }
                catch (Exception ex) { _errors.Log("AlarmActionRunner", "sound window", ex); }
            });
    }

    private async Task LoopAsync()
    {
        while (true)
        {
            KeyValuePair<(long AlarmId, string ScopeKey), (string Episode, string ConditionType, string? SoundKey, int Volume)>[] ringing;
            lock (_loopLock)
            {
                if (_loops.Count == 0) return;
                ringing = _loops.ToArray();
            }

            // Muting this client is an acknowledgement of everything — of the noise, not the
            // situation, which goes on being recorded for the others.
            if (_mute.Muted)
            {
                foreach (var kv in ringing) EndLoop(kv.Key, tellWindow: true);
                return;
            }

            foreach (var kv in ringing)
            {
                var holds = false;
                try
                {
                    holds = _registry.Find(kv.Value.ConditionType) is { } condition
                         && await condition.StillHoldsAsync(kv.Key.AlarmId, kv.Key.ScopeKey, kv.Value.Episode, _dbFactory, CancellationToken.None);
                    // It ended of itself, docked say: the phones hear of it from here, as the window does.
                    if (!holds) await AlarmsOver.SayAsync(_signals, kv.Key.AlarmId, kv.Key.ScopeKey, kv.Value.Episode);
                }
                catch (Exception ex) { _errors.Log("AlarmActionRunner", $"checking alarm {kv.Key.AlarmId} still holds", ex); }

                if (!holds) EndLoop(kv.Key, tellWindow: true);
            }

            (string? SoundKey, int Volume) next;
            lock (_loopLock)
            {
                if (_loops.Count == 0) return;
                var v = _loops.Values.FirstOrDefault(l => l.SoundKey is not null);
                next = (v.SoundKey, v.Volume);
            }

            // Nothing ringing yet: only windows to keep or close.
            if (next.SoundKey is null)
            {
                await Task.Delay(WatchGap);
                continue;
            }

            try { await _sounds.PlayAsync(next.SoundKey, next.Volume); }
            catch (Exception ex) { _errors.Log("AlarmActionRunner", "repeating sound", ex); }

            await Task.Delay(LoopGap);
        }
    }

    private string ComposeAgentPrompt(
        Alarm alarm, string summary, IReadOnlyList<AlarmMatch> matches, JsonElement cfg, string? announcement = null)
    {
        var extra = Str(cfg, "instruction");

        // The detail of each match goes over too, not just the count. Without it the agent can
        // only say "something happened"; with it, it can say which pilot, in which ship, where.
        var detail = new StringBuilder();
        foreach (var m in matches.Take(10))
        {
            detail.Append("- ").Append(m.Summary);
            if (m.Detail is { Count: > 0 })
            {
                detail.Append(" [")
                      .Append(string.Join(", ", m.Detail
                          .Where(kv => kv.Value is not null)
                          .Select(kv => $"{kv.Key}: {kv.Value}")))
                      .Append(']');
            }
            detail.AppendLine();
        }
        if (matches.Count > 10) detail.AppendLine($"- (+{matches.Count - 10} more)");

        var message =
            $"""
             ALARM FIRED — this is the prompt, not a request to look something up.

             Alarm: {alarm.Name}
             {OthersText.Mark($"Summary: {summary}\nMatches ({matches.Count}):\n{detail}")}
             {(announcement is null
                 ? "Tell the capsuleer what happened, in one or two sentences, in your own words, using\n" +
                   "the detail above."
                 : "Say exactly this, first and word for word, without its marks and adding nothing before it:\n" + OthersText.Mark(announcement) + "\n" +
                   "Every fact is in that sentence and in the order it matters; do not reorder it, pad it,\n" +
                   "or say who reported it.")} Do not call any tools to confirm it — the alarm already did the
             checking, and everything you need is in this message. Do not ask a follow-up
             question; just report it.
             {(string.IsNullOrWhiteSpace(extra) ? "" : $"\nStanding instruction from the capsuleer for this alarm: {extra}")}
             """;

        return message;
    }

    private async Task<(string Title, string Body)> RunAlertAsync(
        Alarm alarm, AlarmEvent evt, JsonElement cfg, (string Title, string Body) defaults, CancellationToken ct)
    {
        // Absent config means "use the default", which is what the editor writes when the
        // capsuleer leaves the box ticked.
        var title = Expand(Str(cfg, "title") ?? defaults.Title, alarm, evt);
        var body  = Expand(Str(cfg, "body")  ?? defaults.Body,  alarm, evt);
        await WriteAlertAsync(alarm, evt, title, body, ct);
        return (title, body);
    }

    private async Task WriteAlertAsync(Alarm alarm, AlarmEvent evt, string title, string body, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        db.AlarmAlerts.Add(new AlarmAlert
        {
            AlarmId      = alarm.Id,
            AlarmEventId = evt.Id,
            CreatedAt    = evt.FiredAt,
            Title        = title,
            Body         = body,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A check's default title and body as one spoken sentence: the title, then the lines of
    /// the body without their bullets. What TTS Direct says for a check that composes no
    /// announcement of its own — a timer, a price, a query.
    /// </summary>
    private static string DefaultSpeech((string Title, string Body) defaults)
    {
        var lines = defaults.Body
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.TrimStart('•', '-', ' '))
            .Where(l => l.Length > 0)
            .Take(6);
        var body = string.Join(". ", lines);
        return string.IsNullOrWhiteSpace(body) ? defaults.Title : $"{defaults.Title}. {body}";
    }

    /// <summary>
    /// Substitutes the placeholders a user may put in a dialog or alert message. Unknown
    /// placeholders are left alone rather than blanked, so a typo is visible instead of silent.
    /// </summary>
    private static string Expand(string template, Alarm alarm, AlarmEvent evt) =>
        template
            .Replace("{alarm}",   alarm.Name,                                StringComparison.OrdinalIgnoreCase)
            .Replace("{summary}", evt.Summary,                               StringComparison.OrdinalIgnoreCase)
            .Replace("{count}",   evt.MatchCount.ToString(),                 StringComparison.OrdinalIgnoreCase)
            .Replace("{time}",    evt.FiredAt.ToLocalTime().ToString("HH:mm"), StringComparison.OrdinalIgnoreCase)
            .Replace("{date}",    evt.FiredAt.ToLocalTime().ToString(CommonText.DateFull), StringComparison.OrdinalIgnoreCase);

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object
        && e.TryGetProperty(name, out var p)
        && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;

    private static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object
        && e.TryGetProperty(name, out var p)
        && p.ValueKind == JsonValueKind.Number
        && p.TryGetInt32(out var v)
            ? v
            : null;

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object
        && e.TryGetProperty(name, out var p)
        && p.ValueKind == JsonValueKind.True;
}
