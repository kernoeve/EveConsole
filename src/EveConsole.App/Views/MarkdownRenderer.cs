using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using EveConsole.Services;
using EveConsole.Localization;
using EveConsole.Services.Online;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>
/// Renders Markdown into themed Avalonia controls.
///
/// <para>Markdig parses; the rendering is ours. A drop-in Markdown control brings its own
/// stylesheet, and a report that arrives with its own colours in an application built entirely on
/// palette tokens looks like something pasted in from elsewhere — which, in a dark theme, usually
/// means unreadable.</para>
///
/// <para>⚠️ Every control produced here is given a class and NO literal colours or sizes. The
/// appearance lives in MarkdownStyles.axaml as DynamicResource setters, so a report follows a
/// theme change like the rest of the application.</para>
///
/// <para>Deliberately a subset: headings, paragraphs, emphasis, code, lists, checklists, block quotes, rules
/// and pipe tables. That is what a report is made of. Anything unrecognised falls back to its own
/// plain text rather than vanishing — a document that renders imperfectly is still a document,
/// one that silently drops a section is a wrong answer.</para>
/// </summary>
public static class MarkdownRenderer
{
    public static Control Render(string markdown)
    {
        var panel = new StackPanel { Spacing = 0 };
        try
        {
            var document = Markdig.Markdown.Parse(markdown ?? "", ChatRich.ArticlePipeline);
            foreach (var block in document)
                AddBlock(panel, block);
            foreach (var text in panel.GetSelfAndLogicalDescendants().OfType<SelectableTextBlock>())
                if (text.Inlines is { } inlines) ColorEmojis(inlines);
        }
        catch (Exception ex)
        {
            // ⚠️ Shown, not swallowed. The alternative is a blank tab, which reads as "the agent
            // produced nothing" rather than "this failed to render".
            panel.Children.Add(Text(string.Format(AgentText.ErrDocumentRender, ex.Message), "md-error"));
            panel.Children.Add(Text(markdown ?? "", "md-codetext"));
        }
        return panel;
    }

    // Somebody named in a message, while Markdown is read: signs nobody types, which mean nothing to it.
    private const char NameStart = '\uE000', NameEnd = '\uE001';

    /// <summary>A chat message, with who it names shown by name.</summary>
    /// <param name="me">The reader, whose own name stands out more.</param>
    public static Control RenderChat(ChatMessage message, long me)
    {
        var panel = new StackPanel();
        panel.Classes.Add("md-chat");
        var body = message.Body.Replace(NameStart.ToString(), "", StringComparison.Ordinal).Replace(NameEnd.ToString(), "", StringComparison.Ordinal);
        body = ChatWords.Marked(body, NameStart, NameEnd);
        try
        {
            AddBlocks(panel, Markdig.Markdown.Parse(body, ChatRich.Pipeline), new ChatRich.Gaps(body));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)   // Nested deeper than anybody means.
        {
            panel.Children.Clear();
        }
        // ⚠️ Never nothing: what Markdown takes for a definition of a link, it shows nothing of.
        if (panel.Children.Count == 0 && body.Length > 0) panel.Children.Add(Text(body, "md-p"));
        foreach (var text in panel.GetSelfAndLogicalDescendants().OfType<SelectableTextBlock>())
        {
            NamePeople(text, message, me);
            if (text.Inlines is { } inlines) ColorEmojis(inlines);
        }
        return panel;
    }

    private static readonly Avalonia.Media.FontFamily InColor = new("Segoe UI Emoji, Apple Color Emoji, Noto Color Emoji");

    /// <summary>Emojis in the font that has them in color. ⚠️ Left to the font search, Windows finds an outline of most first.</summary>
    private static void ColorEmojis(InlineCollection inlines)
    {
        for (var i = 0; i < inlines.Count; i++)
        {
            if (inlines[i] is Span span) { ColorEmojis(span.Inlines); continue; }
            if (inlines[i] is not Run { Text: { } text } run || run.Classes.Contains("md-codespan") || EmojiCodes.In(text) is not { Count: > 0 } found) continue;

            inlines.RemoveAt(i);
            var at = 0;
            foreach (var (start, length) in found)
            {
                if (start > at) inlines.Insert(i++, Like(run, text[at..start]));
                var emoji = Like(run, text.Substring(start, length));
                emoji.FontFamily = InColor;
                inlines.Insert(i++, emoji);
                at = start + length;
            }
            if (at < text.Length) inlines.Insert(i++, Like(run, text[at..]));
            i--;
        }
    }

    private static Run Like(Run run, string text)
    {
        var made = new Run(text);
        made.Classes.AddRange(run.Classes.Where(c => !c.StartsWith(':')));
        return made;
    }

    private static void NamePeople(SelectableTextBlock block, ChatMessage message, long me)
    {
        if (block.Text is { } plain && plain.Contains(NameStart)) block.Text = ChatWords.Unmarked(plain, NameStart, NameEnd, message.Mentions);
        if (block.Inlines is { } inlines) NamePeople(inlines, message, me);
    }

    private static void NamePeople(InlineCollection inlines, ChatMessage message, long me)
    {
        for (var i = 0; i < inlines.Count; i++)
        {
            if (inlines[i] is Span span) { NamePeople(span.Inlines, message, me); continue; }
            if (inlines[i] is not Run { Text: { } text } run || !text.Contains(NameStart)) continue;
            if (run.Classes.Contains("md-codespan")) { run.Text = ChatWords.Unmarked(text, NameStart, NameEnd, message.Mentions); continue; }

            inlines.RemoveAt(i);
            while (text.IndexOf(NameStart) is >= 0 and var from && text.IndexOf(NameEnd, from) is > 0 and var to)
            {
                if (from > 0) inlines.Insert(i++, new Run(text[..from]));
                var id   = text[(from + 1)..to];
                var name = new Run(ChatWords.Unmarked(text[from..(to + 1)], NameStart, NameEnd, message.Mentions));
                name.Classes.Add("md-mention");
                if (id.Length == 0 || id == me.ToString(System.Globalization.CultureInfo.InvariantCulture)) name.Classes.Add("me");
                inlines.Insert(i++, name);
                text = text[(to + 1)..];
            }
            if (text.Length > 0) inlines.Insert(i++, new Run(text));
            i--;
        }
    }

    /// <summary>The blocks of a chat message, with the empty lines somebody left between them, which Markdown makes nothing of.</summary>
    private static void AddBlocks(Panel host, ContainerBlock blocks, ChatRich.Gaps? gaps)
    {
        Block? before = null;
        foreach (var block in blocks)
        {
            AddGap(host, before, block, gaps);
            AddBlock(host, block, gaps);
            before = block;
        }
    }

    private static void AddGap(Panel host, Block? before, Block block, ChatRich.Gaps? gaps)
    {
        if (before is null || gaps?.Between(before, block) is not (> 0 and var empty)) return;
        for (var i = 0; i < Math.Min(empty, 5); i++)
        {
            var gap = new Border();
            gap.Classes.Add("md-gap");
            host.Children.Add(gap);
        }
    }

    private static void AddBlock(Panel host, Block block, ChatRich.Gaps? gaps = null)
    {
        switch (block)
        {
            case HeadingBlock h:
                host.Children.Add(Inlined(h.Inline, $"md-h{Math.Clamp(h.Level, 1, 4)}"));
                break;

            case ParagraphBlock p:
                host.Children.Add(Inlined(p.Inline, "md-p"));
                break;

            case ListBlock list:
                AddList(host, list, gaps);
                break;

            case QuoteBlock quote:
            {
                var inner = new StackPanel { Spacing = 0 };
                AddBlocks(inner, quote, gaps);
                var border = new Border { Child = inner };
                border.Classes.Add("md-quote");
                host.Children.Add(border);
                break;
            }

            case Table table:
                host.Children.Add(BuildTable(table));
                break;

            case ThematicBreakBlock:
            {
                var rule = new Border();
                rule.Classes.Add("md-hr");
                host.Children.Add(rule);
                break;
            }

            case CodeBlock code:
            {
                var body = new Border { Child = Text(code.Lines.ToString(), "md-codetext") };
                body.Classes.Add("md-code");
                host.Children.Add(body);
                break;
            }

            // As the text it is: nothing here acts on HTML.
            case HtmlBlock html:
                host.Children.Add(Text(html.Lines.ToString(), "md-p"));
                break;

            case ContainerBlock container:
                AddBlocks(host, container, gaps);
                break;

            case LeafBlock leaf when leaf.Inline is not null:
                host.Children.Add(Inlined(leaf.Inline, "md-p"));
                break;
        }
    }

    /// <summary>
    /// A list, one row per item, marker in its own column so wrapped text lines up under itself
    /// rather than under the bullet.
    /// </summary>
    private static void AddList(Panel host, ListBlock list, ChatRich.Gaps? gaps)
    {
        var stack = new StackPanel { Spacing = 0 };
        stack.Classes.Add("md-list");

        var number = list.IsOrdered && int.TryParse(list.OrderedStart, out var start) ? start : 1;

        Block? before = null;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            AddGap(stack, before, item, gaps);
            before = item;
            var task   = item is [ParagraphBlock { Inline.FirstChild: TaskList box }, ..] ? box : null;
            var marker = Text(task is not null ? task.Checked ? "☑" : "☐" : list.IsOrdered ? $"{number++}." : "•", "md-marker");

            var content = new StackPanel { Spacing = 0 };
            AddBlocks(content, item, gaps);

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(marker, 0);
            Grid.SetColumn(content, 1);
            row.Children.Add(marker);
            row.Children.Add(content);
            stack.Children.Add(row);
        }

        host.Children.Add(stack);
    }

    /// <summary>
    /// A pipe table as a Grid of bordered cells.
    ///
    /// <para>A Grid rather than a DataGrid: this is a fixed piece of a document, not something to
    /// sort or select. The agent's <c>show_table</c> tool is the place for data meant to be worked
    /// with, and it opens a real grid with copy and CSV export.</para>
    /// </summary>
    private static Control BuildTable(Table table)
    {
        // Headings nobody wrote are not shown: Markdown has no table without them.
        var rows = table.OfType<TableRow>().Where(r => !r.IsHeader || r.OfType<TableCell>().Any(c => c.Count > 0)).ToList();
        var columnCount = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        if (columnCount == 0) return new StackPanel();

        var grid = new Grid();
        grid.Classes.Add("md-table");
        for (int c = 0; c < columnCount; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (int r = 0; r < rows.Count; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (int c = 0; c < row.Count; c++)
            {
                var content = new StackPanel { Spacing = 0 };
                if (row[c] is TableCell cell)
                    foreach (var child in cell) AddBlock(content, child);

                content.HorizontalAlignment = c < table.ColumnDefinitions.Count ? table.ColumnDefinitions[c].Alignment switch
                {
                    TableColumnAlign.Center => HorizontalAlignment.Center,
                    TableColumnAlign.Right  => HorizontalAlignment.Right,
                    _                       => HorizontalAlignment.Stretch,
                } : HorizontalAlignment.Stretch;
                var box = new Border { Child = content };
                box.Classes.Add(row.IsHeader ? "md-th" : "md-td");
                Grid.SetRow(box, r);
                Grid.SetColumn(box, c);
                grid.Children.Add(box);
            }
        }

        // Scrolls on its own so a wide table never widens the document.
        return new ScrollViewer
        {
            Content                        = grid,
            HorizontalScrollBarVisibility  = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility    = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
    }

    private static SelectableTextBlock Inlined(ContainerInline? inline, string cls)
    {
        var block = new SelectableTextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        block.Classes.Add(cls);
        if (inline is not null)
            foreach (var child in inline)
                AddInline(block.Inlines!, child);

        // Its links, where they landed in the text. Clicked, one asks before it opens, and shows
        // the address: what a link says is not always where it goes.
        var links = new List<(int, int, string)>();
        FindLinks(block.Inlines!, 0, links);
        if (links.Count > 0) LinkText.Attach(block, links);
        return block;
    }

    /// <summary>Where a link goes, on the span that shows it.</summary>
    private static readonly AttachedProperty<string?> TargetProperty =
        AvaloniaProperty.RegisterAttached<Span, string?>("Target", typeof(MarkdownRenderer));

    private static int FindLinks(InlineCollection inlines, int at, List<(int, int, string)> links)
    {
        foreach (var inline in inlines)
        {
            var start = at;
            at = inline switch
            {
                Run run     => at + (run.Text?.Length ?? 0),
                LineBreak   => at + Environment.NewLine.Length,
                Span span   => FindLinks(span.Inlines, at, links),
                _           => at,
            };
            if (inline is Span link && link.GetValue(TargetProperty) is { } url) links.Add((start, at, url));
        }
        return at;
    }

    /// <param name="lines">What is drawn on the words around it already. ⚠️ A span's own lines take the place of those, so both have to be asked for.</param>
    private static void AddInline(InlineCollection host, Markdig.Syntax.Inlines.Inline inline, string lines = "")
    {
        switch (inline)
        {
            case TaskList:
                break;   // In the marker of its item.

            case LiteralInline { PreviousSibling: TaskList } said:
                host.Add(new Run(said.Content.ToString().TrimStart()));
                break;

            case HtmlInline { Tag: var tag }:
                if (tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase)) host.Add(new LineBreak()); else host.Add(new Run(tag));
                break;

            case LiteralInline literal:
                host.Add(new Run(literal.Content.ToString()));
                break;

            case EmphasisInline emphasis:
            {
                var style = ChatRich.StyleOf(emphasis);
                var line  = style switch { ChatStyle.Strike => "md-strike", ChatStyle.Underline => "md-underline", _ => "" };
                Span span = style switch { ChatStyle.Bold => new Bold(), ChatStyle.Italic => new Italic(), _ => new Span() };
                if (line.Length > 0) lines = Line(span, line, lines);
                if (style == ChatStyle.Highlight) span.Classes.Add("md-mark");
                foreach (var child in emphasis) AddInline(span.Inlines, child, lines);
                if (style is ChatStyle.Raised or ChatStyle.Lowered) Shift(span.Inlines, style == ChatStyle.Raised ? "md-raised" : "md-lowered");
                host.Add(span);
                break;
            }

            case CodeInline code:
            {
                var run = new Run(code.Content);
                run.Classes.Add("md-codespan");
                host.Add(run);
                break;
            }

            case LinkInline link:
            {
                var span = new Span();
                span.Classes.Add("md-link");
                lines = Line(span, "md-underline", lines);
                foreach (var child in link) AddInline(span.Inlines, child, lines);
                // Nothing inside it produced text, so show the target — a link that renders as
                // nothing at all is worse than one that renders as its URL.
                if (span.Inlines.Count == 0) span.Inlines.Add(new Run(link.Url ?? ""));
                // ⚠️ The web only. A file: or a program's own address, in text somebody else wrote,
                // is not for opening.
                if (Uri.TryCreate(link.Url, UriKind.Absolute, out var to) && (to.Scheme == Uri.UriSchemeHttp || to.Scheme == Uri.UriSchemeHttps))
                    span.SetValue(TargetProperty, to.AbsoluteUri);
                host.Add(span);
                break;
            }

            case HtmlEntityInline entity:
                host.Add(new Run(entity.Transcoded.ToString()));
                break;

            case LineBreakInline lineBreak:
                host.Add(lineBreak.IsHard ? new LineBreak() : new Run(" "));
                break;

            case ContainerInline container:
                foreach (var child in container) AddInline(host, child, lines);
                break;

            default:
                if (inline.ToString() is { Length: > 0 } text) host.Add(new Run(text));
                break;
        }
    }

    // ⚠️ On the words themselves: a span does not hand on where they stand.
    private static void Shift(InlineCollection inlines, string cls)
    {
        foreach (var inline in inlines)
            if (inline is Span span) Shift(span.Inlines, cls);
            else inline.Classes.Add(cls);
    }

    private static string Line(Span span, string line, string around)
    {
        span.Classes.Add(line);
        if (around.Length == 0 || around == line) return line;
        span.Classes.Add("md-both");
        return "md-both";
    }

    private static SelectableTextBlock Text(string text, string cls)
    {
        var block = new SelectableTextBlock
        {
            Text         = text,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        block.Classes.Add(cls);
        return block;
    }
}
