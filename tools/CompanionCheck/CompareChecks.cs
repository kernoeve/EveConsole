extern alias phone;
using EveConsole.Companion;
using EveConsole.Services;
using phone::EveConsole.Mobile;
using static EveConsole.Tools.CompanionCheck.Checks;
using MobileText = phone::EveConsole.Localization.MobileText;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>Letting in a phone that has no camera: the same number on both screens, and the PC's yes.</summary>
internal static class CompareChecks
{
    /// <summary>The PC's window, whose user says what they are told to.</summary>
    private sealed class Window : IDisposable
    {
        private readonly CompanionCompare _compare;
        public ComparingPhone? Shown;
        public Window(CompanionCompare compare) => (_compare = compare).Asked += Show;
        private void Show(ComparingPhone phone) => Shown = phone;
        public void Dispose() => _compare.Asked -= Show;
    }

    public static async Task AskAsync(World w, string here, string serverKey)
    {
        var devices = w.Get<CompanionDevices>();
        var compare = w.Get<CompanionCompare>();
        using var key = new PhoneKey();
        using var strangerKey = new PhoneKey();
        using var window = new Window(compare);
        Check("addresses as they are typed", ComparePairing.AddressOf(" 192.168.1.20 ") == "192.168.1.20:21568" && ComparePairing.AddressOf("pc.example.com:4000") == "pc.example.com:4000"
            && ComparePairing.AddressOf("fd00::1") == "[fd00::1]:21568" && ComparePairing.AddressOf("[fd00::1]:80") == "[fd00::1]:80" && ComparePairing.AddressOf("not one") is null && ComparePairing.AddressOf("") is null);

        await PhoneChecks.RefusedAsync("comparing with no window open for it", CompanionProblem.BadCode, () => ComparePairing.StartAsync(here, key, "Phone", "Test"));
        Check("and nobody is asked", window.Shown is null);

        var secret = await devices.OfferAsync();
        // Somebody who asks and goes no further is in nobody's way.
        await compare.StartAsync(serverKey, "Stranger", "Test", strangerKey.PublicKey, default);
        using (var asked = await ComparePairing.StartAsync(here, key, "Example\nphone", "Android 16"))
        {
            await PhoneChecks.UntilAsync(() => window.Shown is not null);
            Check("both show the same number", asked.Number.Length == 7 && window.Shown?.Number == asked.Number && window.Shown.Name == "Examplephone", $"{asked.Number} {window.Shown}");
            await PhoneChecks.RefusedAsync("another phone in the middle of it", CompanionProblem.TooMany, () => ComparePairing.StartAsync(here, strangerKey, "Stranger", "Test"));
            var waiting = asked.FinishAsync();
            await Task.Delay(200);
            Check("nobody is in before the PC says so", !waiting.IsCompleted && (await devices.ListAsync()).Count == 0);
            Check("a yes lets it in", await compare.AnswerAsync(window.Shown!, secret));
            var server = await waiting;
            Check("with the key it was shown", server.Key == serverKey && server.Info.Addresses.Contains(here), server.ToString());
            using var client = new CompanionClient(server, key);
            Check("and it is a phone like any other", (await client.OverviewAsync(24)).HasCharacters && await devices.LetInByAsync(secret) is { Name: "Examplephone" });
            await client.LeaveAsync();
        }
        await PhoneChecks.RefusedAsync("the window has done its work", CompanionProblem.BadCode, () => ComparePairing.StartAsync(here, key, "Phone", "Test"));

        secret = await devices.OfferAsync();
        using (var asked = await ComparePairing.StartAsync(here, key, "Phone", "Test"))
        {
            await PhoneChecks.UntilAsync(() => window.Shown?.Number == asked.Number);
            using var over = await ComparePairing.StartAsync(here, key, "Phone", "Test");
            await PhoneChecks.UntilAsync(() => window.Shown?.Number == over.Number);
            Check("the same phone may start over, with another number", over.Number != asked.Number, over.Number);
            await PhoneChecks.RefusedAsync("the one before", CompanionProblem.BadCode, () => asked.FinishAsync());
            Check("a no lets nobody in", !await compare.AnswerAsync(window.Shown!, null));
            await PhoneChecks.RefusedAsync("and the phone is told", CompanionProblem.BadCode, () => over.FinishAsync());
        }
        Check("nobody is on the list", (await devices.ListAsync()).Count == 0);
        // Two numbers were told for this code. ⚠️ With no end to them, somebody in between would go on until one is that on the phone.
        for (var i = 3; i <= 5; i++) (await ComparePairing.StartAsync(here, key, "Phone", "Test")).Dispose();
        await PhoneChecks.RefusedAsync("a sixth number for one code", CompanionProblem.BadCode, () => ComparePairing.StartAsync(here, key, "Phone", "Test"));
        await devices.WithdrawAsync(secret);

        secret = await devices.OfferAsync();
        using (var asked = await ComparePairing.StartAsync(here, key, "Phone", "Test"))
        {
            // As when the PC with the window says yes and its signal is lost on the way.
            await devices.LetInAsync(secret, "Phone", "Test", key.PublicKey);
            var server = await asked.FinishAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Check("another code has numbers again, and a yes that was not heard of is found on the list", await devices.ListAsync() is [{ } one] && one.Id == server.DeviceId);
            await devices.RemoveAllAsync();
        }
        secret = await devices.OfferAsync();
        using (var asked = await ComparePairing.StartAsync(here, key, "Phone", "Test"))
        {
            await PhoneChecks.UntilAsync(() => window.Shown?.Number == asked.Number);
            Check("a yes to one that waits no longer lets nobody in", window.Shown!.Until > AppClock.UtcNow.AddMinutes(2)
                && !await compare.AnswerAsync(window.Shown with { Until = AppClock.UtcNow.AddSeconds(-1) }, secret) && (await devices.ListAsync()).Count == 0);
        }
        await devices.WithdrawAsync(secret);
    }

    /// <summary>On the phone's screen.</summary>
    public static async Task TypeAsync(World w, PhoneViewModel app, string here, Func<string, Task> tap, Action<string> shot)
    {
        var devices = w.Get<CompanionDevices>();
        using var window = new Window(w.Get<CompanionCompare>());
        await tap("Type");
        var page = (AddressViewModel)app.Screen!;
        await tap("AddressConnect");
        Check("no address is said to be none", page.Message.Contains(page.Example, StringComparison.Ordinal), page.Message);
        page.Address = here;
        await tap("AddressConnect");
        await ScreenChecks.UntilAsync(() => page.Message.Length > 0);
        Check("a PC that waits for nobody is said to", page.Message == MobileText.NotOffered, page.Message);
        shot("0-address");
        var secret = await devices.OfferAsync();
        await tap("AddressConnect");
        await ScreenChecks.UntilAsync(() => page.HasNumber && window.Shown is not null);
        await ScreenChecks.UntilAsync(() => page.Number == window.Shown?.Number);
        Check("the number is on the phone's screen", page.HasNumber && page.Number == window.Shown?.Number, page.Number);
        shot("0-number");
        await w.Get<CompanionCompare>().AnswerAsync(window.Shown!, null);
        await ScreenChecks.UntilAsync(() => page.Message.Length > 0);
        Check("a no is said, and it can be tried again", page is { HasNumber: false, IsConnecting: false } && page.Message == MobileText.NotLetIn, page.Message);
        await tap("AddressConnect");
        await ScreenChecks.UntilAsync(() => page.HasNumber && page.Number == window.Shown?.Number);
        await w.Get<CompanionCompare>().AnswerAsync(window.Shown!, secret);
        await ScreenChecks.UntilAsync(() => app.Screen is OverviewViewModel { HasFigures: true });
        Check("a yes leads to the Overview", app.Screen is OverviewViewModel { HasFigures: true }, $"{app.Screen}");
        await app.LeaveAsync();
        await tap("Type");
        Check("and back leads back", app.Back() && app.Screen is WelcomeViewModel);
    }
}
