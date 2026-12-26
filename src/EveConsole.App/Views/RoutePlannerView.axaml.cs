using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;

namespace EveConsole.Views;

public partial class RoutePlannerView : UserControl
{
    private static readonly DataFormat<string> StopFormat = InProcessDrag.Format("EveConsole.RouteStop");

    public RoutePlannerView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is RouteTabViewModel { Saved: { } saved })
                saved.ConfirmDelete = message => OnUi.InvokeAsync(async () => TopLevel.GetTopLevel(this) is Window owner
                    && await new ConfirmDialog(message, title: MapText.TitleDeleteSavedRoute).ShowDialog<bool>(owner));
        };
    }

    private void OnSavedRoutesOpened(object? sender, EventArgs e) => _ = (DataContext as RouteTabViewModel)?.Saved?.RefreshAsync();

    private async void OnPasteStopsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RouteTabViewModel vm) return;
        var text = TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
        await vm.AddPastedAsync(text);
    }

    // ── The stops, dragged into another order ────────────────────────────────

    private async void OnStopPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: RouteStopVm stop } row || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
        // The buttons sit inside the same row; pressing one must not start a drag.
        if (e.Source is Control source && source.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        await InProcessDrag.RunAsync(e, StopFormat, stop, DragDropEffects.Move);
    }

    private void OnStopDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = InProcessDrag.Get<RouteStopVm>(e, StopFormat) is null ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnStopDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not RouteTabViewModel vm || sender is not Control { DataContext: RouteStopVm onto }
            || InProcessDrag.Get<RouteStopVm>(e, StopFormat) is not { } stop) return;
        vm.MoveStop(stop, vm.Stops.IndexOf(onto));
        e.Handled = true;
    }

    /// <summary>
    /// Set destination: who is logged in is read at the click, so the choice follows logins and
    /// logouts. Nobody, or one: straight away. More: a drop-down of All online, then each name.
    /// </summary>
    private async void OnSetDestinationClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RouteTabViewModel vm || sender is not Button button) return;
        var online = await vm.OnlineCharactersAsync();
        if (online.Count <= 1)
        {
            await vm.SendToAsync(online);
            return;
        }

        var items = new List<object>();
        var all = new MenuItem { Header = MapText.RouteAllOnline };
        all.Click += async (_, _) => await vm.SendToAsync(online);
        items.Add(all);
        items.Add(new Separator());
        foreach (var c in online)
        {
            var item = new MenuItem { Header = c.Label };
            item.Click += async (_, _) => await vm.SendToAsync([c]);
            items.Add(item);
        }
        new MenuFlyout { ItemsSource = items, Placement = PlacementMode.BottomEdgeAlignedRight }.ShowAt(button);
    }

    /// <summary>
    /// A right-click on a step of the route: put its system on the avoid list, or take it off —
    /// whichever it is not — and set that system alone as a destination. Built when asked, so the words match the list as it is now.
    /// </summary>
    private void OnStepContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Control source) return;
        var row = source.GetSelfAndVisualAncestors().OfType<DataGridRow>().FirstOrDefault();
        if (row?.DataContext is not RouteStepRowVm step) return;

        var avoided = RouteAvoidList.Contains(step.Step.SystemId);
        var item = new MenuItem
        {
            Header = string.Format(avoided ? MapText.AvoidRemove : MapText.AvoidAdd, step.Label),
        };
        item.Click += (_, _) => RouteAvoidList.Toggle(step.Step.SystemId);
        var items = new List<Control> { item };
        DestinationMenu.AddTo(items, row, step.Step.SystemId, step.Label);
        new ContextMenu { ItemsSource = items }.Open(row);
        e.Handled = true;
    }
}
