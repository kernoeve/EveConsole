using System.Globalization;
using System.Net;
using System.Reflection;
using EveConsole;
using EveConsole.Data;
using EveConsole.Services;
using EveConsole.Tools.AlarmCheck;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  Alarm check
//
//  Alarms and the scheduler, run against a throwaway SQLite database and the app's own service
//  container (App.ConfigureServices), with nothing reaching the network but the made-up ESI:
//
//    · every check an alarm can watch — an undock (where, in what, fit, fuel, ammunition), a ship
//      left adrift (its three stages, a reply, a stop, a jump landing), the game log (decloaks,
//      scrams, a fight told as one), store orders and offers, a market or contract price, a
//      planet's colony, a query of the capsuleer's own, a timer — fed made-up rows and asked what
//      matched, and what it says about it
//    · the evaluation loop: priming, news against what was already said, a cooldown that holds
//      matches back without losing them, one-shot alarms, active hours, a staged check firing
//      each stage once, a condition that throws
//    · EVERY action an alarm defines run for each firing, on the worker and on the client: the
//      alert row, the sound, the dialog, the voice, the agent; the placeholders; acknowledging
//    · the agent's manage_alarms tool and the export and import of alarms and tasks
//    · the Alarms screen: every check's form, an alarm made, opened, changed, exported, imported
//    · the scheduler: when a weekly, monthly, yearly or interval task is due, across months,
//      leap years and the PC's own time zone and its daylight-saving changes, a missed run after
//      the PC slept, and a task run through the service on a clock of the check's own
//    · the Scheduler screen: tasks opened, edited, refused, saved, run now, previewed, exported,
//      imported and deleted, and the calendar opening one
//
//  One line per failure, then "Alarm check: N check(s), M failure(s)." Exit code 0 when clean.
//  Every name here is invented.
// ─────────────────────────────────────────────────────────────────────────────

CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
DbEngine.Pin(DbBackend.Sqlite);

var scratch = Path.Combine(Path.GetTempPath(), $"alarmcheck-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
AppConfig.UseProfile(scratch);
SQLitePCL.Batteries_V2.Init();

// No network but the fake: anything without a route goes to a closed local port.
HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9");

ServiceProvider? services = null;
try
{
    services = await World.StartAsync();
    var world = new World(services);

    await ConditionChecks.RunAsync(world);
    await RunnerChecks.RunAsync(world);
    await ServiceChecks.RunAsync(world);
    await ScreenChecks.RunAsync(world);
    await ScheduleChecks.RunAsync(world);
    await SchedulerScreenChecks.RunAsync(world);

    // What the app logged along the way: each one a scenario's own doing, or a fault to look at.
    await Task.Delay(500);   // the logger writes on a task of its own
    foreach (var e in await world.ReadAsync(db => db.AppErrors.AsNoTracking().OrderBy(x => x.Id).ToListAsync()))
        if (Environment.GetEnvironmentVariable("ALARMCHECK_SHOW_LOG") == "1") Console.WriteLine($"  log  {e.Source} | {e.Context} | {e.Message}");
}
catch (Exception ex)
{
    Checks.Fail("the check itself", ex.ToString());
}
finally
{
    if (services is not null) await services.DisposeAsync();
    SchedulerService.ClockForChecks = null;
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    try { Directory.Delete(scratch, recursive: true); }
    catch (IOException) { /* a file still held; the temp folder is cleaned eventually */ }
    catch (UnauthorizedAccessException) { /* the same */ }
}

Console.WriteLine($"Alarm check: {Checks.Count} check(s), {Checks.Failures.Count} failure(s).");
foreach (var f in Checks.Failures) Console.WriteLine(f);
return Checks.Failures.Count == 0 ? 0 : 1;

namespace EveConsole.Tools.AlarmCheck
{
    /// <summary>The tally every section reports into.</summary>
    internal static class Checks
    {
        public static int Count;
        public static readonly List<string> Failures = [];

        public static void Check(string name, bool ok, string detail = "")
        {
            Count++;
            if (!ok) Failures.Add($"  FAIL  {name}{(detail.Length > 0 ? "  — " + detail : "")}");
        }

        public static void Fail(string name, string detail) => Check(name, false, detail);
    }

    /// <summary>The app's container over a scratch database, and a few helpers for the scenarios.</summary>
    internal sealed class World(ServiceProvider services)
    {
        public ServiceProvider Services { get; } = services;
        public T Get<T>() where T : notnull => Services.GetRequiredService<T>();
        public IDbContextFactory<AppDbContext> Db => Get<IDbContextFactory<AppDbContext>>();

        /// <summary>The made-up web behind every HttpClient: ESI, and whatever a scenario maps on it.</summary>
        public static FakeWeb Web { get; private set; } = null!;

        public static async Task<ServiceProvider> StartAsync()
        {
            // The schema as a fresh install builds it: the model, into an empty file.
            await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                             .UseSqlite($"Data Source={AppConfig.GetDbPath()};Pooling=False", AppDb.KeepCollectionParameter).Options))
                await db.Database.EnsureCreatedAsync();

            var collection = new ServiceCollection();
            typeof(App).GetMethod("ConfigureServices", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [collection]);
            Web = EveConsole.Tools.FakeEsi.FakeEsi.Create(new FakeWorld());
            Web.Install(collection);
            var provider = collection.BuildServiceProvider();
            await provider.GetRequiredService<AppPreferencesService>().LoadAsync();
            return provider;
        }

        public async Task WithAsync(Action<AppDbContext> seed)
        {
            await using var db = await Db.CreateDbContextAsync();
            seed(db);
            await db.SaveChangesAsync();
        }

        public async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
        {
            await using var db = await Db.CreateDbContextAsync();
            return await read(db);
        }

        /// <summary>Empties tables a scenario filled, so the next starts from nothing.</summary>
        public async Task ClearAsync(params string[] tables)
        {
            await using var db = await Db.CreateDbContextAsync();
            foreach (var t in tables)
#pragma warning disable EF1002 // table names are the check's own constants
                await db.Database.ExecuteSqlRawAsync($"DELETE FROM \"{t}\"");
#pragma warning restore EF1002
        }
    }
}
