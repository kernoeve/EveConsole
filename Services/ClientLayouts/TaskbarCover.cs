namespace EveConsole.Services.ClientLayouts;

/// <summary>How a layout set to use the whole monitor gets the taskbar out of its way here.</summary>
public enum TaskbarCoverWay
{
    /// <summary>Not here: the desktop keeps its panel above every window, so layouts keep to the work area.</summary>
    None,

    /// <summary>Windows: the taskbar is told the layout's windows are full screen (TaskbarHint).</summary>
    WindowsShell,

    /// <summary>
    /// KDE Plasma: the monitor's panels are kept above (_NET_WM_STATE_ABOVE) while its layout is in
    /// front. KWin stacks windows kept above over its own panels; most desktops don't.
    /// </summary>
    KeepAbove,

    /// <summary>
    /// GNOME: GNOME Shell hides its top bar (and a dock that follows it) on a monitor holding a full
    /// screen window, unless a maximized window is above it. So while a layout is in front, an
    /// invisible full screen window of ours that takes no clicks stands on that monitor.
    /// </summary>
    FullScreenStandIn,
}

/// <summary>
/// Whether this desktop lets a layout cover the taskbar, and how. ⚠️ Decided by the desktop, not
/// by X11 or Wayland: each desktop's panel decides for itself what may cover it, so only desktops
/// whose way is known are offered it. Another is a new <see cref="TaskbarCoverWay"/> here once its
/// way is found and checked.
/// </summary>
public static class TaskbarCover
{
    public static TaskbarCoverWay Way { get; } = Detect(
        OperatingSystem.IsWindows(), OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"));

    /// <summary>False where "Use the full monitor" is turned off, and layouts keep to the work area.</summary>
    public static bool Available => Way != TaskbarCoverWay.None;

    /// <param name="desktop">XDG_CURRENT_DESKTOP: one or more names, colon separated ("ubuntu:GNOME", "KDE").</param>
    public static TaskbarCoverWay Detect(bool windows, bool linux, string? desktop)
    {
        if (windows) return TaskbarCoverWay.WindowsShell;
        if (!linux) return TaskbarCoverWay.None;
        var names = (desktop ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Contains("KDE", StringComparer.OrdinalIgnoreCase)) return TaskbarCoverWay.KeepAbove;
        if (names.Contains("GNOME", StringComparer.OrdinalIgnoreCase)) return TaskbarCoverWay.FullScreenStandIn;
        return TaskbarCoverWay.None;
    }
}
