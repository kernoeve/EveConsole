extern alias phone;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EveConsole.Companion;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;
using phone::EveConsole.Mobile;
using static EveConsole.Tools.CompanionCheck.Checks;
using MobileText = phone::EveConsole.Localization.MobileText;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>The phone app as its user meets it: the code read, the Overview, a day out of reach, taken off the list.</summary>
internal static partial class ScreenChecks
{
    /// <summary>A phone with no camera: it "reads" what it is told to.</summary>
    internal sealed class FakePhone(string folder, IDeviceKey key) : IPhone
    {
        public string? InView { get; set; }
        public IDeviceKey Key => key;
        public string Name => "Example phone";
        public string Platform => "Android 16";
        public string DataFolder => folder;
        public event Action? Moved;
        public void Move() => Moved?.Invoke();
        public Task<string?> ScanAsync(string prompt) => Task.FromResult(InView);
        public List<Uri> Opened { get; } = [];
        public bool HasBrowser { get; set; } = true;
        public bool OpenPage(Uri address) { Opened.Add(address); return HasBrowser; }
        public bool CanLock { get; set; } = true;
        /// <summary>Whether whoever holds it has the right finger, and how often they were asked for it.</summary>
        public bool IsOwner { get; set; }
        public int  Asked   { get; private set; }
        public Task<bool> UnlockAsync(string title) { Asked++; return Task.FromResult(IsOwner); }
        public bool CanNotify { get; set; }
        /// <summary>What its owner says when asked.</summary>
        public bool Allows { get; set; }
        public Task<bool> AllowNotifyAsync() => Task.FromResult(CanNotify = Allows);
        public List<bool> Watched { get; } = [];
        public void Watch(bool on) => Watched.Add(on);
        public bool HidesWatching { get; set; }
        public bool ShowsWatching => CanNotify && !HidesWatching;
        public int  WatchingOpened { get; private set; }
        public void OpenWatching() => WatchingOpened++;
        public System.Collections.Concurrent.ConcurrentQueue<Companion.NewsItem> Told { get; } = new();
        public void Notify(Companion.NewsItem news) => Told.Enqueue(news);
        public System.Collections.Concurrent.ConcurrentQueue<string> TakenBack { get; } = new();
        public void TakeBack(string newsId) => TakenBack.Enqueue(newsId);
    }

    private static class Entry
    {
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<PhoneApp>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont();
    }

    public static async Task RunAsync(World w)
    {
        await using (var db = await w.OpenAsync())
        {
            db.AlarmAlerts.Add(new AlarmAlert { Title = "Example alarm", Body = "it went off again, and this time it has a good deal more to say for itself", CreatedAt = AppClock.UtcNow });
            await db.SaveChangesAsync();
        }
        var errors   = w.Get<AppErrorLogger>();
        var settings = new CompanionSettings(errors);
        settings.SetPort(PhoneChecks.FreePort());
        settings.SetEnabled(true);
        using var server = new CompanionServer(settings, w.Get<CompanionIdentity>(), w.Get<CompanionDevices>(), w.Get<CompanionFeed>(), w.Get<CompanionNews>(), w.Get<CompanionCompare>(), w.Get<CompanionAway>(), w.Services.GetServices<ICompanionScreen>().Append(new ManyScreen()), errors)
        {
            Look = TimeSpan.FromMilliseconds(100), Retry = TimeSpan.FromMilliseconds(300), RefusalsAMinute = 1000, QuestionsAMinute = 10_000, OnlyThisPc = true,
        };
        server.Start();
        await PhoneChecks.UntilAsync(() => server.State == LocalServerState.Running);

        using var session = HeadlessUnitTestSession.StartNew(typeof(Entry));
        await session.Dispatch(async () =>
        {
            // ⚠️ Caught in here: one that got out would leave the session waiting for ever instead of failing.
            try { await ScreensAsync(w, server, settings); }
            catch (Exception ex) { Check("the screens", false, ex.ToString()); }
            return true;
        }, CancellationToken.None);
        await server.StopAsync();
        Console.WriteLine($"Pictures of the phone app: {Shots}");
    }

    private static readonly string Shots = Path.Combine(Path.GetTempPath(), "companioncheck-pictures");
    private static Window _window = null!;

    private static async Task ScreensAsync(World w, CompanionServer server, CompanionSettings settings)
    {
        Directory.CreateDirectory(Shots);
        Pictures.Off = true;
        // ⚠️ The app's, not the window's: the palette's brushes ask the app which theme it is in.
        var look = Application.Current!;
        look.RequestedThemeVariant = ThemeVariant.Dark;
        var devices = w.Get<CompanionDevices>();
        var key     = CompanionClient.KeyOf(await w.Get<CompanionIdentity>().PublicKeyAsync());
        async Task<PairingLink> CodeAsync() => new(key, await devices.OfferAsync(), [$"127.0.0.1:{settings.Port}"]);

        using var phoneKey = new PhoneKey();
        var phone = new FakePhone(Path.Combine(AppConfig.AppDataDir, "phone"), phoneKey);
        UpdateChecks.StandIn();
        var app   = new PhoneViewModel(phone);
        _window = new Window { Width = 390, Height = 844, Content = new PhoneView { DataContext = app } };
        _window.Show();
        await SettleAsync();
        Shot("1-welcome");

        if (Runs("screens")) await CompareChecks.TypeAsync(w, app, $"127.0.0.1:{settings.Port}", TapAsync, Shot);
        await SettleAsync();

        // ── The code ──
        var welcome = app.Screen as WelcomeViewModel;
        Check("a new phone starts with how to connect", welcome is not null && Named<Button>("Scan") is not null, $"{app.Screen}");
        phone.InView = "https://example.com/a-poster";
        await TapAsync("Scan");
        Check("some other code is said to be one", welcome!.Message == MobileText.NotACode, welcome.Message);
        phone.InView = ((await CodeAsync()) with { Secret = new string('A', 22) }).ToText();
        await TapAsync("Scan");
        await UntilAsync(() => welcome.Message.Length > 0 && !welcome.IsConnecting);
        Check("a used one too, and how to get another", welcome.Message == MobileText.ProblemBadCode, welcome.Message);
        Shot("2-bad-code");
        phone.InView = (await CodeAsync()).ToText(213);
        await TapAsync("Scan");
        await UntilAsync(() => app.Screen is OverviewViewModel { HasFigures: true });

        // ── The Overview ──
        var overview = app.Screen as OverviewViewModel;
        Check("the code from the PC's screen leads to the Overview", overview is { HasFigures: true, Warning: "" }, $"{app.Screen} {overview?.Warning}");
        if (overview is null) return;
        await SettleAsync();
        Shot("3-overview");
        Check("with what needs doing", overview.Alerts.Count >= 2 && overview.Alerts[0].Message.StartsWith("Example alarm", StringComparison.Ordinal), string.Join(" | ", overview.Alerts.Select(a => a.Message)));
        Check("a day's sales", overview.InPeriod[0] is { Value: "10.0K", Count: "1" }, $"{overview.InPeriod[0].Value} {overview.InPeriod[0].Count}");
        Check("nothing is cut off at the side", Named<ItemsControl>("InPeriod")!.Bounds.Width is > 300 and <= 390);

        await overview.Periods[1].Choose.RunAsync();
        Check("a week's when asked for", overview.InPeriod[0] is { Value: "20.0K", Count: "2" } && overview.Periods[1].IsChosen && !overview.Periods[0].IsChosen, overview.InPeriod[0].Value);

        var alerts = overview.Alerts.Count;
        var kept   = (await w.Get<OverviewData>().AlarmAlertsAsync()).Count;
        await overview.Alerts[0].Dismiss.RunAsync();
        await UntilAsync(() => overview.Alerts.Count == alerts - 1);
        Check("an alert put away", overview.Alerts.Count == alerts - 1 && (await w.Get<OverviewData>().AlarmAlertsAsync()).Count == kept - 1, $"{overview.Alerts.Count}");

        await UntilAsync(() => app.Tabs.Count > 0);
        await StartTalkingAsync(w);
        if (Runs("talk"))
        {
            await ItemsAsync(w, app);
            await ChatAsync(w, app);
            await NewsChecks.WatchAsync(w, phone, app, _hall, Ann, w.Online.Me);
            await AgentAsync(w, app);
            app.ShowHome();
        }
        if (!Runs("screens")) { app.Dispose(); _window.Close(); return; }
        await UpdateChecks.RunAsync(phone, app, async name => { Named<Button>(name)?.BringIntoView(); await SettleAsync(); await TapAsync(name); }, SettleAsync, Shot);
        await TourAsync(w, app);
        await PlansAsync(w, app);
        await PlacesAsync(w, app);

        // ── Light, and another language ──
        look.RequestedThemeVariant = ThemeVariant.Light;
        await SettleAsync();
        Shot("4-light");
        look.RequestedThemeVariant = ThemeVariant.Dark;

        // ── Out of reach ──
        settings.SetEnabled(false);
        await UntilAsync(() => server.State == LocalServerState.Off);
        await overview.RefreshAsync();
        await SettleAsync();
        Check("out of reach, it says so and keeps what it had", overview.Warning.StartsWith("Cannot reach", StringComparison.Ordinal) && overview.HasFigures && overview.InPeriod[0].Value == "20.0K", overview.Warning);
        Shot("5-out-of-reach");
        using (var again = new PhoneViewModel(phone))
            Check("started again out of reach, it shows the last it had", again.Screen is OverviewViewModel { HasFigures: true } home && home.InPeriod[0].Value == "10.0K" && again.Tabs.Count == 5);

        settings.SetEnabled(true);
        await UntilAsync(() => server.State == LocalServerState.Running);
        await overview.RefreshAsync();
        Check("back in reach, the warning goes", overview.Warning.Length == 0, overview.Warning);

        // ── A link from outside ──
        app.Open("https://example.com");
        Check("a link that is none of ours changes nothing", app.Screen == overview);
        app.Open((await CodeAsync()).ToText());
        await SettleAsync();
        Check("a link from outside is asked about", app.Screen is ConfirmViewModel { Replaces.Length: > 0 });
        Shot("6-confirm");
        Check("and the back button is no", app.Back() && app.Screen == overview);

        // ── The PC's page, and off its list ──
        await TapAsync("Connection");
        await SettleAsync();
        Check("which PC it is", app.Screen is ConnectionViewModel { Addresses.Length: > 0 } page && page.Name == Environment.MachineName);
        Shot("7-connection");
        await AwayChecks.PageAsync(w, server, settings, app, overview, Shot);
        await NewsChecks.SwitchesAsync(phone, app, Shot);
        await LockAsync(phone, app);
        await LicencesAsync(app);
        Named<Button>("Leave")?.BringIntoView();   // the last thing on a page longer than the phone
        await TapAsync("Leave");
        Check("disconnecting asks first", app.Screen is ConnectionViewModel { IsAsking: true });
        Check("the back button goes back", app.Back() && app.Screen == overview && !app.Back());
        foreach (var d in await devices.ListAsync()) await devices.RemoveAsync(d.Id);
        await overview.RefreshAsync();
        await SettleAsync();
        Check("taken off the PC's list, it says so", overview.IsRemoved && overview.Warning == MobileText.ProblemRemoved, overview.Warning);
        Shot("8-removed");
        await TapAsync("StartOver");
        // But for whether the app itself is looked after, which is nothing of that PC's.
        Check("and starts over, with nothing kept", app.Screen is WelcomeViewModel && Directory.GetFiles(phone.DataFolder).Select(Path.GetFileName).SequenceEqual(["updates"]), string.Join(" ", Directory.GetFiles(phone.DataFolder)));

        // ── Leaving by itself ──
        phone.InView = (await CodeAsync()).ToText();
        await SettleAsync();
        await TapAsync("Scan");
        await UntilAsync(() => app.Screen is OverviewViewModel { HasFigures: true });
        Check("connected again", (await devices.ListAsync()).Count == 1);
        await app.LeaveAsync();
        Check("disconnected from the phone, it is off the PC's list", app.Screen is WelcomeViewModel { Message: "" } && (await devices.ListAsync()).Count == 0);

        // ── Every language fits ──
        foreach (var language in new[] { "de", "fr", "ru", "ja", "zh-Hans" })
        {
            MobileText.Culture = CultureInfo.GetCultureInfo(language);
            _window.Content = new PhoneView { DataContext = app };
            await SettleAsync();
            Shot($"9-welcome-{language}");
        }
        app.Dispose();
        _window.Close();
    }

    // ── The lock, and what the app is made of ────────────────────────────────

    private static async Task LockAsync(FakePhone phone, PhoneViewModel app)
    {
        var settings = (ConnectionViewModel)app.Screen!;
        settings.IsLockOn = true;
        await SettleAsync();
        Check("a lock its owner cannot open is not turned on", !settings.IsLockOn && !app.Store.Lock && phone.Asked == 1, $"{phone.Asked}");
        phone.IsOwner = true;
        settings.IsLockOn = true;
        await SettleAsync();
        Check("one they can open is", settings.IsLockOn && app.Store.Lock && !app.IsLocked);

        app.InFront(false);
        app.InFront(true);
        Check("a look at another app does not lock it", !app.IsLocked);
        var after = PhoneViewModel.LockAfter;
        PhoneViewModel.LockAfter = TimeSpan.FromSeconds(-1);
        phone.IsOwner = false;
        app.InFront(false);
        app.InFront(true);
        PhoneViewModel.LockAfter = after;
        await SettleAsync();
        Check("back after longer, nothing of it is shown to somebody else", app.IsLocked && Named<ContentControl>("Page") is null && Named<Button>("Unlock") is not null);
        Shot("10-locked");
        Check("nor by going back", !app.Back() && app.IsLocked);
        await TapAsync("Unlock");
        Check("nor by asking again", app.IsLocked);
        phone.IsOwner = true;
        await TapAsync("Unlock");
        Check("its owner is back where they were", !app.IsLocked && app.Screen == settings && Named<ContentControl>("Page") is not null);
        using (var again = new PhoneViewModel(phone))
        {
            app.InFront(false);
            phone.IsOwner = false;
            again.InFront(true);
            again.GoFromOutside("alarms?history");
            await SettleAsync();
            Check("the app started anew is locked, and what is behind that counts as seen by nobody", again.IsLocked && NewsWatch.OnScreen.Length == 0, NewsWatch.OnScreen);
            phone.IsOwner = true;
            await again.Unlock.RunAsync();
            await SettleAsync();
            Check("unlocked, it is where the notification led", !again.IsLocked && NewsWatch.OnScreen == "alarms", NewsWatch.OnScreen);
            again.InFront(false);
            app.InFront(true);
        }

        phone.IsOwner = false;
        settings.IsLockOn = false;
        await SettleAsync();
        Check("somebody else does not turn it off", settings.IsLockOn && app.Store.Lock);
        phone.IsOwner = true;
        settings.IsLockOn = false;
        await SettleAsync();
        Check("its owner does", !settings.IsLockOn && !app.Store.Lock);
    }

    private static async Task LicencesAsync(PhoneViewModel app)
    {
        var settings = app.Screen;
        Named<Button>("Licences")?.BringIntoView();
        await TapAsync("Licences");
        Check("the licenses of what is in it", app.Screen is LicencesViewModel { Documents.Count: 4 });
        foreach (var document in ((LicencesViewModel)app.Screen!).Documents)
        {
            await document.Choose.RunAsync();
            await SettleAsync();
            // ⚠️ Laid out line by line as they come on screen: thousands at once would hold a phone up for seconds.
            var drawn = Named<ItemsControl>("Lines")?.GetVisualDescendants().OfType<TextBlock>().Count() ?? 0;
            Check($"{document.Id} is there to read", app.Screen is DocumentViewModel { Lines.Count: > 100 } && drawn is > 10 and < 200, $"{(app.Screen as DocumentViewModel)?.Lines.Count} lines, {drawn} drawn");
            if (document.Id == "notices.txt") Shot("11-licenses");
            app.Back();
        }
        app.Back();
        await SettleAsync();
        Check("and back", app.Screen == settings);
    }

    // ── Help ─────────────────────────────────────────────────────────────────

    private static T? Named<T>(string name) where T : Control => _window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name && c.IsEffectivelyVisible);

    /// <summary>A finger in the middle of it.</summary>
    private static async Task TapAsync(string name)
    {
        await SettleAsync();
        if (Named<Button>(name) is not { } button || button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), _window) is not { } at)
        {
            Check($"{name} is on screen", false);
            throw new InvalidOperationException($"{name} is not on screen, and the rest leads on from it.");
        }
        Check($"{name} is big enough for a finger", button.Bounds is { Width: >= 48, Height: >= 48 }, button.Bounds.ToString());
        _window.MouseDown(at, MouseButton.Left);
        _window.MouseUp(at, MouseButton.Left);
        await SettleAsync();
    }

    private static async Task SettleAsync()
    {
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    internal static async Task UntilAsync(Func<bool> is_)
    {
        for (var i = 0; i < 100 && !is_(); i++) await SettleAsync();
    }

    private static void Shot(string name)
    {
        using var frame = _window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(Shots, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}
