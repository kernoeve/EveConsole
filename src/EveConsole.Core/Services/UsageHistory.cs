using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What the AI services were used for, and what each of them charges.</summary>
public sealed class UsageHistory(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>Every rate, by kind, provider and model.</summary>
    public async Task<List<ServiceRate>> RatesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.ServiceRates.AsNoTracking()
            .OrderBy(r => r.Kind).ThenBy(r => r.Provider).ThenBy(r => r.Model)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The calls between two moments and the agent's turns they served, newest first, at most <paramref name="limit"/> of each.</summary>
    public async Task<(List<ServiceUsage> Calls, List<AgentInteraction> Turns)> UsageAsync(
        DateTimeOffset? from, DateTimeOffset? until, int limit, CancellationToken ct = default)
    {
        var parts = new List<string>();
        var ps    = new List<object>();
        if (from  is { } first) { parts.Add($"\"OccurredAt\" >= {{{ps.Count}}}"); ps.Add(first); }
        if (until is { } end)   { parts.Add($"\"OccurredAt\" < {{{ps.Count}}}");  ps.Add(end); }
        var where = parts.Count > 0 ? "WHERE " + string.Join(" AND ", parts) : "";

        // ⚠️ The turns by the same dates rather than by the ids just read. An id list is the obvious join and does not
        // scale: a wide range yields tens of thousands of distinct ids, and both engines turn that into a parameter list
        // that is slow at best and rejected at worst. The range is one indexed scan and covers the same rows.
        // Without the calls programs outside make over MCP: nothing was charged for those, and they would use up the limit.
        var turnWhere = $"{(where.Length > 0 ? where.Replace("\"OccurredAt\"", "\"StartedAt\"") + " AND" : "WHERE")} \"Provider\" <> '{AgentInteraction.OutsideProvider}'";

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
#pragma warning disable EF1002
        var calls = await db.ServiceUsage.FromSqlRaw(   // NOSONAR - the WHERE holds only placeholders for the date parameters; limit is an int.
                $"SELECT * FROM \"ServiceUsage\" {where} ORDER BY \"OccurredAt\" DESC LIMIT {limit}", ps.ToArray())
            .AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var turns = await db.AgentInteractions.FromSqlRaw(   // NOSONAR - the WHERE holds only placeholders for the date parameters; limit is an int.
                $"SELECT * FROM \"AgentInteractions\" {turnWhere} ORDER BY \"StartedAt\" DESC LIMIT {limit}", ps.ToArray())
            .AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002
        return (calls, turns);
    }

    /// <summary>Writes the prices and notes of these rates, and stamps each with when. One deleted meanwhile is left out.</summary>
    public async Task SaveRatesAsync(IReadOnlyList<ServiceRate> rates, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ids  = rates.Select(r => r.Id).ToList();
        var live = await db.ServiceRates.Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct).ConfigureAwait(false);
        foreach (var rate in rates)
        {
            if (!live.TryGetValue(rate.Id, out var row)) continue;
            row.InputPerUnit      = rate.InputPerUnit;
            row.OutputPerUnit     = rate.OutputPerUnit;
            row.CacheReadPerUnit  = rate.CacheReadPerUnit;
            row.CacheWritePerUnit = rate.CacheWritePerUnit;
            row.Notes             = rate.Notes;
            row.UpdatedAt         = AppClock.UtcNow;
            rate.UpdatedAt        = row.UpdatedAt;
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
