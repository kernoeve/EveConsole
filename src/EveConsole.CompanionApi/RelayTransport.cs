using System.IO.Pipelines;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.AspNetCore.Connections;

namespace EveConsole.Companion;

/// <summary>Where the web server is told to listen for phones that come through another server. Nothing listens on the network for them.</summary>
internal sealed class RelayEndPoint : EndPoint
{
    public override string ToString() => "relay";
}

/// <summary>Hands the web server the connections that come through a server, as if they had come from the network.</summary>
internal sealed class RelayTransport : IConnectionListenerFactory, IConnectionListenerFactorySelector, IConnectionListener
{
    private readonly Channel<ConnectionContext> _coming = Channel.CreateUnbounded<ConnectionContext>();

    public EndPoint EndPoint { get; } = new RelayEndPoint();
    public bool CanBind(EndPoint endpoint) => endpoint is RelayEndPoint;
    public ValueTask<IConnectionListener> BindAsync(EndPoint endpoint, CancellationToken cancellationToken = default) => ValueTask.FromResult<IConnectionListener>(this);

    /// <param name="who">What the server knows the phone by.</param>
    public void Take(Stream stream, string who)
    {
        var connection = new RelayConnection(stream, AddressOf(who));
        if (!_coming.Writer.TryWrite(connection)) connection.Abort(new ConnectionAbortedException());
    }

    /// <summary>⚠️ Everything that is counted by address is counted by phone here: the server's own address would be one for them all.</summary>
    internal static IPAddress AddressOf(string who)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(who))[..16];
        bytes[0] = 0xfd;   // One of those that belong to nobody on the internet.
        return new IPAddress(bytes);
    }

    public async ValueTask<ConnectionContext?> AcceptAsync(CancellationToken cancellationToken = default)
    {
        try { return await _coming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false); }
        catch (ChannelClosedException) { return null; }
    }

    public ValueTask UnbindAsync(CancellationToken cancellationToken = default)
    {
        _coming.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => UnbindAsync();

    private sealed class RelayConnection : DefaultConnectionContext
    {
        private readonly Stream _stream;

        public RelayConnection(Stream stream, IPAddress from) : base(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)))
        {
            _stream        = stream;
            Transport      = new Both(PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true)), PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true)));
            RemoteEndPoint = new IPEndPoint(from, 0);
        }

        public override void Abort(ConnectionAbortedException abortReason)
        {
            _stream.Dispose();
            base.Abort(abortReason);
        }

        public override async ValueTask DisposeAsync()
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        private sealed record Both(PipeReader Input, PipeWriter Output) : IDuplexPipe;
    }
}
