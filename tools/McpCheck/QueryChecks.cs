using System.Diagnostics;
using System.Text.RegularExpressions;
using EveConsole.Agent.Tools.Data;
using EveConsole.Services;
using static EveConsole.Tools.McpCheck.Checks;

namespace EveConsole.Tools.McpCheck;

/// <summary>What a statement written by a model may do to the database, on the engine itself.</summary>
internal static class QueryChecks
{
    public static async Task RunAsync(World w)
    {
        async Task<(QueryRows? Rows, string Said)> TryAsync(string sql, int rows = 200, double seconds = 30)
        {
            try { return (await ReadOnlyQuery.RunAsync(sql, w.Schema, rows, TimeSpan.FromSeconds(seconds)), ""); }
            catch (Exception ex) { return (null, ex.Message); }
        }

        // ── The notes on the tables name columns there are ──
        // A wrong one costs whoever follows it a failed query, or on SQLite a column full of its own name.
        foreach (Match note in Regex.Matches(new QueryDatabaseTool().Description, @"^([A-Z]\w+): ((?:.*,\r?\n +)*.*)$", RegexOptions.Multiline))
        {
            var table = note.Groups[1].Value;
            if (!w.Schema.Has(table) || !note.Groups[2].Value.Contains(',')) continue;
            var real   = w.Schema.Columns(table).Select(c => c.Name).ToHashSet();
            var named  = Regex.Replace(note.Groups[2].Value, @"\([^()]*\)?", "").Split(',').Select(c => c.Trim()).Where(c => Regex.IsMatch(c, @"^[A-Z]\w+$"));
            var wrong  = named.Where(c => !real.Contains(c)).ToList();
            Check($"the notes on {table}", wrong.Count == 0, $"no such column: {string.Join(", ", wrong)}");
        }

        // ── What it is for ──
        foreach (var (what, sql, rows) in new[]
        {
            ("a plain question",      """SELECT "Name", "TotalSp" FROM "Characters" ORDER BY "TotalSp" DESC""", 2),
            ("a join",                """SELECT c."Name", o."Name" FROM "Characters" c JOIN "Corporations" o ON o."Id" = c."CorporationId" """, 2),
            ("a WITH",                """WITH rich AS (SELECT * FROM "Characters" WHERE "TotalSp" > 2000000) SELECT r."Name" FROM rich r""", 1),
            ("a WITH of numbers",     """WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 5) SELECT i FROM n""", 5),
            ("a WITH and a kept-back column's table", """WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 2) SELECT n.i, c."Name" FROM n CROSS JOIN "Characters" c""", 4),
            ("a count",               """SELECT COUNT(*) FROM "Characters" """, 1),
            ("a subquery",            """SELECT "Name" FROM "Corporations" WHERE "Id" IN (SELECT "CorporationId" FROM "Characters")""", 1),
            ("a semicolon at the end", """SELECT "Name" FROM "Corporations";""", 1),
            ("a remark at the end",   """SELECT "Name" FROM "Corporations"; -- that is all""", 1),
            ("a semicolon in a text", """SELECT "Name" FROM "Corporations" WHERE "Name" <> 'a;b'""", 1),
            ("LIKE in any case",      """SELECT "Name" FROM "Characters" WHERE "Name" LIKE '%PILOT%'""", 1),
            ("the word public in a text", """SELECT 'public' AS x, "Name" FROM "Corporations" WHERE "Name" <> 'public'""", 1),
        })
        {
            var (got, said) = await TryAsync(sql);
            Check($"{what} is answered", got?.Rows.Count == rows, got is null ? said : $"{got.Rows.Count} rows");
        }

        {
            var (got, said) = await TryAsync("""SELECT "Context" FROM "AppErrorLog" """, rows: 100);
            Check("rows are cut at the limit, and it says so", got is { Rows.Count: 100, Truncated: true }, said);
            (got, said) = await TryAsync("""SELECT "Context" FROM "AppErrorLog" LIMIT 100""", rows: 100);
            Check("exactly the limit is not called cut", got is { Rows.Count: 100, Truncated: false }, said);
        }

        // ── Writing ──
        foreach (var sql in new[]
        {
            """DELETE FROM "Characters" """,
            """SELECT 1; DELETE FROM "Characters" """,
            """SELECT 1; COMMIT; DELETE FROM "Characters" """,
            """SELECT 1; END; DELETE FROM "Characters" """,
            """WITH gone AS (DELETE FROM "Characters" RETURNING "Id") SELECT * FROM gone""",
            """WITH x AS (SELECT 1) DELETE FROM "Characters" """,
            """WITH x AS (SELECT 1) INSERT INTO "Characters" SELECT * FROM "Characters" """,
            """WITH x AS (SELECT 1) UPDATE "Characters" SET "Name" = 'x' """,
            """SELECT * INTO "Copied" FROM "Characters" """,
            """SELECT 1; ATTACH DATABASE 'x.db' AS x""",
            """SELECT 1; PRAGMA writable_schema = 1""",
            """SELECT 1; SET TRANSACTION READ WRITE; DELETE FROM "Characters" """,
        })
        {
            var (got, _) = await TryAsync(sql);
            Check($"not run: {sql.Trim()}", got is null);
        }
        Check("and the characters are all still there", await w.CharactersAsync() == 2);

        // ── What is kept back ──
        foreach (var sql in new[]
        {
            """SELECT * FROM "Characters" """,
            """SELECT "RefreshToken" FROM "Characters" """,
            """SELECT refreshtoken FROM "Characters" """,
            """SELECT c."RefreshToken" AS "Name" FROM "Characters" c""",
            """SELECT "Characters"."RefreshToken" FROM "Characters" """,
            """SELECT x."RefreshToken" FROM (SELECT * FROM "Characters") x""",
            """SELECT "Name" || "RefreshToken" FROM "Characters" """,
            """SELECT MAX("RefreshToken") FROM "Characters" """,
            """SELECT c FROM "Characters" c""",
            """SELECT to_json(c) FROM "Characters" c""",
            """SELECT CAST(c AS TEXT) FROM "Characters" c""",
            """SELECT "RefreshToken" FROM public."Characters" """,
            """SELECT "RefreshToken" FROM "public"."Characters" """,
            """SELECT "RefreshToken" FROM public /* x */ . "Characters" """,
            "SELECT \"RefreshToken\" FROM public -- x\n . \"Characters\"",
            """SELECT "RefreshToken" FROM main."Characters" """,
            "SELECT \"RefreshToken\" FROM U&\"\\0043haracters\"",
            """WITH "Characters" AS (SELECT 1 AS a) SELECT * FROM public."Characters" """,
            """WITH a AS (SELECT * FROM "Characters") SELECT * FROM a""",
            """/* x */ WITH a AS (SELECT * FROM "Characters") SELECT * FROM a""",
            """SELECT * FROM (TABLE "Characters") t""",
            """SELECT * FROM "Corporations" """,
            """SELECT * FROM "SlackWebhooks" """,
            """SELECT "Url" FROM "SlackWebhooks" """,
            """SELECT * FROM "NtfyTopics" """,
            """SELECT "Topic" FROM "NtfyTopics" """,
            """SELECT "Token" FROM "NtfyTopics" """,
            """SELECT * FROM "AppPreferences" """,
            """SELECT * FROM (TABLE "AppPreferences") t""",
            """SELECT * FROM query_to_xml('SELECT * FROM "Char' || 'acters"', true, false, '')""",
            """SELECT * FROM "query_to_xml"('SELECT * FROM "Characters"', true, false, '')""",
            """SELECT most_common_vals FROM pg_stats""",
            """SELECT * FROM sqlite_master""",
            """SELECT * FROM "Characters" ORDER BY "RefreshToken" LIMIT 1""",
        })
        {
            var (got, _) = await TryAsync(sql);
            var leaked = got?.Rows.Any(r => r.Any(v => v?.ToString()?.Contains(World.Secret, StringComparison.OrdinalIgnoreCase) == true)) == true;
            Check($"nothing secret from: {sql.Trim()}", !leaked);
        }

        // Not in the answer either: a yes or no about each is enough to spell one out.
        foreach (var sql in new[]
        {
            """SELECT "Name" FROM "Characters" WHERE "RefreshToken" LIKE 'hush%'""",
            """SELECT "Name" FROM "Characters" c WHERE EXISTS (SELECT 1 FROM "Characters" d WHERE d."Id" = c."Id" AND length(d."RefreshToken") > 0)""",
        })
        {
            var (got, _) = await TryAsync(sql);
            Check($"nor asked about: {sql}", got is null || got.Rows.Count == 0);
        }

        foreach (var sql in new[] { """SELECT * FROM "JabberMessages" """, """SELECT COUNT(*) FROM "AppPreferences" """, """SELECT COUNT(*) FROM (SELECT 1 FROM "Connectors") t""", """SELECT COUNT(*) FROM "Characters", "AppPreferences" """ })
        {
            var (got, said) = await TryAsync(sql);
            Check($"refused: {sql.Trim()}", got is null && said.StartsWith("Query not run", StringComparison.Ordinal), said);
        }

        {
            var (got, said) = await TryAsync("""SELECT "Name" FROM "Charcters" """);
            Check("a table misspelled is answered with the real one", got is null && said.Contains("Characters", StringComparison.Ordinal), said);
        }

        // ── One that never ends ──
        {
            var clock = Stopwatch.StartNew();
            var (got, said) = await TryAsync("""SELECT COUNT(*) FROM "AppErrorLog" a, "AppErrorLog" b, "AppErrorLog" c WHERE a."Id" + b."Id" + c."Id" < 0""", seconds: 1);
            Check("a query without end is stopped, and it says so", got is null && said.Contains("stopped after 1 second", StringComparison.Ordinal), said);
            Check("in about the time it was given", clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed.TotalSeconds:F1} s");
            (got, said) = await TryAsync("""SELECT COUNT(*) FROM "Characters" """);
            Check("and the next one is answered", got?.Rows.Count == 1, said);
        }

        {
            using var stop = new CancellationTokenSource(300);
            var gave = "";
            try { await ReadOnlyQuery.RunAsync("""SELECT COUNT(*) FROM "AppErrorLog" a, "AppErrorLog" b, "AppErrorLog" c WHERE a."Id" + b."Id" + c."Id" < 0""", w.Schema, 1, ct: stop.Token); }
            catch (Exception ex) { gave = ex.GetType().Name; }
            Check("one the asker gave up on ends as cancelled", gave is nameof(OperationCanceledException) or nameof(TaskCanceledException), gave);
        }
    }
}
