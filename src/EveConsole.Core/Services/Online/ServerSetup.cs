using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Services.WebStore;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Online;

/// <summary>What a server of somebody's own is to be.</summary>
/// <param name="Worker">Its name on Cloudflare, which its database and its bucket are named after.</param>
/// <param name="EveClientId">Its own EVE application. Never another server's.</param>
/// <param name="AdminId">The character that runs it, whatever becomes of its groups.</param>
/// <param name="Hostname">A domain on the same Cloudflare account, or empty for the free workers.dev address.</param>
/// <param name="Subdomain">The workers.dev name to claim when the account has none.</param>
public sealed record ServerPlan(string AccountId, string Worker, string Name, string EveClientId, long AdminId, string Hostname, string? Subdomain);

/// <summary>Where a server put up from here is on Cloudflare.</summary>
public sealed record ServerDeployment(string AccountId, string Worker);

/// <param name="Address">Where it is, also when it does not answer yet.</param>
public sealed record SetupOutcome(bool Ok, string Text, string Address = "", ServerConnection? Server = null);

/// <summary>
/// Puts a server of the online services on somebody's own Cloudflare account, and updates it: what
/// its guide has them do by hand, from the same releases.
///
/// <para>That is: the newest release this app can talk to, a D1 database with the tables its
/// migrations make, an R2 bucket for pictures, the Worker with both bound, its daily run, and an
/// address. Every step looks first at what is there, so a setup that stopped half way is carried on
/// by doing it again, and a server put up by hand can be updated from here.</para>
///
/// <para>⚠️ It is for members only. <c>SIGN_IN</c> is never set here, and a server without it lets
/// nobody in but the admin until that admin says who is a member.</para>
///
/// <para>⚠️ An update keeps every setting the server has, limits changed by hand included, and the
/// posts are never touched. The Cloudflare token stays on this machine, as it does for a store.</para>
/// </summary>
public sealed partial class ServerSetup(
    IHttpClientFactory              httpFactory,
    IDbContextFactory<AppDbContext> dbFactory,
    AppPreferencesService           prefs,
    OnlineServers                   servers,
    AppErrorLogger                  errors)
{
    public const string Repository = "kernoeve/eveconsole-services";
    public const string GuideUrl   = "https://github.com/kernoeve/eveconsole-services#running-your-own";

    private const string DeployedPref = "online.servers.deployed";
    private const string VersionVar   = "SERVICE_VERSION";
    private const string NoAccounts   = "no accounts";   // In the place of Cloudflare's own words, which are English.
    private const int    DaysKept     = 366;   // A day past the longest a picture is kept: behind the server's own daily clearing.
    private const int    LongestWorker = 55;   // What is left of a bucket's 63 once "-images" is on it.
    private static readonly string[] KeptBindings = ["secret_text"];

    /// <summary>Where the token comes from: this machine's config, or whatever a check hands in.</summary>
    public Func<string?> TokenSource { get; set; } = AppConfig.GetCloudflareToken;

    /// <summary>How often, and how far apart, a new server is asked for its name. A new address takes Cloudflare up to a minute or two.</summary>
    public (int Times, TimeSpan Apart) Waiting { get; set; } = (30, TimeSpan.FromSeconds(4));

    /// <summary>Where a token goes that turned out to work.</summary>
    public Action<string> TokenKeeper { get; set; } = AppConfig.SetCloudflareToken;

    public bool HasToken => !string.IsNullOrEmpty(TokenSource());

    private CloudflareClient Cloudflare => new(httpFactory.CreateClient("cloudflare"));

    /// <summary>A name for the Worker from the server's own.</summary>
    public static string WorkerNameFor(string name) => CloudflareDeployService.Slug("eveconsole-" + CloudflareDeployService.Slug(name, 40, "server"), LongestWorker, "eveconsole-server");

    /// <summary>The characters in this database, to choose who runs it.</summary>
    public async Task<IReadOnlyList<OnlineCharacter>> CharactersAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Characters.AsNoTracking().OrderBy(c => c.Name).Select(c => new OnlineCharacter(c.Id, c.Name)).ToListAsync(ct);
    }

    /// <summary>Where a server is on Cloudflare, or null for one that was not put up from here.</summary>
    public async Task<ServerDeployment?> DeploymentAsync(OnlineServer server, CancellationToken ct = default) =>
        (await DeployedAsync(ct)).GetValueOrDefault(server.Address);

    private async Task<Dictionary<string, ServerDeployment>> DeployedAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var kept = await db.AppPreferences.AsNoTracking().Where(p => p.Key == DeployedPref).Select(p => p.Value).FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(kept)) return [];
        try { return JsonSerializer.Deserialize<Dictionary<string, ServerDeployment>>(kept) ?? []; }
        catch (JsonException ex)
        {
            errors.Log(nameof(ServerSetup), "read what was put up", ex);
            return [];
        }
    }

    /// <summary>An account a token can use, and the name it has on workers.dev, if any.</summary>
    public sealed record AccountHere(string Id, string Name, string? Subdomain);

    /// <summary>What a token can use, and what to say about it.</summary>
    public sealed record TokenCheck(IReadOnlyList<AccountHere> Accounts, string Text);

    /// <summary>Tries a token, keeping one that was typed if it works. Null tries the one kept here.</summary>
    public async Task<TokenCheck> CheckTokenAsync(string? typed, CancellationToken ct = default)
    {
        if ((typed ?? TokenSource()) is not { Length: > 0 } token) return new([], CommunityText.SetupNeedsToken);
        try
        {
            var cf    = Cloudflare;
            var found = new List<AccountHere>();
            foreach (var a in await cf.AccountsAsync(token, ct)) found.Add(new(a.Id, a.Name, await cf.SubdomainAsync(token, a.Id, ct)));
            if (found.Count == 0) return new([], string.Format(CommunityText.SetupTokenShort, NoAccounts));
            if (typed is not null) TokenKeeper(typed);
            return new(found, string.Format(CommunityText.SetupTokenWorks, string.Join(", ", found.Select(a => a.Name))));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // One that Cloudflare refuses is a mistake to put right on the screen, not a fault to look into.
            if (ex is not CloudflareException) errors.Log(nameof(ServerSetup), "check the token", ex);
            return new([], WhyNot(ex));
        }
    }

    // ── Setting one up ───────────────────────────────────────────────────────

    public Task<SetupOutcome> SetUpAsync(ServerPlan plan, IProgress<string>? progress = null, CancellationToken ct = default) =>
        SayAsync("set up", token => SetUpAsync(token, plan, progress, ct), ct);

    private async Task<SetupOutcome> SetUpAsync(string token, ServerPlan plan, IProgress<string>? progress, CancellationToken ct)
    {
        var cf      = Cloudflare;
        var account = plan.AccountId;
        var name    = string.Join(' ', plan.Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var client  = plan.EveClientId.Trim();
        if (name.Length == 0 || plan.AdminId <= 0) return new(false, CommunityText.SetupIncomplete);
        if (!ClientId().IsMatch(client)) return new(false, CommunityText.SetupBadClientId);
        if (plan.Worker.Length > LongestWorker || !CloudflareDeployService.IsValidWorkerName(plan.Worker)) return new(false, string.Format(CommunityText.SetupBadWorker, LongestWorker));

        // ── Where it will be, before anything is made ──
        var host = "";
        CloudflareClient.Zone? zone = null;
        if (plan.Hostname.Trim().Length > 0)
        {
            if (CloudflareDeployService.CleanHostname(plan.Hostname) is not { } clean) return new(false, CommunityText.ServerBadAddress);
            host = clean;
            zone = await CloudflareDeployService.FindZoneForAsync(cf, token, account, host, ct);
            if (zone is null) return new(false, string.Format(CommunityText.SetupNoDomain, host));
            // ⚠️ Attaching an address takes it from whatever is on it, a store's site included.
            if ((await cf.DomainsAsync(token, account, host, ct)).Any(d => d.Service != plan.Worker)) return new(false, string.Format(CommunityText.SetupAddressTaken, host));
        }
        else
        {
            var shared = await cf.SubdomainAsync(token, account, ct);
            if (shared is null)
            {
                var wanted = CloudflareDeployService.Slug(plan.Subdomain ?? "", 63, "");
                if (wanted.Length == 0) return new(false, CommunityText.SetupNeedsSubdomain);
                try { await cf.CreateSubdomainAsync(token, account, wanted, ct); }
                catch (CloudflareException ex) { return new(false, string.Format(CommunityText.SetupSubdomainTaken, wanted, ex.Message)); }
                shared = wanted;
            }
            host = $"{plan.Worker}.{shared}.workers.dev";
        }
        var address = $"https://{host}/";
        if ((await servers.AllAsync(ct)).Any(s => s.Server.Address != address && string.Equals(s.Server.ClientId, client, StringComparison.OrdinalIgnoreCase)))
            return new(false, CommunityText.SetupClientIdUsed);

        // ⚠️ A name that is taken is a store's site or something else of theirs, and an upload would replace it.
        var there = await ThereAsync(cf, token, account, plan.Worker, ct);
        if (there is { IsServer: false } || there is not null && !string.Equals(there.Settings.GetValueOrDefault("EVE_CLIENT_ID"), client, StringComparison.OrdinalIgnoreCase))
            return new(false, string.Format(CommunityText.SetupWorkerTaken, plan.Worker));

        var version = await PutAsync(cf, token, account, plan.Worker, there, new()
        {
            ["API_HOST"] = host, ["IMAGE_HOST"] = host, ["EVE_CLIENT_ID"] = client, ["SERVER_NAME"] = name,
            ["ADMIN_CHARACTERS"] = plan.AdminId.ToString(CultureInfo.InvariantCulture),
        }, progress, ct);
        if (version is null) return new(false, CommunityText.SetupNewerThere);

        progress?.Report(string.Format(CommunityText.SetupOnAddress, host));
        if (zone is not null)
        {
            await cf.AttachDomainAsync(token, account, zone.Id, host, plan.Worker, ct);
            await cf.SetWorkersDevAsync(token, account, plan.Worker, enabled: false, ct);
        }
        else await cf.SetWorkersDevAsync(token, account, plan.Worker, enabled: true, ct);

        var deployed = await DeployedAsync(ct);
        deployed[address] = new(account, plan.Worker);
        await prefs.SetAsync(DeployedPref, JsonSerializer.Serialize(deployed));

        // ── And until it answers ──
        progress?.Report(CommunityText.SetupWaiting);
        for (var n = 1; ; n++)
        {
            var added = (await servers.AllAsync(ct)).FirstOrDefault(s => s.Server.Address == address) is { } known
                ? await servers.RefreshAsync(known, ct)
                : await servers.AddAsync(address, ct);
            if (added.Value is { } server) return new(true, string.Format(CommunityText.SetupDone, host), host, server);
            if (n >= Waiting.Times) return new(true, string.Format(CommunityText.SetupNotAnswering, host), host);
            await Task.Delay(Waiting.Apart, ct);
        }
    }

    // ── Updating one ─────────────────────────────────────────────────────────

    /// <summary>Puts the newest release on a server that was put up from here.</summary>
    public Task<SetupOutcome> UpdateAsync(OnlineServer server, IProgress<string>? progress = null, CancellationToken ct = default) =>
        SayAsync("update", async token =>
        {
            if (await DeploymentAsync(server, ct) is not { } at) return new(false, CommunityText.SetupNotFromHere);
            var cf = Cloudflare;
            if (await ThereAsync(cf, token, at.AccountId, at.Worker, ct) is not { IsServer: true } there) return new(false, string.Format(CommunityText.SetupGone, at.Worker));
            var before  = there.Settings.GetValueOrDefault(VersionVar);
            var release = await PutAsync(cf, token, at.AccountId, at.Worker, there, [], progress, ct, onlyNewer: true);
            return new(true, string.Format(release is null ? CommunityText.SetupIsNewest : CommunityText.SetupUpdated, release ?? before), server.Host);
        }, ct);

    // ── What both do ─────────────────────────────────────────────────────────

    /// <summary>A Worker that is there already: its settings, and what it keeps things in.</summary>
    private sealed record There(IReadOnlyDictionary<string, string> Settings, string Database, string Bucket)
    {
        public bool IsServer => Database.Length > 0 && Settings.ContainsKey(VersionVar) && Settings.ContainsKey("EVE_CLIENT_ID");
    }

    private static async Task<There?> ThereAsync(CloudflareClient cf, string token, string account, string worker, CancellationToken ct) =>
        await cf.BindingsAsync(token, account, worker, ct) is { } bindings
            ? new(bindings.Where(b => b.Type == "plain_text").ToDictionary(b => b.Name, b => b.Value),
                  bindings.FirstOrDefault(b => b.Type == "d1")?.Value ?? "", bindings.FirstOrDefault(b => b.Type == "r2_bucket")?.Value ?? "")
            : null;

    /// <summary>The newest release on the Worker, with its tables and its bucket. Its version, or null when what is there is newer, or with <paramref name="onlyNewer"/> as new.</summary>
    private async Task<string?> PutAsync(CloudflareClient cf, string token, string account, string worker, There? there,
        Dictionary<string, string> settings, IProgress<string>? progress, CancellationToken ct, bool onlyNewer = false)
    {
        progress?.Report(CommunityText.SetupReading);
        var release  = await new SiteReleases(httpFactory.CreateClient("github"), BuildInfo.IsDevelopmentBuild, Repository).LatestCompatibleAsync(OnlineServers.Protocol, null, ct);
        var manifest = release.Manifest;
        if (there?.Settings.GetValueOrDefault(VersionVar) is { } running
            && (CloudflareDeployService.Newer(running, manifest.Version) || onlyNewer && !CloudflareDeployService.Newer(manifest.Version, running))) return null;

        progress?.Report(CommunityText.SetupDatabase);
        var database = there is { Database.Length: > 0 } ? there.Database
            : (await cf.FindDatabaseAsync(token, account, worker, ct) ?? await cf.CreateDatabaseAsync(token, account, worker, ct)).Id;
        await MigrateAsync(cf, token, account, database, manifest.Migrations ?? [], ct);

        progress?.Report(CommunityText.SetupBucket);
        var bucket = there is { Bucket.Length: > 0 } ? there.Bucket : worker + "-images";
        if (!await cf.BucketExistsAsync(token, account, bucket, ct)) await cf.CreateBucketAsync(token, account, bucket, "i/", DaysKept, ct);   // Chat's pictures go when their messages do.

        // What the release says, then what the server has, then what is asked for now. The version is the release's.
        Dictionary<string, string> all = new(manifest.Bindings?.Vars ?? []);
        foreach (var (key, value) in there?.Settings ?? new Dictionary<string, string>()) all[key] = value;
        foreach (var (key, value) in settings) all[key] = value;
        all[VersionVar] = manifest.Version;

        progress?.Report(string.Format(CommunityText.SetupUploading, manifest.Version));
        var metadata = new Dictionary<string, object>
        {
            ["main_module"]         = "index.js",
            ["compatibility_date"]  = manifest.CompatibilityDate ?? "2025-06-01",
            ["compatibility_flags"] = manifest.CompatibilityFlags ?? [],
            ["bindings"]            = all.Select(v => new Dictionary<string, string> { ["type"] = "plain_text", ["name"] = v.Key, ["text"] = v.Value })
                .Append(new() { ["type"] = "d1", ["name"] = manifest.Bindings?.D1 ?? "DB", ["id"] = database })
                .Append(new() { ["type"] = "r2_bucket", ["name"] = manifest.Bindings?.R2 ?? "IMAGES", ["bucket_name"] = bucket })
                .Concat((manifest.Bindings?.DurableObjects ?? []).Select(o => new Dictionary<string, string> { ["type"] = "durable_object_namespace", ["name"] = o.Name, ["class_name"] = o.ClassName })),
            ["keep_bindings"]       = KeptBindings,
            ["observability"]       = new { enabled = true },
        };
        if (await ClassesAsync(cf, token, account, worker, manifest.Classes ?? [], ct) is { } classes) metadata["migrations"] = classes;
        await cf.UploadScriptAsync(token, account, worker, JsonSerializer.Serialize(metadata), release.Module, ct);
        await cf.SetSchedulesAsync(token, account, worker, manifest.Crons ?? [], ct);
        return manifest.Version;
    }

    /// <summary>What Cloudflare has not been told of the release's classes, or null when it knows it all. ⚠️ Told twice, it refuses the upload.</summary>
    private static async Task<object?> ClassesAsync(CloudflareClient cf, string token, string account, string worker, IReadOnlyList<SiteReleases.ClassChange> changes, CancellationToken ct)
    {
        if (changes.Count == 0) return null;
        var tag  = await cf.ClassTagAsync(token, account, worker, ct);
        var next = changes.Select(c => c.Tag).ToList().IndexOf(tag ?? "") + 1;
        if (next == changes.Count) return null;
        var told = new Dictionary<string, object> { ["new_tag"] = changes[^1].Tag, ["steps"] = changes.Skip(next).Select(c => new { new_sqlite_classes = c.NewSqliteClasses }) };
        if (tag is not null) told["old_tag"] = tag;
        return told;
    }

    /// <summary>
    /// Runs the changes to the tables the database has not had.
    ///
    /// <para>⚠️ Written down in the table wrangler keeps for it, in the same call as each, so one is
    /// never run twice, whether by this or by wrangler, and a server can go from one to the other.</para>
    /// </summary>
    private static async Task MigrateAsync(CloudflareClient cf, string token, string account, string database, IReadOnlyList<SiteReleases.Migration> migrations, CancellationToken ct)
    {
        var had = await cf.QueryAsync(token, account, database,
            "CREATE TABLE IF NOT EXISTS d1_migrations (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT UNIQUE, applied_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP NOT NULL); SELECT name FROM d1_migrations;", ct);
        foreach (var change in migrations.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            if (had.Contains(change.Name)) continue;
            if (!MigrationName().IsMatch(change.Name)) throw new NoReleaseException(NoReleaseException.Reason.Damaged, string.Format(SalesText.ReleaseBadMigration, change.Name));
            var sql = new StringBuilder(change.Sql.TrimEnd());
            if (sql.Length == 0 || sql[^1] != ';') sql.Append("\n;");
            await cf.QueryAsync(token, account, database, sql.Append($"\nINSERT INTO d1_migrations (name) VALUES ('{change.Name}');").ToString(), ct);
        }
    }

    /// <summary>Does it with this machine's token, and says what went wrong in the user's language.</summary>
    private async Task<SetupOutcome> SayAsync(string what, Func<string, Task<SetupOutcome>> act, CancellationToken ct)
    {
        if (TokenSource() is not { Length: > 0 } token) return new(false, CommunityText.SetupNeedsToken);
        try { return await act(token); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            errors.Log(nameof(ServerSetup), what, ex);
            return new(false, WhyNot(ex));
        }
    }

    private static string WhyNot(Exception ex) => ex switch
    {
        CloudflareException { Code: 10042 } => CommunityText.SetupNeedsR2,
        CloudflareException { Code: 6003 or 9109 or 10000 } or CloudflareException { Status: 401 or 403 } => string.Format(CommunityText.SetupTokenShort, ex.Message),
        NoReleaseException { Why: NoReleaseException.Reason.NeedsNewerApp } => CommunityText.SetupNeedsNewerApp,
        NoReleaseException => string.Format(CommunityText.SetupNoRelease, ex.Message),
        TaskCanceledException => CommunityText.SetupTimedOut,
        _ => string.Format(CommunityText.SetupFailed, ex.Message),
    };

    [GeneratedRegex("^[0-9a-fA-F]{32}$")]
    private static partial Regex ClientId();

    [GeneratedRegex(@"^[\w.-]+$")]
    private static partial Regex MigrationName();
}
