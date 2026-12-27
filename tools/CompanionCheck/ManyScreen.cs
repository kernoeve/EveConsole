using EveConsole.Companion;
using EveConsole.Services;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>A screen of these checks' own, with more choices than a phone has room for side by side.</summary>
internal sealed class ManyScreen : ICompanionScreen
{
    public const string Name_ = "many";

    public string Id      => Name_;
    public string Name    => "Many";
    public string Icon    => "item";
    public string Heading => "Checks";

    public Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var show = ask.Show ?? "1";
        return Task.FromResult(new ScreenReply(AppClock.UtcNow, [new("", [new($"Shows {show}")])], Show: show, Choices: [.. Enumerable.Range(1, 12).Select(n => new ScreenChoice($"{n}", $"Choice {n}"))]));
    }

    public Task<ActReply> ActAsync(ActRequest act, CancellationToken ct) => throw new GoneException();
}
