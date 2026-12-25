using Avalonia.Threading;

namespace EveConsole.Services;

/// <summary>
/// Posts work to the UI thread, leaving behind what belongs to the work it is posted from.
///
/// <para>⚠️ Not Dispatcher.UIThread itself. Since Avalonia 12 that carries the poster's AsyncLocal values along, and
/// ours say "this is background work" (<see cref="EveConsole.Api.EsiClient.Background"/>) and "this belongs to that
/// worklist build" (<see cref="Worklist.BuildCache"/>). A refresh posted from inside a build went on reading the build's
/// stock figures after it had ended, along with everything the refresh started. A structure test keeps the app to this.</para>
/// </summary>
public static class OnUi
{
    public static void Post(Action action, DispatcherPriority priority = default)
    {
        using (Apart()) Dispatcher.UIThread.Post(action, priority);
    }

    public static DispatcherOperation InvokeAsync(Action action, DispatcherPriority priority = default)
    {
        using (Apart()) return Dispatcher.UIThread.InvokeAsync(action, priority);
    }

    public static DispatcherOperation<T> InvokeAsync<T>(Func<T> function, DispatcherPriority priority = default)
    {
        using (Apart()) return Dispatcher.UIThread.InvokeAsync(function, priority);
    }

    public static Task InvokeAsync(Func<Task> function, DispatcherPriority priority = default)
    {
        using (Apart()) return Dispatcher.UIThread.InvokeAsync(function, priority);
    }

    public static Task<T> InvokeAsync<T>(Func<Task<T>> function, DispatcherPriority priority = default)
    {
        using (Apart()) return Dispatcher.UIThread.InvokeAsync(function, priority);
    }

    /// <summary>Null where the caller is apart already: asking twice throws.</summary>
    private static IDisposable? Apart() => ExecutionContext.IsFlowSuppressed() ? null : ExecutionContext.SuppressFlow();
}
