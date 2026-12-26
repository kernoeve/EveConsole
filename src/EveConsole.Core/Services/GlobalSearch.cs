using System.Collections.Concurrent;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What the search box can find.</summary>
public enum FoundKind
{
    Tool, SettingsPage, MyCharacter, MyCorporation, Item, SolarSystem, Constellation, Region, Station, Structure,
    Pilot, Corporation, Alliance, Contract, PublicContract, Plan,
}

/// <summary>One thing the search box found.</summary>
/// <param name="Id">The game's id, or 0 for a page of the app.</param>
/// <param name="Name">As shown.</param>
/// <param name="Detail">What tells it from others of the name: a system's region, an item's group.</param>
/// <param name="Key">What opens it when an id doesn't: a tool's id, a settings page, a constellation's English name.</param>
/// <param name="SystemId">For a system and what is in one: where it is, for the autopilot.</param>
/// <param name="System">That system's name.</param>
/// <param name="Rank">How well it matches: see <see cref="SearchRank"/>. Lower is better.</param>
public sealed record Found(FoundKind Kind, long Id, string Name, string Detail = "", string Key = "", int Rank = 0, int SystemId = 0, string System = "")
{
    public bool IsSame(Found other) => Kind == other.Kind && Id == other.Id && (Id != 0 || Key == other.Key);
}

/// <summary>Why EVE itself couldn't be searched.</summary>
public enum EveSearchProblem { None, NoCharacter, NoAnswer }

public sealed record EveSearchResult(List<Found> Found, EveSearchProblem Problem);

/// <summary>How well a name matches what was typed: the whole name, then its start, then the start of one of its words, then
/// anywhere in it, then all the typed words in any order.</summary>
public static class SearchRank
{
    public const int Exact = 0, Start = 1, Word = 2, Inside = 3, Words = 4, None = int.MaxValue;

    public static int Of(string name, string text)
    {
        if (text.Length == 0) return None;
        var at = name.IndexOf(text, StringComparison.OrdinalIgnoreCase);
        if (at == 0) return name.Length == text.Length ? Exact : Start;
        if (at > 0)
        {
            for (var i = at; i > 0; i = name.IndexOf(text, i + 1, StringComparison.OrdinalIgnoreCase))
                if (!char.IsLetterOrDigit(name[i - 1])) return Word;
            return Inside;
        }
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 && words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)) ? Words : None;
    }

    /// <summary>The better of the name shown and the English one.</summary>
    public static int Of(string shown, string english, string text) => Math.Min(Of(shown, text), ReferenceEquals(shown, english) ? None : Of(english, text));

    /// <summary>The best of each kind, best first: by match, then the shorter name, then by name.</summary>
    public static IEnumerable<Found> Best(IEnumerable<Found> found, int perKind) =>
        found.Where(f => f.Rank != None).GroupBy(f => f.Kind)
             .SelectMany(g => g.OrderBy(f => f.Rank).ThenBy(f => f.Name.Length).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Take(perKind));
}

/// <summary>
/// Finds anything the app can open, by part of its name, for the search box.
///
/// <para>In three steps, each slower than the one before, so that what is quick never waits: the game's own data, which is kept in
/// memory; what the database holds; and EVE itself, through a signed-in character.</para>
/// </summary>
public sealed class GlobalSearch : IDisposable
{
    public const string Scope = "esi-search.search_structures.v1";

    /// <summary>From how many letters the app's own data is searched, and EVE.</summary>
    public const int MinLetters = 2, MinLettersEve = 3;

    /// <summary>How many of each kind are shown.</summary>
    public const int PerKind = 6;

    /// <summary>How many names EVE is asked for after a search: one call's worth. A short word matches thousands.</summary>
    private const int MaxNames = 1000;

    /// <summary>A structure's name is a call of its own.</summary>
    private const int MaxStructures = 5;

    private static readonly TimeSpan KeepAnswers = TimeSpan.FromMinutes(30);

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly EntityBrowserService _entities;
    private readonly EsiClient _esi;
    private readonly AppErrorLogger _errors;
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, List<Found> Found)> _answers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _reading = new(1, 1);
    private volatile Game? _game;

    /// <summary>A name out of the game data, and that of what it belongs to.</summary>
    private sealed record Entry(FoundKind Kind, SdeNameKind Names, long Id, string English, SdeNameKind? ParentNames, long ParentId, string Parent, string Extra = "", int SystemId = 0, string System = "");

    /// <param name="Import">Which import it was read after: another one, and it is read again.</param>
    private sealed record Game(Entry[] Names, int Import);

    public GlobalSearch(IDbContextFactory<AppDbContext> dbFactory, EntityBrowserService entities, EsiClient esi, AppErrorLogger errors)
    {
        (_dbFactory, _entities, _esi, _errors) = (dbFactory, entities, esi, errors);
    }

    // ── The game's own data ──────────────────────────────────────────────────

    /// <summary>Reads the names ahead, so that the first search is as quick as the next.</summary>
    public Task PrepareAsync(CancellationToken ct = default) => GameAsync(ct);

    /// <summary>Items, systems, constellations, regions and stations, by the name shown or the English.</summary>
    public async Task<List<Found>> InGameDataAsync(string text, CancellationToken ct = default)
    {
        text = text.Trim();
        if (text.Length < MinLetters) return [];
        var game = await GameAsync(ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var found = new List<Found>();
            foreach (var e in game)
            {
                ct.ThrowIfCancellationRequested();
                var shown = SdeNames.Get(e.Names, e.Id, e.English);
                var rank  = SearchRank.Of(shown, e.English, text);
                if (rank == SearchRank.None) continue;
                var parent = e.ParentNames is { } kind && e.Parent.Length > 0 ? SdeNames.Get(kind, e.ParentId, e.Parent) : e.Parent;
                found.Add(new Found(e.Kind, e.Id, shown, e.Extra.Length > 0 ? $"{parent} · {e.Extra}" : parent, e.Kind == FoundKind.Constellation ? e.English : "", rank, e.SystemId,
                    e.SystemId > 0 ? SdeNames.SolarSystem(e.SystemId, e.System) : ""));
            }
            return SearchRank.Best(found, PerKind).ToList();
        }, ct).ConfigureAwait(false);
    }

    private async Task<Entry[]> GameAsync(CancellationToken ct)
    {
        var import = SdeNames.Imports;
        if (_game is { } ready && ready.Import == import) return ready.Names;
        await _reading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_game is { } read && read.Import == import) return read.Names;
            await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
            await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var regions = await db.SdeRegions.AsNoTracking().Select(r => new { r.RegionId, r.Name }).ToListAsync(ct).ConfigureAwait(false);
            var region  = regions.ToDictionary(r => r.RegionId, r => r.Name);
            string RegionOf(int id) => region.GetValueOrDefault(id, "");

            var all = new List<Entry>();
            all.AddRange((await (from t in db.SdeTypes.AsNoTracking()
                                 where t.Published
                                 join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                                 select new { t.TypeId, t.Name, g.GroupId, Group = g.Name }).ToListAsync(ct).ConfigureAwait(false))
                .Select(t => new Entry(FoundKind.Item, SdeNameKind.Type, t.TypeId, t.Name, SdeNameKind.Group, t.GroupId, t.Group)));
            var systems = await db.SdeSolarSystems.AsNoTracking().Select(s => new { s.SolarSystemId, s.Name, s.RegionId, s.Security, s.IsWormhole }).ToListAsync(ct).ConfigureAwait(false);
            var system  = systems.ToDictionary(s => s.SolarSystemId, s => s.Name);
            all.AddRange(systems.Select(s => new Entry(FoundKind.SolarSystem, SdeNameKind.SolarSystem, s.SolarSystemId, s.Name, SdeNameKind.Region, s.RegionId, RegionOf(s.RegionId),
                                       s.IsWormhole ? "" : SecurityLevel.Rounded(s.Security).ToString("0.0"), s.SolarSystemId, s.Name)));
            all.AddRange((await db.SdeConstellations.AsNoTracking().Select(c => new { c.ConstellationId, c.Name, c.RegionId }).ToListAsync(ct).ConfigureAwait(false))
                .Select(c => new Entry(FoundKind.Constellation, SdeNameKind.Constellation, c.ConstellationId, c.Name, SdeNameKind.Region, c.RegionId, RegionOf(c.RegionId))));
            all.AddRange(regions.Select(r => new Entry(FoundKind.Region, SdeNameKind.Region, r.RegionId, r.Name, null, 0, "")));
            all.AddRange((await db.SdeStations.AsNoTracking().Select(s => new { s.StationId, s.Name, s.RegionId, s.SolarSystemId }).ToListAsync(ct).ConfigureAwait(false))
                .Select(s => new Entry(FoundKind.Station, SdeNameKind.Station, s.StationId, s.Name, SdeNameKind.Region, s.RegionId, RegionOf(s.RegionId),
                                       SystemId: s.SolarSystemId, System: system.GetValueOrDefault(s.SolarSystemId, ""))));

            // Nothing imported yet: asked again next time, or the first import would only count after a restart.
            var game = all.Where(e => e.English.Length > 0).ToArray();
            if (game.Length > 0) _game = new Game(game, import);
            return game;
        }
        finally { _reading.Release(); }
    }

    // ── What the database holds ──────────────────────────────────────────────

    /// <summary>The user's own characters and corporations, structures, contracts by title, and the pilots, corporations and alliances
    /// the app has met.</summary>
    public async Task<List<Found>> InDatabaseAsync(string text, CancellationToken ct = default)
    {
        text = text.Trim();
        if (text.Length < MinLetters) return [];

        // Side by side: each on a connection of its own.
        var mine     = MineAsync(text, ct);
        var places   = StructuresAsync(text, ct);
        var deals    = ContractsAsync(text, ct);
        var pilots   = MetAsync(EntityKind.Pilot, FoundKind.Pilot, text, ct);
        var corps    = MetAsync(EntityKind.PlayerCorp, FoundKind.Corporation, text, ct);
        var alliance = MetAsync(EntityKind.Alliance, FoundKind.Alliance, text, ct);
        var plans    = PlansAsync(text, ct);
        await Task.WhenAll(mine, places, deals, pilots, corps, alliance, plans).ConfigureAwait(false);

        var own = await mine.ConfigureAwait(false);
        bool IsOwn(Found f) => own.Any(o => o.Id == f.Id && (o.Kind, f.Kind) is (FoundKind.MyCharacter, FoundKind.Pilot) or (FoundKind.MyCorporation, FoundKind.Corporation));
        return
        [
            .. own, .. await plans.ConfigureAwait(false), .. await places.ConfigureAwait(false),
            .. (await pilots.ConfigureAwait(false)).Where(f => !IsOwn(f)).Take(PerKind), .. (await corps.ConfigureAwait(false)).Where(f => !IsOwn(f)).Take(PerKind),
            .. (await alliance.ConfigureAwait(false)).Take(PerKind), .. await deals.ConfigureAwait(false),
        ];
    }

    private async Task<List<Found>> MineAsync(string text, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var characters = await db.Characters.AsNoTracking().Select(c => new { c.Id, c.Name, c.CorporationId }).ToListAsync(ct).ConfigureAwait(false);
        var corps      = await db.Corporations.AsNoTracking().Select(c => new { c.Id, c.Name, c.Ticker }).ToListAsync(ct).ConfigureAwait(false);
        var ofCorp     = corps.ToDictionary(c => c.Id, c => c.Name);
        return [.. SearchRank.Best(
        [
            .. characters.Select(c => new Found(FoundKind.MyCharacter, c.Id, c.Name, ofCorp.GetValueOrDefault(c.CorporationId, ""), Rank: SearchRank.Of(c.Name, text))),
            .. corps.Select(c => new Found(FoundKind.MyCorporation, c.Id, c.Name, c.Ticker, Rank: Math.Min(SearchRank.Of(c.Name, text), SearchRank.Of(c.Ticker, text)))),
        ], PerKind)];
    }

    /// <summary>The Production Calculator's saved plans.</summary>
    private async Task<List<Found>> PlansAsync(string text, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var plans = await db.SavedProductionPlans.AsNoTracking().Select(p => new { p.Id, p.Name, p.UpdatedAt }).ToListAsync(ct).ConfigureAwait(false);
        return [.. SearchRank.Best(plans.Select(p => new Found(FoundKind.Plan, p.Id, p.Name, p.UpdatedAt.ToLocalTime().ToString(CommonText.DateFull), Rank: SearchRank.Of(p.Name, text))), PerKind)];
    }

    private async Task<List<Found>> StructuresAsync(string text, CancellationToken ct)
    {
        // Every name, compared here: SQLite folds the case of A to Z alone, and structures are named in every alphabet.
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await (from s in db.Structures.AsNoTracking()
                          where s.Name != ""
                          join y in db.SdeSolarSystems.AsNoTracking() on s.SolarSystemId equals y.SolarSystemId into systems
                          from y in systems.DefaultIfEmpty()
                          select new { s.StructureId, s.Name, Region = y == null ? 0 : y.RegionId, s.SolarSystemId, System = y == null ? "" : y.Name }).ToListAsync(ct).ConfigureAwait(false);
        rows = [.. rows.Where(r => SearchRank.Of(r.Name, text) != SearchRank.None)];
        var regionIds = rows.Select(r => r.Region).Distinct().ToList();
        var regions   = await db.SdeRegions.AsNoTracking().Where(r => regionIds.Contains(r.RegionId)).ToDictionaryAsync(r => r.RegionId, r => r.Name, ct).ConfigureAwait(false);
        return [.. SearchRank.Best(rows.Select(r => new Found(FoundKind.Structure, r.StructureId, r.Name,
            regions.TryGetValue(r.Region, out var region) ? SdeNames.Region(r.Region, region) : "", Rank: SearchRank.Of(r.Name, text),
            SystemId: r.System.Length > 0 ? r.SolarSystemId : 0, System: SdeNames.SolarSystem(r.SolarSystemId, r.System))), PerKind)];
    }

    /// <summary>By title, the user's own first, the newest first.</summary>
    private async Task<List<Found>> ContractsAsync(string text, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var found = new List<Found>();
        foreach (var isPublic in new[] { false, true })
        {
            // One contract is a row for each of its owners, so a few more rows than are shown.
            var rows = await db.EsiContracts.AsNoTracking()
                .Where(c => c.OwnerType == "public" == isPublic && c.Title != null && EF.Functions.Like(c.Title, $"%{text}%"))
                .OrderByDescending(c => c.ContractId).Take(PerKind * 8).Select(c => new { Id = c.ContractId, c.Title, Issued = c.DateIssued }).ToListAsync(ct).ConfigureAwait(false);
            found.AddRange(rows.DistinctBy(c => c.Id).Take(PerKind).Select(c => new Found(isPublic ? FoundKind.PublicContract : FoundKind.Contract, c.Id, c.Title!.Trim(),
                c.Issued.ToLocalTime().ToString(CommonText.DateFull), Rank: SearchRank.Of(c.Title, text))));
        }
        return found;
    }

    private async Task<List<Found>> MetAsync(EntityKind kind, FoundKind as_, string text, CancellationToken ct) =>
        [.. SearchRank.Best((await _entities.SearchAsync(kind, text, ct).ConfigureAwait(false))
            .Select(m => new Found(as_, m.Id, EntityBrowserService.ShownName(kind, m.Id, m.Name), Rank: SearchRank.Of(m.Name, text))), PerKind * 2)];

    // ── EVE itself ───────────────────────────────────────────────────────────

    /// <summary>
    /// Everyone in EVE and the structures the character may dock at, by part of a name. What is <paramref name="known"/> is left out.
    /// The names shown are kept, so the next search has them at once.
    /// </summary>
    public async Task<EveSearchResult> InEveAsync(string text, IReadOnlyCollection<Found> known, CancellationToken ct = default)
    {
        text = text.Trim();
        if (text.Length < MinLettersEve) return new([], EveSearchProblem.None);
        List<Found> Fresh(List<Found> found) => [.. SearchRank.Best(found.Where(f => !known.Any(k => IsSameOne(k, f))), PerKind)];

        if (_answers.TryGetValue(text, out var kept) && AppClock.UtcNow - kept.At < KeepAnswers) return new(Fresh(kept.Found), EveSearchProblem.None);
        try
        {
            List<long> askAs;
            await using (var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
                askAs = [.. (await db.Characters.AsNoTracking().Where(c => c.RefreshToken != "").OrderBy(c => c.Id).ToListAsync(ct).ConfigureAwait(false))
                    .Where(c => c.HasScope(Scope)).Select(c => c.Id).Take(2)];
            if (askAs.Count == 0) return new([], EveSearchProblem.NoCharacter);

            // The second character when the first one's sign-in no longer holds.
            foreach (var character in askAs)
            {
                if (await _esi.SearchAsync(character, text, ct).ConfigureAwait(false) is not { } ids) continue;
                var found = await NamedAsync(character, text, ids, ct).ConfigureAwait(false);
                foreach (var old in _answers.Where(a => AppClock.UtcNow - a.Value.At >= KeepAnswers).Select(a => a.Key).ToList()) _answers.TryRemove(old, out _);
                _answers[text] = (AppClock.UtcNow, found);
                return new(Fresh(found), EveSearchProblem.None);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _errors.Log(nameof(GlobalSearch), "searching EVE", ex);
        }
        return new([], EveSearchProblem.NoAnswer);
    }

    private static bool IsSameOne(Found a, Found b) => a.Id == b.Id && a.Id != 0;

    private async Task<List<Found>> NamedAsync(long character, string text, EsiSearchIds ids, CancellationToken ct)
    {
        // A share of the call for each kind, so that a word in thousands of pilots' names still finds the corporation.
        var people = Share(ids.Character, MaxNames / 2).Concat(Share(ids.Corporation, MaxNames / 4)).Concat(Share(ids.Alliance, MaxNames / 4)).ToList();
        var named  = people.Count == 0 ? [] : await _esi.GetNamesAsync(people, ct).ConfigureAwait(false);
        var found  = SearchRank.Best(named.Select(n => new Found(
            n.Category switch { "corporation" => FoundKind.Corporation, "alliance" => FoundKind.Alliance, _ => FoundKind.Pilot }, n.Id, n.Name, Rank: SearchRank.Of(n.Name, text)))
            , PerKind * 2).ToList();
        await KeepAsync(found, ct).ConfigureAwait(false);

        var structures = await Task.WhenAll(Share(ids.Structure, MaxStructures).Select(async id => (Id: id, Answer: await _esi.GetStructureAsync(character, id, ct).ConfigureAwait(false)))).ConfigureAwait(false);
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        foreach (var (id, answer) in structures)
        {
            if (answer is not { IsSuccess: true, Data: { } data }) continue;
            var system = await db.SdeSolarSystems.AsNoTracking().Where(s => s.SolarSystemId == data.SolarSystemId).Select(s => s.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            found.Add(new Found(FoundKind.Structure, id, data.Name, Rank: SearchRank.Of(data.Name, text),
                SystemId: system is null ? 0 : data.SolarSystemId, System: system is null ? "" : SdeNames.SolarSystem(data.SolarSystemId, system)));
        }
        return found;

        static IEnumerable<long> Share(IReadOnlyList<long>? all, int most) => (all ?? []).Take(most);
    }

    private async Task KeepAsync(List<Found> found, CancellationToken ct)
    {
        if (found.Count == 0) return;
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        foreach (var f in found)
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "UniverseNames" ("EntityId", "Name", "Category", "PulledAt") VALUES (@id, @name, @cat, @at) ON CONFLICT DO NOTHING
                """,
                [AppDb.Param("@id", f.Id), AppDb.Param("@name", f.Name),
                 AppDb.Param("@cat", f.Kind switch { FoundKind.Corporation => "corporation", FoundKind.Alliance => "alliance", _ => "character" }),
                 AppDb.Param("@at", AppClock.UtcNow)], ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _reading.Dispose();
    }
}
