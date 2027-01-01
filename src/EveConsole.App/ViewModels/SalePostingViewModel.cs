using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Media;
using EveConsole.Api;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

internal static class SalePostColors
{
    public static readonly IBrush Green   = new SolidColorBrush(Color.Parse("#4a9a5a"));
    public static readonly IBrush Red     = new SolidColorBrush(Color.Parse("#c85a5a"));
    public static readonly IBrush Neutral = new SolidColorBrush(Color.Parse("#888899"));
}

// ── Posting row (top level) ─────────────────────────────────────────────────────
public class SalePostingRow : ReactiveObject
{
    public bool IsPosting  => true;
    public bool IsSection  => false;
    public bool IsItem     => false;
    public bool IsLocation => false;

    // Warm/amber tint so posting rows stand out from sections (blue) and items (near-black).
    public IBrush RowBackground => Palette.AccentSurface;   // the posting header band

    public SalePosting Model { get; private set; }
    public int PostingId => Model.Id;
    public List<SalePostingSectionRow> Sections { get; set; } = [];

    /// <summary>The places it lists whatever is found in, after its sections.</summary>
    public List<SalePostingLocationRow> Locations { get; set; } = [];

    private string _postingName = "";
    public string PostingName { get => _postingName; private set => this.RaiseAndSetIfChanged(ref _postingName, value); }

    private string _scopeDisplay = "";
    public string ScopeDisplay { get => _scopeDisplay; private set => this.RaiseAndSetIfChanged(ref _scopeDisplay, value); }

    // ── The scope's location, as a link ───────────────────────────────────────
    //
    // ScopeDisplay reads "Jita IV - Moon 4 · Station". The name half points somewhere, the scope
    // word does not, so the view renders the two separately and only the name links. Same split
    // as the Inventory Levels group line.
    private string _locationName = "";
    private string _scope        = "Everywhere";
    private long?  _locationId;

    public string LocationName    => _locationName;

    /// <summary>The scope's place as the screen names it — a region, system or NPC station in the
    /// interface language. ⚠️ Display only: the posting keeps the English.</summary>
    public string LocationDisplay => InvLevelService.ScopePlaceName(_scope, _locationId, _locationName);
    public string ScopeSuffix     => _scope == "Everywhere" ? "" : $" · {ScopeLabel(_scope)}";

    // The scope is saved by its English key; this is the word shown for it.
    private static string ScopeLabel(string scope) => scope switch
    {
        "Station" => SalesText.Station,
        "System"  => SalesText.System,
        "Region"  => SalesText.Region,
        _         => scope,
    };
    public bool   HasLocationLink => _locationId is > 0 && _locationName.Length > 0
                                  && _scope != "Everywhere";

    /// <summary>⚠️ A "Station" scope holds an NPC station or a player structure in the one column,
    /// so it splits on int range: SdeStations keys on an int, which a structure id cannot fit.
    /// </summary>
    public void OpenLocation()
    {
        var id = _locationId ?? 0;
        if (id <= 0) return;

        switch (_scope)
        {
            case "Region":  EntityNavigator.Instance.Region((int)id); break;
            case "System":  EntityNavigator.Instance.System((int)id); break;
            case "Station" when id <= int.MaxValue:
                EntityNavigator.Instance.Entity(EntityKind.Station, id); break;
            case "Station":
                EntityNavigator.Instance.Structure(id); break;
        }
    }

    private string _pricingDisplay = "";
    public string PricingDisplay { get => _pricingDisplay; private set => this.RaiseAndSetIfChanged(ref _pricingDisplay, value); }

    private bool _isExpanded = true;
    public bool IsExpanded { get => _isExpanded; set { this.RaiseAndSetIfChanged(ref _isExpanded, value); this.RaisePropertyChanged(nameof(ExpanderIcon)); } }
    public string ExpanderIcon => IsExpanded ? "▼" : "▶";

    public ReactiveCommand<Unit, Unit> ToggleCommand     { get; }
    public ReactiveCommand<Unit, Unit> EditCommand       { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand     { get; }
    public ReactiveCommand<Unit, Unit> AddSectionCommand { get; }
    public ReactiveCommand<Unit, Unit> PlacesCommand     { get; }

    public SalePostingRow(SalePosting model, Action toggle, Func<Task> edit, Func<Task> delete, Func<Task> addSection,
                          Func<Task> places)
    {
        Model             = model;
        ToggleCommand     = ReactiveCommand.Create(toggle);
        EditCommand       = ReactiveCommand.CreateFromTask(edit);
        DeleteCommand     = ReactiveCommand.CreateFromTask(delete);
        AddSectionCommand = ReactiveCommand.CreateFromTask(addSection);
        PlacesCommand     = ReactiveCommand.CreateFromTask(places);
        ApplyData(model);
    }

    public void ApplyData(SalePosting m)
    {
        Model          = m;
        PostingName    = m.Name;
        _scope         = m.Scope;
        _locationId    = m.LocationId;
        _locationName  = m.LocationName;
        ScopeDisplay   = m.Scope == "Everywhere" ? SalesText.ScopeEverywhere : $"{LocationDisplay} · {ScopeLabel(m.Scope)}";
        this.RaisePropertyChanged(nameof(LocationName));
        this.RaisePropertyChanged(nameof(LocationDisplay));
        this.RaisePropertyChanged(nameof(ScopeSuffix));
        this.RaisePropertyChanged(nameof(HasLocationLink));
        // The market as the screen names it; the posting keeps the English.
        string basis   = m.PricingBasis switch
        {
            "Contract" => SalesText.PriceBasisContract,
            "Market"   => string.Format(SalesText.PriceBasisMarketAt,
                              SdeNames.Location(m.MarketStationId ?? 0, m.MarketStationName),
                              Models.MarketPriceType.Label(m.MarketPriceType)),
            _          => SalesText.PriceBasisBuild,
        };
        PricingDisplay = $"{basis} × {m.PricePercent:0.#}%";
    }

    // ── Posting-level totals (weighted by each item's effective In Stock) ──
    private double? _totalSaleValue, _totalProfit, _totalProfitPct;
    public string TotalSaleValueText => SalePostFmt.Isk(_totalSaleValue);
    public string TotalProfitText    => SalePostFmt.Isk(_totalProfit);
    public string TotalProfitPctText => SalePostFmt.Pct(_totalProfitPct);
    public IBrush TotalProfitColor =>
        _totalProfit is not double p ? SalePostColors.Neutral : p >= 0 ? SalePostColors.Green : SalePostColors.Red;

    public void RecomputeTotals()
    {
        // Each section totals its own items (weighted by effective In Stock + In Build); the
        // posting is the sum of its sections.
        double saleValue = 0, cost = 0;
        foreach (var s in Sections)
        {
            s.RecomputeTotals();
            saleValue += s.SaleValueRaw;
            cost      += s.CostRaw;
        }
        _totalSaleValue = saleValue;
        _totalProfit    = saleValue - cost;
        _totalProfitPct = cost != 0 ? (saleValue - cost) / cost * 100 : null;
        this.RaisePropertyChanged(nameof(TotalSaleValueText));
        this.RaisePropertyChanged(nameof(TotalProfitText));
        this.RaisePropertyChanged(nameof(TotalProfitPctText));
        this.RaisePropertyChanged(nameof(TotalProfitColor));
    }
}

// ── Section row (middle level) ──────────────────────────────────────────────────
public class SalePostingSectionRow : ReactiveObject
{
    public bool IsPosting  => false;
    public bool IsSection  => true;
    public bool IsItem     => false;
    public bool IsLocation => false;

    // Blue tint so section rows stand out from postings (amber) and items (near-black).
    public IBrush RowBackground => Palette.SurfaceHeader;   // the section band

    public SalePostingSection Model { get; private set; }
    public int SectionId => Model.Id;
    public int PostingId => Model.PostingId;
    public List<SalePostingItemRow> AllItems { get; set; } = [];

    private string _sectionName;
    public string SectionName { get => _sectionName; private set => this.RaiseAndSetIfChanged(ref _sectionName, value); }

    private string _overrideSummary = "";
    public string OverrideSummary { get => _overrideSummary; private set => this.RaiseAndSetIfChanged(ref _overrideSummary, value); }

    private bool _isExpanded = true;
    public bool IsExpanded { get => _isExpanded; set { this.RaiseAndSetIfChanged(ref _isExpanded, value); this.RaisePropertyChanged(nameof(ExpanderIcon)); } }
    public string ExpanderIcon => IsExpanded ? "▼" : "▶";

    public ReactiveCommand<Unit, Unit> ToggleCommand  { get; }
    public ReactiveCommand<Unit, Unit> EditCommand    { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand  { get; }
    public ReactiveCommand<Unit, Unit> AddItemCommand { get; }

    public SalePostingSectionRow(SalePostingSection model, Action toggle, Func<Task> edit, Func<Task> delete, Func<Task> addItem)
    {
        Model          = model;
        _sectionName   = model.Name;
        ToggleCommand  = ReactiveCommand.Create(toggle);
        EditCommand    = ReactiveCommand.CreateFromTask(edit);
        DeleteCommand  = ReactiveCommand.CreateFromTask(delete);
        AddItemCommand = ReactiveCommand.CreateFromTask(addItem);
        ApplyData(model);
    }

    public void ApplyData(SalePostingSection m)
    {
        Model       = m;
        SectionName = m.Name;

        var parts = new List<string>();
        if (m.OverrideScope)
            parts.Add(SalesText.SummaryScope + (m.Scope == "Everywhere"
                ? SalesText.ScopeEverywhere
                : InvLevelService.ScopePlaceName(m.Scope, m.LocationId, m.LocationName)));
        if (m.OverridePricing)
        {
            string b = m.PricingBasis switch
            {
                "Contract" => SalesText.PriceBasisContract,
                "Market"   => string.Format(SalesText.PriceBasisMarketShort,
                                  SdeNames.Location(m.MarketStationId ?? 0, m.MarketStationName)),
                _          => SalesText.PriceBasisBuild,
            };
            parts.Add($"{b} ×{m.PricePercent:0.#}%");
        }
        if (m.OverrideOnlyPackaged)
            parts.Add(m.OnlyPackaged ? SalesText.SummaryPackagedOnly : SalesText.SummaryAllItems);
        OverrideSummary = parts.Count > 0 ? "⚙ " + string.Join(" · ", parts) : "";
    }

    // ── Section-level totals (weighted by each item's effective In Stock + In Build) ──
    private double? _totalSaleValue, _totalProfit, _totalProfitPct;
    public double SaleValueRaw { get; private set; }
    public double CostRaw      { get; private set; }
    public string TotalSaleValueText => SalePostFmt.Isk(_totalSaleValue);
    public string TotalProfitText    => SalePostFmt.Isk(_totalProfit);
    public string TotalProfitPctText => SalePostFmt.Pct(_totalProfitPct);
    public IBrush TotalProfitColor =>
        _totalProfit is not double p ? SalePostColors.Neutral : p >= 0 ? SalePostColors.Green : SalePostColors.Red;

    public void RecomputeTotals()
    {
        double saleValue = 0, cost = 0;
        foreach (var it in AllItems)
        {
            long qty = it.EffectiveInStock + it.EffectiveInBuild;
            if (qty <= 0) continue;
            if (it.SalePriceValue  is double sp) saleValue += sp * qty;
            if (it.CurrentUnitCost is double c)  cost      += c  * qty;
        }
        SaleValueRaw    = saleValue;
        CostRaw         = cost;
        _totalSaleValue = saleValue;
        _totalProfit    = saleValue - cost;
        _totalProfitPct = cost != 0 ? (saleValue - cost) / cost * 100 : null;
        this.RaisePropertyChanged(nameof(TotalSaleValueText));
        this.RaisePropertyChanged(nameof(TotalProfitText));
        this.RaisePropertyChanged(nameof(TotalProfitPctText));
        this.RaisePropertyChanged(nameof(TotalProfitColor));
    }
}

// ── Place row: a place the posting lists whatever is found in ───────────────────
public class SalePostingLocationRow : ReactiveObject
{
    public bool IsPosting  => false;
    public bool IsSection  => false;
    public bool IsItem     => false;
    public bool IsLocation => true;

    public IBrush RowBackground => Palette.SurfaceHeader;

    public SalePostingLocation Model { get; }
    public string Path => Model.Path;

    /// <summary>Its section's heading, edited in the name column; empty for the last step of the
    /// path. Saved as it is changed.</summary>
    public string? NameOverride
    {
        get => Model.Title.Length > 0 ? Model.Title : null;
        set
        {
            var title = (value ?? "").Trim();
            if (title == Model.Title) return;
            Model.Title = title;
            this.RaisePropertyChanged();
            _ = _saveTitle(title);
        }
    }

    private readonly Func<string, Task> _saveTitle;
    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }

    public SalePostingLocationRow(SalePostingLocation model, Func<string, Task> saveTitle, Func<Task> delete)
    {
        Model         = model;
        _saveTitle    = saveTitle;
        DeleteCommand = ReactiveCommand.CreateFromTask(delete);
    }
}

// ── Item row (leaf) ─────────────────────────────────────────────────────────────
public class SalePostingItemRow : ReactiveObject
{
    public bool IsPosting  => false;
    public bool IsSection  => false;
    public bool IsItem     => true;
    public bool IsLocation => false;

    public IBrush RowBackground => Palette.SurfaceBase;     // an ordinary item row

    private readonly SalePostingService _svc;

    public int    ItemId    { get; }
    public int    SectionId { get; }
    public int    TypeId    { get; }

    /// <summary>⚠️ English, and it has to stay so: the posting is rendered from it (see
    /// <see cref="ToView"/>) and posted to Slack, Discord and EVE mail, and the items are ordered
    /// by it because the rendered listing is.</summary>
    public string TypeName  { get; private set; }

    /// <summary>The item as the grid shows it.</summary>
    public string DisplayName => SdeNames.Type(TypeId, TypeName);

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EntityNavigator.Instance.Item(TypeId);

    public SalePostingItemRow(SalePostingItem model, string typeName, SalePostingService svc)
    {
        _svc            = svc;
        ItemId          = model.Id;
        SectionId       = model.SectionId;
        TypeId          = model.TypeId;
        TypeName        = typeName;
        _nameOverride   = model.NameOverride;
        _namePrefix     = model.NamePrefix;
        _color          = string.IsNullOrWhiteSpace(model.Color) ? null : model.Color;
        _inStockOverride  = model.InStockOverride;
        _inBuildOverride  = model.InBuildOverride;
        _reservedOverride = model.ReservedOverride;
    }

    // ── Editable: name override + prefix (persist on commit) ──
    private string? _nameOverride;
    public string? NameOverride
    {
        get => _nameOverride;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (v == _nameOverride) return;
            this.RaiseAndSetIfChanged(ref _nameOverride, v);
            _ = _svc.UpdateItemNameOverrideAsync(ItemId, v);
        }
    }

    /// <summary>
    /// Colour for this line, as a six-digit hex. Empty means the section's colour, or whatever
    /// the by-state rule says.
    /// </summary>
    private string? _color;
    public string? ColorHex
    {
        get => _color;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (v == _color) return;
            this.RaiseAndSetIfChanged(ref _color, v);
            _ = _svc.UpdateItemColorAsync(ItemId, v);
        }
    }

    private string? _namePrefix;
    public string? NamePrefix
    {
        get => _namePrefix;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (v == _namePrefix) return;
            this.RaiseAndSetIfChanged(ref _namePrefix, v);
            _ = _svc.UpdateItemNamePrefixAsync(ItemId, v);
        }
    }

    /// <summary>A quantity was set by hand: the totals and the panel follow at once.</summary>
    internal Action? Counted { get; set; }

    // ── Editable: quantity overrides (string-backed for clean null/empty handling) ──
    private int? _inStockOverride;
    public string InStockOverrideText
    {
        get => _inStockOverride?.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            var p = ParseNullableInt(value);
            if (p == _inStockOverride) return;
            _inStockOverride = p; this.RaisePropertyChanged();
            _ = _svc.UpdateItemInStockOverrideAsync(ItemId, p);
            Counted?.Invoke();
        }
    }

    private int? _inBuildOverride;
    public string InBuildOverrideText
    {
        get => _inBuildOverride?.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            var p = ParseNullableInt(value);
            if (p == _inBuildOverride) return;
            _inBuildOverride = p; this.RaisePropertyChanged();
            _ = _svc.UpdateItemInBuildOverrideAsync(ItemId, p);
            Counted?.Invoke();
        }
    }

    private int? _reservedOverride;
    public string ReservedOverrideText
    {
        get => _reservedOverride?.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            var p = ParseNullableInt(value);
            if (p == _reservedOverride) return;
            _reservedOverride = p; this.RaisePropertyChanged();
            _ = _svc.UpdateItemReservedOverrideAsync(ItemId, p);
            Counted?.Invoke();
        }
    }

    // ── Computed quantities (base, pre-override) ──
    private long _inStock, _inBuild, _reserved;
    /// <summary>In place of a figure still being worked out, which is not the same as none.</summary>
    private const string Waiting = "…";
    private bool _counted;
    public string InStockText  => _counted ? SalePostFmt.Qty(_inStock) : Waiting;
    public string InBuildText  => _counted ? SalePostFmt.Qty(_inBuild) : Waiting;
    public string ReservedText => _counted ? SalePostFmt.Qty(_reserved) : Waiting;

    // ── Prices ──
    private double? _buildCost, _marketValue, _contractValue, _salePrice;
    public string BuildCostText     => SalePostFmt.Isk(_buildCost);
    public string MarketValueText   => SalePostFmt.Isk(_marketValue);
    public string ContractValueText => SalePostFmt.Isk(_contractValue);
    public string SalePriceText     => SalePostFmt.Isk(_salePrice);

    // ── Profit (vs the selected cost basis) ──
    private double? _profit, _profitPct;
    public string ProfitText    => SalePostFmt.Isk(_profit);
    public string ProfitPctText => SalePostFmt.Pct(_profitPct);
    public IBrush ProfitColor => _profit is not double p ? SalePostColors.Neutral : p >= 0 ? SalePostColors.Green : SalePostColors.Red;

    // ── Earliest job completion (shown only when out of stock but building, and the posting opts in) ──
    private DateTimeOffset? _earliestJobEnd;
    private bool _showCompletion;
    // Through the renderer, so the grid column and the posting text cannot disagree about when
    // a date is worth showing — the rule has three parts and two copies of it would drift.
    public string CompletionDateText => SalePostingRenderer.CompletionText(ToView(), _showCompletion);

    /// <summary>This row as plain data for <see cref="SalePostingRenderer"/>.</summary>
    internal PostingItemView ToView() => new(
        TypeId, TypeName, _nameOverride, _namePrefix, _color,
        _inStock, _inBuild, _reserved,
        _inStockOverride, _inBuildOverride, _reservedOverride,
        _salePrice, _earliestJobEnd, DisplayName);

    /// <param name="counted">False with the stored values alone: what is in stock, in build and reserved is still being counted.</param>
    public void ApplyCalc(SalePostingCalc c, string basis, bool showCompletion, bool counted = true)
    {
        _counted        = counted;
        TypeName        = c.Name; this.RaisePropertyChanged(nameof(TypeName)); this.RaisePropertyChanged(nameof(DisplayName));
        _inStock        = c.InStock;
        _inBuild        = c.InBuild;
        _reserved       = c.Reserved;
        _buildCost      = c.BuildCost;
        _marketValue    = c.MarketValue;
        _contractValue  = c.ContractValue;
        _salePrice      = c.SalePrice;
        _earliestJobEnd = c.EarliestJobEnd;
        _showCompletion = showCompletion;
        this.RaisePropertyChanged(nameof(InStockText));
        this.RaisePropertyChanged(nameof(InBuildText));
        this.RaisePropertyChanged(nameof(ReservedText));
        this.RaisePropertyChanged(nameof(BuildCostText));
        this.RaisePropertyChanged(nameof(MarketValueText));
        this.RaisePropertyChanged(nameof(ContractValueText));
        this.RaisePropertyChanged(nameof(SalePriceText));
        this.RaisePropertyChanged(nameof(CompletionDateText));
        ApplyBasis(basis);
    }

    public void ApplyBasis(string basis)
    {
        _currentCost = basis switch { "Market" => _marketValue, "Contract" => _contractValue, _ => _buildCost };
        _profit    = _salePrice is double s && _currentCost is double c ? s - c : null;
        _profitPct = _profit is double pr && _currentCost is double c2 && c2 != 0 ? pr / c2 * 100 : null;
        this.RaisePropertyChanged(nameof(ProfitText));
        this.RaisePropertyChanged(nameof(ProfitPctText));
        this.RaisePropertyChanged(nameof(ProfitColor));
    }

    // ── Need: on a posting a store buys into "only what's needed" ──
    private ItemNeed? _need;
    /// <summary>What is still needed, or blank where the posting tracks no need.</summary>
    public string NeededText => _need is { } n ? SalePostFmt.Qty(n.Needed) : _needWaits ? Waiting : "";
    private bool _needWaits;
    /// <summary>How the need is made up, as the store works it out.</summary>
    public string NeedTip => _need is { } n
        ? string.Format(SalesText.NeedBreakdown, n.Wanted, n.OnHand, n.InBuild, n.OnOrder, n.Needed)
        : "";

    /// <summary>The need is on its way: it waits for the whole production plan.</summary>
    public void AwaitNeed()
    {
        if (_need is not null || _needWaits) return;
        _needWaits = true;
        this.RaisePropertyChanged(nameof(NeededText));
    }

    public void ApplyNeed(ItemNeed? need)
    {
        _need = need;
        _needWaits = false;
        this.RaisePropertyChanged(nameof(NeededText));
        this.RaisePropertyChanged(nameof(NeedTip));
    }

    /// <summary>For the panel beside the table.</summary>
    internal List<RowDetailGroup> Details()
    {
        string Count(long worked, int? byHand) => byHand is { } own ? string.Format(SalesText.PostDetailByHand, $"{own:N0}") : _counted ? $"{worked:N0}" : Waiting;
        var tone = _profit is not { } p ? FigureTone.Plain : p >= 0 ? FigureTone.Good : FigureTone.Bad;
        List<RowDetailLine> stock =
        [
            new(SalesText.PostDetailInStock,  Count(_inStock,  _inStockOverride), EffectiveInStock > 0 || !_counted ? FigureTone.Plain : FigureTone.Warn),
            new(SalesText.PostDetailInBuild,  Count(_inBuild,  _inBuildOverride)),
            new(SalesText.PostDetailReserved, Count(_reserved, _reservedOverride)),
        ];
        if (_need is not null) stock.Add(new(SalesText.ColNeeded, NeededText));
        if (_earliestJobEnd is { } ready) stock.Add(new(SalesText.PostDetailReady, Services.Pi.PiFormat.When(ready)));

        List<RowDetailLine> prices = [];
        void Price(string label, double? price, FigureTone of = FigureTone.Plain) { if (price is { } v) prices.Add(new(label, IskText.Exact(v), of)); }
        Price(SalesText.PostDetailSalePrice, _salePrice);
        Price(SalesText.ColBuildCost,        _buildCost);
        Price(MarketText.ColMarketValue,     _marketValue);
        Price(SalesText.ColContract,         _contractValue);
        Price(SalesText.ColProfit,           _profit, tone);
        if (_profitPct is not null) prices.Add(new(SalesText.ColProfit2, ProfitPctText, tone));
        List<RowDetailGroup> groups = [new(SalesText.ColStock, stock)];
        if (prices.Count > 0) groups.Add(new(MarketText.MlDetailPrices, prices));
        return groups;
    }

    // ── Exposed for posting-level totals ──
    private double? _currentCost;
    public long    EffectiveInStock  => _inStockOverride ?? _inStock;
    public long    EffectiveInBuild  => _inBuildOverride ?? _inBuild;
    public long    EffectiveReserved => _reservedOverride ?? _reserved;
    public double? SalePriceValue    => _salePrice;
    public double? CurrentUnitCost   => _currentCost;

    private static int? ParseNullableInt(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;
    }
}

// ── Window view-model ───────────────────────────────────────────────────────────
public partial class SalePostingViewModel : ReactiveObject, IPeriodicRefresh, IDisposable
{
    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Set the first time this tool is opened; until then its refresh timer is a
    /// no-op. See IPeriodicRefresh.</summary>
    public bool AutoRefreshEnabled { get; set; }

    private readonly SalePostingService _svc;
    private readonly BatchAddService?   _batchSvc;
    private readonly StoreNeedService?  _needs;
    private readonly SlackService?      _slack;
    private readonly ExportFormatSettings? _exportFormat;
    private readonly MarketDetailsService? _market;
    private readonly AppErrorLogger?       _errors;

    // ⚠️ Replaced, never changed in place, like each row's Sections and AllItems. A refresh awaits
    // between postings while it walks this list, and adding or deleting a posting in the meantime
    // changed the list under it: "Collection was modified" from the minute tick (#269).
    private List<SalePostingRow> _allPostings = [];

    public ObservableCollection<object> GridRows { get; } = [];

    private object? _selectedRow;
    public object? SelectedRow
    {
        get => _selectedRow;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedRow, value);
            this.RaisePropertyChanged(nameof(IsItemRowSelected));
            this.RaisePropertyChanged(nameof(HasItemRowsSelected));
            this.RaisePropertyChanged(nameof(DeleteItemsHeader));
            ShowPicked();
        }
    }
    public bool IsItemRowSelected => _selectedRow is SalePostingItemRow;

    // ── The item picked, beside the table ─────────────────────────────────────
    private RowDetailsViewModel? _details;
    /// <summary>What is known about the item picked; null with none picked, or a posting, section or place.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }
    private SalePostingItemRow? _detailsOf;

    /// <summary>The panel for the item picked. Called again as its figures change, and keeps the panel then.</summary>
    private void ShowPicked()
    {
        var item    = _selectedRow as SalePostingItemRow;
        var posting = item is null ? null : _allPostings.FirstOrDefault(p => p.Sections.Any(s => s.SectionId == item.SectionId));
        var section = posting?.Sections.FirstOrDefault(s => s.SectionId == item!.SectionId);
        if (item is null || posting is null || section is null) { _detailsOf = null; Details = null; return; }
        if (Details is { } shown && ReferenceEquals(_detailsOf, item)) { shown.Groups = item.Details(); return; }
        _detailsOf = item;
        Details    = new(item.TypeId, item.DisplayName, () => SelectedRow = null) { Under = $"{posting.PostingName} · {section.SectionName}", Groups = item.Details() };
        _ = ReadPricesAsync(Details, item, BuildEffectivePosting(posting.Model, section.Model));
    }

    private async Task ReadPricesAsync(RowDetailsViewModel details, SalePostingItemRow item, SalePosting at)
    {
        if (_market is null) return;
        // The market it is priced by, where it is; else where it is sold.
        var (scope, place) = at is { PricingBasis: "Market", MarketStationId: > 0 and var station } ? ("Station", station) : (at.Scope, at.LocationId);
        try
        {
            if (await Task.Run(() => _market.PricesInScopeAsync(scope, place, item.TypeId, RowDetailsViewModel.ChartDays)) is { } prices)
                details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errors?.Log(nameof(SalePostingViewModel), nameof(ReadPricesAsync), ex); }
    }

    // ── What the postings come to ─────────────────────────────────────────────
    private IReadOnlyList<HeadlineFigure> _headline = [];
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private void OnCounted()
    {
        foreach (var posting in _allPostings) posting.RecomputeTotals();
        ShowFigures();
    }

    private void ShowFigures()
    {
        if (_allPostings.Count > 0 && StatusText == SalesText.NoPostingsYet) StatusText = "";
        Headline = _priced ? HeadlineOf([.. _allPostings.SelectMany(p => p.Sections)]) : [];
        ShowPicked();
    }

    private static List<HeadlineFigure> HeadlineOf(List<SalePostingSectionRow> sections)
    {
        var items = sections.SelectMany(s => s.AllItems).ToList();
        if (items.Count == 0) return [];
        double value = sections.Sum(s => s.SaleValueRaw), cost = sections.Sum(s => s.CostRaw), profit = value - cost;
        var tone    = profit < 0 ? FigureTone.Bad : FigureTone.Good;
        var stocked = items.Count(i => i.EffectiveInStock > 0);
        var below   = items.Count(i => i.SalePriceValue is { } price && i.CurrentUnitCost is { } unit && price < unit);
        List<HeadlineFigure> figures = [new(SalesText.PostHeadValue, IskText.Short(value)) { Tip = SalesText.TipPostHead }];
        if (cost > 0)
        {
            figures.Add(new(SalesText.ColProfit,  IskText.Short(profit), tone) { Tip = SalesText.TipPostHead });
            figures.Add(new(SalesText.ColProfit2, SalePostFmt.Pct(profit / cost * 100), tone) { Tip = SalesText.TipPostHead });
        }
        figures.Add(new(SalesText.PostHeadInStock, $"{stocked:N0}", stocked == 0 ? FigureTone.Warn : FigureTone.Plain) { Detail = string.Format(MarketText.HeadOfLimit, $"{items.Count:N0}") });
        figures.Add(new(SalesText.PostHeadBelowCost, $"{below:N0}", below > 0 ? FigureTone.Bad : FigureTone.Good));
        return figures;
    }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    private bool _hasAnyPosting;
    public bool HasAnyPosting { get => _hasAnyPosting; private set => this.RaiseAndSetIfChanged(ref _hasAnyPosting, value); }

    // ── Posting tab (rendered output) ──
    public ObservableCollection<SalePostingRow> Postings       { get; } = [];
    public ObservableCollection<RenderedBlock>  RenderedBlocks { get; } = [];

    private SalePostingRow? _selectedPostingForTab;
    public SalePostingRow? SelectedPostingForTab
    {
        get => _selectedPostingForTab;
        set { this.RaiseAndSetIfChanged(ref _selectedPostingForTab, value); _ = RenderSelectedAsync(); }
    }

    public IReadOnlyList<Choice<string>> FormatOptions { get; } = OutputFormat.Choices;
    // Shared with Corp Activity's Top 10 and Monthly Summary, and remembered across
    // sessions — see ExportFormatSettings for why it is one setting rather than three.
    private string _selectedFormat = ExportFormatSettings.Default;
    public Choice<string> SelectedFormat
    {
        get => FormatOptions.FirstOrDefault(o => o.Value == _selectedFormat) ?? FormatOptions[0];
        set
        {
            // A detaching ComboBox sets null; that is not a choice, and must not be saved as one.
            if (value is null) { this.RaisePropertyChanged(); return; }
            _selectedFormat = value.Value;
            this.RaisePropertyChanged();
            if (_exportFormat is not null) _exportFormat.Format = _selectedFormat;
            _ = RenderSelectedAsync();
        }
    }

    // Profit basis toggle (mirrors the Sales Tracker), default Build.
    // The value is the basis each item's figures are keyed by; only the label is translated.
    public IReadOnlyList<Choice<string>> ProfitBasisOptions { get; } =
    [
        new("Build",    SalesText.BasisBuild),
        new("Market",   SalesText.BasisMarket),
        new("Contract", SalesText.BasisContract),
    ];
    private string _selectedProfitBasis = "Build";
    public Choice<string> SelectedProfitBasis
    {
        get => ProfitBasisOptions.FirstOrDefault(o => o.Value == _selectedProfitBasis) ?? ProfitBasisOptions[0];
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            _selectedProfitBasis = value.Value;
            this.RaisePropertyChanged();
            ApplyProfitBasis();
        }
    }

    public ReactiveCommand<Unit, Unit> AddPostingCommand         { get; }
    public ReactiveCommand<Unit, Unit> RefreshCommand            { get; }
    public ReactiveCommand<Unit, Unit> DeleteSelectedItemCommand { get; }
    public ReactiveCommand<Unit, Unit> AddFromMarketGroupCommand { get; }
    public ReactiveCommand<Unit, Unit> OpenInItemBrowserCommand  { get; }
    public ReactiveCommand<Unit, Unit> AddToStandingBuyOrdersCommand { get; }
    public ReactiveCommand<Unit, Unit> RenderRefreshCommand      { get; }
    public ReactiveCommand<Unit, Unit> PostToSlackCommand        { get; }
    public ReactiveCommand<Unit, Unit> PostToDiscordCommand      { get; }

    // Dialog delegates — wired by the view (ShowDialog decoupling).
    public Func<Task<PostingDialogResult?>>?                        ShowAddPostingDialog;
    public Func<SalePostingRow, Task<PostingDialogResult?>>?        ShowEditPostingDialog;
    public Func<Task<SectionDialogResult?>>?                        ShowAddSectionDialog;
    public Func<SalePostingSectionRow, Task<SectionDialogResult?>>? ShowEditSectionDialog;
    public Func<Task<AddItemDialogResult?>>?                        ShowAddItemDialog;
    public Func<Task<MarketGroupPickerResult?>>?                    ShowMarketGroupPickerDialog;
    /// <summary>The places picker: the posting's places as they are, and as they should be, or null.</summary>
    public Func<IReadOnlyList<SalePostingLocation>, Task<List<SalePostingLocation>?>>? ShowPlacesDialog;

    private readonly EsiClient? _esi;

    /// <summary>The places picker's model, on a posting's places as they are.</summary>
    public PostingPlacesViewModel CreatePlacesPicker(IReadOnlyList<SalePostingLocation> current) => new(_svc, _esi, current);
    public Action<int, string>?                                     OpenInItemBrowser;

    public SalePostingViewModel(SalePostingService svc,
        BatchAddService? batchSvc = null, SlackService? slack = null,
        ExportFormatSettings? exportFormat = null, DiscordService? discord = null, EsiClient? esi = null,
        StoreNeedService? needs = null, MarketDetailsService? market = null, AppErrorLogger? errors = null)
    {
        _market       = market;
        _errors       = errors;
        _svc          = svc;
        _needs        = needs;
        _esi          = esi;
        _batchSvc     = batchSvc;
        _slack        = slack;
        _discord      = discord;
        _exportFormat = exportFormat;

        // Restored before the dropdown binds, so the saved choice is what the user sees.
        if (exportFormat is not null) _selectedFormat = exportFormat.Format;

        AddPostingCommand         = ReactiveCommand.CreateFromTask(AddPostingAsync);
        RefreshCommand            = ReactiveCommand.CreateFromTask(RefreshAllAsync);
        DeleteSelectedItemCommand = ReactiveCommand.CreateFromTask(DeleteSelectedItemAsync);
        AddFromMarketGroupCommand = ReactiveCommand.CreateFromTask(AddFromMarketGroupAsync);
        OpenInItemBrowserCommand  = ReactiveCommand.Create(OpenSelectedInItemBrowser);
        AddToStandingBuyOrdersCommand = ReactiveCommand.Create(
            () => { if (_selectedRow is SalePostingItemRow item) AddToStandingBuyOrders?.Invoke([item.TypeId]); });
        RenderRefreshCommand      = ReactiveCommand.CreateFromTask(RenderSelectedAsync);
        PostToSlackCommand        = ReactiveCommand.CreateFromTask(PostSelectedToSlackAsync);
        PostToDiscordCommand      = ReactiveCommand.CreateFromTask(PostSelectedToDiscordAsync);

        _ = InitAsync();

        // ⚠️ Gated and labelled — see InvLevelViewModel for why.
        _life.Keep(Observable.Interval(TimeSpan.FromMinutes(1))
            .Where(_ => AutoRefreshEnabled)
            .ObserveOnUi("SalePosting.AutoRefresh")
            .Subscribe(tick => { _ = RefreshAllAsync(); }));
    }

    public Task<IReadOnlyList<InvTypeResult>>  SearchTypesAsync(string text) => _svc.SearchTypesAsync(text);
    public Task<IReadOnlyList<LocationOption>> SearchLocationsAsync(string scope, string text) => _svc.SearchLocationsAsync(scope, text);
    public Task<List<StationOption>>           GetMarketStationsAsync() => _svc.GetMarketStationsAsync();
    public BatchAddService? GetBatchAddService() => _batchSvc;

    public async Task<List<PostBlockDraft>> GetPostsAsync(int postingId)
        => (await _svc.LoadPostsAsync(postingId))
            .Select(p => new PostBlockDraft(p.PostType, p.Name, p.StaticContent, p.Header, p.Footer,
                                            p.HeaderColor, p.FooterColor)).ToList();

    // ── Export / import ───────────────────────────────────────────────────────
    //
    // Thin: the service owns the file format, because it owns every other way a posting is
    // written. These exist so the view can hand over a stream from the file picker and get a
    // status line back.

    public async Task ExportPostingAsync(int postingId, Stream stream)
    {
        try
        {
            await _svc.ExportPostingAsync(postingId, stream);
            StatusText = SalesText.StatusPostingExported;
        }
        catch (Exception ex) { StatusText = string.Format(SalesText.StatusExportFailed, ex.Message); }
    }

    public async Task ImportPostingAsync(Stream stream)
    {
        try
        {
            var posting = await _svc.ImportPostingAsync(stream);
            if (posting is null) { StatusText = SalesText.StatusNotAPosting; return; }

            // Reloaded rather than appended: the import wrote sections, items and post blocks,
            // and the grid is built from all of them. Rebuilding the one posting by hand here
            // would be a second implementation of what InitAsync already does correctly.
            await InitAsync();
            StatusText = string.Format(SalesText.StatusPostingImported, posting.Name);
        }
        catch (Exception ex) { StatusText = string.Format(SalesText.StatusImportFailed, ex.Message); }
    }

    // ── Load ──────────────────────────────────────────────────────────────────
    private async Task InitAsync()
    {
        try
        {
            StatusText = CommonText.Loading;
            var postings = await _svc.LoadPostingsAsync();
            var sections = await _svc.LoadSectionsAsync();
            var places   = await _svc.LoadLocationsAsync();

            // The posting and section lines name their places in the interface language, worded
            // once as the rows are built; this first runs at start, so wait for the names.
            await SdeNames.EnsureLoadedAsync();

            var items = await _svc.LoadAllItemsAsync();
            var rows  = postings.Select(MakePostingRow).ToList();
            foreach (var pr in rows)
            {
                pr.Sections = sections.Where(s => s.PostingId == pr.PostingId)
                    .Select(s => MakeSectionRow(pr, s)).ToList();
                pr.Locations = places.Where(l => l.PostingId == pr.PostingId)
                    .Select(l => MakeLocationRow(pr, l)).ToList();
                foreach (var sr in pr.Sections)
                    sr.AllItems = items[sr.SectionId].Select(i => new SalePostingItemRow(i, string.Format(SalesText.TypeNumbered, i.TypeId), _svc) { Counted = OnCounted }).ToList();
            }

            // The postings first with their names and stored values, a few quick reads; then what is in stock
            // and in build; and last what is still needed: that is the whole production plan, and the table
            // stood empty while it was worked out.
            await PriceAsync(rows, counted: false);
            foreach (var pr in rows) SortPostingItems(pr);
            _priced      = rows.Count == 0;
            _allPostings = rows;
            RebuildGridRows();
            SyncPostings();
            await PriceAllAsync();
            await ReadNeedsAsync();
            StatusText = _allPostings.Count == 0 ? SalesText.NoPostingsYet : "";
        }
        catch (Exception ex)
        {
            StatusText = string.Format(SalesText.StatusLoadFailed, ex.Message);
        }
    }

    /// <summary>
    /// Prices every posting again. ⚠️ Runs on the minute tick as well as the Refresh button, and
    /// awaits between postings, so a posting can be added or deleted while it runs: it walks the list
    /// as it stood when it started, and a failure goes to the status
    /// line rather than out of a task nobody awaits.
    /// </summary>
    private async Task RefreshAllAsync()
    {
        try
        {
            await PriceAllAsync();
            await ReadNeedsAsync();
            StatusText = "";
        }
        catch (Exception ex)
        {
            StatusText = string.Format(SalesText.StatusLoadFailed, ex.Message);
        }
    }

    /// <summary>Every posting has its figures. Until then nothing adds them up, and none can be rendered or sent.</summary>
    private bool _priced;

    private async Task PriceAllAsync()
    {
        await PriceAsync(_allPostings);
        if (_priced) { ShowFigures(); return; }
        _priced = true;
        ShowFigures();
        SyncPostings();
    }

    private async Task ComputePostingAsync(SalePostingRow pr)
    {
        await PriceAsync([pr]);
        await ReadNeedAsync(pr);
    }

    private async Task PriceAsync(IReadOnlyList<SalePostingRow> postings, bool counted = true)
    {
        // Each section resolves its own effective scope + pricing (its overrides, else the posting's).
        List<(SalePosting, SalePostingSection, IReadOnlyList<int>)> asked =
            [.. postings.SelectMany(pr => pr.Sections.Select(s => (pr.Model, s.Model, (IReadOnlyList<int>)[.. s.AllItems.Select(i => i.TypeId).Distinct()])))];
        // ⚠️ Off the UI thread: there, every answer waited its turn behind whatever was being drawn.
        var calcs = await Task.Run(() => _svc.ComputeSectionsAsync(asked, counted));
        foreach (var pr in postings)
        {
            foreach (var s in pr.Sections)
                if (calcs.TryGetValue(s.SectionId, out var calc))
                    foreach (var it in s.AllItems)
                        if (calc.TryGetValue(it.TypeId, out var c))
                            it.ApplyCalc(c, _selectedProfitBasis, pr.Model.IncludeCompletionDate, counted);
            pr.RecomputeTotals();
        }
    }

    private async Task ReadNeedsAsync()
    {
        if (_needs is null) return;
        var tracked = await _needs.TrackedPostingsAsync();
        foreach (var it in _allPostings.Where(p => tracked.Contains(p.PostingId)).SelectMany(p => p.Sections).SelectMany(s => s.AllItems)) it.AwaitNeed();
        foreach (var pr in _allPostings) await ReadNeedAsync(pr);
    }

    /// <summary>
    /// For a posting a store buys into "only what's needed": what each item still needs, as the
    /// store asks for it. Blank for every other posting.
    /// </summary>
    private async Task ReadNeedAsync(SalePostingRow pr)
    {
        if (_needs is null) return;
        Dictionary<int, ItemNeed>? needs = null;
        List<int> ids = [.. pr.Sections.SelectMany(s => s.AllItems).Select(i => i.TypeId).Distinct()];
        try { needs = await Task.Run(() => _needs.ForPostingAsync(pr.PostingId, ids)); }
        catch (Exception ex) { StatusText = ex.Message; }   // the figures stay blank; prices still show
        foreach (var it in pr.Sections.SelectMany(s => s.AllItems)) it.ApplyNeed(needs?.GetValueOrDefault(it.TypeId));
        ShowPicked();
    }

    // Moved to the service: the headless render resolves overrides the same way, and two copies
    // of this would let a mailed listing price a section differently from the one on screen.
    private static SalePosting BuildEffectivePosting(SalePosting p, SalePostingSection s)
        => SalePostingService.EffectiveFor(p, s);

    private void ApplyProfitBasis()
    {
        foreach (var pr in _allPostings)
        {
            foreach (var s in pr.Sections)
                foreach (var it in s.AllItems)
                    it.ApplyBasis(_selectedProfitBasis);
            pr.RecomputeTotals();
        }
        ShowFigures();
    }

    // ⚠️ By the name the posting prints, in the interface language: the posting is rendered in
    // this order, and SalePostingService.BuildViewAsync writes it for a store in the same one when
    // the store speaks the same language.
    private void SortPostingItems(SalePostingRow pr)
    {
        foreach (var s in pr.Sections)
            s.AllItems = s.AllItems.OrderBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private void RebuildGridRows()
    {
        List<object> rows = [];
        foreach (var p in _allPostings)
        {
            rows.Add(p);
            if (!p.IsExpanded) continue;
            foreach (var s in p.Sections)
            {
                rows.Add(s);
                if (s.IsExpanded) rows.AddRange(s.AllItems);
            }
            rows.AddRange(p.Locations);
        }
        GridRows.BringTo(rows);   // the picked row and the place scrolled to stay
        HasAnyPosting = _allPostings.Count > 0;
        ShowFigures();
    }

    // ── Posting-tab rendering ───────────────────────────────────────────────────
    private void SyncPostings()
    {
        if (!_priced) return;   // PriceAllAsync does it: one rendered or sent without its prices would be wrong
        var keepId = _selectedPostingForTab?.PostingId;
        Postings.Clear();
        foreach (var p in _allPostings) Postings.Add(p);
        if (keepId is int id) _selectedPostingForTab = _allPostings.FirstOrDefault(p => p.PostingId == id);
    }

    private async Task RenderSelectedAsync()
    {
        RenderedBlocks.Clear();
        if (_selectedPostingForTab is not SalePostingRow pr) return;
        var fmt   = OutputFormat.ByName(_selectedFormat);
        var posts = await _svc.LoadPostsAsync(pr.PostingId);
        var view  = await SnapshotAsync(pr);
        foreach (var post in posts.OrderBy(p => p.Ordinal))
        {
            // Rendered through the shared renderer, off a snapshot of the rows. The tool and the
            // mail responder must produce the same listing from the same posting, and the surest
            // way to guarantee that is for there to be one implementation.
            var body = SalePostingRenderer.Render(view, fmt, post);
            var clip = fmt.Finalize(body);        // clipboard: raw markup + literal :emoji:
            var segs = fmt.ToDisplay(clip);       // preview: real bold + emoji placeholder

            // Slack's own composer has no typed/pasted syntax for underline (toolbar/shortcut
            // only — confirmed there's no character sequence for it, unlike *bold*/_italic_), so
            // this app's internal <u>...</u> marker would show up as literal, confusing text if
            // manually copy-pasted into Slack. Strip it from what gets copied (keep the inner
            // text) for that one target — the preview above already parsed the tags for display,
            // and the real "Post to Slack" button re-renders independently of this copy text, so
            // dropping it here doesn't touch either.
            var clipboardText = _selectedFormat == "Slack"
                ? UnderlineTag.Replace(clip, "")
                : clip;
            RenderedBlocks.Add(new RenderedBlock($"{post.Name}  ·  {PostBlockRow.TypeLabel(post.PostType)}", clipboardText, segs));
        }
    }

    [GeneratedRegex("</?u>", RegexOptions.IgnoreCase)]
    private static partial Regex UnderlineTag { get; }

    // ── Slack ────────────────────────────────────────────────────────────────
    // The post button only shows once a token and a Sale Posting channel are configured.
    // Re-checked when the Settings window closes (see MainWindow.OpenSettingsAsync).

    public bool IsSlackConfigured => _slack?.IsConfigured(SlackService.AreaSalePosting) == true;

    public string SlackChannelText =>
        _slack?.ChannelName(SlackService.AreaSalePosting) is { Length: > 0 } n ? $"#{n}" : "";

    /// <summary>Where a post went, for the status line, named as the Corp Activity tool names it: a
    /// webhook has no channel name to show, and an empty one read "Posted to  — 14:05".</summary>
    private string SlackDestination =>
        _slack?.UsesWebhook(SlackService.AreaSalePosting) == true ? CorpText.SlackDestinationWebhook
        : SlackChannelText is { Length: > 0 } channel ? channel
        : CorpText.SlackDestinationSlack;

    private string _slackStatus = "";
    public string SlackStatus { get => _slackStatus; private set => this.RaiseAndSetIfChanged(ref _slackStatus, value); }

    private bool _isPostingToSlack;
    public bool IsPostingToSlack { get => _isPostingToSlack; private set => this.RaiseAndSetIfChanged(ref _isPostingToSlack, value); }

    public void RefreshSlackState()
    {
        this.RaisePropertyChanged(nameof(IsSlackConfigured));
        this.RaisePropertyChanged(nameof(SlackChannelText));
    }

    // A posting is a deliberate, low-volume post. Re-posting inside this window asks for
    // confirmation first, so a stray double-click doesn't spam the channel. Keyed per posting
    // (not just the area) so posting one listing doesn't gate a re-post of a different one.
    private static readonly TimeSpan SlackRepostWindow = TimeSpan.FromHours(24);

    /// <summary>Asked before re-posting within the cooldown; return true to post anyway.</summary>
    public Func<string, Task<bool>>? ConfirmSlackRepost { get; set; }

    /// <summary>
    /// Posts the selected posting's blocks to Slack in order: the first (Ordinal 0) becomes a
    /// standalone message in the configured channel, and every block after that is posted as a
    /// threaded reply under it — mirroring how SalePostingPost already models a posting's blocks.
    /// </summary>
    private async Task PostSelectedToSlackAsync()
    {
        if (_slack is null) return;
        if (_selectedPostingForTab is not SalePostingRow pr) { SlackStatus = SalesText.SlackSelectPosting; return; }
        var channel = _slack.ChannelId(SlackService.AreaSalePosting);
        var viaHook = _slack.UsesWebhook(SlackService.AreaSalePosting);
        if (string.IsNullOrEmpty(channel) && !viaHook) { SlackStatus = SalesText.SlackNotConfigured; return; }

        var guardKey = $"{SlackService.AreaSalePosting}.{pr.PostingId}";
        if (_slack.LastPostAt(guardKey) is { } last
            && AppClock.UtcNow - last < SlackRepostWindow
            && ConfirmSlackRepost is not null)
        {
            var confirmed = await ConfirmSlackRepost(
                string.Format(SalesText.SlackAlreadyPosted, pr.PostingName, NotificationSummary.Age(last)) +
                SalesText.SlackPostAgain);
            if (!confirmed) { SlackStatus = SalesText.SlackPostCancelled; return; }
        }

        IsPostingToSlack = true;
        SlackStatus = SalesText.SlackPosting;
        try
        {
            var fmt   = OutputFormat.ByName("Slack");
            var posts = (await _svc.LoadPostsAsync(pr.PostingId)).OrderBy(p => p.Ordinal).ToList();
            if (posts.Count == 0) { SlackStatus = SalesText.SlackNothingToPost; return; }
            var view  = await SnapshotAsync(pr);

            string? threadTs = null;
            int posted = 0;
            foreach (var post in posts)
            {
                var markup = fmt.Finalize(SalePostingRenderer.Render(view, fmt, post));
                if (string.IsNullOrWhiteSpace(markup)) continue;

                // Slack's legacy mrkdwn `text` field can't underline, so the real message is a
                // Block Kit rich_text block (built from the same *bold*/__underline__ markup);
                // `text` is still sent as the notification/accessibility fallback Slack expects.
                var fallbackText = OutputFormat.ByName("Plain Text").Finalize(markup);
                var block        = OutputFormat.BuildSlackRichTextBlock(markup);
                var res = await _slack.PostAreaAsync(SlackService.AreaSalePosting, fallbackText, threadTs, blocks: new[] { block });
                if (!res.Ok) { SlackStatus = string.Format(SalesText.SlackPostFailed, post.Name, res.Error); return; }
                threadTs ??= res.Ts;
                posted++;
            }

            if (posted == 0) { SlackStatus = SalesText.SlackAllEmpty; return; }
            await _slack.SetLastPostAsync(guardKey, AppClock.UtcNow);
            SlackStatus = string.Format(SalesText.SlackPosted, SlackDestination, AppClock.Now);
        }
        finally { IsPostingToSlack = false; }
    }

    // ── Discord ──────────────────────────────────────────────────────────────
    // A button of its own beside Slack's, shown only once a Discord webhook is set for Sale
    // Posting. Re-checked when the Settings window closes (see MainWindow.OpenSettingsAsync).

    private readonly DiscordService? _discord;

    public bool IsDiscordConfigured => _discord?.IsConfigured(DiscordService.AreaSalePosting) == true;

    /// <summary>The webhook a post would go to, by its name, for the button's tooltip.</summary>
    public string DiscordHookText => _discord?.WebhookName(DiscordService.AreaSalePosting) ?? "";

    private string _discordStatus = "";
    public string DiscordStatus { get => _discordStatus; private set => this.RaiseAndSetIfChanged(ref _discordStatus, value); }

    private bool _isPostingToDiscord;
    public bool IsPostingToDiscord { get => _isPostingToDiscord; private set => this.RaiseAndSetIfChanged(ref _isPostingToDiscord, value); }

    public void RefreshDiscordState()
    {
        this.RaisePropertyChanged(nameof(IsDiscordConfigured));
        this.RaisePropertyChanged(nameof(DiscordHookText));
    }

    /// <summary>
    /// Posts the selected posting's blocks to Discord, one message per block, in order.
    ///
    /// <para>⚠️ Rendered as Discord, whatever the preview's format is set to: what arrives is what
    /// "copy as Discord" gives for the same posting. A webhook cannot thread, so there is no
    /// parent message — every block after the first is simply the next message, as on a Slack
    /// webhook. A block too long for one message goes in parts, cut where the splitter allows.</para>
    /// </summary>
    private async Task PostSelectedToDiscordAsync()
    {
        if (_discord is null) return;
        if (_selectedPostingForTab is not SalePostingRow pr) { DiscordStatus = SalesText.SlackSelectPosting; return; }
        if (!_discord.IsConfigured(DiscordService.AreaSalePosting)) { DiscordStatus = SalesText.DiscordNotConfigured; return; }

        // Per posting, like Slack's guard, and kept apart from it: posting to one says nothing
        // about whether the other has it.
        var guardKey = $"{DiscordService.AreaSalePosting}.{pr.PostingId}";
        if (_discord.LastPostAt(guardKey) is { } last
            && AppClock.UtcNow - last < SlackRepostWindow
            && ConfirmSlackRepost is not null)
        {
            var confirmed = await ConfirmSlackRepost(
                string.Format(SalesText.DiscordAlreadyPosted, pr.PostingName, NotificationSummary.Age(last)) +
                SalesText.SlackPostAgain);
            if (!confirmed) { DiscordStatus = SalesText.SlackPostCancelled; return; }
        }

        IsPostingToDiscord = true;
        DiscordStatus = SalesText.DiscordPosting;
        try
        {
            var fmt   = OutputFormat.ByName("Discord");
            var posts = (await _svc.LoadPostsAsync(pr.PostingId)).OrderBy(p => p.Ordinal).ToList();
            if (posts.Count == 0) { DiscordStatus = SalesText.SlackNothingToPost; return; }
            var view  = await SnapshotAsync(pr);

            int posted = 0;
            foreach (var post in posts)
            {
                var markup = fmt.Finalize(SalePostingRenderer.Render(view, fmt, post));
                if (string.IsNullOrWhiteSpace(markup)) continue;

                var sent = await _discord.PostAreaAsync(DiscordService.AreaSalePosting, markup);
                if (!sent.AllPosted) { DiscordStatus = string.Format(SalesText.DiscordPostFailed, post.Name, sent.Error); return; }
                posted++;
            }

            if (posted == 0) { DiscordStatus = SalesText.SlackAllEmpty; return; }
            await _discord.SetLastPostAsync(guardKey, AppClock.UtcNow);
            DiscordStatus = string.Format(SalesText.SlackPosted,
                _discord.WebhookName(DiscordService.AreaSalePosting), AppClock.Now);
        }
        finally { IsPostingToDiscord = false; }
    }

    /// <summary>
    /// The grid's rows as plain data, for <see cref="SalePostingRenderer"/>.
    ///
    /// <para>Taken from the rows rather than re-read from the database on purpose: the tool
    /// renders what is on screen, including edits typed a moment ago that have been persisted
    /// but not reloaded. A re-read would show the posting as it was, which is not what the person
    /// looking at it is about to copy.</para>
    ///
    /// <para>⚠️ Then the posting's places, read now: no row holds what they hold, and the point of
    /// one is that the listing follows what is there.</para>
    /// </summary>
    private async Task<PostingView> SnapshotAsync(SalePostingRow pr)
    {
        var m = pr.Model;
        var places = pr.Locations.Count == 0 ? null : await _svc.BuildViewAsync(pr.PostingId, onlyPlaces: true);
        return new PostingView(
            m.ShowInStock, m.ShowInBuild, m.ShowReserved, m.IncludeCompletionDate,
            m.ColorByState, m.ColorInStock, m.ColorInBuild, m.ColorNone,
            pr.Sections.Select(s => new PostingSectionView(
                s.SectionName, s.Model.Prefix, s.Model.HeaderColor, s.Model.RowColor,
                s.AllItems.Select(i => i.ToView()).ToList()))
              .Concat(places?.Sections ?? [])
              .ToList());
    }

    // ── Posting factory + CRUD ──────────────────────────────────────────────────
    private SalePostingRow MakePostingRow(SalePosting p)
    {
        SalePostingRow row = null!;
        row = new SalePostingRow(p,
            toggle:     () => { row.IsExpanded = !row.IsExpanded; RebuildGridRows(); },
            edit:       () => EditPostingAsync(row),
            delete:     async () =>
            {
                if (await SureAsync(string.Format(SalesText.ConfirmDeletePosting, row.PostingName))) await DeletePostingAsync(row);
            },
            addSection: () => AddSectionAsync(row),
            places:     () => EditPlacesAsync(row));
        return row;
    }

    // ── Places ────────────────────────────────────────────────────────────────
    private SalePostingLocationRow MakeLocationRow(SalePostingRow parent, SalePostingLocation l)
    {
        SalePostingLocationRow row = null!;
        row = new SalePostingLocationRow(l,
            saveTitle: title => _svc.UpdateLocationTitleAsync(l.Id, title),
            delete:    async () =>
            {
                if (await SureAsync(string.Format(SalesText.ConfirmRemovePlace, row.Path)))
                    await SavePlacesAsync(parent, parent.Locations.Where(x => x != row).Select(x => x.Model).ToList());
            });
        return row;
    }

    /// <summary>Opens the picker on the posting's places, and saves what it comes back with.</summary>
    private async Task EditPlacesAsync(SalePostingRow parent)
    {
        if (ShowPlacesDialog is null) return;
        var picked = await ShowPlacesDialog(parent.Locations.Select(l => l.Model).ToList());
        if (picked is null) return;
        await SavePlacesAsync(parent, picked);
    }

    private async Task SavePlacesAsync(SalePostingRow parent, List<SalePostingLocation> places)
    {
        await _svc.ReplaceLocationsAsync(parent.PostingId, places);
        var saved = (await _svc.LoadLocationsAsync()).Where(l => l.PostingId == parent.PostingId).ToList();
        parent.Locations = saved.Select(l => MakeLocationRow(parent, l)).ToList();
        parent.IsExpanded = true;
        RebuildGridRows();
        if (_selectedPostingForTab == parent) await RenderSelectedAsync();
    }

    private async Task AddPostingAsync()
    {
        if (ShowAddPostingDialog is null) return;
        var r = await ShowAddPostingDialog();
        if (r is null) return;
        var model = await _svc.AddPostingAsync(r);
        await _svc.ReplacePostsAsync(model.Id, r.Posts);
        var row = MakePostingRow(model);
        _allPostings = _allPostings.Append(row)
            .OrderBy(p => p.PostingName, StringComparer.OrdinalIgnoreCase).ToList();
        RebuildGridRows();
        SyncPostings();
    }

    private async Task EditPostingAsync(SalePostingRow row)
    {
        if (ShowEditPostingDialog is null) return;
        var r = await ShowEditPostingDialog(row);
        if (r is null) return;
        await _svc.UpdatePostingAsync(row.PostingId, r);
        await _svc.ReplacePostsAsync(row.PostingId, r.Posts);

        // Apply the edit to the in-memory model so display + compute reflect it.
        var m = row.Model;
        m.Name = r.Name; m.Scope = r.Scope; m.LocationId = r.LocationId; m.LocationName = r.LocationName;
        m.PricingBasis = r.PricingBasis; m.PricePercent = r.PricePercent;
        m.MarketStationId = r.MarketStationId; m.MarketStationName = r.MarketStationName; m.MarketPriceType = r.MarketPriceType;
        m.ShowInStock = r.ShowInStock; m.ShowInBuild = r.ShowInBuild; m.ShowReserved = r.ShowReserved;
        m.IncludeCompletionDate = r.IncludeCompletionDate; m.OnlyPackaged = r.OnlyPackaged;
        // ⚠️ Same trap as the section edit below: a field added to PostingDialogResult and not
        // copied here saves correctly and then appears not to have.
        m.ColorByState = r.ColorByState; m.ColorInStock = r.ColorInStock;
        m.ColorInBuild = r.ColorInBuild; m.ColorNone     = r.ColorNone;
        m.ShowNeed = r.ShowNeed;
        row.ApplyData(m);

        await ComputePostingAsync(row);
        RebuildGridRows();
    }

    private async Task DeletePostingAsync(SalePostingRow row)
    {
        await _svc.DeletePostingAsync(row.PostingId);
        _allPostings = _allPostings.Where(p => p != row).ToList();
        RebuildGridRows();
        SyncPostings();
        if (_selectedPostingForTab == row) SelectedPostingForTab = null;
    }

    // ── Section factory + CRUD ──────────────────────────────────────────────────
    private SalePostingSectionRow MakeSectionRow(SalePostingRow parent, SalePostingSection s)
    {
        SalePostingSectionRow row = null!;
        row = new SalePostingSectionRow(s,
            toggle:  () => { row.IsExpanded = !row.IsExpanded; RebuildGridRows(); },
            edit:    () => EditSectionAsync(parent, row),
            delete:  async () =>
            {
                if (await SureAsync(Plurals.Format(SalesText.ResourceManager, nameof(SalesText.ConfirmDeleteSectionOther),
                                                   row.AllItems.Count, row.SectionName)))
                    await DeleteSectionAsync(parent, row);
            },
            addItem: () => AddItemToSectionAsync(parent, row));
        return row;
    }

    private async Task AddSectionAsync(SalePostingRow parent)
    {
        if (ShowAddSectionDialog is null) return;
        var r = await ShowAddSectionDialog();
        if (r is null) return;
        var model = await _svc.AddSectionAsync(parent.PostingId, r);
        parent.Sections = parent.Sections.Append(MakeSectionRow(parent, model))
            .OrderBy(s => s.SectionName, StringComparer.OrdinalIgnoreCase).ToList();
        parent.IsExpanded = true;
        RebuildGridRows();
    }

    private async Task EditSectionAsync(SalePostingRow parent, SalePostingSectionRow row)
    {
        if (ShowEditSectionDialog is null) return;
        var r = await ShowEditSectionDialog(row);
        if (r is null) return;
        await _svc.UpdateSectionAsync(row.SectionId, r);

        // Apply to the in-memory model so display + compute reflect the edit.
        //
        // ⚠️ Every field of SectionDialogResult has to be copied here, and nothing checks that.
        // Colour was saved to the database and left out of this list: the row kept the old value,
        // so reopening the dialog showed the colour blank and the preview rendered without it —
        // indistinguishable from the save having failed, which is exactly how it was reported.
        var m = row.Model;
        m.Name = r.Name; m.Prefix = r.Prefix;
        m.HeaderColor = r.HeaderColor; m.RowColor = r.RowColor;
        m.OverrideScope = r.OverrideScope; m.Scope = r.Scope; m.LocationId = r.LocationId; m.LocationName = r.LocationName;
        m.OverridePricing = r.OverridePricing; m.PricingBasis = r.PricingBasis; m.PricePercent = r.PricePercent;
        m.MarketStationId = r.MarketStationId; m.MarketStationName = r.MarketStationName; m.MarketPriceType = r.MarketPriceType;
        m.OverrideOnlyPackaged = r.OverrideOnlyPackaged; m.OnlyPackaged = r.OnlyPackaged;
        row.ApplyData(m);

        parent.Sections = parent.Sections.OrderBy(s => s.SectionName, StringComparer.OrdinalIgnoreCase).ToList();
        await ComputePostingAsync(parent);   // scope/pricing may have changed
        RebuildGridRows();
    }

    private async Task DeleteSectionAsync(SalePostingRow parent, SalePostingSectionRow row)
    {
        await _svc.DeleteSectionAsync(row.SectionId);
        parent.Sections = parent.Sections.Where(s => s.SectionId != row.SectionId).ToList();
        RebuildGridRows();
    }

    // ── Item add / delete / context actions ─────────────────────────────────────
    private async Task AddItemToSectionAsync(SalePostingRow parent, SalePostingSectionRow section)
    {
        if (ShowAddItemDialog is null) return;
        var r = await ShowAddItemDialog();
        if (r is null) return;
        var model = await _svc.AddItemAsync(section.SectionId, r.TypeId);
        if (model is null) return; // duplicate in section
        section.AllItems = section.AllItems.Append(new SalePostingItemRow(model, r.TypeName, _svc) { Counted = OnCounted })
            .OrderBy(i => i.TypeName, StringComparer.OrdinalIgnoreCase).ToList();
        section.IsExpanded = true;
        await ComputePostingAsync(parent);
        RebuildGridRows();
    }

    private async Task AddFromMarketGroupAsync()
    {
        var section = GetContextSection();
        if (section is null) { StatusText = SalesText.SelectSectionFirst; return; }
        if (ShowMarketGroupPickerDialog is null || _batchSvc is null) return;

        var pick = await ShowMarketGroupPickerDialog();
        if (pick is null) return;

        var groupItems = await _batchSvc.GetItemsInGroupTreeAsync(pick.MarketGroupId);
        if (groupItems.Count == 0) { StatusText = SalesText.NoItemsInGroup; return; }

        var parent = _allPostings.First(p => p.Sections.Any(s => s.SectionId == section.SectionId));
        int added = 0;
        var newRows = new List<SalePostingItemRow>();
        foreach (var (typeId, name) in groupItems)
        {
            var model = await _svc.AddItemAsync(section.SectionId, typeId);
            if (model is null) continue;
            newRows.Add(new SalePostingItemRow(model, name, _svc) { Counted = OnCounted });
            added++;
        }
        if (added == 0) { StatusText = SalesText.ItemsAlreadyInSection; return; }

        section.AllItems = section.AllItems.Concat(newRows)
            .OrderBy(i => i.TypeName, StringComparer.OrdinalIgnoreCase).ToList();
        section.IsExpanded = true;
        await ComputePostingAsync(parent);
        SortPostingItems(parent);
        RebuildGridRows();
        StatusText = string.Format(SalesText.AddedItems, added);
    }

    // ── Selection and asking first ──────────────────────────────────────────────

    /// <summary>Asks before anything is deleted; true goes ahead. Set by the view.</summary>
    public Func<string, Task<bool>>? ConfirmDelete { get; set; }

    private async Task<bool> SureAsync(string message) => ConfirmDelete is null || await ConfirmDelete(message);

    private List<SalePostingItemRow> _selectedItems = [];

    /// <summary>Every item row selected in the grid, set by the view as the selection changes
    /// (the grid's selection list cannot be bound). The one row <see cref="SelectedRow"/> names
    /// is the current one; this is all of them.</summary>
    public void SetSelectedRows(IEnumerable<object> rows)
    {
        _selectedItems = [.. rows.OfType<SalePostingItemRow>()];
        this.RaisePropertyChanged(nameof(HasItemRowsSelected));
        this.RaisePropertyChanged(nameof(DeleteItemsHeader));
    }

    /// <summary>The items a delete takes: the selection, or the current row on its own.</summary>
    private List<SalePostingItemRow> ItemsToDelete() =>
        _selectedItems.Count > 0 ? _selectedItems
        : _selectedRow is SalePostingItemRow one ? [one] : [];

    public bool HasItemRowsSelected => ItemsToDelete().Count > 0;

    public string DeleteItemsHeader => ItemsToDelete().Count is var n and > 1
        ? Plurals.Format(SalesText.ResourceManager, nameof(SalesText.MenuDeleteItemsOther), n)
        : SalesText.MenuDeleteItem;

    private async Task DeleteSelectedItemAsync()
    {
        var items = ItemsToDelete();
        if (items.Count == 0) return;
        var message = items.Count == 1
            ? string.Format(SalesText.ConfirmDeleteItem, items[0].DisplayName)
            : Plurals.Format(SalesText.ResourceManager, nameof(SalesText.ConfirmDeleteItemsOther), items.Count);
        if (!await SureAsync(message)) return;

        foreach (var item in items) await _svc.DeleteItemAsync(item.ItemId);
        var gone = items.Select(i => i.ItemId).ToHashSet();
        foreach (var pr in _allPostings)
            foreach (var s in pr.Sections)
                if (s.AllItems.Any(i => gone.Contains(i.ItemId)))
                    s.AllItems = s.AllItems.Where(i => !gone.Contains(i.ItemId)).ToList();
        _selectedItems = [];
        RebuildGridRows();
        this.RaisePropertyChanged(nameof(HasItemRowsSelected));
        this.RaisePropertyChanged(nameof(DeleteItemsHeader));
    }

    /// <summary>Opens a new standing buy order on an item, the item filled in. Wired by the main window.</summary>
    public Action<IReadOnlyList<int>>? AddToStandingBuyOrders { get; set; }

    private void OpenSelectedInItemBrowser()
    {
        if (_selectedRow is SalePostingItemRow item)
            OpenInItemBrowser?.Invoke(item.TypeId, item.TypeName);
    }

    private SalePostingSectionRow? GetContextSection()
    {
        return _selectedRow switch
        {
            SalePostingSectionRow s => s,
            SalePostingItemRow item => _allPostings.SelectMany(p => p.Sections)
                .FirstOrDefault(s => s.AllItems.Any(i => i.ItemId == item.ItemId)),
            _ => null,
        };
    }
}
