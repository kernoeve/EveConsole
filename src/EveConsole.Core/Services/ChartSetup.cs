using EveConsole.Localization;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;

namespace EveConsole.Services;

/// <summary>What every chart is drawn with, on the screens and in the pictures a worker posts.</summary>
public static class ChartSetup
{
    public static void Apply() => LiveCharts.Configure(config =>
    {
        config.AddSkiaSharp().AddDefaultMappers();

        // Charts draw their text with Skia, outside Avalonia's font fallback. LiveCharts
        // finds a face for a character its own lacks, but by the character alone — and
        // Chinese, Japanese and Korean share characters with different shapes, so a
        // Chinese label could come out in a Japanese face. The language's own face, when
        // it has one.
        if (Languages.ChartTypeface() is { } face)
            config.HasTextSettings(new TextSettings { DefaultTypeface = face });
    });
}
