using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using PortAudioSharp;

namespace EveConsole.Services;

/// <summary>
/// On Linux, the sound server's own microphones and speakers (PipeWire's, or PulseAudio's), opened through ALSA's
/// "pulse" plugin so they are shared: Mumble, speech input, the game and voice chat elsewhere all on one microphone.
///
/// <para>⚠️ Why: PortAudio, as bundled, speaks only ALSA (and JACK). Its device list names the sound cards' raw
/// devices, "HyperX QuadCast S: USB Audio (hw:3,0)", and a raw device is one program's at a time. Picked there, the
/// microphone failed to open ("Device or resource busy") whenever anything else had it, and while the app held it
/// (speech input keeps its microphone open) nothing else could have it. The sound server is what shares a device;
/// its "pulse" plugin, given a device's name, opens that device through it.</para>
///
/// <para>Listed by asking pactl, which PipeWire and PulseAudio both answer. Without pactl, the plugin or a sound
/// server, nothing changes: PortAudio's own list is used, as before.</para>
/// </summary>
public static class SoundServer
{
    /// <summary>One of the sound server's devices: its name as people see it, and what ALSA's pulse plugin opens.</summary>
    /// <param name="Name">Its description, "HyperX QuadCast S Analog Stereo", shown and saved.</param>
    /// <param name="Card">The sound card it is on, as the raw ALSA device names it, to recognise a choice saved before.</param>
    /// <param name="Alsa">The ALSA device to open: pulse:DEVICE=its server name.</param>
    public sealed record Device(string Name, string Card, string Alsa);

    private static readonly object Gate = new();
    private static List<Device>? _inputs;
    private static List<Device>? _outputs;
    private static bool _available;
    private static DateTime _checkedAt = DateTime.MinValue;

    /// <summary>A server not found is looked for again after this: it may start after the app, or pactl may have
    /// failed once. Found, it is kept.</summary>
    private static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The server's microphones (input) or speakers (output), as last read; read now if never read or
    /// <paramref name="reread"/>. Empty where there is no server to use, and then PortAudio's own list applies.
    /// </summary>
    public static IReadOnlyList<Device> Devices(bool input, bool reread = false)
    {
        if (!Usable()) return [];
        lock (Gate)
        {
            if (reread || (input ? _inputs : _outputs) is null)
            {
                var read = Read(input ? "sources" : "sinks");
                if (input) _inputs = read; else _outputs = read;
            }
            return input ? _inputs! : _outputs!;
        }
    }

    /// <summary>
    /// The server's own default device (ALSA's pulse plugin with no device named), for no choice or a device that has
    /// gone. Null where there is no server to use. ⚠️ Not PortAudio's default, which is a raw ALSA device on some
    /// systems: one program's at a time, which is what this class is here to avoid.
    /// </summary>
    public static Device? Default(bool input) => Usable() && Devices(input).Count > 0 ? new Device("", "", "pulse") : null;

    /// <summary>
    /// The server's device for a saved choice: by its name, or a raw device saved before this ("HyperX QuadCast S: USB
    /// Audio (hw:3,0)") by the card it is on, the card's first. Null when it isn't one of the server's.
    /// </summary>
    public static Device? Find(string saved, bool input) => Match(saved, Devices(input));

    /// <summary><see cref="Find"/> among <paramref name="devices"/>.</summary>
    internal static Device? Match(string saved, IReadOnlyList<Device> devices)
    {
        if (string.IsNullOrEmpty(saved)) return null;
        return devices.FirstOrDefault(d => d.Name == saved)
            ?? devices.FirstOrDefault(d => d.Card.Length > 0 && saved.StartsWith(d.Card + ":", StringComparison.Ordinal));
    }

    /// <summary>
    /// The stream parameters for a server device: PortAudio's ALSA host opening the named ALSA device rather than one
    /// of its list. <paramref name="free"/> is released once the stream is open (PortAudio reads the name only then).
    /// </summary>
    public static StreamParameters Parameters(Device device, SampleFormat format, out IntPtr free)
    {
        // One block: the stream info, then the device name it points to, so one free releases both.
        var size = Marshal.SizeOf<AlsaStreamInfo>();
        var name = System.Text.Encoding.UTF8.GetBytes(device.Alsa + "\0");
        var block = Marshal.AllocCoTaskMem(size + name.Length);
        Marshal.Copy(name, 0, block + size, name.Length);
        Marshal.StructureToPtr(new AlsaStreamInfo
        {
            size = (nuint)size,
            hostApiType = PaAlsa,
            version = 1,
            deviceString = block + size,
        }, block, false);
        free = block;
        return new StreamParameters
        {
            device = UseHostApiSpecificDevice,
            channelCount = 1,
            sampleFormat = format,
            // The plugin buffers on its own side too: PortAudio's ALSA default for the pulse device, about 10 ms more.
            suggestedLatency = 0.03,
            hostApiSpecificStreamInfo = block,
        };
    }

    /// <summary>Releases what <see cref="Parameters"/> allocated. Safe on <see cref="IntPtr.Zero"/>.</summary>
    public static void Free(IntPtr block)
    {
        if (block != IntPtr.Zero) Marshal.FreeCoTaskMem(block);
    }

    /// <summary>paUseHostApiSpecificDeviceSpecification: the device is named in the host API's own stream info.</summary>
    private const int UseHostApiSpecificDevice = -2;

    /// <summary>paALSA, PortAudio's id for its ALSA host API.</summary>
    private const int PaAlsa = 8;

    /// <summary>PaAlsaStreamInfo (pa_linux_alsa.h): unsigned long size, host API id, unsigned long version, char*.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AlsaStreamInfo
    {
        public nuint size;
        public int hostApiType;
        public nuint version;
        public IntPtr deviceString;
    }

    /// <summary>
    /// Linux, a real PortAudio (not the checks' made-up one) with ALSA's pulse plugin in its list, and a server
    /// answering pactl. Once found, kept: a desktop session doesn't lose its sound server while the app runs. Not
    /// found, looked for again after <see cref="RecheckAfter"/>, so a server started after the app is still used.
    /// </summary>
    private static bool Usable()
    {
        if (!OperatingSystem.IsLinux() || PortAudioHost.ForChecks is not null) return false;
        if (_available) return true;
        if (AppClock.UtcDateTime - _checkedAt < RecheckAfter) return false;
        if (!PortAudioHost.EnsureInitialized()) return false;
        var plugin = PortAudioHost.DeviceInfos().Any(d => d.Info.name == "pulse");
        lock (Gate)
        {
            if (_available) return true;
            _checkedAt = AppClock.UtcDateTime;
            _available = plugin && Read("sources").Count > 0;
            return _available;
        }
    }

    /// <summary>pactl's list of <paramref name="kind"/> (sources, sinks).</summary>
    private static List<Device> Read(string kind) => Parse(Pactl("-f", "json", "list", kind));

    /// <summary>pactl's JSON list, minus the monitors of speakers (what is playing, offered as a microphone). Empty for
    /// none, or for anything that isn't such a list.</summary>
    internal static List<Device> Parse(string? json)
    {
        var found = new List<Device>();
        if (json is null) return found;
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var d in doc.RootElement.EnumerateArray())
            {
                var name = d.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var description = d.TryGetProperty("description", out var s) ? s.GetString() ?? "" : "";
                string? cls = null, card = null;
                if (d.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object)
                {
                    if (p.TryGetProperty("device.class", out var c)) cls = c.GetString();
                    if (p.TryGetProperty("alsa.card_name", out var a)) card = a.GetString();
                }
                if (name.Length == 0 || cls == "monitor" || name.EndsWith(".monitor", StringComparison.Ordinal)) continue;
                found.Add(new Device(description.Length > 0 ? description : name, card ?? "", "pulse:DEVICE=" + name));
            }
        }
        catch (JsonException) { found.Clear(); }
        catch (InvalidOperationException) { found.Clear(); }

        // Two devices described alike are told apart by their server names.
        foreach (var same in found.GroupBy(d => d.Name).Where(g => g.Count() > 1).ToList())
            foreach (var d in same.ToList())
                found[found.IndexOf(d)] = d with { Name = $"{d.Name} ({d.Alsa["pulse:DEVICE=".Length..]})" };
        return found;
    }

    /// <summary>
    /// Where pactl is, by full path: never looked up through PATH, which another program could put first. The usual
    /// places, and NixOS's. Null when it is in none of them, and then the sound server isn't used.
    /// </summary>
    private static readonly string? PactlPath =
        new[] { "/usr/bin/pactl", "/bin/pactl", "/usr/local/bin/pactl", "/run/current-system/sw/bin/pactl" }.FirstOrDefault(File.Exists);

    /// <summary>
    /// pactl's output, or null: not installed, no server, or no answer within a second. ⚠️ Short: the device lists
    /// are read on the UI thread as settings open. A server answers in milliseconds; only a hung one waits this long.
    /// </summary>
    private static string? Pactl(params string[] args)
    {
        if (PactlPath is not { } pactl) return null;
        try
        {
            var info = new ProcessStartInfo(pactl)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(1000))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return null;
            }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
        catch (InvalidOperationException) { return null; }
    }
}
