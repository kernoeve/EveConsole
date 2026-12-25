using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.FittingCheck.Checks;
using S = EveConsole.Tools.FittingCheck.Sde;

namespace EveConsole.Tools.FittingCheck;

/// <summary>
/// A sale posting's places picker (PostingPlacesViewModel) on the UI thread: the tree of where our
/// things are, containers named as their owners named them (asked of ESI, as ships are), the
/// filter, and places picked, kept once, moved and removed. Here because this program has the
/// made-up ESI's item names and a UI thread.
/// </summary>
internal static class PlacesChecks
{
    private const long Station = 60_970_501;
    private const long BlueBox = 9_705_001, PlainBox = 9_705_002, CorpCrate = 9_705_003;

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

    private static SalePostingService Postings(IDbContextFactory<AppDbContext> db) => new(db, new InvLevelService(db));

    public static async Task RunAsync(World w, EsiClient esi)
    {
        // Nothing of ours at a station yet (the ships elsewhere here sit nowhere in particular).
        var none = new PostingPlacesViewModel(Postings(w.Db), esi, []);
        Check("places: nothing anywhere, and it says so", await Until(() => none.Status == SalesText.PlacesNone), none.Status);

        var broken = new PostingPlacesViewModel(Postings(new Unreachable()), esi, []);
        Check("places: a database it cannot read, said", await Until(() => broken.Status == string.Format(SalesText.PlacesLoadFailed, Unreachable.Why)), broken.Status);

        await w.WithAsync(db =>
        {
            CharacterAsset Item(long id, long owner, string ownerType, int type, long parent, string flag, bool singleton = false) => new()
            {
                ItemId = id, OwnerId = owner, OwnerType = ownerType, TypeId = type, Quantity = 1, IsSingleton = singleton,
                LocationId = parent, LocationFlag = flag, LocationType = parent == Station ? "station" : "item",
                RootLocationId = Station, RootLocationType = "station",
            };
            db.EsiAssets.AddRange(
                Item(BlueBox, FakeWorld.AlphaId, "character", S.Ore, Station, "Hangar", singleton: true),
                Item(BlueBox + 10, FakeWorld.AlphaId, "character", S.Slug, BlueBox, "Unlocked"),
                Item(PlainBox, FakeWorld.AlphaId, "character", S.Ore, Station, "Hangar", singleton: true),
                Item(PlainBox + 10, FakeWorld.AlphaId, "character", S.Gun, PlainBox, "Unlocked"),
                Item(CorpCrate, FakeWorld.CorpId, "corporation", S.Ore, Station, "CorpSAG1", singleton: true),
                Item(CorpCrate + 10, FakeWorld.CorpId, "corporation", S.Drone, CorpCrate, "CorpSAG1"));
        });
        w.Fake.Alpha.ItemNames[BlueBox] = "Blue box";
        w.Fake.Corp.ItemNames[CorpCrate] = "Corp crate";

        try
        {
            var earlier = new SalePostingLocation { StationId = Station, Path = "Picked before", Title = "Kept title" };
            var vm = new PostingPlacesViewModel(Postings(w.Db), esi, [earlier]);
            Check("places: what was picked before, a copy", vm.Chosen.Count == 1 && vm.Chosen[0].Model != earlier && vm.Chosen[0].Path == "Picked before"
                                                             && vm.Chosen[0].Model.Title == "Kept title");
            Check("places: the tree", await Until(() => vm.Status == "" && vm.Nodes.Count == 1), $"{vm.Status} {vm.Nodes.Count}");

            var station = vm.Nodes[0];
            var all = station.Self().ToList();
            var boxes = all.Where(n => n.Node.Kind == "container").ToList();
            Check("places: three boxes, the corporation's too", boxes.Count == 3, string.Join(" | ", all.Select(n => n.Label)));
            var blue = boxes.Single(b => b.Node.ItemId == BlueBox);
            var plain = boxes.Single(b => b.Node.ItemId == PlainBox);
            var crate = boxes.Single(b => b.Node.ItemId == CorpCrate);
            Check("places: boxes named as their owners named them", await Until(() => blue.Label == string.Format(SalesText.PlacesNamedContainer, "Blue box", blue.Node.Label)
                                                                                    && crate.Label == string.Format(SalesText.PlacesNamedContainer, "Corp crate", crate.Node.Label)),
                  $"{blue.Label} | {crate.Label}");
            Equal("places: one never named keeps its kind", plain.Node.Label, plain.Label);
            Check("places: a box's whole way", blue.Path == $"{station.Label} › {blue.Parent!.Parent!.Label} › {blue.Parent.Label} › {blue.Label}", blue.Path);

            vm.Filter = "corp CRATE";
            Check("places: filtered by a box's name, the station kept", vm.Nodes.Count == 1 && vm.Nodes[0] == station);
            vm.Filter = "nothing by this name";
            Equal("places: filtered to nothing", 0, vm.Nodes.Count);
            vm.Filter = "  ";
            Equal("places: no words, everything", 1, vm.Nodes.Count);

            Check("places: nothing chosen, nothing to add", !await FirstAsync(vm.AddCommand.CanExecute));
            vm.Add();
            vm.Selected = blue;
            Check("places: a node chosen can be added", await FirstAsync(vm.AddCommand.CanExecute));
            vm.Add();
            vm.Add();
            Check("places: added once, with its way", vm.Chosen.Count == 2 && vm.Chosen[1].Path == blue.Path && vm.Chosen[1].Model.ContainerId == BlueBox);
            vm.Selected = station;
            vm.Add();
            Check("places: a place picked before is not added again", vm.Chosen.Count == 2);
            vm.Selected = crate;
            vm.Add();

            var blueChoice = vm.Chosen[1];
            vm.Move(blueChoice, -1);
            vm.Move(blueChoice, -1);
            vm.Move(vm.Chosen[^1], 1);
            Check("places: moved up, not past the top or the bottom", vm.Chosen[0] == blueChoice && vm.Chosen[^1].Model.ContainerId == CorpCrate);
            vm.Remove(vm.Chosen[1]);
            var result = vm.Result();
            Check("places: what it closes with, in order", result.Select(r => r.ContainerId).SequenceEqual([BlueBox, CorpCrate])
                                                         && result[1] is { OwnerType: "corporation", OwnerId: FakeWorld.CorpId, Flag: "CorpSAG1" });

            var noEsi = new PostingPlacesViewModel(Postings(w.Db), null, []);
            Check("places: no ESI, the boxes by their kind", await Until(() => noEsi.Nodes.Count == 1)
                  && noEsi.Nodes[0].Self().Where(n => n.Node.Kind == "container").All(n => n.Label == n.Node.Label));
        }
        finally
        {
            await w.WithAsync(db => db.EsiAssets.RemoveRange(db.EsiAssets.Where(a => a.RootLocationId == Station)));
        }
    }

    private static async Task<bool> FirstAsync(IObservable<bool> can)
    {
        // The command says what it can do as soon as it is asked; one that never answers is a fail.
        var tcs = new TaskCompletionSource<bool>();
        using var _ = can.Subscribe(v => tcs.TrySetResult(v));
        return await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(5))) == tcs.Task && tcs.Task.Result;
    }

    /// <summary>A database that cannot be opened.</summary>
    private sealed class Unreachable : IDbContextFactory<AppDbContext>
    {
        public const string Why = "the database is not there";
        public AppDbContext CreateDbContext() => throw new InvalidOperationException(Why);
    }
}
