using System.Net;
using System.Net.Sockets;
using System.Text;

// Shared with UiCheck, which links this file to put Group Chat on an IRC server.

/// <summary>
/// An IRC server in this process, scripted: logs in with CAP and SASL, answers JOIN with names and a history batch,
/// echoes messages back with ids and times, and passes on whatever a check pushes.
/// </summary>
sealed class FakeIrc : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private StreamWriter? _out;
    private TcpClient? _client;
    private int _msgid;

    public int Port { get; }
    public List<string> Got { get; } = [];
    public bool RefuseSasl { get; init; }
    public bool NoCaps { get; init; }
    public HashSet<string> Taken { get; init; } = [];

    /// <summary>Where each conversation was read up to, as MARKREAD set it.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, string> ReadMarks { get; } = new();

    /// <summary>The first connection is told ERROR while logging in, as a server throttling a quick reconnect does.</summary>
    public bool ErrorOnFirstLogin { get; init; }

    /// <summary>The first CAP REQ is refused whole, as a server that dislikes one capability in it does.</summary>
    public bool NakFirstRequest { get; init; }

    /// <summary>Never answers this client's PING: a connection that died without a word.</summary>
    public bool Silent { get; set; }

    /// <summary>More offered at CAP LS, as "sts=port=6697".</summary>
    public string ExtraCaps { get; init; } = "";

    /// <summary>More said in the 005 line, as "draft/FILEHOST=https://...".</summary>
    public string ExtraSupport { get; init; } = "";

    /// <summary>Keeps people's pictures (draft/metadata-2), Bob's being this link.</summary>
    public bool Pictures { get; init; }
    public string BobPicture { get; set; } = "";

    private int _connections;
    private bool _nakked;

    public FakeIrc()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptAsync);
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception) { return; }
            _client = client;
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    public void Push(string line)
    {
        lock (this) { try { _out?.Write(line + "\r\n"); _out?.Flush(); } catch (IOException) { } catch (ObjectDisposedException) { } }
    }

    /// <summary>The connection goes, as a network failing would take it.</summary>
    public void Drop() { try { _client?.Client.Shutdown(SocketShutdown.Both); _client?.Dispose(); } catch (Exception) { } }

    private async Task ServeAsync(TcpClient client)
    {
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n" };
        lock (this) _out = writer;
        var connection = Interlocked.Increment(ref _connections);
        string nick = "", user = "";
        bool capping = false, welcomed = false, echo = false;

        void Send(string line) => Push(line);
        void Welcome()
        {
            if (welcomed || nick.Length == 0 || user.Length == 0 || capping) return;
            welcomed = true;
            Send($":fake.server 001 {nick} :Welcome");
            Send($":fake.server 004 {nick} fake.server ergo-2.19.1 iow beIiklmnst beIklov");
            // Logged in to an account, as a certificate would: what read markers are kept under.
            if (!NoCaps) Send($":fake.server 900 {nick} {nick}!u@h ann :You are now logged in as ann");
            Send($":fake.server 005 {nick} PREFIX=(ov)@+ CHANTYPES=# CASEMAPPING=rfc1459 NETWORK=Fake CHATHISTORY=100 MONITOR=10 CHANMODES=beI,k,l,imnst{(ExtraSupport.Length > 0 ? " " + ExtraSupport : "")} :are supported");
            Send($":fake.server 376 {nick} :End of MOTD");
        }

        while (true)
        {
            string? line;
            try { line = await reader.ReadLineAsync(); }
            catch (Exception) { return; }
            if (line is null) return;
            lock (Got) Got.Add(line);
            var m = EveConsole.Services.Irc.IrcMessage.Parse(line);
            if (m is null) continue;

            switch (m.Command)
            {
                case "CAP" when m[0] == "LS":
                    if (NoCaps) { Send($":fake.server 421 * CAP :Unknown command"); break; }
                    capping = true;
                    Send(":fake.server CAP * LS * :server-time message-tags echo-message batch");
                    Send(":fake.server CAP * LS :sasl=PLAIN draft/chathistory multi-prefix away-notify draft/message-redaction draft/read-marker draft/multiline=max-bytes=4096,max-lines=100"
                         + (Pictures ? " draft/metadata-2=before-connect,max-subs=100,max-keys=100" : "") + (ExtraCaps.Length > 0 ? " " + ExtraCaps : ""));
                    break;
                case "CAP" when m[0] == "REQ":
                    if (NakFirstRequest && !_nakked) { _nakked = true; Send($":fake.server CAP * NAK :{m.Last}"); break; }
                    echo = echo || m.Last.Contains("echo-message");
                    Send($":fake.server CAP * ACK :{m.Last}");
                    break;
                case "CAP" when m[0] == "END":
                    capping = false;
                    Welcome();
                    break;
                case "AUTHENTICATE" when m[0] == "PLAIN":
                    Send("AUTHENTICATE +");
                    break;
                case "AUTHENTICATE":
                    if (RefuseSasl) { Send($":fake.server 904 {nick} :SASL authentication failed"); break; }
                    Send($":fake.server 900 {nick} {nick}!u@h ann :You are now logged in as ann");
                    Send($":fake.server 903 {nick} :SASL authentication successful");
                    break;
                case "NICK":
                    if (Taken.Contains(m[0])) { Send($":fake.server 433 * {m[0]} :Nickname is already in use"); break; }
                    nick = m[0];
                    Welcome();
                    break;
                case "USER":
                    if (ErrorOnFirstLogin && connection == 1) { Send("ERROR :Closing Link: throttled, reconnecting too fast"); return; }
                    user = m[0];
                    if (NoCaps) capping = false;
                    Welcome();
                    break;
                case "PING":
                    if (!Silent) Send($":fake.server PONG fake.server :{m.Last}");
                    break;
                case "JOIN":
                    Send($":{nick}!u@h JOIN {m[0]}");
                    if (Pictures && BobPicture.Length > 0)
                    {
                        // As Ergo does: the pictures of who is there, in a batch, before the names.
                        Send($":fake.server BATCH +mj metadata {m[0]}");
                        Send($"@batch=mj :fake.server 761 * Bob avatar * {BobPicture}");
                        Send(":fake.server BATCH -mj");
                    }
                    Send($":fake.server 353 {nick} = {m[0]} :{nick} @+Bob!b@h Carol");
                    Send($":fake.server 366 {nick} {m[0]} :End of NAMES");
                    break;
                case "CHATHISTORY":
                    var target = m[1];
                    if (m[0] == "TARGETS")
                    {
                        Send(":fake.server BATCH +t draft/chathistory-targets");
                        Send("@batch=t :fake.server CHATHISTORY TARGETS Dave 2026-11-08T09:30:00.000Z");
                        Send(":fake.server BATCH -t");
                        break;
                    }
                    if (!target.StartsWith('#'))
                    {
                        Send($":fake.server BATCH +d1 chathistory {target}");
                        Send($"@batch=d1;time=2026-11-08T09:30:00.000Z;msgid=dm1 :{target}!d@h PRIVMSG {nick} :missed while away");
                        Send(":fake.server BATCH -d1");
                        break;
                    }
                    Send($":fake.server BATCH +h1 chathistory {target}");
                    Send($"@batch=h1;time=2026-11-08T09:00:00.000Z :{nick}!u@h JOIN {target}");
                    Send($"@batch=h1;time=2026-11-08T09:00:01.000Z;msgid=old1 :Carol!c@h PRIVMSG {target} :from history");
                    Send($"@batch=h1;time=2026-11-08T09:00:02.000Z :Carol!c@h PART {target}");
                    Send(":fake.server BATCH -h1");
                    break;
                case "LIST":
                    Send($":fake.server 321 {nick} Channel :Users  Name");
                    Send($":fake.server 322 {nick} #ops 4 :Ops chat");
                    Send($":fake.server 322 {nick} #fleet 3 :");
                    Send($":fake.server 323 {nick} :End of /LIST");
                    break;
                case "MODE" when m.Params.Count == 2 && m[1] == "+b":
                    Send($":fake.server 367 {nick} {m[0]} *!*@bad.host Bob!b@h 1700000000");
                    Send($":fake.server 367 {nick} {m[0]} Spammer!*@*");
                    Send($":fake.server 368 {nick} {m[0]} :End of channel ban list");
                    break;
                case "MODE" when m.Params.Count == 1 && m[0].StartsWith('#'):
                    Send($":fake.server 324 {nick} {m[0]} +ntl 25");
                    break;
                case "MODE" when m.Params.Count == 2 && m[1] == "+e":
                    Send($":fake.server 348 {nick} {m[0]} *!*@friend.host Bob!b@h 1700000000");
                    Send($":fake.server 349 {nick} {m[0]} :End of channel exception list");
                    break;
                case "MODE" when m.Params.Count == 2 && m[1] == "+I":
                    Send($":fake.server 347 {nick} {m[0]} :End of channel invite list");
                    break;
                case "REDACT" when m.Params.Count >= 2:
                    Send($":{nick}!u@h REDACT {m[0]} {m[1]}" + (m.Params.Count > 2 ? $" :{m[2]}" : ""));
                    break;
                case "MARKREAD":
                    if (m.Params.Count > 1) ReadMarks[m[0]] = m[1];
                    Send($":fake.server MARKREAD {m[0]} {ReadMarks.GetValueOrDefault(m[0], "*")}");
                    break;
                case "BATCH" when echo && m[0].StartsWith('+'):
                    Send($"@msgid=e{Interlocked.Increment(ref _msgid)};time={DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} :{nick}!u@h BATCH {m[0]} {m[1]} {m[2]}");
                    break;
                case "BATCH" when echo:
                    Send($":fake.server BATCH {m[0]}");
                    break;
                case "PRIVMSG" when echo && m.Tag("batch") is { } inBatch:
                    Send($"@batch={inBatch}{(m.Tag("draft/multiline-concat") is null ? "" : ";draft/multiline-concat")} :{nick}!u@h PRIVMSG {m[0]} :{m.Last}");
                    break;
                case "PRIVMSG" or "NOTICE" when echo:
                    Send($"@msgid=e{Interlocked.Increment(ref _msgid)};time={DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} :{nick}!u@h {m.Command} {m[0]} :{m.Last}");
                    break;
                case "WHOIS" when m[0] == "Bob":
                    Send($":fake.server 311 {nick} Bob b bob.host * :Bob Real");
                    Send($":fake.server 319 {nick} Bob :@#fleet");
                    Send($":fake.server 312 {nick} Bob fake.server :The fake server");
                    Send($":fake.server 301 {nick} Bob :at lunch");
                    Send($":fake.server 330 {nick} Bob bobacct :is logged in as");
                    Send($":fake.server 671 {nick} Bob :is using a secure connection");
                    Send($":fake.server 317 {nick} Bob 300 1700000000 :seconds idle, signon time");
                    Send($":fake.server 318 {nick} Bob :End of /WHOIS list");
                    break;
                case "WHOIS":
                    Send($":fake.server 401 {nick} {m[0]} :No such nick");
                    Send($":fake.server 318 {nick} {m[0]} :End of /WHOIS list");
                    break;
                case "METADATA" when Pictures && m.Params.Count >= 3 && m[1] == "SUB":
                    Send($":fake.server 770 {nick} {m[2]}");
                    break;
                case "METADATA" when Pictures && m.Params.Count >= 3 && m[1] == "SET":
                    Send(m.Params.Count > 3 ? $":fake.server 761 {nick} {nick} avatar * :{m[3]}" : $":fake.server 766 {nick} {nick} avatar :key not set");
                    break;
                case "METADATA" when Pictures && m.Params.Count >= 3 && m[1] == "GET":
                    Send(m[0] == "Bob" && BobPicture.Length > 0 ? $":fake.server 761 {nick} Bob avatar * :{BobPicture}" : $":fake.server 766 {nick} {m[0]} avatar :key not set");
                    break;
                case "QUIT":
                    Send("ERROR :Closing link");
                    return;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        Drop();
    }
}
