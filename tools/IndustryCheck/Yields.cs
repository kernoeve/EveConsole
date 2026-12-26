using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Checks;

/// <summary>
/// The reprocessing yields: the best ones as they come, percentages typed in, and a character's at a refinery and at an NPC
/// station, with a rig that doesn't suit the ore, an implant picked instead of the one plugged in, and what is missing said.
/// Then the stored values, worked out again when the yields change and only then, with the days before left as they were.
/// </summary>
static class YieldChecks
{
    private const int Ore = 910_800, Ice = 910_801, MoonOre = 910_802, PlainOre = 910_803, Gas = 910_804, RawGas = 910_805;
    private const int OreGroup = 910_810, IceGroup = 465, MoonGroup = 1884, GasGroup = 4168;
    private const int OreSkill = 60377, IceSkill = 18025, MoonSkill = 46152;
    private const int Reprocessing = 3385, Efficiency = 3389, Scrapmetal = 12196, GasSkill = 62452;
    private const int Tatara = 35836, Athanor = 35835, LargeRig = 46640, IceRig = 46635, Rx802 = 27169;
    private const int Refinery = 910, IceRefinery = 911;
    private const string OldDay = "2026-11-01";

    private static readonly YieldChoice Best = new(YieldSource.Max, 90.63m, 90.63m, 90.63m, 55m, 95m, 0, null, ReprocessingImplant.Current);

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(Seed);
        var yields = w.Get<ReprocessingYields>();

        await FixedAsync(yields);
        await CharacterAsync(yields, w);
        await MissingAsync(yields, w);
        await StoredAsync(yields, w);
    }

    private static void Seed(Seed s)
    {
        s.Db.SdeCategories.Add(new SdeCategory { CategoryId = 25, Name = "Asteroid", Published = true });
        void Group(int id, int category, string name) => s.Db.SdeGroups.Add(new SdeGroup { GroupId = id, CategoryId = category, Name = name, Published = true });
        Group(OreGroup, 25, "Test Ore Group"); Group(IceGroup, 25, "Ice"); Group(MoonGroup, 25, "Moon Ore"); Group(GasGroup, 2, "Compressed Gas");
        Group(1942, 66, "Ice Rig"); Group(1944, 66, "Large Rig");
        void Type(int id, int group, string name, int portion = 1) =>
            s.Db.SdeTypes.Add(new SdeType { TypeId = id, GroupId = group, Name = name, Volume = 1, Published = true, PortionSize = portion });
        Type(Ore, OreGroup, "Test Ore", 100); Type(PlainOre, OreGroup, "Test Plain Ore", 100); Type(Ice, IceGroup, "Test Ice"); Type(MoonOre, MoonGroup, "Test Moon Ore", 100);
        Type(Gas, GasGroup, "Compressed Test Gas"); Type(RawGas, 910_811, "Test Gas");
        Type(LargeRig, 1944, "Large Rig II"); Type(IceRig, 1942, "Ice Rig I");
        Type(OreSkill, 910_812, "Ore Skill"); Type(IceSkill, 910_812, "Ice Skill"); Type(MoonSkill, 910_812, "Moon Skill");
        void Attribute(int type, int attribute, double value) =>
            s.Db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = type, AttributeId = attribute, Value = value });
        Attribute(Ore, 790, OreSkill); Attribute(Ice, 790, IceSkill); Attribute(MoonOre, 790, MoonSkill);
        foreach (var (rig, yield) in new[] { (LargeRig, 0.53), (IceRig, 0.51) })
        {
            Attribute(rig, 717, yield); Attribute(rig, 2355, 1); Attribute(rig, 2356, 1.06); Attribute(rig, 2357, 1.12);
        }
        Attribute(Tatara, 2722, 5.5); Attribute(Tatara, 3261, 0.10);
        Attribute(Athanor, 2722, 2);  Attribute(Athanor, 3261, 0.04);
        Attribute(Rx802, 379, 2);
        s.Db.SdeTypeMaterials.Add(new SdeTypeMaterial { TypeId = Ore, MaterialTypeId = Map.MinA, Quantity = 400 });
        s.Db.SdeTypeMaterials.Add(new SdeTypeMaterial { TypeId = Gas, MaterialTypeId = RawGas, Quantity = 1 });

        void Structure(int id, string key, string security, int rig)
        {
            s.Db.IndyStructures.Add(new IndyStructure { Id = id, ParkId = 1, DisplayName = $"Refinery {id}", StructureTypeKey = key, SecurityClass = security });
            s.Db.IndyStructureRigs.Add(new IndyStructureRig { Id = id, StructureId = id, SlotIndex = 0, RigTypeId = rig });
        }
        Structure(Refinery, "tatara", "nullsec", LargeRig);
        Structure(IceRefinery, "athanor", "lowsec", IceRig);
        s.Db.SdeStations.Add(new SdeStation { StationId = 60_910_099, SolarSystemId = Map.SysHub, Name = "Poor Plant", ReprocessingEfficiency = 0.3 });

        s.Skill(Map.PilotB, Reprocessing, 4); s.Skill(Map.PilotB, Efficiency, 3); s.Skill(Map.PilotB, OreSkill, 2);
        s.Skill(Map.PilotB, Scrapmetal, 4);   s.Skill(Map.PilotB, GasSkill, 3);
        s.Db.EsiImplants.Add(new StoredImplant { CharacterId = Map.PilotB, TypeId = Rx802 });
        s.Db.TypePriceSnapshots.Add(new TypePriceSnapshot { TypeId = Ore, Date = OldDay, ReprocessValue = 123 });
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;
    private static double OfOre(YieldSet y, int type = Ore) => y.For(type, OreGroup, 25);
    private static YieldChoice Of(long pilot, string? facility, ReprocessingImplant implant = ReprocessingImplant.None) =>
        Best with { Source = YieldSource.Character, CharacterId = pilot, Facility = facility, Implant = implant };

    private static async Task FixedAsync(ReprocessingYields yields)
    {
        var max = await yields.LoadAsync();
        Check("yields: the setting until something else is chosen", yields.Choice == Best, yields.Choice.ToString());
        Check("yields: the best ones until something else is chosen",
            max is { Source: YieldSource.Max, Problem: YieldProblem.None }
            && Near(OfOre(max), 0.9063) && Near(max.For(Ice, IceGroup, 25), 0.9063) && Near(max.For(MoonOre, MoonGroup, 25), 0.9063)
            && Near(max.For(Map.ModI, 910_999, 7), 0.55) && Near(max.For(Gas, GasGroup, 2), 0.95),
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{max.Source} {max.Problem} {OfOre(max):R} {max.For(Ice, IceGroup, 25):R} {max.For(MoonOre, MoonGroup, 25):R} {max.For(Map.ModI, 910_999, 7):R} {max.For(Gas, GasGroup, 2):R}"));

        await yields.SaveAsync(Best with { Source = YieldSource.Fixed, Ore = 70, Ice = 71, MoonOre = 72, Other = 50.5m, Gas = 190 });
        var set = await yields.LoadAsync();
        Check("yields: the percentages typed in, each to its own kind, none over 100",
            set.Source == YieldSource.Fixed && Near(OfOre(set), 0.70) && Near(set.For(Ice, IceGroup, 25), 0.71) && Near(set.For(MoonOre, MoonGroup, 25), 0.72)
            && Near(set.For(Map.ModI, 910_999, 7), 0.505) && Near(set.For(Gas, GasGroup, 2), 1), set.Signature);
        await yields.SaveAsync(Best);
    }

    private static async Task CharacterAsync(ReprocessingYields yields, World w)
    {
        var options = await yields.OptionsAsync();
        Check("yields: the parks' refineries to pick from, then the NPC stations by what they give",
            options.Facilities.Select(f => f.Key).Contains("park:910") && options.Facilities[^1] is { Key: "npc:0.3", NpcBaseYield: 0.3 }
            && options.Characters.Select(c => c.Name).SequenceEqual(["Pilot A", "Pilot B"]), string.Join(", ", options.Facilities.Select(f => f.Key)));

        // Tatara, T2 rig, null: .53 × 1.12 × 1.055. Reprocessing IV × 1.12, Efficiency III × 1.06, and the ore's own II × 1.04.
        var tatara = 0.53 * 1.12 * 1.055 * 1.12 * 1.06;
        var y = await yields.LoadAsync(Of(Map.PilotB, "park:910"));
        Check("yields: a character's ore, by the ore's own skill", y.Source == YieldSource.Character && Near(OfOre(y), tatara * 1.04), $"{OfOre(y)}");
        Check("yields: an ore whose skill they lack, and one with no skill of its own",
            Near(y.For(Ice, IceGroup, 25), tatara) && Near(y.For(MoonOre, MoonGroup, 25), tatara) && Near(OfOre(y, PlainOre), tatara), y.Signature);
        Check("yields: other items by Scrapmetal Processing alone", Near(y.Of(YieldKind.Other), 0.5 * 1.08), y.Signature);
        Check("yields: gas from the structure and its own skill", Near(y.Of(YieldKind.Gas), 0.80 + 0.10 + 0.03), y.Signature);
        Check("yields: whose and where they are", y is { CharacterName: "Pilot B", Facility.Name: "Refinery 910" } && y.Lines.Count(l => l.SkillTypeId is not null) == 3, y.Signature);

        var worn    = await yields.LoadAsync(Of(Map.PilotB, "park:910", ReprocessingImplant.Current));
        var instead = await yields.LoadAsync(Of(Map.PilotB, "park:910", ReprocessingImplant.Rx804));
        Check("yields: the implant they have in", Near(OfOre(worn), tatara * 1.04 * 1.02), $"{OfOre(worn)}");
        Check("yields: another one picked instead, which gas and modules don't feel",
            Near(OfOre(instead), tatara * 1.04 * 1.04) && Near(instead.Of(YieldKind.Gas), 0.93) && Near(instead.Of(YieldKind.Other), 0.54), instead.Signature);

        // Athanor in low sec with an ice rig: the ore gets neither the rig nor the security, which is the rig's.
        var ice = await yields.LoadAsync(Of(Map.PilotB, "park:911"));
        Check("yields: a rig that doesn't suit the ore does nothing for it", Near(OfOre(ice), 0.50 * 1.02 * 1.12 * 1.06 * 1.04), $"{OfOre(ice)}");
        Check("yields: and helps the kind it is for", Near(ice.For(Ice, IceGroup, 25), 0.51 * 1.06 * 1.02 * 1.12 * 1.06), ice.Signature);
        Check("yields: gas at the smaller refinery", Near(ice.Of(YieldKind.Gas), 0.80 + 0.04 + 0.03), ice.Signature);

        var npc = await yields.LoadAsync(Of(Map.PilotB, "npc:0.3"));
        Check("yields: an NPC station's own base, for ore and for the rest",
            Near(OfOre(npc), 0.3 * 1.12 * 1.06 * 1.04) && Near(npc.Of(YieldKind.Other), 0.3 * 1.08) && Near(npc.Of(YieldKind.Gas), 0.83), npc.Signature);

        // Everything at its best comes to the figure the app has always used.
        await using (var db = w.Factory.CreateDbContext())
        {
            await db.EsiSkills.Where(k => k.CharacterId == Map.PilotA).ExecuteDeleteAsync();
            foreach (var skill in new[] { Reprocessing, Efficiency, OreSkill, Scrapmetal, GasSkill })
                db.EsiSkills.Add(new StoredSkill { CharacterId = Map.PilotA, SkillId = skill, TrainedSkillLevel = 5, ActiveSkillLevel = 5 });
            await db.SaveChangesAsync();
        }
        var top = await yields.LoadAsync(Of(Map.PilotA, "park:910", ReprocessingImplant.Rx804));
        Check("yields: everything at its best is the best there is",
            Math.Round(OfOre(top), 4) == ReprocessingYields.MaxOre && Near(top.Of(YieldKind.Other), ReprocessingYields.MaxOther) && Near(top.Of(YieldKind.Gas), ReprocessingYields.MaxGas), top.Signature);
    }

    private static async Task MissingAsync(ReprocessingYields yields, World w)
    {
        async Task<YieldSet> Asked(long pilot, string? facility) => await yields.LoadAsync(Of(pilot, facility));
        static bool BestFor(YieldSet y, YieldProblem why) => y.Problem == why && y.Source == YieldSource.Max && OfOre(y) == ReprocessingYields.MaxOre;

        Check("yields: nobody picked, so the best", BestFor(await Asked(1, "park:910"), YieldProblem.NoCharacter));
        Check("yields: no facility picked, so the best", BestFor(await Asked(Map.PilotB, null), YieldProblem.NoFacility));
        Check("yields: a facility since removed, so the best", BestFor(await Asked(Map.PilotB, "park:912"), YieldProblem.NoFacility));
        Check("yields: a structure that is no refinery, so the best", BestFor(await Asked(Map.PilotB, "park:1"), YieldProblem.NoFacility));
        await using (var db = w.Factory.CreateDbContext())
        {
            db.Characters.Add(new Character { Id = 90_910_009, Name = "Pilot New", CorporationId = Map.OwnCorp });
            await db.SaveChangesAsync();
        }
        var fresh = await Asked(90_910_009, "park:910");
        Check("yields: skills not fetched yet, so the best", BestFor(fresh, YieldProblem.NoSkills) && fresh.CharacterName == "Pilot New");
    }

    private static async Task StoredAsync(ReprocessingYields yields, World w)
    {
        var errors  = w.Get<AppErrorLogger>();
        var history = new TypePriceHistoryService(w.Factory, yields, errors);
        var values  = new ReprocessingValueService(w.Get<IServiceScopeFactory>(), yields, history, errors);
        async Task<double> Stored()
        {
            await using var db = w.Factory.CreateDbContext();
            return await db.ReprocessingItemValues.AsNoTracking().Where(v => v.TypeId == Ore).Select(v => v.Value).FirstOrDefaultAsync();
        }

        await values.RecalculateAllAsync();
        var best = await Stored();
        await values.FollowYieldsAsync();
        Check("stored values: at the best yields", best > 0 && await Stored() == best, $"{best}");

        await yields.SaveAsync(Best with { Source = YieldSource.Fixed, Ore = 45.315m });
        await values.RecalculateForYieldsAsync();
        await using (var db = w.Factory.CreateDbContext())
        {
            var days = await db.TypePriceSnapshots.AsNoTracking().Where(t => t.TypeId == Ore).ToDictionaryAsync(t => t.Date, t => t.ReprocessValue);
            Check("stored values: half the yield is half the value, today's too, and the days before stay",
                Near(await Stored(), best / 2) && days[OldDay] == 123 && days.Count == 2 && Near(days.Single(d => d.Key != OldDay).Value ?? 0, best / 2),
                $"{await Stored()} of {best}; {string.Join(", ", days)}");
        }
        var subs = await w.Get<MaterialSubstitutionService>().LoadAsync();
        Check("worklist: ore counts as the minerals it gives at those yields, gas as its gas",
            Near(subs[Map.MinA].Single(x => x.SourceTypeId == Ore).Yield, 0.45315) && Near(subs[RawGas].Single(x => x.SourceTypeId == Gas).Yield, 0.95));

        // A skill trained: the values follow it. Nothing changed: they aren't worked out again.
        await yields.SaveAsync(Of(Map.PilotB, "park:910"));
        await values.FollowYieldsAsync();
        var before = await Stored();
        await using (var db = w.Factory.CreateDbContext())
            await db.ReprocessingItemValues.Where(v => v.TypeId == Ore).ExecuteUpdateAsync(s => s.SetProperty(v => v.Value, 1.0));
        await values.FollowYieldsAsync();
        Check("stored values: left alone while the character's yields are the same", await Stored() == 1 && before > 1, $"{before}");
        await using (var db = w.Factory.CreateDbContext())
            await db.EsiSkills.Where(k => k.CharacterId == Map.PilotB && k.SkillId == OreSkill).ExecuteUpdateAsync(s => s.SetProperty(k => k.ActiveSkillLevel, 5));
        await values.FollowYieldsAsync();
        Check("stored values: worked out again when a skill is trained", Near(await Stored(), before / 1.04 * 1.10), $"{before} -> {await Stored()}");
        await yields.SaveAsync(Best);
    }
}
