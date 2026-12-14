using EveConsole.Services.Irc;
using EveConsole.ViewModels;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  The chat pass, on a made-up IRC server (tools/IrcCheck/FakeIrc.cs): a server added on the
//  IRC settings, then Group Chat's IRC side: the server's channels listed and one joined, what
//  was said before and what is said now shown, a line sent and taken back, a reaction, the
//  people and what is known of one, the bans, an invitation passed on, the channel on a client
//  panel, an invitation answered, and the channel left and the server deleted.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Chat
{
    private static async Task IrcAsync()
    {
        await using var fake = new FakeIrc();
        var server = 0;
        await Run("irc server", async () => server = await IrcServerAsync(fake));
        if (server > 0) await Run("group chat on irc", () => IrcGroupChatAsync(fake, server));
        await Run("irc delete", () => IrcDeleteAsync(server));
    }

    private static IrcService Irc => Ui.Services.GetRequiredService<IrcService>();

    private static bool Sent(FakeIrc fake, string line) { lock (fake.Got) return fake.Got.Contains(line); }

    // Guards adding an IRC server: one with no host or no nickname is refused and said so; a new
    // one connecting at once is saved and logs in.
    private static async Task<int> IrcServerAsync(FakeIrc fake)
    {
        var vm = Ui.Vm.IrcVm;
        await Exec(vm.AddServerCommand, "adding an IRC server");
        if (!Check.That(vm.IsEditing && !vm.EditIsExisting, "Add did not open an empty server")) return 0;
        vm.EditName = "Made-up IRC";
        await Exec(vm.SaveServerCommand, "saving a server with no host");
        Check.Equal(EveConsole.Localization.IrcText.NeedHost, vm.StatusText, "what saving says with no host");
        vm.EditHost = "127.0.0.1";
        vm.EditNick = "#Una";
        await Exec(vm.SaveServerCommand, "saving a server with a channel for a nickname");
        Check.Equal(EveConsole.Localization.IrcText.NeedNick, vm.StatusText, "what saving says with no nickname");

        vm.EditTls = false;
        vm.EditPort = fake.Port;
        vm.EditNick = "Una";
        vm.EditAutoConnect = true;
        await Exec(vm.SaveServerCommand, "saving the server");
        if (!await Ui.Expect(() => Irc.Sessions.Any(s => s.Server.Name == "Made-up IRC"), "the server was not saved")) return 0;
        var session = Irc.Sessions.First(s => s.Server.Name == "Made-up IRC");
        await Ui.Expect(() => session.State == IrcState.Connected, $"the server did not connect: {session.State}", 20);
        return session.Server.Id;
    }

    // Guards Group Chat on IRC: the server listed with where it is; its channels listed to add one
    // from, and joining one lists it; the channel shows what was said before the app joined, the
    // people in it by rank, and what is said now, once each; a line sent reaches the channel and
    // shows once, and can be reacted to and taken back; what is known of one person, the bans,
    // an invitation passed on and a topic asked for all reach the server; the channel on a client
    // panel; an invitation to another channel listed and taken; and Leave leaves.
    private static async Task IrcGroupChatAsync(FakeIrc fake, int server)
    {
        var (window, _, vmObj) = await Ui.OpenTool("group_chat");
        if (vmObj is not GroupChatViewModel vm || window is null) return;
        try
        {
            GroupChatRowVm? Row(GroupRowKind kind, string key = "") => vm.Rows.FirstOrDefault(r => r.Kind == kind && r.ServerId == server && (key.Length == 0 || r.Key == key));
            if (!await Ui.Expect(() => Row(GroupRowKind.IrcServer) is not null, "Group Chat does not list the IRC server")) return;
            vm.SelectedRow = Row(GroupRowKind.IrcServer);
            await Ui.Expect(() => vm.ShowJabberServer && vm.Subtitle == $"127.0.0.1:{fake.Port}", $"the server's page says '{vm.Subtitle}'");

            await Exec(vm.AddRoomsCommand, "listing the server's channels");
            if (!await Ui.Expect(() => vm.IsAddingIrc && !vm.ShowJoinNick && !vm.IsLoadingRooms && vm.RoomChoices.Select(c => c.Name).Order(StringComparer.Ordinal).SequenceEqual(["#fleet", "#ops"]),
                                 $"the channels listed: {string.Join(", ", vm.RoomChoices.Select(c => c.Name))}", 15)) return;
            vm.JoinRoom = "#fleet";
            await Exec(vm.JoinRoomCommand, "joining a channel");
            await Ui.Expect(() => Sent(fake, "JOIN #fleet"), "joining did not reach the server");
            await Exec(vm.CancelAddRoomsCommand, "done adding channels");
            if (!await Ui.Expect(() => Row(GroupRowKind.IrcChannel, "#fleet") is not null, "the channel joined is not listed", 15)) return;

            var channel = Row(GroupRowKind.IrcChannel, "#fleet")!;
            vm.SelectedRow = channel;
            await Ui.Expect(() => vm.ShowConversation && vm.CanSend && vm.Lines.Any(l => l.Sender == "Carol" && l.Body == "from history"),
                            "the channel does not show what was said before joining", 15);
            await Ui.Expect(() => vm.Occupants.Select(o => o.Nick).SequenceEqual(["@Bob", "Carol", "Una"]), $"the people in the channel: {string.Join(", ", vm.Occupants.Select(o => o.Nick))}");
            Check.That(vm.Occupants.Single(o => o.Nick == "Una").IsSelf && !vm.Occupants.Single(o => o.Nick == "@Bob").IsSelf, "the app's own nickname is not marked as its own");
            Check.That(vm.IrcKnownNicks().SequenceEqual(["Bob", "Carol", "Una"]), $"the nicknames known: {string.Join(", ", vm.IrcKnownNicks())}");

            fake.Push(":Bob!b@h PRIVMSG #fleet :Made-up fleet forms at ten");
            fake.Push(":Bob!b@h PRIVMSG #fleet :Una: are you coming");
            await Ui.Expect(() => vm.Lines.Count(l => l.Sender == "Bob" && l.Body == "Made-up fleet forms at ten") == 1, "what was said now is not shown once");
            await Ui.Expect(() => vm.Lines.Any(l => l.Body == "Una: are you coming" && l.IsMention), "a line naming the app's nickname is not a mention");

            vm.Draft = "Made-up on my way";
            await Exec(vm.SendCommand, "sending to the channel");
            await Ui.Expect(() => Sent(fake, "PRIVMSG #fleet :Made-up on my way"), "what was sent did not reach the channel");
            await Ui.Expect(() => vm.Lines.Count(l => l.Body == "Made-up on my way") == 1, $"what was sent shows {vm.Lines.Count(l => l.Body == "Made-up on my way")} time(s), not once");
            var mine = vm.Lines.FirstOrDefault(l => l.Body == "Made-up on my way");
            if (Check.That(mine is { IsOutgoing: true, CanReact: true, CanDelete: true }, $"the line sent cannot be reacted to or taken back: {mine?.ReactTarget}"))
            {
                await vm.ToggleReactionAsync(mine!, "👍");
                lock (fake.Got) Check.That(fake.Got.Any(l => l.StartsWith("@+draft/react=👍", StringComparison.Ordinal) && l.Contains("TAGMSG #fleet", StringComparison.Ordinal)),
                    $"the reaction did not reach the channel: {string.Join(" | ", fake.Got.Where(l => l.Contains("TAGMSG", StringComparison.Ordinal)))}");
                await vm.DeleteOwnAsync(mine!);
                await Ui.Expect(() => Sent(fake, $"REDACT #fleet {mine!.ReactTarget}"), "taking the line back did not reach the channel");
            }

            // What is known of a person, the bans, an invitation passed on, a topic.
            var bob = vm.Occupants.Single(o => o.Nick == "@Bob");
            var whois = vm.IrcWhois(bob);
            if (Check.That(whois is not null, "nothing to ask about Bob"))
                await Ui.Expect(() => !whois!.IsAsking && whois.Rows.Count > 0, $"what is known of Bob: {whois!.Message}", 15);
            var bans = await vm.IrcBansAsync();
            Check.That(bans.Count == 2, $"the channel's bans: {bans.Count}");
            Check.That(!vm.IrcCanModerate() && vm.IrcRankChoices().Count == 0 && vm.IrcChannelSettings() is null, "the app may moderate a channel it holds no rank in");
            Check.That(vm.IrcCanInvite(), "the app may not invite to a channel open to all");
            await vm.IrcInviteAsync("Dave");
            await Ui.Expect(() => Sent(fake, "INVITE Dave #fleet"), "the invitation did not reach the server");
            await vm.IrcInviteAsync("  ");
            await vm.IrcSetTopicAsync("Made-up topic");
            await Ui.Expect(() => Sent(fake, "TOPIC #fleet :Made-up topic"), "the topic did not reach the server");

            // The channel on a client panel.
            using (var panel = new PanelGroupChatVm(vm, channel.Identity))
            {
                panel.Start();
                await Ui.Expect(() => panel.Lines.Any(l => l.Body == "Made-up fleet forms at ten"), "the panel does not show what was said in the channel");
                fake.Push(":Carol!c@h PRIVMSG #fleet :Made-up said to the panel");
                await Ui.Expect(() => panel.Lines.Count(l => l.Body == "Made-up said to the panel") == 1, "what was said now is not on the panel once");
            }

            // An invitation to another channel: listed, and taken.
            fake.Push(":Bob!b@h INVITE Una :#secret");
            if (await Ui.Expect(() => Row(GroupRowKind.IrcInvite, "#secret") is not null, "the invitation is not listed", 15))
            {
                vm.SelectedRow = Row(GroupRowKind.IrcInvite, "#secret");
                await Ui.Expect(() => vm.ShowInvite, "the invitation is not shown");
                await Exec(vm.AcceptInviteCommand, "taking the invitation");
                await Ui.Expect(() => Sent(fake, "JOIN #secret"), "taking the invitation did not join");
            }

            vm.SelectedRow = Row(GroupRowKind.IrcChannel, "#fleet");
            await Ui.Settle();
            await Exec(vm.LeaveRoomCommand, "leaving the channel");
            lock (fake.Got) Check.That(fake.Got.Any(l => l.StartsWith("PART #fleet", StringComparison.Ordinal)), "Leave did not leave the channel");
        }
        finally { Ui.CloseTool("group_chat"); }
    }

    // Guards deleting the server: asked first, and gone from the app.
    private static async Task IrcDeleteAsync(int server)
    {
        if (server == 0) return;
        var vm = Ui.Vm.IrcVm;
        vm.SelectedRow = vm.Rows.FirstOrDefault(r => r.AccountId == server);
        string? asked = null;
        vm.Confirm = q => { asked = q; return Task.FromResult(true); };
        await Exec(vm.DeleteServerCommand, "deleting the server");
        Check.That(asked?.Contains("Made-up IRC", StringComparison.Ordinal) == true, $"deleting asked '{asked}'");
        await Ui.Expect(() => Irc.SessionOf(server) is null, "the deleted server is still there");
        vm.Confirm = null;
    }
}
