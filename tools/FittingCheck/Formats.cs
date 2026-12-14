using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services.Fitting;
using static EveConsole.Tools.FittingCheck.Checks;
using static EveConsole.Tools.FittingCheck.World;
using S = EveConsole.Tools.FittingCheck.Sde;

namespace EveConsole.Tools.FittingCheck;

/// <summary>
/// EFT text written and read back, the state kept beside it, a fitting from the game turned into
/// a fit, and a fit turned into the game's fitting items.
/// </summary>
internal static class FormatChecks
{
    /// <summary>A fit with something in every section EFT has.</summary>
    public static FitDefinition RoundTrip()
    {
        var fit = Fit(S.Hull, On(S.Gun, S.Slug), Off(S.Gun), On(S.Launcher, S.Missile), On(S.Hardener), Hot(S.Afterburner),
            Online(S.HeatSink), Online(S.Plate), Online(S.Rig));
        fit.Name = "Round Trip";
        fit.Drones.Add(new FitDrone(S.Drone, 5, 2));
        fit.Implants.Add(S.Implant);
        fit.Boosters.Add(S.Booster);
        fit.Cargo.Add((S.Ore, 100));
        return fit;
    }

    public static async Task RunAsync(World w)
    {
        await EftAsync(w);
        await EftExtrasAsync(w);
        await FromGameAsync(w);
        ToGame(w);
    }

    private static async Task EftAsync(World w)
    {
        var d = w.Data;
        var fit = RoundTrip();
        await d.LoadTypesAsync(fit.AllTypeIds());
        var text = EftFormat.Write(fit, d);
        Equal("eft: written low, mid, high, rigs, then the bays, implants and cargo",
            "[Testbed Cruiser, Round Trip]\n\nTest Heat Sink\nTest Armor Plate\n\nTest Shield Hardener\nTest Afterburner\n\n"
            + "Test Railgun, Test Slug S\nTest Railgun /OFFLINE\nTest Launcher, Test Missile\n\nTest Speed Rig\n\nTest Drone x5\n\n"
            + "Test Implant\nTest Booster\n\nTest Ore x100\n", text);

        var parsed = await EftFormat.ParseAsync(text.Replace("\n", "\r\n"), d);
        var back = parsed.Fit;
        Equal("eft: read back, nothing unknown", 0, parsed.Unknown.Count);
        Equal("eft: the hull", S.Hull, back.ShipTypeId);
        Equal("eft: the name", "Round Trip", back.Name);
        Same("eft: the modules, in the order written",
            [S.HeatSink, S.Plate, S.Hardener, S.Afterburner, S.Gun, S.Gun, S.Launcher, S.Rig], back.Modules.Select(m => m.TypeId));
        Same("eft: each in its usual state, offline as written",
            [ModuleState.Online, ModuleState.Online, ModuleState.Active, ModuleState.Active, ModuleState.Active, ModuleState.Offline, ModuleState.Active, ModuleState.Online],
            back.Modules.Select(m => m.State));
        Same("eft: the charges", [(int?)null, null, null, null, S.Slug, null, S.Missile, null], back.Modules.Select(m => m.ChargeTypeId));
        Check("eft: the drones, in the bay", back.Drones.Count == 1 && back.Drones[0] == new FitDrone(S.Drone, 5, 0));
        Check("eft: an implant and a booster", back.Implants.SequenceEqual([S.Implant]) && back.Boosters.SequenceEqual([S.Booster]));
        Check("eft: the cargo", back.Cargo.SequenceEqual([(S.Ore, 100)]));
        Equal("eft: written again, the same", text, EftFormat.Write(back, d));

        // What EFT leaves out, kept beside it.
        var state = FitState.Write(fit, d);
        Check("state: put back", FitState.Apply(back, state));
        Equal("state: an overheated module", ModuleState.Overheated, back.Modules[3].State);
        Equal("state: the drones launched", 2, back.Drones[0].Active);
        Check("state: nothing to put back", !FitState.Apply(back, null) && !FitState.Apply(back, ""));
        Check("state: not state at all", !FitState.Apply(back, "{not json") && !FitState.Apply(back, "null"));
        var other = Fit(S.Hull, Online(S.Plate), Online(S.Plate));
        other.Drones.Add(new FitDrone(S.MiningDrone, 1, 1));
        var before = back.Modules.ToList();
        Check("state: another fit's state", FitState.Apply(back, FitState.Write(other, d)));
        Check("state: passes over what does not match", back.Modules.SequenceEqual(before) && back.Drones[0].Active == 2);
        var fewer = Fit(S.Hull, Hot(S.HeatSink));
        fewer.Drones.Add(new FitDrone(S.Drone, 9, 9));
        FitState.Apply(back, FitState.Write(fewer, d));
        Check("state: a shorter state changes what it has", back.Modules[0].State == ModuleState.Overheated && back.Modules[1].State == ModuleState.Online);
        Equal("state: launched held to the stack", 5, back.Drones[0].Active);
    }

    private static async Task EftExtrasAsync(World w)
    {
        var d = w.Data;
        var text = "[Testbed Destroyer]\n[Empty High slot]\nTestschienenkanone, Test Slug S\nTest Railgun, Test Mystery Charge\nMystery Module\n"
                 + "Testbed Destroyer Defense Mode\nTestbed Other Defense Mode\nTest Light Fighter x20\nTest Drone x3\nTest Railgun x2\nTest Implant x1\n"
                 + "Test Subsystem Core\nTest Loose Module\n";
        var parsed = await EftFormat.ParseAsync(text, d);
        var fit = parsed.Fit;
        Equal("eft: no name", "", fit.Name);
        Same("eft: what is not known", ["Test Mystery Charge", "Mystery Module", "Testbed Other Defense Mode"], parsed.Unknown);
        Same("eft: a name from another language, and a module whose charge is unknown, and a subsystem",
            [S.Gun, S.Gun, S.SubA], fit.Modules.Select(m => m.TypeId));
        Equal("eft: the charge read in English", S.Slug, fit.Modules[0].ChargeTypeId);
        Equal("eft: the hull's own mode", S.DefenseMode, fit.ModeTypeId);
        Same("eft: fighters as squadrons, in their tubes", ["970950 9/9", "970950 9/9", "970950 2/2", "970900 3/0"],
            fit.Drones.Select(x => $"{x.TypeId} {x.Count}/{x.Active}"));
        Check("eft: a module written as a stack is cargo, and one with no slot", fit.Cargo.SequenceEqual([(S.Gun, 2), (S.NoSlot, 1)]));
        Check("eft: an implant with a count", fit.Implants.SequenceEqual([S.Implant]));

        await d.LoadTypesAsync(fit.AllTypeIds());
        Equal("eft: written with the mode, the fighters, and 'New fit' for no name",
            "[Testbed Destroyer, New fit]\n\nTest Railgun, Test Slug S\nTest Railgun\n\nTest Subsystem Core\n\nTestbed Destroyer Defense Mode\n\nTest Drone x3\n\n"
            + "Test Light Fighter x9\nTest Light Fighter x9\nTest Light Fighter x2\n\nTest Implant\n\nTest Railgun x2\nTest Loose Module x1\n",
            EftFormat.Write(fit, d));
        Equal("eft: a type the data does not know", "[Type 1, x]\n", EftFormat.Write(new FitDefinition { ShipTypeId = 1, Name = "x" }, d));

        foreach (var bad in new[] { "", "   \n  ", "Testbed Cruiser", "[Testbed Cruiser" })
            try { await EftFormat.ParseAsync(bad, d); Fail($"eft: '{bad}' is no fit", "read"); }
            catch (FormatException ex) { Equal($"eft: '{bad.Trim()}' is no fit", FittingText.EftErrFirstLine, ex.Message); }
        try { await EftFormat.ParseAsync("[Nobody Hull, x]\nTest Railgun", d); Fail("eft: an unknown hull", "read"); }
        catch (FormatException ex) { Equal("eft: an unknown hull, named", string.Format(FittingText.EftErrUnknownShip, "Nobody Hull"), ex.Message); }

        // Racks and bays as the state lists them.
        Same("eft: racks", [2, 1], EftFormat.Racks(fit, d).Select(r => r.Count));
        Same("eft: bays, drones then fighters", [1, 3], EftFormat.Bays(fit, d).Select(b => b.Count));
    }

    private static async Task FromGameAsync(World w)
    {
        var d = w.Data;
        var catalog = await FittingCatalog.LoadAsync(d, w.Db);
        var esi = new EsiFittingData(5, "From Game", "made up", S.Hull,
        [
            new(S.Gun, "HiSlot1", 1), new(S.Gun, "HiSlot0", 1), new(S.Launcher, "HiSlot2", 1), new(S.Hardener, "MedSlot0", 1),
            new(S.HeatSink, "LoSlot0", 1), new(S.Rig, "RigSlot0", 1), new(S.SubA, "SubSystemSlot0", 1), new(S.StructureService, "ServiceSlot0", 1),
            new(S.Drone, "DroneBay", 5), new(S.Fighter, "FighterBay", 12), new(S.Implant, "Cargo", 1), new(S.Booster, "Cargo", 1),
            new(S.Slug, "Cargo", 500), new(S.SlugLarge, "Cargo", 900), new(S.Crystal, "Cargo", 100), new(S.Missile, "Cargo", 50),
            new(1, "Cargo", 3), new(S.HeatSink, "LoSlot1", 0),
        ]);
        var fit = await EftFormat.FromEsiAsync(esi, d, catalog);
        Equal("from game: the name", "From Game", fit.Name);
        Same("from game: racks in the game's order, each by slot",
            [S.Gun, S.Gun, S.Launcher, S.Hardener, S.HeatSink, S.HeatSink, S.Rig, S.SubA, S.StructureService], fit.Modules.Select(m => m.TypeId));
        Same("from game: the charge the hold has most of that fits",
            [S.Slug, S.Slug, S.Missile, null, null, null, null, null, null], fit.Modules.Select(m => m.ChargeTypeId));
        Same("from game: drones in the bay, fighters in squadrons", ["970900 5/0", "970950 9/9", "970950 3/3"],
            fit.Drones.Select(x => $"{x.TypeId} {x.Count}/{x.Active}"));
        Check("from game: an implant and a booster", fit.Implants.SequenceEqual([S.Implant]) && fit.Boosters.SequenceEqual([S.Booster]));
        Same("from game: the cargo, an unknown type left out", [S.Slug, S.SlugLarge, S.Crystal, S.Missile], fit.Cargo.Select(c => c.TypeId));
        Check("from game: a module with no state of its own starts online, one that cycles active",
            fit.Modules[0].State == ModuleState.Active && fit.Modules[4].State == ModuleState.Online);

        Check("from game: the flags a fit is made of",
            new[] { "HiSlot0", "MedSlot3", "LoSlot7", "RigSlot1", "SubSystemSlot2", "DroneBay", "FighterBay", "FighterTube2" }.All(ExistingShips.IsFitted)
            && !new[] { "Cargo", "Hangar", "FleetHangar", "SpecializedFuelBay" }.Any(ExistingShips.IsFitted));

        // The state a module starts in.
        await d.LoadTypesAsync([S.Cloak, S.Mjd, S.Lance, S.Portal, S.Plate, S.Gun]);
        Equal("default state: a cloak starts online", ModuleState.Online, EftFormat.DefaultState(d, d.Type(S.Cloak)));
        Equal("default state: a micro jump drive starts online", ModuleState.Online, EftFormat.DefaultState(d, d.Type(S.Mjd)));
        Equal("default state: a lance starts online", ModuleState.Online, EftFormat.DefaultState(d, d.Type(S.Lance)));
        Equal("default state: a portal generator starts online", ModuleState.Online, EftFormat.DefaultState(d, d.Type(S.Portal)));
        Equal("default state: a plate is online", ModuleState.Online, EftFormat.DefaultState(d, d.Type(S.Plate)));
        Equal("default state: a gun is active", ModuleState.Active, EftFormat.DefaultState(d, d.Type(S.Gun)));
        Check("default state: what can be switched on", EftFormat.CanActivate(d, d.Type(S.Gun)) && !EftFormat.CanActivate(d, d.Type(S.Plate)));
    }

    private static void ToGame(World w)
    {
        var d = w.Data;
        var fit = RoundTrip();
        fit.Modules.Add(Online(S.NoSlot));
        fit.Drones.Add(new FitDrone(S.Fighter, 9, 9));
        fit.Drones.Add(new FitDrone(S.Fighter, 2, 0));
        fit.Drones.Add(new FitDrone(S.Drone, 1, 0));
        fit.Modules.Add(On(S.Gun, S.Ore));
        var items = GameFittings.ToItems(fit, d, out var skipped);
        Same("to game: slots numbered by rack, in fit order",
            ["970300 HiSlot0", "970300 HiSlot1", "970301 HiSlot2", "970400 MedSlot0", "970401 MedSlot1", "970500 LoSlot0", "970501 LoSlot1", "970600 RigSlot0", "970300 HiSlot3"],
            items.Where(i => i.Flag.Contains("Slot")).Select(i => $"{i.TypeId} {i.Flag}"));
        Same("to game: one line a type in each bay", ["970900 DroneBay 6", "970950 FighterBay 11"],
            items.Where(i => i.Flag.EndsWith("Bay", StringComparison.Ordinal)).Select(i => $"{i.TypeId} {i.Flag} {i.Quantity}"));
        // Ore is in the hold already; a slug load is 1 m³ ÷ 0.01 m³, a missile load 0.5 ÷ 0.05.
        Same("to game: the cargo, then a load of each charge not in it", ["970990 100", "970800 100", "970810 10"],
            items.Where(i => i.Flag == "Cargo").Select(i => $"{i.TypeId} {i.Quantity}"));
        Same("to game: what a fitting has no place for", [S.NoSlot, S.Implant, S.Booster], skipped);
    }
}
