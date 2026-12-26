using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Messages;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.Extensions.DependencyInjection;
using ChatMessage = EveConsole.Services.Online.ChatMessage;

// ── EVEChat ──────────────────────────────────────────────────────────────────
// Guards chat on the online services on its screens, against a made-up server with a live connection:
// a channel in Group Chat with its unread count, formatting, names and pictures, and nothing loaded from
// anywhere else; a name found by typing an @; an answer in a thread beside the channel; what is said while
// looking; a conversation in Messages; a channel on a client panel; an alarm that posts; and the window
// for whoever runs the server.
static partial class Scenarios
{
    private static async Task EveChat()
    {
        var fake = new FakeOnline { HasChat = true, IAmAdmin = true, Picture = RedSquare() };
        fake.Install(OnData.Web);
        var (ann, bo) = (new OnlineCharacter(95_000_011, "Harness Ann"), new OnlineCharacter(95_000_012, "Harness Bo"));
        fake.Others.AddRange([ann, bo]);
        var hall = fake.AddChannel("hall", "Anything at all, politely", moderate: true);
        fake.AddChannel("announcements", mayPost: false);

        var hour = DateTimeOffset.UtcNow.AddHours(-1);
        var plan = fake.Say(hall.Id, ann, "**Tonight** at 19:00, *not* earlier. See https://example.invalid/plan and `/fleet`.\n\n- one\n- two\n\n> as said before\n\n![x](https://example.invalid/track.png) <b>plain</b>", at: hour);
        fake.Say(hall.Id, bo, $"<@{fake.Me.Id}> are you coming? <@{ann.Id}> asks", at: hour.AddMinutes(1));
        fake.Say(hall.Id, bo, "", images: [fake.AddPicture(100, 50)], at: hour.AddMinutes(2));

        await fake.SignInAsync(Ui.Services.GetRequiredService<AppPreferencesService>());
        var chat = Ui.Services.GetRequiredService<EveChatService>();
        await chat.StopAsync();
        chat.Start();
        try
        {
            if (!await Ui.Expect(() => chat.Sessions is [{ Link: EveChatLink.Live }], "chat did not connect", 20)) return;
            var (window, view, vmObj) = await Ui.OpenTool("group_chat");
            if (view is null || window is null || vmObj is not GroupChatViewModel vm) return;
            try
            {
                await ChannelRead(fake, vm, view, window, hall, plan, bo);
                await NameTyped(fake, view, bo);
                await ThreadBeside(fake, vm, view, window, hall, plan, ann);
                await ChatOnAPanel(fake, vm, hall, bo);
                await ChatRun(fake, vm, view, bo);
            }
            finally { Ui.CloseTool("group_chat"); }
            await DirectMessage(fake, bo);
            await AlarmThatPosts(hall);
            Check.That(!OnData.Web.Seen.Any(s => s.Host == "example.invalid"), "something in a message was loaded from another site");
        }
        finally
        {
            await Ui.Services.GetRequiredService<OnlineServices>().SignOutAsync();
            await chat.StopAsync();
            chat.Start();
        }
    }

    /// <summary>What a message's own text says, however it is drawn.</summary>
    private static string Words(Control view) => string.Join("\n", Ui.All<SelectableTextBlock>(view).Where(t => t.IsEffectivelyVisible)
        .Select(t => t.Inlines is { Count: > 0 } parts ? string.Concat(parts.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)) + parts.Text : t.Text));

    private static async Task ChannelRead(FakeOnline fake, GroupChatViewModel vm, Control view, Window window, ChatChannel hall, ChatMessage plan, OnlineCharacter bo)
    {
        GroupChatRowVm? Row() => vm.Rows.FirstOrDefault(r => r.Kind == GroupRowKind.EveChatChannel && r.Key == hall.Id);
        if (!await Ui.Expect(() => Row() is { Unread: 3, Mentions: 1 }, $"the channel is not listed with what is unread: {Row()?.Unread}, {Row()?.Mentions}")) return;
        window.Activate();
        vm.IsBeingLookedAt = true;   // No window is ever in front here.
        vm.SelectedRow = Row();
        await Ui.Expect(() => vm.Lines.Count == 3 && Row() is { HasUnread: false }, $"the channel's messages, read: {vm.Lines.Count}, {Row()?.Unread}");
        await Ui.Settle();
        var shown = Words(view);
        Check.That(shown.Contains("Tonight", StringComparison.Ordinal) && !shown.Contains("**", StringComparison.Ordinal), "a message's formatting is shown as signs");
        Check.That(shown.Contains("<b>plain</b>", StringComparison.Ordinal), "HTML in a message is not shown as it was typed");
        Check.That(shown.Contains("@" + fake.Me.Name, StringComparison.Ordinal) && !shown.Contains("<@", StringComparison.Ordinal), "a name in a message is shown as a number");
        await Ui.Expect(() => vm.Lines[2].Said is not null && Ui.All<Image>(view).Any(i => i.IsVisible && i.Bounds.Width > 90 && i.Source is not null), "a message's picture is not shown");
        await Ui.Expect(() => vm.ShowOccupants && vm.Occupants.Select(o => o.Nick).SequenceEqual(["Harness Ann", "Harness Bo", fake.Me.Name]), $"who is on: {string.Join(", ", vm.Occupants.Select(o => o.Nick))}");
        var code = Ui.All<SelectableTextBlock>(view).SelectMany(t => t.Inlines ?? []).OfType<Avalonia.Controls.Documents.Run>().FirstOrDefault(r => r.Text == "/fleet");
        Check.That(code is not null && code.FontFamily.Name != window.FontFamily.Name, "code in a message is not drawn as code");

        fake.IsTyping(hall.Id, bo);
        await Ui.Expect(() => vm.IsSomeoneTyping && Ui.VisibleText(view).Contains(vm.TypingText, StringComparison.Ordinal), "who is writing is not shown");
        await Ui.Settle();
        Ui.Shot(window, "scenario-evechat-channel");

        fake.Say(hall.Id, bo, "Said while looking");
        await Ui.Expect(() => vm.Lines.Count(l => l.Id == fake.Said[^1].Id) == 1 && !vm.IsSomeoneTyping, "what is said now is not shown once");
        await vm.ToggleReactionAsync(vm.Lines.First(l => l.Id == plan.Id), "👍");
        await Ui.Expect(() => vm.Lines.First(l => l.Id == plan.Id).Reactions is [{ Mine: true }], "a reaction does not show");
    }

    private static async Task NameTyped(FakeOnline fake, Control view, OnlineCharacter bo)
    {
        var box = Ui.Named<TextBox>(view, "DraftBox")!;
        box.Focus();
        box.Text = "Yes, @harness b";
        box.CaretIndex = box.Text.Length;
        var names = Ui.Named<NameList>(view, "DraftNames")!;
        if (!await Ui.Expect(() => Ui.OpenPopups().Any(p => names.GetVisualDescendants().Contains(p) || p.FindAncestorOfType<NameList>() == names), "typing an @ and a name offers nobody")) return;
        var top = TopLevel.GetTopLevel(box)!;
        Avalonia.Headless.HeadlessWindowExtensions.KeyPress(top, Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        await Ui.Expect(() => box.Text?.TrimEnd() == "Yes, @Harness Bo", $"the name chosen is not in the box: {box.Text}");
        box.Text += "**soon**";
        box.CaretIndex = box.Text.Length;
        Avalonia.Headless.HeadlessWindowExtensions.KeyPress(top, Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        await Ui.Expect(() => fake.Said[^1].Author == fake.Me && fake.Said[^1].Body == $"Yes, <@{bo.Id}> **soon**", $"what was sent: {fake.Said[^1].Body}");
        await Ui.Expect(() => string.IsNullOrEmpty(box.Text), "the box still holds what was sent");
    }

    private static async Task ThreadBeside(FakeOnline fake, GroupChatViewModel vm, Control view, Window window, ChatChannel hall, ChatMessage plan, OnlineCharacter ann)
    {
        fake.Say(hall.Id, ann, "Bring something fast", plan.Id);
        await Ui.Expect(() => vm.Lines.First(l => l.Id == plan.Id).ThreadText.Length > 0, "a message with an answer does not say so");
        await vm.OpenThreadAsync(vm.Lines.First(l => l.Id == plan.Id));
        if (!await Ui.Expect(() => vm.ShowThread && vm.Thread!.Lines.Count == 2, $"the thread: {vm.Thread?.Lines.Count}")) return;
        var box = Ui.Named<TextBox>(view, "ThreadBox")!;
        await Ui.Type(box, "I *will*");
        vm.Thread!.AlsoInChannel = true;
        await Ui.Wait(vm.Thread.SendCommand.Execute().ToTask(), "answering in the thread");
        await Ui.Expect(() => fake.Said[^1] is { Shown: true, Body: "I *will*" } m && m.ThreadId == plan.Id, "the answer did not reach the thread");
        await Ui.Expect(() => vm.Thread.Lines.Count == 3 && vm.Lines.Any(l => l.Id == fake.Said[^1].Id), "the answer is not in the thread and in the channel");
        await Ui.Settle();
        Ui.Shot(window, "scenario-evechat-thread");

        var mine = vm.Thread.Lines[^1];
        Check.That(mine.CanDelete && !vm.Thread.Lines[1].IsOutgoing, "the answer is not shown as one's own");
        vm.Thread.BeginEdit(mine);
        await Ui.Type(box, "I will not");
        await Ui.Wait(vm.Thread.SendCommand.Execute().ToTask(), "changing the answer");
        await Ui.Expect(() => vm.Lines.Any(l => l.Id == mine.Id && l.Body == "I will not" && l.EditedText.Length > 0), "the change does not show in the channel");
        await vm.DeleteOwnAsync(vm.Lines.First(l => l.Id == mine.Id));
        await Ui.Expect(() => vm.Lines.First(l => l.Id == mine.Id).Body != "I will not" && !Words(view).Contains("I will not", StringComparison.Ordinal), "a message taken down still shows");

        vm.CloseThread();
        var server = vm.Rows.First(r => r.Kind == GroupRowKind.EveChatServer);
        vm.SelectedRow = server;
        await Ui.Expect(() => vm.ShowEveChatServer && vm.Threads.Count == 1, $"the server's page does not list the thread: {vm.Threads.Count}");
        await Ui.Settle();
        Ui.Shot(window, "scenario-evechat-server");
        await vm.OpenThreadAsync(vm.Threads[0]);
        await Ui.Expect(() => vm.ShowThread && vm.SelectedRow?.Key == hall.Id, "a thread chosen from the list does not open in its channel");
        vm.CloseThread();
    }

    private static async Task ChatOnAPanel(FakeOnline fake, GroupChatViewModel vm, ChatChannel hall, OnlineCharacter bo)
    {
        using var panel = new PanelGroupChatVm(vm, vm.Rows.First(r => r.Key == hall.Id).Identity);
        panel.Start();
        await Ui.Expect(() => panel.Lines.Any(l => l.Body.Contains("Said while looking", StringComparison.Ordinal)), "the panel does not show the channel");
        panel.Draft = "From the panel";
        await Ui.Wait(panel.SendCommand.Execute().ToTask(), "sending from the panel");
        await Ui.Expect(() => panel.Lines.Count(l => l.Id == fake.Said[^1].Id) == 1 && fake.Said[^1].Body == "From the panel", "what the panel sent is not on it once");
        await vm.ToggleReactionAsync(panel.Lines[^1], "🎉");
        await Ui.Expect(() => panel.Lines[^1].Reactions.Count == 1, "a reaction does not show on the panel");
        fake.Say(hall.Id, bo, "To the panel");
        await Ui.Expect(() => panel.Lines[^1].Body == "To the panel", "what is said now is not on the panel");
    }

    private static async Task ChatRun(FakeOnline fake, GroupChatViewModel vm, Control view, OnlineCharacter bo)
    {
        var bad = fake.Said.Last(m => m.Author == bo);
        await Ui.Services.GetRequiredService<EveChatService>().Sessions[0].ReportAsync(bad.Id, new ReportRequest(ReportReason.Abuse, "Look at this"));
        vm.SelectedRow = vm.Rows.First(r => r.Kind == GroupRowKind.EveChatServer);
        await Ui.Click(Ui.Named<Button>(view, "ManageButton"), "running the chat");
        if (!await Ui.Expect(() => Ui.Windows.OfType<EveChatAdminWindow>().Any(), "the window for running chat did not open")) return;
        var admin = Ui.Windows.OfType<EveChatAdminWindow>().First();
        var run   = (EveChatAdminViewModel)admin.DataContext!;
        await Ui.Expect(() => run.Channels.Count == 2 && run.Reports.Count == 1, $"the window shows {run.Channels.Count} channels and {run.Reports.Count} reports");
        await Ui.Settle();
        Ui.Shot(admin, "scenario-evechat-admin-settings");

        await Ui.SelectTab(admin, EveChatText.TabChannels);
        await Ui.Click(Ui.Named<Button>(admin, "NewChannelButton"), "a new channel");
        await Ui.Type(Ui.Named<TextBox>(admin, "ChannelNameBox")!, "officers");
        run.Channel!.Read = ChatChannelEditVm.Rules.First(r => r.Value == ChatRule.Groups);
        await Ui.Settle();
        Ui.Shot(admin, "scenario-evechat-admin-channels");
        await Ui.Click(Ui.Named<Button>(admin, "SaveChannelButton"), "saving the channel");
        await Ui.Expect(() => fake.Channels.Any(c => c.Name == "officers" && c.Rules!.Read == ChatRule.Groups), $"the channel was not made: {run.Status}");
        await Ui.Expect(() => vm.Rows.Any(r => r.Text == "#officers"), "the channel made is not in Group Chat");

        await Ui.SelectTab(admin, run.ReportsTab);
        await Ui.Settle();
        Ui.Shot(admin, "scenario-evechat-admin-reports");
        await Ui.Wait(run.Reports[0].TakeDownCommand.Execute().ToTask(), "taking a message down");
        await Ui.Expect(() => run.Reports.Count == 0 && fake.Said.Single(m => m.Id == bad.Id).RemovedBy == ChatRemoved.Admin, "the message reported is still there");
        admin.Close();
    }

    private static async Task DirectMessage(FakeOnline fake, OnlineCharacter bo)
    {
        var (window, view, vmObj) = await Ui.OpenTool("messages");
        if (view is null || window is null || vmObj is not MessagesViewModel vm) return;
        try
        {
            fake.Say(fake.AddDirect(bo), bo, "A word **between us**, and a picture", images: [fake.AddPicture(100, 50)]);
            MessagesConversationVm? Theirs() => vm.Conversations.FirstOrDefault(c => c.Summary.Key.Source == EveChatDmSource.Name && c.Summary.Name == bo.Name);
            if (!await Ui.Expect(() => Theirs() is { Summary.Unread: 1 }, "the conversation is not listed as unread")) return;
            vm.Open(Theirs()!.Summary.Key, bo.Name);
            await Ui.Expect(() => vm.SelectedTab is { Lines.Count: 1 }, "the conversation does not open");
            var box = Ui.Named<TextBox>(view, "DraftBox")!;
            await Ui.Type(box, "`Seen`");
            Avalonia.Headless.HeadlessWindowExtensions.KeyPress(TopLevel.GetTopLevel(box)!, Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            await Ui.Expect(() => fake.Said[^1].Body == "`Seen`" && vm.SelectedTab!.Lines.Count == 2, $"what was sent: {fake.Said[^1].Body}, {vm.SelectedTab?.Lines.Count} lines");
            await Ui.Settle();
            var shown = Words(view);
            Check.That(shown.Contains("between us", StringComparison.Ordinal) && !shown.Contains("**", StringComparison.Ordinal), "a message's formatting is shown as signs in Messages");
            Ui.Shot(window, "scenario-evechat-direct");
        }
        finally { Ui.CloseTool("messages"); }
    }

    // The channel is chosen from those there are, and kept with the alarm.
    private static async Task AlarmThatPosts(ChatChannel hall)
    {
        var (window, view, vmObj) = await Ui.OpenTool("alarms");
        if (view is null || window is null || vmObj is not AlarmsViewModel vm) return;
        try
        {
            await Ui.Wait(vm.NewCommand.Execute().ToTask(), "a new alarm");
            var condition = vm.Conditions.First(c => c.Condition.Stages == 0);
            vm.SelectedCondition = condition;
            await Ui.Settle();
            if (!Check.That(vm.Actions.Count > 0, "a new alarm has no action")) return;
            var action = vm.Actions[0];
            action.Kind = AlarmActionKind.EveChat;
            Check.That(action.Channels.Any(c => c.ChannelId == hall.Id) && action.Channels.All(c => !c.Name.Contains("announcements", StringComparison.Ordinal)), $"the channels to post in: {string.Join(", ", action.Channels)}");
            action.Channel = action.Channels.First(c => c.ChannelId == hall.Id);
            Check.That(action.ToConfigJson().Contains(hall.Id, StringComparison.Ordinal), "the channel chosen is not kept with the alarm");
            await Ui.Settle();
            Ui.Shot(window, "scenario-evechat-alarm");
        }
        finally { Ui.CloseTool("alarms"); }
    }
}
