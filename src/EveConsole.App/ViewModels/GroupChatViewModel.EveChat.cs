using System.Collections.ObjectModel;
using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Jabber;
using EveConsole.Services.Messages;
using EveConsole.Services.Online;
using ReactiveUI;

namespace EveConsole.ViewModels;

/// <summary>
/// EVEChat in Group Chat: each server of the online services with its channels. Nobody joins or leaves
/// one: a channel is there for whoever its server lets read it. What only EVEChat has (threads, pictures
/// kept by the server, people named by id, and running it) is worked out in this file.
/// </summary>
public sealed partial class GroupChatViewModel
{
    private const int EveChatPage = 100;

    private readonly EveChatService? _eveChat;
    private readonly GroupDirectory? _directory;
    private readonly Dictionary<long, string> _names = [];
    private readonly Dictionary<long, OnlineCharacter> _chosen = [];

    /// <summary>Opens a conversation with somebody on a server in the Messages tool.</summary>
    public Action<int, OnlineCharacter>? OpenEveChatDirect { get; set; }

    /// <summary>Writes to whoever wrote a message, in the Messages tool.</summary>
    public void MessageAuthor(EveChatSaid said) => OpenEveChatDirect?.Invoke(said.Session.Id, said.Message.Author);

    private void HookEveChat()
    {
        if (_eveChat is null) return;
        _eveChat.Changed       += _ => QueueRefresh();
        _eveChat.UnreadChanged += QueueRefresh;
        _eveChat.Arrived       += (s, m, alert) => OnUi.Post(() => OnEveChatMessage(s, m, alert));
        _eveChat.Updated       += (s, m) => OnUi.Post(() => OnEveChatUpdated(s, m));
        _eveChat.Reread        += s => OnUi.Post(() => { if (SelectedRow is { IsEveChat: true, IsRoom: true } row && row.ServerId == s.Id) _ = OpenSelectedAsync(); });
        _eveChat.Typing        += (s, channel, thread, _, _) => OnUi.Post(() => OnEveChatTyping(s, channel, thread));
    }

    private EveChatSession? EveChatOf(GroupChatRowVm? row) => row is { IsEveChat: true } ? _eveChat?.SessionOf(row.ServerId) : null;

    private void AddEveChatRows(List<GroupChatRowVm> rows)
    {
        foreach (var session in (_eveChat?.Sessions ?? []).Where(s => s.IsThere).OrderBy(s => s.Server.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var state = session.State!;
            rows.Add(new GroupChatRowVm
            {
                Kind = GroupRowKind.EveChatServer, ServerId = session.Id, Text = session.Server.Name,
                Detail = $"{ShellText.NavEveChat} · {EveChatStateText(session)}",
                Dot = session.Link switch { EveChatLink.Live => "green", EveChatLink.Connecting => "amber", EveChatLink.Refused => "red", _ => "grey" },
                Unread = session.UnreadThreads, Reports = state.Reports,
            });
            if (!state.Settings.Enabled) continue;
            foreach (var channel in state.Channels.OrderBy(c => c.Position).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
                rows.Add(new GroupChatRowVm
                {
                    Kind = GroupRowKind.EveChatChannel, ServerId = session.Id, Key = channel.Id, Text = "#" + channel.Name,
                    Dot = session.Link == EveChatLink.Live ? "green" : "grey",
                    Unread = channel.Unread, Mentions = channel.Mentions,
                });
        }
    }

    private static string EveChatStateText(EveChatSession session) => session.Link switch
    {
        EveChatLink.Live       => EveChatText.StateLive,
        EveChatLink.Connecting => EveChatText.StateConnecting,
        EveChatLink.Refused    => EveChatText.StateRefused,
        _                      => EveChatText.StateOff,
    };

    // ── A channel's conversation ──────────────────────────────────────────────

    internal static string RepliesText(int replies) => replies switch
    {
        0 => "",
        1 => EveChatText.OneReply,
        _ => string.Format(CultureInfo.CurrentCulture, EveChatText.Replies, replies),
    };

    /// <summary>An EVEChat message as Group Chat shows it, in its channel or in its thread.</summary>
    internal static GroupLineVm ToEveChatLine(EveChatSaid said, bool inThread = false)
    {
        var (session, m) = (said.Session, said.Message);
        var words   = ChatWords.Shown(m);
        var replies = inThread ? "" : RepliesText(m.Replies);
        if (replies.Length > 0 && session.UnreadIn(m.Id) is > 0 and var unread)
            replies += " · " + string.Format(CultureInfo.CurrentCulture, EveChatText.NewReplies, unread);
        var root = !inThread && m.ThreadId is { } thread ? session.Seen(thread) : null;
        var line = new GroupLineVm(m.Id, m.Author.Name, words.Length > 0 || m.Images.Count == 0 ? words : EveChatText.Picture, ChatTime.Of(m.CreatedAt), "",
            !said.IsOwn && (m.Everyone || m.Mentions.Any(x => x.Id == session.Me.CharacterId)), deleted: EveChatSaid.DeletedAs(m), said: said)
        {
            Avatar      = AvatarOf(session, m.Author),
            ReactTarget = m.Id.ToString(CultureInfo.InvariantCulture),
            MessageId   = m.Id.ToString(CultureInfo.InvariantCulture),
            IsOutgoing  = said.IsOwn,
            CanEdit     = said.IsOwn && m.RemovedBy is null,
            EditedText  = m.EditedAt is not null && m.RemovedBy is null ? EveChatText.Edited : "",
            Thread      = m.ThreadId ?? m.Id,
            InThread    = inThread,
            ThreadText  = replies,
            ReplyText   = inThread || m.ThreadId is null ? "" : string.Format(CultureInfo.CurrentCulture, EveChatText.InThread,
                root is null ? "…" : Short($"{root.Author.Name}: {ChatWords.Line(root, EveChatText.Picture)}")),
        };
        line.SetReactions(m.RemovedBy is null ? EveChatSaid.ReactionsOf(session, m) : null);
        return line;
    }

    private static string Short(string text) => text.Length > 120 ? text[..120] + "…" : text;

    private static AvatarRef AvatarOf(EveChatSession session, OnlineCharacter who) =>
        new(EveChatDmSource.Name, session.Id, who.Id.ToString(CultureInfo.InvariantCulture), who.Name);

    private async Task<bool> OpenEveChatChannelAsync(GroupChatRowVm row)
    {
        if (EveChatOf(row) is not { } session) return false;
        var page = await session.PageAsync(row.Key, null, null, EveChatPage);
        if (!ReferenceEquals(SelectedRow, row)) return false;
        if (page.Value is not { } p) { StatusText = page.Error ?? ""; return true; }

        // ⚠️ What arrived while it was being read is already here.
        foreach (var m in p.Messages) { _names[m.Author.Id] = m.Author.Name; Place(ToEveChatLine(new EveChatSaid(session, m))); }
        ShowOnline(session);
        HasEarlier = p.More;
        if (Thread is { } thread) await thread.LoadAsync();
        return true;
    }

    /// <summary>Puts a line where it goes by its number, or in place of what it was.</summary>
    private void Place(GroupLineVm line)
    {
        var at = Lines.Count;
        while (at > 0 && Lines[at - 1].Id >= line.Id) at--;
        if (at < Lines.Count && Lines[at].Id == line.Id) Lines[at] = line;
        else Lines.Insert(at, line);
    }

    private async Task EveChatLoadEarlierAsync(GroupChatRowVm row)
    {
        if (EveChatOf(row) is not { } session) return;
        var page = await session.PageAsync(row.Key, null, Lines[0].Id, EveChatPage);
        if (!ReferenceEquals(SelectedRow, row)) return;
        if (page.Value is not { } p) { StatusText = page.Error ?? ""; return; }
        foreach (var m in p.Messages.Reverse()) Place(ToEveChatLine(new EveChatSaid(session, m)));
        HasEarlier = p.More;
    }

    private bool IsOpen(EveChatSession s, string channel) => SelectedRow is { IsEveChat: true, IsRoom: true } row && row.ServerId == s.Id && row.Key == channel;

    private void OnEveChatMessage(EveChatSession s, ChatMessage m, bool alert)
    {
        if (s.ChannelOf(m.ChannelId) is null) return;   // Between two people: the Messages tool's.
        _names[m.Author.Id] = m.Author.Name;
        var open     = IsOpen(s, m.ChannelId);
        var inThread = open && Thread?.Take(m) == true;
        if (m.Shown)
        {
            var line = ToEveChatLine(new EveChatSaid(s, m));
            if (open && Lines.All(l => l.Id != m.Id)) Add(line);
            PanelLineArrived?.Invoke(IdentityOf(s, m.ChannelId), line);
        }
        var seen = open && IsBeingLookedAt && (m.Shown || inThread);
        if (seen) _ = MarkOpenReadAsync();
        else if (alert) Ring();
        if (SelectedRow is { Kind: GroupRowKind.EveChatServer } server && server.ServerId == s.Id && m.ThreadId is not null) _ = LoadThreadsAsync(s);
    }

    private static string IdentityOf(EveChatSession s, string channel) => new GroupChatRowVm { Kind = GroupRowKind.EveChatChannel, ServerId = s.Id, Key = channel }.Identity;

    private void OnEveChatUpdated(EveChatSession s, ChatMessage m)
    {
        if (m.Shown && s.ChannelOf(m.ChannelId) is not null) PanelLineReplaced?.Invoke(IdentityOf(s, m.ChannelId), ToEveChatLine(new EveChatSaid(s, m)));
        if (!IsOpen(s, m.ChannelId)) return;
        Thread?.Take(m);
        for (var i = 0; i < Lines.Count; i++)
            if (Lines[i].Id == m.Id) { Lines[i] = ToEveChatLine(new EveChatSaid(s, m)); _editing.Keep(); return; }
    }

    private async Task<(IReadOnlyList<GroupLineVm>, bool)> EveChatPanelLinesAsync(GroupChatRowVm row)
    {
        if (EveChatOf(row) is not { } session || !row.IsRoom) return ([], false);
        var page = await session.PageAsync(row.Key, null, null, EveChatPage);
        return page.Value is { } p ? ([.. p.Messages.Select(m => ToEveChatLine(new EveChatSaid(session, m)))], p.More) : throw new InvalidOperationException(page.Error);
    }

    private async Task MarkEveChatReadAsync(GroupChatRowVm row)
    {
        if (!row.IsRoom || EveChatOf(row) is not { } session) return;
        await session.MarkReadAsync(row.Key);
        if (Thread is { } thread) await thread.MarkReadAsync();
    }

    // ── Writing ───────────────────────────────────────────────────────────────

    /// <summary>A typed text as the server keeps it: with the ids of those chosen by name.</summary>
    private string Keep(string text) => ChatWords.Kept(text, _chosen.Values);

    /// <summary>Somebody was chosen from the list of names, or is in a message being changed.</summary>
    public void NameChosen(OnlineCharacter who) { if (who.Id > 0) _chosen[who.Id] = who; }

    private async Task EveChatSendAsync(EveChatSession session, GroupChatRowVm row, ChatOutgoing message, Action<string> sending) =>
        await message.TogetherAsync(session, async (text, pictures) =>
        {
            var answer = await session.SendAsync(row.Key, Keep(text), pictures);
            if (!answer.Ok) throw new InvalidOperationException(answer.Error);
        }, sending);

    /// <summary>One of this character's messages, being changed.</summary>
    private ChatLineEdit EveChatEdit(EveChatSaid said)
    {
        foreach (var who in said.Message.Mentions) NameChosen(who);
        return new ChatLineEdit(ChatWords.Shown(said.Message), true, EmoteSet.None, async text =>
        {
            var answer = await said.Session.EditAsync(said.Message.Id, Keep(text));
            return answer.Ok ? null : answer.Error ?? "";
        })
        { FindPeople = FindPeopleAsync, PersonChosen = NameChosen };
    }

    /// <summary>Says what the channel open is about, for whoever runs its server. Everything else about it stays.</summary>
    public async Task SetEveChatTopicAsync(string topic)
    {
        if (SelectedRow is not { IsRoom: true } row || EveChatOf(row) is not { } session || session.ChannelOf(row.Key) is not { } channel || ChatChannelEditVm.AsItIs(channel) is not { } edit) return;
        var answer = await session.SaveChannelAsync(channel.Id, edit with { Topic = topic.Trim() });
        StatusText = answer.Error ?? "";
        RefreshDetail();
    }

    private async Task EveChatDeleteAsync(GroupLineVm line)
    {
        if (line.Said is not { } said) return;
        StatusText = "";
        var gone = await said.Session.RemoveAsync(said.Message.Id);
        if (!gone.Ok) StatusText = gone.Error ?? "";
    }

    private async Task EveChatReactAsync(EveChatSaid said, string emoji)
    {
        StatusText = "";
        var mine   = EveChatSaid.ReactionsOf(said.Session, said.Message).Any(r => r.Mine && r.Emoji == emoji);
        var answer = await said.Session.ReactAsync(said.Message.Id, emoji, !mine);
        if (!answer.Ok) StatusText = answer.Error ?? "";
    }

    /// <summary>People whose name begins with, or has in it, what was typed after an @: those who wrote here first, then whoever the server knows.</summary>
    public async Task<IReadOnlyList<OnlineCharacter>> FindPeopleAsync(string typed)
    {
        const int most = 8;
        if (SelectedRow is not { IsRoom: true } row || EveChatOf(row) is not { } session) return [];
        var here = Lines.Concat(Thread?.Lines ?? []).Reverse().Select(l => l.Said?.Message.Author).OfType<OnlineCharacter>()
            .Where(c => c.Id != session.Me.CharacterId && c.Name.Contains(typed, StringComparison.CurrentCultureIgnoreCase)).Distinct().ToList();
        if (session.ChannelOf(row.Key) is { MayModerate: true } && "everyone".StartsWith(typed, StringComparison.OrdinalIgnoreCase)) here.Add(new OnlineCharacter(0, "everyone"));
        if (here.Count < most && typed.Trim().Length >= 2) here.AddRange((await session.PeopleAsync(typed)).Where(p => p.Id != session.Me.CharacterId && here.All(h => h.Id != p.Id)));
        return [.. here.OrderBy(c => !c.Name.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)).Take(most)];
    }

    // ── Who is writing ────────────────────────────────────────────────────────

    private string _typingText = "";
    public string TypingText { get => _typingText; private set { this.RaiseAndSetIfChanged(ref _typingText, value); this.RaisePropertyChanged(nameof(IsSomeoneTyping)); } }
    public bool IsSomeoneTyping => TypingText.Length > 0;

    internal void SayEveChatTyping(GroupChatRowVm row, long? thread)
    {
        if (row.IsRoom && EveChatOf(row) is { } session) _ = session.TypingAsync(row.Key, thread);
    }

    /// <summary>A server and a channel where somebody began to write, or stopped.</summary>
    internal event Action<int, string>? PanelTypingChanged;

    // ⚠️ A channel and its threads each say only who writes there: whoever looks at a channel does not see its threads.
    private void OnEveChatTyping(EveChatSession s, string channel, long? thread)
    {
        if (thread is null) PanelTypingChanged?.Invoke(s.Id, channel);
        if (!IsOpen(s, channel)) return;
        if (thread is null) TypingText = TypingWords(s, channel, null);
        else if (Thread is { } open && open.Id == thread) open.ShowTyping();
    }

    internal string TypingIn(GroupChatRowVm? row) => row is { IsRoom: true } && EveChatOf(row) is { } session ? TypingWords(session, row.Key, null) : "";

    /// <summary>Who is writing: one by name, and more only as several.</summary>
    internal static string TypingWords(EveChatSession session, string channel, long? thread) => session.TypingIn(channel, thread) switch
    {
        []        => "",
        [var one] => string.Format(CultureInfo.CurrentCulture, thread is null ? JabberText.Typing : EveChatText.TypingInThread, one),
        _         => thread is null ? EveChatText.SeveralTyping : EveChatText.SeveralTypingInThread,
    };

    // ── Threads ───────────────────────────────────────────────────────────────

    private EveChatThreadVm? _thread;

    /// <summary>The thread open beside its channel.</summary>
    public EveChatThreadVm? Thread
    {
        get => _thread;
        private set
        {
            this.RaiseAndSetIfChanged(ref _thread, value);
            this.RaisePropertyChanged(nameof(ShowThread));
            this.RaisePropertyChanged(nameof(ShowOccupants));
        }
    }

    public bool ShowThread => Thread is not null && IsEveChatChannel && !IsAddingRooms;
    public bool IsEveChatChannel => SelectedRow is { IsEveChat: true, IsRoom: true };

    public ObservableCollection<EveChatThreadRowVm> Threads { get; } = [];
    private bool _noThreads;
    public bool HasNoThreads { get => _noThreads; private set => this.RaiseAndSetIfChanged(ref _noThreads, value); }

    /// <summary>Opens the thread a message begins or is in.</summary>
    public async Task OpenThreadAsync(GroupLineVm line)
    {
        if (line.Said is not { } said || SelectedRow is not { } row || said.Session.ChannelOf(row.Key) is not { } channel) return;
        if (Thread?.Id == line.Thread) return;
        var root = said.Message;
        if (root.ThreadId is { } id)
        {
            root = said.Session.Seen(id);
            if (root is null)
            {
                var page = await said.Session.PageAsync(row.Key, id, null, 1);
                root = page.Value?.Root;
                if (root is null) { StatusText = page.Error ?? ""; return; }
            }
        }
        await OpenThreadAsync(said.Session, channel, root);
    }

    private async Task OpenThreadAsync(EveChatSession session, ChatChannel channel, ChatMessage root)
    {
        var thread = new EveChatThreadVm(session, channel, root, Keep, EveChatEdit);
        Thread = thread;
        await thread.LoadAsync();
        OnEveChatUpdated(session, session.Seen(root.Id) ?? root);   // Its answers are read now, which the channel says too.
    }

    /// <summary>Opens a thread from the list of them: its channel, with the thread beside it.</summary>
    public async Task OpenThreadAsync(EveChatThreadRowVm chosen)
    {
        if (SelectedRow is not { } server || EveChatOf(server) is not { } session || session.ChannelOf(chosen.Root.ChannelId) is not { } channel) return;
        if (Rows.FirstOrDefault(r => r.Identity == IdentityOf(session, channel.Id)) is not { } row) return;
        SelectedRow = row;
        await OpenThreadAsync(session, channel, chosen.Root);
    }

    public void CloseThread() => Thread = null;

    private async Task LoadThreadsAsync(EveChatSession session)
    {
        if (session.State is not { Settings.Enabled: true }) return;
        var answer = await session.ThreadsAsync();
        if (SelectedRow is not { Kind: GroupRowKind.EveChatServer } row || row.ServerId != session.Id || answer.Value is not { } found) return;
        Threads.Clear();
        foreach (var t in found.Threads)
            if (session.ChannelOf(t.Root.ChannelId) is { } channel) Threads.Add(new EveChatThreadRowVm(t, channel.Name));
        HasNoThreads = Threads.Count == 0;
    }

    // ── What is selected ──────────────────────────────────────────────────────

    public bool ShowEveChatServer => SelectedRow is { Kind: GroupRowKind.EveChatServer } && !IsAddingRooms;

    private bool _canManage;

    /// <summary>This character runs the server, and can say what chat there is.</summary>
    public bool CanManage { get => _canManage; private set => this.RaiseAndSetIfChanged(ref _canManage, value); }

    private string _manageText = EveChatText.Manage;
    public string ManageText { get => _manageText; private set => this.RaiseAndSetIfChanged(ref _manageText, value); }

    /// <summary>What the window for running chat works on.</summary>
    public EveChatAdminViewModel? ManageChat() =>
        SelectedRow is { } row && EveChatOf(row) is { State.Admin: true } session ? new EveChatAdminViewModel(session) : null;

    private void ShowEveChat(GroupChatRowVm row, EveChatSession session)
    {
        var state = session.State;
        ServerState = EveChatStateText(session);
        CanConnect  = false;
        CanManage   = state is { Admin: true };
        ManageText  = state is { Reports: > 0 and var waiting } ? $"{EveChatText.Manage} ({waiting.ToString("N0", CultureInfo.CurrentCulture)})" : EveChatText.Manage;
        ArchiveText = state is null ? "" : state.Settings.KeepDays is { } days ? string.Format(CultureInfo.CurrentCulture, EveChatText.KeptFor, days) : EveChatText.KeptForever;

        if (row.Kind == GroupRowKind.EveChatServer)
        {
            Subtitle = session.Server.Host;
            if (state is { Settings.Enabled: false }) { ServerState = EveChatText.ChatOffAdmin; ArchiveText = ""; }
            return;
        }
        if (session.ChannelOf(row.Key) is not { } channel) return;

        var connected = session.Link != EveChatLink.Refused;
        CanSend    = connected && channel.MayPost;
        CanAttach  = CanSend;
        DraftHint  = string.Format(CultureInfo.CurrentCulture, EveChatText.MessageHint, channel.Name);
        CannotSend = !connected ? EveChatText.StateRefused
                   : channel is { MayPost: false, OpenThreads: true } ? EveChatText.ThreadsOnly
                   : !channel.MayPost ? EveChatText.ErrReadOnly
                   : channel.SlowSeconds > 0 && !channel.MayModerate ? string.Format(CultureInfo.CurrentCulture, EveChatText.SlowModeNote, channel.SlowSeconds)
                   : "";
        Subtitle    = session.Server.Name;
        ChosenAlert = AlertChoices.FirstOrDefault(c => c.Mode == _eveChat!.AlertModeOf(session, channel.Id));
        ShowOnline(session);
    }

    /// <summary>Who is on, on a server that says so. It says only their ids: their names are the game's to give.</summary>
    private void ShowOnline(EveChatSession session)
    {
        var online  = session.Online;
        _names[session.Me.CharacterId] = session.Me.CharacterName;
        var unknown = online.Where(id => !_names.ContainsKey(id)).ToList();
        if (unknown.Count > 0 && _directory is not null) _ = LearnNamesAsync(unknown);

        Occupants.Clear();
        foreach (var who in online.Where(id => _names.GetValueOrDefault(id, "").Length > 0).Select(id => new OnlineCharacter(id, _names[id])).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            Occupants.Add(new JabberOccupantVm(who.Name, "green", "") { Character = who, IrcSelf = who.Id == session.Me.CharacterId, Avatar = AvatarOf(session, who) });
        this.RaisePropertyChanged(nameof(ShowOccupants));
    }

    private async Task LearnNamesAsync(List<long> ids)
    {
        foreach (var id in ids) _names[id] = "";   // Asked for once.
        var found = await _directory!.NamesAsync(ids);
        foreach (var id in ids)
            if (found.GetValueOrDefault(id) is { Length: > 0 } name) _names[id] = name;
        QueueRefresh();
    }
}
