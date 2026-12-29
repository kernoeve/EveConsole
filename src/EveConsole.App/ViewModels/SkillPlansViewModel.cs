using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Collections;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Skills;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A skill or an item that can be added to a plan.</summary>
public sealed class SkillTargetVm(SkillTarget target)
{
    public SkillTarget Target => target;
    public string Name { get; } = SdeNames.Type(target.TypeId, target.Name);
    public string Kind => target.IsSkill ? CharactersText.PlanTargetSkill : CharactersText.PlanTargetItem;
    public override string ToString() => Name;

    /// <summary>By the name shown or the English one.</summary>
    public bool Matches(string word) => Name.Contains(word, StringComparison.CurrentCultureIgnoreCase) || target.Name.Contains(word, StringComparison.OrdinalIgnoreCase);
}

/// <summary>One level in the plan on screen.</summary>
/// <param name="Position">From 1.</param>
/// <param name="Time">Null once trained, or when it isn't known.</param>
public sealed record PlanLevelRow(int Position, SkillLevel Skill, string Name, string Group, string Attributes, long Points, TimeSpan? Time, DateTimeOffset? Done,
                                  bool IsTrained, bool IsLimited, bool IsTraining, bool IsQueued)
{
    public int    Level      => Skill.Level;
    public string LevelText  => SkillLabels.Level(Skill.Level);
    public string PointsText => IsTrained ? "" : Points.ToString("N0");
    public string TimeText   => IsTrained ? "" : SkillLabels.Time(Time);
    public string DoneText   => IsTrained || Done is not { } done ? "" : done.ToLocalTime().ToString("g");

    /// <summary>What to sort by: done, then in training, in the queue, and the rest.</summary>
    public int StateRank => IsTrained ? 0 : IsTraining ? 1 : IsQueued ? 2 : 3;
    public string StateText => IsTrained ? IsLimited ? CharactersText.PlanStateLimited : CharactersText.PlanStateTrained
        : IsTraining ? CharactersText.PlanStateTraining : IsQueued ? CharactersText.PlanStateQueued : "";
    public string? StateTip => IsLimited ? CharactersText.TipPlanStateLimited : null;
    public IBrush StateColor => IsTrained && !IsLimited ? Palette.Good : IsLimited ? Palette.Warn : Palette.TextMuted;

    public void OpenItem() => EntityNavigator.Instance.Item(Skill.SkillId);
}

/// <summary>One entry of the queue in the game.</summary>
public sealed record QueueLevelRow(int Position, int SkillId, string Name, int Level, TimeSpan? Time, DateTimeOffset? Done, bool InPlan)
{
    public string LevelText  => SkillLabels.Level(Level);
    public string TimeText   => SkillLabels.Time(Time);
    public string DoneText   => Done is { } done ? done.ToLocalTime().ToString("g") : CharactersText.QueuePausedShort;
    public string InPlanText => InPlan ? "✓" : "";
    public void OpenItem() => EntityNavigator.Instance.Item(SkillId);
}

/// <summary>One attribute: as it is, what implants add, and what the best remap would make it.</summary>
public sealed record AttributeRow(string Name, int Own, int Implant, int? Best)
{
    public string ImplantText => Implant == 0 ? "" : "+" + Implant.ToString(CultureInfo.CurrentCulture);
    public string BestText    => Best is { } best ? best.ToString(CultureInfo.CurrentCulture) : "";
    public bool   IsMoved     => Best is { } best && best != Own;
}

/// <summary>How long the plan takes with an implant of one size in each of the five slots, as the attributes are and after the best remap.</summary>
public sealed record ImplantSetRow(string Name, string Time, string Saved, string TimeBest);

/// <summary>
/// Skill Plans: what a character is to train, in a list kept by name; when each level and the whole of it would be done; the queue in
/// the game beside it; and the remap and the implants that would make it quicker. Nothing here changes the queue in the game.
/// </summary>
public sealed class SkillPlansViewModel : ReactiveObject, IDisposable
{
    private readonly SkillService   _skills;
    private readonly SkillPlanStore _store;
    private readonly AppErrorLogger _errors;
    private readonly ToolLife       _life = new();
    private readonly BulkObservableCollection<PlanLevelRow> _rows = [];

    private SkillBook        _book   = SkillBook.Empty;
    private List<SkillPilot> _pilots = [];
    private List<SkillLevel> _levels = [];
    private List<TrainingStep> _steps = [];
    private int  _reading;
    private bool _filling;

    public SkillPlansViewModel(SkillService skills, SkillPlanStore store, AppErrorLogger errors)
    {
        (_skills, _store, _errors) = (skills, store, errors);
        RowsView      = new DataGridCollectionView(_rows) { Filter = o => o is PlanLevelRow r && (!_hideTrained || !r.IsTrained) };
        _level        = Levels[4];
        _clone        = Clones[0];
        Polls         = new PolledReload(LoadAsync);
        AddCommand    = ReactiveCommand.CreateFromTask(AddAsync);
        MergeCommand  = ReactiveCommand.CreateFromTask(MergeAsync);
        NewCommand    = ReactiveCommand.CreateFromTask(NewAsync);
        RenameCommand = ReactiveCommand.CreateFromTask(RenameAsync);
        DeleteCommand = ReactiveCommand.CreateFromTask(DeleteAsync);
        UpCommand     = ReactiveCommand.CreateFromTask(() => MoveAsync(SkillPlanEdits.Up));
        DownCommand   = ReactiveCommand.CreateFromTask(() => MoveAsync(SkillPlanEdits.Down));
        TopCommand    = ReactiveCommand.CreateFromTask(() => MoveAsync(SkillPlanEdits.ToTop));
        EndCommand    = ReactiveCommand.CreateFromTask(() => MoveAsync(SkillPlanEdits.ToEnd));
        RemoveCommand = ReactiveCommand.CreateFromTask(RemoveAsync);
        // Training goes on by itself, and with it what is left and when it is done.
        _life.Keep(Observable.Interval(TimeSpan.FromMinutes(5)).ObserveOnUi("SkillPlans.AutoRefresh").Subscribe(async _ => await LoadAsync()));
        _life.OnChanged(DataArea.Owners, () => _ = LoadAsync());
        _life.OnChanged(DataArea.SkillPlans, () => _ = LoadAsync());
        _ = LoadAsync();
        _ = LoadTargetsAsync();
    }

    public void Dispose() => _life.Dispose();

    /// <summary>Reads again when a poll has brought skills, a queue or attributes.</summary>
    public PolledReload Polls { get; }

    /// <summary>Asks for a name, with a title and what it is now; null when the user thought better of it. Set by the view.</summary>
    public Func<string, string, Task<string?>>? AskName { get; set; }
    /// <summary>Asks, with a title and a question. Set by the view.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    // ── Whose, and which plan ────────────────────────────────────────────────

    public ObservableCollection<Choice<long>> Characters { get; } = [];
    private Choice<long>? _character;
    public Choice<long>? Character
    {
        get => _character;
        set
        {
            if (value is null || value == _character) return;
            this.RaiseAndSetIfChanged(ref _character, value);
            if (_filling) return;
            UiState.Set(UiState.SkillPlansCharacter, value.Value.ToString(CultureInfo.InvariantCulture));
            _ = LoadAsync();
        }
    }

    public ObservableCollection<Choice<long>> Plans { get; } = [];
    private Choice<long>? _plan;
    public Choice<long>? Plan
    {
        get => _plan;
        set
        {
            if (value is null || value == _plan) return;
            this.RaiseAndSetIfChanged(ref _plan, value);
            if (_filling) return;
            UiState.Set(UiState.SkillPlansPlan, value.Value.ToString(CultureInfo.InvariantCulture));
            _ = LoadAsync();
        }
    }
    /// <summary>The plan on screen as it was read: its revision goes with every change, to notice another PC's.</summary>
    private SkillPlanListed? _open;
    public bool HasPlan => _open is not null;

    private bool _isEmpty;
    /// <summary>The character has no plan yet.</summary>
    public bool IsEmpty { get => _isEmpty; private set => this.RaiseAndSetIfChanged(ref _isEmpty, value); }

    /// <summary>The character's other plans, to add to this one.</summary>
    public ObservableCollection<Choice<long>> Others { get; } = [];
    private Choice<long>? _other;
    public Choice<long>? Other { get => _other; set => this.RaiseAndSetIfChanged(ref _other, value); }
    public bool HasOthers => Others.Count > 0;

    /// <summary>By what the app finds, or as the user says.</summary>
    public IReadOnlyList<Choice<CloneState>> Clones { get; } =
        [new(CloneState.Unknown, CharactersText.CloneAutomatic), new(CloneState.Omega, CharactersText.CloneOmega), new(CloneState.Alpha, CharactersText.CloneAlpha)];
    private Choice<CloneState> _clone;
    public Choice<CloneState> Clone
    {
        get => _clone;
        set
        {
            if (value is null || value == _clone) return;
            this.RaiseAndSetIfChanged(ref _clone, value);
            if (_filling || _character is not { } character) return;
            SkillService.SetCloneState(character.Value, value.Value);
            _ = LoadAsync();
        }
    }
    private string _cloneText = "";
    /// <summary>What the times count the character as.</summary>
    public string CloneText { get => _cloneText; private set => this.RaiseAndSetIfChanged(ref _cloneText, value); }

    // ── The plan ─────────────────────────────────────────────────────────────

    public DataGridCollectionView RowsView { get; }
    private PlanLevelRow? _row;
    public PlanLevelRow? Row { get => _row; set { this.RaiseAndSetIfChanged(ref _row, value); this.RaisePropertyChanged(nameof(HasRow)); } }
    public bool HasRow => _row is not null;

    private bool _hideTrained;
    public bool HideTrained { get => _hideTrained; set { this.RaiseAndSetIfChanged(ref _hideTrained, value); RowsView.Refresh(); } }

    private bool _afterQueue;
    /// <summary>Counts from the end of the queue in the game, with what is in it trained.</summary>
    public bool AfterQueue { get => _afterQueue; set { this.RaiseAndSetIfChanged(ref _afterQueue, value); if (!_filling) Show(); } }

    private string _summary = "";
    public string Summary { get => _summary; private set => this.RaiseAndSetIfChanged(ref _summary, value); }
    private string _notice = "";
    public string Notice { get => _notice; private set { this.RaiseAndSetIfChanged(ref _notice, value); this.RaisePropertyChanged(nameof(HasNotice)); } }
    public bool HasNotice => _notice.Length > 0;

    // ── What to add ──────────────────────────────────────────────────────────

    private const int MostTargets = 60;
    private List<SkillTargetVm> _targets = [];
    /// <summary>What the box lists for the words typed: names that start with them first. A few dozen at most, as there are thousands.</summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>> Populator => (text, ct) => Task.Run(() => Matching(text), ct);
    private IEnumerable<object> Matching(string? text)
    {
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? [] : _targets.Where(t => words.All(t.Matches))
            .OrderBy(t => t.Name.StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).Take(MostTargets).ToList<object>();
    }
    private SkillTargetVm? _target;
    public SkillTargetVm? Target { get => _target; set { this.RaiseAndSetIfChanged(ref _target, value); this.RaisePropertyChanged(nameof(NeedsLevel)); } }
    /// <summary>A skill is added up to a level; an item asks for its own.</summary>
    public bool NeedsLevel => _target?.Target.IsSkill != false;
    private string _targetText = "";
    public string TargetText { get => _targetText; set => this.RaiseAndSetIfChanged(ref _targetText, value ?? ""); }

    public IReadOnlyList<Choice<int>> Levels { get; } = [.. Enumerable.Range(1, SkillBook.MaxLevel).Select(l => new Choice<int>(l, SkillLabels.Level(l)))];
    private Choice<int> _level;
    public Choice<int> Level { get => _level; set { if (value is not null) this.RaiseAndSetIfChanged(ref _level, value); } }

    public ReactiveCommand<Unit, Unit> AddCommand    { get; }
    public ReactiveCommand<Unit, Unit> MergeCommand  { get; }
    public ReactiveCommand<Unit, Unit> NewCommand    { get; }
    public ReactiveCommand<Unit, Unit> RenameCommand { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }
    public ReactiveCommand<Unit, Unit> UpCommand     { get; }
    public ReactiveCommand<Unit, Unit> DownCommand   { get; }
    public ReactiveCommand<Unit, Unit> TopCommand    { get; }
    public ReactiveCommand<Unit, Unit> EndCommand    { get; }
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }

    // ── Queue and attributes ─────────────────────────────────────────────────

    public BulkObservableCollection<QueueLevelRow> Queue      { get; } = [];
    public BulkObservableCollection<AttributeRow>  Attributes { get; } = [];
    public BulkObservableCollection<ImplantSetRow> Implants   { get; } = [];
    private string _queueText = "";
    public string QueueText { get => _queueText; private set => this.RaiseAndSetIfChanged(ref _queueText, value); }
    private string _remapText = "";
    public string RemapText { get => _remapText; private set => this.RaiseAndSetIfChanged(ref _remapText, value); }
    private string _remapWhen = "";
    public string RemapWhen { get => _remapWhen; private set => this.RaiseAndSetIfChanged(ref _remapWhen, value); }
    private bool _hasRemap;
    /// <summary>There is something left to train and the attributes are known: the columns and rows that weigh them up have something to say.</summary>
    public bool HasRemap { get => _hasRemap; private set => this.RaiseAndSetIfChanged(ref _hasRemap, value); }

    // ── Reading ──────────────────────────────────────────────────────────────

    public async Task LoadAsync()
    {
        var mine = ++_reading;
        try
        {
            var character = _character?.Value ?? Remembered(UiState.SkillPlansCharacter);
            var plan      = Plans.Any(p => p == _plan) ? _plan!.Value : Remembered(UiState.SkillPlansPlan);
            var read = await Task.Run(async () =>
            {
                var book   = await _skills.BookAsync();
                var pilots = await _skills.PilotsAsync();
                var who    = pilots.Find(p => p.CharacterId == character) ?? pilots.FirstOrDefault();
                var plans  = who is null ? [] : await _store.ListAsync(who.CharacterId);
                var shown  = plans.Find(p => p.Id == plan) ?? plans.FirstOrDefault();
                return (book, pilots, who, plans, open: shown is null ? null : await _store.OpenAsync(shown.Id));
            });
            await SdeNames.EnsureLoadedAsync();
            if (mine != _reading) return;   // a later reading has started: that one is shown

            _filling = true;
            try
            {
                (_book, _pilots, _levels) = (read.book, read.pilots, read.open?.Levels ?? []);
                ListSync.Sync(Characters, [.. read.pilots.Select(p => new Choice<long>(p.CharacterId, p.Name))], c => c.Value);
                _character = Characters.FirstOrDefault(c => c.Value == read.who?.CharacterId);
                _open = read.open?.Plan;
                ListSync.Sync(Plans, [.. read.plans.Select(p => new Choice<long>(p.Id, p.Name))], p => p);   // the name too: a plan can be renamed
                _plan = Plans.FirstOrDefault(p => p.Value == _open?.Id);
                ListSync.Sync(Others, [.. Plans.Where(p => p != _plan)], p => p);
                if (_other is null || !Others.Contains(_other)) Other = Others.FirstOrDefault();
                _clone = Clones.First(c => c.Value == (read.who is { } w && SkillService.CloneStatesSet().TryGetValue(w.CharacterId, out var set) ? set : CloneState.Unknown));
                foreach (var changed in new[] { nameof(Character), nameof(Plan), nameof(HasPlan), nameof(HasOthers), nameof(Clone) }) this.RaisePropertyChanged(changed);
                IsEmpty = read.who is not null && read.open is null;
            }
            finally { _filling = false; }
            Show();
        }
        catch (Exception ex)
        {
            _errors.Log(nameof(SkillPlansViewModel), nameof(LoadAsync), ex);
            if (mine == _reading) Notice = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
    }

    /// <summary>New game data has been imported: other skills, and other things that need them.</summary>
    public void GameDataChanged()
    {
        _ = LoadAsync();
        _ = LoadTargetsAsync();
    }

    private static long Remembered(string key) => long.TryParse(UiState.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    private async Task LoadTargetsAsync()
    {
        try
        {
            var all = await Task.Run(() => _skills.TargetsAsync());
            await SdeNames.EnsureLoadedAsync();
            _targets = [.. all.Select(t => new SkillTargetVm(t)).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception ex) { _errors.Log(nameof(SkillPlansViewModel), nameof(LoadTargetsAsync), ex); }
    }

    private SkillPilot? Pilot => _pilots.Find(p => p.CharacterId == _character?.Value);

    /// <summary>What is on screen, worked out from the plan and the character.</summary>
    private void Show()
    {
        var now = AppClock.UtcNow;
        if (Pilot is not { } today)
        {
            _steps = [];
            _rows.ResetTo([]);
            Queue.ResetTo([]);
            Attributes.ResetTo([]);
            Implants.ResetTo([]);
            (Summary, QueueText, RemapText, RemapWhen, CloneText, HasRemap) = (CharactersText.PlanNoCharacters, "", "", "", "", false);
            return;
        }
        var (pilot, start) = _afterQueue ? today.AfterQueue(_book, now) : (today, now);
        _steps = SkillTraining.Steps(_book, pilot, _levels, start);
        ShowPlan(today, pilot, now);
        ShowQueue(today, now);
        ShowAttributes(pilot, now);
        CloneText = _clone.Value != CloneState.Unknown ? "" : today.CloneFound switch
        {
            CloneState.Alpha => CharactersText.CloneFoundAlpha,
            CloneState.Omega => CharactersText.CloneFoundOmega,
            _                => CharactersText.CloneFoundNone,
        };
    }

    private void ShowPlan(SkillPilot today, SkillPilot pilot, DateTimeOffset now)
    {
        var kept   = _row?.Skill;
        var steps  = _steps.ToDictionary(s => s.Skill);
        var queued = today.Queue.Select(q => new SkillLevel(q.SkillId, q.Level)).ToHashSet();
        var active = today.Queue.FirstOrDefault(q => q.Start <= now && q.Finish > now) is { } a ? new SkillLevel(a.SkillId, a.Level) : (SkillLevel?)null;
        _rows.ResetTo(_levels.Select((l, i) =>
        {
            var has   = today.Of(l.SkillId);
            var skill = _book.Skills.GetValueOrDefault(l.SkillId);
            var step  = steps.GetValueOrDefault(l);
            return new PlanLevelRow(i + 1, l, SkillLabels.Name(_book, l.SkillId), skill?.Group ?? "",
                skill is null ? "" : $"{SkillLabels.Attribute(skill.Primary)} / {SkillLabels.Attribute(skill.Secondary)}",
                step?.Points ?? 0, step?.Time, step?.Done, has.Trained >= l.Level, has.Trained >= l.Level && has.Active < l.Level, active == l, queued.Contains(l));
        }).ToList());
        Row = _rows.FirstOrDefault(r => r.Skill == kept);

        var trained = _rows.Count(r => r.IsTrained);
        Summary = !today.IsKnown ? string.Format(CharactersText.SkillsNotReadLong, today.Name)
            : _open is null || _levels.Count == 0 ? ""
            : _steps.Count == 0 ? (trained == _levels.Count ? CharactersText.PlanAllTrained : CharactersText.PlanAllInQueue)
            : SkillTraining.Total(_steps) is { } left ? string.Format(CharactersText.PlanSummary, trained, _levels.Count, SkillLabels.Time(left), _steps[^1].Done!.Value.ToLocalTime())
            : string.Format(CharactersText.PlanSummaryNoTime, trained, _levels.Count);
    }

    private void ShowQueue(SkillPilot today, DateTimeOffset now)
    {
        var planned = _levels.ToHashSet();
        Queue.ResetTo(today.Queue.Select((q, i) => new QueueLevelRow(i + 1, q.SkillId, SkillLabels.Name(_book, q.SkillId), q.Level,
            q.Start is { } start && q.Finish is { } finish ? finish - (start > now ? start : now) : null, q.Finish, planned.Contains(new SkillLevel(q.SkillId, q.Level)))).ToList());
        QueueText = Queue.Count == 0 ? CharactersText.QueueEmpty
            : today.Queue.Max(q => q.Finish) is { } end ? string.Format(CharactersText.PlanQueueEnds, Queue.Count, end.ToLocalTime()) : CharactersText.QueuePaused;
    }

    private void ShowAttributes(SkillPilot pilot, DateTimeOffset now)
    {
        var known = pilot.Attributes;
        HasRemap  = known is not null && _steps.Count > 0;
        var best  = HasRemap ? SkillTraining.Best(_book, pilot, _steps) : null;
        Attributes.ResetTo(known is not { } own ? [] : Enum.GetValues<PilotAttribute>()
            .Select(a => new AttributeRow(SkillLabels.Attribute(a), own.Of(a), pilot.Implants.Of(a), best?.Attributes.Of(a))).ToList());
        RemapWhen = pilot.Remaps is not { } remaps ? CharactersText.RemapNoData
            : remaps.Bonus > 0 ? Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.RemapBonusOther), remaps.Bonus)
            : remaps.NextYearly is { } next && next > now ? string.Format(CharactersText.RemapAvailableOn, next.UtcDateTime)
            : CharactersText.RemapAvailable;
        if (best is null || known is not { } from)
        {
            RemapText = known is null ? "" : CharactersText.PlanRemapNothingLeft;
            Implants.ResetTo([]);
            return;
        }
        var takes = SkillTraining.TimeWith(_book, pilot, _steps, from, pilot.Implants);
        var saved = takes - best.Time;
        RemapText = saved < TimeSpan.FromMinutes(1) ? CharactersText.PlanRemapNoGain
            : string.Format(CharactersText.PlanRemapSaves, SkillLabels.Time(best.Time), SkillLabels.Time(saved));
        Implants.ResetTo(Enumerable.Range(1, 5).Select(size =>
        {
            var set  = AttributePoints.Even(size);
            var time = SkillTraining.TimeWith(_book, pilot, _steps, from, set);
            return new ImplantSetRow(string.Format(CharactersText.PlanImplantSet, size), SkillLabels.Time(time),
                time < takes ? SkillLabels.Time(takes - time) : "", SkillLabels.Time(SkillTraining.TimeWith(_book, pilot, _steps, best.Attributes, set)));
        }).ToList());
    }

    // ── Changing ─────────────────────────────────────────────────────────────

    private async Task GuardAsync(string what, Func<Task> run)
    {
        try { Notice = ""; await run(); }
        catch (Exception ex)
        {
            _errors.Log(nameof(SkillPlansViewModel), what, ex);
            Notice = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
    }

    /// <summary>Saves the plan with these levels, unless they are what it has. When another PC has changed it since, that is shown instead.</summary>
    private async Task ChangeAsync(List<SkillLevel> levels, string done = "")
    {
        if (_open is not { } plan) return;
        if (levels.SequenceEqual(_levels)) { Notice = done; return; }
        var saved = await Task.Run(() => _store.SaveAsync(plan.Id, plan.Revision, levels));
        await LoadAsync();
        Notice = saved is null ? CharactersText.PlanChangedElsewhere : done;
    }

    private Task AddAsync() => GuardAsync(nameof(AddAsync), async () =>
    {
        // Typed out and not picked: the one of that name.
        var target = _target ?? _targets.Find(t => StringComparer.CurrentCultureIgnoreCase.Equals(t.Name, _targetText.Trim()));
        if (_open is null || Pilot is not { } pilot) return;
        if (target is null) { Notice = CharactersText.PlanPickTarget; return; }
        IReadOnlyList<SkillLevel> wanted = target.Target.IsSkill ? [new(target.Target.TypeId, _level.Value)] : _book.NeedsOf(target.Target.TypeId);
        var levels = SkillPlanEdits.Add(_book, _levels, wanted, pilot.Trained);
        var added  = levels.Count - _levels.Count;
        await ChangeAsync(levels, added == 0 ? string.Format(CharactersText.PlanNothingToAdd, target.Name)
            : Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.PlanLevelsAddedOther), added));
        (Target, TargetText) = (null, "");
    });

    private Task MergeAsync() => GuardAsync(nameof(MergeAsync), async () =>
    {
        if (_open is null || _other is not { } other) return;
        if (await Task.Run(() => _store.OpenAsync(other.Value)) is not { } plan) { await LoadAsync(); return; }
        var levels = SkillPlanEdits.Merge(_book, _levels, plan.Levels);
        await ChangeAsync(levels, Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.PlanLevelsAddedOther), levels.Count - _levels.Count));
    });

    private Task MoveAsync(Func<SkillBook, IReadOnlyList<SkillLevel>, SkillLevel, List<SkillLevel>> move) => GuardAsync(nameof(MoveAsync), async () =>
    {
        if (_row is not { } row) return;
        var levels = move(_book, _levels, row.Skill);
        await ChangeAsync(levels, levels.SequenceEqual(_levels) ? CharactersText.PlanCannotMove : "");
    });

    private Task RemoveAsync() => GuardAsync(nameof(RemoveAsync), async () =>
    {
        if (_row is not { } row) return;
        var levels = SkillPlanEdits.Remove(_book, _levels, row.Skill);
        var along  = _levels.Count - levels.Count - 1;
        await ChangeAsync(levels, along > 0 ? Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.PlanAlsoRemovedOther), along) : "");
    });

    private Task NewAsync() => GuardAsync(nameof(NewAsync), async () =>
    {
        if (_character is not { } character || AskName is null || await AskName(CharactersText.TitleNewPlan, "") is not { } name) return;
        var plan = await Task.Run(() => _store.CreateAsync(character.Value, name, []));
        UiState.Set(UiState.SkillPlansPlan, plan.Id.ToString(CultureInfo.InvariantCulture));
        _plan = null;   // the one remembered is shown
        await LoadAsync();
    });

    private Task RenameAsync() => GuardAsync(nameof(RenameAsync), async () =>
    {
        if (_open is not { } plan || AskName is null || await AskName(CharactersText.TitleRenamePlan, plan.Name) is not { } name) return;
        await Task.Run(() => _store.RenameAsync(plan.Id, name));
        await LoadAsync();
    });

    private Task DeleteAsync() => GuardAsync(nameof(DeleteAsync), async () =>
    {
        if (_open is not { } plan || Confirm is null || !await Confirm(CharactersText.TitleDeletePlan, string.Format(CharactersText.ConfirmDeletePlan, plan.Name))) return;
        await Task.Run(() => _store.DeleteAsync(plan.Id));
        await LoadAsync();
    });

    /// <summary>What is left of the plan, a skill and a level on each line.</summary>
    public string ToCopy() => SkillLabels.ToCopy(_book, _steps.Select(s => s.Skill));
}
