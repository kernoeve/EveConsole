using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace EveConsole.Tests.Structure;

/// <summary>Keeps the app's text readable: its sizes come from one list, and every theme's greys stand out from what is behind them.</summary>
public partial class ReadabilityTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Larger than any size on the list: a logo, the number two phones compare.</summary>
    private const double Poster = 25;

    [Fact]
    public void A_text_size_is_named()
    {
        var app = Path.Combine(StructureTests.Root, "src", "EveConsole.App");
        var files = Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".axaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !Path.GetRelativePath(app, f).Split(Path.DirectorySeparatorChar).Any(d => d is "bin" or "obj"))
            .ToList();
        Assert.True(files.Count > 300, $"only {files.Count} files found under {app}");

        var numbers = files.SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetRelativePath(app, f), Line: i + 1, Text: line)))
            .Where(l => WrittenSize().Matches(l.Text).Any(m => double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) < Poster))
            .Select(l => $"{l.File}:{l.Line}: {l.Text.Trim()}").ToList();
        Assert.True(numbers.Count == 0, "Text sizes written as numbers. Name one from Themes/FontSizes.cs:\n" + string.Join('\n', numbers));
    }

    /// <summary>4.5 to 1 is what the accessibility guideline (WCAG 2, level AA) asks of text this small.</summary>
    [Theory]
    [MemberData(nameof(Themes))]
    public void Greys_can_be_read_on_every_ground(string theme)
    {
        var colours = Colours(theme);
        foreach (var text in new[] { "TextFaint", "TextDim", "TextMuted", "TextSecondary", "TextPrimary", "TextBright" })
            foreach (var ground in new[] { "SurfaceBase", "SurfacePanel", "SurfacePanelAlt", "SurfaceHeader", "SurfaceInput" })
            {
                var contrast = Contrast(colours[text], colours[ground]);
                Assert.True(contrast >= 4.5, $"{theme}: {text} on {ground} is {contrast:0.0} to 1, and needs 4.5");
            }
    }

    public static TheoryData<string> Themes() => [.. Dictionaries().Select(d => (string)d.Attribute(Xaml + "Key")!)];

    private static IEnumerable<XElement> Dictionaries() =>
        XDocument.Load(Path.Combine(StructureTests.Root, "src", "EveConsole.App", "Themes", "Palette.axaml")).Descendants()
            .Where(e => e.Name.LocalName == "ResourceDictionary" && e.Elements().Any(c => (string?)c.Attribute(Xaml + "Key") == "TextFaint"));

    private static Dictionary<string, string> Colours(string theme) =>
        Dictionaries().Single(d => (string)d.Attribute(Xaml + "Key")! == theme).Elements()
            .Where(e => e.Name.LocalName == "Color").ToDictionary(e => (string)e.Attribute(Xaml + "Key")!, e => e.Value.Trim());

    private static double Contrast(string a, string b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string colour)
    {
        var rgb = Enumerable.Range(0, 3).Select(i => int.Parse(colour.AsSpan(colour.Length - 6 + i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0)
            .Select(v => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4)).ToArray();
        return 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2];
    }

    [GeneratedRegex("""\b(FontSize|TextSize)("\s+Value=|\s*=)\s*"?(?<n>\d+(\.\d+)?)""")]
    private static partial Regex WrittenSize();
}
