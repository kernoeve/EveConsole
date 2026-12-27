using System.Collections.Concurrent;
using System.Net;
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

/// <summary>
/// The MCP server: lets an AI program on this PC ask EVE Console what the in-app agent can, over HTTP. Off until it is
/// turned on in Settings.
///
/// <para>⚠️ Three things stand in front of it. It listens on this machine's loopback address and no other. It answers
/// only requests addressed to that, from no web page but one on this machine: a site the user happens to have open can
/// send requests to 127.0.0.1 too, and can make its own name point there. And it wants the token of a program let in.</para>
/// </summary>
public sealed class McpServerService(McpSettings settings, McpTools tools, McpCallLog log, AppErrorLogger errors) : LocalServer(errors)
{
    public const string Path = "/mcp";
    private const string ClientId = "mcp-client";
    private const int MaxBody = 1024 * 1024;

    /// <summary>Tool calls a program may make in a minute.</summary>
    internal int CallsAMinute { get; init; } = 60;

    private readonly ConcurrentDictionary<string, Allowance> _allowances = new();

    protected override int WantedPort => settings.Enabled ? settings.Port : 0;

    protected override void Listen(Action wake, bool on)
    {
        if (on) settings.Changed += wake; else settings.Changed -= wake;
    }

    protected override Task<IHost> BuildAsync(int port, CancellationToken ct) => Task.FromResult<IHost>(Build(port));

    // ── The web server ───────────────────────────────────────────────────────

    private WebApplication Build(int port)
    {
        var all = tools.All;

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, EnvironmentName = Environments.Production });
        builder.Logging.ClearProviders();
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
            Errors.Log(nameof(McpServerService), tool.Name, ex);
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
}
