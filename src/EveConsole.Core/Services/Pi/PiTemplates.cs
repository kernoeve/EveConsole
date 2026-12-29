namespace EveConsole.Services.Pi;

/// <summary>What a template's extractors are taken to bring up. ⚠️ How rich a planet is stands only in the
/// game's own scan, so this is the user's figure, or the average of the colonies they have.</summary>
/// <param name="UnitsPerHeadHour">Raw units an hour for each extractor head, on average over a program.</param>
/// <param name="ProgramHours">How long a program runs before somebody has to come back.</param>
public sealed record PiTemplateAssumptions(double UnitsPerHeadHour, double ProgramHours)
{
    /// <summary>For somebody with no extractors to go by: ten heads then feed one basic factory.</summary>
    public const double FallbackUnitsPerHeadHour = 600;
    public const double DefaultProgramHours = 72, LeastProgramHours = 1, MostProgramHours = 336;

    public static readonly PiTemplateAssumptions Default = new(FallbackUnitsPerHeadHour, DefaultProgramHours);

    /// <summary>The game's cycle time for a program of this length: a quarter of an hour up to 25 hours,
    /// and twice as long each time the program is.</summary>
    public int CycleSeconds
    {
        get
        {
            var seconds = 900;
            for (var longest = 25.0; ProgramHours > longest && seconds < 14_400; longest *= 2) seconds *= 2;
            return seconds;
        }
    }
}

/// <summary>Between a colony, a template and what the simulation runs on.</summary>
public static class PiTemplates
{
    /// <summary>The most structures a route may pass, both ends with it. ⚠️ The game builds a template with a
    /// longer one and leaves that route out, without a word.</summary>
    public const int MostOnRoute = 7;

    /// <summary>A colony as a template.</summary>
    /// <param name="planetRadius">In metres.</param>
    public static PiTemplate From(PiColonyLayout colony, PiStaticData sd, double planetRadius, string name)
    {
        var kept  = colony.Pins.Where(p => PiEngine.KindOf(p, sd) is not (PiPinKind.CommandCenter or PiPinKind.Unknown)).ToList();
        var place = kept.Select((p, i) => (p.PinId, i)).ToDictionary(x => x.PinId, x => x.i);
        int? Makes(PiLayoutPin p) => p.Extractor?.ProductTypeId
            ?? (p.SchematicId is { } s && sd.Schematics.TryGetValue(s, out var made) ? made.OutputTypeId : null);

        var template = new PiTemplate
        {
            Name               = name,
            PlanetTypeId       = sd.PlanetTypes.FirstOrDefault(t => t.Value.Equals(colony.PlanetType, StringComparison.OrdinalIgnoreCase)).Key,
            DiameterKm         = Math.Round(planetRadius / 500),
            CommandCenterLevel = colony.UpgradeLevel,
            Pins   = [.. kept.Select(p => new PiTemplatePin(p.TypeId, p.Latitude, p.Longitude, Makes(p), Math.Min(PiTemplateText.MaxHeads, p.Extractor?.HeadCount ?? 0)))],
            Links  = [.. colony.Links.Where(l => place.ContainsKey(l.SourcePinId) && place.ContainsKey(l.DestinationPinId))
                                     .Select(l => new PiTemplateLink(place[l.SourcePinId], place[l.DestinationPinId], l.LinkLevel))],
        };

        // The way the game gave a route where it is still there to follow, or the shortest one.
        IReadOnlyList<int>? Way(PiLayoutRoute r)
        {
            if (!place.TryGetValue(r.SourcePinId, out var from) || !place.TryGetValue(r.DestinationPinId, out var to)) return null;
            if (r.Waypoints.All(place.ContainsKey))
            {
                List<int> way = [from, .. r.Waypoints.Select(w => place[w]), to];
                if (way.Zip(way.Skip(1)).All(h => template.Links.Any(l => l.Joins(h.First, h.Second)))) return way;
            }
            return template.Way(from, to);
        }
        return template with
        {
            Routes = [.. colony.Routes.Select(r => (Route: r, Way: Way(r))).Where(x => x.Way is { Count: > 1 })
                .Select(x => new PiTemplateRoute(x.Way!, x.Route.ContentTypeId, (long)Math.Round(x.Route.Quantity)))],
        };
    }

    /// <summary>The same colony for a planet of another type: every structure as that type has it. What
    /// that type cannot have stays as it was, for <see cref="PiTemplateCheck"/> to name.</summary>
    public static PiTemplate OnPlanetType(this PiTemplate t, int planetTypeId, PiStaticData sd) => t with
    {
        PlanetTypeId = planetTypeId,
        Pins = [.. t.Pins.Select(p => sd.PinTypes.TryGetValue(p.TypeId, out var type) && sd.StructureOn(planetTypeId, type.Kind, type.ProcessorTier) is { } same
            ? p with { TypeId = same } : p)],
    };

    /// <summary>The template as a colony just built, for the engine: its extractors on a new program,
    /// its storage empty but for <paramref name="contents"/>.</summary>
    /// <param name="contents">What each structure starts with, by its place in the template.</param>
    public static PiColonyLayout Layout(this PiTemplate t, PiStaticData sd, PiTemplateAssumptions given, DateTimeOffset at,
                                        IReadOnlyDictionary<int, Dictionary<int, long>>? contents = null)
    {
        var makes = sd.SchematicByOutput;
        var cycle = given.CycleSeconds;
        var ends  = at.AddSeconds(Math.Max(1, Math.Floor(given.ProgramHours * 3600 / cycle)) * cycle);
        var q     = new Dictionary<int, int>();
        int Base(int heads) => q.TryGetValue(heads, out var known) ? known : q[heads] = BaseOutput(heads * given.UnitsPerHeadHour, given, sd);

        return new PiColonyLayout
        {
            PlanetType   = sd.PlanetTypes.GetValueOrDefault(t.PlanetTypeId, ""),
            UpgradeLevel = t.CommandCenterLevel,
            LastUpdate   = at,
            Pins = [.. t.Pins.Select((p, i) =>
            {
                var extractor = sd.KindOf(p.TypeId) == PiPinKind.ExtractorControlUnit;
                var runs      = extractor && p is { ProductTypeId: not null, Heads: > 0 };
                return new PiLayoutPin
                {
                    PinId       = i + 1,
                    TypeId      = p.TypeId,
                    Latitude    = p.Latitude,
                    Longitude   = p.Longitude,
                    SchematicId = !extractor && p.ProductTypeId is { } made && makes.TryGetValue(made, out var s) ? s.SchematicId : null,
                    InstallTime = runs ? at : null,
                    ExpiryTime  = runs ? ends : null,
                    Extractor   = extractor ? new(p.ProductTypeId, runs ? cycle : null, runs ? Base(p.Heads) : null, p.Heads) : null,
                    Contents    = contents?.GetValueOrDefault(i) ?? [],
                };
            })],
            Routes = [.. t.Routes.Select((r, i) => new PiLayoutRoute(i + 1, r.From + 1, r.To + 1, r.TypeId, r.Quantity))],
            Links  = [.. t.Links.Select(l => new PiLayoutLink(l.A + 1, l.B + 1, l.Level))],
        };
    }

    /// <summary>The base output that brings up so many units an hour on average: the formula run backwards
    /// by trying, as the wave in it moves with the base output itself.</summary>
    internal static int BaseOutput(double unitsPerHour, PiTemplateAssumptions given, PiStaticData sd)
    {
        if (unitsPerHour <= 0) return 0;
        var cycle  = given.CycleSeconds;
        var cycles = (int)Math.Max(1, given.ProgramHours * 3600 / cycle);
        double PerHour(int q) => PiYield.ProgramOutputs(q, cycle, cycles, sd.DecayFactor, sd.NoiseFactor).Sum() * 3600.0 / ((double)cycle * cycles);

        // Where to start: a program's average with the wave left out, by how far it has run down by its end.
        var down = given.ProgramHours * 4 * sd.DecayFactor;
        var best = Math.Max(1, (int)(unitsPerHour / 4 * (down > 0 ? down / Math.Log(1 + down) : 1)));
        var off  = double.MaxValue;
        // Coarse over all it can be, then fine round the nearest.
        for (var (middle, reach) = ((double)best, 0.9); reach > 0.002; (middle, reach) = (best, reach / 6))
            for (var i = -12; i <= 12; i++)
            {
                var q = Math.Max(1, (int)Math.Round(middle * (1 + reach * i / 12)));
                var o = Math.Abs(PerHour(q) - unitsPerHour);
                if (o < off) (best, off) = (q, o);
            }
        return best;
    }

    /// <summary>
    /// New routes for the whole template: what each extractor brings up into storage, what each factory
    /// needs out of it, and what it makes back in.
    ///
    /// <para>Each item has one store it goes through, the nearest to everything that makes and uses it. What
    /// nothing here makes comes from a launchpad, and what nothing here uses goes to one, as that is where a
    /// ship can reach it.</para>
    /// </summary>
    public static PiTemplate Rerouted(this PiTemplate t, PiStaticData sd, PiTemplateAssumptions given)
    {
        var makes = sd.SchematicByOutput;
        var ways  = t.Pins.Select((_, i) => t.WaysFrom(i)).ToList();
        PiPinKind Kind(int i) => sd.KindOf(t.Pins[i].TypeId);

        var sources = new List<(int Pin, int Type, long Quantity)>();
        var uses    = new List<(int Pin, int Type, long Quantity)>();
        for (var i = 0; i < t.Pins.Count; i++)
        {
            if (t.Pins[i].ProductTypeId is not { } product) continue;
            if (Kind(i) == PiPinKind.ExtractorControlUnit)
                sources.Add((i, product, MostPerCycle(BaseOutput(Math.Max(1, t.Pins[i].Heads) * given.UnitsPerHeadHour, given, sd), given, sd)));
            else if (Kind(i) == PiPinKind.Processor && makes.TryGetValue(product, out var s))
            {
                sources.Add((i, product, s.OutputQuantity));
                uses.AddRange(s.Inputs.Select(x => (i, x.TypeId, (long)x.Quantity)));
            }
        }

        var pads   = Enumerable.Range(0, t.Pins.Count).Where(i => Kind(i) == PiPinKind.Launchpad).ToList();
        var stores = Enumerable.Range(0, t.Pins.Count).Where(i => Kind(i) is PiPinKind.Storage or PiPinKind.Launchpad).ToList();
        // The store nearest to all of them, one out of reach counting as far away.
        int? Nearest(IReadOnlyList<int> among, IEnumerable<int> to)
        {
            var all = to.ToList();
            return among.Count == 0 ? null : among.MinBy(s => (all.Sum(p => ways[s].TryGetValue(p, out var w) ? w.Count : 1_000), s));
        }

        var routes = new List<PiTemplateRoute>();
        void Route(int from, int to, int type, long quantity)
        {
            if (ways[from].TryGetValue(to, out var way) && way.Count > 1) routes.Add(new(way, type, quantity));
        }
        var made = sources.Select(s => s.Type).ToHashSet();
        var used = uses.Select(u => u.Type).ToHashSet();
        foreach (var type in made.Union(used).Order())
        {
            var from = sources.Where(s => s.Type == type).ToList();
            var into = uses.Where(u => u.Type == type).ToList();
            if (made.Contains(type) && used.Contains(type))
            {
                if (Nearest(stores, from.Select(s => s.Pin).Concat(into.Select(u => u.Pin))) is not { } store) continue;
                foreach (var s in from) Route(s.Pin, store, type, s.Quantity);
                foreach (var u in into) Route(store, u.Pin, type, u.Quantity);
            }
            else
            {
                var among = pads.Count > 0 ? pads : stores;
                foreach (var s in from) if (Nearest(among, [s.Pin]) is { } store) Route(s.Pin, store, type, s.Quantity);
                foreach (var u in into) if (Nearest(among, [u.Pin]) is { } store) Route(store, u.Pin, type, u.Quantity);
            }
        }
        return t with { Routes = routes };
    }

    /// <summary>What the game routes from an extractor: the most one of its cycles can bring up.</summary>
    private static long MostPerCycle(int baseOutput, PiTemplateAssumptions given, PiStaticData sd)
        => (long)Math.Round(baseOutput * (given.CycleSeconds / 900.0) * (1 + sd.NoiseFactor));
}
