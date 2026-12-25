using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// Which conditions raise an alert: one row, saved whole.
/// <para>⚠️ A context per load and per save, not one held: the Overview reloads these while the Settings tab may be
/// saving them, and one context cannot run both.</para>
/// </summary>
public sealed class AlertSettingsStore(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>Null until they are first saved, when every rule stands as a new <see cref="AlertSettings"/> has it.</summary>
    public async Task<AlertSettings?> LoadAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.AlertSettings.AsNoTracking().FirstOrDefaultAsync(a => a.Id == 1, ct).ConfigureAwait(false);
    }

    public async Task SaveAsync(AlertSettings s, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // ⚠️ bool, never 1/0: these columns are BOOLEAN on PostgreSQL, which refuses an integer
        // for one, so every save of this tab failed there — every box came back ticked on the next
        // open. SQLite stores a bool as 1/0 anyway.
        // "PiStaleData" is retired (see AlertSettings) but still NOT NULL, so a first save names it.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "AlertSettings"
                ("Id","SkillQueueEmpty","SkillQueuePaused","SkillQueueEmptyInDays","SkillQueueEmptyDays","AssetSafety","InactiveStandingProjects","StandingBuyOrdersAttention","UnriggedIndustryJobs","IndustryJobsReady","OutstandingContracts","ExpiringContracts",
                 "PiExtractors","PiStorage","PiInputs","PiFreeSlots","PiStaleData","UnreadMail",
                 "StructureFuel","StructureFuelDays","StructureAttacked","StructureFitMissing","StructureFitWrong",
                 "StructureAmmoLow","StructureAmmoPct","StructureFightersLow","StructureFightersPct",
                 "DenAnarchy","DenAnarchyLevel","DenAttacked","DenNewMto")
            VALUES (1,{s.SkillQueueEmpty},{s.SkillQueuePaused},{s.SkillQueueEmptyInDays},{s.SkillQueueEmptyDays},{s.AssetSafety},{s.InactiveStandingProjects},{s.StandingBuyOrdersAttention},{s.UnriggedIndustryJobs},{s.IndustryJobsReady},{s.OutstandingContracts},{s.ExpiringContracts},
                    {s.PiExtractors},{s.PiStorage},{s.PiInputs},{s.PiFreeSlots},{false},{s.UnreadMail},
                    {s.StructureFuel},{s.StructureFuelDays},{s.StructureAttacked},{s.StructureFitMissing},{s.StructureFitWrong},{s.StructureAmmoLow},{s.StructureAmmoPct},{s.StructureFightersLow},{s.StructureFightersPct},
                    {s.DenAnarchy},{s.DenAnarchyLevel},{s.DenAttacked},{s.DenNewMto})
            ON CONFLICT("Id") DO UPDATE SET
                "SkillQueueEmpty"             = excluded."SkillQueueEmpty",
                "SkillQueuePaused"            = excluded."SkillQueuePaused",
                "SkillQueueEmptyInDays"       = excluded."SkillQueueEmptyInDays",
                "SkillQueueEmptyDays"         = excluded."SkillQueueEmptyDays",
                "AssetSafety"                 = excluded."AssetSafety",
                "InactiveStandingProjects"    = excluded."InactiveStandingProjects",
                "StandingBuyOrdersAttention"  = excluded."StandingBuyOrdersAttention",
                "UnriggedIndustryJobs"        = excluded."UnriggedIndustryJobs",
                "IndustryJobsReady"           = excluded."IndustryJobsReady",
                "OutstandingContracts"        = excluded."OutstandingContracts",
                "ExpiringContracts"           = excluded."ExpiringContracts",
                "PiExtractors"                = excluded."PiExtractors",
                "PiStorage"                   = excluded."PiStorage",
                "PiInputs"                    = excluded."PiInputs",
                "PiFreeSlots"                 = excluded."PiFreeSlots",
                "UnreadMail"                  = excluded."UnreadMail",
                "StructureFuel"               = excluded."StructureFuel",
                "StructureFuelDays"           = excluded."StructureFuelDays",
                "StructureAttacked"           = excluded."StructureAttacked",
                "StructureFitMissing"         = excluded."StructureFitMissing",
                "StructureFitWrong"           = excluded."StructureFitWrong",
                "StructureAmmoLow"            = excluded."StructureAmmoLow",
                "StructureAmmoPct"            = excluded."StructureAmmoPct",
                "StructureFightersLow"        = excluded."StructureFightersLow",
                "StructureFightersPct"        = excluded."StructureFightersPct",
                "DenAnarchy"                  = excluded."DenAnarchy",
                "DenAnarchyLevel"             = excluded."DenAnarchyLevel",
                "DenAttacked"                 = excluded."DenAttacked",
                "DenNewMto"                   = excluded."DenNewMto"
            """, ct).ConfigureAwait(false);
    }
}
