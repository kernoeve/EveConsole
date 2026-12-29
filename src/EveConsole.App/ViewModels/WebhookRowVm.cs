using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A named Slack or Discord webhook as its settings list shows it, with whom an alarm sent through it mentions.</summary>
/// <param name="link">The link as it may be shown.</param>
/// <param name="saveMention">Keeps a new id, or refuses it: false, and the old one stays.</param>
public sealed class WebhookRowVm(int id, string name, string link, string mentionId, Func<WebhookRowVm, string, bool> saveMention) : ReactiveObject
{
    public int    Id   { get; } = id;
    public string Name { get; } = name;
    public string Link { get; } = link;

    /// <summary>The user's own member or user id, bare or as the service writes a mention.</summary>
    public string MentionId
    {
        get => mentionId;
        set
        {
            var wanted = (value ?? "").Trim('<', '>', '@', '!', ' ');
            if (wanted != mentionId && saveMention(this, wanted)) mentionId = wanted;
            this.RaisePropertyChanged();
        }
    }
}
