using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A signature's row. Its two typed fields save as they are left; the rest is what the scanner said.</summary>
public sealed class SignatureRowVm(SystemSignature first, Func<SignatureRowVm, Task> save) : ReactiveObject
{
    private SystemSignature _s = first;
    private SignatureState _state;
    private string _type = first.WormholeType, _leadsTo = first.LeadsTo;

    public long   Id    => _s.Id;
    public string Code  => _s.Code;
    public string Group => _s.Group;
    public string Name  => _s.Name;
    public DateTimeOffset First => _s.FirstSeen;
    public DateTimeOffset Last  => _s.LastSeen;
    public string FirstText => Time(First);
    public string LastText  => Time(Last);

    public SignatureState State => _state;
    public bool IsNew  => _state == SignatureState.New;
    public bool IsGone => _state == SignatureState.Gone;
    public bool IsOld  => _state == SignatureState.BeforeDowntime;
    public bool IsOver => IsGone || IsOld;

    public string StateText => _state switch
    {
        SignatureState.New            => MapText.SigNew,
        SignatureState.Gone           => string.Format(MapText.SigGone, Time(_s.GoneAt!.Value)),
        SignatureState.BeforeDowntime => MapText.SigOld,
        _                             => MapText.SigListed,
    };

    public string? StateTip => IsGone ? MapText.TipSigGone : IsOld ? MapText.TipSigOld : null;

    /// <summary>A wormhole, or not scanned far enough to say it isn't one.</summary>
    public bool CanLead => _s.IsWormhole || _s.Group.Length == 0;

    public string WormholeType
    {
        get => _type;
        set { if (value?.Trim() is { } v && v != _type) { this.RaiseAndSetIfChanged(ref _type, v); _ = save(this); } }
    }

    public string LeadsTo
    {
        get => _leadsTo;
        set { if (value?.Trim() is { } v && v != _leadsTo) { this.RaiseAndSetIfChanged(ref _leadsTo, v); _ = save(this); } }
    }

    /// <summary>What is stored now. A field changed only elsewhere takes the new text, so one being typed in is left alone.</summary>
    public void Show(SystemSignature s, SignatureState state)
    {
        var before = _s;
        (_s, _state) = (s, state);
        if (s.WormholeType != before.WormholeType) this.RaiseAndSetIfChanged(ref _type, s.WormholeType, nameof(WormholeType));
        if (s.LeadsTo      != before.LeadsTo)      this.RaiseAndSetIfChanged(ref _leadsTo, s.LeadsTo, nameof(LeadsTo));
        foreach (var name in new[] { nameof(Group), nameof(Name), nameof(First), nameof(Last), nameof(FirstText), nameof(LastText), nameof(State),
                                     nameof(IsNew), nameof(IsGone), nameof(IsOld), nameof(IsOver), nameof(StateText), nameof(StateTip), nameof(CanLead) })
            this.RaisePropertyChanged(name);
    }

    internal static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("MM-dd HH:mm");
}

/// <summary>The Signatures tab of a system's page: what was scanned there, brought up to date by pasting the scanner's list.</summary>
public sealed class SystemSignaturesViewModel : ReactiveObject
{
    private readonly SignatureStore _store;
    private readonly AppErrorLogger _errors;
    private int _systemId;

    private Task _saving = Task.CompletedTask;

    public SystemSignaturesViewModel(SignatureStore store, AppErrorLogger errors)
    {
        (_store, _errors) = (store, errors);
        ClearCommand = ReactiveCommand.CreateFromTask(ClearAsync);
    }

    public ObservableCollection<SignatureRowVm> Rows { get; } = [];

    public ReactiveCommand<Unit, Unit> ClearCommand { get; }

    private string _summary = "";
    public string Summary { get => _summary; private set => this.RaiseAndSetIfChanged(ref _summary, value); }

    private string _message = "";
    /// <summary>What the last paste did.</summary>
    public string Message { get => _message; private set => this.RaiseAndSetIfChanged(ref _message, value); }

    private bool _hasRows;
    public bool HasRows { get => _hasRows; private set => this.RaiseAndSetIfChanged(ref _hasRows, value); }

    private bool _hasOver;
    /// <summary>Whether any is gone or from before downtime.</summary>
    public bool HasOver { get => _hasOver; private set => this.RaiseAndSetIfChanged(ref _hasOver, value); }

    /// <summary>Reads the system's list; again for the one on screen, only what changed moves.</summary>
    public async Task LoadAsync(int systemId)
    {
        var stored = await _store.ListAsync(systemId);
        await OnUi.InvokeAsync(() =>
        {
            if (systemId != _systemId) { Rows.Clear(); Message = ""; }
            _systemId = systemId;
            Show(stored);
        });
    }

    public Task PasteAsync(string? text) => GuardAsync(async () =>
    {
        var system = _systemId;
        if (system == 0) return;
        await _saving;
        var changes = await _store.PasteAsync(system, text ?? "");
        await LoadAsync(system);
        await OnUi.InvokeAsync(() => Message = changes.Any
            ? string.Format(MapText.SigPasted, changes.New, changes.Still, changes.Gone) : MapText.SigNothing);
    });

    private Task ClearAsync() => GuardAsync(async () =>
    {
        await _store.DeleteAsync([.. Rows.Where(r => r.IsOver).Select(r => r.Id)]);
        await LoadAsync(_systemId);
        await OnUi.InvokeAsync(() => Message = "");
    });

    /// <summary>One save after another, each with what the row says by then: two at once can finish the other way round,
    /// and the older one would take the newer text away.</summary>
    private Task SaveAsync(SignatureRowVm row) => _saving = SaveAfterAsync(_saving, row);

    private async Task SaveAfterAsync(Task before, SignatureRowVm row)
    {
        await before;
        await GuardAsync(() => _store.SetWormholeAsync(row.Id, row.WormholeType, row.LeadsTo));
    }

    private void Show(List<SystemSignature> stored)
    {
        var now       = AppClock.UtcNow;
        var lastPaste = stored.Count == 0 ? now : stored.Max(s => s.LastSeen);
        var byId      = stored.ToDictionary(s => s.Id);
        for (var i = Rows.Count - 1; i >= 0; i--)
            if (!byId.ContainsKey(Rows[i].Id)) Rows.RemoveAt(i);
        var shown = Rows.ToDictionary(r => r.Id);
        foreach (var s in stored)
        {
            if (!shown.TryGetValue(s.Id, out var row)) row = new SignatureRowVm(s, SaveAsync);
            row.Show(s, SignatureList.StateOf(s, lastPaste, now));
            if (!shown.ContainsKey(s.Id)) Rows.Add(row);
        }
        HasRows = Rows.Count > 0;
        HasOver = Rows.Any(r => r.IsOver);
        Summary = HasRows ? string.Format(MapText.SigSummary, stored.Count(s => s.GoneAt is null && s.LastSeen == lastPaste), SignatureRowVm.Time(lastPaste)) : "";
    }

    private async Task GuardAsync(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex)
        {
            _errors.Log(nameof(SystemSignaturesViewModel), $"system {_systemId}", ex);
            await OnUi.InvokeAsync(() => Message = ex.Message);
        }
    }
}
