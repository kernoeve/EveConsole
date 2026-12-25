using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>Numbers as a posting shows them.</summary>
internal static class SalePostFmt
{
    public static string Isk(double? v)
    {
        if (v is not double d) return "—";
        // ⚠️ The tiers MarketFmt.RoundToDisplay stores prices at, so a price list shows exactly
        // the number an order is booked at: under 10,000 the ISK to the cent, then two places.
        double a = Math.Abs(d);
        return a >= 1_000_000_000_000 ? (d / 1_000_000_000_000).ToString("0.00", CultureInfo.InvariantCulture) + "T"
             : a >= 1_000_000_000     ? (d / 1_000_000_000).ToString("0.00", CultureInfo.InvariantCulture) + "B"
             : a >= 1_000_000         ? (d / 1_000_000).ToString("0.00", CultureInfo.InvariantCulture) + "M"
             : a >= 10_000            ? (d / 1_000).ToString("0.00", CultureInfo.InvariantCulture) + "K"
             :                          d.ToString("#,##0.##", CultureInfo.InvariantCulture);
    }

    public static string Qty(long v) => v.ToString("N0", CultureInfo.InvariantCulture);

    public static string Pct(double? v) =>
        v is double d ? d.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "%" : "—";
}

// Output format for the rendered posting text. Bold() wraps a section line in the format's
// bold syntax; Post() runs whole-text substitutions (emoji placeholders, HTML line breaks,
// plain-text markup stripping) over the finished block.
internal sealed partial class OutputFormat
{
    // Slack/Discord shortcode: colon-wrapped token, no spaces — matches only genuine :emoji:
    // macros (times like 14:30, http://, spaced ratios never match), so no escaping is needed.
    [GeneratedRegex(@":([a-z0-9_+\-]+):", RegexOptions.IgnoreCase)]
    private static partial Regex Emoji { get; }
    private const string Placeholder = "🔳";   // stand-in for a Slack/Discord icon in the preview

    public string Name { get; }
    private readonly Func<string, string> _bold;                 // wrap a section line in markup
    private readonly Func<string, string> _underline;            // wrap in underline (identity where unsupported)
    private readonly Func<string, string> _finalize;             // whole block -> clipboard text
    private readonly Func<string, List<DisplaySeg>> _toDisplay;  // clipboard text -> preview segments

    /// <summary>
    /// Turn an item name into a link to that type, where the target has such a thing.
    ///
    /// <para>Defaults to plain text, and that is the right default for nearly everywhere: Slack
    /// and Discord have no way to open an EVE type, and emitting an anchor into them would print
    /// raw markup at the reader. EVE mail is the exception — the client resolves
    /// <c>showinfo:</c> links, so a hull name becomes something the buyer can click to open the
    /// item, which is most of the value of answering in-game rather than in chat.</para>
    /// </summary>
    private readonly Func<int, string, string> _link;

    /// <summary>Wraps text in a colour, given an eight-digit ARGB hex. Null where the format has
    /// no colours, which is every format except EVE mail.</summary>
    private readonly Func<string, string, string>? _color;

    /// <summary>Wraps text at a point size. Null everywhere except EVE mail, for the same reason
    /// as colour — Slack and Discord have no notion of it in a message.</summary>
    private readonly Func<int, string, string>? _size;

    private OutputFormat(string name, Func<string, string> bold, Func<string, string> underline,
        Func<string, string> finalize, Func<string, List<DisplaySeg>> toDisplay,
        Func<int, string, string>? link = null,
        Func<string, string, string>? color = null,
        Func<int, string, string>? size = null)
    {
        Name = name; _bold = bold; _underline = underline;
        _finalize = finalize; _toDisplay = toDisplay;
        _link = link ?? ((_, text) => text);
        _color = color;
        _size  = size;
    }

    public string Bold(string s) => _bold(s);
    public string Underline(string s) => _underline(s);
    /// <summary>
    /// ⚠️ Colour markup is resolved here, for every format, before its own finalizer runs.
    ///
    /// <para>Header, footer and Static blocks are free text the user writes, so colour in them
    /// cannot be a render-time capability the way a section's or an item's is — there is nothing
    /// to call it on. It has to be a marker in the text: <c>[color=#ff9900]…[/color]</c>.</para>
    ///
    /// <para>Doing it in Finalize rather than at the call sites is what makes it safe. The
    /// &lt;u&gt; marker took the other route and has to be stripped explicitly where Slack is
    /// copied; anything that forgets prints raw tags at the reader. Here a format without colour
    /// returns the inner text, so the markup disappears whether anyone remembered it or not.</para>
    /// </summary>
    [GeneratedRegex(
        @"\[color=(#?[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?)\](.*?)\[/color\]",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ColorTag { get; }

    public string Finalize(string s) => _finalize(ColorTag.Replace(s, m => Color(m.Groups[1].Value, m.Groups[2].Value)));
    public List<DisplaySeg> ToDisplay(string s) => _toDisplay(s);

    /// <summary>The name, linked to its type where the format supports it.</summary>
    public string ItemLink(int typeId, string text) => typeId > 0 ? _link(typeId, text) : text;

    /// <summary>
    /// Text in a colour, where the target has colours.
    ///
    /// <para><b>⚠️ Applied at render time, not carried as markup.</b> Colour could have been a
    /// tag in the text that each format strips on the way out, the way <c>&lt;u&gt;</c> is — and
    /// that is exactly why it is not. That marker has to be stripped explicitly at the Slack copy
    /// site, and anything that forgets prints raw tags at the reader. A capability cannot be
    /// forgotten: every format that has no colours returns the text untouched, so there is
    /// nothing to strip anywhere.</para>
    ///
    /// <para>EVE's colours are ARGB and the alpha is not optional — <c>#ffRRGGBB</c>. A
    /// six-digit value is read as ARGB with a zero alpha, which is invisible text.</para>
    /// </summary>
    /// <summary>
    /// Text at a point size, where the format has sizes.
    ///
    /// <para>⚠️ A relative step, not an absolute design. EVE's default mail size follows the
    /// reader's own client setting, so this only ever nudges one step up from whatever that is —
    /// pinning body text to a size would override a choice that is theirs to make.</para>
    /// </summary>
    public string Size(int points, string text) =>
        _size is null || points <= 0 ? text : _size(points, text);

    public string Color(string? hex, string text)
    {
        if (_color is null || string.IsNullOrWhiteSpace(hex)) return text;
        var rgb = hex.TrimStart('#');
        return rgb.Length is 6 or 8 ? _color(rgb.Length == 6 ? "ff" + rgb : rgb, text) : text;
    }

    // ── clipboard-side transforms ──
    private static string Identity(string s) => s;
    private static string HtmlBreaks(string s) => s.Replace("\n", "<br>\n");

    /// <summary>
    /// Line breaks for EVE mail, and nothing else on the line.
    ///
    /// <para>⚠️ No literal newline after the tag, unlike <see cref="HtmlBreaks"/>. A browser
    /// ignores whitespace in the source, so keeping the newline there makes the HTML readable at
    /// no cost — but EVE's mail renderer draws it, and every line in the first price list sent
    /// ended in a stray box glyph.</para>
    /// </summary>
    private static string EveBreaks(string s) =>
        s.Replace("\r\n", "\n").Replace("\n", "<br>");
    private static string StripMarkup(string s)   // best-effort for Plain (unknown source format)
    {
        s = PlainAnchor.Replace(s, "$1");
        s = HtmlTag.Replace(s, "");
        s = PlainUrlTag.Replace(s, "$1");
        s = PlainBbTag.Replace(s, "");
        s = PlainMdLink.Replace(s, "$1");      // [text](url) -> text
        s = PlainSlackLink.Replace(s, "$1");   // <url|text>  -> text
        s = Emoji.Replace(s, "");
        s = s.Replace("**", "").Replace("__", "").Replace("~~", "")
             .Replace("*", "").Replace("_", "").Replace("~", "").Replace("`", "");
        return PlainBlanks.Replace(s, " ");
    }

    [GeneratedRegex(@"<a\b[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PlainAnchor { get; }
    [GeneratedRegex(@"\[url[^\]]*\](.*?)\[/url\]", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PlainUrlTag { get; }
    [GeneratedRegex(@"\[/?[a-zA-Z0-9=#*]+\]")]
    private static partial Regex PlainBbTag { get; }
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)]+)\)")]
    private static partial Regex PlainMdLink { get; }
    [GeneratedRegex(@"<[^>|]*\|([^>]*)>")]
    private static partial Regex PlainSlackLink { get; }
    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex PlainBlanks { get; }

    // ── display-side parsing (markup -> styled segments) ──
    private static string EmojiPh(string s) => Emoji.Replace(s, Placeholder);

    private sealed record InlineRule(Regex Re, SegStyle Style, int TextGroup, bool Recurse);

    private static Regex R(string p, bool singleline = false) =>
        new(p, RegexOptions.IgnoreCase | RegexOptions.Compiled | (singleline ? RegexOptions.Singleline : RegexOptions.None)); // NOSONAR - fixed patterns of this class, run over the user's own short post text

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTag { get; }
    [GeneratedRegex(@"\[/?[^\]]+\]")]
    private static partial Regex BbTag { get; }

    // Per-format inline rules — multi-char delimiters listed before single-char so they win ties.
    // Underline is intentionally absent where the platform lacks it (Markdown has no underline
    // syntax anywhere). Slack's legacy mrkdwn text has no underline token either, but Slack's real
    // posting mechanism now uses Block Kit rich_text (see BuildSlackRichTextBlock below), which DOES
    // support underline (confirmed against Slack's live API) — so <u>x</u> here is just this app's
    // own internal marker, parsed by both this preview tokenizer and the rich_text converter; it's
    // never sent to Slack as literal text. Deliberately NOT __x__: Slack's own composer partially
    // auto-formats a pasted double-underscore as italic (mistaking one underscore on each side for
    // its real _italic_ token), leaving a stray leftover underscore — an HTML-style tag isn't one of
    // Slack's own markdown triggers, so pasting it manually into Slack leaves it inert instead.
    private static readonly InlineRule[] SlackRules =
    [
        new(R(@"\*([^*\n]+)\*"),               SegStyle.Bold,      1, true),
        new(R(@"<u>(.*?)</u>", true),          SegStyle.Underline, 1, true),
        new(R(@"_([^_\n]+)_"),                 SegStyle.Italic,    1, true),
        new(R(@"~([^~\n]+)~"),                 SegStyle.Strike,    1, true),
        new(R(@"<([^>|\n]+)\|([^>\n]+)>"),     SegStyle.Link,      2, false),
        new(R(@"<((?:https?|mailto)[^>\n]+)>"),SegStyle.Link,      1, false),
    ];
    private static readonly InlineRule[] DiscordRules =
    [
        new(R(@"\*\*([^\n]+?)\*\*"),           SegStyle.Bold,      1, true),
        new(R(@"__([^\n]+?)__"),               SegStyle.Underline, 1, true),
        new(R(@"~~([^\n]+?)~~"),               SegStyle.Strike,    1, true),
        new(R(@"\*([^*\n]+?)\*"),              SegStyle.Italic,    1, true),
        new(R(@"_([^_\n]+?)_"),                SegStyle.Italic,    1, true),
        new(R(@"\[([^\]\n]+)\]\(([^)\n]+)\)"), SegStyle.Link,      1, false),
    ];
    private static readonly InlineRule[] MdRules =
    [
        new(R(@"\*\*([^\n]+?)\*\*"),           SegStyle.Bold,   1, true),
        new(R(@"__([^\n]+?)__"),               SegStyle.Bold,   1, true),
        new(R(@"~~([^\n]+?)~~"),               SegStyle.Strike, 1, true),
        new(R(@"\*([^*\n]+?)\*"),              SegStyle.Italic, 1, true),
        new(R(@"_([^_\n]+?)_"),                SegStyle.Italic, 1, true),
        new(R(@"\[([^\]\n]+)\]\(([^)\n]+)\)"), SegStyle.Link,   1, false),
    ];
    private static readonly InlineRule[] HtmlRules =
    [
        new(R(@"<(?:strong|b)>(.*?)</(?:strong|b)>", true),      SegStyle.Bold,      1, true),
        new(R(@"<(?:em|i)>(.*?)</(?:em|i)>", true),              SegStyle.Italic,    1, true),
        new(R(@"<u>(.*?)</u>", true),                            SegStyle.Underline, 1, true),
        new(R(@"<(?:s|del|strike)>(.*?)</(?:s|del|strike)>", true),SegStyle.Strike,  1, true),
        new(R(@"<a\b[^>]*>(.*?)</a>", true),                     SegStyle.Link,      1, false),
    ];
    private static readonly InlineRule[] BbRules =
    [
        new(R(@"\[b\](.*?)\[/b\]", true),          SegStyle.Bold,      1, true),
        new(R(@"\[i\](.*?)\[/i\]", true),          SegStyle.Italic,    1, true),
        new(R(@"\[u\](.*?)\[/u\]", true),          SegStyle.Underline, 1, true),
        new(R(@"\[s\](.*?)\[/s\]", true),          SegStyle.Strike,    1, true),
        new(R(@"\[url[^\]]*\](.*?)\[/url\]", true), SegStyle.Link,     1, false),
    ];

    // Recursive tokenizer: at each position take the earliest-matching rule, recursing into styled
    // spans so styles can nest (e.g. bold+italic). Leaf text runs through xform (emoji placeholder /
    // leftover-tag stripping).
    private static List<DisplaySeg> Tokenize(string s, InlineRule[] rules, Func<string, string> xform)
    {
        var o = new List<DisplaySeg>();
        Walk(s, SegStyle.None, rules, xform, o);
        return o;
    }
    private static void Walk(string text, SegStyle inherited, InlineRule[] rules, Func<string, string> xform, List<DisplaySeg> o)
    {
        int pos = 0;
        while (pos < text.Length)
        {
            Match? best = null; InlineRule? br = null;
            foreach (var r in rules)
            {
                var m = r.Re.Match(text, pos);
                if (m.Success && (best is null || m.Index < best.Index)) { best = m; br = r; }
            }
            if (best is null || br is null) { Emit(o, xform(text[pos..]), inherited); return; }
            if (best.Index > pos) Emit(o, xform(text[pos..best.Index]), inherited);
            var inner = best.Groups[br.TextGroup].Value;
            if (br.Recurse) Walk(inner, inherited | br.Style, rules, xform, o);
            else Emit(o, xform(inner), inherited | br.Style);
            pos = best.Index + best.Length;
        }
    }
    private static void Emit(List<DisplaySeg> o, string t, SegStyle s) { if (t.Length > 0) o.Add(new(t, s)); }

    // Block-level list markup -> bullet/plain lines (best-effort; numbered HTML/BBCode become bullets).
    private static string HtmlLists(string s)
    {
        s = HtmlListItem.Replace(s, "• $1\n");
        s = HtmlListTag.Replace(s, "\n");
        return s;
    }
    [GeneratedRegex(@"<li[^>]*>(.*?)</li>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlListItem { get; }
    [GeneratedRegex(@"</?[uo]l[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlListTag { get; }
    private static string BbLists(string s)
    {
        s = BbListItem.Replace(s, "\n• ");
        s = BbListTag.Replace(s, "");
        return s;
    }
    [GeneratedRegex(@"\[\*\][ \t]*", RegexOptions.IgnoreCase)]
    private static partial Regex BbListItem { get; }
    [GeneratedRegex(@"\[/?list[^\]]*\]", RegexOptions.IgnoreCase)]
    private static partial Regex BbListTag { get; }
    private static string MdLists(string s) => MdListItem.Replace(s, "• ");
    [GeneratedRegex(@"(?m)^[ \t]*[-*+][ \t]+")]
    private static partial Regex MdListItem { get; }

    private static List<DisplaySeg> HtmlDisplay(string s)
    {
        s = HtmlLists(s);
        s = HtmlBreak.Replace(s, "\n");   // fixes double-spacing
        return Tokenize(s, HtmlRules, t => HtmlTag.Replace(t, ""));
    }
    [GeneratedRegex(@"<br\s*/?>\r?\n?", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBreak { get; }

    public static readonly OutputFormat[] All =
    [
        // bold, underline (identity where the platform has no underline), finalize, toDisplay.
        // Slack/Discord: swap :emoji: for the placeholder FIRST so underscores inside a shortcode
        // (e.g. :white_small_square:) aren't mistaken for italics by the style parser.
        new("Plain Text", Identity,                     Identity,             StripMarkup, s => [new(s, SegStyle.None)]),
        new("Slack",      x => $"*{x}*",                x => $"<u>{x}</u>",   Identity,    s => Tokenize(EmojiPh(s), SlackRules, Identity)),
        new("Discord",    x => $"**{x}**",              x => $"__{x}__",      Identity,    s => Tokenize(EmojiPh(s), DiscordRules, Identity)),
        new("Markdown",   x => $"**{x}**",              Identity,             Identity,    s => Tokenize(MdLists(s), MdRules, Identity)),
        new("HTML",       x => $"<strong>{x}</strong>", x => $"<u>{x}</u>",   HtmlBreaks,  HtmlDisplay),
        // ⚠️ EVE mail is HTML, but only a little of it. The client renders <b>, <i>, <u>, <br>,
        // <font> and showinfo links, and ignores or mangles the rest — <strong> among them, which
        // is why this cannot just reuse the HTML row above. Line breaks must be <br>: a raw
        // newline in a mail body collapses to a space.
        //
        // The link is the reason to answer in-game at all: showinfo:<typeId> opens the item in
        // the client, so the buyer reads a list they can click rather than one they have to
        // search for. The preview strips the anchor and shows the name, which is what it looks
        // like in the mail.
        new("EVE Mail",   x => $"<b>{x}</b>",           x => $"<u>{x}</u>",   EveBreaks,   HtmlDisplay,
            (typeId, text) => $"<a href=\"showinfo:{typeId}\">{text}</a>",
            (argb,   text) => $"<font color=\"#{argb}\">{text}</font>",
            (points, text) => $"<font size=\"{points}\">{text}</font>"),
        new("BBCode",     x => $"[b]{x}[/b]",           x => $"[u]{x}[/u]",   Identity,    s => Tokenize(BbLists(s), BbRules, t => BbTag.Replace(t, ""))),
    ];

    public static OutputFormat ByName(string? name) => All.FirstOrDefault(f => f.Name == name) ?? All[0];

    /// <summary>The words a format goes by in the interface. Only these two have any to
    /// translate; the others are the names of Slack, Discord, Markdown, HTML and BBCode.</summary>
    public static string Label(string name) => name switch
    {
        "Plain Text" => CorpText.FormatPlainText,
        "EVE Mail"   => CorpText.FormatEveMail,
        _            => name,
    };

    /// <summary>Every format as a pick list. ⚠️ The Name is what is saved (one setting shared by
    /// Sale Posting, Top 10 and Monthly Summary) and compared, in every language.</summary>
    public static IReadOnlyList<Choice<string>> Choices { get; } =
        All.Select(f => new Choice<string>(f.Name, Label(f.Name))).ToList();

    // ── Slack rich_text (real posting, not the preview/clipboard markup above) ─────────────
    // Slack's legacy mrkdwn `text` field has no underline token at all, but Slack's Block Kit
    // rich_text format DOES support it (confirmed live against Slack's API: an unlisted-in-docs
    // but genuinely accepted `style.underline` — Slack echoed it back on the posted message).
    // This walks the SAME "Slack" markup this class produces (*bold*, <u>underline</u>, _italic_,
    // ~strike~, <url|label>/<url>) into a rich_text block, preserving link URLs (which the shared
    // DisplaySeg/preview pipeline discards, since the preview never needs to open a link).
    private static readonly (Regex Re, int TextGroup, int? UrlGroup, SegStyle Style)[] SlackBlockRules =
    [
        (R(@"\*([^*\n]+)\*"),                1, null, SegStyle.Bold),
        (R(@"<u>(.*?)</u>", true),           1, null, SegStyle.Underline),
        (R(@"_([^_\n]+)_"),                  1, null, SegStyle.Italic),
        (R(@"~([^~\n]+)~"),                  1, null, SegStyle.Strike),
        (R(@"<([^>|\n]+)\|([^>\n]+)>"),      2, 1,    SegStyle.Link),
        (R(@"<((?:https?|mailto)[^>\n]+)>"), 1, 1,    SegStyle.Link),
    ];

    /// <summary>Converts Slack-format markup text into a Block Kit "rich_text" block object, one
    /// rich_text_section per line, ready to pass as SlackService.PostMessageAsync's `blocks`.</summary>
    public static object BuildSlackRichTextBlock(string markup)
    {
        var lines = markup.Replace("\r\n", "\n").Split('\n');
        var sections = new List<object>(lines.Length);
        foreach (var line in lines)
        {
            // Protect :emoji_name: shortcodes from the bold/italic/strike/underline matching below
            // FIRST — same reason the preview tokenizer swaps them out via EmojiPh (see ToDisplay
            // above): an emoji name containing an underscore (e.g. :white_small_square:) has no
            // partner underscore of its own, so the _italic_ rule instead pairs it with the
            // underscore in the NEXT unrelated shortcode later on the same line, and silently eats
            // both underscores plus everything between them. Swap each shortcode for a placeholder
            // with no markup-significant characters, tokenize, then restore the literal text —
            // unlike the preview (which shows an emoji placeholder glyph since it can't render real
            // custom emoji anyway), the actual posted text must keep the real shortcode so Slack
            // renders the emoji.
            var emojis = new List<string>();
            var protectedLine = Emoji.Replace(line, m => { emojis.Add(m.Value); return $"{emojis.Count - 1}"; });

            var elements = new List<object>();
            WalkSlackBlock(protectedLine, SegStyle.None, emojis, elements);
            // A blank line (paragraph spacing) has nothing to emit, but Slack's rich_text schema
            // rejects a zero-length text element outright ("must be more than 0 characters") --
            // a single space satisfies that while still rendering as an empty-looking line.
            if (elements.Count == 0) elements.Add(new { type = "text", text = " " });
            sections.Add(new { type = "rich_text_section", elements });
        }
        return new { type = "rich_text", elements = sections };
    }

    private static string RestoreEmojis(string s, List<string> emojis) =>
        emojis.Count == 0 ? s : EmojiIndex.Replace(s, m => emojis[int.Parse(m.Groups[1].Value)]);

    [GeneratedRegex("(\\d+)")]
    private static partial Regex EmojiIndex { get; }

    private static void WalkSlackBlock(string text, SegStyle inherited, List<string> emojis, List<object> o)
    {
        int pos = 0;
        while (pos < text.Length)
        {
            Match? best = null;
            (Regex Re, int TextGroup, int? UrlGroup, SegStyle Style)? br = null;
            foreach (var r in SlackBlockRules)
            {
                var m = r.Re.Match(text, pos);
                if (m.Success && (best is null || m.Index < best.Index)) { best = m; br = r; }
            }
            if (best is null || br is null) { EmitSlackText(o, text[pos..], inherited, emojis); return; }
            if (best.Index > pos) EmitSlackText(o, text[pos..best.Index], inherited, emojis);

            var inner = best.Groups[br.Value.TextGroup].Value;
            if (br.Value.Style == SegStyle.Link)
                o.Add(new { type = "link", url = RestoreEmojis(best.Groups[br.Value.UrlGroup!.Value].Value, emojis), text = RestoreEmojis(inner, emojis) });
            else
                WalkSlackBlock(inner, inherited | br.Value.Style, emojis, o);   // recurse — styles can nest
            pos = best.Index + best.Length;
        }
    }

    private static void EmitSlackText(List<object> o, string t, SegStyle style, List<string> emojis)
    {
        if (t.Length == 0) return;
        t = RestoreEmojis(t, emojis);
        if (style == SegStyle.None) { o.Add(new { type = "text", text = t }); return; }
        var styleObj = new Dictionary<string, object>();
        if (style.HasFlag(SegStyle.Bold))      styleObj["bold"]      = true;
        if (style.HasFlag(SegStyle.Italic))    styleObj["italic"]    = true;
        if (style.HasFlag(SegStyle.Strike))    styleObj["strike"]    = true;
        if (style.HasFlag(SegStyle.Underline)) styleObj["underline"] = true;
        o.Add(new { type = "text", text = t, style = styleObj });
    }
}
