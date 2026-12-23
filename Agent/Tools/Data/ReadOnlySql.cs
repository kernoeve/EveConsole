using System.Text;
using System.Text.RegularExpressions;

namespace EveConsole.Agent.Tools.Data;

/// <summary>
/// The rules every agent-written SQL statement passes before the database sees it. Shared by
/// query_database and show_query, so a statement the one refuses the other refuses too.
/// </summary>
public static partial class ReadOnlySql
{
    /// <summary>
    /// Why the statement may not run, or null when it may.
    ///
    /// <para>Only SELECT, or a CTE that begins WITH. Anything else is refused on the first word —
    /// a read-only tool that let one UPDATE through would not be read-only.</para>
    /// </summary>
    public static string? Reject(string sql, AgentSchema? schema)
    {
        var firstWord = sql.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
                           .FirstOrDefault() ?? "";
        if (!firstWord.Equals("SELECT", StringComparison.OrdinalIgnoreCase)
            && !firstWord.Equals("WITH", StringComparison.OrdinalIgnoreCase))
            return "Only SELECT (or CTEs starting with WITH...SELECT) are permitted.";

        // ⚠️ PostgreSQL's Unicode escapes spell a name without its letters: U&"\0043onnectors" is the Connectors
        // table, and no check by name below would see it. Nothing the agent is asked about needs them.
        if (sql.Contains("U&\"", StringComparison.OrdinalIgnoreCase) || sql.Contains("U&'", StringComparison.OrdinalIgnoreCase))
            return "Query not run — U& escapes are not available.";

        // ⚠️ By name, wherever it appears: ValidateTables only looks after FROM and JOIN, and a subquery written
        // (TABLE x) has neither. What it holds is encrypted, and still has no business going to a model provider.
        if (sql.Contains(Services.SharedLogins.Table, StringComparison.OrdinalIgnoreCase))
            return "Query not run — no such table.";

        // ⚠️ The same for the shared preferences: among them are the keys this database signs in to the online
        // services with, and any of them would let whoever read it act as the owner there.
        if (sql.Contains(AgentSchema.PreferencesTable, StringComparison.OrdinalIgnoreCase))
            return "Query not run — no such table.";

        // ⚠️ And for the connectors the user set up: the table holds each connector's key.
        if (sql.Contains(AgentSchema.ConnectorsTable, StringComparison.OrdinalIgnoreCase))
            return "Query not run — no such table.";

        // ⚠️ And whatever runs a query built from a string, or shows a table's contents some other way, on
        // PostgreSQL: query_to_xml('select * from "App' || 'Preferences"', ...) never names the table, and the
        // planner's statistics hold sample values of every column. By name, as above; nothing the agent is
        // asked about needs them.
        foreach (var way in IndirectReads)
            if (sql.Contains(way, StringComparison.OrdinalIgnoreCase))
                return "Query not run — " + way + " is not available.";

        return ValidateTables(sql, schema);
    }

    private static readonly string[] IndirectReads =
    [
        "query_to_xml", "table_to_xml", "cursor_to_xml", "schema_to_xml", "database_to_xml",
        "pg_stats", "pg_statistic", "pg_read_file", "pg_read_binary_file", "lo_get", "lo_export", "dblink",
    ];

    // WITH x AS (...), WITH RECURSIVE x AS (...), and either with its columns named: x(a, b) AS (...).
    [GeneratedRegex(@"(?:\bWITH\b(?:\s+RECURSIVE\b)?|,)\s*""?([A-Za-z_][A-Za-z0-9_]*)""?(?:\s*\([^()]*\))?\s+AS\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex CteName { get; }
    [GeneratedRegex(@"\b(?:FROM|JOIN)\s+""?([A-Za-z_][A-Za-z0-9_]*)""?", RegexOptions.IgnoreCase)]
    private static partial Regex TableName { get; }

    /// <summary>
    /// Rejects a query naming a table that does not exist, and says which ones do.
    ///
    /// <para>⚠️ This exists because the failure it catches is silent. On SQLite an unknown
    /// double-quoted identifier is not an error — it is a string literal — so a guessed name comes
    /// back as rows full of the guess, which reads like data. The agent then answers confidently
    /// from nothing. Refusing up front, with the real names attached, turns that into one more
    /// round trip instead of a wrong answer.</para>
    ///
    /// <para>⚠️ Deliberately narrow. It only inspects what follows FROM and JOIN, and only rejects
    /// a name it is sure about — CTEs defined in the same statement are collected first and
    /// allowed. A validator that blocks working SQL would be worse than the fault it prevents, so
    /// anything it cannot classify is let through to the database to judge.</para>
    /// </summary>
    private static string? ValidateTables(string sql, AgentSchema? schema)
    {
        if (schema is null) return null;

        // Names introduced by this statement itself: WITH x AS (...), and any alias that follows.
        var cte = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in CteName.Matches(sql))
            cte.Add(m.Groups[1].Value);

        var unknown = new List<string>();

        foreach (Match m in TableName.Matches(sql))
        {
            var name = m.Groups[1].Value;
            if (cte.Contains(name) || schema.Has(name)) continue;
            if (!unknown.Contains(name, StringComparer.OrdinalIgnoreCase)) unknown.Add(name);
        }

        if (unknown.Count == 0) return null;

        var sb = new StringBuilder();
        sb.Append("Query not run — no such table: ")
          .Append(string.Join(", ", unknown))
          .Append('.');

        foreach (var name in unknown)
        {
            var near = schema.Nearest(name, 5);
            if (near.Count > 0)
                sb.Append($" Closest to '{name}': {string.Join(", ", near)}.");
        }

        sb.Append(" Use describe_tables to confirm columns before retrying.");
        return sb.ToString();
    }
}
