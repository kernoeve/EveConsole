using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI;

namespace EveConsole.ViewModels;

/// <summary>A topic as the settings list shows it: without the topic itself, which is a secret.</summary>
public sealed record NtfyTopicRow(int Id, string Name, string Server);

/// <summary>
/// Settings for ntfy: the topics alarms can be sent to, and how a phone follows one. A topic is shown, with its code, only for as
/// long as it is asked for.
/// </summary>
public sealed class NtfySettingsViewModel : ReactiveObject
{
    private readonly NtfyService _ntfy;
    private readonly AlarmPoster _alarms;

    public NtfySettingsViewModel(NtfyService ntfy, AlarmPoster alarms)
    {
        _ntfy   = ntfy;
        _alarms = alarms;
        AddCommand    = ReactiveCommand.CreateFromTask(AddAsync);
        RemoveCommand = ReactiveCommand.CreateFromTask<int>(RemoveAsync);
        TestCommand   = ReactiveCommand.CreateFromTask<int>(TestAsync);
        ShowCommand   = ReactiveCommand.CreateFromTask<int>(ShowAsync);
        HideCommand   = ReactiveCommand.Create(() => { Shown = null; });
        _ = ReloadAsync();
    }

    public ObservableCollection<NtfyTopicRow> Topics { get; } = [];

    private string _newName = "", _newServer = NtfyService.PublicServer, _newTopic = "", _newToken = "", _status = "";
    public string NewName   { get => _newName;   set => this.RaiseAndSetIfChanged(ref _newName, value); }
    public string NewServer { get => _newServer; set => this.RaiseAndSetIfChanged(ref _newServer, value); }
    public string NewTopic  { get => _newTopic;  set => this.RaiseAndSetIfChanged(ref _newTopic, value); }
    public string NewToken  { get => _newToken;  set => this.RaiseAndSetIfChanged(ref _newToken, value); }
    public string Status    { get => _status;    private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    public ReactiveCommand<Unit, Unit> AddCommand    { get; }
    public ReactiveCommand<int, Unit>  RemoveCommand { get; }
    public ReactiveCommand<int, Unit>  TestCommand   { get; }
    public ReactiveCommand<int, Unit>  ShowCommand   { get; }
    public ReactiveCommand<Unit, Unit> HideCommand   { get; }

    private NtfyTopic? _shown;
    /// <summary>The topic shown for a phone to follow, or null.</summary>
    public NtfyTopic? Shown
    {
        get => _shown;
        private set
        {
            this.RaiseAndSetIfChanged(ref _shown, value);
            this.RaisePropertyChanged(nameof(ShownCode));
        }
    }

    /// <summary>The code of the link that has a phone follow the shown topic.</summary>
    public bool[,]? ShownCode => Shown is { } topic ? QrCode.Encode(NtfyService.FollowLink(topic)) : null;

    private async Task AddAsync()
    {
        var name  = NewName.Trim();
        var topic = NewTopic.Trim();
        if (name.Length == 0) { Status = SettingsText.NtfyNeedsName; return; }
        if (NtfyService.ReadServer(NewServer) is not { } server) { Status = SettingsText.NtfyBadServer; return; }
        if (topic.Length == 0) topic = NtfyService.NewTopic();
        else if (!NtfyService.IsTopic(topic)) { Status = SettingsText.NtfyBadTopic; return; }

        var added = await _ntfy.AddAsync(name, server, topic, NewToken.Trim());
        NewName = NewTopic = NewToken = "";
        await ReloadAsync();
        // Shown at once: following it is the next thing to do.
        Shown  = added;
        Status = string.Format(SettingsText.SlackWebhookAdded, name);
    }

    private async Task RemoveAsync(int id)
    {
        if (Topics.FirstOrDefault(t => t.Id == id) is not { } topic) return;
        if (await _alarms.AlarmsUsingAsync(AlarmDestination.KindNtfy, id) is { Count: > 0 } alarms)
        {
            Status = string.Format(SettingsText.DestinationUsedByAlarms, topic.Name, string.Join(", ", alarms));
            return;
        }
        await _ntfy.RemoveAsync(id);
        if (Shown?.Id == id) Shown = null;
        await ReloadAsync();
        Status = string.Format(SettingsText.SlackWebhookRemoved, topic.Name);
    }

    private async Task TestAsync(int id)
    {
        if (await _ntfy.FindAsync(id) is not { } topic) return;
        IsBusy = true;
        Status = string.Format(SettingsText.DiscordTesting, topic.Name);
        try
        {
            var error = await _ntfy.SendAsync(topic, SettingsText.NtfyTestTitle, SettingsText.NtfyTestMessage, AlarmPoster.DefaultPriority);
            Status = error is null ? string.Format(SettingsText.NtfyTestSent, topic.Name) : string.Format(SettingsText.DiscordTestFailed, topic.Name, error);
        }
        finally { IsBusy = false; }
    }

    private async Task ShowAsync(int id) => Shown = await _ntfy.FindAsync(id);

    private async Task ReloadAsync()
    {
        var rows = await _ntfy.TopicsAsync();
        Topics.Clear();
        foreach (var t in rows) Topics.Add(new NtfyTopicRow(t.Id, t.Name, t.Server));
    }
}
