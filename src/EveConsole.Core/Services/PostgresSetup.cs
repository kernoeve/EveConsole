using EveConsole.Data;
using EveConsole.Localization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EveConsole.Services;

/// <summary>What a server says of itself: whether the app can live on it, and what is there already.</summary>
public sealed record PostgresFacts(string Version, bool HasPublicSchema, bool CanCreate, long Tables);

/// <summary>Looking at a PostgreSQL server before the app moves to it, and moving the app's data there.</summary>
public static class PostgresSetup
{
    /// <summary>Connects and asks. Throws when it cannot connect.</summary>
    public static async Task<PostgresFacts> LookAsync(string connectionString, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        async Task<string> Scalar(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            return (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))?.ToString() ?? "";
        }
        static bool Yes(string answer) => string.Equals(answer, "True", StringComparison.OrdinalIgnoreCase);

        var version = await Scalar("SHOW server_version").ConfigureAwait(false);

        // ⚠️ Existence before privilege. has_schema_privilege THROWS when the schema is not there (3F000), and that used
        // to be reported as "Could not connect", which is both wrong and unactionable: the connection was fine. Somebody
        // who dropped the schema and did not put it back needs one statement, so the screen says which one.
        if (!Yes(await Scalar("SELECT EXISTS (SELECT 1 FROM information_schema.schemata WHERE schema_name = 'public')").ConfigureAwait(false)))
            return new PostgresFacts(version, false, false, 0);

        var canCreate = Yes(await Scalar("SELECT has_schema_privilege(current_user, 'public', 'CREATE')").ConfigureAwait(false));
        _ = long.TryParse(await Scalar("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'").ConfigureAwait(false), out var tables);
        return new PostgresFacts(version, true, canCreate, tables);
    }

    /// <summary>The database's size as the server puts it ("123 MB"), blank when it does not say.</summary>
    public static async Task<string> SizeAsync(string connectionString, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(AppDb.PostgresConnectionString(connectionString));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand("SELECT pg_size_pretty(pg_database_size(current_database()))", conn);
        return (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))?.ToString() ?? "";
    }

    /// <summary>Copies the SQLite database to the server, and returns how many rows went over.</summary>
    /// <param name="wipeFirst">Erase what the server's database holds first.</param>
    /// <param name="status">Told what is being done before the first table, in words for the screen.</param>
    public static async Task<long> CopyAsync(string sqlitePath, string connectionString, bool wipeFirst,
        IProgress<CopyProgress> progress, IProgress<string> status, CancellationToken ct = default)
    {
        // Through the same helper the app uses, so the copy talks to the server on exactly the terms everything else
        // does. It makes no difference to a binary COPY, which writes typed values rather than text, but a discrepancy
        // here is one more thing to reason about the next time something is added to this path.
        var pgConn = AppDb.PostgresConnectionString(connectionString);

        // ⚠️ Opened READ-ONLY. Nothing in the copy writes to the source, but saying so in the connection string makes it
        // a rule SQLite enforces rather than a property of this code that a later edit could quietly break. Somebody
        // migrating has every reason to expect the database they are leaving to be untouched, and to be able to point
        // back at it if the server does not suit them.
        AppDbContext OpenSqlite() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={sqlitePath};Mode=ReadOnly;Pooling=False", AppDb.KeepCollectionParameter).Options);
        AppDbContext OpenPg() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(pgConn, AppDb.KeepCollectionParameter).Options);

        // ⚠️ Built by the migrations, as a new database is, not by the copy: anything else would be a second definition
        // of the schema, free to drift from the first. Without the seed rows, whose fixed keys the copied rows bring too.
        if (wipeFirst)
        {
            status.Report(SettingsText.DbCopyErasing);
            var wiped = await PostgresWipeService.WipeAsync(pgConn, ct).ConfigureAwait(false);
            status.Report(string.Format(SettingsText.DbCopyErased, wiped.Tables));
        }

        await using (var dst = OpenPg())
        {
            DatabaseUpgrade.Run(dst);
        }

        return await DatabaseCopyService.CopyAsync(OpenSqlite, OpenPg, pgConn, progress, ct).ConfigureAwait(false);
    }
}
