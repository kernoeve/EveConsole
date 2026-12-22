using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using EveConsole.Agent;
using EveConsole.Alarms;
using EveConsole.Data;
using EveConsole.Views;
using EveConsole.ViewModels;
using EveConsole.Auth;
using EveConsole.Api;
using EveConsole.Models;
using EveConsole.Monitoring;
using EveConsole.Services;
using EveConsole.Localization;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace EveConsole;

public class App : Application
{
    private Views.MumbleOverlayController? _mumbleOverlay;

    public static IServiceProvider Services { get; private set; } = null!;

    /// <summary>
    /// For the check programs under tools/ only, and null in the app itself: called with the service
    /// collection once <see cref="ConfigureServices"/> has filled it, before the container is built.
    /// A check uses it to put a made-up web behind the app's HttpClients (tools/FakeEsi), so ESI
    /// polling runs for real, end to end, with no network. Nothing in the app sets it.
    /// </summary>
    public static Action<IServiceCollection>? ConfigureForChecks { get; set; }

    /// <summary>
    /// Whether the startup schema pass added SDE or Hobo columns or tables to an existing
    /// database. A column added by the pass is empty until the matching import refills it,
    /// so MainWindow starts that import in the background when either is true.
    /// </summary>
    public static bool SdeSchemaGrew  { get; private set; }
    public static bool HoboSchemaGrew { get; private set; }

    public override void Initialize()
    {
        // Not for a worker, which draws no charts. ⚠️ Skia is native, and on Linux its library
        // wants fontconfig, which a minimal container image has no reason to carry for a process
        // that never draws.
        if (!AppRuntime.IsHeadless)
        {
            LiveCharts.Configure(config =>
            {
                config.AddSkiaSharp().AddDefaultMappers();

                // Charts draw their text with Skia, outside Avalonia's font fallback. LiveCharts
                // finds a face for a character its own lacks, but by the character alone — and
                // Chinese, Japanese and Korean share characters with different shapes, so a
                // Chinese label could come out in a Japanese face. The language's own face, when
                // it has one.
                if (EveConsole.Localization.Languages.ChartTypeface() is { } face)
                    config.HasTextSettings(new TextSettings { DefaultTypeface = face });
            });
        }
        AvaloniaXamlLoader.Load(this);

        // Every chart's legend and tooltip in the theme's colours; see ChartPaint.
        if (!AppRuntime.IsHeadless) ChartPaint.FollowThemeInCharts();

        // ⚠️ After the XAML is loaded and before any window exists. The palette lives in the
        // dictionaries this call brings in, so asking for a variant beforehand has nothing to
        // resolve against — and doing it after a window is up means the first frame is drawn in
        // whichever theme the markup declared and then repainted, which reads as a flicker.
        EveConsole.Services.ThemeService.ApplySaved();   // ⚠️ fully qualified: App.Services is a property
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        try { await StartupAsync(); }
        catch (Exception ex) when (AppRuntime.IsHeadless)
        {
            // ⚠️ Loud and fatal, because the alternative is what this replaced: a worker whose
            // startup threw, whose splash does not exist to show it, and which then sat in its
            // dispatcher loop forever looking perfectly alive. A service manager cannot tell that
            // apart from a healthy one, so it never restarts it and nobody is told anything.
            await Console.Error.WriteLineAsync($"EVE Console {AppVersion.Display} failed to start.");
            for (var e = ex; e is not null; e = e.InnerException)
                await Console.Error.WriteLineAsync($"  {e.GetType().Name}: {e.Message.Split('\n')[0].TrimEnd()}");

            await Console.Error.FlushAsync();
            Environment.Exit(1);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1861",
        Justification = "The schema upgrade lists run once per start; each stays beside the table it alters.")]
    private async Task StartupAsync()
    {
        // ── Splash and pending shrink, before anything else ────────────────────
        //
        // ⚠️ Order matters and cost two failed attempts to get right. The shrink rebuilds the
        // database file and swaps it in, so it must run before ANYTHING opens it — and "before
        // EnsureCreated" was not early enough: by then the container has handed out singletons,
        // one of which was writing on the UI thread as the swap happened, leaving SQLite with a
        // file replaced underneath it ("attempt to write a readonly database"). Here, before
        // ConfigureServices, nothing exists to hold the file.
        //
        // The splash goes up first so the shrink can report progress. A rebuild of a large
        // database on a slow disk takes minutes, and a silent black screen for that long invites
        // the user to launch a second copy — which is the one thing that must not happen while
        // the file is being replaced.
        SplashWindow? splash = null;

        // First, so it sees the whole start. Writes only to its own file in the temp folder.
        StartupTrace.Begin();
        StartupTrace.Mark("startup begins");


        // The UI scale is this machine's own and lives in config.json, so it can be known before
        // the first window — the splash included — rather than applied to windows already open.
        UiScaleService.Load();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime startup)
        {
            // Kept alive by the splash until the main window takes over.
            startup.ShutdownMode = Avalonia.Controls.ShutdownMode.OnLastWindowClose;
            splash = new SplashWindow();
            PositionSplashOnLastMonitor(splash);
        }

        base.OnFrameworkInitializationCompleted();
        splash?.Show();

        // Progress relay — IProgress<T> always posts back to the UI thread.
        var progress = new Progress<(double Pct, string Status)>(r =>
            splash?.ReportProgress(r.Pct, r.Status));
        // Each step the splash names is also a mark in the startup trace, when that's on.
        var p = StartupTrace.Marking(progress);

        // ── A database password that can't be read ─────────────────────────────
        //
        // ⚠️ Before anything connects: the restore below is the first. A password kept in a desktop
        // keyring that isn't running here, or that didn't give it, or one protected for another
        // account or computer, used to mean connecting with none and stopping on the server's "no
        // password has been provided", which says nothing about where the password is. Asked over
        // the splash, as the recovery dialog below is, and for the same reason: it must stay visible.
        if (DbEngine.IsPostgres && splash is not null
            && await Task.Run(AppConfig.PostgresPasswordUnreadable) is var unreadable and not SecretUnreadable.None)
        {
            var ask = new DatabasePasswordDialog(unreadable);
            await ask.ShowDialog(splash);
            if (!ask.CarryOn)
            {
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime quitting) quitting.Shutdown();
                else Environment.Exit(0);
                return;
            }
        }

        // ⚠️ Relocation before shrink: asking for both should shrink the database at its new home,
        // not the copy being left behind. Like the shrink, it runs here because nothing has opened
        // the database yet — see DatabaseRelocationService for what happened when it did not.
        await Task.Run(() => DatabaseRelocationService.RunIfPending(
            (pct, status) => p.Report((pct, status))));

        // ⚠️ Before the integrity check and before ConfigureServices, for the reason the two
        // above are here: a restore drops every object and recreates it, and the connection pool
        // must not be holding the database while that happens. It also has to run before the
        // integrity check, or a database mid-restore would be reported as damaged.
        if (AppConfig.GetRestorePending() is not null)
        {
            var restore = await PgRestoreService.RunIfPendingAsync(p);
            if (restore.Ran) p.Report((100, restore.Message));
        }

        if (AppConfig.GetShrinkPending())
        {
            // A rebuild reports almost nothing of its own — VACUUM has no progress callback — so
            // the long middle phase would otherwise sit on one unchanging line for however many
            // minutes it takes. A ticking elapsed time is the difference between "working" and
            // "hung" to anyone watching, and this is precisely the wait that tempts a second
            // launch. The ticker only speaks while that phase is current, so it cannot talk over
            // the steps that do report.
            var startedAt = DateTime.UtcNow;
            var lastPct   = 0.0;

            var work = Task.Run(() => DatabaseShrinkService.RunIfPending(
                AppConfig.GetDbPath(),
                (pct, status) => { lastPct = pct; p.Report((pct, status)); }));

            // WaitAsync stops its timer when the work ends, where a raced Task.Delay runs on. The
            // filter keeps a TimeoutException thrown by the work itself from looping forever.
            while (!work.IsCompleted)
            {
                try { await work.WaitAsync(TimeSpan.FromSeconds(1)); }
                catch (TimeoutException) when (!work.IsCompleted)
                {
                    if (lastPct is > 5 and < 85)
                        p.Report((lastPct, string.Format(ShellText.SplashShrinking, Elapsed(startedAt))));
                }
            }

            await work;
        }

        // ── Does the database open at all? ─────────────────────────────────────
        //
        // ⚠️ Here, for the same reason the shrink is here: nothing has opened the file yet, so
        // it can still be moved aside and replaced. After ConfigureServices the container has
        // handed out singletons holding connections, and a restore would be swapping a file out
        // from under them.
        //
        // ⚠️ A dialog rather than a line on the splash. This is the one startup fault where the
        // remedy usually sits in the same folder as the problem, and the app that would offer it
        // is the app that will not start. Small red text behind a stalled splash tells the user
        // their data is gone; this tells them where it went and what can be done about it.
        // ⚠️ SQLite only. On a server the file at GetDbPath() is whatever this machine used
        // before it moved — opening it proves nothing about the database in use, and the pooled
        // handle it left behind held a stale file open for the life of the process, which is how
        // a 958 MB leftover could not be deleted while the app was running.
        if (DbEngine.IsSqlite && !DatabaseIntegrityService.IsUsable(AppConfig.GetDbPath(), out var dbError))
        {
            var recovery = new DatabaseRecoveryDialog(AppConfig.GetDbPath(), dbError ?? ShellText.RecoveryReasonUnknown);

            // ⚠️ The splash stays up and owns the dialog. Hiding it first is what broke this on
            // its first real run: a modal dialog must have a *visible* owner, so hiding the splash
            // and then handing it to ShowDialog threw "Cannot show window with non-visible owner"
            // — the recovery path failing in place of the fault it exists to recover from. The
            // zero-size fallback owner that used to sit here was the same mistake twice over: a
            // window that is never shown fails the identical check.
            if (splash is not null)
            {
                splash.ReportProgress(0, ShellText.SplashWaitingDatabase);
                await recovery.ShowDialog(splash);
            }
            else
            {
                // No splash means no desktop lifetime, which should not arise here. An ownerless
                // window is then the only correct form: it needs no visible window to hang from.
                var closed = new TaskCompletionSource();
                recovery.Closed += (_, _) => closed.TrySetResult();
                recovery.Show();
                await closed.Task;
            }

            if (recovery.Choice == DatabaseRecoveryChoice.Quit)
            {
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime quitting)
                    quitting.Shutdown();
                else
                    Environment.Exit(0);
                return;
            }
        }

        // Build the DI container (fast — no I/O)
        var services = new ServiceCollection();
        ConfigureServices(services);
        ConfigureForChecks?.Invoke(services);
        Services = services.BuildServiceProvider();

        // Set once the main window is up. Until then the splash is the only thing on screen, so a
        // failure has to be shown THERE or it is invisible — which is exactly what happened when
        // the shrink broke startup: the app was dead for minutes behind "Initializing database…"
        // with the real cause only in the error log.
        var startupDone = false;

        // Wire up global exception handlers so truly unhandled failures are persisted
        var errorLogger = Services.GetRequiredService<AppErrorLogger>();
        PortAudioHost.Errors = errorLogger;
        // ⚠️ Mumble's voice codec stays the managed one. Concentus switches to a system libopus when it finds one (a
        // Mac with Homebrew's, say), whose encoder and decoder hold raw handles freed by their finalizers: one swapped
        // on a reconnect could be freed mid-encode on the sending thread, an access violation no catch stops.
        Concentus.OpusCodecFactory.AttemptToUseNativeLibrary = false;
        AssetActivity.UseForNudges(Services.GetRequiredService<AssetActivity>());

        // A line each time ESI's error budget makes the governor hold background work back further,
        // saying how much is left and which routes spent it — and one when it lets go.
        // ⚠️ A note, not an error: the governor stepping in is the app protecting itself as designed.
        // As errors, a fresh install's first hour filled the log with red that nobody could act on.
        EsiBudget.Shared.LevelChanged += (from, to, why) =>
            errorLogger.Note("EsiBudget", to > from ? $"governor {from} → {to}" : $"governor eased {from} → {to}", why);

        // Dates any damage that appears while running, rather than leaving the next launch to
        // find it with no idea when it started. Fifteen minutes is frequent enough to place it
        // against whatever else the log holds, and the check itself is a single small read.
        //
        // ⚠️ SQLite only, as with the check above: on a server this was quarter-hourly integrity
        // reports about a file the app had stopped using, and a handle on it the whole time.
        if (DbEngine.IsSqlite)
            DatabaseIntegrityService.StartMonitoring(
                AppConfig.GetDbPath,
                message => errorLogger.Log(nameof(DatabaseIntegrityService), "integrity", message),
                TimeSpan.FromMinutes(15),
                CancellationToken.None);

        // Installed here, before any view model exists: ObserveOn captures the scheduler when a
        // subscription is created, so anything wired earlier would never be measured.
        ReactiveUI.RxApp.MainThreadScheduler =
            new TimedMainThreadScheduler(ReactiveUI.RxApp.MainThreadScheduler, errorLogger);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                errorLogger.Log("AppDomain", "UnhandledException", ex);
        };
        // The one that can actually prevent a crash. AppDomain.UnhandledException below only
        // observes — the process still dies. An async void event handler that throws posts to
        // this dispatcher, and there are thirty such handlers across the views, so guarding them
        // individually would be a list to keep in step forever.
        //
        // Marking it handled is the right trade for what actually lands here: a transient
        // SQLITE_BUSY from two writers colliding, already retried for thirty seconds. Losing the
        // action is a nuisance; losing the session mid-setup is not. Everything is logged, so a
        // real defect still surfaces in the error log rather than vanishing.
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            // ⚠️ With the stack. Without it a swallowed exception here says only WHAT failed, and
            // a "attempt to write a readonly database" tells you nothing about which component
            // was writing — which cost two wrong diagnoses of the database shrink.
            errorLogger.Log("Dispatcher", "UnhandledException",
                e.Exception.Message, e.Exception.ToString());
            if (!startupDone)
            {
                var why = e.Exception.Message;
                splash?.ReportProgress(100,
                    string.Format(ShellText.SplashStartupFailed, why.Length > 160 ? why[..160] + "…" : why));
            }
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            // First, and unconditionally: whatever this handler decides to do about the message,
            // the task has been dealt with.
            e.SetObserved();

            var flat = e.Exception.Flatten();

            // ⚠️ Dropped rather than logged, and this is the one case that earns it. Avalonia asks
            // the session bus for the desktop's tray, global menu and portal services; a desktop
            // that offers none of them answers ServiceUnknown, on a fire-and-forget task nobody
            // observes. It is permanent, it is correct, and there is nothing to do about it — the
            // application works fine without those integrations. Logging it means an error the user
            // cannot act on, arriving forever, in the log they go to when something is actually
            // wrong.
            //
            // ⚠️ Matched by name rather than by type. Tmds.DBus arrives transitively through
            // Avalonia.FreeDesktop; referencing the type here would make this file depend on a
            // package nothing else names, and would break the Windows build differently from the
            // Linux one.
            if (IsAbsentDesktopService(flat)) return;

            // ⚠️ The innermost message as the headline. Every one of these arrives wrapped in the
            // same "A Task's exception(s) were not observed…" sentence, so the log was a column of
            // identical rows with the actual fault — a locked database, a disposed listener, a
            // broken Rx pipeline — visible only by opening the detail on each one. The full chain
            // is still kept beside it.
            var cause = Innermost(flat.InnerExceptions.Count > 0 ? flat.InnerExceptions[0] : flat);

            errorLogger.Log("TaskScheduler", "UnobservedTaskException",
                $"{cause.GetType().Name}: {cause.Message.Split('\n')[0]}", e.Exception.ToString());

            static Exception Innermost(Exception ex)
            {
                while (ex.InnerException is { } inner) ex = inner;
                return ex;
            }

            static bool IsAbsentDesktopService(AggregateException flat) =>
                flat.InnerExceptions.Count > 0 &&
                flat.InnerExceptions.Select(Innermost).All(x =>
                    x.GetType().FullName?.StartsWith("Tmds.DBus", StringComparison.Ordinal) == true &&
                    (x.Message.Contains("ServiceUnknown",  StringComparison.Ordinal) ||
                     x.Message.Contains("NameHasNoOwner",  StringComparison.Ordinal)));
        };

        EsiPollingService?    polling       = null;
        MarketPricingService? marketPricing = null;
        MarketHistoryService? marketHistory = null;
        ContractsService?     contracts     = null;
        LpStoreService?       lpStore       = null;
        GameLogImportService?       gameLogs      = null;
        ChatLogImportService?       chatLogs      = null;
        ZkillboardPollingService?   zkbPolling    = null;
        ZkillboardFirehoseService?  zkbFirehose   = null;
        ZkillboardBackfillService?  zkbBackfill   = null;
        ZkillboardPostService?      zkbPost       = null;
        MainWindow?           mainWindow    = null;

        // ⚠️ NOT conditioned on a desktop lifetime, and that was a real bug for as long as it was.
        // Everything below is background work — the services themselves, the chat-log hook that
        // feeds intel and alarms, token refresh, and the build-cost and price-history recalcs — and
        // a headless worker or Windows service has no lifetime at all. Guarded, every one of these
        // locals stayed null there, so StartLeaderServices ran `polling?.Start()` against nothing
        // and the worker held the lease while doing absolutely no work. It reported itself
        // perfectly healthy the whole time, because everything it was asked to start was null.
        //
        // Only the two genuinely desktop-shaped statements are conditioned now, where they occur.
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime startupLifetime)
            {
                // Keep the app alive via OnLastWindowClose while only the splash is open.
                // We switch back to OnMainWindowClose once the main window is shown.
                startupLifetime.ShutdownMode = Avalonia.Controls.ShutdownMode.OnLastWindowClose;
            }

            polling       = Services.GetRequiredService<EsiPollingService>();
            marketPricing = Services.GetRequiredService<MarketPricingService>();
            marketHistory = Services.GetRequiredService<MarketHistoryService>();
            contracts     = Services.GetRequiredService<ContractsService>();
            lpStore       = Services.GetRequiredService<LpStoreService>();
            gameLogs      = Services.GetRequiredService<GameLogImportService>();
            chatLogs      = Services.GetRequiredService<ChatLogImportService>();
            zkbPolling    = Services.GetRequiredService<ZkillboardPollingService>();

            // Intel is parsed straight after each chat tail, so a sighting reaches the map on
            // the same pass that stored the message rather than on a timer of its own — and any
            // intel alarm is then evaluated immediately rather than at its next interval, which
            // is the difference between hearing about a hostile in a second and in a minute.
            //
            // ⚠️ Only the worker parses (see IntelSignals). Every PC tails its own logs; on the worker
            // the pass runs right here, and anywhere else the worker is told there is something new.
            var intel = Services.GetRequiredService<IntelService>();
            chatLogs.AfterTail = async (stored, ct) =>
            {
                if (intel.IsWorker) await intel.ProcessNewAsync(ct);
                else if (stored > 0) intel.LinesStored();
            };

            // A history import, from a Settings button, on the UI thread: told, never awaited. LinesStored
            // runs the pass on a background thread here on the worker, and anywhere else tells the worker.
            chatLogs.AfterHistoryImport = _ => intel.LinesStored();

            // ⚠️ The alarms follow "intel was written", never the pass itself. The pass publishes it,
            // every PC hears it (the worker its own too), and only the worker evaluates: one pass, one
            // evaluation, on whichever PC the intel was written.
            intel.IntelChanged += () =>
            {
                if (intel.IsWorker) _ = Services.GetRequiredService<AlarmService>().TriggerAsync("intel");
            };

            // And after what a Jabber room marked Intel brings, which has nothing to do with the chat logs being on.
            // One pass for a burst, and it waits its turn: a pass already running may have read before this arrived.
            var jabberRooms = Services.GetRequiredService<EveConsole.Services.Jabber.JabberService>();
            jabberRooms.IntelLinesSaved += intel.LinesStored;
            jabberRooms.IntelRoomsChanged += () => _ = intel.RefreshRoomChannelsAsync();

            // An IRC channel marked Intel, the same way.
            var ircChannels = Services.GetRequiredService<EveConsole.Services.Irc.IrcService>();
            ircChannels.IntelLinesSaved += intel.LinesStored;
            ircChannels.IntelRoomsChanged += () => _ = intel.RefreshRoomChannelsAsync();

            // The intel views name a room by its server: a room marked Intel, or a login saved (renamed), reads right at
            // once rather than within the minute. A session change is how a saved login is heard, here or from another PC.
            var intelLabels = Services.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>();
            jabberRooms.IntelRoomsChanged += () => intelLabels.LabelsChanged(pass: true);
            ircChannels.IntelRoomsChanged += () => intelLabels.LabelsChanged(pass: true);
            jabberRooms.SessionChanged += _ => intelLabels.LabelsChanged(pass: false);
            ircChannels.SessionChanged += _ => intelLabels.LabelsChanged(pass: false);

            // An undock, likewise: the location poll is what knows, and it says so the moment
            // the character's pass is done, so the undock alarms are evaluated then — seconds
            // after the fact, not up to a poll interval later. The wake-up call needs no nudge:
            // its stages are minutes out.
            polling.CharacterUndocked += characterId =>
                _ = Services.GetRequiredService<AlarmService>().TriggerAsync("ship_undock");

            // An intel alarm around characters watches wherever they are, so an undock or a jump
            // changes what it watches: evaluated then, so a hostile already reported next door
            // is heard on arrival rather than at the alarm's next interval.
            polling.CharacterMoved += characterId =>
            {
                // A route sent from the Route Planner follows the character: the step they are on, and cleared on
                // arrival, so what is ahead is right even while no intel alarm is reading it. Then the alarms.
                var factory = Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                _ = Task.Run(async () =>
                {
                    try { await EveConsole.Services.Intel.CharacterRouteStore.FollowStatusAsync(factory, characterId); }
                    catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("CharacterRoutes", "follow", ex); }
                    await Services.GetRequiredService<AlarmService>().TriggerAsync("intel");
                });
            };

            // A route just sent from the Route Planner is watched ahead from now: evaluated at once.
            EveConsole.Services.Intel.CharacterRouteStore.Saved += () =>
                _ = Services.GetRequiredService<AlarmService>().TriggerAsync("intel");

            // And when the chat log moves one first ("Channel changed to Local", seconds before ESI's
            // location does), as the intel snapshot sees it. On the worker only: every PC reads its
            // own snapshot, and one nudge is enough.
            Services.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>().OwnMoved += () =>
            {
                if (intel.IsWorker) _ = Services.GetRequiredService<AlarmService>().TriggerAsync("intel");
            };

            // And a store order's state is worked out by the fulfilment pass — which the store
            // mail runs the moment it books an order — so the store-order alarms follow the pass.
            // The web sites do NOT follow the pass: it runs every half minute and after every
            // poll of jobs, contracts and assets, and nudging the site sync from here had every
            // site called every few seconds whatever interval its store was set to. What the
            // pass works out goes out with the store's next call, within its interval; only an
            // owner's own action (a setting, an approval, Sync now, a deploy) calls at once.
            Services.GetRequiredService<OrderFulfilmentService>().AfterPass = async ct =>
                await Services.GetRequiredService<AlarmService>().TriggerAsync("store_order", ct);

            // And the pass is worth running the moment ESI has brought in what it reads, rather
            // than at its own next interval: a contract or a job shows against its order seconds
            // after the poll that saw it.
            polling.EndpointPolled += key =>
            {
                if (key is "char.industry.jobs" or "corp.industry.jobs"
                        or "char.contracts"     or "corp.contracts"
                        or "char.assets"        or "corp.assets")
                    Services.GetRequiredService<OrderFulfilmentService>().Nudge();
            };

            zkbFirehose   = Services.GetRequiredService<ZkillboardFirehoseService>();
            zkbBackfill   = Services.GetRequiredService<ZkillboardBackfillService>();
            zkbPost       = Services.GetRequiredService<ZkillboardPostService>();

            // Record what each refreshed token actually grants. The stored scope list used to be
            // the set requested at login, which is a different thing: a login reusing an existing
            // SSO authorisation can return a token scoped to the earlier grant, and the UI would
            // still show every scope as held while ESI answered 401. Writing it on refresh rather
            // than only at login means characters authorised before this correct themselves, since
            // tokens renew lazily about every twenty minutes of use — no re-authorising needed.
            //
            // The refresh token comes along for the same reason: if the SSO ever hands back a new
            // one, the copy in the database is the only one that survives a restart.
            var esiClient = Services.GetRequiredService<EsiClient>();
            // A setting that did not stick, said out loud. AppConfig refuses to write when it
            // could not read the file first — the alternative is writing one field and a great
            // many nulls over somebody's settings — and this is where that refusal becomes
            // visible rather than being a change that quietly did not happen.
            AppConfig.WriteRefused = reason =>
            {
                try { Services.GetRequiredService<AppErrorLogger>().Log("AppConfig", "settings not saved", reason); }
                catch { }
            };

            // Names in the interface language that could not be read, said out loud for the same
            // reason: the screens quietly staying in English is otherwise all anybody would see.
            SdeNames.LoadFailed = reason =>
            {
                try { Services.GetRequiredService<AppErrorLogger>().Log("SdeNames", "names not loaded", reason); }
                catch { }
            };
            SdeTexts.LoadFailed = reason =>
            {
                try { Services.GetRequiredService<AppErrorLogger>().Log("SdeTexts", "description not read", reason); }
                catch { }
            };

            // The move out of the install folder runs before there is a log to write to; what it
            // could not do is said here, once per start until it succeeds.
            if (AppConfig.DataMoveProblem is { } moveProblem)
            {
                try { Services.GetRequiredService<AppErrorLogger>().Log("AppConfig", "data not moved out of the install folder", moveProblem); }   // NOSONAR - Log on purpose: it starts the write and does not hold start-up for it.
                catch { }
            }

            esiClient.AfterTokenRefreshed = async (ownerId, ownerType, scopes, refreshToken) =>
            {
                var joined = string.Join(' ', scopes);
                await using var db = await Services
                    .GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();

                if (ownerType == "corporation")
                    await db.Corporations.Where(c => c.Id == (int)ownerId && c.GrantedScopes != joined)
                            .ExecuteUpdateAsync(s => s.SetProperty(c => c.GrantedScopes, joined));
                else
                    await db.Characters.Where(c => c.Id == ownerId && c.GrantedScopes != joined)
                            .ExecuteUpdateAsync(s => s.SetProperty(c => c.GrantedScopes, joined));

                // ⚠️ Only a token that is present AND different: a reply without one must not
                // blank the stored token, and an owner already retired (RefreshToken "") must
                // not be quietly revived by a refresh that was in flight when it was.
                if (refreshToken.Length == 0) return;
                if (ownerType == "corporation")
                    await db.Corporations.Where(c => c.Id == (int)ownerId && c.RefreshToken != "" && c.RefreshToken != refreshToken)
                            .ExecuteUpdateAsync(s => s.SetProperty(c => c.RefreshToken, refreshToken));
                else
                    await db.Characters.Where(c => c.Id == ownerId && c.RefreshToken != "" && c.RefreshToken != refreshToken)
                            .ExecuteUpdateAsync(s => s.SetProperty(c => c.RefreshToken, refreshToken));
            };

            // A refresh token the SSO refuses (invalid_grant) is dead: expired, revoked on the
            // account's third-party page, or superseded. Retire it — clear it, so every roster
            // query drops the owner and nothing asks the SSO again — and keep the reason, which
            // is what Settings → ESI Tokens and the status bar show. One error-log entry says so
            // in words, in place of the 400 every poll used to write.
            esiClient.TokenRevoked = async (ownerId, ownerType, reason) =>
            {
                await using var db = await Services
                    .GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();

                string name;
                if (ownerType == "corporation")
                {
                    name = await db.Corporations.Where(c => c.Id == (int)ownerId).Select(c => c.Name).FirstOrDefaultAsync() ?? ownerId.ToString();
                    await db.Corporations.Where(c => c.Id == (int)ownerId)
                            .ExecuteUpdateAsync(s => s.SetProperty(c => c.RefreshToken, "")
                                                      .SetProperty(c => c.TokenError, reason));
                }
                else
                {
                    name = await db.Characters.Where(c => c.Id == ownerId).Select(c => c.Name).FirstOrDefaultAsync() ?? ownerId.ToString();
                    await db.Characters.Where(c => c.Id == ownerId)
                            .ExecuteUpdateAsync(s => s.SetProperty(c => c.RefreshToken, "")
                                                      .SetProperty(c => c.TokenError, reason));
                }

                Services.GetRequiredService<AppErrorLogger>().Log("EsiAuth", $"{ownerType} {name}",   // NOSONAR - Log on purpose: it starts the write and does not hold the handler for it.
                    $"The SSO refused this {ownerType}'s refresh token; polling for it has stopped. Re-authorise it in Settings → ESI Tokens.",
                    reason);
            };

            var buildCostService = Services.GetRequiredService<BuildCostService>();
            var reprService      = Services.GetRequiredService<ReprocessingValueService>();
            var typePriceHistory = Services.GetRequiredService<TypePriceHistoryService>();
            marketPricing.AfterRefresh        = ct => buildCostService.RunAfterMarketRefreshAsync(ct);
            // Fill price gaps first, work out what everything reprocesses to at those prices, then
            // snapshot today's per-type prices (market, build and reprocessing now final). One
            // handler, in that order: the event is a multicast delegate, and separate handlers
            // would run side by side with only the last one awaited.
            buildCostService.AfterRecalculate += async ct =>
            {
                await marketPricing.FillAllGapsAsync(ct);
                await reprService.RecalculateAllAsync(ct);
                await typePriceHistory.RecalculateAsync(ct);
            };

            // LP values are priced off the market, so they follow the same trigger as build
            // costs — and run after the gap fill above, so they see final prices rather than
            // the holes it just closed.
            var lpValues = Services.GetRequiredService<LpValueService>();
            buildCostService.AfterRecalculate += ct => lpValues.RecalculateAsync(ct);

            // Contract prices refresh on their own loop — re-snapshot when they do. LP
            // valuation falls back to contract prices where an item has no market price, so
            // it has the same reason to re-run.
            contracts.AfterPricing += ct => typePriceHistory.RecalculateAsync(ct);
            contracts.AfterPricing += ct => lpValues.RecalculateAsync(ct);

            // Desktop only: a worker has no lifetime to hang this on, and stops through its own
            // signal handler instead — see Program.RunHeadless and WindowsServiceHost.
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.ShutdownRequested += async (_, e) =>
            {
                e.Cancel = true;
                var tasks = new List<Task>();
                if (polling       is not null) tasks.Add(polling.StopAsync());
                if (marketPricing is not null) tasks.Add(marketPricing.StopAsync());
                if (marketHistory is not null) tasks.Add(marketHistory.StopAsync());
                if (contracts     is not null) tasks.Add(contracts.StopAsync());
                if (lpStore       is not null) tasks.Add(lpStore.StopAsync());
                tasks.Add(Services.GetRequiredService<EveConsole.Services.Jabber.JabberService>().StopAsync());
                tasks.Add(Services.GetRequiredService<EveConsole.Services.Mumble.MumbleService>().StopAsync());
                tasks.Add(Services.GetRequiredService<EveConsole.Services.Irc.IrcService>().StopAsync());
                _mumbleOverlay?.Close();
                if (gameLogs      is not null) tasks.Add(gameLogs.StopAsync());
                if (chatLogs      is not null) tasks.Add(chatLogs.StopAsync());
                tasks.Add(Services.GetRequiredService<EveConsole.Services.ClientLayouts.ClientLayoutService>().StopAsync());
                await Task.WhenAll(tasks);
                Services.GetRequiredService<Views.ClientPanelHost>().CloseAll();

                // ⚠️ After the pollers, never before. Releasing first would invite another
                // client to start polling while this one is still finishing a pass, which is
                // precisely the overlap the lease exists to prevent. The server would drop the
                // lock on exit anyway; doing it here is what makes a handover take a tick
                // instead of however long the OS takes to notice the process is gone.
                Services.GetRequiredService<WorkerLease>().Stop();
                Services.GetRequiredService<ClientSignals>().Stop();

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
        }

        // ── Who owns the background work, and therefore the schema? ────────────
        //
        // ⚠️ Bringing the schema up IS the start of background processing, so the right to do it
        // belongs to whichever client holds the worker lease — not to whoever happened to start
        // first. Asked here, before the database is touched, because everything after it depends
        // on the answer.
        var lease = Services.GetRequiredService<WorkerLease>();

        // ⚠️ Read BEFORE the lease is taken, and the order is not cosmetic. Taking the lease stamps
        // this build's version into that same row — so reading afterwards would hand every leader
        // its own version back and the "database is ahead" check below could never once fire.
        //
        // ⚠️ The RECORDED version, not a live worker's. It names the last build that owned the
        // background processing, which is the build the schema was made by, and that is still the
        // right answer when nothing is running now. It is, in effect, the database's own version.
        //
        // On SQLite there is no lease row; the file records its own version (DatabaseVersion), and
        // a file from before it did reads as "unrecorded" — older, and asked about below.
        var workerStatus = await WorkerLease.ReadStatusAsync();
        string? dbVersion;
        var unrecorded = false;
        if (DbEngine.IsPostgres)
            dbVersion = workerStatus?.Version;
        else
        {
            var lite = DatabaseVersion.ReadSqlite(AppConfig.GetDbPath());
            dbVersion  = lite?.Version;
            unrecorded = lite is { Fresh: false, Version: null };
        }

        // ── An older database is upgraded only when the user says so ──────────
        //
        // ⚠️ Asked BEFORE the lease is taken, and that order is the whole point. Winning the lease
        // stamps this build's version into the database (WorkerLease.ClaimAsync), and every step
        // after it brings the schema up — so a "no" given any later would leave the database half
        // moved to a version the user declined. Nothing above this line has written to it.
        //
        // Not asked when another client is already running the background work: it keeps the
        // lease, this client could not upgrade anything, and the version check below stops it.
        {
            _ = Version.TryParse(dbVersion ?? "", out var dbOld);
            _ = Version.TryParse(AppVersion.Number, out var appNow);
            var older = unrecorded || (dbOld is not null && appNow is not null && dbOld < appNow);
            var heldElsewhere = workerStatus is not null && WorkerLease.IsLive(workerStatus);

            // Nor when this client is set never to run them: it could not upgrade anything either.
            if (older && !heldElsewhere && !WorkerLease.StandsAside)
            {
                var from  = dbVersion ?? ShellText.DatabaseVersionUnrecorded;
                var where = DescribeDatabase();

                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime asking)
                {
                    var question = new Views.ConfirmDialog(
                        string.Format(ShellText.UpgradeDatabaseQuestion, from, AppVersion.Number, where),
                        title: ShellText.UpgradeDatabaseTitle);

                    if (!await AskAsync(question, splash))
                    {
                        // ⚠️ The file log, not the error log: the error log is a table in the very
                        // database the user just declined to have changed.
                        ServiceLog.Write($"database upgrade declined — {from} → {AppVersion.Number}, {where}; exiting without changing it");
                        asking.Shutdown();
                        return;
                    }
                    ServiceLog.Write($"database upgrade confirmed — {from} → {AppVersion.Number}, {where}");
                }
                else
                {
                    // Headless has nobody to ask. A service is updated unattended, and refusing here
                    // would stop the background work for good after every update; it goes ahead,
                    // and says so where its operator will look.
                    await Console.Error.WriteLineAsync($"EVE Console: upgrading the database from {from} to {AppVersion.Number} ({where}).");
                    ServiceLog.Write($"database upgrade (headless) — {from} → {AppVersion.Number}, {where}");
                }
            }
        }

        // Which database, for the question above: the server and database name on PostgreSQL —
        // never the password — or the file's path.
        static string DescribeDatabase()
        {
            if (!DbEngine.IsPostgres) return AppConfig.GetDbPath();
            try
            {
                var b = new Npgsql.NpgsqlConnectionStringBuilder(AppConfig.GetPostgresConnection() ?? "");
                return $"PostgreSQL {b.Host}/{b.Database}";
            }
            catch { return "PostgreSQL"; }
        }

        // A yes/no before the main window exists: over the splash when there is one, on its own
        // when there is none.
        static async Task<bool> AskAsync(Views.ConfirmDialog dialog, Avalonia.Controls.Window? owner)
        {
            if (owner is not null) return await dialog.ShowDialog<bool>(owner);
            var closed = new TaskCompletionSource<bool>();
            dialog.Closed += (_, _) => closed.TrySetResult(dialog.Confirmed);
            dialog.WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterScreen;
            dialog.Show();
            return await closed.Task;
        }

        var ownsSchema = await lease.AcquireAsync();
        var skipSchema = !ownsSchema;

        // ⚠️ What counts as fatal depends on whether anybody else is already running the
        // background processes, because that is what decides whether this client may move the
        // schema at all.
        //
        // Nothing running, so this client took the lease: only a database AHEAD of this build is
        // fatal. It carries schema changes this build knows nothing about, and migrating never
        // moves a schema backwards. A database BEHIND it is the upgrade — this client applies its
        // changes and stamps its own version — and that path must stay open or a database can
        // never move forward at all.
        //
        // Somebody else is running them, so this client may not touch the schema: then ANY
        // mismatch is fatal, in both directions. Behind the database is the case above. Ahead of
        // it is just as bad and far more likely — a build normally ships with schema changes, none
        // of them have been made, and this client cannot make them.
        {
            // Parsed separately rather than in one &&: short-circuiting would leave the second out
            // parameter unassigned, and both are read below.
            _ = Version.TryParse(dbVersion ?? "", out var dbV);
            _ = Version.TryParse(AppVersion.Number, out var appV);

            var fatal = dbV is not null && appV is not null
                     && (skipSchema
                            ? dbVersion != AppVersion.Number   // not ours to fix, either way
                            : dbV > appV);                     // ours to upgrade, but never to undo

            if (fatal)
            {
                // ⚠️ Fatal, with nothing to click past. Neither direction fails loudly if it is
                // allowed to run — both fail as scattered features quietly not working, which
                // costs far more to diagnose than not starting does.
                var why = dbV > appV
                    ? $"""
                       A newer build has already changed this database in ways this one knows nothing about, and schema changes only ever move forward.

                       Update this client to {dbVersion} or later.
                       """
                    : $"""
                       Another client is running the background processes on {dbVersion}, and only that client may change the schema. The changes this build expects have not been made, so much of it would not work.

                       Update the client running the background processes to {AppVersion.Number}, or close it and start this one first so that it takes over and applies them.
                       """;

                var message =
                    $"""
                     This database is at version {dbVersion}, and this client is {AppVersion.Number}.

                     {why}
                     """;

                errorLogger.Log("Startup",
                    dbV > appV ? "database is ahead of this build" : "background processes are on an older build",
                    new InvalidOperationException(
                        $"database is at {dbVersion}, this client is {AppVersion.Number}"));

                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime stopping)
                {
                    splash?.ReportProgress(0, ShellText.SplashStoppingMismatch);

                    // ⚠️ A database AHEAD of this build is the one mismatch this client can fix by
                    // itself, and it is the one every client meets when another upgrades a shared
                    // database first. The updater lives in the main window, which a stopped client
                    // never reaches, so this looks for the release there and then and offers it.
                    // The other direction is another client's to fix: a plain stop, as before.
                    //
                    // ⚠️ The dialog says `message` again, in the interface's language; the console
                    // line below keeps the English, as every log line does. A change to one is a
                    // change to the other.
                    // ⚠️ Set never to run the background work, this client can't move the schema even with nobody
                    // else running, and can't reach Settings to change that: told where the setting is kept.
                    Avalonia.Controls.Window dialog = dbV > appV
                        ? new UpdateRequiredDialog(
                            string.Format(ShellText.VersionMismatchDatabaseAhead, dbVersion, AppVersion.Number),
                            dbV!, errorLogger)
                        : WorkerLease.StandsAside
                        ? new FatalDialog(ShellText.VersionMismatchHeading,
                            string.Format(ShellText.VersionMismatchStandingAside, dbVersion, AppVersion.Number, AppConfig.ConfigFilePath))
                        : new FatalDialog(ShellText.VersionMismatchHeading,
                            string.Format(ShellText.VersionMismatchWorkerBehind, dbVersion, AppVersion.Number));

                    await ShowAndWaitAsync(dialog, splash);
                    stopping.Shutdown();
                }
                else
                {
                    // Headless, or anything else with nowhere to draw. ⚠️ A non-zero code, so a
                    // service manager sees a failed start rather than a clean one. Whether an update
                    // exists is the next thing whoever reads this will need, so it is said here too.
                    await Console.Error.WriteLineAsync(message);
                    if (dbV > appV)
                        await Console.Error.WriteLineAsync(await AppUpdater.DescribeForLogAsync(dbV!, errorLogger));
                    Environment.Exit(1);
                }

                return;
            }
        }

        // ⚠️ The same question asked of the tables themselves, by a client that may not change the
        // schema. Versions only tell builds apart that have been numbered apart: a build from the
        // same version with a table added — any development build — passed the check above, found
        // its table missing, and failed inside the worklist generators instead ("relation
        // CourierCargo does not exist", four of them at once), which is exactly the scattered
        // breakage the version check exists to prevent. Every table the model maps must be there.
        if (skipSchema && DbEngine.IsPostgres && await MissingTablesAsync() is { Count: > 0 } missing)
        {
            var list = string.Join(", ", missing.Take(8)) + (missing.Count > 8 ? ", …" : "");
            errorLogger.Log("Startup", "the database lacks tables this build expects",
                new InvalidOperationException($"missing tables: {string.Join(", ", missing)}"));

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime stopping)
            {
                splash?.ReportProgress(0, ShellText.SplashStoppingMismatch);
                await ShowAndWaitAsync(new FatalDialog(ShellText.VersionMismatchHeading,
                                                       string.Format(ShellText.SchemaBehindWorker, list)), splash);
                stopping.Shutdown();
            }
            else
            {
                await Console.Error.WriteLineAsync(
                    $"EVE Console: this build expects tables the database does not have ({list}). " +
                    "Another client is running the background processes, and only it may change the schema: " +
                    "update it to this build, or stop it and start this one first.");
                Environment.Exit(1);
            }
            return;
        }

        // The model's tables the database does not have. Empty when it cannot be told — the check
        // itself never stops a start.
        async Task<List<string>> MissingTablesAsync()
        {
            try
            {
                using var scope = Services.CreateScope();
                var db       = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var expected = db.Model.GetEntityTypes().Select(e => e.GetTableName()).OfType<string>()
                    .Append(SharedLogins.Table).Distinct();   // ⚠️ Not in the model, and logins cannot be read without it.
                var have     = (await db.Database.SqlQueryRaw<string>(
                        """SELECT table_name AS "Value" FROM information_schema.tables WHERE table_schema = current_schema()""")
                    .ToListAsync()).ToHashSet();
                return [.. expected.Where(t => !have.Contains(t)).OrderBy(t => t, StringComparer.Ordinal)];
            }
            catch (Exception ex)
            {
                errorLogger.Log("Startup", "checking the database's tables", ex);
                return [];
            }
        }

        static Task ShowAndWaitAsync(Avalonia.Controls.Window dialog, Avalonia.Controls.Window? owner)
        {
            if (owner is not null) return dialog.ShowDialog(owner);
            var closed = new TaskCompletionSource();
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterScreen;
            dialog.Show();
            return closed.Task;
        }

        // ── Heavy startup on a thread-pool thread ──────────────────────────────
        await Task.Run(() =>
        {
        p.Report((5, ShellText.SplashInitializingDatabase));
        // Ensure the database is created / migrated
        //
        // ⚠️ Only the client holding the worker lease reaches here with skipSchema false, and that
        // is the whole of the concurrency story. Bringing the schema up IS the start of background
        // processing, so the lease already serialises it: several clients can be pointed at one
        // database and start together — after a host reboots, say — and exactly one of them holds
        // the right to issue DDL. The rest have already checked the recorded version, found it
        // matches, and leave the schema alone.
        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // ⚠️ A zero-byte database file is worse than none. EF's EnsureCreated() opens it
            // read-only to learn that it exists, the WAL pragma is then set on an empty file,
            // and every write from there on answers "attempt to write a readonly database" —
            // on this start and on every start after it, since nothing ever gets written. The
            // file holds nothing, so it goes, and EnsureCreated() builds a real one. A process
            // that died between creating the file and writing its first page leaves exactly this.
            if (!DbEngine.IsPostgres) SqliteFile.DiscardIfEmpty(AppConfig.GetDbPath());

            // What the SDE and Hobo tables hold BEFORE anything below touches them. Compared
            // again at the end: growth means a column or table this pass added and left empty,
            // and the import that fills it is kicked off once the window is up. See
            // SchemaFingerprint for why this is measured rather than reported.
            var sdeBefore  = SchemaFingerprint.ColumnsUnder(db, "Sde");
            var hoboBefore = SchemaFingerprint.ColumnsUnder(db, "Hobo");

            // skipSchema can only be true on PostgreSQL — it takes a second live client to set it
            // — so the SQLite patch below needs no guard of its own.
            if (!skipSchema) db.Database.EnsureCreated();

            // ⚠️ Everything below belongs to SQLite alone, and is skipped wholesale on a
            // server. Of its 158 CREATE TABLE statements 156 duplicate a table EnsureCreated has
            // already built, and its 116 ALTER TABLE patches exist to carry old files forward —
            // dead code on any database created today. It could not be run here regardless: 47 of
            // them use AUTOINCREMENT, which PostgreSQL rejects at parse time even under IF NOT
            // EXISTS, so a table that already exists would still fail.
            //
            // What is genuinely load-bearing — 45 hand-made indexes, two non-entity tables and
            // the seed rows — lives in PostgresSchema, in that engine's spelling.
            if (DbEngine.IsPostgres)
            {
                if (!skipSchema) PostgresSchema.Apply(db, p);
            }
            else
            {

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SdeDogmaAttributeCategories" (
                        "CategoryId" INTEGER NOT NULL PRIMARY KEY,
                        "Name"       TEXT    NOT NULL
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SdeBuildInfos" (
                        "Id"          INTEGER NOT NULL CONSTRAINT "PK_SdeBuildInfos" PRIMARY KEY,
                        "BuildNumber" INTEGER NOT NULL,
                        "ReleaseDate" TEXT    NOT NULL,
                        "ImportedAt"  TEXT    NOT NULL
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "BackgroundWorkerStatus" (
                        "Id"            INTEGER NOT NULL CONSTRAINT "PK_BackgroundWorkerStatus" PRIMARY KEY,
                        "Version"       TEXT    NOT NULL DEFAULT '',
                        "HostName"      TEXT    NOT NULL DEFAULT '',
                        "ProcessId"     INTEGER NOT NULL DEFAULT 0,
                        "Headless"      INTEGER NOT NULL DEFAULT 0,
                        "LeaseTakenUtc" TEXT    NOT NULL DEFAULT '',
                        "HeartbeatUtc"  TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WorkerActivity" (
                        "Key"        TEXT    NOT NULL CONSTRAINT "PK_WorkerActivity" PRIMARY KEY,
                        "Status"     TEXT    NOT NULL DEFAULT '',
                        "Running"    INTEGER NOT NULL DEFAULT 0,
                        "LastRunUtc" TEXT    NULL,
                        "NextRunUtc" TEXT    NULL,
                        "Count"      INTEGER NULL,
                        "UpdatedUtc" TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "Corporations" (
                        "Id"                   INTEGER NOT NULL CONSTRAINT "PK_Corporations" PRIMARY KEY,
                        "Name"                 TEXT    NOT NULL,
                        "Ticker"               TEXT    NOT NULL,
                        "AuthCharacterId"      INTEGER NOT NULL,
                        "RefreshToken"         TEXT    NOT NULL DEFAULT '',
                        "GrantedScopes"        TEXT    NOT NULL DEFAULT '',
                        "AccessTokenExpiresAt" TEXT,
                        "IsPersonal"           INTEGER NOT NULL DEFAULT 0,
                        "LastUpdated"          TEXT    NOT NULL
                    )
                    """);
                // Net worth history — one row per owner per UTC day
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "NetWorthSnapshots" (
                        "OwnerId"            INTEGER NOT NULL,
                        "OwnerType"          TEXT    NOT NULL,
                        "Date"               TEXT    NOT NULL,
                        "AssetValue"         REAL    NOT NULL DEFAULT 0,
                        "IndustryJobValue"   REAL    NOT NULL DEFAULT 0,
                        "WalletBalance"      REAL    NOT NULL DEFAULT 0,
                        "SellOrderValue"     REAL    NOT NULL DEFAULT 0,
                        "BuyOrderEscrow"     REAL    NOT NULL DEFAULT 0,
                        "ContractCollateral" REAL    NOT NULL DEFAULT 0,
                        "ContractValue"      REAL    NOT NULL DEFAULT 0,
                        "Total"              REAL    NOT NULL DEFAULT 0,
                        "ComputedAt"         TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("OwnerId", "OwnerType", "Date")
                    )
                    """);

                // Per-type price history — one row per TypeId per UTC day (market / build / contract).
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "TypePriceSnapshots" (
                        "TypeId"        INTEGER NOT NULL,
                        "Date"          TEXT    NOT NULL,
                        "MarketValue"   REAL,
                        "BuildCost"     REAL,
                        "ContractPrice" REAL,
                        "ReprocessValue" REAL,
                        "ComputedAt"    TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("TypeId", "Date")
                    )
                    """);
                // The reprocessing value came later; a database from before gets the column here.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TypePriceSnapshots" ADD COLUMN "ReprocessValue" REAL"""); } catch { }
                // …and the acquisition cost after that.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TypePriceSnapshots" ADD COLUMN "AcquisitionCost" REAL"""); } catch { }

                // What our own purchases paid per unit over the acquisition period; rebuilt whole
                // before each daily price snapshot (AcquisitionCosts).
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "AcquisitionCosts" (
                        "TypeId"    INTEGER NOT NULL PRIMARY KEY,
                        "UnitCost"  REAL    NOT NULL DEFAULT 0,
                        "Units"     INTEGER NOT NULL DEFAULT 0,
                        "TotalCost" REAL    NOT NULL DEFAULT 0,
                        "Purchases" INTEGER NOT NULL DEFAULT 0,
                        "Days"      INTEGER NOT NULL DEFAULT 30,
                        "UpdatedAt" TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                // Order Tracker — user-entered outgoing orders.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "TrackedOrders" (
                        "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "TypeId"        INTEGER NOT NULL DEFAULT 0,
                        "Units"         INTEGER NOT NULL DEFAULT 1,
                        "Buyer"         TEXT    NOT NULL DEFAULT '',
                        "EstimatedDate" TEXT,
                        "PurchasePrice" REAL    NOT NULL DEFAULT 0,
                        "Status"        TEXT    NOT NULL DEFAULT 'pending',
                        "CreatedAt"     TEXT    NOT NULL DEFAULT '',
                        -- ⚠️ Listed here as well as in the ALTERs below. A fresh install creates the
                        -- table complete and never runs an ALTER; omitting a column here is what makes
                        -- a new install crash on a NOT NULL insert while the dev machine stays fine.
                        "BuyerId"       INTEGER NOT NULL DEFAULT 0,
                        "BuyerType"     TEXT    NOT NULL DEFAULT '',
                        "FulfilmentSource" TEXT NOT NULL DEFAULT '',
                        "LinkedJobId"      INTEGER NULL,
                        "LinkedJobIds"     TEXT    NOT NULL DEFAULT '',
                        "StockOnHand"      INTEGER NOT NULL DEFAULT 0,
                        "UnitsInBuild"     INTEGER NOT NULL DEFAULT 0,
                        "LinkedContractId" INTEGER NULL,
                        "LinkedContracts"  TEXT    NOT NULL DEFAULT '',
                        "UnitsDelivered"   INTEGER NOT NULL DEFAULT 0,
                        "UnitsContracted"  INTEGER NOT NULL DEFAULT 0,
                        "CompletedOn"      TEXT NULL,
                        "StoreId"          INTEGER NOT NULL DEFAULT 0,
                        "OrderRef"         TEXT    NOT NULL DEFAULT '',
                        "NotifiedState"    TEXT    NOT NULL DEFAULT '',
                        "ContractToId"     INTEGER NOT NULL DEFAULT 0,
                        "ContractToName"   TEXT    NOT NULL DEFAULT '',
                        "ContractToType"   TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                // Hand-marked to jump the queue, for an order whose urgency the estimated date does
                // not capture. Everything it needs outranks every other order.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "IsPriority" INTEGER NOT NULL DEFAULT 0"""); } catch { }

                // Orders that arrived by EVE mail: which shop took them, and what ties the rows of
                // one multi-item order together. Zero and empty on everything entered by hand.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "StoreId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "OrderRef" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "NotifiedState" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // Who the contract is made out to, when that is not the buyer.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "ContractToId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "ContractToName" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "ContractToType" TEXT NOT NULL DEFAULT ''"""); } catch { }

                // The buyer became a picked character or corporation rather than typed text. Existing
                // rows keep their name with a zero id and simply do not link until re-picked.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "BuyerId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "BuyerType" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // Where each pending order is expected to come from, and what delivered it. Filled by
                // OrderFulfilmentService; see the CREATE TABLE above for why they are listed twice.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "FulfilmentSource" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "LinkedJobId" INTEGER NULL"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "LinkedJobIds" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "StockOnHand" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "UnitsInBuild" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "LinkedContractId" INTEGER NULL"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "CompletedOn" TEXT NULL"""); } catch { }
                // The web site's id for an order placed there.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "WebOrderId" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "MailUpdates" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                // An order delivered over several contracts: each with the units it carries, and how
                // many of the order have been accepted and how many are waiting on the buyer.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "LinkedContracts" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "UnitsDelivered" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "UnitsContracted" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                // Orders off a store's Buy listing: the side, the listing, and what the
                // contracts ask. Mirrored for PostgreSQL in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "Side" TEXT NOT NULL DEFAULT 'sell'"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "PostingId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "ContractedPrice" REAL NOT NULL DEFAULT 0"""); } catch { }


                // Sale Posting — postings → sections → items (see SalePostingModels.cs)
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "OrderLabels" (
                        "OrderId" INTEGER NOT NULL,
                        "Label"   TEXT    NOT NULL,
                        PRIMARY KEY ("OrderId", "Label")
                    )
                    """);
                // Filtering is by label, so that is the way the index has to read.
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_OrderLabels_Label" ON "OrderLabels" ("Label")
                    """);
                // The same labels, on the sales side. Keyed like SaleExclusions because a sale has no
                // row of its own — it is a wallet transaction or a contract, identified by both.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SaleLabels" (
                        "Kind"   TEXT    NOT NULL,
                        "SaleId" INTEGER NOT NULL,
                        "Label"  TEXT    NOT NULL,
                        PRIMARY KEY ("Kind", "SaleId", "Label")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_SaleLabels_Label" ON "SaleLabels" ("Label")
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "Stores" (
                        "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"          TEXT    NOT NULL DEFAULT '',
                        "CharacterId"   INTEGER NOT NULL DEFAULT 0,
                        "CharacterName" TEXT    NOT NULL DEFAULT '',
                        "PostingId"     INTEGER NOT NULL DEFAULT 0,
                        "Language"      TEXT    NOT NULL DEFAULT '',
                        -- ⚠️ Both default to the closed position. A shop that served everyone the
                        -- moment it was created would start answering strangers before its owner had
                        -- decided that was wanted, and a mail cannot be unsent.
                        "SenderPolicy"  TEXT    NOT NULL DEFAULT 'List',
                        "Enabled"       INTEGER NOT NULL DEFAULT 0,
                        "ListenFrom"    TEXT    NOT NULL DEFAULT '',
                        "IsDeleted"     INTEGER NOT NULL DEFAULT 0,
                        "OrderLabels"        TEXT NOT NULL DEFAULT '',
                        "UseCustomUsage"     INTEGER NOT NULL DEFAULT 0,
                        "CustomUsage"        TEXT NOT NULL DEFAULT '',
                        "Info"               TEXT NOT NULL DEFAULT '',
                        "MessageHeader"      TEXT NOT NULL DEFAULT '',
                        "MessageHeaderColor" TEXT NOT NULL DEFAULT '',
                        "MessageFooter"      TEXT NOT NULL DEFAULT '',
                        "MessageFooterColor" TEXT NOT NULL DEFAULT '',
                        "AutoEstimateInStock" INTEGER NOT NULL DEFAULT 1,
                        "AutoEstimateDays"    INTEGER NOT NULL DEFAULT 1,
                        "LimitEnabled"        INTEGER NOT NULL DEFAULT 0,
                        "LimitUnits"          INTEGER NOT NULL DEFAULT 1,
                        "LimitScope"          TEXT    NOT NULL DEFAULT 'type',
                        "LimitPeriod"         TEXT    NOT NULL DEFAULT 'all',
                        "LimitPeriodCount"    INTEGER NOT NULL DEFAULT 1,

                        "WebEnabled"          INTEGER NOT NULL DEFAULT 0,
                        "WebUrl"              TEXT    NOT NULL DEFAULT '',
                        "WebSecret"           TEXT    NOT NULL DEFAULT '',
                        "WebTheme"            TEXT    NOT NULL DEFAULT 'dark',
                        "WebBuyerMaySwitch"   INTEGER NOT NULL DEFAULT 1,
                        "WebThemes"           TEXT    NOT NULL DEFAULT '',
                        "WebMailUpdates"      INTEGER NOT NULL DEFAULT 1,
                        "WebPollMinutes"      INTEGER NOT NULL DEFAULT 5,
                        "WebBlurb"            TEXT    NOT NULL DEFAULT '',
                        "WebCursor"           INTEGER NOT NULL DEFAULT 0,
                        "WebGeneration"       TEXT    NOT NULL DEFAULT '',
                        "WebSiteVersion"      TEXT    NOT NULL DEFAULT '',
                        "WebLastSyncAt"       TEXT    NULL,
                        "WebLastError"        TEXT    NOT NULL DEFAULT '',
                        "WebCloudflareAccountId" TEXT NOT NULL DEFAULT '',
                        "WebWorkerName"       TEXT    NOT NULL DEFAULT '',
                        "WebCustomHostname"   TEXT    NOT NULL DEFAULT '',
                        "WebEveClientId"      TEXT    NOT NULL DEFAULT '',
                        "WebEveClientSecret"  TEXT    NOT NULL DEFAULT '',


                        "CreatedAt"     TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                // ⚠️ Listed in the CREATE above AND altered in here, like every other column added
                // after a table shipped. The CREATE only runs on an install that has never had the
                // table; anyone who ran the previous build already has Stores without this column,
                // and IF NOT EXISTS silently does nothing for them. That is the whole trap: it works
                // on a fresh machine and fails on every existing one.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "ListenFrom" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // Deleting a store hides it rather than removing the row, so orders and messages
                // that point at it still resolve.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "IsDeleted" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                // An expected date for orders filled from stock, which have no job to take one from.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "AutoEstimateInStock" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "AutoEstimateDays" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitEnabled" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitUnits" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitScope" TEXT NOT NULL DEFAULT 'type'"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitPeriod" TEXT NOT NULL DEFAULT 'all'"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitPeriodCount" INTEGER NOT NULL DEFAULT 1"""); } catch { }

                // Text the shop puts on every mail it sends, with a colour each.
                // Labels put on every order this store takes.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "OrderLabels" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "UseCustomUsage" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "CustomUsage" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "Info" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "MessageHeader" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "MessageHeaderColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "MessageFooter" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "MessageFooterColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // The web channel. Every column has a default, so an older build that never
                // reads them keeps working against an upgraded database.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebEnabled" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebUrl" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebSecret" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebTheme" TEXT NOT NULL DEFAULT 'dark'"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebBuyerMaySwitch" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebThemes" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebMailUpdates" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebPollMinutes" INTEGER NOT NULL DEFAULT 5"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebBlurb" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebCursor" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebGeneration" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebSiteVersion" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebLastSyncAt" TEXT NULL"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebLastError" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebCloudflareAccountId" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebWorkerName" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebCustomHostname" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebEveClientId" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebEveClientSecret" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // The language the shop speaks to buyers; empty for the app's own.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "Language" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // Who a Buy listing's contracts go to, and the store's listings. Mirrored for
                // PostgreSQL in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyAssigneeId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyAssigneeType" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyAssigneeName" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // Where those contracts are to be made, when the store says.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyLocationId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyLocationName" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // Every place, since a store can name several; empty reads as the one above.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyLocations" TEXT NOT NULL DEFAULT ''"""); } catch { }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "StorePostings" (
                        "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "StoreId"   INTEGER NOT NULL DEFAULT 0,
                        "PostingId" INTEGER NOT NULL DEFAULT 0,
                        "Ordinal"   INTEGER NOT NULL DEFAULT 0,
                        "Side"      TEXT    NOT NULL DEFAULT 'sell',
                        "Title"     TEXT    NOT NULL DEFAULT '',
                        "TrackNeed" INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_StorePostings_StoreId" ON "StorePostings" ("StoreId")
                    """);
                // A Buy listing that takes only what the worklist still needs. In the CREATE too.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "StorePostings" ADD COLUMN "TrackNeed" INTEGER NOT NULL DEFAULT 0"""); } catch { }


                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ScheduledTasks" (
                        "Id"               INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"             TEXT    NOT NULL DEFAULT '',
                        "Enabled"          INTEGER NOT NULL DEFAULT 1,
                        "Kind"             TEXT    NOT NULL DEFAULT 'weekly',
                        "IntervalMinutes"  INTEGER NOT NULL DEFAULT 60,
                        "DaysOfWeek"       INTEGER NOT NULL DEFAULT 127,
                        "TimeOfDayMinutes" INTEGER NOT NULL DEFAULT 0,
                        "DayOfMonth"       INTEGER NOT NULL DEFAULT 1,
                        "MonthOfYear"      INTEGER NOT NULL DEFAULT 1,
                        "SkipIfMissed"     INTEGER NOT NULL DEFAULT 0,
                        "TaskType"         TEXT    NOT NULL DEFAULT 'slack_post',
                        "Config"           TEXT    NOT NULL DEFAULT '',
                        "LastRunUtc"       TEXT    NULL,
                        "LastResult"       TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SlackWebhooks" (
                        "Id"   INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT    NOT NULL DEFAULT '',
                        "Url"  TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                // Discord's named webhooks, the same shape as Slack's. Mirrored in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "DiscordWebhooks" (
                        "Id"   INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT    NOT NULL DEFAULT '',
                        "Url"  TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "StoreSenders" (
                        "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "StoreId"    INTEGER NOT NULL DEFAULT 0,
                        "EntityId"   INTEGER NOT NULL DEFAULT 0,
                        "EntityType" TEXT    NOT NULL DEFAULT '',
                        "Name"       TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "StoreMails" (
                        "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "StoreId"   INTEGER NOT NULL DEFAULT 0,
                        "Direction" TEXT    NOT NULL DEFAULT 'in',
                        "MailId"    INTEGER NOT NULL DEFAULT 0,
                        "PartyId"   INTEGER NOT NULL DEFAULT 0,
                        "PartyName" TEXT    NOT NULL DEFAULT '',
                        "Subject"   TEXT    NOT NULL DEFAULT '',
                        "Body"      TEXT    NOT NULL DEFAULT '',
                        "Command"   TEXT    NOT NULL DEFAULT '',
                        "Outcome"   TEXT    NOT NULL DEFAULT '',
                        "Detail"    TEXT    NOT NULL DEFAULT '',
                        "OrderRef"  TEXT    NOT NULL DEFAULT '',
                        "At"        TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                // ⚠️ Deliberately NOT unique any more. It began as a unique index to stop a mail
                // being answered twice, but that put the rule in the wrong place: a reply that fails
                // because ESI refused it should be retried, and a unique row made the first failure
                // permanent. StoreMailService decides what may be retried — only the commands that
                // create nothing — and each attempt is a row, so the history is visible and the
                // attempt count is countable. Dropped first, because existing installs have the
                // unique version.
                db.Database.ExecuteSqlRaw("""DROP INDEX IF EXISTS "IX_StoreMails_In" """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_StoreMails_In"
                    ON "StoreMails" ("StoreId", "MailId", "Direction")
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_StoreMails_Store_At" ON "StoreMails" ("StoreId", "At")
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SalePostings" (
                        "Id"               INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"             TEXT    NOT NULL DEFAULT '',
                        "Scope"            TEXT    NOT NULL DEFAULT 'Everywhere',
                        "LocationId"       INTEGER,
                        "LocationName"     TEXT    NOT NULL DEFAULT '',
                        "PricingBasis"      TEXT    NOT NULL DEFAULT 'Build',
                        "PricePercent"      REAL    NOT NULL DEFAULT 110,
                        "MarketStationId"   INTEGER,
                        "MarketStationName" TEXT    NOT NULL DEFAULT '',
                        "MarketPriceType"   TEXT    NOT NULL DEFAULT 'Sell',
                        "ShowInStock"       INTEGER NOT NULL DEFAULT 1,
                        "ShowInBuild"       INTEGER NOT NULL DEFAULT 1,
                        "ShowReserved"      INTEGER NOT NULL DEFAULT 1,
                        "IncludeCompletionDate" INTEGER NOT NULL DEFAULT 0,
                        "OnlyPackaged"      INTEGER NOT NULL DEFAULT 0,
                        "ColorByState"      INTEGER NOT NULL DEFAULT 0,
                        "ColorInStock"      TEXT    NOT NULL DEFAULT '#4a9a5a',
                        "ColorInBuild"      TEXT    NOT NULL DEFAULT '#c8a84b',
                        "ColorNone"         TEXT    NOT NULL DEFAULT '#888899',
                        "ShowNeed"          INTEGER NOT NULL DEFAULT 1
                    )
                    """);
                // Existing installs created before the Market-basis reworked to station pricing.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "MarketStationId" INTEGER"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "MarketStationName" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "MarketPriceType" TEXT NOT NULL DEFAULT 'Sell'"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "IncludeCompletionDate" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "OnlyPackaged" INTEGER NOT NULL DEFAULT 0"""); } catch { }

                // Colour, which only EVE mail shows. ⚠️ In the CREATEs above as well as here — the
                // CREATE runs only where the table has never existed, and the ALTER only where it has.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ColorByState" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ColorInStock" TEXT NOT NULL DEFAULT '#4a9a5a'"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ColorInBuild" TEXT NOT NULL DEFAULT '#c8a84b'"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ColorNone" TEXT NOT NULL DEFAULT '#888899'"""); } catch { }
                // Whether a Buy listing that tracks need shows sellers how much is still wanted.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ShowNeed" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingSections" ADD COLUMN "Color" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // One colour became two: the heading and the rows under it. The old single value was
                // the heading's, so it moves there. Guarded on HeaderColor being empty so it runs
                // once and never overwrites anything set since.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingSections" ADD COLUMN "HeaderColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingSections" ADD COLUMN "RowColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""UPDATE "SalePostingSections" SET "HeaderColor" = "Color" WHERE "HeaderColor" = '' AND "Color" <> ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingItems" ADD COLUMN "Color" TEXT NOT NULL DEFAULT ''"""); } catch { }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SalePostingSections" (
                        "Id"                INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "PostingId"         INTEGER NOT NULL DEFAULT 0,
                        "Name"              TEXT    NOT NULL DEFAULT '',
                        "Prefix"            TEXT    NOT NULL DEFAULT '',
                        "OverrideScope"     INTEGER NOT NULL DEFAULT 0,
                        "Scope"             TEXT    NOT NULL DEFAULT 'Everywhere',
                        "LocationId"        INTEGER,
                        "LocationName"      TEXT    NOT NULL DEFAULT '',
                        "OverridePricing"   INTEGER NOT NULL DEFAULT 0,
                        "PricingBasis"      TEXT    NOT NULL DEFAULT 'Build',
                        "PricePercent"      REAL    NOT NULL DEFAULT 110,
                        "MarketStationId"   INTEGER,
                        "MarketStationName" TEXT    NOT NULL DEFAULT '',
                        "MarketPriceType"   TEXT    NOT NULL DEFAULT 'Sell',
                        "OverrideOnlyPackaged" INTEGER NOT NULL DEFAULT 0,
                        "OnlyPackaged"      INTEGER NOT NULL DEFAULT 0,
                        "Color"             TEXT    NOT NULL DEFAULT '',
                        "HeaderColor"       TEXT    NOT NULL DEFAULT '',
                        "RowColor"          TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                // Existing installs created before section-level overrides.
                foreach (var col in new[] {
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "Prefix" TEXT NOT NULL DEFAULT ''""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "OverrideScope" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "Scope" TEXT NOT NULL DEFAULT 'Everywhere'""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "LocationId" INTEGER""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "LocationName" TEXT NOT NULL DEFAULT ''""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "OverridePricing" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "PricingBasis" TEXT NOT NULL DEFAULT 'Build'""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "PricePercent" REAL NOT NULL DEFAULT 110""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "MarketStationId" INTEGER""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "MarketStationName" TEXT NOT NULL DEFAULT ''""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "MarketPriceType" TEXT NOT NULL DEFAULT 'Sell'""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "OverrideOnlyPackaged" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "SalePostingSections" ADD COLUMN "OnlyPackaged" INTEGER NOT NULL DEFAULT 0""",
                }) { try { db.Database.ExecuteSqlRaw(col); } catch { } }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SalePostingItems" (
                        "Id"               INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "SectionId"        INTEGER NOT NULL DEFAULT 0,
                        "TypeId"           INTEGER NOT NULL DEFAULT 0,
                        "NameOverride"     TEXT,
                        "NamePrefix"       TEXT,
                        "InStockOverride"  INTEGER,
                        "InBuildOverride"  INTEGER,
                        "ReservedOverride" INTEGER,
                        "Color"            TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SalePostingPosts" (
                        "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "PostingId"     INTEGER NOT NULL DEFAULT 0,
                        "Ordinal"       INTEGER NOT NULL DEFAULT 0,
                        "PostType"      TEXT    NOT NULL DEFAULT 'Summary',
                        "Name"          TEXT    NOT NULL DEFAULT '',
                        "StaticContent" TEXT,
                        "Header"        TEXT    NOT NULL DEFAULT '',
                        "Footer"        TEXT    NOT NULL DEFAULT '',
                        "HeaderColor"   TEXT    NOT NULL DEFAULT '',
                        "FooterColor"   TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingPosts" ADD COLUMN "Header" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingPosts" ADD COLUMN "Footer" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingPosts" ADD COLUMN "HeaderColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingPosts" ADD COLUMN "FooterColor" TEXT NOT NULL DEFAULT ''"""); } catch { }

                // Places a posting lists whatever is found in. Mirrored for PostgreSQL in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SalePostingLocations" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "PostingId"   INTEGER NOT NULL DEFAULT 0,
                        "Ordinal"     INTEGER NOT NULL DEFAULT 0,
                        "StationId"   INTEGER NOT NULL DEFAULT 0,
                        "OwnerType"   TEXT    NOT NULL DEFAULT '',
                        "OwnerId"     INTEGER NOT NULL DEFAULT 0,
                        "Flag"        TEXT    NOT NULL DEFAULT '',
                        "ContainerId" INTEGER NOT NULL DEFAULT 0,
                        "Path"        TEXT    NOT NULL DEFAULT '',
                        "Title"       TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                // Market price history — on-demand ESI fetch cache
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketTypeHistories" (
                        "RegionId"   INTEGER NOT NULL,
                        "TypeId"     INTEGER NOT NULL,
                        "Date"       TEXT    NOT NULL,
                        "Average"    REAL    NOT NULL,
                        "Highest"    REAL    NOT NULL,
                        "Lowest"     REAL    NOT NULL,
                        "Volume"     INTEGER NOT NULL,
                        "OrderCount" INTEGER NOT NULL,
                        PRIMARY KEY ("RegionId", "TypeId", "Date")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketHistoryFetches" (
                        "RegionId"  INTEGER NOT NULL,
                        "TypeId"    INTEGER NOT NULL,
                        "FetchedAt" TEXT    NOT NULL,
                        "HadData"   INTEGER NOT NULL DEFAULT 1,
                        PRIMARY KEY ("RegionId", "TypeId")
                    )
                    """);
                // HadData added later — backfill on existing DBs.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketHistoryFetches" ADD COLUMN "HadData" INTEGER NOT NULL DEFAULT 1"""); }
                catch { /* column already present */ }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "PriceHistoryRegions" (
                        "RegionId"   INTEGER NOT NULL CONSTRAINT "PK_PriceHistoryRegions" PRIMARY KEY,
                        "RegionName" TEXT    NOT NULL
                    )
                    """);
                // Seed default price-history regions on first run: The Forge and Domain.
                db.Database.ExecuteSqlRaw("""
                    INSERT INTO "PriceHistoryRegions" ("RegionId", "RegionName")
                    SELECT 10000002, 'The Forge' WHERE NOT EXISTS (SELECT 1 FROM "PriceHistoryRegions")
                    UNION ALL
                    SELECT 10000043, 'Domain'    WHERE NOT EXISTS (SELECT 1 FROM "PriceHistoryRegions")
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketLevelGroups" (
                        "Id"              INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"            TEXT    NOT NULL DEFAULT '',
                        "StationId"       INTEGER NOT NULL DEFAULT 0,
                        "StationName"     TEXT    NOT NULL DEFAULT '',
                        "MarketSourceId"  INTEGER,
                        "MaxPriceOverPct" REAL,
                        "CollectionId"    INTEGER,
                        "Multiplier"      INTEGER NOT NULL DEFAULT 1
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketLevelItems" (
                        "Id"             INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "GroupId"        INTEGER NOT NULL DEFAULT 0,
                        "TypeId"         INTEGER NOT NULL DEFAULT 0,
                        "TargetQuantity" INTEGER NOT NULL DEFAULT 1
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "InvLevelGroups" (
                        "Id"                     INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"                   TEXT    NOT NULL DEFAULT '',
                        "Multiplier"             INTEGER NOT NULL DEFAULT 1,
                        "Scope"                  TEXT    NOT NULL DEFAULT 'Everywhere',
                        "LocationId"             INTEGER,
                        "LocationName"           TEXT    NOT NULL DEFAULT '',
                        "IncludeAssets"          INTEGER NOT NULL DEFAULT 1,
                        "IncludeIndustryJobs"    INTEGER NOT NULL DEFAULT 0,
                        "IncludeMarketBuyOrders" INTEGER NOT NULL DEFAULT 0,
                        "IncludeContractsBuying" INTEGER NOT NULL DEFAULT 0,
                        "IncludeMarketSellOrders" INTEGER NOT NULL DEFAULT 0,
                        "IncludeContractsSelling" INTEGER NOT NULL DEFAULT 0,
                        "PackagedOnly"           INTEGER NOT NULL DEFAULT 0,
                        "CollectionId"           INTEGER
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "InvLevelItems" (
                        "Id"             INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "GroupId"        INTEGER NOT NULL DEFAULT 0,
                        "TypeId"         INTEGER NOT NULL DEFAULT 0,
                        "TargetQuantity" INTEGER NOT NULL DEFAULT 1
                    )
                    """);

                // Final products are flagged on the RULE, not the item — one rule covers a whole
                // group, which is the grain people set it at. An interim build put the flag on the
                // item and it moved the same day, but any database opened in between kept the column:
                // unmapped, always zero, and indistinguishable from a setting when read straight off
                // the database. Fresh installs never had it, so this only tidies those few.
                //
                // Throws "no such column" everywhere else, which is the success case. Safe to drop:
                // no index, view or trigger refers to it, and every value is zero.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "InvLevelItems" DROP COLUMN "IsFinalProduct" """); } catch { }

                // Packaged-only arrived after the table did, so an existing database needs it added.
                // Throws "duplicate column" on one that already has it, which is the success case.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "InvLevelGroups" ADD COLUMN "PackagedOnly" INTEGER NOT NULL DEFAULT 0"""); } catch { }

                // Sell orders and contracts we are selling through, later still. Off for every
                // existing group, so nothing a level already reads changes. Mirrored in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "InvLevelGroups" ADD COLUMN "IncludeMarketSellOrders" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "InvLevelGroups" ADD COLUMN "IncludeContractsSelling" INTEGER NOT NULL DEFAULT 0"""); } catch { }

                // ── Collections (new tables + alter existing tables) ─────────────
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketLevelCollections" (
                        "Id"   INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "InvLevelCollections" (
                        "Id"   INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                p.Report((20, ShellText.SplashCharacterTables));
                // ── Polled-data tables — drop old names, create Esi* names ──────────

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCallRecords" (
                        "OwnerId"        INTEGER NOT NULL,
                        "OwnerType"      TEXT    NOT NULL,
                        "Endpoint"       TEXT    NOT NULL,
                        "LastCalledAt"   TEXT    NOT NULL,
                        "LastStatusCode" INTEGER NOT NULL DEFAULT 200,
                        PRIMARY KEY ("OwnerId", "OwnerType", "Endpoint")
                    )
                    """);

                // When the server said its copy goes stale. Polling shortly after that beats polling
                // on a clock of our own, which drifts against it and can miss by nearly a full cache.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiCallRecords" ADD COLUMN "ExpiresAt" TEXT"""); } catch { }
                // Revalidation: the ETag from the last response, sent back as If-None-Match.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiCallRecords" ADD COLUMN "ETag" TEXT"""); } catch { }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ApiTimerSettings" (
                        "Key"             TEXT    NOT NULL,
                        "IntervalSeconds" INTEGER NOT NULL DEFAULT 3600,
                        PRIMARY KEY ("Key")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiWalletBalances" (
                        "OwnerId"   INTEGER NOT NULL,
                        "OwnerType" TEXT    NOT NULL,
                        "Division"  INTEGER NOT NULL,
                        "Balance"   TEXT    NOT NULL DEFAULT '0',
                        "UpdatedAt" TEXT    NOT NULL,
                        PRIMARY KEY ("OwnerId", "OwnerType", "Division")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCharacterAttributes" (
                        "CharacterId"               INTEGER NOT NULL CONSTRAINT "PK_EsiCharacterAttributes" PRIMARY KEY,
                        "Charisma"                  INTEGER NOT NULL DEFAULT 0,
                        "Intelligence"              INTEGER NOT NULL DEFAULT 0,
                        "Memory"                    INTEGER NOT NULL DEFAULT 0,
                        "Perception"                INTEGER NOT NULL DEFAULT 0,
                        "Willpower"                 INTEGER NOT NULL DEFAULT 0,
                        "BonusRemaps"               INTEGER NOT NULL DEFAULT 0,
                        "LastRemapDate"             TEXT,
                        "AccruingRemapCooldownDate" TEXT,
                        "UpdatedAt"                 TEXT    NOT NULL
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCloneStates" (
                        "CharacterId"           INTEGER NOT NULL CONSTRAINT "PK_EsiCloneStates" PRIMARY KEY,
                        "HomeLocationId"        INTEGER,
                        "HomeLocationType"      TEXT,
                        "LastCloneJumpDate"     TEXT,
                        "LastStationChangeDate" TEXT,
                        "UpdatedAt"             TEXT    NOT NULL
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCharacterFatigues" (
                        "CharacterId"           INTEGER NOT NULL CONSTRAINT "PK_EsiCharacterFatigues" PRIMARY KEY,
                        "LastJumpDate"          TEXT,
                        "JumpFatigueExpireDate" TEXT,
                        "LastUpdateDate"        TEXT,
                        "UpdatedAt"             TEXT    NOT NULL
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiSkills" (
                        "CharacterId"        INTEGER NOT NULL,
                        "SkillId"            INTEGER NOT NULL,
                        "TrainedSkillLevel"  INTEGER NOT NULL DEFAULT 0,
                        "ActiveSkillLevel"   INTEGER NOT NULL DEFAULT 0,
                        "SkillpointsInSkill" INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CharacterId", "SkillId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiSkillQueue" (
                        "CharacterId"     INTEGER NOT NULL,
                        "QueuePosition"   INTEGER NOT NULL,
                        "SkillId"         INTEGER NOT NULL DEFAULT 0,
                        "FinishedLevel"   INTEGER NOT NULL DEFAULT 0,
                        "TrainingStartSp" INTEGER NOT NULL DEFAULT 0,
                        "LevelStartSp"    INTEGER NOT NULL DEFAULT 0,
                        "LevelEndSp"      INTEGER NOT NULL DEFAULT 0,
                        "StartDate"       TEXT,
                        "FinishDate"      TEXT,
                        PRIMARY KEY ("CharacterId", "QueuePosition")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiJumpClones" (
                        "JumpCloneId"  INTEGER NOT NULL CONSTRAINT "PK_EsiJumpClones" PRIMARY KEY,
                        "CharacterId"  INTEGER NOT NULL,
                        "LocationId"   INTEGER NOT NULL DEFAULT 0,
                        "LocationType" TEXT    NOT NULL DEFAULT '',
                        "Name"         TEXT
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiJumpCloneImplants" (
                        "JumpCloneId" INTEGER NOT NULL,
                        "TypeId"      INTEGER NOT NULL,
                        PRIMARY KEY ("JumpCloneId", "TypeId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiImplants" (
                        "CharacterId" INTEGER NOT NULL,
                        "TypeId"      INTEGER NOT NULL,
                        PRIMARY KEY ("CharacterId", "TypeId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiWalletJournal" (
                        "EsiId"         INTEGER NOT NULL,
                        "OwnerId"       INTEGER NOT NULL,
                        "OwnerType"     TEXT    NOT NULL,
                        "Division"      INTEGER,
                        "Date"          TEXT    NOT NULL,
                        "RefType"       TEXT    NOT NULL DEFAULT '',
                        "FirstPartyId"  INTEGER,
                        "SecondPartyId" INTEGER,
                        "Amount"        TEXT    NOT NULL DEFAULT '0',
                        "Balance"       TEXT    NOT NULL DEFAULT '0',
                        "Description"   TEXT,
                        "Reason"        TEXT,
                        "Tax"           TEXT,
                        "TaxReceiverId" INTEGER,
                        "ContextId"     INTEGER,
                        "ContextIdType" TEXT,
                        PRIMARY KEY ("OwnerId", "OwnerType", "EsiId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiWalletTransactions" (
                        "TransactionId" INTEGER NOT NULL,
                        "OwnerId"       INTEGER NOT NULL,
                        "OwnerType"     TEXT    NOT NULL,
                        "Division"      INTEGER,
                        "Date"          TEXT    NOT NULL,
                        "ClientId"      INTEGER NOT NULL DEFAULT 0,
                        "LocationId"    INTEGER NOT NULL DEFAULT 0,
                        "Quantity"      INTEGER NOT NULL DEFAULT 0,
                        "TypeId"        INTEGER NOT NULL DEFAULT 0,
                        "UnitPrice"     TEXT    NOT NULL DEFAULT '0',
                        "IsBuy"         INTEGER NOT NULL DEFAULT 0,
                        "IsPersonal"    INTEGER NOT NULL DEFAULT 0,
                        "JournalRefId"  INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("OwnerId", "OwnerType", "TransactionId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiIndustryJobs" (
                        "JobId"                INTEGER NOT NULL,
                        "OwnerId"              INTEGER NOT NULL,
                        "OwnerType"            TEXT    NOT NULL,
                        "InstallerId"          INTEGER NOT NULL DEFAULT 0,
                        "FacilityId"           INTEGER NOT NULL DEFAULT 0,
                        "StationId"            INTEGER NOT NULL DEFAULT 0,
                        "ActivityId"           INTEGER NOT NULL DEFAULT 0,
                        "BlueprintId"          INTEGER NOT NULL DEFAULT 0,
                        "BlueprintTypeId"      INTEGER NOT NULL DEFAULT 0,
                        "BlueprintLocationId"  INTEGER NOT NULL DEFAULT 0,
                        "OutputLocationId"     INTEGER NOT NULL DEFAULT 0,
                        "Runs"                 INTEGER NOT NULL DEFAULT 0,
                        "Cost"                 TEXT    NOT NULL DEFAULT '0',
                        "LicensedRuns"         INTEGER,
                        "Probability"          REAL,
                        "ProductTypeId"        INTEGER,
                        "Status"               TEXT    NOT NULL DEFAULT '',
                        "Duration"             INTEGER NOT NULL DEFAULT 0,
                        "StartDate"            TEXT    NOT NULL,
                        "EndDate"              TEXT    NOT NULL,
                        "PauseDate"            TEXT,
                        "CompletedDate"        TEXT,
                        "CompletedCharacterId" INTEGER,
                        "SuccessfulRuns"       INTEGER,
                        PRIMARY KEY ("OwnerId", "OwnerType", "JobId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiMarketOrders" (
                        "OrderId"       INTEGER NOT NULL,
                        "OwnerId"       INTEGER NOT NULL,
                        "OwnerType"     TEXT    NOT NULL,
                        "IsHistory"     INTEGER NOT NULL DEFAULT 0,
                        "TypeId"        INTEGER NOT NULL DEFAULT 0,
                        "LocationId"    INTEGER NOT NULL DEFAULT 0,
                        "VolumeTotal"   INTEGER NOT NULL DEFAULT 0,
                        "VolumeRemain"  INTEGER NOT NULL DEFAULT 0,
                        "MinVolume"     INTEGER NOT NULL DEFAULT 0,
                        "Price"         TEXT    NOT NULL DEFAULT '0',
                        "IsBuyOrder"    INTEGER NOT NULL DEFAULT 0,
                        "Duration"      INTEGER NOT NULL DEFAULT 0,
                        "Issued"        TEXT    NOT NULL,
                        "Range"         TEXT    NOT NULL DEFAULT '',
                        "Escrow"        TEXT,
                        "IsCorporation" INTEGER,
                        "RegionId"      INTEGER,
                        "State"         TEXT,
                        PRIMARY KEY ("OwnerId", "OwnerType", "OrderId", "IsHistory")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiContracts" (
                        "ContractId"          INTEGER NOT NULL,
                        "OwnerId"             INTEGER NOT NULL,
                        "OwnerType"           TEXT    NOT NULL,
                        "IssuerId"            INTEGER NOT NULL DEFAULT 0,
                        "IssuerCorporationId" INTEGER NOT NULL DEFAULT 0,
                        "AssigneeId"          INTEGER,
                        "AcceptorId"          INTEGER,
                        "StartLocationId"     INTEGER,
                        "EndLocationId"       INTEGER,
                        "Type"                TEXT    NOT NULL DEFAULT '',
                        "Status"              TEXT    NOT NULL DEFAULT '',
                        "Title"               TEXT,
                        "ForCorporation"      INTEGER NOT NULL DEFAULT 0,
                        "Availability"        TEXT    NOT NULL DEFAULT '',
                        "DateIssued"          TEXT    NOT NULL,
                        "DateExpired"         TEXT,
                        "DateAccepted"        TEXT,
                        "DateCompleted"       TEXT,
                        "DaysToComplete"      INTEGER NOT NULL DEFAULT 0,
                        "Price"               TEXT    NOT NULL DEFAULT '0',
                        "Reward"              TEXT    NOT NULL DEFAULT '0',
                        "Collateral"          TEXT    NOT NULL DEFAULT '0',
                        "Buyout"              TEXT    NOT NULL DEFAULT '0',
                        "Volume"              TEXT    NOT NULL DEFAULT '0',
                        "RegionId"            INTEGER NOT NULL DEFAULT 0,
                        "ItemsPulled"         INTEGER NOT NULL DEFAULT 0,
                        "ItemsStatus"         INTEGER NOT NULL DEFAULT 0,
                        "StatusChangedAfter"  TEXT,
                        PRIMARY KEY ("OwnerId", "OwnerType", "ContractId")
                    )
                    """);
                // Columns added for the contracts feature — backfill on existing DBs.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiContracts" ADD COLUMN "RegionId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiContracts" ADD COLUMN "ItemsPulled" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiContracts" ADD COLUMN "ItemsStatus" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                // What dates a deletion, which ESI does not — see ContractLag. Mirrored for
                // PostgreSQL in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiContracts" ADD COLUMN "StatusChangedAfter" TEXT"""); } catch { }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiContractItems" (
                        "ContractId"         INTEGER NOT NULL,
                        "RecordId"           INTEGER NOT NULL,
                        "TypeId"             INTEGER NOT NULL DEFAULT 0,
                        "Quantity"           INTEGER NOT NULL DEFAULT 0,
                        "IsIncluded"         INTEGER NOT NULL DEFAULT 0,
                        "IsSingleton"        INTEGER NOT NULL DEFAULT 0,
                        "RawQuantity"        INTEGER,
                        "IsBlueprintCopy"    INTEGER,
                        "MaterialEfficiency" INTEGER,
                        "TimeEfficiency"     INTEGER,
                        "Runs"               INTEGER,
                        PRIMARY KEY ("ContractId", "RecordId")
                    )
                    """);
                // Corporation contracts issued by another corporation were, in July 2026, marked
                // pulled without a call on the belief that ESI would not serve their items — a
                // belief the data contradicted, so the sweep now asks. The rows that belief marked
                // — pulled, no items, no answer recorded — go back to it here. Once ESI has
                // answered, the status is on the row and it is left alone, so this is safe to run
                // on every start. Mirrored for PostgreSQL in PostgresSchema.
                try
                {
                    db.Database.ExecuteSqlRaw("""
                        UPDATE "EsiContracts" SET "ItemsPulled" = 0
                        WHERE "OwnerType" = 'corporation' AND "IssuerCorporationId" <> "OwnerId"
                          AND "ItemsPulled" = 1 AND "ItemsStatus" = 0
                          AND "Type" IN ('item_exchange', 'auction', 'courier')
                          AND NOT EXISTS (SELECT 1 FROM "EsiContractItems" i WHERE i."ContractId" = "EsiContracts"."ContractId")
                        """);
                }
                catch { }

                // Persistent id→name cache, shared with the Industry Browser (which also creates it
                // on demand). Names are immutable so rows are kept across sessions.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "UniverseNames" (
                        "EntityId" INTEGER NOT NULL,
                        "Name"     TEXT    NOT NULL DEFAULT '',
                        "Category" TEXT    NOT NULL DEFAULT '',
                        "PulledAt" TEXT,
                        PRIMARY KEY ("EntityId")
                    )
                    """);
                // Added after the table shipped — existing installs need the column grafted on.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "UniverseNames" ADD COLUMN "PulledAt" TEXT"""); }
                catch { /* already present */ }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WalletBackfillState" (
                        "OwnerId"   INTEGER NOT NULL,
                        "OwnerType" TEXT    NOT NULL,
                        "Kind"      TEXT    NOT NULL,
                        "Division"  INTEGER NOT NULL,
                        "Complete"  INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("OwnerId", "OwnerType", "Kind", "Division")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ContractPrices" (
                        "TypeId"      INTEGER NOT NULL,
                        "BestPrice"   TEXT,
                        "Avg30Best"   TEXT,
                        "ActiveCount" INTEGER NOT NULL DEFAULT 0,
                        "SampleDays"  INTEGER NOT NULL DEFAULT 0,
                        "UpdatedAt"   TEXT    NOT NULL DEFAULT '',
                        "ContractCount30" INTEGER,
                        PRIMARY KEY ("TypeId")
                    )
                    """);
                // Null on the rows already there; the contract price check lets those through
                // until the next rebuild counts them.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ContractPrices" ADD COLUMN "ContractCount30" INTEGER"""); } catch { }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ContractBpcPrices" (
                        "TypeId"      INTEGER NOT NULL,
                        "Me"          INTEGER NOT NULL,
                        "BestPerRun"  TEXT,
                        "Avg30PerRun" TEXT,
                        "LastPerRun"  TEXT,
                        "LastSeenAt"  TEXT,
                        "ActiveCount" INTEGER NOT NULL DEFAULT 0,
                        "SampleDays"  INTEGER NOT NULL DEFAULT 0,
                        "UpdatedAt"   TEXT    NOT NULL DEFAULT '',
                        "ContractCount30" INTEGER,
                        PRIMARY KEY ("TypeId","Me")
                    )
                    """);
                // Contracts seen in the averaging period, for the minimum; null until the next pass.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ContractBpcPrices" ADD COLUMN "ContractCount30" INTEGER"""); } catch { }
                // Fallback price for a BPC nobody has listed lately. Both nullable, and the table is
                // rebuilt on the next contract pass, so an existing database needs no backfill.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ContractBpcPrices" ADD COLUMN "LastPerRun" TEXT"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ContractBpcPrices" ADD COLUMN "LastSeenAt" TEXT"""); } catch { }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "PriceOverrides" (
                        "TypeId"        INTEGER NOT NULL,
                        "TypeName"      TEXT    NOT NULL DEFAULT '',
                        "BuildCost"     TEXT,
                        "MarketValue"   TEXT,
                        "ContractValue" TEXT,
                        "UpdatedAt"     TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("TypeId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiAssets" (
                        "OwnerId"         INTEGER NOT NULL,
                        "OwnerType"       TEXT    NOT NULL,
                        "ItemId"          INTEGER NOT NULL,
                        "TypeId"          INTEGER NOT NULL DEFAULT 0,
                        "LocationId"      INTEGER NOT NULL DEFAULT 0,
                        "LocationType"    TEXT    NOT NULL DEFAULT '',
                        "LocationFlag"    TEXT    NOT NULL DEFAULT '',
                        "Quantity"        INTEGER NOT NULL DEFAULT 0,
                        "IsSingleton"     INTEGER NOT NULL DEFAULT 0,
                        "IsBlueprintCopy" INTEGER,
                        "RootLocationId"   INTEGER NOT NULL DEFAULT 0,
                        "RootLocationType" TEXT    NOT NULL DEFAULT '',
                        "SolarSystemId"    INTEGER NULL,
                        "RegionId"         INTEGER NULL,
                        "Pending"          TEXT    NULL,
                        "PendingFrom"      TEXT    NULL,
                        PRIMARY KEY ("OwnerId", "OwnerType", "ItemId")
                    )
                    """);

                // The asset poll as ESI gave it, kept so that what has happened since can be
                // written on top of EsiAssets again whenever it changes — see AssetActivity. The
                // same columns as EsiAssets, less the two that mark what was written on top.
                // Not an entity: only AssetActivity reads it, in SQL. Mirrored in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiAssetsPolled" (
                        "OwnerId"          INTEGER NOT NULL,
                        "OwnerType"        TEXT    NOT NULL,
                        "ItemId"           INTEGER NOT NULL,
                        "TypeId"           INTEGER NOT NULL DEFAULT 0,
                        "LocationId"       INTEGER NOT NULL DEFAULT 0,
                        "LocationType"     TEXT    NOT NULL DEFAULT '',
                        "LocationFlag"     TEXT    NOT NULL DEFAULT '',
                        "Quantity"         INTEGER NOT NULL DEFAULT 0,
                        "IsSingleton"      INTEGER NOT NULL DEFAULT 0,
                        "IsBlueprintCopy"  INTEGER,
                        "RootLocationId"   INTEGER NOT NULL DEFAULT 0,
                        "RootLocationType" TEXT    NOT NULL DEFAULT '',
                        "SolarSystemId"    INTEGER NULL,
                        "RegionId"         INTEGER NULL,
                        PRIMARY KEY ("OwnerId", "OwnerType", "ItemId")
                    )
                    """);

                // When each market order was first and last seen open. Mirrored in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketOrderSightings" (
                        "OrderId"     INTEGER NOT NULL PRIMARY KEY,
                        "FirstSeenAt" TEXT    NOT NULL,
                        "LastSeenAt"  TEXT    NOT NULL
                    )
                    """);

                // When each owner's assets were current. Mirrored in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "AssetSnapshots" (
                        "OwnerId"    INTEGER NOT NULL,
                        "OwnerType"  TEXT    NOT NULL,
                        "Kind"       TEXT    NOT NULL,
                        "AsOf"       TEXT    NOT NULL,
                        "PolledAt"   TEXT    NOT NULL,
                        "AppliedKey" TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("OwnerId", "OwnerType", "Kind")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiBlueprints" (
                        "OwnerId"            INTEGER NOT NULL,
                        "OwnerType"          TEXT    NOT NULL,
                        "ItemId"             INTEGER NOT NULL,
                        "TypeId"             INTEGER NOT NULL DEFAULT 0,
                        "LocationId"         INTEGER NOT NULL DEFAULT 0,
                        "LocationFlag"       TEXT    NOT NULL DEFAULT '',
                        "Quantity"           INTEGER NOT NULL DEFAULT 0,
                        "TimeEfficiency"     INTEGER NOT NULL DEFAULT 0,
                        "MaterialEfficiency" INTEGER NOT NULL DEFAULT 0,
                        "Runs"               INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("OwnerId", "OwnerType", "ItemId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiMining" (
                        "CharacterId"   INTEGER NOT NULL,
                        "Date"          TEXT    NOT NULL,
                        "SolarSystemId" INTEGER NOT NULL,
                        "TypeId"        INTEGER NOT NULL,
                        "Quantity"      INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CharacterId", "Date", "SolarSystemId", "TypeId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiNotifications" (
                        "CharacterId"    INTEGER NOT NULL,
                        "NotificationId" INTEGER NOT NULL,
                        "Type"           TEXT    NOT NULL DEFAULT '',
                        "SenderId"       INTEGER NOT NULL DEFAULT 0,
                        "SenderType"     TEXT    NOT NULL DEFAULT '',
                        "Timestamp"      TEXT    NOT NULL,
                        "IsRead"         INTEGER NOT NULL DEFAULT 0,
                        "Text"           TEXT,
                        PRIMARY KEY ("CharacterId", "NotificationId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiContacts" (
                        "OwnerId"     INTEGER NOT NULL,
                        "OwnerType"   TEXT    NOT NULL,
                        "ContactId"   INTEGER NOT NULL,
                        "ContactType" TEXT    NOT NULL DEFAULT '',
                        "Standing"    REAL    NOT NULL DEFAULT 0,
                        "IsWatched"   INTEGER NOT NULL DEFAULT 0,
                        "IsBlocked"   INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("OwnerId", "OwnerType", "ContactId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiKillMailRefs" (
                        "OwnerId"      INTEGER NOT NULL,
                        "OwnerType"    TEXT    NOT NULL,
                        "KillMailId"   INTEGER NOT NULL,
                        "KillMailHash" TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("OwnerId", "OwnerType", "KillMailId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiPlanetaryColonies" (
                        "CharacterId"   INTEGER NOT NULL,
                        "PlanetId"      INTEGER NOT NULL,
                        "PlanetType"    TEXT    NOT NULL DEFAULT '',
                        "SolarSystemId" INTEGER NOT NULL DEFAULT 0,
                        "LastUpdate"    TEXT    NOT NULL,
                        "NumPins"       INTEGER NOT NULL DEFAULT 0,
                        "UpgradeLevel"  INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CharacterId", "PlanetId")
                    )
                    """);

                // The battles the user defined and kept. Mirrored for PostgreSQL in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SavedBattles" (
                        "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"       TEXT    NOT NULL DEFAULT '',
                        "Definition" TEXT    NOT NULL DEFAULT '',
                        "UpdatedAt"  TEXT    NOT NULL
                    )
                    """);

                // ── Client layouts ──────────────────────────────────────────────────
                // Mirrored for PostgreSQL in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ClientLayouts" (
                        "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"       TEXT    NOT NULL DEFAULT '',
                        "Definition" TEXT    NOT NULL DEFAULT '',
                        "UpdatedAt"  TEXT    NOT NULL
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ClientLayoutDevices" (
                        "Id"             TEXT    NOT NULL PRIMARY KEY,
                        "Name"           TEXT    NOT NULL DEFAULT '',
                        "PlacementOn"    INTEGER NOT NULL DEFAULT 0,
                        "Applied"        TEXT    NOT NULL DEFAULT '',
                        "SeenCharacters" TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ClientLayoutProfiles" (
                        "Id"       INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "DeviceId" TEXT    NOT NULL DEFAULT '',
                        "Name"     TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ClientLayoutMonitors" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "DeviceId"    TEXT    NOT NULL DEFAULT '',
                        "ProfileId"   INTEGER NOT NULL DEFAULT 0,
                        "HardwareKey" TEXT    NOT NULL DEFAULT '',
                        "LayoutId"    INTEGER NULL,
                        "FullMonitor" INTEGER NOT NULL DEFAULT 0,
                        "PanelStart"  TEXT    NOT NULL DEFAULT 'WithConsole'
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ClientLayoutMonitors" ADD COLUMN "ProfileId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                db.Database.ExecuteSqlRaw("""DROP INDEX IF EXISTS "IX_ClientLayoutMonitors_DeviceId_HardwareKey" """);
                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_ClientLayoutMonitors_DeviceId_ProfileId_HardwareKey"
                        ON "ClientLayoutMonitors" ("DeviceId", "ProfileId", "HardwareKey")
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ClientLayoutCharacters" (
                        "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "MonitorId"     INTEGER NOT NULL DEFAULT 0,
                        "AreaId"        TEXT    NOT NULL DEFAULT '',
                        "CharacterName" TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_ClientLayoutCharacters_MonitorId"
                        ON "ClientLayoutCharacters" ("MonitorId")
                    """);

                // ── Hauls ticked off at a loop's stops ──────────────────────────────
                // Held only until the asset poll catches up. Mirrored for PostgreSQL in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "HaulMarks" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "PilotId"     INTEGER NOT NULL DEFAULT 0,
                        "FromId"      INTEGER NOT NULL DEFAULT 0,
                        "ToId"        INTEGER NOT NULL DEFAULT 0,
                        "TypeId"      INTEGER NOT NULL DEFAULT 0,
                        "Units"       INTEGER NOT NULL DEFAULT 0,
                        "OwnerType"   TEXT    NOT NULL DEFAULT 'character',
                        "OwnerId"     INTEGER NOT NULL DEFAULT 0,
                        "PickedAt"    TEXT    NOT NULL,
                        "DeliveredAt" TEXT    NULL
                    )
                    """);

                // ── What is in our courier contracts, entered by hand ───────────────
                // ESI never lists a courier's cargo. Mirrored for PostgreSQL in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "CourierCargo" (
                        "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "ContractId" INTEGER NOT NULL DEFAULT 0,
                        "FromId"     INTEGER NOT NULL DEFAULT 0,
                        "ToId"       INTEGER NOT NULL DEFAULT 0,
                        "TypeId"     INTEGER NOT NULL DEFAULT 0,
                        "Quantity"   INTEGER NOT NULL DEFAULT 0,
                        "OwnerType"  TEXT    NOT NULL DEFAULT 'character',
                        "OwnerId"    INTEGER NOT NULL DEFAULT 0,
                        "AddedAt"    TEXT    NOT NULL
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_CourierCargo_ContractId" ON "CourierCargo" ("ContractId")
                    """);

                // ── Planetary Industry: colony layouts ──────────────────────────────
                // One colony replaced whole, in one transaction, whenever the colony list
                // reports a new last_update. Mirrored for PostgreSQL in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiPlanetaryLayouts" (
                        "CharacterId" INTEGER NOT NULL,
                        "PlanetId"    INTEGER NOT NULL,
                        "LastUpdate"  TEXT    NOT NULL,
                        "FetchedAt"   TEXT    NOT NULL,
                        CONSTRAINT "PK_EsiPlanetaryLayouts" PRIMARY KEY ("CharacterId", "PlanetId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiPlanetaryPins" (
                        "CharacterId"            INTEGER NOT NULL,
                        "PlanetId"               INTEGER NOT NULL,
                        "PinId"                  INTEGER NOT NULL,
                        "TypeId"                 INTEGER NOT NULL DEFAULT 0,
                        "SchematicId"            INTEGER NULL,
                        "InstallTime"            TEXT    NULL,
                        "ExpiryTime"             TEXT    NULL,
                        "LastCycleStart"         TEXT    NULL,
                        "Latitude"               REAL    NOT NULL DEFAULT 0,
                        "Longitude"              REAL    NOT NULL DEFAULT 0,
                        "ExtractorProductTypeId" INTEGER NULL,
                        "ExtractorCycleTime"     INTEGER NULL,
                        "ExtractorQtyPerCycle"   INTEGER NULL,
                        "ExtractorHeadRadius"    REAL    NULL,
                        "ExtractorHeadCount"     INTEGER NOT NULL DEFAULT 0,
                        CONSTRAINT "PK_EsiPlanetaryPins" PRIMARY KEY ("CharacterId", "PlanetId", "PinId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiPlanetaryPinContents" (
                        "CharacterId" INTEGER NOT NULL,
                        "PlanetId"    INTEGER NOT NULL,
                        "PinId"       INTEGER NOT NULL,
                        "TypeId"      INTEGER NOT NULL,
                        "Amount"      INTEGER NOT NULL DEFAULT 0,
                        CONSTRAINT "PK_EsiPlanetaryPinContents" PRIMARY KEY ("CharacterId", "PlanetId", "PinId", "TypeId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiPlanetaryRoutes" (
                        "CharacterId"      INTEGER NOT NULL,
                        "PlanetId"         INTEGER NOT NULL,
                        "RouteId"          INTEGER NOT NULL,
                        "SourcePinId"      INTEGER NOT NULL DEFAULT 0,
                        "DestinationPinId" INTEGER NOT NULL DEFAULT 0,
                        "ContentTypeId"    INTEGER NOT NULL DEFAULT 0,
                        "Quantity"         REAL    NOT NULL DEFAULT 0,
                        "Waypoints"        TEXT    NOT NULL DEFAULT '',
                        CONSTRAINT "PK_EsiPlanetaryRoutes" PRIMARY KEY ("CharacterId", "PlanetId", "RouteId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiPlanetaryLinks" (
                        "CharacterId"      INTEGER NOT NULL,
                        "PlanetId"         INTEGER NOT NULL,
                        "SourcePinId"      INTEGER NOT NULL,
                        "DestinationPinId" INTEGER NOT NULL,
                        "LinkLevel"        INTEGER NOT NULL DEFAULT 0,
                        CONSTRAINT "PK_EsiPlanetaryLinks" PRIMARY KEY ("CharacterId", "PlanetId", "SourcePinId", "DestinationPinId")
                    )
                    """);

                // What left and arrived between two snapshots of a colony, and the tax rate each
                // planet was learned to charge from it. See PiTaxLearning.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "PiColonyMovements" (
                        "Id"          INTEGER NOT NULL CONSTRAINT "PK_PiColonyMovements" PRIMARY KEY AUTOINCREMENT,
                        "CharacterId" INTEGER NOT NULL DEFAULT 0,
                        "PlanetId"    INTEGER NOT NULL DEFAULT 0,
                        "FromUpdate"  TEXT    NOT NULL DEFAULT '',
                        "ToUpdate"    TEXT    NOT NULL DEFAULT '',
                        "TypeId"      INTEGER NOT NULL DEFAULT 0,
                        "Removed"     INTEGER NOT NULL DEFAULT 0,
                        "Added"       INTEGER NOT NULL DEFAULT 0
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "PiPlanetTaxRates" (
                        "PlanetId"    INTEGER NOT NULL CONSTRAINT "PK_PiPlanetTaxRates" PRIMARY KEY,
                        "Rate"        REAL    NOT NULL DEFAULT 0,
                        "LearnedAt"   TEXT    NOT NULL DEFAULT '',
                        "JournalId"   INTEGER NOT NULL DEFAULT 0,
                        "CharacterId" INTEGER NOT NULL DEFAULT 0,
                        "Source"      TEXT    NOT NULL DEFAULT '',
                        "Units"       INTEGER NOT NULL DEFAULT 0
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiAgentResearch" (
                        "CharacterId"     INTEGER NOT NULL,
                        "AgentId"         INTEGER NOT NULL,
                        "SkillTypeId"     INTEGER NOT NULL DEFAULT 0,
                        "StartedAt"       TEXT    NOT NULL,
                        "PointsPerDay"    REAL    NOT NULL DEFAULT 0,
                        "RemainderPoints" REAL    NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CharacterId", "AgentId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiLoyaltyPoints" (
                        "CharacterId"   INTEGER NOT NULL,
                        "CorporationId" INTEGER NOT NULL,
                        "Points"        INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CharacterId", "CorporationId")
                    )
                    """);

                // ── LP store ────────────────────────────────────────────────────────
                // Offers are public and exist nowhere in the SDE, so ESI is the only source.
                //
                // Keyed on (CorporationId, OfferId). Offer ids are NOT unique across
                // corporations — id 3414 is the same offer in Perkone's, Lai Dai's and Federal
                // Navy Academy's stores — and the first cut of these tables keyed on OfferId
                // alone, which aborted the sweep on the second corporation with a UNIQUE
                // violation. SQLite cannot alter a primary key, so the tables are dropped and
                // rebuilt. They hold nothing but a re-fetchable cache, refreshed daily.
                // Guarded so it happens once, on a database still carrying the old key. Written
                // unguarded at first, it wiped the catalogue on every launch and forced a fresh
                // sweep each start — the tab vanished after every restart until the sweep caught
                // up again.
                int legacyLpSchema = 0;
                try
                {
                    legacyLpSchema = db.Database.SqlQueryRaw<int>("""
                        SELECT CAST(COUNT(*) AS INTEGER) AS "Value" FROM sqlite_master
                        WHERE type = 'table'
                          AND name = 'EsiLpStoreOfferItems'
                          AND sql NOT LIKE '%CorporationId%'
                        """).AsEnumerable().First();
                }
                catch { /* table absent on a fresh database — nothing to migrate */ }

                if (legacyLpSchema > 0)
                {
                    db.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "EsiLpStoreOfferItems" """);
                    db.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "EsiLpStoreOffers" """);
                    try { db.Database.ExecuteSqlRaw("""DELETE FROM "EsiLpStoreCorps" """); } catch { }
                }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiLpStoreOffers" (
                        "CorporationId" INTEGER NOT NULL,
                        "OfferId"       INTEGER NOT NULL,
                        "TypeId"        INTEGER NOT NULL DEFAULT 0,
                        "Quantity"      INTEGER NOT NULL DEFAULT 0,
                        "LpCost"        INTEGER NOT NULL DEFAULT 0,
                        "IskCost"       INTEGER NOT NULL DEFAULT 0,
                        "AkCost"        INTEGER NOT NULL DEFAULT 0,
                        "UpdatedAt"     TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("CorporationId", "OfferId")
                    )
                    """);
                // The Item Browser looks these up by type, not by corporation.
                db.Database.ExecuteSqlRaw(
                    """CREATE INDEX IF NOT EXISTS "IX_EsiLpStoreOffers_Type" ON "EsiLpStoreOffers" ("TypeId")""");
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiLpStoreOfferItems" (
                        "CorporationId" INTEGER NOT NULL,
                        "OfferId"       INTEGER NOT NULL,
                        "TypeId"        INTEGER NOT NULL,
                        "Quantity"      INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CorporationId", "OfferId", "TypeId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "LpCorpValues" (
                        "CorporationId" INTEGER NOT NULL PRIMARY KEY,
                        "IskPerLp"      REAL    NOT NULL DEFAULT 0,
                        "MedianIskPerLp" REAL   NOT NULL DEFAULT 0,
                        "ValuedOffers"  INTEGER NOT NULL DEFAULT 0,
                        "TotalOffers"   INTEGER NOT NULL DEFAULT 0,
                        "BestIskPerLp"  REAL    NOT NULL DEFAULT 0,
                        "BestTypeId"    INTEGER NOT NULL DEFAULT 0,
                        "ComputedAt"    TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "LpCorpValueSnapshots" (
                        "CorporationId" INTEGER NOT NULL,
                        "Date"          TEXT    NOT NULL,
                        "IskPerLp"      REAL    NOT NULL DEFAULT 0,
                        "MedianIskPerLp" REAL   NOT NULL DEFAULT 0,
                        "ValuedOffers"  INTEGER NOT NULL DEFAULT 0,
                        "ComputedAt"    TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("CorporationId", "Date")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiLpStoreCorps" (
                        "CorporationId" INTEGER NOT NULL PRIMARY KEY,
                        "HasStore"      INTEGER NOT NULL DEFAULT 0,
                        "OfferCount"    INTEGER NOT NULL DEFAULT 0,
                        "LastCheckedAt" TEXT    NULL
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiMedals" (
                        "Id"            INTEGER NOT NULL CONSTRAINT "PK_EsiMedals" PRIMARY KEY AUTOINCREMENT,
                        "CharacterId"   INTEGER NOT NULL,
                        "MedalId"       INTEGER NOT NULL DEFAULT 0,
                        "CorporationId" INTEGER NOT NULL DEFAULT 0,
                        "IssuerId"      INTEGER NOT NULL DEFAULT 0,
                        "Date"          TEXT    NOT NULL,
                        "Reason"        TEXT    NOT NULL DEFAULT '',
                        "Status"        TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiStandings" (
                        "OwnerId"   INTEGER NOT NULL,
                        "OwnerType" TEXT    NOT NULL,
                        "FromId"    INTEGER NOT NULL,
                        "FromType"  TEXT    NOT NULL DEFAULT '',
                        "Standing"  REAL    NOT NULL DEFAULT 0,
                        PRIMARY KEY ("OwnerId", "OwnerType", "FromId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiTitles" (
                        "CharacterId" INTEGER NOT NULL,
                        "TitleId"     INTEGER NOT NULL,
                        "Name"        TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("CharacterId", "TitleId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiRoles" (
                        "CharacterId" INTEGER NOT NULL,
                        "Role"        TEXT    NOT NULL,
                        "RoleType"    TEXT    NOT NULL,
                        PRIMARY KEY ("CharacterId", "Role", "RoleType")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiFittings" (
                        "CharacterId" INTEGER NOT NULL,
                        "FittingId"   INTEGER NOT NULL,
                        "Name"        TEXT    NOT NULL DEFAULT '',
                        "Description" TEXT    NOT NULL DEFAULT '',
                        "ShipTypeId"  INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CharacterId", "FittingId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiFittingItems" (
                        "Id"        INTEGER NOT NULL CONSTRAINT "PK_EsiFittingItems" PRIMARY KEY AUTOINCREMENT,
                        "FittingId" INTEGER NOT NULL,
                        "TypeId"    INTEGER NOT NULL DEFAULT 0,
                        "Flag"      TEXT    NOT NULL DEFAULT '',
                        "Quantity"  INTEGER NOT NULL DEFAULT 0
                    )
                    """);

                p.Report((45, ShellText.SplashCorporationTables));
                // ── Corp tables ───────────────────────────────────────────────────────

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpDivisions" (
                        "CorporationId" INTEGER NOT NULL,
                        "Division"      INTEGER NOT NULL,
                        "DivisionType"  TEXT    NOT NULL,
                        "Name"          TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("CorporationId", "Division", "DivisionType")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpMembers" (
                        "CorporationId" INTEGER NOT NULL,
                        "CharacterId"   INTEGER NOT NULL,
                        PRIMARY KEY ("CorporationId", "CharacterId")
                    )
                    """);

                // Current member-tracking values, overwritten on each poll.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpMemberTracking" (
                        "CorporationId" INTEGER NOT NULL,
                        "CharacterId"   INTEGER NOT NULL,
                        "StartDate"     TEXT,
                        "LogonDate"     TEXT,
                        "LogoffDate"    TEXT,
                        "LocationId"    INTEGER,
                        "ShipTypeId"    INTEGER,
                        "BaseId"        INTEGER,
                        "UpdatedAt"     TEXT NOT NULL DEFAULT '',
                        PRIMARY KEY ("CorporationId", "CharacterId")
                    )
                    """);

                // Accumulated login history — one row per distinct logon we observe. The unique
                // index is what makes repeated polls idempotent: the same logon seen again is
                // rejected rather than duplicated.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpMemberSessions" (
                        "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "CorporationId" INTEGER NOT NULL,
                        "CharacterId"   INTEGER NOT NULL,
                        "LogonDate"     TEXT    NOT NULL,
                        "LogoffDate"    TEXT,
                        "LocationId"    INTEGER,
                        "ShipTypeId"    INTEGER,
                        "RecordedAt"    TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_EsiCorpMemberSessions_Key"
                    ON "EsiCorpMemberSessions" ("CorporationId", "CharacterId", "LogonDate")
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpMemberRoles" (
                        "CorporationId" INTEGER NOT NULL,
                        "CharacterId"   INTEGER NOT NULL,
                        "Role"          TEXT    NOT NULL,
                        "RoleType"      TEXT    NOT NULL,
                        PRIMARY KEY ("CorporationId", "CharacterId", "Role", "RoleType")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpTitles" (
                        "CorporationId" INTEGER NOT NULL,
                        "TitleId"       INTEGER NOT NULL,
                        "Name"          TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("CorporationId", "TitleId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpMedals" (
                        "CorporationId" INTEGER NOT NULL,
                        "MedalId"       INTEGER NOT NULL,
                        "Title"         TEXT    NOT NULL DEFAULT '',
                        "Description"   TEXT    NOT NULL DEFAULT '',
                        "CreatorId"     INTEGER NOT NULL DEFAULT 0,
                        "CreatedAt"     TEXT    NOT NULL,
                        PRIMARY KEY ("CorporationId", "MedalId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpStructures" (
                        "CorporationId"      INTEGER NOT NULL,
                        "StructureId"        INTEGER NOT NULL,
                        "Name"               TEXT    NOT NULL DEFAULT '',
                        "TypeId"             INTEGER NOT NULL DEFAULT 0,
                        "SystemId"           INTEGER NOT NULL DEFAULT 0,
                        "ProfileId"          INTEGER,
                        "State"              TEXT    NOT NULL DEFAULT '',
                        "StateTimerStart"    TEXT,
                        "StateTimerEnd"      TEXT,
                        "UnanchorsAt"        TEXT,
                        "FuelExpires"        TEXT,
                        "NextReinforceApply" TEXT,
                        "NextReinforceHour"  INTEGER,
                        "ReinforceHour"      INTEGER,
                        PRIMARY KEY ("CorporationId", "StructureId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiStructureNames" (
                        "StructureId"   INTEGER NOT NULL PRIMARY KEY,
                        "Name"          TEXT    NOT NULL DEFAULT '',
                        "SolarSystemId" INTEGER NOT NULL DEFAULT 0,
                        "OwnerId"       INTEGER NOT NULL DEFAULT 0,
                        "AllianceId"    INTEGER NOT NULL DEFAULT 0,
                        "TypeId"        INTEGER NOT NULL DEFAULT 0,
                        "X"             REAL    NOT NULL DEFAULT 0,
                        "Y"             REAL    NOT NULL DEFAULT 0,
                        "Z"             REAL    NOT NULL DEFAULT 0,
                        "NearestCelestialId" INTEGER NOT NULL DEFAULT 0,
                        "NearestCelestial"   TEXT    NOT NULL DEFAULT '',
                        "Status"        INTEGER NOT NULL DEFAULT 0,
                        "PulledAt"      TEXT    NOT NULL DEFAULT '2000-01-01T00:00:00+00:00'
                    )
                    """);
                foreach (var col in new[] {
                    """ALTER TABLE "EsiStructureNames" ADD COLUMN "OwnerId" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "EsiStructureNames" ADD COLUMN "AllianceId" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "EsiStructureNames" ADD COLUMN "TypeId" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "EsiStructureNames" ADD COLUMN "X" REAL NOT NULL DEFAULT 0""",
                    """ALTER TABLE "EsiStructureNames" ADD COLUMN "Y" REAL NOT NULL DEFAULT 0""",
                    """ALTER TABLE "EsiStructureNames" ADD COLUMN "Z" REAL NOT NULL DEFAULT 0""",
                    """ALTER TABLE "EsiStructureNames" ADD COLUMN "NearestCelestialId" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "EsiStructureNames" ADD COLUMN "NearestCelestial" TEXT NOT NULL DEFAULT ''""",
                    """ALTER TABLE "EsiStructureNames" ADD COLUMN "Status" INTEGER NOT NULL DEFAULT 0""",
                }) { try { db.Database.ExecuteSqlRaw(col); } catch { } }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiStructureNameFailures" (
                        "StructureId" INTEGER NOT NULL PRIMARY KEY,
                        "FailedAt"    TEXT    NOT NULL DEFAULT '2000-01-01T00:00:00+00:00',
                        "StatusCode"  INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                // Celestial positions for nearest-structure labelling. Normally created/populated by the
                // SDE import; created here (empty) so queries don't fail before the user re-imports.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SdeCelestials" (
                        "ItemId"        INTEGER NOT NULL PRIMARY KEY,
                        "SolarSystemId" INTEGER NOT NULL DEFAULT 0,
                        "TypeId"        INTEGER NOT NULL DEFAULT 0,
                        "Kind"          INTEGER NOT NULL DEFAULT 0,
                        "X"             REAL    NOT NULL DEFAULT 0,
                        "Y"             REAL    NOT NULL DEFAULT 0,
                        "Z"             REAL    NOT NULL DEFAULT 0,
                        "Name"          TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_SdeCelestials_System" ON "SdeCelestials" ("SolarSystemId")""");

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpStarbases" (
                        "CorporationId"   INTEGER NOT NULL,
                        "StarbaseId"      INTEGER NOT NULL,
                        "TypeId"          INTEGER NOT NULL DEFAULT 0,
                        "SystemId"        INTEGER NOT NULL DEFAULT 0,
                        "MoonId"          INTEGER NOT NULL DEFAULT 0,
                        "State"           TEXT    NOT NULL DEFAULT '',
                        "UnanchorAt"      TEXT,
                        "ReinforcedUntil" TEXT,
                        "OnlinedSince"    TEXT,
                        PRIMARY KEY ("CorporationId", "StarbaseId")
                    )
                    """);

                // Corp Structures: each structure's services, each tower's settings, and the fuel
                // in every bay with the reading its current run started from — see CorpFuelBay.
                // Mirrored for PostgreSQL in PostgresSchema.Tables.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpStructureServices" (
                        "CorporationId" INTEGER NOT NULL,
                        "StructureId"   INTEGER NOT NULL,
                        "Name"          TEXT    NOT NULL,
                        "State"         TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("CorporationId", "StructureId", "Name")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpStarbaseDetails" (
                        "CorporationId"            INTEGER NOT NULL,
                        "StarbaseId"               INTEGER NOT NULL,
                        "AllowAllianceMembers"     INTEGER NOT NULL DEFAULT 0,
                        "AllowCorporationMembers"  INTEGER NOT NULL DEFAULT 0,
                        "Anchor"                   TEXT    NOT NULL DEFAULT '',
                        "Unanchor"                 TEXT    NOT NULL DEFAULT '',
                        "Online"                   TEXT    NOT NULL DEFAULT '',
                        "Offline"                  TEXT    NOT NULL DEFAULT '',
                        "FuelBayTake"              TEXT    NOT NULL DEFAULT '',
                        "FuelBayView"              TEXT    NOT NULL DEFAULT '',
                        "AttackIfAtWar"            INTEGER NOT NULL DEFAULT 0,
                        "AttackIfSecurityDropping" INTEGER NOT NULL DEFAULT 0,
                        "AttackSecurityThreshold"  REAL,
                        "AttackStandingThreshold"  REAL,
                        "UseAllianceStandings"     INTEGER NOT NULL DEFAULT 0,
                        "PulledAt"                 TEXT    NOT NULL,
                        PRIMARY KEY ("CorporationId", "StarbaseId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpFuelBays" (
                        "CorporationId"    INTEGER NOT NULL,
                        "LocationId"       INTEGER NOT NULL,
                        "TypeId"           INTEGER NOT NULL,
                        "Quantity"         INTEGER NOT NULL DEFAULT 0,
                        "SeenAt"           TEXT    NOT NULL,
                        "BaselineQuantity" INTEGER NOT NULL DEFAULT 0,
                        "BaselineAt"       TEXT    NOT NULL,
                        PRIMARY KEY ("CorporationId", "LocationId", "TypeId")
                    )
                    """);
                // The fit each structure type should carry, per corporation (Corp Structures →
                // Config). Mirrored in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "CorpStructureFits" (
                        "CorporationId"   INTEGER NOT NULL,
                        "StructureTypeId" INTEGER NOT NULL,
                        "FitSource"       TEXT    NOT NULL DEFAULT '',
                        "FitId"           INTEGER NOT NULL DEFAULT 0,
                        "FitOwnerId"      INTEGER NOT NULL DEFAULT 0,
                        "FitName"         TEXT    NOT NULL DEFAULT '',
                        "Items"           TEXT    NOT NULL DEFAULT '',
                        "ItemsAt"         TEXT    NOT NULL,
                        PRIMARY KEY ("CorporationId", "StructureTypeId")
                    )
                    """);
                // Skyhooks (Corp Structures) and mercenary dens (Mercenary Dens). Mirrored in
                // PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpSkyhooks" (
                        "CorporationId"      INTEGER NOT NULL,
                        "SkyhookId"          INTEGER NOT NULL,
                        "PlanetId"           INTEGER NOT NULL DEFAULT 0,
                        "State"              TEXT    NOT NULL DEFAULT '',
                        "IsActive"           INTEGER NOT NULL DEFAULT 0,
                        "EffectiveWorkforce" INTEGER,
                        "ReinforcedUntil"    TEXT,
                        "TheftStart"         TEXT,
                        "TheftEnd"           TEXT,
                        "PulledAt"           TEXT,
                        PRIMARY KEY ("CorporationId", "SkyhookId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpSkyhookReagents" (
                        "CorporationId"  INTEGER NOT NULL,
                        "SkyhookId"      INTEGER NOT NULL,
                        "TypeId"         INTEGER NOT NULL,
                        "SecuredStock"   INTEGER NOT NULL DEFAULT 0,
                        "UnsecuredStock" INTEGER NOT NULL DEFAULT 0,
                        "LastCycle"      TEXT    NOT NULL,
                        PRIMARY KEY ("CorporationId", "SkyhookId", "TypeId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MumbleServers" (
                        "Id"                 INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"               TEXT    NOT NULL DEFAULT '',
                        "Host"               TEXT    NOT NULL DEFAULT '',
                        "Port"               INTEGER NOT NULL DEFAULT 64738,
                        "Username"           TEXT    NOT NULL DEFAULT '',
                        "Tokens"             TEXT    NOT NULL DEFAULT '',
                        "TrustedCertificate" TEXT    NOT NULL DEFAULT '',
                        "AutoConnect"        INTEGER NOT NULL DEFAULT 0,
                        "WhisperKey"         INTEGER NOT NULL DEFAULT 0,
                        "ShoutKey"           INTEGER NOT NULL DEFAULT 0,
                        "SelfMuted"          INTEGER NOT NULL DEFAULT 0,
                        "SelfDeafened"       INTEGER NOT NULL DEFAULT 0,
                        "LastChannel"        TEXT    NOT NULL DEFAULT '',
                        "VoiceActivated"     INTEGER NOT NULL DEFAULT 0,
                        "TalkTargets"        TEXT NOT NULL DEFAULT '',
                        "MuteKey"            INTEGER NOT NULL DEFAULT 0,
                        "DeafenKey"          INTEGER NOT NULL DEFAULT 0,
                        "PickKey"            INTEGER NOT NULL DEFAULT 0,
                        "PickLinks"          INTEGER NOT NULL DEFAULT 0,
                        "PickSubchannels"    INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MumbleUserVolumes" (
                        "ServerId" INTEGER NOT NULL DEFAULT 0,
                        "UserKey"  TEXT    NOT NULL DEFAULT '',
                        "Volume"   REAL    NOT NULL DEFAULT 1,
                        "LocalMute"  INTEGER NOT NULL DEFAULT 0,
                        "IgnoreText" INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("ServerId", "UserKey")
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "VoiceActivated" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "TalkTargets" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "MuteKey" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "DeafenKey" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "PickKey" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "PickLinks" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "PickSubchannels" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleUserVolumes" ADD COLUMN "LocalMute" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleUserVolumes" ADD COLUMN "IgnoreText" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MumbleDirectMessages" (
                        "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "ServerId"   INTEGER NOT NULL DEFAULT 0,
                        "Sender"     TEXT    NOT NULL DEFAULT '',
                        "Body"       TEXT    NOT NULL DEFAULT '',
                        "SentAt"     TEXT    NOT NULL DEFAULT '',
                        "IsOutgoing" INTEGER NOT NULL DEFAULT 0,
                        "PeerKey"    TEXT    NOT NULL DEFAULT '',
                        "PeerName"   TEXT    NOT NULL DEFAULT '',
                        "IsRead"     INTEGER NOT NULL DEFAULT 0,
                        "IsAlert"    INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleDirectMessages" ADD COLUMN "PeerKey" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleDirectMessages" ADD COLUMN "PeerName" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleDirectMessages" ADD COLUMN "IsRead" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleDirectMessages" ADD COLUMN "IsAlert" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_MumbleDirectMessages_Peer" ON "MumbleDirectMessages" ("ServerId", "PeerKey", "Id")""");
                // Which characters are one player's, as a connector last gave them: see LinkedCharacterStore.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "LinkedSources" (
                        "Source"      TEXT    NOT NULL PRIMARY KEY,
                        "Label"       TEXT    NOT NULL DEFAULT '',
                        "GeneratedAt" TEXT    NOT NULL DEFAULT '',
                        "ImportedAt"  TEXT    NOT NULL DEFAULT '',
                        "Accounts"    INTEGER NOT NULL DEFAULT 0,
                        "Characters"  INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "LinkedSources" ADD COLUMN "Label" TEXT NOT NULL DEFAULT '' """); } catch { /* already there */ }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "LinkedAccounts" (
                        "Source"          TEXT    NOT NULL DEFAULT '',
                        "AccountId"       INTEGER NOT NULL DEFAULT 0,
                        "Name"            TEXT    NOT NULL DEFAULT '',
                        "MainCharacterId" INTEGER NULL,
                        PRIMARY KEY ("Source", "AccountId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "LinkedCharacters" (
                        "Source"        TEXT    NOT NULL DEFAULT '',
                        "CharacterId"   INTEGER NOT NULL DEFAULT 0,
                        "AccountId"     INTEGER NOT NULL DEFAULT 0,
                        "Name"          TEXT    NOT NULL DEFAULT '',
                        "IsMain"        INTEGER NOT NULL DEFAULT 0,
                        "CorporationId" INTEGER NOT NULL DEFAULT 0,
                        "AllianceId"    INTEGER NULL,
                        "TokenValid"    INTEGER NULL,
                        PRIMARY KEY ("Source", "CharacterId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_LinkedCharacters_Account" ON "LinkedCharacters" ("Source", "AccountId")""");
                // The connectors the user set up, each with its key (hidden from the AI agent): see ConnectorService.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "Connectors" (
                        "Id"              INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Url"             TEXT    NOT NULL DEFAULT '',
                        "Name"            TEXT    NOT NULL DEFAULT '',
                        "Key"             TEXT    NOT NULL DEFAULT '',
                        "CharacterId"     INTEGER NOT NULL DEFAULT 0,
                        "CharacterName"   TEXT    NOT NULL DEFAULT '',
                        "Capabilities"    TEXT    NOT NULL DEFAULT '',
                        "Offers"          TEXT    NOT NULL DEFAULT '',
                        "Corporations"    TEXT    NOT NULL DEFAULT '',
                        "Alliances"       TEXT    NOT NULL DEFAULT '',
                        "Functions"       TEXT    NOT NULL DEFAULT '',
                        "FunctionsChosen" INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IrcServers" (
                        "Id"                 INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"               TEXT    NOT NULL DEFAULT '',
                        "Host"               TEXT    NOT NULL DEFAULT '',
                        "Port"               INTEGER NOT NULL DEFAULT 6697,
                        "Tls"                INTEGER NOT NULL DEFAULT 1,
                        "Nickname"           TEXT    NOT NULL DEFAULT '',
                        "Username"           TEXT    NOT NULL DEFAULT '',
                        "RealName"           TEXT    NOT NULL DEFAULT '',
                        "LoginKind"          INTEGER NOT NULL DEFAULT 0,
                        "Account"            TEXT    NOT NULL DEFAULT '',
                        "TrustedCertificate" TEXT    NOT NULL DEFAULT '',
                        "AlertWords"         TEXT    NOT NULL DEFAULT '',
                        "AwayMessage"        TEXT    NOT NULL DEFAULT '',
                        "OnConnect"          TEXT    NOT NULL DEFAULT '',
                        "AutoConnect"        INTEGER NOT NULL DEFAULT 0,
                        "StsHost"            TEXT    NOT NULL DEFAULT '',
                        "StsPort"            INTEGER NOT NULL DEFAULT 0,
                        "StsUntil"           TEXT    NOT NULL DEFAULT '',
                        "AvatarUrl"          TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "AutoConnect" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "StsHost" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "StsPort" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "StsUntil" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "AvatarUrl" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IrcChannels" (
                        "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "ServerId"  INTEGER NOT NULL DEFAULT 0,
                        "Name"      TEXT    NOT NULL DEFAULT '',
                        "AutoJoin"  INTEGER NOT NULL DEFAULT 1,
                        "Left"      INTEGER NOT NULL DEFAULT 0,
                        "AlertMode" INTEGER NOT NULL DEFAULT 1,
                        "RoomType"  INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_IrcChannels_Name" ON "IrcChannels" ("ServerId", "Name")""");
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IrcMessages" (
                        "Id"           INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "ServerId"     INTEGER NOT NULL DEFAULT 0,
                        "Conversation" TEXT    NOT NULL DEFAULT '',
                        "IsChannel"    INTEGER NOT NULL DEFAULT 0,
                        "Sender"       TEXT    NOT NULL DEFAULT '',
                        "Body"         TEXT    NOT NULL DEFAULT '',
                        "Kind"         INTEGER NOT NULL DEFAULT 0,
                        "SentAt"       TEXT    NOT NULL DEFAULT '',
                        "IsOutgoing"   INTEGER NOT NULL DEFAULT 0,
                        "IsRead"       INTEGER NOT NULL DEFAULT 0,
                        "IsAlert"      INTEGER NOT NULL DEFAULT 0,
                        "IsMention"    INTEGER NOT NULL DEFAULT 0,
                        "DedupeKey"    TEXT    NOT NULL DEFAULT '',
                        "MessageId"    TEXT    NOT NULL DEFAULT '',
                        "ReplyId"      TEXT    NOT NULL DEFAULT '',
                        "PeerName"     TEXT    NOT NULL DEFAULT '',
                        "Deleted"      INTEGER NOT NULL DEFAULT 0,
                        "DeletedReason" TEXT   NOT NULL DEFAULT ''
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcMessages" ADD COLUMN "Deleted" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcMessages" ADD COLUMN "DeletedReason" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_IrcMessages_Dedupe" ON "IrcMessages" ("ServerId", "DedupeKey")""");
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_IrcMessages_Conversation" ON "IrcMessages" ("ServerId", "Conversation", "Id")""");
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_IrcMessages_Unread" ON "IrcMessages" ("IsRead", "IsAlert")""");
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IrcReactions" (
                        "ServerId"     INTEGER NOT NULL,
                        "Conversation" TEXT    NOT NULL,
                        "Target"       TEXT    NOT NULL,
                        "Sender"       TEXT    NOT NULL,
                        "Emojis"       TEXT    NOT NULL DEFAULT '',
                        "UpdatedAt"    TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("ServerId", "Conversation", "Target", "Sender")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IrcLiveStates" (
                        "ServerId" INTEGER NOT NULL,
                        "Part"     TEXT    NOT NULL,
                        "Version"  INTEGER NOT NULL DEFAULT 0,
                        "Json"     TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("ServerId", "Part")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IrcCommands" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "ServerId"    INTEGER NOT NULL DEFAULT 0,
                        "Kind"        TEXT    NOT NULL DEFAULT '',
                        "Args"        TEXT    NOT NULL DEFAULT '',
                        "CreatedUnix" INTEGER NOT NULL DEFAULT 0,
                        "State"       INTEGER NOT NULL DEFAULT 0,
                        "Result"      TEXT    NOT NULL DEFAULT '',
                        "Error"       TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "JabberAccounts" (
                        "Id"                 INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"               TEXT    NOT NULL DEFAULT '',
                        "Address"            TEXT    NOT NULL DEFAULT '',
                        "Host"               TEXT    NOT NULL DEFAULT '',
                        "Port"               INTEGER NOT NULL DEFAULT 5222,
                        "DirectTls"          INTEGER NOT NULL DEFAULT 0,
                        "Resource"           TEXT    NOT NULL DEFAULT '',
                        "Nickname"           TEXT    NOT NULL DEFAULT '',
                        "TrustedCertificate" TEXT    NOT NULL DEFAULT '',
                        "AutoConnect"        INTEGER NOT NULL DEFAULT 0,
                        "AlertWords"         TEXT    NOT NULL DEFAULT '',
                        "SavedShow"          INTEGER NOT NULL DEFAULT 1,
                        "SavedStatus"        TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberAccounts" ADD COLUMN "SavedShow" INTEGER NOT NULL DEFAULT 1"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberAccounts" ADD COLUMN "SavedStatus" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "JabberRooms" (
                        "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "AccountId" INTEGER NOT NULL DEFAULT 0,
                        "RoomJid"   TEXT    NOT NULL DEFAULT '',
                        "Name"      TEXT    NOT NULL DEFAULT '',
                        "Nickname"  TEXT    NOT NULL DEFAULT '',
                        "AutoJoin"  INTEGER NOT NULL DEFAULT 1,
                        "Left"      INTEGER NOT NULL DEFAULT 0,
                        "AlertMode" INTEGER NOT NULL DEFAULT 1,
                        "ArchiveResumeFrom" TEXT NOT NULL DEFAULT '',
                        "RoomType"  INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberRooms" ADD COLUMN "ArchiveResumeFrom" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberRooms" ADD COLUMN "RoomType" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_JabberRooms_Room" ON "JabberRooms" ("AccountId", "RoomJid")""");
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "JabberLiveStates" (
                        "AccountId" INTEGER NOT NULL,
                        "Part"      TEXT    NOT NULL,
                        "Version"   INTEGER NOT NULL DEFAULT 0,
                        "Json"      TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("AccountId", "Part")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "JabberCommands" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "AccountId"   INTEGER NOT NULL DEFAULT 0,
                        "Kind"        TEXT    NOT NULL DEFAULT '',
                        "Args"        TEXT    NOT NULL DEFAULT '',
                        "CreatedUnix" INTEGER NOT NULL DEFAULT 0,
                        "State"       INTEGER NOT NULL DEFAULT 0,
                        "Result"      TEXT    NOT NULL DEFAULT '',
                        "Error"       TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "JabberMessages" (
                        "Id"           INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "AccountId"    INTEGER NOT NULL DEFAULT 0,
                        "Conversation" TEXT    NOT NULL DEFAULT '',
                        "IsRoom"       INTEGER NOT NULL DEFAULT 0,
                        "Sender"       TEXT    NOT NULL DEFAULT '',
                        "Body"         TEXT    NOT NULL DEFAULT '',
                        "SentAt"       TEXT    NOT NULL DEFAULT '',
                        "IsOutgoing"   INTEGER NOT NULL DEFAULT 0,
                        "IsRead"       INTEGER NOT NULL DEFAULT 0,
                        "IsAlert"      INTEGER NOT NULL DEFAULT 0,
                        "DedupeKey"    TEXT    NOT NULL DEFAULT '',
                        "MessageId"    TEXT    NOT NULL DEFAULT '',
                        "IsMention"    INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "IsMention" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "StanzaId" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "Deleted" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "DeletedReason" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_JabberMessages_Dedupe" ON "JabberMessages" ("AccountId", "DedupeKey")""");
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_JabberMessages_Conversation" ON "JabberMessages" ("AccountId", "Conversation", "Id")""");
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_JabberMessages_Unread" ON "JabberMessages" ("IsRead", "IsAlert")""");
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EmotePacks" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"        TEXT    NOT NULL DEFAULT '',
                        "Description" TEXT    NOT NULL DEFAULT '',
                        "Author"      TEXT    NOT NULL DEFAULT '',
                        "IconCode"    TEXT    NOT NULL DEFAULT '',
                        "AddedAt"     TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EmoteImages" (
                        "Hash"     TEXT    NOT NULL PRIMARY KEY,
                        "Bytes"    BLOB    NOT NULL,
                        "Width"    INTEGER NOT NULL DEFAULT 0,
                        "Height"   INTEGER NOT NULL DEFAULT 0,
                        "Animated" INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EmoteCodes" (
                        "PackId"    INTEGER NOT NULL,
                        "Code"      TEXT    NOT NULL,
                        "ImageHash" TEXT    NOT NULL DEFAULT '',
                        "Position"  INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("PackId", "Code")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_EmoteCodes_Image" ON "EmoteCodes" ("ImageHash")""");
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "JabberReactions" (
                        "AccountId"    INTEGER NOT NULL,
                        "Conversation" TEXT    NOT NULL,
                        "Target"       TEXT    NOT NULL,
                        "Sender"       TEXT    NOT NULL,
                        "Emojis"       TEXT    NOT NULL DEFAULT '',
                        "UpdatedAt"    TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("AccountId", "Conversation", "Target", "Sender")
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "ReplyId" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "ReplyQuote" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "OccupantId" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "Markable" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "SeenByThem" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberReactions" ADD COLUMN "SenderName" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ChatAvatars" (
                        "Hash"   TEXT    NOT NULL PRIMARY KEY,
                        "Bytes"  BLOB    NOT NULL,
                        "Width"  INTEGER NOT NULL DEFAULT 0,
                        "Height" INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ChatAvatarOwners" (
                        "Service"   TEXT    NOT NULL,
                        "ServerId"  INTEGER NOT NULL,
                        "Person"    TEXT    NOT NULL,
                        "Hash"      TEXT    NOT NULL DEFAULT '',
                        "UpdatedAt" TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("Service", "ServerId", "Person")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "JabberEmotePacks" (
                        "AccountId" INTEGER NOT NULL,
                        "PackId"    INTEGER NOT NULL,
                        "Position"  INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("AccountId", "PackId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiMercenaryDens" (
                        "CharacterId"          INTEGER NOT NULL,
                        "DenId"                INTEGER NOT NULL,
                        "TypeId"               INTEGER NOT NULL DEFAULT 0,
                        "PlanetId"             INTEGER NOT NULL DEFAULT 0,
                        "SkyhookId"            INTEGER NOT NULL DEFAULT 0,
                        "SkyhookCorporationId" INTEGER NOT NULL DEFAULT 0,
                        "State"                TEXT    NOT NULL DEFAULT '',
                        "Infomorphs"           INTEGER NOT NULL DEFAULT 0,
                        "DevelopmentAmount"    INTEGER NOT NULL DEFAULT 0,
                        "DevelopmentLevel"     INTEGER NOT NULL DEFAULT -1,
                        "AnarchyAmount"        INTEGER NOT NULL DEFAULT 0,
                        "AnarchyLevel"         INTEGER NOT NULL DEFAULT -1,
                        "ReinforcedUntil"      TEXT,
                        "PulledAt"             TEXT,
                        "PrevInfomorphs"       INTEGER,
                        "PrevPulledAt"         TEXT,
                        PRIMARY KEY ("CharacterId", "DenId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiMercenaryOperations" (
                        "CharacterId"   INTEGER NOT NULL,
                        "OperationId"   TEXT    NOT NULL,
                        "DenId"         INTEGER NOT NULL DEFAULT 0,
                        "DungeonTypeId" INTEGER NOT NULL DEFAULT 0,
                        "State"         TEXT    NOT NULL DEFAULT '',
                        "Expires"       TEXT    NOT NULL,
                        "SeenAt"        TEXT    NOT NULL,
                        PRIMARY KEY ("CharacterId", "OperationId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpFacilities" (
                        "CorporationId" INTEGER NOT NULL,
                        "FacilityId"    INTEGER NOT NULL,
                        "TypeId"        INTEGER NOT NULL DEFAULT 0,
                        "SystemId"      INTEGER NOT NULL DEFAULT 0,
                        "RegionId"      INTEGER,
                        "TaxRate"       REAL,
                        PRIMARY KEY ("CorporationId", "FacilityId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpMiningExtractions" (
                        "CorporationId"       INTEGER NOT NULL,
                        "MoonId"              INTEGER NOT NULL,
                        "StructureId"         INTEGER NOT NULL,
                        "ExtractionStartTime" TEXT    NOT NULL,
                        "ChunkArrivalTime"    TEXT    NOT NULL,
                        "NaturalDecayTime"    TEXT    NOT NULL,
                        PRIMARY KEY ("CorporationId", "MoonId", "StructureId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpMiningObservers" (
                        "CorporationId" INTEGER NOT NULL,
                        "ObserverId"    INTEGER NOT NULL,
                        "ObserverType"  TEXT    NOT NULL DEFAULT '',
                        "LastUpdated"   TEXT    NOT NULL,
                        PRIMARY KEY ("CorporationId", "ObserverId")
                    )
                    """);

                // One row per character, the corp they were in, ore and DAY — see
                // CorpMiningLedgerEntry. It replaces "EsiCorpMiningLedger", which was keyed without
                // the date and so held only each miner's newest day per ore.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpMiningLedgerDays" (
                        "CorporationId"         INTEGER NOT NULL,
                        "ObserverId"            INTEGER NOT NULL,
                        "LastUpdated"           TEXT    NOT NULL,
                        "CharacterId"           INTEGER NOT NULL,
                        "RecordedCorporationId" INTEGER NOT NULL DEFAULT 0,
                        "TypeId"                INTEGER NOT NULL,
                        "Quantity"              INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CorporationId", "ObserverId", "LastUpdated", "CharacterId",
                                     "RecordedCorporationId", "TypeId")
                    )
                    """);

                // Carry the old table's rows over, then drop it. Each date is put back at 00:00
                // UTC by rounding to the NEAREST midnight, as on PostgreSQL: the old reader stored
                // ESI's bare date as midnight in the polling machine's zone — with that offset
                // here, or converted to UTC in a database copied back from a server, where the
                // date's first ten characters can be the day before. SQLite reads the offset.
                try
                {
                    db.Database.ExecuteSqlRaw("""
                        INSERT OR IGNORE INTO "EsiCorpMiningLedgerDays"
                            ("CorporationId", "ObserverId", "LastUpdated", "CharacterId",
                             "RecordedCorporationId", "TypeId", "Quantity")
                        SELECT "CorporationId", "ObserverId",
                               COALESCE(date("LastUpdated", '+12 hours'), substr("LastUpdated", 1, 10))
                                   || ' 00:00:00+00:00',
                               "CharacterId", "RecordedCorporationId", "TypeId", "Quantity"
                        FROM "EsiCorpMiningLedger"
                        """);
                    db.Database.ExecuteSqlRaw("""DROP TABLE "EsiCorpMiningLedger" """);
                }
                catch { /* no old table — a fresh install, or already carried over */ }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpProjects" (
                        "CorporationId"   INTEGER NOT NULL,
                        "ProjectId"       TEXT    NOT NULL,
                        "Name"            TEXT    NOT NULL DEFAULT '',
                        "State"           TEXT    NOT NULL DEFAULT '',
                        "LastModified"    TEXT    NOT NULL DEFAULT '',
                        "ProgressCurrent" INTEGER NOT NULL DEFAULT 0,
                        "ProgressDesired" INTEGER NOT NULL DEFAULT 0,
                        "RewardInitial"   INTEGER NOT NULL DEFAULT 0,
                        "RewardRemaining" INTEGER NOT NULL DEFAULT 0,
                        "Description"     TEXT    NOT NULL DEFAULT '',
                        "Career"          TEXT    NOT NULL DEFAULT '',
                        "Created"         TEXT,
                        "RewardPerContrib" INTEGER NOT NULL DEFAULT 0,
                        "CreatorId"       INTEGER,
                        "CreatorName"     TEXT    NOT NULL DEFAULT '',
                        "UpdatedAt"       TEXT    NOT NULL DEFAULT '',
                        "IsStatic"        INTEGER NOT NULL DEFAULT 0,
                        "DetailUnavailable" INTEGER NOT NULL DEFAULT 0,
                        "ContributorsPending" INTEGER NOT NULL DEFAULT 0,
                        "ConfigType"      TEXT,
                        "ConfigurationJson" TEXT,
                        PRIMARY KEY ("CorporationId", "ProjectId")
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiCorpProjects" ADD COLUMN "DetailUnavailable" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                // Finished projects made static without their contributors. Mirrored in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiCorpProjects" ADD COLUMN "ContributorsPending" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Corporations" ADD COLUMN "DeniedEndpoints" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // Why the SSO refused an owner's refresh token; "" while it is good. Mirrored in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Characters" ADD COLUMN "TokenError" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Corporations" ADD COLUMN "TokenError" TEXT NOT NULL DEFAULT ''"""); } catch { }
                // Whether the structure alerts cover a corporation; on for all. Mirrored in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Corporations" ADD COLUMN "StructureAlerts" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                // Fits saved in the fitting tool, as EFT text. Mirrored in PostgresSchema.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "SavedFits" (
                        "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"       TEXT    NOT NULL DEFAULT '',
                        "ShipTypeId" INTEGER NOT NULL DEFAULT 0,
                        "Eft"        TEXT    NOT NULL DEFAULT '',
                        "State"      TEXT    NOT NULL DEFAULT '',
                        "UpdatedAt"  TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SavedFits" ADD COLUMN "State" TEXT NOT NULL DEFAULT ''"""); } catch { }
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_SavedFits_ShipTypeId" ON "SavedFits" ("ShipTypeId")""");
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "CorpTop10Excludes" (
                        "EntityId"   INTEGER NOT NULL,
                        "EntityType" TEXT    NOT NULL,
                        "EntityName" TEXT    NOT NULL DEFAULT '',
                        PRIMARY KEY ("EntityId", "EntityType")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiCorpProjectContributors" (
                        "CorporationId" INTEGER NOT NULL,
                        "ProjectId"     TEXT    NOT NULL,
                        "CharacterId"   INTEGER NOT NULL,
                        "Name"          TEXT    NOT NULL DEFAULT '',
                        "Contributed"   INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CorporationId", "ProjectId", "CharacterId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "CorpStandingProjects" (
                        "Id"              INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "CorporationId"   INTEGER NOT NULL,
                        "ProjectType"     TEXT    NOT NULL DEFAULT 'destroy_npc',
                        "ItemTypeId"      INTEGER,
                        "ItemTypeName"    TEXT    NOT NULL DEFAULT '',
                        "StationId"       INTEGER,
                        "StationName"     TEXT    NOT NULL DEFAULT '',
                        "ScopeType"       TEXT    NOT NULL DEFAULT 'system',
                        "SolarSystemId"   INTEGER,
                        "SolarSystemName" TEXT    NOT NULL DEFAULT '',
                        "ScopeEntityId"   INTEGER,
                        "ScopeEntityName" TEXT    NOT NULL DEFAULT '',
                        "MinAdm"          REAL,
                        "CreatedAt"       TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                p.Report((65, ShellText.SplashMarketTables));
                // ── Market pricing ────────────────────────────────────────────────────

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketPricingConfigs" (
                        "Id"            INTEGER NOT NULL CONSTRAINT "PK_MarketPricingConfigs" PRIMARY KEY AUTOINCREMENT,
                        "Method"        TEXT    NOT NULL DEFAULT 'Fuzzwork',
                        "LocationName"  TEXT    NOT NULL DEFAULT '',
                        "LocationId"    INTEGER NOT NULL DEFAULT 0,
                        "PriceType"     TEXT    NOT NULL DEFAULT 'Midpoint',
                        "AuthCharId"    INTEGER,
                        "IsEnabled"     INTEGER NOT NULL DEFAULT 1,
                        "SortOrder"     INTEGER NOT NULL DEFAULT 0,
                        "LastRefreshed" TEXT,
                        "LastStatus"    TEXT    NOT NULL DEFAULT '',
                        "StationFilter"       INTEGER,
                        "UsePercentileFilter" INTEGER NOT NULL DEFAULT 1,
                        "PercentilePercent"   REAL    NOT NULL DEFAULT 5.0
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketItemPrices" (
                        "ConfigId"   INTEGER NOT NULL,
                        "TypeId"     INTEGER NOT NULL,
                        "BuyPrice"   REAL    NOT NULL DEFAULT 0,
                        "SellPrice"  REAL    NOT NULL DEFAULT 0,
                        "Midpoint"   REAL    NOT NULL DEFAULT 0,
                        "FetchedAt"  TEXT    NOT NULL,
                        "FromMarketData" INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("ConfigId", "TypeId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketRawOrders" (
                        "ConfigId"     INTEGER NOT NULL,
                        "OrderId"      INTEGER NOT NULL,
                        "TypeId"       INTEGER NOT NULL,
                        "IsBuyOrder"   INTEGER NOT NULL DEFAULT 0,
                        "Price"        REAL    NOT NULL DEFAULT 0,
                        "VolumeRemain" INTEGER NOT NULL DEFAULT 0,
                        "VolumeTotal"  INTEGER NOT NULL DEFAULT 0,
                        "MinVolume"    INTEGER NOT NULL DEFAULT 1,
                        "LocationId"   INTEGER NOT NULL DEFAULT 0,
                        "SystemId"     INTEGER NOT NULL DEFAULT 0,
                        "Range"        TEXT    NOT NULL DEFAULT '',
                        "Issued"       TEXT    NOT NULL DEFAULT '2000-01-01T00:00:00+00:00',
                        "Duration"     INTEGER NOT NULL DEFAULT 0,
                        "FetchedAt"    TEXT    NOT NULL,
                        PRIMARY KEY ("ConfigId", "OrderId")
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_MarketRawOrders_TypeId"
                    ON "MarketRawOrders" ("ConfigId", "TypeId", "IsBuyOrder")
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "MarketDefaultSettings" (
                        "Id"                    INTEGER NOT NULL PRIMARY KEY,
                        "AssetValueConfigId"    INTEGER,
                        "AssetValuePriceType"   TEXT    NOT NULL DEFAULT 'Midpoint',
                        "ManufacturingConfigId" INTEGER,
                        "ManufacturingPriceType" TEXT   NOT NULL DEFAULT 'Sell',
                        "MissingPriceMarkupPct"      REAL    NOT NULL DEFAULT 15.0,
                        "FilterLowballBuyOrders"     INTEGER NOT NULL DEFAULT 1,
                        "LowballBuyOrderThresholdPct" REAL   NOT NULL DEFAULT 25.0,
                        "PurchaseWhenCheaper"        INTEGER NOT NULL DEFAULT 0,
                        "PurchaseThresholdPct"       REAL    NOT NULL DEFAULT 100.0,
                        "ContractAverageDays"        INTEGER NOT NULL DEFAULT 30,
                        "ContractCheckEnabled"       INTEGER NOT NULL DEFAULT 1,
                        "ContractCheckPct"           REAL    NOT NULL DEFAULT 50.0,
                        "ContractMinCountEnabled"    INTEGER NOT NULL DEFAULT 1,
                        "ContractMinCount"           INTEGER NOT NULL DEFAULT 3,
                        "NetWorthBuildCapEnabled"    INTEGER NOT NULL DEFAULT 1,
                        "NetWorthBuildCapPct"        REAL    NOT NULL DEFAULT 50.0,
                        "AcquisitionDays"            INTEGER NOT NULL DEFAULT 30,
                        "IgnoreContractPrices"       INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "AcquisitionDays" INTEGER NOT NULL DEFAULT 30"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "IgnoreContractPrices" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "PurchaseWhenCheaper" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "PurchaseThresholdPct" REAL NOT NULL DEFAULT 100.0"""); } catch { }
                // The contract price check and the Net Worth build-cost cap: both on for everyone,
                // existing installs included (the user's call, 2026-11-30).
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractCheckEnabled" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractCheckPct" REAL NOT NULL DEFAULT 50.0"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractMinCount" INTEGER NOT NULL DEFAULT 3"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractMinCountEnabled" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractAverageDays" INTEGER NOT NULL DEFAULT 30"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "NetWorthBuildCapEnabled" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "NetWorthBuildCapPct" REAL NOT NULL DEFAULT 50.0"""); } catch { }

                // Seed default region price sources on first run: The Forge and Domain,
                // all stations, high/low order filtering at 1%. Both rows evaluate their
                // NOT EXISTS guard against the pre-insert table state, so they seed together
                // only on a fresh install and never on an existing one.
                db.Database.ExecuteSqlRaw("""
                    INSERT INTO "MarketPricingConfigs"
                        ("Method", "LocationName", "LocationId", "PriceType", "IsEnabled", "SortOrder", "LastStatus", "StationFilter", "UsePercentileFilter", "PercentilePercent")
                    SELECT 'Region', 'The Forge', 10000002, 'Midpoint', 1, 0, '', NULL, 1, 1.0
                    WHERE NOT EXISTS (SELECT 1 FROM "MarketPricingConfigs")
                    UNION ALL
                    SELECT 'Region', 'Domain',    10000043, 'Midpoint', 1, 1, '', NULL, 1, 1.0
                    WHERE NOT EXISTS (SELECT 1 FROM "MarketPricingConfigs")
                    """);

                p.Report((78, ShellText.SplashIndustryTables));
                // ── Indy Parks ───────────────────────────────────────────────────────
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IndyParks" (
                        "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name"      TEXT    NOT NULL DEFAULT 'New Park',
                        "IsDefault" INTEGER NOT NULL DEFAULT 0,
                        "DefaultStructureId" INTEGER NULL
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IndyStructures" (
                        "Id"               INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "ParkId"           INTEGER NOT NULL,
                        "DisplayName"      TEXT    NOT NULL DEFAULT '',
                        "StructureTypeKey" TEXT    NOT NULL DEFAULT 'raitaru',
                        "SystemName"       TEXT    NOT NULL DEFAULT '',
                        "SecurityClass"    TEXT    NOT NULL DEFAULT 'nullsec',
                        "FacilityTax"      REAL    NOT NULL DEFAULT 1.0,
                        "RealStructureId"   INTEGER,
                        "RealStructureName" TEXT NOT NULL DEFAULT ''
                    )
                    """);
                // Existing parks predate the link to a real in-game facility.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IndyStructures" ADD COLUMN "RealStructureId" INTEGER"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IndyStructures" ADD COLUMN "RealStructureName" TEXT NOT NULL DEFAULT ''"""); } catch { }
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IndyStructureRigs" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "StructureId" INTEGER NOT NULL,
                        "SlotIndex"   INTEGER NOT NULL,
                        "RigTypeId"   INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IndyCategoryAssignments" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "ParkId"      INTEGER NOT NULL,
                        "CategoryKey" TEXT    NOT NULL DEFAULT '',
                        "StructureId" INTEGER
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IndyItemExceptions" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "ParkId"      INTEGER NOT NULL,
                        "TypeId"      INTEGER NOT NULL DEFAULT 0,
                        "TypeName"    TEXT    NOT NULL DEFAULT '',
                        "StructureId" INTEGER
                    )
                    """);


                // ── Build cost tables ─────────────────────────────────────────────────
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiAdjustedPrices" (
                        "TypeId"        INTEGER NOT NULL CONSTRAINT "PK_EsiAdjustedPrices" PRIMARY KEY,
                        "AdjustedPrice" REAL    NOT NULL DEFAULT 0,
                        "AveragePrice"  REAL    NOT NULL DEFAULT 0
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IndustryCostIndices" (
                        "SolarSystemId" INTEGER NOT NULL,
                        "Activity"      TEXT    NOT NULL,
                        "CostIndex"     REAL    NOT NULL DEFAULT 0,
                        CONSTRAINT "PK_IndustryCostIndices" PRIMARY KEY ("SolarSystemId", "Activity")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "BuildCosts" (
                        "TypeId"       INTEGER NOT NULL CONSTRAINT "PK_BuildCosts" PRIMARY KEY,
                        "TypeName"     TEXT    NOT NULL DEFAULT '',
                        "TotalCost"    REAL    NOT NULL DEFAULT 0,
                        "MaterialCost" REAL    NOT NULL DEFAULT 0,
                        "JobCost"      REAL    NOT NULL DEFAULT 0,
                        "BuildSeconds" REAL    NOT NULL DEFAULT 0,
                        "Bought"       INTEGER NOT NULL DEFAULT 0,
                        "UpdatedAt"    TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                // BuildSeconds added after the schema squash — backfill it on existing DBs.
                // ALTER throws if the column already exists, so swallow that one case.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "BuildCosts" ADD COLUMN "BuildSeconds" REAL NOT NULL DEFAULT 0"""); }
                catch { /* column already present */ }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "BuildCosts" ADD COLUMN "Bought" INTEGER NOT NULL DEFAULT 0"""); }
                catch { /* column already present */ }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ReprocessingValues" (
                        "TypeId" INTEGER NOT NULL CONSTRAINT "PK_ReprocessingValues" PRIMARY KEY,
                        "Value"  REAL    NOT NULL DEFAULT 0
                    )
                    """);

                // Seed default pricing on first run: value assets and manufacturing cost from
                // The Forge Sell prices, 15% markup for items with no sell orders, and treat
                // buy orders below 10% of build cost as lowball. Runs only when the singleton
                // row is absent (fresh install). Resolves the Forge config id by region so it
                // does not depend on autoincrement ordering.
                //
                // EVERY NOT NULL COLUMN IS NAMED, and must stay that way. The CREATE TABLE above
                // is dead code on a fresh install — EnsureCreated() has already built this table
                // from the entity, and it emits no DEFAULT clauses, because a C# initialiser is
                // not a SQL default. So the defaults written there only ever reach a database
                // through the ALTERs, which is to say only on machines that predate the column.
                // Omitting PurchaseWhenCheaper here is what stopped v0.9.10 starting for every
                // new user while working perfectly for everyone who already had it installed.
                db.Database.ExecuteSqlRaw("""
                    INSERT INTO "MarketDefaultSettings"
                        ("Id", "AssetValueConfigId", "AssetValuePriceType", "ManufacturingConfigId", "ManufacturingPriceType",
                         "MissingPriceMarkupPct", "FilterLowballBuyOrders", "LowballBuyOrderThresholdPct",
                         "PurchaseWhenCheaper", "PurchaseThresholdPct",
                         "ContractAverageDays", "ContractCheckEnabled", "ContractCheckPct",
                         "ContractMinCountEnabled", "ContractMinCount",
                         "NetWorthBuildCapEnabled", "NetWorthBuildCapPct", "AcquisitionDays",
                         "IgnoreContractPrices")
                    SELECT 1,
                           (SELECT "Id" FROM "MarketPricingConfigs" WHERE "LocationId" = 10000002 LIMIT 1), 'Sell',
                           (SELECT "Id" FROM "MarketPricingConfigs" WHERE "LocationId" = 10000002 LIMIT 1), 'Sell',
                           15.0, 1, 10.0,
                           0, 100.0,
                           30, 1, 50.0,
                           1, 3,
                           1, 50.0, 30,
                           0
                    WHERE NOT EXISTS (SELECT 1 FROM "MarketDefaultSettings")
                    """);

                p.Report((90, ShellText.SplashFinalizingSchema));
                // ── Application error log ─────────────────────────────────────────────

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "AppErrorLog" (
                        "Id"           INTEGER NOT NULL CONSTRAINT "PK_AppErrorLog" PRIMARY KEY AUTOINCREMENT,
                        "OccurredAt"   TEXT    NOT NULL,
                        "Source"       TEXT    NOT NULL DEFAULT '',
                        "Context"      TEXT    NOT NULL DEFAULT '',
                        "Message"      TEXT    NOT NULL DEFAULT '',
                        "InnerMessage" TEXT,
                        "HostName"     TEXT    NOT NULL DEFAULT '',
                        "Headless"     INTEGER NOT NULL DEFAULT 0,
                        "Severity"     INTEGER NOT NULL DEFAULT 0
                    )
                    """);

                // And for a file that already has the table. Which client wrote a row stopped being
                // obvious the moment several of them could share one log — and while SQLite has only
                // ever had one writer, a file copied to a server keeps its history.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AppErrorLog" ADD COLUMN "HostName" TEXT NOT NULL DEFAULT ''"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AppErrorLog" ADD COLUMN "Headless" INTEGER NOT NULL DEFAULT 0"""); } catch { }
                // Error, warning or note (LogSeverity); 0, an error, for everything already logged. Mirrored in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AppErrorLog" ADD COLUMN "Severity" INTEGER NOT NULL DEFAULT 0"""); } catch { }

                // ── Standing buy orders ──────────────────────────────────────────
                // User-declared intent; the live counterpart lives in EsiMarketOrders.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "StandingBuyOrders" (
                        "Id"           INTEGER NOT NULL CONSTRAINT "PK_StandingBuyOrders" PRIMARY KEY AUTOINCREMENT,
                        "TypeId"       INTEGER NOT NULL DEFAULT 0,
                        "TypeName"     TEXT    NOT NULL DEFAULT '',
                        "LocationId"   INTEGER NOT NULL DEFAULT 0,
                        "LocationName" TEXT    NOT NULL DEFAULT '',
                        "CreatedAt"    TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_StandingBuyOrders_TypeId_LocationId"
                    ON "StandingBuyOrders" ("TypeId", "LocationId")
                    """);

                // ── Worklist ─────────────────────────────────────────────────────
                // Only configuration and per-item state are stored. The items themselves are
                // recomputed from live data every refresh, so there is nothing here to keep in
                // step with the game.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WorklistMarketAlts" (
                        "Id"            INTEGER NOT NULL CONSTRAINT "PK_WorklistMarketAlts" PRIMARY KEY AUTOINCREMENT,
                        "LocationId"    INTEGER NOT NULL DEFAULT 0,
                        "LocationName"  TEXT    NOT NULL DEFAULT '',
                        "CharacterId"   INTEGER NOT NULL DEFAULT 0,
                        "CharacterName" TEXT    NOT NULL DEFAULT '',
                        "Note"          TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistMarketAlts_LocationId"
                    ON "WorklistMarketAlts" ("LocationId")
                    """);

                // Carry over rows from the table's former name. This never shipped, so the only
                // databases holding WorklistDesks are ones used to test the branch — but losing
                // someone's configuration to a rename is a poor trade for deleting four lines.
                try
                {
                    db.Database.ExecuteSqlRaw("""
                        INSERT OR IGNORE INTO "WorklistMarketAlts"
                            ("LocationId", "LocationName", "CharacterId", "CharacterName", "Note")
                        SELECT "LocationId", "LocationName", "CharacterId", "CharacterName", "Note"
                        FROM "WorklistDesks"
                        """);
                    db.Database.ExecuteSqlRaw("""DROP TABLE "WorklistDesks" """);
                }
                catch { /* no old table — the normal case on a fresh install */ }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WorklistInvRules" (
                        "Id"                INTEGER NOT NULL CONSTRAINT "PK_WorklistInvRules" PRIMARY KEY AUTOINCREMENT,
                        "GroupId"           INTEGER NOT NULL DEFAULT 0,
                        "ThresholdPercent"  REAL    NOT NULL DEFAULT 100,
                        "FillTargetPercent" REAL    NOT NULL DEFAULT 100,
                        "LocationId"        INTEGER NOT NULL DEFAULT 0,
                        "LocationName"      TEXT    NOT NULL DEFAULT '',
                        "Enabled"           INTEGER NOT NULL DEFAULT 1,
                        "IsFinalProduct"    INTEGER NOT NULL DEFAULT 0
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WorklistIndyChars" (
                        "Id"                    INTEGER NOT NULL CONSTRAINT "PK_WorklistIndyChars" PRIMARY KEY AUTOINCREMENT,
                        "CharacterId"           INTEGER NOT NULL DEFAULT 0,
                        "CharacterName"         TEXT    NOT NULL DEFAULT '',
                        "Manufacturing"         INTEGER NOT NULL DEFAULT 1,
                        "Reactions"             INTEGER NOT NULL DEFAULT 1,
                        "Science"               INTEGER NOT NULL DEFAULT 0,
                        "IncludeCorpAssets"     INTEGER NOT NULL DEFAULT 1,
                        "IncludePersonalAssets" INTEGER NOT NULL DEFAULT 1,
                        "Note"                  TEXT    NOT NULL DEFAULT '',
                        "SkillQueue"            INTEGER NOT NULL DEFAULT 1,
                        "PlanetaryIndustry"     INTEGER NOT NULL DEFAULT 1
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistIndyChars_CharacterId"
                    ON "WorklistIndyChars" ("CharacterId")
                    """);

                // ⚠️ Default 1, so every row that already exists keeps being checked. Adding this
                // column with no default would silence every character's skill queue on upgrade,
                // which is the opposite of what clearing a box is for.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "WorklistIndyChars" ADD COLUMN "SkillQueue" INTEGER NOT NULL DEFAULT 1"""); } catch { }

                // The PI box, on by default for the same reason: every character already listed
                // keeps doing PI until somebody clears it. Mirrored for PostgreSQL in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "WorklistIndyChars" ADD COLUMN "PlanetaryIndustry" INTEGER NOT NULL DEFAULT 1"""); } catch { }

                // Added after the rules table shipped on this branch, so it needs its own ALTER —
                // CREATE TABLE IF NOT EXISTS will not add a column to a table that already exists.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "WorklistInvRules" ADD COLUMN "Action" TEXT NOT NULL DEFAULT 'Buy' """); } catch { }

                // Whether the group is something the operation sells or flies. Ranks work that
                // unblocks it above work that only refills a buffer — see WorklistInvRule.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "WorklistInvRules" ADD COLUMN "IsFinalProduct" INTEGER NOT NULL DEFAULT 0"""); } catch { }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WorklistCorpAlts" (
                        "Id"              INTEGER NOT NULL CONSTRAINT "PK_WorklistCorpAlts" PRIMARY KEY AUTOINCREMENT,
                        "CorporationId"   INTEGER NOT NULL DEFAULT 0,
                        "CorporationName" TEXT    NOT NULL DEFAULT '',
                        "CharacterId"     INTEGER NOT NULL DEFAULT 0,
                        "CharacterName"   TEXT    NOT NULL DEFAULT '',
                        "Note"            TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistCorpAlts_CorporationId"
                    ON "WorklistCorpAlts" ("CorporationId")
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WorklistStationLevels" (
                        "Id"             INTEGER NOT NULL CONSTRAINT "PK_WorklistStationLevels" PRIMARY KEY AUTOINCREMENT,
                        "GroupId"        INTEGER NOT NULL DEFAULT 0,
                        "LocationId"     INTEGER NOT NULL DEFAULT 0,
                        "LocationName"   TEXT    NOT NULL DEFAULT '',
                        "AcceptsSurplus" INTEGER NOT NULL DEFAULT 0,
                        "Enabled"        INTEGER NOT NULL DEFAULT 1
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistStationLevels_GroupId_LocationId"
                    ON "WorklistStationLevels" ("GroupId", "LocationId")
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WorklistCharacterLevels" (
                        "Id"            INTEGER NOT NULL CONSTRAINT "PK_WorklistCharacterLevels" PRIMARY KEY AUTOINCREMENT,
                        "GroupId"       INTEGER NOT NULL DEFAULT 0,
                        "LocationId"    INTEGER NOT NULL DEFAULT 0,
                        "LocationName"  TEXT    NOT NULL DEFAULT '',
                        "CharacterId"   INTEGER NOT NULL DEFAULT 0,
                        "CharacterName" TEXT    NOT NULL DEFAULT '',
                        "Enabled"       INTEGER NOT NULL DEFAULT 1
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistCharacterLevels_Group_Location_Character"
                    ON "WorklistCharacterLevels" ("GroupId", "LocationId", "CharacterId")
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WorklistIndyScopeStations" (
                        "Id"           INTEGER NOT NULL CONSTRAINT "PK_WorklistIndyScopeStations" PRIMARY KEY AUTOINCREMENT,
                        "LocationId"   INTEGER NOT NULL DEFAULT 0,
                        "LocationName" TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistIndyScopeStations_LocationId"
                    ON "WorklistIndyScopeStations" ("LocationId")
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "WorklistItemStates" (
                        "Key"          TEXT NOT NULL CONSTRAINT "PK_WorklistItemStates" PRIMARY KEY,
                        "FirstSeenAt"  TEXT NOT NULL DEFAULT '',
                        "SnoozedUntil" TEXT NULL
                    )
                    """);

                // ── Client activity monitoring ───────────────────────────────────
                // Live session state per character, refreshed by the char.online /
                // char.location / char.ship polling endpoints.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "CharacterStatuses" (
                        "CharacterId"       INTEGER NOT NULL CONSTRAINT "PK_CharacterStatuses" PRIMARY KEY,
                        "Online"            INTEGER NOT NULL DEFAULT 0,
                        "LastLogin"         TEXT,
                        "LastLogout"        TEXT,
                        "LoginCount"        INTEGER,
                        "SolarSystemId"     INTEGER,
                        "StationId"         INTEGER,
                        "StructureId"       INTEGER,
                        "ShipTypeId"        INTEGER,
                        "ShipItemId"        INTEGER,
                        "ShipName"          TEXT,
                        "OnlineCheckedAt"   TEXT,
                        "LocationCheckedAt" TEXT,
                        "ShipCheckedAt"     TEXT,
                        "UndockedAt"        TEXT,
                        "UndockedFromId"    INTEGER,
                        "UndockedSystemId"  INTEGER,
                        "SystemChangedAt"   TEXT,
                        "PreviousSystemId"  INTEGER,
                        "UndockedShipTypeId" INTEGER,
                        "UndockedShipItemId" INTEGER,
                        "UndockedShipName"  TEXT
                    )
                    """);

                // Per-file parse position, so restarts resume rather than re-read or skip.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "GameLogFiles" (
                        "Path"           TEXT    NOT NULL CONSTRAINT "PK_GameLogFiles" PRIMARY KEY,
                        "CharacterId"    INTEGER,
                        "CharacterName"  TEXT,
                        "LastOffset"     INTEGER NOT NULL DEFAULT 0,
                        "LastLineNumber" INTEGER NOT NULL DEFAULT 0,
                        "LastFileLength" INTEGER NOT NULL DEFAULT 0,
                        "FirstSeenAt"    TEXT    NOT NULL DEFAULT '',
                        "LastParsedAt"   TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                // Parsed log lines. OccurredAt is an ISO string, not a DateTimeOffset —
                // EF Core + SQLite cannot translate DateTimeOffset comparisons in a Where.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "GameLogEvents" (
                        "Id"             INTEGER NOT NULL CONSTRAINT "PK_GameLogEvents" PRIMARY KEY AUTOINCREMENT,
                        "OccurredAt"     TEXT    NOT NULL DEFAULT '',
                        "Kind"           TEXT    NOT NULL DEFAULT '',
                        "CharacterId"    INTEGER,
                        "CharacterName"  TEXT,
                        "SourceFile"     TEXT    NOT NULL DEFAULT '',
                        "LineNumber"     INTEGER NOT NULL DEFAULT 0,
                        "Amount"         INTEGER,
                        "SecondaryAmount" INTEGER,
                        "SourceName"     TEXT,
                        "SourceShip"     TEXT,
                        "SourceCorp"     TEXT,
                        "SourceAlliance" TEXT,
                        "TargetName"     TEXT,
                        "TargetShip"     TEXT,
                        "TargetCorp"     TEXT,
                        "TargetAlliance" TEXT,
                        "Weapon"         TEXT,
                        "Quality"        TEXT,
                        "FromSystem"     TEXT,
                        "ToSystem"       TEXT,
                        "LocationName"   TEXT,
                        "RawText"        TEXT
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_GameLogEvents_SourceFile_LineNumber"
                    ON "GameLogEvents" ("SourceFile", "LineNumber")
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_GameLogEvents_OccurredAt"
                    ON "GameLogEvents" ("OccurredAt")
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_GameLogEvents_CharacterId_Kind"
                    ON "GameLogEvents" ("CharacterId", "Kind")
                    """);

                // Chat log import. Off by default and gated on a per-channel allowlist —
                // these rows contain other people's words, including private conversations.
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ChatLogFiles" (
                        "Path"                TEXT    NOT NULL CONSTRAINT "PK_ChatLogFiles" PRIMARY KEY,
                        "ChannelName"         TEXT    NOT NULL DEFAULT '',
                        "ChannelId"           TEXT,
                        "ListenerCharacterId" INTEGER,
                        "ListenerName"        TEXT,
                        "LastOffset"          INTEGER NOT NULL DEFAULT 0,
                        "LastLineNumber"      INTEGER NOT NULL DEFAULT 0,
                        "LastFileLength"      INTEGER NOT NULL DEFAULT 0,
                        "FirstSeenAt"         TEXT    NOT NULL DEFAULT '',
                        "LastParsedAt"        TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ChatMessages" (
                        "Id"                  INTEGER NOT NULL CONSTRAINT "PK_ChatMessages" PRIMARY KEY AUTOINCREMENT,
                        "OccurredAt"          TEXT    NOT NULL DEFAULT '',
                        "ChannelName"         TEXT    NOT NULL DEFAULT '',
                        "ChannelId"           TEXT,
                        "ListenerCharacterId" INTEGER,
                        "ListenerName"        TEXT,
                        "SenderName"          TEXT    NOT NULL DEFAULT '',
                        "Message"             TEXT    NOT NULL DEFAULT '',
                        "IsSystemMessage"     INTEGER NOT NULL DEFAULT 0,
                        "SystemName"          TEXT,
                        "SourceFile"          TEXT    NOT NULL DEFAULT '',
                        "LineNumber"          INTEGER NOT NULL DEFAULT 0
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_ChatMessages_SourceFile_LineNumber"
                    ON "ChatMessages" ("SourceFile", "LineNumber")
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_ChatMessages_OccurredAt"
                    ON "ChatMessages" ("OccurredAt")
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE INDEX IF NOT EXISTS "IX_ChatMessages_ChannelName_OccurredAt"
                    ON "ChatMessages" ("ChannelName", "OccurredAt")
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "AlertSettings" (
                        "Id"                    INTEGER NOT NULL PRIMARY KEY,
                        "SkillQueueEmpty"       INTEGER NOT NULL DEFAULT 1,
                        "SkillQueuePaused"      INTEGER NOT NULL DEFAULT 1,
                        "SkillQueueEmptyInDays" INTEGER NOT NULL DEFAULT 1,
                        "SkillQueueEmptyDays"   INTEGER NOT NULL DEFAULT 30,
                        "AssetSafety"                INTEGER NOT NULL DEFAULT 1,
                        "InactiveStandingProjects"   INTEGER NOT NULL DEFAULT 1,
                        "StandingBuyOrdersAttention" INTEGER NOT NULL DEFAULT 1,
                        "UnriggedIndustryJobs"       INTEGER NOT NULL DEFAULT 1,
                        "IndustryJobsReady"          INTEGER NOT NULL DEFAULT 1,
                        "OutstandingContracts"       INTEGER NOT NULL DEFAULT 1,
                        "ExpiringContracts"          INTEGER NOT NULL DEFAULT 1,
                        "PiExtractors"               INTEGER NOT NULL DEFAULT 1,
                        "PiStorage"                  INTEGER NOT NULL DEFAULT 1,
                        "PiInputs"                   INTEGER NOT NULL DEFAULT 1,
                        "PiFreeSlots"                INTEGER NOT NULL DEFAULT 1,
                        "PiStaleData"                INTEGER NOT NULL DEFAULT 1,
                        "UnreadMail"                 INTEGER NOT NULL DEFAULT 1,
                        "StructureFuel"              INTEGER NOT NULL DEFAULT 1,
                        "StructureFuelDays"          INTEGER NOT NULL DEFAULT 3,
                        "StructureAttacked"          INTEGER NOT NULL DEFAULT 1,
                        "StructureFitMissing"        INTEGER NOT NULL DEFAULT 1,
                        "StructureFitWrong"          INTEGER NOT NULL DEFAULT 1,
                        "StructureAmmoLow"           INTEGER NOT NULL DEFAULT 1,
                        "StructureAmmoPct"           INTEGER NOT NULL DEFAULT 50,
                        "StructureFightersLow"       INTEGER NOT NULL DEFAULT 1,
                        "StructureFightersPct"       INTEGER NOT NULL DEFAULT 50,
                        "DenAnarchy"                 INTEGER NOT NULL DEFAULT 1,
                        "DenAnarchyLevel"            INTEGER NOT NULL DEFAULT 3,
                        "DenAttacked"                INTEGER NOT NULL DEFAULT 1,
                        "DenNewMto"                  INTEGER NOT NULL DEFAULT 1
                    )
                    """);
                // Existing installs predate these alerts.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StandingBuyOrdersAttention" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "UnriggedIndustryJobs" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "IndustryJobsReady" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "OutstandingContracts" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "ExpiringContracts" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                // Planetary Industry alerts. Mirrored for PostgreSQL in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiExtractors" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiStorage" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiInputs" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiFreeSlots" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiStaleData" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                // Unread EVE mail. Mirrored for PostgreSQL in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "UnreadMail" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                // Structure alerts. Mirrored for PostgreSQL in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFuel" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFuelDays" INTEGER NOT NULL DEFAULT 3"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureAttacked" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFitMissing" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFitWrong" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureAmmoLow" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureAmmoPct" INTEGER NOT NULL DEFAULT 50"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFightersLow" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFightersPct" INTEGER NOT NULL DEFAULT 50"""); } catch { }
                // Mercenary den alerts. Mirrored for PostgreSQL in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "DenAnarchy" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "DenAnarchyLevel" INTEGER NOT NULL DEFAULT 3"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "DenAttacked" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "DenNewMto" INTEGER NOT NULL DEFAULT 1"""); } catch { }
                // Every alert on by default. Named in full for the same reason as the market seed
                // above, and with an extra sting: OR IGNORE swallows a NOT NULL violation rather
                // than raising it, so the short form did not fail — it inserted nothing at all, and
                // new users simply had no alert settings row. Silence, not a crash, which is why it
                // survived a release unnoticed.
                db.Database.ExecuteSqlRaw("""
                    INSERT OR IGNORE INTO "AlertSettings"
                        ("Id", "SkillQueueEmpty", "SkillQueuePaused", "SkillQueueEmptyInDays", "SkillQueueEmptyDays",
                         "AssetSafety", "InactiveStandingProjects", "StandingBuyOrdersAttention", "UnriggedIndustryJobs", "IndustryJobsReady",
                         "OutstandingContracts", "ExpiringContracts",
                         "PiExtractors", "PiStorage", "PiInputs", "PiFreeSlots", "PiStaleData", "UnreadMail",
                         "StructureFuel", "StructureFuelDays", "StructureAttacked", "StructureFitMissing", "StructureFitWrong",
                         "StructureAmmoLow", "StructureAmmoPct", "StructureFightersLow", "StructureFightersPct",
                         "DenAnarchy", "DenAnarchyLevel", "DenAttacked", "DenNewMto")
                    VALUES (1, 1, 1, 1, 30, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
                            1, 3, 1, 1, 1, 1, 50, 1, 50,
                            1, 3, 1, 1)
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "TradeOpportunitiesSettings" (
                        "Id"                     INTEGER NOT NULL PRIMARY KEY,
                        "ExcludedMarketGroupIds" TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                // Defaults for new installs: Blueprints & Reactions (2), Ship SKINs (1954),
                // Special Edition Assets (1659), Apparel (1396), Skills (150), Trade Goods (19).
                db.Database.ExecuteSqlRaw("""
                    INSERT OR IGNORE INTO "TradeOpportunitiesSettings" ("Id", "ExcludedMarketGroupIds") VALUES (1, '2,1954,1659,1396,150,19')
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "IndustryOpportunitiesSettings" (
                        "Id"                     INTEGER NOT NULL PRIMARY KEY,
                        "ExcludedMarketGroupIds" TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                // No default exclusions for Industry Opportunities.
                db.Database.ExecuteSqlRaw("""
                    INSERT OR IGNORE INTO "IndustryOpportunitiesSettings" ("Id", "ExcludedMarketGroupIds") VALUES (1, '')
                    """);
                // Groups an item must be in to be listed; empty for every group. Mirrored for
                // PostgreSQL in PostgresSchema.
                try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IndustryOpportunitiesSettings" ADD COLUMN "IncludedMarketGroupIds" TEXT NOT NULL DEFAULT ''"""); } catch { }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "DismissedAlerts" (
                        "CharacterId"    INTEGER NOT NULL,
                        "NotificationId" INTEGER NOT NULL,
                        PRIMARY KEY ("CharacterId", "NotificationId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "AppPreferences" (
                        "Key"   TEXT NOT NULL PRIMARY KEY,
                        "Value" TEXT NOT NULL
                    )
                    """);
                // ── Eve Mail ─────────────────────────────────────────────────────────
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiMailHeaders" (
                        "MailId"       INTEGER NOT NULL,
                        "CharacterId"  INTEGER NOT NULL,
                        "FromId"       INTEGER NOT NULL DEFAULT 0,
                        "FromName"     TEXT    NOT NULL DEFAULT '',
                        "Subject"      TEXT    NOT NULL DEFAULT '',
                        "Timestamp"    TEXT    NOT NULL DEFAULT '',
                        "IsRead"       INTEGER NOT NULL DEFAULT 0,
                        "Labels"       TEXT    NOT NULL DEFAULT '',
                        "BodyFetched"  INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("MailId", "CharacterId")
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiMailBodies" (
                        "MailId" INTEGER NOT NULL PRIMARY KEY,
                        "Body"   TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiMailRecipients" (
                        "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "MailId"        INTEGER NOT NULL,
                        "RecipientId"   INTEGER NOT NULL DEFAULT 0,
                        "RecipientType" TEXT    NOT NULL DEFAULT '',
                        "RecipientName" TEXT    NOT NULL DEFAULT ''
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "EsiMailLabels" (
                        "CharacterId"  INTEGER NOT NULL,
                        "LabelId"      INTEGER NOT NULL,
                        "Name"         TEXT    NOT NULL DEFAULT '',
                        "Color"        TEXT    NOT NULL DEFAULT '',
                        "UnreadCount"  INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("CharacterId", "LabelId")
                    )
                    """);
                // One-time migration: copy data from old EveMail* tables then drop them
                foreach (var (oldTbl, newTbl) in new[] {
                    ("EveMailHeaders", "EsiMailHeaders"), ("EveMailBodies", "EsiMailBodies"),
                    ("EveMailRecipients", "EsiMailRecipients"), ("EveMailLabels", "EsiMailLabels") })
                {
                    try
                    {
                        // oldTbl/newTbl come from the fixed array above, not external input — table
                        // identifiers can't be parameterized via ExecuteSql anyway, so ExecuteSqlRaw
                        // is the correct tool here despite the analyzer's generic warning.
    #pragma warning disable EF1002
                        db.Database.ExecuteSqlRaw($"INSERT OR IGNORE INTO \"{newTbl}\" SELECT * FROM \"{oldTbl}\"");   // NOSONAR - both names come from the fixed array above.
                        db.Database.ExecuteSqlRaw($"DROP TABLE \"{oldTbl}\"");   // NOSONAR - the name comes from the fixed array above.
    #pragma warning restore EF1002
                    }
                    catch { /* table already gone — migration already ran */ }
                }

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "KillMailDetails" (
                        "KillMailId"        INTEGER NOT NULL PRIMARY KEY,
                        "KillMailHash"      TEXT    NOT NULL DEFAULT '',
                        "KillMailTime"      TEXT    NOT NULL DEFAULT '',
                        "SolarSystemId"     INTEGER NOT NULL DEFAULT 0,
                        "MoonId"            INTEGER,
                        "WarId"             INTEGER,
                        "VictimCharId"      INTEGER NOT NULL DEFAULT 0,
                        "VictimCorpId"      INTEGER NOT NULL DEFAULT 0,
                        "VictimAllianceId"  INTEGER,
                        "VictimFactionId"   INTEGER,
                        "VictimShipTypeId"  INTEGER NOT NULL DEFAULT 0,
                        "VictimDamageTaken" INTEGER NOT NULL DEFAULT 0,
                        "VictimPosX"        REAL,
                        "VictimPosY"        REAL,
                        "VictimPosZ"        REAL
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "KillMailAttackers" (
                        "Id"             INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "KillMailId"     INTEGER NOT NULL,
                        "CharacterId"    INTEGER,
                        "CorporationId"  INTEGER,
                        "AllianceId"     INTEGER,
                        "FactionId"      INTEGER,
                        "DamageDone"     INTEGER NOT NULL DEFAULT 0,
                        "FinalBlow"      INTEGER NOT NULL DEFAULT 0,
                        "SecurityStatus" REAL    NOT NULL DEFAULT 0.0,
                        "ShipTypeId"     INTEGER,
                        "WeaponTypeId"   INTEGER
                    )
                    """);
                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "KillMailItems" (
                        "Id"                INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "KillMailId"        INTEGER NOT NULL,
                        "Flag"              INTEGER NOT NULL DEFAULT 0,
                        "ItemTypeId"        INTEGER NOT NULL DEFAULT 0,
                        "QuantityDestroyed" INTEGER,
                        "QuantityDropped"   INTEGER,
                        "Singleton"         INTEGER NOT NULL DEFAULT 0
                    )
                    """);

                db.Database.ExecuteSqlRaw("""
                    CREATE TABLE IF NOT EXISTS "ZkbKillFlags" (
                        "KillMailId"  INTEGER NOT NULL PRIMARY KEY,
                        "SeenOnZkbAt" TEXT,
                        "PostedAt"    TEXT,
                        "PostResult"  TEXT    NOT NULL DEFAULT ''
                    )
                    """);

                // Added once zKillboard import pushed KillMailDetails/Attackers/Items well past
                // the row counts these tables saw before (100K+ and growing continuously via
                // the firehose) — without these, the Kills browser's "most recent N" query and
                // its per-kill attacker/item lookups were full-table scans.
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailDetails_KillMailTime" ON "KillMailDetails" ("KillMailTime")""");
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailAttackers_KillMailId" ON "KillMailAttackers" ("KillMailId")""");
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailItems_KillMailId" ON "KillMailItems" ("KillMailId")""");

                // ⚠️ These two are what make the Corporations and Alliances pages of the entity
                // browser usable. Their header runs COUNT(DISTINCT CharacterId) and COUNT(*) over
                // KillMailAttackers filtered on CorporationId / AllianceId — neither of which was
                // indexed, so both were full scans. Measured on a 10,000-member corporation against 8.4M attacker
                // rows: 22 seconds warm for one corp header, against 139 ms for the same figures on
                // a pilot, which filters on the already-indexed CharacterId. That asymmetry was the
                // whole bug — pilots opened instantly while corps looked hung.
                //
                // It only became a problem when the zKillboard import took this table from our own
                // kills to universe-wide. The scan was always there; the table was small enough that
                // nobody could feel it.
                //
                // ⚠️ KillMailId MUST be the second column. These served the header counts on
                // (CorporationId, CharacterId) alone, but that made things far worse elsewhere: the
                // Kills/Losses tab's CTE correlates on BOTH ids —
                //     EXISTS (SELECT 1 FROM KillMailAttackers a
                //             WHERE a.KillMailId = k.KillMailId AND a.CorporationId = @id)
                // — and once a CorporationId index existed SQLite preferred it over
                // IX_KillMailAttackers_KillMailId, then had to visit the table for every row to check
                // KillMailId. That query ran in 1.7s with no CorporationId index at all and did not
                // finish inside 10 minutes with the two-column one. With KillMailId second the EXISTS
                // is a direct seek, and CharacterId/CorporationId trailing still cover the counts.
                //
                // The lesson worth keeping: adding an index changed a plan that was already fine.
                // Measure the queries around the one being fixed, not just the one being fixed.
                db.Database.ExecuteSqlRaw("""DROP INDEX IF EXISTS "IX_KillMailAttackers_CorporationId" """);
                db.Database.ExecuteSqlRaw("""DROP INDEX IF EXISTS "IX_KillMailAttackers_AllianceId" """);
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailAttackers_Corp" ON "KillMailAttackers" ("CorporationId", "KillMailId", "CharacterId")""");
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailAttackers_Alliance" ON "KillMailAttackers" ("AllianceId", "KillMailId", "CorporationId")""");

                // ── Retired: WorklistOrderRules ─────────────────────────────────────
                // The Worklist's per-park order rules were replaced by the source toggles in
                // WorklistSettings (see IsSourceEnabled), which express the same intent without a
                // table to keep in step. Nothing has read this since; dropped so a fresh install and
                // an upgraded one have the same schema.
                db.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "WorklistOrderRules" """);

                // ── Structures — the app's own editable record ──────────────────────
                // Fed from EsiStructureNames by the polling sync, but never written by it: the UI
                // edits this table, so ESI-owned data stays ESI-owned. StructureId is the in-game
                // location id and is the primary key, which is what makes a hand-added row and a
                // polled row the same record.
                foreach (var sql in new[]
                {
                    """
                    CREATE TABLE IF NOT EXISTS "Structures" (
                        "StructureId"        INTEGER NOT NULL PRIMARY KEY,
                        "Name"               TEXT    NOT NULL DEFAULT '',
                        "SolarSystemId"      INTEGER NOT NULL DEFAULT 0,
                        "TypeId"             INTEGER NOT NULL DEFAULT 0,
                        "OwnerId"            INTEGER NOT NULL DEFAULT 0,
                        "AllianceId"         INTEGER NOT NULL DEFAULT 0,
                        "X"                  REAL    NOT NULL DEFAULT 0,
                        "Y"                  REAL    NOT NULL DEFAULT 0,
                        "Z"                  REAL    NOT NULL DEFAULT 0,
                        "NearestCelestialId" INTEGER NOT NULL DEFAULT 0,
                        "NearestCelestial"   TEXT    NOT NULL DEFAULT '',
                        "Status"             INTEGER NOT NULL DEFAULT 0,
                        "Notes"              TEXT    NOT NULL DEFAULT '',
                        "FacesTowardId"      INTEGER NOT NULL DEFAULT 0,
                        "UpdatedBy"          TEXT    NOT NULL DEFAULT 'esi',
                        "UpdatedAt"          TEXT    NOT NULL DEFAULT '2000-01-01 00:00:00+00:00')
                    """,
                    // Which way a structure faces, added later: 0, not set, for every existing row.
                    // Throws "duplicate column" where it is already there, which the loop's catch
                    // takes as success. Mirrored in PostgresSchema.
                    """ALTER TABLE "Structures" ADD COLUMN "FacesTowardId" INTEGER NOT NULL DEFAULT 0""",
                    """
                    CREATE TABLE IF NOT EXISTS "StructureFittings" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "StructureId" INTEGER NOT NULL,
                        "Band"        TEXT    NOT NULL DEFAULT '',
                        "SlotIndex"   INTEGER NOT NULL DEFAULT 0,
                        "TypeId"      INTEGER NOT NULL DEFAULT 0)
                    """,
                    // Unique so a slot can only hold one module — the constraint, not the UI, is what
                    // guarantees it.
                    """CREATE UNIQUE INDEX IF NOT EXISTS "IX_StructureFittings_Slot" ON "StructureFittings" ("StructureId","Band","SlotIndex")""",
                    """
                    CREATE TABLE IF NOT EXISTS "EveRefStructures" (
                        "StructureId"   INTEGER NOT NULL PRIMARY KEY,
                        "Name"          TEXT    NOT NULL DEFAULT '',
                        "OwnerId"       INTEGER NOT NULL DEFAULT 0,
                        "SolarSystemId" INTEGER NOT NULL DEFAULT 0,
                        "RegionId"      INTEGER NOT NULL DEFAULT 0,
                        "TypeId"        INTEGER NOT NULL DEFAULT 0,
                        "X"             REAL    NOT NULL DEFAULT 0,
                        "Y"             REAL    NOT NULL DEFAULT 0,
                        "Z"             REAL    NOT NULL DEFAULT 0,
                        "IsPublic"      INTEGER NOT NULL DEFAULT 0,
                        "IsMarket"      INTEGER NOT NULL DEFAULT 0,
                        "FirstSeen"     TEXT    NOT NULL DEFAULT '',
                        "FetchedAt"     TEXT    NOT NULL DEFAULT '2000-01-01 00:00:00+00:00')
                    """,
                    """
                    CREATE TABLE IF NOT EXISTS "IndyStructureServices" (
                        "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "StructureId" INTEGER NOT NULL,
                        "TypeId"      INTEGER NOT NULL DEFAULT 0)
                    """,
                    """CREATE INDEX IF NOT EXISTS "IX_IndyStructureServices_StructureId" ON "IndyStructureServices" ("StructureId")""",
                })
                {
                    try { db.Database.ExecuteSqlRaw(sql); } catch { /* already present */ }
                }

                // "Which killmails was this character an attacker on" — the Overview's kill count,
                // and the one direction the KillMailId index above cannot serve. At 7.8M attacker
                // rows it was a full SCAN taking ~600 ms, repeated on every 60-second Overview
                // refresh. Both columns are in the index so the sub-query is answered from the
                // index alone: measured 599 ms -> under 1 ms, plan SCAN -> SEARCH USING COVERING
                // INDEX. Worth its disk on a table this size.
                db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailAttackers_CharacterId" ON "KillMailAttackers" ("CharacterId", "KillMailId")""");

                // ── Map statistics — hourly buckets + daily rollup ──────────────────
                // Keyed by the CCP hour bucket, not by fetch time, so a row from the live ESI
                // poll and the same hour recovered later from the EVE Ref archive collide on the
                // primary key rather than duplicating.
                foreach (var sql in new[]
                {
                    """
                    CREATE TABLE IF NOT EXISTS "MapSystemJumps" (
                        "Bucket"    TEXT    NOT NULL,
                        "SystemId"  INTEGER NOT NULL,
                        "ShipJumps" INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("Bucket", "SystemId")
                    )
                    """,
                    """
                    CREATE TABLE IF NOT EXISTS "MapSystemKills" (
                        "Bucket"    TEXT    NOT NULL,
                        "SystemId"  INTEGER NOT NULL,
                        "ShipKills" INTEGER NOT NULL DEFAULT 0,
                        "PodKills"  INTEGER NOT NULL DEFAULT 0,
                        "NpcKills"  INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("Bucket", "SystemId")
                    )
                    """,
                    """
                    CREATE TABLE IF NOT EXISTS "MapSystemDailies" (
                        "Day"       TEXT    NOT NULL,
                        "SystemId"  INTEGER NOT NULL,
                        "ShipJumps" INTEGER NOT NULL DEFAULT 0,
                        "ShipKills" INTEGER NOT NULL DEFAULT 0,
                        "PodKills"  INTEGER NOT NULL DEFAULT 0,
                        "NpcKills"  INTEGER NOT NULL DEFAULT 0,
                        "Hours"     INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("Day", "SystemId")
                    )
                    """,
                    """
                    CREATE TABLE IF NOT EXISTS "MapSovereignties" (
                        "Bucket"        TEXT    NOT NULL,
                        "SystemId"      INTEGER NOT NULL,
                        "FactionId"     INTEGER,
                        "CorporationId" INTEGER,
                        "AllianceId"    INTEGER,
                        PRIMARY KEY ("Bucket", "SystemId")
                    )
                    """,
                    """
                    CREATE TABLE IF NOT EXISTS "MapSovStructures" (
                        "Bucket"          TEXT    NOT NULL,
                        "StructureId"     INTEGER NOT NULL,
                        "SystemId"        INTEGER NOT NULL,
                        "AllianceId"      INTEGER,
                        "StructureTypeId" INTEGER NOT NULL DEFAULT 0,
                        "Adm"             REAL,
                        "VulnerableStart" TEXT,
                        "VulnerableEnd"   TEXT,
                        PRIMARY KEY ("Bucket", "StructureId")
                    )
                    """,
                    """
                    CREATE TABLE IF NOT EXISTS "MapIndustryIndices" (
                        "Bucket"    TEXT    NOT NULL,
                        "SystemId"  INTEGER NOT NULL,
                        "Activity"  TEXT    NOT NULL,
                        "CostIndex" REAL    NOT NULL DEFAULT 0,
                        PRIMARY KEY ("Bucket", "SystemId", "Activity")
                    )
                    """,
                    """
                    CREATE TABLE IF NOT EXISTS "MapFactionWarfares" (
                        "Bucket"                 TEXT    NOT NULL,
                        "SystemId"               INTEGER NOT NULL,
                        "OwnerFactionId"         INTEGER NOT NULL DEFAULT 0,
                        "OccupierFactionId"      INTEGER NOT NULL DEFAULT 0,
                        "ContestedState"         TEXT    NOT NULL DEFAULT '',
                        "VictoryPoints"          INTEGER NOT NULL DEFAULT 0,
                        "VictoryPointsThreshold" INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("Bucket", "SystemId")
                    )
                    """,
                    """
                    CREATE TABLE IF NOT EXISTS "MapIncursions" (
                        "Bucket"          TEXT    NOT NULL,
                        "ConstellationId" INTEGER NOT NULL,
                        "StagingSystemId" INTEGER NOT NULL DEFAULT 0,
                        "FactionId"       INTEGER NOT NULL DEFAULT 0,
                        "State"           TEXT    NOT NULL DEFAULT '',
                        "Influence"       REAL    NOT NULL DEFAULT 0,
                        "HasBoss"         INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("Bucket", "ConstellationId")
                    )
                    """,
                    // Records that a bucket was fetched at all. A quiet hour legitimately produces
                    // no stat rows, so without this an empty hour is indistinguishable from one we
                    // never had — and every gap-fill pass would re-download it forever.
                    """
                    CREATE TABLE IF NOT EXISTS "MapStatBuckets" (
                        "Dataset"  TEXT    NOT NULL,
                        "Bucket"   TEXT    NOT NULL,
                        "StoredAt" TEXT    NOT NULL,
                        "Source"   TEXT    NOT NULL DEFAULT '',
                        "RowCount" INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY ("Dataset", "Bucket")
                    )
                    """,
                    """CREATE INDEX IF NOT EXISTS "IX_MapSystemJumps_Bucket"     ON "MapSystemJumps"    ("Bucket")""",
                    """CREATE INDEX IF NOT EXISTS "IX_MapSystemKills_Bucket"     ON "MapSystemKills"    ("Bucket")""",
                    """CREATE INDEX IF NOT EXISTS "IX_MapSystemDailies_Day"      ON "MapSystemDailies"  ("Day")""",
                    """CREATE INDEX IF NOT EXISTS "IX_MapSovereignties_Bucket"   ON "MapSovereignties"  ("Bucket")""",
                    """CREATE INDEX IF NOT EXISTS "IX_MapSovStructures_SystemId" ON "MapSovStructures"  ("SystemId")""",
                    // The system view lists recent kills for one system; without this it is a full
                    // scan of a table that is well past half a million rows.
                    """CREATE INDEX IF NOT EXISTS "IX_KillMailDetails_SolarSystemId" ON "KillMailDetails" ("SolarSystemId")""",
                    """CREATE INDEX IF NOT EXISTS "IX_EsiStructureNames_SolarSystemId" ON "EsiStructureNames" ("SolarSystemId")""",

                    // ── SDE tables added after this database was last imported ──────────
                    // The SDE importer creates its own tables, but only while an import runs. A
                    // database imported before one of these was introduced therefore has code
                    // querying a table that does not exist yet, which throws rather than returning
                    // nothing — the Universe tool died on "no such table: SdePlanetResources".
                    // Creating them empty here means the feature is simply blank until the next
                    // import instead of breaking the page.
                    """CREATE TABLE IF NOT EXISTS "SdePlanetResources" ("PlanetId" INTEGER NOT NULL PRIMARY KEY, "Power" INTEGER NOT NULL DEFAULT 0, "Workforce" INTEGER NOT NULL DEFAULT 0, "ReagentPerCycle" INTEGER NOT NULL DEFAULT 0, "ReagentCycleTime" INTEGER NOT NULL DEFAULT 0, "SecuredCapacity" INTEGER NOT NULL DEFAULT 0)""",
                    """CREATE TABLE IF NOT EXISTS "SdeAgents" ("AgentId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '', "CorporationId" INTEGER NOT NULL DEFAULT 0, "LocationId" INTEGER NOT NULL DEFAULT 0, "AgentTypeId" INTEGER NOT NULL DEFAULT 0, "DivisionId" INTEGER NOT NULL DEFAULT 0, "Level" INTEGER NOT NULL DEFAULT 0, "IsLocator" INTEGER NOT NULL DEFAULT 0)""",
                    """CREATE INDEX IF NOT EXISTS "IX_SdeAgents_Location" ON "SdeAgents" ("LocationId")""",
                    """CREATE TABLE IF NOT EXISTS "SdeAgentTypes" ("AgentTypeId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
                    """CREATE TABLE IF NOT EXISTS "SdeCorpDivisions" ("DivisionId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
                    """CREATE TABLE IF NOT EXISTS "SdeStationServices" ("ServiceId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
                    """CREATE TABLE IF NOT EXISTS "SdeStationOperations" ("OperationId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
                    """CREATE TABLE IF NOT EXISTS "SdeStationOperationServices" ("OperationId" INTEGER NOT NULL, "ServiceId" INTEGER NOT NULL, PRIMARY KEY ("OperationId", "ServiceId"))""",

                    // ── LP values: median alongside the mean ────────────────────────────
                    // Added to the CREATE TABLE after those tables already existed, and
                    // CREATE TABLE IF NOT EXISTS does not alter an existing table — so every
                    // database that had already run the LP valuation was missing the column
                    // and the tool failed with "no such column: l.MedianIskPerLp".
                    """ALTER TABLE "LpCorpValues"         ADD COLUMN "MedianIskPerLp" REAL NOT NULL DEFAULT 0""",
                    """ALTER TABLE "LpCorpValueSnapshots" ADD COLUMN "MedianIskPerLp" REAL NOT NULL DEFAULT 0""",

                    // ── Indy Parks: catch-all facility ──────────────────────────────────
                    // Where jobs go when no category assignment covers the item. Before this
                    // existed such an item aborted the whole calculation.
                    """ALTER TABLE "IndyParks" ADD COLUMN "DefaultStructureId" INTEGER NULL""",

                    // ── Assets: where the root location IS ──────────────────────────────
                    // Filled by AssetLocations on every asset poll; null until the first poll
                    // after this upgrade, and for the few roots nothing can resolve. Nullable
                    // rather than defaulted so that null keeps meaning "unknown".
                    """ALTER TABLE "EsiAssets" ADD COLUMN "SolarSystemId" INTEGER NULL""",
                    """ALTER TABLE "EsiAssets" ADD COLUMN "RegionId" INTEGER NULL""",

                    // ── Assets: what was written on top since the poll ─────────────────
                    // Null for a row as the poll gave it. See AssetActivity.
                    """ALTER TABLE "EsiAssets" ADD COLUMN "Pending" TEXT NULL""",
                    """ALTER TABLE "EsiAssets" ADD COLUMN "PendingFrom" TEXT NULL""",

                    // ── Alarms: the hours an alarm is on ────────────────────────────────
                    """ALTER TABLE "Alarms" ADD COLUMN "ActiveFrom" TEXT NULL""",
                    """ALTER TABLE "Alarms" ADD COLUMN "ActiveThru" TEXT NULL""",

                    // ── Character status: the last undock ───────────────────────────────
                    // Stamped by the location poll on a docked→space transition; what the
                    // Ship Undocks alarm keys on. Null until a character next undocks.
                    """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedAt" TEXT NULL""",
                    """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedFromId" INTEGER NULL""",
                    """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedSystemId" INTEGER NULL""",
                    // The ship as it was at the undock, so a later change of ship cannot re-judge it.
                    """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedShipTypeId" INTEGER NULL""",
                    """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedShipItemId" INTEGER NULL""",
                    """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedShipName" TEXT NULL""",
                    // And the last change of system, for the wake-up alarm's arrival mode.
                    """ALTER TABLE "CharacterStatuses" ADD COLUMN "SystemChangedAt" TEXT NULL""",
                    """ALTER TABLE "CharacterStatuses" ADD COLUMN "PreviousSystemId" INTEGER NULL""",

                    // ── SDE columns ─────────────────────────────────────────────────────
                    // Deliberately NOT here any more. Twenty of them were mirrored into this
                    // list from SdeImportService with an instruction to keep the two in step,
                    // and the next four commits to touch the SDE schema did not — which is the
                    // whole of why 0.9.13 could not open an existing database. There is now one
                    // list, in SdeImportService.EnsureSdeSchema, called below.

                    // ── Intel channels ──────────────────────────────────────────────
                    // One-time removal of chat already stored twice — the same conversation logged
                    // by two of the user's characters, or imported from a second PC's log folder.
                    // The unique index on (SourceFile, LineNumber) only ever stopped one file being
                    // read twice; it cannot see that two files hold the same messages. Keeps the
                    // lowest Id of each group, so provenance points at whichever arrived first.
                    """DELETE FROM "ChatMessages" WHERE "Id" IN (SELECT "Id" FROM (SELECT "Id", ROW_NUMBER() OVER (PARTITION BY "ChannelName", "OccurredAt", "SenderName", "Message" ORDER BY "Id") AS rn FROM "ChatMessages") WHERE rn > 1)""",

                    """CREATE TABLE IF NOT EXISTS "IntelReports" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "ReportedAt" TEXT NOT NULL DEFAULT '', "ChannelName" TEXT NOT NULL DEFAULT '', "ReporterName" TEXT NOT NULL DEFAULT '', "SystemId" INTEGER NOT NULL DEFAULT 0, "SystemName" TEXT NOT NULL DEFAULT '', "PlayerCount" INTEGER NOT NULL DEFAULT 0, "Note" TEXT NULL, "Obsolete" INTEGER NOT NULL DEFAULT 0, "ObsoleteSetOn" TEXT NULL, "ChatMessageId" INTEGER NOT NULL DEFAULT 0)""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelReports_System_Time" ON "IntelReports" ("SystemId", "ReportedAt")""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelReports_Obsolete_Time" ON "IntelReports" ("Obsolete", "ReportedAt")""",

                    // Jump bridges entered by hand (the ones ESI shows are read from corporation
                    // structures, never stored). Mirrored for PostgreSQL in PostgresSchema.
                    """CREATE TABLE IF NOT EXISTS "ManualJumpBridges" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "FromSystemId" INTEGER NOT NULL DEFAULT 0, "ToSystemId" INTEGER NOT NULL DEFAULT 0, "Note" TEXT NOT NULL DEFAULT '', "CreatedAt" TEXT NOT NULL DEFAULT '')""",
                    """CREATE UNIQUE INDEX IF NOT EXISTS "IX_ManualJumpBridges_Pair" ON "ManualJumpBridges" ("FromSystemId", "ToSystemId")""",
                    """CREATE TABLE IF NOT EXISTS "EveScoutConnections" ("Id" TEXT NOT NULL PRIMARY KEY, "HubSystemId" INTEGER NOT NULL DEFAULT 0, "HubSystemName" TEXT NOT NULL DEFAULT '', "HubSignature" TEXT NOT NULL DEFAULT '', "OtherSystemId" INTEGER NOT NULL DEFAULT 0, "OtherSystemName" TEXT NOT NULL DEFAULT '', "OtherSignature" TEXT NOT NULL DEFAULT '', "OtherRegionId" INTEGER NULL, "OtherRegionName" TEXT NOT NULL DEFAULT '', "OtherClass" TEXT NOT NULL DEFAULT '', "WormholeType" TEXT NOT NULL DEFAULT '', "MaxShipSize" TEXT NOT NULL DEFAULT '', "ExpiresAt" TEXT NULL, "ReadAt" TEXT NOT NULL DEFAULT '')""",
                    """CREATE TABLE IF NOT EXISTS "EveScoutStorms" ("Id" TEXT NOT NULL PRIMARY KEY, "SystemId" INTEGER NOT NULL DEFAULT 0, "SystemName" TEXT NOT NULL DEFAULT '', "RegionId" INTEGER NULL, "RegionName" TEXT NOT NULL DEFAULT '', "StormType" TEXT NOT NULL DEFAULT '', "DisplayName" TEXT NOT NULL DEFAULT '', "HoursInSystem" INTEGER NOT NULL DEFAULT 0, "ReportedAt" TEXT NOT NULL DEFAULT '', "ReadAt" TEXT NOT NULL DEFAULT '')""",

                    """CREATE TABLE IF NOT EXISTS "IntelReportCharacters" ("IntelReportId" INTEGER NOT NULL, "CharacterId" INTEGER NOT NULL, "CharacterName" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("IntelReportId", "CharacterId"))""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelReportCharacters_CharacterId" ON "IntelReportCharacters" ("CharacterId")""",
                    """ALTER TABLE "IntelReportCharacters" ADD COLUMN "ShipTypeId" INTEGER NULL""",
                    """ALTER TABLE "IntelReportCharacters" ADD COLUMN "ShipName" TEXT NULL""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "ReporterCharacterId" INTEGER NULL""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "NoVisual" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "Message" TEXT NOT NULL DEFAULT ''""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "Flags" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "Gate" TEXT NULL""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "Ships" TEXT NULL""",
                    // Clears, pastes, follow-ups and direction. Mirrored for PostgreSQL in PostgresSchema.
                    """ALTER TABLE "IntelReports" ADD COLUMN "Kind" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "Source" INTEGER NOT NULL DEFAULT 0""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "ParentReportId" INTEGER NULL""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "FromSystemId" INTEGER NULL""",
                    """ALTER TABLE "IntelReports" ADD COLUMN "HeadingSystemId" INTEGER NULL""",
                    // ⚠️ The chat-message index is unique only above 0: a paste has no chat message
                    // and is stored with 0, as often as anyone pastes. The old index, unique over
                    // every row, would refuse the second paste ever made.
                    """DROP INDEX IF EXISTS "IX_IntelReports_ChatMessageId" """,
                    """CREATE UNIQUE INDEX IF NOT EXISTS "IX_IntelReports_ChatMessage" ON "IntelReports" ("ChatMessageId") WHERE "ChatMessageId" > 0""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelReports_Time" ON "IntelReports" ("ReportedAt")""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelReports_Reporter" ON "IntelReports" ("ChannelName", "ReporterName", "ReportedAt")""",
                    // Where each pilot was last seen, from reports, pastes and kills. Mirrored for
                    // PostgreSQL in PostgresSchema.
                    """CREATE TABLE IF NOT EXISTS "IntelLastSeen" ("CharacterId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NULL, "SeenAt" TEXT NOT NULL DEFAULT '', "SourceRank" INTEGER NOT NULL DEFAULT 0, "Source" INTEGER NOT NULL DEFAULT 0, "SystemId" INTEGER NOT NULL DEFAULT 0, "ReportId" INTEGER NULL, "KillMailId" INTEGER NULL, "ShipTypeId" INTEGER NULL, "ShipName" TEXT NULL, "NoVisual" INTEGER NOT NULL DEFAULT 0, "CorporationId" INTEGER NULL, "AllianceId" INTEGER NULL, "AffiliationAt" TEXT NULL, "AffiliationSource" INTEGER NOT NULL DEFAULT 0, "PrevSystemId" INTEGER NULL, "PrevSeenAt" TEXT NULL, "InSystemSince" TEXT NULL, "WrittenAt" TEXT NOT NULL DEFAULT '')""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_SeenAt" ON "IntelLastSeen" ("SeenAt")""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_System" ON "IntelLastSeen" ("SystemId", "SeenAt")""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_WrittenAt" ON "IntelLastSeen" ("WrittenAt")""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_Name" ON "IntelLastSeen" ("Name")""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_Corporation" ON "IntelLastSeen" ("CorporationId")""",
                    """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_Alliance" ON "IntelLastSeen" ("AllianceId")""",
                    // The intel watch list: pilots, corporations, alliances, hulls and groups always alerted
                    // for, or ignored. Mirrored for PostgreSQL in PostgresSchema.
                    """CREATE TABLE IF NOT EXISTS "IntelWatchEntries" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "Kind" TEXT NOT NULL DEFAULT '', "EntityId" INTEGER NOT NULL DEFAULT 0, "Name" TEXT NOT NULL DEFAULT '', "Mode" INTEGER NOT NULL DEFAULT 0, "Note" TEXT NULL, "AddedBy" TEXT NOT NULL DEFAULT '', "AddedAt" TEXT NOT NULL DEFAULT '')""",
                    """CREATE UNIQUE INDEX IF NOT EXISTS "IX_IntelWatchEntries_Kind_Entity" ON "IntelWatchEntries" ("Kind", "EntityId")""",
                    // The last route the Route Planner sent for each character: what the intel alarms watch
                    // ahead of it. Mirrored for PostgreSQL in PostgresSchema.
                    """CREATE TABLE IF NOT EXISTS "CharacterRoutes" ("CharacterId" INTEGER NOT NULL PRIMARY KEY, "DestinationSystemId" INTEGER NOT NULL DEFAULT 0, "SystemIds" TEXT NOT NULL DEFAULT '', "AtIndex" INTEGER NOT NULL DEFAULT 0, "SetAt" TEXT NOT NULL DEFAULT '', "ClearedAt" TEXT NULL)""",
                    // Intel whose chat message no longer exists. Two things delete a chat message
                    // without a replacement report being written: the dedupe above, and a log file
                    // being re-read after its length appeared to go backwards. In both cases the
                    // surviving copy has been re-parsed into a fresh report, so the orphan is a
                    // duplicate that shows as a repeated sighting in the UI.
                    //
                    // ⚠️ The guard on MIN(OccurredAt) is what makes this safe now that chat retention
                    // exists. An orphan OLDER than the oldest surviving chat message did not lose its
                    // message to dedupe — it lost it to a purge, and no replacement was written. This
                    // used to be unconditional, on the stated grounds that "nothing purges chat
                    // messages on age"; Data Retention makes that false, and without the guard the
                    // first startup after a chat purge would silently destroy every intel report
                    // derived from the messages it removed.
                    //
                    // ⚠️ And ChatMessageId > 0. A paste has no chat message at all (it is stored with
                    // 0), so without that guard every pasted Local and d-scan would read as an orphan
                    // and be deleted on the next start.
                    """DELETE FROM "IntelReportCharacters" WHERE "IntelReportId" IN (SELECT "Id" FROM "IntelReports" r WHERE r."ChatMessageId" > 0 AND NOT EXISTS (SELECT 1 FROM "ChatMessages" m WHERE m."Id" = r."ChatMessageId") AND r."ReportedAt" >= COALESCE((SELECT MIN("OccurredAt") FROM "ChatMessages"), ''))""",
                    """DELETE FROM "IntelReports" WHERE "ChatMessageId" > 0 AND NOT EXISTS (SELECT 1 FROM "ChatMessages" m WHERE m."Id" = "IntelReports"."ChatMessageId") AND "ReportedAt" >= COALESCE((SELECT MIN("OccurredAt") FROM "ChatMessages"), '')""",

                    """CREATE TABLE IF NOT EXISTS "NameLookupMisses" ("Name" TEXT NOT NULL PRIMARY KEY, "CheckedAt" TEXT NULL)""",
                    """CREATE TABLE IF NOT EXISTS "CharacterAffiliations" ("CharacterId" INTEGER NOT NULL PRIMARY KEY, "CorporationId" INTEGER NOT NULL DEFAULT 0, "AllianceId" INTEGER NOT NULL DEFAULT 0, "PulledAt" TEXT NULL)""",

                    """CREATE TABLE IF NOT EXISTS "SaleExclusions" ("Kind" TEXT NOT NULL, "SaleId" INTEGER NOT NULL, "MarkedAt" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("Kind", "SaleId"))""",

                    // ── Alarms ───────────────────────────────────────────────────
                    // NB: braces are doubled. ExecuteSqlRaw runs the statement through string.Format,
                    // so a literal '{}' default is read as a format placeholder and throws — and
                    // since this loop swallows exceptions, the table would simply never be created.
                    """CREATE TABLE IF NOT EXISTS "Alarms" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "Name" TEXT NOT NULL DEFAULT '', "Enabled" INTEGER NOT NULL DEFAULT 1, "ConditionType" TEXT NOT NULL DEFAULT '', "ConditionJson" TEXT NOT NULL DEFAULT '{{}}', "Repeat" INTEGER NOT NULL DEFAULT 1, "PollSeconds" INTEGER NOT NULL DEFAULT 60, "CooldownSeconds" INTEGER NOT NULL DEFAULT 0, "Primed" INTEGER NOT NULL DEFAULT 0, "CreatedBy" TEXT NOT NULL DEFAULT 'user', "CreatedAt" TEXT NOT NULL DEFAULT '', "LastCheckedAt" TEXT NULL, "LastFiredAt" TEXT NULL, "FireCount" INTEGER NOT NULL DEFAULT 0, "LastError" TEXT NULL, "ActiveFrom" TEXT NULL, "ActiveThru" TEXT NULL)""",
                    """CREATE INDEX IF NOT EXISTS "IX_Alarms_Enabled" ON "Alarms" ("Enabled")""",

                    """CREATE TABLE IF NOT EXISTS "AlarmActions" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "AlarmId" INTEGER NOT NULL DEFAULT 0, "Kind" INTEGER NOT NULL DEFAULT 0, "ConfigJson" TEXT NOT NULL DEFAULT '{{}}', "Ordinal" INTEGER NOT NULL DEFAULT 0)""",
                    """CREATE INDEX IF NOT EXISTS "IX_AlarmActions_AlarmId" ON "AlarmActions" ("AlarmId")""",

                    // The ledger that stops an alarm re-announcing what it has already announced.
                    """CREATE TABLE IF NOT EXISTS "AlarmSeenKeys" ("AlarmId" INTEGER NOT NULL, "MatchKey" TEXT NOT NULL, "FirstSeenAt" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("AlarmId", "MatchKey"))""",
                    // A staged alarm's acknowledgements: this character's episode is quiet until then.
                    """CREATE TABLE IF NOT EXISTS "AlarmSnoozes" ("AlarmId" INTEGER NOT NULL, "ScopeKey" TEXT NOT NULL, "Episode" TEXT NOT NULL DEFAULT '', "Until" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("AlarmId", "ScopeKey"))""",
                    """CREATE INDEX IF NOT EXISTS "IX_AlarmSeenKeys_Alarm_Seen" ON "AlarmSeenKeys" ("AlarmId", "FirstSeenAt")""",

                    """CREATE TABLE IF NOT EXISTS "AlarmEvents" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "AlarmId" INTEGER NOT NULL DEFAULT 0, "FiredAt" TEXT NOT NULL DEFAULT '', "Summary" TEXT NOT NULL DEFAULT '', "DetailJson" TEXT NULL, "MatchCount" INTEGER NOT NULL DEFAULT 0)""",
                    """CREATE INDEX IF NOT EXISTS "IX_AlarmEvents_Alarm_Fired" ON "AlarmEvents" ("AlarmId", "FiredAt")""",

                    """CREATE TABLE IF NOT EXISTS "AlarmAlerts" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "AlarmId" INTEGER NOT NULL DEFAULT 0, "AlarmEventId" INTEGER NOT NULL DEFAULT 0, "CreatedAt" TEXT NOT NULL DEFAULT '', "Title" TEXT NOT NULL DEFAULT '', "Body" TEXT NULL, "Dismissed" INTEGER NOT NULL DEFAULT 0, "DismissedAt" TEXT NULL)""",
                    """CREATE INDEX IF NOT EXISTS "IX_AlarmAlerts_Dismissed_Created" ON "AlarmAlerts" ("Dismissed", "CreatedAt")""",

                    // The web store channel: what the app has told a site about each order, and
                    // everything a site has sent back.
                    """CREATE TABLE IF NOT EXISTS "StoreWebPushes" ("StoreId" INTEGER NOT NULL, "OrderId" INTEGER NOT NULL, "Hash" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("StoreId", "OrderId"))""",
                    """CREATE TABLE IF NOT EXISTS "StoreWebEvents" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "StoreId" INTEGER NOT NULL DEFAULT 0, "Seq" INTEGER NOT NULL DEFAULT 0, "Kind" TEXT NOT NULL DEFAULT '', "WebOrderId" TEXT NOT NULL DEFAULT '', "BuyerId" INTEGER NOT NULL DEFAULT 0, "BuyerName" TEXT NOT NULL DEFAULT '', "Payload" TEXT NOT NULL DEFAULT '', "ReceivedAt" TEXT NOT NULL DEFAULT '', "Outcome" TEXT NOT NULL DEFAULT '', "Detail" TEXT NOT NULL DEFAULT '', "OrderRef" TEXT NOT NULL DEFAULT '')""",
                    """CREATE INDEX IF NOT EXISTS "IX_StoreWebEvents_Store_Seq" ON "StoreWebEvents" ("StoreId", "Seq")""",
                    // Pictures the site shows for a store: the banner, bytes and all.
                    """CREATE TABLE IF NOT EXISTS "StoreWebAssets" ("StoreId" INTEGER NOT NULL, "Kind" TEXT NOT NULL DEFAULT 'banner', "ContentType" TEXT NOT NULL DEFAULT '', "Sha256" TEXT NOT NULL DEFAULT '', "FileName" TEXT NOT NULL DEFAULT '', "Width" INTEGER NOT NULL DEFAULT 0, "Height" INTEGER NOT NULL DEFAULT 0, "Bytes" BLOB NOT NULL, "UpdatedAt" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("StoreId", "Kind"))""",

                    // Intel alarm keys used to be the report's row id, which changes whenever a chat
                    // log is re-read — so old sightings kept looking new. They are now content-based
                    // and contain a '|'. Re-prime any alarm still holding the old style so the
                    // switch banks what is currently visible instead of announcing all of it, then
                    // drop those keys. Both statements no-op once there are no old keys left, so
                    // this is safe to run on every start.
                    """UPDATE "Alarms" SET "Primed" = FALSE WHERE "ConditionType" = 'intel' AND EXISTS (SELECT 1 FROM "AlarmSeenKeys" k WHERE k."AlarmId" = "Alarms"."Id" AND k."MatchKey" LIKE 'intel:%' AND k."MatchKey" NOT LIKE '%|%')""",
                    """DELETE FROM "AlarmSeenKeys" WHERE "MatchKey" LIKE 'intel:%' AND "MatchKey" NOT LIKE '%|%'""",

                    // A corporation whose token could not read project contributors had the whole
                    // corp.projects poll written into its denied list by an earlier build, which
                    // stopped its projects updating. Contributors are denied under their own key
                    // now; the projects key comes back out. No-op once no list holds it.
                    """UPDATE "Corporations" SET "DeniedEndpoints" = trim(replace(',' || "DeniedEndpoints" || ',', ',corp.projects,', ','), ',') WHERE ',' || "DeniedEndpoints" || ',' LIKE '%,corp.projects,%'""",
                }) { try { db.Database.ExecuteSqlRaw(sql); } catch { } }
                // Repairs stations imported before ConstellationId/RegionId/Security were populated
                // from the solar system. The importer now fills them, but an existing install only
                // gets correct values on its next SDE import, which may be months away — and a zero
                // here reads as a legitimate id, so queries grouping on it silently return nothing
                // rather than failing. Restricted to rows that still need it, so it costs nothing
                // once done and is safe to run on every start.
                try
                {
                    db.Database.ExecuteSqlRaw("""
                        UPDATE "SdeStations"
                        SET "ConstellationId" = (SELECT s."ConstellationId" FROM "SdeSolarSystems" s
                                                 WHERE s."SolarSystemId" = "SdeStations"."SolarSystemId"),
                            "RegionId"        = (SELECT s."RegionId"        FROM "SdeSolarSystems" s
                                                 WHERE s."SolarSystemId" = "SdeStations"."SolarSystemId"),
                            "Security"        = (SELECT s."Security"        FROM "SdeSolarSystems" s
                                                 WHERE s."SolarSystemId" = "SdeStations"."SolarSystemId")
                        WHERE ("ConstellationId" = 0 OR "RegionId" = 0)
                          AND EXISTS (SELECT 1 FROM "SdeSolarSystems" s
                                      WHERE s."SolarSystemId" = "SdeStations"."SolarSystemId")
                        """);
                }
                catch { /* nothing to repair on a database that has never had an SDE import */ }

                // ── SDE schema ──────────────────────────────────────────────────────
                //
                // ⚠️ Here, and not only inside the import, which is where it used to live alone.
                // The SDE tables are queried from the moment the app opens — Wallet, Sales
                // Tracker, Order Tracker, the Worklist — and EF throws on the whole entity when
                // one column is absent, so a model that has moved ahead of the file breaks those
                // tools before the user can do anything about it. Leaving the patch inside the
                // import also made it unreachable: the import is what repairs the schema, and a
                // missing TABLE kills the import at stage 0.93, so the app could not fix itself.
                //
                // PostgreSQL never had this split — PostgresSchema.Apply covers SDE and non-SDE
                // together, above — and this is SQLite catching up to that shape.
                SdeImportService.EnsureSdeSchema(db);

                // And the Hobo tables, for the same reason. These reached startup only because the
                // desktop builds the SDE settings view model on the way up and that runs the pass
                // first — the headless worker builds no view models, and a reader added anywhere
                // else would have found the column missing until Settings was opened.
                HoboImportService.EnsureHoboSchema(db);

                // ── Agent telemetry ─────────────────────────────────────────────────
                //
                // Same reason as the SDE block above: these tables arrived after most databases
                // did, and EnsureCreated only ever builds a new one.
                //
                // ⚠️ Unconditional, not gated on the agent being configured. The retention sweep
                // and the usage views read these tables whether or not anyone has set up a
                // provider, and a missing table there breaks a screen that has nothing to do with
                // the agent.
                AgentTelemetrySchema.Ensure(db);

                // EF's own names for indexes this block creates under its own. The model uses
                // those names now (HasDatabaseName), so these exist only where EF built the file
                // before it did, each a copy of an index that stays. Mirrored in PostgresSchema.
                foreach (var sql in new[]
                {
                    """DROP INDEX IF EXISTS "IX_AgentInteractions_ConversationId_StartedAt" """,
                    """DROP INDEX IF EXISTS "IX_AgentToolCalls_InteractionId_Sequence" """,
                    """DROP INDEX IF EXISTS "IX_AlarmAlerts_Dismissed_CreatedAt" """,
                    """DROP INDEX IF EXISTS "IX_AlarmEvents_AlarmId_FiredAt" """,
                    """DROP INDEX IF EXISTS "IX_AlarmSeenKeys_AlarmId_FirstSeenAt" """,
                    """DROP INDEX IF EXISTS "IX_EsiCorpMemberSessions_CorporationId_CharacterId_LogonDate" """,
                    """DROP INDEX IF EXISTS "IX_IntelReports_Obsolete_ReportedAt" """,
                    """DROP INDEX IF EXISTS "IX_IntelReports_SystemId_ReportedAt" """,
                    """DROP INDEX IF EXISTS "IX_MarketRawOrders_ConfigId_TypeId_IsBuyOrder" """,
                    """DROP INDEX IF EXISTS "IX_SdeAgents_LocationId" """,
                    """DROP INDEX IF EXISTS "IX_SdeCelestials_SolarSystemId" """,
                    """DROP INDEX IF EXISTS "IX_ServiceRates_Kind_Provider_Model" """,
                    """DROP INDEX IF EXISTS "IX_StoreWebEvents_StoreId_Seq" """,
                    """DROP INDEX IF EXISTS "IX_StructureFittings_StructureId_Band_SlotIndex" """,
                })
                    db.Database.ExecuteSqlRaw(sql);
            }

            // ⚠️ Outside the engine branch, because the rate list is DATA rather than schema and
            // both engines need it. PostgresSchema.Apply creates the table and seeds nothing, so
            // leaving this inside the SQLite arm — where it started — would have left every
            // PostgreSQL install with an empty price list and every cost reading zero.
            //
            // Insert-if-absent, so a capsuleer's corrections are never overwritten, and the unique
            // index settles any race between two clients starting together.
            if (!skipSchema) AgentTelemetrySchema.SeedRates(db);

            // Where each asset is, for rows written before the columns existed. Both engines,
            // outside the engine branch for the same reason as the rates above; nothing to do
            // once the columns are filled, which after the first start they are.
            if (!skipSchema)
            {
                // Ship Undocks alarms saved on the check's first shape (unfit / fuel_below /
                // ammo_below) are rewritten to its choices, once, so they go on meaning what they
                // meant rather than quietly widening to "any undock".
                try
                {
                    foreach (var alarm in db.Alarms.Where(a => a.ConditionType == "ship_undock").ToList())
                        if (EveConsole.Alarms.Conditions.ShipUndockCondition.UpgradeConfig(alarm.ConditionJson) is { } upgraded)
                            alarm.ConditionJson = upgraded;
                    db.SaveChanges();
                }
                catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("Alarms", "upgrading ship_undock alarms", ex); }

                // Intel report alarms saved before they could watch characters (a comma list and
                // one ranged system) are rewritten to "around Systems", once, so they go on
                // watching their systems rather than turning into the new default.
                try
                {
                    foreach (var alarm in db.Alarms.Where(a => a.ConditionType == "intel").ToList())
                        if (EveConsole.Alarms.Conditions.IntelCondition.UpgradeConfig(alarm.ConditionJson) is { } upgraded)
                            alarm.ConditionJson = upgraded;
                    db.SaveChanges();
                }
                catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("Alarms", "upgrading intel alarms", ex); }

                try { AssetLocations.FillMissing(db); }
                catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("AssetLocations", "FillMissing", ex); }

                // Each owner's assets kept as polled, and what has happened since written on top
                // (see AssetActivity). In the background: the first start after this upgrade copies
                // every owner's rows, and nothing on screen should wait for that. Logs its own errors.
                var assetActivity = Services.GetRequiredService<AssetActivity>();
                _ = Task.Run(() => assetActivity.UpgradeAsync());

                // The layout templates that ship with the app, into the person's own folder of them.
                var startErrors = Services.GetRequiredService<AppErrorLogger>();
                _ = Task.Run(async () =>
                {
                    try { await EveConsole.Services.ClientLayouts.LayoutTemplates.CopyShippedAsync(); }
                    catch (Exception ex) { startErrors.Log("ClientLayouts", "copying the shipped layout templates", ex); }
                });

                // Intel sighting keys changed shape again — from "intel:<time>|<reporter>|<system>"
                // to "intel:<system>|<five-minute slice>|<pilots>", so that three people calling
                // the same pilot are one sighting and nobody is named for reporting. An alarm
                // still holding keys of the old shape is re-primed, so the first evaluation banks
                // what is in its two-hour window instead of announcing all of it, and the old
                // keys go. Both engines — the previous key migration lived in the SQLite list
                // alone and a server install never had it. No-ops once no old keys remain.
                try
                {
                    db.Database.ExecuteSqlRaw("""UPDATE "Alarms" SET "Primed" = FALSE WHERE "ConditionType" = 'intel' AND EXISTS (SELECT 1 FROM "AlarmSeenKeys" k WHERE k."AlarmId" = "Alarms"."Id" AND k."MatchKey" LIKE 'intel:____-__-__T%')""");
                    db.Database.ExecuteSqlRaw("""DELETE FROM "AlarmSeenKeys" WHERE "MatchKey" LIKE 'intel:____-__-__T%'""");
                }
                catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("Alarms", "intel key migration", ex); }

                // And again when intel alarms began matching on intel as it stands now, keyed by
                // episode (a pilot's stay, a count's band, a flag's episode, a kill): once per
                // database, so the first evaluation of each banks what is live instead of saying it.
                try
                {
                    EveConsole.Alarms.Conditions.IntelCondition.RePrimeForEpisodeKeys(db);
                }
                catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("Alarms", "intel episode key migration", ex); }
            }

            // Did the pass grow the SDE or Hobo tables? Then the new columns are empty until the
            // matching import runs, and MainWindow starts it in the background once the window
            // is up — the same silent import a first launch gets.
            SdeSchemaGrew  = SchemaFingerprint.ColumnsUnder(db, "Sde")  > sdeBefore;
            HoboSchemaGrew = SchemaFingerprint.ColumnsUnder(db, "Hobo") > hoboBefore;

            // ⚠️ Last, once the schema is this build's: a SQLite file records the version that
            // brought it up, which is what the next start compares against — to ask before an
            // upgrade, and to refuse an older build. PostgreSQL records it with the lease.
            if (!DbEngine.IsPostgres)
            {
                try { DatabaseVersion.StampSqlite(db); }
                catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("Startup", "recording the database version", ex); }
            }
        }
        }); // end Task.Run — schema migration complete

        p.Report((80, ShellText.SplashLoadingSettings));
        var timerSettings = Services.GetRequiredService<TimerSettingsService>();
        await timerSettings.LoadAsync();
        try
        {
            var endpoints = Services.GetRequiredService<EsiPollingService>();
            await timerSettings.ForgetMinuteRoundingAsync(endpoints.CharacterEndpointInfos.Concat(endpoints.CorpEndpointInfos));
        }
        catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("Timers", "minute rounding", ex); }
        var appPrefs = Services.GetRequiredService<AppPreferencesService>();
        await appPrefs.LoadAsync();

        // ⚠️ Immediately after the preferences load and before anything reads a log directory.
        // The log setup used to live in the shared preferences; it is now this machine's own, and
        // a client that has never had one adopts whatever was configured before the change so that
        // nobody's directories quietly stop being watched.
        Services.GetRequiredService<MonitoringSettings>().Migrate();

        var corpTop10Exclude = Services.GetRequiredService<CorpTop10ExcludeService>();
        await corpTop10Exclude.LoadAsync();

        // ── Everything below happens while the splash is still up ──────────────
        //
        // ⚠️ Ordering rewritten deliberately. The window used to be shown here, and the background
        // services and the Overview's first load ran AFTER it appeared — so the app was on screen,
        // looked ready, and ignored clicks for several seconds while it finished starting. Anything
        // that must happen before the user can sensibly use the window now happens first, and the
        // progress bar reports it, so the splash is honest about the wait instead of the main
        // window being dishonest about being ready.
        // Serialises the lease transitions below, and remembers which way the last one went.
        // Declared here rather than beside them because a local has to be assigned before the
        // call that reaches it, and StartBackgroundServices runs above where it is written.
        var leaderGate    = new SemaphoreSlim(1, 1);
        var leaderRunning = false;

        // ── Headless: no window, and none of the machinery for one ─────────────
        //
        // ⚠️ Diverges HERE and not earlier. Everything above — config, the schema, the lease, the
        // version check — is identical for a worker and a desktop client, and a second copy of it
        // would be a second thing to keep in step. What a worker must not do is build the view
        // model tree: it is every tool's state, several timers, and a chunk of memory, all for a
        // window nobody is going to open.
        if (AppRuntime.IsHeadless)
        {
            AppStartup.Settled();   // no window to wait for
            StartBackgroundServices();
            _ = Services.GetRequiredService<EveConsole.Services.Jabber.JabberService>().StartAsync();
            _ = Services.GetRequiredService<EveConsole.Services.Irc.IrcService>().StartAsync();

            var db     = DbEngine.IsPostgres ? "PostgreSQL" : "SQLite";
            var holder = Services.GetRequiredService<WorkerLease>().IsHolder;

            // Said once, then silence unless something breaks. These four lines are what somebody
            // reads in journalctl to answer "is it up, and is it the one doing the work?" — the
            // first question anybody asks of a service, and one a completely quiet start leaves
            // unanswered.
            var leaseState = holder
                ? "this process holds the lease"
                : "held by another client — queued at the server, and granted the moment it is free";

            Console.WriteLine($"EVE Console {AppVersion.Display} — headless worker");
            Console.WriteLine($"  database   {db}{(DbEngine.IsPostgres ? "" : $"  {AppConfig.GetDbPath()}")}");
            Console.WriteLine($"  background {leaseState}");
            Console.WriteLine($"  logs       {LogSummary()}");

            // ⚠️ And to a file, for the one case where the console goes nowhere. A service has no
            // console at all, so everything above vanishes; without this it is alive, connected and
            // completely silent, which is indistinguishable from working.
            ServiceLog.Write($"started — {AppVersion.Display}, {db}, {leaseState}, logs: {LogSummary()}");

            // ⚠️ Named, loudly, because headless on SQLite is almost always a mistake and a silent
            // one. Multiple clients are what this mode exists for and SQLite cannot have them: this
            // process takes the file exclusively, so the desktop client will refuse to start for as
            // long as it runs — while it quietly does all the background work, retention sweeps
            // included, against whatever file that path points at. Said here because "database
            // SQLite" on its own does not read as a warning to somebody who expected PostgreSQL.
            if (!DbEngine.IsPostgres)
            {
                Console.WriteLine();
                Console.WriteLine("  ⚠ SQLite holds the database exclusively. The desktop client cannot start");
                Console.WriteLine("    while this worker runs, and this worker is doing all background work");
                Console.WriteLine("    against the file above. Headless is meant for PostgreSQL.");
            }

            return;
        }

        p.Report((84, ShellText.SplashPreparingTools));
        StartupTrace.Step("emote and avatar services");
        EveConsole.Views.EmoteView.Service = Services.GetRequiredService<EveConsole.Services.Jabber.EmoteService>();
        AvatarService.Shared = Services.GetRequiredService<AvatarService>();
        StartupTrace.Step("main view model: resolving the services it takes");
        // Tracing only: each service it takes, made one at a time and timed, so the trace names the
        // ones that are slow to make. They are singletons, so this makes nothing that wouldn't be.
        foreach (var needed in typeof(MainWindowViewModel).GetConstructors().MaxBy(c => c.GetParameters().Length)!.GetParameters())
            StartupTrace.TimeServices(Services, needed.ParameterType);
        var mainVm = Services.GetRequiredService<MainWindowViewModel>();
        StartupTrace.Step("client panel host");
        Services.GetRequiredService<Views.ClientPanelHost>().UseMainScreen(mainVm);
        StartupTrace.Step("tools prepared");

        p.Report((88, ShellText.SplashStartingServices));
        StartBackgroundServices();
        _ = Services.GetRequiredService<EveConsole.Services.Jabber.JabberService>().StartAsync();
        _ = Services.GetRequiredService<IntelService>().RefreshRoomChannelsAsync();   // ⚠️ Here: it reads a column the upgrade adds.
        _ = Services.GetRequiredService<EveConsole.Services.Mumble.MumbleService>().StartAsync();
        _ = Services.GetRequiredService<EveConsole.Services.Irc.IrcService>().StartAsync();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _mumbleOverlay = new Views.MumbleOverlayController(mainVm.MumbleVm));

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
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktopFinal)
        {
            mainWindow             = new MainWindow();
            mainWindow.DataContext = mainVm;
            desktopFinal.MainWindow   = mainWindow;
            desktopFinal.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;

            p.Report((100, ShellText.SplashReady));
            StartupTrace.Timed("main window shown", mainWindow.Show);

            // The notification-area icon, in this process: it brings the main window back once
            // that's closed with the app kept running (AppConfig.GetKeepRunningInTray).
            TrayIconController.RetireLogonTray();
            var tray  = Services.GetRequiredService<TrayIconController>();
            var shown = mainWindow;
            tray.ShowWindow = () => shown.ShowFromTray();
            tray.ShowBackgroundProcesses = () => mainVm.ShowTool("background");
            tray.Quit = () => desktopFinal.Shutdown();
            tray.Show();
            Views.MainWindow.TrayShowing = () => tray.IsVisible;

            await Task.Delay(250); // brief pause so the 100 % state is visible
            startupDone = true;
            splash?.Close();
            StartupTrace.Mark("splash closed");

            // Started; what could wait for that goes now. The sound library takes seconds to start,
            // off the UI thread, and started any earlier it slowed the start itself: loading its
            // native libraries held up the UI thread loading its own.
            AppStartup.Settled();
            VlcRuntime.WarmUp();
        }

        // ── Background services ────────────────────────────────────────────────
        //
        // Split by who ought to be running them. Anything that writes to the database without a
        // user asking belongs to the ONE client holding the worker lease. Anything that serves
        // this window, or reads this machine, belongs to every client.
        //
        // Each is a loop-starter that returns immediately. Guarded individually: a service that
        // cannot start is a degraded feature, not a reason to leave the user staring at a splash
        // screen that will never go away.
        void StartBackgroundServices()
        {
            StartPerClientServices();

            // ⚠️ Subscribed before Start, never after. On SQLite the lease is settled inside
            // Start — it raises Gained before returning — so a handler added afterwards would
            // miss the only edge it is ever going to get, and this client would run nothing.
            var lease = Services.GetRequiredService<WorkerLease>();
            lease.Gained += () => _ = LeaderTransitionAsync(true);
            lease.Lost   += () => _ = LeaderTransitionAsync(false);

            Start("worker lease", () => lease.Start());
        }

        // ── Every client runs these ────────────────────────────────────────────
        void StartPerClientServices()
        {
            // Started early and independently: everything else consults its verdict, and each
            // client needs its own answer for its own header.
            Start("server status",      () => Services.GetRequiredService<EveServerStatusService>().Start());

            // ⚠️ Every client listens, the worker's own included. Three of the four alarm actions
            // have to happen at a person's machine — a sound, a dialog, the agent speaking — so the
            // worker resolves the wording and pushes; each client then performs the ones it is
            // willing to. Subscribed before Start so nothing can arrive unheard.
            Start("client signals", () =>
            {
                var signals  = Services.GetRequiredService<ClientSignals>();
                var alarms   = Services.GetRequiredService<AlarmActionRunner>();
                var activity = Services.GetRequiredService<WorkerActivityService>();

                // ⚠️ Activity first, and it says whether the payload was its own. Every kind arrives
                // on one channel, and each handler ignores what is not addressed to it — so the
                // alarm path is only reached by something that really is an alarm. An SDE import
                // on any client means new names for every client, each in its own language.
                signals.Received += payload =>
                {
                    if (activity.TryApplySignal(payload)) return;
                    if (OwnerList.TryApplySignal(payload)) return;
                    if (SdeNames.TryApplySignal(payload)) return;
                    if (Services.GetRequiredService<EveConsole.Services.Jabber.JabberService>().TryApplySignal(payload)) return;
                    if (Services.GetRequiredService<EveConsole.Services.Irc.IrcService>().TryApplySignal(payload)) return;
                    if (Services.GetRequiredService<IntelService>().TryApplySignal(payload)) return;
                    // A PC that is not the worker asking it to evaluate now. Before the alarm path,
                    // which would otherwise read it as an alarm firing.
                    if (Services.GetRequiredService<AlarmService>().TryApplySignal(payload)) return;
                    _ = alarms.HandleSignalAsync(payload);
                };
                signals.Start();
            });

            // ⚠️ Host-bound rather than leader-only. These read EVE's log directories on THIS
            // machine, which a worker on another host cannot see — a headless worker in a
            // container would import nothing, and nobody would be told why. MonitoringSettings
            // does accept a UNC path, so aiming a worker at a share is possible, but local is the
            // default and the common case.
            Start("game logs",          () => gameLogs?.Start());
            Start("chat logs",          () => chatLogs?.Start());

            // ⚠️ Force Now on the Timers tab only reset the polling loop's schedule, which does
            // nothing for any of these — each runs on its own timer and never consults it. So each
            // says here how to run itself now, against the same key its row uses.
            //
            // Registered in every client rather than only the worker: this is a button a person
            // presses, and what the lease governs is work nobody asked for.
            Start("force-now hooks", () =>
            {
                var force = Services.GetRequiredService<TimerForceService>();

                if (marketPricing is not null)
                    force.Register("market.refresh",  ct => marketPricing.RefreshAllAsync(ct));
                if (marketHistory is not null)
                    force.Register("market.history",  ct => marketHistory.SweepAsync(ct));
                if (contracts is not null)
                {
                    force.Register("contract.public",  ct => contracts.SweepPublicContractsAsync(ct));
                    force.Register("contract.items",   ct => contracts.SweepContractItemsAsync(ct));
                    force.Register("contract.pricing", ct => contracts.RecomputePricingAsync(ct));
                }
                if (lpStore is not null)
                    force.Register("lpstore.offers",   ct => lpStore.SweepAsync(ct));
            });

            // Helps SQLite's own automatic checkpoint keep the write-ahead log small, and reports
            // when it stops draining. Never blocks: see WalCheckpointService for why that matters.
            // Belongs to whichever process holds the file, which is this one or none.
            Start("WAL checkpoint",     () => Services.GetRequiredService<WalCheckpointService>().Start());

            // Diagnostic only, and the error log is the sole place it reports — so when the switch
            // is off it is not started at all, which also drops its half-second heartbeat.
            if (PerfDiagnostics.UiStalls)
                Start("UI stall monitor", () => Services.GetRequiredService<UiStallMonitor>().Start());

            // Reads this machine's windows, so every client has its own. Does nothing until the
            // user turns placement on for this desktop, and nothing at all where it can't work.
            if (EveConsole.Services.ClientLayouts.ClientLayoutService.IsSupported)
                Start("client layouts", () =>
                {
                    Services.GetRequiredService<Views.ClientPanelHost>();
                    Services.GetRequiredService<EveConsole.Services.ClientLayouts.ClientLayoutService>().Start();
                });
        }

        // ── Only the client holding the lease runs these ───────────────────────
        void StartLeaderServices()
        {
            Start("Jabber",             () => _ = Services.GetRequiredService<EveConsole.Services.Jabber.JabberService>().BecomeWorkerAsync());
            Start("IRC",                () => _ = Services.GetRequiredService<EveConsole.Services.Irc.IrcService>().BecomeWorkerAsync());
            Start("ESI polling",        () => polling?.Start());
            Start("market pricing",     () => marketPricing?.Start());
            Start("market history",     () => marketHistory?.Start());
            Start("contracts",          () => contracts?.Start());
            Start("LP store",           () => lpStore?.Start());
            Start("database backup",    () => Services.GetRequiredService<DatabaseBackupService>().Start());
            Start("zKillboard polling", () => zkbPolling?.Start());
            Start("zKillboard firehose",() => zkbFirehose?.Start());
            Start("zKillboard backfill",() => zkbBackfill?.Start());
            Start("zKillboard posting", () => zkbPost?.Start());
            Start("name backfill",      () => Services.GetRequiredService<EntityNameBackfillService>().Start());

            // Map statistics for the Universe tool. Both loops write rows keyed by CCP's hour
            // bucket, so the archive catch-up and the live poller cannot collide even when they
            // run over the same hour at the same time.
            Start("map stats backfill", () => Services.GetRequiredService<MapStatsBackfillService>().Start());
            Start("map stats polling",  () => Services.GetRequiredService<MapStatsPollingService>().Start());
            Start("EVE-Scout",          () => Services.GetRequiredService<EveScoutService>().Start());

            // Linked characters from the connectors the user set up, if any. Reads the connector list every
            // half hour and does nothing more until one is connected.
            Start("connector",          () => Services.GetRequiredService<EveConsole.Services.Connector.ConnectorService>().Start());

            // Links pending orders to stock, jobs and the contracts that deliver them.
            Start("order fulfilment",   () => Services.GetRequiredService<OrderFulfilmentService>().Start());

            // Answers mail sent to a store's character. Does nothing at all until a store exists
            // and has been switched on, and never replies to mail older than that moment.
            Start("store mail",         () => Services.GetRequiredService<StoreMailService>().Start());

            // Pushes each store's posting and order book to its web site and pulls what buyers
            // did there. Does nothing until a store has the web channel switched on.
            Start("web stores",         () => Services.GetRequiredService<EveConsole.Services.WebStore.WebStoreSyncService>().Start());

            // Cheap when idle: the loop only touches the database for alarms whose interval is up.
            //
            // ⚠️ Leader-only even though alarms are user-facing. Both readers show alerts from
            // their own rows without joining to an alarm, so a client that is not the worker still
            // displays everything the worker raises — while each condition is evaluated once, in
            // one place, instead of once per open window.
            Start("alarms",             () => Services.GetRequiredService<AlarmService>().Start());

            // Intel parsing belongs to the worker, and a PC that has just become it has whatever the
            // others stored while nobody was: one pass now catches up, from the shared watermark.
            Start("intel catch-up",     () => _ = Task.Run(async () =>
            {
                try { await Services.GetRequiredService<IntelService>().ProcessNewAsync(waitForTurn: true); }
                catch (Exception ex) { errorLogger.Log(nameof(IntelService), "catching up as the new worker", ex); }
            }));

            // Where each pilot was last seen starts from what the database already holds: once, in the
            // shared database, on whichever PC is the worker first. In the background; it reads history.
            Start("intel last seen",    () => _ = Task.Run(async () =>
            {
                try { await Services.GetRequiredService<EveConsole.Services.Intel.IntelLastSeenFeed>().SeedOnceAsync(); }
                catch (Exception ex) { errorLogger.Log(nameof(EveConsole.Services.Intel.IntelLastSeenFeed), "seeding last seen", ex); }
            }));

            // Anything scheduled that came due while no client was the worker fires on this first
            // pass, which is why it starts here rather than waiting for the tool to be opened.
            Start("scheduler",          () => Services.GetRequiredService<SchedulerService>().Start());

            // Each rule tracks its own last run in preferences, so one that came due while nothing
            // held the lease goes almost immediately, and one whose day is not up waits.
            Start("retention sweep",    () => Services.GetRequiredService<DataRetentionService>().Start());

            // Keeps a shared database cleaning up after itself, and gives back the space when something stopped it.
            // Does nothing on SQLite.
            Start("database health",    () => Services.GetRequiredService<DatabaseHealthService>().Start());

            // ⚠️ Last, so the first snapshot describes loops that have already started rather than
            // a set of them that all look stopped. It relays what the loops above say about
            // themselves to the monitoring windows on every other client.
            Start("activity board",     () => Services.GetRequiredService<WorkerActivityService>().Start());
        }

        async Task StopLeaderServicesAsync()
        {
            // Each guarded on its own rather than through the aggregate WhenAll would throw: a
            // service that will not stop must not keep the others running, because whatever
            // happens here this client has already stopped being the worker.
            //
            // ⚠️ Takes the service, not its StopAsync. A method group cannot be null-conditioned,
            // and the optional ones genuinely are null when their feature is switched off.
            async Task Halt<T>(string name, T? svc, Func<T, Task> stop) where T : class
            {
                if (svc is null) return;
                try { await stop(svc); }
                catch (Exception ex) { errorLogger.Log("WorkerLease", $"stopping {name}", ex); }
            }

            Task Sync(string name, Action stop)
            {
                try { stop(); }
                catch (Exception ex) { errorLogger.Log("WorkerLease", $"stopping {name}", ex); }
                return Task.CompletedTask;
            }

            await Task.WhenAll(
                Halt("Jabber",              Services.GetRequiredService<EveConsole.Services.Jabber.JabberService>(), s => s.StandDownAsync()),
                Halt("IRC",                 Services.GetRequiredService<EveConsole.Services.Irc.IrcService>(),       s => s.StandDownAsync()),
                Halt("ESI polling",         polling,       s => s.StopAsync()),
                Halt("market pricing",      marketPricing, s => s.StopAsync()),
                Halt("market history",      marketHistory, s => s.StopAsync()),
                Halt("contracts",           contracts,     s => s.StopAsync()),
                Halt("LP store",            lpStore,       s => s.StopAsync()),
                Halt("zKillboard polling",  zkbPolling,    s => s.StopAsync()),
                Halt("zKillboard firehose", zkbFirehose,   s => s.StopAsync()),
                Halt("zKillboard backfill", zkbBackfill,   s => s.StopAsync()),
                Halt("zKillboard posting",  zkbPost,       s => s.StopAsync()),

                Halt("database backup",     Services.GetRequiredService<DatabaseBackupService>(),     s => s.StopAsync()),
                Halt("name backfill",       Services.GetRequiredService<EntityNameBackfillService>(), s => s.StopAsync()),
                Halt("map stats polling",   Services.GetRequiredService<MapStatsPollingService>(),    s => s.StopAsync()),
                Halt("EVE-Scout",           Services.GetRequiredService<EveScoutService>(),           s => s.StopAsync()),
                Halt("connector",           Services.GetRequiredService<EveConsole.Services.Connector.ConnectorService>(), s => s.StopAsync()),
                Halt("order fulfilment",    Services.GetRequiredService<OrderFulfilmentService>(),    s => s.StopAsync()),
                Halt("store mail",          Services.GetRequiredService<StoreMailService>(),          s => s.StopAsync()),
                Halt("web stores",          Services.GetRequiredService<EveConsole.Services.WebStore.WebStoreSyncService>(), s => s.StopAsync()),
                Halt("alarms",              Services.GetRequiredService<AlarmService>(),              s => s.StopAsync()),
                Halt("retention sweep",     Services.GetRequiredService<DataRetentionService>(),      s => s.StopAsync()),
                Halt("database health",     Services.GetRequiredService<DatabaseHealthService>(),     s => s.StopAsync()),

                Halt("activity board",      Services.GetRequiredService<WorkerActivityService>(),      s => s.StopAsync()),

                Sync("map stats backfill",  () => Services.GetRequiredService<MapStatsBackfillService>().Stop()),
                Sync("scheduler",           () => Services.GetRequiredService<SchedulerService>().Stop()));
        }

        // ⚠️ Serialised, and idempotent. Gained and Lost arrive from the lease's own loop, and a
        // lost-then-regained pair a tick apart would otherwise have one transition's stops racing
        // the next one's starts — leaving services stopped that ought to be running, with nothing
        // on screen to say so. The state check makes a repeated edge free rather than something
        // that starts a second copy of everything.
        async Task LeaderTransitionAsync(bool hold)
        {
            await leaderGate.WaitAsync();
            try
            {
                if (hold == leaderRunning) return;
                leaderRunning = hold;

                // ⚠️ Before anything else on the way IN. Until this moment the in-flight list was
                // the previous worker's, relayed here whole; those calls belong to a process that
                // has just stopped being the worker, nothing in this one can ever complete them,
                // and from here on this client is the one BROADCASTING that list. Left alone they
                // become ghosts every client sees, ageing forever. See ApiActivityLog.
                if (hold) Services.GetRequiredService<ApiActivityLog>().ResetInFlightToOwn();

                // The only two events a worker has worth reporting, and the pair somebody watching
                // a service actually wants: did it get the work, and did it lose it.
                var leaseNews = hold
                    ? "took the lease — starting background work"
                    : "lost the lease — stopping background work";

                ServiceLog.Write(leaseNews);

                // ⚠️ And to the console, which for a systemd unit is the journal. The file above is
                // for coming back to later; this is what somebody running `journalctl -f` while
                // they close a client is watching for, and its absence is exactly what "I cannot
                // get it to take over" looks like from outside.
                if (AppRuntime.IsHeadless) Console.WriteLine($"EVE Console: {leaseNews}");

                if (hold) StartLeaderServices();
                else      await StopLeaderServicesAsync();
            }
            catch (Exception ex)
            {
                errorLogger.Log("WorkerLease", hold ? "starting background work" : "stopping background work", ex);
            }
            finally { leaderGate.Release(); }
        }

        void Start(string name, Action start)
        {
            try { StartupTrace.Timed("start " + name, start); }
            catch (Exception ex) { errorLogger.Log("Startup", $"starting {name}", ex); }
        }

        /// <summary>
        /// What this machine will actually read, for the headless banner.
        ///
        /// <para>⚠️ Resolved, not the raw setting. A worker started against the wrong mount has an
        /// empty list, and saying so on the one line somebody reads beats it importing nothing in
        /// silence — which looks identical to a quiet evening.</para>
        /// </summary>
        string LogSummary()
        {
            try
            {
                var monitoring = Services.GetRequiredService<MonitoringSettings>();
                var game = monitoring.GameLogEnabled ? monitoring.ResolveDirectories().Count     : 0;
                var chat = monitoring.ChatEnabled    ? monitoring.ResolveChatDirectories().Count : 0;

                return game == 0 && chat == 0
                    ? "none — this worker imports no logs"
                    : $"{game} game, {chat} chat";
            }
            catch (Exception ex) { return $"could not be read: {AppErrorLogger.Line("", ex)}"; }
        }
    }

    /// <summary>m:ss since a start time. Hand-formatted because ":" is a reserved character in
    /// TimeSpan custom format strings and an unescaped one throws at runtime, not at compile
    /// time — a trap worth not leaving in a path that only executes during a shrink.</summary>
    private static string Elapsed(DateTime startedUtc)
    {
        var span = DateTime.UtcNow - startedUtc;
        return $"{(int)span.TotalMinutes}:{span.Seconds:00}";
    }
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

    private static void ConfigureServices(IServiceCollection services)
    {
        // Database — SQLite by default; a server when the user has pointed the app at one.
        if (DbEngine.IsPostgres)
        {
            var conn = AppConfig.GetPostgresConnection()
                ?? throw new InvalidOperationException(
                    "The database is set to PostgreSQL but no connection string is configured. "
                    + "Fix or remove \"postgresConnection\" in config.json.");

            // ⚠️ Neither interceptor comes along, and that is the point of the separate branch
            // rather than a shared one. Both exist for SQLite alone: one overrides the foreign-key
            // pragma EF re-issues on every connection open, the other reports SQLITE_BUSY write
            // contention. Postgres has neither problem, and PRAGMA is not SQL it will parse.
            services.AddDbContextFactory<AppDbContext>((_, options) =>
                options.UseNpgsql(AppDb.PostgresConnectionString(conn), AppDb.KeepCollectionParameter)
                       .AddInterceptors(new PostgresParameterInterceptor()));
        }
        else
        {
            var dbPath = AppConfig.GetDbPath();
            Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
            // ⚠️ The provider is resolved here only for the error logger the contention
            // interceptor reports through. It is a singleton whose own dependency is
            // IServiceScopeFactory, so nothing is constructed early and there is no cycle back
            // into this factory.
            services.AddDbContextFactory<AppDbContext>((sp, options) =>
                options.UseSqlite($"Data Source={dbPath}", AppDb.KeepCollectionParameter)
                       .AddInterceptors(
                           new DisableForeignKeysInterceptor(),
                           new WriteContentionInterceptor(sp.GetRequiredService<AppErrorLogger>())));
        }

        // Named HTTP client for the ESI API (used by singleton EsiClient)
        services.AddHttpClient("esi", client =>
        {
            client.BaseAddress = new Uri("https://esi.evetech.net/latest/");
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");

            // Pins the ESI schema version. Without it the API answers as of its own default
            // date and newer fields are simply absent from the payload — achievement_score
            // on /characters/{id}/ is the case that surfaced this. Raise it deliberately
            // when adopting a newer field, having checked nothing else in that release
            // changes shape underneath us.
            client.DefaultRequestHeaders.Add("X-Compatibility-Date", "2026-08-01");
        })
        // Every response into the shared record of ESI's limits, and background calls held back
        // by its governor as they run low — see EsiBudget.
        .AddHttpMessageHandler(() => new EsiBudgetHandler());

        // Separate client for the public /status/ check. Kept apart from "esi" on purpose:
        // it is the one call that must still run while everything else is paused for
        // downtime, and it needs a short timeout so a hung request cannot stall detection.
        services.AddHttpClient("esi-public", client =>
        {
            client.BaseAddress = new Uri("https://esi.evetech.net/latest/");
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
            client.Timeout = TimeSpan.FromSeconds(15);
        })
        // Recorded, never governed: this is how downtime is noticed, whatever the budget says.
        .AddHttpMessageHandler(() => new EsiBudgetHandler(governed: false));

        // Named HTTP client for Fuzzwork market aggregates
        services.AddHttpClient("fuzzwork", client =>
        {
            client.BaseAddress = new Uri("https://market.fuzzwork.co.uk/aggregates/");
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
        });

        // Named HTTP client for the Slack Web API (posts as the user via their xoxp- token)
        services.AddHttpClient("slack", client =>
        {
            client.BaseAddress = new Uri("https://slack.com/api/");
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
        });

        // Named HTTP client for the online services on eveconsole.com. A timeout of its own: an
        // image upload is a few megabytes at most, and a scheduled post should not hang on one.
        services.AddHttpClient(OnlineServices.ClientName, client =>
        {
            client.BaseAddress = new Uri("https://api.eveconsole.com/");
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
        });

        // Named HTTP client for the connector the user runs. No BaseAddress: the address is a setting,
        // and every call is made absolute from it. A timeout of its own, so a connector that has hung
        // fails the refresh rather than holding it.
        //
        // ⚠️ Redirects are not followed. A 307 would post a sign-in's poll secret again to wherever it pointed,
        // and any redirect could take the key to a host it was never issued by, or to plain http on a network
        // after the address was checked. A connector that has moved is typed in again.
        services.AddHttpClient(EveConsole.Services.Connector.ConnectorService.ClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
        }).ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false });

        // Named HTTP client for Discord channel webhooks. No BaseAddress: every webhook is its own
        // absolute URL, and no Authorization header — the link is the whole credential. A timeout
        // of its own, since a chart upload is a request somebody is sitting in front of.
        services.AddHttpClient("discord", client =>
        {
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (https://github.com/kernoeve/EveConsole)");
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        // Named HTTP client for zKillboard (zkillboard.com + r2z2.zkillboard.com). No
        // BaseAddress — the API and history/firehose endpoints live on different hosts,
        // so callers use absolute URLs. Automatic gzip decompression since daily dumps
        // and killmail bodies benefit from it; zKillboard's own etiquette asks for a
        // User-Agent identifying the app/maintainer.
        services.AddHttpClient("zkillboard", client =>
        {
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (https://github.com/kernoeve/EveConsole)");
            client.Timeout = TimeSpan.FromSeconds(30);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        });

        // ⚠️ The entity viewer's pages, on a client of their own for the timeout. A page
        // zKillboard has not served lately is built on request: measured on a large alliance,
        // page 1 answered in 0.14s and page 10 in 36.7s — past the 30s above, which cut it off
        // and read as the list simply ending.
        services.AddHttpClient("zkillboard-pages", client =>
        {
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (https://github.com/kernoeve/EveConsole)");
            client.Timeout = TimeSpan.FromMinutes(2);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        });

        // Services — EsiClient is singleton so it can hold per-character token state
        services.AddSingleton<EsiClient>();
        services.AddSingleton<EsiAuthService>();
        services.AddSingleton<SdeImportService>();
        services.AddSingleton<HoboImportService>();
        services.AddSingleton<ApiActivityLog>();
        services.AddSingleton<AppErrorLogger>();

        // A store's web site: the catalogue it is pushed and the loop that pushes it.
        services.AddSingleton<EveConsole.Services.WebStore.StoreCatalogueBuilder>();
        services.AddSingleton<EveConsole.Services.WebStore.WebStoreSyncService>();
        services.AddSingleton<EveConsole.Services.WebStore.CloudflareDeployService>();

        services.AddSingleton<UiStallMonitor>();
        services.AddSingleton<StructureSyncService>();
        services.AddSingleton<IndyStructureLinkService>();
        services.AddSingleton<IndyBulkAddService>();
        services.AddSingleton<EveRefStructureService>();
        services.AddSingleton<FittingOptionService>();
        services.AddSingleton<TimerSettingsService>();
        services.AddSingleton<AppPreferencesService>();
        services.AddSingleton<SlackAuthService>();
        services.AddSingleton<SlackService>();
        services.AddSingleton<OnlineSignInService>();
        services.AddSingleton<OnlineServices>();
        services.AddSingleton<DiscordService>();
        services.AddSingleton<IndustryOpportunitiesService>();
        // Indy Parks Compare and the System Index tool, on screen and in scheduled posts.
        services.AddSingleton<CostIndexHistoryService>();
        services.AddSingleton<ParkComparisonService>();
        services.AddSingleton<ScheduledBlockRenderer>();
        services.AddSingleton<SchedulerService>();
        services.AddSingleton<DatabaseBackupService>();

        // Decides whether this process does background work at all. Registered beside the
        // services it gates, though nothing resolves it until startup wires the lease events.
        services.AddSingleton<WorkerLease>();
        services.AddSingleton<EveConsole.Services.ClientLayouts.ClientLayoutStore>();
        services.AddSingleton<EveConsole.Services.ClientLayouts.ClientLayoutService>();
        services.AddSingleton<Views.ClientPanelHost>();
        // Planetary Industry: tax defaults and per-planet rates, and the one door the PI tool,
        // its alerts and its worklist tasks read colonies through.
        services.AddSingleton<EveConsole.Services.Pi.PiTaxService>();
        services.AddSingleton<EveConsole.Services.Pi.PiSettings>();
        services.AddSingleton<EveConsole.Services.Pi.PiService>();
        services.AddSingleton<EsiPollingService>();
        services.AddSingleton<NetWorthService>();
        services.AddSingleton<TypePriceHistoryService>();
        services.AddSingleton<MarketPricingService>();
        services.AddSingleton<MarketHistoryService>();
        services.AddSingleton<ContractsService>();
        services.AddSingleton<LpStoreService>();
        services.AddSingleton<LpValueService>();
        services.AddSingleton<BuildCostService>();
        services.AddSingleton<ReprocessingValueService>();
        services.AddSingleton<ProductionCalculatorService>();
        // ⚠️ Telemetry is set here rather than after startup because AgentService.Initialize is
        // what builds the tool list, and the decorator can only wrap tools that do not exist yet.
        // A telemetry service attached later would measure token usage and no tool calls at all.
        services.AddSingleton<AgentTelemetryService>();

        // ⚠️ Built once from the entity model, not per question: reflecting over 200 entity types
        // is not free, and the model cannot change while the app is running.
        services.AddSingleton<AgentSchema>(sp => AgentSchema.Build(sp));

        services.AddSingleton<AgentService>(sp =>
        {
            // ⚠️ The schema is optional and its failure must not be fatal. It is built by
            // reflecting over the model during container construction, and this runs on the
            // startup path — an exception here would stop the whole application from opening over
            // a feature that only makes the assistant better at finding tables. Without it the
            // agent keeps every tool it had before; it simply cannot discover new ones.
            AgentSchema? schema = null;
            try   { schema = sp.GetRequiredService<AgentSchema>(); }
            catch (Exception ex)
            {
                sp.GetRequiredService<AppErrorLogger>()
                  .Log("AgentSchema", "Build", ex);
            }

            var agent = new AgentService
            {
                Telemetry   = sp.GetRequiredService<AgentTelemetryService>(),
                Schema      = schema,
                Preferences = sp.GetRequiredService<AppPreferencesService>(),
            };
            // The watcher that brings a role back to its own model reports what it did not expect.
            agent.Roles.Errors = sp.GetRequiredService<AppErrorLogger>();
            return agent;
        });
        // Speech in and out are billable too, and on their own units — characters for a voice,
        // audio seconds for a transcriber — so they record into the same ledger as the LLM.
        services.AddSingleton<TtsService>(sp => new TtsService
        {
            Telemetry = sp.GetRequiredService<AgentTelemetryService>(),
            Errors    = sp.GetRequiredService<AppErrorLogger>(),
        });
        services.AddSingleton<SpeechInputService>(sp => new SpeechInputService
        {
            Telemetry = sp.GetRequiredService<AgentTelemetryService>(),
            Errors    = sp.GetRequiredService<AppErrorLogger>(),
        });
        services.AddSingleton<GlobalHotkeyService>();
        services.AddSingleton<KillMailService>();
        services.AddSingleton<EveMailService>();
        services.AddSingleton<NewsService>();
        services.AddSingleton<MarketLevelService>();
        services.AddSingleton<InvLevelService>();
        services.AddSingleton<SalePostingService>();
        services.AddSingleton<BatchAddService>();
        services.AddSingleton<CorpActivityService>();
        services.AddSingleton<CharacterSummaryService>();
        services.AddSingleton<KillmailBrowserService>();
        services.AddSingleton<EveConsole.Services.Battle.BattleReportService>();
        services.AddSingleton<CorpTop10ExcludeService>();
        services.AddSingleton<CorpReportTitles>();
        services.AddSingleton<MarketCompetitionService>();
        services.AddSingleton<StandingBuyOrderService>();

        // Worklist. Generators register as IWorklistGenerator so WorklistService picks up new
        // ones without being edited — the list of sources is the DI registrations.
        services.AddSingleton<EveConsole.Services.Worklist.WorklistMarketAltService>();
        services.AddSingleton<EveConsole.Services.Worklist.WorklistSettings>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.StandingBuyOrderGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.InventoryLevelGenerator>();
        // Customer orders no longer raise their own purchases. They and the inventory targets are
        // additive demand on one pool of stock, and each netting that stock against its own
        // shortfall meant neither ever asked for the real figure — so both feed
        // MaterialPurchaseGenerator instead.
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.MaterialPurchaseGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.WorklistCorpAltService>();
        services.AddSingleton<EveConsole.Services.Worklist.IndustryAssignmentService>();
        services.AddSingleton<EveConsole.Services.Worklist.IndustryBlueprintService>();
        services.AddSingleton<EveConsole.Services.Worklist.IndustryTimeService>();
        services.AddSingleton<EveConsole.Services.Worklist.IndustryDemandService>();
        services.AddSingleton<StoreNeedService>();
        services.AddSingleton<AssetActivity>();
        services.AddSingleton<EveConsole.Services.Worklist.MaterialSubstitutionService>();
        services.AddSingleton<EveConsole.Services.Worklist.OutbidOrderService>();
        services.AddSingleton<EveConsole.Services.Worklist.JumpDistanceService>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.LogisticsGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.StandingProjectGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.IndustryJobGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.CompletedJobsGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.SkillQueueGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.AssetSafetyGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.TransferGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.PiGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.RefiningGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.StructureTaskGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.InventionService>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.InventionGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.WorklistService>();
        services.AddSingleton<IndyFacilityCheckService>();

        // Game log import — reads EVE's own logs into GameLogEvents for tools to
        // query. Read-only; nothing is ever written back to an EVE-owned file.
        services.AddSingleton<MonitoringSettings>();
        services.AddSingleton<GameLogImportService>();
        // Chat import is off by default and additionally gated on a per-channel
        // allowlist — it stores other people's messages.
        services.AddSingleton<ChatLogImportService>();
        services.AddSingleton<IntelService>();
        // Where each pilot was last seen, from the kills every importer stores, and its one-time seed.
        services.AddSingleton<EveConsole.Services.Intel.IntelLastSeenFeed>();

        // The read side of intel: one snapshot per process, read from the shared database while
        // anything shows intel, and the standings and distances every view projects it through.
        // The bridge list is one instance for the map and the distances alike, so a bridge added on
        // the map reaches travel distances at once.
        services.AddSingleton<EveConsole.Services.Intel.IntelSettings>();
        services.AddSingleton<EveConsole.Services.Intel.IntelStandingService>();
        services.AddSingleton(sp => new JumpBridgeService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<EsiClient>().GetSovSystemsAsync,
            sp.GetRequiredService<CorpActivityService>()));
        services.AddSingleton(sp => new EveConsole.Services.Intel.IntelDistanceService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<SystemGraph>(),
            sp.GetRequiredService<EveScoutService>(),
            sp.GetRequiredService<JumpBridgeService>(),
            sp.GetRequiredService<AppErrorLogger>()));
        services.AddSingleton(sp => new EveConsole.Services.Intel.IntelSnapshotService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelStandingService>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelDistanceService>(),
            sp.GetRequiredService<IntelService>(),
            sp.GetRequiredService<CorpActivityService>(),
            sp.GetRequiredService<AppPreferencesService>(),
            sp.GetRequiredService<AppErrorLogger>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelWatchList>()));
        // The intel watch list: pilots, corporations, alliances, hulls and groups always alerted for, or ignored.
        services.AddSingleton<EveConsole.Services.Intel.IntelWatchList>();
        // A pasted Local or d-scan, stored by the PC where it was pasted. Names through the parser's own
        // resolver (the name cache, then ESI), and every PC told when it is written.
        services.AddSingleton(sp =>
        {
            var intel = sp.GetRequiredService<IntelService>();
            var names = sp.GetRequiredService<CorpActivityService>();
            return new EveConsole.Services.Intel.IntelPasteService(
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                intel.ResolveCharactersAsync,
                intel.FetchAffiliationsAsync,
                async (ids, ct) => await names.ResolveNamesAsync(ids, ct),
                sp.GetRequiredService<ClientSignals>(),
                sp.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>(),
                sp.GetRequiredService<AppErrorLogger>());
        });
        // The map's long-standing reader, now an adapter over the snapshot.
        services.AddSingleton(sp => new LiveIntelService(
            sp.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>(),
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<AppErrorLogger>()));

        // zKillboard integration — optional supplement to the ESI-based kill pull (see
        // ZkillboardPollingService/ZkillboardFirehoseService for why the "Mine + Corp"
        // and "All kills" scopes each use a different live mechanism). Off by default.
        services.AddSingleton<ZkillboardSettings>();
        services.AddSingleton<ZkillboardApiClient>();
        services.AddSingleton<ZkillboardKillImportService>();
        services.AddSingleton<ZkillboardPollingService>();
        services.AddSingleton<ZkillboardFirehoseService>();
        services.AddSingleton<ZkillboardBackfillService>();
        services.AddSingleton<ZkillboardPostService>();

        // Map statistics for the Universe tool. ESI serves only the current hour for these
        // endpoints, so the EVE Ref archive is the backbone and the poller only keeps the
        // newest bucket fresh — see MapStatsPollingService.
        services.AddHttpClient("everef", c =>
        {
            c.BaseAddress = new Uri(EveRefArchiveClient.BaseUrl);
            c.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (+https://github.com/kernoeve/EveConsole)");
            c.Timeout = TimeSpan.FromSeconds(60);
        });
        // The store web sites the owner hosts. Not ESI: its own client, so an ESI gate or a
        // slow poll cannot hold up a buyer's confirmation.
        services.AddHttpClient("webstore", c =>
        {
            c.DefaultRequestHeaders.Add("User-Agent", $"EveConsole/{AppVersion.Number} (+https://github.com/kernoeve/EveConsole)");
            c.Timeout = TimeSpan.FromSeconds(60);
        });
        // Cloudflare's API and the site's releases on GitHub, for the store's Deploy and Check
        // buttons. The token rides in each Cloudflare request's own header, never on the client.
        services.AddHttpClient("cloudflare", c =>
        {
            c.BaseAddress = new Uri("https://api.cloudflare.com/client/v4/");
            c.DefaultRequestHeaders.Add("User-Agent", $"EveConsole/{AppVersion.Number} (+https://github.com/kernoeve/EveConsole)");
            c.Timeout = TimeSpan.FromSeconds(120);
        });
        services.AddHttpClient("github", c =>
        {
            c.BaseAddress = new Uri("https://api.github.com/");
            c.DefaultRequestHeaders.Add("User-Agent", $"EveConsole/{AppVersion.Number} (+https://github.com/kernoeve/EveConsole)");
            c.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
            c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            c.Timeout = TimeSpan.FromSeconds(120);
        });


        services.AddSingleton<MapStatsSettings>();
        services.AddSingleton<EveRefArchiveClient>();
        services.AddSingleton<MapStatsService>();
        services.AddSingleton<MapStatsBackfillService>();
        services.AddSingleton<MapStatsPollingService>();
        services.AddSingleton<EveScoutService>();
        services.AddSingleton(sp => new LinkedCharacterStore(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(), sp.GetRequiredService<AppErrorLogger>()));
        services.AddSingleton(sp => new EveConsole.Services.Connector.ConnectorService(
            sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<LinkedCharacterStore>(), sp.GetRequiredService<AppErrorLogger>()));
        services.AddSingleton<SovCampaignService>();
        services.AddHttpClient("eve-scout", c =>
        {
            c.BaseAddress = new Uri(EveScoutService.BaseUrl);
            c.DefaultRequestHeaders.Add("User-Agent", $"EveConsole/{AppVersion.Number} (+https://github.com/kernoeve/EveConsole)");
            c.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddSingleton<SystemViewService>();

        // Alarms. Nothing is defined out of the box — every alarm is one the user (or the agent
        // on their behalf) creates. See AlarmService for why firing is keyed on match identity
        // rather than on a condition merely being true.
        // Jump planning. Holds the reachable-system list once loaded, so it is a singleton.
        services.AddSingleton<JumpPlannerService>();

        services.AddSingleton<AlarmSoundService>();
        services.AddSingleton<SystemGraph>();
        // The intel check reads the shared intel snapshot and measures threat distances.
        services.AddSingleton(sp => AlarmConditionRegistry.CreateDefault(
            sp.GetRequiredService<SystemGraph>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelDistanceService>()));
        services.AddSingleton<AlarmMuteState>();
        services.AddSingleton<EveConsole.Services.Jabber.JabberService>();
        services.AddSingleton<EveConsole.Services.Jabber.EmoteService>();
        services.AddSingleton<AvatarService>();
        services.AddSingleton<EveConsole.Services.Mumble.MumbleService>();
        services.AddSingleton<EveConsole.Services.Messages.IDmSource, EveConsole.Services.Messages.JabberDmSource>();
        services.AddSingleton<EveConsole.Services.Messages.IDmSource, EveConsole.Services.Messages.MumbleDmSource>();
        services.AddSingleton<EveConsole.Services.Irc.IrcService>();
        services.AddSingleton<EveConsole.Services.Messages.IDmSource, EveConsole.Services.Messages.IrcDmSource>();
        services.AddSingleton<EveConsole.Services.Messages.DirectMessagesService>();
        services.AddSingleton<ApiActivityViewModel>();
        services.AddSingleton<TrayIconController>();
        services.AddSingleton<ClientSignals>();
        services.AddSingleton<AlarmActionRunner>();

        // What each leader-only loop is doing, relayed to the other clients' monitoring windows.
        //
        // ⚠️ The sampler resolves lazily, inside the lambda. Resolving these at registration time
        // would reach into a container that is still being built, and several of them are
        // themselves produced by factories.
        //
        // Intel parsing is here too: every client stores its own chat, but only the worker parses.
        services.AddSingleton<BackgroundStatusSampler>();
        services.AddSingleton(sp => new WorkerActivityService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<AppErrorLogger>(),
            sp.GetRequiredService<ClientSignals>(),
            sp.GetRequiredService<ApiActivityLog>(),
            sp.GetRequiredService<WorkerLease>(),
            () =>
            {
                var order   = sp.GetRequiredService<OrderFulfilmentService>();
                var polling = sp.GetRequiredService<EsiPollingService>();
                var alarms  = sp.GetRequiredService<AlarmService>();
                return
                [
                    // The status bar's five lines, so a client that is not the worker shows them live.
                    .. sp.GetRequiredService<BackgroundStatusSampler>().All()
                         .Select(b => new WorkerActivity { Key = b.Key, Status = b.Line.Text, Running = b.Line.Running }),
                    new WorkerActivity { Key    = WorkerActivityService.Polling,
                                         Status = polling.StatusText },
                    new WorkerActivity { Key        = WorkerActivityService.Structures,
                                         Status     = polling.StructureSweepSummary,
                                         Running    = polling.StructureSweepRunning,
                                         LastRunUtc = polling.StructureSweepAt,
                                         NextRunUtc = polling.StructureSweepNextAt },
                    new WorkerActivity { Key    = WorkerActivityService.PublicStructs,
                                         Status = polling.PublicStructureSummary },
                    new WorkerActivity { Key     = WorkerActivityService.MarketHistory,
                                         Running = sp.GetRequiredService<MarketHistoryService>().IsSweeping },
                    new WorkerActivity { Key    = WorkerActivityService.ZkbPolling,
                                         Status = sp.GetRequiredService<ZkillboardPollingService>().StatusText },
                    new WorkerActivity { Key    = WorkerActivityService.ZkbFirehose,
                                         Status = sp.GetRequiredService<ZkillboardFirehoseService>().StatusText },
                    new WorkerActivity { Key     = WorkerActivityService.ZkbBackfill,
                                         Status  = sp.GetRequiredService<ZkillboardBackfillService>().StatusText,
                                         Running = sp.GetRequiredService<ZkillboardBackfillService>().IsImporting },
                    new WorkerActivity { Key    = WorkerActivityService.ZkbPost,
                                         Status = sp.GetRequiredService<ZkillboardPostService>().StatusText },
                    new WorkerActivity { Key    = WorkerActivityService.NameCache,
                                         Status = sp.GetRequiredService<EntityNameBackfillService>().StatusText },
                    new WorkerActivity { Key    = WorkerActivityService.LpStore,
                                         Status = sp.GetRequiredService<LpStoreService>().StatusText },
                    new WorkerActivity { Key        = WorkerActivityService.Alarms,
                                         Status     = alarms.StatusText,
                                         Count      = alarms.ArmedCount,
                                         LastRunUtc = alarms.LastFireAt,
                                         NextRunUtc = alarms.NextDueAt },
                    new WorkerActivity { Key     = WorkerActivityService.Intel,
                                         Status  = sp.GetRequiredService<IntelService>().StatusText,
                                         Running = sp.GetRequiredService<IntelService>().IsRunning,
                                         Count   = sp.GetRequiredService<IntelService>().Backlog },
                    new WorkerActivity { Key        = WorkerActivityService.OrderFulfilment,
                                         Status     = order.StatusText,
                                         LastRunUtc = order.LastRunAt == default ? null : order.LastRunAt,
                                         NextRunUtc = order.NextRunAt == default ? null : order.NextRunAt },
                ];
            }));
        services.AddSingleton(sp =>
        {
            var factory = sp.GetRequiredService<IDbContextFactory<AppDbContext>>();
            using var db = factory.CreateDbContext();
            return new AlarmService(
                factory,
                db.Database.GetConnectionString()!,
                sp.GetRequiredService<AlarmConditionRegistry>(),
                sp.GetRequiredService<AlarmActionRunner>(),
                sp.GetRequiredService<AppErrorLogger>(),
                sp.GetRequiredService<ClientSignals>());
        });

        services.AddSingleton<EntityNameBackfillService>();
        services.AddSingleton<EveServerStatusService>();
        services.AddSingleton<UiLinkSettings>();
        services.AddSingleton<DataRetentionService>();
        services.AddSingleton<DatabaseHealthService>();
        services.AddSingleton<OrderFulfilmentService>();
        services.AddSingleton<MailBudget>();
        services.AddSingleton<OrderLabelService>();
        services.AddSingleton<StoreMailService>();
        services.AddSingleton<WalCheckpointService>();
        services.AddSingleton<TimerForceService>();
        services.AddSingleton<ExportFormatSettings>();

        // ViewModels
        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<CharacterViewModel>();
    }
}
