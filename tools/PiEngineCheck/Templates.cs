using System.Globalization;
using EveConsole.Services.Pi;

namespace EveConsole.Tools.PiEngineCheck;

// ── Colony templates ──────────────────────────────────────────────────────────────────────────
//
// Here with the game's own figures, not invented ones: a template names real structures and items, and
// whether one fits a command center can only be told against what they really take. From the SDE,
// read 2026-12-29.
//
// The templates themselves are made here. The way they are written was worked out from many that the game
// had saved, none of which is in this repository; `--templates <folder>` reads a folder of real ones and
// says what it makes of each.

internal static partial class TemplateChecks
{
    private const string Pins =
        "2254:1027:500:11:0:0:0:0 2256:1030:10000:11:3600:700:0:0 2257:1029:12000:12:500:700:0:0 2469:1028:0:2015:200:800:0:0 2470:1028:0:2015:500:700:0:0 2471:1028:0:2063:200:800:0:0 2472:1028:0:2063:500:700:0:0 2473:1028:0:2016:200:800:0:0 2474:1028:0:2016:500:700:0:0 2475:1028:0:2016:1100:400:0:0 2480:1028:0:11:500:700:0:0 2481:1028:0:11:200:800:0:0 2482:1028:0:11:1100:400:0:0 2483:1028:0:2017:200:800:0:0 2484:1028:0:2017:500:700:0:0 2485:1028:0:2014:500:700:0:0 2490:1028:0:2014:200:800:0:0 2491:1028:0:12:500:700:0:0 2492:1028:0:13:200:800:0:0 2493:1028:0:12:200:800:0:0 2494:1028:0:13:500:700:0:0 2524:1027:500:2016:0:0:0:0 2535:1029:12000:2014:500:700:0:0 2536:1029:12000:13:500:700:0:0 2541:1029:12000:2016:500:700:0:0 2542:1030:10000:2014:3600:700:0:0 2543:1030:10000:13:3600:700:0:0 2544:1030:10000:2016:3600:700:0:0 2552:1030:10000:12:3600:700:0:0 2555:1030:10000:2015:3600:700:0:0 2556:1030:10000:2063:3600:700:0:0 2557:1030:10000:2017:3600:700:0:0 2558:1029:12000:2015:500:700:0:0 2560:1029:12000:2063:500:700:0:0 2561:1029:12000:2017:500:700:0:0 2562:1029:12000:11:500:700:0:0 2848:1063:0:2016:400:2600:110:550 3060:1063:0:13:400:2600:110:550 3061:1063:0:12:400:2600:110:550 3062:1063:0:2015:400:2600:110:550 3063:1063:0:2014:400:2600:110:550 3064:1063:0:2063:400:2600:110:550 3067:1063:0:2017:400:2600:110:550 3068:1063:0:11:400:2600:110:550";
    private const string P0 = "2073 2267 2268 2270 2272 2286 2287 2288 2305 2306 2307 2308 2309 2310 2311";
    private const string P1 = "2389 2390 2392 2393 2395 2396 2397 2398 2399 2400 2401 3645 3683 3779 9828";
    private const string P2 = "44 2312 2317 2319 2321 2327 2328 2329 2463 3689 3691 3693 3695 3697 3725 3775 3828 9830 9832 9836 9838 9840 9842 15317";
    private const string P3 = "2344 2345 2346 2348 2349 2351 2352 2354 2358 2360 2361 2366 2367 9834 9846 9848 12836 17136 17392 17898 28974";
    private const string P4 = "2867 2868 2869 2870 2871 2872 2875 2876";
    private const string Recipes =
        "65:3600:-2389*40,-3645*40,+9838*5 66:3600:-2390*40,-3645*40,+9832*5 67:3600:-2389*40,-2390*40,+9830*5 68:3600:-2390*40,-3683*40,+3691*5 69:3600:+2317*5,-2392*40,-3683*40 70:3600:-2392*40,+3697*5,-9828*40 71:3600:-2389*40,-2401*40,+9840*5 72:3600:+2328*5,-2398*40,-3645*40 73:3600:-2398*40,-2399*40,+3689*5 74:3600:-2398*40,-2400*40,+3828*5 75:3600:+44*5,-2399*40,-2400*40 76:3600:-2400*40,-2401*40,+9836*5 77:3600:-2401*40,-9828*40,+9842*5 78:3600:-2393*40,-2398*40,+2463*5 79:3600:+2329*5,-2396*40,-2399*40 80:3600:+2327*5,-2397*40,-9828*40 81:3600:-2393*40,+3775*5,-3779*40 82:3600:-2393*40,-2395*40,+3693*5 83:3600:-2395*40,-3779*40,+15317*5 84:3600:-2395*40,-2396*40,+3725*5 85:3600:-2396*40,-2397*40,+3695*5 86:3600:+2319*5,-2393*40,-3645*40 87:3600:+2312*5,-3683*40,-3779*40 88:3600:+2321*5,-2392*40,-2397*40 89:3600:-3691*10,-9838*10,+17136*3 90:3600:-2317*10,+2344*3,-9832*10 91:3600:+2345*3,-3697*10,-9830*10 92:3600:-2312*10,-2319*10,+2346*3 94:3600:-2321*10,-9840*10,+17898*3 95:3600:-2317*10,-2329*10,+2348*3,-9838*10 96:3600:-2328*10,+2349*3,-9832*10,-9836*10 97:3600:-3689*10,-9836*10,+9848*3 98:3600:+2351*3,-3828*10,-9842*10 99:3600:-44*10,-2327*10,+2352*3 100:3600:-2328*10,+9834*3,-9840*10 102:3600:-2329*10,+2354*3,-3697*10 103:3600:-2312*10,-3689*10,-9842*10,+9846*3 104:3600:+2358*3,-2463*10,-3725*10,-3828*10 105:3600:-3725*10,-3775*10,+28974*3 106:3600:+2360*3,-3693*10,-3695*10 107:3600:-2321*10,+2361*3,-15317*10 108:3600:-2329*10,-2463*10,+12836*3 109:3600:-2312*10,-2327*10,+17392*3 110:3600:+2366*3,-3695*10,-3775*10,-9840*10 111:3600:-2319*10,+2367*3,-3691*10,-3693*10 112:3600:-2344*6,-2393*40,+2870*1,-9848*6 113:3600:-2351*6,+2875*1,-3645*40,-28974*6 114:3600:-2360*6,-2398*40,+2869*1,-17136*6 115:3600:-2345*6,-2352*6,-2361*6,+2872*1 116:3600:-2346*6,+2871*1,-9834*6,-12836*6 117:3600:-2354*6,+2867*1,-17392*6,-17898*6 118:3600:-2348*6,-2366*6,+2868*1,-9846*6 119:3600:-2349*6,-2358*6,-2367*6,+2876*1 121:1800:-2268*3000,+3645*20 122:1800:-2308*3000,+2389*20 123:1800:-2309*3000,+2390*20 124:1800:-2310*3000,+3683*20 125:1800:-2311*3000,+2392*20 126:1800:-2267*3000,+2398*20 127:1800:-2270*3000,+2399*20 128:1800:-2272*3000,+2400*20 129:1800:-2306*3000,+2401*20 130:1800:-2307*3000,+9828*20 131:1800:-2073*3000,+2393*20 132:1800:-2286*3000,+3779*20 133:1800:-2287*3000,+2395*20 134:1800:-2288*3000,+2396*20 135:1800:-2305*3000,+2397*20";
    private const string Ground =
        "11:temperate:2073,2268,2287,2288,2305 12:ice:2073,2268,2272,2286,2310 13:gas:2267,2268,2309,2310,2311 2014:oceanic:2073,2268,2286,2287,2288 2015:lava:2267,2272,2306,2307,2308 2016:barren:2073,2267,2268,2270,2288 2017:storm:2267,2268,2308,2309,2310 2063:plasma:2267,2270,2272,2306,2308";

    // Barren, and what stands on it.
    public const int Barren = 2016, Temperate = 11, Gas = 13;
    private const int Pad = 2544, Store = 2541, Basic = 2473, Advanced = 2474, HighTech = 2475, Ecu = 2848;
    private const int BaseMetals = 2267, ReactiveMetals = 2398, Noble = 2270, Precious = 2399, Mechanical = 3689, Broadcast = 2867;

    public static PiStaticData Data()
    {
        static int I(string s) => int.Parse(s, CultureInfo.InvariantCulture);
        static IEnumerable<string[]> Rows(string text) => text.Split(' ').Select(x => x.Split(':'));
        var schematics = Rows(Recipes).Select(r =>
        {
            var parts = r[2].Split(',').Select(p => (In: p[0] == '-', Type: I(p[1..p.IndexOf('*')]), Count: I(p[(p.IndexOf('*') + 1)..]))).ToList();
            var made  = parts.Single(p => !p.In);
            return new PiSchematic(I(r[0]), r[0], I(r[1]), [.. parts.Where(p => p.In).Select(p => new PiSchematicInput(p.Type, p.Count))], made.Type, made.Count);
        }).ToDictionary(s => s.SchematicId);
        var goods = new[] { (P0, PiTier.P0), (P1, PiTier.P1), (P2, PiTier.P2), (P3, PiTier.P3), (P4, PiTier.P4) }
            .SelectMany(t => t.Item1.Split(' ').Select(x => new PiCommodity(I(x), t.Item2, PiTiers.FallbackVolume(t.Item2)))).ToDictionary(c => c.TypeId);
        // The three plants of a planet are told apart by what they take, as each planet's are the same.
        static PiProcessorTier Tier(int group, int cpu) => group != PiGroups.Processor ? PiProcessorTier.None
            : cpu switch { 200 => PiProcessorTier.Basic, 500 => PiProcessorTier.Advanced, _ => PiProcessorTier.HighTech };
        return new PiStaticData
        {
            Schematics  = schematics,
            Commodities = goods,
            PlanetTypes = Rows(Ground).ToDictionary(r => I(r[0]), r => r[1]),
            ResourcesByPlanetType = Rows(Ground).ToDictionary(r => r[1], r => (IReadOnlyList<int>)[.. r[2].Split(',').Select(I)]),
            PinTypes = Rows(Pins).Select(r => new PiPinType(I(r[0]), PiGroups.KindOf(I(r[1])), I(r[2]), Tier(I(r[1]), I(r[4])))
            {
                PlanetTypeId = I(r[3]), Cpu = I(r[4]), Power = I(r[5]), HeadCpu = I(r[6]), HeadPower = I(r[7]),
            }).ToDictionary(p => p.TypeId),
        };
    }

    private static readonly DateTimeOffset s_at = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A launchpad in the middle, linked to everything, on a planet of 6,000 km across.</summary>
    private static PiTemplate Star(string name, params (int Type, int? Makes, int Heads)[] round)
    {
        var t = new PiTemplate { Name = name, PlanetTypeId = Barren, DiameterKm = 6_000, CommandCenterLevel = 5, Pins = [new(Pad, 1.2, 3)] };
        for (var i = 0; i < round.Length; i++)
        {
            var angle = 2 * Math.PI * i / round.Length;
            t = t.Add(new(round[i].Type, 1.2 + 0.012 * Math.Cos(angle), 3 + 0.012 * Math.Sin(angle), round[i].Makes, round[i].Heads), linkedTo: 0);
        }
        return t;
    }

    public static void Run(Action<string, bool, string> check)
    {
        void Is<T>(string what, T want, T got) => check("template: " + what, EqualityComparer<T>.Default.Equals(want, got), $"wanted {want}, got {got}");
        void Close(string what, double want, double got, double share) => check("template: " + what, Math.Abs(want - got) <= Math.Abs(want) * share, $"wanted {want}, got {got}");
        var sd    = Data();
        var given = PiTemplateAssumptions.Default;
        var on    = new PiTemplateFigures.Setting(sd, sd.Commodities.Values.ToDictionary(c => c.TypeId, c => 100.0 * Math.Pow(20, (int)c.Tier)),
                                                  new PiChargeRate(0.10, PiChargeKind.CustomsOffice), s_at);

        // ── Written and read back ──
        var factory = Star("Mechanical \"Parts\" \\ Ünïcode 部品", [.. Enumerable.Repeat((Advanced, (int?)Mechanical, 0), 8)]).Rerouted(sd, given);
        var text    = PiTemplateText.Write(factory);
        check("template: the diameter has a decimal point, as the game wants it", text.Contains("\"Diam\": 6000.0,"), text[..120]);
        check("template: the name has nothing the game cannot read back", text.Contains("\"Cmt\": \"Mechanical 'Parts' / Ünïcode 部品\""), text[..120]);
        check("template: numbers are written the same in any language", !text.Contains("1,2") && text.Contains("\"La\": 1.2,"), "");
        var back = PiTemplateText.Read(text, sd);
        Is("written and read again it is the same text", text, PiTemplateText.Write(back));
        Is("and has every structure", 9, back.Pins.Count);
        Is("link", 8, back.Links.Count);
        Is("and route: two in and one out for each factory", 24, back.Routes.Count);
        Is("read with nothing known yet", 9, PiTemplateText.Read(text, new PiStaticData()).Pins.Count);
        Is("read with a mark at its start and room round it", 9, PiTemplateText.Read("\uFEFF \n" + text + "\n", sd).Pins.Count);

        // What the game writes, by hand: structures counted from 1, an item where a schematic would be guessed.
        const string byHand = """{"CmdCtrLv": 4, "Cmt": "x", "Diam": 5820.0, "L": [{"D": 2, "Lv": 1, "S": 1}, {"D": 3, "Lv": 0, "S": 2}], "P": [{"H": 10, "La": 1.1, "Lo": 6.5, "S": 2267, "T": 2848}, {"H": 0, "La": 1.11, "Lo": 0.2, "S": null, "T": 2552}, {"H": 0, "La": 1.12, "Lo": 0.2, "S": 2398, "T": 2473}], "Pln": 2016, "R": [{"P": [1, 2], "Q": 65304, "T": 2267}, {"P": [2, 3], "Q": 3000.0, "T": 2267}, {"P": [3, 2], "Q": 20, "T": 2398}]}""";
        var hand = PiTemplateText.Read(byHand, sd);
        Is("another planet's launchpad becomes this planet's", Pad, hand.Pins[1].TypeId);
        Is("a route goes where it says", (0, 1), (hand.Routes[0].From, hand.Routes[0].To));
        Is("a link keeps its level", 1, hand.Links[0].Level);
        Close("a longitude goes round", 6.5 - 2 * Math.PI, hand.Pins[0].Longitude, 1e-9);

        // ── Refused ──
        void Refused(string what, PiTemplateError want, string bad)
        {
            try { PiTemplateText.Read(bad, sd); check("template refused: " + what, false, "it was read"); }
            catch (PiTemplateException ex) { check("template refused: " + what, ex.Error == want && ex.Message.Length > 20 && !ex.Message.Contains("{0}"), $"{ex.Error}: {ex.Message}"); }
        }
        Refused("nothing", PiTemplateError.NotATemplate, "");
        Refused("a letter", PiTemplateError.NotATemplate, "Hello, is this still for sale?");
        Refused("a list", PiTemplateError.NotATemplate, "[1, 2]");
        Refused("half of one", PiTemplateError.NotATemplate, byHand[..200]);
        Refused("nested without end", PiTemplateError.NotATemplate, new string('[', 5_000));
        Refused("other JSON", PiTemplateError.Missing, """{"name": "x"}""");
        Refused("a megabyte", PiTemplateError.TooLong, new string(' ', 1_000_001));
        Refused("too many structures", PiTemplateError.TooLong, $$"""{"Pln": 2016, "CmdCtrLv": 5, "Diam": 1.0, "L": [], "R": [], "P": [{{string.Join(",", Enumerable.Repeat("1", 201))}}]}""");
        void Swap(string what, PiTemplateError want, string old, string now)
        {
            if (!byHand.Contains(old)) throw new InvalidOperationException(old);
            Refused(what, want, byHand.Replace(old, now));
        }
        Swap("a planet nobody can land on", PiTemplateError.UnknownPlanet, "\"Pln\": 2016", "\"Pln\": 30889");
        Swap("a ship for a structure", PiTemplateError.UnknownStructure, "\"T\": 2848", "\"T\": 587");
        Swap("a command center among the structures", PiTemplateError.UnknownStructure, "\"T\": 2848", "\"T\": 2524");
        Swap("a ship to make", PiTemplateError.UnknownItem, "\"S\": 2398", "\"S\": 587");
        Swap("a ship on a route", PiTemplateError.UnknownItem, "\"Q\": 20, \"T\": 2398", "\"Q\": 20, \"T\": 587");
        Swap("a route to nowhere", PiTemplateError.NoSuchStructure, "\"P\": [3, 2]", "\"P\": [4, 2]");
        Swap("a link from before the first", PiTemplateError.NoSuchStructure, "\"D\": 2, \"Lv\": 1, \"S\": 1", "\"D\": 2, \"Lv\": 1, \"S\": 0");
        Swap("a route of one structure", PiTemplateError.BadValue, "\"P\": [3, 2]", "\"P\": [3]");
        Swap("half a head", PiTemplateError.BadValue, "\"H\": 10", "\"H\": 2.5");
        Swap("eleven heads", PiTemplateError.BadValue, "\"H\": 10", "\"H\": 11");
        Swap("a sixth level", PiTemplateError.BadValue, "\"CmdCtrLv\": 4", "\"CmdCtrLv\": 6");
        Swap("words for numbers", PiTemplateError.BadValue, "\"La\": 1.1,", "\"La\": \"north\",");
        Swap("a number too large to be one", PiTemplateError.BadValue, "\"La\": 1.1,", "\"La\": 1e999,");
        Swap("no latitude", PiTemplateError.Missing, "\"La\": 1.1, ", "");
        Swap("no level", PiTemplateError.Missing, "\"CmdCtrLv\": 4, ", "");

        // ── A colony as a template ──
        PiLayoutPin Real(long id, int type, double lon, int? schematic = null, PiLayoutExtractor? x = null)
            => new() { PinId = id, TypeId = type, Latitude = 1.3, Longitude = lon, SchematicId = schematic, Extractor = x };
        var colony = new PiColonyLayout
        {
            PlanetType = "barren", UpgradeLevel = 4, LastUpdate = s_at,
            Pins   = [Real(900, 2524, 2.0), Real(901, Ecu, 2.01, x: new(BaseMetals, 7200, 4535, 8)), Real(902, Store, 2.02), Real(903, Basic, 2.03, 126), Real(904, Pad, 2.04), Real(905, Store, 2.05)],
            Links  = [new(900, 904, 0), new(901, 902, 1), new(902, 903, 0), new(903, 904, 0), new(902, 905, 0), new(905, 904, 0)],
            Routes = [new(1, 901, 902, BaseMetals, 65304), new(2, 902, 903, BaseMetals, 3000),
                      new(3, 903, 904, ReactiveMetals, 20) { Waypoints = [902, 905] }, new(4, 900, 904, ReactiveMetals, 20)],
        };
        var copy = PiTemplates.From(colony, sd, 3_480_000, "Copy");
        Is("the command center stays out of it", 5, copy.Pins.Count);
        Is("with the link to it", 5, copy.Links.Count);
        Is("and the route from it", 3, copy.Routes.Count);
        Is("a planet's diameter is twice its radius, in km", 6_960.0, copy.DiameterKm);
        Is("an extractor says what it brings up", (int?)BaseMetals, copy.Pins[0].ProductTypeId);
        Is("and with how many heads", 8, copy.Pins[0].Heads);
        Is("a factory says what it makes, not by which schematic", (int?)ReactiveMetals, copy.Pins[2].ProductTypeId);
        Is("a route goes the way the game sent it, not the shortest", "2,1,4,3", string.Join(',', copy.Routes[2].Path));
        Is("the level is the colony's", 4, copy.CommandCenterLevel);
        Is("copied and read back it is the same", PiTemplateText.Write(copy), PiTemplateText.Write(PiTemplateText.Read(PiTemplateText.Write(copy), sd)));
        // The same colony twice over: as it stands, and through a template. The command center holds nothing in either.
        var asBuilt = PiCapacity.For(colony, sd, 3_480_000)!;
        var asCopy  = PiCapacity.For(copy.Layout(sd, given, s_at), sd, copy.RadiusMetres)!;
        var toCenter = PiCapacity.For(new PiColonyLayout { UpgradeLevel = 4, Pins = colony.Pins, Links = [new(900, 904, 0)] }, sd, 3_480_000)!.CpuUsed
                     - PiCapacity.For(new PiColonyLayout { UpgradeLevel = 4, Pins = colony.Pins }, sd, 3_480_000)!.CpuUsed;
        Close("takes the colony's CPU less the link to the command center", asBuilt.CpuUsed - toCenter, asCopy.CpuUsed, 1e-6);

        // ── Figures: a factory planet by hand ──
        // Eight factories make 5 an hour each: 960 a day, from 40 + 40 an hour each: 7,680 a day of both.
        var f = PiTemplateFigures.For(factory, given, on);
        var made = f.Forecast.Flows.Single(x => x.TypeId == Mechanical);
        Close("eight factories make", 960, made.ExportedPerDay, 1e-9);
        Close("and take in of each", 7_680, f.Forecast.Flows.Single(x => x.TypeId == Precious).ImportedPerDay, 1e-9);
        Is("it is not an estimate", false, f.IsEstimate);
        // 15,360 a day at 0.19 m³ is 2,918.4 m³: a launchpad's 10,000 lasts 3.43 days.
        Close("and one launchpad lasts days", 10_000 / 2_918.4, f.Alone.TotalDays, 0.02);
        Is("when its input is used up", PiAloneUntil.InputRunsOut, f.Until);
        Close("CPU is the structures' and the links'", 3_600 + 8 * 500 + 8 * (15 + 0.2 * 36), f.Capacity!.CpuUsed, 0.001);
        Close("powergrid too", 700 + 8 * 700 + 8 * (10 + 0.15 * 36), f.Capacity.PowerUsed, 0.001);
        Is("nothing is wrong with it", "", string.Join(' ', f.Problems.Select(p => p.Kind)));
        // Market price less input, less a tenth of the base cost out and a twentieth in.
        Close("profit after customs", 960 * 40_000 - 2 * 7_680 * 2_000 - 960 * 720 - 2 * 7_680 * 20, f.Economics.ProfitPerDay, 1e-9);

        // The same with a second launchpad: both hold input, and all that is made goes into the second. Filled
        // to the brim that one would be full after the first cycle. With room for 720 m³ of output a day beside
        // the 2,918.4 of input, 20,000 last five and a half days.
        var two = Star("Two pads", [.. Enumerable.Repeat((Advanced, (int?)Mechanical, 0), 8), (Pad, null, 0)]);
        two = two with
        {
            Routes = [.. Enumerable.Range(1, 8).SelectMany(n => new PiTemplateRoute[]
            {
                new([0, n], ReactiveMetals, 40), new([0, n], Precious, 40), new([9, 0, n], ReactiveMetals, 40), new([9, 0, n], Precious, 40), new([n, 0, 9], Mechanical, 5),
            })],
        };
        var both = PiTemplateFigures.For(two, given, on);
        Close("two launchpads, one of them taking the output, last days", 20_000 / (2_918.4 + 720), both.Alone.TotalDays, 0.03);
        Is("until the input is used up, not until the one is full", PiAloneUntil.InputRunsOut, both.Until);

        // ── Figures: an extractor planet ──
        var mine = Star("Mine", (Ecu, BaseMetals, 10), (Basic, ReactiveMetals, 0), (Store, null, 0)).Rerouted(sd, given);
        var m    = PiTemplateFigures.For(mine, given, on);
        foreach (var hours in (double[])[6, 24, 50, 72, 168, 336])
            foreach (var perHead in (double[])[40, 600, 2_300])
            {
                var g  = new PiTemplateAssumptions(perHead, hours);
                var x  = PiEngine.Program(mine.Layout(sd, g, s_at).Pins[1], sd, s_at);
                Close($"{perHead} a head for {hours} hours comes to that", perHead * 240, x.PerDay, 0.02);
            }
        Is("a day's program has cycles of a quarter of an hour", 900, new PiTemplateAssumptions(1, 25).CycleSeconds);
        Is("two days' of half an hour", 1_800, new PiTemplateAssumptions(1, 48).CycleSeconds);
        Is("two weeks' of four hours", 14_400, new PiTemplateAssumptions(1, 336).CycleSeconds);
        Is("it is an estimate", true, m.IsEstimate);
        Is("and can be left until the extractors stop", (PiAloneUntil.ExtractorsStop, 72.0), (m.Until, Math.Round(m.Alone.TotalHours, 3)));
        // 6,000 an hour feeds one factory that takes 6,000 an hour: 960 a day.
        Close("ten heads feed one factory", 960, m.Forecast.Flows.Single(x => x.TypeId == ReactiveMetals).ExportedPerDay, 0.02);
        var rich = PiTemplateFigures.For(mine, given with { UnitsPerHeadHour = 6_000 }, on);
        Is("on a rich planet the storage fills first", PiAloneUntil.StorageFull, rich.Until);

        // ── What is wrong ──
        string Wrong(PiTemplate t, PiTemplateAssumptions? g = null) => string.Join(' ', PiTemplateFigures.For(t, g ?? given, on).Problems.Select(p => p.Kind).Distinct());
        Is("too much for the command center", "TooMuchCpu TooMuchPower", Wrong(Star("", [.. Enumerable.Repeat((Advanced, (int?)Mechanical, 0), 30)]).Rerouted(sd, given) with { CommandCenterLevel = 3 }));
        Is("too much on one link", "LinkTooSmall", Wrong(Tail(12)));
        Is("more on a better link", "", Wrong(Tail(12) with { Links = [.. Tail(12).Links.Select(l => l with { Level = 1 })] }));
        Is("a factory with nothing to make", "NoRecipe", Wrong(factory with { Pins = [.. factory.Pins, new(Advanced, 1.21, 3)], Links = [.. factory.Links, new(0, 9)] }));
        Is("a factory nothing is brought to", "NoInputRoute", Wrong(factory with { Routes = [.. factory.Routes.Where(r => r.To != 1)] }));
        Is("a factory nothing is taken from", "NoOutputRoute", Wrong(factory with { Routes = [.. factory.Routes.Where(r => r.From != 1)] }));
        Is("an extractor without heads", "NoHeads", Wrong(mine.WithPin(1, mine.Pins[1] with { Heads = 0 })));
        Is("something that is not in the ground", "NotInGround", Wrong(mine.WithPin(1, mine.Pins[1] with { ProductTypeId = 2309 }).Rerouted(sd, given) with { Pins = [mine.Pins[0], mine.Pins[1] with { ProductTypeId = 2309 }], Links = [new(0, 1)], Routes = [new([1, 0], 2309, 1)] }));
        Is("a structure on its own, and so without routes", "NotLinked NoInputRoute NoOutputRoute", Wrong(factory.Unlink(0, 1)));
        Is("no launchpad", "NoLaunchpad", Wrong(new PiTemplate { PlanetTypeId = Barren, DiameterKm = 6_000, CommandCenterLevel = 5,
            Pins = [new(Store, 1.2, 3), new(Advanced, 1.21, 3, Mechanical)], Links = [new(0, 1)] }.Rerouted(sd, given)));
        var chain = new PiTemplate { PlanetTypeId = Barren, DiameterKm = 6_000, CommandCenterLevel = 5, Pins = [new(Pad, 1.2, 3)] };
        for (var i = 1; i <= 7; i++) chain = chain.Add(new(i == 7 ? Advanced : Store, 1.2 + i * 0.01, 3, i == 7 ? Mechanical : null), i - 1);
        Is("a route past more than the game takes", "RouteTooLong", Wrong(chain.Rerouted(sd, given)));
        Is("a high-tech plant on a gas planet", "NotOnPlanet", Wrong(Star("", (HighTech, Broadcast, 0)).OnPlanetType(Gas, sd).Rerouted(sd, given)));

        // ── Changed ──
        var temperate = factory.OnPlanetType(Temperate, sd);
        Is("on another planet type each structure is that planet's", "2256 2480", string.Join(' ', temperate.Pins.Select(p => p.TypeId).Distinct()));
        Is("and it does the same", f.Economics.ProfitPerDay, PiTemplateFigures.For(temperate, given, on).Economics.ProfitPerDay);
        var fewer = factory.Without(1);
        Is("without a structure its routes go too", 21, fewer.Routes.Count);
        Is("and the rest still do what they did", "", Wrong(fewer));
        Is("unlinked, only that link's routes go", 21, factory.Unlink(3, 0).Routes.Count);
        Is("a link there is already is not made twice", 8, factory.Link(0, 3).Links.Count);
        // Raw in, two steps, out: everything made here is used here, and only the last goes to the launchpad.
        var whole = Star("Whole", (Store, null, 0), (Ecu, BaseMetals, 8), (Ecu, Noble, 8), (Basic, ReactiveMetals, 0), (Basic, Precious, 0), (Advanced, Mechanical, 0)).Rerouted(sd, given);
        Is("a whole chain on one planet has nothing wrong", "", Wrong(whole));
        var w = PiTemplateFigures.For(whole, given, on);
        Is("and needs nothing brought", 0, w.Forecast.Imports.Count());
        Is("and makes the last of it, with the raw it cannot use", true, w.Forecast.Exports.Any(x => x.TypeId == Mechanical));

        Edits(check, sd, on);
        Plans(check, sd, on);

        PiTemplate Tail(int factories)
        {
            // Everything beyond one link from the launchpad.
            var t = new PiTemplate { PlanetTypeId = Barren, DiameterKm = 6_000, CommandCenterLevel = 5, Pins = [new(Pad, 1.2, 3)] }.Add(new(Store, 1.21, 3), 0);
            for (var i = 0; i < factories; i++) t = t.Add(new(HighTech, 1.22, 3 + i * 0.001, Broadcast), 1);
            var r = t.Rerouted(sd, given);
            // High-tech goods are large; a hundred cycles' worth on each route stands in for a busier colony.
            return r with { Pins = r.Pins, Routes = [.. r.Routes.Select(x => x with { Quantity = x.Quantity * 2 })] };
        }
    }

    /// <summary>Reads a folder of real templates and says what it makes of each.</summary>
    public static int Folder(string folder)
    {
        var sd = Data();
        var on = new PiTemplateFigures.Setting(sd, sd.Commodities.Values.ToDictionary(c => c.TypeId, c => 100.0 * Math.Pow(20, (int)c.Tier)), new PiChargeRate(0.1, PiChargeKind.CustomsOffice), s_at);
        var refused = 0;
        foreach (var path in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
        {
            try
            {
                var t = PiTemplateText.Read(File.ReadAllText(path), sd);
                var f = PiTemplateFigures.For(t, PiTemplateAssumptions.Default, on);
                var again = PiTemplateText.Read(PiTemplateText.Write(t), sd);
                var same  = PiTemplateText.Write(again) == PiTemplateText.Write(t);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{(same ? "ok " : "DIFFERS")} {Path.GetFileName(path)}: {t.Pins.Count} structures, CPU {f.Capacity!.CpuShare:P0}, powergrid {f.Capacity.PowerShare:P0}, alone {f.Alone.TotalDays:0.0} d ({f.Until}), {string.Join(' ', f.Problems.Select(p => p.Kind).GroupBy(k => k).Select(g => $"{g.Key}x{g.Count()}"))}"));
            }
            catch (PiTemplateException ex) { refused++; Console.WriteLine($"refused {Path.GetFileName(path)}: {ex.Error}: {ex.Message}"); }
        }
        Console.WriteLine($"{refused} refused.");
        return 0;
    }
}
