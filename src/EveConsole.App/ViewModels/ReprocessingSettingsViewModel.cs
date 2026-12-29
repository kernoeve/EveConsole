using System.Collections.ObjectModel;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>One yield in use, as the settings list it.</summary>
public sealed record YieldLineVm(string Name, string PercentText);

/// <summary>
/// Reprocessing, on Settings → Industry: the best yields there are, percentages typed in, or those of a character at a
/// facility. Saved as they are changed, and every stored reprocessed value is worked out again after it.
/// </summary>
public class ReprocessingSettingsViewModel : ReactiveObject
{
    private readonly ReprocessingYields       _yields;
    private readonly ReprocessingValueService _values;
    private readonly AutoSave                 _autoSave;

    public IReadOnlyList<Choice<YieldSource>> Sources { get; } =
    [
        new(YieldSource.Max,       SettingsText.YieldSourceMax),
        new(YieldSource.Fixed,     SettingsText.YieldSourceFixed),
        new(YieldSource.Character, SettingsText.YieldSourceCharacter),
    ];

    /// <summary>The implants go by the name in the game, which is the same in every language.</summary>
    public IReadOnlyList<Choice<ReprocessingImplant>> Implants { get; } =
    [
        new(ReprocessingImplant.Current, SettingsText.YieldImplantCurrent),
        new(ReprocessingImplant.None,    SettingsText.YieldImplantNone),
        new(ReprocessingImplant.Rx801,   "RX-801 (+1%)"),
        new(ReprocessingImplant.Rx802,   "RX-802 (+2%)"),
        new(ReprocessingImplant.Rx804,   "RX-804 (+4%)"),
    ];

    public ObservableCollection<Choice<long>>   Characters { get; } = [];
    public ObservableCollection<Choice<string>> Facilities { get; } = [];
    /// <summary>What the choice comes to, to check against the game.</summary>
    public ObservableCollection<YieldLineVm>    Lines      { get; } = [];

    private Choice<YieldSource> _source;
    public Choice<YieldSource> Source
    {
        get => _source;
        set
        {
            if (value is null || value == _source) return;   // ⚠️ a refilled ComboBox sets null; that is not a choice
            this.RaiseAndSetIfChanged(ref _source, value);
            this.RaisePropertyChanged(nameof(IsFixed));
            this.RaisePropertyChanged(nameof(IsCharacter));
            Picked();
        }
    }

    public bool IsFixed     => _source.Value == YieldSource.Fixed;
    public bool IsCharacter => _source.Value == YieldSource.Character;

    private Choice<long>? _character;
    public Choice<long>? Character
    {
        get => _character;
        set { if (value is null || value == _character) return; this.RaiseAndSetIfChanged(ref _character, value); Picked(); }
    }

    private Choice<string>? _facility;
    public Choice<string>? Facility
    {
        get => _facility;
        set { if (value is null || value == _facility) return; this.RaiseAndSetIfChanged(ref _facility, value); Picked(); }
    }

    private Choice<ReprocessingImplant> _implant;
    public Choice<ReprocessingImplant> Implant
    {
        get => _implant;
        set { if (value is null || value == _implant) return; this.RaiseAndSetIfChanged(ref _implant, value); Picked(); }
    }

    // Nullable because an emptied number box sends null, which counts as 0.
    private decimal? _ore, _ice, _moonOre, _other, _gas;
    public decimal? Ore     { get => _ore;     set => Typed(ref _ore,     value, nameof(Ore)); }
    public decimal? Ice     { get => _ice;     set => Typed(ref _ice,     value, nameof(Ice)); }
    public decimal? MoonOre { get => _moonOre; set => Typed(ref _moonOre, value, nameof(MoonOre)); }
    public decimal? Other   { get => _other;   set => Typed(ref _other,   value, nameof(Other)); }
    public decimal? Gas     { get => _gas;     set => Typed(ref _gas,     value, nameof(Gas)); }

    private string _problem = "";
    /// <summary>Why the yields asked for aren't in use, or what is left out of them. Empty when nothing is.</summary>
    public string Problem { get => _problem; private set => this.RaiseAndSetIfChanged(ref _problem, value); }

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    public ReprocessingSettingsViewModel(ReprocessingYields yields, ReprocessingValueService values)
    {
        _yields   = yields;
        _values   = values;
        _source   = Sources[0];
        _implant  = Implants[0];
        _autoSave = new AutoSave(SaveAsync, ex => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        Take(yields.Choice);   // the shared preferences are already in memory
    }

    /// <summary>The characters and facilities to pick from, and the yields in use, read again as the window opens.</summary>
    public async Task LoadAsync()
    {
        await FlushAsync();
        try
        {
            var choice  = _yields.Choice;
            var (options, set) = await Task.Run(async () =>
                (await _yields.OptionsAsync().ConfigureAwait(false), await _yields.LoadAsync(choice).ConfigureAwait(false)));
            using (_autoSave.Suspend())
            {
                Characters.Clear();
                foreach (var (id, name) in options.Characters) Characters.Add(new Choice<long>(id, name));
                Facilities.Clear();
                foreach (var f in options.Facilities) Facilities.Add(new Choice<string>(f.Key, YieldText.Facility(f)));
                Take(choice);
            }
            Show(set);
        }
        catch (Exception ex) { Status = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    public Task FlushAsync() => _autoSave.FlushAsync();

    private void Take(YieldChoice c)
    {
        using var _ = _autoSave.Suspend();
        Source  = Sources.First(x => x.Value == c.Source);
        Implant = Implants.First(x => x.Value == c.Implant);
        (Ore, Ice, MoonOre, Other, Gas) = (c.Ore, c.Ice, c.MoonOre, c.Other, c.Gas);
        // Set past their setters, which take no null: a character or facility since removed leaves the picker empty.
        _character = Characters.FirstOrDefault(x => x.Value == c.CharacterId);
        _facility  = Facilities.FirstOrDefault(x => x.Value == c.Facility);
        this.RaisePropertyChanged(nameof(Character));
        this.RaisePropertyChanged(nameof(Facility));
    }

    private void Picked()
    {
        if (!_autoSave.IsSuspended) _autoSave.Changed();
    }

    private void Typed(ref decimal? field, decimal? value, string name)
    {
        if (value == field) return;
        this.RaiseAndSetIfChanged(ref field, value, name);
        if (!_autoSave.IsSuspended) _autoSave.Typed();
    }

    private async Task SaveAsync()
    {
        // ⚠️ An empty picker keeps what is stored: the lists may not be read yet, and a facility that is gone is said to be.
        var stored = _yields.Choice;
        var choice = new YieldChoice(Source.Value, Ore ?? 0, Ice ?? 0, MoonOre ?? 0, Other ?? 0, Gas ?? 0,
            Character?.Value ?? stored.CharacterId, Facility?.Value ?? stored.Facility, Implant.Value);
        if (choice == stored) return;

        var (before, after) = await Task.Run(async () =>
        {
            var was = await _yields.LoadAsync(stored).ConfigureAwait(false);
            await _yields.SaveAsync(choice).ConfigureAwait(false);
            return (was, await _yields.LoadAsync(choice).ConfigureAwait(false));
        });
        Show(after);
        _ = _autoSave.FlashAsync(s => Status = s, SettingsText.Saved);
        // Not awaited: closing Settings waits for the save, not for this. It logs its own failure.
        if (before.Signature != after.Signature) _ = Task.Run(() => _values.RecalculateForYieldsAsync());
    }

    private void Show(YieldSet set)
    {
        Lines.Clear();
        foreach (var line in set.Lines) Lines.Add(new YieldLineVm(YieldText.Of(line), YieldText.Percent(line.Yield)));
        Problem = set.Problem switch
        {
            YieldProblem.NoCharacter => SettingsText.YieldProblemNoCharacter,
            YieldProblem.NoSkills    => string.Format(SettingsText.YieldProblemNoSkills, set.CharacterName),
            YieldProblem.NoFacility  => _yields.Choice.Facility is null ? SettingsText.YieldProblemNoFacility : SettingsText.YieldProblemFacilityGone,
            _ => set.Facility?.NpcBaseYield is not null ? SettingsText.YieldNoGasAtStation : "",
        };
    }
}
