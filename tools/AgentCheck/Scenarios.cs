using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using EveConsole.Agent;
using EveConsole.Localization;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// The run, in parts: the agent set up on its settings screen, the panel spoken to, every tool
/// called (Scenarios.Tools.cs), every way a model fails (Scenarios.Faults.cs), the two-model
/// arrangement and a history summarised (Scenarios.Roles.cs), and what it all cost on the usage
/// screen, with the tabs the agent opened (Scenarios.Usage.cs).
/// </summary>
sealed partial class Scenarios(FakeWorld world, FakeWeb web, FakeLlm llm)
{
    private static AgentPanelViewModel Panel => Ui.Vm.AgentVm;
    private static AgentService Agent => Panel.Service;

    // The three models the settings screen sets up, by the ids it gave them.
    private string _claudeId = "", _openAiId = "", _localId = "";

    private const string ClaudeLabel = "Check Large", OpenAiLabel = "Check OpenAI", LocalLabel = "Check Local";

    public async Task RunAsync()
    {
        var parts = new (string Name, Func<Task> Run)[]
        {
            ("settings",  SettingsAsync),
            ("panel",     PanelAsync),
            ("tools",     ToolsAsync),
            ("faults",    FaultsAsync),
            ("failover",  FailoverAsync),
            ("roles",     RolesAsync),
            ("alarms",    AlarmTurnsAsync),
            ("history",   HistoryAsync),
            ("tabs",      AgentTabsAsync),
            ("usage",     UsageAsync),
            ("withdrawn", WithdrawnToolsAsync),
            ("helpers",   HelpersAsync),
        };
        foreach (var (name, run) in parts)
        {
            Check.Where = name;
            var clock = Stopwatch.StartNew();
            try { await run(); }
            catch (Exception ex) { Check.Fail($"threw: {ex}"); }
            var left = llm.Unused();
            Check.Equal(0, left, "scripted answers the app never asked for");
            await AppLog.ExpectNoneAsync(name);
            Console.WriteLine($"{name,-12} {clock.Elapsed.TotalSeconds,5:0.0} s, {Check.Count} check(s) so far");
        }
    }

    // ── Turns ────────────────────────────────────────────────────────────────

    /// <summary>Sends a message as the panel's Send does, and waits for the turn to end. The last
    /// message in the chat afterwards, if the turn added any.</summary>
    private static async Task<AgentMessage?> SendAsync(string text, double seconds = 60)
    {
        var before = Panel.Messages.Count;
        Panel.Input = text;
        if (!await Ui.Wait(Panel.SendAsync(), $"the turn for '{text}'", seconds)) return null;
        await Ui.Until(() => !Panel.IsBusy, 5);
        await Ui.Settle(30);
        return Panel.Messages.Count > before ? Panel.Messages[^1] : null;
    }

    private int _step;

    /// <summary>
    /// One turn in which the model calls <paramref name="tool"/> with <paramref name="input"/> and then
    /// answers: the tool's result as the model received it in the next request.
    /// </summary>
    /// <param name="allow">What the capsuleer clicks if the app asks them about it.</param>
    private async Task<string> ToolAsync(string tool, object input, bool counted = true, bool allow = true)
    {
        var id   = Claude.NextId();
        var json = input as string ?? JsonSerializer.Serialize(input);
        llm.Script(FakeLlm.AnthropicHost, Claude.Tool(id, tool, json), Claude.Text($"Done with {tool}."));
        var from  = llm.Count;
        _asked = "";
        using var done = new CancellationTokenSource();
        var answering = AnswerAsync(allow, done.Token);
        var reply = await SendAsync($"Step {++_step}.");
        await done.CancelAsync();
        await answering;
        var result = llm.Since(from).SelectMany(r => r.ToolResults).FirstOrDefault(t => t.Id == id);
        Check.That(result.Id is not null, $"{tool} {json}: its result never reached the model");
        Check.Equal($"Done with {tool}.", reply?.Content, $"{tool}: the reply after the tool");
        if (counted) Check.Has(reply?.ToolsUsed, $"\"{tool}\"", $"{tool}: the tools under the reply");
        // As the model reads it: the JSON escapes of an apostrophe and a dash undone, for the checks.
        var text = result.Text ?? "";
        // What may be other people's words comes between the marks, and what the app itself says does not.
        _marked = text.StartsWith(OthersText.Open + "\n", StringComparison.Ordinal) && text.EndsWith("\n" + OthersText.Close, StringComparison.Ordinal);
        if (_marked) text = text[(OthersText.Open.Length + 1)..^(OthersText.Close.Length + 1)];
        return text.Replace("\\u0027", "'").Replace("\\u2014", "—");
    }

    private bool   _marked;
    private string _asked = "";

    /// <summary>Answers the app's own question about what the agent wants, with the mouse as the capsuleer would, and keeps what it said.</summary>
    private async Task AnswerAsync(bool allow, CancellationToken done)
    {
        while (!done.IsCancellationRequested)
        {
            if (Ui.Windows.OfType<AgentConfirmWindow>().FirstOrDefault(w => w.IsVisible) is { } window)
            {
                await Ui.Settle(60);
                _asked = Ui.VisibleText(window);
                Check.Equal(AgentText.StatusWaitingForYou, Panel.StatusText, "the panel while the app waits for an answer");
                await Ui.Click(Ui.Named<Button>(window, allow ? "AllowButton" : "DenyButton"), "the answer to what the agent wants");
                await Ui.Until(() => !window.IsVisible, 5);
            }
            await Task.Delay(20, CancellationToken.None);
        }
    }

    /// <summary>The settings as they stand, changed by <paramref name="edit"/> and given to the agent.</summary>
    private static void Configure(Action<AgentSettings> edit)
    {
        var s = Agent.Settings.Clone();
        s.Models           = [.. s.Models.Select(m => m.Clone())];
        s.ConversationRole = s.ConversationRole.Clone();
        s.AnalystRole      = s.AnalystRole.Clone();
        edit(s);
        Agent.Configure(s);
    }

    // ── The settings screen ──────────────────────────────────────────────────

    private async Task SettingsAsync()
    {
        Ui.Vm.OpenSettingsTab?.Invoke(SettingsText.TabAiAgent);
        if (!await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(w => w.IsVisible), "Settings did not open at the AI agent", 20)) return;
        var window = Ui.Windows.OfType<SettingsWindow>().First();
        await Ui.Settle(300);
        if (window.DataContext is not SettingsViewModel { AgentVm: { } s })
        {
            Check.Fail("the Settings window has no agent settings behind it");
            return;
        }

        Check.That(!s.IsEnabled, "a first run has the agent switched on");
        Check.That(s.Models.Count >= 1, "a first run offers no model to fill in");

        // Keys first: the model lists are asked with them.
        s.ClaudeApiKey = FakeLlm.Key;
        s.OpenAiApiKey = FakeLlm.Key;

        // The first model: Claude.
        var claude = s.Models[0];
        claude.Provider = AgentProviderType.Claude;
        claude.Model    = FakeLlm.ClaudeLarge;
        claude.Name     = ClaudeLabel;
        s.SelectedModel = claude;
        await Ui.Expect(() => claude.ModelList.Listings.Any(m => m.Id == FakeLlm.ClaudeLarge),
                        "the Claude model list was not read from the service", 15);

        var (ok, message) = await Ui.Wait(s.TestModelAsync(claude), "testing the Claude model");
        Check.That(ok, $"the Claude model's test failed: {message}");
        Check.Has(message, "Hello from the check.", "the Claude model's test says what it answered");

        // A second: a server of the capsuleer's own.
        var count = s.Models.Count;
        s.AddModelCommand.Execute(null);
        Check.Equal(count + 1, s.Models.Count, "Add model added none");
        var local = s.Models[^1];
        Check.Equal(AgentProviderType.Local, local.Provider, "a new model's service");
        local.Endpoint = FakeLlm.OllamaEndpoint;
        local.Model    = FakeLlm.LocalModel;
        local.Name     = LocalLabel;
        (ok, message) = await Ui.Wait(s.TestModelAsync(local), "testing the local model");
        Check.That(ok, $"the local model's test failed: {message}");
        Check.Equal("Bearer ollama", llm.Requests.LastOrDefault(r => r.Host == FakeLlm.OllamaHost)?.Headers.GetValueOrDefault("Authorization"),
                    "a local model with no key sends the placeholder");

        // A server started with a key required (#275): the placeholder refused, its own key taken —
        // by the model list, the test and, for the rest of the run, every chat and /api/ps.
        llm.OllamaNeedsKey = true;
        (ok, _) = await Ui.Wait(s.TestModelAsync(local), "testing the local model without its key");
        Check.That(!ok, "a server that needs a key answered the placeholder");
        local.ApiKey = " " + FakeLlm.LocalKey + " ";
        await Ui.Expect(() => llm.OllamaListedWith == "Bearer " + FakeLlm.LocalKey,
                        "the local model list was not asked again with the server's key", 15);
        (ok, message) = await Ui.Wait(s.TestModelAsync(local), "testing the local model with its key");
        Check.That(ok, $"the local model's test with its key failed: {message}");
        Check.Equal(FakeLlm.LocalKey, local.ToProfile().ApiKey, "the local model's key, kept trimmed");

        // A third: OpenAI.
        s.AddModelCommand.Execute(null);
        var openAi = s.Models[^1];
        openAi.Provider = AgentProviderType.OpenAI;
        openAi.Model    = FakeLlm.OpenAiModel;
        openAi.Name     = OpenAiLabel;
        s.SelectedModel = openAi;
        await Ui.Expect(() => openAi.ModelList.Listings.Any(m => m.Id == FakeLlm.OpenAiModel),
                        "the OpenAI model list was not read from the service", 15);
        (ok, message) = await Ui.Wait(s.TestModelAsync(openAi), "testing the OpenAI model");
        Check.That(ok, $"the OpenAI model's test failed: {message}");

        // One that cannot be tested, and one the service refuses.
        s.AddModelCommand.Execute(null);
        var spare = s.Models[^1];
        spare.Endpoint = "";
        spare.Model = "";
        (ok, message) = await Ui.Wait(s.TestModelAsync(spare), "testing a model with no name");
        Check.That(!ok && message == SettingsText.AgentTestChooseModel, $"a model with no name tested as '{message}'");
        spare.Model = "missing:1b";
        spare.Endpoint = FakeLlm.OllamaEndpoint;
        spare.ApiKey   = FakeLlm.LocalKey;
        llm.Script(FakeLlm.OllamaHost, Ask.Test, OpenAi.Http(404, "model 'missing:1b' not found"));
        (ok, message) = await Ui.Wait(s.TestModelAsync(spare), "testing a model the server does not have");
        Check.That(!ok, "a model the server refused tested as working");
        Check.Has(message, "not found", "the test of a model the server does not have");
        s.SelectedModel = spare;
        s.RemoveModelCommand.Execute(null);
        Check.Equal(count + 2, s.Models.Count, "Remove model removed none");

        // The roles: Claude talks, OpenAI stands by, Claude also reads the data.
        s.SelectedConversationModel    = claude;
        s.SelectedConversationFallback = openAi;
        s.ConversationAnnounce         = true;
        s.SelectedAnalystModel         = s.AnalystChoices[0];   // "same as conversation"
        Check.That(!s.IsSplit, "one model doing everything reads as split");
        s.ModelSwitchGapMinutes   = 0;
        s.ModelPreferredUpMinutes = 0;
        s.HandOffWhen = "they ask about anything they own.";
        s.ResetHandOffWhenCommand.Execute(null);
        Check.Equal(AgentSettings.DefaultHandOffWhen, s.HandOffWhen, "Reset did not put the default hand-off words back");

        // The prompt cache kept an hour, the history kept and summarised past a threshold, and
        // the summaries written by the model that talks.
        s.ClaudeCacheTtlOption    = s.ClaudeCacheTtlOptions.First(o => o.Value == "1h");
        s.PersistHistory          = true;
        s.SummarizationThreshold  = 50_000;
        s.SelectedSummaryModel    = local;
        s.AnalystAnnounce         = false;

        // Who is talking to whom, and the switch.
        s.AgentName  = "Checkbot";
        s.UserName   = "Check Pilot";
        s.Verbosity  = s.VerbosityOptions.First(v => v.Value == VerbositySetting.Detailed);
        s.IsEnabled  = true;
        await Ui.Wait(s.FlushAsync(), "saving the agent settings");
        await Ui.Settle(200);

        var saved = Agent.Settings;
        Check.That(saved.Enabled, "the agent was not switched on");
        Check.Equal(3, saved.Models.Count, "models saved");
        Check.Equal(FakeLlm.Key, saved.ClaudeApiKey, "the Claude key saved");
        Check.Equal(claude.Id, saved.ConversationRole.ModelId, "the conversation model saved");
        Check.Equal(openAi.Id, saved.ConversationRole.FallbackId, "the conversation fallback saved");
        Check.Equal("Checkbot", saved.AgentName, "the agent's name saved");
        Check.Equal(VerbositySetting.Detailed, saved.Verbosity, "the verbosity saved");
        Check.Equal("1h", saved.ClaudeCacheTtl, "the prompt cache lifetime saved");
        Check.Equal(local.Id, saved.SummaryModelId, "the summary model saved");
        Check.Equal(50_000, saved.SummarizationThreshold, "the summary threshold saved");
        Check.That(saved.PersistHistory, "keeping the history was not saved");
        Check.That(!saved.AnalystRole.Announce, "the data model's announcements were not switched off");
        Check.That(saved.ConversationRole.Announce, "the conversation's announcements were not kept on");
        Check.That(!Agent.Roles.IsSplit, "the roles are split");
        Check.Equal(FakeLlm.ClaudeLarge, Agent.Roles.Conversation?.Model.ModelName, "the model answering the conversation");
        Check.That(Agent.Roles.Conversation?.CanAnswer == true, "the conversation cannot be answered");
        Check.That(File.ReadAllText(Path.Combine(EveConsole.Services.AppConfig.AppDataDir, "agent-settings.json")).Contains(FakeLlm.ClaudeLarge, StringComparison.Ordinal),
                   "the settings file does not have the model");
        Check.That(!string.IsNullOrEmpty(s.RoleSummary), "the roles have no summary line");
        _claudeId = claude.Id; _openAiId = openAi.Id; _localId = local.Id;

        // The tests were costed like any other call to a model.
        var tests = 0;
        await Ui.UntilAsync(async () =>
        {
            await using var db = await Ui.Db.CreateDbContextAsync();
            tests = await db.AgentInteractions.CountAsync(i => i.ConversationId == "settings-test");
            return tests >= 4;
        }, 10);
        Check.That(tests >= 4, $"the model tests were recorded {tests} time(s), expected 4");

        window.Close();
        await Ui.Expect(() => !Ui.Windows.OfType<SettingsWindow>().Any(), "Settings did not close");
    }

    // ── The panel ────────────────────────────────────────────────────────────

    private async Task PanelAsync()
    {
        Check.That(Panel.IsAgentEnabled, "the panel does not know the agent is on");
        if (!Panel.IsOpen) Panel.ToggleOpen();
        Check.That(Panel.IsPanelVisible, "the panel did not open");
        Check.Equal("Checkbot", Panel.AgentName, "the panel's agent name");
        Check.Has(Panel.AskWatermark, "Checkbot", "the input box's prompt");

        var view = await Ui.Until(() => Ui.Find<AgentPanel>(Ui.Main) is { IsEffectivelyVisible: true }, 10)
            ? Ui.Find<AgentPanel>(Ui.Main) : null;
        if (!Check.That(view is not null, "the agent panel is not drawn in the main window")) return;

        // Typed into the box and sent with Enter, as a person does.
        const string reply = "Good evening, Check Pilot. All is quiet in Sys-Alpha.";
        llm.Script(FakeLlm.AnthropicHost, Claude.Text(reply));
        var from = llm.Count;
        var box = Ui.Named<TextBox>(view!, "InputBox")!;
        if (!await Ui.Type(box, "Hello there, Checkbot.", pressEnter: true))
            _ = Panel.SendAsync();   // keystrokes not delivered on this platform: Send as the button does
        await Ui.Expect(() => !Panel.IsBusy && Panel.Messages.Count >= 2, "the first turn did not finish", 30);
        await Ui.Settle(200);

        var messages = Panel.Messages.ToList();
        Check.That(messages.Count >= 2 && messages[^2].Role == MessageRole.User && messages[^2].Content == "Hello there, Checkbot.",
                   "the capsuleer's message is not in the chat");
        var answer = messages.LastOrDefault();
        Check.Equal(reply, answer?.Content, "the reply in the chat");
        Check.Equal(ClaudeLabel, answer?.AnsweredBy, "who the reply is from");
        Check.Has(Ui.VisibleText(view!), $"{ClaudeLabel}  ·  ", "who answered, under the reply on screen");
        Check.Has(Ui.VisibleText(view!), "All is quiet in Sys-Alpha", "the reply on screen");
        Check.Equal("", Panel.ErrorText, "an error on a good turn");
        Check.Equal("", Panel.StreamingText, "streaming text left behind");

        // What went on the wire.
        var sent = llm.Since(from).Where(r => r.Kind == Ask.Turn).ToList();
        Check.Equal(1, sent.Count, "requests for one plain answer");
        if (sent.FirstOrDefault() is { } first)
        {
            Check.Equal(FakeLlm.Key, first.Headers.GetValueOrDefault("x-api-key"), "the key sent");
            Check.That(first.Headers.ContainsKey("anthropic-version"), "no API version sent");
            Check.Equal(FakeLlm.ClaudeLarge, first.Root.GetProperty("model").GetString(), "the model asked for");
            Check.Has(first.System, "You are Checkbot", "the system prompt names the agent");
            Check.Has(first.System, "The capsuleer you are talking to is Check Pilot", "the system prompt names the capsuleer");
            Check.Has(first.System, "Be thorough", "the system prompt carries the verbosity");
            Check.Has(first.AppState, "Current App State", "the live app state after the cached prefix");
            Check.Has(first.LastUserText, " EVE", "the message is stamped with when it was sent");
            Check.Has(first.LastUserText, "Hello there, Checkbot.", "the message sent");
            foreach (var tool in new[] { "query_database", "show_query", "describe_tables", "get_pilot_status", "esi_call",
                                         "set_destination", "manage_alarms", "open_window", "navigate_to_item",
                                         "navigate_to_entity", "open_map", "set_map_overlay", "show_table", "show_document",
                                         "update_guidance", "capture_tab" })
                Check.That(first.ToolNames.Contains(tool), $"the tool {tool} was not offered");
            Check.That(!first.ToolNames.Contains("hand_off_to_analyst"), "one model doing everything was offered the hand-off");
            Check.That(!first.ToolNames.Contains("get_assets"), "a withdrawn tool was offered");
        }

        // Recorded: one interaction, with the tokens the fake reported.
        await Ui.UntilAsync(async () =>
        {
            await using var db = await Ui.Db.CreateDbContextAsync();
            return await db.AgentInteractions.AnyAsync(i => i.Provider == ClaudeProviderName && i.ResponseChars == reply.Length);
        }, 10);
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var turn = await db.AgentInteractions.AsNoTracking().OrderByDescending(i => i.Id)
                .FirstOrDefaultAsync(i => i.Provider == ClaudeProviderName && i.ResponseChars == reply.Length);
            if (Check.That(turn is not null, "the turn was not recorded"))
            {
                Check.Equal(FakeLlm.ClaudeLarge, turn!.Model, "the recorded model");
                Check.Equal(1, turn.RoundTrips, "the recorded round trips");
                Check.Equal("end_turn", turn.StopReason, "the recorded stop reason");
                var usage = await db.ServiceUsage.AsNoTracking().Where(u => u.InteractionId == turn.Id).ToListAsync();
                Check.That(usage.Count == 1 && usage[0].InputUnits == 120 && usage[0].CacheReadUnits == 900
                           && usage[0].CacheWriteUnits == 40 && usage[0].OutputUnits == 30,
                           "the recorded tokens are not those the service reported");
            }
        }
    }

    private const string ClaudeProviderName = EveConsole.Agent.Providers.ClaudeProvider.ServiceName;
}
