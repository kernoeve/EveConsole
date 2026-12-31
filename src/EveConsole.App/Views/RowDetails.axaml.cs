using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using EveConsole.Services;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>The panel beside a table that says more about the row picked. One width for every tool, kept on this computer.</summary>
public partial class RowDetails : UserControl
{
    private const string WidthKey = "row_details.width";
    private const int Narrowest = 260, Widest = 700;

    /// <summary>What only one tool has to show, between the heading and the figures.</summary>
    public static readonly StyledProperty<object?> ExtraProperty = AvaloniaProperty.Register<RowDetails, object?>(nameof(Extra));
    public object? Extra { get => GetValue(ExtraProperty); set => SetValue(ExtraProperty, value); }

    public RowDetails()
    {
        InitializeComponent();
        Width = Math.Clamp(UiState.GetLong(WidthKey, 340), Narrowest, Widest);
    }

    /// <summary>⚠️ Until it is given a row it inherits the tool's own view model, which is no row.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        IsVisible = DataContext is RowDetailsViewModel;
    }

    private void OnValueTapped(object? sender, TappedEventArgs e) => ((sender as Control)?.DataContext as RowDetailLine)?.Open?.Invoke();

    // It is docked at the right, so to the left is wider.
    private void OnDragged(object? sender, VectorEventArgs e) => Width = Math.Clamp(Width - e.Vector.X, Narrowest, Widest);
    private void OnDropped(object? sender, VectorEventArgs e) => UiState.SetLong(WidthKey, (long)Width);
}
