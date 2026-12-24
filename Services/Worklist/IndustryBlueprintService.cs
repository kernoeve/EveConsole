using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services.Worklist;

/// <summary>
/// One blueprint the worklist could actually install a job from.
///
/// <para><b>Runs</b> is the licensed runs left on a copy; originals are unlimited and carry
/// <see cref="int.MaxValue"/> so callers can cap without branching on the kind first.</para>
/// </summary>
public sealed record BlueprintStock
{
    public required long   ItemId       { get; init; }
    public required int    TypeId       { get; init; }
    public required bool   IsOriginal   { get; init; }
    public required int    Runs         { get; init; }
    public required int    Me           { get; init; }
    public required int    Te           { get; init; }
    public required long   LocationId   { get; init; }
    public required string OwnerType    { get; init; }
    public required long   OwnerId      { get; init; }

    /// <summary>
    /// Installed in a live job, so unusable until it ends — but still owned. Kept rather than
    /// dropped because the two are different answers: a busy print comes back, and telling
    /// someone to buy one they already have would be wrong.
    /// </summary>
    public required bool   LockedInJob  { get; init; }

    /// <summary>When the job it is locked in ends — past for one finished but not yet collected;
    /// null when it is not in a job.</summary>
    public DateTimeOffset? BusyUntil { get; init; }

    /// <summary>Runs on a copy that invention will take (<see cref="InventionService.SourceRunsTaken"/>),
    /// and a build may not. <see cref="Runs"/> stays what the copy says in the game.</summary>
    public int ForInvention { get; init; }

    /// <summary>Runs a build may use.</summary>
    public int RunsToBuild => Runs - ForInvention;

    public string Describe() => IsOriginal
        ? string.Format(WorklistText.PrintDescribeBpo, Me, Te)
        : string.Format(WorklistText.PrintDescribeBpc, Me, Te, Runs);
}

/// <summary>
/// Which blueprints are on hand, where, and which one a job should use.
///
/// <para>Job planning without this is planning against a blueprint that may not exist. A
/// shortfall is real, the materials may be sitting in the hangar, and the job still cannot be
/// installed because the print is in another structure or locked in a running job — which is
/// precisely the wasted trip the worklist is meant to prevent.</para>
///
/// <para><b>One blueprint, one job.</b> A print is locked for the duration of the job it is
/// installed in, original or copy. So the number of jobs that can run at once for an item is
/// bounded by how many prints are on hand, and splitting a long build into five shorter ones
/// needs five prints, not one. Copies additionally bound their own job: a 40-run copy cannot
/// carry a 100-run job.</para>
/// </summary>
public class IndustryBlueprintService(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>
    /// Blueprints in asset safety are recoverable, not usable — a job cannot be installed from
    /// one. Everything else, including copies sitting in a container inside a hangar, can be.
    ///
    /// <para>The flag alone is not enough: a print inside a container inside a wrap carries an
    /// ordinary hangar flag, so the container chain has to be checked too.</para>
    /// </summary>
    private const string AssetSafetyFlag = "AssetSafety";

    /// <summary>
    /// Every usable print of the given blueprint types, keyed by type id.
    ///
    /// <para>Prints held in a container report the container's item id as their location, so the
    /// chain is walked to the station or structure the container is ultimately in — the same root
    /// the assets table stores, so blueprints and materials are compared at the same place.
    /// Nearly every print is in a container, so without this the search finds almost none.</para>
    ///
    /// <para>Prints installed in a live job are marked rather than removed. Whether one is
    /// available and whether one is owned are different questions with different answers, and
    /// only the second decides whether to go buy one.</para>
    /// </summary>
    public async Task<Dictionary<int, List<BlueprintStock>>> LoadAsync(
        IReadOnlyCollection<int> blueprintTypeIds, CancellationToken ct = default)
    {
        if (blueprintTypeIds.Count == 0) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var wrapped = await AssetExclusions.UnusableItemIdsAsync(db, ct);

        // ⚠️ One item can be in two owners' snapshots at once — a ship's cargo, a container, a
        // print — when it changed hands, or the ship it sits in moved, between their polls. Keyed
        // by item, the second copy threw ("an item with the same key has already been added") and
        // took the industry, invention, purchase and inventory sections down with it. The owner
        // polled last has the item where it is now; that copy is the one kept.
        var clocks = await HaulLag.AssetClocksAsync(db, ct);

        var rows = (await db.EsiBlueprints.AsNoTracking()
                .Where(b => blueprintTypeIds.Contains(b.TypeId) && b.LocationFlag != AssetSafetyFlag)
                .Select(b => new
                {
                    b.ItemId, b.TypeId, b.Runs, b.MaterialEfficiency, b.TimeEfficiency,
                    b.LocationId, b.OwnerType, b.OwnerId,
                })
                .ToListAsync(ct))
            .Where(b => !wrapped.Excludes(b.ItemId, b.OwnerId) && !wrapped.Contains(b.LocationId))
            .GroupBy(b => b.ItemId)
            .Select(g => g.OrderByDescending(b => clocks.GetValueOrDefault(b.OwnerId)).First())
            .ToList();

        // Container item id → the station or structure it is ultimately in. Only the locations
        // actually referenced are looked up, which is a handful of rows rather than the assets
        // table; a blueprint whose location matches no asset is already sitting in a station.
        var locIds = rows.Select(r => r.LocationId).Distinct().ToList();
        //
        // ⚠️ Not the structure itself. A print straight in a character's hangar in a structure
        // has the structure as its location, and a corporation that owns the structure lists it
        // as an asset too — in space, rooted at its solar system. Taken as a container, every
        // such print read as lying in the solar system and matched no facility: an alt outside
        // the corporation with six free formulas at the refinery was told every character who
        // could run them was busy. Nothing that holds prints sits in space but the structure.
        var containerRoots = (await db.EsiAssets.AsNoTracking()
                .Where(a => locIds.Contains(a.ItemId) && a.LocationType != "solar_system")
                .Select(a => new { a.ItemId, a.RootLocationId, a.OwnerId })
                .ToListAsync(ct))
            .GroupBy(a => a.ItemId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => clocks.GetValueOrDefault(a.OwnerId)).First().RootLocationId);

        // Prints locked in a job right now. The same live statuses used for slot counting:
        // "ready" holds its print as firmly as "active" does, since the job has not been
        // collected and the blueprint is still in it.
        // With when each job ends, so a planned job waiting on a busy print can tell whether it
        // frees soon. ⚠️ Read out and compared in memory: DateTimeOffset does not translate on SQLite.
        var locked = (await db.EsiIndustryJobs.AsNoTracking()
                .Where(j => j.Status == "active" || j.Status == "paused" || j.Status == "ready")
                .Select(j => new { j.BlueprintId, j.EndDate })
                .ToListAsync(ct))
            .GroupBy(j => j.BlueprintId)
            .ToDictionary(g => g.Key, g => g.Max(j => j.EndDate));

        // Runs a delivered job has taken off a copy the snapshot has not caught up with: a copy
        // spent to nothing is gone, though its row is still here. See DeliveryLag.
        var spent = await DeliveryLag.SpentCopyRunsAsync(db, ct);

        var prints = rows
            .Select(r => new BlueprintStock
            {
                ItemId      = r.ItemId,
                TypeId      = r.TypeId,
                IsOriginal  = r.Runs < 0,
                Runs        = r.Runs < 0 ? int.MaxValue : r.Runs - spent.GetValueOrDefault(r.ItemId),
                Me          = r.MaterialEfficiency,
                Te          = r.TimeEfficiency,
                LocationId  = containerRoots.GetValueOrDefault(r.LocationId, r.LocationId),
                OwnerType   = r.OwnerType,
                OwnerId     = r.OwnerId,
                LockedInJob = locked.ContainsKey(r.ItemId),
                BusyUntil   = locked.TryGetValue(r.ItemId, out var until) ? until : null,
            })
            .Where(b => b.Runs > 0)   // a spent copy is a row that has not caught up yet
            .ToList();

        // Copies delivered since the owner's blueprint poll: in a hangar at the facility the job
        // ran in, and in no blueprint row yet. Without them a copy job's output is invisible for
        // up to an hour, the copies read as still wanted, and the copying is planned again. Given
        // ids no real print can carry, one per copy, so a split hands them out a job each like
        // any other copy. See DeliveryLag.
        foreach (var p in await DeliveryLag.PrintsAsync(db, ct, blueprintTypeIds))
            for (var i = 0; i < p.Copies; i++)
                prints.Add(new BlueprintStock
                {
                    ItemId      = -((long)p.JobId * 100_000 + i),
                    TypeId      = p.TypeId,
                    IsOriginal  = false,
                    Runs        = p.RunsEach,
                    Me          = p.Me,
                    Te          = p.Te,
                    LocationId  = p.Site,
                    OwnerType   = p.OwnerType,
                    OwnerId     = p.OwnerId,
                    LockedInJob = false,
                });

        return prints
            .GroupBy(b => b.TypeId)
            .ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>
    /// Whether a print of this type exists at all within reach, wherever it is and whatever it is
    /// doing — the question that decides between "move one" and "go buy one".
    ///
    /// <para>A print busy in a job counts, because it will come back. Originals always survive
    /// their job; a copy survives if it has runs left on it. Scope is applied because a print in
    /// another region is not one that will be installed here this week.</para>
    /// </summary>
    /// <summary>
    /// Every print in reach, whatever its type, for building an efficiency map across a whole
    /// production tree.
    /// </summary>
    // Once per build; read-only for every caller.
    public Task<List<BlueprintStock>> LoadAllAsync(CancellationToken ct = default)
        => BuildCache.GetOrAddAsync("IndustryBlueprints.All", () => LoadAllUncachedAsync(ct));

    private async Task<List<BlueprintStock>> LoadAllUncachedAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ids = await db.EsiBlueprints.AsNoTracking().Select(b => b.TypeId).Distinct().ToListAsync(ct);
        // A type whose only copies were delivered since the blueprint poll has no row yet.
        ids = ids.Concat((await DeliveryLag.PrintsAsync(db, ct)).Select(p => p.TypeId)).Distinct().ToList();
        return (await LoadAsync(ids, ct)).SelectMany(kv => kv.Value).ToList();
    }

    /// <summary>
    /// The efficiency each product would actually be built at, from the best print on hand.
    ///
    /// <para>Keyed by product rather than blueprint, because that is what a plan asks about. The
    /// best print is the one the job generator would reach for — an original before a copy, then
    /// the highest ME — so the materials a purchase is sized against are the materials the job
    /// will really consume.</para>
    ///
    /// <para>Products with no print owned are absent, and the caller falls back to the shared
    /// default. Guessing an efficiency for a blueprint that has to be bought would be inventing
    /// a number about an object that does not exist yet — but a print that <i>is</i> owned settles
    /// the question, and its real efficiency beats the default even when the default is kinder.
    /// Two ME8 Avatar copies mean the plan is costed at ME8, not at the ME9 a titan is assumed
    /// to reach.</para>
    /// </summary>
    public static Dictionary<int, int> BestMeByProduct(
        IReadOnlyList<BlueprintStock> all,
        IReadOnlyDictionary<int, SdeBlueprintProduct> blueprintByProduct,
        PrintOwnership owned)
    {
        var usable = all
            .Where(owned.Owns)
            .GroupBy(b => b.TypeId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(b => b.IsOriginal).ThenByDescending(b => b.Me)
                      .ThenByDescending(b => b.Te).ThenBy(b => b.ItemId).First());

        var byProduct = new Dictionary<int, int>();
        foreach (var (productTypeId, bp) in blueprintByProduct)
            if (usable.TryGetValue(bp.TypeId, out var best))
                byProduct[productTypeId] = best.Me;

        return byProduct;
    }

    /// <summary>
    /// Blueprint types held according to the <b>assets</b> table rather than the blueprints table.
    ///
    /// <para>⚠️ Answers "is one owned at all" and nothing else. An asset row carries no runs, ME or
    /// TE, which is why every other method here reads EsiBlueprints — those figures decide what a
    /// job costs and how long it runs. This is only good enough to stop the tool insisting a print
    /// be bought when one is sitting in a hangar.</para>
    ///
    /// <para>Needed because the two tables disagree. Measured here: EsiBlueprints holds 5,518 rows
    /// for this corporation and not one of them at the staging structure, while EsiAssets lists Avatar, Zirnitra,
    /// Moros Navy Issue and more at that very structure. Reading only the blueprints table turned
    /// that silence into "you own none", and produced a standing instruction to re-buy two Avatar
    /// copies already owned.</para>
    /// </summary>
    public async Task<Dictionary<int, int>> OwnedInAssetsAsync(
        IReadOnlyCollection<int> blueprintTypeIds, PrintOwnership owned, CancellationToken ct = default)
    {
        if (blueprintTypeIds.Count == 0) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ids = blueprintTypeIds.ToList();

        var rows = await db.EsiAssets.AsNoTracking()
            .Where(a => ids.Contains(a.TypeId))
            .Select(a => new { a.TypeId, a.OwnerType, a.OwnerId, a.Quantity, a.IsSingleton })
            .ToListAsync(ct);

        // The same ownership rule the blueprints table goes through, so the two cannot disagree
        // about whose hangar counts.
        return rows
            .Where(a => a.OwnerType == "corporation"
                ? owned.Corps is null || owned.Corps.Contains(a.OwnerId)
                : owned.CharacterIds.Contains(a.OwnerId))
            .GroupBy(a => a.TypeId)
            // Each row is one print: a copy is singleton and stacks of originals do not occur in
            // practice, so the row count is the print count. Quantity is deliberately not summed —
            // it reads 1 per row here, and trusting it would silently double a mis-stacked row.
            .ToDictionary(g => g.Key, g => g.Count());
    }

    /// <summary>
    /// The prints of one type that a given character can install a job from at a given site, in
    /// the order they should be used.
    ///
    /// <para>Originals first, as asked: a copy is consumed by use and an original is not, so
    /// spending a copy while an original sits idle throws away a limited resource for nothing.
    /// Within each kind the best material efficiency comes first, because ME decides what the
    /// job costs and the difference compounds over a long run.</para>
    ///
    /// <para>Ties break on item id so the order is total. Assignments are regenerated on every
    /// refresh, and a list that reshuffled when nothing changed would be unreadable.</para>
    ///
    /// <para>Takes every candidate character's reach rather than one character's, because the
    /// order has to be fixed before jobs are handed out — a print usable by any of them is a
    /// print the work can be planned around, and which of them installs it is settled later,
    /// per job, by <see cref="WorklistIndyCharReach.CanUse"/>.</para>
    /// </summary>
    public static List<BlueprintStock> UsableAt(
        IReadOnlyList<BlueprintStock> all, long siteId,
        IReadOnlyList<WorklistIndyCharReach> reaches) =>
        all
            .Where(b => !b.LockedInJob && b.RunsToBuild > 0 && b.LocationId == siteId && reaches.Any(r => r.CanUse(b)))
            .OrderByDescending(b => b.IsOriginal)
            .ThenByDescending(b => b.Me)
            .ThenByDescending(b => b.Te)
            .ThenBy(b => b.ItemId)
            .ToList();
}

/// <summary>
/// Whose hangars a character's jobs may draw from. The same rule that governs materials governs
/// prints — a blueprint in a corp hangar is only usable by an alt whose corp assets count.
/// </summary>
/// <param name="Corps">Corporations whose hangars may be drawn on at all, or null for any. Which
/// corporations those are is a property of the account, not of whoever happens to be configured
/// to run jobs — someone else's stock is someone else's whoever is asked to build with it.</param>
public readonly record struct WorklistIndyCharReach(
    long CharacterId, long CorporationId, HashSet<long>? Corps)
{
    /// <summary>
    /// Whether this character could install a job from this print: their own hangar, or a hangar
    /// of the corporation they are actually in.
    ///
    /// <para>Read off who the character is rather than from a setting. Whether a print is the
    /// player's is settled by <see cref="PrintOwnership"/>; all that is left here is the physical
    /// question, and a pilot cannot pull a blueprint out of another character's hangar however
    /// the tool is configured.</para>
    /// </summary>
    public bool CanUse(BlueprintStock b) => b.OwnerType == "corporation"
        ? b.OwnerId == CorporationId && (Corps is null || Corps.Contains(b.OwnerId))
        : b.OwnerId == CharacterId;

    public static WorklistIndyCharReach Of(IndustryCandidate c, HashSet<long>? corps) =>
        new(c.Config.CharacterId, c.CorporationId, corps);
}

/// <summary>
/// Everything the player owns a print through — every authorised character, plus the corporations
/// whose hangars count as theirs.
///
/// <para>Distinct from <see cref="WorklistIndyCharReach"/>, which is about who can <i>run a job</i>
/// from a print. Ownership is a broader question and has to be, or a copy bought by the trading
/// alt reads as no copy at all and the tool tells you to buy another. Two ME8 Avatar copies sat
/// in one character's Jita hangar did exactly that.</para>
/// </summary>
/// <param name="CharacterIds">Every character authorised in the app, not only the ones set up to
/// run industry. A print in an unconfigured alt's hangar is still the player's.</param>
/// <param name="Corps">Corporations whose hangars may be counted, or null for any. Follows the
/// same personal-corp rule as materials: an alliance corp the main merely belongs to owns its own
/// blueprints, not the player's.</param>
public sealed record PrintOwnership(HashSet<long> CharacterIds, HashSet<long>? Corps)
{
    public bool Owns(BlueprintStock b) => b.OwnerType == "corporation"
        ? Corps is null || Corps.Contains(b.OwnerId)
        : CharacterIds.Contains(b.OwnerId);
}
