using System.Globalization;
using System.Text.Json;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Irc;
using EveConsole.Services.Jabber;
using EveConsole.Services.Messages;
using EveConsole.Services.Online;

namespace EveConsole.Companion;

/// <summary>
/// What a phone is to tell its owner about: the alarms with a Phone action, every other alarm for a phone that wants them all, messages to them or naming them,
/// and what comes up on the Overview.
///
/// <para>The alarms and messages are heard, not looked up: every EVE Console on the database hears of both the moment they happen. ⚠️ And kept only in memory, for a
/// phone out of reach for a while. What has to last longer is on the phone's screens, which read the database.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: nothing of it outlives the process.")]
public sealed class CompanionNews
{
    private const int MostKept = 200, MostText = 400;
    internal static readonly TimeSpan KeptFor = TimeSpan.FromHours(12);

    /// <summary>A message read on the PC within this is no news to anybody.</summary>
    internal TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(4);

    private readonly JabberService         _jabber;
    private readonly IrcService            _irc;
    private readonly EveChatService        _eve;
    private readonly DirectMessagesService _direct;
    private readonly AlarmActionRunner     _alarms;
    private readonly CompanionAlerts       _alerts;
    private readonly AppErrorLogger        _errors;

    private readonly Lock _gate = new();
    private readonly List<(long Place, NewsItem Item, bool OnlyForAll)> _kept = [];
    private readonly List<(long Place, string Id, string Kind, DateTimeOffset At)> _over = [];
    private readonly Dictionary<string, AlarmAck> _acks = new(StringComparer.Ordinal);
    private TaskCompletionSource _more = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _last;

    public CompanionNews(ClientSignals signals, JabberService jabber, IrcService irc, EveChatService eve, DirectMessagesService direct, AlarmActionRunner alarms, CompanionAlerts alerts, AppErrorLogger errors)
    {
        (_jabber, _irc, _eve, _direct, _alarms, _alerts, _errors) = (jabber, irc, eve, direct, alarms, alerts, errors);
        signals.Received    += Signalled;
        direct.Arrived      += (key, line, alert) => { if (alert && !line.IsOutgoing) Heard(key, line.Said is { } said ? ChatWords.Shown(said.Message) : line.Body, line.Sender, null); };
        jabber.AlertArrived += m => { if (m.IsRoom)    Heard(new(ChatScreen.JabberRoom, m.AccountId, m.Conversation), m.Body, m.Sender, m.Conversation.Split('@')[0]); };
        irc.AlertArrived    += m => { if (m.IsChannel) Heard(new(ChatScreen.IrcRoom, m.ServerId, m.Conversation), m.Body, m.Sender, m.Conversation); };
        eve.Arrived         += (session, m, alert) =>
        {
            // One to one is a direct message, and came by above.
            if (!alert || session.ChannelOf(m.ChannelId) is not { } channel) return;
            var thread = m.ThreadId is { } root ? string.Create(CultureInfo.InvariantCulture, $"{m.ChannelId}/{root}") : null;
            Heard(new(thread is null ? ChatScreen.EveRoom : ChatScreen.EveThread, session.Id, thread ?? m.ChannelId), ChatWords.Shown(m), m.Author.Name, "#" + channel.Name);
        };
    }

    internal NewsItem? Newest { get { lock (_gate) return _kept.Count > 0 ? _kept[^1].Item : null; } }

    // ── What happens ─────────────────────────────────────────────────────────

    private void Signalled(string payload)
    {
        AlarmSignal? s;
        try { s = JsonSerializer.Deserialize<AlarmSignal>(payload); }
        catch (JsonException) { return; }   // NOSONAR - some other signal; the alarms' own reader says so where it is one of theirs
        if (s is { Kind: AlarmSignal.OverKind }) { SeenTo(s); return; }
        if (s is not { Kind: AlarmSignal.SignalKind or AlarmSignal.PhonesKind } || (s.PhoneTitle ?? s.AnyTitle) is not { } title) return;
        var isAsked = s.PhoneTitle is not null;

        // The stages of one situation follow each other in one place; an ordinary alarm's firings stand side by side.
        var ack = s.Ack;
        var id  = ack is not null ? IdOf(ack.AlarmId, ack.ScopeKey) : s.EventId > 0 ? IdOf(s.EventId) : $"alarm:{Guid.NewGuid():N}";
        Add(new(id, NewsKinds.Alarm, title, Short((isAsked ? s.PhoneBody : s.AnyBody) ?? ""), AppClock.UtcNow, "alarms?history", ack is null ? null : AlarmsText.ButtonAcknowledge), ack, onlyForAll: !isAsked);
    }

    // ⚠️ The same from every process: a phone may hear of an alarm from one PC, and from another that it is seen to.
    private static string IdOf(long alarmId, string scopeKey) => string.Create(CultureInfo.InvariantCulture, $"alarm:{alarmId}:{scopeKey}");
    private static string IdOf(long eventId) => string.Create(CultureInfo.InvariantCulture, $"alarm-event:{eventId}");

    /// <summary>Phones that were told take it back, and those that were not never are.</summary>
    private void SeenTo(AlarmSignal s)
    {
        TaskCompletionSource waiting;
        lock (_gate)
        {
            var now = AppClock.UtcNow;
            // ⚠️ An alert that is put away names its firing, which is no news of a staged alarm: that goes on until it is acknowledged,
            // and one firing may be about two pilots.
            var id = s.ScopeKey is { Length: > 0 } scope ? IdOf(s.AlarmId, scope) : IdOf(s.EventId);
            // Late, and about the time before: it has begun anew since.
            if (_acks.TryGetValue(id, out var ack) && ack.Episode != (s.Episode ?? "")) return;

            _acks.Remove(id);
            Over(id, NewsKinds.Alarm, now);
            waiting = Told();
        }
        waiting.TrySetResult();
    }

    /// <param name="at">When it was over, for one that another PC found first: that is its place then.</param>
    /// <remarks>⚠️ Inside the lock.</remarks>
    private void Over(string id, string kind, DateTimeOffset now, DateTimeOffset? at = null)
    {
        _kept.RemoveAll(k => k.Item.Id == id);
        _over.RemoveAll(o => o.Id == id || now - o.At > KeptFor);
        if (_over.Count >= MostKept) _over.RemoveAt(0);
        if (at is { } then) _over.Insert(WhereIn(_over.Select(o => o.Place), then), (then.ToUnixTimeMilliseconds(), id, kind, then));
        else _over.Add((NextPlace(now), id, kind, now));
    }

    /// <summary>⚠️ Among the others by its place, and not after them: a phone would be told of it again.</summary>
    private static int WhereIn(IEnumerable<long> places, DateTimeOffset at) => places.TakeWhile(p => p <= at.ToUnixTimeMilliseconds()).Count();

    /// <summary>The time it came in, and never the same twice: a phone that another PC answers from now on is told what came after.</summary>
    private long NextPlace(DateTimeOffset at) => _last = Math.Max(_last + 1, at.ToUnixTimeMilliseconds());

    /// <summary>What the phones wait for, to be let go of outside the lock.</summary>
    private TaskCompletionSource Told()
    {
        var waiting = _more;
        _more = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return waiting;
    }

    /// <param name="room">Where it was said, or null when it was said to them alone.</param>
    private void Heard(DmKey key, string text, string who, string? room)
    {
        text = ChatWords.PlainLines(text);
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(Settle).ConfigureAwait(false);
                if (await IsReadAsync(key).ConfigureAwait(false)) return;
                Add(new(key.Id, NewsKinds.Message, room ?? who, Short(room is null ? text : $"{who}: {text}"), AppClock.UtcNow, "chat/" + key.Id), null);
            }
            catch (Exception ex) { _errors.Log(nameof(CompanionNews), "a message for the phones", ex); }
        });
    }

    private async Task<bool> IsReadAsync(DmKey key) => key.Source switch
    {
        ChatScreen.JabberRoom => !(await _jabber.UnreadAsync().ConfigureAwait(false)).Any(u => u.AccountId == key.ServerId && u.Conversation == key.Peer),
        ChatScreen.IrcRoom    => !(await _irc.UnreadAsync().ConfigureAwait(false)).Any(u => u.ServerId == key.ServerId && u.Conversation == key.Peer),
        ChatScreen.EveRoom    => _eve.SessionOf(key.ServerId)?.ChannelOf(key.Peer) is { Unread: 0, Mentions: 0 },
        ChatScreen.EveThread  => false,
        _                     => (await _direct.ConversationsAsync().ConfigureAwait(false)).FirstOrDefault(c => c.Key == key) is { Unread: 0 },
    };

    private static string Short(string text) => text.Length > MostText ? text[..MostText].TrimEnd() + "…" : text;

    /// <param name="onlyForAll">An alarm with no action for the phones: for those that want every alarm.</param>
    private void Add(NewsItem item, AlarmAck? ack, bool onlyForAll = false)
    {
        TaskCompletionSource waiting;
        lock (_gate)
        {
            _kept.RemoveAll(k => k.Item.Id == item.Id || item.At - k.Item.At > KeptFor);
            if (_kept.Count >= MostKept) _kept.RemoveAt(0);
            _kept.Add((NextPlace(item.At), item, onlyForAll));
            foreach (var gone in _acks.Keys.Where(id => _kept.TrueForAll(k => k.Item.Id != id)).ToList()) _acks.Remove(gone);
            if (ack is not null) _acks[item.Id] = ack;
            waiting = Told();
        }
        waiting.TrySetResult();
    }

    // ── What comes up on the Overview ────────────────────────────────────────

    /// <summary>Between two looks. The PC reads most of what they go by every few minutes, and some of it takes a while to work out.</summary>
    internal TimeSpan LookEvery { get; init; } = TimeSpan.FromMinutes(2);

    private DateTimeOffset _alertsWanted;
    private bool _isLooking;

    /// <summary>A phone wants them: they are looked at from now on, for as long as one keeps asking.</summary>
    private void WantAlerts()
    {
        lock (_gate)
        {
            _alertsWanted = AppClock.UtcNow;
            if (_isLooking) return;
            _isLooking = true;
        }
        Task.Run(LookAsync);
    }

    private async Task LookAsync()
    {
        while (true)
        {
            try { Found(await _alerts.LookAsync().ConfigureAwait(false)); }
            catch (Exception ex) { _errors.Log(nameof(CompanionNews), "the Overview's alerts for the phones", ex); }
            await Task.Delay(LookEvery).ConfigureAwait(false);
            lock (_gate)
                if (AppClock.UtcNow - _alertsWanted > CompanionApi.LongestWait + TimeSpan.FromMinutes(5)) { _isLooking = false; return; }
        }
    }

    private void Found((IReadOnlyList<CompanionAlerts.Found> There, IReadOnlyList<CompanionAlerts.Gone> Over) look)
    {
        TaskCompletionSource? waiting = null;
        lock (_gate)
        {
            var now = AppClock.UtcNow;
            foreach (var gone in look.Over)
            {
                if (_over.Exists(o => o.Id == gone.Id && o.At == gone.At)) continue;
                if (gone.IsNew) Over(gone.Id, NewsKinds.Alert, gone.At);
                else Over(gone.Id, NewsKinds.Alert, now, gone.At);
                waiting ??= Told();
            }
            foreach (var (item, isNew) in look.There)
            {
                var at = _kept.FindIndex(k => k.Item.Id == item.Id);
                // Told already. For a phone still to be told, as it is by now: how long is left, how many there are.
                if (at >= 0 && _kept[at].Item.At == item.At) { _kept[at] = _kept[at] with { Item = item }; continue; }
                if (now - item.At > KeptFor) continue;
                if (at >= 0) _kept.RemoveAt(at);
                if (_kept.Count >= MostKept) _kept.RemoveAt(0);
                if (isNew) _kept.Add((NextPlace(item.At), item, false));
                // Another PC found it, or this one before it was started anew.
                else _kept.Insert(WhereIn(_kept.Select(k => k.Place), item.At), (item.At.ToUnixTimeMilliseconds(), item, false));
                waiting ??= Told();
            }
        }
        waiting?.TrySetResult();
    }

    // ── For a phone ──────────────────────────────────────────────────────────

    /// <summary>What came since then of what it wants, or what comes within this time. Nothing of before for one that asks the first time.</summary>
    public async Task<NewsReply> SinceAsync(string? since, NotifyWishes about, TimeSpan wait, CancellationToken ct)
    {
        if (about.Alerts) WantAlerts();
        var now   = AppClock.UtcNow.ToUnixTimeMilliseconds();
        var knows = long.TryParse(since, NumberStyles.None, CultureInfo.InvariantCulture, out var asked) && asked < now + (long)TimeSpan.FromDays(1).TotalMilliseconds;
        var from  = knows ? asked : now;
        lock (_gate)
        {
            // ⚠️ From a PC whose clock is ahead of this one's: what comes in here goes after that, or this phone would never be told of it.
            _last = Math.Max(_last, from);
            // And one that knows no place comes after all there is, also where that is ahead of the clock since.
            if (!knows) from = _last;
        }
        // ⚠️ Answered at once then: a phone that knows no place yet has none to come back to when the line is cut.
        var until = AppClock.UtcNow + (since is null ? TimeSpan.Zero : wait);
        while (true)
        {
            Task more;
            lock (_gate)
            {
                more = _more.Task;
                var found = _kept.Where(k => k.Place > from && IsWanted(k.Item.Kind, k.OnlyForAll)).ToList();
                var over  = _over.Where(o => o.Place > from && IsWanted(o.Kind, false)).Select(o => o.Id).ToList();
                // ⚠️ Up to the last that was looked at, wanted or not. Never back.
                var next = Math.Max(from, Math.Max(_kept.Count > 0 ? _kept[^1].Place : 0, _over.Count > 0 ? _over[^1].Place : 0));
                if (found.Count > 0 || over.Count > 0 || AppClock.UtcNow >= until)
                    return new(next.ToString(CultureInfo.InvariantCulture), [.. found.Select(k => k.Item)], over.Count > 0 ? over : null);
            }
            var left = until - AppClock.UtcNow;
            if (left > TimeSpan.Zero) await Task.WhenAny(more, Task.Delay(left, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }

        bool IsWanted(string kind, bool onlyForAll) => kind switch
        {
            NewsKinds.Alarm => about.AllAlarms || about.Alarms && !onlyForAll,
            NewsKinds.Alert => about.Alerts,
            _               => about.Messages,
        };
    }

    /// <summary>The situation is seen to: quiet on every PC, as from the window there. False when it is over already.</summary>
    public async Task<bool> AnswerAsync(string id)
    {
        AlarmAck? ack;
        lock (_gate) if (!_acks.TryGetValue(id, out ack)) return false;
        // ⚠️ To the end, also when the phone has given up waiting; and forgotten only once it is written, so that it can be pressed again.
        if (!await _alarms.AcknowledgeAsync(ack, CancellationToken.None).ConfigureAwait(false)) throw new RefusedException(CompanionErrors.Failed);
        lock (_gate) if (_acks.GetValueOrDefault(id) == ack) _acks.Remove(id);
        return true;
    }
}
