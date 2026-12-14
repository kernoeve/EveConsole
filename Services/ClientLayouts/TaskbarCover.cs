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
    /// Xfce: the monitor's panels are made docks (_NET_WM_WINDOW_TYPE_DOCK), which xfwm4 lets into
    /// the space its own panels reserve, where it holds every ordinary window and every one kept
    /// above out, and stacks over its panels; and kept below (_NET_WM_STATE_BELOW) while their
    /// layout isn't in front, under everything, so Xfce's panels and other programs come back.
    /// Measured with xfwm4 4.20: it takes a window's type changing while it shows.
    /// </summary>
    DockWhileInFront,
}

/// <summary>
/// Whether this desktop lets a layout cover the taskbar, and how. ⚠️ Decided by the desktop, not
/// by X11 or Wayland: each desktop's panel decides for itself what may cover it, so only desktops
/// whose way is known are offered it. Another is a new <see cref="TaskbarCoverWay"/> here once its
/// way is found and checked.
///
/// <para>⚠️ Not GNOME, by choice (2026-12-14). Its top bar can be hidden (GNOME Shell hides it on a
/// monitor holding a full screen window, and an invisible one of ours did that), but the space it
/// reserves stays reserved: Mutter keeps every window but a dock out of it, and a dock is stacked
/// over every ordinary window, or under all of them while the bar is hidden. Covering it would
/// mean panels that sit over other programs or under EVE, for 29 px GNOME users rarely want
/// covered anyway.</para>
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
        if (names.Contains("XFCE", StringComparer.OrdinalIgnoreCase)) return TaskbarCoverWay.DockWhileInFront;
        return TaskbarCoverWay.None;
    }
}
