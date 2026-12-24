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

    /// <summary>
    /// The monitors plugged in, each with a name of its own. Two of the same model with no serial
    /// number say the same of themselves, so every one of them is told apart by its connector,
    /// which is the best there is for them.
    /// </summary>
    public static List<DesktopMonitor> ToldApart(IReadOnlyList<DesktopMonitor> found)
    {
        var shared = found.Where(m => m.Identity is not null).GroupBy(m => m.Identity).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return [.. found.Select(m => shared.Contains(m.Identity) ? m with { Key = Connected(m)! } : m)];
    }

    private static string? Connected(DesktopMonitor m) => m.Identity is null || m.Connector is null ? null : $"{m.Identity}@{m.Connector}";

    /// <summary>
    /// Which plugged-in monitor each saved name is, for the names whose monitor is here. Not simply
    /// the same name: one of two identical monitors is named with its connector while both are
    /// plugged in and without it when alone, and 0.9.20 saved the last of them without it always.
    /// <para>⚠️ The connector first, for every monitor, before any plain name: only then is a plain
    /// name left for the monitor it was saved for.</para>
    /// </summary>
    public static Dictionary<string, DesktopMonitor> Match(IReadOnlyList<DesktopMonitor> monitors, IEnumerable<string> saved)
    {
        var names = saved.ToHashSet(StringComparer.Ordinal);
        var matched = new Dictionary<string, DesktopMonitor>(StringComparer.Ordinal);
        var left = monitors.ToList();
        foreach (var name in new Func<DesktopMonitor, string?>[] { Connected, m => m.Key, m => m.Identity })
            left.RemoveAll(m => name(m) is { } n && names.Contains(n) && matched.TryAdd(n, m));
        return matched;
    }

    /// <summary>The monitors, each under the name it was saved with, where it was (<see cref="Match"/>).</summary>
    public static List<DesktopMonitor> AsSaved(IReadOnlyList<DesktopMonitor> monitors, IEnumerable<string> saved)
    {
        var names = Match(monitors, saved).ToDictionary(p => p.Value.Key, p => p.Key, StringComparer.Ordinal);
        return [.. monitors.Select(m => names.TryGetValue(m.Key, out var name) ? m with { Key = name } : m)];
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
