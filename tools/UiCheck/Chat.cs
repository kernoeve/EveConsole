using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Messages;
using EveConsole.Services.Mumble;
using EveConsole.Tools.FakeVoice;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  The chat pass: the voice and chat screens USED against a made-up voice server on this machine
//  (tools/FakeVoice/FakeMumbleServer.cs), with made-up sound devices under the app
//  (tools/FakeVoice/FakeSoundCard.cs, installed before the app starts).
//
//  The app is one person on the server; a second, the "bot", is a bare connection of its own that
//  talks, writes and is acted on. Everything is checked where it lands: on the server (what it
//  was sent), at the bot (what it heard or read), and on the screens (what they show).
//
//  Then the same on a made-up chat (XMPP) server, Chat.Jabber.cs, and on a made-up IRC server,
//  Chat.Irc.cs.
//
//  UICHECK_CHAT_ONLY=1 runs only this pass, for working on it; CI never sets it.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Chat
{
    public const string Me = "Una Uniform";
    public const string BotName = "Bob Bravo";

    private static FakeSoundCard _card = null!;
    private static FakeDevice _mic = null!, _speakers = null!, _deskMic = null!;
    private const string DeskMic = "Desk Microphone (Made-up Sound Blaster)";

    /// <summary>The sound devices the app finds, and where its players play, for the whole run. ⚠️ Before the app starts: it lists them at once.</summary>
    public static void InstallSoundCard()
    {
        _card = new FakeSoundCard();
        _mic = _card.AddInput("Headset Microphone (Made-up USB Audio)", isDefault: true);
        _speakers = _card.AddOutput("Headset Earphones (Made-up USB Audio)", isDefault: true);
        _deskMic = _card.AddInput(DeskMic);
        // The same headset again as Windows lists it under other names: MME cuts names at 31 characters, and WASAPI's
        // copy will not record at speech input's 16 kHz. Neither may be offered as a microphone of its own.
        _card.AddInput(_mic.Name[..31], hostApi: FakeSoundCard.Mme);
        _card.AddInput("Studio Microphone (Made-up Shared Mode)", hostApi: FakeSoundCard.Wasapi);
        _card.AddOutput("Desk Speakers (Made-up Sound Blaster)");
        PortAudioHost.ForChecks = _card;
        VlcRuntime.PlayerForChecks = TapPlayer;
    }

    public static async Task RunAsync()
    {
        Console.WriteLine();
        Console.WriteLine("chat");

        await using var server = new FakeMumbleServer();
        var bot = new Bot(server);
        try
        {
            var ctx = new Context(server, bot);
            await Run("mumble server and tree", () => ServerAndTreeAsync(ctx));
            if (ctx.Session is { State: MumbleState.Connected })
            {
                await Run("mumble channels", () => ChannelsAsync(ctx));
                await Run("mumble people", () => PeopleAsync(ctx));
                await Run("mumble permissions", () => AclAsync(ctx));
                await Run("mumble voice", () => VoiceAsync(ctx));
                await Run("mumble sound settings", () => SoundAsync(ctx));
                await Run("group chat on mumble", () => GroupChatAsync(ctx));
                await Run("messages on mumble", () => MessagesAsync(ctx));
                await Run("mumble bans", () => BansAsync(ctx));
            }
            await Run("mumble disconnect and delete", () => DeleteAsync(ctx));
        }
        finally
        {
            await bot.DisposeAsync();
        }

        Check.Where = "chat end";
        Check.That(server.Faults.IsEmpty, $"the made-up voice server failed: {string.Join(" | ", server.Faults.Select(f => f.Message))}");

        await Run("speech input", SpeechAsync);
        await Run("speech output", SpeechOutAsync);
        await JabberAsync();
        await IrcAsync();
    }

    private static async Task Run(string name, Func<Task> body)
    {
        Check.Where = name;
        var clock = Stopwatch.StartNew();
        var checksBefore = Check.Count;
        var failuresBefore = Check.Failures.Count;
        try
        {
            await AppLog.MarkAsync();
            await body();
            await Ui.Settle();
            await AppLog.ExpectNoneAsync(name);
        }
        catch (Exception ex)
        {
            Check.Fail($"threw: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        }
        foreach (var w in Ui.Windows.Where(w => w is not MainWindow)) w.Close();
        await Ui.Settle();
        var bad = Check.Failures.Count - failuresBefore;
        Console.WriteLine($"  {name,-28} {Check.Count - checksBefore,3} checks  {(bad == 0 ? "ok" : $"{bad} failure(s)"),-14} {clock.Elapsed.TotalSeconds,5:0.0} s");
    }

    /// <summary>What the sections share: the server, the bot, and the app's own side of it.</summary>
    private sealed class Context(FakeMumbleServer server, Bot bot)
    {
        public FakeMumbleServer Server { get; } = server;
        public Bot Bot { get; } = bot;
        public MumbleService Service => Ui.Services.GetRequiredService<MumbleService>();
        public MumbleViewModel Vm => Ui.Vm.MumbleVm;
        public int ServerId { get; set; }
        public MumbleSession? Session => Service.SessionOf(ServerId);
        public MumbleClient? Client => Session?.Client;
        public uint Channel(string name) => Server.ChannelId(name) ?? throw new InvalidOperationException($"no channel {name}");

        public MumbleRowVm? Row(MumbleRowKind kind, string text) =>
            Vm.Rows.FirstOrDefault(r => r.Kind == kind && r.ServerId == ServerId && r.Text == text);

        /// <summary>Selects a row of the tree, waiting for it to be listed.</summary>
        public async Task<MumbleRowVm?> Pick(MumbleRowKind kind, string text)
        {
            if (!await Ui.Expect(() => Row(kind, text) is not null, $"the tree does not list {kind} '{text}'")) return null;
            Vm.SelectedRow = Row(kind, text);
            await Ui.Settle();
            return Vm.SelectedRow;
        }
    }

    private static Task Exec(ReactiveUI.Reactive.ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> command, string what) =>
        Ui.Wait(command.Execute().ToTask(), what);

    // ── Adding the server, trusting it, the tree ─────────────────────────────
    // Guards the Servers tab: a new server is made under a placeholder name and saved as it is
    // typed; Connect refuses one with no name to log in as; the first connection stops at the
    // server's unknown certificate and says so, and trusting it connects; the tree then lists the
    // server, its channels and who is on it, the app's own person marked as itself.
    private static async Task ServerAndTreeAsync(Context c)
    {
        var settings = await OpenSettingsAsync();
        if (settings is null) return;
        var vm = c.Vm;

        await Exec(vm.AddServerCommand, "adding a server");
        if (!await Ui.Expect(() => vm.HasSelectedServer && vm.ServerItems.Count == 1, "Add made no server, or did not select it")) return;
        Check.Equal(MumbleText.NewServer, vm.EditName, "a new server's name");
        c.ServerId = vm.ServerItems[0].ServerId;

        vm.EditName = "Made-up Voice";
        vm.EditHost = c.Server.Host;
        vm.EditPort = c.Server.Port;
        await vm.FlushAsync();
        await Exec(vm.ConnectCommand, "Connect with no name to log in as");
        Check.Equal(MumbleText.HostAndNameRequired, vm.StatusText, "what Connect says with no name");

        vm.EditUsername = Me;
        await vm.FlushAsync();
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var saved = await db.MumbleServers.AsNoTracking().SingleOrDefaultAsync(s => s.Id == c.ServerId);
            Check.That(saved is { Name: "Made-up Voice", Username: Me } && saved.Host == c.Server.Host && saved.Port == c.Server.Port,
                       $"the server as saved: {saved?.Name}/{saved?.Username}@{saved?.Host}:{saved?.Port}");
        }

        await Exec(vm.ConnectCommand, "Connect");
        if (!await Ui.Expect(() => vm.HasCertificateProblem, "an unknown certificate was not asked about", 20)) return;
        Check.That(vm.CertificateText.Length > 0, "the certificate question says nothing");
        Check.That(c.Session?.State != MumbleState.Connected, "connected to a server whose certificate was never trusted");

        await Exec(vm.TrustCertificateCommand, "trusting the certificate");
        if (!await Ui.Expect(() => c.Session is { State: MumbleState.Connected } && c.Server.Users.Contains(Me), "trusting the certificate did not connect", 20)) return;
        await Ui.Expect(() => !vm.HasCertificateProblem, "still asking about the certificate once trusted");
        await using (var db = await Ui.Db.CreateDbContextAsync())
            Check.Equal(c.Server.Fingerprint, (await db.MumbleServers.AsNoTracking().SingleAsync(s => s.Id == c.ServerId)).TrustedCertificate,
                        "the certificate kept as trusted");

        await c.Bot.ConnectAsync();
        var people = await Ui.Until(() => c.Client?.UserOf(c.Bot.Session) is not null, 15);
        Check.That(people, "the app never heard of the second person");

        // People are not in the tree unless asked for; the channels say how many are in them.
        vm.ShowPeople = false;
        await Ui.Expect(() => vm.Rows.Any(r => r.IsChannel && r.ServerId == c.ServerId && r.Id == 0 && r.People == 2),
                        "the root channel does not count the two people in it");
        Check.That(!vm.Rows.Any(r => r.IsUser && r.ServerId == c.ServerId), "people are listed with people turned off");

        // Finding someone shows only them, and the way to them.
        vm.FindPerson = "bravo";
        await Ui.Expect(() => c.Row(MumbleRowKind.User, BotName) is not null && c.Row(MumbleRowKind.User, Me) is null, "finding 'bravo' does not show only the second person");
        vm.FindPerson = "";
        vm.ShowPeople = true;
        await Ui.Expect(() => c.Row(MumbleRowKind.User, BotName) is not null && c.Row(MumbleRowKind.User, Me) is not null, "the tree does not list the people with people turned on");

        // A channel with channels under it and no one in them is closed until opened.
        foreach (var channel in new[] { "Fleet Ops", "Logistics", "Quiet Room" })
            Check.That(c.Row(MumbleRowKind.Channel, channel) is not null, $"the tree does not list the channel '{channel}'");
        if (c.Row(MumbleRowKind.Channel, "Wing One") is null && c.Row(MumbleRowKind.Channel, "Fleet Ops") is { } fleetRow)
            vm.ToggleChannel(fleetRow);
        await Ui.Expect(() => c.Row(MumbleRowKind.Channel, "Wing One") is { Depth: 3 }, "opening Fleet Ops does not show Wing One under it");
        Check.That(vm.Rows.Any(r => r.Kind == MumbleRowKind.Server && r.ServerId == c.ServerId), "the tree does not list the server");
        Check.That(c.Row(MumbleRowKind.User, Me) is { IsMe: true }, "the app's own person is not marked as itself");
        Check.That(c.Row(MumbleRowKind.User, BotName) is { IsMe: false }, "the other person is marked as the app's own");

        await c.Pick(MumbleRowKind.Server, "Made-up Voice");
        Check.That(vm.ShowServer && vm.Subtitle.Contains($"{Me}@{c.Server.Host}:{c.Server.Port}", StringComparison.Ordinal),
                   $"the server's detail reads '{vm.Subtitle}'");
        Check.That(vm.ServerWelcome.Contains("made-up voice server", StringComparison.OrdinalIgnoreCase), $"the welcome reads '{vm.ServerWelcome}'");
        Ui.Shot(settings, "chat-mumble-tree");
    }

    // ── Channels ─────────────────────────────────────────────────────────────
    // Guards what is done to channels from the tree: joining one moves the app there on the
    // server; a description written and saved reaches the server; linking to the app's own
    // channel and listening to another are set and taken back; a channel made from the tree is
    // made, under the one it was made from, and removed again.
    private static async Task ChannelsAsync(Context c)
    {
        var vm = c.Vm;
        var logistics = c.Channel("Logistics");
        if (await c.Pick(MumbleRowKind.Channel, "Logistics") is null) return;
        if (!await Ui.Expect(() => vm.CanJoin, "Join is not offered for another channel")) return;
        await Exec(vm.JoinChannelCommand, "joining Logistics");
        await Ui.Expect(() => c.Server.ChannelOf(Me) == logistics, "joining did not move the app's person on the server");
        await Ui.Expect(() => vm.ReachText.Contains("Logistics", StringComparison.Ordinal), $"what the keys reach reads '{vm.ReachText}'");

        var fleet = c.Channel("Fleet Ops");
        await c.Pick(MumbleRowKind.Channel, "Fleet Ops");
        Check.That(vm.ShowChannel && vm.EditChannelName == "Fleet Ops", $"the channel's name box reads '{vm.EditChannelName}'");
        vm.EditChannelDescription = "Made-up briefings, every evening";
        await Exec(vm.SaveChannelCommand, "saving the channel");
        await Ui.Expect(() => c.Server.ChannelDescription(fleet).Contains("Made-up briefings", StringComparison.Ordinal), "the description did not reach the server");

        await Ui.Expect(() => vm.CanLinkChannel, "Link is not offered for another channel");
        await Exec(vm.ToggleLinkCommand, "linking Fleet Ops");
        await Ui.Expect(() => c.Server.Linked(fleet, logistics) && vm.IsLinkedToMine, "the link was not made, or not shown");
        await Exec(vm.ToggleLinkCommand, "unlinking Fleet Ops");
        await Ui.Expect(() => !c.Server.Linked(fleet, logistics) && !vm.IsLinkedToMine, "the link was not taken away");

        var quiet = c.Channel("Quiet Room");
        await c.Pick(MumbleRowKind.Channel, "Quiet Room");
        await Ui.Expect(() => vm.CanListen, "Listen is not offered for another channel");
        await Exec(vm.ToggleListenCommand, "listening to Quiet Room");
        await Ui.Expect(() => c.Client?.Me?.ListeningTo.Contains(quiet) == true && vm.IsListening, "listening was not set");
        await Exec(vm.ToggleListenCommand, "no longer listening");
        await Ui.Expect(() => c.Client?.Me?.ListeningTo.Contains(quiet) == false && !vm.IsListening, "listening was not taken back");

        var parent = await c.Pick(MumbleRowKind.Channel, "Fleet Ops");
        if (parent is null) return;
        await vm.CreateChannelAsync(parent, "Made-up Briefing Room", temporary: false);
        if (await c.Pick(MumbleRowKind.Channel, "Made-up Briefing Room") is { } made)
        {
            await Ui.Expect(() => c.Client?.ChannelOf(made.Id)?.Parent == fleet, "the new channel is not under the one it was made from");
            await vm.RemoveChannelAsync(made);
            await Ui.Expect(() => !c.Server.HasChannel("Made-up Briefing Room") && c.Row(MumbleRowKind.Channel, "Made-up Briefing Room") is null,
                            "the new channel was not removed");
        }
    }

    // ── People ───────────────────────────────────────────────────────────────
    // Guards what is done to a person from the tree: server mute, priority speaker, this PC's own
    // mute, ignore and volume for them, moving them to the app's channel, registering them; and
    // the app's own comment, saved to the server.
    private static async Task PeopleAsync(Context c)
    {
        var vm = c.Vm;
        if (await c.Pick(MumbleRowKind.User, BotName) is null) return;
        Check.That(vm.ShowOtherPerson && !vm.SelectedIsMe, "the other person's detail is not shown");
        await Ui.Expect(() => vm.CanServerMute && vm.CanMovePerson && vm.CanKick, "the person's admin controls are not offered");
        Func<MumbleUser?> bob = () => c.Client?.UserOf(c.Bot.Session);

        await Exec(vm.ToggleServerMuteCommand, "server-muting the other person");
        await Ui.Expect(() => bob() is { Mute: true } && vm.IsServerMuted, "the server mute did not take, or is not shown");
        await Exec(vm.ToggleServerMuteCommand, "taking the server mute off");
        await Ui.Expect(() => bob() is { Mute: false } && !vm.IsServerMuted, "the server mute did not come off");

        await Exec(vm.TogglePriorityCommand, "making them priority speaker");
        await Ui.Expect(() => bob() is { PrioritySpeaker: true } && vm.IsPriority, "priority speaker did not take");
        await Exec(vm.TogglePriorityCommand, "no longer priority speaker");
        await Ui.Expect(() => bob() is { PrioritySpeaker: false }, "priority speaker did not come off");

        await Exec(vm.ToggleLocalMuteCommand, "muting them here");
        await Ui.Expect(() => bob() is { } b && c.Session!.IsLocalMuted(b) && vm.IsPersonLocalMuted, "muting here did not take");
        await Exec(vm.ToggleLocalMuteCommand, "unmuting them here");
        await Ui.Expect(() => bob() is { } b && !c.Session!.IsLocalMuted(b), "muting here did not come off");

        await Exec(vm.ToggleIgnoreCommand, "ignoring their text");
        await Ui.Expect(() => bob() is { } b && c.Session!.IsIgnored(b) && vm.IsPersonIgnored, "ignoring did not take");
        await Exec(vm.ToggleIgnoreCommand, "no longer ignoring");
        await Ui.Expect(() => bob() is { } b && !c.Session!.IsIgnored(b), "ignoring did not come off");

        vm.UserVolume = 40;
        await Ui.Expect(() => bob() is { } b && Math.Abs(c.Session!.VolumeOf(b) - 0.4) < 0.01, "their volume was not set");
        vm.UserVolume = 100;
        await Ui.Expect(() => bob() is { } b && Math.Abs(c.Session!.VolumeOf(b) - 1.0) < 0.01, "their volume was not put back");

        c.Server.Move(BotName, c.Channel("Quiet Room"));
        await Ui.Expect(() => bob()?.ChannelId == c.Channel("Quiet Room"), "the made-up server's move was not seen");
        await c.Pick(MumbleRowKind.User, BotName);
        await Exec(vm.MoveToMineCommand, "moving them to the app's channel");
        await Ui.Expect(() => c.Server.ChannelOf(BotName) == c.Client?.Me?.ChannelId, "they were not moved to the app's channel");

        if (await c.Pick(MumbleRowKind.User, BotName) is { } row)
        {
            await vm.RegisterAsync(row);
            await Ui.Expect(() => bob()?.UserId is not null, "registering them gave them no user id");
        }

        if (await c.Pick(MumbleRowKind.User, Me) is null) return;
        Check.That(vm.ShowMe && vm.SelectedIsMe, "the app's own detail is not shown for itself");
        vm.MyComment = "Made-up comment: on the made-up fleet tonight";
        await Exec(vm.SaveCommentCommand, "saving the comment");
        await Ui.Expect(() => c.Server.CommentOf(Me).Contains("on the made-up fleet tonight", StringComparison.Ordinal), "the comment did not reach the server");
    }

    // ── Permissions ──────────────────────────────────────────────────────────
    // Guards the permissions window: it loads the channel's lines and groups from the server;
    // refuses a group named like one of the server's own; a line for a person no one has heard of
    // is refused with the reason; a line for a registered person, a new group with them in it,
    // saved, reaches the server as ids and is read back as saved.
    private static async Task AclAsync(Context c)
    {
        var vm = c.Vm;
        var fleet = c.Channel("Fleet Ops");
        if (await c.Pick(MumbleRowKind.Channel, "Fleet Ops") is null || c.Client is not { } client) return;
        await Ui.Expect(() => vm.CanEditAcl, "editing permissions is not offered");
        var botId = client.UserOf(c.Bot.Session)?.UserId;
        if (!Check.That(botId is not null, "the second person is not registered (see 'mumble people')")) return;

        var window = MumbleAclWindow.ShowFor(client, fleet, "Fleet Ops", Ui.Main);
        try
        {
            var acl = (MumbleAclEditorVm)window.DataContext!;
            if (!await Ui.Expect(() => acl.IsLoaded && acl.Entries.Count > 0 && acl.Groups.Count > 0, "the permissions did not load", 15)) return;
            Check.That(acl.Entries.Any(e => e.Inherited), "no line inherited from the root is shown");
            Check.That(acl.GroupChoices.Contains("fc"), "the channel's groups are not offered for a line");
            // The made-up server's channels have a line for someone it has no name for (an id with no one registered under it).
            var unnamed = acl.Entries.Where(e => !e.Inherited && e.UserId is { } id && client.RegisteredName(id) is null).Select(e => e.UserId!.Value).ToList();
            Check.That(unnamed.Count > 0, "no line for an unnamed person to keep (the made-up server's own lines changed?)");

            acl.NewGroupName = "in";
            await Exec(acl.AddGroupCommand, "adding a group named like the server's own");
            Check.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, MumbleText.AclGroupNameTaken, "in"), acl.StatusText, "what a taken group name says");

            await Exec(acl.AddEntryCommand, "adding a line");
            var line = acl.SelectedEntry!;
            line.ForUser = true;
            line.UserName = "Nobody Made Up";
            await Exec(acl.SaveCommand, "saving a line for no one known");
            await Ui.Expect(() => acl.StatusText == string.Format(System.Globalization.CultureInfo.CurrentCulture, MumbleText.AclNoSuchUser, "Nobody Made Up"),
                            $"a line for no one known: '{acl.StatusText}'", 15);

            line.UserName = BotName;
            var enter = line.Permissions.First(p => p.Bit == MumblePermission.Enter);
            enter.Deny = true;
            acl.NewGroupName = "madeupwing";
            await Exec(acl.AddGroupCommand, "adding a group");
            var group = acl.SelectedGroup!;
            Check.Equal("madeupwing", group.Name, "the group added");
            group.NewMember = BotName;
            await Exec(group.AddMemberCommand, "adding a member");
            Check.That(group.Members.Any(m => m.Name == BotName), "the member is not listed");

            await Exec(acl.SaveCommand, "saving");
            await Ui.Expect(() => acl.StatusText == MumbleText.AclSaved, $"saving said '{acl.StatusText}'", 15);
            var kept = c.Server.AclOf(fleet);
            Check.That(kept?.Entries.Any(e => !e.Inherited && e.UserId == botId && e.Deny.HasFlag(MumblePermission.Enter)) == true,
                       "the server did not get the person's line, by id, denying Enter");
            Check.That(kept?.Groups.Any(g => g.Name == "madeupwing" && g.Add.Contains(botId!.Value)) == true,
                       "the server did not get the new group with its member");
            Check.That(unnamed.All(id => kept?.Entries.Any(e => !e.Inherited && e.UserId == id) == true), "a line for someone the server has no name for was lost");
            Ui.Shot(window, "chat-mumble-permissions");
        }
        finally { window.Close(); }
    }

    // ── Voice ────────────────────────────────────────────────────────────────
    // Guards voice through the screens: the bot's tone comes out of the app's made-up speakers at
    // its pitch and the tree marks the bot as talking; what the app says into its made-up
    // microphone reaches the bot.
    private static async Task VoiceAsync(Context c)
    {
        var mark = _speakers.Played;
        var sawTalking = false;
        var talking = c.Bot.TalkAsync(440, TimeSpan.FromSeconds(1.5));
        await Ui.Until(() => sawTalking = c.Row(MumbleRowKind.User, BotName)?.Talking == true, 5);
        await talking;
        Check.That(sawTalking, "the tree never marked the bot as talking");
        await Ui.Until(() => _speakers.Played - mark > 48_000 * 2, 5);
        var heard = Sound.Heard(_speakers.PlayedSince(mark));
        var hz = heard.Length > 4800 ? Sound.LoudestHz(heard, 48_000, 300, 600) : 0;
        Check.That(Math.Abs(hz - 440) < 10, $"the app's speakers played {hz:0} Hz for the bot's 440 Hz ({heard.Length} samples heard)");

        if (c.Session is not { } session) return;
        _mic.Signal = Signals.Tone(660);
        var before = c.Bot.VoicePackets;
        c.Service.StartTalking(session, MumbleTalk.Channel);
        await Ui.Expect(() => c.Bot.VoicePackets - before > 50, "the bot heard nothing of the app talking", 10);
        c.Service.StopTalking(session);
        _mic.Signal = Signals.Silence;
        Check.That(c.Bot.VoiceFrom.Contains(c.Client?.Session ?? 0), "the voice the bot heard was not from the app's person");
    }

    // ── Sound settings ───────────────────────────────────────────────────────
    // Guards the Sound tab: it lists the made-up devices under the system default; picking one
    // sets the service and is kept; volume, gain, voice level and the switches reach the service.
    private static async Task SoundAsync(Context c)
    {
        var vm = c.Vm;
        var service = c.Service;
        vm.SubTab = 1;
        await Ui.Settle();
        Check.That(vm.IsAudioOpen, "the Sound tab is not open");
        Check.That(vm.InputDevices.FirstOrDefault() == MumbleText.SystemDefault && vm.InputDevices.Contains(DeskMic) && vm.InputDevices.Contains(_mic.Name),
                   $"microphones listed: {string.Join(", ", vm.InputDevices)}");
        Check.That(vm.OutputDevices.Contains(_speakers.Name), $"speakers listed: {string.Join(", ", vm.OutputDevices)}");

        vm.InputChoice = DeskMic;
        Check.Equal(DeskMic, service.InputDevice, "the microphone picked");
        await Ui.Settle(300);
        Check.Equal(DeskMic, Ui.Services.GetRequiredService<AppPreferencesService>().Get(MumbleService.InputDevicePref), "the microphone kept");
        vm.InputChoice = MumbleText.SystemDefault;
        Check.Equal("", service.InputDevice, "the system default picked again");

        vm.SpeakerVolume = 60;
        Check.That(Math.Abs(service.OutputVolume - 0.6) < 0.001, $"speaker volume {service.OutputVolume}");
        vm.MicGain = 150;
        Check.That(Math.Abs(service.MicrophoneGain - 1.5) < 0.001, $"microphone gain {service.MicrophoneGain}");
        vm.VoiceLevel = -30;
        Check.That(service.VoiceLevelDb == -30 && vm.VoiceLevelText.Contains("30", StringComparison.Ordinal), $"voice level {service.VoiceLevelDb}");
        Check.That(vm.MicLevelText.Length > 0, "the microphone's level says nothing");
        vm.TalkTone = true; Check.That(service.TalkTone, "the talk tone switch");
        vm.NoiseReduce = true; Check.That(service.NoiseReduce, "the noise switch");
        vm.AutoLevelVoice = false; Check.That(!service.AutoLevel, "the auto level switch");
        if (vm.EchoCancelAvailable) { vm.EchoCancel = true; Check.That(service.EchoCancel, "the echo switch"); vm.EchoCancel = false; }

        vm.SpeakerVolume = 100; vm.MicGain = 100; vm.VoiceLevel = MumbleService.DefaultVoiceLevelDb;
        vm.TalkTone = false; vm.NoiseReduce = false; vm.AutoLevelVoice = true;
        vm.SubTab = 0;
        await Ui.Settle(300);
    }

    // ── Group Chat ───────────────────────────────────────────────────────────
    // Guards the server's entry in Group Chat: listed and connected; what the bot writes in the
    // app's channel shows there; what is written and sent there reaches the bot.
    private static async Task GroupChatAsync(Context c)
    {
        var (window, _, vmObj) = await Ui.OpenTool("group_chat");
        if (vmObj is not GroupChatViewModel vm || window is null) return;
        try
        {
            if (!await Ui.Expect(() => vm.Rows.Any(r => r.IsMumble && r.ServerId == c.ServerId), "Group Chat does not list the voice server")) return;
            vm.SelectedRow = vm.Rows.First(r => r.IsMumble && r.ServerId == c.ServerId);
            await Ui.Expect(() => vm.ShowConversation && vm.ShowSubchannels, "the voice server's conversation is not shown");

            await c.Bot.Client!.SendTextToChannelAsync(c.Client!.Me!.ChannelId, "Made-up hello from the bot", default);
            await Ui.Expect(() => vm.Lines.Any(l => l.Body.Contains("Made-up hello from the bot", StringComparison.Ordinal) && l.Sender == BotName),
                            "what the bot wrote is not shown", 10);

            vm.Draft = "Made-up answer from the app";
            await Ui.Expect(() => vm.CanSend, "Group Chat cannot send to the voice server");
            await Exec(vm.SendCommand, "sending in Group Chat");
            await Ui.Expect(() => c.Bot.Texts.Any(t => t.Message.Contains("Made-up answer from the app", StringComparison.Ordinal) && t.Channels.Count > 0),
                            "what was sent did not reach the bot's channel", 10);
            await Ui.Expect(() => vm.Lines.Any(l => l.Sender == Me && l.Body.Contains("Made-up answer", StringComparison.Ordinal)), "what was sent is not shown, as the app's own");
            Ui.Shot(window, "chat-group-mumble");
        }
        finally { Ui.CloseTool("group_chat"); }
    }

    // ── Messages ─────────────────────────────────────────────────────────────
    // Guards a private conversation started from the tree: Message opens it in the Messages tool;
    // what is sent reaches only the bot; what the bot sends back shows in it.
    private static async Task MessagesAsync(Context c)
    {
        var vm = c.Vm;
        if (await c.Pick(MumbleRowKind.User, BotName) is null) return;
        await Exec(vm.MessagePersonCommand, "messaging the other person");
        var messages = Ui.Vm.MessagesVm;
        if (!await Ui.Expect(() => messages.SelectedTab is { } t && t.Key.Source == MumbleDmSource.Name && t.Key.ServerId == c.ServerId,
                             "Message did not open a conversation with them")) return;
        var tab = messages.SelectedTab!;

        tab.Draft = "Made-up private question";
        await Exec(tab.SendCommand, "sending privately");
        await Ui.Expect(() => c.Bot.Texts.Any(t => t.Message.Contains("Made-up private question", StringComparison.Ordinal) && t.Sessions.Contains(c.Bot.Session)),
                        "the private message did not reach the bot", 10);

        await c.Bot.Client!.SendTextToUserAsync(c.Client!.Me!.Session, "Made-up private answer", default);
        await Ui.Expect(() => tab.Lines.Any(l => l.Body.Contains("Made-up private answer", StringComparison.Ordinal)), "the answer is not shown in the conversation", 10);
        await Ui.Expect(() => tab.Lines.Any(l => l.Body.Contains("Made-up private question", StringComparison.Ordinal)), "what was sent is not shown in the conversation");

        var (window, _, _) = await Ui.OpenTool("messages");
        if (window is not null) Ui.Shot(window, "chat-messages-mumble");
        Ui.CloseTool("messages");
    }

    // ── Bans ─────────────────────────────────────────────────────────────────
    // Guards banning from the tree and the ban list: a ban removes the person and is listed;
    // lifting it empties the server's list.
    private static async Task BansAsync(Context c)
    {
        var vm = c.Vm;
        if (await c.Pick(MumbleRowKind.User, BotName) is not { } row) return;
        await vm.RemovePersonAsync(row, "Made-up reason", ban: true);
        await Ui.Expect(() => c.Server.BanCount == 1 && !c.Server.Users.Contains(BotName), "banning did not remove and ban them");
        await Ui.Expect(() => c.Row(MumbleRowKind.User, BotName) is null, "the banned person is still listed");

        await c.Pick(MumbleRowKind.Server, "Made-up Voice");
        await Ui.Expect(() => vm.CanSeeBans, "the ban list is not offered");
        await Exec(vm.ToggleBansCommand, "showing the bans");
        if (!await Ui.Expect(() => vm.ShowBans && vm.Bans.Count == 1, "the ban is not listed", 10)) return;
        await vm.UnbanAsync(vm.Bans[0]);
        await Ui.Expect(() => c.Server.BanCount == 0 && vm.HasNoBans, "lifting the ban did not empty the server's list");
        await Exec(vm.ToggleBansCommand, "hiding the bans");
    }

    // ── Disconnect and delete ────────────────────────────────────────────────
    // Guards the end of a server: Disconnect leaves it, offline, and lets the sound devices go;
    // Delete, once confirmed, takes it out of the list and the database.
    private static async Task DeleteAsync(Context c)
    {
        var vm = c.Vm;
        if (vm.ServerItems.FirstOrDefault(r => r.ServerId == c.ServerId) is not { } item) return;
        vm.SelectedServer = item;
        await Ui.Settle();

        if (c.Session is { State: MumbleState.Connected })
        {
            await Exec(vm.DisconnectCommand, "disconnecting");
            await Ui.Expect(() => c.Session is { State: MumbleState.Offline } && !c.Server.Users.Contains(Me), "Disconnect did not leave the server", 10);
            // ⚠️ The speakers stay open until the app ends (MumbleAudioDevices.StopOutput is for a change of device); the microphone must not.
            await Ui.Expect(() => _card.OpenOn(_mic) + _card.OpenOn(_deskMic) == 0, "a microphone is still open after leaving the only server", 10);
        }

        var confirm = vm.Confirm;
        vm.Confirm = _ => Task.FromResult(true);
        try { await Exec(vm.DeleteServerCommand, "deleting the server"); }
        finally { vm.Confirm = confirm; }
        await Ui.Expect(() => vm.ServerItems.Count == 0 && c.Service.SessionOf(c.ServerId) is null, "the server is still listed");
        await using var db = await Ui.Db.CreateDbContextAsync();
        Check.That(!await db.MumbleServers.AnyAsync(), "the server is still in the database");
    }

    private static async Task<SettingsWindow?> OpenSettingsAsync()
    {
        Ui.Vm.OpenSettingsTab?.Invoke(ShellText.NavMumble);
        if (!await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(w => w.IsVisible), "Settings did not open at Mumble", 20)) return null;
        var settings = Ui.Windows.OfType<SettingsWindow>().First();
        settings.Width = 1100; settings.Height = 900;
        await Ui.Settle(300);
        return settings;
    }

    /// <summary>A second person on the server: a bare connection that writes, talks and is acted on.</summary>
    private sealed class Bot(FakeMumbleServer server) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Task? _run;
        private long _voicePackets;

        public MumbleClient? Client { get; private set; }
        public uint Session => Client?.Session ?? 0;
        public ConcurrentQueue<MumbleTextMessage> Texts { get; } = new();
        public long VoicePackets => Interlocked.Read(ref _voicePackets);
        public ConcurrentDictionary<uint, bool> VoiceFromSet { get; } = new();
        public ICollection<uint> VoiceFrom => VoiceFromSet.Keys;

        public async Task ConnectAsync()
        {
            Client = new MumbleClient(new MumbleLogin(server.Host, server.Port, BotName, "", null, server.Fingerprint, []));
            Client.TextReceived += t => Texts.Enqueue(t);
            Client.VoiceReceived += p => { Interlocked.Increment(ref _voicePackets); VoiceFromSet[p.Session] = true; };
            await Client.ConnectAsync(_stop.Token);
            _run = Task.Run(() => Client.RunAsync(_stop.Token));
            Check.That(FakeSoundCard.WaitFor(() => server.Users.Contains(BotName), TimeSpan.FromSeconds(10)), "the bot did not get on the server");
        }

        /// <summary>A tone, sent as voice to its channel at the pace it would be spoken.</summary>
        public Task TalkAsync(double hz, TimeSpan length) => Task.Run(async () =>
        {
            if (Client is not { } client) return;
            var encoder = new MumbleEncoder(MumbleEncoder.BitrateFor(server.MaxBandwidth));
            var frame = new short[MumbleEncoder.FrameSamples];
            var frameMs = MumbleEncoder.FrameSamples * 1000.0 / 48_000;
            var frames = (int)(length.TotalMilliseconds / frameMs);
            var clock = Stopwatch.StartNew();
            long n = 0;
            for (var i = 0; i < frames; i++)
            {
                // Paced by the clock: as many frames as are due, then a short wait for the next.
                while (clock.Elapsed.TotalMilliseconds < i * frameMs) await Task.Delay(2);
                for (var s = 0; s < frame.Length; s++, n++) frame[s] = (short)(0.3 * short.MaxValue * Math.Sin(2 * Math.PI * hz * n / 48_000));
                await client.SendVoiceAsync(encoder.Encode(frame, 0, last: i == frames - 1), default);
            }
        });

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            if (_run is not null) try { await _run.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { /* ended by the stop or the server going */ }
            if (Client is not null) await Client.DisposeAsync();
            _stop.Dispose();
        }
    }
}
