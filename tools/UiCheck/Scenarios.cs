using Microsoft.Extensions.DependencyInjection;
using EveConsole.Companion;
using System.Reactive.Threading.Tasks;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Views;

// ─────────────────────────────────────────────────────────────────────────────
//  Scenarios: screens used for real, on data made up for the purpose.
//
//  Each seeds what it needs through the app's own database factory once the app is up, then
//  drives the screen through its controls (buttons clicked, text typed, rows selected, headers
//  clicked) and checks what the view model holds and what the window draws. Every name and id
//  here is invented: ids in ranges the game does not use, names that say "Harness".
//
//  To add one: write an async method, give it a comment saying what behaviour it guards, and
//  list it in RunAsync. The helpers are in Harness.cs.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Scenarios
{
    public static async Task RunAsync()
    {
        Console.WriteLine();
        Console.WriteLine("scenarios");
        await Run("work posted to the screen", PostedWork);
        await Run("theme from the title bar", ThemeFromTitleBar);
        await Run("settings appearance", SettingsAppearance);
        await Run("theme editor", ThemeEditor);
        await Run("settings tabs", SettingsTabs);
        await Run("settings mcp", SettingsMcp);
        await Run("settings phone app", SettingsPhoneApp);
        await Run("settings voices", SettingsVoices);
        await Run("settings speech server", SettingsSpeechServer);
        await Run("chat pictures", ChatPicturesShown);
        await Run("agent asks", AgentAsks);
        await Run("alarms add", AlarmsAdd);
        await Run("alarm sent out", AlarmSentOut);
        await Run("stores add and rename", StoresAddAndRename);
        await Run("item browser search", ItemBrowserSearch);
        await Run("assets saved filters", AssetsSavedFilters);
        await Run("profit after fees", ProfitAfterFees);
        await Run("trade marks", TradeMarks);
        await Run("tables remember", TablesRemember);
        await Run("order contract search", OrderContractSearch);
        await Run("alert links", AlertLinks);
        await Run("scanned signatures", ScannedSignatures);
        await Run("corp activity income sort", CorpActivityIncomeSort);
        await Run("worklist task", WorklistTask);
        await Run("fitting new fit and EFT", FittingNewFitAndEft);
        await Run("tabs and windows", TabsAndWindows);
        await Run("tray icon", TrayIconShown);
        await Run("tabs kept", TabsKept);
        await Run("tool containers", ToolContainers);
        await Run("community", Community);
        await Run("articles", Articles);
        await Run("evechat", EveChat);
        await Run("web page", WebPageTool);
    }

    private static async Task Run(string name, Func<Task> body)
    {
        // UICHECK_SCENARIO=<name> runs that one alone, or a few with commas between, for working on them; CI never sets it.
        if (Environment.GetEnvironmentVariable("UICHECK_SCENARIO") is { Length: > 0 } only && !only.Split(',').Contains(name)) return;
        Check.Where = name;
        var clock = Stopwatch.StartNew();
        var checksBefore = Check.Count;
        var failuresBefore = Check.Failures.Count;
        try
        {
            await AppLog.MarkAsync();
            await body();
            await Ui.Settle();
            await AppLog.ExpectNoneAsync(name);
        }
        catch (Exception ex)
        {
            Check.Fail($"threw: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        }
        // A dialog left open by a failure must not block the next scenario.
        foreach (var w in Ui.Windows.Where(w => w is not MainWindow)) w.Close();
        await Ui.Settle();
        var bad = Check.Failures.Count - failuresBefore;
        Console.WriteLine($"  {name,-28} {Check.Count - checksBefore,3} checks  {(bad == 0 ? "ok" : $"{bad} failure(s)"),-14} {clock.Elapsed.TotalSeconds,5:0.0} s");
    }

    private static bool IsLight(ThemeVariant v) => v == ThemeVariant.Light || v.InheritVariant == ThemeVariant.Light;

    // ── Work posted to the screen ────────────────────────────────────────────
    // Guards the marks that belong to one piece of work: Avalonia 12 carries them along with whatever is posted
    // from it, so a screen refresh posted from a worklist build would read the build's kept figures for good.
    private static async Task PostedWork()
    {
        var kept = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        void Note(string way) => kept[way] = EveConsole.Services.Worklist.BuildCache.IsActive;
        string[] ways = ["OnUi.Post", "OnUi.InvokeAsync", "OnUi.InvokeAsync, a task", "UiThread.Post", "the main-thread scheduler"];

        await Task.Run(async () =>
        {
            using var build = EveConsole.Services.Worklist.BuildCache.Begin();
            Note("the build itself");
            OnUi.Post(() => Note(ways[0]));
            await OnUi.InvokeAsync(() => Note(ways[1]));
            await OnUi.InvokeAsync(async () => { await Task.Yield(); Note(ways[2]); });
            UiThread.Post(() => Note(ways[3]));
            ReactiveUI.Reactive.RxSchedulers.MainThreadScheduler.Schedule(0, (_, _) => { Note(ways[4]); return System.Reactive.Disposables.Disposable.Empty; });
            Note("the build after posting");
        });

        await Ui.Expect(() => kept.Count == ways.Length + 2, "something posted to the screen never ran");
        Check.That(kept["the build itself"] && kept["the build after posting"], "a worklist build lost its own mark");
        foreach (var way in ways) Check.That(!kept[way], $"{way} took the worklist build's mark to the screen");
    }

    // ── Theme from the title bar ─────────────────────────────────────────────
    // Guards the theme menu on the title bar: picking a theme repaints the whole window at once
    // (the palette is resources every view takes dynamically), the button names the theme worn,
    // and picking the first one again puts everything back.
    private static async Task ThemeFromTitleBar()
    {
        Check.Equal("dark", ThemeService.Current, "a first run's theme");
        var nav = new PixelRect(10, 300, 170, 400);   // the navigation column
        await Ui.Settle(200);
        var darkBrightness = Ui.Brightness(Ui.Main, nav);

        var button = Ui.Named<Button>(Ui.Main, "ThemeButton");
        if (!Check.That(button is not null, "no theme button on the title bar")) return;
        Check.That(Ui.TextOf(button!).Contains(ShellText.ThemeDark), $"the theme button reads '{Ui.TextOf(button!)}', not '{ShellText.ThemeDark}'");

        await Ui.Click(button, "theme button");
        await Ui.Expect(() => Ui.OpenMenuItem(ShellText.ThemeLight) is not null, "the theme menu did not open with a Light entry");
        await Ui.Click(Ui.OpenMenuItem(ShellText.ThemeLight), "Light on the theme menu");

        Check.Equal("light", ThemeService.Current, "theme after picking Light");
        Check.That(IsLight(Application.Current!.ActualThemeVariant), $"the app's theme variant is {Application.Current.ActualThemeVariant}");
        await Ui.Settle(200);
        var lightBrightness = Ui.Brightness(Ui.Main, nav);
        Check.That(lightBrightness > darkBrightness + 60,
                   $"the window did not get lighter: brightness {darkBrightness:0} dark, {lightBrightness:0} light");
        Check.That(Ui.TextOf(button!).Contains(ShellText.ThemeLight), $"the theme button reads '{Ui.TextOf(button!)}' after picking Light");
        Ui.Shot(Ui.Main, "scenario-theme-light");

        await Ui.Click(button, "theme button again");
        await Ui.Expect(() => Ui.OpenMenuItem(ShellText.ThemeDark) is not null, "the theme menu did not open again");
        await Ui.Click(Ui.OpenMenuItem(ShellText.ThemeDark), "Dark on the theme menu");
        Check.Equal("dark", ThemeService.Current, "theme after picking Dark again");
        await Ui.Settle(200);
        var back = Ui.Brightness(Ui.Main, nav);
        Check.That(Math.Abs(back - darkBrightness) < 8, $"the window is not as dark as it was: brightness {darkBrightness:0} before, {back:0} now");
    }

    // ── Settings: theme and language ─────────────────────────────────────────
    // Guards Settings → Other: the theme chosen there is worn at once (title bar included), and
    // choosing another language says a restart is needed, and choosing the one shown says not.
    private static async Task SettingsAppearance()
    {
        var settings = await OpenSettingsAsync(SettingsText.TabOther);
        if (settings is null) return;
        var other = ((SettingsViewModel)settings.DataContext!).OtherVm;

        var themeBox = Ui.Find<ComboBox>(settings, c => c.IsEffectivelyVisible && ReferenceEquals(c.ItemsSource, other.Themes));
        if (!Check.That(themeBox is not null, "no theme drop-down on Settings → Other")) return;
        Check.That(themeBox!.SelectedItem is ThemeChoice { Key: "dark" }, "the theme drop-down does not show the theme worn");

        await Ui.Select(themeBox, other.Themes.First(t => t.Key == "blue-light"));
        Check.Equal("blue-light", ThemeService.Current, "theme after choosing it in Settings");
        Check.That(IsLight(Application.Current!.ActualThemeVariant), "a light tint did not make the app light");
        Check.That(Ui.TextOf(Ui.Named<Button>(Ui.Main, "ThemeButton")!).Contains(ShellText.ThemeBlueLight),
                   "the title bar does not name the theme chosen in Settings");
        Ui.Shot(settings, "scenario-settings-blue-light");

        // Language: the note offering a restart shows only while a language not on screen is chosen.
        var languageBox = Ui.Find<ComboBox>(settings, c => c.IsEffectivelyVisible && ReferenceEquals(c.ItemsSource, other.LanguageChoices));
        if (!Check.That(languageBox is not null, "no language drop-down on Settings → Other")) return;
        bool NoteShown() => Ui.TextBlock(settings, SettingsText.LanguageRestartNote) is not null;
        var original = languageBox!.SelectedItem;
        Check.That(!NoteShown(), "the restart note shows before any language was chosen");

        var another = other.LanguageChoices.FirstOrDefault(l => l.Code is not ("" or "en"));
        if (Check.That(another is not null, "no language other than English is offered"))
        {
            await Ui.Select(languageBox, another);
            Check.That(other.LanguageNeedsRestart, $"choosing {another!.Name} does not ask for a restart");
            Check.That(NoteShown(), "the restart note is not shown after choosing another language");
            Ui.Shot(settings, "scenario-settings-language-restart");

            await Ui.Select(languageBox, other.LanguageChoices.First(l => l.Code == "en"));
            Check.That(!other.LanguageNeedsRestart && !NoteShown(), "choosing English, the language shown, still asks for a restart");
            await Ui.Select(languageBox, original);
        }

        // Graphics (#285): Windows' alone, used from the next start, so choosing a mode other than
        // the one this run started with offers a restart, and choosing it back takes the offer away.
        var graphicsBox = Ui.Find<ComboBox>(settings, c => ReferenceEquals(c.ItemsSource, other.GraphicsModes));
        if (OperatingSystem.IsWindows())
        {
            if (Check.That(graphicsBox is { IsEffectivelyVisible: true }, "no Graphics drop-down on Settings → Other"))
            {
                bool GraphicsNote() => Ui.TextBlock(settings, SettingsText.GraphicsModeRestartNote) is not null;
                Check.That(graphicsBox!.SelectedItem is GraphicsModeChoice { Key: GraphicsMode.Automatic },
                           "the Graphics drop-down does not start on Automatic");
                Check.That(!GraphicsNote(), "the graphics restart note shows before any mode was chosen");

                await Ui.Select(graphicsBox, other.GraphicsModes.First(m => m.Key == GraphicsMode.Basic));
                Check.Equal(GraphicsMode.Basic, GraphicsMode.Chosen, "graphics mode stored after choosing Basic");
                Check.That(other.GraphicsModeNeedsRestart && GraphicsNote(), "choosing Basic does not offer a restart");
                Ui.Shot(settings, "scenario-settings-graphics-restart");

                await Ui.Select(graphicsBox, other.GraphicsModes.First(m => m.Key == GraphicsMode.Automatic));
                Check.Equal(GraphicsMode.Automatic, GraphicsMode.Chosen, "graphics mode stored after choosing Automatic again");
                Check.That(!other.GraphicsModeNeedsRestart && !GraphicsNote(), "choosing Automatic again still offers a restart");
            }
        }
        else
            Check.That(graphicsBox is not { IsEffectivelyVisible: true }, "a Graphics drop-down shows off Windows");

        await Ui.Select(themeBox, other.Themes.First(t => t.Key == "dark"));
        Check.Equal("dark", ThemeService.Current, "theme back to Dark from Settings");
        await CloseAsync(settings);
    }

    // ── Settings: every tab ──────────────────────────────────────────────────
    // The sweep's net for Settings, opened from the gear: every tab shown in turn, each one's
    // content drawn, nothing logged as an error, a picture of each.
    private static async Task SettingsTabs()
    {
        var settings = await OpenSettingsAsync(null);
        if (settings is null) return;
        var tabs = Ui.Named<TabControl>(settings, "Tabs");
        if (!Check.That(tabs is not null, "Settings has no tab control named Tabs")) return;
        var n = 0;
        foreach (var tab in tabs!.Items.OfType<TabItem>().Where(t => t.IsVisible).ToList())
        {
            n++;
            var header = tab.Header as string ?? $"tab {n}";
            tab.IsSelected = true;
            await Ui.Settle(150);
            Check.That(tabs.SelectedItem == tab && tab.Content is Control { IsEffectivelyVisible: true },
                       $"Settings tab '{header}' shows nothing");
            Ui.Shot(settings, $"settings-{n:00}-{header}");
            await AppLog.ExpectNoneAsync($"Settings tab '{header}'");
        }
        Check.Note($"{n} Settings tabs shown");
        await CloseAsync(settings);
    }

    // ── Settings: the phone app ──────────────────────────────────────────────
    // Guards letting a phone in: the code comes up once phones may connect and goes when it is used, hidden or the
    // window closes, and a phone let in is listed and asked about before it goes. The server itself is CompanionCheck's.
    private sealed class PhoneKey : IDeviceKey, IDisposable
    {
        private readonly System.Security.Cryptography.ECDsa _key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();
        public byte[] Sign(byte[] data) => throw new NotSupportedException();
        public void Dispose() => _key.Dispose();
    }

    private static async Task SettingsPhoneApp()
    {
        var settings = await OpenSettingsAsync(SettingsText.TabCompanion);
        if (settings is null) return;
        var vm      = ((SettingsViewModel)settings.DataContext!).CompanionVm!;
        var devices = Ui.Services.GetRequiredService<CompanionDevices>();
        var add     = Ui.Named<Button>(settings, "CompanionAdd")!;

        Check.That(!vm.Enabled && vm.Phones.Count == 0 && !vm.HasCode && !add.IsEffectivelyEnabled, "phones may connect before anyone said so");
        Ui.Services.GetRequiredService<CompanionServer>().OnlyThisPc = true;
        vm.Enabled = true;
        await Ui.Settle(100);
        vm.ExtraText = "not an address";
        Check.That(vm.Message == SettingsText.CompanionExtraInvalid, "what is no address was taken for one");
        vm.ExtraText = "pc.example.com";
        vm.PortText  = "80";
        Check.That(vm.Message == SettingsText.McpPortInvalid && vm.PortText != "80", "a port that cannot be used was taken");

        await Ui.Click(add, "Add a phone");
        // ⚠️ A write may wait thirty seconds for another to end (busy_timeout): slow, and not yet wrong.
        if (!await Ui.Until(() => vm.HasCode, 35))
        {
            Check.Fail($"no code came up: '{vm.Message}'. {EveConsole.Data.WriteContentionInterceptor.DescribeLongRunning(TimeSpan.FromSeconds(3))}");
            return;
        }
        var link = PairingLink.Read(vm.Link);
        Check.That(link is not null && link.Addresses[0].StartsWith("pc.example.com:", StringComparison.Ordinal) && vm.Code is not null, $"the code is not one: {vm.Link}");
        Check.That(Ui.Named<Border>(settings, "CompanionCode") is { IsEffectivelyVisible: true } && !add.IsEffectivelyVisible, "the code is not on screen");
        Ui.Shot(settings, "scenario-settings-phone-app");

        await Ui.Click(Ui.Named<Button>(settings, "CompanionHide")!, "Hide");
        await Ui.Expect(() => !vm.HasCode, "the code did not go");
        Check.That(await devices.LetInAsync(link!.Secret, "Stranger", "Test", [1, 2, 3]) is null, "a code put away still lets a phone in");

        await Ui.Click(add, "Add a phone, again");
        await Ui.Expect(() => vm.HasCode, "no second code came up", 35);
        await devices.LetInAsync(PairingLink.Read(vm.Link)!.Secret, "Example phone", "Android 16", [1, 2, 3]);
        await Ui.Expect(() => !vm.HasCode && vm.Phones is [{ Name: "Example phone" }], "the phone let in is not listed", 10);
        Check.That(vm.Message == string.Format(SettingsText.CompanionLetIn, "Example phone"), $"nothing says so: {vm.Message}");
        Ui.Shot(settings, "scenario-settings-phone-app-listed");

        vm.ShowConfirmDialog = (_, _) => Task.FromResult(false);
        vm.RemoveCommand.Execute(vm.Phones[0]).Subscribe();
        await Ui.Settle(200);
        Check.That(vm.Phones.Count == 1, "answering No removed the phone");
        vm.ShowConfirmDialog = (_, _) => Task.FromResult(true);
        vm.RemoveCommand.Execute(vm.Phones[0]).Subscribe();
        await Ui.Expect(() => vm.Phones.Count == 0, "answering Yes left the phone on the list");

        // From anywhere, through a server: off, then eveconsole.com's own until another is picked, and off again.
        var away = Ui.Services.GetRequiredService<CompanionAway>();
        Check.That(!vm.IsAwayOn && vm.AwayStatus.Length == 0 && await away.ServerAsync() is null, "phones may come through a server before anyone said so");
        Ui.Named<CheckBox>(settings, "CompanionAway")!.IsChecked = true;
        await Ui.Expect(() => vm.IsAwayOn && vm.AwayStatus.Length > 0, "nothing says how the connection to the server goes");
        Check.Equal("https://api.eveconsole.com/", await away.ServerAsync(), "the server phones come through");
        Check.That(vm.AwayServer is { Host: "api.eveconsole.com" } && vm.AwayServers.Count == 1, "the servers to choose from");
        Ui.Named<Avalonia.Controls.Primitives.ToggleButton>(settings, "CompanionAwayAdvanced")!.IsChecked = true;
        await Ui.Settle(300);
        Ui.Shot(settings, "scenario-settings-phone-app-away");
        await vm.LoadAsync();
        Check.That(vm.IsAwayOn && vm.AwayServer is not null && await away.ServerAsync() is not null, "opened again, it is off");
        Ui.Named<CheckBox>(settings, "CompanionAway")!.IsChecked = false;
        var saved = "";
        for (var i = 0; i < 50 && saved is not null; i++) { await Ui.Settle(50); saved = await away.ServerAsync(); }
        Check.That(!vm.IsAwayOn && vm.AwayStatus.Length == 0, "it is still said to be connected");
        Check.That(saved is null, "turned off, phones may still come through a server");
        // On and off as fast as it goes, which has to end as it was left.
        for (var i = 0; i < 5; i++) { vm.IsAwayOn = true; vm.IsAwayOn = false; }
        await Ui.Settle(800);
        Check.That(await away.ServerAsync() is null && !vm.IsAwayOn, "on and off at once, it stayed on");

        // One without a camera: refused, and let in, by the number both show.
        await Ui.Click(add, "Add a phone, a third time");
        await Ui.Expect(() => vm.HasCode, "no third code came up");
        Check.That(vm.TypeAddresses.StartsWith("pc.example.com:", StringComparison.Ordinal), $"no address to type: {vm.TypeAddresses}");
        await Ui.Expect(() => Ui.Services.GetRequiredService<CompanionServer>().State == LocalServerState.Running, "the server is not running");
        var here = $"127.0.0.1:{Ui.Services.GetRequiredService<CompanionSettings>().Port}";
        using (var key = new PhoneKey())
        {
            using var wrong = await Task.Run(() => ComparePairing.StartAsync(here, key, "Phone with no camera", "Test"));
            await Ui.Expect(() => vm.IsComparing && !vm.HasCode, "the phone's number did not come up");
            Check.Equal(wrong.Number, Ui.Named<TextBlock>(settings, "CompanionNumber")?.Text, "the number on the PC");
            Ui.Shot(settings, "scenario-settings-phone-app-number");
            await Ui.Click(Ui.Named<Button>(settings, "CompanionOther")!, "No");
            await Ui.Expect(() => vm.HasCode && vm.Message == string.Format(SettingsText.CompanionCompareRefused, "Phone with no camera"), $"a no was not taken: {vm.Message}");
            Check.That(vm.Phones.Count == 0, "a phone refused was let in");

            using var right = await Task.Run(() => ComparePairing.StartAsync(here, key, "Phone with no camera", "Test"));
            await Ui.Expect(() => vm.Comparing?.Number == right.Number, "the second number did not come up");
            await Ui.Click(Ui.Named<Button>(settings, "CompanionSame")!, "Yes");
            await Ui.Expect(() => vm is { IsComparing: false, HasCode: false, Phones: [{ Name: "Phone with no camera" }] }, $"the phone was not let in: {vm.Message}", 10);
            var paired = await Task.Run(() => right.FinishAsync());
            Check.That(paired.DeviceId == vm.Phones[0].Id, "the phone was told another id");
            vm.RemoveCommand.Execute(vm.Phones[0]).Subscribe();
            await Ui.Expect(() => vm.Phones.Count == 0, "the phone stayed on the list");
        }

        await Ui.Click(add, "Add a phone, a fourth time");
        await Ui.Expect(() => vm.HasCode, "no fourth code came up");
        await CloseAsync(settings);
        await Ui.Expect(() => !vm.HasCode, "the code outlived the window");
        vm.ExtraText = "";
        vm.Enabled   = false;
        await AppLog.ExpectNoneAsync("Settings, Phone App");
    }

    // ── Settings: the MCP server ─────────────────────────────────────────────
    // Guards letting a program in: a name is asked for, its token is shown once and is gone when Settings
    // is opened again, and taking the program off the list asks first. The server itself is McpCheck's.
    private static async Task SettingsMcp()
    {
        var settings = await OpenSettingsAsync(SettingsText.TabMcp);
        if (settings is null) return;
        var vm = ((SettingsViewModel)settings.DataContext!).McpVm!;
        var add = Ui.Named<Button>(settings, "McpAdd")!;

        Check.That(!vm.Enabled && vm.Programs.Count == 0, "the MCP server is on, or lets somebody in, before anyone said so");
        await Ui.Click(add, "Add, with no name");
        Check.That(vm.Programs.Count == 0 && vm.Message == SettingsText.McpNameNeeded, "a program with no name was let in, or nothing was said");

        await Ui.Type(Ui.Named<TextBox>(settings, "McpNewName")!, "Example program");
        await Ui.Click(add, "Add");
        await Ui.Expect(() => vm.HasToken, "no token was shown for the program added");
        Check.That(vm.Programs.Count == 1 && vm.NewName.Length == 0, "the program added is not listed");
        Check.That(Ui.Named<TextBox>(settings, "McpToken") is { IsEffectivelyVisible: true, Text.Length: > 60 }, "the new token is not on screen");
        Ui.Shot(settings, "scenario-settings-mcp");

        // Each program is told in its own way, and always with the token just made.
        var setups = Ui.Named<ComboBox>(settings, "McpSetups")!;
        var seen   = new HashSet<string>();
        for (var i = 0; i < setups.ItemCount; i++)
        {
            setups.SelectedIndex = i;
            await Ui.Settle(100);
            var text = Ui.Named<TextBox>(settings, "McpSetupText")!.Text ?? "";
            Check.That(text.Contains(vm.Token, StringComparison.Ordinal) && seen.Add(vm.Setup!.Name + text),
                       $"the setup for {vm.Setup!.Name} is not on screen, or has no token in it");
            Check.That(Ui.Named<TextBlock>(settings, "McpSetupNote") is { IsEffectivelyVisible: true, Text.Length: > 40 }, $"nothing says what to do with the setup for {vm.Setup.Name}");
            if (i is 1 or 3) Ui.Shot(settings, $"scenario-settings-mcp-{i}");
        }
        Check.That(seen.Count >= 8, $"only {seen.Count} programs can be chosen");

        vm.PortText = "80";
        Check.That(vm.Message == SettingsText.McpPortInvalid && vm.PortText != "80", "a port that cannot be used was taken");

        await CloseAsync(settings);
        settings = await OpenSettingsAsync(SettingsText.TabMcp);
        if (settings is null) return;
        vm = ((SettingsViewModel)settings.DataContext!).McpVm!;
        await Ui.Expect(() => vm.Programs.Count == 1, "the program let in is not listed when Settings opens again");
        Check.That(!vm.HasToken, "the token is still shown when Settings opens again");

        vm.ShowConfirmDialog = (_, _) => Task.FromResult(false);
        vm.RemoveCommand.Execute(vm.Programs[0]).Subscribe();
        await Ui.Settle(200);
        Check.That(vm.Programs.Count == 1, "answering No removed the program");
        vm.ShowConfirmDialog = (_, _) => Task.FromResult(true);
        vm.RemoveCommand.Execute(vm.Programs[0]).Subscribe();
        await Ui.Expect(() => vm.Programs.Count == 0, "answering Yes left the program on the list");
        await AppLog.ExpectNoneAsync("Settings, MCP Server");
        await CloseAsync(settings);
    }

    private static async Task<SettingsWindow?> OpenSettingsAsync(string? tab)
    {
        if (tab is null) await Ui.Click(Ui.Named<Button>(Ui.Main, "GearButton"), "the Settings gear");
        else Ui.Vm.OpenSettingsTab?.Invoke(tab);
        if (!await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(w => w.IsVisible), "Settings did not open", 20)) return null;
        var settings = Ui.Windows.OfType<SettingsWindow>().First();
        settings.Width = 1100; settings.Height = 900;
        await Ui.Settle(300);
        if (tab is not null)
            Check.That(Ui.Named<TabControl>(settings, "Tabs")?.SelectedItem is TabItem { Header: string h } && h == tab,
                       $"Settings did not open at '{tab}'");
        return settings;
    }

    private static async Task CloseAsync(Window window)
    {
        window.Close();
        await Ui.Expect(() => !window.IsVisible, $"{window.GetType().Name} did not close");
    }

    // ── Alarms: add one ──────────────────────────────────────────────────────
    // Guards making an alarm: New opens the editor with a default name and a check, Save refuses
    // an alarm whose name was emptied and says why, and a named alarm with a check is saved,
    // listed, and still there on reload.
    private static async Task AlarmsAdd()
    {
        var (window, view, vmObj) = await Ui.OpenTool("alarms");
        if (view is null || vmObj is not AlarmsViewModel vm) return;
        Check.Equal(0, vm.Alarms.Count, "alarms on a fresh install");

        await Ui.Click(Ui.ButtonWithText(view, AlarmsText.NewAlarm), "New alarm");
        Check.That(vm.ShowEditor, "New alarm did not open the editor");
        Check.Equal(AlarmsText.DefaultAlarmName, vm.Name, "a new alarm's name");
        Check.That(vm.SelectedCondition is not null, "a new alarm has no check chosen");

        // The name emptied: refused, with the reason, and nothing saved.
        var nameBox = Ui.Find<TextBox>(view, t => t.IsEffectivelyVisible && t.PlaceholderText as string == AlarmsText.HintWhatIsThisAlarmFor);
        if (!Check.That(nameBox is not null, "no name box in the alarm editor")) return;
        await Ui.Type(nameBox!, "");
        await Ui.Click(Ui.ButtonWithText(view, AlarmsText.Save), "Save with no name");
        Check.Equal(AlarmsText.ErrAlarmName, vm.StatusText, "saving an alarm with no name");
        Check.Equal(0, vm.Alarms.Count, "alarms after a refused save");

        await Ui.Type(nameBox!, "Harness undock watch");
        Check.Equal("Harness undock watch", vm.Name, "the name typed");

        var checkBox = Ui.Find<ComboBox>(view, c => c.IsEffectivelyVisible && ReferenceEquals(c.ItemsSource, vm.Conditions));
        if (!Check.That(checkBox is not null, "no check drop-down in the alarm editor")) return;
        var undock = vm.Conditions.FirstOrDefault(c => c.Condition.TypeKey == "ship_undock") ?? vm.Conditions[0];
        await Ui.Select(checkBox!, undock);

        await Ui.Click(Ui.ButtonWithText(view, AlarmsText.Save), "Save");
        await Ui.Expect(() => vm.Alarms.Any(a => a.Name == "Harness undock watch"),
                        $"the saved alarm is not listed (status '{vm.StatusText}')");
        await Ui.Expect(() => Ui.TextBlock(view, "Harness undock watch")?.FindAncestorOfType<ListBoxItem>() is not null,
                        "the saved alarm is not drawn in the list");
        if (window is not null) Ui.Shot(window, "scenario-alarms-added");

        await Ui.Wait(vm.LoadAsync(), "reloading alarms");
        Check.Equal(1, vm.Alarms.Count(a => a.Name == "Harness undock watch"), "the alarm after a reload");
        Ui.CloseTool("alarms");
    }

    // ── Alarms: sent out of the PC ───────────────────────────────────────────
    // Guards the way there: an ntfy topic added in Settings is listed and shown with its code, a Slack and a Discord webhook take an ID to
    // mention, and an alarm's action offers all three, is saved with the one picked, and opens again with it. Nothing is sent.
    private static async Task AlarmSentOut()
    {
        Ui.Vm.OpenSettingsTab?.Invoke(SettingsText.TabNtfy);
        if (!await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(w => w.IsVisible), "Settings did not open at ntfy", 20)) return;
        var settings = Ui.Windows.OfType<SettingsWindow>().First();
        settings.Width = 1100; settings.Height = 900;
        await Ui.Settle(300);
        TextBox? Box(string hint) => Ui.Find<TextBox>(settings, t => t.IsEffectivelyVisible && t.PlaceholderText as string == hint);
        Button? Add() => Ui.Find<Button>(settings, b => b.IsEffectivelyVisible && b.Content as string == SettingsText.Add);

        if (!Check.That(Box(SettingsText.HintName) is not null && Add() is not null, "the ntfy tab has no name box or no Add")) return;
        await Ui.Type(Box(SettingsText.HintName)!, "Harness phone");
        await Ui.Click(Add(), "Add topic");
        await Ui.Expect(() => Ui.TextBlock(settings, "Harness phone") is not null, "the topic added is not listed");
        var code = Ui.Find<EveConsole.Controls.QrView>(settings, q => q.IsEffectivelyVisible);
        Check.That(code is { Code: not null, Bounds.Width: > 100 }, "the topic's code is not drawn");
        Ui.Shot(settings, "scenario-ntfy-settings");
        await Ui.Click(Ui.ButtonWithText(settings, SettingsText.NtfyHide), "Hide the topic");
        await Ui.Expect(() => Ui.Find<EveConsole.Controls.QrView>(settings, q => q.IsEffectivelyVisible) is null, "the topic's code is still drawn");

        foreach (var (tab, url, id) in new[]
        {
            (SettingsText.TabDiscord, "https://discord.com/api/webhooks/123456/made-up", "123456789012345678"),
            (SettingsText.TabSlack, "https://hooks.slack.com/services/made/up/harness", "U0HARNESS"),
        })
        {
            await Ui.SelectTab(settings, tab);
            await Ui.Settle(200);
            var vm = (SettingsViewModel)settings.DataContext!;
            if (tab == SettingsText.TabDiscord)
            {
                vm.DiscordVm.NewWebhookName = "Harness hook"; vm.DiscordVm.NewWebhookUrl = url;
                await Ui.Wait(vm.DiscordVm.AddWebhookCommand.Execute().ToTask(), "adding the webhook");
            }
            else
            {
                vm.SlackVm.NewWebhookName = "Harness hook"; vm.SlackVm.NewWebhookUrl = url;
                await Ui.Wait(vm.SlackVm.AddWebhookCommand.Execute().ToTask(), "adding the webhook");
            }
            await Ui.Settle(200);
            var rows = tab == SettingsText.TabDiscord ? vm.DiscordVm.Webhooks : vm.SlackVm.Webhooks;
            if (!Check.That(rows.Count > 0, $"{tab}: no webhook listed")) continue;
            var box = Ui.Find<TextBox>(settings, t => t.IsEffectivelyVisible && t.DataContext == (object)rows[^1]);
            if (!Check.That(box is not null, $"{tab}: no box for the ID to mention")) continue;
            await Ui.Type(box!, id);
            await Ui.TabAway(box!);
            await Ui.Expect(() => rows[^1].MentionId == id, $"{tab}: the ID typed was not kept ({rows[^1].MentionId})");
            Ui.Shot(settings, $"scenario-mention-{(tab == SettingsText.TabDiscord ? "discord" : "slack")}");
        }
        settings.Close();
        await Ui.Settle(200);

        var (window, view, vmObj) = await Ui.OpenTool("alarms");
        if (view is null || vmObj is not AlarmsViewModel alarms) return;
        await Ui.Click(Ui.ButtonWithText(view, AlarmsText.NewAlarm), "New alarm");
        alarms.Name    = "Harness sent out";
        alarms.Enabled = false;
        while (alarms.Actions.Count > 1) alarms.Actions.RemoveAt(1);
        alarms.Actions[0].Kind = AlarmActionKind.Send;
        await Ui.Settle(200);
        var send = alarms.Actions[0].Send;
        var to   = Ui.Find<ComboBox>(view, c => c.IsEffectivelyVisible && ReferenceEquals(c.ItemsSource, send.Destinations));
        if (!Check.That(to is not null && send.Destinations.Count == 3, $"the action offers {send.Destinations.Count} places to send to, not 3")) return;
        await Ui.Select(to!, send.Destinations.First(d => !d.IsNtfy));
        ComboBox? Urgency() => Ui.Find<ComboBox>(view, c => c.IsEffectivelyVisible && ReferenceEquals(c.ItemsSource, send.Priorities));
        Check.That(Urgency() is null, "a webhook is offered an urgency");
        await Ui.Select(to!, send.Destinations.First(d => d.IsNtfy));
        await Ui.Settle(100);
        if (Check.That(Urgency() is not null, "ntfy is offered no urgency")) await Ui.Select(Urgency()!, send.Priorities[0]);
        if (window is not null) Ui.Shot(window, "scenario-alarm-send");
        await Ui.Click(Ui.ButtonWithText(view, AlarmsText.Save), "Save");
        await Ui.Expect(() => alarms.Alarms.Any(a => a.Name == "Harness sent out"), $"the saved alarm is not listed (status '{alarms.StatusText}')");
        alarms.SelectedAlarm = null;
        alarms.SelectedAlarm = alarms.Alarms.FirstOrDefault(a => a.Name == "Harness sent out");
        await Ui.Expect(() => alarms.Actions.Count == 1 && alarms.Actions[0].Send is { Destination: { Name: "Harness phone", IsNtfy: true } } s && s.Priority == s.Priorities[0],
            "the alarm did not open again with where it is sent");
        Ui.CloseTool("alarms");
    }

    // ── Stores: add and rename ───────────────────────────────────────────────
    // Guards the store list: "+ Add Store" adds a closed, selected store and the empty-list
    // prompt goes; a name typed into the editor is saved, shown in the list and kept on reload.
    private static async Task StoresAddAndRename()
    {
        var (window, view, vmObj) = await Ui.OpenTool("stores");
        if (view is null || vmObj is not StoresViewModel vm) return;
        Check.Equal(0, vm.Stores.Count, "stores on a fresh install");
        Check.Equal(SalesText.NoStoresYet, vm.Status, "the empty-list prompt");

        await Ui.Click(Ui.Find<Button>(view, b => ReferenceEquals(b.Command, vm.AddStoreCommand)), "+ Add Store");
        await Ui.Expect(() => vm.Stores.Count == 1, "Add Store did not add a store");
        Check.That(vm.SelectedStore is not null && ReferenceEquals(vm.SelectedStore, vm.Stores.FirstOrDefault()), "the new store is not selected");
        Check.That(vm.Stores.FirstOrDefault()?.Enabled == false, "a new store is open before anyone opened it");
        Check.That(vm.Status != SalesText.NoStoresYet, "the empty-list prompt is still shown");

        // The name is edited on Config → General.
        await Ui.SelectTab(view, SalesText.TabConfig);
        await Ui.SelectTab(view, SalesText.TabGeneral);
        var nameBox = Ui.Find<TextBox>(view, t => t.IsEffectivelyVisible && vm.StoreName.Length > 0 && t.Text == vm.StoreName);
        if (Check.That(nameBox is not null, $"no name box showing '{vm.StoreName}'"))
        {
            await Ui.Type(nameBox!, "Harness Corner Shop");
            await Ui.TabAway(nameBox!);   // the name saves as the box loses focus
            await Ui.Settle(300);
            Check.Equal("Harness Corner Shop", vm.StoreName, "the store's name after typing");
            await Ui.Wait(vm.LoadAsync(), "reloading stores");
            Check.That(vm.Stores.Any(s => s.Name == "Harness Corner Shop"), "the renamed store is not listed after a reload");
            await Ui.Expect(() => Ui.TextBlock(view, "Harness Corner Shop")?.FindAncestorOfType<ListBoxItem>() is not null,
                            "the new name is not drawn in the store list");
        }

        await Ui.Click(Ui.Find<Button>(view, b => ReferenceEquals(b.Command, vm.AddStoreCommand)), "+ Add Store again");
        await Ui.Expect(() => vm.Stores.Count == 2, "a second Add Store did not add a second store");
        if (window is not null) Ui.Shot(window, "scenario-stores");
        Ui.CloseTool("stores");
    }

    // ── Item Browser: search and select ──────────────────────────────────────
    // Guards finding an item: the market tree carries the seeded group, typing a name lists the
    // published items that match (not an unpublished one, nor one that doesn't match), choosing
    // a result shows that item's name, group path and description, and a one-letter search is
    // not a search.
    //
    // ⚠️ The browser reads the item list once, as it is made, so the seeded items are found by a
    // second copy of the tool (Shift+click on the navigation), made after the seeding.
    private static async Task ItemBrowserSearch()
    {
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.SdeCategories.Add(new SdeCategory { CategoryId = 990_001, Name = "Harness Category", Published = true });
            db.SdeGroups.Add(new SdeGroup { GroupId = 990_002, CategoryId = 990_001, Name = "Harness Gadgets", Published = true });
            db.SdeMarketGroups.Add(new SdeMarketGroup { MarketGroupId = 990_003, Name = "Harness Goods", HasTypes = true });
            db.SdeTypes.AddRange(
                new SdeType { TypeId = 990_011, GroupId = 990_002, MarketGroupId = 990_003, Name = "Harness Widget Alpha", Published = true,
                              Description = "A made-up widget the UI check searches for.", Volume = 2.5, PortionSize = 1 },
                new SdeType { TypeId = 990_012, GroupId = 990_002, MarketGroupId = 990_003, Name = "Harness Widget Beta", Published = true, Volume = 1, PortionSize = 1 },
                new SdeType { TypeId = 990_013, GroupId = 990_002, Name = "Harness Widget Unlisted", Published = false, PortionSize = 1 },
                new SdeType { TypeId = 990_014, GroupId = 990_002, MarketGroupId = 990_003, Name = "Unrelated Gizmo", Published = true, PortionSize = 1 });
            await db.SaveChangesAsync();
        }

        await Ui.OpenTool("items");
        var tab = Ui.Vm.OpenCopy("items");
        if (!Check.That(tab is { IsCopy: true, ViewModel: ItemBrowserViewModel }, "no second Item Browser opened")) return;
        var vm = (ItemBrowserViewModel)tab!.ViewModel;
        await Ui.Expect(() => Ui.ViewOf(vm).View is not null && !vm.IsLoading, "the second Item Browser did not load");
        var (window, view) = Ui.ViewOf(vm);
        if (view is null) return;

        Check.That(vm.RootGroups.Any(g => g.Name == "Harness Goods"), "the market tree has no 'Harness Goods' group");

        var search = Ui.Find<TextBox>(view, t => t.IsEffectivelyVisible && t.PlaceholderText as string == AssetsText.HintSearchItems);
        if (!Check.That(search is not null, "no search box")) return;
        await Ui.Type(search!, "harness widget");
        await Ui.Expect(() => vm.SearchResults.Count == 2, $"searching 'harness widget' found {vm.SearchResults.Count} item(s), not 2");
        Check.Equal("Harness Widget Alpha|Harness Widget Beta", string.Join("|", vm.SearchResults.Select(r => r.Name)), "the results, in order");
        Check.That(vm.SearchResults.All(r => r.GroupPath == "Harness Goods"), "a result does not show its market group");

        var results = Ui.Find<ListBox>(view, l => ReferenceEquals(l.ItemsSource, vm.SearchResults));
        if (!Check.That(results is { IsEffectivelyVisible: true }, "the results list is not shown")) return;
        await Ui.Expect(() => Ui.All<ListBoxItem>(results!).Count() == 2, "the results list does not draw two rows");

        await Ui.Select(results!, vm.SearchResults[0]);
        await Ui.Expect(() => vm.SelectedItem?.TypeId == 990_011, "choosing Alpha did not show it");
        Check.Equal("Harness Widget Alpha", vm.SelectedItem?.Name, "the item shown");
        Check.Equal("Harness Goods", vm.SelectedItem?.GroupPath, "its group path");
        await Ui.Expect(() => Ui.TextBlock(view, "A made-up widget the UI check searches for.") is not null, "its description is not drawn");
        await Ui.Expect(() => Ui.All<TextBlock>(view).Any(t => t.IsEffectivelyVisible && t.Text == "Harness Widget Alpha" && t.FontSize >= 16),
                        "its name is not drawn as the heading");
        if (window is not null) Ui.Shot(window, "scenario-item-browser");

        // Another search replaces the results; a single letter is not a search.
        await Ui.Type(search!, "gizmo");
        await Ui.Expect(() => vm.SearchResults.Count == 1 && vm.SearchResults[0].TypeId == 990_014, "searching 'gizmo' did not find only the gizmo");
        await Ui.Type(search!, "h");
        await Ui.Expect(() => vm.SearchResults.Count == 0 && vm.IsBrowsing, "a one-letter search still lists results");

        Ui.Vm.CloseTabCommand.Execute(tab).Subscribe();
        Ui.CloseTool("items");
    }

    // ── Corp Activity: income, and sorting a grid ────────────────────────────
    // Guards the Income tab for a corporation: the wallet journal's income rows are summed by
    // type (expenses left out), and the grid sorts by a header click, reverses on the second,
    // and keeps that sort across a refresh (a rule for every grid in the app).
    private static async Task CorpActivityIncomeSort()
    {
        const int corpId = 98_990_001;
        var corp = new Corporation { Id = corpId, Name = "Harness Test Corp", Ticker = "HTC" };
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.Corporations.Add(corp);
            var day = DateTimeOffset.UtcNow.AddDays(-2);
            WalletJournalEntry Entry(long id, string refType, decimal amount) => new()
            {
                EsiId = id, OwnerId = corpId, OwnerType = "corporation", Division = 1, Date = day, RefType = refType, Amount = amount,
            };
            db.EsiWalletJournal.AddRange(
                Entry(9_990_001, "bounty_prizes",        3_000_000m),
                Entry(9_990_002, "bounty_prizes",        1_000_000m),
                Entry(9_990_003, "agent_mission_reward", 1_500_000m),
                Entry(9_990_004, "market_transaction",   2_500_000m),
                Entry(9_990_005, "market_escrow",         -700_000m));
            await db.SaveChangesAsync();
        }

        var (window, view, vmObj) = await Ui.OpenTool("corp_activity");
        if (view is null || vmObj is not CorpActivityViewModel vm) return;

        // The corporation list is the app's, read at start-up: one added since (as adding a
        // character in Settings does) is added to it, and the tool picks it up.
        Ui.Vm.CharacterVm.Corporations.Add(corp);
        await Ui.Expect(() => vm.SelectedCorp?.Id == corpId, "the new corporation was not selected");
        await Ui.Expect(() => vm.IncomeTypeRows.Count == 3 && !vm.IsLoading, $"income by type has {vm.IncomeTypeRows.Count} row(s), not 3", 20);
        var bounty = vm.IncomeTypeRows.FirstOrDefault(r => r.CountRaw == 2);
        Check.That(bounty is { AmountRaw: 4_000_000m }, "the two bounty entries are not summed into one row of 4,000,000");
        Check.That(vm.IncomeTypeRows.All(r => r.AmountRaw > 0), "an expense is listed as income");

        await Ui.SelectTab(view, CorpText.TabWallet);
        var grid = Ui.Find<DataGrid>(view, g => ReferenceEquals(g.ItemsSource, vm.IncomeTypeRows));
        if (!Check.That(grid is { IsEffectivelyVisible: true }, "the income grid is not shown")) return;
        await Ui.Expect(() => Ui.GridRows<WalletTypeRowVm>(grid!).Count == 3, "the income grid does not draw three rows");

        string Amounts() => string.Join("|", Ui.GridRows<WalletTypeRowVm>(grid!).Select(r => r.AmountRaw.ToString("0")));
        var header = Ui.GridHeader(grid!, CorpText.ColAmount);
        await Ui.PointerClick(header, "the Amount header");
        Check.Equal("1500000|2500000|4000000", Amounts(), "rows after one click on Amount (ascending)");
        await Ui.PointerClick(header, "the Amount header again");
        Check.Equal("4000000|2500000|1500000", Amounts(), "rows after a second click on Amount (reversed)");
        if (window is not null) Ui.Shot(window, "scenario-corp-income-sorted");

        await Ui.Click(Ui.Find<Button>(view, b => ReferenceEquals(b.Command, vm.RefreshCommand)), "Refresh");
        await Ui.Until(() => !vm.IsLoading, 15);
        await Ui.Expect(() => Ui.GridRows<WalletTypeRowVm>(grid!).Count == 3, "the income grid lost its rows on refresh");
        Check.Equal("4000000|2500000|1500000", Amounts(), "rows after a refresh (sort kept)");

        Ui.CloseTool("corp_activity");
    }

    // ── Worklist: a task appears ─────────────────────────────────────────────
    // Guards the Worklist end to end: a character with nothing in training produces a ready
    // "skill queue" task, the summary counts it under Do now (and nothing as Blocked), and the
    // task grid draws it with the character's name; the Refresh button rebuilds the same.
    private static async Task WorklistTask()
    {
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.Characters.Add(new Character { Id = 90_990_001, Name = "Harness Pilot", CorporationId = 98_990_001 });
            await db.SaveChangesAsync();
        }

        var (window, view, vmObj) = await Ui.OpenTool("worklist");
        if (view is null || vmObj is not WorklistViewModel vm) return;

        await Ui.Wait(vm.RefreshAsync(), "building the worklist", 60);
        await Ui.Expect(() => vm.Rows.Any(r => r.CharacterName == "Harness Pilot"), "no task for Harness Pilot", 15);
        var doNow   = vm.TopGroups.FirstOrDefault(g => g.Headline.Key == "do");
        var blocked = vm.TopGroups.FirstOrDefault(g => g.Headline.Key == "blocked");
        Check.Equal("1", doNow?.Headline.Value, "Do now");
        Check.Equal("0", blocked?.Headline.Value, "Blocked");
        Check.That(doNow?.Parts.Any(p => p.Key.Contains("SkillQueue", StringComparison.OrdinalIgnoreCase)) == true,
                   $"Do now is not made of the skill queue task ({string.Join(", ", doNow?.Parts.Select(p => p.Key) ?? [])})");

        var grid = Ui.Named<DataGrid>(view, "TaskGrid");
        if (Check.That(grid is { IsEffectivelyVisible: true }, "the task grid is not shown"))
            await Ui.Expect(() => Ui.GridRows<WorklistRowVm>(grid!).Any(r => r.CharacterName == "Harness Pilot"), "the task grid does not draw the task");
        await Ui.Expect(() => Ui.VisibleText(view).Contains("Harness Pilot"), "the character's name is not on screen");
        if (window is not null) Ui.Shot(window, "scenario-worklist");

        await Ui.Click(Ui.Find<Button>(view, b => ReferenceEquals(b.Command, vm.RefreshCommand)), "Refresh");
        await Ui.Until(() => !vm.IsLoading && vm.Rows.Count > 0, 30);
        await Ui.Settle(300);
        Check.Equal("1", vm.TopGroups.FirstOrDefault(g => g.Headline.Key == "do")?.Headline.Value, "Do now after Refresh");
        Ui.CloseTool("worklist");
    }

    // ── Fitting: a new fit, and an EFT paste ─────────────────────────────────
    // Guards the fitting tool's way in: with game data present it offers the hulls, picking one
    // in the hull box opens a fit of it in a tab, a pasted EFT fit opens in another tab under its
    // own name, and an EFT fit of a hull nobody knows is refused with a reason and no tab.
    private static async Task FittingNewFitAndEft()
    {
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            // Category 6 is what the fitting tool takes for ships.
            db.SdeGroups.Add(new SdeGroup { GroupId = 990_025, CategoryId = 6, Name = "Harness Hull Class", Published = true });
            db.SdeTypes.Add(new SdeType { TypeId = 990_101, GroupId = 990_025, Name = "Harness Frigate", Published = true, PortionSize = 1 });
            db.SdeDogmaEffects.Add(new SdeDogmaEffect { EffectId = 990_001, Name = "harnessEffect", EffectCategory = 0 });
            db.SdeDogmaEffectModifiers.Add(new SdeDogmaEffectModifier
            {
                EffectId = 990_001, Ordinal = 0, Func = "ItemModifier", Domain = "shipID",
                Operation = 0, ModifiedAttributeId = 990_001, ModifyingAttributeId = 990_002,
            });
            await db.SaveChangesAsync();
        }

        var (window, view, vmObj) = await Ui.OpenTool("fitting");
        if (view is null || vmObj is not FittingViewModel vm) return;

        // What the app does when an SDE import finishes.
        await Ui.Wait(vm.ReloadGameDataAsync(), "reloading the game data");
        await Ui.Until(() => vm.IsReady, 30);   // still reading when asked, it reads again afterwards
        if (!Check.That(vm.IsReady, $"the fitting tool is not ready with game data present (status '{vm.Status}')")) return;
        var hull = vm.Hulls.FirstOrDefault(h => h.Name == "Harness Frigate");
        if (!Check.That(hull is not null, $"the hulls offered do not include Harness Frigate ({vm.Hulls.Count} offered)")) return;

        var picker = Ui.Named<AutoCompleteBox>(view, "HullPicker");
        if (!Check.That(picker is not null, "no hull box")) return;
        picker!.Text = "Harness";
        await Ui.Settle();
        picker.SelectedItem = hull;
        await Ui.Expect(() => vm.LeftPane.Tabs.Count == 1, "picking a hull did not open a fit");
        Check.Equal("Harness Frigate", vm.SelectedTab?.ShipName, "the new fit's hull");
        Check.Equal(990_101, vm.SelectedTab?.ShipTypeId ?? 0, "the new fit's hull id");
        await Ui.Expect(() => Ui.VisibleText(view).Contains("Harness Frigate"), "the hull's name is not on screen");
        if (window is not null) Ui.Shot(window, "scenario-fitting-new");

        // EFT paste, with the paste dialog answered here (the newest handler answers first).
        var eft = "[Harness Frigate, Harness Test Fit]\n";
        using (vm.AskEft.RegisterHandler(ctx => ctx.SetOutput(eft)))
        {
            await Ui.Click(Ui.Find<Button>(view, b => ReferenceEquals(b.Command, vm.ImportEftCommand)), "Paste EFT");
            await Ui.Expect(() => vm.LeftPane.Tabs.Count == 2, $"the pasted fit did not open a tab (status '{vm.Status}')");
            Check.Equal("Harness Test Fit", vm.SelectedTab?.TabTitle, "the pasted fit's tab");
            Check.Equal(string.Format(FittingText.StatusImported, "Harness Test Fit"), vm.Status, "the status after the paste");

            eft = "[Nonexistent Hull, Broken Fit]\n";
            await Ui.Click(Ui.Find<Button>(view, b => ReferenceEquals(b.Command, vm.ImportEftCommand)), "Paste EFT of an unknown hull");
            await Ui.Settle(300);
            Check.Equal(2, vm.LeftPane.Tabs.Count, "tabs after pasting a fit of an unknown hull");
            Check.That(vm.Status.Contains("Nonexistent Hull"), $"the refusal does not name the hull: '{vm.Status}'");
        }
        if (window is not null) Ui.Shot(window, "scenario-fitting-eft");
        Ui.CloseTool("fitting");
    }
}
