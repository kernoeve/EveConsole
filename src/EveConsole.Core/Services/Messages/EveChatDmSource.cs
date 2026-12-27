using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services.Jabber;
using EveConsole.Services.Online;

namespace EveConsole.Services.Messages;

/// <summary>
/// EVEChat's direct messages for the Messages window. Channels are Group Chat's.
///
/// <para>A conversation is keyed by the other character's id. Everything is read from the server each
/// time: nothing said is kept here.</para>
/// </summary>
public sealed class EveChatDmSource : IDmSource
{
    public const string Name = "evechat";

    private readonly EveChatService _service;

    public string Source => Name;

    public event Action? Changed;
    public event Action? UnreadChanged;
    public event Action<DmKey, DmLine, bool>? Arrived;
    public event Action<DmKey>? Edited;
    public event Action<DmKey>? ReactionsChanged { add { } remove { } }   // A reaction changes the message: see LineChanged.
    public event Action<DmKey, bool>? Typing;
    public event Action<DmKey, DmLine>? LineChanged;

    public EveChatDmSource(EveChatService service)
    {
        _service = service;
        _service.Changed       += _ => Changed?.Invoke();
        _service.UnreadChanged += () => UnreadChanged?.Invoke();
        _service.Arrived       += OnArrived;
        _service.Updated       += (s, m) =>
        {
            if (KeyOf(s, m.ChannelId) is { } key) LineChanged?.Invoke(key, ToLine(s, m));
        };
        _service.Reread        += s => { foreach (var d in s.State?.Directs ?? []) Edited?.Invoke(KeyOf(s, d)); };
        _service.Typing        += (s, channel, thread, _, typing) =>
        {
            if (thread is null && KeyOf(s, channel) is { } key) Typing?.Invoke(key, typing);
        };
    }

    private static DmKey KeyOf(EveChatSession s, ChatDirect d) => KeyOf(s, d.With.Id);
    private static DmKey KeyOf(EveChatSession s, long character) => new(Name, s.Id, character.ToString(CultureInfo.InvariantCulture));
    private static DmKey? KeyOf(EveChatSession s, string channel) => s.DirectOf(channel) is { } d ? KeyOf(s, d) : null;

    /// <summary>⚠️ The first message of a new conversation comes before the conversation is known here: who it is with is who wrote it.</summary>
    private void OnArrived(EveChatSession s, ChatMessage m, bool alert)
    {
        if (s.ChannelOf(m.ChannelId) is not null) return;
        var key = KeyOf(s, m.ChannelId) ?? (m.Author.Id == s.Me.CharacterId ? null : KeyOf(s, m.Author.Id));
        if (key is not null && m.ThreadId is null) Arrived?.Invoke(key, ToLine(s, m), alert);
    }

    private static DmLine ToLine(EveChatSession s, ChatMessage m) => new(
        m.Id, m.Author.Name, ChatWords.Shown(m), At(m.CreatedAt), m.Author.Id == s.Me.CharacterId,
        EveChatSaid.DeletedAs(m), Target: m.Id.ToString(CultureInfo.InvariantCulture))
    {
        Said = new EveChatSaid(s, m),
    };

    /// <summary>As every service here writes a time, so that they sort together.</summary>
    internal static string At(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private (EveChatSession Session, long Peer) Of(DmKey key) => _service.SessionOf(key.ServerId) is { } s && ChatWords.TryId(key.Peer, out var peer)
        ? (s, peer)
        : throw new InvalidOperationException(string.Format(MessagesText.CannotSendNotConnected, ShellText.NavEveChat));

    public Task<IReadOnlyList<DmSummary>> ConversationsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DmSummary>>(
        [.. _service.Sessions.Where(s => s.IsThere).SelectMany(s => s.State!.Directs.Where(d => d.LastId > 0).Select(d => Describe(KeyOf(s, d), d.With.Name)))]);

    public DmSummary Describe(DmKey key, string name)
    {
        var said = new DmSummary(key, name, "", ShellText.NavEveChat);
        if (_service.SessionOf(key.ServerId) is not { } s || !ChatWords.TryId(key.Peer, out var peer))
            return said with { CannotSend = string.Format(MessagesText.CannotSendNotConnected, ShellText.NavEveChat) };

        var direct = s.DirectWith(peer);
        return said with
        {
            Name     = direct?.With.Name ?? name,
            Server   = s.Server.Name,
            Presence = s.IsOnline(peer) switch { true => DmPresence.Online, false => DmPresence.Offline, _ => DmPresence.Unknown },
            LastText = direct is null ? "" : direct.LastBody.Length > 0 || direct.LastId == 0 ? ChatWords.Plain(ChatWords.Shown(direct.LastBody, [direct.With, new(s.Me.CharacterId, s.Me.CharacterName)])) : EveChatText.Picture,
            LastAt   = direct?.LastAt is { } at ? At(at) : "",
            Unread   = direct?.Unread ?? 0,
            Alerts   = direct?.Unread ?? 0,
            CanAttach     = true,
            MostFileBytes = s.State?.Limits.MaxImageBytes ?? 0,
            CannotSend    = direct is { Blocked: true } ? EveChatText.ErrYouBlocked
                          : s.State is { Settings.Directs: false } ? EveChatText.ErrDirectsOff
                          : s.Link is EveChatLink.None or EveChatLink.Refused ? string.Format(MessagesText.CannotSendNotConnected, s.Server.Name)
                          : "",
        };
    }

    /// <summary>Who can be written to: those there have been words with, and where the server says who is on, those it has named here.</summary>
    public IReadOnlyList<DmPerson> OnlinePeople() =>
        [.. _service.Sessions.Where(s => s.IsThere && s.State!.Settings.Directs).SelectMany(s => s.State!.Directs.Where(d => !d.Blocked && s.IsOnline(d.With.Id) == true).Select(d => PersonOf(s, d.With)))];

    private static DmPerson PersonOf(EveChatSession s, OnlineCharacter who) => new(KeyOf(s, who.Id), who.Name, s.Server.Name, ShellText.NavEveChat)
    {
        Presence = s.IsOnline(who.Id) switch { true => DmPresence.Online, false => DmPresence.Offline, _ => DmPresence.Unknown },
    };

    /// <summary>Anyone by name on every server there is, connected or not.</summary>
    public async Task<IReadOnlyList<DmPerson>> FindAsync(string words, CancellationToken ct = default)
    {
        if (words.Trim().Length < 2) return [];
        var found = await Task.WhenAll(_service.Sessions.Where(s => s is { IsThere: true, Link: EveChatLink.Live } && s.State!.Settings.Directs)
            .Select(async s => (await s.PeopleAsync(words, ct)).Where(p => p.Id != s.Me.CharacterId).Select(p => PersonOf(s, p)).Concat(Self(s, words))));
        return [.. found.SelectMany(f => f)];
    }

    /// <summary>One's own name finds oneself, to keep notes with. ⚠️ Not from the server: one that has never heard of it still knows who is asking.</summary>
    private static IEnumerable<DmPerson> Self(EveChatSession s, string words) =>
        s.Me.CharacterName.Contains(words.Trim(), StringComparison.CurrentCultureIgnoreCase)
            ? [new DmPerson(KeyOf(s, s.Me.CharacterId), s.Me.CharacterName, s.Server.Name, EveChatText.NotesToSelf)] : [];

    public async Task<IReadOnlyList<DmLine>> LoadAsync(DmKey key, long beforeId, int limit, CancellationToken ct = default)
    {
        var (s, peer) = Of(key);
        if (s.DirectWith(peer) is not { LastId: > 0 } direct) return [];
        var page = await s.PageAsync(direct.Id, null, beforeId is > 0 and < long.MaxValue ? beforeId : null, limit, ct);
        return page.Value is { } p ? [.. p.Messages.Select(m => ToLine(s, m))] : throw new InvalidOperationException(page.Error);
    }

    public Task MarkReadAsync(DmKey key, CancellationToken ct = default) =>
        _service.SessionOf(key.ServerId) is { } s && ChatWords.TryId(key.Peer, out var peer) && s.DirectWith(peer) is { } d ? s.MarkReadAsync(d.Id, ct) : Task.CompletedTask;

    public bool CanEditMessages => true;

    private async Task<(EveChatSession Session, string Channel)> OpenAsync(DmKey key, CancellationToken ct)
    {
        var (s, peer) = Of(key);
        var direct = await s.OpenDirectAsync(peer, ct);
        return direct.Value is { } d ? (s, d.Id) : throw new InvalidOperationException(direct.Error);
    }

    private static T Good<T>(OnlineAnswer<T> answer) where T : class => answer.Value ?? throw new InvalidOperationException(answer.Error);

    public Task SendAsync(DmKey key, string text, CancellationToken ct = default) => SendAsync(key, text, new XmppSendExtras(), ct);

    /// <summary>Sends, corrects, or answers. ⚠️ An answer here quotes what it is to: a conversation of two has no need of threads.</summary>
    public Task SendAsync(DmKey key, string text, XmppSendExtras extras, CancellationToken ct = default) => SendAsync(key, text, extras, [], ct);

    public EveChatSession? EveChatOf(DmKey key) => _service.SessionOf(key.ServerId);

    public async Task SendAsync(DmKey key, string text, XmppSendExtras extras, IReadOnlyList<string> pictures, CancellationToken ct = default)
    {
        var (s, channel) = await OpenAsync(key, ct);
        if (ChatWords.TryId(extras.ReplaceId, out var was)) { Good(await s.EditAsync(was, ChatWords.Kept(text, s.Seen(was)?.Mentions ?? []), ct)); return; }
        if (ChatWords.TryId(extras.ReplyId, out var to) && s.Seen(to) is { } answered)
            text = string.Join('\n', answered.Body.Split('\n').Take(3).Select(l => "> " + l)) + "\n\n" + text;
        Good(await s.SendAsync(channel, text, pictures, ct: ct));
    }

    public async Task DeleteOwnAsync(DmKey key, string ownId, CancellationToken ct = default)
    {
        if (ChatWords.TryId(ownId, out var id)) Good(await Of(key).Session.RemoveAsync(id, ct));
    }

    public Task<Dictionary<string, List<JabberReactionCount>>> ReactionsAsync(DmKey key, IReadOnlyCollection<string> targets, CancellationToken ct = default)
    {
        var s = _service.SessionOf(key.ServerId);
        return Task.FromResult(targets.Select(t => (t, Message: ChatWords.TryId(t, out var id) ? s?.Seen(id) : null))
            .Where(x => x.Message is { Reactions.Count: > 0 }).ToDictionary(x => x.t, x => EveChatSaid.ReactionsOf(s!, x.Message!)));
    }

    /// <summary>Sends this person's whole set of reactions to a message: here, each emoji added or taken off since.</summary>
    public async Task ReactAsync(DmKey key, string target, IReadOnlyList<string> emojis, CancellationToken ct = default)
    {
        var (s, _) = Of(key);
        if (!ChatWords.TryId(target, out var id) || s.Seen(id) is not { } message) return;
        await EveChatSaid.ReactAsync(s, message, emojis, ct);
    }

    public Task SetTypingAsync(DmKey key, bool typing, CancellationToken ct = default) =>
        typing && _service.SessionOf(key.ServerId) is { } s && ChatWords.TryId(key.Peer, out var peer) && s.DirectWith(peer) is { } d ? s.TypingAsync(d.Id, null, ct) : Task.CompletedTask;

    public async Task SendFileAsync(DmKey key, Stream content, string fileName, long size, string contentType, CancellationToken ct = default)
    {
        var (s, channel) = await OpenAsync(key, ct);
        var picture = await EveChatSaid.UploadAsync(s, content, ct);
        Good(await s.SendAsync(channel, "", [picture.Id], ct: ct));
    }

    public Task AddContactAsync(DmKey key, CancellationToken ct = default) => Task.CompletedTask;
    public Task RemoveContactAsync(DmKey key, CancellationToken ct = default) => Task.CompletedTask;

    public string MyName(int serverId) => _service.SessionOf(serverId)?.Me.CharacterName ?? "";
}
