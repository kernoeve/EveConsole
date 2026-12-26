using Avalonia.Controls;
using EveConsole.Controls;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.ClientLayouts;
using EveConsole.ViewModels;
using EveConsole.Views;

// ─────────────────────────────────────────────────────────────────────────────
//  Scenario: the Web Page tool, with no engine started: what is typed as an address and what is not,
//  the page it opens with next time, several in one Tool Container, and a page from a layout asking
//  before its site is visited.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Scenarios
{
    private static async Task WebPageTool()
    {
        await TabsTidyAsync();
        WebPages.AvailableOverride = true;
        var vm = Ui.Vm;
        try
        {
            foreach (var (typed, page) in new (string, string?)[]
            {
                ("example.invalid/guide", "https://example.invalid/guide"), (" https://example.invalid/a?b=1 ", "https://example.invalid/a?b=1"),
                ("http://localhost:8080/", "http://localhost:8080/"), ("example", null), ("two words.invalid", null), ("", null),
                ("javascript:alert(1)", null), ("file:///c:/x.y", null), ("https://example.invalid@elsewhere.invalid/", null),
            })
                Check.Equal(page, WebPages.FromTyped(typed)?.AbsoluteUri, $"the address typed as '{typed}'");

            var (window, view, vmObj) = await Ui.OpenTool("web_page");
            if (window is null || view is null || vmObj is not WebPageViewModel tool) { Check.Fail("the Web Page tool did not open"); return; }
            Check.That(tool is { IsBlank: true, Asks: false }, "the tool does not open empty the first time");
            Ui.Shot(window, "scenario-webpage-blank");
            var web = Ui.Find<WebPageView>(view)!;
            var box = Ui.Find<TextBox>(web, b => b.Name == "AddressBox")!;
            await Ui.Type(box, "not an address", pressEnter: true);
            Check.That(tool.Page is null && Ui.Find<TextBlock>(web, t => t.Name == "NoteText") is { IsVisible: true }, "what is no address was not said to be none");
            Ui.Shot(window, "scenario-webpage-wrong");
            await Ui.Type(box, "example.invalid/guide", pressEnter: true);
            await Ui.Expect(() => tool.Page == "https://example.invalid/guide", "the page typed is not shown");
            Check.That(Ui.Find<TextBlock>(web, t => t.Name == "NoteText") is { IsVisible: false }, "the note about the address stays");
            Check.Equal("https://example.invalid/guide", Ui.Find<TextBlock>(web, t => t.Name == "AddressText")?.Text, "where the page is said to be");
            Ui.Shot(window, "scenario-webpage");

            var (was, opened) = (EntityNavigator.Instance.OpenUrl, "");
            EntityNavigator.Instance.OpenUrl = url => opened = url;
            await Ui.Click(Ui.ButtonWithText(web, CommunityText.OpenInBrowser), "Open in Browser");
            EntityNavigator.Instance.OpenUrl = was;
            Check.Equal("https://example.invalid/guide", opened, "what Open in Browser opens");

            // The next one begins where this one was.
            Check.That(vm.OpenCopy("web_page")?.ViewModel is WebPageViewModel { Page: "https://example.invalid/guide" } second && !ReferenceEquals(second, tool), "another Web Page does not open at the last address");
            await TabsTidyAsync();

            // In a container: several at once, called by their names, each the container's own.
            if (vm.ContainerToolChoices.All(i => i.ToolId != PanelControls.WebPageTool))
            {
                Check.Note("no browser engine here: the tool is not offered, so its containers are not checked");
                return;
            }
            ContainerTool Page(string? address, string? name) => new() { ToolId = PanelControls.WebPageTool, Address = address, Name = name };
            var options = new ControlOptions { ContainerTabs = true, ContainerTools = [Page("https://example.invalid/map", "The Map"), Page("https://www.unseen.invalid/", null), Page("https://example.invalid/map", "Twice")] };
            var ws = vm.ClaimContainer("HARNESS-MONITOR", "harness-pages", options);
            await Ui.Settle();
            Check.Equal("The Map, unseen.invalid", string.Join(", ", ws.OpenTabs.Select(t => t.Title)), "the pages in the container");
            var pages = ws.OpenTabs.Select(t => (WebPageViewModel)t.ViewModel).ToList();
            Check.That(pages is [{ Page: "https://example.invalid/map" }, { Page: null, Asks: true }], "a site not visited before was not asked about, or one that was is");
            vm.DetachTab(ws.OpenTabs.Last());
            await Ui.Settle();
            var asking = Ui.Windows.Select(w => Ui.Find<WebPageToolView>(w, v => ReferenceEquals(v.DataContext, pages[1]))).FirstOrDefault(v => v is not null);
            if (asking is null) Check.Fail("the page taken out of its container is not on screen");
            else
            {
                Ui.Shot(TopLevel.GetTopLevel(asking) as Window ?? window, "scenario-webpage-asks");
                await Ui.Click(Ui.ButtonWithText(asking, CommunityText.ShowPage), "Show the Page");
                Check.That(pages[1] is { Page: "https://www.unseen.invalid/", Asks: false } && WebPages.IsAllowed(new Uri("https://www.unseen.invalid/")), "the page asked for is not shown");
            }
            Check.That(UiState.Get(UiState.PageLast) == "https://example.invalid/guide", "a page of a layout's became the one the tool opens with");

            // Set to show another page: the container is made again.
            options.ContainerTools[0].Address = "https://example.invalid/other";
            var remade = vm.ClaimContainer("HARNESS-MONITOR", "harness-pages", options);
            Check.That(remade != ws && remade.OpenTabs.First().ViewModel is WebPageViewModel { Page: "https://example.invalid/other" }, "the container keeps the page it was set to before");
        }
        finally
        {
            WebPages.AvailableOverride = null;
            UiState.Set(UiState.PageLast, null);
            UiState.Set(UiState.PageSites, null);
            foreach (var c in vm.Containers.ToList()) { vm.ReleaseContainer(c); vm.ReleaseContainer(c); }
            await Ui.Settle(300);
            await TabsTidyAsync();
        }
    }
}
