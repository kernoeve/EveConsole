using System.Diagnostics;
using System.Globalization;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.UpgradeCheck;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

// ─────────────────────────────────────────────────────────────────────────────
//  Upgrade check
//
//  Would this build start on a machine that has never run EVE Console, and on one that
//  already has a database? Neither can be answered by running it on a developer's machine,
//  whose one database has been through every version there was: 0.9.10 and 0.9.14 could not
//  start for anybody new, and 0.9.13 left 81 columns out of every database that existed.
//
//  It runs the app's own upgrade (DatabaseUpgrade, DatabaseSeeds) on
//    · no database at all, and on SQLite an empty file;
//    · databases made by the releases from before the migrations. releases/ holds each one's
//      schema and starting rows, written out of a database that release's own worker made.
//      The set is closed: every later release is on the migrations;
//  and holds each result against a new database: the same tables, columns, types and indexes.
//  A row is put in every table first, and must still be there afterwards and be readable
//  through the model, which is what finds a new column given a value that does not fit.
//
//  SQLite always. PostgreSQL when EVECONSOLE_PG names a server, in databases of its own that
//  are dropped after; --require-pg makes its absence a failure.
// ─────────────────────────────────────────────────────────────────────────────

SQLitePCL.Batteries_V2.Init();
var server = Environment.GetEnvironmentVariable("EVECONSOLE_PG");
if (string.IsNullOrEmpty(server) && args.Contains("--require-pg"))
{
    Console.Error.WriteLine("EVECONSOLE_PG names no server, and --require-pg asked for one.");
    return 2;
}

var failures = 0;
var total = Stopwatch.StartNew();
Run(() => new Target.Sqlite(), DbBackend.Sqlite);
if (!string.IsNullOrEmpty(server))
{
    Run(() => new Target.Postgres(server), DbBackend.Postgres);
    await MoveToServer(server);
}
else Console.WriteLine("\nNo EVECONSOLE_PG, so nothing was tried on PostgreSQL.");

Console.WriteLine(failures == 0 ? $"\nAll good, {total.Elapsed.TotalSeconds:F0} s." : $"\n{failures} problem(s).");
return failures == 0 ? 0 : 1;

void Run(Func<Target> make, DbBackend engine)
{
    // Pinned: left to itself DbEngine reads this machine's config.json.
    DbEngine.Pin(engine);
    using var fresh = make();
    Console.WriteLine($"\n── {DbEngine.DisplayName} ──");

    Section("a new database");
    using (var db = fresh.Open())
    {
        var made = DatabaseUpgrade.Run(db);
        Check("it was new, and got every migration", made.Was == DatabaseUpgrade.State.New && made.Applied.SequenceEqual(DatabaseUpgrade.Ids(engine == DbBackend.Postgres)));
        Check("the SDE is to be imported", made.SdeGrew && made.HoboGrew);
        Seed(db);
    }
    var wanted = fresh.Shape();
    CheckNone("no two indexes on the same columns", fresh.Duplicates());
    CheckNone("the starting rows are there", Empty(fresh));
    CheckNone("every table the model has", Unmade(fresh));
    AgainDoesNothing(fresh);

    if (engine == DbBackend.Sqlite)
    {
        Section("an empty file, left by a start that died at once");
        using var empty = new Target.Sqlite();
        File.WriteAllBytes(empty.File, []);
        SqliteFile.DiscardIfEmpty(empty.File);
        using (var db = empty.Open()) { DatabaseUpgrade.Run(db); Seed(db); }
        CheckSame(wanted, empty.Shape());
    }

    Section("a wormhole system's effect and signatures");
    using (var hole = make()) Wormhole(hole).GetAwaiter().GetResult();

    foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "databases"), $"{fresh.Engine}-*.sql").Order())
    {
        Section($"one made by {Path.GetFileNameWithoutExtension(file).Split('-')[1]}");
        using var old = make();
        old.Exec(File.ReadAllText(file));
        var filled = Fill(old);

        using (var db = old.Open())
        {
            var done = DatabaseUpgrade.Run(db, backup: true);
            Seed(db);
            Check("it was seen as one from before the migrations", done.Was == DatabaseUpgrade.State.Legacy);
            CheckNone("the old patches missed nothing", done.Repaired);
            CheckNone("no column of another type", done.Differs);
            if (old is Target.Sqlite s) Check("a copy was made first", done.Backup is not null && s.Backups.Length == 1, done.BackupProblem);
        }
        CheckSame(wanted, old.Shape());
        CheckNone($"the row in each of {filled.Count} tables is still there", filled.Where(t => old.Count(t.Key) < t.Value).Select(t => t.Key));
        CheckNone("every table can be read through the model", Unreadable(old));
        AgainDoesNothing(old);
    }

    Section("what the old patches would miss");
    using (var gaps = make())
    {
        gaps.Exec(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "databases", $"{fresh.Engine}-0.9.20.sql")));
        Fill(gaps);
        gaps.Exec("""DROP TABLE "EsiAdjustedPrices" """);
        gaps.Exec("""ALTER TABLE "SdeTypes" DROP COLUMN "Volume" """);
        gaps.Exec("""ALTER TABLE "SdeConstellations" ADD COLUMN "FactionId" TEXT""");
        gaps.Exec("""ALTER TABLE "SdeTypes" ADD COLUMN "MadeUpByTheImport" TEXT""");
        using (var db = gaps.Open())
        {
            var done = DatabaseUpgrade.Run(db);
            Console.WriteLine($"     {string.Join("; ", done.Repaired)}");
            Check("they were found and added", done.Repaired.Count > 0);
            Check("the SDE is to be imported again", done.SdeGrew);
        }
        var shape = gaps.Shape();
        Check("a column the SDE import added is left alone", shape.RemoveWhere(l => l.StartsWith("column SdeTypes.MadeUpByTheImport ", StringComparison.Ordinal)) == 1);
        CheckSame(wanted, shape);
        CheckNone("every table can be read through the model", Unreadable(gaps));
    }

    Section("an upgrade that fails half way");
    using (var broken = make())
    {
        // A view where the baseline has a table: the old patches pass over it, and adding the table cannot work.
        broken.Exec(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "databases", $"{fresh.Engine}-0.9.18.sql")));
        broken.Exec("""ALTER TABLE "MapSovereignties" RENAME TO "SetAside"; CREATE VIEW "MapSovereignties" AS SELECT 1 AS "Bucket" """);
        var before = broken.Shape();
        DatabaseUpgradeException? said = null;
        using (var db = broken.Open())
            try { DatabaseUpgrade.Run(db, backup: true); }
            catch (DatabaseUpgradeException ex) { said = ex; }
        Check("it is reported", said is not null, "nothing was thrown");
        if (said is not null) Console.WriteLine($"     \"{said.Message.Split('\n')[0]}\"");
        CheckNone("the database is as it was", before.Except(broken.Shape()).Concat(broken.Shape().Except(before)));
        broken.Exec("""DROP VIEW "MapSovereignties"; ALTER TABLE "SetAside" RENAME TO "MapSovereignties" """);
        using (var db = broken.Open()) DatabaseUpgrade.Run(db);
        CheckSame(wanted, broken.Shape());
    }
}

// ⚠️ Here because it runs on both engines: the effect is in a table outside the model, asked for by hand-written SQL in each
// engine's own words, and the SQL check can't read a statement whose table name is put in.
async Task Wormhole(Target target)
{
    const int system = 31_000_901, beacon = 587_001;
    await using var db = target.Open();
    DatabaseUpgrade.Run(db);
    var row = new SdeSolarSystem { SolarSystemId = system, Name = "Hollow Deep", IsWormhole = true, WormholeClassId = 3 };
    db.SdeSolarSystems.Add(row);
    await db.SaveChangesAsync();
    var before = await WormholeSpace.ReadAsync(db, row, default);
    Check("without the import's table, the effect is not known", before is { Class: 3, EffectKnown: false, Effect: null });
    target.Exec("""CREATE TABLE "SdeMapSecondarySuns" ("Id" BIGINT PRIMARY KEY, "EffectBeaconTypeId" BIGINT, "SolarSystemId" BIGINT)""");
    target.Exec($"""INSERT INTO "SdeMapSecondarySuns" VALUES (1, {beacon}, {system})""");
    var after = await WormholeSpace.ReadAsync(db, row, default);
    Check("with it, the system's effect is read", after is { EffectKnown: true, Effect.TypeId: beacon });

    var store = new SignatureStore(new Opens(target));
    await store.PasteAsync(system, "ABC-123\tCosmic Signature\tWormhole\t\t10%\t1 AU\nDEF-456\tCosmic Signature\t\t\t10%\t1 AU");
    var second = await store.PasteAsync(system, "DEF-456\tCosmic Signature\t\t\t10%\t1 AU");
    var kept   = await store.ListAsync(system);
    Check("a second paste updates the first", second == new SignatureChanges(0, 1, 1, 0) && kept is [{ Code: "ABC-123", GoneAt: not null }, { Code: "DEF-456", GoneAt: null }]);
}

// A SQLite database moved to a server, as Settings does it: every row there, and nothing of EF's own copied.
async Task MoveToServer(string to)
{
    Section("a SQLite database moved to it");
    using var from = new Target.Sqlite();
    using var into = new Target.Postgres(to);
    from.Exec(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "databases", "sqlite-0.9.20.sql")));
    using (var db = from.Open()) DatabaseUpgrade.Run(db);
    var rows = Fill(from);
    from.Exec("""CREATE TABLE "FromAnOldBuild" ("Id" INTEGER); INSERT INTO "FromAnOldBuild" VALUES (1)""");
    using (var db = into.Open()) DatabaseUpgrade.Run(db);
    var before = into.Count("__EFMigrationsHistory");
    await DatabaseCopyService.CopyAsync(from.Open, into.Open, into.ConnectionString, new Progress<CopyProgress>(), CancellationToken.None);
    CheckNone($"every row of {rows.Count} tables arrived", rows.Where(t => !DatabaseUpgrade.IsBookkeeping(t.Key) && into.Count(t.Key) != t.Value).Select(t => $"{t.Key}: {into.Count(t.Key)} of {t.Value}"));
    Check("the server's own migration history is as it was", into.Count("__EFMigrationsHistory") == before);
    CheckNone("every table can be read through the model", Unreadable(into));
    using (var db = into.Open()) Check("a start on it changes nothing", DatabaseUpgrade.Run(db).Applied.Count == 0);
}

// ── What is checked ─────────────────────────────────────────────────────────

void Section(string what) => Console.WriteLine($"\n  {what}");

void Check(string what, bool ok, string? why = null)
{
    Console.WriteLine($"   {(ok ? "ok  " : "FAIL")} {what}{(ok || why is null ? "" : $": {why}")}");
    if (!ok) failures++;
}

void CheckNone(string what, IEnumerable<string> wrong)
{
    var list = wrong.ToList();
    Check(what, list.Count == 0, $"{list.Count}");
    foreach (var w in list.Take(40)) Console.WriteLine($"          {w}");
}

void CheckSame(SortedSet<string> wanted, SortedSet<string> got) => CheckNone("the same schema as a new database",
    wanted.Except(got).Select(l => $"lacks {l}").Concat(got.Except(wanted).Select(l => $"has   {l}")));

void Seed(AppDbContext db)
{
    DatabaseSeeds.Apply(db);
    ServiceRateSeeds.Apply(db);
}

// What every start after the first one does.
void AgainDoesNothing(Target target)
{
    string[] seeded = ["PriceHistoryRegions", "MarketPricingConfigs", "ServiceRates"];
    var before = seeded.Select(target.Count).ToList();
    using var db = target.Open();
    var again = DatabaseUpgrade.Run(db);
    Seed(db);
    Check("a second start changes nothing", again is { Was: DatabaseUpgrade.State.Migrated, Applied.Count: 0, SdeGrew: false } && seeded.Select(target.Count).SequenceEqual(before));
}

// A seed that reports success and leaves its table empty is a screen with no settings row to read.
IEnumerable<string> Empty(Target target) =>
    new[] { "PriceHistoryRegions", "MarketPricingConfigs", "MarketDefaultSettings", "AlertSettings",
            "TradeOpportunitiesSettings", "IndustryOpportunitiesSettings", "ServiceRates" }.Where(t => target.Count(t) == 0);

IEnumerable<string> Unmade(Target target)
{
    using var db = target.Open();
    var have = SchemaCatalog.Read(db);
    return db.Model.GetEntityTypes().Select(e => e.GetTableName()!).Where(t => !have.Has(t)).Distinct().ToList();
}

// One row in every table that has none, with a value of each column's kind. Returns the rows each then has.
Dictionary<string, long> Fill(Target target)
{
    using var db = target.Open();
    var model = db.Model.GetEntityTypes().ToDictionary(e => e.GetTableName()!, e => e.GetProperties().ToDictionary(p => p.GetColumnName()));
    var counts = new Dictionary<string, long>();
    foreach (var (table, columns) in SchemaCatalog.Read(db).Tables)
    {
        if (target.Count(table) == 0)
            target.Exec($"INSERT INTO \"{table}\" ({string.Join(", ", columns.Keys.Select(c => $"\"{c}\""))}) VALUES ("
                + string.Join(", ", columns.Values.Select(c => Value(c, model.GetValueOrDefault(table)?.GetValueOrDefault(c.Name)))) + ")");
        counts[table] = target.Count(table);
    }
    return counts;
}

string Value(SchemaCatalog.Column column, IProperty? property)
{
    var type = property is null ? null : Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
    if (type == typeof(DateTimeOffset)) return "'2026-01-02 03:04:05+00:00'";
    if (type == typeof(DateTime))       return "'2026-01-02 03:04:05'";
    if (type == typeof(DateOnly))       return "'2026-01-02'";
    if (type == typeof(Guid))           return "'11111111-2222-3333-4444-555555555555'";
    if (type == typeof(decimal))        return column.Type == "TEXT" ? "'1.5'" : "1.5";
    var sql = column.Type.ToUpper(CultureInfo.InvariantCulture);
    return sql switch
    {
        "BOOLEAN"                                          => "TRUE",
        "BLOB"                                             => "x'01'",
        "BYTEA"                                            => "'\\x01'",
        _ when sql.StartsWith("TIMESTAMP", StringComparison.Ordinal) => "'2026-01-02 03:04:05+00:00'",
        "DATE"                                             => "'2026-01-02'",
        "TEXT"                                             => "'1'",
        _ when sql.StartsWith("CHARACTER", StringComparison.Ordinal) => "'1'",
        _                                                  => "1",
    };
}

IEnumerable<string> Unreadable(Target target)
{
    var wrong = new List<string>();
    using var db = target.Open();
    var read = typeof(ReadAll).GetMethod(nameof(ReadAll.Count))!;
    foreach (var entity in db.Model.GetEntityTypes())
        try { read.MakeGenericMethod(entity.ClrType).Invoke(null, [db]); }
        catch (Exception ex) { wrong.Add($"{entity.GetTableName()}: {(ex.InnerException ?? ex).Message.Split('\n')[0]}"); }
    return wrong;
}

internal static class ReadAll
{
    public static int Count<T>(AppDbContext db) where T : class => db.Set<T>().AsNoTracking().ToList().Count;
}
