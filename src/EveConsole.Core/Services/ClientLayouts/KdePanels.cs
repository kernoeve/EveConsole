using System.Globalization;
using System.Text.Json;
using Tmds.DBus.Protocol;

namespace EveConsole.Services.ClientLayouts;

/// <summary>
/// Where KDE Plasma's panels are actually drawn, so a layout keeping to the work area stops at
/// them. Linux on KDE only (<see cref="TaskbarCoverWay.KeepAbove"/>), asked at run time over D-Bus;
/// nothing here is needed to build, or anywhere else.
///
/// <para>⚠️ Why the work area isn't enough: a floating Plasma panel is drawn lifted off the screen's
/// edge by its floating margin, but reserves only its own thickness at the edge, so it is drawn
/// over the last pixels of the work area (here: 44 px reserved, drawn 8 px up from the edge, so
/// 8 px over). X only knows what is reserved; Plasma and KWin know the rest:</para>
/// <list type="bullet">
/// <item>Plasma (its scripting, read only): each panel's edge, thickness, whether it floats or
/// hides, and its screen.</item>
/// <item>KWin (a read-only KWin script, which answers by calling back here): each panel's surface,
/// which is its thickness plus the floating margin on both sides.</item>
/// </list>
/// <para>So a panel is drawn from the screen's edge, in by the margin, out to its thickness. Read
/// again every so often, as panels can be changed at any time. Anything failing (no Plasma, no
/// KWin, scripting turned off) leaves the work area as X gives it, as before.</para>
/// </summary>
internal static class KdePanels
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(3);
    private const string ReportPath = "/EveConsole/KdePanels";

    private static readonly SemaphoreSlim Reading = new(1, 1);
    private static volatile IReadOnlyList<DrawnPanel> _drawn = [];
    private static DateTime _readAt = DateTime.MinValue;
    private static DateTime _failedAt = DateTime.MinValue;
    private static DBusConnection? _bus;
    private static TaskCompletionSource<string>? _waiting;
    private static string? _kwin;

    /// <summary>A panel along one edge of a screen: <see cref="Inner"/> is where its drawing stops, toward the middle.</summary>
    /// <param name="Edge">"top", "bottom", "left" or "right", as Plasma says.</param>
    /// <param name="Screen">Its screen, as Plasma gives it.</param>
    private readonly record struct DrawnPanel(string Edge, LayoutRect Screen, int Inner);

    /// <summary>For LinuxDesktopCheck: a bus of its own, with a made-up Plasma and KWin on it, in place of the desktop's.</summary>
    internal static string? BusForChecks { get; set; }

    private static bool Applies => BusForChecks is not null || OperatingSystem.IsLinux() && TaskbarCover.Way == TaskbarCoverWay.KeepAbove;

    /// <summary>Reads the panels again if what is known is old. Never throws; a failure keeps the work area as X gives it.</summary>
    public static async Task RefreshIfStaleAsync(CancellationToken ct)
    {
        if (!Applies) return;
        var now = AppClock.UtcDateTime;
        if (now - _readAt < Fresh || now - _failedAt < RetryAfter) return;
        if (!await Reading.WaitAsync(0, ct).ConfigureAwait(false)) return;
        try
        {
            _drawn = await ReadAsync(ct).ConfigureAwait(false);
            _readAt = now;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Not KDE as we know it, or not answering: the work area stays as X gives it.
            _drawn = [];
            _failedAt = now;
            _bus?.Dispose();
            _bus = null;
        }
        finally { Reading.Release(); }
    }

    /// <summary>A monitor's work area, stopped short of any panel drawn over it.</summary>
    public static LayoutRect Trim(LayoutRect monitor, LayoutRect work)
    {
        var drawn = _drawn;
        if (drawn.Count == 0) return work;
        int left = work.X, top = work.Y, right = work.Right, bottom = work.Bottom;
        foreach (var panel in drawn)
        {
            // Plasma gives screens as it sees them; X may see them scaled (XWayland under scaling).
            if (ScaleTo(panel.Screen, monitor) is not { } scale) continue;
            var inner = panel.Edge is "top" or "bottom"
                ? monitor.Y + (int)Math.Round((panel.Inner - panel.Screen.Y) * scale)
                : monitor.X + (int)Math.Round((panel.Inner - panel.Screen.X) * scale);
            switch (panel.Edge)
            {
                case "bottom": bottom = Math.Min(bottom, inner); break;
                case "top": top = Math.Max(top, inner); break;
                case "left": left = Math.Max(left, inner); break;
                case "right": right = Math.Min(right, inner); break;
            }
        }
        return right > left && bottom > top ? new LayoutRect(left, top, right - left, bottom - top) : work;
    }

    /// <summary>How much bigger X sees a screen than Plasma does, if they are the same screen.</summary>
    private static double? ScaleTo(LayoutRect plasma, LayoutRect x)
    {
        if (plasma.Width <= 0 || plasma.Height <= 0) return null;
        var scale = (double)x.Width / plasma.Width;
        bool Near(double a, double b) => Math.Abs(a - b) <= 2;
        return Near(plasma.X * scale, x.X) && Near(plasma.Y * scale, x.Y) && Near(plasma.Height * scale, x.Height) ? scale : null;
    }

    // ─── Asking ───────────────────────────────────────────────────────────────────────────────

    private static async Task<IReadOnlyList<DrawnPanel>> ReadAsync(CancellationToken ct)
    {
        var bus = await BusAsync().ConfigureAwait(false);
        var panels = ParsePanels(await CallStringAsync(bus, "org.kde.plasmashell", "/PlasmaShell", "org.kde.PlasmaShell",
            "evaluateScript", PlasmaScript).ConfigureAwait(false));
        if (panels.Count == 0) return [];
        var surfaces = await KWinSurfacesAsync(bus, ct).ConfigureAwait(false);

        var drawn = new List<DrawnPanel>();
        foreach (var p in panels)
        {
            // A panel that hides, or that windows may cover, isn't in the way of a layout.
            if (p.Hiding is not ("none" or "windowsgobelow")) continue;
            var surface = surfaces.FirstOrDefault(s => AlongEdge(s, p.Screen, p.Edge));
            int margin;
            if (!p.Floating) margin = 0;
            else if (surface.Width > 0)
                margin = Math.Max(0, ((p.Edge is "top" or "bottom" ? surface.Height : surface.Width) - p.Thickness) / 2);
            else continue;   // floating, and KWin didn't say how far: leave it to X's work area
            var s = p.Screen;
            var inner = p.Edge switch
            {
                "bottom" => s.Bottom - margin - p.Thickness,
                "top" => s.Y + margin + p.Thickness,
                "left" => s.X + margin + p.Thickness,
                "right" => s.Right - margin - p.Thickness,
                _ => (int?)null,
            };
            if (inner is { } i) drawn.Add(new DrawnPanel(p.Edge, s, i));
        }
        return drawn;
    }

    private static bool AlongEdge(LayoutRect surface, LayoutRect screen, string edge)
    {
        bool Near(int a, int b) => Math.Abs(a - b) <= 1;
        var across = edge is "top" or "bottom"
            ? surface.X < screen.Right && surface.Right > screen.X
            : surface.Y < screen.Bottom && surface.Bottom > screen.Y;
        return across && edge switch
        {
            "bottom" => Near(surface.Bottom, screen.Bottom),
            "top" => Near(surface.Y, screen.Y),
            "left" => Near(surface.X, screen.X),
            "right" => Near(surface.Right, screen.Right),
            _ => false,
        };
    }

    /// <summary>Plasma's own description of its panels and their screens. It only reads.</summary>
    private const string PlasmaScript = """
        var r = [];
        panels().forEach(function (p) {
            var g = screenGeometry(p.screen);
            r.push({ edge: p.location, thickness: p.height, floating: p.floating, hiding: p.hiding,
                     x: g.x, y: g.y, width: g.width, height: g.height });
        });
        print(JSON.stringify(r));
        """;

    private sealed record PlasmaPanel(string Edge, int Thickness, bool Floating, string Hiding, LayoutRect Screen);

    private static List<PlasmaPanel> ParsePanels(string json)
    {
        using var doc = JsonDocument.Parse(json.Trim());
        var panels = new List<PlasmaPanel>();
        foreach (var p in doc.RootElement.EnumerateArray())
        {
            int Int(string name) => p.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;
            string Text(string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            panels.Add(new PlasmaPanel(Text("edge"), Int("thickness"),
                p.TryGetProperty("floating", out var f) && f.ValueKind == JsonValueKind.True, Text("hiding"),
                new LayoutRect(Int("x"), Int("y"), Int("width"), Int("height"))));
        }
        return panels;
    }

    /// <summary>
    /// The panels' surfaces, from KWin. A KWin script can't return anything, so it calls back with
    /// them (<see cref="ReportHandler"/>); only KWin's own answer, while one is awaited, is taken.
    /// </summary>
    private static async Task<List<LayoutRect>> KWinSurfacesAsync(DBusConnection bus, CancellationToken ct)
    {
        _kwin = await CallStringAsync(bus, "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus",
            "GetNameOwner", "org.kde.KWin").ConfigureAwait(false);
        var name = $"eveconsole-panels-{Environment.ProcessId}";
        var file = Path.Combine(Path.GetTempPath(), name + ".js");
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting = answer;
        try
        {
            await File.WriteAllTextAsync(file, KWinScript(bus.UniqueName!), ct).ConfigureAwait(false);
            var id = await CallIntAsync(bus, "org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting", "loadScript", file, name).ConfigureAwait(false);
            if (id < 0) throw new InvalidOperationException("KWin wouldn't load the script");
            try
            {
                // KWin 6 names a loaded script /Scripting/Script<n>; KWin 5 named it /<n>.
                try { await CallAsync(bus, "org.kde.KWin", $"/Scripting/Script{id}", "org.kde.kwin.Script", "run").ConfigureAwait(false); }
                catch (DBusErrorReplyException) { await CallAsync(bus, "org.kde.KWin", $"/{id}", "org.kde.kwin.Script", "run").ConfigureAwait(false); }
                return ParseSurfaces(await answer.Task.WaitAsync(AnswerWithin, ct).ConfigureAwait(false));
            }
            finally
            {
                await CallAsync(bus, "org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting", "unloadScript", name).ConfigureAwait(false);
            }
        }
        finally
        {
            _waiting = null;
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>KWin's surfaces of its dock windows (the panels), sent back to us. It only reads.</summary>
    private static string KWinScript(string replyTo) => $$"""
        var r = [];
        var windows = workspace.stackingOrder;
        for (var i = 0; i < windows.length; i++) {
            var w = windows[i];
            if (!w.dock) continue;
            var g = w.frameGeometry;
            r.push([Math.round(g.x), Math.round(g.y), Math.round(g.width), Math.round(g.height)]);
        }
        callDBus("{{replyTo}}", "{{ReportPath}}", "org.eveconsole.KdePanels", "Report", JSON.stringify(r));
        """;

    private static List<LayoutRect> ParseSurfaces(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return [.. doc.RootElement.EnumerateArray()
            .Select(r => r.EnumerateArray().Select(v => v.GetInt32()).ToArray())
            .Where(v => v.Length == 4)
            .Select(v => new LayoutRect(v[0], v[1], v[2], v[3]))];
    }

    /// <summary>Takes KWin's answer to the script. Anyone else's, or one not awaited, is ignored.</summary>
    private sealed class ReportHandler : IPathMethodHandler
    {
        public string Path => ReportPath;

        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var request = context.Request;
            if (request.MemberAsString == "Report" && request.SignatureAsString == "s"
                && _kwin is { } kwin && request.SenderAsString == kwin)
                _waiting?.TrySetResult(request.GetBodyReader().ReadString());
            if (!context.NoReplyExpected)
            {
                using var reply = context.CreateReplyWriter(null!);
                context.Reply(reply.CreateMessage());
            }
            return ValueTask.CompletedTask;
        }
    }

    // ─── D-Bus ────────────────────────────────────────────────────────────────────────────────

    /// <summary>A session bus connection of our own, so our callback path sits on no one else's.</summary>
    private static async Task<DBusConnection> BusAsync()
    {
        if (_bus is { } bus) return bus;
        var address = BusForChecks ?? DBusAddress.Session ?? throw new InvalidOperationException("no session bus");
        bus = new DBusConnection(address);
        await bus.ConnectAsync().ConfigureAwait(false);
        bus.AddMethodHandler(new ReportHandler());
        _bus = bus;
        return bus;
    }

    private static MessageBuffer Request(DBusConnection bus, string destination, string path, string iface, string member, string[] args)
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(destination, path, iface, member,
            args.Length == 0 ? null! : new string('s', args.Length), MessageFlags.None);
        foreach (var arg in args) writer.WriteString(arg);
        return writer.CreateMessage();
    }

    private static Task CallAsync(DBusConnection bus, string destination, string path, string iface, string member, params string[] args) =>
        bus.CallMethodAsync(Request(bus, destination, path, iface, member, args));

    private static Task<string> CallStringAsync(DBusConnection bus, string destination, string path, string iface, string member, params string[] args) =>
        bus.CallMethodAsync(Request(bus, destination, path, iface, member, args), static (m, _) => m.GetBodyReader().ReadString(), null);

    private static Task<int> CallIntAsync(DBusConnection bus, string destination, string path, string iface, string member, params string[] args) =>
        bus.CallMethodAsync(Request(bus, destination, path, iface, member, args), static (m, _) => m.GetBodyReader().ReadInt32(), null);
}
