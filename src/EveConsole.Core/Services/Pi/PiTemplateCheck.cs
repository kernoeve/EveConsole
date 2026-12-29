namespace EveConsole.Services.Pi;

public enum PiTemplateProblemKind
{
    // The game does not build it, or not all of it.
    TooMuchCpu, TooMuchPower, NotOnPlanet, NotInGround, NoLink, RouteTooLong, RouteOffLinks, LinkTooSmall,
    // It is built, and does not run.
    NoRecipe, NoHeads, NoInputRoute, NoOutputRoute, NotLinked, NoLaunchpad,
}

/// <param name="Pin">The structure it is about, by its place in the template; null for the whole of it.</param>
/// <param name="Other">The other end of a link or a route.</param>
/// <param name="TypeId">The item it is about.</param>
/// <param name="Amount">How much too much, or how full a link would be.</param>
public sealed record PiTemplateProblem(PiTemplateProblemKind Kind, int? Pin = null, int? Other = null, int? TypeId = null, double Amount = 0)
{
    /// <summary>The game would not build it as it is.</summary>
    public bool Stops => Kind <= PiTemplateProblemKind.LinkTooSmall;
}

/// <summary>What is wrong with a template, found before anything is paid for.</summary>
public static class PiTemplateCheck
{
    public static List<PiTemplateProblem> For(PiTemplate t, PiStaticData sd, PiCapacity? capacity, PiTemplateAssumptions given)
    {
        var found = new List<PiTemplateProblem>();
        if (capacity is { CpuSpare: < 0 })   found.Add(new(PiTemplateProblemKind.TooMuchCpu,   Amount: -capacity.CpuSpare));
        if (capacity is { PowerSpare: < 0 }) found.Add(new(PiTemplateProblemKind.TooMuchPower, Amount: -capacity.PowerSpare));

        var makes  = sd.SchematicByOutput;
        var ground = sd.ResourcesByPlanetType.GetValueOrDefault(sd.PlanetTypes.GetValueOrDefault(t.PlanetTypeId, ""), []);
        var alone  = t.Pins.Count > 1 ? Enumerable.Range(0, t.Pins.Count).Where(i => !t.Links.Any(l => l.A == i || l.B == i)).ToHashSet() : [];
        var goods  = false;
        for (var i = 0; i < t.Pins.Count; i++)
        {
            var p    = t.Pins[i];
            var type = sd.PinTypes.GetValueOrDefault(p.TypeId);
            if (type is { PlanetTypeId: > 0 } && type.PlanetTypeId != t.PlanetTypeId) found.Add(new(PiTemplateProblemKind.NotOnPlanet, i));
            if (alone.Contains(i)) found.Add(new(PiTemplateProblemKind.NotLinked, i));
            switch (type?.Kind)
            {
                case PiPinKind.ExtractorControlUnit:
                    goods = true;
                    if (p.ProductTypeId is not { } raw) found.Add(new(PiTemplateProblemKind.NoRecipe, i));
                    else
                    {
                        if (ground.Count > 0 && !ground.Contains(raw)) found.Add(new(PiTemplateProblemKind.NotInGround, i, TypeId: raw));
                        if (!t.Routes.Any(r => r.From == i && r.TypeId == raw)) found.Add(new(PiTemplateProblemKind.NoOutputRoute, i, TypeId: raw));
                    }
                    if (p.Heads == 0) found.Add(new(PiTemplateProblemKind.NoHeads, i));
                    break;
                case PiPinKind.Processor:
                    goods = true;
                    if (p.ProductTypeId is not { } made || !makes.TryGetValue(made, out var s)) { found.Add(new(PiTemplateProblemKind.NoRecipe, i)); break; }
                    foreach (var input in s.Inputs.Where(x => !t.Routes.Any(r => r.To == i && r.TypeId == x.TypeId)))
                        found.Add(new(PiTemplateProblemKind.NoInputRoute, i, TypeId: input.TypeId));
                    if (!t.Routes.Any(r => r.From == i && r.TypeId == made)) found.Add(new(PiTemplateProblemKind.NoOutputRoute, i, TypeId: made));
                    break;
            }
        }
        if (goods && !t.Pins.Any(p => sd.KindOf(p.TypeId) == PiPinKind.Launchpad)) found.Add(new(PiTemplateProblemKind.NoLaunchpad));

        foreach (var r in t.Routes)
        {
            if (r.Path.Count > PiTemplates.MostOnRoute) found.Add(new(PiTemplateProblemKind.RouteTooLong, r.From, r.To, r.TypeId, r.Path.Count));
            if (r.Path.Zip(r.Path.Skip(1)).Any(h => !t.Links.Any(l => l.Joins(h.First, h.Second))))
                found.Add(new(PiTemplateProblemKind.RouteOffLinks, r.From, r.To, r.TypeId));
        }
        foreach (var l in t.Links)
            if (LinkLoad(t, l, sd, given) is var full && full > 1.0001) found.Add(new(PiTemplateProblemKind.LinkTooSmall, l.A, l.B, Amount: full));
        return [.. found.OrderBy(p => !p.Stops)];
    }

    /// <summary>How much of a link its routes take: 1 is all of it. A level doubles what it carries.</summary>
    public static double LinkLoad(PiTemplate t, PiTemplateLink link, PiStaticData sd, PiTemplateAssumptions given)
    {
        double anHour = 0;
        foreach (var r in t.Routes)
        {
            if (!r.Path.Zip(r.Path.Skip(1)).Any(h => link.Joins(h.First, h.Second))) continue;
            // ⚠️ What an extractor's route says is a cycle's worth of the program it was saved with, and how long
            // that cycle was is nowhere in a template: by what its heads are taken to bring up instead.
            if (sd.KindOf(t.Pins[r.From].TypeId) == PiPinKind.ExtractorControlUnit)
                anHour += t.Pins[r.From].Heads * given.UnitsPerHeadHour * sd.VolumeOf(r.TypeId);
            else if ((CycleOf(r.To) ?? CycleOf(r.From)) is { } seconds) anHour += r.Quantity * sd.VolumeOf(r.TypeId) * 3600 / seconds;
        }
        return anHour / (sd.Link.CubicMetresPerHour * Math.Pow(2, link.Level));

        double? CycleOf(int pin) => sd.KindOf(t.Pins[pin].TypeId) == PiPinKind.Processor && t.Pins[pin].ProductTypeId is { } made
            && sd.SchematicByOutput.TryGetValue(made, out var s) ? s.CycleSeconds : null;
    }
}
