using Avalonia.Media;

namespace EveConsole.Services;

/// <summary>The colours of <see cref="SecurityLevel"/>, as the map draws them.</summary>
public static class SecurityColors
{
    /// <summary>Public so the map legend can group the same stops it colours by.</summary>
    public static readonly (double Sec, Color Color)[] Ramp =
        [.. SecurityLevel.Ramp.Select(s => (s.Sec, Color.Parse(s.Hex)))];

    public static Color Of(double trueSecurity)
    {
        var s = SecurityLevel.Rounded(trueSecurity);
        foreach (var (sec, color) in Ramp)
            if (s >= sec) return color;
        return Ramp[^1].Color;   // null sec and below all share the 0.0 colour
    }
}
