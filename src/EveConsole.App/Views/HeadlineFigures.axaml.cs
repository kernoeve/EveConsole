using Avalonia;
using Avalonia.Controls;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class HeadlineFigures : UserControl
{
    public static readonly StyledProperty<IReadOnlyList<HeadlineFigure>?> ItemsProperty =
        AvaloniaProperty.Register<HeadlineFigures, IReadOnlyList<HeadlineFigure>?>(nameof(Items));

    public IReadOnlyList<HeadlineFigure>? Items { get => GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }

    public HeadlineFigures() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsProperty) Figures.ItemsSource = Items;
    }
}
