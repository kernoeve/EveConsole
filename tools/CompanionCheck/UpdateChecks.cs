extern alias phone;
using EveConsole.Services;
using phone::EveConsole.Mobile;
using static EveConsole.Tools.CompanionCheck.Checks;
using MobileText = phone::EveConsole.Localization.MobileText;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>That there is a newer phone app. ⚠️ GitHub itself is never asked from here.</summary>
internal static class UpdateChecks
{
    private const string With = """[{"name":"EveConsole-win-Setup.exe"},{"name":"EveConsole-android.apk"}]""", Without = """[{"name":"EveConsole-win-Setup.exe"}]""";
    private static int _asked;
    private static Func<string> _answer = () => Release("0.0.1", With);

    private static string Release(string version, string assets) => $$"""{"tag_name":"v{{version}}","assets":{{assets}}}""";

    /// <summary>Before there is an app.</summary>
    public static void StandIn() => AppUpdates.Ask = () => { _asked++; return Task.FromResult(_answer()); };

    public static async Task RunAsync(ScreenChecks.FakePhone phone, PhoneViewModel app, Func<string, Task> tap, Func<Task> settle, Action<string> shot)
    {
        var updates = app.Updates;
        async Task AskAsync(string version, string assets)
        {
            _answer = () => Release(version, assets);
            app.Store.Keep(app.Store.Updates() with { Asked = AppClock.UtcNow.AddDays(-2) });
            await updates.LookAsync();
        }

        Check("an app that is opened asks whether there is a newer one, and once", _asked == 1 && app.Store.Updates() is { Asked: not null, Found: "0.0.1" }, $"{_asked} {app.Store.Updates()}");
        app.InFront(false);
        app.InFront(true);
        await updates.LookAsync();
        Check("not again the same day", _asked == 1, $"{_asked}");
        Check("an older one is no news", updates is { IsOut: false, IsNews: false });

        await AskAsync("99.1.0", Without);
        Check("nor is a release this app is not in", _asked == 2 && !updates.IsOut);
        foreach (var odd in new[] { "[]", "{}", """{"tag_name":7,"assets":[]}""", """{"tag_name":"next","assets":[{"name":"EveConsole-android.apk"}]}""", """{"tag_name":"v99.1.0","assets":[3,{}]}""" })
            Check($"nor is an answer like {odd}", AppUpdates.Read(odd) is null);

        await AskAsync("99.1.0", With);
        app.ShowHome();
        await settle();
        Check("a newer one is", updates is { IsOut: true, IsNews: true } && updates.Text == string.Format(MobileText.UpdateOut, "99.1.0"), updates.Text);
        shot("8-update");
        await tap("UpdateNow");
        Check("it is downloaded in the browser, from the project's own page", phone.Opened is [{ AbsoluteUri: "https://github.com/kernoeve/EveConsole/releases/download/v99.1.0/EveConsole-android.apk" }], string.Join(" ", phone.Opened));
        phone.HasBrowser = false;
        var trying = updates.Download.RunAsync();
        Check("without a browser it says where it is", app.Question?.Contains("/releases/tag/v99.1.0", StringComparison.Ordinal) == true, app.Question ?? "");
        app.Back();
        await trying;
        phone.HasBrowser = true;

        await tap("UpdateLater");
        Check("put away, it is off the Overview", updates is { IsOut: true, IsNews: false });
        app.ShowConnection();
        await settle();
        await tap("UpdateGet");
        shot("8-update-settings");
        Check("and still to be had in the settings", phone.Opened.Count == 3, $"{phone.Opened.Count}");
        await AskAsync("99.2.0", With);
        Check("until one that is newer still", updates.IsNews);

        var asked = _asked;
        updates.IsOn = false;
        await AskAsync("99.3.0", With);
        Check("turned off, it asks nobody and says nothing", _asked == asked && updates is { IsOn: false, IsOut: false, IsNews: false }, $"{_asked - asked}");
        updates.IsOn = true;
        await ScreenChecks.UntilAsync(() => _asked == asked + 1 && updates.Text.Contains("99.3.0", StringComparison.Ordinal));
        Check("turned on, it asks at once", _asked == asked + 1 && updates.IsNews, $"{_asked - asked}");

        var was = AppUpdates.Current;
        AppUpdates.Current = new(99, 3, 0);
        Check("once it is installed there is none", !updates.IsOut);
        AppUpdates.Current = was;

        _answer = () => throw new HttpRequestException("no way there");
        app.Store.Keep(app.Store.Updates() with { Asked = null });
        await updates.LookAsync();
        await updates.LookAsync();
        Check("without a way there it says nothing, and does not go on trying", _asked == asked + 2 && updates.IsOut, $"{_asked - asked}");
        app.Store.Keep(new UpdateState(Asked: AppClock.UtcNow));
        app.Back();
        await settle();
    }
}
