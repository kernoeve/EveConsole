using System.Globalization;
using System.IO.Pipelines;
using System.Net.WebSockets;
using System.Text.Json;
using EveConsole.Services.Online;

namespace EveConsole.Tools.FakeEsi;

/// <summary>
/// The chat of the made-up online services: channels, threads, conversations between two, and the live
/// connection, which is a real one over a pipe. <see cref="Me"/> is who the app is; anybody else speaks
/// through <see cref="Say"/>.
/// </summary>
public sealed partial class FakeOnline
{
    private static readonly Dictionary<string, FakeOnline> Live = [];

    private readonly List<ChatChannel> _channels = [];
    private readonly List<ChatDirect>  _directs  = [];
    private readonly List<ChatMessage> _said     = [];
    private readonly List<ChatMuted>   _mutes    = [];
    private readonly List<ChatReported> _reported = [];
    private readonly HashSet<long>     _blocked  = [];
    private readonly Dictionary<string, long> _read = [];        // a channel, or a thread by its number → read up to
    private readonly Dictionary<string, ChatImage> _pictures = [];
    private readonly List<WebSocket> _open = [];
    private long _seq = 100;

    /// <summary>A server with chat. Without, it answers as one older than chat does.</summary>
    public bool HasChat { get; set; }
    public ChatSettings Chat { get; set; } = new(true, true, true, 365);

    /// <summary>Who the server says is connected besides <see cref="Me"/>.</summary>
    public List<OnlineCharacter> Others { get; } = [];

    /// <summary>What a picture put on the server comes back as.</summary>
    public byte[] Picture { get; set; } = [];
    public int PicturesSent { get; private set; }

    /// <summary>How often the live connection was made.</summary>
    public int Connected { get; private set; }

    /// <summary>While set, what there is and which threads there are is answered as it is now, and gets there when this is done.</summary>
    public Task? HoldChat { get; set; }

    /// <summary>How many such answers were held back.</summary>
    public int HeldBack { get; private set; }

    /// <summary>What was last said to it that is no question for the state of things.</summary>
    public IReadOnlyList<ChatMessage> Said { get { lock (_lock) return [.. _said]; } }
    public IReadOnlyList<ChatChannel> Channels { get { lock (_lock) return [.. _channels]; } }
    public IReadOnlyList<ChatReported> ChatReports { get { lock (_lock) return [.. _reported]; } }
    public IReadOnlyList<ChatMuted> Mutes { get { lock (_lock) return [.. _mutes]; } }
    public long ReadUpTo(string what) { lock (_lock) return _read.GetValueOrDefault(what); }

    public ChatChannel AddChannel(string name, string topic = "", bool mayPost = true, bool moderate = false)
    {
        var made = new ChatChannel(NextId(), name, topic, _channels.Count, true, 0, mayPost, moderate, 0, 0, null, 0, 0, new ChatRules(ChatRule.Everyone, [], mayPost ? ChatRule.Everyone : ChatRule.Admins, [], []));
        lock (_lock) _channels.Add(made);
        return made;
    }

    /// <summary>A conversation somebody began with <see cref="Me"/>. Its id.</summary>
    public string AddDirect(OnlineCharacter with)
    {
        lock (_lock) return Direct(with).Id;
    }

    private ChatDirect Direct(OnlineCharacter with)
    {
        if (_directs.Find(d => d.With.Id == with.Id) is { } there) return there;
        _directs.Add(new ChatDirect(NextId(), with, false, "", 0, 0, null, 0, 0));
        return _directs[^1];
    }

    /// <summary>Somebody says something, or answers a message.</summary>
    /// <param name="at">When, for something said before the app was there to hear.</param>
    /// <param name="lost">The word of it reaches nobody.</param>
    public ChatMessage Say(string channel, OnlineCharacter who, string body, long? thread = null, bool also = false, IReadOnlyList<ChatImage>? images = null, DateTimeOffset? at = null, bool lost = false)
    {
        ChatMessage made;
        List<ChatMessage> tell;
        lock (_lock) (made, tell) = Keep(channel, who, new NewChatMessage(NextId(), body, [], thread, also), images ?? [], at ?? DateTimeOffset.UtcNow);
        if (!lost) Tell(new ChatEvent(ChatEvent.Said, tell));
        return made;
    }

    /// <summary>Somebody is banned: all they said goes at once, and the word is only that much has changed.</summary>
    public void Ban(OnlineCharacter who)
    {
        lock (_lock) foreach (var m in _said.Where(m => m.Author == who).ToList()) Change(m.Id, x => x with { Body = "", Images = [], RemovedBy = "ban" });
        Tell(new ChatEvent(ChatEvent.Changed));
    }

    public void IsTyping(string channel, OnlineCharacter who, long? thread = null) => Tell(new ChatEvent(ChatEvent.Typing, ChannelId: channel, ThreadId: thread, Character: who));

    /// <summary>A picture that is on the server already.</summary>
    public ChatImage AddPicture(int width, int height)
    {
        var made = new ChatImage(NextId(), "image/png", Picture.Length, width, height);
        lock (_lock) _pictures[made.Id] = made;
        return made;
    }

    /// <summary>The connection goes, as with a server that starts again.</summary>
    public void Drop()
    {
        lock (_lock) { foreach (var s in _open) s.Abort(); _open.Clear(); }
    }

    private (ChatMessage, List<ChatMessage>) Keep(string channel, OnlineCharacter who, NewChatMessage sent, IReadOnlyList<ChatImage> images, DateTimeOffset at)
    {
        List<OnlineCharacter> everybody = [Me, .. Others, .. _directs.Select(d => d.With), .. _said.Select(m => m.Author)];
        var named = everybody.DistinctBy(c => c.Id).Where(c => sent.Body.Contains($"<@{c.Id}>", StringComparison.Ordinal)).ToList();
        var made  = new ChatMessage(++_seq, channel, sent.ThreadId, sent.ThreadId is null || sent.AlsoInChannel, sent.ClientId, who, sent.Body, images,
            named, sent.Body.Contains("<!everyone>", StringComparison.Ordinal), [], 0, null, null, at, null, null, _seq);
        _said.Add(made);
        if (who == Me) _read[(sent.ThreadId ?? 0).ToString(CultureInfo.InvariantCulture)] = _read[channel] = made.Id;
        List<ChatMessage> tell = [made];
        if (sent.ThreadId is { } root) tell.Add(Change(root, m => m with { Replies = m.Replies + 1, LastReplyId = made.Id, LastReplyAt = at }));
        return (made, tell);
    }

    private ChatMessage Change(long id, Func<ChatMessage, ChatMessage> how)
    {
        var at = _said.FindIndex(m => m.Id == id);
        return _said[at] = how(_said[at]) with { Changed = ++_seq };
    }

    private void Tell(ChatEvent what)
    {
        List<WebSocket> open;
        lock (_lock) open = [.. _open];
        var bytes = JsonSerializer.SerializeToUtf8Bytes(what, Json);
        foreach (var s in open)
            try { s.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException or IOException) { lock (_lock) _open.Remove(s); }
    }

    // ── What is unread ───────────────────────────────────────────────────────

    private (int Unread, int Mentions) Unread(string channel)
    {
        var news = _said.Where(m => m.ChannelId == channel && m.Shown && m.Author != Me && m.RemovedBy is null && m.Id > _read.GetValueOrDefault(channel)).ToList();
        return (news.Count, news.Count(m => m.Everyone || m.Mentions.Contains(Me)));
    }

    private ChatChannel Now(ChatChannel c)
    {
        var (unread, mentions) = Unread(c.Id);
        var last = _said.LastOrDefault(m => m.ChannelId == c.Id && m.Shown);
        return c with { ReadId = _read.GetValueOrDefault(c.Id), LastId = last?.Id ?? 0, LastAt = last?.CreatedAt, Unread = unread, Mentions = mentions, Rules = IAmAdmin ? c.Rules : null };
    }

    private ChatDirect Now(ChatDirect d)
    {
        var last = _said.LastOrDefault(m => m.ChannelId == d.Id);
        return d with { Blocked = _blocked.Contains(d.With.Id), LastBody = last?.Body ?? "", ReadId = _read.GetValueOrDefault(d.Id), LastId = last?.Id ?? 0, LastAt = last?.CreatedAt, Unread = Unread(d.Id).Unread };
    }

    private List<ChatThread> Threads() =>
        [.. _said.Where(m => m.Replies > 0 && (m.Author == Me || _said.Any(r => r.ThreadId == m.Id && (r.Author == Me || r.Mentions.Contains(Me))))).OrderByDescending(m => m.LastReplyId).Select(m =>
        {
            var read = _read.GetValueOrDefault(m.Id.ToString(CultureInfo.InvariantCulture));
            return new ChatThread(m, read, _said.Count(r => r.ThreadId == m.Id && r.Author != Me && r.Id > read));
        })];

    // ── Answering ────────────────────────────────────────────────────────────

    private void InstallChat(Action<HttpMethod, string, Func<FakeCall, FakeResponse>> on)
    {
        lock (Live) Live[host] = this;
        OnlineServices.Connector = (address, with, _) => Live[address.Host].Connect(with);

        void On(HttpMethod method, string path, Func<FakeCall, FakeResponse> answer) => on(method, "v1/chat" + path, call => HasChat ? answer(call) : Refused(404, "not_found"));
        void TellWaiting()
        {
            var waiting = new ChatEvent(ChatEvent.Waiting, Reports: _reported.Count);
            if (IAmAdmin) _ = Task.Run(() => Tell(waiting));
        }
        void Admin(HttpMethod method, string path, Func<FakeCall, FakeResponse> answer) => On(method, path, call => IAmAdmin ? answer(call) : Refused(403, "not_admin"));
        // ⚠️ The answer is on its way before the connection tells of it, as with the real one it may be either way about.
        FakeResponse Told(ChatMessage m, params ChatMessage[] also)
        {
            _ = Task.Run(() => Tell(new ChatEvent(ChatEvent.Said, [m, .. also])));
            return Ok(m);
        }

        FakeResponse Held(object value)
        {
            if (HoldChat is not { } until) return Ok(value);
            HeldBack++;
            return new FakeResponse { Body = JsonSerializer.Serialize(value, value.GetType(), Json), CacheSeconds = 0, Held = until };
        }

        On(HttpMethod.Get, "", _ => Held(new ChatState(_seq, Chat, new ChatLimits(4000, 4, 5_242_880, 30, 2000, 20), IAmAdmin, [.. Chat.Enabled ? _channels.Select(Now) : []],
            [.. Chat.Enabled ? _directs.Select(Now) : []], Chat.ShowOnline ? [Me.Id, .. Others.Select(o => o.Id)] : null, Threads().Count(t => t.Unread > 0), IAmAdmin ? _reported.Count : 0)));
        On(HttpMethod.Get, "/changes", call =>
        {
            var since = long.Parse(call.Query["since"], CultureInfo.InvariantCulture);
            return Ok(new ChatChanges(_seq, false, [.. _said.Where(m => m.Changed > since).OrderBy(m => m.Id)]));
        });
        Admin(HttpMethod.Put, "/settings", call =>
        {
            var set = Read<ChatSettingsEdit>(call);
            return Ok(Chat = new ChatSettings(set.Enabled, set.Directs, set.ShowOnline ?? true, set.KeepDays));
        });

        ChatChannel Edited(string id, FakeCall call)
        {
            var e = Read<ChatChannelEdit>(call);
            return new ChatChannel(id, e.Name, e.Topic, e.Position, e.OpenThreads, e.SlowSeconds, true, true, 0, 0, null, 0, 0, new ChatRules(e.Read, e.ReadGroups, e.Post, e.PostGroups, e.ModGroups));
        }
        Admin(HttpMethod.Post, "/channels", call => { _channels.Add(Edited(NextId(), call)); return Ok(Now(_channels[^1]), 201); });
        Admin(HttpMethod.Put, "/channels/{}", call =>
        {
            var at = _channels.FindIndex(c => c.Id == call.Args[0]);
            return at < 0 ? Refused(404, "not_found") : Ok(Now(_channels[at] = Edited(call.Args[0], call)));
        });
        Admin(HttpMethod.Delete, "/channels/{}", call => Removed(_channels.RemoveAll(c => c.Id == call.Args[0])));

        On(HttpMethod.Get, "/channels/{}/messages", call =>
        {
            long? Number(string name) => call.Query.TryGetValue(name, out var n) ? long.Parse(n, CultureInfo.InvariantCulture) : null;
            var (thread, before, limit) = (Number("thread"), Number("before") ?? long.MaxValue, (int)(Number("limit") ?? 50));
            var all = _said.Where(m => m.ChannelId == call.Args[0] && m.Id < before && (thread is null ? m.Shown : m.ThreadId == thread)).ToList();
            return Ok(new ChatPage(thread is null ? null : _said.Find(m => m.Id == thread), [.. all.TakeLast(limit)], all.Count > limit));
        });
        On(HttpMethod.Post, "/channels/{}/messages", call =>
        {
            var (id, sent) = (call.Args[0], Read<NewChatMessage>(call));
            if (_said.Find(m => m.ClientId == sent.ClientId) is { } kept) return Ok(kept);
            if (_channels.Find(c => c.Id == id) is { MayPost: false } && sent.ThreadId is null) return Refused(403, "read_only");
            if (_directs.Find(d => d.Id == id) is { } direct && _blocked.Contains(direct.With.Id)) return Refused(403, "you_blocked");
            if (_channels.TrueForAll(c => c.Id != id) && _directs.TrueForAll(d => d.Id != id)) return Refused(404, "not_found");
            var (made, tell) = Keep(id, Me, sent, [.. sent.Images.Select(i => _pictures[i])], call.At);
            return Told(made, [.. tell.Skip(1)]);
        });
        On(HttpMethod.Put, "/channels/{}/read", call => Ok(new ChatRead(_read[call.Args[0]] = Read<ChatReadSet>(call).MessageId)));
        On(HttpMethod.Post, "/channels/{}/typing", call =>
        {
            var thread = Read<ChatTyping>(call).ThreadId;
            _ = Task.Run(() => IsTyping(call.Args[0], Me, thread));
            return Ok(new ChatTold(true));
        });

        ChatMessage? Find(FakeCall call) => _said.Find(m => m.Id == call.Id(0) && m.RemovedBy is null);
        On(HttpMethod.Put, "/messages/{}", call => Find(call) is not { } m || m.Author != Me ? Refused(404, "not_found")
            : Told(Change(m.Id, x => x with { Body = Read<ChatEdit>(call).Body, EditedAt = call.At })));
        On(HttpMethod.Delete, "/messages/{}", call =>
        {
            if (Find(call) is not { } m || m.Author != Me && _channels.Find(c => c.Id == m.ChannelId) is not { MayModerate: true }) return Refused(404, "not_found");
            Told(Gone(m, m.Author == Me ? ChatRemoved.Author : ChatRemoved.Moderator));
            return Ok(new RemovedAnswer(1));
        });
        On(HttpMethod.Put, "/messages/{}/reactions", call =>
        {
            if (Find(call) is not { } m) return Refused(404, "not_found");
            var set = Read<ReactionSet>(call);
            var by  = (m.Reactions.FirstOrDefault(r => r.Emoji == set.Emoji)?.By ?? []).Where(b => b != Me).ToList();
            if (set.On) by.Add(Me);
            return Told(Change(m.Id, x => x with { Reactions = [.. x.Reactions.Where(r => r.Emoji != set.Emoji), .. by.Count > 0 ? new[] { new ChatReaction(set.Emoji, by) } : []] }));
        });
        On(HttpMethod.Put, "/messages/{}/read", call => Ok(new ChatRead(_read[call.Args[0]] = Read<ChatReadSet>(call).MessageId)));
        On(HttpMethod.Post, "/messages/{}/report", call =>
        {
            if (Find(call) is not { } m) return Refused(404, "not_found");
            var r = Read<ReportRequest>(call);
            ChatSeenMessage As(ChatMessage x) => new(x.Id, x.Author, x.Body, x.Images, x.CreatedAt);
            _reported.Add(new ChatReported(m.Id, new ChatSeen(_directs.Exists(d => d.Id == m.ChannelId), _channels.Find(c => c.Id == m.ChannelId)?.Name ?? "", As(m), [],
                [.. _said.Where(x => x.ChannelId == m.ChannelId && x.Id < m.Id).TakeLast(5).Select(As)]), false, [new ChatReport(Me, r.Reason, r.Note, call.At)]));
            TellWaiting();
            return Ok(new ReportedAnswer(true));
        });
        On(HttpMethod.Get, "/threads", _ => Held(new ChatThreads(Threads())));

        On(HttpMethod.Get, "/people", call => Ok(new ChatPeople([.. Others.Where(o => o.Name.Contains(call.Query["q"], StringComparison.OrdinalIgnoreCase))])));
        On(HttpMethod.Post, "/directs", call => Others.Append(Me).FirstOrDefault(o => o.Id == Read<ChatWith>(call).CharacterId) is { } with ? Ok(Now(Direct(with)), 201) : Refused(404, "not_found"));
        On(HttpMethod.Get, "/blocks", _ => Ok(new ChatBlocks([.. Others.Where(o => _blocked.Contains(o.Id))])));
        On(HttpMethod.Put, "/blocks/{}", call =>
        {
            var on = Read<ChatBlock>(call).On;
            if (on) _blocked.Add(call.Id(0)); else _blocked.Remove(call.Id(0));
            return Ok(new ChatBlocked(on));
        });

        On(HttpMethod.Post, "/images", _ => { PicturesSent++; return Ok(AddPicture(120, 60), 201); });
        On(HttpMethod.Get, "/images/{}", call => _pictures.ContainsKey(call.Args[0]) ? FakeResponse.File(Picture, "image/png") : Refused(404, "not_found"));

        FakeResponse Muted() => Ok(new ChatMutes([.. _mutes]));
        On(HttpMethod.Get, "/mutes", _ => Muted());
        On(HttpMethod.Put, "/mutes", call =>
        {
            var m = Read<ChatMute>(call);
            _mutes.RemoveAll(x => x.Character.Id == m.CharacterId && x.ChannelId == m.ChannelId);
            if (m.Minutes != 0) _mutes.Add(new ChatMuted(_said.Select(x => x.Author).First(a => a.Id == m.CharacterId), m.ChannelId, m.Minutes is { } for_ ? call.At.AddMinutes(for_) : null, m.Reason));
            return Muted();
        });
        Admin(HttpMethod.Get, "/reports", _ => Ok(new ChatReports([.. _reported])));
        Admin(HttpMethod.Post, "/reports/{}", call =>
        {
            if (Read<ChatDecision>(call).TakeDown && Find(call) is { } m) Told(Gone(m, ChatRemoved.Admin));
            var closed = _reported.RemoveAll(r => r.MessageId == call.Id(0));
            TellWaiting();
            return Ok(new ChatDecided(closed));
        });
        Admin(HttpMethod.Get, "/reports/{}/images/{}", _ => FakeResponse.File(Picture, "image/png"));
    }

    private ChatMessage Gone(ChatMessage m, string by) => Change(m.Id, x => x with { Body = "", Images = [], Mentions = [], Reactions = [], RemovedBy = by });

    // ── The live connection ──────────────────────────────────────────────────

    private Task<WebSocket> Connect(string with)
    {
        if (with != key || !HasChat) throw new WebSocketException("Refused by the made-up service.");
        Pipe up = new(), down = new();
        var app    = WebSocket.CreateFromStream(new Ends(down.Reader.AsStream(), up.Writer.AsStream()), new WebSocketCreationOptions { IsServer = false });
        var server = WebSocket.CreateFromStream(new Ends(up.Reader.AsStream(), down.Writer.AsStream()), new WebSocketCreationOptions { IsServer = true });
        lock (_lock) { Connected++; _open.Add(server); }
        _ = Task.Run(async () =>
        {
            var buffer = new byte[4096];
            try
            {
                while (server.State == WebSocketState.Open && (await server.ReceiveAsync(buffer.AsMemory(), CancellationToken.None)).MessageType != WebSocketMessageType.Close)
                    await server.SendAsync("pong"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or IOException) { /* It was dropped. */ }
            lock (_lock) _open.Remove(server);
        });
        return Task.FromResult(app);
    }

    /// <summary>One end of a connection: what is read from one pipe and written to another.</summary>
    private sealed class Ends(Stream from, Stream to) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => to.Flush();
        public override Task FlushAsync(CancellationToken ct) => to.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => from.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => from.ReadAsync(buffer, ct);
        public override void Write(byte[] buffer, int offset, int count) => to.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => to.WriteAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { from.Dispose(); to.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
