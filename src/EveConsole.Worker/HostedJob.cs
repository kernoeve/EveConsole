using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Hosting;

/// <summary>Which client runs a piece of background work, and when.</summary>
public enum JobGroup
{
    /// <summary>Serves this client, or reads this machine: every client runs it.</summary>
    EveryClient,

    /// <summary>Writes to the database without a user asking: only the client holding the worker lease runs it.</summary>
    Leader,

    /// <summary>Every client runs it, once it is settled who holds the lease. Stopped before the lease is let go.</summary>
    AfterLease,
}

/// <summary>
/// One piece of background work: what it is called, who runs it, and how it is started and stopped. A loop starter,
/// which returns at once.
/// </summary>
/// <param name="StopsAtExit">
/// False for leader work whose service has an ending of its own for the process closing, run with the
/// <see cref="JobGroup.AfterLease"/> group: told to stand down as well, it would go looking for the next leader.
/// </param>
public sealed record HostedJob(
    string Name, JobGroup Group, Action<IServiceProvider> Start, Func<IServiceProvider, Task>? Stop = null, bool StopsAtExit = true);

/// <summary>
/// Starts and stops a group of jobs, each guarded on its own: a service that cannot start is a missing feature, not a
/// reason to leave the user at a splash screen, and one that will not stop must not keep the others running.
///
/// <para>⚠️ Both from the UI thread, where there is one. A few services carry on, after their first wait, on the
/// thread they were started from.</para>
/// </summary>
public sealed class JobRunner(IServiceProvider services, IEnumerable<HostedJob> jobs, AppErrorLogger errors)
{
    private readonly HostedJob[] _jobs = [.. jobs];

    /// <summary>
    /// How long a group may take to stop when the process is closing. A worker's is short: Docker kills a container
    /// ten seconds after asking, and a worker killed with the lease leaves the next one waiting for the server to notice.
    /// </summary>
    internal TimeSpan MostWaitAtExit { get; init; } = TimeSpan.FromSeconds(AppRuntime.IsHeadless ? 4 : 15);

    public Task StartAsync(JobGroup group) => UiThread.InvokeAsync(() =>
    {
        foreach (var job in _jobs.Where(j => j.Group == group))
            try { StartupTrace.Timed("start " + job.Name, () => job.Start(services)); }
            catch (Exception ex) { errors.Log("Startup", $"starting {job.Name}", ex); }
    });

    /// <summary>Stops a group and waits until all of it has: the lease is lost, and another client may start the same.</summary>
    public async Task StopAsync(JobGroup group)
    {
        var stops = new List<Task>();
        await UiThread.InvokeAsync(() => stops.AddRange(_jobs.Where(j => j.Group == group).Select(HaltAsync)));
        await Task.WhenAll(stops);
    }

    /// <summary>Stops a group because the process is closing: for so long and no longer.</summary>
    public async Task StopAtExitAsync(JobGroup group)
    {
        var stops = new List<(string Name, Task Work)>();
        await UiThread.InvokeAsync(() =>
            stops.AddRange(_jobs.Where(j => j.Group == group && j.StopsAtExit).Select(j => (j.Name, HaltAsync(j)))));

        try { await Task.WhenAll(stops.Select(s => s.Work)).WaitAsync(MostWaitAtExit); }
        catch (TimeoutException)
        {
            errors.Warn("Shutdown", "still running at exit", string.Join(", ", stops.Where(s => !s.Work.IsCompleted).Select(s => s.Name)));
        }
    }

    private async Task HaltAsync(HostedJob job)
    {
        if (job.Stop is not { } stop) return;
        try { await stop(services); }
        catch (Exception ex) { errors.Log("WorkerLease", $"stopping {job.Name}", ex); }
    }
}

public static class HostedJobRegistration
{
    /// <summary>Adds a piece of background work. The order they are added in is the order they start in.</summary>
    public static IServiceCollection AddJob<T>(this IServiceCollection services, JobGroup group, string name,
        Action<T> start, Func<T, Task>? stop = null, bool stopsAtExit = true) where T : notnull =>
        services.AddSingleton(new HostedJob(name, group,
            sp => start(sp.GetRequiredService<T>()),
            stop is null ? null : sp => stop(sp.GetRequiredService<T>()),
            stopsAtExit));
}
