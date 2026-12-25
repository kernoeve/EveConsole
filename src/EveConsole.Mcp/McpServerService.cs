using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text.Json;
using EveConsole.Agent.Tools;
using EveConsole.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace EveConsole.Mcp;

public enum McpState { Off, Starting, Running, PortTaken, Failed }

/// <summary>
/// The MCP server: lets an AI program on this PC ask EVE Console what the in-app agent can, over HTTP. Off until it is
/// turned on in Settings.
///
/// <para>⚠️ Three things stand in front of it. It listens on this machine's loopback address and no other. It answers
/// only requests addressed to that, from no web page but one on this machine: a site the user happens to have open can
/// send requests to 127.0.0.1 too, and can make its own name point there. And it wants the token of a program let in.</para>
/// </summary>
public sealed class McpServerService(McpSettings settings, McpTools tools, McpCallLog log, AppErrorLogger errors) : IDisposable
{
    public const string Path = "/mcp";
    private const string ClientId = "mcp-client";
    private const int MaxBody = 1024 * 1024;

    /// <summary>How often a change made by another process on this PC is looked for.</summary>
    internal TimeSpan Look { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>How long a port that is taken is left before it is tried again.</summary>
    internal TimeSpan Retry { get; init; } = TimeSpan.FromMinutes(1);
    /// <summary>Tool calls a program may make in a minute.</summary>
    internal int CallsAMinute { get; init; } = 60;

    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly ConcurrentDictionary<string, Allowance> _allowances = new();
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private WebApplication? _app;
    private int _port;

    public McpState State { get; private set; }
    /// <summary>Why it failed, in the system's words.</summary>
    public string Problem { get; private set; } = "";
    /// <summary>Raised on whichever thread it changed.</summary>
    public event Action? StateChanged;

    public void Start()
    {
        if (_stop is not null) return;
        _stop = new CancellationTokenSource();
        settings.Changed += Wake;
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    public async Task StopAsync()
    {
        if (_stop is null) return;
        settings.Changed -= Wake;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stop.Dispose();
        _stop = null;
    }

    public void Dispose()
    {
        _stop?.Dispose();
        _wake.Dispose();
    }

    private void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* NOSONAR - already told to look */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var wait = Look;
            try { wait = await ApplyAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                errors.Log(nameof(McpServerService), "starting", ex);
                await CloseAsync().ConfigureAwait(false);
                Say(McpState.Failed, ex.Message);
                wait = Retry;
            }

            try { await _wake.WaitAsync(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        await CloseAsync().ConfigureAwait(false);
        Say(McpState.Off);
    }

    /// <summary>Brings the server in line with the settings, and says how long until the next look.</summary>
    private async Task<TimeSpan> ApplyAsync(CancellationToken ct)
    {
        var port = settings.Enabled ? settings.Port : 0;
        if (port == _port && (_app is not null || port == 0)) return Look;

        await CloseAsync().ConfigureAwait(false);
        if (port == 0) { Say(McpState.Off); return Look; }

        Say(McpState.Starting);
        var app = Build(port);
        try
        {
            await app.StartAsync(ct).ConfigureAwait(false);
        }
        // Quietly: the app and a background service on one PC share the settings, and one of them answering is enough.
        catch (IOException ex) when (ex.InnerException is SocketException or Microsoft.AspNetCore.Connections.AddressInUseException)
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Say(McpState.PortTaken);
            return Retry;
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        _app  = app;
        _port = port;
        Say(McpState.Running);
        return Look;
    }

    private async Task CloseAsync()
    {
        var app = _app;
        _app  = null;
        _port = 0;
        if (app is null) return;
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await app.StopAsync(soon.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* NOSONAR - a call still under way is cut off, as it would be by the process ending */ }
        await app.DisposeAsync().ConfigureAwait(false);
    }

    private void Say(McpState state, string problem = "")
    {
        if (State == state && Problem == problem) return;
        (State, Problem) = (state, problem);
        StateChanged?.Invoke();
    }

    // ── The web server ───────────────────────────────────────────────────────

    private WebApplication Build(int port)
    {
        var all = tools.All;

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, EnvironmentName = Environments.Production });
        builder.Logging.ClearProviders();
        // ⚠️ The app has a lifetime of its own. The web host's would take Ctrl+C and a service's stop signal for itself.
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = MaxBody;
            k.Listen(IPAddress.Loopback, port);
        });
        builder.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = "eve-console", Title = "EVE Console", Version = AppVersion.Number };
                o.ServerInstructions = McpTools.Instructions;
            })
            // Nothing is kept between requests, so a program may come and go, and the server restart, unnoticed.
            .WithHttpTransport(o => o.Stateless = true)
            .WithListToolsHandler((_, _) => ValueTask.FromResult(new ListToolsResult { Tools = [.. all.Select(Describe)] }))
            .WithCallToolHandler((request, ct) => CallAsync(all, request, ct))
            .WithListResourcesHandler((_, _) => ValueTask.FromResult(new ListResourcesResult { Resources = [GuideResource] }))
            .WithReadResourceHandler((request, _) => request.Params?.Uri == GuideResource.Uri
                ? ValueTask.FromResult(new ReadResourceResult { Contents = [new TextResourceContents { Uri = GuideResource.Uri, MimeType = GuideResource.MimeType, Text = tools.GuideText }] })
                : throw new ModelContextProtocol.McpProtocolException($"No such resource: {request.Params?.Uri}", ModelContextProtocol.McpErrorCode.InvalidParams));

        var app = builder.Build();
        app.Use(LetInAsync);
        app.MapMcp(Path);
        return app;
    }

    private static readonly Resource GuideResource = new()
    {
        Uri = "eveconsole://database-guide", Name = "database-guide", Title = "EVE Console database guide", MimeType = "text/markdown",
        Description = $"The same text as the {McpTools.GuideName} tool: the tables, what their values mean, and how to value things.",
    };

    private async Task LetInAsync(HttpContext http, RequestDelegate next)
    {
        if (!IsThisMachine(http.Request.Host.Host)
            || (http.Request.Headers.Origin is { Count: > 0 } origin && !(Uri.TryCreate(origin, UriKind.Absolute, out var from) && IsThisMachine(from.Host))))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        const string scheme = "Bearer ";
        var header = http.Request.Headers.Authorization.ToString();
        if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) || settings.Find(header[scheme.Length..].Trim()) is not { } client)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            http.Response.Headers.WWWAuthenticate = "Bearer";
            await http.Response.WriteAsync("EVE Console wants a token here. Make one in its Settings, under MCP Server, and send it as \"Authorization: Bearer <token>\".", http.RequestAborted).ConfigureAwait(false);
            return;
        }

        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, client.Name), new Claim(ClientId, client.Id)], ClientId));
        await next(http).ConfigureAwait(false);
    }

    private static bool IsThisMachine(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));

    // ── The tools ────────────────────────────────────────────────────────────

    private static Tool Describe(IAgentTool tool) => new()
    {
        Name = tool.Name,
        Description = tool.Description,
        InputSchema = JsonSerializer.SerializeToElement(tool.InputSchema),
        Annotations = new ToolAnnotations { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false },
    };

    private async ValueTask<CallToolResult> CallAsync(IReadOnlyList<IAgentTool> all, RequestContext<CallToolRequestParams> request, CancellationToken ct)
    {
        var id = request.User?.FindFirst(ClientId)?.Value;
        if (settings.Clients.FirstOrDefault(c => c.Id == id) is not { } client) return Fail("This program is no longer let in.");
        if (all.FirstOrDefault(t => t.Name == request.Params?.Name) is not { } tool) return Fail($"No such tool: {request.Params?.Name}");

        var allowance = _allowances.GetOrAdd(client.Id, _ => new Allowance());
        if (allowance.WaitSeconds(CallsAMinute) is > 0 and var seconds) return Fail($"Too many calls: {CallsAMinute} a minute are allowed. Try again in {seconds} s.");

        // One at a time for each program: a dozen heavy queries at once is the app's own screens waiting.
        await allowance.Turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var input = JsonSerializer.SerializeToElement(request.Params?.Arguments ?? new Dictionary<string, JsonElement>());
            var text = await new TelemetryToolDecorator(tool, log.For(client)).ExecuteAsync(input, ct).ConfigureAwait(false);
            return new CallToolResult { Content = [new TextContentBlock { Text = text }], IsError = text.StartsWith("{\"error\":", StringComparison.Ordinal) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Log(nameof(McpServerService), tool.Name, ex);
            return Fail((ex is AggregateException { InnerException: { } inner } ? inner : ex).Message);
        }
        finally { allowance.Turn.Release(); }
    }

    private static CallToolResult Fail(string why) => new() { Content = [new TextContentBlock { Text = why }], IsError = true };

    /// <summary>What one program has used of its minute.</summary>
    private sealed class Allowance
    {
        private readonly Queue<DateTimeOffset> _calls = new();
        public SemaphoreSlim Turn { get; } = new(1, 1);

        /// <summary>0, and the call counted, or the seconds until there is room for one.</summary>
        public int WaitSeconds(int most)
        {
            lock (_calls)
            {
                var now = AppClock.UtcNow;
                while (_calls.TryPeek(out var oldest) && now - oldest >= TimeSpan.FromMinutes(1)) _calls.Dequeue();
                if (_calls.Count >= most) return Math.Max(1, (int)Math.Ceiling((_calls.Peek().AddMinutes(1) - now).TotalSeconds));
                _calls.Enqueue(now);
                return 0;
            }
        }
    }

    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
