using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EveConsole.Services.Mumble;

namespace EveConsole.Tools.FakeVoice;

/// <summary>
/// A made-up Mumble server on the loopback address, for the checks: enough of the real one's protocol for the app's client
/// to log in, see channels and people, talk and be heard, write, move, mute, edit permissions and groups, kick and ban.
/// Voice goes over the TLS connection (no UDP), relayed to whoever the real server would send it to.
/// </summary>
/// <remarks>Everyone may do everything unless <see cref="Denied"/> says otherwise. Names, channels and text are made up.</remarks>
public sealed class FakeMumbleServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly X509Certificate2 _certificate;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly object _gate = new();
    private readonly Dictionary<uint, Channel> _channels = [];
    private readonly Dictionary<uint, Connection> _users = [];
    private readonly Dictionary<uint, MumbleAcl> _acls = [];
    private readonly List<byte[]> _bans = [];
    private uint _nextSession = 1, _nextChannel = 1, _nextUserId = 10;

    /// <summary>Registered users by id: 0 is SuperUser, as on a real server.</summary>
    public Dictionary<uint, string> Registered { get; } = new() { [0] = "SuperUser" };

    /// <summary>The password everyone must give, or empty for none.</summary>
    public string Password { get; set; } = "";

    /// <summary>What is said to everyone as they log in.</summary>
    public string Welcome { get; set; } = "Welcome to the made-up voice server.";

    /// <summary>The bandwidth limit the server announces, bits a second. 0 for none.</summary>
    public int MaxBandwidth { get; set; } = 72_000;

    /// <summary>The longest picture or image in a message, in bytes, as the server says. 0 for no limit.</summary>
    public int ImageMessageLength { get; set; } = 131_072;

    /// <summary>What may not be done: (name of who asks, what) pairs refused with a PermissionDenied, as a real server would.</summary>
    public HashSet<(string Who, MumbleMessage What)> Denied { get; } = [];

    /// <summary>Every message the server was sent, by whom, in order.</summary>
    public ConcurrentQueue<(string From, MumbleMessage Type, byte[] Body)> Received { get; } = new();

    /// <summary>What went wrong in the server itself, rather than a client going away: a check should find none.</summary>
    public ConcurrentQueue<Exception> Faults { get; } = new();

    /// <summary>Voice packets passed on to someone, ever.</summary>
    public long VoiceRelayed => Interlocked.Read(ref _voiceRelayed);
    private long _voiceRelayed;

    public int Port { get; }
    public string Host => "127.0.0.1";

    /// <summary>The certificate's SHA-256, as the app's client keeps a trusted one.</summary>
    public string Fingerprint { get; }

    private sealed class Channel
    {
        public uint Id;
        public uint? Parent;
        public string Name = "";
        public string Description = "";
        public bool Temporary;
        public int Position;
        public HashSet<uint> Links = [];
    }

    private sealed class Connection(TcpClient tcp, SslStream tls)
    {
        public readonly TcpClient Tcp = tcp;
        public readonly SslStream Tls = tls;
        public readonly SemaphoreSlim Writing = new(1, 1);
        public uint Session;
        public string Name = "";
        public string Hash = "";
        public uint? UserId;
        public uint ChannelId;
        public bool Mute, Deaf, Suppress, SelfMute, SelfDeaf, Priority, Recording;
        public string Comment = "";
        public byte[] Texture = [];
        public HashSet<uint> Listening = [];
        public Dictionary<int, List<PbMessage>> Targets = [];
        public bool Ready;
    }

    public FakeMumbleServer()
    {
        _certificate = MakeCertificate();
        Fingerprint = Convert.ToHexString(SHA256.HashData(_certificate.RawData));
        _channels[0] = new Channel { Id = 0, Name = "Root" };
        AddChannel("Fleet Ops", 0, description: "Where the made-up fleet forms up.");
        AddChannel("Logistics", 0);
        AddChannel("Wing One", 1);
        AddChannel("Quiet Room", 0);

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = Task.Run(AcceptAsync);
    }

    /// <summary>Adds a channel as the server's owner would, telling everyone connected.</summary>
    public uint AddChannel(string name, uint parent, string description = "")
    {
        Channel made;
        lock (_gate)
        {
            made = new Channel { Id = _nextChannel++, Parent = parent, Name = name, Description = description };
            _channels[made.Id] = made;
        }
        Broadcast(MumbleMessage.ChannelState, ChannelState(made));
        return made.Id;
    }

    public uint? ChannelId(string name) { lock (_gate) return _channels.Values.FirstOrDefault(c => c.Name == name)?.Id; }
    public uint? SessionOf(string name) { lock (_gate) return _users.Values.FirstOrDefault(u => u.Name == name && u.Ready)?.Session; }
    public uint? ChannelOf(string name) { lock (_gate) return _users.Values.FirstOrDefault(u => u.Name == name && u.Ready)?.ChannelId; }
    public IReadOnlyList<string> Users { get { lock (_gate) return [.. _users.Values.Where(u => u.Ready).Select(u => u.Name)]; } }
    public bool IsSelfMuted(string name) { lock (_gate) return _users.Values.Any(u => u.Name == name && u.SelfMute); }
    public bool IsSelfDeaf(string name) { lock (_gate) return _users.Values.Any(u => u.Name == name && u.SelfDeaf); }
    public string CommentOf(string name) { lock (_gate) return _users.Values.FirstOrDefault(u => u.Name == name)?.Comment ?? ""; }
    public int TextureBytes(string name) { lock (_gate) return _users.Values.FirstOrDefault(u => u.Name == name)?.Texture.Length ?? 0; }
    public string ChannelName(uint id) { lock (_gate) return _channels.TryGetValue(id, out var c) ? c.Name : ""; }
    public string ChannelDescription(uint id) { lock (_gate) return _channels.TryGetValue(id, out var c) ? c.Description : ""; }
    public bool HasChannel(string name) { lock (_gate) return _channels.Values.Any(c => c.Name == name); }
    public bool Linked(uint a, uint b) { lock (_gate) return _channels.TryGetValue(a, out var c) && c.Links.Contains(b); }
    public int BanCount { get { lock (_gate) return _bans.Count; } }
    public MumbleAcl? AclOf(uint channel) { lock (_gate) return _acls.GetValueOrDefault(channel); }

    /// <summary>Sets a channel's permissions and groups as the server holds them.</summary>
    public void SetAcl(MumbleAcl acl) { lock (_gate) _acls[acl.Channel] = acl; }

    /// <summary>Says something in a channel, as a person or as the server (no one).</summary>
    public void SayInChannel(uint channel, string html, string? asWho = null)
    {
        var message = new PbWriter();
        if (asWho is not null && SessionOf(asWho) is { } actor) message.UInt(1, actor);
        message.UInt(3, channel).Text(5, html);
        var body = message.ToArray();
        foreach (var to in Ready().Where(u => u.ChannelId == channel)) _ = SendAsync(to, MumbleMessage.TextMessage, body);
    }

    /// <summary>Moves someone, as an admin would.</summary>
    public void Move(string name, uint channel)
    {
        Connection? who;
        lock (_gate)
        {
            who = _users.Values.FirstOrDefault(u => u.Name == name);
            if (who is null) return;
            who.ChannelId = channel;
        }
        Broadcast(MumbleMessage.UserState, new PbWriter().UInt(1, who.Session).UInt(5, channel).ToArray());
    }

    /// <summary>Ends every connection, as a server restarting does.</summary>
    public void DropEveryone()
    {
        List<Connection> all;
        lock (_gate) all = [.. _users.Values];
        foreach (var c in all) Hang(c);
    }

    // ── Connections ─────────────────────────────────────────────────────────────────────

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            _ = Task.Run(() => ServeAsync(tcp));
        }
    }

    private async Task ServeAsync(TcpClient tcp)
    {
        var tls = new SslStream(tcp.GetStream(), false);
        var me = new Connection(tcp, tls);
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate,
                ClientCertificateRequired = true,
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            }, _stop.Token);
            if (tls.RemoteCertificate is { } theirs) me.Hash = Convert.ToHexStringLower(SHA1.HashData(theirs.GetRawCertData()));

            while (!_stop.IsCancellationRequested)
            {
                var (type, body) = await ReadAsync(tls);
                Received.Enqueue((me.Name, type, body));
                await HandleAsync(me, type, body);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or SocketException
                                       or System.Security.Authentication.AuthenticationException or EndOfStreamException) { /* gone */ }
        catch (Exception e) { Faults.Enqueue(e); }
        finally { Leave(me); }
    }

    private static async Task<(MumbleMessage, byte[])> ReadAsync(SslStream tls)
    {
        var header = new byte[6];
        await tls.ReadExactlyAsync(header);
        var length = header[2] << 24 | header[3] << 16 | header[4] << 8 | header[5];
        if (length is < 0 or > 8 << 20) throw new InvalidDataException("too big");
        var body = new byte[length];
        await tls.ReadExactlyAsync(body);
        return ((MumbleMessage)(header[0] << 8 | header[1]), body);
    }

    private static async Task SendAsync(Connection to, MumbleMessage type, byte[] body)
    {
        var frame = new byte[6 + body.Length];
        frame[0] = (byte)((ushort)type >> 8); frame[1] = (byte)type;
        frame[2] = (byte)(body.Length >> 24); frame[3] = (byte)(body.Length >> 16); frame[4] = (byte)(body.Length >> 8); frame[5] = (byte)body.Length;
        body.CopyTo(frame, 6);
        try
        {
            await to.Writing.WaitAsync();
            try { await to.Tls.WriteAsync(frame); await to.Tls.FlushAsync(); }
            finally { to.Writing.Release(); }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or InvalidOperationException or NotSupportedException) { /* they went */ }
    }

    private List<Connection> Ready() { lock (_gate) return [.. _users.Values.Where(u => u.Ready)]; }

    private void Broadcast(MumbleMessage type, byte[] body)
    {
        foreach (var to in Ready()) _ = SendAsync(to, type, body);
    }

    private static void Hang(Connection c)
    {
        try { c.Tcp.Close(); } catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { /* gone already */ }
    }

    private void Leave(Connection me)
    {
        bool was;
        lock (_gate) was = _users.Remove(me.Session) && me.Ready;
        Hang(me);
        if (was) Broadcast(MumbleMessage.UserRemove, new PbWriter().UInt(1, me.Session).ToArray());
    }

    // ── What a client says ──────────────────────────────────────────────────────────────

    private async Task HandleAsync(Connection me, MumbleMessage type, byte[] body)
    {
        if (type == MumbleMessage.UdpTunnel) { await VoiceAsync(me, body); return; }

        var m = new PbMessage(body);
        if (me.Ready && Denied.Contains((me.Name, type)))
        {
            await SendAsync(me, MumbleMessage.PermissionDenied, new PbWriter().UInt(1, 1).UInt(2, me.ChannelId).Text(4, "The made-up server says no.").ToArray());
            return;
        }

        switch (type)
        {
            case MumbleMessage.Version:
                break;

            case MumbleMessage.Authenticate:
                await LogInAsync(me, m);
                break;

            case MumbleMessage.Ping:
                await SendAsync(me, MumbleMessage.Ping, body);
                break;

            case MumbleMessage.UserState:
                UserState(me, m);
                break;

            case MumbleMessage.TextMessage:
                Text(me, m);
                break;

            case MumbleMessage.ChannelState:
                ChannelChange(m);
                break;

            case MumbleMessage.ChannelRemove:
                RemoveChannel((uint)(m.UInt(1) ?? 0));
                break;

            case MumbleMessage.UserRemove:
                Remove(me, m);
                break;

            case MumbleMessage.Acl:
                await AclAsync(me, m);
                break;

            case MumbleMessage.PermissionQuery:
                await SendAsync(me, MumbleMessage.PermissionQuery, new PbWriter().UInt(1, m.UInt(1) ?? 0).UInt(2, (ulong)AllPermissions).ToArray());
                break;

            case MumbleMessage.BanList:
                if (m.Bool(2) == true)
                {
                    var answer = new PbWriter();
                    lock (_gate) foreach (var ban in _bans) answer.Bytes(1, ban);
                    await SendAsync(me, MumbleMessage.BanList, answer.ToArray());
                }
                else lock (_gate) { _bans.Clear(); _bans.AddRange(m.AllBytes(1)); }
                break;

            case MumbleMessage.QueryUsers:
                var known = new PbWriter();
                lock (_gate)
                {
                    foreach (var id in m.UInts(1))
                        if (Registered.TryGetValue((uint)id, out var name)) known.UInt(1, id).Text(2, name);
                    foreach (var raw in m.AllBytes(2))
                    {
                        var name = System.Text.Encoding.UTF8.GetString(raw);
                        if (Registered.FirstOrDefault(r => r.Value == name) is { Value: not null } found) known.UInt(1, found.Key).Text(2, found.Value);
                    }
                }
                await SendAsync(me, MumbleMessage.QueryUsers, known.ToArray());
                break;

            case MumbleMessage.UserStats:
                var of = (uint)(m.UInt(1) ?? me.Session);
                await SendAsync(me, MumbleMessage.UserStats, new PbWriter().UInt(1, of).UInt(16, 3600).UInt(17, 12)
                    .Bytes(12, new PbWriter().UInt(1, 0x10500).Text(2, "1.5.0").Text(3, "Made-up OS").ToArray()).ToArray());
                break;

            case MumbleMessage.RequestBlob:
                await BlobsAsync(me, m);
                break;

            case MumbleMessage.VoiceTarget:
                var slot = (int)(m.UInt(1) ?? 0);
                lock (_gate) me.Targets[slot] = [.. m.AllBytes(2).Select(t => new PbMessage(t))];
                break;
        }
    }

    private const uint AllPermissions = 0xF0FFF | 0x100000;

    private async Task LogInAsync(Connection me, PbMessage m)
    {
        var name = m.Text(1) ?? "";
        var password = m.Text(2) ?? "";
        MumbleReject? refused = null;
        lock (_gate)
        {
            if (name.Length == 0 || name.Contains('/')) refused = MumbleReject.InvalidUsername;
            else if (Password.Length > 0 && password != Password) refused = MumbleReject.WrongServerPassword;
            else if (_users.Values.Any(u => u.Ready && u.Name == name)) refused = MumbleReject.UsernameInUse;
            else
            {
                me.Name = name;
                me.Session = _nextSession++;
                me.UserId = Registered.FirstOrDefault(r => r.Value == name) is { Value: not null } r ? r.Key : null;
                _users[me.Session] = me;
            }
        }
        if (refused is { } why)
        {
            await SendAsync(me, MumbleMessage.Reject, new PbWriter().UInt(1, (ulong)why).Text(2, $"Refused: {why}").ToArray());
            Hang(me);
            return;
        }

        await SendAsync(me, MumbleMessage.Version, new PbWriter().UInt(1, 0x10500).Text(2, "Made-up Murmur 1.5").Text(3, "Made-up OS").ToArray());
        await SendAsync(me, MumbleMessage.ServerConfig, new PbWriter().UInt(1, (ulong)MaxBandwidth).Text(2, Welcome).UInt(5, (ulong)ImageMessageLength).ToArray());

        List<Channel> channels;
        List<Connection> others;
        lock (_gate)
        {
            channels = [.. _channels.Values.OrderBy(c => c.Id)];
            others = [.. _users.Values.Where(u => u.Ready && u != me)];
        }
        foreach (var c in channels) await SendAsync(me, MumbleMessage.ChannelState, ChannelState(c));
        foreach (var u in others) await SendAsync(me, MumbleMessage.UserState, UserState(u));

        var mine = UserState(me);
        foreach (var u in others) _ = SendAsync(u, MumbleMessage.UserState, mine);
        await SendAsync(me, MumbleMessage.UserState, mine);
        lock (_gate) me.Ready = true;

        await SendAsync(me, MumbleMessage.ServerSync, new PbWriter().UInt(1, me.Session).UInt(2, (ulong)MaxBandwidth).Text(3, Welcome).UInt(4, AllPermissions).ToArray());
    }

    private static byte[] ChannelState(Channel c)
    {
        var w = new PbWriter().UInt(1, c.Id);
        if (c.Parent is { } parent) w.UInt(2, parent);
        w.Text(3, c.Name);
        foreach (var l in c.Links) w.UInt(4, l);
        if (c.Description.Length > 0) w.Text(5, c.Description);
        if (c.Temporary) w.Bool(8, true);
        w.UInt(9, (ulong)c.Position);
        return w.ToArray();
    }

    private static byte[] UserState(Connection u)
    {
        var w = new PbWriter().UInt(1, u.Session).Text(3, u.Name);
        if (u.UserId is { } id) w.UInt(4, id);
        w.UInt(5, u.ChannelId).Bool(6, u.Mute).Bool(7, u.Deaf).Bool(8, u.Suppress).Bool(9, u.SelfMute).Bool(10, u.SelfDeaf);
        if (u.Comment.Length > 0) w.Text(14, u.Comment);
        if (u.Hash.Length > 0) w.Text(15, u.Hash);
        if (u.Texture.Length > 0) w.Bytes(17, SHA1.HashData(u.Texture));
        w.Bool(18, u.Priority);
        foreach (var l in u.Listening) w.UInt(21, l);
        return w.ToArray();
    }

    private void UserState(Connection me, PbMessage m)
    {
        var session = (uint)(m.UInt(1) ?? me.Session);
        var change = new PbWriter().UInt(1, session).UInt(2, me.Session);
        lock (_gate)
        {
            if (!_users.TryGetValue(session, out var u)) return;
            if (m.UInt(4) is not null && u.UserId is null)
            {
                u.UserId = _nextUserId++;
                Registered[u.UserId.Value] = u.Name;
                change.UInt(4, u.UserId.Value);
            }
            if (m.UInt(5) is { } channel && _channels.ContainsKey((uint)channel)) { u.ChannelId = (uint)channel; change.UInt(5, channel); }
            if (m.Bool(6) is { } mute) { u.Mute = mute; change.Bool(6, mute); }
            if (m.Bool(7) is { } deaf) { u.Deaf = deaf; change.Bool(7, deaf); if (deaf) { u.Mute = true; change.Bool(6, true); } }
            if (m.Bool(8) is { } suppress) { u.Suppress = suppress; change.Bool(8, suppress); }
            if (m.Bool(9) is { } selfMute) { u.SelfMute = selfMute; change.Bool(9, selfMute); }
            if (m.Bool(10) is { } selfDeaf) { u.SelfDeaf = selfDeaf; change.Bool(10, selfDeaf); }
            if (m.Bytes(11) is { } texture) { u.Texture = texture; change.Bytes(11, texture); if (texture.Length > 0) change.Bytes(17, SHA1.HashData(texture)); }
            if (m.Text(14) is { } comment) { u.Comment = comment; change.Text(14, comment); }
            if (m.Bool(18) is { } priority) { u.Priority = priority; change.Bool(18, priority); }
            if (m.Bool(19) is { } recording) { u.Recording = recording; change.Bool(19, recording); }
            foreach (var l in m.UInts(21)) { u.Listening.Add((uint)l); change.UInt(21, l); }
            foreach (var l in m.UInts(22)) { u.Listening.Remove((uint)l); change.UInt(22, l); }
        }
        Broadcast(MumbleMessage.UserState, change.ToArray());
    }

    private void Text(Connection me, PbMessage m)
    {
        var text = m.Text(5) ?? "";
        var sessions = m.UInts(2).Select(s => (uint)s).ToList();
        var channels = m.UInts(3).Select(c => (uint)c).ToList();
        var trees = m.UInts(4).Select(c => (uint)c).ToList();

        var to = new List<Connection>();
        lock (_gate)
        {
            var inTrees = new HashSet<uint>();
            foreach (var t in trees) Below(t, inTrees);
            to.AddRange(_users.Values.Where(u => u.Ready && u != me
                && (sessions.Contains(u.Session) || channels.Contains(u.ChannelId) || inTrees.Contains(u.ChannelId))));
        }

        var w = new PbWriter().UInt(1, me.Session);
        foreach (var s in sessions) w.UInt(2, s);
        foreach (var c in channels) w.UInt(3, c);
        foreach (var t in trees) w.UInt(4, t);
        var body = w.Text(5, text).ToArray();
        foreach (var u in to) _ = SendAsync(u, MumbleMessage.TextMessage, body);
    }

    private void Below(uint channel, HashSet<uint> into)
    {
        if (!into.Add(channel)) return;
        foreach (var c in _channels.Values.Where(c => c.Parent == channel)) Below(c.Id, into);
    }

    private void ChannelChange(PbMessage m)
    {
        Channel? changed;
        lock (_gate)
        {
            if (m.UInt(1) is { } id)
            {
                if (!_channels.TryGetValue((uint)id, out changed)) return;
                if (m.Text(3) is { } name) changed.Name = name;
                if (m.Text(5) is { } description) changed.Description = description;
                if (m.UInt(9) is { } position) changed.Position = (int)position;
                foreach (var l in m.UInts(6).Select(l => (uint)l))
                    if (_channels.TryGetValue(l, out var other)) { changed.Links.Add(l); other.Links.Add(changed.Id); }
                foreach (var l in m.UInts(7).Select(l => (uint)l))
                    if (_channels.TryGetValue(l, out var other)) { changed.Links.Remove(l); other.Links.Remove(changed.Id); }
            }
            else
            {
                changed = new Channel { Id = _nextChannel++, Parent = (uint)(m.UInt(2) ?? 0), Name = m.Text(3) ?? "New", Temporary = m.Bool(8) ?? false };
                _channels[changed.Id] = changed;
            }
        }
        // Everyone gets the whole of it, links included, both ends of each.
        List<Channel> touched;
        lock (_gate) touched = [changed, .. changed.Links.Select(l => _channels[l])];
        foreach (var c in touched) Broadcast(MumbleMessage.ChannelState, ChannelState(c));
        foreach (var gone in m.UInts(7).Select(l => (uint)l))
        {
            Channel? other;
            lock (_gate) _channels.TryGetValue(gone, out other);
            if (other is null) continue;
            // Both ends, as a real server says it: a channel's whole state lists the links it has, never the ones it lost.
            Broadcast(MumbleMessage.ChannelState, new PbWriter().UInt(1, gone).UInt(7, changed.Id).ToArray());
            Broadcast(MumbleMessage.ChannelState, new PbWriter().UInt(1, changed.Id).UInt(7, gone).ToArray());
        }
    }

    private void RemoveChannel(uint id)
    {
        if (id == 0) return;
        List<(uint Session, uint To)> moved = [];
        lock (_gate)
        {
            if (!_channels.Remove(id, out var gone)) return;
            foreach (var u in _users.Values.Where(u => u.ChannelId == id))
            {
                u.ChannelId = gone.Parent ?? 0;
                moved.Add((u.Session, u.ChannelId));
            }
            foreach (var c in _channels.Values) c.Links.Remove(id);
        }
        foreach (var (session, to) in moved) Broadcast(MumbleMessage.UserState, new PbWriter().UInt(1, session).UInt(5, to).ToArray());
        Broadcast(MumbleMessage.ChannelRemove, new PbWriter().UInt(1, id).ToArray());
    }

    private void Remove(Connection me, PbMessage m)
    {
        var session = (uint)(m.UInt(1) ?? 0);
        var ban = m.Bool(4) == true;
        var reason = m.Text(3) ?? "";
        Connection? who;
        lock (_gate)
        {
            if (!_users.TryGetValue(session, out who)) return;
            if (ban)
                _bans.Add(new PbWriter().Bytes(1, IPAddress.Loopback.MapToIPv6().GetAddressBytes()).UInt(2, 128).Text(3, who.Name)
                    .Text(4, who.Hash).Text(5, reason).Text(6, DateTime.UtcNow.ToString("s")).UInt(7, 0).ToArray());
        }
        var body = new PbWriter().UInt(1, session).UInt(2, me.Session).Text(3, reason).Bool(4, ban).ToArray();
        _ = SendAsync(who, MumbleMessage.UserRemove, body).ContinueWith(_ => Hang(who), TaskScheduler.Default);
        lock (_gate) _users.Remove(session);
        Broadcast(MumbleMessage.UserRemove, body);
    }

    private async Task AclAsync(Connection me, PbMessage m)
    {
        var channel = (uint)(m.UInt(1) ?? 0);
        if (m.Bool(5) == true)
        {
            MumbleAcl acl;
            lock (_gate) acl = _acls.TryGetValue(channel, out var held) ? held : DefaultAcl(channel);
            // As a real server answers: query false, every line and group in full, inherited ones marked.
            var answer = new PbWriter().UInt(1, channel).Bool(2, acl.InheritAcls);
            foreach (var g in acl.Groups)
            {
                var gw = new PbWriter().Text(1, g.Name).Bool(2, g.Inherited).Bool(3, g.Inherit).Bool(4, g.Inheritable);
                foreach (var id in g.Add) gw.UInt(5, id);
                foreach (var id in g.Remove) gw.UInt(6, id);
                foreach (var id in g.InheritedMembers) gw.UInt(7, id);
                answer.Bytes(3, gw.ToArray());
            }
            foreach (var e in acl.Entries)
            {
                var ew = new PbWriter().Bool(1, e.ApplyHere).Bool(2, e.ApplySubs).Bool(3, e.Inherited);
                if (e.UserId is { } user) ew.UInt(4, user); else ew.Text(5, e.Group);
                answer.Bytes(4, ew.UInt(6, (uint)e.Grant).UInt(7, (uint)e.Deny).ToArray());
            }
            await SendAsync(me, MumbleMessage.Acl, answer.Bool(5, false).ToArray());
            return;
        }

        var saved = MumbleAcl.Read(m);
        lock (_gate)
        {
            // What is sent is the channel's own; what it inherits stays as the server works it out.
            var inherited = (_acls.TryGetValue(channel, out var held) ? held : DefaultAcl(channel)).Entries.Where(e => e.Inherited);
            saved.Entries = [.. inherited.Select(e => e.Copy()), .. saved.Entries];
            _acls[channel] = saved;
        }
    }

    private static MumbleAcl DefaultAcl(uint channel) => new()
    {
        Channel = channel,
        Groups =
        [
            new MumbleAclGroup { Name = "admin", Inherited = channel != 0, Add = channel == 0 ? [10] : [], InheritedMembers = channel == 0 ? [] : [10] },
            new MumbleAclGroup { Name = "fc", Inherited = false, Inherit = false, Add = [11] },
        ],
        Entries =
        [
            new MumbleAclEntry { Inherited = channel != 0, Group = "admin", Grant = (MumblePermission)0xF07FF },
            new MumbleAclEntry { Inherited = channel != 0, Group = "all", Grant = MumblePermission.Speak | MumblePermission.Enter | MumblePermission.Traverse },
            new MumbleAclEntry { Inherited = false, UserId = 11, Grant = MumblePermission.MuteDeafen | MumblePermission.Move },
        ],
    };

    private async Task BlobsAsync(Connection me, PbMessage m)
    {
        foreach (var s in m.UInts(1))
        {
            Connection? u;
            lock (_gate) _users.TryGetValue((uint)s, out u);
            if (u is not null) await SendAsync(me, MumbleMessage.UserState, new PbWriter().UInt(1, s).Bytes(11, u.Texture).ToArray());
        }
        foreach (var s in m.UInts(2))
        {
            Connection? u;
            lock (_gate) _users.TryGetValue((uint)s, out u);
            if (u is not null) await SendAsync(me, MumbleMessage.UserState, new PbWriter().UInt(1, s).Text(14, u.Comment).ToArray());
        }
        foreach (var c in m.UInts(3))
        {
            string? description;
            lock (_gate) description = _channels.TryGetValue((uint)c, out var ch) ? ch.Description : null;
            if (description is not null) await SendAsync(me, MumbleMessage.ChannelState, new PbWriter().UInt(1, c).Text(5, description).ToArray());
        }
    }

    // ── Voice ───────────────────────────────────────────────────────────────────────────

    private const int OpusType = 4, PingType = 1, Loopback = 31;

    private async Task VoiceAsync(Connection me, byte[] packet)
    {
        if (packet.Length == 0) return;
        var type = packet[0] >> 5;
        if (type == PingType) { await SendAsync(me, MumbleMessage.UdpTunnel, packet); return; }
        if (type != OpusType) return;

        var target = packet[0] & 0x1F;
        List<(Connection To, int As)> to = [];
        lock (_gate)
        {
            if (!me.Ready || me.Mute || me.SelfMute || me.Suppress || me.Deaf || me.SelfDeaf) return;

            if (target == Loopback) to.Add((me, 0));
            else if (target == 0)
            {
                var reach = new HashSet<uint> { me.ChannelId };
                var waiting = new Queue<uint>([me.ChannelId]);
                while (waiting.TryDequeue(out var at))
                    if (_channels.TryGetValue(at, out var c))
                        foreach (var l in c.Links) if (reach.Add(l)) waiting.Enqueue(l);
                to.AddRange(_users.Values.Where(u => u != me && (reach.Contains(u.ChannelId) || u.Listening.Overlaps(reach))).Select(u => (u, 0)));
            }
            else if (me.Targets.TryGetValue(target, out var entries))
            {
                var seen = new HashSet<uint>();
                foreach (var e in entries)
                {
                    foreach (var s in e.UInts(1))
                        if (_users.TryGetValue((uint)s, out var u) && u != me && seen.Add(u.Session)) to.Add((u, 2));
                    if (e.UInt(2) is { } channel)
                    {
                        var reach = new HashSet<uint>();
                        if (e.Bool(5) == true) Below((uint)channel, reach); else reach.Add((uint)channel);
                        if (e.Bool(4) == true && _channels.TryGetValue((uint)channel, out var c)) reach.UnionWith(c.Links);
                        foreach (var u in _users.Values.Where(u => u != me && reach.Contains(u.ChannelId)))
                            if (seen.Add(u.Session)) to.Add((u, 1));
                    }
                }
            }
            to.RemoveAll(t => !t.To.Ready || t.To.Deaf || t.To.SelfDeaf);
        }

        foreach (var (listener, asTarget) in to)
        {
            using var relayed = new MemoryStream(packet.Length + 4);
            relayed.WriteByte((byte)(OpusType << 5 | asTarget));
            MumbleVarint.Write(relayed, me.Session);
            relayed.Write(packet, 1, packet.Length - 1);
            Interlocked.Increment(ref _voiceRelayed);
            await SendAsync(listener, MumbleMessage.UdpTunnel, relayed.ToArray());
        }
    }

    // ── The rest ────────────────────────────────────────────────────────────────────────

    private static X509Certificate2 MakeCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=voice.made-up.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        DropEveryone();
        try { await _accepting; } catch (OperationCanceledException) { /* stopping */ }
        _certificate.Dispose();
        _stop.Dispose();
    }
}
