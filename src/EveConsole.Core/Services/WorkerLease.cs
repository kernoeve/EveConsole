using System.Data.Common;
using EveConsole.Data;
using EveConsole.Models;
using Npgsql;

namespace EveConsole.Services;

/// <summary>
/// Decides whether THIS process is the one that does the background work.
///
/// <para>Several clients may now be pointed at one PostgreSQL database, and exactly one of them
/// must poll ESI, recalculate build costs, take the backups and update the schema. Everything
/// else runs read-only. This class is the whole of that decision; the services themselves know
/// nothing about it beyond being started and stopped.</para>
///
/// <para><b>First come, keeps it.</b> Whoever acquires the lease holds it until it exits, and
/// releases cleanly on the way out so the next tick elsewhere picks it up. There is no preemption
/// and no priority, which is what makes the behaviour predictable: a worker started at boot is
/// running before any desktop client opens, and therefore wins without any rule saying it should.
/// </para>
///
/// <para>⚠️ On SQLite this is always true and does nothing. <see cref="SingleInstance"/> still
/// holds an exclusive handle on a file beside the database there, so a second process cannot
/// exist to contend with — and a lease among one candidate is a constant, not a decision.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public sealed class WorkerLease(AppErrorLogger errorLogger)
{
    /// <summary>
    /// How often a holder proves it still holds, and a contender tries to take over.
    ///
    /// <para>This IS the failover latency: a worker that dies is replaced within one tick. Thirty
    /// seconds because the cost of being wrong is small in both directions — a poll delayed by
    /// half a minute is invisible, and the statement itself is a single-row UPDATE.</para>
    /// </summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often a client waiting its turn asks whether its turn has come. This is the failover
    /// latency once the holder has gone: short, because the question is one cheap statement.
    /// </summary>
    private static readonly TimeSpan TurnTick = TimeSpan.FromSeconds(5);

    /// <summary>
    /// What every session of the lease calls itself, holder and those in line alike, so each can
    /// see the others and their order in <c>pg_stat_activity</c>. See <see cref="TakeTurnSql"/>.
    /// </summary>
    internal const string LeaseApplicationName = "EVE Console lease";

    /// <summary>
    /// The key <see cref="SingleInstance"/> used when it locked the whole application, kept rather
    /// than replaced.
    ///
    /// <para>An older build takes this lock to forbid a second client outright. Keeping the key
    /// means such a build still excludes a newer one from becoming the worker, so during a mixed
    /// window the old client goes on polling alone instead of both of them polling. A fresh key
    /// would have made the two versions invisible to each other, which is the one outcome nobody
    /// wants — and the version check at startup now refuses that pairing anyway.</para>
    /// </summary>
    internal const long AdvisoryLockKey = 0x4556_4543_4F4E_5301;   // "EVECONS" + 1

    /// <summary>
    /// How long the holder's own session may sit idle before it is taken to be dead and ended.
    ///
    /// <para>The holder writes its heartbeat on the very session that holds the lock, every
    /// <see cref="Tick"/>, so that session going quiet for four ticks is a process that has
    /// stopped. Measured by the server, from the server's own record of the session, so neither
    /// machine's clock comes into it.</para>
    /// </summary>
    private static readonly TimeSpan DeadAfter = TimeSpan.FromMinutes(2);

    private NpgsqlConnection?        _lock;

    /// <summary>
    /// This client's place in line while it waits for the lease: an idle session whose start time
    /// is its position. Becomes <see cref="_lock"/> when its turn comes. See <see cref="TakeTurnSql"/>.
    /// </summary>
    private NpgsqlConnection?        _queue;
    private DateTimeOffset           _lastSweepUtc;
    private CancellationTokenSource? _cts;
    private DateTimeOffset           _takenUtc;

    /// <summary>
    /// Why the last attempt to take the lease failed, or null if it did not.
    ///
    /// <para>⚠️ Reported, not merely logged. A worker that cannot reach the server contends every
    /// tick for as long as it runs, and each refusal went to the application's error log — a table
    /// in the database that is doing the refusing. From outside, a worker that could not connect
    /// was indistinguishable from one waiting politely for a lease somebody else held, which is
    /// exactly the wrong two things to make look the same.</para>
    /// </summary>
    public string? LastAcquireError { get; private set; }

    /// <summary>Whether this process is currently responsible for background work.</summary>
    public bool IsHolder { get; private set; }

    /// <summary>
    /// This client is set never to take the background work: a setting of this computer's (Settings, Polling), for a
    /// client that must never take over when the one doing it stops — a second session beside a development build
    /// that is being stopped and started, above all. It does not contend at all, so it is never in the queue.
    ///
    /// <para>PostgreSQL only: on SQLite this client is the only candidate, and nothing would do the work. Nor for a
    /// headless worker, which exists to do it and may read the same settings file as a desktop client.</para>
    /// </summary>
    public static bool StandsAside => DbEngine.IsPostgres && !AppRuntime.IsHeadless && AppConfig.GetNeverRunBackgroundWork();

    /// <summary>Set once <see cref="Start"/> has run: the setting changed before then is read by it instead.</summary>
    private bool _started;

    /// <summary>Raised when this process becomes responsible. Start leader-only services here.</summary>
    public event Action? Gained;

    /// <summary>
    /// Raised when this process stops being responsible — including when the lock connection dies
    /// under it. ⚠️ Stop leader-only services here, and mean it: the whole point is that the
    /// database never has two writers, and a process that lost its lock without noticing is
    /// exactly how it would.
    /// </summary>
    public event Action? Lost;

    /// <summary>
    /// One attempt at the lease, awaited.
    ///
    /// <para>For startup, which has to know the answer before it can decide anything else. Owning
    /// the background work is what carries the right to change the schema — bringing the schema up
    /// IS the start of background processing — so this question comes before the database is
    /// touched, not after.</para>
    /// </summary>
    public async Task<bool> AcquireAsync(CancellationToken ct = default)
    {
        // One candidate, so no contest, and nothing to ask.
        if (!DbEngine.IsPostgres)
        {
            IsHolder = true;
            return true;
        }

        // Set never to: not asked, so never handed it.
        if (StandsAside) return false;

        // ⚠️ A dead holder first: losing this question to one costs the start its schema step,
        // and every table this build adds goes missing until a later start wins it.
        await EndDeadSessionsAsync(ct);
        await ContendAsync(ct);

        // ⚠️ Not first: out of line again until the loop starts. Startup can take minutes, and a place nobody
        // touches for DeadAfter looks exactly like a dead client's, so another client would end it anyway.
        if (!IsHolder) LeaveLine();
        return IsHolder;
    }

    /// <summary>
    /// Ends any session of the lease — the holder's, or one waiting in line — that has gone quiet
    /// for <see cref="DeadAfter"/>.
    ///
    /// <para>Both touch their session every tick: the holder with its heartbeat, a client in line
    /// each time it asks for its turn. A session quiet for four of the holder's ticks belongs to a
    /// process that has stopped. A dead session in line matters as much as a dead holder: being
    /// earlier, it would keep everyone behind it waiting for a turn its owner will never take.</para>
    ///
    /// <para>⚠️ The server does not always notice a client die. A process killed, a machine put to
    /// sleep or a network path dropped mid-session leaves its connections open on the server until
    /// TCP keepalive gives up — about two hours on Linux by default — and the lease with them: a
    /// dead worker held it from 17:06 to past 19:00 while every client that started waited behind
    /// it, ran no background work, and could not apply its schema. Ending the session is what the
    /// server would have done had it known, and frees the lease to the queue as a clean exit does.</para>
    ///
    /// <para>Ours to end: every client connects as the same role, and a role may end its own
    /// sessions. A refusal — a role without that right — is logged and left; it is never worse
    /// than waiting.</para>
    /// </summary>
    private async Task EndDeadSessionsAsync(CancellationToken ct)
    {
        _lastSweepUtc = DateTimeOffset.UtcNow;
        try
        {
            var cs = AppConfig.GetPostgresConnection();
            if (string.IsNullOrWhiteSpace(cs)) return;

            await using var conn = new NpgsqlConnection(AppDb.PostgresConnectionString(cs));
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();

            cmd.CommandText = EndDeadSessionsSql;
            AddKeyHalves(cmd);
            cmd.Parameters.AddWithValue("app", LeaseApplicationName);
            cmd.Parameters.AddWithValue("dead", DeadAfter);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var whose = r.GetBoolean(4) ? "the background lease holder's session" : "a session waiting for the background lease";
                var line = $"ended {whose} (pid {r.GetInt32(0)}, {r.GetString(1)} since " +
                           $"{r.GetFieldValue<DateTimeOffset>(2):u}): its process had stopped" +
                           (r.GetBoolean(3) ? "" : " — the server refused");
                if (AppRuntime.IsHeadless) await Console.Error.WriteLineAsync($"EVE Console: {line}");
                ServiceLog.Write(line);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { errorLogger.Log("WorkerLease", "checking for dead lease sessions", ex); }
    }

    /// <summary>
    /// The lease key as <c>pg_locks</c> holds it: a bigint key is two halves, the high in classid and the low in
    /// objid, with objsubid 1. ⚠️ Typed as oid, as pg_locks has them: Npgsql will not guess a type for a uint, and
    /// the low half of a key can have its top bit set, which an int would make negative.
    /// </summary>
    internal static void AddKeyHalves(NpgsqlCommand cmd)
    {
        cmd.Parameters.Add(new NpgsqlParameter("hi", NpgsqlTypes.NpgsqlDbType.Oid) { Value = (uint)(AdvisoryLockKey >> 32) });
        cmd.Parameters.Add(new NpgsqlParameter("lo", NpgsqlTypes.NpgsqlDbType.Oid) { Value = (uint)(AdvisoryLockKey & 0xFFFF_FFFF) });
    }

    /// <summary>
    /// Takes the lease <c>@k</c> if this session is first in line, and says whether it did.
    ///
    /// <para>The line is every session named <see cref="LeaseApplicationName"/> on this database, in the order they
    /// connected (pid breaks a tie). Only the first may try; everyone behind it answers false without asking, so a
    /// client that opened a moment ago cannot take the work from one that has waited since boot. The holder is in the
    /// line too, and first by the same rule — which costs nothing, as the lock answers false while it is held.</para>
    ///
    /// <para>An older build's client waits inside <c>pg_advisory_lock</c> instead, outside this line; the server
    /// hands it the lock first when the holder lets go, which is no worse than before.</para>
    /// </summary>
    internal const string TakeTurnSql = """
        SELECT CASE
            WHEN EXISTS (
                SELECT 1
                FROM pg_stat_activity a
                JOIN pg_stat_activity me ON me.pid = pg_backend_pid()
                WHERE a.pid <> me.pid
                  AND a.datname = me.datname
                  AND a.application_name = me.application_name
                  AND (a.backend_start, a.pid) < (me.backend_start, me.pid))
            THEN false
            ELSE pg_try_advisory_lock(@k)
        END
        """;

    /// <summary>
    /// Ends every lease session idle longer than <c>@dead</c> — one named <c>@app</c>, or an older build's holder,
    /// which is known only by the key it holds — and says which, and whether it was the holder.
    /// </summary>
    internal const string EndDeadSessionsSql = """
        SELECT a.pid, a.state, a.state_change, pg_terminate_backend(a.pid), h.holding
        FROM pg_stat_activity a
        CROSS JOIN LATERAL (
            SELECT EXISTS (SELECT 1 FROM pg_locks l
                           WHERE l.pid = a.pid AND l.locktype = 'advisory' AND l.granted AND l.objsubid = 1
                             AND l.classid = @hi AND l.objid = @lo) AS holding) h
        WHERE a.pid <> pg_backend_pid()
          AND a.datname = current_database()
          AND a.state IN ('idle', 'idle in transaction', 'idle in transaction (aborted)')
          AND a.state_change < now() - @dead
          AND (a.application_name = @app OR h.holding)
        """;

    /// <summary>
    /// Begins holding and defending the lease, and announces where things already stand.
    ///
    /// <para>Any client that reaches this point is version-matched to the database — startup
    /// refuses to go on otherwise — so a client that takes over later is safe to do so: the schema
    /// it inherits is one its own build would have written.</para>
    /// </summary>
    public void Start()
    {
        if (!DbEngine.IsPostgres)
        {
            IsHolder = true;
            Gained?.Invoke();
            return;
        }

        // ⚠️ Re-announced, because AcquireAsync almost certainly settled this already and it did so
        // before anything had subscribed. Without this the client that IS the worker would sit
        // there having quietly won, running none of the work it won the right to do.
        if (IsHolder) Gained?.Invoke();

        _started = true;
        if (StandsAside) return;

        _cts = new CancellationTokenSource();
        _ = RunLoopAsync(_cts.Token);
    }

    /// <summary>
    /// The setting changed while running: set never to, a holder hands the work on at once (whoever waits next takes
    /// it) and a contender leaves the queue; set back, it joins the queue again.
    /// </summary>
    public void StandAsideChanged()
    {
        if (!_started || !DbEngine.IsPostgres) return;

        if (StandsAside) Stop();
        else if (_cts is null)
        {
            _cts = new CancellationTokenSource();
            _ = RunLoopAsync(_cts.Token);
        }
    }

    /// <summary>
    /// Releases the lease so another client can take it without waiting for a tick.
    ///
    /// <para>The server would drop the lock anyway when this process exits. Doing it explicitly
    /// is what turns "first come, keeps it" from a rule about crashes into one about ordinary
    /// shutdowns: close the desktop client and the headless worker beside it starts polling within
    /// a tick, rather than within however long the operating system takes to notice.</para>
    /// </summary>
    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;

        if (IsHolder && _lock is not null)
        {
            // Best effort by design: this runs on the way out, and a server that has already gone
            // away releases the lock for us the moment the socket closes.
            try { using var cmd = _lock.CreateCommand();
                  cmd.CommandText = "SELECT pg_advisory_unlock(@k)";
                  cmd.Parameters.AddWithValue("k", AdvisoryLockKey);
                  cmd.ExecuteNonQuery(); }
            catch { /* the disconnect below does the same job */ }
        }

        try { _lock?.Dispose(); } catch { }
        _lock = null;
        LeaveLine();

        if (IsHolder) { IsHolder = false; Lost?.Invoke(); }
    }

    /// <summary>Gives up this client's place in line, telling the server now rather than leaving it to notice.</summary>
    private void LeaveLine()
    {
        try { _queue?.Dispose(); } catch { }
        _queue = null;
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        // Contend immediately rather than after a tick: on a machine where nothing else is
        // running, waiting thirty seconds to start polling would be thirty seconds of nothing.
        while (!ct.IsCancellationRequested)
        {
            var wasHolder = IsHolder;

            // ⚠️ Guarded whole. This loop ending is the app silently deciding never to do
            // background work again, with nothing on screen to say so.
            try
            {
                if (IsHolder) await HoldAsync(ct);
                else
                {
                    // A holder that died is ended by those waiting for it, at the holder's pace.
                    if (DateTimeOffset.UtcNow - _lastSweepUtc >= Tick) await EndDeadSessionsAsync(ct);
                    await ContendAsync(ct);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                errorLogger.Log("WorkerLease", "lease tick", ex);
            }

            // ⚠️ Skipped on the tick that won it. The wait can have been hours, and following it
            // with half a minute of nothing would put the delay back exactly where it was removed
            // from — between the lease becoming free and the work starting.
            if (!wasHolder && IsHolder) continue;

            // Waiting in line asks often, as the answer is cheap and decides how soon work resumes. A server that
            // cannot be reached is asked at the holder's pace instead: each refusal is logged.
            var pause = IsHolder || LastAcquireError is not null ? Tick : TurnTick;
            try { await Task.Delay(pause, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Proves the lock is still ours, and stands down if it is not.
    ///
    /// <para>⚠️ The heartbeat write IS the proof. A separate "SELECT 1" health check would leave a
    /// gap where the probe succeeds and the write does not; doing the one statement that has to
    /// work anyway means a holder that cannot record itself is a holder that has already stopped
    /// being one. The advisory lock lives on this exact session, so if this statement cannot reach
    /// the server the lock is already gone — the server released it when the socket died.</para>
    /// </summary>
    private async Task HoldAsync(CancellationToken ct)
    {
        try
        {
            await using var cmd = _lock!.CreateCommand();
            cmd.CommandText = """UPDATE "BackgroundWorkerStatus" SET "HeartbeatUtc" = @n WHERE "Id" = 1""";
            cmd.Parameters.AddWithValue("n", DateTimeOffset.UtcNow);

            // No row to beat on: the lease was taken on an empty database, before the table
            // existed (see ContendAsync). Recorded now, whole.
            if (await cmd.ExecuteNonQueryAsync(ct) == 0) await ClaimAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log("WorkerLease", "lost the lease", ex);

            try { if (_lock is { } held) await held.DisposeAsync(); } catch { /* the connection is going either way */ }
            _lock    = null;
            IsHolder = false;
            Lost?.Invoke();
        }
    }

    /// <summary>
    /// Tries to become the holder.
    ///
    /// <para>⚠️ Fails closed, and that is the whole difference between this and the single-instance
    /// check it grew out of. <c>SingleInstance</c> returned "yes" when the server could not be
    /// reached, on purpose, so that startup would fail a moment later with a better message. The
    /// same answer here would mean every client that loses the network appoints itself the worker
    /// — a partition producing as many writers as there are clients.</para>
    ///
    /// <para><b>Waiting in line.</b> ⚠️ Plain polling with <c>pg_try_advisory_lock</c> made the
    /// newcomer beat the incumbent every time: a starting client asks the instant it launches, while
    /// one already contending is asleep for all but a moment of each tick. Open a desktop client
    /// beside a headless worker that has been waiting for hours and the desktop client took the
    /// work — the exact opposite of "first come, keeps it".</para>
    ///
    /// <para>⚠️ Blocking in <c>pg_advisory_lock</c> fixed the order and broke the database. A
    /// statement that waits holds its snapshot for as long as it waits, and while any snapshot is
    /// old PostgreSQL can clear dead rows from no table at all. Every client not doing the work sat
    /// in that wait, so cleanup only ever happened while no second client was open; a PC that
    /// crashed mid-wait left one for six days, and the database more than doubled.</para>
    ///
    /// <para>So the line is kept without a statement: each client holds an idle session, and its
    /// start time is its place (see <see cref="TakeTurnSql"/>). An idle session has no snapshot.
    /// Startup asks the same question, and keeps the session it asked on as its place.</para>
    /// </summary>
    private async Task ContendAsync(CancellationToken ct)
    {
        var cs = AppConfig.GetPostgresConnection();
        if (string.IsNullOrWhiteSpace(cs))
        {
            // ⚠️ Said, not merely returned from. This is a real state — no connection configured, or
            // a password the keyring would not give up — and it lasts for as long as it lasts. A
            // silent return here is a worker that contends forever, reports nothing, and looks
            // exactly like one politely waiting for a lease somebody else holds.
            ReportAcquireFailure("no PostgreSQL connection is configured for this process");
            return;
        }

        // Not already ours — from SingleInstance's handover, or from a previous tick that took
        // the lock but could not finish claiming it.
        if (_lock is null)
        {
            try
            {
                if (_queue is null)
                {
                    // ⚠️ Unpooled and kept open: first as this client's place in line, then — the
                    // same session — as the lease. An advisory lock belongs to the session that took
                    // it, so returning this connection to the pool would end that session and drop
                    // the lock while this process still believed it held one; and a fresh session
                    // each tick would send this client to the back of the line every time.
                    var b = new NpgsqlConnectionStringBuilder(AppDb.PostgresConnectionString(cs))
                    {
                        Pooling         = false,
                        KeepAlive       = 30,
                        ApplicationName = LeaseApplicationName,
                    };
                    var conn = new NpgsqlConnection(b.ConnectionString);
                    try { await conn.OpenAsync(ct); }
                    catch { await conn.DisposeAsync(); throw; }
                    _queue = conn;
                }

                await using (var cmd = _queue.CreateCommand())
                {
                    cmd.CommandText = TakeTurnSql;
                    cmd.Parameters.AddWithValue("k", AdvisoryLockKey);
                    if (await cmd.ExecuteScalarAsync(ct) is not true)
                    {
                        ClearAcquireFailure();   // reached, and not yet our turn: nothing wrong
                        return;
                    }
                }

                _lock  = _queue;                     // owned by the lease now
                _queue = null;
            }
            catch (OperationCanceledException)
            {
                LeaveLine();
                throw;
            }
            catch (Exception ex)
            {
                // Unreachable, refused, wrong credentials — all the same answer: not the holder.
                // The place in line goes with the session; the next tick joins again.
                LeaveLine();
                errorLogger.Log("WorkerLease", "acquiring the lease", ex);
                ReportAcquireFailure(ex.Message.Split('\n')[0].Trim());
                return;
            }
        }

        ClearAcquireFailure();

        // The lock is ours. Say who we are before claiming to be anyone.
        try
        {
            _takenUtc = DateTimeOffset.UtcNow;
            await ClaimAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // ⚠️ An empty database: no tables at all yet, this one included. The lock is the lease
            // and the row only records who holds it, so this process IS the holder — and must be,
            // because creating the tables is the holder's job. Failing here instead left a first
            // start on a new PostgreSQL database holding the lock, believing itself not the
            // holder, skipping the schema step, then stopping because the tables were missing.
            // The first heartbeat, which runs once the schema is up, writes the row (HoldAsync).
        }
        catch (Exception ex)
        {
            // ⚠️ Keep the lock. We hold it, and releasing here would let a second client in;
            // worse, the next tick would open a fresh session and ask for a key this process
            // never let go of, which answers false forever. Retried on the next tick instead,
            // through the branch above that sees _lock is already set.
            errorLogger.Log("WorkerLease", "recording the lease holder", ex);
            return;
        }

        IsHolder = true;
        Gained?.Invoke();
    }

    /// <summary>
    /// Says, somewhere reachable, that the lease could not be taken.
    ///
    /// <para>⚠️ On change only. This runs every thirty seconds for as long as the condition lasts,
    /// so reporting each attempt would fill a journal with one repeated line and bury the start-up
    /// banner that says which database it is even trying to reach. The first refusal is the news;
    /// the two hundredth is not.</para>
    /// </summary>
    private void ReportAcquireFailure(string reason)
    {
        if (reason == LastAcquireError) return;

        LastAcquireError = reason;

        var line = $"cannot take the background lease — {reason}";
        if (AppRuntime.IsHeadless) Console.Error.WriteLine($"EVE Console: {line}");
        ServiceLog.Write(line);
    }

    /// <summary>The other half: a recovery nobody is told about reads as a fault that never ended.</summary>
    private void ClearAcquireFailure()
    {
        if (LastAcquireError is null) return;

        LastAcquireError = null;

        const string line = "reached the database again — contending for the background lease";
        if (AppRuntime.IsHeadless) Console.Error.WriteLine($"EVE Console: {line}");
        ServiceLog.Write(line);
    }

    /// <summary>Records who took it, so other clients can see what version is writing.</summary>
    private async Task ClaimAsync(CancellationToken ct)
    {
        // ⚠️ Every column listed. A raw INSERT that omits one works against a database whose
        // column arrived by ALTER TABLE with a default, and fails against a fresh install where it
        // did not — the difference only shows up on somebody else's first run.
        await using var cmd = _lock!.CreateCommand();
        cmd.CommandText = """
            INSERT INTO "BackgroundWorkerStatus"
                ("Id", "Version", "HostName", "ProcessId", "Headless", "LeaseTakenUtc", "HeartbeatUtc")
            VALUES (1, @v, @h, @p, @l, @t, @t)
            ON CONFLICT ("Id") DO UPDATE SET
                "Version"       = EXCLUDED."Version",
                "HostName"      = EXCLUDED."HostName",
                "ProcessId"     = EXCLUDED."ProcessId",
                "Headless"      = EXCLUDED."Headless",
                "LeaseTakenUtc" = EXCLUDED."LeaseTakenUtc",
                "HeartbeatUtc"  = EXCLUDED."HeartbeatUtc"
            """;
        cmd.Parameters.AddWithValue("v", AppVersion.Number);
        cmd.Parameters.AddWithValue("h", Environment.MachineName);
        cmd.Parameters.AddWithValue("p", Environment.ProcessId);
        cmd.Parameters.AddWithValue("l", AppRuntime.IsHeadless);
        cmd.Parameters.AddWithValue("t", _takenUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Whether a client of <paramref name="version"/> may take the work over from what the last holder left:
    /// always, but from a newer build. The same rule as at start-up, where no version at all is no objection either.
    /// </summary>
    internal static bool MayTakeOver(BackgroundWorkerStatus? last, string version) =>
        !(Version.TryParse(last?.Version, out var theirs) && Version.TryParse(version, out var ours) && theirs > ours);

    /// <summary>
    /// What the database says about the worker, for a client deciding whether to go on.
    ///
    /// <para>⚠️ Returns the row whether or not anyone is alive. Liveness is the caller's judgement
    /// from <see cref="BackgroundWorkerStatus.HeartbeatUtc"/>, because a crashed worker leaves its
    /// row exactly as it was and there is nothing to distinguish it from a running one except how
    /// old the heartbeat is.</para>
    /// </summary>
    public static async Task<BackgroundWorkerStatus?> ReadStatusAsync(CancellationToken ct = default)
    {
        if (!DbEngine.IsPostgres) return null;

        try
        {
            await using var conn = (DbConnection)AppDb.Connect();
            await conn.OpenAsync(ct);

            await using var cmd = conn.Command(
                """
                SELECT "Version", "HostName", "ProcessId", "Headless", "LeaseTakenUtc", "HeartbeatUtc"
                FROM "BackgroundWorkerStatus" WHERE "Id" = 1
                """);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;

            return new BackgroundWorkerStatus
            {
                Version       = r.GetString(0),
                HostName      = r.GetString(1),
                ProcessId     = r.GetInt32(2),
                Headless      = r.GetBoolean(3),
                LeaseTakenUtc = r.GetFieldValue<DateTimeOffset>(4),
                HeartbeatUtc  = r.GetFieldValue<DateTimeOffset>(5),
            };
        }
        catch
        {
            // Nothing useful to say: a client that cannot read this cannot warn about it either,
            // and it is about to fail on something louder.
            return null;
        }
    }

    /// <summary>
    /// Whether a heartbeat that old still means "running".
    ///
    /// <para>Three ticks. One missed heartbeat is a slow statement or a stalled laptop; three in a
    /// row is a process that is not coming back — and being slow to declare a worker dead costs
    /// nothing here, because this only decides whether to warn about its version.</para>
    /// </summary>
    public static bool IsLive(BackgroundWorkerStatus s) =>
        DateTimeOffset.UtcNow - s.HeartbeatUtc < Tick * 3;
}
