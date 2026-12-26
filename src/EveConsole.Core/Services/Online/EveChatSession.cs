using System.Net.WebSockets;
using System.Text.Json;
using EveConsole.Models;

namespace EveConsole.Services.Online;

public enum EveChatLink
{
    /// <summary>Not there yet, or trying again.</summary>
    Connecting,
    Live,

    /// <summary>The server has no chat: it is older than chat is, or its admins have it off.</summary>
    None,

    /// <summary>The sign-in was refused, and trying again would change nothing.</summary>
    Refused,
}

/// <summary>
/// Chat on one server, as one signed-in character: what is there, what is unread, and hearing of what
/// happens as it does.
///
/// <para>⚠️ Everything is kept by the server and nothing here: a message deleted there, or older than
/// that server keeps, is gone here too. The live connection only tells of what the calls did, so one
/// that drops loses nothing: what happened since is asked for by number.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "Its token source goes with StopAsync, which waits for what uses it.")]
public sealed class EveChatSession
{
    private const int MostSeen      = 3000;
    private const int MostUnread    = 100;
    private const int LongestEvent  = 8 * 1024 * 1024;
    private static readonly TimeSpan Fresh      = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Ping       = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Silence    = TimeSpan.FromSeconds(95);
    private static readonly TimeSpan TypingFor  = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TypingEach = TimeSpan.FromSeconds(8);   // ⚠️ Each is a paid call for whoever runs the server.
    private static readonly TimeSpan NoChatWait = TimeSpan.FromHours(1);
    private static readonly TimeSpan OffWait    = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Longest    = TimeSpan.FromMinutes(5);
    private const int Renew = 4001;   // Connect again at once: what may be read has changed.
    private const int Ended = 4003;   // Do not come back with this key.

    private readonly EveChatService _service;
    private readonly Lock _gate = new();
    private readonly Dictionary<long, ChatMessage> _seen = [];
    private readonly Queue<long> _seenOrder = [];
    private readonly HashSet<long> _arrived = [];
    private readonly Dictionary<long, (long ReadId, int Unread)> _threads = [];
    private readonly HashSet<long> _online = [];
    private readonly Dictionary<(string Channel, long? Thread, long Who), (DateTime At, string Name)> _typing = [];
    private readonly Dictionary<(string, long?), DateTime> _toldTyping = [];
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stop = new();

    private Task _loop = Task.CompletedTask;
    private ChatState? _state;
    private long _since = -1;   // Messages numbered above this are news.
    private long? _caughtUp;    // ⚠️ Everything up to this has been asked for. Not by what is heard: that can come out of order, or not at all.
    private int _failures;
    private bool _refreshing;
    private int _reads;         // How often something here was read, and how many of those the server is still being told of.
    private int _telling;

    internal EveChatSession(EveChatService service, ServerConnection connection, OnlineAccount me)
    {
        _service   = service;
        Connection = connection;
        Me         = me;
        Id         = EveChatService.IdOf(connection.Server.Address);
    }

    public ServerConnection Connection { get; }
    public OnlineServer     Server => Connection.Server;
    public OnlineAccount    Me     { get; }

    /// <summary>The server as a number, which is what a conversation is named by elsewhere in the app.</summary>
    public int Id { get; }

    public EveChatLink Link { get; private set; } = EveChatLink.Connecting;

    /// <summary>What the server has, as last known. Null until it has said once.</summary>
    public ChatState? State { get { lock (_gate) return _state; } }

    /// <summary>Whether there is chat to show, or for an admin to turn on.</summary>
    public bool IsThere => State is { } s && (s.Settings.Enabled || s.Admin);

    public ChatChannel? ChannelOf(string id) => State?.Channels.FirstOrDefault(c => c.Id == id);
    public ChatDirect?  DirectOf(string id)  => State?.Directs.FirstOrDefault(d => d.Id == id);
    public ChatDirect?  DirectWith(long character) => State?.Directs.FirstOrDefault(d => d.With.Id == character);

    /// <summary>Whether somebody is connected, or null where the server does not say.</summary>
    public bool? IsOnline(long character) { lock (_gate) return _state?.Online is null ? null : _online.Contains(character); }

    /// <summary>Who is connected, or none where the server does not say.</summary>
    public IReadOnlyList<long> Online { get { lock (_gate) return _state?.Online is null ? [] : [.. _online]; } }

    /// <summary>How many of the threads this character is in have something unread.</summary>
    public int UnreadThreads { get { lock (_gate) return _threads.Values.Count(t => t.Unread > 0); } }

    public int UnreadIn(long thread) { lock (_gate) return _threads.TryGetValue(thread, out var t) ? t.Unread : 0; }

    /// <summary>A message as last seen, or null when it was never shown here.</summary>
    public ChatMessage? Seen(long id) { lock (_gate) return _seen.GetValueOrDefault(id); }

    // ── The live connection ──────────────────────────────────────────────────

    internal void Start() => _loop = Task.Run(() => RunAsync(_stop.Token));

    internal async Task StopAsync()
    {
        await _stop.CancelAsync();
        await _loop;
        _stop.Dispose();
    }

    /// <summary>Tries again now rather than when it was going to.</summary>
    internal void Wake()
    {
        _failures = 0;
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* Already woken, and not yet looked. */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TimeSpan wait;
                try { wait = await OnceAsync(ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // ⚠️ Not in the error log: with no network this happens every time, and the list shows it.
                    System.Diagnostics.Debug.WriteLine($"EVEChat on {Server.Host}: {ex.Message}");
                    wait = Backoff();
                }
                if (Link == EveChatLink.Live) Say(EveChatLink.Connecting);
                await _wake.WaitAsync(wait, ct);
            }
        }
        catch (OperationCanceledException) { /* Closing. */ }
        catch (Exception ex) { _service.Errors.Log(nameof(EveChatSession), "chat", ex); }
    }

    /// <summary>Longer each time, up to five minutes. ⚠️ Not the same for everybody: a server that comes back is not met by all at once.</summary>
    private TimeSpan Backoff()
    {
        var most = Math.Min(Longest.TotalSeconds, EveChatService.FirstRetry.TotalSeconds * Math.Pow(2, Math.Min(_failures++, 10)));
        return TimeSpan.FromSeconds(most * (0.7 + Random.Shared.NextDouble() * 0.6));
    }

    private void Say(EveChatLink link)
    {
        if (Link == link) return;
        Link = link;
        _service.RaiseChanged(this);
    }

    /// <summary>One connection from beginning to end. Answers how long to wait before the next.</summary>
    private async Task<TimeSpan> OnceAsync(CancellationToken ct)
    {
        var read = await ReadStateAsync(ct);
        if (read.Value is not { } state)
        {
            switch (read.Code)
            {
                case "not_found": Say(EveChatLink.None); return NoChatWait;
                case OnlineServices.NotSignedIn or "banned" or "not_member": Say(EveChatLink.Refused); return NoChatWait;
                default: Say(EveChatLink.Connecting); return Backoff();
            }
        }
        if (!state.Settings.Enabled) { Say(EveChatLink.None); return OffWait; }

        using var socket = await Connection.Online.ConnectAsync("v1/chat/socket", ct);
        if (socket is null) return NoChatWait;

        // ⚠️ After connecting: what is said between the two is then in one or the other, or in both.
        if (!await CatchUpAsync(state.Seq, ct)) return Backoff();
        await LoadThreadsAsync(ct);

        var began = AppClock.UtcNow;
        Say(EveChatLink.Live);
        var closed = await ListenAsync(socket, ct);
        if (AppClock.UtcNow - began > Longest) _failures = 0;

        switch (closed)
        {
            case Ended: Say(EveChatLink.Refused); return NoChatWait;
            case Renew when AppClock.UtcNow - began > EveChatService.FirstRetry: return TimeSpan.FromSeconds(Random.Shared.NextDouble() * 3);
            default: return Backoff();
        }
    }

    /// <summary>Takes in whatever happened to messages since the last time this was asked.</summary>
    private async Task<bool> CatchUpAsync(long first, CancellationToken ct)
    {
        long since;
        lock (_gate) since = _caughtUp ?? first;
        var changes = await CallAsync<ChatChanges>(HttpMethod.Get, $"v1/chat/changes?since={since}", quiet: true, ct: ct);
        if (changes.Value is not { } missed) return false;
        if (missed.TooMany) _service.RaiseReread(this);
        else Apply(missed.Messages);
        lock (_gate) _caughtUp = Math.Max(_caughtUp ?? 0, missed.Seq);
        return true;
    }

    /// <summary>The same, a moment from now: everybody connected was told to at once.</summary>
    private void CatchUpSoon() => _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(Random.Shared.NextDouble() * 3), _stop.Token);
            await CatchUpAsync(0, _stop.Token);
            await ReadStateAsync(_stop.Token);   // What was unread may be gone.
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { /* Closing. */ }
    });

    /// <summary>Hears everything until the connection ends. Answers the code it was closed with, or 0.</summary>
    private async Task<int> ListenAsync(WebSocket socket, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pinging = PingAsync(socket, idle.Token);
        try
        {
            var buffer = new byte[16 * 1024];
            using var whole = new MemoryStream();
            while (true)
            {
                idle.CancelAfter(Silence);
                var got = await socket.ReceiveAsync(buffer.AsMemory(), idle.Token);
                if (got.MessageType == WebSocketMessageType.Close) return (int?)socket.CloseStatus ?? 0;
                await whole.WriteAsync(buffer.AsMemory(0, got.Count), idle.Token);
                if (whole.Length > LongestEvent) return 0;
                if (!got.EndOfMessage) continue;
                Hear(whole.GetBuffer().AsSpan(0, (int)whole.Length));
                whole.SetLength(0);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return 0; }   // Nothing in a minute and a half: gone, whatever the socket says.
        catch (WebSocketException) { return (int?)socket.CloseStatus ?? 0; }
        finally
        {
            await idle.CancelAsync();
            await pinging;
        }
    }

    private static async Task PingAsync(WebSocket socket, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(Ping);
            while (await timer.WaitForNextTickAsync(ct))
                await socket.SendAsync("ping"u8.ToArray(), WebSocketMessageType.Text, true, ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException) { /* It has ended: whoever listens finds out. */ }
    }

    private void Hear(ReadOnlySpan<byte> said)
    {
        if (said.SequenceEqual("pong"u8)) return;
        ChatEvent? what;
        try { what = JsonSerializer.Deserialize<ChatEvent>(said, JsonSerializerOptions.Web); }
        catch (JsonException) { return; }   // From a server newer than this app.
        switch (what?.Type)
        {
            case ChatEvent.Said when what.Messages is not null: Apply(what.Messages); break;
            case ChatEvent.Read when what.ChannelId is not null: ReadElsewhere(what.ChannelId, what.ThreadId, what.ReadId); break;
            case ChatEvent.Typing when what is { ChannelId: not null, Character: not null }: IsTyping(what.ChannelId, what.ThreadId, what.Character); break;
            case ChatEvent.Changed: CatchUpSoon(); break;
            case ChatEvent.Waiting:
                lock (_gate) _state = _state is null ? null : _state with { Reports = what.Reports };
                _service.RaiseChanged(this);
                break;
            case ChatEvent.Presence:
                lock (_gate) { if (what.Online) _online.Add(what.CharacterId); else _online.Remove(what.CharacterId); }
                _service.RaiseChanged(this);
                break;
        }
    }

    // ── What is there, and what is unread ────────────────────────────────────

    private async Task<OnlineAnswer<ChatState>> ReadStateAsync(CancellationToken ct)
    {
        var asked = Asked();
        var read = await CallAsync<ChatState>(HttpMethod.Get, "v1/chat", quiet: true, ct: ct);
        if (read.Value is not { } state) return read;
        lock (_gate)
        {
            _state = _state is { } was && MayBeBehind(asked) ? KeepingRead(state, was) : state;
            if (_since < 0) _since = state.Seq;
            _online.Clear();
            _online.UnionWith(state.Online ?? []);
        }
        _service.RaiseChanged(this);
        _service.RaiseUnread();
        return read;
    }

    /// <summary>What had been read when the server was asked something. Null when it was still being told of some of it.</summary>
    private int? Asked() { lock (_gate) return _telling > 0 ? null : _reads; }

    /// <summary>⚠️ Whether an answer may be from before something was read here. It would then show that as unread again, and nothing would put it right.</summary>
    private bool MayBeBehind(int? asked) => asked != _reads;

    /// <summary>The state as the server gave it, but for what has been read here since it wrote it.</summary>
    private static ChatState KeepingRead(ChatState state, ChatState was)
    {
        var channels = was.Channels.ToDictionary(c => c.Id);
        var directs  = was.Directs.ToDictionary(d => d.Id);
        return state with
        {
            Channels = [.. state.Channels.Select(c => channels.GetValueOrDefault(c.Id) is { } w && w.ReadId > c.ReadId
                ? c with { ReadId = w.ReadId, LastId = Math.Max(w.LastId, c.LastId), Unread = w.Unread, Mentions = w.Mentions } : c)],
            Directs = [.. state.Directs.Select(d => directs.GetValueOrDefault(d.Id) is { } w && w.ReadId > d.ReadId
                ? d with { ReadId = w.ReadId, LastId = Math.Max(w.LastId, d.LastId), Unread = w.Unread, Mentions = w.Mentions } : d)],
        };
    }

    /// <summary>Tells the server that something here has been read. ⚠️ Counted in <see cref="_telling"/> by whoever calls, in the same breath as it is read here.</summary>
    private async Task TellReadAsync(string path, long upTo, CancellationToken ct)
    {
        try { await CallAsync<ChatRead>(HttpMethod.Put, path, new ChatReadSet(upTo), quiet: true, ct); }
        finally { lock (_gate) _telling--; }
    }

    /// <summary>Reads again what there is, soon, and once however often it is asked for.</summary>
    private void RefreshSoon()
    {
        lock (_gate) { if (_refreshing) return; _refreshing = true; }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(EveChatService.RefreshAfter, _stop.Token);
                lock (_gate) _refreshing = false;
                await ReadStateAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { /* Closing. */ }
        });
    }

    /// <summary>Reads again what there is, now.</summary>
    public Task RefreshAsync(CancellationToken ct = default) => ReadStateAsync(ct);

    private void Remember(ChatMessage m)
    {
        if (_seen.TryAdd(m.Id, m)) _seenOrder.Enqueue(m.Id);
        else if (_seen[m.Id].Changed <= m.Changed) _seen[m.Id] = m;
        while (_seenOrder.Count > MostSeen) _seen.Remove(_seenOrder.Dequeue());
    }

    /// <summary>Takes in messages as they are now: said, changed or taken down.</summary>
    private void Apply(IReadOnlyList<ChatMessage> messages)
    {
        var news  = new List<(ChatMessage Message, bool Alert)>();
        var other = new List<ChatMessage>();
        var unknown = false;
        lock (_gate)
        {
            foreach (var m in messages)
            {
                var known = _seen.GetValueOrDefault(m.Id);
                if (known is not null && known.Changed >= m.Changed && (_arrived.Contains(m.Id) || m.Id <= _since)) continue;
                Remember(m);
                if (m.Id <= _since || !_arrived.Add(m.Id)) { other.Add(m); continue; }
                if (_arrived.Count > MostSeen) { _since = _arrived.Order().ElementAt(MostSeen / 2); _arrived.RemoveWhere(id => id <= _since); }

                Follow(m, messages);          // ⚠️ First: the answer that begins a thread under one's own message is news too.
                var alert = CallsFor(m);
                unknown |= !Count(m);
                news.Add((m, alert));
            }
        }
        if (unknown) RefreshSoon();
        foreach (var (m, alert) in news)
        {
            StopTyping(m.ChannelId, m.ThreadId, m.Author);
            _service.RaiseArrived(this, m, alert);
        }
        foreach (var m in other) _service.RaiseUpdated(this, m);
        if (news.Count > 0) _service.RaiseUnread();
    }

    /// <summary>Counts a new message in its channel. False when the channel is not known here yet.</summary>
    private bool Count(ChatMessage m)
    {
        if (_state is not { } s) return true;
        var own    = m.Author.Id == Me.CharacterId;
        var before = m.Id <= s.Seq;   // What the server said of the channel has it in already.
        var counts = !own && !before && m.RemovedBy is null;
        if (s.Channels.FirstOrDefault(c => c.Id == m.ChannelId) is { } ch)
        {
            if (m.Shown)
                _state = s with { Channels = [.. s.Channels.Select(c => c != ch ? c : c with
                {
                    LastId = Math.Max(c.LastId, m.Id), LastAt = m.CreatedAt,
                    Unread = counts ? Math.Min(MostUnread, c.Unread + 1) : c.Unread, Mentions = counts && Names(m) ? Math.Min(MostUnread, c.Mentions + 1) : c.Mentions,
                })] };
            return true;
        }
        if (s.Directs.FirstOrDefault(d => d.Id == m.ChannelId) is not { } direct) return false;
        if (m.Shown)
            _state = s with { Directs = [.. s.Directs.Select(d => d != direct ? d : d with
            {
                LastId = Math.Max(d.LastId, m.Id), LastAt = m.CreatedAt, LastBody = ChatWords.Shown(m), Unread = counts ? Math.Min(MostUnread, d.Unread + 1) : d.Unread,
            })] };
        return true;
    }

    private bool Names(ChatMessage m) => m.Everyone || m.Mentions.Any(x => x.Id == Me.CharacterId);

    /// <summary>Whether a new message is worth calling for attention over.</summary>
    private bool CallsFor(ChatMessage m)
    {
        if (m.Author.Id == Me.CharacterId || m.RemovedBy is not null || AppClock.UtcNow - m.CreatedAt > Fresh) return false;
        if (_state?.Channels.All(c => c.Id != m.ChannelId) == true) return true;   // Between two people.
        return _service.AlertModeOf(this, m.ChannelId) switch
        {
            JabberRoomAlert.None => false,
            JabberRoomAlert.All  => m.Shown || Names(m) || m.ThreadId is { } t && _threads.ContainsKey(t),
            _                    => Names(m) || m.ThreadId is { } t && _threads.ContainsKey(t),
        };
    }

    /// <summary>The threads this character is in, kept as the server keeps them: whoever began one, answers in it or is named in it is told of what comes after.</summary>
    private void Follow(ChatMessage m, IReadOnlyList<ChatMessage> with)
    {
        if (m.ThreadId is not { } thread || m.RemovedBy is not null) return;
        if (m.Author.Id == Me.CharacterId) { _threads[thread] = (m.Id, 0); _reads++; return; }
        var root = with.FirstOrDefault(x => x.Id == thread) ?? _seen.GetValueOrDefault(thread);
        if (!_threads.TryGetValue(thread, out var now))
        {
            if (root?.Author.Id != Me.CharacterId && m.Mentions.All(x => x.Id != Me.CharacterId)) return;
            now = (m.Id - 1, 0);
        }
        if (m.Id > now.ReadId) _threads[thread] = (now.ReadId, Math.Min(MostUnread, now.Unread + 1));
    }

    private async Task LoadThreadsAsync(CancellationToken ct) => await ThreadsAsync(ct);

    private void ReadElsewhere(string channelId, long? thread, long readId)
    {
        var part = false;
        lock (_gate)
        {
            if (thread is { } t) { if (_threads.TryGetValue(t, out var now)) { _threads[t] = (Math.Max(now.ReadId, readId), 0); _reads++; } }
            else part = !SetRead(channelId, readId);
        }
        if (part) RefreshSoon();
        _service.RaiseChanged(this);
        _service.RaiseUnread();
    }

    /// <summary>False when some of the channel is still unread, which only the server can count.</summary>
    private bool SetRead(string channelId, long readId)
    {
        if (_state is not { } s) return true;
        _reads++;
        if (s.Channels.FirstOrDefault(c => c.Id == channelId) is { } ch)
        {
            if (readId < ch.LastId) return ch.Unread == 0;
            _state = s with { Channels = [.. s.Channels.Select(c => c == ch ? c with { ReadId = readId, Unread = 0, Mentions = 0 } : c)] };
        }
        else if (s.Directs.FirstOrDefault(d => d.Id == channelId) is { } direct)
        {
            if (readId < direct.LastId) return direct.Unread == 0;
            _state = s with { Directs = [.. s.Directs.Select(d => d == direct ? d with { ReadId = readId, Unread = 0, Mentions = 0 } : d)] };
        }
        return true;
    }

    // ── Who is writing ───────────────────────────────────────────────────────

    private void IsTyping(string channelId, long? thread, OnlineCharacter who)
    {
        if (who.Id == Me.CharacterId) return;
        var key = (channelId, thread, who.Id);
        var at  = AppClock.UtcNow.UtcDateTime;
        lock (_gate) _typing[key] = (at, who.Name);
        _service.RaiseTyping(this, channelId, thread, who, true);
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TypingFor, _stop.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { return; }
            lock (_gate) { if (_typing.GetValueOrDefault(key).At != at) return; }
            StopTyping(channelId, thread, who);
        });
    }

    private void StopTyping(string channelId, long? thread, OnlineCharacter who)
    {
        lock (_gate) { if (!_typing.Remove((channelId, thread, who.Id))) return; }
        _service.RaiseTyping(this, channelId, thread, who, false);
    }

    /// <summary>Who is writing something new in a channel, or in one of its threads. Whoever changes a message is not.</summary>
    public IReadOnlyList<string> TypingIn(string channelId, long? thread)
    {
        lock (_gate) return [.. _typing.Where(t => t.Key.Channel == channelId && t.Key.Thread == thread).Select(t => t.Value.Name)];
    }

    /// <summary>Says this character is writing, now and then for as long as they are.</summary>
    public async Task TypingAsync(string channelId, long? thread, CancellationToken ct = default)
    {
        var now = AppClock.UtcNow.UtcDateTime;
        lock (_gate)
        {
            if (Link != EveChatLink.Live || now - _toldTyping.GetValueOrDefault((channelId, thread)) < TypingEach) return;
            _toldTyping[(channelId, thread)] = now;
        }
        await CallAsync<ChatTold>(HttpMethod.Post, $"v1/chat/channels/{channelId}/typing", new ChatTyping(thread), quiet: true, ct);
    }

    // ── Reading and writing ──────────────────────────────────────────────────

    private Task<OnlineAnswer<T>> CallAsync<T>(HttpMethod method, string path, object? send = null, bool quiet = false, CancellationToken ct = default) where T : class =>
        Connection.Online.CallAsync<T>(method, path, send, quiet, ct);

    /// <summary>A stretch of a channel, or of one thread, ending before a message or at the newest.</summary>
    public async Task<OnlineAnswer<ChatPage>> PageAsync(string channelId, long? thread, long? before, int limit, CancellationToken ct = default)
    {
        var path = $"v1/chat/channels/{channelId}/messages?limit={Math.Clamp(limit, 1, 100)}" + (thread is null ? "" : $"&thread={thread}") + (before is null ? "" : $"&before={before}");
        var page = await CallAsync<ChatPage>(HttpMethod.Get, path, ct: ct);
        if (page.Value is not { } p) return page;
        lock (_gate)
        {
            if (p.Root is not null) Remember(p.Root);
            foreach (var m in p.Messages) Remember(m);
        }
        return page;
    }

    /// <summary>Sends a message. One whose answer was lost is sent once more, and is kept once.</summary>
    public async Task<OnlineAnswer<ChatMessage>> SendAsync(string channelId, string body, IReadOnlyList<string> images, long? thread = null, bool alsoInChannel = false, CancellationToken ct = default)
    {
        var send   = new NewChatMessage(Guid.NewGuid().ToString("N"), body, images, thread, alsoInChannel);
        var path   = $"v1/chat/channels/{channelId}/messages";
        var answer = await CallAsync<ChatMessage>(HttpMethod.Post, path, send, ct: ct);
        if (answer is { Ok: false, Code: null }) answer = await CallAsync<ChatMessage>(HttpMethod.Post, path, send, ct: ct);
        return Took(answer);
    }

    private OnlineAnswer<ChatMessage> Took(OnlineAnswer<ChatMessage> answer)
    {
        if (answer.Value is { } m) Apply([m]);
        return answer;
    }

    public async Task<OnlineAnswer<ChatMessage>> EditAsync(long id, string body, CancellationToken ct = default) =>
        Took(await CallAsync<ChatMessage>(HttpMethod.Put, $"v1/chat/messages/{id}", new ChatEdit(body), ct: ct));

    /// <summary>Takes down one's own message, or a moderator somebody else's.</summary>
    public Task<OnlineAnswer<RemovedAnswer>> RemoveAsync(long id, CancellationToken ct = default) =>
        CallAsync<RemovedAnswer>(HttpMethod.Delete, $"v1/chat/messages/{id}", ct: ct);

    public async Task<OnlineAnswer<ChatMessage>> ReactAsync(long id, string emoji, bool on, CancellationToken ct = default) =>
        Took(await CallAsync<ChatMessage>(HttpMethod.Put, $"v1/chat/messages/{id}/reactions", new ReactionSet(emoji, on), ct: ct));

    /// <summary>Everything in a channel or a conversation has been read.</summary>
    public async Task MarkReadAsync(string channelId, CancellationToken ct = default)
    {
        long last;
        lock (_gate)
        {
            var ch     = _state?.Channels.FirstOrDefault(c => c.Id == channelId);
            var direct = ch is null ? _state?.Directs.FirstOrDefault(d => d.Id == channelId) : null;
            last = ch?.LastId ?? direct?.LastId ?? 0;
            if (last == 0 || (ch?.Unread ?? direct?.Unread ?? 0) == 0 && (ch?.ReadId ?? direct?.ReadId ?? 0) >= last) return;
            SetRead(channelId, last);
            _telling++;
        }
        _service.RaiseChanged(this);
        _service.RaiseUnread();
        await TellReadAsync($"v1/chat/channels/{channelId}/read", last, ct);
    }

    /// <summary>A thread has been read up to a message.</summary>
    public async Task MarkThreadReadAsync(long thread, long upTo, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_threads.TryGetValue(thread, out var now) || now.ReadId >= upTo && now.Unread == 0) return;
            _threads[thread] = (Math.Max(now.ReadId, upTo), 0);
            _reads++;
            _telling++;
        }
        _service.RaiseChanged(this);
        _service.RaiseUnread();
        await TellReadAsync($"v1/chat/messages/{thread}/read", upTo, ct);
    }

    /// <summary>The threads this character is in, the one last answered first.</summary>
    public async Task<OnlineAnswer<ChatThreads>> ThreadsAsync(CancellationToken ct = default)
    {
        var asked  = Asked();
        var answer = await CallAsync<ChatThreads>(HttpMethod.Get, "v1/chat/threads", quiet: true, ct: ct);
        if (answer.Value is not { } found) return answer;
        lock (_gate)
        {
            var was = MayBeBehind(asked) ? new Dictionary<long, (long ReadId, int Unread)>(_threads) : [];
            _threads.Clear();
            foreach (var t in found.Threads)
            {
                _threads[t.Root.Id] = was.TryGetValue(t.Root.Id, out var w) && w.ReadId > t.ReadId ? w : (t.ReadId, t.Unread);
                Remember(t.Root);
            }
        }
        _service.RaiseChanged(this);
        _service.RaiseUnread();
        return answer;
    }

    // ── People ───────────────────────────────────────────────────────────────

    /// <summary>People whose name has these letters in it. On a server open to everyone, only those seen in a channel, or the one with exactly that name.</summary>
    public async Task<IReadOnlyList<OnlineCharacter>> PeopleAsync(string words, CancellationToken ct = default) =>
        (await CallAsync<ChatPeople>(HttpMethod.Get, "v1/chat/people?q=" + Uri.EscapeDataString(words.Trim()), quiet: true, ct: ct)).Value?.People ?? [];

    /// <summary>The conversation with somebody, begun if there was none.</summary>
    public async Task<OnlineAnswer<ChatDirect>> OpenDirectAsync(long character, CancellationToken ct = default)
    {
        if (DirectWith(character) is { } there) return new(there);
        var answer = await CallAsync<ChatDirect>(HttpMethod.Post, "v1/chat/directs", new ChatWith(character), ct: ct);
        if (answer.Value is { } made)
            lock (_gate)
                if (_state is { } s && s.Directs.All(d => d.Id != made.Id)) _state = s with { Directs = [.. s.Directs, made] };
        return answer;
    }

    public Task<OnlineAnswer<ChatBlocks>> BlocksAsync(CancellationToken ct = default) => CallAsync<ChatBlocks>(HttpMethod.Get, "v1/chat/blocks", ct: ct);

    /// <summary>Takes no more direct messages from somebody, or takes them again.</summary>
    public async Task<OnlineAnswer<ChatBlocked>> BlockAsync(long character, bool on, CancellationToken ct = default)
    {
        var answer = await CallAsync<ChatBlocked>(HttpMethod.Put, $"v1/chat/blocks/{character}", new ChatBlock(on), ct: ct);
        if (!answer.Ok) return answer;
        lock (_gate)
            if (_state is { } s) _state = s with { Directs = [.. s.Directs.Select(d => d.With.Id == character ? d with { Blocked = on } : d)] };
        _service.RaiseChanged(this);
        return answer;
    }

    public Task<OnlineAnswer<ReportedAnswer>> ReportAsync(long id, ReportRequest report, CancellationToken ct = default) =>
        CallAsync<ReportedAnswer>(HttpMethod.Post, $"v1/chat/messages/{id}/report", report, ct: ct);

    // ── Pictures ─────────────────────────────────────────────────────────────

    public Task<OnlineAnswer<ChatImage>> UploadAsync(byte[] picture, string type, CancellationToken ct = default) =>
        Connection.Online.UploadAsync<ChatImage>("v1/chat/images", picture, type, ct);

    /// <summary>A picture in a message, or null when it cannot be had.</summary>
    /// <param name="reported">The reported message it is asked for with, by an admin who may not be in the conversation.</param>
    public Task<byte[]?> PictureAsync(ChatImage picture, long? reported = null, CancellationToken ct = default) =>
        Connection.Online.DownloadAsync(reported is null ? $"v1/chat/images/{picture.Id}" : $"v1/chat/reports/{reported}/images/{picture.Id}", ChatPictures.MostBytes, ct);

    // ── Moderating, and running it ───────────────────────────────────────────

    public Task<OnlineAnswer<ChatMutes>> MutesAsync(CancellationToken ct = default) => CallAsync<ChatMutes>(HttpMethod.Get, "v1/chat/mutes", ct: ct);
    public Task<OnlineAnswer<ChatMutes>> MuteAsync(ChatMute mute, CancellationToken ct = default) => CallAsync<ChatMutes>(HttpMethod.Put, "v1/chat/mutes", mute, ct: ct);

    public Task<OnlineAnswer<ChatSettings>> SaveSettingsAsync(ChatSettingsEdit settings, CancellationToken ct = default) =>
        ThenReadAsync(CallAsync<ChatSettings>(HttpMethod.Put, "v1/chat/settings", settings, ct: ct), ct);

    /// <summary>Makes a channel, or changes one.</summary>
    public Task<OnlineAnswer<ChatChannel>> SaveChannelAsync(string? id, ChatChannelEdit channel, CancellationToken ct = default) => ThenReadAsync(id is null
        ? CallAsync<ChatChannel>(HttpMethod.Post, "v1/chat/channels", channel, ct: ct)
        : CallAsync<ChatChannel>(HttpMethod.Put, $"v1/chat/channels/{id}", channel, ct: ct), ct);

    public Task<OnlineAnswer<RemovedAnswer>> DeleteChannelAsync(string id, CancellationToken ct = default) =>
        ThenReadAsync(CallAsync<RemovedAnswer>(HttpMethod.Delete, $"v1/chat/channels/{id}", ct: ct), ct);

    private async Task<OnlineAnswer<T>> ThenReadAsync<T>(Task<OnlineAnswer<T>> change, CancellationToken ct) where T : class
    {
        var answer = await change;
        if (!answer.Ok) return answer;
        await ReadStateAsync(ct);
        if (Link == EveChatLink.None) Wake();   // Just turned on, perhaps.
        return answer;
    }

    public Task<OnlineAnswer<ChatReports>> ReportsAsync(CancellationToken ct = default) => CallAsync<ChatReports>(HttpMethod.Get, "v1/chat/reports", ct: ct);
    public async Task<OnlineAnswer<ChatDecided>> DecideAsync(long id, bool takeDown, CancellationToken ct = default)
    {
        var answer = await CallAsync<ChatDecided>(HttpMethod.Post, $"v1/chat/reports/{id}", new ChatDecision(takeDown), ct: ct);
        if (Link != EveChatLink.Live) RefreshSoon();   // Otherwise the server says how many are left.
        return answer;
    }
}
