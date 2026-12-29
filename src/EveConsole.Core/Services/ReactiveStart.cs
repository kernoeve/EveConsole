using ReactiveUI.Reactive.Builder;

namespace EveConsole.Services;

/// <summary>
/// Starts ReactiveUI where no Avalonia app does it: the background worker, and the check tools and tests that make
/// services and view models with no window.
///
/// <para>⚠️ Since ReactiveUI 23, WhenAnyValue and ReactiveCommand throw until it has been started, from whichever class
/// happens to use them first. In the desktop app UseReactiveUI has done it by now, with Avalonia's scheduler, and that
/// has to stay: this does nothing then.</para>
/// </summary>
public static class ReactiveStart
{
    private static readonly Lock Gate = new();

    public static void Ensure()
    {
        lock (Gate)
        {
            // The only way it offers to ask whether it was started.
            try { RxAppBuilder.EnsureInitialized(); }
            catch (InvalidOperationException)
            {
                RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
            }
        }
    }
}
