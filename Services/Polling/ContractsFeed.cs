using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// The lists of contracts. What is in each is read by the contracts service.
/// </summary>
public sealed class ContractsFeed(EsiClient esi, AssetActivity assetActivity)
{
    public async Task<PollingResult> FetchContractsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAllPagesAsync<EsiContractData>(charId,
            $"characters/{charId}/contracts/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // Upsert: update existing rows (status/acceptance can change) and insert new ones.
        // Contracts no longer returned by ESI are retained.
        var existing = (await db.EsiContracts
                .Where(c => c.OwnerId == charId && c.OwnerType == "character")
                .ToListAsync(ct))
            .ToDictionary(c => c.ContractId);

        // When this character's contracts were last seen as they stood, for any that have moved
        // on since — the only date a deletion ever gets. See ContractRecord.StatusChangedAfter.
        var lastSeen = await ContractLag.LastSeenAsync(db, charId, "character", "char.contracts", ct);

        foreach (var c in r.Data!)
        {
            if (existing.TryGetValue(c.ContractId, out var row))
            {
                if (row.Status != c.Status) row.StatusChangedAfter = lastSeen;
                row.Status        = c.Status;
                row.AcceptorId    = c.AcceptorId;
                row.DateAccepted  = c.DateAccepted;
                row.DateCompleted = c.DateCompleted;
                row.DateExpired   = c.DateExpired;
            }
            else
            {
                db.EsiContracts.Add(new ContractRecord
                {
                    ContractId          = c.ContractId,
                    OwnerId             = charId,
                    OwnerType           = "character",
                    IssuerId            = c.IssuerId,
                    IssuerCorporationId = c.IssuerCorporationId,
                    AssigneeId          = c.AssigneeId,
                    AcceptorId          = c.AcceptorId,
                    StartLocationId     = c.StartLocationId,
                    EndLocationId       = c.EndLocationId,
                    Type                = c.Type,
                    Status              = c.Status,
                    Title               = c.Title,
                    ForCorporation      = c.ForCorporation,
                    Availability        = c.Availability,
                    DateIssued          = c.DateIssued,
                    DateExpired         = c.DateExpired,
                    DateAccepted        = c.DateAccepted,
                    DateCompleted       = c.DateCompleted,
                    DaysToComplete      = c.DaysToComplete,
                    Price               = (decimal)c.Price,
                    Reward              = (decimal)c.Reward,
                    Collateral          = (decimal)c.Collateral,
                    Buyout              = (decimal)c.Buyout,
                    Volume              = (decimal)c.Volume,
                });
            }
        }
        await db.SaveChangesAsync(ct);
        // What a job or contract has done to a hangar, into the assets now rather than at the
        // next asset poll. See AssetActivity.
        await assetActivity.RefreshAsync(ct);

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpContractsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiContractData>(
            corpId, $"corporations/{corpId}/contracts/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // Upsert: update existing rows, insert new ones, retain contracts no longer returned.
        var existing = (await db.EsiContracts
                .Where(c => c.OwnerId == corpId && c.OwnerType == "corporation")
                .ToListAsync(ct))
            .ToDictionary(c => c.ContractId);

        // As the character poll: when these were last seen as they stood, for the ones that have
        // moved on. See ContractRecord.StatusChangedAfter.
        var lastSeen = await ContractLag.LastSeenAsync(db, corpId, "corporation", "corp.contracts", ct);

        foreach (var c in r.Data!)
        {
            if (existing.TryGetValue(c.ContractId, out var row))
            {
                if (row.Status != c.Status) row.StatusChangedAfter = lastSeen;
                row.Status        = c.Status;
                row.AcceptorId    = c.AcceptorId;
                row.DateAccepted  = c.DateAccepted;
                row.DateCompleted = c.DateCompleted;
                row.DateExpired   = c.DateExpired;
            }
            else
            {
                db.EsiContracts.Add(new ContractRecord
                {
                    ContractId          = c.ContractId,
                    OwnerId             = corpId,
                    OwnerType           = "corporation",
                    IssuerId            = c.IssuerId,
                    IssuerCorporationId = c.IssuerCorporationId,
                    AssigneeId          = c.AssigneeId,
                    AcceptorId          = c.AcceptorId,
                    StartLocationId     = c.StartLocationId,
                    EndLocationId       = c.EndLocationId,
                    Type                = c.Type,
                    Status              = c.Status,
                    Title               = c.Title,
                    ForCorporation      = c.ForCorporation,
                    Availability        = c.Availability,
                    DateIssued          = c.DateIssued,
                    DateExpired         = c.DateExpired,
                    DateAccepted        = c.DateAccepted,
                    DateCompleted       = c.DateCompleted,
                    DaysToComplete      = c.DaysToComplete,
                    Price               = (decimal)c.Price,
                    Reward              = (decimal)c.Reward,
                    Collateral          = (decimal)c.Collateral,
                    Buyout              = (decimal)c.Buyout,
                    Volume              = (decimal)c.Volume,
                });
            }
        }
        await db.SaveChangesAsync(ct);
        // What a job or contract has done to a hangar, into the assets now rather than at the
        // next asset poll. See AssetActivity.
        await assetActivity.RefreshAsync(ct);

        return PollingResult.From(r);
    }
}
