using EveConsole.Services.Pi;

namespace EveConsole.Tools.PiEngineCheck;

// ── A plan across characters ─────────────────────────────────────────────────

internal static partial class TemplateChecks
{
    private static void Plans(Action<string, bool, string> check, PiStaticData sd, PiTemplateFigures.Setting on)
    {
        void Is<T>(string what, T want, T got) => check("plan: " + what, EqualityComparer<T>.Default.Equals(want, got), $"wanted {want}, got {got}");
        void Close(string what, double want, double got, double share = 1e-6) => check("plan: " + what, Math.Abs(want - got) <= Math.Abs(want) * share + 1e-9, $"wanted {want}, got {got}");

        // The library: a factory planet of 960 mechanical parts a day from 7,680 of each input, and two extractor
        // planets whose eight plants make 7,680 a day of one of them.
        var given = PiTemplateAssumptions.Default;
        PiLibraryTemplate Kept(int id, PiTemplate t, double units = 600) => new(id, t.Rerouted(sd, given with { UnitsPerHeadHour = units }), given with { UnitsPerHeadHour = units }, true, s_at);
        var factory  = Kept(1, Star("Parts", [.. Enumerable.Repeat((Advanced, (int?)Mechanical, 0), 8)]));
        var reactive = Kept(2, Star("Reactive", [(Ecu, BaseMetals, 10), .. Enumerable.Repeat((Basic, (int?)ReactiveMetals, 0), 8)]), 6_000);
        var precious = Kept(3, Star("Precious", [(Ecu, Noble, 10), .. Enumerable.Repeat((Basic, (int?)Precious, 0), 8)]), 6_000);
        PiLibraryTemplate[] all = [factory, reactive, precious];

        var barren    = sd.PlanetTypes[Barren];
        var home      = new PiFinderSystem(1, "Home", 0.5, 1, "R", 0, [new(11, "Home I", Barren, barren, 3_000_000), new(12, "Home II", Barren, barren, 2_500_000), new(13, "Home III", Gas, sd.PlanetTypes[Gas], 20_000_000)]);
        var next      = new PiFinderSystem(2, "Next", 0.4, 1, "R", 1, [new(21, "Next I", Barren, barren, 3_000_000), new(22, "Next II", Temperate, sd.PlanetTypes[Temperate], 3_000_000)]);
        PiFinderSystem[] area = [home, next];
        PiPlanPilot Pilot(int id, int free, int level, params (int, int)[] has) => new(id, $"Pilot {id}", free, level, has);
        PiPlan Plan(double parts, bool inputs, double days, IReadOnlyList<PiPlanPilot> pilots, IReadOnlyList<PiLibraryTemplate>? library = null,
                    IReadOnlyList<PiFinderSystem>? where = null, Dictionary<int, double>? made = null, int of = Mechanical)
            => PiPlanner.Plan(new Dictionary<int, double> { [of] = parts }, made ?? [], pilots, where ?? area, library ?? all, new PiPlanOptions(days, inputs), on);
        string Show(PiPlan p) => string.Join(" | ", p.Colonies.Select(c => $"{c.Pilot.CharacterId}:{c.Planet.PlanetId} {c.Template.Template.Name} L{c.Layout.CommandCenterLevel} {c.Use:P0}"))
            + $" ; missing {string.Join(' ', p.Wanted.Concat(p.Inputs).Select(n => $"{n.TypeId}:{n.Missing:0} {n.Why}"))}";
        // What no plan may ever do.
        void Holds(string what, PiPlan p, IReadOnlyList<PiPlanPilot> pilots)
        {
            var wrong = new List<string>();
            foreach (var g in p.Colonies.GroupBy(c => c.Pilot.CharacterId))
            {
                var pilot = pilots.Single(x => x.CharacterId == g.Key);
                if (g.Count() > pilot.FreeSlots) wrong.Add($"{pilot.Name}: {g.Count()} of {pilot.FreeSlots}");
                if (g.Any(c => c.Layout.CommandCenterLevel > pilot.MaxLevel)) wrong.Add($"{pilot.Name}: level");
                if (g.Select(c => c.Planet.PlanetId).Concat(pilot.Colonies.Select(c => c.PlanetId)).GroupBy(x => x).Any(x => x.Count() > 1)) wrong.Add($"{pilot.Name}: two on one planet");
            }
            foreach (var c in p.Colonies)
            {
                var use = PiCapacity.For(c.Layout.Layout(sd, given, s_at), sd, c.Planet.Radius)!;
                if (use.CpuShare > 1 || use.PowerShare > 1) wrong.Add($"{c.Template.Template.Name} does not fit at level {c.Layout.CommandCenterLevel}");
                if (c.Layout.PlanetTypeId != c.Planet.PlanetTypeId || c.Layout.DiameterKm != c.Planet.Radius * 2 / 1000) wrong.Add("not for its planet");
                if (PiTemplateCheck.For(c.Layout, sd, null, given).Any(x => x.Kind is PiTemplateProblemKind.NotInGround or PiTemplateProblemKind.NotOnPlanet)) wrong.Add("cannot stand there");
                if (c.Use is <= 0 or > 1 + 1e-9) wrong.Add($"runs {c.Use}");
            }
            check($"plan: {what}: within slots, skills and planets", wrong.Count == 0, string.Join("; ", wrong));
        }

        // One who can do it all: the factory, and what it takes from a planet each.
        PiPlanPilot[] one = [Pilot(1, 6, 5)];
        var p1 = Plan(960, inputs: true, 1, one);
        Holds("a whole chain", p1, one);
        Is("a whole chain is three colonies", 3, p1.Colonies.Count);
        Is("nothing is missing", "", string.Join(' ', p1.Wanted.Concat(p1.Inputs).Where(n => n.Missing > n.PerDay * 0.01).Select(n => $"{n.TypeId}:{n.Missing}")));
        Close("it makes what is wanted", 960, p1.Wanted.Single().Planned);
        Is("three slots are left", 3, p1.SlotsLeft);
        check("plan: each on another planet, near home first", p1.Colonies.Select(c => c.Planet.PlanetId).Distinct().Count() == 3 && p1.Colonies.Count(c => c.System == home) == 3 - p1.Colonies.Count(c => c.System == next), Show(p1));

        // Only the product: its input is bought.
        var p2 = Plan(960, inputs: false, 1, one);
        Is("without its inputs it is one", 1, p2.Colonies.Count);
        Is("and both inputs are to be brought in", 2, p2.Inputs.Count(n => Math.Abs(n.Missing - 7_680) < 1 && n.Why == PiPlanShort.None));

        // Half of it wanted: half the input. More than one makes: another.
        var p3 = Plan(480, inputs: false, 1, one);
        Close("half is wanted: it runs half the time", 0.5, p3.Colonies.Single().Use);
        Close("and takes half the input", 3_840, p3.Inputs[0].PerDay);
        var p4 = Plan(2_400, inputs: false, 1, one);
        Is("two and a half times as much is three", 3, p4.Colonies.Count);
        Close("which make just that", 2_400, p4.Wanted.Single().Planned);
        Holds("three factories", p4, one);

        // Seldom logged in: a launchpad of input lasts 3.4 days of ten.
        var p5 = Plan(960, inputs: false, 10, one);
        check("plan: seldom visited, each stands still for a time, and it takes more of them", p5.Colonies.Count == 3 && p5.Colonies.Count(c => c.StopsEarly) == 2 && p5.Colonies[0].Use is > 0.3 and < 0.4, Show(p5));

        // Skills: the factory takes level 2, for its CPU; the extractor planets level 4, for their powergrid.
        PiPlanPilot[] weak = [Pilot(1, 3, 0), Pilot(2, 3, 2)];
        var p6 = Plan(960, inputs: true, 1, weak);
        Holds("low skills", p6, weak);
        Is("the factory goes to who can hold it", "2", string.Join(' ', p6.Colonies.Select(c => c.Pilot.CharacterId)));
        Is("and nobody can hold the rest", true, p6.Inputs.All(n => n.Why == PiPlanShort.Skills));

        // Slots, and those there are: one each, and a planet each has already.
        PiPlanPilot[] few = [Pilot(1, 1, 5, (11, 1), (12, 1)), Pilot(2, 1, 5), Pilot(3, 0, 5)];
        var p7 = Plan(960, inputs: true, 1, few);
        Holds("few slots", p7, few);
        Is("both slots are used", 2, p7.Colonies.Count);
        Is("and the last input is short of one", PiPlanShort.NoSlots, p7.Inputs.Single(n => n.Missing > 100).Why);

        // Why something is not planned.
        Is("nothing in the library makes it", PiPlanShort.NoTemplate, Plan(10, true, 1, one, of: Broadcast).Wanted.Single().Why);
        var gasOnly = new PiFinderSystem(3, "Gas", 0, 1, "R", 0, [new(31, "Gas I", Gas, sd.PlanetTypes[Gas], 9_000_000)]);
        Is("no planet has it in the ground", PiPlanShort.NoPlanet, Plan(100, true, 1, one, where: [gasOnly], of: Precious).Wanted.Single().Why);
        Is("a factory stands on a gas planet too", 1, Plan(100, false, 1, one, where: [gasOnly]).Colonies.Count);
        Is("nobody does PI", PiPlanShort.NoSlots, Plan(100, true, 1, []).Wanted.Single().Why);
        Is("nothing wanted, nothing planned", 0, Plan(0, true, 1, one).Colonies.Count);

        // What there is already counts, for what is wanted first and then for the factories.
        var p8 = Plan(960, true, 1, one, made: new() { [Mechanical] = 480, [Precious] = 20_000 });
        Close("half is made already", 480, p8.Wanted.Single().FromColonies);
        Close("so the other half is planned", 480, p8.Wanted.Single().Planned);
        Is("and precious metals come from the colonies there are", true, p8.Colonies.Count == 2 && p8.Colonies.All(c => c.Template.Id != 3) && p8.Inputs.Single(n => n.TypeId == Precious) is { Missing: 0, FromColonies: 3_840 });

        // An input that is wanted for itself too: enough for both.
        var p9 = PiPlanner.Plan(new Dictionary<int, double> { [Mechanical] = 960, [ReactiveMetals] = 5_000 }, new Dictionary<int, double>(), one, area, all, new PiPlanOptions(1, true), on);
        Is("reactive metals for the factory and for themselves", 2, p9.Colonies.Count(c => c.Template.Id == 2));
        Holds("both", p9, one);

        // The factory was put where the raw material is, or with the one who has the skills: it gives way.
        var gas   = home.Planets[2];
        var tight = new PiFinderSystem(4, "Tight", 0, 1, "R", 0, [home.Planets[0], gas]);
        PiPlanPilot[] alone = [Pilot(1, 2, 5)];
        var p10 = PiPlanner.Plan(new Dictionary<int, double> { [Mechanical] = 960 }, new Dictionary<int, double> { [ReactiveMetals] = 20_000 }, alone, [tight], all, new PiPlanOptions(1, true), on);
        Holds("a tight system", p10, alone);
        check("plan: the factory makes room on the only planet with the raw material", p10.Colonies.Count == 2 && p10.Colonies.Single(c => c.Template.Id == 1).Planet == gas && p10.Colonies.Single(c => c.Template.Id == 3).Planet.PlanetId == 11, Show(p10));
        PiPlanPilot[] mixed = [Pilot(1, 1, 5, (99, 1)), Pilot(2, 1, 2)];
        PiFinderSystem[] own = [new(5, "Near", 0, 1, "R", 0, [home.Planets[0]]), new(6, "Far", 0, 1, "R", 1, [new(61, "Far I", Gas, sd.PlanetTypes[Gas], 20_000_000)])];
        var p11 = PiPlanner.Plan(new Dictionary<int, double> { [Mechanical] = 960 }, new Dictionary<int, double> { [ReactiveMetals] = 20_000 }, mixed, own, all, new PiPlanOptions(1, true), on);
        Holds("one of them skilled", p11, mixed);
        check("plan: the skilled one extracts, the other makes", p11.Colonies.Count == 2 && p11.Colonies.Single(c => c.Template.Id == 3).Pilot.CharacterId == 1 && p11.Colonies.Single(c => c.Template.Id == 1).Pilot.CharacterId == 2, Show(p11));

        // Many of everything: it ends, and holds.
        var crowd = Enumerable.Range(1, 40).Select(i => Pilot(i, 1 + i % 6, i % 6)).ToList();
        var wide  = Enumerable.Range(1, 60).Select(i => new PiFinderSystem(i, $"S{i}", 0, 1, "R", i, [.. sd.PlanetTypes.Select((t, n) => new PiFinderPlanet(i * 100 + n, $"S{i} {n}", t.Key, t.Value, 2_000_000 + n * 1_500_000))])).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var big   = Plan(1e6, true, 3, crowd, where: wide);
        Holds("a crowd", big, crowd);
        check("plan: a crowd in a moment", clock.Elapsed.TotalSeconds < 5, $"{clock.Elapsed.TotalSeconds:0.0} s for {big.Colonies.Count} colonies");
    }
}
