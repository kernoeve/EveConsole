using System.Text.Json;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A saved plan in the list: its name, and what it cost and was worth when saved.</summary>
public sealed record PlanListed(long Id, string Name, decimal NetCost, decimal MarketValue, int Revision, DateTimeOffset SavedAt);

/// <summary>A saved plan with everything in it.</summary>
public sealed record NamedPlan(PlanListed Listed, PlanContent Content);

/// <summary>Production plans saved under a name. In the database, so every PC on a shared one offers the same list.</summary>
public sealed class ProductionPlanStore(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>⚠️ In one order whatever order the choices were made in: <see cref="IsSame"/> compares the text.</summary>
    public static string Encode(PlanContent content) => JsonSerializer.Serialize(content with
    {
        Choices = content.Choices with
        {
            Build      = Sorted(content.Choices.Build),
            Me         = Sorted(content.Choices.Me),
            Decryptors = Sorted(content.Choices.Decryptors),
            Paid       = Sorted(content.Choices.Paid),
            Locked     = content.Choices.Locked is { } locked ? Sorted(locked) : null,
        },
    });

    private static Dictionary<int, T> Sorted<T>(Dictionary<int, T> choices) => choices.OrderBy(c => c.Key).ToDictionary(c => c.Key, c => c.Value);

    /// <summary>The same plan, whatever its park is called now.</summary>
    public static bool IsSame(PlanContent a, PlanContent b) => Encode(a with { ParkName = "" }) == Encode(b with { ParkName = "" });

    /// <summary>The plan in this text, or null when it is not one.</summary>
    public static PlanContent? Decode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonSerializer.Deserialize<PlanContent>(text); }
        catch (JsonException) { return null; }
    }

    public async Task<List<PlanListed>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.SavedProductionPlans.AsNoTracking()
            .Select(p => new PlanListed(p.Id, p.Name, p.NetCost, p.MarketValue, p.Revision, p.UpdatedAt)).ToListAsync(ct).ConfigureAwait(false);
        return [.. rows.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task<NamedPlan?> OpenAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var p = await db.SavedProductionPlans.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        return p is not null && Decode(p.Content) is { } content
            ? new NamedPlan(new PlanListed(p.Id, p.Name, p.NetCost, p.MarketValue, p.Revision, p.UpdatedAt), content) : null;
    }

    /// <summary>
    /// Saves over plan <paramref name="id"/>, or as a new one when null or since deleted. Null when the plan is no longer at
    /// <paramref name="revision"/>, because another PC saved it meanwhile: nothing is written then. No revision saves over it regardless.
    /// </summary>
    public async Task<PlanListed?> SaveAsync(long? id, int? revision, string name, PlanContent content, decimal netCost, decimal marketValue,
                                             CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = id is { } existing ? await db.SavedProductionPlans.FirstOrDefaultAsync(p => p.Id == existing, ct).ConfigureAwait(false) : null;
        if (row is not null && revision is { } opened && row.Revision != opened) return null;
        // The name of one that is there stays: another PC may have given it a new one since.
        if (row is null) db.SavedProductionPlans.Add(row = new SavedProductionPlan { Name = name });
        row.Content     = Encode(content);
        row.NetCost     = netCost;
        row.MarketValue = marketValue;
        row.Revision++;
        row.UpdatedAt   = AppClock.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new PlanListed(row.Id, row.Name, row.NetCost, row.MarketValue, row.Revision, row.UpdatedAt);
    }

    public async Task RenameAsync(long id, string name, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.SavedProductionPlans.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, name), ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.SavedProductionPlans.Where(p => p.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }
}
