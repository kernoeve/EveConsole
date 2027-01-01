using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class SaleListingView : UserControl
{
    /// <summary>A section of the Overview: the list alone.</summary>
    public static readonly StyledProperty<bool> IsSectionProperty = AvaloniaProperty.Register<SaleListingView, bool>(nameof(IsSection));
    public bool IsSection { get => GetValue(IsSectionProperty); set => SetValue(IsSectionProperty, value); }

    public SaleListingView()
    {
        InitializeComponent();
    }

    // ⚠️ Only the tool's own table says what is picked. The Overview shows the same view model, and its table, on a tab
    // that is hidden, let go of the tool's row each time the list was read again.
    protected override void OnInitialized()
    {
        base.OnInitialized();
        if (!IsSection) ListingGrid.Bind(DataGrid.SelectedItemProperty, new Binding(nameof(SaleListingViewModel.SelectedRow)) { Mode = BindingMode.TwoWay });
    }

    private void OnOpenSalesTracker(object? sender, RoutedEventArgs e)
        => (DataContext as SaleListingViewModel)?.OpenSalesTracker?.Invoke();

    // Click rather than Command: a listing row is a plain object, and the row is reachable
    // through the button's own DataContext without giving every row its own commands.
    private void OnOpenBuyer(object? sender, RoutedEventArgs e) => Row(sender)?.OpenBuyer();
    private void OnOpenItem(object? sender, RoutedEventArgs e)  => Row(sender)?.OpenItem();

    private static SaleListingRowVm? Row(object? sender)
        => (sender as Control)?.DataContext as SaleListingRowVm;
}
