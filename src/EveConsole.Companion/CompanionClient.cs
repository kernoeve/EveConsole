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
    /// <summary>It never got as far as asking, so asking again another way does nothing twice.</summary>
    internal bool IsUnasked { get; init; }
}

/// <summary>
/// The phone's end: finds the EVE Console it is paired with at whichever of its addresses answers, or through a server when none
/// does and its owner has turned that on, makes sure it is that one, and asks it things.
///
/// <para>⚠️ Nothing is said to anyone who has not first proved, in the TLS handshake, that they hold the key from the code on
/// the PC's screen. No authority vouches for it and none is asked, so nobody else can, whether on the network or passing the
/// messages along.</para>
/// </summary>
public sealed class CompanionClient : IDisposable
{
    /// <summary>For all of the addresses together; they are tried at once.</summary>
    private static readonly TimeSpan ConnectWithin = TimeSpan.FromSeconds(8);
    /// <summary>Through a server: there, on to the PC, and the handshake between the two.</summary>
    private static readonly TimeSpan ConnectAwayWithin = TimeSpan.FromSeconds(15);

    private readonly IDeviceKey _key;

    /// <summary>⚠️ Each with a session of its own: at the other end of the two may be two PCs, and neither knows the other's sessions.</summary>
    private sealed class Way(Func<HttpClient> connect) : IDisposable
    {
        public HttpClient Http { get; } = connect();
        /// <summary>For the question that is left open.</summary>
        public HttpClient Patient { get; } = Endless(connect());
        public SemaphoreSlim SignIn { get; } = new(1, 1);
        public string? Token { get; set; }

        private static HttpClient Endless(HttpClient http)
        {
            http.Timeout = Timeout.InfiniteTimeSpan;
            return http;
        }

        public void Dispose()
        {
            Http.Dispose();
            Patient.Dispose();
            SignIn.Dispose();
        }
    }
    private readonly Way _direct, _away;

    public CompanionClient(PairedServer server, IDeviceKey key)
    {
        Server = server;
        _key   = key;
        _direct = new(() => Http(server.Key.Equals, () => Server.Info.Addresses));
        _away   = new(() => Http(ct => ConnectAwayAsync(server.Key, Server.Info.Away, ct)));
    }

    public PairedServer Server { get; private set; }

    /// <summary>Off for a check that decides itself where the PC is.</summary>
    internal bool Learns { get; init; } = true;

    /// <summary>It moved, was renamed or changed its language: worth keeping. On whichever thread asked.</summary>
    public event Action<PairedServer>? ServerChanged;

    public void Dispose()
    {
        _direct.Dispose();
        _away.Dispose();
        _picking.Dispose();
    }

    // ── Which way ────────────────────────────────────────────────────────────

    /// <summary>What a way at home has before the one through a server is tried as well. When that was the last to work, next to nothing.</summary>
    internal TimeSpan HeadStart { get; init; } = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan ShortHeadStart = TimeSpan.FromMilliseconds(400);
    /// <summary>How long a way that works is used without looking for a better one.</summary>
    internal TimeSpan StayFor { get; init; } = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _picking = new(1, 1);
    private volatile Way? _way;
    private long _pickedAt;

    /// <summary>Whether it is reached through a server now, or was when it last was.</summary>
    public bool IsAway => _way == _away;
    /// <summary>It is reached another way than before. On whichever thread found out.</summary>
    public event Action? WayChanged;

    /// <summary>Finds out anew which way it is reached, if at all.</summary>
    public async Task<bool> LookAsync(CancellationToken ct = default)
    {
        Interlocked.Exchange(ref _pickedAt, 0);
        try
        {
            var way = await PickAsync(ct).ConfigureAwait(false);
            if (Server.Info.Away is null) await HelloAsync(way, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is CompanionException or ObjectDisposedException) { return false; }   // the second when it was left meanwhile
    }

    /// <summary>What answers at all answers this at once. ⚠️ Not waited on for long: a connection whose network is gone is not ended, it falls silent.</summary>
    private static readonly TimeSpan HelloWithin = TimeSpan.FromSeconds(5), HelloAwayWithin = TimeSpan.FromSeconds(15);
    /// <summary>How long a question may go unanswered before the way there is looked at.</summary>
    private static readonly TimeSpan DoubtAfter = TimeSpan.FromSeconds(4);
    /// <summary>The same for the one that is left open. ⚠️ A home that goes silent while the phone stays on its network is announced by nobody.</summary>
    internal TimeSpan DoubtOpenAfter { get; init; } = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan TryAwayEvery = TimeSpan.FromSeconds(1);

    private async Task HelloAsync(Way way, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(way == _away ? HelloAwayWithin : HelloWithin);
        try { await SendAsync<object, HelloReply>(way.Http, HttpMethod.Get, CompanionApi.Hello, null, null, null, CompanionJson.Default.HelloReply, stop.Token).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new CompanionException(CompanionProblem.Unreachable, inner: ex) { IsUnasked = true }; }
    }

    private CancellationTokenSource _here = new();

    /// <summary>The phone is on another network: what is open is dead without knowing it. Whatever waits on it is asked again the way there is now.</summary>
    public void Moved()
    {
        Interlocked.Exchange(ref _pickedAt, 0);
        // Not disposed: questions still hold on to it, and it holds nothing itself.
        Interlocked.Exchange(ref _here, new()).Cancel();
    }

    /// <summary>One question, given up on when nothing answers that way any more.</summary>
    private async Task<TReply> WatchedAsync<TReply>(Way way, Func<CancellationToken, Task<TReply>> ask, bool patient, CancellationToken ct)
    {
        var here = Volatile.Read(ref _here).Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, here);
        var asked = ask(stop.Token);
        try
        {
            while (Server.Info.Away is not null && await Task.WhenAny(asked, Task.Delay(patient ? DoubtOpenAfter : DoubtAfter, stop.Token)).ConfigureAwait(false) != asked && !stop.IsCancellationRequested)
            {
                try { await HelloAsync(way, stop.Token).ConfigureAwait(false); }
                catch (CompanionException) when (!asked.IsCompleted) { await stop.CancelAsync().ConfigureAwait(false); }
                catch (CompanionException) { /* NOSONAR - answered meanwhile */ }
            }
            return await asked.ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _ = asked.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw new CompanionException(CompanionProblem.Unreachable, inner: ex);
        }
    }

    private async Task<Way> PickAsync(CancellationToken ct)
    {
        if (Server.Info.Away is null) { Picked(_direct); return _direct; }
        if (IsGood() is { } still) return still;
        await _picking.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsGood() is { } found) return found;
            var way = await RaceAsync(ct).ConfigureAwait(false);
            Picked(way);
            return way;
        }
        finally { _picking.Release(); }

        Way? IsGood() => _way is { } w && Interlocked.Read(ref _pickedAt) is > 0 and var at && Environment.TickCount64 - at < StayFor.TotalMilliseconds ? w : null;
    }

    private void Picked(Way way)
    {
        Interlocked.Exchange(ref _pickedAt, Math.Max(1, Environment.TickCount64));
        if (_way == way) return;
        var isFirst = _way is null && way == _direct;
        _way = way;
        if (!isFirst) WayChanged?.Invoke();
    }

    /// <summary>Whichever answers first, with the way at home ahead: it is faster, and nobody else is asked for anything.</summary>
    private async Task<Way> RaceAsync(CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var direct = HelloAsync(_direct, stop.Token);
        await Task.WhenAny(direct, Task.Delay(_way == _away ? ShortHeadStart : HeadStart, stop.Token)).ConfigureAwait(false);
        try
        {
            if (direct.IsCompletedSuccessfully) return _direct;
            var away = AwayAsync();
            var first = await Task.WhenAny(direct, away).ConfigureAwait(false);
            if (first.IsCompletedSuccessfully) return first == direct ? _direct : _away;
            var second = first == direct ? away : direct;
            await Task.WhenAny(second).ConfigureAwait(false);
            if (second.IsCompletedSuccessfully) return second == direct ? _direct : _away;
            ct.ThrowIfCancellationRequested();
            // ⚠️ Somebody else's machine at one of its addresses is what any other house has; that the server leads to one is not.
            throw Problems(away).FirstOrDefault(p => p.Problem == CompanionProblem.NotTheSame) ?? Problems(direct).FirstOrDefault()
                ?? new CompanionException(CompanionProblem.Unreachable) { IsUnasked = true };
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            _ = direct.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        // ⚠️ Tried again for as long as home is waited on: one that has just lost its Wi-Fi reaches nothing at all for a moment.
        async Task AwayAsync()
        {
            while (true)
            {
                try { await HelloAsync(_away, stop.Token).ConfigureAwait(false); return; }
                catch (CompanionException ex) when (ex.Problem == CompanionProblem.Unreachable && !direct.IsCompleted) { await Task.Delay(TryAwayEvery, stop.Token).ConfigureAwait(false); }
            }
        }

        static IEnumerable<CompanionException> Problems(Task t) => t.Exception?.InnerExceptions.OfType<CompanionException>() ?? [];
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
        InSessionAsync((way, token, stop) => SendAsync(way.Http, HttpMethod.Get, $"{CompanionApi.Screens}/{Uri.EscapeDataString(screen)}/{CompanionApi.Image}?of={Uri.EscapeDataString(of)}{(whole ? "&whole=1" : "")}",
            token, null, async content => await content.ReadAsByteArrayAsync(stop).ConfigureAwait(false), stop), isSafe: true, patient: false, ct);

    /// <summary>What happened since. ⚠️ Answered when something does, or after <see cref="CompanionApi.LongestWait"/>.</summary>
    /// <param name="since">From the last answer, or null to be told from now on.</param>
    public async Task<NewsReply> NewsAsync(string? since, NotifyWishes about, CancellationToken ct = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // A connection that died without saying so must not be waited on for ever.
        stop.CancelAfter(CompanionApi.LongestWait + TimeSpan.FromMinutes(1));
        try
        {
            return await AskAsync<object, NewsReply>(HttpMethod.Get, $"{CompanionApi.News}?alarms={(about.Alarms ? 1 : 0)}&messages={(about.Messages ? 1 : 0)}&all={(about.AllAlarms ? 1 : 0)}&alerts={(about.Alerts ? 1 : 0)}{(since is null ? "" : "&since=" + Uri.EscapeDataString(since))}",
                null, null, CompanionJson.Default.NewsReply, stop.Token, patient: true).ConfigureAwait(false);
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
        HttpMethod method, string path, TBody? body, JsonTypeInfo<TBody>? bodyType, JsonTypeInfo<TReply>? replyType, CancellationToken ct, bool patient = false)
        where TBody : class where TReply : class =>
        InSessionAsync((way, token, stop) => SendAsync(patient ? way.Patient : way.Http, method, path, token, body, bodyType, replyType, stop), isSafe: method == HttpMethod.Get, patient, ct);

    /// <param name="isSafe">It only looks, so it can be asked twice.</param>
    private async Task<TReply> InSessionAsync<TReply>(Func<Way, string, CancellationToken, Task<TReply>> ask, bool isSafe, bool patient, CancellationToken ct)
    {
        var here = Volatile.Read(ref _here);
        try { return await OnceAsync().ConfigureAwait(false); }
        catch (CompanionException ex) when (ex.Problem is CompanionProblem.Unreachable or CompanionProblem.NotTheSame)
        {
            // The phone has gone somewhere else. Whatever is asked next looks for the way anew, and so does this when nothing is done twice by it.
            Interlocked.Exchange(ref _pickedAt, 0);
            if (!(ex.IsUnasked || isSafe) || (Server.Info.Away is null && here == Volatile.Read(ref _here))) throw;
        }
        return await OnceAsync().ConfigureAwait(false);

        async Task<TReply> OnceAsync()
        {
            var way = await PickAsync(ct).ConfigureAwait(false);
            return await WatchedAsync(way, stop => InSessionAsync(way, (w, token) => ask(w, token, stop), stop), patient, ct).ConfigureAwait(false);
        }
    }

    private async Task<TReply> InSessionAsync<TReply>(Way way, Func<Way, string, Task<TReply>> ask, CancellationToken ct)
    {
        var token = way.Token ?? await SignInAsync(way, null, ct).ConfigureAwait(false);
        try { return await ask(way, token).ConfigureAwait(false); }
        catch (NoSessionException)
        {
            token = await SignInAsync(way, token, ct).ConfigureAwait(false);
            try { return await ask(way, token).ConfigureAwait(false); }
            catch (NoSessionException ex) { throw new CompanionException(CompanionProblem.Failed, inner: ex); }
        }
    }

    /// <param name="ended">The session that turned out to have ended, so that two questions at once open one session and not two.</param>
    private async Task<string> SignInAsync(Way way, string? ended, CancellationToken ct)
    {
        await way.SignIn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (way.Token is { } other && other != ended) return other;
            way.Token = null;
            var id = Server.DeviceId;
            var given = await SendAsync(way.Http, HttpMethod.Post, CompanionApi.Challenge, null, new ChallengeRequest(id),
                CompanionJson.Default.ChallengeRequest, CompanionJson.Default.ChallengeReply, ct).ConfigureAwait(false);
            var signature = Convert.ToBase64String(_key.Sign(CompanionApi.ToSign(Server.Key, id, given.Challenge)));
            var opened = await SendAsync(way.Http, HttpMethod.Post, CompanionApi.Session, null, new SessionRequest(id, given.Challenge, signature),
                CompanionJson.Default.SessionRequest, CompanionJson.Default.SessionReply, ct).ConfigureAwait(false);
            Learn(opened.Server);
            return way.Token = opened.Token;
        }
        catch (NoSessionException ex) { throw new CompanionException(CompanionProblem.Failed, inner: ex); }
        finally { way.SignIn.Release(); }
    }

    private void Learn(ServerInfo info)
    {
        // An address typed on the PC for use away from home is among its addresses; one that only the code had is kept last.
        info = info with { Addresses = [.. info.Addresses.Concat(Server.Info.Addresses).Distinct(StringComparer.OrdinalIgnoreCase).Take(8)] };
        if (!Learns) return;
        if (info.Name == Server.Info.Name && info.Language == Server.Info.Language && info.Version == Server.Info.Version && info.Away == Server.Info.Away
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
    internal static HttpClient Http(Func<string, bool> isRight, Func<IReadOnlyList<string>> addresses) => Http(ct => ConnectAsync(isRight, addresses(), ct));

    private static HttpClient Http(Func<CancellationToken, Task<Stream>> connect) => new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) => await connect(ct).ConfigureAwait(false),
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
        throw stranger ?? new CompanionException(CompanionProblem.Unreachable, inner: last) { IsUnasked = true };

        static async Task DropAsync(Task<Stream> late)
        {
            try { await (await late.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or CompanionException) { /* NOSONAR - not needed, and not there */ }
        }
    }

    private static async Task<Stream> TryAsync(Func<string, bool> isRight, string host, int port, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await socket.ConnectAsync(host, port, ct).ConfigureAwait(false); }
        catch { socket.Dispose(); throw; }
        return await SecureAsync(isRight, new NetworkStream(socket, ownsSocket: true), ct).ConfigureAwait(false);
    }

    private static async Task<Stream> ConnectAwayAsync(string key, AwayWay? way, CancellationToken ct)
    {
        if (way is null) throw new CompanionException(CompanionProblem.Unreachable) { IsUnasked = true };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(ConnectAwayWithin);
        try { return await SecureAsync(key.Equals, await RelayPhone.ConnectAsync(way, key, stop.Token).ConfigureAwait(false), stop.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or AuthenticationException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new CompanionException(CompanionProblem.Unreachable, inner: ex) { IsUnasked = true };
        }
    }

    /// <summary>Encrypted, and with who it was meant to be, or not at all.</summary>
    private static async Task<Stream> SecureAsync(Func<string, bool> isRight, Stream bare, CancellationToken ct)
    {
        var tls = new SslStream(bare);
        var stranger = false;
        try
        {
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
            await tls.DisposeAsync().ConfigureAwait(false);
            if (stranger) throw new CompanionException(CompanionProblem.NotTheSame, inner: ex) { IsUnasked = true };
            throw;
        }
    }

    private static string KeyOf(X509Certificate shown)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(shown.GetRawCertData());
        return KeyOf(certificate.PublicKey.ExportSubjectPublicKeyInfo());
    }
}
