using Avalonia;
using Avalonia.Media;
using Avalonia.ReactiveUI;
using EveConsole.Hosting;
using EveConsole.Localization;
using EveConsole.Services;
using Velopack;

namespace EveConsole;

class Program
{
    /// <summary>Run the background work with no window. See <see cref="WorkerHost"/>.</summary>
    public const string HeadlessArgument = "--headless";

    /// <summary>
    /// Run under the Windows service control manager. Implies headless, and additionally sends the
    /// app to <see cref="MachineConfig"/> for its database — a service is LocalSystem and has never
    /// seen the profile the desktop app saves into.
    /// </summary>
    public const string ServiceArgument = "--service";

    /// <summary>
    /// What started the old notification-area process at logon. It now only takes that start
    /// away: the desktop app shows the icon itself (see <see cref="TrayIconController"/>).
    /// </summary>
    public const string TrayArgument = "--tray";

    /// <summary>
    /// <c>--profile &lt;name&gt;</c>: run against a data directory of this process's own — its own
    /// config, database, settings and caches — instead of the ordinary one. See
    /// <see cref="AppConfig.UseProfile"/>. The value may follow as the next argument or after an
    /// <c>=</c>, so both spellings an IDE's argument box invites are understood.
    /// </summary>
    public const string ProfileArgument = "--profile";

    // Avalonia requires this to remain synchronous — don't add async here
    [STAThread]
    public static void Main(string[] args)
    {
        // `dotnet ef` loads this program to read the model, and runs Main looking for a host once the
        // app has one. Adding a migration must never start EVE Console, or move anybody's data.
        if (Microsoft.EntityFrameworkCore.EF.IsDesignTime) return;

        // Must run first: handles Velopack install/update/uninstall hooks (these invoke the exe
        // with special args and exit before the UI starts).
        VelopackApp.Build().Run();

        // ⚠️ First of all, before a profile, a lock file or a setting is touched: the data moves
        // out of Velopack's install folder, whose installer and uninstaller delete everything in
        // it. Once, by the installed copy — see AppConfig.MoveDataOutOfInstallFolder.
        AppConfig.MoveDataOutOfInstallFolder();

        // ⚠️ Before anything asks where anything is. Every path in the app comes from
        // AppConfig.AppDataDir, and this is what moves it; a single read beforehand would be a
        // read against the ordinary directory, which is the one this switch exists to leave alone.
        if (ProfileFrom(args) is { } profile) AppConfig.UseProfile(profile);

        // The interface language, before anything reads a string — and after the profile, whose
        // config holds the choice. Fixed for the run; see Languages.
        Languages.ApplyAtStartup(args);

        // ⚠️ Before everything else, and it exits. This is the elevated copy of ourselves, asked to
        // do the one thing an ordinary token cannot: create or delete a service and write a
        // machine-scoped credential. It must not take the single-instance lock, build a container
        // or open a database — its whole job is a handful of sc.exe calls and a file.
        if (OperatingSystem.IsWindows())
        {
            if (args.Any(a => string.Equals(a, WindowsServiceControl.InstallArgument, StringComparison.OrdinalIgnoreCase)))
            {
                Environment.Exit(WindowsServiceControl.RunInstall());
                return;
            }

            if (args.Any(a => string.Equals(a, WindowsServiceControl.UninstallArgument, StringComparison.OrdinalIgnoreCase)))
            {
                Environment.Exit(WindowsServiceControl.RunUninstall());
                return;
            }

            if (args.Any(a => string.Equals(a, WindowsServiceControl.RepointArgument, StringComparison.OrdinalIgnoreCase)))
            {
                Environment.Exit(WindowsServiceControl.RunRepoint());
                return;
            }

            if (args.Any(a => string.Equals(a, WindowsServiceControl.AutoStartArgument, StringComparison.OrdinalIgnoreCase)))
            {
                Environment.Exit(WindowsServiceControl.RunSetStartType(automatic: true));
                return;
            }

            if (args.Any(a => string.Equals(a, WindowsServiceControl.ManualArgument, StringComparison.OrdinalIgnoreCase)))
            {
                Environment.Exit(WindowsServiceControl.RunSetStartType(automatic: false));
                return;
            }
        }

        // A tray process of its own is no more: the desktop app shows the icon itself. One still
        // started at logon by the old setting takes that setting away, and goes.
        if (args.Any(a => string.Equals(a, TrayArgument, StringComparison.OrdinalIgnoreCase)))
        {
            TrayIconController.RetireLogonTray();
            return;
        }

        var asService = args.Any(a => string.Equals(a, ServiceArgument, StringComparison.OrdinalIgnoreCase));
        var headless  = asService
                     || args.Any(a => string.Equals(a, HeadlessArgument, StringComparison.OrdinalIgnoreCase));

        if (asService)     AppRuntime.MarkService();
        else if (headless) AppRuntime.MarkHeadless();

        // One desktop app per user and profile, on either engine: a second launch brings the first
        // forward and exits. A worker beside it on PostgreSQL is still allowed: two clients of one
        // server, which is the arrangement the worker modes exist to serve.
        if (!SingleInstance.TryAcquire(args)) return;

        // One-time carry-forward from a pre-rename Eve Cortex install — must happen before any
        // config or database is read.
        AppConfig.MigrateLegacyDataIfNeeded();

        if (headless)
        {
            WorkerHost.BorrowConsole();
            Environment.Exit(WorkerHost.RunAsync().GetAwaiter().GetResult());
        }
        else
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

            // A backstop for the exits that do not pass through App's ShutdownRequested handler —
            // the version gate, the tray process, a lifetime shut down from somewhere else. Same
            // reason as there: off Windows, letting a fully started Avalonia process unwind races
            // its own D-Bus teardown, and the loser is an unhandled TaskCanceledException that
            // aborts the process with SIGABRT. See AppLauncher.ExitNow.
            if (!OperatingSystem.IsWindows()) AppLauncher.ExitNow();
        }
    }

    /// <summary>
    /// The value of <c>--profile</c>, however it was written: <c>--profile dev</c> or
    /// <c>--profile=dev</c>. Null when the switch is absent, or present with nothing after it —
    /// a bare switch is a mistake, and guessing a profile name would put the app somewhere
    /// nobody asked for.
    /// </summary>
    private static string? ProfileFrom(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith(ProfileArgument + "=", StringComparison.OrdinalIgnoreCase))
                return a[(ProfileArgument.Length + 1)..] is { Length: > 0 } v ? v : null;

            if (!string.Equals(a, ProfileArgument, StringComparison.OrdinalIgnoreCase)) continue;
            return i + 1 < args.Length && !args[i + 1].StartsWith('-') ? args[i + 1] : null;
        }
        return null;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .UseReactiveUI();

        // The interface language's own fonts, ahead of the system's pick, for every character
        // Inter lacks — all of Chinese, Japanese and Korean. None for a language Inter covers,
        // which leaves the fallback exactly as it was. See Languages.FontFallbacks.
        if (Languages.FontFallbacks() is { Count: > 0 } fallbacks)
            builder = builder.With(new FontManagerOptions { FontFallbacks = fallbacks });

        // The Graphics setting (#285). Automatic gives nothing here, which leaves Avalonia's own
        // choice exactly as it was. See GraphicsMode.
        if (OperatingSystem.IsWindows() && GraphicsMode.PlatformOptions() is { } win32)
            builder = builder.With(win32);

        return builder;
    }
}
