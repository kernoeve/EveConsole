using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>One character's worklist on a panel. See <see cref="PanelWorklistVm"/>.</summary>
public partial class PanelWorklistControl : UserControl
{
    public PanelWorklistControl() => InitializeComponent();

    /// <summary>False when the list drops down from a single line, which starts and stops the view model itself.</summary>
    public bool ManagesLifetime { get; init; } = true;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ManagesLifetime) (DataContext as PanelWorklistVm)?.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (ManagesLifetime) (DataContext as PanelWorklistVm)?.Dispose();
    }

    private Action? _togglePin;

    /// <summary>Shows the pin, for a list that drops down from a single line and is otherwise put away by a click elsewhere.</summary>
    public void ShowPin(Action toggle)
    {
        _togglePin = toggle;
        PinButton.IsVisible = true;
        SetPinned(false);
    }

    public void SetPinned(bool pinned)
    {
        PinButton.Classes.Set("pinned", pinned);
        ToolTip.SetTip(PinButton, pinned ? ClientLayoutsText.WorklistUnpin : ClientLayoutsText.WorklistPin);
    }

    private void OnPin(object? sender, RoutedEventArgs e) => _togglePin?.Invoke();

    private void OnToggle(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: WorklistRowVm row }) row.IsExpanded = !row.IsExpanded;
    }

    private void OnToggleGroup(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PanelWorklistGroupVm group }) group.IsExpanded = !group.IsExpanded;
    }

    /// <summary>A heading's arrow: pointing right while closed, down while open.</summary>
    public static readonly IValueConverter OpenTurn = new FuncValueConverter<bool, ITransform>(
        open => new RotateTransform(open ? 90 : 0));

    // The same links as the Worklist tool's rows; the tool they open goes where any tool opens.
    private void OnOpenRowItem(object? sender, RoutedEventArgs e) => ((sender as Control)?.DataContext as WorklistRowVm)?.OpenItem();
    private void OnOpenLocation(object? sender, RoutedEventArgs e) => ((sender as Control)?.DataContext as WorklistRowVm)?.OpenLocation();
    private void OnOpenChildItem(object? sender, RoutedEventArgs e) => ((sender as Control)?.DataContext as WorklistRowVm)?.OpenChildItem();

    /// <summary>A loop's stop or a trip ticked off as hauled — or a hauling service's trip as
    /// contracted, once its cargo is corrected to what went into the contract — as the Worklist
    /// tool does it, through the same worklist.</summary>
    private void OnMarkHauled(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: WorklistRowVm row } || DataContext is not PanelWorklistVm vm) return;
        if (vm.ContractedEditor(row) is { } editor) _ = ContractedAsync(vm, row, editor);
        else if (!row.IsCourierTick) _ = vm.MarkHauledAsync(row);
    }

    private async Task ContractedAsync(PanelWorklistVm vm, WorklistRowVm row, ContractedCargoVm editor)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var cargo = await new ContractedDialog { DataContext = editor }
            .ShowDialog<IReadOnlyList<(int TypeId, long Quantity)>?>(owner);
        if (cargo is { Count: > 0 }) await vm.MarkContractedAsync(row, cargo);
    }
}
