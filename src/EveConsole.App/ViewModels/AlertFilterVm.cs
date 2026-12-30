using System.Reactive;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// A tool's list cut down to what one Overview alert is about. The tool's own filters are set aside while it is on, not changed,
/// so taking it off brings them back as they were.
/// </summary>
/// <param name="cleared">Shows the tool's list under its own filters again.</param>
public sealed class AlertFilterVm(Action cleared) : ReactiveObject
{
    public AlertSubject Subject { get; private set; }

    /// <summary>The rows to show; null while they are being looked for.</summary>
    public IReadOnlySet<long>? Ids { get; private set; }

    public bool IsOn  => Subject != AlertSubject.None;
    public bool IsOff => !IsOn;

    private string _text = "";
    /// <summary>What the list is cut down to, or that nothing of it is left.</summary>
    public string Text { get => _text; private set => this.RaiseAndSetIfChanged(ref _text, value); }

    public ReactiveCommand<Unit, Unit> ShowAllCommand => field ??= ReactiveCommand.Create(() =>
    {
        TurnOff();
        cleared();
    });

    public void Begin(AlertSubject subject)
    {
        (Subject, Ids, Text) = (subject, null, CommonText.Loading);
        StateChanged();
    }

    /// <summary>What was found. True when it is other rows than before; a finding of an alert no longer shown is left out.</summary>
    public bool Found(AlertFinding found)
    {
        if (IsOff || found.Subject != Subject) return false;
        var changed = Ids is null || !Ids.SetEquals(found.Ids);
        Ids  = found.Ids;
        Text = found.Ids.Count == 0 ? OverviewText.AlertFilterDone : string.Format(OverviewText.AlertFilterShowing, found.Message);
        return changed;
    }

    /// <summary>Off, for a tool about to show something else by itself.</summary>
    public void TurnOff()
    {
        (Subject, Ids, Text) = (AlertSubject.None, null, "");
        StateChanged();
    }

    private void StateChanged()
    {
        this.RaisePropertyChanged(nameof(IsOn));
        this.RaisePropertyChanged(nameof(IsOff));
    }
}
