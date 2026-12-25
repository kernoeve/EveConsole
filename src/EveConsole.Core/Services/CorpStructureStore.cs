using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A corporation's structures, and how its two lists of them were last read.</summary>
public sealed record CorpStructureList(List<CorpStructureInfo> Structures, CorpListRead StructuresRead, CorpListRead TowersRead);

/// <summary>What Corp Structures shows, and the fit each structure type is set to have.</summary>
public sealed class CorpStructureStore(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<CorpStructureList> LoadAsync(long corpId, CancellationToken ct = default) => new(
        await CorpStructures.LoadAsync(dbFactory, corpId, ct).ConfigureAwait(false),
        await CorpStructures.ListReadAsync(dbFactory, corpId, CorpStructures.StructuresEndpoint, ct).ConfigureAwait(false),
        await CorpStructures.ListReadAsync(dbFactory, corpId, CorpStructures.StarbasesEndpoint, ct).ConfigureAwait(false));

    /// <inheritdoc cref="CorpStructureFits.RequiredAsync"/>
    public Task<Dictionary<int, CorpRequiredFit>> RequiredFitsAsync(long corpId, CancellationToken ct = default) =>
        CorpStructureFits.RequiredAsync(dbFactory, corpId, ct);

    /// <inheritdoc cref="CorpStructureFits.ChoicesAsync"/>
    public Task<List<CorpFitChoice>> FitChoicesAsync(IReadOnlyCollection<int> structureTypeIds, CancellationToken ct = default) =>
        CorpStructureFits.ChoicesAsync(dbFactory, structureTypeIds, ct);

    /// <inheritdoc cref="CorpStructureFits.SetAsync"/>
    public Task SetFitAsync(long corpId, int structureTypeId, CorpFitChoice? choice, CancellationToken ct = default) =>
        CorpStructureFits.SetAsync(dbFactory, corpId, structureTypeId, choice, ct);
}
