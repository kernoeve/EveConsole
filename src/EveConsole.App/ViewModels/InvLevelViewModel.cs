using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

// ── Dialog results ─────────────────────────────────────────────────────────────

public record CollectionOption(int? CollectionId, string Name)
{
    public override string ToString() => Name;
}

// ── Cover bar ─────────────────────────────────────────────────────────────────

/// <summary>
/// The bar in the % cell: how much of the target is on hand, coloured by how badly it is short.
///
/// <para>⚠️ One place for the colours, because an item, its group and its collection all draw the
/// same bar and must agree on where amber becomes red.</para>
/// </summary>
public static class InvCover
{
    public static IBrush Brush(int severity) =>
        severity >= 2 ? Palette.BadSurface
      : severity >= 1 ? Palette.WarnSurface
                      : Palette.GoodSurface;

    public static string ShortText(int shortItems) => shortItems == 0 ? ""
        : Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.InvShortOther), shortItems);
}

/// <summary>
/// What a group or collection header shows in the % cell, rolled up from the items under it.
///
/// <para>⚠️ Shown expanded AND collapsed. A folded group is often the only thing on screen, and
/// one that is fine looked identical to one hiding a red row; the header bar is what says so.</para>
/// </summary>
public abstract class InvHeaderRow : ReactiveObject
{
    private int _worstSeverity;
    public int WorstSeverity
    {
        get => _worstSeverity;
        private set => this.RaiseAndSetIfChanged(ref _worstSeverity, value);
    }

    private double _coverPct = 100;
    /// <summary>The items' cover, averaged — each item counts once, so a hundred plates do not
    /// drown out the one hull that is missing.</summary>
    public double CoverPct
    {
        get => _coverPct;
        private set => this.RaiseAndSetIfChanged(ref _coverPct, value);
    }

    private int _itemCount;
    public bool HasCover => _itemCount > 0;

    private int _shortCount;
    public string ShortText  => InvCover.ShortText(_shortCount);

    /// <summary>The % cell's tooltip: the items under target, worst first. Capped — a header 52
    /// short would otherwise draw a tooltip taller than the screen — and the rest counted.</summary>
    private const int ShortListMax = 20;
    public IReadOnlyList<InvItemRow> ShortItems { get; private set; } = [];
    public bool   HasShortItems => ShortItems.Count > 0;
    public bool   HasShortMore  => _shortCount > ShortListMax;
    public string ShortMoreText => HasShortMore ? string.Format(Localization.AssetsText.InvTipShortMore, _shortCount - ShortListMax) : "";
    public IBrush CoverBrush => InvCover.Brush(WorstSeverity);
    public IBrush ShortBrush => WorstSeverity >= 2 ? Palette.Bad : Palette.Warn;

    // ── Totals ────────────────────────────────────────────────────────────────
    //
    // The items' figures summed into the header's own cells, under the same names the item rows
    // use, so one cell template draws both. Only the columns where a sum means something: the
    // target is per unit, and stays blank on a header.
    //
    // ⚠️ Diff is the SHORTFALL — what is below target, summed — not Avail minus Tgt Total. A net
    // sum lets one item's surplus cancel another's shortage: a spare Rhea blueprint hid two missing
    // Karuras. The header answers "what do I still need to get, and haul".

    private long   _target, _avail, _short, _assets, _jobs, _buys, _contracts, _sells, _contractsSelling;
    private double _volTarget, _volAvail, _volShort;
    private double _mktTarget, _mktAvail, _mktShort, _buildShort;
    private bool   _anyMarket, _anyBuild;

    private string Qty(long v, bool sign = false) => HasCover ? InvItemRow.FormatQty(v, sign) : "";
    private string Src(long v) => HasCover ? InvItemRow.SourceQty(v) : "";
    private string Vol(double v, bool sign = false) => HasCover && _volTarget > 0 ? InvItemRow.FormatVolume(v, sign) : "";
    private static string Isk(bool any, double v, bool sign = false) => any ? InvItemRow.Price(v, sign) : "";

    public string TargetTotalText      => Qty(_target);
    public string AvailableText        => Qty(_avail);
    public string DiffText             => Qty(_short, sign: true);
    public IBrush DiffColor            => _short < 0 ? ShortBrush : Palette.Good;
    public string AssetsText           => Qty(_assets);
    public string IndustryJobsText     => Src(_jobs);
    public string BuyOrdersText        => Src(_buys);
    public string ContractsText        => Src(_contracts);
    public string SellOrdersText       => Src(_sells);
    public string ContractsSellingText => Src(_contractsSelling);
    public string VolumeTargetText     => Vol(_volTarget);
    public string VolumeAvailableText  => Vol(_volAvail);
    public string VolumeDiffText       => Vol(_volShort, sign: true);
    public string MarketTargetText     => Isk(_anyMarket, _mktTarget);
    public string MarketAvailableText  => Isk(_anyMarket, _mktAvail);
    public string MarketDiffText       => Isk(_anyMarket, _mktShort, sign: true);
    public string BuildDiffText        => Isk(_anyBuild, _buildShort, sign: true);

    private static readonly string[] Recomputed =
    [
        nameof(HasCover), nameof(ShortText), nameof(CoverBrush), nameof(ShortBrush),
        nameof(ShortItems), nameof(HasShortItems), nameof(HasShortMore), nameof(ShortMoreText),
        nameof(TargetTotalText), nameof(AvailableText), nameof(DiffText), nameof(DiffColor),
        nameof(AssetsText), nameof(IndustryJobsText), nameof(BuyOrdersText), nameof(ContractsText),
        nameof(SellOrdersText), nameof(ContractsSellingText),
        nameof(VolumeTargetText), nameof(VolumeAvailableText), nameof(VolumeDiffText),
        nameof(MarketTargetText), nameof(MarketAvailableText), nameof(MarketDiffText), nameof(BuildDiffText),
    ];

    /// <summary>The items the header was last rolled up from: a collection's are all its groups'.</summary>
    private IReadOnlyCollection<InvItemRow> _coverItems = [];

    /// <summary>
    /// Multibuy text for what is short under this header. A collection merges its groups: the
    /// same item short in two of them is one line, the two shortfalls added together.
    /// </summary>
    public virtual string ShoppingList() => InvGroupRow.FormatShoppingList(_coverItems);

    /// <summary>Every item under this header.</summary>
    public virtual IEnumerable<InvItemRow> Items => _coverItems;

    public void SetCover(IReadOnlyCollection<InvItemRow> items)
    {
        _coverItems   = items;
        _itemCount    = items.Count;
        _shortCount   = items.Count(i => i.Diff < 0);
        ShortItems    = [.. items.Where(i => i.Diff < 0).OrderBy(i => i.CoverPct).ThenBy(i => i.DisplayName).Take(ShortListMax)];
        WorstSeverity = items.Count == 0 ? 0 : items.Max(i => i.Severity);
        CoverPct      = items.Count == 0 ? 100 : items.Average(i => i.CoverPct);

        _target           = items.Sum(i => i.TargetTotal);
        _avail            = items.Sum(i => i.Available);
        _short            = items.Sum(i => Math.Min(0, i.Diff));
        _assets           = items.Sum(i => i.AssetsQty);
        _jobs             = items.Sum(i => i.IndustryJobsQty);
        _buys             = items.Sum(i => i.BuyOrdersQty);
        _contracts        = items.Sum(i => i.ContractsQty);
        _sells            = items.Sum(i => i.SellOrdersQty);
        _contractsSelling = items.Sum(i => i.ContractsSellingQty);
        _volTarget        = items.Sum(i => i.VolumeTarget);
        _volAvail         = items.Sum(i => i.VolumeAvailable);
        _volShort         = items.Sum(i => Math.Min(0, i.VolumeDiff));
        _anyMarket        = items.Any(i => i.MarketTarget is not null);
        _anyBuild         = items.Any(i => i.BuildDiff is not null);
        _mktTarget        = items.Sum(i => i.MarketTarget ?? 0);
        _mktAvail         = items.Sum(i => i.MarketAvailable ?? 0);
        _mktShort         = items.Sum(i => Math.Min(0, i.MarketDiff ?? 0));
        _buildShort       = items.Sum(i => Math.Min(0, i.BuildDiff ?? 0));

        foreach (var name in Recomputed) this.RaisePropertyChanged(name);
    }
}

// ── Collection row ────────────────────────────────────────────────────────────

public class InvCollectionRow : InvHeaderRow
{
    public IBrush RowBackground => Palette.SurfaceBase;

    public bool IsCollection => true;
    public bool IsGroup      => false;
    public bool IsItem       => false;

    public int?   CollectionId   { get; }
    public bool   IsSynthetic    { get; }  // true for the synthetic "Default" collection

    private string _collectionName;
    public string CollectionName
    {
        get => _collectionName;
        set => this.RaiseAndSetIfChanged(ref _collectionName, value);
    }

    private bool _isExpanded = true;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(ExpanderIcon));
        }
    }
    public string ExpanderIcon => IsExpanded ? "▼" : "▶";

    public ReactiveCommand<Unit, Unit> ToggleCommand     { get; }
    public ReactiveCommand<Unit, Unit> RenameCommand     { get; }
    public ReactiveCommand<Unit, Unit> ExportCommand     { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand     { get; }
    public ReactiveCommand<Unit, Unit> ExpandAllCommand  { get; }
    public ReactiveCommand<Unit, Unit> CollapseAllCommand { get; }

    public InvCollectionRow(int? collectionId, string name, bool isSynthetic,
        Action toggle, Func<Task> rename, Func<Task> export, Func<Task> delete,
        Action expandAll, Action collapseAll)
    {
        CollectionId     = collectionId;
        _collectionName  = name;
        IsSynthetic      = isSynthetic;
        ToggleCommand    = ReactiveCommand.Create(toggle);
        RenameCommand    = ReactiveCommand.CreateFromTask(rename);
        ExportCommand    = ReactiveCommand.CreateFromTask(export);
        DeleteCommand    = ReactiveCommand.CreateFromTask(delete);
        ExpandAllCommand = ReactiveCommand.Create(expandAll);
        CollapseAllCommand = ReactiveCommand.Create(collapseAll);
    }
}

// ── Group row ─────────────────────────────────────────────────────────────────

public class InvGroupRow : InvHeaderRow
{
    public IBrush RowBackground => Palette.SurfacePanelAlt;

    public bool IsCollection => false;
    public bool IsGroup      => true;
    public bool IsItem       => false;

    public int    GroupId      { get; }
    public int?   CollectionId { get; set; }
    public string Scope        { get; private set; } = "Everywhere";
    public long?  LocationId   { get; private set; }
    public string LocationName { get; private set; } = "";
    public bool   IncludeAssets          { get; private set; } = true;
    public bool   IncludeIndustryJobs    { get; private set; }
    public bool   IncludeMarketBuyOrders { get; private set; }
    public bool   IncludeContractsBuying { get; private set; }
    public bool   IncludeMarketSellOrders { get; private set; }
    public bool   IncludeContractsSelling { get; private set; }
    public bool   PackagedOnly           { get; private set; }

    public List<InvItemRow> AllItems { get; } = [];

    /// <summary>
    /// Multibuy text for what this group is short: each item under target, with how many more
    /// reach it (the group multiplier included, and whatever the group counts as available —
    /// buy orders and contracts too, when it is set to). Blueprints are left out: their levels
    /// count copy runs, which are not something multibuy can buy.
    /// </summary>
    /// <remarks>From <see cref="AllItems"/> rather than the last roll-up, so an item added a moment
    /// ago is on the list before the next refresh.</remarks>
    public override string ShoppingList() => FormatShoppingList(AllItems);
    public override IEnumerable<InvItemRow> Items => AllItems;

    public static string FormatShoppingList(IEnumerable<InvItemRow> items) =>
        MultibuyText.Format(items
            .Where(i => i.Diff < 0 && !i.IsBlueprint)
            .Select(i => (i.TypeId, i.TypeName, -i.Diff)));

    private string _groupName = "";
    public string GroupName
    {
        get => _groupName;
        set => this.RaiseAndSetIfChanged(ref _groupName, value);
    }

    private bool _isExpanded = true;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(ExpanderIcon));
        }
    }
    public string ExpanderIcon => IsExpanded ? "▼" : "▶";

    // Displayed beneath the group name to indicate scope
    public string ScopeDisplay => Scope == "Everywhere"
        ? Localization.AssetsText.Everywhere
        : $"{LocationDisplay} · {ScopeLabel}";

    /// <summary>
    /// The scope's place as the screen names it: a region, system or NPC station in the interface
    /// language.
    ///
    /// <para>⚠️ <see cref="LocationName"/> stays English. The Multiplier setter saves the whole
    /// group back from this row, and the edit dialog is handed it to return unchanged.</para>
    /// </summary>
    public string LocationDisplay => InvLevelService.ScopePlaceName(Scope, LocationId, LocationName);

    /// <summary>The scope's word as shown. ⚠️ Scope itself is the saved key — "Station",
    /// "System", "Region", "Everywhere" — and is what everything compares; only this is looked up.</summary>
    public string ScopeLabel => Scope switch
    {
        "Station"    => Localization.AssetsText.Station,
        "System"     => Localization.AssetsText.System,
        "Region"     => Localization.AssetsText.Region,
        "Everywhere" => Localization.AssetsText.Everywhere,
        _            => Scope,
    };

    // ── The scope's location, as a link ───────────────────────────────────────
    //
    // ScopeDisplay reads "Jita IV - Moon 4 · Station". The name half points somewhere, the scope
    // word does not, so the view renders the two separately and only the name links. An
    // "Everywhere" group has no location at all and shows neither.
    public string ScopeSuffix   => Scope == "Everywhere" ? "" : $" · {ScopeLabel}";
    public bool   HasLocationLink => LocationId is > 0 && LocationName.Length > 0
                                  && Scope != "Everywhere";

    /// <summary>
    /// Where each scope's id lives.
    ///
    /// <para>⚠️ A "Station" scope holds either an NPC station or a player structure — one column
    /// for both — so it splits on int range. SdeStations keys on an int, which a structure id
    /// cannot fit, so anything above that range is definitively a structure.</para>
    /// </summary>
    public void OpenLocation()
    {
        var id = LocationId ?? 0;
        if (id <= 0) return;

        switch (Scope)
        {
            case "Region":  EntityNavigator.Instance.Region((int)id); break;
            case "System":  EntityNavigator.Instance.System((int)id); break;
            case "Station" when id <= int.MaxValue:
                EntityNavigator.Instance.Entity(EntityKind.Station, id); break;
            case "Station":
                EntityNavigator.Instance.Structure(id); break;
        }
    }

    private int _multiplier = 1;
    private Func<int, Task>? _saveMultiplier;

    public int Multiplier
    {
        get => _multiplier;
        set
        {
            var v = Math.Max(1, value);
            this.RaiseAndSetIfChanged(ref _multiplier, v);
            foreach (var item in AllItems)
                item.GroupMultiplier = v;
            if (_saveMultiplier != null)
                _ = _saveMultiplier(v);
        }
    }

    // Include flag summary for display (e.g. "Assets, IJ")
    public string IncludeSummary
    {
        get
        {
            var parts = new List<string>();
            if (IncludeAssets)          parts.Add(Localization.AssetsText.Assets);
            if (IncludeIndustryJobs)    parts.Add(Localization.AssetsText.IncludeIjShort);
            if (IncludeMarketBuyOrders) parts.Add(Localization.AssetsText.IncludeOrdersShort);
            if (IncludeContractsBuying) parts.Add(Localization.AssetsText.IncludeContractsShort);
            if (IncludeMarketSellOrders) parts.Add(Localization.AssetsText.IncludeSellOrdersShort);
            if (IncludeContractsSelling) parts.Add(Localization.AssetsText.IncludeContractsSellingShort);
            if (PackagedOnly)           parts.Add(Localization.AssetsText.IncludePackagedOnly);
            return parts.Count > 0 ? string.Join(", ", parts) : Localization.AssetsText.IncludeNone;
        }
    }

    /// <summary>The scope and the sources in full, for the row's tooltip: on the line they are cut
    /// off at the column's edge when long.</summary>
    public string ConfigTip       => $"{ScopeDisplay}\n{IncludeSummary}";
    public string LocationLinkTip => $"{ConfigTip}\n{Localization.AssetsText.TipOpenThisLocation}";

    public ReactiveCommand<Unit, Unit> ToggleCommand    { get; }
    public ReactiveCommand<Unit, Unit> EditCommand      { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand    { get; }
    public ReactiveCommand<Unit, Unit> AddItemCommand   { get; }

    public InvGroupRow(InvLevelGroup g,
        Action toggle, Func<Task> edit, Func<Task> delete, Func<Task> addItem,
        Func<int, Task>? saveMultiplier = null)
    {
        GroupId          = g.Id;
        CollectionId     = g.CollectionId;
        _groupName       = g.Name;
        _multiplier      = Math.Max(1, g.Multiplier);
        _saveMultiplier  = saveMultiplier;
        ApplyGroupData(g);

        ToggleCommand  = ReactiveCommand.Create(toggle);
        EditCommand    = ReactiveCommand.CreateFromTask(edit);
        DeleteCommand  = ReactiveCommand.CreateFromTask(delete);
        AddItemCommand = ReactiveCommand.CreateFromTask(addItem);
    }

    /// <summary>
    /// The row, from what the dialog returned.
    ///
    /// <para>⚠️ Through the service's one mapping, not a literal rebuilt here. A field left out of
    /// the literal that used to sit in EditGroupAsync did not merely fail to show — the Multiplier
    /// setter re-saves the whole group FROM THIS ROW, so the stale value went straight back over
    /// what had just been written. That is why packaged-only would not save.</para>
    /// </summary>
    public void ApplyGroupData(InvGroupDialogResult r)
    {
        var g = new InvLevelGroup();
        InvLevelService.ApplyTo(g, r);
        ApplyGroupData(g);
    }

    public void ApplyGroupData(InvLevelGroup g)
    {
        Scope                  = g.Scope;
        LocationId             = g.LocationId;
        LocationName           = g.LocationName;
        IncludeAssets          = g.IncludeAssets;
        IncludeIndustryJobs    = g.IncludeIndustryJobs;
        IncludeMarketBuyOrders = g.IncludeMarketBuyOrders;
        IncludeContractsBuying = g.IncludeContractsBuying;
        IncludeMarketSellOrders = g.IncludeMarketSellOrders;
        IncludeContractsSelling = g.IncludeContractsSelling;
        PackagedOnly           = g.PackagedOnly;
        this.RaisePropertyChanged(nameof(ScopeDisplay));
        this.RaisePropertyChanged(nameof(ScopeLabel));
        this.RaisePropertyChanged(nameof(ScopeSuffix));
        this.RaisePropertyChanged(nameof(LocationName));
        this.RaisePropertyChanged(nameof(LocationDisplay));
        this.RaisePropertyChanged(nameof(HasLocationLink));
        this.RaisePropertyChanged(nameof(IncludeSummary));
        this.RaisePropertyChanged(nameof(ConfigTip));
        this.RaisePropertyChanged(nameof(LocationLinkTip));
    }
}

// ── Item row ──────────────────────────────────────────────────────────────────

public class InvItemRow : ReactiveObject
{
    private static readonly SolidColorBrush Green  = new(Color.Parse("#4a9a4a"));
    private static readonly SolidColorBrush Orange = new(Color.Parse("#e0902e"));
    private static readonly SolidColorBrush Red    = new(Color.Parse("#d05a5a"));
    private static readonly SolidColorBrush Gray   = new(Color.Parse("#666677"));

    private static readonly SolidColorBrush RowClear  = new(Colors.Transparent);

    /// <summary>Alternating shade. A small step from the grid's own #0d0d12, matching the shared
    /// banding elsewhere in the app.</summary>
    private static IBrush RowBand => Palette.SurfacePanelAlt;

    private readonly InvLevelService _svc;

    public bool IsCollection => false;
    public bool IsGroup      => false;
    public bool IsItem       => true;

    public int    ItemId   { get; }
    public int    GroupId  { get; }
    public int    TypeId   { get; }
    public string TypeName { get; }

    /// <summary>The item as the grid shows it, and what the grid sorts it by. ⚠️ Display only:
    /// <see cref="TypeName"/> is the English, and what is handed on.</summary>
    public string DisplayName => PrintLabel.Name(TypeId, TypeName, _print);

    public bool HasItemLink => TypeId > 0 && TypeName.Length > 0;
    public void OpenItem() => EntityNavigator.Instance.Item(TypeId);

    // Static type metadata (set once at load)
    private readonly double  _volume;
    private readonly double? _marketPrice;
    private readonly double? _buildPrice;

    public double  Volume      => _volume;
    public double? MarketPrice => _marketPrice;
    public double? BuildPrice  => _buildPrice;

    /// <summary>ISK as the other tools abbreviate it (11.2M, 1.27B, 840k) — but two decimals under
    /// a thousand, where a mineral at 4.52 rounded to 5 would be a tenth out.</summary>
    internal static string Price(double v, bool sign = false)
    {
        var abs    = Math.Abs(v);
        var prefix = sign && v >= 0 ? "+" : "";
        return prefix + (abs switch
        {
            >= 1_000_000_000_000 => $"{v / 1_000_000_000_000:N2}T",
            >= 1_000_000_000     => $"{v / 1_000_000_000:N2}B",
            >= 1_000_000         => $"{v / 1_000_000:N1}M",
            >= 1_000             => $"{v / 1_000:N0}k",
            _                    => v.ToString("N2"),
        });
    }

    /// <summary>A source column's count, blank for none: a row of zeros buried the few numbers
    /// that mattered.</summary>
    internal static string SourceQty(long v) => v == 0 ? "" : FormatQty(v);

    // Per-source availability (updated on each refresh)
    private long _availAssets;
    private long _availIJ;
    private long _availOrders;
    private long _availContracts;
    private long _availSellOrders;
    private long _availContractsSelling;

    public long AssetsQty       => _availAssets;
    public long IndustryJobsQty => _availIJ;
    public long BuyOrdersQty    => _availOrders;
    public long ContractsQty    => _availContracts;
    public long SellOrdersQty   => _availSellOrders;
    public long ContractsSellingQty => _availContractsSelling;

    public string AssetsText       => FormatQty(_availAssets);
    public string IndustryJobsText => SourceQty(_availIJ);
    public string BuyOrdersText    => SourceQty(_availOrders);
    public string ContractsText    => SourceQty(_availContracts);
    public string SellOrdersText   => SourceQty(_availSellOrders);
    public string ContractsSellingText => SourceQty(_availContractsSelling);

    private int _groupMultiplier = 1;
    public int GroupMultiplier
    {
        get => _groupMultiplier;
        set
        {
            _groupMultiplier = Math.Max(1, value);
            RaiseDiffDependents();
            TargetChanged?.Invoke();
        }
    }

    /// <summary>Told when the target moves, so the headers above can redraw their bars. ⚠️ Not on
    /// an availability refresh: that path rolls the headers up once, after every item has changed.</summary>
    public Action? TargetChanged { get; set; }

    private int _targetQty = 1;
    public int TargetQty
    {
        get => _targetQty;
        set
        {
            this.RaiseAndSetIfChanged(ref _targetQty, value);
            RaiseDiffDependents();
            TargetChanged?.Invoke();
            _ = _svc.UpdateItemTargetAsync(ItemId, value);
        }
    }

    /// <summary>Every source the group counts. ⚠️ All of them: the contracts we buy through were
    /// shown in their own column and left out of this sum, while the worklist, reading the same
    /// figures through InvAvailability.Total, counted them — two answers to one question.</summary>
    public long Available => _availAssets + _availIJ + _availOrders + _availContracts
                           + _availSellOrders + _availContractsSelling;

    // Derived
    public long   TargetTotal => (long)_targetQty * _groupMultiplier;
    public long   Diff        => Available - TargetTotal;
    public double DiffPct     => TargetTotal > 0 ? (double)Diff / TargetTotal * 100.0 : 0.0;

    // Display text
    public string AvailableText   => FormatQty(Available);
    public string TargetTotalText => FormatQty(TargetTotal);
    public string DiffText        => FormatQty(Diff, sign: true);
    public string DiffPctText     => TargetTotal > 0 ? $"{DiffPct:+0.0;-0.0}%" : "—";

    // The same three in m³ — what the target, the stock and the gap take up in a hold. Blank when
    // the type has no volume, rather than a row of zeros that reads as "nothing needed".
    public double VolumeTarget    => _volume * TargetTotal;
    public double VolumeAvailable => _volume * Available;
    public double VolumeDiff      => _volume * Diff;

    public string VolumeTargetText    => _volume > 0 ? FormatVolume(VolumeTarget)             : "";
    public string VolumeAvailableText => _volume > 0 ? FormatVolume(VolumeAvailable)          : "";
    public string VolumeDiffText      => _volume > 0 ? FormatVolume(VolumeDiff, sign: true)   : "";

    // And in ISK: the market price times the target, the stock and the gap, and the build price
    // times the gap — what is left to get, bought or built. Null, and blank, without a price.
    public double? MarketTarget    => _marketPrice > 0 ? _marketPrice * TargetTotal : null;
    public double? MarketAvailable => _marketPrice > 0 ? _marketPrice * Available   : null;
    public double? MarketDiff      => _marketPrice > 0 ? _marketPrice * Diff        : null;
    public double? BuildDiff       => _buildPrice  > 0 ? _buildPrice  * Diff        : null;

    public string MarketTargetText    => MarketTarget    is { } v ? Price(v)             : "";
    public string MarketAvailableText => MarketAvailable is { } v ? Price(v)             : "";
    public string MarketDiffText      => MarketDiff      is { } v ? Price(v, sign: true) : "";
    public string BuildDiffText       => BuildDiff       is { } v ? Price(v, sign: true) : "";

    // Green when at/above target; orange for a 0% to -50% shortfall; red when worse than -50%.
    public IBrush DiffColor => Diff >= 0 ? Green : DiffPct >= -50 ? Orange : Red;

    /// <summary>
    /// Set by the view as rows are laid out, so a healthy row can be banded.
    ///
    /// <para>⚠️ Position, so it has to be reassigned after a sort — the row that was third is not
    /// third any more. <see cref="InvLevelViewModel.ApplyRowBanding"/> owns that.</para>
    /// </summary>
    private bool _isAltRow;
    public bool IsAltRow
    {
        get => _isAltRow;
        set { this.RaiseAndSetIfChanged(ref _isAltRow, value); this.RaisePropertyChanged(nameof(RowBackground)); }
    }

    /// <summary>
    /// The alternating shade only. A shortfall is said by the bar in the % cell, not the row.
    ///
    /// <para>⚠️ Bound rather than left to the shared alternating-row style: that style paints the
    /// row template on top of this, and the grid opts out of it with Classes="tinted".</para>
    /// </summary>
    public IBrush RowBackground => IsAltRow ? RowBand : RowClear;

    /// <summary>How much of the target is on hand, 0–100, for the bar in the % cell. Capped: a
    /// surplus is a full bar, not a longer one.</summary>
    public double CoverPct => TargetTotal > 0 ? Math.Min(100, (double)Available / TargetTotal * 100) : 100;

    /// <summary>The bar's colour, from the same bands as the Diff text.</summary>
    public IBrush CoverBrush => InvCover.Brush(Severity);

    /// <summary>Always: every item has a target. On the headers it is whether there are items.</summary>
    public bool HasCover => true;

    /// <summary>Never: the short-items tooltip is a header's.</summary>
    public bool HasShortItems => false;

    /// <summary>
    /// How badly this row is short: 0 fine, 1 under target, 2 under by more than half.
    ///
    /// <para>The tint as a NUMBER, so a collapsed group can take the worst of the rows it is
    /// hiding. Two places deriving the same three bands from Diff and DiffPct is how they end up
    /// disagreeing about where amber becomes red.</para>
    /// </summary>
    public int Severity =>
        Diff < 0 && DiffPct < -50 ? 2
      : Diff < 0                  ? 1
                                  : 0;

    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }

    public InvItemRow(InvLevelItem item, InvTypeMeta meta, InvLevelService svc, Func<Task> delete,
        int groupMultiplier = 1)
    {
        ItemId           = item.Id;
        GroupId          = item.GroupId;
        TypeId           = item.TypeId;
        TypeName         = meta.Name;
        _volume          = meta.Volume;
        _marketPrice     = meta.MarketPrice;
        _buildPrice      = meta.BuildPrice;
        _targetQty       = item.TargetQuantity;
        _groupMultiplier = Math.Max(1, groupMultiplier);
        _svc             = svc;
        _isBlueprint     = meta.IsBlueprint;
        _print           = meta.Print;
        DeleteCommand    = ReactiveCommand.CreateFromTask(delete);
    }

    // ── Icon ──────────────────────────────────────────────────────────────────

    private readonly bool _isBlueprint;
    public bool IsBlueprint => _isBlueprint;

    /// <summary>A blueprint's level counts copy runs, so its row is a copy's: see InvTypeMeta.Print.</summary>
    private readonly PrintKind _print;

    private Avalonia.Media.Imaging.Bitmap? _icon;
    public Avalonia.Media.Imaging.Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }

    /// <summary>
    /// Fetches the item image, off the UI thread, once.
    ///
    /// <para>⚠️ /bp for a blueprint and /icon for everything else. The image server does not fall
    /// back between them: ask for the wrong one and the row gets a blank rather than a
    /// placeholder, which is how a grid of blueprints ends up with no pictures at all.</para>
    /// </summary>
    public async Task LoadIconAsync()
    {
        if (TypeId <= 0 || _icon is not null) return;

        var variant = _print != PrintKind.None ? PrintLabel.Picture(_print) : _isBlueprint ? "bp" : "icon";
        var bmp = await EveImageCache.GetAsync(
            $"https://images.evetech.net/types/{TypeId}/{variant}?size=32");

        if (bmp is not null) OnUi.Post(() => Icon = bmp);
    }

    public void UpdateAvailable(InvAvailability avail)
    {
        _availAssets  = avail.Assets;
        _availIJ      = avail.IndustryJobs;
        _availOrders  = avail.BuyOrders;
        _availContracts = avail.Contracts;
        _availSellOrders       = avail.SellOrders;
        _availContractsSelling = avail.ContractsSelling;
        RaiseDiffDependents();
    }

    private void RaiseDiffDependents()
    {
        this.RaisePropertyChanged(nameof(Available));
        this.RaisePropertyChanged(nameof(AvailableText));
        this.RaisePropertyChanged(nameof(AssetsQty));
        this.RaisePropertyChanged(nameof(IndustryJobsQty));
        this.RaisePropertyChanged(nameof(BuyOrdersQty));
        this.RaisePropertyChanged(nameof(ContractsQty));
        this.RaisePropertyChanged(nameof(AssetsText));
        this.RaisePropertyChanged(nameof(IndustryJobsText));
        this.RaisePropertyChanged(nameof(BuyOrdersText));
        this.RaisePropertyChanged(nameof(ContractsText));
        this.RaisePropertyChanged(nameof(SellOrdersQty));
        this.RaisePropertyChanged(nameof(ContractsSellingQty));
        this.RaisePropertyChanged(nameof(SellOrdersText));
        this.RaisePropertyChanged(nameof(ContractsSellingText));
        this.RaisePropertyChanged(nameof(TargetTotal));
        this.RaisePropertyChanged(nameof(TargetTotalText));
        this.RaisePropertyChanged(nameof(Diff));
        this.RaisePropertyChanged(nameof(DiffPct));
        this.RaisePropertyChanged(nameof(DiffText));
        this.RaisePropertyChanged(nameof(DiffPctText));
        this.RaisePropertyChanged(nameof(DiffColor));
        this.RaisePropertyChanged(nameof(VolumeTarget));
        this.RaisePropertyChanged(nameof(VolumeAvailable));
        this.RaisePropertyChanged(nameof(VolumeDiff));
        this.RaisePropertyChanged(nameof(VolumeTargetText));
        this.RaisePropertyChanged(nameof(VolumeAvailableText));
        this.RaisePropertyChanged(nameof(VolumeDiffText));
        this.RaisePropertyChanged(nameof(MarketTarget));
        this.RaisePropertyChanged(nameof(MarketAvailable));
        this.RaisePropertyChanged(nameof(MarketDiff));
        this.RaisePropertyChanged(nameof(BuildDiff));
        this.RaisePropertyChanged(nameof(MarketTargetText));
        this.RaisePropertyChanged(nameof(MarketAvailableText));
        this.RaisePropertyChanged(nameof(MarketDiffText));
        this.RaisePropertyChanged(nameof(BuildDiffText));
        this.RaisePropertyChanged(nameof(CoverPct));
        this.RaisePropertyChanged(nameof(CoverBrush));
    }

    internal static string FormatQty(long v, bool sign = false)
    {
        long abs = Math.Abs(v);
        string prefix = sign ? (v >= 0 ? "+" : "") : "";
        if (abs >= 1_000_000_000_000) return $"{prefix}{v / 1_000_000_000_000.0:N2}T";
        if (abs >= 1_000_000_000)     return $"{prefix}{v / 1_000_000_000.0:N2}B";
        if (abs >= 1_000_000) return $"{prefix}{v / 1_000_000.0:N2}M";
        if (abs >= 1_000)     return $"{prefix}{v / 1_000.0:N1}K";
        return $"{prefix}{v:N0}";
    }

    /// <summary>m³ in the quantities' style: 1.2K, 3.45M, and two decimals only below 100, where
    /// a blueprint's 0.01 a unit would otherwise round to nothing.</summary>
    internal static string FormatVolume(double v, bool sign = false)
    {
        var abs    = Math.Abs(v);
        var prefix = sign && v >= 0 ? "+" : "";
        if (abs >= 1_000_000_000_000) return $"{prefix}{v / 1_000_000_000_000:N2}T";
        if (abs >= 1_000_000_000)     return $"{prefix}{v / 1_000_000_000:N2}B";
        if (abs >= 1_000_000) return $"{prefix}{v / 1_000_000:N2}M";
        if (abs >= 1_000)     return $"{prefix}{v / 1_000:N1}K";
        if (abs >= 100)       return $"{prefix}{v:N0}";
        return $"{prefix}{v:N2}";
    }
}

// ── Main ViewModel ─────────────────────────────────────────────────────────────

public class InvLevelViewModel : ReactiveObject, IPeriodicRefresh, IDisposable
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

    private readonly InvLevelService              _svc;
    private readonly InvLevelCollectionTransfer   _transfer;
    private readonly GameData _gameData;
    private readonly BatchAddService?             _batchSvc;
    private readonly ProductionCalculatorService? _prodCalc;
    private readonly FittingsService?             _fittings;
    private readonly ObservableCollection<Character>?   _characters;
    private readonly AppPreferencesService              _prefs;

    private readonly List<InvGroupRow>       _allGroups       = [];
    private readonly List<InvCollectionRow>  _allCollections  = [];
    private          InvCollectionRow?       _defaultCollRow;

    public ObservableCollection<object> GridRows { get; } = [];

    private object? _selectedRow;
    public object? SelectedRow
    {
        get => _selectedRow;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedRow, value);
            this.RaisePropertyChanged(nameof(IsItemRowSelected));
            this.RaisePropertyChanged(nameof(AreItemRowsSelected));
            this.RaisePropertyChanged(nameof(AreRowsSelected));
            ShowPicked();
        }
    }
    public bool IsItemRowSelected => _selectedRow is InvItemRow;

    // ── The item picked ───────────────────────────────────────────────────────

    private readonly MarketDetailsService _market;
    private readonly AppErrorLogger       _errors;

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the item picked, beside the levels; null with none picked, or a group or collection.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }
    private InvItemRow?     _detailsOf;
    private RowDetailGroup? _places;

    /// <summary>The panel for the item picked. Called again as its figures change, and keeps the panel then.</summary>
    private void ShowPicked()
    {
        var item  = _selectedRow as InvItemRow;
        var group = item is null ? null : _allGroups.FirstOrDefault(g => g.GroupId == item.GroupId);
        if (item is null || group is null) { _detailsOf = null; _places = null; Details = null; return; }
        if (Details is { } shown && ReferenceEquals(_detailsOf, item)) { shown.Groups = DetailsOf(item, group); return; }
        _detailsOf = item;
        _places    = null;
        Details    = new(item.TypeId, item.DisplayName, () => SelectedRow = null) { Under = $"{group.GroupName} · {group.ScopeDisplay}", Groups = DetailsOf(item, group) };
        _ = ReadDetailsAsync(Details, item, group);
    }

    private List<RowDetailGroup> DetailsOf(InvItemRow i, InvGroupRow g)
    {
        var tone = i.Severity switch { 0 => FigureTone.Good, 1 => FigureTone.Warn, _ => FigureTone.Bad };
        List<RowDetailGroup> groups =
        [
            new(AssetsText.InvDetailLevel,
            [
                new(AssetsText.InvDetailWanted,  $"{i.TargetTotal:N0}"),
                new(AssetsText.InvDetailCounted, $"{i.Available:N0}"),
                new(i.Diff < 0 ? AssetsText.InvDetailMissing : AssetsText.InvDetailOver, $"{Math.Abs(i.Diff):N0}", tone),
            ]),
        ];

        // Only what the group is set to count: a zero for the rest would read as none there.
        List<RowDetailLine> from = [];
        void From(bool counted, string label, long units) { if (counted) from.Add(new(label, $"{units:N0}")); }
        From(g.IncludeAssets,           AssetsText.Assets,                        i.AssetsQty);
        From(g.IncludeIndustryJobs,     AssetsText.GroupIndustryJobs,             i.IndustryJobsQty);
        From(g.IncludeMarketBuyOrders,  AssetsText.IncludeOrdersShort,            i.BuyOrdersQty);
        From(g.IncludeContractsBuying,  AssetsText.IncludeContractsShort,         i.ContractsQty);
        From(g.IncludeMarketSellOrders, AssetsText.IncludeSellOrdersShort,        i.SellOrdersQty);
        From(g.IncludeContractsSelling, AssetsText.IncludeContractsSellingShort,  i.ContractsSellingQty);
        if (from.Count > 0) groups.Add(new(AssetsText.InvDetailFrom, from));

        if (_places is not null) groups.Add(_places);

        List<RowDetailLine> gap = [];
        if (i.Diff < 0)
        {
            if (i.MarketDiff is { } buy)   gap.Add(new(AssetsText.InvHeadBuy,    IskText.Exact(-buy)));
            if (i.BuildDiff  is { } build) gap.Add(new(AssetsText.InvHeadBuild,  IskText.Exact(-build)));
            if (i.Volume > 0)              gap.Add(new(AssetsText.ColItemVolume, $"{InvItemRow.FormatVolume(-i.VolumeDiff)} m³"));
        }
        if (gap.Count > 0) groups.Add(new(AssetsText.InvDetailFill, gap));
        return groups;
    }

    /// <summary>As many places as the panel names.</summary>
    private const int PlacesShown = 8;

    private async Task ReadDetailsAsync(RowDetailsViewModel details, InvItemRow item, InvGroupRow group)
    {
        try
        {
            // Off the UI thread, as the levels are read: SQLite answers on whatever thread asks.
            if (group.IncludeAssets && await Task.Run(() => _svc.PlacesOfAsync(group.Scope, group.LocationId, group.PackagedOnly, item.TypeId)) is { Count: > 0 } places)
            {
                if (!ReferenceEquals(Details, details)) return;
                List<RowDetailLine> lines = [.. places.Take(PlacesShown).Select(p => new RowDetailLine(p.Place, $"{p.Units:N0}"))];
                if (places.Count > PlacesShown) lines.Add(new(string.Format(AssetsText.InvTipShortMore, places.Count - PlacesShown), $"{places.Skip(PlacesShown).Sum(p => p.Units):N0}"));
                _places        = new(AssetsText.InvDetailWhere, lines);
                details.Groups = DetailsOf(item, group);
            }
            if (await Task.Run(() => _market.PricesInScopeAsync(group.Scope, group.LocationId, item.TypeId, RowDetailsViewModel.ChartDays)) is { } prices)
                details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errors.Log(nameof(InvLevelViewModel), nameof(ReadDetailsAsync), ex); }
    }

    private IReadOnlyList<InvItemRow> _selectedItemRows = [];
    /// <summary>Every highlighted item, across groups — set by the view, as the grid has no
    /// binding for its SelectedItems. What a send-to (buy orders, production queue) acts on.</summary>
    public IReadOnlyList<InvItemRow> SelectedItemRows
    {
        get => _selectedItemRows;
        set
        {
            _selectedItemRows = value;
            this.RaisePropertyChanged(nameof(AreItemRowsSelected));
            this.RaisePropertyChanged(nameof(AreRowsSelected));
        }
    }
    public bool AreItemRowsSelected => _selectedItemRows.Count > 0 || _selectedRow is InvItemRow;

    private IReadOnlyList<InvHeaderRow> _selectedHeaderRows = [];
    /// <summary>The highlighted groups and collections, set by the view as the items are. Each stands for everything
    /// under it where what is missing is asked for.</summary>
    public IReadOnlyList<InvHeaderRow> SelectedHeaderRows
    {
        get => _selectedHeaderRows;
        set
        {
            _selectedHeaderRows = value;
            this.RaisePropertyChanged(nameof(AreRowsSelected));
        }
    }
    public bool AreRowsSelected => AreItemRowsSelected || _selectedHeaderRows.Count > 0 || _selectedRow is InvHeaderRow;

    /// <summary>The highlighted items' types, once each; the current row when the view has not
    /// said.</summary>
    private List<int> SelectedTypeIds() =>
        _selectedItemRows.Count > 0 ? [.. _selectedItemRows.Select(r => r.TypeId).Distinct()]
        : _selectedRow is InvItemRow item ? [item.TypeId]
        : [];

    /// <summary>
    /// How many are missing of each item that is under its level, once for each item. ⚠️ One short in two groups is
    /// missing in both places: the two are added together, as the shopping list does. The same row reached twice, by
    /// itself and through its group, is one row.
    /// </summary>
    internal static List<(int TypeId, long Missing)> Missing(IEnumerable<InvItemRow> items) =>
        [.. items.DistinctBy(i => i.ItemId).Where(i => i.Diff < 0)
            .GroupBy(i => i.TypeId).Select(g => (g.Key, g.Sum(i => -i.Diff)))];

    private void QueueSelectedMissing()
    {
        List<InvItemRow>   items   = _selectedItemRows.Count > 0 || _selectedHeaderRows.Count > 0 ? [.. _selectedItemRows]
                                   : _selectedRow is InvItemRow item ? [item] : [];
        List<InvHeaderRow> headers = _selectedItemRows.Count > 0 || _selectedHeaderRows.Count > 0 ? [.. _selectedHeaderRows]
                                   : _selectedRow is InvHeaderRow header ? [header] : [];
        AddMissingToProductionQueue?.Invoke(Missing(items.Concat(headers.SelectMany(h => h.Items))));
    }

    /// <summary>What a group or a collection is short of, to the production queue.</summary>
    public void QueueMissing(InvHeaderRow header) => AddMissingToProductionQueue?.Invoke(Missing(header.Items));

    private string _statusText = CommonText.Loading;
    public string StatusText
    {
        get => _statusText;
        set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    // ── Commands ──────────────────────────────────────────────────────────────
    public ReactiveCommand<Unit, Unit> AddGroupCommand              { get; }
    public ReactiveCommand<Unit, Unit> AddCollectionCommand         { get; }
    public ReactiveCommand<Unit, Unit> DeleteSelectedItemCommand    { get; }
    public ReactiveCommand<Unit, Unit> RefreshCommand               { get; }
    public ReactiveCommand<Unit, Unit> AddFromFitCommand            { get; }
    public ReactiveCommand<Unit, Unit> AddFromMarketGroupCommand    { get; }
    public ReactiveCommand<Unit, Unit> AddFromBlueprintCommand      { get; }
    public ReactiveCommand<Unit, Unit> OpenInItemBrowserCommand     { get; }
    public ReactiveCommand<Unit, Unit> AddToStandingBuyOrdersCommand { get; }
    public ReactiveCommand<Unit, Unit> AddToProductionQueueCommand   { get; }
    public ReactiveCommand<Unit, Unit> AddMissingToProductionQueueCommand { get; }

    // ── Dialog delegates ──────────────────────────────────────────────────────
    public Func<IReadOnlyList<CollectionOption>, Task<InvGroupDialogResult?>>?              ShowAddGroupDialog        { get; set; }
    public Func<InvGroupRow, IReadOnlyList<CollectionOption>, Task<InvGroupDialogResult?>>? ShowEditGroupDialog       { get; set; }
    public Func<Task<AddItemDialogResult?>>?                                                ShowAddItemDialog          { get; set; }

    // File pickers belong to the view; the view model says which collection and what to call it.
    public Func<int, string, Task>? ExportCollection { get; set; }
    public Func<Task>?              ImportCollection { get; set; }

    public ReactiveCommand<Unit, Unit> ImportCollectionCommand { get; private set; } = null!;

    /// <summary>
    /// Writes a collection out. Called by the view once it has a stream from the save dialog.
    /// </summary>
    public Task ExportCollectionAsync(int collectionId, Stream output) =>
        _transfer.ExportAsync(collectionId, output);

    /// <summary>
    /// Reads a collection in, always as a new one, and reloads so it appears without a refresh.
    /// </summary>
    /// <remarks>
    /// Unlike every other mutation here, import writes its rows straight to the database rather
    /// than through the in-memory lists, so it is the one path that has to re-read them.
    /// <see cref="RefreshAllAsync"/> only updates availability on groups already loaded — it was
    /// what this called, and the imported collection stayed invisible until the next restart.
    /// </remarks>
    public async Task ImportCollectionAsync(Stream input)
    {
        try
        {
            var r = await _transfer.ImportAsync(input);
            await LoadGroupsAsync();
            await RefreshAllAsync();
            var rm     = AssetsText.ResourceManager;
            var groups = Plurals.Format(rm, nameof(AssetsText.InvGroupsOther), r.Groups);
            var items  = Plurals.Format(rm, nameof(AssetsText.InvItemsOther),  r.Items);
            StatusText = r.UnknownTypes > 0
                ? string.Format(AssetsText.StatusImportedSkipped, r.CollectionName, groups, items,
                      Plurals.Format(rm, nameof(AssetsText.ImportSkippedItemsOther), r.UnknownTypes))
                : string.Format(AssetsText.StatusImported, r.CollectionName, groups, items);
            DataChanges.Announce(DataArea.InventoryLevels);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(AssetsText.ErrImportFailed, ex.Message);
        }
    }
    public Func<Task<FitSelectorResult?>>?                                                  ShowFitSelectorDialog      { get; set; }
    public Func<Task<MarketGroupPickerResult?>>?                                            ShowMarketGroupPickerDialog { get; set; }
    public Func<Task<BlueprintPickerResult?>>?                                              ShowBlueprintPickerDialog  { get; set; }
    public Func<Task<string?>>?                                                             ShowAddCollectionDialog    { get; set; }
    public Func<string, Task<string?>>?                                                     ShowRenameCollectionDialog { get; set; }
    public Action<int, string>?                                                             OpenInItemBrowser          { get; set; }

    /// <param name="prefs">Required, and deliberately not optional like the rest. It was added as
    /// a trailing optional and wired to a property that is assigned later in the caller's
    /// constructor, so it silently arrived null and the saved expansion state never loaded or
    /// saved. Sitting among the required parameters, that cannot happen again.</param>
    public InvLevelViewModel(InvLevelService svc,
        GameData                          gameData,
        InvLevelCollectionTransfer        transfer,
        AppPreferencesService              prefs,
        MarketDetailsService              market,
        AppErrorLogger                    errors,
        BatchAddService?             batchSvc      = null,
        ProductionCalculatorService? prodCalc      = null,
        FittingsService?             fittings      = null,
        ObservableCollection<Character>?   characters   = null)
    {
        _svc          = svc;
        _market       = market;
        _errors       = errors;
        _gameData     = gameData;
        _prefs        = prefs;
        _transfer     = transfer;
        _batchSvc     = batchSvc;
        _prodCalc     = prodCalc;
        _fittings     = fittings;
        _characters   = characters;

        var hasGroups = this.WhenAnyValue(x => x.HasAnyGroup);
        AddGroupCommand              = ReactiveCommand.CreateFromTask(AddGroupAsync);
        AddCollectionCommand         = ReactiveCommand.CreateFromTask(AddCollectionAsync);
        ImportCollectionCommand      = ReactiveCommand.CreateFromTask(
            async () => { if (ImportCollection is not null) await ImportCollection(); });
        DeleteSelectedItemCommand    = ReactiveCommand.CreateFromTask(DeleteSelectedItemAsync,
            this.WhenAnyValue(x => x.IsItemRowSelected));
        RefreshCommand               = ReactiveCommand.CreateFromTask(RefreshAllAsync);
        AddFromFitCommand            = ReactiveCommand.CreateFromTask(AddFromFitInvokeAsync, hasGroups);
        AddFromMarketGroupCommand    = ReactiveCommand.CreateFromTask(AddFromMarketGroupAsync, hasGroups);
        AddFromBlueprintCommand      = ReactiveCommand.CreateFromTask(AddFromBlueprintAsync, hasGroups);
        OpenInItemBrowserCommand     = ReactiveCommand.Create(OpenSelectedInItemBrowser,
            this.WhenAnyValue(x => x.IsItemRowSelected));
        AddToStandingBuyOrdersCommand = ReactiveCommand.Create(
            () => { if (SelectedTypeIds() is { Count: > 0 } ids) AddToStandingBuyOrders?.Invoke(ids); },
            this.WhenAnyValue(x => x.AreItemRowsSelected));
        AddToProductionQueueCommand = ReactiveCommand.Create(
            () => { if (SelectedTypeIds() is { Count: > 0 } ids) AddToProductionQueue?.Invoke(ids); },
            this.WhenAnyValue(x => x.AreItemRowsSelected));
        AddMissingToProductionQueueCommand = ReactiveCommand.Create(QueueSelectedMissing,
            this.WhenAnyValue(x => x.AreRowsSelected));

        // ⚠️ Gated and labelled. Off until the tool is opened, because every view model is
        // built at launch; labelled because the error log otherwise cannot tell one periodic
        // refresh from another once it is on the UI thread.
        _life.Keep(Observable.Interval(TimeSpan.FromMinutes(1))
            .Where(_ => AutoRefreshEnabled)
            .ObserveOnUi("InvLevel.AutoRefresh")
            .SubscribeAsyncSafe(_ => RefreshAllAsync(), null, "InvLevel.AutoRefresh"));

        _ = InitAsync();
    }

    private bool _hasAnyGroup;
    public bool HasAnyGroup
    {
        get => _hasAnyGroup;
        private set => this.RaiseAndSetIfChanged(ref _hasAnyGroup, value);
    }

    // ── Public helpers for view code-behind ───────────────────────────────────

    public BatchAddService? GetBatchAddService() => _batchSvc;

    public Task<IReadOnlyList<InvTypeResult>> SearchTypesAsync(string text) =>
        _svc.SearchTypesAsync(text);

    public Task<IReadOnlyList<LocationOption>> SearchLocationsAsync(string scope, string text) =>
        _svc.SearchLocationsAsync(scope, text);

    // ── Initialization ────────────────────────────────────────────────────────

    private async Task InitAsync()
    {
        // The rows are named, and sorted, in the interface language; this runs at start, so wait
        // for the names once rather than sort by the English and keep that order.
        await SdeNames.EnsureLoadedAsync();
        await LoadGroupsAsync();
        await RefreshAllAsync();
    }

    private async Task LoadGroupsAsync()
    {
        var collections = await _svc.LoadCollectionsAsync();
        var groups      = await _svc.LoadGroupsAsync();

        _allCollections.Clear();
        _allGroups.Clear();
        _defaultCollRow = null;

        foreach (var c in collections)
            _allCollections.Add(MakeCollectionRow(c.Id, c.Name, isSynthetic: false));

        foreach (var g in groups)
        {
            var row = MakeGroupRow(g);
            var items = await _svc.LoadItemsAsync(g.Id);
            var typeIds = items.Select(i => i.TypeId).ToList();
            var meta    = await _svc.GetTypeMetaAsync(typeIds);
            foreach (var item in items)
            {
                var m = meta.GetValueOrDefault(item.TypeId,
                    new InvTypeMeta(item.TypeId.ToString(), 0, null, null));
                var itemRow = NewItemRow(item, m, g.Multiplier);
                row.AllItems.Add(itemRow);
            }
            SortItemsAlpha(row);
            _allGroups.Add(row);
        }

        // Create the synthetic Default collection if any group has null CollectionId
        if (_allGroups.Any(g => g.CollectionId == null))
            _defaultCollRow = MakeCollectionRow(null, AssetsText.DefaultCollection, isSynthetic: true);

        // Before the first rebuild, so the list is drawn folded as it was left rather than
        // opening everything and snapping shut a frame later.
        ApplyStoredExpansion();

        RebuildGridRows();
        HasAnyGroup = _allGroups.Count > 0;
        StatusText = Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.StatusGroupsLoadedOther), _allGroups.Count);
    }

    // ── Refresh (load available quantities from DB) ───────────────────────────

    private async Task RefreshAllAsync()
    {
        StatusText = AssetsText.StatusLoadingAvailability;
        int updated = 0;
        _counting = true;
        try
        {
            foreach (var groupRow in _allGroups)
            {
                await RefreshGroupAsync(groupRow);
                updated += groupRow.AllItems.Count;
            }
        }
        finally { _counting = false; }
        Headline = HeadlineOf([.. _allGroups.SelectMany(g => g.AllItems)]);
        StatusText = Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.StatusItemsUpdatedOther), updated, AppClock.LocalDateTime);
    }

    private async Task RefreshGroupAsync(InvGroupRow groupRow)
    {
        if (groupRow.AllItems.Count == 0) return;

        var group = new InvLevelGroup
        {
            Id                     = groupRow.GroupId,
            Scope                  = groupRow.Scope,
            LocationId             = groupRow.LocationId,
            IncludeAssets          = groupRow.IncludeAssets,
            IncludeIndustryJobs    = groupRow.IncludeIndustryJobs,
            IncludeMarketBuyOrders = groupRow.IncludeMarketBuyOrders,
            IncludeContractsBuying = groupRow.IncludeContractsBuying,
            IncludeMarketSellOrders = groupRow.IncludeMarketSellOrders,
            IncludeContractsSelling = groupRow.IncludeContractsSelling,
            // ⚠️ Carried too. Left out, a refresh of one group counted assembled hulls in a
            // packaged-only group until the next full load put them back out.
            PackagedOnly           = groupRow.PackagedOnly,
        };
        var typeIds = groupRow.AllItems.Select(r => r.TypeId).ToList();
        // ⚠️ Task.Run, not a bare await: SQLite has no real async I/O, so awaiting the service
        // directly runs the whole query on whatever thread called — and this is called from a
        // main-thread timer, which is how a background refresh froze the window for seconds.
        var avail   = await Task.Run(() => _svc.LoadAvailableAsync(group, typeIds));

        foreach (var itemRow in groupRow.AllItems)
        {
            var a = avail.GetValueOrDefault(itemRow.TypeId, new InvAvailability(0, 0, 0));
            itemRow.UpdateAvailable(a);
        }

        RefreshRowTints();
    }

    // ── Fit selector helpers ──────────────────────────────────────────────────

    public FitSelectorViewModel? CreateFitSelectorViewModel()
    {
        if (_fittings == null || _characters == null) return null;
        var groupOptions = _allGroups.Select(g => new FitGroupOption(g.GroupId, g.GroupName)).ToList();
        var preselectedId = _selectedRow switch
        {
            InvGroupRow g => g.GroupId,
            InvItemRow  i => i.GroupId,
            _             => groupOptions.Count > 0 ? groupOptions[0].GroupId : 0
        };
        return new FitSelectorViewModel(_fittings!, _gameData, _characters!, groupOptions, preselectedId);
    }

    private async Task AddFromFitInvokeAsync()
    {
        if (ShowFitSelectorDialog == null || _fittings == null) return;
        var result = await ShowFitSelectorDialog();
        if (result == null) return;
        await AddFromFitAsync(result);
    }

    private async Task AddFromFitAsync(FitSelectorResult result)
    {
        var groupRow = _allGroups.FirstOrDefault(g => g.GroupId == result.TargetGroupId);
        if (groupRow == null) return;

        var fitting  = result.Fitting;
        var items    = new Dictionary<int, int> { [fitting.ShipTypeId] = 1 };
        var skipFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Invalid", "Implant", "BoosterBay" };
        foreach (var item in fitting.Items)
        {
            if (skipFlags.Contains(item.Flag)) continue;
            items.TryGetValue(item.TypeId, out var q);
            items[item.TypeId] = q + item.Quantity;
        }

        await AddItemsToGroupAsync(groupRow, items, fitting.Name);
    }

    // ── Market group add ──────────────────────────────────────────────────────

    private async Task AddFromMarketGroupAsync()
    {
        if (ShowMarketGroupPickerDialog == null || _batchSvc == null) return;
        var pick = await ShowMarketGroupPickerDialog();
        if (pick == null) return;

        // Only ever said on screen, in the status line.
        var groupName = SdeNames.MarketGroup(pick.MarketGroupId, pick.GroupName);

        StatusText = string.Format(AssetsText.StatusLoadingItemsIn, groupName);
        var items = await _batchSvc.GetItemsInGroupTreeAsync(pick.MarketGroupId);

        if (items.Count == 0)
        {
            StatusText = string.Format(AssetsText.StatusNoPublishedItems, groupName);
            return;
        }

        if (items.Count > 100)
        {
            var confirmed = await ShowConfirmLargeGroupAsync(groupName, items.Count);
            if (!confirmed) { StatusText = AssetsText.StatusCancelled; return; }
        }

        var targetGroup = GetContextGroup();
        if (targetGroup == null) { StatusText = AssetsText.StatusNoGroupSelected; return; }

        await AddItemsToGroupAsync(targetGroup,
            items.ToDictionary(x => x.TypeId, _ => pick.TargetQty),
            groupName);
    }

    // ── Blueprint add ─────────────────────────────────────────────────────────

    private async Task AddFromBlueprintAsync()
    {
        if (ShowBlueprintPickerDialog == null || _prodCalc == null) return;
        var pick = await ShowBlueprintPickerDialog();
        if (pick == null) return;

        StatusText = AssetsText.StatusCalculatingMaterials;
        Dictionary<int, (long Qty, string Name)> mats;
        try
        {
            if (pick.WholeChain)
                mats = await _prodCalc.GetChainMaterialsAsync(
                    pick.ProductTypeId, pick.Runs, pick.ME, pick.ParkId);
            else
                mats = await _prodCalc.GetDirectMaterialsAsync(
                    pick.BlueprintTypeId, pick.Runs, pick.ME);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(AssetsText.ErrCalculation, ex.Message);
            return;
        }

        if (mats.Count == 0)
        {
            StatusText = AssetsText.StatusNoMaterials;
            return;
        }

        var targetGroup = GetContextGroup();
        if (targetGroup == null) { StatusText = AssetsText.StatusNoGroupSelected; return; }

        // ⚠️ Chain quantities are long; an inventory level is an int column in the rules
        // table. Clamped rather than cast, so an absurd plan produces a capped level instead
        // of a negative one.
        var itemsWithQty  = mats.ToDictionary(kv => kv.Key,
                                              kv => (int)Math.Clamp(kv.Value.Qty, 0, int.MaxValue));
        var nameOverrides = mats.ToDictionary(kv => kv.Key, kv => kv.Value.Name);
        // The label is only said in the status line, so it is named as the screen shows it.
        await AddItemsToGroupAsync(targetGroup, itemsWithQty,
            SdeNames.Type(pick.ProductTypeId, pick.ProductName), nameOverrides);
    }

    // ── Shared batch-add helper ───────────────────────────────────────────────

    private async Task AddItemsToGroupAsync(
        InvGroupRow groupRow,
        Dictionary<int, int> itemsWithQty,
        string label,
        Dictionary<int, string>? nameOverrides = null)
    {
        var existingIds = groupRow.AllItems.Select(i => i.TypeId).ToHashSet();
        var candidates  = itemsWithQty.Where(kv => !existingIds.Contains(kv.Key)).ToList();
        int alreadyIn   = itemsWithQty.Count - candidates.Count;

        if (candidates.Count == 0)
        {
            StatusText = string.Format(AssetsText.StatusAllItemsAlreadyIn, label);
            return;
        }

        // Fetch type metadata
        var nameOverridesMeta = nameOverrides ?? [];
        var typeIdsToFetch = candidates.Select(kv => kv.Key).Where(id => !nameOverridesMeta.ContainsKey(id)).ToList();
        var fetchedMeta = await _svc.GetTypeMetaAsync(typeIdsToFetch);

        int added = 0;
        int dupeInDb = 0;
        foreach (var (typeId, qty) in candidates)
        {
            var item = await _svc.AddItemAsync(groupRow.GroupId, typeId);
            if (item is null) { dupeInDb++; continue; }

            int target = Math.Max(1, qty);
            if (target != 1) await _svc.UpdateItemTargetAsync(item.Id, target);
            item.TargetQuantity = target;

            InvTypeMeta meta;
            if (fetchedMeta.TryGetValue(typeId, out var fm))
                meta = nameOverridesMeta.TryGetValue(typeId, out var nameOverride)
                    ? fm with { Name = nameOverride } : fm;
            else
                meta = new InvTypeMeta(nameOverridesMeta.GetValueOrDefault(typeId, string.Format(AssetsText.FallbackTypeName, typeId)), 0, null, null);

            var itemRow = NewItemRow(item, meta, groupRow.Multiplier);
            groupRow.AllItems.Add(itemRow);
            added++;
        }

        SortItemsAlpha(groupRow);
        if (groupRow.IsExpanded) RebuildGridRows();
        await RefreshGroupAsync(groupRow);

        int totalSkipped = alreadyIn + dupeInDb;
        StatusText = totalSkipped > 0
            ? Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.StatusItemsAddedSkippedOther), added, label, totalSkipped)
            : Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.StatusItemsAddedOther), added, label);
    }

    private async Task<bool> ShowConfirmLargeGroupAsync(string groupName, int count)
    {
        // Delegate to the view — the view wires this as a Func
        if (ShowConfirmLargeGroup != null)
            return await ShowConfirmLargeGroup(groupName, count);
        return true;
    }

    public Func<string, int, Task<bool>>? ShowConfirmLargeGroup { get; set; }

    /// <summary>Yes/no from the view, for the destructive things. True when there is no view
    /// wired — a headless caller has nobody to ask, and refusing every delete would be worse
    /// than doing what was requested.</summary>
    public Func<string, Task<bool>>? ShowConfirm { get; set; }

    private async Task<bool> ConfirmAsync(string message) =>
        ShowConfirm is null || await ShowConfirm(message);

    private InvGroupRow? GetContextGroup()
    {
        return _selectedRow switch
        {
            InvGroupRow      g => g,
            InvItemRow       i => _allGroups.FirstOrDefault(g => g.GroupId == i.GroupId),
            InvCollectionRow c => _allGroups.FirstOrDefault(g => g.CollectionId == c.CollectionId),
            _                  => _allGroups.Count > 0 ? _allGroups[0] : null
        };
    }

    // ── Group CRUD ────────────────────────────────────────────────────────────

    private IReadOnlyList<CollectionOption> GetCollectionOptions()
    {
        var opts = new List<CollectionOption> { new(null, AssetsText.DefaultCollectionOption) };
        opts.AddRange(_allCollections.Select(c => new CollectionOption(c.CollectionId, c.CollectionName)));
        return opts;
    }

    private async Task AddGroupAsync()
    {
        if (ShowAddGroupDialog is null) return;
        var result = await ShowAddGroupDialog(GetCollectionOptions());
        if (result is null) return;

        var g   = await _svc.AddGroupAsync(result);
        var row = MakeGroupRow(g);
        _allGroups.Add(row);
        HasAnyGroup = true;

        // Ensure the synthetic Default row exists if the group has no collection
        if (g.CollectionId == null && _defaultCollRow == null)
            _defaultCollRow = MakeCollectionRow(null, AssetsText.DefaultCollection, isSynthetic: true);

        RebuildGridRows();
        StatusText = string.Format(AssetsText.StatusGroupAdded, g.Name);
        DataChanges.Announce(DataArea.InventoryLevels);
    }

    private async Task EditGroupAsync(InvGroupRow row)
    {
        if (ShowEditGroupDialog is null) return;
        var result = await ShowEditGroupDialog(row, GetCollectionOptions());
        if (result is null) return;

        await _svc.UpdateGroupAsync(row.GroupId, result);
        row.GroupName    = result.Name;
        row.CollectionId = result.CollectionId;
        // Apply scope/location/includes to the row BEFORE touching Multiplier: the
        // Multiplier setter re-saves the whole group from the row's current state, so if
        // the row still held the old scope it would clobber the just-saved new scope in
        // the DB (the bug where scope changes reverted after restart).
        row.ApplyGroupData(result);
        row.Multiplier   = result.Multiplier;

        // Ensure/remove synthetic Default row based on whether any group is uncollected
        if (_allGroups.Any(g => g.CollectionId == null) && _defaultCollRow == null)
            _defaultCollRow = MakeCollectionRow(null, AssetsText.DefaultCollection, isSynthetic: true);
        else if (!_allGroups.Any(g => g.CollectionId == null))
            _defaultCollRow = null;

        RebuildGridRows();
        await RefreshGroupAsync(row);
        DataChanges.Announce(DataArea.InventoryLevels);
    }

    private async Task DeleteGroupAsync(InvGroupRow row)
    {
        // ⚠️ Asked before doing it, not offered as an undo afterwards. Delete sits inches from
        // Edit on the group line and takes the items with it; there is nothing to put back.
        var items    = row.AllItems.Count;
        var question = items == 0
            ? string.Format(AssetsText.ConfirmDeleteGroup, row.GroupName)
            : Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.ConfirmDeleteGroupItemsOther), items, row.GroupName);
        if (!await ConfirmAsync(question))
            return;

        await _svc.DeleteGroupAsync(row.GroupId);
        _allGroups.Remove(row);
        RebuildGridRows();
        StatusText = string.Format(AssetsText.StatusGroupDeleted, row.GroupName);
        DataChanges.Announce(DataArea.InventoryLevels);
    }

    // ── Item CRUD ─────────────────────────────────────────────────────────────

    private async Task AddItemToGroupAsync(InvGroupRow groupRow)
    {
        if (ShowAddItemDialog is null) return;
        var result = await ShowAddItemDialog();
        if (result is null) return;

        var item = await _svc.AddItemAsync(groupRow.GroupId, result.TypeId, result.TargetQty);
        if (item is null)
        {
            StatusText = string.Format(AssetsText.StatusAlreadyInGroup, SdeNames.Type(result.TypeId, result.TypeName));
            return;
        }

        var meta = (await _svc.GetTypeMetaAsync([result.TypeId]))
            .GetValueOrDefault(result.TypeId, new InvTypeMeta(result.TypeName, 0, null, null));
        var row = NewItemRow(item, meta, groupRow.Multiplier);
        groupRow.AllItems.Add(row);
        SortItemsAlpha(groupRow);

        if (groupRow.IsExpanded) RebuildGridRows();

        await RefreshGroupAsync(groupRow);
    }

    /// <summary>An item row wired to the tree: its delete, its picture, and its headers' bars.</summary>
    private InvItemRow NewItemRow(InvLevelItem item, InvTypeMeta meta, int groupMultiplier)
    {
        var row = new InvItemRow(item, meta, _svc, () => DeleteItemAsync(item.Id), groupMultiplier)
        {
            TargetChanged = RefreshRowTints,
        };
        _ = row.LoadIconAsync();
        return row;
    }

    private async Task DeleteItemAsync(int itemId)
    {
        await _svc.DeleteItemAsync(itemId);
        foreach (var g in _allGroups)
        {
            var r = g.AllItems.FirstOrDefault(i => i.ItemId == itemId);
            if (r is null) continue;
            g.AllItems.Remove(r);
            GridRows.Remove(r);
            break;
        }
        RefreshRowTints();
    }

    private async Task DeleteSelectedItemAsync()
    {
        if (_selectedRow is InvItemRow item)
            await DeleteItemAsync(item.ItemId);
    }

    /// <summary>Opens a new standing buy order on an item, the item filled in. Wired by the main window.</summary>
    public Action<IReadOnlyList<int>>? AddToStandingBuyOrders { get; set; }

    /// <summary>Puts an item in the Production Calculator's queue, after what is there. Wired by the main window.</summary>
    public Action<IReadOnlyList<int>>? AddToProductionQueue { get; set; }

    /// <summary>Puts items in the Production Calculator's queue at how many are missing; an empty list is told of too, so
    /// it can be said that nothing is. Wired by the main window.</summary>
    public Action<IReadOnlyList<(int TypeId, long Missing)>>? AddMissingToProductionQueue { get; set; }

    private void OpenSelectedInItemBrowser()
    {
        if (_selectedRow is InvItemRow item)
            OpenInItemBrowser?.Invoke(item.TypeId, item.TypeName);
    }

    // ── Grid helpers ──────────────────────────────────────────────────────────

    private InvGroupRow MakeGroupRow(InvLevelGroup g)
    {
        return new InvGroupRow(g,
            toggle:          () => ToggleGroup(g.Id),
            edit:            () => EditGroupAsync(GetGroupRow(g.Id)!),
            delete:          () => DeleteGroupAsync(GetGroupRow(g.Id)!),
            addItem:         () => AddItemToGroupAsync(GetGroupRow(g.Id)!),
            saveMultiplier:  v  => _svc.UpdateGroupAsync(g.Id,
                BuildResultFromRow(GetGroupRow(g.Id)!, v)));
    }

    private InvGroupRow? GetGroupRow(int id) => _allGroups.FirstOrDefault(r => r.GroupId == id);

    private void ToggleGroup(int groupId)
    {
        var row = GetGroupRow(groupId);
        if (row is null) return;
        row.IsExpanded = !row.IsExpanded;
        RebuildGridRows();
    }

    // ── Column sort ───────────────────────────────────────────────────────────

    private string? _sortProp;
    private bool    _sortDesc;

    public void SortByProperty(string propName)
    {
        _sortDesc = _sortProp == propName && !_sortDesc;
        _sortProp = propName;

        Func<InvItemRow, IComparable?>? key = propName switch
        {
            // By what the column shows, not the English behind it.
            "TypeName"       => r => r.DisplayName,
            "TargetQty"      => r => (IComparable?)r.TargetQty,
            "TargetTotal"    => r => (IComparable?)r.TargetTotal,
            "Available"      => r => (IComparable?)r.Available,
            "Diff"           => r => (IComparable?)r.Diff,
            "DiffPct"        => r => (IComparable?)r.DiffPct,
            "VolumeTarget"   => r => (IComparable?)r.VolumeTarget,
            "VolumeAvailable" => r => (IComparable?)r.VolumeAvailable,
            "VolumeDiff"     => r => (IComparable?)r.VolumeDiff,
            "MarketTarget"   => r => (IComparable?)r.MarketTarget,
            "MarketAvailable" => r => (IComparable?)r.MarketAvailable,
            "MarketDiff"     => r => (IComparable?)r.MarketDiff,
            "BuildDiff"      => r => (IComparable?)r.BuildDiff,
            "AssetsQty"      => r => (IComparable?)r.AssetsQty,
            "IndustryJobs"   => r => (IComparable?)r.IndustryJobsQty,
            "BuyOrders"      => r => (IComparable?)r.BuyOrdersQty,
            "Contracts"      => r => (IComparable?)r.ContractsQty,
            "SellOrders"     => r => (IComparable?)r.SellOrdersQty,
            "ContractsSelling" => r => (IComparable?)r.ContractsSellingQty,
            _                => null
        };
        if (key == null) return;

        foreach (var group in _allGroups)
        {
            var sorted = (_sortDesc
                ? group.AllItems.OrderByDescending(key)
                : group.AllItems.OrderBy(key)).ToList();
            group.AllItems.Clear();
            foreach (var item in sorted) group.AllItems.Add(item);
        }
        RebuildGridRows();
    }

    /// <summary>By the name the grid shows, in the reader's own collation (Chinese by pinyin).</summary>
    private static void SortItemsAlpha(InvGroupRow group)
    {
        var sorted = group.AllItems.OrderBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        group.AllItems.Clear();
        group.AllItems.AddRange(sorted);
    }

    /// <summary>
    /// Re-stripes the item rows in whatever order they are currently in.
    ///
    /// <para>Counted over item rows only. Collection and group headers carry their own colours and
    /// are what a reader uses to keep their place, so including them in the count would put two
    /// banded item rows side by side across a header and undo the point of the stripe.</para>
    ///
    /// <para>⚠️ Must be called again after sorting. Banding is positional, and the row that was
    /// second is not second once the grid is re-ordered — the view's sort handler calls this.</para>
    /// </summary>
    public void ApplyRowBanding()
    {
        var n = 0;
        foreach (var row in GridRows)
            if (row is InvItemRow item)
                item.IsAltRow = n++ % 2 == 1;
    }

    /// <summary>
    /// Rolls the items' cover up to each group's header bar, and to each collection's.
    ///
    /// <para>⚠️ Pushed rather than computed by the rows. An item knows how short it is and a group
    /// knows which items are its own, but only here is it known which groups belong to which
    /// collection — the collection row holds an id, not a list.</para>
    /// </summary>
    private void RefreshRowTints()
    {
        foreach (var g in _allGroups)
            g.SetCover(g.AllItems);

        List<InvItemRow> ItemsOf(int? collectionId) =>
            _allGroups.Where(g => g.CollectionId == collectionId).SelectMany(g => g.AllItems).ToList();

        foreach (var col in _allCollections)
            col.SetCover(ItemsOf(col.CollectionId));

        _defaultCollRow?.SetCover(ItemsOf(null));
        ShowPicked();

        if (!_counting) Headline = HeadlineOf([.. _allGroups.SelectMany(g => g.AllItems)]);
    }

    /// <summary>What is on hand is not all read yet, and until it is everything looks short.</summary>
    private bool _counting = true;

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What is missing over every group, and what it takes to fill it.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(List<InvItemRow> items)
    {
        if (items.Count == 0) return [];
        var missing = items.Where(i => i.Diff < 0).ToList();
        List<HeadlineFigure> figures =
        [
            new(AssetsText.InvHeadShort, $"{missing.Count:N0}", missing.Count == 0 ? FigureTone.Good : missing.Any(i => i.Severity >= 2) ? FigureTone.Bad : FigureTone.Warn)
                { Detail = string.Format(MarketText.HeadOfLimit, $"{items.Count:N0}") },
        ];
        void Cost(string caption, Func<InvItemRow, double?> diff)
        {
            var priced = missing.Select(diff).OfType<double>().ToList();
            if (priced.Count == 0) return;
            figures.Add(new(caption, IskText.Short(-priced.Sum()))
                { Tip = priced.Count < missing.Count ? string.Format(AssetsText.TipInvHeadNoPrice, missing.Count - priced.Count) : null });
        }
        Cost(AssetsText.InvHeadBuy,   i => i.MarketDiff);
        Cost(AssetsText.InvHeadBuild, i => i.BuildDiff);
        if (-missing.Sum(i => i.VolumeDiff) is > 0 and var volume)
            figures.Add(new(AssetsText.ColItemVolume, $"{InvItemRow.FormatVolume(volume)} m³"));
        return figures;
    }

    private void RebuildGridRows()
    {
        RefreshRowTints();

        var desired = new List<object>();

        void AddGroupWithItems(InvGroupRow g)
        {
            desired.Add(g);
            if (g.IsExpanded)
                foreach (var item in g.AllItems)
                    desired.Add(item);
        }

        // Real collections
        foreach (var col in _allCollections)
        {
            desired.Add(col);
            if (col.IsExpanded)
                foreach (var g in _allGroups.Where(g => g.CollectionId == col.CollectionId))
                    AddGroupWithItems(g);
        }

        // Synthetic "Default" for ungrouped groups
        if (_defaultCollRow != null)
        {
            desired.Add(_defaultCollRow);
            if (_defaultCollRow.IsExpanded)
                foreach (var g in _allGroups.Where(g => g.CollectionId == null))
                    AddGroupWithItems(g);
        }

        SyncGridRows(desired);
        ApplyRowBanding();
        PersistExpansion();
    }

    /// <summary>
    /// Brings <see cref="GridRows"/> to <paramref name="desired"/> with the fewest possible
    /// changes.
    ///
    /// <para>Clearing and refilling would be simpler, but a collection reset sends the DataGrid's
    /// scroll position back to the top — so adding one item to a group near the bottom of a long
    /// list threw the reader back to the first row every time. Individual inserts and removes
    /// leave the viewport where it was.</para>
    /// </summary>
    private void SyncGridRows(List<object> desired)
    {
        var wanted = new HashSet<object>(desired, ReferenceEqualityComparer.Instance);
        for (var i = GridRows.Count - 1; i >= 0; i--)
            if (!wanted.Contains(GridRows[i]))
                GridRows.RemoveAt(i);

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < GridRows.Count && ReferenceEquals(GridRows[i], desired[i])) continue;

            var at = IndexOfRow(desired[i], i);
            if (at >= 0) GridRows.Move(at, i);
            else         GridRows.Insert(i, desired[i]);
        }

        while (GridRows.Count > desired.Count)
            GridRows.RemoveAt(GridRows.Count - 1);
    }

    /// <summary>
    /// Reference-identity search, because rows are view models without value equality and
    /// <see cref="ObservableCollection{T}.IndexOf"/> would fall back to <c>Equals</c>.
    /// </summary>
    private int IndexOfRow(object row, int from)
    {
        for (var i = from; i < GridRows.Count; i++)
            if (ReferenceEquals(GridRows[i], row)) return i;
        return -1;
    }

    // ── Expansion state ───────────────────────────────────────────────────────
    //
    // Which groups and collections are folded shut is a view preference, not data, so it lives in
    // the local config rather than the group tables. Collapsed ids are stored rather than expanded
    // ones so that anything newly created — by this app or an import — starts open.

    // ⚠️ Local, not the shared preference table: what someone left collapsed on this screen is a
    // fact about this screen. Collapsing a group on the desktop used to collapse it on the laptop.
    private const string DefaultCollectionToken  = "default";

    private bool _expansionRestored;

    private void ApplyStoredExpansion()
    {
        var groups = Ids(UiState.Get(UiState.CollapsedGroups, _prefs) ?? "");
        foreach (var g in _allGroups)
            g.IsExpanded = !groups.Contains(g.GroupId.ToString());

        var colls = Ids(UiState.Get(UiState.CollapsedCollections, _prefs) ?? "");
        foreach (var c in _allCollections)
            c.IsExpanded = !colls.Contains(c.CollectionId!.Value.ToString());
        if (_defaultCollRow is not null)
            _defaultCollRow.IsExpanded = !colls.Contains(DefaultCollectionToken);

        _expansionRestored = true;

        static HashSet<string> Ids(string csv) =>
            new(csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private void PersistExpansion()
    {
        // Not before the stored state has been applied, or the first rebuild of a fresh load —
        // where everything still defaults to expanded — would overwrite what was saved.
        if (!_expansionRestored) return;

        var groups = string.Join(',', _allGroups.Where(g => !g.IsExpanded).Select(g => g.GroupId));

        var colls = _allCollections.Where(c => !c.IsExpanded)
                                   .Select(c => c.CollectionId!.Value.ToString())
                                   .ToList();
        if (_defaultCollRow is { IsExpanded: false }) colls.Add(DefaultCollectionToken);

        UiState.Set(UiState.CollapsedGroups,      groups);
        UiState.Set(UiState.CollapsedCollections, string.Join(',', colls));
    }

    private static InvGroupDialogResult BuildResultFromRow(InvGroupRow row, int? multiplierOverride = null) =>
        new(
            row.GroupName,
            row.Scope,
            row.LocationId,
            row.LocationName,
            row.IncludeAssets,
            row.IncludeIndustryJobs,
            row.IncludeMarketBuyOrders,
            row.IncludeContractsBuying,
            row.PackagedOnly,
            multiplierOverride ?? row.Multiplier,
            row.CollectionId,
            row.IncludeMarketSellOrders,
            row.IncludeContractsSelling);

    private InvCollectionRow MakeCollectionRow(int? collectionId, string name, bool isSynthetic)
    {
        IEnumerable<InvGroupRow> GetCollGroups() => collectionId.HasValue
            ? _allGroups.Where(g => g.CollectionId == collectionId)
            : _allGroups.Where(g => g.CollectionId == null);

        return new InvCollectionRow(collectionId, name, isSynthetic,
            toggle: () =>
            {
                var row = collectionId.HasValue
                    ? _allCollections.FirstOrDefault(c => c.CollectionId == collectionId)
                    : _defaultCollRow;
                if (row != null) { row.IsExpanded = !row.IsExpanded; RebuildGridRows(); }
            },
            rename: async () =>
            {
                if (isSynthetic || !collectionId.HasValue || ShowRenameCollectionDialog == null) return;
                var collRow = _allCollections.FirstOrDefault(c => c.CollectionId == collectionId);
                if (collRow == null) return;
                var newName = await ShowRenameCollectionDialog(collRow.CollectionName);
                if (newName == null) return;
                await _svc.RenameCollectionAsync(collectionId.Value, newName);
                collRow.CollectionName = newName;
            },
            export: async () =>
            {
                if (isSynthetic || !collectionId.HasValue || ExportCollection is null) return;
                var collRow = _allCollections.FirstOrDefault(c => c.CollectionId == collectionId);
                if (collRow == null) return;
                await ExportCollection(collectionId.Value, collRow.CollectionName);
            },
            delete: async () =>
            {
                if (isSynthetic || !collectionId.HasValue) return;
                var collRow = _allCollections.FirstOrDefault(c => c.CollectionId == collectionId);
                if (collRow == null) return;

                // The groups SURVIVE — DeleteCollectionAsync clears their CollectionId rather than
                // removing them, so they reappear under Default. Worth saying in the prompt: the
                // fear when deleting a folder is losing what is in it.
                var kept     = _allGroups.Count(g => g.CollectionId == collectionId.Value);
                var question = kept == 0
                    ? string.Format(AssetsText.ConfirmDeleteCollection, collRow.CollectionName)
                    : Plurals.Format(AssetsText.ResourceManager, nameof(AssetsText.ConfirmDeleteCollectionGroupsOther),
                                     kept, collRow.CollectionName, AssetsText.DefaultCollection);
                if (!await ConfirmAsync(question))
                    return;

                await _svc.DeleteCollectionAsync(collectionId.Value);
                foreach (var g in _allGroups.Where(g => g.CollectionId == collectionId.Value))
                    g.CollectionId = null;
                _allCollections.Remove(collRow);
                if (_allGroups.Any(g => g.CollectionId == null) && _defaultCollRow == null)
                    _defaultCollRow = MakeCollectionRow(null, AssetsText.DefaultCollection, isSynthetic: true);
                RebuildGridRows();
                StatusText = string.Format(AssetsText.StatusCollectionDeleted, collRow.CollectionName);
            },
            expandAll: () =>
            {
                foreach (var g in GetCollGroups()) g.IsExpanded = true;
                RebuildGridRows();
            },
            collapseAll: () =>
            {
                foreach (var g in GetCollGroups()) g.IsExpanded = false;
                RebuildGridRows();
            });
    }

    // ── Collection CRUD ───────────────────────────────────────────────────────

    private async Task AddCollectionAsync()
    {
        if (ShowAddCollectionDialog == null) return;
        var name = await ShowAddCollectionDialog();
        if (string.IsNullOrWhiteSpace(name)) return;

        var c    = await _svc.AddCollectionAsync(name.Trim());
        var row  = MakeCollectionRow(c.Id, c.Name, isSynthetic: false);
        _allCollections.Add(row);
        RebuildGridRows();
        StatusText = string.Format(AssetsText.StatusCollectionAdded, c.Name);
    }
}
