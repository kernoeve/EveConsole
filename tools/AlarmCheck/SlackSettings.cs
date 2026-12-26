using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using static EveConsole.Tools.AlarmCheck.Checks;

namespace EveConsole.Tools.AlarmCheck;

/// <summary>
/// Settings → Slack, against a made-up Slack: a token tested and refused, then accepted and its
/// channels listed (the person's own note-to-self among them, other people's messages not);
/// channels and webhooks chosen for each kind of post; a webhook in use refused removal; webhooks
/// added and removed; the page opened again showing what was saved; disconnected.
/// Run on the UI thread of the Scheduler screen's session.
/// </summary>
internal static class SlackSettingsChecks
{
    private const string Good = "xoxp-made-up-good", NoScope = "xoxp-made-up-noscope";

    private static void Equal(string name, string want, string got) => Check(name, want == got, $"want '{want}', got '{got}'");

    private static async Task<bool> Until(Func<bool> done, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(20);
        }
        return true;
    }

    public static void MapSlack()
    {
        static string? Bearer(FakeCall call) =>
            call.Headers.TryGetValue("Authorization", out var a) && a.StartsWith("Bearer ", StringComparison.Ordinal) ? a[7..] : null;

        World.Web.Map("slack.com", HttpMethod.Post, "api/auth.test", call => Bearer(call) is Good or NoScope
            ? FakeResponse.Json(new { ok = true, user = "made-up-user", team = "Made-up team", user_id = "U0MADEUP" })
            : FakeResponse.Json(new { ok = false, error = "invalid_auth" }));
        World.Web.Map("slack.com", HttpMethod.Get, "api/conversations.list", call => Bearer(call) == Good
            ? FakeResponse.Json(new
            {
                ok = true,
                channels = new object[]
                {
                    new { id = "C0GENERAL", name = "general" },
                    new { id = "C0PRIVATE", name = "made-up-ops", is_private = true },
                    new { id = "D0SELF", is_im = true, user = "U0MADEUP" },
                    new { id = "D0OTHER", is_im = true, user = "U0SOMEONE" },
                },
            })
            : FakeResponse.Json(new { ok = false, error = "missing_scope" }));
    }

    public static async Task RunAsync(World w)
    {
        var slack = w.Get<SlackService>();
        var vm = new SlackSettingsViewModel(slack, w.Get<AlarmPoster>());
        Check("slack: the saved webhook listed, nothing connected",
              await Until(() => vm.Webhooks.Count == 1) && !vm.IsConnected && vm.Destinations.Count == 1
              && vm.Destinations[0].Label == string.Format(SettingsText.SlackWebhookLabel, "Made-up channel"),
              string.Join(", ", vm.Destinations.Select(d => d.Label)));

        await vm.TestCommand.Execute().ToTask();
        Equal("slack: Test with no token", SettingsText.SlackEnterTokenFirst, vm.Status);
        await vm.LoadChannelsCommand.Execute().ToTask();
        Equal("slack: Reload Channels with no token", SettingsText.SlackEnterTokenFirst, vm.Status);

        vm.Token = "xoxp-made-up-wrong";
        await vm.TestCommand.Execute().ToTask();
        Check("slack: a token Slack refuses", !vm.IsConnected && !vm.IsBusy && vm.Status == string.Format(SettingsText.SlackFailed, "invalid_auth"), vm.Status);

        vm.Token = NoScope;
        await vm.TestCommand.Execute().ToTask();
        Check("slack: a token that may not list channels says so", vm.IsConnected && vm.Status == string.Format(SettingsText.SlackChannelsFailed, "missing_scope"), vm.Status);

        vm.Token = "  " + Good + " ";
        await vm.TestCommand.Execute().ToTask();
        Check("slack: a good token: connected, its channels listed", vm.IsConnected && slack.Token == Good
              && vm.Status == string.Format(SettingsText.SlackChannelsAvailable, 3), vm.Status);
        Check("slack: the person's own note-to-self first, then public and private by name; nobody else's messages",
              vm.Channels.Select(c => c.Id).SequenceEqual(["D0SELF", "C0GENERAL", "C0PRIVATE"])
              && vm.Channels.Single(c => c.Id == "C0PRIVATE").IsPrivate && vm.Channels.Single(c => c.Id == "D0SELF") is { IsSelfDm: true } self
              && self.Name == SettingsText.SlackNoteToSelf);
        Check("slack: channels and webhooks in one list", vm.Destinations.Select(d => d.Label)
              .SequenceEqual(["#" + SettingsText.SlackNoteToSelf, "#general", "#made-up-ops", string.Format(SettingsText.SlackWebhookLabel, "Made-up channel")]),
              string.Join(", ", vm.Destinations.Select(d => d.Label)));

        // Where each kind of post goes.
        vm.CorpTop10Dest = vm.Destinations.Single(d => d.Id == "C0GENERAL");
        vm.SalePostingDest = vm.Destinations.Single(d => d.IsWebhook);
        Check("slack: the Top 10 to a channel, sale posts to the webhook",
              await Until(() => slack.ChannelId(SlackService.AreaCorpTop10) == "C0GENERAL" && slack.WebhookId(SlackService.AreaSalePosting) == vm.Webhooks[0].Id
                                && slack.ChannelId(SlackService.AreaSalePosting) is null));
        vm.CorpMonthlyChannel = vm.Channels.Single(c => c.Id == "C0PRIVATE");
        Check("slack: the monthly summary to the private channel", await Until(() => slack.ChannelId(SlackService.AreaCorpMonthly) == "C0PRIVATE"));
        vm.CorpMonthlyDest = null;
        Check("slack: and to nothing again", await Until(() => slack.ChannelId(SlackService.AreaCorpMonthly) is null));

        // A webhook something posts through is not removed.
        var hook = vm.Webhooks[0];
        await vm.RemoveWebhookCommand.Execute(hook.Id).ToTask();
        Check("slack: a webhook in use is kept, and says by what", vm.Webhooks.Count == 1
              && vm.WebhookStatus == string.Format(SettingsText.SlackWebhookInUse, hook.Name, SettingsText.SalePosting), vm.WebhookStatus);

        vm.NewWebhookName = "Made-up second";
        vm.NewWebhookUrl = "http://hooks.slack.com/services/made/up/plain";
        await vm.AddWebhookCommand.Execute().ToTask();
        Equal("slack: a webhook not on https refused", SettingsText.SlackWebhookNeedsNameUrl, vm.WebhookStatus);
        vm.NewWebhookUrl = "https://hooks.slack.com/services/made/up/second";
        await vm.AddWebhookCommand.Execute().ToTask();
        Check("slack: a second webhook added, the boxes emptied", vm.Webhooks.Count == 2 && vm.NewWebhookName == "" && vm.NewWebhookUrl == ""
              && vm.WebhookStatus == string.Format(SettingsText.SlackWebhookAdded, "Made-up second") && vm.Destinations.Count == 5, vm.WebhookStatus);
        Check("slack: the choices kept through the rebuild", vm.CorpTop10Dest?.Id == "C0GENERAL" && vm.SalePostingDest?.Id == hook.Id.ToString());
        var second = vm.Webhooks.Single(h => h.Name == "Made-up second");
        await vm.RemoveWebhookCommand.Execute(second.Id).ToTask();
        Check("slack: a webhook nothing uses removed", vm.Webhooks.Count == 1 && vm.WebhookStatus == string.Format(SettingsText.SlackWebhookRemoved, "Made-up second"), vm.WebhookStatus);
        await vm.RemoveWebhookCommand.Execute(999).ToTask();

        // Opened again: what was saved.
        var again = new SlackSettingsViewModel(slack, w.Get<AlarmPoster>());
        Check("slack: opened again, connected, the Top 10's channel shown before the list loads",
              again.IsConnected && again.Token == Good && again.CorpTop10Channel?.Id == "C0GENERAL" && await Until(() => again.SalePostingDest?.Id == hook.Id.ToString()));
        await again.LoadChannelsCommand.Execute().ToTask();
        Check("slack: the list loaded, the choice kept", again.Channels.Count == 3 && again.CorpTop10Channel?.Name == "general" && again.CorpTop10Dest?.Id == "C0GENERAL");
        again.SalePostingDest = null;
        await Until(() => slack.WebhookId(SlackService.AreaSalePosting) is null);

        await again.DisconnectCommand.Execute().ToTask();
        Check("slack: disconnected, the token gone", !again.IsConnected && again.Token == "" && !slack.HasToken && again.Channels.Count == 0
              && again.Status == SettingsText.SlackDisconnected, again.Status);
        Check("slack: the pickers offer no channels once disconnected", again.Destinations.All(d => d.IsWebhook) && again.CorpTop10Dest is null,
              string.Join(", ", again.Destinations.Select(d => d.Label)));
        again.Token = "xoxp-made-up-typed";
        again.Token = "";
        await again.FlushAsync();
        Equal("slack: a token cleared by hand", SettingsText.SlackTokenCleared, again.Status);
        await slack.SetChannelAsync(SlackService.AreaCorpTop10, null);
    }
}
