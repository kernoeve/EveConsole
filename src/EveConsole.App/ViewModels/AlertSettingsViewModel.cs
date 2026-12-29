using ReactiveUI.Reactive;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.ViewModels;

/// <summary>
/// Which conditions the Overview raises alerts for. Every rule is saved the moment it is changed.
/// </summary>
public class AlertSettingsViewModel : ReactiveObject
{
    private readonly AlertSettingsStore _store;
    private readonly AutoSave           _autoSave;

    private bool    _skillQueueEmpty       = true;
    private bool    _skillQueuePaused      = true;
    private bool    _skillQueueEmptyInDays = true;
    private decimal _skillQueueEmptyDays   = 30;
    private bool    _assetSafety                = true;
    private bool    _inactiveStandingProjects   = true;
    private bool    _standingBuyOrdersAttention = true;
    private bool    _unriggedIndustryJobs       = true;
    private string  _status                    = "";

    public bool SkillQueueEmpty
    {
        get => _skillQueueEmpty;
        set => this.RaiseAndSetIfChanged(ref _skillQueueEmpty, value);
    }

    public bool SkillQueuePaused
    {
        get => _skillQueuePaused;
        set => this.RaiseAndSetIfChanged(ref _skillQueuePaused, value);
    }

    public bool SkillQueueEmptyInDays
    {
        get => _skillQueueEmptyInDays;
        set => this.RaiseAndSetIfChanged(ref _skillQueueEmptyInDays, value);
    }

    // decimal so Avalonia NumericUpDown binds without a converter
    public decimal SkillQueueEmptyDays
    {
        get => _skillQueueEmptyDays;
        set => this.RaiseAndSetIfChanged(ref _skillQueueEmptyDays, value);
    }

    public bool AssetSafety
    {
        get => _assetSafety;
        set => this.RaiseAndSetIfChanged(ref _assetSafety, value);
    }

    public bool InactiveStandingProjects
    {
        get => _inactiveStandingProjects;
        set => this.RaiseAndSetIfChanged(ref _inactiveStandingProjects, value);
    }

    public bool StandingBuyOrdersAttention
    {
        get => _standingBuyOrdersAttention;
        set => this.RaiseAndSetIfChanged(ref _standingBuyOrdersAttention, value);
    }

    public bool UnriggedIndustryJobs
    {
        get => _unriggedIndustryJobs;
        set => this.RaiseAndSetIfChanged(ref _unriggedIndustryJobs, value);
    }

    private bool _industryJobsReady = true;
    public bool IndustryJobsReady
    {
        get => _industryJobsReady;
        set => this.RaiseAndSetIfChanged(ref _industryJobsReady, value);
    }

    private bool _outstandingContracts = true;
    public bool OutstandingContracts
    {
        get => _outstandingContracts;
        set => this.RaiseAndSetIfChanged(ref _outstandingContracts, value);
    }

    private bool _expiringContracts = true;
    public bool ExpiringContracts
    {
        get => _expiringContracts;
        set => this.RaiseAndSetIfChanged(ref _expiringContracts, value);
    }

    // Planetary Industry: only the characters that do PI. The lead times are on Settings → Industry.
    private bool _piExtractors = true;
    public bool PiExtractors { get => _piExtractors; set => this.RaiseAndSetIfChanged(ref _piExtractors, value); }

    private bool _piStorage = true;
    public bool PiStorage { get => _piStorage; set => this.RaiseAndSetIfChanged(ref _piStorage, value); }

    private bool _piInputs = true;
    public bool PiInputs { get => _piInputs; set => this.RaiseAndSetIfChanged(ref _piInputs, value); }

    private bool _piFreeSlots = true;
    public bool PiFreeSlots { get => _piFreeSlots; set => this.RaiseAndSetIfChanged(ref _piFreeSlots, value); }

    private bool _unreadMail = true;
    public bool UnreadMail { get => _unreadMail; set => this.RaiseAndSetIfChanged(ref _unreadMail, value); }

    // Structures: only corporations with structure alerts on (Settings → Corporations). The fit
    // each structure type should carry is set on Corp Structures → Config.
    private bool _structureFuel = true;
    public bool StructureFuel { get => _structureFuel; set => this.RaiseAndSetIfChanged(ref _structureFuel, value); }

    private decimal _structureFuelDays = 3;
    public decimal StructureFuelDays { get => _structureFuelDays; set => this.RaiseAndSetIfChanged(ref _structureFuelDays, value); }

    private bool _structureAttacked = true;
    public bool StructureAttacked { get => _structureAttacked; set => this.RaiseAndSetIfChanged(ref _structureAttacked, value); }

    private bool _structureFitMissing = true;
    public bool StructureFitMissing { get => _structureFitMissing; set => this.RaiseAndSetIfChanged(ref _structureFitMissing, value); }

    private bool _structureFitWrong = true;
    public bool StructureFitWrong { get => _structureFitWrong; set => this.RaiseAndSetIfChanged(ref _structureFitWrong, value); }

    private bool _structureAmmoLow = true;
    public bool StructureAmmoLow { get => _structureAmmoLow; set => this.RaiseAndSetIfChanged(ref _structureAmmoLow, value); }

    private decimal _structureAmmoPct = 50;
    public decimal StructureAmmoPct { get => _structureAmmoPct; set => this.RaiseAndSetIfChanged(ref _structureAmmoPct, value); }

    private bool _structureFightersLow = true;
    public bool StructureFightersLow { get => _structureFightersLow; set => this.RaiseAndSetIfChanged(ref _structureFightersLow, value); }

    private decimal _structureFightersPct = 50;
    public decimal StructureFightersPct { get => _structureFightersPct; set => this.RaiseAndSetIfChanged(ref _structureFightersPct, value); }

    private bool _denAnarchy = true;
    public bool DenAnarchy { get => _denAnarchy; set => this.RaiseAndSetIfChanged(ref _denAnarchy, value); }

    private decimal _denAnarchyLevel = 3;
    /// <summary>The anarchy level, 0–4, a den is raised at.</summary>
    public decimal DenAnarchyLevel { get => _denAnarchyLevel; set => this.RaiseAndSetIfChanged(ref _denAnarchyLevel, value); }

    private bool _denAttacked = true;
    public bool DenAttacked { get => _denAttacked; set => this.RaiseAndSetIfChanged(ref _denAttacked, value); }

    private bool _denNewMto = true;
    public bool DenNewMto { get => _denNewMto; set => this.RaiseAndSetIfChanged(ref _denNewMto, value); }

    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    public AlertSettingsViewModel(AlertSettingsStore store)
    {
        _store    = store;
        _autoSave = new AutoSave(SaveAsync,
            ex => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));

        // Every rule is a tick box or a number picker, so each change is saved at once.
        Changed.Subscribe(e => { if (e.PropertyName != nameof(Status)) _autoSave.Changed(); });
    }

    /// <summary>Saves a change still waiting — the Settings window, closing.</summary>
    public Task FlushAsync() => _autoSave.FlushAsync();

    public async Task LoadAsync()
    {
        var s = await Task.Run(() => _store.LoadAsync());
        if (s is null) return;

        // ⚠️ Not over a change still being saved: the tab is newer than what was just read, and
        // putting the old value back would have the save write the old value too.
        if (_autoSave.IsPending) return;

        using var loading = _autoSave.Suspend();
        SkillQueueEmpty       = s.SkillQueueEmpty;
        SkillQueuePaused      = s.SkillQueuePaused;
        SkillQueueEmptyInDays = s.SkillQueueEmptyInDays;
        SkillQueueEmptyDays   = s.SkillQueueEmptyDays;
        AssetSafety                = s.AssetSafety;
        InactiveStandingProjects   = s.InactiveStandingProjects;
        StandingBuyOrdersAttention = s.StandingBuyOrdersAttention;
        UnriggedIndustryJobs       = s.UnriggedIndustryJobs;
        IndustryJobsReady          = s.IndustryJobsReady;
        OutstandingContracts       = s.OutstandingContracts;
        ExpiringContracts          = s.ExpiringContracts;
        PiExtractors               = s.PiExtractors;
        PiStorage                  = s.PiStorage;
        PiInputs                   = s.PiInputs;
        PiFreeSlots                = s.PiFreeSlots;
        UnreadMail                 = s.UnreadMail;
        StructureFuel              = s.StructureFuel;
        StructureFuelDays          = s.StructureFuelDays;
        StructureAttacked          = s.StructureAttacked;
        StructureFitMissing        = s.StructureFitMissing;
        StructureFitWrong          = s.StructureFitWrong;
        StructureAmmoLow           = s.StructureAmmoLow;
        StructureAmmoPct           = s.StructureAmmoPct;
        StructureFightersLow       = s.StructureFightersLow;
        StructureFightersPct       = s.StructureFightersPct;
        DenAnarchy                 = s.DenAnarchy;
        DenAnarchyLevel            = s.DenAnarchyLevel;
        DenAttacked                = s.DenAttacked;
        DenNewMto                  = s.DenNewMto;
    }

    /// <summary>The rules as the tab has them, each within its limits.</summary>
    public AlertSettings ToSettings() => new AlertSettings
    {
        SkillQueueEmptyDays        = (int)Math.Clamp(SkillQueueEmptyDays, 1, 365),
        SkillQueueEmpty            = SkillQueueEmpty,
        SkillQueuePaused           = SkillQueuePaused,
        SkillQueueEmptyInDays      = SkillQueueEmptyInDays,
        AssetSafety                = AssetSafety,
        InactiveStandingProjects   = InactiveStandingProjects,
        StandingBuyOrdersAttention = StandingBuyOrdersAttention,
        UnriggedIndustryJobs       = UnriggedIndustryJobs,
        IndustryJobsReady          = IndustryJobsReady,
        OutstandingContracts       = OutstandingContracts,
        ExpiringContracts          = ExpiringContracts,
        PiExtractors               = PiExtractors,
        PiStorage                  = PiStorage,
        PiInputs                   = PiInputs,
        PiFreeSlots                = PiFreeSlots,
        UnreadMail                 = UnreadMail,
        StructureFuel              = StructureFuel,
        StructureFuelDays          = (int)Math.Clamp(StructureFuelDays, 1, 60),
        StructureAttacked          = StructureAttacked,
        StructureFitMissing        = StructureFitMissing,
        StructureFitWrong          = StructureFitWrong,
        StructureAmmoLow           = StructureAmmoLow,
        StructureAmmoPct           = (int)Math.Clamp(StructureAmmoPct, 1, 100),
        StructureFightersLow       = StructureFightersLow,
        StructureFightersPct       = (int)Math.Clamp(StructureFightersPct, 1, 100),
        DenAnarchy                 = DenAnarchy,
        DenAnarchyLevel            = (int)Math.Clamp(DenAnarchyLevel, 0, 4),
        DenAttacked                = DenAttacked,
        DenNewMto                  = DenNewMto,
    };

    private async Task SaveAsync()
    {
        var settings = ToSettings();   // read here, on the UI thread; written off it
        await Task.Run(() => _store.SaveAsync(settings));

        _ = _autoSave.FlashAsync(s => Status = s, SettingsText.Saved);
    }
}
