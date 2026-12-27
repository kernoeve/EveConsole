using System.Globalization;
using System.Reactive.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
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
                await ChannelRead(fake, vm, view, window, hall, plan, ann, bo);
                await NameTyped(fake, view, bo);
                await EmojisPicked(view);
                await EnterChosen(fake, view);
                await Announced(fake, view, window, vm, bo);
                await Written(fake, view, window, vm);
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

    private static async Task ChannelRead(FakeOnline fake, GroupChatViewModel vm, Control view, Window window, ChatChannel hall, ChatMessage plan, OnlineCharacter ann, OnlineCharacter bo)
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
        await Ui.Expect(() => vm.IsSomeoneTyping && Ui.VisibleText(view).Contains(vm.TypingText, StringComparison.Ordinal) && vm.TypingText == string.Format(CultureInfo.CurrentCulture, JabberText.Typing, bo.Name), $"who is writing is not shown: {vm.TypingText}");
        fake.IsTyping(hall.Id, ann, plan.Id);
        fake.IsTyping(hall.Id, bo);
        await Ui.Settle();
        Check.That(vm.TypingText.Contains(bo.Name, StringComparison.Ordinal), $"somebody writing in a thread is shown in its channel: {vm.TypingText}");
        fake.IsTyping(hall.Id, ann);
        await Ui.Expect(() => vm.TypingText == EveChatText.SeveralTyping, $"two people writing: {vm.TypingText}");
        await Ui.Settle();
        Ui.Shot(window, "scenario-evechat-channel");

        fake.Say(hall.Id, bo, "Said while looking");
        await Ui.Expect(() => vm.Lines.Count(l => l.Id == fake.Said[^1].Id) == 1 && !vm.TypingText.Contains(bo.Name, StringComparison.Ordinal) && vm.TypingText != EveChatText.SeveralTyping, "what is said now is not shown once, or its writer still writes");
        await vm.ToggleReactionAsync(vm.Lines.First(l => l.Id == plan.Id), "👍");
        await Ui.Expect(() => vm.Lines.First(l => l.Id == plan.Id).Reactions is [{ Mine: true }], "a reaction does not show");
    }

    private static async Task NameTyped(FakeOnline fake, Control view, OnlineCharacter bo)
    {
        var writing = Ui.Named<ChatComposer>(view, "DraftBox")!;
        var box     = writing.Box;
        box.Focus();
        await Letters(box, "Yes, @harness b");
        var names = Ui.All<NameList>(writing).First();
        if (!await Ui.Expect(() => Ui.OpenPopups().Any(p => names.GetVisualDescendants().Contains(p) || p.FindAncestorOfType<NameList>() == names), "typing an @ and a name offers nobody")) return;
        Press(box, Key.Enter);
        await Ui.Expect(() => box.Text?.TrimEnd() == "Yes, @Harness Bo", $"the name chosen is not in the box: {box.Text}");
        Press(box, Key.B, RawInputModifiers.Control);
        await Letters(box, "soon");
        await Ui.Expect(() => box.Text == "Yes, @Harness Bo soon", $"bold written with its key: {box.Text}");
        Press(box, Key.Enter);
        await Ui.Expect(() => fake.Said[^1].Author == fake.Me && fake.Said[^1].Body == $"Yes, <@{bo.Id}> **soon**", $"what was sent: {fake.Said[^1].Body}");
        await Ui.Expect(() => string.IsNullOrEmpty(box.Text), "the box still holds what was sent");
    }

    // By the mouse, from the list the icon opens and from the one that comes up while a code is typed.
    private static async Task EmojisPicked(Control view)
    {
        var writing = Ui.Named<ChatComposer>(view, "DraftBox")!;
        var box     = writing.Box;
        box.Focus();
        await Letters(box, "Well done");
        await Ui.PointerClick(Ui.Named<Button>(writing, "EmojiButton"), "the emoji icon");
        ReactionPicker? Picker() => Ui.OpenPopups().SelectMany(p => p.Child?.GetVisualDescendants().OfType<ReactionPicker>() ?? []).FirstOrDefault();
        if (!await Ui.Expect(() => Picker() is not null, "the emoji icon opens nothing")) return;
        var cell = Picker()!.GetVisualDescendants().OfType<Button>().Last(b => b is { IsEffectivelyVisible: true, DataContext: ReactionCell });
        var one  = (string)cell.Content!;
        await Ui.PointerClick(cell, "an emoji in the list");
        await Ui.Expect(() => box.Text == "Well done" + one && writing.Value == box.Text && Picker() is null, $"an emoji clicked is not in the message: {box.Text}, {writing.Value}");
        await Letters(box, " :tad");
        var names = Ui.All<NameList>(writing).First();
        if (!await Ui.Expect(() => names.IsOpen, "a code typed offers no emoji")) return;
        await Ui.PointerClick(Ui.OpenPopups().SelectMany(p => p.Child?.GetVisualDescendants().OfType<Border>() ?? []).First(b => b.Classes.Contains("suggest")), "an emoji offered for its code");
        await Ui.Expect(() => box.Text == $"Well done{one} 🎉", $"an emoji offered and clicked is not in the message: {box.Text}");
        await TopLevel.GetTopLevel(view)!.Clipboard!.SetTextAsync("!");
        box.Paste();
        await Ui.Expect(() => box.Text == $"Well done{one} 🎉!", $"text pasted is not in the message: {box.Text}");
        box.SelectAll();
        Press(box, Key.Back);
    }

    // A new line for whoever writes several, in every box and until it is changed back.
    private static async Task EnterChosen(FakeOnline fake, Control view)
    {
        var writing = Ui.Named<ChatComposer>(view, "DraftBox")!;
        var box     = writing.Box;
        EnterKeyButton? Choice() => Ui.All<EnterKeyButton>(writing).SingleOrDefault(b => b.IsEffectivelyVisible);
        if (!Check.That(Choice() is { } first && !first.Classes.Contains("on") && first.FindAncestorOfType<FormatBar>() is not null, "the row of formatting has no choice of what Enter does")) return;
        await Ui.PointerClick(Choice()!, "having Enter start a new line");
        Check.That(Choice()!.Classes.Contains("on") && UiState.Get(UiState.ChatEnterBreaks) == "1" && ToolTip.GetTip(Ui.Named<Button>(writing, "SendButton")!) as string == EveChatText.SendTipBreaks, "what Enter does is not shown, or not kept");
        box.Focus();
        var before = fake.Said.Count;
        await Letters(box, "One");
        Press(box, Key.Enter);
        await Letters(box, "two");
        Check.That(box.Text == "One\ntwo" && fake.Said.Count == before, $"Enter did not start a new line: {box.Text}");
        Press(box, Key.Enter, RawInputModifiers.Control);
        await Ui.Expect(() => fake.Said.Count == before + 1 && fake.Said[^1].Body == "One\ntwo" && string.IsNullOrEmpty(box.Text), "Ctrl+Enter did not send");

        // With the row put away it is among the icons below.
        await Ui.Click(Ui.Named<Button>(writing, "FormattingButton"), "putting the formatting away");
        if (Check.That(Choice() is { } below && below.FindAncestorOfType<FormatBar>() is null, "with the formatting put away there is no choice of what Enter does"))
            await Ui.PointerClick(Choice()!, "having Enter send again");
        await Ui.Click(Ui.Named<Button>(writing, "FormattingButton"), "bringing the formatting back");
        box.Focus();
        await Letters(box, "Three");
        Press(box, Key.Enter);
        await Ui.Expect(() => fake.Said.Count == before + 2 && fake.Said[^1].Body == "Three" && UiState.Get(UiState.ChatEnterBreaks) != "1", "Enter does not send again");
    }

    // An announcement: a heading, a checklist, a line across and a table, by the icons and as it is then read.
    private static async Task Announced(FakeOnline fake, Control view, Window window, GroupChatViewModel vm, OnlineCharacter bo)
    {
        var writing = Ui.Named<ChatComposer>(view, "DraftBox")!;
        var box     = writing.Box;
        Button Icon(string name) => Ui.Named<Button>(writing, name)!;
        Check.That(!Icon("HighlightButton").IsVisible && !Icon("RaisedButton").IsVisible && !Icon("ArticleEmojiButton").IsVisible, "a message is offered what only an article has");
        box.Focus();
        Ui.Named<ComboBox>(writing, "Sizes")!.SelectedIndex = 1;
        await Letters(box, "Fleet tonight\nBring:\n");
        await Ui.Click(Icon("ChecksButton"), "a checklist");
        await Letters(box, "ammo\ndrones :tada:\n\n");
        await Ui.Click(Icon("RuleButton"), "a line across");
        await FilledIn(Ui.Named<TableEditor>(writing, "Table")!, writing, window, "scenario-evechat-table");
        Check.That(box.IsVisible && box.IsFocused, "the message is not written on in once its table is done");
        await Letters(box, "See you");
        Ui.Shot(window, "scenario-evechat-announcing");

        // Opened again by a click on it, and with Ctrl+Enter from a cell all of it goes.
        var before = fake.Said.Count;
        await ClickInto(box, "Drone boat");
        var table = Ui.Named<TableEditor>(writing, "Table")!;
        await Ui.Expect(() => table.IsOpen && !box.IsVisible && Ui.All<ChatBox>(table).Count() == 12, "a click on a table does not open it");
        Press(table, Key.Enter, RawInputModifiers.Control);
        await Ui.Expect(() => fake.Said.Count == before + 1, "Ctrl+Enter in a cell did not send");
        Check.Equal("# Fleet tonight\nBring:\n- [ ] ammo\n- [ ] drones 🎉\n\n---\n\n| Hull 🎉    | Role    |  No |\n| ---------- | ------- | --: |\n| Drone boat | **DPS** |  12 |\n| Logistics  | A\\|B    |   3 |\n|            |         |     |\n\nSee you",
            fake.Said[^1].Body, "the announcement as it is sent");
        await Ui.Expect(() => !table.IsOpen && box.IsVisible && string.IsNullOrEmpty(box.Text), "the table is still open once it is sent");

        fake.Say(vm.Lines[^1].Said!.Message.ChannelId, bo, $"# Seen, <@{fake.Me.Id}>\n| Pilot | Ship |\n|---|--:|\n| <@{bo.Id}> | 3 |");
        await Ui.Expect(() => Ui.All<ChatTextView>(view).Any(t => t.Said is { } said && said.Message.Id == fake.Said[^1].Id), "what was answered is not shown");
        await Ui.Settle();
        var texts = Ui.All<ChatTextView>(view).SelectMany(t => t.GetVisualDescendants().OfType<SelectableTextBlock>()).ToList();
        string? Class(string words) => texts.FirstOrDefault(t => (t.Inlines is { Count: > 0 } parts ? parts.Text : t.Text) == words)?.Classes.FirstOrDefault(c => c.StartsWith("md-", StringComparison.Ordinal));
        Check.Equal("md-h1", Class("Fleet tonight"), "how the heading is shown");
        Check.Equal("md-marker", Class("☐"), "how a checklist's box is shown");
        Check.Equal("md-h1", Class($"Seen, @{fake.Me.Name}"), "how a heading that names somebody is shown");
        Check.That(texts.Any(t => t.Inlines?.Text == "@" + bo.Name && t.FindAncestorOfType<Border>() is { } cell && cell.Classes.Contains("md-td")), "somebody named in a table is not shown by name");
        Ui.Shot(window, "scenario-evechat-announcement");
    }

    /// <summary>A table made with its icon and filled in by the keys, the clipboard and the icons over its columns.</summary>
    private static async Task FilledIn(TableEditor table, Control around, Window window, string shot)
    {
        ChatBox Here() => Ui.All<ChatBox>(table).Single(c => c.IsFocused);
        await Ui.Click(Ui.Named<Button>(around, "TableButton"), "a table");
        if (!await Ui.Expect(() => table.IsOpen && Ui.All<ChatBox>(table).Count() == 12 && Ui.All<ChatBox>(table).First().IsFocused, "the table's icon opens none to fill in")) return;
        Check.That(!Ui.Named<Button>(around, "BulletsButton")!.IsEnabled && Ui.Named<Button>(around, "BoldButton")!.IsEnabled, "what a cell can have is not what is offered");
        await Letters(Here(), "Hull :tada:");
        Press(table, Key.Tab);
        await Letters(Here(), "Role");
        Press(table, Key.Tab);
        await Letters(Here(), "No");
        await Ui.Click(Ui.All<Button>(table).Where(b => ToolTip.GetTip(b) as string == EveChatText.TableAlign).Last(), "to the center");
        await Ui.Click(Ui.All<Button>(table).Where(b => ToolTip.GetTip(b) as string == EveChatText.TableAlign).Last(), "to the right");
        Press(table, Key.Tab);
        await TopLevel.GetTopLevel(table)!.Clipboard!.SetTextAsync("Drone boat\t\t12\r\nLogistics\tA|B\t3\r\n");
        Here().Paste();
        await Ui.Expect(() => Ui.All<ChatBox>(table).Any(c => c.Text == "A|B"), "cells copied from a spreadsheet are not in the table");
        Press(table, Key.Tab);
        Press(table, Key.B, RawInputModifiers.Control);
        await Letters(Here(), "DPS");
        await Ui.Settle();
        Ui.Shot(window, shot);
        // The last row is empty, and taken away with the mouse, which leaves the column that was written in.
        var icon = Ui.All<Button>(table).Last(b => ToolTip.GetTip(b) as string == EveChatText.TableRemoveRow);
        var top  = TopLevel.GetTopLevel(table)!;
        var at   = icon.TranslatePoint(new Point(icon.Bounds.Width / 2, icon.Bounds.Height / 2), top)!.Value;
        top.MouseDown(at, MouseButton.Left);
        top.MouseUp(at, MouseButton.Left);
        await Ui.Settle();
        Check.Equal((9, 7), (Ui.All<ChatBox>(table).Count(), Ui.All<ChatBox>(table).ToList().FindIndex(c => c.IsFocused)), "the cells, and the one written in, once the last row is taken away");
        for (var i = 0; i < 2; i++) Press(table, Key.Tab);
        Check.Equal(12, Ui.All<ChatBox>(table).Count(), "the cells once Tab in the last one made another row");
        Press(table, Key.Escape);
        await Ui.Expect(() => !table.IsOpen, "Escape does not leave the table");
    }

    /// <summary>A click where some words are in a box.</summary>
    private static async Task ClickInto(ChatBox box, string words)
    {
        var drawn = box.GetVisualDescendants().OfType<ChatTextPresenter>().Single();
        drawn.BringIntoView(drawn.TextLayout.HitTestTextPosition(box.Text!.IndexOf(words, StringComparison.Ordinal) + 2));
        await Ui.Settle();
        var top = TopLevel.GetTopLevel(box)!;
        var at  = drawn.TranslatePoint(drawn.TextLayout.HitTestTextPosition(box.Text!.IndexOf(words, StringComparison.Ordinal) + 2).Center, top)!.Value;
        top.MouseDown(at, MouseButton.Left);
        top.MouseUp(at, MouseButton.Left);
        await Ui.Settle(60);
    }

    private static void Press(Control at, Key key, RawInputModifiers with = RawInputModifiers.None)
    {
        var top = TopLevel.GetTopLevel(at)!;
        top.KeyPress(key, with, PhysicalKey.None, null);
        top.KeyRelease(key, with, PhysicalKey.None, null);
    }

    /// <summary>One letter after another, as a person types: some of what a box does goes by the letter.</summary>
    private static async Task Letters(ChatBox box, string text)
    {
        foreach (var letter in text)
            if (letter == '\n') Press(box, Key.Enter, RawInputModifiers.Alt);
            else TopLevel.GetTopLevel(box)!.KeyTextInput(letter.ToString());
        await Ui.Settle(60);
    }

    // What is written looks as it will be read, goes out as Markdown, and takes its pictures along.
    private static async Task Written(FakeOnline fake, Control view, Window window, GroupChatViewModel vm)
    {
        var writing = Ui.Named<ChatComposer>(view, "DraftBox")!;
        var box     = writing.Box;
        box.Focus();
        Press(box, Key.U, RawInputModifiers.Control);
        await Letters(box, "All");
        Check.That(Ui.Named<Button>(writing, "UnderlineButton")!.Classes.Contains("on"), "the underline button does not say it is on");
        await Ui.Click(Ui.Named<Button>(writing, "UnderlineButton"), "underlining no more");
        await Letters(box, " two *things* :tada:\n- bring **drones**\nand `ammo`");
        await Ui.Expect(() => box.Text == "All two things 🎉\n• bring drones\n• and ammo", $"what is written shows as: {box.Text}");
        await Ui.Click(Ui.Named<Button>(writing, "StrikeButton"), "striking out");
        Press(box, Key.U, RawInputModifiers.Control);
        await Letters(box, " not");
        writing.Add(new ChatAttachment("map.png", 2000, () => Task.FromResult<Stream>(new MemoryStream(fake.Picture)), new Avalonia.Media.Imaging.Bitmap(new MemoryStream(fake.Picture))));
        writing.Add(new ChatAttachment("notes.txt", 10, () => Task.FromResult<Stream>(new MemoryStream())));
        await Ui.Expect(() => vm.Attachments.Count == 1 && Ui.VisibleText(writing).Contains(EveChatText.ErrNotAnImage, StringComparison.Ordinal), "a file that is no picture is not refused as it is put there");
        await Letters(box, " :tad");
        await Ui.Expect(() => Ui.All<NameList>(writing).First().IsOpen, "the start of an emoji's code finds none");
        await Ui.Settle();
        Ui.Shot(window, "scenario-evechat-writing");
        foreach (var popup in Ui.OpenPopups()) Ui.Shot(TopLevel.GetTopLevel(popup)!, "scenario-evechat-emoji-codes");
        Press(box, Key.Escape);
        for (var i = 0; i < 5; i++) Press(box, Key.Back);
        var before = fake.Said.Count;
        await Ui.Click(Ui.Named<Button>(writing, "SendButton"), "sending with the icon");
        await Ui.Expect(() => fake.Said.Count == before + 1, $"{fake.Said.Count - before} messages were sent for one with a picture");
        await Ui.Expect(() => fake.Said[^1] is { Images.Count: 1 } && fake.Said[^1].Body == "++All++ two _things_ 🎉\n- bring **drones**\n- and `ammo` ~~++not++~~", $"what was sent, with {fake.Said[^1].Images.Count} pictures: {fake.Said[^1].Body}");
        await Ui.Expect(() => box.Text?.Length is null or 0 && !vm.Attachments.Any, "the box still holds what was sent");

        // A picture enlarged stays in the window, and goes with Escape or a click beside it.
        var windows = Ui.Windows.Count();
        var small   = Ui.All<Button>(view).Last(x => x is { IsEffectivelyVisible: true, DataContext: ChatPictureVm { IsShown: true } });
        await Ui.Click(small, "enlarging a picture");
        PictureViewer? Viewer() => Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(view)!.Children.OfType<PictureViewer>().FirstOrDefault();
        if (!await Ui.Expect(() => Viewer() is { } v && Ui.Named<Button>(v, "SaveButton") is { IsEnabled: true }, "a picture clicked is not enlarged")) return;
        Check.That(Ui.Windows.Count() == windows, "a picture enlarged opens a window");
        Check.That(Viewer()!.Bounds.Size == window.ClientSize, $"the enlarged picture has {Viewer()!.Bounds.Size} of the window's {window.ClientSize}");
        Ui.Shot(window, "scenario-evechat-picture");
        Press(Viewer()!, Key.Escape);
        await Ui.Expect(() => Viewer() is null, "Escape does not put a picture away");
        await Ui.Click(small, "enlarging it again");
        Ui.Tick();
        await Ui.Settle(60);
        window.MouseDown(new Point(300, 500), MouseButton.Left);
        window.MouseUp(new Point(300, 500), MouseButton.Left);
        await Ui.Expect(() => Viewer() is null, "a click beside a picture does not put it away");
        box.Focus();

        // Changed where it stands, with what is being written below left alone.
        await Letters(box, "Meanwhile");
        var mine = vm.Lines[^1];
        var tools = Ui.All<ChatLineTools>(view).First(x => ReferenceEquals(x.DataContext, mine));
        Check.That(tools.Opacity == 0, "a message's icons show without the pointer on it");
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();   // ⚠️ What is under the pointer goes by what was drawn last.
        await Ui.Settle(60);
        TopLevel.GetTopLevel(view)!.MouseMove(tools.TranslatePoint(new Point(-60, 12), TopLevel.GetTopLevel(view)!)!.Value);
        await Ui.Expect(() => tools.Opacity == 1, "a message's icons do not show with the pointer on it");
        Ui.Shot(window, "scenario-evechat-line-icons");
        await Ui.Click(Ui.Named<Button>(tools, "EditButton"), "changing a message");
        if (!await Ui.Expect(() => mine.IsEditing && Ui.All<ChatLineEditor>(view).Any(), "the message does not open for changing where it stands")) return;
        var editor = Ui.All<ChatLineEditor>(view).First();
        var inside = Ui.All<ChatBox>(editor).First();
        await Ui.Expect(() => inside.IsFocused && inside.Text == "All two things 🎉\n• bring drones\n• and ammo not", $"what is there to change: {inside.Text}, {inside.IsFocused}");
        await Letters(inside, " a lot");
        await vm.ToggleReactionAsync(mine, "👍");   // The line is another now, and still being changed.
        await Ui.Expect(() => vm.Lines[^1] is { IsEditing: true, Reactions.Count: 1 }, "a reaction ends the changing of a message");
        await Ui.Settle();
        Ui.Shot(window, "scenario-evechat-edit");
        inside = Ui.All<ChatBox>(Ui.All<ChatLineEditor>(view).First()).First();
        inside.Focus();
        Press(inside, Key.Enter);
        await Ui.Expect(() => fake.Said[^1].Body.EndsWith("not a lot++~~", StringComparison.Ordinal) && vm.Lines[^1] is { IsEditing: false, EditedText.Length: > 0 }, $"what it was changed to: {fake.Said[^1].Body}");
        await Ui.Expect(() => box.Text == "Meanwhile" && box.IsFocused, $"what was being written is not as it was: {box.Text}, {box.IsFocused}");
        box.Clear();
        Press(box, Key.Up);
        await Ui.Expect(() => vm.Lines[^1].IsEditing, "Up in an empty box does not open the last message for changing");
        await Ui.Settle();
        Press(Ui.All<ChatBox>(Ui.All<ChatLineEditor>(view).First()).First(), Key.Escape);
        await Ui.Expect(() => !vm.Lines[^1].IsEditing, "Escape does not leave a message as it was");
    }

    private static async Task ThreadBeside(FakeOnline fake, GroupChatViewModel vm, Control view, Window window, ChatChannel hall, ChatMessage plan, OnlineCharacter ann)
    {
        fake.Say(hall.Id, ann, "Bring something fast", plan.Id);
        await Ui.Expect(() => vm.Lines.First(l => l.Id == plan.Id).ThreadText.Length > 0, "a message with an answer does not say so");
        await vm.OpenThreadAsync(vm.Lines.First(l => l.Id == plan.Id));
        if (!await Ui.Expect(() => vm.ShowThread && vm.Thread!.Lines.Count == 2, $"the thread: {vm.Thread?.Lines.Count}")) return;
        var box = Ui.Named<ChatComposer>(view, "ThreadBox")!.Box;
        box.Focus();
        await Letters(box, "I *will*");
        fake.IsTyping(hall.Id, ann, plan.Id);
        await Ui.Expect(() => Ui.Named<TextBlock>(view, "WhoTypesInThread")!.Text == string.Format(CultureInfo.CurrentCulture, EveChatText.TypingInThread, ann.Name) && !vm.IsSomeoneTyping, $"who is writing in the thread: {vm.Thread!.TypingText}, {vm.TypingText}");
        Ui.Shot(window, "scenario-evechat-thread-typing");
        Check.That(box.Text == "I will", $"what is written in a thread shows as: {box.Text}");
        vm.Thread!.AlsoInChannel = true;
        await Ui.Wait(vm.Thread.SendCommand.Execute().ToTask(), "answering in the thread");
        await Ui.Expect(() => fake.Said[^1] is { Shown: true, Body: "I _will_" } m && m.ThreadId == plan.Id, "the answer did not reach the thread");
        await Ui.Expect(() => vm.Thread.Lines.Count == 3 && vm.Lines.Any(l => l.Id == fake.Said[^1].Id), "the answer is not in the thread and in the channel");
        await Ui.Settle();
        Ui.Shot(window, "scenario-evechat-thread");

        var mine = vm.Thread.Lines[^1];
        Check.That(mine.CanDelete && !vm.Thread.Lines[1].IsOutgoing, "the answer is not shown as one's own");
        vm.Thread.BeginEdit(mine);
        mine.Edit!.Text = "I will not";
        await Ui.Wait(mine.Edit.SaveAsync(), "changing the answer");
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
        fake.IsTyping(hall.Id, bo);
        await Ui.Expect(() => panel.TypingText.Contains(bo.Name, StringComparison.Ordinal), "the panel does not show who is writing");
        fake.Say(hall.Id, bo, "To the panel");
        await Ui.Expect(() => panel.Lines[^1].Body == "To the panel", "what is said now is not on the panel");
    }

    private static async Task ChatRun(FakeOnline fake, GroupChatViewModel vm, Control view, OnlineCharacter bo)
    {
        var bad = fake.Said.Last(m => m.Author == bo);
        await Ui.Services.GetRequiredService<EveChatService>().Sessions[0].ReportAsync(bad.Id, new ReportRequest(ReportReason.Abuse, "Look at this"));
        await Ui.Expect(() => vm.TotalReports == 1 && vm.Rows.Single(r => r.HasReports) is { Kind: GroupRowKind.EveChatServer, ReportsText: "⚑ 1" }, $"a report is counted as {vm.TotalReports}");
        vm.SelectedRow = vm.Rows.First(r => r.Kind == GroupRowKind.EveChatServer);
        await Ui.Expect(() => Ui.Named<Button>(view, "ManageButton")?.Content is string says && says.EndsWith("(1)", StringComparison.Ordinal), "the button for running the chat does not say what waits");
        await Ui.Settle();
        Ui.Shot((Window)TopLevel.GetTopLevel(view)!, "scenario-evechat-report-waiting");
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

        // A topic written and forgotten about is asked for, not lost, also when another channel is saved meanwhile.
        await Ui.Expect(() => run.Channels.Count == 3 && run.Unsaved.Count == 0, $"{run.Channels.Count} channels, {run.Unsaved.Count} not saved");
        run.Channel = run.Channels.First(c => c.Name == "hall");
        run.Channel.Topic = "Fleets, and nothing but";
        run.Channel = run.Channels.First(c => c.Name == "officers");
        run.Channel.Topic = "Quietly";
        await Ui.Click(Ui.Named<Button>(admin, "SaveChannelButton"), "saving one of two channels changed");
        await Ui.Expect(() => run.Unsaved is [{ Name: "hall", Topic: "Fleets, and nothing but" }], $"what is not saved: {string.Join(", ", run.Unsaved.Select(c => c.Shown))}");

        await Ui.SelectTab(admin, run.ReportsTab);
        await Ui.Settle();
        Ui.Shot(admin, "scenario-evechat-admin-reports");
        await Ui.Wait(run.Reports[0].TakeDownCommand.Execute().ToTask(), "taking a message down");
        await Ui.Expect(() => run.Reports.Count == 0 && fake.Said.Single(m => m.Id == bad.Id).RemovedBy == ChatRemoved.Admin, "the message reported is still there");
        await Ui.Expect(() => vm.TotalReports == 0 && !vm.Rows.Any(r => r.HasReports), $"still {vm.TotalReports} reports waiting after the decision");
        admin.Close();
        admin.Close();   // Impatient.
        if (!await Ui.Expect(() => Ui.Windows.OfType<ConfirmDialog>().Any(), "nothing asks about a topic not saved")) return;
        Check.That(Ui.Windows.OfType<ConfirmDialog>().Count() == 1, "closing twice asks twice");
        await Ui.Click(Ui.Named<Button>(Ui.Windows.OfType<ConfirmDialog>().First(), "YesButton"), "saving it");
        await Ui.Expect(() => fake.Channels.First(c => c.Name == "hall").Topic == "Fleets, and nothing but" && !Ui.Windows.OfType<EveChatAdminWindow>().Any(), "the topic is not saved, or the window still open");
        vm.SelectedRow = vm.Rows.First(r => r.Text == "#hall");
        await Ui.Expect(() => vm.Topic == "Fleets, and nothing but" && Ui.VisibleText(view).Contains(vm.Topic, StringComparison.Ordinal), $"the topic is not over the channel: {vm.Topic}");
        await vm.SetEveChatTopicAsync("");
        await Ui.Expect(() => vm.CanAddTopic && Ui.Named<Button>(view, "AddTopicButton")!.IsEffectivelyVisible, "a channel with no topic does not offer one");
        await vm.SetEveChatTopicAsync("Anything at all, politely");
        await Ui.Settle();
        Ui.Shot((Window)TopLevel.GetTopLevel(view)!, "scenario-evechat-topic");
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
            var box = Ui.Named<ChatComposer>(view, "DraftBox")!.Box;
            box.Focus();
            await Letters(box, "`Seen`");
            Press(box, Key.Enter);
            await Ui.Expect(() => fake.Said[^1].Body == "`Seen`" && vm.SelectedTab!.Lines.Count == 2, $"what was sent: {fake.Said[^1].Body}, {vm.SelectedTab?.Lines.Count} lines");
            await Ui.Settle();
            var shown = Words(view);
            Check.That(shown.Contains("between us", StringComparison.Ordinal) && !shown.Contains("**", StringComparison.Ordinal), "a message's formatting is shown as signs in Messages");
            Ui.Shot(window, "scenario-evechat-direct");

            // To oneself, for notes: found by one's own name.
            await Ui.Wait(vm.NewConversationCommand.Execute().ToTask(), "a new conversation");
            vm.FindWords = fake.Me.Name;
            if (!await Ui.Expect(() => vm.People.Any(p => p.Person.Key.Peer == fake.Me.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)), "one's own name does not find oneself")) return;
            await Ui.Settle();
            Ui.Shot(window, "scenario-evechat-self");
            await vm.StartConversationAsync(vm.People.First());
            vm.SelectedTab!.Draft = "Buy fuel";
            await Ui.Wait(vm.SelectedTab.SendCommand.Execute().ToTask(), "writing to oneself");
            await Ui.Expect(() => fake.Said[^1].Body == "Buy fuel" && vm.SelectedTab.Lines.Count == 1, $"a note to oneself shows {vm.SelectedTab.Lines.Count} times");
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
