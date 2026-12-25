using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>One of the user's characters, as the lists that offer them need it.</summary>
/// <param name="SignedIn">Its token still works: without, nothing can be read or written for it.</param>
public sealed record OwnCharacter(long Id, string Name, int CorporationId, bool SignedIn, string GrantedScopes)
{
    public bool HasScope(string scope) =>
        GrantedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope);
}

/// <summary>A corporation the app reads.</summary>
/// <param name="IsPersonal">The user's own, counted with their characters in what they are worth and earn.</param>
public sealed record OwnCorporation(int Id, string Name, string Ticker, bool IsPersonal, bool SignedIn);

/// <summary>The user's characters and corporations, by name. <see cref="DataArea.Owners"/> says when they change.</summary>
public sealed class OwnerDirectory(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<OwnCharacter>> CharactersAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.Characters.AsNoTracking()
            .Select(c => new OwnCharacter(c.Id, c.Name, c.CorporationId, c.RefreshToken != "", c.GrantedScopes))
            .ToListAsync(ct).ConfigureAwait(false);
        // Here and not in the database, whose own order puts capitals first or not by which one it is.
        return [.. rows.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task<List<OwnCorporation>> CorporationsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.Corporations.AsNoTracking()
            .Select(c => new OwnCorporation(c.Id, c.Name, c.Ticker, c.IsPersonal, c.RefreshToken != ""))
            .ToListAsync(ct).ConfigureAwait(false);
        return [.. rows.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>How many of them have a sign-in the server has refused.</summary>
    public async Task<int> RefusedTokensAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Characters.CountAsync(c => c.TokenError != "", ct).ConfigureAwait(false)
             + await db.Corporations.CountAsync(c => c.TokenError != "", ct).ConfigureAwait(false);
    }
}
