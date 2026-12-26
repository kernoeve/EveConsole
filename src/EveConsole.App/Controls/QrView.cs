using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace EveConsole.Controls;

/// <summary>Draws a QR code: black on white in every theme, or a phone would not read it, with the blank edge it needs.</summary>
public sealed class QrView : Control
{
    /// <summary>The blank squares a reader needs on each side.</summary>
    private const int Edge = 4;

    public static readonly StyledProperty<bool[,]?> CodeProperty = AvaloniaProperty.Register<QrView, bool[,]?>(nameof(Code));

    /// <summary>The dark squares, by row and column.</summary>
    public bool[,]? Code { get => GetValue(CodeProperty); set => SetValue(CodeProperty, value); }

    static QrView() => AffectsRender<QrView>(CodeProperty);

    public override void Render(DrawingContext context)
    {
        if (Code is not { } code) return;
        var size   = code.GetLength(0);
        var room   = Math.Min(Bounds.Width, Bounds.Height);
        // Whole pixels to a square, so no line shows between two of them.
        var square = Math.Max(1, Math.Floor(room / (size + 2 * Edge)));
        var side   = square * (size + 2 * Edge);
        context.FillRectangle(Brushes.White, new Rect(0, 0, side, side));
        for (var r = 0; r < size; r++)
            for (var c = 0; c < size; c++)
                if (code[r, c]) context.FillRectangle(Brushes.Black, new Rect((c + Edge) * square, (r + Edge) * square, square, square));
    }
}
