using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using ReactiveUI.Avalonia.Reactive;
using Avalonia.Threading;
using EveConsole;
using EveConsole.Agent;
using EveConsole.Agent.Providers;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  Agent check
//
//  Starts the REAL app on Avalonia's headless platform, on a throwaway data folder, signed in to
//  the made-up ESI of tools/FakeEsi, with made-up language models behind the agent's providers:
//  Anthropic's Messages stream, OpenAI's Chat Completions stream and a local Ollama server, each
//  answered in its own wire format from a script (FakeLlm.cs). The providers keep a static
//  HttpClient of their own, outside the app's factory; it is pointed at the fake by reflection,
//  as tools/AgentStreamCheck does.
//
//  Then the agent is used the way a person uses it (Scenarios.cs): set up on its settings screen,
//  spoken to in its panel, made to call every tool it offers — each result read back from the
//  next request the app sends the model, and each effect looked for in the app (a tab opened, an
//  alarm row written, the standing instructions saved, a waypoint sent to ESI) — and made to fail
//  in each way a service fails: a 500, a refused key, a 429, a stream cut short or broken off by
//  an error event, a tool that throws, a tool that does not exist, a turn that runs out of steps.
//  A model that stops answering hands over to its fallback and comes back; a conversation model
//  hands data questions to a model of its own; the usage screen shows what all of it cost.
//
//  ⚠️ No network but the fake. Anything the fake has no route for goes to a closed local proxy
//  port (the app's own clients) or fails at once (the providers' clients); the real language
//  model services are never asked anything, and every key here is made up.
//
//  One line per failure, then "Agent check: N check(s), M failure(s)." Exit code 0 when clean.
//
//  Usage: AgentCheck [output folder for the data folder and logs, default %TEMP%/eveconsole-agentcheck]
// ─────────────────────────────────────────────────────────────────────────────

var clock  = Stopwatch.StartNew();
var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "eveconsole-agentcheck"));
Directory.CreateDirectory(outDir);
Ui.OutDir = outDir;

// English, whatever the machine's own language: the scenarios read text off the screen.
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
var llm   = new FakeLlm(web);
App.ConfigureForChecks = web.Install;

// The agent's own clients, made outside the app's factory: pointed at the fake.
foreach (var type in new[] { typeof(ClaudeProvider), typeof(OpenAiCompatibleProvider), typeof(PublishedRates) })
{
    var field = type.GetField("_http", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException($"{type.Name}._http not found: the seam this check depends on has moved.");
    field.SetValue(null, new HttpClient(new FakeLlm.Latency { InnerHandler = web.CreateHandler() }) { Timeout = TimeSpan.FromSeconds(60) });
}

Console.WriteLine($"data folder  {AppConfig.AppDataDir}");

var exitCode = 2;

// Minutes. The whole run takes two to three on a desktop; a run still going at this point is stuck.
const int Watchdog = 12;
var watchdog = new Thread(() =>
{
    Thread.Sleep(TimeSpan.FromMinutes(Watchdog));
    Console.WriteLine($"FAIL [harness] the check was still running after {Watchdog} minutes; stopped");
    Console.WriteLine($"Agent check: {Check.Count} check(s), {Check.Failures.Count + 1} failure(s).");
    Console.Out.Flush();
    AppLauncher.ExitNow(3);
}) { IsBackground = true };
watchdog.Start();

async void Run()
{
    try
    {
        if (await Start.UpAsync() && await Start.SignInAsync(world, web))
            await new Scenarios(world, web, llm).RunAsync();

        Check.Where = "end";
        await Ui.Settle(500);
        await AppLog.ExpectNoneAsync("the end of the run");
    }
    catch (Exception ex)
    {
        Check.Fail($"the check itself threw: {ex}");
    }
    Finish();
}

void Finish()
{
    web.WriteLog(Path.Combine(outDir, "fake-web-requests.txt"));
    llm.WriteLog(Path.Combine(outDir, "fake-llm-requests.txt"));
    if (AppLog.Tolerated.Count > 0)
    {
        Console.WriteLine("Logged by the app and not counted (no network here by design; stall timings; the made-up world's own faults):");
        foreach (var (what, n) in AppLog.Tolerated.OrderBy(p => p.Key)) Console.WriteLine($"  {n,5}  {what}");
    }
    Console.WriteLine($"time         {clock.Elapsed.TotalSeconds:0.0} s");
    Console.WriteLine($"Agent check: {Check.Count} check(s), {Check.Failures.Count} failure(s).");
    Console.Out.Flush();
    exitCode = Check.Failures.Count == 0 ? 0 : 1;

    // ⚠️ As in the UI check: off Windows the app's own shutdown ends the process with ExitNow() and
    // code 0, so the verdict would be lost — there the process ends here, with it. On Windows the
    // app's real shutdown runs, and the code is given once StartWithClassicDesktopLifetime returns.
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
        .UseReactiveUI(_ => { })
        .AfterSetup(_ => Dispatcher.UIThread.Post(Run))
        .StartWithClassicDesktopLifetime([]);
}
catch (Exception ex)
{
    Console.WriteLine($"FAIL [harness] the app threw while starting: {ex}");
    Console.WriteLine($"Agent check: {Check.Count} check(s), {Check.Failures.Count + 1} failure(s).");
    Console.Out.Flush();
    AppLauncher.ExitNow(1);
}

AppLauncher.ExitNow(exitCode);

/// <summary>Start-up: the app up, settled, the first run's windows out of the way, the pilots signed in.</summary>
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

        if (!await Ui.Expect(() => life.MainWindow is MainWindow { DataContext: MainWindowViewModel } && AppStartup.IsSettled,
                             "the main window did not open within 120 s", 120))
            return false;
        Ui.Main = (MainWindow)life.MainWindow!;
        Ui.Vm   = (MainWindowViewModel)Ui.Main.DataContext!;
        AppLog.Watch();
        await Ui.Settle(300);
        Ui.Main.Width = 1600; Ui.Main.Height = 1000;
        Console.WriteLine($"started      {clock.Elapsed.TotalSeconds:0.0} s");

        // A first run greets with the Welcome window, then opens Settings to add characters.
        if (await Ui.Until(() => Ui.Windows.OfType<WelcomeWindow>().Any(), 20))
        {
            var w = Ui.Windows.OfType<WelcomeWindow>().First();
            await Ui.Settle();
            await Ui.Click(Ui.Named<Avalonia.Controls.Button>(w, "OkButton"), "Welcome's OK");
            if (await Ui.Until(() => Ui.Windows.OfType<SettingsWindow>().Any(), 20))
            {
                await Ui.Settle(300);
                Ui.Windows.OfType<SettingsWindow>().First().Close();
                await Ui.Expect(() => !Ui.Windows.OfType<SettingsWindow>().Any(), "Settings did not close");
            }
        }
        await Ui.Settle(300);
        await AppLog.ExpectNoneAsync("start-up");
        return true;
    }

    /// <summary>
    /// The made-up pilots and corporation signed in as Settings does, the owner lists read again as a
    /// restart reads them, and the app's own polling left to fill what the agent's tools read: where
    /// each pilot is and in what, their assets, jobs and wallet.
    /// </summary>
    public static async Task<bool> SignInAsync(FakeWorld world, FakeWeb web)
    {
        Check.Where = "sign-in";
        var clock = Stopwatch.StartNew();
        await AppLog.MarkAsync();

        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            await FakeSeed.MapAsync(db);
            await FakeSeed.OwnersAsync(db, world);
        }
        FakeSeed.Register(Ui.Services.GetRequiredService<EveConsole.Api.EsiClient>(), world);

        AppLog.ByDesign.Add(("Pilot Charlie's revoked sign-in", e =>
            (e.Source == "EsiAuth" && e.Context.Contains(world.Charlie.CharacterName, StringComparison.Ordinal))
            || (e.Source == "EsiPollingService" && e.Context.EndsWith($":{FakeWorld.CharlieId}", StringComparison.Ordinal) && e.Message.Contains("401", StringComparison.Ordinal))));
        AppLog.ByDesign.Add(("medals the sign-ins have no scope for (403)", e =>
            e.Source == "EsiPollingService" && e.Context.Contains("medals", StringComparison.Ordinal) && e.Message.Contains("403", StringComparison.Ordinal)));

        var owners = Ui.Vm.CharacterVm;
        owners.Characters.Clear(); owners.CharacterListItems.Clear();
        owners.Corporations.Clear(); owners.CorpListItems.Clear();
        var load = typeof(CharacterViewModel).GetMethod("LoadFromDatabaseAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        if (!Check.That(load is not null, "CharacterViewModel.LoadFromDatabaseAsync is gone: say here how to read the owners again")) return false;
        await Ui.Wait((Task)load!.Invoke(owners, null)!, "reading the owners again");
        Console.WriteLine($"signed in    Pilot Alpha, Pilot Bravo, Pilot Charlie (revoked), {world.Corp.Name}");

        // What the tools read, polled by the app itself.
        var ready = await Ui.UntilAsync(async () =>
        {
            await using var db = await Ui.Db.CreateDbContextAsync();
            return await db.CharacterStatuses.AnyAsync(s => s.CharacterId == FakeWorld.AlphaId && s.Online && s.SolarSystemId != null && s.ShipTypeId != null)
            && await db.CharacterStatuses.AnyAsync(s => s.CharacterId == FakeWorld.BravoId)
            && await db.EsiAssets.AnyAsync(a => a.OwnerId == FakeWorld.AlphaId)
            && await db.EsiIndustryJobs.AnyAsync(j => j.OwnerId == FakeWorld.AlphaId)
            && await db.EsiWalletBalances.AnyAsync(b => b.OwnerId == FakeWorld.AlphaId)
            && await db.EsiSkills.AnyAsync(s => s.CharacterId == FakeWorld.AlphaId);
        }, 180);
        if (!Check.That(ready, "the polling did not fill the pilots' status, assets, jobs, wallet and skills within 180 s")) return false;
        Console.WriteLine($"polled       {clock.Elapsed.TotalSeconds:0.0} s");
        await Ui.Settle(300);
        await AppLog.ExpectNoneAsync("signing in");
        return true;
    }
}
