using System.Data.Common;
using System.Globalization;
using System.Text;
using EveConsole.Data;

namespace EveConsole.Services;

/// <summary>One table as a grid asks for it.</summary>
/// <param name="Table">⚠️ Goes into the SQL as it is, like the columns: from the app's own list, never typed.</param>
/// <param name="SortColumn">The column to order by, or null for <paramref name="OrderBy"/>, the table's own order.</param>
public sealed record TableQuery(string Table, IReadOnlyList<ColumnFilter> Filters, string? SortColumn, bool Descending, string? OrderBy);

/// <summary>Some of a table's rows as text, its columns, and how many rows match in all.</summary>
public sealed record TablePage(List<string> Columns, List<Dictionary<string, string>> Rows, int Total);

/// <summary>Reads any table as it is, for the Data Explorer.</summary>
public sealed class TableBrowser
{
    public async Task<TablePage> PageAsync(TableQuery query, int offset, int limit, CancellationToken ct = default)
    {
        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);

        int total;
        using (var count = conn.Command($"""SELECT COUNT(*) FROM "{query.Table}" {Where(query)}"""))
        {
            AddValues(count, query);
            total = Convert.ToInt32(await count.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0);
        }

        using var cmd = conn.Command($"""
            SELECT * FROM "{query.Table}" {Where(query)} {Order(query)}
            LIMIT {limit} OFFSET {offset}
            """);
        AddValues(cmd, query);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var rows = new List<Dictionary<string, string>>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var row = new Dictionary<string, string>(columns.Count);
            for (var i = 0; i < columns.Count; i++)
                row[columns[i]] = reader.IsDBNull(i) ? "" : reader.GetValue(i).ToString()!;
            rows.Add(row);
        }
        return new TablePage(columns, rows, total);
    }

    /// <summary>
    /// Writes every matching row as CSV, one at a time off the reader, so a table of a million rows never sits in memory.
    /// Numbers are written invariant and dates as UTC "yyyy-MM-dd HH:mm:ss", for the tools that will read the file.
    /// </summary>
    /// <param name="written">Told after each row how many there are so far.</param>
    public async Task ExportCsvAsync(TableQuery query, Stream stream, Action<int> written, CancellationToken ct = default)
    {
        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.Command($"""SELECT * FROM "{query.Table}" {Where(query)} {Order(query)}""");
        AddValues(cmd, query);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16) { NewLine = "\r\n" };
        var fields = new string[reader.FieldCount];
        for (var i = 0; i < fields.Length; i++) fields[i] = CsvField(reader.GetName(i));
        await writer.WriteLineAsync(string.Join(",", fields)).ConfigureAwait(false);
        var rows = 0;
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();   // the SQLite reader does not look at the token itself
            for (var i = 0; i < fields.Length; i++)
                fields[i] = reader.IsDBNull(i) ? "" : CsvField(CsvValue(reader.GetValue(i)));
            await writer.WriteLineAsync(string.Join(",", fields)).ConfigureAwait(false);
            written(++rows);
        }
        await writer.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string Where(TableQuery query) =>
        query.Filters.Count == 0 ? "" : $"WHERE {string.Join(" AND ", query.Filters.Select((f, i) => SqlFilter.Clause(f.Column, f.Op, i)))}";

    private static string Order(TableQuery query) =>
        query.SortColumn is not null ? $"ORDER BY \"{query.SortColumn}\" {(query.Descending ? "DESC" : "ASC")}"
        : query.OrderBy is not null  ? $"ORDER BY {query.OrderBy}" : "";

    private static void AddValues(DbCommand cmd, TableQuery query)
    {
        for (var i = 0; i < query.Filters.Count; i++)
            cmd.AddWithValue($"@fv{i}", SqlFilter.Value(query.Filters[i].Op, query.Filters[i].Value));
    }

    private static readonly char[] CsvSpecial = ['"', ',', '\r', '\n'];

    /// <summary>A field as RFC 4180 has it: quoted when it holds a comma, a quote or a line break,
    /// a quote inside doubled.</summary>
    private static string CsvField(string s) =>
        s.IndexOfAny(CsvSpecial) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";

    /// <summary>A value as a tool reads it: invariant numbers, UTC dates, whatever the engine gave otherwise.</summary>
    private static string CsvValue(object v) => v switch
    {
        DateTime d       => d.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable f   => f.ToString(null, CultureInfo.InvariantCulture),
        _                => v.ToString() ?? "",
    };
}
