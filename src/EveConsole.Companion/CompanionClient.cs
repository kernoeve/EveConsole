using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace EveConsole.Companion;

/// <summary>An EVE Console this phone has been let in to.</summary>
/// <param name="Key">The SHA-256 of its public key, from the code on its screen.</param>
public sealed record PairedServer(string Key, string DeviceId, ServerInfo Info);

/// <summary>The phone's own key. On a phone it is made in the system's key store, where it can be used but not read.</summary>
public interface IDeviceKey
{
    /// <summary>SubjectPublicKeyInfo.</summary>
    byte[] PublicKey { get; }
    /// <summary>ECDSA with SHA-256, DER.</summary>
    byte[] Sign(byte[] data);
}

public enum CompanionProblem
{
    /// <summary>Nothing answered at any of its addresses.</summary>
    Unreachable,
    /// <summary>Something answered that is not the EVE Console paired with. ⚠️ Said in plain words: it may be somebody in between.</summary>
    NotTheSame,
    /// <summary>The code was used, is too old, or was never one.</summary>
    BadCode,
    /// <summary>This phone was taken off the list.</summary>
    Removed,
    TooMany,
    /// <summary>What it was asked about is not there any more.</summary>
    Gone,
    /// <summary>It answered, but not with what was asked for.</summary>
    Failed,
}

public sealed class CompanionException(CompanionProblem problem, string message = "", Exception? inner = null) : Exception(message.Length > 0 ? message : problem.ToString(), inner)
{
    public CompanionProblem Problem => problem;
}

/// <summary>
/// The phone's end: finds the EVE Console it is paired with at whichever of its addresses answers, makes sure it is that
/// one, and asks it things.
///
/// <para>⚠️ Nothing is said to anyone who has not first proved, in the TLS handshake, that they hold the key from the code on
/// the PC's screen. No authority vouches for it and none is asked, so nobody else can, whether on the network or passing the
/// messages along.</para>
/// </summary>
public sealed class CompanionClient : IDisposable
{
    /// <summary>For all of the addresses together; they are tried at once.</summary>
    private static readonly TimeSpan ConnectWithin = TimeSpan.FromSeconds(8);

    private readonly IDeviceKey _key;
    private readonly HttpClient _http;
    /// <summary>For the question that is left open.</summary>
    private readonly HttpClient _patient;
    private readonly SemaphoreSlim _signIn = new(1, 1);
    private string? _token;

    public CompanionClient(PairedServer server, IDeviceKey key)
    {
        Server = server;
        _key   = key;
        _http    = Http(server.Key.Equals, () => Server.Info.Addresses);
        _patient = Http(server.Key.Equals, () => Server.Info.Addresses);
        _patient.Timeout = Timeout.InfiniteTimeSpan;
    }

    public PairedServer Server { get; private set; }

    /// <summary>It moved, was renamed or changed its language: worth keeping. On whichever thread asked.</summary>
    public event Action<PairedServer>? ServerChanged;

    public void Dispose()
    {
        _http.Dispose();
        _patient.Dispose();
        _signIn.Dispose();
    }

    /// <summary>Has this phone let in, with the code on the PC's screen.</summary>
    public static async Task<PairedServer> PairAsync(PairingLink link, IDeviceKey key, string deviceName, string platform, CancellationToken ct = default)
    {
        using var http = Http(link.Key.Equals, () => link.Addresses);
        var reply = await SendAsync(http, HttpMethod.Post, CompanionApi.Pair, null,
            new PairRequest(link.Secret, deviceName, platform, Convert.ToBase64String(key.PublicKey)), CompanionJson.Default.PairRequest, CompanionJson.Default.PairReply, ct).ConfigureAwait(false);
        return Paired(link.Key, reply, link.Addresses);
    }

    /// <summary>What is kept of a PC that let this phone in. The address that has just worked is worth keeping, whatever the PC thinks its addresses are.</summary>
    internal static PairedServer Paired(string key, PairReply reply, IReadOnlyList<string> worked) =>
        new(key, reply.DeviceId, reply.Server with { Addresses = [.. reply.Server.Addresses.Concat(worked).Distinct(StringComparer.OrdinalIgnoreCase)] });

    public Task<OverviewReply> OverviewAsync(int hours, CancellationToken ct = default) =>
        AskAsync<object, OverviewReply>(HttpMethod.Get, $"{CompanionApi.Overview}?hours={hours}", null, null, CompanionJson.Default.OverviewReply, ct);

    /// <summary>Rid of an alert, here and on the PC.</summary>
    public Task DismissAlertAsync(string key, CancellationToken ct = default) =>
        AskAsync<DismissRequest, object>(HttpMethod.Post, CompanionApi.DismissAlert, new(key), CompanionJson.Default.DismissRequest, null, ct);

    /// <summary>Which screens this EVE Console has for a phone.</summary>
    public Task<MenuReply> MenuAsync(CancellationToken ct = default) =>
        AskAsync<object, MenuReply>(HttpMethod.Get, CompanionApi.Screens, null, null, CompanionJson.Default.MenuReply, ct);

    public Task<ScreenReply> ScreenAsync(string screen, ScreenAsk ask, CancellationToken ct = default)
    {
        var query = new List<string>();
        if (ask.Show is { Length: > 0 } show) query.Add("show=" + Uri.EscapeDataString(show));
        if (ask.Find is { Length: > 0 } find) query.Add("find=" + Uri.EscapeDataString(find));
        if (ask.Page is { Length: > 0 } page) query.Add("page=" + Uri.EscapeDataString(page));
        foreach (var (what, picked) in ask.Picks ?? new Dictionary<string, string>()) query.Add("pick=" + Uri.EscapeDataString($"{what}:{picked}"));
        if (ask.Fresh) query.Add("fresh=1");
        return AskAsync<object, ScreenReply>(HttpMethod.Get, $"{CompanionApi.Screens}/{Uri.EscapeDataString(screen)}{(query.Count > 0 ? "?" + string.Join('&', query) : "")}",
            null, null, CompanionJson.Default.ScreenReply, ct);
    }

    /// <summary>Does something to what is on a screen.</summary>
    public Task<ActReply> ActAsync(string screen, ActRequest act, CancellationToken ct = default) =>
        AskAsync(HttpMethod.Post, $"{CompanionApi.Screens}/{Uri.EscapeDataString(screen)}", act, CompanionJson.Default.ActRequest, CompanionJson.Default.ActReply, ct);

    /// <summary>One of a screen's pictures, as a file has it.</summary>
    /// <param name="whole">As it is, and not made small.</param>
    public Task<byte[]> ImageAsync(string screen, string of, bool whole, CancellationToken ct = default) =>
        InSessionAsync(token => SendAsync(_http, HttpMethod.Get, $"{CompanionApi.Screens}/{Uri.EscapeDataString(screen)}/{CompanionApi.Image}?of={Uri.EscapeDataString(of)}{(whole ? "&whole=1" : "")}",
            token, null, async content => await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), ct), ct);

    /// <summary>What happened since. ⚠️ Answered when something does, or after <see cref="CompanionApi.LongestWait"/>.</summary>
    /// <param name="since">From the last answer, or null to be told from now on.</param>
    public async Task<NewsReply> NewsAsync(string? since, NotifyWishes about, CancellationToken ct = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // A connection that died without saying so must not be waited on for ever.
        stop.CancelAfter(CompanionApi.LongestWait + TimeSpan.FromMinutes(1));
        try
        {
            return await AskAsync<object, NewsReply>(HttpMethod.Get, $"{CompanionApi.News}?alarms={(about.Alarms ? 1 : 0)}&messages={(about.Messages ? 1 : 0)}&all={(about.AllAlarms ? 1 : 0)}{(since is null ? "" : "&since=" + Uri.EscapeDataString(since))}",
                null, null, CompanionJson.Default.NewsReply, stop.Token, _patient).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new CompanionException(CompanionProblem.Unreachable, inner: ex); }
    }

    public Task AnswerNewsAsync(string id, CancellationToken ct = default) =>
        AskAsync<NewsAnswer, object>(HttpMethod.Post, CompanionApi.News, new(id), CompanionJson.Default.NewsAnswer, null, ct);

    /// <summary>Off the PC's list, from here.</summary>
    public Task LeaveAsync(CancellationToken ct = default) =>
        AskAsync<object, object>(HttpMethod.Delete, CompanionApi.Device, null, null, null, ct);

    // ── The session ──────────────────────────────────────────────────────────

    /// <summary>⚠️ A session is one process's: when another PC or the background service takes over answering, it knows nothing of it. So one refusal
    /// is a reason to open another, and only a second is a refusal.</summary>
    private Task<TReply> AskAsync<TBody, TReply>(
        HttpMethod method, string path, TBody? body, JsonTypeInfo<TBody>? bodyType, JsonTypeInfo<TReply>? replyType, CancellationToken ct, HttpClient? through = null)
        where TBody : class where TReply : class =>
        InSessionAsync(token => SendAsync(through ?? _http, method, path, token, body, bodyType, replyType, ct), ct);

    private async Task<TReply> InSessionAsync<TReply>(Func<string, Task<TReply>> ask, CancellationToken ct)
    {
        var token = _token ?? await SignInAsync(null, ct).ConfigureAwait(false);
        try { return await ask(token).ConfigureAwait(false); }
        catch (NoSessionException)
        {
            token = await SignInAsync(token, ct).ConfigureAwait(false);
            try { return await ask(token).ConfigureAwait(false); }
            catch (NoSessionException ex) { throw new CompanionException(CompanionProblem.Failed, inner: ex); }
        }
    }

    /// <param name="ended">The session that turned out to have ended, so that two questions at once open one session and not two.</param>
    private async Task<string> SignInAsync(string? ended, CancellationToken ct)
    {
        await _signIn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token is { } other && other != ended) return other;
            _token = null;
            var id = Server.DeviceId;
            var given = await SendAsync(_http, HttpMethod.Post, CompanionApi.Challenge, null, new ChallengeRequest(id),
                CompanionJson.Default.ChallengeRequest, CompanionJson.Default.ChallengeReply, ct).ConfigureAwait(false);
            var signature = Convert.ToBase64String(_key.Sign(CompanionApi.ToSign(Server.Key, id, given.Challenge)));
            var opened = await SendAsync(_http, HttpMethod.Post, CompanionApi.Session, null, new SessionRequest(id, given.Challenge, signature),
                CompanionJson.Default.SessionRequest, CompanionJson.Default.SessionReply, ct).ConfigureAwait(false);
            Learn(opened.Server);
            return _token = opened.Token;
        }
        catch (NoSessionException ex) { throw new CompanionException(CompanionProblem.Failed, inner: ex); }
        finally { _signIn.Release(); }
    }

    private void Learn(ServerInfo info)
    {
        // An address typed on the PC for use away from home is among its addresses; one that only the code had is kept last.
        info = info with { Addresses = [.. info.Addresses.Concat(Server.Info.Addresses).Distinct(StringComparer.OrdinalIgnoreCase).Take(8)] };
        if (info.Name == Server.Info.Name && info.Language == Server.Info.Language && info.Version == Server.Info.Version
            && info.Addresses.SequenceEqual(Server.Info.Addresses)) return;
        Server = Server with { Info = info };
        ServerChanged?.Invoke(Server);
    }

    // ── One question ─────────────────────────────────────────────────────────

    private sealed class NoSessionException : Exception;

    internal static Task<TReply> SendAsync<TBody, TReply>(
        HttpClient http, HttpMethod method, string path, string? token, TBody? body, JsonTypeInfo<TBody>? bodyType, JsonTypeInfo<TReply>? replyType, CancellationToken ct)
        where TBody : class where TReply : class =>
        SendAsync(http, method, path, token, body is null ? null : JsonContent.Create(body, bodyType!),
            async content => replyType is null ? null! : await content.ReadFromJsonAsync(replyType, ct).ConfigureAwait(false) ?? throw new CompanionException(CompanionProblem.Failed), ct);

    private static async Task<TReply> SendAsync<TReply>(HttpClient http, HttpMethod method, string path, string? token, HttpContent? body, Func<HttpContent, Task<TReply>> read, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = body;
        try
        {
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw await RefusalAsync(response, ct).ConfigureAwait(false);
            return await read(response.Content).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            if (ex.InnerException is CompanionException known) throw known;
            throw new CompanionException(ex is JsonException ? CompanionProblem.Failed : CompanionProblem.Unreachable, ex.Message, ex);
        }
    }

    private static async Task<Exception> RefusalAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var error = "";
        try { error = (await response.Content.ReadFromJsonAsync(CompanionJson.Default.ErrorReply, ct).ConfigureAwait(false))?.Error ?? ""; }
        catch (JsonException) { /* NOSONAR - an answer with no reason in it; the status is all there is */ }
        return error switch
        {
            CompanionErrors.NoSession     => new NoSessionException(),
            CompanionErrors.BadCode       => new CompanionException(CompanionProblem.BadCode),
            CompanionErrors.UnknownDevice => new CompanionException(CompanionProblem.Removed),
            CompanionErrors.TooMany       => new CompanionException(CompanionProblem.TooMany),
            CompanionErrors.Gone          => new CompanionException(CompanionProblem.Gone),
            _                             => new CompanionException(CompanionProblem.Failed, $"{(int)response.StatusCode} {error}".Trim()),
        };
    }

    // ── The connection ───────────────────────────────────────────────────────

    /// <summary>What a server's public key is known by.</summary>
    public static string KeyOf(byte[] publicKey) => Base64Url.EncodeToString(SHA256.HashData(publicKey));

    /// <param name="isRight">Whether a server with that key is the one asked for.</param>
    /// <summary>
    /// ⚠️ "http" and yet encrypted: the connection handed to it is already TLS, made and checked in <see cref="ConnectAsync"/>. It is done
    /// there because which of the addresses is the right one is only known once the other end has shown its key: at another house,
    /// 192.168.1.20 is somebody else's printer.
    /// </summary>
    internal static HttpClient Http(Func<string, bool> isRight, Func<IReadOnlyList<string>> addresses) => new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) => await ConnectAsync(isRight, addresses(), ct).ConfigureAwait(false),
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli,
        // A phone goes from Wi-Fi to mobile and back; a connection from before that is dead without saying so.
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
    })
    {
        BaseAddress = new Uri("http://eveconsole/"),
        Timeout = TimeSpan.FromSeconds(45),
    };

    private static async Task<Stream> ConnectAsync(Func<string, bool> isRight, IReadOnlyList<string> addresses, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(ConnectWithin);
        var tries = addresses.Select(a => PairingLink.ReadAddress(a) is var (host, port) ? TryAsync(isRight, host, port, stop.Token) : null).OfType<Task<Stream>>().ToList();
        Exception? last = null, stranger = null;
        while (tries.Count > 0)
        {
            var done = await Task.WhenAny(tries).ConfigureAwait(false);
            tries.Remove(done);
            try
            {
                var stream = await done.ConfigureAwait(false);
                await stop.CancelAsync().ConfigureAwait(false);
                foreach (var late in tries) _ = DropAsync(late);
                return stream;
            }
            catch (CompanionException ex) { stranger = ex; }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException) { last = ex; }
        }
        ct.ThrowIfCancellationRequested();
        throw stranger ?? new CompanionException(CompanionProblem.Unreachable, inner: last);

        static async Task DropAsync(Task<Stream> late)
        {
            try { await (await late.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or CompanionException) { /* NOSONAR - not needed, and not there */ }
        }
    }

    private static async Task<Stream> TryAsync(Func<string, bool> isRight, string host, int port, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        SslStream? tls = null;
        var stranger = false;
        try
        {
            await socket.ConnectAsync(host, port, ct).ConfigureAwait(false);
            tls = new SslStream(new NetworkStream(socket, ownsSocket: true));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "eveconsole",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                // Whose key it is, and nothing else: the certificate around it is made up on the spot.
                RemoteCertificateValidationCallback = (_, shown, _, _) => !(stranger = shown is null || !isRight(KeyOf(shown))),
            }, ct).ConfigureAwait(false);
            return tls;
        }
        catch (Exception ex)
        {
            if (tls is not null) await tls.DisposeAsync().ConfigureAwait(false);
            socket.Dispose();
            if (stranger) throw new CompanionException(CompanionProblem.NotTheSame, inner: ex);
            throw;
        }
    }

    private static string KeyOf(X509Certificate shown)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(shown.GetRawCertData());
        return KeyOf(certificate.PublicKey.ExportSubjectPublicKeyInfo());
    }
}
