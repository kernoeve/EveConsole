using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// The Assets list's blueprint columns: ME, TE and runs beside the blueprints whose details are known, blank beside
/// everything else, an original said to be one, and all three filtered and sorted as numbers.
/// </summary>
internal static class AssetChecks
{
    private const long Pilot = 90_000_701, Other = 90_000_702;
    private const long Bpo = 1_000_701, Bpc = 1_000_702, NewBpc = 1_000_703, Ore = 1_000_704, WornBpc = 1_000_705;
    private const int  Print = 700_001, Mineral = 700_002, Station = 60_000_701;

    public static async Task RunAsync(World world)
    {
        await world.ClearAsync("EsiAssets", "EsiBlueprints", "EsiIndustryJobs");
        await world.WithAsync(db =>
        {
            db.Characters.Add(new Character { Id = Pilot, Name = "Asset Pilot" });
            db.EsiAssets.AddRange(
                Asset(Bpo, Print, isCopy: false), Asset(Bpc, Print, isCopy: true), Asset(NewBpc, Print, isCopy: true),
                Asset(Ore, Mineral, isCopy: null, quantity: 500), Asset(WornBpc, Print, isCopy: true));
            db.EsiBlueprints.AddRange(
                Blueprint(Pilot, Bpo, me: 0, te: 0, runs: -1),
                Blueprint(Pilot, Bpc, me: 10, te: 20, runs: 9),
                Blueprint(Pilot, WornBpc, me: 2, te: 4, runs: 100),
                // Someone else's list, with the same item id: never this owner's details.
                Blueprint(Other, NewBpc, me: 7, te: 7, runs: 7));
            db.EsiIndustryJobs.Add(new IndustryJob
            {
                JobId = 700_501, OwnerId = Pilot, OwnerType = "character", ActivityId = 1, Status = "active", Runs = 3,
                BlueprintId = Bpc, BlueprintTypeId = Print, ProductTypeId = Mineral, FacilityId = Station,
            });
        });

        var list = new AssetList();
        var page = await list.PageAsync(new AssetQuery(PersonalOnly: false, []), 0, 100);
        var byId = page.Rows.Where(r => !r["Item Id"].StartsWith('-')).ToDictionary(r => long.Parse(r["Item Id"]));

        Equal("an unresearched original: ME", "0", byId[Bpo]["ME"]);
        Equal("an unresearched original: TE", "0", byId[Bpo]["TE"]);
        Equal("an original says so", AssetsText.AssetRunsOriginal, byId[Bpo]["Runs"]);
        Equal("a copy: ME, TE and runs", "10 20 9", $"{byId[Bpc]["ME"]} {byId[Bpc]["TE"]} {byId[Bpc]["Runs"]}");
        Equal("a copy with no details yet: blank, not the other owner's", "", byId[NewBpc]["ME"] + byId[NewBpc]["TE"] + byId[NewBpc]["Runs"]);
        Equal("not a blueprint: blank", "", byId[Ore]["ME"] + byId[Ore]["TE"] + byId[Ore]["Runs"]);

        var inJob = page.Rows.Single(r => r["Item Id"] == "-1401002");
        Equal("the blueprint in a job", "10 20 9", $"{inJob["ME"]} {inJob["TE"]} {inJob["Runs"]}");
        Equal("what the job makes: blank", "", page.Rows.Single(r => r["Item Id"] == "-1401003")["ME"]);

        // As numbers: as text, 9 runs would come after 100 and "less than 10" would miss it.
        Equal("ME less than 10", Ids(Bpo, WornBpc), await IdsAsync(list, new ColumnFilter("ME", new FilterOp("<", "<"), "10")));
        Equal("ME equal to 0", Ids(Bpo), await IdsAsync(list, new ColumnFilter("ME", new FilterOp("=", "="), "0")));
        Equal("fewer than 10 runs: no originals", Ids(Bpc), await IdsAsync(list, new ColumnFilter("Runs", new FilterOp("<", "<"), "10")));

        foreach (var descending in new[] { false, true })
        {
            var sorted = await list.PageAsync(new AssetQuery(false, [], "Runs", descending), 0, 100);
            var shown = sorted.Rows.Where(r => !r["Item Id"].StartsWith('-')).Take(2).Select(r => r["Runs"]);
            Equal($"sorted by runs, {(descending ? "most" : "fewest")} first, blanks last", descending ? "100 9" : "9 100", string.Join(' ', shown));
        }

        Check("the page has the columns", AssetList.BlueprintColumns.All(page.Columns.Contains));
        await world.ClearAsync("EsiAssets", "EsiBlueprints", "EsiIndustryJobs");
        await world.WithAsync(db => db.Characters.RemoveRange(db.Characters.Where(c => c.Id == Pilot)));
    }

    private static string Ids(params long[] ids) => string.Join(' ', ids.Order());

    private static async Task<string> IdsAsync(AssetList list, ColumnFilter filter)
    {
        var page = await list.PageAsync(new AssetQuery(false, [filter]), 0, 100);
        return Ids([.. page.Rows.Select(r => long.Parse(r["Item Id"])).Where(id => id > 0)]);
    }

    private static CharacterAsset Asset(long id, int type, bool? isCopy, int quantity = 1) => new()
    {
        ItemId = id, OwnerId = Pilot, OwnerType = "character", TypeId = type, LocationId = Station, LocationType = "station",
        LocationFlag = "Hangar", Quantity = quantity, IsBlueprintCopy = isCopy, RootLocationId = Station, RootLocationType = "station",
    };

    private static CharacterBlueprint Blueprint(long owner, long id, int me, int te, int runs) => new()
    {
        ItemId = id, OwnerId = owner, OwnerType = "character", TypeId = Print, LocationId = Station, LocationFlag = "Hangar",
        Quantity = runs < 0 ? -1 : -2, MaterialEfficiency = me, TimeEfficiency = te, Runs = runs,
    };
}
