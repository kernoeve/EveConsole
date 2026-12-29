using System.Reactive.Threading.Tasks;
using System.Text;
using Avalonia;
using Avalonia.Headless;
using ReactiveUI.Avalonia.Reactive;
using EveConsole.Api;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.AlarmCheck.Checks;

namespace EveConsole.Tools.AlarmCheck;

/// <summary>The headless Avalonia app the Scheduler screen runs on.</summary>
public static class SchedulerHeadless
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            .UseReactiveUI(_ => { });
}

/// <summary>
/// The Scheduler screen as it is used: the tasks listed, one opened, edited, put back, saved,
/// run now, previewed, deleted; the questions it asks before throwing edits away, and what it
/// refuses to save; the calendar opening a task; the tasks exported and imported.
/// </summary>
internal static class SchedulerScreenChecks
{
    private static readonly List<string> Posts = [];

    private sealed record Parts(
        IDbContextFactory<EveConsole.Data.AppDbContext> Db, SchedulerService Scheduler, ScheduledBlockRenderer Renderer,
        SlackService Slack, DiscordService Discord, NtfyService Ntfy, CorpActivityService Corp, SalePostingService Sales, AppErrorLogger Errors,
        BatchAddService Batch, ParkComparisonService Parks, OnlineServices Online, SlackPictureSearch Pictures);

    public static async Task RunAsync(World w)
    {
        // A Slack webhook of the screen's own, and the tasks it opens on.
        World.Web.Map("hooks.slack.com", HttpMethod.Post, "services/made/up/screen", call =>
        {
            lock (Posts) Posts.Add(call.Body);
            return FakeResponse.Text("ok");
        });
        SlackSettingsChecks.MapSlack();
        await w.ClearAsync("AlarmAlerts", "ScheduledTasks", "SlackWebhooks", "DiscordWebhooks", "NtfyTopics");
        await w.WithAsync(db =>
        {
            db.SlackWebhooks.Add(new SlackWebhook { Id = 1, Name = "Made-up channel", Url = "https://hooks.slack.com/services/made/up/screen" });
            db.DiscordWebhooks.Add(new DiscordWebhook { Id = 1, Name = "Made-up server", Url = "https://discord.com/api/webhooks/123456/made-up-token" });
            db.NtfyTopics.Add(new NtfyTopic { Id = 1, Name = "Made-up phone", Server = "https://ntfy.example.test", Topic = "made-up-topic", Token = "" });
            db.ScheduledTasks.AddRange(
                new ScheduledTask
                {
                    Name = "Alpha reminder", Kind = ScheduleKind.Weekly, DaysOfWeek = 0b0111110, TimeOfDayMinutes = 9 * 60 + 30, TaskType = ScheduledTaskType.RaiseAlert,
                    Config = new ScheduledTaskConfig { AlertTitle = "Alpha", AlertText = "Check the made-up bays" }.ToJson(),
                },
                new ScheduledTask
                {
                    Name = "Beta tick", Kind = ScheduleKind.Interval, IntervalMinutes = 90, TaskType = ScheduledTaskType.RaiseAlert, Enabled = false,
                    Config = new ScheduledTaskConfig { AlertText = "Tick" }.ToJson(),
                    LastRunUtc = DateTimeOffset.UtcNow.AddHours(-2), LastResult = "made-up result",
                },
                new ScheduledTask
                {
                    Name = "Gamma yearly", Kind = ScheduleKind.Yearly, MonthOfYear = 3, DayOfMonth = 15, TimeOfDayMinutes = 12 * 60, SkipIfMissed = true,
                    TaskType = ScheduledTaskType.SlackPost,
                    Config = new ScheduledTaskConfig { DestinationKind = SlackDestination.KindWebhook, DestinationId = "1", Blocks = [new MessageBlock { Text = "Made-up yearly words" }] }.ToJson(),
                });
        });

        var db = w.Db;
        var parts = new Parts(db, w.Get<SchedulerService>(), w.Get<ScheduledBlockRenderer>(), w.Get<SlackService>(), w.Get<DiscordService>(), w.Get<NtfyService>(),
            w.Get<CorpActivityService>(), w.Get<SalePostingService>(), w.Get<AppErrorLogger>(), w.Get<BatchAddService>(), w.Get<ParkComparisonService>(),
            w.Get<OnlineServices>(), new SlackPictureSearch(new EntityBrowserService(db, w.Get<EsiClient>()), db));

        await HeadlessRun.RunAsync(typeof(SchedulerHeadless), (TimeSpan.FromMinutes(4), async () =>
        {
            try { await ScreenAsync(w, parts); }
            catch (Exception ex) { Fail("the scheduler screen", ex.ToString()); }
            try { await SlackSettingsChecks.RunAsync(w); }
            catch (Exception ex) { Fail("Settings, Slack", ex.ToString()); }
        }));
    }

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

    private static void Equal(string name, string want, string got) => Check(name, want == got, $"want '{want}', got '{got}'");

    private static void Step(string what)
    {
        if (Environment.GetEnvironmentVariable("ALARMCHECK_TRACE") == "1") Console.WriteLine($"  scheduler screen: {what}");
    }

    private static async Task ScreenAsync(World w, Parts p)
    {
        using var vm = new SchedulerViewModel(w.Get<ScheduledTaskStore>(), w.Get<OwnerDirectory>(), p.Scheduler, p.Renderer, p.Slack, p.Discord, p.Ntfy, p.Corp, p.Sales, p.Errors, p.Batch, p.Parks, p.Online, p.Pictures, w.Get<GameData>());
        var asked = new List<string>();
        var answer = false;
        vm.ConfirmDiscard = q => { asked.Add(q); return Task.FromResult(answer); };

        Step("load");
        await vm.LoadAsync();
        Check("scheduler: the tasks by name, counted", vm.Tasks.Select(t => t.Name).SequenceEqual(["Alpha reminder", "Beta tick", "Gamma yearly"])
                                                       && vm.StatusText == string.Format(AlarmsText.TaskCount, 3), vm.StatusText);
        Check("scheduler: last run, and never", vm.Tasks[0].LastRunText == AlarmsText.NeverRun && vm.Tasks[1].LastRunText != AlarmsText.NeverRun
                                                && vm.Tasks[1].LastResult == "made-up result" && !vm.Tasks[1].Enabled);
        Check("scheduler: where a post can go — the Slack and the Discord webhook, and the ntfy topic",
            vm.Destinations.Select(d => d.Label).SequenceEqual([string.Format(AlarmsText.WebhookDestination, "Made-up channel"), string.Format(AlarmsText.DiscordDestination, "Made-up server"),
                                                              string.Format(AlarmsText.NtfyDestination, "Made-up phone")]),
            string.Join(", ", vm.Destinations.Select(d => d.Label)));
        Check("scheduler: nothing open", !vm.HasEditor && !vm.IsDirty && vm.RunLabel == AlarmsText.RunNow);

        // An interval task: in minutes, since 90 is no whole hour.
        Step("open");
        var beta = vm.Tasks.Single(t => t.Name == "Beta tick");
        vm.SelectedTask = beta;
        Check("open: the interval task", await Until(() => vm.EditingId == beta.Id) && vm.IsInterval && vm.IntervalInMinutes && vm.IntervalValue == 90 && !vm.HasClock
                                         && vm.ScheduleHint == AlarmsText.HintInterval && !vm.Enabled && vm.IsRaiseAlert && !vm.CanPreview && !vm.IsDirty);
        vm.IntervalInMinutes = false;   // unticking the other half carries nothing
        Check("open: the radio pair", vm.IntervalInMinutes);

        // Edited, then another task picked: asked first, and a no stays.
        vm.Name = "Beta tick, edited";
        Check("edit: unsaved", vm.IsDirty);
        var alpha = vm.Tasks.Single(t => t.Name == "Alpha reminder");
        vm.SelectedTask = alpha;
        Check("edit: moving away asks, a no stays put", await Until(() => asked.Count == 1) && asked[0] == string.Format(AlarmsText.UnsavedChanges, "Beta tick, edited") + "\n\n" + AlarmsText.DiscardMoveToTask
                                                        && await Until(() => vm.SelectedTask?.Id == beta.Id) && vm.EditingId == beta.Id && vm.Name == "Beta tick, edited");
        await vm.RefreshCommand.Execute().ToTask();
        Check("edit: refreshing asks too", asked.Count == 2 && asked[1].EndsWith(AlarmsText.DiscardRefresh, StringComparison.Ordinal) && vm.Name == "Beta tick, edited");
        await vm.NewCommand.Execute().ToTask();
        Check("edit: so does New", asked.Count == 3 && vm.EditingId == beta.Id);
        await vm.DiscardCommand.Execute().ToTask();
        Check("discard: back to what is saved", vm.StatusText == AlarmsText.StatusDiscarded && vm.Name == "Beta tick" && !vm.IsDirty);
        await vm.DiscardCommand.Execute().ToTask();
        Equal("discard: nothing to put back", AlarmsText.StatusNothingToDiscard, vm.StatusText);

        // The weekly one, opened from the calendar.
        Step("calendar");
        // ⚠️ Past 09:30 on a weekday today's run is owed (it never ran), so it shows at the minute the
        // calendar was drawn: every other run of it keeps its own time.
        var alphaChips = vm.Calendar.MonthCells.SelectMany(c => c.Chips).Where(c => c.Name == "Alpha reminder").ToList();
        var chip = alphaChips.FirstOrDefault(c => c.Time == "09:30") ?? alphaChips.FirstOrDefault();
        Check("calendar: the weekly task on it", chip is not null && alphaChips.All(c => c.IsAlert && (c.Time == "09:30" || c.First <= DateTime.UtcNow)),
            $"{vm.Calendar.MonthCells.Sum(c => c.Chips.Count)}: {string.Join(", ", alphaChips.Select(c => c.Time))}");
        vm.SelectedTabIndex = 1;
        if (chip is not null) await chip.OpenCommand.Execute().ToTask();
        Check("calendar: a run opens its task", await Until(() => vm.EditingId == alpha.Id) && vm.SelectedTabIndex == 0 && vm.IsWeekly && vm.TimeOfDay == "09:30"
                                                && vm.Days.Where(d => d.Selected).Select(d => d.Bit).SequenceEqual([1, 2, 3, 4, 5]) && vm.AlertTitle == "Alpha");

        // The yearly post: its month, its destination, its section.
        var gamma = vm.Tasks.Single(t => t.Name == "Gamma yearly");
        vm.SelectedTask = gamma;
        Check("open: the yearly post", await Until(() => vm.EditingId == gamma.Id) && vm.IsYearly && vm.CanSkipIfMissed && vm.SkipIfMissed && vm.MonthOfYear == AlarmsText.MonthMarch
                                       && vm.DayOfMonth == 15 && vm.Destination?.Label == string.Format(AlarmsText.WebhookDestination, "Made-up channel")
                                       && vm.Blocks.Single().Text == "Made-up yearly words" && vm.CanPreview);
        await vm.PreviewCommand.Execute().ToTask();
        Check("preview: what it would say", vm.HasPreview && vm.PreviewText.Contains("Made-up yearly words", StringComparison.Ordinal)
                                            && vm.StatusText == string.Format(AlarmsText.StatusCharacters, vm.PreviewText.Length), vm.StatusText);
        vm.SkipIfNoDynamicContent = true;
        await vm.PreviewCommand.Execute().ToTask();
        Equal("preview: only fixed words, held back by the switch", AlarmsText.StatusWouldNotPost, vm.StatusText);
        vm.SkipIfNoDynamicContent = false;
        vm.Destination = vm.Destinations.Single(d => d.IsDiscord);
        await vm.PreviewCommand.Execute().ToTask();
        Check("preview: as Discord will show it", vm.PreviewText.Contains("Made-up yearly words", StringComparison.Ordinal));

        // ntfy: how urgent it is, and no markup in what it will say.
        vm.Destination = vm.Destinations.Single(d => d.IsNtfy);
        Check("ntfy: the urgency is offered, the usual one picked, and no mention", vm.IsNtfy && !vm.OffersMention && vm.Priority.Value == AlarmPoster.DefaultPriority);
        vm.Blocks[0].Text = "*Made-up* yearly words";
        await vm.PreviewCommand.Execute().ToTask();
        Equal("preview: as a phone will show it", "Made-up yearly words", vm.PreviewText.Trim());
        vm.Blocks[0].Text = "Made-up yearly words";
        vm.Destination = vm.Destinations.Single(d => d.IsWebhook);

        // The mention: offered on a webhook, and there to tick once Settings has the user's ID.
        Check("mention: offered, but there is no ID yet", vm.OffersMention && !vm.CanMention && !vm.IsNtfy);
        await p.Slack.SetMentionAsync(1, "U0MADEUP1");
        Check("mention: there once Settings has it, the choice of webhook kept", await Until(() => vm.CanMention) && vm.Destination?.IsWebhook == true && vm.Destinations.Count == 3);

        // Run now: posted for real, and stamped as the run.
        Step("run now");
        await vm.RunNowCommand.Execute().ToTask();
        var ran = await w.ReadAsync(db => db.ScheduledTasks.AsNoTracking().SingleAsync(t => t.Id == gamma.Id));
        Check("run now: posted, and counted as the run", Posts.Any(x => x.Contains("Made-up yearly words", StringComparison.Ordinal)) && ran.LastRunUtc is not null
                                                         && ran.LastResult == vm.StatusText && !vm.IsRunning && vm.RunLabel == AlarmsText.RunNow, $"{vm.StatusText} | {Posts.Count}");
        Check("run now: the list shows it", vm.Tasks.Single(t => t.Id == gamma.Id).LastRunText != AlarmsText.NeverRun);

        // Saved with a month changed: the row updated, not added.
        vm.MonthOfYear = AlarmsText.MonthJuly;
        vm.SkipIfMissed = false;
        await vm.SaveCommand.Execute().ToTask();
        var saved = await w.ReadAsync(db => db.ScheduledTasks.AsNoTracking().SingleAsync(t => t.Id == gamma.Id));
        Check("save: the same task changed", vm.StatusText == AlarmsText.StatusSaved && saved.MonthOfYear == 7 && !saved.SkipIfMissed && vm.Tasks.Count == 3 && !vm.IsDirty
                                             && vm.SelectedTask?.Id == gamma.Id, vm.StatusText);

        async Task<ScheduledTaskConfig> Kept() => ScheduledTaskConfig.FromJson((await w.ReadAsync(db => db.ScheduledTasks.AsNoTracking().SingleAsync(t => t.Id == gamma.Id))).Config);
        Check("save: no mention and no urgency unless asked", await Kept() is { MentionMe: false, Priority: null });
        vm.MentionMe = true;
        Check("mention: ticking it is an edit", vm.IsDirty);
        await vm.SaveCommand.Execute().ToTask();
        Check("save: the mention", await Kept() is { MentionMe: true, Priority: null, DestinationKind: SlackDestination.KindWebhook });
        vm.Destination = vm.Destinations.Single(d => d.IsNtfy);
        vm.Priority    = vm.Priorities.Single(x => x.Value == 5);
        await vm.SaveCommand.Execute().ToTask();
        Check("save: to ntfy with its urgency, and the mention let go", await Kept() is { MentionMe: false, Priority: 5, DestinationKind: AlarmDestination.KindNtfy, DestinationId: "1" });
        vm.Destination = vm.Destinations.Single(d => d.IsWebhook);
        vm.MentionMe   = false;
        await vm.SaveCommand.Execute().ToTask();
        await p.Slack.SetMentionAsync(1, "");
        Check("save: back to the webhook", await Kept() is { MentionMe: false, Priority: null, DestinationId: "1" } && await Until(() => !vm.CanMention) && !vm.IsDirty);

        // A new task, refused until it has what it needs.
        Step("new");
        await vm.NewCommand.Execute().ToTask();
        Check("new: an empty weekly post", vm.HasEditor && vm.EditingId == 0 && vm.StatusText == AlarmsText.StatusNewTask && vm.IsWeekly && vm.IsSlackPost && vm.Blocks.Count == 0 && !vm.IsDirty);
        async Task<string> Save() { await vm.SaveCommand.Execute().ToTask(); return vm.StatusText; }
        Equal("refused: no name", AlarmsText.ErrTaskName, await Save());
        vm.Name = "  Delta post  ";
        vm.TimeOfDay = "25:00";
        Equal("refused: no such time", AlarmsText.ErrTimeOfDay, await Save());
        vm.TimeOfDay = "nonsense";
        Equal("refused: not a time", AlarmsText.ErrTimeOfDay, await Save());
        vm.TimeOfDay = "07:05";
        foreach (var d in vm.Days) d.Selected = false;
        Equal("refused: a weekly task on no day", AlarmsText.ErrPickDay, await Save());
        vm.Days[1].Selected = true;
        Equal("refused: a post going nowhere", AlarmsText.ErrPickDestination, await Save());
        vm.Destination = vm.Destinations.Single(d => d.IsWebhook);
        Equal("refused: a post saying nothing", AlarmsText.ErrNothingToSay, await Save());
        await vm.PreviewCommand.Execute().ToTask();
        Equal("preview: no sections", AlarmsText.StatusNoBlocks, vm.StatusText);
        vm.SelectedSectionType = vm.SectionTypes.Single(s => s.Key == MessageBlock.TypeText);
        await vm.AddSectionCommand.Execute().ToTask();
        var heading = vm.Blocks[0].Heading;
        Equal("refused: an empty text section", string.Format(AlarmsText.SectionEmpty, 1, heading), await Save());
        vm.Blocks[0].Text = "First made-up words";

        // Each section that needs something of its own says what, by its number.
        foreach (var type in new[] { MessageBlock.TypeTop10, MessageBlock.TypeSale, MessageBlock.TypeParkCompare, MessageBlock.TypeSystemIndex, MessageBlock.TypeProjects })
        {
            vm.SelectedSectionType = vm.SectionTypes.Single(s => s.Key == type);
            await vm.AddSectionCommand.Execute().ToTask();
            var block = vm.Blocks[^1];
            var said = await Save();
            var want = type switch
            {
                MessageBlock.TypeSale        => string.Format(AlarmsText.SectionNeedsPosting, 2, block.Heading),
                MessageBlock.TypeParkCompare => string.Format(AlarmsText.SectionNeedsJob, 2, block.Heading),
                MessageBlock.TypeSystemIndex => string.Format(AlarmsText.SectionNeedsSystem, 2, block.Heading),
                _ when block.Corp is null    => string.Format(AlarmsText.SectionNeedsCorp, 2, block.Heading),
                MessageBlock.TypeProjects    => string.Format(AlarmsText.SectionNeedsProject, 2, block.Heading),
                _                            => AlarmsText.StatusSaved,
            };
            Check($"refused: a {type} section missing its own part", said == want || (want == AlarmsText.StatusSaved && said != AlarmsText.StatusSaved && said.Contains('2')), $"{said} / {want}");
            if (vm.EditingId != 0) break;   // saved after all: nothing more to refuse
            await vm.RemoveCommand.Execute(block).ToTask();
        }
        Check("sections: the extra ones removed", vm.Blocks.Count == 1);

        // Two sections, moved about.
        vm.SelectedSectionType = vm.SectionTypes.Single(s => s.Key == MessageBlock.TypeText);
        await vm.AddSectionCommand.Execute().ToTask();
        vm.Blocks[1].Text = "Second made-up words";
        await vm.MoveUpCommand.Execute(vm.Blocks[1]).ToTask();
        Check("sections: moved up", vm.Blocks[0].Text == "Second made-up words");
        await vm.MoveUpCommand.Execute(vm.Blocks[0]).ToTask();
        await vm.MoveDownCommand.Execute(vm.Blocks[1]).ToTask();
        Check("sections: nowhere further to go", vm.Blocks[0].Text == "Second made-up words");
        await vm.MoveDownCommand.Execute(vm.Blocks[0]).ToTask();
        Check("sections: moved down", vm.Blocks[0].Text == "First made-up words");
        await vm.PreviewCommand.Execute().ToTask();
        Check("preview: both, in order", vm.PreviewText.IndexOf("First", StringComparison.Ordinal) < vm.PreviewText.IndexOf("Second", StringComparison.Ordinal)
                                         && vm.PreviewText.Contains("Second made-up words", StringComparison.Ordinal));
        Equal("save: saved", AlarmsText.StatusSaved, await Save());
        var delta = await w.ReadAsync(db => db.ScheduledTasks.AsNoTracking().SingleAsync(t => t.Name == "Delta post"));
        Check("save: as entered, the name trimmed", delta is { Kind: ScheduleKind.Weekly, DaysOfWeek: 2, TimeOfDayMinutes: 7 * 60 + 5, TaskType: ScheduledTaskType.SlackPost, Enabled: true }
                                                    && ScheduledTaskConfig.FromJson(delta.Config).Blocks.Count == 2 && vm.EditingId == delta.Id && !vm.IsDirty && vm.SelectedTask?.Id == delta.Id);

        // An alert needs its words; with them, it runs now and raises the alert.
        vm.SelectedTaskType = vm.TaskTypes.Single(t => t.Key == ScheduledTaskType.RaiseAlert);
        vm.AlertText = "   ";
        Equal("refused: an alert with nothing to say", AlarmsText.ErrAlertText, await Save());
        vm.AlertText = "Made-up alert words";
        vm.AlertTitle = "Made-up title";
        await vm.RunNowCommand.Execute().ToTask();
        var alerts = await w.ReadAsync(db => db.AlarmAlerts.AsNoTracking().ToListAsync());
        Check("run now: what is on screen, not what is saved — an alert raised", alerts.Any(a => a.Title == "Made-up title" && a.Body == "Made-up alert words")
                                                                                 && vm.StatusText == AlarmsText.RunAlertRaised, vm.StatusText);
        Check("run now: the edit still unsaved", vm.IsDirty);
        await vm.DiscardCommand.Execute().ToTask();
        Check("discard: the post again", vm.IsSlackPost && !vm.IsDirty);

        // Kinds: each says what happens when the PC was off; the month and year ones may skip a missed run.
        foreach (var kind in vm.Kinds)
        {
            vm.SelectedKind = kind;
            Check($"kinds: {kind.Key} hint", vm.ScheduleHint.Length > 0 && vm.CanSkipIfMissed == (kind.Key is ScheduleKind.Monthly or ScheduleKind.Yearly));
        }
        vm.SelectedKind = vm.Kinds.Single(k => k.Key == ScheduleKind.Monthly);
        vm.DayOfMonth = 40;
        vm.SkipIfMissed = true;
        Check("kinds: a day of the month kept to a month", vm.DayOfMonth == 31);
        vm.SelectedKind = vm.Kinds.Single(k => k.Key == ScheduleKind.Interval);
        vm.IntervalValue = 0;
        vm.IntervalInHours = true;
        Check("kinds: an interval of at least one", vm.IntervalValue == 1);
        Equal("save: as an interval", AlarmsText.StatusSaved, await Save());
        var hourly = await w.ReadAsync(db => db.ScheduledTasks.AsNoTracking().SingleAsync(t => t.Id == delta.Id));
        Check("save: an hour, no skipping where it is not offered", hourly is { Kind: ScheduleKind.Interval, IntervalMinutes: 60, SkipIfMissed: false });

        // Export, and import: the same again adds nothing; one deleted comes back switched off.
        Step("export");
        using var file = new MemoryStream();
        await vm.ExportAsync(file);
        Equal("export: every task", string.Format(AlarmsText.StatusTasksExported, 4), vm.StatusText);
        file.Position = 0;
        await vm.ImportAsync(new MemoryStream(file.ToArray()));
        Equal("import: nothing new twice", string.Format(AlarmsText.StatusTasksImported, 0, 4), vm.StatusText);
        await vm.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes("not an export")));
        Equal("import: not an export", AlarmsText.ErrNotATasksExport, vm.StatusText);

        // Delete: asked even with no edits; a no keeps it.
        Step("delete");
        answer = false;
        var before = asked.Count;
        await vm.DeleteCommand.Execute().ToTask();
        Check("delete: asked, and a no keeps it", asked.Count == before + 1 && asked[^1] == string.Format(AlarmsText.ConfirmDeleteTask, "Delta post") && vm.Tasks.Any(t => t.Id == delta.Id));
        answer = true;
        await vm.DeleteCommand.Execute().ToTask();
        Check("delete: gone", vm.StatusText == AlarmsText.StatusDeleted && !vm.HasEditor && vm.EditingId == 0 && vm.Tasks.All(t => t.Id != delta.Id));

        // The webhook made again under a new number: an import finds it by its name, and comes in off.
        await w.WithAsync(db =>
        {
            db.SlackWebhooks.Remove(db.SlackWebhooks.Single(h => h.Id == 1));
            db.SlackWebhooks.Add(new SlackWebhook { Id = 7, Name = "Made-up channel", Url = "https://hooks.slack.com/services/made/up/screen" });
        });
        await vm.ReloadAsync();
        await vm.ImportAsync(new MemoryStream(file.ToArray()));
        // The yearly post here still names the old webhook; the one imported names the new, so it comes in beside it.
        Equal("import: the one deleted comes back, and the post whose webhook moved", string.Format(AlarmsText.StatusTasksImported, 2, 2), vm.StatusText);
        var back = await w.ReadAsync(db => db.ScheduledTasks.AsNoTracking().SingleAsync(t => t.Name == "Delta post"));
        var backCfg = ScheduledTaskConfig.FromJson(back.Config);
        Check("import: switched off, its webhook found by name", !back.Enabled && backCfg.DestinationKind == SlackDestination.KindWebhook && backCfg.DestinationId == "7",
            $"{back.Enabled} {backCfg.DestinationKind} {backCfg.DestinationId}");

        // A new task never saved: Discard and Delete just close it, nothing asked.
        before = asked.Count;
        await vm.NewCommand.Execute().ToTask();
        vm.Name = "Never saved";
        await vm.DiscardCommand.Execute().ToTask();
        Check("discard: a task never saved closes", !vm.HasEditor && vm.StatusText == AlarmsText.StatusDiscarded);
        await vm.NewCommand.Execute().ToTask();
        await vm.DeleteCommand.Execute().ToTask();
        Check("delete: an empty new task closes unasked", !vm.HasEditor && asked.Count == before);

        // The task list follows the scheduler: a run elsewhere shows without Refresh.
        vm.SelectedTask = vm.Tasks.Single(t => t.Name == "Alpha reminder");
        await Until(() => vm.HasEditor);
        await w.WithAsync(db => db.ScheduledTasks.Single(t => t.Name == "Alpha reminder").LastResult = "ran elsewhere");
        await p.Scheduler.RunOneAsync(new ScheduledTask { TaskType = ScheduledTaskType.RaiseAlert, Config = new ScheduledTaskConfig { AlertText = "x" }.ToJson() }, DateTime.UtcNow);
        await vm.RefreshCommand.Execute().ToTask();
        Check("refresh: read again, the open task kept", vm.Tasks.Single(t => t.Name == "Alpha reminder").LastResult == "ran elsewhere" && vm.SelectedTask?.Name == "Alpha reminder" && vm.HasEditor);
    }
}
