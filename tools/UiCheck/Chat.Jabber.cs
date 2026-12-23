using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Services.Jabber;
using EveConsole.Services.Messages;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  The chat pass, on a made-up chat (XMPP) server (FakeXmpp.cs): the Jabber settings, Group
//  Chat's rooms and the Messages tool, with what each sends checked at the server and what the
//  made-up people there say checked on the screens.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Chat
{
    private const string Una = "una@" + FakeXmpp.Domain;
    private const string BobJid = "bob@" + FakeXmpp.Domain;
    private const string Fleet = "fleet-chat";

    private static async Task JabberAsync()
    {
        await using var fake = new FakeXmpp();
        var account = 0;
        await Run("jabber account", async () => account = await JabberAccountAsync(fake));
        if (JabberService.SessionOf(account) is { State: JabberState.Connected })
        {
            await Run("jabber contacts", () => JabberContactsAsync(fake, account));
            await Run("group chat on jabber", () => JabberRoomsAsync(fake, account));
            await Run("messages on jabber", () => JabberMessagesAsync(fake, account));
        }
        await Run("jabber disconnect and delete", () => JabberDeleteAsync(account));
        Check.Where = "chat end";
        Check.That(fake.Faults.IsEmpty, $"the made-up chat server failed: {string.Join(" | ", fake.Faults.Select(f => f.Message))}");
    }

    private static JabberService JabberService => Ui.Services.GetRequiredService<JabberService>();

    // ── The account ──────────────────────────────────────────────────────────
    // Guards adding a Jabber account: an address that is not one is refused and said so; a new
    // account is saved and connects at once; the server's unknown certificate is asked about, and
    // trusting it connects and keeps it.
    private static async Task<int> JabberAccountAsync(FakeXmpp fake)
    {
        Ui.Vm.OpenSettingsTab?.Invoke(ShellText.NavJabber);
        if (!await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(w => w.IsVisible), "Settings did not open at Jabber", 20)) return 0;
        var settings = Ui.Windows.OfType<SettingsWindow>().First();
        var vm = Ui.Vm.JabberVm;

        await Exec(vm.AddAccountCommand, "adding an account");
        if (!Check.That(vm.IsEditingAccount && !vm.EditIsExisting, "Add did not open an empty account")) return 0;
        vm.EditAddress = "not an address";
        vm.EditPassword = fake.Passwords["una"];
        await Exec(vm.SaveAccountCommand, "saving an account with no address");
        Check.Equal(JabberText.AddressInvalid, vm.StatusText, "what saving says with no address");

        vm.EditName = "Made-up Chat";
        vm.EditAddress = Una;
        vm.EditPassword = fake.Passwords["una"];
        vm.EditHost = "127.0.0.1";
        vm.EditPort = fake.Port;
        vm.EditDirectTls = true;
        vm.EditNickname = "Una";
        await Exec(vm.SaveAccountCommand, "saving the account");
        if (!await Ui.Expect(() => JabberService.Sessions.Any(s => s.Account.Address == Una), "the account was not saved")) return 0;
        var id = JabberService.Sessions.First(s => s.Account.Address == Una).Account.Id;

        if (!await Ui.Expect(() => vm.HasCertificateProblem, "an unknown certificate was not asked about", 20)) return id;
        Check.That(vm.CertificateText.Length > 0, "the certificate question says nothing");
        await Exec(vm.TrustCertificateCommand, "trusting the certificate");
        if (!await Ui.Expect(() => JabberService.SessionOf(id) is { State: JabberState.Connected } && fake.IsOnline("una"), "trusting the certificate did not connect", 20)) return id;
        await Ui.Expect(() => !vm.HasCertificateProblem, "still asking about the certificate once trusted");
        await using (var db = await Ui.Db.CreateDbContextAsync())
            Check.Equal(fake.Fingerprint, (await db.JabberAccounts.AsNoTracking().SingleAsync(a => a.Id == id)).TrustedCertificate, "the certificate kept as trusted");
        Ui.Shot(settings, "chat-jabber-account");
        return id;
    }

    // ── Contacts ─────────────────────────────────────────────────────────────
    // Guards adding a contact from the account's page: it reaches the server's contact list.
    private static async Task JabberContactsAsync(FakeXmpp fake, int account)
    {
        var vm = Ui.Vm.JabberVm;
        vm.SelectedRow = vm.Rows.FirstOrDefault(r => r.IsAccount && r.AccountId == account);
        await Ui.Settle();
        await Exec(vm.BeginAddContactCommand, "starting a contact");
        vm.ContactAddress = "not an address";
        await Exec(vm.AddContactCommand, "adding a contact with no address");
        Check.Equal(JabberText.AddressInvalid, vm.StatusText, "what adding says with no address");
        vm.ContactAddress = "carol@" + FakeXmpp.Domain;
        vm.ContactName = "Carol Charlie";
        await Exec(vm.AddContactCommand, "adding a contact");
        await Ui.Expect(() => fake.ContactsOf("una").Any(c => c.Jid == "carol@" + FakeXmpp.Domain && c.Name == "Carol Charlie"), "the contact did not reach the server");
        Check.That(!vm.IsAddingContact, "the contact form is still open");
    }

    // ── Rooms in Group Chat ──────────────────────────────────────────────────
    // Guards rooms: Add lists the server's rooms with what each says about itself; joining one
    // puts the app in it on the server and lists it; what is said there by someone else shows,
    // with them among the people; what is sent reaches the room and shows once; Leave leaves.
    private static async Task JabberRoomsAsync(FakeXmpp fake, int account)
    {
        var (window, _, vmObj) = await Ui.OpenTool("group_chat");
        if (vmObj is not GroupChatViewModel vm || window is null) return;
        try
        {
            if (!await Ui.Expect(() => vm.Rows.Any(r => r.Kind == GroupRowKind.JabberServer && r.ServerId == account), "Group Chat does not list the chat server")) return;
            vm.SelectedRow = vm.Rows.First(r => r.Kind == GroupRowKind.JabberServer && r.ServerId == account);
            await Ui.Settle();

            await Exec(vm.AddRoomsCommand, "listing the rooms");
            if (!await Ui.Expect(() => vm.IsAddingRooms && vm.RoomChoices.Any(c => c.Jid == FakeXmpp.RoomJid(Fleet)), "the server's rooms are not listed", 15)) return;
            await Ui.Expect(() => !vm.IsLoadingRooms && vm.RoomChoices.First(c => c.Jid == FakeXmpp.RoomJid(Fleet)) is { Name: "Made-up Fleet Chat", PeopleCount: 0 },
                            "a room's own details are not shown", 15);

            vm.JoinRoom = Fleet;
            vm.JoinNick = "Una";
            await Exec(vm.JoinRoomCommand, "joining a room");
            await Ui.Expect(() => fake.IsInRoom(Fleet, "Una"), "joining did not put the app in the room");
            await Exec(vm.CancelAddRoomsCommand, "done adding rooms");
            if (!await Ui.Expect(() => vm.Rows.Any(r => r.IsRoom && r.Key == FakeXmpp.RoomJid(Fleet)), "the room joined is not listed")) return;

            vm.SelectedRow = vm.Rows.First(r => r.IsRoom && r.Key == FakeXmpp.RoomJid(Fleet));
            await Ui.Expect(() => vm.ShowConversation && vm.ShowOccupants, "the room is not shown");
            fake.JoinRoom(Fleet, "Bob");
            await Ui.Expect(() => vm.Occupants.Any(o => o.Nick == "Bob") && vm.Occupants.Any(o => o.Nick == "Una" && o.IsSelf), "the people in the room are not listed");
            fake.SayInRoom(Fleet, "Bob", "Made-up fleet forms in ten");
            await Ui.Expect(() => vm.Lines.Any(l => l.Sender == "Bob" && l.Body == "Made-up fleet forms in ten"), "what was said in the room is not shown", 10);

            vm.Draft = "Made-up on my way";
            await Ui.Expect(() => vm.CanSend, "Group Chat cannot send to the room");
            await Exec(vm.SendCommand, "sending to the room");
            await Ui.Expect(() => fake.Received.Any(m => (string?)m.Attribute("type") == "groupchat" && m.Value.Contains("Made-up on my way", StringComparison.Ordinal)),
                            "what was sent did not reach the room", 10);
            await Ui.Expect(() => vm.Lines.Count(l => l.Body == "Made-up on my way") == 1, $"what was sent shows {vm.Lines.Count(l => l.Body == "Made-up on my way")} time(s), not once", 10);
            Ui.Shot(window, "chat-group-jabber");

            // The room on a client panel: chosen from the rooms open, what was said, what is said
            // now and what is sent from the panel, once each.
            var roomId = vm.Rows.First(r => r.IsRoom && r.Key == FakeXmpp.RoomJid(Fleet)).Identity;
            using (var none = new PanelGroupChatVm(vm, null))
            {
                none.Start();
                Check.That(none.SelectedRoom is null && none.Note == ClientLayoutsText.GroupChatChooseRoom && none.HasNote, $"a panel with no room says '{none.Note}'");
            }
            using (var gone = new PanelGroupChatVm(vm, "no-such-room"))
            {
                gone.Start();
                Check.Equal(ClientLayoutsText.GroupChatRoomGone, gone.Note, "a panel whose room is gone");
            }
            var panel = new PanelGroupChatVm(vm, roomId);
            var scrolled = 0;
            panel.ScrollToEndRequested += () => scrolled++;
            panel.Start();
            panel.Start();
            Check.That(panel.Rooms.Any(r => r.Id == roomId) && panel.SelectedRoom?.Id == roomId, $"the panel did not pick its room: {string.Join(", ", panel.Rooms)}");
            await Ui.Expect(() => panel.Lines.Any(l => l.Body == "Made-up fleet forms in ten") && panel.Lines.Count(l => l.Body == "Made-up on my way") == 1,
                            "the panel does not show what was said in the room");
            Check.That(scrolled > 0, "the panel did not scroll to the end once loaded");
            fake.SayInRoom(Fleet, "Bob", "Made-up said to the panel");
            await Ui.Expect(() => panel.Lines.Count(l => l.Body == "Made-up said to the panel") == 1, "what was said now is not on the panel once");
            Check.That(!await panel.SendCommand.CanExecute.FirstAsync(), "the panel can send nothing");
            panel.Draft = "Made-up from the panel";
            await Ui.Wait(panel.SendCommand.Execute().ToTask(), "sending from the panel");
            Check.That(panel.Draft == "" && !panel.HasStatus, $"the panel kept '{panel.Draft}' or said '{panel.StatusText}'");
            await Ui.Expect(() => fake.Received.Any(m => (string?)m.Attribute("type") == "groupchat" && m.Value.Contains("Made-up from the panel", StringComparison.Ordinal)),
                            "what the panel sent did not reach the room", 10);
            await Ui.Expect(() => panel.Lines.Count(l => l.Body == "Made-up from the panel") == 1, "what the panel sent is not on it once", 10);
            panel.MarkRead();
            panel.SelectedRoom = null;
            Check.Equal(roomId, panel.SelectedRoom?.Id, "a room let go of by its box");
            panel.Dispose();
            panel.Dispose();
            fake.SayInRoom(Fleet, "Bob", "Made-up after the panel closed");
            await Ui.Expect(() => vm.Lines.Any(l => l.Body == "Made-up after the panel closed"), "the room stopped showing what is said");
            Check.That(panel.Lines.All(l => l.Body != "Made-up after the panel closed"), "a closed panel still took lines");

            await Exec(vm.LeaveRoomCommand, "leaving the room");
            await Ui.Expect(() => !fake.IsInRoom(Fleet, "Una"), "Leave did not leave the room");
        }
        finally { Ui.CloseTool("group_chat"); }
    }

    // ── Messages ─────────────────────────────────────────────────────────────
    // Guards a conversation with a contact: what they write is listed and shows when opened;
    // what is sent back reaches them.
    private static async Task JabberMessagesAsync(FakeXmpp fake, int account)
    {
        var (window, _, vmObj) = await Ui.OpenTool("messages");
        if (vmObj is not MessagesViewModel vm || window is null) return;
        try
        {
            fake.SendChat(BobJid + "/desk", "una", "Made-up question about the haul");
            if (!await Ui.Expect(() => vm.Conversations.Any(c => c.Summary.Key.Source == JabberDmSource.Name && c.Summary.Key.ServerId == account && c.LastText.Contains("haul", StringComparison.Ordinal)),
                                 "the message is not listed", 15)) return;
            vm.SelectedConversation = vm.Conversations.First(c => c.Summary.Key.Source == JabberDmSource.Name && c.Summary.Key.ServerId == account);
            if (!await Ui.Expect(() => vm.SelectedTab is { } t && t.Key.Source == JabberDmSource.Name, "the conversation did not open")) return;
            var tab = vm.SelectedTab!;
            await Ui.Expect(() => tab.Lines.Any(l => l.Body == "Made-up question about the haul"), "what they wrote is not shown");

            tab.Draft = "Made-up answer: tomorrow";
            await Exec(tab.SendCommand, "answering");
            await Ui.Expect(() => fake.Received.Any(m => (string?)m.Attribute("type") == "chat" && (string?)m.Attribute("to") is { } to && to.StartsWith(BobJid, StringComparison.Ordinal)
                                                       && m.Value.Contains("Made-up answer: tomorrow", StringComparison.Ordinal)), "the answer did not reach them", 10);
            await Ui.Expect(() => tab.Lines.Any(l => l.Body == "Made-up answer: tomorrow"), "the answer is not shown");
            Ui.Shot(window, "chat-messages-jabber");

            // The conversation on a client panel: listed, opened, and what they write now shown.
            var dm = new PanelDmVm(vm);
            dm.Start();
            dm.Start();
            Check.That(!dm.HasNoPeople && dm.ShowNothingOpen && !dm.HasConversation, "the panel lists nobody, or opened a conversation by itself");
            var bob = dm.People.First(p => p.Summary.Key.Source == JabberDmSource.Name && p.Summary.Key.ServerId == account);
            dm.SelectedPerson = bob;
            dm.SelectedPerson = null;
            if (await Ui.Expect(() => dm.HasConversation && dm.Conversation!.Key == bob.Summary.Key, "the panel did not open the conversation"))
            {
                await Ui.Expect(() => dm.Conversation!.Lines.Any(l => l.Body == "Made-up answer: tomorrow"), "the panel's conversation is empty");
                fake.SendChat(BobJid + "/desk", "una", "Made-up follow-up on the panel");
                await Ui.Expect(() => dm.Conversation!.Lines.Any(l => l.Body == "Made-up follow-up on the panel"), "what they wrote now is not on the panel", 15);
                dm.MarkRead();
            }
            dm.Dispose();
            dm.Dispose();
        }
        finally { Ui.CloseTool("messages"); }
    }

    // ── Disconnect and delete ────────────────────────────────────────────────
    private static async Task JabberDeleteAsync(int account)
    {
        var vm = Ui.Vm.JabberVm;
        if (account == 0 || vm.Rows.FirstOrDefault(r => r.IsAccount && r.AccountId == account) is not { } row) return;
        vm.SelectedRow = row;
        await Ui.Settle();
        if (JabberService.SessionOf(account) is { State: JabberState.Connected })
        {
            await Exec(vm.DisconnectCommand, "disconnecting");
            await Ui.Expect(() => JabberService.SessionOf(account) is { State: JabberState.Offline }, "Disconnect did not leave the server", 10);
        }
        var confirm = vm.Confirm;
        vm.Confirm = _ => Task.FromResult(true);
        try { await Exec(vm.DeleteAccountCommand, "deleting the account"); }
        finally { vm.Confirm = confirm; }
        await Ui.Expect(() => JabberService.SessionOf(account) is null && !vm.Rows.Any(r => r.AccountId == account), "the account is still listed");
        await using var db = await Ui.Db.CreateDbContextAsync();
        Check.That(!await db.JabberAccounts.AnyAsync(), "the account is still in the database");
    }
}
