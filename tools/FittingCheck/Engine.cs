using EveConsole.Services.Fitting;
using static EveConsole.Tools.FittingCheck.Checks;
using static EveConsole.Tools.FittingCheck.World;
using S = EveConsole.Tools.FittingCheck.Sde;

namespace EveConsole.Tools.FittingCheck;

/// <summary>
/// The engine's rules, each on a fit whose figure is worked by hand: the operations and their
/// order, the stacking penalty, which effects run in which module state, skills, hull bonuses,
/// charges, implants and boosters, modes, subsystems, clamped attributes, fleet buffs, and the
/// effects computed in code rather than read from modifiers.
/// </summary>
internal static class EngineChecks
{
    /// <summary>The second penalized modifier keeps this share of its effect.</summary>
    public static readonly double Second = Math.Exp(-1 / 7.1289);

    public static async Task RunAsync(World w)
    {
        await DataAsync(w);
        await OperationsAsync(w);
        await PenaltyAsync(w);
        await StatesAsync(w);
        await SkillsAndBonusesAsync(w);
        await ModesAndSubsystemsAsync(w);
        await BuffsAsync(w);
        await HandlersAsync(w);
        await AdaptiveAsync(w);
    }

    // ── What is loaded ─────────────────────────────────────────────────────────────────────────
    private static async Task DataAsync(World w)
    {
        var d = w.Data;
        Equal("data: the SDE build", 4242, d.SdeBuild);
        Equal("data: published skills only, every one", 5, d.SkillTypeIds.Count);
        Equal("data: an attribute by name", DogmaData.AttrMass, d.AttrId("mass"));
        Check("data: an attribute the SDE lacks is null", d.Attribute("noSuchAttribute") is null);
        try { d.AttrId("noSuchAttribute"); Fail("data: AttrId of an unknown attribute", "did not throw"); }
        catch (KeyNotFoundException) { Check("data: AttrId of an unknown attribute throws", true); }
        try { d.Type(1); Fail("data: a type not loaded", "did not throw"); }
        catch (InvalidOperationException) { Check("data: a type not loaded throws", true); }

        Check("data: fleet buffs with a known operation", d.Dbuffs.ContainsKey(S.BuffShield) && d.Dbuffs.ContainsKey(S.BuffResist) && d.Dbuffs.ContainsKey(S.BuffRof));
        Check("data: a buff with an operation nobody knows is left out", !d.Dbuffs.ContainsKey(S.BuffBroken));
        if (d.Dbuffs.TryGetValue(S.BuffResist, out var resist))
        {
            Check("data: a resistance buff is the smallest value, shown inverted", !resist.Maximum && resist.Inverted && !resist.Hidden);
            Equal("data: a buff's operation", 6, resist.Operation);
            Equal("data: a buff's name shows as the SDE has it", "Test Shield Resistance", resist.DisplayName);
        }
        Check("data: a hidden buff", d.Dbuffs.TryGetValue(S.BuffRof, out var rof) && rof.Hidden && rof.Modifiers.Count == 4);

        Equal("data: the strategic hull's subsystem positions (published subsystems only)", 2, d.SubsystemPositions.GetValueOrDefault(S.Strategic));
        Check("data: fighter slots from the game's tables", d.FighterSlots.TryGetValue(S.Fighter, out var slots) && slots.Count == 3
            && slots[2].ChargeCount == 3 && slots[2].RearmSeconds == 10 && slots[2].NotInHighSec);

        var names = await d.FindTypesByNameAsync(["test railgun", "Testschienenkanone", "  ", "No Such Thing", "Testbed Cruiser"]);
        Equal("data: a name in any case", S.Gun, names.GetValueOrDefault("Test Railgun"));
        Equal("data: a name in another of the client's languages", S.Gun, names.GetValueOrDefault("Testschienenkanone"));
        Check("data: a name nobody knows is not found", !names.ContainsKey("No Such Thing") && names.Count == 3);
        Equal("data: no names, nothing found", 0, (await d.FindTypesByNameAsync([])).Count);

        Same("data: a hull's modes, in the SDE's order", [S.DefenseMode, S.SharpMode], await d.ModesForAsync(S.Destroyer));
        Equal("data: a hull without modes", 0, (await d.ModesForAsync(S.Hull)).Count);

        await d.LoadTypesAsync([S.Portal, S.Oddity, S.Gun, S.Hull, S.Slug]);
        Equal("data: no default effect, one cycling effect: that one", d.EffectsByName["jumpPortalGeneration"].Id, d.Type(S.Portal).DefaultEffectId);
        Check("data: no cycling effect, no default", d.Type(S.Oddity).DefaultEffectId is null);
        Check("data: the skills a type requires", d.Type(S.Gun).Requires(S.SkGunnery) && !d.Type(S.Gun).Requires(S.SkMissiles));
        Equal("data: mass from the type row", 10_000_000d, d.Type(S.Hull).Attr(DogmaData.AttrMass));
        Equal("data: volume from the type row", 0.01, d.Type(S.Slug).Attr(DogmaData.AttrVolume));
        Equal("data: no radius when the row has none", (double?)null, d.Type(S.Slug).Attr(DogmaData.AttrRadius));
    }

    // ── Operations ─────────────────────────────────────────────────────────────────────────────
    private static async Task OperationsAsync(World w)
    {
        var (bare, _) = await w.RunAsync(Fit(S.Hull));
        Equal("operations: a value above its limit is held to it", 60d, bare.Value(bare.Ship, "testClamped"));
        Equal("operations: a value below its floor is raised to it", 5d, bare.Value(bare.Ship, "testFloored"));
        Equal("operations: an attribute the SDE lacks is 0", 0d, bare.Value(bare.Ship, "noSuchAttribute"));
        Equal("operations: an attribute the type lacks takes its default", 1d, bare.Value(bare.Ship, "remoteRepairImpedance"));

        var (e, s) = await w.RunAsync(Fit(S.Hull, Online(S.Oddity)));
        Equal("operations: ModSub", 500d, e.Value(e.Ship, "hp"));
        Equal("operations: PostDiv", 0.25, e.Value(e.Ship, "agility"));
        Equal("operations: PreAssign", 5d, s.WarpSpeed);
        Equal("operations: PostAssign wins over everything", 400d, s.ScanResolution);
        Equal("operations: PreDiv", 25_000d, s.TargetRange);
        Equal("operations: PreMul then the limit", 100d, e.Value(e.Ship, "testClamped"));
        Equal("operations: PreMul above the floor", 8d, e.Value(e.Ship, "testFloored"));
        Equal("operations: projected and unknown modifiers change nothing on the fit", 250d, s.MaxVelocity);
        Equal("operations: the base value ignores modifiers", 600d, e.BaseValue(e.Ship, w.Data.AttrId("hp")));
        Equal("operations: an item names its kind and type", "Ship Testbed Cruiser", e.Ship.ToString());
    }

    // ── The stacking penalty ───────────────────────────────────────────────────────────────────
    private static async Task PenaltyAsync(World w)
    {
        Near("penalty: one bonus is free", 1.1, DogmaEngine.PenaltyMultiplier([1.1]));
        Near("penalty: the second keeps e^-(1/7.1289)", 1.1 * (1 + 0.1 * Second), DogmaEngine.PenaltyMultiplier([1.1, 1.1]));
        Near("penalty: strongest first", 1.2 * (1 + 0.1 * Second), DogmaEngine.PenaltyMultiplier([1.1, 1.2]));
        Near("penalty: the third keeps e^-(4/7.1289)", 1.1 * (1 + 0.1 * Second) * (1 + 0.1 * Math.Exp(-4 / 7.1289)), DogmaEngine.PenaltyMultiplier([1.1, 1.1, 1.1]));
        Near("penalty: bonuses and penalties are penalized apart", 1.1 * 0.5, DogmaEngine.PenaltyMultiplier([1.1, 0.5]));
        Equal("penalty: a modifier's group is its operation", "6", DogmaEngine.DefaultPenaltyGroup(6));

        // Two shield hardeners: −50% each on kinetic, the second penalized.
        var (e, s) = await w.RunAsync(Fit(S.Hull, On(S.Hardener), On(S.Hardener)));
        Near("penalty: two hardeners", 0.6 * 0.5 * (1 - 0.5 * Second), s.Shield.KineticResonance);
        // Two speed rigs, two heat sinks: the same, on speed and on damage.
        (_, s) = await w.RunAsync(Fit(S.Hull, Online(S.Rig), Online(S.Rig)));
        Near("penalty: two rigs", 250 * 1.1 * (1 + 0.1 * Second), s.MaxVelocity);
        // A skill, a hull bonus, an implant and a booster are never penalized.
        var fit = Fit(S.Hull, Online(S.Rig));
        fit.Implants.Add(S.Implant);
        fit.Boosters.Add(S.Booster);
        (_, s) = await w.RunAsync(fit);
        Near("penalty: skill, rig, implant and booster all in full", 200 * 1.25 * 1.1 * 1.05 * 1.1, s.MaxVelocity);
        _ = e;
    }

    // ── States ─────────────────────────────────────────────────────────────────────────────────
    private static async Task StatesAsync(World w)
    {
        // The membrane's resistances are an online effect: offline it does nothing.
        var (_, on) = await w.RunAsync(Fit(S.Hull, Online(S.Eanm)));
        var (_, off) = await w.RunAsync(Fit(S.Hull, Off(S.Eanm)));
        Near("states: an online effect runs online", 0.5 * 0.8, on.Armor.EmResonance);
        Near("states: and not offline", 0.5, off.Armor.EmResonance);
        Equal("states: an offline module uses no CPU", 0d, off.CpuUsed);
        Near("states: CPU kept to two decimals", 30.46, on.CpuUsed);

        // The hardener's effect is active: online it does nothing.
        var (_, hOnline) = await w.RunAsync(Fit(S.Hull, Online(S.Hardener)));
        var (_, hActive) = await w.RunAsync(Fit(S.Hull, On(S.Hardener)));
        Near("states: an active effect waits for the module to run", 0.6, hOnline.Shield.KineticResonance);
        Near("states: and runs when it does", 0.3, hActive.Shield.KineticResonance);

        // The afterburner's overload effect: +50% speed factor, overheated only.
        var (eHot, sHot) = await w.RunAsync(Fit(S.Hull, Hot(S.Afterburner)));
        Near("states: an overload effect runs overheated", 150, eHot.Value(eHot.Modules[0], "speedFactor"));
        Near("states: overheated speed", 250 * (1 + 1.5 * 10.0 / 15), sHot.MaxVelocity);
        var (eOn, _) = await w.RunAsync(Fit(S.Hull, On(S.Afterburner)));
        Near("states: and not when merely active", 100, eOn.Value(eOn.Modules[0], "speedFactor"));

        // A charge follows its holder: loaded in an offline gun it does nothing to the gun.
        var (eLoaded, _) = await w.RunAsync(Fit(S.Hull, Online(S.Gun, S.Slug)));
        var (eUnheld, _) = await w.RunAsync(Fit(S.Hull, Off(S.Gun, S.Slug)));
        Near("states: a charge's effect on its holder (otherID)", 30_000, eLoaded.Value(eLoaded.Modules[0], "maxRange"));
        Near("states: none while the holder is offline", 20_000, eUnheld.Value(eUnheld.Modules[0], "maxRange"));
        Check("states: the charge is on the module, and the module holds it", eLoaded.Charges.Count == 1 && eLoaded.Modules[0].Charge == eLoaded.Charges[0]
            && eLoaded.Charges[0].Holder == eLoaded.Modules[0]);
        var (eNoCharge, _) = await w.RunAsync(Fit(S.Hull, Online(S.Gun, 1)));
        Check("states: a charge the data does not know is not loaded", eNoCharge.Charges.Count == 0);

        // The rule itself, for each kind and category.
        var module = eLoaded.Modules[0];
        Check("states: a module's passive effect always runs", DogmaEngine.Runs(module, 0));
        Check("states: an online module's online effect runs", DogmaEngine.Runs(module, 4));
        Check("states: an online module's active and targeted effects do not", !DogmaEngine.Runs(module, 1) && !DogmaEngine.Runs(module, 2));
        Check("states: nor its overload effect", !DogmaEngine.Runs(module, 5));
        Check("states: an unknown category never runs on a module", !DogmaEngine.Runs(module, 3));
        Check("states: a charge in an online holder: passive yes, active no", DogmaEngine.Runs(eLoaded.Charges[0], 0) && !DogmaEngine.Runs(eLoaded.Charges[0], 1));
        Check("states: a charge's other categories never run", !DogmaEngine.Runs(eLoaded.Charges[0], 5));
        Check("states: a ship's passive and online effects run, active do not", DogmaEngine.Runs(eLoaded.Ship, 0) && DogmaEngine.Runs(eLoaded.Ship, 4) && !DogmaEngine.Runs(eLoaded.Ship, 1));

        // A rig and a subsystem are always online, whatever the fit says.
        var (eRig, _) = await w.RunAsync(Fit(S.Hull, Off(S.Rig)));
        Check("states: a rig is a rig, and online", eRig.Modules[0].Kind == DogmaItemKind.Rig && eRig.Modules[0].State == ModuleState.Online);
    }

    // ── Skills and bonuses ─────────────────────────────────────────────────────────────────────
    private static async Task SkillsAndBonusesAsync(World w)
    {
        // The gun's damage: 2 × the hull's +5% (unpenalized) × two heat sinks' 1.1 (penalized).
        var (e, s) = await w.RunAsync(Fit(S.Hull, On(S.Gun, S.Slug), Online(S.HeatSink), Online(S.HeatSink)));
        Near("bonuses: hull bonus and heat sinks", 2 * 1.05 * 1.1 * (1 + 0.1 * Second), e.Value(e.Modules[0], "damageMultiplier"));
        // Rate of fire: −2% a level, at level 5 −10%, from a skill that scales its own bonus.
        Near("bonuses: a skill's bonus by its level", 4500, e.Value(e.Modules[0], "speed"));
        Near("bonuses: the skill's bonus itself", -10, e.Value(e.Skills.First(k => k.Type.Id == S.SkGunnery), "rofBonus"));
        // Untrained: no rate of fire bonus, and no speed bonus.
        var none = new SkillSet("None", new Dictionary<int, int>());
        (e, s) = await w.RunAsync(Fit(S.Hull, On(S.Gun, S.Slug)), none);
        Near("bonuses: no skills, no rate of fire bonus", 5000, e.Value(e.Modules[0], "speed"));
        Near("bonuses: no skills, no speed bonus", 200, s.MaxVelocity);
        Check("bonuses: an untrained pilot has no skill items", e.Skills.Count == 0);
        var some = new SkillSet("Some", new Dictionary<int, int> { [S.SkNav] = 3, [S.SkGunnery] = 0, [999_999] = 5 });
        (e, s) = await w.RunAsync(Fit(S.Hull), some);
        Near("bonuses: a skill at level 3", 200 * 1.15, s.MaxVelocity);
        Equal("bonuses: untrained and unknown skills are not items", 1, e.Skills.Count);
        Equal("bonuses: the skill set's name", "Some", e.SkillSet.Name);
        Equal("bonuses: All 5's name", "All 5", w.All5.Name);
        Equal("bonuses: a level", 3, some.Level(S.SkNav));

        // Missiles: +25% kinetic from the skill (a handler, no modifiers), +10% from the implant
        // (the pilot's, on charges requiring the skill), and the booster's −20% launcher cycle.
        var fit = Fit(S.Hull, On(S.Launcher, S.Missile));
        (e, s) = await w.RunAsync(fit);
        Near("bonuses: the missile skill on the charge", 125, e.Value(e.Charges[0], "kineticDamage"));
        fit.Implants.Add(S.Implant);
        fit.Boosters.Add(S.Booster);
        (e, s) = await w.RunAsync(fit);
        Near("bonuses: an implant on the pilot's missiles", 137.5, e.Value(e.Charges[0], "kineticDamage"));
        Near("bonuses: a booster on a group of modules", 8000, e.Value(e.Modules[0], "speed"));
        Near("bonuses: a booster on what the pilot holds (implants and boosters)", 0, e.Value(e.Implants[0], "testBoosterSeen"));
        Check("bonuses: implants and boosters are items of their own", e.Implants.Count == 1 && e.Boosters.Count == 1
            && e.Implants[0].Kind == DogmaItemKind.Implant && e.Boosters[0].Kind == DogmaItemKind.Booster);

        // Drones: +25% damage multiplier from the drone skill (a handler).
        var drones = Fit(S.Hull);
        drones.Drones.Add(new FitDrone(S.Drone, 5, 2));
        (e, _) = await w.RunAsync(drones);
        Near("bonuses: the drone skill on drones", 1.875, e.Value(e.Drones[0], "damageMultiplier"));
        Check("bonuses: a drone stack launched as asked, not more than it has", e.Drones[0].Count == 5 && e.Drones[0].ActiveCount == 2
            && e.DroneStacks.Count() == 1 && !e.Fighters.Any());
        drones.Drones[0] = new FitDrone(S.Drone, 2, 7);
        (e, _) = await w.RunAsync(drones);
        Equal("bonuses: launched is at most the stack", 2, e.Drones[0].ActiveCount);
    }

    // ── Modes and subsystems ───────────────────────────────────────────────────────────────────
    private static async Task ModesAndSubsystemsAsync(World w)
    {
        var fit = Fit(S.Destroyer);
        fit.ModeTypeId = S.DefenseMode;
        var (e, s) = await w.RunAsync(fit);
        Check("modes: the mode is an item of the fit", e.Mode is { Kind: DogmaItemKind.Mode } m && m.Type.Id == S.DefenseMode);
        Near("modes: the mode's bonus, in full", 30, s.Signature);
        fit.ModeTypeId = S.SharpMode;
        (_, s) = await w.RunAsync(fit);
        Near("modes: another mode", 120, s.Signature);
        fit.ModeTypeId = 1;
        (e, s) = await w.RunAsync(fit);
        Check("modes: a mode the data does not know is none", e.Mode is null);
        Near("modes: and changes nothing", 60, s.Signature);
        Same("modes: every type id of the fit", [S.Destroyer, 1], fit.AllTypeIds());

        // A strategic hull: the subsystems add slots and hardpoints; it holds two, not five.
        var t3 = Fit(S.Strategic, Online(S.SubA), Online(S.SubB));
        (e, s) = await w.RunAsync(t3);
        Equal("subsystems: high slots added", 3, s.Slots(FitSlot.High));
        Equal("subsystems: mid slots added", 2, s.Slots(FitSlot.Mid));
        Equal("subsystems: low slots added", 3, s.Slots(FitSlot.Low));
        Equal("subsystems: turret hardpoints added", 2, s.TurretHardpoints);
        Equal("subsystems: launcher hardpoints added", 1, s.LauncherHardpoints);
        Equal("subsystems: as many as it has positions, not its maxSubSystems", 2, s.Slots(FitSlot.Subsystem));
        Equal("subsystems: both fitted", 2, s.SlotsUsed(FitSlot.Subsystem));
        Check("subsystems: are subsystems", e.Modules.All(x => x.Kind == DogmaItemKind.Subsystem && x.Slot == FitSlot.Subsystem));
        (_, s) = await w.RunAsync(Fit(S.Hull));
        Equal("subsystems: a hull with no positions of its own takes none", 0, s.Slots(FitSlot.Subsystem));
    }

    // ── Fleet buffs ────────────────────────────────────────────────────────────────────────────
    private static async Task BuffsAsync(World w)
    {
        var (booster, _) = await w.RunAsync(Fit(S.Hull, On(S.Burst)));
        var sent = booster.OutgoingBuffs("Booster fit");
        Same("buffs: a running burst sends its buffs", [(S.BuffShield, 10d), (S.BuffResist, -10d)], sent.Select(b => (b.BuffId, b.Value)));
        Check("buffs: named after the fit that sends them", sent.All(b => b.From == "Booster fit"));
        var (idle, _) = await w.RunAsync(Fit(S.Hull, Online(S.Burst)));
        Equal("buffs: a burst that is not running sends nothing", 0, idle.OutgoingBuffs("Idle").Count);

        FleetBuff[] arriving =
        [
            new(S.BuffShield, 10, "A"), new(S.BuffShield, 25, "B"),
            new(S.BuffResist, -10, "A"), new(S.BuffResist, -20, "B"),
            new(S.BuffRof, -10, "C"), new(S.BuffBroken, 5, "D"), new(99, 1, "E"),
        ];
        var (e, s) = await w.RunAsync(Fit(S.Hull, On(S.Gun, S.Slug), On(S.Launcher, S.Missile)), buffs: arriving);
        Check("buffs: the strongest of each, from whoever sent it", e.Buffs.Count == 3
            && e.Buffs.Any(b => b.Buff.Id == S.BuffShield && b.Value == 25 && b.From == "B")
            && e.Buffs.Any(b => b.Buff.Id == S.BuffResist && b.Value == -20 && b.From == "B")
            && e.Buffs.Any(b => b.Buff.Id == S.BuffRof && b.Value == -10 && b.From == "C"));
        Near("buffs: on the ship (largest)", 1250, s.Shield.Hp);
        Near("buffs: on the ship (smallest)", 0.6 * 0.8, s.Shield.KineticResonance);
        Near("buffs: on modules requiring a skill", 5000 * 0.9 * 0.9, e.Value(e.Modules[0], "speed"));
        Near("buffs: on a group of modules", 10_000 * 0.9, e.Value(e.Modules[1], "speed"));

        // A buff is penalized with the fit's own modules on the same attribute.
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.Hardener)), buffs: [new(S.BuffResist, -50, "A")]);
        Near("buffs: penalized with a hardener", 0.6 * 0.5 * (1 - 0.5 * Second), s.Shield.KineticResonance);
    }

    // ── Effects computed in code ───────────────────────────────────────────────────────────────
    private static async Task HandlersAsync(World w)
    {
        // Propulsion: mass added first, then speed × (1 + factor% × thrust ÷ mass).
        var (e, s) = await w.RunAsync(Fit(S.Hull, On(S.Afterburner)));
        Near("propulsion: mass with an afterburner", 15_000_000, s.Mass);
        Near("propulsion: afterburner speed", 250 * (1 + 10.0 / 15), s.MaxVelocity);
        Near("propulsion: no bloom", 100, s.Signature);
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.Mwd)));
        Near("propulsion: microwarpdrive speed", 250 * (1 + 5 * 10.0 / 15), s.MaxVelocity);
        Near("propulsion: microwarpdrive bloom", 600, s.Signature);
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.Afterburner), Online(S.Plate)));
        Near("propulsion: a plate slows it", 250 * (1 + 10.0 / 16), s.MaxVelocity);
        (_, s) = await w.RunAsync(Fit(S.Hull, Online(S.Afterburner)));
        Near("propulsion: an afterburner not running does nothing", 250, s.MaxVelocity);

        // A micro jump drive blooms in a chain of its own, beside a microwarpdrive.
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.Mjd)));
        Near("micro jump drive: bloom", 600, s.Signature);
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.Mjd), On(S.Mwd)));
        Near("micro jump drive: in full beside a microwarpdrive", 3600, s.Signature);

        // A field generator: signature ×2, mass +10%, propulsion speed factor −50%, no assistance.
        (e, s) = await w.RunAsync(Fit(S.Hull, On(S.Wdfg), On(S.Afterburner)));
        Near("field generator: bloom", 200, s.Signature);
        Near("field generator: mass", 16_500_000, s.Mass);
        Near("field generator: the afterburner's speed factor", 50, e.Value(e.Modules[1], "speedFactor"));
        Near("field generator: speed", 250 * (1 + 0.5 * 10 / 16.5), s.MaxVelocity);
        Equal("field generator: assistance disallowed", 1d, e.Value(e.Ship, "disallowAssistance"));

        // A lance firing holds its own ship still and in place; fitted but not firing, it does not.
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.Lance)));
        Near("doomsday: firing stops the ship", 0, s.MaxVelocity);
        Check("doomsday: and keeps it from warping", !s.CanWarp);
        (_, s) = await w.RunAsync(Fit(S.Hull, Online(S.Lance)));
        Check("doomsday: not firing, nothing held", s.CanWarp && s.MaxVelocity > 0);
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.OldDoomsday)));
        Check("doomsday: an old one neither stops nor holds", s.CanWarp && Math.Abs(s.MaxVelocity - 250) < 1e-9);

        // An entosis link: sensors doubled, no warping.
        (e, s) = await w.RunAsync(Fit(S.Hull, On(S.Entosis)));
        Near("entosis: sensor strength", 20, e.Value(e.Ship, "scanRadarStrength"));
        Near("entosis: every sensor", 20, e.Value(e.Ship, "scanGravimetricStrength"));
        Check("entosis: no warping", !s.CanWarp);

        // An Emergency Hull Energizer: the hull's resonances multiplied, in full.
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.HullEnergizer)));
        Near("hull energizer: EM", 0.05, s.Hull.EmResonance);
        Near("hull energizer: explosive", 0.2, s.Hull.ExplosiveResonance);

        // Breach control: runs, and changes no figure.
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.BreachControl)));
        Near("breach control: speed", 250, s.MaxVelocity);
        Near("breach control: EHP", 1000 / 0.725 + 800 / 0.7 + 1200, s.Ehp());
    }

    // ── The reactive hardener ──────────────────────────────────────────────────────────────────
    private static async Task AdaptiveAsync(World w)
    {
        // Only explosive damage: the other three give all they have to it, so it ends at 60%.
        var (e, s) = await w.RunAsync(Fit(S.Hull, On(S.Rah)), profile: new DamageProfile(0, 0, 0, 100));
        var settled = e.AdaptedResonances(e.Modules[0]);
        if (!Check2("adaptive: settles", settled is { Count: 4 })) return;
        Near("adaptive: explosive takes it all", 0.4, settled![3]);
        Near("adaptive: EM gives it all", 1, settled[0]);
        Near("adaptive: on the ship's armor", 0.9 * 0.4, s.Armor.ExplosiveResonance);
        Equal("adaptive: the profile it adapted to", 100d, e.DamageProfile.Explosive);

        // Uniform damage: what it moves stays 60% in all, and it leans to the ship's weak spots.
        (e, s) = await w.RunAsync(Fit(S.Hull, On(S.Rah)));
        settled = e.AdaptedResonances(e.Modules[0]);
        if (settled is not { Count: 4 }) { Fail("adaptive: settles under uniform damage", "no resistances"); return; }
        Near("adaptive: 60% in all", 0.6, settled.Sum(r => 1 - r));
        Check("adaptive: explosive, the weakest, gets most; EM, the strongest, least", settled[3] < settled[0] && settled[3] <= settled.Min() + 1e-9,
            string.Join(", ", settled));

        // No damage at all: it stays as it starts.
        (e, _) = await w.RunAsync(Fit(S.Hull, On(S.Rah)), profile: new DamageProfile(0, 0, 0, 0));
        Same("adaptive: no damage, no change", [0.85, 0.85, 0.85, 0.85], e.AdaptedResonances(e.Modules[0])!.Select(r => Math.Round(r, 9)));
        Check("adaptive: any other module has none", e.AdaptedResonances(e.Ship) is null);

        // Online only, it does nothing.
        (e, s) = await w.RunAsync(Fit(S.Hull, Online(S.Rah)));
        Check("adaptive: not running, not adapting", e.AdaptedResonances(e.Modules[0]) is null);
        Near("adaptive: and the armor as the hull has it", 0.5, s.Armor.EmResonance);

        // The armor without the hardener's own modification.
        (e, _) = await w.RunAsync(Fit(S.Hull, On(S.Rah), Online(S.Rig)));
        Near("excluding: the speed without the rig", 250, e.ValueExcluding(e.Ship, w.Data.AttrId("maxVelocity"), e.Modules[1]));
    }

    private static bool Check2(string name, bool ok)
    {
        Check(name, ok);
        return ok;
    }
}
