using EveConsole.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EveConsole.Tools.UpgradeCheck;

/// <summary>One database to test on, empty when made and gone when disposed.</summary>
internal abstract class Target : IDisposable
{
    public abstract string Engine { get; }
    public abstract AppDbContext Open();

    /// <summary>Index name to what it covers: "Table (A, B) UNIQUE".</summary>
    protected abstract string IndexesSql { get; }

    public void Exec(string sql)
    {
        using var db = Open();
        // Not ExecuteSqlRaw, which reads the braces of a default as placeholders.
        db.Database.OpenConnection();
        using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public List<string[]> Rows(string sql)
    {
        using var db = Open();
        db.Database.OpenConnection();
        using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string[]>();
        while (r.Read()) rows.Add([.. Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "" : r.GetValue(i).ToString()!)]);
        return rows;
    }

    public long Count(string table) => long.Parse(Rows($"SELECT count(*) FROM \"{table}\"")[0][0]);

    /// <summary>Everything about the schema that a new database and an upgraded one must agree on.</summary>
    public SortedSet<string> Shape()
    {
        using var db = Open();
        var shape = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (table, columns) in SchemaCatalog.Read(db).Tables.Where(t => t.Key != "__EFMigrationsLock"))   // only where EF has migrated
        {
            shape.Add($"table {table}");
            foreach (var c in columns.Values) shape.Add($"column {table}.{c.Name} {c.Type}{(c.Nullable ? "" : " NOT NULL")}");
        }
        foreach (var r in Rows(IndexesSql)) shape.Add($"index {r[0]} on {r[1]} ({r[2]}){(r[3] is "1" or "True" ? " UNIQUE" : "")}");
        return shape;
    }

    /// <summary>Indexes that cover the same columns of the same table, which is one too many.</summary>
    public IEnumerable<string> Duplicates() => Rows(IndexesSql).GroupBy(r => $"{r[1]} ({r[2]})").Where(g => g.Count() > 1)
        .Select(g => $"{g.Key}: {string.Join(", ", g.Select(r => r[0]))}");

    public abstract void Dispose();

    /// <summary>A SQLite file, opened as the app opens it.</summary>
    public sealed class Sqlite : Target
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("ec-upgrade-").FullName;
        public string File => Path.Combine(_folder, "EveConsole.db");
        public string[] Backups => Directory.GetFiles(_folder, "*_backup_*.db.gz");
        public override string Engine => "sqlite";

        public override AppDbContext Open() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={File}", AppDb.KeepCollectionParameter)
            .AddInterceptors(new DisableForeignKeysInterceptor()).Options);

        protected override string IndexesSql => """
            SELECT l.name, m.name, (SELECT group_concat(name, ', ') FROM (SELECT name FROM pragma_index_info(l.name) ORDER BY seqno)), l."unique"
            FROM sqlite_master m, pragma_index_list(m.name) l WHERE m.type = 'table' AND l.origin = 'c'
            """;

        public override void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_folder, recursive: true); }
            catch (IOException) { /* a temporary folder left behind is not worth failing over */ }
        }
    }

    /// <summary>A database of its own on the server given, so whatever else is there is not touched.</summary>
    public sealed class Postgres : Target
    {
        private readonly string _server, _name = $"ec_upgrade_{Guid.NewGuid():N}";
        public override string Engine => "postgres";
        public string ConnectionString { get; }

        public Postgres(string server)
        {
            _server = server;
            ConnectionString = new NpgsqlConnectionStringBuilder(AppDb.PostgresConnectionString(server)) { Database = _name }.ConnectionString;
            Admin($"CREATE DATABASE \"{_name}\"");
        }

        public override AppDbContext Open() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ConnectionString, AppDb.KeepCollectionParameter)
            .AddInterceptors(new PostgresParameterInterceptor()).Options);

        protected override string IndexesSql => """
            SELECT i.relname::text, t.relname::text,
                   (SELECT string_agg(a.attname, ', ' ORDER BY k.n) FROM unnest(x.indkey) WITH ORDINALITY k(att, n)
                    JOIN pg_attribute a ON a.attrelid = x.indrelid AND a.attnum = k.att), x.indisunique
            FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid JOIN pg_class t ON t.oid = x.indrelid
            WHERE t.relnamespace = 'public'::regnamespace AND NOT x.indisprimary
            """;

        private void Admin(string sql)
        {
            using var conn = new NpgsqlConnection(_server);
            conn.Open();
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.ExecuteNonQuery();
        }

        public override void Dispose()
        {
            using (var mine = new NpgsqlConnection(ConnectionString)) NpgsqlConnection.ClearPool(mine);
            Admin($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
        }
    }
}

internal sealed class Opens(Target target) : IDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext() => target.Open();
}
