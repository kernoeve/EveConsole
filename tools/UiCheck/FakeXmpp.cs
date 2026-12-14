using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using EveConsole.Services.Jabber;
using EveConsole.Services.Mumble;

// ─────────────────────────────────────────────────────────────────────────────
//  A made-up chat (XMPP) server on this machine, for the chat pass (Chat.Jabber.cs).
//
//  Direct TLS on its own certificate, PLAIN login, a contact list, rooms (XEP-0045) and messages
//  between the people on it. Others on it who are not the app are made up here, and say what a
//  check tells them to (SayInRoom, SendChat). Anything else it is asked gets the polite refusal a
//  real server gives, so the app's handling of that runs too. Every name and address is made up.
// ─────────────────────────────────────────────────────────────────────────────

sealed class FakeXmpp : IAsyncDisposable
{
    public const string Domain = "chat.made-up.test";
    public const string RoomService = "rooms.chat.made-up.test";

    private static readonly XNamespace C = "jabber:client", Streams = "http://etherx.jabber.org/streams", Sasl = "urn:ietf:params:xml:ns:xmpp-sasl",
        BindNs = "urn:ietf:params:xml:ns:xmpp-bind", Stanzas = "urn:ietf:params:xml:ns:xmpp-stanzas", RosterNs = "jabber:iq:roster",
        Info = "http://jabber.org/protocol/disco#info", Items = "http://jabber.org/protocol/disco#items", Muc = "http://jabber.org/protocol/muc",
        MucUser = "http://jabber.org/protocol/muc#user", Form = "jabber:x:data", Private = "jabber:iq:private", Carbons = "urn:xmpp:carbons:2",
        Ping = "urn:xmpp:ping", Session = "urn:ietf:params:xml:ns:xmpp-session", VCard = "vcard-temp";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _cert = MumbleClient.NewClientCertificate(Domain);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly object _gate = new();
    private readonly List<Conn> _conns = [];
    private readonly List<Thread> _threads = [];
    private readonly Dictionary<string, XElement> _private = [];

    /// <summary>Accounts by name, with their made-up passwords.</summary>
    public Dictionary<string, string> Passwords { get; } = new() { ["una"] = "made-up-pass-una", ["bob"] = "made-up-pass-bob" };

    /// <summary>Each account's contacts: their address and the name it gave them.</summary>
    public Dictionary<string, List<(string Jid, string Name)>> Contacts { get; } = new() { ["una"] = [($"bob@{Domain}", "Bob Bravo")] };

    /// <summary>The made-up people online who are not a connection: full addresses.</summary>
    public HashSet<string> OnlineElsewhere { get; } = [$"bob@{Domain}/desk"];

    /// <summary>The rooms: name, subject, and who is in each, by nick (null for someone made up here).</summary>
    private readonly Dictionary<string, Room> _rooms = new()
    {
        ["fleet-chat"] = new Room("Made-up Fleet Chat", "Made-up fleet forms at the hour"),
        ["market-talk"] = new Room("Made-up Market Talk", "Prices, made up"),
    };

    /// <summary>Every message a connection sent, as it came.</summary>
    public ConcurrentQueue<XElement> Received { get; } = new();

    /// <summary>What went wrong inside the server. A check fails on any.</summary>
    public ConcurrentQueue<Exception> Faults { get; } = new();

    public int Port { get; }
    public string Fingerprint { get; }

    public FakeXmpp()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Fingerprint = XmppConnection.Fingerprint(_cert);
        _accepting = Task.Run(AcceptAsync);
    }

    public static string RoomJid(string room) => $"{room}@{RoomService}";

    public bool IsInRoom(string room, string nick) { lock (_gate) return _rooms.TryGetValue(room, out var r) && r.Occupants.ContainsKey(nick); }
    public bool IsOnline(string user) { lock (_gate) return _conns.Any(c => c.User == user && c.Available); }
    public IReadOnlyList<(string Jid, string Name)> ContactsOf(string user) { lock (_gate) return [.. Contacts.GetValueOrDefault(user) ?? []]; }

    /// <summary>Someone made up joins a room, as everyone in it is told.</summary>
    public void JoinRoom(string room, string nick)
    {
        List<Conn> there;
        lock (_gate)
        {
            var r = _rooms[room];
            r.Occupants[nick] = null;
            there = [.. r.Occupants.Values.OfType<Conn>()];
        }
        foreach (var c in there) c.Send(OccupantPresence(room, nick, c.Jid, self: false));
    }

    /// <summary>Someone made up says something in a room.</summary>
    public void SayInRoom(string room, string nick, string body)
    {
        List<Conn> there;
        lock (_gate) there = [.. _rooms[room].Occupants.Values.OfType<Conn>()];
        foreach (var c in there)
            c.Send(new XElement(C + "message", new XAttribute("from", $"{RoomJid(room)}/{nick}"), new XAttribute("to", c.Jid),
                new XAttribute("type", "groupchat"), new XAttribute("id", "made-up-" + Guid.NewGuid().ToString("N")), new XElement(C + "body", body)));
    }

    /// <summary>A made-up person writes to an account.</summary>
    public void SendChat(string fromFull, string toUser, string body)
    {
        foreach (var c in ConnsOf(toUser))
            c.Send(new XElement(C + "message", new XAttribute("from", fromFull), new XAttribute("to", c.Jid), new XAttribute("type", "chat"),
                new XAttribute("id", "made-up-" + Guid.NewGuid().ToString("N")), new XElement(C + "body", body)));
    }

    private List<Conn> ConnsOf(string user) { lock (_gate) return [.. _conns.Where(c => c.User == user && c.Bound)]; }

    // ── Connections ──────────────────────────────────────────────────────────

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception) { return; }

            // ⚠️ A thread of its own: the XML reader blocks on the socket, which only closing it wakes.
            var thread = new Thread(() => Serve(tcp)) { IsBackground = true, Name = "made-up xmpp" };
            lock (_gate) _threads.Add(thread);
            thread.Start();
        }
    }

    private void Serve(TcpClient tcp)
    {
        Conn? conn = null;
        try
        {
            using (tcp)
            using (var tls = new SslStream(tcp.GetStream(), false))
            {
                tls.AuthenticateAsServer(_cert);
                conn = new Conn(tls);
                lock (_gate) _conns.Add(conn);

                var reader = Open(conn, $"<mechanisms xmlns='{Sasl}'><mechanism>PLAIN</mechanism></mechanisms>");
                var auth = Next(reader);
                var parts = Encoding.UTF8.GetString(Convert.FromBase64String(auth?.Value ?? "")).Split('\0');
                if (auth?.Name != Sasl + "auth" || parts.Length != 3 || !Passwords.TryGetValue(parts[1], out var password) || password != parts[2])
                {
                    conn.Send($"<failure xmlns='{Sasl}'><not-authorized/></failure></stream:stream>");
                    return;
                }
                conn.User = parts[1];
                conn.Send($"<success xmlns='{Sasl}'/>");

                reader = Open(conn, $"<bind xmlns='{BindNs}'/>");
                while (Next(reader) is { } stanza) Handle(conn, stanza);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or XmlException || _stop.IsCancellationRequested)
        {
            // The connection ended: the app left, or the server is stopping.
        }
        catch (Exception e) { Faults.Enqueue(e); }
        finally
        {
            if (conn is not null) Gone(conn);
        }
    }

    /// <summary>Takes the stream's opening and answers with the features offered at this stage.</summary>
    private static XmlReader Open(Conn conn, string features)
    {
        var reader = XmlReader.Create(conn.Stream, new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = false,
        });
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "stream") break;
        if (reader.EOF) throw new IOException("closed before the stream opened");

        conn.Send($"<?xml version='1.0'?><stream:stream xmlns='jabber:client' xmlns:stream='{Streams}' id='{Guid.NewGuid():N}' from='{Domain}' version='1.0'>"
                + $"<stream:features>{features}</stream:features>");
        return reader;
    }

    /// <summary>
    /// The next stanza, or null when the stream ends. ⚠️ Built node by node and left on its last one: reading past it,
    /// as XNode.ReadFrom does, waits for what the app sends next, while the app waits for an answer to this.
    /// </summary>
    private static XElement? Next(XmlReader reader)
    {
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1) return ReadElement(reader);
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 0) return null;
        }
        return null;
    }

    private static XElement ReadElement(XmlReader reader)
    {
        XElement Start()
        {
            var e = new XElement(XName.Get(reader.LocalName, reader.NamespaceURI));
            if (reader.MoveToFirstAttribute())
            {
                do
                {
                    if (reader.NamespaceURI != "http://www.w3.org/2000/xmlns/") e.SetAttributeValue(XName.Get(reader.LocalName, reader.NamespaceURI), reader.Value);
                }
                while (reader.MoveToNextAttribute());
                reader.MoveToElement();
            }
            return e;
        }

        var root = Start();
        if (reader.IsEmptyElement) return root;
        var open = new Stack<XElement>();
        open.Push(root);
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    var e = Start();
                    open.Peek().Add(e);
                    if (!reader.IsEmptyElement) open.Push(e);
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    open.Peek().Add(new XText(reader.Value));
                    break;
                case XmlNodeType.EndElement:
                    var done = open.Pop();
                    if (open.Count == 0) return done;
                    break;
            }
        }
        throw new IOException("closed inside a stanza");
    }

    private void Gone(Conn conn)
    {
        List<(string Room, string Nick, List<Conn> Others)> left = [];
        lock (_gate)
        {
            _conns.Remove(conn);
            foreach (var (name, room) in _rooms)
                foreach (var nick in room.Occupants.Where(o => o.Value == conn).Select(o => o.Key).ToList())
                {
                    room.Occupants.Remove(nick);
                    left.Add((name, nick, [.. room.Occupants.Values.OfType<Conn>()]));
                }
        }
        foreach (var (room, nick, others) in left)
            foreach (var o in others) o.Send(OccupantPresence(room, nick, o.Jid, self: false, gone: true));
        if (conn.Available) Broadcast(conn, new XElement(C + "presence", new XAttribute("type", "unavailable")));
    }

    // ── Stanzas ──────────────────────────────────────────────────────────────

    private void Handle(Conn conn, XElement stanza)
    {
        if (stanza.Name == C + "iq") Iq(conn, stanza);
        else if (stanza.Name == C + "presence") Presence(conn, stanza);
        else if (stanza.Name == C + "message") Message(conn, stanza);
    }

    private void Iq(Conn conn, XElement iq)
    {
        var type = (string?)iq.Attribute("type");
        if (type is "result" or "error") return;
        var to = (string?)iq.Attribute("to");
        var payload = iq.Elements().FirstOrDefault();
        var bare = to is null ? null : XmppAddress.Parse(to).Bare;

        void Result(XElement? content = null) => conn.Send(new XElement(C + "iq", new XAttribute("type", "result"), new XAttribute("id", (string?)iq.Attribute("id") ?? ""),
            to is null ? null : new XAttribute("from", to), new XAttribute("to", conn.Jid), content));
        void Refuse(string why = "service-unavailable") => conn.Send(new XElement(C + "iq", new XAttribute("type", "error"), new XAttribute("id", (string?)iq.Attribute("id") ?? ""),
            to is null ? null : new XAttribute("from", to), new XAttribute("to", conn.Jid),
            new XElement(C + "error", new XAttribute("type", "cancel"), new XElement(Stanzas + why))));

        if (payload?.Name == BindNs + "bind")
        {
            var resource = payload.Element(BindNs + "resource")?.Value is { Length: > 0 } r ? r : "made-up";
            conn.Jid = $"{conn.User}@{Domain}/{resource}";
            conn.Bound = true;
            Result(new XElement(BindNs + "bind", new XElement(BindNs + "jid", conn.Jid)));
            return;
        }

        var self = $"{conn.User}@{Domain}";
        if (bare is null || bare == Domain || bare == self)
        {
            if (payload?.Name == Session + "session" || payload?.Name == Ping + "ping" || payload?.Name == Carbons + "enable" || payload?.Name == Carbons + "disable") { Result(); return; }
            if (payload?.Name == RosterNs + "query")
            {
                if (type == "get")
                {
                    Result(new XElement(RosterNs + "query", ContactsOf(conn.User).Select(c => new XElement(RosterNs + "item",
                        new XAttribute("jid", c.Jid), new XAttribute("name", c.Name), new XAttribute("subscription", "both")))));
                    return;
                }
                foreach (var item in payload.Elements(RosterNs + "item"))
                {
                    var jid = (string?)item.Attribute("jid") ?? "";
                    lock (_gate)
                    {
                        var list = Contacts.TryGetValue(conn.User, out var l) ? l : Contacts[conn.User] = [];
                        list.RemoveAll(x => x.Jid == jid);
                        if ((string?)item.Attribute("subscription") != "remove") list.Add((jid, (string?)item.Attribute("name") ?? ""));
                    }
                    foreach (var c in ConnsOf(conn.User))
                        c.Send(new XElement(C + "iq", new XAttribute("type", "set"), new XAttribute("id", "push" + Guid.NewGuid().ToString("N")), new XAttribute("to", c.Jid),
                            new XElement(RosterNs + "query", new XElement(item))));
                }
                Result();
                return;
            }
            if (payload?.Name == Info + "query" && bare == Domain)
            {
                Result(new XElement(Info + "query", new XElement(Info + "identity", new XAttribute("category", "server"), new XAttribute("type", "im"), new XAttribute("name", "Made-up chat")),
                    Feature(Info.NamespaceName), Feature(Items.NamespaceName), Feature(Carbons.NamespaceName), Feature(Ping.NamespaceName)));
                return;
            }
            if (payload?.Name == Info + "query")
            {
                Result(new XElement(Info + "query", new XElement(Info + "identity", new XAttribute("category", "account"), new XAttribute("type", "registered"))));
                return;
            }
            if (payload?.Name == Items + "query" && bare == Domain)
            {
                Result(new XElement(Items + "query", new XElement(Items + "item", new XAttribute("jid", RoomService), new XAttribute("name", "Made-up rooms"))));
                return;
            }
            if (payload?.Name == Private + "query")
            {
                var key = conn.User + "|" + (payload.Elements().FirstOrDefault()?.Name.ToString() ?? "");
                if (type == "set") { lock (_gate) _private[key] = new XElement(payload); Result(); }
                else { XElement? kept; lock (_gate) kept = _private.GetValueOrDefault(key); Result(kept ?? new XElement(payload)); }
                return;
            }
            if (payload?.Name == VCard + "vCard" && type == "get") { Result(new XElement(VCard + "vCard")); return; }
            if (payload?.Name.LocalName == "pubsub") { Refuse("item-not-found"); return; }
            Refuse();
            return;
        }

        if (bare == RoomService)
        {
            if (payload?.Name == Info + "query")
                Result(new XElement(Info + "query", new XElement(Info + "identity", new XAttribute("category", "conference"), new XAttribute("type", "text"), new XAttribute("name", "Made-up rooms")),
                    Feature(Muc.NamespaceName)));
            else if (payload?.Name == Items + "query")
            {
                List<XElement> rooms;
                lock (_gate) rooms = [.. _rooms.Select(r => new XElement(Items + "item", new XAttribute("jid", RoomJid(r.Key)), new XAttribute("name", r.Value.Name)))];
                Result(new XElement(Items + "query", rooms));
            }
            else Refuse();
            return;
        }

        var local = XmppAddress.Parse(bare).Local;
        Room? room;
        int people;
        lock (_gate) { room = XmppAddress.Parse(bare).Domain == RoomService ? _rooms.GetValueOrDefault(local) : null; people = room?.Occupants.Count ?? 0; }
        if (room is not null && payload?.Name == Info + "query")
        {
            Result(new XElement(Info + "query",
                new XElement(Info + "identity", new XAttribute("category", "conference"), new XAttribute("type", "text"), new XAttribute("name", room.Name)),
                Feature(Muc.NamespaceName), Feature("muc_public"), Feature("muc_open"), Feature("muc_persistent"),
                new XElement(Form + "x", new XAttribute("type", "result"),
                    Field("FORM_TYPE", "http://jabber.org/protocol/muc#roominfo"),
                    Field("muc#roominfo_description", $"The made-up room {room.Name}"),
                    Field("muc#roominfo_subject", room.Subject),
                    Field("muc#roominfo_occupants", people.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
            return;
        }
        if (payload?.Name == VCard + "vCard" && type == "get") { Result(new XElement(VCard + "vCard")); return; }
        Refuse();
    }

    private static XElement Feature(string name) => new(Info + "feature", new XAttribute("var", name));
    private static XElement Field(string name, string value) => new(Form + "field", new XAttribute("var", name), new XElement(Form + "value", value));

    private void Presence(Conn conn, XElement presence)
    {
        var to = (string?)presence.Attribute("to");
        var type = (string?)presence.Attribute("type");
        if (to is null)
        {
            var first = !conn.Available;
            conn.Available = type != "unavailable";
            Broadcast(conn, presence);
            if (first && conn.Available)
                foreach (var other in OnlineElsewhere.Where(o => ContactsOf(conn.User).Any(c => c.Jid == XmppAddress.Parse(o).Bare)))
                    conn.Send(new XElement(C + "presence", new XAttribute("from", other), new XAttribute("to", conn.Jid)));
            return;
        }

        var address = XmppAddress.Parse(to);
        if (address.Domain != RoomService || address.Resource.Length == 0) return;
        var name = address.Local;
        var nick = address.Resource;

        if (type == "unavailable")
        {
            List<Conn> others;
            lock (_gate)
            {
                if (!_rooms.TryGetValue(name, out var r) || r.Occupants.GetValueOrDefault(nick) != conn) return;
                r.Occupants.Remove(nick);
                others = [.. r.Occupants.Values.OfType<Conn>()];
            }
            foreach (var o in others) o.Send(OccupantPresence(name, nick, o.Jid, self: false, gone: true));
            conn.Send(OccupantPresence(name, nick, conn.Jid, self: true, gone: true));
            return;
        }

        List<string> already;
        List<Conn> told;
        Room room;
        bool joining;
        lock (_gate)
        {
            if (!_rooms.TryGetValue(name, out room!)) return;
            var held = room.Occupants.TryGetValue(nick, out var holder);
            if (held && holder != conn)
            {
                conn.Send(new XElement(C + "presence", new XAttribute("from", to), new XAttribute("to", conn.Jid), new XAttribute("type", "error"),
                    new XElement(C + "error", new XAttribute("type", "cancel"), new XElement(Stanzas + "conflict"))));
                return;
            }
            joining = !held;
            already = joining ? [.. room.Occupants.Keys] : [];
            told = joining ? [.. room.Occupants.Values.OfType<Conn>()] : [];
            room.Occupants[nick] = conn;
        }
        foreach (var n in already) conn.Send(OccupantPresence(name, n, conn.Jid, self: false));
        foreach (var o in told) o.Send(OccupantPresence(name, nick, o.Jid, self: false));
        conn.Send(OccupantPresence(name, nick, conn.Jid, self: true));
        if (joining)
            conn.Send(new XElement(C + "message", new XAttribute("from", RoomJid(name)), new XAttribute("to", conn.Jid), new XAttribute("type", "groupchat"),
                new XAttribute("id", "subject-" + name), new XElement(C + "subject", room.Subject)));
    }

    private static XElement OccupantPresence(string room, string nick, string to, bool self, bool gone = false) =>
        new(C + "presence", new XAttribute("from", $"{RoomJid(room)}/{nick}"), new XAttribute("to", to), gone ? new XAttribute("type", "unavailable") : null,
            new XElement(MucUser + "x",
                new XElement(MucUser + "item", new XAttribute("affiliation", "member"), new XAttribute("role", gone ? "none" : "participant")),
                self ? new XElement(MucUser + "status", new XAttribute("code", "110")) : null));

    /// <summary>A person's presence to their contacts who are on, and to their other connections.</summary>
    private void Broadcast(Conn from, XElement presence)
    {
        List<Conn> to;
        lock (_gate)
            to = [.. _conns.Where(c => c.Bound && c != from && (c.User == from.User
                || (Contacts.GetValueOrDefault(c.User) ?? []).Any(x => x.Jid == $"{from.User}@{Domain}")))];
        foreach (var c in to)
        {
            var copy = new XElement(presence);
            copy.SetAttributeValue("from", from.Jid);
            copy.SetAttributeValue("to", c.Jid);
            c.Send(copy);
        }
    }

    private void Message(Conn conn, XElement message)
    {
        Received.Enqueue(message);
        var to = XmppAddress.Parse((string?)message.Attribute("to"));
        var type = (string?)message.Attribute("type");

        if (type == "groupchat" && to.Domain == RoomService)
        {
            List<Conn> there;
            string? nick;
            lock (_gate)
            {
                if (!_rooms.TryGetValue(to.Local, out var room)) return;
                nick = room.Occupants.FirstOrDefault(o => o.Value == conn).Key;
                there = [.. room.Occupants.Values.OfType<Conn>()];
            }
            if (nick is null) return;
            foreach (var c in there)
            {
                var copy = new XElement(message);
                copy.SetAttributeValue("from", $"{RoomJid(to.Local)}/{nick}");
                copy.SetAttributeValue("to", c.Jid);
                c.Send(copy);
            }
            return;
        }

        if (to.Domain == Domain && to.Local.Length > 0)
            foreach (var c in ConnsOf(to.Local))
            {
                var copy = new XElement(message);
                copy.SetAttributeValue("from", conn.Jid);
                copy.SetAttributeValue("to", c.Jid);
                c.Send(copy);
            }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        List<Conn> conns;
        List<Thread> threads;
        lock (_gate) { conns = [.. _conns]; threads = [.. _threads]; }
        foreach (var c in conns) c.Close();
        try { await _accepting.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { /* stopping */ }
        foreach (var t in threads) t.Join(TimeSpan.FromSeconds(5));
        _cert.Dispose();
        _stop.Dispose();
    }

    private sealed record Room(string Name, string Subject)
    {
        public Dictionary<string, Conn?> Occupants { get; } = [];
    }

    private sealed class Conn(SslStream stream)
    {
        private readonly object _write = new();
        public SslStream Stream { get; } = stream;
        public string User { get; set; } = "";
        public string Jid { get; set; } = "";
        public bool Bound { get; set; }
        public bool Available { get; set; }

        public void Send(XElement stanza) => Send(stanza.ToString(SaveOptions.DisableFormatting));

        public void Send(string xml)
        {
            try { lock (_write) { Stream.Write(Encoding.UTF8.GetBytes(xml)); Stream.Flush(); } }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { /* gone: its reader ends it */ }
        }

        public void Close() { try { Stream.Dispose(); } catch (Exception) { /* already */ } }
    }
}
