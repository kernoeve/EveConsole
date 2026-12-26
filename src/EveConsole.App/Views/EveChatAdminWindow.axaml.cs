using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>Chat on a server, for whoever runs it.</summary>
public partial class EveChatAdminWindow : Window
{
    public EveChatAdminWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (DataContext is not EveChatAdminViewModel vm) return;
            vm.Confirm = message => new ConfirmDialog(message).ShowDialog<bool>(this);
            _ = vm.LoadAsync();
        };
    }

    private void OnDone(object? sender, RoutedEventArgs e) => Close();
}
