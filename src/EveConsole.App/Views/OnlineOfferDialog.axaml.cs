using Avalonia.Controls;
using Avalonia.Interactivity;

namespace EveConsole.Views;

/// <summary>
/// Asks whether the user would like the online services, saying what they are. True to set them up,
/// false for no, and null when it was closed without an answer: asked again another time.
/// </summary>
public partial class OnlineOfferDialog : Window
{
    public OnlineOfferDialog() => InitializeComponent();

    private void OnYes(object? sender, RoutedEventArgs e) => Close(true);
    private void OnNo(object? sender, RoutedEventArgs e)  => Close(false);
}
