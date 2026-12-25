using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using static EveConsole.Tools.FittingCheck.Checks;
using S = EveConsole.Tools.FittingCheck.Sde;

namespace EveConsole.Tools.FittingCheck;

/// <summary>
/// The cargo of a contracted haul (ContractedCargoVm) on the UI thread: the manifest with its
/// volume, packaged where the item has a packaged size, over the ship's limit said, quantities
/// edited, lines removed, and a list pasted from the game added or put in place, with names it
/// does not know named back. Here because this program has a UI thread and made-up items.
/// </summary>
internal static class CargoChecks
{
    private const int Crate = 970_995, Barrel = 970_996;

    private static async Task<bool> Until(Func<bool> done, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(20);
        }
        return true;
    }

    private static string Totals(double m3) => string.Format(WorklistText.ContractedTotals, CourierCargoRowVm.M3(m3));
    private static string Over(double m3, double limit) => string.Format(WorklistText.ContractedTotalsOver, CourierCargoRowVm.M3(m3), CourierCargoRowVm.M3(limit));

    public static async Task RunAsync(World w)
    {
        await w.WithAsync(db =>
        {
            // A crate takes 10 m3 assembled and 4 packaged; a barrel has no packaged size.
            db.SdeTypes.Add(new SdeType { TypeId = Crate, GroupId = 970_090, Name = "Haul Crate", Published = true, PortionSize = 1, Volume = 10, PackagedVolume = 4 });
            db.SdeTypes.Add(new SdeType { TypeId = Barrel, GroupId = 970_090, Name = "Haul Barrel", Published = true, PortionSize = 1, Volume = 2.5 });
        });

        var vm = new ContractedCargoVm(new GameData(w.Db), "Sys-Alpha → Sys-Bravo", 100, [(Crate, "Haul Crate", 10), (Barrel, "Haul Barrel", 4)]);
        Check("cargo: the route and the limit", vm.Route == "Sys-Alpha → Sys-Bravo" && vm.LimitM3 == 100 && vm.HasRows);
        // 10 crates packaged (40 m3) and 4 barrels (10 m3).
        Check("cargo: the manifest's volume, packaged where it can be", await Until(() => vm.TotalsText == Totals(50)), vm.TotalsText);
        Check("cargo: under the limit", !vm.IsOver);
        Equal("cargo: a line's volume", CourierCargoRowVm.M3(40), vm.Rows[0].VolumeText);

        vm.Rows[0].Quantity = 20;
        Check("cargo: more crates, still under", !vm.IsOver && vm.TotalsText == Totals(90), vm.TotalsText);
        vm.Rows[0].Quantity = 30;
        Check("cargo: over the limit, said", vm.IsOver && vm.TotalsText == Over(130, 100), vm.TotalsText);
        vm.Rows[0].Quantity = 30;
        vm.Rows[0].Quantity = -5;
        Check("cargo: a quantity below nothing is none", vm.Rows[0].Units == 0 && vm.TotalsText == Totals(10) && vm.Cargo.SequenceEqual([(Barrel, 4L)]), vm.TotalsText);
        vm.Rows[0].Quantity = null;
        Check("cargo: a quantity cleared is none", vm.Rows[0].Units == 0);
        vm.Remove(vm.Rows[1]);
        Check("cargo: nothing left to carry", !vm.HasRows && vm.Cargo.Count == 0 && vm.TotalsText == Totals(0));

        // Pasted from the game: added to what is there, summed with a line already on it.
        vm.PasteText = "";
        await vm.AddPastedAsync();
        Equal("paste: nothing pasted, said", MarketText.CourierCargoNothingPasted, vm.Message);
        vm.PasteText = "Haul Crate\t3\nhaul barrel x 2\n5 Haul Crate\nNo Such Thing 7\n";
        await vm.AddPastedAsync();
        Check("paste: the lines it knows added, summed with the crate already there", vm.Cargo.OrderBy(c => c.TypeId).SequenceEqual([(Crate, 8L), (Barrel, 2L)]),
              string.Join(", ", vm.Cargo));
        Equal("paste: the names it does not know, named back", string.Format(WorklistText.ContractedUnknown, "No Such Thing"), vm.Message);
        Check("paste: kept to be mended", vm.PasteText.Length > 0);
        var barrel = vm.Rows.Single(r => r.TypeId == Barrel);
        Check("paste: a new line named and sized", barrel.TypeName == "Haul Barrel" && barrel.UnitM3 == 2.5);

        vm.PasteText = "Nothing Known 4";
        await vm.ReplacePastedAsync();
        Check("paste: nothing known keeps the list", vm.Cargo.Count == 2 && vm.Message == string.Format(WorklistText.ContractedUnknown, "Nothing Known"));
        vm.PasteText = "Haul Barrel 6";
        await vm.ReplacePastedAsync();
        Check("paste: in place of the list", vm.Cargo.SequenceEqual([(Barrel, 6L)]) && vm.Message == "" && vm.PasteText == "", string.Join(", ", vm.Cargo));
        Check("paste: its volume", vm.TotalsText == Totals(15) && !vm.IsOver, vm.TotalsText);

        // No limit: never over.
        var free = new ContractedCargoVm(new GameData(w.Db), "anywhere", 0, [(S.Ore, "Test Ore", 1_000_000)]);
        Check("cargo: no limit, never over", await Until(() => free.TotalsText == Totals(100_000)) && !free.IsOver, free.TotalsText);
    }
}
