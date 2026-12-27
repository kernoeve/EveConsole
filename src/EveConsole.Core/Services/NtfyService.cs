using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// Sends short messages to ntfy topics, which a phone or a browser that follows the topic shows as a notification.
/// The topics are the user's own, named in Settings.
///
/// <para>⚠️ A topic is a secret, and so is its token: neither goes into a log line, an error or a status line. What a person reads
/// names a topic by the name they gave it.</para>
/// </summary>
public sealed partial class NtfyService(IHttpClientFactory http, AppErrorLogger errors, IDbContextFactory<AppDbContext> dbFactory)
{
    public const string HttpClientName = "ntfy";
    public const string PublicServer   = "https://ntfy.sh";

    /// <summary>The most a message may hold. A server takes more as a file, which a phone doesn't show.</summary>
    public const int MaxBytes = 4096;

    private const int MaxTitle    = 200;
    private const int MaxAttempts = 3;

    /// <summary>The longest wait a server may ask for before the message is given up on; longer is a day's limit used up.</summary>
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    /// <summary>When a server that said to stop for longer takes messages again, by its address and token.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _closedUntil = new(StringComparer.Ordinal);

    [GeneratedRegex("^[-_A-Za-z0-9]{1,64}$")] private static partial Regex TopicPattern { get; }

    public static bool IsTopic(string? topic) => TopicPattern.IsMatch(topic ?? "");

    /// <summary>A topic nobody could guess.</summary>
    public static string NewTopic() => RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", 32);

    /// <summary>A server's address as it is kept, https unless it says otherwise. Null when it isn't one.</summary>
    public static string? ReadServer(string? typed)
    {
        var text = (typed ?? "").Trim().TrimEnd('/');
        if (text.Length == 0) return PublicServer;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.Host.Length > 0
               && uri.PathAndQuery == "/" && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
            ? uri.GetLeftPart(UriPartial.Authority) : null;
    }

    /// <summary>The link that has the Android app follow a topic.</summary>
    public static string FollowLink(NtfyTopic topic)
    {
        var uri = new Uri(topic.Server);
        return $"ntfy://{uri.Authority}/{topic.Topic}" + (uri.Scheme == "http" ? "?secure=false" : "");
    }

    public async Task<List<NtfyTopic>> TopicsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.NtfyTopics.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<NtfyTopic?> FindAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.NtfyTopics.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
    }

    public async Task<NtfyTopic> AddAsync(string name, string server, string topic, string token, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = new NtfyTopic { Name = name, Server = server, Topic = topic, Token = token };
        db.NtfyTopics.Add(row);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        DataChanges.Announce(DataArea.AlarmDestinations);
        return row;
    }

    public async Task RemoveAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.NtfyTopics.Where(t => t.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        DataChanges.Announce(DataArea.AlarmDestinations);
    }

    /// <summary>Sends one message, cut to what a message may hold. Null when it went, otherwise why it didn't.</summary>
    /// <param name="priority">1, no sound, to 5, which keeps on vibrating.</param>
    /// <param name="picture">The address of a picture to show with it.</param>
    public async Task<string?> SendAsync(NtfyTopic topic, string title, string message, int priority, string? picture = null, CancellationToken ct = default)
    {
        var server = topic.Server + "\n" + topic.Token;
        for (var attempt = 1; ; attempt++)
        {
            if (_closedUntil.TryGetValue(server, out var until) && until > AppClock.UtcNow) return Limited(until);

            HttpStatusCode status;
            TimeSpan? wait;
            string said;
            try
            {
                // ⚠️ As JSON to the server's own address: the topic stays out of the address, which a proxy may write down.
                using var client  = http.CreateClient(HttpClientName);
                using var request = new HttpRequestMessage(HttpMethod.Post, topic.Server + "/");
                if (topic.Token.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", topic.Token);
                var body = new Dictionary<string, object>
                {
                    ["topic"]    = topic.Topic,
                    ["title"]    = title.Length > MaxTitle ? title[..MaxTitle] : title,
                    ["message"]  = Fit(message),
                    ["priority"] = Math.Clamp(priority, 1, 5),
                };
                if (picture is not null) body["attach"] = picture;
                request.Content = JsonContent.Create(body);
                using var answer = await client.SendAsync(request, ct).ConfigureAwait(false);
                if (answer.IsSuccessStatusCode) return null;
                status = answer.StatusCode;
                wait   = answer.Headers.RetryAfter?.Delta;
                said   = Said(await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false), topic);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                errors.Log(nameof(NtfyService), $"message to \"{topic.Name}\"", ex); // NOSONAR - fire-and-forget by design: a log write never holds up the caller
                return SettingsText.NtfyErrUnreachable;
            }

            if (status == HttpStatusCode.TooManyRequests && attempt < MaxAttempts && (wait ?? TimeSpan.FromSeconds(5)) is var pause && pause <= MaxWait)
            {
                await Task.Delay(pause, ct).ConfigureAwait(false);
                continue;
            }

            errors.Log(nameof(NtfyService), $"message to \"{topic.Name}\"", $"HTTP {(int)status}: {said}"); // NOSONAR - fire-and-forget by design: a log write never holds up the caller
            switch (status)
            {
                case HttpStatusCode.TooManyRequests:
                    if (wait is not { } long_) return SettingsText.NtfyErrLimit;
                    _closedUntil[server] = until = AppClock.UtcNow + long_;
                    return Limited(until);
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    return SettingsText.NtfyErrRefused;
                default:
                    return string.Format(SettingsText.NtfyErrHttp, (int)status, said);
            }
        }
    }

    private static string Limited(DateTimeOffset until) =>
        string.Format(SettingsText.NtfyErrLimitUntil, until.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));

    /// <summary>The server's own words for a refusal, without the topic should it name it.</summary>
    private static string Said(string body, NtfyTopic topic)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
                ? error.GetString()!.Replace(topic.Topic, "…", StringComparison.Ordinal) : "";
        }
        catch (JsonException) { return ""; }
    }

    /// <summary>The text cut to what a message may hold, between two characters.</summary>
    internal static string Fit(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) <= MaxBytes) return text;
        var room = MaxBytes - Encoding.UTF8.GetByteCount("…");
        var kept = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if ((room -= rune.Utf8SequenceLength) < 0) break;
            kept.Append(rune.ToString());
        }
        return kept.Append('…').ToString();
    }
}
