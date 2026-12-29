using System.Collections.Concurrent;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EveConsole.Companion;

/// <summary>
/// What the phone app asks, over the home network or the user's own VPN. Off until it is turned on in Settings. <see cref="CompanionRelay"/>
/// has it answer phones that come through a server as well.
///
/// <para>⚠️ Unlike the MCP server it listens on every address of this PC, so anything on the same network can knock. What
/// stands in front of it: everything is encrypted, with a key the phone was shown on this PC's screen; a phone is let in only by a code
/// on that screen, once and for minutes; and after that it signs with a key that never leaves it. Nothing but being an EVE Console
/// is told to anybody else.</para>
/// </summary>
public sealed class CompanionServer(CompanionSettings settings, CompanionIdentity identity, CompanionDevices devices, CompanionFeed feed, CompanionNews news, CompanionCompare compare, CompanionAway away, IEnumerable<ICompanionScreen> screens, AppErrorLogger errors)
    : LocalServer(errors)
{
    private const int MaxBody = 64 * 1024;
    private const string DeviceItem = "device";
    /// <summary>⚠️ Of one address, so that a stranger who opens all there are does not shut the phones out. A phone has two or three.</summary>
    private const int MostConnectionsEach = 16;

    /// <summary>Wrong codes and signatures from one address in a minute, after which it is not listened to for the rest of it.</summary>
    internal int RefusalsAMinute { get; init; } = 10;
    /// <summary>For the checks, so that no firewall asks the person at the PC about them.</summary>
    internal bool OnlyThisPc { get; set; }
    /// <summary>Questions of one phone in a minute.</summary>
    internal int QuestionsAMinute { get; init; } = 120;
    internal TimeSpan NewsWait { get; init; } = CompanionApi.LongestWait;

    private readonly CompanionSessions _sessions = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _connections = new(StringComparer.Ordinal);
    /// <summary>The question for news that each phone has open.</summary>
    private readonly Dictionary<string, CancellationTokenSource> _open = new(StringComparer.Ordinal);
    private MinuteLimit? _refused, _asked;
    private MinuteLimit Refusals  => _refused ??= new(RefusalsAMinute);
    private MinuteLimit Questions => _asked ??= new(QuestionsAMinute);
    /// <summary>Of their own: a conversation full of pictures asks for dozens at once, and must not use up what its screens may ask.</summary>
    private readonly MinuteLimit _images = new(240);
    private readonly SemaphoreSlim _imagesAtOnce = new(4, 4);
    /// <summary>The longer side of a picture as a list of them shows it, in pixels.</summary>
    private const int SmallImage = 960;
    private string _key = "";

    protected override int WantedPort => settings.Enabled ? settings.Port : 0;

    protected override void Listen(Action wake, bool on)
    {
        if (on) { settings.Changed += wake; identity.Renewed += BuildAgain; }
        else    { settings.Changed -= wake; identity.Renewed -= BuildAgain; }
    }

    /// <summary>What a phone keeps of this EVE Console.</summary>
    private async Task<ServerInfo> InfoAsync(string deviceId, CancellationToken ct) =>
        new(Environment.MachineName, settings.Addresses(), Languages.Active.Code, AppVersion.Number, await away.WayAsync(deviceId, ct).ConfigureAwait(false));

    protected override Task<IHost> BuildAsync(int port, CancellationToken ct) => BuildAsync((k, secured) =>
    {
        if (OnlyThisPc) k.Listen(IPAddress.Loopback, port, secured);
        else k.ListenAnyIP(port, secured);
    }, null, ct);

    /// <summary>The same server for connections that come some other way. ⚠️ It lets no phone in: that is done in front of the PC.</summary>
    internal Task<IHost> BuildAwayAsync(RelayTransport through, CancellationToken ct) => BuildAsync((k, secured) => k.Listen(through.EndPoint, secured), through, ct);

    private async Task<IHost> BuildAsync(Action<KestrelServerOptions, Action<ListenOptions>> listen, RelayTransport? through, CancellationToken ct)
    {
        var certificate = await identity.CertificateAsync(ct).ConfigureAwait(false);
        _key       = CompanionClient.KeyOf(certificate.PublicKey.ExportSubjectPublicKeyInfo());

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, EnvironmentName = Environments.Production });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        // Lists of hundreds of rows, over a phone's connection. Nothing secret is among them beside what somebody else may choose, which is
        // what makes compressing under encryption a risk elsewhere.
        builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
        builder.WebHost.UseKestrelHttpsConfiguration();
        if (through is not null) builder.Services.AddSingleton<Microsoft.AspNetCore.Connections.IConnectionListenerFactory>(through);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = MaxBody;
            k.Limits.MaxConcurrentConnections = 256;
            // Longer than a phone keeps one it has no use for, so that it is never cut off as it asks.
            k.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(45);
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            listen(k, Secured);
        });
        void Secured(ListenOptions o)
        {
            o.Protocols = HttpProtocols.Http1;
            o.Use(next => async connection =>
            {
                var from = (connection.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
                lock (_connections)
                {
                    var open = _connections.GetValueOrDefault(from);
                    if (open >= MostConnectionsEach) { connection.Abort(); return; }
                    _connections[from] = open + 1;
                }
                try { await next(connection).ConfigureAwait(false); }
                finally { lock (_connections) if (--_connections[from] == 0) _connections.Remove(from); }
            });
            o.UseHttps(https =>
            {
                https.ServerCertificate = certificate;
                https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                https.HandshakeTimeout = TimeSpan.FromSeconds(10);
            });
        }

        var app = builder.Build();
        app.Lifetime.ApplicationStopped.Register(certificate.Dispose);
        app.UseResponseCompression();
        app.Use(AnswerAsync);
        app.MapGet(CompanionApi.Hello, http => SayAsync(http, new HelloReply("eve-console", 1), CompanionJson.Default.HelloReply));
        if (through is null) MapLettingIn(app);
        app.MapPost(CompanionApi.Challenge, ChallengeAsync);
        app.MapPost(CompanionApi.Session, SessionAsync);

        Known(app, HttpMethods.Delete, CompanionApi.Device, async (http, device) =>
        {
            await devices.RemoveAsync(device.Id, http.RequestAborted).ConfigureAwait(false);
            _sessions.End(device.Id);
        });
        Known(app, HttpMethods.Get, CompanionApi.Overview, async (http, _) =>
        {
            var hours = int.TryParse(http.Request.Query["hours"], System.Globalization.CultureInfo.InvariantCulture, out var asked) ? asked : 24;
            await SayAsync(http, await feed.OverviewAsync(hours, http.RequestAborted).ConfigureAwait(false), CompanionJson.Default.OverviewReply).ConfigureAwait(false);
        });
        Known(app, HttpMethods.Post, CompanionApi.DismissAlert, async (http, _) =>
        {
            var asked = await ReadAsync(http, CompanionJson.Default.DismissRequest).ConfigureAwait(false);
            if (!await feed.DismissAlertAsync(asked.Key, http.RequestAborted).ConfigureAwait(false)) throw new RefusedException(CompanionErrors.BadRequest);
        });
        Known(app, HttpMethods.Get, CompanionApi.Screens, (http, _) =>
            SayAsync(http, new MenuReply([.. _screens.Select(s => new MenuEntry(s.Id, s.Name, s.Icon, s.Short, s.Heading))]), CompanionJson.Default.MenuReply));
        Known(app, HttpMethods.Get, CompanionApi.Screens + "/{id}", async (http, _) =>
        {
            var q = http.Request.Query;
            var ask = new ScreenAsk(Asked(q["show"]), Asked(q["find"]), Asked(q["page"]), q["fresh"] == "1", Picked(q["pick"]));
            await SdeNames.EnsureLoadedAsync(http.RequestAborted).ConfigureAwait(false);
            await SayAsync(http, await Screen(http).ShowAsync(ask, http.RequestAborted).ConfigureAwait(false), CompanionJson.Default.ScreenReply).ConfigureAwait(false);
        });
        Known(app, HttpMethods.Post, CompanionApi.Screens + "/{id}", async (http, _) =>
        {
            var act = await ReadAsync(http, CompanionJson.Default.ActRequest).ConfigureAwait(false);
            await SayAsync(http, await Screen(http).ActAsync(act, http.RequestAborted).ConfigureAwait(false), CompanionJson.Default.ActReply).ConfigureAwait(false);
        });
        Known(app, HttpMethods.Get, CompanionApi.Screens + "/{id}/" + CompanionApi.Image, async (http, _) =>
        {
            if (Asked(http.Request.Query["of"]) is not { } of) throw new GoneException();
            byte[] image;
            await _imagesAtOnce.WaitAsync(http.RequestAborted).ConfigureAwait(false);
            try
            {
                image = await Screen(http).ImageAsync(of, http.RequestAborted).ConfigureAwait(false) ?? throw new GoneException();
                if (http.Request.Query["whole"] != "1") image = ChatPictures.Smaller(image, SmallImage);
            }
            finally { _imagesAtOnce.Release(); }
            http.Response.ContentType   = "application/octet-stream";
            http.Response.ContentLength = image.Length;
            await http.Response.Body.WriteAsync(image, http.RequestAborted).ConfigureAwait(false);
        }, waits: true, counted: _images);
        Known(app, HttpMethods.Get, CompanionApi.News, async (http, device) =>
        {
            var q = http.Request.Query;
            // ⚠️ Until the server stops as well: turned off in Settings, it would otherwise wait for every phone's question to end.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, app.Lifetime.ApplicationStopping);
            CancellationTokenSource? older;
            lock (_open)
            {
                older = _open.GetValueOrDefault(device.Id);
                _open[device.Id] = stop;
                // One for each phone. It asks again when it has lost the one before, which here still looks open.
                older?.Cancel();
            }
            NewsReply reply;
            try { reply = await news.SinceAsync(Asked(q["since"]), new(q["alarms"] == "1", q["messages"] == "1", q["all"] == "1", q["alerts"] == "1"), NewsWait, stop.Token).ConfigureAwait(false); }
            finally { lock (_open) if (_open.GetValueOrDefault(device.Id) == stop) _open.Remove(device.Id); }
            // Minutes have passed: a phone taken off the list meanwhile is told nothing more.
            if (await devices.FindAsync(device.Id, http.RequestAborted).ConfigureAwait(false) is null) throw new RefusedException(CompanionErrors.UnknownDevice);
            await SayAsync(http, reply, CompanionJson.Default.NewsReply).ConfigureAwait(false);
        }, waits: true);
        Known(app, HttpMethods.Post, CompanionApi.News, async (http, _) =>
        {
            var asked = await ReadAsync(http, CompanionJson.Default.NewsAnswer).ConfigureAwait(false);
            if (!await news.AnswerAsync(asked.Id).ConfigureAwait(false)) throw new GoneException();
        });
        return app;
    }

    private void MapLettingIn(WebApplication app)
    {
        app.MapPost(CompanionApi.Pair, PairAsync);
        app.MapPost(CompanionApi.Compare, CompareAsync);
        app.MapPost(CompanionApi.CompareNumber, async http =>
        {
            var asked = await ReadAsync(http, CompanionJson.Default.CompareNumber).ConfigureAwait(false);
            await SayAsync(http, await compare.NumberAsync(asked, http.RequestAborted).ConfigureAwait(false), CompanionJson.Default.CompareNumber).ConfigureAwait(false);
        });
        app.MapPost(CompanionApi.CompareWait, async http =>
        {
            var asked = await ReadAsync(http, CompanionJson.Default.CompareWait).ConfigureAwait(false);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, app.Lifetime.ApplicationStopping);
            var id = await compare.WaitAsync(asked.Id, stop.Token).ConfigureAwait(false);
            await SayAsync(http, new PairReply(id, await InfoAsync(id, stop.Token).ConfigureAwait(false)), CompanionJson.Default.PairReply).ConfigureAwait(false);
            LetIn?.Invoke();
        });
    }

    // ── Its screens ──────────────────────────────────────────────────────────

    private readonly List<ICompanionScreen> _screens = [.. screens];

    private ICompanionScreen Screen(HttpContext http) => _screens.Find(s => s.Id == http.Request.RouteValues["id"] as string) ?? throw new GoneException();

    /// <summary>"from:60000001", as often as there is something to pick.</summary>
    private static Dictionary<string, string> Picked(Microsoft.Extensions.Primitives.StringValues picks)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pick in picks.Take(MostPicks))
            if (Asked(pick)?.Split(':', 2) is [{ Length: > 0 } what, { Length: > 0 } picked]) all[what] = picked;
        return all;
    }
    private const int MostPicks = 10;

    /// <summary>Something short, or nothing.</summary>
    private static string? Asked(Microsoft.Extensions.Primitives.StringValues text) => text.ToString().Trim() is { Length: > 0 and <= 200 } asked ? asked : null;

    // ── Who is asking ────────────────────────────────────────────────────────

    /// <summary>What only a phone on the list is answered.</summary>
    /// <param name="waits">Left open until there is something to say, beside whatever else the phone asks.</param>
    /// <param name="counted">Among what, when not among the phone's other questions.</param>
    private void Known(WebApplication app, string method, string path, Func<HttpContext, CompanionDevice, Task> answer, bool waits = false, MinuteLimit? counted = null) =>
        app.MapMethods(path, [method], async http =>
        {
            const string scheme = "Bearer ";
            var header = http.Request.Headers.Authorization.ToString();
            if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) || _sessions.Find(header[scheme.Length..].Trim()) is not var (id, told)
                // The way here from elsewhere is told as a session begins: turned on or off since, another has to begin.
                || told != await away.ServerAsync(http.RequestAborted).ConfigureAwait(false))
                throw new RefusedException(CompanionErrors.NoSession);
            // ⚠️ Asked of the database every time: a phone taken off the list, on whichever PC, is turned away from then on.
            if (await devices.FindAsync(id, http.RequestAborted).ConfigureAwait(false) is not { } device)
            {
                _sessions.End(id);
                throw new RefusedException(CompanionErrors.UnknownDevice);
            }
            http.Items[DeviceItem] = id;
            if (!(counted ?? Questions).Take(id)) throw new RefusedException(CompanionErrors.TooMany);
            await devices.SeenAsync(device, http.RequestAborted).ConfigureAwait(false);

            if (waits) { await answer(http, device).ConfigureAwait(false); return; }

            // One at a time for each phone: a dozen heavy screens asked for at once is the PC's own screens waiting.
            var turn = _turns.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
            await turn.WaitAsync(http.RequestAborted).ConfigureAwait(false);
            try { await answer(http, device).ConfigureAwait(false); }
            finally { turn.Release(); }
        });

    private async Task PairAsync(HttpContext http)
    {
        var asked = await ReadAsync(http, CompanionJson.Default.PairRequest).ConfigureAwait(false);
        if (ReadKey(asked.PublicKey) is not { } publicKey) throw new RefusedException(CompanionErrors.BadRequest);
        var device = await devices.LetInAsync(asked.Secret, Named(asked.DeviceName, "Phone"), Named(asked.Platform, "?"), publicKey, http.RequestAborted).ConfigureAwait(false)
            ?? throw new RefusedException(CompanionErrors.BadCode);
        await SayAsync(http, new PairReply(device.Id, await InfoAsync(device.Id, http.RequestAborted).ConfigureAwait(false)), CompanionJson.Default.PairReply).ConfigureAwait(false);
        LetIn?.Invoke();
    }

    private async Task CompareAsync(HttpContext http)
    {
        var asked = await ReadAsync(http, CompanionJson.Default.CompareStart).ConfigureAwait(false);
        if (ReadKey(asked.PublicKey) is not { } publicKey) throw new RefusedException(CompanionErrors.BadRequest);
        var offer = await compare.StartAsync(_key, Named(asked.DeviceName, "Phone"), Named(asked.Platform, "?"), publicKey, http.RequestAborted).ConfigureAwait(false);
        // Each counts as a guess does: who asks again and again is keeping others from it.
        Refusals.Count(http.Connection.RemoteIpAddress?.ToString() ?? "");
        await SayAsync(http, offer, CompanionJson.Default.CompareOffer).ConfigureAwait(false);
    }

    /// <summary>A phone was let in, on whichever thread answered it.</summary>
    public event Action? LetIn;

    private async Task ChallengeAsync(HttpContext http)
    {
        var asked = await ReadAsync(http, CompanionJson.Default.ChallengeRequest).ConfigureAwait(false);
        if (await devices.FindAsync(asked.DeviceId, http.RequestAborted).ConfigureAwait(false) is null) throw new RefusedException(CompanionErrors.UnknownDevice);
        await SayAsync(http, new ChallengeReply(_sessions.Challenge(asked.DeviceId)), CompanionJson.Default.ChallengeReply).ConfigureAwait(false);
    }

    private async Task SessionAsync(HttpContext http)
    {
        var asked = await ReadAsync(http, CompanionJson.Default.SessionRequest).ConfigureAwait(false);
        if (!_sessions.Take(asked.Challenge, asked.DeviceId)) throw new RefusedException(CompanionErrors.NoSession);
        if (await devices.FindAsync(asked.DeviceId, http.RequestAborted).ConfigureAwait(false) is not { } device) throw new RefusedException(CompanionErrors.UnknownDevice);
        if (!Signed(device, CompanionApi.ToSign(_key, device.Id, asked.Challenge), asked.Signature)) throw new RefusedException(CompanionErrors.UnknownDevice);
        var info = await InfoAsync(device.Id, http.RequestAborted).ConfigureAwait(false);
        await SayAsync(http, new SessionReply(_sessions.Open(device.Id, info.Away?.Address), info), CompanionJson.Default.SessionReply).ConfigureAwait(false);
    }

    private static bool Signed(CompanionDevice device, byte[] what, string signature)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(device.PublicKey), out _);
            return key.VerifyData(what, Convert.FromBase64String(signature), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return false; }
    }

    /// <summary>A phone's public key, or null for anything but one of the kind that is asked for.</summary>
    private static byte[]? ReadKey(string text)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(text), out _);
            return key.KeySize == 256 ? key.ExportSubjectPublicKeyInfo() : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }

    /// <summary>⚠️ What a phone calls itself is shown on the PC: one short line of it.</summary>
    private static string Named(string text, string otherwise)
    {
        var line = new string([.. text.Where(c => !char.IsControl(c)).Take(60)]).Trim();
        return line.Length > 0 ? line : otherwise;
    }

    // ── Answers ──────────────────────────────────────────────────────────────

    /// <summary>Around everything: an address that keeps guessing is not listened to, and whatever goes wrong is told to a phone in one word.</summary>
    private async Task AnswerAsync(HttpContext http, RequestDelegate next)
    {
        var from = http.Connection.RemoteIpAddress?.ToString() ?? "";
        if (!Refusals.HasRoom(from)) { http.Response.Headers.Connection = "close"; await RefuseAsync(http, StatusCodes.Status429TooManyRequests, CompanionErrors.TooMany).ConfigureAwait(false); return; }
        try { await next(http).ConfigureAwait(false); }
        catch (RefusedException ex)
        {
            // A session that ended is an everyday thing. A wrong code or an unknown phone is not.
            if (ex.Message is CompanionErrors.BadCode or CompanionErrors.UnknownDevice or CompanionErrors.BadRequest) Refusals.Count(from);
            await RefuseAsync(http, ex.Message switch
            {
                CompanionErrors.NoSession or CompanionErrors.UnknownDevice => StatusCodes.Status401Unauthorized,
                CompanionErrors.BadCode => StatusCodes.Status403Forbidden,
                CompanionErrors.TooMany => StatusCodes.Status429TooManyRequests,
                _ => StatusCodes.Status400BadRequest,
            }, ex.Message).ConfigureAwait(false);
        }
        catch (GoneException) { await RefuseAsync(http, StatusCodes.Status404NotFound, CompanionErrors.Gone).ConfigureAwait(false); }
        catch (OperationCanceledException) { http.Abort(); /* NOSONAR - the phone went away, or the server is being turned off */ }
        catch (Exception ex)
        {
            // ⚠️ From a stranger it counts as a guess: they would otherwise fill the log as fast as they can ask.
            if (!http.Items.ContainsKey(DeviceItem)) Refusals.Count(from);
            Errors.Log(nameof(CompanionServer), http.Request.Path, ex);
            await RefuseAsync(http, StatusCodes.Status500InternalServerError, CompanionErrors.Failed).ConfigureAwait(false);
        }
    }

    private static Task RefuseAsync(HttpContext http, int status, string error)
    {
        if (http.Response.HasStarted) return Task.CompletedTask;
        http.Response.StatusCode = status;
        return SayAsync(http, new ErrorReply(error), CompanionJson.Default.ErrorReply);
    }

    private static Task SayAsync<T>(HttpContext http, T what, JsonTypeInfo<T> type) => http.Response.WriteAsJsonAsync(what, type, cancellationToken: http.RequestAborted);

    private static async Task<T> ReadAsync<T>(HttpContext http, JsonTypeInfo<T> type) where T : class
    {
        try
        {
            var read = await JsonSerializer.DeserializeAsync(http.Request.Body, type, http.RequestAborted).ConfigureAwait(false);
            // ⚠️ What is left out is null, also where the record says it never is.
            if (read is null || type.Properties.Any(p => !p.IsGetNullable && p.Get?.Invoke(read) is null)) throw new RefusedException(CompanionErrors.BadRequest);
            return read;
        }
        catch (Exception ex) when (ex is JsonException or Microsoft.AspNetCore.Http.BadHttpRequestException) { throw new RefusedException(CompanionErrors.BadRequest); }
    }
}
