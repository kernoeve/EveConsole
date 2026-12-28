using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using EveConsole.Services;
using EveConsole.Services.Online;
using Microsoft.Extensions.Hosting;

namespace EveConsole.Companion;

/// <summary>
/// Answers phones that are somewhere else: connects to the server they come through, and gives each of their connections to the same
/// web server that answers them at home.
///
/// <para>⚠️ Belongs to whichever process does the background work, and to no other. Two of one database would take the phones from each
/// other for as long as both ran.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public sealed class CompanionRelay(CompanionServer server, CompanionAway away, CompanionIdentity identity, CompanionDevices devices, OnlineServers servers, AppErrorLogger errors)
{
    /// <summary>As the server has them. Another of this EVE Console's processes connected; signed out or not let in any more; the day is used up.</summary>
    private const int Replaced = 4002, NotAllowed = 4003, UsedUp = 4005;
    /// <summary>What a server is told of at most.</summary>
    private const int MostPhones = 40;

    /// <summary>How often a phone let in or taken off the list on another PC is looked for.</summary>
    internal TimeSpan Look { get; init; } = TimeSpan.FromSeconds(15);
    internal TimeSpan FirstWait { get; init; } = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(2), LongWait = TimeSpan.FromMinutes(10), LongestDark = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private AwayState _state = AwayState.Off;
    private DateTimeOffset _saidAt;

    public void Start()
    {
        if (_stop is not null) return;
        _stop = new CancellationTokenSource();
        away.Changed     += Wake;
        identity.Renewed += Wake;
        servers.Changed  += Wake;   // Somebody signed in.
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    public async Task StopAsync()
    {
        if (_stop is null) return;
        away.Changed     -= Wake;
        identity.Renewed -= Wake;
        servers.Changed  -= Wake;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stop.Dispose();
        _stop = null;
    }

    private void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* NOSONAR - already told to look */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            var wait = Look;
            try
            {
                if (await away.ServerAsync(ct).ConfigureAwait(false) is not { } address)
                {
                    // Nothing to say: that it is off is known without being told.
                    (_state, failures) = (AwayState.Off, 0);
                }
                else
                {
                    var (state, wasConnected) = await ServeAsync(address, ct).ConfigureAwait(false);
                    if (wasConnected) failures = 0;
                    if (state is not { } ended) wait = TimeSpan.Zero;   // Something was changed.
                    else
                    {
                        await SayAsync(ended).ConfigureAwait(false);
                        wait = ended switch
                        {
                            AwayState.Unreachable or AwayState.Connecting => Longer(failures++),
                            AwayState.NotSignedIn => LongestDark,
                            AwayState.NotAllowed => LongestWait,   // Signed out on another PC, and perhaps in again.
                            _ => LongWait,
                        };
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                errors.Log(nameof(CompanionRelay), "answering phones that are elsewhere", ex);
                wait = LongestWait;
            }

            if (wait == TimeSpan.Zero) continue;
            try { await _wake.WaitAsync(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>⚠️ Not all at one moment after the server was away: everybody's EVE Console noticed at once.</summary>
    private TimeSpan Longer(int failures) =>
        TimeSpan.FromSeconds(Math.Min(LongestWait.TotalSeconds, FirstWait.TotalSeconds * Math.Pow(2, Math.Min(failures, 10))) * (0.75 + Random.Shared.NextDouble() / 2));

    private async Task SayAsync(AwayState state)
    {
        if (state == _state && AppClock.UtcNow - _saidAt < CompanionAway.SayEvery) return;
        (_state, _saidAt) = (state, AppClock.UtcNow);
        try { await away.SayAsync(state).ConfigureAwait(false); }
        catch (Exception ex) { errors.Log(nameof(CompanionRelay), "say how it goes", ex); }
    }

    // ── One connection to the server ─────────────────────────────────────────

    /// <summary>Until it ends. How it ended, or null when it is to be begun again at once; and whether it was there at all.</summary>
    private async Task<(AwayState? State, bool WasConnected)> ServeAsync(string address, CancellationToken ct)
    {
        if ((await servers.AllAsync(ct).ConfigureAwait(false)).FirstOrDefault(s => s.Server.Address == address) is not { } through) return (AwayState.NotSignedIn, false);

        var known = await PhonesAsync(ct).ConfigureAwait(false);
        WebSocket? socket;
        await SayAsync(AwayState.Connecting).ConfigureAwait(false);
        try { socket = await through.Online.ConnectAsync("v1/relay", await SignedAsync(through.Server, known, ct).ConfigureAwait(false), ct).ConfigureAwait(false); }
        catch (OnlineRefusedException ex)
        {
            return (ex.Status switch
            {
                HttpStatusCode.Unauthorized => AwayState.NotSignedIn,
                HttpStatusCode.Forbidden => AwayState.NotAllowed,
                HttpStatusCode.NotFound => AwayState.NotOffered,
                HttpStatusCode.TooManyRequests => AwayState.UsedUp,
                HttpStatusCode.BadRequest => AwayState.WrongClock,
                _ => AwayState.Unreachable,
            }, false);
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException) { return (AwayState.Unreachable, false); }
        if (socket is null) return (AwayState.NotSignedIn, false);

        using var line = new RelayLine(socket);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var transport = new RelayTransport();
        var host = await server.BuildAwayAsync(transport, ct).ConfigureAwait(false);
        var pump = Task.CompletedTask;
        try
        {
            await host.StartAsync(ct).ConfigureAwait(false);
            await SayAsync(AwayState.Connected).ConfigureAwait(false);
            pump = PumpAsync(line, transport, stop.Token);
            var isChanged = await WatchAsync(address, known, line, pump, stop.Token).ConfigureAwait(false);
            if (isChanged) return (null, true);
            await pump.ConfigureAwait(false);
            return ((int?)line.Why switch { NotAllowed => AwayState.NotAllowed, UsedUp => AwayState.UsedUp, Replaced => AwayState.Unknown, _ => AwayState.Unreachable }, true);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await host.StopAsync(soon.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* NOSONAR - cut off, as the connection it came over was */ }
            if (host is IAsyncDisposable later) await later.DisposeAsync().ConfigureAwait(false); else host.Dispose();
            // Before the line goes. How it ended is said above; here it was only told to.
            await Task.WhenAny(pump, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None)).ConfigureAwait(false);
            _ = pump.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
    }

    private async Task<IReadOnlyList<string>> PhonesAsync(CancellationToken ct) =>
        await away.HashesAsync((await devices.ListAsync(ct).ConfigureAwait(false)).OrderByDescending(d => d.LastSeenAt).Take(MostPhones).Select(d => d.Id).Order(StringComparer.Ordinal), ct).ConfigureAwait(false);

    private async Task<Dictionary<string, string>> SignedAsync(OnlineServer to, IReadOnlyList<string> phones, CancellationToken ct)
    {
        var key  = await identity.PublicKeyAsync(ct).ConfigureAwait(false);
        var time = AppClock.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        // ⚠️ With whose server it is for: one could otherwise hand it on to another, and take the phones' place there.
        var sign = Encoding.UTF8.GetBytes(string.Join('\n', "eveconsole-relay", new Uri(to.Address).Host, CompanionClient.KeyOf(key), time));
        return new()
        {
            ["X-Relay-Key"]       = System.Buffers.Text.Base64Url.EncodeToString(key),
            ["X-Relay-Time"]      = time,
            ["X-Relay-Signature"] = System.Buffers.Text.Base64Url.EncodeToString(await identity.SignAsync(sign, ct).ConfigureAwait(false)),
            ["X-Relay-Phones"]    = string.Join(',', phones),
        };
    }

    /// <summary>Tells the server of phones let in and taken off the list, until the connection ends. True when it is to be made again, because what it was made with has changed.</summary>
    private async Task<bool> WatchAsync(string address, IReadOnlyList<string> known, RelayLine line, Task pump, CancellationToken ct)
    {
        while (true)
        {
            var woken = _wake.WaitAsync(Look, ct);
            if (await Task.WhenAny(pump, woken).ConfigureAwait(false) == pump)
            {
                _ = woken.ContinueWith(t => { if (t is { IsCompletedSuccessfully: true, Result: true }) Wake(); }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                return false;
            }
            var isWoken = await woken.ConfigureAwait(false);
            // The key phones know it by may be another now, or the server's sign-in.
            if (isWoken || await away.ServerAsync(ct).ConfigureAwait(false) != address) return true;

            await SayAsync(AwayState.Connected).ConfigureAwait(false);
            var now = await PhonesAsync(ct).ConfigureAwait(false);
            if (now.SequenceEqual(known)) continue;
            known = now;
            try { await line.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { phones = now }), text: true, ct).ConfigureAwait(false); }
            catch (IOException) { /* NOSONAR - the pump says that it has ended */ }
        }
    }

    private sealed record Order(uint? Open, string? Who, uint? Closed);

    private async Task PumpAsync(RelayLine line, RelayTransport transport, CancellationToken ct)
    {
        var open = new ConcurrentDictionary<uint, RelayStream>();
        try
        {
            while (await line.ReadAsync(ct).ConfigureAwait(false) is { } heard)
            {
                if (heard.IsText) Obey(heard.Message.Span);
                else if (heard.Message.Length > 4 && open.TryGetValue(BinaryPrimitives.ReadUInt32BigEndian(heard.Message.Span), out var stream) && !stream.Hear(heard.Message.Span[4..]))
                    await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* NOSONAR - done with it */ }
        finally { foreach (var stream in open.Values) stream.End(); }

        void Obey(ReadOnlySpan<byte> text)
        {
            Order? said;
            try { said = JsonSerializer.Deserialize<Order>(text, JsonSerializerOptions.Web); }
            catch (JsonException) { return; }   // NOSONAR - something a later server says
            if (said is { Open: { } number, Who: { } who })
            {
                var stream = new RelayStream((piece, wait) => SendAsync(number, piece, wait), () => _ = LeaveAsync(number));
                open[number] = stream;
                transport.Take(stream, who);
            }
            else if (said?.Closed is { } closed && open.TryRemove(closed, out var gone)) gone.End();
        }

        Task SendAsync(uint number, ReadOnlyMemory<byte> piece, CancellationToken wait)
        {
            var framed = new byte[piece.Length + 4];
            BinaryPrimitives.WriteUInt32BigEndian(framed, number);
            piece.CopyTo(framed.AsMemory(4));
            return line.SendAsync(framed, text: false, wait);
        }

        async Task LeaveAsync(uint number)
        {
            if (!open.TryRemove(number, out _)) return;   // It was the phone that left.
            try { await line.SendAsync(Encoding.UTF8.GetBytes($"{{\"close\":{number.ToString(CultureInfo.InvariantCulture)}}}"), text: true, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { /* NOSONAR - then everything is closed */ }
        }
    }
}
