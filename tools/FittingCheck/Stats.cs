using EveConsole.Services.Fitting;
using static EveConsole.Tools.FittingCheck.Checks;
using static EveConsole.Tools.FittingCheck.World;
using S = EveConsole.Tools.FittingCheck.Sde;

namespace EveConsole.Tools.FittingCheck;

/// <summary>
/// The figures a fitting window shows, each worked by hand from the made-up data: resources,
/// slots, tank, navigation, targeting, the capacitor, weapons, drones, fighters, strikes, mining,
/// electronic warfare, repairs and remote assistance.
/// </summary>
internal static class StatsChecks
{
    public static async Task RunAsync(World w)
    {
        await BareHullAsync(w);
        await ResourcesAsync(w);
        await TankAsync(w);
        Capacitor();
        await CapacitorOfFitAsync(w);
        await WeaponsAsync(w);
        await StrikesAsync(w);
        await DronesAsync(w);
        await FightersAsync(w);
        await MiningAsync(w);
        await EwarAsync(w);
        await RemoteAsync(w);
        await StructureAsync(w);
    }

    private static async Task BareHullAsync(World w)
    {
        var (_, s) = await w.RunAsync(Fit(S.Hull));
        Equal("hull: CPU", 300d, s.CpuOutput);
        Equal("hull: power grid", 800d, s.PowerOutput);
        Equal("hull: calibration", 400d, s.Calibration);
        Equal("hull: high slots", 4, s.Slots(FitSlot.High));
        Equal("hull: mid slots", 4, s.Slots(FitSlot.Mid));
        Equal("hull: low slots", 3, s.Slots(FitSlot.Low));
        Equal("hull: rig slots", 2, s.Slots(FitSlot.Rig));
        Equal("hull: no service slots", 0, s.Slots(FitSlot.Service));
        Equal("hull: no slot of no kind", 0, s.Slots(FitSlot.None));
        Equal("hull: turret hardpoints", 2, s.TurretHardpoints);
        Equal("hull: launcher hardpoints", 1, s.LauncherHardpoints);
        Equal("hull: drone bay", 50d, s.DroneBay);
        Equal("hull: drone bandwidth", 25d, s.DroneBandwidth);
        Equal("hull: cargo", 400d, s.CargoCapacity);

        // Tank: 1000 over a uniform 0.725, 800 over 0.7, 600 over 0.5.
        Near("hull: shield EHP", 1000 / 0.725, s.Shield.Ehp(DamageProfile.Uniform));
        Near("hull: armor EHP", 800 / 0.7, s.Armor.Ehp(DamageProfile.Uniform));
        Near("hull: hull EHP", 1200, s.Hull.Ehp(DamageProfile.Uniform));
        Near("hull: EHP", 1000 / 0.725 + 800 / 0.7 + 1200, s.Ehp());
        // All kinetic: shield 1000/0.6, armor 800/0.75, hull 600/0.5.
        Near("hull: EHP against kinetic", 1000 / 0.6 + 800 / 0.75 + 1200, s.Ehp(new DamageProfile(0, 0, 100, 0)));
        Equal("hull: a layer that takes nothing has no EHP figure", 0d, new LayerStats(100, 0, 0, 0, 0).Ehp(DamageProfile.Uniform));

        // Navigation and targeting, the navigation skill's +25% on speed.
        Near("hull: speed", 250, s.MaxVelocity);
        Near("hull: mass", 10_000_000, s.Mass);
        Near("hull: align time", -Math.Log(0.25) * 0.5 * 10, s.AlignTime);
        Near("hull: signature", 100, s.Signature);
        Near("hull: warp speed", 3, s.WarpSpeed);
        Check("hull: can warp", s.CanWarp);
        Near("hull: target range", 50_000, s.TargetRange);
        Near("hull: scan resolution", 250, s.ScanResolution);
        Near("hull: locked targets, the pilot's limit being lower", 4, s.MaxLockedTargets);
        Near("hull: lock time", 40_000 / (250 * Math.Asinh(100) * Math.Asinh(100)), s.LockSeconds(100));
        Equal("hull: no lock time for no signature", 0d, s.LockSeconds(0));
        Near("hull: shield recharge", 1000, s.ShieldRechargeSeconds);
        Check("hull: recharges passively", s.HasPassiveShieldRecharge && !s.IsStructure);
        Near("hull: peak shield regeneration", 2.5, s.PassiveShieldRegen);
        var cap = s.Capacitor();
        Check("hull: nothing running, the capacitor is stable and full", cap.Stable && cap.StableFraction == 1 && double.IsPositiveInfinity(cap.LastsSeconds));
        Near("hull: peak capacitor recharge", 2.5 * 1000 / 300, cap.PeakRecharge);
        Equal("hull: no weapons", 0, s.Weapons().Count);
        Equal("hull: no volley", 0d, s.Volley().Total);
    }

    private static async Task ResourcesAsync(World w)
    {
        var fit = Fit(S.Hull, On(S.Gun, S.Slug), Off(S.Gun), On(S.Launcher, S.Missile), On(S.Hardener), Online(S.HeatSink), Online(S.Plate),
            Online(S.Rig), Online(S.Rig));
        fit.Drones.Add(new FitDrone(S.Drone, 4, 2));
        fit.Drones.Add(new FitDrone(S.MiningDrone, 2, 1));
        fit.Cargo.Add((S.Ore, 100));
        fit.Cargo.Add((1, 5));
        var (e, s) = await w.RunAsync(fit);
        // The offline gun uses nothing; the gun's 30.004 is kept to 30.00.
        Near("resources: CPU used", 30 + 40 + 20 + 20 + 1, s.CpuUsed);
        Near("resources: power used", 150 + 100 + 1 + 1 + 50, s.PowerUsed);
        Near("resources: calibration used", 200, s.CalibrationUsed);
        Equal("resources: high slots used, offline too", 3, s.SlotsUsed(FitSlot.High));
        Equal("resources: rig slots used", 2, s.SlotsUsed(FitSlot.Rig));
        Near("resources: drone bay used, every drone", 4 * 10 + 2 * 5, s.DroneBayUsed);
        Near("resources: bandwidth used, launched only", 2 * 10 + 1 * 5, s.DroneBandwidthUsed);
        Near("resources: cargo used, an unknown item taking none", 10, s.CargoUsed);
        Equal("resources: the engine keeps the cargo", 2, e.Cargo.Count);
        Same("resources: every type id of the fit, charges and cargo too",
            [S.Hull, S.Gun, S.Gun, S.Launcher, S.Hardener, S.HeatSink, S.Plate, S.Rig, S.Rig, S.Slug, S.Missile, S.Drone, S.MiningDrone, S.Ore, 1],
            fit.AllTypeIds());
    }

    private static async Task TankAsync(World w)
    {
        var fit = Fit(S.Hull, On(S.Hardener), On(S.Hardener), On(S.ShieldBooster), On(S.AncillaryBooster, S.CapCharge),
            Online(S.Eanm), Online(S.Plate), On(S.ArmorRepairer), On(S.AncillaryArmorRepairer, S.Paste), On(S.HullRepairer));
        var (_, s) = await w.RunAsync(fit);
        Near("tank: plated armor", 1200, s.Armor.Hp);
        Near("tank: membrane on armor", 0.75 * 0.8, s.Armor.KineticResonance);
        var repairs = s.Repairs();
        Equal("tank: every repair module", 5, repairs.Count);
        var asb = repairs.Single(r => r.Item.Type.Id == S.AncillaryBooster);
        Near("tank: an ancillary booster's HP a second", 30, asb.PerSecond);
        Equal("tank: its shots between reloads (10 m³ of 5 m³ charges)", 2, asb.Shots);
        Near("tank: reloading counted", 150 * 2 / (2 * 5 + 60.0), asb.SustainedPerSecond);
        var aar = repairs.Single(r => r.Item.Type.Id == S.AncillaryArmorRepairer);
        Near("tank: paste triples an ancillary repairer", 300, aar.Amount);
        Equal("tank: its shots (0.08 m³ of 0.01 m³ paste)", 8, aar.Shots);
        Near("tank: its HP a second with reloads", 300 * 8 / (8 * 10 + 60.0), aar.SustainedPerSecond);
        var plain = repairs.Single(r => r.Item.Type.Id == S.ArmorRepairer);
        Near("tank: a plain repairer never reloads", plain.PerSecond, plain.SustainedPerSecond);
        var tank = s.Tank();
        Near("tank: shield boosting", 20 + 30, tank.ShieldBoost);
        Near("tank: armor repair", 20 + 30, tank.ArmorRepair);
        Near("tank: hull repair", 10, tank.HullRepair);
        Near("tank: passive shield", 2.5, tank.PassiveShield);
        Check("tank: nothing remote", tank.RemoteShield == 0 && tank.RemoteArmor == 0 && tank.RemoteHull == 0);

        // Without paste the ancillary repairer repairs its own amount.
        (_, s) = await w.RunAsync(Fit(S.Hull, On(S.AncillaryArmorRepairer)));
        var bare = s.Repairs().Single();
        Near("tank: no paste, no multiplier", 100, bare.Amount);
        Check("tank: and nothing to reload", bare.Shots is null);
        Equal("tank: a repair module with no cycle repairs nothing a second", 0d, new RepairModule(bare.Item, TankLayer.Armor, 100, 0).PerSecond);
    }

    /// <summary>The capacitor simulation, on numbers worked by hand.</summary>
    private static void Capacitor()
    {
        var none = CapacitorSim.Run(1000, 300_000, []);
        Check("capacitor: nothing drawing is stable", none.Stable && none.StableFraction == 1 && none.Drain == 0);

        // 600 GJ every 10 s from 1000: after the first, 400 left recharges for 10 s to
        // 1000 × (1 + (√0.4 − 1)·e^(−50/300))², short of the next 600: it runs out at 10 s.
        var heavy = CapacitorSim.Run(1000, 300_000, [new CapacitorDrain("Heavy", 600, 10)]);
        Check("capacitor: a heavy draw runs out", !heavy.Stable);
        Near("capacitor: at the second activation", 10, heavy.LastsSeconds);
        Near("capacitor: its draw", 60, heavy.Drain);
        var root = 1 + (Math.Sqrt(0.4) - 1) * Math.Exp(-5 * 10 / 300.0);
        Near("capacitor: the recharge curve", 1000 * root * root, CapacitorSim.Recharge(400, 1000, 300, 10));
        Equal("capacitor: no time, no recharge", 400d, CapacitorSim.Recharge(400, 1000, 300, 0));

        // 10 GJ every 10 s: stable, settling where the recharge (10·C/τ)(√x − x) gives 1 GJ/s back:
        // √x = (1 + √(1 − 4·0.03))/2, a little lower just after each activation.
        var light = CapacitorSim.Run(1000, 300_000, [new CapacitorDrain("Light", 10, 10)]);
        var y = (1 + Math.Sqrt(1 - 4 * 0.03)) / 2;
        Check("capacitor: a light draw is stable", light.Stable && double.IsPositiveInfinity(light.LastsSeconds));
        Check("capacitor: settling at its balance", light.StableFraction < y * y && light.StableFraction > y * y - 0.011,
            $"{light.StableFraction} against {y * y}");

        // A booster: 400 back every 10 s, two shots then a 10 s reload — every 15 s on average.
        var boosted = CapacitorSim.Run(1000, 300_000, [new CapacitorDrain("Heavy", 600, 10), new CapacitorDrain("Booster", -400, 10, 2, 10)]);
        Near("capacitor: what a booster puts back", 400 / 15.0, boosted.Injection);
        Check("capacitor: a booster delays running out", !boosted.Stable && boosted.LastsSeconds > heavy.LastsSeconds, $"{boosted.LastsSeconds}");
        Near("capacitor: a booster's average cycle", 15, new CapacitorDrain("B", -400, 10, 2, 10).AverageCycleSeconds);
        Near("capacitor: a module's cycle", 10, new CapacitorDrain("M", 40, 10).AverageCycleSeconds);
        Check("capacitor: no capacitor, nothing to run out", CapacitorSim.Run(0, 300_000, [new CapacitorDrain("M", 40, 10)]).Stable);
    }

    private static async Task CapacitorOfFitAsync(World w)
    {
        var (_, s) = await w.RunAsync(Fit(S.Hull, On(S.Hardener), On(S.ShieldBooster), On(S.ArmorRepairer), On(S.Smartbomb),
            On(S.CapBooster, S.CapCharge), On(S.CapBooster), On(S.Gun, S.Slug), On(S.Portal), Online(S.Hardener)));
        var drains = s.CapacitorDrains();
        // The gun has no cap cost; the empty booster puts nothing back; the online hardener is not running.
        Same("capacitor: what draws and what gives",
            ["Test Shield Hardener 10", "Test Shield Booster 50", "Test Armor Repairer 80", "Test Smartbomb 100", "Test Capacitor Booster -400", "Test Portal Generator 500"],
            drains.Select(d => $"{d.Name} {d.Amount}"));
        var booster = drains.Single(d => d.Amount < 0);
        Check("capacitor: the booster's load: two charges, a 10 s reload", booster.Shots == 2 && booster.ReloadSeconds == 10 && booster.CycleSeconds == 10);
        var c = s.Capacitor();
        Near("capacitor: the fit's draw", 10 / 10.0 + 50 / 5.0 + 80 / 10.0 + 100 / 10.0 + 500 / 30.0, c.Drain);
        Near("capacitor: the fit's injection", 400 / 15.0, c.Injection);
        Check("capacitor: the fit runs dry", !c.Stable && c.LastsSeconds > 0);
        Near("capacitor: the hull's capacity", 1000, s.CapacitorCapacity);
    }

    private static async Task WeaponsAsync(World w)
    {
        var dm = 2 * 1.05 * 1.1 * (1 + 0.1 * EngineChecks.Second);
        var fit = Fit(S.Hull, On(S.Gun, S.Slug), On(S.Gun, S.Crystal), On(S.Gun), On(S.Launcher, S.Missile), On(S.Smartbomb),
            Online(S.HeatSink), Online(S.HeatSink));
        var (_, s) = await w.RunAsync(fit);
        var weapons = s.Weapons();
        Equal("weapons: two loaded guns, the launcher and the smartbomb (an empty gun is none)", 4, weapons.Count);

        var gun = weapons.First(x => x.Kind == WeaponKind.Turret && x.Shots is not null);
        Near("weapons: a gun's volley (slug's 30 × the multiplier)", 30 * dm, gun.Volley.Total);
        Near("weapons: kinetic share", 20 * dm, gun.Volley.Kinetic);
        Near("weapons: its cycle, the skill's −10%", 4.5, gun.CycleSeconds);
        Equal("weapons: shots, 1 m³ of 0.01 m³ slugs", 100, gun.Shots);
        Near("weapons: reload", 10, gun.ReloadSeconds);
        Near("weapons: DPS", 30 * dm / 4.5, gun.Dps.Total);
        Near("weapons: sustained, reloads counted", 30 * dm * 100 / (100 * 4.5 + 10), gun.SustainedDps.Total);
        Check("weapons: no spool", gun.SpoolMax == 0 && gun.SpoolSeconds == 0 && Math.Abs(gun.SpooledDps.Total - gun.Dps.Total) < 1e-9);

        var laser = weapons.First(x => x.Kind == WeaponKind.Turret && x.Shots is null);
        Near("weapons: a crystal, never reloaded", 30 * dm, laser.Volley.Total);
        Near("weapons: a crystal's sustained is its DPS", laser.Dps.Total, laser.SustainedDps.Total);

        var launcher = weapons.Single(x => x.Kind == WeaponKind.Missile);
        Near("weapons: a missile's volley, skill +25%", 125, launcher.Volley.Total);
        Equal("weapons: missiles between reloads", 10, launcher.Shots);
        Near("weapons: missile DPS", 12.5, launcher.Dps.Total);
        Near("weapons: missile sustained", 125 * 10 / (10 * 10 + 10.0), launcher.SustainedDps.Total);

        var bomb = weapons.Single(x => x.Kind == WeaponKind.Smartbomb);
        Near("weapons: a smartbomb's own damage", 50, bomb.Volley.Em);
        Near("weapons: its DPS", 5, bomb.Dps.Total);

        Near("weapons: weapon DPS", 2 * 30 * dm / 4.5 + 12.5 + 5, s.WeaponDps().Total);
        Near("weapons: the volley", 2 * 30 * dm + 125 + 50, s.Volley().Total);
        Equal("weapons: no drones", 0d, s.DroneDps().Total);

        // A spooling weapon, by its record alone: +212.5% at full spool, 0.25 a cycle → 9 cycles.
        var spool = gun with { SpoolMax = 2.125, SpoolPerCycle = 0.25 };
        Near("weapons: spooled DPS", gun.Dps.Total * 3.125, spool.SpooledDps.Total);
        Near("weapons: seconds to full spool", 9 * 4.5, spool.SpoolSeconds);
        Equal("weapons: no cycle, no DPS", 0d, (gun with { CycleSeconds = 0 }).Dps.Total);

        // With the gun offline, nothing of it counts.
        (_, s) = await w.RunAsync(Fit(S.Hull, Online(S.Gun, S.Slug)));
        Equal("weapons: a gun not running", 0, s.Weapons().Count);
    }

    private static async Task StrikesAsync(World w)
    {
        var (_, s) = await w.RunAsync(Fit(S.Hull, Online(S.Lance), Online(S.OldDoomsday), On(S.Launcher, S.Bomb), On(S.Launcher, S.Pod), Off(S.Lance)));
        var strikes = s.Strikes();
        Equal("strikes: the lance, the doomsday, the bomb and the pod (an offline lance is none)", 4, strikes.Count);
        var lance = strikes.Single(x => x.Item.Type.Id == S.Lance);
        Check("strikes: a lance hits each second while it lasts", lance.Kind == StrikeKind.Doomsday && lance.Hits == 5 && lance.HitSeconds == 1);
        Near("strikes: its whole damage", 5000, lance.Total.Total);
        Check("strikes: its cycle and area", lance.CycleSeconds == 300 && lance.Radius == 2000);
        var old = strikes.Single(x => x.Item.Type.Id == S.OldDoomsday);
        Check("strikes: an old doomsday strikes once", old.Hits == 1 && old.HitSeconds == 0 && old.PerHit.Em == 500);
        var bomb = strikes.Single(x => x.Kind == StrikeKind.Bomb);
        Check("strikes: a bomb's damage and blast", bomb.PerHit.Em == 1000 && bomb.Radius == 15_000 && bomb.CycleSeconds == 10);
        var pod = strikes.Single(x => x.Kind == StrikeKind.BreacherPod);
        Check("strikes: a breacher pod's ticks and caps", pod.Hits == 50 && pod.HitSeconds == 1 && pod.MaxPerHit == 1000 && pod.HullPercentPerHit == 1
            && pod.PerHit.Total == 0);
        Equal("strikes: are not weapons", 0, s.Weapons().Count);
    }

    private static async Task DronesAsync(World w)
    {
        var fit = Fit(S.Hull);
        fit.Drones.Add(new FitDrone(S.Drone, 5, 2));
        fit.Drones.Add(new FitDrone(S.Drone, 1, 0));
        fit.Drones.Add(new FitDrone(S.WebDrone, 2, 1));
        var (_, s) = await w.RunAsync(fit);
        var drones = s.Weapons().Where(x => x.Kind == WeaponKind.Drone).ToList();
        Equal("drones: launched stacks only", 1, drones.Count);
        Near("drones: volley (20 × 1.875 × 2)", 75, drones[0].Volley.Thermal);
        Near("drones: DPS", 18.75, s.DroneDps().Total);
        Equal("drones: not in weapon DPS", 0d, s.WeaponDps().Total);
        var web = s.ElectronicWarfare().Single();
        Check("drones: a web drone", web.Kind == EwarKind.Web && web.Values[0] == -20 && web.Count == 1 && web.Range == 5000 && web.Falloff == 0);
    }

    private static async Task FightersAsync(World w)
    {
        var d = w.Data;
        await d.LoadTypesAsync([S.Fighter, S.HeavyFighter, S.Hull]);
        var light = d.Type(S.Fighter);
        var heavy = d.Type(S.HeavyFighter);

        var abilities = FighterAbilities.Of(d, light);
        Same("fighters: abilities as the game names them, damage first", ["Test Pulse Attack", "Test Rockets", "Test Burn"], abilities.Select(a => a.Label));
        var rockets = abilities[1];
        Check("fighters: the game's charges and rearm", rockets.Charges == 3 && rockets.Game?.RearmSeconds == 10 && rockets.DealsDamage && rockets.OnByDefault);
        Check("fighters: a cooldown is no charge", abilities[2].Charges is null && !abilities[2].DealsDamage && !abilities[2].OnByDefault);
        Equal("fighters: the defaults are the attack and the missiles", 2, FighterAbilities.Defaults(d, light).Count);
        var tip = d.FighterSlots[S.Fighter][2].Tooltip;
        Check("fighters: a tooltip as plain lines", !tip.Contains('<') && !tip.Contains("\n\n") && tip.Contains("rockets") && tip.Contains("rearms"), tip);
        Equal("fighters: a tooltip folded", "a\nb", FighterAbilities.PlainTooltip("a\n\n\nb"));

        var heavyAbilities = FighterAbilities.Of(d, heavy);
        Same("fighters: without the game's tables, our own labels", [Localization.FittingText.AbilityBomb, Localization.FittingText.AbilityKamikaze],
            heavyAbilities.Select(a => a.Label));
        Equal("fighters: strikes are not on by default", 0, FighterAbilities.Defaults(d, heavy).Count);

        Equal("fighters: a light squadron", FighterClass.Light, FighterAbilities.ClassOf(d, light));
        Equal("fighters: a heavy squadron", FighterClass.Heavy, FighterAbilities.ClassOf(d, heavy));
        Equal("fighters: no class", (FighterClass?)null, FighterAbilities.ClassOf(d, d.Type(S.Hull)));
        Equal("fighters: squadron sizes", 9, FighterAbilities.MaxSquadron(d, light));
        Same("fighters: twenty as squadrons", [9, 9, 2], FighterAbilities.Squadrons(d, S.Fighter, 20));
        Same("fighters: an unknown type as one", [7], FighterAbilities.Squadrons(d, 1, 7));
        foreach (var c in Enum.GetValues<FighterClass>())
            Check($"fighters: {c} has a slot attribute and a name", FighterAbilities.SlotAttribute(c).StartsWith("fighter", StringComparison.Ordinal)
                && FighterAbilities.ClassName(c).Length > 0);

        var fit = Fit(S.Carrier);
        fit.Drones.Add(new FitDrone(S.Fighter, 9, 9));
        var effects = heavyAbilities.Select(a => a.EffectId).ToList();
        fit.Drones.Add(new FitDrone(S.HeavyFighter, 3, 3, effects));
        fit.Drones.Add(new FitDrone(S.Fighter, 5, 0));
        var (e, s) = await w.RunAsync(fit);
        Equal("fighters: bay", 20_000d, s.FighterBay);
        Near("fighters: bay used, in a tube or not", 9 * 1000 + 3 * 3000 + 5 * 1000, s.FighterBayUsed);
        Equal("fighters: tubes", 3, s.FighterTubes);
        Equal("fighters: tubes used", 2, s.FighterTubesUsed);
        Equal("fighters: light slots", 2, s.FighterSlots(FighterClass.Light));
        Equal("fighters: light slots used", 1, s.FighterSlotsUsed(FighterClass.Light));
        Equal("fighters: heavy slots used", 1, s.FighterSlotsUsed(FighterClass.Heavy));
        Check("fighters: are fighters", e.Fighters.Count() == 3 && !e.DroneStacks.Any() && e.Fighters.First().ActiveCount == 9);

        var weapons = s.Weapons();
        var attack = weapons.Single(x => x.Label == "Test Pulse Attack");
        Near("fighters: the attack's volley (10 × 2 × 9)", 180, attack.Volley.Kinetic);
        Near("fighters: its DPS", 45, attack.Dps.Total);
        var missiles = weapons.Single(x => x.Label == "Test Rockets");
        Near("fighters: the rockets' volley (100 × 9)", 900, missiles.Volley.Explosive);
        var bomb = weapons.Single(x => x.Ability?.Kind == FighterAbilityKind.Bomb);
        Near("fighters: a heavy bomb, its bomb type's damage × 3", 3000, bomb.Volley.Em);
        Near("fighters: every minute", 60, bomb.CycleSeconds);
        var kamikaze = weapons.Single(x => x.Ability?.Kind == FighterAbilityKind.Kamikaze);
        Check("fighters: a kamikaze strike, once", kamikaze.Volley.Em == 15_000 && kamikaze.CycleSeconds == 0 && kamikaze.Dps.Total == 0);
        Near("fighters: DPS", 45 + 90 + 50, s.FighterDps().Total);
        // The light squadron fights 3 × 10 s, its attack all the while, then rearms 3 × 10 s and refuels 20 s:
        // (3 × 900 + 45 × 30) / (30 + 30 + 20). The heavy one has no charges to spend: its DPS.
        Near("fighters: sustained over sorties", (3 * 900 + 45 * 30) / 80.0 + 50, s.FighterSustainedDps());
        Near("fighters: in the volley, the kamikaze too", 180 + 900 + 3000 + 15_000, s.Volley().Total);
    }

    private static async Task MiningAsync(World w)
    {
        var fit = Fit(S.Hull, On(S.Miner), On(S.IceMiner), On(S.GasMiner), Online(S.Miner));
        fit.Drones.Add(new FitDrone(S.MiningDrone, 3, 2));
        var (_, s) = await w.RunAsync(fit);
        var yields = s.Mining();
        Equal("mining: three running modules and the launched drones", 4, yields.Count);
        var ore = yields.First(y => y.Item.Type.Id == S.Miner);
        Check("mining: ore", ore.Kind == MiningKind.Ore && ore.PerCycle == 100 && ore.CycleSeconds == 60 && ore.WastePercent == 10 && ore.WasteMultiplier == 0.5);
        Near("mining: an hour, criticals averaged in", 100 * 1.02 * 60, ore.PerHour);
        Equal("mining: an ice harvester", MiningKind.Ice, yields.Single(y => y.Item.Type.Id == S.IceMiner).Kind);
        Equal("mining: a gas scoop", MiningKind.Gas, yields.Single(y => y.Item.Type.Id == S.GasMiner).Kind);
        var drones = yields.Single(y => y.Item.Type.Id == S.MiningDrone);
        Near("mining: two drones launched", 100, drones.PerCycle);
        Near("mining: no cycle, nothing an hour", 0, (drones with { CycleSeconds = 0 }).PerHour);
    }

    private static async Task EwarAsync(World w)
    {
        var (_, s) = await w.RunAsync(Fit(S.Hull, On(S.Web), On(S.Point), On(S.Neut), On(S.Nos), On(S.Ecm), On(S.BurstJammer), On(S.Damp),
            On(S.Td), On(S.Gd), On(S.Painter), Online(S.Web)));
        var ewar = s.ElectronicWarfare().GroupBy(x => x.Kind).ToDictionary(g => g.Key, g => g.First());
        Equal("ewar: one of each running", 9, ewar.Count);
        Check("ewar: a web, its range and falloff", ewar[EwarKind.Web].Values.SequenceEqual([-60d]) && ewar[EwarKind.Web].Range == 10_000 && ewar[EwarKind.Web].Falloff == 5000);
        Check("ewar: a point", ewar[EwarKind.Point].Values.SequenceEqual([1d]) && ewar[EwarKind.Point].Range == 20_000);
        Check("ewar: a neutralizer's GJ a second", ewar[EwarKind.Neutralizer].Values.SequenceEqual([10d]));
        Check("ewar: a nosferatu's", ewar[EwarKind.Nosferatu].Values.SequenceEqual([4d]));
        Check("ewar: a damper", ewar[EwarKind.Damper].Values.SequenceEqual([-30d, -20d]));
        Check("ewar: a tracking disruptor", ewar[EwarKind.TrackingDisruptor].Values.SequenceEqual([-10d, -11d, -12d]));
        Check("ewar: a guidance disruptor", ewar[EwarKind.GuidanceDisruptor].Values.SequenceEqual([-1d, -2d, -3d, 4d]));
        Check("ewar: a painter", ewar[EwarKind.Painter].Values.SequenceEqual([25d]));
        var jammers = s.ElectronicWarfare().Where(x => x.Kind == EwarKind.Jammer).ToList();
        Check("ewar: a jammer, each sensor", jammers.Any(j => j.Values.SequenceEqual([3d, 2d, 1d, 0.5d]) && j.Range == 30_000 && j.Falloff == 10_000));
        Check("ewar: a burst jammer's range is its burst", jammers.Any(j => j.Range == 6000));
        Equal("ewar: and both", 2, jammers.Count);
    }

    private static async Task RemoteAsync(World w)
    {
        var fit = Fit(S.Hull, On(S.RemoteShield), On(S.RemoteArmor), On(S.AncillaryRemoteArmor, S.Paste), On(S.AncillaryRemoteArmor),
            On(S.RemoteHull), On(S.CapTransmitter), On(S.Gun, S.Slug));
        fit.Drones.Add(new FitDrone(S.LogiDrone, 3, 2));
        fit.Drones.Add(new FitDrone(S.Drone, 2, 2));
        var (_, s) = await w.RunAsync(fit);
        var sent = s.OutgoingAssistance("Logistics fit");
        Same("remote: what a logistics fit sends",
            ["Shield 200/5", "Armor 150/5", "Armor 300/5", "Armor 100/5", "Hull 80/4", "Capacitor 300/5", "Armor 60/5"],
            sent.Select(a => $"{a.Kind} {a.Amount}/{a.CycleSeconds}"));
        Check("remote: named after the fit", sent.All(a => a.From == "Logistics fit"));

        // Received by a cruiser whose capacitor takes half.
        var (_, r) = await w.RunAsync(Fit(S.Hull), incoming: sent);
        var tank = r.Tank();
        Near("remote: shield received", 40, tank.RemoteShield);
        Near("remote: armor received", 30 + 60 + 20 + 12, tank.RemoteArmor);
        Near("remote: hull received", 20, tank.RemoteHull);
        Near("remote: capacitor received, halved", 30, r.IncomingCapacitor);
        Equal("remote: as given", 7, r.Incoming.Count);
        var drain = r.CapacitorDrains().Single();
        Check("remote: capacitor put back each cycle", drain.Name == "Logistics fit" && drain.Amount == -150 && drain.CycleSeconds == 5);

        // A ship running a field generator takes none.
        (_, r) = await w.RunAsync(Fit(S.Hull, On(S.Wdfg)), incoming: sent);
        Check("remote: a field generator refuses it all", r.Tank() is { RemoteShield: 0, RemoteArmor: 0, RemoteHull: 0 } && r.IncomingCapacitor == 0);
        Equal("remote: no cycle, nothing a second", 0d, new RemoteAssist(AssistKind.Hull, 10, 0, "x").PerSecond);
    }

    private static async Task StructureAsync(World w)
    {
        var (_, s) = await w.RunAsync(Fit(S.Citadel, Online(S.StructureService)));
        Check("structure: is one", s.IsStructure);
        Check("structure: never recharges its shield", !s.HasPassiveShieldRecharge && s.PassiveShieldRegen == 0);
        Equal("structure: service slots", 2, s.Slots(FitSlot.Service));
        Equal("structure: one used", 1, s.SlotsUsed(FitSlot.Service));
    }
}
