namespace EveConsole.Services.Pi;

/// <summary>A character colonies can be planned for.</summary>
/// <param name="Colonies">Where the character has one already: no second one fits on a planet.</param>
public sealed record PiPlanPilot(long CharacterId, string Name, int FreeSlots, int MaxLevel, IReadOnlyList<(int PlanetId, int SystemId)> Colonies);

/// <param name="DaysBetweenVisits">How often the user logs in: a program is as long as that, and what does not last
/// as long stands still for the rest.</param>
/// <param name="MakeInputs">What the planned factories take is planned for as well, before any more of what is wanted.</param>
public sealed record PiPlanOptions(double DaysBetweenVisits, bool MakeInputs)
{
    /// <summary>No program is longer than two weeks.</summary>
    public PiTemplateAssumptions Given(PiLibraryTemplate t) => t.Given with
    {
        ProgramHours = Math.Clamp(DaysBetweenVisits * 24, PiTemplateAssumptions.LeastProgramHours, PiTemplateAssumptions.MostProgramHours),
    };
}

/// <summary>Why a plan makes less of something than is wanted.</summary>
public enum PiPlanShort
{
    None,
    /// <summary>No template of the library makes it.</summary>
    NoTemplate,
    /// <summary>None of the planets looked at can hold a template that does.</summary>
    NoPlanet,
    /// <summary>Those with a slot left cannot upgrade a command center far enough.</summary>
    Skills,
    NoSlots,
}

/// <summary>So much of something a day, and where it comes from.</summary>
/// <param name="FromColonies">From colonies there are already.</param>
/// <param name="Planned">From colonies of the plan.</param>
public sealed record PiPlanNeed(int TypeId, double PerDay, double FromColonies, double Planned, PiPlanShort Why)
{
    public double Missing => Math.Max(0, PerDay - FromColonies - Planned);
}

/// <summary>A colony to set up.</summary>
/// <param name="Layout">The template for this planet: its type, its size, and the command center level it takes there.</param>
/// <param name="Use">How much of the time it runs: less than all of it when an input or its storage does not last from one
/// visit to the next, or when no more is wanted of what it makes.</param>
public sealed record PiPlannedColony(PiPlanPilot Pilot, PiFinderSystem System, PiFinderPlanet Planet, PiLibraryTemplate Template, PiTemplate Layout,
                                     PiTemplateFigures Figures, double Use)
{
    public IEnumerable<(int TypeId, double PerDay)> Makes => Figures.Forecast.Exports.Select(x => (x.TypeId, x.ExportedPerDay * Use));
    public IEnumerable<(int TypeId, double PerDay)> Takes => Figures.Forecast.Imports.Select(x => (x.TypeId, x.ImportedPerDay * Use));
    public double ProfitPerDay => Figures.Economics.ProfitPerDay * Use;

    /// <summary>It stands still before the next visit.</summary>
    public bool StopsEarly { get; init; }
}

public sealed record PiPlan(IReadOnlyList<PiPlannedColony> Colonies, IReadOnlyList<PiPlanNeed> Wanted, IReadOnlyList<PiPlanNeed> Inputs, int FreeSlots)
{
    public double ProfitPerDay => Colonies.Sum(c => c.ProfitPerDay);
    public int    SlotsLeft    => FreeSlots - Colonies.Count;
}

/// <summary>
/// Fills free colony slots with templates of the library to make what is wanted: the one that makes most of
/// what is short first, on a planet that can hold it, for a character whose skills allow it. Pure, so
/// tools/PiEngineCheck runs it on constructed characters and planets.
///
/// <para>⚠️ Not the best plan there is: that would mean trying every way to fill the slots. Each colony is the
/// best one at its turn, and what a planned factory takes comes before any more of what is wanted, so that a
/// chain is finished before the next is begun.</para>
/// </summary>
public static class PiPlanner
{
    // Less than this share of a need is left: not worth a colony.
    private const double Enough = 0.01;

    /// <param name="wanted">What to make, by type: units a day.</param>
    /// <param name="made">What the colonies there are make beyond what they use, by type: units a day.</param>
    public static PiPlan Plan(IReadOnlyDictionary<int, double> wanted, IReadOnlyDictionary<int, double> made, IReadOnlyList<PiPlanPilot> pilots,
                              IReadOnlyList<PiFinderSystem> area, IReadOnlyList<PiLibraryTemplate> library, PiPlanOptions options,
                              PiTemplateFigures.Setting on, CancellationToken ct = default)
        => new Run(wanted, made, pilots, area, library, options, on, ct).Fill();

    private sealed class Slot(PiPlanPilot pilot)
    {
        public PiPlanPilot  Pilot   => pilot;
        public int          Left    = pilot.FreeSlots;
        public HashSet<int> Planets = [.. pilot.Colonies.Select(c => c.PlanetId)];
    }

    /// <summary>A template with what it does; the same on every planet type that can hold it.</summary>
    private sealed class Option(PiLibraryTemplate saved, PiTemplateFigures figures, PiPlanOptions options, PiStaticData sd)
    {
        public PiLibraryTemplate Saved   => saved;
        public PiTemplateFigures Figures => figures;
        public readonly Dictionary<int, double> Makes = figures.Forecast.Exports.ToDictionary(x => x.TypeId, x => x.ExportedPerDay);
        public readonly Dictionary<int, double> Takes = figures.Forecast.Imports.ToDictionary(x => x.TypeId, x => x.ImportedPerDay);
        /// <summary>How much of the time between two visits it runs.</summary>
        public readonly double Cap = figures.Until == PiAloneUntil.Longer ? 1 : Math.Min(1, figures.Alone.TotalDays / options.DaysBetweenVisits);

        private readonly Dictionary<int, bool> _stands = [];
        public bool StandsOn(int planetTypeId)
        {
            if (_stands.TryGetValue(planetTypeId, out var known)) return known;
            var there = saved.Template.OnPlanetType(planetTypeId, sd);
            return _stands[planetTypeId] = !PiTemplateCheck.For(there, sd, null, figures.Given)
                .Any(p => p.Kind is PiTemplateProblemKind.NotOnPlanet or PiTemplateProblemKind.NotInGround);
        }

        private readonly PiColonyLayout _layout = saved.Template.Layout(sd, figures.Given, default);
        private readonly Dictionary<double, int?> _levels = [];
        /// <summary>The lowest command center level it fits on a planet of this size; null when none is enough.</summary>
        public int? LevelAt(double radius)
        {
            if (_levels.TryGetValue(radius, out var known)) return known;
            if (PiCapacity.For(_layout, sd, radius) is not { } use) return _levels[radius] = saved.Template.CommandCenterLevel;
            for (var level = 0; level <= PiCommandCenter.MaxLevel; level++)
                if (PiCommandCenter.At(level) is var (cpu, power) && use.CpuUsed <= cpu && use.PowerUsed <= power) return _levels[radius] = level;
            return _levels[radius] = null;
        }
    }

    private sealed class Placed(Slot slot, PiFinderSystem system, PiFinderPlanet planet, Option option, PiTemplate layout)
    {
        public Slot Slot => slot;
        public PiFinderSystem System => system;
        public PiFinderPlanet Planet => planet;
        public Option Option => option;
        public double Use;
        public PiPlannedColony Colony => new(slot.Pilot, system, planet, option.Saved, layout, option.Figures, Use) { StopsEarly = option.Cap < 1 && Use >= option.Cap };
    }

    private sealed class Run(IReadOnlyDictionary<int, double> wanted, IReadOnlyDictionary<int, double> made, IReadOnlyList<PiPlanPilot> pilots,
                             IReadOnlyList<PiFinderSystem> area, IReadOnlyList<PiLibraryTemplate> library, PiPlanOptions options,
                             PiTemplateFigures.Setting on, CancellationToken ct)
    {
        private readonly PiStaticData _sd = on.Data;
        private readonly List<Slot>   _slots  = [.. pilots.Select(p => new Slot(p))];
        private readonly List<Placed> _placed = [];
        private readonly Dictionary<int, PiPlanShort> _given = [];
        private readonly Dictionary<int, Option> _options = [];
        private readonly ILookup<int, (PiFinderSystem System, PiFinderPlanet Planet)> _planets =
            area.SelectMany(s => s.Planets.Select(p => (s, p))).ToLookup(x => x.p.PlanetTypeId);

        public PiPlan Fill()
        {
            // Every turn places a colony, runs one more, or gives something up: so it ends.
            while (Next() is { } type)
            {
                ct.ThrowIfCancellationRequested();
                if (RunMore(type)) continue;
                if (Place(type) is var why && why != PiPlanShort.None) _given[type] = why;
            }
            return Result();
        }

        private double Want(int type)  => wanted.GetValueOrDefault(type);
        private double Takes(int type) => _placed.Sum(p => p.Option.Takes.GetValueOrDefault(type) * p.Use);
        private double Makes(int type) => _placed.Sum(p => p.Option.Makes.GetValueOrDefault(type) * p.Use);
        private double Asked(int type) => Want(type) + (options.MakeInputs ? Takes(type) : 0);
        private double Short(int type) => Asked(type) - Math.Max(0, made.GetValueOrDefault(type)) - Makes(type);

        /// <summary>What to see to now: the input most of which is missing, or with none, the product.</summary>
        private int? Next()
        {
            int? Of(IEnumerable<int> types) => types.Distinct().Where(t => !_given.ContainsKey(t) && Asked(t) > 0)
                .Select(t => (Type: t, Share: Short(t) / Asked(t))).Where(x => x.Share > Enough)
                .OrderByDescending(x => x.Share).ThenBy(x => x.Type).Select(x => (int?)x.Type).FirstOrDefault();
            return (options.MakeInputs ? Of(_placed.SelectMany(p => p.Option.Takes.Keys)) : null) ?? Of(wanted.Keys);
        }

        /// <summary>A planned factory that was to run only as much as was wanted runs more.</summary>
        private bool RunMore(int type)
        {
            if (_placed.FirstOrDefault(p => p.Use < p.Option.Cap - 1e-9 && p.Option.Makes.GetValueOrDefault(type) > 0) is not { } p) return false;
            p.Use = Math.Min(p.Option.Cap, p.Use + Short(type) / p.Option.Makes[type]);
            return true;
        }

        private PiPlanShort Place(int type)
        {
            var makers = library.Where(t => t.Template.Pins.Any(p => p.ProductTypeId == type)).Select(OptionOf).Where(o => o.Makes.GetValueOrDefault(type) > 0 && o.Cap > 0).ToList();
            if (makers.Count == 0) return PiPlanShort.NoTemplate;
            var missing = Short(type);
            var why     = PiPlanShort.NoPlanet;
            makers = [.. makers.OrderByDescending(o => Math.Min(missing, o.Makes[type] * o.Cap)).ThenByDescending(o => o.Figures.Economics.ProfitPerDay * o.Cap).ThenBy(o => o.Saved.Id)
                .Where(o => _planets.Any(g => o.StandsOn(g.Key)))];
            if (makers.Count > 0 && !_slots.Any(s => s.Left > 0)) return PiPlanShort.NoSlots;
            // One that takes nothing cannot be told to make less.
            double UseOf(Option o) => o.Takes.Count == 0 ? o.Cap : Math.Min(o.Cap, missing / o.Makes[type]);
            foreach (var o in makers)
            {
                if (Find(o, ref why) is not { } at) continue;
                Put(at.Slot, at.System, at.Planet, o, UseOf(o));
                return PiPlanShort.None;
            }
            return makers.Any(o => MakeRoom(o, UseOf(o))) ? PiPlanShort.None : why;
        }

        /// <summary>Who sets it up, and where.</summary>
        private (Slot Slot, PiFinderSystem System, PiFinderPlanet Planet)? Find(Option o, ref PiPlanShort why)
        {
            var places = _planets.Where(g => o.StandsOn(g.Key)).SelectMany(g => g).ToList();
            // Those the plan has a use for already, so that there are few to log in with; and nobody who could hold a
            // bigger colony where another will do.
            foreach (var s in _slots.Where(s => s.Left > 0).OrderByDescending(s => s.Left < s.Pilot.FreeSlots).ThenBy(s => s.Pilot.MaxLevel).ThenByDescending(s => s.Left)
                         .ThenBy(s => s.Pilot.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Pilot.CharacterId))
            {
                var open = places.Where(p => !s.Planets.Contains(p.Planet.PlanetId)).ToList();
                var fits = open.Where(p => o.LevelAt(RadiusOf(p.Planet, o)) <= s.Pilot.MaxLevel).ToList();
                if (open.Count > 0 && fits.Count == 0) why = PiPlanShort.Skills;
                if (fits.Count == 0) continue;
                // Where the character goes anyway, then where the plan goes, then the nearest; a planet of its own to
                // extract from before a shared one, and a small one, whose links take less.
                var own     = s.Pilot.Colonies.Select(c => c.SystemId).Concat(_placed.Where(p => p.Slot == s).Select(p => p.System.SolarSystemId)).ToHashSet();
                var planned = _placed.Select(p => p.System.SolarSystemId).ToHashSet();
                var (system, planet) = fits.OrderBy(p => own.Contains(p.System.SolarSystemId) ? 0 : planned.Contains(p.System.SolarSystemId) ? 1 : 2)
                    .ThenBy(p => p.System.Jumps ?? 0).ThenBy(p => o.Figures.IsEstimate ? _placed.Count(x => x.Planet.PlanetId == p.Planet.PlanetId) : 0)
                    .ThenBy(p => p.Planet.Radius).ThenBy(p => p.Planet.PlanetId).First();
                return (s, system, planet);
            }
            return null;
        }

        private Placed Put(Slot s, PiFinderSystem system, PiFinderPlanet planet, Option o, double use, int? at = null)
        {
            var radius = RadiusOf(planet, o);
            var layout = o.Saved.Template.OnPlanetType(planet.PlanetTypeId, _sd) with { DiameterKm = radius * 2 / 1000, CommandCenterLevel = o.LevelAt(radius)!.Value };
            var placed = new Placed(s, system, planet, o, layout) { Use = use };
            _placed.Insert(at ?? _placed.Count, placed);
            s.Left--;
            s.Planets.Add(planet.PlanetId);
            return placed;
        }

        private void Lift(Placed p)
        {
            _placed.Remove(p);
            p.Slot.Left++;
            p.Slot.Planets.Remove(p.Planet.PlanetId);
        }

        /// <summary>
        /// Puts it where a planned colony is that can stand elsewhere: a factory on the only planet with what its own
        /// input is made of, or with the one character who has the skills for this.
        /// </summary>
        private bool MakeRoom(Option o, double use)
        {
            foreach (var before in _placed.ToList())
            {
                ct.ThrowIfCancellationRequested();
                if (before.Option == o || !o.StandsOn(before.Planet.PlanetTypeId) || !(o.LevelAt(RadiusOf(before.Planet, o)) <= before.Slot.Pilot.MaxLevel)) continue;
                var index = _placed.IndexOf(before);
                Lift(before);
                var here = Put(before.Slot, before.System, before.Planet, o, use);
                var why  = PiPlanShort.None;
                if (Find(before.Option, ref why) is { } at)
                {
                    Put(at.Slot, at.System, at.Planet, before.Option, before.Use, index);
                    return true;
                }
                Lift(here);
                Put(before.Slot, before.System, before.Planet, before.Option, before.Use, index);
            }
            return false;
        }

        private static double RadiusOf(PiFinderPlanet p, Option o) => p.Radius > 0 ? p.Radius : o.Saved.Template.RadiusMetres;

        private Option OptionOf(PiLibraryTemplate t) => _options.TryGetValue(t.Id, out var known) ? known
            : _options[t.Id] = new Option(t, PiTemplateFigures.For(t.Template, options.Given(t), on), options, _sd);

        private PiPlan Result()
        {
            // What there is goes to what is wanted first, and what is left of it to the factories.
            PiPlanNeed Need(int type, double asked, double before)
            {
                var have = Math.Max(0, made.GetValueOrDefault(type));
                var from = Math.Min(asked, Math.Max(0, have - before));
                var plan = Math.Min(asked - from, Math.Max(0, Makes(type) - Math.Max(0, before - have)));
                return new PiPlanNeed(type, asked, from, plan, asked - from - plan > asked * Enough ? _given.GetValueOrDefault(type) : PiPlanShort.None);
            }
            return new PiPlan([.. _placed.Select(p => p.Colony)],
                [.. wanted.Where(w => w.Value > 0).Select(w => Need(w.Key, w.Value, 0))],
                [.. _placed.SelectMany(p => p.Option.Takes.Keys).Distinct().Select(t => Need(t, Takes(t), Want(t)))],
                _slots.Sum(s => s.Pilot.FreeSlots));
        }
    }
}
