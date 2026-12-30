using System.Diagnostics;
using System.Globalization;
using System.Net;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Logging;
using ReactiveUI.Avalonia.Reactive;
using Avalonia.Threading;
using EveConsole;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;

// ─────────────────────────────────────────────────────────────────────────────
//  UI check
//
//  Starts the REAL app on Avalonia's headless platform, on a throwaway data folder as a first run
//  finds it, and drives it the way a person would: through its view models and the controls drawn
//  for them. Four parts:
//
//    1. A sweep of every tool (Sweep.cs): each one opened, its view found in the window with its
//       view model behind it, nothing in the app's error log, nothing unhandled, a picture saved.
//       The broad net: it runs every tool's view and view-model start-up on an empty database.
//    2. Scenarios (Scenarios.cs): data seeded through the app's own database factory, made up for
//       the purpose, and screens used for real: searched, selected, sorted, added to.
//    3. Signing in (OnData.cs): the made-up pilots and corporation of tools/FakeEsi signed in as
//       Settings does, and the app's own polling left to fill the database from the fake ESI
//       until every endpoint has answered once.
//    4. The use pass (Use.cs): every tool again, on that data, USED: rows checked against what the
//       fake served, grids sorted both ways, rows selected, inner tabs shown, filters typed,
//       options toggled, per-item pages opened (Exercise.cs drives the controls of a view).
//    5. The chat pass (Chat.cs): the voice and chat screens used against a made-up voice server
//       on this machine, over made-up sound devices (tools/FakeVoice).
//
//  ⚠️ No network but the fake. tools/FakeEsi answers ESI and the EVE sign-in in process, behind
//  the app's HttpClients (App.ConfigureForChecks); HttpClient's default proxy is pointed at a
//  closed local port before anything starts, so every other web request the app makes (the SDE
//  download a first run begins, pictures, the update check) fails at once and the same way on
//  every machine. Entries the app logs about that are reported, never counted as failures
//  (AppLog.IsNetwork).
//
//  One line per failure, then "UI check: N check(s), M failure(s)." Exit code 0 when clean.
//
//  Usage: UiCheck [output folder for pictures and logs, default %TEMP%/eveconsole-uicheck]
// ─────────────────────────────────────────────────────────────────────────────

var clock  = Stopwatch.StartNew();
var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "eveconsole-uicheck"));
Directory.CreateDirectory(outDir);
foreach (var old in Directory.GetFiles(outDir, "*.png")) File.Delete(old);
Ui.OutDir = outDir;
EveConsole.Services.Online.SiteIcons.Fetch = (_, _, _) => Task.FromResult<byte[]?>(null);   // Goes past the made-up web.

// English, whatever the machine's own language: the scenarios read text off the screen.
CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

// What Program.Main does first: start-up reads Velopack's locator.
Velopack.VelopackApp.Build().Run();

// ⚠️ SQLite, pinned, and a data folder of its own, emptied: nothing of a real install is read or
// written, and an EVECONSOLE_DB_CONNECTION in the environment can't send this at a server.
DbEngine.Pin(DbBackend.Sqlite);
var profile = Path.Combine(outDir, "profile");
if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
AppConfig.UseProfile(profile);
// UICHECK_LANGUAGE=de shows the app in another language, to see whether its words fit; CI never sets it. The checks that
// read a text off the screen fail in it, cut.tsv is what it is for.
if (Environment.GetEnvironmentVariable("UICHECK_LANGUAGE") is { Length: > 0 } language) Languages.Choose(language);
Languages.ApplyAtStartup([]);

// No network but the fake (see the header).
HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9");
OnData.World = new FakeWorld();
OnData.AddNotifications(OnData.World);
OnData.Web   = FakeEsi.Create(OnData.World);
App.ConfigureForChecks = OnData.Web.Install;
// The news feed, made up: the Overview reads it and turns it from HTML into text (Use.Overview.cs).
NewsService.FeedForChecks = _ => Task.FromResult(Use.HarnessNewsFeed());

// Made-up sound devices under the app, for the chat pass (Chat.cs): never a real microphone or speaker.
Chat.InstallSoundCard();

Console.WriteLine($"data folder  {AppConfig.AppDataDir}");
Console.WriteLine($"pictures     {outDir}");

var avaloniaLog = new AvaloniaLog();
var exitCode    = 2;

// Minutes. The sweep, the scenarios and the use pass on data take about eight minutes on a fast
// desktop under the coverage collector, and a CI runner may take twice that; a run still going
// at this point is stuck.
const int Watchdog = 25;

// A run that hangs must still end, with a failure, rather than hold CI until its own timeout.
var watchdog = new Thread(() =>
{
    Thread.Sleep(TimeSpan.FromMinutes(Watchdog));
    Console.WriteLine($"FAIL [harness] the check was still running after {Watchdog} minutes; stopped");
    Console.WriteLine($"UI check: {Check.Count} check(s), {Check.Failures.Count + 1} failure(s).");
    Console.Out.Flush();
    AppLauncher.ExitNow(3);
}) { IsBackground = true };
watchdog.Start();

async void Run()
{
    try
    {
        if (await Start.UpAsync())
        {
            // UICHECK_THEME=light takes the pictures in another theme; CI never sets it.
            if (Environment.GetEnvironmentVariable("UICHECK_THEME") is { Length: > 0 } theme) EveConsole.Services.ThemeService.Apply(theme);
            // UICHECK_USE_ONLY=1 skips straight to the use pass, and UICHECK_CHAT_ONLY=1 to the chat
            // pass, for working on them; CI sets neither.
            // UICHECK_SCENARIO=<name> runs that scenario alone.
            // UICHECK_PART=1/3 .. 3/3 runs a third of it all: CI runs the three side by side (see Part).
            var chatOnly = Environment.GetEnvironmentVariable("UICHECK_CHAT_ONLY") == "1";
            var oneScenario = Environment.GetEnvironmentVariable("UICHECK_SCENARIO") is { Length: > 0 };
            if (oneScenario) await Scenarios.RunAsync();
            else if (Part.Of > 1)
            {
                if (Part.IsFirst)
                {
                    await Sweep.RunAsync();
                    await Scenarios.RunAsync();
                    await Chat.RunAsync();
                }
                else if (await OnData.SignInAsync())
                    await Use.RunAsync();
            }
            else
            {
                if (!chatOnly && Environment.GetEnvironmentVariable("UICHECK_USE_ONLY") != "1")
                {
                    await Sweep.RunAsync();
                    await Scenarios.RunAsync();
                }
                if (!chatOnly && await OnData.SignInAsync())
                    await Use.RunAsync();
                await Chat.RunAsync();
            }

            Check.Where = "end";
            await Ui.Settle(500);
            await AppLog.ExpectNoneAsync("the end of the run");
        }
    }
    catch (Exception ex)
    {
        Check.Fail($"the check itself threw: {ex}");
    }
    Finish();
}

void Finish()
{
    OnData.Web.WriteLog(Path.Combine(outDir, "fake-esi-requests.txt"));
    File.WriteAllLines(Path.Combine(outDir, "avalonia-log.txt"), avaloniaLog.Lines);
    Console.WriteLine();
    Console.WriteLine($"Avalonia warnings/errors (binding and other): {avaloniaLog.Lines.Count}, in avalonia-log.txt");
    foreach (var (step, n) in avaloniaLog.PerStep.OrderByDescending(p => p.Value).Take(12))
        Console.WriteLine($"  {n,5}  {step}");
    if (AppLog.Tolerated.Count > 0)
    {
        Console.WriteLine("Logged by the app and not counted (no network here by design; stall timings; the made-up world's own faults):");
        foreach (var (what, n) in AppLog.Tolerated.OrderBy(p => p.Key)) Console.WriteLine($"  {n,5}  {what}");
    }
    Console.WriteLine($"time         {clock.Elapsed.TotalSeconds:0.0} s");
    CutText.Report();
    Console.WriteLine($"UI check: {Check.Count} check(s), {Check.Failures.Count} failure(s).");
    Console.Out.Flush();
    exitCode = Check.Failures.Count == 0 ? 0 : 1;

    // ⚠️ Off Windows the app's own shutdown ends the process with ExitNow() and code 0, so the
    // verdict would be lost: there the process ends here, with it. On Windows the app's real
    // shutdown runs, and the code is given once StartWithClassicDesktopLifetime returns below.
    if (!OperatingSystem.IsWindows() || Ui.Life is null) AppLauncher.ExitNow(exitCode);

    // A shutdown that hangs still ends with the verdict.
    new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(30)); AppLauncher.ExitNow(exitCode); }) { IsBackground = true }.Start();
    Ui.Life!.Shutdown(exitCode);
}

try
{
    AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont()
        .With(new Avalonia.Media.FontManagerOptions { FontFallbacks = UiFonts.Fallbacks() })   // as Program.Main does
        .UseReactiveUI(_ => { })
        .AfterSetup(_ =>
        {
            Logger.Sink = avaloniaLog;
            Dispatcher.UIThread.Post(Run);
        })
        .StartWithClassicDesktopLifetime([]);
}
catch (Exception ex)
{
    Console.WriteLine($"FAIL [harness] the app threw while starting: {ex}");
    Console.WriteLine($"UI check: {Check.Count} check(s), {Check.Failures.Count + 1} failure(s).");
    Console.Out.Flush();
    AppLauncher.ExitNow(1);
}

AppLauncher.ExitNow(exitCode);

/// <summary>
/// Which part of the check this run is, of UICHECK_PART's "1/3". The first is the sweep, the scenarios and the chat pass;
/// the others share the tools of the use pass between them. All of it with none given.
/// </summary>
static class Part
{
    public static int Number { get; } = Read(0);
    public static int Of     { get; } = Read(1);
    public static bool IsFirst => Number == 1;

    /// <summary>Whether the use pass's n-th tool, counted from 0, is this run's to do.</summary>
    public static bool Has(int n) => Of < 2 || n % (Of - 1) == Number - 2;

    /// <summary>What belongs to no tool goes with the last part.</summary>
    public static bool IsLast => Number == Of;

    private static int Read(int which)
    {
        if (Environment.GetEnvironmentVariable("UICHECK_PART") is not { Length: > 0 } given) return 1;
        var parts = given.Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var n) || !int.TryParse(parts[1], out var of) || n < 1 || of < 2 || n > of)
            throw new ArgumentException($"UICHECK_PART is \"{given}\", not a part such as 1/3");
        return which == 0 ? n : of;
    }
}

/// <summary>Start-up: the app up, settled, and the first run's windows out of the way.</summary>
static class Start
{
    public static async Task<bool> UpAsync()
    {
        Check.Where = "start-up";
        var clock = Stopwatch.StartNew();

        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime life)
        {
            Check.Fail("no desktop lifetime");
            return false;
        }
        Ui.Life = life;

        // The main window up with its view model, and the app saying it has started.
        if (!await Ui.Expect(() => life.MainWindow is MainWindow { DataContext: MainWindowViewModel } && AppStartup.IsSettled,
                             "the main window did not open within 120 s", 120))
            return false;
        Ui.Main = (MainWindow)life.MainWindow!;
        Ui.Vm   = (MainWindowViewModel)Ui.Main.DataContext!;
        AppLog.Watch();
        Ui.WatchPopups();
        await Ui.Settle(300);
        Console.WriteLine($"started      {clock.Elapsed.TotalSeconds:0.0} s");

        // Screens are made when first opened: a start makes only what the Overview shows of them.
        var made = Ui.Vm.Made<object>().Select(s => s.GetType().Name).Distinct().Order().ToList();
        Check.That(made.All(n => n is nameof(SaleListingViewModel) or nameof(IncomeExpenseViewModel) or nameof(WorklistViewModel)),
                   $"starting made screens nobody opened: {string.Join(", ", made)}");
        Console.WriteLine($"made         {(made.Count == 0 ? "no screens" : string.Join(", ", made))}");

        // A size of its own for every picture.
        Ui.Main.Width = 1600; Ui.Main.Height = 1000;

        // A first run greets with the Welcome window, then opens Settings to add characters.
        var welcome = await Ui.Until(() => Ui.Windows.OfType<WelcomeWindow>().Any(), 20);
        if (Check.That(welcome, "a first run showed no Welcome window"))
        {
            var w = Ui.Windows.OfType<WelcomeWindow>().First();
            await Ui.Settle();
            Ui.Shot(w, "00-welcome");
            await Ui.Click(Ui.Named<Avalonia.Controls.Button>(w, "OkButton"), "Welcome's OK");
            await Ui.Expect(() => !Ui.Windows.OfType<WelcomeWindow>().Any(), "Welcome did not close on OK");

            if (await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(), "Settings did not open after the Welcome", 20))
            {
                var s = Ui.Windows.OfType<SettingsWindow>().First();
                await Ui.Settle(300);
                Ui.Shot(s, "00-first-run-settings");
                s.Close();
                await Ui.Expect(() => !Ui.Windows.OfType<SettingsWindow>().Any(), "Settings did not close");
            }
            await OnlineOfferAsync();
        }

        await Ui.Settle(300);
        Ui.Shot(Ui.Main, "01-main");
        await AppLog.ExpectNoneAsync("start-up");
        Console.WriteLine($"first run    {clock.Elapsed.TotalSeconds:0.0} s");
        return true;
    }

    /// <summary>Once Settings is closed, a first run asks about the online services: a yes opens Settings
    /// where they are, and a no is kept (see also tools/ServicesCheck).</summary>
    private static async Task OnlineOfferAsync()
    {
        if (!await Ui.Expect(() => Ui.Windows.OfType<OnlineOfferDialog>().Any(), "the online services were not offered after Settings", 10)) return;
        var offer = Ui.Windows.OfType<OnlineOfferDialog>().First();
        await Ui.Settle(200);
        Ui.Shot(offer, "00-online-offer");
        await Ui.Click(Ui.Named<Avalonia.Controls.Button>(offer, "YesButton"), "the offer's yes");
        if (!await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(), "a yes to the online services did not open Settings", 10)) return;
        var settings = Ui.Windows.OfType<SettingsWindow>().First();
        await Ui.Settle(200);
        Check.That(Ui.Find<Avalonia.Controls.TabItem>(settings, t => t.IsSelected && t.Header as string == EveConsole.Localization.SettingsText.TabOnlineServices) is not null,
                   "a yes to the online services did not open Settings on their tab");
        Ui.Shot(settings, "00-online-settings");
        settings.Close();
        await Ui.Expect(() => !Ui.Windows.OfType<SettingsWindow>().Any(), "Settings did not close after the offer");

        var no = new OnlineOfferDialog();
        var answer = no.ShowDialog<bool?>(Ui.Main);
        await Ui.Click(Ui.Named<Avalonia.Controls.Button>(no, "NoButton"), "the offer's no");
        await Ui.Wait(answer, "the offer closing");
        Check.Equal((bool?)false, answer.IsCompletedSuccessfully ? answer.Result : null, "the offer's no");
    }
}
