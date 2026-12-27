using System.Globalization;
using EveConsole.Alarms;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What the alarms have to say, which there are, and when they went off.</summary>
public sealed class AlarmsScreen(AlarmStore store, AlarmConditionRegistry conditions, AlarmService alarms) : ICompanionScreen
{
    public string Id   => "alarms";
    public string Name => ShellText.TabAlarms;
    public string Icon => "alarm";
    public string Heading => ShellText.NavGroupGeneral;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var all  = await store.LoadAsync(ct).ConfigureAwait(false);
        var show = ask.Show is "alarms" or "history" ? ask.Show : "alerts";
        var rows = show switch
        {
            "alarms"  => all.Alarms.Select(Alarm),
            "history" => History(all),
            _         => all.Alerts.Select(a => new ScreenRow(a.Title, a.Body, Under: Say.When(a.CreatedAt), Tone: "warn", Id: Key("alert", a.Id),
                                                              Actions: [new("dismiss", AlarmsText.Dismiss, Quick: true)])),
        };
        return new(AppClock.UtcNow, [new("", [.. rows])], Show: show, Find: show == "alarms" ? "here" : null,
            Choices: [new("alerts", Say.Count(PhoneText.AlarmsAlerts, all.Alerts.Count)), new("alarms", Say.Count(ShellText.TabAlarms, all.Alarms.Count)), new("history", PhoneText.AlarmsHistory)],
            Empty: show switch { "alarms" => PhoneText.AlarmsNone, "history" => PhoneText.AlarmsNoHistory, _ => PhoneText.AlarmsNoAlerts });
    }

    private ScreenRow Alarm(Models.Alarm a)
    {
        var error = Say.Lines(a.LastError, AlarmPoster.ErrorText(a.SendError));
        var state = !a.Enabled ? AlarmsText.AlarmStatusDisabled
            : error is not null ? AlarmsText.AlarmStatusError
            : a.FireCount > 0   ? string.Format(AlarmsText.AlarmStatusArmedFired, a.FireCount)
                                : AlarmsText.AlarmStatusArmed;
        return new(a.Name, Say.Lines(conditions.Describe(a), a.Enabled ? error : null), Under: state,
            Tone: !a.Enabled ? "dim" : error is not null ? "bad" : null, Id: Key("alarm", a.Id),
            Actions: [a.Enabled ? new("off", PhoneText.AlarmOff) : new("on", PhoneText.AlarmOn)],
            More: Say.Filled(Say.Text("", conditions.Describe(a)), error is null ? null : Say.Text(AlarmsText.AlarmStatusError, error),
                Say.Facts("", (PhoneText.AlarmLastFired, a.LastFiredAt is { } at ? Say.When(at) : "—"), (PhoneText.AlarmTimesFired, a.FireCount.ToString("N0")))));
    }

    private static IEnumerable<ScreenRow> History(AlarmList all)
    {
        var names = all.Alarms.ToDictionary(a => a.Id, a => a.Name);
        return all.Events.Select(e => new ScreenRow(names.GetValueOrDefault(e.AlarmId) ?? $"#{e.AlarmId}", e.Summary, Under: Say.When(e.FiredAt)));
    }

    public async Task<ActReply> ActAsync(ActRequest act, CancellationToken ct)
    {
        if (act.Row.Split(':') is not [var kind, var number] || !long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) throw new GoneException();
        switch (kind, act.Action)
        {
            case ("alert", "dismiss"):
                await store.DismissAlertAsync(id, ct).ConfigureAwait(false);
                return new();
            case ("alarm", "on" or "off"):
                if (!await store.SetEnabledAsync(id, act.Action == "on", ct).ConfigureAwait(false)) throw new GoneException();
                alarms.Invalidate(id);
                return new();
            default: throw new GoneException();
        }
    }

    private static string Key(string kind, long id) => string.Create(CultureInfo.InvariantCulture, $"{kind}:{id}");
}
