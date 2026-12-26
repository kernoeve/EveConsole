using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>Asks which folder something goes in. Null if cancelled.</summary>
public partial class PickFolderDialog : Window
{
    public PickFolderDialog() : this([], null) { }

    public PickFolderDialog(IReadOnlyList<FolderChoice> folders, string? now)
    {
        InitializeComponent();
        Folders.ItemsSource  = folders;
        Folders.SelectedItem = folders.FirstOrDefault(f => f.Id == now);
    }

    private void OnMove(object? sender, RoutedEventArgs e) => Close(Folders.SelectedItem as FolderChoice);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
