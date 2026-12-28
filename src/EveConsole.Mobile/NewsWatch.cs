using EveConsole.Companion;
using EveConsole.Services;

namespace EveConsole.Mobile;

/// <summary>
/// Stays connected to the PC and has the phone tell its owner what happens there. The phone's own system keeps this going
/// with the app closed; nobody in between is told anything, and nothing is asked of anybody but that PC.
/// </summary>
public sealed class NewsWatch(IPhone phone, PhoneStore store) : IDisposable
{
    /// <summary>How long it leaves the PC alone when it cannot be reached. ⚠️ A phone away from home is away for hours: seldom, and at once
    /// when it comes to another network (<see cref="Again"/>).</summary>
    public IReadOnlyList<TimeSpan> Waits { get; init; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];

    private readonly Lock _gate = new();
    private CancellationTokenSource? _now;
    /// <summary>When what is open was asked, or null while it waits to try again.</summary>
    private DateTimeOffset? _asked;

    /// <summary>The phone is on another network: what is open is dead without knowing it, and what was out of reach may not be.</summary>
    public void Again()
    {
        lock (_gate)
        {
            _client?.Moved();
            _now?.Cancel();
        }
    }
    private CompanionClient? _client;

    /// <summary>Now and then, from the phone's own clock. ⚠️ While a phone sleeps the waits here stand still: one that found the PC turned off,
    /// or whose question died with it, would wait until its owner picks it up.</summary>
    public void Look() { if (_asked is not { } at || AppClock.UtcNow - at > CompanionApi.LongestWait + TimeSpan.FromSeconds(30)) Again(); }

    public void Dispose() { lock (_gate) { _now?.Dispose(); _now = null; } }

    /// <summary>Until it is stopped, or there is nothing more to watch: no EVE Console, one that has taken this phone off its list, or nothing wanted.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (store.Server() is not { } server || store.Wishes() is not { Any: true } wishes) return;
        using var client = new CompanionClient(server, phone.Key);
        client.ServerChanged += store.Keep;
        lock (_gate) _client = client;
        var failed = 0;
        while (!ct.IsCancellationRequested)
        {
            using var now = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_gate) _now = now;
            try
            {
                _asked = AppClock.UtcNow;
                var reply = await client.NewsAsync(store.Place()?.Next, wishes, now.Token).ConfigureAwait(false);
                failed = 0;
                foreach (var id in reply.Over ?? []) phone.TakeBack(id);
                foreach (var item in reply.Items)
                    if (!IsLookedAt(item)) phone.Notify(item);
                store.Keep(new NewsPlace(reply.Next));
            }
            catch (CompanionException ex) when (ex.Problem == CompanionProblem.Removed) { return; }
            catch (CompanionException)
            {
                _asked = null;
                try { await Task.Delay(Waits[Math.Min(failed++, Waits.Count - 1)], now.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { failed = 0; }   // NOSONAR - another network, or stopped, which the loop sees
            }
            catch (OperationCanceledException) { failed = 0; }       // NOSONAR - the same
            finally { lock (_gate) _now = null; }
        }
    }

    /// <summary>The page that is on screen, as <see cref="NewsItem.Opens"/> has it. Nobody is told of what they are reading.</summary>
    internal static volatile string OnScreen = "";
    private static bool IsLookedAt(NewsItem item) => item.Kind == NewsKinds.Message && item.Opens == OnScreen;
}
