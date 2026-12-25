namespace EveConsole.Services;

/// <summary>The UI scale in force, for the services that need the number. UiScaleService, in the app, applies it.</summary>
public static class UiScaleSetting
{
    public static double Scale { get; set; } = 1.0;

    /// <summary>Raised after the scale changes.</summary>
    public static event Action? Changed;

    public static void Announce() => Changed?.Invoke();
}
