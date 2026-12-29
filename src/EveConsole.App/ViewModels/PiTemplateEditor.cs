using System.Reactive;
using Avalonia;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// One template being changed: its picture, what is selected on it, and what it comes to, worked out anew
/// after every change.
/// </summary>
public sealed class PiTemplateEditor : ReactiveObject
{
    private readonly PiTemplateContext _c;
    private readonly Func<PiTemplateEditor, Task> _save;
    private readonly AppErrorLogger _errorLogger;
    private readonly Stack<(PiTemplate Template, double? Units, double Hours)> _before = new();
    private double _hours;
    private int    _asked;
    // While the boxes are filled from the template, and not by hand.
    private bool   _filling;

    public PiTemplate Template { get; private set; }
    /// <summary>Units a head brings up in an hour, when typed in for this one.</summary>
    public double?    OwnUnits { get; private set; }
    public PiTemplateAssumptions Given => new(OwnUnits ?? _c.Usual.PerHeadHour, _hours);
    public PiTemplateFigures? Figures { get; private set; }
    /// <summary>The figures and the save after the last change: for whoever has to wait for them.</summary>
    public Task Settled { get; private set; } = Task.CompletedTask;

    public PiTemplateEditor(PiLibraryTemplate saved, PiTemplateContext context, Func<PiTemplateEditor, Task> save, AppErrorLogger errorLogger)
    {
        (_c, _save, _errorLogger) = (context, save, errorLogger);
        (Template, OwnUnits, _hours) = (saved.Template, saved.OwnFigure ? saved.Given.UnitsPerHeadHour : null, saved.Given.ProgramHours);
        PlanetTypes = [.. _c.Data.PlanetTypes.Keys.Where(p => _c.Data.StructureOn(p, PiPinKind.Launchpad) is not null || p == Template.PlanetTypeId)
            .Select(p => new Choice<int>(p, _c.Planet(p))).OrderBy(p => p.Label, StringComparer.CurrentCultureIgnoreCase)];
        UndoCommand       = ReactiveCommand.Create(Undo, this.WhenAnyValue(x => x.CanUndo));
        RemoveCommand     = ReactiveCommand.Create(RemoveSelected);
        RerouteCommand    = ReactiveCommand.Create(() => Apply(t => t.Rerouted(_c.Data, Given)));
        AddRouteCommand   = ReactiveCommand.Create(AddRoute);
        Show();
        Settled = WorkOutAsync(save: false);
    }

    public ReactiveCommand<Unit, Unit> UndoCommand     { get; }
    public ReactiveCommand<Unit, Unit> RemoveCommand   { get; }
    public ReactiveCommand<Unit, Unit> RerouteCommand  { get; }
    public ReactiveCommand<Unit, Unit> AddRouteCommand { get; }

    // ── Changes ──────────────────────────────────────────────────────────────

    /// <summary>A change to the template: what it looked like is remembered, and the rest follows.</summary>
    private void Apply(Func<PiTemplate, PiTemplate> change)
    {
        var after = change(Template);
        if (ReferenceEquals(after, Template)) return;
        Remember();
        Template = after;
        After();
    }

    /// <summary>One that its routes should follow, as long as they were set up and not laid by hand.</summary>
    private void Change(Func<PiTemplate, PiTemplate> change) => Apply(t => change(t) is var after && ReferenceEquals(after, t) ? t : t.Changed(_ => after, _c.Data, Given));

    private void Remember()
    {
        _before.Push((Template, OwnUnits, _hours));
        CanUndo = true;
    }

    private void Undo()
    {
        if (!_before.TryPop(out var was)) return;
        (Template, OwnUnits, _hours) = was;
        CanUndo = _before.Count > 0;
        After();
    }

    private bool _canUndo;
    public bool CanUndo { get => _canUndo; private set => this.RaiseAndSetIfChanged(ref _canUndo, value); }

    private void After()
    {
        if (_pin is { } p && p >= Template.Pins.Count) _pin = null;
        if (_link is { } l && !Template.Links.Any(x => x.Joins(l.A, l.B))) _link = null;
        Show();
        Settled = WorkOutAsync(save: true);
    }

    private async Task WorkOutAsync(bool save)
    {
        var mine = ++_asked;
        try
        {
            var (t, given) = (Template, Given);
            var f = await Task.Run(() => PiTemplateFigures.For(t, given, _c.On));
            // Changed again meanwhile: that change's figures are on their way, and are what is saved.
            if (mine != _asked) return;
            Figures = f;
            ShowFigures(f);
            if (save) await _save(this);
        }
        catch (Exception ex) { _errorLogger.Log(nameof(PiTemplateEditor), "Figures", ex); }
    }

    // ── The whole of it ──────────────────────────────────────────────────────

    public IReadOnlyList<Choice<int>> PlanetTypes { get; }

    public string Name
    {
        get => Template.Name;
        set
        {
            var name = PiTemplateText.CleanName(value ?? "");
            if (!_filling && name.Length > 0 && name != Template.Name) Apply(t => t with { Name = name });
            else this.RaisePropertyChanged();
        }
    }

    public Choice<int>? PlanetType
    {
        get => PlanetTypes.FirstOrDefault(p => p.Value == Template.PlanetTypeId);
        set { if (!_filling && value is { } p && p.Value != Template.PlanetTypeId) Change(t => t.OnPlanetType(p.Value, _c.Data)); }
    }

    public decimal? Level
    {
        get => Template.CommandCenterLevel;
        set { if (!_filling && value is { } v && (int)v != Template.CommandCenterLevel) Apply(t => t with { CommandCenterLevel = Math.Clamp((int)v, 0, PiCommandCenter.MaxLevel) }); }
    }

    public decimal? Diameter
    {
        get => (decimal)Math.Round(Template.DiameterKm, 1);
        set { if (!_filling && value is >= 100 and <= 1_000_000 && value != Diameter) Apply(t => t with { DiameterKm = (double)value.Value }); }
    }

    /// <summary>Empty goes by the user's own extractors.</summary>
    public decimal? Units
    {
        get => OwnUnits is { } own ? (decimal)own : null;
        set
        {
            var own = value is > 0 ? (double?)Math.Min((double)value.Value, 1_000_000) : null;
            if (_filling || own == OwnUnits) return;
            Remember();
            OwnUnits = own;
            Again();
        }
    }
    public string UnitsHint => _c.Usual.PerHeadHour.ToString("N0");
    public string UnitsTip  => string.Format(_c.Usual.FromColonies ? PiText.TipTemplateUnits : PiText.TipTemplateUnitsNone, UnitsHint);

    public decimal? Program
    {
        get => (decimal)_hours;
        set
        {
            if (_filling || value is not { } v || (double)v == _hours) return;
            Remember();
            _hours = Math.Clamp((double)v, PiTemplateAssumptions.LeastProgramHours, PiTemplateAssumptions.MostProgramHours);
            Again();
        }
    }

    // What an extractor's route carries depends on what it is taken to bring up.
    private void Again()
    {
        Template = Template with
        {
            Routes = [.. Template.Routes.Select(r => _c.Data.KindOf(Template.Pins[r.From].TypeId) == PiPinKind.ExtractorControlUnit
                ? r with { Quantity = PiTemplates.MostFrom(Template.Pins[r.From].Heads, _c.Data, Given) } : r)],
        };
        After();
    }

    // ── What it comes to ─────────────────────────────────────────────────────

    public string CpuText     { get; private set; } = "";
    public string PowerText   { get; private set; } = "";
    public IBrush CpuColor    { get; private set; } = Palette.TextPrimary;
    public IBrush PowerColor  { get; private set; } = Palette.TextPrimary;
    public string ProfitText  { get; private set; } = "";
    public IBrush ProfitColor { get; private set; } = Palette.TextPrimary;
    public string ProfitTip   { get; private set; } = "";
    public string MakesText   { get; private set; } = "";
    public string TakesText   { get; private set; } = "";
    public bool   HasTakes    => TakesText.Length > 0;
    public string AloneText   { get; private set; } = "";
    public bool   IsEstimate  { get; private set; }
    public IReadOnlyList<PiPeriodLineVm> Problems { get; private set; } = [];
    public bool   NoProblems  => Problems.Count == 0 && Figures is not null;

    private void ShowFigures(PiTemplateFigures f)
    {
        if (f.Capacity is { } use)
        {
            CpuText    = string.Format(PiText.TemplateCpu, use.CpuUsed, use.Cpu, Math.Ceiling(use.CpuShare * 100).ToString("N0"));
            PowerText  = string.Format(PiText.TemplatePower, use.PowerUsed, use.Power, Math.Ceiling(use.PowerShare * 100).ToString("N0"));
            CpuColor   = use.CpuShare   > 1 ? Palette.Bad : Palette.TextPrimary;
            PowerColor = use.PowerShare > 1 ? Palette.Bad : Palette.TextPrimary;
        }
        else (CpuText, PowerText) = ("", "");
        ProfitText  = string.Format(PiText.PerDay, MarketFmt.Isk(f.Economics.ProfitPerDay));
        ProfitColor = f.Economics.ProfitPerDay >= 0 ? Palette.Good : Palette.Bad;
        ProfitTip   = string.Format(PiText.TipTemplateProfit, (_c.On.Rate.Rate * 100).ToString("0.##"));
        MakesText   = PiTemplateWording.PerDay(f.Forecast.Exports.Select(x => (x.TypeId, x.ExportedPerDay)), _c);
        TakesText   = PiTemplateWording.PerDay(f.Forecast.Imports.Select(x => (x.TypeId, x.ImportedPerDay)), _c);
        AloneText   = PiTemplateWording.Alone(f);
        IsEstimate  = f.IsEstimate;
        Problems    = [.. f.Problems.Select(p => new PiPeriodLineVm(PiTemplateWords.Problem(p, f.Template, _c.Name), p.Stops ? Palette.Bad : Palette.Warn))];
        foreach (var name in new[] { nameof(CpuText), nameof(PowerText), nameof(CpuColor), nameof(PowerColor), nameof(ProfitText), nameof(ProfitColor), nameof(ProfitTip),
                                     nameof(MakesText), nameof(TakesText), nameof(HasTakes), nameof(AloneText), nameof(IsEstimate), nameof(Problems), nameof(NoProblems) })
            this.RaisePropertyChanged(name);
        // A structure with something wrong is ringed on the picture.
        var wrong = f.Problems.SelectMany(p => new[] { (p.Pin, p.Stops), (p.Other, p.Stops) }).Where(x => x.Item1 is not null).GroupBy(x => x.Item1!.Value).ToDictionary(g => g.Key, g => g.Any(x => x.Item2));
        foreach (var pin in Pins) pin.Wrong = wrong.TryGetValue(pin.Index, out var stops) ? stops : null;
        this.RaisePropertyChanged(nameof(LinkLoadText));
    }

    // ── The picture ──────────────────────────────────────────────────────────

    public const double Width = 640, Height = 400;
    private const double Padding = 28;
    public double FrameWidth  => Width;
    public double FrameHeight => Height;

    public BulkObservableCollection<PiTemplateMapPin>  Pins  { get; } = [];
    public BulkObservableCollection<PiTemplateMapLink> Links { get; } = [];
    /// <summary>What can be built on this planet type.</summary>
    public IReadOnlyList<PiTemplateKind> Kinds { get; private set; } = [];

    private PiTemplateGround _ground = new([]);
    private double _scale = 1, _midE, _midN;

    private void Show()
    {
        _filling = true;
        try
        {
            _ground = new(Template.Pins);
            var at = Template.Pins.Select(_ground.Of).ToList();
            // Never so near that three structures fill the frame.
            const double least = PiTemplateEdits.Apart * 5;
            var (minE, maxE, minN, maxN) = at.Count == 0 ? (0, 0, 0, 0) : (at.Min(p => p.East), at.Max(p => p.East), at.Min(p => p.North), at.Max(p => p.North));
            (_midE, _midN) = ((minE + maxE) / 2, (minN + maxN) / 2);
            _scale = Math.Min((Width - 2 * Padding) / Math.Max(least, maxE - minE), (Height - 2 * Padding) / Math.Max(least, maxN - minN));
            var size = Math.Clamp(PiTemplateEdits.Apart * _scale * 0.8, 14, 40);

            Pins.ResetTo(Template.Pins.Select((p, i) => new PiTemplateMapPin(i, p.ProductTypeId ?? p.TypeId, size, KindRing(p), Tip(i))
            {
                Middle = OnScreen(at[i].East, at[i].North), IsSelected = i == _pin,
            }).ToList());
            ShowLinks();
            Kinds = [.. new[] { (PiPinKind.ExtractorControlUnit, PiProcessorTier.None), (PiPinKind.Processor, PiProcessorTier.Basic), (PiPinKind.Processor, PiProcessorTier.Advanced),
                                (PiPinKind.Processor, PiProcessorTier.HighTech), (PiPinKind.Storage, PiProcessorTier.None), (PiPinKind.Launchpad, PiProcessorTier.None) }
                .Select(k => (Kind: k.Item1, Tier: k.Item2, Type: _c.Data.StructureOn(Template.PlanetTypeId, k.Item1, k.Item2) ?? 0)).Where(k => k.Type > 0)
                .Select(k => new PiTemplateKind(k.Kind, k.Tier, k.Type, string.Format(PiText.TipTemplateAdd, _c.Name(k.Type))))];
            foreach (var name in new[] { nameof(Name), nameof(PlanetType), nameof(Level), nameof(Diameter), nameof(Units), nameof(Program), nameof(Kinds) }) this.RaisePropertyChanged(name);
            ShowSelected();
        }
        finally { _filling = false; }
    }

    private void ShowLinks() => Links.ResetTo(Template.Links.Select(l => new PiTemplateMapLink(l.A, l.B, Pins[l.A].Middle, Pins[l.B].Middle, 1.5 + 0.5 * l.Level,
        _link is { } s && l.Joins(s.A, s.B) ? Palette.Accent : Palette.BorderStrong, string.Format(PiText.LinkBetween, Called(l.A), Called(l.B)))).ToList());

    // North up: the screen's y runs down.
    private Point OnScreen(double east, double north) => new(Width / 2 + (east - _midE) * _scale, Height / 2 - (north - _midN) * _scale);

    private IBrush KindRing(PiTemplatePin p) => _c.Data.KindOf(p.TypeId) switch
    {
        PiPinKind.ExtractorControlUnit           => Palette.Info,
        PiPinKind.Storage or PiPinKind.Launchpad => Palette.Accent,
        _                                        => Palette.BorderStrong,
    };

    private string Called(int pin) => PiTemplateWords.Pin(Template, pin, _c.Name);
    private string Tip(int pin)
    {
        var p = Template.Pins[pin];
        return p.ProductTypeId is not { } made ? Called(pin)
            : Called(pin) + "\n" + _c.Name(made) + (p.Heads > 0 ? "\n" + Plurals.Format(PiText.ResourceManager, nameof(PiText.HeadsOther), p.Heads) : "");
    }

    /// <summary>A structure pressed: selected, or linked to the one selected while linking.</summary>
    public void Press(int pin)
    {
        if (_linking && _pin is { } from && from != pin)
        {
            Change(t => t.Links.Any(l => l.Joins(from, pin)) ? t.Unlink(from, pin) : t.Link(from, pin));
            return;
        }
        Select(pin, null);
    }

    public void PressLink(PiTemplateMapLink link) => Select(null, (link.A, link.B));

    /// <summary>A structure held and moved: it and its links follow; the rest waits until it is let go.</summary>
    public void Drag(int pin, Point to)
    {
        if (_linking || pin >= Pins.Count) return;
        Pins[pin].Middle = new(Math.Clamp(to.X, 0, Width), Math.Clamp(to.Y, 0, Height));
        ShowLinks();
    }

    public void Drop(int pin)
    {
        if (_linking || pin >= Pins.Count) return;
        var at = Pins[pin].Middle;
        var to = Template.Moved(pin, _ground, _midE + (at.X - Width / 2) / _scale, _midN - (at.Y - Height / 2) / _scale);
        // No room there: back to where it was.
        if (ReferenceEquals(to, Template)) Show(); else Apply(_ => to);
    }

    public void Build(PiTemplateKind kind)
    {
        var pins = Template.Pins.Count;
        Change(t => t.Build(kind.Kind, kind.Tier, _pin, _c.Data));
        if (Template.Pins.Count > pins) Select(pins, null);
    }

    private bool _linking;
    public bool Linking { get => _linking; set => this.RaiseAndSetIfChanged(ref _linking, value); }

    // ── What is selected ─────────────────────────────────────────────────────

    private int? _pin;
    private (int A, int B)? _link;

    private void Select(int? pin, (int, int)? link)
    {
        (_pin, _link) = (pin, link);
        foreach (var p in Pins) p.IsSelected = p.Index == pin;
        ShowLinks();
        var was = _filling;
        _filling = true;
        try { ShowSelected(); } finally { _filling = was; }
    }

    private void ShowSelected()
    {
        Products = _pin is { } p ? [.. Template.CanMake(p, _c.Data)
            .Select(x => (Tier: _c.Data.TierOf(x), Choice: new Choice<int>(x, string.Format(PiText.FinderProductTier, $"P{(int)(_c.Data.TierOf(x) ?? PiTier.P0)}", _c.Name(x)))))
            .OrderBy(x => x.Tier).ThenBy(x => x.Choice.Label, StringComparer.CurrentCultureIgnoreCase).Select(x => x.Choice)] : [];
        Routes = _pin is { } at ? [.. Template.Routes.Where(r => r.From == at || r.To == at).Select(r => new PiTemplateRouteRow(r, string.Format(r.From == at ? PiText.RouteOut : PiText.RouteIn,
            r.Quantity.ToString("N0"), _c.Name(r.TypeId), Called(r.From == at ? r.To : r.From)), string.Join(" → ", r.Path.Select(Called))))] : [];
        SendItems = _pin is { } from ? [.. Template.CanSend(from, _c.Data).Select(x => new Choice<int>(x, _c.Name(x))).OrderBy(x => x.Label, StringComparer.CurrentCultureIgnoreCase)] : [];
        foreach (var name in new[] { nameof(HasPin), nameof(HasLink), nameof(HasNeither), nameof(SelectedName), nameof(Products), nameof(HasProducts), nameof(Product), nameof(HasHeads),
                                     nameof(Heads), nameof(Routes), nameof(SendItems), nameof(HasSendItems), nameof(LinkLevel), nameof(LinkLoadText) })
            this.RaisePropertyChanged(name);
        SendItem = SendItems.FirstOrDefault(x => x.Value == _sendItem?.Value) ?? (SendItems.Count > 0 ? SendItems[0] : null);
    }

    public bool   HasPin       => _pin is not null;
    public bool   HasLink      => _link is not null;
    public bool   HasNeither   => _pin is null && _link is null;
    public string SelectedName => _pin is { } p ? Called(p) : _link is { } l ? string.Format(PiText.LinkBetween, Called(l.A), Called(l.B)) : "";

    public IReadOnlyList<Choice<int>> Products { get; private set; } = [];
    public bool HasProducts => Products.Count > 0;
    public Choice<int>? Product
    {
        get => _pin is { } p ? Products.FirstOrDefault(x => x.Value == Template.Pins[p].ProductTypeId) : null;
        set { if (!_filling && _pin is { } p && value is { } v && v.Value != Template.Pins[p].ProductTypeId) Change(t => t.Making(p, v.Value, _c.Data)); }
    }

    public bool HasHeads => _pin is { } p && _c.Data.KindOf(Template.Pins[p].TypeId) == PiPinKind.ExtractorControlUnit;
    public decimal? Heads
    {
        get => _pin is { } p ? Template.Pins[p].Heads : null;
        set
        {
            if (_filling || _pin is not { } p || value is not { } v || (int)v == Template.Pins[p].Heads) return;
            var heads = Math.Clamp((int)v, 0, PiTemplateText.MaxHeads);
            // Its routes carry what that many heads bring up.
            Apply(t => t.WithPin(p, t.Pins[p] with { Heads = heads }) with
            {
                Routes = [.. t.Routes.Select(r => r.From == p ? r with { Quantity = PiTemplates.MostFrom(heads, _c.Data, Given) } : r)],
            });
        }
    }

    public IReadOnlyList<PiTemplateRouteRow> Routes { get; private set; } = [];
    public void RemoveRoute(PiTemplateRouteRow row) => Apply(t => t with { Routes = [.. t.Routes.Where(r => r != row.Route)] });

    public IReadOnlyList<Choice<int>> SendItems { get; private set; } = [];
    public bool HasSendItems => SendItems.Count > 0;
    private Choice<int>? _sendItem;
    public Choice<int>? SendItem
    {
        get => _sendItem;
        set
        {
            this.RaiseAndSetIfChanged(ref _sendItem, value);
            SendTargets = _pin is { } p && value is { } item ? [.. Template.CanSendTo(p, item.Value, _c.Data).Select(x => new Choice<int>(x, Called(x)))] : [];
            this.RaisePropertyChanged(nameof(SendTargets));
            SendTo = SendTargets.FirstOrDefault(x => x.Value == _sendTo?.Value) ?? (SendTargets.Count > 0 ? SendTargets[0] : null);
        }
    }
    public IReadOnlyList<Choice<int>> SendTargets { get; private set; } = [];
    private Choice<int>? _sendTo;
    public Choice<int>? SendTo { get => _sendTo; set => this.RaiseAndSetIfChanged(ref _sendTo, value); }

    private void AddRoute()
    {
        if (_pin is { } p && _sendItem is { } item && _sendTo is { } to) Apply(t => t.Route(p, to.Value, item.Value, _c.Data, Given));
    }

    public decimal? LinkLevel
    {
        get => _link is { } l ? Template.Links.FirstOrDefault(x => x.Joins(l.A, l.B))?.Level : null;
        set { if (!_filling && _link is { } l && value is { } v && (int)v != LinkLevel) Apply(t => t.WithLinkLevel(l.A, l.B, (int)v)); }
    }
    public string LinkLoadText => _link is { } l && Template.Links.FirstOrDefault(x => x.Joins(l.A, l.B)) is { } link
        ? string.Format(PiText.LinkLoad, Math.Ceiling(PiTemplateCheck.LinkLoad(Template, link, _c.Data, Given) * 100).ToString("N0")) : "";

    private void RemoveSelected()
    {
        if (_pin is { } p) { _pin = null; Change(t => t.Without(p)); }
        else if (_link is { } l) { _link = null; Change(t => t.Unlink(l.A, l.B)); }
    }
}

/// <summary>A structure on the picture.</summary>
public sealed class PiTemplateMapPin(int index, int iconTypeId, double size, IBrush ring, string tip) : ReactiveObject
{
    public int    Index      => index;
    public int    IconTypeId => iconTypeId;
    public double Size       => size;
    public string Tip        => tip;
    public CornerRadius Corner => new(size / 2);

    private Point _middle;
    public Point Middle
    {
        get => _middle;
        set { this.RaiseAndSetIfChanged(ref _middle, value); this.RaisePropertyChanged(nameof(X)); this.RaisePropertyChanged(nameof(Y)); }
    }
    public double X => _middle.X - size / 2;
    public double Y => _middle.Y - size / 2;

    private bool _selected;
    public bool IsSelected { get => _selected; set { this.RaiseAndSetIfChanged(ref _selected, value); this.RaisePropertyChanged(nameof(Ring)); this.RaisePropertyChanged(nameof(Thickness)); } }

    private bool? _wrong;
    /// <summary>True when it cannot be built so, false when it only does less than it could, null when nothing is wrong.</summary>
    public bool? Wrong { get => _wrong; set { this.RaiseAndSetIfChanged(ref _wrong, value); this.RaisePropertyChanged(nameof(Ring)); this.RaisePropertyChanged(nameof(Thickness)); } }

    public IBrush    Ring      => _selected ? Palette.TextBright : _wrong switch { true => Palette.Bad, false => Palette.Warn, _ => ring };
    public Thickness Thickness => new(_selected ? 3 : _wrong is null ? 1.5 : 2.5);
}

public sealed record PiTemplateMapLink(int A, int B, Point From, Point To, double Thickness, IBrush Color, string Tip);

/// <summary>A structure that can be added.</summary>
public sealed record PiTemplateKind(PiPinKind Kind, PiProcessorTier Tier, int TypeId, string Tip);

/// <summary>A route of the selected structure.</summary>
public sealed record PiTemplateRouteRow(PiTemplateRoute Route, string Text, string Tip);
