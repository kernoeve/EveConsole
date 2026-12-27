namespace EveConsole.Services;

/// <summary>
/// What Enter does where a message is written: sends it, or starts a new line for those who write several.
/// The same in every chat tool, and kept on this computer. Ctrl+Enter sends either way.
/// </summary>
public static class EnterKey
{
    private static bool? _breaks;

    /// <summary>It was changed, in whichever box.</summary>
    public static event Action? Changed;

    /// <summary>Whether Enter starts a new line.</summary>
    public static bool Breaks
    {
        get => _breaks ??= UiState.GetBool(UiState.ChatEnterBreaks, defaultValue: false);
        set
        {
            if (Breaks == value) return;
            _breaks = value;
            UiState.SetBool(UiState.ChatEnterBreaks, value);
            Changed?.Invoke();
        }
    }
}
