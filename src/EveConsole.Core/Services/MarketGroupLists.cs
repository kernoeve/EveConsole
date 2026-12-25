using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>The lists of market groups the opportunity tools are narrowed by.</summary>
public enum MarketGroupList { TradeExcluded, IndustryExcluded, IndustryIncluded }

/// <summary>
/// Keeps <see cref="MarketGroupList"/>s: by id, in the order they were added.
///
/// <para>⚠️ Each statement is written out whole, never a column name spliced in: PgSqlCheck can only
/// typecheck SQL it can read, and took a spliced name for a parameter.</para>
/// </summary>
public sealed class MarketGroupLists(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>The groups with their English names. One the game data no longer has is left out.</summary>
    public async Task<List<(int Id, string Name)>> ReadAsync(MarketGroupList list, CancellationToken ct = default)
    {
        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.Command(list switch
        {
            MarketGroupList.TradeExcluded    => """SELECT "ExcludedMarketGroupIds" FROM "TradeOpportunitiesSettings" WHERE "Id" = 1""",
            MarketGroupList.IndustryExcluded => """SELECT "ExcludedMarketGroupIds" FROM "IndustryOpportunitiesSettings" WHERE "Id" = 1""",
            _                                => """SELECT "IncludedMarketGroupIds" FROM "IndustryOpportunitiesSettings" WHERE "Id" = 1""",
        });
        var csv = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string ?? "";

        var ids = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var id) ? id : 0).Where(id => id != 0).ToList();
        if (ids.Count == 0) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var names = await db.SdeMarketGroups.AsNoTracking().Where(g => ids.Contains(g.MarketGroupId))
            .ToDictionaryAsync(g => g.MarketGroupId, g => g.Name, ct).ConfigureAwait(false);
        return [.. ids.Where(names.ContainsKey).Select(id => (id, names[id]))];
    }

    public async Task SaveAsync(MarketGroupList list, IEnumerable<int> groupIds, CancellationToken ct = default)
    {
        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        using var cmd = conn.Command(list switch
        {
            MarketGroupList.TradeExcluded    => """UPDATE "TradeOpportunitiesSettings" SET "ExcludedMarketGroupIds" = @ids WHERE "Id" = 1""",
            MarketGroupList.IndustryExcluded => """UPDATE "IndustryOpportunitiesSettings" SET "ExcludedMarketGroupIds" = @ids WHERE "Id" = 1""",
            _                                => """UPDATE "IndustryOpportunitiesSettings" SET "IncludedMarketGroupIds" = @ids WHERE "Id" = 1""",
        });
        cmd.AddWithValue("@ids", string.Join(",", groupIds));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
