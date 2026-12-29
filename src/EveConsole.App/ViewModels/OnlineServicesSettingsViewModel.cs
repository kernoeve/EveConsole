using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// Settings → Online Services: the optional sign-in, and the servers the user added beside it. Nothing
/// on a server is available until its sign-in has been done, and it covers every client attached to
/// this database.
/// </summary>
public class OnlineServicesSettingsViewModel : ReactiveObject
{
    private readonly OnlineServices _online;
    private readonly CommunityService _community;
    private readonly OnlineServers _servers;
    private readonly ServerSetup _setup;

    // EVE's page sends nothing back if its tab is simply closed, so the wait is always bounded,
    // and can be abandoned.
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);

    private CancellationTokenSource? _signInCts;

    public OnlineServicesSettingsViewModel(OnlineServices online, CommunityService community, OnlineServers servers, ServerSetup setup)
    {
        _online    = online;
        _community = community;
        _servers   = servers;
        _setup     = setup;

        SignInCommand    = ReactiveCommand.CreateFromTask(SignInAsync);
        CancelCommand    = ReactiveCommand.Create(() => { _signInCts?.Cancel(); });
        SignOutCommand   = ReactiveCommand.CreateFromTask(SignOutAsync);
        DeleteMineCommand = ReactiveCommand.CreateFromTask(DeleteMineAsync);
        AddServerCommand = ReactiveCommand.CreateFromTask(AddServerAsync, this.WhenAnyValue(x => x.ServerAddress, a => a.Trim().Length > 0));
        SetUpServerCommand = ReactiveCommand.CreateFromTask(SetUpServerAsync);
        ClearPagesCommand = ReactiveCommand.CreateFromTask(ClearPagesAsync);
        OpenTermsCommand = ReactiveCommand.Create(() => OpenUrl(OnlineServices.TermsUrl));
    }

    public ReactiveCommand<Unit, Unit> SignInCommand    { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand    { get; }
    public ReactiveCommand<Unit, Unit> SignOutCommand   { get; }
    public ReactiveCommand<Unit, Unit> OpenTermsCommand { get; }
    public ReactiveCommand<Unit, Unit> DeleteMineCommand { get; }

    public ReactiveCommand<Unit, Unit> AddServerCommand { get; }
    public ReactiveCommand<Unit, Unit> SetUpServerCommand { get; }

    public ReactiveCommand<Unit, Unit> ClearPagesCommand { get; }
    public bool ShowsPages => WebPages.IsAvailable;

    private string _pagesStatus = "";
    public string PagesStatus { get => _pagesStatus; private set => this.RaiseAndSetIfChanged(ref _pagesStatus, value); }

    private async Task ClearPagesAsync()
    {
        await WebPages.ClearAsync();
        PagesStatus = CommunityText.PagesCleared;
    }

    /// <summary>Asks a yes or no. Set by the window.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    /// <summary>Shows the window that sets a server up, until it is closed. Set by the window.</summary>
    public Func<ServerSetupViewModel, Task>? ShowSetup { get; set; }

    private bool _isSignedIn;
    public bool IsSignedIn
    {
        get => _isSignedIn;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isSignedIn, value);
            this.RaisePropertyChanged(nameof(CanSignIn));
        }
    }

    private bool _isSigningIn;
    public bool IsSigningIn
    {
        get => _isSigningIn;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isSigningIn, value);
            this.RaisePropertyChanged(nameof(CanSignIn));
        }
    }

    public bool CanSignIn => !IsSignedIn && !IsSigningIn;

    private string _status = SettingsText.OnlineNotSignedIn;
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private string _usage = "";
    public string Usage { get => _usage; private set => this.RaiseAndSetIfChanged(ref _usage, value); }

    /// <summary>Reads the account and its usage again: the window opening, and after a change. A
    /// sign-in from another client on this database turns up here.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            var account = await _online.AccountAsync(CancellationToken.None);
            IsSignedIn = account is not null;
            Usage = "";

            if (account is null)
            {
                if (!IsSigningIn) Status = SettingsText.OnlineNotSignedIn;
                return;
            }

            Status = string.Format(SettingsText.OnlineSignedInAs, account.CharacterName);

            var usage = await _online.UsageAsync(CancellationToken.None);

            // The key may have been refused just now, which signs this database out.
            if (await _online.AccountAsync(CancellationToken.None) is null)
            {
                IsSignedIn = false;
                Status = SettingsText.OnlineNotSignedIn;
                return;
            }

            Usage = usage is null ? "" : string.Format(SettingsText.OnlineUsageLine,
                usage.StoredBytes / 1_048_576.0, usage.MaxStoredBytes / 1_048_576.0,
                usage.UploadsToday, usage.MaxUploadsPerDay);
        }
        catch (Exception ex)
        {
            // Nobody awaits this when the window opens, so the failure has to say so itself.
            Status = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
    }

    private Task SignInAsync() => SignInAsync(_online, RefreshAsync, said => Status = said);

    /// <summary>One sign-in at a time, whichever server it is for: the browser comes back to one place.</summary>
    private async Task SignInAsync(OnlineServices to, Func<Task> refresh, Action<string> say)
    {
        if (IsSigningIn) return;
        using var cts = new CancellationTokenSource(SignInTimeout);
        _signInCts = cts;
        IsSigningIn = true;
        say(SettingsText.OnlineWaitingForBrowser);
        try
        {
            var outcome = await to.SignInAsync(cts.Token);
            if (outcome.Ok) await refresh();
            else say(outcome.Message);
        }
        catch (OperationCanceledException)
        {
            say(SettingsText.OnlineSignInCancelled);
        }
        finally
        {
            _signInCts = null;
            IsSigningIn = false;
        }
    }

    private async Task SignOutAsync()
    {
        await _online.SignOutAsync(CancellationToken.None);
        await RefreshAsync();
    }

    private async Task DeleteMineAsync()
    {
        if (Confirm is null || await _online.AccountAsync() is not { } account) return;
        if (!await Confirm(string.Format(CommunityText.ConfirmDeleteAllMine, account.CharacterName))) return;
        var answer = await _community.RemoveAllMineAsync();
        Status = answer.Value is { } gone ? string.Format(CommunityText.DeletedAllMine, gone.Removed) : answer.Error ?? "";
    }

    // ── Other servers ────────────────────────────────────────────────────────

    public ObservableCollection<ServerRowVm> Servers { get; } = [];

    private string _serverAddress = "";
    public string ServerAddress { get => _serverAddress; set => this.RaiseAndSetIfChanged(ref _serverAddress, value ?? ""); }

    private string _serverStatus = "";
    public string ServerStatus { get => _serverStatus; private set => this.RaiseAndSetIfChanged(ref _serverStatus, value); }

    public async Task RefreshServersAsync()
    {
        var added = (await _servers.AllAsync()).Where(s => !s.Server.IsEveConsole).ToList();
        if (!added.SequenceEqual(Servers.Select(s => s.Connection)))
        {
            Servers.Clear();
            foreach (var s in added) Servers.Add(new ServerRowVm(s, await _setup.DeploymentAsync(s.Server) is not null, SignInAsync, SignOutAsync, UpdateAsync, RemoveAsync));
        }
        foreach (var row in Servers.ToList()) await row.RefreshAsync();
    }

    private async Task AddServerAsync()
    {
        ServerStatus = CommonText.Loading;
        var added = await _servers.AddAsync(ServerAddress);
        ServerStatus = added.Error ?? "";
        if (!added.Ok) return;
        ServerAddress = "";
        await RefreshServersAsync();
    }

    private async Task SetUpServerAsync()
    {
        if (ShowSetup is null) return;
        using var setup = new ServerSetupViewModel(_setup);
        await ShowSetup(setup);
        // One that is up but did not answer in time is left where Add Server finds it.
        if (setup.Outcome is { Ok: true } made) { ServerAddress = made.Server is null ? made.Address : ""; ServerStatus = made.Text; }
        await RefreshServersAsync();
    }

    private async Task UpdateAsync(ServerRowVm row)
    {
        var running = true;
        var outcome = await _setup.UpdateAsync(row.Connection.Server, new Progress<string>(said => { if (running) row.Status = said; }));
        running = false;
        row.Status = outcome.Text;
    }

    private async Task SignInAsync(ServerRowVm row)
    {
        // What it says of itself now: the sign-in is for the EVE application it names.
        var asked = await _servers.RefreshAsync(row.Connection);
        if (asked.Value is not { } now) { row.Status = asked.Error ?? ""; return; }
        if (now != row.Connection) { await RefreshServersAsync(); row = Servers.First(s => s.Connection == now); }
        await SignInAsync(now.Online, row.RefreshAsync, said => row.Status = said);
    }

    private async Task SignOutAsync(ServerRowVm row)
    {
        await row.Connection.Online.SignOutAsync();
        await row.RefreshAsync();
    }

    private async Task RemoveAsync(ServerRowVm row)
    {
        if (Confirm is null || !await Confirm(string.Format(CultureInfo.CurrentCulture, CommunityText.ConfirmRemoveServer, ServerChoices.Label(row.Connection.Server)))) return;
        await _servers.RemoveAsync(row.Connection);
        await RefreshServersAsync();
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* nothing sensible to do if no browser is available */ }
    }
}
