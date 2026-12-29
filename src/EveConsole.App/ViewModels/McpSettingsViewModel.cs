using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Mcp;
using EveConsole.Services;
using EveConsole.Services.Pi;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A program let in, as the list shows it.</summary>
public sealed record McpProgramVm(string Id, string Name, string Used);

/// <summary>A program the page can say how to set up.</summary>
public sealed record McpSetupVm(string Name, McpSetup Setup);

/// <summary>Settings → MCP Server: on or off on this PC, its port, and the programs allowed to use it.</summary>
public class McpSettingsViewModel : ReactiveObject
{
    private readonly McpSettings _settings;
    private readonly McpServerService _server;
    private readonly McpCallLog _log;

    public McpSettingsViewModel(McpSettings settings, McpServerService server, McpCallLog log)
    {
        _settings = settings;
        _server   = server;
        _log      = log;
        _portText = settings.Port.ToString();
        Setups    = [.. McpSetup.All.Select(s => new McpSetupVm(s.Program.Length > 0 ? s.Program : SettingsText.McpSetupOtherProgram, s))];
        _setup    = Setups[0];

        AddCommand         = ReactiveCommand.CreateFromTask(AddAsync);
        RemoveCommand      = ReactiveCommand.CreateFromTask<McpProgramVm>(RemoveAsync);
        CopyTokenCommand   = ReactiveCommand.CreateFromTask(() => CopyAsync(Token));
        CopySetupCommand   = ReactiveCommand.CreateFromTask(() => CopyAsync(SetupText));
        // As long-lived as the server: this view model is made once.
        _server.StateChanged += () => OnUi.Post(ShowState);
        ShowState();
    }

    public ObservableCollection<McpProgramVm> Programs { get; } = [];
    public bool HasPrograms => Programs.Count > 0;

    public ReactiveCommand<Unit, Unit>         AddCommand         { get; }
    public ReactiveCommand<McpProgramVm, Unit> RemoveCommand      { get; }
    public ReactiveCommand<Unit, Unit>         CopyTokenCommand   { get; }
    public ReactiveCommand<Unit, Unit>         CopySetupCommand   { get; }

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
            this.RaisePropertyChanged(nameof(SetupText));
            ShowState();
        }
    }

    private string Address => $"http://127.0.0.1:{_settings.Port}{McpServerService.Path}";

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private string _message = "";
    public string Message { get => _message; private set => this.RaiseAndSetIfChanged(ref _message, value); }

    private string _newName = "";
    public string NewName { get => _newName; set => this.RaiseAndSetIfChanged(ref _newName, value); }

    // ── The token just made: shown until the window closes, and nowhere after ─

    private string _tokenFor = "";
    public string TokenTitle => string.Format(SettingsText.McpTokenTitle, _tokenFor);

    private string _token = "";
    public string Token
    {
        get => _token;
        private set
        {
            this.RaiseAndSetIfChanged(ref _token, value);
            this.RaisePropertyChanged(nameof(HasToken));
            this.RaisePropertyChanged(nameof(TokenTitle));
            this.RaisePropertyChanged(nameof(SetupText));
        }
    }
    public bool HasToken => Token.Length > 0;

    // ── And what the program is given to use it ───────────────────────────────

    public IReadOnlyList<McpSetupVm> Setups { get; }

    private McpSetupVm _setup;
    /// <summary>A list that is being taken down sets nothing, and that is no choice.</summary>
    public McpSetupVm? Setup
    {
        get => _setup;
        set
        {
            if (value is null || value == _setup) return;
            _setup = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(SetupNote));
            this.RaisePropertyChanged(nameof(SetupText));
        }
    }

    public string SetupNote => _setup.Setup.Kind switch
    {
        McpSetupKind.Command   => string.Format(SettingsText.McpSetupCommand, _setup.Name),
        McpSetupKind.File      => string.Format(SettingsText.McpSetupFile, _setup.Setup.Where, _setup.Name),
        McpSetupKind.InProgram => string.Format(SettingsText.McpSetupInProgram, _setup.Name, _setup.Setup.Where),
        _                      => SettingsText.McpSetupOther,
    };

    public string SetupText => _setup.Setup.Text(Address, Token);

    public async Task LoadAsync()
    {
        Token   = "";
        Message = "";
        this.RaisePropertyChanged(nameof(Enabled));
        ShowState();
        try
        {
            var used = await _log.LastUsedAsync();
            Programs.Clear();
            foreach (var c in _settings.Clients)
                Programs.Add(new McpProgramVm(c.Id, c.Name, used.TryGetValue(c.Id, out var at)
                    ? string.Format(SettingsText.McpLastUsed, PiFormat.When(at))
                    : string.Format(SettingsText.McpNeverUsed, PiFormat.When(c.Created))));
            this.RaisePropertyChanged(nameof(HasPrograms));
        }
        catch (Exception ex) { Message = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    /// <summary>The window closed.</summary>
    public void ForgetToken() => Token = "";

    private async Task AddAsync()
    {
        var name = NewName.Trim();
        if (name.Length == 0) { Message = SettingsText.McpNameNeeded; return; }
        if (_settings.Clients.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { Message = SettingsText.McpNameTaken; return; }

        var token = "";
        if (!Save(() => token = _settings.AddClient(name))) return;
        NewName = "";
        await LoadAsync();
        _tokenFor = name;
        Token     = token;
    }

    private async Task RemoveAsync(McpProgramVm program)
    {
        if (ShowConfirmDialog is not null && !await ShowConfirmDialog(SettingsText.McpRemoveTitle, string.Format(SettingsText.McpRemoveConfirm, program.Name))) return;
        if (Save(() => _settings.RemoveClient(program.Id))) await LoadAsync();
    }

    private async Task CopyAsync(string text)
    {
        if (CopyText is null) return;
        await CopyText(text);
        Message = SettingsText.McpCopied;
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

    private void ShowState() => Status = _server.State switch
    {
        LocalServerState.Starting  => SettingsText.McpStateStarting,
        LocalServerState.Running   => string.Format(SettingsText.McpStateRunning, Address),
        LocalServerState.PortTaken => string.Format(SettingsText.McpStatePortTaken, _settings.Port),
        LocalServerState.Failed    => string.Format(SettingsText.McpStateFailed, _server.Problem),
        _                  => SettingsText.McpStateOff,
    };
}
