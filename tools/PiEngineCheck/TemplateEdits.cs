using EveConsole.Services.Pi;

namespace EveConsole.Tools.PiEngineCheck;

// ── The editor's changes to a template ───────────────────────────────────────

internal static partial class TemplateChecks
{
    private static void Edits(Action<string, bool, string> check, PiStaticData sd, PiTemplateFigures.Setting on)
    {
        void Is<T>(string what, T want, T got) => check("template edit: " + what, EqualityComparer<T>.Default.Equals(want, got), $"wanted {want}, got {got}");
        var given = PiTemplateAssumptions.Default;
        string Wrong(PiTemplate t) => string.Join(' ', PiTemplateFigures.For(t, given, on).Problems.Select(p => p.Kind).Distinct());
        // Of every two, or of one and each other.
        double Nearest(PiTemplate t, int? of = null)
        {
            var g = new PiTemplateGround(t.Pins);
            var at = t.Pins.Select(g.Of).ToList();
            return at.SelectMany((a, i) => at.Where((_, j) => of is { } one ? i == one && j != i : j > i).Select(b => Math.Sqrt(Math.Pow(a.East - b.East, 2) + Math.Pow(a.North - b.North, 2)))).Min();
        }
        PiTemplate Change(PiTemplate t, Func<PiTemplate, PiTemplate> how) => t.Changed(how, sd, given);

        // Built up from nothing, as the editor does it, and right at every step it should be.
        var t = PiTemplateEdits.New("New", Barren, sd);
        Is("a new one is a launchpad", Pad, t.Pins.Single().TypeId);
        for (var i = 0; i < 20; i++) t = Change(t, x => x.Build(PiPinKind.Processor, PiProcessorTier.Advanced, 0, sd));
        Is("twenty factories round it", 21, t.Pins.Count);
        check("template edit: none nearer than the game allows", Nearest(t) >= PiTemplateEdits.Apart, $"{Nearest(t)}");
        Is("each linked to it", 20, t.Links.Count(l => l.B == 0));
        for (var i = 1; i <= 20; i++) { var pin = i; t = Change(t, x => x.Making(pin, Mechanical, sd)); }
        Is("and its routes set up as each is told what to make", 60, t.Routes.Count);
        Is("so nothing is wrong but the size of it", "TooMuchPower", Wrong(t with { CommandCenterLevel = 3 }));
        Is("no high-tech plant where the planet has none", t.Pins.Count, t.OnPlanetType(Gas, sd).Build(PiPinKind.Processor, PiProcessorTier.HighTech, 0, sd).Pins.Count);

        // What each can be set to make.
        Is("a basic factory makes what is refined of the raw", 15, PiTemplateEdits.New("", Barren, sd).Build(PiPinKind.Processor, PiProcessorTier.Basic, 0, sd).CanMake(1, sd).Count);
        Is("an advanced one the next two", 24 + 21, t.CanMake(1, sd).Count);
        Is("a high-tech plant the last", 8, PiTemplateEdits.New("", Barren, sd).Build(PiPinKind.Processor, PiProcessorTier.HighTech, 0, sd).CanMake(1, sd).Count);
        Is("an extractor what is in the ground", 5, PiTemplateEdits.New("", Barren, sd).Build(PiPinKind.ExtractorControlUnit, PiProcessorTier.None, 0, sd).CanMake(1, sd).Count);
        Is("a launchpad nothing", 0, t.CanMake(0, sd).Count);

        // Routes laid by hand stay when something else changes.
        var small = Star("Hand", (Advanced, Mechanical, 0), (Store, null, 0), (Advanced, Mechanical, 0)).Rerouted(sd, given);
        var own   = (small with { Routes = [.. small.Routes.Where(r => r.To != 1 || r.TypeId != ReactiveMetals)] }).Route(2, 1, ReactiveMetals, sd, given);
        Is("a route by hand brings a cycle's worth", 40L, own.Routes[^1].Quantity);
        Is("the shortest way", "2,0,1", string.Join(',', own.Routes[^1].Path));
        var grown = Change(own, x => x.Build(PiPinKind.Storage, PiProcessorTier.None, 0, sd));
        Is("and is still there after a change elsewhere", true, grown.Routes.Any(r => r is { From: 2, To: 1 }));
        Is("where routes that were set up are set up again", false, Change(small, x => x.Build(PiPinKind.Storage, PiProcessorTier.None, 0, sd)).Routes.Any(r => r.From == 2));
        Is("the same route is not laid twice", own.Routes.Count, own.Route(2, 1, ReactiveMetals, sd, given).Routes.Count);
        var other = own.Making(1, 9832, sd);
        Is("told to make something else, what it no longer takes stops coming", false, other.Routes.Any(r => r.To == 1 || r.From == 1));
        Is("a launchpad can send what the factories take", true, own.CanSend(0, sd).Contains(Precious));
        Is("to the factories that take it, and to stores", "1,2,3", string.Join(',', own.CanSendTo(0, Precious, sd)));
        Is("a factory only what it makes", Mechanical, own.CanSend(1, sd).Single());
        Is("and only to a store", "0,2", string.Join(',', own.CanSendTo(1, Mechanical, sd)));

        // Moved about.
        var ground = new PiTemplateGround(small.Pins);
        for (var i = 0; i < small.Pins.Count; i++)
        {
            var (e, n) = ground.Of(small.Pins[i]);
            var same = ground.Move(small.Pins[i], e, n);
            check($"template edit: structure {i} put back where it was", Math.Abs(same.Latitude - small.Pins[i].Latitude) < 1e-9 && Math.Abs(same.Longitude - small.Pins[i].Longitude) < 1e-9, $"{same}");
        }
        var (pe, pn) = ground.Of(small.Pins[0]);
        var onTop = small.Moved(1, ground, pe, pn);
        check("template edit: dropped on another it lands beside it", Nearest(onTop, 1) >= PiTemplateEdits.Apart * 0.999 && onTop.Pins[1] != small.Pins[1], $"{Nearest(onTop, 1)}");
        var north = small.Moved(1, ground, pe, pn + 0.1);
        check("template edit: moved north is nearer the pole", north.Pins[1].Latitude < small.Pins[0].Latitude - 0.09, $"{north.Pins[1].Latitude}");
        var east = small.Moved(1, ground, pe + 0.1, pn);
        check("template edit: moved east is further round", east.Pins[1].Longitude > small.Pins[0].Longitude + 0.09, $"{east.Pins[1].Longitude}");
        // Right at the pole, and across where the longitude starts again.
        foreach (var (lat, lon) in new[] { (0.0001, 1.0), (1.2, 0.0001), (3.1415, 2.0) })
        {
            var edge = new PiTemplate { PlanetTypeId = Barren, DiameterKm = 6_000, Pins = [new(Pad, lat, lon)] };
            for (var i = 0; i < 6; i++) edge = edge.Build(PiPinKind.Storage, PiProcessorTier.None, 0, sd);
            check($"template edit: six round one at {lat}, {lon}", edge.Pins.Count == 7 && Nearest(edge) >= PiTemplateEdits.Apart * 0.999 && edge.Pins.All(p => p.Longitude is >= 0 and < 6.2832 && p.Latitude is >= 0 and <= 3.1416), $"{Nearest(edge)}");
        }
    }
}
