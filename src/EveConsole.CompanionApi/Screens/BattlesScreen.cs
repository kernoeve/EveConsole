using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Battle;

namespace EveConsole.Companion;

/// <summary>Battle reports: the ones kept on the PC, and the fights of the last day as they are found in the kills.</summary>
public sealed class BattlesScreen(BattleReportService battles, CorpActivityService names, AppErrorLogger errors) : ICompanionScreen
{
    private const string Saved = "saved", Found = "found";
    private const string Sides = "sides", Ships = "ships", Pilots = "pilots", Kills = "kills";
    /// <summary>As the desktop's own search starts out.</summary>
    private const int MinPilots = 20;
    private const int MostRows = 60;
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(8);

    private readonly Slowly<BattleSnapshot> _reports = new(TimeSpan.FromSeconds(60), "a battle report for the phone", errors);
    private readonly Slowly<List<FoundFight>> _fights = new(TimeSpan.FromMinutes(5), "looking for fights for the phone", errors);

    public string Id   => "battles";
    public string Name => ShellText.NavBattleReport;
    public string Icon => "swords";
    public string Heading => ShellText.NavGroupCorp;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(page, ask, ct).ConfigureAwait(false);

        var show   = ask.Show == Found ? Found : Saved;
        var screen = new ScreenReply(AppClock.UtcNow, [], Show: show, Choices: [new(Saved, BattleText.SavedHeader), new(Found, BattleText.Last24Hours)], Find: "here", Empty: show == Saved ? PhoneText.BattlesNone : BattleText.NoFights);
        if (show == Saved)
        {
            var saved  = await battles.ListSavedAsync(ct).ConfigureAwait(false);
            var called = await SystemsAsync(saved.SelectMany(b => b.Definition.Windows).Select(w => w.SystemId), ct).ConfigureAwait(false);
            return Say.Listed(screen, saved, b => new(b.Name, Places(b.Definition.Windows, called), Under: b.Definition.Windows.Count > 0 ? Say.When(b.Definition.Windows.Min(w => w.From)) : null,
                Opens: string.Create(CultureInfo.InvariantCulture, $"battles/{b.Id}")));
        }

        var now = AppClock.UtcNow;
        var (fights, _, isLooking) = await _fights.GetAsync("", () => battles.FindFightsAsync(now.AddDays(-1), now, MinPilots, false, now, CancellationToken.None), ask.Fresh, FirstWait, ct).ConfigureAwait(false);
        if (fights is null) return screen with { Empty = isLooking ? BattleText.Finding : PhoneText.WorkingOutFailed, AskAgain = isLooking ? 3 : 0 };
        var systems = await SystemsAsync(fights.SelectMany(f => f.Windows).Select(w => w.SystemId), ct).ConfigureAwait(false);
        var sides   = await NamesAsync(fights.SelectMany(f => f.LargestSides), ct).ConfigureAwait(false);
        return Say.Listed(screen with { Note = string.Format(PhoneText.BattlesFrom, MinPilots) }, fights, f => new(Places(f.Windows, systems),
            Say.Lines(string.Join(", ", f.LargestSides.Select(s => sides.GetValueOrDefault(s, ""))), Say.Dots($"{BattleText.CardPilots}: {f.Pilots:N0}", string.Format(BattleText.RowKills, f.KillIds.Count))),
            IskText.Short(f.IskLost), f.StillGoing ? BattleText.StillGoing : Say.When(f.First), Tone: f.IsOurs ? "warn" : null, Opens: "battles/" + Written(f.Windows)));
    }

    private static string Places(IEnumerable<BattleWindow> windows, Dictionary<int, string> called) =>
        string.Join(", ", windows.Select(w => w.SystemId).Distinct().Select(id => called.GetValueOrDefault(id, "")).Where(n => n.Length > 0));
    private async Task<Dictionary<int, string>> SystemsAsync(IEnumerable<int> ids, CancellationToken ct) =>
        (await battles.SystemsAsync([.. ids.Distinct()], ct).ConfigureAwait(false)).ToDictionary(s => s.SystemId, s => s.Name);
    private async Task<IReadOnlyDictionary<long, string>> NamesAsync(IEnumerable<long> ids, CancellationToken ct) =>
        await names.ResolveNamesAsync(ids.Where(id => id > 0).Distinct(), ct).ConfigureAwait(false);

    // ── Which battle ─────────────────────────────────────────────────────────

    /// <summary>A fight that is kept nowhere is where and when it was: "w30000001.1735300000.1735303600", with a comma to the next system.</summary>
    private static string Written(IEnumerable<BattleWindow> windows) => "w" + string.Join(',', windows.Select(w =>
        string.Create(CultureInfo.InvariantCulture, $"{w.SystemId}.{w.From.ToUnixTimeSeconds()}.{w.To?.ToUnixTimeSeconds() ?? 0}")));

    private static BattleDefinition Read(string written)
    {
        BattleWindow One(string text)
        {
            var parts = text.Split('.');
            return parts.Length == 3 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var system)
                && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var from) && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var to)
                && from < Latest && to < Latest
                ? new(system, DateTimeOffset.FromUnixTimeSeconds(from), to == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(to)) : throw new GoneException();
        }
        return new() { Windows = [.. written.Split(',').Select(One)] };
    }
    private const long Latest = 100_000_000_000;

    private async Task<BattleSnapshot> BuildAsync(BattleDefinition battle)
    {
        var (characters, corporations) = await battles.OursAsync(CancellationToken.None).ConfigureAwait(false);
        var engine = new BattleReportEngine(characters, corporations);
        engine.Restore(battle.TeamCount, battle.Moves);
        engine.Add((await battles.LoadNewAsync(battle.Windows, new HashSet<int>(), CancellationToken.None).ConfigureAwait(false)).Kills);
        return engine.Build();
    }

    // ── One battle ───────────────────────────────────────────────────────────

    private async Task<ScreenReply> OneAsync(string page, ScreenAsk ask, CancellationToken ct)
    {
        string? title = null;
        BattleDefinition battle;
        if (page.StartsWith('w')) battle = Read(page[1..]);
        else
        {
            if (!int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || (await battles.ListSavedAsync(ct).ConfigureAwait(false)).Find(b => b.Id == id) is not { } kept) throw new GoneException();
            (title, battle) = (kept.Name, kept.Definition);
        }
        var systems = await SystemsAsync(battle.Windows.Select(w => w.SystemId), ct).ConfigureAwait(false);
        title ??= Places(battle.Windows, systems);

        var show   = ask.Show is Ships or Pilots or Kills ? ask.Show : Sides;
        var screen = new ScreenReply(AppClock.UtcNow, [], Title: title, Show: show, Find: "here", Empty: BattleText.NoKills,
            Choices: [new(Sides, BattleText.TabSides), new(Ships, BattleText.TabShips), new(Pilots, BattleText.TabPilots), new(Kills, BattleText.TabTimeline)]);
        var (report, at, isMaking) = await _reports.GetAsync(page, () => BuildAsync(battle), ask.Fresh, FirstWait, ct).ConfigureAwait(false);
        if (report is null) return screen with { Empty = isMaking ? BattleText.Reading : PhoneText.WorkingOutFailed, AskAgain = isMaking ? 3 : 0 };
        if (report.Kills.Count == 0) return screen;

        var isLive = battle.Windows.Exists(w => w.IsOpenAt(AppClock.UtcNow));
        var parts  = show switch
        {
            Ships  => await ShipsAsync(report, ct).ConfigureAwait(false),
            Pilots => await PilotsAsync(report, ct).ConfigureAwait(false),
            Kills  => await KillsAsync(report, systems, ct).ConfigureAwait(false),
            _      => await SidesAsync(report, ct).ConfigureAwait(false),
        };
        return screen with
        {
            At = at, Sections = Say.Filled([.. show == Sides ? Head(report) : [], .. parts]), AskAgain = isLive ? 30 : 0,
            Note = Say.Dots(string.Format(BattleText.Summary, report.Kills.Count, report.TotalPilots, IskText.Short(report.TotalIsk)), isLive ? BattleText.StillGoing : null),
        };
    }

    private static string Team(int team) => string.Format(BattleText.TeamName, (char)('A' + team));

    /// <summary>The teams beside each other: what each lost, and how well it did.</summary>
    private static IEnumerable<ScreenSection> Head(BattleSnapshot report) =>
        report.Teams.Select(t => new ScreenSection(Say.Dots(Team(t.Team), t.IsOurs ? BattleText.OursTag : null),
        [
            new(BattleText.CardIskLost, Value: IskText.Short(t.IskLost)),
            new(BattleText.CardEfficiency, Value: $"{t.Efficiency:P0}", Tone: t.Efficiency >= 0.5 ? "good" : "bad"),
            new(BattleText.CardShips, Value: $"{t.ShipsLost:N0}"),
        ], "figures"));

    private static List<ScreenSection> ByTeam<T>(BattleSnapshot report, IEnumerable<T> all, Func<T, int> team, Func<T, ScreenRow> row)
    {
        var of = all.ToLookup(team);
        return [.. report.Teams.Select(t => new ScreenSection(Team(t.Team), [.. of[t.Team].Take(MostRows).Select(row)]))];
    }

    private async Task<List<ScreenSection>> SidesAsync(BattleSnapshot report, CancellationToken ct)
    {
        var called = await NamesAsync(report.Sides.Select(s => s.SideId), ct).ConfigureAwait(false);
        return ByTeam(report, report.Sides, s => s.Team, s => new(called.GetValueOrDefault(s.SideId, ""), Say.Dots($"{BattleText.CardPilots}: {s.Pilots:N0}", $"{BattleText.ColLost}: {s.ShipsLost:N0}", string.Format(BattleText.RowKills, s.Kills)),
            IskText.Short(s.IskLost), Picture: s.Kind switch { BattleSideKind.Alliance => Say.Alliance(s.SideId), BattleSideKind.Corporation => Say.Corporation(s.SideId), _ => Say.Portrait(s.SideId) }));
    }

    private async Task<List<ScreenSection>> ShipsAsync(BattleSnapshot report, CancellationToken ct)
    {
        var types = await battles.ShipTypesAsync([.. report.Ships.Select(s => s.ShipTypeId).Distinct()], ct).ConfigureAwait(false);
        return ByTeam(report, report.Ships, s => s.Team, s => new(types.TryGetValue(s.ShipTypeId, out var type) ? SdeNames.Type(s.ShipTypeId, type.Name) : BattleText.UnknownShip, Say.Dots($"{BattleText.CardPilots}: {s.Pilots:N0}", $"{BattleText.ColLost}: {s.Lost:N0}"),
            s.IskLost > 0 ? IskText.Short(s.IskLost) : null, Picture: s.ShipTypeId > 0 ? Say.Type(s.ShipTypeId) : null));
    }

    private async Task<List<ScreenSection>> PilotsAsync(BattleSnapshot report, CancellationToken ct)
    {
        var first  = report.PilotFamilies.Select(f => f.Total).GroupBy(p => p.Team).SelectMany(g => g.Take(MostRows)).ToList();
        var called = await NamesAsync(first.SelectMany(p => new[] { p.CharacterId, p.CorporationId, p.AllianceId }), ct).ConfigureAwait(false);
        var types  = await battles.ShipTypesAsync([.. first.Select(p => p.ShipTypeId).Distinct()], ct).ConfigureAwait(false);
        return ByTeam(report, first, p => p.Team, p => new(called.GetValueOrDefault(p.CharacterId > 0 ? p.CharacterId : p.CorporationId, ""),
            Say.Lines(types.TryGetValue(p.ShipTypeId, out var type) ? SdeNames.Type(p.ShipTypeId, type.Name) : null, called.GetValueOrDefault(p.AllianceId > 0 ? p.AllianceId : p.CorporationId)),
            string.Format(PhoneText.BattleDamage, p.Damage), p.IskLost > 0 ? $"−{IskText.Short(p.IskLost)}" : null, Tone: p.Lost > 0 ? "bad" : null, Picture: p.CharacterId > 0 ? Say.Portrait(p.CharacterId) : Say.Corporation(p.CorporationId), Opens: PeopleScreen.Pilot(p.CharacterId)));
    }

    /// <summary>The newest first: that is what is new when it is looked at again.</summary>
    private async Task<List<ScreenSection>> KillsAsync(BattleSnapshot report, Dictionary<int, string> systems, CancellationToken ct)
    {
        var latest = report.Kills.OrderByDescending(k => k.Time).Take(MostRows * 2).ToList();
        var called = await NamesAsync(latest.SelectMany(k => new[] { k.VictimCharId, k.VictimCorpId }), ct).ConfigureAwait(false);
        var types  = await battles.ShipTypesAsync([.. latest.Select(k => k.ShipTypeId).Distinct()], ct).ConfigureAwait(false);
        return [new("", [.. latest.Select(k => new ScreenRow(types.TryGetValue(k.ShipTypeId, out var type) ? SdeNames.Type(k.ShipTypeId, type.Name) : BattleText.UnknownShip,
            Say.Lines(called.GetValueOrDefault(k.VictimCharId > 0 ? k.VictimCharId : k.VictimCorpId), Say.Dots(k.Team >= 0 ? Team(k.Team) : null, systems.Count > 1 ? systems.GetValueOrDefault(k.SystemId) : null)),
            IskText.Short(k.Value), Say.When(k.Time), Picture: Say.Type(k.ShipTypeId), Opens: string.Create(CultureInfo.InvariantCulture, $"killmails/{k.KillMailId}")))])];
    }
}
