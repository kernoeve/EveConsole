namespace EveConsole.Services.Pi;

/// <summary>A planet a colony can stand on.</summary>
/// <param name="PlanetType">ESI's word for its type: "barren", "gas".</param>
/// <param name="Radius">In metres; 0 when the SDE does not say.</param>
public sealed record PiFinderPlanet(int PlanetId, string Name, int PlanetTypeId, string PlanetType, double Radius);

/// <summary>A system of the area searched, with the planets a colony can stand on.</summary>
/// <param name="Jumps">Gate jumps from where the search starts; null when it was a region's.</param>
public sealed record PiFinderSystem(
    int SolarSystemId, string Name, double Security, int RegionId, string RegionName, int? Jumps,
    IReadOnlyList<PiFinderPlanet> Planets);

/// <summary>What a system's planets can do towards one product.</summary>
/// <param name="Has">The raw materials it takes that the planets have.</param>
/// <param name="Missing">Those they do not.</param>
/// <param name="NoHighTech">It is made in a high-tech plant, and no planet here can hold one.</param>
/// <param name="FewestPlanets">The fewest planets that make all of it, none bringing in anything
/// from outside the system; 0 when they cannot.</param>
public sealed record PiFinderAnswer(
    IReadOnlyList<int> Has, IReadOnlyList<int> Missing, bool NoHighTech, int FewestPlanets)
{
    public bool Complete => Missing.Count == 0 && !NoHighTech;
}

/// <summary>A product a system can make from raw materials to finish.</summary>
public sealed record PiFinderProduct(int TypeId, PiTier Tier, int FewestPlanets);

/// <summary>
/// Which planets can supply a product, and what a system can make on its own: from the raw materials
/// each planet type has, and the plants it can hold.
///
/// <para>⚠️ Not how much. How rich a planet is in anything is only in the game's own scan; nothing
/// outside it says, so nothing here does either.</para>
/// </summary>
public sealed class PiPlanetFinder
{
    private readonly PiStaticData _sd;
    private readonly Dictionary<int, PiSchematic> _makes = [];
    private readonly Dictionary<int, (IReadOnlyList<int> Raw, bool HighTech)> _takes = [];

    public PiPlanetFinder(PiStaticData sd)
    {
        _sd = sd;
        foreach (var s in sd.Schematics.Values) _makes.TryAdd(s.OutputTypeId, s);
        Products = [.. sd.Commodities.Values.Where(c => Takes(c.TypeId).Raw.Count > 0).OrderBy(c => c.Tier).ThenBy(c => c.TypeId)];
    }

    /// <summary>Everything that can be asked about, raw materials first.</summary>
    public IReadOnlyList<PiCommodity> Products { get; }

    /// <summary>The raw materials that go into a product, all the way down. Itself, for a raw one.</summary>
    public IReadOnlyList<int> RawFor(int typeId) => Takes(typeId).Raw;

    /// <summary>What a planet type has in the ground.</summary>
    public IReadOnlyList<int> ResourcesOf(string planetType) => _sd.ResourcesByPlanetType.GetValueOrDefault(planetType, []);

    public bool HoldsHighTech(string planetType) => _sd.HighTechPlanetTypes.Contains(planetType);

    /// <summary>What a planet of this type can make of its own raw materials in one step.</summary>
    public IEnumerable<int> FirstStepOf(string planetType)
    {
        var here = ResourcesOf(planetType);
        return Products.Where(p => p.Tier == PiTier.P1 && Takes(p.TypeId).Raw.All(here.Contains)).Select(p => p.TypeId);
    }

    private (IReadOnlyList<int> Raw, bool HighTech) Takes(int typeId)
    {
        if (_takes.TryGetValue(typeId, out var known)) return known;
        var raw  = new SortedSet<int>();
        var high = false;
        var seen = new HashSet<int>();
        var open = new Stack<int>([typeId]);
        while (open.TryPop(out var id))
        {
            if (!seen.Add(id)) continue;
            var tier = _sd.TierOf(id);
            high |= tier == PiTier.P4;
            if (tier == PiTier.P0) raw.Add(id);
            else if (_makes.TryGetValue(id, out var how)) foreach (var i in how.Inputs) open.Push(i.TypeId);
            // Something in the chain nobody can make: then it cannot be said where it comes from.
            else return _takes[typeId] = ([], false);
        }
        return _takes[typeId] = ([.. raw], high);
    }

    public PiFinderAnswer For(int typeId, IEnumerable<string> planetTypes)
    {
        var types = planetTypes.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var (raw, high) = Takes(typeId);
        var here   = types.SelectMany(ResourcesOf).ToHashSet();
        var has    = raw.Where(here.Contains).ToList();
        var answer = new PiFinderAnswer(has, [.. raw.Where(r => !here.Contains(r))], high && !types.Any(HoldsHighTech), 0);
        return answer.Complete && raw.Count > 0 ? answer with { FewestPlanets = Fewest(raw, high, types) } : answer;
    }

    /// <summary>All that a system with these planets makes on its own, from the second step up.</summary>
    public IReadOnlyList<PiFinderProduct> MadeFrom(IEnumerable<string> planetTypes)
    {
        var types = planetTypes.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        // Of the systems of a region most have a set of planets another one has too.
        return _madeFrom.GetOrAdd(string.Join('|', types).ToUpperInvariant(), _ => [.. Products.Where(p => p.Tier > PiTier.P0)
            .Select(p => new PiFinderProduct(p.TypeId, p.Tier, For(p.TypeId, types).FewestPlanets))
            .Where(p => p.FewestPlanets > 0)]);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<PiFinderProduct>> _madeFrom = [];

    // Every choice of planet types, of which there are eight: a second planet of one type adds nothing.
    private int Fewest(IReadOnlyList<int> raw, bool high, List<string> types)
    {
        var useful = types.Where(t => ResourcesOf(t).Any(raw.Contains) || (high && HoldsHighTech(t))).ToList();
        var gives  = useful.Select(t => raw.Select((r, i) => ResourcesOf(t).Contains(r) ? 1 << i : 0).Sum()
                                        | (high && HoldsHighTech(t) ? 1 << raw.Count : 0)).ToList();
        var all    = (1 << (raw.Count + (high ? 1 : 0))) - 1;
        var best   = 0;
        for (var pick = 1; pick < 1 << useful.Count; pick++)
        {
            var count = System.Numerics.BitOperations.PopCount((uint)pick);
            if (best > 0 && count >= best) continue;
            var got = 0;
            for (var i = 0; i < useful.Count; i++) if ((pick >> i & 1) != 0) got |= gives[i];
            if (got == all) best = count;
        }
        return best;
    }
}
