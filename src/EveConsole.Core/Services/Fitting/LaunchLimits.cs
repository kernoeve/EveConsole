namespace EveConsole.Services.Fitting;

/// <summary>
/// How many of a fit's drones can be out. A fit copied from the game or a site says what is in the bay and not what is
/// launched, so they are launched in order for as long as the pilot's skills and the hull's bandwidth carry them, and
/// squadrons for as long as there are tubes. What the fitting tool does when it loads such a fit.
/// </summary>
public static class LaunchLimits
{
    /// <summary>Puts every stack out whole; <see cref="Apply"/> then takes back what is too many.</summary>
    public static void LaunchAll(FitDefinition fit)
    {
        for (var i = 0; i < fit.Drones.Count; i++) fit.Drones[i] = fit.Drones[i] with { Active = fit.Drones[i].Count };
    }

    /// <summary>Recalls what cannot be out, and says whether anything was.</summary>
    public static bool Apply(FitDefinition fit, DogmaEngine engine)
    {
        var data      = engine.Data;
        var stats     = new FitStats(engine);
        var control   = (int)Math.Round(engine.Value(engine.Character, "maxActiveDrones"));
        var bandwidth = stats.DroneBandwidth;
        var tubes     = stats.FighterTubes;
        var slots     = Enum.GetValues<FighterClass>().ToDictionary(c => c, stats.FighterSlots);
        var changed   = false;

        for (var i = 0; i < fit.Drones.Count; i++)
        {
            var drone = fit.Drones[i];
            if (drone.Active == 0) continue;
            int allowed;
            if (FighterAbilities.ClassOf(data, data.Type(drone.TypeId)) is { } squadron)
            {
                var room = tubes > 0 && slots[squadron] > 0;
                if (room) { tubes--; slots[squadron]--; }
                allowed = room ? drone.Active : 0;
            }
            else
            {
                var each = engine.DroneStacks.FirstOrDefault(d => d.Type.Id == drone.TypeId) is { } stack ? engine.Value(stack, "droneBandwidthUsed") : 0;
                allowed = Math.Min(drone.Active, Math.Max(0, control));
                if (each > 0) allowed = Math.Min(allowed, Math.Max(0, (int)Math.Floor(bandwidth / each + 1e-9)));
                control   -= allowed;
                bandwidth -= allowed * each;
            }
            if (allowed == drone.Active) continue;
            fit.Drones[i] = drone with { Active = allowed };
            changed = true;
        }
        return changed;
    }
}
