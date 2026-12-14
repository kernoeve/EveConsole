using System.Globalization;
using System.Net;
using System.Reflection;
using EveConsole;
using EveConsole.Data;
using EveConsole.Services;
using EveConsole.Tools.MapCheck;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  Map check
//
//  The map tools and the corporation's structures, run against a throwaway SQLite database and the
//  app's own service container (App.ConfigureServices), on a made-up cluster whose distances can
//  be worked by hand (see Seed):
//
//    · the jump planner: ships with a drive, routes by range and skills, fuel, stops restricted
//      to stations, citadels or Keepstars, the places no drive may go, alternatives, range
//    · gate routes: shortest, safer, less secure, avoided systems, jump bridges by who holds the
//      start, a tie going to the gates, the autopilot's waypoints
//    · jump bridges: names read, gates paired, zones from the capital, added by hand and imported
//    · the universe map: search, regions, the graphs, badges and the overlays' counts
//    · corporation structures: fit, fuel and burn, towers and skyhooks, the fit each type should
//      carry, and the alerts raised from them (fuel, fit, ammunition, attacks)
//    · zKillboard and R2Z2 as intel reads them: kill lists, pages, statistics, dumps, the stream,
//      and the pause after a refusal
//
//  One line per failure, then "Map check: N check(s), M failure(s)." Exit code 0 when clean.
//  Every name here is invented.
// ─────────────────────────────────────────────────────────────────────────────

CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
DbEngine.Pin(DbBackend.Sqlite);

var scratch = Path.Combine(Path.GetTempPath(), $"mapcheck-{Guid.NewGuid():N}");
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

    await world.WithAsync(Seed.Universe);
    await MapChecks.RunAsync(world);
    await PlannerChecks.RunAsync(world);
    await StructureChecks.RunAsync(world);
    await ZkbChecks.RunAsync(world);
    await ZkbServiceChecks.RunAsync(world);

    // The route planner and jump range tabs, on a UI thread of their own.
    await TabChecks.SeedAsync(world);
    var universe = new UniverseMapService(world.Db);
    var router   = new RoutePlannerService(world.Db, world.Get<SystemGraph>(), MapChecks.Bridges(withSov: true));
    var planner  = world.Get<JumpPlannerService>();
    var stats    = world.Get<MapStatsService>();
    var prefs    = world.Get<AppPreferencesService>();

    // The rest of the map tool, Corp Structures and the Structure Browser: seeded and resolved here.
    await MapToolChecks.SeedAsync(world);
    var parts = MapToolChecks.Resolve(world);
    await ScreenChecks.SeedAsync(world);
    var screens = ScreenChecks.Resolve(world);
    await TradeChecks.SeedAsync(world);
    using (var session = Avalonia.Headless.HeadlessUnitTestSession.StartNew(typeof(Headless)))
    {
        // A run that throws on the UI thread is reported, not left waiting; one that hangs ends.
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await session.Dispatch(async () =>
        {
            EveConsole.ViewModels.MapToolViewModel? tool = null;
            try
            {
                tool = new EveConsole.ViewModels.MapToolViewModel(universe, stats, prefs,
                    () => throw new InvalidOperationException("no system pages in this check"), live: null,
                    routes: router, jumpPlanner: new EveConsole.ViewModels.JumpPlannerViewModel(planner), db: world.Db);
                await TabChecks.RunAsync(world, tool, router, planner);
            }
            catch (Exception ex) { Checks.Fail("the tab checks", ex.ToString()); }
            finally { tool?.Dispose(); }
            return 0;
        }, limit.Token);

        using var screensLimit = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        await session.Dispatch(async () =>
        {
            try { await MapToolChecks.RunAsync(parts); }
            catch (Exception ex) { Checks.Fail("the map tool checks", ex.ToString()); }
            try { await ScreenChecks.RunAsync(screens); }
            catch (Exception ex) { Checks.Fail("the structure screens", ex.ToString()); }
            try { await TradeChecks.RunAsync(); }
            catch (Exception ex) { Checks.Fail("trade opportunities", ex.ToString()); }
            return 0;
        }, screensLimit.Token);
    }

    // What the app logged along the way: each one a scenario's own doing, or a fault to look at.
    await Task.Delay(500);   // the logger writes on a task of its own
    foreach (var e in await world.ReadAsync(db => db.AppErrors.AsNoTracking().OrderBy(x => x.Id).ToListAsync()))
        if (Environment.GetEnvironmentVariable("MAPCHECK_SHOW_LOG") == "1") Console.WriteLine($"  log  {e.Source} | {e.Context} | {e.Message}");
}
catch (Exception ex)
{
    Checks.Fail("the check itself", ex.ToString());
}
finally
{
    if (services is not null) await services.DisposeAsync();
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    try { Directory.Delete(scratch, recursive: true); }
    catch (IOException) { /* a file still held; the temp folder is cleaned eventually */ }
    catch (UnauthorizedAccessException) { /* the same */ }
}

Console.WriteLine($"Map check: {Checks.Count} check(s), {Checks.Failures.Count} failure(s).");
foreach (var f in Checks.Failures) Console.WriteLine(f);
return Checks.Failures.Count == 0 ? 0 : 1;

namespace EveConsole.Tools.MapCheck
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

        public static void Equal<T>(string name, T expected, T actual) =>
            Check(name, EqualityComparer<T>.Default.Equals(expected, actual), $"expected {expected}, got {actual}");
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
