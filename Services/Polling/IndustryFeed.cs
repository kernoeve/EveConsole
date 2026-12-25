using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Industry jobs, blueprints and the facilities a corporation runs them in.
/// </summary>
public sealed class IndustryFeed(EsiClient esi, AssetActivity assetActivity)
{
    // ESI's industry-jobs feed only carries jobs within roughly the past 90 days. A long job (e.g.
    // capital ME/TE research) can outlive that window and drop out of the feed while its last-seen
    // status is still "active" — leaving a finished, since-delivered job stuck showing as active /
    // ready-to-deliver forever, because the upsert above only touches jobs ESI still returns.
    //
    // Reconcile that: a stored job whose timer has elapsed but that a COMPLETE pull no longer returns
    // has left the active set — it was delivered (or cancelled) and aged out. Mark it delivered so it
    // stops surfacing as active. Gated on `complete` so a silently-dropped page can never be mistaken
    // for a vanished job.
    private static void ReconcileVanishedJobs(
        IEnumerable<IndustryJob> stored, HashSet<int> returnedIds, bool complete)
    {
        if (!complete) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var row in stored)
        {
            if (!returnedIds.Contains(row.JobId)
                && row.EndDate < now
                && row.Status is "active" or "paused" or "ready")
            {
                row.Status = "delivered";
            }
        }
    }

    public async Task<PollingResult> FetchIndustryJobsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiIndustryJob>>(charId,
            $"characters/{charId}/industry/jobs/?include_completed=true", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // Upsert: ESI only returns jobs within the past 90 days; older rows are kept as-is.
        // Status, PauseDate, CompletedDate, CompletedCharacterId, SuccessfulRuns are mutable.
        var existingMap = (await db.EsiIndustryJobs
            .Where(j => j.OwnerId == charId && j.OwnerType == "character")
            .ToListAsync(ct))
            .ToDictionary(j => j.JobId);

        foreach (var j in r.Data!)
        {
            if (existingMap.TryGetValue(j.JobId, out var row))
            {
                row.Status               = j.Status;
                row.PauseDate            = j.PauseDate;
                row.CompletedDate        = j.CompletedDate;
                row.CompletedCharacterId = j.CompletedCharacterId;
                row.SuccessfulRuns       = j.SuccessfulRuns;
            }
            else
            {
                db.EsiIndustryJobs.Add(new IndustryJob
                {
                    JobId                = j.JobId,
                    OwnerId              = charId,
                    OwnerType            = "character",
                    InstallerId          = j.InstallerId,
                    FacilityId           = j.FacilityId,
                    StationId            = j.StationId,
                    ActivityId           = j.ActivityId,
                    BlueprintId          = j.BlueprintId,
                    BlueprintTypeId      = j.BlueprintTypeId,
                    BlueprintLocationId  = j.BlueprintLocationId,
                    OutputLocationId     = j.OutputLocationId,
                    Runs                 = j.Runs,
                    Cost                 = (decimal)j.Cost,
                    LicensedRuns         = j.LicensedRuns,
                    Probability          = j.Probability,
                    ProductTypeId        = j.ProductTypeId,
                    Status               = j.Status,
                    Duration             = j.Duration,
                    StartDate            = j.StartDate,
                    EndDate              = j.EndDate,
                    PauseDate            = j.PauseDate,
                    CompletedDate        = j.CompletedDate,
                    CompletedCharacterId = j.CompletedCharacterId,
                    SuccessfulRuns       = j.SuccessfulRuns,
                });
            }
        }

        // Single-page fetch: complete only if the endpoint didn't paginate beyond page 1.
        ReconcileVanishedJobs(existingMap.Values,
            r.Data!.Select(j => j.JobId).ToHashSet(), r.Complete && r.TotalPages <= 1);

        await db.SaveChangesAsync(ct);
        // What a job or contract has done to a hangar, into the assets now rather than at the
        // next asset poll. See AssetActivity.
        await assetActivity.RefreshAsync(ct);

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchBlueprintsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAllPagesAsync<EsiBlueprintData>(charId,
            $"characters/{charId}/blueprints/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiBlueprints
            .Where(b => b.OwnerId == charId && b.OwnerType == "character")
            .ExecuteDeleteAsync(ct);
        db.EsiBlueprints.AddRange(r.Data!.Select(b => new CharacterBlueprint
        {
            ItemId             = b.ItemId,
            OwnerId            = charId,
            OwnerType          = "character",
            TypeId             = b.TypeId,
            LocationId         = b.LocationId,
            LocationFlag       = b.LocationFlag,
            Quantity           = b.Quantity,
            TimeEfficiency     = b.TimeEfficiency,
            MaterialEfficiency = b.MaterialEfficiency,
            Runs               = b.Runs,
        }));
        await db.SaveChangesAsync(ct);
        await AssetActivity.RecordBlueprintsAsync(db, charId, "character", r.LastModified, ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpIndustryJobsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiIndustryJob>(
            corpId, $"corporations/{corpId}/industry/jobs/?include_completed=true", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var existingMap = (await db.EsiIndustryJobs
            .Where(j => j.OwnerId == corpId && j.OwnerType == "corporation")
            .ToListAsync(ct))
            .ToDictionary(j => j.JobId);

        foreach (var j in r.Data!)
        {
            if (existingMap.TryGetValue(j.JobId, out var row))
            {
                row.Status               = j.Status;
                row.PauseDate            = j.PauseDate;
                row.CompletedDate        = j.CompletedDate;
                row.CompletedCharacterId = j.CompletedCharacterId;
                row.SuccessfulRuns       = j.SuccessfulRuns;
            }
            else
            {
                db.EsiIndustryJobs.Add(new IndustryJob
                {
                    JobId                = j.JobId,
                    OwnerId              = corpId,
                    OwnerType            = "corporation",
                    InstallerId          = j.InstallerId,
                    FacilityId           = j.FacilityId,
                    StationId            = j.StationId,
                    ActivityId           = j.ActivityId,
                    BlueprintId          = j.BlueprintId,
                    BlueprintTypeId      = j.BlueprintTypeId,
                    BlueprintLocationId  = j.BlueprintLocationId,
                    OutputLocationId     = j.OutputLocationId,
                    Runs                 = j.Runs,
                    Cost                 = (decimal)j.Cost,
                    LicensedRuns         = j.LicensedRuns,
                    Probability          = j.Probability,
                    ProductTypeId        = j.ProductTypeId,
                    Status               = j.Status,
                    Duration             = j.Duration,
                    StartDate            = j.StartDate,
                    EndDate              = j.EndDate,
                    PauseDate            = j.PauseDate,
                    CompletedDate        = j.CompletedDate,
                    CompletedCharacterId = j.CompletedCharacterId,
                    SuccessfulRuns       = j.SuccessfulRuns,
                });
            }
        }

        ReconcileVanishedJobs(existingMap.Values,
            r.Data!.Select(j => j.JobId).ToHashSet(), r.Complete);

        await db.SaveChangesAsync(ct);
        // What a job or contract has done to a hangar, into the assets now rather than at the
        // next asset poll. See AssetActivity.
        await assetActivity.RefreshAsync(ct);

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpBlueprintsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiBlueprintData>(
            corpId, $"corporations/{corpId}/blueprints/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // ⚠️ The same delete-then-insert window as the assets above. Blueprint supply nets job
        // and shelf demand against what is owned by reading EsiBlueprints and EsiAssets
        // together, so an empty moment here reads as "we own none of it" and would raise a
        // purchase for prints already sitting in the hangar.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiBlueprints
            .Where(b => b.OwnerId == corpId && b.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiBlueprints.AddRange(r.Data!.Select(b => new CharacterBlueprint
        {
            ItemId             = b.ItemId,
            OwnerId            = corpId,
            OwnerType          = "corporation",
            TypeId             = b.TypeId,
            LocationId         = b.LocationId,
            LocationFlag       = b.LocationFlag,
            Quantity           = b.Quantity,
            TimeEfficiency     = b.TimeEfficiency,
            MaterialEfficiency = b.MaterialEfficiency,
            Runs               = b.Runs,
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await AssetActivity.RecordBlueprintsAsync(db, corpId, "corporation", r.LastModified, ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpFacilitiesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAuthAsync<List<EsiCorpFacilityEntry>>(
            corpId, $"corporations/{corpId}/facilities/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiCorpFacilities.Where(f => f.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpFacilities.AddRange(r.Data!.Select(f => new CorpFacility
        {
            CorporationId = corpId,
            FacilityId    = f.FacilityId,
            TypeId        = f.TypeId,
            SystemId      = f.SystemId,
            RegionId      = f.RegionId,
            TaxRate       = f.TaxRate,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }
}
