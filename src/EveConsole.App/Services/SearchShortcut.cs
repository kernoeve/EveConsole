using Avalonia.Input;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>
/// The keys that bring up the search box, on this PC: Ctrl+K, Cmd+K on macOS, unless changed or turned off. They count only in the
/// app's own windows, and only when what has the focus didn't use them itself.
/// </summary>
public static class SearchShortcut
{
    private const string Off = "off";

    public static KeyGesture Default { get; } = new(Key.K, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    /// <summary>Null while turned off.</summary>
    public static KeyGesture? Current { get; private set; } = Read();

    public static event Action? Changed;

    /// <summary>As shown; empty while turned off.</summary>
    public static string Text => Current is { } keys ? TextOf(keys) : "";

    public static string TextOf(KeyGesture keys) => keys.ToString("p", null);

    public static void Set(KeyGesture? keys)
    {
        Current = keys;
        UiState.Set(UiState.SearchShortcut, keys is null ? Off : keys.Equals(Default) ? null : keys.ToString());
        Changed?.Invoke();
    }

    /// <summary>Why these keys can't be it; null when they can. A key on its own is for typing, and those every text box has are taken.</summary>
    public static string? Refuse(KeyGesture keys)
    {
        var held = keys.KeyModifiers & ~KeyModifiers.Shift;
        if (held == KeyModifiers.None && keys.Key is not (>= Key.F1 and <= Key.F24)) return SettingsText.ShortcutNeedsModifier;
        return held is KeyModifiers.Control or KeyModifiers.Meta && keys.Key is Key.A or Key.C or Key.V or Key.X or Key.Y or Key.Z or Key.Enter or Key.Tab
            ? string.Format(SettingsText.ShortcutTaken, TextOf(keys)) : null;
    }

    private static KeyGesture? Read()
    {
        if (UiState.Get(UiState.SearchShortcut) is not { Length: > 0 } saved) return Default;
        if (saved == Off) return null;
        try { return KeyGesture.Parse(saved); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return Default; }
    }
}
