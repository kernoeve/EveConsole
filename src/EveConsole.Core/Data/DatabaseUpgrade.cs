using System.IO.Compression;
using System.Reflection;
using EveConsole.Data.Legacy;
using EveConsole.Localization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace EveConsole.Data;

/// <summary>
/// The database could not be brought up to this build. ⚠️ Fatal: the app must not go on, since every
/// screen reads the schema the upgrade was to make.
/// </summary>
/// <param name="Backup">The copy made before it started, when there is one.</param>
public sealed class DatabaseUpgradeException(string message, string? backup, Exception? inner = null) : Exception(message, inner)
{
    public string? Backup { get; } = backup;
}

/// <summary>
/// Makes a database, or brings one up to this build: the one place that changes the schema.
///
/// <list type="bullet">
/// <item>A new database is built by the migrations, from the baseline on.</item>
/// <item>One from before there were migrations (0.9.20 and earlier) is taken to the baseline first:
/// the old patches run a last time, what they missed is added (<see cref="SchemaRepair"/>), and the
/// baseline is recorded as applied. In one transaction, so it either arrives or is as it was.</item>
/// <item>After that, only the migrations it does not have.</item>
/// </list>
///
/// <para>⚠️ Only the client holding the worker lease calls this on a shared server; the others wait
/// for it (<see cref="Missing"/>). The schema only moves forward: a migration adds, and the previous
/// build must still be able to work beside what it added. See CONTRIBUTING.md.</para>
/// </summary>
public static class DatabaseUpgrade
{
    private const string HistoryTable = "__EFMigrationsHistory";
    private const string LockTable    = "__EFMigrationsLock";

    /// <summary>Whether a table is EF's own bookkeeping, which is never copied from one database to another.</summary>
    public static bool IsBookkeeping(string table) => table is HistoryTable or LockTable;

    public enum State
    {
        /// <summary>Nothing of ours in it, or no file at all.</summary>
        New,
        /// <summary>From before the migrations: 0.9.20 or earlier.</summary>
        Legacy,
        Migrated,
    }

    /// <param name="Applied">The migrations recorded by this run.</param>
    /// <param name="Repaired">What the old patches had missed; empty for a database that was in order.</param>
    /// <param name="Differs">Columns of another type than a new database has, left as they are.</param>
    /// <param name="Backup">The copy made first, or null.</param>
    /// <param name="BackupProblem">Why there is no copy, when one was asked for.</param>
    /// <param name="SdeGrew">SDE tables or columns that are new, and empty until the SDE is imported again.</param>
    /// <param name="HoboGrew">The same for the Hoboleaks tables.</param>
    public sealed record Outcome(
        State Was, IReadOnlyList<string> Applied, IReadOnlyList<string> Repaired, IReadOnlyList<string> Differs,
        string? Backup, string? BackupProblem, bool SdeGrew, bool HoboGrew);

    /// <summary>Brings the database up to this build. Nothing happens when it already is.</summary>
    /// <param name="backup">Copy a SQLite file aside before its first upgrade to migrations.</param>
    /// <exception cref="DatabaseUpgradeException">It could not be, and the app must stop.</exception>
    public static Outcome Run(AppDbContext db, IProgress<(double Pct, string Status)>? progress = null, bool backup = false)
    {
        string? copy = null, copyProblem = null;
        try
        {
            var was     = StateOf(db);
            var pending = Missing(db);
            if (pending.Count == 0) return new Outcome(was, [], [], [], null, null, false, false);

            progress?.Report((10, ShellText.SplashUpgradingDatabase));
            var before  = was == State.New ? [] : ImportedColumns(db);
            var repair  = new SchemaRepair.Result([], []);
            var cleared = false;

            if (was == State.Legacy && backup && db.Database.IsSqlite())
            {
                progress?.Report((12, ShellText.SplashBackingUpDatabase));
                (copy, copyProblem) = BackUp(SqlitePath(db));
                progress?.Report((15, ShellText.SplashUpgradingDatabase));
            }

            using (var to = ContextFor(db))
            {
                // ⚠️ PostgreSQL's limit is on how long a statement may run, and an index on a table of
                // years of history takes longer than thirty seconds. SQLite's is only on waiting for a lock.
                if (to.Database.IsNpgsql()) to.Database.SetCommandTimeout(TimeSpan.FromHours(2));

                if (was == State.Legacy) repair = TakeToBaseline(to, progress);

                if (Missing(to) is { Count: > 0 } rest)
                {
                    progress?.Report((60, ShellText.SplashUpgradingDatabase));
                    if (to.Database.IsSqlite()) ClearAbandonedLock(to.Database.GetConnectionString()!);
                    if (was != State.New) cleared = SchemaRepair.ClearTheWay(to, rest.SelectMany(id => Operations(to.Database.IsNpgsql(), id)));
                    to.Database.Migrate();
                }
            }

            var grown = ImportedColumns(db);
            grown.ExceptWith(before);
            return new Outcome(was, pending, repair.Added, repair.Differs, copy, copyProblem,
                SdeGrew:  cleared || grown.Any(c => c.Table.StartsWith("Sde", StringComparison.Ordinal)),
                HoboGrew: grown.Any(c => c.Table.StartsWith("Hobo", StringComparison.Ordinal)));
        }
        catch (Exception ex) when (ex is not DatabaseUpgradeException)
        {
            throw new DatabaseUpgradeException((ex.InnerException ?? ex).Message, copy, ex);
        }
    }

    /// <summary>This build's migrations the database does not have, oldest first. What a client that may
    /// not change the schema checks before it goes on.</summary>
    public static IReadOnlyList<string> Missing(AppDbContext db)
    {
        var all = Ids(db.Database.IsNpgsql());
        if (!Exists(db) || !HasTable(db, HistoryTable)) return all;
        var applied = db.Database.SqlQueryRaw<string>($"SELECT \"MigrationId\" AS \"Value\" FROM \"{HistoryTable}\"").ToHashSet();
        return [.. all.Where(id => !applied.Contains(id))];
    }

    public static State StateOf(AppDbContext db) =>
        !Exists(db)                                             ? State.New
        : !Missing(db).Contains(Ids(db.Database.IsNpgsql())[0]) ? State.Migrated
        : HasTable(db, "Characters")                            ? State.Legacy
        : State.New;

    /// <summary>This build's migrations for one engine, oldest first; the first is the baseline.</summary>
    public static IReadOnlyList<string> Ids(bool postgres) => postgres ? PostgresIds.Value : SqliteIds.Value;

    private static readonly Lazy<IReadOnlyList<string>> SqliteIds   = new(() => [.. TypesOf(postgres: false).Keys]);
    private static readonly Lazy<IReadOnlyList<string>> PostgresIds = new(() => [.. TypesOf(postgres: true).Keys]);

    // Read from the attributes, as EF does, so that an ordinary start, with nothing to apply, does
    // not build the whole model a second time only to learn that.
    private static SortedDictionary<string, Type> TypesOf(bool postgres)
    {
        var context = postgres ? typeof(PostgresMigrationsContext) : typeof(SqliteMigrationsContext);
        return new(typeof(DatabaseUpgrade).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<DbContextAttribute>()?.ContextType == context && typeof(Migration).IsAssignableFrom(t))
            .ToDictionary(t => t.GetCustomAttribute<MigrationAttribute>()!.Id), StringComparer.Ordinal);
    }

    /// <summary>What one migration does.</summary>
    public static IReadOnlyList<MigrationOperation> Operations(bool postgres, string id)
    {
        var migration = (Migration)Activator.CreateInstance(TypesOf(postgres)[id])!;
        migration.ActiveProvider = postgres ? "Npgsql.EntityFrameworkCore.PostgreSQL" : "Microsoft.EntityFrameworkCore.Sqlite";
        return migration.UpOperations;
    }

    /// <summary>Every table the migrations make on a server, EF's own among them.</summary>
    public static IReadOnlySet<string> PostgresTables() =>
        Ids(postgres: true).SelectMany(id => Operations(postgres: true, id)).OfType<CreateTableOperation>()
            .Select(t => t.Name).Append(HistoryTable).ToHashSet(StringComparer.Ordinal);

    // ── From before the migrations ───────────────────────────────────────────

    /// <summary>
    /// ⚠️ All of it in one transaction, which both engines allow for schema changes. A start killed half
    /// way, or a statement that fails, leaves the database exactly as the old build left it.
    /// </summary>
    private static SchemaRepair.Result TakeToBaseline(AppDbContext to, IProgress<(double, string)>? progress)
    {
        var baseline = Ids(to.Database.IsNpgsql())[0];
        using var transaction = to.Database.BeginTransaction();

        if (to.Database.IsNpgsql()) LegacyPostgresSchema.Apply(to);
        else                        LegacySqliteSchema.Apply(to, progress);

        var repaired = SchemaRepair.Run(to, Operations(to.Database.IsNpgsql(), baseline));

        var history = to.GetService<IHistoryRepository>();
        to.Database.ExecuteSqlRaw(history.GetCreateIfNotExistsScript());
        to.Database.ExecuteSqlRaw(history.GetInsertScript(new HistoryRow(baseline, ProductInfo.GetVersion())));

        transaction.Commit();
        return repaired;
    }

    /// <summary>
    /// The file, compressed, beside itself and under the name the ordinary backups have, so it is on
    /// their list and goes when they push it out. ⚠️ A copy that cannot be made does not stop the
    /// upgrade, which is undone as a whole if it fails: somebody with a full disk still gets to start.
    /// </summary>
    private static (string? Path, string? Problem) BackUp(string file)
    {
        var target = Path.Combine(Path.GetDirectoryName(file)!,
            $"{Path.GetFileNameWithoutExtension(file)}_backup_{AppClock.UtcDateTime:yyyyMMdd_HHmmss}.db.gz");
        var partial = target + ".partial";
        try
        {
            // What is still in the write-ahead log belongs in the copy. Nothing else is running yet.
            using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ConnectionString))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                cmd.ExecuteNonQuery();
            }

            var size = new FileInfo(file).Length;
            var free = new DriveInfo(Path.GetFullPath(file)).AvailableFreeSpace;
            if (free < size + 512L * 1024 * 1024)
                return (null, $"not enough free disk space: {free / 1_048_576:N0} MB free, the database is {size / 1_048_576:N0} MB");

            using (var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var into = new FileStream(partial, FileMode.Create))
            using (var gzip = new GZipStream(into, CompressionLevel.Fastest))
                from.CopyTo(gzip, 1 << 20);

            File.Move(partial, target);
            return (target, null);
        }
        catch (Exception ex)
        {
            try { File.Delete(partial); }
            catch (IOException) { /* half a copy left behind is not worth failing a start over */ }
            return (null, ex.Message);
        }
    }

    // ── EF's lock on SQLite ──────────────────────────────────────────────────

    /// <summary>
    /// Clears a migration lock whose owner is gone. EF marks a SQLite database it is migrating with a
    /// row, and a process killed there leaves the row behind: every later start then waits for it for
    /// ever, silently. ⚠️ Cleared only when nobody else has the file open, which SQLite can tell:
    /// taking the whole file for one connection fails while any other holds it. (In WAL mode, which
    /// every connection of the app sets, an idle connection counts too.)
    /// </summary>
    /// <exception cref="DatabaseUpgradeException">Another process has the database open, and may well be upgrading it.</exception>
    internal static bool ClearAbandonedLock(string connectionString, TimeSpan? patience = null)
    {
        var target = new SqliteConnectionStringBuilder(connectionString);
        if (!File.Exists(target.DataSource)) return false;
        target.Pooling        = false;
        target.DefaultTimeout = 1;

        var until = AppClock.UtcDateTime + (patience ?? TimeSpan.FromSeconds(60));
        while (true)
        {
            SqliteConnection.ClearAllPools();   // our own idle connections hold the file too
            try
            {
                using var conn = new SqliteConnection(target.ConnectionString);
                conn.Open();
                if (Scalar(conn, $"SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = '{LockTable}'") == 0) return false;
                if (Scalar(conn, $"SELECT count(*) FROM \"{LockTable}\"") == 0) return false;
            }
            catch (SqliteException ex) when (SqliteBusy.IsBusy(ex) && AppClock.UtcDateTime < until) { Thread.Sleep(500); continue; }

            try
            {
                using var conn = new SqliteConnection(target.ConnectionString);
                conn.Open();
                // ⚠️ One at a time. In one command, a PRAGMA first, the driver stops at the PRAGMA's
                // own result and says nothing of the BEGIN after it failing: the lock looked cleared.
                foreach (var sql in new[] { "PRAGMA locking_mode = EXCLUSIVE", "BEGIN EXCLUSIVE", $"DELETE FROM \"{LockTable}\"", "COMMIT" })
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = sql;
                    cmd.ExecuteNonQuery();
                }
                return true;
            }
            catch (SqliteException ex) when (SqliteBusy.IsBusy(ex))
            {
                if (AppClock.UtcDateTime >= until)
                    throw new DatabaseUpgradeException(ShellText.DatabaseInUseElsewhere, null, ex);
                Thread.Sleep(500);
            }
        }

        static long Scalar(SqliteConnection conn, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }

    // ── Reading the database ─────────────────────────────────────────────────

    /// <summary>
    /// ⚠️ A SQLite file that is not there must not be opened to find that out. Opening creates it, empty,
    /// and what follows then finds a zero-byte database rather than none, sets WAL on it, and every
    /// write after that fails: that was a fresh install of 0.9.14 failing to start.
    /// </summary>
    private static bool Exists(AppDbContext db) => !db.Database.IsSqlite() || File.Exists(SqlitePath(db));

    private static string SqlitePath(AppDbContext db) =>
        new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource;

    private static bool HasTable(AppDbContext db, string table) => db.Database.SqlQueryRaw<int>(db.Database.IsNpgsql()
        ? """SELECT count(*)::int AS "Value" FROM pg_class WHERE relnamespace = to_regnamespace(current_schema()) AND relkind IN ('r', 'p') AND relname = {0}"""
        : """SELECT count(*) AS "Value" FROM sqlite_master WHERE type = 'table' AND name = {0}""", table).AsEnumerable().First() > 0;

    private static HashSet<SchemaCatalog.Column> ImportedColumns(AppDbContext db) =>
        [.. SchemaCatalog.Read(db).Tables.Where(t => SchemaRepair.IsImported(t.Key)).SelectMany(t => t.Value.Values).Select(c => c with { Fixed = false })];

    /// <summary>The same database, through the context its migrations hang on.</summary>
    private static AppDbContext ContextFor(AppDbContext db)
    {
        var connection = db.Database.GetConnectionString()!;
        return db.Database.IsNpgsql()
            ? new PostgresMigrationsContext(new DbContextOptionsBuilder<PostgresMigrationsContext>()
                .UseNpgsql(connection, AppDb.KeepCollectionParameter)
                .AddInterceptors(new PostgresParameterInterceptor()).Options)
            : new SqliteMigrationsContext(new DbContextOptionsBuilder<SqliteMigrationsContext>()
                .UseSqlite(connection, AppDb.KeepCollectionParameter)
                .AddInterceptors(new DisableForeignKeysInterceptor()).Options);
    }
}
