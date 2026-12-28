using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using EveConsole.Agent;
using EveConsole.Agent.Providers;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;

// ─────────────────────────────────────────────────────────────────────────────
//  Scenarios: Settings → Speech Input, with speech written down by a server of our own: one made
//  here, that says what it was asked.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Scenarios
{
    // Guards speech input on a server of our own: with no address it says one is needed and asks
    // nothing; with one, the server's models are listed and one that writes speech down is picked,
    // though another stands first; what is said goes to that server, with the model and language set
    // and no key but one given; "auto" is not sent as a language; the server's own reason for
    // refusing reaches the capsuleer; and it is all there the next time Settings opens.
    private static async Task SettingsSpeechServer()
    {
        using var server = new SpeechServer();
        var speech = Ui.Vm.SpeechInputService;
        var said = new byte[16_000 * 2];

        var settings = await OpenSpeechTabAsync();
        if (settings is null) return;
        var agent = ((SettingsViewModel)settings.DataContext!).AgentVm;
        var before = agent.SpeechInputProvider;
        agent.SpeechInputProvider = agent.SpeechInputProviders.Single(p => p.Value == SpeechInputProvider.OwnServer);
        Check.That(agent.ShowSpeechServerSettings && !agent.ShowCloudWhisperSettings && !agent.ShowLocalWhisperSettings, "the server's fields are not the ones shown");
        await Ui.Expect(() => agent.SpeechServerList.Status.StartsWith(SettingsText.ModelNeedServerAddress, StringComparison.Ordinal),
                        "no address: the list did not say one is needed");

        // As people write it down: with the /v1 or without, and a slash at the end or none.
        agent.SpeechServerUrl = $" {server.Address}/ ";
        await Ui.Expect(() => agent.SpeechServerList.IsListed, "the server's models were not listed", 10);
        Check.Equal("fake/whisper-turbo", agent.SpeechServerModel, "the model picked unasked");
        Check.Equal(2, agent.SpeechServerList.Listings.Count, "models offered");
        await Ui.Settle(200);
        Ui.Shot(settings, "settings-speech-server");
        await CloseAsync(settings);

        Check.Equal("fly safe", await speech.TranscribeAsync(said), "what the server wrote down");
        var ask = server.Asked.LastOrDefault() ?? "";
        Check.That(ask.StartsWith("POST /v1/audio/transcriptions", StringComparison.Ordinal), $"asked: {ask[..Math.Min(80, ask.Length)]}");
        Check.That(ask.Contains("fake/whisper-turbo") && ask.Contains("name=language") && ask.Contains("RIFF"), "the model, the language or the recording was not sent");
        Check.That(!ask.Contains("Bearer"), "a key was sent with none set");

        settings = await OpenSpeechTabAsync();
        if (settings is null) return;
        agent = ((SettingsViewModel)settings.DataContext!).AgentVm;
        Check.That(agent.SpeechInputProvider.Value == SpeechInputProvider.OwnServer && agent.SpeechServerUrl == $"{server.Address}/" && agent.SpeechServerModel == "fake/whisper-turbo",
                   $"Settings opened with {agent.SpeechInputProvider.Value}, '{agent.SpeechServerUrl}', '{agent.SpeechServerModel}'");
        var language = agent.WhisperLanguage;
        agent.WhisperLanguage = "auto";
        agent.SpeechServerUrl = $"{server.Address}/v1";
        agent.SpeechServerApiKey = " made-up-key ";
        await CloseAsync(settings);
        await speech.TranscribeAsync(said);
        ask = server.Asked.LastOrDefault() ?? "";
        Check.That(ask.StartsWith("POST /v1/audio/transcriptions", StringComparison.Ordinal) && ask.Contains("Bearer made-up-key") && !ask.Contains("name=language"),
                   "the key was not sent, or auto was sent as a language");

        server.Refuses = true;
        var why = "";
        try { await speech.TranscribeAsync(said); }
        catch (HttpRequestException ex) { why = ex.Message; }
        Check.That(why.Contains("too much local chat"), $"the server's reason did not come through: '{why}'");

        settings = await OpenSpeechTabAsync();
        if (settings is null) return;
        agent = ((SettingsViewModel)settings.DataContext!).AgentVm;
        agent.SpeechServerUrl = agent.SpeechServerApiKey = agent.SpeechServerModel = "";
        agent.WhisperLanguage = language;
        agent.SpeechInputProvider = before;
        await CloseAsync(settings);
    }

    /// <summary>Settings at the AI agent's Speech Input sub-tab, drawn.</summary>
    private static async Task<EveConsole.Views.SettingsWindow?> OpenSpeechTabAsync()
    {
        var settings = await OpenSettingsAsync(SettingsText.TabAiAgent);
        if (settings is null) return null;
        var tab = Ui.Find<Avalonia.Controls.TabItem>(settings, t => t.Header as string == SettingsText.TabSpeechInput);
        if (Check.That(tab is not null, "the agent's settings have no Speech Input tab")) tab!.IsSelected = true;
        await Ui.Settle(200);
        return settings;
    }

    /// <summary>A server that has a voice and a writer-down, and keeps what it was asked: put in
    /// place of the web for the two that ask it.</summary>
    private sealed class SpeechServer : HttpMessageHandler
    {
        public string Address { get; } = "http://speech.example:8000";
        public ConcurrentQueue<string> Asked { get; } = new();
        public volatile bool Refuses;

        private readonly List<(FieldInfo Field, object? Was)> _web = [.. new[] { typeof(OpenAiWhisperService), typeof(OpenAiCompatibleProvider) }
            .Select(t => t.GetField("_http", BindingFlags.NonPublic | BindingFlags.Static)!).Select(f => (f, f.GetValue(null)))];

        public SpeechServer() { foreach (var (field, _) in _web) field.SetValue(null, new HttpClient(this, disposeHandler: false)); }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : Encoding.Latin1.GetString(await request.Content.ReadAsByteArrayAsync(ct));
            Asked.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath} {request.Headers.Authorization}\n{body.Replace("\"", "")}");
            var listing = request.Method == HttpMethod.Get;
            return new HttpResponseMessage(Refuses && !listing ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            {
                Content = new StringContent(
                    listing ? """{"object":"list","data":[{"id":"fake-voice"},{"id":"fake/whisper-turbo"}]}"""
                    : Refuses ? """{"error":{"message":"too much local chat"}}""" : """{"text":" fly safe\n"}""", Encoding.UTF8, "application/json"),
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (var (field, was) in _web) field.SetValue(null, was);
            base.Dispose(disposing);
        }
    }
}
