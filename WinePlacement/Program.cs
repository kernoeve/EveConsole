// ═══════════════════════════════════════════════════════════════════════════════════════════
// EveConsole's placement helper for Linux: moves and resizes a game client from inside its own
// Wine prefix, with the same SetWindowPos call the Windows build makes (ClientWindows.Move).
//
// Why it exists: under Wine a Fixed Window client's X window has equal minimum and maximum
// sizes, which Wine derives from the Windows window's size, so every X window manager refuses
// to resize it from outside. A resize asked inside Wine changes the Windows window itself, and
// Wine then resizes the X window and its limits together, as the client's own change would.
//
// ⚠️ The same limit as ClientWindows: it only lists windows, reads their position and asks for
// a position and size. Never input, focus, styles, memory or capture. And it acts only on
// windows of the game client's process (exefile.exe), whatever it is asked.
//
// Run by EveConsole with the client's own Wine and prefix. One line in per request, one line
// out per answer, on standard input and output:
//   move <X11 window id> <x> <y> <width> <height>   →  ok | gone | refused | failed <error>
// It says "ready" once started, and exits when its input closes (EveConsole closed or gone).
// ═══════════════════════════════════════════════════════════════════════════════════════════

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace EveConsole.WinePlacement;

internal static class Program
{
    private const string ClientProcess = "exefile";

    // Where Wine's X11 driver records each top-level window's X window (winex11.drv, window.c).
    private const string X11WindowProperty = "__wine_x11_whole_window";

    private static int Main()
    {
        Console.Out.WriteLine("ready");
        Console.Out.Flush();
        while (Console.In.ReadLine() is { } line)
        {
            Console.Out.WriteLine(Handle(line));
            Console.Out.Flush();
        }
        return 0;
    }

    private static string Handle(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 6 || parts[0] != "move"
            || !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var xWindow)
            || !TryInts(parts.AsSpan(2), out var r))
            return "failed bad request";

        var window = WindowFor(xWindow);
        if (window == IntPtr.Zero) return "gone";
        if (!IsClient(window)) return "refused";

        // As the Windows build: no change of stacking or focus, and asynchronous, so a client
        // busy loading can't hold this up. EveConsole sees what arrived at its next look.
        const uint flags = SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS;
        return SetWindowPos(window, IntPtr.Zero, r[0], r[1], r[2], r[3], flags)
            ? "ok"
            : "failed " + Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture);
    }

    private static bool TryInts(ReadOnlySpan<string> parts, out int[] values)
    {
        values = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i])) return false;
        return true;
    }

    /// <summary>The top-level window Wine shows as this X window, or zero.</summary>
    private static IntPtr WindowFor(long xWindow)
    {
        var found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (GetProp(h, X11WindowProperty).ToInt64() != xWindow) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static bool IsClient(IntPtr window)
    {
        if (GetWindowThreadProcessId(window, out var pid) == 0) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.Equals(ClientProcess, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200, SWP_ASYNCWINDOWPOS = 0x4000;

    private delegate bool EnumWindowsProc(IntPtr h, IntPtr param);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr param);
    [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr h, string name);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, uint flags);
}
