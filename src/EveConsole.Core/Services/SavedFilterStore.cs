using System.Text.Json;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// One filter row as it is kept. ⚠️ The column's own name and the comparison's SQL, never the words the screen shows for
/// them: those follow the interface language, and a filter saved in one language is opened in another.
/// </summary>
public sealed record SavedFilterRow(string Column, string Op, string Value);

/// <summary>A saved filter with its rows read.</summary>
public sealed record NamedFilter(long Id, string Name, IReadOnlyList<SavedFilterRow> Rows);

/// <summary>
/// Filters saved under a name. In the database, so every PC on a shared one offers the same list, as it does saved fits;
/// which of them is on screen is each PC's own business and is not kept.
/// </summary>
public sealed class SavedFilterStore(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<NamedFilter>> ListAsync(string tool, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.SavedFilters.AsNoTracking().Where(f => f.Tool == tool).ToListAsync(ct).ConfigureAwait(false);
        return [.. rows.Select(f => new NamedFilter(f.Id, f.Name, Read(f.Rows))).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Saves over filter <paramref name="id"/>, or as a new one when null or since deleted. Returns its id.</summary>
    public async Task<long> SaveAsync(long? id, string tool, string name, IReadOnlyList<SavedFilterRow> rows, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = id is { } existing ? await db.SavedFilters.FirstOrDefaultAsync(f => f.Id == existing, ct).ConfigureAwait(false) : null;
        // The name of one that is there stays: another PC may have given it a new one since.
        if (row is null) db.SavedFilters.Add(row = new SavedFilter { Tool = tool, Name = name });
        row.Rows      = JsonSerializer.Serialize(rows);
        row.UpdatedAt = AppClock.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return row.Id;
    }

    /// <summary>Gives a filter another name and leaves its rows as they are kept.</summary>
    public async Task RenameAsync(long id, string name, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.SavedFilters.Where(f => f.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Name, name).SetProperty(f => f.UpdatedAt, AppClock.UtcNow), ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.SavedFilters.Where(f => f.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    /// <summary>A damaged entry opens as a filter with no rows, so it can still be seen, saved over or deleted.</summary>
    private static List<SavedFilterRow> Read(string json)
    {
        try { return JsonSerializer.Deserialize<List<SavedFilterRow>>(json)?.Where(r => r is { Column: not null, Op: not null, Value: not null }).ToList() ?? []; }
        catch (JsonException) { return []; }
    }
}
