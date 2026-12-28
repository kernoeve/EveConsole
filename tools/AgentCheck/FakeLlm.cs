using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using EveConsole.Agent;
using EveConsole.Tools.FakeEsi;

// ─────────────────────────────────────────────────────────────────────────────
//  The made-up language models.
//
//  Three services on the fake web, each answering in its own wire format: Anthropic's Messages
//  stream (api.anthropic.com), OpenAI's Chat Completions stream (api.openai.com) and a local
//  Ollama server (fake-ollama:11434, the same protocol plus /api/ps). Each also lists its models,
//  as the settings screen and the usage screen ask; and the published price list the usage
//  screen reads is served from its own host.
//
//  What a chat request is answered with comes from a script, per service and per kind of request:
//  the turns a person starts, and the side requests the app makes on its own — the router asking
//  which model should answer, the summary of a long history, the one-word check before a model is
//  taken back, the settings screen's test. A side request with nothing scripted gets a sensible
//  default, so a scenario scripts only what it is about. Every request is kept, parsed, for the
//  scenarios to read: what the app sent, the tools it offered, and the tool results it returned.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Which kind of chat request a service was sent.</summary>
enum Ask { Turn, Router, Summary, Check, Test }

/// <summary>One chat request, as the fake received it.</summary>
sealed class LlmRequest
{
    public required string Host { get; init; }
    public required string Path { get; init; }
    public required Ask Kind { get; init; }
    public required string Body { get; init; }
    public required IReadOnlyDictionary<string, string> Headers { get; init; }
    public required JsonElement Root { get; init; }

    public bool IsAnthropic => Host == FakeLlm.AnthropicHost;

    /// <summary>Told not to think, in the field a chat template reads.</summary>
    public bool ThinkingOff => Root.TryGetProperty("chat_template_kwargs", out var k) && k.TryGetProperty("enable_thinking", out var on) && on.ValueKind == JsonValueKind.False;

    /// <summary>The stable system prompt: Anthropic's first system block, OpenAI's first message.</summary>
    public string System => IsAnthropic
        ? Root.TryGetProperty("system", out var s) && s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 0
            ? s[0].GetProperty("text").GetString() ?? "" : ""
        : Messages.FirstOrDefault() is { ValueKind: JsonValueKind.Object } m && Role(m) == "system" ? Text(m) : "";

    /// <summary>The live app state: Anthropic's second system block, OpenAI's trailing system message,
    /// and the end of the newest user message on a server of our own.</summary>
    public string AppState => IsAnthropic
        ? Root.TryGetProperty("system", out var s) && s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 1
            ? s[1].GetProperty("text").GetString() ?? "" : ""
        : string.Join("\n", Messages.Skip(1).Where(m => Role(m) == "system" || (Role(m) == "user" && Text(m).Contains(StateHeading, StringComparison.Ordinal)))
            .Select(m => Text(m) is var t && t.IndexOf(StateHeading, StringComparison.Ordinal) is >= 0 and var at ? t[at..] : t));
    private const string StateHeading = "## Current App State";

    public List<JsonElement> Messages =>
        Root.TryGetProperty("messages", out var m) && m.ValueKind == JsonValueKind.Array ? [.. m.EnumerateArray()] : [];

    public IReadOnlyList<string> ToolNames =>
        Root.TryGetProperty("tools", out var t) && t.ValueKind == JsonValueKind.Array
            ? [.. t.EnumerateArray().Select(x => IsAnthropic
                ? x.GetProperty("name").GetString() ?? ""
                : x.GetProperty("function").GetProperty("name").GetString() ?? "")]
            : [];

    /// <summary>The text of the last message the capsuleer's side sent (a tool result is not one).</summary>
    public string LastUserText =>
        Messages.LastOrDefault(m => Role(m) == "user" && !IsToolResults(m)) is { ValueKind: JsonValueKind.Object } u ? Text(u) : "";

    /// <summary>The tool results this request carries back: each call's id, its text, whether an image came with it.</summary>
    public IReadOnlyList<(string Id, string Text, bool Image)> ToolResults
    {
        get
        {
            var results = new List<(string, string, bool)>();
            var messages = Messages;
            if (IsAnthropic)
            {
                foreach (var m in messages.Where(IsToolResults))
                    foreach (var block in m.GetProperty("content").EnumerateArray().Where(b => Type(b) == "tool_result"))
                    {
                        var id = block.GetProperty("tool_use_id").GetString() ?? "";
                        var content = block.GetProperty("content");
                        if (content.ValueKind == JsonValueKind.String) results.Add((id, content.GetString() ?? "", false));
                        else
                            results.Add((id,
                                string.Join("\n", content.EnumerateArray().Where(b => Type(b) == "text").Select(b => b.GetProperty("text").GetString())),
                                content.EnumerateArray().Any(b => Type(b) == "image")));
                    }
            }
            else
            {
                for (var i = 0; i < messages.Count; i++)
                {
                    if (Role(messages[i]) != "tool") continue;
                    var image = i + 1 < messages.Count && Role(messages[i + 1]) == "user"
                             && messages[i + 1].GetProperty("content").ValueKind == JsonValueKind.Array;
                    results.Add((messages[i].GetProperty("tool_call_id").GetString() ?? "", Text(messages[i]), image));
                }
            }
            return results;
        }
    }

    private static string Role(JsonElement m) => m.TryGetProperty("role", out var r) ? r.GetString() ?? "" : "";
    private static string Type(JsonElement b) => b.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";

    private static bool IsToolResults(JsonElement m) =>
        m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array
        && c.EnumerateArray().Any(b => Type(b) == "tool_result");

    /// <summary>A message's text: a string, or its text blocks joined.</summary>
    public static string Text(JsonElement m)
    {
        if (!m.TryGetProperty("content", out var c)) return "";
        return c.ValueKind switch
        {
            JsonValueKind.String => c.GetString() ?? "",
            JsonValueKind.Array  => string.Join("\n", c.EnumerateArray()
                                        .Where(b => b.TryGetProperty("text", out _))
                                        .Select(b => b.GetProperty("text").GetString())),
            _ => "",
        };
    }
}

sealed class FakeLlm
{
    public const string AnthropicHost = "api.anthropic.com";
    public const string OpenAiHost    = "api.openai.com";
    public const string OllamaHost    = "fake-ollama";
    public const string OllamaEndpoint = "http://fake-ollama:11434";
    public const string PriceHost     = "raw.githubusercontent.com";

    /// <summary>The only key the fake services accept. Made up.</summary>
    public const string Key = "not-a-real-key";

    public const string ClaudeLarge = "claude-check-large";
    public const string OpenAiModel = "gpt-check";
    public const string LocalModel  = "check-local:7b";
    public const int LocalWindow    = 32768;

    private readonly ConcurrentDictionary<(string Host, Ask Kind), ConcurrentQueue<Func<LlmRequest, FakeResponse>>> _script = new();
    private readonly List<LlmRequest> _requests = [];
    private int _psAsked;

    /// <summary>Claude's model list refused, as a service that is down refuses it: the app's
    /// watch for a model to come back sees it still away.</summary>
    public volatile bool ClaudeDown;

    /// <summary>The key a local server started with one required is given (#275). Made up.</summary>
    public const string LocalKey = "local-check-key";

    /// <summary>The local server requires <see cref="LocalKey"/>, as vLLM or llama.cpp started with
    /// --api-key does, and refuses every request without it: the chat, its model list, /api/ps.</summary>
    public volatile bool OllamaNeedsKey;

    /// <summary>The Authorization header the local server's model list was last asked with.</summary>
    public volatile string? OllamaListedWith;

    private FakeResponse? OllamaRefuses(FakeCall c) =>
        OllamaNeedsKey && (!c.Headers.TryGetValue("Authorization", out var auth) || auth != "Bearer " + LocalKey)
            ? FakeResponse.Text("""{"error":{"message":"Invalid API Key","type":"invalid_request_error"}}""", "application/json", 401)
            : null;

    /// <summary>What the router is told to say when nothing is scripted for it.</summary>
    public string RouterReply { get; set; } = "CHAT";

    public FakeLlm(FakeWeb web)
    {
        web.Map(AnthropicHost, HttpMethod.Post, "v1/messages", c => Answer(AnthropicHost, c));
        web.Map(AnthropicHost, HttpMethod.Get, "v1/models", c =>
            ClaudeDown ? FakeResponse.Text("""{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", "application/json", 529) :
            !c.Headers.TryGetValue("x-api-key", out var key) || key != Key
                ? FakeResponse.Text("""{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", "application/json", 401)
                : FakeResponse.Text($$"""{"data":[{"id":"{{ClaudeLarge}}","display_name":"Check Large"},{"id":"claude-check-small","display_name":"Check Small"}],"has_more":false,"last_id":"claude-check-small"}""", "application/json"));

        web.Map(OpenAiHost, HttpMethod.Post, "v1/chat/completions", c => Answer(OpenAiHost, c));
        web.Map(OpenAiHost, HttpMethod.Get, "v1/models", c =>
            !c.Headers.TryGetValue("Authorization", out var auth) || auth != "Bearer " + Key
                ? FakeResponse.Text("""{"error":{"message":"Incorrect API key provided","type":"invalid_request_error"}}""", "application/json", 401)
                : FakeResponse.Text($$"""{"data":[{"id":"{{OpenAiModel}}","created":3},{"id":"tts-check","created":2},{"id":"whisper-check","created":1}]}""", "application/json"));

        web.Map(OllamaHost, HttpMethod.Post, "v1/chat/completions", c => OllamaRefuses(c) ?? Answer(OllamaHost, c));
        web.Map(OllamaHost, HttpMethod.Get, "v1/models", c =>
        {
            OllamaListedWith = c.Headers.GetValueOrDefault("Authorization");
            return OllamaRefuses(c) ?? FakeResponse.Text($$"""{"data":[{"id":"{{LocalModel}}"}]}""", "application/json");
        });
        web.Map(OllamaHost, HttpMethod.Get, "api/ps", c =>
        {
            if (OllamaRefuses(c) is { } refused) return refused;
            Interlocked.Increment(ref _psAsked);
            return FakeResponse.Text($$"""{"models":[{"name":"{{LocalModel}}","model":"{{LocalModel}}","context_length":{{LocalWindow}}}]}""", "application/json");
        });

        // The published price list the usage screen fills new models' rates from: made-up rates.
        web.Map(PriceHost, HttpMethod.Get, "BerriAI/litellm/main/model_prices_and_context_window.json", _ =>
            FakeResponse.Text($$"""
                {
                  "{{ClaudeLarge}}": { "litellm_provider": "anthropic", "input_cost_per_token": 0.000004, "output_cost_per_token": 0.00002,
                                       "cache_read_input_token_cost": 0.0000004, "cache_creation_input_token_cost": 0.000005, "source": "https://example.invalid/rates" },
                  "{{OpenAiModel}}":  { "litellm_provider": "openai", "input_cost_per_token": 0.000002, "output_cost_per_token": 0.000008 }
                }
                """, "application/json"));
    }

    /// <summary>How often the local server was asked for its loaded models' windows.</summary>
    public int PsAsked => Volatile.Read(ref _psAsked);

    public IReadOnlyList<LlmRequest> Requests { get { lock (_requests) return [.. _requests]; } }

    public int Count { get { lock (_requests) return _requests.Count; } }

    /// <summary>The requests since <paramref name="from"/> (a <see cref="Count"/> taken before).</summary>
    public List<LlmRequest> Since(int from) { lock (_requests) return [.. _requests.Skip(from)]; }

    /// <summary>Answers for the next requests of this kind to this service, in order.</summary>
    public void Script(string host, Ask kind, params Func<LlmRequest, FakeResponse>[] answers)
    {
        var queue = _script.GetOrAdd((host, kind), _ => new());
        foreach (var a in answers) queue.Enqueue(a);
    }

    /// <summary>Answers for the next turns sent to this service.</summary>
    public void Script(string host, params Func<LlmRequest, FakeResponse>[] answers) => Script(host, Ask.Turn, answers);

    /// <summary>Whatever is still scripted, dropped: a scenario that failed leaves nothing for the next.</summary>
    public int Unused()
    {
        var left = _script.Values.Sum(q => q.Count);
        _script.Clear();
        return left;
    }

    private FakeResponse Answer(string host, FakeCall call)
    {
        JsonElement root;
        try { using var doc = JsonDocument.Parse(call.Body); root = doc.RootElement.Clone(); }
        catch (JsonException) { return FakeResponse.Text("""{"error":"not JSON"}""", "application/json", 400); }

        var probe = new LlmRequest { Host = host, Path = call.Route, Kind = Ask.Turn, Body = call.Body, Headers = call.Headers, Root = root };
        var system = probe.System;
        var kind = system.StartsWith("You direct messages", StringComparison.Ordinal) ? Ask.Router
                 : system.StartsWith("Reply with the single word", StringComparison.Ordinal) ? Ask.Check
                 : system.StartsWith("You are being tested", StringComparison.Ordinal) ? Ask.Test
                 : probe.LastUserText.Contains("] Summarize our conversation so far", StringComparison.Ordinal) ? Ask.Summary
                 : Ask.Turn;
        var request = new LlmRequest { Host = host, Path = call.Route, Kind = kind, Body = call.Body, Headers = call.Headers, Root = root };
        lock (_requests) _requests.Add(request);

        if (_script.TryGetValue((host, kind), out var queue) && queue.TryDequeue(out var scripted))
            return scripted(request);

        var text = kind switch
        {
            Ask.Router  => RouterReply,
            Ask.Check   => "ready",
            Ask.Test    => "Hello from the check.",
            Ask.Summary => "Summary of the check's conversation: greetings, a few tools used, nothing left open.",
            _           => "Nothing was scripted for this turn.",
        };
        return host == AnthropicHost ? Claude.Text(text)(request) : OpenAi.Text(text)(request);
    }

    private static string Cut(string text) => text.Length > 300 ? text[..300] + "…" : text;

    public void WriteLog(string path)
    {
        var lines = Requests.Select((r, i) => string.Create(CultureInfo.InvariantCulture,
            $"{i,4} {r.Host} {r.Kind} tools={r.ToolNames.Count} results={r.ToolResults.Count} user={Cut(r.LastUserText.ReplaceLineEndings(" "))}"));
        File.WriteAllLines(path, lines);
    }

    /// <summary>
    /// A real answer never arrives before the request has left: a pause first, so the provider's
    /// await yields and the turn runs off the UI thread, as it does against a real service.
    /// </summary>
    public sealed class Latency : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(5, ct).ConfigureAwait(false);
            return await base.SendAsync(request, ct).ConfigureAwait(false);
        }
    }
}

/// <summary>Anthropic's event stream, built whole.</summary>
static class Claude
{
    private static int _ids;
    public static string NextId() => $"toolu_check_{Interlocked.Increment(ref _ids)}";

    private static string Ev(string json) => "event: x\ndata: " + json + "\n\n";
    private static string J(string s) => JsonSerializer.Serialize(s);

    private static FakeResponse Sse(StringBuilder sb) => FakeResponse.Text(sb.ToString(), "text/event-stream");

    private static void Start(StringBuilder sb, int input = 120, int cacheRead = 900, int cacheWrite = 40) =>
        sb.Append(Ev($$$$"""{"type":"message_start","message":{"usage":{"input_tokens":{{{{input}}}},"cache_read_input_tokens":{{{{cacheRead}}}},"cache_creation_input_tokens":{{{{cacheWrite}}}}}}}"""));

    private static void TextBlock(StringBuilder sb, int index, string text)
    {
        sb.Append(Ev($$$$"""{"type":"content_block_start","index":{{{{index}}}},"content_block":{"type":"text","text":""}}"""));
        foreach (var word in Words(text))
            sb.Append(Ev($$$$"""{"type":"content_block_delta","index":{{{{index}}}},"delta":{"type":"text_delta","text":{{{{J(word)}}}}}}"""));
        sb.Append(Ev($$$$"""{"type":"content_block_stop","index":{{{{index}}}}}"""));
    }

    private static void ToolBlock(StringBuilder sb, int index, string id, string name, string input)
    {
        sb.Append(Ev($$$$"""{"type":"content_block_start","index":{{{{index}}}},"content_block":{"type":"tool_use","id":{{{{J(id)}}}},"name":{{{{J(name)}}}},"input":{}}}"""));
        foreach (var piece in input.Chunk(16))
            sb.Append(Ev($$$$"""{"type":"content_block_delta","index":{{{{index}}}},"delta":{"type":"input_json_delta","partial_json":{{{{J(new string(piece))}}}}}}"""));
        sb.Append(Ev($$$$"""{"type":"content_block_stop","index":{{{{index}}}}}"""));
    }

    private static void End(StringBuilder sb, string stop, int output = 30)
    {
        sb.Append(Ev($$$$"""{"type":"message_delta","delta":{"stop_reason":"{{{{stop}}}}"},"usage":{"output_tokens":{{{{output}}}}}}"""));
        sb.Append(Ev("""{"type":"message_stop"}"""));
    }

    /// <summary>Words, each with the space after it, as a model streams them.</summary>
    public static IEnumerable<string> Words(string text)
    {
        var parts = text.Split(' ');
        for (var i = 0; i < parts.Length; i++) yield return i < parts.Length - 1 ? parts[i] + " " : parts[i];
    }

    public static Func<LlmRequest, FakeResponse> Text(string text) => _ =>
    {
        var sb = new StringBuilder();
        Start(sb);
        TextBlock(sb, 0, text);
        End(sb, "end_turn");
        return Sse(sb);
    };

    /// <summary>One or more tool calls in one round, with a sentence before them when given.</summary>
    public static Func<LlmRequest, FakeResponse> Tools(string lead, params (string Id, string Name, string Input)[] calls) => _ =>
    {
        var sb = new StringBuilder();
        Start(sb);
        var index = 0;
        if (lead.Length > 0) TextBlock(sb, index++, lead);
        foreach (var (id, name, input) in calls) ToolBlock(sb, index++, id, name, input);
        End(sb, "tool_use", 60);
        return Sse(sb);
    };

    public static Func<LlmRequest, FakeResponse> Tool(string id, string name, string input) => Tools("", (id, name, input));

    /// <summary>A round that stopped at the output ceiling, inside a tool call or not.</summary>
    public static Func<LlmRequest, FakeResponse> MaxTokens(string lead, bool inTool) => _ =>
    {
        var sb = new StringBuilder();
        Start(sb);
        TextBlock(sb, 0, lead);
        if (inTool)
        {
            sb.Append(Ev($$$$"""{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":{{{{J(NextId())}}}},"name":"show_table","input":{}}}"""));
            sb.Append(Ev("""{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"title\":\"Long li"}}"""));
        }
        End(sb, "max_tokens", 8192);
        return Sse(sb);
    };

    /// <summary>A stream that began well and was broken off by an error event.</summary>
    public static Func<LlmRequest, FakeResponse> StreamError(string lead, string kind, string message) => _ =>
    {
        var sb = new StringBuilder();
        Start(sb);
        sb.Append(Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}"""));
        sb.Append(Ev($$$$"""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":{{{{J(lead)}}}}}}"""));
        sb.Append(Ev($$$$"""{"type":"error","error":{"type":"{{{{kind}}}}","message":{{{{J(message)}}}}}}"""));
        return Sse(sb);
    };

    /// <summary>A stream cut off part-way: no stop, no closing events, the last line half written.</summary>
    public static Func<LlmRequest, FakeResponse> Truncated(string text) => _ =>
    {
        var sb = new StringBuilder();
        Start(sb);
        sb.Append(Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}"""));
        foreach (var word in Words(text))
            sb.Append(Ev($$$$"""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":{{{{J(word)}}}}}}"""));
        sb.Append("data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_de");
        return Sse(sb);
    };

    /// <summary>A whole answer with noise in it: comments, pings, events of kinds not known, a line that is not JSON.</summary>
    public static Func<LlmRequest, FakeResponse> Noisy(string text) => _ =>
    {
        var sb = new StringBuilder();
        sb.Append(": a comment line\n\n");
        Start(sb);
        sb.Append(Ev("""{"type":"ping"}"""));
        sb.Append("data: this is not JSON\n\n");
        sb.Append(Ev("""{"no_type":true}"""));
        sb.Append(Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}"""));
        sb.Append(Ev("""{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"weighing it"}}"""));
        sb.Append(Ev("""{"type":"content_block_stop","index":0}"""));
        TextBlock(sb, 1, text);
        End(sb, "end_turn");
        return Sse(sb);
    };

    /// <summary>A round with no text and no tool: the model said nothing at all.</summary>
    public static Func<LlmRequest, FakeResponse> Empty() => _ =>
    {
        var sb = new StringBuilder();
        Start(sb);
        End(sb, "end_turn", 1);
        return Sse(sb);
    };

    /// <summary>An HTTP refusal in Anthropic's error shape, with headers (Retry-After, say).</summary>
    public static Func<LlmRequest, FakeResponse> Http(int status, string type, string message, params (string Name, string Value)[] headers) => _ =>
    {
        var r = FakeResponse.Text(JsonSerializer.Serialize(new { type = "error", error = new { type, message } }), "application/json", status);
        foreach (var (n, v) in headers) r.Headers[n] = v;
        return r;
    };
}

/// <summary>The OpenAI Chat Completions stream (and Ollama's, which is the same), built whole.</summary>
static class OpenAi
{
    private static int _ids;
    public static string NextId() => $"call_check_{Interlocked.Increment(ref _ids)}";

    private static string Ev(string json) => "data: " + json + "\n\n";
    private static string J(string s) => JsonSerializer.Serialize(s);

    private static void Usage(StringBuilder sb, bool usage)
    {
        if (usage) sb.Append(Ev("""{"choices":[],"usage":{"prompt_tokens":1500,"completion_tokens":25,"prompt_tokens_details":{"cached_tokens":1000}}}"""));
        sb.Append(Ev("[DONE]"));
    }

    public static Func<LlmRequest, FakeResponse> Text(string text, bool usage = true) => _ =>
    {
        var sb = new StringBuilder();
        foreach (var word in Claude.Words(text))
            sb.Append(Ev($$$$"""{"choices":[{"index":0,"delta":{"content":{{{{J(word)}}}}},"finish_reason":null}]}"""));
        sb.Append(Ev("""{"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}"""));
        Usage(sb, usage);
        return FakeResponse.Text(sb.ToString(), "text/event-stream");
    };

    /// <summary>A tool call, its arguments in fragments, after a sentence when given.</summary>
    public static Func<LlmRequest, FakeResponse> Tool(string id, string name, string input, string lead = "", bool usage = true) => _ =>
    {
        var sb = new StringBuilder();
        foreach (var word in Claude.Words(lead).Where(w => w.Length > 0))
            sb.Append(Ev($$$$"""{"choices":[{"index":0,"delta":{"content":{{{{J(word)}}}}},"finish_reason":null}]}"""));
        sb.Append(Ev($$$$"""{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":{{{{J(id)}}}},"type":"function","function":{"name":{{{{J(name)}}}},"arguments":""}}]},"finish_reason":null}]}"""));
        foreach (var piece in input.Chunk(10))
            sb.Append(Ev($$$$"""{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":{{{{J(new string(piece))}}}}}}]},"finish_reason":null}]}"""));
        sb.Append(Ev("""{"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}"""));
        Usage(sb, usage);
        return FakeResponse.Text(sb.ToString(), "text/event-stream");
    };

    public static Func<LlmRequest, FakeResponse> Http(int status, string message) => _ =>
        FakeResponse.Text(JsonSerializer.Serialize(new { error = new { message, type = "server_error" } }), "application/json", status);
}
