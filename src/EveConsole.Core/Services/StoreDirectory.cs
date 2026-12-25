using System.Security.Cryptography;
using System.Text.Json;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services.WebStore;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>What a store has done. Orders are counted by item.</summary>
public sealed record StoreCounts(int Inquiries, int Active, int Completed, int Cancelled, int Visits, int Visitors);

/// <summary>A store, and what has gone on in it.</summary>
/// <param name="Mails">The latest 200, the newest first.</param>
/// <param name="Orders">Every one it ever took.</param>
/// <param name="TypeNames">English names of the items in the orders and the web events.</param>
/// <param name="WebEvents">The latest from its site, the newest first.</param>
/// <param name="WebEventItems">What those of them that are about items are about, by the event's id.</param>
public sealed record StoreDetails(Store Store, List<StoreMail> Mails, List<StoreSender> Senders, List<StorePosting> Listings,
    List<TrackedOrder> Orders, Dictionary<int, string> TypeNames, List<StoreWebEvent> WebEvents,
    Dictionary<int, IReadOnlyList<(int TypeId, long Units)>> WebEventItems, StoreCounts Ever, StoreCounts Last48h);

/// <summary>
/// The user's stores as they are set up and looked at on the Stores screen. <see cref="StoreMailService"/> and
/// <see cref="WebStoreSyncService"/> are what serve buyers.
/// </summary>
public sealed class StoreDirectory(IDbContextFactory<AppDbContext> dbFactory, EsiClient? esi = null)
{
    /// <summary>By name, without the deleted ones.</summary>
    public async Task<List<Store>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Stores.AsNoTracking()
            .Where(s => !s.IsDeleted)
            .OrderBy(s => s.Name).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<Store?> FindAsync(int storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct).ConfigureAwait(false);
    }

    /// <summary>The sale postings a store can list, by name.</summary>
    public async Task<List<(int Id, string Name)>> PostingsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var postings = await db.SalePostings.AsNoTracking()
            .Select(p => new { p.Id, p.Name }).OrderBy(p => p.Name).ToListAsync(ct).ConfigureAwait(false);
        return [.. postings.Select(p => (p.Id, p.Name))];
    }

    /// <summary>The alliances of the corporations we poll; named by its id where the name is not known.</summary>
    public async Task<List<(long Id, string Name)>> PolledAlliancesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var corpIds = db.Corporations.Where(c => c.RefreshToken != "").Select(c => c.Id);
        var ids = (await db.Characters.AsNoTracking()
                .Where(c => c.AllianceId != null && corpIds.Contains(c.CorporationId))
                .Select(c => c.AllianceId!.Value).Distinct().ToListAsync(ct).ConfigureAwait(false))
            .Select(a => (long)a).ToList();
        var names = await db.UniverseNames.AsNoTracking()
            .Where(n => n.Category == "alliance" && ids.Contains(n.EntityId))
            .ToDictionaryAsync(n => n.EntityId, n => n.Name, ct).ConfigureAwait(false);
        return [.. ids.Select(id => (id, names.GetValueOrDefault(id, id.ToString())))];
    }

    /// <summary>Null when the store is gone.</summary>
    public async Task<StoreDetails?> DetailsAsync(int storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct).ConfigureAwait(false);
        if (store is null) return null;

        var mails = await db.StoreMails.AsNoTracking()
            .Where(m => m.StoreId == storeId)
            .OrderByDescending(m => m.Id)
            .Take(200)
            .ToListAsync(ct).ConfigureAwait(false);

        var senders = await db.StoreSenders.AsNoTracking()
            .Where(s => s.StoreId == storeId).OrderBy(s => s.Name).ToListAsync(ct).ConfigureAwait(false);

        var listings = await StorePostings.ListAsync(db, store, ct).ConfigureAwait(false);

        // Visits come by the dozen and would push every order off a list of the latest
        // hundred, so they have an allowance of their own and are merged in by arrival.
        var webEvents = await db.StoreWebEvents.AsNoTracking()
            .Where(e => e.StoreId == storeId && e.Kind != "visit")
            .OrderByDescending(e => e.Id)
            .Take(100)
            .ToListAsync(ct).ConfigureAwait(false);
        var webVisits = await db.StoreWebEvents.AsNoTracking()
            .Where(e => e.StoreId == storeId && e.Kind == "visit")
            .OrderByDescending(e => e.Id)
            .Take(50)
            .ToListAsync(ct).ConfigureAwait(false);
        webEvents = webEvents.Concat(webVisits).OrderByDescending(e => e.Id).ToList();

        // ⚠️ Counted off orders, not off the mail log. A mail says what was asked for; only
        // the order says what became of it, and an order cancelled in the Order Tracker by
        // hand never produced a mail at all.
        // ⚠️ Only StoreId is pushed into SQL. CreatedAt is a DateTimeOffset, which EF cannot
        // translate against SQLite, so every date decision below happens in memory.
        var orders = await db.TrackedOrders.AsNoTracking()
            .Where(o => o.StoreId == storeId)
            .ToListAsync(ct).ConfigureAwait(false);

        // What each web event concerns. An order's lines are only in the payload the site
        // sent; a cancellation names the app's order, whose item is in the list just read.
        var webOrderLines = new Dictionary<int, List<SiteOrderLineDto>>();
        foreach (var e in webEvents.Where(e => e.Kind == "order" && e.Payload.Length > 0))
        {
            try
            {
                if (JsonSerializer.Deserialize<SiteEventDto>(e.Payload, WebStoreProtocol.Json) is { Lines.Count: > 0 } ev)
                    webOrderLines[e.Id] = ev.Lines;
            }
            catch (JsonException) { /* a payload this build cannot read names nothing */ }
        }
        var ordersById = orders.ToDictionary(o => o.Id);

        var orderTypeIds = orders.Select(o => o.TypeId)
            .Concat(webOrderLines.Values.SelectMany(l => l).Select(l => l.TypeId))
            .Distinct().ToList();
        var typeNames = await db.TypeNamesAsync(orderTypeIds, ct).ConfigureAwait(false);

        // ⚠️ By item, not by order reference. A reference is how the mail tool addresses a
        // conversation — a buyer who asked for three things in one message gets one — and it
        // is not a unit of anything worth counting. Everything else that summarises this
        // data, the Order Tracker and the Sales Tracker both, counts items.
        //
        // Grouping by it also gave an order with one item delivered and another cancelled
        // nowhere to go: "all completed" and "all cancelled" were both false, so it fell out
        // of the counts entirely and a store whose only order was that showed zeroes.
        var active    = orders.Count(o => o.Status == "pending");
        var completed = orders.Count(o => o.Status == "completed");
        var cancelled = orders.Count(o => o.Status == "canceled");

        // ── The last 48 hours ──
        //
        // ⚠️ Dates compared in memory, as above. A settled order keeps only the UTC DATE it
        // settled (CompletedOn), so those two are counted by day: everything settled on or
        // after the date 48 hours ago, which can reach back up to a day further. The tile's
        // tooltip says so.
        var since      = AppClock.UtcNow.AddHours(-48);
        var sinceDay   = since.UtcDateTime.ToString("yyyy-MM-dd");
        bool SettledSince(TrackedOrder o) => string.CompareOrdinal(o.CompletedOn ?? "", sinceDay) >= 0;
        var active48    = orders.Count(o => o.Status == "pending" && o.CreatedAt >= since);
        var completed48 = orders.Count(o => o.Status == "completed" && SettledSince(o));
        var cancelled48 = orders.Count(o => o.Status == "canceled" && SettledSince(o));

        // ⚠️ Every inquiry, not the 200 latest messages the log shows: the count used to stop
        // at whatever the log had loaded.
        var inquiryTimes = await db.StoreMails.AsNoTracking()
            .Where(m => m.StoreId == storeId && m.Direction == "in")
            .Select(m => m.At)
            .ToListAsync(ct).ConfigureAwait(false);
        var inquiries   = inquiryTimes.Count;
        var inquiries48 = inquiryTimes.Count(at => at >= since);

        // A visit is a buyer signing in to the site, or coming back after a while away; a
        // visitor is a buyer, however many times they came.
        var visits = await db.StoreWebEvents.AsNoTracking()
            .Where(e => e.StoreId == storeId && e.Kind == "visit")
            .Select(e => new { e.BuyerId, e.ReceivedAt })
            .ToListAsync(ct).ConfigureAwait(false);
        var visits48   = visits.Where(v => v.ReceivedAt >= since).ToList();
        var visitors   = visits.Select(v => v.BuyerId).Distinct().Count();
        var visitors48 = visits48.Select(v => v.BuyerId).Distinct().Count();

        var webItems = new Dictionary<int, IReadOnlyList<(int TypeId, long Units)>>();
        foreach (var e in webEvents)
        {
            if (webOrderLines.TryGetValue(e.Id, out var lines))
                webItems[e.Id] = [.. lines.Select(l => (l.TypeId, l.Units))];
            else if (e.Kind == "cancel")
            {
                // By the app's order id; a site from before it sent one is matched by the
                // order reference instead, which can name several lines.
                List<TrackedOrder> forOrders =
                    CancelledOrderId(e) is int id && ordersById.TryGetValue(id, out var o) ? [o]
                    : e.OrderRef.Length > 0 ? orders.Where(x => x.OrderRef == e.OrderRef).ToList()
                    : [];
                if (forOrders.Count > 0)
                    webItems[e.Id] = [.. forOrders.Select(x => (x.TypeId, (long)x.Units))];
            }
        }

        return new StoreDetails(store, mails, senders, listings, orders, typeNames, webEvents, webItems,
            new StoreCounts(inquiries, active, completed, cancelled, visits.Count, visitors),
            new StoreCounts(inquiries48, active48, completed48, cancelled48, visits48.Count, visitors48));
    }

    /// <summary>The app's id for the order a web cancellation is for, from what the site sent.</summary>
    private static int? CancelledOrderId(StoreWebEvent e)
    {
        if (e.Payload.Length == 0) return null;
        try { return JsonSerializer.Deserialize<SiteEventDto>(e.Payload, WebStoreProtocol.Json)?.OrderId; }
        catch (JsonException) { return null; }
    }

    /// <summary>The example items of the stock usage message, named in <paramref name="language"/>.</summary>
    public async Task<IReadOnlyDictionary<long, string>> UsageNamesAsync(string language, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await StoreMailService.ExampleNamesAsync(db, language, ct).ConfigureAwait(false);
    }

    // ── Changes ─────────────────────────────────────────────────────────────

    /// <summary>The id of the new store.</summary>
    public async Task<int> AddAsync(string name, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var store = new Store
        {
            Name       = name,
            CreatedAt  = AppClock.UtcNow,
            // Closed, with nothing before now to answer. Both are the safe position: a shop is
            // configured first and opened deliberately.
            Enabled    = false,
            ListenFrom = AppClock.UtcNow,
        };
        db.Stores.Add(store);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return store.Id;
    }

    /// <summary>One change to a store's settings, made to them as the database has them now. Null when the store is gone.</summary>
    public async Task<Store?> SaveAsync(int storeId, Action<Store> change, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct).ConfigureAwait(false);
        if (store is null) return null;

        change(store);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return store;
    }

    /// <summary>The store's listings, all of them, in this order. Null when the store is gone.</summary>
    public async Task<Store?> ReplaceListingsAsync(int storeId, List<StorePosting> listings, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct).ConfigureAwait(false);
        if (store is null) return null;

        await StorePostings.ReplaceAsync(db, store, listings, ct).ConfigureAwait(false);
        return store;
    }

    /// <summary>Deletes a store, as far as the user sees. False when it is gone already.</summary>
    public async Task<bool> HideAsync(int storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == storeId, ct).ConfigureAwait(false);
        if (store is null) return false;

        // ⚠️ Hidden, not removed. Orders keep their StoreId for life — they outlive the shop on
        // purpose — and deleting the row left that id pointing at nothing, so an order could no
        // longer say which shop took it. The senders and the message log stay for the same
        // reason: they are the record of what was agreed and with whom.
        store.IsDeleted = true;

        // Closed as well as hidden. The poll already skips deleted stores, but a shop that is
        // invisible and still marked open is a state waiting to be misread by the next thing
        // that queries this table.
        store.Enabled = false;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    // ── The banner across the top of the site's price list ──────────────────

    public async Task<StoreWebAsset?> BannerAsync(int storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.StoreWebAssets.AsNoTracking()
            .FirstOrDefaultAsync(a => a.StoreId == storeId && a.Kind == StoreWebAsset.Banner, ct).ConfigureAwait(false);
    }

    public async Task SetBannerAsync(int storeId, BannerImage.Prepared prepared, string fileName, CancellationToken ct = default)
    {
        var sha = Convert.ToHexString(SHA256.HashData(prepared.Bytes)).ToLowerInvariant();
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var asset = await db.StoreWebAssets.FirstOrDefaultAsync(a => a.StoreId == storeId && a.Kind == StoreWebAsset.Banner, ct).ConfigureAwait(false);
        if (asset is null) db.StoreWebAssets.Add(asset = new StoreWebAsset { StoreId = storeId, Kind = StoreWebAsset.Banner });
        asset.ContentType = prepared.ContentType;
        asset.Sha256      = sha;
        asset.FileName    = fileName;
        asset.Width       = prepared.Width;
        asset.Height      = prepared.Height;
        asset.Bytes       = prepared.Bytes;
        asset.UpdatedAt   = AppClock.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RemoveBannerAsync(int storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.StoreWebAssets.Where(a => a.StoreId == storeId && a.Kind == StoreWebAsset.Banner)
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    // ── Who may order ───────────────────────────────────────────────────────

    /// <summary>False when the store has it already.</summary>
    public async Task<bool> AddSenderAsync(int storeId, long entityId, string kind, string name, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (await db.StoreSenders.AnyAsync(s => s.StoreId == storeId && s.EntityId == entityId, ct).ConfigureAwait(false)) return false;

        db.StoreSenders.Add(new StoreSender { StoreId = storeId, EntityId = entityId, EntityType = kind, Name = name });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task RemoveSenderAsync(int senderId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.StoreSenders.Where(s => s.Id == senderId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Names the app has met that hold <paramref name="text"/>, of characters, corporations or alliances.</summary>
    public async Task<List<(long Id, string Name)>> FindNamesAsync(string text, string category, int limit, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // ⚠️ LIKE, not ==. SQLite compares text with = case-sensitively, which is the whole
        // reason this box needed fixing; LIKE is case-insensitive for ASCII and is what makes
        // "ytiri" find "Ytiri". A contained match rather than a prefix because the
        // distinctive word of a corporation name is often not its first.
        //
        // No index exists on this table, so this is a scan — but LIMIT stops it early and it
        // measured between 1 and 28 ms across the categories, which is well inside what a
        // keystroke can absorb.
        var hits = await db.UniverseNames.AsNoTracking()
            .Where(n => n.Category == category && EF.Functions.Like(n.Name, $"%{text}%"))
            .OrderBy(n => n.Name)
            .Take(limit)
            .Select(n => new { n.EntityId, n.Name })
            .ToListAsync(ct).ConfigureAwait(false);
        return [.. hits.Select(h => (h.EntityId, h.Name))];
    }

    /// <summary>Who a typed name is: one the app knows, else as the game says. Null when there is no such name.</summary>
    /// <param name="kind">"character", "corporation" or "alliance".</param>
    public async Task<(long Id, string Name)?> ResolveAsync(string name, string kind, CancellationToken ct = default) =>
        await KnownAsync(name, kind, ct).ConfigureAwait(false) ?? await FromEsiAsync(name, kind).ConfigureAwait(false);

    /// <summary>
    /// A name to an id, from what the app already knows.
    ///
    /// <para>UniverseNames is the app's own cache of every id it has ever resolved, which for a
    /// corporation or alliance the user deals with is almost always a hit. It is checked before
    /// anything is asked of ESI.</para>
    /// </summary>
    private async Task<(long Id, string Name)?> KnownAsync(string name, string kind, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // ⚠️ NOT `n.Name == name`. SQLite compares TEXT with = case-sensitively, so "ytiri" found
        // nothing while "Ytiri" found the corporation — the box appeared to reject a name that
        // was perfectly correct apart from a capital letter. LIKE with no wildcards is an exact
        // match that ignores ASCII case, which is what a name box should do.
        //
        // ⚠️ Escaped first: a name containing % or _ would otherwise become a pattern and match
        // something else entirely. EVE allows neither today, but a lookup that silently matches
        // the wrong entity is not a thing to leave resting on that.
        var category = kind switch
        {
            "corporation" => "corporation",
            "alliance"    => "alliance",
            _             => "character",
        };

        var pattern = name.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

        var hits = await db.UniverseNames.AsNoTracking()
            .Where(n => n.Category == category && EF.Functions.Like(n.Name, pattern, "\\"))
            .Select(n => new { n.EntityId, n.Name })
            .Take(5)
            .ToListAsync(ct).ConfigureAwait(false);

        if (hits.Count == 0) return null;

        // An exact-case match wins if there is one; otherwise the single case-insensitive hit.
        // Two entities differing only in case is not something EVE allows, so more than one hit
        // means the pattern escaped — and picking arbitrarily between them would be a guess.
        var exact = hits.FirstOrDefault(h => h.Name == name);
        if (exact is not null) return (exact.EntityId, exact.Name);

        return hits.Count == 1 ? (hits[0].EntityId, hits[0].Name) : null;
    }

    /// <summary>
    /// A name the app has never seen, asked of EVE itself (the public /universe/ids/, exact name,
    /// any case). The app's own cache only holds who it has met — killmails, contacts, mail — so
    /// a new buyer's name was "not found" although EVE knew it perfectly well.
    /// </summary>
    private async Task<(long Id, string Name)?> FromEsiAsync(string name, string kind)
    {
        if (esi is null) return null;
        var category = kind is "corporation" or "alliance" ? kind : "character";
        var found = await esi.LookupEntityIdsAsync([name]).ConfigureAwait(false);
        var hit = found.FirstOrDefault(f => f.Category == category);
        return hit.Id == 0 ? null : (hit.Id, hit.Name);
    }
}
