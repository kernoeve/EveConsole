using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

// Per-type computed values for a posting: quantities (assets / industry jobs / order
// tracker) plus the three reference prices and the configured sale price.
public record SalePostingCalc(
    string  Name,
    long    InStock,
    long    InBuild,
    long    Reserved,
    double? BuildCost,
    double? MarketValue,
    double? ContractValue,
    double? SalePrice,
    DateTimeOffset? EarliestJobEnd);

// Backs the Sale Posting tool. Persistence + computation for postings → sections → items.
// Reuses InvLevelService for the (non-trivial) location-scope → assets/industry-jobs
// aggregation, type metadata, and the type/location search pickers, so the two tools stay
// consistent. Reserved comes from the Order Tracker; contract value from ContractPricing;
// the "Specific Market" basis is priced off a region's 30-day average via MarketHistoryService.
public class SalePostingService(
    IDbContextFactory<AppDbContext> dbFactory,
    InvLevelService                 inv)
{
    // ── Posting CRUD ──────────────────────────────────────────────────────────

    public async Task<List<SalePosting>> LoadPostingsAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.SalePostings.OrderBy(p => p.Name).ToListAsync(ct);
    }

    public async Task<SalePosting> AddPostingAsync(PostingDialogResult r, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var p = new SalePosting
        {
            Name             = r.Name,
            Scope            = r.Scope,
            LocationId       = r.LocationId,
            LocationName     = r.LocationName,
            PricingBasis      = r.PricingBasis,
            PricePercent      = r.PricePercent,
            MarketStationId   = r.MarketStationId,
            MarketStationName = r.MarketStationName,
            MarketPriceType   = r.MarketPriceType,
            ShowInStock       = r.ShowInStock,
            ShowInBuild       = r.ShowInBuild,
            ShowReserved      = r.ShowReserved,
            IncludeCompletionDate = r.IncludeCompletionDate,
            OnlyPackaged      = r.OnlyPackaged,
            ColorByState      = r.ColorByState,
            ColorInStock      = r.ColorInStock,
            ColorInBuild      = r.ColorInBuild,
            ColorNone         = r.ColorNone,
            ShowNeed          = r.ShowNeed,
        };
        db.SalePostings.Add(p);
        await db.SaveChangesAsync(ct);
        DataChanges.Announce(DataArea.SalePostings);
        return p;
    }

    public async Task UpdatePostingAsync(int postingId, PostingDialogResult r, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var p = await db.SalePostings.FindAsync([postingId], ct);
        if (p is null) return;
        p.Name             = r.Name;
        p.Scope            = r.Scope;
        p.LocationId       = r.LocationId;
        p.LocationName     = r.LocationName;
        p.PricingBasis      = r.PricingBasis;
        p.PricePercent      = r.PricePercent;
        p.MarketStationId   = r.MarketStationId;
        p.MarketStationName = r.MarketStationName;
        p.MarketPriceType   = r.MarketPriceType;
        p.ShowInStock       = r.ShowInStock;
        p.ShowInBuild       = r.ShowInBuild;
        p.ShowReserved      = r.ShowReserved;
        p.IncludeCompletionDate = r.IncludeCompletionDate;
        p.OnlyPackaged      = r.OnlyPackaged;
        p.ColorByState      = r.ColorByState;
        p.ColorInStock      = r.ColorInStock;
        p.ColorInBuild      = r.ColorInBuild;
        p.ColorNone         = r.ColorNone;
        p.ShowNeed          = r.ShowNeed;
        await db.SaveChangesAsync(ct);
        DataChanges.Announce(DataArea.SalePostings);   // its name may have changed
    }

    public async Task DeletePostingAsync(int postingId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var sectionIds = await db.SalePostingSections
            .Where(s => s.PostingId == postingId).Select(s => s.Id).ToListAsync(ct);
        await db.SalePostingItems.Where(i => sectionIds.Contains(i.SectionId)).ExecuteDeleteAsync(ct);
        await db.SalePostingSections.Where(s => s.PostingId == postingId).ExecuteDeleteAsync(ct);
        await db.SalePostingPosts.Where(p => p.PostingId == postingId).ExecuteDeleteAsync(ct);
        await db.SalePostingLocations.Where(l => l.PostingId == postingId).ExecuteDeleteAsync(ct);
        await db.SalePostings.Where(p => p.Id == postingId).ExecuteDeleteAsync(ct);
        DataChanges.Announce(DataArea.SalePostings);
    }

    // ── Post blocks (the Summary/Detail/Static blocks a posting renders as) ──────

    public async Task<List<SalePostingPost>> LoadPostsAsync(int postingId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.SalePostingPosts.Where(p => p.PostingId == postingId)
            .OrderBy(p => p.Ordinal).ToListAsync(ct);
    }

    // Replace a posting's post blocks wholesale (handles add/edit/delete/reorder in one shot).
    // Ordinal is the list index; the first block is the parent.
    public async Task ReplacePostsAsync(int postingId, IReadOnlyList<PostBlockDraft> posts, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.SalePostingPosts.Where(p => p.PostingId == postingId).ExecuteDeleteAsync(ct);
        for (int i = 0; i < posts.Count; i++)
        {
            var d = posts[i];
            bool isStatic = d.PostType == "Static";
            db.SalePostingPosts.Add(new SalePostingPost
            {
                PostingId     = postingId,
                Ordinal       = i,
                PostType      = d.PostType,
                Name          = d.Name,
                StaticContent = isStatic ? d.StaticContent : null,
                Header        = isStatic ? "" : d.Header,
                Footer        = isStatic ? "" : d.Footer,
                // HeaderColor survives on a Static block — there it colours the content.
                HeaderColor   = d.HeaderColor,
                FooterColor   = isStatic ? "" : d.FooterColor,
            });
        }
        await db.SaveChangesAsync(ct);
    }

    // ── Section CRUD ──────────────────────────────────────────────────────────

    public async Task<List<SalePostingSection>> LoadSectionsAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.SalePostingSections.OrderBy(s => s.Name).ToListAsync(ct);
    }

    public async Task<SalePostingSection> AddSectionAsync(int postingId, SectionDialogResult r, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var s = new SalePostingSection { PostingId = postingId };
        ApplySection(s, r);
        db.SalePostingSections.Add(s);
        await db.SaveChangesAsync(ct);
        return s;
    }

    public async Task UpdateSectionAsync(int sectionId, SectionDialogResult r, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var s = await db.SalePostingSections.FindAsync([sectionId], ct);
        if (s is null) return;
        ApplySection(s, r);
        await db.SaveChangesAsync(ct);
    }

    private static void ApplySection(SalePostingSection s, SectionDialogResult r)
    {
        s.Name              = r.Name;
        s.Prefix            = r.Prefix;
        s.HeaderColor       = r.HeaderColor;
        s.RowColor          = r.RowColor;
        s.OverrideScope     = r.OverrideScope;
        s.Scope             = r.Scope;
        s.LocationId        = r.LocationId;
        s.LocationName      = r.LocationName;
        s.OverridePricing   = r.OverridePricing;
        s.PricingBasis      = r.PricingBasis;
        s.PricePercent      = r.PricePercent;
        s.MarketStationId   = r.MarketStationId;
        s.MarketStationName = r.MarketStationName;
        s.MarketPriceType   = r.MarketPriceType;
        s.OverrideOnlyPackaged = r.OverrideOnlyPackaged;
        s.OnlyPackaged      = r.OnlyPackaged;
    }

    // ── Places a posting lists whatever is found in ───────────────────────────

    public async Task<List<SalePostingLocation>> LoadLocationsAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.SalePostingLocations.AsNoTracking().OrderBy(l => l.PostingId).ThenBy(l => l.Ordinal).ThenBy(l => l.Id).ToListAsync(ct);
    }

    /// <summary>A posting's places, written as given and in that order.</summary>
    /// <summary>Where our things are, to pick a posting's places from.</summary>
    public async Task<List<PostingLocations.Node>> PlacesTreeAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await PostingLocations.TreeAsync(db, ct).ConfigureAwait(false);
    }

    public async Task ReplaceLocationsAsync(int postingId, IReadOnlyList<SalePostingLocation> places, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SalePostingLocations.Where(l => l.PostingId == postingId).ExecuteDeleteAsync(ct);
        for (var i = 0; i < places.Count; i++)
        {
            var p = places[i];
            db.SalePostingLocations.Add(new SalePostingLocation
            {
                PostingId = postingId, Ordinal = i, StationId = p.StationId, OwnerType = p.OwnerType,
                OwnerId = p.OwnerId, Flag = p.Flag, ContainerId = p.ContainerId, Path = p.Path, Title = p.Title.Trim(),
            });
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task UpdateLocationTitleAsync(int locationId, string title, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.SalePostingLocations.Where(l => l.Id == locationId)
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.Title, title.Trim()), ct);
    }

    /// <summary>A place's section heading: its own title, or the last step of the way to it.</summary>
    public static string LocationTitle(SalePostingLocation l) =>
        l.Title.Length > 0 ? l.Title : l.Path.Split(" › ").LastOrDefault()?.Trim() ?? "";

    public async Task DeleteSectionAsync(int sectionId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.SalePostingItems.Where(i => i.SectionId == sectionId).ExecuteDeleteAsync(ct);
        await db.SalePostingSections.Where(s => s.Id == sectionId).ExecuteDeleteAsync(ct);
    }

    // ── Item CRUD ─────────────────────────────────────────────────────────────

    public async Task<List<SalePostingItem>> LoadItemsAsync(int sectionId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.SalePostingItems.Where(i => i.SectionId == sectionId).ToListAsync(ct);
    }

    /// <summary>Every posting's items with their names, in one read: a read for each section was one round trip each.</summary>
    public async Task<ILookup<int, (SalePostingItem Item, string Name)>> LoadAllItemsAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var items = await db.SalePostingItems.ToListAsync(ct);
        var ids   = items.Select(i => i.TypeId).Distinct().ToList();
        var names = await db.SdeTypes.AsNoTracking().Where(t => ids.Contains(t.TypeId)).Select(t => new { t.TypeId, t.Name }).ToDictionaryAsync(t => t.TypeId, t => t.Name, ct);
        return items.ToLookup(i => i.SectionId, i => (i, SdeNames.Type(i.TypeId, names.GetValueOrDefault(i.TypeId) ?? string.Format(WorklistText.TypeWithId, i.TypeId))));
    }

    public async Task<SalePostingItem?> AddItemAsync(int sectionId, int typeId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        if (await db.SalePostingItems.AnyAsync(i => i.SectionId == sectionId && i.TypeId == typeId, ct))
            return null;
        var item = new SalePostingItem { SectionId = sectionId, TypeId = typeId };
        db.SalePostingItems.Add(item);
        await db.SaveChangesAsync(ct);
        return item;
    }

    public async Task DeleteItemAsync(int itemId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.SalePostingItems.Where(i => i.Id == itemId).ExecuteDeleteAsync(ct);
    }

    public async Task UpdateItemNameOverrideAsync(int itemId, string? value, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.SalePostingItems.Where(i => i.Id == itemId)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.NameOverride, value), ct);
    }

    public async Task UpdateItemColorAsync(int itemId, string? value, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var item = await db.SalePostingItems.FirstOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null) return;
        item.Color = value ?? "";
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateItemNamePrefixAsync(int itemId, string? value, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.SalePostingItems.Where(i => i.Id == itemId)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.NamePrefix, value), ct);
    }

    public async Task UpdateItemInStockOverrideAsync(int itemId, int? value, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.SalePostingItems.Where(i => i.Id == itemId)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.InStockOverride, value), ct);
    }

    public async Task UpdateItemInBuildOverrideAsync(int itemId, int? value, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.SalePostingItems.Where(i => i.Id == itemId)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.InBuildOverride, value), ct);
    }

    public async Task UpdateItemReservedOverrideAsync(int itemId, int? value, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        await db.SalePostingItems.Where(i => i.Id == itemId)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.ReservedOverride, value), ct);
    }

    // ── Search (reuse InvLevelService) ────────────────────────────────────────

    public Task<IReadOnlyList<InvTypeResult>> SearchTypesAsync(string text, CancellationToken ct = default)
        => inv.SearchTypesAsync(text, ct);

    public Task<IReadOnlyList<LocationOption>> SearchLocationsAsync(string scope, string text, CancellationToken ct = default)
        => inv.SearchLocationsAsync(scope, text, ct);

    // Stations the app has current order data for (from polled Market configs) — the same set
    // the Trade Opportunities from/to dropdowns offer. This is what "Specific Market" picks from.
    public async Task<List<StationOption>> GetMarketStationsAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var locIds = await db.MarketRawOrders.Select(o => o.LocationId).Distinct().ToListAsync(ct);
        if (locIds.Count == 0) return [];

        var stationInts = locIds.Where(id => id <= int.MaxValue).Select(id => (int)id).ToList();
        var stationNames = await db.SdeStations.Where(s => stationInts.Contains(s.StationId))
            .ToDictionaryAsync(s => (long)s.StationId, s => s.Name, ct);
        var structNames = await db.EsiStructureNames.Where(s => locIds.Contains(s.StructureId))
            .ToDictionaryAsync(s => s.StructureId, s => s.Name, ct);

        return locIds
            .Select(id => new StationOption(id,
                stationNames.GetValueOrDefault(id) ?? structNames.GetValueOrDefault(id) ?? string.Format(SalesText.UnknownWithId, id)))
            .OrderBy(s => s.Name)
            .ToList();
    }

    // ── Computation ───────────────────────────────────────────────────────────

    // Compute quantities + prices for a posting's items. In Stock (assets) and In Build
    // (industry jobs) reuse InvLevelService's scope aggregation; Reserved sums pending
    // Order Tracker units; contract value uses ContractPricing.EffectivePrice; sale price
    // applies the posting's basis × percent (region 30-day average for the Market basis).
    /// <summary>
    /// A section's effective settings: its own overrides where set, otherwise the posting's.
    ///
    /// <para>⚠️ The one place this is decided. The tool and the headless render both price
    /// through it, so a section that overrides its scope or its basis cannot come out one way on
    /// screen and another way in a mail.</para>
    /// </summary>
    public static SalePosting EffectiveFor(SalePosting p, SalePostingSection s) => new()
    {
        Scope                 = s.OverrideScope   ? s.Scope             : p.Scope,
        LocationId            = s.OverrideScope   ? s.LocationId        : p.LocationId,
        LocationName          = s.OverrideScope   ? s.LocationName      : p.LocationName,
        PricingBasis          = s.OverridePricing ? s.PricingBasis      : p.PricingBasis,
        PricePercent          = s.OverridePricing ? s.PricePercent      : p.PricePercent,
        MarketStationId       = s.OverridePricing ? s.MarketStationId   : p.MarketStationId,
        MarketStationName     = s.OverridePricing ? s.MarketStationName : p.MarketStationName,
        MarketPriceType       = s.OverridePricing ? s.MarketPriceType   : p.MarketPriceType,
        OnlyPackaged          = s.OverrideOnlyPackaged ? s.OnlyPackaged  : p.OnlyPackaged,
        IncludeCompletionDate = p.IncludeCompletionDate,
    };

    // ── Export / import ───────────────────────────────────────────────────────
    //
    // A posting is a lot of setup — sections with their own scope and pricing overrides, every
    // item with its name tweaks, and the post blocks with their header and footer text. Building
    // a second one that differs in a few places means rebuilding all of it by hand, which is why
    // this exists: export the one that works, import it, change what differs.
    //
    // ⚠️ Everything in the file is an EVE id or a plain setting — type ids, station ids, region
    // ids. Nothing carries a row id from this database, so a file is portable between installs
    // and can be shared. Nesting and ordinals carry the structure instead.

    public sealed record PostingItemExportDto(
        int TypeId, string? NameOverride, string? NamePrefix,
        int? InStockOverride, int? InBuildOverride, int? ReservedOverride,
        string? Color = null);

    public sealed record PostingSectionExportDto(
        string Name, string Prefix,
        bool OverrideScope, string Scope, long? LocationId, string LocationName,
        bool OverridePricing, string PricingBasis, double PricePercent,
        long? MarketStationId, string MarketStationName, string MarketPriceType,
        bool OverrideOnlyPackaged, bool OnlyPackaged,
        List<PostingItemExportDto> Items,
        string? Color = null,          // ⚠️ the old single colour; kept so older files still load
        string? HeaderColor = null,
        string? RowColor = null);

    public sealed record PostingPostExportDto(
        int Ordinal, string PostType, string Name,
        string? StaticContent, string Header, string Footer,
        string? HeaderColor = null, string? FooterColor = null);

    public sealed record PostingExportDto(
        string Name, string Scope, long? LocationId, string LocationName,
        string PricingBasis, double PricePercent,
        long? MarketStationId, string MarketStationName, string MarketPriceType,
        bool ShowInStock, bool ShowInBuild, bool ShowReserved,
        bool IncludeCompletionDate, bool OnlyPackaged,
        List<PostingSectionExportDto> Sections,
        List<PostingPostExportDto> Posts,
        // ⚠️ Defaulted, so a file written before colour existed still imports. Every field added
        // here from now on has to be, or an older export becomes unreadable the day it is needed.
        bool ColorByState = false,
        string ColorInStock = "#4a9a5a",
        string ColorInBuild = "#c8a84b",
        string ColorNone    = "#888899",
        // The places it lists whatever is found in. Ids of stations, owners and containers: the
        // file carries them to another database of the same pilots, where they mean the same.
        List<PostingPlaceExportDto>? Places = null,
        bool ShowNeed = true);

    public sealed record PostingPlaceExportDto(
        long StationId, string OwnerType, long OwnerId, string Flag, long ContainerId, string Path, string Title);

    private static readonly JsonSerializerOptions ExportJson = new() { WriteIndented = true };

    /// <summary>Writes one posting, whole, as JSON.</summary>
    public async Task ExportPostingAsync(int postingId, Stream stream, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();

        var p = await db.SalePostings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == postingId, ct);
        if (p is null) return;

        var sections = await db.SalePostingSections.AsNoTracking()
            .Where(s => s.PostingId == postingId).OrderBy(s => s.Name).ToListAsync(ct);
        var sectionIds = sections.Select(s => s.Id).ToList();

        var items = await db.SalePostingItems.AsNoTracking()
            .Where(i => sectionIds.Contains(i.SectionId)).ToListAsync(ct);

        var posts = await db.SalePostingPosts.AsNoTracking()
            .Where(x => x.PostingId == postingId).OrderBy(x => x.Ordinal).ToListAsync(ct);

        var places = await db.SalePostingLocations.AsNoTracking()
            .Where(l => l.PostingId == postingId).OrderBy(l => l.Ordinal).ThenBy(l => l.Id).ToListAsync(ct);

        var dto = new PostingExportDto(
            p.Name, p.Scope, p.LocationId, p.LocationName,
            p.PricingBasis, p.PricePercent,
            p.MarketStationId, p.MarketStationName, p.MarketPriceType,
            p.ShowInStock, p.ShowInBuild, p.ShowReserved,
            p.IncludeCompletionDate, p.OnlyPackaged,
            sections.Select(s => new PostingSectionExportDto(
                s.Name, s.Prefix,
                s.OverrideScope, s.Scope, s.LocationId, s.LocationName,
                s.OverridePricing, s.PricingBasis, s.PricePercent,
                s.MarketStationId, s.MarketStationName, s.MarketPriceType,
                s.OverrideOnlyPackaged, s.OnlyPackaged,
                items.Where(i => i.SectionId == s.Id)
                     .Select(i => new PostingItemExportDto(
                         i.TypeId, i.NameOverride, i.NamePrefix,
                         i.InStockOverride, i.InBuildOverride, i.ReservedOverride, i.Color))
                     .ToList(),
                null, s.HeaderColor, s.RowColor))
                .ToList(),
            posts.Select(x => new PostingPostExportDto(
                x.Ordinal, x.PostType, x.Name, x.StaticContent, x.Header, x.Footer,
                x.HeaderColor, x.FooterColor)).ToList(),
            p.ColorByState, p.ColorInStock, p.ColorInBuild, p.ColorNone,
            places.Count == 0 ? null : places.Select(l => new PostingPlaceExportDto(
                l.StationId, l.OwnerType, l.OwnerId, l.Flag, l.ContainerId, l.Path, l.Title)).ToList(),
            p.ShowNeed);

        await JsonSerializer.SerializeAsync(stream, dto, ExportJson, ct);
    }

    /// <summary>
    /// Reads a posting file and creates a new posting from it. Null if the file is not one of ours.
    ///
    /// <para>⚠️ Always a new posting, never an overwrite of one with the same name. Import is used
    /// to make a variant of something that already works, so silently replacing the original would
    /// destroy the very thing being copied. A clashing name is suffixed instead — visible, and
    /// renamed in one edit.</para>
    /// </summary>
    public async Task<SalePosting?> ImportPostingAsync(Stream stream, CancellationToken ct = default)
    {
        PostingExportDto? dto;
        try { dto = await JsonSerializer.DeserializeAsync<PostingExportDto>(stream, cancellationToken: ct); }
        catch { return null; }
        if (dto is null || string.IsNullOrWhiteSpace(dto.Name)) return null;

        await using var db = dbFactory.CreateDbContext();

        var name     = dto.Name.Trim();
        var existing = await db.SalePostings.AsNoTracking().Select(x => x.Name).ToListAsync(ct);
        if (existing.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            var n = 2;
            while (existing.Contains($"{name} ({n})", StringComparer.OrdinalIgnoreCase)) n++;
            name = $"{name} ({n})";
        }

        var posting = new SalePosting
        {
            Name                  = name,
            Scope                 = dto.Scope,
            LocationId            = dto.LocationId,
            LocationName          = dto.LocationName ?? "",
            PricingBasis          = dto.PricingBasis,
            PricePercent          = dto.PricePercent,
            MarketStationId       = dto.MarketStationId,
            MarketStationName     = dto.MarketStationName ?? "",
            MarketPriceType       = dto.MarketPriceType,
            ShowInStock           = dto.ShowInStock,
            ShowInBuild           = dto.ShowInBuild,
            ShowReserved          = dto.ShowReserved,
            IncludeCompletionDate = dto.IncludeCompletionDate,
            OnlyPackaged          = dto.OnlyPackaged,
            ColorByState          = dto.ColorByState,
            ColorInStock          = dto.ColorInStock,
            ColorInBuild          = dto.ColorInBuild,
            ColorNone             = dto.ColorNone,
            ShowNeed              = dto.ShowNeed,
        };
        db.SalePostings.Add(posting);
        await db.SaveChangesAsync(ct);

        // Sections in one write, then every item in one more — not a save per section. A posting
        // with a dozen sections would take the write lock a dozen times in a row, and anything
        // else saving during that stretch queues behind all of them.
        var dtoSections = dto.Sections ?? [];
        var sections = dtoSections.Select(s => new SalePostingSection
        {
            PostingId            = posting.Id,
            Name                 = s.Name,
            Prefix               = s.Prefix ?? "",
            OverrideScope        = s.OverrideScope,
            Scope                = s.Scope,
            LocationId           = s.LocationId,
            LocationName         = s.LocationName ?? "",
            OverridePricing      = s.OverridePricing,
            PricingBasis         = s.PricingBasis,
            PricePercent         = s.PricePercent,
            MarketStationId      = s.MarketStationId,
            MarketStationName    = s.MarketStationName ?? "",
            MarketPriceType      = s.MarketPriceType,
            OverrideOnlyPackaged = s.OverrideOnlyPackaged,
            OnlyPackaged         = s.OnlyPackaged,
            // An older file carries one colour, which was the heading's.
            HeaderColor          = s.HeaderColor ?? s.Color ?? "",
            RowColor             = s.RowColor ?? "",
        }).ToList();

        db.SalePostingSections.AddRange(sections);
        await db.SaveChangesAsync(ct);   // assigns the ids the items need

        var items = new List<SalePostingItem>();
        for (var i = 0; i < sections.Count; i++)
            foreach (var it in dtoSections[i].Items ?? [])
                items.Add(new SalePostingItem
                {
                    SectionId        = sections[i].Id,
                    TypeId           = it.TypeId,
                    NameOverride     = it.NameOverride,
                    NamePrefix       = it.NamePrefix,
                    InStockOverride  = it.InStockOverride,
                    InBuildOverride  = it.InBuildOverride,
                    ReservedOverride = it.ReservedOverride,
                    Color            = it.Color ?? "",
                });
        db.SalePostingItems.AddRange(items);

        var ordinal = 0;
        db.SalePostingLocations.AddRange((dto.Places ?? []).Select(l => new SalePostingLocation
        {
            PostingId = posting.Id, Ordinal = ordinal++, StationId = l.StationId, OwnerType = l.OwnerType ?? "",
            OwnerId = l.OwnerId, Flag = l.Flag ?? "", ContainerId = l.ContainerId, Path = l.Path ?? "", Title = l.Title ?? "",
        }));

        db.SalePostingPosts.AddRange((dto.Posts ?? []).Select(x => new SalePostingPost
        {
            PostingId     = posting.Id,
            Ordinal       = x.Ordinal,
            PostType      = x.PostType,
            Name          = x.Name,
            StaticContent = x.StaticContent,
            Header        = x.Header ?? "",
            Footer        = x.Footer ?? "",
            HeaderColor   = x.HeaderColor ?? "",
            FooterColor   = x.FooterColor ?? "",
        }));

        await db.SaveChangesAsync(ct);
        DataChanges.Announce(DataArea.SalePostings);
        return posting;
    }

    // ── Headless render ───────────────────────────────────────────────────────
    //
    // What the Sale Posting tab does when it draws itself, without the tab. Needed because a
    // mailed request for prices is answered by a background service, which has no view models
    // and no dispatcher — see SalePostingRenderer for why the rendering moved out of one.

    /// <summary>
    /// The posting as plain data, priced and counted, ready to render.
    ///
    /// <para>Sections and items are ordered exactly as the tool orders them — sections by name,
    /// items by type name — because a buyer comparing a mailed list against the one posted in
    /// chat should not have to wonder whether they are looking at the same thing.</para>
    /// </summary>
    /// <param name="language">The language the list is written in, an interface code ("de",
    /// "zh-Hans"): item names come in it, and items sort by them. Null or empty for the interface
    /// language — a store that speaks the app's own.</param>
    /// <param name="buying">A store's Buy listing: prices only. Stock, builds, reservations and
    /// completion dates are the seller's business, and colouring by them would say something
    /// about our shelf to someone offering to fill it.</param>
    /// <param name="onlyPlaces">Only the sections of the posting's places (see
    /// <see cref="SalePostingLocation"/>): the tool renders its listed sections from the rows on
    /// screen and asks for these, which no row holds.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068", Justification = "The token comes before optional parameters added after it; callers pass it by position, so moving it would change every call.")]
    internal async Task<PostingView?> BuildViewAsync(int postingId, CancellationToken ct = default, string? language = null,
                                                     bool buying = false, bool onlyPlaces = false)
    {
        await using var db = dbFactory.CreateDbContext();

        var posting = await db.SalePostings.FirstOrDefaultAsync(p => p.Id == postingId, ct);
        if (posting is null) return null;

        var sections = onlyPlaces ? [] : await db.SalePostingSections
            .Where(s => s.PostingId == postingId).OrderBy(s => s.Name).ToListAsync(ct);

        var built = new List<(SalePostingSection Section, List<PostingItemView> Rows)>();

        foreach (var section in sections)
        {
            var items = await db.SalePostingItems
                .Where(i => i.SectionId == section.Id).ToListAsync(ct);
            if (items.Count == 0)
            {
                built.Add((section, []));
                continue;
            }

            // Per section, because each resolves its own scope and pricing.
            var calc = await ComputeAsync(
                EffectiveFor(posting, section),
                items.Select(i => i.TypeId).Distinct().ToList(), ct);

            built.Add((section, items
                .Select(i =>
                {
                    calc.TryGetValue(i.TypeId, out var c);
                    return new PostingItemView(
                        i.TypeId,
                        c?.Name ?? string.Format(WorklistText.TypeWithId, i.TypeId),
                        i.NameOverride, i.NamePrefix, i.Color,
                        c?.InStock  ?? 0, c?.InBuild ?? 0, c?.Reserved ?? 0,
                        i.InStockOverride, i.InBuildOverride, i.ReservedOverride,
                        c?.SalePrice, c?.EarliestJobEnd);
                })
                .ToList()));
        }

        // ── Places: a section each, of whatever is there now ──
        // In stock is what the place holds — not the posting's scope, which a place narrows — and
        // nothing is in build for it: a job does not deliver into a container. The price is the
        // posting's rule, as for every listed item. An empty place lists nothing, heading and all.
        var places = await db.SalePostingLocations.AsNoTracking()
            .Where(l => l.PostingId == postingId).OrderBy(l => l.Ordinal).ThenBy(l => l.Id).ToListAsync(ct);
        if (places.Count > 0)
        {
            var held  = await PostingLocations.ContentsAsync(db, places, posting.OnlyPackaged, ct);
            var found = held.Values.SelectMany(h => h.Keys).Distinct().ToList();
            var calc  = found.Count == 0 ? [] : await ComputeAsync(posting, found, ct);
            foreach (var place in places)
            {
                var here = held.GetValueOrDefault(place.Id);
                if (here is not { Count: > 0 }) continue;
                built.Add((new SalePostingSection { PostingId = postingId, Name = LocationTitle(place) },
                    here.Select(kv =>
                    {
                        calc.TryGetValue(kv.Key, out var c);
                        return new PostingItemView(
                            kv.Key, c?.Name ?? string.Format(WorklistText.TypeWithId, kv.Key),
                            null, null, null,
                            kv.Value, 0, c?.Reserved ?? 0,
                            null, null, null,
                            c?.SalePrice, null);
                    }).ToList()));
            }
        }

        // Every item's name in the list's language, in one read, and the items in that
        // language's order: the order a list posted in chat has, when it is in the same language.
        var names = await SdeNames.InLanguageAsync(db, language, SdeNameKind.Type,
            built.SelectMany(b => b.Rows).Select(r => (long)r.TypeId), ct);
        var order = StringComparer.Create(
            string.IsNullOrEmpty(language) ? CultureInfo.CurrentCulture : CultureInfo.GetCultureInfo(language), ignoreCase: true);

        var views = built
            .Select(b => new PostingSectionView(
                b.Section.Name, b.Section.Prefix, b.Section.HeaderColor, b.Section.RowColor,
                b.Rows.Select(r => names.TryGetValue(r.TypeId, out var shown) ? r with { ShownName = shown } : r)
                      .OrderBy(r => r.Shown, order)
                      .ToList()))
            .ToList();

        return buying
            ? new PostingView(false, false, false, false,
                              false, posting.ColorInStock, posting.ColorInBuild, posting.ColorNone, views,
                              ShowNeed: posting.ShowNeed)
            : new PostingView(
                posting.ShowInStock, posting.ShowInBuild, posting.ShowReserved,
                posting.IncludeCompletionDate,
                posting.ColorByState, posting.ColorInStock, posting.ColorInBuild, posting.ColorNone,
                views);
    }

    /// <summary>
    /// Every post block of a posting, rendered in one output format.
    ///
    /// <para>Returns them in Ordinal order, the same sequence the tool previews and Slack posts
    /// in — block 0 is the parent and the rest are supporting detail.</para>
    /// </summary>
    /// <param name="blocked">For a list rendered for one reader: the items they may not order any
    /// more under the store's purchase limit, which the Detail block dims and says.</param>
    /// <param name="language">The language it is written in, as for <see cref="BuildViewAsync"/>.</param>
    /// <param name="buying">A store's Buy listing, as for <see cref="BuildViewAsync"/>.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068", Justification = "The token comes before optional parameters added after it; callers pass it by position, so moving it would change every call.")]
    internal async Task<List<RenderedPost>> RenderAsync(
        int postingId, string formatName, CancellationToken ct = default, IReadOnlySet<int>? blocked = null,
        string? language = null, bool buying = false,
        Func<IReadOnlyCollection<int>, Task<Dictionary<int, ItemNeed>>>? needs = null)
    {
        var view = await BuildViewAsync(postingId, ct, language, buying);
        if (view is null) return [];
        // A Buy listing that takes only what is still needed: each line says so.
        if (buying && needs is not null) view = view.WithNeeds(await needs([.. view.TypeIds]));

        var fmt   = OutputFormat.ByName(formatName);
        var posts = await LoadPostsAsync(postingId, ct);

        return posts.OrderBy(p => p.Ordinal)
            .Select(p => new RenderedPost(
                p.Name, p.PostType,
                fmt.Finalize(SalePostingRenderer.Render(view, fmt, p, blocked))))
            .ToList();
    }

    /// <summary>
    /// The figures for a posting's sections, by section id. Sections that count and price alike are
    /// worked out together: most only follow their posting, and one at a time each asked the same dozen questions.
    /// </summary>
    public async Task<Dictionary<int, Dictionary<int, SalePostingCalc>>> ComputeSectionsAsync(
        SalePosting posting, IReadOnlyList<(SalePostingSection Section, IReadOnlyList<int> TypeIds)> sections, CancellationToken ct = default)
    {
        Dictionary<int, Dictionary<int, SalePostingCalc>> found = [];
        var alike = sections.Where(s => s.TypeIds.Count > 0)
            .Select(s => (s.Section.Id, s.TypeIds, As: EffectiveFor(posting, s.Section)))
            .GroupBy(s => (s.As.Scope, s.As.LocationId, s.As.PricingBasis, s.As.PricePercent, s.As.MarketStationId, s.As.MarketPriceType, s.As.OnlyPackaged));
        foreach (var group in alike)
        {
            var calc = await ComputeAsync(group.First().As, [.. group.SelectMany(s => s.TypeIds).Distinct()], ct);
            foreach (var s in group) found[s.Id] = calc;
        }
        return found;
    }

    public async Task<Dictionary<int, SalePostingCalc>> ComputeAsync(
        SalePosting posting, IReadOnlyList<int> typeIds, CancellationToken ct = default)
    {
        var ids = typeIds.Distinct().ToList();
        if (ids.Count == 0) return [];

        // Assets (In Stock) + industry jobs (In Build), scoped like an InvLevel group.
        var scopeGroup = new InvLevelGroup
        {
            Scope                  = posting.Scope,
            LocationId             = posting.LocationId,
            IncludeAssets          = true,
            IncludeIndustryJobs    = true,
            IncludeMarketBuyOrders = false,
        };
        var avail    = await inv.LoadAvailableAsync(scopeGroup, ids, ct, packagedOnly: posting.OnlyPackaged);
        var meta     = await inv.GetTypeMetaAsync(ids, ct);
        var earliest = posting.IncludeCompletionDate
            ? await inv.LoadEarliestJobEndAsync(scopeGroup, ids, ct)
            : [];

        await using var db = dbFactory.CreateDbContext();

        // Reserved = pending Order Tracker units (global; no location/owner dimension).
        // ⚠️ Only those still to come from stock or a build. A unit delivered, or made out on a
        // contract, has already left the hangar, and reserving it again counted it twice.
        // ⚠️ Sell orders only: a buy order's units are coming in, not going out.
        var reserved = (await db.TrackedOrders
                .Where(o => o.Status == "pending" && o.Side != StorePosting.Buy && ids.Contains(o.TypeId))
                .ToListAsync(ct))
            .GroupBy(o => o.TypeId)
            .ToDictionary(g => g.Key, g => g.Sum(o => (long)OrderContractLinks.StillToSupply(o)));

        // Contract value per type via the shared best/avg reduction rule.
        var contractRule = await ContractPricing.RuleAsync(db, ct);
        var contract = (await db.ContractPrices
                .Where(c => ids.Contains(c.TypeId))
                .ToListAsync(ct))
            .ToDictionary(c => c.TypeId, c => ContractPricing.EffectivePrice(c, contractRule));

        // Current price for the Market basis: best sell / best buy / midpoint at the chosen
        // station, from the polled order book (MarketRawOrders), per the posting's price type.
        var stationPrice = new Dictionary<int, double>();
        if (posting.PricingBasis == "Market" && posting.MarketStationId is long stationId)
        {
            var orders = await db.MarketRawOrders
                .Where(o => o.LocationId == stationId && ids.Contains(o.TypeId))
                .Select(o => new { o.TypeId, o.IsBuyOrder, o.Price })
                .ToListAsync(ct);

            foreach (var g in orders.GroupBy(o => o.TypeId))
            {
                var sells = g.Where(o => !o.IsBuyOrder).Select(o => o.Price).ToList();
                var buys  = g.Where(o =>  o.IsBuyOrder).Select(o => o.Price).ToList();
                double? bestSell = sells.Count > 0 ? sells.Min() : null;
                double? bestBuy  = buys.Count  > 0 ? buys.Max()  : null;
                double? v = posting.MarketPriceType switch
                {
                    "Buy"      => bestBuy,
                    "Midpoint" => bestBuy.HasValue && bestSell.HasValue ? (bestBuy.Value + bestSell.Value) / 2 : bestSell ?? bestBuy,
                    _          => bestSell,
                };
                if (v.HasValue) stationPrice[g.Key] = v.Value;
            }
        }

        double pct = posting.PricePercent / 100.0;

        return ids.ToDictionary(id => id, id =>
        {
            meta.TryGetValue(id, out var m);
            double? build    = m?.BuildPrice;
            double? market   = m?.MarketPrice;
            double? contractV = contract.TryGetValue(id, out var cv) && cv.HasValue ? (double)cv.Value : null;

            double? basisVal = posting.PricingBasis switch
            {
                "Contract" => contractV,
                "Market"   => stationPrice.TryGetValue(id, out var sp) ? sp : null,
                _          => build,
            };
            double? sale = basisVal.HasValue ? basisVal.Value * pct : null;

            avail.TryGetValue(id, out var a);
            DateTimeOffset? ej = earliest.TryGetValue(id, out var e) ? e : null;
            return new SalePostingCalc(
                m?.Name ?? string.Format(WorklistText.TypeWithId, id),
                a?.Assets ?? 0,
                a?.IndustryJobs ?? 0,
                reserved.GetValueOrDefault(id),
                build, market, contractV, sale, ej);
        });
    }
}
