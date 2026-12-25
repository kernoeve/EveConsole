using Avalonia.Media;
using EveConsole.Localization;

namespace EveConsole.Services;

public static class UiFonts
{
    /// <summary>
    /// The families the interface falls back to, in order, for characters its own font lacks —
    /// the active language's list, tried before the system's own choice. Empty for a language
    /// the interface font covers, which leaves the system's fallback exactly as it was.
    /// </summary>
    public static IReadOnlyList<FontFallback> Fallbacks() =>
        Languages.Active.Fonts.Select(f => new FontFallback { FontFamily = new FontFamily(f) }).ToList();
}
