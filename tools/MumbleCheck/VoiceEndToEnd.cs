using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Mumble;
using EveConsole.Tools.FakeVoice;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Tools.MumbleCheck;

/// <summary>Records one check: its name, whether it passed, and what was seen if not.</summary>
internal delegate void Checker(string name, bool ok, string detail = "");

/// <summary>
/// Two of the app's Mumble clients on a made-up server, each with made-up sound hardware (tools/FakeVoice): a tone into
/// one's microphone, encoded, sent, relayed and mixed, comes out of the other's speakers at the same pitch. Then what
/// changes that: push-to-talk, voice activation and its threshold, mute and deafen, volumes, a channel apart, echo
/// cancelling, and the speakers being unplugged, plugged back in, or dying without a word.
/// </summary>
internal static class VoiceEndToEnd
{
    private const int Rate = MumbleMixer.SampleRate;

    private sealed record Pc(MumbleService Service, MumbleSession Session, FakeDevice Mic, FakeDevice Speakers, IServiceProvider Services)
    {
        public MumbleUser? Other(string name) => Session.Client?.Users.FirstOrDefault(u => u.Name == name);
    }

    public static async Task RunAsync(string profile, Checker check)
    {
        var card = new FakeSoundCard();
        var headsetMic = card.AddInput("Headset Microphone (Made-up USB Audio)");
        var headset = card.AddOutput("Headset Earphones (Made-up USB Audio)");
        var deskMic = card.AddInput("Desk Microphone (Made-up Sound Blaster)");
        var desk = card.AddOutput("Desk Speakers (Made-up Sound Blaster)");
        // The system's defaults, which neither client chose: where sound goes when a chosen device is gone.
        var webcam = card.AddInput("Webcam Microphone (Made-up Camera)", isDefault: true);
        var monitor = card.AddOutput("Monitor Speakers (Made-up HDMI)", isDefault: true);

        // The same hardware again under the other host APIs, as Windows lists it, and one name MME cuts at 31 characters.
        card.AddInput(headsetMic.Name, hostApi: FakeSoundCard.Mme);
        card.AddInput(headsetMic.Name, hostApi: FakeSoundCard.Wasapi);
        card.AddInput("Headset Microphone (Made-up USB", hostApi: FakeSoundCard.Mme);
        card.AddInput("Capture Card (Made-up Exclusive)", hostApi: FakeSoundCard.WdmKs);
        card.AddOutput(desk.Name, hostApi: FakeSoundCard.Mme);
        PortAudioHost.ForChecks = card;

        var inputs = MumbleAudioDevices.InputNames();
        check("devices: each microphone listed once, whatever host APIs list it", inputs.Count == 3
              && inputs.Contains(headsetMic.Name) && inputs.Contains(deskMic.Name), string.Join(" | ", inputs));
        check("devices: a device only WDM-KS offers is never offered (it takes the device for itself)", !inputs.Any(n => n.Contains("Exclusive")));
        var outputs = MumbleAudioDevices.OutputNames();
        check("devices: each set of speakers listed once", outputs.Count == 3 && outputs.Contains(desk.Name), string.Join(" | ", outputs));

        await using var server = new FakeMumbleServer();
        var ann = await StartAsync(profile, "ann", 3, "Ann Alpha", server, headsetMic, headset);
        var bob = await StartAsync(profile, "bob", 7, "Bob Bravo", server, deskMic, desk);
        try
        {
            var connected = FakeSoundCard.WaitFor(() => ann.Session.State == MumbleState.Connected && bob.Session.State == MumbleState.Connected
                                              && ann.Other("Bob Bravo") is not null && bob.Other("Ann Alpha") is not null, TimeSpan.FromSeconds(20));
            check("connect: both clients log in to the made-up server", connected,
                  $"{ann.Session.State} {ann.Session.Detail} / {bob.Session.State} {bob.Session.Detail} | {string.Join(" | ", server.Faults)}");
            if (!connected) return;
            check("connect: each one's speakers open, on the device it was told", FakeSoundCard.WaitFor(() => card.OpenOn(headset) == 1 && card.OpenOn(desk) == 1, TimeSpan.FromSeconds(5)),
                  $"{card.OpenOn(headset)} {card.OpenOn(desk)}");
            check("connect: no microphone is open until someone talks", card.OpenOn(headsetMic) == 0 && card.OpenOn(deskMic) == 0);

            await PushToTalkAsync(ann, bob, card, check);
            await MuteAndDeafenAsync(ann, bob, server, check);
            await VolumesAsync(ann, bob, check);
            await VoiceActivationAsync(ann, bob, check);
            await TalkToneAsync(ann, check);
            await ChannelsAndTextAsync(ann, bob, server, check);
            await DevicesComeAndGoAsync(ann, bob, card, webcam, monitor, check);
            await EchoAsync(ann, bob, check);
            await NoiseAsync(ann, bob, check);
        }
        finally
        {
            await ann.Service.StopAsync();
            await bob.Service.StopAsync();
        }

        check("server: the made-up server itself never failed", server.Faults.IsEmpty, string.Join(" | ", server.Faults.Select(f => f.ToString())));
        check("stop: every stream on the made-up card is closed", FakeSoundCard.WaitFor(() => card.OpenStreams == 0, TimeSpan.FromSeconds(10)), $"{card.OpenStreams} open");
        foreach (var pc in new[] { ann, bob })
        {
            var errors = await ErrorsAsync(pc);
            check($"errors: none logged by {pc.Session.Server.Username}'s client", errors.Count == 0, string.Join(" | ", errors));
        }
        PortAudioHost.ForChecks = null;
    }

    // ── Setting up ──────────────────────────────────────────────────────────────────────

    private static async Task<Pc> StartAsync(string profile, string file, int id, string name, FakeMumbleServer server, FakeDevice mic, FakeDevice speakers)
    {
        var path = Path.Combine(profile, $"voice-{file}.db");
        var collection = new ServiceCollection();
        collection.AddDbContextFactory<AppDbContext>(o => o.UseSqlite($"Data Source={path}"));
        collection.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={path}"), optionsLifetime: ServiceLifetime.Singleton);
        var services = collection.BuildServiceProvider();
        var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            // An id of its own, so the two clients keep different certificates in the one profile.
            db.MumbleServers.Add(new MumbleServer { Id = id, Name = "Made-up Voice", Host = server.Host, Port = server.Port, Username = name, TrustedCertificate = server.Fingerprint });
            await db.SaveChangesAsync();
        }

        var service = new MumbleService(factory, new AppErrorLogger(services.GetRequiredService<IServiceScopeFactory>()))
        {
            InputDevice = mic.Name,
            OutputDevice = speakers.Name,
        };
        await service.StartAsync();
        var session = service.SessionOf(id)!;
        service.Connect(session);
        return new Pc(service, session, mic, speakers, services);
    }

    private static async Task<List<string>> ErrorsAsync(Pc pc)
    {
        // The log is written in the background; a moment for anything still on its way.
        await Task.Delay(300);
        await using var db = await pc.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return [.. (await db.AppErrors.AsNoTracking().ToListAsync()).Select(e => $"{e.Source}/{e.Context}: {e.Message}")];
    }

    /// <summary>Talks for this long, the way a key held down does, and gives back what the listener's speakers played.</summary>
    private static Task<short[]> TalkAsync(Pc talker, Pc listener, int ms, MumbleTalk mode = MumbleTalk.Shout) =>
        TalkAsync(talker, listener.Speakers, ms, mode);

    private static async Task<short[]> TalkAsync(Pc talker, FakeDevice speakers, int ms, MumbleTalk mode = MumbleTalk.Shout)
    {
        Quiet(speakers);
        var mark = speakers.Played;
        talker.Service.StartTalking(talker.Session, mode);
        await Task.Delay(ms);
        talker.Service.StopTalking(talker.Session);
        // The listener's jitter buffer, and the last of it played out.
        await Task.Delay(400);
        return speakers.PlayedSince(mark);
    }

    /// <summary>Waits until these speakers have played nothing for a while: what was said before has all come out.</summary>
    private static void Quiet(FakeDevice speakers) =>
        FakeSoundCard.WaitFor(() =>
        {
            var played = speakers.Played;
            return played > Rate / 2 && Sound.Db(speakers.PlayedSince(played - Rate * 3 / 10)) < -80;
        }, TimeSpan.FromSeconds(3));

    private static string Describe(short[] heard) =>
        $"{heard.Length * 1000 / Rate} ms recorded, {Sound.AudibleMs(heard, Rate)} ms audible, {Sound.Db(Sound.Heard(heard)):F1} dB, loudest {Sound.LoudestHz(Sound.Heard(heard), Rate):F0} Hz";

    // ── What is checked ─────────────────────────────────────────────────────────────────

    private static async Task PushToTalkAsync(Pc ann, Pc bob, FakeSoundCard card, Checker check)
    {
        ann.Mic.Signal = Signals.Tone(440, 0.3);
        var heard = await TalkAsync(ann, bob, 1500);
        var voice = Sound.Heard(heard);
        var loudest = Sound.LoudestHz(voice, Rate);
        check("talk: a 440 Hz tone into one microphone comes out of the other's speakers at 440 Hz", Math.Abs(loudest - 440) <= 5, Describe(heard));
        check("talk: by zero crossings too", Math.Abs(Sound.ZeroCrossingHz(voice, Rate) - 440) < 15, $"{Sound.ZeroCrossingHz(voice, Rate):F1} Hz");
        check("talk: the tone, not noise around it", Sound.Amplitude(voice, 440, Rate) > 10 * Sound.Amplitude(voice, 1000, Rate),
              $"440: {Sound.Amplitude(voice, 440, Rate):F0}, 1000: {Sound.Amplitude(voice, 1000, Rate):F0}");
        check("talk: for about as long as the key was held", Sound.AudibleMs(heard, Rate) is > 1200 and < 1800, Describe(heard));
        check("talk: brought to a speaking level by the automatic level", Sound.Db(voice) is > -30 and < -10, $"{Sound.Db(voice):F1} dB");
        check("talk: the server passed the voice on", ann.Session.Client is not null && bob.Session.Client is not null);
        check("talk: the microphone was opened for it", ann.Mic.Opened >= 1);

        var after = bob.Speakers.Played;
        await Task.Delay(600);
        check("talk: let go, and nothing more is heard", Sound.Db(bob.Speakers.PlayedSince(after)) < -80, $"{Sound.Db(bob.Speakers.PlayedSince(after)):F1} dB");

        // Who is talking, as the screens are told, while it is happening.
        ann.Service.StartTalking(ann.Session, MumbleTalk.Shout);
        var seen = FakeSoundCard.WaitFor(() => bob.Service.Talkers().Any(t => t.Name == "Ann Alpha" && !t.IsSelf && t.Mode == MumbleTalk.Shout), TimeSpan.FromSeconds(3));
        var self = ann.Service.Talkers().Any(t => t.IsSelf && t.Name == "Ann Alpha");
        ann.Service.StopTalking(ann.Session);
        check("talk: the listener's client shows who is talking, and how", seen);
        check("talk: the talker's own shows itself first", self);
        check("talk: and stops showing them once they let go", FakeSoundCard.WaitFor(() => bob.Service.Talkers().Count == 0, TimeSpan.FromSeconds(3)));

        // ⚠️ The microphone lingers a few seconds after a press, so the next press is instant, then closes: the system's
        // "in use" light means it.
        check("talk: the microphone closes a while after letting go", FakeSoundCard.WaitFor(() => card.OpenOn(ann.Mic) == 0, TimeSpan.FromSeconds(10)));
    }

    private static async Task MuteAndDeafenAsync(Pc ann, Pc bob, FakeMumbleServer server, Checker check)
    {
        await ann.Service.ToggleMuteAsync(ann.Session);
        check("mute: the server is told", FakeSoundCard.WaitFor(() => server.IsSelfMuted("Ann Alpha"), TimeSpan.FromSeconds(3)));
        check("mute: the listener's client sees it", FakeSoundCard.WaitFor(() => bob.Other("Ann Alpha")?.SelfMute == true, TimeSpan.FromSeconds(3)));
        var heard = await TalkAsync(ann, bob, 800);
        check("mute: a press sends nothing", Sound.AudibleMs(heard, Rate) == 0, Describe(heard));
        check("mute: and does not show as talking", ann.Session.TalkingNow == MumbleTalk.None);
        await ann.Service.ToggleMuteAsync(ann.Session);
        check("mute: off again", FakeSoundCard.WaitFor(() => !server.IsSelfMuted("Ann Alpha"), TimeSpan.FromSeconds(3)));

        await bob.Service.ToggleDeafenAsync(bob.Session);
        check("deafen: the server is told, muted with it", FakeSoundCard.WaitFor(() => server.IsSelfDeaf("Bob Bravo") && server.IsSelfMuted("Bob Bravo"), TimeSpan.FromSeconds(3)));
        heard = await TalkAsync(ann, bob, 800);
        check("deafen: nothing is heard", Sound.AudibleMs(heard, Rate) == 0, Describe(heard));
        await bob.Service.ToggleDeafenAsync(bob.Session);
        check("deafen: off again", FakeSoundCard.WaitFor(() => !server.IsSelfDeaf("Bob Bravo") && !server.IsSelfMuted("Bob Bravo"), TimeSpan.FromSeconds(3)));
        heard = await TalkAsync(ann, bob, 800);
        check("deafen: heard again after", Sound.AudibleMs(heard, Rate) > 500, Describe(heard));
    }

    private static async Task VolumesAsync(Pc ann, Pc bob, Checker check)
    {
        // Measured with the automatic level off on the talker's side, so the only change is the one being checked.
        ann.Service.AutoLevel = false;
        var full = Sound.Rms(Steady(await TalkAsync(ann, bob, 1200)));

        bob.Service.OutputVolume = 0.5;
        var half = Sound.Rms(Steady(await TalkAsync(ann, bob, 1200)));
        bob.Service.OutputVolume = 1.0;
        check("volume: the listener's speaker volume at a half halves it", full > 0 && Math.Abs(half / full - 0.5) < 0.08, $"{half:F0} of {full:F0}");

        var annSeen = bob.Other("Ann Alpha")!;
        await bob.Service.SetUserVolumeAsync(bob.Session, annSeen, 0.25);
        var quarter = Sound.Rms(Steady(await TalkAsync(ann, bob, 1200)));
        check("volume: one person's own volume", Math.Abs(quarter / full - 0.25) < 0.06, $"{quarter:F0} of {full:F0}");
        await bob.Service.SetUserVolumeAsync(bob.Session, annSeen, 1.0);

        await bob.Service.SetLocalMuteAsync(bob.Session, annSeen, true);
        var muted = await TalkAsync(ann, bob, 800);
        check("volume: muted for this listener alone, nothing", Sound.AudibleMs(muted, Rate) == 0, Describe(muted));
        await bob.Service.SetLocalMuteAsync(bob.Session, annSeen, false);

        ann.Service.MicrophoneGain = 0.5;
        var lowMic = Sound.Rms(Steady(await TalkAsync(ann, bob, 1200)));
        ann.Service.MicrophoneGain = 1.0;
        check("volume: the talker's microphone gain at a half", Math.Abs(lowMic / full - 0.5) < 0.08, $"{lowMic:F0} of {full:F0}");

        ann.Mic.Signal = Signals.Tone(440, 0.03);
        var quiet = Sound.Rms(Steady(await TalkAsync(ann, bob, 1200)));
        ann.Service.AutoLevel = true;
        var levelled = Sound.Rms(Steady(await TalkAsync(ann, bob, 2500)));
        ann.Mic.Signal = Signals.Tone(440, 0.3);
        check("volume: a quiet microphone is brought up by the automatic level", levelled > quiet * 2, $"{levelled:F0} vs {quiet:F0} without");
    }

    /// <summary>The middle of what was heard: past the codec's start and the level settling, before the end.</summary>
    private static short[] Steady(short[] heard)
    {
        var voice = Sound.Heard(heard);
        return voice.Length < Rate / 2 ? voice : voice[(voice.Length / 3)..(voice.Length * 5 / 6)];
    }

    private static async Task VoiceActivationAsync(Pc ann, Pc bob, Checker check)
    {
        // Quiet first: the microphone may still be open from the last press, and a frame of tone already on its way would
        // rightly open the gate.
        ann.Mic.Signal = Signals.Silence;
        await Task.Delay(300);
        ann.Session.Server.VoiceActivated = true;
        await ann.Service.SaveServerAsync(ann.Session.Server, null);
        check("voice: the microphone stays open for it", FakeSoundCard.WaitFor(() => ann.Service.Devices is { } && ann.Mic.Callbacks > 0 && ann.Service.MicLevelDb < -80, TimeSpan.FromSeconds(3)),
              $"{ann.Service.MicLevelDb:F0} dB");

        Quiet(bob.Speakers);
        var mark = bob.Speakers.Played;
        await Task.Delay(800);
        check("voice: silence sends nothing", Sound.AudibleMs(bob.Speakers.PlayedSince(mark), Rate) == 0, Describe(bob.Speakers.PlayedSince(mark)));

        // Speech-like: a tone that comes and goes, 400 ms on and 600 off.
        mark = bob.Speakers.Played;
        ann.Mic.Signal = Signals.Bursts(440, 0.3, 300, 900);
        await Task.Delay(3000);
        ann.Mic.Signal = Signals.Silence;
        await Task.Delay(1000);
        var heard = bob.Speakers.PlayedSince(mark);
        var audible = Sound.AudibleMs(heard, Rate);
        check("voice: talking opens it and is heard, at its pitch", audible is > 400 and < 2600 && Math.Abs(Sound.LoudestHz(Sound.Heard(heard), Rate) - 440) <= 5, Describe(heard));
        check("voice: and lets go between", audible < heard.Length * 1000 / Rate - 1500, Describe(heard));
        check("voice: ended once quiet", ann.Session.TalkingNow == MumbleTalk.None);

        ann.Service.VoiceLevelDb = -6;
        mark = bob.Speakers.Played;
        ann.Mic.Signal = Signals.Tone(440, 0.3);
        await Task.Delay(1200);
        ann.Mic.Signal = Signals.Silence;
        await Task.Delay(500);
        check("voice: under the threshold, nothing is sent", Sound.AudibleMs(bob.Speakers.PlayedSince(mark), Rate) == 0, Describe(bob.Speakers.PlayedSince(mark)));
        ann.Service.VoiceLevelDb = MumbleService.DefaultVoiceLevelDb;

        ann.Session.Server.VoiceActivated = false;
        await ann.Service.SaveServerAsync(ann.Session.Server, null);
        ann.Mic.Signal = Signals.Tone(440, 0.3);
    }

    private static async Task TalkToneAsync(Pc ann, Checker check)
    {
        ann.Service.TalkTone = true;
        var mark = ann.Speakers.Played;
        ann.Service.StartTalking(ann.Session, MumbleTalk.Shout);
        await Task.Delay(300);
        ann.Service.StopTalking(ann.Session);
        await Task.Delay(300);
        ann.Service.TalkTone = false;
        var cue = Sound.Heard(ann.Speakers.PlayedSince(mark));
        var pitch = Sound.LoudestHz(cue, Rate, 300, 1000);
        check("tone: the talker hears a short cue of their own on pressing and letting go", cue.Length > 0 && pitch is >= 460 and <= 740,
              $"{cue.Length * 1000 / Rate} ms, {pitch:F0} Hz");
    }

    private static async Task ChannelsAndTextAsync(Pc ann, Pc bob, FakeMumbleServer server, Checker check)
    {
        var logistics = server.ChannelId("Logistics")!.Value;
        await bob.Service.JoinChannelAsync(bob.Session, logistics);
        check("channels: moving is seen by the server and the other client", FakeSoundCard.WaitFor(() => server.ChannelOf("Bob Bravo") == logistics
              && ann.Other("Bob Bravo")?.ChannelId == logistics, TimeSpan.FromSeconds(3)));
        var heard = await TalkAsync(ann, bob, 800);
        check("channels: talk in another channel is not heard", Sound.AudibleMs(heard, Rate) == 0, Describe(heard));

        // Whisper to a channel: a saved target, set on the server and named by each packet.
        var lines = new List<MumbleChatLine>();
        bob.Service.ChatReceived += (_, line) => { lock (lines) lines.Add(line); };
        await ann.Service.SendTextAsync(ann.Session, "Form up <here> & wait", logistics);
        check("text: a line to another channel arrives, as words", FakeSoundCard.WaitFor(() => { lock (lines) return lines.Any(l => l.Text == "Form up <here> & wait" && l.Sender == "Ann Alpha" && l.Channel == "Logistics"); }, TimeSpan.FromSeconds(3)),
              string.Join(" | ", lines.Select(l => $"{l.Sender}: {l.Text} in {l.Channel}")));
        check("text: and is kept on the sender's side too", ann.Session.Chat.Any(l => l.IsOutgoing && l.Text == "Form up <here> & wait"));

        var stored = new TaskCompletionSource<MumbleDirectMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        bob.Service.DirectStored += m => { if (!m.IsOutgoing) stored.TrySetResult(m); };
        await ann.Service.SendPrivateTextAsync(ann.Session, ann.Other("Bob Bravo")!, "Just you");
        var got = await Task.WhenAny(stored.Task, Task.Delay(3000)) == stored.Task ? stored.Task.Result : null;
        check("text: a private line is filed under who sent it", got is { PeerName: "Ann Alpha", Body: "Just you", IsRead: false });
        var summaries = await bob.Service.DirectSummariesAsync();
        check("text: and listed with one unread", summaries.Any(s => s.PeerName == "Ann Alpha" && s.Unread == 1), string.Join(" | ", summaries));

        await bob.Service.JoinChannelAsync(bob.Session, 0);
        check("channels: back together", FakeSoundCard.WaitFor(() => ann.Other("Bob Bravo")?.ChannelId == 0, TimeSpan.FromSeconds(3)));
    }

    private static async Task DevicesComeAndGoAsync(Pc ann, Pc bob, FakeSoundCard card, FakeDevice webcam, FakeDevice monitor, Checker check)
    {
        var starts = card.Starts;
        bob.Speakers.Unplug();
        check("unplug: the device watch reads the list again", FakeSoundCard.WaitFor(() => card.Starts > starts, TimeSpan.FromSeconds(5)), $"{card.Starts} starts");
        check("unplug: the listener's sound falls back to the system's default speakers", FakeSoundCard.WaitFor(() => card.OpenOn(monitor) == 1 && card.OpenOn(bob.Speakers) == 0, TimeSpan.FromSeconds(5)),
              $"{card.OpenOn(monitor)} on the default");
        var heard = await TalkAsync(ann, monitor, 1000);
        check("unplug: and still hears, there", Math.Abs(Sound.LoudestHz(Sound.Heard(heard), Rate) - 440) <= 5, Describe(heard));

        starts = card.Starts;
        bob.Speakers.PlugIn();
        check("plug in: the list is read again", FakeSoundCard.WaitFor(() => card.Starts > starts, TimeSpan.FromSeconds(5)));
        check("plug in: the chosen speakers are used again", FakeSoundCard.WaitFor(() => card.OpenOn(bob.Speakers) == 1 && card.OpenOn(monitor) == 0, TimeSpan.FromSeconds(5)));
        heard = await TalkAsync(ann, bob, 1000);
        check("plug in: and heard on them", Sound.AudibleMs(heard, Rate) > 600, Describe(heard));

        // ⚠️ As an unplugged USB headset's stream does: it stops calling back and says nothing, and the list still has it.
        var opened = bob.Speakers.Opened;
        starts = card.Starts;
        check("dead: a stream that stops calling back", bob.Speakers.StallOpenStreams() == 1);
        check("dead: is found within a second or two and the list read again", FakeSoundCard.WaitFor(() => card.Starts > starts && bob.Speakers.Opened > opened, TimeSpan.FromSeconds(6)),
              $"{card.Starts - starts} restarts, {bob.Speakers.Opened - opened} opened");
        heard = await TalkAsync(ann, bob, 1000);
        check("dead: and sound comes back", Sound.AudibleMs(heard, Rate) > 600, Describe(heard));

        // The microphone unplugged while talking: the press carries on, on the default one.
        ann.Service.StartTalking(ann.Session, MumbleTalk.Shout);
        check("unplug mic: open while talking", FakeSoundCard.WaitFor(() => card.OpenOn(ann.Mic) == 1, TimeSpan.FromSeconds(3)));
        starts = card.Starts;
        webcam.Signal = Signals.Tone(523, 0.3);
        var mark = bob.Speakers.Played;
        ann.Mic.Unplug();
        check("unplug mic: the talker's microphone falls back to the default", FakeSoundCard.WaitFor(() => card.Starts > starts && card.OpenOn(webcam) == 1, TimeSpan.FromSeconds(6)),
              $"{card.OpenOn(webcam)} on the default");
        await Task.Delay(800);
        var fromWebcam = Sound.Heard(bob.Speakers.PlayedSince(mark));
        check("unplug mic: and the press carries on through it", Math.Abs(Sound.LoudestHz(fromWebcam, Rate) - 523) <= 5, Describe(fromWebcam));
        ann.Service.StopTalking(ann.Session);
        ann.Mic.PlugIn();
        check("unplug mic: and back after", FakeSoundCard.WaitFor(() => card.Starts > starts + 1, TimeSpan.FromSeconds(6)));
        await Task.Delay(300);
    }

    private static async Task EchoAsync(Pc ann, Pc bob, Checker check)
    {
        if (!MumbleEchoCanceller.Available)
        {
            check("echo: its native library loads here", false, MumbleEchoCanceller.WhyNot?.Message ?? "");
            return;
        }

        // Bob on speakers, holding his key but saying nothing: his microphone hears them, 60 ms late and at half. Ann talks
        // at 440 Hz, so anything at 440 that comes back to her is the echo of her own voice.
        bob.Mic.Hears = (bob.Speakers, 60, 0.5);
        bob.Mic.Signal = Signals.Silence;
        ann.Mic.Signal = Signals.Tone(440, 0.3);

        var lastHeard = "";
        async Task<double> EchoBackAsync()
        {
            var mark = ann.Speakers.Played;
            ann.Service.StartTalking(ann.Session, MumbleTalk.Shout);
            bob.Service.StartTalking(bob.Session, MumbleTalk.Shout);
            await Task.Delay(4000);
            ann.Service.StopTalking(ann.Session);
            bob.Service.StopTalking(bob.Session);
            await Task.Delay(400);
            var back = ann.Speakers.PlayedSince(mark);
            lastHeard = Describe(back);
            // The last second and a half of talking, once the canceller has learned the room.
            var end = Math.Max(0, back.Length - Rate * 4 / 10);
            return Sound.Amplitude(back[Math.Max(0, end - Rate * 3 / 2)..end], 440, Rate);
        }

        var plain = await EchoBackAsync();
        var plainHeard = lastHeard;
        bob.Service.EchoCancel = true;
        await Task.Delay(500);
        var cancelled = await EchoBackAsync();
        var removed = 20 * Math.Log10((plain + 1) / (cancelled + 1));
        check("echo: without cancelling, the talker hears their own voice come back", plain > 300, $"{plain:F0} at 440 Hz; {plainHeard}");
        check("echo: with it, at least 15 dB less of it comes back", removed > 15, $"{removed:F1} dB less ({plain:F0} -> {cancelled:F0}); {lastHeard}");

        // His own voice, with nothing playing to echo: still goes through.
        bob.Mic.Signal = Signals.Bursts(700, 0.2, 300, 200);
        var heard = await TalkAsync(bob, ann, 2000);
        check("echo: with it on, a voice with no echo over it goes through", Sound.AudibleMs(heard, Rate) > 700
              && Math.Abs(Sound.LoudestHz(Sound.Heard(heard), Rate) - 700) <= 5, Describe(heard));
        bob.Service.EchoCancel = false;
        bob.Mic.Hears = null;
        bob.Mic.Signal = Signals.Silence;
    }

    private static async Task NoiseAsync(Pc ann, Pc bob, Checker check)
    {
        // The automatic level off: it lowers a steady sound between words of its own accord, which is not what is measured.
        ann.Service.AutoLevel = false;
        ann.Mic.Signal = Signals.Hiss(0.05);
        var plain = Sound.Db(Steady(await TalkAsync(ann, bob, 1500)));

        ann.Service.NoiseReduce = true;
        var reduced = Sound.Db(await TalkAsync(ann, bob, 1500));
        ann.Service.NoiseReduce = false;
        ann.Service.AutoLevel = true;
        ann.Mic.Signal = Signals.Tone(440, 0.3);
        check("noise: hiss alone comes through as it is without noise reduction", plain > -45, $"{plain:F1} dB");
        check("noise: and at least 8 dB quieter with it", plain - reduced > 8, $"{plain:F1} dB -> {reduced:F1} dB");
    }
}
