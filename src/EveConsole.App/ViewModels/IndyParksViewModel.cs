using Avalonia.Media.Imaging;
using System.Collections.ObjectModel;
using System.IO;
using System.Reactive;
using System.Reactive.Linq;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

// ── SDE rig option (loaded once from DB) ──────────────────────────────────────

public record SdeRigOption(int TypeId, string Name)
{
    /// <summary>
    /// The choice that empties a rig slot.
    ///
    /// <para>⚠️ A real entry in the list, not only the placeholder. The dropdown shows
    /// "— empty —" while nothing is chosen, but a placeholder cannot be picked, so once a slot
    /// held a rig there was no way back to empty. Saved as type 0, which is what an empty slot
    /// has always been stored as.</para>
    /// </summary>
    public static readonly SdeRigOption None = new(0, IndustryText.HintEmpty);

    /// <summary>The name the dropdown shows, in the interface language. Name stays English: which
    /// categories a rig bonuses is read from its English name (IndyRigMatching).</summary>
    public string DisplayName => SdeNames.Type(TypeId, Name);

    public override string ToString() => DisplayName;
}

// ── Rig slot (one of three per structure) ─────────────────────────────────────

public class RigSlotVm : ReactiveObject
{
    public int SlotIndex { get; }

    private IReadOnlyList<SdeRigOption> _availableRigs = [];
    public IReadOnlyList<SdeRigOption> AvailableRigs
    {
        get => _availableRigs;
        set => this.RaiseAndSetIfChanged(ref _availableRigs, value);
    }

    private SdeRigOption? _selected;
    public SdeRigOption? Selected
    {
        get => _selected;
        set
        {
            this.RaiseAndSetIfChanged(ref _selected, value);
            this.RaisePropertyChanged(nameof(HasRig));
            _ = LoadIconAsync();
        }
    }

    /// <summary>
    /// The fitted rig's icon, beside the dropdown.
    ///
    /// <para>A rig is a ComboBox selection, so its name is not a click target — the icon is what
    /// gives the fitted rig a way through to the Item Browser. Shown only when a rig is fitted:
    /// an empty slot has nothing to show and nothing to open.</para>
    /// </summary>
    public bool HasRig => _selected is { TypeId: > 0 };

    private Bitmap? _icon;
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }

    public void OpenRig() => EntityNavigator.Instance.Item(_selected?.TypeId ?? 0);

    private Task LoadIconAsync()
    {
        var id = _selected?.TypeId ?? 0;
        if (id <= 0) { Icon = null; return Task.CompletedTask; }

        return EveImageCache.GetAsync($"https://images.evetech.net/types/{id}/icon?size=32")
            .ContinueWith(t =>
            {
                var bmp = t.Result;
                // ⚠️ Guard against a stale load. The dropdown can change while this is in flight,
                // and a slower response must not paint over the newer selection.
                OnUi.Post(() => { if (_selected?.TypeId == id) Icon = bmp; });
            }, TaskScheduler.Default);
    }

    public RigSlotVm(int slotIndex, IReadOnlyList<SdeRigOption> rigs, SdeRigOption? selected = null)
    {
        SlotIndex = slotIndex;
        _availableRigs = rigs;
        _selected = selected;
        _ = LoadIconAsync();
    }
}

// ── Service module (zero or more per structure, no slot) ──────────────────────

/// <summary>One service module on a park structure. Unlike a rig it carries no slot index: the
/// game gives a structure several service slots but which one holds what changes nothing.</summary>
public class ServiceModuleVm(StructureVm owner, int typeId, string name) : ReactiveObject
{
    /// <summary>The structure it sits on. Carried here so the remove button can pass one object
    /// and still say which structure to take it off.</summary>
    public StructureVm Owner  { get; } = owner;
    public int         TypeId { get; } = typeId;
    public string      Name   { get; } = name;
    public string      DisplayName => SdeNames.Type(TypeId, Name);

    public bool HasItemLink => TypeId > 0 && Name.Length > 0;
    public void OpenItem() => EntityNavigator.Instance.Item(TypeId);
}

// ── Facility search hit ───────────────────────────────────────────────────────

/// <summary>One hit in a structure's facility search, as the list shows it. The pick is what a
/// link stores — the id and ESI's English; an NPC station is listed in the interface language, and
/// a player structure as its owner named it.</summary>
public sealed record FacilityResultVm(SdeStationResult Pick)
{
    public string DisplayName => SdeNames.Location(Pick.StationId, Pick.Name);
}

// ── What a structure is missing ───────────────────────────────────────────────

/// <summary>One line of a structure's gaps: what is missing and what that does to the numbers.</summary>
public sealed record StructureGapVm(ParkGap Gap, string Text)
{
    public bool   MustFix => Gap.MustFix;
    public string Mark    => MustFix ? "⚠" : "•";
    public string Tip     => MustFix ? IndustryText.TipGapMustFix : IndustryText.TipGapWorthChecking;
}

// ── Structure VM ──────────────────────────────────────────────────────────────

public class StructureVm : ReactiveObject
{
    public int Id { get; }
    public int ParkId { get; }

    private string _displayName;
    public string DisplayName
    {
        get => _displayName;
        set
        {
            this.RaiseAndSetIfChanged(ref _displayName, value);
            this.RaisePropertyChanged(nameof(NameText));
        }
    }

    /// <summary>
    /// The name box's text. A structure linked to an NPC station is named after the station, in
    /// ESI's English, and shows that name in the interface language; any other name is shown as it
    /// was typed or linked.
    ///
    /// <para>⚠️ Written back only while the name is editable — the box is locked while linked —
    /// so <see cref="DisplayName"/> stays the English the park saves, exports and is matched by.</para>
    /// </summary>
    public string NameText
    {
        get => RealStructureId is { } id && DisplayName == RealStructureName
            ? SdeNames.Location(id, DisplayName)
            : DisplayName;
        set { if (NameEditable) DisplayName = value; }
    }

    private string _structureTypeKey;
    public string StructureTypeKey
    {
        get => _structureTypeKey;
        set
        {
            this.RaiseAndSetIfChanged(ref _structureTypeKey, value);
            this.RaisePropertyChanged(nameof(StructureTypeLabel));
            this.RaisePropertyChanged(nameof(DisplayHeader));
            this.RaisePropertyChanged(nameof(IsNpcStation));
            this.RaisePropertyChanged(nameof(FittingEditable));
            this.RaisePropertyChanged(nameof(FittingSourceText));
            this.RaisePropertyChanged(nameof(TaxEditable));
            this.RaisePropertyChanged(nameof(TaxLockTip));
        }
    }

    /// <summary>An NPC station's facility tax is the game's, not an owner's.</summary>
    public bool TaxEditable => !IsNpcStation;

    public string? TaxLockTip => TaxEditable
        ? null
        : string.Format(IndustryText.TipNpcFixedTax, IndyParkStore.NpcFacilityTax);

    /// <summary>
    /// An NPC station takes no rigs and no service modules — its services are the station's own —
    /// so both are locked, and its service list is filled in from what the station offers.
    /// </summary>
    public bool IsNpcStation => _structureTypeKey == IndyParkStore.NpcStationKey;

    /// <summary>
    /// The linked facility's hull as a park type key, when the park has a key for it. Set by the
    /// loader; while set, the type is the facility's and cannot be chosen.
    /// </summary>
    private string? _linkedTypeKey;
    public string? LinkedTypeKey
    {
        get => _linkedTypeKey;
        set
        {
            this.RaiseAndSetIfChanged(ref _linkedTypeKey, value);
            this.RaisePropertyChanged(nameof(TypeEditable));
            this.RaisePropertyChanged(nameof(TypeLockTip));
        }
    }

    /// <summary>A linked facility names itself.</summary>
    public bool NameEditable => RealStructureId is null;

    public bool TypeEditable => LinkedTypeKey is null;

    public string? NameLockTip => NameEditable ? null : IndustryText.TipNameFromLink;

    public string? TypeLockTip => TypeEditable ? null : IndustryText.TipTypeFromLink;

    /// <summary>
    /// The type picker's entries: this card's own list, from
    /// <see cref="IndyParksViewModel.StructureTypeChoices"/>.
    ///
    /// <para>⚠️ One list per card, kept for the card's life, and the only one its picker and
    /// <see cref="StructureTypeLabel"/> read. The labels are the hulls' names in the interface
    /// language; a list built again once those had loaded would no longer equal the one the
    /// picker holds, and the picker would show nothing chosen.</para>
    /// </summary>
    public IReadOnlyList<Choice<string>> StructureTypeOptions { get; } = IndyParksViewModel.StructureTypeChoices();

    /// <summary>
    /// The type picker's choice, one of <see cref="StructureTypeOptions"/>; choosing one sets
    /// <see cref="StructureTypeKey"/>. Null for a key the list does not have.
    ///
    /// <para>⚠️ A choice, not the words shown. The picker used to hand back the displayed name
    /// and have it looked up again among the names — which a translated name need not match.</para>
    /// </summary>
    public Choice<string>? StructureTypeLabel
    {
        get => StructureTypeOptions.FirstOrDefault(o => o.Value == _structureTypeKey);
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            StructureTypeKey = value.Value;
        }
    }

    private string _systemName;
    public string SystemName
    {
        get => _systemName;
        set => this.RaiseAndSetIfChanged(ref _systemName, value);
    }

    private string _securityClass;
    public string SecurityClass
    {
        get => _securityClass;
        set
        {
            this.RaiseAndSetIfChanged(ref _securityClass, value);
            this.RaisePropertyChanged(nameof(SecurityLabel));
        }
    }

    /// <summary>The security picker's choice, one of <see cref="IndyParksViewModel.SecurityLabels"/>;
    /// choosing one sets <see cref="SecurityClass"/>, as the type picker does its key.</summary>
    public Choice<string>? SecurityLabel
    {
        get => IndyParksViewModel.SecurityLabels.FirstOrDefault(o => o.Value == _securityClass);
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            SecurityClass = value.Value;
        }
    }

    /// <summary>
    /// The solar system this structure is in, when that is known: the linked facility's own
    /// system, or the system <see cref="SystemName"/> names. Not stored — a system name is unique,
    /// so it is looked up.
    ///
    /// <para>While there is one, the security class is the system's and cannot be set by hand. It
    /// decides rig strength, and a hand-picked class that disagreed with the system would plan
    /// every job here with the wrong bonus.</para>
    /// </summary>
    private int? _systemId;
    public int? SystemId
    {
        get => _systemId;
        set
        {
            this.RaiseAndSetIfChanged(ref _systemId, value);
            this.RaisePropertyChanged(nameof(SecurityEditable));
            this.RaisePropertyChanged(nameof(SecurityLockTip));
        }
    }

    /// <summary>A linked facility decides its own system, so the name cannot be typed over.</summary>
    public bool SystemEditable => RealStructureId is null;

    /// <summary>Only while no linked facility or known system decides it.</summary>
    public bool SecurityEditable => RealStructureId is null && SystemId is null;

    // Why a field is locked, as its tooltip. Null while it is editable, so no tooltip shows.
    public string? SystemLockTip => SystemEditable
        ? null
        : IndustryText.TipSystemFromLink;

    public string? SecurityLockTip => SecurityEditable
        ? null
        : RealStructureId is not null
            ? IndustryText.TipSecurityFromLinkedSystem
            : IndustryText.TipSecurityFromSystem;

    private decimal _facilityTax = 1m;
    public decimal FacilityTax
    {
        get => _facilityTax;
        set => this.RaiseAndSetIfChanged(ref _facilityTax, value);
    }

    public ObservableCollection<RigSlotVm> RigSlots { get; } = new();

    /// <summary>Service modules on this structure. No slots: a park entry cares which services
    /// exist, not which hole each occupies.</summary>
    public ObservableCollection<ServiceModuleVm> Services { get; } = new();

    /// <summary>Candidates for the "add a service" picker, for this structure's hull.</summary>
    private IReadOnlyList<SdeRigOption> _availableServices = [];
    public IReadOnlyList<SdeRigOption> AvailableServices
    {
        get => _availableServices;
        set => this.RaiseAndSetIfChanged(ref _availableServices, value);
    }

    private SdeRigOption? _serviceToAdd;
    public SdeRigOption? ServiceToAdd
    {
        get => _serviceToAdd;
        set => this.RaiseAndSetIfChanged(ref _serviceToAdd, value);
    }

    /// <summary>
    /// True when the linked real structure's fitting is visible in our own assets.
    ///
    /// <para>⚠️ Rigs and services are then read-only here. The game is the authority for a
    /// structure we can see inside, so an edit made on this side would be reverted by the next
    /// sweep — offering it would be offering a change that silently undoes itself.</para>
    /// </summary>
    private bool _fittingFromAssets;
    public bool FittingFromAssets
    {
        get => _fittingFromAssets;
        set
        {
            this.RaiseAndSetIfChanged(ref _fittingFromAssets, value);
            this.RaisePropertyChanged(nameof(FittingEditable));
            this.RaisePropertyChanged(nameof(FittingSourceText));
        }
    }

    public bool FittingEditable => !_fittingFromAssets && !IsNpcStation;

    public string FittingSourceText =>
        IsNpcStation
            ? RealStructureId is null
                ? IndustryText.FittingNpcUnlinked
                : IndustryText.FittingNpcLinked
        : _fittingFromAssets
            ? IndustryText.FittingFromAssets
        : RealStructureId is null
            ? ""
            : IndustryText.FittingByHand;

    public string DisplayHeader => string.IsNullOrWhiteSpace(DisplayName)
        ? StructureTypeLabel?.Label ?? _structureTypeKey
        : NameText;

    // ── Link to a real in-game facility ──────────────────────────────────────
    // Set by hand: the user says which actual structure this park entry describes.
    // Nothing is inferred or name-matched. Without a link, industry jobs running at
    // that facility are reported as unknown rather than unrigged.

    private long? _realStructureId;
    public long? RealStructureId
    {
        get => _realStructureId;
        set
        {
            this.RaiseAndSetIfChanged(ref _realStructureId, value);
            this.RaisePropertyChanged(nameof(FacilityLinkText));
            this.RaisePropertyChanged(nameof(HasFacilityLink));
            this.RaisePropertyChanged(nameof(SystemEditable));
            this.RaisePropertyChanged(nameof(SecurityEditable));
            this.RaisePropertyChanged(nameof(SystemLockTip));
            this.RaisePropertyChanged(nameof(SecurityLockTip));
            this.RaisePropertyChanged(nameof(NameEditable));
            this.RaisePropertyChanged(nameof(NameLockTip));
            this.RaisePropertyChanged(nameof(NameText));
            this.RaisePropertyChanged(nameof(FittingSourceText));
        }
    }

    private string _realStructureName = "";
    public string RealStructureName
    {
        get => _realStructureName;
        set { this.RaiseAndSetIfChanged(ref _realStructureName, value); this.RaisePropertyChanged(nameof(FacilityLinkText)); this.RaisePropertyChanged(nameof(HasFacilityLink)); this.RaisePropertyChanged(nameof(NameText)); }
    }

    /// <summary>The linked facility's name as the card shows it: an NPC station's in the interface
    /// language, a player structure's as its owner named it. RealStructureName stays English.</summary>
    public string FacilityLinkText => RealStructureId is not { } id
        ? IndustryText.FacilityNotLinked
        : SdeNames.Location(id, RealStructureName);

    /// <summary>
    /// The linked facility, opened where it lives: an NPC station in the entity browser, a player
    /// structure in the Structure Browser.
    ///
    /// <para>⚠️ Decided on the id's magnitude rather than a lookup. That is sound in one
    /// direction and a convention in the other: <c>SdeStations.StationId</c> is an <c>int</c>, so
    /// anything above int range definitively cannot be an NPC station. Below it, station is the
    /// overwhelmingly likely answer — player structure ids are allocated far higher — but it is
    /// an assumption, and the cost of being wrong is opening the wrong browser, not bad data.</para>
    /// </summary>
    public bool HasFacilityLink => RealStructureId is > 0 && RealStructureName.Length > 0;

    public void OpenFacility()
    {
        if (RealStructureId is not > 0) return;
        if (RealStructureId.Value <= int.MaxValue)
            EntityNavigator.Instance.Entity(EntityKind.Station, RealStructureId.Value);
        else
            EntityNavigator.Instance.Structure(RealStructureId.Value);
    }

    /// <summary>Search results while picking; not persisted.</summary>
    public ObservableCollection<FacilityResultVm> FacilityResults { get; } = [];

    private string _facilitySearch = "";
    public string FacilitySearch
    {
        get => _facilitySearch;
        set => this.RaiseAndSetIfChanged(ref _facilitySearch, value);
    }

    /// <summary>
    /// This facility is the park's catch-all — where items no category assignment covers
    /// get planned, with no rig bonus. Exactly one facility per park carries it; checking
    /// one clears the rest. Stored as a single id on the park, so two cannot both be set.
    /// </summary>
    private bool _isDefaultFacility;
    public bool IsDefaultFacility
    {
        get => _isDefaultFacility;
        set => this.RaiseAndSetIfChanged(ref _isDefaultFacility, value);
    }

    // ── What is missing ──────────────────────────────────────────────────────

    private IReadOnlyList<StructureGapVm> _gaps = [];
    /// <summary>What isn't filled in, kept up as the fields change.</summary>
    public IReadOnlyList<StructureGapVm> Gaps { get => _gaps; private set => this.RaiseAndSetIfChanged(ref _gaps, value); }

    public bool HasMustFixGap => Gaps.Any(g => g.MustFix);

    private static readonly HashSet<string> GapFields =
        [nameof(DisplayName), nameof(StructureTypeKey), nameof(SystemId), nameof(SystemName), nameof(FacilityTax), nameof(RealStructureId)];

    private void FollowGaps()
    {
        PropertyChanged += (_, e) => { if (GapFields.Contains(e.PropertyName ?? "")) RefreshGaps(); };
        Services.CollectionChanged += (_, _) => RefreshGaps();
        RigSlots.CollectionChanged += (_, e) =>
        {
            foreach (var slot in e.NewItems?.OfType<RigSlotVm>() ?? [])
                slot.PropertyChanged += (_, c) => { if (c.PropertyName == nameof(RigSlotVm.HasRig)) RefreshGaps(); };
            RefreshGaps();
        };
        RefreshGaps();
    }

    private void RefreshGaps()
    {
        var empty = RigSlots.Count(r => !r.HasRig);
        var hulls = StructureTypeOptions.Where(o => o.Value != IndyParkStore.NpcStationKey).SelectMany(o => new[] { o.Value, o.Label });
        var found = ParkGaps.Of(new StructureFacts(StructureTypeKey, IndyParkStore.HasSystem(RealStructureId, SystemId, SystemName),
                                                   Services.Count, empty, RealStructureId, DisplayName, FacilityTax), hulls);
        var now = found.Select(g => new StructureGapVm(g, g.Kind switch
        {
            ParkGapKind.NoSystem   => IndustryText.GapNoSystem,
            ParkGapKind.NoServices => IndustryText.GapNoServices,
            ParkGapKind.StillNpc   => IndustryText.GapStillNpc,
            ParkGapKind.EmptyRigs  => string.Format(IndustryText.GapEmptyRigs, empty, RigSlots.Count),
            ParkGapKind.NotLinked  => IndustryText.GapNotLinked,
            _                      => IndustryText.GapNoTax,
        })).ToList();
        if (!now.SequenceEqual(Gaps)) Gaps = now;
    }

    public StructureVm(int id, int parkId, string displayName, string structureTypeKey,
                       string systemName, string securityClass, decimal facilityTax = 1m,
                       long? realStructureId = null, string realStructureName = "")
    {
        Id                 = id;
        ParkId             = parkId;
        _displayName       = displayName;
        _structureTypeKey  = structureTypeKey;
        _systemName        = systemName;
        _securityClass     = securityClass;
        _facilityTax       = facilityTax;
        _realStructureId   = realStructureId;
        _realStructureName = realStructureName;
        FollowGaps();
    }
}

// ── Category assignment row ───────────────────────────────────────────────────

public class CategoryAssignmentVm : ReactiveObject
{
    public string CategoryKey   { get; }
    public string CategoryLabel { get; }

    private IReadOnlyList<StructureVm?> _structureOptions = [];
    public IReadOnlyList<StructureVm?> StructureOptions
    {
        get => _structureOptions;
        set => this.RaiseAndSetIfChanged(ref _structureOptions, value);
    }

    private StructureVm? _selected;
    public StructureVm? Selected
    {
        get => _selected;
        set => this.RaiseAndSetIfChanged(ref _selected, value);
    }

    public CategoryAssignmentVm(string key, string label)
    {
        CategoryKey   = key;
        CategoryLabel = label;
    }
}

// ── Item exception row ────────────────────────────────────────────────────────

public class ItemExceptionVm : ReactiveObject
{
    public int    Id       { get; }
    public int    TypeId   { get; }
    public string TypeName { get; }
    public string DisplayName => SdeNames.Type(TypeId, TypeName);

    private IReadOnlyList<StructureVm?> _structureOptions = [];
    public IReadOnlyList<StructureVm?> StructureOptions
    {
        get => _structureOptions;
        set => this.RaiseAndSetIfChanged(ref _structureOptions, value);
    }

    private StructureVm? _selected;
    public StructureVm? Selected
    {
        get => _selected;
        set => this.RaiseAndSetIfChanged(ref _selected, value);
    }

    public ItemExceptionVm(int id, int typeId, string typeName)
    {
        Id       = id;
        TypeId   = typeId;
        TypeName = typeName;
    }
}

// ── Item search result ────────────────────────────────────────────────────────

public record ItemSearchResult(int TypeId, string Name)
{
    /// <summary>The name the results show, in the interface language. Name stays English: it is
    /// what an item exception stores.</summary>
    public string DisplayName => SdeNames.Type(TypeId, Name);

    public override string ToString() => DisplayName;
}

// ── Park list entry ───────────────────────────────────────────────────────────

public class IndyParkListItem : ReactiveObject
{
    public int Id { get; }

    private string _name;
    public string Name
    {
        get => _name;
        set => this.RaiseAndSetIfChanged(ref _name, value);
    }

    private bool _isDefault;
    public bool IsDefault
    {
        get => _isDefault;
        set => this.RaiseAndSetIfChanged(ref _isDefault, value);
    }

    private bool _hasGap;
    /// <summary>A structure of the park has a gap that makes costs or jobs wrong.</summary>
    public bool HasGap
    {
        get => _hasGap;
        set => this.RaiseAndSetIfChanged(ref _hasGap, value);
    }

    public IndyParkListItem(int id, string name, bool isDefault = false)
    {
        Id = id; _name = name; _isDefault = isDefault;
    }
    public override string ToString() => Name;
}

// ── Main ViewModel ────────────────────────────────────────────────────────────

public class IndyParksViewModel : ReactiveObject
{
    // ── Predefined data ───────────────────────────────────────────────────

    /// <summary>
    /// The structure type picker: the key a park structure saves, and the name shown — a hull by
    /// its name in the game, in the interface language.
    ///
    /// <para>Built fresh for each structure card (<see cref="StructureVm.StructureTypeOptions"/>)
    /// rather than held once: a list made at start would be made before the names had loaded, and
    /// show English for the rest of the run.</para>
    /// </summary>
    public static IReadOnlyList<Choice<string>> StructureTypeChoices() =>
    [
        Hull("raitaru", "Raitaru"),
        Hull("azbel",   "Azbel"),
        Hull("sotiyo",  "Sotiyo"),
        Hull("athanor", "Athanor"),
        Hull("tatara",  "Tatara"),
        new(IndyParkStore.NpcStationKey, IndustryText.StructureTypeNpcStation),
    ];

    private static Choice<string> Hull(string key, string english) =>
        new(key, SdeNames.Type(IndyBulkAddService.TypeIdForKey(key), english));

    /// <summary>The security picker: the class a park structure saves, which sets its rig
    /// strength, and the words shown.</summary>
    public static readonly IReadOnlyList<Choice<string>> SecurityLabels =
    [
        new("highsec",  IndustryText.SecurityHighSec),
        new("lowsec",   IndustryText.SecurityLowSec),
        new("nullsec",  IndustryText.SecurityNullSec),
        new("wormhole", IndustryText.SecurityWormhole),
    ];

    // ── Pre-loaded rig options per structure type ─────────────────────────

    private readonly Dictionary<string, IReadOnlyList<SdeRigOption>> _rigsByType = new();
    private IReadOnlyList<SdeRigOption> _services = [];

    // ── Parks list ────────────────────────────────────────────────────────

    public ObservableCollection<IndyParkListItem> Parks { get; } = new();

    private IndyParkListItem? _selectedPark;
    public IndyParkListItem? SelectedPark
    {
        get => _selectedPark;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedPark, value);
            _ = LoadParkDetailAsync(value?.Id);
        }
    }

    // ── Park details ──────────────────────────────────────────────────────

    private string _parkName = "";
    public string ParkName
    {
        get => _parkName;
        set => this.RaiseAndSetIfChanged(ref _parkName, value);
    }

    public ObservableCollection<StructureVm>          Structures       { get; } = new();
    public ObservableCollection<CategoryAssignmentVm> Assignments      { get; } = new();
    public ObservableCollection<ItemExceptionVm>      ItemExceptions   { get; } = new();
    public ObservableCollection<ItemSearchResult>     ItemSearchResults { get; } = new();

    private string _itemSearchText = "";
    public string ItemSearchText
    {
        get => _itemSearchText;
        set => this.RaiseAndSetIfChanged(ref _itemSearchText, value);
    }

    // ── Commands ──────────────────────────────────────────────────────────

    public ReactiveCommand<Unit, Unit>             AddParkCommand             { get; }
    public ReactiveCommand<Unit, Unit>             DeleteParkCommand           { get; }
    public ReactiveCommand<Unit, Unit>             SetDefaultParkCommand       { get; }
    public ReactiveCommand<Unit, Unit>             AddStructureCommand         { get; }
    public ReactiveCommand<Unit, Unit>             AddAllInSystemCommand       { get; }
    public ReactiveCommand<Unit, Unit>             AutoAssignCommand           { get; }
    public ReactiveCommand<StructureVm, Unit>      RemoveStructureCommand      { get; }
    public ReactiveCommand<StructureVm, Unit>      SaveStructureCommand        { get; }
    public ReactiveCommand<StructureVm, Unit>      SearchFacilityCommand       { get; }
    public ReactiveCommand<SdeStationResult, Unit> LinkFacilityCommand         { get; }
    public ReactiveCommand<StructureVm, Unit>      UnlinkFacilityCommand       { get; }
    public ReactiveCommand<ItemSearchResult, Unit> AddItemExceptionCommand     { get; }
    public ReactiveCommand<ItemExceptionVm, Unit>  RemoveItemExceptionCommand  { get; }
    public ReactiveCommand<StructureVm, Unit>      AddServiceCommand           { get; }
    public ReactiveCommand<ServiceModuleVm, Unit>  RemoveServiceCommand        { get; }

    // ── Private ───────────────────────────────────────────────────────────

    private readonly IndyParkStore _store;
    private readonly GameData      _gameData;
    private bool _suppressSave;

    // ── Constructor ───────────────────────────────────────────────────────

    /// <summary>Used only to search real stations and structures for the facility link.
    /// Optional so the designer and any test construction still work.</summary>
    private readonly CorpActivityService? _corpActivity;
    private readonly AppErrorLogger?      _errorLogger;

    /// <summary>Pushes hand-entered fittings through to the linked structure. Optional for the
    /// same reason as the two above — without it, edits simply stay on this side.</summary>
    private readonly IndyStructureLinkService? _indyLink;
    private readonly IndyBulkAddService?       _bulkAdd;

    /// <summary>Asks ESI about the structures an imported park links to. Optional like the rest:
    /// without it the import still stands up the rows, and the next structure sweep resolves
    /// them.</summary>
    private readonly EsiPollingService?        _polling;

    /// <summary>The Compare tab: the same items built in every park, side by side. Set by MainWindow.</summary>
    public ParkComparisonViewModel? Compare { get; set; }

    public IndyParksViewModel(IndyParkStore store,
                              GameData gameData,
                              CorpActivityService? corpActivity = null,
                              AppErrorLogger? errorLogger = null,
                              IndyStructureLinkService? indyLink = null,
                              IndyBulkAddService? bulkAdd = null,
                              EsiPollingService? polling = null)
    {
        _store        = store;
        _gameData     = gameData;
        _corpActivity = corpActivity;
        _errorLogger  = errorLogger;
        _indyLink     = indyLink;
        _bulkAdd      = bulkAdd;
        _polling      = polling;

        AddParkCommand            = ReactiveCommand.CreateFromTask(AddParkAsync);
        DeleteParkCommand         = ReactiveCommand.CreateFromTask(DeleteParkAsync);
        SetDefaultParkCommand     = ReactiveCommand.CreateFromTask(SetDefaultParkAsync);
        AddStructureCommand       = ReactiveCommand.CreateFromTask(AddStructureAsync);
        AddAllInSystemCommand     = ReactiveCommand.CreateFromTask(AddAllInSystemAsync);
        AutoAssignCommand         = ReactiveCommand.CreateFromTask(AutoAssignAsync);
        RemoveStructureCommand    = ReactiveCommand.CreateFromTask<StructureVm>(RemoveStructureAsync);
        SaveStructureCommand      = ReactiveCommand.CreateFromTask<StructureVm>(SaveStructureAsync);
        SearchFacilityCommand     = ReactiveCommand.CreateFromTask<StructureVm>(SearchFacilityAsync);
        LinkFacilityCommand       = ReactiveCommand.CreateFromTask<SdeStationResult>(LinkFacilityAsync);
        UnlinkFacilityCommand     = ReactiveCommand.CreateFromTask<StructureVm>(UnlinkFacilityAsync);
        AddItemExceptionCommand   = ReactiveCommand.CreateFromTask<ItemSearchResult>(AddItemExceptionAsync);
        RemoveItemExceptionCommand = ReactiveCommand.CreateFromTask<ItemExceptionVm>(RemoveItemExceptionAsync);
        AddServiceCommand         = ReactiveCommand.CreateFromTask<StructureVm>(AddServiceAsync);
        RemoveServiceCommand      = ReactiveCommand.CreateFromTask<ServiceModuleVm>(
                                        s => RemoveServiceAsync(s.Owner, s));

        // ⚠️ A ReactiveCommand that throws does not merely fail that click — the exception breaks
        // its observable pipeline and the command is dead for the rest of the session, silently.
        // Deleting a park did exactly that: one "database is locked" while the pollers were busy,
        // and the button stopped responding entirely, which reads as a hang rather than an error.
        // Observing ThrownExceptions keeps the pipeline alive and puts the reason in the log.
        foreach (var thrown in new[]
                 {
                     AddParkCommand.ThrownExceptions,          DeleteParkCommand.ThrownExceptions,
                     SetDefaultParkCommand.ThrownExceptions,   AddStructureCommand.ThrownExceptions,
                     AddAllInSystemCommand.ThrownExceptions,   AutoAssignCommand.ThrownExceptions,
                     RemoveStructureCommand.ThrownExceptions,  SaveStructureCommand.ThrownExceptions,
                     SearchFacilityCommand.ThrownExceptions,   LinkFacilityCommand.ThrownExceptions,
                     UnlinkFacilityCommand.ThrownExceptions,   AddItemExceptionCommand.ThrownExceptions,
                     RemoveItemExceptionCommand.ThrownExceptions, AddServiceCommand.ThrownExceptions,
                     RemoveServiceCommand.ThrownExceptions,
                 })
            thrown.Subscribe(ex => _errorLogger?.Log(nameof(IndyParksViewModel), "command", ex));

        // ⚠️ The park is taken when the name changes, not when the save fires half a second later,
        // and a name the loader puts in the box is not a rename at all. Taking both at save time
        // let a quick click to another park write the first park's name into the second.
        // Throttled per park, so a rename just before switching still saves.
        this.WhenAnyValue(x => x.ParkName)
            .Skip(1)
            .Where(_ => !_suppressSave && _selectedPark is not null)
            .Select(name => (ParkId: _selectedPark!.Id, Name: name))
            .GroupBy(p => p.ParkId)
            .SelectMany(park => park.Throttle(TimeSpan.FromMilliseconds(500)))
            .SubscribeAsyncSafe(p => SaveParkNameAsync(p.ParkId, p.Name), _errorLogger, "IndyParks.SaveParkName");

        this.WhenAnyValue(x => x.ItemSearchText)
            .Throttle(TimeSpan.FromMilliseconds(300))
            .SubscribeAsyncSafe(text => SearchItemsAsync(text), _errorLogger, "IndyParks.SearchItems");

        _ = LoadParksAsync();
    }

    // ── Rig loading ───────────────────────────────────────────────────────

    private async Task LoadFittingOptionsAsync()
    {
        var options = await _store.FittingOptionsAsync();
        foreach (var (key, rigs) in options.RigsByHull)
            _rigsByType[key] = [.. rigs.Select(r => new SdeRigOption(r.TypeId, r.Name))];
        _services = [.. options.Services.Select(s => new SdeRigOption(s.TypeId, s.Name))];
    }

    /// <summary>The service modules a hull can take, by the name shown. Sorted when asked for
    /// rather than when loaded, which is at start, before the names have.</summary>
    public IReadOnlyList<SdeRigOption> GetServicesForType(string structureTypeKey)
        => structureTypeKey == IndyParkStore.NpcStationKey ? [] : ByShownName(_services);

    private static List<SdeRigOption> ByShownName(IEnumerable<SdeRigOption> options)
        => [.. options.OrderBy(o => o.DisplayName, StringComparer.CurrentCulture)];

    /// <summary>The rigs a hull can fit, led by <see cref="SdeRigOption.None"/> so that a fitted
    /// slot can be emptied again, then by the name shown. A hull that fits no rigs gets no list at
    /// all.</summary>
    public IReadOnlyList<SdeRigOption> GetRigsForType(string structureTypeKey)
        => _rigsByType.TryGetValue(structureTypeKey, out var rigs) && rigs.Count > 0
            ? [SdeRigOption.None, .. ByShownName(rigs)]
            : [];

    // ── Park list ─────────────────────────────────────────────────────────

    /// <summary>Asks before a park or a structure is deleted; set by the view, which has the
    /// window a dialog needs. Returns true to go ahead.</summary>
    public Func<string, Task<bool>>? ConfirmDelete { get; set; }

    private async Task LoadParksAsync()
    {
        // First: a park on screen offers them.
        await LoadFittingOptionsAsync();
        var parks = await _store.ListAsync();
        var gaps  = await _store.IncompleteAsync();
        await OnUi.InvokeAsync(() =>
        {
            Parks.Clear();
            foreach (var p in parks)
                Parks.Add(new IndyParkListItem(p.Id, p.Name, p.IsDefault) { HasGap = gaps.Contains(p.Id) });
            if (Parks.Count > 0)
                SelectedPark = Parks[0];
        });
    }

    private async Task AddParkAsync()
    {
        var park = await _store.AddAsync(IndustryText.DefaultParkName);

        var item = new IndyParkListItem(park.Id, park.Name, park.IsDefault);
        await OnUi.InvokeAsync(() =>
        {
            Parks.Add(item);
            SelectedPark = item;
        });
    }

    private async Task DeleteParkAsync()
    {
        if (_selectedPark is null) return;
        var id   = _selectedPark.Id;
        var name = _selectedPark.Name;

        var (structureCount, heir) = await _store.DeletionOfAsync(id);

        // A whole sentence for each case, a paragraph apiece: the park, what goes with it, and
        // which park becomes the default.
        var goesWithIt = structureCount > 0
            ? Plurals.Format(IndustryText.ResourceManager, nameof(IndustryText.ConfirmDeleteParkStructuresOther),
                             structureCount)
            : IndustryText.ConfirmDeleteParkNoStructures;
        var question = string.Format(IndustryText.ConfirmDeletePark, name) + "\n\n" + goesWithIt
                     + (heir is not null ? "\n\n" + string.Format(IndustryText.ConfirmDeleteParkNewDefault, heir.Name) : "");

        if (ConfirmDelete is not null && !await ConfirmDelete(question))
            return;

        await _store.DeleteAsync(id, heir?.Id);

        await OnUi.InvokeAsync(() =>
        {
            var item = Parks.FirstOrDefault(p => p.Id == id);
            if (item is not null) Parks.Remove(item);

            if (heir is not null)
                foreach (var p in Parks) p.IsDefault = p.Id == heir.Id;

            SelectedPark = Parks.FirstOrDefault(p => p.Id == heir?.Id) ?? Parks.FirstOrDefault();
        });
    }

    private async Task SetDefaultParkAsync()
    {
        if (_selectedPark is null) return;
        var id = _selectedPark.Id;

        if (!await _store.SetDefaultAsync(id)) return;

        await OnUi.InvokeAsync(() =>
        {
            foreach (var item in Parks)
                item.IsDefault = item.Id == id;
        });
    }

    // ── Park detail ───────────────────────────────────────────────────────

    /// <summary>
    /// The newest park load. Each load takes a number, and only the newest may put its park on
    /// screen.
    ///
    /// <para>⚠️ Loads overlap when parks are clicked through quickly, and they do not finish in
    /// the order they started. Without this an older, slower load could paint its park over the
    /// one now selected — its structures, and its name in the box, where the next save wrote it
    /// into the selected park.</para>
    /// </summary>
    private int _parkLoadSeq;

    private async Task LoadParkDetailAsync(int? parkId)
    {
        var seq = Interlocked.Increment(ref _parkLoadSeq);

        if (parkId is null)
        {
            await OnUi.InvokeAsync(() =>
            {
                if (seq != Volatile.Read(ref _parkLoadSeq)) return;
                _suppressSave = true;
                ParkName = "";
                Structures.Clear();
                Assignments.Clear();
                _suppressSave = false;
            });
            return;
        }

        var id = parkId.Value;

        // The first park loads as the app starts. Its rigs, services, hulls and item exceptions
        // show their names in the interface language, and the hull pickers are built with theirs,
        // so the names are waited for — once — rather than shown in English.
        await SdeNames.EnsureLoadedAsync();

        var detail = await _store.LoadAsync(id);
        if (detail is null) return;
        var park = detail.Park;

        await OnUi.InvokeAsync(() =>
        {
            // A park clicked since this load began has its own load coming; this one is stale.
            if (seq != Volatile.Read(ref _parkLoadSeq)) return;

            _suppressSave = true;

            ParkName = park.Name;
            Structures.Clear();

            foreach (var structure in detail.Structures)
            {
                var s  = structure.Row;
                var vm = BuildStructureVm(s);
                vm.SystemId      = structure.SystemId;
                vm.LinkedTypeKey = structure.LinkedTypeKey;
                var availableRigs = GetRigsForType(s.StructureTypeKey);
                for (int slot = 0; slot < IndyParkStore.RigSlots; slot++)
                {
                    var saved = structure.Rigs.FirstOrDefault(r => r.SlotIndex == slot);
                    var selectedRig = saved is null ? null
                        : availableRigs.FirstOrDefault(r => r.TypeId == saved.RigTypeId);
                    vm.RigSlots.Add(new RigSlotVm(slot, availableRigs, selectedRig));
                }

                vm.AvailableServices = GetServicesForType(s.StructureTypeKey);
                foreach (var module in structure.Services
                             .Select(x => new ServiceModuleVm(
                                 vm, x.TypeId, x.Name ?? string.Format(IndustryText.ServiceTypeNumbered, x.TypeId)))
                             .OrderBy(m => m.DisplayName, StringComparer.CurrentCulture))
                    vm.Services.Add(module);

                vm.FittingFromAssets = structure.FittingFromAssets;

                WireStructureVm(vm);
                Structures.Add(vm);
            }

            // Exactly one facility carries the catch-all. Fall back to the first when the
            // park has none recorded — parks predating this setting, and every park whose
            // default facility was since deleted, would otherwise plan unclassified items
            // with no structure at all.
            var marked = Structures.FirstOrDefault(v => v.Id == park.DefaultStructureId)
                      ?? Structures.FirstOrDefault();
            foreach (var v in Structures) v.IsDefaultFacility = ReferenceEquals(v, marked);
            if (marked is not null && park.DefaultStructureId != marked.Id)
                _ = _store.SetDefaultStructureAsync(id, marked.Id);

            RebuildAssignments(detail.Assignments);
            RebuildItemExceptions(detail.Exceptions);

            _suppressSave = false;
            MarkPark(id);
        });
    }

    /// <summary>Puts the mark on the park whose structures are on screen, or takes it off.</summary>
    private void MarkPark(int parkId)
    {
        // While a park loads, the structures on screen are the last one's or only some of its own.
        if (_suppressSave || Structures.Any(s => s.ParkId != parkId)) return;
        if (Parks.FirstOrDefault(p => p.Id == parkId) is { } park) park.HasGap = Structures.Any(s => s.HasMustFixGap);
    }

    private StructureVm BuildStructureVm(IndyStructure s)
        => new(s.Id, s.ParkId, s.DisplayName, s.StructureTypeKey, s.SystemName, s.SecurityClass,
               s.FacilityTax, s.RealStructureId, s.RealStructureName);

    /// <summary>
    /// Looks up what was typed or picked in a structure's system box. A real system brings its
    /// own spelling and security class, and locks the class; anything else unlocks it.
    /// </summary>
    private async Task ResolveTypedSystemAsync(StructureVm vm, string? name)
    {
        // A linked facility's system comes from the facility, not from the box.
        if (vm.RealStructureId is not null) return;

        var text = name?.Trim() ?? "";
        var hit  = await _store.FindSystemAsync(text);

        await OnUi.InvokeAsync(() =>
        {
            // ⚠️ The box may have moved on while this was being looked up; an answer for older
            // text must not lock the class for newer.
            if (!string.Equals((vm.SystemName ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase)) return;

            vm.SystemId = hit?.SystemId;
            if (hit is null) return;

            if (vm.SystemName != hit.Name) vm.SystemName = hit.Name;
            vm.SecurityClass = hit.SecurityClass;
        });
    }

    /// <summary>Which structure the visible search results belong to. The results list
    /// renders search hits, so the pick alone can't say what it links to.</summary>
    private StructureVm? _facilitySearchTarget;

    /// <summary>Search real stations and structures for the facility link. Reuses the
    /// same helper the standing-project and standing-buy-order dialogs use, so NPC
    /// stations, player structures and corp structures are all reachable.</summary>
    public async Task SearchFacilityAsync(StructureVm vm)
    {
        // Only one result list is meaningful at a time; clear any other structure's.
        if (_facilitySearchTarget is not null && !ReferenceEquals(_facilitySearchTarget, vm))
            _facilitySearchTarget.FacilityResults.Clear();
        _facilitySearchTarget = vm;

        var text = vm.FacilitySearch?.Trim() ?? "";
        vm.FacilityResults.Clear();
        if (text.Length < 2 || _corpActivity is null) return;

        try
        {
            // In the order of the names shown; the pick carries the English the link stores.
            foreach (var r in (await _corpActivity.SearchSdeStationsAsync(text))
                         .Select(r => new FacilityResultVm(r))
                         .OrderBy(r => r.DisplayName, StringComparer.CurrentCulture))
                vm.FacilityResults.Add(r);
        }
        catch (Exception ex) { _errorLogger?.Log(nameof(IndyParksViewModel), "SearchFacility", ex); }
    }

    public async Task LinkFacilityAsync(SdeStationResult pick)
    {
        var vm = _facilitySearchTarget;
        if (vm is null) return;

        vm.RealStructureId   = pick.StationId;
        vm.RealStructureName = pick.Name;
        vm.FacilityResults.Clear();
        vm.FacilitySearch = "";
        _facilitySearchTarget = null;
        await SaveStructureDbAsync(vm);

        // Saving the link stores the ids and nothing else, so the two sides have still never been
        // compared. Adopt settles which one describes the fitting, and the reload is what puts the
        // answer on screen: the rig slots, the service list and the read-only state are all built
        // by the park loader, so without it a link reads as made while every field it governs
        // still shows the structure as unlinked.
        if (_indyLink is not null) await _indyLink.AdoptOnLinkAsync(vm.Id);
        await LoadParkDetailAsync(vm.ParkId);
    }

    public async Task UnlinkFacilityAsync(StructureVm vm)
    {
        vm.RealStructureId   = null;
        vm.RealStructureName = "";
        vm.LinkedTypeKey     = null;   // the hull is the park's to choose again
        // With no link there is no asset feed, so the fitting becomes hand-editable again. Set
        // here as well as in the loader, or the fields stay locked until the park is re-entered.
        vm.FittingFromAssets = false;
        await SaveStructureDbAsync(vm);

        // An unlinked NPC station no longer says which station it is, so it has no services to
        // show; the loader clears them.
        if (vm.IsNpcStation) await LoadParkDetailAsync(vm.ParkId);
    }

    private void WireStructureVm(StructureVm vm)
    {
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(StructureVm.Gaps)) MarkPark(vm.ParkId); };

        // Reload rig list when structure type changes
        var previousType = vm.StructureTypeKey;
        vm.WhenAnyValue(x => x.StructureTypeKey).Skip(1).SubscribeAsyncSafe(async key =>
        {
            var wasNpc = previousType == IndyParkStore.NpcStationKey;
            previousType = key;

            var rigs = GetRigsForType(key);
            foreach (var slot in vm.RigSlots)
            {
                slot.AvailableRigs = rigs;
                slot.Selected = null;
            }
            await SaveStructureDbAsync(vm);
            await SaveAllRigSlotsAsync(vm);

            // An NPC station's service modules are the station's own, so none carry into that type
            // or out of it. The loader fills a station's in from what the station offers.
            if (wasNpc)
                await _store.ClearServicesAsync(vm.Id);
            if (wasNpc || key == IndyParkStore.NpcStationKey)
                await LoadParkDetailAsync(vm.ParkId);
        }, _errorLogger, "IndyParks.StructureTypeChanged");

        vm.WhenAnyValue(x => x.DisplayName, x => x.SystemName, x => x.SecurityClass, x => x.FacilityTax)
            .Skip(1)
            .Throttle(TimeSpan.FromMilliseconds(400))
            .SubscribeAsyncSafe(_ => SaveStructureDbAsync(vm), _errorLogger, "IndyParks.SaveStructure");

        // A system typed or picked in the box brings its security class with it, which then
        // saves through the subscription above.
        vm.WhenAnyValue(x => x.SystemName)
            .Skip(1)
            .Throttle(TimeSpan.FromMilliseconds(250))
            .SubscribeAsyncSafe(name => ResolveTypedSystemAsync(vm, name), _errorLogger, "IndyParks.ResolveSystem");

        // Radio-group behaviour from a checkbox. Only a tick does anything; unticking the
        // current catch-all puts it straight back, since a park must always have one.
        vm.WhenAnyValue(x => x.IsDefaultFacility).Skip(1).SubscribeAsyncSafe(async isDefault =>
        {
            if (_suppressSave) return;
            if (isDefault) await SetDefaultStructureAsync(vm);
            else if (!Structures.Any(s => s.IsDefaultFacility)) vm.IsDefaultFacility = true;
        }, _errorLogger, "IndyParks.SetDefaultFacility");

        foreach (var slot in vm.RigSlots)
            WireRigSlot(vm, slot);
    }

    private void WireRigSlot(StructureVm structure, RigSlotVm slot)
    {
        slot.WhenAnyValue(x => x.Selected).Skip(1)
            .SubscribeAsyncSafe(_ => SaveRigSlotAsync(structure, slot), _errorLogger, "IndyParks.SaveRigSlot");
    }

    private void RebuildAssignments(List<IndyCategoryAssignment> saved)
    {
        Assignments.Clear();

        // Null-entry for "None" in dropdowns
        IReadOnlyList<StructureVm?> options = [null, .. Structures.Cast<StructureVm?>()];

        foreach (var (key, label) in IndyCategories.All)
        {
            var vm = new CategoryAssignmentVm(key, label) { StructureOptions = options };
            var existing = saved.FirstOrDefault(a => a.CategoryKey == key);
            if (existing?.StructureId is int sid)
                vm.Selected = Structures.FirstOrDefault(s => s.Id == sid);

            vm.WhenAnyValue(x => x.Selected).Skip(1)
                .SubscribeAsyncSafe(_ => SaveAssignmentAsync(vm), _errorLogger, "IndyParks.SaveAssignment");

            Assignments.Add(vm);
        }
    }

    /// <summary>
    /// Offers the structures there now in every drop-down, each keeping its choice unless that structure is gone.
    ///
    /// <para>⚠️ Nothing is saved meanwhile. A drop-down empties itself when its list is replaced, and
    /// that was saved as "not assigned" for every category and item in the park: one structure added or
    /// removed could wipe what all the others did.</para>
    /// </summary>
    private void RefreshAssignmentOptions()
    {
        IReadOnlyList<StructureVm?> options = [null, .. Structures.Cast<StructureVm?>()];
        var suppressed = _suppressSave;
        _suppressSave = true;
        try
        {
            foreach (var a in Assignments)
            {
                var current = a.Selected;
                a.StructureOptions = options;
                a.Selected = current is null ? null : Structures.FirstOrDefault(s => s.Id == current.Id);
            }
            foreach (var e in ItemExceptions)
            {
                var current = e.Selected;
                e.StructureOptions = options;
                e.Selected = current is null ? null : Structures.FirstOrDefault(s => s.Id == current.Id);
            }
        }
        finally { _suppressSave = suppressed; }
    }

    // ── Park name save ────────────────────────────────────────────────────

    /// <summary>Saves a rename to the park it was typed for, which need no longer be selected.</summary>
    private async Task SaveParkNameAsync(int id, string name)
    {
        if (!await _store.RenameAsync(id, name)) return;
        await OnUi.InvokeAsync(() =>
        {
            if (Parks.FirstOrDefault(p => p.Id == id) is { } item)
                item.Name = name;
        });
    }

    // ── Structure CRUD ────────────────────────────────────────────────────

    // ── Auto-assign categories from rigs ──────────────────────────────────

    private string _autoAssignStatus = "";
    public string AutoAssignStatus
    {
        get => _autoAssignStatus;
        private set => this.RaiseAndSetIfChanged(ref _autoAssignStatus, value);
    }

    /// <summary>
    /// Point each category at the structure rigged for it.
    ///
    /// A rigged structure already declares what it is for, so making the player restate it in a
    /// dropdown is asking them to copy information the park already holds — and a park of a dozen
    /// facilities is a dozen chances to mis-click.
    ///
    /// <para>Only empty assignments are filled. An assignment already made is a decision, and a
    /// button that silently overrode deliberate choices would be worse than no button. Categories
    /// with no rigged structure, or with more than one and no way to choose, are left alone and
    /// counted in the status so the gap is visible rather than guessed at.</para>
    /// </summary>
    private async Task AutoAssignAsync()
    {
        if (_selectedPark is null) { AutoAssignStatus = IndustryText.StatusPickParkFirst; return; }

        var filled = 0;
        var already = 0;
        var noMatch = new List<string>();
        var ambiguous = new List<string>();

        foreach (var a in Assignments)
        {
            if (a.Selected is not null) { already++; continue; }

            // An exact rig beats a wildcard: the Tatara's L-Set covers every reaction, so it
            // would otherwise win categories an Athanor is specifically rigged for.
            var exact = Structures.Where(s => HasRig(s, a.CategoryKey, exactOnly: true)).ToList();
            var any   = exact.Count > 0
                ? exact
                : Structures.Where(s => HasRig(s, a.CategoryKey, exactOnly: false)).ToList();

            if (any.Count == 0)      { noMatch.Add(a.CategoryLabel);   continue; }
            if (any.Count > 1)       { ambiguous.Add(a.CategoryLabel); continue; }

            a.Selected = any[0];   // the setter persists and is what the dropdown would do
            filled++;
        }

        await Task.CompletedTask;

        var parts = new List<string>();
        parts.Add(filled == 0 ? IndustryText.AutoAssignNothing : string.Format(IndustryText.AutoAssignAssigned, filled));
        if (already   > 0) parts.Add(string.Format(IndustryText.AutoAssignAlreadySet, already));
        if (ambiguous.Count > 0)
            parts.Add(string.Format(IndustryText.AutoAssignAmbiguous, ambiguous.Count,
                          string.Join(", ", ambiguous.Take(3)) + (ambiguous.Count > 3 ? ", …" : "")));
        if (noMatch.Count > 0)
            parts.Add(string.Format(IndustryText.AutoAssignNoMatch, noMatch.Count));

        AutoAssignStatus = string.Format(IndustryText.AutoAssignSummary, string.Join(" · ", parts));
    }

    /// <summary>Whether any of a structure's rigs bonuses this category.</summary>
    private static bool HasRig(StructureVm s, string categoryKey, bool exactOnly)
    {
        foreach (var slot in s.RigSlots)
        {
            // "— empty —" is a choice in the list now, and names no rig.
            if (slot.Selected is not { TypeId: > 0 } rig) continue;
            var name = rig.Name;   // English: the rig rules match on it
            if (string.IsNullOrEmpty(name)) continue;

            var rigCategory = IndyRigMatching.RigCategoryFromName(name);
            if (rigCategory.Length == 0) continue;

            // An ME or TE research rig is an exact match for research, as a copy rig is for copying.
            if (exactOnly ? rigCategory == categoryKey || IndyRigMatching.StructureCategory(rigCategory) == categoryKey
                          : IndyRigMatching.RigApplies(rigCategory, categoryKey))
                return true;
        }
        return false;
    }

    // ── Add every industrial structure in a system ────────────────────────

    /// <summary>Feeds the system picker beside the bulk-add button. Listed in the order of the
    /// names shown, which the list's template shows; the pick carries the English.</summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>> SystemPopulator =>
        async (text, ct) =>
        {
            if (_corpActivity is null) return Array.Empty<object>();
            var hits = await _corpActivity.SearchSdeSystemsAsync(text ?? "", ct);
            return hits.OrderBy(h => h.DisplayName, StringComparer.CurrentCulture).Cast<object>().ToList();
        };

    /// <summary>
    /// Feeds each structure's own system box.
    ///
    /// <para>Unlike the bulk picker it offers wormhole systems: a J-space park is a real park and
    /// "Wormhole" is one of its security classes. Bulk add leaves them out because it can only add
    /// structures the app has resolved names for.</para>
    /// </summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>> ParkSystemPopulator =>
        async (text, ct) =>
        {
            if (_corpActivity is null) return Array.Empty<object>();
            var hits = await _corpActivity.SearchSdeSystemsAsync(text ?? "", ct, includeWormholes: true);
            return hits.OrderBy(h => h.DisplayName, StringComparer.CurrentCulture).Cast<object>().ToList();
        };

    private object? _bulkSystem;
    public object? BulkSystem { get => _bulkSystem; set => this.RaiseAndSetIfChanged(ref _bulkSystem, value); }

    private string _bulkSystemText = "";
    public string BulkSystemText { get => _bulkSystemText; set => this.RaiseAndSetIfChanged(ref _bulkSystemText, value); }

    /// <summary>
    /// Refineries sitting on a moon are usually moon mining rather than industry, and a busy
    /// system can hold dozens of them. On by default because adding thirty Athanors nobody builds
    /// in is a worse first experience than missing one that is genuinely a factory.
    /// </summary>
    private bool _skipMoonRefineries = true;
    public bool SkipMoonRefineries
    {
        get => _skipMoonRefineries;
        set => this.RaiseAndSetIfChanged(ref _skipMoonRefineries, value);
    }

    private string _bulkStatus = "";
    public string BulkStatus { get => _bulkStatus; private set => this.RaiseAndSetIfChanged(ref _bulkStatus, value); }

    private async Task AddAllInSystemAsync()
    {
        if (_selectedPark is null) { BulkStatus = IndustryText.StatusPickParkFirst; return; }
        if (_bulkAdd is null)      { BulkStatus = IndustryText.BulkUnavailable; return; }
        if (BulkSystem is not SdeSystemResult sys)
        {
            BulkStatus = IndustryText.BulkPickSystem;
            return;
        }

        var parkId     = _selectedPark.Id;
        var candidates = await _bulkAdd.FindInSystemAsync(sys.SystemId, parkId);

        var already = candidates.Count(c => c.AlreadyInPark);
        var skipped = SkipMoonRefineries ? candidates.Count(c => c.OnMoon && !c.AlreadyInPark) : 0;

        var toAdd = candidates
            .Where(c => !c.AlreadyInPark && !(SkipMoonRefineries && c.OnMoon))
            .ToList();

        // The status line names the system as the screen does; the structures store its English.
        var shownSystem = SdeNames.SolarSystem(sys.SystemId, sys.Name);

        if (toAdd.Count == 0)
        {
            BulkStatus = candidates.Count == 0 ? string.Format(IndustryText.BulkNoneKnown, shownSystem)
                       : skipped > 0 ? string.Format(IndustryText.BulkNothingNewSkipped, shownSystem, already, skipped)
                       : string.Format(IndustryText.BulkNothingNew, shownSystem, already);
            return;
        }

        await _store.AddFoundAsync(parkId, sys.SystemId, sys.Name, toAdd);

        // Pull the real fitting in. Linking is what makes this worth doing in bulk: rigs and
        // service modules arrive from the game rather than being typed in per structure.
        if (_indyLink is not null)
            foreach (var c in toAdd)
                await _indyLink.PushFromRealAsync(c.StructureId);

        await LoadParkDetailAsync(parkId);

        // A whole sentence for each combination of the two optional counts.
        BulkStatus = (already > 0, skipped > 0) switch
        {
            (true,  true)  => string.Format(IndustryText.BulkAddedAlreadySkipped, toAdd.Count, shownSystem, already, skipped),
            (true,  false) => string.Format(IndustryText.BulkAddedAlready,        toAdd.Count, shownSystem, already),
            (false, true)  => string.Format(IndustryText.BulkAddedSkipped,        toAdd.Count, shownSystem, skipped),
            (false, false) => string.Format(IndustryText.BulkAdded,               toAdd.Count, shownSystem),
        };
    }

    private async Task AddStructureAsync()
    {
        if (_selectedPark is null) return;
        var parkId = _selectedPark.Id;

        var s = await _store.AddStructureAsync(new IndyStructure
        {
            ParkId           = parkId,
            DisplayName      = IndustryText.DefaultStructureName,
            StructureTypeKey = "raitaru",
            SecurityClass    = "nullsec",
        });

        await OnUi.InvokeAsync(() =>
        {
            var vm = BuildStructureVm(s);
            var rigs = GetRigsForType(s.StructureTypeKey);
            for (int slot = 0; slot < IndyParkStore.RigSlots; slot++)
                vm.RigSlots.Add(new RigSlotVm(slot, rigs, null));
            vm.AvailableServices = GetServicesForType(s.StructureTypeKey);
            WireStructureVm(vm);
            Structures.Add(vm);
            MarkPark(parkId);
            // The first facility in a park becomes its catch-all.
            if (Structures.Count == 1) vm.IsDefaultFacility = true;
            RefreshAssignmentOptions();
        });
    }

    private async Task RemoveStructureAsync(StructureVm vm)
    {
        if (ConfirmDelete is not null && !await ConfirmDelete(
                string.Format(IndustryText.ConfirmRemoveStructure, vm.DisplayHeader)
              + "\n\n" + IndustryText.ConfirmRemoveStructureDetail))
            return;

        await _store.DeleteStructureAsync(vm.Id);

        bool wasDefault = vm.IsDefaultFacility;

        await OnUi.InvokeAsync(() =>
        {
            Structures.Remove(vm);
            MarkPark(vm.ParkId);
            RefreshAssignmentOptions();   // what was sent to it shows none, as the store has left it
        });

        // Deleting the catch-all would leave the park without one, and every unclassified
        // item would then plan with no structure. Hand it to whatever is left.
        if (wasDefault)
        {
            var successor = Structures.FirstOrDefault();
            if (successor is not null)
                await OnUi.InvokeAsync(
                    () => successor.IsDefaultFacility = true);
            else
                await _store.SetDefaultStructureAsync(vm.ParkId, null);
        }
    }

    private async Task SaveStructureAsync(StructureVm vm)
    {
        await SaveStructureDbAsync(vm);
    }

    // ── Catch-all facility ────────────────────────────────────────────────────

    /// <summary>
    /// Makes one facility the park's catch-all and clears the rest. Bound to a checkbox per
    /// facility rather than a dropdown, but it behaves as a radio group — unchecking the
    /// current one re-checks it, because a park with no catch-all silently loses the
    /// structure for every unclassified item.
    /// </summary>
    private async Task SetDefaultStructureAsync(StructureVm vm)
    {
        if (_suppressSave || _selectedPark is null) return;

        _suppressSave = true;
        foreach (var other in Structures)
            other.IsDefaultFacility = ReferenceEquals(other, vm);
        _suppressSave = false;

        await _store.SetDefaultStructureAsync(_selectedPark.Id, vm.Id);
    }

    private async Task SaveStructureDbAsync(StructureVm vm)
    {
        if (_suppressSave) return;
        await _store.SaveStructureAsync(new IndyStructure
        {
            Id                = vm.Id,
            DisplayName       = vm.DisplayName,
            StructureTypeKey  = vm.StructureTypeKey,
            SystemName        = vm.SystemName,
            SecurityClass     = vm.SecurityClass,
            FacilityTax       = vm.FacilityTax,
            RealStructureId   = vm.RealStructureId,
            RealStructureName = vm.RealStructureName,
        });
    }

    private async Task SaveRigSlotAsync(StructureVm structure, RigSlotVm slot)
    {
        if (_suppressSave) return;
        if (!await _store.SaveRigAsync(structure.Id, slot.SlotIndex, slot.Selected?.TypeId ?? 0)) return;

        await PushFittingAsync(structure);
    }

    /// <summary>
    /// Carries a hand-entered fitting through to the linked structure.
    ///
    /// <para>The link service decides whether anything actually moves: if the real structure's
    /// fitting is visible in assets it pushes the other way instead, so this cannot overwrite what
    /// the game reported even if the UI let an edit through.</para>
    /// </summary>
    private async Task PushFittingAsync(StructureVm structure)
    {
        if (_suppressSave || structure.RealStructureId is null || _indyLink is null) return;
        await _indyLink.PushFromParkAsync(structure.Id);
    }

    // ── Service modules ───────────────────────────────────────────────────

    private async Task AddServiceAsync(StructureVm structure)
    {
        if (structure.ServiceToAdd is not { } pick) return;
        if (structure.Services.Any(s => s.TypeId == pick.TypeId))
        {
            // The same service twice does nothing in game, and two identical rows would give the
            // set comparison in the link service something it would have to collapse anyway.
            structure.ServiceToAdd = null;
            return;
        }

        await _store.AddServiceAsync(structure.Id, pick.TypeId);

        structure.Services.Add(new ServiceModuleVm(structure, pick.TypeId, pick.Name));
        structure.ServiceToAdd = null;

        await PushFittingAsync(structure);
    }

    private async Task RemoveServiceAsync(StructureVm structure, ServiceModuleVm service)
    {
        await _store.RemoveServiceAsync(structure.Id, service.TypeId);

        structure.Services.Remove(service);

        await PushFittingAsync(structure);
    }

    private async Task SaveAllRigSlotsAsync(StructureVm vm)
    {
        foreach (var slot in vm.RigSlots)
            await SaveRigSlotAsync(vm, slot);
    }

    // ── Category assignment save ──────────────────────────────────────────

    /// <summary>One choice is saved at a time, and each save writes what is chosen by then: two of the
    /// same drop-down on their way together could otherwise finish in either order.</summary>
    private Task _choiceSaves = Task.CompletedTask;

    private async Task SaveAssignmentAsync(CategoryAssignmentVm vm)
    {
        if (_suppressSave || _selectedPark is null) return;
        var parkId = _selectedPark.Id;   // another park may be on screen when its turn comes
        await SaveChoiceAsync(() => _store.AssignAsync(parkId, vm.CategoryKey, vm.Selected?.Id));
    }

    /// <summary>Called on the UI thread, as every choice is made there. A save that failed is logged by whoever asked for it, and does not stop the next.</summary>
    private Task SaveChoiceAsync(Func<Task> save)
    {
        return _choiceSaves = AfterAsync(_choiceSaves);

        async Task AfterAsync(Task before)
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            await save();
        }
    }

    // ── Item exceptions ───────────────────────────────────────────────────

    private void RebuildItemExceptions(List<IndyItemException> saved)
    {
        ItemExceptions.Clear();
        IReadOnlyList<StructureVm?> options = [null, .. Structures.Cast<StructureVm?>()];
        // Listed by the name shown; the query sorted them by the English.
        foreach (var exc in saved.OrderBy(e => SdeNames.Type(e.TypeId, e.TypeName), StringComparer.CurrentCulture))
        {
            var vm = new ItemExceptionVm(exc.Id, exc.TypeId, exc.TypeName) { StructureOptions = options };
            if (exc.StructureId is int sid)
                vm.Selected = Structures.FirstOrDefault(s => s.Id == sid);
            vm.WhenAnyValue(x => x.Selected).Skip(1)
                .SubscribeAsyncSafe(_ => SaveItemExceptionAsync(vm), _errorLogger, "IndyParks.SaveItemException");
            ItemExceptions.Add(vm);
        }
    }

    private async Task SearchItemsAsync(string text)
    {
        if (text.Length < 2)
        {
            await OnUi.InvokeAsync(() => ItemSearchResults.Clear());
            return;
        }
        var results = await _gameData.FindItemsAsync(text, ItemsOffered.Any, limit: 200);

        await OnUi.InvokeAsync(() =>
        {
            ItemSearchResults.Clear();
            foreach (var r in results) ItemSearchResults.Add(new ItemSearchResult(r.TypeId, r.Name));
        });
    }

    private async Task AddItemExceptionAsync(ItemSearchResult item)
    {
        if (_selectedPark is null) return;
        if (ItemExceptions.Any(e => e.TypeId == item.TypeId)) return;

        var entity = await _store.AddExceptionAsync(_selectedPark.Id, item.TypeId, item.Name);

        await OnUi.InvokeAsync(() =>
        {
            IReadOnlyList<StructureVm?> options = [null, .. Structures.Cast<StructureVm?>()];
            var vm = new ItemExceptionVm(entity.Id, entity.TypeId, entity.TypeName) { StructureOptions = options };
            vm.WhenAnyValue(x => x.Selected).Skip(1)
                .SubscribeAsyncSafe(_ => SaveItemExceptionAsync(vm), _errorLogger, "IndyParks.SaveItemException");
            ItemExceptions.Add(vm);
            ItemSearchText = "";
            ItemSearchResults.Clear();
        });
    }

    private async Task RemoveItemExceptionAsync(ItemExceptionVm vm)
    {
        await _store.DeleteExceptionAsync(vm.Id);
        await OnUi.InvokeAsync(() => ItemExceptions.Remove(vm));
    }

    private async Task SaveItemExceptionAsync(ItemExceptionVm vm)
    {
        if (_suppressSave) return;
        await SaveChoiceAsync(() => _store.AssignExceptionAsync(vm.Id, vm.Selected?.Id));
    }

    // ── Export / Import ───────────────────────────────────────────────────

    public async Task ExportCurrentParkAsync(Stream stream)
    {
        if (_selectedPark is not null) await _store.ExportAsync(_selectedPark.Id, stream);
    }

    public async Task ImportParkAsync(Stream stream)
    {
        if (await _store.ImportAsync(stream) is not { } imported) return;

        // With the rigs and services stored, settle the fitting on each linked facility.
        // AdoptOnLinkAsync rather than a push: this is a link being made, not an edit, so a
        // structure the importer already knows something about — from assets or from a fitting
        // they typed themselves — keeps what it knows, and only one nobody can describe takes the
        // park's word for it. That is also what makes a re-import safe.
        if (_indyLink is not null)
            foreach (var id in imported.LinkedStructureIds)
                await _indyLink.AdoptOnLinkAsync(id);

        // Ask ESI about the facilities this import introduced, and wait for the answer: when the
        // import returns the park should be finished, not still filling itself in. Only the new
        // ones — a facility already in the table needs no call, and the sweep keeps it current the
        // same as every other structure. A structure the importer cannot dock at keeps the name
        // and hull the export carried, which is what those are for.
        if (imported.NewFacilityIds.Count > 0 && _polling is not null)
            await _polling.Structures.ResolveNowAsync(imported.NewFacilityIds);

        var item = new IndyParkListItem(imported.Park.Id, imported.Park.Name, imported.Park.IsDefault);
        await OnUi.InvokeAsync(() =>
        {
            Parks.Add(item);
            SelectedPark = item;
        });
    }
}
