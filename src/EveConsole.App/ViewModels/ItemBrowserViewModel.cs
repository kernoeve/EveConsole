using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data.Common;
using System.Globalization;
using System.Reactive.Linq;
using Avalonia.Collections;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI;
using SkiaSharp;
using Avalonia.Media;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

// ── Tree node types ───────────────────────────────────────────────────────────

/// <summary>A row of the market tree: a group, or an item, which has nothing to open.</summary>
public interface IMarketTreeNode
{
    bool IsExpanded { get; set; }
}

public class MarketGroupNode : ReactiveObject, IMarketTreeNode
{
    public int    GroupId  { get; init; }
    public string Name     { get; init; } = "";
    public ObservableCollection<object> Children { get; } = [];
    public bool   HasItems => Children.Count > 0;

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set => this.RaiseAndSetIfChanged(ref _isExpanded, value);
    }
}

public class TypeNode : IMarketTreeNode
{
    public bool   IsExpanded    { get; set; }
    public int    TypeId        { get; init; }
    public string Name          { get; init; } = "";
    public int    MarketGroupId { get; init; }
}

/// <summary>A quickbar folder or item as the Quickbar tab shows it.</summary>
public class QuickbarNodeVm : ReactiveObject
{
    /// <summary>The folder's id; null for an item.</summary>
    public string? FolderId { get; init; }
    /// <summary>The item; null for a folder.</summary>
    public int?    TypeId   { get; init; }
    public string  Name     { get; init; } = "";
    public bool    IsFolder => TypeId is null;
    public ObservableCollection<QuickbarNodeVm> Children { get; } = [];

    /// <summary>Told when the folder is opened or closed, so a rebuild can leave it as it was.</summary>
    public Action<bool>? Expanded { get; init; }

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set { this.RaiseAndSetIfChanged(ref _isExpanded, value); Expanded?.Invoke(value); }
    }
}

// ── Period filter ─────────────────────────────────────────────────────────────

public record PeriodOption(string Label, int Days); // Days=-1 means All Time

// ── Search result ─────────────────────────────────────────────────────────────

public class TypeSearchResult
{
    public int    TypeId    { get; init; }
    public string Name      { get; init; } = "";
    public string GroupPath { get; init; } = "";
}

// ── Item display models ────────────────────────────────────────────────────────

/// <summary>
/// One LP store offer for the item on screen. <paramref name="LpHeld"/> is the largest
/// balance any of the logged-in characters has with that corporation — the offer is only
/// actionable if one character can cover it, so the max is the meaningful figure rather
/// than the sum.
/// </summary>
public record LpOfferVm(
    long   CorporationId,
    string CorporationName,
    int    Quantity,
    int    LpCost,
    long   IskCost,
    int    AkCost,
    int    LpHeld,
    IReadOnlyList<string> RequiredItems,
    double? IskPerLp)
{
    /// <summary>The NPC corporation running this store.</summary>
    public void OpenCorporation() =>
        EntityNavigator.Instance.Entity(EntityKind.NpcCorp, CorporationId);

    /// <summary>Blank when the offer could not be valued — no price on the item itself, or
    /// on something it consumes. Zero would read as "worthless", which is a different
    /// claim from "unknown".</summary>
    public string IskPerLpText => IskPerLp is null
        ? "—"
        : IskPerLp.Value >= 100 ? $"{IskPerLp.Value:N0} ISK/LP"
        : IskPerLp.Value >= 1   ? $"{IskPerLp.Value:N2} ISK/LP"
                                : $"{IskPerLp.Value:N4} ISK/LP";

    /// <summary>Red below zero — the offer costs more than the item fetches, so the LP is
    /// doing nothing for you.</summary>
    public IBrush IskPerLpColor => IskPerLp is null ? Palette.TextFaint
                                 : IskPerLp.Value < 0 ? Palette.Bad
                                 : Palette.Good;

    /// <summary>
    /// Always shown, including for a single unit. This was a field rather than a property,
    /// which bindings cannot read at all, so the column was blank for every offer — and it
    /// also hid the quantity when it was 1, which reads the same as missing data.
    /// </summary>
    public string QuantityText => Quantity.ToString("N0");
    public string LpText       => $"{LpCost:N0} LP";
    public string IskText      => IskCost > 0 ? $"{IskCost:N0} ISK" : "—";
    public string AkText       => AkCost  > 0 ? $"{AkCost:N0} AK"   : "";
    public string RequiredText => RequiredItems.Count == 0 ? "—" : string.Join(", ", RequiredItems);

    public bool   CanAfford    => LpHeld >= LpCost;
    public string HeldText     => LpHeld > 0 ? $"{LpHeld:N0} LP" : AssetsText.LpHeldNone;
    /// <summary>Green when a character can cover it today, muted when they cannot.</summary>
    public IBrush HeldColor    => CanAfford ? Palette.Good : Palette.TextFaint;
}

public record AttrDisplayVm(string Name, string ValueText);
public record AttrGroupVm(string CategoryName, IReadOnlyList<AttrDisplayVm> Attrs);
public record BlueprintMatVm(string MaterialName, int MaterialTypeId, int Quantity);
public record BlueprintVm(string BlueprintName, int BlueprintTypeId, IReadOnlyList<BlueprintMatVm> Materials);
public record MaterialUseVm(string BlueprintName, int BlueprintTypeId, string ProductName);

/// <summary>
/// The refine ceilings, and which one an item is judged against.
///
/// <para>⚠️ Two of them, decided by the CATEGORY of the thing going in. Asteroid — ore, ice and
/// moon ore alike — runs the ore formula and tops out around 90.6%: a rigged Tatara in nullsec
/// with Reprocessing, Reprocessing Efficiency and the ore-specific skill at V, plus implants.
/// Everything else is scrapmetal, where the only multiplier is Scrapmetal Processing V on a 50%
/// base, so 55% is the ceiling however good the structure is.</para>
///
/// <para>⚠️ The SDE's own quantities are the 100% yields, which is what this tab used to print.
/// Nobody ever gets them: the figure was optimistic for ore by a tenth and for a module by
/// nearly half.</para>
/// </summary>
public static class RefineYield
{
    public const int    AsteroidCategoryId = 25;
    public const double Ore                = 0.906;
    public const double Scrapmetal         = 0.55;
    public const double GasDecompression   = ReprocessingValueService.GasDecompressionYield;

    /// <summary>Compressed gas is decompressed, not reprocessed: 95%, whatever its category.</summary>
    public static double For(int groupId, int categoryId) =>
        groupId == ReprocessingValueService.CompressedGasGroupId ? GasDecompression
        : categoryId == AsteroidCategoryId ? Ore : Scrapmetal;

    public static long Apply(int baseQuantity, double rate) =>
        (long)Math.Floor(baseQuantity * rate);
}

/// <summary>Something that yields this item when reprocessed, and how much actually comes back.</summary>
/// <param name="PortionSize">⚠️ The batch. Ore reprocesses 100 at a time and ice one at a time,
/// and the SDE quantity is per BATCH — printed as "per unit" it overstated Veldspar by a
/// hundredfold.</param>
/// <param name="IsOre">Asteroid category — ore, ice and moon ore — the same test that picks the
/// 90.6% ceiling for <paramref name="Rate"/>, carried as a fact of its own so the Ore / Non Ore
/// filter does not have to infer it from a rate.</param>
public record ReprocessSourceVm(
    string SourceName, int SourceTypeId, int PortionSize, int BaseQuantity, double Rate, bool IsOre)
{
    public long   Yield     => RefineYield.Apply(BaseQuantity, Rate);

    /// <summary>⚠️ "&lt;1" rather than "0". Clear Icicle returns one Strontium Clathrate at the
    /// SDE's 100%, and a single batch at 90.6% floors to nothing — true of that batch, and a lie
    /// about the item, which does yield strontium once you refine a stack of them.</summary>
    public string YieldText => Yield == 0 && BaseQuantity > 0 ? "<1" : Yield.ToString("N0");

    public string BatchText => PortionSize > 1 ? string.Format(AssetsText.BatchPerPortion, PortionSize) : AssetsText.BatchPerUnit;
    public string RateText  => $"{Rate * 100:0.#}%";
}

/// <summary>One thing this item yields when reprocessed.</summary>
public record ReprocessOutputVm(
    string OutputName, int OutputTypeId, int BaseQuantity, double Rate)
{
    public long   Yield     => RefineYield.Apply(BaseQuantity, Rate);

    /// <summary>⚠️ See ReprocessSourceVm.YieldText — a batch that floors to nothing still yields.</summary>
    public string YieldText => Yield == 0 && BaseQuantity > 0 ? "<1" : Yield.ToString("N0");
}

// ── Blueprint detail models ────────────────────────────────────────────────────

public record BpSkillVm(string SkillName, int SkillTypeId, int Level)
{
    public string LevelRoman => Level switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", _ => Level.ToString() };
}

public record BpProductVm(string ProductName, int ProductTypeId, int Quantity, double Probability)
{
    public string QuantityText    => Quantity.ToString("N0");
    public bool   HasProbability  => Probability > 0 && Probability < 1;
    public string ProbabilityText => $"{Probability:P0}";
}

public record BpActivityVm(string ActivityKey, string ActivityLabel,
    IReadOnlyList<BpProductVm>    Products,
    IReadOnlyList<BlueprintMatVm> Materials,
    IReadOnlyList<BpSkillVm>      Skills)
{
    public bool HasProducts  => Products.Count  > 0;
    public bool HasMaterials => Materials.Count > 0;
    public bool HasSkills    => Skills.Count    > 0;
}

public record BlueprintDetailVm(int BlueprintTypeId, IReadOnlyList<BpActivityVm> Activities, int MaxProductionLimit)
{
    public bool HasMultipleActivities => Activities.Count > 1;
}

// ── Requirements / Required For tabs ───────────────────────────────────────────

public record RequiredForItemVm(string ItemName, int TypeId, int Level)
{
    public string LevelRoman => Level switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", _ => Level.ToString() };
}

public record RequiredForGroupVm(string CategoryName, IReadOnlyList<RequiredForItemVm> Items);

// ── Market Orders display models ──────────────────────────────────────────────

public class MarketConfigOption
{
    public int    Id           { get; init; }

    /// <summary>The source's name as stored: what the choice is remembered and matched by.</summary>
    public string LocationName { get; init; } = "";
    public string Method       { get; init; } = "";

    private readonly string? _displayName;

    /// <summary>The name the picker shows (see <see cref="MarketSourceNames"/>); the stored one
    /// when none was given.</summary>
    public string DisplayName { get => _displayName ?? LocationName; init => _displayName = value; }

    public override string ToString() => DisplayName;
}

public class OrderRowVm
{
    public double         Price        { get; init; }
    public int            VolumeRemain { get; init; }
    public int            VolumeTotal  { get; init; }
    public int            MinVolume    { get; init; }
    public string         Range        { get; init; } = "";
    public string         LocationName { get; init; } = "";

    /// <summary>Where the order sits, so the name can open it. ⚠️ IsStation comes from which
    /// lookup named it rather than from the id, since an unnamed station and an unnamed structure
    /// both fall through to a synthesised label.</summary>
    public long           LocationId   { get; init; }
    public bool           IsStation    { get; init; }

    public bool HasLocationLink => LocationId > 0 && LocationName.Length > 0;

    public void OpenLocation()
    {
        if (IsStation) EveConsole.Services.EntityNavigator.Instance
                           .Entity(EveConsole.Services.EntityKind.Station, LocationId);
        else           EveConsole.Services.EntityNavigator.Instance.Structure(LocationId);
    }

    /// <summary>Null when the location's system is unknown — a structure whose order recorded
    /// no system id.</summary>
    public double?        Security     { get; init; }
    public DateTimeOffset Expires      { get; init; }

    public string SecurityText  => Security is { } s ? EveConsole.Services.SecurityLevel.Text(s) : "";
    public string SecurityColor => Security is { } s ? EveConsole.Services.SecurityLevel.Hex(s) : "#8a8a99";
    public string SecurityTip   => Security is { } s ? EveConsole.Services.SecurityLevel.Tip(s) : "";

    public string PriceText        => Price.ToString("N2");
    public string VolumeRemainText => VolumeRemain.ToString("N0");
    public string MinVolumeText    => MinVolume.ToString("N0");
    public string ExpiresText
    {
        get
        {
            var r = Expires - AppClock.UtcNow;
            if (r.TotalSeconds <= 0) return AssetsText.OrderExpired;
            if (r.TotalDays    >= 1) return string.Format(AssetsText.ExpiresDaysHours, (int)r.TotalDays, r.Hours);
            return string.Format(AssetsText.ExpiresHoursMinutes, r.Hours, r.Minutes);
        }
    }
    public string RangeDisplay => Range switch
    {
        "station"     => AssetsText.RangeStation,
        "solarsystem" => AssetsText.RangeSolarSystem,
        "region"      => AssetsText.RangeRegion,
        var n         => int.TryParse(n, out var jumps)
                             ? Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.RangeJumpsOther), jumps)
                             : n,
    };
}

/// <summary>
/// One active item exchange with the browsed item on it: offered by the issuer, or asked for in
/// return. A contract with the item on both sides is two rows.
/// </summary>
public class ItemContractRowVm
{
    public int     ContractId   { get; init; }
    public string  Title        { get; init; } = "";

    /// <summary>A public listing, opened on the Contracts tool's public tab; otherwise one of the
    /// player's own characters' or corporations', opened on the first tab.</summary>
    public bool    IsPublic     { get; init; }
    public bool    Offered      { get; init; }
    public string  SideText     => Offered ? AssetsText.ContractSideOffered : AssetsText.ContractSideWanted;

    public long    Quantity     { get; init; }
    public string  QuantityText => Quantity.ToString("N0");

    /// <summary>A blueprint's ME, TE and runs as the contract lists them; empty for anything else.</summary>
    public string  Blueprint    { get; init; } = "";

    public decimal Price        { get; init; }
    public decimal Reward       { get; init; }
    public string  PriceText    => Price  > 0 ? Price.ToString("N0")  : "—";
    public string  RewardText   => Reward > 0 ? Reward.ToString("N0") : "—";

    /// <summary>
    /// The contract's ISK over the units (a copy's runs) of this item, where that means something:
    /// the item is all there is on its side, and nothing comes the other way but ISK. Null otherwise —
    /// a bundle's price is not this item's.
    /// </summary>
    public decimal? PerUnit     { get; init; }
    public decimal  PerUnitSort => PerUnit ?? decimal.MaxValue;
    public string   PerUnitText => PerUnit is { } p ? p.ToString("N2") : "";

    /// <summary>Everything else on the contract, either side.</summary>
    public string  Rest         { get; init; } = "";

    public string  ContractLabel => Title.Length > 0 ? Title : $"#{ContractId}";
    public void    OpenContract()
    {
        if (IsPublic) EveConsole.Services.EntityNavigator.Instance.PublicContract(ContractId);
        else          EveConsole.Services.EntityNavigator.Instance.Contract(ContractId);
    }

    public string  LocationName { get; init; } = "";
    public long    LocationId   { get; init; }
    public bool    IsStation    { get; init; }
    public bool    HasLocationLink => LocationId > 0 && LocationName.Length > 0;
    public void    OpenLocation()
    {
        if (IsStation) EveConsole.Services.EntityNavigator.Instance
                           .Entity(EveConsole.Services.EntityKind.Station, LocationId);
        else           EveConsole.Services.EntityNavigator.Instance.Structure(LocationId);
    }

    public double? Security     { get; init; }
    public string  SecurityText  => Security is { } s ? EveConsole.Services.SecurityLevel.Text(s) : "";
    public string  SecurityColor => Security is { } s ? EveConsole.Services.SecurityLevel.Hex(s) : "#8a8a99";
    public string  SecurityTip   => Security is { } s ? EveConsole.Services.SecurityLevel.Tip(s) : "";

    public string  Region       { get; init; } = "";

    /// <summary>Still open: outstanding and not past its expiry.</summary>
    public bool    IsActive     { get; init; }

    /// <summary>Outstanding, or how it ended and when: finished, deleted, or closed — a public
    /// listing that dropped off without saying why.</summary>
    public string  StatusText   { get; init; } = "";
    public IBrush  StatusColor  { get; init; } = Palette.TextDim;

    /// <summary>When it ended, for sorting the past ones; the start of time for an open one.</summary>
    public DateTimeOffset Ended { get; init; }

    /// <summary>Sorts a contract with no expiry last.</summary>
    public DateTimeOffset Expires { get; init; }
    public string ExpiresText
    {
        get
        {
            if (!IsActive || Expires == DateTimeOffset.MaxValue) return "—";
            var r = Expires - AppClock.UtcNow;
            if (r.TotalSeconds <= 0) return AssetsText.OrderExpired;
            if (r.TotalDays    >= 1) return string.Format(AssetsText.ExpiresDaysHours, (int)r.TotalDays, r.Hours);
            return string.Format(AssetsText.ExpiresHoursMinutes, r.Hours, r.Minutes);
        }
    }
}

public class ItemDisplayVm : ReactiveObject
{
    public int    TypeId           { get; init; }
    public string Name             { get; init; } = "";
    public string Description      { get; init; } = "";
    public string GroupPath        { get; init; } = "";
    public string VolumeText       { get; init; } = "";
    public int    PortionSize      { get; init; }
    public string MarketValueLabel { get; init; } = AssetsText.MarketValueLabel;
    public string MarketValueText  { get; init; } = "";
    public string BuildCostText          { get; init; } = "";
    public bool   HasBuildCost           { get; init; }
    public string ReprocessedValueText   { get; init; } = "";

    // Attributes tab: fixed type stats + optional dogma attrs grouped by category
    public IReadOnlyList<AttrDisplayVm> TypeStats   { get; init; } = [];
    public IReadOnlyList<AttrGroupVm>   DogmaAttrs  { get; init; } = [];
    public bool HasDogmaAttrs => DogmaAttrs.Count > 0;

    // Industry tab — when item is a regular item
    public IReadOnlyList<BlueprintVm>   ProducedBy  { get; init; } = [];
    public IReadOnlyList<MaterialUseVm> UsedIn      { get; init; } = [];
    public IReadOnlyList<ReprocessSourceVm> ReprocessedFrom { get; init; } = [];
    public IReadOnlyList<ReprocessOutputVm> ReprocessedTo   { get; init; } = [];
    public bool HasProducedBy      => ProducedBy.Count > 0;
    public bool HasUsedIn          => UsedIn.Count > 0;
    public bool HasReprocessedFrom => ReprocessedFrom.Count > 0;
    public bool HasReprocessedTo   => ReprocessedTo.Count > 0;
    public bool HasIndustry        => HasProducedBy || HasUsedIn || HasReprocessedFrom || HasReprocessedTo;

    /// <summary>The ceiling this item is refined at, for the caption that has to say so.</summary>
    public string RefineRateText => ReprocessedTo.Count > 0
        ? $"{ReprocessedTo[0].Rate * 100:0.#}%" : "";

    // Industry tab — when item is itself a blueprint / reaction formula
    public BlueprintDetailVm? BlueprintDetail { get; init; }
    public bool IsBlueprint    => BlueprintDetail is not null;
    public bool IsNotBlueprint => BlueprintDetail is null;

    // Requirements tab — skills needed to use/build this item (any item can have these)
    public IReadOnlyList<BpSkillVm> Requirements { get; init; } = [];
    public bool HasRequirements => Requirements.Count > 0;

    // Required For tab — only meaningful when this item is itself a skill
    public bool IsSkill { get; init; }
    public IReadOnlyDictionary<int, IReadOnlyList<RequiredForGroupVm>> RequiredForByLevel { get; init; }
        = new Dictionary<int, IReadOnlyList<RequiredForGroupVm>>();

    private Bitmap? _icon;
    public Bitmap? Icon { get => _icon; set => this.RaiseAndSetIfChanged(ref _icon, value); }
}

// ── Main ViewModel ────────────────────────────────────────────────────────────

public partial class ItemBrowserViewModel : ReactiveObject, IDisposable
{
    /// <summary>A copy of the tool closed: what it was still reading stops.</summary>
    public void Dispose()
    {
        foreach (var reading in new[] { _itemCts, _ordersCts, _historyCts, _derivedCts, _assetsCts }) { reading.Cancel(); reading.Dispose(); }
        GC.SuppressFinalize(this);
    }

    private readonly ItemDetailsService      _details;
    private readonly GameData                _game;
    private readonly MarketSources           _sources;
    private readonly ContractsStore          _contractsStore;
    private readonly LpValueService          _lpValues;
    private readonly TypePriceHistoryService _dailyValues;
    private readonly AppPreferencesService   _prefs;
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex { get; }

    // ── Tree ─────────────────────────────────────────────────────────────────
    public ObservableCollection<MarketGroupNode> RootGroups { get; } = [];

    // ── Search ───────────────────────────────────────────────────────────────
    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set => this.RaiseAndSetIfChanged(ref _searchText, value);
    }

    public bool IsSearching => _searchText.Length > 1;
    public bool IsBrowsing  => _searchText.Length < 2;

    public ObservableCollection<TypeSearchResult> SearchResults { get; } = [];

    private TypeSearchResult? _selectedResult;
    public TypeSearchResult? SelectedResult
    {
        get => _selectedResult;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedResult, value);
            if (value != null) _ = NavigateWithHistoryAsync(value.TypeId);
        }
    }

    // ── Tree selection ────────────────────────────────────────────────────────
    private object? _selectedNode;
    public object? SelectedNode
    {
        get => _selectedNode;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedNode, value);
            if (value is TypeNode tn) _ = NavigateWithHistoryAsync(tn.TypeId);
        }
    }

    // ── Selected item ─────────────────────────────────────────────────────────
    private ItemDisplayVm? _selectedItem;
    public ItemDisplayVm? SelectedItem
    {
        get => _selectedItem;
        private set => this.RaiseAndSetIfChanged(ref _selectedItem, value);
    }

    public bool HasItem    => _selectedItem != null;
    public bool NoItem     => _selectedItem == null;

    // ── Produced by reprocessing: which kind of source ────────────────────────
    //
    // A mineral comes out of dozens of ores and hundreds of modules, and the two are different
    // questions — "what do I mine for this" against "what could I melt down". Ore is the Asteroid
    // category, ice and moon ore included: the same test that gives a source its 90.6% ceiling.
    // Kept on the browser rather than the item, so the choice holds as you move between items.

    /// <summary>⚠️ Kept and compared by the value — "All", "Ore", "Non Ore" — never by the label,
    /// which follows the interface language.</summary>
    public IReadOnlyList<Choice<string>> ReprocessSourceFilters { get; } =
    [
        new("All",     AssetsText.ReprocessFilterAll),
        new("Ore",     AssetsText.ReprocessFilterOre),
        new("Non Ore", AssetsText.ReprocessFilterNonOre),
    ];

    private string _reprocessSourceFilter = "All";
    public Choice<string> SelectedReprocessSourceFilter
    {
        get => ReprocessSourceFilters.FirstOrDefault(o => o.Value == _reprocessSourceFilter) ?? ReprocessSourceFilters[0];
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            if (value.Value == _reprocessSourceFilter) return;
            _reprocessSourceFilter = value.Value;
            this.RaisePropertyChanged();
            RaiseReprocessSources();
        }
    }

    /// <summary>The Produced By Reprocessing rows the filter lets through.</summary>
    public IReadOnlyList<ReprocessSourceVm> ReprocessedFromShown
    {
        get
        {
            var all = _selectedItem?.ReprocessedFrom ?? [];
            return _reprocessSourceFilter switch
            {
                "Ore"     => [.. all.Where(s => s.IsOre)],
                "Non Ore" => [.. all.Where(s => !s.IsOre)],
                _         => all,
            };
        }
    }

    /// <summary>The section has sources, but none of the kind asked for — said, rather than an
    /// empty list under a heading that looks like it failed to load.</summary>
    public bool ReprocessedFromFilteredEmpty =>
        _selectedItem?.HasReprocessedFrom == true && ReprocessedFromShown.Count == 0;

    private void RaiseReprocessSources()
    {
        this.RaisePropertyChanged(nameof(ReprocessedFromShown));
        this.RaisePropertyChanged(nameof(ReprocessedFromFilteredEmpty));
    }

    // ── Detail tab selection ──────────────────────────────────────────────────
    // Index into the ItemDetailTabs TabControl. Conditionally-hidden tabs keep their
    // slot in the Items collection, so these indices are stable regardless of which
    // tabs are currently visible.
    private int _selectedDetailTabIndex;
    public int SelectedDetailTabIndex
    {
        get => _selectedDetailTabIndex;
        set => this.RaiseAndSetIfChanged(ref _selectedDetailTabIndex, value);
    }

    // Switches the Item Browser to a named detail tab. Returns a status message.
    // ⚠️ The indices are the tabs' order in ItemBrowserView.axaml's ItemDetailTabs, hidden ones
    // included. Assets (5) and LP Store (6) were added before Market Orders without this moving
    // on, and the agent's "market_orders" opened Assets.
    // Contracts (8) went in after Market Orders, and moved the two history tabs on by one.
    private const int PriceHistoryTab = 9;
    public string ShowDetailTab(string tabKey)
    {
        var key = tabKey.Trim().ToLowerInvariant().Replace(" ", "_");
        int? idx = key switch
        {
            "description"                    => 0,
            "attributes"                     => 1,
            "requirements"                   => 2,
            "required_for"                   => 3,
            "industry"                       => 4,
            "assets"                         => 5,
            "lp_store" or "lp"               => 6,
            "market_orders" or "market" or "orders" => 7,
            "contracts"                      => 8,
            "price_history" or "history" or "price" => PriceHistoryTab,
            "derived_history" or "derived" => 10,
            _ => null,
        };
        if (idx is null) return $"Unknown Item Browser tab '{tabKey}'.";
        if (idx == 3 && SelectedItem?.IsSkill != true)
            return "The Required For tab is only available when the loaded item is a skill.";
        if (idx == 6 && !HasLpOffers)
            return "The LP Store tab only shows for an item some loyalty store offers.";
        if (idx == PriceHistoryTab && !HasPriceHistoryRegions)
            return "The Price History tab has no regions configured (add one in Settings > Price History).";
        SelectedDetailTabIndex = idx.Value;
        return $"Showing the {key.Replace('_', ' ')} tab.";
    }

    // Selects a market-orders source by (partial) name. Returns a status message.
    // ⚠️ For the agent, so by SourceKey: All Sources is named in English whatever the interface
    // language, like the rest of what the agent reads.
    public string TrySelectMarketSource(string name)
    {
        if (MarketConfigs.Count == 0)
            return "No ESI market sources are configured (add one in Settings > Market).";
        var match = MarketConfigs.FirstOrDefault(c => SourceKey(c).Contains(name, StringComparison.OrdinalIgnoreCase))
                 ?? MarketConfigs.FirstOrDefault(c => name.Contains(SourceKey(c), StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return $"No market source matching '{name}'. Available: {string.Join(", ", MarketConfigs.Select(SourceKey))}.";
        SelectedMarketConfig = match;
        return $"Market source set to {SourceKey(match)}.";
    }

    // Selects a price-history region by (partial) name. Returns a status message.
    public string TrySelectHistoryRegion(string name)
    {
        if (HistoryRegions.Count == 0)
            return "No price-history regions are configured (add one in Settings > Price History).";
        var match = HistoryRegions.FirstOrDefault(r => r.RegionName.Contains(name, StringComparison.OrdinalIgnoreCase))
                 ?? HistoryRegions.FirstOrDefault(r => name.Contains(r.RegionName, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return $"No price-history region matching '{name}'. Available: {string.Join(", ", HistoryRegions.Select(r => r.RegionName))}.";
        SelectedHistoryRegion = match;
        return $"Price-history region set to {match.RegionName}.";
    }

    // ── LP Store tab ──────────────────────────────────────────────────────────
    // Hidden unless some NPC corporation sells this item. Plenty of items are offered by
    // several corporations at different prices, so every offer is listed rather than a
    // best-of — which corporation you have LP with decides the one that matters to you.
    public ObservableCollection<LpOfferVm> LpOffers { get; } = [];
    public bool HasLpOffers => LpOffers.Count > 0;

    private async Task LoadLpOffersAsync(int typeId, CancellationToken ct)
    {
        try
        {
            var rows = (await _lpValues.OffersOfItemAsync(typeId, ct))
                .Select(o => new LpOfferVm(
                    o.Offer.CorporationId,
                    SdeNames.NpcCorporation(o.Offer.CorporationId,
                        o.Corporation ?? string.Format(AssetsText.FallbackCorpName, o.Offer.CorporationId)),
                    o.Offer.Quantity, o.Offer.LpCost, o.Offer.IskCost, o.Offer.AkCost, o.LpHeld,
                    [.. o.Required.Select(i => $"{i.Quantity:N0} × {SdeNames.Type(i.TypeId, i.Name ?? string.Format(AssetsText.FallbackTypeName, i.TypeId))}")],
                    o.IskPerLp))
                .OrderByDescending(r => r.LpHeld >= r.LpCost)   // affordable first
                .ThenBy(r => r.LpCost)
                .ToList();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                LpOffers.Clear();
                foreach (var r in rows) LpOffers.Add(r);
                this.RaisePropertyChanged(nameof(HasLpOffers));
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => Status = string.Format(AssetsText.ErrLpStore, ex.Message));
        }
    }

    // ── Contracts tab ─────────────────────────────────────────────────────────
    //
    // Every item exchange the app holds with this item on either side: the public listings the
    // contract sweep reads from every region, and the player's own characters' and corporations'.
    // A contract is one listing however many of them hold a copy of it. The open ones and the
    // newest past ones are loaded once per item; the filters only pick among them.

    /// <summary>Past contracts loaded per item, newest first. A busy item has thousands — PLEX
    /// over six thousand — and an old sale says less about the price than a recent one.</summary>
    private const int ContractHistoryCap = 1000;

    private List<ItemContractRowVm> _contractsLoaded = [];
    private bool _contractHistoryCapped;

    private IReadOnlyList<ItemContractRowVm> _contracts = [];
    public IReadOnlyList<ItemContractRowVm> Contracts
    {
        get => _contracts;
        private set
        {
            this.RaiseAndSetIfChanged(ref _contracts, value);
            this.RaisePropertyChanged(nameof(HasContracts));
            this.RaisePropertyChanged(nameof(ContractsCaption));
        }
    }
    public bool   HasContracts     => _contracts.Count > 0;
    public string ContractsCaption
    {
        get
        {
            var text = string.Format(AssetsText.ContractsCaption, _contracts.Select(c => c.ContractId).Distinct().Count());
            return _contractHistoryCapped && _contractStatus.Value != "Active"
                ? text + " " + string.Format(AssetsText.ContractsHistoryCapped, ContractHistoryCap)
                : text;
        }
    }

    private static readonly IReadOnlyList<Choice<string>> s_contractStatuses =
    [
        new("Active",     MarketText.FilterActive),
        new("Historical", MarketText.FilterHistorical),
        new("All",        MarketText.FilterAllContracts),
    ];
    public IReadOnlyList<Choice<string>> ContractStatusOptions => s_contractStatuses;

    private Choice<string> _contractStatus = s_contractStatuses[0];
    public Choice<string> SelectedContractStatus
    {
        get => _contractStatus;
        set
        {
            if (value is null || value == _contractStatus) return;
            this.RaiseAndSetIfChanged(ref _contractStatus, value);
            ApplyContractFilter();
        }
    }

    /// <summary>Public listings, the player's own (as the Contracts tool's first tab holds them), or both.</summary>
    private static readonly IReadOnlyList<Choice<string>> s_contractOwners =
    [
        new("All",    MarketText.FilterAllContracts),
        new("Public", MarketText.TabPublic),
        new("Owned",  MarketText.TabCorporationPersonal),
    ];
    public IReadOnlyList<Choice<string>> ContractOwnerOptions => s_contractOwners;

    private Choice<string> _contractOwner = s_contractOwners[0];
    public Choice<string> SelectedContractOwner
    {
        get => _contractOwner;
        set
        {
            if (value is null || value == _contractOwner) return;
            this.RaiseAndSetIfChanged(ref _contractOwner, value);
            ApplyContractFilter();
        }
    }

    private void ApplyContractFilter()
    {
        var listed = _contractsLoaded.Where(r => r.IsPublic).Select(r => r.ContractId).ToHashSet();
        IEnumerable<ItemContractRowVm> rows = _contractsLoaded;
        rows = _contractStatus.Value switch
        {
            "Active"     => rows.Where(r => r.IsActive),
            "Historical" => rows.Where(r => !r.IsActive),
            _            => rows,
        };
        rows = _contractOwner.Value switch
        {
            "Public" => rows.Where(r => r.IsPublic),
            "Owned"  => rows.Where(r => !r.IsPublic),
            // One of ours that is also listed publicly shows once, as the public listing: it carries
            // the region, and opens on the tab that lists it.
            _        => rows.Where(r => r.IsPublic || !listed.Contains(r.ContractId)),
        };

        // Open offers first, the cheapest by the unit at the top; bundles after, by price. Past ones
        // the same way after them, so a price can be read against what sold.
        Contracts = rows.OrderByDescending(r => r.IsActive)
                        .ThenByDescending(r => r.Offered)
                        .ThenBy(r => r.PerUnitSort)
                        .ThenBy(r => r.Offered ? r.Price : -r.Reward)
                        .ToList();
    }

    private bool _isLoadingContracts;
    public bool IsLoadingContracts
    {
        get => _isLoadingContracts;
        private set => this.RaiseAndSetIfChanged(ref _isLoadingContracts, value);
    }

    private async Task LoadContractsAsync(int typeId, CancellationToken ct)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _contractsLoaded = []; _contractHistoryCapped = false; Contracts = []; IsLoadingContracts = true;
        });
        try
        {
            var now = AppClock.UtcNow;
            var (records, byContract, typeNames, places, systems, regions, capped) =
                await _contractsStore.WithItemAsync(typeId, ContractHistoryCap, ct);
            string Name(int id) => SdeNames.Type(id, typeNames.GetValueOrDefault(id, string.Format(AssetsText.FallbackTypeName, id)));

            // A blueprint as the contract has it. Public listings say what the print is; the
            // player's own contracts only say a copy is a copy (raw quantity -2).
            static string PrintOf(ContractItem i) =>
                i.IsBlueprintCopy is true
                    ? string.Format(AssetsText.ContractCopyDetail, i.MaterialEfficiency ?? 0, i.TimeEfficiency ?? 0, i.Runs ?? 0)
                : i.IsBlueprintCopy is false
                    ? string.Format(AssetsText.ContractOriginalDetail, i.MaterialEfficiency ?? 0, i.TimeEfficiency ?? 0)
                : i.RawQuantity == -2 ? AssetsText.ContractCopy : "";

            // A copy is priced by the run, which is how copies are compared.
            static long Units(ContractItem i) => i.IsBlueprintCopy is true && i.Runs is > 0 ? i.Runs.Value * i.Quantity : i.Quantity;

            // A print among the rest of a contract as copy or original, as everywhere one is named
            // (PrintLabel): public listings say which, the player's own mark a copy (raw quantity -2).
            static PrintKind KindOf(ContractItem i) =>
                i.IsBlueprintCopy is true || i.RawQuantity == -2 ? PrintKind.Copy
              : i.IsBlueprintCopy is false                       ? PrintKind.Original
              :                                                    PrintKind.None;

            string Summary(IEnumerable<ContractItem> lines)
            {
                var named = lines.GroupBy(i => (i.TypeId, Kind: KindOf(i)))
                    .Select(g => $"{PrintLabel.Suffix(Name(g.Key.TypeId), g.Key.Kind)} ×{g.Sum(i => i.Quantity):N0}")
                    .ToList();
                if (named.Count <= 2) return string.Join(", ", named);
                return string.Format(MarketText.ContractContentsAndMore, string.Join(", ", named.Take(2)), named.Count - 2);
            }

            var rows = new List<ItemContractRowVm>();
            foreach (var c in records)
            {
                var all = byContract.GetValueOrDefault(c.ContractId) ?? [];

                long loc = c.StartLocationId ?? 0;
                var place   = places.GetValueOrDefault(loc);
                var locName = place is not null ? place.Shown
                            : loc <= 0 ? ""
                            : loc < GameData.FirstStructureId ? string.Format(AssetsText.FallbackStationName, loc) : AssetsText.LocPlayerStructure;
                var sys      = systems.GetValueOrDefault(place?.SystemId ?? 0);
                var regionId = c.RegionId > 0 ? c.RegionId : sys?.RegionId ?? 0;

                var active      = ContractFmt.IsActive(c, now);
                var statusLabel = ContractFmt.EffectiveStatusLabel(c.Status, c.DateExpired);
                // Completed where it says, else its expiry if that has passed.
                var endedAt     = c.DateCompleted ?? (c.DateExpired is { } exp && exp <= now ? exp : null);

                foreach (var offered in new[] { true, false })
                {
                    var mine = all.Where(i => i.TypeId == typeId && i.IsIncluded == offered).ToList();
                    if (mine.Count == 0) continue;

                    var sameSide  = all.Where(i => i.IsIncluded == offered).ToList();
                    var otherSide = all.Where(i => i.IsIncluded != offered).ToList();
                    var isk       = offered ? c.Price : c.Reward;
                    var units     = mine.Sum(Units);
                    bool alone    = sameSide.All(i => i.TypeId == typeId) && otherSide.Count == 0;

                    var restOffers = all.Where(i => i.IsIncluded && !(offered && i.TypeId == typeId)).ToList();
                    var restWants  = all.Where(i => !i.IsIncluded && !(!offered && i.TypeId == typeId)).ToList();
                    var rest = new List<string>();
                    if (restOffers.Count > 0) rest.Add(string.Format(AssetsText.ContractRestOffers, Summary(restOffers)));
                    if (restWants.Count  > 0) rest.Add(string.Format(AssetsText.ContractRestWants,  Summary(restWants)));

                    rows.Add(new ItemContractRowVm
                    {
                        ContractId   = c.ContractId,
                        Title        = c.Title?.Trim() ?? "",
                        IsPublic     = c.OwnerType == "public",
                        Offered      = offered,
                        Quantity     = mine.Sum(i => i.Quantity),
                        Blueprint    = string.Join("; ", mine.Select(PrintOf).Where(s => s.Length > 0).Distinct()),
                        Price        = c.Price,
                        Reward       = c.Reward,
                        PerUnit      = alone && isk > 0 && units > 0 ? isk / units : null,
                        Rest         = rest.Count > 0 ? string.Join(" · ", rest) : AssetsText.ContractRestNothing,
                        LocationName = locName,
                        LocationId   = loc,
                        IsStation    = place?.IsStation ?? false,
                        Security     = sys?.Security,
                        Region       = regions.TryGetValue(regionId, out var rn) ? SdeNames.Region(regionId, rn) : "",
                        Expires      = c.DateExpired ?? DateTimeOffset.MaxValue,
                        IsActive     = active,
                        StatusText   = active || endedAt is null ? statusLabel
                                     : $"{statusLabel} · {endedAt.Value.UtcDateTime:yyyy-MM-dd}",
                        StatusColor  = ContractFmt.EffectiveStatusColor(c.Status, c.DateExpired),
                        Ended        = active ? DateTimeOffset.MinValue : endedAt ?? DateTimeOffset.MinValue,
                    });
                }
            }

            if (ct.IsCancellationRequested) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                _contractsLoaded       = rows;
                _contractHistoryCapped = capped;
                ApplyContractFilter();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => Status = string.Format(AssetsText.ErrContracts, ex.Message));
        }
        finally
        {
            // Not for a load the next item has replaced, which has its own spinner running.
            if (!ct.IsCancellationRequested)
                await Dispatcher.UIThread.InvokeAsync(() => IsLoadingContracts = false);
        }
    }

    // ── Assets tab ────────────────────────────────────────────────────────────
    //
    // Every stack of this one item the app knows of, grouped by where it is or by who holds it.
    // The rows are the Asset Browser's own, filtered to the type — see ItemAssetRowVm.

    public sealed record AssetScopeOption(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly AssetScopeOption[] s_assetScopes =
    [
        new("all",      AssetsText.AssetScopeAllOwners),
        new("personal", AssetsText.ScopePersonal),
    ];

    public IReadOnlyList<AssetScopeOption> AssetScopeOptions => s_assetScopes;

    /// <summary>⚠️ Kept and compared by the value — "Location", "Owner", "None" — never by the
    /// label, which follows the interface language.</summary>
    public IReadOnlyList<Choice<string>> AssetGroupOptions { get; } =
    [
        new("Location", AssetsText.ColLocation),
        new("Owner",    AssetsText.ColOwner),
        new("None",     AssetsText.AssetGroupNone),
    ];

    private AssetScopeOption _assetScope = s_assetScopes[1];

    /// <summary>Whose stacks: yours by default — your characters and the corporations marked
    /// personal — or everything the app can see, alliance corporations included.</summary>
    public AssetScopeOption SelectedAssetScope
    {
        get => _assetScope;
        set
        {
            if (value is null || ReferenceEquals(value, _assetScope)) return;
            this.RaiseAndSetIfChanged(ref _assetScope, value);
            if (SelectedItem is { } item) _ = LoadAssetsAsync(item.TypeId);
        }
    }

    private string _assetGroup = "Location";

    /// <summary>Location, Owner or None. Changing it regroups the rows already loaded; nothing
    /// is read again.</summary>
    public Choice<string> SelectedAssetGroup
    {
        get => AssetGroupOptions.FirstOrDefault(o => o.Value == _assetGroup) ?? AssetGroupOptions[0];
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            if (value.Value == _assetGroup) return;
            _assetGroup = value.Value;
            this.RaisePropertyChanged();
            RebuildAssetsView();
        }
    }

    private List<ItemAssetRowVm>   _assetRows  = [];
    private DataGridCollectionView _assetsView = new(Array.Empty<ItemAssetRowVm>());

    public DataGridCollectionView AssetsView
    {
        get => _assetsView;
        private set => this.RaiseAndSetIfChanged(ref _assetsView, value);
    }

    public bool HasAssets => _assetRows.Count > 0;

    private string _assetsSummary = "";
    public string AssetsSummary
    {
        get => _assetsSummary;
        private set => this.RaiseAndSetIfChanged(ref _assetsSummary, value);
    }

    private CancellationTokenSource _assetsCts = new();

    /// <summary>Reads this item's stacks. Always starts on the UI thread — from the item load and
    /// from the scope picker — so the previous item's rows are cleared before anything awaits.</summary>
    private async Task LoadAssetsAsync(int typeId)
    {
        _assetsCts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _assetsCts.Dispose();
        _assetsCts = new CancellationTokenSource();
        var ct    = _assetsCts.Token;
        var scope = _assetScope;

        // Another item's stacks must not sit under this one's name while the read runs.
        _assetRows = [];
        RebuildAssetsView();
        this.RaisePropertyChanged(nameof(HasAssets));
        AssetsSummary = CommonText.Loading;

        try
        {
            var rows = await Task.Run(() => ReadAssets(typeId, scope.Key == "personal", ct), ct);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                _assetRows = rows;
                RebuildAssetsView();
                this.RaisePropertyChanged(nameof(HasAssets));
                AssetsSummary = SummariseAssets(rows, scope);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                AssetsSummary = AppErrorLogger.Line("Could not load the assets", ex));
        }
    }

    /// <summary>
    /// The Asset Browser's Base rows for one type. On a worker, synchronously: it is one type, a
    /// few hundred stacks at the very most — Tritanium across every owner is under three hundred,
    /// and the whole read takes tens of milliseconds on a server.
    /// </summary>
    private static List<ItemAssetRowVm> ReadAssets(int typeId, bool personalOnly, CancellationToken ct)
    {
        using var conn = AppDb.Connect();
        conn.Open();
        using var cmd = conn.Command($"""
            {AssetBrowserViewModel.QueryPrefix}
            SELECT "Location Name", "Root Location Id", "Is Station",
                   "Owner Name", "Owner Id", "Owner Type",
                   "Container", "Flag", "Quantity",
                   "Solar System", "Solar System Id", "Region Name", "Security", "Value",
                   "Region Id"
            FROM Base
            WHERE "Type Id" = @t{(personalOnly ? " AND " + AssetBrowserViewModel.PersonalScopeClause : "")}
            """);
        cmd.AddWithValue("@t", typeId);

        var rows = new List<ItemAssetRowVm>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            rows.Add(new ItemAssetRowVm
            {
                // The root place by its id: an NPC station, or the system of a stack in space, in
                // the interface language; a structure as named. Grouped, sorted and copied as shown.
                Location           = SdeNames.Location(Long(r, 1), Str(r, 0)),
                LocationId         = Long(r, 1),
                IsStation          = Long(r, 2) == 1,
                Owner              = Str(r, 3),
                OwnerId            = Long(r, 4),
                OwnerIsCorporation = Str(r, 5) == "corporation",
                Container          = Str(r, 6),
                Flag               = Str(r, 7),
                Quantity           = Long(r, 8),
                // The two SDE names in the interface language: shown, sorted and copied as shown,
                // and nothing reads them back — the links go by SolarSystemId.
                SolarSystem        = SdeNames.SolarSystem(Long(r, 10), Str(r, 9)),
                SolarSystemId      = (int)Long(r, 10),
                Region             = SdeNames.Region(Long(r, 14), Str(r, 11)),
                Security           = r.IsDBNull(12) ? null : Convert.ToDouble(r.GetValue(12), CultureInfo.InvariantCulture),
                Value              = r.IsDBNull(13) ? 0    : Convert.ToDouble(r.GetValue(13), CultureInfo.InvariantCulture),
            });
        }
        return rows;

        static string Str(DbDataReader r, int i)  =>
            r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";

        // ⚠️ Convert, not GetInt64: the same column is an integer on one engine and a boolean or
        // a numeric on the other, and the industry-job branches of Base select literals.
        static long Long(DbDataReader r, int i) =>
            r.IsDBNull(i) ? 0 : Convert.ToInt64(r.GetValue(i), CultureInfo.InvariantCulture);
    }

    private static string SummariseAssets(IReadOnlyList<ItemAssetRowVm> rows, AssetScopeOption scope)
    {
        if (rows.Count == 0)
            return scope.Key == "personal"
                ? AssetsText.AssetsNoneHeldPersonal
                : AssetsText.AssetsNoneHeldAnywhere;

        var units  = rows.Sum(r => r.Quantity);
        var worth  = rows.Sum(r => r.Value);
        var places = rows.Select(r => r.Location).Distinct().Count();
        var inJobs = rows.Where(r => r.IsInJob).Sum(r => r.Quantity);

        // One sentence around three counted phrases, each in the form its own number needs.
        var rm   = AssetsText.ResourceManager;
        var text = string.Format(AssetsText.AssetsSummaryUnitsStacksPlaces,
            Plurals.Format(rm, nameof(AssetsText.AssetsUnitsOther),     units),
            Plurals.Format(rm, nameof(AssetsText.AssetsStacksOther),    rows.Count),
            Plurals.Format(rm, nameof(AssetsText.AssetsLocationsOther), places));
        if (worth > 0)  text += " · " + string.Format(AssetsText.AssetsSummaryWorth, MarketFmt.Isk(worth));
        if (inJobs > 0) text += " · " + string.Format(AssetsText.AssetsSummaryInJobs, inJobs);
        return text;
    }

    private string? _assetGroupPath;
    private bool    _pinningAssetGroup;

    /// <summary>
    /// A fresh view over the rows, grouped as chosen, largest stacks first inside each group.
    ///
    /// <para>⚠️ A new view per load rather than refilling one collection: a grouped view regroups
    /// on every Add, and a common material is a few hundred stacks.</para>
    /// </summary>
    private void RebuildAssetsView()
    {
        _assetGroupPath = _assetGroup switch
        {
            "Location" => nameof(ItemAssetRowVm.Location),
            "Owner"    => nameof(ItemAssetRowVm.Owner),
            _          => null,
        };

        var view = new DataGridCollectionView(_assetRows);
        if (_assetGroupPath is not null)
        {
            view.GroupDescriptions.Add(new DataGridPathGroupDescription(_assetGroupPath));
            view.SortDescriptions.Add(DataGridSortDescription.FromPath(_assetGroupPath));
        }
        view.SortDescriptions.Add(DataGridSortDescription.FromPath(
            nameof(ItemAssetRowVm.Quantity), ListSortDirection.Descending));
        view.SortDescriptions.CollectionChanged += (_, _) => PinAssetGroupOrder(view);

        AssetsView = view;
    }

    /// <summary>
    /// Keeps the group key at the head of the sort. A header click replaces the sort wholesale,
    /// and without the key first the groups would follow wherever their rows happened to land —
    /// the guard the Worklist's Station Needs uses, for the same reason.
    /// </summary>
    private void PinAssetGroupOrder(DataGridCollectionView view)
    {
        if (_pinningAssetGroup || _assetGroupPath is null) return;
        var sorts = view.SortDescriptions;
        if (sorts.Count > 0 && sorts[0].PropertyPath == _assetGroupPath) return;

        _pinningAssetGroup = true;
        try     { sorts.Insert(0, DataGridSortDescription.FromPath(_assetGroupPath)); }
        finally { _pinningAssetGroup = false; }
    }

    // ── Market Orders tab ─────────────────────────────────────────────────────
    public ObservableCollection<MarketConfigOption> MarketConfigs { get; } = [];
    public bool HasMarketConfigs => MarketConfigs.Count > 0;

    /// <summary>
    /// The "All Sources" entry. Id 0 is not a real config, and the order query reads it as
    /// "every enabled source" rather than as a filter.
    /// </summary>
    public const int AllSourcesId = 0;

    /// <summary>
    /// What the All Sources entry is remembered and named to the agent as.
    ///
    /// <para>⚠️ Not its label: that follows the interface language, so a source saved in one
    /// language would not be found again in another. The English words, as it was always saved.</para>
    /// </summary>
    private const string AllSourcesKey = "All Sources";

    /// <summary>A source as it is saved and matched: its location name, or the All Sources key.</summary>
    private static string SourceKey(MarketConfigOption c) =>
        c.Id == AllSourcesId ? AllSourcesKey : c.LocationName;

    // Local: which market source this browser is pointed at is a view choice.

    private MarketConfigOption? _selectedMarketConfig;
    public MarketConfigOption? SelectedMarketConfig
    {
        get => _selectedMarketConfig;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedMarketConfig, value);
            if (value is not null) UiState.Set(UiState.MarketSource, SourceKey(value));
            _ = LoadOrdersAsync();
        }
    }

    public ObservableCollection<OrderRowVm> BuyOrders  { get; } = [];
    public ObservableCollection<OrderRowVm> SellOrders { get; } = [];

    private bool _isLoadingOrders;
    public bool IsLoadingOrders
    {
        get => _isLoadingOrders;
        private set => this.RaiseAndSetIfChanged(ref _isLoadingOrders, value);
    }

    private CancellationTokenSource _ordersCts = new();

    // ── Status ────────────────────────────────────────────────────────────────
    private string _status = AssetsText.StatusLoadingItems;
    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    private bool _isLoading = true;
    public bool IsLoading
    {
        get => _isLoading;
        private set => this.RaiseAndSetIfChanged(ref _isLoading, value);
    }

    // ── Internal search cache ─────────────────────────────────────────────────
    private record TypeSummary(int TypeId, string Name, int? GroupId);
    private List<TypeSummary>      _allTypes       = [];
    private Dictionary<int,string> _groupPathCache = [];  // groupId → "A > B > C", as shown
    private Dictionary<int,int?>   _parentMap      = [];  // groupId → parentGroupId
    private Dictionary<int,string> _groupNameMap   = [];  // groupId → English name

    // ── Navigation history ────────────────────────────────────────────────────
    private const int                        HistoryDepth  = 100;
    private readonly List<int>               _historyBack  = new(HistoryDepth + 1);
    private readonly List<int>               _historyFwd   = new(HistoryDepth + 1);
    private int?                             _currentTypeId;
    private Dictionary<int,MarketGroupNode>  _groupNodeMap = [];
    private Dictionary<int,TypeNode>         _typeNodeMap  = [];

    private bool _canGoBack;
    public bool CanGoBack
    {
        get => _canGoBack;
        private set => this.RaiseAndSetIfChanged(ref _canGoBack, value);
    }

    private bool _canGoForward;
    public bool CanGoForward
    {
        get => _canGoForward;
        private set => this.RaiseAndSetIfChanged(ref _canGoForward, value);
    }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> GoBackCommand    { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> GoForwardCommand { get; }

    private CancellationTokenSource _itemCts    = new();
    private CancellationTokenSource _historyCts = new();

    // ── Price History ─────────────────────────────────────────────────────────

    private readonly MarketHistoryService _historyService;

    public ObservableCollection<PriceHistoryRegion> HistoryRegions { get; } = [];

    private PriceHistoryRegion? _selectedHistoryRegion;
    public PriceHistoryRegion? SelectedHistoryRegion
    {
        get => _selectedHistoryRegion;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedHistoryRegion, value);
            if (value is not null && SelectedItem is not null)
                _ = LoadPriceHistoryAsync();
        }
    }

    public IReadOnlyList<PeriodOption> PeriodOptions { get; } =
    [
        new(AssetsText.PeriodAllTime,       -1),
        new(AssetsText.PeriodLast30Days,   30),
        new(AssetsText.PeriodLast90Days,   90),
        new(AssetsText.PeriodLast365Days, 365),
    ];

    private PeriodOption _selectedPeriod;
    public PeriodOption SelectedPeriod
    {
        get => _selectedPeriod;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedPeriod, value);
            ApplyPeriodFilter();
        }
    }

    private List<MarketTypeHistory> _allHistoryRows = [];

    public ObservableCollection<MarketTypeHistory> HistoryRows { get; } = [];

    private bool _isLoadingHistory;
    public bool IsLoadingHistory
    {
        get => _isLoadingHistory;
        private set => this.RaiseAndSetIfChanged(ref _isLoadingHistory, value);
    }

    private bool _historyIsEmpty = true;
    public bool HistoryIsEmpty
    {
        get => _historyIsEmpty;
        private set => this.RaiseAndSetIfChanged(ref _historyIsEmpty, value);
    }

    private bool _hasPriceHistoryRegions;
    public bool HasPriceHistoryRegions
    {
        get => _hasPriceHistoryRegions;
        private set => this.RaiseAndSetIfChanged(ref _hasPriceHistoryRegions, value);
    }

    // Chart properties
    private ISeries[]? _historySeries;
    private Axis[]?    _historyXAxes;
    private Axis[]?    _historyYAxes;

    public ISeries[] HistorySeries { get => _historySeries ?? []; private set => this.RaiseAndSetIfChanged(ref _historySeries, value); }
    public Axis[]    HistoryXAxes  { get => _historyXAxes  ?? []; private set => this.RaiseAndSetIfChanged(ref _historyXAxes,  value); }
    public Axis[]    HistoryYAxes  { get => _historyYAxes  ?? []; private set => this.RaiseAndSetIfChanged(ref _historyYAxes,  value); }

    // ── Derived History (TypePriceSnapshots) ──────────────────────────────────
    // Daily snapshot of the item's computed Market / Build / Contract value, one
    // series each. Sourced from the TypePriceSnapshots table for the selected type.

    private CancellationTokenSource _derivedCts = new();
    private List<TypeDayValues> _allDerivedRows = [];

    private PeriodOption _selectedDerivedPeriod;
    public PeriodOption SelectedDerivedPeriod
    {
        get => _selectedDerivedPeriod;
        set { this.RaiseAndSetIfChanged(ref _selectedDerivedPeriod, value); ApplyDerivedPeriodFilter(); }
    }

    private bool _isLoadingDerived;
    public bool IsLoadingDerived
    {
        get => _isLoadingDerived;
        private set => this.RaiseAndSetIfChanged(ref _isLoadingDerived, value);
    }

    private bool _derivedIsEmpty = true;
    public bool DerivedIsEmpty
    {
        get => _derivedIsEmpty;
        private set => this.RaiseAndSetIfChanged(ref _derivedIsEmpty, value);
    }

    private ISeries[]? _derivedSeries;
    private Axis[]?    _derivedXAxes;
    private Axis[]?    _derivedYAxes;

    public ISeries[] DerivedSeries { get => _derivedSeries ?? []; private set => this.RaiseAndSetIfChanged(ref _derivedSeries, value); }
    public Axis[]    DerivedXAxes  { get => _derivedXAxes  ?? []; private set => this.RaiseAndSetIfChanged(ref _derivedXAxes,  value); }
    public Axis[]    DerivedYAxes  { get => _derivedYAxes  ?? []; private set => this.RaiseAndSetIfChanged(ref _derivedYAxes,  value); }

    // ── Blueprint activity selection ──────────────────────────────────────────

    private BpActivityVm? _selectedBpActivity;
    public BpActivityVm? SelectedBpActivity
    {
        get => _selectedBpActivity;
        set => this.RaiseAndSetIfChanged(ref _selectedBpActivity, value);
    }

    // ── Required For level selector (skills only) ─────────────────────────────

    private int _requiredForLevel = 1;
    public int RequiredForLevel
    {
        get => _requiredForLevel;
        private set
        {
            this.RaiseAndSetIfChanged(ref _requiredForLevel, value);
            this.RaisePropertyChanged(nameof(IsRequiredForLevel1));
            this.RaisePropertyChanged(nameof(IsRequiredForLevel2));
            this.RaisePropertyChanged(nameof(IsRequiredForLevel3));
            this.RaisePropertyChanged(nameof(IsRequiredForLevel4));
            this.RaisePropertyChanged(nameof(IsRequiredForLevel5));
            RebuildRequiredForGroups();
        }
    }

    public bool IsRequiredForLevel1 => RequiredForLevel == 1;
    public bool IsRequiredForLevel2 => RequiredForLevel == 2;
    public bool IsRequiredForLevel3 => RequiredForLevel == 3;
    public bool IsRequiredForLevel4 => RequiredForLevel == 4;
    public bool IsRequiredForLevel5 => RequiredForLevel == 5;

    public bool HasItemsAtLevel1 => SelectedItem?.RequiredForByLevel.ContainsKey(1) == true;
    public bool HasItemsAtLevel2 => SelectedItem?.RequiredForByLevel.ContainsKey(2) == true;
    public bool HasItemsAtLevel3 => SelectedItem?.RequiredForByLevel.ContainsKey(3) == true;
    public bool HasItemsAtLevel4 => SelectedItem?.RequiredForByLevel.ContainsKey(4) == true;
    public bool HasItemsAtLevel5 => SelectedItem?.RequiredForByLevel.ContainsKey(5) == true;

    public ReactiveCommand<string, System.Reactive.Unit> SetRequiredForLevelCommand { get; }

    public ObservableCollection<RequiredForGroupVm> RequiredForGroups { get; } = [];
    public bool HasRequiredForGroups => RequiredForGroups.Count > 0;

    private void RebuildRequiredForGroups()
    {
        RequiredForGroups.Clear();
        if (SelectedItem?.RequiredForByLevel.TryGetValue(RequiredForLevel, out var groups) == true)
            foreach (var g in groups) RequiredForGroups.Add(g);
        this.RaisePropertyChanged(nameof(HasRequiredForGroups));
    }

    // Navigates to any item (blueprint or product) by type ID
    public ReactiveCommand<int, System.Reactive.Unit> NavigateToItemCommand { get; }

    public ItemBrowserViewModel(ItemDetailsService details, GameData game, MarketSources sources, ContractsStore contracts,
                                LpValueService lpValues, MarketHistoryService historyService,
                                TypePriceHistoryService dailyValues, AppPreferencesService prefs)
    {
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

        _details        = details;
        _game           = game;
        _sources        = sources;
        _contractsStore = contracts;
        _lpValues       = lpValues;
        _dailyValues    = dailyValues;
        _prefs          = prefs;
        _historyService = historyService;
        _selectedPeriod = PeriodOptions[0]; // All Time
        _selectedDerivedPeriod = PeriodOptions[0]; // All Time

        GoBackCommand    = ReactiveCommand.CreateFromTask(GoBackAsync,
                               this.WhenAnyValue(x => x.CanGoBack));
        GoForwardCommand = ReactiveCommand.CreateFromTask(GoForwardAsync,
                               this.WhenAnyValue(x => x.CanGoForward));

        NavigateToItemCommand = ReactiveCommand.CreateFromTask<int>(NavigateWithHistoryAsync);
        ToggleQuickbarCommand = ReactiveCommand.CreateFromTask(ToggleQuickbarAsync);
        // The header's button follows the item on screen.
        this.WhenAnyValue(x => x.SelectedItem).Subscribe(_ => RaiseQuickbarButton());

        // A new item brings its own reprocessing sources for the filter to apply to.
        this.WhenAnyValue(x => x.SelectedItem).Subscribe(_ => RaiseReprocessSources());
        SetRequiredForLevelCommand = ReactiveCommand.Create<string>(s =>
        {
            if (int.TryParse(s, out var level)) RequiredForLevel = level;
        });

        // Debounced search
        this.WhenAnyValue(x => x.SearchText)
            .Throttle(TimeSpan.FromMilliseconds(200))
            .ObserveOn(RxApp.MainThreadScheduler)
            .Subscribe(text =>
            {
                this.RaisePropertyChanged(nameof(IsSearching));
                this.RaisePropertyChanged(nameof(IsBrowsing));
                // The results are on the Browse tab: typing a search shows them.
                if (text.Length > 1) LeftTabIndex = LeftTabBrowse;
                _ = RunSearchAsync(text);
            });

        _ = InitialLoadsAsync();
    }

    private async Task InitialLoadsAsync()
    {
        await LoadTreeAsync();
        await LoadMarketConfigsAsync();
        // For the header's button, before the tab is ever shown.
        await LoadQuickbarAsync();
    }

    // ── Tree loading ──────────────────────────────────────────────────────────

    private async Task LoadTreeAsync()
    {
        try
        {
            // The tree is built once and keeps its names, so it waits for them first (at once in
            // English). Its nodes carry the names shown; everything is found by id.
            await SdeNames.EnsureLoadedAsync(CancellationToken.None);

            var groups = (await _game.MarketGroupsAsync()).Values.ToList();

            // Everything published, market group or not. Search runs off this list, and
            // restricting it to items with a market group made a large class of real items
            // unfindable by name — faction and LP store blueprints, and anything else CCP
            // never put on the market. Those items open fine when reached by type id from
            // another tool, which is what made the gap look arbitrary.
            var allPublished = (await _game.PublishedItemsAsync())
                .Select(t => new TypeSummary(t.TypeId, t.Name, t.MarketGroupId))
                .ToList();

            _allTypes = allPublished;

            // The tree is a market-group hierarchy, so it can only carry the items that
            // belong to one.
            var types = allPublished.Where(t => t.GroupId.HasValue).ToList();
            _parentMap = groups.ToDictionary(g => g.MarketGroupId, g => g.ParentGroupId);
            _groupNameMap = groups.ToDictionary(g => g.MarketGroupId,
                g => g.Name.Length > 0 ? g.Name : $"#{g.MarketGroupId}");

            // Build node map
            var nodeMap = new Dictionary<int, MarketGroupNode>();
            foreach (var g in groups)
                nodeMap[g.MarketGroupId] = new MarketGroupNode
                {
                    GroupId = g.MarketGroupId,
                    Name    = g.Name.Length > 0 ? SdeNames.MarketGroup(g.MarketGroupId, g.Name)
                                                : string.Format(AssetsText.FallbackGroupName, g.MarketGroupId)
                };

            // Add child groups
            foreach (var g in groups)
            {
                if (g.ParentGroupId.HasValue && nodeMap.TryGetValue(g.ParentGroupId.Value, out var parent))
                    parent.Children.Add(nodeMap[g.MarketGroupId]);
            }

            // Add type leaves to their groups, by the name shown; capture TypeNode refs for tree
            // expansion.
            var byGroup      = types.GroupBy(t => t.GroupId!.Value)
                .ToDictionary(g => g.Key, g => g
                    .Select(t => new TypeNode { TypeId = t.TypeId, Name = SdeNames.Type(t.TypeId, t.Name), MarketGroupId = g.Key })
                    .OrderBy(tn => tn.Name, StringComparer.CurrentCulture)
                    .ToList());
            var typeNodeMap  = new Dictionary<int, TypeNode>(types.Count);

            foreach (var (gid, node) in nodeMap)
            {
                if (!byGroup.TryGetValue(gid, out var gTypes)) continue;
                foreach (var tn in gTypes)
                {
                    node.Children.Add(tn);
                    typeNodeMap[tn.TypeId] = tn;
                }
            }

            // Root nodes: no parent, sorted by the name shown
            var roots = groups
                .Where(g => !g.ParentGroupId.HasValue)
                .Select(g => nodeMap[g.MarketGroupId])
                .OrderBy(n => n.Name, StringComparer.CurrentCulture)
                .ToList();

            // Make both maps available before the tree renders.
            _groupNodeMap = nodeMap;
            _typeNodeMap  = typeNodeMap;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var r in roots) RootGroups.Add(r);
                IsLoading = false;
                Status = string.Format(AssetsText.StatusItemsAcrossCategories,
                    Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.TreeItemsOther),      types.Count),
                    Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.TreeCategoriesOther), groups.Count));
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsLoading = false;
                Status = string.Format(AssetsText.ErrLoadingTree, ex.Message);
            });
        }

        await LoadHistoryRegionsAsync();
    }

    // ── Search ────────────────────────────────────────────────────────────────

    private Task RunSearchAsync(string text)
    {
        SearchResults.Clear();

        if (text.Length < 2) return Task.CompletedTask;

        // Finds the name shown and the English alike — names get pasted from English sites and
        // chat — and lists by the name shown, those starting with what was typed first.
        var matches = _allTypes
            .Where(t => SdeNames.Matches(SdeNameKind.Type, t.TypeId, t.Name, text))
            .Select(t => (Type: t, Shown: SdeNames.Type(t.TypeId, t.Name)))
            .OrderBy(x => x.Shown.StartsWith(text, StringComparison.OrdinalIgnoreCase)
                       || x.Type.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(x => x.Shown, StringComparer.CurrentCulture)
            .Take(200)
            .Select(x => new TypeSearchResult
            {
                TypeId    = x.Type.TypeId,
                Name      = x.Shown,
                GroupPath = x.Type.GroupId.HasValue ? BuildGroupPath(x.Type.GroupId.Value) : ""
            });

        foreach (var m in matches)
            SearchResults.Add(m);
        return Task.CompletedTask;
    }

    private string BuildGroupPath(int groupId)
    {
        if (_groupPathCache.TryGetValue(groupId, out var cached)) return cached;

        var parts = new List<string>();
        var current = (int?)groupId;
        var visited = new HashSet<int>();

        // Each market group by the name shown; the map keeps the English.
        while (current.HasValue && !visited.Contains(current.Value))
        {
            visited.Add(current.Value);
            if (_groupNameMap.TryGetValue(current.Value, out var n)) parts.Add(SdeNames.MarketGroup(current.Value, n));
            _parentMap.TryGetValue(current.Value, out current);
        }

        parts.Reverse();
        var path = string.Join(" › ", parts);
        _groupPathCache[groupId] = path;
        return path;
    }

    // ── Quickbar ──────────────────────────────────────────────────────────────
    //
    // The items kept to hand, in folders, as the game's market window keeps them. Shared through
    // the database (ItemQuickbar): every change is made to what the database has at that moment,
    // and the tab is read again whenever it is shown.

    public const int LeftTabBrowse = 0, LeftTabQuickbar = 1;

    private int _leftTabIndex;
    /// <summary>The left pane's tab: the market tree (and search), or the quickbar.</summary>
    public int LeftTabIndex
    {
        get => _leftTabIndex;
        set
        {
            this.RaiseAndSetIfChanged(ref _leftTabIndex, value);
            if (value == LeftTabQuickbar) _ = LoadQuickbarAsync();
        }
    }

    public ObservableCollection<QuickbarNodeVm> Quickbar { get; } = [];
    public bool QuickbarEmpty => Quickbar.Count == 0;

    private List<QuickbarEntry> _quickbar = [];
    // Folders left open, by id: the tab is rebuilt after every change and they stay open.
    private readonly HashSet<string> _openFolders = [];
    // The names the tab shows its items by, for the status line.
    private readonly Dictionary<int, string> _quickbarNames = [];

    private object? _selectedQuickbarNode;
    public object? SelectedQuickbarNode
    {
        get => _selectedQuickbarNode;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedQuickbarNode, value);
            if (value is QuickbarNodeVm { TypeId: int id }) _ = NavigateWithHistoryAsync(id);
        }
    }

    /// <summary>The item on screen is on the quickbar: what the header's button says.</summary>
    public bool IsInQuickbar => _currentTypeId is int id && ItemQuickbar.Contains(_quickbar, id);
    public string QuickbarButtonText => IsInQuickbar ? AssetsText.BtnInQuickbar : AssetsText.BtnAddToQuickbar;
    public string QuickbarButtonTip  => IsInQuickbar ? AssetsText.TipRemoveFromQuickbar : AssetsText.TipAddToQuickbar;

    /// <summary>The header's button: puts the item on screen on the quickbar, or takes it off.</summary>
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ToggleQuickbarCommand { get; }

    /// <summary>Opens a new standing buy order on an item, the item filled in. Wired by the main window.</summary>
    public Action<IReadOnlyList<int>>? AddToStandingBuyOrders { get; set; }

    /// <summary>Puts an item in the Production Calculator's queue, after what is there. Wired by the main window.</summary>
    public Action<IReadOnlyList<int>>? AddToProductionQueue { get; set; }

    public async Task LoadQuickbarAsync()
    {
        try { await ShowQuickbarAsync(await _details.QuickbarAsync()); }
        catch (Exception ex) { Status = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    /// <summary>One change, made to the quickbar as the database has it now; then shown.</summary>
    private async Task<bool> ChangeQuickbarAsync(Func<List<QuickbarEntry>, bool> change)
    {
        try
        {
            var (root, changed) = await _details.ChangeQuickbarAsync(change);
            await ShowQuickbarAsync(root);
            return changed;
        }
        catch (Exception ex)
        {
            Status = string.Format(CommonText.ErrorWithMessage, ex.Message);
            return false;
        }
    }

    private async Task ShowQuickbarAsync(List<QuickbarEntry> root)
    {
        _quickbar = root;
        var english = await _game.TypeNamesAsync(ItemQuickbar.TypeIds(root));
        await SdeNames.EnsureLoadedAsync(CancellationToken.None);

        IEnumerable<QuickbarNodeVm> Nodes(IEnumerable<QuickbarEntry> entries)
            => entries.Select(e =>
                {
                    if (e.TypeId is int id)
                    {
                        var name = SdeNames.Type(id, english.GetValueOrDefault(id, $"#{id}"));
                        _quickbarNames[id] = name;
                        return new QuickbarNodeVm { TypeId = id, Name = name };
                    }
                    var folderId = e.Id ?? "";
                    var folder = new QuickbarNodeVm
                    {
                        FolderId = folderId,
                        Name     = e.Name ?? "",
                        Expanded = open => { if (open) _openFolders.Add(folderId); else _openFolders.Remove(folderId); },
                    };
                    foreach (var child in Nodes(e.Children ?? [])) folder.Children.Add(child);
                    folder.IsExpanded = _openFolders.Contains(folderId);
                    return folder;
                })
                // Folders first, then items, each by the name shown.
                .OrderBy(n => n.IsFolder ? 0 : 1)
                .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Quickbar.Clear();
            foreach (var n in Nodes(root)) Quickbar.Add(n);
            this.RaisePropertyChanged(nameof(QuickbarEmpty));
            RaiseQuickbarButton();
        });
    }

    private void RaiseQuickbarButton()
    {
        this.RaisePropertyChanged(nameof(IsInQuickbar));
        this.RaisePropertyChanged(nameof(QuickbarButtonText));
        this.RaisePropertyChanged(nameof(QuickbarButtonTip));
    }

    /// <summary>The folders an item or folder can go to, by their path; the top level first.
    /// A folder is never offered a place inside itself.</summary>
    public IReadOnlyList<(string? FolderId, string Label)> QuickbarDestinations(string? movingFolderId = null)
    {
        var exclude = new HashSet<string>();
        if (movingFolderId is not null)
        {
            exclude.Add(movingFolderId);
            if (ItemQuickbar.Folders(_quickbar).FirstOrDefault(f => f.Folder.Id == movingFolderId).Folder is { } moving)
                foreach (var (inner, _) in ItemQuickbar.Folders(moving.Children ?? [])) exclude.Add(inner.Id ?? "");
        }
        var list = new List<(string?, string)> { (null, AssetsText.QuickbarTopLevel) };
        foreach (var (folder, path) in ItemQuickbar.Folders(_quickbar))
            if (!exclude.Contains(folder.Id ?? ""))
                list.Add((folder.Id, string.Join(" › ", path)));
        return list;
    }

    public bool QuickbarHas(int typeId) => ItemQuickbar.Contains(_quickbar, typeId);

    private string NameOf(int typeId)
        => _quickbarNames.TryGetValue(typeId, out var name) ? name
         : SelectedItem is { } shown && _currentTypeId == typeId ? shown.Name
         : SdeNames.Type(typeId, $"#{typeId}");

    public async Task AddToQuickbarAsync(int typeId, string? folderId = null)
    {
        if (folderId is not null) _openFolders.Add(folderId);
        var added = await ChangeQuickbarAsync(root => ItemQuickbar.AddItem(root, typeId, folderId));
        Status = string.Format(added ? AssetsText.StatusAddedToQuickbar : AssetsText.StatusAlreadyInQuickbar, NameOf(typeId));
    }

    public async Task RemoveFromQuickbarAsync(int typeId)
    {
        var name = NameOf(typeId);   // before it goes, with its name
        if (await ChangeQuickbarAsync(root => ItemQuickbar.RemoveItem(root, typeId)))
            Status = string.Format(AssetsText.StatusRemovedFromQuickbar, name);
    }

    public Task MoveQuickbarItemAsync(int typeId, string? folderId)
    {
        if (folderId is not null) _openFolders.Add(folderId);
        return ChangeQuickbarAsync(root => ItemQuickbar.MoveItem(root, typeId, folderId));
    }

    public Task MoveQuickbarFolderAsync(string folderId, string? intoId)
    {
        if (intoId is not null) _openFolders.Add(intoId);
        return ChangeQuickbarAsync(root => ItemQuickbar.MoveFolder(root, folderId, intoId));
    }

    public Task NewQuickbarFolderAsync(string name, string? parentId)
    {
        if (parentId is not null) _openFolders.Add(parentId);
        return ChangeQuickbarAsync(root => ItemQuickbar.NewFolder(root, name, parentId) is not null);
    }

    public Task RenameQuickbarFolderAsync(string folderId, string name)
        => ChangeQuickbarAsync(root => ItemQuickbar.RenameFolder(root, folderId, name));

    public Task DeleteQuickbarFolderAsync(string folderId)
        => ChangeQuickbarAsync(root => ItemQuickbar.DeleteFolder(root, folderId));

    private async Task ToggleQuickbarAsync()
    {
        if (_currentTypeId is not int id) return;
        if (IsInQuickbar) await RemoveFromQuickbarAsync(id);
        else              await AddToQuickbarAsync(id);
    }

    // ── Item loading ──────────────────────────────────────────────────────────

    public async Task SelectTypeAsync(int typeId) => await NavigateWithHistoryAsync(typeId);

    // External callers use this; name param kept for API compatibility.
    public async Task NavigateToTypeAsync(int typeId, string name) => await NavigateWithHistoryAsync(typeId);

    // ── History-aware navigation ──────────────────────────────────────────────

    private async Task NavigateWithHistoryAsync(int typeId)
    {
        if (_currentTypeId == typeId) return; // already showing this item

        if (_currentTypeId.HasValue)
        {
            _historyBack.Add(_currentTypeId.Value);
            if (_historyBack.Count > HistoryDepth)
                _historyBack.RemoveAt(0);
        }
        _historyFwd.Clear();
        _currentTypeId = typeId;
        UpdateHistoryState();

        await Dispatcher.UIThread.InvokeAsync(() => ExpandAndSelectTreeNode(typeId));
        await LoadItemAsync(typeId);
    }

    private async Task GoBackAsync()
    {
        if (_historyBack.Count == 0) return;

        int prevId = _historyBack[^1];
        _historyBack.RemoveAt(_historyBack.Count - 1);

        if (_currentTypeId.HasValue)
            _historyFwd.Add(_currentTypeId.Value);

        _currentTypeId = prevId;
        UpdateHistoryState();

        await Dispatcher.UIThread.InvokeAsync(() => ExpandAndSelectTreeNode(prevId));
        await LoadItemAsync(prevId);
    }

    private async Task GoForwardAsync()
    {
        if (_historyFwd.Count == 0) return;

        int nextId = _historyFwd[^1];
        _historyFwd.RemoveAt(_historyFwd.Count - 1);

        if (_currentTypeId.HasValue)
        {
            _historyBack.Add(_currentTypeId.Value);
            if (_historyBack.Count > HistoryDepth)
                _historyBack.RemoveAt(0);
        }

        _currentTypeId = nextId;
        UpdateHistoryState();

        await Dispatcher.UIThread.InvokeAsync(() => ExpandAndSelectTreeNode(nextId));
        await LoadItemAsync(nextId);
    }

    private void UpdateHistoryState()
    {
        CanGoBack    = _historyBack.Count > 0;
        CanGoForward = _historyFwd.Count  > 0;
    }

    // Clears the search field (shows the tree), expands ancestor groups for typeId,
    // and selects the matching TypeNode — all without triggering NavigateWithHistoryAsync.
    // Must be called on the UI thread.
    private void ExpandAndSelectTreeNode(int typeId)
    {
        // Show tree instead of search results.
        _searchText = "";
        this.RaisePropertyChanged(nameof(SearchText));
        this.RaisePropertyChanged(nameof(IsSearching));
        this.RaisePropertyChanged(nameof(IsBrowsing));
        SearchResults.Clear();

        if (!_typeNodeMap.TryGetValue(typeId, out var typeNode)) return;

        // Expand every ancestor group so the leaf is visible.
        var groupId = (int?)typeNode.MarketGroupId;
        while (groupId.HasValue)
        {
            if (_groupNodeMap.TryGetValue(groupId.Value, out var gn))
                gn.IsExpanded = true;
            _parentMap.TryGetValue(groupId.Value, out groupId);
        }

        // Select the node directly without going through the setter (avoids re-entry).
        _selectedNode = typeNode;
        this.RaisePropertyChanged(nameof(SelectedNode));
    }

    // ── Price History ─────────────────────────────────────────────────────────

    public async Task LoadHistoryRegionsAsync()
    {
        var regions = (await _historyService.RegionsAsync()).OrderBy(r => r.RegionName, StringComparer.Ordinal).ToList();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            HistoryRegions.Clear();
            foreach (var r in regions) HistoryRegions.Add(r);
            HasPriceHistoryRegions = HistoryRegions.Count > 0;
            if (_selectedHistoryRegion is null && HistoryRegions.Count > 0)
                SelectedHistoryRegion = HistoryRegions[0];
        });
    }

    public async Task LoadPriceHistoryAsync()
    {
        if (SelectedHistoryRegion is null || SelectedItem is null)
            return;

        // Cancel any in-progress load
        var prevCts = _historyCts;
        _historyCts = new CancellationTokenSource();
        var ct = _historyCts.Token;
        try { prevCts.Cancel(); prevCts.Dispose(); } catch { }   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.

        var regionId = SelectedHistoryRegion.RegionId;
        var typeId   = SelectedItem.TypeId;

        IsLoadingHistory = true;
        HistoryRows.Clear();
        HistoryIsEmpty = true;

        try
        {
            await _historyService.EnsureFreshAsync(regionId, typeId, ct);

            if (ct.IsCancellationRequested) return;

            var rows = await _historyService.GetHistoryAsync(regionId, typeId);

            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _allHistoryRows = rows;
                ApplyPeriodFilter();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Status = AppErrorLogger.Line("Price history", ex);
            HistoryIsEmpty = true;
        }
        finally { IsLoadingHistory = false; }
    }

    private void ApplyPeriodFilter()
    {
        IEnumerable<MarketTypeHistory> source = _allHistoryRows;
        if (_selectedPeriod.Days > 0)
        {
            var cutoff = AppClock.UtcDateTime.AddDays(-_selectedPeriod.Days).ToString("yyyy-MM-dd");
            source = source.Where(r => string.CompareOrdinal(r.Date, cutoff) >= 0);
        }
        var filtered = source.ToList();

        HistoryRows.Clear();
        foreach (var r in filtered) HistoryRows.Add(r);
        HistoryIsEmpty = filtered.Count == 0;

        try { BuildHistoryChart(filtered); }
        catch (Exception chartEx)
        {
            Status = AppErrorLogger.Line("Price history chart", chartEx);
            HistorySeries = [];
            HistoryXAxes  = [];
            HistoryYAxes  = [];
        }
    }

    private void BuildHistoryChart(List<MarketTypeHistory> rows)
    {
        if (rows.Count == 0)
        {
            HistorySeries = [];
            HistoryXAxes  = [];
            HistoryYAxes  = [];
            return;
        }

        // Sort oldest→newest for the chart
        var sorted = rows.OrderBy(r => r.Date).ToList();

        static DateTimePoint ToPoint(MarketTypeHistory r, double v)
        {
            if (!DateTime.TryParse(r.Date, out var dt)) dt = DateTime.MinValue;
            return new DateTimePoint(dt, v);
        }

        var avgPts  = sorted.Select(r => ToPoint(r, r.Average)).ToList();
        var highPts = sorted.Select(r => ToPoint(r, r.Highest)).ToList();
        var lowPts  = sorted.Select(r => ToPoint(r, r.Lowest)).ToList();
        var volPts  = sorted.Select(r => ToPoint(r, r.Volume)).ToList();

        static SolidColorPaint P(SKColor c) => new(c);

        HistorySeries =
        [
            new LineSeries<DateTimePoint>
            {
                Name           = AssetsText.SeriesAvg,
                Values         = avgPts,
                Stroke         = new SolidColorPaint(SKColors.Gold, 2),
                Fill           = null,
                GeometryFill   = null,
                GeometryStroke = null,
                ScalesYAt      = 0,
                YToolTipLabelFormatter = p => string.Format(AssetsText.TipChartAvg, p.Coordinate.PrimaryValue),
            },
            new LineSeries<DateTimePoint>
            {
                Name           = AssetsText.ColHigh,
                Values         = highPts,
                Stroke         = new SolidColorPaint(SKColors.MediumSeaGreen, 1),
                Fill           = null,
                GeometryFill   = null,
                GeometryStroke = null,
                ScalesYAt      = 0,
                YToolTipLabelFormatter = p => string.Format(AssetsText.TipChartHigh, p.Coordinate.PrimaryValue),
            },
            new LineSeries<DateTimePoint>
            {
                Name           = AssetsText.ColLow,
                Values         = lowPts,
                Stroke         = new SolidColorPaint(SKColors.IndianRed, 1),
                Fill           = null,
                GeometryFill   = null,
                GeometryStroke = null,
                ScalesYAt      = 0,
                YToolTipLabelFormatter = p => string.Format(AssetsText.TipChartLow, p.Coordinate.PrimaryValue),
            },
            new ColumnSeries<DateTimePoint>
            {
                Name      = AssetsText.SeriesVolume,
                Values    = volPts,
                Fill      = P(new SKColor(91, 155, 213, 100)),
                Stroke    = null,
                ScalesYAt = 1,
                YToolTipLabelFormatter = p => string.Format(AssetsText.TipChartVolume, p.Coordinate.PrimaryValue),
            },
        ];

        HistoryXAxes =
        [
            new DateTimeAxis(TimeSpan.FromDays(1), d => d.ToString(CommonText.DateMonthDay))
            {
                LabelsPaint    = ChartPaint.Labels,
                SeparatorsPaint = ChartPaint.Separators,
            }
        ];

        HistoryYAxes =
        [
            new Axis
            {
                Name           = "ISK",
                LabelsPaint    = ChartPaint.AccentLabels,
                SeparatorsPaint = ChartPaint.Separators,
                Labeler        = v => IskText.Axis(v),
                Position       = LiveChartsCore.Measure.AxisPosition.Start,
            },
            new Axis
            {
                Name           = AssetsText.SeriesVolume,
                LabelsPaint    = ChartPaint.Labels,
                SeparatorsPaint = null,
                Labeler        = v => v >= 1_000_000 ? $"{v/1_000_000:N1}M"
                                    : v >= 1_000     ? $"{v/1_000:N1}K"
                                    : $"{v:N0}",
                Position       = LiveChartsCore.Measure.AxisPosition.End,
                ShowSeparatorLines = false,
            },
        ];
    }

    // ── Derived History loading / chart ───────────────────────────────────────

    public async Task LoadDerivedHistoryAsync()
    {
        var item = SelectedItem;
        if (item is null) return;

        // Cancel any in-progress load
        var prevCts = _derivedCts;
        _derivedCts = new CancellationTokenSource();
        var ct = _derivedCts.Token;
        try { prevCts.Cancel(); prevCts.Dispose(); } catch { }   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.

        var typeId = item.TypeId;
        IsLoadingDerived = true;
        try
        {
            var rows = await Task.Run(() => _dailyValues.DailyAsync(typeId, ct), ct);

            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _allDerivedRows = rows;
                ApplyDerivedPeriodFilter();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Set inside the callback, not outside it: this runs off the UI thread, and
                // Status is bound.
                Status = AppErrorLogger.Line("Derived history", ex);
                _allDerivedRows = [];
                ApplyDerivedPeriodFilter();
            });
        }
        finally { IsLoadingDerived = false; }
    }

    private void ApplyDerivedPeriodFilter()
    {
        IEnumerable<TypeDayValues> source = _allDerivedRows;
        if (_selectedDerivedPeriod.Days > 0)
        {
            var cutoff = AppClock.UtcDateTime.AddDays(-_selectedDerivedPeriod.Days).ToString("yyyy-MM-dd");
            source = source.Where(r => string.Compare(r.Date, cutoff, StringComparison.Ordinal) >= 0);
        }
        var filtered = source.ToList();
        DerivedIsEmpty = filtered.Count == 0;

        try { BuildDerivedChart(filtered); }
        catch (Exception ex)
        {
            Status = AppErrorLogger.Line("Derived chart", ex);
            DerivedSeries = [];
            DerivedXAxes  = [];
            DerivedYAxes  = [];
        }
    }

    private void BuildDerivedChart(List<TypeDayValues> rows)
    {
        if (rows.Count == 0)
        {
            DerivedSeries = [];
            DerivedXAxes  = [];
            DerivedYAxes  = [];
            return;
        }

        static DateTimePoint ToPoint(TypeDayValues r, double? v)
        {
            if (!DateTime.TryParse(r.Date, out var dt)) dt = DateTime.MinValue;
            return new DateTimePoint(dt, v);   // null value → gap in the line
        }

        var marketPts   = rows.Select(r => ToPoint(r, r.MarketValue)).ToList();
        var buildPts    = rows.Select(r => ToPoint(r, r.BuildCost)).ToList();
        var contractPts  = rows.Select(r => ToPoint(r, r.ContractPrice)).ToList();
        var reprocessPts = rows.Select(r => ToPoint(r, r.ReprocessValue)).ToList();
        var acquirePts   = rows.Select(r => ToPoint(r, r.AcquisitionCost)).ToList();

        static LineSeries<DateTimePoint> Line(string name, List<DateTimePoint> pts, SKColor c) => new()
        {
            Name                   = name,
            Values                 = pts,
            Stroke                 = new SolidColorPaint(c) { StrokeThickness = 2 },
            Fill                   = null,
            GeometryFill           = new SolidColorPaint(c),
            GeometryStroke         = null,
            GeometrySize           = 4,
            LineSmoothness         = 0.3,
            YToolTipLabelFormatter = p => string.Format(AssetsText.TipChartSeriesIsk, name, p.Coordinate.PrimaryValue),
        };

        DerivedSeries =
        [
            Line(AssetsText.SeriesMarket,   marketPts,   new SKColor(0x5b, 0x9b, 0xd5)),
            Line(AssetsText.SeriesBuild,    buildPts,    new SKColor(0xed, 0x7d, 0x31)),
            Line(AssetsText.SeriesContract, contractPts, new SKColor(0xf1, 0xc4, 0x0f)),
            Line(AssetsText.SeriesReprocessed, reprocessPts, new SKColor(0x1a, 0xbc, 0x9c)),
            // Only on days we had bought some; the line gaps elsewhere.
            Line(AssetsText.SeriesAcquisition, acquirePts, new SKColor(0xc0, 0x84, 0xfc)),
        ];

        DerivedXAxes =
        [
            new DateTimeAxis(TimeSpan.FromDays(1), d => d.ToString(CommonText.DateMonthDay))
            {
                LabelsPaint     = ChartPaint.Labels,
                SeparatorsPaint = ChartPaint.Separators,
            }
        ];

        DerivedYAxes =
        [
            new Axis
            {
                Name            = "ISK",
                LabelsPaint     = ChartPaint.AccentLabels,
                SeparatorsPaint = ChartPaint.Separators,
                Labeler         = v => IskText.Axis(v),
            }
        ];
    }

    private async Task LoadItemAsync(int typeId)
    {
        var prevCts = _itemCts;
        _itemCts = new CancellationTokenSource();
        var ct = _itemCts.Token;
        try { prevCts.Cancel(); } catch { /* ignore */ }   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.

        try
        {
            // The item's names in the interface language — the header's, and every list's on the
            // tabs; see Localization/SdeNames.cs. Display only: nothing reads them back, and TypeId
            // is what the rest of the screen keys on. Awaited before any of them is built, so the
            // item does not show English and then never change: at once in English, and otherwise
            // a wait for the one background load, the first time.
            await SdeNames.EnsureLoadedAsync(ct);

            var item = await _details.GetAsync(typeId, ct);
            if (item is null || ct.IsCancellationRequested) return;
            var type = item.Type;

            var groupPath = type.MarketGroupId.HasValue
                ? BuildGroupPath(type.MarketGroupId.Value) : "";

            // Type stats (always shown)
            var typeStats = BuildTypeStats(type);

            // Dogma attributes (optional)
            var dogmaAttrs = BuildDogmaAttrs(item.Attributes);

            // Industry
            var (producedBy, usedIn, reprocessedFrom, reprocessedTo) = BuildIndustry(item);
            var blueprintDetail = BuildBlueprintDetail(typeId, item.Blueprint);

            // Requirements (skills needed to use/build this item — any item can have these)
            IReadOnlyList<BpSkillVm> requirements = [.. item.Requirements.Select(s => new BpSkillVm(
                SdeNames.Type(s.SkillTypeId, s.Name ?? string.Format(AssetsText.FallbackSkillName, s.SkillTypeId)), s.SkillTypeId, s.Level))];

            // Market value (uses the configured asset-value config + price type)
            string marketValueText  = "";
            string marketValueLabel = AssetsText.MarketValueLabel;
            if (item.MarketValue is > 0)
            {
                marketValueText  = IskText.Price(item.MarketValue.Value);
                marketValueLabel = string.Format(AssetsText.MarketValueWithPriceType, MarketPriceType.Label(item.MarketPriceType));
            }

            // Build cost: of one, or of a run for a blueprint copy.
            var buildCostText = item.BuildCost is > 0 ? IskText.Price((double)item.BuildCost.Value)
                              : item.CopyRunCost is { } run ? string.Format(AssetsText.IskPerRun, IskText.Price((double)run))
                              : "";
            var hasBuildCost  = item.BuildCost is not null || item.CopyRunCost is not null;

            // Reprocessing value
            var reprValueText = item.ReprocessValue is > 0 ? IskText.Price(item.ReprocessValue.Value) : "";

            // The description in the interface language, where the SDE has it: one row, read as the
            // item opens — see Localization/SdeTexts.cs. At once in English, and the English column
            // is the fallback. Display only, with its markup stripped as the English's always was.
            var description = await SdeTexts.GetAsync(SdeTextKind.TypeDescription, typeId, type.Description, ct);

            if (ct.IsCancellationRequested) return;

            var vm = new ItemDisplayVm
            {
                TypeId           = typeId,
                Name             = SdeNames.Type(typeId, type.Name),
                Description      = TagRegex.Replace(description, ""),
                GroupPath        = groupPath,
                VolumeText       = type.Volume > 0 ? $"{type.Volume:N2} m³" : "",
                PortionSize      = type.PortionSize,
                MarketValueLabel = marketValueLabel,
                MarketValueText      = marketValueText,
                BuildCostText        = buildCostText,
                HasBuildCost         = hasBuildCost,
                ReprocessedValueText = reprValueText,
                TypeStats        = typeStats,
                DogmaAttrs       = dogmaAttrs,
                ProducedBy       = producedBy,
                UsedIn           = usedIn,
                ReprocessedFrom  = reprocessedFrom,
                ReprocessedTo    = reprocessedTo,
                BlueprintDetail  = blueprintDetail,
                Requirements     = requirements,
                IsSkill          = item.IsSkill,
                RequiredForByLevel = BuildRequiredFor(item.RequiredFor),
            };

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                SelectedItem       = vm;
                SelectedBpActivity = blueprintDetail?.Activities is [var first, ..] ? first : null;
                RequiredForLevel   = 1;
                RebuildRequiredForGroups(); // always rebuild — RequiredForLevel may already have been 1
                this.RaisePropertyChanged(nameof(HasItemsAtLevel1));
                this.RaisePropertyChanged(nameof(HasItemsAtLevel2));
                this.RaisePropertyChanged(nameof(HasItemsAtLevel3));
                this.RaisePropertyChanged(nameof(HasItemsAtLevel4));
                this.RaisePropertyChanged(nameof(HasItemsAtLevel5));
                this.RaisePropertyChanged(nameof(HasItem));
                this.RaisePropertyChanged(nameof(NoItem));
                _ = LoadOrdersAsync();
                if (HasPriceHistoryRegions)
                    _ = LoadPriceHistoryAsync();
                _ = LoadDerivedHistoryAsync();
                _ = LoadLpOffersAsync(typeId, ct);
                _ = LoadContractsAsync(typeId, ct);
                _ = LoadAssetsAsync(typeId);
            });

            // Load icon asynchronously
            _ = LoadIconAsync(typeId, vm, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    // ── Market orders loading ─────────────────────────────────────────────────

    private async Task LoadMarketConfigsAsync()
    {
        // Each source named as Settings names it: a region or station left as picked in the
        // interface language.
        var configs = (await _sources.ListAsync())
            .Where(c => c.IsEnabled && c.Method is (MarketMethod.EsiRegion or MarketMethod.PlayerStructure))
            .Select(c => new MarketConfigOption { Id = c.Id, LocationName = c.Name, Method = c.Method, DisplayName = c.Shown })
            .ToList();

        var remembered = UiState.Get(UiState.MarketSource, _prefs);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            MarketConfigs.Clear();

            // Only worth offering when there is more than one source to combine.
            if (configs.Count > 1)
                MarketConfigs.Add(new MarketConfigOption { Id = AllSourcesId, LocationName = AssetsText.AllSources });

            foreach (var c in configs) MarketConfigs.Add(c);
            this.RaisePropertyChanged(nameof(HasMarketConfigs));

            // Matched by name rather than id: config ids are reassigned when sources are
            // removed and re-added in Settings, which would silently restore the wrong one.
            // All Sources by its key, since its name on screen follows the interface language.
            if (SelectedMarketConfig is null)
                SelectedMarketConfig =
                    (remembered is not null
                        ? MarketConfigs.FirstOrDefault(c => SourceKey(c) == remembered)
                        : null)
                    ?? MarketConfigs.FirstOrDefault();
        });
    }

    private async Task LoadOrdersAsync()
    {
        var cts  = new CancellationTokenSource();
        _ordersCts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _ordersCts.Dispose();
        _ordersCts = cts;
        var ct = cts.Token;

        var config = SelectedMarketConfig;
        var item   = SelectedItem;

        BuyOrders.Clear();
        SellOrders.Clear();

        if (config is null || item is null) return;

        IsLoadingOrders = true;
        try
        {
            // Every configured source at once, or the one picked.
            var configIds = config.Id == AllSourcesId
                ? MarketConfigs.Where(c => c.Id != AllSourcesId).Select(c => c.Id).ToList() : [config.Id];
            var (orders, places) = await _details.OrdersAsync(configIds, item.TypeId, ct);

            if (ct.IsCancellationRequested) return;

            string configStructureName = config.Method == MarketMethod.PlayerStructure
                ? config.LocationName : "";

            // Falls through name → the config's own name (only right when the source *is* that
            // structure) → a label naming the system and saying why there is no name.
            string UnnamedStructure(OrderPlace place)
            {
                if (configStructureName.Length > 0) return configStructureName;

                // A structure we have no docking rights to (403) cannot be named — ESI only tells
                // you what a structure is called if you can dock there. That is permanent, not a
                // gap waiting to fill, so say so rather than leaving a generic label that reads
                // like a bug.
                var reason = place.Known?.Status switch
                {
                    StructureStatus.NoAccess => AssetsText.LocPrivateStructure,
                    StructureStatus.NotFound => AssetsText.LocUnanchoredStructure,
                    _                        => AssetsText.LocPlayerStructure,
                };
                return place.System is { Name.Length: > 0 } system ? $"{system.Shown} - {reason}" : reason;
            }

            // An NPC station in the interface language (the grid only shows it); a structure as named.
            string GetLocation(MarketRawOrder o)
            {
                var place = places[o.LocationId];
                return !string.IsNullOrWhiteSpace(place.Known?.Name) ? place.Known.Shown
                     : o.LocationId < GameData.FirstStructureId ? string.Format(AssetsText.FallbackStationName, o.LocationId)
                     : UnnamedStructure(place);
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                BuyOrders.Clear();
                SellOrders.Clear();

                foreach (var o in orders.Where(o => o.IsBuyOrder).OrderByDescending(o => o.Price))
                    BuyOrders.Add(new OrderRowVm
                    {
                        Price        = o.Price,
                        VolumeRemain = o.VolumeRemain,
                        VolumeTotal  = o.VolumeTotal,
                        MinVolume    = o.MinVolume,
                        Range        = o.Range,
                        LocationName = GetLocation(o),
                        LocationId   = o.LocationId,
                        IsStation    = places[o.LocationId].Known?.IsStation ?? false,
                        Security     = places[o.LocationId].System?.Security,
                        Expires      = o.Issued.AddDays(o.Duration),
                    });

                foreach (var o in orders.Where(o => !o.IsBuyOrder).OrderBy(o => o.Price))
                    SellOrders.Add(new OrderRowVm
                    {
                        Price        = o.Price,
                        VolumeRemain = o.VolumeRemain,
                        VolumeTotal  = o.VolumeTotal,
                        MinVolume    = o.MinVolume,
                        Range        = o.Range,
                        LocationName = GetLocation(o),
                        LocationId   = o.LocationId,
                        IsStation    = places[o.LocationId].Known?.IsStation ?? false,
                        Security     = places[o.LocationId].System?.Security,
                        Expires      = o.Issued.AddDays(o.Duration),
                    });
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => Status = string.Format(AssetsText.ErrOrders, ex.Message));
        }
        finally { IsLoadingOrders = false; }
    }

    private static IReadOnlyList<AttrDisplayVm> BuildTypeStats(SdeType t)
    {
        var list = new List<AttrDisplayVm>();
        if (t.Volume   > 0)         list.Add(new AttrDisplayVm(AssetsText.StatVolume,       $"{t.Volume:N4} m³"));
        if (t.Mass     > 0)         list.Add(new AttrDisplayVm(AssetsText.StatMass,         $"{t.Mass:N0} kg"));
        if (t.Capacity > 0)         list.Add(new AttrDisplayVm(AssetsText.StatCapacity,     $"{t.Capacity:N2} m³"));
        if (t.PortionSize > 1)      list.Add(new AttrDisplayVm(AssetsText.StatPortionSize, $"{t.PortionSize:N0}"));
        if (t.BasePrice is > 0)     list.Add(new AttrDisplayVm(AssetsText.StatBasePrice,   $"{t.BasePrice.Value:N2} ISK"));
        return list;
    }

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex CamelSplit { get; }

    private static string PrettyName(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        var s = CamelSplit.Replace(name, " ");
        return char.ToUpper(s[0]) + s[1..];
    }

    private static List<AttrGroupVm> BuildDogmaAttrs(ItemAttributes attrs)
    {
        // The units, and the groups, types and attributes that some of the values are, as the screen
        // shows them: the game's own unit names ("米", not "m", in Chinese).
        var units = new UnitNames(
            attrs.Units.ToDictionary(u => u.Key, u => SdeNames.DogmaUnit(u.Key, u.Value)),
            attrs.Groups.ToDictionary(g => g.Key, g => SdeNames.Group(g.Key, g.Value)),
            attrs.Types.ToDictionary(x => x.Key, x => SdeNames.Type(x.Key, x.Value)),
            attrs.Attributes.ToDictionary(d => d.Key, d => SdeNames.DogmaAttribute(d.Key,
                d.Value.DisplayName.Length > 0 ? d.Value.DisplayName : PrettyName(d.Value.Name))));

        return attrs.Shown
            .Select(a =>
            {
                // The display name in the interface language, where the SDE has one; the English,
                // or the code name made readable, where it has not.
                var dn    = SdeNames.DogmaAttribute(a.AttributeId,
                    a.DisplayName.Length > 0 && a.DisplayName != a.Name ? a.DisplayName : PrettyName(a.Name));
                var value = FormatAttrValue(a.Value, a.UnitId, units);
                return (CatId: a.CategoryId, Attr: new AttrDisplayVm(dn, value));
            })
            .GroupBy(x => x.CatId)
            .OrderBy(g => g.Key ?? int.MaxValue)
            .Select(g =>
            {
                var catName = g.Key.HasValue && attrs.Categories.TryGetValue(g.Key.Value, out var n)
                    ? SdeNames.Get(SdeNameKind.DogmaAttributeCategory, g.Key.Value, n) : "";
                return new AttrGroupVm(catName, [.. g.OrderBy(x => x.Attr.Name, StringComparer.CurrentCulture).Select(x => x.Attr)]);
            })
            .ToList();
    }

    /// <summary>The three ways this item meets industry, each list by the name shown or the yield.</summary>
    private static (IReadOnlyList<BlueprintVm>, IReadOnlyList<MaterialUseVm>,
                    IReadOnlyList<ReprocessSourceVm>, IReadOnlyList<ReprocessOutputVm>) BuildIndustry(ItemDetails item)
    {
        static string Print(int id, string? name) => SdeNames.Type(id, name ?? string.Format(AssetsText.FallbackBlueprintName, id));

        var producedBy = item.Industry.ProducedBy
            .Select(b => new BlueprintVm(Print(b.BlueprintTypeId, b.Name), b.BlueprintTypeId, Materials(b.Materials)))
            .OrderBy(b => b.BlueprintName, StringComparer.CurrentCulture)
            .ToList();

        var usedIn = item.Industry.UsedIn
            .Select(u => new MaterialUseVm(Print(u.BlueprintTypeId, u.Name), u.BlueprintTypeId,
                u.Product is { } p ? SdeNames.Type(p.TypeId, p.Name) : ""))
            .OrderBy(u => u.BlueprintName, StringComparer.CurrentCulture)
            .ToList();

        // ⚠️ Each source is judged against its OWN ceiling. A list mixing Clear Icicle with Helium
        // Fuel Block is a list mixing 90.6% ore with 55% scrapmetal, and one rate across both
        // would be wrong for half the rows.
        var reprocessedFrom = item.Industry.ReprocessedFrom
            .Select(x => new ReprocessSourceVm(
                SdeNames.Type(x.TypeId, x.Name), x.TypeId, x.PortionSize, x.Quantity,
                RefineYield.For(x.GroupId, x.CategoryId), x.CategoryId == RefineYield.AsteroidCategoryId))
            .OrderByDescending(x => x.Yield)
            .ThenBy(x => x.SourceName, StringComparer.CurrentCulture)
            .ToList();

        // What this item itself yields. One rate for the whole section, because it is one item
        // going in — the caption says which and why.
        var ownRate = RefineYield.For(item.Type.GroupId, item.CategoryId);
        var reprocessedTo = item.Industry.ReprocessedTo
            .Select(x => new ReprocessOutputVm(SdeNames.Type(x.TypeId, x.Name), x.TypeId, x.Quantity, ownRate))
            .OrderByDescending(x => x.Yield)
            .ThenBy(x => x.OutputName, StringComparer.CurrentCulture)
            .ToList();

        return (producedBy, usedIn, reprocessedFrom, reprocessedTo);
    }

    private static List<BlueprintMatVm> Materials(IEnumerable<ItemAmount> materials) =>
        [.. materials.Select(m => new BlueprintMatVm(SdeNames.Type(m.TypeId, m.Name), m.TypeId, m.Quantity))
            .OrderBy(m => m.MaterialName, StringComparer.CurrentCulture)];

    private static BlueprintDetailVm? BuildBlueprintDetail(int typeId, ItemBlueprint? bp)
    {
        if (bp is null) return null;

        var activityOrder = new[] { "manufacturing", "reaction", "invention", "copying", "research_material", "research_time" };
        var activities = new List<BpActivityVm>();

        // Each list by the name shown.
        foreach (var key in activityOrder)
        {
            var prods = bp.Products.Where(p => p.Activity == key)
                // Invention makes a copy of the T2 print: "(Copy)", as everywhere a print is named.
                .Select(p => new BpProductVm(PrintLabel.Name(p.ProductTypeId, p.Name, key == "invention" ? PrintKind.Copy : PrintKind.None),
                                             p.ProductTypeId, p.Quantity, p.Probability))
                .OrderBy(p => p.ProductName, StringComparer.CurrentCulture)
                .ToList();
            var mats = Materials(bp.Materials.Where(m => m.Activity == key).Select(m => m.Item));
            var skills = bp.Skills.Where(s => s.Activity == key)
                .Select(s => new BpSkillVm(SdeNames.Type(s.SkillTypeId, s.Name), s.SkillTypeId, s.Level))
                .OrderBy(s => s.SkillName, StringComparer.CurrentCulture)
                .ToList();

            if (prods.Count == 0 && mats.Count == 0 && skills.Count == 0) continue;

            var label = key switch
            {
                "manufacturing"     => AssetsText.ActivityManufacturing,
                "reaction"          => AssetsText.ActivityReaction,
                "invention"         => AssetsText.ActivityInvention,
                "copying"           => AssetsText.ActivityCopying,
                "research_material" => AssetsText.ActivityMeResearch,
                "research_time"     => AssetsText.ActivityTeResearch,
                _                   => key,
            };
            activities.Add(new BpActivityVm(key, label, prods, mats, skills));
        }

        return activities.Count == 0 ? null : new BlueprintDetailVm(typeId, activities, bp.MaxProductionLimit);
    }

    // What items require this skill, grouped by category, keyed by the
    // level at which they require it (I-V) so the view can filter to one level at a time.
    private static Dictionary<int, IReadOnlyList<RequiredForGroupVm>> BuildRequiredFor(IEnumerable<SkillUse> uses)
    {
        // Names as shown: the group headings and the items under them. The blueprints that need the skill
        // to run are grouped by activity rather than folded in with the categories, because
        // "Manufacturing" and "Ship" answer different questions about the same skill.
        var byLevel = uses.GroupBy(u => u.Level).ToDictionary(g => g.Key, g => g.Select(u => (
            CategoryName: u.Activity is { } activity ? ActivityGroupName(activity) : SdeNames.Category(u.CategoryId, u.Category),
            ItemName:     SdeNames.Type(u.TypeId, u.Name),
            ItemTypeId:   u.TypeId)));

        return byLevel.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<RequiredForGroupVm>)[.. kv.Value
                // ⚠️ Distinct first. One blueprint can name the same skill at the same level on
                // more than one activity — manufacturing and copying both wanting Industry I —
                // and those rows land in one group looking like a duplicated entry.
                .Distinct()
                .GroupBy(i => i.CategoryName)
                .OrderBy(g => g.Key, StringComparer.CurrentCulture)
                .Select(g => new RequiredForGroupVm(g.Key,
                    g.OrderBy(i => i.ItemName, StringComparer.CurrentCulture)
                     .Select(i => new RequiredForItemVm(i.ItemName, i.ItemTypeId, kv.Key))
                     .ToList()))]);
    }

    /// <summary>The SDE's activity keys, as a reader would name them.</summary>
    private static string ActivityGroupName(string activity) => activity switch
    {
        "manufacturing"        => AssetsText.ActivityManufacturing,
        "invention"            => AssetsText.ActivityInvention,
        "copying"              => AssetsText.ActivityCopying,
        "research_material"    => AssetsText.ActivityMaterialResearch,
        "research_time"        => AssetsText.ActivityTimeResearch,
        "reaction"             => AssetsText.ActivityReactions,
        _                      => activity.Length > 0
                                    ? char.ToUpperInvariant(activity[0]) + activity[1..]
                                    : AssetsText.ActivityIndustryFallback,
    };

    private async Task LoadIconAsync(int typeId, ItemDisplayVm vm, CancellationToken ct)
    {
        try
        {
            var variant = vm.IsBlueprint ? "bp" : "icon";
            var url   = $"https://images.evetech.net/types/{typeId}/{variant}?size=64";
            var bytes = await _http.GetByteArrayAsync(url, ct);
            using var ms = new MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            await Dispatcher.UIThread.InvokeAsync(() => vm.Icon = bmp);
        }
        catch { /* icon is optional */ }
    }

    // ── Attribute units ───────────────────────────────────────────────────────
    //
    // ⚠️ Keyed by the SDE's own dogma unit ids (SdeDogmaUnits), and shown the way the game client
    // shows an attribute. This was a hand-kept table whose ids matched the SDE's in a handful of
    // places: powergrid (MW) read "GJ/s", capacitor recharge (milliseconds) "tf", and CPU and
    // velocity had no unit at all.
    //
    // Most units are the value and the unit's display name from the SDE ("250 m/sec", "40 tf").
    // Some are converted first: milliseconds are shown in seconds, and the resonance and
    // multiplier units as the percentage they mean. The units whose value is an id or a code — a
    // group, a type, an attribute, a size, yes or no — show the thing it names.

    private const int UnitMilliseconds            = 101;
    private const int UnitInverseAbsolutePercent  = 108;   // a resonance: 0.6 → 40 %
    private const int UnitModifierPercent         = 109;   // 1.1 → 10 %
    private const int UnitInversedModifierPercent = 111;   // 0.85 → 15 %
    private const int UnitGroupId                 = ItemAttributes.GroupIdUnit;
    private const int UnitTypeId                  = ItemAttributes.TypeIdUnit;
    private const int UnitSizeClass               = 117;
    private const int UnitAttributeId             = ItemAttributes.AttributeIdUnit;
    private const int UnitFittingSlots            = 122;
    private const int UnitAbsolutePercent         = 127;   // 0.25 → 25 %
    private const int UnitHours                   = 129;
    private const int UnitSlot                    = 136;
    private const int UnitBoolean                 = 137;
    private const int UnitBonus                   = 139;   // +2
    private const int UnitLevel                   = 140;
    private const int UnitSex                     = 142;
    private const int UnitDatetime                = 143;   // days since 1970

    /// <summary>What an attribute's unit needs in order to be shown: the SDE's display names for
    /// the units, and the names of the groups, types and attributes some attributes' values are —
    /// all as the screen shows them, in the interface language where the SDE has it.</summary>
    private sealed record UnitNames(
        IReadOnlyDictionary<int, string> Units,
        IReadOnlyDictionary<int, string> Groups,
        IReadOnlyDictionary<int, string> Types,
        IReadOnlyDictionary<int, string> Attributes);

    private static string FormatAttrValue(double value, int? unitId, UnitNames names)
    {
        string With(double v, string? unit) =>
            string.IsNullOrWhiteSpace(unit) ? AttrNumber(v) : $"{AttrNumber(v)} {unit}";
        string Named(IReadOnlyDictionary<int, string> map) =>
            map.TryGetValue((int)value, out var name) ? name : AttrNumber(value);

        return unitId switch
        {
            null => AttrNumber(value),

            // The SDE's display name for this unit is already "s": the game shows it in seconds.
            UnitMilliseconds            => With(value / 1000, names.Units.GetValueOrDefault(UnitMilliseconds, "s")),
            UnitInverseAbsolutePercent  => With((1 - value) * 100, "%"),
            UnitModifierPercent         => With((value - 1) * 100, "%"),
            UnitInversedModifierPercent => With((1 - value) * 100, "%"),
            UnitAbsolutePercent         => With(value * 100, "%"),

            UnitGroupId     => Named(names.Groups),
            UnitTypeId      => Named(names.Types),
            UnitAttributeId => Named(names.Attributes),

            // Codes, whose SDE display name is a legend ("1=True 0=False"), not a unit.
            UnitBoolean   => value != 0 ? CommonText.Yes : CommonText.No,
            UnitSizeClass => value switch
            {
                1 => AssetsText.AttrSizeSmall, 2 => AssetsText.AttrSizeMedium,
                3 => AssetsText.AttrSizeLarge, 4 => AssetsText.AttrSizeExtraLarge,
                _ => AttrNumber(value),
            },
            UnitSex       => value switch
            {
                1 => AssetsText.AttrSexMale, 2 => AssetsText.AttrSexUnisex, 3 => AssetsText.AttrSexFemale,
                _ => AttrNumber(value),
            },

            UnitBonus    => value > 0 ? $"+{AttrNumber(value)}" : AttrNumber(value),
            UnitHours    => string.Format(AssetsText.AttrHours, AttrNumber(value)),
            UnitDatetime => DateTime.UnixEpoch.AddDays(value).ToString(CommonText.DateMonthDayYear),

            // The attribute's own name already says what the number is — "Implant Slot",
            // "Tech Level", "Required Thermodynamics Level" — so the number alone, not "Level 2".
            UnitSlot or UnitFittingSlots or UnitLevel => AttrNumber(value),

            _ => With(value, names.Units.GetValueOrDefault(unitId.Value)),
        };
    }

    /// <summary>A number as the attribute list writes one: millions and billions shortened, whole
    /// from a thousand up, and at most four decimals below that, with no trailing zeros.</summary>
    private static string AttrNumber(double v)
    {
        var size = Math.Abs(v);
        if (size >= 1_000_000_000) return $"{v / 1_000_000_000:N2}B";
        if (size >= 1_000_000)     return $"{v / 1_000_000:N2}M";
        if (size >= 1_000)         return v.ToString("N0");
        return v.ToString("#,##0.####");
    }
}
