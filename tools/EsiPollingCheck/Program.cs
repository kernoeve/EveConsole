using System.Diagnostics;
using System.Globalization;
using System.Net;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using ReactiveUI.Avalonia.Reactive;
using Avalonia.Threading;
using EveConsole;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;

// ─────────────────────────────────────────────────────────────────────────────
//  ESI polling check
//
//  Starts the REAL app on Avalonia's headless platform, on a throwaway data folder, with a made-up
//  ESI and EVE sign-in behind its HttpClients (tools/FakeEsi, put there through
//  App.ConfigureForChecks). Signs in three made-up pilots and their corporation the way Settings
//  does — a row with the refresh token, the token handed to the ESI client — and lets the app's own
//  polling run: its loops, its schedule, its token refreshes, its paging, its error handling.
//
//  Then checks what the database holds against what the fake served, area by area, and how the app
//  takes the answers ESI gives when things go wrong (Scenarios.cs):
//
//    · a 503, then the call again                    · a 403 for a scope the token lacks
//    · a 429 with Retry-After, honoured              · a 420, the error limit: every call held back
//    · a token refreshed, rotated and its scopes kept · a revoked token retired, never asked again
//    · a 304 for a repeat If-None-Match
//
//  ⚠️ No other network. Anything the fake has no route for goes on to a closed local proxy port and
//  fails at once, as in the UI check; the app's entries about that are counted, never failed.
//
//  One line per failure, then "ESI polling check: N check(s), M failure(s)." Exit code 0 when clean.
//
//  Usage: EsiPollingCheck [output folder for the data folder and logs, default %TEMP%/eveconsole-esipolling]
// ─────────────────────────────────────────────────────────────────────────────

var clock  = Stopwatch.StartNew();
var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "eveconsole-esipolling"));
Directory.CreateDirectory(outDir);

CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

// What Program.Main does first: start-up reads Velopack's locator.
Velopack.VelopackApp.Build().Run();

// ⚠️ SQLite, pinned, and a data folder of its own, emptied: nothing of a real install is read or written.
DbEngine.Pin(DbBackend.Sqlite);
var profile = Path.Combine(outDir, "profile");
if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
AppConfig.UseProfile(profile);
Languages.ApplyAtStartup([]);

// No network but the fake (see the header).
HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9");

var world = new FakeWorld();
var web   = FakeEsi.Create(world);
App.ConfigureForChecks = web.Install;

Console.WriteLine($"data folder  {AppConfig.AppDataDir}");

var exitCode = 2;

// A run that hangs must still end, with a failure, rather than hold CI until its own timeout.
var watchdog = new Thread(() =>
{
    Thread.Sleep(TimeSpan.FromMinutes(9));
    Console.WriteLine("FAIL [harness] the check was still running after 9 minutes; stopped");
    Console.WriteLine($"ESI polling check: {Check.Count} check(s), {Check.Failures.Count + 1} failure(s).");
    Console.Out.Flush();
    AppLauncher.ExitNow(3);
}) { IsBackground = true };
watchdog.Start();

async Task RunAsync()
{
    try
    {
        if (await StartAsync())
            await new Scenarios(world, web).RunAsync();
    }
    catch (Exception ex)
    {
        Check.Fail($"the check itself threw: {ex}");
    }
    Finish();
}

async Task<bool> StartAsync()
{
    Check.Where = "start-up";
    var until = DateTime.UtcNow.AddSeconds(150);
    while (!AppStartup.IsSettled || App.Services is null)
    {
        if (DateTime.UtcNow > until) { Check.Fail("the app did not finish starting within 150 s"); return false; }
        await Task.Delay(250);
    }
    Console.WriteLine($"started      {clock.Elapsed.TotalSeconds:0.0} s");
    return true;
}

void Finish()
{
    web.WriteLog(Path.Combine(outDir, "fake-esi-requests.txt"));
    Console.WriteLine($"time         {clock.Elapsed.TotalSeconds:0.0} s");
    Console.WriteLine($"ESI polling check: {Check.Count} check(s), {Check.Failures.Count} failure(s).");
    Console.Out.Flush();
    exitCode = Check.Failures.Count == 0 ? 0 : 1;

    // ⚠️ As in the UI check: off Windows the app's own shutdown ends the process with ExitNow() and
    // code 0, so the verdict would be lost — there the process ends here, with it. On Windows the
    // app's real shutdown runs, and the code is given once StartWithClassicDesktopLifetime returns.
    if (!OperatingSystem.IsWindows()
        || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime life)
    {
        AppLauncher.ExitNow(exitCode);
        return;
    }

    // A shutdown that hangs still ends with the verdict.
    new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(30)); AppLauncher.ExitNow(exitCode); }) { IsBackground = true }.Start();
    Dispatcher.UIThread.Post(() => life.Shutdown(exitCode));
}

try
{
    AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont()
        .UseReactiveUI(_ => { })
        .AfterSetup(builder => { _ = Task.Run(RunAsync); })
        .StartWithClassicDesktopLifetime([]);
}
catch (Exception ex)
{
    Console.WriteLine($"FAIL [harness] the app threw while starting: {ex}");
    Console.WriteLine($"ESI polling check: {Check.Count} check(s), {Check.Failures.Count + 1} failure(s).");
    Console.Out.Flush();
    AppLauncher.ExitNow(1);
}

AppLauncher.ExitNow(exitCode);

/// <summary>What has been checked, and what failed: one line per failure, a summary at the end.</summary>
static class Check
{
    private static int _count;
    public static int Count => Volatile.Read(ref _count);
    public static readonly List<string> Failures = [];

    /// <summary>The part of the run a failure line is filed under.</summary>
    public static string Where { get; set; } = "start-up";

    public static bool That(bool condition, string what)
    {
        Interlocked.Increment(ref _count);
        if (!condition) Fail(what);
        return condition;
    }

    public static bool Equal<T>(T expected, T actual, string what) =>
        That(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: expected '{expected}', got '{actual}'");

    public static void Fail(string what)
    {
        var line = $"FAIL [{Where}] {what}";
        lock (Failures) Failures.Add(line);
        Console.WriteLine(line);
    }

    public static void Note(string what) => Console.WriteLine($"     [{Where}] {what}");
}
