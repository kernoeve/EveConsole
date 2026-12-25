using System.Diagnostics;
using System.Runtime.Versioning;
using System.ServiceProcess;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>How a request to install, remove, repoint, start or stop the background worker ended —
/// on either platform (see <see cref="SystemdServiceControl"/> too).</summary>
public enum ServiceOutcome
{
    /// <summary>It did what was asked.</summary>
    Done,

    /// <summary>The administrator prompt was dismissed: nothing changed, and nothing went wrong.</summary>
    Cancelled,

    /// <summary>Windows refused this account the right to start or stop the service — the grant
    /// made at install time did not take.</summary>
    AccessDenied,

    /// <summary>It went wrong; <see cref="ServiceResult.Error"/> says how.</summary>
    Failed,
}

/// <summary>
/// What a service operation came to, and the words for it when it did not happen.
///
/// <para>⚠️ Told apart by <see cref="Outcome"/>, never by <see cref="Error"/>. The settings pages
/// used to recognise a dismissed prompt by the word "Cancelled." and a refusal by "denied" in the
/// exception's message — the first is translated now, and Windows translates the second itself.
/// The refusal is recognised from the Win32 error code instead (see
/// <see cref="WindowsServiceControl"/>).</para>
/// </summary>
/// <param name="Error">The reason to show; empty when it was done. A dismissed prompt still has
/// words, for a caller that reports it as the reason something else did not happen.</param>
public sealed record ServiceResult(ServiceOutcome Outcome, string Error)
{
    public static ServiceResult Done { get; } = new(ServiceOutcome.Done, "");

    public static ServiceResult Cancelled { get; } = new(ServiceOutcome.Cancelled, SettingsText.OperationCancelled);

    public static ServiceResult Failed(string error) => new(ServiceOutcome.Failed, error);

    public bool Succeeded => Outcome == ServiceOutcome.Done;

    /// <summary>Went wrong, as opposed to done or called off.</summary>
    public bool IsFailure => Outcome is ServiceOutcome.Failed or ServiceOutcome.AccessDenied;
}

/// <summary>
/// Installs, removes, starts and stops the background worker service, from the settings window.
///
/// <para>Two privilege levels are in play and the split is the whole design. Creating or deleting a
/// service needs elevation, so those relaunch this same executable with an internal argument and
/// let UAC ask once. Starting and stopping do not — provided installation granted the account that
/// right, which is what <see cref="GrantStartStop"/> is for. Without it every toggle of the switch
/// would raise a UAC prompt, and a switch that argues with you is one nobody uses.</para>
///
/// <para>⚠️ Every method is Windows-only and guarded. The package is referenced on all targets
/// because the code calling it is compiled on all targets; a runtime guard is what keeps a Linux
/// build from ever reaching it.</para>
/// </summary>
public static class WindowsServiceControl
{
    /// <summary>What the service control manager knows the background worker as: the installer and the running service both.</summary>
    public const string ServiceName = "EveConsoleWorker";
    public const string DisplayName = "EVE Console background worker";

    /// <summary>Internal arguments. Not documented anywhere a user would look: they exist so the
    /// app can ask itself to do something with a full token, not to be typed.</summary>
    public const string InstallArgument   = "--install-service";
    public const string UninstallArgument = "--uninstall-service";
    public const string RepointArgument   = "--repoint-service";
    public const string AutoStartArgument = "--service-autostart";
    public const string ManualArgument    = "--service-manual";

    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>The service's state, or null when it is not installed at all.</summary>
    [SupportedOSPlatform("windows")]
    public static ServiceControllerStatus? Status()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            return sc.Status;
        }
        catch
        {
            // ServiceController throws rather than answering when there is no such service, so
            // "not installed" arrives here as an exception and means exactly that.
            return null;
        }
    }

    public static bool IsInstalled() => OperatingSystem.IsWindows() && Status() is not null;

    /// <summary>
    /// The executable the service control manager will actually launch, or null if not installed.
    ///
    /// <para>⚠️ Worth asking, because the answer is baked in at install time and never moves on its
    /// own. A service installed from a development build goes on running that build after a release
    /// copy is installed beside it — and the release copy, seeing only that a service exists, would
    /// report it as running its own background work. It is not. They are different executables,
    /// and quite possibly different databases.</para>
    ///
    /// <para>Read from the registry rather than parsed out of <c>sc qc</c>, whose field names are
    /// localised: on a non-English Windows that parsing silently finds nothing.</para>
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string? InstalledExePath()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\{ServiceName}");

            if (key?.GetValue("ImagePath") is not string image || image.Length == 0) return null;

            // Stored as: "C:\path\EveConsole.exe" --service
            image = image.Trim();
            if (image.StartsWith('"'))
            {
                var end = image.IndexOf('"', 1);
                return end > 1 ? image[1..end] : null;
            }

            var space = image.IndexOf(' ');
            return space > 0 ? image[..space] : image;
        }
        catch { return null; }
    }

    /// <summary>
    /// Whether Windows will start the service by itself at boot.
    ///
    /// <para>⚠️ Worth showing, because stopping a service does not change it. A service stopped
    /// from this window is back at the next reboot, which is a surprise if nobody said so — and
    /// changing it is not something Stop can do quietly: it needs elevation.</para>
    ///
    /// <para>Null when not installed. Read from the registry: 2 is automatic, 3 manual, 4
    /// disabled.</para>
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static bool? StartsWithWindows()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\{ServiceName}");

            return key?.GetValue("Start") is int start ? start == 2 : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Turns automatic start on or off. Elevated, and deliberately so.
    ///
    /// <para>⚠️ Changing a service's configuration is SERVICE_CHANGE_CONFIG, and that right is NOT
    /// granted to the user at install time — on purpose. It would let anything running as this
    /// account rewrite binPath and have Windows run it as LocalSystem at boot, which is a
    /// privilege escalation dressed as a convenience. Start and stop are safe to hand over;
    /// reconfiguring is not.</para>
    /// </summary>
    public static ServiceResult SetStartsWithWindows(bool automatic)
        => Elevate(automatic ? AutoStartArgument : ManualArgument);

    [SupportedOSPlatform("windows")]
    public static int RunSetStartType(bool automatic)
    {
        try
        {
            var code = Sc($"config {ServiceName} start= {(automatic ? "auto" : "demand")}");
            return code == 0 ? 0 : Fail($"sc config start= failed ({code}).");
        }
        catch (Exception ex) { return Fail(ex.Message); }
    }

    /// <summary>
    /// Stops the service and stops it coming back at boot.
    ///
    /// <para>Both, because either alone leaves the wrong thing true. For switching this client to
    /// SQLite: a worker merely stopped is back after the next reboot, polling a PostgreSQL
    /// database nobody is reading any more; a worker merely set to manual goes on running now.</para>
    ///
    /// <para>Stopping needs no elevation, changing the start type does — so this is one prompt,
    /// not two.</para>
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static ServiceResult StopAndDisable()
    {
        var stopped = StopService();
        return stopped.Succeeded ? SetStartsWithWindows(false) : stopped;
    }

    /// <summary>Whether the installed service runs THIS copy of the application.</summary>
    [SupportedOSPlatform("windows")]
    public static bool PointsAtThisCopy()
    {
        var installed = InstalledExePath();
        var mine      = Environment.ProcessPath;

        if (installed is null || mine is null) return false;

        try
        {
            return string.Equals(Path.GetFullPath(installed), Path.GetFullPath(mine),
                                 StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// Points the existing service at this copy, and rewrites what it reads.
    ///
    /// <para>⚠️ Both halves, always. The machine config is one file per computer, so a service
    /// repointed at this executable while still reading the other copy's connection string would
    /// run this build against that build's database — which is a worse outcome than the mismatch it
    /// was fixing, and a silent one.</para>
    /// </summary>
    public static ServiceResult Repoint() => Elevate(RepointArgument);

    // ── Elevated half ─────────────────────────────────────────────────────────

    /// <summary>
    /// Asks UAC for a full token and installs the service. Says what went wrong, if anything.
    /// </summary>
    public static ServiceResult Install() => Elevate(InstallArgument);

    /// <summary>Asks UAC for a full token and removes the service.</summary>
    public static ServiceResult Uninstall() => Elevate(UninstallArgument);

    private static ServiceResult Elevate(string argument)
    {
        if (!OperatingSystem.IsWindows()) return ServiceResult.Failed(SettingsText.SvcWindowsOnly);

        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return ServiceResult.Failed(SettingsText.SvcNoAppPath);

            var start = new ProcessStartInfo(exe, argument)
            {
                UseShellExecute = true,   // required for the runas verb
                Verb            = "runas",
                CreateNoWindow  = true,
            };

            using var p = Process.Start(start);
            if (p is null) return ServiceResult.Failed(SettingsText.SvcElevatedNotStarted);

            p.WaitForExit(TimeSpan.FromMinutes(2));

            // ⚠️ Its exit code, not its output. A separate elevated process has no console we can
            // read, so the two halves agree on a number: nonzero means it wrote the reason to the
            // application's own error log, which is where the settings page sends people.
            return p.ExitCode == 0
                ? ServiceResult.Done
                : ServiceResult.Failed(string.Format(SettingsText.SvcElevatedFailed, p.ExitCode));
        }
        catch (Exception ex)
        {
            // Cancelling the UAC prompt lands here (ERROR_CANCELLED), and is not a failure worth
            // alarming about.
            return ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 }
                ? ServiceResult.Cancelled
                : ServiceResult.Failed(ex.Message.Split('\n')[0]);
        }
    }

    /// <summary>
    /// The work itself, run by the elevated instance of this executable.
    ///
    /// <para>⚠️ Elevation keeps the user's identity, so the CurrentUser-scoped connection string is
    /// still readable here — which is the only moment it can be copied into a machine-scoped one.
    /// A service installed with no database configured would start and immediately fail.</para>
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static int RunInstall()
    {
        try
        {
            var connection = AppConfig.GetPostgresConnection();
            if (string.IsNullOrWhiteSpace(connection))
                return Fail("No PostgreSQL connection is configured. The service has nothing to connect to.");

            MachineConfig.Write(connection, AppConfig.GetGameLogDirs(), AppConfig.GetChatLogDirs());

            var exe = Environment.ProcessPath!;
            var create = Sc($"create {ServiceName} binPath= \"\\\"{exe}\\\" {AppRuntime.ServiceArgument}\" "
                          + $"start= auto obj= LocalSystem DisplayName= \"{DisplayName}\"");
            if (create != 0) return Fail($"sc create failed ({create}).");

            Sc($"description {ServiceName} \"Runs EVE Console's background processing: ESI polling, pricing, alarms and backups.\"");

            // Come back from a crash, but not from a deliberate exit. A version mismatch against the
            // database is a fatal, correct refusal to run; restarting it would loop.
            Sc($"failure {ServiceName} reset= 86400 actions= restart/15000/restart/60000//0");

            GrantStartStop();
            return 0;
        }
        catch (Exception ex) { return Fail(ex.Message); }
    }

    /// <summary>The elevated half of <see cref="Repoint"/>.</summary>
    [SupportedOSPlatform("windows")]
    public static int RunRepoint()
    {
        try
        {
            var connection = AppConfig.GetPostgresConnection();
            if (string.IsNullOrWhiteSpace(connection))
                return Fail("No PostgreSQL connection is configured. The service has nothing to connect to.");

            MachineConfig.Write(connection, AppConfig.GetGameLogDirs(), AppConfig.GetChatLogDirs());

            var exe = Environment.ProcessPath!;
            var configured = Sc($"config {ServiceName} "
                              + $"binPath= \"\\\"{exe}\\\" {AppRuntime.ServiceArgument}\"");
            if (configured != 0) return Fail($"sc config failed ({configured}).");

            // ⚠️ Restarted, because sc config changes what will be launched NEXT time. A running
            // service goes on being the old executable until it stops, so leaving it up would
            // report success while changing nothing anybody can observe.
            try
            {
                using var sc = new ServiceController(ServiceName);
                if (sc.Status != ServiceControllerStatus.Stopped)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                }
            }
            catch (Exception ex) { return Fail($"Repointed, but restarting it failed: {ex.Message}"); }

            return 0;
        }
        catch (Exception ex) { return Fail(ex.Message); }
    }

    [SupportedOSPlatform("windows")]
    public static int RunUninstall()
    {
        try
        {
            // Stopped first: sc delete on a running service marks it for deletion and leaves it
            // there until the process exits, which looks to the settings page like nothing happened.
            try
            {
                using var sc = new ServiceController(ServiceName);
                if (sc.Status != ServiceControllerStatus.Stopped)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                }
            }
            catch { /* not installed, or already stopping */ }

            Sc($"delete {ServiceName}");

            // The credential goes with it. Leaving a machine-scoped copy of a password behind after
            // the thing that needed it is gone would be the worst kind of tidy-up to skip.
            MachineConfig.Delete();
            return 0;
        }
        catch (Exception ex) { return Fail(ex.Message); }
    }

    /// <summary>
    /// Lets the logged-on user start and stop this service without elevation.
    ///
    /// <para>⚠️ Read-modify-write of the existing descriptor, never a wholesale replacement. A
    /// hand-written SDDL that omits the SYSTEM or Administrators entries produces a service nobody
    /// can control — including the installer that would have to undo it.</para>
    ///
    /// <para>Failure is non-fatal: the service is installed and works, and the settings page falls
    /// back to elevating for start and stop.</para>
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void GrantStartStop()
    {
        try
        {
            var current = ScOutput($"sdshow {ServiceName}").Trim();
            if (!current.StartsWith("D:", StringComparison.Ordinal)) return;

            // RP start, WP stop, CR user-defined control, for Interactive Users.
            const string ace = "(A;;RPWPCR;;;IU)";
            if (current.Contains(ace, StringComparison.Ordinal)) return;

            // Before the audit section if there is one, since S: must come last.
            var audit = current.IndexOf("S:", StringComparison.Ordinal);
            var updated = audit >= 0
                ? current[..audit] + ace + current[audit..]
                : current + ace;

            Sc($"sdset {ServiceName} \"{updated}\"");
        }
        catch { /* the service still works; start and stop will just ask for elevation */ }
    }

    // ── Unelevated half ───────────────────────────────────────────────────────

    [SupportedOSPlatform("windows")]
    public static ServiceResult StartService()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            if (sc.Status == ServiceControllerStatus.Running) return ServiceResult.Done;

            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            return ServiceResult.Done;
        }
        catch (Exception ex) { return StartStopFailure(ex); }
    }

    [SupportedOSPlatform("windows")]
    public static ServiceResult StopService()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            if (sc.Status == ServiceControllerStatus.Stopped) return ServiceResult.Done;

            sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            return ServiceResult.Done;
        }
        catch (Exception ex) { return StartStopFailure(ex); }
    }

    /// <summary>
    /// A start or stop that threw: refused, or failed for a reason of its own.
    ///
    /// <para>⚠️ Refused is told by the Win32 error, ERROR_ACCESS_DENIED (5), never by the words.
    /// ServiceController wraps it in an InvalidOperationException whose own message names the
    /// service rather than the reason — "denied" is only in the inner exception — and Windows
    /// translates both into the system's language.</para>
    /// </summary>
    private static ServiceResult StartStopFailure(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is System.ComponentModel.Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException)
                return new ServiceResult(ServiceOutcome.AccessDenied, ex.Message.Split('\n')[0]);

        return ServiceResult.Failed(ex.Message.Split('\n')[0]);
    }

    // ── sc.exe ────────────────────────────────────────────────────────────────

    // By full path: a bare "sc.exe" runs whatever comes first on PATH, and this one is started
    // to install and remove a service.
    private static string ScExe => Path.Combine(Environment.SystemDirectory, "sc.exe");

    private static int Sc(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo(ScExe, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.WaitForExit(TimeSpan.FromSeconds(60));
        return p.ExitCode;
    }

    private static string ScOutput(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo(ScExe, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(TimeSpan.FromSeconds(60));

        // sc sdshow prints a blank line then the descriptor; the caller wants the descriptor.
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     .FirstOrDefault(l => l.StartsWith("D:", StringComparison.Ordinal)) ?? "";
    }

    /// <summary>Where the elevated half writes what went wrong. Named in the settings page.</summary>
    public static string InstallLogPath => Path.Combine(MachineConfig.Folder, "service-install.log");

    private static int Fail(string message)
    {
        // ⚠️ A file, not AppErrorLogger. That one writes through the database, and this runs in a
        // separate elevated process that deliberately exits before building a container — the
        // failure being reported is quite often "there is no database to write to". A plain file
        // beside the service's own config is the one place that always works.
        try
        {
            Directory.CreateDirectory(MachineConfig.Folder);
            File.AppendAllText(InstallLogPath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
        }
        catch { /* nothing left to try */ }

        return 1;
    }
}
