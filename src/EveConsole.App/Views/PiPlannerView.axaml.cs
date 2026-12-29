using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.Services.Pi;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>The Planner tab: the clipboard and the buttons in its rows; everything else is <see cref="PiPlannerViewModel"/>.</summary>
public partial class PiPlannerView : UserControl
{
    public PiPlannerView() => InitializeComponent();

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PiPlannerViewModel { Colony: { } row } || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(PiTemplateText.Write(row.Planned.Layout));
        MainWindow.From(this)?.ShowToastAsync(PiText.TemplateCopied);
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PiPlannerWantRow row } && DataContext is PiPlannerViewModel vm) vm.Remove(row);
    }
}
