using EveConsole.Alarms;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Irc;
using EveConsole.Services.Jabber;

namespace EveConsole.Hosting;

/// <summary>
/// Hands each signal from another client (see <see cref="ClientSignals"/>) to the service it is for.
///
/// <para>⚠️ Every kind arrives on one channel, and each handler says whether the payload was its own, so the alarm path
/// is only reached by something that really is an alarm.</para>
/// </summary>
public sealed class SignalRouter(
    ClientSignals signals, WorkerActivityService activity, JabberService jabber, IrcService irc, IntelService intel,
    AlarmService alarmService, AlarmActionRunner alarms)
{
    /// <summary>⚠️ Heard before the listening starts, so nothing can arrive unheard.</summary>
    public void Start()
    {
        signals.Received += Route;
        signals.Start();
    }

    public void Stop() => signals.Stop();

    private void Route(string payload)
    {
        if (activity.TryApplySignal(payload)) return;
        if (DataChanges.TryApplySignal(payload)) return;

        // An SDE import on any client means new names for every client, each in its own language.
        if (SdeNames.TryApplySignal(payload)) return;
        if (SdeImportGate.TryApplySignal(payload)) return;

        if (jabber.TryApplySignal(payload)) return;
        if (irc.TryApplySignal(payload)) return;
        if (intel.TryApplySignal(payload)) return;

        // A PC that is not the worker asking it to evaluate now. Before the alarm path, which would otherwise read it
        // as an alarm firing.
        if (alarmService.TryApplySignal(payload)) return;
        _ = alarms.HandleSignalAsync(payload);
    }
}
