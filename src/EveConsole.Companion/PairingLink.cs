using System.Buffers.Text;
using System.Text;

namespace EveConsole.Companion;

/// <summary>
/// What the code on the PC's screen says: who that EVE Console is, where it is, and a secret that lets one phone in once.
///
/// <para>⚠️ The key goes over the screen and not over the network, which is what makes everything after it safe: a phone
/// talks to nobody who cannot prove they hold that key, whatever passes the messages along.</para>
/// </summary>
/// <param name="Key">The SHA-256 of the server's public key, in base 64 for links.</param>
/// <param name="Addresses">host:port, best first.</param>
public sealed record PairingLink(string Key, string Secret, IReadOnlyList<string> Addresses)
{
    private const string Start = "eveconsole://pair?";
    private const int KeyLength = 43;      // 32 bytes
    private const int SecretLength = 22;   // 16 bytes

    /// <summary>The link, with as many of the addresses, from the first, as fit in <paramref name="most"/> characters.</summary>
    public string ToText(int most = int.MaxValue)
    {
        var text = new StringBuilder(Start).Append("v=1&k=").Append(Key).Append("&s=").Append(Secret);
        foreach (var address in Addresses)
        {
            var next = "&a=" + Uri.EscapeDataString(address).Replace("%3A", ":", StringComparison.Ordinal);
            if (text.Length + next.Length <= most) text.Append(next);
        }
        return text.ToString();
    }

    /// <summary>What a link says, or null for anything that is not one of these.</summary>
    public static PairingLink? Read(string? text)
    {
        text = text?.Trim();
        if (text is null || text.Length > 2000 || !text.StartsWith(Start, StringComparison.OrdinalIgnoreCase)) return null;

        string key = "", secret = "", version = "";
        var addresses = new List<string>();
        foreach (var part in text[Start.Length..].Split('&'))
        {
            var at = part.IndexOf('=', StringComparison.Ordinal);
            if (at < 0) continue;
            var value = Uri.UnescapeDataString(part[(at + 1)..]);
            switch (part[..at])
            {
                case "v": version = value; break;
                case "k": key = value; break;
                case "s": secret = value; break;
                case "a" when addresses.Count < 10 && ReadAddress(value) is not null: addresses.Add(value); break;
            }
        }
        return version == "1" && IsBytes(key, KeyLength) && IsBytes(secret, SecretLength) && addresses.Count > 0 ? new(key, secret, addresses) : null;
    }

    private static bool IsBytes(string text, int length) => text.Length == length && Base64Url.IsValid(text);

    /// <summary>The host and port of an address such as 192.168.1.20:21568, home.example:21568 or [fd00::1]:21568, or null.</summary>
    public static (string Host, int Port)? ReadAddress(string text)
    {
        var at = text.LastIndexOf(':');
        if (at <= 0 || !int.TryParse(text.AsSpan(at + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535) return null;
        var host = text[..at];
        if (host.StartsWith('[') && host.EndsWith(']')) host = host[1..^1];
        return Uri.CheckHostName(host) == UriHostNameType.Unknown ? null : (host, port);
    }
}
