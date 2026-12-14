using System.Reflection;
using EveConsole.Agent;
using EveConsole.Localization;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Every way a model lets the app down, and what the panel shows for each; then a model that stops
/// answering altogether, its fallback taking over, and its return.
/// </summary>
sealed partial class Scenarios
{
    /// <summary>
    /// A turn that ends in the service's error: the error line under the input, and a note in the
    /// chat that the turn did not complete — never a panel left as it was.
    /// </summary>
    private async Task FailedTurnAsync(string what, Func<LlmRequest, FakeResponse> answer, string expected)
    {
        llm.Script(FakeLlm.AnthropicHost, answer);
        var reply = await SendAsync($"Fault {what}.");
        Check.Has(Panel.ErrorText, expected, $"{what}: the error shown");
        Check.Has(reply?.Content, "That did not complete:", $"{what}: the note in the chat");
        Check.Has(reply?.Content, expected, $"{what}: the note says why");
        Check.That(!Panel.IsBusy, $"{what}: the panel was left busy");
        Check.Equal("", Panel.StreamingText, $"{what}: half an answer left on screen");
    }

    private async Task FaultsAsync()
    {
        // Without a fallback, so the faults stand rather than being handed on.
        var fallback = Agent.Settings.ConversationRole.FallbackId;
        Configure(s => s.ConversationRole.FallbackId = "");

        await FailedTurnAsync("500", Claude.Http(500, "api_error", "Internal server error"), "Claude returned 500");
        await FailedTurnAsync("401", Claude.Http(401, "authentication_error", "invalid x-api-key"), "invalid x-api-key");
        await FailedTurnAsync("429", Claude.Http(429, "rate_limit_error", "Number of request tokens has exceeded your per-minute rate limit", ("Retry-After", "30")), "Claude returned 429");
        await FailedTurnAsync("overloaded mid-stream", Claude.StreamError("Let me lo", "overloaded_error", "Overloaded"), "Overloaded");
        Check.Lacks(Panel.Messages[^1].Content, "Let me lo", "overloaded mid-stream: the half answer kept as a reply");

        // The error line goes with the next good turn.
        llm.Script(FakeLlm.AnthropicHost, Claude.Text("Back again."));
        var reply = await SendAsync("Are you back?");
        Check.Equal("Back again.", reply?.Content, "a good turn after the faults");
        Check.Equal("", Panel.ErrorText, "the error line after a good turn");

        // A stream cut off part-way: what arrived is the answer.
        llm.Script(FakeLlm.AnthropicHost, Claude.Truncated("The answer was cut short here"));
        reply = await SendAsync("Tell me something.");
        Check.Equal("The answer was cut short here", reply?.Content, "a stream cut off part-way");

        // Noise on the stream: comments, pings, thinking, a line that is not JSON.
        llm.Script(FakeLlm.AnthropicHost, Claude.Noisy("Through the noise."));
        reply = await SendAsync("Anything?");
        Check.Equal("Through the noise.", reply?.Content, "an answer among noise on the stream");

        // Nothing at all: no text, no tool.
        llm.Script(FakeLlm.AnthropicHost, Claude.Empty());
        reply = await SendAsync("Say nothing.");
        Check.Has(reply?.Content, "That finished without producing an answer", "an empty answer");

        // Out of room: in text, and in the middle of a tool call.
        llm.Script(FakeLlm.AnthropicHost, Claude.MaxTokens("Here is the start of a very long list", inTool: false));
        reply = await SendAsync("List everything.");
        Check.Has(reply?.Content, "Here is the start of a very long list", "out of room: what was written");
        Check.Has(reply?.Content, "I ran out of room before I could finish", "out of room: said so");
        llm.Script(FakeLlm.AnthropicHost, Claude.MaxTokens("I will put it in a table.", inTool: true));
        reply = await SendAsync("Tabulate everything.");
        Check.Has(reply?.Content, "too long to finish in one go", "out of room inside a tool call: said so");

        // A tool round that never ends: twenty rounds run, the twenty-first answered "not run", and
        // a model that asks for a tool even then is stopped with a word to the capsuleer.
        var rounds = Enumerable.Range(0, 22)
            .Select(_ => Claude.Tool(Claude.NextId(), "get_pilot_status", """{"character_name":"alpha"}""")).ToArray();
        llm.Script(FakeLlm.AnthropicHost, rounds);
        var from = llm.Count;
        reply = await SendAsync("Keep checking until you are sure.", 120);
        var looped = llm.Since(from).Where(r => r.Kind == Ask.Turn).ToList();
        Check.Equal(22, looped.Count, "requests before a looping turn is stopped");
        Check.Has(looped.LastOrDefault()?.ToolResults.LastOrDefault().Text, "NOT RUN: the tool budget for this turn is used up", "the call past the budget");
        Check.Has(reply?.Content, "I ran out of steps", "a looping turn's last word");

        // Two tools in one round: both run, both results go back together.
        var a = Claude.NextId(); var b = Claude.NextId();
        llm.Script(FakeLlm.AnthropicHost,
            Claude.Tools("Checking two things.", (a, "get_pilot_status", "{}"), (b, "describe_tables", """{"tables":["Alarms"]}""")),
            Claude.Text("Both checked."));
        from = llm.Count;
        reply = await SendAsync("Check both.");
        var results = llm.Since(from).SelectMany(r => r.ToolResults).Select(t => t.Id).ToList();
        Check.That(results.Contains(a) && results.Contains(b), "two tools in one round: not both results went back");
        Check.Has(reply?.Content, "Both checked.", "two tools in one round: the reply");
        Check.Has(reply?.ToolsUsed, "describe_tables", "two tools in one round: both listed under the reply");

        // The settings screen does nothing; and none of it was logged as a crash.
        Configure(s => s.ConversationRole.FallbackId = fallback);

        // Telemetry: the failures recorded with their errors.
        await Ui.Settle(300);
        await using var db = await Ui.Db.CreateDbContextAsync();
        var failed = await db.AgentInteractions.AsNoTracking().Where(i => i.Error != "").Select(i => i.Error).ToListAsync();
        Check.That(failed.Any(e => e.Contains("500", StringComparison.Ordinal)), "the 500 was not recorded");
        Check.That(failed.Any(e => e.Contains("Overloaded", StringComparison.Ordinal)), "the stream error was not recorded");
    }

    // ── A model that stops answering ─────────────────────────────────────────

    private async Task FailoverAsync()
    {
        Configure(s =>
        {
            s.ConversationRole.Announce = true;
            s.ModelSwitchGapMinutes     = 0;
            s.ModelPreferredUpMinutes   = 0;
            s.ModelFailoverMessage      = "{primary} is away; {fallback} takes over for {purpose}.";
            s.ModelReturnMessage        = "{primary} is back.";
        });
        var seat = Agent.Roles.Conversation!;
        llm.ClaudeDown = true;   // until it is meant to come back, whenever the watch looks
        Check.That(seat.Fallback is not null, "the conversation has no fallback");

        // Claude is down: the fallback answers this very message, and says so first.
        llm.Script(FakeLlm.AnthropicHost, Claude.Http(529, "overloaded_error", "Overloaded"));
        llm.Script(FakeLlm.OpenAiHost, OpenAi.Text("The fallback here, answering."));
        var before = Panel.Messages.Count;
        var reply  = await SendAsync("Who is answering?");
        Check.Equal("The fallback here, answering.", reply?.Content, "the fallback's answer");
        Check.Equal(OpenAiLabel, reply?.AnsweredBy, "who answered after the failover");
        var change = Panel.Messages.Skip(before).FirstOrDefault(m => m.ToolsUsed == "model change");
        Check.Equal($"{ClaudeLabel} is away; {OpenAiLabel} takes over for {SettingsText.PurposeConversation}.", change?.Content,
                    "the failover announced");
        Check.Equal("", Panel.ErrorText, "an error shown for a turn the fallback answered");
        Check.That(Agent.Roles.Conversation!.IsOnFallback, "the seat is not on its fallback");

        // The next message goes to the fallback, with its own tools.
        var id = OpenAi.NextId();
        llm.Script(FakeLlm.OpenAiHost, OpenAi.Tool(id, "get_pilot_status", """{"character_name":"bravo"}""", "Looking."), OpenAi.Text("Pilot Bravo is offline."));
        var from = llm.Count;
        reply = await SendAsync("And Pilot Bravo?");
        var sent = llm.Since(from);
        Check.That(sent.All(r => r.Host == FakeLlm.OpenAiHost), "a turn after the failover went to Claude");
        Check.Has(sent.SelectMany(r => r.ToolResults).FirstOrDefault(t => t.Id == id).Text, "Pilot Bravo: OFFLINE", "the fallback's tool result");
        Check.Equal("Looking.Pilot Bravo is offline.", reply?.Content, "the fallback's answer after a tool");
        if (sent.FirstOrDefault() is { } first)
        {
            Check.Equal("Bearer " + FakeLlm.Key, first.Headers.GetValueOrDefault("Authorization"), "the OpenAI key sent");
            Check.That(first.Root.TryGetProperty("max_completion_tokens", out _), "OpenAI asked without max_completion_tokens");
            Check.That(first.ToolNames.Contains("query_database"), "the fallback was not offered the data tools");
        }

        // An OpenAI error while on the fallback: there is nothing further to fall to.
        llm.Script(FakeLlm.OpenAiHost, OpenAi.Http(503, "The server is overloaded"));
        reply = await SendAsync("Still there?");
        Check.Has(Panel.ErrorText, "returned 503", "the fallback's own failure shown");
        Check.Has(reply?.Content, "That did not complete:", "the fallback's own failure in the chat");

        // Claude answers its model list again: the watch notices, and the next turn goes back to it
        // after one real word.
        llm.ClaudeDown = false;
        var check = typeof(ModelRoles).GetMethod("CheckAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        if (!Check.That(check is not null, "ModelRoles.CheckAsync is gone: say here how to run one round of the watch")) return;
        await Ui.Wait((Task)check!.Invoke(Agent.Roles, [CancellationToken.None])!, "one round of the model watch");
        llm.Script(FakeLlm.AnthropicHost, Claude.Text("Claude again."));
        from   = llm.Count;
        before = Panel.Messages.Count;
        reply  = await SendAsync("Who now?");
        Check.That(llm.Since(from).Any(r => r.Kind == Ask.Check && r.Host == FakeLlm.AnthropicHost), "no word was asked of the returning model");
        Check.Equal("Claude again.", reply?.Content, "the answer after the return");
        Check.Equal(ClaudeLabel, reply?.AnsweredBy, "who answered after the return");
        Check.That(Panel.Messages.Skip(before).Any(m => m.ToolsUsed == "model change" && m.Content == $"{ClaudeLabel} is back."),
                   "the return was not announced");
        Check.That(!Agent.Roles.Conversation!.IsOnFallback, "the seat stayed on its fallback");

        // A failover the role keeps quiet about: no line in the chat, the tag under the reply says it.
        Configure(s => s.ConversationRole.Announce = false);
        llm.Script(FakeLlm.AnthropicHost, Claude.Http(503, "api_error", "Service unavailable"));
        llm.Script(FakeLlm.OpenAiHost, OpenAi.Text("Quietly the fallback."));
        before = Panel.Messages.Count;
        llm.ClaudeDown = true;
        reply  = await SendAsync("Anyone?");
        llm.ClaudeDown = false;
        Check.Equal(OpenAiLabel, reply?.AnsweredBy, "a quiet failover: who answered");
        Check.That(!Panel.Messages.Skip(before).Any(m => m.ToolsUsed == "model change"), "a quiet failover was announced");

        // Back for the parts that follow: the settings again, so the seat starts on Claude.
        Configure(s => { s.ConversationRole.Announce = true; s.ModelFailoverMessage = ""; s.ModelReturnMessage = ""; });
        Check.That(!Agent.Roles.Conversation!.IsOnFallback, "a new configuration kept the seat on its fallback");

        // The model-check word and the failover turns recorded.
        await Ui.Settle(300);
        await using var db = await Ui.Db.CreateDbContextAsync();
        Check.That(await db.AgentInteractions.AnyAsync(i => i.ConversationId == "model-check"), "the returning model's word was not recorded");
    }
}
