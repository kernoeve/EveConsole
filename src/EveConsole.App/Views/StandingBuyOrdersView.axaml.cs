using Avalonia.Controls;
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

    private Window GetWindow() => (TopLevel.GetTopLevel(this) as Window)!;
}
