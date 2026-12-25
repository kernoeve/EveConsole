using Avalonia.Media.Imaging;
using Avalonia.Threading;
using System.Collections.ObjectModel;
using System.IO;
using System.Reactive;
using System.Reactive.Linq;
using System.Text.Json;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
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
                Dispatcher.UIThread.Post(() => { if (_selected?.TypeId == id) Icon = bmp; });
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
        : string.Format(IndustryText.TipNpcFixedTax, IndyParksViewModel.NpcFacilityTax);

    /// <summary>
    /// An NPC station takes no rigs and no service modules — its services are the station's own —
    /// so both are locked, and its service list is filled in from what the station offers.
    /// </summary>
    public bool IsNpcStation => _structureTypeKey == IndyParksViewModel.NpcStationKey;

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

    public static readonly string[] StructureTypeKeys   = ["raitaru", "azbel", "sotiyo", "athanor", "tatara", "npc_station"];
    public const string NpcStationKey = "npc_station";

    /// <summary>The facility tax at every NPC station, in percent — fixed by the game, not set by
    /// an owner, so an NPC station's tax is this and cannot be edited.</summary>
    public const decimal NpcFacilityTax = 0.25m;

    /// <summary>
    /// An NPC station's services as the Upwell service modules that do the same job, so a park
    /// says what the station is good for in the same terms as its structures.
    ///
    /// <para>Only services with an Upwell equivalent appear. A laboratory stands for both labs,
    /// since an NPC lab researches, copies and invents; no NPC station offers reactions or a
    /// capital shipyard, and so none is given one.</para>
    /// </summary>
    private static readonly (int ServiceId, int ModuleTypeId)[] NpcServiceModules =
    [
        (StationServiceIds.Factory,           35878),   // Standup Manufacturing Plant I
        (StationServiceIds.Laboratory,        35891),   // Standup Research Lab I
        (StationServiceIds.Laboratory,        35886),   // Standup Invention Lab I
        (StationServiceIds.ReprocessingPlant, 35899),   // Standup Reprocessing Facility I
        (StationServiceIds.Refinery,          35899),
        (StationServiceIds.Market,            35892),   // Standup Market Hub I
        (StationServiceIds.Cloning,           35894),   // Standup Cloning Center I
        (StationServiceIds.JumpCloneFacility, 35894),
    ];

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
        new(NpcStationKey, IndustryText.StructureTypeNpcStation),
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

    public static readonly (string Key, string Label)[] ProductionCategories =
    [
        // Manufacturing
        ("large_ships",        IndustryText.CategoryLargeShips),
        ("medium_ships",       IndustryText.CategoryMediumShips),
        ("small_ships",        IndustryText.CategorySmallShips),
        ("capital_ships",      IndustryText.CategoryCapitalShips),
        ("adv_large_ships",    IndustryText.CategoryAdvLargeShips),
        ("adv_medium_ships",   IndustryText.CategoryAdvMediumShips),
        ("adv_small_ships",    IndustryText.CategoryAdvSmallShips),
        ("capital_components", IndustryText.CategoryCapitalComponents),
        ("adv_components",     IndustryText.CategoryAdvComponents),
        ("cap_adv_components", IndustryText.CategoryCapAdvComponents),
        ("drones_fighters",    IndustryText.CategoryDronesFighters),
        ("ammo_charges",       IndustryText.CategoryAmmoCharges),
        ("modules_equipment",  IndustryText.CategoryModulesEquipment),
        // Named for what it actually routes: structures, their components, deployables and fuel
        // blocks. It never carried ammo — that is "Ammo and Charges" above — and the old label
        // had players assigning it as though it did.
        ("structure_ammo",     IndustryText.CategoryStructuresFuel),
        // Reactions
        ("react_composite",    IndustryText.CategoryCompositeReactions),
        ("react_biochemical",  IndustryText.CategoryMoonReactions),
        ("react_bio_gas",      IndustryText.CategoryBioGasReactions),
        // "react_structure" was listed here and nothing ever mapped to it — no rig, no item, in
        // any of the three matchers. A facility assigned to it received no work, and its name
        // read like the home for structures, so it drew the assignment that belonged above.
        // Science. Separate entries rather than one "science" row because they are separately
        // rigged and usually separately housed — a copy farm and an invention structure are
        // rigged differently, and a park that could only name one would send work to the wrong
        // facility.
        ("bp_research",        IndustryText.CategoryBpResearch),
        ("bp_copying",         IndustryText.CategoryBpCopying),
        ("bp_invention",       IndustryText.CategoryBpInvention),
        // Reprocessing. Split three ways because the rigs are: there is an Asteroid Ore, a Moon
        // Ore and an Ice Grading Processor, and a refinery carrying two of the three refines the
        // third at no bonus. A park that could name only one facility would route ore to a
        // structure rigged for ice.
        //
        // Gas is the odd one out and has no rig at all — compressed gas decompresses one for one
        // at any refinery. It is listed so the park can still say where that happens, since the
        // hauling has to be aimed somewhere.
        ("refine_ore",         IndustryText.CategoryRefineOre),
        ("refine_moon_ore",    IndustryText.CategoryRefineMoonOre),
        ("refine_ice",         IndustryText.CategoryRefineIce),
        ("decompress_gas",     IndustryText.CategoryDecompressGas),
    ];

    /// <summary>
    /// The old single reprocessing key, still honoured when none of the four specific ones is
    /// assigned. Parks built before the split named one facility for all of it, and that answer
    /// is still better than none.
    /// </summary>
    public const string LegacyReprocessingKey = "reprocessing";

    // ── Pre-loaded rig options per structure type ─────────────────────────

    private readonly Dictionary<string, IReadOnlyList<SdeRigOption>> _rigsByType = new();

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

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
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

    public IndyParksViewModel(IDbContextFactory<AppDbContext> dbFactory,
                              CorpActivityService? corpActivity = null,
                              AppErrorLogger? errorLogger = null,
                              IndyStructureLinkService? indyLink = null,
                              IndyBulkAddService? bulkAdd = null,
                              EsiPollingService? polling = null)
    {
        _dbFactory    = dbFactory;
        _corpActivity = corpActivity;
        _errorLogger  = errorLogger;
        _indyLink     = indyLink;
        _bulkAdd      = bulkAdd;
        _polling      = polling;

        LoadRigsFromSde();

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

    private void LoadRigsFromSde()
    {
        const int attrRigSize   = 1547;
        const int attrMfgME     = 2594;
        const int attrMfgTE     = 2593;
        const int attrMfgCost   = 2595;
        const int attrRxnME     = 2714;
        const int attrReprYield = 717;    // refiningYieldMultiplier — reprocessing rigs

        using var db = _dbFactory.CreateDbContext();
        _rigsByType["raitaru"]     = LoadRigs(db, attrRigSize, 2, [attrMfgME, attrMfgTE, attrMfgCost]);
        _rigsByType["azbel"]       = LoadRigs(db, attrRigSize, 3, [attrMfgME, attrMfgTE, attrMfgCost]);
        _rigsByType["sotiyo"]      = LoadRigs(db, attrRigSize, 4, [attrMfgME, attrMfgTE, attrMfgCost]);
        _rigsByType["athanor"]     = LoadRigs(db, attrRigSize, 2, [attrRxnME, attrReprYield]);
        _rigsByType["tatara"]      = LoadRigs(db, attrRigSize, 3, [attrRxnME, attrReprYield]);
        _rigsByType["npc_station"] = [];

        LoadServiceOptions(db);
    }

    /// <summary>
    /// Service modules, shared by every Upwell hull.
    ///
    /// <para>Unlike rigs there is no size restriction to apply — a service module declares the
    /// serviceSlot effect and that is the whole test, which is also how the Structure Browser's
    /// picker decides. NPC stations get none: their services are not something anyone fits.</para>
    /// </summary>
    private void LoadServiceOptions(AppDbContext db)
    {
        const int effServiceSlot = 6306;   // dogma effect, verified against the SDE
        const int structureModuleCategory = 66;

        var services = (from te in db.SdeTypeDogmaEffects
                        join t in db.SdeTypes  on te.TypeId  equals t.TypeId
                        join g in db.SdeGroups on t.GroupId equals g.GroupId
                        where te.EffectId == effServiceSlot
                              && t.Published
                              && g.CategoryId == structureModuleCategory
                        select new { t.TypeId, t.Name })
                       .ToList()
                       .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                       .Select(t => new SdeRigOption(t.TypeId, t.Name))
                       .ToList();

        foreach (var key in StructureTypeKeys)
            _servicesByType[key] = key == "npc_station" ? [] : services;
    }

    private readonly Dictionary<string, IReadOnlyList<SdeRigOption>> _servicesByType = new();

    /// <summary>The service modules a hull can take, by the name shown. Sorted when asked for
    /// rather than when loaded, which is at start, before the names have.</summary>
    public IReadOnlyList<SdeRigOption> GetServicesForType(string structureTypeKey)
        => _servicesByType.TryGetValue(structureTypeKey, out var s) ? ByShownName(s) : [];

    private static List<SdeRigOption> ByShownName(IEnumerable<SdeRigOption> options)
        => [.. options.OrderBy(o => o.DisplayName, StringComparer.CurrentCulture)];

    private static IReadOnlyList<SdeRigOption> LoadRigs(AppDbContext db, int sizeAttrId, double sizeValue, int[] bonusAttrIds)
    {
        return db.SdeTypes
            .Where(t => t.Published)
            .Where(t => !t.Name.EndsWith("Output Rig") && !t.Name.Contains("Outpost Rig"))
            .Where(t => db.SdeTypeDogmaAttributes.Any(a =>
                a.TypeId == t.TypeId && a.AttributeId == sizeAttrId && a.Value == sizeValue))   // NOSONAR - SQL equality on the whole-number rig size the SDE stores.
            .Where(t => db.SdeTypeDogmaAttributes.Any(a =>
                a.TypeId == t.TypeId && bonusAttrIds.Contains(a.AttributeId)))
            .OrderBy(t => t.Name)
            .Select(t => new SdeRigOption(t.TypeId, t.Name))
            .ToList();
    }

    /// <summary>The rigs a hull can fit, led by <see cref="SdeRigOption.None"/> so that a fitted
    /// slot can be emptied again, then by the name shown. A hull that fits no rigs gets no list at
    /// all.</summary>
    public IReadOnlyList<SdeRigOption> GetRigsForType(string structureTypeKey)
        => _rigsByType.TryGetValue(structureTypeKey, out var rigs) && rigs.Count > 0
            ? [SdeRigOption.None, .. ByShownName(rigs)]
            : [];

    // ── Park list ─────────────────────────────────────────────────────────

    /// <summary>
    /// Raised after a park is added, imported, deleted, renamed or made the default.
    ///
    /// <para>Parks are chosen elsewhere — the Production Calculator and the Worklist's Industry
    /// tab each keep a park dropdown, filled once at start — so without this a park added here
    /// was missing from both until the app was restarted, and a deleted one stayed listed.</para>
    /// </summary>
    public event Action? ParksChanged;

    /// <summary>Asks before a park or a structure is deleted; set by the view, which has the
    /// window a dialog needs. Returns true to go ahead.</summary>
    public Func<string, Task<bool>>? ConfirmDelete { get; set; }

    private async Task LoadParksAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var parks = await db.IndyParks.AsNoTracking().OrderBy(p => p.Name).ToListAsync();
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            Parks.Clear();
            foreach (var p in parks)
                Parks.Add(new IndyParkListItem(p.Id, p.Name, p.IsDefault));
            if (Parks.Count > 0)
                SelectedPark = Parks[0];
        });
    }

    private async Task AddParkAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();

        // The first park is the default. With one park there is nothing else it could be, and
        // everything that plans against "the default park" would otherwise find none at all.
        var park = new IndyPark { Name = IndustryText.DefaultParkName, IsDefault = !await db.IndyParks.AnyAsync() };
        db.IndyParks.Add(park);
        await db.SaveChangesAsync();

        foreach (var (key, _) in ProductionCategories)
            db.IndyCategoryAssignments.Add(new IndyCategoryAssignment { ParkId = park.Id, CategoryKey = key });
        await db.SaveChangesAsync();

        var item = new IndyParkListItem(park.Id, park.Name, park.IsDefault);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            Parks.Add(item);
            SelectedPark = item;
        });

        ParksChanged?.Invoke();
    }

    private async Task DeleteParkAsync()
    {
        if (_selectedPark is null) return;
        var id   = _selectedPark.Id;
        var name = _selectedPark.Name;

        await using var db = await _dbFactory.CreateDbContextAsync();

        var structIds = await db.IndyStructures.Where(s => s.ParkId == id)
            .Select(s => s.Id).ToListAsync();

        // ⚠️ The default is passed on, never left with the deleted park. Everything that plans
        // against "the default park" — the Worklist on <Default>, the build-cost engine — would
        // otherwise find none while other parks still exist. It goes to the first park left, by
        // name, which is also the one the list lands on.
        var isDefault = await db.IndyParks.Where(p => p.Id == id).Select(p => p.IsDefault).FirstOrDefaultAsync();
        var heir = isDefault
            ? await db.IndyParks.Where(p => p.Id != id).OrderBy(p => p.Name)
                .Select(p => new { p.Id, p.Name }).FirstOrDefaultAsync()
            : null;

        // A whole sentence for each case, a paragraph apiece: the park, what goes with it, and
        // which park becomes the default.
        var goesWithIt = structIds.Count > 0
            ? Plurals.Format(IndustryText.ResourceManager, nameof(IndustryText.ConfirmDeleteParkStructuresOther),
                             structIds.Count)
            : IndustryText.ConfirmDeleteParkNoStructures;
        var question = string.Format(IndustryText.ConfirmDeletePark, name) + "\n\n" + goesWithIt
                     + (heir is not null ? "\n\n" + string.Format(IndustryText.ConfirmDeleteParkNewDefault, heir.Name) : "");

        if (ConfirmDelete is not null && !await ConfirmDelete(question))
            return;

        // ⚠️ One transaction, not six. Each ExecuteDelete takes the write lock on its own, so a
        // park deleted while the pollers are busy could fail partway and leave a park stripped of
        // its assignments but still listed. It also took the lock once per structure for the rigs,
        // which is where a fourteen-facility park spent its time.
        await using var tx = await db.Database.BeginTransactionAsync();

        await db.IndyCategoryAssignments.Where(a => a.ParkId == id).ExecuteDeleteAsync();
        await db.IndyItemExceptions.Where(e => e.ParkId == id).ExecuteDeleteAsync();
        await db.IndyStructureRigs.Where(r => structIds.Contains(r.StructureId)).ExecuteDeleteAsync();
        // Services were never deleted here, so every park removed since they were added left its
        // service rows behind, orphaned against structure ids that no longer exist.
        await db.IndyStructureServices.Where(v => structIds.Contains(v.StructureId)).ExecuteDeleteAsync();
        await db.IndyStructures.Where(s => s.ParkId == id).ExecuteDeleteAsync();
        await db.IndyParks.Where(p => p.Id == id).ExecuteDeleteAsync();

        // In the same transaction, so there is never a moment with parks and no default.
        if (heir is not null)
            await db.IndyParks.Where(p => p.Id == heir.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDefault, true));

        await tx.CommitAsync();

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            var item = Parks.FirstOrDefault(p => p.Id == id);
            if (item is not null) Parks.Remove(item);

            if (heir is not null)
                foreach (var p in Parks) p.IsDefault = p.Id == heir.Id;

            SelectedPark = Parks.FirstOrDefault(p => p.Id == heir?.Id) ?? Parks.FirstOrDefault();
        });

        ParksChanged?.Invoke();
    }

    private async Task SetDefaultParkAsync()
    {
        if (_selectedPark is null) return;
        var id = _selectedPark.Id;

        await using var db = await _dbFactory.CreateDbContextAsync();
        await db.IndyParks.Where(p => p.IsDefault)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDefault, false));
        var park = await db.IndyParks.FindAsync(id);
        if (park is null) return;
        park.IsDefault = true;
        await db.SaveChangesAsync();

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            foreach (var item in Parks)
                item.IsDefault = item.Id == id;
        });

        ParksChanged?.Invoke();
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
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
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

        await using var db = await _dbFactory.CreateDbContextAsync();
        var park = await db.IndyParks.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
        if (park is null) return;

        var structures = await db.IndyStructures.AsNoTracking()
            .Where(s => s.ParkId == id).OrderBy(s => s.Id).ToListAsync();

        // What each structure's link and system decide for it — the facility's name and hull, the
        // system and its security class, and an NPC station's services. A stored value that
        // disagrees is put right here rather than only on screen: rig strength, job costs and the
        // planners all read what is stored.
        var systems    = await ResolveSystemsAsync(db, structures);
        var facilities = await ResolveFacilitiesAsync(db, structures);
        await CorrectDerivedAsync(structures, systems, facilities);

        var structIds = structures.Select(s => s.Id).ToList();
        var rigs = await db.IndyStructureRigs.AsNoTracking()
            .Where(r => structIds.Contains(r.StructureId)).ToListAsync();

        var services = await db.IndyStructureServices.AsNoTracking()
            .Where(s => structIds.Contains(s.StructureId)).ToListAsync();

        var serviceNames = await db.SdeTypes.AsNoTracking()
            .Where(t => services.Select(s => s.TypeId).Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name);

        // Which linked structures the game is describing for us. Read once for the whole park
        // rather than per structure, and by the same test the sync uses to pick a direction.
        var linkedIds = structures.Where(s => s.RealStructureId != null)
                                  .Select(s => s.RealStructureId!.Value).ToList();
        var assetFed = linkedIds.Count == 0
            ? []
            : (await db.EsiAssets.AsNoTracking()
                .Where(a => linkedIds.Contains(a.LocationId) && a.LocationFlag.Contains("Slot"))
                .Select(a => a.LocationId).Distinct().ToListAsync()).ToHashSet();

        var assignments = await db.IndyCategoryAssignments.AsNoTracking()
            .Where(a => a.ParkId == id).ToListAsync();

        var exceptions = await db.IndyItemExceptions.AsNoTracking()
            .Where(e => e.ParkId == id).OrderBy(e => e.TypeName).ToListAsync();

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            // A park clicked since this load began has its own load coming; this one is stale.
            if (seq != Volatile.Read(ref _parkLoadSeq)) return;

            _suppressSave = true;

            ParkName = park.Name;
            Structures.Clear();

            foreach (var s in structures)
            {
                var vm = BuildStructureVm(s);
                vm.SystemId      = systems.TryGetValue(s.Id, out var system) ? system.SystemId : null;
                vm.LinkedTypeKey = facilities.TryGetValue(s.Id, out var facility) ? facility.TypeKey : null;
                var structureRigs = rigs.Where(r => r.StructureId == s.Id).ToList();
                var availableRigs = GetRigsForType(s.StructureTypeKey);
                for (int slot = 0; slot < 3; slot++)
                {
                    var saved = structureRigs.FirstOrDefault(r => r.SlotIndex == slot);
                    var selectedRig = saved is null ? null
                        : availableRigs.FirstOrDefault(r => r.TypeId == saved.RigTypeId);
                    vm.RigSlots.Add(new RigSlotVm(slot, availableRigs, selectedRig));
                }

                vm.AvailableServices = GetServicesForType(s.StructureTypeKey);
                foreach (var module in services.Where(x => x.StructureId == s.Id)
                             .Select(x => new ServiceModuleVm(
                                 vm, x.TypeId, serviceNames.GetValueOrDefault(x.TypeId, string.Format(IndustryText.ServiceTypeNumbered, x.TypeId))))
                             .OrderBy(m => m.DisplayName, StringComparer.CurrentCulture))
                    vm.Services.Add(module);

                vm.FittingFromAssets =
                    s.RealStructureId is { } realId && assetFed.Contains(realId);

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
                _ = PersistDefaultStructureAsync(id, marked.Id);

            RebuildAssignments(assignments);
            RebuildItemExceptions(exceptions);

            _suppressSave = false;
        });
    }

    private StructureVm BuildStructureVm(IndyStructure s)
        => new(s.Id, s.ParkId, s.DisplayName, s.StructureTypeKey, s.SystemName, s.SecurityClass,
               s.FacilityTax, s.RealStructureId, s.RealStructureName);

    // ── Which system a structure is in ────────────────────────────────────

    /// <summary>A structure's system as the SDE has it, with the security class that follows.</summary>
    private readonly record struct ResolvedSystem(int SystemId, string Name, string SecurityClass);

    /// <summary>
    /// The system each structure is in, where that can be known: a linked facility's own system,
    /// otherwise the system its name names. Structures with neither are left out, which is what
    /// leaves their security class to be chosen by hand.
    ///
    /// <para>⚠️ A linked facility wins over the typed name. The link says which structure this
    /// is, and that structure is in exactly one system — so the name is corrected to it, not the
    /// other way round.</para>
    /// </summary>
    private static async Task<Dictionary<int, ResolvedSystem>> ResolveSystemsAsync(
        AppDbContext db, IReadOnlyList<IndyStructure> structures)
    {
        // Linked facility → system, from whichever table knows the facility. NPC stations are in
        // the SDE; player structures in the formal table, the name cache or the corp's own list.
        var facilityIds = structures.Where(s => s.RealStructureId is > 0)
                                    .Select(s => s.RealStructureId!.Value).Distinct().ToList();
        var facilitySystem = new Dictionary<long, int>();

        var stationIds = facilityIds.Where(f => f <= int.MaxValue).Select(f => (int)f).ToList();
        if (stationIds.Count > 0)
            foreach (var st in await db.SdeStations.AsNoTracking()
                         .Where(s => stationIds.Contains(s.StationId))
                         .Select(s => new { s.StationId, s.SolarSystemId }).ToListAsync())
                facilitySystem[st.StationId] = st.SolarSystemId;

        var playerIds = facilityIds.Where(f => f > int.MaxValue).ToList();
        if (playerIds.Count > 0)
        {
            foreach (var r in await db.Structures.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId) && s.SolarSystemId > 0)
                         .Select(s => new { s.StructureId, s.SolarSystemId }).ToListAsync())
                facilitySystem.TryAdd(r.StructureId, r.SolarSystemId);

            foreach (var r in await db.EsiStructureNames.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId) && s.SolarSystemId > 0)
                         .Select(s => new { s.StructureId, s.SolarSystemId }).ToListAsync())
                facilitySystem.TryAdd(r.StructureId, r.SolarSystemId);

            foreach (var r in await db.EsiCorpStructures.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId) && s.SystemId > 0)
                         .Select(s => new { s.StructureId, s.SystemId }).ToListAsync())
                facilitySystem.TryAdd(r.StructureId, r.SystemId);
        }

        // Unlinked → the system of that exact name. Names are unique; case is not trusted.
        var typedNames = structures
            .Where(s => s.RealStructureId is not > 0 && !string.IsNullOrWhiteSpace(s.SystemName))
            .Select(s => s.SystemName.Trim().ToLowerInvariant()).Distinct().ToList();

        var systemIds = facilitySystem.Values.Distinct().ToList();
        // In the database: EF Core translates only the parameterless ToLower (to SQL LOWER).
#pragma warning disable CA1311
        var known = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => systemIds.Contains(s.SolarSystemId) || typedNames.Contains(s.Name.ToLower()))
            .Select(s => new { s.SolarSystemId, s.Name, s.Security })
            .ToListAsync();
#pragma warning restore CA1311

        var byId   = known.ToDictionary(s => s.SolarSystemId);
        var byName = known.GroupBy(s => s.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());

        var result = new Dictionary<int, ResolvedSystem>();
        foreach (var s in structures)
        {
            var sys = s.RealStructureId is > 0
                ? (facilitySystem.TryGetValue(s.RealStructureId.Value, out var sid) ? byId.GetValueOrDefault(sid) : null)
                : byName.GetValueOrDefault((s.SystemName ?? "").Trim().ToLowerInvariant());

            if (sys is not null)
                result[s.Id] = new ResolvedSystem(
                    sys.SolarSystemId, sys.Name, SecurityClassFor(sys.SolarSystemId, sys.Security));
        }

        return result;
    }

    /// <summary>What a linked facility is: its name, the park's key for its hull (null where the
    /// park has none), and for an NPC station the operation that decides its services.</summary>
    private sealed record ResolvedFacility(string? Name, string? TypeKey, int? OperationId);

    /// <summary>
    /// What each linked structure's facility is, from whichever table knows it. Unlinked
    /// structures are left out.
    ///
    /// <para>A facility no table knows keeps the name it was linked under and gets no hull, so its
    /// type stays the park's to choose.</para>
    /// </summary>
    private static async Task<Dictionary<int, ResolvedFacility>> ResolveFacilitiesAsync(
        AppDbContext db, IReadOnlyList<IndyStructure> structures)
    {
        var linked = structures.Where(s => s.RealStructureId is > 0).ToList();
        if (linked.Count == 0) return [];

        var ids   = linked.Select(s => s.RealStructureId!.Value).Distinct().ToList();
        var known = new Dictionary<long, (string? Name, int TypeId, int? OperationId, bool Npc)>();

        var stationIds = ids.Where(f => f <= int.MaxValue).Select(f => (int)f).ToList();
        if (stationIds.Count > 0)
            foreach (var st in await db.SdeStations.AsNoTracking()
                         .Where(s => stationIds.Contains(s.StationId))
                         .Select(s => new { s.StationId, s.Name, s.OperationId }).ToListAsync())
                known[st.StationId] = (st.Name, 0, st.OperationId, true);

        // Player structures, the formal table first: the first name found is kept, and a later
        // source can still supply a hull an earlier one lacked.
        void Merge(long id, string name, int typeId)
        {
            known.TryGetValue(id, out var k);
            known[id] = (string.IsNullOrWhiteSpace(k.Name) ? name : k.Name,
                         k.TypeId > 0 ? k.TypeId : typeId, null, false);
        }

        var playerIds = ids.Where(f => f > int.MaxValue).ToList();
        if (playerIds.Count > 0)
        {
            foreach (var r in await db.Structures.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name, s.TypeId }).ToListAsync())
                Merge(r.StructureId, r.Name, r.TypeId);

            foreach (var r in await db.EsiStructureNames.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name, s.TypeId }).ToListAsync())
                Merge(r.StructureId, r.Name, r.TypeId);

            foreach (var r in await db.EsiCorpStructures.AsNoTracking()
                         .Where(s => playerIds.Contains(s.StructureId))
                         .Select(s => new { s.StructureId, s.Name, s.TypeId }).ToListAsync())
                Merge(r.StructureId, r.Name, r.TypeId);
        }

        var result = new Dictionary<int, ResolvedFacility>();
        foreach (var s in linked)
        {
            var found = known.TryGetValue(s.RealStructureId!.Value, out var f);
            var name  = found && !string.IsNullOrWhiteSpace(f.Name) ? f.Name
                      : string.IsNullOrWhiteSpace(s.RealStructureName) ? null
                      : s.RealStructureName;
            var key   = !found ? null : f.Npc ? NpcStationKey : IndyBulkAddService.KeyForTypeId(f.TypeId);

            result[s.Id] = new ResolvedFacility(name, key, found && f.Npc ? f.OperationId : null);
        }
        return result;
    }

    /// <summary>
    /// Writes back what a structure's link and system decide for it wherever the stored row
    /// disagrees, and updates the loaded rows to match: a linked facility's name and hull, the
    /// system name and security class, and for an NPC station its services and empty rigs.
    ///
    /// <para>Nothing is written for a park that already agrees, which is every park after the
    /// first load.</para>
    /// </summary>
    private async Task CorrectDerivedAsync(
        List<IndyStructure>               structures,
        Dictionary<int, ResolvedSystem>   systems,
        Dictionary<int, ResolvedFacility> facilities)
    {
        void Derive(IndyStructure s)
        {
            if (facilities.TryGetValue(s.Id, out var f))
            {
                if (f.Name is { } name)   { s.DisplayName = name; s.RealStructureName = name; }
                if (f.TypeKey is { } key) s.StructureTypeKey = key;
            }
            if (systems.TryGetValue(s.Id, out var r))
            {
                s.SystemName    = r.Name;
                s.SecurityClass = r.SecurityClass;
            }
            // After the hull, which the link may just have made an NPC station.
            if (s.StructureTypeKey == NpcStationKey) s.FacilityTax = NpcFacilityTax;
        }

        var changed = new List<int>();
        var retyped = new List<int>();
        foreach (var s in structures)
        {
            var before = (s.DisplayName, s.RealStructureName, s.StructureTypeKey, s.SystemName, s.SecurityClass, s.FacilityTax);
            Derive(s);
            if (before != (s.DisplayName, s.RealStructureName, s.StructureTypeKey, s.SystemName, s.SecurityClass, s.FacilityTax))
                changed.Add(s.Id);
            if (before.StructureTypeKey != s.StructureTypeKey)
                retyped.Add(s.Id);
        }

        var npc    = structures.Where(s => s.StructureTypeKey == NpcStationKey).ToList();
        var npcIds = npc.Select(s => s.Id).ToList();
        if (changed.Count == 0 && npc.Count == 0) return;

        await using var db = await _dbFactory.CreateDbContextAsync();

        if (changed.Count > 0)
            foreach (var entity in await db.IndyStructures.Where(s => changed.Contains(s.Id)).ToListAsync())
                Derive(entity);

        // Rigs a structure cannot carry come off: all of an NPC station's, and those that do not
        // fit a hull the link has just changed — as choosing another type by hand does. A hull
        // with no rig list at all (the SDE not imported) is left alone rather than stripped.
        var typeOf = structures.ToDictionary(s => s.Id, s => s.StructureTypeKey);
        foreach (var rig in await db.IndyStructureRigs
                     .Where(r => r.RigTypeId > 0 && (retyped.Contains(r.StructureId) || npcIds.Contains(r.StructureId)))
                     .ToListAsync())
        {
            var key  = typeOf[rig.StructureId];
            var fits = GetRigsForType(key);
            if (key == NpcStationKey || (fits.Count > 0 && fits.All(o => o.TypeId != rig.RigTypeId)))
                rig.RigTypeId = 0;
        }

        // An NPC station's services are the station's own: what its operation offers, as the
        // Upwell modules that do the same job — and none while it is not linked to a station.
        if (npc.Count > 0)
        {
            var opIds = npc.Select(s => facilities.GetValueOrDefault(s.Id)?.OperationId)
                           .OfType<int>().Distinct().ToList();

            var offered = (await db.SdeStationOperationServices.AsNoTracking()
                    .Where(o => opIds.Contains(o.OperationId)).ToListAsync())
                .GroupBy(o => o.OperationId)
                .ToDictionary(g => g.Key, g => g.Select(o => o.ServiceId).ToHashSet());

            var stored = (await db.IndyStructureServices.AsNoTracking()
                    .Where(v => npcIds.Contains(v.StructureId)).ToListAsync())
                .GroupBy(v => v.StructureId)
                .ToDictionary(g => g.Key, g => g.Select(v => v.TypeId).ToHashSet());

            foreach (var s in npc)
            {
                var services = facilities.GetValueOrDefault(s.Id)?.OperationId is int op
                            && offered.TryGetValue(op, out var ids)
                    ? ids
                    : new HashSet<int>();

                var wanted = NpcServiceModules.Where(m => services.Contains(m.ServiceId))
                                              .Select(m => m.ModuleTypeId).ToHashSet();

                if ((stored.GetValueOrDefault(s.Id) ?? new HashSet<int>()).SetEquals(wanted)) continue;

                await db.IndyStructureServices.Where(v => v.StructureId == s.Id).ExecuteDeleteAsync();
                foreach (var typeId in wanted)
                    db.IndyStructureServices.Add(new IndyStructureService { StructureId = s.Id, TypeId = typeId });
            }
        }

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Looks up what was typed or picked in a structure's system box. A real system brings its
    /// own spelling and security class, and locks the class; anything else unlocks it.
    /// </summary>
    private async Task ResolveTypedSystemAsync(StructureVm vm, string? name)
    {
        // A linked facility's system comes from the facility, not from the box.
        if (vm.RealStructureId is not null) return;

        var text = name?.Trim() ?? "";
        ResolvedSystem? hit = null;

        if (text.Length > 0)
        {
            var lower = text.ToLowerInvariant();
            await using var db = await _dbFactory.CreateDbContextAsync();
            // In the database: EF Core translates only the parameterless ToLower (to SQL LOWER),
            // not a culture overload or a StringComparison.
#pragma warning disable CA1311, CA1862
            var sys = await db.SdeSolarSystems.AsNoTracking()
                .Where(s => s.Name.ToLower() == lower)
                .Select(s => new { s.SolarSystemId, s.Name, s.Security })
                .FirstOrDefaultAsync();
#pragma warning restore CA1311, CA1862

            // A system's whole name as the interface shows it is the same system, and the box then
            // takes its English below, which is what the park saves and is matched by.
            if (sys is null)
            {
                await SdeNames.EnsureLoadedAsync();
                if (ShownSystemId(text) is int shownId)
                    sys = await db.SdeSolarSystems.AsNoTracking()
                        .Where(s => s.SolarSystemId == shownId)
                        .Select(s => new { s.SolarSystemId, s.Name, s.Security })
                        .FirstOrDefaultAsync();
            }

            if (sys is not null)
                hit = new ResolvedSystem(sys.SolarSystemId, sys.Name, SecurityClassFor(sys.SolarSystemId, sys.Security));
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // ⚠️ The box may have moved on while this was being looked up; an answer for older
            // text must not lock the class for newer.
            if (!string.Equals((vm.SystemName ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase)) return;

            vm.SystemId = hit?.SystemId;
            if (hit is not { } found) return;

            if (vm.SystemName != found.Name) vm.SystemName = found.Name;
            vm.SecurityClass = found.SecurityClass;
        });
    }

    /// <summary>The one system whose name in the interface language is <paramref name="text"/>,
    /// ignoring case. Null when none is — part of a name is still being typed — and when two are,
    /// since that says nothing about which was meant.</summary>
    private static int? ShownSystemId(string text)
    {
        var ids = SdeNames.Find(SdeNameKind.SolarSystem, text)
            .Where(id => string.Equals(SdeNames.SolarSystem(id, ""), text, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();
        return ids.Count == 1 ? (int)ids[0] : null;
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
        // Reload rig list when structure type changes
        var previousType = vm.StructureTypeKey;
        vm.WhenAnyValue(x => x.StructureTypeKey).Skip(1).SubscribeAsyncSafe(async key =>
        {
            var wasNpc = previousType == NpcStationKey;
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
            {
                await using var db = await _dbFactory.CreateDbContextAsync();
                await db.IndyStructureServices.Where(v => v.StructureId == vm.Id).ExecuteDeleteAsync();
            }
            if (wasNpc || key == NpcStationKey)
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

        foreach (var (key, label) in ProductionCategories)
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

    private void RefreshAssignmentOptions()
    {
        IReadOnlyList<StructureVm?> options = [null, .. Structures.Cast<StructureVm?>()];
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

    // ── Park name save ────────────────────────────────────────────────────

    /// <summary>Saves a rename to the park it was typed for, which need no longer be selected.</summary>
    private async Task SaveParkNameAsync(int id, string name)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var park = await db.IndyParks.FindAsync(id);
        if (park is null || park.Name == name) return;
        park.Name = name;
        await db.SaveChangesAsync();
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Parks.FirstOrDefault(p => p.Id == id) is { } item)
                item.Name = name;
        });

        ParksChanged?.Invoke();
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

        var securityClass = await SecurityClassOfAsync(sys.SystemId);

        await using (var db = await _dbFactory.CreateDbContextAsync())
        {
            // Two writes, not two per structure. Adding a dozen facilities used to take the write
            // lock twenty-four times in a row, and anything else saving during that window — a
            // throttled rename, a polling write — queued behind every one of them.
            var added = toAdd.Select(c => new IndyStructure
            {
                ParkId            = parkId,
                DisplayName       = c.Name,
                StructureTypeKey  = c.TypeKey,
                SystemName        = sys.Name,
                SecurityClass     = securityClass,
                RealStructureId   = c.StructureId,
                RealStructureName = c.Name,
            }).ToList();

            db.IndyStructures.AddRange(added);
            await db.SaveChangesAsync();   // ids are assigned here, so rigs need a second pass

            foreach (var s in added)
                for (int slot = 0; slot < 3; slot++)
                    db.IndyStructureRigs.Add(new IndyStructureRig
                    {
                        StructureId = s.Id, SlotIndex = slot, RigTypeId = 0,
                    });
            await db.SaveChangesAsync();
        }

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

    /// <summary>The park's security class for a system, which drives rig strength.</summary>
    private async Task<string> SecurityClassOfAsync(int systemId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var sec = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => s.SolarSystemId == systemId)
            .Select(s => (double?)s.Security)
            .FirstOrDefaultAsync();

        return SecurityClassFor(systemId, sec ?? 0);
    }

    /// <summary>
    /// A system's security class from its id and true security. One rule for bulk add, the
    /// system box and the loader, so the three cannot disagree about a border system.
    ///
    /// <para>⚠️ Low sec is any true security above 0.0, not a rounded one. A few systems (thirteen
    /// in the current SDE) sit between 0.0 and 0.05; the game shows them as 0.1 and treats them as
    /// low sec, but rounded to one decimal they read 0.0 and were classed null sec — the wrong rig
    /// bonus, and since the class follows the system and is locked, one nobody could correct.</para>
    /// </summary>
    private static string SecurityClassFor(int systemId, double security)
    {
        // Wormhole systems sit above 30000000 in their own id range and take no rig bonus band.
        if (systemId >= 31000000) return "wormhole";
        if (SecurityColors.Rounded(security) >= 0.5) return "highsec";
        return security > 0.0 ? "lowsec" : "nullsec";
    }

    private async Task AddStructureAsync()
    {
        if (_selectedPark is null) return;
        var parkId = _selectedPark.Id;

        var s = new IndyStructure
        {
            ParkId           = parkId,
            DisplayName      = IndustryText.DefaultStructureName,
            StructureTypeKey = "raitaru",
            SecurityClass    = "nullsec",
        };
        await using var db = await _dbFactory.CreateDbContextAsync();
        db.IndyStructures.Add(s);
        await db.SaveChangesAsync();

        for (int slot = 0; slot < 3; slot++)
            db.IndyStructureRigs.Add(new IndyStructureRig { StructureId = s.Id, SlotIndex = slot, RigTypeId = 0 });
        await db.SaveChangesAsync();

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            var vm = BuildStructureVm(s);
            var rigs = GetRigsForType(s.StructureTypeKey);
            for (int slot = 0; slot < 3; slot++)
                vm.RigSlots.Add(new RigSlotVm(slot, rigs, null));
            WireStructureVm(vm);
            Structures.Add(vm);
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

        await using var db = await _dbFactory.CreateDbContextAsync();
        var asgn = await db.IndyCategoryAssignments
            .Where(a => a.StructureId == vm.Id).ToListAsync();
        foreach (var a in asgn) a.StructureId = null;
        await db.IndyStructureRigs.Where(r => r.StructureId == vm.Id).ExecuteDeleteAsync();
        // Service modules were never deleted here, so every structure removed since they existed
        // left its service rows behind against an id nothing uses — as the park delete once did.
        await db.IndyStructureServices.Where(s => s.StructureId == vm.Id).ExecuteDeleteAsync();
        await db.IndyStructures.Where(s => s.Id == vm.Id).ExecuteDeleteAsync();
        await db.SaveChangesAsync();

        bool wasDefault = vm.IsDefaultFacility;

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            Structures.Remove(vm);
            foreach (var a in Assignments)
                if (a.Selected?.Id == vm.Id) a.Selected = null;
            foreach (var e in ItemExceptions)
                if (e.Selected?.Id == vm.Id) e.Selected = null;
            RefreshAssignmentOptions();
        });

        // Deleting the catch-all would leave the park without one, and every unclassified
        // item would then plan with no structure. Hand it to whatever is left.
        if (wasDefault)
        {
            var successor = Structures.FirstOrDefault();
            if (successor is not null)
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                    () => successor.IsDefaultFacility = true);
            else
                await PersistDefaultStructureAsync(vm.ParkId, null);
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

        await PersistDefaultStructureAsync(_selectedPark.Id, vm.Id);
    }

    private async Task PersistDefaultStructureAsync(int parkId, int? structureId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var park = await db.IndyParks.FindAsync(parkId);
        if (park is null) return;
        park.DefaultStructureId = structureId;
        await db.SaveChangesAsync();
    }

    private async Task SaveStructureDbAsync(StructureVm vm)
    {
        if (_suppressSave) return;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.IndyStructures.FindAsync(vm.Id);
        if (entity is null) return;
        entity.DisplayName      = vm.DisplayName;
        entity.StructureTypeKey = vm.StructureTypeKey;
        entity.SystemName       = vm.SystemName;
        entity.SecurityClass    = vm.SecurityClass;
        entity.FacilityTax        = vm.FacilityTax;
        entity.RealStructureId    = vm.RealStructureId;
        entity.RealStructureName  = vm.RealStructureName;
        await db.SaveChangesAsync();
    }

    private async Task SaveRigSlotAsync(StructureVm structure, RigSlotVm slot)
    {
        if (_suppressSave) return;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.IndyStructureRigs.FirstOrDefaultAsync(r =>
            r.StructureId == structure.Id && r.SlotIndex == slot.SlotIndex);
        if (entity is null) return;
        entity.RigTypeId = slot.Selected?.TypeId ?? 0;
        await db.SaveChangesAsync();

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

        await using var db = await _dbFactory.CreateDbContextAsync();
        db.IndyStructureServices.Add(new IndyStructureService
        {
            StructureId = structure.Id, TypeId = pick.TypeId,
        });
        await db.SaveChangesAsync();

        structure.Services.Add(new ServiceModuleVm(structure, pick.TypeId, pick.Name));
        structure.ServiceToAdd = null;

        await PushFittingAsync(structure);
    }

    private async Task RemoveServiceAsync(StructureVm structure, ServiceModuleVm service)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await db.IndyStructureServices
            .Where(s => s.StructureId == structure.Id && s.TypeId == service.TypeId)
            .ExecuteDeleteAsync();

        structure.Services.Remove(service);

        await PushFittingAsync(structure);
    }

    private async Task SaveAllRigSlotsAsync(StructureVm vm)
    {
        foreach (var slot in vm.RigSlots)
            await SaveRigSlotAsync(vm, slot);
    }

    // ── Category assignment save ──────────────────────────────────────────

    private async Task SaveAssignmentAsync(CategoryAssignmentVm vm)
    {
        if (_suppressSave || _selectedPark is null) return;
        var parkId = _selectedPark.Id;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.IndyCategoryAssignments.FirstOrDefaultAsync(a =>
            a.ParkId == parkId && a.CategoryKey == vm.CategoryKey);
        if (entity is null)
        {
            entity = new IndyCategoryAssignment { ParkId = parkId, CategoryKey = vm.CategoryKey };
            db.IndyCategoryAssignments.Add(entity);
        }
        entity.StructureId = vm.Selected?.Id;
        await db.SaveChangesAsync();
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
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ItemSearchResults.Clear());
            return;
        }
        // The names are English. What is typed may be the name shown, in the interface language,
        // which finds the types it names by id.
        await SdeNames.EnsureLoadedAsync();
        var shownIds = SdeNames.Find(SdeNameKind.Type, text).Select(id => (int)id).ToList();

        await using var db = await _dbFactory.CreateDbContextAsync();
        var lower = text.ToLowerInvariant();
        // Ranked, not just alphabetical. A plain A-Z ordering buries the thing being
        // searched for: "Hel" matches Shield, Helium, Sheltered and hundreds more, and
        // the ship itself sorts past the cut. Exact match first, then names starting
        // with the term, then the rest; shorter names win ties, so "Hel" beats
        // "Hel Blueprint". In the database: EF Core translates only the parameterless ToLower
        // (to SQL LOWER), not a culture overload or a StringComparison.
#pragma warning disable CA1311, CA1862
        var results = await db.SdeTypes
            .Where(t => t.Published && (t.Name.ToLower().Contains(lower) || shownIds.Contains(t.TypeId)))
            .OrderBy(t => t.Name.ToLower() == lower            ? 0
                        : t.Name.ToLower().StartsWith(lower)   ? 1
                        : 2)
            .ThenBy(t => t.Name.Length)
            .ThenBy(t => t.Name)
            .Take(200)
            .Select(t => new ItemSearchResult(t.TypeId, t.Name))
            .ToListAsync();
#pragma warning restore CA1311, CA1862

        // The SQL can rank only the English. Where the text may be the name shown, each result is
        // ranked again by the same rule, on whichever of its two names holds the text.
        if (shownIds.Count > 0)
            results = [.. results
                .Select(r => (Result: r,
                              Name: r.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ? r.Name : r.DisplayName))
                .OrderBy(x => x.Name.Equals(text, StringComparison.OrdinalIgnoreCase)     ? 0
                            : x.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1
                            : 2)
                .ThenBy(x => x.Name.Length)
                .ThenBy(x => x.Name, StringComparer.CurrentCulture)
                .Select(x => x.Result)];

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            ItemSearchResults.Clear();
            foreach (var r in results) ItemSearchResults.Add(r);
        });
    }

    private async Task AddItemExceptionAsync(ItemSearchResult item)
    {
        if (_selectedPark is null) return;
        if (ItemExceptions.Any(e => e.TypeId == item.TypeId)) return;

        var parkId = _selectedPark.Id;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var entity = new IndyItemException { ParkId = parkId, TypeId = item.TypeId, TypeName = item.Name };
        db.IndyItemExceptions.Add(entity);
        await db.SaveChangesAsync();

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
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
        await using var db = await _dbFactory.CreateDbContextAsync();
        await db.IndyItemExceptions.Where(e => e.Id == vm.Id).ExecuteDeleteAsync();
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ItemExceptions.Remove(vm));
    }

    private async Task SaveItemExceptionAsync(ItemExceptionVm vm)
    {
        if (_suppressSave) return;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.IndyItemExceptions.FindAsync(vm.Id);
        if (entity is null) return;
        entity.StructureId = vm.Selected?.Id;
        await db.SaveChangesAsync();
    }

    // ── Export / Import ───────────────────────────────────────────────────

    public async Task ExportCurrentParkAsync(Stream stream)
    {
        if (_selectedPark is null) return;
        var parkId = _selectedPark.Id;

        await using var db = await _dbFactory.CreateDbContextAsync();
        var park       = await db.IndyParks.AsNoTracking().FirstOrDefaultAsync(p => p.Id == parkId);
        if (park is null) return;
        var structures = await db.IndyStructures.AsNoTracking().Where(s => s.ParkId == parkId).OrderBy(s => s.Id).ToListAsync();
        var structIds  = structures.Select(s => s.Id).ToList();
        var rigs       = await db.IndyStructureRigs.AsNoTracking().Where(r => structIds.Contains(r.StructureId)).ToListAsync();
        var services   = await db.IndyStructureServices.AsNoTracking().Where(s => structIds.Contains(s.StructureId)).ToListAsync();
        var catAsgn    = await db.IndyCategoryAssignments.AsNoTracking().Where(a => a.ParkId == parkId).ToListAsync();
        var itemExc    = await db.IndyItemExceptions.AsNoTracking().Where(e => e.ParkId == parkId).ToListAsync();

        var dto = new ParkExportDto(
            park.Name,
            structures.Select((s, i) => new StructureExportDto(
                s.DisplayName, s.StructureTypeKey, s.SystemName, s.SecurityClass,
                Enumerable.Range(0, 3).Select(slot =>
                    rigs.FirstOrDefault(r => r.StructureId == s.Id && r.SlotIndex == slot)?.RigTypeId ?? 0
                ).ToList(),
                s.RealStructureId, s.RealStructureName,
                services.Where(v => v.StructureId == s.Id).Select(v => v.TypeId).ToList()
            )).ToList(),
            catAsgn.Select(a => new CategoryAssignmentExportDto(
                a.CategoryKey,
                a.StructureId is int sid ? structures.FindIndex(s => s.Id == sid) : (int?)-1
            )).ToList(),
            itemExc.Select(e => new ItemExceptionExportDto(
                e.TypeId, e.TypeName,
                e.StructureId is int sid ? structures.FindIndex(s => s.Id == sid) : (int?)-1
            )).ToList()
        );

        await JsonSerializer.SerializeAsync(stream, dto, ExportJson);
    }

    private static readonly JsonSerializerOptions ExportJson = new() { WriteIndented = true };

    public async Task ImportParkAsync(Stream stream)
    {
        ParkExportDto? dto;
        try { dto = await JsonSerializer.DeserializeAsync<ParkExportDto>(stream); }
        catch { return; }
        if (dto is null) return;

        await using var db = await _dbFactory.CreateDbContextAsync();

        // Imported into an empty list, it is the first park, and so the default — as when added.
        var park = new IndyPark { Name = dto.Name, IsDefault = !await db.IndyParks.AnyAsync() };
        db.IndyParks.Add(park);
        await db.SaveChangesAsync();

        var structureIds = new List<int>();
        var pendingRigs  = new List<(IndyStructure Structure, List<int> RigTypeIds, List<int> ServiceTypeIds)>();

        foreach (var s in dto.Structures)
        {
            var structure = new IndyStructure
            {
                ParkId            = park.Id,
                DisplayName       = s.DisplayName,
                StructureTypeKey  = s.StructureTypeKey,
                SystemName        = s.SystemName,
                SecurityClass     = s.SecurityClass,
                // Carried so an imported park is usable immediately: without the link there is
                // no real facility behind it, so nothing can check materials or read its rigs.
                RealStructureId   = s.RealStructureId,
                RealStructureName = s.RealStructureName,
            };
            db.IndyStructures.Add(structure);
            pendingRigs.Add((structure, s.RigTypeIds, s.ServiceTypeIds ?? []));
        }

        // One write for every structure, then one for every rig slot — not two per structure in
        // the loop. A park with a dozen facilities took the write lock two dozen times in a row,
        // and anything else saving during that stretch queued behind all of them.
        await db.SaveChangesAsync();   // assigns the ids the rigs need
        structureIds.AddRange(pendingRigs.Select(p => p.Structure.Id));

        // ── The facilities the park is linked to ───────────────────────────────
        //
        // A park shared with someone else names structures they have very likely never met, and a
        // link to an id with no row behind it is a link to nothing: the fitting push refuses to
        // invent a structure record (IndyStructureLinkService.ParkToRealAsync), so the facility
        // would be missing from the Structure Browser and the park's rigs would never reach it.
        //
        // So the import seeds the row itself, the same way the Structure Browser's add-by-id does
        // for a structure ESI cannot resolve — id, the name the export carried, the hull the park
        // entry names, and marked as the user's rather than ESI's.
        //
        // ⚠️ The system is deliberately NOT taken from the park entry. A park's structures need not
        // all be in the park's own system: of the fourteen entries in one real park, two link to
        // structures in two other systems. So SolarSystemId, the owner and the position
        // stay empty until something that actually knows — ESI, or the EVE Ref snapshot — fills
        // them in. The resolve kicked off below is what asks.
        var linkedIds = pendingRigs
            .Select(p => p.Structure)
            .Where(s => s.RealStructureId is > 0)
            .ToList();

        // The facilities this import is the first to mention. Only these are seeded, and only
        // these are worth an ESI call — a structure already in the table has been through the
        // lookup once and is kept current by the sweep like any other.
        var newFacilityIds = new List<long>();

        if (linkedIds.Count > 0)
        {
            var wanted = linkedIds.Select(s => s.RealStructureId!.Value).Distinct().ToList();
            var known  = await db.Structures.AsNoTracking()
                .Where(s => wanted.Contains(s.StructureId))
                .Select(s => s.StructureId)
                .ToListAsync();

            newFacilityIds.AddRange(wanted.Except(known));

            foreach (var missing in newFacilityIds)
            {
                var named = linkedIds.First(s => s.RealStructureId == missing);
                db.Structures.Add(new Structure
                {
                    StructureId = missing,
                    Name        = named.RealStructureName,
                    TypeId      = IndyBulkAddService.TypeIdForKey(named.StructureTypeKey),
                    UpdatedBy   = StructureSource.User,
                    UpdatedAt   = DateTimeOffset.UtcNow,
                });
            }

            if (newFacilityIds.Count > 0) await db.SaveChangesAsync();
        }

        foreach (var (structure, rigTypeIds, serviceTypeIds) in pendingRigs)
        {
            for (int slot = 0; slot < 3; slot++)
            {
                db.IndyStructureRigs.Add(new IndyStructureRig
                {
                    StructureId = structure.Id,
                    SlotIndex   = slot,
                    RigTypeId   = slot < rigTypeIds.Count ? rigTypeIds[slot] : 0,
                });
            }

            foreach (var typeId in serviceTypeIds.Where(t => t > 0).Distinct())
                db.IndyStructureServices.Add(new IndyStructureService
                {
                    StructureId = structure.Id,
                    TypeId      = typeId,
                });
        }
        await db.SaveChangesAsync();

        // With the rigs and services stored, settle the fitting on each linked facility.
        // AdoptOnLinkAsync rather than a push: this is a link being made, not an edit, so a
        // structure the importer already knows something about — from assets or from a fitting
        // they typed themselves — keeps what it knows, and only one nobody can describe takes the
        // park's word for it. That is also what makes a re-import safe.
        if (_indyLink is not null)
            foreach (var s in linkedIds)
                await _indyLink.AdoptOnLinkAsync(s.Id);

        // Ask ESI about the facilities this import introduced, and wait for the answer: when the
        // import returns the park should be finished, not still filling itself in. Only the new
        // ones — a facility already in the table needs no call, and the sweep keeps it current the
        // same as every other structure. A structure the importer cannot dock at keeps the name
        // and hull the export carried, which is what those are for.
        if (newFacilityIds.Count > 0 && _polling is not null)
            await _polling.Structures.ResolveNowAsync(newFacilityIds);

        foreach (var a in dto.Assignments)
        {
            db.IndyCategoryAssignments.Add(new IndyCategoryAssignment
            {
                ParkId      = park.Id,
                CategoryKey = a.CategoryKey,
                StructureId = a.StructureIndex is >= 0 and int idx && idx < structureIds.Count
                              ? structureIds[idx] : null,
            });
        }
        // Seed any missing category assignments
        foreach (var (key, _) in ProductionCategories)
        {
            if (!dto.Assignments.Any(a => a.CategoryKey == key))
                db.IndyCategoryAssignments.Add(new IndyCategoryAssignment { ParkId = park.Id, CategoryKey = key });
        }
        await db.SaveChangesAsync();

        foreach (var e in dto.ItemExceptions)
        {
            db.IndyItemExceptions.Add(new IndyItemException
            {
                ParkId      = park.Id,
                TypeId      = e.TypeId,
                TypeName    = e.TypeName,
                StructureId = e.StructureIndex is >= 0 and int idx && idx < structureIds.Count
                              ? structureIds[idx] : null,
            });
        }
        await db.SaveChangesAsync();

        var item = new IndyParkListItem(park.Id, park.Name, park.IsDefault);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            Parks.Add(item);
            SelectedPark = item;
        });

        ParksChanged?.Invoke();
    }
}

// ── Export DTOs (file format) ─────────────────────────────────────────────────

file record ParkExportDto(
    string Name,
    List<StructureExportDto> Structures,
    List<CategoryAssignmentExportDto> Assignments,
    List<ItemExceptionExportDto> ItemExceptions
);

file record StructureExportDto(
    string DisplayName,
    string StructureTypeKey,
    string SystemName,
    string SecurityClass,
    List<int> RigTypeIds,
    // Optional with defaults so files written before the link existed still deserialise. They
    // import unlinked, which is exactly what they were.
    long? RealStructureId = null,
    string RealStructureName = "",
    // Likewise: a file written before services were exported imports with none, which is what it
    // described. Null rather than an empty list so the two cases stay distinguishable.
    List<int>? ServiceTypeIds = null
);

file record CategoryAssignmentExportDto(string CategoryKey, int? StructureIndex);
file record ItemExceptionExportDto(int TypeId, string TypeName, int? StructureIndex);
