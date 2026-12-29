using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Auth;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Services.WebStore;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A Cloudflare account the token can use, with its workers.dev name if it has one.</summary>
public sealed record SetupAccount(string Id, string Name, string? Subdomain)
{
    public override string ToString() => Name;
}

/// <summary>
/// Setting up a server of one's own: an EVE application, a Cloudflare account, and what the server is
/// called. The work itself is <see cref="ServerSetup"/>'s.
/// </summary>
public sealed class ServerSetupViewModel : ReactiveObject, IDisposable
{
    private readonly ServerSetup _setup;
    private readonly CancellationTokenSource _closed = new();

    public ServerSetupViewModel(ServerSetup setup)
    {
        _setup = setup;
        SaveTokenCommand = ReactiveCommand.CreateFromTask(() => CheckTokenAsync(Token.Trim()), this.WhenAnyValue(x => x.Token, x => x.IsBusy, (t, busy) => !busy && t.Trim().Length > 0));
        SetUpCommand     = ReactiveCommand.CreateFromTask(SetUpAsync, this.WhenAnyValue(x => x.Name, x => x.ClientId, x => x.Account, x => x.Admin, x => x.IsBusy, x => x.IsDone,
            (name, client, account, admin, busy, done) => !busy && !done && name.Trim().Length > 0 && client.Trim().Length > 0 && account is not null && admin is not null));
    }

    public ReactiveCommand<Unit, Unit> SaveTokenCommand { get; }
    public ReactiveCommand<Unit, Unit> SetUpCommand     { get; }

    public string CallbackUrl => OnlineSignInService.CallbackUrl;
    public string GuideUrl    => ServerSetup.GuideUrl;

    /// <summary>What is known on opening: the characters to choose from, and the token saved here before.</summary>
    public async Task LoadAsync()
    {
        foreach (var c in await _setup.CharactersAsync()) Characters.Add(c);
        if (Characters.Count == 1) Admin = Characters[0];
        if (_setup.HasToken) await CheckTokenAsync(null);
    }

    /// <summary>The window is gone: whatever is running stops, and setting up again carries on from there.</summary>
    public void Close() => _closed.Cancel();

    public void Dispose() => _closed.Dispose();

    // ── The Cloudflare account ───────────────────────────────────────────────

    private string _token = "";
    /// <summary>Typed here, kept by the button, and never read back out.</summary>
    public string Token { get => _token; set => this.RaiseAndSetIfChanged(ref _token, value ?? ""); }
    public string TokenHint => _setup.HasToken ? CommunityText.SetupTokenSaved : CommunityText.SetupTokenPaste;

    private string _tokenStatus = "";
    public string TokenStatus { get => _tokenStatus; private set => this.RaiseAndSetIfChanged(ref _tokenStatus, value); }

    public ObservableCollection<SetupAccount> Accounts { get; } = [];

    private SetupAccount? _account;
    public SetupAccount? Account
    {
        get => _account;
        set
        {
            this.RaiseAndSetIfChanged(ref _account, value);
            this.RaisePropertyChanged(nameof(NeedsSubdomain));
            this.RaisePropertyChanged(nameof(FreeAddress));
        }
    }

    private async Task CheckTokenAsync(string? typed)
    {
        IsBusy = true;
        TokenStatus = CommonText.Loading;
        try
        {
            var check = await _setup.CheckTokenAsync(typed, _closed.Token);
            TokenStatus = check.Text;
            if (check.Accounts.Count == 0) return;
            var was = Account?.Id;
            Accounts.Clear();
            foreach (var a in check.Accounts) Accounts.Add(new SetupAccount(a.Id, a.Name, a.Subdomain));
            Account = Accounts.FirstOrDefault(a => a.Id == was) ?? (Accounts.Count == 1 ? Accounts[0] : null);
            Token = "";
            this.RaisePropertyChanged(nameof(TokenHint));
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { TokenStatus = ""; }
        finally { IsBusy = false; }
    }

    // ── The server ───────────────────────────────────────────────────────────

    private string _clientId = "";
    public string ClientId { get => _clientId; set => this.RaiseAndSetIfChanged(ref _clientId, value ?? ""); }

    private string _name = "";
    public string Name
    {
        get => _name;
        set
        {
            var followed = Worker == ServerSetup.WorkerNameFor(_name) || Worker.Length == 0;
            this.RaiseAndSetIfChanged(ref _name, value ?? "");
            if (followed) Worker = ServerSetup.WorkerNameFor(_name);
        }
    }

    private string _worker = "";
    /// <summary>Follows the server's name until somebody writes another.</summary>
    public string Worker
    {
        get => _worker;
        set
        {
            this.RaiseAndSetIfChanged(ref _worker, (value ?? "").Trim().ToLowerInvariant());
            this.RaisePropertyChanged(nameof(FreeAddress));
        }
    }

    public ObservableCollection<OnlineCharacter> Characters { get; } = [];

    private OnlineCharacter? _admin;
    public OnlineCharacter? Admin { get => _admin; set => this.RaiseAndSetIfChanged(ref _admin, value); }

    // ── Its address ──────────────────────────────────────────────────────────

    private bool _usesOwnDomain;
    public bool UsesOwnDomain
    {
        get => _usesOwnDomain;
        set
        {
            this.RaiseAndSetIfChanged(ref _usesOwnDomain, value);
            this.RaisePropertyChanged(nameof(UsesFreeAddress));
            this.RaisePropertyChanged(nameof(NeedsSubdomain));
        }
    }
    public bool UsesFreeAddress { get => !UsesOwnDomain; set => UsesOwnDomain = !value; }

    private string _hostname = "";
    public string Hostname { get => _hostname; set => this.RaiseAndSetIfChanged(ref _hostname, value ?? ""); }

    /// <summary>Every Worker of an account shares one workers.dev name, which a new account has yet to choose.</summary>
    public bool NeedsSubdomain => UsesFreeAddress && Account is { Subdomain: null };

    private string _subdomain = "";
    public string Subdomain
    {
        get => _subdomain;
        set
        {
            this.RaiseAndSetIfChanged(ref _subdomain, value ?? "");
            this.RaisePropertyChanged(nameof(FreeAddress));
        }
    }

    public string FreeAddress => string.Format(CommunityText.SetupFree,
        $"{(Worker.Length > 0 ? Worker : "…")}.{Account?.Subdomain ?? CloudflareDeployService.Slug(Subdomain, 63, "…")}.workers.dev");

    // ── Doing it ─────────────────────────────────────────────────────────────

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { this.RaiseAndSetIfChanged(ref _isBusy, value); this.RaisePropertyChanged(nameof(CanType)); } }

    private bool _isDone;
    public bool IsDone { get => _isDone; private set { this.RaiseAndSetIfChanged(ref _isDone, value); this.RaisePropertyChanged(nameof(CanType)); } }

    public bool CanType => !IsBusy && !IsDone;

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; private set => this.RaiseAndSetIfChanged(ref _failed, value); }

    /// <summary>What came of it, for the window behind this one.</summary>
    public SetupOutcome? Outcome { get; private set; }

    private async Task SetUpAsync()
    {
        if (Account is not { } account || Admin is not { } admin) return;
        if (UsesOwnDomain && Hostname.Trim().Length == 0) { Failed = true; Status = CommunityText.ServerBadAddress; return; }
        IsBusy = true;
        Failed = false;
        Status = "";
        try
        {
            // Said while it runs, and not once it is over: a report still on its way would replace the outcome.
            var running = true;
            var outcome = await _setup.SetUpAsync(
                new ServerPlan(account.Id, Worker, Name, ClientId, admin.Id, UsesOwnDomain ? Hostname : "", Subdomain),
                new Progress<string>(said => { if (running) Status = said; }), _closed.Token);
            running = false;
            Outcome = outcome;
            Failed  = !outcome.Ok;
            IsDone  = outcome.Ok;
            Status  = outcome.Text;
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { Status = ""; }
        finally { IsBusy = false; }
    }
}
