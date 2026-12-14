using EveConsole.Controls;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Fitting;
using static EveConsole.Tools.FittingCheck.Checks;
using static EveConsole.Tools.FittingCheck.World;
using S = EveConsole.Tools.FittingCheck.Sde;

namespace EveConsole.Tools.FittingCheck;

/// <summary>
/// The finder's catalogue: what each item is to a fit, search, the charges a module takes, and
/// every reason the fitting tool gives for refusing a module. Then the structure fitting picker's
/// lists, which go by the slot effects' ids.
/// </summary>
internal static class CatalogChecks
{
    public static async Task RunAsync(World w)
    {
        var catalog = await FittingCatalog.LoadAsync(w.Data, w.Db);
        Kinds(catalog);
        await ChargesAsync(catalog);
        await WhyNotAsync(w, catalog);
        await StructurePickerAsync(w);
    }

    private static void Kinds(FittingCatalog c)
    {
        Check("catalog: unpublished items are left out", c.Find(S.Unpublished) is null && c.Find(S.SubHidden) is null && c.Find(S.Character) is null);
        (int Type, CatalogKind Kind, FitSlot Slot)[] expected =
        [
            (S.Hull, CatalogKind.Hull, FitSlot.None), (S.Gun, CatalogKind.Module, FitSlot.High), (S.Hardener, CatalogKind.Module, FitSlot.Mid),
            (S.Plate, CatalogKind.Module, FitSlot.Low), (S.Rig, CatalogKind.Rig, FitSlot.Rig), (S.SubA, CatalogKind.Subsystem, FitSlot.Subsystem),
            (S.StructureService, CatalogKind.Module, FitSlot.Service), (S.StructureRig, CatalogKind.Rig, FitSlot.Rig),
            (S.Slug, CatalogKind.Charge, FitSlot.None), (S.Drone, CatalogKind.Drone, FitSlot.None), (S.Fighter, CatalogKind.Fighter, FitSlot.None),
            (S.Implant, CatalogKind.Implant, FitSlot.None), (S.Booster, CatalogKind.Booster, FitSlot.None), (S.Ore, CatalogKind.Item, FitSlot.None),
            (S.NoSlot, CatalogKind.Item, FitSlot.None),
        ];
        foreach (var (type, kind, slot) in expected)
            Check($"catalog: {type} is a {kind} for the {slot} slot", c.Find(type) is { } e && e.Kind == kind && e.Slot == slot,
                c.Find(type) is { } f ? $"{f.Kind} {f.Slot}" : "missing");

        Check("catalog: labels by kind", c.Find(S.Gun)!.SlotLabel == FittingText.FinderHigh && c.Find(S.Hardener)!.SlotLabel == FittingText.FinderMid
            && c.Find(S.Plate)!.SlotLabel == FittingText.FinderLow && c.Find(S.StructureService)!.SlotLabel == FittingText.FinderService
            && c.Find(S.Rig)!.SlotLabel == FittingText.FinderRig && c.Find(S.SubA)!.SlotLabel == FittingText.FinderSubsystem
            && c.Find(S.Slug)!.SlotLabel == FittingText.FinderCharge && c.Find(S.Drone)!.SlotLabel == FittingText.FinderDrone
            && c.Find(S.Fighter)!.SlotLabel == FittingText.FinderFighter && c.Find(S.Implant)!.SlotLabel == FittingText.KindImplant
            && c.Find(S.Booster)!.SlotLabel == FittingText.KindBooster);
        Equal("catalog: a hull's label is its group", "Test Cruiser", c.Find(S.Hull)!.SlotLabel);
        Equal("catalog: an item's label is its group", "Test Mineral", c.Find(S.Ore)!.SlotLabel);
        Equal("catalog: a module with no rack has no label", "", (c.Find(S.Gun)! with { Slot = FitSlot.None }).SlotLabel);
        Equal("catalog: shown by name", "Test Railgun", c.Find(S.Gun)!.ToString());
        Equal("catalog: grouped as the market groups it", 970_002, c.Find(S.Gun)!.MarketGroupId);
        Check("catalog: the market's groups", c.MarketGroups.TryGetValue(970_002, out var g) && g.ParentId == 970_001 && g.Name == "Test Turrets");

        Same("catalog: search by every word", [S.Gun], c.Search("railgun test").Select(e => e.TypeId));
        Same("catalog: search by group", [S.Hardener], c.Search("shield hardener").Select(e => e.TypeId));
        Same("catalog: search within kinds", [S.Crystal, S.SlugLarge, S.SlugFat, S.Slug],
            c.Search("test", new HashSet<CatalogKind> { CatalogKind.Charge }).Where(e => e.GroupId == S.GAmmo).Select(e => e.TypeId));
        Check("catalog: in the order of the names shown", c.Entries.Select(e => e.DisplayName).SequenceEqual(c.Entries.Select(e => e.DisplayName).Order(StringComparer.CurrentCulture)));
    }

    private static async Task ChargesAsync(FittingCatalog c)
    {
        // The large slug is the wrong size, the oversized one does not fit in the gun.
        Same("charges: what a gun takes", [S.Crystal, S.Slug], (await c.ChargesForAsync(S.Gun)).Select(e => e.TypeId));
        Same("charges: asked again, the same", [S.Crystal, S.Slug], (await c.ChargesForAsync(S.Gun)).Select(e => e.TypeId));
        Same("charges: what a launcher takes, any size", [S.Bomb, S.Pod, S.Missile], (await c.ChargesForAsync(S.Launcher)).Select(e => e.TypeId));
        Equal("charges: a module with no charge group", 0, (await c.ChargesForAsync(S.Plate)).Count);
        Same("charges: a remote repairer takes paste", [S.Paste], (await c.ChargesForAsync(S.AncillaryRemoteArmor)).Select(e => e.TypeId));
    }

    private static async Task WhyNotAsync(World w, FittingCatalog c)
    {
        async Task<string?> Why(FitDefinition fit, int type) => await c.WhyNotAsync((await w.RunAsync(fit)).E, type);

        Equal("why not: it fits", null, await Why(Fit(S.Hull), S.Gun));
        Equal("why not: no slot at all", string.Format(FittingText.WhyNotNoSlot, "Test Loose Module"), await Why(Fit(S.Hull), S.NoSlot));
        Equal("why not: the high slots are full", FittingText.NoFreeHigh,
            await Why(Fit(S.Hull, On(S.Smartbomb), On(S.Smartbomb), On(S.Smartbomb), On(S.Smartbomb)), S.Gun));
        Equal("why not: the mid slots are full", FittingText.NoFreeMid,
            await Why(Fit(S.Hull, On(S.Web), On(S.Web), On(S.Web), On(S.Web)), S.Hardener));
        Equal("why not: the low slots are full", FittingText.NoFreeLow, await Why(Fit(S.Hull, On(S.Plate), On(S.Plate), On(S.Plate)), S.HeatSink));
        Equal("why not: the rig slots are full", FittingText.NoFreeRig, await Why(Fit(S.Hull, On(S.Rig), On(S.Rig)), S.Rig));
        Equal("why not: no turret hardpoint left", FittingText.WhyNotNoTurret, await Why(Fit(S.Hull, On(S.Gun), On(S.Gun)), S.Gun));
        Equal("why not: no launcher hardpoint left", FittingText.WhyNotNoLauncher, await Why(Fit(S.Hull, On(S.Launcher)), S.Launcher));
        Equal("why not: the wrong rig size", FittingText.WhyNotRigSize, await Why(Fit(S.Hull), S.LargeRig));
        Equal("why not: the right rig size", null, await Why(Fit(S.Hull), S.Rig));
        Equal("why not: only so many of a group", string.Format(FittingText.WhyNotMaxGroup, 1d), await Why(Fit(S.Hull, On(S.Afterburner)), S.Mwd));
        Equal("why not: only so many of a type", string.Format(FittingText.WhyNotMaxType, 2d), await Why(Fit(S.Hull, On(S.Hardener), On(S.Hardener)), S.Hardener));
        Equal("why not: restricted to other hulls", string.Format(FittingText.WhyNotHull, "Test Carrier Cannon", "Testbed Cruiser"), await Why(Fit(S.Hull), S.Restricted));
        Equal("why not: restricted to its group of hulls", null, await Why(Fit(S.Carrier), S.Restricted));
        Equal("why not: restricted to its hull", null, await Why(Fit(S.Destroyer), S.Restricted));
        Equal("why not: a subsystem for another hull", FittingText.WhyNotSubsystemHull, await Why(Fit(S.Strategic), S.SubOther));
        Equal("why not: a subsystem's position taken", FittingText.WhyNotSubsystemFilled, await Why(Fit(S.Strategic, Online(S.SubA)), S.SubA2));
        Equal("why not: another position", null, await Why(Fit(S.Strategic, Online(S.SubA)), S.SubB));
        Equal("why not: every position taken", FittingText.NoFreeSubsystem, await Why(Fit(S.Strategic, Online(S.SubA), Online(S.SubB)), S.SubA2));
        Equal("why not: the service slots are full", FittingText.NoFreeService,
            await Why(Fit(S.Citadel, Online(S.StructureService), Online(S.StructureService)), S.StructureService));
    }

    private static async Task StructurePickerAsync(World w)
    {
        var options = new FittingOptionService(w.Db);
        Same("picker: high slot structure modules", ["Test Structure Launcher"], (await options.OptionsAsync(FittingBand.High, S.Citadel)).Select(o => o.Name));
        Same("picker: rigs of the hull's size", ["Test Structure Rig"], (await options.OptionsAsync(FittingBand.Rig, S.Citadel)).Select(o => o.Name));
        Same("picker: rigs for a hull with no size", ["Test Huge Structure Rig", "Test Structure Rig"],
            (await options.OptionsAsync(FittingBand.Rig, S.Strategic)).Select(o => o.Name).Order());
        Same("picker: services", ["Test Structure Service"], (await options.OptionsAsync(FittingBand.Service, S.Citadel)).Select(o => o.Name));
        Equal("picker: no structure module goes in a mid slot", 0, (await options.OptionsAsync(FittingBand.Mid, S.Citadel)).Count);
        Equal("picker: ship modules are not structure modules", 0, (await options.OptionsAsync(FittingBand.Low, S.Citadel)).Count);
        Equal("picker: a band with no effect", 0, (await options.OptionsAsync((FittingBand)99, S.Citadel)).Count);
        var o = (await options.OptionsAsync(FittingBand.High, S.Citadel)).Single();
        Check("picker: an option shows its name and group", o.ToString() == "Test Structure Launcher" && o.DisplayName == o.Name
            && o.DisplayGroupName == "Test Structure Module" && o.GroupId == S.GStructureModule);
    }
}
