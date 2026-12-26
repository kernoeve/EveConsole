using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace EveConsole.Tools.FakeEsi;

// ─────────────────────────────────────────────────────────────────────────────
//  The made-up web.
//
//  Put behind every HttpClient the app makes through its factory: each client's primary handler is
//  wrapped, so the app's own handlers (the ESI budget's among them) still run above it, and a
//  request the fake has a route for is answered here, in process. Anything else goes on to the
//  handler that was there, and so fails exactly as it would have without the fake — in the checks,
//  at a closed local proxy port.
//
//  ESI is answered as ESI answers: JSON in its own shapes, X-Pages for paged lists, an ETag, an
//  Expires and a Last-Modified on every answer, the error-limit headers, 304 for an If-None-Match
//  that still matches, 401 for a token it did not issue, 403 for a scope the token lacks or an
//  owner it does not belong to. A check can arm faults (a 5xx, a 420, a 429) for the next calls
//  to a route, and read back every request it was sent.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Who an ESI route belongs to, which decides which tokens it accepts.</summary>
public enum FakeAuth
{
    /// <summary>Public: no token wanted.</summary>
    None,
    /// <summary>The character in the path, signed in as that character.</summary>
    Character,
    /// <summary>The corporation in the path, through a corporation token of one of its members.</summary>
    Corporation,
    /// <summary>The alliance in the path, through a token of a character in it.</summary>
    Alliance,
    /// <summary>Any token the fake issued (structure lookups).</summary>
    AnyToken,
}

/// <summary>One request, as a route sees it.</summary>
public sealed record FakeCall(
    HttpMethod Method,
    string Route,
    IReadOnlyList<string> Args,
    IReadOnlyDictionary<string, string> Query,
    string Body,
    FakeToken? Token,
    DateTimeOffset At)
{
    /// <summary>The path argument at <paramref name="i"/>, as a number.</summary>
    public long Id(int i) => long.Parse(Args[i], CultureInfo.InvariantCulture);

    /// <summary>The request's headers, content headers among them, by name (any case).</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>The body as sent, byte for byte (a signature is over these).</summary>
    public byte[] RawBody { get; init; } = [];

    /// <summary>The address as asked for.</summary>
    public Uri? Uri { get; init; }

    /// <summary>The page asked for; 1 when none was.</summary>
    public int Page => Query.TryGetValue("page", out var p) && int.TryParse(p, CultureInfo.InvariantCulture, out var n) ? n : 1;
}

/// <summary>An answer: a status, a body, and how long ESI would cache it.</summary>
public sealed class FakeResponse
{
    public int Status { get; init; } = 200;
    public string Body { get; init; } = "";
    public int CacheSeconds { get; init; } = 300;
    public int? Pages { get; init; }
    public Dictionary<string, string> Headers { get; } = [];

    /// <summary>A body of bytes (a file download) served in place of <see cref="Body"/>.</summary>
    public byte[]? Bytes { get; init; }

    /// <summary>The body's media type; JSON unless said otherwise.</summary>
    public string ContentType { get; init; } = "application/json";

    /// <summary>The answer is written at once, and gets there only when this is done.</summary>
    public Task? Held { get; init; }

    /// <summary>A file, as a download host serves one: its bytes and a length.</summary>
    public static FakeResponse File(byte[] bytes, string contentType = "application/octet-stream") =>
        new() { Bytes = bytes, ContentType = contentType, CacheSeconds = 0 };

    /// <summary>Text of any kind: a page, a stream of server-sent events, a line-per-record file.</summary>
    public static FakeResponse Text(string body, string contentType = "text/plain", int status = 200) =>
        new() { Status = status, Body = body, ContentType = contentType, CacheSeconds = 0 };

    /// <summary>ESI's own JSON: snake_case names, absent rather than null.</summary>
    public static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy   = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static FakeResponse Json(object value, int cacheSeconds = 300) =>
        new() { Body = JsonSerializer.Serialize(value, Wire), CacheSeconds = cacheSeconds };

    /// <summary>One page of a list ESI pages, with X-Pages saying how many there are.</summary>
    public static FakeResponse Paged<T>(IReadOnlyList<T> all, int pageSize, int page, int cacheSeconds = 300)
    {
        var pages = Math.Max(1, (all.Count + pageSize - 1) / pageSize);
        if (page < 1 || page > pages) return Error(404, "Requested page does not exist!");
        var slice = all.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return new FakeResponse
        {
            Body = JsonSerializer.Serialize(slice, Wire), CacheSeconds = cacheSeconds, Pages = pages,
        };
    }

    /// <summary>ESI's error body: <c>{"error":"…"}</c>.</summary>
    public static FakeResponse Error(int status, string message) =>
        new() { Status = status, Body = JsonSerializer.Serialize(new { error = message }), CacheSeconds = 0 };
}

/// <summary>What the fake was sent, and what it answered.</summary>
public sealed record SeenRequest(
    DateTimeOffset At,
    string Method,
    string Host,
    string Route,
    string PathAndQuery,
    int Status,
    long? Owner,
    long? TokenCharacter,
    string? IfNoneMatch,
    string? ETag,
    bool Faulted,
    string Body);

/// <summary>A wrong answer armed for the next calls to one route.</summary>
public sealed class FakeFault
{
    internal FakeFault(string route, long? owner, Func<FakeResponse> answer, int times)
    {
        Route = route; Owner = owner; Answer = answer; Remaining = times;
    }

    public string Route { get; }
    public long? Owner { get; }
    internal Func<FakeResponse> Answer { get; }
    internal int Remaining;

    private readonly TaskCompletionSource<DateTimeOffset> _fired = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>When it was last served; completes the first time it is.</summary>
    public Task<DateTimeOffset> Fired => _fired.Task;

    internal void MarkFired(DateTimeOffset at) => _fired.TrySetResult(at);
}

public sealed class FakeWeb
{
    public const string EsiHost   = "esi.evetech.net";
    public const string LoginHost = "login.eveonline.com";

    private sealed record Route(string Host, HttpMethod Method, string[] Pattern, string Template, FakeAuth Auth,
                                string? Scope, Func<FakeCall, FakeResponse> Answer);

    private readonly List<Route> _routes = [];
    private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase) { EsiHost, LoginHost };
    private readonly List<FakeFault> _faults = [];
    private readonly ConcurrentQueue<SeenRequest> _seen = new();
    private readonly ConcurrentDictionary<string, int> _unmatched = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private (DateTimeOffset Until, int Remain) _errorWindow;

    public FakeWeb(FakeSso sso) => Sso = sso;

    /// <summary>The sign-in the fake answers for, and the tokens it issued.</summary>
    public FakeSso Sso { get; }

    /// <summary>The clock the fake writes its headers by.</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>Every request a route answered, oldest first.</summary>
    public IReadOnlyList<SeenRequest> Seen => [.. _seen];

    /// <summary>ESI and sign-in paths asked for that no route answers, with how often: handed on, and so
    /// refused like any other request with nowhere to go.</summary>
    public IReadOnlyDictionary<string, int> Unmatched => _unmatched;

    // ── Installing ───────────────────────────────────────────────────────────

    /// <summary>Puts the fake under every named and typed HttpClient the container will make.</summary>
    public void Install(IServiceCollection services) =>
        services.AddSingleton<IHttpMessageHandlerBuilderFilter>(new Filter(this));

    private sealed class Filter(FakeWeb web) : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
        {
            // ⚠️ After the client's own configuration, so a primary handler it set (no redirects,
            // decompression) is the one wrapped and still answers what the fake does not.
            next(builder);
            builder.PrimaryHandler = new Handler(web) { InnerHandler = builder.PrimaryHandler };
        };
    }

    /// <summary>
    /// A handler of the fake's own, for an HttpClient the app makes without its factory (the agent's
    /// providers keep a static one): what the fake has no route for fails at once, as with no network.
    /// </summary>
    public HttpMessageHandler CreateHandler() => new Handler(this) { InnerHandler = new NoNetwork() };

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException($"No route to {request.RequestUri?.Host} (the check's made-up web has none)."));
    }

    private sealed class Handler(FakeWeb web) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            await web.TryAnswerAsync(request, ct).ConfigureAwait(false)
            ?? await base.SendAsync(request, ct).ConfigureAwait(false);
    }

    // ── Routes ───────────────────────────────────────────────────────────────

    /// <summary>
    /// An ESI route. <paramref name="template"/> is the path without a version or slashes at either
    /// end, "{}" for each argument: "characters/{}/skills". Answers both /latest/ and the
    /// version-less new API.
    /// </summary>
    public void Esi(string template, FakeAuth auth, string? scope, Func<FakeCall, FakeResponse> answer) =>
        Map(EsiHost, HttpMethod.Get, template, auth, scope, answer);

    public void EsiPost(string template, FakeAuth auth, string? scope, Func<FakeCall, FakeResponse> answer) =>
        Map(EsiHost, HttpMethod.Post, template, auth, scope, answer);

    public void Map(string host, HttpMethod method, string template, FakeAuth auth, string? scope,
                    Func<FakeCall, FakeResponse> answer)
    {
        lock (_lock)
        {
            _hosts.Add(host);
            _routes.Add(new Route(host, method, template.Split('/', StringSplitOptions.RemoveEmptyEntries), template, auth, scope, answer));
        }
    }

    /// <summary>A route on a host of its own (not ESI): no token wanted, the answer as given.</summary>
    public void Map(string host, HttpMethod method, string template, Func<FakeCall, FakeResponse> answer) =>
        Map(host, method, template, FakeAuth.None, null, answer);

    /// <summary>Takes a host's routes away, for another made-up server to answer there: the first route that matches is the one used.</summary>
    public void Unmap(string host)
    {
        lock (_lock) _routes.RemoveAll(r => string.Equals(r.Host, host, StringComparison.OrdinalIgnoreCase));
    }

    // ── Faults ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Serves <paramref name="answer"/> in place of the route's own for its next
    /// <paramref name="times"/> calls (by <paramref name="owner"/>, when given). Checked before the
    /// token, as a server in trouble would answer.
    /// </summary>
    public FakeFault Arm(string route, long? owner, Func<FakeResponse> answer, int times = 1)
    {
        var fault = new FakeFault(route, owner, answer, times);
        lock (_lock) _faults.Add(fault);
        return fault;
    }

    // ── Answering ────────────────────────────────────────────────────────────

    private async Task<HttpResponseMessage?> TryAnswerAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri;
        if (uri is null || !uri.IsAbsoluteUri) return null;
        bool known;
        lock (_lock) known = _hosts.Contains(uri.Host);
        if (!known) return null;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (uri.Host == EsiHost && segments.Count > 0
            && (segments[0] is "latest" or "dev" or "legacy"
                || (segments[0].Length > 1 && segments[0][0] == 'v' && segments[0][1..].All(char.IsAsciiDigit))))
            segments.RemoveAt(0);

        Route? route;
        var args = new List<string>();
        lock (_lock)
            route = _routes.FirstOrDefault(r => string.Equals(r.Host, uri.Host, StringComparison.OrdinalIgnoreCase)
                                             && r.Method == request.Method && Matches(r.Pattern, segments, args));
        if (route is null)
        {
            _unmatched.AddOrUpdate($"{request.Method} {uri.Host}/{string.Join('/', segments)}", 1, (_, n) => n + 1);
            return null;
        }

        var query = ParseQuery(uri.Query);
        var raw   = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var body  = Encoding.UTF8.GetString(raw);
        var bearer = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } p } ? p : null;
        var token  = bearer is null ? null : Sso.Lookup(bearer);
        var ifNone = request.Headers.IfNoneMatch.FirstOrDefault()?.Tag;
        var now    = Now();
        long? owner = route.Auth is FakeAuth.Character or FakeAuth.Corporation or FakeAuth.Alliance && args.Count > 0
                      && long.TryParse(args[0], CultureInfo.InvariantCulture, out var o) ? o : null;

        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => string.Join(", ", g.SelectMany(h => h.Value)), StringComparer.OrdinalIgnoreCase);
        var call = new FakeCall(request.Method, route.Template, args, query, body, token, now) { Headers = headers, RawBody = raw, Uri = uri };

        FakeResponse answer;
        var faulted = false;
        if (TakeFault(route.Template, owner, now) is { } fault)
        {
            answer  = fault;
            faulted = true;
        }
        else answer = Refusal(route, call, bearer, owner) ?? route.Answer(call);

        var response = Build(answer, route.Host, ifNone, now, out var etag);
        _seen.Enqueue(new SeenRequest(now, request.Method.Method, uri.Host, route.Template, uri.PathAndQuery,
                                      (int)response.StatusCode, owner, token?.CharacterId, ifNone, etag, faulted, body));
        if (answer.Held is { } held) await held.WaitAsync(ct).ConfigureAwait(false);
        return response;
    }

    private FakeResponse? TakeFault(string template, long? owner, DateTimeOffset now)
    {
        lock (_lock)
        {
            var fault = _faults.FirstOrDefault(f => f.Remaining > 0 && f.Route == template
                                                 && (f.Owner is null || f.Owner == owner));
            if (fault is null) return null;
            fault.Remaining--;
            fault.MarkFired(now);
            return fault.Answer();
        }
    }

    /// <summary>What ESI says to a token that may not make this call, or null when it may.</summary>
    private FakeResponse? Refusal(Route route, FakeCall call, string? bearer, long? owner)
    {
        if (route.Auth == FakeAuth.None) return null;
        if (bearer is null) return FakeResponse.Error(401, "Authorization not provided");
        if (call.Token is not { } token) return FakeResponse.Error(401, "authentication failure: token not issued here");
        if (token.ExpiresAt <= call.At) return FakeResponse.Error(401, "token is expired");
        if (route.Scope is { } scope && !token.Scopes.Contains(scope))
            return FakeResponse.Error(403, "token not valid for scope");

        var allowed = route.Auth switch
        {
            FakeAuth.Character   => owner == token.CharacterId && !token.IsCorporation,
            FakeAuth.Corporation => token.IsCorporation && owner == Sso.CorporationOf(token.CharacterId),
            FakeAuth.Alliance    => owner == Sso.AllianceOf(token.CharacterId),
            _                    => true,
        };
        return allowed ? null : FakeResponse.Error(403, "token not valid for this owner");
    }

    private HttpResponseMessage Build(FakeResponse answer, string host, string? ifNoneMatch, DateTimeOffset now, out string? etag)
    {
        etag = null;
        var ok = answer.Status is >= 200 and < 300;
        if (ok && host == EsiHost)
            etag = "\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(answer.Body)))[..20] + "\"";

        HttpResponseMessage response;
        if (etag is not null && ifNoneMatch == etag)
        {
            response = new HttpResponseMessage(HttpStatusCode.NotModified) { Content = new ByteArrayContent([]) };
        }
        else
        {
            response = new HttpResponseMessage((HttpStatusCode)answer.Status)
            {
                Content = answer.Bytes is { } bytes
                    ? new ByteArrayContent(bytes) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(answer.ContentType) } }
                    : new StringContent(answer.Body, Encoding.UTF8, answer.ContentType),
            };
        }

        if (host != EsiHost)
        {
            foreach (var (k, v) in answer.Headers) response.Headers.TryAddWithoutValidation(k, v);
            return response;
        }

        if (etag is not null) response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(etag);
        if (ok)
        {
            // ⚠️ Content headers, as ESI's are read: Expires and Last-Modified are not response headers.
            response.Content.Headers.Expires      = now.AddSeconds(answer.CacheSeconds);
            response.Content.Headers.LastModified = now.AddSeconds(-5);
        }
        if (answer.Pages is { } pages) response.Headers.Add("X-Pages", pages.ToString(CultureInfo.InvariantCulture));
        // ⚠️ The error limit is a window, as on ESI: an answer that spends it (a 420 armed with
        // Remain 0) holds every later answer at that budget until its Reset has passed. Without
        // that, the next good answer's "100 left" told the app the limit was lifted at once.
        if (answer.Headers.TryGetValue("X-Esi-Error-Limit-Remain", out var remainText)
            && answer.Headers.TryGetValue("X-Esi-Error-Limit-Reset", out var resetText)
            && int.TryParse(remainText, CultureInfo.InvariantCulture, out var remain)
            && int.TryParse(resetText, CultureInfo.InvariantCulture, out var reset))
            lock (_lock) _errorWindow = (now.AddSeconds(reset), remain);
        (DateTimeOffset Until, int Remain) window;
        lock (_lock) window = _errorWindow;
        if (!answer.Headers.ContainsKey("X-Esi-Error-Limit-Remain"))
        {
            var held = now < window.Until;
            response.Headers.Add("X-Esi-Error-Limit-Remain", held ? window.Remain.ToString(CultureInfo.InvariantCulture) : "100");
            response.Headers.Add("X-Esi-Error-Limit-Reset",
                held ? Math.Max(1, (int)Math.Ceiling((window.Until - now).TotalSeconds)).ToString(CultureInfo.InvariantCulture) : "60");
        }
        foreach (var (k, v) in answer.Headers) response.Headers.TryAddWithoutValidation(k, v);
        return response;
    }

    /// <summary>Writes every request a route answered, one line each, and the paths none did.</summary>
    public void WriteLog(string path)
    {
        var lines = new List<string>();
        foreach (var s in Seen)
            lines.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{s.At:HH:mm:ss.fff} {s.Status} {s.Method} {s.Host}{s.PathAndQuery} owner={s.Owner} token={s.TokenCharacter}{(s.Faulted ? " (armed fault)" : "")}{(s.Body.Length > 0 ? " body=" + (s.Body.Length > 300 ? s.Body[..300] + "..." : s.Body) : "")}"));
        foreach (var (p, n) in Unmatched) lines.Add($"unmatched {p} x{n}");
        File.WriteAllLines(path, lines);
    }

    private static bool Matches(string[] pattern, List<string> segments, List<string> args)
    {
        args.Clear();
        if (pattern.Length != segments.Count) return false;
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == "{}") { args.Add(Uri.UnescapeDataString(segments[i])); continue; }
            if (!string.Equals(pattern[i], segments[i], StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq < 0) result[Uri.UnescapeDataString(part)] = "";
            else result[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return result;
    }
}
