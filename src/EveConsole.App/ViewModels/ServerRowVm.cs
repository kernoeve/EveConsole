using System.Globalization;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A server the user added, in Settings: signed in to and out of on its own.</summary>
public sealed class ServerRowVm : ReactiveObject
{
    public ServerRowVm(ServerConnection connection, bool isOurs, Func<ServerRowVm, Task> signIn, Func<ServerRowVm, Task> signOut,
        Func<ServerRowVm, Task> update, Func<ServerRowVm, Task> remove)
    {
        Connection     = connection;
        IsOurs         = isOurs;
        SignInCommand  = ReactiveCommand.CreateFromTask(() => signIn(this));
        SignOutCommand = ReactiveCommand.CreateFromTask(() => signOut(this));
        UpdateCommand  = ReactiveCommand.CreateFromTask(() => update(this));
        RemoveCommand  = ReactiveCommand.CreateFromTask(() => remove(this));
    }

    public ServerConnection Connection { get; }
    public string Name    => Connection.Server.Name;
    public string Address => Connection.Server.Host;
    public string Who     => Connection.Server.Open ? CommunityText.ServerForEveryone : CommunityText.ServerForMembers;

    /// <summary>Set up from here, and so updated from here.</summary>
    public bool IsOurs { get; }

    public ReactiveCommand<Unit, Unit> UpdateCommand  { get; }
    public ReactiveCommand<Unit, Unit> SignInCommand  { get; }
    public ReactiveCommand<Unit, Unit> SignOutCommand { get; }
    public ReactiveCommand<Unit, Unit> RemoveCommand  { get; }

    private bool _isSignedIn;
    public bool IsSignedIn { get => _isSignedIn; private set { this.RaiseAndSetIfChanged(ref _isSignedIn, value); this.RaisePropertyChanged(nameof(IsSignedOut)); } }
    public bool IsSignedOut => !IsSignedIn;

    private string _status = "";
    public string Status { get => _status; set => this.RaiseAndSetIfChanged(ref _status, value); }

    public async Task RefreshAsync()
    {
        var account = await Connection.Online.AccountAsync();
        IsSignedIn = account is not null;
        Status = account is null ? SettingsText.OnlineNotSignedIn : string.Format(CultureInfo.CurrentCulture, SettingsText.OnlineSignedInAs, account.CharacterName);
    }
}
