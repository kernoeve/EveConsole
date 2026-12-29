namespace EveConsole.Services.Pi;

/// <summary>What a link between two structures takes, from its SDE type: so much, so much more a
/// kilometre, and more again for each upgrade.</summary>
public sealed record PiLinkLoad(double Cpu, double Power, double CpuPerKm, double PowerPerKm, double CpuLevelFactor, double PowerLevelFactor)
{
    /// <summary>The SDE's figures, for a database without them.</summary>
    public static readonly PiLinkLoad Default = new(15, 10, 0.2, 0.15, 1.4, 1.2);

    /// <summary>What a link that has not been upgraded carries.</summary>
    public double CubicMetresPerHour { get; init; } = 1_250;
}

/// <summary>
/// CPU and powergrid used on a colony against what its command center gives.
///
/// <para>Structures and extractor heads are the SDE's own figures. A link's length is worked out
/// from where its ends stand and the planet's radius. ⚠️ How an upgraded link's use grows is not
/// documented: the SDE carries a factor for it, taken here as the power the level is raised to,
/// and a colony with one says its figures are an estimate.</para>
/// </summary>
public sealed record PiCapacity(double CpuUsed, double Cpu, double PowerUsed, double Power, bool IsEstimate)
{
    public double CpuSpare   => Cpu - CpuUsed;
    public double PowerSpare => Power - PowerUsed;
    public double CpuShare   => Cpu > 0 ? CpuUsed / Cpu : 0;
    public double PowerShare => Power > 0 ? PowerUsed / Power : 0;

    /// <summary>Which is nearer its limit, and so runs out first as the colony grows.</summary>
    public bool CpuFirst => CpuShare >= PowerShare;

    /// <summary>Null when the SDE's figures for the structures have not been read.</summary>
    /// <param name="planetRadius">In metres; 0 when unknown, which leaves out what links take for their length.</param>
    public static PiCapacity? For(PiColonyLayout layout, PiStaticData sd, double planetRadius)
    {
        double cpu = 0, power = 0;
        var known = false;
        foreach (var p in layout.Pins)
        {
            if (!sd.PinTypes.TryGetValue(p.TypeId, out var t)) continue;
            known |= t.Cpu > 0 || t.Power > 0;
            var heads = p.Extractor?.HeadCount ?? 0;
            cpu   += t.Cpu   + heads * t.HeadCpu;
            power += t.Power + heads * t.HeadPower;
        }
        if (!known) return null;

        var pins = layout.Pins.ToDictionary(p => p.PinId);
        foreach (var l in layout.Links)
        {
            if (!pins.TryGetValue(l.SourcePinId, out var a) || !pins.TryGetValue(l.DestinationPinId, out var b)) continue;
            var km = planetRadius / 1000 * Angle(a, b);
            cpu   += sd.Link.Cpu   + sd.Link.CpuPerKm   * km * Math.Pow(l.LinkLevel + 1, sd.Link.CpuLevelFactor);
            power += sd.Link.Power + sd.Link.PowerPerKm * km * Math.Pow(l.LinkLevel + 1, sd.Link.PowerLevelFactor);
        }

        var (cpuMax, powerMax) = PiCommandCenter.At(layout.UpgradeLevel);
        return new PiCapacity(cpu, cpuMax, power, powerMax, layout.Links.Any(l => l.LinkLevel > 0) || planetRadius <= 0 && layout.Links.Count > 0);
    }

    /// <summary>The angle between two pins seen from the planet's middle, in radians. Latitude is
    /// from the pole.</summary>
    private static double Angle(PiLayoutPin a, PiLayoutPin b)
        => Math.Acos(Math.Clamp(Math.Cos(a.Latitude) * Math.Cos(b.Latitude)
                              + Math.Sin(a.Latitude) * Math.Sin(b.Latitude) * Math.Cos(a.Longitude - b.Longitude), -1, 1));
}
