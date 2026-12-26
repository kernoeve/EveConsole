using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>Sets up a server of the user's own on their Cloudflare account. Closing it stops what is running.</summary>
public partial class ServerSetupWindow : Window
{
    public ServerSetupWindow()
    {
        InitializeComponent();
        Opened += async (_, _) => { if (DataContext is ServerSetupViewModel vm) await vm.LoadAsync(); };
        Closed += (_, _) => (DataContext as ServerSetupViewModel)?.Close();
    }

    private async void OnCopyCallback(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is { } clipboard && CallbackBox.Text is { } text) await clipboard.SetTextAsync(text);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
