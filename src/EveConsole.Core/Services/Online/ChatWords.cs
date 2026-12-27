using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EveConsole.Services.Online;

/// <summary>
/// A message's text between how it is kept and how a person sees and types it: somebody it names is
/// kept as their id, so a name changed or shared by two says still who was meant.
/// </summary>
public static partial class ChatWords
{
    public const string Everyone      = "<!everyone>";
    public const string EveryoneShown = "@everyone";

    /// <summary>The text as a person reads it.</summary>
    public static string Shown(ChatMessage message) => Shown(message.Body, message.Mentions);

    public static string Shown(string body, IReadOnlyList<OnlineCharacter> mentions) => body.Contains('<')
        ? Named().Replace(body, m => "@" + NameOf(m.Groups[1].Value, mentions)).Replace(Everyone, EveryoneShown, StringComparison.Ordinal)
        : body;

    /// <summary>The text with everybody it names between two signs: their id, or nothing for everyone. For a reader that would trip over how they are kept.</summary>
    public static string Marked(string body, char start, char end) => body.Contains('<')
        ? Named().Replace(body, m => $"{start}{m.Groups[1].Value}{end}").Replace(Everyone, $"{start}{end}", StringComparison.Ordinal)
        : body;

    /// <summary>The same text with names in their place.</summary>
    public static string Unmarked(string marked, char start, char end, IReadOnlyList<OnlineCharacter> mentions)
    {
        var text = new StringBuilder();
        for (var at = 0; at < marked.Length;)
        {
            var from = marked.IndexOf(start, at);
            var to   = from < 0 ? -1 : marked.IndexOf(end, from);
            if (to < 0) return text.Append(marked, at, marked.Length - at).ToString();
            var id = marked[(from + 1)..to];
            text.Append(marked, at, from - at).Append(id.Length == 0 ? EveryoneShown : "@" + NameOf(id, mentions));
            at = to + 1;
        }
        return text.ToString();
    }

    /// <summary>One line of it, for a list or a notification. Of a picture alone, <paramref name="picture"/>.</summary>
    public static string Line(ChatMessage message, string picture) => Plain(Shown(message)) is { Length: > 0 } text ? text : message.Images.Count > 0 ? picture : "";

    /// <summary>How many answers a message has; nothing for none.</summary>
    public static string Replies(int replies) => replies switch
    {
        0 => "",
        1 => Localization.EveChatText.OneReply,
        _ => string.Format(CultureInfo.CurrentCulture, Localization.EveChatText.Replies, replies),
    };

    /// <summary>A text already with names as plain lines: without the signs its formatting is written with, its lists still lists.</summary>
    public static string PlainLines(string shown)
    {
        var lines = shown.ReplaceLineEndings("\n").Split('\n').Where(l => !l.TrimStart().StartsWith("```", StringComparison.Ordinal))
            .Select(l => Bullet().Match(l) is { Success: true } b ? $"{(b.Groups[1].Value.Trim() is "x" or "X" ? "☑" : b.Groups[1].Success ? "☐" : "•")} {Plain(l)}" : Plain(l));
        return Gaps().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    [GeneratedRegex(@"^\s*[-*+] (?:\[([ xX])\] )?(?=\S)")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex Gaps();

    /// <summary>One line of a text already with names, without the signs its formatting is written with.</summary>
    public static string Plain(string shown)
    {
        // ⚠️ A sign with a slash before it was typed as itself: put aside until the others are gone.
        var text = Escapes().Replace(shown.Replace("\u200B", "", StringComparison.Ordinal), m => ((char)(Aside + m.Groups[1].Value[0])).ToString());
        text = TableLines().Replace(Rules().Replace(text, ""), m => string.Join(" · ", m.Value.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
        text = Underlined().Replace(text, "$1");
        text = Links().Replace(LineSigns().Replace(text, ""), "$1");
        text = Emphasis().Replace(DoubleSigns().Replace(text, ""), "");
        text = PutAside().Replace(text, m => ((char)(m.Value[0] - Aside)).ToString()).Replace("&lt;", "<", StringComparison.Ordinal);
        return Blanks().Replace(text, " ").Trim();
    }

    private const char Aside = '\uE100';

    [GeneratedRegex(@"\\([!-/:-@\[-`{-~])")]
    private static partial Regex Escapes();

    [GeneratedRegex(@"[\uE121-\uE17E]")]
    private static partial Regex PutAside();

    [GeneratedRegex(@"^\s*(?:>+ ?|[-*+] (?:\[[ xX]\] )?|#{1,6} |```\w*)+", RegexOptions.Multiline)]
    private static partial Regex LineSigns();

    /// <summary>A line across, or a row of a table with nothing in it but what sets it apart.</summary>
    [GeneratedRegex(@"^ {0,3}(?:-{3,}|\*{3,}|_{3,}|\|[ |:-]*)[ \t\r]*$", RegexOptions.Multiline)]
    private static partial Regex Rules();

    [GeneratedRegex(@"^\|[^\n]*\|[ \t\r]*$", RegexOptions.Multiline)]
    private static partial Regex TableLines();

    [GeneratedRegex(@"\+\+(?=\S)([^\n]+?)(?<=\S)\+\+")]
    private static partial Regex Underlined();

    [GeneratedRegex(@"!?\[([^\]\n]*)\]\([^)\s]*\)")]
    private static partial Regex Links();

    [GeneratedRegex(@"\*\*|~~|`+|(?<!\w)__|__(?!\w)")]
    private static partial Regex DoubleSigns();

    // ⚠️ Not one inside a word or a sum: 2*3 and some_name stay as they are.
    [GeneratedRegex(@"(?<![\w*])\*(?=\S)|(?<=\S)\*(?![\w*])|(?<!\w)_(?=\S)|(?<=\S)_(?!\w)")]
    private static partial Regex Emphasis();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Blanks();

    /// <summary>What somebody typed, as it is kept. Only names that were chosen count, the longest first: one may begin with another.</summary>
    public static string Kept(string typed, IEnumerable<OnlineCharacter> chosen)
    {
        var text = new StringBuilder(typed);
        foreach (var c in chosen.OrderByDescending(c => c.Name.Length)) text.Replace("@" + c.Name, $"<@{c.Id}>");
        return EveryoneTyped().Replace(text.ToString(), Everyone);
    }

    /// <summary>The number of a message or a character, as the server writes it: digits and nothing else, in any language.</summary>
    public static bool TryId(string? text, out long id) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);

    /// <summary>The name of somebody named in a message, or their id when the server did not say.</summary>
    public static string NameOf(string id, IReadOnlyList<OnlineCharacter> mentions) =>
        TryId(id, out var number) && mentions.FirstOrDefault(m => m.Id == number) is { } known ? known.Name : id;

    /// <summary>The start of a name being typed after an @, and where the @ is, or null.</summary>
    public static (int Start, string Typed)? NameTyped(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        const int longest = 40;   // A character's name is at most 37.
        for (var i = caret - 1; i >= 0 && caret - i <= longest; i--)
        {
            if (text[i] == '\n') return null;
            if (text[i] == '@') return i == 0 || char.IsWhiteSpace(text[i - 1]) || text[i - 1] == '(' ? (i, text[(i + 1)..caret]) : null;
        }
        return null;
    }

    [GeneratedRegex(@"<@(\d{1,15})>")]
    private static partial Regex Named();

    [GeneratedRegex(@"(?<![\w@])@everyone\b")]
    private static partial Regex EveryoneTyped();
}
