using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Localization;

namespace EveConsole.Views;

/// <summary>
/// Add/edit dialog for a standing buy order.
///
/// Mirrors StandingProjectDialog, and reuses the same two search helpers on
/// CorpActivityService — SearchSdeTypesAsync for the item, and
/// SearchSdeStationsAsync for the location, which already spans NPC stations,
/// player structures and corp structures.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "A window ends in OnClosed, not Dispose; the search token source holds no unmanaged resources.")]
public partial class StandingBuyOrderDialog : Window
{
    private readonly CorpActivityService _service;
    private readonly StandingBuyOrder?   _existing;

    private int?   _selectedTypeId;
    private string _selectedTypeName = "";
    private long?  _selectedLocationId;
    private string _selectedLocationName = "";

    private CancellationTokenSource? _cts;

    /// <summary>
    /// An item result as the list shows it: the name in the interface language, which the item
    /// template binds, over the result. ⚠️ The result keeps the English, and that is what is saved.
    /// </summary>
    private sealed record ShownType(SdeTypeResult Result, string Name);

    // Parameterless ctor for the XAML designer only.
    public StandingBuyOrderDialog() : this(null!, null) { }

    public StandingBuyOrderDialog(CorpActivityService service, StandingBuyOrder? existing)
    {
        InitializeComponent();
        _service  = service;
        _existing = existing;

        if (existing is null) return;

        // Not saved yet: a new order started from an item elsewhere, with no station.
        if (existing.Id != 0) Title = MarketText.TitleEditStandingBuyOrder;

        _selectedTypeId   = existing.TypeId;
        _selectedTypeName = existing.TypeName;
        // The search box keeps the English: it is searched with, and the search is on the
        // English column. The label says it as the screen names it.
        ItemSearchBox.Text          = existing.TypeName;
        ItemSelectedLabel.Text      = SdeNames.Type(existing.TypeId, existing.TypeName);
        ItemSelectedLabel.IsVisible = true;

        if (existing.LocationId == 0) return;

        // The station likewise: English in the box, as the screen names it in the label.
        _selectedLocationId   = existing.LocationId;
        _selectedLocationName = existing.LocationName;
        StationSearchBox.Text          = existing.LocationName;
        StationSelectedLabel.Text      = SdeNames.Location(existing.LocationId, existing.LocationName);
        StationSelectedLabel.IsVisible = true;
    }

    // ── Item search ──────────────────────────────────────────────────────────

    private async void OnItemSearchChanged(object? sender, TextChangedEventArgs e)
    {
        // ⚠️ The box saying exactly what was picked is the pick, not typing: the dialog fills the
        // box itself when it opens on an order, and the change it raises came after the
        // constructor — it cleared the item, so Edit, and an order started from another tool,
        // could not be saved without searching for the item again.
        if (_selectedTypeId is not null && ItemSearchBox.Text == _selectedTypeName) return;

        // Typing invalidates any previous pick, so a stale id can't be saved with
        // freshly typed text.
        _selectedTypeId   = null;
        _selectedTypeName = "";
        ItemSelectedLabel.IsVisible = false;
        ItemResultsBorder.IsVisible = false;

        var text = ItemSearchBox.Text ?? "";
        if (text.Length < 2) return;

        _cts?.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            await Task.Delay(250, ct);   // debounce
            var results = await _service.SearchSdeTypesAsync(text, ct);
            await SdeNames.EnsureLoadedAsync(ct);
            if (ct.IsCancellationRequested) return;
            // Named, and listed, as the screen shows them.
            ItemResultsList.ItemsSource = results
                .Select(r => new ShownType(r, SdeNames.Type(r.TypeId, r.Name)))
                .OrderBy(s => s.Name, StringComparer.CurrentCulture)
                .ToList();
            ItemResultsBorder.IsVisible = results.Count > 0;
        }
        catch (Exception) { }
    }

    private void OnItemSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (ItemResultsList.SelectedItem is not ShownType { Result: var r } shown) return;
        _selectedTypeId   = r.TypeId;
        _selectedTypeName = r.Name;
        ItemResultsBorder.IsVisible = false;
        ItemSelectedLabel.Text      = shown.Name;
        ItemSelectedLabel.IsVisible = true;
    }

    // ── Station / structure search ───────────────────────────────────────────

    private async void OnStationSearchChanged(object? sender, TextChangedEventArgs e)
    {
        // The box saying exactly what was picked: see OnItemSearchChanged.
        if (_selectedLocationId is not null && StationSearchBox.Text == _selectedLocationName) return;

        _selectedLocationId   = null;
        _selectedLocationName = "";
        StationSelectedLabel.IsVisible = false;
        StationResultsBorder.IsVisible = false;

        var text = StationSearchBox.Text ?? "";
        if (text.Length < 2) return;

        _cts?.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            await Task.Delay(250, ct);
            var results = await _service.SearchSdeStationsAsync(text, ct);
            if (ct.IsCancellationRequested) return;
            // Listed in the order of the names shown, which the list's template shows; each
            // result keeps the English that is saved.
            StationResultsList.ItemsSource = results
                .OrderBy(r => r.DisplayName, StringComparer.CurrentCulture)
                .ToList();
            StationResultsBorder.IsVisible = results.Count > 0;
        }
        catch (Exception) { }
    }

    private void OnStationSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (StationResultsList.SelectedItem is not SdeStationResult r) return;
        _selectedLocationId   = r.StationId;
        _selectedLocationName = r.Name;
        StationResultsBorder.IsVisible = false;
        StationSelectedLabel.Text      = r.DisplayName;
        StationSelectedLabel.IsVisible = true;
    }

    // ── Buttons ──────────────────────────────────────────────────────────────

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_selectedTypeId is null)
        {
            ShowError(MarketText.ErrPickItemType);
            return;
        }
        if (_selectedLocationId is null)
        {
            ShowError(MarketText.ErrPickStation);
            return;
        }

        var result = _existing ?? new StandingBuyOrder();
        result.TypeId       = _selectedTypeId.Value;
        result.TypeName     = _selectedTypeName;
        result.LocationId   = _selectedLocationId.Value;
        result.LocationName = _selectedLocationName;

        Close(result);
    }

    private void ShowError(string message)
    {
        ErrorLabel.Text      = message;
        ErrorLabel.IsVisible = true;
    }
}
