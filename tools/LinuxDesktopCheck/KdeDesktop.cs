using System.Diagnostics;
using System.Text.RegularExpressions;
using Tmds.DBus.Protocol;

namespace EveConsole.Tools.LinuxDesktopCheck;

/// <summary>
/// A D-Bus of this check's own with a made-up Plasma and KWin on it: one floating panel 44 px thick along the bottom
/// of a 1920 by 1080 screen, drawn 8 px up from the edge. It never touches the desktop's own bus.
/// </summary>
internal sealed class KdeDesktop : IDisposable
{
    private readonly Process _daemon;
    private readonly DBusConnection _bus;

    public string Address { get; }

    /// <summary>What was asked of the two, in order.</summary>
    public List<string> Asked { get; } = [];

    private KdeDesktop(Process daemon, string address)
    {
        (_daemon, Address) = (daemon, address);
        _bus = new DBusConnection(address);
    }

    public static async Task<KdeDesktop?> StartAsync()
    {
        var info = new ProcessStartInfo("dbus-daemon") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in new[] { "--session", "--nofork", "--print-address" }) info.ArgumentList.Add(a);
        Process? daemon;
        try { daemon = Process.Start(info); }
        catch (System.ComponentModel.Win32Exception) { return null; }   // not installed
        if (daemon is null) return null;
        if (await daemon.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) is not { Length: > 0 } address)
        {
            daemon.Dispose();
            return null;
        }

        var desktop = new KdeDesktop(daemon, address);
        await desktop._bus.ConnectAsync();
        desktop._bus.AddMethodHandler(new Handler("/PlasmaShell", desktop.Plasma));
        desktop._bus.AddMethodHandler(new Handler("/Scripting", desktop.KWin));
        await desktop._bus.RequestNameAsync("org.kde.plasmashell", RequestNameOptions.None);
        await desktop._bus.RequestNameAsync("org.kde.KWin", RequestNameOptions.None);
        return desktop;
    }

    private void Plasma(MethodContext call)
    {
        Asked.Add(call.Request.MemberAsString!);
        using var reply = call.CreateReplyWriter("s");
        reply.WriteString("""
            [{"edge":"bottom","thickness":44,"floating":true,"hiding":"none","x":0,"y":0,"width":1920,"height":1080}]
            """);
        call.Reply(reply.CreateMessage());
    }

    private string _script = "";

    private void KWin(MethodContext call)
    {
        var member = call.Request.MemberAsString!;
        Asked.Add(member);
        switch (member)
        {
            case "loadScript":
            {
                _script = File.ReadAllText(call.Request.GetBodyReader().ReadString());
                using var reply = call.CreateReplyWriter("i");
                reply.WriteInt32(0);
                call.Reply(reply.CreateMessage());
                break;
            }
            case "run":
            {
                using (var reply = call.CreateReplyWriter(null!)) call.Reply(reply.CreateMessage());
                // What KWin does with callDBus: the script says where to, and the panel's surface is what it sends.
                var to = Regex.Match(_script, "callDBus\\(\"([^\"]+)\", \"([^\"]+)\", \"([^\"]+)\", \"([^\"]+)\"");
                using var report = _bus.GetMessageWriter();
                report.WriteMethodCallHeader(to.Groups[1].Value, to.Groups[2].Value, to.Groups[3].Value, to.Groups[4].Value, "s", MessageFlags.None);
                report.WriteString("[[0,1020,1920,60]]");
                _bus.TrySendMessage(report.CreateMessage());
                break;
            }
            default:
            {
                using var reply = call.CreateReplyWriter("b");
                reply.WriteBool(true);
                call.Reply(reply.CreateMessage());
                break;
            }
        }
    }

    public void Dispose()
    {
        _bus.Dispose();
        if (!_daemon.HasExited) _daemon.Kill();
        _daemon.Dispose();
    }

    private sealed class Handler(string path, Action<MethodContext> answer) : IPathMethodHandler
    {
        public string Path => path;
        public bool HandlesChildPaths => true;   // KWin's scripts are objects under /Scripting

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            answer(context);
            return ValueTask.CompletedTask;
        }
    }
}
