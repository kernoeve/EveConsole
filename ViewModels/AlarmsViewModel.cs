using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq.Expressions;
using System.Reactive;
using System.Reactive.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using EveConsole.Alarms;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>One row in the alarm list.</summary>
public sealed class AlarmRowVm : ReactiveObject
{
    public required long   Id          { get; init; }
    public required string Name        { get; init; }
    public required string Condition   { get; init; }
    public required string CreatedBy   { get; init; }

    private bool _enabled;
    public bool Enabled
    {
        get => _enabled;
        set => this.RaiseAndSetIfChanged(ref _enabled, value);
    }

    public required int             FireCount   { get; init; }
    public required DateTimeOffset? LastFiredAt { get; init; }
    public string?                  Error       { get; init; }

    public string StatusText => !Enabled       ? AlarmsText.AlarmStatusDisabled
                              : Error is not null ? AlarmsText.AlarmStatusError
                              : FireCount > 0  ? string.Format(AlarmsText.AlarmStatusArmedFired, FireCount)
                                               : AlarmsText.AlarmStatusArmed;

    public string LastFiredText => LastFiredAt is { } t
        ? t.ToUniversalTime().ToString(CommonText.DateDayTime, CultureInfo.CurrentCulture) + " EVE"
        : "—";

    public bool IsAgentCreated => string.Equals(CreatedBy, "agent", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A check in the editor's Check list: the condition, and the words the screen shows for it.
///
/// <para>⚠️ A wrapper rather than the condition itself. The condition's own DisplayName and
/// Description are the agent's and stay English; the list binds these two names, which answer
/// with <see cref="IAlarmCondition.ScreenName"/> and <see cref="IAlarmCondition.ScreenDescription"/>.</para>
/// </summary>
public sealed class AlarmConditionChoice(IAlarmCondition condition)
{
    public IAlarmCondition Condition   { get; } = condition;
    public string          DisplayName => Condition.ScreenName;
    public string          Description => Condition.ScreenDescription;

    public override string ToString() => DisplayName;
}

/// <summary>
/// A single form field derived from a condition's JSON Schema, so a new condition type gets a
/// usable editor without any new XAML.
/// </summary>
public sealed partial class AlarmFieldVm : ReactiveObject
{
    public required string  Name        { get; init; }
    public required string  Label       { get; init; }
    public required string  Kind        { get; init; }  // string | integer | boolean | datetime | enum | item | list | threshold
    public          string? Description { get; init; }
    public          bool    Required    { get; init; }

    /// <summary>An enum field's values, as the config stores them.</summary>
    public IReadOnlyList<string>? Options { get; init; }

    /// <summary>
    /// The same values with the words the screen shows for them: what an enum pick list binds as
    /// its items, with <see cref="SelectedOption"/> as its selection, to show those words.
    ///
    /// <para>⚠️ The enum values are the schema's English and are what gets saved and compared, so
    /// a pick list showing translated words must pick a <see cref="Choice{T}"/> and never match
    /// the words back to a value.</para>
    /// </summary>
    public IReadOnlyList<Choice<string>>? OptionChoices { get; init; }

    /// <summary>The choice whose value is in <see cref="Text"/>.</summary>
    public Choice<string>? SelectedOption
    {
        get => OptionChoices?.FirstOrDefault(o => o.Value == Text);
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            Text = value.Value;
        }
    }

    /// <summary>The word after a threshold's number — "units", "ISK".</summary>
    public string? Suffix { get; init; }

    /// <summary>What a new alarm starts with, from the schema's "default"; null for none.</summary>
    public string? Default { get; init; }

    /// <summary>
    /// The stage this field belongs to, by the schema's naming (<c>stage2_seconds</c>), or null.
    /// A stage's field is shown with the stage's actions rather than among the check's fields.
    /// </summary>
    public int? StageNumber =>
        StageSecondsName.Match(Name) is { Success: true } m
            ? int.Parse(m.Groups[1].Value) : null;

    [System.Text.RegularExpressions.GeneratedRegex(@"^stage(\d+)_seconds$")]
    private static partial System.Text.RegularExpressions.Regex StageSecondsName { get; }

    public bool IsStage => StageNumber is not null;

    /// <summary>
    /// The choice this field depends on, by the schema's <c>show_if</c>: shown only while the
    /// field named here holds one of <see cref="ShowIfValues"/>. Null for a field always shown.
    /// Hidden is not cleared — a list kept aside comes back when its choice does, and the check
    /// reads only the fields its choice uses.
    /// </summary>
    public string? ShowIfField { get; init; }
    public IReadOnlyList<string>? ShowIfValues { get; init; }

    private bool _applies = true;
    /// <summary>False while the choice this field depends on says it does not apply.</summary>
    public bool Applies
    {
        get => _applies;
        set { this.RaiseAndSetIfChanged(ref _applies, value); this.RaisePropertyChanged(nameof(IsInForm)); this.RaisePropertyChanged(nameof(HasSectionHeading)); }
    }

    /// <summary>Shown among the check's fields: not a stage's, and in force.</summary>
    public bool IsInForm => !IsStage && Applies;

    /// <summary>The field this one sits beside on one row, by the schema's <c>beside</c> — two
    /// small numbers that go together, such as "Jumps" and "Light years". Null for a row of its own.</summary>
    public string? BesideName { get; init; }

    private AlarmFieldVm? _partner;
    /// <summary>The field shown to the right of this one, in its row; null for none.</summary>
    public AlarmFieldVm? Partner
    {
        get => _partner;
        set
        {
            this.RaiseAndSetIfChanged(ref _partner, value);
            this.RaisePropertyChanged(nameof(HasPartner));
            this.RaisePropertyChanged(nameof(Span));
        }
    }
    public bool HasPartner => _partner is not null;

    /// <summary>How many of the row's three columns this field takes: all of them alone, the
    /// first beside a partner.</summary>
    public int Span => _partner is null ? 3 : 1;

    private bool _isBeside;
    /// <summary>Shown in its partner's row, so not in a row of its own.</summary>
    public bool IsBeside { get => _isBeside; set => this.RaiseAndSetIfChanged(ref _isBeside, value); }

    /// <summary>The group of fields this one is in, by the schema's <c>section</c>; null for none.</summary>
    public string? Section { get; init; }

    private string? _sectionHeading;
    /// <summary>The heading shown above this field: set on the first field of each section, in the
    /// check's words (<see cref="IAlarmCondition.ScreenSection"/>). Null for every other field.</summary>
    public string? SectionHeading
    {
        get => _sectionHeading;
        set { this.RaiseAndSetIfChanged(ref _sectionHeading, value); this.RaisePropertyChanged(nameof(HasSectionHeading)); }
    }
    /// <summary>Its heading shows: it has one, and the field itself is in the form.</summary>
    public bool HasSectionHeading => !string.IsNullOrEmpty(_sectionHeading) && IsInForm;

    public AlarmFieldVm()
    {
        AddCommand    = ReactiveCommand.CreateFromTask(AddAsync);
        RemoveCommand = ReactiveCommand.Create<AlarmNameSuggestion>(item => Items.Remove(item));
    }

    private string _text = "";
    public string Text
    {
        get => _text;
        set
        {
            this.RaiseAndSetIfChanged(ref _text, value);
            this.RaisePropertyChanged(nameof(UnitsEnabled));
            this.RaisePropertyChanged(nameof(SelectedOption));
        }
    }

    // ── A choice with a number ──
    //
    // "Jump fuel: [Lower than ▾] [5,000] units". The schema declares the number as its own
    // integer property and names it on the choice with "units"; the editor shows the two as
    // one row, and the number only means anything once a choice other than the first is made.

    /// <summary>The integer property this choice's number is stored in, or null.</summary>
    public string? UnitsName { get; init; }
    public bool    HasUnits  => UnitsName is not null;

    private string _unitsText = "";
    public string UnitsText { get => _unitsText; set => this.RaiseAndSetIfChanged(ref _unitsText, value); }

    /// <summary>The first choice is always the "don't care" one, and then the number is moot.</summary>
    public bool UnitsEnabled => HasUnits && Options is { Count: > 0 } && Text != Options[0];

    private bool _flag;
    public bool Flag { get => _flag; set => this.RaiseAndSetIfChanged(ref _flag, value); }

    private DateTimeOffset? _date;
    public DateTimeOffset? Date
    {
        get => _date;
        set { this.RaiseAndSetIfChanged(ref _date, value); this.RaisePropertyChanged(nameof(EquivalentText)); }
    }

    private TimeSpan _time;
    public TimeSpan Time
    {
        get => _time;
        set { this.RaiseAndSetIfChanged(ref _time, value); this.RaisePropertyChanged(nameof(EquivalentText)); }
    }

    /// <summary>
    /// True when the pickers mean EVE time (UTC). Set on the date-time field itself rather than
    /// standing as its own row, because "a wall-clock time, and which clock it means" is one
    /// decision — and every later condition that takes a time will want the same pairing.
    /// </summary>
    private bool _useEveTime = true;
    public bool UseEveTime
    {
        get => _useEveTime;
        set { this.RaiseAndSetIfChanged(ref _useEveTime, value); this.RaisePropertyChanged(nameof(EquivalentText)); }
    }

    /// <summary>Set when the condition's schema declares a zone alongside this date-time.</summary>
    public bool HasZone { get; set; }

    /// <summary>
    /// The two clocks, by what they mean: true is EVE time.
    ///
    /// <para>⚠️ Was a pair of strings, and the setter compared the pick against "Local time" —
    /// in another language the words would never have matched, and every pick would have read
    /// as EVE time.</para>
    /// </summary>
    public IReadOnlyList<Choice<bool>> ZoneOptions { get; } =
    [
        new(true,  AlarmsText.ZoneEveTime),
        new(false, AlarmsText.ZoneLocalTime),
    ];

    public Choice<bool> SelectedZone
    {
        get => ZoneOptions.First(o => o.Value == UseEveTime);
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            UseEveTime = value.Value;
        }
    }

    /// <summary>
    /// The same instant on the other clock. EVE Console shows EVE time in its header and the
    /// machine clock everywhere else, so an unlabelled time is genuinely ambiguous — this spells
    /// out both rather than leaving the user to do the arithmetic.
    /// </summary>
    public string EquivalentText
    {
        get
        {
            if (!IsDateTime || Date is not { } d) return "";

            var offset  = UseEveTime ? TimeSpan.Zero : TimeZoneInfo.Local.GetUtcOffset(d.DateTime);
            var instant = new DateTimeOffset(d.Year, d.Month, d.Day,
                Time.Hours, Time.Minutes, Time.Seconds, offset);

            return UseEveTime
                ? string.Format(AlarmsText.EquivalentLocal, instant.ToLocalTime())
                : string.Format(AlarmsText.EquivalentEve, instant.ToUniversalTime());
        }
    }

    public bool IsText     => Kind is "string" or "integer" or "number";
    public bool IsBoolean  => Kind == "boolean";
    public bool IsDateTime => Kind == "datetime";
    public bool IsEnum     => Kind == "enum";

    /// <summary>An item name, offered as a type-ahead over the SDE rather than typed blind.</summary>
    public bool IsItem => Kind == "item";

    /// <summary>
    /// Several names, each picked from a type-ahead and shown as a removable chip. What a schema
    /// array of strings becomes; <see cref="Text"/> is the entry box.
    /// </summary>
    public bool IsList => Kind == "list";

    /// <summary>
    /// A number that is only in force when its box is ticked: "fuel lower than [5,000]". One
    /// integer property in the config — present when armed, absent when not — because the
    /// checkbox is a way of saying "no threshold", not a second fact to store.
    /// </summary>
    public bool IsThreshold => Kind == "threshold";

    /// <summary>The list's names: each stored as the English the checks match on, and shown in the
    /// interface language. A list of anything else holds the text as typed, twice.</summary>
    public ObservableCollection<AlarmNameSuggestion> Items { get; } = [];

    public ReactiveCommand<Unit, Unit>                AddCommand    { get; }
    public ReactiveCommand<AlarmNameSuggestion, Unit> RemoveCommand { get; }

    /// <summary>Says what a typed name names: the English to store and the name to show, whatever
    /// language it was typed in, or null for a name that names nothing. Set by the parent for name
    /// fields; a name it refuses is not added.</summary>
    public Func<string, CancellationToken, Task<AlarmNameSuggestion?>>? Resolver { get; set; }

    private string _error = "";
    public string Error
    {
        get => _error;
        set { this.RaiseAndSetIfChanged(ref _error, value); this.RaisePropertyChanged(nameof(HasError)); }
    }
    public bool HasError => Error.Length > 0;

    private async Task AddAsync()
    {
        var typed = Text.Trim();
        if (typed.Length == 0) return;

        // A name that resolves to nothing would make a filter that matches nothing, and say so
        // nowhere. Refuse it here, while it is still in front of the user. One typed in the
        // interface language, or another of the game client's, goes in as its English.
        var name = new AlarmNameSuggestion(typed, typed);
        if (Resolver is not null)
        {
            if (await Resolver(typed, CancellationToken.None) is not { } known)
            {
                Error = string.Format(AlarmsText.NotAKnownName, typed);
                return;
            }
            name = known;
        }

        Error = "";
        if (!Items.Any(i => string.Equals(i.English, name.English, StringComparison.OrdinalIgnoreCase)))
            Items.Add(name);
        Text = "";
    }

    /// <summary>Supplies type-ahead suggestions. Set by the parent for item and list fields.</summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>>? Populator { get; set; }

    /// <summary>A SQL field needs room to breathe; everything else is a single line.</summary>
    public bool IsMultiline => Kind == "string" && Name.Contains("sql", StringComparison.OrdinalIgnoreCase);
    public double MinHeight => IsMultiline ? 96 : 0;
}

/// <summary>
/// A name as the alarm stores it, the English the checks match on, and as the screen shows it, in
/// the interface language: a type-ahead suggestion, and each entry of a list of names.
///
/// <para>⚠️ The box takes <see cref="ToString"/> — the English — when one is picked, so the saved
/// config keeps the name the checks match on, whatever language the list was read in.</para>
/// </summary>
/// <param name="Region">A system's region, shown to its right in the list; "" for anything else.</param>
public sealed record AlarmNameSuggestion(string English, string Shown, string Region = "")
{
    /// <summary>The English, beside the shown name, when the two differ.</summary>
    public bool IsTranslated => !string.Equals(English, Shown, StringComparison.Ordinal);

    public override string ToString() => English;
}

/// <summary>One action attached to the alarm being edited.</summary>
public sealed class AlarmActionVm : ReactiveObject
{
    private readonly AlarmSoundService _sounds;

    public AlarmActionVm(
        AlarmSoundService                 sounds,
        ObservableCollection<AlarmSound>  catalog,
        Func<Task<string?>>               pickFile,
        AlarmActionKind                   kind,
        JsonElement                       cfg)
    {
        _sounds         = sounds;
        AvailableSounds = catalog;      // shared, so an imported file shows up in every picker
        _kind           = kind;

        // No title or body stored means the alarm was saved on the default wording — which is
        // also the state a brand-new action starts in.
        _useDefaultText = Str(cfg, "title") is null
                       && Str(cfg, "body") is null
                       && Str(cfg, "message") is null;

        var soundKey = Str(cfg, "sound") ?? AlarmSoundService.DefaultKey;
        _sound       = catalog.FirstOrDefault(s => s.Key == soundKey) ?? catalog.FirstOrDefault();
        _volume      = Int(cfg, "volume") ?? 100;
        _title       = Str(cfg, "title") ?? "";
        _body        = Str(cfg, "body") ?? Str(cfg, "message") ?? "";
        _instruction = Str(cfg, "instruction") ?? "";
        _stage       = Int(cfg, "stage") ?? 0;
        _loop        = cfg.ValueKind == JsonValueKind.Object && cfg.TryGetProperty("loop", out var lp) && lp.ValueKind == JsonValueKind.True;

        PreviewCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (Sound is { } s) await _sounds.PlayAsync(s.Key, Volume);
            OnPlayed?.Invoke();
        });

        RemoveCommand = ReactiveCommand.Create(() => OnRemove?.Invoke(this));

        AddSoundCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            var path = await pickFile();
            if (path is null) return;

            // Copied into the app data folder rather than referenced where it sits, so the
            // alarm keeps working if the original is moved or deleted.
            var added = sounds.AddCustomSound(path);
            if (added is null)
            {
                ImportError = AlarmsText.UnsupportedSoundFile;
                return;
            }

            ImportError = "";
            if (catalog.All(s => s.Key != added.Key)) catalog.Add(added);
            Sound = catalog.FirstOrDefault(s => s.Key == added.Key);
        });
    }

    private string _importError = "";
    public string ImportError
    {
        get => _importError;
        private set => this.RaiseAndSetIfChanged(ref _importError, value);
    }

    /// <summary>
    /// When set, no title or body is stored and the condition supplies the wording at firing
    /// time — so an intel alert names the systems and a price alert names the item and price,
    /// without anyone writing a template.
    /// </summary>
    private bool _useDefaultText = true;
    public bool UseDefaultText
    {
        get => _useDefaultText;
        set => this.RaiseAndSetIfChanged(ref _useDefaultText, value);
    }

    /// <summary>Describes the wording the selected check would use. Set by the parent.</summary>
    private string _defaultTextPreview = "";
    public string DefaultTextPreview
    {
        get => _defaultTextPreview;
        set => this.RaiseAndSetIfChanged(ref _defaultTextPreview, value);
    }

    private AlarmActionKind _kind;
    public AlarmActionKind Kind
    {
        get => _kind;
        set
        {
            this.RaiseAndSetIfChanged(ref _kind, value);
            this.RaisePropertyChanged(nameof(IsSound));
            this.RaisePropertyChanged(nameof(IsTts));
            this.RaisePropertyChanged(nameof(IsAgent));
            this.RaisePropertyChanged(nameof(IsAlert));
            this.RaisePropertyChanged(nameof(IsDialog));
            this.RaisePropertyChanged(nameof(HasText));
        }
    }

    public IReadOnlyList<AlarmActionKind> AvailableKinds { get; } =
        [AlarmActionKind.Sound, AlarmActionKind.TtsDirect, AlarmActionKind.AgentNotify, AlarmActionKind.Alert, AlarmActionKind.Dialog];

    public ObservableCollection<AlarmSound> AvailableSounds { get; }

    private AlarmSound? _sound;
    public AlarmSound? Sound { get => _sound; set => this.RaiseAndSetIfChanged(ref _sound, value); }

    private int _volume;
    public int Volume { get => _volume; set => this.RaiseAndSetIfChanged(ref _volume, value); }

    private string _title;
    public string Title { get => _title; set => this.RaiseAndSetIfChanged(ref _title, value); }

    private string _body;
    public string Body { get => _body; set => this.RaiseAndSetIfChanged(ref _body, value); }

    private string _instruction;
    public string Instruction { get => _instruction; set => this.RaiseAndSetIfChanged(ref _instruction, value); }

    public bool IsSound  => Kind == AlarmActionKind.Sound;
    public bool IsTts    => Kind == AlarmActionKind.TtsDirect;
    public bool IsAgent  => Kind == AlarmActionKind.AgentNotify;
    public bool IsAlert  => Kind == AlarmActionKind.Alert;
    public bool IsDialog => Kind == AlarmActionKind.Dialog;
    public bool HasText  => IsAlert || IsDialog;

    /// <summary>Takes this action out of whichever list owns it. Set by that list.</summary>
    public Action<AlarmActionVm>? OnRemove { get; set; }

    /// <summary>Called after a preview, which may have failed.</summary>
    public Action? OnPlayed { get; set; }
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }

    // ── Stages ──
    //
    // Set by the owner. Zero for an ordinary check's action; for a staged check the action lives
    // in its stage's list, and Stage says which, so the config carries it.

    private int _stageCount;
    public int StageCount
    {
        get => _stageCount;
        set { this.RaiseAndSetIfChanged(ref _stageCount, value); this.RaisePropertyChanged(nameof(HasStages)); }
    }

    public bool HasStages => StageCount > 0;

    /// <summary>The stage this action runs at; 0 for an ordinary check.</summary>
    private int _stage;
    public int Stage { get => _stage; set => this.RaiseAndSetIfChanged(ref _stage, value); }

    /// <summary>A sound that plays again and again until the situation is acknowledged or ends.</summary>
    private bool _loop;
    public bool Loop { get => _loop; set => this.RaiseAndSetIfChanged(ref _loop, value); }

    public ReactiveCommand<Unit, Unit> PreviewCommand  { get; }
    public ReactiveCommand<Unit, Unit> AddSoundCommand { get; }

    public string ToConfigJson()
    {
        var o = new JsonObject();
        if (HasStages && Stage > 0) o["stage"] = Stage;
        switch (Kind)
        {
            case AlarmActionKind.Sound:
                o["sound"]  = Sound?.Key ?? AlarmSoundService.DefaultKey;
                o["volume"] = Volume;
                if (HasStages && Loop) o["loop"] = true;
                break;
            case AlarmActionKind.AgentNotify:
                if (!string.IsNullOrWhiteSpace(Instruction)) o["instruction"] = Instruction;
                break;
            // Empty means "say what the check composed", which is the point of the action.
            case AlarmActionKind.TtsDirect:
                if (!string.IsNullOrWhiteSpace(Body)) o["message"] = Body;
                break;
            // Nothing written means "use the condition's own wording" — the absence is the
            // instruction, so the default follows the check even if it changes later.
            case AlarmActionKind.Alert:
                if (!UseDefaultText)
                {
                    if (!string.IsNullOrWhiteSpace(Title)) o["title"] = Title;
                    if (!string.IsNullOrWhiteSpace(Body))  o["body"]  = Body;
                }
                break;
            case AlarmActionKind.Dialog:
                if (!UseDefaultText)
                {
                    if (!string.IsNullOrWhiteSpace(Title)) o["title"]   = Title;
                    if (!string.IsNullOrWhiteSpace(Body))  o["message"] = Body;
                }
                break;
        }
        return o.ToJsonString();
    }

    private static string? Str(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var p)
        && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int? Int(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var p)
        && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : null;
}

/// <summary>
/// One stage of a staged check in the editor: the stage's own field (when it fires) and the
/// actions that run at it, each added by the user — nothing is seeded, because one person wants
/// the agent at every stage and a klaxon at the last, and the next wants something else.
/// </summary>
public sealed class AlarmStageVm : ReactiveObject
{
    public AlarmStageVm(int number, AlarmFieldVm? field, Func<int, AlarmActionVm> newAction)
    {
        Number = number;
        Field  = field;
        Actions.CollectionChanged += (_, _) => this.RaisePropertyChanged(nameof(IsEmpty));
        AddActionCommand = ReactiveCommand.Create(() =>
        {
            var action = newAction(Number);
            action.OnRemove = a => Actions.Remove(a);
            Actions.Add(action);
        });
    }

    public int    Number   { get; }
    public string Title    => string.Format(AlarmsText.StageTitle, Number);
    public AlarmFieldVm? Field { get; }
    public bool   HasField => Field is not null;

    public ObservableCollection<AlarmActionVm> Actions { get; } = [];
    public bool IsEmpty => Actions.Count == 0;

    public ReactiveCommand<Unit, Unit> AddActionCommand { get; }

    /// <summary>Adopts an action loaded from the database.</summary>
    public void Adopt(AlarmActionVm action)
    {
        action.Stage    = Number;
        action.OnRemove = a => Actions.Remove(a);
        Actions.Add(action);
    }
}

/// <summary>A past firing, shown as history.</summary>
public sealed class AlarmEventVm
{
    public required DateTimeOffset FiredAt    { get; init; }
    public required string         AlarmName  { get; init; }
    public required string         Summary    { get; init; }
    public required int            MatchCount { get; init; }

    /// <summary>Shown in EVE time, matching the header clock and the alarm editor's default.</summary>
    public string WhenText => FiredAt.ToUniversalTime().ToString(CommonText.DateDayTimeSeconds, CultureInfo.CurrentCulture);
}

/// <summary>An outstanding alert raised by the Alert action.</summary>
public sealed class AlarmAlertVm : ReactiveObject
{
    public required long           Id        { get; init; }
    public required string         Title     { get; init; }
    public required string?        Body      { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }

    public string WhenText => CreatedAt.ToLocalTime().ToString(CommonText.DateDayTime, CultureInfo.CurrentCulture);

    public ReactiveCommand<Unit, Unit>? DismissCommand { get; init; }
}

public sealed class AlarmsViewModel : ReactiveObject, IDisposable
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AlarmService                    _service;
    private readonly AlarmSoundService               _sounds;

    // ── Muting this machine ───────────────────────────────────────────────────

    private readonly AlarmMuteState _mute;

    /// <summary>
    /// ⚠️ Reads through the shared state rather than keeping a copy, so this button and the
    /// beacon's right-click menu can never disagree about whether the machine is quiet.
    /// </summary>
    public bool   AlarmsMuted    => _mute.Muted;
    public string AlarmsMuteText => _mute.ToggleText;

    public void ToggleMute() => _mute.Toggle();

    public AlarmsViewModel(
        IDbContextFactory<AppDbContext> dbFactory,
        AlarmService                    service,
        AlarmSoundService               sounds,
        AlarmMuteState                  mute)
    {
        _mute = mute;
        mute.Changed += OnMuteChanged;

        _dbFactory = dbFactory;
        _service   = service;
        _sounds    = sounds;

        Conditions = service.Registry.All.Select(c => new AlarmConditionChoice(c)).ToList();
        foreach (var s in sounds.List()) SoundCatalog.Add(s);

        NewCommand    = ReactiveCommand.Create(NewAlarm);
        SaveCommand   = ReactiveCommand.CreateFromTask(SaveAsync);
        DeleteCommand = ReactiveCommand.CreateFromTask(DeleteAsync);
        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        TestFireCommand = ReactiveCommand.CreateFromTask(TestFireAsync);

        // A firing while the tool is open should show up without the user hunting for Refresh.
        service.Fired += OnFired;

        this.WhenAnyValue(x => x.SelectedAlarm)
            .Where(a => a is not null)
            .Subscribe(a => _ = LoadEditorAsync(a!.Id));

        this.WhenAnyValue(x => x.SelectedCondition)
            .Subscribe(choice =>
            {
                RebuildFields();

                // A new alarm starts on the check's own interval, unless "Check every" was
                // already changed by hand. An alarm being edited keeps what it was saved with.
                var dflt = choice?.Condition.DefaultPollSeconds ?? GeneralPollSeconds;
                if (EditingId == 0 && PollSeconds == _pollDefault) PollSeconds = dflt;
                _pollDefault = dflt;
            });
    }

    private const int GeneralPollSeconds = 60;

    /// <summary>The interval the selected check suggested, to tell an untouched box from one set by hand.</summary>
    private int _pollDefault = GeneralPollSeconds;

    /// <summary>
    /// One editor section per stage of the selected check, each holding the stage's field and
    /// its own action list. Empty to begin with, whatever the check: what runs at each stage is
    /// the user's to say. An ordinary check has no stages and uses the flat list instead.
    /// </summary>
    private void RebuildStages()
    {
        Stages.Clear();
        var count = Condition?.Stages ?? 0;
        for (var i = 1; i <= count; i++)
            Stages.Add(new AlarmStageVm(i, Fields.FirstOrDefault(f => f.StageNumber == i), NewStageActionVm));
        this.RaisePropertyChanged(nameof(IsStaged));
    }

    public ObservableCollection<AlarmStageVm> Stages { get; } = [];

    /// <summary>True while the selected check fires in stages; the view swaps the action lists.</summary>
    public bool IsStaged => (Condition?.Stages ?? 0) > 0;

    /// <summary>Every action on the editor, flat or under a stage — for previews and tests.</summary>
    private IEnumerable<AlarmActionVm> AllActions =>
        IsStaged ? Stages.SelectMany(s => s.Actions) : Actions;

    private void OnFired() => Dispatcher.UIThread.Post(() => _ = LoadAsync());

    private void OnMuteChanged()
    {
        this.RaisePropertyChanged(nameof(AlarmsMuted));
        this.RaisePropertyChanged(nameof(AlarmsMuteText));
    }

    /// <summary>A copy of the tool closed: it stops following the alarms and the mute.</summary>
    public void Dispose()
    {
        _mute.Changed  -= OnMuteChanged;
        _service.Fired -= OnFired;
    }

    public IReadOnlyList<AlarmConditionChoice> Conditions { get; }

    public ObservableCollection<AlarmRowVm>    Alarms  { get; } = [];
    public ObservableCollection<AlarmEventVm>  History { get; } = [];
    public ObservableCollection<AlarmAlertVm>  Alerts  { get; } = [];
    public ObservableCollection<AlarmFieldVm>  Fields  { get; } = [];
    public ObservableCollection<AlarmActionVm> Actions { get; } = [];

    /// <summary>Shared by every sound picker, so an imported file appears in all of them at once.</summary>
    public ObservableCollection<AlarmSound> SoundCatalog { get; } = [];

    /// <summary>
    /// Opens a file picker and returns the chosen path. Set by the view, which is the only
    /// thing with a TopLevel to hang a dialog off.
    /// </summary>
    public Func<Task<string?>>? PickSoundFileCallback { get; set; }

    private AlarmActionVm NewActionVm(AlarmActionKind kind, JsonElement cfg) =>
        new(_sounds, SoundCatalog,
            () => PickSoundFileCallback?.Invoke() ?? Task.FromResult<string?>(null),
            kind, cfg)
        { StageCount = Condition?.Stages ?? 0, OnRemove = a => Actions.Remove(a), OnPlayed = AudioChanged };

    /// <summary>A new action for a stage's list — a sound, like the flat list's default, to be changed.</summary>
    private AlarmActionVm NewStageActionVm(int stage)
    {
        var a = NewActionVm(AlarmActionKind.Sound, default);
        a.Stage = stage;
        return a;
    }

    /// <summary>
    /// The After Firing choices. ⚠️ The ComboBox used to show the enum's own names ("OneShot");
    /// the enum is still what is saved, and only the words are looked up.
    /// </summary>
    public IReadOnlyList<Choice<AlarmRepeat>> RepeatModes { get; } =
    [
        new(AlarmRepeat.Continuous, AlarmsText.RepeatContinuous),
        new(AlarmRepeat.OneShot,    AlarmsText.RepeatOneShot),
    ];

    private AlarmRowVm? _selectedAlarm;
    public AlarmRowVm? SelectedAlarm
    {
        get => _selectedAlarm;
        set => this.RaiseAndSetIfChanged(ref _selectedAlarm, value);
    }

    /// <summary>Every alarm selected in the list — Ctrl and Shift add to it. What Export saves.</summary>
    private IReadOnlyList<long> _selectedIds = [];

    /// <summary>The list's selection, from the view: the ListBox's SelectedItems is not bindable as a list.</summary>
    public void SetSelection(IEnumerable<AlarmRowVm> rows)
    {
        _selectedIds = [.. rows.Select(r => r.Id).Distinct()];
        IsMultiSelect = _selectedIds.Count > 1;
        MultiSelectText = IsMultiSelect
            ? Plurals.Format(AlarmsText.ResourceManager, nameof(AlarmsText.AlarmsSelectedOther), _selectedIds.Count) : "";
    }

    private bool _isMultiSelect;
    /// <summary>More than one alarm selected: the editor and its buttons give way to a note, since
    /// they edit one alarm.</summary>
    public bool IsMultiSelect
    {
        get => _isMultiSelect;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isMultiSelect, value);
            this.RaisePropertyChanged(nameof(ShowEditor));
            this.RaisePropertyChanged(nameof(ShowPlaceholder));
        }
    }

    private string _multiSelectText = "";
    public string MultiSelectText { get => _multiSelectText; private set => this.RaiseAndSetIfChanged(ref _multiSelectText, value); }

    /// <summary>The editor and its action bar: an alarm being edited, and only one selected.</summary>
    public bool ShowEditor      => HasEditor && !IsMultiSelect;
    /// <summary>"Select an alarm, or create one."</summary>
    public bool ShowPlaceholder => !HasEditor && !IsMultiSelect;

    // ── Editor state ─────────────────────────────────────────────────────────
    private long _editingId;
    public long EditingId { get => _editingId; private set => this.RaiseAndSetIfChanged(ref _editingId, value); }

    private string _name = "";
    public string Name { get => _name; set => this.RaiseAndSetIfChanged(ref _name, value); }

    private bool _enabled = true;
    public bool Enabled { get => _enabled; set => this.RaiseAndSetIfChanged(ref _enabled, value); }

    /// <summary>The hours the alarm is on, "HH:mm" on this machine's clock; both blank = always.</summary>
    private string _activeFrom = "";
    public string ActiveFrom { get => _activeFrom; set => this.RaiseAndSetIfChanged(ref _activeFrom, value); }

    private string _activeThru = "";
    public string ActiveThru { get => _activeThru; set => this.RaiseAndSetIfChanged(ref _activeThru, value); }

    private AlarmConditionChoice? _selectedCondition;
    public AlarmConditionChoice? SelectedCondition
    {
        get => _selectedCondition;
        set => this.RaiseAndSetIfChanged(ref _selectedCondition, value);
    }

    /// <summary>The check itself, behind the choice.</summary>
    private IAlarmCondition? Condition => SelectedCondition?.Condition;

    /// <summary>The Check list's entry for a check, by its stored type.</summary>
    private AlarmConditionChoice? ChoiceFor(IAlarmCondition? condition)
        => Conditions.FirstOrDefault(c => c.Condition == condition);

    private AlarmRepeat _repeat = AlarmRepeat.Continuous;
    public Choice<AlarmRepeat> Repeat
    {
        get => RepeatModes.FirstOrDefault(o => o.Value == _repeat) ?? RepeatModes[0];
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            _repeat = value.Value;
            this.RaisePropertyChanged();
        }
    }

    private void SetRepeat(AlarmRepeat repeat)
    {
        _repeat = repeat;
        this.RaisePropertyChanged(nameof(Repeat));
    }

    private int _pollSeconds = 60;
    public int PollSeconds { get => _pollSeconds; set => this.RaiseAndSetIfChanged(ref _pollSeconds, value); }

    private int _cooldownSeconds;
    public int CooldownSeconds { get => _cooldownSeconds; set => this.RaiseAndSetIfChanged(ref _cooldownSeconds, value); }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    private bool _hasEditor;
    public bool HasEditor
    {
        get => _hasEditor;
        private set
        {
            this.RaiseAndSetIfChanged(ref _hasEditor, value);
            this.RaisePropertyChanged(nameof(ShowEditor));
            this.RaisePropertyChanged(nameof(ShowPlaceholder));
        }
    }

    private bool _hasAlerts;
    public bool HasAlerts { get => _hasAlerts; private set => this.RaiseAndSetIfChanged(ref _hasAlerts, value); }

    public AlarmService Service => _service;

    public ReactiveCommand<Unit, Unit> NewCommand      { get; }
    public ReactiveCommand<Unit, Unit> SaveCommand     { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand   { get; }
    public ReactiveCommand<Unit, Unit> RefreshCommand  { get; }
    public ReactiveCommand<Unit, Unit> TestFireCommand { get; }

    public ReactiveCommand<Unit, Unit> AddActionCommand => ReactiveCommand.Create(() =>
        Actions.Add(NewActionVm(AlarmActionKind.Sound, default)));

    // ── Loading ──────────────────────────────────────────────────────────────

    public async Task LoadAsync()
    {
        // SQLite has no real async I/O — awaiting it on the UI thread still blocks the UI.
        var (rows, events, alerts) = await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            var alarms = await db.Alarms.AsNoTracking().OrderBy(a => a.Name).ToListAsync();

            var evts = await db.AlarmEvents.AsNoTracking()
                .OrderByDescending(e => e.Id).Take(200).ToListAsync();

            var alts = await db.AlarmAlerts.AsNoTracking()
                .Where(a => !a.Dismissed)
                .OrderByDescending(a => a.Id).Take(200).ToListAsync();

            return (alarms, evts, alts);
        });

        var byId = rows.ToDictionary(a => a.Id);

        Alarms.Clear();
        foreach (var a in rows)
        {
            var cond = _service.Registry.Find(a.ConditionType);
            var desc = "—";
            try
            {
                if (cond is not null)
                    desc = cond.Describe(JsonElement.Parse(a.ConditionJson ?? "{}"));
            }
            catch { desc = a.ConditionType; }

            Alarms.Add(new AlarmRowVm
            {
                Id          = a.Id,
                Name        = a.Name,
                Condition   = desc,
                CreatedBy   = a.CreatedBy,
                Enabled     = a.Enabled,
                FireCount   = a.FireCount,
                LastFiredAt = a.LastFiredAt,
                Error       = a.LastError,
            });
        }

        History.Clear();
        foreach (var e in events)
            History.Add(new AlarmEventVm
            {
                FiredAt    = e.FiredAt,
                AlarmName  = byId.TryGetValue(e.AlarmId, out var al) ? al.Name : $"#{e.AlarmId}",
                Summary    = e.Summary,
                MatchCount = e.MatchCount,
            });

        Alerts.Clear();
        foreach (var a in alerts)
        {
            var id = a.Id;
            Alerts.Add(new AlarmAlertVm
            {
                Id        = id,
                Title     = a.Title,
                Body      = a.Body,
                CreatedAt = a.CreatedAt,
                DismissCommand = ReactiveCommand.CreateFromTask(() => DismissAlertAsync(id)),
            });
        }

        HasAlerts  = Alerts.Count > 0;
        StatusText = string.Format(AlarmsText.AlarmsStatus, Alarms.Count, Alerts.Count);
    }

    private async Task DismissAlertAsync(long id)
    {
        await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "AlarmAlerts" SET "Dismissed" = TRUE, "DismissedAt" = {0} WHERE "Id" = {1}""",
                DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "+00:00",
                id);
        });

        if (Alerts.FirstOrDefault(a => a.Id == id) is { } row) Alerts.Remove(row);
        HasAlerts  = Alerts.Count > 0;
        StatusText = string.Format(AlarmsText.AlarmsStatus, Alarms.Count, Alerts.Count);
    }

    // ── Editor ───────────────────────────────────────────────────────────────

    private void NewAlarm()
    {
        SelectedAlarm     = null;
        EditingId         = 0;
        Name              = AlarmsText.DefaultAlarmName;
        Enabled           = true;
        ActiveFrom        = "";
        ActiveThru        = "";
        SetRepeat(AlarmRepeat.Continuous);
        PollSeconds       = GeneralPollSeconds;
        _pollDefault      = GeneralPollSeconds;
        CooldownSeconds   = 0;
        SelectedCondition = Conditions.Count > 0 ? Conditions[0] : null;
        RebuildFields();

        Actions.Clear();
        if (!IsStaged) Actions.Add(NewActionVm(AlarmActionKind.Sound, default));
        HasEditor = true;
        UpdateDefaultTextPreview();
    }

    private async Task LoadEditorAsync(long id)
    {
        var (alarm, actions) = await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var a  = await db.Alarms.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            var ac = await db.AlarmActions.AsNoTracking()
                .Where(x => x.AlarmId == id).OrderBy(x => x.Ordinal).ToListAsync();
            return (a, ac);
        });

        if (alarm is null) return;

        EditingId       = alarm.Id;
        Name            = alarm.Name;
        Enabled         = alarm.Enabled;
        ActiveFrom      = alarm.ActiveFrom ?? "";
        ActiveThru      = alarm.ActiveThru ?? "";
        SetRepeat(alarm.Repeat);
        PollSeconds     = alarm.PollSeconds;
        CooldownSeconds = alarm.CooldownSeconds;

        // Setting this fires RebuildFields via the subscription, which clears any prior values;
        // the config is applied afterwards so it survives.
        SelectedCondition = ChoiceFor(_service.Registry.Find(alarm.ConditionType)) ?? (Conditions.Count > 0 ? Conditions[0] : null);
        RebuildFields();

        try { ApplyConfig(JsonElement.Parse(alarm.ConditionJson ?? "{}")); }
        catch { /* a malformed blob just leaves the fields empty */ }

        Actions.Clear();
        foreach (var a in actions)
        {
            JsonElement cfg;
            try { cfg = JsonElement.Parse(a.ConfigJson ?? "{}"); }
            catch { cfg = default; }
            var vm = NewActionVm(a.Kind, cfg);

            // Under a staged check an action lives in its stage's list; one saved without a
            // stage — made by the agent's tool, or before there were stages — goes to the first.
            if (IsStaged && Stages.Count > 0)
                (Stages.FirstOrDefault(s => s.Number == vm.Stage) ?? Stages[0]).Adopt(vm);
            else
                Actions.Add(vm);
        }

        HasEditor = true;
        UpdateDefaultTextPreview();
    }

    /// <summary>
    /// Turns the selected condition's JSON Schema into form fields. Keeps the editor generic:
    /// a condition added later gets a working UI from its schema alone.
    ///
    /// <para>⚠️ The schema is the agent's, in English. What a field SAYS — label, description,
    /// suffix, the words for each choice — comes from the condition's ScreenField and
    /// ScreenOption, in the interface language, falling back to the schema's English. What a
    /// field IS — its name, kind, choices and default — is the schema's, and is what gets saved.</para>
    /// </summary>
    private void RebuildFields()
    {
        Fields.Clear();
        if (Condition is not { } condition) return;

        JsonElement schema;
        try
        {
            schema = JsonSerializer.SerializeToElement(condition.ParameterSchema);
        }
        catch { return; }

        if (!schema.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
            return;

        var required = new HashSet<string>(StringComparer.Ordinal);
        if (schema.TryGetProperty("required", out var req) && req.ValueKind == JsonValueKind.Array)
            foreach (var r in req.EnumerateArray())
                if (r.GetString() is { } s) required.Add(s);

        // A "zone" property is not a field of its own — it belongs to the date-time it qualifies,
        // and is attached to that field below. Likewise a property a choice names as its "units".
        var declaresZone = props.EnumerateObject().Any(p => p.Name == "zone");
        var unitsOf = props.EnumerateObject()
            .Select(p => p.Value.TryGetProperty("units", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null)
            .Where(n => !string.IsNullOrEmpty(n))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var prop in props.EnumerateObject())
        {
            if (prop.Name == "zone" || unitsOf.Contains(prop.Name)) continue;

            var spec = prop.Value;
            var type = spec.TryGetProperty("type", out var t) ? t.GetString() ?? "string" : "string";
            var desc = spec.TryGetProperty("description", out var d) ? d.GetString() : null;

            string[]? options = null;
            if (spec.TryGetProperty("enum", out var en) && en.ValueKind == JsonValueKind.Array)
                options = en.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();

            var format = spec.TryGetProperty("format", out var f) ? f.GetString() : null;

            // "title" is JSON Schema's own word for a display name; "optional" and "suffix"
            // are this editor's: an integer marked optional is a threshold behind a checkbox.
            var title    = spec.TryGetProperty("title",    out var ti) ? ti.GetString() : null;
            var suffix   = spec.TryGetProperty("suffix",   out var su) ? su.GetString() : null;
            var optional = spec.TryGetProperty("optional", out var op) && op.ValueKind == JsonValueKind.True;
            var dflt     = spec.TryGetProperty("default",  out var df)
                ? df.ValueKind switch
                  {
                      JsonValueKind.String => df.GetString(),
                      JsonValueKind.Number => Shown(df),
                      _                    => df.GetRawText(),
                  }
                : null;
            var unitsName = spec.TryGetProperty("units", out var un) && un.ValueKind == JsonValueKind.String ? un.GetString() : null;

            // "show_if" is this editor's too: { "around": ["Systems"] } shows the field only while
            // that choice holds one of those values.
            var showIf = spec.TryGetProperty("show_if", out var si) && si.ValueKind == JsonValueKind.Object
                ? si.EnumerateObject().FirstOrDefault() : default;
            List<string>? showIfValues = showIf.Value.ValueKind switch
            {
                JsonValueKind.Array  => [.. showIf.Value.EnumerateArray().Select(x => x.GetString() ?? "")],
                JsonValueKind.String => [showIf.Value.GetString() ?? ""],
                _                    => null,
            };
            var unitsDflt = unitsName is not null && props.TryGetProperty(unitsName, out var us)
                         && us.TryGetProperty("default", out var ud) ? ud.GetRawText() : "";

            var kind = options is not null   ? "enum"
                     : type == "array"       ? "list"
                     : format == "date-time" ? "datetime"
                     : format == "item-name" ? "item"
                     : type == "boolean"     ? "boolean"
                     : type == "integer"     ? (optional ? "threshold" : "integer")
                     : type == "number"      ? "number"
                                             : "string";

            var screen = condition.ScreenField(prop.Name);
            var field = new AlarmFieldVm
            {
                Name        = prop.Name,
                Label       = screen?.Label ?? (string.IsNullOrWhiteSpace(title) ? Humanise(prop.Name) : title),
                Kind        = kind,
                Description = screen?.Description ?? desc,
                Required    = required.Contains(prop.Name),
                Options     = options,
                OptionChoices = options?
                    .Select(o => new Choice<string>(o, condition.ScreenOption(prop.Name, o) ?? o))
                    .ToList(),
                Suffix      = screen?.Suffix ?? suffix,
                Default     = dflt,
                UnitsName   = kind == "enum" ? unitsName : null,
                ShowIfField  = showIfValues is not null ? showIf.Name : null,
                ShowIfValues = showIfValues,
                BesideName   = spec.TryGetProperty("beside", out var bs) && bs.ValueKind == JsonValueKind.String ? bs.GetString() : null,
                Section      = spec.TryGetProperty("section", out var sc) && sc.ValueKind == JsonValueKind.String ? sc.GetString() : null,
            };
            if (field.HasUnits) field.UnitsText = unitsDflt;

            // A new alarm starts on the schema's defaults; an existing one has ApplyConfig
            // overwrite them — and untick a threshold the saved config does not carry.
            if (dflt is not null && kind is "integer" or "number" or "string" or "threshold" or "enum")
            {
                field.Text = dflt;
                if (kind == "threshold") field.Flag = true;
            }
            if (kind == "boolean" && string.Equals(dflt, "true", StringComparison.OrdinalIgnoreCase)) field.Flag = true;

            // A date-time field with nothing in it is more useful pointing at the near future
            // than at 01/01/0001 — the overwhelmingly common case is "remind me shortly".
            // Defaults to EVE time, matching the header clock and how in-game timers are set.
            if (kind == "datetime")
            {
                field.HasZone    = declaresZone;
                field.UseEveTime = true;
                var soon = DateTimeOffset.UtcNow.AddMinutes(5);
                field.Date = soon.Date;
                field.Time = soon.TimeOfDay;
            }

            if (kind == "item") (field.Populator, field.Resolver) = (SearchItemNamesAsync, ResolveItemAsync);

            // A list's type-ahead and its gatekeeper come from the format: the same source
            // that suggests a name says whether a typed one is real, and what it is in English.
            if (kind == "list")
            {
                (field.Populator, field.Resolver) = format switch
                {
                    "place-name"     => (SearchPlaceNamesAsync, ResolvePlaceAsync),
                    "system-name"    => (SearchSystemNamesAsync, ResolveSystemAsync),
                    "character-name" => (SearchCharacterNamesAsync, ResolveCharacterAsync),
                    "ship-name"  => (SearchShipNamesAsync,  ResolveShipAsync),
                    "item-name"  => (SearchItemNamesAsync,  ResolveItemAsync),
                    _            => ((Func<string?, CancellationToken, Task<IEnumerable<object>>>?)null,
                                     (Func<string, CancellationToken, Task<AlarmNameSuggestion?>>?)null),
                };
            }

            Fields.Add(field);
        }

        // Pairs on one row: the field named by "beside" takes this one to its right.
        foreach (var field in Fields.Where(f => f.BesideName is not null))
            if (Fields.FirstOrDefault(f => f.Name == field.BesideName && f.Partner is null) is { } host)
            {
                host.Partner   = field;
                field.IsBeside = true;
            }

        // Headings: above the first row of each section, in the order the schema lists the fields.
        string? section = null;
        foreach (var field in Fields.Where(f => !f.IsBeside && !f.IsStage))
        {
            if (field.Section is { Length: > 0 } s && s != section)
                field.SectionHeading = condition.ScreenSection(s) ?? Humanise(s);
            section = field.Section;
        }

        // A field shown only for some choices follows that choice as it changes — and as an
        // existing alarm's config sets it, since that goes through the same Text. A checkbox
        // has no Text: its choice is "true" or "false", from the tick.
        foreach (var field in Fields.Where(f => f.ShowIfField is not null))
        {
            if (Fields.FirstOrDefault(f => f.Name == field.ShowIfField) is not { } choice) continue;
            choice.WhenAnyValue(c => c.Text, c => c.Flag).Subscribe(v =>
            {
                var value = choice.IsBoolean ? (v.Item2 ? "true" : "false") : v.Item1;
                field.Applies = field.ShowIfValues!.Contains(value, StringComparer.OrdinalIgnoreCase);
            });
        }

        // ⚠️ Rebuilt here, with the fields, and not only when the condition changes: reopening
        // an alarm of the same condition does not change the condition, and the stage lists
        // kept what they had while the loaded actions were adopted on top — every save doubled
        // them. The explicit RebuildFields on every load and new-alarm path now clears both.
        RebuildStages();

        UpdateDefaultTextPreview();
    }

    /// <summary>
    /// Type-ahead over published item names. Exact matches first, then names starting with what
    /// was typed, then the rest — so "Sigil" leads with the Sigil rather than the Sigil Blueprint.
    /// Finds a name typed in English or as the list shows it; the one picked goes in as English.
    /// </summary>
    private async Task<IEnumerable<object>> SearchItemNamesAsync(string? text, CancellationToken ct)
    {
        var term = text?.Trim() ?? "";
        if (term.Length < 2) return [];

        return await Task.Run(async () =>
        {
            await SdeNames.EnsureLoadedAsync(ct);
            var shownIds = ShownMatches(SdeNameKind.Type, term);
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var hits = await db.SdeTypes.AsNoTracking()
                .Where(t => t.Published && (t.Name.Contains(term) || shownIds.Contains(t.TypeId)))
                .Select(t => new { t.TypeId, t.Name })
                .Take(200)
                .ToListAsync(ct);

            return Rank(hits.Select(t => new AlarmNameSuggestion(t.Name, SdeNames.Type(t.TypeId, t.Name))), term);
        }, ct);
    }

    /// <summary>The ids of one kind whose name in the interface language contains the term: the
    /// matches a search of the English column misses. Empty in English.</summary>
    private static List<int> ShownMatches(SdeNameKind kind, string term) =>
        [.. SdeNames.Find(kind, term).Select(id => (int)id)];

    /// <summary>A name with nothing to translate — a player structure, "Pod".</summary>
    private static AlarmNameSuggestion AsIs(string name) => new(name, name);

    /// <summary>Exact match, then names starting with the term, then the rest; short before long.
    /// Judged on the English and the shown name alike, so a name typed either way leads.</summary>
    private static List<object> Rank(IEnumerable<AlarmNameSuggestion> names, string term) =>
        names
            .DistinctBy(n => n.English, StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => Math.Min(Closeness(n.English, term), Closeness(n.Shown, term)))
            .ThenBy(n => n.Shown.Length)
            .ThenBy(n => n.Shown, StringComparer.CurrentCulture)
            .Take(50)
            .Cast<object>()
            .ToList();

    private static int Closeness(string name, string term) =>
        string.Equals(name, term, StringComparison.OrdinalIgnoreCase) ? 0
        : name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 1 : 2;

    // The lookups below run in the database. EF Core translates only the parameterless ToUpper and
    // ToLower (to SQL UPPER and LOWER); a culture overload or a StringComparison would not
    // translate, so the typed text is folded the same way, invariantly, before it goes in.
#pragma warning disable CA1311, CA1862
    /// <summary>
    /// A typed item name as the alarm stores it and as the screen shows it: by its English, or by
    /// its name in the interface language or another of the game client's — "三钛合金" is stored
    /// as "Tritanium". Null for a name that names no item.
    /// </summary>
    private Task<AlarmNameSuggestion?> ResolveItemAsync(string name, CancellationToken ct) => Task.Run(async () =>
    {
        var text = name.Trim();
        var u    = text.ToUpperInvariant();
        await SdeNames.EnsureLoadedAsync(ct);
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var type = await db.SdeTypes.AsNoTracking()
            .Where(t => t.Name.ToUpper() == u).OrderBy(t => t.TypeId)
            .Select(t => new { t.TypeId, t.Name }).FirstOrDefaultAsync(ct);
        if (type is null)
        {
            var ids = await OtherLanguageIdsAsync(db, text, SdeNameKind.Type, ct);
            type = await db.SdeTypes.AsNoTracking()
                .Where(t => ids.Contains(t.TypeId)).OrderBy(t => t.TypeId)
                .Select(t => new { t.TypeId, t.Name }).FirstOrDefaultAsync(ct);
        }
        return type is null ? null : new AlarmNameSuggestion(type.Name, SdeNames.Type(type.TypeId, type.Name));
    }, ct);

    /// <summary>The ids of one kind that a name names in a language other than English: the
    /// interface language's in memory, ignoring case in any script, and the client's other
    /// languages from the SDE's names.</summary>
    private static async Task<List<int>> OtherLanguageIdsAsync(AppDbContext db, string name, SdeNameKind kind, CancellationToken ct)
    {
        var ids = SdeNames.Named(kind, name).ToHashSet();
        ids.UnionWith((await OtherLanguageNames.IdsAsync(db, [name], ct, kind))[kind]);
        return [.. ids.Select(id => (int)id)];
    }

    /// <summary>
    /// Places an undock can be from: regions and systems from the SDE, NPC stations from the
    /// SDE, player structures from every table that names one. Lower-cased on both sides
    /// because a server's LIKE is case-sensitive and SQLite's is not. Regions, systems and NPC
    /// stations are also found and listed in the interface language; the one picked goes in as
    /// English.
    /// </summary>
    private async Task<IEnumerable<object>> SearchPlaceNamesAsync(string? text, CancellationToken ct)
    {
        var term = text?.Trim() ?? "";
        if (term.Length < 2) return [];
        var lower = term.ToLowerInvariant();

        return await Task.Run(async () =>
        {
            await SdeNames.EnsureLoadedAsync(ct);
            var regionIds  = ShownMatches(SdeNameKind.Region, term);
            var systemIds  = ShownMatches(SdeNameKind.SolarSystem, term);
            var stationIds = ShownMatches(SdeNameKind.Station, term);
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var hits = new List<AlarmNameSuggestion>();
            hits.AddRange((await db.SdeRegions.AsNoTracking()
                    .Where(r => r.Name.ToLower().Contains(lower) || regionIds.Contains(r.RegionId))
                    .Select(r => new { r.RegionId, r.Name }).Take(20).ToListAsync(ct))
                .Select(r => new AlarmNameSuggestion(r.Name, SdeNames.Region(r.RegionId, r.Name))));
            // Systems carry their region, shown beside them as every system picker shows it.
            hits.AddRange((await db.SdeSolarSystems.AsNoTracking()
                    .Where(s => s.Name.ToLower().Contains(lower) || systemIds.Contains(s.SolarSystemId))
                    .Take(50)
                    .Join(db.SdeRegions.AsNoTracking(), s => s.RegionId, r => r.RegionId,
                          (s, r) => new { s.SolarSystemId, s.Name, s.RegionId, Region = r.Name })
                    .ToListAsync(ct))
                .Select(s => new AlarmNameSuggestion(s.Name, SdeNames.SolarSystem(s.SolarSystemId, s.Name),
                                                     SdeNames.Region(s.RegionId, s.Region))));
            hits.AddRange((await db.Structures.AsNoTracking()
                .Where(s => s.Name.ToLower().Contains(lower)).Select(s => s.Name).Take(50).ToListAsync(ct)).Select(AsIs));
            hits.AddRange((await db.EsiStructureNames.AsNoTracking()
                .Where(s => s.Name.ToLower().Contains(lower)).Select(s => s.Name).Take(50).ToListAsync(ct)).Select(AsIs));
            hits.AddRange((await db.EsiCorpStructures.AsNoTracking()
                .Where(s => s.Name.ToLower().Contains(lower)).Select(s => s.Name).Take(50).ToListAsync(ct)).Select(AsIs));
            hits.AddRange((await db.SdeStations.AsNoTracking()
                    .Where(s => s.Name.ToLower().Contains(lower) || stationIds.Contains(s.StationId))
                    .Select(s => new { s.StationId, s.Name }).Take(50).ToListAsync(ct))
                .Select(s => new AlarmNameSuggestion(s.Name, SdeNames.Station(s.StationId, s.Name))));
            return Rank(hits, term);
        }, ct);
    }

    /// <summary>
    /// A typed place as the alarm stores it and as the screen shows it: a region, system or NPC
    /// station by its English or by its name in the interface language or another of the game
    /// client's, or a player structure by the name its owner gave it. Null for a name that names
    /// no place.
    /// </summary>
    private Task<AlarmNameSuggestion?> ResolvePlaceAsync(string name, CancellationToken ct) => Task.Run(async () =>
    {
        var text = name.Trim();
        var u    = text.ToUpperInvariant();
        await SdeNames.EnsureLoadedAsync(ct);
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        if (await db.SdeRegions.AsNoTracking().Where(r => r.Name.ToUpper() == u)
                .Select(r => new { r.RegionId, r.Name }).FirstOrDefaultAsync(ct) is { } region)
            return new AlarmNameSuggestion(region.Name, SdeNames.Region(region.RegionId, region.Name));
        if (await db.SdeSolarSystems.AsNoTracking().Where(s => s.Name.ToUpper() == u)
                .Select(s => new { s.SolarSystemId, s.Name }).FirstOrDefaultAsync(ct) is { } system)
            return new AlarmNameSuggestion(system.Name, SdeNames.SolarSystem(system.SolarSystemId, system.Name));
        if (await db.SdeStations.AsNoTracking().Where(s => s.Name.ToUpper() == u)
                .Select(s => new { s.StationId, s.Name }).FirstOrDefaultAsync(ct) is { } station)
            return new AlarmNameSuggestion(station.Name, SdeNames.Station(station.StationId, station.Name));

        var structure = await db.Structures.AsNoTracking().Where(s => s.Name.ToUpper() == u).Select(s => s.Name).FirstOrDefaultAsync(ct)
                     ?? await db.EsiStructureNames.AsNoTracking().Where(s => s.Name.ToUpper() == u).Select(s => s.Name).FirstOrDefaultAsync(ct)
                     ?? await db.EsiCorpStructures.AsNoTracking().Where(s => s.Name.ToUpper() == u).Select(s => s.Name).FirstOrDefaultAsync(ct);
        if (structure is not null) return AsIs(structure);

        var regionIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.Region, ct);
        if (await db.SdeRegions.AsNoTracking().Where(r => regionIds.Contains(r.RegionId))
                .Select(r => new { r.RegionId, r.Name }).FirstOrDefaultAsync(ct) is { } otherRegion)
            return new AlarmNameSuggestion(otherRegion.Name, SdeNames.Region(otherRegion.RegionId, otherRegion.Name));
        var systemIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.SolarSystem, ct);
        if (await db.SdeSolarSystems.AsNoTracking().Where(s => systemIds.Contains(s.SolarSystemId))
                .Select(s => new { s.SolarSystemId, s.Name }).FirstOrDefaultAsync(ct) is { } otherSystem)
            return new AlarmNameSuggestion(otherSystem.Name, SdeNames.SolarSystem(otherSystem.SolarSystemId, otherSystem.Name));
        var stationIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.Station, ct);
        if (await db.SdeStations.AsNoTracking().Where(s => stationIds.Contains(s.StationId))
                .Select(s => new { s.StationId, s.Name }).FirstOrDefaultAsync(ct) is { } otherStation)
            return new AlarmNameSuggestion(otherStation.Name, SdeNames.Station(otherStation.StationId, otherStation.Name));
        return null;
    }, ct);

    /// <summary>
    /// Solar systems only, from the SDE, each with its region beside it as every system picker
    /// shows it. Found and listed in the interface language too; the one picked goes in as
    /// English.
    /// </summary>
    private async Task<IEnumerable<object>> SearchSystemNamesAsync(string? text, CancellationToken ct)
    {
        var term = text?.Trim() ?? "";
        if (term.Length < 2) return [];
        var lower = term.ToLowerInvariant();

        return await Task.Run(async () =>
        {
            await SdeNames.EnsureLoadedAsync(ct);
            var systemIds = ShownMatches(SdeNameKind.SolarSystem, term);
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var hits = (await db.SdeSolarSystems.AsNoTracking()
                    .Where(s => s.Name.ToLower().Contains(lower) || systemIds.Contains(s.SolarSystemId))
                    .Take(100)
                    .Join(db.SdeRegions.AsNoTracking(), s => s.RegionId, r => r.RegionId,
                          (s, r) => new { s.SolarSystemId, s.Name, s.RegionId, Region = r.Name })
                    .ToListAsync(ct))
                .Select(s => new AlarmNameSuggestion(s.Name, SdeNames.SolarSystem(s.SolarSystemId, s.Name),
                                                     SdeNames.Region(s.RegionId, s.Region)));
            return Rank(hits, term);
        }, ct);
    }

    /// <summary>A typed system as the alarm stores it and as the screen shows it: by its English,
    /// or its name in the interface language or another of the game client's. Null for a name
    /// that names no system.</summary>
    private Task<AlarmNameSuggestion?> ResolveSystemAsync(string name, CancellationToken ct) => Task.Run(async () =>
    {
        var text = name.Trim();
        var u    = text.ToUpperInvariant();
        await SdeNames.EnsureLoadedAsync(ct);
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var system = await db.SdeSolarSystems.AsNoTracking().Where(s => s.Name.ToUpper() == u)
            .Select(s => new { s.SolarSystemId, s.Name }).FirstOrDefaultAsync(ct);
        if (system is null)
        {
            var ids = await OtherLanguageIdsAsync(db, text, SdeNameKind.SolarSystem, ct);
            system = await db.SdeSolarSystems.AsNoTracking().Where(s => ids.Contains(s.SolarSystemId))
                .Select(s => new { s.SolarSystemId, s.Name }).FirstOrDefaultAsync(ct);
        }
        return system is null ? null : new AlarmNameSuggestion(system.Name, SdeNames.SolarSystem(system.SolarSystemId, system.Name));
    }, ct);

    /// <summary>The capsuleer's own characters: the ones an alarm can watch around. A name is
    /// a name in every language.</summary>
    private async Task<IEnumerable<object>> SearchCharacterNamesAsync(string? text, CancellationToken ct)
    {
        var term = text?.Trim() ?? "";
        if (term.Length < 2) return [];
        var lower = term.ToLowerInvariant();

        return await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var names = await db.Characters.AsNoTracking()
                .Where(c => c.Name.ToLower().Contains(lower)).Select(c => c.Name).Take(50).ToListAsync(ct);
            return Rank(names.Select(AsIs), term);
        }, ct);
    }

    /// <summary>One of the capsuleer's characters by name, as they spell it. Null for anyone
    /// else: an alarm can only watch where its own characters are.</summary>
    private Task<AlarmNameSuggestion?> ResolveCharacterAsync(string name, CancellationToken ct) => Task.Run(async () =>
    {
        var u = name.Trim().ToUpperInvariant();
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var found = await db.Characters.AsNoTracking().Where(c => c.Name.ToUpper() == u)
            .Select(c => c.Name).FirstOrDefaultAsync(ct);
        return found is null ? null : AsIs(found);
    }, ct);

    /// <summary>
    /// Hulls and ship classes: every published type in the Ship category and every group in it
    /// ("Cruiser", "Titan"), plus "Pod", which is what everyone calls the Capsule group. Also
    /// found and listed in the interface language; the one picked goes in as English.
    /// </summary>
    private async Task<IEnumerable<object>> SearchShipNamesAsync(string? text, CancellationToken ct)
    {
        var term = text?.Trim() ?? "";
        if (term.Length < 2) return [];
        var lower = term.ToLowerInvariant();

        return await Task.Run(async () =>
        {
            await SdeNames.EnsureLoadedAsync(ct);
            var groupIds = ShownMatches(SdeNameKind.Group, term);
            var typeIds  = ShownMatches(SdeNameKind.Type, term);
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var hits = new List<AlarmNameSuggestion>();
            if ("pod".StartsWith(lower, StringComparison.Ordinal)) hits.Add(AsIs("Pod"));
            hits.AddRange((await db.SdeGroups.AsNoTracking()
                    .Where(g => g.CategoryId == ShipCategoryId && g.Published
                             && (g.Name.ToLower().Contains(lower) || groupIds.Contains(g.GroupId)))
                    .Select(g => new { g.GroupId, g.Name }).Take(30).ToListAsync(ct))
                .Select(g => new AlarmNameSuggestion(g.Name, SdeNames.Group(g.GroupId, g.Name))));
            hits.AddRange((await (from t in db.SdeTypes.AsNoTracking()
                                  join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                                  where g.CategoryId == ShipCategoryId && t.Published
                                        && (t.Name.ToLower().Contains(lower) || typeIds.Contains(t.TypeId))
                                  select new { t.TypeId, t.Name }).Take(100).ToListAsync(ct))
                .Select(t => new AlarmNameSuggestion(t.Name, SdeNames.Type(t.TypeId, t.Name))));
            return Rank(hits, term);
        }, ct);
    }

    private const int ShipCategoryId = 6;

    /// <summary>
    /// A typed ship name as the alarm stores it and as the screen shows it: a ship class or a hull
    /// by its English or by its name in the interface language or another of the game client's,
    /// or "Pod". Null for a name that names no ship.
    /// </summary>
    private Task<AlarmNameSuggestion?> ResolveShipAsync(string name, CancellationToken ct) => Task.Run(async () =>
    {
        var text = name.Trim();
        if (string.Equals(text, "pod", StringComparison.OrdinalIgnoreCase)) return AsIs("Pod");
        var u = text.ToUpperInvariant();
        await SdeNames.EnsureLoadedAsync(ct);
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        async Task<AlarmNameSuggestion?> ClassAsync(Expression<Func<SdeGroup, bool>> named) =>
            await db.SdeGroups.AsNoTracking().Where(g => g.CategoryId == ShipCategoryId).Where(named)
                .Select(g => new { g.GroupId, g.Name }).FirstOrDefaultAsync(ct) is { } shipClass
                ? new AlarmNameSuggestion(shipClass.Name, SdeNames.Group(shipClass.GroupId, shipClass.Name)) : null;
        async Task<AlarmNameSuggestion?> HullAsync(Expression<Func<SdeType, bool>> named) =>
            await (from t in db.SdeTypes.AsNoTracking().Where(named)
                   join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                   where g.CategoryId == ShipCategoryId
                   orderby t.TypeId
                   select new { t.TypeId, t.Name }).FirstOrDefaultAsync(ct) is { } hull
                ? new AlarmNameSuggestion(hull.Name, SdeNames.Type(hull.TypeId, hull.Name)) : null;

        if (await ClassAsync(g => g.Name.ToUpper() == u) is { } englishClass) return englishClass;
        if (await HullAsync(t => t.Name.ToUpper() == u) is { } englishHull) return englishHull;
        var classIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.Group, ct);
        if (classIds.Count > 0 && await ClassAsync(g => classIds.Contains(g.GroupId)) is { } otherClass) return otherClass;
        var hullIds = await OtherLanguageIdsAsync(db, text, SdeNameKind.Type, ct);
        return hullIds.Count > 0 ? await HullAsync(t => hullIds.Contains(t.TypeId)) : null;
    }, ct);
#pragma warning restore CA1311, CA1862

    /// <summary>Shows what the default alert wording would look like for the chosen check.</summary>
    private void UpdateDefaultTextPreview()
    {
        string preview;
        try
        {
            var sample = new[] { new AlarmMatch("preview", AlarmsText.PreviewSampleDetail) };
            var cfg    = JsonElement.Parse(BuildConfigJson());
            var (title, _) = Condition?.DefaultText(
                string.IsNullOrWhiteSpace(Name) ? AlarmsText.ThisAlarm : Name, cfg, sample)
                ?? ("", "");

            preview = string.IsNullOrWhiteSpace(title)
                ? AlarmsText.DefaultWordingFromCheck
                : string.Format(AlarmsText.DefaultWordingExample, title);
        }
        catch { preview = AlarmsText.DefaultWordingFromCheck; }

        foreach (var a in AllActions) a.DefaultTextPreview = preview;
    }

    private void ApplyConfig(JsonElement config)
    {
        if (config.ValueKind != JsonValueKind.Object) return;

        // A threshold absent from a saved config was unticked, whatever its default says.
        foreach (var field in Fields.Where(f => f.IsThreshold)) field.Flag = false;

        foreach (var field in Fields)
        {
            if (!config.TryGetProperty(field.Name, out var v)) continue;

            switch (field.Kind)
            {
                case "boolean":
                    field.Flag = v.ValueKind == JsonValueKind.True;
                    break;

                case "list":
                    field.Items.Clear();
                    // The editor writes an array; a hand-written config may have a comma list.
                    var entries = v.ValueKind == JsonValueKind.Array
                        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "")
                        : v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Split(',') : [];
                    foreach (var entry in entries.Select(e => e.Trim()).Where(e => e.Length > 0))
                        field.Items.Add(new AlarmNameSuggestion(entry, entry));
                    _ = ShowNamesAsync(field);
                    break;

                case "threshold":
                    field.Text = v.ValueKind == JsonValueKind.Number
                        ? Shown(v)
                        : v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    field.Flag = field.Text.Length > 0;
                    break;

                case "enum":
                    // Matched to an option regardless of case, so the box shows a selection.
                    var stored = v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText();
                    field.Text = field.Options?.FirstOrDefault(o => string.Equals(o, stored, StringComparison.OrdinalIgnoreCase)) ?? stored;
                    if (field.UnitsName is { } unitsName && config.TryGetProperty(unitsName, out var u))
                        field.UnitsText = u.ValueKind == JsonValueKind.Number ? u.GetRawText()
                                        : u.ValueKind == JsonValueKind.String ? u.GetString() ?? "" : "";
                    break;

                case "integer":
                case "number":
                    field.Text = v.ValueKind == JsonValueKind.Number
                        ? Shown(v)
                        : v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    break;

                case "datetime":
                    if (v.ValueKind == JsonValueKind.String
                        && DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture,
                               DateTimeStyles.AssumeLocal, out var dto))
                    {
                        // Prefer the recorded zone; fall back to reading it off the stored
                        // offset, which keeps alarms saved before the toggle existed correct.
                        var useEve = config.TryGetProperty("zone", out var z)
                                  && z.ValueKind == JsonValueKind.String
                            ? !string.Equals(z.GetString(), "local", StringComparison.OrdinalIgnoreCase)
                            : dto.Offset == TimeSpan.Zero;

                        field.UseEveTime = useEve;
                        var shown = useEve ? dto.ToUniversalTime() : dto.ToLocalTime();
                        field.Date = shown.Date;
                        field.Time = shown.TimeOfDay;
                    }
                    break;

                default:
                    field.Text = v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText();
                    if (field.IsItem) _ = ShowItemNameAsync(field);
                    break;
            }
        }
    }

    /// <summary>A list's names as the screen shows them: loaded as the English the alarm stores,
    /// then each put in the interface language once the lookup answers. What is stored does not
    /// change.</summary>
    private static async Task ShowNamesAsync(AlarmFieldVm field)
    {
        if (field.Resolver is null) return;
        foreach (var item in field.Items.ToList())
        {
            if (await field.Resolver(item.English, CancellationToken.None) is not { IsTranslated: true } found) continue;
            var at = field.Items.IndexOf(item);
            if (at >= 0) field.Items[at] = item with { Shown = found.Shown };
        }
    }

    /// <summary>An item box's name in the interface language, as it opens: the save reads either
    /// back as the English.</summary>
    private static async Task ShowItemNameAsync(AlarmFieldVm field)
    {
        var stored = field.Text;
        if (field.Resolver is null || string.IsNullOrWhiteSpace(stored)) return;
        if (await field.Resolver(stored, CancellationToken.None) is { IsTranslated: true } found && field.Text == stored)
            field.Text = found.Shown;
    }

    /// <summary>A stored number as its field shows it: in the interface's number format, which is
    /// how <see cref="NumberText"/> reads the field back. Left as JSON writes it, 0.125 would come
    /// back from a German field as 125, "." grouping thousands there.</summary>
    private static string Shown(JsonElement number) =>
        number.TryGetInt64(out var whole) ? whole.ToString(CultureInfo.CurrentCulture)
      : number.TryGetDouble(out var d)    ? d.ToString(CultureInfo.CurrentCulture)
      : number.GetRawText();

    /// <param name="names">The English of the item boxes, by field, when the save has looked them
    /// up; a box otherwise goes in as it reads.</param>
    private string BuildConfigJson(IReadOnlyDictionary<string, string>? names = null)
    {
        var o = new JsonObject();
        foreach (var field in Fields)
        {
            switch (field.Kind)
            {
                case "boolean":
                    o[field.Name] = field.Flag;
                    break;

                case "list":
                    if (field.Items.Count > 0)
                        o[field.Name] = new JsonArray(field.Items.Select(i => (JsonNode?)i.English).ToArray());
                    break;

                // Present only when armed: an unticked threshold is no threshold.
                case "threshold":
                    if (field.Flag && NumberText.TryParse(field.Text, out long th)) o[field.Name] = th;
                    break;

                // long, not int: an ISK price runs well past 2.1 billion, and int.TryParse
                // would simply fail and drop the field, leaving an alarm that matches nothing.
                case "integer":
                    if (NumberText.TryParse(field.Text, out long i)) o[field.Name] = i;
                    break;

                case "number":
                    // As typed in the interface's format — "1,5" is one and a half in French.
                    if (NumberText.TryParse(field.Text, out double d))
                        o[field.Name] = d;
                    break;

                case "datetime":
                    if (field.Date is { } date)
                    {
                        // The offset is always written out explicitly, so the stored instant is
                        // unambiguous whatever the machine's timezone does later. The zone is
                        // recorded alongside only so the editor reopens on the clock it was set on.
                        var offset = field.UseEveTime
                            ? TimeSpan.Zero
                            : TimeZoneInfo.Local.GetUtcOffset(date.DateTime);

                        var instant = new DateTimeOffset(
                            date.Year, date.Month, date.Day,
                            field.Time.Hours, field.Time.Minutes, field.Time.Seconds, offset);

                        o[field.Name] = instant.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
                        if (field.HasZone) o["zone"] = field.UseEveTime ? "eve" : "local";
                    }
                    break;

                default:
                    var text = names?.GetValueOrDefault(field.Name) ?? field.Text;
                    if (!string.IsNullOrWhiteSpace(text)) o[field.Name] = text;
                    // The number travels whatever the choice, so it is still there when the
                    // choice comes back; the check ignores it under "Any".
                    if (field.UnitsName is { } unitsName && NumberText.TryParse(field.UnitsText, out long units))
                        o[unitsName] = units;
                    break;
            }
        }
        return o.ToJsonString();
    }

    private async Task SaveAsync()
    {
        if (Condition is null) { StatusText = AlarmsText.ErrPickCondition; return; }
        if (string.IsNullOrWhiteSpace(Name)) { StatusText = AlarmsText.ErrAlarmName; return; }

        // An item name that does not resolve makes an alarm that can never match, and says so
        // nowhere. Refuse the save instead, while the field is still in front of the user. One
        // typed in the interface language, or another of the game client's, is saved as its English.
        var itemNames = new Dictionary<string, string>();
        foreach (var field in Fields.Where(f => f.IsItem && !string.IsNullOrWhiteSpace(f.Text)))
        {
            var typed = field.Text.Trim();
            if (await ResolveItemAsync(typed, CancellationToken.None) is not { } item)
            {
                StatusText = string.Format(AlarmsText.NotAnItem, typed);
                return;
            }
            itemNames[field.Name] = item.English;
        }

        // Only the first empty list is named; the user fills it and saves again.
        if (Fields.FirstOrDefault(f => f.IsList && f.Required && f.Items.Count == 0) is { } emptyList)
        {
            StatusText = string.Format(AlarmsText.ErrAddListEntry, emptyList.Label);
            return;
        }

        // A window half-typed is a window nobody meant: refuse rather than guess. One whole
        // sentence per box, not "Active {from|thru}".
        foreach (var (complaint, text) in new[]
                 {
                     (AlarmsText.ErrActiveFrom, ActiveFrom),
                     (AlarmsText.ErrActiveThru, ActiveThru),
                 })
            if (!string.IsNullOrWhiteSpace(text) && Alarm.ParseClock(text) is null)
            {
                StatusText = complaint;
                return;
            }

        var conditionType = Condition.TypeKey;
        var conditionJson = BuildConfigJson(itemNames);
        var repeat        = _repeat;
        var actionRows    = AllActions.Select((a, i) => (a.Kind, Json: a.ToConfigJson(), Ordinal: i)).ToList();

        var id = EditingId;
        var (savedId, wasNew) = await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            Alarm alarm;
            bool isNew = id == 0;
            if (isNew)
            {
                alarm = new Alarm { CreatedAt = DateTimeOffset.Now, CreatedBy = "user" };
                db.Alarms.Add(alarm);
            }
            else
            {
                alarm = await db.Alarms.FirstAsync(a => a.Id == id);
            }

            var conditionChanged = alarm.ConditionType != conditionType
                                || alarm.ConditionJson != conditionJson;

            alarm.Name            = Name.Trim();
            alarm.ActiveFrom      = Alarm.ParseClock(ActiveFrom) is { } f ? f.ToString(@"hh\:mm") : null;
            alarm.ActiveThru      = Alarm.ParseClock(ActiveThru) is { } t ? t.ToString(@"hh\:mm") : null;
            alarm.Enabled         = Enabled;
            alarm.ConditionType   = conditionType;
            alarm.ConditionJson   = conditionJson;
            alarm.Repeat          = repeat;
            // Two seconds is the service's own tick; anything lower would be a promise it cannot keep.
            alarm.PollSeconds     = Math.Max(2, PollSeconds);
            alarm.CooldownSeconds = Math.Max(0, CooldownSeconds);
            alarm.LastError       = null;

            // Changing what an alarm watches for makes its old seen-keys meaningless, so it
            // re-primes against the new condition instead of firing on the whole backlog.
            if (conditionChanged && !isNew)
            {
                alarm.Primed = false;
                await db.Database.ExecuteSqlRawAsync(
                    """DELETE FROM "AlarmSeenKeys" WHERE "AlarmId" = {0}""", id);
            }

            await db.SaveChangesAsync();

            await db.Database.ExecuteSqlRawAsync(
                """DELETE FROM "AlarmActions" WHERE "AlarmId" = {0}""", alarm.Id);

            foreach (var (kind, json, ordinal) in actionRows)
                db.AlarmActions.Add(new AlarmAction
                {
                    AlarmId    = alarm.Id,
                    Kind       = kind,
                    ConfigJson = json,
                    Ordinal    = ordinal,
                });

            await db.SaveChangesAsync();
            return (alarm.Id, isNew);
        });

        EditingId = savedId;

        // Prime here rather than letting the first tick do it, so an alarm saved moments before
        // it comes due still announces that occurrence instead of banking it as history.
        await _service.PrimeAsync(savedId);
        _service.Invalidate(savedId);

        await LoadAsync();
        SelectedAlarm = Alarms.FirstOrDefault(a => a.Id == savedId);
        StatusText    = wasNew ? AlarmsText.AlarmCreated : AlarmsText.AlarmSaved;
    }

    // ── Export / import ──────────────────────────────────────────────────────

    /// <summary>The selected alarms and their actions, as saved, to a JSON file — every alarm when
    /// none is selected.</summary>
    public async Task ExportAsync(Stream stream)
    {
        var ids = _selectedIds.ToList();
        var all = await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var query   = db.Alarms.AsNoTracking();
            if (ids.Count > 0) query = query.Where(a => ids.Contains(a.Id));
            var alarms  = await query.OrderBy(a => a.Name).ToListAsync();
            var actions = (await db.AlarmActions.AsNoTracking().ToListAsync()).ToLookup(a => a.AlarmId);
            return alarms.Select(a => (a, actions[a.Id].AsEnumerable())).ToList();
        });

        await AlarmTaskTransfer.WriteAlarmsAsync(stream, all);
        StatusText = string.Format(AlarmsText.StatusAlarmsExported, all.Count);
    }

    /// <summary>
    /// Adds the alarms in an export as new alarms, actions and all. Nothing already here is
    /// replaced; an alarm identical to one here (name, check and its settings) is skipped, and so
    /// is one whose check this version does not have.
    ///
    /// <para>Each is primed as it is saved, as one made here is, so it starts from now rather
    /// than firing on everything that already happened.</para>
    /// </summary>
    public async Task ImportAsync(Stream stream)
    {
        var entries = await AlarmTaskTransfer.ReadAlarmsAsync(stream);
        if (entries is null) { StatusText = AlarmsText.ErrNotAnAlarmsExport; return; }

        var known   = entries.Where(e => _service.Registry.Find(e.ConditionType) is not null).ToList();
        var unknown = entries.Count - known.Count;

        var newIds = await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var here = (await db.Alarms.AsNoTracking().ToListAsync())
                       .Select(a => (a.Name, a.ConditionType, a.ConditionJson)).ToHashSet();
            var ids = new List<long>();
            foreach (var e in known)
            {
                var conditionJson = AlarmTaskTransfer.Text(e.Condition);
                if (!here.Add((e.Name, e.ConditionType, conditionJson))) continue;

                var alarm = new Alarm
                {
                    Name            = e.Name,
                    Enabled         = e.Enabled,
                    ConditionType   = e.ConditionType,
                    ConditionJson   = conditionJson,
                    Repeat          = e.Repeat,
                    PollSeconds     = Math.Max(2, e.PollSeconds),
                    CooldownSeconds = Math.Max(0, e.CooldownSeconds),
                    ActiveFrom      = Alarm.ParseClock(e.ActiveFrom) is { } f ? f.ToString(@"hh\:mm") : null,
                    ActiveThru      = Alarm.ParseClock(e.ActiveThru) is { } t ? t.ToString(@"hh\:mm") : null,
                    CreatedAt       = DateTimeOffset.Now,
                    CreatedBy       = "user",
                };
                db.Alarms.Add(alarm);
                await db.SaveChangesAsync();

                var ordinal = 0;
                foreach (var a in e.Actions ?? [])
                    db.AlarmActions.Add(new AlarmAction
                    {
                        AlarmId = alarm.Id, Kind = a.Kind, ConfigJson = AlarmTaskTransfer.Text(a.Config), Ordinal = ordinal++,
                    });
                await db.SaveChangesAsync();
                ids.Add(alarm.Id);
            }
            return ids;
        });

        foreach (var id in newIds)
        {
            await _service.PrimeAsync(id);
            _service.Invalidate(id);
        }

        await LoadAsync();
        StatusText = string.Format(AlarmsText.StatusAlarmsImported, newIds.Count, known.Count - newIds.Count, unknown);
    }

    /// <summary>Everything an alarm owns, then the alarm itself; {0} is its id.</summary>
    private static readonly string[] DeleteAlarmSql =
    [
        """DELETE FROM "AlarmActions"  WHERE "AlarmId" = {0}""",
        """DELETE FROM "AlarmSeenKeys" WHERE "AlarmId" = {0}""",
        """DELETE FROM "AlarmEvents"   WHERE "AlarmId" = {0}""",
        """DELETE FROM "AlarmAlerts"   WHERE "AlarmId" = {0}""",
        """DELETE FROM "Alarms"        WHERE "Id"      = {0}""",
    ];

    private async Task DeleteAsync()
    {
        var id = EditingId;
        if (id == 0) return;

        await Task.Run(async () =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            foreach (var sql in DeleteAlarmSql)
                await db.Database.ExecuteSqlRawAsync(sql, id);
        });

        _service.Invalidate(id);
        HasEditor = false;
        EditingId = 0;
        await LoadAsync();
        StatusText = AlarmsText.AlarmDeleted;
    }

    /// <summary>
    /// Runs the saved alarm's actions once, without touching its condition or seen-keys — so
    /// the user can hear the chime and see the dialog without waiting for a real trigger.
    /// </summary>
    private async Task TestFireAsync()
    {
        foreach (var a in AllActions)
        {
            if (a.IsSound && a.Sound is { } s) await _sounds.PlayAsync(s.Key, a.Volume);
        }
        StatusText = AlarmsText.PlayedSounds;
        AudioChanged();
    }

    /// <summary>Shown beside the test button when this machine cannot play a sound, or the last one failed.</summary>
    public bool   AudioUnavailable     => !AlarmSoundService.IsAvailable
                                        || AlarmSoundService.LastError is not null;
    public string AudioUnavailableText => AlarmSoundService.IsAvailable
                                        ? AlarmSoundService.LastError ?? ""
                                        : AlarmSoundService.UnavailableReason;

    private void AudioChanged()
    {
        this.RaisePropertyChanged(nameof(AudioUnavailable));
        this.RaisePropertyChanged(nameof(AudioUnavailableText));
    }

    private static string Humanise(string name)
    {
        var words = name.Replace('_', ' ').Trim();
        return words.Length == 0 ? name : char.ToUpper(words[0]) + words[1..];
    }
}
