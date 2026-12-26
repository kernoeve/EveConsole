using System.Globalization;
using EveConsole.Data;
using EveConsole.Services;

// ─────────────────────────────────────────────────────────────────────────────
//  Industry check
//
//  Drives the industry side of the app — the Production Calculator, the stored build costs, the
//  Worklist's job, purchase and invention planning, and customer order fulfilment — against a
//  throwaway SQLite database seeded with a small made-up industry (see World.cs). Every scenario
//  starts from a fresh copy and adds only what it is about, and every figure checked is worked
//  out by hand in the comment beside it.
//
//  WHY. A wrong industry figure does not look wrong. A material quantity one short is a job that
//  will not start in game; a job cost without its structure bonus is a margin that is not there;
//  a buy list that counts a component twice is money spent twice. Each is a plausible number on
//  screen.
// ─────────────────────────────────────────────────────────────────────────────

DbEngine.Pin(DbBackend.Sqlite);
ReactiveStart.Ensure();   // no window here to do it
CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

var scratch  = Path.Combine(Path.GetTempPath(), $"industrycheck-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
var template = Path.Combine(scratch, "template.db");

// Settings of its own: the Compare tab remembers its list on this machine, and this is not one.
AppConfig.UseProfile(Path.Combine(scratch, "profile"));

try
{
    await Map.CreateTemplateAsync(template);
    Task<World> NewWorld(Action<Seed>? seed = null) => World.CreateAsync(template, scratch, seed);

    await CalculatorChecks.RunAsync(NewWorld);
    await PlanChecks.RunAsync(NewWorld);
    await BuildCostChecks.RunAsync(NewWorld);
    await WorklistChecks.RunAsync(NewWorld);
    await GeneratorChecks.RunAsync(NewWorld);
    await ColonyChecks.RunAsync(NewWorld);
    await FulfilmentChecks.RunAsync(NewWorld);
    await ParkCompareChecks.RunAsync(NewWorld);
    await PostingPlacesChecks.RunAsync(NewWorld);
    await YieldChecks.RunAsync(NewWorld);
    await OrderChecks.RunAsync(NewWorld);
    await AgentToolChecks.RunAsync(NewWorld);
}
catch (Exception ex)
{
    Checks.Fail("the check itself", ex.ToString());
}
finally
{
    try { Directory.Delete(scratch, recursive: true); }
    catch (IOException) { /* a file still held; the temp folder is cleaned eventually */ }
}

Console.WriteLine($"Industry check: {Checks.Count} check(s), {Checks.Failures.Count} failure(s).");
foreach (var f in Checks.Failures) Console.WriteLine(f);
return Checks.Failures.Count == 0 ? 0 : 1;

/// <summary>The tally every section reports into.</summary>
static class Checks
{
    public static int Count;
    public static readonly List<string> Failures = [];

    public static void Check(string name, bool ok, string detail = "")
    {
        Count++;
        if (!ok) Failures.Add($"  FAIL  {name}{(detail.Length > 0 ? "  — " + detail : "")}");
    }

    public static void Fail(string name, string detail) => Check(name, false, detail);
}
