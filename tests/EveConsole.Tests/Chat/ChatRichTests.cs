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
