namespace EveConsole.Models;

/// <summary>A route of the route planner kept under a name: where it stops and how it is planned, not the systems in between, which
/// are worked out again each time it is opened.</summary>
public class SavedRoute
{
    public long   Id           { get; set; }
    public string Name         { get; set; } = "";
    /// <summary>The systems it stops at, in order and separated by commas, the start first. A round trip's return isn't among them.</summary>
    public string Stops        { get; set; } = "";
    public bool   ReturnsToStart { get; set; }
    /// <summary>A <see cref="Services.RoutePreference"/> by name.</summary>
    public string Preference   { get; set; } = "";
    public bool   UseBridges   { get; set; }
    public bool   UseWormholes { get; set; }
    /// <summary>The largest wormhole size the ship needs, in the words the wormhole list uses.</summary>
    public string ShipSize     { get; set; } = "";
    /// <summary>How many jumps it was when saved, to tell when it has become longer.</summary>
    public int    Jumps        { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
