using System.Collections.Concurrent;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Jabber;
using EveConsole.Services.Messages;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using static EveConsole.Tools.ServicesCheck.Checks;
using ChatMessage = EveConsole.Services.Online.ChatMessage;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// EVEChat against a made-up server with a live connection of its own: how a text is kept and shown, what
/// is unread and what calls for attention, that a message comes once however it is heard of, and none is
/// lost while the connection is down, threads, conversations between two, posting from elsewhere, and
/// what only an admin may do.
/// </summary>
internal static class ChatChecks
{
    private static readonly OnlineCharacter Ann = new(95_000_011, "Harness Ann"), Annie = new(95_000_012, "Harness Annie"), Bo = new(95_000_013, "Harness Bo");
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private sealed record Heard(ChatMessage Message, bool Alert);

    public static async Task RunAsync(World world, FakeOnline fake)
    {
        Words();
        var (first, retry, refresh) = (EveChatService.First, EveChatService.FirstRetry, EveChatService.RefreshAfter);
        EveChatService.First = EveChatService.RefreshAfter = TimeSpan.FromMilliseconds(20);
        EveChatService.FirstRetry = TimeSpan.FromMilliseconds(60);
        fake.Others.AddRange([Ann, Annie, Bo]);
        fake.Picture = Png;
        var prefs = world.Get<AppPreferencesService>();
        var chat  = new EveChatService(world.Get<OnlineServers>(), prefs, world.Get<AppErrorLogger>());
        try
        {
            chat.Start();
            Check("chat: a server from before it has none", await Until(() => chat.Sessions is [{ Link: EveChatLink.None, IsThere: false }]), chat.Sessions.FirstOrDefault()?.Link.ToString() ?? "(no session)");
            await chat.StopAsync();

            fake.HasChat = true;
            var hall = fake.AddChannel("hall", "Anything at all");
            var news = fake.AddChannel("news", mayPost: false);
            fake.Say(hall.Id, Ann, "Said before anybody was here");
            fake.Say(hall.Id, Bo, $"And you, <@{fake.Me.Id}>?");
            chat.Start();
            Check("chat: live", await Until(() => chat.Sessions is [{ Link: EveChatLink.Live }]), chat.Sessions.FirstOrDefault()?.Link.ToString() ?? "(no session)");
            var on = chat.Sessions[0];
            Check("chat: what is unread, as the server counts it", on.ChannelOf(hall.Id) is { Unread: 2, Mentions: 1 }, on.ChannelOf(hall.Id)?.ToString() ?? "");
            Check("chat: who is on", on.IsOnline(Ann.Id) == true && on.IsOnline(1) == false);

            await HearingAsync(chat, on, fake, hall);
            await WritingAsync(chat, on, fake, hall);
            await ThreadsAsync(chat, on, fake, hall);
            await ReadWhileAskingAsync(on, fake, hall);
            await PostingAsync(chat, on, fake, hall, news);
            await DirectsAsync(chat, on, fake);
            await AdminAsync(on, fake, hall);

            Check("chat: nothing of it was kept in the database", prefs.Get("online.chat.alerts") is null or { Length: < 200 });
            await world.Get<OnlineServices>().SignOutAsync();
            Check("chat: gone with the sign-in", await Until(() => chat.Sessions.Count == 0));
            await fake.SignInAsync(prefs);
        }
        finally
        {
            await chat.StopAsync();
            (EveChatService.First, EveChatService.FirstRetry, EveChatService.RefreshAfter) = (first, retry, refresh);
        }
    }

    // ── Text ─────────────────────────────────────────────────────────────────

    private static void Words()
    {
        var kept = ChatWords.Kept("@Harness Annie and @Harness Ann: @everyone, not me@everyone.test nor @Harness Bob", [Ann, Annie]);
        Equal("words: kept by id, the longer name first", $"<@{Annie.Id}> and <@{Ann.Id}>: <!everyone>, not me@everyone.test nor @Harness Bob", kept);
        Equal("words: and shown by name", "@Harness Annie and @Harness Ann: @everyone, not me@everyone.test nor @Harness Bob", ChatWords.Shown(kept, [Ann, Annie]));
        Equal("words: somebody the server does not name", "@95000013", ChatWords.Shown($"<@{Bo.Id}>", []));
        const char start = '\u0001', end = '\u0002';
        Equal("words: marked and back", ChatWords.Shown(kept, [Ann, Annie]), ChatWords.Unmarked(ChatWords.Marked(kept, start, end), start, end, [Ann, Annie]));
        Equal("words: a sign with no end is left as it is", "a\u0001b", ChatWords.Unmarked("a\u0001b", start, end, []));
        Equal("words: plain, for a list", "Tonight at 19:00, not earlier. See this and /fleet. one two as said before 2*3*4 some_name_here", ChatWords.Plain("**Tonight** at 19:00, *not* earlier. See [this](https://example.invalid/a) and `/fleet`.\n\n- one\n- two\n> as said before\n2*3*4 some_name_here"));
        Equal("words: an announcement, for a list", "Fleet tonight bring this: ammo drones Hull · Role A|B · tackle C++ and c++", ChatWords.Plain("# Fleet tonight\n++bring++ this:\n- [ ] ammo\n- [x] drones\n\n---\n\n| Hull | Role |\n| ---- | ---- |\n| A\\|B | tackle |\n|      |      |\n\nC++ and c++"));
        Check("words: a name being typed", ChatWords.NameTyped("Hello @Harn", 11) is (6, "Harn"));
        Check("words: not in an address, nor on another line", ChatWords.NameTyped("me@there", 8) is null && ChatWords.NameTyped("@a\nb", 4) is null && ChatWords.NameTyped("", 0) is null);
    }

    // ── Hearing ──────────────────────────────────────────────────────────────

    private static async Task HearingAsync(EveChatService chat, EveChatSession on, FakeOnline fake, ChatChannel hall)
    {
        ConcurrentQueue<Heard> heard = [];
        ConcurrentQueue<bool> typing = [];
        void Hear(EveChatSession _, ChatMessage m, bool alert) => heard.Enqueue(new(m, alert));
        void Type(EveChatSession _, string channel, long? thread, OnlineCharacter who, bool now) { if (who == Ann) typing.Enqueue(now); }
        chat.Arrived += Hear;
        chat.Typing  += Type;
        try
        {
            await on.MarkReadAsync(hall.Id);
            Check("read: here and on the server", on.ChannelOf(hall.Id) is { Unread: 0, Mentions: 0 } && fake.ReadUpTo(hall.Id) == fake.Said[^1].Id);

            fake.IsTyping(hall.Id, Ann);
            Check("typing: heard", await Until(() => typing.TryPeek(out var t) && t));
            fake.Say(hall.Id, Ann, "Nothing much");
            Check("arrived: calls for nothing", await Until(() => heard.Count == 1) && heard.Last() is { Alert: false, Message.Body: "Nothing much" });
            Check("typing: over once it is said", await Until(() => typing.Count == 2) && !typing.Last());
            Check("unread: counted here", on.ChannelOf(hall.Id) is { Unread: 1, Mentions: 0 });
            fake.Say(hall.Id, Ann, $"<@{fake.Me.Id}> come and look");
            Check("arrived: by name, it does", await Until(() => heard.Count == 2) && heard.Last().Alert && on.ChannelOf(hall.Id) is { Unread: 2, Mentions: 1 });

            await chat.SetAlertModeAsync(on, hall.Id, JabberRoomAlert.All);
            fake.Say(hall.Id, Ann, "Any word will do");
            Check("alerts: every message, when asked for", await Until(() => heard.Count == 3) && heard.Last().Alert);
            await chat.SetAlertModeAsync(on, hall.Id, JabberRoomAlert.None);
            fake.Say(hall.Id, Ann, "<!everyone> here?");
            Check("alerts: none, when asked for", await Until(() => heard.Count == 4) && !heard.Last().Alert);
            await chat.SetAlertModeAsync(on, hall.Id, JabberRoomAlert.Mentions);

            // The connection goes, and things are said before it is back.
            var before = fake.Connected;
            fake.Drop();
            fake.Say(hall.Id, Bo, "Said while away");
            Check("dropped: back by itself", await Until(() => fake.Connected > before && on.Link == EveChatLink.Live));
            Check("dropped: what was said meanwhile came, once", await Until(() => heard.Count == 5) && heard.Last().Message.Body == "Said while away", $"{heard.Count}");
            await Task.Delay(150);
            Equal("dropped: and nothing came twice", 5, heard.Count);

            // ⚠️ Word of one is lost and of the next is not: what was heard says nothing of what was missed.
            before = fake.Connected;
            fake.Say(hall.Id, Ann, "Never heard of", lost: true);
            fake.Say(hall.Id, Ann, "Heard");
            await Until(() => heard.Count == 6);
            fake.Drop();
            Check("dropped: one whose word was lost before it comes too", await Until(() => fake.Connected > before && heard.Count == 7) && heard.Last().Message.Body == "Never heard of", $"{heard.Count}");

            var gone = new ConcurrentBag<string>();
            void Update(EveChatSession _, ChatMessage m) { if (m.RemovedBy == "ban") gone.Add(m.Author.Name); }
            chat.Updated += Update;
            fake.Ban(Bo);
            Check("banned: all they said goes, from one word", await Until(() => !gone.IsEmpty) && gone.All(n => n == Bo.Name));
            chat.Updated -= Update;
            await on.MarkReadAsync(hall.Id);
        }
        finally { chat.Arrived -= Hear; chat.Typing -= Type; }
    }

    // ── Writing ──────────────────────────────────────────────────────────────

    private static async Task WritingAsync(EveChatService chat, EveChatSession on, FakeOnline fake, ChatChannel hall)
    {
        ConcurrentQueue<ChatMessage> arrived = [], updated = [];
        void Hear(EveChatSession _, ChatMessage m, bool alert) => arrived.Enqueue(m);
        void Change(EveChatSession _, ChatMessage m) => updated.Enqueue(m);
        chat.Arrived += Hear;
        chat.Updated += Change;
        try
        {
            using var picture = new MemoryStream(Png);
            var put  = await EveChatSaid.UploadAsync(on, picture);
            var sent = (await on.SendAsync(hall.Id, "Look at **this**", [put.Id])).Value;
            Check("sent: with its picture", sent is { Body: "Look at **this**", Images.Count: 1 } && fake.PicturesSent == 1);
            if (sent is null) return;
            await Task.Delay(150);
            Check("sent: shown once, though heard of twice", arrived.Count(m => m.Id == sent.Id) == 1 && on.ChannelOf(hall.Id)!.Unread == 0, $"{arrived.Count}");
            Check("picture: only to be had with the sign-in", (await on.PictureAsync(put))?.SequenceEqual(Png) == true);
            await Refused("picture: a file that is none", EveChatText.ErrNotAnImage, async () => { using var no = new MemoryStream([1, 2, 3]); await EveChatSaid.UploadAsync(on, no); });

            await on.EditAsync(sent.Id, "Look at *that*");
            Check("edited", await Until(() => updated.Any(m => m.Id == sent.Id && m.Body == "Look at *that*" && m.EditedAt is not null)));
            await EveChatSaid.ReactAsync(on, on.Seen(sent.Id)!, ["👍", "🎉"]);
            await EveChatSaid.ReactAsync(on, on.Seen(sent.Id)!, ["🎉"]);
            Check("reactions: exactly those chosen", await Until(() => on.Seen(sent.Id)!.Reactions is [{ Emoji: "🎉" }]) && EveChatSaid.ReactionsOf(on, on.Seen(sent.Id)!) is [{ Mine: true, Count: 1 }]);
            var newest = on.Seen(sent.Id)!;
            Check("deleted", (await on.RemoveAsync(sent.Id)).Ok && await Until(() => on.Seen(sent.Id) is { RemovedBy: ChatRemoved.Author, Body: "" }));
            Check("deleted: and an older copy of it changes nothing", newest.Changed < on.Seen(sent.Id)!.Changed && EveChatSaid.DeletedAs(on.Seen(sent.Id)!) == JabberDeleted.BySender);
            var theirs = fake.Say(hall.Id, Bo, "Mine alone");
            Check("deleted: not somebody else's", (await on.RemoveAsync(theirs.Id)).Code == "not_found");

            var page = await on.PageAsync(hall.Id, null, null, 3);
            var more = await on.PageAsync(hall.Id, null, page.Value!.Messages[0].Id, 100);
            Check("pages: the newest first, then what is before them", page.Value is { More: true, Messages.Count: 3 } && more.Value is { More: false } && more.Value.Messages[^1].Id < page.Value.Messages[0].Id);
        }
        finally { chat.Arrived -= Hear; chat.Updated -= Change; }
    }

    // ── Threads ──────────────────────────────────────────────────────────────

    private static async Task ThreadsAsync(EveChatService chat, EveChatSession on, FakeOnline fake, ChatChannel hall)
    {
        await on.MarkReadAsync(hall.Id);
        ConcurrentQueue<Heard> heard = [];
        void Hear(EveChatSession _, ChatMessage m, bool alert) => heard.Enqueue(new(m, alert));
        chat.Arrived += Hear;
        try
        {
            var root = (await on.SendAsync(hall.Id, "Who wants to go?", [])).Value!;
            var answer = fake.Say(hall.Id, Ann, "I do", root.Id);
            Check("thread: an answer to one's own calls for attention", await Until(() => heard.Any(h => h.Message.Id == answer.Id && h.Alert)));
            Check("thread: unread by itself, and not in the channel", on is { UnreadThreads: 1 } && on.UnreadIn(root.Id) == 1 && on.ChannelOf(hall.Id)!.Unread == 0);
            Check("thread: the message it is under counts it", await Until(() => on.Seen(root.Id) is { Replies: 1 }));
            await on.MarkThreadReadAsync(root.Id, answer.Id);
            Check("thread: read", on.UnreadThreads == 0 && fake.ReadUpTo($"{root.Id}") == answer.Id);

            var other = fake.Say(hall.Id, Bo, "Somebody else's");
            var none  = fake.Say(hall.Id, Ann, "Answered", other.Id);
            Check("thread: one of others calls for nothing", await Until(() => heard.Any(h => h.Message.Id == none.Id)) && !heard.Single(h => h.Message.Id == none.Id).Alert && on.UnreadThreads == 0);
            var both = (await on.SendAsync(hall.Id, "Me too, everybody", [], other.Id, true)).Value;
            Check("thread: an answer for the channel too", both is { Shown: true, ThreadId: { } t } && t == other.Id);
            var list = await on.ThreadsAsync();
            Check("thread: those one is in, the newest first", list.Value is { Threads.Count: 2 } l && l.Threads[0].Root.Id == other.Id, $"{list.Value?.Threads.Count}");
            var page = await on.PageAsync(hall.Id, other.Id, null, 50);
            Check("thread: read from its beginning", page.Value is { Root.Body: "Somebody else's", Messages.Count: 2 });
        }
        finally { chat.Arrived -= Hear; }
    }

    // ── Read while the server is asked ───────────────────────────────────────

    /// <summary>⚠️ What the server wrote before it was told of a read comes after it: it must not make that unread again.</summary>
    private static async Task ReadWhileAskingAsync(EveChatSession on, FakeOnline fake, ChatChannel hall)
    {
        await on.MarkReadAsync(hall.Id);
        var root = (await on.SendAsync(hall.Id, "Anybody?", [])).Value!;
        fake.Say(hall.Id, Ann, "Read while asking");
        var answer = fake.Say(hall.Id, Ann, "Here", root.Id);
        Check("asking: unread to begin with", await Until(() => on.ChannelOf(hall.Id)!.Unread == 1 && on.UnreadIn(root.Id) == 1), $"{on.ChannelOf(hall.Id)!.Unread} {on.UnreadIn(root.Id)}");

        var there = new TaskCompletionSource();
        var held  = fake.HeldBack;
        fake.HoldChat = there.Task;
        Task[] asking = [on.RefreshAsync(), on.ThreadsAsync()];
        Check("asking: the answers are on their way", await Until(() => fake.HeldBack >= held + 2));
        await on.MarkReadAsync(hall.Id);
        await on.MarkThreadReadAsync(root.Id, answer.Id);
        fake.HoldChat = null;
        there.SetResult();
        await Task.WhenAll(asking);
        Check("asking: a channel read meanwhile stays read", on.ChannelOf(hall.Id) is { Unread: 0, Mentions: 0 } c && c.ReadId == fake.ReadUpTo(hall.Id), $"{on.ChannelOf(hall.Id)!.Unread}");
        Equal("asking: and so does a thread", 0, on.UnreadIn(root.Id));

        fake.Say(hall.Id, Ann, "And one more");
        Check("asking: what comes after is counted", await Until(() => on.ChannelOf(hall.Id)!.Unread == 1));
        await on.RefreshAsync();
        Equal("asking: and by the server's own count", 1, on.ChannelOf(hall.Id)!.Unread);
    }

    // ── Posting from elsewhere ───────────────────────────────────────────────

    private static async Task PostingAsync(EveChatService chat, EveChatSession on, FakeOnline fake, ChatChannel hall, ChatChannel news)
    {
        Check("posting: to those one may post in", chat.Targets() is [var only] && only.ChannelId == hall.Id && only.Name.EndsWith(": #hall", StringComparison.Ordinal), string.Join(", ", chat.Targets()));
        Equal("posting: done", "", await chat.PostAsync(on.Server.Address, hall.Id, $"<!everyone> <@{Ann.Id}> **Seen**"));
        Check("posting: and calls nobody by name", fake.Said[^1] is { Everyone: false, Mentions.Count: 0 } m && m.Body.EndsWith("**Seen**", StringComparison.Ordinal), fake.Said[^1].Body);
        Check("posting: refused, and why", (await chat.PostAsync(on.Server.Address, news.Id, "x")).Length > 0);
        Equal("posting: to a server that is not there", EveChatText.NoServer, await chat.PostAsync("https://nowhere.example.invalid/", hall.Id, "x"));
        await chat.PostAsync(on.Server.Address, hall.Id, new string('x', 5000));
        Equal("posting: too long is cut short", 4000, fake.Said[^1].Body.Length);
    }

    // ── Between two ──────────────────────────────────────────────────────────

    private static async Task DirectsAsync(EveChatService chat, EveChatSession on, FakeOnline fake)
    {
        var dms = new EveChatDmSource(chat);
        ConcurrentQueue<(DmKey Key, DmLine Line, bool Alert)> arrived = [], changed = [];
        dms.Arrived     += (k, l, a) => arrived.Enqueue((k, l, a));
        dms.LineChanged += (k, l) => changed.Enqueue((k, l, false));

        // Somebody writes who never has: the conversation comes with the message.
        var channel = fake.AddDirect(Bo);
        fake.Say(channel, Bo, "Are you there?");
        Check("direct: a first message is heard, and calls for attention", await Until(() => arrived.Count == 1) && arrived.First() is { Alert: true, Line: { Body: "Are you there?", Sender: "Harness Bo" } } a && a.Key.Peer == $"{Bo.Id}");
        Check("direct: and its conversation is there", await Until(() => on.DirectWith(Bo.Id) is { Unread: 1 }));
        var key  = arrived.First().Key;
        var list = await dms.ConversationsAsync();
        Check("direct: listed", list is [{ Name: "Harness Bo", LastText: "Are you there?", Unread: 1, CanAttach: true, CannotSend: "", Presence: DmPresence.Online }], string.Join(" | ", list));

        var lines = await dms.LoadAsync(key, 0, 50);
        await dms.MarkReadAsync(key);
        Check("direct: read", lines is [{ Body: "Are you there?" }] && on.DirectWith(Bo.Id)!.Unread == 0 && fake.ReadUpTo(channel) == lines[0].Id);
        await dms.SendAsync(key, "I am", new XmppSendExtras { ReplyId = $"{lines[0].Id}" });
        Check("direct: an answer says what it is to", fake.Said[^1] is { ThreadId: null, Body: "> Are you there?\n\nI am" }, fake.Said[^1].Body);
        await dms.ReactAsync(key, $"{lines[0].Id}", ["❤️"]);
        Check("direct: a reaction", await Until(() => changed.Any(c => c.Line.Id == lines[0].Id)) && (await dms.ReactionsAsync(key, [$"{lines[0].Id}"])).Count == 1);
        await dms.SendAsync(key, "I am here", new XmppSendExtras { ReplaceId = $"{fake.Said[^1].Id}" });
        Check("direct: corrected", fake.Said[^1] is { Body: "I am here", EditedAt: not null });
        using (var picture = new MemoryStream(Png)) await dms.SendFileAsync(key, picture, "x.png", Png.Length, "image/png");
        Check("direct: a picture alone", fake.Said[^1] is { Body: "", Images.Count: 1 } && dms.Describe(key, "") is { LastText: var last } && last == EveChatText.Picture);

        var found = await dms.FindAsync("harness ann");
        Check("direct: anybody by name", found.Select(f => f.Name).Order(StringComparer.Ordinal).SequenceEqual(["Harness Ann", "Harness Annie"]), string.Join(", ", found.Select(f => f.Name)));
        await dms.SendAsync(found.Single(f => f.Name == Ann.Name).Key, "Hello Ann");
        Check("direct: begun by writing", on.DirectWith(Ann.Id) is not null && fake.Said[^1] is { Body: "Hello Ann" });

        await on.BlockAsync(Bo.Id, true);
        Check("blocked: said, and nothing sent", dms.Describe(key, "").CannotSend == EveChatText.ErrYouBlocked && (await on.BlocksAsync()).Value is { Blocked: [var who] } && who == Bo);
        await Refused("blocked: refused by the server too", EveChatText.ErrYouBlocked, () => dms.SendAsync(key, "x"));
        await on.BlockAsync(Bo.Id, false);
        Equal("blocked: and let again", "", dms.Describe(key, "").CannotSend);
    }

    private static async Task Refused(string what, string why, Func<Task> run)
    {
        try { await run(); Check(what, false, "it was not refused"); }
        catch (InvalidOperationException ex) { Equal(what, why, ex.Message); }
    }

    // ── Running it ───────────────────────────────────────────────────────────

    private static async Task AdminAsync(EveChatSession on, FakeOnline fake, ChatChannel hall)
    {
        var bad = fake.Say(hall.Id, Bo, "Something nasty");
        Check("report: taken", (await on.ReportAsync(bad.Id, new ReportRequest(ReportReason.Abuse, "Look"))).Ok);
        Equal("admin: not for others", "not_admin", (await on.SaveChannelAsync(null, new("x", "", 0, ChatRule.Everyone, [], ChatRule.Everyone, [], [], true, 0))).Code);

        fake.IAmAdmin = true;
        try
        {
            var made = (await on.SaveChannelAsync(null, new("officers", "Quietly", 5, ChatRule.Groups, ["g1"], ChatRule.Admins, [], [], false, 30))).Value;
            Check("admin: a channel, and it is there at once", made is not null && on.ChannelOf(made.Id) is { Name: "officers", SlowSeconds: 30, Rules.Read: ChatRule.Groups });
            await on.SaveChannelAsync(made!.Id, new("officers", "Loudly", 5, ChatRule.Admins, [], ChatRule.Admins, [], [], false, 0));
            Check("admin: changed", on.ChannelOf(made.Id) is { Topic: "Loudly" });
            Check("admin: deleted", (await on.DeleteChannelAsync(made.Id)).Ok && on.ChannelOf(made.Id) is null);

            var reports = (await on.ReportsAsync()).Value!.Reports;
            Check("admin: what was reported, with what came before", reports is [{ Seen: { Direct: false, Channel: "hall", Message.Body: "Something nasty", Before.Count: 5 }, Reports: [{ Note: "Look" }] }], string.Join(" | ", reports));
            Check("admin: decided", (await on.DecideAsync(bad.Id, true)).Ok && (await on.ReportsAsync()).Value!.Reports.Count == 0 && await Until(() => on.Seen(bad.Id) is { RemovedBy: ChatRemoved.Admin }));
            Check("admin: muted, and let speak again", (await on.MuteAsync(new(Bo.Id, null, 60, "Rest"))).Value is { Mutes: [{ Reason: "Rest", Until: not null }] } && (await on.MuteAsync(new(Bo.Id, null, 0, ""))).Value is { Mutes.Count: 0 });
            Check("admin: turned off, and nothing is shown", (await on.SaveSettingsAsync(new(false, true, null, 30))).Ok && on.State is { Settings: { Enabled: false, KeepDays: 30 }, Channels.Count: 0 } && on.IsThere);
            Check("admin: and on again", (await on.SaveSettingsAsync(new(true, true, null, null))).Ok && on.State is { Settings.KeepDays: null, Channels.Count: 2 });
        }
        finally { fake.IAmAdmin = false; }
    }
}
