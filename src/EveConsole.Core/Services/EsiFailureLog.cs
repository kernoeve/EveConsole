using EveConsole.Api;

namespace EveConsole.Services;

/// <summary>
/// An ESI call that failed, in the error log — unless it failed because Tranquility was down.
///
/// <para>The server goes down every day, and the client stands down until it is back
/// (<see cref="EveServerStatusService"/>). Nothing about that is an error, and a night's downtime
/// used to leave dozens of them: every call the pause refused, and the ones that found the server
/// gone before anyone knew it was.</para>
/// </summary>
internal static class EsiFailureLog
{
    /// <summary>
    /// How long a 502, 503 or 504 waits before it is logged. The first calls to meet downtime fail
    /// before the status check has confirmed it: thirty seconds between checks, two of them.
    /// </summary>
    internal static TimeSpan Hold { get; set; } = TimeSpan.FromSeconds(75);

    /// <summary>Logs a failed call. One the client held back while standing down did not fail; one never
    /// sent because the sign-in was refused did.</summary>
    public static void LogCall(this AppErrorLogger log, EsiClient esi, string source, string context,
        int status, bool notSent, string message, string? innerMessage = null)
    {
        if (notSent && status is 420 or 503) return;
        if (status is 502 or 503 or 504) _ = HoldAsync(log, esi, source, context, message, innerMessage);
        else log.Log(source, context, message, innerMessage); // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
    }

    /// <summary>The same for a failure that arrived as an exception.</summary>
    public static void LogCall(this AppErrorLogger log, EsiClient esi, string source, string context, Exception ex)
    {
        if (ex is EsiCallException call) log.LogCall(esi, source, context, call.Status, call.NotSent, ex.Message, ex.InnerException?.Message);
        else log.Log(source, context, ex);
    }

    private static async Task HoldAsync(AppErrorLogger log, EsiClient esi, string source, string context,
        string message, string? innerMessage)
    {
        var at = AppClock.UtcNow;
        if (!esi.WasDowntime(at)) await Task.Delay(Hold);
        if (!esi.WasDowntime(at)) await log.LogAsync(source, context, message, innerMessage, at: at);
    }
}

/// <summary>An ESI call that did not work, for code that reports failures by throwing.</summary>
internal sealed class EsiCallException(int status, bool notSent, string message) : InvalidOperationException(message)
{
    public int  Status  { get; } = status;

    /// <summary>No request was made: the client was standing down, or the sign-in was refused.</summary>
    public bool NotSent { get; } = notSent;
}
