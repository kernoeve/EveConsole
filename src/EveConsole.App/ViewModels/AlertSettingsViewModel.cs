using EveConsole.Data;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>
/// Which conditions the Overview raises alerts for. Every rule is saved the moment it is changed.
/// </summary>
public class AlertSettingsViewModel : ReactiveObject
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AutoSave                        _autoSave;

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

    /// <param name="dbFactory">⚠️ A context per load and per save, not one held: the Overview
    /// reloads these while the Settings tab may be saving them, and one context cannot run both.</param>
    public AlertSettingsViewModel(IDbContextFactory<AppDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
        _autoSave  = new AutoSave(SaveAsync,
            ex => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));

        // Every rule is a tick box or a number picker, so each change is saved at once.
        Changed.Subscribe(e => { if (e.PropertyName != nameof(Status)) _autoSave.Changed(); });
    }

    /// <summary>Saves a change still waiting — the Settings window, closing.</summary>
    public Task FlushAsync() => _autoSave.FlushAsync();

    public async Task LoadAsync()
    {
        var s = await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
            return await db.AlertSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1).ConfigureAwait(false);
        });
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

    private async Task SaveAsync()
    {
        int days      = (int)Math.Clamp(SkillQueueEmptyDays, 1, 365);
        // ⚠️ bool, never 1/0: these columns are BOOLEAN on PostgreSQL, which refuses an integer
        // for one, so every save of this tab failed there — every box came back ticked on the next
        // open. SQLite stores a bool as 1/0 anyway.
        bool empty     = SkillQueueEmpty;
        bool paused    = SkillQueuePaused;
        bool emptyDay  = SkillQueueEmptyInDays;
        bool safety    = AssetSafety;
        bool inactive  = InactiveStandingProjects;
        bool buyOrders = StandingBuyOrdersAttention;
        bool unrigged  = UnriggedIndustryJobs;
        bool ready     = IndustryJobsReady;
        bool outstanding = OutstandingContracts;
        bool expiring  = ExpiringContracts;
        bool piExtract = PiExtractors;
        bool piStorage = PiStorage;
        bool piInputs  = PiInputs;
        bool piSlots   = PiFreeSlots;
        bool mail      = UnreadMail;
        bool stFuel    = StructureFuel;
        int  stDays    = (int)Math.Clamp(StructureFuelDays, 1, 60);
        bool stAttack  = StructureAttacked;
        bool stMissing = StructureFitMissing;
        bool stWrong   = StructureFitWrong;
        bool stAmmo    = StructureAmmoLow;
        int  stAmmoPct = (int)Math.Clamp(StructureAmmoPct, 1, 100);
        bool stFighter = StructureFightersLow;
        int  stFighterPct = (int)Math.Clamp(StructureFightersPct, 1, 100);
        bool denAnarchy = DenAnarchy;
        int  denLevel   = (int)Math.Clamp(DenAnarchyLevel, 0, 4);
        bool denAttack  = DenAttacked;
        bool denMto     = DenNewMto;

        // Read above, on the UI thread; written off it.
        await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
            // "PiStaleData" is retired (see AlertSettings) but still NOT NULL, so a first save names it.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "AlertSettings"
                    ("Id","SkillQueueEmpty","SkillQueuePaused","SkillQueueEmptyInDays","SkillQueueEmptyDays","AssetSafety","InactiveStandingProjects","StandingBuyOrdersAttention","UnriggedIndustryJobs","IndustryJobsReady","OutstandingContracts","ExpiringContracts",
                     "PiExtractors","PiStorage","PiInputs","PiFreeSlots","PiStaleData","UnreadMail",
                     "StructureFuel","StructureFuelDays","StructureAttacked","StructureFitMissing","StructureFitWrong",
                     "StructureAmmoLow","StructureAmmoPct","StructureFightersLow","StructureFightersPct",
                     "DenAnarchy","DenAnarchyLevel","DenAttacked","DenNewMto")
                VALUES (1,{empty},{paused},{emptyDay},{days},{safety},{inactive},{buyOrders},{unrigged},{ready},{outstanding},{expiring},
                        {piExtract},{piStorage},{piInputs},{piSlots},{false},{mail},
                        {stFuel},{stDays},{stAttack},{stMissing},{stWrong},{stAmmo},{stAmmoPct},{stFighter},{stFighterPct},
                        {denAnarchy},{denLevel},{denAttack},{denMto})
                ON CONFLICT("Id") DO UPDATE SET
                    "SkillQueueEmpty"             = excluded."SkillQueueEmpty",
                    "SkillQueuePaused"            = excluded."SkillQueuePaused",
                    "SkillQueueEmptyInDays"       = excluded."SkillQueueEmptyInDays",
                    "SkillQueueEmptyDays"         = excluded."SkillQueueEmptyDays",
                    "AssetSafety"                 = excluded."AssetSafety",
                    "InactiveStandingProjects"    = excluded."InactiveStandingProjects",
                    "StandingBuyOrdersAttention"  = excluded."StandingBuyOrdersAttention",
                    "UnriggedIndustryJobs"        = excluded."UnriggedIndustryJobs",
                    "IndustryJobsReady"           = excluded."IndustryJobsReady",
                    "OutstandingContracts"        = excluded."OutstandingContracts",
                    "ExpiringContracts"           = excluded."ExpiringContracts",
                    "PiExtractors"                = excluded."PiExtractors",
                    "PiStorage"                   = excluded."PiStorage",
                    "PiInputs"                    = excluded."PiInputs",
                    "PiFreeSlots"                 = excluded."PiFreeSlots",
                    "UnreadMail"                  = excluded."UnreadMail",
                    "StructureFuel"               = excluded."StructureFuel",
                    "StructureFuelDays"           = excluded."StructureFuelDays",
                    "StructureAttacked"           = excluded."StructureAttacked",
                    "StructureFitMissing"         = excluded."StructureFitMissing",
                    "StructureFitWrong"           = excluded."StructureFitWrong",
                    "StructureAmmoLow"            = excluded."StructureAmmoLow",
                    "StructureAmmoPct"            = excluded."StructureAmmoPct",
                    "StructureFightersLow"        = excluded."StructureFightersLow",
                    "StructureFightersPct"        = excluded."StructureFightersPct",
                    "DenAnarchy"                  = excluded."DenAnarchy",
                    "DenAnarchyLevel"             = excluded."DenAnarchyLevel",
                    "DenAttacked"                 = excluded."DenAttacked",
                    "DenNewMto"                   = excluded."DenNewMto"
                """).ConfigureAwait(false);
        });

        _ = _autoSave.FlashAsync(s => Status = s, SettingsText.Saved);
    }
}
