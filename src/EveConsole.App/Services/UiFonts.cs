using Avalonia.Media;
using EveConsole.Localization;

namespace EveConsole.Services;

public static class UiFonts
{
    /// <summary>
    /// The families the interface falls back to, in order, for characters its own font lacks —
    /// the active language's list, tried before the system's own choice.
    ///
    /// <para>⚠️ Then, on Windows, the font its symbols are drawn from. Left to itself Avalonia 12 looks first in
    /// whatever font it has already loaded, so once a colour emoji had been shown the gear and every other icon came
    /// from the emoji font: half as wide again, and in its own colours instead of the theme's.</para>
    /// </summary>
    public static IReadOnlyList<FontFallback> Fallbacks() =>
        [.. Languages.Active.Fonts.Concat(OperatingSystem.IsWindows() ? ["Segoe UI Symbol"] : [])
            .Select(f => new FontFallback { FontFamily = new FontFamily(f) })];
}
