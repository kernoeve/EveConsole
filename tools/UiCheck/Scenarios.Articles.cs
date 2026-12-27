using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.Extensions.DependencyInjection;

// ── Articles in folders, on more than one server ─────────────────────────────
// Guards the Articles tool and the servers added beside eveconsole.com, against made-up copies of
// both: a server added in Settings and refused when it is no such thing, folders made by whoever runs
// one and closed to whoever does not, an article put in a folder and a page of another site listed
// beside it, somebody else's moved, a search through the tree, a group's members by name, and a
// comment that goes to the one server chosen for it.
static partial class Scenarios
{
    private const string OwnHost = "guides.example.invalid";

    private static async Task Articles()
    {
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            if (!db.SdeTypes.Any(t => t.TypeId == CommunityItem))   // There already when the community scenario ran first.
                db.SdeTypes.Add(new SdeType { TypeId = CommunityItem, GroupId = 990_221, Name = "Harness Talking Point", Published = true, PortionSize = 1 });
            await db.SaveChangesAsync();
        }

        var fake = new FakeOnline();
        fake.Install(OnData.Web);
        var own = new FakeOnline(OwnHost, "harness-own-key") { IAmAdmin = true };
        own.Install(OnData.Web);
        var prefs    = Ui.Services.GetRequiredService<AppPreferencesService>();
        var servers  = Ui.Services.GetRequiredService<OnlineServers>();
        var stranger = new OnlineCharacter(95_000_002, "Harness Stranger");

        var (window, view, vmObj) = await Ui.OpenTool("articles");
        if (view is null || window is null || vmObj is not ArticlesViewModel tool) return;
        await Ui.Expect(() => tool.IsSignedOut && Ui.VisibleText(view).Contains(CommunityText.ArticlesSignedOut), "the Articles tool does not say it needs a sign-in");
        Ui.CloseTool("articles");

        // There is no engine here, nor may a page be asked for: what is checked is when one would be.
        WebPages.AvailableOverride = true;
        var fetch = SiteIcons.Fetch;
        SiteIcons.Fetch = (url, _, _) => Task.FromResult(url switch
        {
            "https://example.invalid/guide?a=1&b=2" => "<link rel='icon' href='/broken.png' sizes='32x32'><link rel='icon' href='/icon.png'>"u8.ToArray(),
            "https://example.invalid/broken.png"    => "not a picture"u8.ToArray(),
            "https://example.invalid/icon.png"      => RedSquare(),
            _ => null,
        });
        await fake.SignInAsync(prefs);
        try
        {
            var guides = fake.AddFolder("Harness Guides", FolderAdd.Everyone);
            var ships  = fake.AddFolder("Ships", null, guides.Id);
            fake.AddFolder("From the Makers", FolderAdd.Admins);
            fake.AddDocument(new NewDocument(OnlineDocumentType.Article, "Flying a Harness", "# Flying\n\nSlowly.", ["ships"], [], FolderId: ships.Id), stranger, DateTimeOffset.UtcNow.AddDays(-3));
            fake.AddDocument(new NewDocument(OnlineDocumentType.Article, "Not in Any Folder", "x", [], []), stranger, DateTimeOffset.UtcNow);

            await ServerAddedInSettings(own, prefs);
            await FoldersAndArticles(fake, own, stranger, servers);
            await GroupsByName(own);
            await CommentOnOneServer(fake, own);
        }
        finally
        {
            WebPages.AvailableOverride = null;
            SiteIcons.Fetch = fetch;
            foreach (var s in await servers.AllAsync()) await servers.RemoveAsync(s);
            await Ui.Services.GetRequiredService<OnlineServices>().SignOutAsync();
            Ui.CloseTool("articles");
        }
    }

    private static byte[] RedSquare()
    {
        using var picture = new SkiaSharp.SKBitmap(100, 50);
        picture.Erase(SkiaSharp.SKColors.Red);
        using var png = picture.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static async Task ServerAddedInSettings(FakeOnline own, AppPreferencesService prefs)
    {
        Ui.Vm.OpenSettingsTab?.Invoke(SettingsText.TabOnlineServices);
        if (!await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(w => w.IsVisible), "Settings did not open at Online Services", 20)) return;
        var settings = Ui.Windows.OfType<SettingsWindow>().First();
        var vm = ((SettingsViewModel)settings.DataContext!).OnlineVm;
        settings.Width = 1100; settings.Height = 900;
        await Ui.Settle();

        var box = Ui.Named<TextBox>(settings, "ServerAddressBox");
        if (!Check.That(box is { IsEffectivelyVisible: true }, "no box for a server's address")) return;
        await Ui.Type(box!, "http://" + OwnHost);
        await Ui.Click(Ui.ButtonWithText(settings, CommunityText.AddServer), "Add Server");
        await Ui.Expect(() => vm.ServerStatus == CommunityText.ServerBadAddress && vm.Servers.Count == 0, $"a server without a secure address said '{vm.ServerStatus}'");
        await Ui.Type(box!, OwnHost);
        await Ui.Click(Ui.ButtonWithText(settings, CommunityText.AddServer), "Add Server");
        await Ui.Expect(() => vm.Servers is [{ Name: "Harness Corporation", Address: OwnHost, IsSignedOut: true }] && box!.Text == "", $"the server was not added ('{vm.ServerStatus}')");
        Ui.Shot(settings, "scenario-articles-settings");

        await own.SignInAsync(prefs);
        await vm.RefreshServersAsync();
        await Ui.Expect(() => vm.Servers[0].IsSignedIn, "the server does not show as signed in to");
        Ui.Shot(settings, "scenario-articles-settings-signed-in");
        await OwnServerSetUp(settings, vm);
        settings.Close();
        await Ui.Settle();
    }

    // A server set up on a made-up Cloudflare account from its window, then updated from its line in Settings.
    private static async Task OwnServerSetUp(SettingsWindow settings, OnlineServicesSettingsViewModel vm)
    {
        const string host = "eveconsole-made-up-pilots.made-up.workers.dev", client = "0123456789abcdef0123456789abcdef";
        var setup = Ui.Services.GetRequiredService<ServerSetup>();
        string? token = null;
        setup.TokenSource = () => token;
        setup.TokenKeeper = t => token = t;
        setup.Waiting     = (3, TimeSpan.FromMilliseconds(50));
        var cloud    = new FakeCloudflare(OnData.Web) { Subdomain = "made-up" };
        var releases = new FakeReleases(OnData.Web, ServerSetup.Repository, m => m["bindings"]!["vars"] = new System.Text.Json.Nodes.JsonObject { ["SERVICE_VERSION"] = m["version"]!.GetValue<string>() });
        releases.Publish(new("v0.4.0", "0.4.0", 1, FakeReleases.Module("0.4.0")));
        new FakeOnline(host, "harness-made-key") { Server = new ServerAnswer("Made-Up Pilots", "0.4.0", 1, client, false) }.Install(OnData.Web);

        await Ui.Click(Ui.Named<Button>(settings, "SetUpServerButton"), "Set Up Your Own");
        if (!await Ui.Expect(() => Ui.Windows.OfType<ServerSetupWindow>().Any(w => w.IsVisible), "the window that sets a server up did not open", 20)) return;
        var window = Ui.Windows.OfType<ServerSetupWindow>().First();
        var at     = (ServerSetupViewModel)window.DataContext!;
        var go     = Ui.Named<Button>(window, "GoButton")!;
        await Ui.Expect(() => !at.IsBusy, "it is still loading");
        if (at.Characters.Count == 0) at.Characters.Add(new OnlineCharacter(95_000_001, "Harness Pilot"));   // None has signed in when this runs alone.
        Check.That(!go.IsEffectivelyEnabled && Ui.Named<TextBox>(window, "CallbackBox")!.Text == "http://localhost:5052/callback", "it can be set up with nothing filled in, or the callback is not shown");

        await Ui.Type(Ui.Named<TextBox>(window, "TokenBox")!, "wrong");
        await Ui.Click(Ui.Named<Button>(window, "SaveTokenButton"), "Save Token");
        await Ui.Expect(() => !at.IsBusy && at.Accounts.Count == 0 && at.TokenStatus.Length > 0 && token is null, $"a token that is refused: '{at.TokenStatus}'");
        await Ui.Type(Ui.Named<TextBox>(window, "TokenBox")!, FakeBackends.GoodToken);
        await Ui.Click(Ui.Named<Button>(window, "SaveTokenButton"), "Save Token");
        await Ui.Expect(() => at.Account?.Name == FakeBackends.AccountName && at.Token == "" && token == FakeBackends.GoodToken, $"the token was not kept: '{at.TokenStatus}'");
        await Ui.Type(Ui.Named<TextBox>(window, "NameBox")!, "Made-Up Pilots");
        await Ui.Type(Ui.Named<TextBox>(window, "ClientIdBox")!, "not one");
        at.Admin = at.Characters[0];
        await Ui.Expect(() => at.FreeAddress.Contains(host, StringComparison.Ordinal) && go.IsEffectivelyEnabled, $"its address: '{at.FreeAddress}'");
        await Ui.Click(go, "Set It Up");
        await Ui.Expect(() => at.Failed && at.Status == CommunityText.SetupBadClientId && at.CanType, $"what is no Client ID said '{at.Status}'");
        await Ui.Type(Ui.Named<TextBox>(window, "ClientIdBox")!, client);
        Ui.Shot(window, "scenario-articles-setup");
        await Ui.Click(go, "Set It Up");
        await Ui.Expect(() => at.IsDone && at.Status == string.Format(CommunityText.SetupDone, host) && !go.IsVisible, $"it was not set up: '{at.Status}'", 20);
        Ui.Shot(window, "scenario-articles-setup-done");
        window.Close();

        await Ui.Expect(() => vm.Servers.Any(s => s is { Address: host, IsOurs: true }) && vm.Servers.Any(s => s is { Address: OwnHost, IsOurs: false }) && vm.ServerAddress == "", "the server is not in the list as one to update from here");
        var row = vm.Servers.First(s => s.Address == host);
        releases.Publish(new("v0.4.1", "0.4.1", 1, FakeReleases.Module("0.4.1")));
        await Ui.Click(Ui.ButtonWithText(settings, CommunityText.UpdateServer), "Update Server");
        await Ui.Expect(() => row.Status == string.Format(CommunityText.SetupUpdated, "0.4.1") && cloud.Uploads.Count == 2, $"it was not updated: '{row.Status}'");
        Ui.Shot(settings, "scenario-articles-setup-row");
        await Ui.Services.GetRequiredService<OnlineServers>().RemoveAsync(row.Connection);
        await vm.RefreshServersAsync();
    }

    private static IEnumerable<ArticleNodeVm> Lines(IEnumerable<ArticleNodeVm> nodes) => nodes.SelectMany(n => Lines(n.Children).Prepend(n));
    // As it will look, with everything Markdown has, by its icons and by its signs; and as Markdown for whoever would rather.
    private static async Task ArticleWritten(Control view, Window window, DocumentPaneViewModel pane)
    {
        var editor = Ui.Named<ArticleEditor>(view, "ArticleBox");
        if (!await Ui.Expect(() => editor is { IsEffectivelyVisible: true } && !pane.IsMarkdown, "an article is not written as it will look")) return;
        var box = editor!.Box;
        Button Icon(string name) => Ui.Named<Button>(editor, name)!;
        var sizes = Ui.Named<ComboBox>(editor, "Sizes")!;
        Check.That(!Ui.All<EnterKeyButton>(editor).Any(b => b.IsEffectivelyVisible), "an article offers to be sent with Enter");

        box.Focus();
        sizes.SelectedIndex = 1;
        await Letters(box, "Forming up");
        Press(box, Key.Enter);
        Check.Equal(0, sizes.SelectedIndex, "the size after a heading");
        await Letters(box, "Be there, ");
        await Ui.Click(Icon("HighlightButton"), "highlighting");
        await Letters(box, "on time");
        await Ui.Click(Icon("HighlightButton"), "highlighting no more");
        await Letters(box, " at 10");
        await Ui.Click(Icon("RaisedButton"), "raising");
        await Letters(box, "th");
        await Ui.Click(Icon("RaisedButton"), "raising no more");
        Press(box, Key.Enter);
        await Letters(box, "## What to bring");
        Check.Equal(2, sizes.SelectedIndex, "the size of a heading typed with its signs");
        Press(box, Key.Enter);
        await Ui.Click(Icon("ChecksButton"), "a checklist");
        await Letters(box, "Drones");
        Press(box, Key.Enter);
        await Letters(box, "Ammo 🎉");
        Press(box, Key.Enter);
        Press(box, Key.Enter);
        await Ui.Click(Icon("RuleButton"), "a line across");
        await Ui.Click(Icon("TableButton"), "a table");
        Button? Insert() => Ui.OpenPopups().SelectMany(p => p.Child?.GetVisualDescendants().OfType<Button>() ?? []).FirstOrDefault(b => b.Name == "InsertTableButton");
        if (await Ui.Expect(() => Insert() is not null, "the table's icon asks for no size")) await Ui.PointerClick(Insert(), "Insert Table");
        await Letters(box, "Hull");
        await Ui.Settle();
        Ui.Shot(window, "scenario-articles-writing");
        var (one, two, three) = (string.Format(CultureInfo.CurrentCulture, EveChatText.TableHeading, 1), string.Format(CultureInfo.CurrentCulture, EveChatText.TableHeading, 2), string.Format(CultureInfo.CurrentCulture, EveChatText.TableHeading, 3));
        var gap = $"| {new string(' ', one.Length)} | {new string(' ', two.Length)} | {new string(' ', three.Length)} |";
        Check.Equal($"# Forming up\nBe there, ==on time== at 10^th^\n\n## What to bring\n- [ ] Drones\n- [ ] Ammo 🎉\n\n---\n\n| Hull | {two} | {three} |\n| {new string('-', one.Length)} | {new string('-', two.Length)} | {new string('-', three.Length)} |\n{gap}\n{gap}\n{gap}",
            pane.EditBody.Replace("th^\n##", "th^\n\n##", StringComparison.Ordinal), "the article as it is kept");

        pane.IsPreview = true;
        await Ui.Expect(() => Ui.All<MarkdownView>(view).FirstOrDefault(m => m.IsEffectivelyVisible) is { } read && string.Join("\n", Ui.All<TextBlock>(read).Select(t => t.Inlines is { Count: > 0 } words ? words.Text : t.Text)) is var seen && seen.Contains("Hull", StringComparison.Ordinal) && seen.Contains("☐", StringComparison.Ordinal) && !seen.Contains("==", StringComparison.Ordinal) && !seen.Contains("[ ]", StringComparison.Ordinal), "the article is not read as it was written");
        await Ui.Settle();
        Ui.Shot(window, "scenario-articles-preview");
        pane.IsPreview = false;

        // A picture has no place among the words, so an article with one stays Markdown.
        var check = Ui.Named<CheckBox>(view, "MarkdownCheck")!;
        await Ui.PointerClick(check, "Edit as Markdown");
        await Ui.Expect(() => Ui.Named<TextBox>(view, "MarkdownBox") is { IsEffectivelyVisible: true } && !editor.IsEffectivelyVisible, "the article is not shown as Markdown");
        pane.EditBody = "![a map](https://images.example.invalid/a.png)";
        await Ui.PointerClick(check, "Edit as Markdown, cleared");
        await Ui.Expect(() => check.IsChecked == true && pane is { IsMarkdown: true, ShowsOnlyMarkdown: true, EditBody: "![a map](https://images.example.invalid/a.png)" }, "an article with a picture left Markdown, and would lose it");
        pane.EditBody = "**Bold**";
        await Ui.PointerClick(check, "Edit as Markdown, cleared");
        await Ui.Expect(() => check.IsChecked == false && editor.IsEffectivelyVisible && box.Text == "Bold" && !pane.ShowsOnlyMarkdown, $"back from Markdown the box shows: {box.Text}");
    }

    private static ArticleNodeVm? Line(ArticlesViewModel tool, string name) => Lines(tool.Roots).FirstOrDefault(n => n.Name == name);

    private static async Task FoldersAndArticles(FakeOnline fake, FakeOnline own, OnlineCharacter stranger, OnlineServers servers)
    {
        var (window, view, vmObj) = await Ui.OpenTool("articles");
        if (view is null || window is null || vmObj is not ArticlesViewModel tool) return;
        await Ui.Expect(() => tool.Roots.Count == 2 && Line(tool, "Flying a Harness") is not null, $"the two servers are not in the tree ('{tool.Status}')");
        Check.Equal("EVE Console|From the Makers|Harness Guides|Ships|Flying a Harness|Harness Corporation", string.Join("|", Lines(tool.Roots).Select(n => n.Name)), "the tree: folders by name, and only what is in one");
        Check.That(Line(tool, "From the Makers") is { IsClosed: true } && Line(tool, "Ships") is { IsClosed: false }, "which folders are closed to me");

        tool.Selected = Line(tool, "Harness Guides");
        Check.That(!tool.MayManage, "the folders of a server I do not run can be changed");
        tool.Selected = Line(tool, "Flying a Harness");
        await Ui.Expect(() => tool.Pane.Title == "Flying a Harness" && tool.Pane.IsReading && !tool.Pane.MayMove, "the article did not open");

        // On my own: a folder, one inside it for admins, and the first is refused while it holds the second.
        tool.Selected = Line(tool, "Harness Corporation");
        await Ui.Expect(() => tool.MayManage && Ui.ButtonWithText(view, CommunityText.NewFolder) is not null, "I cannot make folders on a server I run");
        await MakeFolder(view, "Fleet", FolderAdd.Everyone, shot: "scenario-articles-folder");
        await Ui.Expect(() => Line(tool, "Fleet") is not null, $"the folder was not made ('{tool.Status}')");
        tool.Selected = Line(tool, "Fleet");
        await MakeFolder(view, "Leadership", FolderAdd.Admins);
        await Ui.Expect(() => Line(tool, "Fleet")?.Children.Any(n => n.Name == "Leadership") == true, "the folder was not made inside the one selected");
        tool.Selected = Line(tool, "Fleet");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.DeleteFolder), "Delete Folder");
        await Answer<ConfirmDialog>(d => Ui.Named<Button>(d, "YesButton"), "deleting a folder");
        await Ui.Expect(() => tool.Status == CommunityText.ErrNotEmpty && own.Folders.Count == 2, $"a folder with another in it: '{tool.Status}'");

        // An article begun with the folder selected goes there.
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.WriteArticle), "Write an Article");
        var pane = tool.Pane;
        await Ui.Expect(() => pane.IsEditing && pane is { IsBrowsable: true, EditFolder.Name: "Fleet" } && pane.EditServer?.Value.Server.Host == OwnHost, "the article is not for the folder it was begun in");
        Check.That(pane.HasServerChoice && pane.EditNote.Contains(OwnHost, StringComparison.Ordinal), $"the note does not say who will read it: '{pane.EditNote}'");
        pane.EditTitle = "Forming Up";
        await ArticleWritten(view, window, pane);
        pane.EditBody  = "# Forming up\n\nBe there.";
        await Ui.Settle();
        Ui.Shot(window, "scenario-articles-write");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.Publish), "Publish");
        await Ui.Expect(() => pane.IsReading && Line(tool, "Forming Up") is not null && tool.Selected?.Name == "Forming Up", $"the article is not in the tree ('{pane.EditStatus}')");
        Check.That(own.Documents.Single() is { Title: "Forming Up", FolderId: not null } && !fake.Documents.Any(d => d.Title == "Forming Up"), "the article went to the wrong server");

        // A page of another site, on eveconsole.com's: one folder there is closed, so it is not offered.
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.AddWebPage), "Add a Web Page");
        await Ui.Expect(() => pane is { IsEditing: true, IsEditingLink: true }, "adding a web page did not start");
        pane.EditServer = pane.EditServers.First(s => s.Value.Server.IsEveConsole);
        await Ui.Expect(() => pane.EditFolders.Count == 2 && pane.EditFolders.Select(f => f.Name).SequenceEqual(["Harness Guides", "Harness Guides / Ships"]), $"the folders offered: {string.Join("|", pane.EditFolders.Select(f => f.Name))}");
        pane.EditTitle = "A Guide Elsewhere";
        Check.That(!pane.CanPublish, "a web page with no address can be published");
        pane.EditUrl    = "https://example.invalid/guide?a=1&b=2";
        pane.EditBody   = "Good on the basics.";
        pane.IsBrowsable = true;
        pane.EditFolder = pane.EditFolders[1];
        await Ui.Settle();
        Ui.Shot(window, "scenario-articles-web-page");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.Publish), "Publish");
        await Ui.Expect(() => pane is { IsReading: true, IsLink: true, LinkAddress: "https://example.invalid/guide?a=1&b=2" } && Line(tool, "A Guide Elsewhere") is { IsLink: true }, $"the web page is not in the tree ('{pane.EditStatus}')");
        // The site's icon comes after it, and is kept with the link: the one that is no picture is passed over.
        await Ui.Expect(() => Line(tool, "A Guide Elsewhere") is { HasIcon: true, IsPlainLink: false, Icon.PixelSize: { Width: 32, Height: 32 } }, "the web page did not get its site's icon");
        Check.That(fake.Documents.Single(d => d.Title == "A Guide Elsewhere").Icon is { Length: > 0 }, "the icon was not kept with the link");
        await Ui.Settle();
        Ui.Shot(window, "scenario-articles-link");

        // It goes to the user's browser, by the address shown.
        var (was, opened) = (EntityNavigator.Instance.OpenUrl, "");
        EntityNavigator.Instance.OpenUrl = url => opened = url;
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.OpenInBrowser), "Open in Browser");
        EntityNavigator.Instance.OpenUrl = was;
        Check.Equal("https://example.invalid/guide?a=1&b=2", opened, "what Open in Browser opens");

        // ⚠️ A site is asked for nothing until its page is asked for by name; after that its pages show at once.
        Check.That(pane is { IsShowingPage: false, CanShowPage: true } && !WebPages.IsAllowed(new Uri(pane.LinkAddress)), "a stranger's page is shown without being asked for");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.ShowPage), "Show the Page");
        await Ui.Expect(() => pane is { IsShowingPage: true, CanShowPage: false } && Ui.Find<EveConsole.Controls.WebPageView>(view, w => w.IsEffectivelyVisible) is not null, "the page is not shown");
        await Ui.Settle();
        Ui.Shot(window, "scenario-articles-page");
        tool.Selected = Line(tool, "Flying a Harness");
        await Ui.Expect(() => pane is { Title: "Flying a Harness", IsShowingPage: false }, "the page stays when another article is chosen");
        tool.Selected = Line(tool, "A Guide Elsewhere");
        await Ui.Expect(() => pane is { Title: "A Guide Elsewhere", IsShowingPage: true, PageAddress: "https://example.invalid/guide?a=1&b=2" }, "a page of a site already allowed is not shown at once");

        // The page stays the same one while another tab is in front, and ends when its own is closed.
        var web = Ui.Find<EveConsole.Controls.WebPageView>(view)!;
        Ui.Vm.Show(TabOf("overview")!);
        await Ui.Settle();
        Check.Equal("https://example.invalid/guide?a=1&b=2", web.Address, "the page, while another tab is in front");
        Ui.CloseTool("articles");
        await Ui.Settle();
        Check.That(web.Address is null, "the page goes on after its tab was closed");
        (window, view, _) = await Ui.OpenTool("articles");
        if (view is null || window is null) return;
        await Ui.Expect(() => Line(tool, "A Guide Elsewhere") is not null && tool.Pane is { Title: "A Guide Elsewhere", IsShowingPage: true } && !ReferenceEquals(web, Ui.Find<EveConsole.Controls.WebPageView>(view)), "Articles opened again does not show what it did");
        Check.That(!WebPages.IsAllowed(new Uri("https://sub.example.invalid/")), "allowing one site allowed another");
        Check.That(WebPages.AddressOf("file:///c:/x") is null && WebPages.AddressOf("javascript:alert(1)") is null, "something other than a web address counts as a page");

        // Taken out of its folder: it is gone from the tree, and still there.
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.Edit), "Edit");
        await Ui.Expect(() => pane is { IsEditing: true, IsBrowsable: true, EditFolder.Name: "Harness Guides / Ships", HasServerChoice: false }, "changing it does not show its folder");
        pane.IsBrowsable = false;
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.SaveChanges), "Save");
        await Ui.Expect(() => pane.IsReading && Line(tool, "A Guide Elsewhere") is null && fake.Documents.Single(d => d.Mine) is { FolderId: null, Url: "https://example.invalid/guide?a=1&b=2" }, "it was not taken out of its folder");

        // Somebody else's, moved by who runs the server.
        own.AddDocument(new NewDocument(OnlineDocumentType.Article, "Misplaced", "Here by mistake.", ["mistake"], [], FolderId: own.Folders.First(f => f.Name == "Fleet").Id), stranger, DateTimeOffset.UtcNow);
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.Refresh), "Refresh");
        await Ui.Expect(() => Line(tool, "Misplaced") is not null, "Refresh did not find what is new");
        tool.Selected = Line(tool, "Misplaced");
        await Ui.Expect(() => pane.Title == "Misplaced" && pane.MayMove, "an admin cannot move somebody else's article");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.MoveToFolder), "Move to Folder");
        if (await Ui.Expect(() => Ui.Windows.OfType<PickFolderDialog>().Any(), "nothing asked where to"))
        {
            var dialog = Ui.Windows.OfType<PickFolderDialog>().First();
            var box = Ui.Named<ComboBox>(dialog, "Folders")!;
            await Ui.Settle();
            Check.Equal("Fleet", (box.SelectedItem as FolderChoice)?.Name, "the folder it is in");
            box.SelectedItem = box.Items.OfType<FolderChoice>().First(f => f.Name == "Fleet / Leadership");
            Ui.Shot(dialog, "scenario-articles-move");
            await Ui.Click(Ui.Named<Button>(dialog, "MoveButton"), "Move");
            await Ui.Expect(() => Line(tool, "Leadership")?.Children.Any(n => n.Name == "Misplaced") == true, $"it was not moved ('{pane.Status}')");
        }

        // A search opens what holds a match, and clearing it puts back what was open.
        if (Line(tool, "EVE Console") is not { } first) return;
        tool.Selected = first;
        tool.Pane.Clear();
        first.IsExpanded = false;
        tool.Search = "mistake";
        await Ui.Expect(() => Lines(tool.Roots).Count(n => !n.IsPlace) == 1 && Line(tool, "Leadership")?.IsExpanded == true && Line(tool, "Ships") is null, "a search by tag did not narrow the tree");
        Ui.Shot(window, "scenario-articles-search");
        tool.Search = "";
        await Ui.Expect(() => Line(tool, "Ships") is not null && Line(tool, "EVE Console") is { IsExpanded: false }, "clearing the search did not bring the tree back as it was");
        foreach (var line in Lines(tool.Roots)) line.IsExpanded = true;
        await Ui.Settle();
        Ui.Shot(window, "scenario-articles");

        // A link from elsewhere names the server as well as the document.
        if ((await servers.AllAsync()).LastOrDefault() is not { } there) return;
        EntityNavigator.Instance.OpenDocument?.Invoke(OnlineServers.Reference(there.Server, own.Documents[0].Id));
        var (_, _, communityObj) = await Ui.OpenTool("community");
        if (communityObj is CommunityViewModel community)
        {
            await Ui.Expect(() => community.Pane.Title == "Forming Up" && community.Server?.Value == there, $"a link to an article on another server did not open it ('{community.Pane.Status}')");
            Ui.Shot(window, "scenario-articles-community");
        }
        Ui.CloseTool("community");
    }

    private static async Task MakeFolder(Control view, string name, string add, string? shot = null)
    {
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.NewFolder), "New Folder");
        if (!await Ui.Expect(() => Ui.Windows.OfType<FolderDialog>().Any(), "New Folder asked nothing")) return;
        var dialog = Ui.Windows.OfType<FolderDialog>().First();
        var folder = (FolderEditViewModel)dialog.DataContext!;
        Check.That(Ui.Named<Button>(dialog, "SaveButton") is { IsEffectivelyEnabled: false }, "a folder with no name can be saved");
        await Ui.Type(Ui.Named<TextBox>(dialog, "NameBox")!, name);
        folder.Add = folder.Adds.First(a => a.Value == FolderAdd.Groups);
        Check.That(!folder.CanSave, "a folder for groups can be saved with none chosen");
        folder.Add = folder.Adds.First(a => a.Value == add);
        await Ui.Settle();
        if (shot is not null) Ui.Shot(dialog, shot);
        await Ui.Click(Ui.Named<Button>(dialog, "SaveButton"), "Save");
        await Ui.Expect(() => !Ui.Windows.OfType<FolderDialog>().Any(), "the folder's window did not close");
    }

    private static async Task GroupsByName(FakeOnline own)
    {
        var (_, view, vmObj) = await Ui.OpenTool("articles");
        if (view is null || vmObj is not ArticlesViewModel tool) return;
        tool.Selected = Line(tool, "Harness Corporation");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.Groups), "Groups");
        if (!await Ui.Expect(() => Ui.Windows.OfType<GroupsWindow>().Any(), "Groups opened nothing")) return;
        var window = Ui.Windows.OfType<GroupsWindow>().First();
        var vm = (GroupsViewModel)window.DataContext!;
        await Ui.Expect(() => vm.Groups.Select(g => g.Name).Order().SequenceEqual(new[] { CommunityText.GroupAdmins, CommunityText.GroupMembers }.Order()), $"the two groups that are always there are not listed ('{vm.Status}')");
        Check.That(vm.Selected is not null && !Ui.ButtonWithText(window, CommunityText.DeleteGroup)!.IsEffectivelyEnabled, "a group that is always there can be deleted");

        await Ui.Type(Ui.Named<TextBox>(window, "NewGroupBox")!, "Leaders");
        await Ui.Click(Ui.Named<Button>(window, "NewGroupButton"), "Add a group");
        await Ui.Expect(() => vm.Selected?.Name == "Leaders" && own.Groups.Count == 3, $"the group was not made ('{vm.Status}')");

        var corporation = FakeWorld.Names.First(n => n.Category == "corporation");
        vm.Kind = GroupsViewModel.Kinds.First(k => k.Value == GroupMemberKind.Corporation);
        var box = Ui.Named<TextBox>(window, "MemberBox")!;
        await Ui.Type(box, "No Such Corporation");
        await Ui.Click(Ui.Named<Button>(window, "AddMemberButton"), "Add a member");
        await Ui.Expect(() => vm.Status == string.Format(CommunityText.MemberNotFound, "No Such Corporation") && vm.Members.Count == 0, $"a name nobody has said '{vm.Status}'");
        await Ui.Type(box, corporation.Name);
        await Ui.Click(Ui.Named<Button>(window, "AddMemberButton"), "Add a member");
        await Ui.Expect(() => vm.Members is [{ } m] && m.Name == corporation.Name && vm.Status == "" && own.Groups[2].Members.SequenceEqual([new GroupMember(GroupMemberKind.Corporation, corporation.Id)]), $"the corporation was not added ('{vm.Status}')");
        Ui.Shot(window, "scenario-articles-groups");
        await Ui.Click(Ui.ButtonWithText(window, CommunityText.Remove), "Remove");
        await Ui.Expect(() => vm.Members.Count == 0 && own.Groups[2].Members.Count == 0, "the member was not removed");
        await Ui.Click(Ui.ButtonWithText(window, CommunityText.DeleteGroup), "Delete Group");
        await Answer<ConfirmDialog>(d => Ui.Named<Button>(d, "YesButton"), "deleting a group");
        await Ui.Expect(() => own.Groups.Count == 2 && vm.Groups.Count == 2, "the group was not deleted");
        await Ui.Click(Ui.ButtonWithText(window, CommunityText.Done), "Done");
        await Ui.Expect(() => !Ui.Windows.OfType<GroupsWindow>().Any(), "the groups did not close");
    }

    private static async Task CommentOnOneServer(FakeOnline fake, FakeOnline own)
    {
        var item = new OnlineSubject(OnlineSubject.Type, CommunityItem);
        EntityNavigator.Instance.Item(CommunityItem);
        var (window, view, vmObj) = await Ui.OpenTool("items");
        if (view is null || window is null || vmObj is not ItemBrowserViewModel vm) return;
        if (!await Ui.Expect(() => vm.SelectedItem?.TypeId == CommunityItem && vm.Community.Servers.Count == 2, "the item does not offer both servers")) return;
        var panel = vm.Community;
        await Ui.SelectTab(view, panel.Title);
        await Ui.Expect(() => Ui.Named<TextBox>(view, "DraftBox") is { IsEffectivelyVisible: true } && panel.HasServers, "the tab did not open");
        await Ui.Type(Ui.Named<TextBox>(view, "DraftBox")!, "For the public one");
        await Ui.Click(Ui.All<Button>(view).FirstOrDefault(b => b.IsEffectivelyVisible && ReferenceEquals(b.DataContext, panel.Servers[1])), "my own server");

        // ⚠️ What is typed stays with the server it was typed for: what is meant for a corporation never lands in the public box.
        await Ui.Expect(() => panel.Servers[1].IsChosen && panel.Draft == "" && panel.ReadersNote.Contains(OwnHost, StringComparison.Ordinal), $"the other server's box holds '{panel.Draft}', with '{panel.ReadersNote}'");
        await Ui.Type(Ui.Named<TextBox>(view, "DraftBox")!, "For us alone");
        Ui.Shot(window, "scenario-articles-item");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.PostComment), "Post");
        await Ui.Expect(() => panel.Comments.Count == 1 && own.Comments.Single() is { Body: "For us alone" } c && c.Subject == item && fake.Comments.Count == 0, $"the comment went to the wrong server ('{panel.Status}')");
        await Ui.Click(Ui.All<Button>(view).FirstOrDefault(b => b.IsEffectivelyVisible && ReferenceEquals(b.DataContext, panel.Servers[0])), "eveconsole.com");
        await Ui.Expect(() => panel.Servers[0].IsChosen && panel.Comments.Count == 0 && panel.Draft == "For the public one", $"the public one's box holds '{panel.Draft}'");
        Ui.CloseTool("items");
    }
}
