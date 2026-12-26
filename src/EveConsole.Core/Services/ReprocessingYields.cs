using System.Globalization;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>Where the reprocessing yields come from. ⚠️ Stored by name.</summary>
public enum YieldSource { Max, Fixed, Character }

/// <summary>What is reprocessed, as far as the yield goes.</summary>
public enum YieldKind { Ore, Ice, MoonOre, Other, Gas }

/// <summary>The implant a character is counted with. ⚠️ Stored by name.</summary>
public enum ReprocessingImplant { Current, None, Rx801, Rx802, Rx804 }

/// <summary>Why the yields asked for can't be worked out, and the best ones are used instead.</summary>
public enum YieldProblem { None, NoCharacter, NoSkills, NoFacility }

/// <summary>The setting, as it is stored. The fixed yields are percentages.</summary>
/// <param name="Facility">A <see cref="YieldFacility.Key"/>, or null when none is picked.</param>
public sealed record YieldChoice(
    YieldSource Source, decimal Ore, decimal Ice, decimal MoonOre, decimal Other, decimal Gas,
    long CharacterId, string? Facility, ReprocessingImplant Implant);

/// <summary>Somewhere to reprocess: a refinery in one of the parks, or an NPC station of one base yield.</summary>
/// <param name="Name">The refinery's name; null for an NPC station.</param>
/// <param name="NpcBaseYield">An NPC station's base yield; null for a refinery.</param>
public sealed record YieldFacility(string Key, string? Name, string? ParkName, double? NpcBaseYield)
{
    private const string ParkPrefix = "park:";
    private const string NpcPrefix  = "npc:";

    public static string KeyOf(int structureId) => ParkPrefix + structureId.ToString(CultureInfo.InvariantCulture);
    public static string KeyOf(double npcBase)  => NpcPrefix + npcBase.ToString("0.####", CultureInfo.InvariantCulture);

    public static int? StructureIdOf(string? key) =>
        key?.StartsWith(ParkPrefix, StringComparison.Ordinal) == true
        && int.TryParse(key.AsSpan(ParkPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;

    public static double? NpcBaseOf(string? key) =>
        key?.StartsWith(NpcPrefix, StringComparison.Ordinal) == true
        && double.TryParse(key.AsSpan(NpcPrefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && y is > 0 and <= 1 ? y : null;
}

/// <summary>What the setting offers to pick from.</summary>
public sealed record YieldOptions(List<(long Id, string Name)> Characters, List<YieldFacility> Facilities);

/// <summary>One line of the yields in use. An ore is by the skill that refines it, where the yields are a character's.</summary>
public sealed record YieldLine(YieldKind Kind, int? SkillTypeId, string? SkillName, double Yield);

/// <summary>The yields in use, for every kind of thing that can be reprocessed.</summary>
/// <param name="Source">What they are: the best ones while <paramref name="Problem"/> stands in the way of the ones asked for.</param>
public sealed record YieldSet(
    YieldSource Source, YieldProblem Problem, string? CharacterName, YieldFacility? Facility, List<YieldLine> Lines)
{
    private readonly Dictionary<YieldKind, double> _byKind =
        Lines.GroupBy(l => l.Kind).ToDictionary(g => g.Key, g => g.Min(l => l.Yield));

    /// <summary>The yield of each ore, where it goes by the ore's own skill.</summary>
    public IReadOnlyDictionary<int, double> ByType { get; init; } = new Dictionary<int, double>();

    /// <summary>The yield of something going in, as a share of what the static data lists.</summary>
    public double For(int typeId, int groupId, int categoryId) =>
        ByType.TryGetValue(typeId, out var own) ? own : Of(ReprocessingYields.KindOf(groupId, categoryId));

    public double Of(YieldKind kind) => _byKind[kind];

    /// <summary>Alike for two sets that value everything the same.</summary>
    public string Signature => string.Join('|', Lines.Select(l =>
        string.Create(CultureInfo.InvariantCulture, $"{l.Kind}:{l.SkillTypeId}:{l.Yield:0.######}")));
}

/// <summary>
/// The one source of reprocessing yields: Settings → Industry. Everything that values something as reprocessed, or
/// counts ore as the minerals in it, asks here.
/// </summary>
/// <remarks>
/// <para>⚠️ The reprocessing tax is not in them: it depends on whose facility it is and on standings, and is paid in ISK, not in minerals.</para>
/// <para>Shared preferences, as the build cost park is: stored values are worked out at these, and two clients of one database see the same ones.</para>
/// </remarks>
public sealed class ReprocessingYields(IDbContextFactory<AppDbContext> dbFactory, AppPreferencesService prefs)
{
    // ── The best there is ─────────────────────────────────────────────────

    /// <summary>A Tatara with a T2 rig in null sec, every skill at V and an RX-804.</summary>
    public const double MaxOre = 0.9063;
    /// <summary>50% × Scrapmetal Processing V. No structure, rig or implant helps.</summary>
    public const double MaxOther = 0.55;
    /// <summary>A Tatara, and Gas Decompression Efficiency V.</summary>
    public const double MaxGas = 0.95;

    // ── What is what ──────────────────────────────────────────────────────

    public const int AsteroidCategoryId   = 25;     // ore, ice and moon ore
    // ⚠️ Compressed gas is not reprocessed but decompressed back into its gas, a separate and much gentler process.
    // It sits under Celestial, not Asteroid, so by its category alone it would get the scrapmetal rate.
    public const int CompressedGasGroupId = 4168;
    private const int IceGroupId          = 465;
    private static readonly HashSet<int> MoonOreGroupIds = [1884, 1920, 1921, 1922, 1923];

    public static YieldKind KindOf(int groupId, int categoryId) =>
        groupId == CompressedGasGroupId    ? YieldKind.Gas
        : categoryId != AsteroidCategoryId ? YieldKind.Other
        : groupId == IceGroupId            ? YieldKind.Ice
        : MoonOreGroupIds.Contains(groupId) ? YieldKind.MoonOre
        : YieldKind.Ore;

    // ── Skills, rigs and hulls ────────────────────────────────────────────

    private const int ReprocessingSkill  = 3385;
    private const int EfficiencySkill    = 3389;
    private const int ScrapmetalSkill    = 12196;
    private const int GasSkill           = 62452;

    private const int OreSkillAttribute     = 790;    // reprocessingSkillType: the skill an ore is refined with
    private const int ImplantBonusAttribute = 379;    // refiningYieldMutator, in percent
    private const int BaseYieldAttribute    = 717;    // refiningYieldMultiplier: the base a rig raises to .51 or .53
    private const int HighSecAttribute      = 2355;
    private const int LowSecAttribute       = 2356;
    private const int NullSecAttribute      = 2357;
    private const int HullYieldAttribute    = 2722;   // strRefiningYieldBonus, in percent
    private const int HullGasAttribute      = 3261;   // structureGasDecompressionEfficiencyBonus, added to the base

    // Which ores each rig helps, by the rig's group. The larger ones help every kind.
    private static readonly Dictionary<int, YieldKind[]> RigKinds = new()
    {
        [1941] = [YieldKind.Ore],
        [1942] = [YieldKind.Ice],
        [1943] = [YieldKind.MoonOre],
        [1944] = [YieldKind.Ore, YieldKind.Ice, YieldKind.MoonOre],
        [1945] = [YieldKind.Ore, YieldKind.Ice, YieldKind.MoonOre],
    };

    private static readonly string[] RefineryKeys = ["athanor", "tatara"];

    private const double StructureBase = 0.50;
    private const double GasBase       = 0.80;

    // ── The setting ───────────────────────────────────────────────────────

    // The best yields again, in percent. ⚠️ Written out: a double turned into a decimal needn't come out as 90.63 exactly.
    private static readonly Setting<YieldSource>         SourceSetting    = Setting.Choice("reprocessing.yields", YieldSource.Max);
    private static readonly Setting<decimal>             OreSetting       = Setting.Decimal("reprocessing.fixed.ore",      90.63m);
    private static readonly Setting<decimal>             IceSetting       = Setting.Decimal("reprocessing.fixed.ice",      90.63m);
    private static readonly Setting<decimal>             MoonOreSetting   = Setting.Decimal("reprocessing.fixed.moon_ore", 90.63m);
    private static readonly Setting<decimal>             OtherSetting     = Setting.Decimal("reprocessing.fixed.other",    55m);
    private static readonly Setting<decimal>             GasSetting       = Setting.Decimal("reprocessing.fixed.gas",      95m);
    private static readonly Setting<long>                CharacterSetting = Setting.Long("reprocessing.character");
    private static readonly Setting<string?>             FacilitySetting  = Setting.Text("reprocessing.facility");
    private static readonly Setting<ReprocessingImplant> ImplantSetting   = Setting.Choice("reprocessing.implant", ReprocessingImplant.Current);

    public YieldSource Source => prefs.Get(SourceSetting);

    public YieldChoice Choice => new(Source,
        prefs.Get(OreSetting), prefs.Get(IceSetting), prefs.Get(MoonOreSetting), prefs.Get(OtherSetting), prefs.Get(GasSetting),
        prefs.Get(CharacterSetting), prefs.Get(FacilitySetting), prefs.Get(ImplantSetting));

    public async Task SaveAsync(YieldChoice choice)
    {
        await prefs.SetAsync(OreSetting,       Math.Clamp(choice.Ore,     0, 100)).ConfigureAwait(false);
        await prefs.SetAsync(IceSetting,       Math.Clamp(choice.Ice,     0, 100)).ConfigureAwait(false);
        await prefs.SetAsync(MoonOreSetting,   Math.Clamp(choice.MoonOre, 0, 100)).ConfigureAwait(false);
        await prefs.SetAsync(OtherSetting,     Math.Clamp(choice.Other,   0, 100)).ConfigureAwait(false);
        await prefs.SetAsync(GasSetting,       Math.Clamp(choice.Gas,     0, 100)).ConfigureAwait(false);
        await prefs.SetAsync(CharacterSetting, choice.CharacterId).ConfigureAwait(false);
        await prefs.SetAsync(FacilitySetting,  choice.Facility).ConfigureAwait(false);
        await prefs.SetAsync(ImplantSetting,   choice.Implant).ConfigureAwait(false);
        await prefs.SetAsync(SourceSetting,    choice.Source).ConfigureAwait(false);
    }

    /// <summary>The characters, and the places to reprocess at: every refinery in a park, then the NPC stations by base yield.</summary>
    public async Task<YieldOptions> OptionsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var characters = await db.Characters.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new { c.Id, c.Name }).ToListAsync(ct).ConfigureAwait(false);
        var refineries = await (from s in db.IndyStructures.AsNoTracking()
                                join p in db.IndyParks.AsNoTracking() on s.ParkId equals p.Id
                                where RefineryKeys.Contains(s.StructureTypeKey)
                                orderby p.Name, s.DisplayName
                                select new { s.Id, s.DisplayName, Park = p.Name }).ToListAsync(ct).ConfigureAwait(false);
        var npc = await db.SdeStations.AsNoTracking().Where(s => s.ReprocessingEfficiency > 0)
            .Select(s => s.ReprocessingEfficiency).Distinct().ToListAsync(ct).ConfigureAwait(false);

        return new YieldOptions([.. characters.Select(c => (c.Id, c.Name))],
            [.. refineries.Select(r => new YieldFacility(YieldFacility.KeyOf(r.Id), r.DisplayName, r.Park, null)),
             .. npc.OrderDescending().Select(y => new YieldFacility(YieldFacility.KeyOf(y), null, null, y))]);
    }

    // ── The yields ────────────────────────────────────────────────────────

    public Task<YieldSet> LoadAsync(CancellationToken ct = default) => LoadAsync(Choice, ct);

    /// <summary>The yields a choice comes to, whether or not it is the one stored.</summary>
    public async Task<YieldSet> LoadAsync(YieldChoice choice, CancellationToken ct = default)
    {
        switch (choice.Source)
        {
            case YieldSource.Fixed:
                return new YieldSet(YieldSource.Fixed, YieldProblem.None, null, null,
                    Lines((double)choice.Ore / 100, (double)choice.Ice / 100, (double)choice.MoonOre / 100, (double)choice.Other / 100, (double)choice.Gas / 100));
            case YieldSource.Character:
                await using (var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
                    return await CharacterAsync(db, choice, ct).ConfigureAwait(false);
            default:
                return Best(YieldProblem.None);
        }
    }

    private static YieldSet Best(YieldProblem problem, string? characterName = null) =>
        new(YieldSource.Max, problem, characterName, null, Lines(MaxOre, MaxOre, MaxOre, MaxOther, MaxGas));

    private static List<YieldLine> Lines(double ore, double ice, double moonOre, double other, double gas) =>
    [
        new(YieldKind.Ore, null, null, ore), new(YieldKind.Ice, null, null, ice), new(YieldKind.MoonOre, null, null, moonOre),
        new(YieldKind.Other, null, null, other), new(YieldKind.Gas, null, null, gas),
    ];

    private static async Task<YieldSet> CharacterAsync(AppDbContext db, YieldChoice choice, CancellationToken ct)
    {
        var name = await db.Characters.AsNoTracking().Where(c => c.Id == choice.CharacterId)
            .Select(c => c.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (name is null) return Best(YieldProblem.NoCharacter);
        if (!await db.EsiSkills.AsNoTracking().AnyAsync(s => s.CharacterId == choice.CharacterId, ct).ConfigureAwait(false))
            return Best(YieldProblem.NoSkills, name);
        if (await PlaceAsync(db, choice.Facility, ct).ConfigureAwait(false) is not { } place) return Best(YieldProblem.NoFacility, name);

        var levels  = await SkillLevels.LoadAsync(db, choice.CharacterId, ct).ConfigureAwait(false);
        var implant = await ImplantAsync(db, choice, ct).ConfigureAwait(false);
        double Skill(int? id, double perLevel) => 1 + perLevel * (id is { } s ? levels.GetValueOrDefault(s) : 0);
        double Ore(YieldKind kind, int? skill) => Math.Min(1,
            place.Bases[kind] * Skill(ReprocessingSkill, 0.03) * Skill(EfficiencySkill, 0.02) * Skill(skill, 0.02) * (1 + implant));

        var ores = await (from t in db.SdeTypes.AsNoTracking()
                          join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                          where g.CategoryId == AsteroidCategoryId
                          select new
                          {
                              t.TypeId, t.GroupId, t.Published,
                              Skill = db.SdeTypeDogmaAttributes.Where(a => a.TypeId == t.TypeId && a.AttributeId == OreSkillAttribute)
                                        .Select(a => (double?)a.Value).FirstOrDefault(),
                          }).ToListAsync(ct).ConfigureAwait(false);
        var byOre = ores.Select(o => (o.TypeId, o.Published, Kind: KindOf(o.GroupId, AsteroidCategoryId), Skill: (int?)o.Skill)).ToList();
        var names = await db.TypeNamesAsync([.. byOre.Where(o => o.Skill is not null).Select(o => o.Skill!.Value).Distinct()], ct).ConfigureAwait(false);

        // One line for each skill an ore needs, and for a kind of ore with none known.
        var lines = byOre.Where(o => o.Published && o.Skill is not null)
            .Select(o => (o.Kind, o.Skill)).Distinct()
            .Select(k => new YieldLine(k.Kind, k.Skill, names.GetValueOrDefault(k.Skill!.Value), Ore(k.Kind, k.Skill)))
            .OrderBy(l => l.Kind).ThenBy(l => l.SkillName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var kind in new[] { YieldKind.Ore, YieldKind.Ice, YieldKind.MoonOre })
            if (lines.All(l => l.Kind != kind)) lines.Add(new YieldLine(kind, null, null, Ore(kind, null)));
        lines.Add(new YieldLine(YieldKind.Other, null, null, Math.Min(1, place.OtherBase * Skill(ScrapmetalSkill, 0.02))));
        lines.Add(new YieldLine(YieldKind.Gas, null, null, Math.Min(1, place.GasBase + 0.01 * levels.GetValueOrDefault(GasSkill))));

        return new YieldSet(YieldSource.Character, YieldProblem.None, name, place.Facility, lines)
        {
            ByType = byOre.ToDictionary(o => o.TypeId, o => Ore(o.Kind, o.Skill)),
        };
    }

    /// <summary>What a place gives before any skill: each ore by its kind, everything else, and gas.</summary>
    private sealed record Place(YieldFacility Facility, Dictionary<YieldKind, double> Bases, double OtherBase, double GasBase);

    private static async Task<Place?> PlaceAsync(AppDbContext db, string? key, CancellationToken ct)
    {
        if (YieldFacility.NpcBaseOf(key) is { } npc)
            // ⚠️ A station can't decompress gas at all, so gas is counted at a structure with no bonus for it.
            return new Place(new YieldFacility(key!, null, null, npc),
                new() { [YieldKind.Ore] = npc, [YieldKind.Ice] = npc, [YieldKind.MoonOre] = npc }, npc, GasBase);

        if (YieldFacility.StructureIdOf(key) is not { } id) return null;
        var s = await db.IndyStructures.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (s is null || !RefineryKeys.Contains(s.StructureTypeKey)) return null;

        var park   = await db.IndyParks.AsNoTracking().Where(p => p.Id == s.ParkId).Select(p => p.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var hull   = IndyBulkAddService.TypeIdForKey(s.StructureTypeKey);
        var fitted = await db.IndyStructureRigs.AsNoTracking().Where(r => r.StructureId == id && r.RigTypeId != 0)
            .Select(r => r.RigTypeId).ToListAsync(ct).ConfigureAwait(false);
        var types  = fitted.Append(hull).Distinct().ToList();
        var attributes = (await db.SdeTypeDogmaAttributes.AsNoTracking().Where(a => types.Contains(a.TypeId))
                .Select(a => new { a.TypeId, a.AttributeId, a.Value }).ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(a => (a.TypeId, a.AttributeId), a => a.Value);
        var groups = await db.SdeTypes.AsNoTracking().Where(t => fitted.Contains(t.TypeId))
            .ToDictionaryAsync(t => t.TypeId, t => t.GroupId, ct).ConfigureAwait(false);

        // The security bonus is the rig's, so a structure without one that suits the ore has none.
        var security = s.SecurityClass switch
        {
            "highsec" => HighSecAttribute,
            "lowsec"  => LowSecAttribute,
            _         => NullSecAttribute,
        };
        var hullBonus = 1 + attributes.GetValueOrDefault((hull, HullYieldAttribute)) / 100;
        double Base(YieldKind kind) => hullBonus * fitted
            .Where(r => RigKinds.GetValueOrDefault(groups.GetValueOrDefault(r))?.Contains(kind) == true)
            .Select(r => attributes.GetValueOrDefault((r, BaseYieldAttribute), StructureBase) * attributes.GetValueOrDefault((r, security), 1))
            .Append(StructureBase).Max();

        return new Place(new YieldFacility(key!, s.DisplayName, park, null),
            new() { [YieldKind.Ore] = Base(YieldKind.Ore), [YieldKind.Ice] = Base(YieldKind.Ice), [YieldKind.MoonOre] = Base(YieldKind.MoonOre) },
            StructureBase, GasBase + attributes.GetValueOrDefault((hull, HullGasAttribute)));
    }

    private static async Task<double> ImplantAsync(AppDbContext db, YieldChoice choice, CancellationToken ct) => choice.Implant switch
    {
        ReprocessingImplant.None  => 0,
        ReprocessingImplant.Rx801 => 0.01,
        ReprocessingImplant.Rx802 => 0.02,
        ReprocessingImplant.Rx804 => 0.04,
        _ => (await (from i in db.EsiImplants.AsNoTracking()
                     join a in db.SdeTypeDogmaAttributes.AsNoTracking() on i.TypeId equals a.TypeId
                     where i.CharacterId == choice.CharacterId && a.AttributeId == ImplantBonusAttribute
                     select (double?)a.Value).MaxAsync(ct).ConfigureAwait(false) ?? 0) / 100,
    };
}
