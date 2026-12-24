using EveConsole.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace EveConsole.Tests.Data;

/// <summary>
/// What a change to the schema has to come with; see "Schema changes must be additive" in
/// CONTRIBUTING.md. That a database arrives where it should is tools/UpgradeCheck.
/// </summary>
public class MigrationTests
{
    private static AppDbContext Context(bool postgres) => postgres
        ? new PostgresMigrationsContextFactory().CreateDbContext([])
        : new SqliteMigrationsContextFactory().CreateDbContext([]);

    private static string Name(string id) => id[(id.IndexOf('_', StringComparison.Ordinal) + 1)..];

    [Theory, InlineData(false), InlineData(true)]
    public void Every_change_to_the_model_has_a_migration(bool postgres)
    {
        using var db = Context(postgres);
        Expect.Check(!db.Database.HasPendingModelChanges(),
            "the model has changed and this set has no migration for it: run `dotnet ef migrations add` for both (CONTRIBUTING.md)");
    }

    [Fact]
    public void Both_engines_have_the_same_migrations() =>
        Assert.Equal(DatabaseUpgrade.Ids(postgres: false).Select(Name), DatabaseUpgrade.Ids(postgres: true).Select(Name));

    [Theory, InlineData(false), InlineData(true)]
    public void The_first_is_the_baseline(bool postgres) =>
        Assert.Equal("20261224180821_Baseline", DatabaseUpgrade.Ids(postgres)[0]);

    [Theory, InlineData(false), InlineData(true)]
    public void A_migration_only_adds(bool postgres)
    {
        foreach (var id in DatabaseUpgrade.Ids(postgres).Skip(1))
            foreach (var operation in DatabaseUpgrade.Operations(postgres, id))
                Expect.Check(operation is AddColumnOperation or CreateTableOperation or CreateIndexOperation or DropIndexOperation or SqlOperation,
                    $"{id} has a {operation.GetType().Name}, and a schema change may only add");
    }

    /// <summary>
    /// The rows that exist get the migration's default, and new ones the C# initialiser. EF does not
    /// know the second and writes false, 0 or "" for the first.
    /// </summary>
    [Theory, InlineData(false), InlineData(true)]
    public void A_new_column_gives_old_rows_what_new_ones_start_with(bool postgres)
    {
        using var db = Context(postgres);
        foreach (var id in DatabaseUpgrade.Ids(postgres).Skip(1))
            foreach (var column in DatabaseUpgrade.Operations(postgres, id).OfType<AddColumnOperation>().Where(c => !c.IsNullable && c.DefaultValueSql is null))
                Expect.Same(column.DefaultValue, SchemaRepair.InitialValue(db, column), $"{id}: the default of {column.Table}.{column.Name}");
    }

    [Fact]
    public void A_column_added_by_hand_starts_as_the_entity_does()
    {
        using var db = Context(postgres: false);
        object Starts(string table, string column, Type type) =>
            SchemaRepair.InitialValue(db, new AddColumnOperation { Table = table, Name = column, ClrType = type });
        Expect.Same(Starts("AlertSettings", "SkillQueueEmpty", typeof(bool)), true, "an initialiser of true");
        Expect.Same(Starts("AlertSettings", "NoSuchColumn", typeof(bool)), false, "a column no entity has");
        Expect.Same(Starts("NoSuchTable", "Name", typeof(string)), "", "a table no entity has");
    }

    // ── The SDE import's own columns ─────────────────────────────────────────

    [Fact]
    public void A_column_the_sde_import_made_gives_way_to_a_migration()
    {
        using var file = new TempDatabase();
        file.Exec("""CREATE TABLE "SdeTypes" ("TypeId" INTEGER PRIMARY KEY, "Colour" TEXT); CREATE TABLE "Alarms" ("Id" INTEGER PRIMARY KEY, "Colour" TEXT); CREATE TABLE "SdeColours" ("Id" INTEGER)""");
        using var db = file.Open();
        AddColumnOperation Colour(string table) => new() { Table = table, Name = "Colour", ClrType = typeof(int), IsNullable = true };

        Expect.Check(!SchemaRepair.ClearTheWay(db, [new AddColumnOperation { Table = "SdeTypes", Name = "Size", ClrType = typeof(int) }]), "nothing is in the way of a new name");
        Expect.Check(SchemaRepair.ClearTheWay(db, [Colour("SdeTypes"), Colour("Alarms"), new CreateTableOperation { Name = "SdeColours" }]), "something was in the way");

        var have = SchemaCatalog.Read(db);
        Expect.Check(have.Find("SdeTypes", "Colour") is null, "the import's column is gone");
        Expect.Check(!have.Has("SdeColours"), "the import's table is gone");
        Expect.Check(have.Find("Alarms", "Colour") is not null, "a table that is not the import's is never touched");
    }

    // ── A start that was killed while EF was migrating ───────────────────────

    private const string Lock = """CREATE TABLE "__EFMigrationsLock" ("Id" INTEGER PRIMARY KEY, "Timestamp" TEXT); INSERT INTO "__EFMigrationsLock" VALUES (1, 'then')""";

    [Fact]
    public void A_lock_nobody_holds_is_cleared()
    {
        using var file = new TempDatabase();
        file.Exec(Lock);
        Expect.Check(DatabaseUpgrade.ClearAbandonedLock(file.ConnectionString), "the lock is cleared");
        Expect.Check(!DatabaseUpgrade.ClearAbandonedLock(file.ConnectionString), "and then there is none");
    }

    [Fact]
    public void A_lock_is_left_while_another_program_has_the_database_open()
    {
        using var file = new TempDatabase();
        file.Exec(Lock);
        using (var other = new SqliteConnection(file.ConnectionString + ";Pooling=False"))
        {
            other.Open();
            using var read = other.CreateCommand();
            read.CommandText = "SELECT count(*) FROM sqlite_master";
            read.ExecuteScalar();
            Assert.Throws<DatabaseUpgradeException>(() => DatabaseUpgrade.ClearAbandonedLock(file.ConnectionString, TimeSpan.Zero));
        }
        Expect.Check(DatabaseUpgrade.ClearAbandonedLock(file.ConnectionString), "once it is closed the lock is cleared");
    }

    private sealed class TempDatabase : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("ec-tests-").FullName;
        public string ConnectionString => $"Data Source={Path.Combine(_folder, "test.db")}";

        // As the app opens it, in WAL mode: there an open connection holds a lock another can see.
        public AppDbContext Open() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(ConnectionString)
            .AddInterceptors(new DisableForeignKeysInterceptor()).Options);

        public void Exec(string sql)
        {
            using var db = Open();
            db.Database.ExecuteSqlRaw(sql);
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(_folder, recursive: true);
        }
    }
}
