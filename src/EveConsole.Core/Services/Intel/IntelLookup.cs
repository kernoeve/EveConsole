using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Intel;

/// <summary>Something that can go on the watch list.</summary>
/// <param name="Name">As stored: a hull's or group's English name, a pilot's, corporation's or alliance's own.</param>
/// <param name="Label">As shown: in the interface language.</param>
public sealed record IntelWatchMatch(string Kind, long Id, string Name, string Label);

/// <summary>What the Intel tool and its settings look up when asked, beside the live snapshot (<see cref="IntelSnapshotService"/>).</summary>
public sealed class IntelLookup(IDbContextFactory<AppDbContext> dbFactory)
{
    private const int ShipCategoryId = 6;
    private const int MaxCandidates = 30;

    /// <summary>The settings as the database holds them now: another client may have changed them.</summary>
    public async Task<IntelSettingsValues> SettingsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await IntelSettings.ReadAsync(db, ct).ConfigureAwait(false);
    }

    /// <summary>Every system's region, named in the interface language.</summary>
    public async Task<Dictionary<int, string>> RegionsOfSystemsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var regions = (await db.RegionNamesAsync(ct).ConfigureAwait(false)).ToDictionary(r => r.Key, r => SdeNames.Region(r.Key, r.Value));
        return (await db.SdeSolarSystems.AsNoTracking().Select(s => new { s.SolarSystemId, s.RegionId }).ToListAsync(ct).ConfigureAwait(false))
            .Where(s => regions.ContainsKey(s.RegionId))
            .ToDictionary(s => s.SolarSystemId, s => regions[s.RegionId]);
    }

    /// <summary>The Pilots tab's search (<see cref="IntelPilotSearch"/>).</summary>
    public async Task<IntelPilotResults> PilotsAsync(string? text, DateTimeOffset since,
                                                     Func<IntelLastSeen, IntelPilotVerdict>? judge = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await IntelPilotSearch.SearchAsync(db, text, since, judge, ct).ConfigureAwait(false);
    }

    /// <summary>What the watch list's box offers for a kind: names starting with what was typed, then (from three
    /// characters) containing it; hulls and groups also by their name in the interface language.</summary>
    public async Task<List<IntelWatchMatch>> CandidatesAsync(string kind, string term, CancellationToken ct = default)
    {
        var lower = term.ToLowerInvariant();
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var found = new List<IntelWatchMatch>();
        // These run in the database. EF Core translates only the parameterless ToLower (to SQL
        // LOWER), not a culture overload or a StringComparison.
#pragma warning disable CA1311, CA1862
        switch (kind)
        {
            case IntelWatchKind.Pilot:
            {
                var named = await db.UniverseNames.AsNoTracking()
                    .Where(u => u.Category == "character" && u.Name.ToLower().StartsWith(lower))
                    .Select(u => new { u.EntityId, u.Name }).Take(MaxCandidates).ToListAsync(ct).ConfigureAwait(false);
                var seen = await db.IntelLastSeens.AsNoTracking()
                    .Where(r => r.Name != null && r.Name.ToLower().StartsWith(lower))
                    .Select(r => new { EntityId = r.CharacterId, Name = r.Name! }).Take(MaxCandidates).ToListAsync(ct).ConfigureAwait(false);
                found.AddRange(named.Concat(seen).GroupBy(n => n.EntityId).Select(g => g.First())
                    .Select(n => new IntelWatchMatch(kind, n.EntityId, n.Name, n.Name)));
                break;
            }
            case IntelWatchKind.Corporation or IntelWatchKind.Alliance:
            {
                var category = kind == IntelWatchKind.Corporation ? "corporation" : "alliance";
                var contains = term.Length >= IntelPilotSearch.ContainsFrom;
                var rows = await db.UniverseNames.AsNoTracking()
                    .Where(u => u.Category == category && (contains ? u.Name.ToLower().Contains(lower) : u.Name.ToLower().StartsWith(lower)))
                    .Select(u => new { u.EntityId, u.Name }).Take(MaxCandidates * 2).ToListAsync(ct).ConfigureAwait(false);
                found.AddRange(rows.Select(n => new IntelWatchMatch(kind, n.EntityId, n.Name, n.Name)));
                break;
            }
            case IntelWatchKind.Hull:
            {
                await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
                var shown = SdeNames.Find(SdeNameKind.Type, term).Select(id => (int)id).ToList();
                var rows = await (from t in db.SdeTypes.AsNoTracking()
                                  join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                                  where g.CategoryId == ShipCategoryId && t.Published
                                        && (t.Name.ToLower().Contains(lower) || shown.Contains(t.TypeId))
                                  select new { t.TypeId, t.Name }).Take(MaxCandidates * 2).ToListAsync(ct).ConfigureAwait(false);
                found.AddRange(rows.Select(t => new IntelWatchMatch(kind, t.TypeId, t.Name, SdeNames.Type(t.TypeId, t.Name))));
                break;
            }
            default:
            {
                await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
                var shown = SdeNames.Find(SdeNameKind.Group, term).Select(id => (int)id).ToList();
                var rows = await db.SdeGroups.AsNoTracking()
                    .Where(g => g.CategoryId == ShipCategoryId && g.Published && (g.Name.ToLower().Contains(lower) || shown.Contains(g.GroupId)))
                    .Select(g => new { g.GroupId, g.Name }).Take(MaxCandidates).ToListAsync(ct).ConfigureAwait(false);
                found.AddRange(rows.Select(g => new IntelWatchMatch(IntelWatchKind.Group, g.GroupId, g.Name, SdeNames.Group(g.GroupId, g.Name))));
                break;
            }
        }
#pragma warning restore CA1311, CA1862
        // Names starting with what was typed first, then the rest, each alphabetical.
        return [.. found
            .OrderBy(c => c.Label.StartsWith(term, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
            .ThenBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxCandidates)];
    }
}
