using EveConsole.Agent;
using EveConsole.Localization;
using EveConsole.ViewModels;
using EveConsole.Views;

// ─────────────────────────────────────────────────────────────────────────────
//  Scenarios: Settings → Voice. Voices added, set on each engine, ordered and removed, and kept
//  once Settings closes. Nothing is spoken and nothing is asked of a service: no key is set, so
//  the lists that need one say so.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Scenarios
{
    // Guards the voice list: a new voice is Kokoro at the end and goes by the agent's name until
    // it has its own; each engine keeps what was set on it; the services' lists say a key is
    // needed rather than asking without one; OpenAI's voices follow the model; moving and
    // removing keep the numbering; and the list is what Settings opens with next time.
    private static async Task SettingsVoices()
    {
        var settings = await OpenVoiceTabAsync();
        if (settings is null) return;
        var agent = ((SettingsViewModel)settings.DataContext!).AgentVm;
        if (!Check.That(agent.OpenAiApiKey.Length == 0 && agent.ElevenLabsApiKey.Length == 0, "a service key is set: the lists would ask the service"))
        {
            await CloseAsync(settings);
            return;
        }
        var before = agent.Voices.Select(v => v.ToProfile().Describe()).ToList();

        agent.AddVoiceCommand.Execute(null);
        agent.AddVoiceCommand.Execute(null);
        var first = agent.Voices[^2];
        var second = agent.Voices[^1];
        Check.That(agent.SelectedVoice == second && agent.HasSelectedVoice, "the voice added is not the one selected");
        Check.That(first.Provider == TtsProvider.Kokoro && first.ShowKokoro && !first.ShowPiper && first.ToProfile().KokoroVoice == "af_heart",
                   $"a new voice is {first.Provider} {first.ToProfile().KokoroVoice}");
        Check.Equal(before.Count + 2, second.Position, "the new voice's place in the list");
        Check.Equal(agent.DefaultName, first.SpokenName, "a voice with no name of its own goes by");
        Check.Equal(string.Format(SettingsText.VoiceNameHint, agent.DefaultName), first.NameWatermark, "the name box's hint");
        first.Name = "  Harness Voice ";
        Check.Equal($"{first.Position}. Harness Voice — Kokoro — af_heart", first.Label, "a named voice in the list");

        // Kokoro: another voice; a box letting go sets nothing.
        var other = first.KokoroVoiceLabels.First(v => v.Value != "af_heart");
        first.SelectedKokoroVoiceLabel = other;
        first.SelectedKokoroVoiceLabel = null;
        Check.Equal(other.Value, first.ToProfile().KokoroVoice, "the Kokoro voice chosen");

        // Piper: shown, a voice chosen, not downloaded here.
        first.SelectedEngine = VoiceProfileVm.Engines.Single(e => e.Provider == TtsProvider.Piper);
        Check.That(first.ShowPiper && !first.ShowKokoro && first.SelectedEngine?.Provider == TtsProvider.Piper, "the engine chosen is not Piper");
        var piper = first.PiperVoiceLabels.Last();
        first.SelectedPiperVoiceLabel = piper;
        first.SelectedPiperVoiceLabel = null;
        Check.Equal(piper.Value, first.ToProfile().PiperVoice, "the Piper voice chosen");
        Check.That(first.ShowPiperNotFound == (!first.IsPiperBinaryAvailable && !first.IsPiperUnsupportedHere), "Piper's not-found note disagrees with what was found");
        Check.That(!first.IsDownloadingPiper && first.PiperDownloadStatus == "", "a Piper download started on its own");

        // OpenAI with no key: the models say a key is needed; the voices are the model's own.
        first.Provider = TtsProvider.OpenAi;
        await Ui.Expect(() => first.OpenAiModelList.Status == SettingsText.VoiceNeedOpenAiKey, "OpenAI's models did not say a key is needed");
        Check.That(!first.OpenAiModelList.IsListed && first.OpenAiModelList.HasStatus, "OpenAI's models listed without a key");
        first.OpenAiModel = "tts-1";
        await Ui.Expect(() => first.OpenAiVoiceList.Listings.Count == 9, "the older speech model's nine voices were not listed");
        first.OpenAiModel = "gpt-4o-mini-tts";
        await Ui.Expect(() => first.OpenAiVoiceList.Listings.Count == 13, "the newer speech model's voices were not listed");
        first.OpenAiVoiceList.Selected = first.OpenAiVoiceList.Listings.First(l => l.Id == "cedar");
        Check.That(first.OpenAiVoice == "cedar" && first.OpenAiVoiceList.Selected?.Id == "cedar", $"the OpenAI voice picked is '{first.OpenAiVoice}'");
        first.OpenAiSpeed = 1.25;
        Check.Equal("OpenAI — cedar", first.ToProfile().Describe(), "an OpenAI voice described");

        // ElevenLabs with no key: both lists say so; a voice typed by its ID has no name.
        first.Provider = TtsProvider.ElevenLabs;
        await Ui.Expect(() => first.ElevenLabsVoiceList.Status == SettingsText.VoiceNeedElevenLabsKeyVoices
                              && first.ElevenLabsModelList.Status == SettingsText.VoiceNeedElevenLabsKeyModels,
                        "ElevenLabs' lists did not say a key is needed");
        Check.Equal($"ElevenLabs — {SettingsText.VoiceNoneChosen}", first.ToProfile().Describe(), "an ElevenLabs voice with none chosen");
        first.ElevenLabsVoiceId = " harness-voice-id ";
        first.ElevenLabsModel = "harness-model";
        Check.That(first.ToProfile() is { ElevenLabsVoiceId: "harness-voice-id", ElevenLabsVoiceName: "", ElevenLabsModel: "harness-model" },
                   "the ElevenLabs voice typed was not kept as typed");

        // A server of our own: what is typed, trimmed.
        second.SelectedEngine = VoiceProfileVm.Engines.Single(e => e.Provider == TtsProvider.LocalServer);
        Check.That(second.ShowLocalServer, "the server's fields are not shown");
        second.ServerUrl = " http://127.0.0.1:9/ ";
        Check.Equal(string.Format(SettingsText.VoiceDescribeLocalServer, "http://127.0.0.1:9/"), second.ToProfile().Describe(), "a server with no voice described");
        second.ServerModel = " harness-tts ";
        second.ServerVoice = " harness ";
        second.ServerSpeed = 0.9;
        second.ServerApiKey = " none ";
        Check.That(second.ToProfile() is { ServerModel: "harness-tts", ServerVoice: "harness", ServerApiKey: "none", ServerSpeed: 0.9 },
                   "the server's fields were not kept trimmed");
        Check.Equal(string.Format(SettingsText.VoiceDescribeLocalServerVoice, "harness-tts", "harness"), second.ToProfile().Describe(), "a server voice described");

        // Ordered: up is up, the ends stay put; removed, the next one is selected.
        agent.SelectedVoice = second;
        agent.MoveVoiceDownCommand.Execute(null);
        Check.Equal(before.Count + 2, second.Position, "the last voice moved down");
        agent.MoveVoiceUpCommand.Execute(null);
        Check.That(second.Position == before.Count + 1 && first.Position == before.Count + 2 && agent.SelectedVoice == second, "the voice moved up");
        Check.That(first.Label.StartsWith($"{before.Count + 2}. ", StringComparison.Ordinal), $"the label kept the old place: {first.Label}");

        await CloseAsync(settings);

        // Kept: Settings opens with them.
        settings = await OpenVoiceTabAsync();
        if (settings is null) return;
        agent = ((SettingsViewModel)settings.DataContext!).AgentVm;
        var kept = agent.Voices.Skip(before.Count).Select(v => v.ToProfile()).ToList();
        Check.That(kept.Count == 2 && kept[0].Provider == TtsProvider.LocalServer && kept[1] is { Provider: TtsProvider.ElevenLabs, Name: "Harness Voice", ElevenLabsVoiceId: "harness-voice-id" },
                   $"Settings opened with {string.Join(", ", kept.Select(k => k.Describe()))}");
        Check.That(kept.Count == 2 && kept[1] is { OpenAiVoice: "cedar", OpenAiSpeed: 1.25, KokoroVoice: var k } && k == other.Value,
                   "the fields of engines not in use were not kept");

        foreach (var v in agent.Voices.Skip(before.Count).ToList())
        {
            agent.SelectedVoice = v;
            agent.RemoveVoiceCommand.Execute(null);
        }
        Check.That(agent.Voices.Select(v => v.ToProfile().Describe()).SequenceEqual(before), "the voices were not put back as they were");
        Check.That(agent.SelectedVoice == agent.Voices.LastOrDefault(), "after the last was removed, the one before it is not selected");
        await CloseAsync(settings);
    }

    /// <summary>Settings at the AI agent's Voice sub-tab, drawn.</summary>
    private static async Task<SettingsWindow?> OpenVoiceTabAsync()
    {
        var settings = await OpenSettingsAsync(SettingsText.TabAiAgent);
        if (settings is null) return null;
        var voice = Ui.Find<Avalonia.Controls.TabItem>(settings, t => t.Header as string == SettingsText.TabVoice);
        if (Check.That(voice is not null, "the agent's settings have no Voice tab")) voice!.IsSelected = true;
        await Ui.Settle(200);
        return settings;
    }
}
