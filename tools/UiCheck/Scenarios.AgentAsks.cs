using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using EveConsole.Agent;
using EveConsole.Views;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  Scenarios: the window that asks the capsuleer about what the agent wants to do (AgentConfirmWindow).
// ─────────────────────────────────────────────────────────────────────────────

static partial class Scenarios
{
    // Guards that only a click on Allow is a yes. A key meant for the game or the chat, the window closed, and no answer in
    // time are each a no; and what is hidden in the words is shown, so nothing is agreed to that couldn't be read.
    private static async Task AgentAsks()
    {
        var asks = Ui.Services.GetRequiredService<AgentService>().Confirmation;
        Check.That(asks.Show is not null, "nothing in the app asks the capsuleer");
        var request = new AgentRequest("The agent wants to set up an alarm that sends outside this app",
            [
                new("Name", "Harness alarm"),
                new("Sends to", "Discord: Harness"),
                new("With this text", "one\u200Btwo\u202Ethree\nfour"),
                new("Watches for", string.Join("\n", Enumerable.Range(1, 60).Select(i => $"line {i}"))),
            ], "It runs until it is turned off.");

        async Task<(Task<string?> Answer, AgentConfirmWindow? Window)> AskAsync(CancellationToken ct = default)
        {
            var answer = asks.RefusalAsync(request, ct);
            await Ui.Expect(() => Ui.Windows.OfType<AgentConfirmWindow>().Any(w => w.IsVisible), "the app did not ask");
            await Ui.Settle();
            return (answer, Ui.Windows.OfType<AgentConfirmWindow>().FirstOrDefault());
        }

        var (allowed, window) = await AskAsync();
        if (window is null) return;
        Ui.Shot(window, "agent-asks");
        var text = Ui.VisibleText(window);
        Check.That(text.Contains("Discord: Harness", StringComparison.Ordinal) && text.Contains("one□two□three\nfour", StringComparison.Ordinal), $"what the window says: {text}");
        Check.That(window.Bounds.Height < 640, $"a long text makes the window {window.Bounds.Height:0} high");
        foreach (var (key, physical, typed) in new[] { (Key.Enter, PhysicalKey.Enter, "\r"), (Key.Space, PhysicalKey.Space, " "), (Key.Escape, PhysicalKey.Escape, "") })
        {
            window.KeyPress(key, RawInputModifiers.None, physical, typed);
            window.KeyRelease(key, RawInputModifiers.None, physical, typed);
        }
        await Ui.Settle();
        Check.That(!allowed.IsCompleted && asks.IsWaiting, "a key answered it");
        await Ui.Click(Ui.Named<Button>(window, "AllowButton"), "Allow");
        Check.That(await Ui.Until(() => allowed.IsCompleted) && await allowed is null && !asks.IsWaiting, "Allow was not a yes");

        (var denied, window) = await AskAsync();
        await Ui.Click(Ui.Named<Button>(window!, "DenyButton"), "Don't allow");
        Check.That(await Ui.Until(() => denied.IsCompleted) && await denied is { } no && no.Contains("they said no", StringComparison.Ordinal), "Don't allow was not a no");

        (var closed, window) = await AskAsync();
        window!.Close();
        Check.That(await Ui.Until(() => closed.IsCompleted) && await closed is not null, "closing the window was not a no");

        var patience = asks.Patience;
        asks.Patience = TimeSpan.FromMilliseconds(300);
        try
        {
            var late = asks.RefusalAsync(request);
            Check.That(await Ui.Until(() => late.IsCompleted) && await late is { } none && none.Contains("got no answer", StringComparison.Ordinal), "no answer in time was not a no");
            Check.That(await Ui.Until(() => !Ui.Windows.OfType<AgentConfirmWindow>().Any()), "the window stays when its time is up");
        }
        finally { asks.Patience = patience; }

        using var stop = new CancellationTokenSource();
        var (stopped, _) = await AskAsync(stop.Token);
        await stop.CancelAsync();
        Check.That(await Ui.Until(() => stopped.IsCompleted) && stopped.IsCanceled, "a stopped turn went on");
        Check.That(await Ui.Until(() => !Ui.Windows.OfType<AgentConfirmWindow>().Any()), "the window stays when the turn is stopped");
    }
}
