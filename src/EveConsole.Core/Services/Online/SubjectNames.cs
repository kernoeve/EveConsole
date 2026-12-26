using EveConsole.Localization;

namespace EveConsole.Services.Online;

/// <param name="Shown">In the interface's language.</param>
/// <param name="English">As the game's data has it, which the map goes by for a constellation.</param>
public sealed record SubjectName(string Shown, string English);

/// <summary>Something a document can be linked to, as a search offers it.</summary>
/// <param name="Detail">What tells it from others of the name: its kind, or where it is.</param>
public sealed record FoundSubject(OnlineSubject Subject, string Name, string Detail)
{
    public override string ToString() => Name;
}

/// <summary>What the subjects of comments and documents are called, in the interface's language, and which there are of a name.</summary>
public class SubjectNames(GameData game, UniverseMapService map)
{
    /// <summary>What kind of thing a subject is, in a word.</summary>
    public static string KindOf(string kind) => kind switch
    {
        OnlineSubject.Type          => CommunityText.SubjectItem,
        OnlineSubject.System        => CommunityText.SubjectSystem,
        OnlineSubject.Constellation => CommunityText.SubjectConstellation,
        OnlineSubject.Region        => CommunityText.SubjectRegion,
        OnlineSubject.Station       => CommunityText.SubjectStation,
        _                           => kind,
    };

    /// <summary>The name of each that this database knows. One newer than its game data is left out.</summary>
    public async Task<Dictionary<OnlineSubject, SubjectName>> OfAsync(IEnumerable<OnlineSubject> subjects, CancellationToken ct = default)
    {
        await SdeNames.EnsureLoadedAsync(ct);
        var names = new Dictionary<OnlineSubject, SubjectName>();
        foreach (var kind in subjects.Distinct().GroupBy(s => s.Kind))
        {
            var ids = kind.Select(s => s.Id).ToList();
            var english = kind.Key switch
            {
                OnlineSubject.Type          => Wide(await game.TypeNamesAsync(ids.Select(i => (int)i), ct)),
                OnlineSubject.System        => (await game.SystemsAsync(ids.Select(i => (int)i), ct)).ToDictionary(s => (long)s.Key, s => s.Value.Name),
                OnlineSubject.Region        => Wide(await game.RegionNamesAsync(ct)),
                OnlineSubject.Constellation => Wide(await game.ConstellationNamesAsync(ids.Select(i => (int)i), ct)),
                OnlineSubject.Station       => await game.PlaceNamesAsync(ids, ct),
                _                           => [],
            };
            foreach (var subject in kind)
                if (english.TryGetValue(subject.Id, out var name)) names[subject] = new SubjectName(Shown(subject, name), name);
        }
        return names;
    }

    private static string Shown(OnlineSubject subject, string english) => subject.Kind switch
    {
        OnlineSubject.Type          => SdeNames.Type(subject.Id, english),
        OnlineSubject.System        => SdeNames.SolarSystem(subject.Id, english),
        OnlineSubject.Region        => SdeNames.Region(subject.Id, english),
        OnlineSubject.Constellation => SdeNames.Constellation(subject.Id, english),
        _                           => SdeNames.Location(subject.Id, english),
    };

    private static Dictionary<long, string> Wide(Dictionary<int, string> names) => names.ToDictionary(n => (long)n.Key, n => n.Value);

    /// <summary>
    /// Items, systems, constellations, regions and NPC stations whose name holds what is typed, in
    /// English or as the screen shows it: the name itself first, then those that start with it, and
    /// among those a place before an item. No player structures: nothing can be linked to one.
    /// </summary>
    public async Task<List<FoundSubject>> FindAsync(string? text, int limit = 30, CancellationToken ct = default)
    {
        var typed = text?.Trim() ?? "";
        if (typed.Length < 2) return [];

        // Each kind has its share, so that a word in a hundred items does not hide the one system.
        var places   = await map.SearchPlacesAsync(typed, shownNames: true, limit, ct, constellations: true);
        var items    = await game.FindItemsAsync(typed, ItemsOffered.Any, limit, ct);
        var stations = await game.FindStationsAsync(typed, limit, ct);

        IEnumerable<FoundSubject> found =
        [
            .. places.Select(p =>
                p.IsSystem        ? new FoundSubject(new(OnlineSubject.System, p.SystemId), p.Label, p.Detail) :
                p.IsConstellation ? new FoundSubject(new(OnlineSubject.Constellation, p.ConstellationId), p.Label, p.Detail) :
                                    new FoundSubject(new(OnlineSubject.Region, p.RegionId), p.Label, KindOf(OnlineSubject.Region))),
            .. stations.Select(s => new FoundSubject(new(OnlineSubject.Station, s.Key), SdeNames.Station(s.Key, s.Value), KindOf(OnlineSubject.Station))),
            .. items.Select(i => new FoundSubject(new(OnlineSubject.Type, i.TypeId), i.Shown, KindOf(OnlineSubject.Type))),
        ];
        // A stable sort: within a rank each kind keeps the order its own search gave.
        return [.. found.OrderBy(f => GameData.Rank(f.Name, typed)).Take(limit)];
    }
}
