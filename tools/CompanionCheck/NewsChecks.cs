extern alias phone;
using System.Diagnostics;
using System.Text.Json;
using EveConsole.Companion;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Online;
using Microsoft.EntityFrameworkCore;
using phone::EveConsole.Mobile;
using static EveConsole.Tools.CompanionCheck.Checks;
using MobileText = phone::EveConsole.Localization.MobileText;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>What a phone is told of without being asked: from the PC's side, and as its owner sets and gets it.</summary>
internal static class NewsChecks
{
    private static readonly NotifyWishes Both = new(true, true);

    internal static Task FireAsync(World w, string title, AlarmAck? ack = null) => w.Get<ClientSignals>().PublishAsync(JsonSerializer.Serialize(
        new AlarmSignal { Kind = AlarmSignal.SignalKind, AlarmId = 7, Name = "Example", PhoneTitle = title, PhoneBody = "what it is about", ScopeKey = ack?.ScopeKey, Episode = ack?.Episode, SnoozeMinutes = ack?.SnoozeMinutes ?? 0 }));

    /// <summary>An alarm whose only action is to leave an alert, as the PC goes about it.</summary>
    internal static Task AlertAsync(World w, string title) => w.Get<AlarmActionRunner>().RunAsync(new Alarm { Id = 8, Name = "Example" }, [new AlarmAction { AlarmId = 8, Kind = AlarmActionKind.Alert, ConfigJson = "{}" }],
        new AlarmEvent { Id = 1, AlarmId = 8, FiredAt = AppClock.UtcNow, Summary = title, MatchCount = 1 }, [], (title, "one Rifter"));

    /// <summary>The questions and answers themselves.</summary>
    public static async Task AskAsync(World w, CompanionClient phone)
    {
        var first = await phone.NewsAsync(null, Both);
        Check("a phone new to it is told at once where it stands, and nothing of before", first.Items.Count == 0 && first.Next.Length > 10, first.Next);

        var waiting = phone.NewsAsync(first.Next, Both);
        Check("while one question is open the others are answered", (await phone.OverviewAsync(24)).HasCharacters && !waiting.IsCompleted);
        await FireAsync(w, "Undocked");
        var told = await waiting;
        Check("an alarm reaches it the moment it goes off", told.Items is [{ Kind: NewsKinds.Alarm, Title: "Undocked", Text: "what it is about", Opens: "alarms?history", Answer: null }], string.Join(" | ", told.Items));
        Check("a phone that was away is told when it is back", (await phone.NewsAsync(first.Next, Both)).Items.Count == 1);

        var none = phone.NewsAsync(told.Next, new(Messages: true));
        await FireAsync(w, "Not wanted");
        await Task.Delay(300);
        Check("one that wants no alarms is not told of any", !none.IsCompleted);

        // An alarm with no action for the phones.
        var here  = none.IsCompleted ? told.Next : (await phone.NewsAsync(null, Both)).Next;
        var some  = phone.NewsAsync(here, new(Alarms: true));
        await AlertAsync(w, "An order came in");
        await Task.Delay(300);
        Check("a phone that wants only the alarms meant for it is not told of another", !some.IsCompleted);
        Check("one that wants every alarm is", (await phone.NewsAsync(here, new(AllAlarms: true))).Items is [{ Kind: NewsKinds.Alarm, Title: "An order came in", Text: "one Rifter", Opens: "alarms?history" }]);
        await FireAsync(w, "Meant for the phones");
        Check("and of those meant for the phones as well", (await phone.NewsAsync(here, new(AllAlarms: true))).Items is [_, { Title: "Meant for the phones" }]);

        // The stages of one situation.
        var ack = new AlarmAck(7, "example", "one", 30);
        await FireAsync(w, "First call", ack);
        await FireAsync(w, "Second call", ack);
        await PhoneChecks.UntilAsync(() => w.Get<CompanionNews>().Newest?.Title == "Second call");
        var staged = await phone.NewsAsync(told.Next, new(Alarms: true));
        Check("a later stage takes the earlier one's place, and can be answered", staged.Items is [{ Title: "Not wanted" }, { Title: "Meant for the phones" }, { Title: "Second call", Answer.Length: > 0 }], string.Join(" | ", staged.Items));
        await phone.AnswerNewsAsync(staged.Items[^1].Id);
        await using (var db = await w.OpenAsync())
            Check("answered on the phone, it is quiet on every PC", await db.AlarmSnoozes.AsNoTracking().AnyAsync(s => s.AlarmId == 7 && s.ScopeKey == "example" && s.Episode == "one"));
        await PhoneChecks.RefusedAsync("answering it twice", CompanionProblem.Gone, () => phone.AnswerNewsAsync(staged.Items[^1].Id));

        await SeenToAsync(w, phone);

        // Its last answer was from another PC, whose clock is two minutes ahead of this one's.
        var ahead = AppClock.UtcNow.AddMinutes(2).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var later = phone.NewsAsync(ahead, Both);
        await Task.Delay(300);
        await FireAsync(w, "By a slower clock");
        Check("it is told by a PC whose clock is behind, too", (await later.WaitAsync(TimeSpan.FromSeconds(5))).Items is [{ Title: "By a slower clock" }]);
        Check("and a phone that asks the first time after that is still told nothing of before", (await phone.NewsAsync(null, Both)).Items.Count == 0);

        var older = phone.NewsAsync(staged.Next, new(Messages: true));
        await Task.Delay(300);
        var newer = phone.NewsAsync(staged.Next, new(Messages: true));
        await PhoneChecks.RefusedAsync("the question before, when it asks another", CompanionProblem.Unreachable, async () => await older.WaitAsync(TimeSpan.FromSeconds(5)));
        Check("which stays open", !newer.IsCompleted);

        using var gone = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        try { await phone.NewsAsync(staged.Next, new(Messages: true), gone.Token); Check("it can stop asking", false); }
        catch (OperationCanceledException) { Check("it can stop asking", true); }
    }

    /// <summary>What was seen to on the PC is news no more.</summary>
    private static async Task SeenToAsync(World w, CompanionClient phone)
    {
        var all    = new NotifyWishes(AllAlarms: true);
        var before = (await phone.NewsAsync(null, all)).Next;
        await AlertAsync(w, "Seen on the PC");
        var told = await phone.NewsAsync(before, all);
        var id   = told.Items is [{ Title: "Seen on the PC" } item] ? item.Id : "";
        Check("an alarm that left an alert is told, and nothing is over", id.Length > 0 && told.Over is null, string.Join(" | ", told.Items));
        async Task DismissAsync(Func<long, Task> dismiss)
        {
            await using var db = await w.OpenAsync();
            await dismiss(await db.AlarmAlerts.Where(a => a.Title == "Seen on the PC" && !a.Dismissed).Select(a => a.Id).FirstAsync());
        }
        var open = phone.NewsAsync(told.Next, all);
        await Task.Delay(200);
        await DismissAsync(a => w.Get<OverviewData>().DismissAlarmAlertAsync(a));
        var over = await open.WaitAsync(TimeSpan.FromSeconds(5));
        Check("the alert put away on the PC, the phone hears of it at once", over is { Items: [], Over: [var gone] } && gone == id, string.Join(" ", over.Over ?? []));
        Check("one that was away is not told of it any more", await phone.NewsAsync(before, all) is { Items: [] });
        await AlertAsync(w, "Seen on the PC");
        await DismissAsync(a => w.Get<AlarmStore>().DismissAlertAsync(a));
        Check("the same from the alarms' own screen", await phone.NewsAsync(over.Next, all) is { Items: [], Over: [_] });

        var runner = w.Get<AlarmActionRunner>();
        var one    = new AlarmAck(7, "seen-to", "one", 30);
        var place  = (await phone.NewsAsync(null, all)).Next;
        await FireAsync(w, "Wake up", one);
        var call = await phone.NewsAsync(place, all);
        await runner.AcknowledgeAsync(one);
        var quiet = await phone.NewsAsync(call.Next, all);
        Check("acknowledged on the PC, a wake-up call is over on the phone", call.Items is [var ringing] && quiet is { Items: [], Over: [var o] } && o == ringing.Id, string.Join(" ", quiet.Over ?? []));
        await PhoneChecks.RefusedAsync("answering it then", CompanionProblem.Gone, () => phone.AnswerNewsAsync(call.Items[0].Id));

        var two = one with { Episode = "two" };
        await FireAsync(w, "Wake up again", two);
        Check("when it goes off again, that comes after what is over", await phone.NewsAsync(call.Next, all) is { Items: [{ Title: "Wake up again" }], Over: [_] });
        var again = (await phone.NewsAsync(null, all)).Next;
        await AlarmsOver.SayAsync(w.Get<ClientSignals>(), one.AlarmId, one.ScopeKey, one.Episode);
        await FireAsync(w, "After it");
        Check("a late word about the time before ends nothing", await phone.NewsAsync(again, all) is { Items: [{ Title: "After it" }], Over: null });
        await runner.AcknowledgeAsync(two);

        var messages = phone.NewsAsync((await phone.NewsAsync(null, all)).Next, new(Messages: true));
        await AlertAsync(w, "Seen on the PC");
        await DismissAsync(a => w.Get<OverviewData>().DismissAlarmAlertAsync(a));
        await Task.Delay(300);
        Check("one that wants no alarms is not woken by the end of one", !messages.IsCompleted);
    }

    internal static async Task JobAsync(World w, int id)
    {
        await using var db = await w.OpenAsync();
        db.EsiIndustryJobs.Add(new IndustryJob { JobId = id, OwnerType = "character", OwnerId = World.Pilot, InstallerId = World.Pilot, ActivityId = 1, Status = "ready", StartDate = AppClock.UtcNow.AddDays(-1), EndDate = AppClock.UtcNow.AddHours(-1) });
        await db.SaveChangesAsync();
    }

    /// <summary>These, or every one that waits.</summary>
    internal static async Task DeliverAsync(World w, params int[] ids)
    {
        await using var db = await w.OpenAsync();
        await db.EsiIndustryJobs.Where(j => ids.Length > 0 ? ids.Contains(j.JobId) : j.Status == "ready" || j.Status == "active").ExecuteDeleteAsync();
    }

    /// <summary>What comes up on the Overview by itself.</summary>
    public static async Task AlertsAsync(World w, CompanionClient phone)
    {
        var alerts = w.Get<CompanionAlerts>();
        var prefs  = w.Get<AppPreferencesService>();
        var want   = new NotifyWishes(Alerts: true);
        const string Jobs = "overview:jobs-ready", Attack = "overview:structure-Attacked:1099000000001";
        Task JobAsync(int id) => NewsChecks.JobAsync(w, id);
        Task DeliverAsync(params int[] ids) => NewsChecks.DeliverAsync(w, ids);
        const int First = 990_000_001, Second = 990_000_002;

        // The made-up ones wait to be delivered too: out of the way for as long as this counts them.
        async Task SetAsideAsync(string from, string to)
        {
            await using var db = await w.OpenAsync();
            await db.EsiIndustryJobs.Where(j => j.Status == from).ExecuteUpdateAsync(j => j.SetProperty(x => x.Status, to));
        }
        await SetAsideAsync("ready", "ready-aside");
        await SetAsideAsync("active", "active-aside");

        await JobAsync(First);
        await prefs.SetAsync(CompanionAlerts.Key, null);
        Check("what is there when it begins is no news", await alerts.LookAsync() is { There: [], Over: [] });
        await DeliverAsync(First);
        Check("nor is its end", await alerts.LookAsync() is { There: [], Over: [] });
        await JobAsync(First);
        var one = await alerts.LookAsync();
        Check("a job that has finished since is", one.There is [{ IsNew: true, Item: { Id: Jobs, Kind: NewsKinds.Alert, Title.Length: > 0, Opens: "jobs", Answer: null } }], string.Join(" | ", one.There));
        var still = await alerts.LookAsync();
        Check("and only once", still.There is [{ IsNew: false }] && still.There[0].Item.At == one.There[0].Item.At);
        await JobAsync(Second);
        var two = await alerts.LookAsync();
        Check("one more is news again", two.There is [{ IsNew: true, Item.Id: Jobs }] && two.There[0].Item.Text != one.There[0].Item.Text, string.Join(" | ", two.There));
        await DeliverAsync(Second);
        var fewer = await alerts.LookAsync();
        Check("one fewer is none, and says how many are left", fewer is { There: [{ IsNew: false }], Over: [] } && fewer.There[0].Item.Text == one.There[0].Item.Text);

        // As the phones get it: from this PC, then from another on the database.
        CompanionNews Pc() => new(w.Get<ClientSignals>(), w.Get<EveConsole.Services.Jabber.JabberService>(), w.Get<EveConsole.Services.Irc.IrcService>(), w.Get<EveChatService>(),
            w.Get<EveConsole.Services.Messages.DirectMessagesService>(), w.Get<AlarmActionRunner>(), alerts, w.Get<AppErrorLogger>()) { LookEvery = TimeSpan.FromMilliseconds(100) };
        var (here, there, wait) = (Pc(), Pc(), TimeSpan.FromSeconds(10));
        var place = (await here.SinceAsync(null, want, wait, default)).Next;
        var open  = here.SinceAsync(place, want, wait, default);
        await Task.Delay(400);
        Check("a phone is not told of what came before it asked", !open.IsCompleted);
        await JobAsync(Second);
        var told = await open;
        Check("and of the next at once", told is { Items: [{ Id: Jobs }], Over: null }, string.Join(" | ", told.Items));
        open = there.SinceAsync(told.Next, want, TimeSpan.FromSeconds(1), default);
        Check("another PC does not tell it again", await open is { Items: [], Over: null });
        var late = await there.SinceAsync(place, want, wait, default);
        Check("but tells one that has not heard of it", late.Items is [{ Id: Jobs }], string.Join(" | ", late.Items));
        var others = here.SinceAsync(told.Next, Both, TimeSpan.FromSeconds(1), default);
        await DeliverAsync(First, Second);
        var over = await there.SinceAsync(told.Next, want, wait, default);
        Check("with the jobs delivered it is taken back", over is { Items: [], Over: [Jobs] }, string.Join(" ", over.Over ?? []));
        Check("by either PC, whichever saw it first", await here.SinceAsync(told.Next, want, wait, default) is { Items: [], Over: [Jobs] });
        await Task.Delay(300);
        Check("and once", await there.SinceAsync(over.Next, want, TimeSpan.FromSeconds(1), default) is { Items: [], Over: null } && await here.SinceAsync(over.Next, want, TimeSpan.FromSeconds(1), default) is { Items: [], Over: null });
        Check("which is nothing to a phone that wants no alerts", await others is { Items: [], Over: null });

        var began = (await phone.NewsAsync(null, want with { Alerts = false })).Next;
        await JobAsync(First);
        Check("a phone gets it by asking for it", (await phone.NewsAsync(began, want).WaitAsync(TimeSpan.FromSeconds(10))).Items is [{ Id: Jobs, Kind: NewsKinds.Alert }]);
        await DeliverAsync(First);
        await SetAsideAsync("ready-aside", "ready");
        await SetAsideAsync("active-aside", "active");

        // What happens one after the other to one thing.
        await using (var db = await w.OpenAsync())
        {
            await db.Corporations.Where(c => c.StructureAlerts).ExecuteUpdateAsync(c => c.SetProperty(x => x.StructureAlerts, false));
            db.Corporations.Add(new Corporation { Id = 98_099_001, Name = "Example Holding", StructureAlerts = true });
            db.EsiCorpStructures.Add(new CorpStructure { StructureId = 1_099_000_000_001, CorporationId = 98_099_001, Name = "Example Keep", TypeId = 35832, SystemId = 30_000_142 });
            await db.SaveChangesAsync();
        }
        async Task NoteAsync(long id, string type)
        {
            await using var db = await w.OpenAsync();
            db.EsiNotifications.Add(new CharacterNotification { CharacterId = World.Pilot, NotificationId = id, Type = type, Timestamp = AppClock.UtcNow.AddSeconds(id - 880_000_010), Text = "structureID: 1099000000001\nshieldPercentage: 50.0\n" });
            await db.SaveChangesAsync();
        }
        await alerts.LookAsync();
        await NoteAsync(880_000_001, "StructureUnderAttack");
        var hit = await alerts.LookAsync();
        Check("a structure under attack is news", hit.There.Any(f => f is { IsNew: true, Item: { Id: Attack, Opens: "structures" } }), string.Join(" | ", hit.There));
        await NoteAsync(880_000_002, "StructureUnderAttack");
        Check("a second word of the same attack is not", (await alerts.LookAsync()).There.All(f => !f.IsNew));
        await NoteAsync(880_000_003, "StructureLostShields");
        Check("its shields gone is", (await alerts.LookAsync()).There.Any(f => f is { IsNew: true, Item.Id: Attack }));

        // What cannot be looked up is not over.
        await using (var db = await w.OpenAsync())
        {
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "EsiCorpStructures" RENAME TO "EsiCorpStructuresAway" """);
            var without = await alerts.LookAsync();
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "EsiCorpStructuresAway" RENAME TO "EsiCorpStructures" """);
            Check("one that cannot be looked up is not taken back", without.There.All(f => f.Item.Id != Attack) && without.Over.All(o => o.Id != Attack));
            Check("and is no news when it can", (await alerts.LookAsync()).There.Any(f => f is { IsNew: false, Item.Id: Attack }));
            await db.AppErrors.Where(x => x.Source == nameof(OverviewAlerts)).ExecuteDeleteAsync();
        }
        await prefs.SetAsync(CompanionAlerts.Key, "{}");
        Check("what another version kept is begun anew", await alerts.LookAsync() is { There: [], Over: [] });
    }

    /// <summary>With the server turned off, or the phone off the list, in the middle of a question.</summary>
    public static async Task CutOffAsync(CompanionClient phone, Func<Task> cut, CompanionProblem want)
    {
        var place   = await phone.NewsAsync(null, Both);
        var waiting = phone.NewsAsync(place.Next, Both);
        await Task.Delay(300);
        var took = Stopwatch.StartNew();
        await cut();
        await PhoneChecks.RefusedAsync("a question left open then", want, async () => await waiting);
        Check("which holds up nothing", took.Elapsed < TimeSpan.FromSeconds(8), took.Elapsed.ToString());
    }

    /// <summary>The phone's own part, as its system runs it.</summary>
    public static async Task WatchAsync(World w, ScreenChecks.FakePhone phone, PhoneViewModel app, ChatChannel hall, OnlineCharacter ann, OnlineCharacter me)
    {
        var store = app.Store;
        store.Keep(Both);
        store.ForgetPlace();
        using var stop  = new CancellationTokenSource();
        using var watch = new NewsWatch(phone, store) { Waits = [TimeSpan.FromMilliseconds(200)] };
        var running = Task.Run(() => watch.RunAsync(stop.Token));
        await ScreenChecks.UntilAsync(() => store.Place() is not null);

        app.ShowHome();
        w.Online.Say(hall.Id, ann, "nothing for anybody in particular");
        w.Online.Say(hall.Id, ann, $"<@{me.Id}> are you **there**?");
        await ScreenChecks.UntilAsync(() => !phone.Told.IsEmpty);
        var room = $"chat/eve-room|{EveChatService.IdOf(OnlineServer.EveConsole.Address)}|{hall.Id}";
        Check("being named in a channel is told, and nothing else said there", phone.Told.ToArray() is [{ Kind: NewsKinds.Message, Title: "#hall" } m] && m.Text == $"{ann.Name}: @{me.Name} are you there?" && m.Opens == room, string.Join(" | ", phone.Told));
        phone.Told.Clear();

        w.Online.Say(w.Online.AddDirect(ann), ann, "a second word");
        await ScreenChecks.UntilAsync(() => !phone.Told.IsEmpty);
        var direct = phone.Told.TryPeek(out var d) ? d : null;
        Check("so is a message to them", phone.Told.Count == 1 && direct is { Title: "Example Ann", Text: "a second word", Opens: ['c', 'h', 'a', 't', '/', ..] }, string.Join(" | ", phone.Told));
        phone.Told.Clear();

        // What a tap on it does.
        app.GoFromOutside(direct?.Opens ?? "");
        await ScreenChecks.LoadedAsync((ScreenViewModel)app.Screen!);
        Check("which a tap leads to, and back leads home", app.Screen is ScreenViewModel { Screen: "chat", Title: "Example Ann" } && app.Back() && app.Screen is OverviewViewModel, $"{app.Screen}");

        // Read where it was said, or being read.
        app.GoFromOutside(room);
        await ScreenChecks.LoadedAsync((ScreenViewModel)app.Screen!);
        w.Online.Say(hall.Id, ann, $"<@{me.Id}> hello again");
        // Until the PC has it for the phones, however long that takes, and then as long as a phone would need to be told.
        await ScreenChecks.UntilAsync(() => w.Get<CompanionNews>().Newest?.Text.EndsWith("hello again", StringComparison.Ordinal) == true);
        await Task.Delay(500);
        Check("nobody is told of what they are looking at", phone.Told.IsEmpty, string.Join(" | ", phone.Told));
        app.ShowHome();

        watch.Again();
        await FireAsync(w, "After another network");
        await ScreenChecks.UntilAsync(() => !phone.Told.IsEmpty);
        Check("on another network it goes on from where it was", phone.Told.ToArray() is [{ Title: "After another network" }], string.Join(" | ", phone.Told));
        phone.Told.Clear();
        var call = new AlarmAck(7, "watched", "one", 30);
        await FireAsync(w, "Wake up", call);
        await ScreenChecks.UntilAsync(() => !phone.Told.IsEmpty);
        Check("nothing is taken back that nobody has seen to", phone.TakenBack.IsEmpty);
        await w.Get<AlarmActionRunner>().AcknowledgeAsync(call);
        await ScreenChecks.UntilAsync(() => !phone.TakenBack.IsEmpty);
        Check("acknowledged on the PC, the notification goes from the phone", phone.Told.TryPeek(out var rang) && phone.TakenBack.ToArray() is [var taken] && taken == rang.Id, string.Join(" ", phone.TakenBack));
        phone.Told.Clear();
        app.GoFromOutside("alarms?history");
        var alarms = (ScreenViewModel)app.Screen!;
        await ScreenChecks.LoadedAsync(alarms);
        Check("an alarm's leads to what went off", alarms is { Screen: "alarms" } && alarms.Choices.Single(c => c.IsChosen).Id == "history", string.Join(" ", alarms.Choices.Select(c => $"{c.Id} {c.IsChosen}")));
        Check("and at the bottom that is where one is", app.Tabs.Single(t => t.IsChosen).Id == "alarms" && app.Back() && app.Screen is OverviewViewModel, string.Join(",", app.Tabs.Where(t => t.IsChosen).Select(t => t.Id)));
        app.ShowHome();

        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Check("and it stops when it is stopped", running.IsCompletedSuccessfully);
        await FireAsync(w, "While it was stopped");
        using var again = new CancellationTokenSource();
        var later = Task.Run(() => watch.RunAsync(again.Token));
        await ScreenChecks.UntilAsync(() => !phone.Told.IsEmpty);
        Check("started again, it tells what happened meanwhile, once", phone.Told.ToArray() is [{ Title: "While it was stopped" }], string.Join(" | ", phone.Told));
        await again.CancelAsync();
        await later;
        phone.Told.Clear();
        store.Keep(new NotifyWishes());
        Check("with nothing wanted there is nothing to keep going", watch.RunAsync(CancellationToken.None).IsCompleted);
    }

    /// <summary>The switches.</summary>
    public static async Task SwitchesAsync(ScreenChecks.FakePhone phone, PhoneViewModel app, Action<string> shot)
    {
        var page = (ConnectionViewModel)app.Screen!;
        phone.Watched.Clear();
        Check("nothing is told that was not asked for", !page.Alarms && !page.Messages);
        page.Alarms = true;
        await ScreenChecks.UntilAsync(() => page.Refused.Length > 0);
        Check("a phone that allows none says so, and the switch is off again", !page.Alarms && page.Refused == MobileText.NotifyRefused && phone.Watched.Count == 0 && app.Store.Wishes() is { Any: false });
        shot("7-notify-refused");
        phone.Allows = true;
        var offered = false;
        page.PropertyChanged += (_, e) => offered = e.PropertyName == nameof(page.CanHideWatching) ? page.CanHideWatching : offered;
        page.Alarms = true;
        await ScreenChecks.UntilAsync(() => phone.Watched.Count > 0);
        page.Messages = true;
        await ScreenChecks.UntilAsync(() => phone.Watched.Count > 1);
        Check("allowed, it is kept going", page is { Alarms: true, Messages: true, Refused: "" } && phone.Watched is [true, true] && app.Store.Wishes() == Both, string.Join(" ", phone.Watched));
        Check("the phone's own notification can be hidden while there is one, from when it is first allowed", offered && page.CanHideWatching);
        shot("7-notify");
        page.HideWatching.Execute(null);
        phone.HidesWatching = true;
        page.InFront(false);
        page.InFront(true);
        Check("on the phone's own page, and hidden there is nothing more to hide", phone.WatchingOpened == 1 && !page.CanHideWatching);
        phone.HidesWatching = false;
        page.AllAlarms = true;
        await ScreenChecks.UntilAsync(() => phone.Watched.Count > 2);
        Check("with every alarm wanted there are none to choose among", !page.CanChooseAlarms && app.Store.Wishes() is { AllAlarms: true, Messages: true });
        shot("7-notify-all");
        page.Alerts = true;
        await ScreenChecks.UntilAsync(() => phone.Watched.Count > 3);
        Check("the Overview's alerts are a choice of their own", app.Store.Wishes() is { Alerts: true, AllAlarms: true, Messages: true });
        page.AllAlarms = false;
        page.Alarms = false;
        page.Alerts = false;
        page.Messages = false;
        await ScreenChecks.UntilAsync(() => phone.Watched[^1] == false);
        Check("and stopped with the last of them", phone.Watched[^1] == false && !page.CanHideWatching && app.Store.Wishes() is { Any: false });
    }
}
