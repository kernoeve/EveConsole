using System.Reactive;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>What every template is shown with: the figures' setting, names, and the user's usual yield.</summary>
public sealed record PiTemplateContext(PiTemplateFigures.Setting On, IReadOnlyDictionary<int, string> Names, PiUsualYield Usual)
{
    public PiStaticData Data => On.Data;
    public string Name(int typeId) => PiNames.Type(typeId, Names.GetValueOrDefault(typeId));
    public string Planet(int typeId) => PiNames.PlanetType(typeId, Names.GetValueOrDefault(typeId, ""), Data.PlanetTypes.GetValueOrDefault(typeId, ""));
}

/// <summary>
/// The Planetary Industry tool's Templates tab: the library, whose list is also the comparison, and an
/// editor for the one picked. Every change is kept as it is made, and can be undone while it stays picked.
/// </summary>
public sealed class PiTemplatesViewModel(PiTemplateLibrary library, PiService pi, AppErrorLogger errorLogger) : ReactiveObject
{
    private PiTemplateContext? _context;
    private int _asked;

    public BulkObservableCollection<PiTemplateRow> Rows { get; } = [];

    private PiTemplateRow? _selected;
    public PiTemplateRow? Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            this.RaiseAndSetIfChanged(ref _selected, value);
            this.RaisePropertyChanged(nameof(HasSelection));
            Editor = value is { } row && _context is { } c ? new PiTemplateEditor(row.Saved, c, e => SaveAsync(row, e), errorLogger) : null;
        }
    }
    public bool HasSelection => _selected is not null;

    private PiTemplateEditor? _editor;
    public PiTemplateEditor? Editor { get => _editor; private set => this.RaiseAndSetIfChanged(ref _editor, value); }

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    /// <summary>The planet types a new one can be for.</summary>
    public IReadOnlyList<Choice<int>> PlanetTypes { get; private set; } = [];

    /// <summary>Asks before something is deleted. Wired by the view.</summary>
    public Func<string, Task<bool>>? ShowConfirm { get; set; }

    public ReactiveCommand<Unit, Unit> NewCommand       => field ??= ReactiveCommand.CreateFromTask(NewAsync);
    public ReactiveCommand<Unit, Unit> DuplicateCommand => field ??= ReactiveCommand.CreateFromTask(DuplicateAsync, this.WhenAnyValue(x => x.HasSelection));
    public ReactiveCommand<Unit, Unit> DeleteCommand    => field ??= ReactiveCommand.CreateFromTask(DeleteAsync, this.WhenAnyValue(x => x.HasSelection));

    /// <summary>The tab is on screen: the library and today's prices are read.</summary>
    /// <param name="select">The one to pick; otherwise the one picked before.</param>
    public async Task ShownAsync(int? select = null)
    {
        var mine = ++_asked;
        try
        {
            var (context, rows) = await Task.Run(async () =>
            {
                var on    = await library.SettingAsync().ConfigureAwait(false);
                var names = await pi.TypeNamesAsync([.. on.Data.PinTypes.Keys, .. on.Data.Commodities.Keys, .. on.Data.PlanetTypes.Keys]).ConfigureAwait(false);
                var c     = new PiTemplateContext(on, names, await library.UsualYieldAsync().ConfigureAwait(false));
                var all   = await library.ListAsync().ConfigureAwait(false);
                return (c, all.AsParallel().AsOrdered().WithDegreeOfParallelism(2)
                    .Select(t => new PiTemplateRow(t, PiTemplateFigures.For(t.Template, t.Given, on), c)).ToList());
            });
            if (mine != _asked) return;
            _context    = context;
            PlanetTypes = [.. context.Data.PlanetTypes.Keys.Where(p => context.Data.StructureOn(p, PiPinKind.Launchpad) is not null)
                .Select(p => new Choice<int>(p, context.Planet(p))).OrderBy(p => p.Label, StringComparer.CurrentCultureIgnoreCase)];
            this.RaisePropertyChanged(nameof(PlanetTypes));
            var keep = select ?? _selected?.Saved.Id;
            Rows.ResetTo(rows);
            Selected = rows.FirstOrDefault(r => r.Saved.Id == keep) ?? (_selected is null ? rows.FirstOrDefault() : null);
            Count();
        }
        catch (Exception ex) { if (mine == _asked) Failed("Open", ex); }
    }

    private void Count() => Status = Plurals.Format(PiText.ResourceManager, nameof(PiText.TemplatesCountOther), Rows.Count);

    private void Failed(string what, Exception ex)
    {
        errorLogger.Log(nameof(PiTemplatesViewModel), what, ex);
        Status = string.Format(CommonText.ErrorWithMessage, ex.Message);
    }

    // ── Into the library ─────────────────────────────────────────────────────

    private async Task NewAsync()
    {
        if (_context is not { } c || PlanetTypes.Count == 0) return;
        // Barren planets are what most colonies that only make things stand on.
        var planet = PlanetTypes.FirstOrDefault(p => p.Value == 2016) ?? PlanetTypes[0];
        await KeepAsync([PiTemplateEdits.New(PiText.TemplateNewName, planet.Value, c.Data)]);
    }

    private async Task DuplicateAsync()
    {
        if (_editor is not { } e) return;
        await KeepAsync([e.Template with { Name = string.Format(PiText.TemplateDuplicateName, e.Template.Name) }], e.OwnUnits, e.Given.ProgramHours);
    }

    /// <summary>Texts pasted or read from files, each with what to call it if it has no name. Those that
    /// are templates are kept, and the first that is none says why.</summary>
    public async Task AddAsync(IReadOnlyList<(string Text, string Name)> texts)
    {
        var good = new List<PiTemplate>();
        string? refused = null;
        foreach (var (text, name) in texts)
        {
            try { good.Add(await Task.Run(() => library.ReadAsync(text, name))); }
            catch (PiTemplateException ex) { refused ??= texts.Count == 1 ? ex.Message : string.Format(PiText.TemplateRefused, name, ex.Message); }
        }
        if (good.Count > 0) await KeepAsync(good);
        if (refused is not null) Status = refused;
    }

    /// <summary>One of the user's colonies, kept as a template.</summary>
    public async Task AddColonyAsync(long characterId, int planetId, string name)
    {
        try
        {
            if (await Task.Run(() => library.FromColonyAsync(characterId, planetId, name)) is { } t) await KeepAsync([t]);
        }
        catch (Exception ex) { Failed("Colony", ex); }
    }

    /// <summary>One of the user's colonies as the text the game takes; null when it is gone.</summary>
    public async Task<string?> ColonyTextAsync(long characterId, int planetId, string name)
        => await Task.Run(() => library.FromColonyAsync(characterId, planetId, name)) is { } t ? PiTemplateText.Write(t) : null;

    public void Say(string text) => Status = text;

    private async Task KeepAsync(IReadOnlyList<PiTemplate> templates, double? units = null, double hours = PiTemplateAssumptions.DefaultProgramHours)
    {
        try
        {
            var first = 0;
            foreach (var t in templates)
            {
                var id = await Task.Run(() => library.SaveAsync(null, t, units, hours));
                if (first == 0) first = id;
            }
            await ShownAsync(first);
        }
        catch (Exception ex) { Failed("Keep", ex); }
    }

    private async Task DeleteAsync()
    {
        if (_selected is not { } row) return;
        if (ShowConfirm is { } ask && !await ask(string.Format(PiText.TemplateDeleteConfirm, row.Name))) return;
        try
        {
            await Task.Run(() => library.DeleteAsync(row.Saved.Id));
            var at = Rows.IndexOf(row);
            Rows.Remove(row);
            Selected = Rows.Count == 0 ? null : Rows[Math.Clamp(at, 0, Rows.Count - 1)];
            Count();
        }
        catch (Exception ex) { Failed("Delete", ex); }
    }

    // ⚠️ One after another: two quick edits saved at once could land in either order, and the older one last.
    private Task _saving = Task.CompletedTask;
    private Task SaveAsync(PiTemplateRow row, PiTemplateEditor e)
    {
        var saved = new PiLibraryTemplate(row.Saved.Id, e.Template, e.Given, e.OwnUnits is not null, AppClock.UtcNow);
        if (e.Figures is { } f && _context is { } c) row.Set(saved, f, c);
        var (own, before) = (e.OwnUnits, _saving);
        return _saving = Then();

        async Task Then()
        {
            await before;
            try { await Task.Run(() => library.SaveAsync(saved.Id, saved.Template, own, saved.Given.ProgramHours)); }
            catch (Exception ex) { Failed("Save", ex); }
        }
    }
}

/// <summary>One template of the list, with what it comes to.</summary>
public sealed class PiTemplateRow : ReactiveObject
{
    public PiLibraryTemplate Saved { get; private set; }

    public string Name          { get; private set; } = "";
    public string PlanetType    { get; private set; } = "";
    public int    CcLevel       { get; private set; }
    public string MakesText     { get; private set; } = "";
    public string TakesText     { get; private set; } = "";
    public double Cpu           { get; private set; }
    public double Power         { get; private set; }
    public string CpuText       => Share(Cpu);
    public string PowerText     => Share(Power);
    public IBrush CpuColor      => Cpu   > 1 ? Palette.Bad : Palette.TextPrimary;
    public IBrush PowerColor    => Power > 1 ? Palette.Bad : Palette.TextPrimary;
    public double Profit        { get; private set; }
    public string ProfitText    { get; private set; } = "";
    public double AloneSort     { get; private set; }
    public string AloneText     { get; private set; } = "";
    public string EstimateTip   { get; private set; } = "";
    public int    Problems      { get; private set; }
    public string ProblemsText  => Problems == 0 ? "" : Problems.ToString("N0");
    public string ProblemsTip   { get; private set; } = "";
    public IBrush ProblemsColor { get; private set; } = Palette.Warn;

    public PiTemplateRow(PiLibraryTemplate saved, PiTemplateFigures f, PiTemplateContext c)
    {
        Saved = saved;
        Fill(f, c);
    }

    public void Set(PiLibraryTemplate saved, PiTemplateFigures f, PiTemplateContext c)
    {
        Saved = saved;
        Fill(f, c);
        // All of it at once.
        this.RaisePropertyChanged(string.Empty);
    }

    private void Fill(PiTemplateFigures f, PiTemplateContext c)
    {
        var t = Saved.Template;
        (Name, PlanetType, CcLevel) = (t.Name, c.Planet(t.PlanetTypeId), t.CommandCenterLevel);
        MakesText   = PiTemplateWording.PerDay(f.Forecast.Exports.Select(x => (x.TypeId, x.ExportedPerDay)), c);
        TakesText   = PiTemplateWording.PerDay(f.Forecast.Imports.Select(x => (x.TypeId, x.ImportedPerDay)), c);
        (Cpu, Power) = (f.Capacity?.CpuShare ?? 0, f.Capacity?.PowerShare ?? 0);
        (Profit, ProfitText) = (f.Economics.ProfitPerDay, MarketFmt.Isk(f.Economics.ProfitPerDay));
        (AloneSort, AloneText) = (f.Alone.TotalHours, PiTemplateWording.Alone(f));
        EstimateTip = f.IsEstimate ? PiText.TemplateEstimate : "";
        Problems      = f.Problems.Count;
        ProblemsTip   = string.Join("\n", f.Problems.Select(p => PiTemplateWords.Problem(p, t, c.Name)));
        ProblemsColor = f.Problems.Any(p => p.Stops) ? Palette.Bad : Palette.Warn;
    }

    private static string Share(double share) => string.Format(PiText.Percent, Math.Ceiling(share * 100).ToString("N0"));
}

internal static class PiTemplateWording
{
    public static string PerDay(IEnumerable<(int TypeId, double PerDay)> flows, PiTemplateContext c)
        => string.Join(CommonText.ListSeparator, flows.OrderByDescending(x => x.PerDay)
            .Select(x => string.Format(PiText.QuantityOf, x.PerDay.ToString(x.PerDay >= 100 ? "N0" : "N1"), c.Name(x.TypeId))));

    public static string Alone(PiTemplateFigures f) => f.Until == PiAloneUntil.Longer ? PiText.AloneLonger
        : string.Format(f.Until switch
        {
            PiAloneUntil.ExtractorsStop => PiText.AloneExtractors,
            PiAloneUntil.InputRunsOut   => PiText.AloneInput,
            _                           => PiText.AloneFull,
        }, PiFormat.Duration(f.Alone));
}
