using Avalonia.Controls;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.Extensions.DependencyInjection;

// ── The community ────────────────────────────────────────────────────────────
// Guards comments and shared documents end to end, against a made-up copy of the online services:
// nothing asked for while signed out, a comment posted, changed, reported and taken down on an item's
// tab, an article written from there and published, a stranger's article shown as text with no picture
// loaded and its links asking first, and a fit and a layout shared from their tools and taken again.
static partial class Scenarios
{
    private const int CommunityItem = 990_201, CommunityShip = 990_202;

    private static async Task Community()
    {
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.SdeGroups.Add(new SdeGroup { GroupId = 990_221, CategoryId = 6, Name = "Harness Community Hulls", Published = true });
            db.SdeTypes.AddRange(
                new SdeType { TypeId = CommunityItem, GroupId = 990_221, Name = "Harness Talking Point", Published = true, PortionSize = 1 },
                new SdeType { TypeId = CommunityShip, GroupId = 990_221, Name = "Harness Cruiser", Published = true, PortionSize = 1 });
            if (!db.SdeDogmaEffectModifiers.Any())
            {
                db.SdeDogmaEffects.Add(new SdeDogmaEffect { EffectId = 990_201, Name = "harnessCommunityEffect", EffectCategory = 0 });
                db.SdeDogmaEffectModifiers.Add(new SdeDogmaEffectModifier
                {
                    EffectId = 990_201, Ordinal = 0, Func = "ItemModifier", Domain = "shipID", Operation = 0, ModifiedAttributeId = 990_001, ModifyingAttributeId = 990_002,
                });
            }
            await db.SaveChangesAsync();
        }

        var fake = new FakeOnline();
        fake.Install(OnData.Web);
        var item  = new OnlineSubject(OnlineSubject.Type, CommunityItem);
        var other = new OnlineCharacter(95_000_002, "Harness Stranger");
        var prefs = Ui.Services.GetRequiredService<AppPreferencesService>();

        // Signed out: said so, and nothing asked.
        var (window, view, vmObj) = await Ui.OpenTool("community");
        if (view is null || window is null || vmObj is not CommunityViewModel tool) return;
        await Ui.Expect(() => tool.IsSignedOut && Ui.VisibleText(view).Contains(CommunityText.OfferYes), "the Community tool does not say it needs a sign-in");
        Ui.Shot(window, "scenario-community-signed-out");
        Check.That(!OnData.Web.Seen.Any(s => s.Host == FakeOnline.Host), "something was asked of the online services while signed out");
        Ui.CloseTool("community");

        await fake.SignInAsync(prefs);
        try
        {
            var theirs = fake.AddComment(item, other, "Worth it. See https://example.invalid/fit?a=1&b=2 for why.\nSecond line.", DateTimeOffset.UtcNow.AddDays(-2));
            var guide  = fake.AddDocument(new NewDocument(OnlineDocumentType.Article, "Harness Guide",
                "# Heading\n\nSome **bold** words, a [link](https://example.invalid/page) and a picture ![seen](https://example.invalid/track.png).\n\n- one\n- two\n\n| A | B |\n|---|---|\n| 1 | 2 |\n",
                ["guide", "harness"], [item]), other, DateTimeOffset.UtcNow.AddDays(-1));

            await CommentsOnAnItem(fake, theirs);
            await ArticlesInTheTool(fake, guide);
            await FitSharedAndTaken(fake);
            await LayoutSharedAndTaken(fake);
        }
        finally
        {
            await Ui.Services.GetRequiredService<OnlineServices>().SignOutAsync();
        }
    }

    private static async Task Answer<TDialog>(Func<TDialog, Button?> button, string what) where TDialog : Window
    {
        if (!await Ui.Expect(() => Ui.Windows.OfType<TDialog>().Any(), $"{what}: nothing was asked")) return;
        var dialog = Ui.Windows.OfType<TDialog>().First();
        await Ui.Settle();
        Ui.Shot(dialog, $"scenario-community-ask-{typeof(TDialog).Name}");
        await Ui.Click(button(dialog), what);
        await Ui.Expect(() => !Ui.Windows.OfType<TDialog>().Any(), $"{what}: the question did not close");
    }

    private static async Task CommentsOnAnItem(FakeOnline fake, OnlineComment theirs)
    {
        EntityNavigator.Instance.Item(CommunityItem);
        var (window, view, vmObj) = await Ui.OpenTool("items");
        if (view is null || window is null || vmObj is not ItemBrowserViewModel vm) return;
        await Ui.Expect(() => vm.SelectedItem?.TypeId == CommunityItem, "the item did not open");
        var title = string.Format(CommunityText.TabCommunityCount, 2);
        await Ui.Expect(() => vm.Community.Title == title, $"the item's tab says '{vm.Community.Title}', not '{title}'");
        Check.That(!OnData.Web.Seen.Any(s => s.Route == "v1/comments"), "the comments were read before their tab was opened");

        await Ui.SelectTab(view, title);
        var panel = vm.Community;
        await Ui.Expect(() => panel.Comments.Count == 1 && panel.Documents.Count == 1, $"the tab holds {panel.Comments.Count} comment(s) and {panel.Documents.Count} document(s), not one of each");
        await Ui.Expect(() => Ui.VisibleText(view).Contains("Harness Stranger") && Ui.All<SelectableTextBlock>(view).Any(t => t.IsEffectivelyVisible && t.Inlines?.Text?.Contains("Second line.") == true), "the comment is not on screen");

        var box = Ui.Named<TextBox>(view, "DraftBox");
        if (!Check.That(box is not null, "no box to write a comment in")) return;
        Check.That(!panel.CanPost, "an empty comment can be posted");
        await Ui.Type(box!, "My first comment");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.PostComment), "Post");
        await Ui.Expect(() => panel.Comments.Count == 2 && panel.Comments[0].IsMine && panel.Draft == "", $"the comment was not posted (status '{panel.Status}')");
        Check.Equal(string.Format(CommunityText.TabCommunityCount, 3), panel.Title, "the tab's count after posting");
        Ui.Shot(window, "scenario-community-item");

        var mine = panel.Comments[0];
        mine.EditCommand.Execute().Subscribe();
        await Ui.Settle();
        mine.EditText = "My comment, changed";
        await Ui.Click(Ui.All<Button>(view).FirstOrDefault(b => b.IsEffectivelyVisible && b.Content as string == CommunityText.SaveChanges), "Save");
        await Ui.Expect(() => !mine.IsEditing && fake.Comments.Any(c => c.Body == "My comment, changed"), "the comment was not changed");

        await Ui.Click(Ui.All<Button>(view).FirstOrDefault(b => b.IsEffectivelyVisible && b.Content as string == CommunityText.Report), "Report");
        await Answer<ReportDialog>(d => Ui.ButtonWithText(d, CommunityText.SendReport), "sending a report");
        await Ui.Expect(() => fake.Reports.Count == 1 && fake.Reports[0].Id == theirs.Id && panel.Status == CommunityText.ReportSent, "the report was not sent");

        await Ui.Click(Ui.All<Button>(view).FirstOrDefault(b => b.IsEffectivelyVisible && b.Content as string == CommunityText.Delete), "Delete");
        await Answer<ConfirmDialog>(d => Ui.Named<Button>(d, "YesButton"), "deleting a comment");
        await Ui.Expect(() => panel.Comments.Count == 1 && !panel.Comments[0].IsMine, "the comment was not taken down");

        // What was typed for one item is there again on coming back to it.
        await Ui.Type(box!, "Half a thought");
        EntityNavigator.Instance.Item(CommunityShip);
        await Ui.Expect(() => vm.SelectedItem?.TypeId == CommunityShip && panel.Comments.Count == 0 && panel.Draft == "", "another item shows this one's comments or draft");
        EntityNavigator.Instance.Item(CommunityItem);
        await Ui.Expect(() => panel.Comments.Count == 1 && panel.Draft == "Half a thought", "the draft was lost on moving to another item and back");

        // An article about it, begun here and finished in the tool.
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.WriteArticle), "Write an Article");
    }

    private static async Task ArticlesInTheTool(FakeOnline fake, OnlineDocument guide)
    {
        var (window, view, vmObj) = await Ui.OpenTool("community");
        if (view is null || window is null || vmObj is not CommunityViewModel tool) return;
        await Ui.Expect(() => tool.IsEditing && tool.EditSubjects.Any(s => s.Name == "Harness Talking Point"), "writing about the item did not start in the Community tool");
        Check.That(!tool.CanPublish, "an article with nothing in it can be published");
        tool.EditTitle = "My Harness Article";
        tool.EditTags  = "one, two";
        tool.EditBody  = "# Mine\n\nHello.";
        await Ui.Settle();
        Ui.Shot(window, "scenario-community-write");
        tool.IsPreview = true;
        await Ui.Settle();
        Ui.Shot(window, "scenario-community-preview");
        Check.Equal(1, fake.Documents.Count, "documents shared before Publish was pressed");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.Publish), "Publish");
        await Ui.Expect(() => tool.IsReading && tool.IsMine && tool.Documents.Count == 2, $"the article was not published ('{tool.EditStatus}')");
        Check.That(fake.Documents[^1] is { Title: "My Harness Article", Tags: ["one", "two"], Subjects: [{ Id: CommunityItem }] }, "the article went out without its tags or its subject");

        // Somebody else's: text, a link, and no picture from anywhere.
        var list = Ui.Find<ListBox>(view, l => ReferenceEquals(l.ItemsSource, tool.Documents));
        if (!Check.That(list is not null, "no list of documents")) return;
        await Ui.Select(list!, tool.Documents.First(d => d.Document.Id == guide.Id));
        await Ui.Expect(() => tool.Title == "Harness Guide" && tool.Subjects.Count == 1 && tool.IsNotMine, "the guide did not open");
        await Ui.Expect(() => Ui.VisibleText(view).Contains("Heading"), "the guide's text is not on screen");
        Ui.Shot(window, "scenario-community-read");
        var article = Ui.Find<MarkdownView>(view, m => m.IsEffectivelyVisible);
        Check.That(article is not null && !Ui.All<Image>(article).Any(), "an article shows a picture");
        Check.That(!OnData.Web.Unmatched.Keys.Any(k => k.Contains("example.invalid", StringComparison.Ordinal)), "an article asked another site for something");

        // Changed from an older version than the service has: refused, and what was written is kept.
        await Ui.Select(list!, tool.Documents.First(d => d.Document.Mine));
        await Ui.Expect(() => tool.IsMine && tool.Title == "My Harness Article", "my article did not open");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.Edit), "Edit");
        await Ui.Expect(() => tool.IsEditing && tool.EditBody.StartsWith("# Mine", StringComparison.Ordinal), "my article did not open for changing");
        tool.EditBody = "# Mine\n\nHello again.";
        fake.Refuse = (409, "changed");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.SaveChanges), "Save");
        await Ui.Expect(() => tool.EditStatus == CommunityText.ErrChanged && tool.IsEditing && tool.EditBody.EndsWith("again.", StringComparison.Ordinal), "a refused change was lost, or not explained");
        fake.Refuse = null;
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.SaveChanges), "Save again");
        await Ui.Expect(() => !tool.IsEditing && tool.Article.EndsWith("again.", StringComparison.Ordinal), "the change was not saved");

        // Leaving something written asks first.
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.WriteArticle), "Write an Article");
        await Ui.Expect(() => tool.IsEditing, "a new article did not start");
        tool.EditBody = "Not kept";
        await Ui.Click(Ui.All<Button>(view).FirstOrDefault(b => ReferenceEquals(b.Command, tool.CancelCommand)), "Cancel");
        await Answer<ConfirmDialog>(d => Ui.Named<Button>(d, "YesButton"), "discarding an article");
        await Ui.Expect(() => !tool.IsEditing, "a discarded article is still open");

        // Filters.
        tool.Kind = CommunityViewModel.Kinds.First(k => k.Value == OnlineDocumentType.Fit);
        await Ui.Expect(() => tool.Documents.Count == 0 && tool.Status == CommunityText.NoDocuments, "filtering by fits still lists articles");
        tool.Kind = CommunityViewModel.Kinds[0];
        tool.MineOnly = true;
        await Ui.Expect(() => tool.Documents.Count == 1 && tool.Documents[0].Document.Mine, "Mine Only lists other people's");
        tool.MineOnly = false;
        tool.Search = "guide";
        await Ui.Expect(() => tool.Documents.Count == 1 && tool.Documents[0].Title == "Harness Guide", "searching the titles did not find the guide");
        tool.Search = "";
        await Ui.Expect(() => tool.Documents.Count == 2, "clearing the search did not bring everything back");
        Check.Equal("Heading Some bold words, a link and a picture seen. one two", tool.Documents.First(d => d.Title == "Harness Guide").Excerpt[..59], "the start of an article, without its marks");
    }

    private static async Task FitSharedAndTaken(FakeOnline fake)
    {
        var (_, view, vmObj) = await Ui.OpenTool("fitting");
        if (view is null || vmObj is not FittingViewModel fitting) return;
        await Ui.Wait(fitting.ReloadGameDataAsync(), "reloading the game data");
        var before = fitting.LeftPane.Tabs.Count;
        EntityNavigator.Instance.Fit("[Harness Cruiser, Shared Harness Fit]\n");
        await Ui.Expect(() => fitting.LeftPane.Tabs.Count == before + 1 && fitting.SelectedTab is { ShipName: "Harness Cruiser", TabTitle: "Shared Harness Fit" }, $"a fit from another tool did not open (status '{fitting.Status}')");
        await Ui.Click(Ui.All<Button>(view).FirstOrDefault(b => b.IsEffectivelyVisible && b.Content as string == CommunityText.Share), "Share, in Fitting");

        var (window, community, toolObj) = await Ui.OpenTool("community");
        if (community is null || window is null || toolObj is not CommunityViewModel tool) return;
        await Ui.Expect(() => tool.IsEditing && tool.IsSharingFit && tool.EditTitle == "Shared Harness Fit", "the fit did not arrive in the Community tool");
        Ui.Shot(window, "scenario-community-share-fit");
        await Ui.Click(Ui.ButtonWithText(community, CommunityText.Publish), "Publish");
        await Ui.Expect(() => tool.IsReading && tool.HasFitText, $"the fit was not published ('{tool.EditStatus}')");
        Check.That(fake.Documents[^1] is { Type: OnlineDocumentType.Fit, Subjects: [{ Id: CommunityShip }] } d && d.Body.StartsWith("[Harness Cruiser, Shared Harness Fit]", StringComparison.Ordinal),
                   "the fit went out without its hull");
        Ui.Shot(window, "scenario-community-fit");

        await Ui.Click(Ui.ButtonWithText(community, CommunityText.OpenInFitting), "Open in Fitting");
        await Ui.Expect(() => fitting.LeftPane.Tabs.Count == before + 2, "the shared fit did not open in Fitting");
    }

    private static async Task LayoutSharedAndTaken(FakeOnline fake)
    {
        if (!EveConsole.Services.ClientLayouts.ClientLayoutService.IsSupported) return;
        var shared = await SharedLayout.WriteAsync("Harness Shared Layout", EveConsole.Services.ClientLayouts.ClientLayoutEditing.BlankRoot());
        EntityNavigator.Instance.Share(new NewDocument(OnlineDocumentType.Layout, "Harness Shared Layout", shared, [], []));
        var (window, view, toolObj) = await Ui.OpenTool("community");
        if (view is null || window is null || toolObj is not CommunityViewModel tool) return;
        await Ui.Expect(() => tool.IsEditing && !tool.IsEditingArticle && !tool.IsSharingFit, "the layout did not arrive in the Community tool");
        Ui.Shot(window, "scenario-community-share-layout");
        await Ui.Click(Ui.ButtonWithText(view, CommunityText.Publish), "Publish");
        await Ui.Expect(() => tool.IsReading && tool.IsLayout && fake.Documents[^1].Type == OnlineDocumentType.Layout, $"the layout was not published ('{tool.EditStatus}')");
        Ui.Shot(window, "scenario-community-layout");

        await Ui.Click(Ui.ButtonWithText(view, CommunityText.AddLayout), "Add to My Layouts");
        var (layoutsWindow, _, layoutsObj) = await Ui.OpenTool("client_layouts");
        if (layoutsObj is not ClientLayoutsViewModel layouts) return;
        await Ui.Expect(() => layouts.SelectedLayout?.Name == "Harness Shared Layout", $"the shared layout is not among my own (selected '{layouts.SelectedLayout?.Name}')");
        if (layoutsWindow is not null) Ui.Shot(layoutsWindow, "scenario-community-layout-taken");
        Ui.CloseTool("client_layouts");
        Ui.CloseTool("community");
        Ui.CloseTool("fitting");
        Ui.CloseTool("items");
    }
}
