using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using static Checks;

/// <summary>
/// What a sale posting's places hold (PostingLocations): a station, an owner there, a hangar or
/// division, a container at any depth; what can be handed over and what cannot; an item two
/// owners' lists both hold counted once; and the tree the picker offers.
/// </summary>
static class PostingPlacesChecks
{
    const long Outsider  = 90_910_019;             // seen, no token: not ours to sell
    const long Citadel   = 1_040_910_000_001;      // a structure with a name
    const long Unnamed   = 60_919_999;             // a station the app has no name for
    const long Office    = 3_100_000_001, Sag1Box = 3_100_000_002, Box = 3_100_000_003, Inner = 3_100_000_004;
    const long Hull      = 3_100_000_005, Shared  = 3_100_000_006;

    static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    static void Item(Seed s, long id, long owner, string ownerType, int typeId, int qty, long root, long parent, string flag,
                     bool singleton = false, string rootType = "station") =>
        s.Db.EsiAssets.Add(new CharacterAsset
        {
            ItemId = id, OwnerId = owner, OwnerType = ownerType, TypeId = typeId, Quantity = qty, IsSingleton = singleton,
            LocationId = parent, LocationType = parent == root ? rootType : "item", LocationFlag = flag,
            RootLocationId = root, RootLocationType = rootType,
        });

    static long _next = 3_200_000_000;
    static long Loose(Seed s, long owner, string ownerType, int typeId, int qty, long root, long parent, string flag, string rootType = "station")
    {
        var id = Interlocked.Increment(ref _next);
        Item(s, id, owner, ownerType, typeId, qty, root, parent, flag, rootType: rootType);
        return id;
    }

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        const string Char = "character", Corp = "corporation";
        await using var w = await newWorld(s =>
        {
            foreach (var c in s.Db.Characters) c.RefreshToken = "made-up-token";
            foreach (var c in s.Db.Corporations) c.RefreshToken = "made-up-token";
            s.Db.Characters.Add(new Character { Id = Outsider, Name = "Outsider", CorporationId = Map.OwnCorp });
            s.Db.EsiStructureNames.Add(new StructureName { StructureId = Citadel, Name = "Test Citadel", SolarSystemId = Map.SysHub });
            s.Db.EsiCorpDivisions.Add(new CorpDivision { CorporationId = Map.OwnCorp, Division = 1, DivisionType = "hangar", Name = "Ore" });
            s.Db.EsiCorpDivisions.Add(new CorpDivision { CorporationId = Map.OwnCorp, Division = 1, DivisionType = "wallet", Name = "Master" });

            // Pilot A at the hub: a hull with cargo in it, loose stock, a box with a box inside it.
            Item(s, Hull, Map.PilotA, Char, Map.Frig, 1, Map.Hub, Map.Hub, "Hangar", singleton: true);
            Loose(s, Map.PilotA, Char, Map.MinA, 70, Map.Hub, Hull, "Cargo");
            Loose(s, Map.PilotA, Char, Map.MinA, 100, Map.Hub, Map.Hub, "Hangar");
            Item(s, Box, Map.PilotA, Char, Map.Junk, 1, Map.Hub, Map.Hub, "Hangar", singleton: true);
            Loose(s, Map.PilotA, Char, Map.MinB, 50, Map.Hub, Box, "Unlocked");
            Item(s, Inner, Map.PilotA, Char, Map.Junk, 1, Map.Hub, Box, "Unlocked", singleton: true);
            Loose(s, Map.PilotA, Char, Map.MinC, 30, Map.Hub, Inner, "Unlocked");
            Loose(s, Map.PilotA, Char, Map.MinA, 5, Map.Hub, Map.Hub, "Deliveries");
            Loose(s, Map.PilotA, Char, Map.MinA, 7, Map.Hub, Map.Hub, "AssetSafety");

            // The same stack in both pilots' lists: Pilot B's list is the newer.
            Item(s, Shared, Map.PilotA, Char, Map.MinA, 8, Map.Hub, Map.Hub, "Hangar");
            Item(s, Shared, Map.PilotB, Char, Map.MinA, 9, Map.Hub, Map.Hub, "Hangar");
            s.Db.AssetSnapshots.Add(new AssetSnapshot { OwnerId = Map.PilotA, OwnerType = Char, Kind = "assets", AsOf = Now.AddHours(-2), PolledAt = Now.AddHours(-2) });
            s.Db.AssetSnapshots.Add(new AssetSnapshot { OwnerId = Map.PilotB, OwnerType = Char, Kind = "assets", AsOf = Now.AddHours(-1), PolledAt = Now.AddHours(-1) });

            // The corporation's office: a named division, an unnamed one with a box, and deliveries.
            Item(s, Office, Map.OwnCorp, Corp, 27, 1, Map.Hub, Map.Hub, "OfficeFolder", singleton: true);
            Loose(s, Map.OwnCorp, Corp, Map.MinB, 10, Map.Hub, Office, "CorpSAG1");
            Item(s, Sag1Box, Map.OwnCorp, Corp, Map.Junk, 1, Map.Hub, Office, "CorpSAG2", singleton: true);
            Loose(s, Map.OwnCorp, Corp, Map.MinC, 20, Map.Hub, Sag1Box, "CorpSAG2");
            Loose(s, Map.OwnCorp, Corp, Map.MinA, 3, Map.Hub, Map.Hub, "CorpDeliveries");

            // Elsewhere, and someone else's.
            Loose(s, Map.PilotB, Char, Map.MinA, 40, Citadel, Citadel, "Hangar", rootType: "structure");
            Loose(s, Map.PilotB, Char, Map.MinA, 1, Unnamed, Unnamed, "Hangar");
            Loose(s, Outsider, Char, Map.MinA, 1_000, Map.Hub, Map.Hub, "Hangar");
            Loose(s, Map.PilotA, Char, Map.MinA, 2, 30_910_001, 30_910_001, "Hangar", rootType: "solar_system");
        });

        await using var db = w.Factory.CreateDbContext();
        static SalePostingLocation P(int id, long station, string ownerType = "", long owner = 0, string flag = "", long box = 0) =>
            new() { Id = id, StationId = station, OwnerType = ownerType, OwnerId = owner, Flag = flag, ContainerId = box };
        static string Show(Dictionary<int, long> u) => string.Join(", ", u.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));

        // ── What the places hold ──
        Check("contents: no places, nothing", (await PostingLocations.ContentsAsync(db, [], onlyPackaged: false)).Count == 0);

        var held = await PostingLocations.ContentsAsync(db,
            [P(1, Map.Hub, Char, Map.PilotA, "Hangar"), P(2, Map.Hub, Char, Map.PilotA, "Hangar", Box), P(3, Map.Hub), P(4, Citadel)], onlyPackaged: false);
        // Pilot A's hangar: the hull, the loose 100, what is in the box at any depth; not the hull's
        // cargo, not the boxes themselves, not the shared stack (Pilot B's list is newer).
        Check("contents: a pilot's hangar", Show(held[1]) == $"{Map.MinA}=100, {Map.MinB}=50, {Map.MinC}=30, {Map.Frig}=1", Show(held[1]));
        Check("contents: a place an earlier one took everything from", held[2].Count == 0, Show(held[2]));
        // The rest at the hub: deliveries 5, the shared 9, corp deliveries 3; the divisions' 10 and 20.
        // Not asset safety, the office, nor the stranger's thousand.
        Check("contents: everything else at the station", Show(held[3]) == $"{Map.MinA}=17, {Map.MinB}=10, {Map.MinC}=20", Show(held[3]));
        Check("contents: a structure", Show(held[4]) == $"{Map.MinA}=40", Show(held[4]));

        var boxed = await PostingLocations.ContentsAsync(db,
            [P(5, Map.Hub, Char, Map.PilotA, "Hangar", Box), P(6, Map.Hub, Corp, 0, "CorpSAG1"), P(7, Map.Hub, Char, Map.PilotA, "Hangar"),
             P(8, Map.Hub, Corp, Map.OwnCorp, "CorpSAG2", Sag1Box), P(9, Map.Hub, Char, Map.PilotB)], onlyPackaged: true);
        Check("contents: a box, the box inside it too", Show(boxed[5]) == $"{Map.MinB}=50, {Map.MinC}=30", Show(boxed[5]));
        Check("contents: any corporation's division", Show(boxed[6]) == $"{Map.MinB}=10", Show(boxed[6]));
        Check("contents: only packaged leaves the hull out", Show(boxed[7]) == $"{Map.MinA}=100", Show(boxed[7]));
        Check("contents: a box in a division", Show(boxed[8]) == $"{Map.MinC}=20", Show(boxed[8]));
        Check("contents: the newer list's copy of a shared stack", Show(boxed[9]) == $"{Map.MinA}=9", Show(boxed[9]));

        // ── The tree ──
        var tree = await PostingLocations.TreeAsync(db);
        var unnamed = string.Format(SalesText.LocationNumbered, Unnamed);
        Check("tree: stations by name, one without a name first", tree.Select(n => n.Label).SequenceEqual([unnamed, Map.NameOf(Map.Hub), "Test Citadel"]),
              string.Join(" | ", tree.Select(n => n.Label)));
        Check("tree: no system-wide root", tree.All(n => n.Place.StationId != 30_910_001));
        var hub = tree.Single(n => n.Place.StationId == Map.Hub);
        Check("tree: a station's node", hub is { Kind: "station" } && hub.Place.OwnerType == "" && hub.Place.Flag == "");
        Check("tree: pilots by name, then the corporation", hub.Children.Select(n => n.Label).SequenceEqual([
            string.Format(SalesText.LocationPersonalOwner, "Pilot A"), string.Format(SalesText.LocationPersonalOwner, "Pilot B"),
            string.Format(SalesText.LocationCorpOwner, "Test Corp")]), string.Join(" | ", hub.Children.Select(n => n.Label)));
        Check("tree: no stranger", hub.Children.All(n => n.Place.OwnerId != Outsider));

        var pilotA = hub.Children[0];
        Check("tree: a pilot's hangars, not asset safety", pilotA.Children.Select(n => n.Label).SequenceEqual([SalesText.LocationHangar, SalesText.LocationDeliveries]),
              string.Join(" | ", pilotA.Children.Select(n => n.Label)));
        var hangar = pilotA.Children[0];
        Check("tree: a hangar's place", hangar is { Kind: "division" } && hangar.Place is { OwnerType: Char, OwnerId: Map.PilotA, Flag: "Hangar", ContainerId: 0 });
        Check("tree: the box, not the hull", hangar.Children.Count == 1 && hangar.Children[0].ItemId == Box, string.Join(" | ", hangar.Children.Select(n => n.Label)));
        var box = hangar.Children[0];
        string Holds(int n) => string.Format(SalesText.PlacesContainerHolds, "Test Junk", Plurals.Format(SalesText.ResourceManager, nameof(SalesText.PlacesItemsOther), n));
        Check("tree: a box, what it holds at any depth", box is { Kind: "container", OwnerId: Map.PilotA, OwnerIsCorporation: false } && box.Label == Holds(2), box.Label);
        Check("tree: a box's place", box.Place is { StationId: Map.Hub, OwnerType: Char, OwnerId: Map.PilotA, Flag: "Hangar", ContainerId: Box });
        Check("tree: the box in the box", box.Children.Count == 1 && box.Children[0] is { ItemId: Inner } inner && inner.Label == Holds(1) && inner.Place.ContainerId == Inner
                                          && inner.Place.Flag == "Hangar");

        var corp = hub.Children[2];
        Check("tree: divisions in order, named where the corporation named them", corp.Children.Select(n => n.Label).SequenceEqual([
            string.Format(SalesText.LocationDivisionNamed, 1, "Ore"), string.Format(SalesText.LocationDivision, 2), SalesText.LocationDeliveries]),
              string.Join(" | ", corp.Children.Select(n => n.Label)));
        Check("tree: a corporation's box", corp.Children[1].Children is [{ ItemId: Sag1Box, OwnerIsCorporation: true, OwnerId: Map.OwnCorp }]);
        Check("tree: a division's place", corp.Children[0].Place is { OwnerType: Corp, OwnerId: Map.OwnCorp, Flag: "CorpSAG1" });
        Check("tree: a pilot with only the shared stack", hub.Children[1].Children is [{ Label: var l }] && l == SalesText.LocationHangar);
    }
}
