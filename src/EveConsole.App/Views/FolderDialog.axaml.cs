using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>A folder's name, place and rules. Null if cancelled.</summary>
public partial class FolderDialog : Window
{
    public FolderDialog()
    {
        InitializeComponent();
        Opened += (_, _) => NameBox.Focus();
    }

    private void OnSave(object? sender, RoutedEventArgs e) => Close((DataContext as FolderEditViewModel)?.Result);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
