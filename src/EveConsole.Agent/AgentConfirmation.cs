namespace EveConsole.Agent;

/// <summary>What the agent wants to do, in full, as the capsuleer is asked about it.</summary>
public sealed record AgentRequest(string Heading, IReadOnlyList<AgentRequest.Fact> Facts, string Note)
{
    public sealed record Fact(string Label, string Value);
}

/// <summary>
/// Has the app ask the capsuleer before the agent does something that sends out of the app or outlasts the conversation.
///
/// <para>⚠️ Asked by the app and answered with the mouse, never by way of the model. What the model reads may have been
/// written by somebody who wants it to act, and no wording of its instructions rules that out; a window it can neither
/// skip nor answer does. With nobody to ask, the answer is no.</para>
/// </summary>
public sealed class AgentConfirmation(Func<string> agentName)
{
    public string AgentName => agentName();

    /// <summary>Asks, and closes again with a no when the token is cancelled. Set by MainWindow.</summary>
    public Func<AgentRequest, CancellationToken, Task<bool>>? Show { get; set; }

    /// <summary>Told when an answer starts and stops being waited for.</summary>
    public Action<bool>? WaitingChanged { get; set; }

    /// <summary>⚠️ Not for ever: the turn waits, and with it whatever an alarm would have the agent say.</summary>
    public TimeSpan Patience { get; set; } = TimeSpan.FromMinutes(2);

    private int _waiting;
    public bool IsWaiting => Volatile.Read(ref _waiting) > 0;

    /// <summary>Null when the capsuleer agreed; otherwise what to tell the model.</summary>
    public async Task<string?> RefusalAsync(AgentRequest request, CancellationToken ct = default)
    {
        if (Show is not { } show) return "Not done: the capsuleer has to agree to this in the app, and there is no window to ask in.";

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        Interlocked.Increment(ref _waiting);
        WaitingChanged?.Invoke(true);
        try
        {
            if (await show(request, limit.Token)) return null;
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
            WaitingChanged?.Invoke(false);
        }

        ct.ThrowIfCancellationRequested();
        return limit.IsCancellationRequested
            ? "Not done: the app asked the capsuleer to agree and got no answer. Say so; do not try again unless they ask."
            : "Not done: the app asked the capsuleer, and they said no. Accept that; do not try again or another way.";
    }
}
