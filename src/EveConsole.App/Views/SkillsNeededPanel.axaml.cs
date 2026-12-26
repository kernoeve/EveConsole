using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class SkillsNeededPanel : UserControl
{
    public SkillsNeededPanel() => InitializeComponent();

    private void OnOpenSkill(object? sender, RoutedEventArgs e) => ((sender as Control)?.DataContext as SkillNeedRow)?.OpenItem();

    private async void OnCopy(object? sender, RoutedEventArgs e) => await CopyAsync(this, (DataContext as SkillsNeededViewModel)?.ToCopy());

    /// <summary>Copies a list of skills, and says so in the main window: the list itself is too long to repeat there.</summary>
    public static async Task CopyAsync(Control from, string? list)
    {
        if (string.IsNullOrEmpty(list) || TopLevel.GetTopLevel(from)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(list);
        _ = MainWindow.From(from)?.ShowToastAsync(CharactersText.SkillsCopied);
    }
}
