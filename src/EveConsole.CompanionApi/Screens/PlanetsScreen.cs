using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;

namespace EveConsole.Companion;

/// <summary>Every colony by which needs its owner first, and the characters that have them.</summary>
public sealed class PlanetsScreen(PiService pi) : ICompanionScreen
{
    public string Id   => "planets";
    public string Name => ShellText.NavPlanetaryIndustry;
    public string Icon => "planet";
    public string Heading => ShellText.NavGroupIndustry;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var now   = AppClock.UtcNow;
        var who   = ask.Show == "characters";
        var reply = new ScreenReply(now, [], Show: who ? "characters" : "colonies", Find: "here", Empty: PiText.EmptyNote, AskAgain: 120,
            Choices: [new("colonies", PiText.TabColonies), new("characters", PiText.TabCharacters)]);
        if (who) return Say.Listed(reply, await pi.CharactersAsync(ct).ConfigureAwait(false), Character);

        var limits = pi.Settings.Thresholds;
        var all    = (await pi.ColoniesAsync(now, ct).ConfigureAwait(false)).Select(c => (Colony: c, Attention: PiColonyAttention.For(c.Forecast, limits)))
                         .OrderBy(c => c.Attention.NextActionAt ?? DateTimeOffset.MaxValue).ThenBy(c => c.Colony.CharacterName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var names  = await pi.TypeNamesAsync(all.SelectMany(c => Types(c.Colony)).Distinct(), ct).ConfigureAwait(false);
        return Say.Listed(reply with { Note = all.Count > 0 ? PiWords.Summary(all) : null }, all, c => Colony(c.Colony, c.Attention, names));
    }

    private static IEnumerable<int> Types(PiColonyStatus c) =>
        c.Forecast.Extractors.Select(x => x.ProductTypeId ?? 0).Concat(c.Forecast.Storage.SelectMany(s => s.ContentsAt.Keys)).Concat(c.Forecast.Inputs.Select(i => i.TypeId)).Concat(c.Waiting.Select(w => w.TypeId)).Where(t => t > 0);

    private static ScreenRow Colony(PiColonyStatus c, PiColonyAttention a, Dictionary<int, string> names)
    {
        var f    = c.Forecast;
        var next = a.NextActionAt;
        string Name(int type) => PiNames.Type(type, names.GetValueOrDefault(type));
        return new(PiNames.Planet(c), Say.Lines(Say.Dots(PiWords.Kind(f.Kind), c.CharacterName), a.State == PiColonyState.Ok ? null : PiWords.Reasons(a)), PiWords.State(a.State), IskText.Short(c.Economics.ProfitPerDay),
            a.State switch { PiColonyState.Action => "bad", PiColonyState.Attention => "warn", _ => "good" }, c.PlanetTypeId > 0 ? Say.Type(c.PlanetTypeId) : Say.Portrait(c.CharacterId),
            Until: a.State != PiColonyState.Action && next > a.Now ? next : null, Passed: PiText.StateAction,
            More: Say.Filled(
                Say.Facts("",
                    (PiText.ColStatus, PiWords.State(a.State)), (PiText.ColCharacter, c.CharacterName), (PiText.ColSystem, PiNames.System(c.SolarSystemId, c.SystemName)), (PiText.ColKind, PiWords.Kind(f.Kind)),
                    (PiText.ColExtractorsEnd, a.ExtractorsStopAt is { } stop ? PiFormat.When(stop) : null), (PiText.ColStorageFull, a.StorageFullAt is { } full ? PiFormat.When(full) : PiText.NotWithinHorizon),
                    (PiText.ColInputsRunOut, a.InputsRunOutAt is { } dry ? PiFormat.When(dry) : null), (PiText.ColProfit, string.Format(PiText.PerDay, IskText.Short(c.Economics.ProfitPerDay))),
                    (PiText.ColDataAge, PiFormat.Duration(a.DataAge))),
                Say.Text("", PiWords.Reasons(a)),
                new(PiText.SectionExtractors, [.. f.Extractors.Select(x => Extractor(x, a.Now, Name))]),
                new(PiText.SectionStorage, [.. f.Storage.Select(s => Storage(s, a.Now, Name))]),
                new(PiText.VisitsFetch, [.. c.Waiting.Select(w => new ScreenRow(Name(w.TypeId), Say.Volume(w.Volume), IskText.Short(w.Value), $"{w.Units:N0}", Picture: Say.Type(w.TypeId)))])));
    }

    private static ScreenRow Extractor(PiExtractorProgram x, DateTimeOffset now, Func<int, string> name) =>
        new(x.ProductTypeId is { } made ? name(made) : PiText.NoProduct, x.YieldKnown ? string.Format(PiText.PerDay, $"{x.PerDay:N0}") : null,
            x.ExpiryTime is null ? PiText.NoProgram : x.IsExpired ? PiText.Stopped : null, x.ExpiryTime is { } end ? PiFormat.When(end) : null, x.IsExpired || x.ExpiryTime is null ? "bad" : null,
            x.ProductTypeId is { } type ? Say.Type(type) : null, From: x.ExpiryTime > now ? x.InstallTime : null, Until: x.ExpiryTime > now ? x.ExpiryTime : null, Passed: PiText.Stopped);

    private static ScreenRow Storage(PiStorageForecast s, DateTimeOffset now, Func<int, string> name) =>
        new(s.Kind switch { PiPinKind.Launchpad => PiText.PinLaunchpad, PiPinKind.CommandCenter => PiText.PinCommandCenter, _ => PiText.PinStorage },
            Say.Lines(s.ContentsAt.Where(c => c.Value > 0).OrderByDescending(c => c.Value).Select(c => string.Format(PiText.QuantityOf, $"{c.Value:N0}", name(c.Key)))) ?? PiText.Empty,
            s.FillAt.ToString("P0", CultureInfo.CurrentCulture), s.FullAt is { } at ? at <= now ? PiText.Full : PiFormat.When(at) : null, s.FullAt <= now ? "bad" : null);

    private static ScreenRow Character(PiCharacterStatus c) =>
        new(c.Name, string.Format(PiText.SkillsShort, c.Skills.InterplanetaryConsolidation, c.Skills.CommandCenterUpgrades), string.Format(PiText.ColoniesOfAllowed, c.ColoniesUsed, c.ColoniesAllowed),
            c.ColoniesFree > 0 ? Plurals.Format(PiText.ResourceManager, nameof(PiText.FreeSlotsOther), c.ColoniesFree) : PiText.NoFreeSlots, c.ColoniesFree > 0 ? "warn" : null, Say.Portrait(c.CharacterId),
            More: Say.Filled(new ScreenSection(PiText.TabColonies, [.. c.Colonies.Select(s => new ScreenRow(PiNames.Planet(s.PlanetId, s.PlanetName, s.SolarSystemId, s.SystemName), Value: string.Format(PiText.LevelOfMax, s.UpgradeLevel, s.MaxUpgradeLevel), Under: PiText.ColCc))])));
}
