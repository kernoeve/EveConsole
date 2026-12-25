using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>Which build of the game's data is loaded. Read from the database each time: any client may have imported a newer one.</summary>
public sealed class GameDataBuilds(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>The SDE loaded, or null before the first import.</summary>
    public async Task<SdeBuildInfo?> SdeAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SdeBuildInfos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct).ConfigureAwait(false);
    }

    /// <summary>The Hoboleaks data loaded, or null before the first import.</summary>
    public async Task<HoboBuildInfo?> HoboleaksAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.HoboBuildInfos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct).ConfigureAwait(false);
    }
}
