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
//  SDE import check
//
//  Starts the REAL app on Avalonia's headless platform, on a throwaway data folder, in German, with
//  a made-up SDE served where the app downloads it (tools/FakeEsi's made-up web, put behind its
//  HttpClients through App.ConfigureForChecks) — and runs the app's own SDE import, end to end,
//  against SQLite: from the Settings screen's "Update SDE", the way a click does, and from the
//  import service directly where the check needs to step in part-way.
//
//  Then checks what it did (Scenarios.cs):
//
//    · a first import: every table's rows, values from every stage, the names in other languages
//      (SdeNames) and the descriptions (SdeTexts), the station names it builds, what the rest of the
//      SDE became (SdeCompleteness), the screen's result
//    · a second import over the first: the same rows; a newer build recorded
//    · an archive missing required files: refused, naming them, nothing touched
//    · a malformed file part-way, and a cancel part-way: the previous SDE put back exactly, and the
//      next import goes through
//    · an import that would empty a table: refused by the verification, rolled back
//    · a write that meets SQLite's write lock held elsewhere: it waits, says so, and goes through
//    · an update that applies itself: not offered while the setting is on, imported by the pass that looks for
//      it, not downloaded over and over when it fails, refilled after an upgrade whatever the setting; and
//      one import at a time, with the screen saying that another is running
//    · the old nested SDE (fsd/, bsd/, a folder per region, constellation and system)
//
//  ⚠️ No other network. Anything the fake has no route for goes on to a closed local proxy port and
//  fails at once.
//
//  One line per failure, then "SDE import check: N check(s), M failure(s)." Exit code 0 when clean.
//
//  Usage: SdeImportCheck [output folder for the data folder and logs, default %TEMP%/eveconsole-sdeimport]
// ─────────────────────────────────────────────────────────────────────────────

var clock  = Stopwatch.StartNew();
var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "eveconsole-sdeimport"));
Directory.CreateDirectory(outDir);

// The import downloads to the temp folder, under one fixed name: a folder of this run's own, so a
// real install's import on the same machine is never written over.
var temp = Path.Combine(outDir, "temp");
Directory.CreateDirectory(temp);
Environment.SetEnvironmentVariable("TMP", temp);
Environment.SetEnvironmentVariable("TEMP", temp);
Environment.SetEnvironmentVariable("TMPDIR", temp);

// ⚠️ German: names and descriptions in another language than English are what SdeNames and
// SdeTexts exist for, and in English they never touch the database.
var german = CultureInfo.GetCultureInfo("de-DE");
CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = german;
CultureInfo.DefaultThreadCurrentCulture = german;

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

var served = new Served();
var web    = new FakeWeb(new FakeSso());
served.Install(web);
App.ConfigureForChecks = web.Install;

Console.WriteLine($"data folder  {AppConfig.AppDataDir}");

var exitCode = 2;

// A run that hangs must still end, with a failure, rather than hold CI until its own timeout.
var watchdog = new Thread(() =>
{
    Thread.Sleep(TimeSpan.FromMinutes(9));
    Console.WriteLine("FAIL [harness] the check was still running after 9 minutes; stopped");
    Console.WriteLine($"SDE import check: {Check.Count} check(s), {Check.Failures.Count + 1} failure(s).");
    Console.Out.Flush();
    AppLauncher.ExitNow(3);
}) { IsBackground = true };
watchdog.Start();

async Task RunAsync()
{
    try
    {
        if (await StartAsync())
            await new Scenarios(served, web).RunAsync();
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
    web.WriteLog(Path.Combine(outDir, "fake-web-requests.txt"));
    Console.WriteLine($"time         {clock.Elapsed.TotalSeconds:0.0} s");
    Console.WriteLine($"SDE import check: {Check.Count} check(s), {Check.Failures.Count} failure(s).");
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
    Console.WriteLine($"SDE import check: {Check.Count} check(s), {Check.Failures.Count + 1} failure(s).");
    Console.Out.Flush();
    AppLauncher.ExitNow(1);
}

AppLauncher.ExitNow(exitCode);

/// <summary>What the made-up developers' site serves: the SDE archive and the build it is.</summary>
sealed class Served
{
    public const string Host = "developers.eveonline.com";

    /// <summary>False: both answer 503, as a site that is down.</summary>
    public volatile bool Up;
    public volatile byte[] Zip = [];
    public volatile int Build = FakeSde.Build;
    public DateTimeOffset Released { get; set; } = new(2026, 11, 30, 11, 0, 0, TimeSpan.Zero);

    /// <summary>ESI's English names for the NPC stations; one left out is one ESI did not give.</summary>
    public volatile Dictionary<long, string> StationNames = FakeSde.StationNames();

    public void Install(FakeWeb web)
    {
        web.Map(Host, HttpMethod.Get, "static-data/eve-online-static-data-latest-yaml.zip", _ =>
            Up ? FakeResponse.File(Zip, "application/zip") : FakeResponse.Text("down for a test", status: 503));

        web.Map(Host, HttpMethod.Get, "static-data/tranquility/latest.jsonl", _ =>
            Up ? FakeResponse.Text(string.Create(CultureInfo.InvariantCulture,
                     $"{{\"_key\":\"sde\",\"buildNumber\":{Build},\"releaseDate\":\"{Released:yyyy-MM-ddTHH:mm:ssZ}\"}}\n"),
                     "application/jsonl")
               : FakeResponse.Text("down for a test", status: 503));

        // The stations' English names, which the SDE leaves to ESI.
        web.EsiPost("universe/names", FakeAuth.None, null, c =>
        {
            var ids   = System.Text.Json.JsonSerializer.Deserialize<List<long>>(c.Body) ?? [];
            var names = StationNames;
            return FakeResponse.Json(ids.Where(names.ContainsKey)
                .Select(id => new { id, name = names[id], category = "station" }).ToList(), 0);
        });
    }
}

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
