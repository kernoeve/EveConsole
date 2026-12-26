using System.Globalization;
using System.Net;
using System.Reflection;
using EveConsole;
using EveConsole.Data;
using EveConsole.Monitoring;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.Tools.ServicesCheck;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  Services check
//
//  The app's background services, run against a throwaway SQLite database and the app's own
//  service container (App.ConfigureServices), with nothing reaching the network but the made-up
//  web of tools/FakeEsi, and nothing read from this computer's own EVE folders:
//
//    · the game log and chat log importers over a made-up EVE logs folder: every kind of line in
//      every client language, a file followed as the client appends to it, a half-written line
//      left for later, a file cut short, channels kept only when named, the same message heard
//      by two pilots kept once, a history import and its estimate
//    · the settings file: every setting, the database password kept apart, logins moved out, a
//      damaged or held file read from its backup, and the data moved out of an install folder
//    · text in other people's formats: a long Slack post cut into parts that each stand whole,
//      an EVE mail body's markup and links, the item lists players paste
//    · the Game Log and Chat Log screens: rows shown, filtered, and filters changed mid-load
//    · Data Retention: each sweep either side of its window, the old rules carried over, the daily run
//    · order and sale labels: set, added, removed, one spelling, carried across a contract
//    · the blueprint data import from a made-up copy of its host: stored, refused, put back
//    · the NPC and player entity tools: histories, agents, stations, orders, LP stores, factions
//    · the search box: names in the game data, the database and EVE, and why EVE couldn't be asked
//    · contract prices: an item's and a blueprint copy's, from the contracts that count
//    · profit after what selling took: a sale's tax and broker fee, a contract's fees, Industry Opportunities
//    · skills and skill plans: what an item needs, a character since the last poll, a plan changed on two PCs
//    · the online services: what is sent and read held to the services' own description, the offer,
//      comments and shared documents, refusals, presence, what a shared layout leaves out
//    · the database file's upkeep on made-up SQLite files: what each table costs, a shrink, a
//      move, a damaged file found, set aside and restored from a backup, backups taken and pruned
//
//  One line per failure, then "Services check: N check(s), M failure(s)." Exit code 0 when clean.
//  SERVICESCHECK_TRACE=1 prints each step as it starts, SERVICESCHECK_ONLY=<part of a section's name> runs only those. Every name here is invented.
// ─────────────────────────────────────────────────────────────────────────────

CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
DbEngine.Pin(DbBackend.Sqlite);

var scratch = Path.Combine(Path.GetTempPath(), $"servicescheck-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
AppConfig.UseProfile(Path.Combine(scratch, "profile"));
SQLitePCL.Batteries_V2.Init();

// No network but the fake: anything without a route goes to a closed local port.
HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9");

// A made-up EVE logs folder in place of this computer's own.
MonitoringSettings.LogsFolderForChecks = Path.Combine(scratch, "EVE", "logs");

// A run that hangs must still end, with a failure, rather than hold CI until its own timeout.
var watchdog = new Thread(() =>
{
    Thread.Sleep(TimeSpan.FromMinutes(10));
    Console.WriteLine($"FAIL [{Checks.Step}] the check was still running after 10 minutes; stopped");
    Console.WriteLine($"Services check: {Checks.Count} check(s), {Checks.Failures.Count + 1} failure(s).");
    Console.Out.Flush();
    Environment.Exit(3);
}) { IsBackground = true };
watchdog.Start();

ServiceProvider? services = null;
try
{
    services = await World.StartAsync();
    var world = new World(services, scratch);

    await Section("game logs", () => GameLogChecks.RunAsync(world));
    await Section("chat logs", () => ChatLogChecks.RunAsync(world));
    await Section("settings file", () => { ConfigChecks.Run(world); return Task.CompletedTask; });
    await Section("text formats", TextChecks.RunAsync);
    await Section("log viewers", () => LogViewerChecks.RunAsync(world));
    await Section("database files", () => DatabaseFileChecks.RunAsync(world));
    await Section("data retention", () => RetentionChecks.RunAsync(world));
    await Section("order labels", () => OrderLabelChecks.RunAsync(world));
    await Section("blueprint data import", () => HoboChecks.RunAsync(world));
    await Section("entity browser", () => EntityBrowserChecks.RunAsync(world));
    await Section("search", () => SearchChecks.RunAsync(world));
    await Section("contract prices", () => ContractPricingChecks.RunAsync(world));
    await Section("assets", () => AssetChecks.RunAsync(world));
    await Section("selling fees", () => SellingFeesChecks.RunAsync(world));
    await Section("skill plans", () => SkillPlanChecks.RunAsync(world));
    await Section("online services", () => OnlineChecks.RunAsync(world));

    await Task.Delay(500);   // the error logger writes on a task of its own
    if (Environment.GetEnvironmentVariable("SERVICESCHECK_SHOW_LOG") == "1")
        foreach (var e in await world.ReadAsync(db => db.AppErrors.AsNoTracking().OrderBy(x => x.Id).ToListAsync()))
            Console.WriteLine($"  log  {e.Source} | {e.Context} | {e.Message}");
}
catch (Exception ex)
{
    Checks.Fail("the check itself", ex.ToString());
}
finally
{
    if (services is not null) await services.DisposeAsync();
    MonitoringSettings.LogsFolderForChecks = null;
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    try { Directory.Delete(scratch, recursive: true); }
    catch (IOException) { /* a file still held; the temp folder is cleaned eventually */ }
    catch (UnauthorizedAccessException) { /* the same */ }
}

foreach (var f in Checks.Failures) Console.WriteLine(f);
Console.WriteLine($"Services check: {Checks.Count} check(s), {Checks.Failures.Count} failure(s).");
return Checks.Failures.Count == 0 ? 0 : 1;

static async Task Section(string name, Func<Task> run)
{
    if (Environment.GetEnvironmentVariable("SERVICESCHECK_ONLY") is { Length: > 0 } only && !name.Contains(only, StringComparison.OrdinalIgnoreCase)) return;
    var before = Checks.Count;
    var failed = Checks.Failures.Count;
    var clock = System.Diagnostics.Stopwatch.StartNew();
    Checks.Step = name;
    try { await run(); }
    catch (Exception ex) { Checks.Fail($"{name}: threw", ex.ToString()); }
    Console.WriteLine($"  {name,-24} {Checks.Count - before,4} checks  {(Checks.Failures.Count == failed ? "ok" : $"{Checks.Failures.Count - failed} failure(s)"),-14} {clock.Elapsed.TotalSeconds,5:0.0} s");
}

namespace EveConsole.Tools.ServicesCheck
{
    /// <summary>The tally every section reports into.</summary>
    internal static class Checks
    {
        private static int _count;
        public static int Count => Volatile.Read(ref _count);
        public static readonly List<string> Failures = [];
        public static string Step { get; set; } = "start-up";

        private static readonly bool Trace = Environment.GetEnvironmentVariable("SERVICESCHECK_TRACE") == "1";

        public static bool Check(string name, bool ok, string detail = "")
        {
            Interlocked.Increment(ref _count);
            if (Trace) Console.WriteLine($"    {(ok ? "ok  " : "FAIL")} [{Step}] {name}{(ok || detail.Length == 0 ? "" : "  — " + detail)}");
            if (!ok) lock (Failures) Failures.Add($"  FAIL  [{Step}] {name}{(detail.Length > 0 ? "  — " + detail : "")}");
            return ok;
        }

        public static bool Equal<T>(string name, T expected, T actual) =>
            Check(name, EqualityComparer<T>.Default.Equals(expected, actual), $"expected '{expected}', got '{actual}'");

        public static bool Has(string name, string? text, string part) =>
            Check(name, text?.Contains(part, StringComparison.Ordinal) == true, $"expected it to contain '{part}', got '{Cut(text)}'");

        public static void Fail(string name, string detail) => Check(name, false, detail);

        private static string Cut(string? text) => text is null ? "(null)" : text.Length > 300 ? text[..300] + "…" : text;

        /// <summary>Waits for a condition the app reaches on its own, up to <paramref name="seconds"/>.</summary>
        public static async Task<bool> Until(Func<bool> condition, double seconds = 10)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                bool ok;
                try { ok = condition(); } catch { ok = false; }
                if (ok) return true;
                if (DateTime.UtcNow > until) return false;
                await Task.Delay(25);
            }
        }

        /// <summary>As <see cref="Until"/>, for a condition that reads the database.</summary>
        public static async Task<bool> UntilAsync(Func<Task<bool>> condition, double seconds = 10)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                bool ok;
                try { ok = await condition(); } catch { ok = false; }
                if (ok) return true;
                if (DateTime.UtcNow > until) return false;
                await Task.Delay(100);
            }
        }
    }

    /// <summary>The app's container over a scratch database, and a few helpers for the sections.</summary>
    internal sealed class World(ServiceProvider services, string scratch)
    {
        public ServiceProvider Services { get; } = services;
        public string Scratch { get; } = scratch;
        public T Get<T>() where T : notnull => Services.GetRequiredService<T>();
        public IDbContextFactory<AppDbContext> Db => Get<IDbContextFactory<AppDbContext>>();

        /// <summary>The made-up web behind every HttpClient: ESI, and whatever a section maps on it.</summary>
        public static FakeWeb Web { get; private set; } = null!;
        public static FakeWorld Fake { get; private set; } = null!;

        public static async Task<ServiceProvider> StartAsync()
        {
            // The schema as a fresh install builds it: the model, into an empty file.
            await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                             .UseSqlite($"Data Source={AppConfig.GetDbPath()};Pooling=False", AppDb.KeepCollectionParameter).Options))
                await db.Database.EnsureCreatedAsync();

            var collection = new ServiceCollection();
            App.AddServices(collection);
            Fake = new FakeWorld();
            Web = EveConsole.Tools.FakeEsi.FakeEsi.Create(Fake);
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

        /// <summary>Empties tables a section filled, so the next starts from nothing.</summary>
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
