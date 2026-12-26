using System.Text.Json.Nodes;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// Setting up a server of one's own on a made-up Cloudflare account, from made-up releases: what is
/// refused before anything is made, what is made, that it can be carried on after stopping half way,
/// and that an update keeps the server's own settings and runs only the changes it has not had.
/// </summary>
internal static class ServerSetupChecks
{
    private const string Client = "0123456789abcdef0123456789abcdef", Sub = "made-up-corp", Worker = "eveconsole-harness-guides", Host = $"{Worker}.{Sub}.workers.dev";

    public static async Task RunAsync(World world)
    {
        var setup   = world.Get<ServerSetup>();
        var servers = world.Get<OnlineServers>();
        var cloud   = new FakeCloudflare(World.Web) { R2IsOn = false };
        List<(string Name, string Sql)> migrations = [("0001_start.sql", "CREATE TABLE posts (id INTEGER PRIMARY KEY, body TEXT);\nINSERT INTO posts (body) VALUES ('one; two');\n"), ("0002_more.sql", "ALTER TABLE posts ADD COLUMN author TEXT")];
        var (hasChat, tags) = (false, new List<string> { "v1" });
        var releases = new FakeReleases(World.Web, ServerSetup.Repository, m =>
        {
            m["crons"] = new JsonArray("17 3 * * *");
            m["migrations"] = new JsonArray([.. migrations.Select(x => new JsonObject { ["name"] = x.Name, ["sql"] = x.Sql })]);
            if (hasChat)
                m["classes"] = new JsonArray([.. tags.Select(t => new JsonObject { ["tag"] = t, ["newSqliteClasses"] = new JsonArray(t == "v1" ? "ChatHub" : "Other") })]);
            m["bindings"] = new JsonObject { ["d1"] = "DB", ["r2"] = "IMAGES", ["vars"] = new JsonObject { ["SERVICE_VERSION"] = m["version"]!.GetValue<string>(), ["MAX_COMMENTS_PER_DAY"] = "50" } };
            if (hasChat) m["bindings"]!["durableObjects"] = new JsonArray(new JsonObject { ["name"] = "HUB", ["className"] = "ChatHub" });
        });
        releases.Publish(new("v0.4.0", "0.4.0", 1, FakeReleases.Module("0.4.0")));

        string? token = null;
        setup.TokenSource = () => token;
        setup.TokenKeeper = t => token = t;
        setup.Waiting     = (2, TimeSpan.Zero);
        var plan = new ServerPlan(FakeBackends.AccountId, Worker, "  Harness \n Guides ", Client, 95_000_001, "", null);

        // ── The token ──
        Check("setup: nothing without a token", (await setup.SetUpAsync(plan)).Text == CommunityText.SetupNeedsToken && (await setup.CheckTokenAsync(null)).Text == CommunityText.SetupNeedsToken);
        Check("token: one that is refused is not kept", await setup.CheckTokenAsync("wrong") is { Accounts.Count: 0 } && token is null && !setup.HasToken);
        Check("token: one that works is, with its accounts", await setup.CheckTokenAsync(FakeBackends.GoodToken) is { Accounts: [{ Name: FakeBackends.AccountName, Subdomain: null }] } && token == FakeBackends.GoodToken);

        // ── What is refused, before anything is made ──
        async Task Refused(string what, ServerPlan p, string why)
        {
            var said = await setup.SetUpAsync(p);
            Check($"refused: {what}", !said.Ok && said.Text == why, said.Text);
        }
        await Refused("no name", plan with { Name = " \n" }, CommunityText.SetupIncomplete);
        await Refused("nobody to run it", plan with { AdminId = 0 }, CommunityText.SetupIncomplete);
        await Refused("not a client id", plan with { EveClientId = "my application" }, CommunityText.SetupBadClientId);
        await Refused("a name Cloudflare would refuse", plan with { Worker = "my server" }, string.Format(CommunityText.SetupBadWorker, 55));
        await Refused("one too long for its bucket", plan with { Worker = new string('a', 56) }, string.Format(CommunityText.SetupBadWorker, 55));
        await Refused("a domain that is not on the account", plan with { Hostname = "guides.example.test" }, string.Format(CommunityText.SetupNoDomain, "guides.example.test"));
        await Refused("no workers.dev name", plan, CommunityText.SetupNeedsSubdomain);
        Check("refused: a workers.dev name somebody has", (await setup.SetUpAsync(plan with { Subdomain = "taken-name" })).Text.StartsWith("taken-name.workers.dev", StringComparison.Ordinal));
        cloud.Subdomain = Sub;
        await Refused("eveconsole.com's own application", plan with { EveClientId = OnlineServer.EveConsole.ClientId.ToUpperInvariant() }, CommunityText.SetupClientIdUsed);
        // ⚠️ The one that matters: their store is a Worker on the same account.
        cloud.Uploads.Add(("my-store", JsonNode.Parse("""{"bindings":[{"type":"d1","name":"DB","id":"d1-store"},{"type":"plain_text","name":"SITE_VERSION","text":"0.3.1"}]}""")!, []));
        await Refused("the name of something else of theirs", plan with { Worker = "my-store" }, string.Format(CommunityText.SetupWorkerTaken, "my-store"));
        cloud.Domains.Add(("dom-store", "store." + FakeBackends.Zone, "my-store"));
        await Refused("the address of something else of theirs", plan with { Hostname = "store." + FakeBackends.Zone }, string.Format(CommunityText.SetupAddressTaken, "store." + FakeBackends.Zone));
        Check("refused: and nothing was made", cloud.Uploads.Count == 1 && cloud.Databases.Count == 0 && cloud.Buckets.Count == 0);

        // ── Setting it up ──
        await Refused("until R2 is switched on", plan, CommunityText.SetupNeedsR2);
        cloud.R2IsOn = true;
        List<string> said = [];
        var up = await setup.SetUpAsync(plan, new Told(said.Add));
        Check("set up: it is there, and does not answer yet", up is { Ok: true, Address: Host, Server: null } && up.Text == string.Format(CommunityText.SetupNotAnswering, Host), up.Text);
        Check("set up: carried on from the database made before", cloud.Databases.Count == 1 && cloud.Databases.ContainsKey(Worker) && cloud.Rows(Worker, "SELECT COUNT(*) FROM posts") == "1");
        Equal("set up: each change once, where wrangler keeps it", "0001_start.sql,0002_more.sql", cloud.Rows(Worker, "SELECT name FROM d1_migrations ORDER BY id"));
        Check("set up: said as it went", said.Contains(CommunityText.SetupDatabase) && said[^1] == CommunityText.SetupWaiting);

        var sent = cloud.Uploads[^1];
        Equal("the upload: its settings", $"ADMIN_CHARACTERS=95000001,API_HOST={Host},EVE_CLIENT_ID={Client},IMAGE_HOST={Host},MAX_COMMENTS_PER_DAY=50,SERVER_NAME=Harness Guides,SERVICE_VERSION=0.4.0", Settings(sent.Metadata));
        Check("the upload: the database and the bucket", Bound(sent.Metadata, "d1") is { } d && d["name"]!.GetValue<string>() == "DB" && d["id"]!.GetValue<string>() == cloud.Databases[Worker]
                                                         && Bound(sent.Metadata, "r2_bucket") is { } r && r["name"]!.GetValue<string>() == "IMAGES" && r["bucket_name"]!.GetValue<string>() == Worker + "-images");
        Check("the upload: secrets there are kept", sent.Metadata["keep_bindings"]!.ToJsonString() == """["secret_text"]""" && sent.Module.SequenceEqual(FakeReleases.Module("0.4.0")));
        Equal("the bucket: its pictures go after 366 days, in seconds", 31_622_400L, cloud.Buckets[Worker + "-images"]!["rules"]![0]!["deleteObjectsTransition"]!["condition"]!["maxAge"]!.GetValue<long>());
        Equal("the bucket: chat's are none of those", "i/", cloud.Buckets[Worker + "-images"]!["rules"]![0]!["conditions"]!["prefix"]!.GetValue<string>());
        Check("the daily run, and the free address", cloud.Schedules[Worker] == "17 3 * * *" && cloud.WorkersDev[Worker]);

        // It answers now: doing it again changes nothing there and adds it to the list.
        var own = new FakeOnline(Host, "harness-setup-key") { Server = new ServerAnswer("Harness Guides", "0.4.0", 1, Client, false) };
        own.Install(World.Web);
        var added = await setup.SetUpAsync(plan);
        Check("set up: added to the servers once it answers", added is { Ok: true, Server.Server.Host: Host } && added.Text == string.Format(CommunityText.SetupDone, Host) && (await servers.AllAsync()).Count == 2, added.Text);
        Check("set up: again is no trouble", (await setup.SetUpAsync(plan)).Server is not null && (await servers.AllAsync()).Count == 2 && cloud.Databases.Count == 1);
        var server = added.Server!.Server;
        Check("kept: where it is on Cloudflare", await setup.DeploymentAsync(server) == new ServerDeployment(FakeBackends.AccountId, Worker) && await setup.DeploymentAsync(OnlineServer.EveConsole) is null);

        // ── Updating it ──
        var uploads = cloud.Uploads.Count;
        Check("update: the newest is there already", await setup.UpdateAsync(server) is { Ok: true } same && same.Text == string.Format(CommunityText.SetupIsNewest, "0.4.0") && cloud.Uploads.Count == uploads);
        Bound(cloud.Uploads[^1].Metadata, "plain_text", "MAX_COMMENTS_PER_DAY")!["text"] = "500";
        migrations.Add(("0003_later.sql", "INSERT INTO posts (body) VALUES ('three');"));
        hasChat = true;
        releases.Publish(new("v0.5.0", "0.5.0", 1, FakeReleases.Module("0.5.0")));
        var updated = await setup.UpdateAsync(server);
        Check("update: done", updated is { Ok: true } && updated.Text == string.Format(CommunityText.SetupUpdated, "0.5.0"), updated.Text);
        Equal("update: its own settings are kept, a limit changed by hand too", $"ADMIN_CHARACTERS=95000001,API_HOST={Host},EVE_CLIENT_ID={Client},IMAGE_HOST={Host},MAX_COMMENTS_PER_DAY=500,SERVER_NAME=Harness Guides,SERVICE_VERSION=0.5.0", Settings(cloud.Uploads[^1].Metadata));
        Check("update: only the change it had not had, and the posts are there", cloud.Rows(Worker, "SELECT body FROM posts ORDER BY id") == "one; two,three" && cloud.Buckets.Count == 1);

        // The live end of chat: a class Cloudflare is told of once, and never again.
        JsonNode Last() => cloud.Uploads[^1].Metadata;
        Check("chat: bound, and its class told of", Bound(Last(), "durable_object_namespace") is { } hub && hub["name"]!.GetValue<string>() == "HUB" && hub["class_name"]!.GetValue<string>() == "ChatHub"
                                                    && Last()["migrations"]!.ToJsonString() == """{"new_tag":"v1","steps":[{"new_sqlite_classes":["ChatHub"]}]}""", Last()["migrations"]?.ToJsonString() ?? "(nothing)");
        releases.Publish(new("v0.5.1", "0.5.1", 1, FakeReleases.Module("0.5.1")));
        Check("chat: not told of again", (await setup.UpdateAsync(server)).Ok && Last()["migrations"] is null && Bound(Last(), "durable_object_namespace") is not null);
        tags.Add("v2");
        releases.Publish(new("v0.5.2", "0.5.2", 1, FakeReleases.Module("0.5.2")));
        Check("chat: only what is new since", (await setup.UpdateAsync(server)).Ok && Last()["migrations"]!.ToJsonString() == """{"new_tag":"v2","steps":[{"new_sqlite_classes":["Other"]}],"old_tag":"v1"}""", Last()["migrations"]?.ToJsonString() ?? "(nothing)");

        releases.Publish(new("v0.6.0", "0.6.0", 2, FakeReleases.Module("0.6.0")));
        Check("update: a release that needs a newer app is passed over", (await setup.UpdateAsync(server)).Text == string.Format(CommunityText.SetupIsNewest, "0.5.2"));
        releases.List.Clear();
        releases.Publish(new("v0.6.0", "0.6.0", 2, FakeReleases.Module("0.6.0")));
        Check("update: and said when there is no other", (await setup.UpdateAsync(server)).Text == CommunityText.SetupNeedsNewerApp);
        releases.List.Clear();
        releases.Publish(new("v0.5.3", "0.5.3", 1, FakeReleases.Module("0.5.3"), ModuleMatches: false));
        Check("update: a damaged release is not put up", await setup.UpdateAsync(server) is { Ok: false } && Settings(cloud.Uploads[^1].Metadata).EndsWith("SERVICE_VERSION=0.5.2", StringComparison.Ordinal));
        releases.List.Clear();
        releases.Publish(new("v0.4.0", "0.4.0", 1, FakeReleases.Module("0.4.0")));
        await Refused("one older than what is there", plan, CommunityText.SetupNewerThere);
        Check("update: not one that was not put up from here", (await setup.UpdateAsync(OnlineServer.EveConsole)).Text == CommunityText.SetupNotFromHere);
        await servers.RemoveAsync(added.Server);

        // ── On a domain of one's own ──
        const string domain = "guides." + FakeBackends.Zone, second = "eveconsole-second";
        var onDomain = await setup.SetUpAsync(plan with { Worker = second, EveClientId = Client.Replace('0', '9'), Hostname = $"https://{domain}/" });
        Check("own domain: attached, and off workers.dev", onDomain is { Ok: true, Address: domain } && cloud.Domains.Any(x => x.Hostname == domain && x.Service == second) && !cloud.WorkersDev[second]);
        Check("own domain: the server is told of it", Settings(cloud.Uploads[^1].Metadata).Contains($"API_HOST={domain},", StringComparison.Ordinal));
        Check("the store was never touched", cloud.Uploads.Count(u => u.Script == "my-store") == 1 && cloud.Domains.Any(x => x.Service == "my-store"));
        Equal("a name for Cloudflare from the server's", "eveconsole-harness-guides", ServerSetup.WorkerNameFor("Harness: Guides!"));
        Equal("a name for Cloudflare from one with no letters it takes", "eveconsole-server", ServerSetup.WorkerNameFor("連合"));
    }

    private sealed class Told(Action<string> said) : IProgress<string> { public void Report(string value) => said(value); }

    private static JsonNode? Bound(JsonNode metadata, string type, string? name = null) =>
        metadata["bindings"]!.AsArray().FirstOrDefault(b => b!["type"]!.GetValue<string>() == type && (name is null || b["name"]!.GetValue<string>() == name));

    private static string Settings(JsonNode metadata) => string.Join(",", metadata["bindings"]!.AsArray().Where(b => b!["type"]!.GetValue<string>() == "plain_text")
        .Select(b => $"{b!["name"]}={b["text"]}").Order(StringComparer.Ordinal));
}
