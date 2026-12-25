using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Agent.Tools.Data;

/// <summary>Finds the item a model means by the name it wrote.</summary>
internal static class NamedType
{
    /// <summary>The item of this name, whatever its case; or null and what to say instead, with the closest names there are.</summary>
    public static async Task<((int Id, string Name)? Type, string Problem)> FindAsync(AppDbContext db, string name, CancellationToken ct)
    {
        var wanted = name.Trim().ToLowerInvariant();
        if (wanted.Length == 0) return (null, "An item has no name.");
#pragma warning disable CA1862, CA1304, CA1311 // Turned into the database's own lower(), where no comparison option can go.
        var exact = await db.SdeTypes.AsNoTracking().Where(t => t.Name.ToLower() == wanted)
            .OrderByDescending(t => t.Published).Select(t => new { t.TypeId, t.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (exact is not null) return ((exact.TypeId, exact.Name), "");

        var close = await db.SdeTypes.AsNoTracking().Where(t => t.Published && t.Name.ToLower().Contains(wanted))
            .OrderBy(t => t.Name.Length).Select(t => t.Name).Take(5).ToListAsync(ct).ConfigureAwait(false);
#pragma warning restore CA1862, CA1304, CA1311
        return (null, $"No item is called \"{name.Trim()}\"." + (close.Count > 0 ? $" Closest: {string.Join(", ", close)}." : ""));
    }
}
