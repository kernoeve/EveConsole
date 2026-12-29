using System.Collections.ObjectModel;
using System.Reactive;
using System.Text.Json;
using System.Text.Json.Nodes;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>Where an alarm's action "Send to Slack, Discord or ntfy" goes, how loudly, and how long what follows is gathered.</summary>
public sealed class AlarmSendVm : ReactiveObject
{
    private static readonly int[] HoldMinutes = [0, 1, 5, 15, 30, 60];

    private readonly string _kind, _id;

    /// <param name="destinations">Everywhere an alarm can be sent, shared by every action of the editor.</param>
    /// <param name="alarmName">What the alarm is called now, for the test.</param>
    public AlarmSendVm(ObservableCollection<AlarmDestination> destinations, AlarmPoster poster, Func<string> alarmName, JsonElement config)
    {
        Destinations = destinations;
        var isObject = config.ValueKind == JsonValueKind.Object;
        (_kind, _id, _) = AlarmPoster.ReadConfig(isObject ? config.GetRawText() : null);
        int Number(string name, int otherwise) =>
            isObject && config.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : otherwise;

        var priority = Number("priority", AlarmPoster.DefaultPriority);
        _priority = Priorities.FirstOrDefault(p => p.Value == priority) ?? Priorities.Single(p => p.Value == AlarmPoster.DefaultPriority);

        // One the assistant set may be none of the usual ones.
        var hold = Math.Max(0, Number("hold_minutes", AlarmPoster.DefaultHoldMinutes));
        Holds = [.. HoldMinutes.Append(hold).Distinct().Order()
            .Select(m => new Choice<int>(m, m == 0 ? AlarmsText.HoldNone : string.Format(AlarmsText.HoldMinutes, m)))];
        _hold = Holds.Single(h => h.Value == hold);

        Find();
        TestCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (!IsReady) { Result = AlarmsText.ErrSendNowhere; return; }
            Result = "";
            var (name, error) = await poster.SendAsync(Destination!.Kind, Destination.Id, alarmName(), AlarmsText.SendTestText, Priority.Value);
            Result = AlarmPoster.Said(name, error) ?? string.Format(AlarmsText.SendTestSent, Destination.Label);
        });
    }

    public ObservableCollection<AlarmDestination> Destinations { get; }

    private AlarmDestination? _destination;
    public AlarmDestination? Destination
    {
        get => _destination;
        set
        {
            // A ComboBox leaving the screen, or one whose entry went, sets null; that is not a choice.
            if (value is null) return;
            this.RaiseAndSetIfChanged(ref _destination, value);
            Result = "";
            RaiseState();
        }
    }

    /// <summary>What the alarm is saved with can be sent to.</summary>
    public bool IsReady => Destination is not null && Destinations.Contains(Destination);

    /// <summary>It had a destination, which has been removed in Settings.</summary>
    public bool IsGone => !IsReady && (Destination is not null || _id.Length > 0);

    /// <summary>Only ntfy has degrees of urgency.</summary>
    public bool HasPriority => Destination?.IsNtfy == true;

    /// <summary>Takes up the saved destination once the list has it; to be called when the list has changed.</summary>
    public void Find()
    {
        _destination ??= Destinations.FirstOrDefault(d => d.Kind == _kind && d.Id == _id);
        this.RaisePropertyChanged(nameof(Destination));
        RaiseState();
    }

    private void RaiseState()
    {
        this.RaisePropertyChanged(nameof(IsReady));
        this.RaisePropertyChanged(nameof(IsGone));
        this.RaisePropertyChanged(nameof(HasPriority));
    }

    public IReadOnlyList<Choice<int>> Priorities { get; } = PriorityChoices();

    /// <summary>How urgent an ntfy message can be, the most first.</summary>
    public static IReadOnlyList<Choice<int>> PriorityChoices() =>
    [
        new(5, AlarmsText.PriorityMax), new(4, AlarmsText.PriorityHigh), new(3, AlarmsText.PriorityNormal),
        new(2, AlarmsText.PriorityLow), new(1, AlarmsText.PriorityMin),
    ];

    private Choice<int> _priority;
    public Choice<int> Priority
    {
        get => _priority;
        set { if (value is not null) this.RaiseAndSetIfChanged(ref _priority, value); }
    }

    public IReadOnlyList<Choice<int>> Holds { get; }

    private Choice<int> _hold;
    public Choice<int> Hold
    {
        get => _hold;
        set { if (value is not null) this.RaiseAndSetIfChanged(ref _hold, value); }
    }

    public ReactiveCommand<Unit, Unit> TestCommand { get; }

    private string _result = "";
    /// <summary>What came of the test.</summary>
    public string Result { get => _result; private set => this.RaiseAndSetIfChanged(ref _result, value); }

    public void WriteTo(JsonObject config)
    {
        if (Destination is not { } to) return;
        AlarmPoster.WriteConfig(config, to);
        if (to.IsNtfy) config["priority"] = Priority.Value;
        config["hold_minutes"] = Hold.Value;
    }
}
