namespace EveConsole.Services.Pi;

/// <summary>
/// The ground a template stands on, seen from straight above its middle: east and north of there, in
/// planet radii. A colony covers a small patch of its planet, so this keeps its shape.
/// </summary>
public sealed class PiTemplateGround
{
    private readonly (double X, double Y, double Z) _middle, _east, _north;

    public PiTemplateGround(IEnumerable<PiTemplatePin> pins)
    {
        var (x, y, z) = pins.Select(p => OnSphere(p.Latitude, p.Longitude)).Aggregate((X: 0.0, Y: 0.0, Z: 0.0), (a, b) => (a.X + b.X, a.Y + b.Y, a.Z + b.Z));
        var n = Math.Sqrt(x * x + y * y + z * z);
        // Nothing there yet: the equator, as good as anywhere.
        _middle = n < 1e-9 ? (1, 0, 0) : (x / n, y / n, z / n);
        // Right on a pole there is no east; any direction will do.
        var flat = Math.Sqrt(_middle.X * _middle.X + _middle.Y * _middle.Y);
        _east  = flat < 1e-6 ? (0, 1, 0) : (-_middle.Y / flat, _middle.X / flat, 0);
        _north = (_middle.Y * _east.Z - _middle.Z * _east.Y, _middle.Z * _east.X - _middle.X * _east.Z, _middle.X * _east.Y - _middle.Y * _east.X);
    }

    public (double East, double North) Of(PiTemplatePin pin)
    {
        var p = OnSphere(pin.Latitude, pin.Longitude);
        return (p.X * _east.X + p.Y * _east.Y + p.Z * _east.Z, p.X * _north.X + p.Y * _north.Y + p.Z * _north.Z);
    }

    /// <summary>The structure set down there instead.</summary>
    public PiTemplatePin Move(PiTemplatePin pin, double east, double north)
    {
        // Never off the edge of the half of the planet that can be seen from above.
        var far = Math.Sqrt(east * east + north * north);
        if (far > 0.9) (east, north) = (east * 0.9 / far, north * 0.9 / far);
        var up = Math.Sqrt(1 - east * east - north * north);
        var x  = up * _middle.X + east * _east.X + north * _north.X;
        var y  = up * _middle.Y + east * _east.Y + north * _north.Y;
        var z  = up * _middle.Z + east * _east.Z + north * _north.Z;
        return pin with { Latitude = Math.Acos(Math.Clamp(z, -1, 1)), Longitude = (Math.Atan2(y, x) + 2 * Math.PI) % (2 * Math.PI) };
    }

    private static (double X, double Y, double Z) OnSphere(double latitude, double longitude)
        => (Math.Sin(latitude) * Math.Cos(longitude), Math.Sin(latitude) * Math.Sin(longitude), Math.Cos(latitude));
}

/// <summary>The changes the editor makes to a template that take more than the template itself to work out.</summary>
public static class PiTemplateEdits
{
    /// <summary>How near to each other the game lets structures stand, in planet radii.</summary>
    public const double Apart = 0.012;

    /// <summary>A template with only a launchpad, to start from.</summary>
    public static PiTemplate New(string name, int planetTypeId, PiStaticData sd) => new()
    {
        Name = name, PlanetTypeId = planetTypeId, DiameterKm = 2 * PiTemplateLibrary.UsualRadius / 1000, CommandCenterLevel = PiCommandCenter.MaxLevel,
        Pins = sd.StructureOn(planetTypeId, PiPinKind.Launchpad) is { } pad ? [new(pad, Math.PI / 2, Math.PI)] : [],
    };

    /// <summary>
    /// The template after a change, with its routes set up anew if they were as <see cref="PiTemplates.Rerouted"/>
    /// would have them before it.
    ///
    /// <para>⚠️ Only then. Routes laid by hand, in the game or here, are somebody's own idea of how the
    /// colony should run, and are left as they are but for those the change itself did away with.</para>
    /// </summary>
    public static PiTemplate Changed(this PiTemplate before, Func<PiTemplate, PiTemplate> change, PiStaticData sd, PiTemplateAssumptions given)
    {
        var after = change(before);
        return SameRoutes(before, before.Rerouted(sd, given)) ? after.Rerouted(sd, given) : after;
    }

    private static bool SameRoutes(PiTemplate a, PiTemplate b)
        => a.Routes.Select(r => (r.From, r.To, r.TypeId)).ToHashSet().SetEquals(b.Routes.Select(r => (r.From, r.To, r.TypeId)));

    /// <summary>One more structure of a kind, on the nearest free ground to another and linked to it.</summary>
    /// <returns>The same template when this planet type has no such structure.</returns>
    public static PiTemplate Build(this PiTemplate t, PiPinKind kind, PiProcessorTier tier, int? beside, PiStaticData sd)
    {
        if (sd.StructureOn(t.PlanetTypeId, kind, tier) is not { } type) return t;
        if (t.Pins.Count == 0) return t.Add(new(type, Math.PI / 2, Math.PI));
        var at     = beside is { } b && b < t.Pins.Count ? b : 0;
        var ground = new PiTemplateGround(t.Pins);
        var (e, n) = ground.Of(t.Pins[at]);
        var others = t.Pins.Select(ground.Of).ToList();
        // Rings round it, the nearest first, six places in the first and six more in each after.
        for (var ring = 1; ring < 60; ring++)
            for (var i = 0; i < 6 * ring; i++)
            {
                var angle = 2 * Math.PI * i / (6 * ring);
                var (x, y) = (e + ring * Apart * 1.02 * Math.Sin(angle), n + ring * Apart * 1.02 * Math.Cos(angle));
                if (others.All(o => Far(o, (x, y)) >= Apart)) return t.Add(ground.Move(new(type, 0, 0), x, y), linkedTo: at);
            }
        return t.Add(ground.Move(new(type, 0, 0), e + 60 * Apart, n), linkedTo: at);
    }

    /// <summary>A structure moved, but no nearer to another than the game allows; where it was when there is
    /// no room for it there.</summary>
    public static PiTemplate Moved(this PiTemplate t, int pin, PiTemplateGround ground, double east, double north)
    {
        var others = t.Pins.Where((_, i) => i != pin).Select(ground.Of).ToList();
        for (var tries = 0; tries < 8; tries++)
        {
            if (others.Count == 0 || others.MinBy(o => Far(o, (east, north))) is var near && Far(near, (east, north)) is var far && far >= Apart)
                return t.WithPin(pin, ground.Move(t.Pins[pin], east, north));
            // Away from the one in the way, along the line between them.
            var (de, dn) = far < 1e-9 ? (0, 1) : ((east - near.East) / far, (north - near.North) / far);
            (east, north) = (near.East + de * Apart * 1.001, near.North + dn * Apart * 1.001);
        }
        return t;
    }

    private static double Far((double East, double North) a, (double East, double North) b)
        => Math.Sqrt((a.East - b.East) * (a.East - b.East) + (a.North - b.North) * (a.North - b.North));

    /// <summary>What a structure can be set to make: what its kind of factory makes, or what is in this
    /// planet's ground.</summary>
    public static IReadOnlyList<int> CanMake(this PiTemplate t, int pin, PiStaticData sd)
    {
        if (!sd.PinTypes.TryGetValue(t.Pins[pin].TypeId, out var type)) return [];
        return type.Kind switch
        {
            PiPinKind.ExtractorControlUnit => sd.PlanetTypes.TryGetValue(t.PlanetTypeId, out var planet) ? sd.ResourcesByPlanetType.GetValueOrDefault(planet, []) : [],
            PiPinKind.Processor => [.. sd.SchematicByOutput.Keys.Where(o => type.ProcessorTier == (sd.TierOf(o) switch
            {
                PiTier.P1 => PiProcessorTier.Basic,
                PiTier.P2 or PiTier.P3 => PiProcessorTier.Advanced,
                _ => PiProcessorTier.HighTech,
            }))],
            _ => [],
        };
    }

    /// <summary>A structure set to make something else; routes from and to it that no longer fit are gone.</summary>
    public static PiTemplate Making(this PiTemplate t, int pin, int? product, PiStaticData sd)
    {
        var uses = product is { } made && sd.SchematicByOutput.TryGetValue(made, out var s) ? s.Inputs.Select(i => i.TypeId).ToHashSet() : [];
        return t.WithPin(pin, t.Pins[pin] with { ProductTypeId = product }) with
        {
            Routes = [.. t.Routes.Where(r => (r.From != pin || r.TypeId == product) && (r.To != pin || uses.Contains(r.TypeId)))],
        };
    }

    /// <summary>What a structure can send on: what it makes, or, from a store, anything that comes into it or
    /// that a factory here takes.</summary>
    public static IReadOnlyList<int> CanSend(this PiTemplate t, int pin, PiStaticData sd) => sd.KindOf(t.Pins[pin].TypeId) switch
    {
        PiPinKind.ExtractorControlUnit or PiPinKind.Processor => t.Pins[pin].ProductTypeId is { } made ? [made] : [],
        _ => [.. t.Routes.Where(r => r.To == pin).Select(r => r.TypeId).Concat(Takes(t, sd).SelectMany(x => x.Types)).Distinct()],
    };

    /// <summary>Where a structure can send an item to: a store, or a factory that takes it, that links lead to.</summary>
    public static IReadOnlyList<int> CanSendTo(this PiTemplate t, int pin, int typeId, PiStaticData sd)
    {
        var takes = Takes(t, sd).Where(x => x.Types.Contains(typeId)).Select(x => x.Pin).ToHashSet();
        return [.. t.WaysFrom(pin).Keys.Where(i => i != pin && (takes.Contains(i) || sd.KindOf(t.Pins[i].TypeId) is PiPinKind.Storage or PiPinKind.Launchpad)).Order()];
    }

    private static IEnumerable<(int Pin, IReadOnlyList<int> Types)> Takes(PiTemplate t, PiStaticData sd)
        => t.Pins.Select((p, i) => (i, sd.KindOf(p.TypeId) == PiPinKind.Processor && p.ProductTypeId is { } made && sd.SchematicByOutput.TryGetValue(made, out var s)
            ? (IReadOnlyList<int>)[.. s.Inputs.Select(x => x.TypeId)] : []));

    /// <summary>One more route, the shortest way there and of a cycle's worth.</summary>
    public static PiTemplate Route(this PiTemplate t, int from, int to, int typeId, PiStaticData sd, PiTemplateAssumptions given)
    {
        if (from == to || t.Way(from, to) is not { } way || t.Routes.Any(r => r.From == from && r.To == to && r.TypeId == typeId)) return t;
        PiSchematic? Of(int pin) => sd.KindOf(t.Pins[pin].TypeId) == PiPinKind.Processor && t.Pins[pin].ProductTypeId is { } made ? sd.SchematicByOutput.GetValueOrDefault(made) : null;
        var quantity = Of(to)?.Inputs.FirstOrDefault(i => i.TypeId == typeId)?.Quantity
                    ?? (long?)Of(from)?.OutputQuantity
                    ?? (sd.KindOf(t.Pins[from].TypeId) == PiPinKind.ExtractorControlUnit ? PiTemplates.MostFrom(t.Pins[from].Heads, sd, given) : 1);
        return t with { Routes = [.. t.Routes, new(way, typeId, quantity)] };
    }
}
