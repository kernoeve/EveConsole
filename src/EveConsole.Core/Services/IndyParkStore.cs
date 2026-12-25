using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>An indy park, as the pickers offer it.</summary>
public sealed record ParkChoice(int Id, string Name, bool IsDefault);

/// <summary>The indy parks set up in the app. <see cref="DataArea.IndyParks"/> says when one is added, deleted or renamed.</summary>
public sealed class IndyParkStore(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<ParkChoice>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.IndyParks.AsNoTracking().OrderBy(p => p.Name)
            .Select(p => new ParkChoice(p.Id, p.Name, p.IsDefault)).ToListAsync(ct).ConfigureAwait(false);
    }
}
