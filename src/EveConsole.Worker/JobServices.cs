using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EveConsole.Hosting;

// ⚠️ Started in the order they are added to the host, and stopped in the other. Closing, that is: what follows the
// lease (the chat connections: the next holder connects under the same name as soon as it has the lease), then the
// leader's work and the lease itself, then what every client runs, the signals among it.
//
// ⚠️ They take the container and not the services, which are made when they are first started. A worker's database is
// moved, restored or shrunk by the first of these, and nothing may have it open by then.

/// <summary>Runs what every client runs.</summary>
public sealed class ClientJobs(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<JobRunner>().StartAsync(JobGroup.EveryClient);

    public Task StopAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<JobRunner>().StopAtExitAsync(JobGroup.EveryClient);
}

/// <summary>Runs what every client runs once it is settled who holds the lease.</summary>
public sealed class AfterLeaseJobs(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<JobRunner>().StartAsync(JobGroup.AfterLease);

    public Task StopAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<JobRunner>().StopAtExitAsync(JobGroup.AfterLease);
}

/// <summary>Watches the worker lease, and runs the leader's work for as long as this client holds it.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "Lives as long as the process; a transition may still hold the gate as it ends.")]
public sealed class LeaderJobs(IServiceProvider services) : IHostedService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _running;
    private volatile bool _closing;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var lease = services.GetRequiredService<WorkerLease>();

        // ⚠️ Subscribed before Start, never after. On SQLite the lease is settled inside Start — it raises Gained
        // before returning — so a handler added afterwards would miss the only edge it is ever going to get, and
        // this client would run nothing.
        lease.Gained += () => _ = TransitionAsync(true);
        lease.Lost   += () => _ = TransitionAsync(false);

        return UiThread.InvokeAsync(() =>
        {
            try { StartupTrace.Timed("start worker lease", lease.Start); }
            catch (Exception ex) { services.GetRequiredService<AppErrorLogger>().Log("Startup", "starting worker lease", ex); }
        });
    }

    /// <summary>
    /// The process is closing.
    ///
    /// <para>⚠️ The lease last, never before the work. Released first, it would invite another client to start polling
    /// while this one is still finishing a pass, which is precisely the overlap the lease exists to prevent. The server
    /// would drop the lock on exit anyway; doing it here is what makes a handover take a tick instead of however long
    /// the OS takes to notice the process is gone.</para>
    ///
    /// <para>⚠️ For so long and no longer, the gate too. A lease lost just before waits behind it for every job to end,
    /// and a backup under way takes as long as it takes. Past the limit the lease is let go of with a job still ending,
    /// but it was lost before the wait began: the next holder may have started already, and keeping it back would not
    /// stop that.</para>
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _closing = true;
        var runner = services.GetRequiredService<JobRunner>();
        if (await _gate.WaitAsync(runner.MostWaitAtExit, CancellationToken.None))
            try
            {
                if (_running) await runner.StopAtExitAsync(JobGroup.Leader);
                _running = false;
            }
            finally { _gate.Release(); }
        else
            services.GetRequiredService<AppErrorLogger>().Warn("Shutdown", "still stopping the background work at exit", "the lease was lost just before");

        var lease = services.GetRequiredService<WorkerLease>();
        if (lease.IsHolder) ServiceLog.Write("closing — letting go of the lease");
        lease.Stop();
    }

    // ⚠️ Serialised, and idempotent. Gained and Lost arrive from the lease's own loop, and a lost-then-regained pair a
    // tick apart would otherwise have one transition's stops racing the next one's starts — leaving services stopped
    // that ought to be running, with nothing on screen to say so. The state check makes a repeated edge free rather
    // than something that starts a second copy of everything.
    private async Task TransitionAsync(bool hold)
    {
        await _gate.WaitAsync();
        try
        {
            if (_closing || hold == _running) return;
            _running = hold;

            // ⚠️ Before anything else on the way IN. Until this moment the in-flight list was the previous worker's,
            // relayed here whole; those calls belong to a process that has just stopped being the worker, nothing in
            // this one can ever complete them, and from here on this client is the one BROADCASTING that list. Left
            // alone they become ghosts every client sees, ageing forever. See ApiActivityLog.
            if (hold) services.GetRequiredService<ApiActivityLog>().ResetInFlightToOwn();

            // The only two events a worker has worth reporting, and the pair somebody watching a service actually
            // wants: did it get the work, and did it lose it. ⚠️ To the console too, which for a systemd unit is the
            // journal: that is what somebody running `journalctl -f` while they close a client is watching for.
            var news = hold ? "took the lease — starting background work" : "lost the lease — stopping background work";
            ServiceLog.Write(news);
            if (AppRuntime.IsHeadless) await Console.Out.WriteLineAsync($"EVE Console: {news}");

            var runner = services.GetRequiredService<JobRunner>();
            if (hold) await runner.StartAsync(JobGroup.Leader);
            else      await runner.StopAsync(JobGroup.Leader);
        }
        catch (Exception ex)
        {
            services.GetRequiredService<AppErrorLogger>()
                .Log("WorkerLease", hold ? "starting background work" : "stopping background work", ex);
        }
        finally { _gate.Release(); }
    }
}
