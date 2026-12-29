namespace EveConsole.Services.Pi;

/// <summary>A structure of a template.</summary>
/// <param name="Latitude">In radians from the north pole, as <see cref="PiLayoutPin.Latitude"/>.</param>
/// <param name="ProductTypeId">What a factory makes, or what an extractor brings up.</param>
/// <param name="Heads">An extractor's heads.</param>
public sealed record PiTemplatePin(int TypeId, double Latitude, double Longitude, int? ProductTypeId = null, int Heads = 0);

/// <param name="A">The structures it joins, by their place in <see cref="PiTemplate.Pins"/>.</param>
public sealed record PiTemplateLink(int A, int B, int Level = 0)
{
    public bool Joins(int a, int b) => (A == a && B == b) || (A == b && B == a);
}

/// <param name="Path">Every structure on the way, both ends with it, by its place in <see cref="PiTemplate.Pins"/>.</param>
/// <param name="Quantity">A cycle's worth.</param>
public sealed record PiTemplateRoute(IReadOnlyList<int> Path, int TypeId, long Quantity)
{
    public int From => Path[0];
    public int To   => Path[^1];
}

/// <summary>
/// A colony before it is built: the structures, links and routes the game's own template window saves
/// and loads. Unchanging; every edit gives a new one.
///
/// <para>⚠️ Without the command center, and without links or routes that touch it: the game leaves them
/// out, as the command center is set down first and the template is placed beside it.</para>
/// </summary>
public sealed record PiTemplate
{
    public string Name { get; init; } = "";
    public int    PlanetTypeId { get; init; }
    /// <summary>The planet's diameter it was laid out on: how long a link is depends on it.</summary>
    public double DiameterKm { get; init; }
    public int    CommandCenterLevel { get; init; }

    public IReadOnlyList<PiTemplatePin>   Pins   { get; init; } = [];
    public IReadOnlyList<PiTemplateLink>  Links  { get; init; } = [];
    public IReadOnlyList<PiTemplateRoute> Routes { get; init; } = [];

    public double RadiusMetres => DiameterKm * 500;

    // ── Edits ────────────────────────────────────────────────────────────────

    public PiTemplate WithPin(int at, PiTemplatePin pin) => this with { Pins = [.. Pins.Select((p, i) => i == at ? pin : p)] };

    /// <summary>One more structure, joined to another when one is named.</summary>
    public PiTemplate Add(PiTemplatePin pin, int? linkedTo = null)
    {
        var added = this with { Pins = [.. Pins, pin] };
        return linkedTo is { } to ? added.Link(Pins.Count, to) : added;
    }

    /// <summary>Without a structure, and everything that led to it or through it.</summary>
    public PiTemplate Without(int pin)
    {
        int Now(int i) => i > pin ? i - 1 : i;
        return this with
        {
            Pins   = [.. Pins.Where((_, i) => i != pin)],
            Links  = [.. Links.Where(l => l.A != pin && l.B != pin).Select(l => l with { A = Now(l.A), B = Now(l.B) })],
            Routes = [.. Routes.Where(r => !r.Path.Contains(pin)).Select(r => r with { Path = [.. r.Path.Select(Now)] })],
        };
    }

    public PiTemplate Link(int a, int b)
        => a == b || Links.Any(l => l.Joins(a, b)) ? this : this with { Links = [.. Links, new(a, b)] };

    /// <summary>Without a link, and the routes that ran along it.</summary>
    public PiTemplate Unlink(int a, int b) => this with
    {
        Links  = [.. Links.Where(l => !l.Joins(a, b))],
        Routes = [.. Routes.Where(r => !r.Path.Zip(r.Path.Skip(1)).Any(h => (h.First == a && h.Second == b) || (h.First == b && h.Second == a)))],
    };

    public PiTemplate WithLinkLevel(int a, int b, int level)
        => this with { Links = [.. Links.Select(l => l.Joins(a, b) ? l with { Level = Math.Clamp(level, 0, PiTemplateText.MaxLinkLevel) } : l)] };

    // ── The way between two structures ───────────────────────────────────────

    /// <summary>The fewest links from one structure to another, both with it; null when nothing joins them.</summary>
    public IReadOnlyList<int>? Way(int from, int to) => WaysFrom(from).GetValueOrDefault(to);

    /// <summary>The way with the fewest links from a structure to each it is joined to, itself included.</summary>
    public Dictionary<int, IReadOnlyList<int>> WaysFrom(int from)
    {
        var next  = Links.SelectMany(l => new[] { (From: l.A, To: l.B), (From: l.B, To: l.A) }).ToLookup(x => x.From, x => x.To);
        var ways  = new Dictionary<int, IReadOnlyList<int>> { [from] = [from] };
        var queue = new Queue<int>([from]);
        while (queue.TryDequeue(out var at))
            foreach (var to in next[at].Order())
                if (ways.TryAdd(to, [.. ways[at], to])) queue.Enqueue(to);
        return ways;
    }
}
