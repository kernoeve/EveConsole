using System.Globalization;
using System.Net;
using System.Reflection;
using EveConsole;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Services;
using EveConsole.Services.Fitting;
using EveConsole.Tools.FakeEsi;
using EveConsole.Tools.FittingCheck;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  Fitting check
//
//  The fitting engine and what is built on it, run against a throwaway SQLite database, the app's
//  own service container (App.ConfigureServices) and the made-up ESI of tools/FakeEsi, on made-up
//  game data whose figures can be worked by hand (see Sde):
//
//    · the engine: operations and their order, the stacking penalty, module states, skills and
//      hull bonuses, charges, implants and boosters, tactical modes, subsystems, clamped values,
//      fleet buffs sent and received, and the effects computed in code (propulsion, micro jump
//      drives, field generators, doomsdays, entosis, hull energizers, the reactive hardener)
//    · the figures: CPU, power, calibration, slots and hardpoints, drone and fighter bays, tank and
//      EHP, speed and align time, targeting, capacitor (simulated), weapons, drones and fighters
//      with reloads and rearming, strikes, mining, electronic warfare, repairs, remote assistance
//    · formats: EFT written and read (other languages, modes, fighters, unknowns), the state kept
//      beside it, a fitting from the game, the fitting written to the game, read back and deleted
//    · the finder's catalogue: kinds, search, charges a module takes, and every reason a module
//      may not go on a fit; the structure fitting picker's lists
//    · ships in the asset lists: what is fitted, named by ESI, valued at the asset price basis
//    · the tool as the screen drives it (headless Avalonia): finder, ring, drops, tabs, EFT, saving
//      here and in the game, opening fits and ships, boosters
//    · a sale posting's places picker: the tree, containers named by ESI, the filter, places picked
//    · a contracted haul's cargo: volumes, the ship's limit, lines edited, a list pasted from the game
//
//  One line per failure, then "Fitting check: N check(s), M failure(s)." Exit code 0 when clean.
//  Every name here is invented.
// ─────────────────────────────────────────────────────────────────────────────

CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
DbEngine.Pin(DbBackend.Sqlite);

var scratch = Path.Combine(Path.GetTempPath(), $"fittingcheck-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
AppConfig.UseProfile(scratch);
SQLitePCL.Batteries_V2.Init();

// No network but the fake: anything without a route goes to a closed local port.
HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9");

ServiceProvider? services = null;
try
{
    var fake = new FakeWorld();
    services = await World.StartAsync(fake);
    var world = new World(services, fake);

    await world.WithAsync(Sde.Seed);
    await using (var db = await world.Db.CreateDbContextAsync())
        await FakeSeed.OwnersAsync(db, fake);
    FakeSeed.Register(world.Get<EsiClient>(), fake);
    world.Data = await DogmaData.LoadAsync(world.Db);

    await EngineChecks.RunAsync(world);
    await StatsChecks.RunAsync(world);
    await FormatChecks.RunAsync(world);
    await CatalogChecks.RunAsync(world);
    await GameChecks.RunAsync(world);

    // The tool's view model, on a UI thread of its own.
    if (Environment.GetEnvironmentVariable("FITTINGCHECK_TRACE") is { Length: > 0 }) Console.Error.WriteLine("[tool] session");
    using (var session = Avalonia.Headless.HeadlessUnitTestSession.StartNew(typeof(Headless)))
        {
        var esi = world.Get<EsiClient>();
        var fittings = new FittingsService(esi);
        // A run that throws on the UI thread is reported, not left waiting; one that hangs ends.
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await session.Dispatch(async () =>
        {
            try { await ToolChecks.RunAsync(world, fittings, esi); }
            catch (Exception ex) { Checks.Fail("the tool checks", ex.ToString()); }
            try { await PlacesChecks.RunAsync(world, esi); }
            catch (Exception ex) { Checks.Fail("the places picker", ex.ToString()); }
            try { await CargoChecks.RunAsync(world); }
            catch (Exception ex) { Checks.Fail("a haul's cargo", ex.ToString()); }
            return 0;
        }, limit.Token);
    }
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

Console.WriteLine($"Fitting check: {Checks.Count} check(s), {Checks.Failures.Count} failure(s).");
foreach (var f in Checks.Failures) Console.WriteLine(f);
return Checks.Failures.Count == 0 ? 0 : 1;

namespace EveConsole.Tools.FittingCheck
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

        /// <summary>Two figures the same to a millionth of the expected one (or of 1, near zero).</summary>
        public static void Near(string name, double expected, double actual, double tolerance = 1e-6) =>
            Check(name, Math.Abs(expected - actual) <= tolerance * Math.Max(1, Math.Abs(expected)),
                $"expected {expected.ToString("R", CultureInfo.InvariantCulture)}, got {actual.ToString("R", CultureInfo.InvariantCulture)}");

        public static void Same<T>(string name, IEnumerable<T> expected, IEnumerable<T> actual) =>
            Check(name, expected.SequenceEqual(actual), $"expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
    }

    /// <summary>The app's container over a scratch database, and a few helpers for the scenarios.</summary>
    internal sealed class World(ServiceProvider services, FakeWorld fake)
    {
        public ServiceProvider Services { get; } = services;
        public FakeWorld Fake { get; } = fake;
        public T Get<T>() where T : notnull => Services.GetRequiredService<T>();
        public IDbContextFactory<AppDbContext> Db => Get<IDbContextFactory<AppDbContext>>();
        public DogmaData Data { get; set; } = null!;

        public static async Task<ServiceProvider> StartAsync(FakeWorld world)
        {
            // The schema as a fresh install builds it: the model, into an empty file.
            await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                             .UseSqlite($"Data Source={AppConfig.GetDbPath()};Pooling=False", AppDb.KeepCollectionParameter).Options))
                await db.Database.EnsureCreatedAsync();

            var collection = new ServiceCollection();
            typeof(App).GetMethod("ConfigureServices", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [collection]);
            EveConsole.Tools.FakeEsi.FakeEsi.Create(world).Install(collection);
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

        /// <summary>A pilot with every skill at level 5.</summary>
        public SkillSet All5 => SkillSet.AllAt(Data, 5);

        /// <summary>The engine and figures for <paramref name="fit"/>, flown by an All 5 pilot unless told otherwise.</summary>
        public async Task<(DogmaEngine E, FitStats S)> RunAsync(FitDefinition fit, SkillSet? skills = null, DamageProfile? profile = null,
            IReadOnlyList<FleetBuff>? buffs = null, IReadOnlyList<RemoteAssist>? incoming = null)
        {
            var e = await DogmaEngine.CreateAsync(Data, fit, skills ?? All5, profile, default, buffs);
            return (e, new FitStats(e, incoming));
        }

        /// <summary>A fit of <paramref name="hull"/> with these modules, as listed.</summary>
        public static FitDefinition Fit(int hull, params FitModule[] modules)
        {
            var fit = new FitDefinition { ShipTypeId = hull, Name = "Check fit" };
            fit.Modules.AddRange(modules);
            return fit;
        }

        public static FitModule On(int type, int? charge = null) => new(type, ModuleState.Active, charge);
        public static FitModule Online(int type, int? charge = null) => new(type, ModuleState.Online, charge);
        public static FitModule Off(int type, int? charge = null) => new(type, ModuleState.Offline, charge);
        public static FitModule Hot(int type, int? charge = null) => new(type, ModuleState.Overheated, charge);
    }
}
