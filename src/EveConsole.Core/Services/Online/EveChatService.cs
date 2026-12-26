using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EveConsole.Localization;
using EveConsole.Models;

namespace EveConsole.Services.Online;

/// <summary>
/// EVEChat: chat on every server of the online services this database is signed in to, eveconsole.com's
/// and any a corporation or alliance runs for itself. <see cref="EveChatSession"/> is one of them.
///
/// <para>⚠️ Nothing said is kept in the database: it belongs to the server, which decides how long it
/// is kept and who may read it. That also keeps what strangers write out of reach of everything that
/// reads this database, the AI agent's queries among them.</para>
///
/// <para>Only a client with a window connects. A worker with none can still post to a channel, which
/// is one call: see <see cref="PostAsync"/>.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "Lives as long as the process.")]
public sealed class EveChatService(OnlineServers servers, AppPreferencesService prefs, AppErrorLogger errors)
{
    private const string AlertsPref = "online.chat.alerts";

    /// <summary>After the window opens, so it never competes with starting up.</summary>
    internal static TimeSpan First { get; set; } = TimeSpan.FromSeconds(4);
    internal static TimeSpan FirstRetry { get; set; } = TimeSpan.FromSeconds(5);
    internal static TimeSpan RefreshAfter { get; set; } = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private List<EveChatSession> _sessions = [];
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;

    internal AppErrorLogger Errors => errors;

    /// <summary>Raised when a server comes or goes, connects or drops, or says something new of itself.</summary>
    public event Action<EveChatSession?>? Changed;
    public event Action? UnreadChanged;

    /// <summary>A message was said. The flag says it calls for attention.</summary>
    public event Action<EveChatSession, ChatMessage, bool>? Arrived;

    /// <summary>A message is not as it was: edited, taken down, reacted to or answered.</summary>
    public event Action<EveChatSession, ChatMessage>? Updated;

    /// <summary>More happened while away than was worth sending: what is on screen has to be read again.</summary>
    public event Action<EveChatSession>? Reread;

    /// <summary>Somebody began or stopped writing: the channel, the thread if any, who, and whether they are.</summary>
    public event Action<EveChatSession, string, long?, OnlineCharacter, bool>? Typing;

    internal void RaiseChanged(EveChatSession? s) => Changed?.Invoke(s);
    internal void RaiseUnread() => UnreadChanged?.Invoke();
    internal void RaiseArrived(EveChatSession s, ChatMessage m, bool alert) => Arrived?.Invoke(s, m, alert);
    internal void RaiseUpdated(EveChatSession s, ChatMessage m) => Updated?.Invoke(s, m);
    internal void RaiseReread(EveChatSession s) => Reread?.Invoke(s);
    internal void RaiseTyping(EveChatSession s, string channel, long? thread, OnlineCharacter who, bool typing) => Typing?.Invoke(s, channel, thread, who, typing);

    /// <summary>One for each server signed in to, those without chat among them.</summary>
    public IReadOnlyList<EveChatSession> Sessions { get { lock (_gate) return [.. _sessions]; } }

    public EveChatSession? SessionOf(int id) => Sessions.FirstOrDefault(s => s.Id == id);
    public EveChatSession? SessionOf(string address) => Sessions.FirstOrDefault(s => s.Server.Address == address);

    /// <summary>A server's address as a number, the same on every machine.</summary>
    public static int IdOf(string address) => (int)(BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(address))) & int.MaxValue);

    // ── Coming and going ─────────────────────────────────────────────────────

    public void Start()
    {
        if (_stop is not null || AppRuntime.IsHeadless) return;
        _stop = new CancellationTokenSource();
        servers.Changed += Wake;
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    public async Task StopAsync()
    {
        if (_stop is not { } stop) return;
        _stop = null;
        servers.Changed -= Wake;
        await stop.CancelAsync();
        await _loop;
        stop.Dispose();
        List<EveChatSession> open;
        lock (_gate) { open = _sessions; _sessions = []; }
        await Task.WhenAll(open.Select(s => s.StopAsync()));
    }

    private void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* Already woken, and not yet looked. */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(First, ct);
            while (true)
            {
                try { await SyncAsync(ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested) { errors.Log(nameof(EveChatService), "servers", ex); }
                // Another client on this database may have signed in to one.
                await _wake.WaitAsync(TimeSpan.FromMinutes(10), ct);
            }
        }
        catch (OperationCanceledException) { /* Closing. */ }
    }

    /// <summary>A session for each server signed in to, and none for any other.</summary>
    private async Task SyncAsync(CancellationToken ct)
    {
        var wanted = new List<(ServerConnection Server, OnlineAccount Me)>();
        foreach (var server in await servers.SignedInAsync(ct))
            if (await server.Online.AccountAsync(ct) is { } me) wanted.Add((server, me));

        List<EveChatSession> gone, made = [];
        lock (_gate)
        {
            gone = [.. _sessions.Where(s => !wanted.Any(w => w.Server == s.Connection && w.Me == s.Me) || s.Link == EveChatLink.Refused)];
            _sessions = [.. wanted.Select(w =>
            {
                if (_sessions.FirstOrDefault(s => s.Connection == w.Server && s.Me == w.Me && !gone.Contains(s)) is { } there) return there;
                var session = new EveChatSession(this, w.Server, w.Me);
                made.Add(session);
                return session;
            })];
        }
        foreach (var s in gone) await s.StopAsync();
        foreach (var s in made) s.Start();
        if (gone.Count + made.Count == 0) return;
        RaiseChanged(null);
        RaiseUnread();
    }

    // ── What calls for attention ─────────────────────────────────────────────

    private static string AlertKey(EveChatSession s, string channelId) => $"{s.Server.Address}|{channelId}";

    private Dictionary<string, int> Alerts()
    {
        if (prefs.Get(AlertsPref) is not { Length: > 0 } kept) return [];
        try { return JsonSerializer.Deserialize<Dictionary<string, int>>(kept) ?? []; }
        catch (JsonException) { return []; }   // Everything as usual, then.
    }

    /// <summary>What in a channel calls for attention, as <see cref="JabberRoomAlert"/> has it. As usual, only what names this character.</summary>
    public int AlertModeOf(EveChatSession s, string channelId) => Alerts().GetValueOrDefault(AlertKey(s, channelId), JabberRoomAlert.Mentions);

    public async Task SetAlertModeAsync(EveChatSession s, string channelId, int mode)
    {
        var all = Alerts();
        if (mode == JabberRoomAlert.Mentions) all.Remove(AlertKey(s, channelId));
        else all[AlertKey(s, channelId)] = mode;
        await prefs.SetAsync(AlertsPref, all.Count == 0 ? null : JsonSerializer.Serialize(all));
    }

    // ── Posting from elsewhere in the app ────────────────────────────────────

    /// <summary>A channel something can be posted to: the server's address with the channel's id, and both names.</summary>
    public sealed record Target(string Address, string ChannelId, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>Every channel this character may post in, on every server.</summary>
    public IReadOnlyList<Target> Targets() =>
        [.. Sessions.Where(s => s.IsThere).SelectMany(s => s.State!.Channels.Where(c => c.MayPost).OrderBy(c => c.Position).Select(c => new Target(s.Server.Address, c.Id, $"{s.Server.Name}: #{c.Name}")))];

    /// <summary>
    /// Posts to a channel, from any kind of process on this database. Answers with why not, or an empty text.
    ///
    /// <para>⚠️ One call and no connection: this is how a worker with no window, which never connects, posts what an alarm found.</para>
    /// </summary>
    public async Task<string> PostAsync(string address, string channelId, string text, CancellationToken ct = default)
    {
        if ((await servers.AllAsync(ct)).FirstOrDefault(s => s.Server.Address == address) is not { } server) return EveChatText.NoServer;
        // ⚠️ What is posted has words of other people's in it, from an intel channel say: they must not call
        // everybody, or anybody, by the way the server writes a name.
        text = text.Replace("<!", "< !", StringComparison.Ordinal).Replace("<@", "< @", StringComparison.Ordinal);
        const int most = 4000;
        // Never between the two halves of an emoji.
        if (text.Length > most) text = text[..(char.IsHighSurrogate(text[most - 2]) ? most - 2 : most - 1)] + "…";
        var send   = new NewChatMessage(Guid.NewGuid().ToString("N"), text, [], null, false);
        var answer = await server.Online.CallAsync<ChatMessage>(HttpMethod.Post, $"v1/chat/channels/{channelId}/messages", send, ct: ct);
        return answer.Ok ? "" : answer.Error ?? EveChatText.NoServer;
    }
}
