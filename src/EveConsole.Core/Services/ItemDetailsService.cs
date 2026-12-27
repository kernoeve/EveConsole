using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>So many of an item. The name is English.</summary>
public sealed record ItemAmount(int TypeId, string Name, int Quantity);

/// <summary>One of an item's attributes.</summary>
public sealed record ItemAttribute(int AttributeId, string Name, string DisplayName, int? CategoryId, int? UnitId, double Value);

/// <summary>An item's attributes, and the English names it takes to show them.</summary>
/// <param name="Shown">The published ones.</param>
/// <param name="Categories">The headings, by category.</param>
/// <param name="Units">Every unit's display name.</param>
/// <param name="Groups">Of the values that are a group's id; likewise <paramref name="Types"/> and <paramref name="Attributes"/>.</param>
public sealed record ItemAttributes(List<ItemAttribute> Shown, Dictionary<int, string> Categories, Dictionary<int, string> Units,
    Dictionary<int, string> Groups, Dictionary<int, string> Types, Dictionary<int, (string Name, string DisplayName)> Attributes)
{
    /// <summary>The dogma units whose value is an id, of a group, a type or an attribute.</summary>
    public const int GroupIdUnit = 115, TypeIdUnit = 116, AttributeIdUnit = 119;
}

/// <summary>A blueprint or formula that makes the item, and what a run of it takes.</summary>
/// <param name="Name">English; null when the game's data has none.</param>
public sealed record ItemMaker(int BlueprintTypeId, string? Name, List<ItemAmount> Materials);

/// <summary>A blueprint or formula the item goes into, and what that makes.</summary>
public sealed record ItemUse(int BlueprintTypeId, string? Name, ItemAmount? Product);

/// <summary>Something the item falls out of when it is reprocessed.</summary>
/// <param name="Quantity">Out of a batch of <paramref name="PortionSize"/>, at a yield of 100%.</param>
public sealed record ItemSource(int TypeId, string Name, int GroupId, int CategoryId, int PortionSize, int Quantity);

public sealed record ItemIndustry(List<ItemMaker> ProducedBy, List<ItemUse> UsedIn, List<ItemSource> ReprocessedFrom, List<ItemAmount> ReprocessedTo);

/// <summary>What each of a blueprint's activities ("manufacturing", "invention") makes, takes and asks for.</summary>
public sealed record ItemBlueprint(int MaxProductionLimit,
    List<(string Activity, int ProductTypeId, string Name, int Quantity, double Probability)> Products,
    List<(string Activity, ItemAmount Item)> Materials,
    List<(string Activity, int SkillTypeId, string Name, int Level)> Skills);

/// <param name="Name">English; null when the game's data has none.</param>
public sealed record SkillNeed(int SkillTypeId, string? Name, int Level);

/// <summary>Something that asks for a skill: to be used, or, for a blueprint, to be run.</summary>
/// <param name="Activity">The blueprint's activity that asks for it; null when it is the item itself that does.</param>
public sealed record SkillUse(int Level, string? Activity, int CategoryId, string Category, int TypeId, string Name);

/// <summary>All the Item Browser shows of an item but its orders, contracts, offers and history.</summary>
/// <param name="MarketValue">On the market source and price type Settings values things at; null when there is no price.</param>
/// <param name="BuildCost">Null when it has none, 0 when it couldn't be worked out.</param>
/// <param name="CopyRunCost">What a run of a blueprint copy costs to have made.</param>
public sealed record ItemDetails(SdeType Type, int CategoryId, ItemAttributes Attributes, ItemIndustry Industry, ItemBlueprint? Blueprint,
    List<SkillNeed> Requirements, List<SkillUse> RequiredFor, double? MarketValue, string MarketPriceType,
    decimal? BuildCost, decimal? CopyRunCost, double? ReprocessValue, YieldSet Yields)
{
    private const int SkillCategoryId = 16;

    /// <summary>What kind of thing it is, in English.</summary>
    public string Group { get; init; } = "";

    public bool IsSkill => CategoryId == SkillCategoryId;
}

/// <summary>Where an order is: the station or structure, when it is known, and its system.</summary>
public sealed record OrderPlace(PlaceInfo? Known, SystemInfo? System)
{
    /// <summary>
    /// What to call it: an NPC station in the interface language, a structure as named. One without a name falls to
    /// <paramref name="named"/> (only right when the source is that structure), and then to its system and why there is no name.
    /// </summary>
    public string Shown(long locationId, string named = "")
    {
        if (!string.IsNullOrWhiteSpace(Known?.Name)) return Known.Shown;
        if (locationId < GameData.FirstStructureId) return string.Format(AssetsText.FallbackStationName, locationId);
        if (named.Length > 0) return named;

        // ⚠️ A structure we have no docking rights to (403) cannot be named: ESI only tells you what one is called if you
        // can dock there. That is permanent, not a gap waiting to fill, so it is said.
        var reason = Known?.Status switch
        {
            StructureStatus.NoAccess => AssetsText.LocPrivateStructure,
            StructureStatus.NotFound => AssetsText.LocUnanchoredStructure,
            _                        => AssetsText.LocPlayerStructure,
        };
        return System is { Name.Length: > 0 } system ? $"{system.Shown} - {reason}" : reason;
    }
}

/// <summary>What there is to know about one item, for the Item Browser. Names are English.</summary>
public sealed class ItemDetailsService(IDbContextFactory<AppDbContext> dbFactory, ProductionCalculatorService calculator, ReprocessingYields yields)
{
    // requiredSkillN / requiredSkillNLevel dogma attribute ID pairs (N = 1..6)
    private static readonly (int SkillAttr, int LevelAttr)[] SkillAttrPairs = Skills.SkillService.NeedAttributes;

    // Categories worth surfacing on the "Required For" tab — mirrors what the EVE client
    // itself shows, excluding NPC wreck/entity/celestial noise that also carries these
    // dogma attributes in the SDE.
    private static readonly HashSet<int> RequiredForCategoryAllowlist =
        [6, 7, 8, 16, 18, 20, 22, 23, 32, 65, 66];

    /// <summary>Null when there is no such item.</summary>
    public async Task<ItemDetails?> GetAsync(int typeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var type = await db.SdeTypes.AsNoTracking().FirstOrDefaultAsync(t => t.TypeId == typeId, ct).ConfigureAwait(false);
        if (type is null) return null;
        var group = await db.SdeGroups.AsNoTracking().Where(g => g.GroupId == type.GroupId)
            .Select(g => new { g.CategoryId, g.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false);

        var attributes   = await AttributesAsync(db, typeId, ct).ConfigureAwait(false);
        var industry     = await IndustryAsync(db, typeId, ct).ConfigureAwait(false);
        var blueprint    = await BlueprintAsync(db, typeId, ct).ConfigureAwait(false);
        var requirements = await RequirementsAsync(db, typeId, ct).ConfigureAwait(false);

        var defaults = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct).ConfigureAwait(false);
        var price    = defaults?.AssetValueConfigId is not int configId ? null
            : await db.MarketItemPrices.AsNoTracking()
                .FirstOrDefaultAsync(p => p.ConfigId == configId && p.TypeId == typeId, ct).ConfigureAwait(false);
        var priceType = defaults?.AssetValuePriceType ?? MarketPriceType.Midpoint;

        var buildCost = await db.BuildCosts.AsNoTracking().Where(b => b.TypeId == typeId)
            .Select(b => (decimal?)b.TotalCost).FirstOrDefaultAsync(ct).ConfigureAwait(false);

        // A blueprint copy is costed per RUN, at what inventing one costs: that is what the
        // build costs charge a T2 job for its copy. It has no row of its own in BuildCosts.
        decimal? copyRun = null;
        if (buildCost is null && blueprint is not null
            && (await calculator.CopyRunPricesAsync([typeId], ct).ConfigureAwait(false)).TryGetValue(typeId, out var run)
            && run.Build is > 0m)
            copyRun = run.Build;

        var item = new ItemDetails(type, group?.CategoryId ?? 0, attributes, industry, blueprint, requirements, [],
            price is null ? null : priceType switch
            {
                MarketPriceType.Buy  => price.BuyPrice,
                MarketPriceType.Sell => price.SellPrice,
                _                    => price.Midpoint,
            },
            priceType, buildCost, copyRun,
            await db.ReprocessingItemValues.AsNoTracking().Where(v => v.TypeId == typeId)
                .Select(v => (double?)v.Value).FirstOrDefaultAsync(ct).ConfigureAwait(false),
            await yields.LoadAsync(ct).ConfigureAwait(false)) { Group = group?.Name ?? "" };

        return item.IsSkill ? item with { RequiredFor = await RequiredForAsync(db, typeId, ct).ConfigureAwait(false) } : item;
    }

    private static async Task<ItemAttributes> AttributesAsync(AppDbContext db, int typeId, CancellationToken ct)
    {
        var shown = await db.SdeTypeDogmaAttributes.AsNoTracking()
            .Where(a => a.TypeId == typeId)
            .Join(db.SdeDogmaAttributes.Where(d => d.Published), a => a.AttributeId, d => d.AttributeId,
                  (a, d) => new ItemAttribute(d.AttributeId, d.Name, d.DisplayName, d.CategoryId, d.UnitId, a.Value))
            .ToListAsync(ct).ConfigureAwait(false);

        List<int> ValuesOf(int unit) => [.. shown.Where(a => a.UnitId == unit).Select(a => (int)a.Value).Distinct()];
        var groupIds = ValuesOf(ItemAttributes.GroupIdUnit);
        var attrIds  = ValuesOf(ItemAttributes.AttributeIdUnit);

        return new ItemAttributes(shown,
            await db.SdeDogmaAttributeCategories.AsNoTracking().ToDictionaryAsync(c => c.CategoryId, c => c.Name, ct).ConfigureAwait(false),
            await db.SdeDogmaUnits.AsNoTracking().ToDictionaryAsync(u => u.UnitId, u => u.DisplayName, ct).ConfigureAwait(false),
            groupIds.Count == 0 ? [] : await db.SdeGroups.AsNoTracking().Where(g => groupIds.Contains(g.GroupId))
                .ToDictionaryAsync(g => g.GroupId, g => g.Name, ct).ConfigureAwait(false),
            await db.TypeNamesAsync(ValuesOf(ItemAttributes.TypeIdUnit), ct).ConfigureAwait(false),
            attrIds.Count == 0 ? [] : await db.SdeDogmaAttributes.AsNoTracking().Where(d => attrIds.Contains(d.AttributeId))
                .ToDictionaryAsync(d => d.AttributeId, d => (d.Name, d.DisplayName), ct).ConfigureAwait(false));
    }

    /// <summary>
    /// The three ways an item meets industry: what makes it, what it goes into, and what it
    /// falls out of when something else is reprocessed.
    ///
    /// <para>⚠️ Bulk queries, one per relationship, joined in memory. This ran a name lookup and a
    /// product lookup PER blueprint, which was survivable only because the lists were capped at
    /// ten and thirty. Tritanium is an input to 1,689 blueprints; uncapped, the old shape would
    /// have been three and a half thousand round trips to draw one tab.</para>
    ///
    /// <para>⚠️ And the caps are gone, which is the point. "… and 23 more blueprints" is the
    /// answer to a question nobody asked — the list is there to be searched and read, and a
    /// truncation hides exactly the entry somebody scrolled down for.</para>
    /// </summary>
    private static async Task<ItemIndustry> IndustryAsync(AppDbContext db, int typeId, CancellationToken ct)
    {
        // ── Blueprints and formulas that produce this item ────────────────────
        //
        // ⚠️ Reactions count. A reaction formula is a blueprint with its own activity, and this
        // tab asked only about manufacturing — so every one of the 120 reaction products said
        // nothing about what makes it, and a moon material used only in reactions said nothing
        // about what it goes into. The rest of the app has always paired the two activities;
        // this is the one place that did not.
        var makerIds = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.ProductTypeId == typeId && (p.Activity == "manufacturing" || p.Activity == "reaction"))
            .Select(p => p.TypeId).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        var materials = (await db.SdeBlueprintMaterials.AsNoTracking()
                .Where(m => makerIds.Contains(m.TypeId) && (m.Activity == "manufacturing" || m.Activity == "reaction"))
                .Join(db.SdeTypes, m => m.MaterialTypeId, t => t.TypeId,
                      (m, t) => new { m.TypeId, Material = new ItemAmount(m.MaterialTypeId, t.Name, m.Quantity) })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(x => x.TypeId, x => x.Material);

        // ── Blueprints this item is an input to ───────────────────────────────
        var useIds = await db.SdeBlueprintMaterials.AsNoTracking()
            .Where(m => m.MaterialTypeId == typeId && (m.Activity == "manufacturing" || m.Activity == "reaction"))
            .Select(m => m.TypeId).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        var products = (await db.SdeBlueprintProducts.AsNoTracking()
                .Where(p => useIds.Contains(p.TypeId) && (p.Activity == "manufacturing" || p.Activity == "reaction"))
                .Join(db.SdeTypes, p => p.ProductTypeId, t => t.TypeId,
                      (p, t) => new { p.TypeId, Product = new ItemAmount(p.ProductTypeId, t.Name, p.Quantity) })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(x => x.TypeId, x => x.Product);
        var prints = await db.TypeNamesAsync(makerIds.Concat(useIds), ct).ConfigureAwait(false);

        // ── Reprocessing, both directions ─────────────────────────────────────
        //
        // ⚠️ The tab said nothing about this at all, and for a great many items it is the ONLY way
        // they are produced: nothing on Helium Isotopes told you they come out of Clear Icicle.
        // SdeTypeMaterials is the yield table and reads both ways — rows keyed on this type are
        // what it becomes, rows naming it as the material are what it comes from.
        var sources = await (
            from m in db.SdeTypeMaterials.AsNoTracking()
            where m.MaterialTypeId == typeId
            join t in db.SdeTypes on m.TypeId equals t.TypeId
            join g in db.SdeGroups on t.GroupId equals g.GroupId into groups
            from g in groups.DefaultIfEmpty()
            select new ItemSource(m.TypeId, t.Name, t.GroupId, g == null ? 0 : g.CategoryId, t.PortionSize, m.Quantity))
            .ToListAsync(ct).ConfigureAwait(false);
        var outputs = await db.SdeTypeMaterials.AsNoTracking()
            .Where(m => m.TypeId == typeId)
            .Join(db.SdeTypes, m => m.MaterialTypeId, t => t.TypeId, (m, t) => new ItemAmount(m.MaterialTypeId, t.Name, m.Quantity))
            .ToListAsync(ct).ConfigureAwait(false);

        return new ItemIndustry(
            [.. makerIds.Select(id => new ItemMaker(id, prints.GetValueOrDefault(id), [.. materials[id]]))],
            [.. useIds.Select(id => new ItemUse(id, prints.GetValueOrDefault(id), products[id].FirstOrDefault()))],
            sources, outputs);
    }

    private static async Task<ItemBlueprint?> BlueprintAsync(AppDbContext db, int typeId, CancellationToken ct)
    {
        var bp = await db.SdeBlueprints.AsNoTracking().FirstOrDefaultAsync(b => b.TypeId == typeId, ct).ConfigureAwait(false);
        if (bp is null) return null;

        // Three bulk queries — one per data type — to be split by activity in memory.
        var products = await db.SdeBlueprintProducts.AsNoTracking()
            .Where(p => p.TypeId == typeId)
            .Join(db.SdeTypes, p => p.ProductTypeId, t => t.TypeId,
                  (p, t) => new { p.Activity, t.Name, p.ProductTypeId, p.Quantity, p.Probability })
            .ToListAsync(ct).ConfigureAwait(false);
        var materials = await db.SdeBlueprintMaterials.AsNoTracking()
            .Where(m => m.TypeId == typeId)
            .Join(db.SdeTypes, m => m.MaterialTypeId, t => t.TypeId,
                  (m, t) => new { m.Activity, Item = new ItemAmount(m.MaterialTypeId, t.Name, m.Quantity) })
            .ToListAsync(ct).ConfigureAwait(false);
        var skills = await db.SdeBlueprintSkills.AsNoTracking()
            .Where(s => s.TypeId == typeId)
            .Join(db.SdeTypes, s => s.SkillTypeId, t => t.TypeId,
                  (s, t) => new { s.Activity, t.Name, s.SkillTypeId, s.Level })
            .ToListAsync(ct).ConfigureAwait(false);

        return new ItemBlueprint(bp.MaxProductionLimit,
            [.. products.Select(p => (p.Activity, p.ProductTypeId, p.Name, p.Quantity, p.Probability))],
            [.. materials.Select(m => (m.Activity, m.Item))],
            [.. skills.Select(s => (s.Activity, s.SkillTypeId, s.Name, s.Level))]);
    }

    // Skills required to use/build an item, read from the requiredSkillN / requiredSkillNLevel
    // dogma attribute pairs (works for ships, modules, other skills — anything can have these).
    private static async Task<List<SkillNeed>> RequirementsAsync(AppDbContext db, int typeId, CancellationToken ct)
    {
        var attrs = await db.SdeTypeDogmaAttributes.AsNoTracking()
            .Where(a => a.TypeId == typeId)
            .ToDictionaryAsync(a => a.AttributeId, a => a.Value, ct).ConfigureAwait(false);
        var needs = SkillAttrPairs.Where(pair => attrs.ContainsKey(pair.SkillAttr))
            .Select(pair => (Skill: (int)attrs[pair.SkillAttr], Level: attrs.TryGetValue(pair.LevelAttr, out var level) ? (int)level : 1))
            .ToList();
        var names = await db.TypeNamesAsync(needs.Select(n => n.Skill), ct).ConfigureAwait(false);
        return [.. needs.Select(n => new SkillNeed(n.Skill, names.GetValueOrDefault(n.Skill), n.Level))];
    }

    // Reverse lookup: what items require a skill, and at which level.
    private static async Task<List<SkillUse>> RequiredForAsync(AppDbContext db, int skillTypeId, CancellationToken ct)
    {
        var uses = new List<SkillUse>();
        foreach (var (skillAttr, levelAttr) in SkillAttrPairs)
        {
            var skillRows = db.SdeTypeDogmaAttributes.AsNoTracking()
                .Where(a => a.AttributeId == skillAttr && (int)a.Value == skillTypeId);
            var levelRows = db.SdeTypeDogmaAttributes.AsNoTracking()
                .Where(a => a.AttributeId == levelAttr);

            var rows = await skillRows
                .Join(levelRows, s => s.TypeId, l => l.TypeId, (s, l) => new { s.TypeId, Level = (int)l.Value })
                .Join(db.SdeTypes.AsNoTracking().Where(t => t.Published), x => x.TypeId, t => t.TypeId,
                      (x, t) => new { x.TypeId, x.Level, TypeName = t.Name, t.GroupId })
                .Join(db.SdeGroups.AsNoTracking(), x => x.GroupId, g => g.GroupId,
                      (x, g) => new { x.TypeId, x.Level, x.TypeName, g.CategoryId })
                .Where(x => RequiredForCategoryAllowlist.Contains(x.CategoryId))
                .Join(db.SdeCategories.AsNoTracking(), x => x.CategoryId, c => c.CategoryId,
                      (x, c) => new { x.TypeId, x.Level, x.TypeName, x.CategoryId, CategoryName = c.Name })
                .ToListAsync(ct).ConfigureAwait(false);
            uses.AddRange(rows.Select(r => new SkillUse(r.Level, null, r.CategoryId, r.CategoryName, r.TypeId, r.TypeName)));
        }

        // ── Blueprints that need this skill to run ────────────────────────────
        //
        // ⚠️ A second source, not a wider allowlist. The loop above reads dogma attributes, which
        // say "this skill is needed to USE the item" — which is why Industry listed only other
        // skills: nothing is fitted or flown with Industry, it is spent at a job. Those
        // requirements live in SdeBlueprintSkills, keyed by blueprint and activity, and no
        // category filter reaches them.
        var prints = await db.SdeBlueprintSkills.AsNoTracking()
            .Where(s => s.SkillTypeId == skillTypeId)
            .Join(db.SdeTypes.AsNoTracking().Where(t => t.Published), s => s.TypeId, t => t.TypeId,
                  (s, t) => new { s.Level, s.Activity, TypeName = t.Name, t.TypeId })
            .ToListAsync(ct).ConfigureAwait(false);
        uses.AddRange(prints.Select(r => new SkillUse(r.Level, r.Activity, 0, "", r.TypeId, r.TypeName)));
        return uses;
    }

    /// <summary>The orders for an item in these sources, and where each one's location is.</summary>
    public async Task<(List<MarketRawOrder> Orders, Dictionary<long, OrderPlace> Places)> OrdersAsync(
        IReadOnlyCollection<int> sourceIds, int typeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var orders = await db.MarketRawOrders.AsNoTracking()
            .Where(o => sourceIds.Contains(o.ConfigId) && o.TypeId == typeId)
            .ToListAsync(ct).ConfigureAwait(false);
        // Sources can overlap — a public structure pulled on its own also appears in its region's orders — so
        // the same order can arrive twice and is collapsed by id.
        if (sourceIds.Count > 1) orders = [.. orders.GroupBy(o => o.OrderId).Select(g => g.First())];

        // Structures by the name cache the app already fills: a region source returns orders from every
        // public structure in it, so the source's own name does not say which one an order is in.
        var known = await db.PlacesAsync(orders.Select(o => o.LocationId), ct).ConfigureAwait(false);

        // The system the station or structure is in, with the order's own as the fallback.
        var systemOf = orders.GroupBy(o => o.LocationId).ToDictionary(g => g.Key,
            g => known.GetValueOrDefault(g.Key) is { SystemId: > 0 } place ? place.SystemId : g.Max(o => o.SystemId));
        var systems  = await db.SystemsAsync(systemOf.Values, ct).ConfigureAwait(false);

        return (orders, systemOf.ToDictionary(x => x.Key,
            x => new OrderPlace(known.GetValueOrDefault(x.Key), systems.GetValueOrDefault(x.Value))));
    }

    // ── Quickbar ────────────────────────────────────────────────────────────

    public Task<List<QuickbarEntry>> QuickbarAsync(CancellationToken ct = default) => ItemQuickbar.LoadAsync(dbFactory, ct);

    /// <summary>One change, made to the quickbar as the database has it now.</summary>
    public Task<(List<QuickbarEntry> Root, bool Changed)> ChangeQuickbarAsync(
        Func<List<QuickbarEntry>, bool> change, CancellationToken ct = default) => ItemQuickbar.ChangeAsync(dbFactory, change, ct);
}
