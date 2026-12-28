using System.Net.Http.Headers;
using System.Text.Json;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>Speech to text over OpenAI's transcription API: its own service, or a server that speaks the same.</summary>
public sealed class OpenAiWhisperService
{
    // Not readonly: a check puts a server of its own in its place.
    private static HttpClient _http = new();

    private const string OpenAiEndpoint = "https://api.openai.com/v1/";

    /// <param name="model">As OpenAI's list names it, chosen on the settings tab — no name is written
    /// here (see ModelListing).</param>
    public async Task<string?> TranscribeAsync(byte[] wavBytes, string apiKey, string model, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(apiKey) || wavBytes.Length == 0) return null;
        if (string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException(string.Format(SettingsText.TranscriptionNotChosen, SettingsText.TabSpeechInput));
        return await AskAsync(OpenAiEndpoint, "OpenAI", wavBytes, apiKey, model, "", ct).ConfigureAwait(false);
    }

    /// <summary>The same from a server of our own, which may want no key, and no model's name.</summary>
    /// <param name="endpoint">Up to and including "/v1/".</param>
    /// <param name="language">Two letters, or "auto" for the server's own way of telling.</param>
    public async Task<string?> TranscribeOnServerAsync(string endpoint, byte[] wavBytes, string apiKey, string model, string language,
                                                       CancellationToken ct = default)
        => wavBytes.Length == 0 ? null : await AskAsync(endpoint, endpoint, wavBytes, apiKey, model, language, ct).ConfigureAwait(false);

    private static async Task<string> AskAsync(string endpoint, string who, byte[] wavBytes, string apiKey, string model, string language,
                                               CancellationToken ct)
    {
        using var content = new MultipartFormDataContent();

        var fileContent = new ByteArrayContent(wavBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        content.Add(fileContent, "file", "recording.wav");
        if (model.Trim() is { Length: > 0 } named) content.Add(new StringContent(named), "model");
        // ⚠️ "auto" is a word of ours, not of the API: a server takes it for a language and refuses.
        if (language.Trim() is { Length: > 0 } spoken && !spoken.Equals("auto", StringComparison.OrdinalIgnoreCase))
            content.Add(new StringContent(spoken), "language");
        content.Add(new StringContent("json"), "response_format");

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint + "audio/transcriptions");
        if (apiKey.Trim() is { Length: > 0 } key) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Content = content;

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"{who} answered {(int)resp.StatusCode} {resp.ReasonPhrase}: {OpenAiTtsService.Reason(body)}",
                                           null, resp.StatusCode);
        return Words(body).Trim();
    }

    /// <summary>The text in {"text": "…"}; an answer of any other form is the text itself, as some servers send it.</summary>
    internal static string Words(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("text", out var text)
                   && text.ValueKind == JsonValueKind.String ? text.GetString()! : body;
        }
        catch (JsonException) { return body; }
    }
}
