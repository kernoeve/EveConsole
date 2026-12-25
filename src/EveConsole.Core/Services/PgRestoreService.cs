using System.Diagnostics;
using Npgsql;
using EveConsole.Data;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>What a restore did, for the settings screen to report once the app is back.</summary>
public sealed record RestoreResult(bool Ran, bool Success, string Message);

/// <summary>
/// Puts a pg_dump archive back, replacing what is in the database now.
///
/// <para>⚠️ Requested, then performed on the NEXT START, exactly as the shrink and the relocation
/// are. Restoring drops every object and recreates it, and the app holds a pool of connections to
/// the database it would be dropping — services would keep querying tables that were vanishing
/// underneath them. Running before <c>ConfigureServices</c> means nothing has opened the database
/// yet, which is the same reason those two live there.</para>
///
/// <para>⚠️ This is the one destructive operation in the app. Everything else adds, updates or
/// moves aside; this deletes what is there in favour of what is in a file. The UI therefore
/// names the database, names the file, and requires a typed confirmation rather than a click.</para>
/// </summary>
public static class PgRestoreService
{
    public static RestoreResult? LastResult { get; private set; }

    /// <summary>
    /// Runs a restore if one was requested, and clears the request either way.
    ///
    /// <para>⚠️ The request is cleared BEFORE the work, not after. A dump that makes pg_restore
    /// fail badly enough to take the process down would otherwise be retried on every launch,
    /// and the app would never start again — the same shape of trap as a poison message on a
    /// queue.</para>
    /// </summary>
    public static async Task<RestoreResult> RunIfPendingAsync(
        IProgress<(double Pct, string Status)>? progress = null, CancellationToken ct = default)
    {
        var file = AppConfig.GetRestorePending();
        if (string.IsNullOrWhiteSpace(file)) return new RestoreResult(false, false, "");

        AppConfig.SetRestorePending(null);

        var outcome = await RunAsync(file, progress, ct);
        LastResult = outcome;
        return outcome;
    }

    private static async Task<RestoreResult> RunAsync(
        string file, IProgress<(double, string)>? progress, CancellationToken ct)
    {
        if (!File.Exists(file))
            return new RestoreResult(true, false, string.Format(SettingsText.PgRestoreSkippedMissing, file));

        var cs = AppConfig.GetPostgresConnection();
        if (string.IsNullOrWhiteSpace(cs))
            return new RestoreResult(true, false, SettingsText.PgRestoreSkippedNoConnection);

        progress?.Report((10, SettingsText.PgRestoreLooking));

        var probe = await PgDumpService.ProbeAsync(cs, ct);
        if (probe.Path is null)
            return new RestoreResult(true, false, string.Format(SettingsText.PgRestoreFailed, probe.Message));

        // pg_restore sits beside pg_dump, so the search that found one finds the other.
        var exe = Path.Combine(
            Path.GetDirectoryName(probe.Path)!,
            OperatingSystem.IsWindows() ? "pg_restore.exe" : "pg_restore");

        if (!File.Exists(exe))
            return new RestoreResult(true, false,
                string.Format(SettingsText.PgRestoreNotBesideDump, probe.Path));

        var b = new NpgsqlConnectionStringBuilder(cs);
        progress?.Report((25, string.Format(SettingsText.PgRestoreRestoring, Path.GetFileName(file), b.Database)));

        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardError  = true,
            RedirectStandardOutput = true,
            UseShellExecute        = false,
            CreateNoWindow         = true,
        };

        psi.ArgumentList.Add($"--host={b.Host}");
        psi.ArgumentList.Add($"--port={b.Port}");
        psi.ArgumentList.Add($"--username={b.Username}");
        psi.ArgumentList.Add($"--dbname={b.Database}");

        // --clean --if-exists drops each object before recreating it, which is what makes this a
        // replacement rather than a merge; --if-exists keeps it quiet about objects the dump
        // knows and this database does not.
        psi.ArgumentList.Add("--clean");
        psi.ArgumentList.Add("--if-exists");
        psi.ArgumentList.Add("--no-owner");
        psi.ArgumentList.Add("--no-acl");

        // ⚠️ NOT --single-transaction, which cannot be combined with --clean when some of the
        // drops are expected to fail. Individual errors are tolerated and counted instead: a
        // restore into a database that does not already hold every object is the ordinary case.
        //
        // The archive is the last positional argument; --file means something else entirely to
        // pg_restore (write SQL to a file instead of restoring), which would silently do nothing.
        psi.ArgumentList.Add(file);

        if (!string.IsNullOrEmpty(b.Password)) psi.Environment["PGPASSWORD"] = b.Password;

        try
        {
            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException(string.Format(SettingsText.PgCouldNotStart, exe));

            var stderr = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            progress?.Report((90, SettingsText.PgRestoreFinished));

            // ⚠️ A non-zero exit is not necessarily failure. pg_restore reports errors for every
            // DROP of an object that was not there, which is normal on a database that does not
            // already hold the whole dump; it still restores everything else. The data is what
            // decides, so the table count is checked rather than the exit code alone.
            var tables = await CountTablesAsync(cs, ct);

            if (tables > 0)
            {
                await DropTablesNotInAsync(exe, file, cs, ct);
                var warnings = stderr.Split('\n').Count(l => l.Contains("error:", StringComparison.OrdinalIgnoreCase));
                return new RestoreResult(true, true, warnings > 0
                    ? string.Format(SettingsText.PgRestoreDoneWithErrors, Path.GetFileName(file), tables, warnings)
                    : string.Format(SettingsText.PgRestoreDone, Path.GetFileName(file), tables));
            }

            var why = string.IsNullOrWhiteSpace(stderr) ? string.Format(SettingsText.PgExitCode, proc.ExitCode) : Tail(stderr);
            return new RestoreResult(true, false, string.Format(SettingsText.PgRestoreFailedEmpty, why));
        }
        catch (Exception ex)
        {
            return new RestoreResult(true, false, string.Format(SettingsText.PgRestoreFailed, ex.Message));
        }
    }

    /// <summary>
    /// Takes away the app's tables the dump knows nothing of. ⚠️ pg_restore only replaces what is in
    /// the dump, so one from an older build leaves newer tables standing — the record of which
    /// migrations have run among them, which would then say the old tables had been brought up to date
    /// when they had not. Without them the next step of this same start upgrades the database as it
    /// would any older one. Tables the app did not make are left alone.
    /// </summary>
    private static async Task DropTablesNotInAsync(string pgRestore, string file, string cs, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(pgRestore)
        {
            RedirectStandardOutput = true,
            UseShellExecute        = false,
            CreateNoWindow         = true,
        };
        psi.ArgumentList.Add("--list");
        psi.ArgumentList.Add(file);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException(string.Format(SettingsText.PgCouldNotStart, pgRestore));
        var inDump = TablesListed(await proc.StandardOutput.ReadToEndAsync(ct));
        await proc.WaitForExitAsync(ct);
        if (inDump.Count == 0) return;   // not a list this can read, so nothing it can say is missing

        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        foreach (var table in DatabaseUpgrade.PostgresTables().Where(t => !inDump.Contains(t)))
        {
            await using var cmd = new NpgsqlCommand($"DROP TABLE IF EXISTS \"{table}\" CASCADE", conn); // NOSONAR - a table name from the app's own migrations
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>The tables in <c>pg_restore --list</c>'s output: "215; 1259 16386 TABLE public Name owner".</summary>
    internal static HashSet<string> TablesListed(string list) =>
        [.. list.Split('\n').Select(l => l.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(w => w.Length >= 6 && !w[0].StartsWith(';') && w[3] == "TABLE" && w[4] != "DATA").Select(w => w[5])];

    private static async Task<long> CountTablesAsync(string cs, CancellationToken ct)
    {
        try
        {
            await using var conn = new NpgsqlConnection(cs);
            await conn.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'", conn);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        }
        catch { return 0; }
    }

    /// <summary>The last few lines of stderr — the first are usually the least informative.</summary>
    private static string Tail(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", lines.TakeLast(3).Select(l => l.Trim()));
    }
}
