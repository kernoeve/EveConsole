using System.Runtime.InteropServices;
using EveConsole.Monitoring;
using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EveConsole.Hosting;

/// <summary>
/// The background work with no window: <c>--headless</c>, a systemd unit and the Windows service, which are one thing
/// started three ways.
///
/// <para>Nothing here draws, and no UI framework is started. What tells the three apart is the host's own business: it
/// answers the Windows service control manager when that started the process, systemd when that did, and otherwise
/// listens for SIGTERM (what Docker and every other supervisor send) and Ctrl+C.</para>
/// </summary>
public static class WorkerHost
{
    /// <summary>Runs until told to stop, and gives the exit code: not zero for a start that failed.</summary>
    public static async Task<int> RunAsync()
    {
        StartupTrace.Begin();
        StartupTrace.Mark("startup begins");

        var host = AppHost.Build(builder =>
        {
            builder.Services.AddWindowsService(o => o.ServiceName = WindowsServiceControl.ServiceName);
            builder.Services.AddSystemd();
            builder.Services.Configure<ConsoleLifetimeOptions>(o => o.SuppressStatusMessages = true);   // it says its own

            // ⚠️ In this order: the database first, as everything after it reads it, and the summary last.
            builder.Services.AddHostedService<WorkerStart>();
            builder.Services.AddBackgroundWork();
            builder.Services.AddHostedService<WorkerSummary>();
        });

        try
        {
            await host.StartAsync();
        }
        catch (StartStoppedException) { return 1; }   // said already
        catch (OperationCanceledException) when (ToldToStop(host))
        {
            // Told to stop before it was up. Nothing has started that needs stopping, but the lease may have been taken.
            host.Services.GetRequiredService<WorkerLease>().Stop();
            LetGoOfLifetime(host);
            return 0;
        }
        catch (Exception ex)
        {
            // ⚠️ Loud and fatal. A worker whose start threw and which then sat there looking perfectly alive cannot be
            // told apart from a healthy one by a service manager, so it never restarts it and nobody is told anything.
            await Console.Error.WriteLineAsync($"EVE Console {AppVersion.Display} failed to start.");
            for (var e = ex; e is not null; e = e.InnerException)
                await Console.Error.WriteLineAsync($"  {e.GetType().Name}: {FirstLine(e)}");
            ServiceLog.Write($"failed to start — {ex.GetType().Name}: {FirstLine(ex)}");
            ErrorFile.Write("Startup", "starting", ex.Message, ex.ToString());
            await Console.Error.FlushAsync();
            return 1;
        }

        // It has done its work and is on its way out: a stop that ran over its time is a line in the log, not a crash.
        try { await host.WaitForShutdownAsync(); }
        catch (Exception ex) { ErrorFile.Write("Shutdown", "stopping", ex.Message, ex.ToString()); }

        LetGoOfLifetime(host);
        return 0;
    }

    private static bool ToldToStop(IHost host) =>
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested;

    /// <summary>
    /// ⚠️ The lifetime alone, not the host: under the service control manager, the stop is only reported done once it
    /// is. The services end with the process, as they always have.
    /// </summary>
    private static void LetGoOfLifetime(IHost host) => (host.Services.GetService<IHostLifetime>() as IDisposable)?.Dispose();

    private static string FirstLine(Exception e) => e.Message.Split('\n')[0].TrimEnd();

    /// <summary>The start was stopped, and why has been said.</summary>
    private sealed class StartStoppedException : Exception;

    /// <summary>
    /// Brings the database up, before any other service starts.
    ///
    /// <para>⚠️ Inside the host rather than before it: the service control manager wants an answer within half a minute,
    /// and an upgrade or a wait for another client can take longer.</para>
    ///
    /// <para>⚠️ It has to give up when told to stop, or a stop asked for during those minutes is answered by starting all
    /// of it first. Docker kills it after ten seconds, still holding the lease.</para>
    /// </summary>
    private sealed class WorkerStart(IServiceProvider services, IHostApplicationLifetime life) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            life.ApplicationStopping.Register(() => Console.WriteLine("Stopping…"));

            var screen = new ConsoleStartupScreen(services);
            if (await DatabaseStartup.PrepareFilesAsync(screen) != StartupOutcome.Ready) throw new StartStoppedException();
            cancellationToken.ThrowIfCancellationRequested();

            GlobalErrors.Watch(services.GetRequiredService<AppErrorLogger>());
            services.GetRequiredService<ServiceWiring>().Connect();

            if (await services.GetRequiredService<DatabaseStartup>().OpenAsync(screen, cancellationToken) != StartupOutcome.Ready)
                throw new StartStoppedException();
            AppStartup.Settled();   // no window to wait for
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    /// Said once, then silence unless something breaks. These lines are what somebody reads in journalctl to answer "is
    /// it up, and is it the one doing the work?" — the first question anybody asks of a service, and one a completely
    /// quiet start leaves unanswered.
    /// </summary>
    private sealed class WorkerSummary(IServiceProvider services) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            var db    = DbEngine.IsPostgres ? "PostgreSQL" : "SQLite";
            var lease = services.GetRequiredService<WorkerLease>().IsHolder
                ? "this process holds the lease"
                : "held by another client — queued at the server, and granted the moment it is free";
            var logs  = LogSummary();

            Console.WriteLine($"EVE Console {AppVersion.Display} — headless worker");
            Console.WriteLine($"  database   {db}{(DbEngine.IsPostgres ? "" : $"  {AppConfig.GetDbPath()}")}");
            Console.WriteLine($"  background {lease}");
            Console.WriteLine($"  logs       {logs}");

            // ⚠️ And to a file, for the one case where the console goes nowhere. A service has no console at all, so
            // everything above vanishes; without this it is alive, connected and completely silent, which is
            // indistinguishable from working.
            ServiceLog.Write($"started — {AppVersion.Display}, {db}, {lease}, logs: {logs}");

            // ⚠️ Named, loudly, because headless on SQLite is almost always a mistake and a silent one. Multiple clients
            // are what this mode exists for and SQLite cannot have them: this process takes the file exclusively, so the
            // desktop client will refuse to start for as long as it runs — while it quietly does all the background work,
            // retention sweeps included, against whatever file that path points at. Said here because "database SQLite" on
            // its own does not read as a warning to somebody who expected PostgreSQL.
            if (!DbEngine.IsPostgres)
            {
                Console.WriteLine();
                Console.WriteLine("  ⚠ SQLite holds the database exclusively. The desktop client cannot start");
                Console.WriteLine("    while this worker runs, and this worker is doing all background work");
                Console.WriteLine("    against the file above. Headless is meant for PostgreSQL.");
            }
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        /// <summary>
        /// What this machine will actually read.
        ///
        /// <para>⚠️ Resolved, not the raw setting. A worker started against the wrong mount has an empty list, and saying so
        /// on the one line somebody reads beats it importing nothing in silence — which looks identical to a quiet
        /// evening.</para>
        /// </summary>
        private string LogSummary()
        {
            try
            {
                var monitoring = services.GetRequiredService<MonitoringSettings>();
                var game = monitoring.GameLogEnabled ? monitoring.ResolveDirectories().Count     : 0;
                var chat = monitoring.ChatEnabled    ? monitoring.ResolveChatDirectories().Count : 0;
                return game == 0 && chat == 0 ? "none — this worker imports no logs" : $"{game} game, {chat} chat";
            }
            catch (Exception ex) { return $"could not be read: {AppErrorLogger.Line("", ex)}"; }
        }
    }

    /// <summary>
    /// Borrows the console of whoever launched us.
    ///
    /// <para>⚠️ Windows only, and not optional there. The project is a WinExe, which is what keeps a console window from
    /// flashing up behind the desktop app — but it also means the process starts with no console at all, so every
    /// Console.Write goes nowhere. A worker run from a terminal printed absolutely nothing until this was added, which is
    /// precisely the silence the summary exists to break.</para>
    ///
    /// <para>Failure is normal and ignored: a service or a scheduled task has no parent console to attach to. Linux needs
    /// none of this — stdout is already there.</para>
    /// </summary>
    public static void BorrowConsole()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { AttachConsole(AttachParentProcess); } catch { /* no console to borrow */ }
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    private const int AttachParentProcess = -1;
}
