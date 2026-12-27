using System.Globalization;
using EveConsole.Data;
using EveConsole.Services;
using EveConsole.Tools.CompanionCheck;
using Microsoft.Data.Sqlite;
using Npgsql;

// ─────────────────────────────────────────────────────────────────────────────
//  Companion check
//
//  Can a phone let in by the code on this PC's screen ask what the phone app shows; and can anything else? The real
//  server on a real port, the phone's own end of it, and a made-up database.
//
//    · the code: read back as written, short enough to show, good for one phone and not for ever
//    · the key: the same for every process on the database, never in a table the agent may read
//    · who is answered: a phone on the list, and not one that was taken off, signs with another key, or guesses
//    · who the phone talks to: nobody without the key from the code, and the right one among several
//    · the Overview: the alerts and figures the PC shows, and an alert dismissed there gone here
//
//  WHY. This is the one part of EVE Console that listens to the whole network. A phone let in that should not have been
//  would look exactly like one that should.
//
//  SQLite always. PostgreSQL when EVECONSOLE_PG names a server, in a database of its own that is dropped after;
//  --require-pg makes its absence a failure.
// ─────────────────────────────────────────────────────────────────────────────

CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
SQLitePCL.Batteries_V2.Init();

var server = Environment.GetEnvironmentVariable("EVECONSOLE_PG");
if (string.IsNullOrEmpty(server) && args.Contains("--require-pg"))
{
    Console.Error.WriteLine("EVECONSOLE_PG names no server, and --require-pg asked for one.");
    return 2;
}

var scratch = Path.Combine(Path.GetTempPath(), $"companioncheck-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
AppConfig.UseProfile(scratch);
// Never the database a developer's environment points the app at.
Environment.SetEnvironmentVariable("EVECONSOLE_DB_CONNECTION", null);

try
{
    await RunAsync(DbBackend.Sqlite);
    if (!string.IsNullOrEmpty(server)) await PostgresAsync(server);
    else Console.WriteLine("No EVECONSOLE_PG, so nothing was tried on PostgreSQL.");
}
finally
{
    SqliteConnection.ClearAllPools();
    try { Directory.Delete(scratch, recursive: true); }
    catch (IOException) { /* a file still held; the temp folder is cleaned eventually */ }
    catch (UnauthorizedAccessException) { /* the same */ }
}

Console.WriteLine($"Companion check: {Checks.Count} check(s), {Checks.Failures.Count} failure(s).");
foreach (var f in Checks.Failures) Console.WriteLine(f);
return Checks.Failures.Count == 0 ? 0 : 1;

static async Task RunAsync(DbBackend engine)
{
    foreach (var file in Directory.GetFiles(AppConfig.AppDataDir, "*.json")) File.Delete(file);
    DbEngine.Pin(engine);
    Checks.Engine = DbEngine.DisplayName;
    try
    {
        await using var world = await World.StartAsync();
        await PhoneChecks.RunAsync(world);
    }
    catch (Exception ex) { Checks.Check("the check itself", false, ex.ToString()); }
}

static async Task PostgresAsync(string server)
{
    var name  = $"companioncheck_{Guid.NewGuid():N}";
    var admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
    await ExecAsync(admin, $"CREATE DATABASE \"{name}\"");
    try
    {
        Environment.SetEnvironmentVariable("EVECONSOLE_DB_CONNECTION", new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString);
        await RunAsync(DbBackend.Postgres);
    }
    finally
    {
        Environment.SetEnvironmentVariable("EVECONSOLE_DB_CONNECTION", null);
        NpgsqlConnection.ClearAllPools();
        await ExecAsync(admin, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
    }
}

static async Task ExecAsync(string connection, string sql)
{
    await using var conn = new NpgsqlConnection(connection);
    await conn.OpenAsync();
    await using var cmd = new NpgsqlCommand(sql, conn);
    await cmd.ExecuteNonQueryAsync();
}

namespace EveConsole.Tools.CompanionCheck
{
    /// <summary>The tally every section reports into.</summary>
    internal static class Checks
    {
        public static string Engine = "";
        public static int Count;
        public static readonly List<string> Failures = [];

        public static void Check(string name, bool ok, string detail = "")
        {
            Count++;
            if (!ok) Failures.Add($"  FAIL  [{Engine}] {name}{(detail.Length > 0 ? "  — " + detail : "")}");
        }
    }
}
