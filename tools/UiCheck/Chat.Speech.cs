using EveConsole.Agent;
using EveConsole.Tools.FakeVoice;

// ─────────────────────────────────────────────────────────────────────────────
//  The chat pass: speech input (push to talk to the assistant) on the made-up microphones. What
//  is heard is checked; nothing is sent to be transcribed.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Chat
{
    // Guards the microphone speech input records from: the list offers each microphone once and
    // only those that record at 16 kHz; the one picked opens when speech input is switched on; a
    // hold records what was said, with a little from before the press, at its pitch; a tap is
    // not taken for speech; switching it off closes the microphone.
    private static async Task SpeechAsync()
    {
        var speech = Ui.Vm.SpeechInputService;
        var names = speech.GetInputDeviceNames();
        Check.That(names.Contains(_mic.Name) && names.Contains(DeskMic), $"microphones offered: {string.Join(", ", names)}");
        Check.That(!names.Contains(_mic.Name[..31]), "the headset's name cut short by MME is offered as another microphone");
        Check.That(!names.Contains("Studio Microphone (Made-up Shared Mode)"), "a microphone that cannot record at 16 kHz is offered");

        _deskMic.Signal = Signals.Tone(440);
        try
        {
            speech.Configure(SpeechInputProvider.OpenAiWhisper, "", "", DeskMic);
            if (!await Ui.Expect(() => _card.OpenOn(_deskMic) == 1, "switching speech input on did not open the microphone picked", 10)) return;

            // Held for about a second: thirty of the microphone's 32 ms buffers.
            Check.That(speech.BeginCapture(), "the press did not start recording");
            var held = System.Diagnostics.Stopwatch.StartNew();
            var from = _deskMic.Callbacks;
            await Ui.Until(() => _deskMic.Callbacks - from >= 30, 10);
            Check.That(speech.EndCapture(), "the release did not end recording");
            var heldMs = held.ElapsedMilliseconds;
            var pcm = await speech.CollectAsync();
            if (Check.That(pcm is not null, "a hold of a second recorded nothing"))
            {
                var samples = new short[pcm!.Length / 2];
                Buffer.BlockCopy(pcm, 0, samples, 0, samples.Length * 2);
                var ms = samples.Length * 1000 / 16_000;
                // The hold, a moment after it, and as much from before the press as the microphone had heard: 400 ms at most.
                Check.That(ms >= heldMs - 100 && ms <= heldMs + 400 + 150 + 200, $"a hold of {heldMs} ms recorded {ms} ms");
                var hz = Sound.LoudestHz(samples, 16_000, 300, 600);
                Check.That(Math.Abs(hz - 440) < 10, $"the recording is at {hz:0} Hz, not the 440 Hz said");
            }

            Check.That(speech.BeginCapture() && speech.EndCapture(), "a tap was not taken at all");
            Check.That(await speech.CollectAsync() is null, "a tap was taken for speech");
        }
        finally
        {
            speech.Configure(SpeechInputProvider.None, "", "", "");
            _deskMic.Signal = Signals.Silence;
        }
        await Ui.Expect(() => _card.OpenOn(_deskMic) == 0, "switching speech input off left the microphone open", 10);
    }
}
