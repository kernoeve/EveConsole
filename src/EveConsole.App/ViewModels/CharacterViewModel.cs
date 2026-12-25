using System.Collections.ObjectModel;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Media;
using Avalonia.Threading;
using EveConsole.Api;
using EveConsole.Auth;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

public record SkillQueueItemVm(
    int             QueuePosition,
    string          SkillName,
    int             FinishedLevel,
    DateTimeOffset? FinishDate);

/// <summary>
/// A corporation on Settings → Corporations: whether it is personal — the same setting as the tick
/// box on ESI Tokens, either place changing both — and whether the structure alerts cover it.
/// Each is saved as it is ticked.
/// </summary>
public sealed class CorpSettingsRowVm(Corporation corp, Action<Corporation, bool> setPersonal, Action<Corporation, bool> setAlerts)
    : ReactiveObject
{
    public Corporation Corp => corp;
    public string Name   => corp.Name;
    public string Ticker => corp.Ticker;

    public bool IsPersonal
    {
        get => corp.IsPersonal;
        set { if (value == corp.IsPersonal) return; setPersonal(corp, value); this.RaisePropertyChanged(); }
    }

    public bool StructureAlerts
    {
        get => corp.StructureAlerts;
        set { if (value == corp.StructureAlerts) return; setAlerts(corp, value); this.RaisePropertyChanged(); }
    }

    /// <summary>The personal flag changed elsewhere (ESI Tokens).</summary>
    internal void PersonalChanged() => this.RaisePropertyChanged(nameof(IsPersonal));
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "Lives as long as the app (made once by the main window's view model); the token sources and gates it owns hold no unmanaged resources.")]
public class CharacterViewModel : ReactiveObject
{
    private readonly EsiAuthService _auth;
    private readonly EsiClient      _esi;
    private readonly AppDbContext   _db;
    private readonly AppErrorLogger? _errors;

    // -----------------------------------------------------------------------
    // Bindable collections
    // -----------------------------------------------------------------------

    public ObservableCollection<Character>        Characters      { get; } = [];
    public ObservableCollection<Corporation>      Corporations    { get; } = [];
    public ObservableCollection<SkillQueueItemVm> SkillQueue      { get; } = [];
    public ObservableCollection<CharacterListItem> CharacterListItems { get; } = [];
    public ObservableCollection<CorpListItem>      CorpListItems     { get; } = [];
    /// <summary>Settings → Corporations: every corporation with a token, kept in step with Corporations.</summary>
    public ObservableCollection<CorpSettingsRowVm> CorpSettingsRows  { get; } = [];

    // -----------------------------------------------------------------------
    // Bindable properties
    // -----------------------------------------------------------------------

    private Character? _selectedCharacter;
    public Character? SelectedCharacter
    {
        get => _selectedCharacter;
        set => this.RaiseAndSetIfChanged(ref _selectedCharacter, value);
    }

    // Drives the Settings details panel; set by SelectedCharacterListItem.
    private Character? _selectedCharacterInSettings;
    public Character? SelectedCharacterInSettings
    {
        get => _selectedCharacterInSettings;
        set => this.RaiseAndSetIfChanged(ref _selectedCharacterInSettings, value);
    }

    // Settings list selection — propagates to SelectedCharacterInSettings.
    private CharacterListItem? _selectedCharacterListItem;
    public CharacterListItem? SelectedCharacterListItem
    {
        get => _selectedCharacterListItem;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedCharacterListItem, value);
            SelectedCharacterInSettings = value?.Character;
        }
    }

    private Corporation? _selectedCorp;
    public Corporation? SelectedCorp
    {
        get => _selectedCorp;
        set => this.RaiseAndSetIfChanged(ref _selectedCorp, value);
    }

    // Settings corp list selection — propagates to SelectedCorp.
    private CorpListItem? _selectedCorpListItem;
    public CorpListItem? SelectedCorpListItem
    {
        get => _selectedCorpListItem;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedCorpListItem, value);
            SelectedCorp = value?.Corp;
        }
    }

    private string _statusMessage = OverviewText.TokensStatusStart;
    public string StatusMessage
    {
        get => _statusMessage;
        set => this.RaiseAndSetIfChanged(ref _statusMessage, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
    }

    private bool _isAuthBusy;
    public bool IsAuthBusy
    {
        get => _isAuthBusy;
        private set => this.RaiseAndSetIfChanged(ref _isAuthBusy, value);
    }

    private CancellationTokenSource? _authCts;

    // -----------------------------------------------------------------------
    // Scope dialog support
    // -----------------------------------------------------------------------

    private readonly IReadOnlyList<ScopeGroup> _charScopeGroups;
    private readonly IReadOnlyList<ScopeGroup> _corpScopeGroups;

    private IReadOnlyList<ScopeGroup> _dialogScopeGroups = [];
    public IReadOnlyList<ScopeGroup> DialogScopeGroups
    {
        get => _dialogScopeGroups;
        private set => this.RaiseAndSetIfChanged(ref _dialogScopeGroups, value);
    }

    public Interaction<string, bool> ScopeSelectionInteraction { get; } = new();
    public Interaction<string, bool> ConfirmReplaceInteraction { get; } = new();

    // -----------------------------------------------------------------------
    // Details panel data (Settings window)
    // -----------------------------------------------------------------------

    private IReadOnlyList<ScopeDisplayGroup> _selectedCharacterScopeGroups = [];
    public IReadOnlyList<ScopeDisplayGroup> SelectedCharacterScopeGroups
    {
        get => _selectedCharacterScopeGroups;
        private set => this.RaiseAndSetIfChanged(ref _selectedCharacterScopeGroups, value);
    }

    private string _selectedCharacterScopeSummary = "";
    public string SelectedCharacterScopeSummary
    {
        get => _selectedCharacterScopeSummary;
        private set => this.RaiseAndSetIfChanged(ref _selectedCharacterScopeSummary, value);
    }

    private IReadOnlyList<ScopeDisplayGroup> _selectedCorpScopeGroups = [];
    public IReadOnlyList<ScopeDisplayGroup> SelectedCorpScopeGroups
    {
        get => _selectedCorpScopeGroups;
        private set => this.RaiseAndSetIfChanged(ref _selectedCorpScopeGroups, value);
    }

    private string _selectedCorpScopeSummary = "";
    public string SelectedCorpScopeSummary
    {
        get => _selectedCorpScopeSummary;
        private set => this.RaiseAndSetIfChanged(ref _selectedCorpScopeSummary, value);
    }

    private bool _selectedCorpIsPersonal;
    public bool SelectedCorpIsPersonal
    {
        get => _selectedCorpIsPersonal;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedCorpIsPersonal, value);
            var corp = _selectedCorp;
            if (corp is null || corp.IsPersonal == value) return;
            SetCorpPersonal(corp, value);
        }
    }

    /// <summary>Marks a corporation personal or not — from ESI Tokens or from Corporations, each
    /// showing the other's change.</summary>
    private void SetCorpPersonal(Corporation corp, bool value)
    {
        corp.IsPersonal = value;
        _ = SaveCorpPropertyAsync(corp, nameof(Corporation.IsPersonal));
        RefreshCorpListItem(corp);
        CorpSettingsRows.FirstOrDefault(r => r.Corp == corp)?.PersonalChanged();
        if (_selectedCorp == corp && _selectedCorpIsPersonal != value)
        {
            _selectedCorpIsPersonal = value;
            this.RaisePropertyChanged(nameof(SelectedCorpIsPersonal));
        }
    }

    private void SetCorpStructureAlerts(Corporation corp, bool value)
    {
        corp.StructureAlerts = value;
        _ = SaveCorpPropertyAsync(corp, nameof(Corporation.StructureAlerts));
    }

    // One save at a time: the context is shared, and two tick boxes clicked in quick succession
    // would otherwise run two saves on it at once.
    private readonly SemaphoreSlim _corpSave = new(1, 1);

    private async Task SaveCorpPropertyAsync(Corporation corp, string property)
    {
        await _corpSave.WaitAsync(CancellationToken.None);
        try
        {
            _db.Entry(corp).Property(property).IsModified = true;
            await _db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) { _errors?.Log("CharacterViewModel", "SaveCorpPropertyAsync", ex); }
        finally { _corpSave.Release(); }
    }

    private void RebuildCorpSettingsRows()
    {
        CorpSettingsRows.Clear();
        foreach (var c in Corporations.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            CorpSettingsRows.Add(new CorpSettingsRowVm(c, SetCorpPersonal, SetCorpStructureAlerts));
    }

    // -----------------------------------------------------------------------
    // Commands
    // -----------------------------------------------------------------------

    public ReactiveCommand<Unit, Unit> AddCharacterCommand       { get; }
    public ReactiveCommand<Unit, Unit> UpdateCharacterCommand    { get; }
    public ReactiveCommand<Unit, Unit> AddCorporationCommand     { get; }
    public ReactiveCommand<Unit, Unit> UpdateCorporationCommand  { get; }
    public ReactiveCommand<Unit, Unit> RefreshSkillsCommand      { get; }
    public ReactiveCommand<Unit, Unit> RemoveCharacterCommand    { get; }
    public ReactiveCommand<Unit, Unit> RemoveCorporationCommand  { get; }
    public ReactiveCommand<Unit, Unit> CancelAddCommand          { get; }
    public ReactiveCommand<Unit, Unit> SelectAllScopesCommand    { get; }
    public ReactiveCommand<Unit, Unit> ClearAllScopesCommand     { get; }

    // -----------------------------------------------------------------------

    public CharacterViewModel(EsiAuthService auth, EsiClient esi, AppDbContext db, AppErrorLogger? errors = null)
    {
        _auth   = auth;
        _esi    = esi;
        _db     = db;
        _errors = errors;

        Corporations.CollectionChanged += (_, _) => RebuildCorpSettingsRows();

        _charScopeGroups = BuildScopeGroups(EsiAuthService.CharacterScopes, stripCorporation: false);
        _corpScopeGroups = BuildScopeGroups(EsiAuthService.CorporationScopes, stripCorporation: true);

        // A refusal seen by this process shows in the list at once. One seen by another client
        // (the worker on another machine) reaches it through RefreshTokenStateAsync when
        // Settings opens.
        _esi.OwnerRevoked += (id, type, reason) => Dispatcher.UIThread.Post(() =>
        {
            if (type == "corporation")
            {
                var corp = Corporations.FirstOrDefault(c => c.Id == (int)id);
                if (corp is null) return;
                corp.RefreshToken = ""; corp.TokenError = reason;
                RefreshCorpListItem(corp);
            }
            else
            {
                var ch = Characters.FirstOrDefault(c => c.Id == id);
                if (ch is null) return;
                ch.RefreshToken = ""; ch.TokenError = reason;
                RefreshCharacterListItem(ch);
            }
        });

        this.WhenAnyValue(x => x.SelectedCharacterInSettings)
            .Subscribe(ch =>
            {
                SelectedCharacterScopeGroups  = BuildScopeDisplay(_charScopeGroups, ch?.GrantedScopes);
                SelectedCharacterScopeSummary = ScopeSummary(SelectedCharacterScopeGroups);
            });

        this.WhenAnyValue(x => x.SelectedCorp)
            .Subscribe(corp =>
            {
                if (corp is null)
                {
                    SelectedCorpScopeGroups  = [];
                    SelectedCorpScopeSummary = "";
                    _selectedCorpIsPersonal  = false;
                    this.RaisePropertyChanged(nameof(SelectedCorpIsPersonal));
                    return;
                }
                // Corp stores its own token data — no auth-character lookup needed.
                SelectedCorpScopeGroups  = BuildScopeDisplay(_corpScopeGroups, corp.GrantedScopes);
                SelectedCorpScopeSummary = ScopeSummary(SelectedCorpScopeGroups);
                _selectedCorpIsPersonal  = corp.IsPersonal;
                this.RaisePropertyChanged(nameof(SelectedCorpIsPersonal));
            });

        var notAuthBusy   = this.WhenAnyValue(x => x.IsAuthBusy, busy => !busy);
        var notSkillBusy  = this.WhenAnyValue(x => x.IsBusy,     busy => !busy);
        var canRefresh    = this.WhenAnyValue(x => x.IsBusy, x => x.SelectedCharacter,
                                (busy, sel) => !busy && sel is not null);
        var canUpdateChar = this.WhenAnyValue(x => x.IsAuthBusy, x => x.SelectedCharacterInSettings,
                                (busy, sel) => !busy && sel is not null);
        var canUpdateCorp = this.WhenAnyValue(x => x.IsAuthBusy, x => x.SelectedCorp,
                                (busy, sel) => !busy && sel is not null);
        var isAuthBusy    = this.WhenAnyValue(x => x.IsAuthBusy);

        AddCharacterCommand      = ReactiveCommand.CreateFromTask(AddCharacterAsync,       notAuthBusy);
        UpdateCharacterCommand   = ReactiveCommand.CreateFromTask(UpdateCharacterAsync,    canUpdateChar);
        AddCorporationCommand    = ReactiveCommand.CreateFromTask(AddCorporationAsync,     notAuthBusy);
        UpdateCorporationCommand = ReactiveCommand.CreateFromTask(UpdateCorporationAsync,  canUpdateCorp);
        RefreshSkillsCommand     = ReactiveCommand.CreateFromTask(LoadSkillsAsync,         canRefresh);
        RemoveCharacterCommand   = ReactiveCommand.CreateFromTask(RemoveCharacterAsync,    canUpdateChar);
        RemoveCorporationCommand = ReactiveCommand.CreateFromTask(RemoveCorpAsync,         canUpdateCorp);
        CancelAddCommand         = ReactiveCommand.Create(() => _authCts?.Cancel(),        isAuthBusy);
        SelectAllScopesCommand   = ReactiveCommand.Create(() => SetAllScopes(true));
        ClearAllScopesCommand    = ReactiveCommand.Create(() => SetAllScopes(false));

        var loadSkillsCommand = ReactiveCommand.CreateFromTask(LoadSkillsAsync, notSkillBusy);

        foreach (var cmd in new ReactiveCommandBase<Unit, Unit>[]
            { AddCharacterCommand, UpdateCharacterCommand, AddCorporationCommand, UpdateCorporationCommand,
              RefreshSkillsCommand, loadSkillsCommand, RemoveCharacterCommand, RemoveCorporationCommand })
        {
            // The status line AND the error log: the line is overwritten by the next thing
            // that happens, and an add or update that failed is worth being able to look up.
            cmd.ThrownExceptions.Subscribe(ex =>
            {
                StatusMessage = string.Format(CommonText.ErrorWithMessage, ex.Message);
                _errors?.Log("CharacterViewModel", "add/update/remove", ex);
            });
        }

        this.WhenAnyValue(x => x.SelectedCharacter)
            .Where(c => c is not null)
            .Select(_ => Unit.Default)
            .InvokeCommand(loadSkillsCommand);

        _ = LoadFromDatabaseAsync();
    }

    // -----------------------------------------------------------------------
    // Startup
    // -----------------------------------------------------------------------

    private async Task LoadFromDatabaseAsync()
    {
        try
        {
            var characters   = await _db.Characters.ToListAsync(CancellationToken.None);
            var corporations = await _db.Corporations.ToListAsync(CancellationToken.None);

            foreach (var ch in characters)
            {
                // A retired token — refused by the SSO, cleared by the retire — is not one to
                // register: the client would take the empty string to the SSO and be refused
                // again, once per start, for a character that already says "Token Expired".
                if (ch.RefreshToken.Length > 0) _esi.RegisterCharacter(ch.Id, ch.RefreshToken);
                Characters.Add(ch);
            }
            foreach (var ch in characters)
                CharacterListItems.Add(MakeCharacterListItem(ch));

            foreach (var corp in corporations)
            {
                Corporations.Add(corp);
                CorpListItems.Add(MakeCorpListItem(corp));
            }

            if (Characters.Count > 0)
            {
                SelectedCharacter = Characters[0];
                StatusMessage = string.Format(OverviewText.TokensLoaded, Characters.Count, Corporations.Count);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(OverviewText.TokensStartupError, ex.Message);
        }
    }

    // -----------------------------------------------------------------------
    // Add Character
    // -----------------------------------------------------------------------

    private async Task AddCharacterAsync()
    {
        ResetAllSelected(_charScopeGroups);
        DialogScopeGroups = _charScopeGroups;

        var proceed = await ScopeSelectionInteraction.Handle("character");
        if (!proceed) return;

        _authCts   = new CancellationTokenSource();
        IsAuthBusy = true;
        StatusMessage = OverviewText.TokensOpeningLogin;
        try
        {
            var scopes      = GetSelectedScopes();
            var tokens      = await _auth.LoginAsync(scopes, _authCts.Token);
            var characterId = JwtHelper.GetCharacterId(tokens.AccessToken);
            _esi.SetTokens(characterId, tokens);

            var (granted, missing) = ScopesOf(tokens, scopes);
            var character = await UpsertCharacterAsync(characterId, tokens.RefreshToken, granted, tokens.ExpiresAt);
            SelectedCharacter = character;
            StatusMessage = string.Format(OverviewText.TokensCharacterAdded, character.Name) + ScopeShortfall(missing);
        }
        catch (OperationCanceledException) { StatusMessage = OverviewText.TokensLoginCancelled; }
        finally { IsAuthBusy = false; _authCts?.Dispose(); _authCts = null; }
    }

    // -----------------------------------------------------------------------
    // Update Character
    // -----------------------------------------------------------------------

    private async Task UpdateCharacterAsync()
    {
        if (SelectedCharacterInSettings is null) return;
        var target = SelectedCharacterInSettings;

        // Pre-select the full current scope set so an update always picks up scopes added to the
        // app since this character was last authed (e.g. the corp-roles scope). The user can still
        // deselect any before proceeding.
        ResetAllSelected(_charScopeGroups);
        DialogScopeGroups = _charScopeGroups;

        var proceed = await ScopeSelectionInteraction.Handle("character");
        if (!proceed) return;

        _authCts   = new CancellationTokenSource();
        IsAuthBusy = true;
        StatusMessage = string.Format(OverviewText.TokensOpeningUpdate, target.Name);
        try
        {
            var scopes      = GetSelectedScopes();
            var tokens      = await _auth.LoginAsync(scopes, _authCts.Token);
            var characterId = JwtHelper.GetCharacterId(tokens.AccessToken);

            if (characterId != target.Id)
            {
                IsAuthBusy = false;
                var newInfo = await _esi.GetCharacterPublicAsync(characterId, CancellationToken.None);
                var newName = newInfo?.Name ?? characterId.ToString();
                var msg = string.Format(OverviewText.TokensConfirmReplaceCharacter, newName, target.Name);
                var confirmed = await ConfirmReplaceInteraction.Handle(msg);
                if (!confirmed) { StatusMessage = OverviewText.TokensUpdateCancelled; return; }
                IsAuthBusy = true;
                await RemoveCharacterEntityAsync(target);
            }

            _esi.SetTokens(characterId, tokens);

            var (granted, missing) = ScopesOf(tokens, scopes);
            var character = await UpsertCharacterAsync(characterId, tokens.RefreshToken, granted, tokens.ExpiresAt);
            SelectedCharacter = character;
            StatusMessage = string.Format(OverviewText.TokensCharacterUpdated, character.Name) + ScopeShortfall(missing);
        }
        catch (OperationCanceledException) { StatusMessage = OverviewText.TokensUpdateCancelled; }
        finally { IsAuthBusy = false; _authCts?.Dispose(); _authCts = null; }
    }

    // -----------------------------------------------------------------------
    // Add Corporation
    // -----------------------------------------------------------------------

    private async Task AddCorporationAsync()
    {
        ResetAllSelected(_corpScopeGroups);
        DialogScopeGroups = _corpScopeGroups;

        var proceed = await ScopeSelectionInteraction.Handle("corporation");
        if (!proceed) return;

        await RunCorpAuthFlowAsync(targetCorp: null,
            statusMsg: OverviewText.TokensOpeningCorpLogin);
    }

    // -----------------------------------------------------------------------
    // Update Corporation
    // -----------------------------------------------------------------------

    private async Task UpdateCorporationAsync()
    {
        if (SelectedCorp is null) return;
        var target = SelectedCorp;

        // Pre-select the full current corp scope set so an update always picks up scopes added to
        // the app since this corp was last authed. The user can still deselect any before proceeding.
        ResetAllSelected(_corpScopeGroups);
        DialogScopeGroups = _corpScopeGroups;

        var proceed = await ScopeSelectionInteraction.Handle("corporation");
        if (!proceed) return;

        await RunCorpAuthFlowAsync(targetCorp: target,
            statusMsg: string.Format(OverviewText.TokensOpeningUpdate, target.Name));
    }

    // Shared browser flow for both Add and Update corporation.
    // The auth character's Character entity is intentionally NOT touched here — we only
    // need their ESI public info to resolve the corp ID. All token data lives on Corporation.
    private async Task RunCorpAuthFlowAsync(Corporation? targetCorp, string statusMsg)
    {
        _authCts   = new CancellationTokenSource();
        IsAuthBusy = true;
        StatusMessage = statusMsg;
        try
        {
            var scopes      = GetSelectedScopes();
            var tokens      = await _auth.LoginAsync(scopes, _authCts.Token);
            var characterId = JwtHelper.GetCharacterId(tokens.AccessToken);

            // Deliberately NOT SetTokens(characterId, tokens) here.
            //
            // This login carries the corporation scope set, and the same character is very often
            // also authorised in their own right — one pilot serves as both. Registering a corp
            // token under their character id replaced the character token for the rest of the
            // session, so every character endpoint answered 401 "Token is not valid for any
            // required scope" until the app was restarted and the real token reloaded from the
            // database. That is what made it look like it healed itself.
            //
            // The old comment claimed the character was untouched. The Character *row* was, but
            // the token dictionary is keyed by character id and was overwritten.
            //
            // Nothing here needs it: both calls below are public endpoints, and the corp token is
            // registered under the corporation's own id by SetCorpTokens once the corp is known.

            var charInfo = await _esi.GetCharacterPublicAsync(characterId, CancellationToken.None)
                           ?? throw new InvalidOperationException("Could not fetch character info from ESI.");
            var esiCorp  = await _esi.GetCorporationPublicAsync(charInfo.CorporationId, CancellationToken.None)
                           ?? throw new InvalidOperationException("Could not fetch corporation info from ESI.");

            if (targetCorp is not null && charInfo.CorporationId != targetCorp.Id)
            {
                IsAuthBusy = false;
                var msg = string.Format(OverviewText.TokensConfirmReplaceCorp, esiCorp.Name, targetCorp.Name);
                var confirmed = await ConfirmReplaceInteraction.Handle(msg);
                if (!confirmed) { StatusMessage = OverviewText.TokensUpdateCancelled; return; }
                IsAuthBusy = true;

                // DB first, then UI — matches the pattern in RemoveCorpAsync.
                _db.Corporations.Remove(targetCorp);
                await _db.SaveChangesAsync(CancellationToken.None);
                if (SelectedCorpListItem?.Corp == targetCorp) SelectedCorpListItem = null;
                SelectedCorp = null;
                var oldItem = CorpListItems.FirstOrDefault(i => i.Corp == targetCorp);
                if (oldItem is not null) CorpListItems.Remove(oldItem);
                Corporations.Remove(targetCorp);
                targetCorp = null;
            }

            var isNew      = false;
            var corpEntity = await _db.Corporations.FindAsync(charInfo.CorporationId);
            if (corpEntity is null)
            {
                corpEntity = new Corporation { Id = charInfo.CorporationId };
                isNew = true;
            }

            corpEntity.Name                 = esiCorp.Name;
            corpEntity.Ticker               = esiCorp.Ticker;
            corpEntity.AuthCharacterId      = characterId;
            corpEntity.RefreshToken         = tokens.RefreshToken;
            corpEntity.TokenError           = "";
            corpEntity.GrantedScopes        = string.Join(' ', ScopesOf(tokens, scopes).Granted);
            corpEntity.AccessTokenExpiresAt = tokens.ExpiresAt;
            corpEntity.LastUpdated          = AppClock.UtcNow;

            // Flag which corp endpoints this character has no role to poll, so the poller skips
            // them instead of eating 403 "required role" errors. If the character's roles aren't
            // known yet they'll be filled in by the role poll (which recomputes this) and any gaps
            // self-heal on the first 403.
            var authRoles = await _db.EsiRoles.Where(rr => rr.CharacterId == characterId)
                .Select(rr => rr.Role).ToListAsync(CancellationToken.None);
            if (authRoles.Count > 0)
                corpEntity.DeniedEndpoints = EveConsole.Services.Polling.EsiEndpoints.ComputeDeniedCorpEndpoints(authRoles);

            if (isNew)
            {
                _db.Corporations.Add(corpEntity);
                Corporations.Add(corpEntity);
                CorpListItems.Add(MakeCorpListItem(corpEntity));
            }
            else
            {
                RefreshCorpListItem(corpEntity);
            }

            await _db.SaveChangesAsync(CancellationToken.None);

            // Push the fresh token into EsiClient so the polling service picks it up immediately
            // without waiting for an app restart or token expiry.
            _esi.SetCorpTokens(corpEntity.Id, tokens);
            DataChanges.Announce(DataArea.Owners);

            StatusMessage = string.Format(isNew ? OverviewText.TokensCorpAdded : OverviewText.TokensCorpUpdated,
                                          esiCorp.Ticker, esiCorp.Name, charInfo.Name)
                          + ScopeShortfall(ScopesOf(tokens, scopes).Missing);
        }
        catch (OperationCanceledException) { StatusMessage = OverviewText.TokensLoginCancelled; }
        finally { IsAuthBusy = false; _authCts?.Dispose(); _authCts = null; }
    }

    // -----------------------------------------------------------------------
    // Skills
    // -----------------------------------------------------------------------

    private async Task LoadSkillsAsync()
    {
        if (SelectedCharacter is null) return;

        IsBusy = true;
        StatusMessage = string.Format(OverviewText.TokensLoadingSkills, SelectedCharacter.Name);
        try
        {
            var charId = SelectedCharacter.Id;
            var skills = await _esi.GetSkillsAsync(charId, CancellationToken.None);
            var queue  = await _esi.GetSkillQueueAsync(charId, CancellationToken.None);

            SelectedCharacter.TotalSp       = skills?.TotalSp       ?? SelectedCharacter.TotalSp;
            SelectedCharacter.UnallocatedSp = skills?.UnallocatedSp ?? SelectedCharacter.UnallocatedSp;
            SelectedCharacter.LastUpdated   = AppClock.UtcNow;
            await _db.SaveChangesAsync(CancellationToken.None);

            var names = await ResolveTypeNamesAsync(
                (queue ?? []).Select(q => q.SkillId).Distinct().ToList());

            SkillQueue.Clear();
            if (queue is not null)
                foreach (var item in queue.OrderBy(q => q.QueuePosition))
                    SkillQueue.Add(new SkillQueueItemVm(
                        item.QueuePosition,
                        names.GetValueOrDefault(item.SkillId, string.Format(OverviewText.TokensUnknownSkill, item.SkillId)),
                        item.FinishedLevel,
                        item.FinishDate));

            StatusMessage = "";
        }
        finally { IsBusy = false; }
    }

    private Task<Dictionary<int, string>> ResolveTypeNamesAsync(IReadOnlyList<int> typeIds)
    {
        if (typeIds.Count == 0) return Task.FromResult(new Dictionary<int, string>());

        return _db.SdeTypes
            .Where(t => typeIds.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.Name, CancellationToken.None);
    }

    // -----------------------------------------------------------------------
    // Status list-item helpers
    // -----------------------------------------------------------------------

    private static readonly IBrush RedBrush    = new SolidColorBrush(Color.Parse("#e05050"));
    private static readonly IBrush GreenBrush  = new SolidColorBrush(Color.Parse("#50c050"));
    private static readonly IBrush OrangeBrush = new SolidColorBrush(Color.Parse("#e0a030"));

    private static CharacterListItem MakeCharacterListItem(Character ch)
    {
        // Access tokens expire in ~20 min by design and auto-refresh — checking
        // AccessTokenExpiresAt always fires for any auth older than 20 minutes.
        // Status reflects scope coverage only; token validity is visible in the details panel.
        // The exception is a token the SSO has refused outright, which is the one thing here the
        // user has to act on: nothing is polled for this character until they re-authorise it.
        if (ch.TokenError.Length > 0)
            return new CharacterListItem(ch, OverviewText.TokensExpired, RedBrush, ch.TokenError);
        if (ch.GrantedScopes.Length == 0)
            return new CharacterListItem(ch, OverviewText.TokensNotAuthenticated, OrangeBrush);

        var grantedSet = new HashSet<string>(ch.GrantedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var missing    = EsiAuthService.CharacterScopes.Count(s => !grantedSet.Contains(s));

        return missing == 0
            ? new CharacterListItem(ch, OverviewText.TokensAllScopes, GreenBrush)
            : new CharacterListItem(ch, ScopesNotGranted(missing), OrangeBrush);
    }

    private static CorpListItem MakeCorpListItem(Corporation corp)
    {
        if (corp.TokenError.Length > 0)
            return new CorpListItem(corp, OverviewText.TokensExpired, RedBrush, corp.TokenError);
        if (corp.GrantedScopes.Length == 0)
            return new CorpListItem(corp, OverviewText.TokensNotAuthenticated, OrangeBrush);

        var grantedSet = new HashSet<string>(corp.GrantedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var missing    = EsiAuthService.CorporationScopes.Count(s => !grantedSet.Contains(s));

        return missing == 0
            ? new CorpListItem(corp, OverviewText.TokensAllScopes, GreenBrush)
            : new CorpListItem(corp, ScopesNotGranted(missing), OrangeBrush);
    }

    private static string ScopesNotGranted(int missing) =>
        Plurals.Format(OverviewText.ResourceManager, nameof(OverviewText.TokensScopesMissingOther), missing);

    /// <summary>
    /// Brings the token columns of every owner up to what the database holds now, and relabels
    /// the rows that changed. The list is otherwise built once at startup, so a token retired
    /// since — by this process's own hook, or by the worker on another machine — would read
    /// "All Scopes Included" until the next start. Called as Settings opens.
    /// </summary>
    public async Task RefreshTokenStateAsync()
    {
        try
        {
            foreach (var ch in Characters.ToList())
            {
                var was = ch.TokenError;
                await _db.Entry(ch).ReloadAsync(CancellationToken.None);
                if (ch.TokenError != was) RefreshCharacterListItem(ch);
            }
            foreach (var corp in Corporations.ToList())
            {
                var was = corp.TokenError;
                await _db.Entry(corp).ReloadAsync(CancellationToken.None);
                if (corp.TokenError != was) RefreshCorpListItem(corp);
            }
        }
        catch { /* a list that is a start stale is not worth failing the window over */ }
    }

    private void RefreshCharacterListItem(Character ch)
    {
        var idx = CharacterListItems.IndexOf(CharacterListItems.FirstOrDefault(i => i.Character == ch)!);
        if (idx >= 0) CharacterListItems[idx] = MakeCharacterListItem(ch);
    }

    private void RefreshCorpListItem(Corporation corp)
    {
        var idx = CorpListItems.IndexOf(CorpListItems.FirstOrDefault(i => i.Corp == corp)!);
        if (idx >= 0) CorpListItems[idx] = MakeCorpListItem(corp);
    }

    // -----------------------------------------------------------------------
    // Scope helpers
    // -----------------------------------------------------------------------

    private static IReadOnlyList<ScopeGroup> BuildScopeGroups(string[] scopes, bool stripCorporation)
    {
        // Grouped and ordered by the word the ids start with, so the order is the same in every
        // language; only the heading shown is looked up.
        return scopes
            .Select(s => new ScopeItem(s, stripCorporation))
            .GroupBy(s => GetScopeCategory(s.Scope))
            .OrderBy(g => g.Key)
            .Select(g => new ScopeGroup(ScopeLabels.Group(g.Key, stripCorporation), g))
            .ToList()
            .AsReadOnly();
    }

    /// <summary>"esi-assets.read_assets.v1" → "Assets": the group's key, not its heading
    /// (see <see cref="ScopeLabels.Group"/>).</summary>
    private static string GetScopeCategory(string scope)
    {
        var prefix   = scope.Split('.')[0];
        var category = prefix.StartsWith("esi-", StringComparison.Ordinal) ? prefix[4..] : prefix;
        return char.ToUpper(category[0]) + category[1..];
    }

    private static void ResetAllSelected(IReadOnlyList<ScopeGroup> groups)
    {
        foreach (var item in groups.SelectMany(g => g.Items))
            item.IsSelected = true;
    }

    private string[] GetSelectedScopes()
        => DialogScopeGroups
               .SelectMany(g => g.Items)
               .Where(i => i.IsSelected)
               .Select(i => i.Scope)
               .ToArray();

    /// <summary>
    /// What the new token actually carries, and which requested scopes EVE withheld.
    ///
    /// <para>The two are not the same thing, and recording the request as though it were the grant
    /// is what made a scope problem undiagnosable: three characters each displayed forty-eight
    /// granted scopes while ESI answered 401 for a third of them, because the column held the
    /// checkbox list rather than the token's own <c>scp</c> claim.</para>
    ///
    /// <para>A token whose claim cannot be read falls back to the requested list. An unknown scope
    /// set must not be recorded as an empty one — that would read as a token granted nothing, and
    /// would be a worse lie than the one being fixed.</para>
    /// </summary>
    private static (string[] Granted, string[] Missing) ScopesOf(TokenSet tokens, string[] requested)
    {
        var granted = JwtHelper.GetScopes(tokens.AccessToken);
        if (granted.Length == 0) return (requested, []);

        var missing = requested
            .Except(granted, StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();

        return (granted, missing);
    }

    /// <summary>
    /// Says so plainly when EVE granted less than was asked for, and names what is missing.
    ///
    /// <para>Silence here is how the last one was lost: the calls simply failed later, one endpoint
    /// at a time, with nothing connecting them back to the login that caused it.</para>
    /// </summary>
    private static string ScopeShortfall(string[] missing) =>
        missing.Length == 0
            ? ""
            : "  " + string.Format(OverviewText.TokensScopeShortfall, missing.Length, string.Join(", ", missing));

    private void SetAllScopes(bool selected)
    {
        foreach (var item in DialogScopeGroups.SelectMany(g => g.Items))
            item.IsSelected = selected;
    }

    private static IReadOnlyList<ScopeDisplayGroup> BuildScopeDisplay(
        IReadOnlyList<ScopeGroup> sourceGroups, string? grantedScopesStr)
    {
        var granted = grantedScopesStr is null
            ? new HashSet<string>()
            : new HashSet<string>(grantedScopesStr.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        return sourceGroups
            .Select(g => new ScopeDisplayGroup(g.Category,
                g.Items.Select(i => new ScopeDisplayItem(i.FriendlyName, granted.Contains(i.Scope))).ToList()))
            .ToList()
            .AsReadOnly();
    }

    private static string ScopeSummary(IReadOnlyList<ScopeDisplayGroup> groups)
    {
        var granted = groups.Sum(g => g.Items.Count(i => i.IsGranted));
        var total   = groups.Sum(g => g.Items.Count);
        return total == 0
            ? OverviewText.TokensNoScopesStored
            : Plurals.Format(OverviewText.ResourceManager, nameof(OverviewText.TokensScopesGrantedOther), total, granted);
    }

    // -----------------------------------------------------------------------
    // Remove Character / Corporation
    // -----------------------------------------------------------------------

    // Removes a character entity. Corporations that used this character for auth
    // keep their own stored token data and remain in the list — they stand alone.
    // UI collections are updated AFTER SaveChanges so that a DB failure leaves
    // UI and DB consistent (the row stays visible if the delete fails).
    private async Task RemoveCharacterEntityAsync(Character character)
    {
        _db.Characters.Remove(character);
        await _db.SaveChangesAsync(CancellationToken.None);
        DataChanges.Announce(DataArea.Owners);

        if (SelectedCharacterListItem?.Character == character) SelectedCharacterListItem = null;
        if (SelectedCharacterInSettings == character) SelectedCharacterInSettings = null;
        if (SelectedCharacter           == character) SelectedCharacter = Characters.FirstOrDefault(c => c != character);

        var charItem = CharacterListItems.FirstOrDefault(i => i.Character == character);
        if (charItem is not null) CharacterListItems.Remove(charItem);
        Characters.Remove(character);
    }

    private async Task RemoveCharacterAsync()
    {
        if (SelectedCharacterInSettings is null) return;
        var toRemove = SelectedCharacterInSettings;
        await RemoveCharacterEntityAsync(toRemove);
        StatusMessage = string.Format(OverviewText.TokensCharacterRemoved, toRemove.Name);
    }

    private async Task RemoveCorpAsync()
    {
        if (SelectedCorp is null) return;
        var toRemove = SelectedCorp;

        _db.Corporations.Remove(toRemove);
        await _db.SaveChangesAsync(CancellationToken.None);
        DataChanges.Announce(DataArea.Owners);

        if (SelectedCorpListItem?.Corp == toRemove) SelectedCorpListItem = null;
        SelectedCorp = null;

        var corpItem = CorpListItems.FirstOrDefault(i => i.Corp == toRemove);
        if (corpItem is not null) CorpListItems.Remove(corpItem);
        Corporations.Remove(toRemove);
        StatusMessage = string.Format(OverviewText.TokensCorpRemoved, toRemove.Name);
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private async Task<Character> UpsertCharacterAsync(long characterId, string refreshToken, string[] grantedScopes, DateTimeOffset tokenExpiresAt)
    {
        var publicInfo = await _esi.GetCharacterPublicAsync(characterId, CancellationToken.None);

        var isNew  = false;
        var entity = await _db.Characters.FindAsync(characterId);
        // If EF holds this entity in "Deleted" state (left over from a previously failed
        // SaveChanges), detach it so we treat this auth as a fresh insert.
        if (entity is not null && _db.Entry(entity).State == EntityState.Deleted)
        {
            _db.Entry(entity).State = EntityState.Detached;
            entity = null;
        }
        if (entity is null)
        {
            entity = new Character { Id = characterId };
            isNew  = true;
        }

        entity.Name                 = publicInfo?.Name           ?? entity.Name;
        entity.CorporationId        = publicInfo?.CorporationId  ?? entity.CorporationId;
        entity.AllianceId           = publicInfo?.AllianceId;
        entity.SecurityStatus       = publicInfo?.SecurityStatus ?? entity.SecurityStatus;
        entity.RefreshToken         = refreshToken;
        entity.GrantedScopes        = string.Join(' ', grantedScopes);
        entity.TokenError           = "";
        entity.AccessTokenExpiresAt = tokenExpiresAt;
        entity.LastUpdated          = AppClock.UtcNow;

        if (isNew)
        {
            _db.Characters.Add(entity);
            Characters.Add(entity);
            CharacterListItems.Add(MakeCharacterListItem(entity));
        }
        else
        {
            RefreshCharacterListItem(entity);
        }

        await _db.SaveChangesAsync(CancellationToken.None);
        // Added, or back with a working token: either way the lists that offer characters change.
        DataChanges.Announce(DataArea.Owners);
        return entity;
    }
}
