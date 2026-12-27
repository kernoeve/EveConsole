using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Parsers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace EveConsole.ViewModels;

/// <summary>How a piece of a message is written. <see cref="Highlight"/>, <see cref="Raised"/> and <see cref="Lowered"/> only an article has.</summary>
[Flags]
public enum ChatStyle
{
    None = 0, Bold = 1, Italic = 2, Strike = 4, Code = 8, Block = 16, Underline = 32, Highlight = 64, Raised = 128, Lowered = 256,
    /// <summary>Lines kept as the Markdown they are, such as a table.</summary>
    Raw = 512,
    Heading1 = 1024, Heading2 = 2048, Heading3 = 4096, Heading4 = 8192,

    Headings = Heading1 | Heading2 | Heading3 | Heading4,
    /// <summary>What a whole line is, with nothing else about its characters.</summary>
    Whole = Block | Raw,
}

/// <summary>What one character of a message being written has: its style, and where it leads if it is part of a link.</summary>
public readonly record struct ChatMark(ChatStyle Style, string? Url = null)
{
    public bool Has(ChatStyle style) => (Style & style) != 0;
}

/// <summary>
/// A message as it is written: the words as they show, with what each character looks like beside them,
/// so that nobody types or sees the signs of Markdown, which is only how it is sent and kept.
///
/// <para>A list or a quote is in the words themselves, as its line begins with a bullet, a number or a bar.
/// A block of code is every line whose characters say so, its line break included; a table is too, as it is in Markdown.</para>
///
/// <para>An article is written the same way, and has a few more styles. ⚠️ Not all that Markdown can say has a place here: <see cref="Keeps"/> tells.</para>
/// </summary>
/// <param name="Marks">One for each character of the text.</param>
public sealed partial record ChatRich(string Text, IReadOnlyList<ChatMark> Marks)
{
    public const string Bullet = "• ", Quote = "▎ ", Undone = "☐ ", Done = "☑ ";

    /// <summary>A line across, in an article.</summary>
    public const string Rule = "────────────────────";

    /// <summary>Between a sign of Markdown and what it would otherwise not be read beside. Nothing shows of it.</summary>
    private const char Joint = '\u200B';
    private const char HardSpace = '\u00A0';

    public static readonly ChatRich Empty = new("", []);

    public static ChatRich Plain(string text) => new(text, new ChatMark[text.Length]);

    /// <summary>
    /// What is formatted in a chat message: emphasis, code, quotes, lists, links, headings, lines across and tables,
    /// with a line break where one was typed. ⚠️ Not HTML, an indent is only an indent, and dashes right under words
    /// are only that. Markdown has no underline: <c>++</c> is the usual sign for it.
    /// </summary>
    public static MarkdownPipeline Pipeline { get; } = BuildPipeline();

    private static MarkdownPipeline BuildPipeline()
    {
        var chat = new MarkdownPipelineBuilder().UseEmphasisExtras(EmphasisExtraOptions.Strikethrough | EmphasisExtraOptions.Inserted)
            .UsePipeTables().UseTaskLists().UseAutoLinks().UseSoftlineBreakAsHardlineBreak().DisableHtml();
        chat.BlockParsers.Find<ParagraphBlockParser>()!.ParseSetexHeadings = false;
        chat.BlockParsers.TryRemove<IndentedCodeBlockParser>();
        return chat.Build();
    }

    /// <summary>
    /// What an article can have, and an agent's document. ⚠️ Unlike in a chat message a single line break is only a
    /// space, as Markdown has it: articles written elsewhere break their lines anywhere.
    /// </summary>
    public static MarkdownPipeline ArticlePipeline { get; } = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().UseAutoLinks().UseTaskLists().Build();

    public static ChatStyle Heading(int level) => level switch { 1 => ChatStyle.Heading1, 2 => ChatStyle.Heading2, 3 => ChatStyle.Heading3, 4 => ChatStyle.Heading4, _ => ChatStyle.None };

    /// <summary>Which heading a style is of, 1 to 4, or none.</summary>
    public static int Level(ChatStyle style) => (style & ChatStyle.Headings) switch
    {
        ChatStyle.None     => 0,
        ChatStyle.Heading1 => 1,
        ChatStyle.Heading2 => 2,
        ChatStyle.Heading3 => 3,
        _                  => 4,
    };

    /// <summary>What a sign of emphasis stands for.</summary>
    public static ChatStyle StyleOf(EmphasisInline emphasis) => (emphasis.DelimiterChar, emphasis.DelimiterCount) switch
    {
        ('~', >= 2) => ChatStyle.Strike,
        ('~', _)    => ChatStyle.Lowered,
        ('^', _)    => ChatStyle.Raised,
        ('+', _)    => ChatStyle.Underline,
        ('=', _)    => ChatStyle.Highlight,
        (_, >= 2)   => ChatStyle.Bold,
        _           => ChatStyle.Italic,
    };

    /// <summary>
    /// Whether an article is still the same after being shown here and written again. ⚠️ Asked before one is, as
    /// somebody's picture or a list inside a table would otherwise be gone the moment they change a word.
    /// </summary>
    public static bool Keeps(string article)
    {
        try { return Shape(article) == Shape(FromMarkdown(article, article: true).ToMarkdown(article: true)); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    /// <summary>Whether two texts are the same to whoever reads them.</summary>
    internal static bool SaysTheSame(string one, string other, bool article) => Shape(one, article) == Shape(other, article);

    /// <summary>What is in a cell of a table.</summary>
    internal static ChatRich OfCell(Markdig.Extensions.Tables.TableCell cell, string markdown, bool article) => new Reader(markdown, article).Read(cell);

    /// <summary>One line of words, as a cell of a table has them.</summary>
    internal string ToCell(bool article)
    {
        var begin = Text.Length - Text.TrimStart().Length;
        return Words(new Line(Text.Replace('\n', ' '), [.. Marks.Select(m => m with { Style = m.Style & ~(ChatStyle.Whole | ChatStyle.Headings) })], ChatStyle.None, article, InCell: true).From(begin));
    }

    /// <summary>What a reader gets of an article, but for differences nobody sees.</summary>
    private static string Shape(string text, bool article = true)
    {
        var html = Markdown.ToHtml(text, article ? ArticlePipeline : Pipeline).Replace(Joint.ToString(), "", StringComparison.Ordinal);
        html = Blank().Replace(html, " ");
        html = Loose().Replace(html, "$1$2");
        return Deep().Replace(html, "${1}4>");
    }

    [GeneratedRegex(@"[\s\u00A0]+")]
    private static partial Regex Blank();

    [GeneratedRegex(@"(<li[^>]*>) ?<p>|</p> ?(</li>|<ul|<ol)")]
    private static partial Regex Loose();

    [GeneratedRegex("(</?h)[56]>")]
    private static partial Regex Deep();

    // ── The lines of it ───────────────────────────────────────────────────────

    /// <summary>A line that is an item of a list: how far in, its bullet, box or number, and what it says.</summary>
    [GeneratedRegex(@"^( *)([•☐☑]|\d{1,9}\.) ")]
    internal static partial Regex ItemStart();

    [GeneratedRegex(@"(?:https?://|www\.)[^\s<]+", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    /// <summary>What an address cannot have in it and still be read as one.</summary>
    [GeneratedRegex(@"[\[\]\\`*>\u00A0]|~~|\+\+|&\w+;")]
    private static partial Regex Unreadable();

    [GeneratedRegex(@"^(?:[-+*]|\d{1,9}[.)])(?= |$)|^[>=]|^-(?=-)")]
    private static partial Regex LineSign();

    private readonly record struct Line(string Text, ChatMark[] Marks, ChatStyle Whole, bool IsArticle, bool InCell = false)
    {
        public bool IsBlock => Whole.HasFlag(ChatStyle.Block);
        public bool IsRaw   => Whole.HasFlag(ChatStyle.Raw);
        public bool IsBlank => Whole == ChatStyle.None && string.IsNullOrWhiteSpace(Text);
        public bool IsQuote => !IsRaw && (Text.StartsWith(Quote, StringComparison.Ordinal) || Text == Quote.TrimEnd());
        public bool IsRule  => Whole == ChatStyle.None && Text == Rule;
        public Match Item   => Whole == ChatStyle.None && Heading == 0 ? ItemStart().Match(Text) : Match.Empty;
        public int Heading  => Whole == ChatStyle.None && Marks.Length > 0 ? Level(Marks[0].Style) : 0;

        /// <summary>Whether it is words only, and so can be one paragraph with those before it.</summary>
        public bool IsWords => !IsBlank && Whole == ChatStyle.None && !IsQuote && !IsRule && Heading == 0;

        public Line From(int at)
        {
            at = Math.Min(at, Text.Length);
            return this with { Text = Text[at..], Marks = Marks[at..] };
        }
    }

    private List<Line> Lines(bool article)
    {
        var lines = new List<Line>();
        for (var at = 0; at <= Text.Length;)
        {
            var end = Text.IndexOf('\n', at);
            if (end < 0) end = Text.Length;
            var marks = new ChatMark[end - at];
            var whole = end < Text.Length ? Marks[end].Style & ChatStyle.Whole : ChatStyle.None;
            for (var i = at; i < end; i++) { marks[i - at] = Marks[i]; whole |= Marks[i].Style & ChatStyle.Whole; }
            lines.Add(new Line(Text[at..end], marks, whole, article));
            at = end + 1;
        }
        return lines;
    }

    // ── To Markdown ───────────────────────────────────────────────────────────

    private enum Part { None, Words, List, Quote, Block, Raw, Rule, Heading }

    /// <summary>The message as it is sent: what was typed as itself is escaped, so nothing turns into formatting nobody chose.</summary>
    public string ToMarkdown(bool article = false) => string.Join('\n', Write(Lines(article))).Trim('\n', ' ');

    /// <summary>Whether an item with this sign can follow words at once. ⚠️ A list that begins at any other number is just how that line begins.</summary>
    private static bool Interrupts(string sign) => sign is "•" or "☐" or "☑" or "1.";

    private static List<string> Write(List<Line> lines)
    {
        var (written, before, blanks) = (new List<string>(), Part.None, 0);

        void Begin(Part part)
        {
            // ⚠️ After a list or a quote one more: without it, a line that follows would be read as more of the same.
            // So too before and after a table, which would be read as more of the words before it, or take what follows for a row.
            var gap = blanks + (before is Part.List or Part.Quote || (part == Part.Raw) != (before == Part.Raw) ? 1 : 0);
            if (before != Part.None) for (var i = 0; i < gap; i++) written.Add("");
            (before, blanks) = (part, 0);
        }

        for (var at = 0; at < lines.Count;)
        {
            var line = lines[at];
            if (line.IsBlank) { blanks++; at++; continue; }

            if (line.IsRaw)
            {
                Begin(Part.Raw);
                for (; at < lines.Count && lines[at].IsRaw; at++) written.Add(lines[at].Text);
                continue;
            }

            if (line.IsQuote)
            {
                Begin(Part.Quote);
                var inside = new List<Line>();
                for (; at < lines.Count && lines[at].IsQuote; at++)
                {
                    var rest = lines[at].From(Quote.Length);
                    inside.Add(rest with { Whole = rest.Marks.Any(m => m.Has(ChatStyle.Block)) ? ChatStyle.Block : ChatStyle.None });
                }
                written.AddRange(Write(inside).Select(l => l.Length == 0 ? ">" : "> " + l));
                continue;
            }

            if (line.IsBlock)
            {
                Begin(Part.Block);
                var code = new List<string>();
                for (; at < lines.Count && lines[at].IsBlock && !lines[at].IsQuote; at++) code.Add(lines[at].Text);
                var fence = new string('`', Math.Max(3, code.Max(MostTicks) + 1));
                written.Add(fence);
                written.AddRange(code);
                written.Add(fence);
                continue;
            }

            if (line.IsRule)
            {
                var sign = before == Part.Words && blanks == 0 ? "***" : "---";   // ⚠️ Dashes right under words make a heading of them.
                Begin(Part.Rule);
                written.Add(sign);
                at++;
                continue;
            }

            if (line.Heading is > 0 and var level)
            {
                Begin(Part.Heading);
                written.Add(new string('#', level) + " " + Words(line with { Marks = [.. line.Marks.Select(m => m with { Style = m.Style & ~ChatStyle.Headings })] }));
                at++;
                continue;
            }

            if (line.Item is { Success: true } first && !(before == Part.Words && blanks == 0 && !Interrupts(first.Groups[2].Value)))
            {
                Begin(Part.List);
                at = WriteList(lines, at, written);
                continue;
            }

            Begin(Part.Words);
            for (var goesOn = false; at < lines.Count && lines[at] is { IsWords: true } words; at++, goesOn = true)
            {
                if (words.Item is { Success: true } next && Interrupts(next.Groups[2].Value)) break;
                if (goesOn && words.IsArticle) written[^1] += "\\";
                written.Add(Words(words));
            }
        }
        return written;
    }

    private static int WriteList(List<Line> lines, int at, List<string> written)
    {
        // How far in the words of an item at each depth begin, as what is under it has to begin there too.
        var (within, kind, blanks, says) = (new List<int>(), !lines[at].Item.Groups[2].Value.EndsWith('.'), 0, false);
        var end = at;
        for (; at < lines.Count; at++)
        {
            var line = lines[at];
            if (line.IsBlank) { blanks++; continue; }
            if (!line.IsWords) break;

            if (line.Item is { Success: true } item)
            {
                var depth  = Math.Min(item.Groups[1].Length / 2, within.Count);
                var bullet = !item.Groups[2].Value.EndsWith('.');
                if (depth == 0 && within.Count > 0 && bullet != kind) break;
                within.RemoveRange(depth, within.Count - depth);
                var indent = depth == 0 ? 0 : within[depth - 1];
                var sign   = bullet ? "- " : item.Groups[2].Value + " ";
                for (; blanks > 0; blanks--) written.Add("");
                within.Add(indent + sign.Length);
                var words = Words(line.From(item.Length));
                says = words.Length > 0;
                if (item.Groups[2].Value is "☐" or "☑") sign += (item.Groups[2].Value == "☐" ? "[ ] " : "[x] ") + (says ? "" : Joint);
                written.Add((new string(' ', indent) + sign + words).TrimEnd());
            }
            else
            {
                var lead = line.Text.Length - line.Text.TrimStart(' ').Length;
                if (lead < 2 || blanks > 0) break;
                if (line.IsArticle && says) written[^1] += "\\";
                says = true;
                written.Add(new string(' ', within[^1]) + Words(line.From(Math.Min(lead, within.Count * 2))));
            }
            end = at + 1;
        }
        return end;
    }

    private static int MostTicks(string text)
    {
        var (most, now) = (0, 0);
        foreach (var c in text) { now = c == '`' ? now + 1 : 0; most = Math.Max(most, now); }
        return most;
    }

    /// <summary>One line's words, with their styles and links.</summary>
    private static string Words(Line line)
    {
        line = line.From(0);
        var length = line.Text.TrimEnd().Length;
        if (length < line.Text.Length) line = line with { Text = line.Text[..length], Marks = line.Marks[..length] };

        // ⚠️ A sign beside a letter or another mark is not always read as one, so what is written is read back. Where it
        // does not say the same, every sign is set apart with something that does not show.
        var plain = Words(line, apart: false);
        return Says(plain, line) ? plain : Words(line, apart: true);
    }

    private static bool Says(string markdown, Line line)
    {
        var read = FromMarkdown(markdown, line.IsArticle);
        return read.Text == line.Text && Enumerable.Range(0, line.Text.Length).All(i => char.IsWhiteSpace(line.Text[i])
            || (read.Marks[i].Style == line.Marks[i].Style && read.Marks[i].Url is null == line.Marks[i].Url is null));
    }

    private static string Words(Line line, bool apart)
    {
        var md = new StringBuilder();
        var at = 0;
        for (; at < line.Text.Length && line.Text[at] == ' '; at++) md.Append(at == 0 ? $"{Joint}{HardSpace}" : HardSpace.ToString());   // Neither trimmed.
        if (LineSign().Match(line.Text) is { Success: true } sign && line.Marks[..sign.Length].All(m => m == default))
        {
            // Its last character: "1." is no list with the dot escaped, and digits cannot be.
            md.Append(line.Text, 0, sign.Length - 1).Append('\\').Append(line.Text[sign.Length - 1]);
            at = sign.Length;
        }
        Emit(md, line, at, line.Text.Length, apart);
        return md.ToString();
    }

    private static void Emit(StringBuilder md, Line line, int from, int to, bool apart)
    {
        for (var at = from; at < to;)
        {
            var url  = line.Marks[at].Url;
            var end  = at;
            while (end < to && line.Marks[end].Url == url) end++;
            if (url is null) Styled(md, line, at, end, inLink: false, apart);
            else if (line.Text[at..end] == url) md.Append(url);
            else
            {
                md.Append('[');
                Styled(md, line, at, end, inLink: true, apart);
                md.Append("](").Append(Target(url)).Append(')');
            }
            at = end;
        }
    }

    private static string Target(string url) => url.Replace(" ", "%20", StringComparison.Ordinal).Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal)
        .Replace("<", "%3C", StringComparison.Ordinal).Replace(">", "%3E", StringComparison.Ordinal).Replace("\\", "%5C", StringComparison.Ordinal);

    private static readonly ChatStyle[] Order = [ChatStyle.Bold, ChatStyle.Strike, ChatStyle.Underline, ChatStyle.Highlight, ChatStyle.Italic, ChatStyle.Raised, ChatStyle.Lowered];

    private static void Styled(StringBuilder md, Line line, int from, int to, bool inLink, bool apart)
    {
        var styles = new ChatStyle[to - from];
        for (var i = from; i < to; i++) styles[i - from] = line.Marks[i].Style;
        // A sign beside a space is only a sign, so no style begins or ends on one.
        foreach (var style in Order)
            for (var i = 0; i < styles.Length; i++)
            {
                if (!styles[i].HasFlag(style)) continue;
                var end = i;
                while (end < styles.Length && styles[end].HasFlag(style)) end++;
                for (var k = i; k < end && char.IsWhiteSpace(line.Text[from + k]) && !styles[k].HasFlag(ChatStyle.Code); k++) styles[k] &= ~style;
                for (var k = end - 1; k >= i && char.IsWhiteSpace(line.Text[from + k]) && !styles[k].HasFlag(ChatStyle.Code); k--) styles[k] &= ~style;
                i = end;
            }

        var open = new List<(ChatStyle Style, string Sign)>();
        for (var at = 0; at <= styles.Length;)
        {
            var now = at < styles.Length ? styles[at] : ChatStyle.None;
            // What ends here, and whatever was begun inside it, which goes on after.
            var keep = open.TakeWhile(o => now.HasFlag(o.Style)).Count();
            if (keep < open.Count)
            {
                for (var i = open.Count - 1; i >= keep; i--) Sign(open[i].Sign);
                open.RemoveRange(keep, open.Count - keep);
            }
            if (at == styles.Length) break;

            // The one that lasts longest is outside the others.
            foreach (var style in Order.Where(s => now.HasFlag(s) && open.All(o => o.Style != s)).OrderByDescending(s => Lasts(s, at)).ToList())
            {
                var sign = style switch
                {
                    ChatStyle.Bold      => "**",
                    ChatStyle.Strike    => "~~",
                    ChatStyle.Underline => "++",
                    ChatStyle.Highlight => "==",
                    ChatStyle.Raised    => "^",
                    ChatStyle.Lowered   => "~",
                    _                   => !apart && StandsAlone(at) ? "_" : "*",
                };
                Sign(sign);
                open.Add((style, sign));
            }

            var stop = at;
            while (stop < styles.Length && styles[stop] == now) stop++;
            var words = line.Text[(from + at)..(from + stop)];
            if (now.HasFlag(ChatStyle.Code)) Code(md, words);
            else Escaped(md, words, line, from + at, inLink, now != ChatStyle.None, apart);
            at = stop;
        }

        int Lasts(ChatStyle style, int at) { var end = at; while (end < styles.Length && styles[end].HasFlag(style)) end++; return end; }

        void Sign(string sign) => md.Append(apart ? $"{Joint}{sign}{Joint}" : sign);

        // An underscore is a sign only where a word begins and ends; it keeps italics apart from the stars of bold.
        bool StandsAlone(int at)
        {
            var end = from + Lasts(ChatStyle.Italic, at);
            return !(from + at > 0 && IsWordy(line.Text[from + at - 1])) && !(end < line.Text.Length && IsWordy(line.Text[end]));
        }
    }

    private static bool IsWordy(char c) => char.IsLetterOrDigit(c);

    private static void Code(StringBuilder md, string words)
    {
        var fence = new string('`', MostTicks(words) == 0 ? 1 : MostTicks(words) + 1);
        // ⚠️ Kept apart from a tick outside, and from its own when it begins or ends with one.
        if (md.Length > 0 && md[^1] == '`') md.Append(Joint);
        var pad = words[0] is '`' or ' ' || words[^1] is '`' or ' ';
        if (string.IsNullOrWhiteSpace(words)) pad = false;
        md.Append(fence);
        if (pad) md.Append(' ');
        md.Append(words);
        if (pad) md.Append(' ');
        md.Append(fence);
    }

    private static void Escaped(StringBuilder md, string words, Line of, int start, bool inLink, bool styled, bool apart)
    {
        var (line, article) = (of.Text, of.IsArticle);
        for (var i = 0; i < words.Length; i++)
        {
            var (c, at) = (words[i], start + i);
            char Before() => at > 0 ? line[at - 1] : ' ';
            char After()  => at + 1 < line.Length ? line[at + 1] : ' ';

            // An address is a link as it stands, where one can begin; what would be escaped in it is part of it.
            if (c is 'h' or 'H' or 'w' or 'W' && Address().Match(line, at) is { Success: true } found && found.Index == at)
            {
                var length = Math.Min(found.Length, words.Length - i);
                // ⚠️ Whatever comes right behind it without a space would be part of it, so what sets signs apart must not.
                var free = !apart || i + length < words.Length || (!styled && at + length == line.Length);
                if (free && !inLink && (at == 0 || char.IsWhiteSpace(Before()) || Before() == '(') && length == found.Length && !Unreadable().IsMatch(found.Value)
                    && !(article && found.Value.AsSpan().ContainsAny("|^=~")) && !(of.InCell && found.Value.Contains('|')))
                {
                    md.Append(found.Value);
                    i += length - 1;
                    if (i + 1 < words.Length && words[i + 1] == '<') { md.Append("&lt;"); i++; }   // A slash would be part of it.
                    continue;
                }
                // Anywhere else it is only words, as it is within a link that goes somewhere of its own.
                var sign = found.Value.IndexOfAny([':', '.']);
                if (sign < length) { md.Append(words, i, sign).Append('\\').Append(words[i + sign]); i += sign; continue; }
            }

            switch (c)
            {
                case '\\' or '`' or '*' or '[' or ']': md.Append('\\').Append(c); break;
                case '|':
                case '^' or '~' or '=' when article: md.Append('\\').Append(c); break;
                case '#' when Before() is ' ' or '#': md.Append("\\#"); break;   // One begins a heading, or ends it.
                case '_' when of.InCell || !(IsWordy(Before()) && IsWordy(After())):   // One in the next cell would do for its other half. md.Append("\\_"); break;
                case '~' or '+' when styled || Before() == c || After() == c || (md.Length > 0 && md[^1] == c): md.Append('\\').Append(c); break;
                // ⚠️ Not with a slash: how somebody named is kept would still be found in it.
                case '<': md.Append(After() is '@' or '!' ? "&lt;" : "\\<"); break;
                case '&' when After() == '#' || char.IsLetter(After()): md.Append("\\&"); break;
                case '\t': md.Append(' '); break;
                default: md.Append(c); break;
            }
        }
    }

    // ── From Markdown ─────────────────────────────────────────────────────────

    /// <summary>A message as it shows, whoever wrote it and with whatever.</summary>
    public static ChatRich FromMarkdown(string markdown, bool article = false)
    {
        try { return new Reader(markdown, article).Read(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return Plain(markdown); }   // Nested deeper than anybody means.
    }

    /// <summary>How many empty lines are between the parts of a message, which Markdown itself makes nothing of.</summary>
    public sealed class Gaps(string markdown)
    {
        private readonly List<int> _starts = [0, .. Enumerable.Range(0, markdown.Length).Where(i => markdown[i] == '\n').Select(i => i + 1)];

        private int LineAt(int position)
        {
            var found = _starts.BinarySearch(position);
            return found >= 0 ? found : ~found - 1;
        }

        // ⚠️ A list says it goes on over the empty lines behind it.
        private static int Last(Block block) =>
            block is ContainerBlock { Count: > 0 } container and not Table ? Last(container[^1]) : Math.Max(block.Span.Start, block.Span.End);

        public int Between(Block before, Block after)
        {
            var empty = Math.Max(0, LineAt(after.Span.Start) - LineAt(Last(before)) - 1);
            // ⚠️ One after a list or a quote only ends it, and a table always has one on either side.
            return before is ListBlock or QuoteBlock || (before is Table or HtmlBlock) != (after is Table or HtmlBlock) ? Math.Max(0, empty - 1) : empty;
        }
    }

    private sealed class Reader(string markdown, bool article)
    {
        private readonly StringBuilder _text = new();
        private readonly List<ChatMark> _marks = [];
        private readonly Gaps _gaps = new(markdown);

        public ChatRich Read()
        {
            Blocks(Markdown.Parse(markdown, article ? ArticlePipeline : Pipeline), "", "");
            if (_text.Length == 0 && markdown.Length > 0) return Plain(markdown);   // What it takes for a definition of a link, it shows nothing of.
            return new ChatRich(_text.ToString(), _marks);
        }

        public ChatRich Read(ContainerBlock cell)
        {
            foreach (var leaf in cell.OfType<LeafBlock>()) if (leaf.Inline is { } inline) Inlines(inline, default, "");
            return new ChatRich(_text.ToString(), _marks);
        }

        private void Add(string text, ChatMark mark = default)
        {
            foreach (var c in text.Replace(Joint.ToString(), "", StringComparison.Ordinal))
            {
                _text.Append(c == HardSpace ? ' ' : c);
                _marks.Add(mark);
            }
        }

        /// <param name="first">What the first line begins with.</param>
        /// <param name="rest">What every other does.</param>
        private void Blocks(ContainerBlock blocks, string first, string rest)
        {
            Block? before = null;
            foreach (var block in blocks)
            {
                if (block is LinkReferenceDefinitionGroup) continue;
                if (before is not null)
                {
                    var gaps = _gaps.Between(before, block);
                    for (var i = 0; i < gaps; i++) { Add("\n"); Add(rest.TrimEnd().Length > 0 ? rest : ""); }
                    Add("\n");
                }
                One(block, before is null ? first : rest, rest);
                before = block;
            }
            if (before is null) Add(first);
        }

        private void One(Block block, string first, string rest)
        {
            switch (block)
            {
                case ListBlock list:
                    var number = list.IsOrdered && int.TryParse(list.OrderedStart, NumberStyles.None, CultureInfo.InvariantCulture, out var start) ? start : 1;
                    Block? before = null;
                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        if (before is not null)
                        {
                            for (var i = _gaps.Between(before, item); i > 0; i--) { Add("\n"); Add(rest.TrimEnd().Length > 0 ? rest : ""); }
                            Add("\n");
                        }
                        var sign = list.IsOrdered ? $"{(number++).ToString(CultureInfo.InvariantCulture)}. " : TaskOf(item) is { } task ? task.Checked ? Done : Undone : Bullet;
                        Blocks(item, (before is null ? first : rest) + sign, rest + "  ");
                        before = item;
                    }
                    break;

                case QuoteBlock quote: Blocks(quote, first + Quote, rest + Quote); break;

                case CodeBlock code:
                    Add(first);
                    var lines = code.Lines.ToString().Split('\n');
                    for (var i = 0; i < lines.Length; i++)
                    {
                        if (i > 0) { Add("\n", new ChatMark(ChatStyle.Block)); Add(rest); }
                        Add(lines[i], new ChatMark(ChatStyle.Block));
                    }
                    break;

                case ThematicBreakBlock: Add(first); Add(Rule); break;

                // Only where nothing is before its lines, which would be in what is taken.
                case Table or HtmlBlock when rest.Length == 0 && first.Length == 0:
                    var source = markdown[block.Span.Start..Math.Min(block.Span.End + 1, markdown.Length)].TrimEnd('\n');
                    foreach (var c in source) { _text.Append(c); _marks.Add(new ChatMark(ChatStyle.Raw)); }
                    break;

                case LeafBlock leaf:
                    Add(first);
                    if (leaf.Inline is { } inline) Inlines(inline, new ChatMark(leaf is HeadingBlock heading ? Heading(Math.Clamp(heading.Level, 1, 4)) : ChatStyle.None), rest);
                    break;

                case ContainerBlock container: Blocks(container, first, rest); break;
            }
        }

        /// <summary>The box an item begins with, if it does.</summary>
        private static TaskList? TaskOf(ListItemBlock item) => item is [ParagraphBlock { Inline.FirstChild: TaskList task }, ..] ? task : null;

        private void Inlines(ContainerInline inlines, ChatMark mark, string rest)
        {
            foreach (var inline in inlines)
                switch (inline)
                {
                    case TaskList: break;   // In the sign of its item.
                    case LiteralInline { PreviousSibling: TaskList } said: Add(said.Content.ToString().TrimStart(' '), mark); break;
                    case LiteralInline literal: Add(literal.Content.ToString(), mark); break;
                    case HtmlEntityInline entity: Add(entity.Transcoded.ToString(), mark); break;
                    case CodeInline code: Add(code.Content, mark with { Style = mark.Style | ChatStyle.Code }); break;
                    case LineBreakInline { IsHard: false } when article: Add(" ", mark); break;
                    case LineBreakInline: Add("\n"); Add(rest); break;
                    case AutolinkInline auto: Add(auto.Url, mark); break;
                    case EmphasisInline emphasis:
                        Inlines(emphasis, mark with { Style = mark.Style | StyleOf(emphasis) }, rest);
                        break;
                    case LinkInline { IsAutoLink: true } link: Inlines(link, mark, rest); break;
                    case LinkInline link:
                        if (link.FirstChild is null) Add(link.Url ?? "", mark);
                        else Inlines(link, mark with { Url = link.Url }, rest);
                        break;
                    case ContainerInline container: Inlines(container, mark, rest); break;
                    default: Add(inline.ToString() ?? "", mark); break;
                }
        }
    }
}
