using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReactiveUI.Avalonia.Reactive;
using EveConsole.Models;
using EveConsole.ViewModels;
using EveConsole.Localization;

namespace EveConsole.Views;

public partial class StandingBuyOrdersView : ReactiveUserControl<StandingBuyOrdersViewModel>
{
    public StandingBuyOrdersView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not StandingBuyOrdersViewModel vm) return;

        // Dialogs are owned by the view, matching how CorpActivityView wires up the
        // standing-project dialog.
        vm.ShowDialog = async existing =>
        {
            var dialog = new StandingBuyOrderDialog(vm.SearchService, existing);
            return await dialog.ShowDialog<StandingBuyOrder?>(GetWindow());
        };

        vm.ConfirmDelete = async () =>
        {
            var dlg = new ConfirmDialog(MarketText.ConfirmDeleteStandingOrder);
            return await dlg.ShowDialog<bool>(GetWindow());
        };
    }

    // Each row carries its own navigation; these reach it through the button's DataContext.
    private static StandingBuyOrderRowVm? Row(object? sender)
        => (sender as Control)?.DataContext as StandingBuyOrderRowVm;

    private void OnOpenRowItem(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Row(sender)?.OpenItem();
    private void OnOpenRowLocation(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Row(sender)?.OpenLocation();
    private void OnOpenRowOwner(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Row(sender)?.OpenOwner();

    private async void OnCopyPrice(object? sender, RoutedEventArgs e)
    {
        if (Row(sender) is { } row) await CopyTextButton.CopyAsync(this, row.PriceToCopy);
    }

    /// <summary>An outbid order's right-click menu: the price to set, copied.</summary>
    private void OnRowMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not DataGrid grid
            || (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is not StandingBuyOrderRowVm { HasPriceToSet: true } row) return;
        grid.SelectedItem = row;
        e.Handled = true;
        MenuFor(row).Open(grid);
    }

    public ContextMenu MenuFor(StandingBuyOrderRowVm row)
    {
        var copy = new MenuItem { Header = string.Format(MarketText.MenuCopyPriceToSet, row.PriceToSetText) };
        copy.Click += async (_, _) => await CopyTextButton.CopyAsync(this, row.PriceToCopy);
        return new ContextMenu { Items = { copy } };
    }

    private Window GetWindow() => (TopLevel.GetTopLevel(this) as Window)!;
}
