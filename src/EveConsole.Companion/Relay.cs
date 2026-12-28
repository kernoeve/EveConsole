using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net;
using System.Net.WebSockets;

namespace EveConsole.Companion;

/// <summary>
/// The way to an EVE Console when its phone is somewhere else: a server both of them connect to, which passes on what they send.
///
/// <para>⚠️ It carries the same TLS connection the two have at home, to the key from the code on the PC's screen. The server in between
/// can neither read it nor stand in for either.</para>
/// </summary>
/// <param name="Address">That server's, ending in a slash.</param>
/// <param name="Word">What lets this phone, and no stranger, get as far as knocking at the PC. It opens nothing there.</param>
public sealed record AwayWay(string Address, string Word);

/// <summary>A WebSocket of which several write and one reads.</summary>
public sealed class RelayLine(WebSocket socket) : IDisposable
{
    /// <summary>The largest message the server takes.</summary>
    internal const int MostMessage = 64 * 1024;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly byte[] _buffer = new byte[MostMessage];

    public WebSocketCloseStatus? Why => socket.CloseStatus;

    /// <summary>⚠️ Only the wait for its turn can be called off: stopping a WebSocket half way through a message ends all of it.</summary>
    public async Task SendAsync(ReadOnlyMemory<byte> message, bool text, CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try { await socket.SendAsync(message, text ? WebSocketMessageType.Text : WebSocketMessageType.Binary, true, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or ObjectDisposedException) { throw new IOException(ex.Message, ex); }
        finally { _turn.Release(); }
    }

    /// <summary>The next message, good until the one after it is asked for; null when there will be no more.</summary>
    public async Task<(ReadOnlyMemory<byte> Message, bool IsText)?> ReadAsync(CancellationToken ct)
    {
        try
        {
            var length = 0;
            while (true)
            {
                var got = await socket.ReceiveAsync(_buffer.AsMemory(length), ct).ConfigureAwait(false);
                if (got.MessageType == WebSocketMessageType.Close) return null;
                length += got.Count;
                if (got.EndOfMessage) return (_buffer.AsMemory(0, length), got.MessageType == WebSocketMessageType.Text);
                if (length == _buffer.Length) return null;   // Longer than the server would let through.
            }
        }
        catch (WebSocketException) { return null; }
    }

    public void Dispose() => socket.Dispose();   // The turn stays: somebody may be waiting for it, and finds the socket gone.
}

/// <summary>
/// One connection between a phone and its EVE Console, in pieces through a server. Each end has one.
///
/// <para>⚠️ Neither the server nor a WebSocket says when the other end is slow, so the two do: no more than <see cref="Window"/> is ever on its
/// way, and each says how much of it was taken. Without that a picture sent to a phone in a tunnel would pile up in the server.</para>
/// </summary>
/// <param name="send">Passes a piece on.</param>
/// <param name="ended">This end is done with it.</param>
public sealed class RelayStream(Func<ReadOnlyMemory<byte>, CancellationToken, Task> send, Action ended) : Stream
{
    private const byte Data = 0, Taken = 1;
    internal const int Window = 256 * 1024;
    private const int Piece = 16 * 1024;

    private readonly Pipe _in = new(new PipeOptions(pauseWriterThreshold: 0, useSynchronizationContext: false));
    private readonly Lock _gate = new();
    private int _room = Window, _held, _untold;
    private bool _isOver;
    private TaskCompletionSource? _more;

    /// <summary>A piece from the other end. False when it is not one, and the connection is then no good.</summary>
    public bool Hear(ReadOnlySpan<byte> piece)
    {
        if (piece.Length == 0) return false;
        if (piece[0] == Taken)
        {
            if (piece.Length != 5) return false;
            var taken = BinaryPrimitives.ReadInt32BigEndian(piece[1..]);
            TaskCompletionSource? more;
            lock (_gate)
            {
                if (taken <= 0 || taken > Window - _room) return false;
                _room += taken;
                (more, _more) = (_more, null);
            }
            more?.TrySetResult();
            return true;
        }
        if (piece[0] != Data) return true;   // Something a later version says.
        var data = piece[1..];
        lock (_gate)
        {
            if (_isOver) return true;
            if (_held + data.Length > Window) return false;
            _held += data.Length;
            data.CopyTo(_in.Writer.GetSpan(data.Length));
            _in.Writer.Advance(data.Length);
            // Never waits: it has no limit of its own, which is what the window is for.
            _ = _in.Writer.FlushAsync(CancellationToken.None).AsTask();
        }
        return true;
    }

    /// <summary>There will be no more, and nothing said is heard.</summary>
    public void End()
    {
        TaskCompletionSource? more;
        lock (_gate)
        {
            if (_isOver) return;
            _isOver = true;
            _in.Writer.Complete();
            (more, _more) = (_more, null);
        }
        more?.TrySetResult();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await _in.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var most = (int)Math.Min(buffer.Length, read.Buffer.Length);
        var taken = read.Buffer.Slice(0, most);
        var at = 0;
        foreach (var part in taken)
        {
            part.CopyTo(buffer[at..]);
            at += part.Length;
        }
        _in.Reader.AdvanceTo(taken.End);
        if (most == 0) return 0;

        int tell = 0;
        lock (_gate)
        {
            _held   -= most;
            _untold += most;
            if (_untold >= Window / 4 && !_isOver) (tell, _untold) = (_untold, 0);
        }
        if (tell > 0)
        {
            var said = new byte[5];
            said[0] = Taken;
            BinaryPrimitives.WriteInt32BigEndian(said.AsSpan(1), tell);
            // What was read is the reader's, whether or not this gets there.
            try { await send(said, CancellationToken.None).ConfigureAwait(false); }
            catch (IOException) { End(); }
        }
        return most;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (buffer.Length > 0)
        {
            int now;
            Task? wait = null;
            lock (_gate)
            {
                if (_isOver) throw new IOException("The other end is gone.");
                now = Math.Min(Math.Min(buffer.Length, Piece), _room);
                if (now == 0) wait = (_more ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                else _room -= now;
            }
            if (wait is not null) { await wait.WaitAsync(cancellationToken).ConfigureAwait(false); continue; }

            var piece = new byte[now + 1];
            piece[0] = Data;
            buffer[..now].CopyTo(piece.AsMemory(1));
            await send(piece, cancellationToken).ConfigureAwait(false);
            buffer = buffer[now..];
        }
    }

    private int _isLeft;
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _isLeft, 1) == 0)
        {
            End();
            ended();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override void Flush() { /* NOSONAR - everything written is on its way */ }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count, default).GetAwaiter().GetResult();
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>The phone's end of the way through a server.</summary>
internal static class RelayPhone
{
    /// <summary>A connection as far as the EVE Console with that key, which has yet to prove that it is the one.</summary>
    public static async Task<Stream> ConnectAsync(AwayWay way, string key, CancellationToken ct)
    {
        var address = new UriBuilder(new Uri(new Uri(way.Address), $"v1/relay/{key}"));
        address.Scheme = address.Scheme == Uri.UriSchemeHttp ? Uri.UriSchemeWs : Uri.UriSchemeWss;
        var socket = new ClientWebSocket();
        try
        {
            // ⚠️ In a header: addresses are what gets written down on the way.
            socket.Options.SetRequestHeader("Authorization", "Bearer " + way.Word);
            // Each wakes the phone's radio, so no oftener than keeps the connection from being given up on.
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(80);
            socket.Options.KeepAliveTimeout  = TimeSpan.FromSeconds(30);
            await socket.ConnectAsync(address.Uri, ct).ConfigureAwait(false);
        }
        catch (WebSocketException ex) { socket.Dispose(); throw new IOException(ex.Message, ex); }
        catch { socket.Dispose(); throw; }

        var line = new RelayLine(socket);
        var stop = new CancellationTokenSource();   // Never disposed: the stream may be let go of after the pump has ended, and it holds nothing.
        var stream = new RelayStream((piece, wait) => line.SendAsync(piece, text: false, wait), stop.Cancel);
        _ = PumpAsync();
        return stream;

        async Task PumpAsync()
        {
            try { while (await line.ReadAsync(stop.Token).ConfigureAwait(false) is { } heard) if (heard.IsText || !stream.Hear(heard.Message.Span)) break; }
            catch (OperationCanceledException) { /* NOSONAR - done with it */ }
            finally
            {
                stream.End();
                line.Dispose();
            }
        }
    }
}
