using System.Reflection;
using Avalonia;
using Avalonia.Rendering;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>One entry of the Graphics list in Settings: the stored key and its label.</summary>
public sealed record GraphicsModeChoice(string Key, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// How the desktop app hands its frames to Windows: Avalonia's composition mode, chosen per
/// machine in Settings and read once at startup (#285).
///
/// <para>Automatic leaves Avalonia's own choice alone, which is WinUI composition on any Windows
/// EVE Console runs on, then DirectComposition, then the redirection surface. That is Avalonia's
/// recommended mode and stays the default. The others are there to try when a PC crashes or draws
/// badly in it: both crashes in #285 died on the WinUI composition's render-timer thread, though
/// that was never proven to be the cause.</para>
///
/// <para>⚠️ No low-latency DXGI swap chain on offer. It draws no transparency, and the Mumble
/// overlay is a see-through window.</para>
///
/// <para>⚠️ Every list ends in the redirection surface. Avalonia throws at start when none of the
/// modes it is given can run, and a setting must never be able to stop the app opening.</para>
///
/// <para>Windows only: Linux and macOS have no such choice, and the list is hidden there.</para>
/// </summary>
public static class GraphicsMode
{
    public const string Automatic         = "";
    public const string DirectComposition = "directcomposition";
    public const string Basic             = "redirection";

    /// <summary>The key in force for this run, fixed when Avalonia was set up.</summary>
    public static string Active { get; private set; } = Automatic;

    /// <summary>What is stored for this machine: one of the keys above, Automatic for anything else.</summary>
    public static string Chosen => Known(UiState.Get(UiState.GraphicsMode));

    /// <summary>Remembers a choice for the next start. Automatic removes the entry.</summary>
    public static void Choose(string key) =>
        AppConfig.SetUiState(UiState.GraphicsMode, Known(key) is { Length: > 0 } k ? k : null);

    /// <summary>A different mode is chosen than the one this run started with.</summary>
    public static bool RestartNeeded => Chosen != Active;

    /// <summary>The Graphics list, Automatic first.</summary>
    public static IReadOnlyList<GraphicsModeChoice> Choices() =>
    [
        new(Automatic,         SettingsText.GraphicsModeAutomatic),
        new(DirectComposition, SettingsText.GraphicsModeDirect),
        new(Basic,             SettingsText.GraphicsModeBasic),
    ];

    /// <summary>
    /// The options for Avalonia's Windows platform, or null to leave Avalonia's defaults exactly
    /// as they are. Called once, from <c>Program.BuildAvaloniaApp</c>, which also fixes
    /// <see cref="Active"/>.
    /// </summary>
    public static Win32PlatformOptions? PlatformOptions()
    {
        Active = Chosen;
        return CompositionModes(Active) is { } modes ? new Win32PlatformOptions { CompositionMode = modes } : null;
    }

    /// <summary>The composition modes a key stands for, in the order Avalonia tries them; null
    /// for Automatic.</summary>
    public static Win32CompositionMode[]? CompositionModes(string key) => key switch
    {
        DirectComposition => [Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface],
        Basic             => [Win32CompositionMode.RedirectionSurface],
        _                 => null,
    };

    /// <summary>
    /// The mode this run actually got, by name, for Settings to show beside the choice. Avalonia
    /// falls back down the list without a word when a mode cannot start, so what was chosen is not
    /// proof of what is drawing. Empty when it cannot be told.
    ///
    /// <para>⚠️ The WinUI and DirectComposition modes share a render thread, named
    /// DwmRenderTimerLoop: the thread both crashes in #285 died on. Only the redirection surface
    /// is off it.</para>
    /// </summary>
    public static string InUse() => Label(RenderTimerName());

    /// <summary>
    /// The type name of Avalonia's render timer, which in the GPU modes is the composition
    /// connection itself; null when there is none or it cannot be read.
    ///
    /// <para>⚠️ By reflection: Avalonia 11 keeps its locator's Current internal.</para>
    /// </summary>
    public static string? RenderTimerName()
    {
        try
        {
            var locator = typeof(AvaloniaLocator)
                .GetProperty("Current", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?
                .GetValue(null);
            return locator?.GetType().GetMethod("GetService", [typeof(Type)])?
                .Invoke(locator, [typeof(IRenderTimer)])?.GetType().Name;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// A render timer's type, by the name Settings shows for its mode; empty for one not known.
    ///
    /// <para>⚠️ The names are Avalonia 11.3's own and not promised. An unknown one shows nothing
    /// rather than a guess: the headless platform the checks run on has a timer of its own, and so
    /// would a later Avalonia that renamed these.</para>
    /// </summary>
    public static string Label(string? renderTimer) => renderTimer switch
    {
        "WinUiCompositorConnection"                  => SettingsText.GraphicsModeWinUi,
        "DirectCompositionConnection"                => SettingsText.GraphicsModeDirect,
        "DxgiConnection"                             => SettingsText.GraphicsModeDxgi,
        "DefaultRenderTimer" or "UiThreadRenderTimer" => SettingsText.GraphicsModeBasic,
        _                                            => "",
    };

    private static string Known(string? key) =>
        key is DirectComposition or Basic ? key : Automatic;
}
