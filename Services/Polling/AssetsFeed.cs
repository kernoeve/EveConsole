using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// What a character and a corporation own, and where each item really is.
/// </summary>
public sealed class AssetsFeed(EsiClient esi, AssetActivity assetActivity, StructureLookup structures)
{
    // Walks the parent-chain for every asset and returns {ItemId → (RootLocationId, RootLocationType)}.
    // A terminal is reached when LocationType is not 'item', or when the LocationId is not found
    // among the asset ItemIds (meaning it's an external player structure > 1T, or an unknown ref).
    //
    // A structure you own is the awkward case. It appears in your own asset list as an item
    // anchored in space, so a plain walk climbs straight through it and roots everything inside
    // to the solar system — 6,391 rows on the account this was found on, all of it real dockable
    // stock that no station-keyed query could then see. An owned structure is a location, not a
    // step on the way to one, so the walk stops there.
    private const string AnchoredInSpace = "AutoFit";

    private static Dictionary<long, (long RootId, string RootType)> ComputeRootLocations(
        IReadOnlyList<EsiAsset> assets)
    {
        var byId   = assets.ToDictionary(a => a.ItemId);
        var result = new Dictionary<long, (long, string)>(assets.Count);

        foreach (var asset in assets)
        {
            var current = asset;
            int depth   = 0;
            while (true)
            {
                // Reached an owned structure by climbing into it: that structure is the location.
                // Typed "other", the same as an external player structure, so it resolves through
                // the structure-name cache like any other dockable place.
                //
                // Only when climbing — a structure asked about itself really is in space. And only
                // for AutoFit, which is what anchored structures and starbases carry; a ship in
                // space carries ActiveShip and genuinely is in space.
                if (current.ItemId != asset.ItemId
                    && current.LocationType == "solar_system"
                    && current.LocationFlag == AnchoredInSpace)
                {
                    result[asset.ItemId] = (current.ItemId, "other");
                    break;
                }

                if (current.LocationType is "station" or "solar_system" or "other")
                {
                    result[asset.ItemId] = (current.LocationId, current.LocationType);
                    break;
                }
                if (current.LocationType == "item" && byId.TryGetValue(current.LocationId, out var parent))
                {
                    if (++depth > 12) { result[asset.ItemId] = (current.LocationId, "unknown"); break; }
                    current = parent;
                    continue;
                }
                // LocationId not in our asset list — external structure if > 1T, else unknown.
                var rootType = current.LocationId > 1_000_000_000_000L ? "other" : "unknown";
                result[asset.ItemId] = (current.LocationId, rootType);
                break;
            }
        }
        return result;
    }

    public async Task<PollingResult> FetchAssetsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAllPagesAsync<EsiAsset>(charId,
            $"characters/{charId}/assets/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var roots  = ComputeRootLocations(r.Data!);
        var places = await AssetLocations.LoadAsync(db, ct);

        // ⚠️ Delete and replace in ONE transaction. ExecuteDeleteAsync commits on its own, so
        // without this the character's assets are simply absent from the database between the
        // two statements — and anything reading in that window sees a hangar with nothing in it.
        // Measured: an order filled from stock was downgraded to "waiting on materials" by a
        // fulfilment pass that landed in the gap, and the store mailed the buyer about it.
        //
        // No extra lock time worth speaking of: the delete and the insert already ran back to
        // back, each taking the write lock in turn. This merges them rather than adding anything.
        // ⚠️ Held from before the transaction to its commit: see AssetActivity.HoldAsync.
        using var hold = await assetActivity.HoldAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiAssets
            .Where(a => a.OwnerId == charId && a.OwnerType == "character")
            .ExecuteDeleteAsync(ct);
        db.EsiAssets.AddRange(r.Data!.Select(a =>
        {
            var root  = roots[a.ItemId];
            var place = places.Resolve(root.RootId, root.RootType);
            return new CharacterAsset
            {
                ItemId           = a.ItemId,
                OwnerId          = charId,
                OwnerType        = "character",
                TypeId           = a.TypeId,
                LocationId       = a.LocationId,
                LocationType     = a.LocationType,
                LocationFlag     = a.LocationFlag,
                Quantity         = a.Quantity,
                IsSingleton      = a.IsSingleton,
                IsBlueprintCopy  = a.IsBlueprintCopy,
                RootLocationId   = root.RootId,
                RootLocationType = root.RootType,
                SolarSystemId    = place.SolarSystemId,
                RegionId         = place.RegionId,
            };
        }));
        await db.SaveChangesAsync(ct);

        // Kept as ESI gave it, with when its copy was current, and what has happened in the
        // game since written on top — in this transaction, so nothing reads the rows without.
        await assetActivity.TakePollAsync(db, charId, "character", r.LastModified ?? DateTimeOffset.UtcNow, ct);
        await tx.CommitAsync(ct);
        hold.Dispose();

        // ESI's assets endpoint omits the hull of the character's ACTIVE ship while they are in
        // space in it (a titan a character is logged off in) — though it still lists what is
        // INSIDE it, fittings and cargo, under the ship's item id; and a docked active ship is
        // listed whole, hull and contents. Pull the hull via the ship + location endpoints and
        // synthesize an asset for it so every asset-consuming tool counts it. Best-effort: never
        // fail the assets poll over it.
        //
        // ⚠️ Only with both location scopes, as the ship and location polls themselves: a sign-in
        // without them is answered 403 twice every assets poll, and each 403 spends ESI's error
        // limit, which every character and the whole app share.
        try
        {
            var who = await db.Characters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == charId, ct);
            if (who is not null
                && who.HasScope(EsiEndpoints.CharacterScopes["char.ship"])
                && who.HasScope(EsiEndpoints.CharacterScopes["char.location"]))
            {
                var shipR = await esi.ExecuteAuthAsync<EsiCharacterShip>(charId, $"characters/{charId}/ship/", ct);
                var locR  = await esi.ExecuteAuthAsync<EsiCharacterLocation>(charId, $"characters/{charId}/location/", ct);
                if (shipR.IsSuccess && shipR.Data is { } ship && ship.ShipItemId > 0
                    && locR.IsSuccess && locR.Data is { } loc)
                {
                    (long rootId, string rootType) =
                          loc.StructureId is long stru ? (stru,        "other")
                        : loc.StationId  is int  sta   ? ((long)sta,   "station")
                        :                                ((long)loc.SolarSystemId, "solar_system");

                    // Guard against the rare case ESI does list the active ship (avoid a PK clash).
                    if (!await db.EsiAssets.AnyAsync(a => a.ItemId == ship.ShipItemId, ct))
                    {
                        var place = places.Resolve(rootId, rootType);
                        db.EsiAssets.Add(new CharacterAsset
                        {
                            ItemId           = ship.ShipItemId,
                            OwnerId          = charId,
                            OwnerType        = "character",
                            TypeId           = ship.ShipTypeId,
                            LocationId       = rootId,
                            LocationType     = rootType,
                            LocationFlag     = "ActiveShip",
                            Quantity         = 1,
                            IsSingleton      = true,
                            IsBlueprintCopy  = false,
                            RootLocationId   = rootId,
                            RootLocationType = rootType,
                            SolarSystemId    = place.SolarSystemId,
                            RegionId         = place.RegionId,
                        });
                        await db.SaveChangesAsync(ct);
                        await AssetActivity.KeepRowAsync(db, charId, "character", ship.ShipItemId, ct);
                    }
                }
            }
        }
        catch { /* active ship is a bonus; never fail the assets poll over it */ }

        // A LocationId > 1T is a real player structure only if it doesn't appear as an
        // ItemId in this asset list. Office folders, CorpSAG divisions, ships, and
        // containers all have their own ItemId > 1T and will self-exclude here.
        var ownItemIds = new HashSet<long>(r.Data!
            .Where(a => a.ItemId > 1_000_000_000_000L)
            .Select(a => a.ItemId));
        var structureIds = r.Data!
            .Where(a => a.LocationId > 1_000_000_000_000L)
            .Select(a => a.LocationId)
            .Distinct()
            .Where(id => !ownItemIds.Contains(id))
            .ToList();
        await structures.ResolveNewAsync(charId, structureIds, db, ct);
        await AssetLocations.BackfillAsync(db, charId, "character", ct);

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpAssetsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiAsset>(
            corpId, $"corporations/{corpId}/assets/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var roots  = ComputeRootLocations(r.Data!);
        var places = await AssetLocations.LoadAsync(db, ct);

        // ⚠️ Delete and replace in ONE transaction, exactly as FetchAssetsAsync does for a
        // character — and for the same reason, which this side went without until it bit.
        // ExecuteDeleteAsync commits on its own, so between the two statements the corp owns
        // nothing at all as far as the database is concerned.
        //
        // Measured: every standing delivery project reported "project not active" at once.
        // A delivery project names an office_id, and the lookup from office to station is
        // built from these very rows (TypeId 27); a read landing in the gap found no offices,
        // so no delivery config resolved to a station and none of them matched. Nothing was
        // wrong with the projects — the app had briefly lost the ability to recognise them.
        // ⚠️ Held from before the transaction to its commit: see AssetActivity.HoldAsync.
        using var hold = await assetActivity.HoldAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiAssets
            .Where(a => a.OwnerId == corpId && a.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiAssets.AddRange(r.Data!.Select(a =>
        {
            var root  = roots[a.ItemId];
            var place = places.Resolve(root.RootId, root.RootType);
            return new CharacterAsset
            {
                ItemId           = a.ItemId,
                OwnerId          = corpId,
                OwnerType        = "corporation",
                TypeId           = a.TypeId,
                LocationId       = a.LocationId,
                LocationType     = a.LocationType,
                LocationFlag     = a.LocationFlag,
                Quantity         = a.Quantity,
                IsSingleton      = a.IsSingleton,
                IsBlueprintCopy  = a.IsBlueprintCopy,
                RootLocationId   = root.RootId,
                RootLocationType = root.RootType,
                SolarSystemId    = place.SolarSystemId,
                RegionId         = place.RegionId,
            };
        }));
        await db.SaveChangesAsync(ct);

        // Kept as ESI gave it, with when its copy was current, and what has happened in the
        // game since written on top — in this transaction, so nothing reads the rows without.
        await assetActivity.TakePollAsync(db, corpId, "corporation", r.LastModified ?? DateTimeOffset.UtcNow, ct);
        await tx.CommitAsync(ct);
        hold.Dispose();

        // The fuel in the corp's structures, for Corp Structures' burn rates. Every structure the
        // corp owns is read, so one whose bay has run dry loses its rows.
        var fuelBays = r.Data!.Where(a => a.LocationFlag == "StructureFuel").ToList();
        var owned    = await db.EsiCorpStructures.Where(s => s.CorporationId == corpId)
                           .Select(s => s.StructureId).ToListAsync(ct);
        await CorpFuelBays.RecordAsync(db, corpId,
            owned.Concat(fuelBays.Select(a => a.LocationId)).Distinct().ToList(),
            fuelBays.Select(a => (a.LocationId, a.TypeId, (long)a.Quantity)),
            DateTimeOffset.UtcNow, ct);

        // Corp offices (OfficeFolder, TypeId=27) and SAG divisions appear as items in the
        // asset list with their own ItemId > 1T. A LocationId > 1T is the actual structure
        // only if it doesn't appear as any ItemId — the chain walks itself:
        // item→CorpSAG→OfficeFolder→structure, and only the structure escapes the filter.
        var ownItemIds = new HashSet<long>(r.Data!
            .Where(a => a.ItemId > 1_000_000_000_000L)
            .Select(a => a.ItemId));
        var structureIds = r.Data!
            .Where(a => a.LocationId > 1_000_000_000_000L)
            .Select(a => a.LocationId)
            .Distinct()
            .Where(id => !ownItemIds.Contains(id))
            .ToList();
        if (structureIds.Count > 0)
        {
            var corp = await db.Corporations.FindAsync([(int)corpId], ct);
            if (corp?.AuthCharacterId > 0)
                await structures.ResolveNewAsync(corp.AuthCharacterId, structureIds, db, ct);
        }
        await AssetLocations.BackfillAsync(db, corpId, "corporation", ct);

        return PollingResult.From(r);
    }
}
