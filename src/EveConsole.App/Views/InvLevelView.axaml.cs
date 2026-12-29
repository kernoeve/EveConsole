using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using EveConsole.ViewModels;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Views;

public partial class InvLevelView : UserControl
{
    public InvLevelView()
    {
        InitializeComponent();
        // Row backgrounds are bound to each row's RowBackground (see InvLevelView.axaml) so they
        // update live as availability changes, rather than being set once on LoadingRow.
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is not InvLevelViewModel vm) return;

        vm.ShowAddGroupDialog = async (collections) =>
        {
            var dialog = new AddEditInvGroupDialog(null,
                (scope, text) => vm.SearchLocationsAsync(scope, text),
                collections);
            return await dialog.ShowDialog<InvGroupDialogResult?>(GetWindow());
        };

        vm.ShowEditGroupDialog = async (group, collections) =>
        {
            var existing = new InvGroupDialogResult(
                group.GroupName, group.Scope, group.LocationId, group.LocationName,
                group.IncludeAssets, group.IncludeIndustryJobs, group.IncludeMarketBuyOrders,
                group.IncludeContractsBuying, group.PackagedOnly, group.Multiplier, group.CollectionId,
                group.IncludeMarketSellOrders, group.IncludeContractsSelling);
            var dialog = new AddEditInvGroupDialog(existing,
                (scope, text) => vm.SearchLocationsAsync(scope, text),
                collections);
            return await dialog.ShowDialog<InvGroupDialogResult?>(GetWindow());
        };

        vm.ShowAddItemDialog = async () =>
        {
            var dialog = new AddItemDialog(async text =>
            {
                var results = await vm.SearchTypesAsync(text);
                return results.Select(r => new TypeResultVm(r.TypeId, r.Name)).ToList();
            });
            return await dialog.ShowDialog<AddItemDialogResult?>(GetWindow());
        };

        vm.ShowFitSelectorDialog = async () =>
        {
            var fitVm = vm.CreateFitSelectorViewModel();
            if (fitVm == null) return null;
            var win = new FitSelectorWindow(fitVm);
            return await win.ShowDialog<FitSelectorResult?>(GetWindow());
        };

        vm.ShowMarketGroupPickerDialog = async () =>
        {
            var pickerVm = new MarketGroupPickerViewModel(vm.GetBatchAddService()!);
            var win = new MarketGroupPickerWindow(pickerVm);
            return await win.ShowDialog<MarketGroupPickerResult?>(GetWindow());
        };

        vm.ShowBlueprintPickerDialog = async () =>
        {
            var svc    = vm.GetBatchAddService()!;
            var parks  = await svc.LoadParksAsync();
            var dialog = new BlueprintPickerDialog(
                text => svc.SearchBlueprintsAsync(text),
                parks);
            return await dialog.ShowDialog<BlueprintPickerResult?>(GetWindow());
        };

        vm.ShowConfirm = async message =>
        {
            var dlg = new ConfirmDialog(message);
            return await dlg.ShowDialog<bool>(GetWindow());
        };

        vm.ShowConfirmLargeGroup = async (groupName, count) =>
        {
            var dlg = new ConfirmDialog(
                Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.ConfirmAddLargeGroupOther), count));
            return await dlg.ShowDialog<bool>(GetWindow());
        };

        vm.ShowAddCollectionDialog = async () =>
        {
            var dlg = new NameDialog(AssetsText.TitleAddCollection, AssetsText.CollectionNameLabel);
            return await dlg.ShowDialog<string?>(GetWindow());
        };

        vm.ShowRenameCollectionDialog = async currentName =>
        {
            var dlg = new NameDialog(AssetsText.TitleRenameCollection, AssetsText.CollectionNameLabel, currentName);
            return await dlg.ShowDialog<string?>(GetWindow());
        };

        vm.ExportCollection = async (collectionId, name) =>
        {
            var top = TopLevel.GetTopLevel(this);
            if (top is null) return;

            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title             = AssetsText.TitleExportCollection,
                SuggestedFileName = $"{Safe(name)}.json",
                FileTypeChoices   = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
            });
            if (file is null) return;

            await using var stream = await file.OpenWriteAsync();
            await vm.ExportCollectionAsync(collectionId, stream);
        };

        vm.ImportCollection = async () =>
        {
            var top = TopLevel.GetTopLevel(this);
            if (top is null) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title          = AssetsText.ImportCollection,
                AllowMultiple  = false,
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
            });
            if (files.Count == 0) return;

            await using var stream = await files[0].OpenReadAsync();
            await vm.ImportCollectionAsync(stream);
        };
    }

    /// <summary>Collection names are free text and may hold characters a filename cannot.</summary>
    private static string Safe(string name)
    {
        var cleaned = new string(name
            .Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)
            .ToArray()).Trim();
        return cleaned.Length > 0 ? cleaned : "collection";
    }

    private void OnGridSorting(object? sender, DataGridColumnEventArgs e)
    {
        if (DataContext is not InvLevelViewModel vm) return;
        if (e.Column.Tag is not string prop) return;
        vm.SortByProperty(prop);
        e.Handled = true;
    }

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && DataContext is InvLevelViewModel vm)
        {
            vm.DeleteSelectedItemCommand.Execute().Subscribe();
            e.Handled = true;
        }
    }

    // ── Selection ─────────────────────────────────────────────────────────────

    /// <summary>Every highlighted item to the view model: the send-tos act on all of them, in
    /// whichever groups they are.</summary>
    private void OnGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not InvLevelViewModel vm) return;
        vm.SelectedItemRows   = MainGrid.SelectedItems.OfType<InvItemRow>().ToList();
        vm.SelectedHeaderRows = MainGrid.SelectedItems.OfType<InvHeaderRow>().ToList();
    }

    /// <summary>A right-click on a row that is not among those highlighted acts on that row; on
    /// one that is, on all of them.</summary>
    private void OnGridContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true) is { DataContext: { } row }
            && !MainGrid.SelectedItems.Contains(row))
            MainGrid.SelectedItem = row;
    }

    // ── Row links ─────────────────────────────────────────────────────────────
    //
    // One template covers collection, group and item rows in the first column, so both handlers
    // live here and each casts to the row kind its button belongs to.
    private void OnOpenItem(object? sender, RoutedEventArgs e)
        => ((sender as Control)?.DataContext as InvItemRow)?.OpenItem();

    private void OnOpenGroupLocation(object? sender, RoutedEventArgs e)
        => ((sender as Control)?.DataContext as InvGroupRow)?.OpenLocation();

    /// <summary>What a group or a collection is short of, to the production queue, from its own menu.</summary>
    private void OnQueueMissing(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is InvHeaderRow header) (DataContext as InvLevelViewModel)?.QueueMissing(header);
    }

    /// <summary>A group's or a collection's shortfall to the clipboard as multibuy text: what it
    /// lacks of each item to reach its target.</summary>
    private async void OnCopyShoppingList(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not InvHeaderRow group) return;
        var top  = TopLevel.GetTopLevel(this);
        var main = top as MainWindow;
        try
        {
            var text = group.ShoppingList();
            if (text.Length == 0)
            {
                _ = main?.ShowToastAsync(IndustryText.ToastNothingToCopy);
                return;
            }
            if (top?.Clipboard is not { } clipboard) return;
            await clipboard.SetTextAsync(text);
            _ = main?.ShowToastAsync(IndustryText.ToastCopied);
        }
        catch (System.Exception ex)
        {
            _ = main?.ShowToastAsync(string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    private Window GetWindow() => (TopLevel.GetTopLevel(this) as Window)!;
}
