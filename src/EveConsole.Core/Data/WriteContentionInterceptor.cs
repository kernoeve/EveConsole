using System.Collections.Concurrent;
using System.Data.Common;
using EveConsole.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace EveConsole.Data;

/// <summary>
/// Names the statement that was holding the write lock when someone else failed to get it.
///
/// <para><b>Why this exists.</b> SQLite allows one writer at a time, and
/// <see cref="DisableForeignKeysInterceptor"/> sets <c>busy_timeout = 30000</c> — so a
/// "database is locked" here is not mild contention, it means a writer held the lock for THIRTY
/// SECONDS or more. The error log recorded every victim of that and never the cause: a dozen
/// services reporting they could not write, and nothing saying who would not let go.</para>
///
/// <para>Two things are recorded, both of them genuine faults rather than diagnostics:</para>
/// <list type="bullet">
/// <item>A write that ran long enough to be the blocker, with its statement.</item>
/// <item>A failure to acquire the lock, together with whatever write was still in flight at that
/// moment and how long it had been running.</item>
/// </list>
///
/// <para>⚠️ A wait of about 30 s means a holder ran that long. A wait of nearly zero means
/// something else entirely: a transaction that read first and then tried to upgrade to a write
/// after another connection had written. SQLite fails that immediately and the busy timeout does
/// not apply, so the two look identical in the log without the duration. That is why the wait is
/// always reported.</para>
/// </summary>
public sealed class WriteContentionInterceptor(AppErrorLogger log)
    : DbCommandInterceptor, IDbTransactionInterceptor
{
    /// <summary>A write slower than this is reported on its own, without waiting for a victim.
    /// Well past anything this app does legitimately.</summary>
    private const int SlowWriteMs = 5_000;

    /// <summary>⚠️ The logger writes to the database, so logging a slow write would intercept the
    /// log's own INSERT and, if that were also slow, log again. Set while logging.</summary>
    private static readonly AsyncLocal<bool> Logging = new();

    private sealed record InFlight(string Sql, DateTimeOffset StartedAt, bool IsWrite);

    /// <summary>
    /// Statements that started more than <paramref name="olderThan"/> ago and have not finished.
    ///
    /// <para>For whoever is asking why the write-ahead log will not drain. A passive checkpoint
    /// cannot reclaim past the oldest snapshot still in use, so a read that never finishes pins
    /// the log open — and unlike a slow write, nothing ever reports it, because from the outside
    /// it simply has not returned yet.</para>
    /// </summary>
    public static string DescribeLongRunning(TimeSpan olderThan)
    {
        var now    = AppClock.UtcNow;
        var cutoff = now - olderThan;

        var stuck = Running.Values.Where(v => v.StartedAt < cutoff)
            .OrderBy(v => v.StartedAt).Take(3)
            .Select(v => $"statement {(now - v.StartedAt).TotalSeconds:N0}s and counting: {v.Sql}")
            .ToList();

        // ⚠️ Open transactions matter more than running statements, and were the missing half.
        // A transaction with nothing currently executing still holds the write lock and still
        // pins the log — so everyone queues behind it, nothing can be reclaimed, and there is not
        // one long statement anywhere to find. Measured exactly that: the log at 787 MB, the lock
        // held for thirty seconds at a time, and "no statement has been in flight that long".
        // Transaction timing alone did not catch it either, because that reports on COMMIT and
        // the commit is what never came.
        stuck.AddRange(OpenTransactions().Where(started => started < cutoff)
            .OrderBy(started => started).Take(3)
            .Select(started => $"TRANSACTION open {(now - started).TotalSeconds:N0}s with nothing running in it"));

        return stuck.Count == 0
            ? "Nothing has been in flight or open that long."
            : string.Join("  |  ", stuck);
    }

    /// <summary>How long the oldest open transaction has been open, or zero if none.</summary>
    public static TimeSpan OldestOpenTransaction()
    {
        var open = OpenTransactions();
        if (open.Count == 0) return TimeSpan.Zero;
        return AppClock.UtcNow - open.Min();
    }

    /// <summary>
    /// When each transaction still open began.
    ///
    /// <para>⚠️ A transaction disposed without a commit or a rollback (an <c>await using</c> left
    /// early: nothing to change) is rolled back by SQLite and gone, but no interceptor hears of
    /// it, so its entry stayed here for good. Thirty seconds later the checkpoint pass reported a
    /// write transaction left open, and the error log blamed a lock nobody held. A transaction
    /// that has finished, however it finished, no longer has a connection, and is dropped.</para>
    /// </summary>
    private static List<DateTimeOffset> OpenTransactions()
    {
        foreach (var (id, open) in Transactions)
            if (!open.Transaction.TryGetTarget(out var tx) || tx.Connection is null)
                Transactions.TryRemove(id, out _);
        return [.. Transactions.Values.Select(t => t.StartedAt)];
    }

    private static readonly ConcurrentDictionary<Guid, InFlight> Running = new();
    private sealed record OpenTransaction(DateTimeOffset StartedAt, WeakReference<DbTransaction> Transaction);
    private static readonly ConcurrentDictionary<Guid, OpenTransaction> Transactions = new();

    // ── Commands ─────────────────────────────────────────────────────────────

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    { Track(command, eventData); return result; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken ct = default)
    { Track(command, eventData); return ValueTask.FromResult(result); }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    { Track(command, eventData); return result; }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken ct = default)
    { Track(command, eventData); return ValueTask.FromResult(result); }

    public override DbDataReader ReaderExecuted(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    { Done(eventData); return result; }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
        CancellationToken ct = default)
    { Done(eventData); return ValueTask.FromResult(result); }

    public override int NonQueryExecuted(
        DbCommand command, CommandExecutedEventData eventData, int result)
    { Done(eventData); return result; }

    public override ValueTask<int> NonQueryExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, int result,
        CancellationToken ct = default)
    { Done(eventData); return ValueTask.FromResult(result); }

    // ⚠️ A cancelled statement ends here, not in CommandFailed. Without these it stayed "in flight"
    // for good, and every later report listed it as running for minutes and counting.
    public override void CommandCanceled(DbCommand command, CommandEndEventData eventData)
        => Running.TryRemove(eventData.CommandId, out _);

    public override Task CommandCanceledAsync(
        DbCommand command, CommandEndEventData eventData, CancellationToken ct = default)
    { Running.TryRemove(eventData.CommandId, out _); return Task.CompletedTask; }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
        => Failed(command, eventData);

    public override Task CommandFailedAsync(
        DbCommand command, CommandErrorEventData eventData, CancellationToken ct = default)
    { Failed(command, eventData); return Task.CompletedTask; }

    // ── Transactions ─────────────────────────────────────────────────────────
    //
    // The lock is held from a transaction's first write until it commits, so a transaction of many
    // quick statements blocks for as long as all of them together. Timing commands alone would
    // report every one of them as fast and never explain the wait.

    // ⚠️ Started takes the CONNECTION first and the transaction last, unlike Committed and
    // RolledBack which take the transaction first. Declaring it the obvious way still COMPILES:
    // the method just stops implementing the interface member, EF's default no-op runs instead,
    // and the instrumentation reports nothing while looking entirely correct. That is how the
    // first version of this file shipped past a clean build — caught by asking the interface map
    // which method actually runs, not by reading it.
    public DbTransaction TransactionStarted(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        Transactions[eventData.TransactionId] = new OpenTransaction(AppClock.UtcNow, new WeakReference<DbTransaction>(result));
        return result;
    }

    public ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
        CancellationToken ct = default)
    {
        Transactions[eventData.TransactionId] = new OpenTransaction(AppClock.UtcNow, new WeakReference<DbTransaction>(result));
        return ValueTask.FromResult(result);
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
        => EndTransaction(eventData.TransactionId, "committed");

    public Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken ct = default)
    { EndTransaction(eventData.TransactionId, "committed"); return Task.CompletedTask; }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
        => EndTransaction(eventData.TransactionId, "rolled back");

    public Task TransactionRolledBackAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken ct = default)
    { EndTransaction(eventData.TransactionId, "rolled back"); return Task.CompletedTask; }

    private void EndTransaction(Guid id, string how)
    {
        if (!Transactions.TryRemove(id, out var open)) return;

        var held = AppClock.UtcNow - open.StartedAt;
        if (held.TotalMilliseconds < SlowWriteMs || Logging.Value) return;

        ReportSlow("slow transaction",
            $"A transaction {how} after {held.TotalSeconds:N1}s. Anything else trying to write " +
            $"was queued behind it for that whole time.");
    }

    // ── Bookkeeping ──────────────────────────────────────────────────────────

    private static void Track(DbCommand command, CommandEventData eventData)
    {
        if (Logging.Value) return;
        Running[eventData.CommandId] =
            new InFlight(Trim(command.CommandText), AppClock.UtcNow, IsWrite(command.CommandText));
    }

    /// <summary>
    /// The last write that held the lock long enough to be worth blaming, and when it let go.
    ///
    /// <para>⚠️ Without this the blocked report names a fellow victim. Everything queued behind
    /// one long holder fails at the same moment — SQLite releases them all when it finishes — so
    /// by the time any of them reports, the holder is no longer in flight and the oldest write
    /// still running is just another victim that had been waiting equally long. Fourteen reports
    /// in one burst each blamed a different one-row UPDATE, and the actual holder, a checkpoint,
    /// appeared in none of them.</para>
    /// </summary>
    private static volatile Held? LastLongHold;

    private sealed record Held(string Sql, double Seconds, DateTimeOffset EndedAt);

    private void Done(CommandExecutedEventData eventData)
    {
        if (!Running.TryRemove(eventData.CommandId, out var entry)) return;
        if (Logging.Value || !entry.IsWrite) return;
        if (eventData.Duration.TotalMilliseconds < SlowWriteMs) return;

        LastLongHold = new Held(entry.Sql, eventData.Duration.TotalSeconds, AppClock.UtcNow);

        ReportSlow("slow write",
            $"Held the write lock {eventData.Duration.TotalSeconds:N1}s: {entry.Sql}");
    }

    private void Failed(DbCommand command, CommandErrorEventData eventData)
    {
        Running.TryRemove(eventData.CommandId, out _);

        // Only lock contention. Everything else already reports itself where it happened.
        if (eventData.Exception is not SqliteException { SqliteErrorCode: 5 or 6 } || Logging.Value)
            return;

        var waited = eventData.Duration.TotalSeconds;
        var began  = AppClock.UtcNow - eventData.Duration;

        // ⚠️ A holder that finished DURING our wait is the better answer, and is checked first.
        // The queue behind a long holder is released all at once, so a report written afterwards
        // finds only fellow victims still in flight — see LastLongHold.
        var finished = LastLongHold is { } h && h.EndedAt >= began ? h : null;

        // Otherwise whatever is still running: with one writer at a time, the oldest in-flight
        // write is the candidate. Only trusted when it actually predates our wait — one that
        // started alongside us was queued alongside us and blocked nothing.
        var holder = finished is not null ? null
            : Running.Values.Where(v => v.IsWrite && v.StartedAt < began)
                .OrderBy(v => v.StartedAt).FirstOrDefault();

        var blocker =
            finished is not null
                ? $"Blocked by a write that held the lock {finished.Seconds:N1}s and released it " +
                  $"{(AppClock.UtcNow - finished.EndedAt).TotalSeconds:N1}s ago: {finished.Sql}"
          : holder is not null
                ? $"Blocked by a write running {(AppClock.UtcNow - holder.StartedAt).TotalSeconds:N1}s " +
                  $"by then: {holder.Sql}"
          : "No holder identified — it had already finished without being slow enough to record, " +
            "or this was a transaction upgrading from a read to a write, which SQLite refuses " +
            "immediately rather than waiting. " + DescribeLongRunning(TimeSpan.FromSeconds(5));

        Report("blocked",
            $"Waited {waited:N1}s then gave up. {blocker} Wanted: {Trim(command.CommandText)}");
    }

    // Slow, but it went through: for whoever is looking into it. Giving up is an error.
    private void ReportSlow(string context, string message) => Report(context, message, slow: true);

    private void Report(string context, string message, bool slow = false)
    {
        Logging.Value = true;
        try
        {
            if (slow) log.Debug("SqliteWriteLock", context, message);
            else      log.Log("SqliteWriteLock", context, message, null);
        }
        catch { /* diagnostics must never be the reason something fails */ }
        finally { Logging.Value = false; }
    }

    /// <summary>Whether a statement takes the write lock. BEGIN is included: a transaction opened
    /// IMMEDIATE takes it up front, and one that upgrades takes it at its first write.</summary>
    private static bool IsWrite(string sql)
    {
        foreach (var verb in new[] { "INSERT", "UPDATE", "DELETE", "CREATE", "DROP", "ALTER",
                                     "VACUUM", "REPLACE", "PRAGMA wal_checkpoint", "BEGIN" })
            if (sql.Contains(verb, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Enough of the statement to recognise it, without pasting a bulk insert into the
    /// error log. Parameters are deliberately not included — they are values, and some are
    /// tokens.</summary>
    private static string Trim(string sql)
    {
        var flat = sql.Replace("\r", " ").Replace("\n", " ");
        while (flat.Contains("  ")) flat = flat.Replace("  ", " ");
        flat = flat.Trim();
        return flat.Length <= 300 ? flat : flat[..300] + " …";
    }
}
