using EveConsole.Localization;

namespace EveConsole.ViewModels;

public enum FigureTone { Plain, Good, Warn, Bad }

/// <summary>
/// One of the few figures above a table that say what the table comes to: a small caption, the figure, and what goes with
/// it. A view model lists them in the order they matter; <c>Views/HeadlineFigures</c> draws them, the same in every tool.
///
/// <para>⚠️ Of the whole list, not of what a search box has narrowed it to.</para>
/// </summary>
public sealed record HeadlineFigure(string Caption, string Figure, FigureTone Tone = FigureTone.Plain)
{
    /// <summary>Beside the figure, small: what it is out of.</summary>
    public string Detail { get; init; } = "";

    /// <summary>How much of a limit is used, 0 to 1, drawn as a bar; null for no bar.</summary>
    public double? Filled { get; init; }

    /// <summary>An item named by the figure: its picture goes in front, and the name is written smaller than a number.</summary>
    public int TypeId { get; init; }

    /// <summary>Somebody named by the figure: a portrait's or a logo's path on EVE's image server (<c>WebImage</c>), in front the same way.</summary>
    public string? Portrait { get; init; }

    /// <summary>What that item brings, after its name.</summary>
    public string Gain { get; init; } = "";

    /// <summary>Shown while the mouse is over it, where the caption alone could be read two ways.</summary>
    public string? Tip { get; init; }

    public bool   IsGood     => Tone == FigureTone.Good;
    public bool   IsWarn     => Tone == FigureTone.Warn;
    public bool   IsBad      => Tone == FigureTone.Bad;
    public bool   IsItem     => TypeId > 0;
    public bool   IsNamed    => IsItem || Portrait is not null;
    public bool   HasBeside  => Detail.Length > 0 || Filled is not null;
    public bool   HasDetail  => Detail.Length > 0;
    public bool   HasBar     => Filled is not null;
    public double BarPercent => Math.Clamp(Filled ?? 0, 0, 1) * 100;

    /// <summary>How many rows carry the ⚠ that says to look before relying on them.</summary>
    public static HeadlineFigure Marked(int rows) =>
        new(MarketText.HeadCheckFirst, "⚠ " + Plurals.Format(MarketText.ResourceManager, nameof(MarketText.HeadMarkedOther), rows), FigureTone.Warn);
}
