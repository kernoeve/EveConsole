using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EveConsole.Services;

namespace EveConsole.Mcp;

/// <summary>One program allowed in: what the user calls it, and the hash of the token it was given.</summary>
public sealed record McpClient(string Id, string Name, string TokenHash, DateTimeOffset Created);

/// <summary>
/// Whether this PC's MCP server is on, its port, and who may use it: mcp-settings.json beside the other settings.
///
/// <para>⚠️ This PC's own, not the database's. Another client on the same database is another machine, and turning the
/// server on here must not open a port there.</para>
///
/// <para>⚠️ Only a token's hash is kept. The token is shown once, when it is made: whoever reads this file, or a backup
/// of it, still cannot connect. A plain SHA-256 will do because a token is 32 random bytes, not a password to guess.</para>
///
/// <para>The app and a background service on this PC share the file, so it is read again whenever it has changed.</para>
/// </summary>
public sealed class McpSettings(AppErrorLogger errors)
{
    public const int DefaultPort = 21567;

    private sealed record Saved(bool Enabled, int Port, List<McpClient> Clients);

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static string FilePath => Path.Combine(AppConfig.AppDataDir, "mcp-settings.json");

    private readonly Lock _gate = new();
    private Saved _saved = new(false, DefaultPort, []);
    private DateTime _readAt = DateTime.MinValue;

    /// <summary>Changed from here; the server also looks for itself, for a change made by another process.</summary>
    public event Action? Changed;

    public bool Enabled => Current().Enabled;
    public int  Port    => Current().Port;
    public IReadOnlyList<McpClient> Clients => Current().Clients;

    public void SetEnabled(bool enabled) => Change(s => s with { Enabled = enabled });

    public void SetPort(int port)
    {
        if (port is < 1024 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        Change(s => s with { Port = port });
    }

    /// <summary>Lets a program in, and returns its token: the only time it can be seen.</summary>
    public string AddClient(string name)
    {
        var token = "evec_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var client = new McpClient(Guid.NewGuid().ToString("N")[..12], name.Trim(), Hash(token), AppClock.UtcNow);
        Change(s => s with { Clients = [.. s.Clients, client] });
        return token;
    }

    /// <summary>Its token stops working at once.</summary>
    public void RemoveClient(string id) => Change(s => s with { Clients = [.. s.Clients.Where(c => c.Id != id)] });

    /// <summary>Whose token this is, or null.</summary>
    public McpClient? Find(string token)
    {
        var hash = Encoding.ASCII.GetBytes(Hash(token));
        return Current().Clients.FirstOrDefault(c => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(c.TokenHash), hash));
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private Saved Current()
    {
        lock (_gate)
        {
            var written = File.GetLastWriteTimeUtc(FilePath);   // a year in the past when there is no file
            if (written == _readAt) return _saved;
            try
            {
                _saved = File.Exists(FilePath) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) is { Clients: not null } read
                    ? read : new(false, DefaultPort, []);
                _readAt = written;
            }
            catch (IOException) { /* NOSONAR - being replaced by the other process this moment; what was read last stands until the next look */ }
            catch (Exception ex) when (ex is JsonException or UnauthorizedAccessException)
            {
                // ⚠️ Closed, not as it was: a file that cannot be read is not a list of who may come in.
                _saved = new(false, DefaultPort, []);
                _readAt = written;
                errors.Log(nameof(McpSettings), "reading mcp-settings.json", ex);
            }
            return _saved;
        }
    }

    private void Change(Func<Saved, Saved> change)
    {
        lock (_gate)
        {
            var next = change(Current());
            var tmp = FilePath + ".tmp";
            Directory.CreateDirectory(AppConfig.AppDataDir);
            File.WriteAllText(tmp, JsonSerializer.Serialize(next, JsonOpts));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, FilePath, overwrite: true);
            _saved  = next;
            _readAt = File.GetLastWriteTimeUtc(FilePath);
        }
        Changed?.Invoke();
    }
}
