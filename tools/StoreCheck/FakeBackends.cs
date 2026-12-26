using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EveConsole.Services.WebStore;
using EveConsole.Tools.FakeEsi;
using Microsoft.Data.Sqlite;

// ─────────────────────────────────────────────────────────────────────────────
//  The made-up back ends of a store's web channel, on the check's made-up web (tools/FakeEsi's
//  FakeWeb, under every HttpClient the app makes):
//
//    · FakeSite: the store's own site, the Worker the app syncs with. Checks each call's
//      signature with the secret it was given, keeps the orders it was sent, hands out the buyers'
//      events queued on it past the app's cursor, takes the banner, answers /api/version.
//    · Cloudflare's API (api.cloudflare.com/client/v4): a token, an account, its workers.dev name,
//      D1, script uploads and secrets, a zone and Worker domains, and for a server of the online
//      services (ServicesCheck) R2, schedules and a D1 that runs its SQL — each call kept.
//    · The site's releases on GitHub: the list, each manifest, each module.
//
//  Every name, id and key here is made up.
// ─────────────────────────────────────────────────────────────────────────────

sealed class FakeBackends
{
    public const string AccountId   = "acc-made-up-0001";
    public const string AccountName = "Made-Up Holdings";
    public const string GoodToken   = "not-a-real-cloudflare-token";
    public const string Zone        = "made-up-domain.test";
    public const string ZoneId      = "zone-made-up-0001";

    public FakeSite Site { get; }
    public FakeCloudflare Cloudflare { get; }
    public FakeReleases Releases { get; }

    public FakeBackends(FakeWeb web)
    {
        Site       = new FakeSite(web);
        Cloudflare = new FakeCloudflare(web);
        Releases   = new FakeReleases(web);
    }

    /// <summary>A JSON body in the web store protocol's own shape (camelCase), as a site writes it.</summary>
    public static FakeResponse Protocol(object value, int status = 200) =>
        FakeResponse.Text(JsonSerializer.Serialize(value, WebStoreProtocol.Json), "application/json", status);
}

/// <summary>The store's site: the app's side of the protocol, answered as the Worker does.</summary>
sealed class FakeSite
{
    private readonly FakeWeb _web;
    private readonly Lock _lock = new();
    private readonly List<SiteEventDto> _events = [];
    private long _seq;

    public FakeSite(FakeWeb web) => _web = web;

    /// <summary>The secret the site checks signatures with: the store's, once it is known.</summary>
    public string Secret { get; set; } = "";
    public string Generation { get; set; } = "gen-made-up-1";
    public string Version { get; set; } = "0.3.0";
    public int Protocol { get; set; } = WebStoreProtocol.Version;
    public int Sessions { get; set; } = 2;
    public bool NeedsFullOrders { get; set; }

    /// <summary>What /api/version says about sign-in; null fields are left out, as an older site does.</summary>
    public bool? SsoConfigured { get; set; } = false;
    public string? SsoClientId { get; set; }
    public string? SsoFingerprint { get; set; }

    /// <summary>The banner the site holds, by hash; "" for none.</summary>
    public string BannerSha { get; set; } = "";
    public BannerUpload? Banner { get; private set; }

    /// <summary>Every sync call that passed the signature check, oldest first.</summary>
    public List<SyncRequest> Requests { get; } = [];

    /// <summary>Calls refused for their signature.</summary>
    public int BadSignatures;

    /// <summary>The order rows the site holds, by the app's id.</summary>
    public ConcurrentDictionary<int, OrderDto> Orders { get; } = new();

    /// <summary>Puts the site on a host: its sync, banner and version routes.</summary>
    public void Install(string host)
    {
        _web.Map(host, HttpMethod.Post, "api/sync", Sync);
        _web.Map(host, HttpMethod.Put, "api/sync/banner", PutBanner);
        _web.Map(host, HttpMethod.Get, "api/version", _ =>
        {
            var o = new JsonObject { ["siteVersion"] = Version, ["protocol"] = Protocol };
            if (SsoConfigured is { } sso) o["ssoConfigured"] = sso;
            if (SsoClientId is { } id) o["ssoClientId"] = id;
            if (SsoFingerprint is { } fp) o["ssoKeyFingerprint"] = fp;
            return FakeResponse.Text(o.ToJsonString(), "application/json");
        });
    }

    /// <summary>A buyer's event, handed to the app on its next call. Its sequence number back.</summary>
    public long Raise(SiteEventDto ev)
    {
        lock (_lock)
        {
            ev.Seq = ++_seq;
            if (ev.At == default) ev.At = DateTimeOffset.UtcNow;
            _events.Add(ev);
            return ev.Seq;
        }
    }

    public SyncRequest? Last { get { lock (_lock) return Requests.LastOrDefault(); } }

    private bool Signed(FakeCall c) =>
        c.Headers.TryGetValue(WebStoreProtocol.TimestampHeader, out var ts)
        && c.Headers.TryGetValue(WebStoreProtocol.SignatureHeader, out var sig)
        && WebStoreSigner.Verify(Secret, ts, sig, c.RawBody, DateTimeOffset.UtcNow);

    private FakeResponse Sync(FakeCall c)
    {
        if (!Signed(c))
        {
            Interlocked.Increment(ref BadSignatures);
            return FakeBackends.Protocol(new { error = "bad signature" }, 401);
        }
        var request = JsonSerializer.Deserialize<SyncRequest>(c.RawBody, WebStoreProtocol.Json)!;
        lock (_lock)
        {
            Requests.Add(request);
            // A new database knows nothing the app pushed before.
            if (request.Generation != Generation) Orders.Clear();
            foreach (var o in request.Orders) Orders[o.Id] = o;
            foreach (var id in request.Removed) Orders.TryRemove(id, out _);
            var cursor = request.Generation == Generation ? request.Cursor : 0;
            var response = new SyncResponse
            {
                Protocol       = Protocol,
                SiteVersion    = Version,
                SchemaVersion  = 3,
                Generation     = Generation,
                CatalogueHash  = request.Catalogue.Hash,
                OrdersApplied  = request.Orders.Select(o => o.Id).ToList(),
                RemovedApplied = [.. request.Removed],
                Events         = _events.Where(e => e.Seq > cursor).OrderBy(e => e.Seq).ToList(),
                ActiveSessions = Sessions,
                NeedsFullOrders = NeedsFullOrders && request.PushedOrders > 0,
                BannerSha256   = BannerSha,
                ServerTime     = DateTimeOffset.UtcNow,
            };
            NeedsFullOrders = false;
            return FakeBackends.Protocol(response);
        }
    }

    private FakeResponse PutBanner(FakeCall c)
    {
        if (!Signed(c)) return FakeBackends.Protocol(new { error = "bad signature" }, 401);
        var upload = JsonSerializer.Deserialize<BannerUpload>(c.RawBody, WebStoreProtocol.Json)!;
        var sha = Convert.ToHexString(SHA256.HashData(upload.Data)).ToLowerInvariant();
        if (sha != upload.Sha256) return FakeBackends.Protocol(new { error = "the banner's bytes are not the ones its hash names" }, 400);
        Banner    = upload;
        BannerSha = sha;
        return FakeBackends.Protocol(new { ok = true });
    }
}

/// <summary>Cloudflare's API, as far as a store's Deploy, Check and rename go, and setting up a server.</summary>
sealed class FakeCloudflare
{
    private const string Host = "api.cloudflare.com";
    private readonly Lock _lock = new();

    /// <summary>The account's workers.dev name; null until one is claimed.</summary>
    public string? Subdomain { get; set; }

    /// <summary>workers.dev names somebody else already holds.</summary>
    public HashSet<string> Taken { get; } = ["taken-name"];

    public Dictionary<string, string> Databases { get; } = [];   // name → uuid
    public List<(string Script, JsonNode Metadata, byte[] Module)> Uploads { get; } = [];
    public List<(string Script, string Name, string Text)> Secrets { get; } = [];
    public Dictionary<string, bool> WorkersDev { get; } = [];      // script → on
    public List<(string Id, string Hostname, string Service)> Domains { get; } = [];
    public int Calls;

    /// <summary>Whether R2 was switched on for the account, which takes a card.</summary>
    public bool R2IsOn { get; set; } = true;
    public Dictionary<string, JsonNode?> Buckets { get; } = [];      // name → its lifecycle
    public Dictionary<string, string> Classes { get; } = [];         // script → the tag its classes were last given
    public Dictionary<string, string> Schedules { get; } = [];       // script → its crons
    private readonly Dictionary<string, SqliteConnection> _tables = [];   // uuid → the database itself

    /// <summary>What a query finds in a database, its rows' first columns with commas between.</summary>
    public string Rows(string database, string sql)
    {
        lock (_lock) return string.Join(",", Query(Databases[database], sql)[^1].Select(r => r.First().Value));
    }

    private List<List<Dictionary<string, object?>>> Query(string uuid, string sql)
    {
        if (!_tables.TryGetValue(uuid, out var open)) { _tables[uuid] = open = new SqliteConnection("Data Source=:memory:"); open.Open(); }
        // Several statements are one batch: all of them, or none.
        using var batch = open.BeginTransaction();
        using var command = open.CreateCommand();
        command.Transaction = batch;
        command.CommandText = sql;
        List<List<Dictionary<string, object?>>> all = [[]];
        using (var reader = command.ExecuteReader())
            do
            {
                List<Dictionary<string, object?>> rows = [];
                while (reader.Read()) rows.Add(Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i)));
                all.Add(rows);
            } while (reader.NextResult());
        batch.Commit();
        return all;
    }

    public FakeCloudflare(FakeWeb web)
    {
        const string A = "client/v4/accounts/{}";
        void Map(HttpMethod m, string template, Func<FakeCall, FakeResponse> answer) =>
            web.Map(Host, m, template, c =>
            {
                Interlocked.Increment(ref Calls);
                if (!Authorised(c)) return Fail(10000, "Authentication error", 403);
                if (template.StartsWith(A, StringComparison.Ordinal) && c.Args[0] != FakeBackends.AccountId)
                    return Fail(7003, "Could not route to the account", 404);
                lock (_lock) return answer(c);
            });

        // Verify answers for any token: a bad one is told so in the envelope.
        web.Map(Host, HttpMethod.Get, "client/v4/user/tokens/verify", c =>
        {
            Interlocked.Increment(ref Calls);
            return Authorised(c) ? Ok(new { id = "tok-made-up", status = "active" }) : Fail(1000, "Invalid API Token", 401);
        });
        Map(HttpMethod.Get, "client/v4/accounts", _ => Ok(new[] { new { id = FakeBackends.AccountId, name = FakeBackends.AccountName } }));
        Map(HttpMethod.Get, $"{A}/workers/subdomain", _ =>
            Subdomain is { } s ? Ok(new { subdomain = s }) : Fail(10007, "This account does not have a workers.dev subdomain", 404));
        Map(HttpMethod.Put, $"{A}/workers/subdomain", c =>
        {
            var wanted = JsonNode.Parse(c.Body)?["subdomain"]?.GetValue<string>() ?? "";
            if (Taken.Contains(wanted)) return Fail(10036, "The subdomain is not available", 409);
            Subdomain = wanted;
            return Ok(new { subdomain = wanted });
        });
        Map(HttpMethod.Get, $"{A}/d1/database", c =>
        {
            var name = c.Query.GetValueOrDefault("name", "");
            return Ok(Databases.Where(d => d.Key == name).Select(d => new { uuid = d.Value, name = d.Key }).ToList());
        });
        Map(HttpMethod.Post, $"{A}/d1/database", c =>
        {
            var name = JsonNode.Parse(c.Body)?["name"]?.GetValue<string>() ?? "";
            var uuid = $"d1-made-up-{Databases.Count + 1:0000}";
            Databases[name] = uuid;
            return Ok(new { uuid, name });
        });
        Map(HttpMethod.Post, $"{A}/d1/database/{{}}/query", c =>
        {
            if (!Databases.ContainsValue(c.Args[1])) return Fail(7404, "The database was not found", 404);
            try { return Ok(Query(c.Args[1], JsonNode.Parse(c.Body)!["sql"]!.GetValue<string>()).Select(results => new { results, success = true }).ToList()); }
            catch (SqliteException ex) { return Fail(7500, ex.Message, 400); }
        });
        FakeResponse NoR2() => Fail(10042, "Please enable R2 through the Cloudflare Dashboard.", 403);
        Map(HttpMethod.Get, $"{A}/r2/buckets/{{}}", c => !R2IsOn ? NoR2() : Buckets.ContainsKey(c.Args[1]) ? Ok(new { name = c.Args[1] }) : Fail(10006, "The specified bucket does not exist.", 404));
        Map(HttpMethod.Post, $"{A}/r2/buckets", c =>
        {
            var name = JsonNode.Parse(c.Body)!["name"]!.GetValue<string>();
            if (!R2IsOn) return NoR2();
            return Buckets.TryAdd(name, null) ? Ok(new { name }) : Fail(10004, "The bucket you tried to create already exists, and you own it.", 409);
        });
        Map(HttpMethod.Put, $"{A}/r2/buckets/{{}}/lifecycle", c =>
        {
            Buckets[c.Args[1]] = JsonNode.Parse(c.Body);
            return Ok(new { });
        });
        Map(HttpMethod.Put, $"{A}/workers/scripts/{{}}/schedules", c =>
        {
            Schedules[c.Args[1]] = string.Join("|", JsonNode.Parse(c.Body)!.AsArray().Select(s => s!["cron"]!.GetValue<string>()));
            return Ok(new { });
        });
        // ⚠️ Classes told of twice, or bound to without having been told of, are refused as Cloudflare does.
        Map(HttpMethod.Get, $"{A}/workers/scripts", _ => Ok(Uploads.Select(u => u.Script).Distinct().Select(id => new { id, migration_tag = Classes.GetValueOrDefault(id) }).ToList()));
        // What it is bound to: as it was sent, but a database goes by another name coming back.
        Map(HttpMethod.Get, $"{A}/workers/scripts/{{}}/settings", c =>
        {
            if (Uploads.LastOrDefault(u => u.Script == c.Args[1]).Metadata is not { } sent) return Fail(10007, "This Worker does not exist on your account.", 404);
            var bindings = sent["bindings"]!.DeepClone().AsArray();
            foreach (var b in bindings) if (b!["type"]!.GetValue<string>() == "d1") { b["database_id"] = b["id"]!.DeepClone(); b.AsObject().Remove("id"); }
            return Ok(new { bindings });
        });
        Map(HttpMethod.Put, $"{A}/workers/scripts/{{}}", c =>
        {
            var (metadata, module) = Multipart(c);
            var told = metadata["migrations"];
            if (told is not null && told["old_tag"]?.GetValue<string>() != Classes.GetValueOrDefault(c.Args[1])) return Fail(10079, "Migration tag precondition failed", 412);
            if (told is not null) Classes[c.Args[1]] = told["new_tag"]!.GetValue<string>();
            if (metadata["bindings"]!.AsArray().Any(b => b!["type"]!.GetValue<string>() == "durable_object_namespace") && !Classes.ContainsKey(c.Args[1]))
                return Fail(10061, "Cannot create binding for class that has no migration", 400);
            Uploads.Add((c.Args[1], metadata, module));
            return Ok(new { id = c.Args[1] });
        });
        Map(HttpMethod.Put, $"{A}/workers/scripts/{{}}/secrets", c =>
        {
            var o = JsonNode.Parse(c.Body)!;
            Secrets.Add((c.Args[1], o["name"]!.GetValue<string>(), o["text"]!.GetValue<string>()));
            return Ok(new { name = o["name"]!.GetValue<string>(), type = "secret_text" });
        });
        Map(HttpMethod.Post, $"{A}/workers/scripts/{{}}/subdomain", c =>
        {
            WorkersDev[c.Args[1]] = JsonNode.Parse(c.Body)?["enabled"]?.GetValue<bool>() == true;
            return Ok(new { enabled = WorkersDev[c.Args[1]] });
        });
        Map(HttpMethod.Get, "client/v4/zones", c =>
            Ok(c.Query.GetValueOrDefault("name") == FakeBackends.Zone && c.Query.GetValueOrDefault("account.id") == FakeBackends.AccountId
                ? new[] { new { id = FakeBackends.ZoneId, name = FakeBackends.Zone } }
                : []));
        Map(HttpMethod.Put, $"{A}/workers/domains", c =>
        {
            var o = JsonNode.Parse(c.Body)!;
            if (o["zone_id"]?.GetValue<string>() != FakeBackends.ZoneId) return Fail(100116, "Zone not found", 404);
            var host = o["hostname"]!.GetValue<string>();
            Domains.RemoveAll(d => d.Hostname == host);
            Domains.Add(($"dom-{Domains.Count + 1}", host, o["service"]!.GetValue<string>()));
            return Ok(new { id = Domains[^1].Id, hostname = host });
        });
        Map(HttpMethod.Get, $"{A}/workers/domains", c =>
            Ok(Domains.Where(d => d.Hostname == c.Query.GetValueOrDefault("hostname")).Select(d => new { id = d.Id, hostname = d.Hostname, service = d.Service }).ToList()));
        Map(HttpMethod.Delete, $"{A}/workers/domains/{{}}", c =>
        {
            Domains.RemoveAll(d => d.Id == c.Args[1]);
            return Ok<object?>(null);
        });
    }

    private static bool Authorised(FakeCall c) =>
        c.Headers.TryGetValue("Authorization", out var auth) && auth == "Bearer " + FakeBackends.GoodToken;

    private static FakeResponse Ok<T>(T result) =>
        FakeResponse.Text(JsonSerializer.Serialize(new { success = true, errors = Array.Empty<object>(), messages = Array.Empty<object>(), result }), "application/json");

    private static FakeResponse Fail(int code, string message, int status) =>
        FakeResponse.Text(JsonSerializer.Serialize(new { success = false, errors = new[] { new { code, message } }, messages = Array.Empty<object>(), result = (object?)null }),
                          "application/json", status);

    /// <summary>The upload's two parts, read from the multipart body as Cloudflare reads them.</summary>
    private static (JsonNode Metadata, byte[] Module) Multipart(FakeCall c)
    {
        var type = c.Headers.GetValueOrDefault("Content-Type", "");
        var boundary = type.Split(';').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("boundary=", StringComparison.Ordinal))?[9..].Trim('"') ?? "";
        var text = Encoding.UTF8.GetString(c.RawBody);
        JsonNode metadata = new JsonObject();
        var module = Array.Empty<byte>();
        foreach (var part in text.Split("--" + boundary).Skip(1))
        {
            var split = part.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (split < 0) continue;
            var head = part[..split];
            var body = part[(split + 4)..];
            if (body.EndsWith("\r\n", StringComparison.Ordinal)) body = body[..^2];
            if (head.Contains("index.js", StringComparison.Ordinal)) module = Encoding.UTF8.GetBytes(body);
            else if (head.Contains("metadata", StringComparison.Ordinal)) metadata = JsonNode.Parse(body)!;
        }
        return (metadata, module);
    }
}

/// <summary>The site's releases on GitHub: a list, and each release's manifest and module. Or another repository's made the same way.</summary>
sealed class FakeReleases
{
    public sealed record Release(string Tag, string Version, int Protocol, byte[] Module, bool ModuleMatches = true, bool Prerelease = false);

    private readonly Lock _lock = new();
    public List<Release> List { get; } = [];

    public FakeReleases(FakeWeb web, string repo = "kernoeve/eveconsole-store", Action<JsonObject>? change = null)
    {
        web.Map("api.github.com", HttpMethod.Get, $"repos/{repo}/releases", _ =>
        {
            lock (_lock)
                return FakeResponse.Text(JsonSerializer.Serialize(List.Select(r => new
                {
                    tag_name = r.Tag, draft = false, prerelease = r.Prerelease,
                    assets = new[]
                    {
                        new { name = "manifest.json", browser_download_url = $"https://github.com/{repo}/releases/download/{r.Tag}/manifest.json" },
                        new { name = "index.js",      browser_download_url = $"https://github.com/{repo}/releases/download/{r.Tag}/index.js" },
                    },
                }).ToList()), "application/json");
        });
        web.Map("github.com", HttpMethod.Get, $"{repo}/releases/download/{{}}/manifest.json", c =>
        {
            var r = Find(c.Args[0]);
            if (r is null) return FakeResponse.Text("Not Found", status: 404);
            var sha = Convert.ToHexString(SHA256.HashData(r.ModuleMatches ? r.Module : [.. r.Module, 0x20])).ToLowerInvariant();
            var manifest = JsonSerializer.SerializeToNode(new
            {
                name = repo.Split('/')[1], version = r.Version, protocol = r.Protocol, schemaVersion = 3, script = "index.js", sha256 = sha,
                compatibilityDate = "2026-01-01", compatibilityFlags = new[] { "nodejs_compat" },
                bindings = new { d1 = "DB", vars = new Dictionary<string, string> { ["SITE_VERSION"] = r.Version, ["STORE_FLAVOUR"] = "made-up" }, secrets = new[] { "STORE_SYNC_SECRET" } },
            })!.AsObject();
            change?.Invoke(manifest);
            return FakeResponse.Text(manifest.ToJsonString(), "application/json");
        });
        web.Map("github.com", HttpMethod.Get, $"{repo}/releases/download/{{}}/index.js", c =>
            Find(c.Args[0]) is { } r ? FakeResponse.File(r.Module, "application/javascript") : FakeResponse.Text("Not Found", status: 404));
    }

    public void Publish(Release r) { lock (_lock) List.Insert(0, r); }

    private Release? Find(string tag) { lock (_lock) return List.FirstOrDefault(r => r.Tag == tag); }

    public static byte[] Module(string version) =>
        Encoding.UTF8.GetBytes($"// made-up store site {version}\nexport default {{ async fetch() {{ return new Response('{version}'); }} }};\n");

    public static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    public static string Fmt(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
}
