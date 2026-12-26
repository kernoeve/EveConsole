using EveConsole.Api;
using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Online;

/// <summary>Who is in a server's groups, by name: the server knows them by EVE's ids alone.</summary>
public class GroupDirectory(StoreDirectory names, IDbContextFactory<AppDbContext> dbFactory, EsiClient esi)
{
    /// <summary>Who a typed name is, or null when there is no such character, corporation or alliance.</summary>
    public Task<(long Id, string Name)?> FindAsync(string name, string kind, CancellationToken ct = default) => names.ResolveAsync(name.Trim(), kind, ct);

    /// <summary>What ids are called. One that nobody can name is left out.</summary>
    public async Task<IReadOnlyDictionary<long, string>> NamesAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var known = await db.UniverseNames.AsNoTracking().Where(n => ids.Contains(n.EntityId))
            .Select(n => new { n.EntityId, n.Name }).ToListAsync(ct);
        var named = known.GroupBy(n => n.EntityId).ToDictionary(g => g.Key, g => g.First().Name);

        List<long> asked = [.. ids.Where(id => !named.ContainsKey(id)).Distinct()];
        if (asked.Count == 0) return named;
        try
        {
            foreach (var n in await esi.GetNamesAsync(asked, ct)) named[n.Id] = n.Name;
        }
        catch (HttpRequestException) { /* EVE is down, or one of them is gone: those keep their numbers. */ }
        return named;
    }
}
