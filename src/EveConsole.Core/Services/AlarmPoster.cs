using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>Somewhere an alarm can be sent: a Slack or a Discord webhook, or an ntfy topic.</summary>
/// <param name="Name">What the user calls it.</param>
/// <param name="Label">That, with which service it is.</param>
public sealed record AlarmDestination(string Kind, string Id, string Name, string Label)
{
    public const string KindNtfy = "ntfy";

    public bool IsNtfy => Kind == KindNtfy;

    public override string ToString() => Label;
}

/// <summary>One message an alarm has for a destination.</summary>
/// <param name="Hold">How long later ones for the same alarm and destination wait, to go together. None for a wake-up call's stages.</param>
public sealed record AlarmPost(string Kind, string Id, string Title, string Body, int Priority, TimeSpan Hold);

/// <summary>
/// Sends an alarm out of the PC, to Slack, Discord or ntfy. Only the worker that evaluates the alarms does, so with several PCs on
/// one database each message still goes once.
///
/// <para>The first message of an alarm goes at once. Those that follow within its hold time wait and go together when it is over,
/// and one that says the same again is dropped. What waits is in memory only.</para>
///
/// <para>Nothing here holds the alarms up: a slow or failing service delays only its own messages. A failure is written on the alarm
/// and in the error log.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gate lives until the process exits.")]
public sealed partial class AlarmPoster(
    SlackService slack, DiscordService discord, NtfyService ntfy, IDbContextFactory<AppDbContext> dbFactory, AppErrorLogger errors)
{
    public const int DefaultPriority = 3, DefaultHoldMinutes = 1;

    /// <summary>The most of an alarm's text one Slack or Discord message takes: it is a notice, not a report.</summary>
    private const int MaxLength = 1800;

    /// <summary>How many held messages are spelled out when they go; of more, the newest.</summary>
    private const int MaxTogether = 10;

    /// <summary>A minute of hold time; the checks make it shorter.</summary>
    internal static TimeSpan Minute { get; set; } = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<(long Alarm, string Kind, string Id), Outbox> _boxes = [];

    /// <summary>What an alarm says about its messages has changed.</summary>
    public event Action? Reported;

    private readonly SemaphoreSlim _reporting = new(1, 1);

    private sealed class Outbox
    {
        public List<AlarmPost> Waiting { get; } = [];
        public List<AlarmPost> Sent    { get; set; } = [];
    }

    /// <summary>Everywhere an alarm can be sent. A Slack channel reached through the user's own sign-in isn't: Slack tells nobody about
    /// their own messages.</summary>
    public async Task<List<AlarmDestination>> DestinationsAsync(CancellationToken ct = default) =>
    [
        .. (await ntfy.TopicsAsync(ct).ConfigureAwait(false))
            .Select(t => new AlarmDestination(AlarmDestination.KindNtfy, Id(t.Id), t.Name, string.Format(AlarmsText.NtfyDestination, t.Name))),
        .. (await slack.WebhooksAsync(ct).ConfigureAwait(false))
            .Select(w => new AlarmDestination(SlackDestination.KindWebhook, Id(w.Id), w.Name, string.Format(AlarmsText.WebhookDestination, w.Name))),
        .. (await discord.WebhooksAsync(ct).ConfigureAwait(false))
            .Select(w => new AlarmDestination(SlackDestination.KindDiscord, Id(w.Id), w.Name, string.Format(AlarmsText.DiscordDestination, w.Name))),
    ];

    private static string Id(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Why a destination can't be removed: the alarms, or the scheduled tasks, that send to it. Null when nothing does.</summary>
    public async Task<string?> UsedByAsync(string kind, int id, string name, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var sends = await db.AlarmActions.AsNoTracking().Where(a => a.Kind == AlarmActionKind.Send).ToListAsync(ct).ConfigureAwait(false);
        var ids   = sends.Where(a => ReadConfig(a.ConfigJson) is var c && c.Kind == kind && c.Id == Id(id)).Select(a => a.AlarmId).ToHashSet();
        if (ids.Count > 0 && await db.Alarms.AsNoTracking().Where(a => ids.Contains(a.Id)).OrderBy(a => a.Name).Select(a => a.Name).ToListAsync(ct).ConfigureAwait(false) is { Count: > 0 } alarms)
            return string.Format(SettingsText.DestinationUsedByAlarms, name, string.Join(", ", alarms));

        var posts = await db.ScheduledTasks.AsNoTracking().Where(t => t.TaskType == ScheduledTaskType.SlackPost).OrderBy(t => t.Name).ToListAsync(ct).ConfigureAwait(false);
        var tasks = posts.Where(t => ScheduledTaskConfig.FromJson(t.Config) is var c && c.DestinationKind == kind && c.DestinationId == Id(id))
            .Select(t => t.Name.Length > 0 ? t.Name : AlarmsText.UnnamedTask).ToList();
        return tasks.Count == 0 ? null : string.Format(SettingsText.DestinationUsedByTasks, name, string.Join(", ", tasks));
    }

    // ── What an action stores ────────────────────────────────────────────────

    /// <summary>The destination of a Send action's settings, and the name it had when it was picked.</summary>
    public static (string Kind, string Id, string Name) ReadConfig(string? json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json ?? "{}");
            string Text(string name) => doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";
            return (Text("service"), Text("destination"), Text("destination_name"));
        }
        catch (JsonException) { return ("", "", ""); }
    }

    public static void WriteConfig(JsonObject config, AlarmDestination to)
    {
        config["service"]          = to.Kind;
        config["destination"]      = to.Id;
        config["destination_name"] = to.Name;
    }

    /// <summary>
    /// An imported action's settings, pointing at the destination of that name here. A row's id means another one on another
    /// database, so without one of the name it points nowhere, and the alarm says so.
    /// </summary>
    public static string ForImport(string json, IReadOnlyList<AlarmDestination> here)
    {
        var (kind, id, name) = ReadConfig(json);
        if (kind.Length == 0 || here.Any(d => d.Kind == kind && d.Id == id && d.Name == name)) return json;
        if (JsonNode.Parse(json) is not JsonObject config) return json;
        config["destination"] = here.FirstOrDefault(d => d.Kind == kind && d.Name == name)?.Id ?? "";
        return config.ToJsonString();
    }

    // ── Sending ──────────────────────────────────────────────────────────────

    /// <summary>Takes a message to be sent, at once or with the next ones. Returns before it is.</summary>
    public void Post(Alarm alarm, AlarmPost post)
    {
        var key = (alarm.Id, post.Kind, post.Id);
        Outbox box;
        lock (_gate)
        {
            if (_boxes.TryGetValue(key, out var open))
            {
                bool Same(AlarmPost p) => p.Title == post.Title && p.Body == post.Body;
                if (post.Hold == TimeSpan.Zero || !(open.Waiting.Any(Same) || open.Sent.Any(Same))) open.Waiting.Add(post);
                return;
            }
            _boxes[key] = box = new Outbox { Sent = [post] };
        }
        _ = Task.Run(() => EmptyAsync(key, alarm.Name, box, [post]));
    }

    private async Task EmptyAsync((long Alarm, string Kind, string Id) key, string alarm, Outbox box, List<AlarmPost> batch)
    {
        while (true)
        {
            try
            {
                var (title, body) = Together(alarm, batch);
                var (name, error) = await SendAsync(key.Kind, key.Id, title, body, batch.Max(p => p.Priority)).ConfigureAwait(false);
                await ReportAsync(key.Alarm, $"{key.Kind}:{key.Id}", Said(name, error)).ConfigureAwait(false);
            }
            catch (Exception ex) { errors.Log(nameof(AlarmPoster), $"sending alarm {key.Alarm} out", ex); }

            var hold = batch.Max(p => p.Hold);
            if (hold > TimeSpan.Zero) await Task.Delay(hold).ConfigureAwait(false);

            lock (_gate)
            {
                if (box.Waiting.Count == 0) { _boxes.Remove(key); return; }
                box.Sent = batch = [.. box.Waiting];
                box.Waiting.Clear();
            }
        }
    }

    /// <summary>What an alarm says about a message that didn't go; null when it did.</summary>
    public static string? Said(string name, string? error) =>
        error is null || name.Length == 0 ? error : string.Format(AlarmsText.SendFailed, name, error);

    /// <summary>Several messages as one, oldest first.</summary>
    internal static (string Title, string Body) Together(string alarm, IReadOnlyList<AlarmPost> batch)
    {
        if (batch.Count == 1) return (batch[0].Title, batch[0].Body);
        var parts = batch.Skip(batch.Count - MaxTogether).Select(p => p.Title == alarm ? p.Body : $"{p.Title}\n{p.Body}".TrimEnd()).ToList();
        if (batch.Count > MaxTogether) parts.Insert(0, string.Format(AlarmsText.SendEarlier, batch.Count - MaxTogether));
        return ($"{alarm} ({batch.Count})", string.Join("\n\n", parts));
    }

    /// <summary>Sends one message now. The destination's name, and null or why it didn't go.</summary>
    public async Task<(string Name, string? Error)> SendAsync(string kind, string id, string title, string body, int priority, CancellationToken ct = default)
    {
        var row = int.TryParse(id, out var n) ? n : 0;
        switch (kind)
        {
            case AlarmDestination.KindNtfy when await ntfy.FindAsync(row, ct).ConfigureAwait(false) is { } topic:
                return (topic.Name, await ntfy.SendAsync(topic, title, body.Length > 0 ? body : title, priority, ct: ct).ConfigureAwait(false));

            case SlackDestination.KindWebhook when await slack.FindWebhookAsync(row, ct).ConfigureAwait(false) is { } hook:
                var text = Cut($"*{SlackColumns.Escape(title)}*\n{SlackColumns.Escape(body)}".TrimEnd());
                if (hook.MentionId.Length > 0) text = $"<@{hook.MentionId}> {text}";
                return (hook.Name, (await slack.PostWebhookAsync(hook.Url, text, ct: ct).ConfigureAwait(false)).Error);

            case SlackDestination.KindDiscord when await discord.FindAsync(row, ct).ConfigureAwait(false) is { } hook:
                return (hook.Name, (await discord.NotifyAsync(hook, Cut($"**{Plain(title)}**\n{Plain(body)}".TrimEnd()), ct).ConfigureAwait(false)).Error);

            default:
                return ("", AlarmsText.SendRemoved);
        }
    }

    private static string Cut(string text)
    {
        if (text.Length <= MaxLength) return text;
        var end = MaxLength - 1;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end] + "…";
    }

    /// <summary>Text as Discord shows it letter for letter: a name with stars or a link's brackets in it changes nothing. Addresses
    /// keep theirs, or they would no longer open.</summary>
    internal static string Plain(string text) => Markup.Replace(text, m => m.Groups["address"].Success ? m.Value : "\\" + m.Value);

    [GeneratedRegex(@"(?<address>https?://[^\s<>]+)|[\\*_~`|<>\[\]#]")] private static partial Regex Markup { get; }

    private static SortedDictionary<string, string> Refused(string? stored)
    {
        try { return stored is null ? new(StringComparer.Ordinal) : new(JsonSerializer.Deserialize<Dictionary<string, string>>(stored) ?? [], StringComparer.Ordinal); }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    /// <summary>What an alarm's <see cref="Alarm.SendError"/> says, a line for each destination; null when all went.</summary>
    public static string? ErrorText(string? stored) => Refused(stored) is { Count: > 0 } refused ? string.Join('\n', refused.Values) : null;

    /// <summary>Puts what each destination last refused on the alarm, or takes it off when a message went.</summary>
    private async Task ReportAsync(long alarmId, string destination, string? error)
    {
        // One at a time: several refused at once each read the alarm and would write over the others.
        await _reporting.WaitAsync().ConfigureAwait(false);
        try { await WriteReportAsync(alarmId, destination, error).ConfigureAwait(false); }
        finally { _reporting.Release(); }
    }

    private async Task WriteReportAsync(long alarmId, string destination, string? error)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var before = await db.Alarms.Where(a => a.Id == alarmId).Select(a => a.SendError).FirstOrDefaultAsync().ConfigureAwait(false);
        // Kept with the alarm, by destination: after a restart, one that works must not take another's error off.
        var refused = Refused(before);
        if (error is null) refused.Remove(destination); else refused[destination] = error;
        var all = refused.Count == 0 ? null : JsonSerializer.Serialize(refused);
        if (all == before) return;
        await db.Alarms.Where(a => a.Id == alarmId).ExecuteUpdateAsync(s => s.SetProperty(a => a.SendError, all)).ConfigureAwait(false);
        Reported?.Invoke();
    }
}
