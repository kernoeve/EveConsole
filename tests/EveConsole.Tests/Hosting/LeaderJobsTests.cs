using EveConsole.Data;
using EveConsole.Hosting;
using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Tests.Hosting;

/// <summary>The app must be able to close whatever its background work is in the middle of.</summary>
public class LeaderJobsTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(200);

    private static (LeaderJobs Jobs, WorkerLease Lease) With(params HostedJob[] jobs)
    {
        var services = new ServiceCollection()
            .AddSingleton<AppErrorLogger>()
            .AddSingleton<ApiActivityLog>()
            .AddSingleton<WorkerLease>()
            .AddSingleton(sp => new JobRunner(sp, jobs, sp.GetRequiredService<AppErrorLogger>()) { MostWaitAtExit = Limit })
            .BuildServiceProvider();
        return (new LeaderJobs(services), services.GetRequiredService<WorkerLease>());
    }

    [Fact]
    public async Task ClosingDoesNotWaitForAJobTheLostLeaseIsStillStopping()
    {
        var started = false;
        var backup = new TaskCompletionSource();
        var asked = new TaskCompletionSource();
        var (jobs, lease) = With(new HostedJob("backup", JobGroup.Leader, _ => started = true, _ => { asked.TrySetResult(); return backup.Task; }));

        await jobs.StartAsync(CancellationToken.None);
        Expect.Check(started, "the leader's work did not start");
        lease.Stop();   // lost, as when the connection drops
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        await jobs.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        backup.SetResult();
    }

    [Fact]
    public async Task ClosingStopsTheWorkBeforeItLetsGoOfTheLease()
    {
        var heldWhenStopped = false;
        WorkerLease? lease = null;
        (var jobs, lease) = With(new HostedJob("poller", JobGroup.Leader, _ => { }, _ => { heldWhenStopped = lease!.IsHolder; return Task.CompletedTask; }));

        await jobs.StartAsync(CancellationToken.None);
        await jobs.StopAsync(CancellationToken.None);

        Expect.Check(heldWhenStopped, "the lease went first");
        Expect.Check(!lease.IsHolder, "the lease was kept");
    }
}
