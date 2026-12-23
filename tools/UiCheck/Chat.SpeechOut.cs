using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using EveConsole.Agent;
using EveConsole.Services;
using EveConsole.Tools.FakeVoice;
using LibVLCSharp.Shared;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  The chat pass: what the app says out loud. Every player the app makes is given to the check
//  (VlcRuntime.PlayerForChecks) and plays into a recording here instead of the speakers; the
//  voice services ask a made-up web service that answers with a tone, so what was heard can be
//  checked for it. The keys are made up and go nowhere but that fake.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Chat
{
    private const int TapRate = 48_000;
    private static readonly object _tapGate = new();
    private static readonly List<short> _tapped = [];

    // ⚠️ Kept in fields: VLC calls these from its own threads for as long as a player lives.
    private static readonly MediaPlayer.LibVLCAudioPlayCb TapPlay = (_, samples, count, _) =>
    {
        var got = new short[(int)count];
        Marshal.Copy(samples, got, 0, got.Length);
        lock (_tapGate) _tapped.AddRange(got);
    };
    private static readonly MediaPlayer.LibVLCAudioPauseCb TapPause = (_, _) => { };
    private static readonly MediaPlayer.LibVLCAudioResumeCb TapResume = (_, _) => { };
    private static readonly MediaPlayer.LibVLCAudioFlushCb TapFlush = (_, _) => { };
    private static readonly MediaPlayer.LibVLCAudioDrainCb TapDrain = _ => { };

    /// <summary>Every player's sound into the recording, never the machine's speakers.</summary>
    private static void TapPlayer(MediaPlayer player)
    {
        player.SetAudioFormat("S16N", TapRate, 1);
        player.SetAudioCallbacks(TapPlay, TapPause, TapResume, TapFlush, TapDrain);
    }

    private static int TapMark { get { lock (_tapGate) return _tapped.Count; } }
    private static short[] TappedSince(int mark) { lock (_tapGate) return [.. _tapped.Skip(mark)]; }

    // Guards the voices: a line tried from Settings goes to the service with its words, voice and
    // model, and is heard; the made-up service's 440 Hz comes out at 440 Hz once levelled. And an
    // alarm sound added from a file plays at its own pitch.
    private static async Task SpeechOutAsync()
    {
        if (VlcRuntime.Shared is null) { Check.Note($"no VLC here ({VlcRuntime.SharedError}): voices not checked"); return; }

        var web = new FakeSpeechWeb();
        var fields = new[] { typeof(ElevenLabsTtsService), typeof(OpenAiTtsService) }
            .Select(t => t.GetField("_http", BindingFlags.NonPublic | BindingFlags.Static)!).ToList();
        var kept = fields.Select(f => f.GetValue(null)).ToList();
        foreach (var f in fields) f.SetValue(null, new HttpClient(web));
        try
        {
            var tts = Ui.Vm.TtsService;
            var keys = new AgentSettings { ElevenLabsApiKey = "made-up-key", OpenAiApiKey = "made-up-key" };

            await SaysAsync(tts, keys, new VoiceProfile { Name = "Made-up Eleven", Provider = TtsProvider.ElevenLabs, ElevenLabsVoiceId = "madeupvoice", ElevenLabsModel = "made_up_model" },
                web, "elevenlabs", ask => ask.Url.Contains("/text-to-speech/madeupvoice", StringComparison.Ordinal) && ask.Body.Contains("made_up_model", StringComparison.Ordinal));
            await SaysAsync(tts, keys, new VoiceProfile { Name = "Made-up OpenAI", Provider = TtsProvider.OpenAi, OpenAiVoice = "nova", OpenAiModel = "made-up-tts" },
                web, "openai", ask => ask.Url.EndsWith("/audio/speech", StringComparison.Ordinal) && ask.Body.Contains("made-up-tts", StringComparison.Ordinal));
            await SaysAsync(tts, keys, new VoiceProfile { Name = "Made-up Server", Provider = TtsProvider.LocalServer, ServerUrl = "http://voice.made-up.test/v1" },
                web, "a voice server", ask => ask.Url.StartsWith("http://voice.made-up.test/v1/audio/speech", StringComparison.Ordinal));
        }
        finally
        {
            for (var i = 0; i < fields.Count; i++) fields[i].SetValue(null, kept[i]);
        }

        // An alarm sound of the person's own, added from a file.
        var sounds = Ui.Services.GetRequiredService<AlarmSoundService>();
        var file = Path.Combine(Ui.OutDir, "made-up-chime.wav");
        await File.WriteAllBytesAsync(file, Wav(523, 24_000, 0.8));
        var added = sounds.AddCustomSound(file);
        if (!Check.That(added is not null && sounds.List().Any(s => s.Key == added.Key), "the sound added is not listed")) return;
        var mark = TapMark;
        await Ui.Wait(sounds.PlayAsync(added!.Key), "playing the sound added", 15);
        var heard = Sound.Heard(TappedSince(mark));
        var hz = heard.Length > 4800 ? Sound.LoudestHz(heard, TapRate, 300, 800) : 0;
        Check.That(Math.Abs(hz - 523) < 10, $"the sound added played at {hz:0} Hz, not its 523 Hz ({heard.Length} samples heard)");
        try { File.Delete(added.Key); } catch (IOException) { /* the run's own folder */ }
    }

    private static async Task SaysAsync(TtsService tts, AgentSettings keys, VoiceProfile profile, FakeSpeechWeb web, string what, Func<FakeSpeechWeb.Ask, bool> asked)
    {
        var mark = TapMark;
        var before = web.Asked.Count;
        var result = await tts.TestVoiceAsync(profile, keys, $"Made-up words for {what}");
        Check.That(result.Spoke, $"{what}: the test said '{result.Message}'");
        var asks = web.Asked.Skip(before).ToList();
        Check.That(asks.Any(a => asked(a) && a.Body.Contains($"Made-up words for {what}", StringComparison.Ordinal)), $"{what}: not asked as expected: {string.Join(" | ", asks.Select(a => a.Url))}");
        var heard = Sound.Heard(TappedSince(mark));
        var hz = heard.Length > 4800 ? Sound.LoudestHz(heard, TapRate, 300, 800) : 0;
        Check.That(Math.Abs(hz - 440) < 10, $"{what}: heard {hz:0} Hz for the service's 440 Hz ({heard.Length} samples heard)");
    }

    /// <summary>A tone as a 16-bit mono WAV.</summary>
    private static byte[] Wav(double hz, int rate, double seconds)
    {
        var n = (int)(rate * seconds);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(n * 2);
        for (var i = 0; i < n; i++) w.Write((short)(0.3 * short.MaxValue * Math.Sin(2 * Math.PI * hz * i / rate)));
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>The voice services, made up: anything asked to speak answers with a second of 440 Hz.</summary>
    private sealed class FakeSpeechWeb : HttpMessageHandler
    {
        public sealed record Ask(string Url, string Body);
        public ConcurrentQueue<Ask> Asked { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri?.ToString() ?? "";
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Asked.Enqueue(new Ask(url, body));
            if (request.Method == HttpMethod.Post && (url.Contains("/text-to-speech/", StringComparison.Ordinal) || url.Contains("/audio/speech", StringComparison.Ordinal)))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Wav(440, 24_000, 1.0)) { Headers = { ContentType = new("audio/wav") } },
                };
            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        }
    }
}
