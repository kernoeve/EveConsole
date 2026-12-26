using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Market orders, open and past.
/// </summary>
public sealed class MarketOrdersFeed(EsiClient esi, AssetActivity assetActivity)
{
    public async Task<PollingResult> FetchActiveOrdersAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiMarketOrder>>(charId,
            $"characters/{charId}/orders/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiMarketOrders
            .Where(o => o.OwnerId == charId && o.OwnerType == "character" && !o.IsHistory)
            .ExecuteDeleteAsync(ct);

        db.EsiMarketOrders.AddRange(r.Data!.Select(o => new MarketOrder
        {
            OrderId      = o.OrderId,
            OwnerId      = charId,
            OwnerType    = "character",
            TypeId       = o.TypeId,
            LocationId   = o.LocationId,
            VolumeTotal  = o.VolumeTotal,
            VolumeRemain = o.VolumeRemain,
            MinVolume    = o.MinVolume,
            Price        = (decimal)o.Price,
            IsBuyOrder   = o.IsBuyOrder,
            Duration     = o.Duration,
            Issued       = o.Issued,
            Range        = o.Range,
            Escrow       = o.Escrow.HasValue ? (decimal)o.Escrow.Value : null,
            IsCorporation = o.IsCorporation,
            RegionId     = o.RegionId,
            State        = o.State,
            IsHistory    = false,
        }));
        await db.SaveChangesAsync(ct);
        // When each order was first and last seen, and what placing or closing one has done to a
        // hangar, into the assets now. See AssetActivity.
        await AssetActivity.SeeOrdersAsync(db, charId, "character", r.Data!.Select(o => o.OrderId).ToList(), r.LastModified, ct);
        await assetActivity.RefreshAsync(ct);

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchOrderHistoryAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAllPagesAsync<EsiMarketOrder>(charId,
            $"characters/{charId}/orders/history/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var existingIds = await db.EsiMarketOrders
            .Where(o => o.OwnerId == charId && o.OwnerType == "character" && o.IsHistory)
            .Select(o => o.OrderId)
            .ToHashSetAsync(ct);

        var newOrders = r.Data!
            .Where(o => !existingIds.Contains(o.OrderId))
            .Select(o => new MarketOrder
            {
                OrderId      = o.OrderId,
                OwnerId      = charId,
                OwnerType    = "character",
                TypeId       = o.TypeId,
                LocationId   = o.LocationId,
                VolumeTotal  = o.VolumeTotal,
                VolumeRemain = o.VolumeRemain,
                MinVolume    = o.MinVolume,
                Price        = (decimal)o.Price,
                IsBuyOrder   = o.IsBuyOrder,
                Duration     = o.Duration,
                Issued       = o.Issued,
                Range        = o.Range,
                State        = o.State,
                IsHistory    = true,
            });

        db.EsiMarketOrders.AddRange(newOrders);
        await db.SaveChangesAsync(ct);
        // An order closed, or something bought: into the assets now. See AssetActivity.
        await assetActivity.RefreshAsync(ct);

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpActiveOrdersAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiMarketOrder>(
            corpId, $"corporations/{corpId}/orders/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiMarketOrders
            .Where(o => o.OwnerId == corpId && o.OwnerType == "corporation" && !o.IsHistory)
            .ExecuteDeleteAsync(ct);

        db.EsiMarketOrders.AddRange(r.Data!.Select(o => new MarketOrder
        {
            OrderId      = o.OrderId,
            OwnerId      = corpId,
            OwnerType    = "corporation",
            TypeId       = o.TypeId,
            LocationId   = o.LocationId,
            VolumeTotal  = o.VolumeTotal,
            VolumeRemain = o.VolumeRemain,
            MinVolume    = o.MinVolume,
            Price        = (decimal)o.Price,
            IsBuyOrder   = o.IsBuyOrder,
            Duration     = o.Duration,
            Issued       = o.Issued,
            Range        = o.Range,
            Escrow       = o.Escrow.HasValue ? (decimal)o.Escrow.Value : null,
            IsCorporation = o.IsCorporation,
            RegionId     = o.RegionId,
            State        = o.State,
            IssuedByCharacterId = o.IssuedBy,
            IsHistory    = false,
        }));
        await db.SaveChangesAsync(ct);
        // When each order was first and last seen, and what placing or closing one has done to a
        // hangar, into the assets now. See AssetActivity.
        await AssetActivity.SeeOrdersAsync(db, corpId, "corporation", r.Data!.Select(o => o.OrderId).ToList(), r.LastModified, ct);
        await assetActivity.RefreshAsync(ct);

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpOrderHistoryAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiMarketOrder>(
            corpId, $"corporations/{corpId}/orders/history/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var existingIds = await db.EsiMarketOrders
            .Where(o => o.OwnerId == corpId && o.OwnerType == "corporation" && o.IsHistory)
            .Select(o => o.OrderId)
            .ToHashSetAsync(ct);

        db.EsiMarketOrders.AddRange(r.Data!
            .Where(o => !existingIds.Contains(o.OrderId))
            .Select(o => new MarketOrder
            {
                OrderId      = o.OrderId,
                OwnerId      = corpId,
                OwnerType    = "corporation",
                TypeId       = o.TypeId,
                LocationId   = o.LocationId,
                VolumeTotal  = o.VolumeTotal,
                VolumeRemain = o.VolumeRemain,
                MinVolume    = o.MinVolume,
                Price        = (decimal)o.Price,
                IsBuyOrder   = o.IsBuyOrder,
                Duration     = o.Duration,
                Issued       = o.Issued,
                Range        = o.Range,
                State        = o.State,
                IssuedByCharacterId = o.IssuedBy,
                IsHistory    = true,
            }));
        await db.SaveChangesAsync(ct);
        // An order closed, or something bought: into the assets now. See AssetActivity.
        await assetActivity.RefreshAsync(ct);

        return PollingResult.From(r);
    }
}
