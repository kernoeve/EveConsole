using EveConsole.Api;
using EveConsole.Services;

namespace EveConsole.Hosting;

/// <summary>What nothing caught, and what reports itself through an event: into the error log.</summary>
public static class GlobalErrors
{
    public static void Watch(AppErrorLogger errorLogger)
    {
        // Work posted to a screen where there is none has no dispatcher to report it.
        UiThread.Failed = ex => errorLogger.Log("UiThread", "posted work", ex.Message, ex.ToString());

        PortAudioHost.Errors = errorLogger;
        Services.Online.SiteIcons.Errors = errorLogger;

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
        // ⚠️ SQLite only: on a server this was quarter-hourly integrity reports about a file the
        // app had stopped using, and a handle on it the whole time.
        if (DbEngine.IsSqlite)
            DatabaseIntegrityService.StartMonitoring(
                AppConfig.GetDbPath,
                message => errorLogger.Log(nameof(DatabaseIntegrityService), "integrity", message),
                TimeSpan.FromMinutes(15),
                CancellationToken.None);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                errorLogger.Log("AppDomain", "UnhandledException", ex.Message, ex.ToString());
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
    }
}
