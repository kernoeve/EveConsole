using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>A server's groups, for whoever runs it. Each change is saved as it is made.</summary>
public partial class GroupsWindow : Window
{
    public GroupsWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (DataContext is not GroupsViewModel vm) return;
            vm.Confirm = message => new ConfirmDialog(message).ShowDialog<bool>(this);
            _ = vm.LoadAsync();
        };
    }

    private void OnDone(object? sender, RoutedEventArgs e) => Close();
}
