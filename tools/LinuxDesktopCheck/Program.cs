// The Linux desktop's own code, which no other check reaches (they run with made-up sound devices, and none has an X
// server): the sound server's device list, X errors handed on to the handler before ours, talk keys,
// and where KDE's panels are drawn.
//
// Runs anywhere; the parts that need Linux are skipped elsewhere. The X parts run on a display of their own: an Xvfb
// this check starts and stops, never the desktop it is run from, so no key it presses reaches anyone's windows.
//
//   --require-dbus          no dbus-daemon is a failure, not a skip (CI has it)
//   --require-x             no Xvfb is a failure, not a skip (CI installs it)
//   --require-sound-server  no sound server (pactl, ALSA's pulse plugin) is a failure, not a skip (CI starts one)
using System.Diagnostics;
using System.Runtime.InteropServices;
using EveConsole.Services;
using EveConsole.Services.ClientLayouts;
using EveConsole.Services.Mumble;
using EveConsole.Tools.LinuxDesktopCheck;
using PortAudioSharp;

var requireX = args.Contains("--require-x");
var requireSound = args.Contains("--require-sound-server");
var checks = 0;
var failures = new List<string>();

void Check(string name, bool ok, string detail = "")
{
    checks++;
    if (!ok) failures.Add($"  FAIL  {name}{(detail.Length > 0 ? " | " + detail : "")}");
}

// ── The sound server's list, as pactl gives it ────────────────────────────────────────────────────────
{
    // pactl -f json list sources, cut down: a microphone, two monitors (one known by its class, one only by its name),
    // one with no description, two described alike, and one with no name at all.
    const string Json = """
        [
          {"index":56,"name":"alsa_input.usb-HP__Inc_HyperX_QuadCast_S-00.analog-stereo","description":"HyperX QuadCast S Analog Stereo",
           "properties":{"device.class":"sound","alsa.card_name":"HyperX QuadCast S"}},
          {"index":57,"name":"alsa_output.pci-0000_00_1f.3.analog-stereo.monitor","description":"Monitor of Built-in Audio",
           "properties":{"device.class":"monitor","alsa.card_name":"HDA Intel PCH"}},
          {"index":58,"name":"easyeffects_sink.monitor","description":"Monitor of Easy Effects Sink","properties":{}},
          {"index":59,"name":"bluez_input.00_11_22_33_44_55","description":"","properties":{"device.class":"sound"}},
          {"index":60,"name":"alsa_input.usb-one","description":"USB Mic","properties":{"alsa.card_name":"USB Mic"}},
          {"index":61,"name":"alsa_input.usb-two","description":"USB Mic","properties":{"alsa.card_name":"USB Mic"}},
          {"index":62,"name":"","description":"Nameless"}
        ]
        """;
    var devices = SoundServer.Parse(Json);
    Check("pactl: monitors and the nameless are left out", devices.Count == 4, string.Join(", ", devices.Select(d => d.Name)));
    if (devices.Count == 4)
    {
        Check("pactl: shown by its description", devices[0].Name == "HyperX QuadCast S Analog Stereo", devices[0].Name);
        Check("pactl: its card kept", devices[0].Card == "HyperX QuadCast S", devices[0].Card);
        Check("pactl: opened through the pulse plugin by its server name",
              devices[0].Alsa == "pulse:DEVICE=alsa_input.usb-HP__Inc_HyperX_QuadCast_S-00.analog-stereo", devices[0].Alsa);
        Check("pactl: no description, shown by its server name", devices[1].Name == "bluez_input.00_11_22_33_44_55", devices[1].Name);
        Check("pactl: no card, none kept", devices[1].Card == "", devices[1].Card);
        Check("pactl: two alike told apart by their server names",
              devices[2].Name == "USB Mic (alsa_input.usb-one)" && devices[3].Name == "USB Mic (alsa_input.usb-two)",
              $"{devices[2].Name}, {devices[3].Name}");
        Check("pactl: told apart, each still opens its own", devices[2].Alsa != devices[3].Alsa);
    }

    foreach (var (what, text) in new[] { ("nothing", (string?)null), ("not JSON", "pactl: connection refused"),
                                         ("an object, not a list", "{}"), ("a list of numbers", "[1,2]"), ("an empty list", "[]") })
        Check($"pactl: {what} is no devices, not an exception", SoundServer.Parse(text).Count == 0);

    // A saved choice: by the name shown, or a raw ALSA device saved before by the card it is on.
    Check("match: by name", SoundServer.Match("HyperX QuadCast S Analog Stereo", devices) == devices.ElementAtOrDefault(0));
    Check("match: a raw device saved before, by its card",
          SoundServer.Match("HyperX QuadCast S: USB Audio (hw:3,0)", devices) == devices.ElementAtOrDefault(0));
    Check("match: a raw device on a card that's gone is none", SoundServer.Match("Blue Yeti: USB Audio (hw:2,0)", devices) is null);
    Check("match: nothing saved is none", SoundServer.Match("", devices) is null);
    Check("match: a device with no card isn't matched by an empty one", SoundServer.Match(": USB Audio (hw:1,0)", devices) is null);
    Check("match: two cards alike, the first", SoundServer.Match("USB Mic: USB Audio (hw:4,0)", devices) == devices.ElementAtOrDefault(2));

    // The stream parameters PortAudio reads: PaAlsaStreamInfo, and the device name it points to, in one block.
    var mic = new SoundServer.Device("Mic", "Card", "pulse:DEVICE=alsa_input.test");
    var parameters = SoundServer.Parameters(mic, SampleFormat.Int16, out var block);
    try
    {
        Check("parameters: the device is named by the host API's own info", parameters.device == -2, parameters.device.ToString());
        Check("parameters: one channel, as asked", parameters.channelCount == 1 && parameters.sampleFormat == SampleFormat.Int16);
        Check("parameters: the info is the block", parameters.hostApiSpecificStreamInfo == block);
        var size = Marshal.SizeOf<IntPtr>() == 8 ? 32 : 16;
        Check("parameters: PaAlsaStreamInfo's size", (long)Marshal.ReadIntPtr(block) == size, Marshal.ReadIntPtr(block).ToString());
        Check("parameters: ALSA's host API (paALSA, 8)", Marshal.ReadInt32(block, IntPtr.Size) == 8);
        Check("parameters: version 1", (long)Marshal.ReadIntPtr(block, IntPtr.Size * 2) == 1);
        var name = Marshal.ReadIntPtr(block, IntPtr.Size * 3);
        Check("parameters: the name follows the info", name == block + size);
        Check("parameters: the name is the device to open", Marshal.PtrToStringUTF8(name) == mic.Alsa, Marshal.PtrToStringUTF8(name) ?? "");
    }
    finally { SoundServer.Free(block); }
    SoundServer.Free(IntPtr.Zero);
    Check("parameters: freeing nothing is fine", true);
}

// ── The sound server itself: listed, and one microphone opened twice at once ───────────────────────────
if (OperatingSystem.IsLinux())
{
    var inputs = SoundServer.Devices(true);
    if (inputs.Count == 0)
    {
        if (requireSound) Check("sound server: found (pactl lists sources, PortAudio lists ALSA's pulse device)", false);
        else Console.WriteLine("Sound server: none here (pactl, or ALSA's pulse plugin); skipped. --require-sound-server makes it a failure.");
    }
    else
    {
        Check("sound server: speakers listed too", SoundServer.Devices(false).Count > 0);
        Check("sound server: the server's default for no choice", SoundServer.Default(true)?.Alsa == "pulse");
        Check("sound server: a choice it lists is found", SoundServer.Find(inputs[0].Name, true) == inputs[0]);
        Check("sound server: Mumble's list is the server's",
              MumbleAudioDevices.InputNames().SequenceEqual(inputs.Select(d => d.Name)), string.Join(", ", MumbleAudioDevices.InputNames()));

        // ⚠️ The reason this class exists: a raw ALSA microphone is one program's at a time. Through the server, two
        // streams have the same microphone at once (Mumble and speech input, or the app and anything else).
        var first = OpenCounting(SoundServer.Default(true)!, out var firstCount, out var firstError);
        var second = OpenCounting(SoundServer.Default(true)!, out var secondCount, out var secondError);
        Thread.Sleep(1000);
        Check("sound server: the default microphone opens", first is not null, firstError ?? "");
        Check("sound server: and opens again while open (shared)", second is not null, secondError ?? "");
        Check("sound server: both get sound", firstCount() > 0 && secondCount() > 0, $"{firstCount()} and {secondCount()} buffers");
        PortAudioHost.Close(ref first, abort: true);
        PortAudioHost.Close(ref second, abort: true);
    }
}

// ── KDE's panels, asked over a D-Bus of this check's own ─────────────────────────────────────────────────
if (OperatingSystem.IsLinux())
{
    using var kde = await KdeDesktop.StartAsync();
    if (kde is null)
    {
        if (args.Contains("--require-dbus")) Check("KDE panels: a D-Bus to ask over (dbus-daemon)", false);
        else Console.WriteLine("D-Bus: no dbus-daemon here; skipped. --require-dbus makes it a failure.");
    }
    else
    {
        KdePanels.BusForChecks = kde.Address;
        await KdePanels.RefreshIfStaleAsync(CancellationToken.None);
        var screen = new LayoutRect(0, 0, 1920, 1080);
        var trimmed = KdePanels.Trim(screen, new LayoutRect(0, 0, 1920, 1036));
        Check("KDE panels: a floating panel ends the work area where it is drawn", trimmed.Bottom == 1028,
              $"{trimmed.Bottom}, after {string.Join(", ", kde.Asked)}");
        Check("KDE panels: KWin's script is unloaded again", kde.Asked is [.., "unloadScript"], string.Join(", ", kde.Asked));
        KdePanels.BusForChecks = null;
    }
}

// ── X: errors, and talk keys, on an X server of this check's own ───────────────────────────────────────
if (OperatingSystem.IsLinux())
{
    var xvfb = new[] { "/usr/bin/Xvfb", "/usr/local/bin/Xvfb" }.FirstOrDefault(File.Exists);
    if (xvfb is null)
    {
        if (requireX) Check("X: Xvfb is installed", false);
        else Console.WriteLine("X: no Xvfb here; skipped. Install it (xvfb, xorg-server-xvfb) to run these; --require-x makes it a failure.");
    }
    else
    {
        using var server = X.Start(xvfb);
        Check("X: Xvfb started", server is not null);
        if (server is not null) XChecks(server.Display);
    }
}

Console.WriteLine($"Linux desktop check: {checks} check(s), {failures.Count} failure(s).");
foreach (var f in failures) Console.WriteLine(f);
return failures.Count == 0 ? 0 : 1;

static IAudioStream? OpenCounting(SoundServer.Device device, out Func<int> count, out string? error)
{
    var buffers = 0;
    count = () => Volatile.Read(ref buffers);
    error = null;
    PortAudioSharp.Stream.Callback callback = (IntPtr input, IntPtr output, uint frames, ref StreamCallbackTimeInfo time,
                                                StreamCallbackFlags flags, IntPtr user) =>
    {
        Interlocked.Increment(ref buffers);
        return StreamCallbackResult.Continue;
    };
    X.Keep(callback);
    var parameters = SoundServer.Parameters(device, SampleFormat.Int16, out var block);
    try
    {
        var stream = PortAudioHost.Open(parameters, null, 48000, 960, callback);
        stream.Start();
        return stream;
    }
    catch (Exception e) { error = e.Message; return null; }
    finally { SoundServer.Free(block); }
}

void XChecks(string display)
{
    // ⚠️ The handler before ours, as the app has it: Avalonia's, a .NET delegate of a type of its own. Handed to it
    // as a delegate of ours, it ended the app (InvalidCastException, inside Xlib) on anyone else's first X error.
    var foreignErrors = 0;
    X.ErrorHandler foreign = (_, _) => { Interlocked.Increment(ref foreignErrors); return 0; };
    X.Keep(foreign);
    _ = X.XSetErrorHandler(foreign);
    Check("X: our connection opens, its handler after Avalonia's", X11Windows.IsAvailable);

    var other = X.XOpenDisplay(IntPtr.Zero);
    Check("X: another connection opens", other != IntPtr.Zero, display);
    if (other == IntPtr.Zero) return;

    // BadWindow: a window that isn't there.
    void Fail(IntPtr on) { _ = X.XMapWindow(on, (IntPtr)0x7ffff1); _ = X.XSync(on, false); }

    Fail(other);
    Check("X errors: anyone else's go to the handler before ours, and nothing crashes", foreignErrors == 1, foreignErrors.ToString());
    X11Windows.IgnoreErrorsOn(other);
    Fail(other);
    Check("X errors: a connection of ours, ignored", foreignErrors == 1, foreignErrors.ToString());
    X11Windows.StopIgnoringErrorsOn(other);
    Fail(other);
    Check("X errors: no longer ours, handed on again", foreignErrors == 2, foreignErrors.ToString());

    // ── Talk keys ──
    const int VkF8 = 0x77, VkF9 = 0x78;
    var f8 = X.XKeysymToKeycode(other, 0xFFC5);
    var f9 = X.XKeysymToKeycode(other, 0xFFC6);
    var shift = X.XKeysymToKeycode(other, 0xFFE1);
    var ctrl = X.XKeysymToKeycode(other, 0xFFE3);
    Check("X: the keys have keycodes", f8 != 0 && f9 != 0 && shift != 0 && ctrl != 0);
    var root = X.XDefaultRootWindow(other);
    X.XAutoRepeatOn(other);

    // A game with the keyboard, as on a desktop. ⚠️ Without one the keyboard is the root window's, where the talk
    // keys listen too, and they heard F8 with no grab at all: a check that passed with the key grabbed or not.
    var game = X.XOpenDisplay(IntPtr.Zero);
    var gameWindow = X.XCreateSimpleWindow(game, X.XDefaultRootWindow(game), 0, 0, 200, 200, 0, 0, 0);
    _ = X.XSelectInput(game, gameWindow, 3);   // KeyPress, KeyRelease: the game's keys stop there
    _ = X.XMapWindow(game, gameWindow);
    _ = X.XSync(game, false);
    _ = X.XSetInputFocus(game, gameWindow, 2, 0);
    _ = X.XSync(game, false);

    void Hold(int keycode, int ms, params int[] modifiers)
    {
        foreach (var m in modifiers) X.XTestFakeKeyEvent(other, (uint)m, true, 0);
        X.XTestFakeKeyEvent(other, (uint)keycode, true, 0);
        _ = X.XSync(other, false);
        Thread.Sleep(ms);
        X.XTestFakeKeyEvent(other, (uint)keycode, false, 0);
        foreach (var m in modifiers.Reverse()) X.XTestFakeKeyEvent(other, (uint)m, false, 0);
        _ = X.XSync(other, false);
        Thread.Sleep(400);
    }

    // First, that a key held here does repeat, as on a desktop: otherwise the check below proves nothing.
    {
        var probe = X.XOpenDisplay(IntPtr.Zero);
        var probeRoot = X.XDefaultRootWindow(probe);
        _ = X.XGrabKey(probe, f9, 0x8000, probeRoot, false, 1, 1);
        _ = X.XSync(probe, false);
        Hold(f9, 1500);
        var (presses, releases) = X.CountKeys(probe, f9);
        Check("X: a held key repeats (as a release and a press each time, by default)", presses > 2 && releases > 2, $"{presses} presses, {releases} releases");
        _ = X.XUngrabKey(probe, f9, 0x8000, probeRoot);
        _ = X.XCloseDisplay(probe);
    }

    var pressed = 0;
    var released = 0;
    var keys = new GlobalHotkeyService
    {
        OnPress = () => Interlocked.Increment(ref pressed),
        OnRelease = () => Interlocked.Increment(ref released),
    };
    keys.Configure(VkF8);
    Check("talk key: grabbed", keys.IsInstalled);

    // ⚠️ Held, a key repeats; each repeat came as a release and a press, and talking went on and off twenty times a
    // second. Held for 1.5 s, it is one press and one release.
    _ = X.CountKeys(game, f8);
    Hold(f8, 1500);
    Check("talk key: held, one press", pressed == 1, pressed.ToString());
    Check("talk key: the game doesn't get it", X.CountKeys(game, f8) == (0, 0));
    Check("talk key: let go, one release", released == 1, released.ToString());

    Hold(f8, 100, shift);
    Check("talk key: with Shift held too", pressed == 2 && released == 2, $"{pressed}/{released}");

    // ⚠️ A window manager holding one combination of the key (Xfce's has Ctrl+F7 to F12). Grabbed with AnyModifier,
    // X refused the whole grab and the key did nothing at all; one combination at a time, only that one is lost.
    keys.Uninstall();
    var wm = X.XOpenDisplay(IntPtr.Zero);
    var wmRoot = X.XDefaultRootWindow(wm);
    _ = X.XGrabKey(wm, f8, 4, wmRoot, false, 1, 1);
    _ = X.XSync(wm, false);
    var errorsBefore = foreignErrors;
    keys.Configure(VkF8);
    Thread.Sleep(300);
    Check("talk key: the desktop's refusal of one combination isn't anyone else's error", foreignErrors == errorsBefore,
          $"{foreignErrors - errorsBefore} handed on");
    Hold(f8, 100);
    Check("talk key: the desktop holding Ctrl+F8, F8 still talks", pressed == 3 && released == 3, $"{pressed}/{released}");
    Hold(f8, 100, ctrl);
    Check("talk key: and Ctrl+F8 stays the desktop's", pressed == 3, pressed.ToString());
    var (wmPresses, _) = X.CountKeys(wm, f8);
    Check("talk key: the desktop got its Ctrl+F8", wmPresses == 1, wmPresses.ToString());
    _ = X.XUngrabKey(wm, f8, 4, wmRoot);
    _ = X.XCloseDisplay(wm);
    keys.Uninstall();
    Hold(f8, 100);
    Check("talk key: let go, the game gets it", X.CountKeys(game, f8) == (1, 1) && pressed == 3);

    // ⚠️ Changing the key while keys are pressed: the old grab's connection was closed under its own thread, which
    // was waiting on it (SIGSEGV), whenever a talk key was changed. Changed thirty times while keys go down.
    var typing = true;
    var typist = new Thread(() =>
    {
        var t = X.XOpenDisplay(IntPtr.Zero);
        while (Volatile.Read(ref typing))
        {
            foreach (var k in new[] { f8, f9 })
            {
                X.XTestFakeKeyEvent(t, (uint)k, true, 0);
                X.XTestFakeKeyEvent(t, (uint)k, false, 0);
            }
            _ = X.XSync(t, false);
            Thread.Sleep(5);
        }
        _ = X.XCloseDisplay(t);
    });
    typist.Start();
    for (var i = 0; i < 30; i++) keys.Configure(i % 2 == 0 ? VkF9 : VkF8);
    Volatile.Write(ref typing, false);
    typist.Join();
    Check("talk key: changed thirty times while typing, still here", keys.IsInstalled);

    keys.Configure(VkF8);
    Thread.Sleep(300);
    var (pressedBefore, releasedBefore) = (pressed, released);
    Hold(f8, 100);
    Check("talk key: and still talks", pressed == pressedBefore + 1 && released == releasedBefore + 1,
          $"{pressed - pressedBefore}/{released - releasedBefore}");

    // Let go: the key is free for anyone, every combination.
    keys.Dispose();
    Check("talk key: let go", !keys.IsInstalled);
    var after = X.XOpenDisplay(IntPtr.Zero);
    errorsBefore = foreignErrors;
    _ = X.XGrabKey(after, f8, 0x8000, X.XDefaultRootWindow(after), false, 1, 1);
    _ = X.XSync(after, false);
    Check("talk key: let go, anyone else can have it", foreignErrors == errorsBefore, $"{foreignErrors - errorsBefore} refused");
    _ = X.XCloseDisplay(after);
    _ = X.XCloseDisplay(other);
    _ = X.XCloseDisplay(game);
}

/// <summary>Xlib, XTest, and an Xvfb of the check's own.</summary>
static class X
{
    private const string Lib = "libX11.so.6";
    private static readonly List<object> Kept = [];

    /// <summary>Keeps a delegate alive that native code holds only a pointer to.</summary>
    public static void Keep(object o) { lock (Kept) Kept.Add(o); }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int ErrorHandler(IntPtr display, IntPtr error);

    [DllImport(Lib)] public static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(Lib)] public static extern int XCloseDisplay(IntPtr display);
    [DllImport(Lib)] public static extern IntPtr XSetErrorHandler(ErrorHandler handler);
    [DllImport(Lib)] public static extern int XMapWindow(IntPtr display, IntPtr window);
    [DllImport(Lib)] public static extern int XSync(IntPtr display, bool discard);
    [DllImport(Lib)] public static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport(Lib)] public static extern int XKeysymToKeycode(IntPtr display, uint keysym);
    [DllImport(Lib)] public static extern int XGrabKey(IntPtr display, int keycode, uint modifiers, IntPtr window, bool ownerEvents, int pointerMode, int keyboardMode);
    [DllImport(Lib)] public static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, IntPtr window);
    [DllImport(Lib)] public static extern int XAutoRepeatOn(IntPtr display);
    [DllImport(Lib)] public static extern IntPtr XCreateSimpleWindow(IntPtr display, IntPtr parent, int x, int y, uint width, uint height, uint border, ulong borderColor, ulong background);
    [DllImport(Lib)] public static extern int XSelectInput(IntPtr display, IntPtr window, long mask);
    [DllImport(Lib)] public static extern int XSetInputFocus(IntPtr display, IntPtr window, int revertTo, ulong time);
    [DllImport(Lib)] private static extern int XPending(IntPtr display);
    [DllImport(Lib)] private static extern int XNextEvent(IntPtr display, out Event e);
    [DllImport("libXtst.so.6")] public static extern int XTestFakeKeyEvent(IntPtr display, uint keycode, bool press, ulong delay);
    [DllImport("libc")] private static extern int setenv(string name, string value, int overwrite);

    [StructLayout(LayoutKind.Explicit, Size = 192)]
    private struct Event
    {
        [FieldOffset(0)] public int type;
        [FieldOffset(84)] public uint keycode;
    }

    /// <summary>The presses and releases of one key waiting on a connection, read.</summary>
    public static (int Presses, int Releases) CountKeys(IntPtr display, int keycode)
    {
        _ = XSync(display, false);
        int presses = 0, releases = 0;
        while (XPending(display) > 0)
        {
            _ = XNextEvent(display, out var e);
            if (e.keycode != (uint)keycode) continue;
            if (e.type == 2) presses++;
            else if (e.type == 3) releases++;
        }
        return (presses, releases);
    }

    public sealed class Server(Process process, string display) : IDisposable
    {
        public string Display { get; } = display;

        public void Dispose()
        {
            try { process.Kill(); process.WaitForExit(5000); } catch (InvalidOperationException) { /* gone already */ }
            process.Dispose();
        }
    }

    /// <summary>Starts Xvfb on a display nothing has, and points this process (Xlib reads $DISPLAY) at it.</summary>
    public static Server? Start(string xvfb)
    {
        for (var n = 91; n < 120; n++)
        {
            if (File.Exists($"/tmp/.X{n}-lock") || File.Exists($"/tmp/.X11-unix/X{n}")) continue;
            var info = new ProcessStartInfo(xvfb) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { $":{n}", "-screen", "0", "640x480x24", "-nolisten", "tcp" }) info.ArgumentList.Add(a);
            var process = Process.Start(info);
            if (process is null) return null;
            _ = process.StandardError.ReadToEndAsync();
            _ = process.StandardOutput.ReadToEndAsync();
            for (var i = 0; i < 100 && !File.Exists($"/tmp/.X11-unix/X{n}") && !process.HasExited; i++) Thread.Sleep(100);
            if (process.HasExited) { process.Dispose(); continue; }
            // .NET keeps its own copy of the environment; Xlib reads the C library's.
            _ = setenv("DISPLAY", $":{n}", 1);
            Environment.SetEnvironmentVariable("DISPLAY", $":{n}");
            return new Server(process, $":{n}");
        }
        return null;
    }
}
