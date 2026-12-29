using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Text.Json;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A group a channel can be left to, chosen or not.</summary>
public sealed class ChatGroupVm(string id, string name, bool on) : ReactiveObject
{
    private bool _on = on;
    public string Id   { get; } = id;
    public string Name { get; } = name;
    public bool IsOn { get => _on; set => this.RaiseAndSetIfChanged(ref _on, value); }
}

/// <summary>A channel as whoever runs the server changes it, or one not made yet.</summary>
public sealed class ChatChannelEditVm : ReactiveObject
{
    public static IReadOnlyList<Choice<string>> Rules { get; } =
        [new(ChatRule.Everyone, EveChatText.WhoEveryone), new(ChatRule.Groups, EveChatText.WhoGroups), new(ChatRule.Admins, EveChatText.WhoAdmins)];

    public static IReadOnlyList<Choice<int>> Slow { get; } =
        [new(0, EveChatText.SlowOff), .. new[] { 5, 15, 30, 60, 300, 900, 3600 }.Select(SlowOf)];

    private static Choice<int> SlowOf(int seconds) => new(seconds, string.Format(CultureInfo.CurrentCulture, EveChatText.SlowSeconds, seconds));

    public ChatChannelEditVm(ChatChannel? channel, IReadOnlyList<GroupName> groups, int position)
    {
        Id        = channel?.Id;
        Position  = channel?.Position ?? position;
        _name     = channel?.Name ?? "";
        _topic    = channel?.Topic ?? "";
        _openThreads = channel?.OpenThreads ?? true;
        var rules = channel?.Rules ?? new ChatRules(ChatRule.Everyone, [], ChatRule.Everyone, [], []);
        _read     = Rules.First(r => r.Value == rules.Read);
        _post     = Rules.First(r => r.Value == rules.Post);
        ReadGroups = Of(rules.ReadGroups);
        PostGroups = Of(rules.PostGroups);
        ModGroups  = Of(rules.ModGroups);
        SlowChoices = Slow.Any(s => s.Value == (channel?.SlowSeconds ?? 0)) ? Slow : [.. Slow, SlowOf(channel!.SlowSeconds)];
        _slow     = SlowChoices.First(s => s.Value == (channel?.SlowSeconds ?? 0));

        _was = Written();

        List<ChatGroupVm> Of(IReadOnlyList<string> chosen) => [.. groups.Select(g => new ChatGroupVm(g.Id, GroupVm.NameOf(g), chosen.Contains(g.Id)))];
    }

    private readonly string _was;
    private string Written() => JsonSerializer.Serialize(ToEdit() with { Position = 0 });

    /// <summary>Something here is not saved. ⚠️ Where it stands among the others is saved as it is moved.</summary>
    public bool IsChanged => Written() != _was;

    /// <summary>A channel as the server has it, for changing one thing of it. Null for who may not.</summary>
    public static ChatChannelEdit? AsItIs(ChatChannel c) =>
        c.Rules is { } r ? new(c.Name, c.Topic, c.Position, r.Read, r.ReadGroups, r.Post, r.PostGroups, r.ModGroups, c.OpenThreads, c.SlowSeconds) : null;

    public string? Id { get; }
    public int Position { get; set; }
    public bool Exists => Id is not null;
    public string Shown => Exists ? "#" + Name : EveChatText.NewChannel;

    private string _name, _topic;
    private bool _openThreads;
    private Choice<string> _read, _post;
    private Choice<int> _slow;

    public string Name  { get => _name;  set { this.RaiseAndSetIfChanged(ref _name, value ?? ""); this.RaisePropertyChanged(nameof(Shown)); } }
    public string Topic { get => _topic; set => this.RaiseAndSetIfChanged(ref _topic, value ?? ""); }
    public bool OpenThreads { get => _openThreads; set => this.RaiseAndSetIfChanged(ref _openThreads, value); }
    public Choice<string> Read { get => _read; set { if (value is null) return; this.RaiseAndSetIfChanged(ref _read, value); this.RaisePropertyChanged(nameof(ReadByGroups)); } }
    public Choice<string> Post { get => _post; set { if (value is null) return; this.RaiseAndSetIfChanged(ref _post, value); this.RaisePropertyChanged(nameof(PostByGroups)); } }
    public Choice<int> SlowMode { get => _slow; set { if (value is not null) this.RaiseAndSetIfChanged(ref _slow, value); } }
    public bool ReadByGroups => Read.Value == ChatRule.Groups;
    public bool PostByGroups => Post.Value == ChatRule.Groups;
    public IReadOnlyList<Choice<int>> SlowChoices { get; }
    public List<ChatGroupVm> ReadGroups { get; }
    public List<ChatGroupVm> PostGroups { get; }
    public List<ChatGroupVm> ModGroups { get; }

    public ChatChannelEdit ToEdit() => new(Name.Trim(), Topic.Trim(), Position, Read.Value, On(ReadGroups, ReadByGroups), Post.Value, On(PostGroups, PostByGroups), On(ModGroups, true), OpenThreads, SlowMode.Value);

    private static List<string> On(List<ChatGroupVm> groups, bool used) => used ? [.. groups.Where(g => g.IsOn).Select(g => g.Id)] : [];
}

/// <summary>One message in a report: who said it, when, and what.</summary>
public sealed class ChatSeenVm(EveChatSession on, long reported, ChatSeenMessage m)
{
    public string Who  { get; } = m.Author.Name;
    public string When { get; } = ChatTime.Of(m.CreatedAt);
    public string Text { get; } = ChatRich.FromMarkdown(ChatWords.Shown(m.Body, [])).Text;
    public bool HasText => Text.Length > 0;
    public IReadOnlyList<ChatPictureVm> Pictures { get; } = [.. m.Images.Select(i => new ChatPictureVm(on, i, reported))];
}

/// <summary>What was reported, by whom and why, for a decision.</summary>
public sealed class ChatReportVm
{
    public ChatReportVm(EveChatSession on, ChatReported r, Func<ChatReportVm, bool, Task> decide)
    {
        Id      = r.MessageId;
        Where   = r.Seen.Direct ? EveChatText.ReportInDirect : "#" + r.Seen.Channel;
        Message = new ChatSeenVm(on, r.MessageId, r.Seen.Message);
        Before  = [.. r.Seen.Before.Select(b => new ChatSeenVm(on, r.MessageId, b))];
        Earlier = [.. r.Seen.Earlier.Select(e => ChatRich.FromMarkdown(ChatWords.Shown(e.Body, [])).Text)];
        Reports = [.. r.Reports.Select(x => string.Format(CultureInfo.CurrentCulture, EveChatText.ReportedBy, x.Reporter.Name, ReasonOf(x.Reason)) + (x.Note.Length > 0 ? $". {x.Note}" : ""))];
        IsGone  = r.Removed;
        TakeDownCommand = ReactiveCommand.CreateFromTask(() => decide(this, true));
        LeaveCommand    = ReactiveCommand.CreateFromTask(() => decide(this, false));
    }

    public long Id { get; }
    public string Where { get; }
    public ChatSeenVm Message { get; }
    public IReadOnlyList<ChatSeenVm> Before { get; }
    public bool HasBefore => Before.Count > 0;
    public IReadOnlyList<string> Earlier { get; }
    public bool HasEarlier => Earlier.Count > 0;
    public IReadOnlyList<string> Reports { get; }
    public bool IsGone { get; }
    public ReactiveCommand<Unit, Unit> TakeDownCommand { get; }
    public ReactiveCommand<Unit, Unit> LeaveCommand { get; }

    private static string ReasonOf(string reason) => reason switch
    {
        ReportReason.Spam         => CommunityText.ReasonSpam,
        ReportReason.Abuse        => CommunityText.ReasonAbuse,
        ReportReason.PersonalInfo => CommunityText.ReasonPersonalInfo,
        ReportReason.Scam         => CommunityText.ReasonScam,
        ReportReason.Wrong        => CommunityText.ReasonWrong,
        _                         => CommunityText.ReasonOther,
    };
}

/// <summary>Somebody who may not post for now.</summary>
public sealed class ChatMutedVm(ChatMuted m, string where, Func<ChatMuted, Task> lift)
{
    public string Name  { get; } = m.Character.Name;
    public string Where { get; } = where;
    public string Until { get; } = m.Until is { } until ? string.Format(CultureInfo.CurrentCulture, EveChatText.MutedUntil, ChatTime.Of(until)) : EveChatText.MutedForever;
    public string Reason { get; } = m.Reason;
    public ReactiveCommand<Unit, Unit> LiftCommand { get; } = ReactiveCommand.CreateFromTask(() => lift(m));
}

/// <summary>
/// Chat on a server, for whoever runs it: whether there is any and how long it is kept, its channels, what
/// people reported, and who may not post. Each part is saved on its own.
/// </summary>
public sealed class EveChatAdminViewModel : ReactiveObject
{
    private readonly EveChatSession _on;
    private IReadOnlyList<GroupName> _groups = [];

    public EveChatAdminViewModel(EveChatSession on)
    {
        _on     = on;
        Heading = string.Format(CultureInfo.CurrentCulture, EveChatText.ManageOn, on.Server.Name);
        KeepChoices = [new(30, Days(30)), new(90, Days(90)), new(180, Days(180)), new(365, EveChatText.KeepOneYear), new(730, EveChatText.KeepTwoYears), new(0, EveChatText.KeepForever)];
        TakeSettings();

        SaveSettingsCommand  = ReactiveCommand.CreateFromTask(SaveSettingsAsync);
        NewChannelCommand    = ReactiveCommand.Create(NewChannel);
        SaveChannelCommand   = ReactiveCommand.CreateFromTask(SaveChannelAsync, this.WhenAnyValue(x => x.Channel, x => x.Channel!.Name, (c, name) => c is not null && !string.IsNullOrWhiteSpace(name)));
        DeleteChannelCommand = ReactiveCommand.CreateFromTask(DeleteChannelAsync, this.WhenAnyValue(x => x.Channel, c => c is { Exists: true }));
        MoveUpCommand        = ReactiveCommand.CreateFromTask(() => MoveAsync(-1), this.WhenAnyValue(x => x.Channel, c => c is { Exists: true }));
        MoveDownCommand      = ReactiveCommand.CreateFromTask(() => MoveAsync(1), this.WhenAnyValue(x => x.Channel, c => c is { Exists: true }));
    }

    private static string Days(int days) => string.Format(CultureInfo.CurrentCulture, EveChatText.KeepDays, days);

    public ReactiveCommand<Unit, Unit> SaveSettingsCommand  { get; }
    public ReactiveCommand<Unit, Unit> NewChannelCommand    { get; }
    public ReactiveCommand<Unit, Unit> SaveChannelCommand   { get; }
    public ReactiveCommand<Unit, Unit> DeleteChannelCommand { get; }
    public ReactiveCommand<Unit, Unit> MoveUpCommand        { get; }
    public ReactiveCommand<Unit, Unit> MoveDownCommand      { get; }

    /// <summary>Asks a yes or no. Set by the window.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    public string Heading { get; }

    private string _status = "", _good = "";
    public string Status { get => _status; private set { this.RaiseAndSetIfChanged(ref _status, value); if (value.Length > 0) Good = ""; } }
    public string Good   { get => _good; private set => this.RaiseAndSetIfChanged(ref _good, value); }

    private bool Told<T>(OnlineAnswer<T> answer) where T : class
    {
        Status = answer.Error ?? "";
        Good   = answer.Ok ? EveChatText.Saved : "";
        return answer.Ok;
    }

    public async Task LoadAsync()
    {
        var groups = await _on.Connection.Community.GroupsAsync();
        if (groups.Value is { } g) _groups = [.. g.Groups.Select(x => new GroupName(x.Id, x.Name))];
        else Status = groups.Error ?? "";
        ShowChannels(null);
        await LoadReportsAsync();
        await LoadMutesAsync();
    }

    // ── Settings ──────────────────────────────────────────────────────────────

    private bool _enabled, _directs, _showOnline;
    private int? _savedKeep;
    private Choice<int> _keep = null!;

    public bool Enabled    { get => _enabled;    set => this.RaiseAndSetIfChanged(ref _enabled, value); }
    public bool Directs    { get => _directs;    set => this.RaiseAndSetIfChanged(ref _directs, value); }
    public bool ShowOnline { get => _showOnline; set => this.RaiseAndSetIfChanged(ref _showOnline, value); }
    public IReadOnlyList<Choice<int>> KeepChoices { get; private set; }
    public Choice<int> Keep { get => _keep; set { if (value is not null) this.RaiseAndSetIfChanged(ref _keep, value); } }

    private void TakeSettings()
    {
        if (_on.State is not { Settings: { } s }) return;
        (Enabled, Directs, ShowOnline, _savedKeep) = (s.Enabled, s.Directs, s.ShowOnline, s.KeepDays);
        var days = s.KeepDays ?? 0;
        if (KeepChoices.All(k => k.Value != days)) KeepChoices = [.. KeepChoices, new(days, Days(days))];   // Set some other way than here.
        Keep = KeepChoices.First(k => k.Value == days);
    }

    private async Task SaveSettingsAsync()
    {
        int? days = Keep.Value == 0 ? null : Keep.Value;
        // ⚠️ Asked only when it takes something away.
        if (days is { } fewer && fewer < (_savedKeep ?? int.MaxValue) && (Confirm is null || !await Confirm(string.Format(CultureInfo.CurrentCulture, EveChatText.ConfirmKeep, Keep.Label)))) return;
        if (Told(await _on.SaveSettingsAsync(new ChatSettingsEdit(Enabled, Directs, ShowOnline, days)))) TakeSettings();
    }

    // ── Channels ──────────────────────────────────────────────────────────────

    public ObservableCollection<ChatChannelEditVm> Channels { get; } = [];

    private ChatChannelEditVm? _channel;
    public ChatChannelEditVm? Channel { get => _channel; set { this.RaiseAndSetIfChanged(ref _channel, value); this.RaisePropertyChanged(nameof(HasChannel)); } }
    public bool HasChannel => Channel is not null;

    /// <summary>Lists the channels as they are now. What is written in one and not saved yet stays, except in the one that is <paramref name="done"/>.</summary>
    private void ShowChannels(string? choose, ChatChannelEditVm? done = null)
    {
        var kept = Unsaved.Where(c => !ReferenceEquals(c, done)).ToList();
        Channels.Clear();
        foreach (var c in (_on.State?.Channels ?? []).OrderBy(c => c.Position).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var row = kept.FirstOrDefault(k => k.Id == c.Id) ?? new ChatChannelEditVm(c, _groups, c.Position);
            row.Position = c.Position;
            Channels.Add(row);
        }
        foreach (var made in kept.Where(k => !k.Exists)) Channels.Add(made);
        Channel = Channels.FirstOrDefault(c => c.Id is not null && c.Id == choose) ?? Channels.FirstOrDefault();
    }

    /// <summary>The channels with something written that is not saved.</summary>
    public IReadOnlyList<ChatChannelEditVm> Unsaved => [.. Channels.Where(c => c.IsChanged)];

    /// <summary>Saves them all. False when one could not be, which is then the one showing.</summary>
    public async Task<bool> SaveUnsavedAsync()
    {
        foreach (var c in Unsaved)
        {
            Channel = c;
            if (string.IsNullOrWhiteSpace(c.Name) || !Told(await _on.SaveChannelAsync(c.Id, c.ToEdit()))) return false;
            ShowChannels(null, c);
        }
        return true;
    }

    private void NewChannel()
    {
        if (Channels.FirstOrDefault(c => !c.Exists) is not { } made)
        {
            made = new ChatChannelEditVm(null, _groups, Channels.Count == 0 ? 0 : Channels.Max(c => c.Position) + 1);
            Channels.Add(made);
        }
        Channel = made;
    }

    private async Task SaveChannelAsync()
    {
        if (Channel is not { } c) return;
        var saved = await _on.SaveChannelAsync(c.Id, c.ToEdit());
        if (Told(saved)) ShowChannels(saved.Value!.Id, c);
    }

    private async Task DeleteChannelAsync()
    {
        if (Channel is not { Id: { } id } c || Confirm is null || !await Confirm(string.Format(CultureInfo.CurrentCulture, EveChatText.ConfirmDeleteChannel, c.Name))) return;
        if (Told(await _on.DeleteChannelAsync(id))) ShowChannels(null, c);
    }

    /// <summary>Moves a channel past its neighbour. ⚠️ From what the server has, not from what is being typed: moving saves nothing else.</summary>
    private async Task MoveAsync(int by)
    {
        if (Channel is not { Id: { } id }) return;
        var order = (_on.State?.Channels ?? []).OrderBy(c => c.Position).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var at    = order.FindIndex(c => c.Id == id);
        if (at < 0 || at + by < 0 || at + by >= order.Count) return;
        (order[at], order[at + by]) = (order[at + by], order[at]);
        for (var i = 0; i < order.Count; i++)
            if (order[i].Position != i && ChatChannelEditVm.AsItIs(order[i]) is { } moved && !Told(await _on.SaveChannelAsync(order[i].Id, moved with { Position = i }))) break;
        ShowChannels(id);
    }

    // ── Reports ───────────────────────────────────────────────────────────────

    public ObservableCollection<ChatReportVm> Reports { get; } = [];
    private string _reportsTab = EveChatText.TabReports;
    private bool _noReports, _noMutes;
    public string ReportsTab { get => _reportsTab; private set => this.RaiseAndSetIfChanged(ref _reportsTab, value); }
    public bool HasNoReports { get => _noReports; private set => this.RaiseAndSetIfChanged(ref _noReports, value); }
    public bool HasNoMutes   { get => _noMutes; private set => this.RaiseAndSetIfChanged(ref _noMutes, value); }

    private async Task LoadReportsAsync()
    {
        var answer = await _on.ReportsAsync();
        if (answer.Value is not { } found) { Status = answer.Error ?? ""; return; }
        Reports.Clear();
        foreach (var r in found.Reports) Reports.Add(new ChatReportVm(_on, r, DecideAsync));
        HasNoReports = Reports.Count == 0;
        ReportsTab   = HasNoReports ? EveChatText.TabReports : $"{EveChatText.TabReports} ({Reports.Count})";
    }

    private async Task DecideAsync(ChatReportVm report, bool takeDown)
    {
        if (Told(await _on.DecideAsync(report.Id, takeDown))) await LoadReportsAsync();
    }

    // ── Who may not post ──────────────────────────────────────────────────────

    public ObservableCollection<ChatMutedVm> Mutes { get; } = [];

    private async Task LoadMutesAsync()
    {
        var answer = await _on.MutesAsync();
        if (answer.Value is { } found) ShowMutes(found);
        else Status = answer.Error ?? "";
    }

    private void ShowMutes(ChatMutes found)
    {
        Mutes.Clear();
        foreach (var m in found.Mutes)
            Mutes.Add(new ChatMutedVm(m, m.ChannelId is null ? EveChatText.Everywhere : "#" + (_on.ChannelOf(m.ChannelId)?.Name ?? "?"), LiftAsync));
        HasNoMutes = Mutes.Count == 0;
    }

    private async Task LiftAsync(ChatMuted m)
    {
        var answer = await _on.MuteAsync(new ChatMute(m.Character.Id, m.ChannelId, 0, ""));
        if (Told(answer)) ShowMutes(answer.Value!);
    }
}
