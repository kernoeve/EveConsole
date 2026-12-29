using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Companion;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Services.Pi;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A phone let in, as the list shows it.</summary>
public sealed record CompanionPhoneVm(string Id, string Name, string Seen);

/// <summary>A server phones can come through, as the list of them shows it.</summary>
public sealed record AwayServerVm(string Address, string Host, string Name)
{
    public override string ToString() => Name.Length > 0 ? $"{Name} ({Host})" : Host;
}

/// <summary>Settings → Phone App: whether phones can reach this PC, the ones let in, and the code that lets in another.</summary>
public class CompanionSettingsViewModel : ReactiveObject
{
    /// <summary>What <see cref="QrCode"/> holds.</summary>
    private const int MostInCode = 213;
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1.5);

    private readonly CompanionSettings _settings;
    private readonly CompanionServer   _server;
    private readonly CompanionIdentity _identity;
    private readonly CompanionDevices  _devices;
    private readonly CompanionCompare  _compare;
    private readonly CompanionAway     _away;
    private readonly OnlineServers     _servers;
    /// <summary>That of the code on screen, or null with none.</summary>
    private string? _secret;

    public CompanionSettingsViewModel(CompanionSettings settings, CompanionServer server, CompanionIdentity identity, CompanionDevices devices, CompanionCompare compare, CompanionAway away, OnlineServers servers)
    {
        _settings  = settings;
        _server    = server;
        _identity  = identity;
        _devices   = devices;
        _compare   = compare;
        _away      = away;
        _servers   = servers;
        _portText  = settings.Port.ToString();
        _extraText = settings.ExtraAddress;

        AddCommand      = ReactiveCommand.CreateFromTask(() => TryAsync(AddAsync));
        HideCommand     = ReactiveCommand.CreateFromTask(() => TryAsync(HideAsync));
        CopyLinkCommand = ReactiveCommand.CreateFromTask(CopyLinkAsync);
        RemoveCommand   = ReactiveCommand.CreateFromTask<CompanionPhoneVm>(p => TryAsync(() => RemoveAsync(p)));
        NewKeyCommand   = ReactiveCommand.CreateFromTask(() => TryAsync(NewKeyAsync));
        SameCommand     = ReactiveCommand.CreateFromTask(() => TryAsync(() => AnswerAsync(true)));
        OtherCommand    = ReactiveCommand.CreateFromTask(() => TryAsync(() => AnswerAsync(false)));
        _compare.Asked += phone => OnUi.Post(() => Ask(phone));
        // As long-lived as the server: this view model is made once.
        _server.StateChanged += () => OnUi.Post(ShowState);
        ShowState();
    }

    public ObservableCollection<CompanionPhoneVm> Phones { get; } = [];
    public bool HasPhones => Phones.Count > 0;

    public ReactiveCommand<Unit, Unit> AddCommand      { get; }
    public ReactiveCommand<Unit, Unit> HideCommand     { get; }
    public ReactiveCommand<Unit, Unit> CopyLinkCommand { get; }
    public ReactiveCommand<CompanionPhoneVm, Unit> RemoveCommand { get; }
    public ReactiveCommand<Unit, Unit> NewKeyCommand   { get; }
    public ReactiveCommand<Unit, Unit> SameCommand     { get; }
    public ReactiveCommand<Unit, Unit> OtherCommand    { get; }

    private ComparingPhone? _comparing;
    /// <summary>A phone without a camera that shows a number and waits, or null.</summary>
    public ComparingPhone? Comparing
    {
        get => _comparing;
        private set
        {
            this.RaiseAndSetIfChanged(ref _comparing, value);
            this.RaisePropertyChanged(nameof(ComparingTitle));
            this.RaisePropertyChanged(nameof(HasCode));
            this.RaisePropertyChanged(nameof(IsComparing));
        }
    }
    public bool   IsComparing    => _comparing is not null;
    public string ComparingTitle => _comparing is { } p ? string.Format(SettingsText.CompanionCompareTitle, p.Name) : "";

    private string _typeAddresses = "";
    /// <summary>For typing into the phone.</summary>
    public string TypeAddresses { get => _typeAddresses; private set => this.RaiseAndSetIfChanged(ref _typeAddresses, value); }

    /// <summary>Set by the Settings window while it is open.</summary>
    public Func<string, string, Task<bool>>? ShowConfirmDialog { get; set; }
    public Func<string, Task>?               CopyText          { get; set; }

    public bool Enabled
    {
        get => _settings.Enabled;
        set
        {
            if (value == _settings.Enabled) return;
            Save(() => _settings.SetEnabled(value));
            if (!value) _ = TryAsync(HideAsync);
            this.RaisePropertyChanged();
        }
    }

    private string _portText;
    /// <summary>Taken when the box is left. What is not a port goes back to the one in use.</summary>
    public string PortText
    {
        get => _portText;
        set
        {
            Message = "";
            if (!int.TryParse(value, out var port) || port is < 1024 or > 65535) Message = SettingsText.McpPortInvalid;
            else if (port != _settings.Port) Save(() => _settings.SetPort(port));
            _portText = _settings.Port.ToString();
            this.RaisePropertyChanged();
            ShowState();
        }
    }

    private string _extraText;
    /// <summary>Taken when the box is left. What is no address stays in the box to be put right, and is not used.</summary>
    public string ExtraText
    {
        get => _extraText;
        set
        {
            this.RaiseAndSetIfChanged(ref _extraText, value);
            Message = "";
            if (value.Trim() == _settings.ExtraAddress) return;
            var taken = false;
            if (Save(() => taken = _settings.SetExtraAddress(value)) && !taken) Message = SettingsText.CompanionExtraInvalid;
            ShowState();
        }
    }

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private string _message = "";
    public string Message { get => _message; private set => this.RaiseAndSetIfChanged(ref _message, value); }

    private bool _isKeyLocked;
    public bool IsKeyLocked { get => _isKeyLocked; private set => this.RaiseAndSetIfChanged(ref _isKeyLocked, value); }

    private string _link = "";
    /// <summary>What the code on screen says, or "" with none.</summary>
    public string Link
    {
        get => _link;
        private set
        {
            this.RaiseAndSetIfChanged(ref _link, value);
            this.RaisePropertyChanged(nameof(Code));
            this.RaisePropertyChanged(nameof(HasCode));
            this.RaisePropertyChanged(nameof(CanAdd));
        }
    }
    public bool[,]? Code => Link.Length > 0 ? QrCode.Encode(Link) : null;
    public bool HasCode => Link.Length > 0 && !IsComparing;
    public bool CanAdd  => Link.Length == 0;

    public async Task LoadAsync()
    {
        Message = "";
        this.RaisePropertyChanged(nameof(Enabled));
        ShowState();
        await TryAsync(ListAsync);
        await TryAsync(LoadAwayAsync);
        _ = TryAsync(WatchAwayAsync);
    }

    /// <summary>The window closed: a code nobody sees lets nobody in.</summary>
    public void Close()
    {
        _opened++;
        _ = TryAsync(HideAsync);
    }

    // ── Away from home ───────────────────────────────────────────────────────

    private int _opened;
    private bool _isAwayOn;
    private AwayServerVm? _awayServer;

    public ObservableCollection<AwayServerVm> AwayServers { get; } = [];

    /// <summary>For every PC on this database.</summary>
    public bool IsAwayOn
    {
        get => _isAwayOn;
        set
        {
            if (value == _isAwayOn) return;
            this.RaiseAndSetIfChanged(ref _isAwayOn, value);
            _ = TryAsync(KeepAwayAsync);
        }
    }

    public AwayServerVm? AwayServer
    {
        get => _awayServer;
        set
        {
            // ⚠️ A list being filled says null, which nobody picked.
            if (value is null || value == _awayServer) return;
            this.RaiseAndSetIfChanged(ref _awayServer, value);
            if (_isAwayOn) _ = TryAsync(KeepAwayAsync);
        }
    }

    private string _awayStatus = "";
    public string AwayStatus { get => _awayStatus; private set => this.RaiseAndSetIfChanged(ref _awayStatus, value); }

    private Task _keepingAway = Task.CompletedTask;

    /// <summary>⚠️ One after the other, each with what is chosen by then: on and off again at once has to end as off.</summary>
    private Task KeepAwayAsync()
    {
        AwayStatus = "";
        return _keepingAway = KeepAsync(_keepingAway);

        async Task KeepAsync(Task before)
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            var address = _isAwayOn ? (_awayServer?.Address ?? OnlineServer.EveConsole.Address) : null;
            await Task.Run(() => _away.SetServerAsync(address));
            await ShowAwayAsync();
        }
    }

    private async Task LoadAwayAsync()
    {
        var (now, servers) = await Task.Run(async () => (await _away.ServerAsync(), await _servers.AllAsync()));
        List<AwayServerVm> all = [.. servers.Select(s => new AwayServerVm(s.Server.Address, s.Server.Host, s.Server.Name))];
        // Taken off the list since, it is still the one phones come through.
        if (now is not null && all.All(s => s.Address != now)) all.Add(new(now, new Uri(now).Authority, ""));
        AwayServers.Clear();
        foreach (var server in all) AwayServers.Add(server);
        _awayServer = all.FirstOrDefault(s => s.Address == (now ?? _awayServer?.Address)) ?? all[0];
        _isAwayOn   = now is not null;
        this.RaisePropertyChanged(nameof(AwayServer));
        this.RaisePropertyChanged(nameof(IsAwayOn));
        await ShowAwayAsync();
    }

    /// <summary>While the window is open: it is another process, or another PC, that may be connected.</summary>
    private async Task WatchAwayAsync()
    {
        var opened = ++_opened;
        while (true)
        {
            await Task.Delay(LookEvery);
            if (_opened != opened) return;
            if (_isAwayOn) await ShowAwayAsync();
        }
    }

    private async Task ShowAwayAsync()
    {
        var (state, pc) = await Task.Run(() => _away.StateAsync());
        var host = _awayServer?.Host ?? "";
        AwayStatus = !_isAwayOn ? "" : state switch
        {
            AwayState.Off or AwayState.Unknown => SettingsText.CompanionAwayUnknown,
            AwayState.Connected   => string.Format(SettingsText.CompanionAwayConnected, host, pc),
            AwayState.Connecting  => string.Format(SettingsText.CompanionAwayConnecting, host),
            AwayState.NotSignedIn => string.Format(SettingsText.CompanionAwayNotSignedIn, host),
            AwayState.NotOffered  => string.Format(SettingsText.CompanionAwayNotOffered, host),
            AwayState.NotAllowed  => string.Format(SettingsText.CompanionAwayNotAllowed, host),
            AwayState.UsedUp      => string.Format(SettingsText.CompanionAwayUsedUp, host),
            AwayState.WrongClock  => SettingsText.CompanionAwayWrongClock,
            _                     => string.Format(SettingsText.CompanionAwayUnreachable, host),
        };
    }

    private async Task ListAsync()
    {
        var phones = await Task.Run(() => _devices.ListAsync());
        Phones.Clear();
        foreach (var p in phones)
            Phones.Add(new(p.Id, p.Name, string.Format(SettingsText.CompanionSeen, p.Platform, PiFormat.When(p.LastSeenAt ?? p.CreatedAt))));
        this.RaisePropertyChanged(nameof(HasPhones));
    }

    private async Task AddAsync()
    {
        await HideAsync();
        var (addresses, key) = await Task.Run(async () => (_settings.Addresses(), CompanionClient.KeyOf(await _identity.PublicKeyAsync())));
        if (addresses.Count == 0) { Message = SettingsText.CompanionNoAddress; return; }

        var secret = await Task.Run(() => _devices.OfferAsync());
        _secret = secret;
        Link    = new PairingLink(key, secret, addresses).ToText(MostInCode);
        TypeAddresses = string.Join('\n', addresses.Take(3));
        _ = TryAsync(() => WatchAsync(secret));
    }

    private void Ask(ComparingPhone phone)
    {
        // ⚠️ Not another phone's number under the user's finger: every PC hears of every phone, whichever PC it asked.
        if (_secret is not null && (Comparing is not { } now || now.PublicKey == phone.PublicKey || now.Until < AppClock.UtcNow)) Comparing = phone;
    }

    /// <summary>Let in, it is found by <see cref="WatchAsync"/> like one that used the code.</summary>
    private async Task AnswerAsync(bool same)
    {
        if (Comparing is not { } phone) return;
        Comparing = null;
        var secret = same ? _secret : null;
        var isIn   = await Task.Run(() => _compare.AnswerAsync(phone, secret));
        if (!isIn) Message = string.Format(SettingsText.CompanionCompareRefused, phone.Name);
    }

    /// <summary>Waits for a phone to use the code. ⚠️ Asked of the database: a background service on this PC may be the one that answers the phone.</summary>
    private async Task WatchAsync(string secret)
    {
        var until = AppClock.UtcNow + CompanionDevices.OfferLife;
        while (true)
        {
            await Task.Delay(LookEvery);
            if (_secret != secret) return;   // put away, or another in its place
            if (Comparing is { } waited && waited.Until < AppClock.UtcNow) Comparing = null;   // it waits no longer
            var phone = await Task.Run(() => _devices.LetInByAsync(secret));
            if (_secret != secret) return;
            if (phone is null && AppClock.UtcNow < until) continue;

            await HideAsync();
            if (phone is not null) await ListAsync();
            Message = phone is null ? SettingsText.CompanionExpired : string.Format(SettingsText.CompanionLetIn, phone.Name);
            return;
        }
    }

    private async Task HideAsync()
    {
        Message = "";
        if (_secret is not { } secret) return;
        _secret = null;
        Link    = "";
        Comparing = null;
        await Task.Run(() => _devices.WithdrawAsync(secret));
    }

    private async Task CopyLinkAsync()
    {
        if (CopyText is null || Link.Length == 0) return;
        await CopyText(Link);
        Message = SettingsText.McpCopied;
    }

    private async Task RemoveAsync(CompanionPhoneVm phone)
    {
        if (ShowConfirmDialog is not null && !await ShowConfirmDialog(SettingsText.CompanionRemoveTitle, string.Format(SettingsText.CompanionRemoveConfirm, phone.Name))) return;
        await Task.Run(() => _devices.RemoveAsync(phone.Id));
        await ListAsync();
    }

    private async Task NewKeyAsync()
    {
        if (ShowConfirmDialog is not null && !await ShowConfirmDialog(SettingsText.CompanionNewKey, SettingsText.CompanionNewKeyConfirm)) return;
        await Task.Run(async () => { await _identity.RenewAsync(); await _devices.RemoveAllAsync(); });
        _server.LookAgain();
        await ListAsync();
    }

    private async Task TryAsync(Func<Task> what)
    {
        try { await what(); }
        catch (Exception ex) { Message = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    private bool Save(Action change)
    {
        Message = "";
        try { change(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = string.Format(CommonText.ErrorWithMessage, ex.Message);
            return false;
        }
    }

    private void ShowState()
    {
        IsKeyLocked = _server.State == LocalServerState.Failed && _server.Problem == CommonText.CompanionKeyLocked;
        Status = _server.State switch
        {
            LocalServerState.Starting  => SettingsText.McpStateStarting,
            LocalServerState.Running   => _settings.Addresses() is { Count: > 0 } at
                ? string.Format(SettingsText.McpStateRunning, string.Join(CommonText.ListSeparator, at)) : SettingsText.CompanionNoAddress,
            LocalServerState.PortTaken => string.Format(SettingsText.McpStatePortTaken, _settings.Port),
            LocalServerState.Failed    => string.Format(SettingsText.McpStateFailed, _server.Problem),
            _                          => SettingsText.McpStateOff,
        };
    }
}
