namespace EveConsole.Services;

/// <summary>
/// How a service hands a change to the screen, without knowing whether there is one.
///
/// <para>The desktop app says where its UI thread is (<see cref="Use"/>), and everything posted here runs on it.
/// A worker has none: there the same work runs on the thread pool, one piece at a time and in the order it was
/// posted, so a list that only this changes is still changed by one thread at a time.</para>
///
/// <para>⚠️ The one way for a service. Avalonia's own dispatcher makes itself on first use, on whatever thread
/// asks, and in a process with no loop to run it what is posted there never happens, and nothing says so.</para>
/// </summary>
public static class UiThread
{
    private static Action<Action, bool>? _post;
    private static Func<bool>?           _isHere;

    private static readonly Lock Gate = new();
    private static Task _tail = Task.CompletedTask;

    /// <summary>Whether there is a screen at all.</summary>
    public static bool Exists => _post is not null;

    /// <summary>Whether the caller is on the UI thread already. True where there is none: nothing to go to.</summary>
    public static bool IsHere => _isHere?.Invoke() ?? true;

    /// <summary>What to do about work that threw where no screen is; the desktop app has its dispatcher's own handler.</summary>
    public static Action<Exception>? Failed { get; set; }

    /// <param name="post">Runs an action on the UI thread; true for one that gives way to input and drawing.</param>
    /// <param name="isHere">Whether the calling thread is the UI thread.</param>
    public static void Use(Action<Action, bool> post, Func<bool> isHere)
    {
        _isHere = isHere;
        _post   = post;
    }

    /// <param name="background">After input and drawing: for a readout that must never make the window feel slow.</param>
    public static void Post(Action action, bool background = false)
    {
        if (_post is { } post) { post(action, background); return; }

        lock (Gate)
            _tail = _tail.ContinueWith(_ =>
            {
                try { action(); }
                catch (Exception ex) { Failed?.Invoke(ex); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Runs an action on the UI thread, at once when already there, and completes when it has.</summary>
    public static Task InvokeAsync(Action action)
    {
        if (IsHere) { action(); return Task.CompletedTask; }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        });
        return done.Task;
    }

    /// <summary>Posts an action after a wait.</summary>
    public static void PostLater(Action action, TimeSpan wait, bool background = false) =>
        _ = Task.Delay(wait).ContinueWith(_ => Post(action, background), TaskScheduler.Default);
}
