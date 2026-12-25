namespace EveConsole.Mcp;

/// <summary>How a program is told about the server.</summary>
public enum McpSetupKind
{
    /// <summary>A command to run.</summary>
    Command,
    /// <summary>A file to put the text in; <see cref="McpSetup.Where"/> is its path.</summary>
    File,
    /// <summary>The same, for a file the program opens itself; <see cref="McpSetup.Where"/> is the way to it.</summary>
    InProgram,
    /// <summary>Any other program: only what it needs to know.</summary>
    Other,
}

/// <summary>
/// The setup of one AI program: a command, or a piece of its settings file. Every program calls the same things by
/// other names, so each is written the way its own documentation has it.
/// </summary>
public sealed record McpSetup(string Program, McpSetupKind Kind, string Where, Func<string, string, string> Text)
{
    private const string Name = "eve-console";

    /// <summary>Most used first; the one for any other program last, with no name of its own.</summary>
    public static IReadOnlyList<McpSetup> All { get; } =
    [
        // For the user, not the folder it is run in, which is what it would be for by default.
        new("Claude Code", McpSetupKind.Command, "",
            (url, token) => $"claude mcp add --transport http --scope user {Name} {url} --header \"Authorization: Bearer {token}\""),
        new("Cursor", McpSetupKind.File, InHome(".cursor", "mcp.json"), (url, token) => Json("url", url, token)),
        // One file for both.
        new("GitHub Copilot (VS Code, CLI)", McpSetupKind.File, InHome(".copilot", "mcp-config.json"),
            (url, token) => Json("url", url, token, before: "\"type\": \"http\"", after: "\"tools\": [\"*\"]")),
        new("Codex", McpSetupKind.File, InHome(".codex", "config.toml"),
            (url, token) => $"[mcp_servers.{Name}]\nurl = \"{url}\"\nhttp_headers = {{ Authorization = \"Bearer {token}\" }}"),
        new("Antigravity", McpSetupKind.File, InHome(".gemini", "config", "mcp_config.json"), (url, token) => Json("serverUrl", url, token)),
        new("LM Studio", McpSetupKind.InProgram, "Program → Install → Edit mcp.json", (url, token) => Json("url", url, token)),
        // Without the type it takes the address for the older kind of server.
        new("Cline", McpSetupKind.InProgram, "MCP Servers → Configure → Configure MCP Servers",
            (url, token) => Json("url", url, token, before: "\"type\": \"streamableHttp\"")),
        new("", McpSetupKind.Other, "", (url, token) => $"{url}\nAuthorization: Bearer {token}"),
    ];

    private static string InHome(params string[] path) =>
        Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. path]);

    private static string Json(string urlKey, string url, string token, string? before = null, string? after = null)
    {
        string?[] lines = [before, $"\"{urlKey}\": \"{url}\"", $"\"headers\": {{ \"Authorization\": \"Bearer {token}\" }}", after];
        return $"{{\n  \"mcpServers\": {{\n    \"{Name}\": {{\n      {string.Join(",\n      ", lines.Where(l => l is not null))}\n    }}\n  }}\n}}";
    }
}
