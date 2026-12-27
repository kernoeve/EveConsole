using EveConsole.ViewModels;
using Markdig.Extensions.Tables;

namespace EveConsole.Tests.Chat;

/// <summary>A table filled in cell by cell, and the Markdown it is kept as: the one always has to come back from the other.</summary>
public class ChatTableTests
{
    private static string Seen(ChatTable table) => string.Join('\n', table.Rows.Select(r => string.Join('\u2502',
        r.Select(c => string.Concat(c.Text.Select((l, i) => c.Marks[i] == default || char.IsWhiteSpace(l) ? $"{l}" : $"{l}<{(int)c.Marks[i].Style}{c.Marks[i].Url}>"))))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_table_nobody_filled_in_yet_is_one(bool article)
    {
        foreach (var (columns, rows) in new[] { (3, 4), (1, 2), (12, 60), (2, 2) })
        {
            var table = ChatTable.Blank(columns, rows);
            var back  = ChatTable.Read(table.ToMarkdown(article), article);
            Assert.NotNull(back);
            Assert.True(back.IsEmpty);
            Assert.Equal((columns, rows), (back.Columns.Count, back.Rows.Count));
        }
    }

    [Fact]
    public void Its_cells_are_under_each_other_and_stand_as_chosen()
    {
        var table = ChatTable.Blank(3, 3);
        table.Put(0, 0, [["Hull", "Role", "Pilots"], ["A|B", "🎉", "3"], ["Longer name", "", "12"]]);
        table.Columns[1] = TableColumnAlign.Center;
        table.Columns[2] = TableColumnAlign.Right;
        const string markdown = "| Hull        | Role | Pilots |\n| ----------- | :--: | -----: |\n| A\\|B        |  🎉  |      3 |\n| Longer name |      |     12 |";
        Assert.Equal(markdown, table.ToMarkdown(article: false));
        var back = ChatTable.Read(markdown, article: false);
        Assert.NotNull(back);
        Assert.Equal(Seen(table), Seen(back));
        Assert.Equal([null, TableColumnAlign.Center, TableColumnAlign.Right], back.Columns);
    }

    [Theory]
    [InlineData("a | b\n--|:-:\n**1** | [2](https://example.com)", true)]
    [InlineData("|a|b|\n|-|-|\n|only one|", true)]
    [InlineData("| a |\n|---|\n| ![it](https://example.com/x.png) |", false)]
    [InlineData("| a |\n|---|\n| one<br>two |", false)]
    [InlineData("<div>\nno table\n</div>", false)]
    [InlineData("| a |", false)]
    public void Only_what_its_cells_have_a_place_for_is_opened(string markdown, bool opens) => Assert.Equal(opens, ChatTable.Read(markdown, article: true) is not null);

    [Fact]
    public void Cells_copied_elsewhere_are_put_in_where_they_go()
    {
        Assert.Equal([["Ship", "Count"], ["\"Quoted\" one", "2"], ["with a break", "3"], ["", "4"]], ChatTable.Copied("Ship\tCount\r\n\"\"\"Quoted\"\" one\"\t2\r\n\"with a\nbreak\"\t3\r\n\t4\r\n"));
        Assert.Equal([["\"as it\" is"]], ChatTable.Copied("\"as it\" is"));

        var table = ChatTable.Blank(2, 2);
        table.Put(1, 1, [["a", "b"], ["c", "d"]]);
        Assert.Equal("\u2502\u2502\n\u2502a\u2502b\n\u2502c\u2502d", Seen(table));
        table.Put(0, 0, [.. Enumerable.Repeat<IReadOnlyList<string>>([.. Enumerable.Repeat("x", 100)], 100)]);
        Assert.Equal((ChatTable.MostColumns, ChatTable.MostRows), (table.Columns.Count, table.Rows.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Anything_written_in_a_cell_comes_back_the_same(bool article)
    {
        string[] words = ["a", "bc", " ", "*", "**", "_", "~", "~~", "+", "++", "=", "==", "^", "|", "`", "``", "\\", "[", "]", "](", "<", ">", "&", "#", "# ", "-", "---", "- ", "1. ", "• ", "☐ ", ":", ":-:", "https://example.com/a_b", "https://e.com/a|b", "é", "😀", "@Bo"];
        ChatStyle[] styles = [ChatStyle.Bold, ChatStyle.Italic, ChatStyle.Underline, ChatStyle.Strike, ChatStyle.Code, .. article ? [ChatStyle.Highlight, ChatStyle.Raised] : Array.Empty<ChatStyle>()];
        var random = new Random(20261228);
        var failed = new List<string>();
        for (var run = 0; run < 8_000; run++)
        {
            var table = ChatTable.Blank(random.Next(1, 4), random.Next(2, 4));
            foreach (var row in table.Rows)
                for (var c = 0; c < row.Count; c++)
                {
                    var text  = string.Concat(Enumerable.Range(0, random.Next(0, 7)).Select(_ => words[random.Next(words.Length)])).Trim();
                    var marks = new ChatMark[text.Length];
                    for (var n = text.Length == 0 ? 0 : random.Next(0, 3); n > 0; n--)
                    {
                        var (from, style) = (random.Next(text.Length), styles[random.Next(styles.Length)]);
                        for (var i = from; i < Math.Min(text.Length, from + random.Next(1, 6)); i++) if (!char.IsSurrogate(text[i])) marks[i] = new ChatMark(marks[i].Style | style);
                    }
                    row[c] = new ChatRich(text, marks);
                }
            var sent = table.ToMarkdown(article);
            var back = ChatTable.Read(sent, article);
            if (back is null || Seen(back) != Seen(table)) failed.Add($"{Seen(table)}\n  sent {sent}\n  back {(back is null ? "nothing" : Seen(back))}".Replace("\n", "\\n", StringComparison.Ordinal));
        }
        Assert.True(failed.Count == 0, $"{failed.Count} do not:\n" + string.Join("\n", failed.OrderBy(f => f.Length).Take(14)));
    }
}
