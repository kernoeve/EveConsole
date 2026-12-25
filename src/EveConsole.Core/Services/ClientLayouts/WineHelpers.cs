using System.Collections.Concurrent;
using System.Diagnostics;

namespace EveConsole.Services.ClientLayouts;

/// <summary>
/// Resizes game clients on Linux, through EveConsole.WinePlacement.exe (WinePlacement/): a helper
/// run inside each client's own Wine prefix that makes the same SetWindowPos call as the Windows
/// build. One per prefix, kept running, started as soon as a client there is seen.
///
/// <para>⚠️ Why: the window manager can move a Wine client but not resize it. Wine gives a Fixed
/// Window client's X window equal minimum and maximum sizes, taken from its Windows window, and
/// window managers obey those. Asked inside Wine, the Windows window changes, and Wine changes
/// the X window and its limits with it. Tested with Proton: the game draws at the new size.</para>
///
/// <para>Where there is no helper to be had (no bundled helper, a client in a sandbox whose
/// environment we can't read, a Wine we can't find or that won't start it), a move is only the
/// window manager's, and a size it keeps is explained by PlacementNoticeKind.SizeNotAllowed.</para>
///
/// <para>Thread-safe: asked from the placement loop, stopped from the UI thread at exit.</para>
/// </summary>
internal static class WineHelpers
{
    private static readonly object Gate = new();

    /// <summary>By Wine and prefix: one helper serves every client sharing a wineserver.</summary>
    private static readonly Dictionary<string, Helper> Running = [];

    /// <summary>Client process to the helper it uses, or null once found to have none.</summary>
    private static readonly Dictionary<int, string?> ByProcess = [];

    /// <summary>A helper that wouldn't start isn't tried again for this long.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
    private static readonly Dictionary<string, DateTime> Failed = [];

    private static string HelperPath => Path.Combine(AppContext.BaseDirectory, "wine", "EveConsole.WinePlacement.exe");

    /// <summary>Starts the helper for a client's prefix if it isn't running, so a move doesn't wait on Wine.</summary>
    public static void Prepare(int pid) => _ = HelperFor(pid);

    /// <summary>
    /// Asks a client's helper for a position and size. False if it has none, and the window
    /// manager's move is all there is. Doesn't wait for the answer.
    /// </summary>
    public static bool TryMove(int pid, long xWindow, LayoutRect r) =>
        HelperFor(pid) is { } helper && helper.Send($"move {xWindow} {r.X} {r.Y} {r.Width} {r.Height}");

    /// <summary>Clients gone: their helpers stay for others in the same prefix, and exit with the app.</summary>
    public static void Forget(IEnumerable<int> gone)
    {
        lock (Gate)
            foreach (var pid in gone) ByProcess.Remove(pid);
    }

    public static IReadOnlyCollection<int> Known
    {
        get { lock (Gate) return [.. ByProcess.Keys]; }
    }

    /// <summary>
    /// Every helper stopped. ⚠️ Off the lock and side by side: each may take up to two seconds to
    /// go, and placement must not wait on that. Call it off the UI thread (ClientLayoutService.StopAsync).
    /// </summary>
    public static void StopAll()
    {
        List<Helper> stopping;
        lock (Gate)
        {
            stopping = [.. Running.Values];
            Running.Clear();
            ByProcess.Clear();
            Failed.Clear();
        }
        Parallel.ForEach(stopping, helper => helper.Dispose());
    }

    /// <summary>
    /// The client's helper, started if need be. ⚠️ Only the bookkeeping under the lock: reading the
    /// client's process and starting Wine happen outside it, so one slow Wine holds up nobody else.
    /// Two asking at once may both start one; the second to finish stops its own and uses the first.
    /// </summary>
    private static Helper? HelperFor(int pid)
    {
        if (pid <= 0) return null;
        lock (Gate)
        {
            if (ByProcess.TryGetValue(pid, out var known))
            {
                if (known is null) return null;
                if (Running.TryGetValue(known, out var running) && running.IsAlive) return running;
                Running.Remove(known);
            }
        }

        var wine = WineOf(pid);
        lock (Gate)
        {
            ByProcess[pid] = wine?.Key;
            if (wine is null || !File.Exists(HelperPath)) return null;
            if (Running.TryGetValue(wine.Key, out var shared) && shared.IsAlive) return shared;
            if (Failed.TryGetValue(wine.Key, out var at) && AppClock.UtcDateTime - at < RetryAfter) return null;
        }

        var started = Helper.Start(wine, HelperPath);
        Helper? first;
        lock (Gate)
        {
            if (started is null)
            {
                Failed[wine.Key] = AppClock.UtcDateTime;
                return null;
            }
            if (!Running.TryGetValue(wine.Key, out first) || !first.IsAlive)
            {
                Running[wine.Key] = started;
                return started;
            }
        }
        started.Dispose();
        return first;
    }

    /// <summary>How to run a program alongside a client: its Wine, and the environment that names its prefix.</summary>
    private sealed record Wine(string Loader, Dictionary<string, string> Environment)
    {
        public string Key => Loader + "|" + Environment.GetValueOrDefault("WINEPREFIX", "");
    }

    /// <summary>
    /// Read from the client's own process: its prefix, and the Wine that runs it. Proton names its
    /// libraries (WINEDLLPATH, files/lib/wine) beside its loader (files/bin/wine); a packaged Wine
    /// keeps them in /usr/lib/wine beside /usr/bin/wine; otherwise the loader the process itself
    /// was started from.
    /// </summary>
    private static Wine? WineOf(int pid)
    {
        Dictionary<string, string> env;
        try { env = ReadEnvironment(pid); }
        catch (IOException) { return null; }               // gone
        catch (UnauthorizedAccessException) { return null; } // another user's, or a sandbox

        if (!env.TryGetValue("WINEPREFIX", out var prefix) || !Directory.Exists(prefix)) return null;

        var loader = Existing(env.GetValueOrDefault("WINELOADER"));
        if (loader is null && env.TryGetValue("WINEDLLPATH", out var dllPath))
            foreach (var dir in dllPath.Split(':', StringSplitOptions.RemoveEmptyEntries))
                if ((loader = Existing(Path.Combine(dir, "..", "..", "bin", "wine"))) is not null) break;
        if (loader is null)
        {
            try
            {
                var exe = new FileInfo($"/proc/{pid}/exe").ResolveLinkTarget(true)?.FullName;
                if (exe is not null) loader = Existing(Path.Combine(Path.GetDirectoryName(exe)!, "wine"));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (loader is null) return null;

        // Only what names the prefix and how it synchronises: anything else of the client's
        // environment can point into a container (Proton's pressure-vessel) that we aren't in.
        // ⚠️ Never WINESERVERSOCKET: a file descriptor number in the client's process, not ours.
        var keep = new Dictionary<string, string> { ["WINEPREFIX"] = prefix, ["WINEDEBUG"] = "-all" };
        foreach (var name in (string[])["WINEDLLPATH", "WINEARCH", "WINEESYNC", "WINEFSYNC", "WINENTSYNC", "WINE_DISABLE_FAST_SYNC"])
            if (env.TryGetValue(name, out var value)) keep[name] = value;
        return new Wine(Path.GetFullPath(loader), keep);
    }

    private static string? Existing(string? path) => !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;

    private static Dictionary<string, string> ReadEnvironment(int pid)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in File.ReadAllText($"/proc/{pid}/environ").Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = entry.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0) env[entry[..eq]] = entry[(eq + 1)..];
        }
        return env;
    }

    /// <summary>One running helper. Requests go in on its input; its answers are read and dropped.</summary>
    private sealed class Helper : IDisposable
    {
        private readonly Process _process;

        /// <summary>
        /// Requests waiting to be written, by a thread of the helper's own. ⚠️ So a helper that has
        /// stalled (a Wine hung or still loading, its input pipe full) holds up nobody: a request is
        /// only ever queued, and one that doesn't fit is dropped, the window manager's move done anyway.
        /// </summary>
        private readonly BlockingCollection<string> _requests = new(boundedCapacity: 32);

        private readonly Thread _writer;

        private Helper(Process process)
        {
            _process = process;
            _writer = new Thread(Write) { IsBackground = true, Name = "Wine placement helper" };
            _writer.Start();
        }

        private void Write()
        {
            try
            {
                foreach (var request in _requests.GetConsumingEnumerable())
                {
                    _process.StandardInput.WriteLine(request);
                    _process.StandardInput.Flush();
                }
            }
            catch (IOException) { }                 // it went away
            catch (ObjectDisposedException) { }     // stopped while writing
            catch (InvalidOperationException) { }
        }

        public bool IsAlive
        {
            get
            {
                try { return !_process.HasExited; }
                catch (InvalidOperationException) { return false; }
            }
        }

        public static Helper? Start(Wine wine, string helperPath)
        {
            var info = new ProcessStartInfo(wine.Loader)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            info.ArgumentList.Add(helperPath);
            foreach (var (name, value) in wine.Environment) info.Environment[name] = value;
            // Not ours to pass on: what the app itself runs with could send Wine's loader astray.
            info.Environment.Remove("LD_LIBRARY_PATH");
            info.Environment.Remove("LD_PRELOAD");
            try
            {
                var process = Process.Start(info);
                if (process is null) return null;
                // Answers aren't waited for: the next look at the windows shows what arrived. Read
                // so the pipes never fill up and stall the helper.
                process.OutputDataReceived += (_, _) => { };
                process.ErrorDataReceived += (_, _) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                return new Helper(process);
            }
            catch (System.ComponentModel.Win32Exception) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        /// <summary>Queued, never waited on; false if it has gone or is too far behind.</summary>
        public bool Send(string request)
        {
            if (!IsAlive || _requests.IsAddingCompleted) return false;
            try { return _requests.TryAdd(request); }
            catch (InvalidOperationException) { return false; }   // stopped meanwhile
        }

        /// <summary>
        /// Its input closed, it exits by itself; stopped outright if it hasn't shortly after.
        /// ⚠️ Its input is only touched once the writer is done with it. Process input is a
        /// synchronized writer, so closing it waits for a write in progress, and a writer stuck on a
        /// full pipe (a stalled Wine, the case the queue is for) would have held this, and the app's
        /// exit, for good. Such a helper is killed first instead, which breaks the pipe and frees it.
        /// </summary>
        public void Dispose()
        {
            _requests.CompleteAdding();
            var drained = _writer.Join(500);
            try
            {
                if (drained)
                {
                    _process.StandardInput.Close();
                    if (!_process.WaitForExit(2000)) _process.Kill();
                }
                else
                {
                    _process.Kill();
                    _writer.Join(1000);
                }
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            _process.Dispose();
            if (drained || !_writer.IsAlive) _requests.Dispose();
        }
    }
}
