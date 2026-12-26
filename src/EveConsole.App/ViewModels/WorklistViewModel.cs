using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using EveConsole.Services;
using System.Reactive;
using Avalonia.Collections;
using EveConsole.Services.Worklist;
using ReactiveUI;
using Avalonia.Media;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>One line in a summary-panel section: a label and its figure.</summary>
public sealed record SummaryStatVm(string Label, string Value);

/// <summary>One row on the worklist.</summary>
public class WorklistRowVm : ReactiveObject, IExpandableRow, IFamilyRow
{
    /// <summary>Identifies this row across a rebuild, so a refresh does not close it.</summary>
    public string ExpandKey => Key;

    private readonly WorklistItem _item;

    /// <summary>The item behind the row, for analysis that reads the list rather than the grid.</summary>
    public WorklistItem Item => _item;

    public WorklistRowVm(WorklistItem item, int sequence)
    {
        _item    = item;
        Sequence = sequence;
    }

    // ── What a row opens into, as rows of its own ─────────────────────────────
    //
    // ⚠️ Why rows, and not a drawer or a floating panel — see IFamilyRow. A row opens into its
    // reason (a row per sentence), what waits on it, then its manifest or, for a hauling loop,
    // its stops. Each is a row the height of every other row; the view pins that height.
    //
    // ⚠️ A child row carries its PARENT's item, so every sort key, the group and the readiness
    // rail are the parent's: whatever column the list is sorted on, the detail stays under it.

    private enum ChildKind { Heading, Line, Text }

    private readonly WorklistRowVm? _parent;
    private readonly ChildKind _childKind;
    private readonly int    _childOrder;
    private readonly int    _childTypeId;
    private readonly string _childLabel  = "";
    private readonly string _childAction = "";
    private readonly string _childQty    = "";
    private readonly string _childOther  = "";
    private readonly string _childVolume = "";
    private readonly string _childValue  = "";
    private readonly string _childTotals = "";
    private readonly IBrush? _childOtherColor;
    private readonly bool   _childTurn;
    private readonly IReadOnlyList<WaitMissingLineVm> _childMissing = [];
    private readonly PrintKind _childPrint;
    private readonly WorklistHaulStop? _stop;

    private WorklistRowVm(WorklistRowVm parent, int order, ChildKind kind, string label, bool turn = false,
                          int typeId = 0, string action = "", string qty = "", string other = "",
                          string volume = "", string value = "", string totals = "", IBrush? otherColor = null,
                          WorklistHaulStop? stop = null, IReadOnlyList<WorklistLine>? missing = null,
                          PrintKind print = PrintKind.None)
    {
        _stop = stop;
        _childPrint = print;
        if (missing is { Count: > 0 }) _childMissing = [.. missing.Select(m => new WaitMissingLineVm(m))];
        _childOtherColor = otherColor;
        _item        = parent._item;
        Sequence     = parent.Sequence;
        _parent      = parent;
        _childOrder  = order;
        _childKind   = kind;
        _childLabel  = label;
        _childTurn   = turn;
        _childTypeId = typeId;
        _childAction = action;
        _childQty    = qty;
        _childOther  = other;
        _childVolume = volume;
        _childValue  = value;
        _childTotals = totals;
    }

    /// <summary>One of another row's detail rows rather than a task.</summary>
    public bool IsChild => _parent is not null;

    /// <summary>A heading among the detail: a loop's stop (its number, the structure, whether it
    /// means a turn, and its totals), or the title of a list that follows.</summary>
    public bool IsChildStop => IsChild && _childKind == ChildKind.Heading;

    /// <summary>An item: dropped off or picked up at a stop, on the manifest, or waiting on this.</summary>
    public bool IsChildLine => IsChild && _childKind == ChildKind.Line;

    /// <summary>A sentence of the row's reason for being on the list.</summary>
    public bool IsChildText => IsChild && _childKind == ChildKind.Text;

    public string ChildLabel  => _childLabel;
    public string ChildAction => _childAction;
    public string ChildQty    => _childQty;
    public string ChildOther  => _childOther;

    /// <summary>The colour of <see cref="ChildOther"/>: a waiting job's verdict in its own colour —
    /// green where this trip starts it — and the muted text of a note everywhere else.</summary>
    public IBrush ChildOtherColor => _childOtherColor ?? Palette.TextDim;

    /// <summary>On a build waiting on a trip: what its station would still lack once the cargo is
    /// down, for the tooltip on its "needs N more items".</summary>
    public IReadOnlyList<WaitMissingLineVm> ChildMissing => _childMissing;
    public bool HasChildMissing  => _childMissing.Count > 0;
    public bool ShowsPlainOther  => !HasChildMissing;
    public bool   ChildTurn   => _childTurn;

    /// <summary>The item a detail row names, opened in the Item Browser.</summary>
    public bool ChildHasLink  => IsChildLine && _childTypeId > 0;
    public bool ShowsPlainChild => IsChildLine && _childTypeId <= 0;
    public void OpenChildItem() { if (_childTypeId > 0) EntityNavigator.Instance.Item(_childTypeId); }

    /// <summary>A stop's totals: what comes off and what goes on, in m³ and ISK.</summary>
    public string ChildTotals => _childTotals;

    /// <summary>The loop stop this row heads, which can be ticked off as hauled.</summary>
    internal WorklistHaulStop? Stop => _stop;

    private bool _marked;
    /// <summary>Ticked off already: the button goes, so a second click cannot record it twice
    /// before the list has been rebuilt without it.</summary>
    public bool Marked
    {
        get => _marked;
        set { this.RaiseAndSetIfChanged(ref _marked, value); this.RaisePropertyChanged(nameof(CanMarkHauled)); }
    }

    public bool CanMarkHauled => _stop is not null && !_marked;

    /// <summary>A hauling service's trip: ticked off as handed to a courier, not as flown.</summary>
    internal bool IsCourierTick => !IsLoop && _item.HaulMethod == HaulMethod.Service;

    /// <summary>What ticking it off records: a loop's stop, a whole trip, or a trip handed to a courier.</summary>
    public string MarkHauledTip => IsLoop ? WorklistText.TipHaulMarkHauled
                                 : IsCourierTick ? WorklistText.TipHaulMarkContracted
                                 : WorklistText.TipHaulMarkTrip;

    public string MarkHauledText => IsCourierTick ? WorklistText.HaulMarkContracted : WorklistText.HaulMarkHauled;

    /// <summary>The parent's place in the list, shared by its detail rows, so they sort as one.</summary>
    public int FamilyOrder => Sequence;

    /// <summary>0 on the row itself, then its detail rows in reading order.</summary>
    public int ChildOrder => _childOrder;

    private IReadOnlyList<WorklistRowVm>? _children;

    /// <summary>What the row opens into: its reason, what waits on it, then its manifest or stops.</summary>
    public IReadOnlyList<WorklistRowVm> Children => _children ??= BuildChildren();

    private IReadOnlyList<WorklistRowVm> BuildChildren()
    {
        if (IsChild) return [];

        static string Short(string place)
        {
            var dash = place.IndexOf(" - ", StringComparison.Ordinal);
            return dash > 0 ? place[(dash + 3)..] : place;
        }
        static string M3(double v) => v < 0.1 ? "" : v >= 10 ? $"{v:N0} m³" : $"{v:N1} m³";

        var rows  = new List<WorklistRowVm>();
        var order = 0;

        // The reason, in as few one-line rows as it fits: see FamilyRows.Lines.
        //
        // ⚠️ Not on a haul. There the reason is boilerplate ("Jobs are waiting on this", counts the
        // list below already shows), and four rows of it pushed the stops — the part worth opening
        // a loop for — down the screen. It stays on the row's ⓘ, as it is for every task.
        // Nor on a visit to planets: what to do is listed under each.
        if (_item.Kind != WorklistKind.Haul && _item.Planets.Count == 0)
            foreach (var line in FamilyRows.Lines(_item.Detail))
                rows.Add(new WorklistRowVm(this, ++order, ChildKind.Text, line));

        // A loop's stops, in flying order: each stop, then what comes off, then what goes on.
        for (var i = 0; i < _item.Stops.Count; i++)
        {
            var st = _item.Stops[i];

            string Total(IReadOnlyList<WorklistStopLine> lines, string format) => lines.Count == 0 ? ""
                : string.Format(format, M3(lines.Sum(l => l.Volume)) is { Length: > 0 } m ? m : "0 m³",
                                IskText.Short(lines.Sum(l => l.Value)));
            var totals = string.Join("     ", new[]
            {
                Total(st.DropOff, WorklistText.HaulStopDropTotal),
                Total(st.PickUp,  WorklistText.HaulStopPickTotal),
            }.Where(t => t.Length > 0));

            rows.Add(new WorklistRowVm(this, ++order, ChildKind.Heading, $"{i + 1}.  {st.StationName}",
                                       st.TurnBefore, totals: totals, stop: st));

            void Line(WorklistStopLine l, bool pickUp) =>
                rows.Add(new WorklistRowVm(this, ++order, ChildKind.Line,
                    PrintLabel.Name(l.TypeId, l.TypeName, l.Print), typeId: l.TypeId, print: l.Print,
                    action: pickUp ? WorklistText.HaulStopPickUp : WorklistText.HaulStopDropOff,
                    qty:    l.Quantity.ToString("N0"),
                    other:  string.Format(pickUp ? WorklistText.HaulStopFor : WorklistText.HaulStopFrom, Short(l.OtherName)),
                    volume: M3(l.Volume),
                    value:  l.Value > 0 ? IskText.Short(l.Value) : ""));

            foreach (var l in st.DropOff) Line(l, pickUp: false);
            foreach (var l in st.PickUp)  Line(l, pickUp: true);
        }

        // A visit's planets: what to do on each, then what comes off it and what goes to it.
        foreach (var p in _item.Planets)
        {
            rows.Add(new WorklistRowVm(this, ++order, ChildKind.Heading, p.Name));
            foreach (var line in FamilyRows.Lines(p.WhatToDo))
                rows.Add(new WorklistRowVm(this, ++order, ChildKind.Text, line));
            foreach (var (l, takeOff) in p.TakeOff.Select(l => (l, true)).Concat(p.Bring.Select(l => (l, false))))
                rows.Add(new WorklistRowVm(this, ++order, ChildKind.Line, PrintLabel.Name(l.TypeId, l.TypeName, l.Print), typeId: l.TypeId,
                                           action: takeOff ? WorklistText.HaulStopPickUp : WorklistText.HaulStopDropOff,
                                           qty: l.Quantity.ToString("N0"), other: l.Place, volume: l.VolumeText, value: l.ValueText));
        }

        if (_item.Planets.Count > 0 && _item.Note.Length > 0)
            rows.Add(new WorklistRowVm(this, ++order, ChildKind.Text, _item.Note));

        // A trip's manifest, first: what to load is what the trip is. A loop's cargo is already
        // listed where it is handled, at its stops. The heading carries the trip's Hauled tick.
        if (HasLines)
        {
            void Lines(IEnumerable<WorklistLine> lines)
            {
                foreach (var l in lines)
                    rows.Add(new WorklistRowVm(this, ++order, ChildKind.Line, PrintLabel.Name(l.TypeId, l.TypeName, l.Print),
                                               typeId: l.TypeId, print: l.Print, qty: l.Quantity.ToString("N0"), other: l.Place,
                                               volume: l.VolumeText, value: l.ValueText));
            }

            // A courier trip's contracts, each with its own tick: they are made one at a time.
            var contracts = _item.Lines.Max(l => l.Contract);
            if (contracts == 0)
            {
                rows.Add(new WorklistRowVm(this, ++order, ChildKind.Heading, WorklistText.ManifestLabel, stop: TripStop(_item.Lines)));
                Lines(_item.Lines);
            }
            else foreach (var contract in _item.Lines.GroupBy(l => l.Contract).OrderBy(g => g.Key))
            {
                rows.Add(new WorklistRowVm(this, ++order, ChildKind.Heading,
                                           string.Format(WorklistText.HaulContractHeading, contract.Key, contracts),
                                           totals: M3(contract.Sum(l => l.Volume)), stop: TripStop([.. contract])));
                Lines(contract);
            }
        }

        // What is waiting on this, and whether this load releases it.
        if (HasWaitingJobs)
        {
            rows.Add(new WorklistRowVm(this, ++order, ChildKind.Heading, WorklistText.WaitingOnThisLabel));
            foreach (var w in WaitingJobs)
                rows.Add(new WorklistRowVm(this, ++order, ChildKind.Line, w.TypeName, typeId: w.TypeId, print: w.Print,
                                           qty: w.UnitsText, other: w.StatusText, otherColor: w.StatusColor, missing: w.Missing));
        }

        return rows;
    }

    /// <summary>
    /// A trip as one stop at its destination, everything on it put down there out of its source,
    /// so ticking it off records it picked up and delivered at once — see
    /// <see cref="WorklistService.MarkHauledAsync"/>.
    ///
    /// <para>A hauling service's trip is ticked off as Contracted instead: handed to a courier,
    /// its cargo recorded with the courier contract — see <see cref="WorklistService.MarkContractedAsync"/>.</para>
    /// </summary>
    private WorklistHaulStop? TripStop(IReadOnlyList<WorklistLine> lines) =>
        _item.Kind == WorklistKind.Haul && !IsLoop && lines.Count > 0
        && _item.LocationId > 0 && _item.DestinationId > 0
            ? new WorklistHaulStop(_item.DestinationId, _item.DestinationName, false,
                  [.. lines.Select(l => new WorklistStopLine(l.TypeId, l.TypeName, l.Quantity, 0,
                                                                   _item.LocationId, _item.LocationName) { Print = l.Print })],
                  [])
            : null;

    /// <summary>Told when this row opens or closes, so its detail rows can be put in or taken out
    /// of the grid without rebuilding it — which would lose the scroll position.</summary>
    internal Action<WorklistRowVm>? ExpansionChanged { get; set; }

    /// <summary>The # column: blank on a detail row, which shares its parent's number.</summary>
    public string SequenceText => IsChild ? "" : Sequence.ToString("N0");

    /// <summary>The kind glyph, which a detail row leaves to its parent.</summary>
    public bool ShowsKindGlyph => !IsChild;

    /// <summary>
    /// This row's place in the default priority order, numbered from one.
    ///
    /// <para>Sorting a column throws that order away, and the ranking is the tool's actual output —
    /// it is not recoverable by sorting on anything else, because it is a blend of readiness,
    /// priority, character and title. Carrying it as a column means sorting on it gets you back.</para>
    /// </summary>
    public int Sequence { get; }

    public string Key           => _item.Key;
    /// <summary>
    /// The task in a few words — and for a haul, how big it is.
    ///
    /// <para>⚠️ Composed here rather than in the generator, which cannot know: volume is priced
    /// from the SDE after the sections are built, so at the moment a haul row is created its own
    /// size is not yet a number. The Volume column carries it too; this puts it where the count
    /// is, because "twelve items" and "how many trips is that" are one question when the answer
    /// decides which ship to undock.</para>
    /// </summary>
    public string Title => _item.Kind != WorklistKind.Haul ? _item.Title
        : string.Join(" · ", new[] { _item.Title, VolumeText, ValueText }.Where(s => s.Length > 0));
    public string Detail        => _item.Detail;
    public string SourceName    => _item.Source;
    public string CharacterName => _item.CharacterName.Length > 0 ? _item.CharacterName : "—";
    public string LocationName  => _item.LocationName;

    // ── Links ─────────────────────────────────────────────────────────────────
    //
    // Every id was already on the item for routing, so nothing new is fetched. A zero means the
    // generator could not route the task — an unrouted item still shows, its name just is not a
    // link. ⚠️ The em dash CharacterName falls back to is not a name, so HasCharacterLink tests
    // the id rather than the displayed text.
    public bool HasCharacterLink => _item.CharacterId > 0 && _item.CharacterName.Length > 0;
    public bool HasLocationLink  => _item.LocationId  > 0 && _item.LocationName.Length  > 0 && !IsPlanet(_item.LocationId);
    public bool HasItemLink      => _item.TypeId      > 0 && _item.TypeName.Length      > 0;

    public void OpenCharacter() =>
        EntityNavigator.Instance.Entity(EntityKind.Pilot, _item.CharacterId);

    /// <summary>⚠️ Station versus structure by int range: SdeStations keys on an int, so an id
    /// above that range cannot be a station. Worklist locations carry no discriminator.</summary>
    public void OpenLocation() => OpenPlace(_item.LocationId);
    public void OpenDestination() => OpenPlace(_item.DestinationId);

    private static void OpenPlace(long id)
    {
        if (id <= 0 || IsPlanet(id)) return;
        // A Planetary Industry haul with several stops in one system is placed at the system.
        if (id is >= 30_000_000 and <= 32_999_999) { EntityNavigator.Instance.System((int)id); return; }
        if (id <= int.MaxValue) EntityNavigator.Instance.Entity(EntityKind.Station, id);
        else                    EntityNavigator.Instance.Structure(id);
    }

    /// <summary>A planet — where a Planetary Industry task happens — has nothing of its own to
    /// open, and taken for a station id it would open the wrong thing.</summary>
    private static bool IsPlanet(long id) => id is >= 40_000_000 and <= 49_999_999;

    public void OpenItem() => EntityNavigator.Instance.Item(_item.TypeId);
    public int    TypeId        => _item.TypeId;

    // ── Icon ──────────────────────────────────────────────────────────────────
    //
    // ⚠️ What the icon shows differs by kind, and each is the thing the row is ABOUT rather than
    // the thing it touches: a buy shows what is being bought, a job shows what it PRODUCES rather
    // than the blueprint or a material, and a corporation project shows what has to be delivered.
    // The generators already carry that type on the item for the name link, so nothing new is
    // looked up — the icon and the link cannot disagree, because they read the same field.

    private Bitmap? _icon;
    public Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }

    /// <summary>
    /// ⚠️ Blueprints have their own pictures, reached by a path segment rather than a parameter:
    /// /bp for an original and /bpc for a copy. The image server refuses a blueprint's /icon. A
    /// print to buy shows the copy, since runs are what is short and runs are bought as copies.
    /// </summary>
    private string IconVariant => _item.Print != PrintKind.None ? PrintLabel.Picture(_item.Print)
                                : _item.TypeImage ?? (_item.TitleTag == "BPO/BPC" ? "bpc" : "icon");

    /// <summary>
    /// Fetches the icon. Cheap after the first time: <see cref="EveImageCache"/> keeps them.
    ///
    /// <para>Awaited by the caller in a batch rather than started in the constructor, so a list
    /// rebuild does not fire several hundred requests from inside a property setter.</para>
    /// </summary>
    public async Task LoadIconAsync()
    {
        // A stop row: the item handled, or nothing on the stop's own heading.
        if (IsChild)
        {
            if (_childTypeId <= 0) return;
            var line = await TypePictureAsync(_childTypeId, _childPrint == PrintKind.None ? "icon" : PrintLabel.Picture(_childPrint));
            if (line is not null) OnUi.Post(() => Icon = line);
            return;
        }

        // The item the task is about, else the image its generator chose for it (WorklistItem.IconUrl).
        var bmp = _item.PictureTypeId > 0              ? await TypePictureAsync(_item.PictureTypeId, _item.TypeImage ?? "icon")
                : _item.TypeId > 0                     ? await TypePictureAsync(_item.TypeId, IconVariant)
                : !string.IsNullOrEmpty(_item.IconUrl) ? await EveImageCache.GetAsync(_item.IconUrl)
                : null;

        if (bmp is not null) OnUi.Post(() => Icon = bmp);
    }

    /// <summary>
    /// A type's picture, and a blueprint's when its icon is refused: a blueprint has none — the
    /// image server answers its /icon with an error — and nothing on a manifest line, or on a row
    /// whose generator did not say, tells a blueprint from anything else. The refusal is kept for
    /// the session (<see cref="EveImageCache"/>), so this costs the one request.
    /// </summary>
    private static async Task<Bitmap?> TypePictureAsync(int typeId, string variant) =>
        await EveImageCache.GetAsync($"https://images.evetech.net/types/{typeId}/{variant}?size=32")
        ?? (variant == "icon" ? await EveImageCache.GetAsync(WorklistIcons.Blueprint(typeId, copy: false)) : null);

    public int    Priority      => _item.Priority;

    /// <summary>How many stopped tasks this one would release. Set for hauls and purchases by
    /// the post-pass in WorklistService — neither generator can see it alone.</summary>
    public int    Unblocks      => _item.Unblocks;
    public string UnblocksText  => _item.Unblocks > 0 ? _item.Unblocks.ToString("N0") : "";

    // TEMPORARY diagnostics: the keys the planner sorted on, in the order it used them.
    public string DbgPriority => _item.PlanSequence == 0 ? _item.Priority.ToString("N0") : _item.SortPriority.ToString("N0");
    public string DbgFinal    => _item.PlanSequence == 0 ? "" : _item.SortBlockedFinal.ToString("N0");
    public string DbgBlocked  => _item.PlanSequence == 0 ? "" : _item.SortBlocked.ToString("N0");
    public string DbgCoverage => _item.PlanSequence == 0 ? "" : $"{_item.SortCoverage * 100:N1}%";
    public string DbgSeq      => _item.PlanSequence == 0 ? "" : _item.PlanSequence.ToString("N0");
    public bool   IsSnoozed     => _item.IsSnoozed;
    public double Value         => _item.Value;
    public double VolumeRaw     => _item.Volume;
    public IndustryPool? Pool   => _item.Pool;

    /// <summary>The kind of doing, as its own scannable column.</summary>
    public string KindText => KindLabel(_item);

    public static string KindLabel(WorklistItem item) => item.Kind switch
    {
        WorklistKind.Buy         => WorklistText.KindBuy,
        // A heading of its own per kind of trip: the loop flown between structures, a run a few
        // gates over and an import from the far side of the map are three different errands.
        WorklistKind.Haul        => item.Lane switch
        {
            HaulLane.InSystem     => WorklistText.KindHaulInSystem,
            HaulLane.Nearby       => WorklistText.KindHaulNearby,
            HaulLane.LongDistance => WorklistText.KindHaulLongDistance,
            _                     => WorklistText.KindHaul,
        },
        WorklistKind.Transfer    => WorklistText.KindTransfer,
        WorklistKind.Refine      => WorklistText.KindRefine,
        WorklistKind.Decompress  => WorklistText.KindDecompress,
        WorklistKind.Job         => WorklistText.KindJob,
        WorklistKind.AssetSafety => WorklistText.KindAssetSafety,
        WorklistKind.SkillQueue  => WorklistText.KindSkillQueue,
        WorklistKind.Pi          => WorklistText.KindPi,
        WorklistKind.Structure   => WorklistText.KindStructure,
        _                        => WorklistText.KindCorpProject,
    };

    /// <summary>
    /// What kind of work this is, at a glance, before the row is read.
    ///
    /// <para>⚠️ Drawn rather than fetched. EVE's image server serves types, characters and corps —
    /// there is no endpoint for "manufacturing" or "reaction", and the client's own activity icons
    /// are CCP's art rather than ours to redistribute. These are simple shapes on the same 16-unit
    /// grid, which also means they stay crisp at row height and take their colour from the theme
    /// instead of arriving as a fixed-colour bitmap.</para>
    ///
    /// <para>A job is split by the slot pool it occupies, because "run a reaction" and "copy a
    /// blueprint" are different errands in different places — the distinction the group header
    /// alone cannot make once the list is sorted by anything else.</para>
    /// </summary>
    public string KindGlyph => (_item.Kind, _item.Pool) switch
    {
        // Cart: something to acquire.
        (WorklistKind.Buy, _) =>
            "M2,3 H4.5 L6.5,10.5 H13 L14.5,5.5 H5.5 M7,13 A1,1 0 1,0 7,12.9 M12,13 A1,1 0 1,0 12,12.9",

        // Arrow between two points: something to move.
        (WorklistKind.Haul, _) =>
            "M2,8 H11 M8.5,5 L12,8 L8.5,11 M13.5,4 V12",

        // Two arrows passing each other: from one owner's hands to another's, in one place.
        (WorklistKind.Transfer, _) =>
            "M2,5.5 H12 M9.5,3 L12.5,5.5 L9.5,8 M14,10.5 H4 M6.5,8 L3.5,10.5 L6.5,13",

        // A rock breaking into pieces: reprocessing.
        (WorklistKind.Refine, _) =>
            "M8,1.5 L13,4.5 V10 L8,13.5 L3,10 V4.5 Z M3,4.5 L8,7.5 L13,4.5 M8,7.5 V13.5",

        // Opening outward: decompression.
        (WorklistKind.Decompress, _) =>
            "M4,7 H2 M12,7 H14 M4,9.5 H2 M12,9.5 H14 M5.5,3.5 L8,1.5 L10.5,3.5 " +
            "M5,6 H11 V11 H5 Z",

        // The Industry Jobs grid's marks (IndustryGlyphs), by slot pool rather than activity: the
        // flask stands for copying, invention and research together, which share the science slots.
        (WorklistKind.Job, IndustryPool.Manufacturing) => IndustryGlyphs.Manufacturing,
        (WorklistKind.Job, IndustryPool.Reaction)      => IndustryGlyphs.Reaction,
        (WorklistKind.Job, IndustryPool.Science)       => IndustryGlyphs.Science,
        (WorklistKind.Job, _)                          => IndustryGlyphs.Unknown,

        // Flag: a corp project.
        (WorklistKind.CorpProject, _) =>
            "M4,2 V14 M4,3 H13 L10.5,6 L13,9 H4",

        // Shield: asset safety.
        (WorklistKind.AssetSafety, _) =>
            "M8,2 L13.5,4 V8 C13.5,11 11,13.2 8,14 C5,13.2 2.5,11 2.5,8 V4 Z",

        // A ringed planet: Planetary Industry.
        (WorklistKind.Pi, _) =>
            "M8,4 A4,4 0 1,0 8,12 A4,4 0 1,0 8,4 M1.5,10.5 C0.5,12.5 5,11.5 8.5,9.5 C12,7.5 15.5,4.5 14.5,3.8",

        // A tower on a base: a corporation structure.
        (WorklistKind.Structure, _) =>
            "M2,14 H14 M4,14 V9 H12 V14 M6,9 V4 H10 V9 M8,4 V1.5",

        // Rising bars: a skill queue.
        _ => "M3,13 V9.5 M6.5,13 V7 M10,13 V4.5 M13.5,13 V2",
    };

    /// <summary>
    /// What the glyph column sorts on: the same distinction the glyph draws, so rows showing the
    /// same icon land together.
    ///
    /// <para><see cref="KindRank"/> alone would scatter the three job icons, since it cannot see
    /// the pool. Kind leads so the order stays the enum's — buy, haul, job, and so on — with jobs
    /// sub-ordered manufacturing, reaction, science.</para>
    /// </summary>
    public int KindSort => (int)_item.Kind * 10 + _item.Pool switch
    {
        IndustryPool.Manufacturing => 1,
        IndustryPool.Reaction      => 2,
        IndustryPool.Science       => 3,
        _                          => 0,
    };

    /// <summary>Names the glyph, since a shape at row height can only hint.</summary>
    public string KindGlyphTip => (_item.Kind, _item.Pool) switch
    {
        (WorklistKind.Buy,  _)                        => WorklistText.KindBuy,
        (WorklistKind.Haul, _)                        => WorklistText.KindHaul,
        (WorklistKind.Transfer, _)                    => WorklistText.KindTipTransfer,
        (WorklistKind.Refine, _)                      => WorklistText.KindTipRefine,
        (WorklistKind.Decompress, _)                  => WorklistText.KindTipDecompress,
        (WorklistKind.Job, IndustryPool.Manufacturing) => WorklistText.KindTipManufacturing,
        (WorklistKind.Job, IndustryPool.Reaction)      => WorklistText.KindTipReaction,
        (WorklistKind.Job, IndustryPool.Science)       => WorklistText.KindTipScience,
        (WorklistKind.Job, _)                          => WorklistText.KindTipIndustry,
        (WorklistKind.CorpProject, _)                  => WorklistText.KindTipCorpProject,
        (WorklistKind.AssetSafety, _)                  => WorklistText.KindTipAssetSafety,
        (WorklistKind.Pi, _)                           => WorklistText.KindTipPi,
        (WorklistKind.Structure, _)                    => WorklistText.KindTipStructure,
        _                                              => WorklistText.KindTipSkillQueue,
    };

    /// <summary>
    /// The print the job was planned against — "ME9 TE20" — or blank.
    ///
    /// <para>One string rather than two labels: the row's panel spaces its children eight pixels
    /// apart, which would read as two separate facts when the pair is how a blueprint is described
    /// everywhere else.</para>
    ///
    /// <para>⚠️ Manufacturing only. A reaction formula has no efficiency to speak of and a copy or
    /// invention job does not consume by it, so both figures would be a meaningless "ME0 TE0" on
    /// every one of those rows.</para>
    /// </summary>
    public string BlueprintMeText =>
        _item.Pool == IndustryPool.Manufacturing && _item.BlueprintMe is { } me
            ? string.Format(WorklistText.BlueprintMeTe, me, _item.BlueprintTe ?? 0)
            : "";

    public bool HasBlueprintMe => BlueprintMeText.Length > 0;

    /// <summary>Only a haul has a far end.</summary>
    public string DestinationName => _item.DestinationName;

    /// <summary>
    /// Rounded to whole cubic metres above a thousand — nobody loads a hauler to the decimal, and
    /// the column is read to judge how many trips it is.
    /// </summary>
    public string VolumeText => IsChild ? _childVolume
        : _item.Volume <= 0 ? ""
        : _item.Volume >= 1000 ? $"{_item.Volume:N0} m³"
        : $"{_item.Volume:N1} m³";

    /// <summary>⚠️ Not for a loop: its stops list the same cargo where it is actually handled,
    /// and a manifest beside them would be the whole load stated twice.</summary>
    public bool HasLines => _item.Lines.Count > 0 && !IsLoop && _item.Planets.Count == 0 && !IsChild;

    /// <summary>An in-system loop: one errand of several stops rather than one trip.</summary>
    public bool IsLoop => _item.Stops.Count > 0;

    /// <summary>The stopped jobs waiting on something this haul carries.</summary>
    private IReadOnlyList<WorklistWaitingJobVm>? _waiting;
    public IReadOnlyList<WorklistWaitingJobVm> WaitingJobs =>
        _waiting ??= [.. _item.WaitingJobs
            // Same item, same verdict, one line. Several jobs can be behind one print, and the
            // reader wants to know what is waiting and how much of it, not to count rows.
            // ⚠️ And the same things missing: a merged line's tooltip adds its jobs' lists up, and
            // jobs lacking different things under one "needs 1 more item" would list two.
            .GroupBy(w => (w.TypeId, w.StatusText,
                           Lacks: string.Join(',', w.MissingLines.Select(l => l.TypeId).Order())))
            .Select(g => new WorklistWaitingJobVm(g.First(), g.Count(),
                [.. g.SelectMany(w => w.MissingLines)
                     .GroupBy(l => l.TypeId)
                     .Select(l => l.First() with { Quantity = l.Sum(x => x.Quantity), Volume = l.Sum(x => x.Volume) })
                     .OrderByDescending(l => l.Volume).ThenBy(l => l.TypeName)],
                g.Sum(w => w.Units)))];
    public bool HasWaitingJobs => _item.WaitingJobs.Count > 0;

    /// <summary>Whether the row has anything to open. Not hauls only any more: a job lists what
    /// waits on its output, and a purchase lists what it would release.</summary>
    /// <summary>⚠️ HasDetail counts. Every task has a reason it is on the list — the level it
    /// fills, the bid it is behind, the orders behind that — and a purchase with nothing waiting
    /// on it still has one. Gating on cargo and waiting jobs left those rows unopenable while
    /// their neighbours opened, which reads as missing data rather than as no data.</summary>
    public bool CanExpand => !IsChild && (HasLines || IsLoop || HasWaitingJobs || (HasDetail && !IsHaul));
    public bool HasDetail => _item.Detail.Length > 0;

    /// <summary>
    /// Whether the manifest is showing. Collapsed by default and toggled by the row's own +/−,
    /// rather than following selection: a reader clicks a row to work on it as often as to look
    /// inside it, and having the manifest open and close underneath that click moves the list.
    /// </summary>
    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(ExpandGlyph));
            ExpansionChanged?.Invoke(this);
        }
    }

    public string ExpandGlyph => _isExpanded ? "−" : "+";

    /// <summary>Startable now — what the Overview lists, whatever the tool is filtered to.</summary>
    public bool IsReady => _item.Readiness == WorklistReadiness.Ready;

    public string ReadinessText => _item.Readiness switch
    {
        WorklistReadiness.Ready   => WorklistText.StateReady,
        WorklistReadiness.Blocked => WorklistText.StateBlocked,
        // Named for what it waits on, which is what the summary above the list counts.
        _                         => _item.Stop == WorklistStop.NoSlot ? WorklistText.TopNoSlot : WorklistText.StateWaiting,
    };

    // Which shape the row draws in. A DataGrid has one column set for every row, so per-type
    // presentation has to happen inside the cell — one panel per kind, only one of them visible.
    // Selection by kind rather than by CLR type because every row is the same class; splitting the
    // view model per kind would mean four near-identical types to keep in step.
    // ⚠️ Each false on a stop row, which carries its loop's item: the stop draws its own content.
    public bool IsHaul  => !IsChild && _item.Kind == WorklistKind.Haul;
    public bool IsJob   => !IsChild && _item.Kind == WorklistKind.Job;
    public bool IsBuy   => !IsChild && _item.Kind == WorklistKind.Buy;
    /// <summary>Reprocessing and decompressing share a shape: what to do, and the one station to
    /// do it at.</summary>
    public bool IsRefining => !IsChild && _item.Kind is WorklistKind.Refine or WorklistKind.Decompress;

    public bool IsOther => !IsChild && !IsHaul && !IsJob && !IsBuy && !IsRefining;

    /// <summary>Source and destination as one phrase, since a haul is the pairing rather than two
    /// independent facts.</summary>
    /// <summary>
    /// What the Task cell actually reads as, for sorting on it.
    ///
    /// <para>⚠️ The cell shows a different thing per kind — a haul shows its route, everything else
    /// its title — so sorting on Title alone rearranged haul rows by text the user could not see.
    /// Sorting has to follow what is on screen or it looks random.</para>
    /// </summary>
    public string TaskSortText => _parent is { } loop ? loop.TaskSortText : IsHaul ? RouteText : Title;

    /// <summary>A trip's two ends; a loop's first stop, since it has no single far end.</summary>
    public string RouteText => IsLoop
        ? string.Format(WorklistText.HaulLoopRoute, _item.LocationName)
        : $"{_item.LocationName}  →  {_item.DestinationName}";

    /// <summary>
    /// How the haul's lane will make the trip: the method and the gates for a trip between
    /// systems, then the ship and how many loads the cargo comes to.
    ///
    /// <para>The load count is the volume over the hold, rounded up, shared between the lane's
    /// pilots when there are several. Left out when either is unknown — a hauling service, a
    /// pilot in a capsule, a lane with no pilot set — rather than guessed.</para>
    /// </summary>
    public string HaulPlanText
    {
        get
        {
            if (!IsHaul) return "";

            // Who flies it first: with two pilots sharing a system, which loop is whose is the
            // first thing to know.
            var parts = new List<string>();
            if (_item.CharacterName.Length > 0) parts.Add(_item.CharacterName);

            if (_item.Lane != HaulLane.InSystem)
            {
                parts.Add(HaulLaneText.Method(_item.HaulMethod));
                parts.Add(_item.HaulJumps > 0 ? string.Format(WorklistText.HaulJumps, _item.HaulJumps)
                                              : WorklistText.HaulNoGateRoute);
            }

            // The hold beside the hull: what the trip was sized with, so a plan that looks short of
            // room can be checked against the game at a glance.
            if (_item.HaulShipName.Length > 0)
                parts.Add(_item.HaulCapacity > 0
                    ? string.Format(WorklistText.HaulShipHold, SdeNames.Type(_item.HaulShipTypeId, _item.HaulShipName), _item.HaulCapacity)
                    : SdeNames.Type(_item.HaulShipTypeId, _item.HaulShipName));

            // A loop says how long it is and how often it turns round; its loads are in its stops.
            if (IsLoop)
            {
                parts.Add(string.Format(WorklistText.HaulLoopStops, _item.Stops.Count));
                if (_item.LoopTurns > 0) parts.Add(string.Format(WorklistText.HaulLoopTurns, _item.LoopTurns));
            }
            else if (_item.HaulCapacity > 0 && _item.Volume > 0)
            {
                var loads = (int)Math.Ceiling(_item.Volume / _item.HaulCapacity);

                // Shared only when there is more than one load to share, and among no more pilots
                // than there are loads: one load is one pilot's trip however many are listed.
                var pilots = Math.Min(_item.HaulPilots, loads);
                parts.Add(pilots > 1
                    ? string.Format(WorklistText.HaulLoadsShared, loads, pilots,
                                    (int)Math.Ceiling(loads / (double)pilots))
                    : string.Format(WorklistText.HaulLoads, loads));
            }

            return string.Join(" · ", parts);
        }
    }

    public bool HasHaulPlan => HaulPlanText.Length > 0;

    /// <summary>What the task is worth — the goods hauled, the purchase, the job's output.
    ///
    /// <para>Blank rather than zero when unpriced. Science jobs are the case that matters: a
    /// blueprint copy has no stored value per ME level, so the honest answer is nothing at all
    /// rather than a confident 0 ISK.</para></summary>
    public string ValueText => IsChild ? _childValue : _item.Value > 0 ? IskText.Short(_item.Value) : "";

    /// <summary>
    /// Everything the row knows that is not worth a line of its own, gathered for one tooltip.
    ///
    /// <para>The detail runs to a paragraph on a buy — what it feeds, what is on hand, what is on
    /// order — which is genuinely useful and genuinely not wanted on 141 rows at once. Behind a
    /// marker it costs a hover for the reader who wants it and nothing for the reader who does
    /// not.</para>
    /// </summary>
    public string DetailTip
    {
        get
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(_item.Detail)) parts.Add(_item.Detail);
            if (HasNote)   parts.Add(Note);
            if (IsSnoozed) parts.Add(SnoozeText);
            return string.Join("\n\n", parts);
        }
    }

    public bool HasDetailTip => !IsChild && DetailTip.Length > 0;

    /// <summary>
    /// The same, laid out to be read: a line a sentence, a heading's parts indented under it, and
    /// each item it names drawn with its picture. See <see cref="DetailText"/>.
    /// </summary>
    public IReadOnlyList<DetailLine> DetailLines => _detailLines ??= DetailText.Build(
        [_item.MarkedDetail, _item.MarkedBlockedBy, IsSnoozed ? SnoozeText : ""]);
    private IReadOnlyList<DetailLine>? _detailLines;

    /// <summary>⚠️ Light, as the row's other text is: the readiness colour it wore was near
    /// invisible on a dark theme. Red where a note is attached, the case worth noticing.</summary>
    public IBrush InfoColor => HasNote ? Palette.Bad : Palette.TextMuted;

    /// <summary>
    /// Where this row's task sits in the group order — the declaration order of
    /// <see cref="WorklistKind"/>, which is the one place to change it.
    ///
    /// <para>Sorted on rather than <see cref="KindText"/> so the groups do not fall into
    /// alphabetical order, which would put Buy before Haul for no reason a reader could name.</para>
    ///
    /// <para>Hauls split by lane within their place, in system first.</para>
    /// </summary>
    public int KindRank => (int)_item.Kind * 10 + (int)_item.Lane;

    /// <summary>
    /// The row's leading edge bar.
    ///
    /// <para>⚠️ Ready is deliberately dim — near the row background rather than the green
    /// <see cref="ReadinessColor"/> uses for text. Ready is the overwhelming majority and the
    /// normal case, and a full-strength bar on all of it would restate the noise the State column
    /// was removed for. Blocked and waiting keep their full colour, so the eye lands on the rows
    /// that want something, and the rail still reads as continuous down the list.</para>
    /// </summary>
    public IBrush ReadinessBarColor => _item.Readiness switch
    {
        WorklistReadiness.Ready   => Palette.GoodSurface,
        WorklistReadiness.Blocked => Palette.Bad,
        _                         => Palette.Accent,
    };

    public IBrush ReadinessColor => _item.Readiness switch
    {
        WorklistReadiness.Ready   => Palette.Good,
        WorklistReadiness.Blocked => Palette.Bad,
        _                         => Palette.Accent,
    };

    /// <summary>Blocked items say what is in the way; the rest carry their own detail.</summary>
    public string Note => _item.BlockedBy.Length > 0 ? _item.BlockedBy : "";

    public bool HasNote => Note.Length > 0;

    /// <summary>How long this has been asking to be done — the thing a regenerated list would
    /// otherwise lose on every refresh.</summary>
    public string AgeText => _item.FirstSeenAt is { } f ? Ago(f) : "";

    /// <summary>How stale the data behind the suggestion is. Shown so the player does not act
    /// on an hour-old order book without knowing it.</summary>
    public string DataAgeText => _item.DataAsOf is { } d ? string.Format(WorklistText.DataAge, Ago(d)) : "";

    public string SnoozeText => _item.SnoozedUntil is { } s && s > AppClock.UtcNow
        ? string.Format(WorklistText.SnoozedUntil, s.ToLocalTime())
        : "";

    private static string Ago(DateTimeOffset t)
    {
        var d = AppClock.UtcNow - t;
        if (d.TotalMinutes <  1) return WorklistText.AgoJustNow;
        if (d.TotalHours   <  1) return string.Format(WorklistText.AgoMinutes, (int)d.TotalMinutes);
        if (d.TotalDays    <  1) return string.Format(WorklistText.AgoHours, (int)d.TotalHours);
        return string.Format(WorklistText.AgoDays, (int)d.TotalDays);
    }
}

/// <summary>
/// One station's need for one item on the Station Needs grid.
///
/// <para>Formatted text alongside the raw value each column sorts on, so the grid orders by
/// quantity rather than by the digits of a thousands-separated string.</para>
/// </summary>
/// <summary>A slot pool, how hard it is being pushed, and what would buy more of it.</summary>
public sealed class SlotPressureRowVm(SlotPressure p)
{
    public string Pool => p.Pool switch
    {
        IndustryPool.Manufacturing => WorklistText.PoolManufacturing,
        IndustryPool.Reaction      => WorklistText.PoolReaction,
        _                          => WorklistText.PoolScience,
    };
    public string Capacity => p.Capacity.ToString("N0");
    public string InUse    => p.InUse.ToString("N0");
    public string Free     => p.Free.ToString("N0");
    public string Waiting  => p.Waiting > 0 ? p.Waiting.ToString("N0") : "";
    public string Blocked  => p.Blocked > 0 ? p.Blocked.ToString("N0") : "";
    public string Utilised => $"{p.Utilised:N0}%";

    /// <summary>Amber only where work is actually queued behind a full pool.</summary>
    public IBrush UtilisedColor => p.IsBottleneck ? Palette.Accent : p.Utilised >= 90 ? Palette.TextMuted : Palette.TextDim;

    public bool IsBottleneck => p.IsBottleneck;

    /// <summary>
    /// ⚠️ Leads with time, not with free slots. Ten idle slots against two hundred waiting jobs
    /// is a bottleneck, and a headline that opened with the ten would read as though there were
    /// room — while "eleven weeks to catch up" is the fact somebody can act on.
    /// </summary>
    public string Headline => p.IsBottleneck
        ? string.Format(WorklistText.SlotsQueued, p.Waiting, p.ClearDays, p.Capacity, p.ThroughputPerDay)
        : p.Capacity == 0
            ? NoCharacterFor(p.Pool)
            : string.Format(WorklistText.SlotsNothingQueued, p.Free, p.Capacity);

    /// <summary>A sentence per pool rather than the pool's name dropped into one: other languages
    /// may need the name in a different form, or in a different place.</summary>
    private static string NoCharacterFor(IndustryPool pool) => pool switch
    {
        IndustryPool.Manufacturing => WorklistText.SlotsNoCharacterManufacturing,
        IndustryPool.Reaction      => WorklistText.SlotsNoCharacterReaction,
        _                          => WorklistText.SlotsNoCharacterScience,
    };

    /// <summary>
    /// How long the queue takes to work off at the bandwidth on hand.
    ///
    /// <para>⚠️ Days, not slots. A backlog is not a shopping list — five hundred waiting jobs
    /// accumulated while throughput sat under demand, and the question is how long catching up
    /// takes, not how many slots would start everything at once.</para>
    /// </summary>
    public string ClearDays => !p.IsBottleneck ? ""
                             : double.IsInfinity(p.ClearDays) ? "—"
                             : string.Format(WorklistText.DaysN0, p.ClearDays);

    public string Throughput => p.JobsDone == 0 ? ""
                              : string.Format(WorklistText.PerDayN1, p.ThroughputPerDay);

    public string AvgJob => p.AvgJobDays <= 0 ? ""
                          : p.AvgJobDays >= 1 ? string.Format(WorklistText.DaysN1, p.AvgJobDays)
                          : string.Format(WorklistText.HoursN1, p.AvgJobDays * 24);

    public IReadOnlyList<SlotRemedy> Remedies => p.Remedies;
}
/// <summary>
/// A material the pipeline keeps running out of.
///
/// <para>Every figure is a rate or the days a rate implies: a stock number on its own cannot say
/// whether a buffer is the right size.</para>
/// </summary>
/// <summary>One line of the expanded contention row.</summary>
public sealed class ShortageTaskRowVm : ReactiveObject
{
    private readonly ShortageTask t;

    public ShortageTaskRowVm(ShortageTask task)
    {
        t = task;
        _ = ItemIcons.LoadAsync(t.TypeId, b => Icon = b, t.Print);
    }

    private Avalonia.Media.Imaging.Bitmap? _icon;
    public Avalonia.Media.Imaging.Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }

    /// <summary>⚠️ The SLOT, not the arrival. Reserved from the first measure so the picture
    /// landing later cannot change the size of a row the grid has already sized.</summary>
    public bool HasIcon => t.TypeId > 0;

    public string Title => t.Title;
    public string Why   => t.Why;

    /// <summary>
    /// The task's state as a word.
    ///
    /// <para>⚠️ <see cref="ShortageTask.State"/> is a key here, not text: a readiness name or
    /// "Running", from the services that build these rows. The label comes from the resources and
    /// <see cref="StateColor"/> keys on the same value, so a translated label cannot lose its
    /// colour. Anything else (a count of stops) is shown as the service wrote it.</para>
    /// </summary>
    public string State => t.State switch
    {
        nameof(WorklistReadiness.Ready)   => WorklistText.StateReady,
        nameof(WorklistReadiness.Blocked) => WorklistText.StateBlocked,
        nameof(WorklistReadiness.Waiting) => WorklistText.StateWaiting,
        "Running"                         => WorklistText.StateRunning,
        _                                 => t.State,
    };

    /// <summary>What this task makes, as the screen names it. Blank on an installed job, whose
    /// title says it already.</summary>
    public string Item => SdeNames.Type(t.TypeId, t.TypeName);

    /// <summary>Indented by how far down the chain it sits, so the hops read as a shape rather
    /// than as a column of numbers.</summary>
    public Avalonia.Thickness Indent => new(t.Hop > 0 ? t.Hop * 14 : 0, 0, 0, 0);

    /// <summary>Where it sits: directly short of the material, behind something that is, or
    /// making the material itself.</summary>
    public string Role => t.Role == "Hauling" ? WorklistText.RoleTrip
                        : t.Role == "Needs"   ? WorklistText.RoleNeeds
                        : t.Role == "Using"  ? WorklistText.RoleUsesIt
                        : t.Role == "Making" ? WorklistText.RoleMakesIt
                        : t.Hop == 0         ? WorklistText.RoleNeedsIt
                        :                      string.Format(WorklistText.RoleBehind, t.Hop);

    public IBrush StateColor => t.State switch
    {
        nameof(WorklistReadiness.Blocked) => Palette.Bad,
        nameof(WorklistReadiness.Waiting) => Palette.Accent,
        "Running"                         => Palette.Good,
        nameof(WorklistReadiness.Ready)   => Palette.Good,
        _                                 => Palette.TextMuted,
    };
}

public sealed class ItemShortageRowVm : ReactiveObject, IExpandableRow, IFamilyRow
{
    // ── Its suggestion and its tasks, as rows of their own ────────────────────
    //
    // See IFamilyRow for why rows and why one height. The suggestion shows on one line in the
    // row; opening it gives the whole of it, a sentence to a row, and then the tasks behind the
    // counts. A child row carries its parent's figures, so it sorts with it.

    private readonly ItemShortageRowVm? _parent;

    /// <summary>On a task row, the task.</summary>
    public ShortageTaskRowVm? ChildTask { get; }

    /// <summary>On a suggestion row, its sentence.</summary>
    public string ChildText { get; } = "";

    private ItemShortageRowVm(ItemShortageRowVm parent, ShortageTaskRowVm? task, string text, int childOrder)
    {
        s         = parent.s;
        _parent     = parent;
        ChildTask   = task;
        ChildText   = text;
        FamilyOrder = parent.FamilyOrder;
        ChildOrder  = childOrder;
        Tasks       = [];
    }

    public bool IsChild     => _parent is not null;
    public bool IsChildTask => ChildTask is not null;
    public bool IsChildText => IsChild && ChildTask is null;
    public bool IsParent    => !IsChild;
    public int  FamilyOrder { get; }
    public int  ChildOrder  { get; }

    /// <summary>Told when this row opens or closes, so its rows go into the grid under it.</summary>
    internal Action<ItemShortageRowVm>? ExpansionChanged { get; set; }

    private IReadOnlyList<ItemShortageRowVm>? _children;
    public IReadOnlyList<ItemShortageRowVm> Children => _children ??= BuildChildren();

    private IReadOnlyList<ItemShortageRowVm> BuildChildren()
    {
        if (IsChild) return [];
        var rows  = new List<ItemShortageRowVm>();
        var order = 0;
        foreach (var sentence in FamilyRows.Sentences(Advice)) rows.Add(new ItemShortageRowVm(this, null, sentence, ++order));
        foreach (var task in Tasks) rows.Add(new ItemShortageRowVm(this, task, "", ++order));
        return rows;
    }

    /// <summary>Something to open: tasks, or a suggestion longer than its one line.</summary>
    public bool CanExpand => !IsChild && (HasTasks || Advice.Length > 0);

    /// <summary>Identifies this row across a rebuild, so a refresh does not close it.</summary>
    public string ExpandKey => s.TypeId.ToString();

    private readonly ItemShortage s;

    /// <param name="order">Its place in the list as built, which its rows share.</param>
    public ItemShortageRowVm(ItemShortage shortage, int order = 0)
    {
        s           = shortage;
        FamilyOrder = order;
        Tasks = [.. (s.Tasks ?? []).Select(t => new ShortageTaskRowVm(t))];
        _ = ItemIcons.LoadAsync(s.TypeId, b => Icon = b, s.Print);
    }

    private Avalonia.Media.Imaging.Bitmap? _icon;
    public Avalonia.Media.Imaging.Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }

    private bool _isExpanded;

    /// <summary>Whether the task list is open. Lives on the item, not the row, so the
    /// glyph stays right when the grid recycles rows during a scroll.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(Glyph));
            ExpansionChanged?.Invoke(this);
        }
    }

    public string Glyph => !CanExpand ? "" : _isExpanded ? "▾" : "▸";

    public string Item      => PrintLabel.Name(s.TypeId, s.Name, s.Print);
    public string Used      => string.Format(WorklistText.PerDayN1, s.UsedPerDay);
    public string Made      => s.Buildable ? string.Format(WorklistText.PerDayN1, s.MadePerDay) : "—";
    public string Level     => s.Level > 0 ? s.Level.ToString("N0") : "";
    public string OnHand    => s.OnHand.ToString("N0");

    /// <summary>What the work on the list actually wants — on hand plus what it fell short by.</summary>
    public string Need      => s.Need > s.OnHand ? s.Need.ToString("N0") : "";

    /// <summary>⚠️ Red once the work needs more than exists: a level being met is beside the
    /// point when the demand in front of it is larger than the level.</summary>
    public IBrush NeedColor => s.Need > s.OnHand ? Palette.Bad : Palette.TextDim;

    /// <summary>
    /// Tasks this shortage is holding up, its own consumers and everything stopped behind them.
    ///
    /// <para>Two columns until it was clear neither was worth reading alone. One counted tasks
    /// directly short of it, the other counted TYPES that could consume it anywhere in the recipe
    /// tree — which said a Leviathan waits on this whether or not anyone is building one.</para>
    /// </summary>
    public string Blocking => s.StalledTasks > 0 ? s.StalledTasks.ToString("N0") : "";

    // What is refilling it. Zeros are left blank: a column of noughts reads as data.
    public string MakeRunning => s.MakingRunning > 0 ? s.MakingRunning.ToString("N0") : "";
    public string MakeReady   => s.MakingReady   > 0 ? s.MakingReady  .ToString("N0") : "";
    public string MakeWaiting => s.MakingWaiting > 0 ? s.MakingWaiting.ToString("N0") : "";
    public string MakeBlocked => s.MakingBlocked > 0 ? s.MakingBlocked.ToString("N0") : "";

    /// <summary>Red where the thing that is short has nothing arriving to refill it.</summary>
    public IBrush MakeBlockedColor =>
        s.MakingBlocked > 0 && s.MakingRunning == 0 && s.MakingReady == 0 ? Palette.Bad : Palette.TextDim;
    /// <summary>
    /// The tasks behind the counts, shown by expanding the row.
    ///
    /// <para>A count nobody can take apart is a count nobody can act on: "Blocking 4" becomes
    /// useful at the moment it can be read as four named tasks.</para>
    /// </summary>
    public IReadOnlyList<ShortageTaskRowVm> Tasks { get; }

    public bool HasTasks => !IsChild && s.Tasks is { Count: > 0 };

    /// <summary>
    /// The verdict as shown.
    ///
    /// <para>⚠️ <see cref="ItemShortage.Verdict"/> is the service's key as much as its text — it
    /// switches on it for the advice, and <see cref="VerdictColor"/> keys on it here. So what is
    /// shown comes from the resources while the colour stays on the service's word, and a
    /// translated label cannot lose its colour. A verdict not listed shows as the service wrote
    /// it.</para>
    /// </summary>
    public string Verdict => s.Verdict switch
    {
        "Buy now"        => WorklistText.ContentionVerdictBuyNow,
        "On order"       => WorklistText.ContentionVerdictOnOrder,
        "Buffer spent"   => WorklistText.ContentionVerdictBufferSpent,
        "Blocked"        => WorklistText.ContentionVerdictBlocked,
        "Level too low"  => WorklistText.ContentionVerdictLevelTooLow,
        "No buffer"      => WorklistText.ContentionVerdictNoBuffer,
        "Not the shelf"  => WorklistText.ContentionVerdictNotTheShelf,
        "Making too few" => WorklistText.ContentionVerdictMakingTooFew,
        "Buy"            => WorklistText.ContentionVerdictBuy,
        "Buffer thin"    => WorklistText.ContentionVerdictBufferThin,
        "No level set"   => WorklistText.ContentionVerdictNoLevelSet,
        "Wave"           => WorklistText.ContentionVerdictWave,
        "Holding"        => WorklistText.ContentionVerdictHolding,
        _                => s.Verdict,
    };

    public string Advice    => s.Advice;

    /// <summary>Days the level covers at the current draw. The number a buffer is judged on.</summary>
    public string Cover => s.Level <= 0 ? "—"
                         : double.IsInfinity(s.DaysOfCover) ? "—"
                         : string.Format(WorklistText.DaysN0, s.DaysOfCover);

    /// <summary>Made per unit consumed. Under 1.0 and the shelf drains however full it looks.</summary>
    public string Balance => !s.Buildable ? "—" : $"{s.Balance:N2}×";

    /// <summary>⚠️ Amber, not red, during a wave — a deficit while a big order passes
    /// through is expected, and absorbing it is what the buffer is for.</summary>
    public IBrush BalanceColor => !s.Buildable             ? Palette.TextDim
                                : s.IsDraining && s.IsWave ? Palette.Accent
                                : s.IsDraining             ? Palette.Bad
                                : Palette.Good;

    /// <summary>How much harder than usual this is being drawn on right now.</summary>
    public string Surge => s.Surge >= 1.2 ? $"{s.Surge:N1}×" : "";

    public IBrush VerdictColor => s.Verdict switch
    {
        "Buy now"        => Palette.Bad,
        "On order"       => Palette.Good,
        "Buffer spent"   => Palette.Bad,
        "Blocked"        => Palette.Bad,
        "Level too low"  => Palette.Bad,
        "No buffer"      => Palette.Bad,
        "Not the shelf"  => Palette.TextMuted,
        "Making too few" => Palette.Accent,
        "Buy"            => Palette.Info,
        "Buffer thin"    => Palette.Accent,
        "No level set"   => Palette.Accent,
        "Wave"           => Palette.TextMuted,
        _                => Palette.TextDim,
    };

    /// <summary>⚠️ Marks a rate that is itself throttled by the shortage being measured.</summary>

    public bool HasLink => !IsChild && s.TypeId > 0;
    public bool ShowsPlainItem => !IsChild && !HasLink;
    public void Open()  => s.OpenItem();

    // ── What the columns sort by: the numbers, not the text (see PrintPressureRowVm) ──
    public double  UsedSort        => s.UsedPerDay;
    public double  MadeSort        => s.Buildable ? s.MadePerDay : -1;
    public double  BalanceSort     => s.Buildable ? s.Balance : -1;
    public double  LevelSort       => Math.Max(0, (double)s.Level);
    public double  OnHandSort      => s.OnHand;
    public double  NeedSort        => s.Need > s.OnHand ? s.Need : 0;
    /// <summary>A "—" (no level, or nothing drawn) sorts after every real number of days.</summary>
    public double  CoverSort       => s.Level <= 0 || double.IsInfinity(s.DaysOfCover) ? double.MaxValue : s.DaysOfCover;
    public double  SurgeSort       => s.Surge >= 1.2 ? s.Surge : 0;
    public int     BlockingSort    => s.StalledTasks;
    public int     MakeRunningSort => s.MakingRunning;
    public int     MakeReadySort   => s.MakingReady;
    public int     MakeWaitingSort => s.MakingWaiting;
    public int     MakeBlockedSort => s.MakingBlocked;
}

/// <summary>
/// A product whose blueprint count is the ceiling on how fast it can be made.
///
/// <para>Everything here is a rate. "Two prints" says nothing on its own; "two prints turning out
/// 0.28 a day against 0.81 a day consumed" says what to buy.</para>
/// </summary>
/// <summary>One finding on the Summary tab. Prose, so there is almost nothing to format.</summary>
/// <summary>One line of a summary finding, with the item it names.</summary>
/// <summary>
/// One entry in a row's "waiting on this" panel, with the item's picture.
///
/// <para>⚠️ A view model rather than a property on WorklistWaitingJob, for the same reason the
/// manifest lines needed one: that is an immutable record rebuilt on every refresh, and an icon
/// arrives asynchronously and has to raise a change when it does.</para>
/// </summary>
public sealed class WorklistWaitingJobVm : ReactiveObject
{
    private readonly WorklistWaitingJob _w;
    private readonly int _count;

    public string UnitsText { get; }

    public WorklistWaitingJobVm(WorklistWaitingJob w, int count = 1, IReadOnlyList<WorklistLine>? missing = null, long units = 0)
    {
        _w     = w;
        _count = count;
        UnitsText = units > 0 ? units.ToString("N0") : "";
        Missing = missing ?? w.MissingLines;
        _ = ItemIcons.LoadAsync(w.TypeId, b => Icon = b, w.Print);
    }

    /// <summary>
    /// ⚠️ The product and a count, not one line per job. Twenty Fullerides jobs queued behind the
    /// same print listed twenty identical rows saying the same thing — a wall of text that told
    /// the reader nothing the first line had not, and made the expanded row taller than the grid.
    /// </summary>
    public string TypeName => _count > 1 ? $"{Shown} × {_count:N0}" : Shown;
    public int    TypeId      => _w.TypeId;
    public string StatusText  => _w.StatusText;
    public string StatusTip   => _w.StatusTip;
    public IBrush StatusColor => ColorOf(_w);

    /// <summary>Green for a job the haul starts, amber for one it starts only with the other loops, faint for one still waiting.</summary>
    internal static IBrush ColorOf(WorklistWaitingJob w) =>
        w.Unblocked ? Palette.Good : w.WithOtherLoops ? Palette.Accent : Palette.TextFaint;

    /// <summary>What the line's jobs still lack between them, for its tooltip.</summary>
    public IReadOnlyList<WorklistLine> Missing { get; }
    public PrintKind Print => _w.Print;
    public bool   HasItemLink => _w.HasItemLink;
    public void   OpenItem()  => _w.OpenItem();

    /// <summary>The product as the screen names it. The record keeps the English.</summary>
    private string Shown => PrintLabel.Name(_w.TypeId, _w.TypeName, _w.Print);

    private Avalonia.Media.Imaging.Bitmap? _icon;
    public Avalonia.Media.Imaging.Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }
}

/// <summary>One thing a build would still lack once a trip's cargo is down: its picture, its name,
/// how many and their m³.</summary>
public sealed class WaitMissingLineVm : ReactiveObject
{
    public WaitMissingLineVm(WorklistLine line)
    {
        Name   = PrintLabel.Name(line.TypeId, line.TypeName, line.Print);
        Qty    = line.Quantity.ToString("N0");
        Volume = line.VolumeText;
        _ = ItemIcons.LoadAsync(line.TypeId, b => Icon = b, line.Print);
    }

    public string Name   { get; }
    public string Qty    { get; }
    public string Volume { get; }

    private Avalonia.Media.Imaging.Bitmap? _icon;
    public Avalonia.Media.Imaging.Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }
}

public sealed class ObservationPointVm : ReactiveObject
{
    private readonly ObservationPoint _p;

    public ObservationPointVm(ObservationPoint p)
    {
        _p = p;
        if (p.IsFormula)              _ = ItemIcons.LoadFormulaAsync(p.TypeId, b => Icon = b);
        else if (p.PictureTypeId > 0) _ = ItemIcons.LoadAsync(p.PictureTypeId, b => Icon = b, blueprint: true);
        else if (p.TypeId > 0)        _ = ItemIcons.LoadAsync(p.TypeId, b => Icon = b, p.Print);
    }

    public string Text => _p.Text;

    private Avalonia.Media.Imaging.Bitmap? _icon;
    public Avalonia.Media.Imaging.Bitmap? Icon
    {
        get => _icon;
        private set
        {
            this.RaiseAndSetIfChanged(ref _icon, value);
            // ⚠️ HasIcon too: the picture always lands after the card is built, and the bullet it
            // replaces reads HasIcon. Without this, only cards drawn after their pictures had
            // arrived ever showed them, and a refresh while the tab was open turned them all back
            // into bullets.
            this.RaisePropertyChanged(nameof(HasIcon));
        }
    }

    /// <summary>⚠️ Only once the picture is actually here. Reserving the space up front leaves a
    /// hole beside every slot finding, which is about no item at all and has nothing to draw.</summary>
    public bool HasIcon => _icon is not null;

    /// <summary>Whether this line is about an item at all. A slot finding names none.</summary>
    public bool HasItem => _p.TypeId > 0;

    public void Open() { if (_p.TypeId > 0) EntityNavigator.Instance.Item(_p.TypeId); }
}


// ── Icon plumbing shared by the bottleneck grids ─────────────────────────────

public sealed class ObservationVm(Observation o)
{
    public string Headline => o.Headline;
    public string Body     => o.Body;
    public IReadOnlyList<ObservationPointVm> Points { get; } =
        [.. o.Points.Select(p => new ObservationPointVm(p))];

    public bool HasPoints => o.Points.Count > 0;

    /// <summary>The one finding to act on is marked, not merely first: a list read top-down
    /// reads as four jobs to do rather than one lever and three things to know about.</summary>
    public string Marker      => o.IsPrimary ? WorklistText.FindingStartHere : Kind;
    public IBrush MarkerColor => o.IsPrimary ? Palette.Accent : Palette.TextFaint;
    public IBrush RuleColor   => o.IsPrimary ? Palette.Accent : Palette.SurfaceRaised;

    private string Kind => o.Kind switch
    {
        "slots"     => WorklistText.FindingSlots,
        "prints"    => WorklistText.FindingBlueprints,
        "formulas"  => WorklistText.FindingFormulas,
        "buying"    => WorklistText.FindingBuying,
        "levels"    => WorklistText.FindingBuffers,
        _           => WorklistText.FindingHauling,
    };
}

/// <summary>One stopped job on the Hauling tab.</summary>

public sealed class HaulPressureRowVm : ReactiveObject, IExpandableRow, IFamilyRow
{
    // ── Its tasks, as rows of their own ───────────────────────────────────────
    //
    // See IFamilyRow for why rows and why one height. Opening the row gives the tasks behind the
    // counts. A child row carries its parent's figures, so it sorts with it.
    //
    // ⚠️ Not the suggestion again, a sentence to a row. It is on the row itself, whole on hover,
    // and repeating it under the row read as four more lines of the same thing before the tasks.

    private readonly HaulPressureRowVm? _parent;

    /// <summary>On a task row, the task.</summary>
    public ShortageTaskRowVm? ChildTask { get; }

    /// <summary>On a suggestion row, its sentence.</summary>
    public string ChildText { get; } = "";

    private HaulPressureRowVm(HaulPressureRowVm parent, ShortageTaskRowVm? task, string text, int childOrder)
    {
        h         = parent.h;
        _parent     = parent;
        ChildTask   = task;
        ChildText   = text;
        FamilyOrder = parent.FamilyOrder;
        ChildOrder  = childOrder;
        Tasks       = [];
    }

    public bool IsChild     => _parent is not null;
    public bool IsChildTask => ChildTask is not null;
    public bool IsChildText => IsChild && ChildTask is null;
    public bool IsParent    => !IsChild;
    public int  FamilyOrder { get; }
    public int  ChildOrder  { get; }

    /// <summary>Told when this row opens or closes, so its rows go into the grid under it.</summary>
    internal Action<HaulPressureRowVm>? ExpansionChanged { get; set; }

    private IReadOnlyList<HaulPressureRowVm>? _children;
    public IReadOnlyList<HaulPressureRowVm> Children => _children ??= BuildChildren();

    private IReadOnlyList<HaulPressureRowVm> BuildChildren()
    {
        if (IsChild) return [];
        var rows  = new List<HaulPressureRowVm>();
        var order = 0;
        foreach (var task in Tasks) rows.Add(new HaulPressureRowVm(this, task, "", ++order));
        return rows;
    }

    /// <summary>Something to open: the tasks behind the counts.</summary>
    public bool CanExpand => !IsChild && HasTasks;

    /// <summary>Identifies this row across a rebuild, so a refresh does not close it.</summary>
    public string ExpandKey => h.TaskKey;

    private readonly HaulBlock h;

    /// <param name="order">Its place in the list as built, which its rows share.</param>
    public HaulPressureRowVm(HaulBlock block, int order = 0)
    {
        h           = block;
        FamilyOrder = order;
        Tasks = [.. h.Tasks.Select(t => new ShortageTaskRowVm(t))];
        _ = ItemIcons.LoadAsync(h.TypeId, b => Icon = b, h.Print);
    }

    private Avalonia.Media.Imaging.Bitmap? _icon;
    public Avalonia.Media.Imaging.Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }

    private bool _isExpanded;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(Glyph));
            ExpansionChanged?.Invoke(this);
        }
    }

    public string Glyph => !CanExpand ? "" : _isExpanded ? "▾" : "▸";

    public string Task     => h.Title;
    public string Station  => h.StationName.Length > 0 ? h.StationName
                                                       : string.Format(WorklistText.LocationWithId, h.StationId);
    public string Blocking => h.StalledTasks > 0 ? h.StalledTasks.ToString("N0") : "";
    public string Hauls    => h.HaulTasks > 0 ? h.HaulTasks.ToString("N0") : "";
    public string Items    => h.ItemTypes.ToString("N0");
    public string Sources  => h.Sources > 0 ? h.Sources.ToString("N0") : "";
    /// <summary>The verdict as shown. ⚠️ <see cref="HaulBlock.Verdict"/> is a key — see
    /// <see cref="ItemShortageRowVm.Verdict"/>.</summary>
    public string Verdict  => h.Verdict switch
    {
        "Nothing moving" => WorklistText.HaulingVerdictNothingMoving,
        "Several stops"  => WorklistText.HaulingVerdictSeveralStops,
        "Haul raised"    => WorklistText.HaulingVerdictHaulRaised,
        _                => h.Verdict,
    };
    public string Advice   => h.Advice;

    /// <summary>Sized the way a hauler thinks about it, not to the nearest cubic metre.</summary>
    public string Volume => h.Volume >= 1_000_000 ? $"{h.Volume / 1_000_000:N1}M m3"
                          : h.Volume >= 1_000     ? $"{h.Volume / 1_000:N0}k m3"
                          :                         $"{h.Volume:N0} m3";

    // ── What the columns sort by: the numbers, not the text (see PrintPressureRowVm) ──
    public double VolumeSort   => h.Volume;
    public int    BlockingSort => h.StalledTasks;
    public int    HaulsSort    => h.HaulTasks;
    public int    ItemsSort    => h.ItemTypes;
    public int    SourcesSort  => h.Sources;

    /// <summary>Red where nothing is moving: the material exists and no trip has been raised.</summary>
    public IBrush VerdictColor => h.Verdict switch
    {
        "Nothing moving" => Palette.Bad,
        "Several stops"  => Palette.Accent,
        _                => Palette.Good,
    };

    public IReadOnlyList<ShortageTaskRowVm> Tasks { get; }

    public bool HasTasks => !IsChild && h.Tasks.Count > 0;

    public bool HasItemLink    => !IsChild && h.TypeId > 0;
    public bool HasStationLink => !IsChild && h.StationId > 0;
    public bool ShowsPlainTask    => !IsChild && !HasItemLink;
    public bool ShowsPlainStation => !IsChild && !HasStationLink;

    public void OpenItem() => EntityNavigator.Instance.Item(h.TypeId);

    /// <summary>⚠️ Station versus structure by int range, as Station Needs does it: an id above
    /// int range cannot be an NPC station, and the row carries no discriminator.</summary>
    public void OpenStation()
    {
        if (h.StationId <= 0) return;
        if (h.StationId <= int.MaxValue)
            EntityNavigator.Instance.Entity(EntityKind.Station, h.StationId);
        else
            EntityNavigator.Instance.Structure(h.StationId);
    }
}

public sealed class PrintPressureRowVm : ReactiveObject, IExpandableRow, IFamilyRow
{
    // ── Its suggestion and its tasks, as rows of their own ────────────────────
    //
    // See IFamilyRow for why rows and why one height. The suggestion shows on one line in the
    // row; opening it gives the whole of it, a sentence to a row, and then the tasks behind the
    // counts. A child row carries its parent's figures, so it sorts with it.

    private readonly PrintPressureRowVm? _parent;

    /// <summary>On a task row, the task.</summary>
    public ShortageTaskRowVm? ChildTask { get; }

    /// <summary>On a suggestion row, its sentence.</summary>
    public string ChildText { get; } = "";

    private PrintPressureRowVm(PrintPressureRowVm parent, ShortageTaskRowVm? task, string text, int childOrder)
    {
        p         = parent.p;
        _parent     = parent;
        ChildTask   = task;
        ChildText   = text;
        FamilyOrder = parent.FamilyOrder;
        ChildOrder  = childOrder;
        Tasks       = [];
    }

    public bool IsChild     => _parent is not null;
    public bool IsChildTask => ChildTask is not null;
    public bool IsChildText => IsChild && ChildTask is null;
    public bool IsParent    => !IsChild;
    public int  FamilyOrder { get; }
    public int  ChildOrder  { get; }

    /// <summary>Told when this row opens or closes, so its rows go into the grid under it.</summary>
    internal Action<PrintPressureRowVm>? ExpansionChanged { get; set; }

    private IReadOnlyList<PrintPressureRowVm>? _children;
    public IReadOnlyList<PrintPressureRowVm> Children => _children ??= BuildChildren();

    private IReadOnlyList<PrintPressureRowVm> BuildChildren()
    {
        if (IsChild) return [];
        var rows  = new List<PrintPressureRowVm>();
        var order = 0;
        foreach (var sentence in FamilyRows.Sentences(Advice)) rows.Add(new PrintPressureRowVm(this, null, sentence, ++order));
        foreach (var task in Tasks) rows.Add(new PrintPressureRowVm(this, task, "", ++order));
        return rows;
    }

    /// <summary>Something to open: tasks, or a suggestion longer than its one line.</summary>
    public bool CanExpand => !IsChild && (HasTasks || Advice.Length > 0);

    /// <summary>Identifies this row across a rebuild, so a refresh does not close it.</summary>
    public string ExpandKey => $"{p.ProductTypeId}/{p.Role}";

    private readonly ItemBandwidth p;

    /// <param name="order">Its place in the list as built, which its rows share.</param>
    public PrintPressureRowVm(ItemBandwidth bandwidth, int order = 0)
    {
        p           = bandwidth;
        FamilyOrder = order;
        Tasks = [.. p.Tasks.Select(t => new ShortageTaskRowVm(t))];

        // The print the row is about: the blueprint original, or for a reaction the formula —
        // which the image server draws as a blueprint, so it is drawn here (FormulaPicture). The
        // product's own icon only where the blueprint is not known.
        if (p.IsReaction)               _ = ItemIcons.LoadFormulaAsync(p.ProductTypeId, b => Icon = b);
        else if (p.BlueprintTypeId > 0) _ = ItemIcons.LoadAsync(p.BlueprintTypeId, b => Icon = b, blueprint: true);
        else                            _ = ItemIcons.LoadAsync(p.ProductTypeId, b => Icon = b);
    }

    private Avalonia.Media.Imaging.Bitmap? _icon;
    public Avalonia.Media.Imaging.Bitmap? Icon
    {
        get => _icon;
        private set => this.RaiseAndSetIfChanged(ref _icon, value);
    }

    private bool _isExpanded;

    /// <summary>Whether the task list is open. On the item, not the row, so the glyph
    /// survives the grid recycling rows during a scroll.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(Glyph));
            ExpansionChanged?.Invoke(this);
        }
    }

    public string Glyph => !CanExpand ? "" : _isExpanded ? "▾" : "▸";

    /// <summary>
    /// Work waiting on what this blueprint makes — the same walk Item Contention uses,
    /// seeded from the output rather than from a missing material.
    ///
    /// <para>Distinct from Blocked beside it, which counts only jobs held up by the print
    /// itself. A blueprint can be uncontended and still have a queue behind its output.</para>
    /// </summary>
    public string Blocking => p.StalledTasks > 0 ? p.StalledTasks.ToString("N0") : "";

    public IReadOnlyList<ShortageTaskRowVm> Tasks { get; }

    public bool HasTasks => !IsChild && p.Tasks.Count > 0;

    public string Product   => SdeNames.Type(p.ProductTypeId, p.ProductName);

    /// <summary>What these originals are for: see <see cref="PrintRole"/>.</summary>
    public string Use => p.Role switch
    {
        PrintRole.Copy => WorklistText.PrintUseCopy,
        PrintRole.Both => WorklistText.PrintUseBoth,
        _              => WorklistText.PrintUseBuild,
    };
    public string Cycle     => p.CycleDays >= 1 ? string.Format(WorklistText.DaysN1, p.CycleDays)
                                                : string.Format(WorklistText.HoursN1, p.CycleDays * 24);
    public string Prints    => p.Prints.ToString("N0");
    public string Busy      => p.Busy > 0 ? p.Busy.ToString("N0") : "";
    public string Capacity  => string.Format(WorklistText.PerDayN2, p.CapacityPerDay);
    public string Demand    => string.Format(WorklistText.PerDayN2, p.MadePerDay);

    /// <summary>
    /// ⚠️ The share of the window when EVERY copy was busy — the only figure that says whether
    /// wanting another job meant waiting. Plain utilisation cannot: a formula run flat out across
    /// eight copies is heavily used and has never blocked anything.
    /// </summary>
    public string Cover     => $"{p.ContentionPercent:N0}%";

    /// <summary>Where it sits among this operation's own prints, which is what decides the flag.</summary>
    public string Rank      => p.PeakContentionPercent <= 0 ? ""
                             : string.Format(WorklistText.RankTopPercent, Math.Max(1, 100 - p.ContentionRank));

    /// <summary>Kept beside it as context, deliberately not as the ranking.</summary>
    public string Used      => $"{p.UtilPercent:N0}%";
    public string Blocked   => p.BlockedNow > 0 ? p.BlockedNow.ToString("N0") : "";

    public string WithOneMore => string.Format(WorklistText.PerDayN2, p.CeilingWithOneMore);
    public string Wanted      => p.WantedNow > 0 ? p.WantedNow.ToString("N0") : "";
    /// <summary>
    /// Named Verdict like the other two tabs: three columns doing the same job under three names
    /// made them read as three different kinds of thing.
    ///
    /// <para>⚠️ <see cref="ItemBandwidth.Verdict"/> is a key — see
    /// <see cref="ItemShortageRowVm.Verdict"/>.</para>
    /// </summary>
    public string Verdict => p.Verdict switch
    {
        "Blocking"  => WorklistText.BlueprintVerdictBlocking,
        "NoSlot"    => WorklistText.BlueprintVerdictNoSlot,
        "Steady"    => WorklistText.BlueprintVerdictSteady,
        "Contended" => WorklistText.BlueprintVerdictContended,
        "Blocked"   => WorklistText.BlueprintVerdictBlocked,
        "Surge"     => WorklistText.BlueprintVerdictSurge,
        "Building"  => WorklistText.BlueprintVerdictBuilding,
        "Minor"     => WorklistText.BlueprintVerdictMinor,
        _           => p.Verdict,
    };

    /// <summary>Recent squeeze against the whole window — a quarter-long average hides a busy month.
    /// ⚠️ <see cref="ItemBandwidth.Trend"/> is a key, as the verdict is.</summary>
    public string Trend => p.Trend switch
    {
        "Rising" => WorklistText.BlueprintTrendRising,
        "Easing" => WorklistText.BlueprintTrendEasing,
        "Steady" => WorklistText.BlueprintTrendSteady,
        _        => p.Trend,
    };
    public string Recent      => p.RecentContentionPercent <= 0 ? "" : $"{p.RecentContentionPercent:N0}%";

    public IBrush TrendColor => p.Trend switch
    {
        "Rising" => Palette.Bad,
        "Easing" => Palette.Good,
        _        => Palette.TextDim,
    };
    public string Advice      => p.Advice;

    /// <summary>
    /// ⚠️ Judged against what a hand-run print reaches, not against 100%. A job ends while its
    /// owner is asleep and the next starts when they log in, so a blueprint wanted every hour of
    /// every day still measures around 60% — and a scale that called that "idle" would report
    /// that nothing is ever a bottleneck.
    /// </summary>
    public IBrush CoverColor => p.IsTight ? Palette.Bad
                             : p.IsIdle   ? Palette.TextDim
                             : Palette.Accent;

    /// <summary>⚠️ Muted always. It is context, and colouring it would invite ranking by it.</summary>
    public IBrush UsedColor => Palette.TextDim;

    /// <summary>Steady is the one worth buying for; a surge is a week of work, not a shortage.</summary>
    public IBrush VerdictColor => p.Verdict switch
    {
        "Blocking" => Palette.Bad,
        "Steady"   => Palette.Bad,
        "Blocked"  => Palette.Accent,
        "NoSlot"   => Palette.Info,
        "Surge"    => Palette.Info,
        "Minor"    => Palette.TextDim,
        _          => Palette.TextMuted,
    };

    public bool HasLink => !IsChild && p.ProductTypeId > 0;
    public bool ShowsPlainItem => !IsChild && !HasLink;
    public void Open()  => p.OpenItem();

    // ── What the columns sort by ──────────────────────────────────────────────
    //
    // ⚠️ The numbers, not the text. Sorted on what they show, "top 10%" came before "top 2%" and
    // "9" after "88". A blank sorts as nothing: as zero, or as last for the rank.
    public double CycleSort     => p.CycleDays;
    public int    PrintsSort    => p.Prints;
    public int    BusySort      => p.Busy;
    public double CapacitySort  => p.CapacityPerDay;
    public double MadeSort      => p.MadePerDay;
    public double UsedSort      => p.UtilPercent;
    public double CoverSort     => p.ContentionPercent;
    /// <summary>"Top N%" — the smaller the busier, so a print never all-busy sorts past every one that was.</summary>
    public double RankSort      => p.PeakContentionPercent <= 0 ? 101 : Math.Max(1, 100 - p.ContentionRank);
    public double RecentSort    => p.RecentContentionPercent;
    public int    TrendSort     => p.Trend switch { "Rising" => 2, "Steady" => 1, "Easing" => 0, _ => -1 };
    public double WithOneMoreSort => p.CeilingWithOneMore;
    public int    WantedSort    => p.WantedNow;
    public int    BlockedSort   => p.BlockedNow;
    public int    BlockingSort  => p.StalledTasks;
}

public sealed class StationNeedRowVm : ReactiveObject, IExpandableRow, IFamilyRow
{
    private readonly StationNeed n;

    /// <param name="order">Its place in the list as built, which its "asked for by" rows share.</param>
    public StationNeedRowVm(StationNeed need, int order = 0)
    {
        n           = need;
        FamilyOrder = order;
    }

    // ── "Asked for by", as rows of its own ────────────────────────────────────
    //
    // A need opens into one row per thing asking for it — see IFamilyRow for why rows and why one
    // height. A driver row carries its need, so it groups and sorts with it; it draws its kind in
    // the Station column, what it is for in the Item column and its share in Total.

    private readonly StationNeedRowVm? _parent;
    private readonly NeedDriver?       _driver;

    private StationNeedRowVm(StationNeedRowVm parent, NeedDriver driver, int childOrder)
    {
        n           = parent.n;
        _parent     = parent;
        _driver     = driver;
        FamilyOrder = parent.FamilyOrder;
        ChildOrder  = childOrder;
    }

    public bool IsChild    => _parent is not null;
    public int  FamilyOrder { get; }
    public int  ChildOrder  { get; }

    private IReadOnlyList<StationNeedRowVm>? _children;
    public IReadOnlyList<StationNeedRowVm> Children =>
        _children ??= IsChild ? [] : [.. n.Why.Select((d, i) => new StationNeedRowVm(this, d, i + 1))];

    /// <summary>Told when this row opens or closes, so its rows go into the grid under it.</summary>
    internal Action<StationNeedRowVm>? ExpansionChanged { get; set; }

    public string ChildKind      => _driver?.Kind  ?? "";
    public string ChildDriver    => _driver?.Label ?? "";
    public bool   ChildHasLink   => _driver is { DriverTypeId: > 0 };
    public void   OpenChild()    { if (_driver is { DriverTypeId: > 0 } d) EntityNavigator.Instance.Item(d.DriverTypeId); }

    /// <summary>Identifies this row across a rebuild, so a refresh does not close it.</summary>
    public string ExpandKey => $"{n.StationId}/{n.TypeId}";

    private bool _isExpanded;

    /// <summary>Whether the "asked for by" rows are showing. Lives on the item, not the row, so
    /// the glyph stays right when the grid recycles rows during a scroll.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(Glyph));
            ExpansionChanged?.Invoke(this);
        }
    }

    public string Glyph => !HasDrivers ? "" : _isExpanded ? "▾" : "▸";

    public string Station => n.StationName;

    /// <summary>
    /// The item as the screen names it — which is also what Item Needs groups under and sorts its
    /// groups by, so the headings read in the reader's own order. Nothing matches on it: the
    /// need itself keeps the English, and the links go by id.
    /// </summary>
    public string Item    => PrintLabel.Name(n.TypeId, n.TypeName, n.Print);

    // Both names on a need point somewhere; the ids were already on the record. An "asked for by"
    // row draws neither — its own text sits in the same cells.
    public bool HasStationLink => !IsChild && n.StationId > 0 && n.StationName.Length > 0;
    public bool HasItemLink    => !IsChild && n.TypeId    > 0 && n.TypeName.Length    > 0;
    public bool ShowsPlainStation => !IsChild && !HasStationLink;
    public bool ShowsPlainItem    => !IsChild && !HasItemLink;
    public bool ShowsPlainDriver  => IsChild && !ChildHasLink;

    /// <summary>⚠️ Station versus structure by int range — SdeStations keys on an int, so an id
    /// above that range cannot be a station. A station need carries no discriminator.</summary>
    public void OpenStation()
    {
        if (n.StationId <= 0) return;
        if (n.StationId <= int.MaxValue)
            EntityNavigator.Instance.Entity(EntityKind.Station, n.StationId);
        else
            EntityNavigator.Instance.Structure(n.StationId);
    }

    public void OpenItem() => EntityNavigator.Instance.Item(n.TypeId);

    public long   TotalRaw  => n.Total;

    /// <summary>The need's total; on an "asked for by" row, that row's share of it.</summary>
    public string Total     => _driver is { } d ? d.Qty.ToString("N0") : n.Total.ToString("N0");
    public long   OnHandRaw => n.OnHand;
    public string OnHand    => n.OnHand.ToString("N0");

    public long   ShortRaw  => n.Shortfall;
    public string Short     => n.Shortfall > 0 ? n.Shortfall.ToString("N0") : "";

    // ⚠️ Station Needs keeps the shortfall above, which is measured against what is HERE. These
    // two are for Item Needs, which asks a different question — what still has to be MADE — and
    // has to count the reactors. Titanium Carbide read 16 million short with 19 million already
    // running, which is what sent somebody looking for a job the planner was right not to raise.
    public long   InBuildRaw => n.InBuild;
    public string InBuild    => n.InBuild > 0 ? n.InBuild.ToString("N0") : "";

    public long   ShortAfterBuildRaw => n.ShortAfterBuild;
    public string ShortAfterBuild    => n.ShortAfterBuild > 0 ? n.ShortAfterBuild.ToString("N0") : "";
    /// <summary>Red only where the station is actually short; a covered need is not a problem.</summary>
    public IBrush ShortColor => n.Shortfall > 0 ? Palette.Bad : Palette.TextFaint;

    // Priced and sized on the shortfall, so the columns answer "what does closing this cost, and
    // what does it take to carry" rather than restating stock already sitting there.
    public double ShortValueRaw  => n.ShortfallValue;
    public string ShortValue     => n.Shortfall > 0 ? IskText.Short(n.ShortfallValue) : "";
    public double ShortVolumeRaw => n.ShortfallVolume;
    public string ShortVolume    => n.Shortfall > 0 ? $"{n.ShortfallVolume:N0} m³" : "";

    /// <summary>False when nothing itemised this need, so the row shows no expander.</summary>
    public bool HasDrivers => !IsChild && n.Why.Count > 0;

    public long   OrderJobsRaw => n.OrderJobs;
    public long   JobsRaw      => n.Jobs;
    public long   InvLevelsRaw => n.InventoryLevels;
    public long   StnLevelsRaw => n.StationLevels;

    // Blank rather than "0": a column of zeroes is noise, and what the reader is scanning for is
    // which of the four is carrying the number.
    public string OrderJobs => Some(n.OrderJobs);
    public string Jobs      => Some(n.Jobs);
    public string InvLevels => Some(n.InventoryLevels);
    public string StnLevels => Some(n.StationLevels);

    private static string Some(long v) => v > 0 ? v.ToString("N0") : "";
}

/// <summary>
/// The worklist: what to do next, and whether it can be done now.
///
/// Rows are rebuilt from live data on every refresh rather than tracked, so an item disappears
/// once the thing it asked for has happened. Detection is off polled ESI data, which means a
/// refresh only reflects the last poll — hence the per-row data age.
/// </summary>
public class WorklistViewModel : ReactiveObject, IDisposable
{
    /// <summary>A copy of the tool closed: its tabs stop following the character list.</summary>
    public void Dispose()
    {
        MarketAltsVm.Life.Dispose();
        CorpAltsVm.Life.Dispose();
        IndustryVm.Life.Dispose();
        HaulingVm.Life.Dispose();
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly ToolLife _life = new();
    private readonly WorklistService   _service;
    private readonly GameData          _gameData;
    private readonly BottleneckService     _bottlenecks;
    private readonly ItemContentionService _itemContention;
    private readonly HaulPressureService   _haulPressure;
    private readonly BottleneckSummaryService _summary = new();

    public BulkObservableCollection<WorklistRowVm> Rows { get; } = [];

    /// <summary>Multibuy text from the filtered rows, using English names and unformatted units.
    ///
    /// <para>New purchases only. Order maintenance — raising an outbid order, fixing a standing
    /// one — carries no quantity, so it never reaches the list; blueprint requests can count runs,
    /// not items, so they are left out too.</para></summary>
    public static string FormatBuyList(IEnumerable<WorklistRowVm> rows) =>
        MultibuyText.Format(rows
            .Where(r => r.IsBuy)
            .Select(r => r.Item)
            .Where(i => i.TitleTag != "BPO/BPC" && i.Print != PrintKind.Copy)
            .Select(i => (i.TypeId, i.TypeName, i.Quantity)));

    /// <summary>
    /// What the grid actually binds to: <see cref="Rows"/> grouped by task.
    ///
    /// <para>Task takes three values and the list is already ordered by it, so as a column it was
    /// a heading repeated on every row. As a group header it says the same thing once and carries
    /// the count with it.</para>
    ///
    /// <para>⚠️ A view over the same collection, not a copy. <see cref="ApplyFilters"/> keeps
    /// clearing and refilling <see cref="Rows"/>, and the view follows — so filtering, the
    /// summary and the status line all still read from one list. Building a second grouped list
    /// here would be a second thing to keep in step, which is the failure this codebase keeps
    /// running into.</para>
    /// </summary>
    public DataGridCollectionView RowsView { get; }

    // ── Station Needs ─────────────────────────────────────────────────────────
    //
    // What each station wants and which demand is asking for it. The worklist says what to do;
    // this says why, which is the question asked when a suggestion looks wrong.

    public BulkObservableCollection<StationNeedRowVm> Needs { get; } = [];

    /// <summary>
    /// The needs grouped by station, the way the task grid groups by kind.
    ///
    /// <para>A station's wants are read together — you are deciding what one trip carries — and a
    /// flat list ordered by shortfall scattered each station's rows through the whole grid. The
    /// group header names the station once instead of every row repeating it.</para>
    ///
    /// <para>⚠️ The station sort has to stay first in SortDescriptions or the groups themselves
    /// reorder when a column is sorted. <see cref="PinNeedsGroupOrder"/> re-pins it, the same fix
    /// the task grid needed.</para>
    /// </summary>
    public DataGridCollectionView NeedsView { get; }

    /// <summary>The same needs with the item as the heading and the stations beneath it.</summary>
    public DataGridCollectionView ItemNeedsView { get; }

    // ── Bottlenecks ───────────────────────────────────────────────────────────

    public ObservableCollection<SlotPressureRowVm>  SlotPressure  { get; } = [];
    public BulkObservableCollection<PrintPressureRowVm> PrintPressure { get; } = [];
    public BulkObservableCollection<ItemShortageRowVm>  ItemShortages { get; } = [];
    public BulkObservableCollection<HaulPressureRowVm>  HaulPressures { get; } = [];

    // ⚠️ Views, not the lists, for the grids: a grid handed a plain list sorts a copy of its own,
    // and a header click there would scatter a row's task rows. Through a view the family keys
    // are kept last in the sort — see FamilyRows.Pin.
    public DataGridCollectionView PrintPressureView { get; }
    public DataGridCollectionView ItemShortagesView { get; }
    public DataGridCollectionView HaulPressuresView { get; }
    private bool _pinningPrint, _pinningShort, _pinningHaul;
    public ObservableCollection<ObservationVm>      Observations  { get; } = [];

    /// <summary>Deliveries that would restart several jobs at once. Above the grid rather
    /// than in it: one row per stopped job cannot say that four of them are one trip.</summary>
    public ObservableCollection<string>             SharedTrips   { get; } = [];

    private bool _hasSharedTrips;
    public bool HasSharedTrips
    {
        get => _hasSharedTrips;
        private set => this.RaiseAndSetIfChanged(ref _hasSharedTrips, value);
    }

    private string _bottleneckStatus = WorklistText.StatusNotLoadedYet;
    public string BottleneckStatus
    {
        get => _bottleneckStatus;
        private set => this.RaiseAndSetIfChanged(ref _bottleneckStatus, value);
    }

    private bool _bottlenecksLoading;
    public bool BottlenecksLoading
    {
        get => _bottlenecksLoading;
        private set => this.RaiseAndSetIfChanged(ref _bottlenecksLoading, value);
    }

    public ReactiveCommand<Unit, Unit>? RefreshBottlenecksCommand { get; private set; }

    /// <summary>
    /// Reads the current worklist for what is holding it up.
    ///
    /// <para>⚠️ Against the rows already on screen, not a fresh generation. The question is "why
    /// is THIS list stuck", and regenerating first would answer it about a different list.</para>
    /// </summary>
    /// <summary>
    /// Names the case where the two panels disagree about where the constraint is.
    ///
    /// <para>⚠️ Free slots and contended prints at the same time is the easiest bottleneck to
    /// misread, because the slot panel looks healthy and nothing appears to be queued — jobs that
    /// cannot be created for want of a blueprint never reach a queue to be counted in. Idle slots
    /// are then evidence of the constraint rather than the absence of one, and saying so is the
    /// difference between buying an account and buying a print.</para>
    /// </summary>
    /// <returns>The free slots and the blueprints with every copy busy, or null when the two
    /// panels agree. The status line says it in a sentence of its own.</returns>
    private static (int Free, int Pinched)? Crossed(
        IReadOnlyList<SlotPressure> slots, IReadOnlyList<ItemBandwidth> prints)
    {
        // ⚠️ Pool by pool. Added up, 253 free slots in science and manufacturing "proved" prints were
        // the constraint on reactions, which had none free. A print counts only where its own pool
        // has slots to spare and jobs are stopped on it now, not just because it was busy once.
        int Free(bool reaction) =>
            slots.Where(s => s.Pool == (reaction ? IndustryPool.Reaction : IndustryPool.Manufacturing)).Sum(s => s.Free);

        var pinched = prints.Where(p => p.IsTight && p.BlockedNow > 0 && Free(p.IsReaction) > 0).ToList();
        return pinched.Count == 0
            ? null
            : (pinched.Select(p => p.IsReaction).Distinct().Sum(Free), pinched.Count);
    }

    private async Task RefreshBottlenecksAsync()
    {
        BottlenecksLoading = true;
        try
        {
            // ⚠️ The whole run, not the rows on screen. Where the pipeline is constrained does
            // not depend on which tasks somebody happens to be looking at, but this read the
            // filtered grid — so hiding blocked work made the blueprints holding it up report no
            // blocked jobs, and the whole page changed meaning with a filter that has nothing to
            // do with it. The summary strip already counts off the run for the same reason.
            //
            // Still the current run rather than a fresh generation: the question is why THIS
            // list is stuck, and regenerating first would answer it about a different one.
            var items = _runItems;

            var slots  = await _bottlenecks.SlotPressureAsync(items);
            var prints = await _bottlenecks.BlueprintBandwidthAsync(items);
            var shorts = await _itemContention.ShortagesAsync(items);
            var hauls  = await _haulPressure.PressuresAsync(items);
            var scale  = await _bottlenecks.ContentionScaleAsync();

            await OnUi.InvokeAsync(() =>
            {
                SlotPressure.Clear();
                foreach (var s in slots) SlotPressure.Add(new SlotPressureRowVm(s));
                UpdateTopSlots(slots);

                // Built first, carried, then swapped in. Every row here is a new object, so what
                // the reader had open is only recoverable from the OLD rows -- which is why the
                // fill cannot start with Clear().
                var printRows = prints.Select((p, i) => new PrintPressureRowVm(p, i + 1) { ExpansionChanged = r => FamilyRows.Toggle(PrintPressure, r, r.IsExpanded, r.Children) }).ToList();
                var shortRows = shorts.Select((s, i) => new ItemShortageRowVm(s, i + 1)  { ExpansionChanged = r => FamilyRows.Toggle(ItemShortages, r, r.IsExpanded, r.Children) }).ToList();
                var haulRows  = hauls .Select((h, i) => new HaulPressureRowVm(h, i + 1)  { ExpansionChanged = r => FamilyRows.Toggle(HaulPressures, r, r.IsExpanded, r.Children) }).ToList();

                RowExpansion.Carry(PrintPressure.Where(r => r.IsParent), printRows);
                RowExpansion.Carry(ItemShortages.Where(r => r.IsParent), shortRows);
                RowExpansion.Carry(HaulPressures.Where(r => r.IsParent), haulRows);

                PrintPressure.Clear();
                foreach (var p in FamilyRows.WithChildren(printRows, r => r.IsExpanded && r.CanExpand, r => r.Children)) PrintPressure.Add(p);

                ItemShortages.Clear();
                foreach (var s in FamilyRows.WithChildren(shortRows, r => r.IsExpanded && r.CanExpand, r => r.Children)) ItemShortages.Add(s);

                HaulPressures.Clear();
                foreach (var h in FamilyRows.WithChildren(haulRows, r => r.IsExpanded && r.CanExpand, r => r.Children)) HaulPressures.Add(h);

                SharedTrips.Clear();
                foreach (var t in SharedHauls.Find(hauls).Take(6)) SharedTrips.Add(t.Line);
                HasSharedTrips = SharedTrips.Count > 0;

                Observations.Clear();
                foreach (var o in _summary.Summarise(items, slots, prints, shorts, hauls))
                    Observations.Add(new ObservationVm(o));

                var tight = slots.Count(s => s.IsBottleneck);

                // ⚠️ The calibration is stated, not hidden. Nothing here uses a fixed cut-off any
                // more, so the reader is owed the scale the flags were drawn against — otherwise
                // "top 10%" is a number with no visible basis.
                //
                // One whole sentence per case, the scale (the service's own text) last in each.
                var draining = shorts.Count(s => s.IsDraining);
                BottleneckStatus = items.Count == 0
                    ? WorklistText.BottlenecksWorklistEmpty
                    : tight == 0 && prints.Count == 0
                        ? string.Format(WorklistText.BottlenecksNone, scale)
                        : Crossed(slots, prints) is { } crossed
                            ? string.Format(WorklistText.BottlenecksSummaryCrossed,
                                            tight, prints.Count, draining, crossed.Free, crossed.Pinched, scale)
                            : string.Format(WorklistText.BottlenecksSummary, tight, prints.Count, draining, scale);
            });
        }
        finally { BottlenecksLoading = false; }
    }

    private bool _needsLoading;
    public bool NeedsLoading { get => _needsLoading; private set => this.RaiseAndSetIfChanged(ref _needsLoading, value); }

    private string _needsStatus = WorklistText.NeedsNotLoaded;
    public string NeedsStatus { get => _needsStatus; private set => this.RaiseAndSetIfChanged(ref _needsStatus, value); }

    public ReactiveCommand<Unit, Unit> RefreshNeedsCommand { get; private set; } = null!;

    /// <summary>
    /// Which top-level tab is showing. Watched only so Station Needs can fill itself the first
    /// time it is opened: working it out costs the same gather the worklist does, which is worth
    /// paying when the tab is looked at and not worth paying at startup for everyone who never
    /// opens it.
    /// </summary>
    private int _outerTabIndex;
    public int OuterTabIndex
    {
        get => _outerTabIndex;
        set
        {
            this.RaiseAndSetIfChanged(ref _outerTabIndex, value);
            // Either needs tab fills the same rows — one query answers both — so opening Item
            // Needs no longer requires a detour through Station Needs to populate it.
            if (value is StationNeedsTab or ItemNeedsTab
             && Needs.Count == 0 && !NeedsLoading) _ = LoadNeedsAsync();

            if (value == ItemNeedsTab)
            {
                _itemNeedsSeen = true;
                if (_itemNeedsStale) { _itemNeedsStale = false; ItemNeedsView.Refresh(); }
            }

            // ⚠️ Loaded when the tab is opened, not at startup. It reads every industry job the
            // operation has ever run and the whole price history for those types, which is not
            // work to do on behalf of a tool nobody has looked at.
            if (value == FinalProductsTab
             && FinalProductsVm.Jobs.Count == 0
             && !FinalProductsVm.IsLoading) _ = FinalProductsVm.LoadAsync();
        }
    }

    private const int StationNeedsTab  = 1;
    private const int ItemNeedsTab     = 2;
    private const int FinalProductsTab = 4;

    // Whether the Item Needs tab has ever been opened, and whether its grouped view still owes a
    // rebuild from a load that happened while it had not been.
    private bool _itemNeedsSeen;
    private bool _itemNeedsStale;

    /// <summary>Selects the Station Needs tab — what the Overview's link to it needs, so that
    /// following it lands on the report rather than on whatever tab was last open.</summary>
    public void ShowStationNeedsTab() => OuterTabIndex = StationNeedsTab;

    /// <summary>
    /// A tab the tool should show once its view exists.
    ///
    /// <para>⚠️ Not just setting <see cref="OuterTabIndex"/>. Opening the tool from the Overview
    /// creates the WorklistView, whose TabControl binds SelectedIndex two-way and writes its own
    /// default (0) back over anything set beforehand — and posting the change afterwards is a race
    /// against view creation that was lost twice. The view applies this on load instead, after its
    /// own binding is established, and clears it so it fires once.</para>
    /// </summary>
    public int? RequestedTab { get; set; }

    /// <summary>Applied by the view once it is loaded. Returns the tab to show, if one was asked
    /// for, and forgets it.</summary>
    public int? TakeRequestedTab()
    {
        var t = RequestedTab;
        RequestedTab = null;
        return t;
    }

    /// <summary>Selects the Station Needs tab — what the Overview's link to it needs, so that
    /// following it lands on the report rather than on whatever tab was last open.</summary>
    public void RequestStationNeedsTab() => RequestedTab = StationNeedsTab;

    /// <summary>
    /// Loads the station-needs report if it has not been loaded yet.
    ///
    /// <para>⚠️ Needs is normally filled only when the user opens that tab, which left the
    /// Overview's Station Needs section permanently empty — nothing on the Overview opens a tab.
    /// </para>
    /// </summary>
    public Task EnsureNeedsLoadedAsync()
        => Needs.Count > 0 || NeedsLoading ? Task.CompletedTask : LoadNeedsAsync();

    private async Task LoadNeedsAsync()
    {
        // Taken off the service's own generator list rather than injected separately, so the
        // report is produced by the very object that plans the hauling.
        var logistics = _service.Generators.OfType<LogisticsGenerator>().FirstOrDefault();
        if (logistics is null)
        {
            NeedsStatus = WorklistText.NeedsNoLogistics;
            return;
        }

        NeedsLoading = true;
        try
        {
            // The rows name their items in the interface language, and Item Needs groups by that
            // name: in before the first rows are built, or a tab opened right after start is
            // grouped under the English and stays that way.
            await SdeNames.EnsureLoadedAsync();

            var rows = await logistics.NeedsAsync();
            await OnUi.InvokeAsync(() =>
            {
                var needRows = rows.OrderByDescending(r => r.Shortfall).ThenBy(r => r.StationName)
                                   .Select((r, i) => new StationNeedRowVm(r, i + 1) { ExpansionChanged = OnNeedExpansionChanged })
                                   .ToList();
                RowExpansion.Carry(Needs.Where(r => !r.IsChild), needRows);

                Needs.Clear();
                foreach (var r in FamilyRows.WithChildren(needRows, r => r.IsExpanded && r.HasDrivers, r => r.Children))
                    Needs.Add(r);

                // ⚠️ Both views, explicitly. A DataGridCollectionView groups what it is holding
                // when it is asked to, and a view whose grid has never been realised is not asked
                // — so the Item Needs tab drew a flat list on first open and grouped itself only
                // after being left and returned to, which is the grid attaching a second time.
                NeedsView.Refresh();

                // ⚠️ Item Needs is grouped, and grouping a few thousand rows is the expensive half
                // of this. Opening Station Needs used to pay for it, which is work on behalf of a
                // tab nobody has looked at. It is done when that tab is first opened instead —
                // and again on every reload after that, since by then the grid is realised and
                // the note above applies.
                if (_itemNeedsSeen) ItemNeedsView.Refresh();
                else               _itemNeedsStale = true;

                var stations = rows.Select(r => r.StationId).Distinct().Count();
                var short_   = rows.Count(r => r.Shortfall > 0);
                NeedsStatus = rows.Count == 0
                    ? WorklistText.NeedsNothingWanted
                    : string.Format(WorklistText.NeedsSummary, rows.Count, stations, short_);
            });
        }
        catch (Exception ex)
        {
            NeedsStatus = string.Format(WorklistText.NeedsError, ex.Message);
        }
        finally { NeedsLoading = false; }
    }

    /// <summary>Market alt configuration, hosted here because it exists only to serve this tool.</summary>
    public WorklistMarketAltsViewModel MarketAltsVm { get; }

    /// <summary>Inventory-level rules: thresholds, stations and fill targets.</summary>
    public WorklistInvRulesViewModel RulesVm { get; }

    /// <summary>Who maintains each corporation's standing projects.</summary>
    public WorklistCorpAltsViewModel CorpAltsVm { get; }

    /// <summary>Which characters run industry, and against which park.</summary>
    public WorklistIndustryViewModel IndustryVm { get; }

    /// <summary>Where each group's stock should live. Distribution, not demand.</summary>
    public WorklistStationLevelsViewModel StationLevelsVm { get; }

    /// <summary>The default corporation, and what each character keeps at a station.</summary>
    public WorklistCharacterLevelsViewModel CharacterLevelsVm { get; }

    /// <summary>Config → Hauling: how each kind of trip is made, and by whom.</summary>
    public WorklistHaulingViewModel HaulingVm { get; }

    /// <summary>Config → Structures: which corporations' structures raise tasks, and which tasks.</summary>
    public WorklistStructuresViewModel StructuresVm { get; }

    /// <summary>What the work was ultimately for: jobs producing the things we sell.</summary>
    public WorklistFinalProductsViewModel FinalProductsVm { get; }

    /// <summary>Which sources run, and which conditions each one raises.</summary>
    public ObservableCollection<WorklistToggleVm> Sources    { get; } = [];
    public ObservableCollection<WorklistToggleVm> Conditions { get; } = [];

    public ReactiveCommand<Unit, Unit>   RefreshCommand { get; }
    public ReactiveCommand<string, Unit> SnoozeCommand  { get; }

    public WorklistViewModel(WorklistService service, WorklistMarketAltsViewModel marketAlts,
                             WorklistInvRulesViewModel rules,
                             WorklistCorpAltsViewModel corpAlts,
                             WorklistIndustryViewModel industry,
                             WorklistStationLevelsViewModel stationLevels,
                             WorklistFinalProductsViewModel finalProducts,
                             WorklistHaulingViewModel hauling,
                             WorklistRules levelRules, OwnerDirectory owners, GameData gameData,
                             BottleneckService bottlenecks,
                             ItemContentionService itemContention,
                             HaulPressureService   haulPressure)
    {
        _service        = service;
        _gameData       = gameData;
        _bottlenecks    = bottlenecks;
        _itemContention = itemContention;
        _haulPressure   = haulPressure;

        RowsView = new DataGridCollectionView(Rows);
        RowsView.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(WorklistRowVm.KindText)));
        PinGroupOrder();

        // ⚠️ Re-pinned whenever the sort changes, not set once. Groups are built from the view's
        // sorted sequence, so a column sort decided group order too — sorting by volume put
        // whichever group held the largest single row first, and the groups reshuffled on every
        // header click for a reason nothing on screen explained. Clicking a header replaces the
        // sort wholesale, so the group key has to be put back at the head of it each time; after
        // that the user's sort still applies, inside each group.
        RowsView.SortDescriptions.CollectionChanged += (_, _) => PinGroupOrder();

        // Station Needs, grouped the same way and for the same reason.
        NeedsView = new DataGridCollectionView(Needs);
        NeedsView.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(StationNeedRowVm.Station)));
        PinNeedsGroupOrder();
        NeedsView.SortDescriptions.CollectionChanged += (_, _) => PinNeedsGroupOrder();

        // ⚠️ The same rows, grouped the other way round — not a second query. A need belongs to a
        // station AND to an item; which one is the heading depends on the question being asked
        // ("what does this station want" against "who wants this item"), and building it twice
        // would be two answers that could disagree.
        ItemNeedsView = new DataGridCollectionView(Needs);
        ItemNeedsView.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(StationNeedRowVm.Item)));
        PinItemNeedsGroupOrder();
        ItemNeedsView.SortDescriptions.CollectionChanged += (_, _) => PinItemNeedsGroupOrder();

        PrintPressureView = new DataGridCollectionView(PrintPressure);
        ItemShortagesView = new DataGridCollectionView(ItemShortages);
        HaulPressuresView = new DataGridCollectionView(HaulPressures);
        void PinPrint() => FamilyRows.Pin(PrintPressureView, null, ref _pinningPrint);
        void PinShort() => FamilyRows.Pin(ItemShortagesView, null, ref _pinningShort);
        void PinHaul()  => FamilyRows.Pin(HaulPressuresView, null, ref _pinningHaul);
        PinPrint(); PinShort(); PinHaul();
        PrintPressureView.SortDescriptions.CollectionChanged += (_, _) => PinPrint();
        ItemShortagesView.SortDescriptions.CollectionChanged += (_, _) => PinShort();
        HaulPressuresView.SortDescriptions.CollectionChanged += (_, _) => PinHaul();

        RefreshBottlenecksCommand = ReactiveCommand.CreateFromTask(RefreshBottlenecksAsync);
        RefreshBottlenecksCommand.ThrownExceptions.Subscribe(
            ex => BottleneckStatus = string.Format(WorklistText.BottlenecksError, ex.Message));

        MarketAltsVm  = marketAlts;
        RulesVm  = rules;
        RulesVm.RulesChanged = RefreshAsync;
        CorpAltsVm = corpAlts;
        CorpAltsVm.CorpAltsChanged = RefreshAsync;
        IndustryVm = industry;
        IndustryVm.IndustryChanged = RefreshAsync;
        StationLevelsVm = stationLevels;
        FinalProductsVm = finalProducts;
        StationLevelsVm.LevelsChanged = RefreshAsync;
        CharacterLevelsVm = new WorklistCharacterLevelsViewModel(levelRules, owners, service.Settings, stationLevels.LocationPopulator)
        {
            LevelsChanged = RefreshAsync,
        };
        HaulingVm = hauling;
        HaulingVm.HaulingChanged = RefreshAsync;
        StructuresVm = new WorklistStructuresViewModel(owners, service.Settings)
        {
            StructuresChanged = RefreshAsync,
        };

        // Assigning a market alt unblocks items, so the list should reflect it without a manual
        // refresh — that gap is exactly what makes config feel like it did not take.
        MarketAltsVm.MarketAltsChanged = RefreshAsync;

        RefreshCommand = ReactiveCommand.CreateFromTask(RefreshAsync);
        RefreshNeedsCommand = ReactiveCommand.CreateFromTask(LoadNeedsAsync);
        ClearFiltersCommand = ReactiveCommand.Create(ClearFilters);
        SnoozeCommand  = ReactiveCommand.CreateFromTask<string>(async key =>
        {
            await _service.SnoozeAsync(key, AppClock.UtcNow.AddHours(SnoozeHours));
            await RefreshAsync();
        });

        // The group and park pickers here load once, so without these a new group or park is missing until a restart,
        // and a renamed one keeps its old name: a rule would seem to point at a group that no longer exists.
        _life.OnChanged(DataArea.InventoryLevels, () => _ = ReloadGroupsAsync());
        _life.OnChanged(DataArea.IndyParks, () => _ = IndustryVm.ReloadParksAsync());

        BuildToggles();
        // Built once the app has started, not now: this runs while the app builds its tools, and a
        // first build started here ran the whole time the main window waited for the Overview,
        // slowing every query it made. Never built, the list is stale, so this does build it.
        _ = RefreshIfStaleAsync(TimeSpan.FromMinutes(5));
    }

    private async Task ReloadGroupsAsync()
    {
        await RulesVm.LoadAsync();
        await StationLevelsVm.LoadAsync();
        await CharacterLevelsVm.LoadAsync();
    }

    /// <summary>
    /// The Sources tab. Built from the registered generators rather than a hard-coded list, so
    /// a new generator appears here the moment it is registered.
    /// </summary>
    private void BuildToggles()
    {
        var s = _service.Settings;

        foreach (var g in _service.Generators)
            Sources.Add(new WorklistToggleVm(
                g.DisplayName,
                WorklistText.SourceIncludeTip,
                s.IsSourceEnabled(g.Id),
                on => s.SetSourceEnabledAsync(g.Id, on),
                RefreshAsync));

        // Listed here but not a generator: pending customer orders are demand that the industry
        // and material-purchase generators both read. It belongs on this tab because this is where
        // a player looks to answer "what is the worklist built from".
        Sources.Add(new WorklistToggleVm(
            WorklistText.SourceCustomerOrders,
            WorklistText.SourceCustomerOrdersTip,
            s.PlanCustomerOrders,
            on => s.SetPlanCustomerOrdersAsync(on),
            RefreshAsync));

        // Standing-buy conditions are separate switches because they are separate jobs: an
        // outbid order needs a price change, a missing one needs creating, a low one topping up.
        Conditions.Add(new WorklistToggleVm(WorklistText.ConditionMissing,
            WorklistText.ConditionMissingTip,
            s.RaiseMissing,  on => s.SetConditionAsync("missing", on),  RefreshAsync));
        Conditions.Add(new WorklistToggleVm(WorklistText.ConditionOutbid,
            WorklistText.ConditionOutbidTip,
            s.RaiseOutbid,   on => s.SetConditionAsync("outbid", on),   RefreshAsync));
        Conditions.Add(new WorklistToggleVm(WorklistText.ConditionRunningLow,
            WorklistText.ConditionRunningLowTip,
            s.RaiseLow,      on => s.SetConditionAsync("low", on),      RefreshAsync));
        Conditions.Add(new WorklistToggleVm(WorklistText.ConditionExpiring,
            WorklistText.ConditionExpiringTip,
            s.RaiseExpiring, on => s.SetConditionAsync("expiring", on), RefreshAsync));
    }

    /// <summary>How long the snooze button hides an item for.</summary>
    public const int SnoozeHours = 8;

    private bool _showSnoozed;
    public bool ShowSnoozed
    {
        get => _showSnoozed;
        set { this.RaiseAndSetIfChanged(ref _showSnoozed, value); _ = RefreshCoreAsync(sameRun: true); }
    }

    /// <summary>
    /// Blocked and waiting items are hidden unless asked for.
    ///
    /// The list is read to find something to do now, and an item that cannot be started is not
    /// that — it is context. Left in by default they crowd out the actionable rows, and a list
    /// mostly full of things you cannot do stops being read at all. They stay one click away
    /// because the reasons are worth seeing when planning rather than executing.
    /// </summary>
    private bool _showNotReady;
    public bool ShowNotReady
    {
        get => _showNotReady;
        set
        {
            this.RaiseAndSetIfChanged(ref _showNotReady, value);
            _topShowedNotReady = false;
            _ = RefreshCoreAsync(sameRun: true);
        }
    }

    // Counts live on the toggles themselves rather than only in the status line's "hidden" tail.
    // The tail says nothing once a toggle is on, which is exactly when the reader wants to know
    // how much of what they are looking at is the part they just revealed.
    //
    // Counted over the whole run, not the filtered rows: these describe what the toggle governs,
    // and a number that moved when an unrelated column filter changed would read as the toggle
    // having done something.

    private string _notReadyLabel = WorklistText.ShowNotReady;
    public string NotReadyLabel
    {
        get => _notReadyLabel;
        private set => this.RaiseAndSetIfChanged(ref _notReadyLabel, value);
    }

    private string _snoozedLabel = WorklistText.ShowSnoozed;
    public string SnoozedLabel
    {
        get => _snoozedLabel;
        private set => this.RaiseAndSetIfChanged(ref _snoozedLabel, value);
    }

    // ── Filtering ─────────────────────────────────────────────────────────────
    //
    // Applied over the rows already built rather than by regenerating, so changing a filter is
    // instant. A rebuild takes seconds — every generator re-queries and re-plans — and paying
    // that to hide a few rows would make the filters feel broken.
    //
    // The dropdown options come from the whole unfiltered set and stay put as filters are
    // applied. Options that vanished as you narrowed would make it impossible to widen again
    // without clearing everything first.

    /// <summary>Shown at the top of each dropdown; means no filter on that column. ⚠️ A sentinel
    /// the filters compare against — always this same field, so a translated word still matches
    /// itself.</summary>
    public static readonly string AnyValue = WorklistText.FilterAny;

    private List<WorklistRowVm> _pool = [];

    /// <summary>
    /// Every item the last run produced, before any of the view's filters.
    ///
    /// <para>⚠️ Not <see cref="_pool"/>, which looks unfiltered and is not: it has already had the
    /// show-snoozed and show-not-ready toggles applied. Reading it for the Bottlenecks tab meant
    /// that hiding blocked work hid the very rows the tab exists to count, so the page reported
    /// nothing blocked whenever the grid was set to show only what is ready.</para>
    /// </summary>
    private List<WorklistItem> _runItems = [];

    /// <summary>
    /// Every row this run produced, before the column filters — what the Overview's worklist
    /// sections show. Kept separate from <see cref="Rows"/> so a filter typed in the tool does not
    /// silently reshape a dashboard panel that has no filter row to explain it.
    /// </summary>
    public BulkObservableCollection<WorklistRowVm> PoolRows { get; } = [];

    private DateTimeOffset? _lastRefreshUtc;

    /// <summary>
    /// Rebuilds the worklist only if the last run is older than <paramref name="maxAge"/>.
    ///
    /// <para>⚠️ The Overview refreshes every 60 seconds and a worklist run is expensive — it walks
    /// every generator. Refreshing it on that cadence would put the tool's whole cost on a panel
    /// the user may not be looking at, so the sections accept data that is a few minutes old.</para>
    /// </summary>
    /// <summary>
    /// Rebuilds if the list is older than <paramref name="maxAge"/>, or joins the rebuild already
    /// running, which is as fresh as it gets.
    /// <para>⚠️ Joins rather than starts. At startup the list has never been built, so every caller
    /// found it stale — the Overview and each Overview in a Tool Container, and every Worklist
    /// control on a panel — and each started a whole build of its own, all at once. Every build
    /// plans each item with copies of the price tables, so a desktop with panels on five monitors
    /// ran a dozen of them side by side: gigabytes a second for two minutes, the UI frozen in garbage
    /// collection.</para>
    /// <para>⚠️ And not before the app has started (<see cref="AppStartup"/>). A first build is the
    /// longest thing the app does against the database, and run while the main window waits for the
    /// Overview, it made that wait seconds longer. Asked for by someone — Refresh, a setting — it
    /// doesn't wait.</para>
    /// </summary>
    public Task RefreshIfStaleAsync(TimeSpan maxAge)
    {
        lock (_refreshGate)
            if (_refreshRunning is { IsCompleted: false } running) return running;
        if (_lastRefreshUtc is { } last && (!AutoRefresh || AppClock.UtcNow - last < maxAge))
            return Task.CompletedTask;
        return AppStartup.IsSettled ? StartRefresh(again: false) : AfterStartupAsync();

        async Task AfterStartupAsync()
        {
            await AppStartup.WhenSettledAsync();
            await RefreshIfStaleAsync(maxAge);
        }
    }

    /// <summary>Whether the list has been built at all yet, so an empty one can say it's still coming.</summary>
    public bool HasBuilt => _lastRefreshUtc is not null;

    private readonly object _refreshGate = new();
    private Task? _refreshRunning;
    private bool _refreshAgain;

    private bool _autoRefresh = UiState.GetBool(UiState.WorklistAutoRefresh, true);

    /// <summary>
    /// Whether the list rebuilds itself every few minutes, or only when asked.
    ///
    /// <para>⚠️ Off is for working a plan. A rebuild replans from the live state — where each pilot
    /// is now, which loop gets which cargo — so a hauling loop two stops in came back with its
    /// items reshuffled between the pilots flying it. Refresh, a snooze and a settings change
    /// still rebuild it, since the user asked for each of those.</para>
    /// </summary>
    public bool AutoRefresh
    {
        get => _autoRefresh;
        set
        {
            this.RaiseAndSetIfChanged(ref _autoRefresh, value);
            UiState.SetBool(UiState.WorklistAutoRefresh, value);
        }
    }
    private string _hiddenTail = "";

    public ObservableCollection<string> StateOptions     { get; } = [];
    public ObservableCollection<string> TaskOptions      { get; } = [];
    public ObservableCollection<string> CharacterOptions { get; } = [];
    public ObservableCollection<string> SourceOptions    { get; } = [];
    public ObservableCollection<string> DestOptions      { get; } = [];

    private string _stateFilter     = AnyValue;
    private string _taskFilter      = AnyValue;
    private string _characterFilter = AnyValue;
    private string _sourceFilter    = AnyValue;
    private string _destFilter      = AnyValue;
    private string _descriptionFilter = "";
    private string _noteFilter        = "";

    public string StateFilter       { get => _stateFilter;       set => SetFilter(ref _stateFilter, value); }
    public string TaskFilter        { get => _taskFilter;        set => SetFilter(ref _taskFilter, value); }
    public string CharacterFilter   { get => _characterFilter;   set => SetFilter(ref _characterFilter, value); }
    public string SourceFilter      { get => _sourceFilter;      set => SetFilter(ref _sourceFilter, value); }
    public string DestFilter        { get => _destFilter;        set => SetFilter(ref _destFilter, value); }
    public string DescriptionFilter { get => _descriptionFilter; set => SetFilter(ref _descriptionFilter, value); }
    public string NoteFilter        { get => _noteFilter;        set => SetFilter(ref _noteFilter, value); }

    public ReactiveCommand<Unit, Unit> ClearFiltersCommand { get; private set; } = null!;

    public bool HasFilters =>
        _topKey is not null || _stateFilter != AnyValue || _taskFilter != AnyValue || _characterFilter != AnyValue
        || _sourceFilter != AnyValue || _destFilter != AnyValue
        || _descriptionFilter.Length > 0 || _noteFilter.Length > 0;

    private void SetFilter(ref string field, string? value)
    {
        var v = value ?? AnyValue;
        if (field == v) return;
        field = v;
        this.RaisePropertyChanged(nameof(HasFilters));
        ApplyFilters();
    }

    private void RebuildFilterOptions()
    {
        Fill(StateOptions,     _pool.Select(r => r.ReadinessText));
        Fill(TaskOptions,      _pool.Select(r => r.KindText));
        Fill(CharacterOptions, _pool.Select(r => r.CharacterName));
        Fill(SourceOptions,    _pool.Select(r => r.LocationName));
        Fill(DestOptions,      _pool.Select(r => r.DestinationName));

        // A filter naming something the latest refresh no longer contains would hide every row
        // with no way to tell why, so it falls back to unfiltered.
        Keep(ref _stateFilter,     StateOptions,     nameof(StateFilter));
        Keep(ref _taskFilter,      TaskOptions,      nameof(TaskFilter));
        Keep(ref _characterFilter, CharacterOptions, nameof(CharacterFilter));
        Keep(ref _sourceFilter,    SourceOptions,    nameof(SourceFilter));
        Keep(ref _destFilter,      DestOptions,      nameof(DestFilter));

        // ⚠️ Reconciled in place, never cleared and refilled. Clearing removes the item the
        // dropdown has selected, so the control sets SelectedItem to null and the two-way binding
        // writes that straight back into the filter — before the Keep below can protect it. Every
        // refresh dropped the filters, even when the value was about to reappear in the same list,
        // which is why a refresh looked like it was resetting them on purpose.
        void Fill(ObservableCollection<string> target, IEnumerable<string> values)
        {
            var wanted = new List<string> { AnyValue };
            wanted.AddRange(values
                .Select(v => string.IsNullOrWhiteSpace(v) ? "—" : v)
                .Distinct()
                .OrderBy(v => v, StringComparer.OrdinalIgnoreCase));

            // What has gone, first — so the pass below only ever inserts.
            var keep = wanted.ToHashSet(StringComparer.Ordinal);
            for (var i = target.Count - 1; i >= 0; i--)
                if (!keep.Contains(target[i]))
                    target.RemoveAt(i);

            // Both sides are in the same order, so one pass lines them up. A value that survives
            // is never touched, and that is what keeps the selection alive.
            for (var i = 0; i < wanted.Count; i++)
                if (i >= target.Count || !string.Equals(target[i], wanted[i], StringComparison.Ordinal))
                    target.Insert(i, wanted[i]);

            while (target.Count > wanted.Count) target.RemoveAt(target.Count - 1);
        }

        void Keep(ref string field, ObservableCollection<string> options, string propertyName)
        {
            if (options.Contains(field)) return;
            field = AnyValue;
            this.RaisePropertyChanged(propertyName);
        }
    }

    /// <summary>Keeps the group-key sort first, so groups always appear in the order
    /// <see cref="WorklistRowVm.KindRank"/> defines whatever else is being sorted on.</summary>
    private bool _pinningGroupOrder;

    /// <summary>
    /// The group key first, and a loop's family last: <see cref="WorklistRowVm.FamilyOrder"/>
    /// then <see cref="WorklistRowVm.ChildOrder"/>.
    ///
    /// <para>⚠️ The tail is what keeps a loop's stop rows under it. They carry the loop's own
    /// values for every column, so they tie with it — and with any other row that happens to
    /// share the value sorted on. Last in the sort, the loop's number keeps two families from
    /// interleaving and the child order puts the stops in flying order beneath their loop. A
    /// header click replaces the sort wholesale, so this runs again and puts both back at the end.</para>
    /// </summary>
    private void PinGroupOrder() =>
        FamilyRows.Pin(RowsView, nameof(WorklistRowVm.KindRank), ref _pinningGroupOrder);

    /// <summary>A row, and after it its detail rows when it is open.</summary>
    private static IEnumerable<WorklistRowVm> WithDetail(WorklistRowVm row)
    {
        yield return row;
        if (!row.IsExpanded || !row.CanExpand) yield break;
        foreach (var child in row.Children) yield return child;
        _ = Task.WhenAll(row.Children.Select(c => c.LoadIconAsync()));
    }

    /// <summary>
    /// A loop opened or closed: its stop rows go into the grid under it, or come out.
    ///
    /// <para>⚠️ One at a time rather than a Reset of the whole list. A Reset recycles every row,
    /// and the reader who opened a loop halfway down the list would be thrown back to the top.
    /// A loop's stops are tens of rows, not hundreds, which per-row inserts handle.</para>
    /// </summary>
    /// <summary>
    /// A loop's stop ticked off as hauled: its pick-ups go into the pilot's hold and its drop-offs
    /// are delivered, until the asset poll shows them — see HaulLag — and the list is rebuilt with
    /// that, so the stop leaves the loop and any job it was holding up can start.
    /// </summary>
    public Task MarkHauledAsync(WorklistRowVm stopRow) =>
        RecordAsync(stopRow, stop => stopRow.IsCourierTick
            ? _service.MarkContractedAsync(stop)
            : _service.MarkHauledAsync(stopRow.Item.CharacterId, stop));

    /// <summary>
    /// A hauling-service trip's cargo to correct before it is recorded as contracted: the trip's
    /// manifest to start from, and the most its lane's contracts may hold. Null for a row that is
    /// not such a trip, or is ticked already. See <see cref="ContractedCargoVm"/>.
    /// </summary>
    public ContractedCargoVm? ContractedEditor(WorklistRowVm stopRow)
    {
        if (!stopRow.IsCourierTick || stopRow.Stop is not { } stop || stopRow.Marked) return null;
        var item = stopRow.Item;
        return new ContractedCargoVm(
            _gameData,
            string.Format(WorklistText.ContractedRoute, item.LocationName, item.DestinationName),
            _service.Settings.HaulLaneFor(item.Lane).ContractM3,
            stop.DropOff.Where(l => l.Quantity > 0).Select(l => (l.TypeId, SdeNames.Type(l.TypeId, l.TypeName), l.Quantity)));
    }

    /// <summary>A hauling-service trip ticked off as contracted, with the cargo the reader confirmed.</summary>
    public Task MarkContractedAsync(WorklistRowVm stopRow, IReadOnlyList<(int TypeId, long Quantity)> cargo) =>
        RecordAsync(stopRow, stop => _service.MarkContractedAsync(stop, cargo));

    private async Task RecordAsync(WorklistRowVm stopRow, Func<WorklistHaulStop, Task> record)
    {
        if (stopRow.Stop is not { } stop || stopRow.Marked) return;
        stopRow.Marked = true;
        try
        {
            await Task.Run(() => record(stop));
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            stopRow.Marked = false;
            Errors = string.Format(WorklistText.HaulMarkFailed, ex.Message);
        }
    }

    private void OnRowExpansionChanged(WorklistRowVm row)
    {
        if (row.IsChild || !row.CanExpand) return;

        // Not on screen: ApplyFilters adds them when it is.
        FamilyRows.Toggle(Rows, row, row.IsExpanded, row.Children);
        if (row.IsExpanded) _ = Task.WhenAll(row.Children.Select(c => c.LoadIconAsync()));

        UpdateStatus();
    }

    private bool _pinningNeedsGroupOrder;

    /// <summary>
    /// <see cref="PinGroupOrder"/> for the Station Needs grid.
    ///
    /// <para>Groups here sort on the station name itself rather than a rank: there is no natural
    /// order among stations, and alphabetical is at least the one a reader can predict. Inside a
    /// group the user's own column sort still applies.</para>
    /// </summary>
    private void PinNeedsGroupOrder() =>
        FamilyRows.Pin(NeedsView, nameof(StationNeedRowVm.Station), ref _pinningNeedsGroupOrder);

    /// <summary>A need opened or closed: its "asked for by" rows go into the list under it, or out.</summary>
    private void OnNeedExpansionChanged(StationNeedRowVm row)
    {
        if (row.IsChild || !row.HasDrivers) return;
        FamilyRows.Toggle(Needs, row, row.IsExpanded, row.Children);
    }

    private bool _pinningItemNeedsGroupOrder;

    private void PinItemNeedsGroupOrder() =>
        FamilyRows.Pin(ItemNeedsView, nameof(StationNeedRowVm.Item), ref _pinningItemNeedsGroupOrder);

    private void ApplyFilters()
    {
        // One notification, not one per row: this is the grid's ItemsSource. An open loop brings
        // its stop rows with it.
        Rows.ResetTo(_pool.Where(Matches).SelectMany(WithDetail));

        UpdateStatus();
        this.RaisePropertyChanged(nameof(HasFilters));
    }

    // ── Summary ───────────────────────────────────────────────────────────────
    //
    // ⚠️ Counted off the run, not off the rows on screen — hence WorklistItem rather than
    // WorklistRowVm. The whole point is to say how many items are blocked without having to show
    // the blocked ones, and a count that emptied the moment a filter narrowed the view answered a
    // question nobody was asking. Snoozed items are the one exclusion, matching _readyTotal: those
    // the user has deliberately parked.

    /// <summary>Do now, blocked and no free slot, each with how it divides.</summary>
    public ObservableCollection<TopGroupVm> TopGroups { get; } = [];

    /// <summary>How full each kind of slot is, a full one first.</summary>
    public ObservableCollection<TopSlotVm> TopSlots { get; } = [];

    /// <summary>The first few tasks of the plan, whatever kind they are: the list below is grouped
    /// by kind, so nothing else shows them side by side.</summary>
    public ObservableCollection<NextMoveVm> NextMoves { get; } = [];

    /// <summary>Asks the view to bring a row into sight.</summary>
    public event Action<WorklistRowVm>? ShowRow;

    private string _sinceText = "";
    public string SinceText { get => _sinceText; private set => this.RaiseAndSetIfChanged(ref _sinceText, value); }

    private WorklistRun? _lastRun;

    // Which figure the list is narrowed to, by key so it survives the figures being rebuilt.
    private readonly Dictionary<string, Func<WorklistItem, bool>> _topTests = [];
    private string? _topKey;
    private Func<WorklistItem, bool>? _topTest;

    // The figure turned on "show blocked" to have anything to show, so clearing it turns it off.
    private bool _topShowedNotReady;

    private HashSet<string>? _readyBefore;

    /// <summary>
    /// When the last run finished. Absolute rather than "4 minutes ago": a relative label is only
    /// honest while something keeps it ticking, and every row already carries its own data age.
    /// </summary>
    private string _refreshedText = "";
    public string RefreshedText
    {
        get => _refreshedText;
        private set => this.RaiseAndSetIfChanged(ref _refreshedText, value);
    }

    /// <summary>
    /// How the list is built. Was a permanent paragraph above the grid, read once and then taking
    /// three lines forever. Now shown only when the grid is empty — which is the one moment someone
    /// is asking why there is nothing here.
    /// </summary>
    public static readonly string HelpText = WorklistText.EmptyListHelp;


    private void UpdateSummary(List<WorklistItem> items)
    {
        // ⚠️ Every Ready task lands in exactly one figure, so they sum to the headline beside them.
        // The strip before this one left out finished jobs and every kind that was not a buy, a haul
        // or a pool, and read 234 against a headline of 259.
        static bool Is(WorklistItem i, WorklistStop stop) => i.Stop == stop;

        TopStatVm Stat(string key, string label, Func<WorklistItem, bool> test)
        {
            _topTests[key] = test;
            return new TopStatVm(key, label, items.Count(test), PickTop);
        }

        IReadOnlyList<TopStatVm> Parts(params (string Key, string Label, Func<WorklistItem, bool> Test)[] parts) =>
            [.. parts.Select(p => Stat(p.Key, p.Label, p.Test)).Where(s => s.Value != "0")];

        static bool Ready(WorklistItem i) => i.Readiness == WorklistReadiness.Ready;

        var otherKinds = items
            .Where(i => Ready(i) && i.Kind is not (WorklistKind.Buy or WorklistKind.Haul or WorklistKind.Job))
            .Select(i => i.Kind).Distinct().OrderBy(k => k)
            .Select(k => (Key: $"do:{k}",
                          Label: WorklistRowVm.KindLabel(items.First(i => i.Kind == k)),
                          Test: (Func<WorklistItem, bool>)(i => Ready(i) && i.Kind == k)));

        var groups = new List<TopGroupVm>
        {
            new(WorklistText.TopDoNow, Stat("do", WorklistText.TopDoNow, Ready), Palette.TextBright, Parts(
            [
                ("do:deliver", WorklistText.ChipDeliver,       i => Ready(i) && i.Kind == WorklistKind.Job && i.Pool is null),
                ("do:buy",     WorklistText.ChipBuy,           i => Ready(i) && i.Kind == WorklistKind.Buy),
                ("do:haul",    WorklistText.ChipHaul,          i => Ready(i) && i.Kind == WorklistKind.Haul),
                ("do:mfg",     WorklistText.ChipManufacturing, i => Ready(i) && i.Kind == WorklistKind.Job && i.Pool == IndustryPool.Manufacturing),
                ("do:rea",     WorklistText.ChipReactions,     i => Ready(i) && i.Kind == WorklistKind.Job && i.Pool == IndustryPool.Reaction),
                ("do:sci",     WorklistText.ChipScience,       i => Ready(i) && i.Kind == WorklistKind.Job && i.Pool == IndustryPool.Science),
                .. otherKinds,
            ])),
            new(WorklistText.TopBlocked,
                Stat("blocked", WorklistText.TopBlocked, i => i.Readiness == WorklistReadiness.Blocked), Palette.Bad, Parts(
                ("blocked:mat",   WorklistText.TopMaterials,   i => Is(i, WorklistStop.Materials)),
                ("blocked:inuse", WorklistText.TopPrintsInUse, i => Is(i, WorklistStop.PrintsInUse)),
                ("blocked:none",  WorklistText.TopNoPrintHere, i => Is(i, WorklistStop.NoPrintHere)),
                ("blocked:other", WorklistText.TopOther,       i => Is(i, WorklistStop.Other)))),
            new(WorklistText.TopNoSlot,
                Stat("noslot", WorklistText.TopNoSlot, i => Is(i, WorklistStop.NoSlot)), Palette.Accent, Parts(
                ("noslot:rea", WorklistText.ChipReactions,     i => Is(i, WorklistStop.NoSlot) && i.Pool == IndustryPool.Reaction),
                ("noslot:mfg", WorklistText.ChipManufacturing, i => Is(i, WorklistStop.NoSlot) && i.Pool == IndustryPool.Manufacturing),
                ("noslot:sci", WorklistText.ChipScience,       i => Is(i, WorklistStop.NoSlot) && i.Pool == IndustryPool.Science))),
        };

        // Only when there is any: a timer running out asks nothing of anybody.
        if (items.Any(i => Is(i, WorklistStop.NotDue)))
            groups.Add(new(WorklistText.TopNotDue,
                           Stat("notdue", WorklistText.TopNotDue, i => Is(i, WorklistStop.NotDue)), Palette.TextMuted, []));

        TopGroups.Clear();
        foreach (var g in groups) TopGroups.Add(g);

        _topTest = _topKey is null ? null : _topTests.GetValueOrDefault(_topKey);
        MarkTop();
    }

    private void UpdateTopSlots(IReadOnlyList<SlotPressure> slots)
    {
        TopSlots.Clear();
        foreach (var s in slots.Where(s => s.Capacity > 0).OrderBy(s => s.Free > 0).ThenBy(s => s.Free))
        {
            var pool = s.Pool;
            var full = s.Free == 0;
            var key  = $"slot:{pool}";
            var name = new SlotPressureRowVm(s).Pool;

            // A full pool is about what cannot start, and one with room about what can.
            _topTests[key] = i => i.Pool == pool && (full ? i.Stop == WorklistStop.NoSlot : i.Readiness == WorklistReadiness.Ready);
            TopSlots.Add(new TopSlotVm(
                new TopStatVm(key,
                              full ? string.Format(WorklistText.TopSlotsFull, name, s.InUse, s.Capacity)
                                   : string.Format(WorklistText.TopSlotsFree, name, s.InUse, s.Capacity, s.Free),
                              s.InUse, PickTop),
                full ? Palette.Bad : Palette.TextMuted));
        }
        _topTest = _topKey is null ? null : _topTests.GetValueOrDefault(_topKey);
        MarkTop();
    }

    /// <summary>What changed since the run before, among what can be done. Blocked rows come and go
    /// as the plan shifts, and their count says more than which ones moved.</summary>
    private void NoteChanges(List<WorklistItem> items)
    {
        var ready = items.Where(i => i.Readiness == WorklistReadiness.Ready).Select(i => i.Key).ToHashSet();
        if (_readyBefore is { } before)
        {
            var added = ready.Count(k => !before.Contains(k));
            var gone  = before.Count(k => !ready.Contains(k));
            SinceText = added + gone == 0 ? "" : string.Format(WorklistText.TopSince, added, gone);
        }
        _readyBefore = ready;
    }

    private void UpdateNextMoves(List<WorklistRowVm> pool)
    {
        NextMoves.Clear();
        // Finished jobs first, since delivering frees slots, then what restarts the most stopped
        // work, then the plan's own order. By plan order alone this was three bids on one market.
        foreach (var r in pool.Where(r => r.IsReady && !r.IsSnoozed)
                              .OrderByDescending(r => r.Item.Source == "completed_jobs")
                              .ThenByDescending(r => r.Unblocks)
                              .ThenBy(r => r.Sequence)
                              .Take(MaxNextMoves))
        {
            // A haul's title says how much and not where, which is most of what makes it a task.
            var where = r.IsHaul ? $"{r.LocationName} → {r.DestinationName}" : r.LocationName;
            NextMoves.Add(new NextMoveVm(
                r,
                MoveVerb(r.Item),
                where.Length > 0 ? $"{r.Title}  ·  {where}" : r.Title,
                r.Unblocks > 0 ? string.Format(WorklistText.TopFrees, r.Unblocks) : "",
                k => _ = GoToRowAsync(k)));
        }
    }

    private const int MaxNextMoves = 4;

    /// <summary>What the player does for a task, in a word. Beside a row's title, which names the
    /// thing and not always the errand: "Neodymium × 65,931" could be any of them.</summary>
    private static string MoveVerb(WorklistItem i) => i.Kind switch
    {
        WorklistKind.Buy  => WorklistText.MoveBuy,
        WorklistKind.Haul => WorklistText.MoveHaul,
        WorklistKind.Job  => i.Pool switch
        {
            IndustryPool.Manufacturing => WorklistText.MoveBuild,
            IndustryPool.Reaction      => WorklistText.MoveReact,
            IndustryPool.Science       => InventionGenerator.IsCopyJob(i) ? WorklistText.MoveCopy : WorklistText.MoveInvent,
            _                          => WorklistText.MoveDeliver,
        },
        _ => WorklistRowVm.KindLabel(i),
    };

    private void PickTop(string key)
    {
        if (_topKey == key) { _ = ClearTopAsync(); return; }
        _ = ApplyTopAsync(key);
    }

    private async Task ApplyTopAsync(string key)
    {
        _topKey  = key;
        _topTest = _topTests.GetValueOrDefault(key);
        MarkTop();

        // ⚠️ Blocked rows are not in the pool unless asked for, so a figure counting them would
        // otherwise narrow the list to nothing.
        if (!_showNotReady && _topTest is { } test
            && _runItems.Any(i => test(i) && i.Readiness != WorklistReadiness.Ready))
        {
            _showNotReady      = true;
            _topShowedNotReady = true;
            this.RaisePropertyChanged(nameof(ShowNotReady));
            await RefreshCoreAsync(sameRun: true);
        }
        else ApplyFilters();
    }

    private async Task ClearTopAsync()
    {
        _topKey = null;
        _topTest = null;
        MarkTop();

        if (_topShowedNotReady)
        {
            _showNotReady      = false;
            _topShowedNotReady = false;
            this.RaisePropertyChanged(nameof(ShowNotReady));
            await RefreshCoreAsync(sameRun: true);
        }
        else ApplyFilters();
    }

    private void MarkTop()
    {
        foreach (var g in TopGroups)
        {
            g.Headline.IsActive = g.Headline.Key == _topKey;
            foreach (var p in g.Parts) p.IsActive = p.Key == _topKey;
        }
        foreach (var s in TopSlots) s.Stat.IsActive = s.Stat.Key == _topKey;
    }

    /// <summary>Brings a task into sight, taking off whatever filter was hiding it.</summary>
    private async Task GoToRowAsync(string key)
    {
        if (!Rows.Any(r => !r.IsChild && r.Key == key))
        {
            ClearFilters();
            if (_topShowedNotReady || _topKey is not null) await ClearTopAsync();
        }
        if (Rows.FirstOrDefault(r => !r.IsChild && r.Key == key) is { } row) ShowRow?.Invoke(row);
    }

    private bool Matches(WorklistRowVm r) =>
        (_topTest is null || _topTest(r.Item))
        && Is(_stateFilter,     r.ReadinessText)
        && Is(_taskFilter,      r.KindText)
        && Is(_characterFilter, r.CharacterName)
        && Is(_sourceFilter,    r.LocationName)
        && Is(_destFilter,      r.DestinationName)
        // ⚠️ The title names the item in the interface language, and a name pasted from a website
        // or chat is English — so the row's own item is matched in English too. Not on a haul,
        // whose title names no item and whose TypeName is merely the first line of its manifest.
        && (Has(_descriptionFilter, r.Title)
            || !r.IsHaul && SdeNames.Matches(Models.SdeNameKind.Type, r.TypeId, r.Item.TypeName, _descriptionFilter))
        // The note cell shows the detail, the blocked reason and the snooze line together, so a
        // search over it has to cover all three or it would miss what the reader can see — and
        // what a job is short of, in English, for the same reason as the title above.
        && (Has(_noteFilter, $"{r.Detail} {r.Note} {r.SnoozeText}")
            || r.Item.Shortages.Any(s => s.TypeName.Contains(_noteFilter, StringComparison.OrdinalIgnoreCase)));

    private static bool Is(string filter, string value) =>
        filter == AnyValue
        || string.Equals(filter, string.IsNullOrWhiteSpace(value) ? "—" : value,
                         StringComparison.OrdinalIgnoreCase);

    private static bool Has(string needle, string haystack) =>
        needle.Length == 0
        || haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private void ClearFilters()
    {
        _stateFilter = _taskFilter = _characterFilter = _sourceFilter = _destFilter = AnyValue;
        _descriptionFilter = _noteFilter = "";
        _ = ClearTopAsync();

        foreach (var p in new[] { nameof(StateFilter), nameof(TaskFilter), nameof(CharacterFilter),
                                  nameof(SourceFilter), nameof(DestFilter),
                                  nameof(DescriptionFilter), nameof(NoteFilter) })
            this.RaisePropertyChanged(p);

        ApplyFilters();
    }

    /// <summary>
    /// How many items are actually ready, counted off the data rather than off what is on screen.
    ///
    /// <para>⚠️ Not <c>_pool.Count</c>. The pool is what the two checkboxes allow through, so with
    /// blocked and waiting shown it counted those as ready too — 433 ready where 147 were. Nor is
    /// it <c>Rows.Count</c>: filtering to one character does not make the other characters' work
    /// unready, it just stops showing it.</para>
    /// </summary>
    private int _readyTotal;

    /// <summary>The ready count on its own, for the summary strip's headline figure. Same number
    /// as <see cref="Status"/> opens with — one field, shown twice, rather than two counts that
    /// could disagree.</summary>
    private string _readyCountText = "0";
    public string ReadyCountText { get => _readyCountText; private set => this.RaiseAndSetIfChanged(ref _readyCountText, value); }

    private void UpdateStatus()
    {
        ReadyCountText = _readyTotal.ToString("N0");

        // Tasks, not grid rows: an open loop's stop rows are its detail.
        var shown = Rows.Count(r => !r.IsChild);

        // "Shown" is only worth saying when it differs from the ready count — otherwise the two
        // numbers are the same fact stated twice.
        var shownPart = shown == _readyTotal ? "" : "  ·  " + string.Format(WorklistText.StatusShown, shown);

        // The two optional parts go in as one placeholder, each opening with its own space.
        var tail = shownPart + _hiddenTail;
        Status = _readyTotal == 0
            ? string.Format(WorklistText.StatusNothingReady, tail)
            : string.Format(WorklistText.StatusReady, _readyTotal, tail);
    }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private string _errors = "";
    public string Errors { get => _errors; private set => this.RaiseAndSetIfChanged(ref _errors, value); }
    public bool HasErrors => Errors.Length > 0;

    /// <summary>
    /// Rebuilds the list. Asked while a rebuild is running, it doesn't start a second beside it: one
    /// more runs once that one ends, as what was asked for may have changed since it began (a
    /// setting, a snooze), and however many ask meanwhile, that one run answers them all.
    /// </summary>
    public Task RefreshAsync() => StartRefresh(again: true);

    /// <param name="again">Asked for while one runs: run once more after it. Not for a staleness check,
    /// which the one running answers.</param>
    private Task StartRefresh(bool again)
    {
        TaskCompletionSource done;
        lock (_refreshGate)
        {
            if (_refreshRunning is { IsCompleted: false } running)
            {
                if (again) _refreshAgain = true;
                return running;
            }
            // Marked running before it starts, outside the lock: starting runs code that raises
            // property changes, and anything that asks again from there has to find this one.
            done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _refreshRunning = done.Task;
        }
        _ = RefreshRunsAsync(done);
        return done.Task;
    }

    private async Task RefreshRunsAsync(TaskCompletionSource done)
    {
        try
        {
            while (true)
            {
                lock (_refreshGate) _refreshAgain = false;
                var started = System.Diagnostics.Stopwatch.StartNew();
                await RefreshCoreAsync(sameRun: false);
                StartupTrace.Mark($"Worklist built: {started.ElapsedMilliseconds:N0} ms");
                lock (_refreshGate)
                    if (!_refreshAgain) break;
            }
            done.TrySetResult();
        }
        catch (Exception e)
        {
            done.TrySetException(e);
        }
    }

    /// <param name="sameRun">⚠️ Show the last run differently rather than plan a new one. The two
    /// checkboxes and the summary's figures only change what is on screen, and a rebuild for those
    /// cost seconds and replanned the list under someone working through it.</param>
    private async Task RefreshCoreAsync(bool sameRun)
    {
        IsLoading = true;
        try
        {
            // ⚠️ Task.Run around the whole computation, not just the build. RefreshAsync is
            // called from the UI thread (the Overview's refresh, the toolbar button), and
            // awaiting BuildAsync does NOT get off it: EF Core on SQLite completes its "async"
            // work synchronously, so every generator, every query and every sort below ran
            // inline on the UI thread. That was the freeze — thirteen seconds of worklist build
            // with ten seconds of it holding the UI, once every six minutes.
            //
            // Only the collection updates need the UI thread, and they are the cheap part.
            var (run, unsnoozed, pool, failed) = await Task.Run(async () =>
            {
                var built = sameRun && _lastRun is { } last ? last : await _service.BuildAsync();

                var alive = built.AllItems.Where(i => ShowSnoozed || !i.IsSnoozed).ToList();

                var visible = alive
                    .Where(i => ShowNotReady || i.Readiness == WorklistReadiness.Ready)
                    // Blocked last: the list is read top-down looking for something to do, and an
                    // item that cannot be actioned does not belong at the top of that read.
                    .OrderBy(i => i.Readiness == WorklistReadiness.Blocked ? 1 : 0)
                    // ⚠️ The LIVE priority for anything the planner ranked, not the stamped
                    // one. Priority is inherited during the demand walk and expires as the
                    // work that justified it is planned, so the stamped figure and the figure
                    // the planner actually sorted on are different numbers — and sorting on
                    // the stamped one produced a list running 50, then 30, then 216, then 80
                    // while claiming to be in priority order.
                    .ThenByDescending(i => i.PlanSequence == 0 ? i.Priority : i.SortPriority)
                    // ⚠️ Plan order, before anything alphabetical. Everything the industry
                    // planner raises inherits one priority from the order at the top of its
                    // chain, so priority separates none of it and the sort used to fall through
                    // to the title — presenting a ranked plan as an alphabetical list.
                    .ThenBy(i => i.PlanSequence == 0 ? int.MaxValue : i.PlanSequence)
                    // ⚠️ Below priority, never folded into it. A haul that restarts four
                    // jobs beats one that restarts one, but neither may jump the order band,
                    // where a single step means a whole customer order.
                    .ThenByDescending(i => i.Unblocks)
                    .ThenBy(i => i.CharacterName)
                    .ThenBy(i => i.Title)
                    .ToList();

                // Numbered here, off the ordered list, so the sequence is the default order itself
                // rather than a second guess at it. Built off-thread with everything else — the
                // rows are plain view models until something binds to them.
                var rows = visible.Select((i, n) => new WorklistRowVm(i, n + 1) { ExpansionChanged = OnRowExpansionChanged })
                                  .ToList();

                // Icons fetched together rather than one per row as the grid realises them: they
                // come from a cache that dedupes across refreshes, so a rebuild costs nothing
                // after the first, and starting them here means the column is filled by the time
                // anybody has finished reading the first screen. Not awaited — a missing icon is
                // a blank cell, never a reason to hold up the list.
                _ = Task.WhenAll(rows.Select(r => r.LoadIconAsync()));

                return (built, alive, rows,
                        built.Sections.Where(s => s.Error is not null).ToList());
            });

            await OnUi.InvokeAsync(() =>
            {
                // What the reader had open, carried onto the rebuilt rows before anything binds
                // to them. Rows are new objects every refresh, so a timed regeneration otherwise
                // closes every drawer under somebody mid-read.
                RowExpansion.Carry(_pool, pool);

                _pool     = pool;
                _runItems = run.AllItems.ToList();
                _lastRun  = run;

                // The Overview sections bind here rather than to Rows: they have no filter row of
                // their own, and inheriting whatever the tool happened to be filtered to would make
                // a dashboard panel change behind the user for reasons not visible on it.
                //
                // ⚠️ READY only, and NOT _pool. The pool is what the two CHECKBOXES allow through,
                // so ticking "show blocked / waiting" in the tool silently filled the dashboard
                // with work nobody can start — the same leak the paragraph above warns about,
                // through a control the Overview does not show either. The Overview asks "what is
                // there to do", which is one question with one answer whatever the tool is set to.
                // Snoozed rows go for the same reason: set aside is set aside, and the show-snoozed
                // box is another tool control the dashboard cannot explain.
                //
                // ⚠️ One Reset, not one notification per row. The Overview rebuilds four more
                // bound collections whenever this changes, so an item-by-item fill here was
                // quadratic — see BulkObservableCollection.
                // ⚠️ Built, before the rows change: what watches them asks whether the list has been
                // built yet. The other way round, a Worklist control on a character with nothing
                // ready stayed on "Loading the worklist…", its last change having said "not built".
                _lastRefreshUtc = AppClock.UtcNow;
                PoolRows.ResetTo(pool.Where(r => r.IsReady && !r.IsSnoozed));
                RefreshedText   = string.Format(WorklistText.RefreshedAt, AppClock.LocalDateTime);

                RebuildFilterOptions();
                ApplyFilters();

                var snoozed  = run.AllItems.Count(i => i.IsSnoozed);
                var blocked  = unsnoozed.Count(i => i.Readiness == WorklistReadiness.Blocked);
                var waiting  = unsnoozed.Count(i => i.Readiness == WorklistReadiness.Waiting);

                // Counted here, off the data, so neither checkbox nor filter can change it.
                _readyTotal = unsnoozed.Count(i => i.Readiness == WorklistReadiness.Ready);
                UpdateSummary(unsnoozed);
                if (!sameRun) NoteChanges(unsnoozed);
                UpdateNextMoves(pool);

                // Hidden counts are always reported, even when nothing is actionable. "Nothing to
                // do" beside nine blocked items would be a lie of omission — there is plenty to
                // do, none of it right now.
                NotReadyLabel = string.Format(WorklistText.ShowNotReadyCount, blocked + waiting);
                SnoozedLabel  = string.Format(WorklistText.ShowSnoozedCount, snoozed);

                var hidden = new List<string>();
                if (!ShowNotReady && blocked > 0) hidden.Add(string.Format(WorklistText.HiddenBlocked, blocked));
                if (!ShowNotReady && waiting > 0) hidden.Add(string.Format(WorklistText.HiddenWaiting, waiting));
                if (!ShowSnoozed  && snoozed > 0) hidden.Add(string.Format(WorklistText.HiddenSnoozed, snoozed));

                _hiddenTail = hidden.Count > 0 ? " " + string.Format(WorklistText.HiddenList, string.Join(CommonText.ListSeparator, hidden)) : "";
                UpdateStatus();

                Errors = failed.Count == 0
                    ? ""
                    : string.Join("  ·  ", failed.Select(f => $"{f.DisplayName}: {f.Error}"));
                this.RaisePropertyChanged(nameof(HasErrors));
            });

            // ⚠️ Built with the run, not on a button. Everything it reads is already in memory
            // and the whole pass costs no measurable time, so making the reader press Refresh to
            // see an empty tab fill in was a step that existed only because nothing called it.
            if (!sameRun) await RefreshBottlenecksAsync();
        }
        catch (Exception ex)
        {
            await OnUi.InvokeAsync(() => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
        finally { IsLoading = false; }
    }
}

/// <summary>
/// One configurable switch on the Sources tab. Writes straight through to preferences and asks
/// the worklist to rebuild, because a setting that needs a separate refresh to take effect reads
/// as a setting that did not save.
/// </summary>
public class WorklistToggleVm : ReactiveObject
{
    private readonly Func<bool, Task> _save;
    private readonly Func<Task>       _refresh;
    private bool _isOn;

    public WorklistToggleVm(string label, string description, bool isOn,
                            Func<bool, Task> save, Func<Task> refresh)
    {
        Label       = label;
        Description = description;
        _isOn       = isOn;
        _save       = save;
        _refresh    = refresh;
    }

    public string Label       { get; }
    public string Description { get; }

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (_isOn == value) return;
            this.RaiseAndSetIfChanged(ref _isOn, value);
            _ = Apply(value);
        }
    }

    private async Task Apply(bool value)
    {
        await _save(value);
        await _refresh();
    }
}
