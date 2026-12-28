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
        page.Alarms = true;
        await ScreenChecks.UntilAsync(() => phone.Watched.Count > 0);
        page.Messages = true;
        await ScreenChecks.UntilAsync(() => phone.Watched.Count > 1);
        Check("allowed, it is kept going", page is { Alarms: true, Messages: true, Refused: "" } && phone.Watched is [true, true] && app.Store.Wishes() == Both, string.Join(" ", phone.Watched));
        shot("7-notify");
        page.AllAlarms = true;
        await ScreenChecks.UntilAsync(() => phone.Watched.Count > 2);
        Check("with every alarm wanted there are none to choose among", !page.CanChooseAlarms && app.Store.Wishes() is { AllAlarms: true, Messages: true });
        shot("7-notify-all");
        page.AllAlarms = false;
        page.Alarms = false;
        page.Messages = false;
        await ScreenChecks.UntilAsync(() => phone.Watched[^1] == false);
        Check("and stopped with the last of them", phone.Watched[^1] == false && app.Store.Wishes() is { Any: false });
    }
}
