namespace EveConsole.Services;

/// <summary>What the app records about its own workings only while somebody is looking into them.</summary>
public static class PerfDiagnostics
{
    private static bool? s_debugLogging;

    /// <summary>
    /// "Debug logging" in Settings: whether <see cref="AppErrorLogger.Debug"/> writes anything — the
    /// window not responding, slow UI work, slow writes. This machine's own, and in force at once.
    ///
    /// <para><b>Off</b> until turned on. ⚠️ These were logged as errors in every session once, and were
    /// most of the log: an error that did ask something of the user was easily missed among them.</para>
    /// </summary>
    public static bool DebugLogging
    {
        get => s_debugLogging ??= UiState.GetBool(UiState.DebugLogging, false);
        set => s_debugLogging = value;
    }

    /// <summary>Turns it on or off for this machine, now and from the next start.</summary>
    public static void ChooseDebugLogging(bool on)
    {
        DebugLogging = on;
        UiState.Set(UiState.DebugLogging, on ? "1" : null);
    }

    /// <summary>
    /// <see cref="EveConsole.Services.StartupTrace"/>: the first minutes of a run, step by step, with
    /// what was allocated by type and thread, in a file of its own in the temp folder.
    ///
    /// <para><b>Off.</b> Built to chase a start that froze for minutes in garbage collection, with
    /// nothing to say what was allocating (2026-11-07). Its file named each culprit in turn: the
    /// Worklist built a dozen times at once, the price tables copied for every plan, LibVLC made on
    /// the UI thread four times over, a contracts tracker half a million rows deep. Turn it on to
    /// see a slow start again; it costs nothing while off.</para>
    /// </summary>
    public static bool StartupTrace { get; set; }
}
