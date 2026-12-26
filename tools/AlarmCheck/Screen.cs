using System.Reactive.Threading.Tasks;
using EveConsole.Alarms;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.AlarmCheck.Checks;

namespace EveConsole.Tools.AlarmCheck;

/// <summary>
/// The Alarms screen: every check's form built from its schema, an alarm made, saved, opened
/// again, changed, exported, deleted and imported, the lists that take only real names, the
/// alerts dismissed, and what the screen says at each step.
/// </summary>
internal static class ScreenChecks
{
    public static async Task RunAsync(World w)
    {
        await w.ClearAsync("AlarmActions", "AlarmSeenKeys", "AlarmEvents", "AlarmAlerts", "AlarmSnoozes", "Alarms");
        var service = w.Get<AlarmService>();
        var vm = new AlarmsViewModel(w.Get<AlarmStore>(), w.Get<AlarmNames>(), service, w.Get<AlarmSoundService>(), w.Get<AlarmMuteState>(), w.Get<AlarmPoster>());
        await vm.LoadAsync();
        Check("screen: empty", vm.Alarms.Count == 0 && !vm.HasAlerts && vm.StatusText == string.Format(AlarmsText.AlarmsStatus, 0, 0) && vm.ShowPlaceholder);

        await vm.NewCommand.Execute().ToTask();
        Check("new: a form, named, with one sound", vm.HasEditor && vm.ShowEditor && vm.EditingId == 0 && vm.Name == AlarmsText.DefaultAlarmName
                                                  && vm.SelectedCondition == vm.Conditions[0] && (vm.IsStaged || vm.Actions.Count == 1));

        // Every check's form, from its schema.
        foreach (var c in vm.Conditions)
        {
            vm.SelectedCondition = c;
            Check($"form: {c.Condition.TypeKey} has its fields", vm.Fields.Count > 0 || c.Condition.TypeKey == "pi", $"{vm.Fields.Count}");
            Check($"form: {c.Condition.TypeKey} starts on its own interval", vm.PollSeconds == (c.Condition.DefaultPollSeconds ?? 60));
            Check($"form: {c.Condition.TypeKey} staged or not", vm.IsStaged == c.Condition.Stages > 0 && vm.Stages.Count == c.Condition.Stages);
        }
        var undock = vm.Conditions.First(c => c.Condition.TypeKey == "ship_undock");
        vm.SelectedCondition = undock;
        var places = vm.Fields.FirstOrDefault(f => f.IsList && f.Populator is not null);
        Check("form: the undock check takes a list of places", places is not null);
        if (places is not null)
        {
            var offered = (await places.Populator!("sys-", CancellationToken.None)).Cast<AlarmNameSuggestion>().ToList();
            Check("list: names offered as typed", offered.Any(o => o.English == "Sys-Kappa"), string.Join(", ", offered.Select(o => o.English)));
            Check("list: too short, nothing offered", !(await places.Populator!("s", CancellationToken.None)).Any());
            places.Text = "sys-kappa";
            await places.AddCommand.Execute().ToTask();
            Check("list: a real name goes in as the game spells it", places.Items.SingleOrDefault()?.English == "Sys-Kappa" && places.Text == "" && !places.HasError);
            places.Text = "Sys-Kappa";
            await places.AddCommand.Execute().ToTask();
            Check("list: not twice", places.Items.Count == 1);
            places.Text = "Nowhere Real";
            await places.AddCommand.Execute().ToTask();
            Check("list: a name that is nothing, refused", places.HasError && places.Error == string.Format(AlarmsText.NotAKnownName, "Nowhere Real") && places.Items.Count == 1);
            await places.RemoveCommand.Execute(places.Items[0]).ToTask();
            Check("list: removed", places.Items.Count == 0);
        }

        // A query alarm, saved.
        var sql = vm.Conditions.First(c => c.Condition.TypeKey == "sql");
        vm.SelectedCondition = sql;
        var query = vm.Fields.First(f => f.Name == "sql");
        Check("form: the query box is a big one", query.IsMultiline && query.MinHeight > 0 && query.Required);
        query.Text = "SELECT \"Name\" AS \"Key\" FROM \"Characters\" WHERE \"Name\" LIKE 'Screen%'";
        vm.Name = "  ";
        await vm.SaveCommand.Execute().ToTask();
        Check("save: no name, refused", vm.StatusText == AlarmsText.ErrAlarmName && vm.Alarms.Count == 0);
        vm.Name = "  Screen alarm  ";
        vm.ActiveFrom = "25:99";
        await vm.SaveCommand.Execute().ToTask();
        Check("save: a window half typed, refused", vm.StatusText == AlarmsText.ErrActiveFrom);
        vm.ActiveFrom = "9:5";
        vm.ActiveThru = "nonsense";
        await vm.SaveCommand.Execute().ToTask();
        Check("save: the end of the window too", vm.StatusText == AlarmsText.ErrActiveThru);
        vm.ActiveThru = "17:00";
        vm.PollSeconds = 1;
        vm.CooldownSeconds = -5;
        vm.Repeat = vm.RepeatModes[1];
        vm.Repeat = null!;   // a list letting go
        await vm.AddActionCommand.Execute().ToTask();
        await vm.SaveCommand.Execute().ToTask();
        var saved = await w.ReadAsync(db => db.Alarms.AsNoTracking().SingleOrDefaultAsync());
        Check("save: created, the name trimmed, the window tidied, the interval held to the service's tick",
            vm.StatusText == AlarmsText.AlarmCreated && saved is { Name: "Screen alarm", ActiveFrom: "09:05", ActiveThru: "17:00", PollSeconds: 2, CooldownSeconds: 0, Repeat: AlarmRepeat.OneShot, Primed: true },
            $"{vm.StatusText} {saved?.ActiveFrom} {saved?.PollSeconds} {saved?.Repeat} {saved?.Primed}");
        Check("save: every action kept, in order", await w.ReadAsync(db => db.AlarmActions.CountAsync(a => a.AlarmId == saved!.Id)) == 2);
        Check("save: the row in the list, described by its check", vm.Alarms.SingleOrDefault() is { Name: "Screen alarm", CreatedBy: "user", Enabled: true } row && row.Condition.Length > 0
                                                                   && vm.SelectedAlarm?.Id == saved?.Id && vm.EditingId == saved?.Id);

        // Opened again from the list: the form holds what was saved. (The save selected its row, which
        // reloads the form on a task of its own; on the screen that runs on the UI thread, here it is
        // let finish first.)
        await Task.Delay(500);
        await vm.NewCommand.Execute().ToTask();
        vm.SelectedAlarm = vm.Alarms[0];
        for (var i = 0; i < 50 && vm.Name != "Screen alarm"; i++) await Task.Delay(100);
        Check("open: as saved", vm.EditingId == saved!.Id && vm.Name == "Screen alarm" && vm.ActiveFrom == "09:05" && vm.SelectedCondition == sql
                                && vm.Fields.First(f => f.Name == "sql").Text.Contains("Screen%", StringComparison.Ordinal) && vm.Actions.Count == 2 && vm.Repeat.Value == AlarmRepeat.OneShot,
            $"{vm.EditingId} {vm.Name} {vm.Actions.Count}");
        vm.Fields.First(f => f.Name == "sql").Text = "SELECT \"Name\" AS \"Key\" FROM \"Characters\" WHERE \"Name\" LIKE 'Other%'";
        await w.WithAsync(db => db.AlarmSeenKeys.Add(new AlarmSeenKey { AlarmId = saved.Id, MatchKey = "old", FirstSeenAt = DateTimeOffset.UtcNow }));
        await vm.SaveCommand.Execute().ToTask();
        Check("save again: what it watches changed, so what it had seen is forgotten",
            vm.StatusText == AlarmsText.AlarmSaved && !await w.ReadAsync(db => db.AlarmSeenKeys.AnyAsync(k => k.AlarmId == saved.Id && k.MatchKey == "old")));

        // Several chosen, exported; deleted; imported back.
        vm.SetSelection([vm.Alarms[0], vm.Alarms[0]]);
        Check("selection: one is not many", !vm.IsMultiSelect && vm.MultiSelectText == "");
        using var file = new MemoryStream();
        await vm.ExportAsync(file);
        Check("export", vm.StatusText == string.Format(AlarmsText.StatusAlarmsExported, 1) && file.Length > 0);
        await vm.DeleteCommand.Execute().ToTask();
        Check("delete", vm.StatusText == AlarmsText.AlarmDeleted && vm.Alarms.Count == 0 && !vm.HasEditor && !await w.ReadAsync(db => db.AlarmActions.AnyAsync()));
        await vm.DeleteCommand.Execute().ToTask();   // nothing open: nothing done
        file.Position = 0;
        await vm.ImportAsync(file);
        Check("import: back, with its actions", vm.StatusText == string.Format(AlarmsText.StatusAlarmsImported, 1, 0, 0) && vm.Alarms.Count == 1
                                                && await w.ReadAsync(db => db.AlarmActions.CountAsync()) == 2, vm.StatusText);
        file.Position = 0;
        await vm.ImportAsync(file);
        Check("import: the same again is already there", vm.StatusText == string.Format(AlarmsText.StatusAlarmsImported, 0, 1, 0) && vm.Alarms.Count == 1);
        await vm.ImportAsync(new MemoryStream("not an export"u8.ToArray()));
        Check("import: not an export", vm.StatusText == AlarmsText.ErrNotAnAlarmsExport);

        // Alerts on the screen, dismissed one at a time.
        await w.WithAsync(db =>
        {
            db.AlarmAlerts.Add(new AlarmAlert { AlarmId = vm.Alarms[0].Id, Title = "Screen alert", Body = "one", CreatedAt = DateTimeOffset.UtcNow });
            db.AlarmEvents.Add(new AlarmEvent { AlarmId = vm.Alarms[0].Id, FiredAt = DateTimeOffset.UtcNow, Summary = "fired", MatchCount = 1 });
            db.AlarmEvents.Add(new AlarmEvent { AlarmId = 999_999, FiredAt = DateTimeOffset.UtcNow, Summary = "gone", MatchCount = 2 });
        });
        await vm.RefreshCommand.Execute().ToTask();
        Check("alerts: shown, with the history", vm.HasAlerts && vm.Alerts.Single().Title == "Screen alert" && vm.History.Count == 2
                                                 && vm.History.Any(h => h.AlarmName == "#999999") && vm.StatusText == string.Format(AlarmsText.AlarmsStatus, 1, 1));
        await vm.Alerts[0].DismissCommand!.Execute().ToTask();
        Check("alerts: dismissed", !vm.HasAlerts && await w.ReadAsync(db => db.AlarmAlerts.AllAsync(a => a.Dismissed)));

        await vm.TestFireCommand.Execute().ToTask();
        Check("test: the sounds played", vm.StatusText == AlarmsText.PlayedSounds);
        var muted = vm.AlarmsMuted;
        vm.ToggleMute();
        Check("mute: toggled", vm.AlarmsMuted != muted);
        vm.ToggleMute();
        vm.Dispose();

        await w.ClearAsync("AlarmActions", "AlarmSeenKeys", "AlarmEvents", "AlarmAlerts", "Alarms");
    }
}
