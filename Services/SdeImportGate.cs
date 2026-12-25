using System.Text;
using EveConsole.Data;
using EveConsole.Localization;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EveConsole.Services;

/// <summary>Another copy of the app is importing the SDE into this database.</summary>
public sealed class SdeImportRunningException(string host)
    : Exception(string.Format(SettingsText.SdeUpdatingOn, host));

/// <summary>
/// One SDE import at a time for a database, and how every client of it learns that one is running.
///
/// <para>⚠️ On PostgreSQL the turn is an advisory lock on a session of its own, not a row: a copy killed
/// half way takes its session, and the lock, with it. A row would say "importing" until someone cleared it.
/// The session's application name carries the computer, for the others to show.</para>
///
/// <para>On SQLite there is one process, so a field does.</para>
/// </summary>
public static class SdeImportGate
{
    private const long LockKey = 0x4556_4543_4F4E_5344;   // "EVECONSD"
    private const string AppName = "EVE Console SDE import@";

    /// <summary>PostgreSQL cuts an application name at this many bytes.</summary>
    private const int MaxAppName = 63;

    private static int _here;

    // ── What the clients tell each other ─────────────────────────────────────

    /// <summary>
    /// An import started or ended, or whether updates apply themselves was changed. Carries nothing:
    /// whoever hears it reads the database, as one that was not listening does a little later.
    /// </summary>
    public const string ChangedSignal = """{"Kind":"sde-state"}""";

    /// <summary>Raised on a background thread when <see cref="ChangedSignal"/> arrives, from any client.</summary>
    public static event Action? Changed;

    /// <summary>For the signal listener: true when the signal is this one.</summary>
    public static bool TryApplySignal(string payload)
    {
        if (payload != ChangedSignal) return false;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Tells every client, this one included, to read the state again.</summary>
    public static async Task AnnounceAsync()
    {
        if (EveConsole.Hosting.AppHost.Services?.GetService<ClientSignals>() is { } signals) await signals.PublishAsync(ChangedSignal);
        else Changed?.Invoke();
    }

    // ── The turn ─────────────────────────────────────────────────────────────

    /// <summary>Takes the turn, or throws <see cref="SdeImportRunningException"/>. Disposing gives it back.</summary>
    public static async Task<IAsyncDisposable> TakeAsync(CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _here, 1, 0) != 0)
            throw new SdeImportRunningException(Environment.MachineName);

        NpgsqlConnection? session = null;
        try
        {
            if (!DbEngine.IsPostgres) return new Turn(null);

            // ⚠️ Unpooled: the lock belongs to the session, and a pooled one outlives its Dispose.
            session = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(
                AppDb.PostgresConnectionString(AppConfig.GetPostgresConnection() ?? ""))
            {
                Pooling = false, KeepAlive = 30, ApplicationName = NameFor(Environment.MachineName),
            }.ConnectionString);
            await session.OpenAsync(ct);

            await using var cmd = session.CreateCommand();
            cmd.CommandText = "SELECT pg_try_advisory_lock(@k)";
            cmd.Parameters.AddWithValue("k", LockKey);
            if (await cmd.ExecuteScalarAsync(ct) is not true)
                throw new SdeImportRunningException(await RunningOnAsync(ct) ?? "?");

            return new Turn(session);
        }
        catch
        {
            if (session is not null) await session.DisposeAsync();
            Volatile.Write(ref _here, 0);
            throw;
        }
    }

    /// <summary>The computer importing the SDE into this database now, or null when none is.</summary>
    public static async Task<string?> RunningOnAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _here) == 1 && !DbEngine.IsPostgres) return Environment.MachineName;
        if (!DbEngine.IsPostgres) return null;

        await using var conn = new NpgsqlConnection(
            AppDb.PostgresConnectionString(AppConfig.GetPostgresConnection() ?? ""));
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.application_name
            FROM pg_locks l
            JOIN pg_stat_activity a ON a.pid = l.pid
            WHERE l.locktype = 'advisory' AND l.granted AND l.objsubid = 1
              AND l.classid = @hi AND l.objid = @lo
              AND a.datname = current_database()
            LIMIT 1
            """;
        cmd.Parameters.Add(new NpgsqlParameter("hi", NpgsqlTypes.NpgsqlDbType.Oid) { Value = (uint)(LockKey >> 32) });
        cmd.Parameters.Add(new NpgsqlParameter("lo", NpgsqlTypes.NpgsqlDbType.Oid) { Value = (uint)(LockKey & 0xFFFF_FFFF) });
        return await cmd.ExecuteScalarAsync(ct) is string name ? HostIn(name) : null;
    }

    internal static string NameFor(string host)
    {
        var name = AppName + host;
        while (Encoding.UTF8.GetByteCount(name) > MaxAppName) name = name[..^1];
        return name;
    }

    internal static string HostIn(string applicationName) =>
        applicationName.StartsWith(AppName, StringComparison.Ordinal) && applicationName.Length > AppName.Length
            ? applicationName[AppName.Length..] : "?";

    private sealed class Turn(NpgsqlConnection? session) : IAsyncDisposable
    {
        private int _given;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _given, 1) != 0) return;
            try { if (session is not null) await session.DisposeAsync(); }
            finally { Volatile.Write(ref _here, 0); }
        }
    }
}
