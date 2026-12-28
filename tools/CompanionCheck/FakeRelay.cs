using System.Buffers.Binary;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EveConsole.Companion;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>
/// The server that phones and their EVE Console meet at, as eveconsole-services' src/relay.ts has it. ⚠️ With somebody at it who listens to all
/// of it, and may change it: what they get out of it is what these checks are about.
/// </summary>
internal sealed class FakeRelay : IAsyncDisposable
{
    public const string Key = "example-key";

    private sealed record Phone(uint Number, string Who, RelayLine Line, WebSocket Socket);

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<uint, Phone> _phones = new();
    private (WebSocket Socket, RelayLine Line)? _host;
    private uint _last;

    public int Port { get; } = PhoneChecks.FreePort();
    public string Address => $"http://127.0.0.1:{Port}/";
    public string Room { get; private set; } = "";
    public HashSet<string> Known { get; private set; } = [];
    public bool IsHosted => _host is not null;
    public int Hosts { get; private set; }
    public int Refused { get; private set; }
    public int Open => _phones.Count;
    /// <summary>Everything that went through, as whoever runs it could keep it.</summary>
    public MemoryStream Overheard { get; } = new();
    /// <summary>Phones do not reach it either: one that has just lost its Wi-Fi has nothing at all for a moment.</summary>
    public bool IsOutOfReach { get; set; }
    /// <summary>Puts one wrong byte in what a phone is sent from now on.</summary>
    public bool Meddles { get; set; }
    /// <summary>Answers phones itself, with a key of its own.</summary>
    public Func<Stream, Task>? Pretends { get; set; }
    /// <summary>What an EVE Console is told instead of being let in.</summary>
    public int? Refuses { get; set; }

    private FakeRelay()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, Port));
        _app = builder.Build();
        _app.UseWebSockets();
        _app.MapGet("/v1/relay", HostAsync);
        _app.MapGet("/v1/relay/{room}", PhoneAsync);
    }

    public static async Task<FakeRelay> StartAsync()
    {
        var relay = new FakeRelay();
        await relay._app.StartAsync();
        return relay;
    }

    public async ValueTask DisposeAsync()
    {
        HangUp(1001);
        using var soon = new CancellationTokenSource(500);
        try { await _app.StopAsync(soon.Token); } catch (OperationCanceledException) { /* the check is over */ }
        await _app.DisposeAsync();
    }

    /// <summary>Ends the EVE Console's connection, and with it every phone's.</summary>
    public void HangUp(int code)
    {
        _ = _host?.Socket.CloseOutputAsync((WebSocketCloseStatus)code, "", CancellationToken.None);
        _host = null;
        foreach (var phone in _phones.Values) _ = phone.Socket.CloseOutputAsync((WebSocketCloseStatus)4004, "", CancellationToken.None);
        _phones.Clear();
    }

    private async Task HostAsync(HttpContext http)
    {
        var h = http.Request.Headers;
        if (Refuses is { } code) { http.Response.StatusCode = code; Refused++; return; }
        if (h.Authorization != "Bearer " + Key) { http.Response.StatusCode = 401; Refused++; return; }
        var key = Base64Url.DecodeFromChars(h["X-Relay-Key"].ToString());
        var room = CompanionClient.KeyOf(key);
        using var ec = ECDsa.Create();
        ec.ImportSubjectPublicKeyInfo(key, out _);
        if (!ec.VerifyData(Encoding.UTF8.GetBytes($"eveconsole-relay\n127.0.0.1\n{room}\n{h["X-Relay-Time"]}"), Base64Url.DecodeFromChars(h["X-Relay-Signature"].ToString()), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
            || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(h["X-Relay-Time"].ToString())) > 300) { http.Response.StatusCode = 400; Refused++; return; }

        HangUp(4002);
        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        var line = new RelayLine(socket);
        (Room, Known, _host) = (room, [.. h["X-Relay-Phones"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries)], (socket, line));
        Hosts++;
        while (await line.ReadAsync(CancellationToken.None) is var heard && heard is { } m)
        {
            if (m.IsText)
            {
                using var said = JsonDocument.Parse(m.Message);
                if (said.RootElement.TryGetProperty("close", out var close) && _phones.TryRemove(close.GetUInt32(), out var gone)) _ = gone.Socket.CloseOutputAsync((WebSocketCloseStatus)4004, "", CancellationToken.None);
                if (said.RootElement.TryGetProperty("phones", out var phones))
                {
                    Known = [.. phones.EnumerateArray().Select(p => p.GetString()!)];
                    foreach (var phone in _phones.Values.Where(p => !Known.Contains(p.Who)))
                        if (_phones.TryRemove(phone.Number, out _)) _ = phone.Socket.CloseOutputAsync((WebSocketCloseStatus)4004, "", CancellationToken.None);
                }
                continue;
            }
            Keep(m.Message[4..]);
            if (!_phones.TryGetValue(BinaryPrimitives.ReadUInt32BigEndian(m.Message.Span), out var to)) continue;
            var piece = m.Message[4..].ToArray();
            if (Meddles && piece.Length > 20) piece[^5] ^= 1;
            try { await to.Line.SendAsync(piece, text: false); } catch (IOException) { /* it left */ }
        }
        if (_host?.Socket == socket) HangUp(1001);
    }

    private void Keep(ReadOnlyMemory<byte> piece) { lock (Overheard) Overheard.Write(piece.Span); }

    private async Task PhoneAsync(HttpContext http)
    {
        if (IsOutOfReach) { http.Response.StatusCode = 503; return; }
        var word = http.Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.Ordinal);
        var who  = Base64Url.EncodeToString(SHA256.HashData(Base64Url.DecodeFromChars(word)).AsSpan(0, 16));
        if (Pretends is null && (_host is null || http.Request.RouteValues["room"] as string != Room)) { http.Response.StatusCode = 404; Refused++; return; }
        if (Pretends is null && !Known.Contains(who)) { http.Response.StatusCode = 403; Refused++; return; }
        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        var line = new RelayLine(socket);
        if (Pretends is { } pretend)
        {
            var stream = new RelayStream((piece, ct) => line.SendAsync(piece, text: false, ct), () => { });
            var talking = pretend(stream);
            while (await line.ReadAsync(CancellationToken.None) is { } heard) stream.Hear(heard.Message.Span);
            stream.End();
            await talking;
            return;
        }
        var phone = new Phone(Interlocked.Increment(ref _last), who, line, socket);
        _phones[phone.Number] = phone;
        await SayAsync($"{{\"open\":{phone.Number},\"who\":\"{who}\"}}");
        while (await line.ReadAsync(CancellationToken.None) is { } m)
        {
            Keep(m.Message);
            var framed = new byte[m.Message.Length + 4];
            BinaryPrimitives.WriteUInt32BigEndian(framed, phone.Number);
            m.Message.CopyTo(framed.AsMemory(4));
            if (_host is { } host) try { await host.Line.SendAsync(framed, text: false); } catch (IOException) { /* it left */ }
        }
        if (_phones.TryRemove(phone.Number, out _)) await SayAsync($"{{\"closed\":{phone.Number}}}");
    }

    private async Task SayAsync(string text)
    {
        if (_host is { } host) try { await host.Line.SendAsync(Encoding.UTF8.GetBytes(text), text: true); } catch (IOException) { /* it left */ }
    }
}
