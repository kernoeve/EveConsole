using System.Globalization;
using EveConsole.Api;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Fitting;

namespace EveConsole.Companion;

/// <summary>The fits that are saved, in EVE Console and in the game, and what one of them does with a pilot's skills.</summary>
public sealed class FittingsScreen(FittingWorkshop workshop, GameData types, OwnerDirectory owners, EsiClient esi, AppErrorLogger errors) : ICompanionScreen
{
    private const string ReadScope = "esi-fittings.read_fittings.v1", AllV = "all5", OfApp = "a";

    public string Id   => "fittings";
    public string Name => ShellText.NavFitting;
    public string Icon => "ship";
    public string Heading => ShellText.NavGroupShips;

    private sealed record InGame(OwnCharacter Whose, List<EsiFittingData> Fits);
    private sealed record Rules(DogmaData Data, FittingCatalog Catalog);
    /// <summary>A fit as it was read, before it is worked out.</summary>
    private sealed record Read(string Title, FitDefinition Fit, IReadOnlyList<string> Unknown);

    private readonly Slowly<List<InGame>> _inGame = new(TimeSpan.FromMinutes(30), "the fittings in the game", errors);
    private readonly Kept<Rules> _rules = new(TimeSpan.FromMinutes(30));
    /// <summary>⚠️ One fit at a time: working one out reads types into the game data they share.</summary>
    private readonly Lock _gate = new();
    private Task _last = Task.CompletedTask;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(page, ask.Show, ct).ConfigureAwait(false);

        var saved = await workshop.SavedAsync(ct).ConfigureAwait(false);
        // What is kept here is there at once; what the game has comes when it answers.
        var (inGame, at, isMaking) = await _inGame.GetAsync("", ReadGameAsync, ask.Fresh, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        var names = await types.TypeNamesAsync([.. saved.Select(f => f.ShipTypeId), .. (inGame ?? []).SelectMany(g => g.Fits).Select(f => f.ShipTypeId)], ct).ConfigureAwait(false);

        ScreenRow Row(string id, string name, int hull) => new(name, names.TryGetValue(hull, out var english) ? SdeNames.Type(hull, english) : null, Picture: Say.Type(hull), Opens: $"fittings/{id}");
        List<ScreenRow> Rows(IEnumerable<(string Id, string Name, int Hull)> fits) => [.. fits.Select(f => Row(f.Id, f.Name, f.Hull)).OrderBy(r => r.Text, StringComparer.CurrentCulture).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)];
        return new(at, Say.Filled(
        [
            new(FittingText.SavedInConsole, Rows(saved.Select(f => (string.Create(CultureInfo.InvariantCulture, $"{OfApp}-{f.Id}"), f.Name, f.ShipTypeId)))),
            .. (inGame ?? []).Select(g => new ScreenSection(string.Format(FittingText.SavedInGame, g.Whose.Name),
                Rows(g.Fits.Select(f => (string.Create(CultureInfo.InvariantCulture, $"{g.Whose.Id}-{f.FittingId}"), f.Name, f.ShipTypeId))))),
        ]), Find: "here", Empty: PhoneText.FitsNone, MoreSoon: isMaking);
    }

    private async Task<List<InGame>> ReadGameAsync()
    {
        var found = new List<InGame>();
        foreach (var c in (await owners.CharactersAsync().ConfigureAwait(false)).Where(c => c.SignedIn && c.HasScope(ReadScope)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            if (await GameFittings.ListAsync(esi, c.Id).ConfigureAwait(false) is { Count: > 0 } fits) found.Add(new(c, fits));
        return found;
    }

    // ── One fit ──────────────────────────────────────────────────────────────

    private async Task<ScreenReply> OneAsync(string page, string? show, CancellationToken ct)
    {
        var (game, _) = await _rules.GetAsync(async stop => { var (data, catalog) = await workshop.LoadGameDataAsync(stop).ConfigureAwait(false); return new Rules(data, catalog); }, false, ct).ConfigureAwait(false);
        var read   = await ReadAsync(page, game, ct).ConfigureAwait(false) ?? throw new GoneException();
        var pilots = (await owners.CharactersAsync(ct).ConfigureAwait(false)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var pilot  = pilots.Find(p => p.Id.ToString(CultureInfo.InvariantCulture) == show);
        var skills = pilot is null ? SkillSet.AllAt(game.Data, 5) : new SkillSet(pilot.Name, await workshop.SkillLevelsAsync(pilot.Id, ct).ConfigureAwait(false));

        var screen = new ScreenReply(AppClock.UtcNow, [], Title: read.Title, Show: pilot is null ? AllV : show, Empty: FittingText.StatusNoGameData,
            Choices: [new(AllV, FittingText.PilotAllV), .. pilots.Select(p => new ScreenChoice(p.Id.ToString(CultureInfo.InvariantCulture), p.Name))]);
        if (read.Fit.ShipTypeId == 0) return screen;

        var prices   = await workshop.PricesAsync(read.Fit.AllTypeIds(), ct).ConfigureAwait(false);
        var sections = await OneAtATimeAsync(async () =>
        {
            var engine = await DogmaEngine.CreateAsync(game.Data, read.Fit, skills).ConfigureAwait(false);
            if (LaunchLimits.Apply(read.Fit, engine)) engine = await DogmaEngine.CreateAsync(game.Data, read.Fit, skills).ConfigureAwait(false);
            return Sections(engine, read.Fit, prices);
        }).ConfigureAwait(false);
        return screen with { Sections = sections, Note = read.Unknown.Count > 0 ? string.Format(FittingText.StatusImportedUnrecognised, string.Join(", ", read.Unknown)) : null };
    }

    private async Task<Read?> ReadAsync(string page, Rules game, CancellationToken ct)
    {
        var parts = page.Split('-');
        if (parts.Length != 2 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return null;
        if (parts[0] == OfApp)
        {
            if (await workshop.SavedAsync(id, ct).ConfigureAwait(false) is not { } saved) return null;
            var parsed = await OneAtATimeAsync(() => EftFormat.ParseAsync(saved.Eft, game.Data, CancellationToken.None)).ConfigureAwait(false);
            if (!FitState.Apply(parsed.Fit, saved.State)) LaunchLimits.LaunchAll(parsed.Fit);
            return new(saved.Name, parsed.Fit, parsed.Unknown);
        }
        var (inGame, _, _) = await _inGame.GetAsync("", ReadGameAsync, false, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        if (inGame?.Find(g => g.Whose.Id.ToString(CultureInfo.InvariantCulture) == parts[0])?.Fits.Find(f => f.FittingId == id) is not { } kept) return null;
        var fit = await OneAtATimeAsync(() => EftFormat.FromEsiAsync(kept, game.Data, game.Catalog, CancellationToken.None)).ConfigureAwait(false);
        LaunchLimits.LaunchAll(fit);
        return new(kept.Name, fit, []);
    }

    private Task<T> OneAtATimeAsync<T>(Func<Task<T>> work)
    {
        lock (_gate)
        {
            var mine = _last.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            _last = mine;
            return mine;
        }
    }

    // ── What it does ─────────────────────────────────────────────────────────

    private static IReadOnlyList<ScreenSection> Sections(DogmaEngine engine, FitDefinition fit, FitPrices prices)
    {
        var s       = new FitStats(engine);
        var weapons = s.Weapons();
        var cap     = s.Capacitor();
        double Worth(int type, long count) => (prices.Of(type) ?? 0) * count;
        // Without the implants, as the desktop's own total: they are the pilot's.
        var worth   = Worth(fit.ShipTypeId, 1) + fit.Modules.Sum(m => Worth(m.TypeId, 1)) + fit.Drones.Sum(d => Worth(d.TypeId, d.Count)) + fit.Cargo.Sum(c => Worth(c.TypeId, c.Quantity));
        var launched = fit.Drones.Where(d => d.Active > 0).Select(d => $"{d.Active:N0} × {NameOf(engine.Data, d.TypeId)}");

        return Say.Filled(
        [
            new("",
            [
                new(PhoneText.FitDps, Value: $"{weapons.Sum(w => w.Dps.Total):N0}"), new(PhoneText.FitEhp, Value: $"{s.Ehp():N0}"),
                new(FittingText.ColTotalValue, Value: IskText.Short(worth)),
            ], "figures"),
            Over(s),
            Say.Text(PhoneText.FitOffence, weapons.Count == 0 ? null : Say.Dots(Damage(FittingText.DpsWeapons, s.WeaponDps(weapons)), Damage(FittingText.DpsDrones, s.DroneDps(weapons)),
                Damage(FittingText.DpsFighters, s.FighterDps(weapons)), Damage(FittingText.DpsVolley, s.Volley(weapons))), Say.Dots(launched)),
            new(PhoneText.FitDefence, [Layer(FittingText.LayerShield, s.Shield), Layer(FittingText.LayerArmor, s.Armor), Layer(FittingText.LayerHull, s.Hull)]),
            Say.Text(PhoneText.FitFlight,
                cap.Capacity > 0 ? $"{PhoneText.FitCapacitor}: {(cap.Stable ? string.Format(FittingText.CapStable, cap.StableFraction * 100) : string.Format(FittingText.CapLasts, Lasts(cap.LastsSeconds)))}" : null,
                s.IsStructure ? string.Format(FittingText.NavLineStructure, s.Signature)
                    : Spaced($"{s.MaxVelocity:N0} m/s    " + (s.CanWarp ? string.Format(FittingText.NavLine, s.AlignTime, s.Signature, s.WarpSpeed) : string.Format(FittingText.NavLineNoWarp, s.AlignTime, s.Signature))),
                Spaced(string.Format(FittingText.TargetingLine, s.TargetRange / 1000, s.ScanResolution, s.MaxLockedTargets))),
            new("", [new(NameOf(engine.Data, fit.ShipTypeId), Picture: Say.Type(fit.ShipTypeId), Opens: ItemPage(fit.ShipTypeId))]),
            .. new[] { FitSlot.High, FitSlot.Mid, FitSlot.Low, FitSlot.Rig, FitSlot.Subsystem, FitSlot.Service }.Select(slot => Slots(engine, s, slot)),
            new(PhoneText.FitDrones, [.. fit.Drones.GroupBy(d => d.TypeId).Select(g => Item(engine.Data, g.Key, g.Sum(d => (long)d.Count)))]),
            new(PhoneText.FitCargo, [.. fit.Cargo.Select(c => Item(engine.Data, c.TypeId, c.Quantity))]),
            new(PhoneText.FitImplants, [.. fit.Implants.Concat(fit.Boosters).Select(i => Item(engine.Data, i, 1))]),
        ]);
    }

    /// <summary>What it needs more of than the hull has: such a fit cannot be flown, whatever it would do.</summary>
    private static ScreenSection? Over(FitStats s)
    {
        ScreenRow? Row(string what, double used, double has) => used > has + 0.01 ? new(what, Value: $"{used:N1} / {has:N1}", Tone: "bad") : null;
        var over = new[]
        {
            Row(FittingText.Cpu, s.CpuUsed, s.CpuOutput), Row(PhoneText.FitPower, s.PowerUsed, s.PowerOutput), Row(PhoneText.FitCalibration, s.CalibrationUsed, s.Calibration), Row(PhoneText.FitDrones, s.DroneBayUsed, s.DroneBay),
            s.IsStructure ? null : Row(PhoneText.FitCargo, s.CargoUsed, s.CargoCapacity),
        }.OfType<ScreenRow>().ToList();
        return over.Count == 0 ? null : new(PhoneText.FitOver, over);
    }

    private static ScreenSection Slots(DogmaEngine engine, FitStats s, FitSlot slot)
    {
        var title = slot switch
        {
            FitSlot.High => FittingText.SlotGroupHigh, FitSlot.Mid => FittingText.SlotGroupMid, FitSlot.Low => FittingText.SlotGroupLow, FitSlot.Rig => FittingText.SlotGroupRig,
            FitSlot.Subsystem => FittingText.SlotGroupSubsystem, _ => FittingText.SlotGroupService,
        };
        return new(string.Format(title, s.SlotsUsed(slot), s.Slots(slot)),
        [
            .. engine.Modules.Where(m => m.Slot == slot).GroupBy(m => (m.Type.Id, Charge: m.Charge?.Type.Id)).Select(g =>
                Item(engine.Data, g.Key.Id, g.Count()) with { Text = g.Key.Charge is { } charge ? NameOf(engine.Data, charge) : null }),
        ]);
    }

    private static ScreenRow Layer(string name, LayerStats l)
    {
        static string Resists(string type, double resonance) => $"{type} {1 - resonance:P0}";
        return new(name, Say.Dots(Resists(FittingText.ColEm, l.EmResonance), Resists(FittingText.ColTh, l.ThermalResonance), Resists(FittingText.ColKin, l.KineticResonance), Resists(FittingText.ColExp, l.ExplosiveResonance)), $"{l.Hp:N0}");
    }

    private static string? Damage(string what, DamageBreakdown damage) => damage.Total > 0 ? string.Format(what, damage.Total) : null;
    private static string Spaced(string line) => Say.Dots(line.Split("    ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    private static string Lasts(double seconds) => seconds < 60 ? string.Format(CommonText.DurationSeconds, (int)seconds) : string.Format(CommonText.DurationMinutesSeconds, (int)seconds / 60, (int)seconds % 60);
    private static string NameOf(DogmaData data, int type) => SdeNames.Type(type, data.TryType(type, out var t) ? t.Name : type.ToString(CultureInfo.InvariantCulture));
    private static string ItemPage(int type) => string.Create(CultureInfo.InvariantCulture, $"items/{type}");
    private static ScreenRow Item(DogmaData data, int type, long count) => new(NameOf(data, type), Value: count > 1 ? $"× {count:N0}" : null, Picture: Say.Type(type), Opens: ItemPage(type));
}
