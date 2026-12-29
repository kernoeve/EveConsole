namespace EveConsole.Companion;

/// <summary>What has happened since a phone last asked, for its owner to be told whatever they are doing. Asked and left open until there is some.</summary>
/// <param name="Next">Sent along with the next question, which begins where this answer ends.</param>
/// <param name="Over">The ids of what somebody has seen to since, here or elsewhere: no news any more. ⚠️ Before <paramref name="Items"/>, which may
/// have newer news of the same.</param>
public sealed record NewsReply(string Next, IReadOnlyList<NewsItem> Items, IReadOnlyList<string>? Over = null);

/// <param name="Id">What it is about. Newer news of the same takes its place.</param>
/// <param name="Kind">One of <see cref="NewsKinds"/>.</param>
/// <param name="Opens">The screen about it, "alarms?history" or "chat/…".</param>
/// <param name="Answer">What the button says that puts an end to it, or null when nothing does.</param>
public sealed record NewsItem(string Id, string Kind, string Title, string Text, DateTimeOffset At, string? Opens = null, string? Answer = null);

public sealed record NewsAnswer(string Id);

public static class NewsKinds
{
    public const string Alarm   = "alarm";
    /// <summary>Come up on the Overview: an empty skill queue, jobs to deliver.</summary>
    public const string Alert   = "alert";
    /// <summary>To this person, or naming them.</summary>
    public const string Message = "message";
}
