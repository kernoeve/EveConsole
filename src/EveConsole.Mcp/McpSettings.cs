using System.Security.Cryptography;
using System.Text;
using EveConsole.Services;

namespace EveConsole.Mcp;

/// <summary>One program allowed in: what the user calls it, and the hash of the token it was given.</summary>
public sealed record McpClient(string Id, string Name, string TokenHash, DateTimeOffset Created);

/// <summary>
/// Whether this PC's MCP server is on, its port, and who may use it: mcp-settings.json beside the other settings.
///
/// <para>⚠️ Only a token's hash is kept. The token is shown once, when it is made: whoever reads this file, or a backup
/// of it, still cannot connect. A plain SHA-256 will do because a token is 32 random bytes, not a password to guess.</para>
/// </summary>
public sealed class McpSettings(AppErrorLogger errors)
{
    public const int DefaultPort = 21567;

    private sealed record Saved(bool Enabled, int Port, List<McpClient> Clients);

    private readonly LocalSettingsFile<Saved> _file = new("mcp-settings.json", new(false, DefaultPort, []), s => s.Clients is not null, errors);

    /// <summary>Changed from here; the server also looks for itself, for a change made by another process.</summary>
    public event Action? Changed { add => _file.Changed += value; remove => _file.Changed -= value; }

    public bool Enabled => _file.Current.Enabled;
    public int  Port    => _file.Current.Port;
    public IReadOnlyList<McpClient> Clients => _file.Current.Clients;

    public void SetEnabled(bool enabled) => _file.Change(s => s with { Enabled = enabled });

    public void SetPort(int port)
    {
        if (port is < 1024 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        _file.Change(s => s with { Port = port });
    }

    /// <summary>Lets a program in, and returns its token: the only time it can be seen.</summary>
    public string AddClient(string name)
    {
        var token = "evec_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var client = new McpClient(Guid.NewGuid().ToString("N")[..12], name.Trim(), Hash(token), AppClock.UtcNow);
        _file.Change(s => s with { Clients = [.. s.Clients, client] });
        return token;
    }

    /// <summary>Its token stops working at once.</summary>
    public void RemoveClient(string id) => _file.Change(s => s with { Clients = [.. s.Clients.Where(c => c.Id != id)] });

    /// <summary>Whose token this is, or null.</summary>
    public McpClient? Find(string token)
    {
        var hash = Encoding.ASCII.GetBytes(Hash(token));
        return _file.Current.Clients.FirstOrDefault(c => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(c.TokenHash), hash));
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
