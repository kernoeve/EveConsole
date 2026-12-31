using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using EveConsole.Localization;

/// <summary>
/// Text that does not fit where it stands: a header its column is too narrow for, a date without its minutes. Looked
/// for in every picture and every inner tab, each kept once with the most it was short of. All of it goes to cut.tsv
/// in the output folder, widest first.
///
/// <para>What is chopped off, with no "…" to say so, fails the check: give it room, let it wrap, or trim it with its
/// whole text in a tooltip. Only in English, the language the pictures are looked at in.</para>
/// </summary>
static class CutText
{
    private sealed record Cut(string Shot, double Short, double Size, bool Dots, string Text);

    private static readonly Dictionary<(string View, string At, string Text), Cut> Found = [];

    /// <summary>What may be chopped: the title bar's status words, which give way to the tabs in a narrow window.</summary>
    private static readonly HashSet<(string View, string At)> MayBeCut = [("MainWindow", "text")];

    /// <summary>Less than this is a letter's own side room, or the rounding of a scaled screen.</summary>
    private const double Chopped = 3;

    public static void Note(TopLevel? window, string shot)
    {
        if (window is null) return;
        foreach (var t in window.GetVisualDescendants().OfType<TextBlock>())
        {
            if (!t.IsEffectivelyVisible || t.Text is not { Length: > 0 } text || t.Bounds.Width < 1) continue;
            // ⚠️ A symbol on its own with too little room is trimmed to nothing at all, and takes no height: an arrow
            // gone, not an arrow cut.
            var trims = t.TextTrimming != TextTrimming.None;
            if (trims && !string.IsNullOrWhiteSpace(text) && t.TextLayout.TextLines.All(l => l.Length == 0))
            {
                Keep(t, new Cut(shot, t.FontSize, t.FontSize, false, text.ReplaceLineEndings(" ")));
                continue;
            }
            var seen = Seen(t);
            if (seen.Width < 1 || seen.Height < 1) continue;

            using var free = new TextLayout(text, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, null,
                letterSpacing: t.LetterSpacing, fontFeatures: t.FontFeatures);
            var room  = new Rect(t.Bounds.Size).Deflate(t.Padding);
            var wraps = t.TextWrapping != TextWrapping.NoWrap;
            var wide  = wraps ? 0 : free.Width - Math.Min(room.Width, seen.Width);
            // Letters, not the line's own spare height: a line of 12 px text needs about 12 of its 15.
            var tall  = t.FontSize * (wraps ? 1 : text.Split('\n').Length) - Math.Min(room.Height, seen.Height);
            if (wide < 1.5 && tall < 1) continue;

            Keep(t, new Cut(shot, Math.Max(wide, tall), t.FontSize, trims, text.ReplaceLineEndings(" ")));
        }
    }

    private static void Keep(TextBlock t, Cut cut)
    {
        var key = (t.GetVisualAncestors().FirstOrDefault(a => a is UserControl or Window)?.GetType().Name ?? "", At(t),
                   Regex.Replace(cut.Text, @"\d", "0"));
        if (!Found.TryGetValue(key, out var old) || old.Short < cut.Short) Found[key] = cut;
    }

    /// <summary>What of it is inside everything that clips it. A list that scrolls is no limit: the rest is a scroll away.</summary>
    private static Rect Seen(TextBlock t)
    {
        var seen = new Rect(t.Bounds.Size);
        for (Visual? v = t.GetVisualParent(); v is not null && v is not (ScrollContentPresenter or ScrollViewer or DataGridRow or DataGridCellsPresenter or DataGridColumnHeadersPresenter or EveConsole.Controls.DataGridColumnGroups); v = v.GetVisualParent())
            if ((v.ClipToBounds || v is DataGridCell or DataGridColumnHeader) && v.TransformToVisual(t) is { } m)
                seen = seen.Intersect(new Rect(v.Bounds.Size).TransformToAABB(m));
        return seen;
    }

    private static string At(TextBlock t) =>
        t.FindAncestorOfType<DataGridColumnHeader>() is not null ? "header"
        : t.FindAncestorOfType<DataGridCell>() is not null ? "cell"
        : t.FindAncestorOfType<Button>() is not null ? "button" : "text";

    public static void Report()
    {
        Check.Where = "cut-off text";
        if (Languages.Active == Languages.English)
            foreach (var ((view, at, _), cut) in Found.Where(f => !f.Value.Dots && f.Value.Short >= Chopped && !MayBeCut.Contains((f.Key.View, f.Key.At))))
                Check.Fail($"{view}: the {at} '{cut.Text}' is {cut.Short:0} px short of room (see {cut.Shot})");
        Check.Count++;
        File.WriteAllLines(Path.Combine(Ui.OutDir, "cut.tsv"),
        Found.OrderByDescending(f => f.Value.Short).Select(f => string.Join('\t', f.Key.View, f.Key.At, f.Value.Dots ? "dots" : "cut",
            Math.Round(f.Value.Short), f.Value.Size, f.Value.Shot, f.Value.Text)));
    }
}
