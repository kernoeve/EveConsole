using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// A character's skills, training queue and attributes.
/// </summary>
public sealed class SkillsFeed(EsiClient esi)
{
    public async Task<PollingResult> FetchSkillsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<EsiSkills>(charId, $"characters/{charId}/skills/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiSkills.Where(s => s.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiSkills.AddRange(r.Data!.Skills.Select(s => new StoredSkill
        {
            CharacterId        = charId,
            SkillId            = s.SkillId,
            TrainedSkillLevel  = s.TrainedSkillLevel,
            ActiveSkillLevel   = s.ActiveSkillLevel,
            SkillpointsInSkill = s.SkillpointsInSkill,
        }));
        await db.SaveChangesAsync(ct);

        // The pilot's own totals, which the Characters summary shows. They were set only when
        // the pilot was picked on the sign-in screen, so every other pilot read 0 SP.
        long total = r.Data.TotalSp;
        int  unallocated = r.Data.UnallocatedSp;
        await db.Characters.Where(c => c.Id == charId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.TotalSp, total).SetProperty(c => c.UnallocatedSp, unallocated), ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchSkillQueueAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiSkillQueueItem>>(charId,
            $"characters/{charId}/skillqueue/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiSkillQueue.Where(s => s.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiSkillQueue.AddRange(r.Data!.Select(s => new StoredSkillQueueEntry
        {
            CharacterId    = charId,
            QueuePosition  = s.QueuePosition,
            SkillId        = s.SkillId,
            FinishedLevel  = s.FinishedLevel,
            TrainingStartSp = s.TrainingStartSp,
            LevelStartSp   = s.LevelStartSp,
            LevelEndSp     = s.LevelEndSp,
            StartDate      = s.StartDate,
            FinishDate     = s.FinishDate,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchAttributesAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<EsiCharacterAttributesData>(charId,
            $"characters/{charId}/attributes/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var existing = await db.EsiCharacterAttributes.FindAsync([charId], ct);
        if (existing is null)
        {
            db.EsiCharacterAttributes.Add(new StoredCharacterAttributes
            {
                CharacterId              = charId,
                Charisma                 = r.Data!.Charisma,
                Intelligence             = r.Data.Intelligence,
                Memory                   = r.Data.Memory,
                Perception               = r.Data.Perception,
                Willpower                = r.Data.Willpower,
                BonusRemaps              = r.Data.BonusRemaps,
                LastRemapDate            = r.Data.LastRemapDate,
                AccruingRemapCooldownDate = r.Data.AccruingRemapCooldownDate,
                UpdatedAt                = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            existing.Charisma                 = r.Data!.Charisma;
            existing.Intelligence             = r.Data.Intelligence;
            existing.Memory                   = r.Data.Memory;
            existing.Perception               = r.Data.Perception;
            existing.Willpower                = r.Data.Willpower;
            existing.BonusRemaps              = r.Data.BonusRemaps;
            existing.LastRemapDate            = r.Data.LastRemapDate;
            existing.AccruingRemapCooldownDate = r.Data.AccruingRemapCooldownDate;
            existing.UpdatedAt                = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }
}
