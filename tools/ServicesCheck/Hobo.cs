using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// The blueprint data import (HoboImportService) from a made-up copy of its host: the manifest
/// read, every file fetched before anything is wiped, each file stored, a file the manifest no
/// longer publishes refused, a table that would be left empty put back as it was, and a table
/// much smaller than before said.
/// </summary>
internal static class HoboChecks
{
    private const string Host = "sde.hoboleaks.space";

    // What the made-up host serves, by file; a status in place of a file for a failure.
    private static readonly Dictionary<string, FakeResponse> Served = new(StringComparer.Ordinal);

    private static string Manifest(long revision, string[]? only = null, string? stale = null)
    {
        var files = (only ?? ["blueprints.json", "typematerials.json", "repackagedvolumes.json", "compressibletypes.json"])
            .Select(f => $"\"{f}\": {{ \"deprecated\": false, \"stale\": {(f == stale ? "true" : "false")}, \"md5\": \"x\", \"revision\": {(f == stale ? revision - 5 : revision)} }}");
        return $"{{ \"files\": {{ {string.Join(", ", files)}, \"retired.json\": {{ \"deprecated\": true, \"revision\": {revision + 99} }} }} }}";
    }

    private const string Blueprints = """
        {
          "9100001": { "maxProductionLimit": 300, "activities": {
              "manufacturing": { "time": 600,
                "materials": [ { "typeID": 34, "quantity": 10 }, { "typeID": 35, "quantity": 4 }, { "typeID": 34, "quantity": 10 } ],
                "products":  [ { "typeID": 9100002, "quantity": 1 } ],
                "skills":    [ { "typeID": 3380, "level": 1 } ] },
              "research_material": { "time": "210" } } },
          "9100003": { "maxProductionLimit": 10, "activities": {
              "invention": { "time": 1800,
                "products": [ { "typeID": 9100004, "quantity": 1, "probability": 0.34 } ] } } },
          "9100005": { "maxProductionLimit": 1 }
        }
        """;

    private const string TypeMaterials = """
        { "9100002": { "materials": [ { "materialTypeID": 34, "quantity": 7 }, { "materialTypeID": 35, "quantity": 2 },
                                      { "materialTypeID": 36, "quantity": 1 }, { "materialTypeID": 37, "quantity": 1 } ] } }
        """;

    public static async Task RunAsync(World world)
    {
        World.Web.Map(Host, HttpMethod.Get, "tq/{}", c => Served.TryGetValue(c.Args[0], out var r) ? r : FakeResponse.Text("not here", status: 404));
        var hobo = world.Get<HoboImportService>();
        await hobo.EnsureSchemaAsync();
        await hobo.EnsureSchemaAsync();
        Check("schema: made twice is made once", true);

        // ── The manifest ──
        Equal("manifest: none served, none read", null, await hobo.GetLatestMetaAsync());
        Served["meta.json"] = FakeResponse.Text("{ \"files\": {} }", "application/json");
        Equal("manifest: no files, none read", null, await hobo.GetLatestMetaAsync());
        Served["meta.json"] = FakeResponse.Text(Manifest(2_000, stale: "typematerials.json"), "application/json");
        var meta = await hobo.GetLatestMetaAsync();
        Check("manifest: the publication's revision, from files still kept up", meta is { Revision: 2_000 } && meta.Files.Count == 5
                                                                               && meta.Files["TYPEMATERIALS.JSON"] is { Stale: true, Revision: 1_995 }, $"{meta?.Revision}");

        // ── An import ──
        Served["blueprints.json"]        = FakeResponse.Text(Blueprints, "application/json");
        Served["typematerials.json"]     = FakeResponse.Text(TypeMaterials, "application/json");
        Served["repackagedvolumes.json"] = FakeResponse.Text("""{ "9100002": 2500, "9100004": "10.5" }""", "application/json");
        Served["compressibletypes.json"] = FakeResponse.Text("""{ "34": 9100034 }""", "application/json");

        var steps = new List<HoboImportProgress>();
        var progress = new Progress(steps);
        var warnings = await hobo.ImportAsync(progress, CancellationToken.None);
        Check("import: no warnings into empty tables", warnings.Count == 0, string.Join(" | ", warnings));
        Check("import: the manifest's stale file said", steps.Any(s => s.Detail == string.Format(SettingsText.HoboManifestFlagged, 2_000L, 1)));
        Check("import: done, the last step", steps[^1] is { Fraction: 1.0 } last && last.Detail == SettingsText.HoboImportComplete && last.Stage == SettingsText.ImportStageDone);
        // A negative fraction leaves the bar where it is (the copy set aside, a wait for the database).
        var bar = steps.Where(s => s.Fraction >= 0).ToList();
        Check("import: never going backwards", bar.Zip(bar.Skip(1)).All(p => p.Second.Fraction >= p.First.Fraction - 1e-9),
              string.Join(" | ", steps.Select(s => $"{s.Fraction:0.###} {s.Detail}")));

        var counts = await CountsAsync(world);
        Equal("import: what each table holds", "act=3 bp=3 build=1 comp=1 mat=2 prod=2 repack=2 skill=1 tm=4", counts);
        var (rev, limit, invention) = await world.ReadAsync(async db => (
            (await db.HoboBuildInfos.SingleAsync()).Revision,
            (await db.HoboBlueprints.SingleAsync(b => b.TypeId == 9_100_001)).MaxProductionLimit,
            await db.HoboBlueprintProducts.SingleAsync(p => p.TypeId == 9_100_003)));
        Check("import: the revision stored with it", rev == 2_000 && limit == 300);
        Check("import: a chance kept", invention is { Activity: "invention", ProductTypeId: 9_100_004, Probability: 0.34 });
        Equal("import: a time given as text", 210, await world.ReadAsync(db => db.HoboBlueprintActivities.Where(a => a.Activity == "research_material").Select(a => a.Time).SingleAsync()));
        Equal("import: a volume given as text", 10.5, await world.ReadAsync(db => db.HoboRepackagedVolumes.Where(v => v.TypeId == 9_100_004).Select(v => v.Volume).SingleAsync()));

        // ── A file that would empty a table: everything put back ──
        Served["meta.json"] = FakeResponse.Text(Manifest(2_001), "application/json");
        Served["compressibletypes.json"] = FakeResponse.Text("{}", "application/json");
        var lost = await Throws<ImportVerificationException>(() => hobo.ImportAsync(new Progress([]), CancellationToken.None));
        Check("verify: a table left empty refuses the import", lost is not null);
        Equal("verify: and every table is as it was", counts, await CountsAsync(world));
        Equal("verify: the revision too", 2_000L, await world.ReadAsync(db => db.HoboBuildInfos.Select(b => b.Revision).SingleAsync()));

        // ── Much smaller than before: imported, and said ──
        Served["compressibletypes.json"] = FakeResponse.Text("""{ "34": 9100034, "35": 9100035 }""", "application/json");
        Served["typematerials.json"] = FakeResponse.Text("""{ "9100002": { "materials": [ { "materialTypeID": 34, "quantity": 7 } ] } }""", "application/json");
        warnings = await hobo.ImportAsync(new Progress([]), CancellationToken.None);
        Check("smaller: under half what it held, said", warnings.Count == 1 && warnings[0].StartsWith("HoboTypeMaterials:", StringComparison.Ordinal), string.Join(" | ", warnings));
        Equal("smaller: and imported", "act=3 bp=3 build=1 comp=2 mat=2 prod=2 repack=2 skill=1 tm=1", await CountsAsync(world));
        Equal("smaller: the new revision", 2_001L, await world.ReadAsync(db => db.HoboBuildInfos.Select(b => b.Revision).SingleAsync()));
        counts = await CountsAsync(world);

        // ── Nothing wiped before every file is in hand ──
        Served["repackagedvolumes.json"] = FakeResponse.Text("down", status: 503);
        Check("download: a file that will not come stops the import", await Throws<HttpRequestException>(() => hobo.ImportAsync(new Progress([]), CancellationToken.None)) is not null);
        Equal("download: nothing was wiped", counts, await CountsAsync(world));

        Served["meta.json"] = FakeResponse.Text(Manifest(2_002, only: ["blueprints.json", "typematerials.json"]), "application/json");
        var missing = await Throws<HoboCompatibilityException>(() => hobo.ImportAsync(new Progress([]), CancellationToken.None));
        Check("manifest: files no longer published, named", missing?.MissingFiles.SequenceEqual(["repackagedvolumes.json", "compressibletypes.json"]) == true
                                                           && missing.Message == string.Format(SettingsText.HoboIncompatible, "repackagedvolumes.json, compressibletypes.json"));
        Served.Remove("meta.json");
        var unreadable = await Throws<InvalidOperationException>(() => hobo.ImportAsync(new Progress([]), CancellationToken.None));
        Equal("manifest: none, the import says so", SettingsText.HoboManifestUnreadable, unreadable?.Message);
        Equal("manifest: and nothing changed", counts, await CountsAsync(world));
    }

    private static Task<string> CountsAsync(World world) => world.ReadAsync(async db =>
        $"act={await db.HoboBlueprintActivities.CountAsync()} bp={await db.HoboBlueprints.CountAsync()} build={await db.HoboBuildInfos.CountAsync()} " +
        $"comp={await db.HoboCompressibleTypes.CountAsync()} mat={await db.HoboBlueprintMaterials.CountAsync()} prod={await db.HoboBlueprintProducts.CountAsync()} " +
        $"repack={await db.HoboRepackagedVolumes.CountAsync()} skill={await db.HoboBlueprintSkills.CountAsync()} tm={await db.HoboTypeMaterials.CountAsync()}");

    private static async Task<T?> Throws<T>(Func<Task> run) where T : Exception
    {
        try { await run(); return null; }
        catch (T ex) { return ex; }
    }

    /// <summary>Progress kept on the caller's thread, in order.</summary>
    private sealed class Progress(List<HoboImportProgress> steps) : IProgress<HoboImportProgress>
    {
        public void Report(HoboImportProgress value) => steps.Add(value);
    }
}
