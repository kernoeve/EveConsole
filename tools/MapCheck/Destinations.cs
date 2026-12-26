using EveConsole.Api;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Intel;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// Setting a destination in the game: nobody, one and several logged in, a chosen few, and one failing while the others go through.
/// What is asked of the game is read from the requests; ESI itself is stood in for. And the route the intel alarms watch: replaced or
/// dropped with a new destination, left alone by an added waypoint.
/// </summary>
internal static class DestinationChecks
{
    private const long Ann = 91_991_101, Ben = 91_991_102, Cid = 91_991_103, Dee = 91_991_104;

    public static async Task RunAsync(World w)
    {
        var asked = new List<(long Who, string Query)>();
        var refuse = new Dictionary<long, EsiClient.RawResult>();
        var autopilot = new Autopilot(w.Db, w.Get<CharacterWhereabouts>(), w.Get<AppErrorLogger>(), (url, id, _) =>
        {
            asked.Add((id, url[(url.IndexOf('?', StringComparison.Ordinal) + 1)..]));
            return Task.FromResult(refuse.GetValueOrDefault(id) ?? new EsiClient.RawResult(204, "", null, null, null));
        });
        long[] mine = [Ann, Ben, Cid, Dee];
        async Task<List<CharacterPlace>> Online() => [.. (await autopilot.OnlineAsync()).Where(c => mine.Contains(c.Id))];
        Task LogIn(params long[] who) => w.WithAsync(db =>
        {
            foreach (var s in db.CharacterStatuses.Where(s => mine.Contains(s.CharacterId))) s.Online = who.Contains(s.CharacterId);
        });
        async Task<CharacterRoute?> Route(long id)
        {
            await using var db = await w.Db.CreateDbContextAsync();
            return await db.CharacterRoutes.AsNoTracking().FirstOrDefaultAsync(r => r.CharacterId == id);
        }

        await w.WithAsync(db =>
        {
            foreach (var (id, name, scopes) in new[] { (Ann, "Ann", Autopilot.Scope), (Ben, "Ben", ""), (Cid, "Cid", "esi-made.up.v1"), (Dee, "Dee", Autopilot.Scope) })
            {
                db.Characters.Add(new Character { Id = id, Name = name, CorporationId = (int)Corp, RefreshToken = "made-up", GrantedScopes = scopes, LastUpdated = DateTimeOffset.UtcNow });
                db.CharacterStatuses.Add(new CharacterStatus { CharacterId = id, SolarSystemId = S1 });
            }
        });
        try
        {
            Check("destination: nobody logged in", (await Online()).Count == 0 && (await autopilot.SetAsync([], S3, false)).Count == 0 && asked.Count == 0);

            await LogIn(Ann);
            var one = await Online();
            Check("destination: the one logged in", one is [{ Id: Ann, Name: "Ann", System: "Hs-One" }]);
            var set = await autopilot.SetAsync(one, S3, false);
            Check("destination: it replaces the route", set is [{ Problem: null }]
                && asked is [(Ann, var q)] && q == $"destination_id={S3}&add_to_beginning=false&clear_other_waypoints=true", string.Join(" ", asked));
            asked.Clear();
            await autopilot.SetAsync(one, S5, true);
            Check("destination: a waypoint goes at the end", asked is [(Ann, var q2)] && q2 == $"destination_id={S5}&add_to_beginning=false&clear_other_waypoints=false");

            // One hasn't given the permission, one is refused by the game, one was refused for want of it: the last still goes through.
            await LogIn(mine);
            asked.Clear();
            refuse[Ben] = new(403, "", null, null, """{"error":"token is not valid for scope"}""");
            refuse[Ann] = new(520, "", null, null, """{"error":"Character is not logged in"}""");
            var all = await autopilot.SetAsync(await Online(), S3, false);
            Check("destination: one failing doesn't stop the others", all.Select(o => o.Character.Id).SequenceEqual(mine) && all[3].Problem is null);
            Check("destination: why each failed", all[0].Problem == new AutopilotProblem(false, "520 Character is not logged in")
                && all[1].Problem is { NeedsSignIn: true } && all[2].Problem is { NeedsSignIn: true }, string.Join(" ", all.Select(o => o.Problem)));
            Check("destination: not asked without the permission", asked.Select(a => a.Who).SequenceEqual([Ann, Ben, Dee]));
            var said = AutopilotText.Said(all, "Ns-Three", false).Split('\n');
            Check("destination: who it went through for, then each failure", said.Length == 4 && said[0].Contains("Dee", StringComparison.Ordinal) && !said[0].Contains("Ann", StringComparison.Ordinal)
                && said[1].Contains("Ann", StringComparison.Ordinal) && said[1].Contains("not logged in", StringComparison.Ordinal) && said[2].Contains("Ben", StringComparison.Ordinal), string.Join(" | ", said));
            refuse.Clear();
            asked.Clear();
            await autopilot.SetAsync([.. (await Online()).Where(c => c.Id is Ann or Dee)], S3, false);
            Check("destination: a chosen few", asked.Select(a => a.Who).SequenceEqual([Ann, Dee]));

            // The item shown in the market window of one character's game, which has its own permission.
            await w.WithAsync(db => db.Characters.Single(c => c.Id == Dee).GrantedScopes = $"{Autopilot.Scope} {Autopilot.WindowScope}");
            asked.Clear();
            Check("market window: opened for the one asked", await autopilot.OpenMarketAsync(Dee, 34) is null && asked is [(Dee, "type_id=34")], string.Join(" ", asked));
            Check("market window: not asked without its own permission", await autopilot.OpenMarketAsync(Ann, 34) is { NeedsSignIn: true } && asked.Count == 1);
            refuse[Dee] = new(520, "", null, null, """{"error":"Character is not logged in"}""");
            Check("market window: why the game refused", await autopilot.OpenMarketAsync(Dee, 34) == new AutopilotProblem(false, "520 Character is not logged in"));
            refuse.Clear();

            // The route the alarms watch.
            await autopilot.SendAsync(Ann, [S3], false, [S1, S2, S3]);
            Check("destination: a planned route is kept", await Route(Ann) is { ClearedAt: null, DestinationSystemId: S3 });
            await autopilot.SetAsync(one, S5, true);
            Check("destination: an added waypoint leaves it", await Route(Ann) is { ClearedAt: null });
            refuse[Ann] = new(0, "", null, null, "Tranquility is offline");
            await autopilot.SetAsync(one, S5, false);
            Check("destination: one the game didn't take leaves it", await Route(Ann) is { ClearedAt: null });
            refuse.Clear();
            await autopilot.SetAsync(one, S5, false);
            Check("destination: a new destination drops it", await Route(Ann) is { ClearedAt: not null });
        }
        finally
        {
            await w.WithAsync(db =>
            {
                db.CharacterRoutes.RemoveRange(db.CharacterRoutes.Where(r => mine.Contains(r.CharacterId)));
                db.CharacterStatuses.RemoveRange(db.CharacterStatuses.Where(s => mine.Contains(s.CharacterId)));
                db.Characters.RemoveRange(db.Characters.Where(c => mine.Contains(c.Id)));
            });
        }
    }
}
