using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.ViewModels;

/// <summary>What came of sending a destination to the game, in words.</summary>
public static class AutopilotText
{
    public static string Why(AutopilotProblem problem) => problem.NeedsSignIn ? MapText.DestinationNeedsSignIn : problem.Detail;

    /// <summary>Who it went through for, then each it failed for and why, a line apiece.</summary>
    public static string Said(IReadOnlyList<AutopilotOutcome> outcomes, string system, bool addToRoute)
    {
        var lines = new List<string>();
        if (outcomes.Where(o => o.Problem is null).Select(o => o.Character.Name).ToList() is { Count: > 0 } went)
            lines.Add(string.Format(addToRoute ? MapText.WaypointAdded : MapText.DestinationSet, system, string.Join(", ", went)));
        foreach (var o in outcomes)
            if (o.Problem is { } problem) lines.Add(string.Format(MapText.DestinationNotSet, o.Character.Name, Why(problem)));
        return string.Join("\n", lines);
    }
}
