using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using EveConsole.Localization;

namespace EveConsole.Services.Pi;

public enum PiTemplateError { TooLong, NotATemplate, Missing, BadValue, UnknownPlanet, UnknownStructure, UnknownItem, NoSuchStructure }

/// <summary>A text that is not a template that can be used, with why in the user's language.</summary>
public sealed class PiTemplateException(PiTemplateError error, string message) : Exception(message)
{
    public PiTemplateError Error { get; } = error;
}

/// <summary>
/// A template as the game's template window copies and saves it, read and written.
///
/// <para>⚠️ CCP describes this nowhere: it is worked out from templates the game saved. One JSON object:
/// <c>CmdCtrLv</c> the command center's level, <c>Cmt</c> the name, <c>Diam</c> the planet's diameter in
/// km, <c>Pln</c> the planet's type, and three lists. <c>P</c> has the structures: <c>T</c> its type,
/// <c>La</c> and <c>Lo</c> where it stands, <c>S</c> what it makes or brings up (an item's id, not a
/// schematic's) and <c>H</c> its extractor heads. <c>L</c> has the links, <c>S</c> and <c>D</c> the two
/// ends and <c>Lv</c> the level. <c>R</c> has the routes: <c>P</c> every structure on the way, <c>T</c>
/// the item and <c>Q</c> how much. Structures are counted from 1.</para>
///
/// <para>⚠️ The game wants the diameter written with a decimal point, and does not undo escapes in the
/// name: a quotation mark in it would make a template the game cannot read back.</para>
///
/// <para>The text comes from anywhere, so nothing in it is believed: every number is within bounds, every
/// structure and item is one the game has, and every link and route leads somewhere.</para>
/// </summary>
public static class PiTemplateText
{
    public const int MaxHeads = 10, MaxLinkLevel = 10, MaxPins = 200, MaxLinks = 1_000, MaxRoutes = 2_000, MaxName = 100;
    /// <summary>The longest text that is looked at.</summary>
    public const int MaxText = 1_000_000;

    /// <param name="sd">Until the SDE has been read nothing is known to check types against, and none are.</param>
    /// <exception cref="PiTemplateException">It is not a template, or says something that cannot be.</exception>
    public static PiTemplate Read(string text, PiStaticData sd)
    {
        if (text.Length > MaxText) throw Refuse(PiTemplateError.TooLong);
        try
        {
            using var json = JsonDocument.Parse(text.Trim().TrimStart('\uFEFF'), new JsonDocumentOptions { MaxDepth = 8 });
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw Refuse(PiTemplateError.NotATemplate);
            return new Reader(sd).Read(json.RootElement);
        }
        catch (JsonException) { throw Refuse(PiTemplateError.NotATemplate); }
    }

    private static PiTemplateException Refuse(PiTemplateError error, string what = "", string value = "") => new(error, error switch
    {
        PiTemplateError.TooLong          => PiTemplateWords.TooLong,
        PiTemplateError.NotATemplate     => PiTemplateWords.NotATemplate,
        PiTemplateError.Missing          => PiTemplateWords.Missing(what),
        PiTemplateError.BadValue         => PiTemplateWords.BadValue(what, value),
        PiTemplateError.UnknownPlanet    => PiTemplateWords.UnknownPlanet(value),
        PiTemplateError.UnknownStructure => PiTemplateWords.UnknownStructure(value),
        PiTemplateError.UnknownItem      => PiTemplateWords.UnknownItem(value),
        _                                => PiTemplateWords.NoSuchStructure(value),
    });

    private sealed class Reader(PiStaticData sd)
    {
        private readonly bool _known = sd.PinTypes.Count > 0 && sd.PlanetTypes.Count > 0;

        public PiTemplate Read(JsonElement root)
        {
            // What makes it a template at all, before anything in it is found wrong.
            foreach (var key in (string[])["Pln", "P", "L", "R"])
                if (!root.TryGetProperty(key, out _)) throw Refuse(PiTemplateError.Missing, key);

            var planet = Whole(root, "Pln", 1, int.MaxValue);
            if (_known && !sd.PlanetTypes.ContainsKey(planet)) throw Refuse(PiTemplateError.UnknownPlanet, value: planet.ToString(CultureInfo.InvariantCulture));

            var pins = List(root, "P", MaxPins).Select(Pin).ToList();
            var ends = pins.Count;
            var links = new List<PiTemplateLink>();
            foreach (var l in List(root, "L", MaxLinks))
            {
                var (a, b) = (End(l, "S", ends), End(l, "D", ends));
                if (a != b && !links.Any(x => x.Joins(a, b))) links.Add(new(a, b, Whole(l, "Lv", 0, MaxLinkLevel)));
            }
            return new PiTemplate
            {
                Name               = root.TryGetProperty("Cmt", out var name) && name.ValueKind == JsonValueKind.String ? CleanName(name.GetString()!) : "",
                PlanetTypeId       = planet,
                DiameterKm         = Number(root, "Diam", 1, 1_000_000),
                CommandCenterLevel = Whole(root, "CmdCtrLv", 0, PiCommandCenter.MaxLevel),
                Pins               = pins,
                Links              = links,
                Routes             = [.. List(root, "R", MaxRoutes).Select(r => Route(r, ends))],
            }.OnPlanetType(planet, sd);
        }

        private PiTemplatePin Pin(JsonElement p)
        {
            var type = Whole(p, "T", 1, int.MaxValue);
            var kind = sd.KindOf(type);
            if (_known && kind is PiPinKind.Unknown or PiPinKind.CommandCenter or PiPinKind.LegacyExtractor)
                throw Refuse(PiTemplateError.UnknownStructure, value: type.ToString(CultureInfo.InvariantCulture));
            int? makes = p.TryGetProperty("S", out var s) && s.ValueKind != JsonValueKind.Null ? Whole(p, "S", 0, int.MaxValue) : null;
            // Only a factory and an extractor make anything; the game writes null for the rest, some other programs a 0.
            if (makes == 0 || _known && kind is not (PiPinKind.Processor or PiPinKind.ExtractorControlUnit)) makes = null;
            if (makes is { } item) Item(item);
            var round = Number(p, "Lo", -100, 100) % (2 * Math.PI);
            return new PiTemplatePin(type, Number(p, "La", 0, Math.PI), round < 0 ? round + 2 * Math.PI : round, makes,
                p.TryGetProperty("H", out _) ? Whole(p, "H", 0, MaxHeads) : 0);
        }

        private PiTemplateRoute Route(JsonElement r, int pins)
        {
            var type = Whole(r, "T", 1, int.MaxValue);
            Item(type);
            var path = List(r, "P", MaxPins).Select(x => At(x, "P", pins)).ToList();
            if (path.Count < 2) throw Refuse(PiTemplateError.BadValue, "P", path.Count.ToString(CultureInfo.InvariantCulture));
            return new PiTemplateRoute(path, type, (long)Number(r, "Q", 0, 1_000_000_000));
        }

        private void Item(int type)
        {
            if (_known && sd.TierOf(type) is null) throw Refuse(PiTemplateError.UnknownItem, value: type.ToString(CultureInfo.InvariantCulture));
        }

        private static int End(JsonElement of, string key, int pins)
            => At(of.ValueKind == JsonValueKind.Object && of.TryGetProperty(key, out var v) ? v : throw Refuse(PiTemplateError.Missing, key), key, pins);

        private static int At(JsonElement v, string key, int pins)
        {
            var n = (int)AsNumber(v, key, int.MinValue, int.MaxValue, whole: true);
            return n >= 1 && n <= pins ? n - 1 : throw Refuse(PiTemplateError.NoSuchStructure, value: n.ToString(CultureInfo.InvariantCulture));
        }

        private static IEnumerable<JsonElement> List(JsonElement of, string key, int most)
        {
            if (of.ValueKind != JsonValueKind.Object || !of.TryGetProperty(key, out var v)) throw Refuse(PiTemplateError.Missing, key);
            if (v.ValueKind != JsonValueKind.Array) throw Refuse(PiTemplateError.BadValue, key, Short(v));
            if (v.GetArrayLength() > most) throw Refuse(PiTemplateError.TooLong);
            return v.EnumerateArray();
        }

        private static double Number(JsonElement of, string key, double least, double most)
            => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(key, out var v) ? AsNumber(v, key, least, most) : throw Refuse(PiTemplateError.Missing, key);

        private static double AsNumber(JsonElement v, string key, double least, double most, bool whole = false)
            => v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && n >= least && n <= most && (!whole || Math.Abs(n - Math.Round(n)) < 1e-9)
                ? n : throw Refuse(PiTemplateError.BadValue, key, Short(v));

        private static int Whole(JsonElement of, string key, int least, int most)
            => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(key, out var v) ? (int)AsNumber(v, key, least, most, whole: true) : throw Refuse(PiTemplateError.Missing, key);

        private static string Short(JsonElement v) => v.GetRawText() is { Length: > 30 } all ? all[..30] + "…" : v.GetRawText();
    }

    /// <summary>A name the game reads back as it is, on one line.</summary>
    public static string CleanName(string name)
    {
        var clean = new StringBuilder();
        foreach (var c in name.Trim()) clean.Append(char.IsControl(c) ? ' ' : c switch { '"' => '\'', '\\' => '/', _ => c });
        return clean.Length > MaxName ? clean.ToString(0, char.IsHighSurrogate(clean[MaxName - 1]) ? MaxName - 1 : MaxName).TrimEnd() : clean.ToString();
    }

    private static readonly JsonSerializerOptions s_plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Write(PiTemplate t)
    {
        static string N(double n) => Math.Round(n, 5).ToString("0.0####", CultureInfo.InvariantCulture);
        static string I(long? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "null";
        var links  = t.Links.Select(l => $"{{\"D\": {I(l.B + 1)}, \"Lv\": {I(l.Level)}, \"S\": {I(l.A + 1)}}}");
        var pins   = t.Pins.Select(p => $"{{\"H\": {I(p.Heads)}, \"La\": {N(p.Latitude)}, \"Lo\": {N(p.Longitude)}, \"S\": {I(p.ProductTypeId)}, \"T\": {I(p.TypeId)}}}");
        var routes = t.Routes.Select(r => $"{{\"P\": [{string.Join(", ", r.Path.Select(i => I(i + 1)))}], \"Q\": {I(r.Quantity)}, \"T\": {I(r.TypeId)}}}");
        return $"{{\"CmdCtrLv\": {I(t.CommandCenterLevel)}, \"Cmt\": {JsonSerializer.Serialize(CleanName(t.Name), s_plain)}, \"Diam\": {N(t.DiameterKm)}, "
             + $"\"L\": [{string.Join(", ", links)}], \"P\": [{string.Join(", ", pins)}], \"Pln\": {I(t.PlanetTypeId)}, \"R\": [{string.Join(", ", routes)}]}}";
    }
}
