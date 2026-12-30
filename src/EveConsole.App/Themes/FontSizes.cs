namespace EveConsole.Themes;

/// <summary>
/// The sizes text comes in. A screen names one of these instead of writing a number, so the app's text can be
/// made larger or smaller here. <c>StructureTests</c> refuses a number.
///
/// <para>⚠️ Sizes are fixed when a screen is built, so they cannot follow a setting while the app runs. Zoom,
/// at the bottom right of the window, is what the user has for that.</para>
/// </summary>
public static class FontSizes
{
    /// <summary>The ▼ on a button that opens a menu.</summary>
    public const double Arrow = 8;

    /// <summary>A badge, never a sentence: a count on a picture.</summary>
    public const double Tiny = 10;

    /// <summary>What stands beside the main text: column headers, notes, dates, units.</summary>
    public const double Small = 11;

    /// <summary>What is read: table cells, labels, buttons, boxes.</summary>
    public const double Body = 12;

    /// <summary>A line that leads the ones under it, and the tabs inside a screen.</summary>
    public const double Lead = 13;

    /// <summary>The name of a section or a card.</summary>
    public const double Heading = 14;

    /// <summary>The name of the thing shown, and a total that matters.</summary>
    public const double Title = 16;

    /// <summary>The name of a page.</summary>
    public const double PageTitle = 18;

    /// <summary>A figure that is the answer.</summary>
    public const double Figure = 20;

    /// <summary>The largest text on a working screen.</summary>
    public const double Display = 24;
}
