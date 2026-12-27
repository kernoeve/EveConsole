using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Jabber;
using EveConsole.ViewModels;
using static EveConsole.Views.ChatMenus;

namespace EveConsole.Views;

/// <summary>Group Chat. Tells the view model whether it can be seen, because that decides what counts as read.</summary>
public partial class GroupChatView : UserControl
{
    private GroupChatViewModel? _vm;
    private Window? _window;

    public GroupChatView()
    {
        InitializeComponent();

        DraftBox.KeyFirst  += OnDraftKey;
        ThreadBox.KeyFirst += OnThreadKey;
        foreach (var box in new[] { DraftBox, ThreadBox })
        {
            box.FindPeople   = typed => _vm?.FindPeopleAsync(typed) ?? Task.FromResult<IReadOnlyList<EveConsole.Services.Online.OnlineCharacter>>([]);
            box.PersonChosen = who => _vm?.NameChosen(who);
        }
        AddHandler(ChatLineTools.ChosenEvent, OnLineTool);
        // ⚠️ On the way down: a message's text has a menu of its own, which would otherwise be the one to come up.
        foreach (var list in new[] { LineList, ThreadList }) list.AddHandler(ContextRequestedEvent, OnLineMenu, RoutingStrategies.Tunnel);
        ThreadPart.DataContextChanged += (_, _) => Watch(ThreadPart.DataContext as EveChatThreadVm);

        DataContextChanged += (_, _) => Adopt(DataContext as GroupChatViewModel);
    }

    private void Adopt(GroupChatViewModel? vm)
    {
        if (_vm is not null) _vm.ScrollToEndRequested -= ScrollToEnd;

        _vm = vm;
        if (vm is null) return;

        vm.ScrollToEndRequested += ScrollToEnd;
        if (this.IsAttachedToVisualTree()) Arrive();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // Dragged out to another window, it arrives here again with that one.
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null)
        {
            _window.Activated   += OnWindowActivated;
            _window.Deactivated += OnWindowDeactivated;
        }
        ChatPictureVm.AnyShown += OnPictureShown;
        Arrive();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_window is not null)
        {
            _window.Activated   -= OnWindowActivated;
            _window.Deactivated -= OnWindowDeactivated;
        }
        ChatPictureVm.AnyShown -= OnPictureShown;
        _window = null;
        if (_vm is not null) _vm.IsBeingLookedAt = false;
    }

    // ── Pictures in messages ──────────────────────────────────────────────────

    private void OnShowPicture(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ChatPictureVm picture }) picture.Show();
    }

    private void OnOpenPicture(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ChatPictureVm picture } at) _ = PictureViewer.OpenAsync(picture, at);
    }

    /// <summary>A picture arriving grows its line: a chat read at its end stays there, one scrolled back is left alone.</summary>
    private void OnPictureShown()
    {
        if (LineList.Scroll is { } scroll && scroll.Extent.Height - scroll.Offset.Y - scroll.Viewport.Height < ChatPictureVm.MostHeight + 120)
            ScrollToEnd();
    }


    private void Arrive()
    {
        if (_vm is { } vm) vm.IsBeingLookedAt = _window?.IsActive ?? true;
        ScrollToEnd();
    }

    // ⚠️ By which event, not by asking the window: it raises Activated before its IsActive turns true.
    private void OnWindowActivated(object? sender, EventArgs e) { if (_vm is not null) _vm.IsBeingLookedAt = true; }
    private void OnWindowDeactivated(object? sender, EventArgs e) { if (_vm is not null) _vm.IsBeingLookedAt = false; }

    private void ScrollToEnd() => OnUi.Post(() =>
    {
        if (_vm is { Lines.Count: > 0 } vm) LineList.ScrollIntoView(vm.Lines[^1]);
    }, DispatcherPriority.Background);

    /// <summary>Up in an empty box changes this account's latest message, where it stands; Escape stops replying.</summary>
    private void OnDraftKey(object? sender, KeyEventArgs e)
    {
        if (_vm is not { } vm) return;
        if (e is { Key: Key.Up, KeyModifiers: KeyModifiers.None } && DraftBox.Value.Length == 0 && vm.BeginEditLast() is { } line) { e.Handled = true; Changing(line, LineList, DraftBox); }
        else if (e.Key == Key.Escape && vm.HasDraftBar) { e.Handled = true; vm.CancelReply(); }
    }

    /// <summary>Brings a message being changed into sight, and the keyboard back to the box below once that is over.</summary>
    private static void Changing(GroupLineVm line, ListBox list, ChatComposer after)
    {
        if (line.Edit is not { } edit) return;
        edit.Closed += after.Write;
        list.ScrollIntoView(line);
    }

    // ── Right-click: someone in the room, or the room ─────────────────────────

    /// <summary>
    /// Direct Message for anyone else, then whatever the room lets the person do to them. ⚠️ Only lines the room allows
    /// are there at all, worked out when the menu opens, so they are always for the person and room as they are now.
    /// </summary>
    private void OnOccupantMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: JabberOccupantVm person } at || _vm is not { } vm) return;
        e.Handled = true;
        if (person.Character is not null)
        {
            if (!person.IsSelf) Show(at, [Line(GroupChatText.MenuDirectMessage, () => { vm.MessageOccupant(person); return Task.CompletedTask; })]);
            return;
        }
        if (person.IrcMember is not null) { ShowIrcPersonMenu(at, vm, person); return; }

        var rights = vm.RightsOver(person);
        var room = vm.RoomName;
        var lines = new List<Control>();
        if (!person.IsSelf) lines.Add(Line(GroupChatText.MenuDirectMessage, () => { vm.MessageOccupant(person); return Task.CompletedTask; }));

        var admin = new List<Control>();
        if (rights.GiveVoice) admin.Add(Line(GroupChatText.MenuGiveVoice, () => vm.SetRoleAsync(person, "participant")));
        if (rights.TakeVoice) admin.Add(Line(GroupChatText.MenuTakeVoice, () => vm.SetRoleAsync(person, "visitor")));
        if (rights.MakeModerator) admin.Add(Line(GroupChatText.MenuMakeModerator, () => vm.SetRoleAsync(person, "moderator")));
        if (rights.RemoveModerator) admin.Add(Line(GroupChatText.MenuRemoveModerator, () => vm.SetRoleAsync(person, "participant")));
        if (rights.MakeMember) admin.Add(Line(GroupChatText.MenuMakeMember, () => vm.SetAffiliationAsync(person, "member")));
        if (rights.RemoveMember) admin.Add(Line(GroupChatText.MenuRemoveMember, () => vm.SetAffiliationAsync(person, "none")));
        if (rights.MakeAdmin) admin.Add(Line(GroupChatText.MenuMakeAdmin, () => vm.SetAffiliationAsync(person, "admin")));
        if (rights.RemoveAdmin) admin.Add(Line(GroupChatText.MenuRemoveAdmin, () => vm.SetAffiliationAsync(person, "member")));
        if (rights.Kick) admin.Add(Line(GroupChatText.MenuKick, async () =>
        {
            if (await AskAsync(Format(GroupChatText.KickTitle, person.Nick), "", GroupChatText.LabelReason, "", null) is { } reason)
                await vm.SetRoleAsync(person, "none", reason);
        }));
        if (rights.Ban) admin.Add(Line(GroupChatText.MenuBan, async () =>
        {
            if (await AskAsync(Format(GroupChatText.BanTitle, person.Nick), "", GroupChatText.LabelReason, "", null) is not { } reason) return;
            if (await ConfirmAsync(Format(GroupChatText.ConfirmBan, person.Nick, person.Person?.RealJid ?? "", room)))
                await vm.SetAffiliationAsync(person, "outcast", reason);
        }));

        if (lines.Count > 0 && admin.Count > 0) lines.Add(new Separator());
        lines.AddRange(admin);
        Show(at, lines);
    }

    /// <summary>A room's own menu: its topic, inviting, bans, leaving. The room is opened first, as a click would.</summary>
    private void OnRowMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: GroupChatRowVm { IsRoom: true } row } at || _vm is not { } vm) return;
        e.Handled = true;
        vm.SelectedRow = row;
        if (row.IsEveChat)
        {
            if (vm.CanChangeTopic) Show(at, [Line(GroupChatText.MenuChangeTopic, ChangeTopicAsync), Line(EveChatText.Manage, () => { OnManageChat(null, e); return Task.CompletedTask; })]);
            return;
        }
        if (row.IsIrc) { ShowIrcChannelMenu(at, vm, row); return; }

        var rights = vm.RoomRights();
        var room = row.ShownText;
        var lines = new List<Control>();
        if (rights.ChangeTopic) lines.Add(Line(GroupChatText.MenuChangeTopic, async () =>
        {
            if (await AskAsync(Format(GroupChatText.TopicTitle, room), "", GroupChatText.LabelTopic, "", null, vm.Topic) is { Length: > 0 } topic)
                await vm.SetSubjectAsync(topic);
        }));
        if (rights.Invite) lines.Add(Line(GroupChatText.MenuInvite, async () =>
        {
            if (await AskAsync(Format(GroupChatText.InviteTitle, room), "", GroupChatText.LabelInvitee, "name@server", vm.KnownAddresses()) is { Length: > 0 } who)
                await vm.InviteAsync(who, "");
        }));
        if (rights.LiftBan) lines.Add(Line(GroupChatText.MenuLiftBan, async () =>
        {
            var bans = await vm.BansAsync();
            if (bans.Count == 0) { if (!vm.HasStatus) vm.SetStatus(Format(GroupChatText.NoBans, room)); return; }

            var shown = bans.Select(b => b.Reason.Length > 0 ? $"{b.Jid}  ({b.Reason})" : b.Jid).ToList();
            if (await AskAsync(Format(GroupChatText.LiftBanTitle, room), "", GroupChatText.LabelBanned, "", shown) is not { Length: > 0 } picked) return;

            var jid = picked.Split("  (")[0].Trim();
            if (bans.Any(b => b.Jid == jid)) await vm.LiftBanAsync(jid);
            else vm.SetStatus(GroupChatText.PickBanned);
        }));
        if (lines.Count > 0) lines.Add(new Separator());
        lines.Add(Line(JabberText.LeaveRoom, () => vm.LeaveRoomCommand.Execute().ToTask()));
        Show(at, lines);
    }

    /// <summary>
    /// Someone in an IRC channel: Direct Message, then what this person's rank there lets them do. ⚠️ Ranks on IRC are
    /// modes; a server may still refuse, and says so in the status line.
    /// </summary>
    private void ShowIrcPersonMenu(Control at, GroupChatViewModel vm, JabberOccupantVm person)
    {
        var member = person.IrcMember!;
        var lines = new List<Control>();
        if (!person.IsSelf) lines.Add(Line(GroupChatText.MenuDirectMessage, () => { vm.MessageOccupant(person); return Task.CompletedTask; }));
        if (TopLevel.GetTopLevel(this) is Window host)
            lines.Add(Line(IrcText.MenuWhois, () =>
            {
                if (vm.IrcWhois(person) is { } whois) IrcWhoisWindow.ShowFor(whois, host);
                return Task.CompletedTask;
            }));

        var admin = new List<Control>();
        foreach (var (mode, give, take) in vm.IrcRankChoices())
            admin.Add(member.Ranks.Contains(mode)
                ? Line(take, () => vm.IrcSetRankAsync(person, mode, false))
                : Line(give, () => vm.IrcSetRankAsync(person, mode, true)));
        if (vm.IrcCanModerate() && !person.IsSelf)
        {
            admin.Add(Line(GroupChatText.MenuKick, async () =>
            {
                if (await AskAsync(Format(GroupChatText.KickTitle, member.Nick), "", GroupChatText.LabelReason, "", null) is { } reason)
                    await vm.IrcKickAsync(person, reason);
            }));
            admin.Add(Line(GroupChatText.MenuBan, async () =>
            {
                if (await AskAsync(Format(GroupChatText.BanTitle, member.Nick), "", GroupChatText.LabelReason, "", null) is not { } reason) return;
                if (await ConfirmAsync(Format(IrcText.ConfirmBan, member.Nick, member.UserHost.Length > 0 ? member.UserHost : member.Nick, vm.RoomName)))
                    await vm.IrcBanAsync(person, reason);
            }));
        }

        if (lines.Count > 0 && admin.Count > 0) lines.Add(new Separator());
        lines.AddRange(admin);
        Show(at, lines);
    }

    /// <summary>An IRC channel's own menu: its topic, inviting someone, leaving.</summary>
    private void ShowIrcChannelMenu(Control at, GroupChatViewModel vm, GroupChatRowVm row)
    {
        var room = row.ShownText;
        var lines = new List<Control>();
        // ⚠️ Only what the channel lets this person do: +t keeps the topic to operators, +i the inviting.
        if (vm.IrcCanChangeTopic()) lines.Add(Line(GroupChatText.MenuChangeTopic, async () =>
        {
            if (await AskAsync(Format(GroupChatText.TopicTitle, room), "", GroupChatText.LabelTopic, "", null, vm.Topic) is { Length: > 0 } topic)
                await vm.IrcSetTopicAsync(topic);
        }));
        if (vm.IrcCanInvite()) lines.Add(Line(GroupChatText.MenuInvite, async () =>
        {
            if (await AskAsync(Format(GroupChatText.InviteTitle, room), "", IrcText.LabelInviteNick, "", vm.IrcKnownNicks()) is { Length: > 0 } who)
                await vm.IrcInviteAsync(who);
        }));
        if (vm.IrcCanModerate()) lines.Add(Line(GroupChatText.MenuLiftBan, async () =>
        {
            var bans = await vm.IrcBansAsync();
            if (bans.Count == 0) { if (!vm.HasStatus) vm.SetStatus(Format(GroupChatText.NoBans, room)); return; }

            var shown = bans.Select(b => b.SetBy.Length > 0 ? $"{b.Mask}  ({b.SetBy})" : b.Mask).ToList();
            if (await AskAsync(Format(GroupChatText.LiftBanTitle, room), "", GroupChatText.LabelBanned, "", shown) is not { Length: > 0 } picked) return;

            var mask = picked.Split("  (")[0].Trim();
            if (bans.Any(b => b.Mask == mask)) await vm.IrcLiftBanAsync(mask);
            else vm.SetStatus(GroupChatText.PickBanned);
        }));
        // Its settings and lists, for an operator: a window of their own, as there are many.
        if (vm.IrcChannelSettings() is { } settings && TopLevel.GetTopLevel(this) is Window host)
            lines.Add(Line(IrcText.MenuChannelSettings, () => { IrcChannelSettingsWindow.ShowFor(settings, host); return Task.CompletedTask; }));
        lines.AddRange(new List<Control>
        {
            new Separator(),
            Line(JabberText.LeaveRoom, () => vm.LeaveRoomCommand.Execute().ToTask()),
        });
        Show(at, lines);
    }

    private static string Format(string text, params object[] values) => string.Format(System.Globalization.CultureInfo.CurrentCulture, text, values);

    private void OnAddTopic(object? sender, RoutedEventArgs e) => _ = ChangeTopicAsync();

    private async Task ChangeTopicAsync()
    {
        if (_vm is { } vm && await AskAsync(Format(GroupChatText.TopicTitle, vm.Title), "", GroupChatText.LabelTopic, "", null, vm.Topic) is { } topic) await vm.SetEveChatTopicAsync(topic);
    }

    private async Task<string?> AskAsync(string title, string message, string label, string hint, IEnumerable<string>? choices, string text = "") =>
        TopLevel.GetTopLevel(this) is Window owner ? await new AskDialog(title, message, label, hint, choices, text).ShowDialog<string?>(owner) : null;

    private async Task<bool> ConfirmAsync(string message) =>
        // ⚠️ No window means nobody to ask, so nothing that cannot be undone goes ahead.
        TopLevel.GetTopLevel(this) is Window owner && await new ConfirmDialog(message).ShowDialog<bool>(owner);


    // ── What can be done with a message ───────────────────────────────────────

    /// <summary>The message a control under it belongs to.</summary>
    private static T? LineOf<T>(object? sender) where T : class =>
        (sender as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).OfType<T>().FirstOrDefault();

    private void OnLineTool(object? sender, ChatLineActEventArgs e)
    {
        if (e.Line is not GroupLineVm line || _vm is not { } vm) return;
        e.Handled = true;
        switch (e.Act)
        {
            case ChatLineAct.React:  _ = vm.ToggleReactionAsync(line, e.Emoji); break;
            case ChatLineAct.Thread: _ = OpenThreadAsync(line); break;
            case ChatLineAct.Reply:  vm.BeginReply(line); DraftBox.Write(); break;
            case ChatLineAct.Delete: _ = DeleteAsync(vm, line); break;
            case ChatLineAct.More:   ShowLineMenu((Control)e.Source!, line); break;
            case ChatLineAct.Edit when line.InThread: vm.Thread?.BeginEdit(line); Changing(line, ThreadList, ThreadBox); break;
            case ChatLineAct.Edit:   vm.BeginEdit(line); Changing(line, LineList, DraftBox); break;
        }
    }

    private async Task DeleteAsync(GroupChatViewModel vm, GroupLineVm line)
    {
        if (await ConfirmAsync(EveConsole.Localization.JabberText.ConfirmDeleteOwn)) await vm.DeleteOwnAsync(line);
    }

    private void OnCancelReply(object? sender, RoutedEventArgs e) => _vm?.CancelReply();

    private void OnReactionChip(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ReactionChipVm chip } && LineOf<GroupLineVm>(sender) is { } line && _vm is { } vm)
            _ = vm.ToggleReactionAsync(line, chip.Emoji);
    }

    // ── EVEChat: threads, and what can be done with a message ─────────────────

    private EveChatThreadVm? _watching;

    private void Watch(EveChatThreadVm? thread)
    {
        if (_watching is not null) _watching.ScrollToEndRequested -= ScrollThreadToEnd;
        _watching = thread;
        if (thread is not null) thread.ScrollToEndRequested += ScrollThreadToEnd;
    }

    private void ScrollThreadToEnd() => OnUi.Post(() =>
    {
        if (_watching is { Lines.Count: > 0 } thread) ThreadList.ScrollIntoView(thread.Lines[^1]);
    }, DispatcherPriority.Background);

    private async Task OpenThreadAsync(GroupLineVm line)
    {
        if (_vm is not { } vm) return;
        await vm.OpenThreadAsync(line);
        ThreadBox.Write();
    }

    private void OnOpenThread(object? sender, RoutedEventArgs e) { if (LineOf<GroupLineVm>(sender) is { } line) _ = OpenThreadAsync(line); }
    private void OnThreadRow(object? sender, RoutedEventArgs e) { if (LineOf<EveChatThreadRowVm>(sender) is { } row) _ = _vm?.OpenThreadAsync(row); }
    private void OnCloseThread(object? sender, RoutedEventArgs e) => _vm?.CloseThread();

    private void OnThreadKey(object? sender, KeyEventArgs e)
    {
        if (_watching is not { } thread) return;
        if (e is { Key: Key.Up, KeyModifiers: KeyModifiers.None } && ThreadBox.Value.Length == 0 && thread.BeginEditLast() is { } line) { e.Handled = true; Changing(line, ThreadList, ThreadBox); }
        else if (e.Key == Key.Escape) { e.Handled = true; _vm?.CloseThread(); }
    }

    private void OnLineMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (LineOf<GroupLineVm>(e.Source) is not { HasSaid: true } line || IsOnSelection(e)) return;
        e.Handled = true;
        ShowLineMenu((Control)sender!, line);
    }

    private void ShowLineMenu(Control at, GroupLineVm line)
    {
        if (line.Said is not { } said || _vm is not { } vm) return;
        Show(at, ForMessage(this, said, vm.SetStatus, () => vm.MessageAuthor(said)));
    }

    private void OnManageChat(object? sender, RoutedEventArgs e)
    {
        if (_vm?.ManageChat() is { } chat && TopLevel.GetTopLevel(this) is Window owner) new EveChatAdminWindow { DataContext = chat }.Show(owner);
    }

    /// <summary>Opens a link from a message in the browser. Only web addresses ever become links.</summary>
    private void OnOpenLink(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string url } && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
            ExternalLinks.Open(url);
    }
}
