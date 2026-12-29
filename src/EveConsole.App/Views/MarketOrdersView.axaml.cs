using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;
using ReactiveUI.Avalonia.Reactive;

namespace EveConsole.Views;

public partial class MarketOrdersView : ReactiveUserControl<MarketOrdersViewModel>
{
    public MarketOrdersView() => InitializeComponent();

    // Each row carries its own navigation; these reach it through the button's DataContext.
    private static MarketOrderRowVm? Row(object? sender) => (sender as Control)?.DataContext as MarketOrderRowVm;

    private void OnOpenItem(object? sender, RoutedEventArgs e)     => Row(sender)?.OpenItem();
    private void OnOpenLocation(object? sender, RoutedEventArgs e) => Row(sender)?.OpenLocation();
    private void OnOpenOwner(object? sender, RoutedEventArgs e)    => Row(sender)?.OpenOwner();

    private async void OnCopyPrice(object? sender, RoutedEventArgs e)
    {
        if (Row(sender) is OpenOrderRowVm row) await CopyTextButton.CopyAsync(this, row.PriceToCopy);
    }

    private void OnRowMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not DataGrid grid
            || (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is not MarketOrderRowVm row) return;
        grid.SelectedItem = row;
        e.Handled = true;
        MenuFor(row).Open(grid);
    }

    /// <summary>What can be done with an order: the price copied, and the item opened in the game or here.</summary>
    public ContextMenu MenuFor(MarketOrderRowVm row)
    {
        var menu = new ContextMenu();
        if (row is OpenOrderRowVm { HasPriceToSet: true } open)
        {
            var copy = new MenuItem { Header = string.Format(MarketText.MenuCopyPriceToSet, open.PriceToSetText) };
            copy.Click += async (_, _) => await CopyTextButton.CopyAsync(this, open.PriceToCopy);
            menu.Items.Add(copy);
        }
        var game = new MenuItem { Header = MarketText.MenuOpenInGameMarket, IsEnabled = false };
        menu.Items.Add(game);
        if (ViewModel is { } vm) _ = FillGameAsync(vm, game, row);

        var here = new MenuItem { Header = MarketText.MenuOpenInItemBrowser };
        here.Click += (_, _) => row.OpenItem();
        menu.Items.Add(here);
        return menu;
    }

    /// <summary>Whoever placed the order; where that isn't one of the user's characters, a list of those logged in.</summary>
    private async Task FillGameAsync(MarketOrdersViewModel vm, MenuItem item, MarketOrderRowVm row)
    {
        IReadOnlyList<CharacterPlace> online;
        string? offline;
        try { (online, offline) = await vm.GameCharactersAsync(row); }
        catch (Exception ex) { vm.Failed(nameof(FillGameAsync), ex); return; }

        if (offline is not null) { item.Header = string.Format(MarketText.MenuPilotNotLoggedIn, item.Header, Shown(offline)); return; }
        if (online.Count == 0)   { item.Header = string.Format(MapText.MenuNobodyLoggedIn, item.Header); return; }
        item.IsEnabled = true;
        if (online.Count == 1)
        {
            item.Header = string.Format(MarketText.MenuActionFor, item.Header, Shown(online[0].Name));
            item.Click += async (_, _) => await OpenInGameAsync(vm, row, online[0]);
            return;
        }
        foreach (var c in online)
        {
            var one = new MenuItem { Header = Shown(c.Name) };
            one.Click += async (_, _) => await OpenInGameAsync(vm, row, c);
            item.Items.Add(one);
        }
    }

    /// <summary>An underscore marks the menu's shortcut letter unless it is doubled.</summary>
    private static string Shown(string name) => name.Replace("_", "__", StringComparison.Ordinal);

    private async Task OpenInGameAsync(MarketOrdersViewModel vm, MarketOrderRowVm row, CharacterPlace character)
    {
        var (said, worked) = await vm.OpenInGameAsync(row, character);
        // Why it failed takes longer to read than that it worked.
        if (MainWindow.From(this) is { } main) await main.ShowToastAsync(said, worked ? 2.2 : 6);
    }
}
