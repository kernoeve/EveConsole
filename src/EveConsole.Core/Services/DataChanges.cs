using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Services;

/// <summary>What changed. The name goes to the other clients of the database, so it doesn't change.</summary>
public enum DataArea
{
    /// <summary>A character or corporation added or removed. Not a token renewed: that alters no list.</summary>
    Owners,
    /// <summary>A sale posting added, changed or deleted.</summary>
    SalePostings,
    /// <summary>An indy park added, deleted or renamed.</summary>
    IndyParks,
    /// <summary>An inventory level group added, deleted, renamed or given other items.</summary>
    InventoryLevels,
    /// <summary>A Slack or Discord webhook or an ntfy topic added or removed.</summary>
    AlarmDestinations,
    /// <summary>A skill plan added, changed, renamed or deleted.</summary>
    SkillPlans,
}

/// <summary>
/// The one way to say that something stored has changed, so what shows it can read it again. It says only what kind
/// of thing, never what the change was: each follower reads what it shows.
/// </summary>
/// <remarks>
/// <para>⚠️ Through <see cref="ClientSignals"/>, not a plain event: on a shared PostgreSQL database a change made on
/// one client must reach the screens of every client, and a client hears its own signals, so the one that made the
/// change refreshes the same way as the others. On SQLite the signal never leaves the process and arrives at once.</para>
/// <para>For what is stored. What a service is doing at the moment (a poll finished, a message arrived) has its own event.</para>
/// </remarks>
public static class DataChanges
{
    private const string Prefix = "data-changed:";

    private static readonly Lock Gate = new();
    private static readonly Dictionary<DataArea, List<Action>> Followers = [];

    /// <summary>Calls <paramref name="changed"/> on the UI thread each time the area changes, here or on another client, until disposed.</summary>
    public static IDisposable Follow(DataArea area, Action changed)
    {
        // Wrapped, so that following twice with one method is two followers, each ended by its own.
        Action follower = () => changed();
        lock (Gate)
        {
            if (!Followers.TryGetValue(area, out var list)) Followers[area] = list = [];
            list.Add(follower);
        }
        return new Following(area, follower);
    }

    /// <summary>Tells every client, this one included.</summary>
    public static void Announce(DataArea area)
    {
        var signals = AppServices.Current?.GetService<ClientSignals>();
        if (signals is null) { Raise(area); return; }
        _ = Task.Run(async () =>
        {
            try { await signals.PublishAsync(Prefix + area).ConfigureAwait(false); }
            // Not sent, so at least this client refreshes: it is the one the user is looking at.
            catch { Raise(area); }
        });
    }

    /// <summary>For the signal listener: true, and the followers called, when the signal is one of these.</summary>
    public static bool TryApplySignal(string payload)
    {
        if (!payload.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        // An area a newer build announces is nothing to this one.
        if (Enum.TryParse<DataArea>(payload.AsSpan(Prefix.Length), out var area)) Raise(area);
        return true;
    }

    private static void Raise(DataArea area)
    {
        List<Action> followers;
        lock (Gate) followers = Followers.TryGetValue(area, out var list) ? [.. list] : [];
        foreach (var follower in followers) UiThread.Post(follower);
    }

    private sealed class Following(DataArea area, Action follower) : IDisposable
    {
        public void Dispose()
        {
            lock (Gate) if (Followers.TryGetValue(area, out var list)) list.Remove(follower);
        }
    }
}
