using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Text.RegularExpressions;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Services;
using Microsoft.Data.Sqlite;
using Npgsql;
using SQLitePCL;

namespace EveConsole.Agent.Tools.Data;

/// <summary>What a query came back with, cut at the row limit it was run under.</summary>
public sealed record QueryRows(string[] Columns, List<object?[]> Rows, bool Truncated);

/// <summary>A query that was not run, or was stopped: the message is for the model that wrote it, in English.</summary>
public sealed class QueryRefusedException(string message, string shown) : Exception(message)
{
    /// <summary>The same for a person, in the interface language.</summary>
    public string Shown => shown;

    internal static QueryRefusedException NoTable(string table) =>
        new($"Query not run — no such table: {table}.", string.Format(AlarmsText.QueryNoTable, table));
}

/// <summary>
/// Runs a statement written by a model, inside the app or out of it, so that it can only read, only what
/// <see cref="AgentSchema"/> lists, and only for so long.
///
/// <para>⚠️ The engine holds it to that, not the text. <see cref="ReadOnlySql"/> looks at the words first, for an answer
/// the model can use; but it sees names after FROM and JOIN only, and "SELECT 1; DELETE ..." begins with SELECT. SQLite
/// opens the file read-only and is asked about every table and column as it compiles; PostgreSQL gets one statement in a
/// read-only transaction, and its own plan says which tables it would read.</para>
///
/// <para>⚠️ Columns holding a token or a secret (<see cref="AgentSchema.IsSecret"/>) sit in tables worth asking about, so
/// the table stays and the column goes: null on SQLite, and on PostgreSQL not there at all.</para>
/// </summary>
public static partial class ReadOnlyQuery
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    /// <param name="checkNames">Whether an unknown table is answered with the nearest real ones before the engine is asked. That goes by the
    /// words, and takes the FROM in EXTRACT(HOUR FROM x) for a table's: off for a query that is not a model's to put right.</param>
    /// <exception cref="QueryRefusedException">It may not run, or ran too long.</exception>
    public static async Task<QueryRows> RunAsync(string sql, AgentSchema? schema, int maxRows, TimeSpan? timeout = null, bool checkNames = true, CancellationToken ct = default)
    {
        // Without the list there is no telling what may be read.
        if (schema is null) throw new QueryRefusedException("Query not run — the database's tables are not known yet.", AlarmsText.QueryNoSchema);
        if (ReadOnlySql.Reject(sql, checkNames ? schema : null) is { } complaint) throw new QueryRefusedException(complaint, AlarmsText.QueryNotAvailable);

        var limit = timeout ?? DefaultTimeout;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(limit);
        try
        {
            // ⚠️ On the pool. SQLite's driver is synchronous under its async names, and the caller may be the UI thread.
            return DbEngine.IsPostgres
                ? await Task.Run(() => PostgresAsync(sql, schema, maxRows, stop.Token), stop.Token)
                : await Task.Run(() => Sqlite(sql, schema, maxRows, stop.Token), stop.Token);
        }
        catch (Exception) when (!ct.IsCancellationRequested && stop.IsCancellationRequested)
        {
            throw new QueryRefusedException($"Query stopped after {limit.TotalSeconds:0} seconds. Narrow it: a shorter period, fewer owners, or a filter on an indexed column.",
                string.Format(AlarmsText.QueryTooLong, limit.TotalSeconds));
        }
        // SQLite says "interrupted", whoever it was that gave up.
        catch (SqliteException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
    }

    // ── SQLite ───────────────────────────────────────────────────────────────

    private static QueryRows Sqlite(string sql, AgentSchema schema, int maxRows, CancellationToken ct)
    {
        var target = new SqliteConnectionStringBuilder(SqliteMaintenance.ConnectionString(AppConfig.GetDbPath())) { Mode = SqliteOpenMode.ReadOnly };
        using var conn = new SqliteConnection(target.ConnectionString);
        conn.Open();

        var gate = new Gate(schema);
        raw.sqlite3_set_authorizer(conn.Handle, gate.Ask, null);
        // Disposed before the connection is, and that waits for a call under way: never an interrupt on a closed handle.
        using var interrupt = ct.Register(() => raw.sqlite3_interrupt(conn.Handle));

        // The driver would run them one after another and give the first one's rows: an answer to half the question.
        if (Statements(conn.Handle!, sql) > 1) throw gate.Refused ?? new("Query not run — one statement at a time.", AlarmsText.QueryOneStatement);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        try
        {
            using var rdr = cmd.ExecuteReader();
            return Read(rdr, maxRows, ct);
        }
        catch (SqliteException) when (gate.Refused is { } what)
        {
            throw what;
        }
    }

    /// <summary>How many statements the text holds, as SQLite reads it, up to the first it will not compile: running it says why.</summary>
    private static int Statements(sqlite3 db, string sql)
    {
        var count = 0;
        while (!string.IsNullOrWhiteSpace(sql))
        {
            var fine = raw.sqlite3_prepare_v2(db, sql, out var statement, out sql) == raw.SQLITE_OK;
            using (statement)
                if (!fine) return count + 1;
                else if (!statement.IsInvalid) count++;   // nothing but a remark compiles to nothing
        }
        return count;
    }

    /// <summary>SQLite asks this about every table, column and function as it compiles a statement.</summary>
    private sealed class Gate(AgentSchema schema)
    {
        public QueryRefusedException? Refused { get; private set; }

        public int Ask(object user, int action, string first, string second, string database, string source)
        {
            switch (action)
            {
                case raw.SQLITE_SELECT or raw.SQLITE_RECURSIVE:
                    return raw.SQLITE_OK;

                case raw.SQLITE_FUNCTION when !"load_extension".Equals(second, StringComparison.OrdinalIgnoreCase):
                    return raw.SQLITE_OK;

                // No column: only that the rows are there, as count(*) wants. It says so of a WITH's own names too, so
                // only a name known to be kept back is refused.
                case raw.SQLITE_READ when string.IsNullOrEmpty(second):
                    return schema.IsHidden(first) ? Refuse(QueryRefusedException.NoTable(first)) : raw.SQLITE_OK;

                case raw.SQLITE_READ when schema.Has(first):
                    return AgentSchema.IsSecret(first, second) ? raw.SQLITE_IGNORE : raw.SQLITE_OK;

                case raw.SQLITE_READ:
                    return Refuse(QueryRefusedException.NoTable(first));

                default:
                    return Refuse(new("Query not run — only reading is allowed.", AlarmsText.QueryReadOnly));
            }
        }

        private int Refuse(QueryRefusedException why)
        {
            Refused ??= why;
            return raw.SQLITE_DENY;
        }
    }

    // ── PostgreSQL ───────────────────────────────────────────────────────────

    private static async Task<QueryRows> PostgresAsync(string sql, AgentSchema schema, int maxRows, CancellationToken ct)
    {
        sql = WithoutSecrets(AppDb.CaseInsensitiveLike(sql), schema);

        await using var conn = (NpgsqlConnection)AppDb.Connect();
        await conn.OpenAsync(ct);
        // Never committed, so whatever the statement did to the session's settings ends with it too.
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var only = new NpgsqlCommand("SET TRANSACTION READ ONLY", conn, tx)) await only.ExecuteNonQueryAsync(ct);

        await using (var plan = One("EXPLAIN (VERBOSE, FORMAT JSON) " + sql, conn, tx))
        await using (var rdr = await plan.ExecuteReaderAsync(ct))
        {
            if (!await rdr.ReadAsync(ct)) throw new QueryRefusedException("Query not run — the database gave no plan for it.", AlarmsText.QueryNoPlan);
            using var doc = JsonDocument.Parse(rdr.GetString(0));
            if (Relations(doc.RootElement).FirstOrDefault(r => r.Schema is "pg_catalog" or "information_schema" || !schema.Has(r.Table)) is { Table: { } table })
                throw QueryRefusedException.NoTable(table);
        }

        await using var batch = One(sql, conn, tx);
        await using var rows = await batch.ExecuteReaderAsync(ct);
        return await ReadAsync(rows, maxRows, ct);
    }

    /// <summary>⚠️ As a batch of one. A command would be cut at each semicolon and every part run: "SELECT 1; COMMIT;
    /// DELETE ..." gets out of a read-only transaction. A batch's entry may hold one statement, and the server refuses a second.</summary>
    private static NpgsqlBatch One(string sql, NpgsqlConnection conn, NpgsqlTransaction tx) =>
        new(conn, tx) { BatchCommands = { new NpgsqlBatchCommand(sql.TrimEnd().TrimEnd(';')) } };

    private static IEnumerable<(string? Schema, string Table)> Relations(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in node.EnumerateArray())
                foreach (var r in Relations(item)) yield return r;
            yield break;
        }

        if (node.ValueKind != JsonValueKind.Object) yield break;
        if (node.TryGetProperty("Relation Name", out var name))
            yield return (node.TryGetProperty("Schema", out var s) ? s.GetString() : null, name.GetString() ?? "");
        foreach (var part in node.EnumerateObject())
            foreach (var r in Relations(part.Value)) yield return r;
    }

    /// <summary>
    /// Puts the tables with a secret in them behind a WITH of the same name that leaves the secret out. Every mention in
    /// the statement, however it is written, then means that; the table itself is only reached by naming the schema.
    /// </summary>
    internal static string WithoutSecrets(string sql, AgentSchema schema)
    {
        var named = schema.TablesWithSecrets.Where(t => sql.Contains(t.Table, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 0) return sql;
        if (SchemaName.IsMatch(sql)) throw new QueryRefusedException("Query not run — name tables without their schema.", AlarmsText.QueryNoSchemaNames);

        var safe = string.Join(", ", named.Select(t =>
            $"\"{t.Table}\" AS NOT MATERIALIZED (SELECT {string.Join(", ", t.Shown.Select(c => $"\"{c}\""))} FROM public.\"{t.Table}\")"));

        var with = StartsWith.Match(sql);
        return with.Success
            ? $"WITH{with.Groups[1].Value} {safe}, {sql[with.Length..]}"
            : $"WITH {safe} {sql}";
    }

    [GeneratedRegex(@"^\s*WITH\b(\s+RECURSIVE\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex StartsWith { get; }

    // public.x, "public".x, public /* ... */ .x; not the word in a string, as in a contract's availability.
    [GeneratedRegex(@"\bpublic\b""?\s*(?:\.|/\*|--)", RegexOptions.IgnoreCase)]
    private static partial Regex SchemaName { get; }

    // ── Both ─────────────────────────────────────────────────────────────────

    private static QueryRows Read(DbDataReader rdr, int maxRows, CancellationToken ct)
    {
        var rows = new List<object?[]>();
        while (rows.Count < maxRows && rdr.Read()) rows.Add(Row(rdr));
        ct.ThrowIfCancellationRequested();
        return new QueryRows(Names(rdr), rows, rows.Count == maxRows && rdr.Read());
    }

    private static async Task<QueryRows> ReadAsync(DbDataReader rdr, int maxRows, CancellationToken ct)
    {
        var rows = new List<object?[]>();
        while (rows.Count < maxRows && await rdr.ReadAsync(ct)) rows.Add(Row(rdr));
        return new QueryRows(Names(rdr), rows, rows.Count == maxRows && await rdr.ReadAsync(ct));
    }

    private static object?[] Row(DbDataReader rdr)
    {
        var row = new object?[rdr.FieldCount];
        for (var i = 0; i < row.Length; i++) row[i] = rdr.IsDBNull(i) ? null : rdr.GetValue(i);
        return row;
    }

    private static string[] Names(DbDataReader rdr) => [.. Enumerable.Range(0, rdr.FieldCount).Select(rdr.GetName)];
}
