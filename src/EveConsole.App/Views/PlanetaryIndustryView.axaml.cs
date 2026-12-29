using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class PlanetaryIndustryView : UserControl
{
    public PlanetaryIndustryView() => InitializeComponent();

    /// <summary>A double-click on a colony opens its detail.</summary>
    private void OnColonyDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PlanetaryIndustryViewModel vm) vm.OpenSelected();
    }

    /// <summary>A double-click on something a system makes looks for that product.</summary>
    private void OnFinderProductDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: PiFinderProductRow row } && DataContext is PlanetaryIndustryViewModel vm) vm.Finder.LookFor(row);
    }

    private async void OnCopyBringClick(object? sender, RoutedEventArgs e) => await CopyAsync((DataContext as PlanetaryIndustryViewModel)?.Visits.BringLines);
    private async void OnCopyFetchClick(object? sender, RoutedEventArgs e) => await CopyAsync((DataContext as PlanetaryIndustryViewModel)?.Visits.FetchLines);

    private async void OnCopyColonyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PlanetaryIndustryViewModel vm) await CopyAsync(await vm.TemplateTextAsync(), PiText.TemplateCopied);
    }

    private async void OnKeepColonyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PlanetaryIndustryViewModel vm) await vm.KeepAsTemplateAsync();
    }

    private async Task CopyAsync(string? lines, string? said = null)
    {
        if (string.IsNullOrEmpty(lines) || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(lines);
        _ = MainWindow.From(this)?.ShowToastAsync(said ?? PiText.VisitsCopied);
    }
}
