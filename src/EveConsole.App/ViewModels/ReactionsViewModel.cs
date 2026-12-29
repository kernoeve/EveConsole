using EveConsole.Services;
using EveConsole.Services.Jabber;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>The reactions to one comment or document, shown and chosen as those to a chat message are.</summary>
/// <param name="now">What it has, or null from a server without reactions.</param>
/// <param name="say">Shows why one was not taken.</param>
public sealed class ReactionsViewModel(string id, IReadOnlyList<OnlineReaction>? now, Func<CommunityService?> community, Action<string> say) : ReactiveObject
{
    private bool _sending;

    public bool CanReact { get; } = now is not null;

    private IReadOnlyList<ReactionChipVm> _chips = Chipped(now ?? []);
    public IReadOnlyList<ReactionChipVm> Chips { get => _chips; private set => this.RaiseAndSetIfChanged(ref _chips, value); }

    /// <summary>Adds this character's, or takes it back when it is there.</summary>
    public async Task ToggleAsync(string emoji)
    {
        if (!CanReact || _sending || community() is not { } to) return;
        _sending = true;
        try
        {
            var answer = await to.ReactAsync(id, emoji, !Chips.Any(c => c.Mine && c.Emoji == emoji));
            say(answer.Error ?? "");
            if (answer.Value is { } all) Chips = Chipped(all.Reactions);
        }
        finally { _sending = false; }
    }

    private static List<ReactionChipVm> Chipped(IReadOnlyList<OnlineReaction> reactions) =>
        [.. reactions.Select(r => new ReactionChipVm(new JabberReactionCount(r.Emoji, r.Count, r.Count > r.Who.Count ? [.. r.Who, $"+{r.Count - r.Who.Count:N0}"] : r.Who, r.Mine)))];
}
