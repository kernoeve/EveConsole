namespace EveConsole.Services;

/// <summary>Runs what is to follow a piece of work: every subscriber of an awaitable event, one after another.</summary>
public static class FollowUps
{
    /// <summary>
    /// Each subscriber in the order it subscribed, waited for before the next starts. One that fails is
    /// reported and the rest still run; a cancellation stops them.
    ///
    /// <para>⚠️ Not <c>await SomeEvent(ct)</c>: that starts them all side by side and waits for the last
    /// alone. LP values were then worked out before the price gaps were filled, a failure in any but the
    /// last went unseen, and the next recalculation could start while this one's follow-ups still wrote.</para>
    /// </summary>
    public static async Task RunAsync(Func<CancellationToken, Task>? subscribers, Action<Exception> failed, CancellationToken ct)
    {
        foreach (var subscriber in Delegate.EnumerateInvocationList(subscribers))
        {
            if (ct.IsCancellationRequested) return;
            try { await subscriber(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { failed(ex); }
        }
    }
}
