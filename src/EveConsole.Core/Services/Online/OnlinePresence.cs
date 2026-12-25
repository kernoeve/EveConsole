namespace EveConsole.Services.Online;

/// <summary>
/// Tells the online services that EVE Console is running, for as long as this database is signed in
/// to them. Whoever runs the services sees when each character last had it open; nobody else does.
///
/// <para>⚠️ The service says when to call next, and that is kept to: each call costs it a write out
/// of a daily allowance. Only a client with a window calls. A worker with none runs day and night,
/// and would say its owner never sleeps.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "Lives as long as the process.")]
public sealed class OnlinePresence(OnlineServices online, AppErrorLogger errors)
{
    private static readonly TimeSpan Usual  = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Least  = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Most   = TimeSpan.FromHours(6);

    /// <summary>After the window opens, so it never competes with starting up.</summary>
    internal static TimeSpan First { get; set; } = TimeSpan.FromSeconds(30);

    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private readonly SemaphoreSlim _signedIn = new(0, 1);

    public void Start()
    {
        if (_stop is not null || AppRuntime.IsHeadless) return;
        _stop = new CancellationTokenSource();
        online.AccountChanged += Wake;
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    public async Task StopAsync()
    {
        if (_stop is not { } stop) return;
        _stop = null;
        online.AccountChanged -= Wake;
        await stop.CancelAsync();
        await _loop;
        stop.Dispose();
    }

    private void Wake()
    {
        try { _signedIn.Release(); }
        catch (SemaphoreFullException) { /* Already woken, and not yet looked. */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(First, ct);
            while (true)
            {
                var wait = await SayAsync(ct);
                await _signedIn.WaitAsync(wait, ct);
            }
        }
        catch (OperationCanceledException) { /* Closing. */ }
        catch (Exception ex) { errors.Log(nameof(OnlinePresence), "presence", ex); }
    }

    /// <summary>Says it once, and answers how long until the next.</summary>
    private async Task<TimeSpan> SayAsync(CancellationToken ct)
    {
        if (await online.AccountAsync(ct) is null) return Usual;

        // ⚠️ Quiet: with no network this fails every time, and says nothing the user can act on.
        var answer = await online.CallAsync<PresenceAnswer>(
            HttpMethod.Post, "v1/presence", new PresenceRequest(AppVersion.Number), quiet: true, ct);

        return answer.Value is { } said
            ? TimeSpan.FromSeconds(Math.Clamp(said.NextInSeconds, Least.TotalSeconds, Most.TotalSeconds))
            : Usual;
    }
}
