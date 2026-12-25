using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What the log viewers read back: the app's own errors, the game's logs and its chat.</summary>
/// <remarks>The game's own rows keep their time as ISO text in UTC, so the dates here are that too; null for an open end.</remarks>
public sealed class LogHistory(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>The app's own log, newest first, at most <paramref name="limit"/> rows.</summary>
    /// <remarks>⚠️ In UTC. On SQLite the comparison is between text, where an offset is only more characters.</remarks>
    public async Task<List<AppErrorEntry>> ErrorsAsync(
        DateTimeOffset? from, DateTimeOffset? until, bool errorsOnly, int limit = 5000, CancellationToken ct = default)
    {
        // DateTimeOffset can't be compared in a LINQ Where against SQLite, so filter in raw SQL with DateTimeOffset
        // parameters: EF converts them to the stored text format.
        var parts = new List<string>();
        var ps    = new List<object>();
        if (from  is { } first) { parts.Add($"\"OccurredAt\" >= {{{ps.Count}}}"); ps.Add(first.ToUniversalTime()); }
        if (until is { } end)   { parts.Add($"\"OccurredAt\" < {{{ps.Count}}}");  ps.Add(end.ToUniversalTime()); }
        if (errorsOnly) parts.Add($"\"Severity\" = {(int)LogSeverity.Error}");
        var where = parts.Count > 0 ? "WHERE " + string.Join(" AND ", parts) : "";

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
#pragma warning disable EF1002
        return await db.AppErrors.FromSqlRaw(   // NOSONAR - the WHERE holds placeholders for the date parameters and an enum's integer.
                $"SELECT * FROM \"AppErrorLog\" {where} ORDER BY \"OccurredAt\" DESC LIMIT {limit}", ps.ToArray())
            .AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002
    }

    // ── Game log ──────────────────────────────────────────────────────────────

    // In the database: EF Core translates only the two-argument string.Compare to a SQL comparison, and ISO dates sort
    // the same in every collation.
#pragma warning disable CA1309
    private static IQueryable<GameLogEvent> Between(IQueryable<GameLogEvent> q, string? fromIso, string? untilIso)
    {
        if (fromIso  is not null) q = q.Where(e => string.Compare(e.OccurredAt, fromIso)  >= 0);
        if (untilIso is not null) q = q.Where(e => string.Compare(e.OccurredAt, untilIso) < 0);
        return q;
    }

    private static IQueryable<ChatMessage> Between(IQueryable<ChatMessage> q, string? fromIso, string? untilIso)
    {
        if (fromIso  is not null) q = q.Where(m => string.Compare(m.OccurredAt, fromIso)  >= 0);
        if (untilIso is not null) q = q.Where(m => string.Compare(m.OccurredAt, untilIso) < 0);
        return q;
    }
#pragma warning restore CA1309

    /// <summary>The kinds of event there are between two moments, by name.</summary>
    public async Task<List<string>> GameLogKindsAsync(string? fromIso, string? untilIso, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await Between(db.GameLogEvents.AsNoTracking(), fromIso, untilIso)
            .Select(e => e.Kind).Distinct().OrderBy(k => k).ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Game log events, newest first. A null kind is any; the text is looked for in the line and the names on it.</summary>
    public async Task<List<GameLogEvent>> GameLogAsync(
        string? fromIso, string? untilIso, string? kind, string search, int limit, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var q = Between(db.GameLogEvents.AsNoTracking(), fromIso, untilIso);
        if (kind is not null) q = q.Where(e => e.Kind == kind);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(e => (e.RawText != null       && EF.Functions.Like(e.RawText,       like))
                          || (e.SourceName != null    && EF.Functions.Like(e.SourceName,    like))
                          || (e.TargetName != null    && EF.Functions.Like(e.TargetName,    like))
                          || (e.CharacterName != null && EF.Functions.Like(e.CharacterName, like)));
        }
        return await q.OrderByDescending(e => e.OccurredAt).Take(limit).ToListAsync(ct).ConfigureAwait(false);
    }

    // ── Chat ──────────────────────────────────────────────────────────────────

    /// <summary>The channels with anything said in them between two moments, the busiest first.</summary>
    public async Task<List<(string Name, int Messages)>> ChatChannelsAsync(string? fromIso, string? untilIso, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var channels = await Between(db.ChatMessages.AsNoTracking(), fromIso, untilIso)
            .GroupBy(m => m.ChannelName)
            .Select(g => new { Name = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .ToListAsync(ct).ConfigureAwait(false);
        return [.. channels.Select(c => (c.Name, c.Count))];
    }

    /// <summary>What was said in one channel, newest first. The text is looked for in the message and the sender's name.</summary>
    public async Task<List<ChatMessage>> ChatAsync(
        string channel, string? fromIso, string? untilIso, bool hideSystem, string search, int limit, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var q = Between(db.ChatMessages.AsNoTracking().Where(m => m.ChannelName == channel), fromIso, untilIso);
        if (hideSystem) q = q.Where(m => !m.IsSystemMessage);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(m => EF.Functions.Like(m.Message, like) || EF.Functions.Like(m.SenderName, like));
        }
        return await q.OrderByDescending(m => m.OccurredAt).Take(limit).ToListAsync(ct).ConfigureAwait(false);
    }
}
