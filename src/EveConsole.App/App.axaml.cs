using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using EveConsole.Hosting;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.ClientLayouts;
using EveConsole.Services.Mumble;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EveConsole;

/// <summary>
/// The desktop app: the splash, then the host that runs the services and the background work (see
/// <see cref="AppHost"/>), then the main window on top of it. A worker runs the same host without any of this
/// (see <see cref="WorkerHost"/>).
/// </summary>
public class App : Application
{
    private MumbleOverlayController? _mumbleOverlay;
    private SplashWindow? _splash;

    /// <summary>
    /// Whether the main window is up. Until then the splash is the only thing on screen, so a failure has to be shown
    /// THERE or it is invisible — which is exactly what happened when a database shrink broke startup: the app was dead
    /// for minutes behind "Initializing database…" with the real cause only in the error log.
    /// </summary>
    private bool _started;

    public static IServiceProvider Services => AppServices.Current!;

    /// <summary>
    /// For the check programs under tools/ only, and null in the app itself: called with the service
    /// collection once <see cref="AddScreens"/> has filled it, before the container is built.
    /// A check uses it to put a made-up web behind the app's HttpClients (tools/FakeEsi), so ESI
    /// polling runs for real, end to end, with no network. Nothing in the app sets it.
    /// </summary>
    public static Action<IServiceCollection>? ConfigureForChecks { get; set; }

    public override void Initialize()
    {
        // Before anything a service does can reach for the screen.
        UiThread.Use(
            (action, background) => OnUi.Post(action, background ? DispatcherPriority.Background : DispatcherPriority.Default),
            Dispatcher.UIThread.CheckAccess);
        EntityNavigator.Instance.OpenUrl = ExternalLinks.Open;

        ChartSetup.Apply();
        AvaloniaXamlLoader.Load(this);
        TranslateFramework();

        // Every chart's legend and tooltip in the theme's colours; see ChartPaint.
        ChartPaint.FollowThemeInCharts();

        // ⚠️ After the XAML is loaded and before any window exists. The palette lives in the
        // dictionaries this call brings in, so asking for a variant beforehand has nothing to
        // resolve against — and doing it after a window is up means the first frame is drawn in
        // whichever theme the markup declared and then repainted, which reads as a flicker.
        EveConsole.Services.ThemeService.ApplySaved();   // ⚠️ fully qualified: App.Services is a property
    }

    /// <summary>
    /// The words Avalonia puts on screen itself, in the interface language: the right-click menus of text boxes and scroll bars.
    /// The app's resources are looked at before the theme's, so these stand in for its English.
    /// </summary>
    private void TranslateFramework()
    {
        foreach (var (key, text) in new[]
        {
            ("StringTextFlyoutCutText", CommonText.Cut), ("StringTextFlyoutCopyText", CommonText.Copy), ("StringTextFlyoutPasteText", CommonText.Paste),
            ("StringScrollBarScrollHere", CommonText.ScrollHere), ("StringScrollBarTop", CommonText.ScrollTop), ("StringScrollBarBottom", CommonText.ScrollBottom),
            ("StringScrollBarLeftEdge", CommonText.ScrollLeftEdge), ("StringScrollBarRightEdge", CommonText.ScrollRightEdge),
            ("StringScrollBarPageUp", CommonText.ScrollPageUp), ("StringScrollBarPageDown", CommonText.ScrollPageDown),
            ("StringScrollBarPageLeft", CommonText.ScrollPageLeft), ("StringScrollBarPageRight", CommonText.ScrollPageRight),
            ("StringScrollBarScrollUp", CommonText.ScrollUp), ("StringScrollBarScrollDown", CommonText.ScrollDown),
            ("StringScrollBarScrollLeft", CommonText.ScrollLeft), ("StringScrollBarScrollRight", CommonText.ScrollRight),
        })
            Resources[key] = text;
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();

        // A check that only draws something has no desktop to start.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) await StartAsync(desktop);
    }

    private async Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        // First, so it sees the whole start. Writes only to its own file in the temp folder.
        StartupTrace.Begin();
        StartupTrace.Mark("startup begins");

        // The UI scale is this machine's own and lives in config.json, so it can be known before
        // the first window — the splash included — rather than applied to windows already open.
        UiScaleService.Load();

        // Kept alive by the splash until the main window takes over.
        //
        // ⚠️ Up before anything else, so the work on the database file can report its progress. A
        // rebuild of a large database on a slow disk takes minutes, and a silent black screen for
        // that long invites the user to launch a second copy — which is the one thing that must not
        // happen while the file is being replaced.
        desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
        _splash = new SplashWindow();
        PositionSplashOnLastMonitor(_splash);
        _splash.Show();
        var screen = new SplashStartupScreen(_splash);

        if (await DatabaseStartup.PrepareFilesAsync(screen) is var prepared and not StartupOutcome.Ready)
        {
            Stop(desktop, prepared);
            return;
        }

        var host = AppHost.Build(builder =>
        {
            AddScreens(builder.Services);
            builder.Services.AddBackgroundWork();
            ConfigureForChecks?.Invoke(builder.Services);
        });
        WatchForErrors(host.Services.GetRequiredService<AppErrorLogger>());
        host.Services.GetRequiredService<ServiceWiring>().Connect();
        StopWith(desktop, host);

        if (await host.Services.GetRequiredService<DatabaseStartup>().OpenAsync(screen) is var opened and not StartupOutcome.Ready)
        {
            Stop(desktop, opened);
            return;
        }

        await OpenMainWindowAsync(desktop, host, StartupTrace.Marking(screen.Progress));
    }

    private static void Stop(IClassicDesktopStyleApplicationLifetime desktop, StartupOutcome outcome) =>
        desktop.Shutdown(outcome == StartupOutcome.Failed ? 1 : 0);

    /// <summary>
    /// Everything between a database that is ready and a window that is usable, while the splash is still up.
    ///
    /// <para>⚠️ In this order deliberately. The window used to be shown first, and the background services and the
    /// Overview's first load ran AFTER it appeared — so the app was on screen, looked ready, and ignored clicks for
    /// several seconds while it finished starting. Anything that must happen before the user can sensibly use the window
    /// now happens first, and the progress bar reports it, so the splash is honest about the wait instead of the main
    /// window being dishonest about being ready.</para>
    /// </summary>
    private async Task OpenMainWindowAsync(IClassicDesktopStyleApplicationLifetime desktop, IHost host, IProgress<(double Pct, string Status)> p)
    {
        p.Report((84, ShellText.SplashPreparingTools));
        StartupTrace.Step("emote and avatar services");
        EmoteView.Service = Services.GetRequiredService<EveConsole.Services.Jabber.EmoteService>();
        AvatarService.Shared = Services.GetRequiredService<AvatarService>();
        StartupTrace.Step("main view model: resolving the services it takes");
        // Tracing only: each service it takes, made one at a time and timed, so the trace names the
        // ones that are slow to make. They are singletons, so this makes nothing that wouldn't be.
        foreach (var needed in typeof(MainWindowViewModel).GetConstructors().MaxBy(c => c.GetParameters().Length)!.GetParameters())
            StartupTrace.TimeServices(Services, needed.ParameterType);
        var mainVm = Services.GetRequiredService<MainWindowViewModel>();
        StartupTrace.Step("client panel host");
        Services.GetRequiredService<ClientPanelHost>().UseMainScreen(mainVm);
        StartupTrace.Step("tools prepared");

        p.Report((88, ShellText.SplashStartingServices));
        await host.StartAsync();
        OnUi.Post(() => _mumbleOverlay = new MumbleOverlayController(mainVm.MumbleVm));

        // Bounded: the Overview reads a lot, and on a large database or a slow disk it must not be
        // able to hold the window shut indefinitely. Past the cap it keeps loading behind a window
        // that is already usable — the old behaviour, but as a fallback rather than the norm.
        p.Report((94, ShellText.SplashLoadingOverview));
        var overviewLoad = mainVm.OverviewVm.EnsureLoadedAsync();
        // WaitAsync stops its timer when the load ends, where a raced Task.Delay runs on. A load
        // that fails or runs past the cap is not this wait's business: the window opens either way.
        try { await overviewLoad.WaitAsync(TimeSpan.FromSeconds(20)); }
        catch { /* the trace line below says which */ }
        StartupTrace.Mark(overviewLoad.IsCompleted ? "Overview loaded" : "Overview still loading after 20 s: the window opens anyway");
        _ = overviewLoad.ContinueWith(_ => StartupTrace.Mark("Overview first load finished"), TaskScheduler.Default);

        p.Report((99, ShellText.SplashOpening));
        var mainWindow = new MainWindow { DataContext = mainVm };
        desktop.MainWindow   = mainWindow;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

        p.Report((100, ShellText.SplashReady));
        StartupTrace.Timed("main window shown", mainWindow.Show);

        // The notification-area icon, in this process: it brings the main window back once
        // that's closed with the app kept running (AppConfig.GetKeepRunningInTray).
        TrayIconController.RetireLogonTray();
        var tray  = Services.GetRequiredService<TrayIconController>();
        tray.ShowWindow = () => mainWindow.ShowFromTray();
        tray.ShowBackgroundProcesses = () => mainVm.ShowTool("background");
        tray.Quit = () => desktop.TryShutdown();   // ⚠️ not Shutdown, which ends the app without asking StopWith to stop the work
        tray.Show();
        MainWindow.TrayShowing = () => tray.IsVisible;

        await Task.Delay(250); // brief pause so the 100 % state is visible
        _started = true;
        _splash?.Close();
        StartupTrace.Mark("splash closed");

        // Started; what could wait for that goes now. The sound library takes seconds to start,
        // off the UI thread, and started any earlier it slowed the start itself: loading its
        // native libraries held up the UI thread loading its own.
        AppStartup.Settled();
        VlcRuntime.WarmUp();
    }

    /// <summary>What nothing caught, wherever it was: into the error log, and on the splash while that is all there is.</summary>
    private void WatchForErrors(AppErrorLogger errorLogger)
    {
        GlobalErrors.Watch(errorLogger);

        // ⚠️ Mumble's voice codec stays the managed one. Concentus switches to a system libopus when it finds one (a
        // Mac with Homebrew's, say), whose encoder and decoder hold raw handles freed by their finalizers: one swapped
        // on a reconnect could be freed mid-encode on the sending thread, an access violation no catch stops.
        Concentus.OpusCodecFactory.AttemptToUseNativeLibrary = false;

        // Installed here, before any view model exists: ObserveOn captures the scheduler when a
        // subscription is created, so anything wired earlier would never be measured.
        ReactiveUI.Reactive.RxSchedulers.MainThreadScheduler =
            new TimedMainThreadScheduler(ReactiveUI.Reactive.RxSchedulers.MainThreadScheduler, errorLogger);

        // The one that can actually prevent a crash. AppDomain.UnhandledException below only
        // observes — the process still dies. An async void event handler that throws posts to
        // this dispatcher, and there are thirty such handlers across the views, so guarding them
        // individually would be a list to keep in step forever.
        //
        // Marking it handled is the right trade for what actually lands here: a transient
        // SQLITE_BUSY from two writers colliding, already retried for thirty seconds. Losing the
        // action is a nuisance; losing the session mid-setup is not. Everything is logged, so a
        // real defect still surfaces in the error log rather than vanishing.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            // ⚠️ With the stack. Without it a swallowed exception here says only WHAT failed, and
            // a "attempt to write a readonly database" tells you nothing about which component
            // was writing — which cost two wrong diagnoses of the database shrink.
            errorLogger.Log("Dispatcher", "UnhandledException",
                e.Exception.Message, e.Exception.ToString());
            if (!_started)
            {
                var why = e.Exception.Message;
                _splash?.ReportProgress(100,
                    string.Format(ShellText.SplashStartupFailed, why.Length > 160 ? why[..160] + "…" : why));
            }
            e.Handled = true;
        };
    }

    /// <summary>
    /// The app is closing: the host stops what it runs, in order (see JobServices), and then the windows go.
    /// </summary>
    private void StopWith(IClassicDesktopStyleApplicationLifetime desktop, IHost host) =>
        desktop.ShutdownRequested += async (_, e) =>
        {
            e.Cancel = true;
            _mumbleOverlay?.Close();

            // Nothing in it may keep the app from closing: what would not stop has been logged.
            try { await host.StopAsync(); }
            catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("Shutdown", "stopping the background work", ex); }
            Services.GetRequiredService<ClientPanelHost>().CloseAll();

            // Closes every window synchronously — which is what saves the window geometry —
            // and then ends the dispatcher loop.
            desktop.Shutdown();

            // ⚠️ And off Windows the process stops HERE, before Avalonia unwinds its platform.
            // That teardown disposes the D-Bus connection it keeps for the tray and the desktop
            // portal, and the disconnect notice is marshalled to the dispatcher with a
            // SYNCHRONOUS Send — which the dispatcher, already shutting down, answers with a
            // cancelled operation. It lands on a thread pool thread as an unhandled
            // TaskCanceledException and aborts the process with SIGABRT, after everything above
            // has already finished: the lease released, the pollers stopped, the geometry saved.
            // Nothing in that sequence is ours to fix, so the choice is simply not to enter it.
            if (!OperatingSystem.IsWindows()) AppLauncher.ExitNow();
        };

    private static void PositionSplashOnLastMonitor(SplashWindow splash)
    {
        var pos = AppConfig.GetWindowPosition();
        if (pos is null) return;

        // Find the screen that contains the saved position.
        var screens = splash.Screens?.All;
        if (screens is null || screens.Count == 0) return;

        var target = screens.FirstOrDefault(s => s.Bounds.Contains(new Avalonia.PixelPoint(pos.Value.X, pos.Value.Y)))
                  ?? screens[0];

        // WorkingArea is in physical pixels; splash Width/Height are logical pixels.
        // Multiply by scaling to get physical pixel size for centering.
        var scale = target.Scaling;
        var splashW = (int)(900 * scale);
        var splashH = (int)(360 * scale);

        var b = target.WorkingArea;
        int x = b.X + Math.Max(0, (b.Width  - splashW) / 2);
        int y = b.Y + Math.Max(0, (b.Height - splashH) / 2);

        splash.WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
        splash.Position = new Avalonia.PixelPoint(x, y);
    }
    /// <summary>Everything the desktop app can resolve, started by nobody: for the check programs under tools/ that use services without a window.</summary>
    public static void AddServices(IServiceCollection services)
    {
        services.AddEveConsole();
        AddScreens(services);
    }

    /// <summary>What the desktop app has on top of the services: its windows, their view models, and the work only a window needs.</summary>
    private static void AddScreens(IServiceCollection services)
    {
        // ⚠️ Not the console's. Ctrl+C in the terminal that started the app would stop the background work and leave
        // the window up without it.
        services.AddSingleton<IHostLifetime, WindowedLifetime>();

        services.AddSingleton<ClientPanelHost>();
        services.AddSingleton<ApiActivityViewModel>();
        services.AddSingleton<TrayIconController>();
        services.AddSingleton<UiStallMonitor>();
        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<CharacterViewModel>();

        // Always there and mostly idle: it measures only while Debug logging is on in Settings.
        services.AddJob<UiStallMonitor>(JobGroup.EveryClient, "UI stall monitor", s => s.Start());

        // Reads this machine's windows, so every client has its own. Does nothing until the
        // user turns placement on for this desktop, and nothing at all where it can't work.
        if (ClientLayoutService.IsSupported)
            services.AddSingleton(new HostedJob("client layouts", JobGroup.EveryClient,
                sp =>
                {
                    sp.GetRequiredService<ClientPanelHost>();
                    sp.GetRequiredService<ClientLayoutService>().Start();
                },
                sp => sp.GetRequiredService<ClientLayoutService>().StopAsync()));

        services.AddJob<IntelService>(JobGroup.AfterLease, "intel rooms", s => _ = s.RefreshRoomChannelsAsync());
        services.AddJob<MumbleService>(JobGroup.AfterLease, "Mumble", s => _ = s.StartAsync(), s => s.StopAsync());
    }

    /// <summary>The window decides when the app ends, and the host is told.</summary>
    private sealed class WindowedLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
