using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>One of the user's characters for a route or a jump to start from.</summary>
/// <param name="System">The system's English name, blank where none is known.</param>
/// <param name="JumpDriveCalibration">The skill's level, or null when it is not trained or not known.</param>
public sealed record CharacterPlace(
    long Id, string Name, long? AllianceId, bool Online, int? SystemId, string System, int? ShipTypeId, int? JumpDriveCalibration);

/// <summary>Where the user's characters are and what they are flying, as last polled.</summary>
public sealed class CharacterWhereabouts(IDbContextFactory<AppDbContext> dbFactory)
{
    private const int JumpDriveCalibrationId = 21611;

    public async Task<List<CharacterPlace>> AllAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await (from c in db.Characters.AsNoTracking()
                          join s in db.CharacterStatuses.AsNoTracking() on c.Id equals s.CharacterId into st
                          from s in st.DefaultIfEmpty()
                          select new { c.Id, c.Name, c.AllianceId, Online = s != null && s.Online,
                                       SystemId = s == null ? null : s.SolarSystemId,
                                       ShipTypeId = s == null ? null : s.ShipTypeId })
                         .ToListAsync(ct).ConfigureAwait(false);
        var skills  = await SkillLevels.LoadAsync(db, rows.Select(r => r.Id).ToList(), [JumpDriveCalibrationId], ct).ConfigureAwait(false);
        var systems = await db.SystemsAsync(rows.Where(r => r.SystemId is not null).Select(r => r.SystemId!.Value), ct).ConfigureAwait(false);
        return [.. rows.Select(r => new CharacterPlace(r.Id, r.Name, r.AllianceId, r.Online, r.SystemId,
            r.SystemId is int id && systems.TryGetValue(id, out var system) ? system.Name : "", r.ShipTypeId,
            skills.TryGetValue(r.Id, out var levels) && levels.TryGetValue(JumpDriveCalibrationId, out var level) ? level : null))];
    }

    /// <summary>Everyone whose status is known, with the names of where the ones online are.</summary>
    internal async Task<List<OnlineCharacterRow>> OnlineAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await OnlineCharacters.ReadAsync(db, ct).ConfigureAwait(false);
    }
}
