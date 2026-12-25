using EveConsole.Localization;

namespace EveConsole.Services.Online;

/// <summary>What the subjects of comments and documents are called, in the interface's language.</summary>
public class SubjectNames(GameData game)
{
    /// <summary>The name of each that this database knows. One newer than its game data is left out.</summary>
    public async Task<Dictionary<OnlineSubject, string>> OfAsync(IEnumerable<OnlineSubject> subjects, CancellationToken ct = default)
    {
        await SdeNames.EnsureLoadedAsync(ct);
        var names = new Dictionary<OnlineSubject, string>();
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
                if (english.TryGetValue(subject.Id, out var name)) names[subject] = Shown(subject, name);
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
}
