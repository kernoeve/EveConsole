using System.Globalization;
using EveConsole.Data;
using EveConsole.Services;
using EveConsole.Tools.McpCheck;
using Microsoft.Data.Sqlite;
using Npgsql;

// ─────────────────────────────────────────────────────────────────────────────
//  MCP check
//
//  Can a program on this PC, let in with a token, ask the database its questions; and can it, or anyone else, do
//  anything more than that? The app's own services on a made-up database, the real server on a real port, and the
//  MCP project's own client talking to it.
//
//    · who gets in: the token, a wrong one, one taken back, another machine's name, another site's page
//    · what is offered: the tools, their answers, the guide, and descriptions short enough not to be cut off
//    · the settings: on, off, another port, a port that is taken, a change made by another process
//    · every call on record, and no more of them in a minute than allowed
//    · read-only queries: writing, several statements, tables and columns kept back however they are spelled, a
//      query that never ends
//
//  WHY. What it guards against looks like nothing at all. A query that quietly returned a sign-in token would be a
//  good answer to a bad question, and it would be gone to a model provider before anybody looked.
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

var scratch = Path.Combine(Path.GetTempPath(), $"mcpcheck-{Guid.NewGuid():N}");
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

Console.WriteLine($"MCP check: {Checks.Count} check(s), {Checks.Failures.Count} failure(s).");
foreach (var f in Checks.Failures) Console.WriteLine(f);
return Checks.Failures.Count == 0 ? 0 : 1;

static async Task RunAsync(DbBackend engine)
{
    DbEngine.Pin(engine);
    Checks.Engine = DbEngine.DisplayName;
    try
    {
        await using var world = await World.StartAsync();
        await QueryChecks.RunAsync(world);
        await ServerChecks.RunAsync(world);
    }
    catch (Exception ex) { Checks.Check("the check itself", false, ex.ToString()); }
}

static async Task PostgresAsync(string server)
{
    var name  = $"mcpcheck_{Guid.NewGuid():N}";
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

namespace EveConsole.Tools.McpCheck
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
