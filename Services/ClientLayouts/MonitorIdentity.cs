using System.Globalization;
using System.Text;

namespace EveConsole.Services.ClientLayouts;

/// <summary>
/// A monitor's own identity on Linux, from its EDID: who made it, which model, and its serial
/// number where it has one ("IOC-7790", "DEL-A0B1-ABC123"). The same monitor gives the same
/// identity in any session and through any driver, as the hardware id does on Windows, which the
/// connector's name (DP-0, DP-1) does not.
/// </summary>
public static class MonitorIdentity
{
    /// <summary>Null when there is no EDID, or it isn't one.</summary>
    public static string? FromEdid(byte[]? edid)
    {
        if (edid is not { Length: >= 128 }) return null;
        ReadOnlySpan<byte> header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        if (!edid.AsSpan(0, 8).SequenceEqual(header)) return null;

        // Manufacturer: three letters, five bits each, big-endian in bytes 8 and 9.
        var m = (edid[8] << 8) | edid[9];
        Span<char> maker = [(char)('@' + ((m >> 10) & 31)), (char)('@' + ((m >> 5) & 31)), (char)('@' + (m & 31))];
        if (maker.ContainsAnyExceptInRange('A', 'Z')) return null;
        var product = edid[10] | (edid[11] << 8);
        var key = string.Create(CultureInfo.InvariantCulture, $"{maker}-{product:X4}");

        // The serial: as text in a descriptor where the maker gave one, else the number in bytes
        // 12–15, else none (two such monitors side by side are then told apart by connector).
        var serial = SerialText(edid);
        if (serial is null)
        {
            var number = BitConverter.ToUInt32(edid, 12);
            if (number != 0) serial = number.ToString("X8", CultureInfo.InvariantCulture);
        }
        return serial is null ? key : $"{key}-{serial}";
    }

    /// <summary>The serial number descriptor (tag 0xFF) among the four in the base block, if any.</summary>
    private static string? SerialText(byte[] edid)
    {
        for (var at = 54; at <= 108; at += 18)
        {
            if (edid[at] != 0 || edid[at + 1] != 0 || edid[at + 3] != 0xFF) continue;
            var text = Encoding.ASCII.GetString(edid, at + 5, 13);
            var end = text.IndexOf('\n', StringComparison.Ordinal);
            text = (end >= 0 ? text[..end] : text).Trim();
            // ⚠️ Some makers fill it with zeros (this author's monitor: "0000000000000"), which
            // identifies nothing and is the same on every one of them: taken as no serial.
            if (text.Length > 0 && text.All(c => c is >= '!' and <= '~') && text.Any(c => c != '0')) return text;
        }
        return null;
    }
}
