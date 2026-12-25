using Avalonia.Headless;

namespace EveConsole.Tools;

/// <summary>Runs parts of a check on a UI thread with no window. Linked into the tools that need one.</summary>
internal static class HeadlessRun
{
    /// <param name="app">The class whose BuildAvaloniaApp makes the app.</param>
    /// <param name="parts">Each in turn, stopped at its own limit, so one that hangs ends instead of leaving the run waiting.</param>
    public static async Task RunAsync(Type app, params (TimeSpan Limit, Func<Task> Part)[] parts)
    {
        var session = HeadlessUnitTestSession.StartNew(app);
        try
        {
            foreach (var (time, part) in parts)
            {
                using var limit = new CancellationTokenSource(time);
                await session.Dispatch(async () => { await part(); return 0; }, limit.Token);
            }
        }
        finally
        {
            // ⚠️ From another thread. What follows a Dispatch runs on the session's own thread, and disposing waits for
            // that thread to end: from there it waits for itself, and the tool never exits.
            await Task.Run(session.Dispose);
        }
    }
}
