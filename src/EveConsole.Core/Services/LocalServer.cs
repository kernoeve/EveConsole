using System.Net.Sockets;
using Microsoft.Extensions.Hosting;

namespace EveConsole.Services;

public enum LocalServerState { Off, Starting, Running, PortTaken, Failed }

/// <summary>
/// A server EVE Console runs on this PC, on a port of its own: brought up, moved and taken down as its settings say,
/// whichever process on this PC changed them.
/// </summary>
public abstract class LocalServer(AppErrorLogger errors) : IDisposable
{
    /// <summary>How often a change made by another process on this PC is looked for.</summary>
    internal TimeSpan Look { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>How long a port that is taken is left before it is tried again.</summary>
    internal TimeSpan Retry { get; init; } = TimeSpan.FromMinutes(1);

    protected AppErrorLogger Errors { get; } = errors;

    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private IHost? _host;
    private int _port;
    private volatile bool _isStale;

    public LocalServerState State { get; private set; }
    /// <summary>Why it failed, in the system's words.</summary>
    public string Problem { get; private set; } = "";
    /// <summary>Raised on whichever thread it changed.</summary>
    public event Action? StateChanged;

    /// <summary>The port it should be on now, or 0 to be off.</summary>
    protected abstract int WantedPort { get; }
    /// <summary>The server for that port, not started.</summary>
    protected abstract Task<IHost> BuildAsync(int port, CancellationToken ct);
    /// <summary>Has <paramref name="wake"/> called whenever its settings are changed from here, or no longer.</summary>
    protected abstract void Listen(Action wake, bool on);

    public void Start()
    {
        if (_stop is not null) return;
        _stop = new CancellationTokenSource();
        Listen(Wake, on: true);
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    public async Task StopAsync()
    {
        if (_stop is null) return;
        Listen(Wake, on: false);
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stop.Dispose();
        _stop = null;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing) return;
        _stop?.Dispose();
        _wake.Dispose();
    }

    /// <summary>Tries again now, where it would have waited: whatever stood in its way may be gone.</summary>
    public void LookAgain() => Wake();

    /// <summary>What it was built with is out of date: down, and up again.</summary>
    protected void BuildAgain()
    {
        _isStale = true;
        Wake();
    }

    private void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* NOSONAR - already told to look */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var wait = Look;
            try { wait = await ApplyAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Errors.Log(GetType().Name, "starting", ex);
                await CloseAsync().ConfigureAwait(false);
                Say(LocalServerState.Failed, ex.Message);
                wait = Retry;
            }

            try { await _wake.WaitAsync(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        await CloseAsync().ConfigureAwait(false);
        Say(LocalServerState.Off);
    }

    /// <summary>Brings the server in line with the settings, and says how long until the next look.</summary>
    private async Task<TimeSpan> ApplyAsync(CancellationToken ct)
    {
        var port = WantedPort;
        if (!_isStale && port == _port && (_host is not null || port == 0)) return Look;

        _isStale = false;
        await CloseAsync().ConfigureAwait(false);
        if (port == 0) { Say(LocalServerState.Off); return Look; }

        Say(LocalServerState.Starting);
        var host = await BuildAsync(port, ct).ConfigureAwait(false);
        try
        {
            await host.StartAsync(ct).ConfigureAwait(false);
        }
        // Quietly: the app and a background service on one PC share the settings, and one of them answering is enough.
        // The inner one is the web server's own AddressInUseException, which has no other mark here.
        catch (IOException ex) when (ex.InnerException is SocketException or InvalidOperationException)
        {
            await DisposeAsync(host).ConfigureAwait(false);
            Say(LocalServerState.PortTaken);
            return Retry;
        }
        catch
        {
            await DisposeAsync(host).ConfigureAwait(false);
            throw;
        }
        _host = host;
        _port = port;
        Say(LocalServerState.Running);
        return Look;
    }

    private async Task CloseAsync()
    {
        var host = _host;
        _host = null;
        _port = 0;
        if (host is null) return;
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await host.StopAsync(soon.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* NOSONAR - a call still under way is cut off, as it would be by the process ending */ }
        await DisposeAsync(host).ConfigureAwait(false);
    }

    private static async ValueTask DisposeAsync(IHost host)
    {
        if (host is IAsyncDisposable later) await later.DisposeAsync().ConfigureAwait(false);
        else host.Dispose();
    }

    private void Say(LocalServerState state, string problem = "")
    {
        if (State == state && Problem == problem) return;
        (State, Problem) = (state, problem);
        StateChanged?.Invoke();
    }

    /// <summary>⚠️ For the web host inside: the app has a lifetime of its own, and the web host's would take Ctrl+C and a
    /// service's stop signal for itself.</summary>
    public sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
