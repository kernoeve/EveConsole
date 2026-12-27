using System.Globalization;
using System.Text;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;

namespace EveConsole.ViewModels;

/// <summary>A table of a message or an article as its cells, to be filled in as such: what is kept is its Markdown, one line to a row.</summary>
public sealed class ChatTable
{
    public const int MostColumns = 12, MostRows = 60;

    /// <summary>How each column stands: null as it comes, to the left.</summary>
    public List<TableColumnAlign?> Columns { get; } = [];

    /// <summary>Its rows, the headings first. Each has as many cells as there are columns.</summary>
    public List<List<ChatRich>> Rows { get; } = [];

    public bool IsEmpty => Rows.All(r => r.All(c => string.IsNullOrWhiteSpace(c.Text)));

    public static ChatTable Blank(int columns, int rows)
    {
        var table = new ChatTable();
        table.Columns.AddRange(new TableColumnAlign?[columns]);
        for (var i = 0; i < rows; i++) table.AddRow(i);
        return table;
    }

    public void AddRow(int at) => Rows.Insert(at, [.. Enumerable.Repeat(ChatRich.Empty, Columns.Count)]);

    public void AddColumn(int at)
    {
        Columns.Insert(at, null);
        foreach (var row in Rows) row.Insert(at, ChatRich.Empty);
    }

    public void RemoveColumn(int at)
    {
        Columns.RemoveAt(at);
        foreach (var row in Rows) row.RemoveAt(at);
    }

    /// <summary>Puts copied cells in from one on, with more rows and columns where they are needed and there may be.</summary>
    public void Put(int row, int column, IReadOnlyList<IReadOnlyList<string>> copied)
    {
        while (Columns.Count < Math.Min(MostColumns, column + copied.Max(c => c.Count))) AddColumn(Columns.Count);
        while (Rows.Count < Math.Min(MostRows, row + copied.Count)) AddRow(Rows.Count);
        for (var r = 0; r < copied.Count && row + r < Rows.Count; r++)
            for (var c = 0; c < copied[r].Count && column + c < Columns.Count; c++) Rows[row + r][column + c] = ChatRich.Plain(copied[r][c]);
    }

    /// <summary>What a spreadsheet, or a list in the game, copies: a tab between cells, and quotes round one that has a line break in it.</summary>
    public static List<List<string>> Copied(string text)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n');
        var rows = new List<List<string>> { new() };
        for (var at = 0; ;)
        {
            var cell = new StringBuilder();
            if (at < text.Length && text[at] == '"' && Closing(text, at) is > 0 and var close)
            {
                cell.Append(text, at + 1, close - at - 1).Replace("\"\"", "\"");
                at = close + 1;
            }
            else for (; at < text.Length && text[at] is not ('\t' or '\n'); at++) cell.Append(text[at]);
            rows[^1].Add(string.Join(' ', cell.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
            if (at >= text.Length) return rows;
            if (text[at++] == '\n') rows.Add([]);
        }
    }

    /// <summary>Where a cell in quotes ends, or 0 when they are only what it begins with.</summary>
    private static int Closing(string text, int from)
    {
        for (var at = from + 1; at < text.Length; at++)
        {
            if (text[at] != '"') continue;
            if (at + 1 < text.Length && text[at + 1] == '"') { at++; continue; }
            return at + 1 == text.Length || text[at + 1] is '\t' or '\n' ? at : 0;
        }
        return 0;
    }

    // ── As Markdown ───────────────────────────────────────────────────────────

    /// <summary>The table some lines are, or null when they are none, or one with something in it no cell here has a place for.</summary>
    public static ChatTable? Read(string markdown, bool article)
    {
        try
        {
            if (Markdown.Parse(markdown, article ? ChatRich.ArticlePipeline : ChatRich.Pipeline) is not [Table found]) return null;
            var table = new ChatTable();
            var rows  = found.OfType<TableRow>().ToList();
            var width = rows.Max(r => r.Count);
            if (width > MostColumns || rows.Count > MostRows) return null;
            for (var i = 0; i < width; i++) table.Columns.Add(i < found.ColumnDefinitions.Count ? found.ColumnDefinitions[i].Alignment : null);
            foreach (var row in rows) table.Rows.Add([.. Enumerable.Range(0, width).Select(i => i < row.Count ? ChatRich.OfCell((TableCell)row[i], markdown, article) : ChatRich.Empty)]);
            return ChatRich.SaysTheSame(markdown, table.ToMarkdown(article), article) ? table : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>Its lines, with the cells under each other, as they are seen where it is not a table yet.</summary>
    public string ToMarkdown(bool article)
    {
        var cells  = Rows.Select(r => r.Select(c => c.ToCell(article)).ToList()).ToList();
        var widths = Columns.Select((_, i) => cells.Max(r => Math.Max(3, Wide(r[i])))).ToList();
        var lines  = cells.Select(r => "| " + string.Join(" | ", r.Select((c, i) => Set(c, i))) + " |").ToList();
        lines.Insert(1, "| " + string.Join(" | ", Columns.Select((a, i) =>
            (a is TableColumnAlign.Center or TableColumnAlign.Left ? ":" : "-") + new string('-', widths[i] - 2) + (a is TableColumnAlign.Center or TableColumnAlign.Right ? ":" : "-"))) + " |");
        return string.Join('\n', lines);

        string Set(string cell, int column)
        {
            var room = widths[column] - Wide(cell);
            var left = Columns[column] switch { TableColumnAlign.Right => room, TableColumnAlign.Center => room / 2, _ => 0 };
            return new string(' ', left) + cell + new string(' ', room - left);
        }
    }

    /// <summary>How many letters wide it is, an emoji being two.</summary>
    private static int Wide(string text)
    {
        var wide = 0;
        for (var all = StringInfo.GetTextElementEnumerator(text); all.MoveNext();) wide += all.GetTextElement() is "\u200B" ? 0 : char.IsHighSurrogate(all.GetTextElement()[0]) ? 2 : 1;
        return wide;
    }
}
