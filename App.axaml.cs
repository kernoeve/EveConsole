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
    /// Whether the upgrade at start added SDE or Hobo columns or tables to the
    /// database. A column added that way is empty until the matching import refills it,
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

    private async Task StartupAsync()
    {
        // ── Splash and pending shrink, before anything else ────────────────────
        //
        // ⚠️ Order matters and cost two failed attempts to get right. The shrink rebuilds the
        // database file and swaps it in, so it must run before ANYTHING opens it — and "before
        // the schema pass" was not early enough: by then the container has handed out singletons,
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
            // handler, so a failure in one step stops those that build on it.
            buildCostService.AfterRecalculate += async ct =>
            {
                await marketPricing.FillAllGapsAsync(ct);
                await reprService.RecalculateAllAsync(ct);
                await typePriceHistory.RecalculateAsync(ct);
            };

            // LP values are priced off the market, so they follow the same trigger as build
            // costs — and run after the gap fill above (FollowUps runs subscribers in turn), so
            // they see final prices rather than the holes it just closed.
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

        // Two clients started together on a new version: the version was read before either had the
        // lease, and the one that got it has recorded its own since. Read again, or this one stops
        // over an old version that is no longer there. Safe only here: a client that lost stamps nothing.
        for (var i = 0; i < 5 && skipSchema && DbEngine.IsPostgres && dbVersion != AppVersion.Number; i++)
        {
            if (i > 0) await Task.Delay(TimeSpan.FromSeconds(1));
            dbVersion = (await WorkerLease.ReadStatusAsync())?.Version ?? dbVersion;
        }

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

        // ⚠️ The same question asked of the migrations, by a client that may not change the schema.
        // Versions only tell builds apart that have been numbered apart: a build from the same
        // version with a table added — any development build — passed the check above, found its
        // table missing, and failed inside the worklist generators instead, which is exactly the
        // scattered breakage the version check exists to prevent. Two clients started together also
        // meet here, while the other is still applying them, so this waits before giving up — and takes
        // the work over, the upgrade with it, if the other is closed meanwhile.
        if (skipSchema && DbEngine.IsPostgres && await MissingMigrationsAsync() is { Count: > 0 } missing)
        {
            var list = string.Join(", ", missing.Take(8)) + (missing.Count > 8 ? ", …" : "");
            errorLogger.Log("Startup", "the database lacks migrations this build expects",
                new InvalidOperationException($"missing migrations: {string.Join(", ", missing)}"));

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime stopping)
            {
                splash?.ReportProgress(0, ShellText.SplashStoppingMismatch);
                await ShowAndWaitAsync(new FatalDialog(ShellText.VersionMismatchHeading,
                                                       string.Format(ShellText.SchemaBehindWorker, list, await HolderAsync())), splash);
                stopping.Shutdown();
            }
            else
            {
                await Console.Error.WriteLineAsync(
                    $"EVE Console: this build expects changes the database does not have ({list}). " +
                    $"EVE Console on {await HolderAsync()} is running the background processes, and only it may change the schema: " +
                    "update it to this build, or stop it and start this one first.");
                Environment.Exit(1);
            }
            return;
        }

        // This build's migrations that the database still lacks after two minutes of waiting for the
        // client that may apply them. Empty when it cannot be told — the check itself never stops a start.
        async Task<IReadOnlyList<string>> MissingMigrationsAsync()
        {
            var until = DateTime.UtcNow.AddMinutes(2);
            while (true)
            {
                try
                {
                    var missing = await Task.Run(() =>
                    {
                        using var scope = Services.CreateScope();
                        return DatabaseUpgrade.Missing(scope.ServiceProvider.GetRequiredService<AppDbContext>());
                    });
                    if (missing.Count == 0 || DateTime.UtcNow > until) return missing;
                }
                catch (Exception ex)
                {
                    errorLogger.Log("Startup", "checking the database's migrations", ex);
                    return [];
                }

                // Closed instead of updated, the other client leaves the work to whoever asks next, so ask again
                // each time round: asked once, this one waited beside a free lease and then gave up. ⚠️ Not when
                // the database has since been taken to a newer version: taking the lease would write ours over it.
                var holder = await WorkerLease.ReadStatusAsync();
                if (WorkerLease.MayTakeOver(holder, AppVersion.Number) && await lease.AcquireAsync())
                {
                    ownsSchema = true;
                    skipSchema = false;
                    return [];
                }

                splash?.ReportProgress(3, string.Format(ShellText.SplashWaitingForUpgrade, NameOf(holder)));
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }

        static async Task<string> HolderAsync() => NameOf(await WorkerLease.ReadStatusAsync());

        static string NameOf(EveConsole.Models.BackgroundWorkerStatus? holder) =>
            holder?.HostName is { Length: > 0 } host ? host : "?";

        static Task ShowAndWaitAsync(Avalonia.Controls.Window dialog, Avalonia.Controls.Window? owner)
        {
            if (owner is not null) return dialog.ShowDialog(owner);
            var closed = new TaskCompletionSource();
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterScreen;
            dialog.Show();
            return closed.Task;
        }

        // What the upgrade did, for whoever is asked about it later: the worker's log in full, and
        // the error log for the parts that say something about this database.
        void ReportUpgrade(DatabaseUpgrade.Outcome upgrade)
        {
            if (upgrade.Applied.Count == 0) return;
            if (upgrade.Was != DatabaseUpgrade.State.New)
                errorLogger.Note("Startup", "database upgraded",
                    $"Applied {string.Join(", ", upgrade.Applied)}." + (upgrade.Backup is null ? "" : $" Copy made first: {upgrade.Backup}"));
            if (upgrade.BackupProblem is not null)
                errorLogger.Warn("Startup", "no copy of the database was made before upgrading it", upgrade.BackupProblem);
            if (upgrade.Was == DatabaseUpgrade.State.Legacy && upgrade.Repaired.Count > 0)
                errorLogger.Note("Startup", "added to the database, which lacked it", string.Join("; ", upgrade.Repaired));
            if (upgrade.Differs.Count > 0)
                errorLogger.Note("Startup", "columns of another type than a new database has", string.Join("; ", upgrade.Differs));
            ServiceLog.Write($"database brought up to date: {string.Join(", ", upgrade.Applied)}");
        }

        async Task StopForFailedUpgradeAsync(Exception ex)
        {
            errorLogger.Log("Startup", "upgrading the database", ex);
            var backup = (ex as DatabaseUpgradeException)?.Backup;

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime stopping)
            {
                var message = string.Format(ShellText.UpgradeFailed, AppVersion.Number, ex.Message)
                    + (backup is null ? "" : "\n\n" + string.Format(ShellText.UpgradeFailedBackup, backup));
                await ShowAndWaitAsync(new FatalDialog(ShellText.UpgradeFailedHeading, message), splash);
                stopping.Shutdown(1);
            }
            else
            {
                var line = $"EVE Console {AppVersion.Display}: the database could not be upgraded, and what was tried has been undone. {ex.Message}"
                    + (backup is null ? "" : $" A copy from before the upgrade is at {backup}.");
                ServiceLog.Write(line);
                await Console.Error.WriteLineAsync(line);
                Environment.Exit(1);
            }
        }

        // ── Heavy startup on a thread-pool thread ──────────────────────────────
        Exception? upgradeFailed = null;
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

            // ⚠️ A zero-byte database file is worse than none: SqliteFile says why.
            if (!DbEngine.IsPostgres) SqliteFile.DiscardIfEmpty(AppConfig.GetDbPath());

            if (ownsSchema)
            {
                try
                {
                    var upgrade = DatabaseUpgrade.Run(db, p, backup: true);
                    DatabaseSeeds.Apply(db);
                    ReportUpgrade(upgrade);

                    // A column or table the upgrade gave the SDE or Hobo tables is empty until the
                    // matching import runs, and MainWindow starts it in the background once the
                    // window is up: the same silent import a first launch gets.
                    SdeSchemaGrew  = upgrade.SdeGrew;
                    HoboSchemaGrew = upgrade.HoboGrew;
                }
                catch (Exception ex)
                {
                    // ⚠️ The app stops. Everything after this reads a schema that is not there.
                    upgradeFailed = ex;
                    return;
                }
            }

            // What the services cost, which every cost is worked out from.
            //
            // Insert-if-absent, so a capsuleer's corrections are never overwritten, and the unique
            // index settles any race between two clients starting together.
            if (!skipSchema) ServiceRateSeeds.Apply(db);

            // The rows themselves, where a change of shape is not enough. Each does nothing once it
            // has been done.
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

            // ⚠️ Last, once the schema is this build's: a SQLite file records the version that
            // brought it up, which is what the next start compares against — to ask before an
            // upgrade, and to refuse an older build. PostgreSQL records it with the lease.
            if (!DbEngine.IsPostgres)
            {
                try { DatabaseVersion.StampSqlite(db); }
                catch (Exception ex) { Services.GetRequiredService<AppErrorLogger>().Log("Startup", "recording the database version", ex); }
            }
        }
        }); // end Task.Run — the database is this build's

        if (upgradeFailed is not null)
        {
            await StopForFailedUpgradeAsync(upgradeFailed);
            return;
        }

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
                    if (SdeImportGate.TryApplySignal(payload)) return;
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

            // A new SDE applied without asking, when Settings says so; and the refill after an upgrade that
            // added SDE columns, where no main window is there to run it.
            Start("SDE updates",        () => Services.GetRequiredService<SdeAutoUpdateService>().Start(
                AppRuntime.IsHeadless && SdeSchemaGrew, AppRuntime.IsHeadless && HoboSchemaGrew));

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
                Halt("SDE updates",         Services.GetRequiredService<SdeAutoUpdateService>(),     s => s.StopAsync()),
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
        services.AddSingleton<SdeAutoUpdateService>();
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
