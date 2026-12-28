using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Localization;

namespace EveConsole.Views;

/// <summary>A contract in the dialog's results, against the order being edited.</summary>
public sealed record ContractChoice(OrderContract Contract, bool IsExact)
{
    public bool IsTaken => Contract.OnOrders.Length > 0;
    public override string ToString() => Contract.Headline;
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "A window ends in OnClosed, not Dispose; the search token source holds no unmanaged resources.")]
public partial class OrderEditDialog : Window
{
    private readonly Func<string, Task<List<TypeResultVm>>> _searchFunc;
    private readonly Func<string, Task<List<BuyerResultVm>>>? _buyerSearchFunc;
    private readonly Func<bool, Task<List<OrderContract>>>? _contractsFunc;
    /// <summary>The contracts to search, read once while the dialog is open; null until they are.</summary>
    private List<OrderContract>? _contracts;
    private readonly bool _isBuy;
    private bool _clearedByPick;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _buyerCts;
    private int _typeId;
    private string _typeName = "";

    // The picked buyer. A zero id means the typed text stands on its own — see OrderDialogResult.
    /// <summary>Set while the dialog fills its fields in, so those assignments do not read as
    /// the user typing. See the Edit Order block below.</summary>
    private bool   _loading;

    private long   _buyerId;
    private string _buyerType = "";
    private string _buyerName = "";

    // Parameterless ctor for the XAML previewer only.
    public OrderEditDialog() : this(_ => Task.FromResult(new List<TypeResultVm>()), null) { }

    public OrderEditDialog(Func<string, Task<List<TypeResultVm>>> searchFunc, OrderDialogResult? initial,
                           Func<string, Task<List<BuyerResultVm>>>? buyerSearchFunc = null,
                           IReadOnlyList<string>? knownLabels = null,
                           Func<bool, Task<List<OrderContract>>>? contractsFunc = null)
    {
        InitializeComponent();
        _contractsFunc   = contractsFunc;
        _isBuy           = initial?.IsBuy == true;
        ContractSearchBox.IsVisible = contractsFunc is not null;
        Opened += async (_, _) => await LoadContractsAsync();
        _searchFunc      = searchFunc;
        _buyerSearchFunc = buyerSearchFunc;

        // ⚠️ Known labels before the order's own, so a label already in use keeps its existing
        // spelling on the chip rather than gaining a second one that reads the same.
        LabelsField.SetKnown(knownLabels ?? []);
        LabelsField.SetLabels(initial?.Labels ?? []);

        if (initial is not null)
        {
            Title = SalesText.TitleEditOrder;
            // ⚠️ Assigning BuyerBox.Text raises TextChanged, which runs the buyer search and opens
            // the results list — for a buyer the user already picked and has not touched.
            //
            // Cleared on Opened rather than at the end of this block: setting Text before the
            // window is shown does not necessarily raise TextChanged there and then, and a flag
            // already back to false by the time the event arrives guards nothing. Held until the
            // window is up, which is the earliest moment any change can be the user's doing.
            _loading = true;
            Opened += (_, _) => _loading = false;
            _typeId = initial.TypeId;
            _typeName = initial.TypeName;
            SelectedTypeText.Text = SdeNames.Type(initial.TypeId, initial.TypeName);
            UnitsBox.Value = initial.Units;
            _buyerId   = initial.BuyerId;
            _buyerType = initial.BuyerType;
            _buyerName = initial.Buyer;
            SelectedBuyerText.Text = initial.Buyer.Length > 0 ? initial.Buyer : SalesText.NoneSelected;
            BuyerBox.Text = initial.Buyer;
            EstDateBox.Text = initial.EstimatedDate ?? "";
            PriceBox.Value = (decimal)initial.PurchasePrice;
            StatusBox.SelectedIndex = initial.Status switch { "completed" => 1, "canceled" => 2, _ => 0 };
            PriorityBox.IsChecked = initial.IsPriority;
            ContractBox.Text  = string.Join(", ", initial.LinkedContractIds ?? []);
            CompletedBox.Text = initial.CompletedOn ?? "";
        }

        UpdateOk();
    }

    private async void OnSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _cts?.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        var text = SearchBox.Text ?? "";
        if (text.Length < 2) { ResultsList.ItemsSource = null; ResultsBox.IsVisible = false; return; }

        try
        {
            await Task.Delay(200, ct);
            var results = await _searchFunc(text);
            if (ct.IsCancellationRequested) return;
            // Named as the screen shows them, in the order the search ranked them.
            ResultsList.ItemsSource = results.Select(r => new Shown<TypeResultVm>(r, SdeNames.Type(r.TypeId, r.Name))).ToList();
            ResultsBox.IsVisible = results.Count > 0;
        }
        catch (OperationCanceledException) { }
    }

    private void OnResultSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is Shown<TypeResultVm> { Result: var t } shown)
        {
            _typeId = t.TypeId;
            _typeName = t.Name;
            SelectedTypeText.Text = shown.Name;
            ResultsBox.IsVisible = false;   // collapse the results once an item is chosen
            UpdateOk();
        }
    }

    // ── Buyer picker ──────────────────────────────────────────────────────────
    //
    // Same shape as the item search above. ⚠️ Typing clears the picked id: the text and the id
    // must not drift apart, or an order would carry one buyer's name against another's id.
    private async void OnBuyerSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var text = BuyerBox.Text ?? "";
        if (text != _buyerName)
        {
            _buyerId = 0; _buyerType = ""; _buyerName = text;
            SelectedBuyerText.Text = text.Length > 0 ? string.Format(SalesText.NotLinked, text) : SalesText.NoneSelected;
        }

        // The picker belongs to typing. Anything that changes the text while the box is not focused
        // — filling the dialog in, or writing the chosen name back — must not open it.
        if (_buyerSearchFunc is null || !BuyerBox.IsFocused) return;

        _buyerCts?.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _buyerCts?.Dispose();
        _buyerCts = new CancellationTokenSource();
        var ct = _buyerCts.Token;

        if (text.Length < 3) { BuyerResultsList.ItemsSource = null; BuyerResultsBox.IsVisible = false; return; }

        try
        {
            await Task.Delay(250, ct);
            var results = await _buyerSearchFunc(text);
            if (ct.IsCancellationRequested) return;
            BuyerResultsList.ItemsSource = results;
            BuyerResultsBox.IsVisible    = results.Count > 0;
        }
        catch (OperationCanceledException) { }
    }

    private void OnBuyerSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (BuyerResultsList.SelectedItem is not BuyerResultVm b) return;

        _buyerId   = b.Id;
        _buyerType = b.EntityType;
        _buyerName = b.Name;
        SelectedBuyerText.Text  = b.Name;
        BuyerBox.Text           = b.Name;   // re-raises TextChanged; the name now matches, so the id survives
        BuyerResultsBox.IsVisible = false;
    }

    // ── Contract picker ───────────────────────────────────────────────────────
    //
    // Read once and searched here: the list is short, and what ranks a contract is the item, units
    // and price as they stand in this dialog, saved or not.
    private async Task LoadContractsAsync()
    {
        if (_contractsFunc is null) return;
        _contracts = await _contractsFunc(_isBuy);
        ShowLinkedContracts();
        if (ContractSearchBox.IsFocused) ShowContracts();   // clicked into before they were read
    }

    private void OnContractSearchFocused(object? sender, RoutedEventArgs e) => ShowContracts();

    private void OnContractSearchChanged(object? sender, TextChangedEventArgs e)
    {
        // The picker belongs to typing: clearing the box after a pick must not open it again.
        // ⚠️ Avalonia tells of the change after the pick is over, so it is remembered, not in progress.
        if (_clearedByPick) { _clearedByPick = false; return; }
        if (ContractSearchBox.IsFocused) ShowContracts();
    }

    private void ShowContracts()
    {
        if (_contracts is null)
        {
            NoContractsText.Text      = SalesText.ReadingContracts;
            NoContractsText.IsVisible = true;
            return;
        }

        var linked = ContractIds(ContractBox.Text);
        var units  = (int)(UnitsBox.Value ?? 1m);
        var price  = (double)(PriceBox.Value ?? 0m);
        var found  = OrderContractFinder.Search(_contracts.Where(c => !linked.Contains(c.ContractId)),
            ContractSearchBox.Text, _typeId, units, price);

        ContractResultsList.ItemsSource = found.Select(c => new ContractChoice(c, c.IsExact(_typeId, units, price))).ToList();
        ContractResultsBox.IsVisible    = found.Count > 0;
        NoContractsText.Text      = string.IsNullOrWhiteSpace(ContractSearchBox.Text) ? SalesText.NoContractsForItem : SalesText.NoContractsFound;
        NoContractsText.IsVisible = found.Count == 0;

        // It opens at the foot of the dialog, below what shows. Once it has been laid out.
        if (found.Count > 0)
            OnUi.Post(() => ContractResultsBox.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnContractSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (ContractResultsList.SelectedItem is not ContractChoice { Contract: var c }) return;

        ContractBox.Text = string.Join(", ", ContractIds(ContractBox.Text).Append(c.ContractId).Distinct());
        ContractResultsBox.IsVisible = false;
        if (string.IsNullOrEmpty(ContractSearchBox.Text)) return;   // nothing to clear, so nothing to be told of
        _clearedByPick = true;
        ContractSearchBox.Text = "";
    }

    private void OnContractIdsChanged(object? sender, TextChangedEventArgs e) => ShowLinkedContracts();

    /// <summary>Says what each id in the box is. One the search does not hold — too old, or not ours — is left out.</summary>
    private void ShowLinkedContracts()
    {
        var ids   = ContractIds(ContractBox.Text);
        var known = (_contracts ?? []).Where(c => ids.Contains(c.ContractId)).OrderBy(c => ids.IndexOf(c.ContractId));
        LinkedContractsText.Text      = string.Join("\n", known.Select(c => $"{c.Headline}\n{c.Detail}"));
        LinkedContractsText.IsVisible = LinkedContractsText.Text.Length > 0;
    }

    private void UpdateOk()
    {
        OkButton.IsEnabled = _typeId > 0;
        HintText.IsVisible = _typeId <= 0;
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_typeId <= 0) return;
        var status = StatusBox.SelectedIndex switch { 1 => "completed", 2 => "canceled", _ => "pending" };
        var est = string.IsNullOrWhiteSpace(EstDateBox.Text) ? null : EstDateBox.Text!.Trim();
        var completed = string.IsNullOrWhiteSpace(CompletedBox.Text) ? null : CompletedBox.Text!.Trim();
        Close(new OrderDialogResult(
            _typeId, _typeName,
            (int)(UnitsBox.Value ?? 1m),
            BuyerBox.Text ?? "",
            est,
            (double)(PriceBox.Value ?? 0m),
            status,
            PriorityBox.IsChecked == true,
            _buyerId, _buyerType,
            ContractIds(ContractBox.Text),
            completed,
            LabelsField.Labels.ToList()));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    /// <summary>The contract ids typed into the box, in order: separated by commas, spaces or
    /// new lines, anything that is not a positive number ignored.</summary>
    private static List<int> ContractIds(string? text) =>
        (text ?? "").Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s, out var id) ? id : 0)
            .Where(id => id > 0)
            .Distinct()
            .ToList();
}
