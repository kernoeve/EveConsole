using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;

// The search box: by its shortcut and by its button, with the keyboard alone and with the mouse, and its shortcut changed in Settings.
static partial class Use
{
    private static async Task PressAsync(TopLevel at, Key key, PhysicalKey physical, RawInputModifiers held = RawInputModifiers.None)
    {
        at.KeyPress(key, held, physical, null);
        if (Ui.Windows.Contains(at)) at.KeyRelease(key, held, physical, null);
        await Ui.Settle(60);
    }

    private static SearchWindow? SearchBox => Ui.Windows.OfType<SearchWindow>().FirstOrDefault();

    /// <summary>The search window, empty, with the shortcut pressed in the main window.</summary>
    private static async Task<(SearchWindow Window, TextBox Box, GlobalSearchViewModel Vm)?> OpenSearchAsync()
    {
        Ui.Main.Activate();
        await PressAsync(Ui.Main, Key.K, PhysicalKey.K, RawInputModifiers.Control);
        if (!await Ui.Expect(() => SearchBox is not null, "the shortcut opened no search box")) return null;
        await Ui.Settle();
        var window = SearchBox!;
        return (window, Ui.Named<TextBox>(window, "Box")!, (GlobalSearchViewModel)window.DataContext!);
    }

    public static async Task SearchAsync()
    {
        Check.Where = "search";
        var before = (Check.Count, Bad: Check.Failures.Count);
        var clock  = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await AppLog.MarkAsync();
            await SearchStepsAsync();
            await AppLog.ExpectNoneAsync("searching");
        }
        catch (Exception ex) { Check.Fail($"threw: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"); }
        await CloseExtraWindowsAsync();
        Console.WriteLine($"  {"search",-22} {Check.Count - before.Count,3} checks  {(Check.Failures.Count == before.Bad ? "ok" : $"{Check.Failures.Count - before.Bad} failure(s)"),-14} {clock.Elapsed.TotalSeconds,5:0.0} s");
    }

    private static async Task SearchStepsAsync()
    {
        UiState.Set(UiState.SearchRecent, null);

        // ── With the keyboard ──
        if (await OpenSearchAsync() is not { } s) return;
        Check.That(s.Box.IsFocused, "the box doesn't have the focus as it opens");
        Check.Equal(ShellText.SearchKeepTyping, s.Vm.Note, "what it says with nothing typed or opened before");
        await PressAsync(s.Window, Key.Escape, PhysicalKey.Escape);
        await Ui.Expect(() => SearchBox is null, "Esc didn't close it");

        s = (await OpenSearchAsync())!.Value;
        await Ui.Type(s.Box, "component");
        await Ui.Expect(() => s.Vm.Rows.Count == 2 && s.Vm.Note.Length == 0, $"'component' found {string.Join(", ", s.Vm.Rows.Select(r => r.Name))}; it says '{s.Vm.Note}'");
        Check.Equal("Test Component", s.Vm.Selected?.Name, "the line selected to begin with");
        Check.Equal(ShellText.SearchKindItems, s.Vm.Rows[0].Heading, "the heading over the items");
        await PressAsync(s.Window, Key.Down, PhysicalKey.ArrowDown);
        Check.Equal("Test Component Blueprint", s.Vm.Selected?.Name, "after the down arrow");
        await PressAsync(s.Window, Key.Down, PhysicalKey.ArrowDown);
        Check.Equal("Test Component", s.Vm.Selected?.Name, "past the end");
        Ui.Shot(s.Window, "use-search-items");
        await PressAsync(s.Window, Key.Enter, PhysicalKey.Enter);
        await Ui.Expect(() => SearchBox is null && Ui.Vm.ItemBrowserVm.SelectedItem?.TypeId == FakeWorld.Part, "Enter didn't open the item and close the box", 30);

        // Enter straight after typing: it opens the first result once it is there.
        s = (await OpenSearchAsync())!.Value;
        Check.Equal((ShellText.SearchRecent, "Test Component"), (s.Vm.Rows.FirstOrDefault()?.Heading, s.Vm.Rows.FirstOrDefault()?.Name), "what was opened last, before typing");
        await Ui.Type(s.Box, "sys-bravo", pressEnter: true);
        await Ui.Expect(() => Ui.Vm.MapVm.SelectedTab is SystemTabViewModel { Page.Name: "Sys-Bravo" }, "typing and Enter in one go didn't open the system", 30);

        // A pilot only EVE knows comes last, and what is selected stays put.
        s = (await OpenSearchAsync())!.Value;
        await Ui.Type(s.Box, "alpha");
        await Ui.Expect(() => s.Vm.Rows.Count > 3 && s.Vm.Note.Length == 0, $"'alpha' found too little; it says '{s.Vm.Note}'");
        Check.That(s.Vm.Rows.Any(r => r.Found is { Kind: FoundKind.MyCharacter, Id: FakeWorld.AlphaId }), "the user's own character isn't found");
        Ui.Shot(s.Window, "use-search-alpha");
        await Ui.Type(s.Box, "agent tester");
        await Ui.Expect(() => s.Vm.Rows.Any(r => r.Found is { Kind: FoundKind.Pilot, Id: FakeWorld.AgentId }), $"a pilot only EVE knows isn't found; it says '{s.Vm.Note}'");
        await Ui.Type(s.Box, "zzzz");
        await Ui.Expect(() => s.Vm.Rows.Count == 0 && s.Vm.Note == ShellText.SearchNothing, $"nothing found, and it says '{s.Vm.Note}'");

        // A tool and a settings page.
        await Ui.Type(s.Box, ShellText.NavErrorLog, pressEnter: true);
        await Ui.Expect(() => SearchBox is null && Ui.Vm.SelectedTab?.Id == "error_log", "the tool didn't open");

        // ── With the mouse ──
        await Ui.Click(Ui.Named<Button>(Ui.Main, "SearchButton"), "the box in the title bar");
        if (!await Ui.Expect(() => SearchBox is not null, "the box in the title bar opened nothing")) return;
        s = (SearchBox!, Ui.Named<TextBox>(SearchBox!, "Box")!, (GlobalSearchViewModel)SearchBox!.DataContext!);
        await Ui.Type(s.Box, "sys-alpha");
        await Ui.Expect(() => s.Vm.Rows.Any(r => r.Found.Kind == FoundKind.Structure || r.Found.Kind == FoundKind.Station) && s.Vm.Note.Length == 0, "the system's station isn't found");
        await PressAsync(s.Window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        await Ui.Expect(() => Ui.OpenMenuItem(IntelText.MenuShowOnMap) is not null, "Ctrl+Enter shows no menu with the map");
        Check.That(Ui.OpenMenuItem(ShellText.SearchCopyName) is not null, "the menu can't copy the name");
        Check.That(SearchBox is not null, "the search box closed under its menu");
        Ui.Shot(s.Window, "use-search-menu");
        await Ui.Click(Ui.OpenMenuItem(IntelText.MenuShowOnMap), "Show on map");
        await Ui.Expect(() => SearchBox is null && Ui.Vm.MapVm.SelectedTab is UniverseTabViewModel, "Show on map didn't show the map");

        s = (await OpenSearchAsync())!.Value;
        Check.That(s.Vm.Rows.Count >= 3, "what was opened before isn't listed");
        await Ui.PointerClick(Ui.All<Border>(s.Window).FirstOrDefault(b => b.Classes.Contains("found") && b.DataContext is FoundRow { Name: "Sys-Bravo" }), "a line clicked");
        await Ui.Expect(() => SearchBox is null && Ui.Vm.MapVm.SelectedTab is SystemTabViewModel { Page.Name: "Sys-Bravo" }, "a click didn't open the line", 30);
        s = (await OpenSearchAsync())!.Value;
        await Ui.Click(Ui.Named<Button>(s.Window, "ClearRecentButton"), "Clear list");
        Check.Equal(0, s.Vm.Rows.Count, "lines left after clearing the list");
        await PressAsync(s.Window, Key.Escape, PhysicalKey.Escape);

        // ── Its keys, in Settings, which the box itself finds ──
        s = (await OpenSearchAsync())!.Value;
        await Ui.Type(s.Box, SettingsText.TabOther);
        await Ui.Expect(() => s.Vm.Rows.Any(r => r.Found.Kind == FoundKind.SettingsPage && r.Name == SettingsText.TabOther), "the settings page isn't found");
        s.Vm.Open(s.Vm.Rows.First(r => r.Found.Kind == FoundKind.SettingsPage && r.Name == SettingsText.TabOther));
        if (!await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(), "Settings didn't open", 30)) return;
        var settings = Ui.Windows.OfType<SettingsWindow>().First();
        await Ui.Settle(300);
        var tabs = Ui.Find<TabControl>(settings);
        Check.Equal(string.Join('|', tabs!.Items.OfType<TabItem>().Select(t => t.Header as string)), string.Join('|', MainWindowViewModel.SettingsPages), "the settings pages it searches");
        if (Ui.Named<TextBox>(settings, "SearchShortcutBox") is not { } keys) { Check.Fail("no box for the shortcut"); return; }
        try
        {
            keys.Focus();
            await PressAsync(settings, Key.J, PhysicalKey.J);
            Check.Equal(SettingsText.ShortcutNeedsModifier, Ui.Vm.OtherSettingsVm.ShortcutError, "a letter alone");
            await PressAsync(settings, Key.C, PhysicalKey.C, RawInputModifiers.Control);
            Check.That(Ui.Vm.OtherSettingsVm.ShortcutError?.Contains("Ctrl+C", StringComparison.Ordinal) == true, $"Ctrl+C was taken, or not named: '{Ui.Vm.OtherSettingsVm.ShortcutError}'");
            await PressAsync(settings, Key.J, PhysicalKey.J, RawInputModifiers.Control);
            Check.Equal(("Ctrl+J", null), (keys.Text, Ui.Vm.OtherSettingsVm.ShortcutError), "Ctrl+J");
            Ui.Shot(settings, "use-search-shortcut");
            settings.Close();
            await Ui.Settle();
            await PressAsync(Ui.Main, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            Check.That(SearchBox is null, "the old keys still open it");
            await PressAsync(Ui.Main, Key.J, PhysicalKey.J, RawInputModifiers.Control);
            await Ui.Expect(() => SearchBox is not null, "the new keys don't open it");
            SearchBox?.Close();
            Ui.Vm.OtherSettingsVm.ShortcutOffCommand.Execute().Subscribe();
            await PressAsync(Ui.Main, Key.J, PhysicalKey.J, RawInputModifiers.Control);
            Check.Equal((true, "", ShellText.SearchTipNoKey), (SearchBox is null, Ui.Vm.SearchKeys, Ui.Vm.SearchTip), "with the shortcut off");
        }
        finally { Ui.Vm.OtherSettingsVm.ShortcutDefaultCommand.Execute().Subscribe(); }
        Check.Equal("Ctrl+K", Ui.Vm.SearchKeys, "back to the usual keys");
        await Ui.Settle();
        Ui.Shot(Ui.Main, "use-search-title-bar");
        Check.Equal(null, UiState.Get(UiState.SearchShortcut), "nothing kept for the usual keys");
    }
}
