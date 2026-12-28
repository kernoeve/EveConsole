using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Irc;
using EveConsole.Services.Jabber;
using EveConsole.Services.Messages;
using EveConsole.Services.Online;
using ChatMessage = EveConsole.Services.Online.ChatMessage;

namespace EveConsole.Companion;

/// <summary>The rooms of every chat server the PC is on, and everybody's direct messages: to read, and to answer.</summary>
public sealed partial class ChatScreen : ICompanionScreen
{
    private const int Lines = 60;
    private const string Say_ = "say";
    /// <summary>What a page is: see <see cref="DmKey"/>, whose own sources are the direct messages.</summary>
    internal const string JabberRoom = "jabber-room", IrcRoom = "irc-room", EveRoom = "eve-room", EveThread = "eve-thread";

    private readonly JabberService         _jabber;
    private readonly IrcService            _irc;
    private readonly EveChatService        _eve;
    private readonly DirectMessagesService _direct;

    public ChatScreen(JabberService jabber, IrcService irc, EveChatService eve, DirectMessagesService direct)
    {
        (_jabber, _irc, _eve, _direct) = (jabber, irc, eve, direct);
        // Whatever happens on the server makes what was read of it old.
        eve.Arrived += (_, _, _) => Interlocked.Increment(ref _changes);
        eve.Updated += (_, _)    => Interlocked.Increment(ref _changes);
        eve.Reread  += _         => Interlocked.Increment(ref _changes);
    }

    public string Id   => "chat";
    public string Name => PhoneText.Chat;
    public string Icon => "chat";
    public string Heading => ShellText.NavGroupCommunication;

    public Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct) => ask.Page is { } page ? OpenAsync(page, ct) : ListAsync(ct);

    // ── What there is ────────────────────────────────────────────────────────

    private static ScreenRow Row(DmKey key, string name, string? about, int unread, int mentions, string? picture = null, string? at = null) =>
        new(name, about, unread > 0 ? $"{unread:N0}" : null, at, Tone: mentions > 0 ? "warn" : unread > 0 ? "good" : null, Picture: picture, Opens: $"chat/{key.Id}");

    private static string? OneLine(string? text) => text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } line ? line.Length > 90 ? line[..90] + "…" : line : null;

    private static string? At(string saved) => DateTimeOffset.TryParse(saved, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? Say.When(at) : null;

    private async Task<ScreenReply> ListAsync(CancellationToken ct)
    {
        var sections = new List<ScreenSection?>();
        var people   = await _direct.ConversationsAsync(ct).ConfigureAwait(false);
        sections.Add(new(DataText.JabberDirectMessages,
            [.. people.OrderByDescending(p => p.SortAt, StringComparer.Ordinal).Take(30).Select(p => Row(p.Key, p.Name, OneLine(p.LastText), p.Unread, p.Alerts,
                p.Key.Source == EveChatDmSource.Name && _eve.SessionOf(p.Key.ServerId)?.DirectOf(p.Key.Peer) is { } direct ? Say.Portrait(direct.With.Id) : null, At(p.LastAt)))]));

        foreach (var s in _eve.Sessions.Where(s => s.IsThere))
            sections.Add(new(s.Server.Name, [.. (s.State?.Channels ?? []).OrderBy(c => c.Position).Select(c => Row(new(EveRoom, s.Id, c.Id), "#" + c.Name, OneLine(c.Topic), c.Unread, c.Mentions))]));

        // ⚠️ The rooms that are kept, and not those of the connection: with none there is still what was said before.
        var unread = (await _jabber.UnreadAsync(ct).ConfigureAwait(false)).ToDictionary(u => (u.AccountId, u.Conversation));
        var rooms  = (await _jabber.SavedRoomsAsync(ct).ConfigureAwait(false)).ToLookup(r => r.AccountId);
        foreach (var s in _jabber.Sessions)
        {
            var live = s.Rooms.ToDictionary(r => r.Room.RoomJid, r => r.Subject, StringComparer.Ordinal);
            sections.Add(new(s.Account.Name.Length > 0 ? s.Account.Name : s.Account.Address, [.. rooms[s.Account.Id].OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase)
                .Select(r => { var u = unread.GetValueOrDefault((r.AccountId, r.RoomJid)); return Row(new(JabberRoom, r.AccountId, r.RoomJid), NameOf(r), OneLine(live.GetValueOrDefault(r.RoomJid)), u.Count, u.Mentions); })]));
        }

        var unreadIrc = (await _irc.UnreadAsync(ct).ConfigureAwait(false)).ToDictionary(u => (u.ServerId, u.Conversation));
        var channels  = (await _irc.SavedChannelsAsync(ct).ConfigureAwait(false)).ToLookup(c => c.ServerId);
        foreach (var s in _irc.Sessions)
            sections.Add(new(s.DisplayName, [.. channels[s.Server.Id].OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(c =>
            {
                var (key, live) = (s.Fold(c.Name), s.ChannelOf(c.Name));
                var u = unreadIrc.GetValueOrDefault((s.Server.Id, key));
                return Row(new(IrcRoom, s.Server.Id, key), live?.ServerName ?? c.Name, OneLine(live?.Topic), u.Count, u.Mentions);
            })]));

        return new(AppClock.UtcNow, Say.Filled(sections), Find: "here", Empty: PhoneText.ChatNone, AskAgain: 15);
    }

    private static string NameOf(JabberRoom r) => r.Name.Length > 0 ? r.Name : r.RoomJid.Split('@')[0];

    // ── One of them ──────────────────────────────────────────────────────────

    private async Task<ScreenReply> OpenAsync(string page, CancellationToken ct)
    {
        if (DmKey.Parse(page) is not { } key) throw new GoneException();
        var (title, about, rows, cannot) = key.Source switch
        {
            JabberRoom => await JabberAsync(key, ct).ConfigureAwait(false),
            IrcRoom    => await IrcAsync(key, ct).ConfigureAwait(false),
            EveRoom or EveThread => await EveAsync(key, ct).ConfigureAwait(false),
            _          => await DirectAsync(key, ct).ConfigureAwait(false),
        };
        return new(AppClock.UtcNow, rows.Count == 0 ? [] : [new("", rows, "talk")], Title: title, Note: Say.Lines(about, cannot), Empty: PhoneText.ChatQuiet, FromEnd: true, AskAgain: 5,
            Write: cannot is null ? new(PhoneText.ChatHint, CommsText.Send, Say_) : null);
    }

    private sealed record Opened(string Title, string? About, List<ScreenRow> Rows, string? Cannot);

    private static ScreenRow Line(string who, string text, string? at, bool mine, bool named = false, string? picture = null, string? opens = null, string? under = null, IReadOnlyList<ScreenImage>? images = null) =>
        new(who, text, Value: under, Under: at, Tone: mine ? "mine" : named ? "warn" : null, Picture: picture, Opens: opens, Images: images);

    private async Task<Opened> JabberAsync(DmKey key, CancellationToken ct)
    {
        if (_jabber.SessionOf(key.ServerId) is not { } s || (await _jabber.SavedRoomsAsync(ct).ConfigureAwait(false)).Find(r => r.AccountId == key.ServerId && r.RoomJid == key.Peer) is not { } room) throw new GoneException();
        var live = s.Rooms.FirstOrDefault(r => r.Room.RoomJid == key.Peer);
        var said = await _jabber.LoadConversationAsync(key.ServerId, key.Peer, limit: Lines, ct: ct).ConfigureAwait(false);
        await _jabber.MarkReadAsync(key.ServerId, key.Peer, ct).ConfigureAwait(false);
        return new(NameOf(room), OneLine(live?.Subject), [.. said.Select(m => Line(m.Sender, m.Deleted != JabberDeleted.No ? JabberDeleted.Text(m.Deleted, m.DeletedReason) : m.Body, At(m.SentAt), m.IsOutgoing, m.IsMention))],
            s.State == JabberState.Connected && live is { Joined: true } ? null : string.Format(MessagesText.CannotSendNotConnected, NameOf(room)));
    }

    private async Task<Opened> IrcAsync(DmKey key, CancellationToken ct)
    {
        if (_irc.SessionOf(key.ServerId) is not { } s || (await _irc.SavedChannelsAsync(ct).ConfigureAwait(false)).Find(c => c.ServerId == key.ServerId && s.Fold(c.Name) == key.Peer) is not { } channel) throw new GoneException();
        var live = s.ChannelOf(key.Peer);
        var name = live?.ServerName ?? channel.Name;
        var said = await _irc.LoadConversationAsync(key.ServerId, key.Peer, limit: Lines, ct: ct).ConfigureAwait(false);
        await _irc.MarkReadAsync(key.ServerId, key.Peer, ct).ConfigureAwait(false);
        return new(name, OneLine(live?.Topic), [.. said.Select(m => Line(m.Kind == IrcMessageKind.Action ? "* " + m.Sender : m.Sender,
                m.Deleted != JabberDeleted.No ? JabberDeleted.Text(m.Deleted, m.DeletedReason) : m.Body, At(m.SentAt), m.IsOutgoing, m.IsMention))],
            s.State == IrcState.Connected && live is { Joined: true } ? null : string.Format(MessagesText.CannotSendNotConnected, name));
    }

    private async Task<Opened> DirectAsync(DmKey key, CancellationToken ct)
    {
        if (_direct.SourceOf(key) is not { } source) throw new GoneException();
        var known = (await _direct.ConversationsAsync(ct).ConfigureAwait(false)).FirstOrDefault(c => c.Key == key) ?? throw new GoneException();
        var lines = await source.LoadAsync(key, long.MaxValue, Lines, ct).ConfigureAwait(false);
        await source.MarkReadAsync(key, ct).ConfigureAwait(false);
        return new(known.Name, known.Server, [.. lines.Select(l => l.Said is { } eve ? EveLine(eve.Session, eve.Message, null)
                : Line(l.Sender, l.Deleted != JabberDeleted.No ? JabberDeleted.Text(l.Deleted, l.DeletedReason) : l.Body, At(l.SentAt), l.IsOutgoing))],
            known.CannotSend.Length > 0 ? known.CannotSend : null);
    }

    // ── EVEChat ──────────────────────────────────────────────────────────────

    /// <summary>⚠️ What a phone looks at is asked for every few seconds. The server is asked again only when something happened there: it says so.</summary>
    private readonly ConcurrentDictionary<DmKey, (long Changes, DateTimeOffset At, ChatPage Page)> _read = new();
    private long _changes;
    private static readonly TimeSpan GoodFor = TimeSpan.FromMinutes(5);

    private static (string Channel, long? Thread) Where(DmKey key)
    {
        if (key.Source == EveRoom) return (key.Peer, null);
        return key.Peer.Split('/') is [var channel, var root] && ChatWords.TryId(root, out var thread) ? (channel, thread) : throw new GoneException();
    }

    private async Task<Opened> EveAsync(DmKey key, CancellationToken ct)
    {
        var (channel, thread) = Where(key);
        if (_eve.SessionOf(key.ServerId) is not { } s || s.ChannelOf(channel) is not { } c) throw new GoneException();

        var changes = Interlocked.Read(ref _changes);
        if (!_read.TryGetValue(key, out var read) || read.Changes != changes || s.Link != EveChatLink.Live || AppClock.UtcNow - read.At > GoodFor)
        {
            var answer = await s.PageAsync(channel, thread, null, Lines, ct).ConfigureAwait(false);
            if (answer.Value is { } page) _read[key] = read = (changes, AppClock.UtcNow, page);
            else if (read.Page is null) return new("#" + c.Name, null, [], answer.Error);
        }
        if (thread is { } t) await s.MarkThreadReadAsync(t, read.Page.Messages.Count > 0 ? read.Page.Messages[^1].Id : t, ct).ConfigureAwait(false);
        else await s.MarkReadAsync(channel, ct).ConfigureAwait(false);

        IEnumerable<ChatMessage> said = read.Page.Root is { } root ? [root, .. read.Page.Messages] : read.Page.Messages;
        return new(thread is null ? "#" + c.Name : EveChatText.Thread, thread is null ? OneLine(c.Topic) : "#" + c.Name, [.. said.Select(m => EveLine(s, m, thread is null ? channel : null))],
            s.Link != EveChatLink.Live ? string.Format(MessagesText.CannotSendNotConnected, s.Server.Name) : c.MayPost || thread is not null && c.OpenThreads ? null : EveChatText.ErrReadOnly);
    }

    /// <param name="channel">Where it can be opened to answer it; null where it cannot.</param>
    private static ScreenRow EveLine(EveChatSession s, ChatMessage m, string? channel)
    {
        var gone  = EveChatSaid.DeletedAs(m);
        var words = ChatWords.PlainLines(ChatWords.Shown(m));
        var text  = gone != JabberDeleted.No ? JabberDeleted.Text(gone, "") : words;
        var mine  = m.Author.Id == s.Me.CharacterId;
        var under = Say.Dots(gone == JabberDeleted.No ? string.Join(' ', m.Reactions.Select(r => $"{r.Emoji} {r.By.Count:N0}")) : null, channel is null || gone != JabberDeleted.No ? null : m.Replies > 0 ? ChatWords.Replies(m.Replies) : m.ThreadId is null ? EveChatText.MenuThread : EveChatText.Thread);
        return Line(m.Author.Name, text, Say.When(m.CreatedAt), mine, !mine && (m.Everyone || m.Mentions.Any(x => x.Id == s.Me.CharacterId)), Say.Portrait(m.Author.Id),
            channel is null || gone != JabberDeleted.No ? null : $"chat/{new DmKey(EveThread, s.Id, $"{channel}/{m.ThreadId ?? m.Id}").Id}", under.Length > 0 ? under : null,
            gone != JabberDeleted.No || m.Images.Count == 0 ? null : [.. m.Images.Select(i => new ScreenImage($"{s.Id}|{i.Id}", i.Width, i.Height))]);
    }

    /// <summary>⚠️ Its number goes into an address: nothing but what one is made of.</summary>
    [GeneratedRegex("^[A-Za-z0-9_-]{1,80}$")]
    private static partial Regex ImageId { get; }

    /// <summary>The server hands it only to somebody signed in there who may read where it was sent, which is the PC and not the phone.</summary>
    public async Task<byte[]?> ImageAsync(string of, CancellationToken ct) =>
        of.Split('|') is [var server, var image] && int.TryParse(server, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && ImageId.IsMatch(image) && _eve.SessionOf(id) is { } s
            ? await s.PictureAsync(new ChatImage(image, "", 0, 0, 0), ct: ct).ConfigureAwait(false) : null;

    // ── Answering ────────────────────────────────────────────────────────────

    public async Task<ActReply> ActAsync(ActRequest act, CancellationToken ct)
    {
        if (act.Action != Say_ || act.Text is not { Length: > 0 } text || DmKey.Parse(act.Row) is not { } key) throw new GoneException();
        try
        {
            switch (key.Source)
            {
                case JabberRoom:
                    await _jabber.SendAsync(_jabber.SessionOf(key.ServerId) ?? throw new GoneException(), key.Peer, true, text, ct).ConfigureAwait(false);
                    break;
                case IrcRoom:
                    var irc = _irc.SessionOf(key.ServerId) ?? throw new GoneException();
                    // ⚠️ Said as it is written: a line that begins with a slash is a command there, and one of those could leave the channel.
                    var said = await _irc.SendAsync(irc, irc.ChannelOf(key.Peer)?.ServerName ?? key.Peer, text.StartsWith('/') ? "/" + text : text, ct: ct).ConfigureAwait(false);
                    if (said.Length > 0) return new(said);
                    break;
                case EveRoom or EveThread:
                    var (channel, thread) = Where(key);
                    var answer = await (_eve.SessionOf(key.ServerId) ?? throw new GoneException()).SendAsync(channel, text, [], thread, ct: ct).ConfigureAwait(false);
                    if (!answer.Ok) return new(answer.Error, Failed: true);
                    break;
                default:
                    await (_direct.SourceOf(key) ?? throw new GoneException()).SendAsync(key, text, ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex) when (ex is XmppException or IrcException or InvalidOperationException or TimeoutException or IOException) { return new(ex.Message, Failed: true); }
        return new();
    }
}
