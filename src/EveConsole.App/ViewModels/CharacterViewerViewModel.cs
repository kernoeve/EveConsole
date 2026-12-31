using System.Collections.ObjectModel;
using System.Net.Http;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Media.Imaging;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;
using Avalonia.Media;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

// ── Display model types ───────────────────────────────────────────────────────

/// <summary>
/// One row on the Summary tab. Formatted text for display alongside the raw value each column
/// sorts on, because a grid that sorts "9.9B" above "10.1B" is worse than one showing raw digits.
/// </summary>
public sealed class CharacterSummaryRowVm(EveConsole.Services.CharacterSummaryRow r)
{
    public EveConsole.Services.CharacterSummaryRow Row => r;
    public string Portrait    => $"characters/{r.CharacterId}/portrait?size=64";
    public long   CharacterId => r.CharacterId;
    public string Name        => r.Name;
    public string CorpName    => r.CorpName;
    public string Alliance    => r.AllianceName;

    public bool   Online      => r.Online;
    public string OnlineText  => r.Online ? CharactersText.StatusOnline : CharactersText.StatusOffline;
    public IBrush OnlineColor => r.Online ? Palette.Good : Palette.TextDim;

    public string Location    => r.Location;
    public string Ship        => r.Ship;
    public string HomeStation => r.HomeStation;

    public double PodValueRaw => r.PodValue;
    public string PodValue    => IskText.Short(r.PodValue);

    public long   TotalSpRaw  => r.TotalSp;
    public string TotalSp     => r.TotalSp.ToString("N0");

    public decimal IskRaw     => r.Isk;
    public string  Isk_       => IskText.Short((double)r.Isk);

    public double AssetValueRaw => r.AssetValue;
    public string AssetValue    => IskText.Short(r.AssetValue);

    /// <summary>Sorted on time remaining, which is what "is this queue about to run dry" asks.
    /// An empty queue sorts as if it ended long ago, so it lands at the urgent end.</summary>
    public DateTimeOffset QueueEndsRaw => r.QueueEnds ?? DateTimeOffset.MinValue;
    public int    QueueLength => r.QueueLength;
    public string QueueText   => r.QueueLength == 0
        ? CharactersText.QueueEmptyShort
        : r.QueueEnds is { } end
            ? $"{r.QueueLength} · {Span(end - AppClock.UtcNow)}"
            : string.Format(CharactersText.QueuePausedShort, r.QueueLength);

    /// <summary>A queue that is full to the eye: how long its bar takes to empty.</summary>
    private static readonly TimeSpan FullQueue = TimeSpan.FromDays(30);
    /// <summary>What is left of the queue, 0 to 100; null for one that is empty or paused.</summary>
    public double? QueueLeft => r.QueueLength > 0 && r.QueueEnds is { } e ? Math.Clamp((e - AppClock.UtcNow) / FullQueue, 0, 1) * 100 : null;
    public bool QueueEmpty => r.QueueLength == 0;
    /// <summary>Inside its last day.</summary>
    public bool QueueShort => r.QueueLength > 0 && r.QueueEnds is { } e && e - AppClock.UtcNow < TimeSpan.FromDays(1);

    // A dash where the worklist is not allowed to use that pool. The character may well have
    // eleven slots, but none of them are available to this tool, and printing the capacity would
    // invite planning against slots it will never schedule.
    public string Manufacturing => r.UsesManufacturing ? $"{r.ManufacturingFree} / {r.ManufacturingTotal}" : "—";
    public string Reaction      => r.UsesReaction      ? $"{r.ReactionFree} / {r.ReactionTotal}"           : "—";
    public string Science       => r.UsesScience       ? $"{r.ScienceFree} / {r.ScienceTotal}"             : "—";

    // Sorted below every real figure rather than as a zero, which would rank an unused pool
    // alongside a genuinely full one.
    public int ManufacturingFreeRaw => r.UsesManufacturing ? r.ManufacturingFree : -1;
    public int ReactionFreeRaw      => r.UsesReaction      ? r.ReactionFree      : -1;
    public int ScienceFreeRaw       => r.UsesScience       ? r.ScienceFree       : -1;

    public IBrush ManufacturingColor => r.UsesManufacturing ? SlotColor(r.ManufacturingFree, r.ManufacturingTotal) : Unused;
    public IBrush ReactionColor      => r.UsesReaction      ? SlotColor(r.ReactionFree,      r.ReactionTotal)      : Unused;
    public IBrush ScienceColor       => r.UsesScience       ? SlotColor(r.ScienceFree,       r.ScienceTotal)       : Unused;

    /// <summary>Muted, so a dash reads as "not applicable" rather than as a state to act on.</summary>
    private static IBrush Unused => Palette.TextFaint;   // a property, not a const: a brush is not a compile-time constant

    /// <summary>
    /// Red when there is nothing free, amber below half, green above.
    ///
    /// <para>Judged as a share of the character's own capacity rather than an absolute count: two
    /// free slots is comfortable for an alt with three and nearly nothing for one with eleven, and
    /// the column is scanned to find who has room.</para>
    /// </summary>
    private static IBrush SlotColor(int free, int total) => SlotTone(free, total) switch
    {
        FigureTone.Bad  => Palette.Bad,
        FigureTone.Good => Palette.Good,
        _               => Palette.Warn,
    };
    internal static FigureTone SlotTone(int free, int total) =>
        free <= 0 ? FigureTone.Bad : total > 0 && free * 2 > total ? FigureTone.Good : FigureTone.Warn;

    private static string Span(TimeSpan t) => t.TotalSeconds <= 0 ? CharactersText.SpanDone
        : t.TotalDays >= 1 ? string.Format(CharactersText.SpanDays, t.TotalDays)
        : t.TotalHours >= 1 ? string.Format(CharactersText.SpanHours, t.TotalHours)
        : string.Format(CharactersText.SpanMinutes, t.TotalMinutes);
}

public record SkillGroupVm(int GroupId, string Name, long TotalSp)
{
    public string SpText => TotalSp >= 1_000_000
        ? $"{TotalSp / 1_000_000.0:F2}M"
        : TotalSp >= 1_000
            ? $"{TotalSp / 1_000.0:F0}k"
            : $"{TotalSp}";
}

public class SkillGroupHeader
{
    public string Name   { get; }
    public string SpText { get; }
    public SkillGroupHeader(string name, long sp)
    {
        Name   = name;
        SpText = sp >= 1_000_000 ? string.Format(CharactersText.SpMillions, sp / 1_000_000.0)
               : sp >= 1_000     ? string.Format(CharactersText.SpThousands, sp / 1_000.0)
               : string.Format(CharactersText.SpPlain, sp);
    }
}

public class SkillItem
{
    public int    TypeId       { get; }
    public string Name         { get; }
    public int    TrainedLevel { get; }
    public int    ActiveLevel  { get; }
    public long   Sp           { get; }
    public string SpText       => $"{Sp:N0}";
    public bool   D1           => TrainedLevel >= 1;
    public bool   D2           => TrainedLevel >= 2;
    public bool   D3           => TrainedLevel >= 3;
    public bool   D4           => TrainedLevel >= 4;
    public bool   D5           => TrainedLevel >= 5;

    public SkillItem(int typeId, string name, int trainedLevel, int activeLevel, long sp)
    {
        TypeId = typeId; Name = name; TrainedLevel = trainedLevel; ActiveLevel = activeLevel; Sp = sp;
    }
}

public class QueueItemVm
{
    public int             TypeId      { get; }
    public int             Position    { get; }
    public int             DisplayPos  => Position + 1;
    public string          SkillName   { get; }
    public int             TargetLevel { get; }
    public DateTimeOffset? FinishDate  { get; }
    public double          Progress    { get; }
    public string          EtaText     { get; }
    public string          DurationText { get; }
    public bool            IsTraining  { get; }

    public QueueItemVm(int typeId, int position, string skillName, int targetLevel,
        DateTimeOffset? startDate, DateTimeOffset? finishDate)
    {
        TypeId      = typeId;
        Position    = position;
        SkillName   = skillName;
        TargetLevel = targetLevel;
        FinishDate  = finishDate;
        IsTraining  = position == 0 && startDate.HasValue && finishDate.HasValue;

        if (IsTraining)
        {
            var total   = (finishDate!.Value - startDate!.Value).TotalSeconds;
            var elapsed = (AppClock.UtcNow - startDate.Value).TotalSeconds;
            Progress = total > 0 ? Math.Clamp(elapsed / total, 0, 1) : 0;
        }

        EtaText = finishDate.HasValue
            ? FormatRemaining(finishDate.Value - AppClock.UtcNow)
            : CharactersText.QueuePaused;

        // Remaining time to train just this one skill level — not cumulative with the rest of
        // the queue. For a skill that hasn't started yet this equals its full duration; for one
        // already partway through (only ever the currently-training entry), it's what's left.
        if (startDate.HasValue && finishDate.HasValue)
        {
            var effectiveStart = startDate.Value > AppClock.UtcNow ? startDate.Value : AppClock.UtcNow;
            DurationText = FormatDuration(finishDate.Value - effectiveStart);
        }
        else
            DurationText = "—";
    }

    // "4 days, 2 hours, 3 minutes" style — used for both per-item and whole-queue ETAs.
    public static string FormatRemaining(TimeSpan remaining)
        => remaining <= TimeSpan.Zero ? CharactersText.QueueComplete : FormatDuration(remaining);

    public static string FormatDuration(TimeSpan span)
    {
        if (span <= TimeSpan.Zero) return "—";

        int days    = (int)span.TotalDays;
        int hours   = span.Hours;
        int minutes = span.Minutes;

        var parts = new List<string>();
        if (days    > 0) parts.Add(Unit(nameof(CharactersText.DurationDaysOther), days));
        if (hours   > 0 || days > 0) parts.Add(Unit(nameof(CharactersText.DurationHoursOther), hours));
        if (minutes > 0 || parts.Count == 0) parts.Add(Unit(nameof(CharactersText.DurationMinutesOther), minutes));
        return string.Join(CharactersText.DurationSeparator, parts);
    }

    // One part of a duration, in the form its number needs: "1 day", "3 hours".
    private static string Unit(string family, int n) => Plurals.Format(CharactersText.ResourceManager, family, n);
}

public record ActiveImplantVm(string Name);
public record JumpCloneVm(string Location, string? CloneName, IReadOnlyList<string> ImplantNames);
public record MedalDisplayVm(string Title, DateTimeOffset Date, string Status, string Reason);
public record TitleVm(string Name);
public record StandingVm(string EntityName, string EntityType, float Standing)
{
    public string StandingText => Standing >= 0 ? $"+{Standing:F1}" : $"{Standing:F1}";
    public string TypeLabel => EntityType switch
    {
        "faction"  => CharactersText.StandingTypeFaction,
        "npc_corp" => CharactersText.StandingTypeCorp,
        "agent"    => CharactersText.StandingTypeAgent,
        _          => EntityType
    };
}

// ── ViewModel ─────────────────────────────────────────────────────────────────

public class CharacterViewerViewModel : ReactiveObject, IDisposable
{
    private readonly EveConsole.Services.CharacterSheet _sheet;
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private record SkillGroupData(int GroupId, string GroupName, long TotalSp, List<SkillItem> Skills);
    private List<SkillGroupData> _allSkillData = [];
    private CancellationTokenSource _cts = new();

    // ── Characters ────────────────────────────────────────────────────────────
    public ObservableCollection<Character> Characters { get; }

    private Character? _selectedCharacter;
    public Character? SelectedCharacter
    {
        get => _selectedCharacter;
        set
        {
            if (ReferenceEquals(_selectedCharacter, value)) return;
            this.RaiseAndSetIfChanged(ref _selectedCharacter, value);
            if (value is not null) _ = LoadCharacterDataAsync(value);
            else ClearAll();
        }
    }

    private int _selectedTabIndex;
    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => this.RaiseAndSetIfChanged(ref _selectedTabIndex, value);
    }

    // ── Summary tab ───────────────────────────────────────────────────────────
    //
    // Every character on one grid. The detail tab answers "what about this one"; this answers
    // "which one", which is the question actually asked when deciding who to log in.

    public ObservableCollection<CharacterSummaryRowVm> SummaryRows { get; } = [];

    private CharacterSummaryRowVm? _selectedSummary;
    public CharacterSummaryRowVm? SelectedSummary
    {
        get => _selectedSummary;
        // The grid lets go of its row while the list is filled again.
        set { if (_filling) return; this.RaiseAndSetIfChanged(ref _selectedSummary, value); ShowPicked(); }
    }
    private bool _filling;

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the character picked, beside the summary; null with none picked.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }
    private long _detailsOf;

    private void ShowPicked()
    {
        if (_selectedSummary is not { } row) { _detailsOf = 0; Details = null; return; }
        if (Details is { } shown && _detailsOf == row.CharacterId) { shown.Groups = DetailsOf(row); return; }
        _detailsOf = row.CharacterId;
        Details = new(0, row.Name, () => SelectedSummary = null)
        {
            Portrait = row.Portrait, Under = string.Join(" · ", new[] { row.CorpName, row.Alliance }.Where(s => s.Length > 0)), Groups = DetailsOf(row),
            OpenText = CharactersText.OpenDetail, OpenOwn = () => ShowDetailFor(row.CharacterId),
        };
    }

    private static List<RowDetailGroup> DetailsOf(CharacterSummaryRowVm c)
    {
        var r = c.Row;
        List<RowDetailLine> now = [new(CharactersText.ColStatus, c.OnlineText, r.Online ? FigureTone.Good : FigureTone.Plain)];
        if (!r.Online && r.LastSeen is { } seen) now.Add(new(CharactersText.DetailLastSeen, Services.Pi.PiFormat.When(seen)));
        void Say(string label, string value) { if (value.Length > 0) now.Add(new(label, value)); }
        Say(CharactersText.ColLocation,    c.Location);
        Say(CharactersText.ColShip,        c.Ship);
        Say(CharactersText.ColHomeStation, c.HomeStation);

        List<RowDetailLine> skills =
        [
            new(CharactersText.ColTotalSp,    c.TotalSp),
            new(CharactersText.ColSkillQueue, c.QueueText, c.QueueEmpty ? FigureTone.Bad : c.QueueShort ? FigureTone.Warn : FigureTone.Plain),
        ];
        if (r.QueueLength > 0 && r.QueueEnds is { } ends) skills.Add(new(CharactersText.DetailQueueEnds, Services.Pi.PiFormat.When(ends)));

        List<RowDetailGroup> groups =
        [
            new(CharactersText.DetailNow, now),
            new(CharactersText.TabSkills, skills),
            new(CharactersText.DetailWorth,
            [
                new("ISK",                      IskText.Exact((double)r.Isk)),
                new(CharactersText.ColAssets,   IskText.Exact(r.AssetValue)),
                new(CharactersText.ColPodValue, IskText.Exact(r.PodValue)),
            ]),
        ];
        // Only the kinds of job the worklist may give this character, as the columns have it.
        List<RowDetailLine> slots = [.. SlotsOf(r).Select(s => new RowDetailLine(s.Kind, $"{s.Free} / {s.Total}", CharacterSummaryRowVm.SlotTone(s.Free, s.Total)))];
        if (slots.Count > 0) groups.Add(new(CharactersText.HeadFreeSlots, slots));
        return groups;
    }

    private static IEnumerable<(string Kind, int Free, int Total)> SlotsOf(EveConsole.Services.CharacterSummaryRow r)
    {
        if (r.UsesManufacturing) yield return (WorklistText.ActivityManufacturing, r.ManufacturingFree, r.ManufacturingTotal);
        if (r.UsesReaction)      yield return (WorklistText.ActivityReactions,     r.ReactionFree,      r.ReactionTotal);
        if (r.UsesScience)       yield return (WorklistText.ActivityScience,       r.ScienceFree,       r.ScienceTotal);
    }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What every character comes to together.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(IReadOnlyList<CharacterSummaryRowVm> rows)
    {
        if (rows.Count == 0) return [];
        var online = rows.Count(r => r.Online);
        var empty  = rows.Count(r => r.QueueEmpty);
        var ending = empty + rows.Count(r => r.QueueShort);
        List<HeadlineFigure> figures =
        [
            new(CharactersText.HeadCharacters, $"{rows.Count:N0}") { Detail = online > 0 ? string.Format(CharactersText.HeadOnline, online) : "" },
            new("ISK", IskText.Short((double)rows.Sum(r => r.IskRaw))),
            new(CharactersText.ColAssets, IskText.Short(rows.Sum(r => r.AssetValueRaw))),
            new(CharactersText.ColTotalSp, IskText.Short((double)rows.Sum(r => r.TotalSpRaw))),
            new(CharactersText.HeadQueues, $"{ending:N0}", empty > 0 ? FigureTone.Bad : ending > 0 ? FigureTone.Warn : FigureTone.Good),
        ];
        var slots = rows.SelectMany(r => SlotsOf(r.Row)).ToList();
        if (slots.Sum(s => s.Total) is > 0 and var total)
            figures.Add(new(CharactersText.HeadFreeSlots, $"{slots.Sum(s => s.Free):N0}")
            {
                Detail = string.Format(MarketText.HeadOfLimit, $"{total:N0}"),
                Tip    = string.Join("\n", slots.GroupBy(s => s.Kind).Select(g => $"{g.Key}: {g.Sum(s => s.Free):N0} / {g.Sum(s => s.Total):N0}")),
            });
        return figures;
    }

    private int _outerTabIndex;
    public int OuterTabIndex
    {
        get => _outerTabIndex;
        set => this.RaiseAndSetIfChanged(ref _outerTabIndex, value);
    }

    private bool _summaryLoading;
    public bool SummaryLoading { get => _summaryLoading; private set => this.RaiseAndSetIfChanged(ref _summaryLoading, value); }

    private string _summaryStatus = "";
    public string SummaryStatus { get => _summaryStatus; private set => this.RaiseAndSetIfChanged(ref _summaryStatus, value); }

    public ReactiveCommand<Unit, Unit> RefreshSummaryCommand { get; }

    /// <summary>
    /// Opens one character on the detail tab. Bound to a double-click on a summary row; the
    /// dropdown there still works, so this is a shortcut rather than the only way in.
    /// </summary>
    public void ShowDetailFor(long characterId)
    {
        var match = Characters.FirstOrDefault(c => c.Id == characterId);
        if (match is null) return;
        SelectedCharacter = match;
        OuterTabIndex     = 1;
    }

    private async Task LoadSummaryAsync()
    {
        if (_summary is null) return;

        SummaryLoading = true;
        try
        {
            var rows = await _summary.LoadAsync(CancellationToken.None);
            await OnUi.InvokeAsync(() =>
            {
                var picked = _selectedSummary?.CharacterId;
                _filling = true;
                SummaryRows.Clear();
                foreach (var r in rows) SummaryRows.Add(new CharacterSummaryRowVm(r));
                _filling = false;
                Headline        = HeadlineOf(SummaryRows);
                SelectedSummary = SummaryRows.FirstOrDefault(r => r.CharacterId == picked);
                SummaryStatus = Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.SummaryStatusOther), rows.Count);
            });
        }
        catch (Exception ex)
        {
            SummaryStatus = string.Format(CharactersText.SummaryLoadFailed, ex.Message);
        }
        finally { SummaryLoading = false; }
    }

    // Selects a character by name and jumps to the Skills tab (index 0) — used when
    // navigating here from an Overview skill-queue alert.
    public void ShowSkillsFor(string characterName)
    {
        var match = Characters.FirstOrDefault(c => c.Name == characterName);
        if (match is not null) SelectedCharacter = match;
        SelectedTabIndex = 0;
    }

    // ── Character info ────────────────────────────────────────────────────────
    private string _corpName = "";
    public string CorpName { get => _corpName; private set => this.RaiseAndSetIfChanged(ref _corpName, value); }

    private Bitmap? _portrait;
    public Bitmap? Portrait { get => _portrait; private set => this.RaiseAndSetIfChanged(ref _portrait, value); }

    // ── Skills tab ────────────────────────────────────────────────────────────
    private IReadOnlyList<SkillGroupVm> _skillGroups = [];
    public IReadOnlyList<SkillGroupVm> SkillGroups
    { get => _skillGroups; private set => this.RaiseAndSetIfChanged(ref _skillGroups, value); }

    private SkillGroupVm? _selectedSkillGroup;
    public SkillGroupVm? SelectedSkillGroup
    {
        get => _selectedSkillGroup;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedSkillGroup, value);
            RebuildSkillDisplay();
        }
    }

    public ObservableCollection<object> SkillDisplayItems { get; } = [];
    public ObservableCollection<QueueItemVm> Queue { get; } = [];

    private string _queueText = "";
    public string QueueText { get => _queueText; private set => this.RaiseAndSetIfChanged(ref _queueText, value); }

    private string _queueEtaText = "";
    public string QueueEtaText { get => _queueEtaText; private set => this.RaiseAndSetIfChanged(ref _queueEtaText, value); }

    // ── Attributes tab ────────────────────────────────────────────────────────
    private StoredCharacterAttributes? _attributes;
    public StoredCharacterAttributes? Attributes
    { get => _attributes; private set => this.RaiseAndSetIfChanged(ref _attributes, value); }

    private string _remapInfo = "";
    public string RemapInfo { get => _remapInfo; private set => this.RaiseAndSetIfChanged(ref _remapInfo, value); }

    // ── Clones tab ────────────────────────────────────────────────────────────
    private CharacterCloneState? _cloneState;
    public CharacterCloneState? CloneState
    { get => _cloneState; private set => this.RaiseAndSetIfChanged(ref _cloneState, value); }

    private IReadOnlyList<ActiveImplantVm> _activeImplants = [];
    public IReadOnlyList<ActiveImplantVm> ActiveImplants
    {
        get => _activeImplants;
        private set
        {
            this.RaiseAndSetIfChanged(ref _activeImplants, value);
            this.RaisePropertyChanged(nameof(NoActiveImplants));
        }
    }
    public bool NoActiveImplants => _activeImplants.Count == 0;

    private IReadOnlyList<JumpCloneVm> _jumpClones = [];
    public IReadOnlyList<JumpCloneVm> JumpClones
    {
        get => _jumpClones;
        private set
        {
            this.RaiseAndSetIfChanged(ref _jumpClones, value);
            this.RaisePropertyChanged(nameof(NoJumpClones));
        }
    }
    public bool NoJumpClones => _jumpClones.Count == 0;

    // ── Medals tab ────────────────────────────────────────────────────────────
    private IReadOnlyList<MedalDisplayVm> _medals = [];
    public IReadOnlyList<MedalDisplayVm> Medals
    {
        get => _medals;
        private set
        {
            this.RaiseAndSetIfChanged(ref _medals, value);
            this.RaisePropertyChanged(nameof(NoMedals));
            this.RaisePropertyChanged(nameof(MedalCountText));
        }
    }
    public bool   NoMedals      => _medals.Count == 0;
    public string MedalCountText => _medals.Count == 0 ? CharactersText.NoMedalsOnRecord
                                  : Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.MedalCountOther), _medals.Count);

    // ── Titles tab ────────────────────────────────────────────────────────────
    private IReadOnlyList<TitleVm> _titles = [];
    public IReadOnlyList<TitleVm> Titles
    {
        get => _titles;
        private set
        {
            this.RaiseAndSetIfChanged(ref _titles, value);
            this.RaisePropertyChanged(nameof(NoTitles));
        }
    }
    public bool NoTitles => _titles.Count == 0;

    // ── Standings tab ─────────────────────────────────────────────────────────
    private IReadOnlyList<StandingVm> _standings = [];
    public IReadOnlyList<StandingVm> Standings
    {
        get => _standings;
        private set
        {
            this.RaiseAndSetIfChanged(ref _standings, value);
            this.RaisePropertyChanged(nameof(NoStandings));
        }
    }
    public bool NoStandings => _standings.Count == 0;

    // ── Status ────────────────────────────────────────────────────────────────
    private string _statusText = CharactersText.StatusSelectCharacterToView;
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    // Wired by MainWindowViewModel — opens the Item Browser for a clicked skill name.
    public Action<int>? NavigateToItemAction { get; set; }
    public ReactiveCommand<int, Unit> OpenInItemBrowserCommand { get; }

    private readonly EveConsole.Services.CharacterSummaryService? _summary;

    public CharacterViewerViewModel(EveConsole.Services.CharacterSheet sheet, ObservableCollection<Character> characters,
                                    EveConsole.Services.CharacterSummaryService? summary = null)
    {
        _sheet     = sheet;
        Characters = characters;
        _summary   = summary;

        RefreshCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (SelectedCharacter is not null)
                await LoadCharacterDataAsync(SelectedCharacter);
        });

        RefreshSummaryCommand = ReactiveCommand.CreateFromTask(LoadSummaryAsync);
        _ = LoadSummaryAsync();

        // Keep the summary grid current without anyone pressing Refresh. Online state, location
        // and ship all change while the window sits open, and the grid is the one place they are
        // all visible at once.
        //
        // ⚠️ Gated and labelled, like every other timer here. This view model lives for the whole
        // session whether or not the tool is open, so without the tab check it would query on
        // behalf of a grid nobody is looking at, once a minute, forever.
        //
        // Cheap enough to do on a clock: CharacterSummaryService reads local tables, and its only
        // ESI calls resolve alliance and corporation names for ids it has not seen before. In
        // steady state that is none.
        _summaryTimer = Observable.Interval(TimeSpan.FromSeconds(60))
            .ObserveOnUi("CharacterViewer.SummaryRefresh")
            .Where(_ => OuterTabIndex == 0 && !SummaryLoading)
            .Subscribe(_ => { var t = LoadSummaryAsync(); });

        OpenInItemBrowserCommand = ReactiveCommand.Create<int>(typeId => NavigateToItemAction?.Invoke(typeId));

        if (characters.Count > 0)
            SelectedCharacter = characters[0];
    }

    private readonly IDisposable _summaryTimer;

    /// <summary>A copy of the tool closed: its clock stops.</summary>
    public void Dispose()
    {
        _summaryTimer.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task LoadCharacterDataAsync(Character character)
    {
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsBusy     = true;
        StatusText = string.Format(CharactersText.StatusLoadingCharacter, character.Name);
        ClearData();

        try
        {
            // Start portrait download concurrently while DB loads
            var portraitTask = LoadPortraitAsync(character, ct);

            // The game's names in the interface language before any tab is built: at once in
            // English, and otherwise a wait for the one background load, the first time.
            await SdeNames.EnsureLoadedAsync(ct);

            await LoadCorpNameAsync(character, ct);
            await LoadSkillsAsync(character, ct);
            await LoadAttributesAsync(character, ct);
            await LoadClonesAsync(character, ct);
            await LoadMedalsAsync(character, ct);
            await LoadTitlesAsync(character, ct);
            await LoadStandingsAsync(character, ct);

            await portraitTask;

            StatusText = string.Format(CharactersText.StatusCharacterSp, character.Name, character.TotalSp);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = string.Format(CharactersText.StatusLoadError, character.Name, ex.Message);
        }
        finally
        {
            // A load replaced by a newer one leaves the busy flag to that one.
            if (!ct.IsCancellationRequested) IsBusy = false;
        }
    }

    private async Task LoadPortraitAsync(Character character, CancellationToken ct)
    {
        try
        {
            var url   = $"https://images.evetech.net/characters/{character.Id}/portrait?size=128";
            var bytes = await _http.GetByteArrayAsync(url, ct);
            using var ms  = new MemoryStream(bytes);
            var bitmap = new Bitmap(ms);
            await OnUi.InvokeAsync(() =>
            {
                if (!ct.IsCancellationRequested) Portrait = bitmap;
            });
        }
        catch { /* portrait is optional — silently ignore network errors */ }
    }

    private async Task LoadCorpNameAsync(Character character, CancellationToken ct)
    {
        CorpName = await _sheet.CorporationAsync(character.CorporationId, ct) switch
        {
            { Ticker: { } ticker } own => $"[{ticker}] {own.Name}",
            { } npc                    => SdeNames.NpcCorporation(character.CorporationId, npc.Name),
            null                       => string.Format(CharactersText.CorpNumbered, character.CorporationId),
        };
    }

    private async Task LoadSkillsAsync(Character character, CancellationToken ct)
    {
        var (skills, queue, typeMap, groupMap) = await _sheet.SkillsAsync(character.Id, ct);

        ct.ThrowIfCancellationRequested();

        // Skills and their groups are named in the interface language, and listed in the order of
        // the names shown. The group a skill falls in is decided by id, never by the name.
        var grouped = skills
            .GroupBy(s => typeMap.TryGetValue(s.SkillId, out var t) ? t.GroupId : 0)
            .Select(g =>
            {
                var gId   = g.Key;
                var gName = gId > 0 && groupMap.TryGetValue(gId, out var n) ? SdeNames.Group(gId, n) : CharactersText.SkillGroupUnknown;
                var items = g.Select(s =>
                    {
                        var name = typeMap.TryGetValue(s.SkillId, out var t2) ? SdeNames.Type(s.SkillId, t2.Name) : string.Format(CharactersText.SkillNumbered, s.SkillId);
                        return new SkillItem(s.SkillId, name, s.TrainedSkillLevel, s.ActiveSkillLevel, s.SkillpointsInSkill);
                    })
                    .OrderBy(s => s.Name, StringComparer.CurrentCulture)
                    .ToList();
                return new SkillGroupData(gId, gName, g.Sum(s => s.SkillpointsInSkill), items);
            })
            .OrderBy(g => g.GroupName, StringComparer.CurrentCulture)
            .ToList();

        var totalSp  = grouped.Sum(g => g.TotalSp);
        var groupVms = grouped.Select(g => new SkillGroupVm(g.GroupId, g.GroupName, g.TotalSp)).ToList();
        var allSkills = new SkillGroupVm(0, CharactersText.AllSkills, totalSp);

        // Drop entries that already finished per stale local data (poll hasn't caught up with
        // real-world completion yet) — an already-complete skill has no business looking like
        // it's still queued. Renumber the rest so display position starts at 1 again.
        var activeQueue = queue
            .Where(q => !q.FinishDate.HasValue || q.FinishDate.Value > AppClock.UtcNow)
            .ToList();

        var queueVms = activeQueue.Select((q, idx) =>
        {
            var skillName = typeMap.TryGetValue(q.SkillId, out var t3) ? SdeNames.Type(q.SkillId, t3.Name) : string.Format(CharactersText.SkillNumbered, q.SkillId);
            return new QueueItemVm(q.SkillId, idx, skillName, q.FinishedLevel, q.StartDate, q.FinishDate);
        }).ToList();

        var queueFinish = activeQueue.LastOrDefault(q => q.FinishDate.HasValue)?.FinishDate;
        var queueText   = activeQueue.Count == 0 ? CharactersText.QueueEmpty
            : queueFinish.HasValue
                ? Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.QueueSkillsFinishOther),
                                 activeQueue.Count, queueFinish.Value.UtcDateTime)
                : Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.QueueSkillsPausedOther), activeQueue.Count);
        var queueEtaText = activeQueue.Count == 0 ? ""
            : queueFinish.HasValue
                ? QueueItemVm.FormatRemaining(queueFinish.Value - AppClock.UtcNow)
                : CharactersText.QueuePaused;

        await OnUi.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested) return;

            _allSkillData = grouped;
            SkillGroups   = [allSkills, ..groupVms];

            _selectedSkillGroup = SkillGroups.Count > 0 ? SkillGroups[0] : null;
            this.RaisePropertyChanged(nameof(SelectedSkillGroup));
            RebuildSkillDisplay();

            Queue.Clear();
            foreach (var q in queueVms) Queue.Add(q);
            QueueText    = queueText;
            QueueEtaText = queueEtaText;
        });
    }

    private void RebuildSkillDisplay()
    {
        SkillDisplayItems.Clear();
        var source = (_selectedSkillGroup is null || _selectedSkillGroup.GroupId == 0)
            ? _allSkillData
            : _allSkillData.Where(g => g.GroupId == _selectedSkillGroup.GroupId).ToList();

        foreach (var g in source)
        {
            SkillDisplayItems.Add(new SkillGroupHeader(g.GroupName, g.TotalSp));
            foreach (var s in g.Skills)
                SkillDisplayItems.Add(s);
        }
    }

    private async Task LoadAttributesAsync(Character character, CancellationToken ct)
    {
        var attrs = await _sheet.AttributesAsync(character.Id, ct);

        string remapInfo;
        if (attrs is null)
            remapInfo = CharactersText.RemapNoData;
        else if (attrs.BonusRemaps > 0)
            remapInfo = Plurals.Format(CharactersText.ResourceManager, nameof(CharactersText.RemapBonusOther), attrs.BonusRemaps);
        else if (attrs.AccruingRemapCooldownDate.HasValue && attrs.AccruingRemapCooldownDate > AppClock.UtcNow)
            remapInfo = string.Format(CharactersText.RemapAvailableOn, attrs.AccruingRemapCooldownDate.Value.UtcDateTime);
        else
            remapInfo = attrs.LastRemapDate.HasValue
                ? string.Format(CharactersText.RemapLastAvailableNow, attrs.LastRemapDate.Value.UtcDateTime)
                : CharactersText.RemapAvailable;

        await OnUi.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested) return;
            Attributes = attrs;
            RemapInfo  = remapInfo;
        });
    }

    private async Task LoadClonesAsync(Character character, CancellationToken ct)
    {
        var (cloneState, implantTypeIds, jClones, jImplants, typeNames, clonePlaces) = await _sheet.ClonesAsync(character.Id, ct);

        // Implants are named in the interface language, and listed in the order of the names shown.
        var activeImplants = implantTypeIds
            .Select(id => new ActiveImplantVm(typeNames.TryGetValue(id, out var n)
                ? SdeNames.Type(id, n)
                : string.Format(CharactersText.ImplantNumbered, id)))
            .OrderBy(i => i.Name, StringComparer.CurrentCulture)
            .ToList();

        var jumpClones = jClones.Select(jc =>
        {
            var implants = jImplants
                .Where(i => i.JumpCloneId == jc.JumpCloneId)
                .Select(i => typeNames.TryGetValue(i.TypeId, out var n)
                    ? SdeNames.Type(i.TypeId, n)
                    : string.Format(CharactersText.ImplantNumbered, i.TypeId))
                .OrderBy(n => n, StringComparer.CurrentCulture)
                .ToList();
            // A station in the interface language. Unnamed, the place's kind picks the pattern:
            // ESI's "station" or "structure" is a key, not a word to show.
            var location = clonePlaces.TryGetValue(jc.LocationId, out var place)
                ? SdeNames.Location(jc.LocationId, place)
                : jc.LocationType switch
                {
                    "station"   => string.Format(AssetsText.FallbackStationName, jc.LocationId),
                    "structure" => string.Format(AssetsText.FallbackStructureName, jc.LocationId),
                    _           => string.Format(CharactersText.CloneLocation, jc.LocationId, jc.LocationType),
                };
            return new JumpCloneVm(location, jc.Name, implants);
        }).ToList();

        await OnUi.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested) return;
            CloneState     = cloneState;
            ActiveImplants = activeImplants;
            JumpClones     = jumpClones;
        });
    }

    private async Task LoadMedalsAsync(Character character, CancellationToken ct)
    {
        var (charMedals, corpMedalTitles) = await _sheet.MedalsAsync(character.Id, ct);

        var medals = charMedals.Select(m =>
        {
            var title = corpMedalTitles.TryGetValue(((long)m.CorporationId, m.MedalId), out var t)
                ? t : string.Format(CharactersText.MedalNumbered, m.MedalId);
            return new MedalDisplayVm(title, m.Date, m.Status, m.Reason);
        }).ToList();

        await OnUi.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested) return;
            Medals = medals;
        });
    }

    private async Task LoadTitlesAsync(Character character, CancellationToken ct)
    {
        var titles = (await _sheet.TitlesAsync(character.Id, ct)).Select(t => new TitleVm(t)).ToList();

        await OnUi.InvokeAsync(() =>
        {
            if (!ct.IsCancellationRequested) Titles = titles;
        });
    }

    private async Task LoadStandingsAsync(Character character, CancellationToken ct)
    {
        var (rows, factionMap, npcCorpMap) = await _sheet.StandingsAsync(character.Id, ct);

        if (rows.Count == 0)
        {
            await OnUi.InvokeAsync(() =>
            {
                if (!ct.IsCancellationRequested) Standings = [];
            });
            return;
        }

        // ESI /universe/names/ resolves ALL entity types (faction, corporation, character)
        // in a single batch — used as fallback when SDE names are absent or empty,
        // and as the only source for agent character names which are never in the SDE.
        var esiNameMap = await ResolveEsiNamesAsync(rows.Select(s => s.FromId).Distinct(), ct);

        var standings = rows.Select(s =>
        {
            var sdeMap = s.FromType == "faction" ? factionMap : npcCorpMap;
            var name = (sdeMap.TryGetValue(s.FromId, out var sn) && sn.Length > 0) ? sn
                     : esiNameMap.GetValueOrDefault(s.FromId);

            // Every one of these is the game's own — a faction, an NPC corporation, an agent — so
            // each is shown in the interface language, whichever source gave the English.
            var shown = name is null
                ? s.FromType switch
                  {
                      "faction"  => string.Format(CharactersText.FactionNumbered, s.FromId),
                      "npc_corp" => string.Format(CharactersText.CorpNumbered, s.FromId),
                      "agent"    => string.Format(CharactersText.AgentNumbered, s.FromId),
                      _          => string.Format(CharactersText.EntityNumbered, s.FromId)
                  }
                : s.FromType switch
                  {
                      "faction"  => SdeNames.Faction(s.FromId, name),
                      "npc_corp" => SdeNames.NpcCorporation(s.FromId, name),
                      "agent"    => SdeNames.Agent(s.FromId, name),
                      _          => name
                  };
            return new StandingVm(shown, s.FromType, s.Standing);
        })
        .OrderByDescending(s => s.Standing)
        .ToList();

        await OnUi.InvokeAsync(() =>
        {
            if (!ct.IsCancellationRequested) Standings = standings;
        });
    }

    private record EsiUniverseName(
        [property: System.Text.Json.Serialization.JsonPropertyName("id")]   long   Id,
        [property: System.Text.Json.Serialization.JsonPropertyName("name")] string Name
    );

    private async Task<Dictionary<long, string>> ResolveEsiNamesAsync(
        IEnumerable<long> ids, CancellationToken ct)
    {
        try
        {
            var idList = ids.Take(1000).ToList();
            var json   = System.Text.Json.JsonSerializer.Serialize(idList);
            using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            var resp = await _http.PostAsync(
                "https://esi.evetech.net/latest/universe/names/?datasource=tranquility",
                content, ct);
            if (!resp.IsSuccessStatusCode) return [];
            var results = await System.Text.Json.JsonSerializer.DeserializeAsync<List<EsiUniverseName>>(
                await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return results?.ToDictionary(r => r.Id, r => r.Name) ?? [];
        }
        catch { return []; }
    }

    private void ClearData()
    {
        CorpName = "";
        Portrait = null;
        SkillGroups = [];
        _allSkillData = [];
        SkillDisplayItems.Clear();
        Queue.Clear();
        QueueText    = "";
        QueueEtaText = "";
        Attributes = null;
        RemapInfo = "";
        CloneState = null;
        ActiveImplants = [];
        JumpClones = [];
        Medals = [];
        Titles = [];
        Standings = [];
    }

    private void ClearAll()
    {
        ClearData();
        StatusText = CharactersText.StatusSelectCharacter;
    }
}
