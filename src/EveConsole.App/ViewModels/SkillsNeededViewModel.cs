using System.Collections.ObjectModel;
using System.Reactive;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Skills;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>One character against what is asked for: whether they can use it, or how long until they can.</summary>
public sealed class SkillPilotRow(SkillPilot pilot, SkillCheckResult check, IReadOnlyList<TrainingStep> steps)
{
    public SkillPilot Pilot => pilot;
    public SkillCheckResult Check => check;
    public IReadOnlyList<TrainingStep> Steps => steps;

    public string Name => pilot.Name;
    public TimeSpan? Time => SkillTraining.Total(steps);
    public bool IsReady => pilot.IsKnown && check.CanUseAll;
    /// <summary>Trained for it, but an Alpha now, so some of it doesn't count.</summary>
    public bool IsLimited => pilot.IsKnown && !check.CanUseAll && steps.Count == 0;

    public string StateText => !pilot.IsKnown ? CharactersText.SkillsNotRead
        : IsReady ? CharactersText.SkillsReady
        : IsLimited ? CharactersText.SkillsNeedOmega
        : SkillLabels.Time(Time);

    public IBrush StateColor => !pilot.IsKnown ? Palette.TextMuted : IsReady ? Palette.Good : Palette.Warn;

    /// <summary>Those who can come first, then by how long it takes the others; whoever nothing is known about is last.</summary>
    public (int Rank, TimeSpan Time) Order => (!pilot.IsKnown ? 3 : IsReady ? 0 : IsLimited ? 1 : 2, Time ?? TimeSpan.MaxValue);
}

/// <summary>A level to train.</summary>
/// <param name="Time">Null when it isn't known.</param>
public sealed record SkillNeedRow(int SkillId, string Skill, int Level, long Points, TimeSpan? Time)
{
    public string LevelText  => SkillLabels.Level(Level);
    public string PointsText => Points.ToString("N0");
    public string TimeText   => SkillLabels.Time(Time);
    public void OpenItem() => EntityNavigator.Instance.Item(SkillId);
}

/// <summary>
/// The skills something needs (an item, or everything on a fit) and which of the user's characters have them: what the one picked
/// still has to train, in an order the game accepts, and how long it takes. From here it can go into a skill plan.
/// </summary>
public sealed class SkillsNeededViewModel : ReactiveObject
{
    private readonly SkillService    _skills;
    private readonly SkillPlanStore  _store;
    private readonly AppErrorLogger? _errors;
    private SkillBook _book = SkillBook.Empty;
    private int _reading;

    public SkillsNeededViewModel(SkillService skills, SkillPlanStore store, AppErrorLogger? errors = null)
    {
        (_skills, _store, _errors) = (skills, store, errors);
        _plan = Plans[0];
        AddToPlanCommand = ReactiveCommand.CreateFromTask(AddToPlanAsync);
    }

    private string _name = "";
    /// <summary>What it is about: an item's or a fit's name.</summary>
    public string Name { get => _name; private set => this.RaiseAndSetIfChanged(ref _name, value); }

    public BulkObservableCollection<SkillPilotRow> Pilots { get; } = [];
    public BulkObservableCollection<SkillNeedRow>  Rows   { get; } = [];

    private bool _needsNothing;
    /// <summary>It takes no skills at all.</summary>
    public bool NeedsNothing { get => _needsNothing; private set => this.RaiseAndSetIfChanged(ref _needsNothing, value); }

    private SkillPilotRow? _pilot;
    public SkillPilotRow? Pilot
    {
        get => _pilot;
        set
        {
            if (value is null || value == _pilot) return;   // the list being filled again lets go of its choice
            this.RaiseAndSetIfChanged(ref _pilot, value);
            ShowPilot();
            _ = ReadPlansAsync();
        }
    }

    private string _summary = "";
    public string Summary { get => _summary; private set => this.RaiseAndSetIfChanged(ref _summary, value); }

    private string _limited = "";
    /// <summary>Skills trained high enough that don't count while the character is an Alpha.</summary>
    public string Limited { get => _limited; private set { this.RaiseAndSetIfChanged(ref _limited, value); this.RaisePropertyChanged(nameof(HasLimited)); } }
    public bool HasLimited => _limited.Length > 0;
    public bool HasPilots  => Pilots.Count > 0;
    public bool HasRows    => Rows.Count > 0;

    // ── Into a plan ──────────────────────────────────────────────────────────

    /// <summary>The character's plans; the first, 0, makes a new one.</summary>
    public ObservableCollection<Choice<long>> Plans { get; } = [new(0, CharactersText.PlanNewChoice)];
    private Choice<long> _plan;
    public Choice<long> Plan { get => _plan; set { if (value is not null) this.RaiseAndSetIfChanged(ref _plan, value); } }
    public ReactiveCommand<Unit, Unit> AddToPlanCommand { get; }

    private string _notice = "";
    public string Notice { get => _notice; private set { this.RaiseAndSetIfChanged(ref _notice, value); this.RaisePropertyChanged(nameof(HasNotice)); } }
    public bool HasNotice => _notice.Length > 0;

    /// <summary>Shows what these items need.</summary>
    /// <param name="characterId">Who to show first; else whoever was shown before, or gets there soonest.</param>
    public async Task ShowAsync(string name, IReadOnlyCollection<int> typeIds, long? characterId = null)
    {
        var mine = ++_reading;
        try
        {
            var (book, rows) = await Task.Run(() => ReadAsync(typeIds));
            await SdeNames.EnsureLoadedAsync();
            if (mine != _reading) return;   // something else has been asked for since: that is shown
            var keep = characterId ?? _pilot?.Pilot.CharacterId;
            (_book, _pilot, Name, Notice) = (book, null, name, "");
            Pilots.ResetTo(rows);
            NeedsNothing = typeIds.All(t => book.NeedsOf(t).Count == 0);
            this.RaisePropertyChanged(nameof(HasPilots));
            if ((rows.Find(r => r.Pilot.CharacterId == keep) ?? rows.FirstOrDefault()) is { } first) Pilot = first;
            else { this.RaisePropertyChanged(nameof(Pilot)); ShowPilot(); }
        }
        catch (Exception ex)
        {
            _errors?.Log(nameof(SkillsNeededViewModel), nameof(ShowAsync), ex);
            if (mine == _reading) Notice = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
    }

    private async Task<(SkillBook Book, List<SkillPilotRow> Rows)> ReadAsync(IReadOnlyCollection<int> typeIds)
    {
        var book = await _skills.BookAsync();
        if (typeIds.All(t => book.NeedsOf(t).Count == 0)) return (book, []);
        var now = AppClock.UtcNow;
        return (book, [.. (await _skills.PilotsAsync()).Select(p =>
        {
            var check = SkillCheck.Of(book, p, typeIds);
            return new SkillPilotRow(p, check, SkillTraining.Steps(book, p, check.ToTrain, now));
        }).OrderBy(r => r.Order)]);
    }

    private void ShowPilot()
    {
        var steps = _pilot?.Steps ?? [];
        Rows.ResetTo(steps.Select(s => new SkillNeedRow(s.Skill.SkillId, SkillLabels.Name(_book, s.Skill.SkillId), s.Skill.Level, s.Points, s.Time)).ToList());
        Summary = _pilot is not { } p ? ""
            : !p.Pilot.IsKnown ? string.Format(CharactersText.SkillsNotReadLong, p.Name)
            : p.IsReady        ? string.Format(CharactersText.SkillsReadyLong, p.Name)
            : steps.Count == 0 ? string.Format(CharactersText.SkillsNeedOmegaLong, p.Name)
            : Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.SkillsToTrainOther), steps.Count, SkillLabels.Time(p.Time));
        Limited = _pilot is not { Pilot.IsKnown: true } known ? ""
            : string.Join(Environment.NewLine, known.Check.ByType.Values.SelectMany(v => v).Where(v => v.IsTrained)
                .GroupBy(v => v.SkillId).Select(g => SkillLabels.Lack(_book, g.MaxBy(v => v.Needed)!)));
        this.RaisePropertyChanged(nameof(HasRows));
    }

    private async Task ReadPlansAsync()
    {
        if (_pilot is not { } row) return;
        try
        {
            var plans = await Task.Run(() => _store.ListAsync(row.Pilot.CharacterId));
            if (_pilot != row) return;
            var kept = _plan.Value;
            ListSync.Sync(Plans, [Plans[0], .. plans.Select(p => new Choice<long>(p.Id, p.Name))], c => c.Value);
            _plan = Plans.FirstOrDefault(p => p.Value == kept) ?? Plans[0];
            this.RaisePropertyChanged(nameof(Plan));
        }
        catch (Exception ex) { _errors?.Log(nameof(SkillsNeededViewModel), nameof(ReadPlansAsync), ex); }
    }

    private async Task AddToPlanAsync()
    {
        if (_pilot is not { Steps.Count: > 0 } row) return;   // nothing to add
        try
        {
            var (id, wanted, book, name) = (_plan.Value, row.Steps.Select(s => s.Skill).ToList(), _book, Name);
            var saved = await Task.Run(async () => id == 0 ? await _store.CreateAsync(row.Pilot.CharacterId, name, wanted)
                : await _store.OpenAsync(id) is { } plan
                    ? await _store.SaveAsync(id, plan.Plan.Revision, SkillPlanEdits.Add(book, plan.Levels, wanted, row.Pilot.Trained)) : null);
            await ReadPlansAsync();
            // What goes in next goes in the same one.
            if (saved is not null && Plans.FirstOrDefault(p => p.Value == saved.Id) is { } used) Plan = used;
            Notice = saved is null ? CharactersText.PlanChangedElsewhere : string.Format(CharactersText.PlanAddedTo, saved.Name);
        }
        catch (Exception ex)
        {
            _errors?.Log(nameof(SkillsNeededViewModel), nameof(AddToPlanAsync), ex);
            Notice = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
    }

    public string ToCopy() => SkillLabels.ToCopy(_book, (_pilot?.Steps ?? []).Select(s => s.Skill));
}
