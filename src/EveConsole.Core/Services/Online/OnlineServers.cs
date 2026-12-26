using System.Text.Json;
using EveConsole.Auth;
using EveConsole.Data;
using EveConsole.Localization;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Online;

/// <summary>
/// A server running the online services: eveconsole.com's, or one a corporation or an alliance runs
/// for itself.
/// </summary>
/// <param name="Address">Where it answers, ending in a slash.</param>
/// <param name="ClientId">The EVE application its sign-in is for. Never another server's.</param>
/// <param name="Open">Whether any character may sign in. Otherwise only its members.</param>
public sealed record OnlineServer(string Address, string Name, string ClientId, bool Open)
{
    public static OnlineServer EveConsole { get; } =
        new("https://api.eveconsole.com/", "EVE Console", OnlineSignInService.EveConsoleClientId, Open: true);

    public bool IsEveConsole => Address == EveConsole.Address;

    /// <summary>Its address as a person says it.</summary>
    public string Host => new Uri(Address).Authority;
}

/// <summary>One server, and what is asked of it.</summary>
public sealed record ServerConnection(OnlineServices Online, CommunityService Community)
{
    public OnlineServer Server => Online.Server;
}

/// <summary>
/// The servers this database knows: eveconsole.com's, and those the user added.
///
/// <para>⚠️ Nothing goes from one to another. Each has a sign-in and a key of its own, and what is
/// written goes to the one server chosen for it. What a corporation keeps on its own server never
/// passes through eveconsole.com.</para>
/// </summary>
public class OnlineServers(
    OnlineServices                  eveConsole,
    CommunityService                eveConsoleCommunity,
    IHttpClientFactory              httpFactory,
    IDbContextFactory<AppDbContext> dbFactory,
    AppPreferencesService           prefs,
    OnlineSignInService             signIn,
    AppErrorLogger                  errors)
{
    /// <summary>The calls this build knows. A server says which it speaks.</summary>
    internal const int Protocol = 1;
    private const string ServersPref = "online.servers";
    private const int LongestName = 60;
    private const long MostAnswerBytes = 64 * 1024;   // A server says who it is in a few lines.

    // One connection a server for as long as the app runs: screens follow its events.
    private readonly Dictionary<string, ServerConnection> _known = [];
    private readonly Lock _lock = new();

    /// <summary>eveconsole.com's own, which is always there.</summary>
    public ServerConnection EveConsole => Connect(OnlineServer.EveConsole);

    /// <summary>Raised when a server is added or removed, and when somebody signs in to one or out of it.</summary>
    public event Action? Changed;

    /// <summary>Raised after something is posted, changed or removed on a server, with what it was about.</summary>
    public event Action<ServerConnection, IReadOnlyList<OnlineSubject>>? ContentChanged;

    /// <summary>Every server, eveconsole.com's first. Read from the database: another client on it may have added one.</summary>
    public async Task<IReadOnlyList<ServerConnection>> AllAsync(CancellationToken ct = default) =>
        [EveConsole, .. (await AddedAsync(ct)).Select(Connect)];

    /// <summary>Those that are signed in to.</summary>
    public async Task<IReadOnlyList<ServerConnection>> SignedInAsync(CancellationToken ct = default)
    {
        var there = new List<ServerConnection>();
        foreach (var server in await AllAsync(ct))
            if (await server.Online.AccountAsync(ct) is not null) there.Add(server);
        return there;
    }

    private async Task<List<OnlineServer>> AddedAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var kept = await db.AppPreferences.AsNoTracking().Where(p => p.Key == ServersPref).Select(p => p.Value).FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(kept)) return [];
        try { return JsonSerializer.Deserialize<List<OnlineServer>>(kept) ?? []; }
        catch (JsonException ex)
        {
            errors.Log(nameof(OnlineServers), "read the servers", ex);
            return [];
        }
    }

    private Task KeepAsync(IEnumerable<OnlineServer> servers) => prefs.SetAsync(ServersPref, JsonSerializer.Serialize(servers));

    private ServerConnection Connect(OnlineServer server)
    {
        lock (_lock)
        {
            // Its name or application may have changed since: the old connection goes, and with it the old application.
            if (_known.TryGetValue(server.Address, out var known) && known.Server == server) return known;

            ServerConnection made;
            if (server.IsEveConsole) made = new(eveConsole, eveConsoleCommunity);
            else
            {
                var online = new OnlineServices(httpFactory, dbFactory, prefs, signIn, errors, server);
                made = new(online, new CommunityService(online));
            }
            made.Online.AccountChanged += () => Changed?.Invoke();
            made.Community.Changed     += subjects => ContentChanged?.Invoke(made, subjects);
            return _known[server.Address] = made;
        }
    }

    // ── Adding and removing ──────────────────────────────────────────────────

    /// <summary>Adds the server at an address as somebody typed it, once it has said what it is.</summary>
    public async Task<OnlineAnswer<ServerConnection>> AddAsync(string typed, CancellationToken ct = default)
    {
        if (AddressOf(typed) is not { } address) return new(null, CommunityText.ServerBadAddress);
        var added = await AddedAsync(ct);
        if (address == OnlineServer.EveConsole.Address || added.Any(s => s.Address == address))
            return new(null, CommunityText.ServerKnown);

        var asked = await AskAsync(address, added, ct);
        if (asked.Value is not { } server) return new(null, asked.Error, asked.Code);

        await KeepAsync([.. added, server]);
        var made = Connect(server);
        Changed?.Invoke();
        return new(made);
    }

    /// <summary>
    /// Asks a server again what it is, before signing in to it.
    ///
    /// <para>⚠️ Always before a sign-in: the EVE application it names now is the one the token will be
    /// for, and it must still be nobody else's.</para>
    /// </summary>
    public async Task<OnlineAnswer<ServerConnection>> RefreshAsync(ServerConnection connection, CancellationToken ct = default)
    {
        if (connection.Server.IsEveConsole) return new(connection);
        var address = connection.Server.Address;
        var added   = await AddedAsync(ct);
        var asked   = await AskAsync(address, [.. added.Where(s => s.Address != address)], ct);
        if (asked.Value is not { } server) return new(null, asked.Error, asked.Code);
        if (server != connection.Server) await KeepAsync(added.Select(s => s.Address == address ? server : s));
        return new(Connect(server));
    }

    /// <summary>Signs out of a server and forgets it. eveconsole.com's own stays.</summary>
    public async Task RemoveAsync(ServerConnection connection, CancellationToken ct = default)
    {
        if (connection.Server.IsEveConsole) return;
        await connection.Online.SignOutAsync(ct);
        await KeepAsync((await AddedAsync(ct)).Where(s => s.Address != connection.Server.Address));
        lock (_lock) _known.Remove(connection.Server.Address);
        Changed?.Invoke();
    }

    /// <summary>
    /// Asks an address whether it is such a server.
    ///
    /// <para>⚠️ One that names an EVE application already used by another is refused. A sign-in token is
    /// made for one application, so a server that borrowed another's could hand the token on and be let
    /// in there as the user.</para>
    /// </summary>
    private async Task<OnlineAnswer<OnlineServer>> AskAsync(string address, IReadOnlyList<OnlineServer> others, CancellationToken ct)
    {
        ServerAnswer? said;
        try
        {
            using var http = httpFactory.CreateClient(OnlineServices.ServerClientName);
            http.MaxResponseContentBufferSize = MostAnswerBytes;
            using var res  = await http.GetAsync(new Uri(new Uri(address), "v1/server"), ct);
            if (!res.IsSuccessStatusCode) return new(null, CommunityText.ServerNotOne);
            said = JsonSerializer.Deserialize<ServerAnswer>(await res.Content.ReadAsStringAsync(ct), JsonSerializerOptions.Web);
        }
        catch (JsonException) { return new(null, CommunityText.ServerNotOne); }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded) { return new(null, CommunityText.ServerNotOne); }   // Too long an answer.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return new(null, string.Format(CommunityText.ServerNoAnswer, ex.Message));
        }

        if (said is not { EveClientId.Length: > 0, Protocol: > 0 }) return new(null, CommunityText.ServerNotOne);
        if (said.Protocol > Protocol) return new(null, CommunityText.ServerNewer);
        if (others.Append(OnlineServer.EveConsole).Any(s => string.Equals(s.ClientId, said.EveClientId, StringComparison.OrdinalIgnoreCase)))
            return new(null, CommunityText.ServerBorrowed);

        // Its own words, shown beside what is on it: one line, and not a page of it.
        var name = string.Join(' ', (said.Name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var host = new Uri(address).Authority;
        return new(new OnlineServer(address, name.Length switch { 0 => host, > LongestName => name[..LongestName], _ => name }, said.EveClientId, said.Open));
    }

    /// <summary>
    /// The address of a server from what was typed, or null.
    ///
    /// <para>⚠️ Only https: a key is sent with every call. This computer itself is the exception, for
    /// trying a server out before it is put anywhere.</para>
    /// </summary>
    internal static string? AddressOf(string typed)
    {
        typed = typed.Trim();
        if (typed.Length == 0) return null;
        if (!typed.Contains("://", StringComparison.Ordinal)) typed = "https://" + typed;
        if (!Uri.TryCreate(typed, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Host.Length == 0) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) return null;
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant() + "/";
    }

    // ── Naming a document on one of them ─────────────────────────────────────

    /// <summary>A document's id with its server, for a link from elsewhere in the app. On eveconsole.com it is the id alone.</summary>
    public static string Reference(OnlineServer server, string id) => server.IsEveConsole ? id : $"{id}@{server.Address}";

    /// <summary>The server and the id a reference names, or null when the server is not known here.</summary>
    public async Task<(ServerConnection Server, string Id)?> FindAsync(string reference, CancellationToken ct = default)
    {
        if (reference.Split('@', 2) is not [var id, var address]) return (EveConsole, reference);
        return (await AllAsync(ct)).FirstOrDefault(s => s.Server.Address == address) is { } server ? (server, id) : null;
    }
}
