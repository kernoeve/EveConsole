using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// The sales tax and broker fee boxes, the same two on Trade and Industry Opportunities. One pair of figures behind them
/// all (<see cref="SellingCosts"/>), so changed in one tool they are changed in the other and in a scheduled post.
/// </summary>
public sealed class SellingCostsViewModel(SellingCosts costs) : ReactiveObject
{
    private string _taxPct = "", _feePct = "", _taxHint = "", _feeHint = "";

    /// <summary>As typed; empty to go by the wallet.</summary>
    public string TaxPct { get => _taxPct; set => this.RaiseAndSetIfChanged(ref _taxPct, value ?? ""); }
    public string FeePct { get => _feePct; set => this.RaiseAndSetIfChanged(ref _feePct, value ?? ""); }

    /// <summary>What an empty box uses: the wallet's rate.</summary>
    public string TaxHint { get => _taxHint; private set => this.RaiseAndSetIfChanged(ref _taxHint, value); }
    public string FeeHint { get => _feeHint; private set => this.RaiseAndSetIfChanged(ref _feeHint, value); }

    private bool _loaded;
    // What the boxes held when they were last filled or kept: anything else in them was typed since, and stays.
    private string _keptTax = "", _keptFee = "";

    /// <summary>
    /// Again each time the tool is shown: the other tool may have changed them.
    /// ⚠️ The boxes are filled before it returns. Industry Opportunities calculates by itself straight after, which keeps
    /// what the boxes hold: still empty, they would wipe the rates typed before.
    /// </summary>
    public async Task LoadAsync()
    {
        var (tax, fee) = await costs.TypedAsync();
        var wallet     = await costs.FromWalletAsync();
        await OnUi.InvokeAsync(() =>
        {
            if (TaxPct == _keptTax) TaxPct = _keptTax = tax?.ToString("0.###", CultureInfo.CurrentCulture) ?? "";
            if (FeePct == _keptFee) FeePct = _keptFee = fee?.ToString("0.###", CultureInfo.CurrentCulture) ?? "";
            TaxHint = (wallet.SalesTax * 100).ToString("0.##", CultureInfo.CurrentCulture);
            FeeHint = (wallet.BrokerFee * 100).ToString("0.##", CultureInfo.CurrentCulture);
            _loaded = true;
        });
    }

    /// <summary>Keeps what is typed, before it is used. Returns what is wrong with it, or null.</summary>
    public async Task<string?> SaveAsync()
    {
        if (!TryPct(TaxPct, out var tax)) return CommonText.ErrSalesTaxPct;
        if (!TryPct(FeePct, out var fee)) return CommonText.ErrBrokerFeePct;
        if (!_loaded) return null;
        var (taxText, feeText) = (TaxPct, FeePct);
        await costs.SetAsync(tax, fee);
        (_keptTax, _keptFee) = (taxText, feeText);
        return null;
    }

    /// <summary>"3.6" and "3.6%" both; nothing typed is no figure, and no mistake.</summary>
    internal static bool TryPct(string? text, out decimal? pct)
    {
        pct = null;
        var typed = (text ?? "").Trim().TrimEnd('%').Trim();
        if (typed.Length == 0) return true;
        if (!decimal.TryParse(typed, NumberStyles.Number, CultureInfo.CurrentCulture, out var v) || v is < 0 or > 100) return false;
        pct = v;
        return true;
    }
}
