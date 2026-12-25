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
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
            var r = Expires - DateTimeOffset.UtcNow;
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
            var r = Expires - DateTimeOffset.UtcNow;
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
    private readonly AppDbContext _db;

    /// <summary>A copy of the tool closed: its database connection goes.</summary>
    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }
    private readonly AppPreferencesService? _prefs;

    /// <summary>
    /// Used by loads that run alongside another one. The tab loads fire together and an
    /// EF context handles a single operation at a time, so anything sharing _db with
    /// LoadOrdersAsync would intermittently throw "a second operation was started on this
    /// context". A short-lived context of its own avoids the race entirely.
    /// </summary>
    private readonly IDbContextFactory<AppDbContext>? _dbFactory;
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex { get; }
    private const int SkillCategoryId = 16;

    // requiredSkillN / requiredSkillNLevel dogma attribute ID pairs (N = 1..6)
    private static readonly (int SkillAttr, int LevelAttr)[] SkillAttrPairs =
        [(182, 277), (183, 278), (184, 279), (1285, 1286), (1289, 1287), (1290, 1288)];

    // Categories worth surfacing on the "Required For" tab — mirrors what the EVE client
    // itself shows, excluding NPC wreck/entity/celestial noise that also carries these
    // dogma attributes in the SDE.
    private static readonly HashSet<int> RequiredForCategoryAllowlist =
        [6, 7, 8, 16, 18, 20, 22, 23, 32, 65, 66];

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
            // Own context: this runs concurrently with the tab's other loads.
            await using var owned = _dbFactory is null ? null : await _dbFactory.CreateDbContextAsync(ct);
            var db = owned ?? _db;

            var offers = await db.EsiLpStoreOffers.AsNoTracking()
                .Where(o => o.TypeId == typeId)
                .ToListAsync(ct);
            if (offers.Count == 0)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    LpOffers.Clear();
                    this.RaisePropertyChanged(nameof(HasLpOffers));
                });
                return;
            }

            var corpIds  = offers.Select(o => o.CorporationId).Distinct().ToList();
            var offerIds = offers.Select(o => o.OfferId).Distinct().ToList();

            // Both halves of the key. Offer ids repeat across corporations, so matching on
            // the id alone would attach another store's required items to this offer.
            var reqs = await db.EsiLpStoreOfferItems.AsNoTracking()
                .Where(i => offerIds.Contains(i.OfferId) && corpIds.Contains(i.CorporationId))
                .ToListAsync(ct);

            var corpNames = await db.SdeNpcCorporations.AsNoTracking()
                .Where(c => corpIds.Contains(c.CorporationId))
                .ToDictionaryAsync(c => c.CorporationId, c => c.Name, ct);

            var reqTypeIds = reqs.Select(i => i.TypeId).Distinct().ToList();
            var reqNames = reqTypeIds.Count == 0
                ? []
                : await db.SdeTypes.AsNoTracking()
                    .Where(t => reqTypeIds.Contains(t.TypeId))
                    .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

            // LP the logged-in characters actually hold with each corporation, so the list
            // can say whether an offer is reachable rather than only what it costs.
            var lpHeld = (await db.EsiLoyaltyPoints.AsNoTracking()
                    .Where(l => corpIds.Contains(l.CorporationId))
                    .ToListAsync(ct))
                .GroupBy(l => l.CorporationId)
                .ToDictionary(g => g.Key, g => g.Max(l => l.Points));

            // Prices for the ISK/LP estimate: the item itself and everything an offer also
            // consumes. Same asset-value configuration the corporation averages use, so a
            // row here and the tool's average are the same measurement.
            var settings  = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);
            var priceType = settings?.AssetValuePriceType ?? "Midpoint";
            var priceIds  = reqTypeIds.Append(typeId).Distinct().ToList();

            var market = new Dictionary<int, double>();
            if (settings?.AssetValueConfigId is { } cfg)
                foreach (var p in await db.MarketItemPrices.AsNoTracking()
                             .Where(p => p.ConfigId == cfg && priceIds.Contains(p.TypeId))
                             .Select(p => new { p.TypeId, p.BuyPrice, p.SellPrice, p.Midpoint })
                             .ToListAsync(ct))
                {
                    double v = priceType switch { "Buy" => p.BuyPrice, "Sell" => p.SellPrice, _ => p.Midpoint };
                    if (v > 0) market[p.TypeId] = v;
                }

            // Not used when Settings → Market says not to use contract prices in place of market ones.
            var contractRule = await ContractPricing.RuleAsync(db, ct);
            var contractPx = !contractRule.InPlaceOfMarket ? []
                : (await db.ContractPrices.AsNoTracking()
                    .Where(c => priceIds.Contains(c.TypeId)).ToListAsync(ct))
                .Select(cp => new { cp.TypeId, Price = ContractPricing.EffectivePrice(cp, contractRule) })
                .Where(x => x.Price is > 0m)
                .ToDictionary(x => x.TypeId, x => (double)x.Price!.Value);

            // Blueprint copies trade by contract, never on the market, so their price is in
            // ContractBpcPrices — per run, per ME. Lowest ME, since LP store blueprints are
            // unresearched. Without this every BPC offer showed no estimate at all.
            var bpcPx = (await db.ContractBpcPrices.AsNoTracking()
                    .Where(b => priceIds.Contains(b.TypeId)).ToListAsync(ct))
                .Select(b => new { b.TypeId, b.Me, Price = ContractPricing.EffectivePerRun(b, contractRule) })
                .Where(x => x.Price is > 0m)
                .GroupBy(x => x.TypeId)
                .ToDictionary(g => g.Key, g => (double)g.OrderBy(x => x.Me).First().Price!.Value);

            double? ValueOf(int id) =>
                market.TryGetValue(id, out var m) ? m
                : contractPx.TryGetValue(id, out var c) ? c
                : bpcPx.TryGetValue(id, out var b) ? b
                : null;

            var unitValue = ValueOf(typeId);

            var rows = offers
                .Select(o =>
                {
                    var mine = reqs
                        .Where(i => i.OfferId == o.OfferId && i.CorporationId == o.CorporationId)
                        .ToList();

                    // One unpriced required item makes the whole estimate wrong rather than
                    // approximate, so the row shows nothing instead.
                    double reqValue = 0;
                    bool   priced   = true;
                    foreach (var i in mine)
                    {
                        var v = ValueOf(i.TypeId);
                        if (v is null) { priced = false; break; }
                        reqValue += v.Value * i.Quantity;
                    }

                    return new LpOfferVm(
                        o.CorporationId,
                        SdeNames.NpcCorporation(o.CorporationId,
                            corpNames.GetValueOrDefault(o.CorporationId, string.Format(AssetsText.FallbackCorpName, o.CorporationId))),
                        o.Quantity, o.LpCost, o.IskCost, o.AkCost,
                        lpHeld.GetValueOrDefault(o.CorporationId),
                        mine.Select(i => $"{i.Quantity:N0} × {SdeNames.Type(i.TypeId, reqNames.GetValueOrDefault(i.TypeId, string.Format(AssetsText.FallbackTypeName, i.TypeId)))}")
                            .ToList(),
                        priced
                            ? LpValueService.IskPerLp(unitValue, o.IskCost, o.Quantity, o.LpCost, reqValue)
                            : null);
                })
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
            // Own context: this runs alongside the tab's other loads.
            await using var owned = _dbFactory is null ? null : await _dbFactory.CreateDbContextAsync(ct);
            var db = owned ?? _db;

            // ⚠️ Expiry is checked here rather than in the query: the contract table never
            // deletes a row, and a DateTimeOffset comparison is not one SQLite can be asked for.
            // So every outstanding row comes back, the ones past their expiry counting as past, and
            // the ones that ended otherwise only the newest — a contract id grows with time.
            var now = DateTimeOffset.UtcNow;
            var withItem = db.EsiContracts.AsNoTracking()
                .Where(c => c.Type == "item_exchange"
                         && db.EsiContractItems.Any(i => i.ContractId == c.ContractId && i.TypeId == typeId));
            var open  = await withItem.Where(c => c.Status == "outstanding").ToListAsync(ct);
            var ended = await withItem.Where(c => c.Status != "outstanding")
                .OrderByDescending(c => c.ContractId).Take(ContractHistoryCap + 1).ToListAsync(ct);
            var capped = ended.Count > ContractHistoryCap;
            if (capped) ended.RemoveAt(ended.Count - 1);

            var records = open.Concat(ended)
                // One listing per contract and side of the owner filter: the public row, and one of
                // the player's own copies — a character's and its corporation's are the same contract.
                .GroupBy(c => (c.ContractId, Public: c.OwnerType == "public"))
                .Select(g => g.First())
                .ToList();

            var ids   = records.Select(c => c.ContractId).ToList();
            var items = ids.Count == 0 ? [] : await db.EsiContractItems.AsNoTracking()
                .Where(i => ids.Contains(i.ContractId)).ToListAsync(ct);
            var byContract = items.GroupBy(i => i.ContractId).ToDictionary(g => g.Key, g => g.ToList());

            var typeIds   = items.Select(i => i.TypeId).Distinct().ToList();
            var typeNames = typeIds.Count == 0 ? [] : await db.SdeTypes.AsNoTracking()
                .Where(t => typeIds.Contains(t.TypeId)).ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);
            string Name(int id) => SdeNames.Type(id, typeNames.GetValueOrDefault(id, string.Format(AssetsText.FallbackTypeName, id)));

            // Where each contract is: an NPC station from the SDE, a structure from the name cache,
            // and the security and region of the system either sits in.
            var locIds     = records.Select(c => c.StartLocationId ?? 0).Where(id => id > 0).Distinct().ToList();
            var stationIds = locIds.Where(id => id < 100_000_000L).Select(id => (int)id).ToList();
            var stations   = stationIds.Count == 0 ? [] : await db.SdeStations.AsNoTracking()
                .Where(s => stationIds.Contains(s.StationId))
                .Select(s => new { s.StationId, s.Name, s.SolarSystemId })
                .ToDictionaryAsync(s => (long)s.StationId, ct);
            var structIds  = locIds.Where(id => id >= 100_000_000L).ToList();
            var structures = structIds.Count == 0 ? [] : await db.EsiStructureNames.AsNoTracking()
                .Where(s => structIds.Contains(s.StructureId))
                .Select(s => new { s.StructureId, s.Name, s.SolarSystemId })
                .ToDictionaryAsync(s => s.StructureId, ct);
            var systemIds = stations.Values.Select(s => s.SolarSystemId)
                .Concat(structures.Values.Select(s => s.SolarSystemId)).Where(id => id > 0).Distinct().ToList();
            var systems   = systemIds.Count == 0 ? [] : await db.SdeSolarSystems.AsNoTracking()
                .Where(s => systemIds.Contains(s.SolarSystemId))
                .Select(s => new { s.SolarSystemId, s.Security, s.RegionId })
                .ToDictionaryAsync(s => s.SolarSystemId, ct);
            var regionIds = records.Select(c => c.RegionId).Concat(systems.Values.Select(s => s.RegionId))
                .Where(id => id > 0).Distinct().ToList();
            var regions   = regionIds.Count == 0 ? [] : await db.SdeRegions.AsNoTracking()
                .Where(r => regionIds.Contains(r.RegionId)).ToDictionaryAsync(r => r.RegionId, r => r.Name, ct);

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
                string locName = "";
                int sysId = 0;
                bool isStation = false;
                if (stations.TryGetValue(loc, out var st)) { locName = SdeNames.Station(loc, st.Name); sysId = st.SolarSystemId; isStation = true; }
                else if (structures.TryGetValue(loc, out var sn)) { locName = sn.Name; sysId = sn.SolarSystemId; }
                else if (loc > 0) locName = loc < 100_000_000L ? string.Format(AssetsText.FallbackStationName, loc) : AssetsText.LocPlayerStructure;
                var sys      = systems.GetValueOrDefault(sysId);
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
                        IsStation    = isStation,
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

    private readonly MarketHistoryService? _historyService;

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
    private record DerivedRow(string Date, double? Market, double? Build, double? Contract, double? Reprocess,
                              double? Acquisition);
    private List<DerivedRow> _allDerivedRows = [];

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

    public ItemBrowserViewModel(AppDbContext db, MarketHistoryService? historyService = null,
                                IDbContextFactory<AppDbContext>? dbFactory = null,
                                AppPreferencesService? prefs = null)
    {
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

        _db             = db;
        _prefs          = prefs;
        _dbFactory      = dbFactory;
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

            var groups = await _db.SdeMarketGroups.AsNoTracking().ToListAsync(CancellationToken.None);

            // Everything published, market group or not. Search runs off this list, and
            // restricting it to items with a market group made a large class of real items
            // unfindable by name — faction and LP store blueprints, and anything else CCP
            // never put on the market. Those items open fine when reached by type id from
            // another tool, which is what made the gap look arbitrary.
            var allPublished = await _db.SdeTypes.AsNoTracking()
                .Where(t => t.Published)
                .Select(t => new TypeSummary(t.TypeId, t.Name, t.MarketGroupId))
                .ToListAsync(CancellationToken.None);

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
        if (_dbFactory is null) return;
        try { await ShowQuickbarAsync(await ItemQuickbar.LoadAsync(_dbFactory, CancellationToken.None)); }
        catch (Exception ex) { Status = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    /// <summary>One change, made to the quickbar as the database has it now; then shown.</summary>
    private async Task<bool> ChangeQuickbarAsync(Func<List<QuickbarEntry>, bool> change)
    {
        if (_dbFactory is null) return false;
        try
        {
            var (root, changed) = await ItemQuickbar.ChangeAsync(_dbFactory, change, CancellationToken.None);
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
        var ids = ItemQuickbar.TypeIds(root).Distinct().ToList();
        var english = new Dictionary<int, string>();
        if (ids.Count > 0 && _dbFactory is not null)
        {
            await using var db = await _dbFactory.CreateDbContextAsync(CancellationToken.None);
            english = await db.SdeTypes.AsNoTracking()
                .Where(t => ids.Contains(t.TypeId))
                .ToDictionaryAsync(t => t.TypeId, t => t.Name, CancellationToken.None);
        }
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
        var regions = await _db.PriceHistoryRegions
            .OrderBy(r => r.RegionName).ToListAsync(CancellationToken.None);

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
        if (_historyService is null || SelectedHistoryRegion is null || SelectedItem is null)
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
            var cutoff = DateTime.UtcNow.AddDays(-_selectedPeriod.Days).ToString("yyyy-MM-dd");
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
                Labeler        = v => FormatIsk(v),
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
            var rows = await Task.Run(() => FetchDerivedRows(typeId), ct);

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

    // Read snapshots on a background thread via an independent connection so this
    // never races the shared _db context (orders/history can be loading at the same time).
    private List<DerivedRow> FetchDerivedRows(int typeId)
    {
        var rows = new List<DerivedRow>();
        var connStr = _db.Database.GetDbConnection().ConnectionString;
        using var conn = AppDb.Connect();
        conn.Open();
        using var cmd = conn.Command("""
            SELECT "Date", "MarketValue", "BuildCost", "ContractPrice", "ReprocessValue", "AcquisitionCost"
            FROM "TypePriceSnapshots"
            WHERE "TypeId" = @typeId
            ORDER BY "Date"
            """);
        cmd.AddWithValue("@typeId", typeId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new DerivedRow(
                r.GetString(0),
                r.IsDBNull(1) ? null : r.GetDouble(1),
                r.IsDBNull(2) ? null : r.GetDouble(2),
                r.IsDBNull(3) ? null : r.GetDouble(3),
                r.IsDBNull(4) ? null : r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetDouble(5)));
        }
        return rows;
    }

    private void ApplyDerivedPeriodFilter()
    {
        IEnumerable<DerivedRow> source = _allDerivedRows;
        if (_selectedDerivedPeriod.Days > 0)
        {
            var cutoff = DateTime.UtcNow.AddDays(-_selectedDerivedPeriod.Days).ToString("yyyy-MM-dd");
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

    private void BuildDerivedChart(List<DerivedRow> rows)
    {
        if (rows.Count == 0)
        {
            DerivedSeries = [];
            DerivedXAxes  = [];
            DerivedYAxes  = [];
            return;
        }

        static DateTimePoint ToPoint(DerivedRow r, double? v)
        {
            if (!DateTime.TryParse(r.Date, out var dt)) dt = DateTime.MinValue;
            return new DateTimePoint(dt, v);   // null value → gap in the line
        }

        var marketPts   = rows.Select(r => ToPoint(r, r.Market)).ToList();
        var buildPts    = rows.Select(r => ToPoint(r, r.Build)).ToList();
        var contractPts  = rows.Select(r => ToPoint(r, r.Contract)).ToList();
        var reprocessPts = rows.Select(r => ToPoint(r, r.Reprocess)).ToList();
        var acquirePts   = rows.Select(r => ToPoint(r, r.Acquisition)).ToList();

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
                Labeler         = v => FormatIsk(v),
            }
        ];
    }

    private static string FormatIsk(double v) => v switch
    {
        >= 1_000_000_000 => $"{v / 1_000_000_000:N1}B",
        >= 1_000_000     => $"{v / 1_000_000:N1}M",
        >= 1_000         => $"{v / 1_000:N1}K",
        _                => $"{v:N0}",
    };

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

            // Its own connection: the item clicked before this one can still be finishing a query, and
            // two at once on one context failed this item's load and left its page empty.
            await using var owned = _dbFactory is null ? null : await _dbFactory.CreateDbContextAsync(ct);
            var db = owned ?? _db;

            var type = await db.SdeTypes.AsNoTracking()
                .FirstOrDefaultAsync(t => t.TypeId == typeId, ct);
            if (type == null || ct.IsCancellationRequested) return;

            var groupPath = type.MarketGroupId.HasValue
                ? BuildGroupPath(type.MarketGroupId.Value) : "";

            // Type stats (always shown)
            var typeStats = BuildTypeStats(type);

            // Dogma attributes (optional)
            var dogmaAttrs = await LoadDogmaAttrsAsync(db, typeId, ct);

            // Industry
            var (producedBy, usedIn, reprocessedFrom, reprocessedTo) = await LoadIndustryAsync(db, typeId, ct);
            var blueprintDetail       = await LoadBlueprintDetailAsync(db, typeId, ct);

            // Requirements (skills needed to use/build this item — any item can have these)
            var requirements = await LoadRequirementsAsync(db, typeId, ct);

            // Required For (only meaningful when this item is itself a skill)
            var isSkill = await db.SdeGroups.AsNoTracking()
                .Where(g => g.GroupId == type.GroupId)
                .Select(g => g.CategoryId)
                .FirstOrDefaultAsync(ct) == SkillCategoryId;
            var requiredForByLevel = isSkill
                ? await LoadRequiredForAsync(db, typeId, ct)
                : new Dictionary<int, List<RequiredForGroupVm>>();

            // Market value (uses the configured asset-value config + price type)
            var defaults = await db.MarketDefaultSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == 1, ct);
            string marketValueText  = "";
            string marketValueLabel = AssetsText.MarketValueLabel;
            if (defaults?.AssetValueConfigId is int configId)
            {
                var price = await db.MarketItemPrices.AsNoTracking()
                    .FirstOrDefaultAsync(p => p.ConfigId == configId && p.TypeId == typeId, ct);
                if (price != null)
                {
                    double raw = defaults.AssetValuePriceType switch
                    {
                        MarketPriceType.Buy  => price.BuyPrice,
                        MarketPriceType.Sell => price.SellPrice,
                        _                    => price.Midpoint,
                    };
                    if (raw > 0)
                    {
                        marketValueText  = FormatIsk(raw);
                        marketValueLabel = string.Format(AssetsText.MarketValueWithPriceType, MarketPriceType.Label(defaults.AssetValuePriceType));
                    }
                }
            }

            // Build cost
            var buildCost = await db.BuildCosts.AsNoTracking()
                .FirstOrDefaultAsync(b => b.TypeId == typeId, ct);
            string buildCostText = buildCost is { TotalCost: > 0 }
                ? FormatIsk((double)buildCost.TotalCost)
                : "";
            bool hasBuildCost = buildCost != null;

            // A blueprint copy is costed per RUN, at what inventing one costs: that is what the
            // build costs charge a T2 job for its copy. It has no row of its own in BuildCosts.
            if (buildCost is null && blueprintDetail is not null && _dbFactory is not null)
            {
                var copy = await new ProductionCalculatorService(_dbFactory).CopyRunPricesAsync([typeId], ct);
                if (copy.TryGetValue(typeId, out var run) && run.Build is > 0m)
                {
                    buildCostText = string.Format(AssetsText.IskPerRun, FormatIsk((double)run.Build.Value));
                    hasBuildCost  = true;
                }
            }

            // Reprocessing value
            var reprVal = await db.ReprocessingItemValues.AsNoTracking()
                .FirstOrDefaultAsync(v => v.TypeId == typeId, ct);
            string reprValueText = reprVal is { Value: > 0 }
                ? FormatIsk(reprVal.Value)
                : "";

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
                IsSkill          = isSkill,
                RequiredForByLevel = requiredForByLevel.ToDictionary(
                    kv => kv.Key, kv => (IReadOnlyList<RequiredForGroupVm>)kv.Value),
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
        var rows = await _db.MarketPricingConfigs.AsNoTracking()
            .Where(c => (c.Method == MarketMethod.EsiRegion || c.Method == MarketMethod.PlayerStructure)
                        && c.IsEnabled)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.LocationName, c.Method, c.LocationId })
            .ToListAsync(CancellationToken.None);

        // Each source named as Settings names it: a region or station left as picked in the
        // interface language. Own context: this runs alongside the tab loads.
        Dictionary<long, string> places;
        await using (var owned = _dbFactory is null ? null : await _dbFactory.CreateDbContextAsync(CancellationToken.None))
            places = await MarketSourceNames.PlacesAsync(owned ?? _db, rows.Select(c => c.LocationId), CancellationToken.None);
        var configs = rows.Select(c => new MarketConfigOption
        {
            Id           = c.Id,
            LocationName = c.LocationName,
            Method       = c.Method,
            DisplayName  = MarketSourceNames.Shown(c.LocationId, c.LocationName, places.GetValueOrDefault(c.LocationId)),
        }).ToList();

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
            // Own context: the next item's load can start while this one is still
            // running, and two operations at once on one context failed that item's load.
            await using var owned = _dbFactory is null ? null : await _dbFactory.CreateDbContextAsync(ct);
            var db = owned ?? _db;

            List<MarketRawOrder> orders;
            if (config.Id == AllSourcesId)
            {
                // Every configured source at once. Sources can overlap — a public structure
                // pulled on its own also appears in its region's orders — so the same order
                // can arrive twice and is collapsed by id. No overlap exists in the current
                // configuration, but it costs one grouping to not depend on that.
                var configIds = MarketConfigs.Where(c => c.Id != AllSourcesId).Select(c => c.Id).ToList();
                orders = await db.MarketRawOrders.AsNoTracking()
                    .Where(o => configIds.Contains(o.ConfigId) && o.TypeId == item.TypeId)
                    .ToListAsync(ct);
                orders = orders.GroupBy(o => o.OrderId).Select(g => g.First()).ToList();
            }
            else
            {
                orders = await db.MarketRawOrders.AsNoTracking()
                    .Where(o => o.ConfigId == config.Id && o.TypeId == item.TypeId)
                    .ToListAsync(ct);
            }

            if (ct.IsCancellationRequested) return;

            // Resolve NPC station names from SDE (structure IDs ≥ 1T are handled by name below)
            var stationIds = orders
                .Select(o => o.LocationId)
                .Where(id => id < 1_000_000_000_000L)
                .Select(id => (int)id)
                .Distinct().ToList();

            var stations = stationIds.Count > 0
                ? await db.SdeStations.AsNoTracking()
                    .Where(s => stationIds.Contains(s.StationId))
                    .Select(s => new { s.StationId, s.Name, s.Security })
                    .ToListAsync(ct)
                : [];

            var stationNames = stations.ToDictionary(s => (long)s.StationId, s => s.Name);
            var stationSec   = stations.ToDictionary(s => (long)s.StationId, s => s.Security);

            // Structures resolve from the name cache the app already fills. Falling back to the
            // config's own name only works when the source *is* that structure — a region source
            // returns orders from every public structure in it, and labelling them all
            // "Player Structure" hides which one each order is actually in.
            var structureIds = orders
                .Select(o => o.LocationId)
                .Where(id => id >= 1_000_000_000_000L)
                .Distinct().ToList();

            var structures = structureIds.Count > 0
                ? await db.EsiStructureNames.AsNoTracking()
                    .Where(s => structureIds.Contains(s.StructureId))
                    .Select(s => new { s.StructureId, s.Name, s.SolarSystemId, s.Status })
                    .ToListAsync(ct)
                : [];

            var structureNames = structures
                .Where(s => !string.IsNullOrWhiteSpace(s.Name))
                .ToDictionary(s => s.StructureId, s => s.Name);

            // A structure we have no docking rights to (403) cannot be named — ESI only tells
            // you what a structure is called if you can dock there. That is permanent, not a
            // gap waiting to fill, so say so rather than leaving a generic label that reads
            // like a bug.
            var structureStatus = structures.ToDictionary(s => s.StructureId, s => s.Status);

            // A structure carries no security of its own — it belongs to the system the
            // structure is anchored in, with the order's own system id as the fallback.
            var structureSystemOf = structures
                .Where(s => s.SolarSystemId > 0)
                .ToDictionary(s => s.StructureId, s => s.SolarSystemId);

            var structureSystems = orders
                .Where(o => o.LocationId >= 1_000_000_000_000L)
                .Select(o => structureSystemOf.TryGetValue(o.LocationId, out var sid) ? sid : o.SystemId)
                .Where(id => id > 0)
                .Distinct().ToList();

            var systems = structureSystems.Count > 0
                ? await db.SdeSolarSystems.AsNoTracking()
                    .Where(s => structureSystems.Contains(s.SolarSystemId))
                    .Select(s => new { s.SolarSystemId, s.Name, s.Security })
                    .ToListAsync(ct)
                : [];

            var systemSec   = systems.ToDictionary(s => s.SolarSystemId, s => s.Security);
            var systemNames = systems.ToDictionary(s => s.SolarSystemId, s => s.Name);

            if (ct.IsCancellationRequested) return;

            double? GetSecurity(MarketRawOrder o)
            {
                if (stationSec.TryGetValue(o.LocationId, out var ss)) return ss;
                var sysId = structureSystemOf.TryGetValue(o.LocationId, out var sid) ? sid : o.SystemId;
                return systemSec.TryGetValue(sysId, out var sy) ? sy : null;
            }

            string configStructureName = config.Method == MarketMethod.PlayerStructure
                ? config.LocationName : "";

            // Falls through name → the config's own name (only right when the source *is* that
            // structure) → a label naming the system and saying why there is no name.
            string UnnamedStructure(long locId, int sysId)
            {
                if (configStructureName.Length > 0) return configStructureName;

                var reason = structureStatus.TryGetValue(locId, out var st)
                    ? (StructureStatus)st switch
                    {
                        StructureStatus.NoAccess => AssetsText.LocPrivateStructure,
                        StructureStatus.NotFound => AssetsText.LocUnanchoredStructure,
                        _                        => AssetsText.LocPlayerStructure,
                    }
                    : AssetsText.LocPlayerStructure;

                return systemNames.TryGetValue(sysId, out var sysName) && sysName.Length > 0
                    ? $"{SdeNames.SolarSystem(sysId, sysName)} - {reason}"
                    : reason;
            }

            // An NPC station in the interface language (the grid only shows it); a structure as named.
            string GetLocation(MarketRawOrder o)
            {
                if (stationNames.TryGetValue(o.LocationId, out var n)) return SdeNames.Station(o.LocationId, n);
                if (structureNames.TryGetValue(o.LocationId, out var sn)) return sn;
                if (o.LocationId < 1_000_000_000_000L) return string.Format(AssetsText.FallbackStationName, o.LocationId);

                var sysId = structureSystemOf.TryGetValue(o.LocationId, out var sid) ? sid : o.SystemId;
                return UnnamedStructure(o.LocationId, sysId);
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
                        IsStation    = stationNames.ContainsKey(o.LocationId),
                        Security     = GetSecurity(o),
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
                        IsStation    = stationNames.ContainsKey(o.LocationId),
                        Security     = GetSecurity(o),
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

    private Dictionary<int, string>? _categoryNames;

    private async Task<Dictionary<int, string>> GetCategoryNamesAsync(AppDbContext db, CancellationToken ct)
    {
        if (_categoryNames != null) return _categoryNames;
        try
        {
            _categoryNames = await db.SdeDogmaAttributeCategories.AsNoTracking()
                .ToDictionaryAsync(c => c.CategoryId, c => c.Name, ct);
        }
        catch (OperationCanceledException) { throw; }   // only this item left: the next one reads them
        catch { _categoryNames = []; }
        return _categoryNames;
    }

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex CamelSplit { get; }

    private static string PrettyName(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        var s = CamelSplit.Replace(name, " ");
        return char.ToUpper(s[0]) + s[1..];
    }

    private async Task<IReadOnlyList<AttrGroupVm>> LoadDogmaAttrsAsync(AppDbContext db, int typeId, CancellationToken ct)
    {
        var raw = await db.SdeTypeDogmaAttributes.AsNoTracking()
            .Where(a => a.TypeId == typeId)
            .Join(db.SdeDogmaAttributes, a => a.AttributeId, d => d.AttributeId,
                  (a, d) => new { d.AttributeId, d.Name, d.DisplayName, d.CategoryId, d.UnitId, d.Published, a.Value })
            .Where(a => a.Published)
            .ToListAsync(ct);

        var categories = await GetCategoryNamesAsync(db, ct);
        var units      = await GetUnitNamesAsync(db, [.. raw.Select(a => (a.UnitId, a.Value))], ct);

        return raw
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
                var catName = g.Key.HasValue && categories.TryGetValue(g.Key.Value, out var n)
                    ? SdeNames.Get(SdeNameKind.DogmaAttributeCategory, g.Key.Value, n) : "";
                var attrs = g.OrderBy(x => x.Attr.Name, StringComparer.CurrentCulture).Select(x => x.Attr).ToList();
                return new AttrGroupVm(catName, attrs);
            })
            .ToList();
    }

    /// <summary>
    /// The three ways this item meets industry: what makes it, what it goes into, and what it
    /// falls out of when something else is reprocessed.
    ///
    /// <para>⚠️ Bulk queries, one per relationship, joined in memory. This ran a name lookup and a
    /// product lookup PER blueprint, which was survivable only because the lists were capped at
    /// ten and thirty. Tritanium is an input to 1,689 blueprints; uncapped, the old shape would
    /// have been three and a half thousand round trips to draw one tab.</para>
    ///
    /// <para>⚠️ And the caps are gone, which is the point. "… and 23 more blueprints" is the
    /// answer to a question nobody asked — the list is there to be searched and read, and a
    /// truncation hides exactly the entry somebody scrolled down for.</para>
    /// </summary>
    private async Task<(IReadOnlyList<BlueprintVm>, IReadOnlyList<MaterialUseVm>,
                        IReadOnlyList<ReprocessSourceVm>, IReadOnlyList<ReprocessOutputVm>)>
        LoadIndustryAsync(AppDbContext db, int typeId, CancellationToken ct)
    {
        // ── Blueprints and formulas that produce this item ────────────────────
        //
        // ⚠️ Reactions count. A reaction formula is a blueprint with its own activity, and this
        // tab asked only about manufacturing — so every one of the 120 reaction products said
        // nothing about what makes it, and a moon material used only in reactions said nothing
        // about what it goes into. The rest of the app has always paired the two activities;
        // this is the one place that did not.
        var bpIds = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.ProductTypeId == typeId
                     && (p.Activity == "manufacturing" || p.Activity == "reaction"))
            .Select(p => p.TypeId)
            .Distinct()
            .ToListAsync(ct);

        var bpNames = await db.SdeTypes.AsNoTracking()
            .Where(t => bpIds.Contains(t.TypeId))
            .Select(t => new { t.TypeId, t.Name })
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

        var matsByBp = (await db.SdeBlueprintMaterials.AsNoTracking()
                .Where(m => bpIds.Contains(m.TypeId)
                         && (m.Activity == "manufacturing" || m.Activity == "reaction"))
                .Join(db.SdeTypes, m => m.MaterialTypeId, t => t.TypeId,
                      (m, t) => new { m.TypeId, t.Name, m.MaterialTypeId, m.Quantity })
                .ToListAsync(ct))
            .GroupBy(x => x.TypeId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<BlueprintMatVm>)[.. g
                        .Select(x => new BlueprintMatVm(SdeNames.Type(x.MaterialTypeId, x.Name), x.MaterialTypeId, x.Quantity))
                        .OrderBy(m => m.MaterialName, StringComparer.CurrentCulture)]);

        var producedBy = bpIds
            .Select(id => new BlueprintVm(
                SdeNames.Type(id, bpNames.GetValueOrDefault(id, string.Format(AssetsText.FallbackBlueprintName, id))), id,
                matsByBp.GetValueOrDefault(id, [])))
            .OrderBy(b => b.BlueprintName, StringComparer.CurrentCulture)
            .ToList();

        // ── Blueprints this item is an input to ───────────────────────────────
        var usedInIds = await db.SdeBlueprintMaterials.AsNoTracking()
            .Where(m => m.MaterialTypeId == typeId
                     && (m.Activity == "manufacturing" || m.Activity == "reaction"))
            .Select(m => m.TypeId)
            .Distinct()
            .ToListAsync(ct);

        var usedInNames = await db.SdeTypes.AsNoTracking()
            .Where(t => usedInIds.Contains(t.TypeId))
            .Select(t => new { t.TypeId, t.Name })
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);

        var productOf = (await db.SdeBlueprintProducts.AsNoTracking()
                .Where(p => usedInIds.Contains(p.TypeId)
                         && (p.Activity == "manufacturing" || p.Activity == "reaction"))
                .Join(db.SdeTypes, p => p.ProductTypeId, t => t.TypeId,
                      (p, t) => new { p.TypeId, p.ProductTypeId, t.Name })
                .ToListAsync(ct))
            .GroupBy(x => x.TypeId)
            .ToDictionary(g => g.Key, g => g.Select(x => SdeNames.Type(x.ProductTypeId, x.Name)).First());

        var usedIn = usedInIds
            .Select(id => new MaterialUseVm(
                SdeNames.Type(id, usedInNames.GetValueOrDefault(id, string.Format(AssetsText.FallbackBlueprintName, id))), id,
                productOf.GetValueOrDefault(id, "")))
            .OrderBy(u => u.BlueprintName, StringComparer.CurrentCulture)
            .ToList();

        // ── Reprocessing, both directions ─────────────────────────────────────
        //
        // ⚠️ The tab said nothing about this at all, and for a great many items it is the ONLY way
        // they are produced: nothing on Helium Isotopes told you they come out of Clear Icicle.
        // SdeTypeMaterials is the yield table and reads both ways — rows keyed on this type are
        // what it becomes, rows naming it as the material are what it comes from.

        var sourceRows = await db.SdeTypeMaterials.AsNoTracking()
            .Where(m => m.MaterialTypeId == typeId)
            .Join(db.SdeTypes, m => m.TypeId, t => t.TypeId,
                  (m, t) => new { t.Name, SourceTypeId = m.TypeId, t.GroupId, t.PortionSize, m.Quantity })
            .ToListAsync(ct);

        // ⚠️ Each source is judged against its OWN ceiling. A list mixing Clear Icicle with Helium
        // Fuel Block is a list mixing 90.6% ore with 55% scrapmetal, and one rate across both
        // would be wrong for half the rows.
        var sourceGroupIds = sourceRows.Select(x => x.GroupId).Distinct().ToList();
        var sourceCats = await db.SdeGroups.AsNoTracking()
            .Where(g => sourceGroupIds.Contains(g.GroupId))
            .Select(g => new { g.GroupId, g.CategoryId })
            .ToDictionaryAsync(g => g.GroupId, g => g.CategoryId, ct);

        var reprocessedFrom = sourceRows
            .Select(x => new ReprocessSourceVm(
                SdeNames.Type(x.SourceTypeId, x.Name), x.SourceTypeId, x.PortionSize, x.Quantity,
                RefineYield.For(x.GroupId, sourceCats.GetValueOrDefault(x.GroupId)),
                sourceCats.GetValueOrDefault(x.GroupId) == RefineYield.AsteroidCategoryId))
            .OrderByDescending(x => x.Yield)
            .ThenBy(x => x.SourceName, StringComparer.CurrentCulture)
            .ToList();

        // What this item itself yields. One rate for the whole section, because it is one item
        // going in — the caption says which and why.
        var own = await db.SdeTypes.AsNoTracking()
            .Where(t => t.TypeId == typeId)
            .Join(db.SdeGroups, t => t.GroupId, g => g.GroupId, (t, g) => new { t.GroupId, g.CategoryId })
            .FirstOrDefaultAsync(ct);

        var ownRate = RefineYield.For(own?.GroupId ?? 0, own?.CategoryId ?? 0);

        var reprocessedTo = (await db.SdeTypeMaterials.AsNoTracking()
                .Where(m => m.TypeId == typeId)
                .Join(db.SdeTypes, m => m.MaterialTypeId, t => t.TypeId,
                      (m, t) => new { t.Name, OutputTypeId = m.MaterialTypeId, m.Quantity })
                .ToListAsync(ct))
            .Select(x => new ReprocessOutputVm(SdeNames.Type(x.OutputTypeId, x.Name), x.OutputTypeId, x.Quantity, ownRate))
            .OrderByDescending(x => x.Yield)
            .ThenBy(x => x.OutputName, StringComparer.CurrentCulture)
            .ToList();

        return (producedBy, usedIn, reprocessedFrom, reprocessedTo);
    }

    private async Task<BlueprintDetailVm?> LoadBlueprintDetailAsync(AppDbContext db, int typeId, CancellationToken ct)
    {
        var bp = await db.SdeBlueprints.AsNoTracking()
            .FirstOrDefaultAsync(b => b.TypeId == typeId, ct);
        if (bp is null) return null;

        // Three bulk queries — one per data type — then split by activity in memory
        var allProducts = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.TypeId == typeId)
            .Join(db.SdeTypes, p => p.ProductTypeId, t => t.TypeId,
                  (p, t) => new { p.Activity, t.Name, p.ProductTypeId, p.Quantity, p.Probability })
            .ToListAsync(ct);

        var allMaterials = await db.SdeBlueprintMaterials.AsNoTracking()
            .Where(m => m.TypeId == typeId)
            .Join(db.SdeTypes, m => m.MaterialTypeId, t => t.TypeId,
                  (m, t) => new { m.Activity, t.Name, m.MaterialTypeId, m.Quantity })
            .ToListAsync(ct);

        var allSkills = await db.SdeBlueprintSkills.AsNoTracking()
            .Where(s => s.TypeId == typeId)
            .Join(db.SdeTypes, s => s.SkillTypeId, t => t.TypeId,
                  (s, t) => new { s.Activity, t.Name, s.SkillTypeId, s.Level })
            .ToListAsync(ct);

        var activityOrder = new[] { "manufacturing", "reaction", "invention", "copying", "research_material", "research_time" };
        var activities = new List<BpActivityVm>();

        // Each list by the name shown.
        foreach (var key in activityOrder)
        {
            var prods = allProducts.Where(p => p.Activity == key)
                // Invention makes a copy of the T2 print: "(Copy)", as everywhere a print is named.
                .Select(p => new BpProductVm(PrintLabel.Name(p.ProductTypeId, p.Name, key == "invention" ? PrintKind.Copy : PrintKind.None),
                                             p.ProductTypeId, p.Quantity, p.Probability))
                .OrderBy(p => p.ProductName, StringComparer.CurrentCulture)
                .ToList();
            var mats = allMaterials.Where(m => m.Activity == key)
                .Select(m => new BlueprintMatVm(SdeNames.Type(m.MaterialTypeId, m.Name), m.MaterialTypeId, m.Quantity))
                .OrderBy(m => m.MaterialName, StringComparer.CurrentCulture)
                .ToList();
            var skills = allSkills.Where(s => s.Activity == key)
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

    // Skills required to use/build this item, read from the requiredSkillN / requiredSkillNLevel
    // dogma attribute pairs (works for ships, modules, other skills — anything can have these).
    private async Task<IReadOnlyList<BpSkillVm>> LoadRequirementsAsync(AppDbContext db, int typeId, CancellationToken ct)
    {
        var attrs = await db.SdeTypeDogmaAttributes.AsNoTracking()
            .Where(a => a.TypeId == typeId)
            .ToDictionaryAsync(a => a.AttributeId, a => a.Value, ct);

        var results = new List<BpSkillVm>();
        foreach (var (skillAttr, levelAttr) in SkillAttrPairs)
        {
            if (!attrs.TryGetValue(skillAttr, out var skillIdVal)) continue;
            var skillTypeId = (int)skillIdVal;
            var level = attrs.TryGetValue(levelAttr, out var lv) ? (int)lv : 1;

            var skillName = await db.SdeTypes.AsNoTracking()
                .Where(t => t.TypeId == skillTypeId)
                .Select(t => t.Name)
                .FirstOrDefaultAsync(ct) ?? string.Format(AssetsText.FallbackSkillName, skillTypeId);

            results.Add(new BpSkillVm(SdeNames.Type(skillTypeId, skillName), skillTypeId, level));
        }
        return results;
    }

    // Reverse lookup: what items require this skill, grouped by category, keyed by the
    // level at which they require it (I-V) so the view can filter to one level at a time.
    private async Task<Dictionary<int, List<RequiredForGroupVm>>> LoadRequiredForAsync(AppDbContext db, int skillTypeId, CancellationToken ct)
    {
        var byLevel = new Dictionary<int, List<(string CategoryName, string ItemName, int ItemTypeId)>>();

        foreach (var (skillAttr, levelAttr) in SkillAttrPairs)
        {
            var skillRows = db.SdeTypeDogmaAttributes.AsNoTracking()
                .Where(a => a.AttributeId == skillAttr && (int)a.Value == skillTypeId);
            var levelRows = db.SdeTypeDogmaAttributes.AsNoTracking()
                .Where(a => a.AttributeId == levelAttr);

            var rows = await skillRows
                .Join(levelRows, s => s.TypeId, l => l.TypeId, (s, l) => new { s.TypeId, Level = (int)l.Value })
                .Join(db.SdeTypes.AsNoTracking().Where(t => t.Published), x => x.TypeId, t => t.TypeId,
                      (x, t) => new { x.TypeId, x.Level, TypeName = t.Name, t.GroupId })
                .Join(db.SdeGroups.AsNoTracking(), x => x.GroupId, g => g.GroupId,
                      (x, g) => new { x.TypeId, x.Level, x.TypeName, g.CategoryId })
                .Where(x => RequiredForCategoryAllowlist.Contains(x.CategoryId))
                .Join(db.SdeCategories.AsNoTracking(), x => x.CategoryId, c => c.CategoryId,
                      (x, c) => new { x.TypeId, x.Level, x.TypeName, x.CategoryId, CategoryName = c.Name })
                .ToListAsync(ct);

            // Names as shown: the group headings and the items under them.
            foreach (var r in rows)
            {
                if (!byLevel.TryGetValue(r.Level, out var list))
                    byLevel[r.Level] = list = [];
                list.Add((SdeNames.Category(r.CategoryId, r.CategoryName), SdeNames.Type(r.TypeId, r.TypeName), r.TypeId));
            }
        }

        // ── Blueprints that need this skill to run ────────────────────────────
        //
        // ⚠️ A second source, not a wider allowlist. The loop above reads dogma attributes, which
        // say "this skill is needed to USE the item" — which is why Industry listed only other
        // skills: nothing is fitted or flown with Industry, it is spent at a job. Those
        // requirements live in SdeBlueprintSkills, keyed by blueprint and activity, and no
        // category filter reaches them.
        //
        // Grouped by activity rather than folded in with the categories above, because
        // "Manufacturing" and "Ship" answer different questions about the same skill.
        var bpRows = await db.SdeBlueprintSkills.AsNoTracking()
            .Where(s => s.SkillTypeId == skillTypeId)
            .Join(db.SdeTypes.AsNoTracking().Where(t => t.Published), s => s.TypeId, t => t.TypeId,
                  (s, t) => new { s.Level, s.Activity, TypeName = t.Name, t.TypeId })
            .ToListAsync(ct);

        foreach (var r in bpRows)
        {
            if (!byLevel.TryGetValue(r.Level, out var bpList))
                byLevel[r.Level] = bpList = [];
            bpList.Add((ActivityGroupName(r.Activity), SdeNames.Type(r.TypeId, r.TypeName), r.TypeId));
        }

        return byLevel.ToDictionary(
            kv => kv.Key,
            kv => kv.Value
                // ⚠️ Distinct first. One blueprint can name the same skill at the same level on
                // more than one activity — manufacturing and copying both wanting Industry I —
                // and those rows land in one group looking like a duplicated entry.
                .Distinct()
                .GroupBy(i => i.CategoryName)
                .OrderBy(g => g.Key, StringComparer.CurrentCulture)
                .Select(g => new RequiredForGroupVm(g.Key,
                    g.OrderBy(i => i.ItemName, StringComparer.CurrentCulture)
                     .Select(i => new RequiredForItemVm(i.ItemName, i.ItemTypeId, kv.Key))
                     .ToList()))
                .ToList());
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
    private const int UnitGroupId                 = 115;
    private const int UnitTypeId                  = 116;
    private const int UnitSizeClass               = 117;
    private const int UnitAttributeId             = 119;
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

    private Dictionary<int, string>? _unitDisplayNames;

    /// <summary>
    /// The unit display names (read once), and the names of the groups, types and attributes that
    /// these attributes' values point at — one query each, for this item's values only.
    /// </summary>
    private async Task<UnitNames> GetUnitNamesAsync(
        AppDbContext db, IReadOnlyCollection<(int? UnitId, double Value)> attrs, CancellationToken ct)
    {
        if (_unitDisplayNames is null)
        {
            try
            {
                // In the interface language: the game's own unit names ("米", not "m", in Chinese).
                // Read after LoadItemAsync has waited for the names, and kept for the run.
                _unitDisplayNames = (await db.SdeDogmaUnits.AsNoTracking()
                        .Select(u => new { u.UnitId, u.DisplayName })
                        .ToListAsync(ct))
                    .ToDictionary(u => u.UnitId, u => SdeNames.DogmaUnit(u.UnitId, u.DisplayName));
            }
            catch (OperationCanceledException) { throw; }
            catch { _unitDisplayNames = []; }
        }

        List<int> ValuesOf(int unit) =>
            [.. attrs.Where(a => a.UnitId == unit).Select(a => (int)a.Value).Distinct()];
        var groupIds = ValuesOf(UnitGroupId);
        var typeIds  = ValuesOf(UnitTypeId);
        var attrIds  = ValuesOf(UnitAttributeId);

        var groups = groupIds.Count == 0 ? [] : (await db.SdeGroups.AsNoTracking()
                .Where(g => groupIds.Contains(g.GroupId))
                .Select(g => new { g.GroupId, g.Name })
                .ToListAsync(ct))
            .ToDictionary(g => g.GroupId, g => SdeNames.Group(g.GroupId, g.Name));
        var types = typeIds.Count == 0 ? [] : (await db.SdeTypes.AsNoTracking()
                .Where(t => typeIds.Contains(t.TypeId))
                .Select(t => new { t.TypeId, t.Name })
                .ToListAsync(ct))
            .ToDictionary(t => t.TypeId, t => SdeNames.Type(t.TypeId, t.Name));
        var attributes = attrIds.Count == 0 ? [] : (await db.SdeDogmaAttributes.AsNoTracking()
                .Where(d => attrIds.Contains(d.AttributeId))
                .Select(d => new { d.AttributeId, d.Name, d.DisplayName })
                .ToListAsync(ct))
            .ToDictionary(d => d.AttributeId, d => SdeNames.DogmaAttribute(d.AttributeId,
                d.DisplayName.Length > 0 ? d.DisplayName : PrettyName(d.Name)));

        return new UnitNames(_unitDisplayNames, groups, types, attributes);
    }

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
