using System.Collections.ObjectModel;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>One item on the Components tab: what the plan does with it now, what else it could do, and what was decided.</summary>
public sealed class PlanComponentRow(ProductionCalculatorViewModel plan, PlanComponent item) : ReactiveObject
{
    public static IReadOnlyList<Choice<bool?>> BuildOptions { get; } =
        [new(null, IndustryText.ChoiceFollow), new(true, IndustryText.SourceBuild), new(false, IndustryText.SourceBuy)];

    public PlanComponent Item => item;
    public int    TypeId      => item.TypeId;
    public string DisplayName => SdeNames.Type(item.TypeId, item.TypeName);
    public long   Needed      => item.Needed;
    public bool   IsProduct   => item.IsProduct;
    public string NowText     => item.IsProduct ? IndustryText.SourceFinalProduct : item.IsBuilt ? IndustryText.SourceBuild : IndustryText.SourceBuy;

    public decimal BuyUnit   => item.BuyUnit;
    public decimal BuildUnit => item.BuildUnit;
    /// <summary>For all of it. Nothing to say where it has no price to buy it at.</summary>
    public decimal BuildSaves     => item.BuyUnit > 0 ? (item.BuyUnit - item.BuildUnit) * item.Needed : 0;
    public string  BuyText        => IskText.PriceOrDash((double)item.BuyUnit);
    public string  BuildText      => IskText.PriceOrDash((double)item.BuildUnit);
    public string  BuildSavesText => item.BuyUnit > 0 ? BuildSaves.ToString("N0") : "—";

    public Choice<bool?> Build
    {
        get => BuildOptions.First(o => o.Value == (plan.Choices.Build.TryGetValue(item.TypeId, out var build) ? build : null));
        set
        {
            if (value is null || value == Build) return;   // null while the row's picker is taken down
            plan.ChooseBuild(item.TypeId, value.Value);
            this.RaisePropertyChanged();
        }
    }

    public bool    CanSetMe => item is { HasMe: true, IsProduct: false };
    public string  MeText   => item.HasMe ? item.Me.ToString() : "—";
    public decimal? TypedMe
    {
        get => plan.Choices.Me.TryGetValue(item.TypeId, out var me) ? me : null;
        set
        {
            if (value == TypedMe) return;
            plan.ChooseMe(item.TypeId, value is { } v ? (int)Math.Clamp(v, 0, 10) : null);
            this.RaisePropertyChanged();
        }
    }
    public decimal MeSort => TypedMe ?? (item.HasMe ? item.Me : -1);

    // ── The decryptor ─────────────────────────────────────────────────────────

    public bool   IsInvented    => item.IsInvented;
    public string DecryptorText => !item.IsInvented ? "" : plan.DecryptorName(plan.Choices.Decryptors.TryGetValue(item.TypeId, out var chosen) ? chosen : item.DecryptorId);
    public bool   HasOwnDecryptor => plan.Choices.Decryptors.ContainsKey(item.TypeId);

    public ObservableCollection<PlanDecryptorRow> Decryptors { get; } = [];

    private bool _isComparing;
    public bool IsComparing { get => _isComparing; private set => this.RaiseAndSetIfChanged(ref _isComparing, value); }

    private string _compareProblem = "";
    /// <summary>Why there is nothing to compare; empty when there is.</summary>
    public string CompareProblem
    {
        get => _compareProblem;
        private set { this.RaiseAndSetIfChanged(ref _compareProblem, value); this.RaisePropertyChanged(nameof(HasCompareProblem)); }
    }
    public bool HasCompareProblem => _compareProblem.Length > 0;

    public async Task CompareDecryptorsAsync()
    {
        if (IsComparing) return;
        IsComparing = true;
        try
        {
            Decryptors.Clear();
            CompareProblem = "";
            (var found, CompareProblem) = await plan.CompareDecryptorsAsync(item);
            foreach (var d in found) Decryptors.Add(new PlanDecryptorRow(this, d, plan.DecryptorName(d.TypeId)));
        }
        finally { IsComparing = false; }
    }

    /// <summary>A decryptor, 0 for none, or null to go back to the settings.</summary>
    public void ChooseDecryptor(PlanDecryptor? chosen)
    {
        plan.ChooseDecryptor(item, chosen);
        this.RaisePropertyChanged(nameof(DecryptorText));
        this.RaisePropertyChanged(nameof(HasOwnDecryptor));
    }

    /// <summary>The plan's choices were changed elsewhere, all at once.</summary>
    public void Refresh() => this.RaisePropertyChanged(string.Empty);

    public void OpenItem() => EntityNavigator.Instance.Item(item.TypeId);
}

/// <summary>One decryptor in the comparison for an item.</summary>
public sealed class PlanDecryptorRow(PlanComponentRow item, PlanDecryptor d, string name)
{
    public string Name       => name;
    public string ChanceText => d.Chance.ToString("P1");
    public int    Runs       => d.Runs;
    public string MeTeText   => $"{d.Me} / {d.Te}";
    public string CostText   => IskText.Exact((double)d.UnitCost);
    public string ProfitText => IskText.Exact((double)d.UnitProfit);
    public string HourText   => d.ProfitPerHour is { } v ? IskText.Exact((double)v) : "—";
    public decimal Profit    => d.UnitProfit;
    public void Use() => item.ChooseDecryptor(d);
}
