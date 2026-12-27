using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>How <see cref="IndustryJobBrowser"/>'s jobs read, for each of the screens that lists them.</summary>
public static class IndustryJobWords
{
    /// <summary>An activity, from the name the query gives it. One the query has no name for arrives as its number and is shown as that.</summary>
    public static string Activity(string activity) => activity switch
    {
        "Manufacturing" => IndustryText.ActivityManufacturing,
        "TE Research"   => IndustryText.ActivityTeResearch,
        "ME Research"   => IndustryText.ActivityMeResearch,
        "Copying"       => IndustryText.ActivityCopying,
        "Invention"     => IndustryText.ActivityInvention,
        "Reverse Eng."  => IndustryText.ActivityReverseEngineering,
        "Reactions"     => IndustryText.ActivityReactions,
        _               => activity,
    };

    /// <summary>A job status as the grid shows it, from ESI's word. One this does not know is
    /// shown as ESI's word, capitalised.</summary>
    public static string Status(string status) => status switch
    {
        "active"    => IndustryText.JobStatusActive,
        "paused"    => IndustryText.JobStatusPaused,
        "ready"     => IndustryText.JobStatusReady,
        "delivered" => IndustryText.JobStatusDelivered,
        "cancelled" => IndustryText.JobStatusCancelled,
        "reverted"  => IndustryText.JobStatusReverted,
        ""          => "",
        _           => char.ToUpper(status[0]) + status[1..],
    };
}
