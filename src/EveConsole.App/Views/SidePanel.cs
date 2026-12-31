using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>A panel docked at the right of a table and dragged wider by its edge, for a tool whose panel is its own. Its width is kept on this computer.</summary>
public sealed class SidePanel : Grid
{
    private const int Narrowest = 300, Widest = 900;

    /// <summary>The tool, for what is kept.</summary>
    public static readonly StyledProperty<string> KeptAsProperty = AvaloniaProperty.Register<SidePanel, string>(nameof(KeptAs), "");
    public string KeptAs { get => GetValue(KeptAsProperty); set => SetValue(KeptAsProperty, value); }

    /// <summary>What it shows.</summary>
    public static readonly StyledProperty<Control?> ChildProperty = AvaloniaProperty.Register<SidePanel, Control?>(nameof(Child));
    [Avalonia.Metadata.Content]
    public Control? Child { get => GetValue(ChildProperty); set => SetValue(ChildProperty, value); }

    private string Key => $"side_panel.{KeptAs}.width";

    public SidePanel()
    {
        ColumnDefinitions = new ColumnDefinitions("Auto,*");
        var edge = new Thumb
        {
            Width = 5, Cursor = new Cursor(StandardCursorType.SizeWestEast),
            Template = new FuncControlTemplate<Thumb>((_, _) => { var line = new Border(); line.Bind(Border.BackgroundProperty, line.GetResourceObservable("BorderSubtleBrush")); return line; }),
        };
        // It is docked at the right, so to the left is wider.
        edge.DragDelta     += (_, e) => Width = Math.Clamp(Width - e.Vector.X, Narrowest, Widest);
        edge.DragCompleted += (_, _) => UiState.SetLong(Key, (long)Width);
        Children.Add(edge);
    }

    // Once the view has set everything: the width it gives is the one until it is dragged.
    protected override void OnInitialized()
    {
        base.OnInitialized();
        if (UiState.GetLong(Key, 0) is > 0 and var kept) Width = Math.Clamp(kept, Narrowest, Widest);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ChildProperty) return;
        if (change.OldValue is Control old) Children.Remove(old);
        if (change.NewValue is Control now) { SetColumn(now, 1); Children.Add(now); }
    }
}
