using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using EveConsole.Mcp;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using static EveConsole.Tools.McpCheck.Checks;

namespace EveConsole.Tools.McpCheck;

/// <summary>The server on a real port, asked over HTTP: by the MCP project's client, and by callers who should not get in.</summary>
internal static class ServerChecks
{
    private static readonly HttpClient Http = new();

    // What the settings page has people paste. Each program names the address in its own way, and a snippet that
    // does not read as the kind of file it is for takes the program's other servers down with it.
    private static void SetupsSay()
    {
        const string url = "http://127.0.0.1:21567/mcp", token = "evec_made-up_token";
        foreach (var setup in McpSetup.All)
        {
            var text = setup.Text(url, token);
            var name = setup.Program.Length > 0 ? setup.Program : "any other program";
            Check($"setup for {name}: the address and the token", text.Contains(url, StringComparison.Ordinal) && text.Contains("Bearer " + token, StringComparison.Ordinal), text);
            Check($"setup for {name}: says where, if there is a where", (setup.Kind is McpSetupKind.File or McpSetupKind.InProgram) == (setup.Where.Length > 0), setup.Where);
            if (!text.StartsWith('{')) continue;
            try
            {
                using var json = JsonDocument.Parse(text);
                var entry = json.RootElement.GetProperty("mcpServers").GetProperty("eve-console");
                Check($"setup for {name}: an entry it can read",
                      entry.TryGetProperty(setup.Program == "Antigravity" ? "serverUrl" : "url", out var at) && at.GetString() == url
                      && entry.GetProperty("headers").GetProperty("Authorization").GetString() == "Bearer " + token, text);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException) { Check($"setup for {name}: an entry it can read", false, ex.Message); }
        }
    }

    public static async Task RunAsync(World w)
    {
        File.Delete(Path.Combine(AppConfig.AppDataDir, "mcp-settings.json"));
        var settings = new McpSettings(w.Get<AppErrorLogger>());
        using var server = new McpServerService(settings, w.Get<McpTools>(), w.Get<McpCallLog>(), w.Get<AppErrorLogger>())
        {
            Look = TimeSpan.FromMilliseconds(100), Retry = TimeSpan.FromMilliseconds(300), CallsAMinute = 25,
        };

        SetupsSay();

        // ── Off, and on ──
        Check("off until it is turned on", !settings.Enabled && settings.Clients.Count == 0);
        settings.SetPort(FreePort());
        server.Start();
        await Task.Delay(400);
        Check("and nothing listens", server.State == LocalServerState.Off && !await AnswersAsync(settings.Port), server.State.ToString());

        settings.SetEnabled(true);
        await UntilAsync(server, LocalServerState.Running);
        Check("turned on, it runs", server.State == LocalServerState.Running, $"{server.State} {server.Problem}");
        Check("on this machine's own address only", !await ReachableFromOutsideAsync(settings.Port));

        // ── Who gets in ──
        var token = settings.AddClient("Example program");
        var file = await File.ReadAllTextAsync(Path.Combine(AppConfig.AppDataDir, "mcp-settings.json"));
        Check("the token is not written down", token.StartsWith("evec_", StringComparison.Ordinal) && !file.Contains(token, StringComparison.Ordinal));

        async Task RefusedAsync(string who, HttpStatusCode want, string? bearer, string? host = null, string? origin = null)
        {
            var got = await StatusAsync(settings.Port, bearer, host, origin);
            Check($"{who}: {(int)want}", got == want, got.ToString());
        }
        await RefusedAsync("no token", HttpStatusCode.Unauthorized, null);
        await RefusedAsync("a wrong token", HttpStatusCode.Unauthorized, "evec_" + new string('0', 64));
        await RefusedAsync("an empty token", HttpStatusCode.Unauthorized, "");
        await RefusedAsync("the token's hash", HttpStatusCode.Unauthorized, settings.Clients[0].TokenHash);
        await RefusedAsync("a name made to point here", HttpStatusCode.Forbidden, token, host: "example.com");
        await RefusedAsync("a page of another site", HttpStatusCode.Forbidden, token, origin: "https://example.com");
        await RefusedAsync("a page with no origin of its own", HttpStatusCode.Forbidden, token, origin: "null");
        await RefusedAsync("the token", HttpStatusCode.OK, token);
        await RefusedAsync("a page on this machine", HttpStatusCode.OK, token, origin: "http://localhost:3000");
        await RefusedAsync("this machine by name", HttpStatusCode.OK, token, host: "localhost");

        // ── What it is offered ──
        await using (var client = await ConnectAsync(settings.Port, token))
        {
            Check("it says who it is", client.ServerInfo is { Name: "eve-console" } who && who.Version == AppVersion.Number, client.ServerInfo?.Version ?? "");
            Check("and what to do first", client.ServerInstructions?.Contains(McpTools.GuideName, StringComparison.Ordinal) == true);

            var tools = await client.ListToolsAsync();
            Check("the tools", tools.Select(t => t.Name).SequenceEqual([McpTools.GuideName, "describe_tables", "query_database", "get_pilot_status", "calculate_production", "calculate_fitting"]),
                string.Join(", ", tools.Select(t => t.Name)));
            Check("all marked as reading only", tools.All(t => t.ProtocolTool.Annotations is { ReadOnlyHint: true, DestructiveHint: false }));
            foreach (var t in tools)
                Check($"{t.Name}: described in under 2 KB", Encoding.UTF8.GetByteCount(t.Description ?? "") is > 40 and < 2048, $"{Encoding.UTF8.GetByteCount(t.Description ?? "")} bytes");

            var guide = await AskAsync(client, McpTools.GuideName);
            Check("the guide lists the tables", !guide.Failed && guide.Text.Contains("Characters", StringComparison.Ordinal) && guide.Text.Length > 10_000, $"{guide.Text.Length} characters");
            Check("and not what is kept back", !guide.Text.Contains("RefreshToken", StringComparison.Ordinal) && !guide.Text.Contains("JabberMessages", StringComparison.Ordinal));
            Check("and says which tools it names are not here", guide.Text.Contains("esi_call and manage_alarms, are that agent's alone", StringComparison.Ordinal));
            var resource = (await client.ListResourcesAsync()).Single();
            Check("the same text as a resource", (await client.ReadResourceAsync(resource.Uri)).Contents.OfType<TextResourceContents>().Single().Text == guide.Text);

            var described = await AskAsync(client, "describe_tables", new { tables = new[] { "Characters", "SlackWebhooks" } });
            Check("a table's columns", !described.Failed && described.Text.Contains("TotalSp", StringComparison.Ordinal), described.Text);
            Check("without the token's", !described.Text.Contains("RefreshToken", StringComparison.Ordinal) && !described.Text.Contains("Url", StringComparison.Ordinal), described.Text);

            var asked = await AskAsync(client, "query_database", new { sql = """SELECT "Name" FROM "Characters" ORDER BY "TotalSp" DESC""" });
            Check("a question answered from the database", !asked.Failed && asked.Text.Contains("Example Pilot", StringComparison.Ordinal), asked.Text);
            var star = await AskAsync(client, "query_database", new { sql = """SELECT * FROM "Characters" """ });
            Check("everything about the characters but the token", !star.Failed && star.Text.Contains("Example Alt", StringComparison.Ordinal) && !star.Text.Contains(World.Secret, StringComparison.Ordinal), star.Text);
            var written = await AskAsync(client, "query_database", new { sql = """SELECT 1; DELETE FROM "Characters" """ });
            Check("a write fails, and is said to have", written.Failed && await w.CharactersAsync() == 2, written.Text);

            var none = await AskAsync(client, "calculate_production", new { items = new[] { new { name = "Nothing By This Name" } } });
            Check("an item there is not: said so", none.Failed && none.Text.Contains("Nothing By This Name", StringComparison.Ordinal), none.Text);
            var nonsense = await AskAsync(client, "calculate_production");
            Check("nothing given: said what to give", nonsense.Failed && nonsense.Text.Contains("items", StringComparison.Ordinal), nonsense.Text);
            var fit = await AskAsync(client, "calculate_fitting", new { eft = "not a fit" });
            Check("not a fit: said so", fit.Failed, fit.Text);
            var status = await AskAsync(client, "get_pilot_status");
            Check("the pilot's status, with nobody online", status.Text.Length > 0, status.Text);
            Check("a tool there is not", (await AskAsync(client, "delete_everything")).Failed);
        }

        // ── On record ──
        await using (var db = await w.OpenAsync())
        {
            List<AgentToolCall> calls = [];
            for (var i = 0; i < 50 && calls.Count < 9; i++)
            {
                await Task.Delay(100);
                calls = await db.AgentToolCalls.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
            }
            var talks = await db.AgentInteractions.AsNoTracking().ToListAsync();
            Check("every call is on record", calls.Count == 9, $"{calls.Count}: {string.Join(", ", calls.Select(c => c.ToolName))}");
            Check("with who made it", talks.Count == calls.Count && talks.All(t => t.Provider == McpCallLog.Provider && t.Model == "Example program" && t.ConversationId == settings.Clients[0].Id));
            Check("the query, and how many rows it gave", calls.Any(c => c.ToolName == "query_database" && c.InputJson.Contains("TotalSp", StringComparison.Ordinal) && c.RowCount == 2));
            Check("not counted among what the agent cost", (await w.Get<UsageHistory>().UsageAsync(AppClock.UtcNow.AddHours(-1), null, 100)).Turns.Count == 0
                && (await w.Get<UsageHistory>().UsageAsync(null, null, 100)).Turns.Count == 0);
            Check("when it was last used", (await w.Get<McpCallLog>().LastUsedAsync()).TryGetValue(settings.Clients[0].Id, out var at) && AppClock.UtcNow - at < TimeSpan.FromMinutes(2));
        }

        // ── No more than allowed ──
        {
            await using var client = await ConnectAsync(settings.Port, settings.AddClient("Example hurry"));
            var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => AskAsync(client, "query_database", new { sql = "SELECT 1 AS x" })));
            Check("25 calls in the minute, and no more", results.Count(r => !r.Failed) == 25, $"{results.Count(r => !r.Failed)}");
            Check("the rest told when to try again", results.Where(r => r.Failed).All(r => r.Text.StartsWith("Too many calls", StringComparison.Ordinal)));
            await using var other = await ConnectAsync(settings.Port, settings.AddClient("Example patience"));
            Check("another program is not held up by it", !(await AskAsync(other, "query_database", new { sql = "SELECT 1 AS x" })).Failed);
        }

        // ── Taken back ──
        {
            await using var client = await ConnectAsync(settings.Port, token);
            settings.RemoveClient(settings.Clients[0].Id);
            await RefusedAsync("a token taken back", HttpStatusCode.Unauthorized, token);
            var said = "";
            try { said = (await AskAsync(client, "query_database", new { sql = "SELECT 1 AS x" })).Failed ? "failed" : "answered"; }
            catch (HttpRequestException ex) { said = ex.StatusCode.ToString()!; }
            Check("also by a program already connected", said != "answered", said);
        }

        // ── Changed while it runs ──
        token = settings.AddClient("Example second");
        var old = settings.Port;
        settings.SetPort(FreePort());
        await UntilAsync(server, LocalServerState.Running, () => AnswersAsync(settings.Port));
        Check("another port: it moves", await StatusAsync(settings.Port, token) == HttpStatusCode.OK && !await AnswersAsync(old));

        using (var squatter = new TcpListener(IPAddress.Loopback, FreePort()))
        {
            squatter.Start();
            settings.SetPort(((IPEndPoint)squatter.LocalEndpoint).Port);
            await UntilAsync(server, LocalServerState.PortTaken);
            Check("a port that is taken: said so", server.State == LocalServerState.PortTaken, server.State.ToString());
            settings.SetEnabled(false);
            await UntilAsync(server, LocalServerState.Off);
            Check("turned off while its port is taken: off", server.State == LocalServerState.Off, server.State.ToString());
            settings.SetEnabled(true);
            await UntilAsync(server, LocalServerState.PortTaken);
            squatter.Stop();
            await UntilAsync(server, LocalServerState.Running);
            Check("and taken up once it is free", await StatusAsync(settings.Port, token) == HttpStatusCode.OK, server.State.ToString());
        }

        // The app and a background service on one PC share the file: this is the other one.
        var elsewhere = new McpSettings(w.Get<AppErrorLogger>());
        Check("another process sees the same", elsewhere.Enabled && elsewhere.Port == settings.Port && elsewhere.Find(token)?.Name == "Example second");
        var theirs = elsewhere.AddClient("Example elsewhere");
        Check("a program let in there gets in here", await StatusAsync(settings.Port, theirs) == HttpStatusCode.OK);
        var (missed, first, second) = (0, FreePort(), FreePort());
        for (var i = 0; i < 300; i++)
        {
            elsewhere.SetPort(settings.Port == first ? second : first);
            if (settings.Port != elsewhere.Port) missed++;
        }
        Check("changes there, one right after another, are all seen here", missed == 0, $"{missed} of 300 missed");
        elsewhere.SetEnabled(false);
        await UntilAsync(server, LocalServerState.Off);
        Check("turned off there: off here", server.State == LocalServerState.Off && !await AnswersAsync(settings.Port), server.State.ToString());

        settings.SetEnabled(true);
        await UntilAsync(server, LocalServerState.Running);
        await File.WriteAllTextAsync(Path.Combine(AppConfig.AppDataDir, "mcp-settings.json"), "{ not json");
        await UntilAsync(server, LocalServerState.Off);
        Check("settings that cannot be read: closed", server.State == LocalServerState.Off && settings.Clients.Count == 0, server.State.ToString());

        settings.SetPort(FreePort());   // back on the default one, which an EVE Console on this machine may have
        settings.SetEnabled(true);
        await UntilAsync(server, LocalServerState.Running);
        var last = settings.Port;
        await server.StopAsync();
        Check("stopped with the app: nothing listens", server.State == LocalServerState.Off && !await AnswersAsync(last));
        await server.StopAsync();   // a second time, as a shutdown may
    }

    // ── Asking ───────────────────────────────────────────────────────────────

    private static Task<ModelContextProtocol.Client.McpClient> ConnectAsync(int port, string token) =>
        ModelContextProtocol.Client.McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"http://127.0.0.1:{port}{McpServerService.Path}"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
        }));

    private static async Task<(string Text, bool Failed)> AskAsync(ModelContextProtocol.Client.McpClient client, string tool, object? input = null)
    {
        var args = input is null ? null : JsonSerializer.SerializeToElement(input).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        var result = await client.CallToolAsync(tool, args);
        return (string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text)), result.IsError == true);
    }

    /// <summary>What a request for the list of tools comes back as.</summary>
    private static async Task<HttpStatusCode> StatusAsync(int port, string? bearer, string? host = null, string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}{McpServerService.Path}");
        request.Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        if (bearer is not null) request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {bearer}");
        if (host is not null) request.Headers.Host = $"{host}:{port}";
        if (origin is not null) request.Headers.TryAddWithoutValidation("Origin", origin);
        using var response = await Http.SendAsync(request);
        return response.StatusCode;
    }

    private static async Task<bool> AnswersAsync(int port, IPAddress? at = null)
    {
        using var tcp = new TcpClient();
        try { await tcp.ConnectAsync(at ?? IPAddress.Loopback, port).WaitAsync(TimeSpan.FromSeconds(3)); return true; }
        catch (Exception ex) when (ex is SocketException or TimeoutException) { return false; }
    }

    private static async Task<bool> ReachableFromOutsideAsync(int port)
    {
        foreach (var own in (await Dns.GetHostAddressesAsync(Dns.GetHostName())).Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)))
            if (await AnswersAsync(port, own)) return true;
        return false;
    }

    private static async Task UntilAsync(McpServerService server, LocalServerState state, Func<Task<bool>>? and = null)
    {
        // Half a minute: the first start of all has been over ten seconds on a busy build machine.
        for (var i = 0; i < 300; i++)
        {
            if (server.State == state && (and is null || await and())) return;
            await Task.Delay(100);
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
