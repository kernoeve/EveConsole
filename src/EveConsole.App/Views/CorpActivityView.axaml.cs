using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using EveConsole.Models;
using EveConsole.ViewModels;
using EveConsole.Localization;

namespace EveConsole.Views;

public partial class CorpActivityView : UserControl
{
    public CorpActivityView()
    {
        InitializeComponent();
        ExportTop10Button.Click += (_, _) =>
        {
            if (DataContext is not CorpActivityViewModel vm) return;
            var text = vm.BuildTop10Export();
            _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
        };

        ExportTop10NoIskButton.Click += (_, _) =>
        {
            if (DataContext is not CorpActivityViewModel vm) return;
            var text = vm.BuildTop10ExportNoIsk();
            _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
        };

        PostTop10SlackButton.Click += (_, _) =>
        {
            if (DataContext is not CorpActivityViewModel vm) return;
            _ = vm.PostTop10ToSlackAsync(includeIsk: false);
        };

        ExportSummaryButton.Click += (_, _) =>
        {
            if (DataContext is not CorpActivityViewModel vm) return;
            var text = vm.BuildMonthlySummaryExport();
            _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
        };

        PostSummarySlackButton.Click += (_, _) =>
        {
            if (DataContext is not CorpActivityViewModel vm) return;
            _ = vm.PostMonthlySummaryToSlackAsync();
        };

        PostTop10DiscordButton.Click += (_, _) =>
        {
            if (DataContext is not CorpActivityViewModel vm) return;
            _ = vm.PostTop10ToDiscordAsync(includeIsk: false);
        };

        PostSummaryDiscordButton.Click += (_, _) =>
        {
            if (DataContext is not CorpActivityViewModel vm) return;
            _ = vm.PostMonthlySummaryToDiscordAsync();
        };

        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is not CorpActivityViewModel vm) return;

        if (_shown is not null) { _shown.Unpicked -= OnUnpicked; _shown.Refilled -= OnRefilled; }
        _shown = vm;
        vm.Unpicked += OnUnpicked;
        vm.Refilled += OnRefilled;

        vm.ShowStandingProjectDialog = async (existing) =>
        {
            var dialog = new StandingProjectDialog(vm.Service, existing);
            return await dialog.ShowDialog<CorpStandingProject?>(GetWindow());
        };

        vm.ConfirmSlackRepost = async (message) =>
        {
            var dlg = new ConfirmDialog(message);
            return await dlg.ShowDialog<bool>(GetWindow());
        };

        vm.ConfirmDelete = async () =>
        {
            var dlg = new ConfirmDialog(CorpText.ConfirmDeleteStandingProject);
            return await dlg.ShowDialog<bool>(GetWindow());
        };
    }

    // Click rather than Command: the row already carries the navigation itself, and reaching it
    // through the button's own DataContext avoids another ICommand per row.
    private void OnOpenProjectItem(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ((sender as Control)?.DataContext as StandingProjectRowVm)?.OpenItem();

    private void OnOpenProjectLocation(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ((sender as Control)?.DataContext as StandingProjectRowVm)?.OpenLocation();

    /// <summary>A contributor of the project in the panel.</summary>
    private void OnOpenRowCharacter(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ((sender as Control)?.DataContext as ProjectContributorVm)?.OpenCharacter();

    /// <summary>The ore on a mining row, in the Item Browser.</summary>
    private void OnOpenRowType(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ((sender as Control)?.DataContext as MiningLedgerRowVm)?.OpenType();

    private void OnOpenProjectCreator(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ((sender as Control)?.DataContext as CorpProjectRowVm)?.OpenCreator();

    // ── Killmail rows ─────────────────────────────────────────────────────────
    private void OnOpenKillVictim(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Kill(sender)?.OpenVictim();
    private void OnOpenKillVictimCorp(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Kill(sender)?.OpenVictimCorp();
    private void OnOpenKillVictimAlliance(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Kill(sender)?.OpenVictimAlliance();
    private void OnOpenKillFb(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Kill(sender)?.OpenFb();
    private void OnOpenKillFbCorp(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Kill(sender)?.OpenFbCorp();
    private void OnOpenKillFbAlliance(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Kill(sender)?.OpenFbAlliance();
    private void OnOpenKillShip(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Kill(sender)?.OpenShip();
    private void OnOpenKillSystem(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Kill(sender)?.OpenSystem();
    private void OnOpenKillRegion(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Kill(sender)?.OpenRegion();

    private static Activity24hKillRowVm? Kill(object? sender)
        => (sender as Control)?.DataContext as Activity24hKillRowVm;

    /// <summary>
    /// Double-click a killmail row to open it in the Killmail tool.
    ///
    /// <para>Walks up from whatever was actually tapped to find the row's own view model, rather
    /// than reading the list's SelectedItem: the row is full of links now, and a double-click that
    /// lands on one of those names must still open the kill.</para>
    /// </summary>
    private void OnKillRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not CorpActivityViewModel vm) return;

        for (var c = e.Source as Control; c is not null; c = c.Parent as Control)
            if (c.DataContext is Activity24hKillRowVm row)
            {
                vm.RequestOpenKillmail?.Invoke(row.KillMailId);
                return;
            }
    }

    // ── A pilot picked, in whichever list ─────────────────────────────────────

    private CorpActivityViewModel? _shown;

    /// <summary>The list whose row the panel is about, and which row: a refresh gives the list new ones.</summary>
    private DataGrid? _pickedIn;
    private object?   _pickedRow;

    private void OnMemberPicked(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not DataGrid { SelectedItem: ICorpMemberRow row } grid || DataContext is not CorpActivityViewModel vm) return;
        if (_pickedIn is { } other && !ReferenceEquals(other, grid)) { _pickedIn = null; other.SelectedItem = null; }
        (_pickedIn, _pickedRow) = (grid, row.RowKey);
        vm.ShowMember(row);
    }

    /// <summary>A double-click goes straight to the pilot, or the corporation, in the Entity Browser.</summary>
    private void OnMemberOpened(object? sender, TappedEventArgs e)
    {
        for (var c = e.Source as Control; c is not null; c = c.Parent as Control)
            if (c.DataContext is ICorpMemberRow row) { CorpActivityViewModel.OpenMember(row); return; }
    }

    private void OnTopRowTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ICorpMemberRow row && DataContext is CorpActivityViewModel vm) vm.ShowMember(row);
    }

    private void OnUnpicked()
    {
        if (_pickedIn is { } grid) grid.SelectedItem = null;
        (_pickedIn, _pickedRow) = (null, null);
    }

    private void OnRefilled()
    {
        if (_pickedIn is not { SelectedItem: null } grid || _pickedRow is null || grid.ItemsSource is not { } rows) return;
        foreach (var row in rows)
            if (row is ICorpMemberRow m && Equals(m.RowKey, _pickedRow)) { grid.SelectedItem = row; return; }
    }

    /// <summary>One button for whichever table is on the screen.</summary>
    private void OnColumns(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var grid = this.GetVisualDescendants().OfType<DataGrid>().FirstOrDefault(g => g.IsEffectivelyVisible && TableMemory.GetName(g) is not null);
        if (grid is not null) TableMemory.MenuOf(grid)?.Open(ColumnsButton);
    }

    private Window GetWindow() => (TopLevel.GetTopLevel(this) as Window)!;
}
