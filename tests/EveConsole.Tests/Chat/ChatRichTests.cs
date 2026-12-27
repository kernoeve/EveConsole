using System.Text;
using System.Text.RegularExpressions;
using EveConsole.ViewModels;

namespace EveConsole.Tests.Chat;

/// <summary>A message written as it shows, and the Markdown it is sent as: the one always has to come back from the other.</summary>
public class ChatRichTests
{
    private static ChatRich Styled(string text, params (string Piece, ChatStyle Style, string? Url)[] pieces)
    {
        var marks = new ChatMark[text.Length];
        foreach (var (piece, style, url) in pieces)
        {
            var at = text.IndexOf(piece, StringComparison.Ordinal);
            for (var i = at; i < at + piece.Length; i++) marks[i] = new ChatMark(marks[i].Style | style, url ?? marks[i].Url);
        }
        return new ChatRich(text, marks);
    }

    /// <summary>The styles as text, with only what can be seen: a space is as bold as not.</summary>
    private static string Seen(ChatRich rich)
    {
        var text = new StringBuilder();
        for (var i = 0; i < rich.Text.Length; i++)
            text.Append(rich.Text[i]).Append(char.IsWhiteSpace(rich.Text[i]) || rich.Marks[i] == default ? "" : $"<{(int)rich.Marks[i].Style}{rich.Marks[i].Url}>");
        return text.ToString();
    }

    [Theory]
    [InlineData("Tonight at 19:00", "Tonight", ChatStyle.Bold, "**Tonight** at 19:00")]
    [InlineData("not earlier", "not", ChatStyle.Italic, "_not_ earlier")]
    [InlineData("unlikely", "like", ChatStyle.Italic, "un*like*ly")]
    [InlineData("gone", "gone", ChatStyle.Strike, "~~gone~~")]
    [InlineData("undocked", "dock", ChatStyle.Underline, "un++dock++ed")]
    [InlineData("run /fleet now", "/fleet", ChatStyle.Code, "run `/fleet` now")]
    [InlineData("a tick ` here", "tick `", ChatStyle.Code, "a `` tick ` `` here")]
    public void A_style_is_sent_as_markdown(string text, string piece, ChatStyle style, string markdown)
    {
        var rich = Styled(text, (piece, style, null));
        Assert.Equal(markdown, rich.ToMarkdown());
        Assert.Equal(Seen(rich), Seen(ChatRich.FromMarkdown(markdown)));
    }

    [Theory]
    [InlineData("2*3*4 and some_name, _really_ [not] a `sign`")]
    [InlineData("#1 is up\n---\n# not a heading")]
    [InlineData("- typed, not a list\n1) nor this\n> nor this")]
    [InlineData("C:\\temp\\*.txt")]
    [InlineData("<b>plain</b> &amp; <@123> <!everyone>")]
    [InlineData("See https://example.com/a_b_c*d (or www.example.com/x_y).")]
    [InlineData("C++ or c++, ++i and ++typed++\n+1 for that\n+ and that")]
    [InlineData("~~~\nwaves ~~like~~ this")]
    [InlineData("one\n\n\ntwo\n  set in")]
    [InlineData("[a]: https://example.com")]
    public void What_is_typed_shows_as_typed(string text)
    {
        var back = ChatRich.FromMarkdown(ChatRich.Plain(text).ToMarkdown());
        Assert.Equal(text, back.Text);
        Assert.All(back.Marks, m => Assert.Equal(default, m));
    }

    [Theory]
    [InlineData("Bring:\n• one\n• two\n  and more\n  • three\nThen go", "Bring:\n- one\n- two\n  and more\n  - three\n\nThen go")]
    [InlineData("1. one\n2. two\n\nafter", "1. one\n2. two\n\n\nafter")]
    [InlineData("▎ said\n▎ before\nyes", "> said\n> before\n\nyes")]
    [InlineData("5. is not a list after words", "5. is not a list after words")]
    public void Lists_and_quotes_are_lines(string text, string markdown)
    {
        Assert.Equal(markdown, ChatRich.Plain(text).ToMarkdown());
        Assert.Equal(text, ChatRich.FromMarkdown(markdown).Text);
    }

    [Fact]
    public void Code_and_links_come_back()
    {
        var code = Styled("Run:\nif (a*b)\n\n  { ``` }\nthen", ("if (a*b)\n\n  { ``` }\n", ChatStyle.Block, null));
        Assert.Equal("Run:\n````\nif (a*b)\n\n  { ``` }\n````\nthen", code.ToMarkdown());
        Assert.Equal(code.Text, ChatRich.FromMarkdown(code.ToMarkdown()).Text);

        var link = Styled("the plan (here)", ("plan", ChatStyle.Bold, "https://example.com/x_(y)"));
        Assert.Equal("the [**plan**](https://example.com/x_%28y%29) (here)", link.ToMarkdown());
        Assert.Equal("https://example.com/x_%28y%29", ChatRich.FromMarkdown(link.ToMarkdown()).Marks[5].Url);
    }

    [Fact]
    public void Anything_written_comes_back_the_same()
    {
        string[] words = ["a", "bc", " ", " ", "*", "**", "_", "~", "~~", "+", "++", "`", "```", "\\", "[", "]", "(", ")", "](", "<", ">", "&", "&lt;", "#", "-", "- ", "+ ", "1. ", "2) ", "• ", "▎ ", "\n", "\n", "\n\n", "😀", "é", ".", "!", ":", "https://e.com/a_b", "www.e.com", "@Bo", "=", "|", "  "];
        ChatStyle[] styles = [ChatStyle.Bold, ChatStyle.Italic, ChatStyle.Underline, ChatStyle.Strike, ChatStyle.Code];
        var random = new Random(20261226);
        var failed = new List<string>();
        for (var run = 0; run < 60_000; run++)
        {
            var text = Normal(string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => words[random.Next(words.Length)])));
            if (text.Length == 0) continue;
            var marks = new ChatMark[text.Length];
            for (var n = random.Next(0, 4); n > 0; n--)
            {
                var (from, style) = (random.Next(text.Length), styles[random.Next(styles.Length)]);
                for (var i = from; i < Math.Min(text.Length, from + random.Next(1, 8)) && text[i] != '\n'; i++) marks[i] = new ChatMark(marks[i].Style | style);
            }
            for (var i = 0; i < text.Length; i++) if (IsLead(text, i) || char.IsSurrogate(text[i]) && marks[i] != default) marks[i] = default;
            var rich = new ChatRich(text, marks);
            var sent = rich.ToMarkdown();
            var back = ChatRich.FromMarkdown(sent);
            if (Seen(back) != Seen(rich)) failed.Add($"{Seen(rich)}\n  sent {sent}\n  back {Seen(back)}".Replace("\n", "\\n", StringComparison.Ordinal));
        }
        Assert.True(failed.Count == 0, $"{failed.Count} do not:\n" + string.Join("\n", failed.OrderBy(f => f.Length).Take(12)));
    }

    [Fact]
    public void An_announcement_has_headings_lines_checklists_and_tables()
    {
        const string table = "| Hull | Role |\n| ---- | ---- |\n| A \\| B | @Bo |\n|      |      |";
        var text = $"Fleet #1 tonight\nWho comes:\nand how\n{table}\n{ChatRich.Rule}\n☐ ships\n☑ ammo\nThen go | now\n\n{table}\n\n{table}";
        var rich = Styled(text, ("Fleet #1 tonight", ChatStyle.Heading1, null), ("tonight", ChatStyle.Italic, null));
        var marks = rich.Marks.ToArray();
        for (var at = text.IndexOf(table, StringComparison.Ordinal); at >= 0; at = text.IndexOf(table, at + 1, StringComparison.Ordinal)) Array.Fill(marks, new ChatMark(ChatStyle.Raw), at, table.Length);
        rich = new ChatRich(text, marks);
        var sent = rich.ToMarkdown();
        Assert.Equal($"# Fleet \\#1 _tonight_\nWho comes:\nand how\n\n{table}\n\n---\n- [ ] ships\n- [x] ammo\n\nThen go \\| now\n\n\n{table}\n\n{table}", sent);
        Assert.Equal(Seen(rich), Seen(ChatRich.FromMarkdown(sent)));
    }

    [Fact]
    public void Dashes_right_under_words_are_only_that_and_a_message_has_no_highlight() =>
        Assert.Equal("Title\n---\n==x== H~2~O", ChatRich.FromMarkdown("Title\n---\n==x== H~2~O").Text);

    // ── Articles ──────────────────────────────────────────────────────────────

    private static ChatRich Article(string text, params (string Piece, ChatStyle Style, string? Url)[] pieces) => Styled(text, pieces);

    [Fact]
    public void An_article_has_all_that_markdown_can_say()
    {
        const string table = "| Hull | Role |\n| ---- | ---- |\n| A \\| B | _tackle_ |";
        var text = $"Fleets #1\nWho comes:\nand how\n\nParts\n☐ ships\n☑ ammo\n  ☐ drones\n{ChatRich.Rule}\n{table}\n\nE = mc2, H2O | done";
        var rich = Article(text, ("Fleets #1", ChatStyle.Heading1, null), ("Parts", ChatStyle.Heading3, null), (table, ChatStyle.Raw, null), ("mc", ChatStyle.Highlight, null), ("2,", ChatStyle.Raised, null), ("2O", ChatStyle.Lowered, null));
        var sent = rich.ToMarkdown(article: true);
        Assert.Equal($"# Fleets \\#1\nWho comes:\\\nand how\n\n### Parts\n- [ ] ships\n- [x] ammo\n  - [ ] drones\n\n---\n\n{table}\n\n\nE \\= ==mc==^2,^ H~2O~ \\| done", sent);
        Assert.Equal(Seen(rich), Seen(ChatRich.FromMarkdown(sent, article: true)));
        Assert.True(ChatRich.Keeps(sent));
    }

    [Theory]
    [InlineData("# Title\n\nWords that were\nbroken anywhere, with **bold** and [a link](https://example.com).\n\n* one\n* two\n    1. in it\n\n***\n\n> said\n> on\n\n```\nas  it is\n```\n\na | b\n--|:-:\n1 | 2\n\nEnd", true)]
    [InlineData("Title\n=====\n\nUnder\n-----\n\n1) one\n2) two\n\nthen\n\n    code", true)]
    [InlineData("1. one\n\n   more of it\n2. two", false)]
    [InlineData("- loose\n\n- items\n\nafter  \nthe break", true)]
    [InlineData("<div>\nas it is\n</div>\n\nafter", true)]
    [InlineData("- [ ] todo\n- [x] done\n- neither", true)]
    [InlineData("", true)]
    [InlineData("a picture: ![of it](https://images.example.com/x.png)", false)]
    [InlineData("- item\n\n  ```\n  code in it\n  ```", false)]
    [InlineData("> | a | b |\n> |---|---|\n> | 1 | 2 |", false)]
    [InlineData("[titled](https://example.com \"what it is\")", false)]
    [InlineData("some <b>HTML</b>", false)]
    public void What_the_box_has_no_place_for_is_known_before_it_is_lost(string markdown, bool keeps) => Assert.Equal(keeps, ChatRich.Keeps(markdown));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Anything_written_in_lines_comes_back_the_same(bool article)
    {
        string[] words = ["a", "bc", " ", " ", "*", "_", "~", "~~", "+", "++", "=", "==", "^", "|", "`", "\\", "[", "]", "[ ] ", "](", "<", ">", "&", "#", "# ", "## ", "-", "--", "- ", "1. ", "• ", "☐ ", "☑ ", "▎ ", "\n", "\n", "\n\n", "https://example.com/a^b|c", "é", ChatRich.Rule];
        ChatStyle[] styles = [ChatStyle.Bold, ChatStyle.Italic, ChatStyle.Underline, ChatStyle.Strike, ChatStyle.Code, .. article ? [ChatStyle.Highlight, ChatStyle.Raised, ChatStyle.Lowered] : Array.Empty<ChatStyle>()];
        var random = new Random(20261227);
        var failed = new List<string>();
        for (var run = 0; run < 40_000; run++)
        {
            var text = Regex.Replace(string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => words[random.Next(words.Length)])), @"☑|☐", "•");
            text = Normal(Regex.Replace(text, $"(?<!^){ChatRich.Rule}|{ChatRich.Rule}(?!$)", "", RegexOptions.Multiline));
            if (text.Length == 0) continue;
            var marks = new ChatMark[text.Length];
            for (var n = random.Next(0, 4); n > 0; n--)
            {
                var (from, style) = (random.Next(text.Length), styles[random.Next(styles.Length)]);
                for (var i = from; i < Math.Min(text.Length, from + random.Next(1, 8)) && text[i] != '\n'; i++) marks[i] = new ChatMark(marks[i].Style | style);
            }
            // Some lines of words are headings, and no more than that.
            for (var start = 0; start < text.Length; start = (text.IndexOf('\n', start) is >= 0 and var end ? end : text.Length) + 1)
            {
                var stop = text.IndexOf('\n', start) is >= 0 and var at ? at : text.Length;
                if (stop == start || IsLead(text, start) || text[start..stop] == ChatRich.Rule || random.Next(4) > 0) continue;
                for (var i = start; i < stop; i++) marks[i] = new ChatMark(marks[i].Style | ChatStyle.Heading2);
            }
            for (var i = 0; i < text.Length; i++) if (IsLead(text, i) || text[i] == ChatRich.Rule[0]) marks[i] = default;
            for (var i = 0; i < text.Length; i++) if (marks[i].Has(ChatStyle.Raised) && marks[i].Has(ChatStyle.Lowered)) marks[i] = new ChatMark(marks[i].Style & ~ChatStyle.Lowered);
            var rich = new ChatRich(text, marks);
            var sent = rich.ToMarkdown(article);
            var back = ChatRich.FromMarkdown(sent, article);
            if (Seen(back) != Seen(rich)) failed.Add($"{Seen(rich)}\n  sent {sent}\n  back {Seen(back)}".Replace("\n", "\\n", StringComparison.Ordinal));
        }
        Assert.True(failed.Count == 0, $"{failed.Count} do not:\n" + string.Join("\n", failed.OrderBy(f => f.Length).Take(14)));
    }

    // What a line begins with is not part of its words.
    private static bool IsLead(string text, int at)
    {
        var line = text.LastIndexOf('\n', at == 0 ? 0 : at - 1) + 1;
        if (at == 0) line = 0;
        var lead = Regex.Match(text[line..], @"^(▎ ?)*( *(•|\d+\.) )?");
        return at < line + lead.Length;
    }

    // Only what the box itself lets anybody write: no line ends in a space, no list is empty, begins further in or skips a number.
    private static string Normal(string text)
    {
        text = Regex.Replace(text, @"[ ]+(?=\n|$)", "").Trim('\n', ' ');
        text = Regex.Replace(text, @"^(▎ ?)*▎$|^(▎ )*\s*(•|\d+\.)$|^▎.*$|^ +(•|\d+\.) .*$|^\d+\. .*$", "", RegexOptions.Multiline);
        text = Regex.Replace(text, @"(?<=^• )[ ]+", "", RegexOptions.Multiline);
        text = text.Trim('\n', ' ');
        return text == ChatRich.Quote.TrimEnd() ? "" : text;   // Left when what was over it went.
    }
}
