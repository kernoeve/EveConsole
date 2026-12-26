using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

// What the search box finds: in the game's data, in the database, and in EVE through a signed-in character, or why it couldn't ask.
internal static class SearchChecks
{
    private static string Said(IEnumerable<Found> found) => string.Join(", ", found.Select(f => $"{f.Kind}:{f.Name}").Order(StringComparer.Ordinal));

    public static async Task RunAsync(World world)
    {
        await world.ClearAsync("Characters", "Corporations", "EsiRoles", "UniverseNames", "Structures", "EsiContracts");
        await using (var db = await world.Db.CreateDbContextAsync()) await FakeSeed.MapAsync(db);
        var search = world.Services.GetRequiredService<GlobalSearch>();

        // ── The game's data ──
        var sys = await search.InGameDataAsync("sys-a");
        Equal("a system and its station", "SolarSystem:Sys-Alpha, Station:Sys-Alpha I - Hub", Said(sys));
        var alpha = sys.First(f => f.Kind == FoundKind.SolarSystem);
        Equal("the system's region and security, and where it is", ("Reg-Alpha · 0.9", FakeWorld.SysAlpha, "Sys-Alpha"), (alpha.Detail, alpha.SystemId, alpha.System));
        var hub = sys.First(f => f.Kind == FoundKind.Station);
        Equal("a station leads to its system", (FakeWorld.SysAlpha, "Sys-Alpha", "Reg-Alpha"), (hub.SystemId, hub.System, hub.Detail));
        Equal("a constellation opens by its English name", "Con-Alpha", (await search.InGameDataAsync("con-alp")).Single().Key);
        Equal("words in any order", "Item:Test Component Blueprint", Said(await search.InGameDataAsync("blueprint component")));
        Equal("one letter is not a search", 0, (await search.InGameDataAsync("s")).Count);
        Check("no more than a handful of a kind", (await search.InGameDataAsync("test")).Count(f => f.Kind == FoundKind.Item) == GlobalSearch.PerKind);

        // Another import: what is new in it is found without a restart.
        await world.WithAsync(db => db.SdeTypes.Add(new SdeType { TypeId = 990_777, GroupId = 900_018, Name = "Harness Newcomer", Published = true }));
        Equal("not read again without an import", 0, (await search.InGameDataAsync("newcomer")).Count);
        EveConsole.Localization.SdeNames.Reload();
        Equal("read again after one", "Item:Harness Newcomer", Said(await search.InGameDataAsync("newcomer")));

        // ── Saved production plans, and the store that keeps them ──
        var plans = world.Services.GetRequiredService<ProductionPlanStore>();
        var draft = new PlanContent { Items = [new(FakeWorld.Part, "Test Component", 5, 10)], ParkId = 1, ParkName = "Here", Choices = new() { Build = { [2] = true, [1] = false }, Paid = { [7] = 1.5m } } };
        var kept  = (await plans.SaveAsync(null, null, "Harness Fleet Plan", draft, 10, 20))!;
        Check("a plan reads back as it was saved", ProductionPlanStore.IsSame(draft, (await plans.OpenAsync(kept.Id))!.Content));
        Check("the order of the choices and the park's name are not the plan", ProductionPlanStore.IsSame(draft, draft with { ParkName = "There", Choices = draft.Choices with { Build = new() { [1] = false, [2] = true } } }));
        Check("a choice is", !ProductionPlanStore.IsSame(draft, draft with { Choices = draft.Choices with { OwnedMe = true } }));
        Equal("a plan is found by its name", "Plan:Harness Fleet Plan", Said(await search.InDatabaseAsync("fleet plan")));
        var second = await plans.SaveAsync(kept.Id, kept.Revision, "Harness Fleet Plan", draft with { FeePct = 1 }, 11, 21);
        Check("saved over from the version opened", second is { NetCost: 11, MarketValue: 21 } && second.Revision == kept.Revision + 1);
        Check("not from an older one", await plans.SaveAsync(kept.Id, kept.Revision, "x", draft, 0, 0) is null && (await plans.ListAsync()).Single().NetCost == 11);
        await plans.RenameAsync(kept.Id, "Harness Other Plan");
        Equal("renamed", "Harness Other Plan", (await plans.ListAsync()).Single().Name);
        await plans.DeleteAsync(kept.Id);
        Check("deleted, and opening it says so", (await plans.ListAsync()).Count == 0 && await plans.OpenAsync(kept.Id) is null);
        Check("text that is no plan is none", ProductionPlanStore.Decode("{ nonsense") is null && ProductionPlanStore.Decode("") is null);

        // ── Nobody signed in ──
        var none = await search.InEveAsync("trader", []);
        Equal("nobody signed in", (EveSearchProblem.NoCharacter, 0), (none.Problem, none.Found.Count));

        // ── The database ──
        await using (var db = await world.Db.CreateDbContextAsync()) await FakeSeed.OwnersAsync(db, World.Fake);
        var esi = world.Services.GetRequiredService<EsiClient>();
        FakeSeed.Register(esi, World.Fake);
        await world.WithAsync(db =>
        {
            void Name(long id, string name, string category) => db.UniverseNames.Add(new UniverseName { EntityId = id, Name = name, Category = category });
            Name(FakeWorld.AlphaId, "Pilot Alpha", "character");
            Name(90_990_701, "Pilot Known", "character");
            Name(98_990_701, "Known Pilots Inc", "corporation");
            db.Structures.Add(new Structure { StructureId = 1_090_000_000_701, Name = "Завод Пилот", SolarSystemId = FakeWorld.SysBravo });
            ContractRecord C(int id, string owner, string title) => new()
            {
                ContractId = id, OwnerType = owner, OwnerId = owner == "public" ? 0 : FakeWorld.AlphaId, IssuerId = FakeWorld.ZuluId, AssigneeId = 0, AcceptorId = 0,
                Type = "item_exchange", Status = "outstanding", Title = title, Availability = "public", DateIssued = DateTimeOffset.UtcNow, DateExpired = DateTimeOffset.UtcNow.AddDays(3),
            };
            db.EsiContracts.AddRange(C(990_701, "character", "Pilot licence"), C(990_702, "public", "For any pilot"), C(990_703, "public", ""));
        });
        var stored = await search.InDatabaseAsync("pilot");
        Equal("the user's own once, and what else the app knows",
            "Contract:Pilot licence, Corporation:Known Pilots Inc, MyCharacter:Pilot Alpha, MyCharacter:Pilot Bravo, MyCharacter:Pilot Charlie, Pilot:Pilot Known, PublicContract:For any pilot",
            Said(stored));
        Equal("the user's own corporation, by its ticker", "MyCorporation:Made-Up Industries",
            Said((await search.InDatabaseAsync(World.Fake.Corp.Ticker)).Where(f => f.Kind == FoundKind.MyCorporation)));
        var works = (await search.InDatabaseAsync("завод")).Single();
        Equal("a structure in another alphabet, whatever the case", ("Завод Пилот", "Reg-Alpha", FakeWorld.SysBravo, "Sys-Bravo"), (works.Name, works.Detail, works.SystemId, works.System));

        // ── EVE ──
        int Asked() => World.Web.Seen.Count(r => r.Route.EndsWith("/search", StringComparison.Ordinal));
        var before = Asked();
        Equal("two letters are not sent", (0, 0), ((await search.InEveAsync("tr", [])).Found.Count, Asked() - before));
        var trader = await search.InEveAsync("trader", []);
        Equal("a pilot the app never met", ("Pilot:Trader Zulu", EveSearchProblem.None), (Said(trader.Found), trader.Problem));
        Equal("one call for it", 1, Asked() - before);
        await search.InEveAsync("TRADER", []);
        Equal("the same again is not asked again", 1, Asked() - before);
        Equal("the name is kept", "Pilot:Trader Zulu", Said(await search.InDatabaseAsync("zulu")));
        var made = await search.InEveAsync("made-up", await search.InDatabaseAsync("made-up"));
        Equal("a structure, and not the corporation that is known already", "Structure:Sys-Alpha - Made-Up Citadel", Said(made.Found));
        Equal("where it is", (FakeWorld.SysAlpha, "Sys-Alpha"), (made.Found[0].SystemId, made.Found[0].System));
        Equal("nobody of the name", (0, EveSearchProblem.None), ((await search.InEveAsync("nobody at all", [])) is var no ? (no.Found.Count, no.Problem) : default));

        // The first character refused: the next is asked. Everyone refused: said, and not kept.
        World.Web.Arm("characters/{}/search", FakeWorld.AlphaId, () => FakeResponse.Error(403, "refused"));
        Equal("another character asks when the first can't", "Corporation:Elsewhere Holdings", Said((await search.InEveAsync("elsewhere", [])).Found));
        World.Web.Arm("characters/{}/search", null, () => FakeResponse.Error(502, "down"), 12);
        var down = await search.InEveAsync("fictional", []);
        Equal("EVE in trouble", (EveSearchProblem.NoAnswer, 0), (down.Problem, down.Found.Count));

        await world.ClearAsync("Characters", "Corporations", "EsiRoles", "UniverseNames", "Structures", "EsiContracts");
    }
}
