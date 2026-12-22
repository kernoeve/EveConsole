using EveConsole.Data;
using Npgsql;

namespace EveConsole.Services;

/// <summary>
/// The background worker's care of a shared PostgreSQL database: keeping anything from stopping the
/// server's own cleanup, and giving back the space when something did.
///
/// <para><b>Why this exists.</b> PostgreSQL never overwrites a row: an update or delete leaves the old
/// version behind, and its cleanup (autovacuum) may only clear versions no open snapshot can still see.
/// One session holding a snapshot for days therefore stops cleanup in EVERY table. Tables this app
/// rewrites constantly â€” market orders, assets, prices, chat state â€” then grow by their whole churn:
/// a PC that crashed while waiting for the lease held one for six days, the database went from 17 GB to
/// 38 GB, and the busiest queries slowed until they timed out on every client. Once the snapshot goes,
/// autovacuum clears the dead rows, but a table's files never shrink by themselves: the space is only
/// reused, and a 5 GB table holding 100 MB of rows stays slow to scan.</para>
///
/// <para><b>What it does</b>, every <see cref="CheckEvery"/>, on whichever client holds the lease:</para>
/// <list type="number">
/// <item>Ends an older build's client that has waited for the lease longer than <see cref="OldWaiterLimit"/>.
/// Builds before this one waited inside <c>pg_advisory_lock</c>, a statement that holds a snapshot for as long
/// as it waits; ended, it simply asks again a tick later, so the snapshot it holds is never older than this.
/// Clients of this build wait without one (see <see cref="WorkerLease"/>).</item>
/// <item>Says so when any other session has held a snapshot longer than <see cref="PinnedAfter"/>, naming where it
/// connects from. It is not ended: what it is doing is unknown, and the connection settings in
/// <see cref="AppDb.PostgresConnectionString"/> already end the abandoned kinds.</item>
/// <item>With nothing in the way, compacts the most bloated table (<c>VACUUM FULL</c>), one per check, largest
/// waste first.</item>
/// </list>
///
/// <para>âš ï¸ Worker only. Ending sessions and rewriting tables are things exactly one client should decide, and
/// the lease already says which.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: StopAsync disposes its token source.")]
public sealed class DatabaseHealthService(AppErrorLogger errorLogger)
{
    private static readonly TimeSpan CheckEvery     = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FirstCheck     = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan OldWaiterLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PinnedAfter    = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A rewrite keeps every row a snapshot open at the time can still see, so it waits until none older than this
    /// is open. Ordinary queries and transactions are far shorter.
    /// </summary>
    private static readonly TimeSpan CompactWhenNoneOlder = TimeSpan.FromMinutes(5);

    /// <summary>
    /// A table is compacted only when this much of it is waste, and most of it. Below that the rewrite â€” which
    /// locks the table while it runs â€” costs more than the space is worth, and autovacuum's reuse of the free space
    /// is enough. âš ï¸ Set high on purpose: a table bloated by a held snapshot reads as 99% waste, while a big table
    /// that retention trims reads around half, and rewriting that one would lock it for minutes to win back
    /// space PostgreSQL is already reusing.
    /// </summary>
    private const long   MinWasteBytes = 256L * 1024 * 1024;
    private const double MinWasteShare = 0.8;

    /// <summary>
    /// How long the rewrite will wait for its lock. âš ï¸ Short on purpose: a rewrite queued behind a slow reader
    /// makes every later reader of that table queue behind IT. Giving up and trying next check costs nothing.
    /// </summary>
    private const string LockTimeout = "5s";

    private const string ApplicationName = "EVE Console maintenance";

    private Task? _loop;
    private CancellationTokenSource? _cts;

    /// <summary>Tables the server would not let this role rewrite, so they are not asked about again this run.</summary>
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);

    /// <summary>The session last reported as holding a snapshot, so a long one is said once, not every check.</summary>
    private int _reportedPin;

    /// <summary>
    /// What each table compacted this run came down to. âš ï¸ Not compacted again until it has grown half as much
    /// again: the waste is an estimate, and one that is wrong for some table must cost one rewrite, not one every
    /// check.
    /// </summary>
    private readonly Dictionary<string, double> _compactedTo = new(StringComparer.Ordinal);

    public void Start()
    {
        if (!DbEngine.IsPostgres || _loop is not null) return;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(async () =>
        {
            // Not at once: a client that has just become the worker has its own start-up to do first.
            try { await Task.Delay(FirstCheck, ct); }
            catch (OperationCanceledException) { return; }

            while (!ct.IsCancellationRequested)
            {
                try { await CheckAsync(ct); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { errorLogger.Log(nameof(DatabaseHealthService), "checking the database's health", ex); }

                try { await Task.Delay(CheckEvery, ct); }
                catch (OperationCanceledException) { return; }
            }
        }, ct);
    }

    /// <summary>Stops, and leaves it startable again. A rewrite under way is cancelled, which the server rolls back.</summary>
    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync();
        if (_loop is not null)
            try { await _loop; } catch (OperationCanceledException) { }

        _cts.Dispose();
        _cts  = null;
        _loop = null;
    }

    /// <summary>One pass: old waiters, then whether anything still holds cleanup up, then at most one table.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        var cs = AppConfig.GetPostgresConnection();
        if (string.IsNullOrWhiteSpace(cs)) return;

        // âš ï¸ Unpooled: the lock timeout set on this session must not travel back into the pool with it.
        var b = new NpgsqlConnectionStringBuilder(AppDb.PostgresConnectionString(cs))
        {
            Pooling         = false,
            ApplicationName = ApplicationName,
        };
        await using var conn = new NpgsqlConnection(b.ConnectionString);
        await conn.OpenAsync(ct);

        await EndOldWaitersAsync(conn, ct);

        var pin = await OldestSnapshotAsync(conn, ct);
        if (pin is not null && pin.Age > PinnedAfter && pin.Pid != _reportedPin)
        {
            _reportedPin = pin.Pid;
            await errorLogger.LogAsync(nameof(DatabaseHealthService), "database cleanup held up",
                $"A session from {pin.Client} ({pin.Application}) has held a snapshot for {pin.Age:d\\.hh\\:mm}, so " +
                $"PostgreSQL cannot clear dead rows from any table until it ends. It is running: {pin.Query}",
                severity: Models.LogSeverity.Warning);
        }

        // Nothing a rewrite could give back while an old snapshot stands: it keeps every row that session can see.
        if (pin is not null && pin.Age > CompactWhenNoneOlder) return;

        await CompactWorstAsync(conn, ct);
    }

    private async Task EndOldWaitersAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = EndOldWaitersSql;
        WorkerLease.AddKeyHalves(cmd);
        cmd.Parameters.AddWithValue("after", OldWaiterLimit);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var line = $"ended a wait for the background lease from {(r.IsDBNull(1) ? "a local client" : r.GetString(1))} " +
                       $"(pid {r.GetInt32(0)}, waiting {r.GetFieldValue<TimeSpan>(2):d\\.hh\\:mm}): an older EVE Console " +
                       "waits in a way that stops the database cleaning up, and asks again by itself â€” update that PC" +
                       (r.GetBoolean(3) ? "" : " â€” the server refused");
            if (AppRuntime.IsHeadless) await Console.Error.WriteLineAsync($"EVE Console: {line}");
            ServiceLog.Write(line);
        }
    }

    /// <summary>
    /// Sessions waiting longer than <c>@after</c> for the lease key, which only an older build does â€” this one never
    /// waits inside a statement. Ended, and said which.
    /// </summary>
    internal const string EndOldWaitersSql = """
        SELECT a.pid, host(a.client_addr), now() - a.query_start, pg_terminate_backend(a.pid)
        FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid
        WHERE l.locktype = 'advisory' AND NOT l.granted AND l.objsubid = 1
          AND l.classid = @hi AND l.objid = @lo
          AND a.pid <> pg_backend_pid()
          AND a.query_start < now() - @after
        """;

    private sealed record Pin(int Pid, string Client, string Application, TimeSpan Age, string Query);

    /// <summary>The client session that has held a snapshot longest, if any does.</summary>
    private static async Task<Pin?> OldestSnapshotAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = OldestSnapshotSql;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new Pin(
            r.GetInt32(0),
            r.IsDBNull(1) ? "this server" : r.GetString(1),
            r.IsDBNull(2) || r.GetString(2).Length == 0 ? "no name" : r.GetString(2),
            r.GetFieldValue<TimeSpan>(3),
            r.IsDBNull(4) ? "" : r.GetString(4));
    }

    /// <summary>
    /// The client session whose snapshot is oldest, from the start of its transaction. Server processes are left
    /// out: autovacuum's own snapshot is short and is the cleanup itself.
    /// </summary>
    internal const string OldestSnapshotSql = """
        SELECT a.pid, host(a.client_addr), a.application_name,
               now() - coalesce(a.xact_start, a.query_start) AS age,
               left(regexp_replace(a.query, '\s+', ' ', 'g'), 120)
        FROM pg_stat_activity a
        WHERE a.backend_xmin IS NOT NULL
          AND a.backend_type = 'client backend'
          AND a.pid <> pg_backend_pid()
          AND a.datname = current_database()
        ORDER BY age(a.backend_xmin) DESC
        LIMIT 1
        """;

    /// <summary>
    /// Each table's size against what its live rows need, heap and TOAST apart.
    ///
    /// <para>The heap needs about its row count times the average row (from the planner's statistics) plus each
    /// row's header and line pointer. TOAST stores long values as chunks of at most about 2 KB, four to a page.
    /// Both lean high â€” a null column or a short last chunk takes less than counted â€” so the waste they find is if
    /// anything too little. A table with no statistics yet is skipped: no estimate is better than a wrong one
    /// that rewrites it.</para>
    /// </summary>
    internal const string TableWasteSql = """
        WITH w AS (
            SELECT tablename, sum(avg_width)::float8 AS width
            FROM pg_stats WHERE schemaname = 'public'
            GROUP BY tablename)
        SELECT c.relname,
               pg_relation_size(c.oid)::float8                    AS heap,
               c.reltuples::float8 * (w.width + 32)               AS heap_need,
               coalesce(pg_relation_size(t.oid), 0)::float8       AS toast,
               CASE WHEN t.oid IS NULL THEN 0
                    WHEN t.reltuples < 0 THEN pg_relation_size(t.oid)   -- never counted: assume none of it is waste
                    ELSE t.reltuples * 2048 END::float8            AS toast_need
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'public'
        JOIN w ON w.tablename = c.relname
        LEFT JOIN pg_class t ON t.oid = c.reltoastrelid
        WHERE c.relkind = 'r' AND c.reltuples >= 0
        """;

    /// <summary>How much of a table is waste, by <see cref="TableWasteSql"/>'s estimate with a 30% margin.</summary>
    internal static (double Waste, double Total) WasteOf(double heap, double heapNeed, double toast, double toastNeed)
    {
        var total = heap + toast;
        var need  = (heapNeed + toastNeed) * 1.3 + 2 * 8192;
        return (Math.Max(0, total - need), total);
    }

    /// <summary>Whether a table that size, with that much waste, is worth locking for a rewrite.</summary>
    internal static bool WorthCompacting(double waste, double total) =>
        waste >= MinWasteBytes && total > 0 && waste / total >= MinWasteShare;

    private async Task CompactWorstAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        string? table = null;
        double  waste = 0, total = 0;

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = TableWasteSql;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var name = r.GetString(0);
                if (_refused.Contains(name)) continue;

                var (w, t) = WasteOf(r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4));
                if (_compactedTo.TryGetValue(name, out var was) && t < was * 1.5) continue;
                if (WorthCompacting(w, t) && w > waste) (table, waste, total) = (name, w, t);
            }
        }
        if (table is null) return;

        var quoted = "\"" + table.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var line   = $"compacting {table}: {Gb(total)} on disk, about {Gb(waste)} of it dead rows";
        if (AppRuntime.IsHeadless) await Console.Error.WriteLineAsync($"EVE Console: {line}");
        ServiceLog.Write(line);

        try
        {
            await using (var set = conn.CreateCommand())
            {
                set.CommandText = $"SET lock_timeout = '{LockTimeout}'";
                await set.ExecuteNonQueryAsync(ct);
            }

            var started = DateTimeOffset.UtcNow;
            await using (var vac = conn.CreateCommand())
            {
                // âš ï¸ No command timeout: rewriting a few gigabytes takes as long as it takes, and abandoning it
                // part way throws the work away. Not in a transaction â€” VACUUM refuses to run in one.
                vac.CommandText    = $"VACUUM (FULL, ANALYZE) {quoted}"; // NOSONAR - VACUUM takes no parameters; the name is from pg_class, quoted as an identifier
                vac.CommandTimeout = 0;
                await vac.ExecuteNonQueryAsync(ct);
            }

            await using var size = conn.CreateCommand();
            size.CommandText = "SELECT pg_total_relation_size(@t::regclass)::float8";
            size.Parameters.AddWithValue("t", quoted);
            var after = (double)(await size.ExecuteScalarAsync(ct) ?? 0d);
            _compactedTo[table] = after;

            line = $"compacted {table} from {Gb(total)} to {Gb(after)} in {(DateTimeOffset.UtcNow - started).TotalSeconds:0} s";
            if (AppRuntime.IsHeadless) await Console.Error.WriteLineAsync($"EVE Console: {line}");
            ServiceLog.Write(line);
            await errorLogger.LogAsync(nameof(DatabaseHealthService), $"compacting {table}", line, severity: Models.LogSeverity.Note);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            ServiceLog.Write($"did not compact {table}: it was busy, and will be tried again");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            _refused.Add(table);
            await errorLogger.LogAsync(nameof(DatabaseHealthService), $"compacting {table}",
                $"The database would not let this login compact {table} ({Gb(waste)} of dead rows): only the table's " +
                "owner may. Run VACUUM FULL on it as the owner, or make this login its owner.",
                severity: Models.LogSeverity.Warning);
        }
    }

    private static string Gb(double bytes) =>
        bytes >= 1024d * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):0.0} GB" : $"{bytes / (1024d * 1024):0} MB";
}
