using System.Reactive.Threading.Tasks;
using EveConsole.Services;
using EveConsole.Localization;
using EveConsole.Services.WebStore;
using EveConsole.ViewModels;

// ─────────────────────────────────────────────────────────────────────────────
//  The site put on Cloudflare from the Stores screen: the token, the account's workers.dev name,
//  the release fetched and checked, the upload and its secrets, a domain of the owner's own and
//  back again, the EVE application's keys, Check, and the account's name changed.
// ─────────────────────────────────────────────────────────────────────────────

sealed partial class Scenarios
{
    private const string Subdomain = "made-up-shop";
    private const string OwnDomain = "shop." + FakeBackends.Zone;

    private async Task DeployAsync()
    {
        var vm = _vm;
        var cf = backends.Cloudflare;
        var releases = backends.Releases;
        AppLog.ByDesign.Add(("a deploy refused by the made-up Cloudflare", e => e.Source == nameof(CloudflareDeployService)));

        async Task Run(ReactiveUI.Reactive.ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> command, string what)
        {
            await Ui.Wait(command.Execute().ToTask(), what, 30);
            await Ui.Settle(200);
        }

        // ── The token ────────────────────────────────────────────────────────
        await Run(vm.SaveCloudflareTokenCommand, "saving no token");
        Check.Equal(SalesText.DeployPasteToken, vm.DeployStatusText, "Save token with nothing typed");

        vm.CloudflareToken = "a-made-up-token-that-is-wrong";
        await Run(vm.SaveCloudflareTokenCommand, "saving a wrong token");
        Check.Has(vm.DeployStatusText, "Invalid API Token", "a token Cloudflare does not know");
        Check.That(!AppConfig.HasCloudflareToken, "a wrong token was saved");

        vm.CloudflareToken = FakeBackends.GoodToken;
        await Run(vm.SaveCloudflareTokenCommand, "saving the token");
        Check.Has(vm.DeployStatusText, $"Token works for {FakeBackends.AccountName}, which has no workers.dev name yet", "a token for an account with no workers.dev name");
        Check.That(AppConfig.HasCloudflareToken, "the token was not saved");
        Check.Equal("", vm.CloudflareToken, "the token box after saving");
        Check.Equal(FakeBackends.AccountId, vm.CloudflareAccount?.Id, "the account picked for a token that reaches one");
        Check.That(vm.CloudflareTokenText != SalesText.TokenNone, $"the token line after saving: {vm.CloudflareTokenText}");
        await Ui.UntilAsync(async () => (await StoreRowAsync()).WebCloudflareAccountId == FakeBackends.AccountId, 5);
        Check.Equal(FakeBackends.AccountId, (await StoreRowAsync()).WebCloudflareAccountId, "the account kept on the store");

        // ── The account's workers.dev name, asked for on the first deploy ─────
        var prompts = new List<DeployAddressPrompt>();
        var answers = new Queue<DeployAddressChoice?>([null, new("", "taken-name"), new("", Subdomain)]);
        vm.ChooseAddress = p => { prompts.Add(p); return Task.FromResult(answers.Count > 0 ? answers.Dequeue() : null); };

        await Run(vm.DeploySiteCommand, "deploying, then cancelling the question");
        Check.Equal(SalesText.DeployCancelled, vm.DeployStatusText, "Deploy cancelled at the question");
        Check.That(prompts.Count == 1 && prompts[0].AccountSubdomain is null && prompts[0].WorkerName == vm.WebWorkerName,
            $"the question asked: {string.Join("; ", prompts)}");
        Check.Equal(CloudflareDeployService.DefaultWorkerName("Made-Up Emporium"), vm.WebWorkerName, "the worker name a new store is given");

        await Run(vm.DeploySiteCommand, "deploying to a name somebody holds");
        Check.Has(vm.DeployStatusText, "taken-name.workers.dev could not be claimed", "a workers.dev name already taken");
        Check.That(cf.Subdomain is null, "a taken name was claimed");

        await Run(vm.DeploySiteCommand, "deploying with no release out");
        Check.Has(vm.DeployStatusText, "No release of the site was found", "a deploy with nothing released");
        Check.Equal(Subdomain, cf.Subdomain, "the account's workers.dev name, claimed before the release was looked for");
        Check.Equal(0, cf.Uploads.Count, "uploads with nothing released");

        // ── A release whose module is not the one its manifest names; one too new ──
        releases.Publish(new("v0.3.1", "0.3.1", WebStoreProtocol.Version, FakeReleases.Module("0.3.1"), ModuleMatches: false));
        await Run(vm.DeploySiteCommand, "deploying a tampered release");
        Check.Has(vm.DeployStatusText, "does not match its manifest", "a release whose module differs from its manifest");
        Check.Equal(0, cf.Uploads.Count, "uploads of a tampered release");
        releases.List.Clear();
        releases.Publish(new("v9.0.0", "9.0.0", WebStoreProtocol.Version + 1, FakeReleases.Module("9.0.0")));
        await Run(vm.DeploySiteCommand, "deploying with only a release too new");
        Check.Has(vm.DeployStatusText, $"speaks protocol {WebStoreProtocol.Version + 1}", "only a release for a newer app");

        // ── The deploy itself ────────────────────────────────────────────────
        releases.List.Clear();
        var module = FakeReleases.Module("0.3.1");
        releases.Publish(new("v0.3.1", "0.3.1", WebStoreProtocol.Version, module));
        await Run(vm.DeploySiteCommand, "deploying");
        var worker = vm.WebWorkerName;
        // The address was typed in by hand, so it stays; the site there still runs 0.3.0.
        Check.Has(vm.DeployStatusText, $"Site uploaded to {SiteUrl}; it still answers as 0.3.0", "a deploy to a site still on the old version");
        Check.Has(vm.DeployStatusText, "Buyers cannot sign in yet", "the deploy's word about sign-in with no keys");
        var upload = cf.Uploads.LastOrDefault();
        Check.Equal(worker, upload.Script, "the script uploaded");
        Check.Equal(FakeReleases.Hash(module), FakeReleases.Hash(upload.Module ?? []), "the module uploaded is the release's");
        var bindings = upload.Metadata?["bindings"]?.AsArray().Select(b => $"{b!["type"]}:{b["name"]}={b["id"] ?? b["text"]}").ToList() ?? [];
        Check.That(bindings.Contains($"d1:DB={cf.Databases.GetValueOrDefault(worker)}") && bindings.Contains("plain_text:SITE_VERSION=0.3.1")
                   && bindings.Contains("plain_text:STORE_FLAVOUR=made-up"), $"the upload's bindings: {string.Join(", ", bindings)}");
        Check.Equal("index.js", upload.Metadata?["main_module"]?.GetValue<string>(), "the upload's main module");
        Check.Equal(1, cf.Databases.Count, "databases made for the site");
        Check.That(cf.Secrets.Any(s => s.Script == worker && s.Name == "STORE_SYNC_SECRET" && s.Text == Site.Secret), "the sync secret was not put on the site");
        Check.That(!cf.Secrets.Any(s => s.Name.StartsWith("EVE_", StringComparison.Ordinal)), "blank EVE keys were put on the site");
        Check.Equal(true, cf.WorkersDev.GetValueOrDefault(worker), "the workers.dev address switched on");
        Check.Equal(SiteUrl, (await StoreRowAsync()).WebUrl, "the hand-typed address after a deploy");
        Check.Equal(worker, (await StoreRowAsync()).WebWorkerName, "the worker name kept on the store");

        Site.Version = "0.3.1";
        await Run(vm.DeploySiteCommand, "deploying again");
        Check.Has(vm.DeployStatusText, $"Site 0.3.1 is up at {SiteUrl}.", "a deploy the site confirms");
        Check.Equal(1, cf.Databases.Count, "databases after a second deploy (the first one kept)");
        Check.Equal(2, cf.Uploads.Count, "uploads after two deploys");

        // ── Check ────────────────────────────────────────────────────────────
        await Run(vm.CheckSiteCommand, "checking the site");
        Check.Equal("Site runs 0.3.1, the newest release. Sign-in is not set up on the site: it has no EVE application keys. Enter them on this tab; a site deployed from here gets them at once.",
            vm.DeployStatusText, "Check on a site up to date with no keys");
        releases.Publish(new("v0.3.2", "0.3.2", WebStoreProtocol.Version, FakeReleases.Module("0.3.2")));
        Site.SsoConfigured = null;
        await Run(vm.CheckSiteCommand, "checking with a release out");
        Check.Equal("Site runs 0.3.1. Release 0.3.2 is available — press Deploy to update.", vm.DeployStatusText, "Check with a newer release");
        releases.Publish(new("v1.0.0", "1.0.0", WebStoreProtocol.Version + 1, FakeReleases.Module("1.0.0")));
        await Run(vm.CheckSiteCommand, "checking with a release for a newer app");
        Check.Equal($"Site runs 0.3.1. Release 1.0.0 is out but needs a newer EVE Console (protocol {WebStoreProtocol.Version + 1}).", vm.DeployStatusText, "Check with a release too new");
        releases.List.RemoveAll(r => r.Version is "1.0.0" or "0.3.2");
        Site.Protocol = WebStoreProtocol.Version + 1;
        await Run(vm.CheckSiteCommand, "checking a site a protocol ahead");
        Check.Has(vm.DeployStatusText, "update EVE Console)", "Check on a site a protocol ahead");
        Site.Protocol = WebStoreProtocol.Version;
        Site.SsoConfigured = false;

        // ── The EVE application's keys, placed on the site the moment both are saved ──
        vm.WebEveClientId = "made-up-client-id";
        await Ui.Settle(300);
        Check.That(!cf.Secrets.Any(s => s.Name == "EVE_CLIENT_ID"), "a lone Client ID went to the site");
        Check.That(vm.WebSsoMissing, "no warning with only a Client ID");
        vm.WebEveClientSecret = "made-up-secret-key";
        await Ui.Expect(() => vm.DeployStatusText.StartsWith("EVE application keys placed", StringComparison.Ordinal), $"saving both keys said '{vm.DeployStatusText}'", 15);
        Check.That(cf.Secrets.Any(s => s.Name == "EVE_CLIENT_ID" && s.Text == "made-up-client-id")
                && cf.Secrets.Any(s => s.Name == "EVE_CLIENT_SECRET" && s.Text == "made-up-secret-key"), "the keys did not reach the site");
        Check.That(!vm.WebSsoMissing, "the warning stays with both keys");
        await Ui.Expect(() => vm.WebSiteSsoBad, "the screen does not say the site lacks the keys", 10);
        Check.Equal(string.Format(SalesText.SsoKeysNotOnSite, SalesText.SsoSendThem), vm.WebSiteSsoText, "the line about a site without the keys");

        Site.SsoConfigured = true;
        Site.SsoClientId = "made-up-client-id";
        Site.SsoFingerprint = CloudflareDeployService.KeyFingerprint("made-up-secret-key");
        vm.WebEveClientSecret = "made-up-secret-key";
        await Ui.Expect(() => vm.WebSiteSsoGood, $"the screen does not say the site holds these keys: {vm.WebSiteSsoText}", 10);
        Check.Equal(SalesText.SsoReadySame, vm.WebSiteSsoText, "the line about a site holding the same keys");
        Site.SsoFingerprint = CloudflareDeployService.KeyFingerprint("an-older-secret");
        vm.WebEveClientSecret = "made-up-secret-key";
        await Ui.Expect(() => vm.WebSiteSsoBad, "the screen does not say the site's keys differ", 10);
        Check.Equal(string.Format(SalesText.SsoKeysDiffer, SalesText.SsoSendThem), vm.WebSiteSsoText, "the line about different keys");
        await Run(vm.CheckSiteCommand, "checking a site with other keys");
        Check.Has(vm.DeployStatusText, "are not the ones saved here", "Check on a site with other keys");
        Site.SsoFingerprint = CloudflareDeployService.KeyFingerprint("made-up-secret-key");
        Check.That(!vm.WebEveClientId.Contains("secret") && vm.WebCallbackUrl == SiteUrl + "/auth/callback", $"the callback shown: {vm.WebCallbackUrl}");

        // ── A domain of the owner's own, and back to the free address ────────
        Site.Install(OwnDomain);
        vm.WebCustomHostname = "shop.elsewhere.test";
        await Ui.Settle(200);
        await Run(vm.DeploySiteCommand, "deploying to a domain not on the account");
        Check.Has(vm.DeployStatusText, "No domain on this Cloudflare account holds shop.elsewhere.test", "a domain the account does not hold");

        vm.WebCustomHostname = "not a host!";
        await Ui.Settle(200);
        await Run(vm.DeploySiteCommand, "deploying to something that is no hostname");
        Check.Has(vm.DeployStatusText, "is not a hostname", "a hostname that is not one");

        vm.WebCustomHostname = "HTTPS://Shop." + FakeBackends.Zone + "/";
        await Ui.Settle(200);
        await Run(vm.DeploySiteCommand, "deploying to the owner's domain");
        Check.Equal($"Site 0.3.1 is up at https://{OwnDomain}.", vm.DeployStatusText, "a deploy to the owner's domain");
        Check.That(cf.Domains.Any(d => d.Hostname == OwnDomain && d.Service == worker), $"the domains on the account: {string.Join(", ", cf.Domains)}");
        Check.Equal(false, cf.WorkersDev.GetValueOrDefault(worker, true), "the workers.dev address on a site with its own domain");
        Check.Equal($"https://{OwnDomain}", (await StoreRowAsync()).WebUrl, "the address after moving to the owner's domain");

        var free = $"{worker}.{Subdomain}.workers.dev";
        Site.Install(free);
        vm.WebUsesFreeAddress = true;
        await Ui.Settle(300);
        Check.Equal("", vm.WebCustomHostname, "the hostname after picking the free address");
        await Run(vm.DeploySiteCommand, "deploying back to workers.dev");
        Check.Equal($"Site 0.3.1 is up at https://{free}.", vm.DeployStatusText, "a deploy back to the free address");
        Check.That(!cf.Domains.Any(d => d.Hostname == OwnDomain), "the owner's domain was not let go");
        Check.Equal($"https://{free}", (await StoreRowAsync()).WebUrl, "the address after moving back");
        Check.Equal(true, cf.WorkersDev.GetValueOrDefault(worker), "the workers.dev address after moving back");

        // ── The account's workers.dev name changed from here ─────────────────
        var asked = new List<string>();
        vm.AskText = (title, label, hint, current) => { asked.Add(current); return Task.FromResult<string?>(asked.Count switch { 1 => null, 2 => "taken-name", 3 => "Not A Name!", _ => "made-up-renamed" }); };
        var before = vm.DeployStatusText;
        await Run(vm.RenameSubdomainCommand, "renaming, then cancelling");
        Check.Equal(before, vm.DeployStatusText, "a rename cancelled at the question");
        Check.Equal(Subdomain, asked.FirstOrDefault(), "the name offered to edit");
        await Run(vm.RenameSubdomainCommand, "renaming to a name somebody holds");
        Check.Has(vm.DeployStatusText, "somebody may have that one", "a rename to a name already taken");
        await Run(vm.RenameSubdomainCommand, "renaming to a name with spaces");
        Check.Equal("The account's workers.dev name is now not-a-name, and the store's site address followed. Update the EVE application's callback to the new address.",
            vm.DeployStatusText, "a rename tidied into a slug");
        Site.Install($"{worker}.made-up-renamed.workers.dev");
        await Run(vm.RenameSubdomainCommand, "renaming again");
        Check.Has(vm.DeployStatusText, "is now made-up-renamed, and the store's site address followed", "a rename the store's address follows");
        Check.Equal($"https://{worker}.made-up-renamed.workers.dev", (await StoreRowAsync()).WebUrl, "the store's address after the rename");
        Check.Equal("The account's workers.dev name is already made-up-renamed.", (await _deploy.RenameSubdomainAsync(FakeBackends.AccountId, "made-up-renamed")).Text, "renaming to the same name");

        // The site still syncs at its new address.
        var line = await _sync.SyncStoreNowAsync(_storeId);
        Check.That(line.StartsWith("Synced", StringComparison.Ordinal), $"a sync at the renamed address said: {line}");

        // ── Without the token ────────────────────────────────────────────────
        await Run(vm.ForgetCloudflareTokenCommand, "forgetting the token");
        Check.Equal(SalesText.DeployTokenGone, vm.DeployStatusText, "Forget token");
        Check.Equal(SalesText.TokenNone, vm.CloudflareTokenText, "the token line after forgetting it");
        vm.ChooseAddress = null;
        await Run(vm.DeploySiteCommand, "deploying with no token");
        Check.Has(vm.DeployStatusText, "No Cloudflare API token is saved", "a deploy with no token");
        Check.Has((await _deploy.PutEveKeysAsync(_storeId)).Text, "No Cloudflare API token", "placing keys with no token");
        Check.Has((await _deploy.RenameSubdomainAsync(FakeBackends.AccountId, "x")).Text, "No Cloudflare API token", "a rename with no token");
        Check.Equal("The store no longer exists.", (await _deploy.CheckSiteAsync(987_654)).Text, "Check on a store that does not exist");
    }
}
