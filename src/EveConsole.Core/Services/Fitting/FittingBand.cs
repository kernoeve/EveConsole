namespace EveConsole.Services;

/// <summary>
/// A band of slots. Named after the game's own grouping rather than after structures, because the
/// same control fits ships: a hull uses High/Mid/Low/Rig and adds Subsystem, a structure uses the
/// same four and adds Service.
/// </summary>
public enum FittingBand
{
    High,
    Mid,
    Low,
    Rig,
    Service,
    Subsystem,
}
