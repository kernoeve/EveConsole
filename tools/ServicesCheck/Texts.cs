using System.Text;
using EveConsole.Models;
using EveConsole.Services;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// Text the app reads or writes in other people's formats: a long Slack post cut into parts that
/// each stand whole, an EVE mail body's markup and links, and the item lists players paste.
/// </summary>
internal static class TextChecks
{
    public static async Task RunAsync()
    {
        SlackSplit();
        await SlackPostAsync();
        MailMarkup();
        MailLinks();
        ItemLists();
    }

    // ── A long Slack post ────────────────────────────────────────────────────

    private static int Fences(string part)
    {
        var n = 0;
        for (var i = part.IndexOf("```", StringComparison.Ordinal); i >= 0; i = part.IndexOf("```", i + 3, StringComparison.Ordinal)) n++;
        return n;
    }

    private static void SlackSplit()
    {
        Check("slack: nothing is no parts", SlackMessageSplitter.Split(" \r\n ").Count == 0);
        Check("slack: a short post is one part, trimmed", SlackMessageSplitter.Split("  a short post\r\n").SequenceEqual(["a short post"]));

        // Three sections that each fit: two share a message, the third starts the next.
        var a = new string('a', 200);
        var b = new string('b', 200);
        var c = new string('c', 200);
        var sections = SlackMessageSplitter.Split($"{a}\n\n{b}\n\n\n{c}", 450);
        Check("slack: whole sections, as many as fit", sections.SequenceEqual([$"{a}\n\n{b}", c]), string.Join(" | ", sections.Select(s => s.Length)));

        // A table far longer than a message: cut between rows, each part's block closed and the
        // next opened again under its header and rule.
        var table = new StringBuilder("Stock at the yard\n```\nItem        Qty\n----------  ---\n");
        for (var i = 1; i <= 120; i++) table.Append($"Item {i:000}    {i * 7,3}\n");
        table.Append("```\n\nAfter the table, a line of text.");
        var parts = SlackMessageSplitter.Split(table.ToString(), 500);
        Check("slack: a long table in several parts", parts.Count > 3, $"{parts.Count}");
        Check("slack: no part longer than the most", parts.All(p => p.Length <= 500), string.Join(",", parts.Select(p => p.Length)));
        Check("slack: every part's blocks closed", parts.All(p => Fences(p) % 2 == 0));
        Check("slack: a continuation opens again under the header and its rule",
              parts.Skip(1).Where(p => p.Contains("Item 0", StringComparison.Ordinal) || p.Contains("Item 1", StringComparison.Ordinal))
                   .All(p => p.StartsWith("```\nItem        Qty\n----------  ---\n", StringComparison.Ordinal)));
        var rows = parts.SelectMany(p => p.Split('\n')).Where(l => l.StartsWith("Item ", StringComparison.Ordinal) && !l.StartsWith("Item  ", StringComparison.Ordinal)).ToList();
        Check("slack: every row once, in order", rows.SequenceEqual(Enumerable.Range(1, 120).Select(i => $"Item {i:000}    {i * 7,3}")), $"{rows.Count} rows");
        Check("slack: the heading goes with its table", parts[0].StartsWith("Stock at the yard\n```", StringComparison.Ordinal));
        Check("slack: the text after it kept", parts[^1].EndsWith("After the table, a line of text.", StringComparison.Ordinal));

        // A heading part way down a long section never ends a part with its table in the next.
        var mixed = new StringBuilder();
        for (var i = 0; i < 40; i++) mixed.Append($"Line {i} of a long run of notes about the week\n");
        mixed.Append("Second list\n```\nName   Count\n----   -----\n");
        for (var i = 0; i < 40; i++) mixed.Append($"Row {i}  {i}\n");
        mixed.Append("```");
        var mixedParts = SlackMessageSplitter.Split(mixed.ToString(), 600);
        Check("slack: a heading is never left at the foot of a part",
              mixedParts.All(p => !p.TrimEnd().EndsWith("Second list", StringComparison.Ordinal)) && mixedParts.Single(p => p.Contains("Second list", StringComparison.Ordinal)).Contains("Second list\n```", StringComparison.Ordinal));
        Check("slack: and its blocks closed", mixedParts.All(p => Fences(p) % 2 == 0 && p.Length <= 600));

        // One line hundreds of characters long, cut at spaces.
        var words = string.Join(' ', Enumerable.Range(0, 400).Select(i => $"word{i}"));
        var wrapped = SlackMessageSplitter.Split(words, 400);
        Check("slack: a long line cut at spaces", wrapped.All(p => p.Length <= 400) && string.Join(' ', wrapped.SelectMany(p => p.Split('\n'))) == words);
        var unbroken = new string('z', 900);
        Check("slack: a line with no spaces cut anyway", string.Concat(SlackMessageSplitter.Split(unbroken, 400).SelectMany(p => p.Split('\n'))) == unbroken);

        // A dashed line under a title is not a table's rule: it is not repeated over a continuation.
        var titled = new StringBuilder("```\nTop sellers\n-----------\n");
        for (var i = 0; i < 60; i++) titled.Append($"Seller {i}\n");
        titled.Append("```");
        var titledParts = SlackMessageSplitter.Split(titled.ToString(), 300);
        Check("slack: a title's underline is not a header to repeat", titledParts.Skip(1).All(p => p.StartsWith("```\nSeller", StringComparison.Ordinal)),
              string.Join(" | ", titledParts.Select(p => p.Split('\n').Skip(1).FirstOrDefault())));
    }

    private static async Task SlackPostAsync()
    {
        var sent = new List<string>();
        Task<SlackPostResult> Ok(string text, CancellationToken _) { sent.Add(text); return Task.FromResult(new SlackPostResult(true, "C1", "1.0", null)); }

        var nothing = await SlackMessageSplitter.PostAsync("  ", Ok);
        Check("slack post: nothing to post", nothing is { Posted: 0, Total: 0, AllPosted: false } && nothing.Error is { Length: > 0 } && sent.Count == 0);

        var text = string.Join("\n\n", Enumerable.Range(0, 3).Select(i => new string((char)('a' + i), 3000)));
        var all = await SlackMessageSplitter.PostAsync(text, Ok);
        Check("slack post: every part, in order", all is { Posted: 3, Total: 3, Characters: 9000, AllPosted: true, Error: null } && sent.Select(s => s[0]).SequenceEqual("abc"));

        // A later part refused once is tried again; refused twice, the post stops there.
        sent.Clear();
        var calls = 0;
        Task<SlackPostResult> Flaky(string t, CancellationToken _)
        {
            calls++;
            sent.Add(t);
            return Task.FromResult(calls == 2 ? new SlackPostResult(false, null, null, "ratelimited") : new SlackPostResult(true, "C1", "1.0", null));
        }
        var retried = await SlackMessageSplitter.PostAsync(text, Flaky);
        Check("slack post: a later part refused once goes on the second try", retried is { Posted: 3, AllPosted: true } && calls == 4);

        Task<SlackPostResult> Refuses(string t, CancellationToken _) => Task.FromResult(new SlackPostResult(false, null, null, "channel_not_found"));
        var refused = await SlackMessageSplitter.PostAsync(text, Refuses);
        Check("slack post: the first part refused, nothing sent", refused is { Posted: 0, Total: 3, Characters: 0, Error: "channel_not_found", AllPosted: false });
    }

    // ── EVE mail ─────────────────────────────────────────────────────────────

    private static void MailMarkup()
    {
        Check("mail: nothing is no runs", EveMailMarkup.Parse(null).Count == 0 && EveMailMarkup.Parse("").Count == 0);
        Check("mail: plain text is one run", EveMailMarkup.Parse("Fly safe") is [{ Text: "Fly safe", Bold: false, Color: null, Size: null, Href: null }]);

        var runs = EveMailMarkup.Parse(
            "<font size=\"14\" color=\"#ffd98d00\">Hello <b>bold</b></font><br><i>it</i><u>under</u>" +
            "<a href=\"showinfo:1377//90000001\">Pilot</a> &amp; <color=0xff00ff00>green</color>" +
            "<url=killReport:123:abc>kill</url><span>kept</span></p><strong>strong</strong><em>em</em>" +
            "<font size='9' color=#ff112233>small<font color=\"#ff445566\">inner</font>after</font>");
        MailSegment? Run(string text) => runs.FirstOrDefault(r => r.Text == text);
        Check("mail: the font's colour and size", Run("Hello ") is { Color: 0xffd98d00, Size: 14, Bold: false });
        Check("mail: bold inside the font", Run("bold") is { Bold: true, Color: 0xffd98d00, Size: 14 });
        Check("mail: a line break, and the font closed", Run("\n") is { Color: null, Size: null });
        Check("mail: italic and underline", Run("it") is { Italic: true, Underline: false } && Run("under") is { Underline: true, Italic: false });
        Check("mail: a link keeps its target", Run("Pilot") is { Href: "showinfo:1377//90000001" });
        Check("mail: entities decoded", Run(" & ") is { Href: null });
        Check("mail: the older colour form", Run("green") is { Color: 0xff00ff00 });
        Check("mail: the older link form", Run("kill") is { Href: "killReport:123:abc" });
        Check("mail: an unknown tag dropped, its text kept, a paragraph ended", Run("kept\n") is not null, string.Join("|", runs.Select(r => r.Text)));
        Check("mail: strong and em", Run("strong") is { Bold: true } && Run("em") is { Italic: true });
        Check("mail: a font inside a font, then back", Run("small") is { Size: 9, Color: 0xff112233 } && Run("inner") is { Size: 9, Color: 0xff445566 }
                                                     && Run("after") is { Size: 9, Color: 0xff112233 });
        Check("mail: a closing tag with nothing open changes nothing", EveMailMarkup.Parse("</b></i></u></font></color></a></url>x") is [{ Text: "x", Bold: false, Italic: false, Color: null, Href: null }]);
        Check("mail: a link with no target", EveMailMarkup.Parse("<a name=\"x\">here</a>") is [{ Text: "here", Href: null }]);

        Equal("mail: as plain text, blank lines kept to one", "Hello\n\nworld &", EveMailMarkup.ToPlainText("<b>Hello</b><br><br><br><br><br>world &amp; "));

        Equal("colour: six digits are opaque", (uint?)0xFFFF0000, EveMailMarkup.ParseColor("#ff0000"));
        Equal("colour: eight digits keep their alpha", (uint?)0x80112233, EveMailMarkup.ParseColor("#80112233"));
        Equal("colour: fully transparent is the client's no colour", (uint?)0xFF112233, EveMailMarkup.ParseColor("0x00112233"));
        Equal("colour: five digits are none", null, EveMailMarkup.ParseColor("#12345"));
        Equal("colour: not hex", null, EveMailMarkup.ParseColor("red"));
        Equal("colour: nothing", null, EveMailMarkup.ParseColor(" "));
    }

    private static void MailLinks()
    {
        Equal("link: a kind of item", new MailLink.Item(587), MailLink.Parse("showinfo:587"));
        Equal("link: a pilot", new MailLink.Entity(EntityKind.Pilot, 90_000_001), MailLink.Parse("showinfo:1377//90000001"));
        Equal("link: an agent", new MailLink.Entity(EntityKind.Agent, 3_000_001), MailLink.Parse("showinfo:1380//3000001"));
        Equal("link: an NPC corporation", new MailLink.Entity(EntityKind.NpcCorp, 1_000_125), MailLink.Parse("showinfo:2//1000125"));
        Equal("link: a player corporation", new MailLink.Entity(EntityKind.PlayerCorp, 98_000_001), MailLink.Parse("showinfo:2//98000001"));
        Equal("link: an alliance", new MailLink.Entity(EntityKind.Alliance, 99_000_001), MailLink.Parse("showinfo:16159//99000001"));
        Equal("link: a faction", new MailLink.Entity(EntityKind.Faction, 500_001), MailLink.Parse("showinfo:30//500001"));
        Equal("link: a system", new MailLink.SolarSystem(30_000_001), MailLink.Parse("showinfo:5//30000001"));
        Equal("link: a region", new MailLink.Region(10_000_001), MailLink.Parse("showinfo:3//10000001"));
        Equal("link: a structure", new MailLink.Structure(1_030_000_000_000), MailLink.Parse("showinfo:35832//1030000000000"));
        Equal("link: a station", new MailLink.Entity(EntityKind.Station, 60_003_760), MailLink.Parse("showinfo:1529//60003760"));
        Equal("link: one unit of a type shows the type", new MailLink.Item(587), MailLink.Parse("showinfo:587//12345"));
        Equal("link: a kill report", new MailLink.Killmail(123), MailLink.Parse(" killReport:123:abcdef "));
        Equal("link: a contract", new MailLink.Contract(456), MailLink.Parse("contract:30000142//456"));
        Equal("link: a web address", new MailLink.Url("https://example.test/page"), MailLink.Parse("https://example.test/page"));
        Equal("link: a scheme with no page here", new MailLink.Unsupported("joinChannel:-1"), MailLink.Parse("joinChannel:-1"));
        Equal("link: nothing", new MailLink.Unsupported(""), MailLink.Parse(null));
        Check("link: which can be opened", MailLink.Parse("showinfo:587").IsSupported && !MailLink.Parse("fitting:1:2").IsSupported);

        // Opened: each to the page that shows it.
        var nav = EntityNavigator.Instance;
        var (item, entity, system, region, structure, kill, contract) = (nav.OpenItem, nav.OpenEntity, nav.OpenSystem, nav.OpenRegion, nav.OpenStructure, nav.OpenKillmail, nav.OpenContract);
        var opened = new List<string>();
        try
        {
            nav.OpenItem = id => opened.Add($"item {id}");
            nav.OpenEntity = (k, id) => opened.Add($"{k} {id}");
            nav.OpenSystem = id => opened.Add($"system {id}");
            nav.OpenRegion = id => opened.Add($"region {id}");
            nav.OpenStructure = id => opened.Add($"structure {id}");
            nav.OpenKillmail = id => opened.Add($"kill {id}");
            nav.OpenContract = id => opened.Add($"contract {id}");
            foreach (var href in new[] { "showinfo:587", "showinfo:1377//90000001", "showinfo:5//30000001", "showinfo:3//10000001",
                                         "showinfo:35832//1030000000000", "killReport:7:h", "contract:1//8", "joinChannel:-1" })
                MailLink.Parse(href).Open();
        }
        finally
        {
            (nav.OpenItem, nav.OpenEntity, nav.OpenSystem, nav.OpenRegion, nav.OpenStructure, nav.OpenKillmail, nav.OpenContract) = (item, entity, system, region, structure, kill, contract);
        }
        Check("link: each opened where it belongs, the unknown nowhere",
              opened.SequenceEqual(["item 587", "Pilot 90000001", "system 30000001", "region 10000001", "structure 1030000000000", "kill 7", "contract 8"]),
              string.Join(", ", opened));
    }

    // ── Pasted item lists ────────────────────────────────────────────────────

    private static string Show(IEnumerable<ParsedItemLine> readings) => string.Join("; ", readings.Select(r => $"{r.Name}×{r.Quantity} ({r.Source})"));

    private static void Read(string name, string line, params (string Name, long Qty, string Source)[] want)
    {
        var got = ItemListParser.Parse(line);
        var readings = got.Count == 1 ? got[0].Readings : [];
        Check($"paste: {name}", got.Count == 1 && readings.Select(r => (r.Name, r.Quantity, r.Source)).SequenceEqual(want), $"{got.Count} line(s): {Show(readings)}");
    }

    private static void ItemLists()
    {
        Check("paste: nothing", ItemListParser.Parse("  \n ").Count == 0);
        var lines = ItemListParser.Parse("// a comment\r\n\r\n[Frigate Hull, travel fit]\nScourge Light Missile\n");
        Check("paste: comments and blank lines passed over, a fit's hull read once",
              lines.Count == 2 && lines[0].Readings.SequenceEqual([new ParsedItemLine("Frigate Hull", 1, "fit")]) && lines[1].Line == "Scourge Light Missile");

        Read("a copied hold: name, count, the rest ignored", "Tritanium\t1,000\t0.01 m3\t5.00 ISK", ("Tritanium", 1000, "delimited"));
        Read("no count is one", "Tritanium\tMineral\t0.01 m3", ("Tritanium", 1, "delimited"));
        Check("paste: a header row passed over", ItemListParser.Parse("Item Name\tQuantity\nTritanium\t5").Count == 1);
        Read("the count first", "5,Hobgoblin I", ("5,Hobgoblin I", 1, "name"), ("Hobgoblin I", 5, "delimited"));
        Check("paste: numbers alone are no item", ItemListParser.Parse("12,3").Count == 0 && ItemListParser.Parse("\t\t").Count == 0);
        Read("a fit's module and charge", "Light Missile Launcher II, Scourge Light Missile",
             ("Light Missile Launcher II, Scourge Light Missile", 1, "name"), ("Light Missile Launcher II", 1, "fit module"),
             ("Scourge Light Missile", 1, "fit charge"), ("Light Missile Launcher II", 1, "delimited"));
        var quoted = ItemListParser.Parse("\"Widget, \"\"Large\"\"\";\"1 234\";x")[0].Readings;
        Check("paste: quoted fields, a quote inside one, the semicolon over the comma", quoted[^1] == new ParsedItemLine("Widget, \"Large\"", 1234, "delimited"), Show(quoted));
        Read("pipes", "Mexallon | 7 | x", ("Mexallon | 7 | x", 1, "name"), ("Mexallon", 7, "delimited"));
        Read("spaces for tabs", "Hammerhead II    5    25 m3", ("Hammerhead II 5 25 m3", 1, "name"), ("Hammerhead II", 5, "delimited"));

        Read("a name ending in a number stays whole first", "Cap Booster 400", ("Cap Booster 400", 1, "name"), ("Cap Booster", 400, "name qty"));
        Read("name x count", "Nanite Repair Paste x20", ("Nanite Repair Paste x20", 1, "name"), ("Nanite Repair Paste", 20, "name x qty"));
        Read("count x name", "20 x Warrior II", ("20 x Warrior II", 1, "name"), ("Warrior II", 20, "qty name"));
        Read("a count before a name that starts with a number is not split", "3 125mm Railgun", ("3 125mm Railgun", 1, "name"));
        Read("a copy's marks taken off", "Frigate Hull Blueprint (Copy)*", ("Frigate Hull Blueprint", 1, "name"));
        Read("an original's too", "Frigate Hull Blueprint (Original)", ("Frigate Hull Blueprint", 1, "name"));

        foreach (var (text, want) in new (string, long?)[] { ("34", 34), ("1,000", 1000), ("1.000", 1000), ("1 234", 1234), ("1 234", 1234), ("\"34\"", 34),
                                                             ("0.48", null), ("3,051.00", null), ("0", null), ("x", null), ("1234567890123456", null) })
            Check($"count: '{text}'", ItemListParser.TryQuantity(text, out var q) ? q == want : want is null, $"{q}");
    }
}
