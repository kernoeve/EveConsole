using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace EveConsole.Data;

/// <summary>
/// What a database really has: every table, column and index, read from the database itself.
///
/// <para>The engine is the context's own, not <c>DbEngine</c>: copying a SQLite database to a server
/// builds a PostgreSQL schema while the app is still running on SQLite.</para>
/// </summary>
public sealed class SchemaCatalog
{
    /// <param name="Type">As the engine declares it: <c>INTEGER</c>, <c>character varying(100)</c>.</param>
    /// <param name="Fixed">Part of the primary key or of an index, so it cannot simply be dropped.</param>
    public sealed record Column(string Table, string Name, string Type, bool Nullable, bool Fixed);

    /// <summary>Tables, each with its columns by name.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, Column>> Tables { get; }

    /// <summary>Indexes by name; those that only back a primary key or a unique constraint are left out.</summary>
    public IReadOnlySet<string> Indexes { get; }

    private SchemaCatalog(List<Column> columns, HashSet<string> indexes)
    {
        Tables = columns.GroupBy(c => c.Table, StringComparer.Ordinal).ToDictionary(
            g => g.Key,
            IReadOnlyDictionary<string, Column> (g) => g.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase),
            StringComparer.Ordinal);
        Indexes = indexes;
    }

    public bool Has(string table) => Tables.ContainsKey(table);

    public Column? Find(string table, string column) =>
        Tables.TryGetValue(table, out var columns) && columns.TryGetValue(column, out var found) ? found : null;

    /// <summary>Reads it over the context's connection, inside its transaction when it has one.</summary>
    public static SchemaCatalog Read(DbContext db)
    {
        db.Database.OpenConnection();
        try
        {
            var columns = new List<Column>();
            foreach (var r in Rows(db, db.Database.IsNpgsql() ? PostgresColumns : SqliteColumns))
                columns.Add(new Column((string)r[0], (string)r[1], (string)r[2],
                    Nullable: Convert.ToInt64(r[3]) != 0, Fixed: Convert.ToInt64(r[4]) != 0));

            return new SchemaCatalog(columns, Rows(db, db.Database.IsNpgsql() ? PostgresIndexes : SqliteIndexes)
                .Select(r => (string)r[0]).ToHashSet(StringComparer.Ordinal));
        }
        finally { db.Database.CloseConnection(); }
    }

    private static List<object[]> Rows(DbContext db, string sql)
    {
        using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        cmd.CommandText = sql;
        var rows = new List<object[]>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            rows.Add(row);
        }
        return rows;
    }

    // A primary key column of SQLite may be declared without NOT NULL and still never be null.
    private const string SqliteColumns = """
        SELECT m.name, c.name, upper(c.type),
               CASE WHEN c."notnull" = 1 OR c.pk > 0 THEN 0 ELSE 1 END,
               CASE WHEN c.pk > 0 OR EXISTS (SELECT 1 FROM pragma_index_list(m.name) l, pragma_index_info(l.name) i
                                             WHERE i.name = c.name) THEN 1 ELSE 0 END
        FROM sqlite_master m, pragma_table_info(m.name) c
        WHERE m.type = 'table' AND m.name NOT LIKE 'sqlite~_%' ESCAPE '~'
        """;

    private const string SqliteIndexes = "SELECT name FROM sqlite_master WHERE type = 'index' AND sql IS NOT NULL";

    private const string PostgresColumns = """
        SELECT t.relname::text, a.attname::text, format_type(a.atttypid, a.atttypmod),
               CASE WHEN a.attnotnull THEN 0 ELSE 1 END,
               CASE WHEN EXISTS (SELECT 1 FROM pg_index x WHERE x.indrelid = t.oid AND a.attnum = ANY (x.indkey)) THEN 1 ELSE 0 END
        FROM pg_class t JOIN pg_attribute a ON a.attrelid = t.oid
        WHERE t.relnamespace = to_regnamespace(current_schema()) AND t.relkind IN ('r', 'p')
          AND a.attnum > 0 AND NOT a.attisdropped
        """;

    private const string PostgresIndexes = """
        SELECT i.relname::text
        FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid
        WHERE i.relnamespace = to_regnamespace(current_schema())
          AND NOT EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conindid = x.indexrelid)
        """;
}
