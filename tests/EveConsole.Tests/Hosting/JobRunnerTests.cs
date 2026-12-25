using EveConsole.Data;
using EveConsole.Hosting;
using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Tests.Hosting;

/// <summary>One service that fails leaves the others running, and every one of them is asked to stop.</summary>
public class JobRunnerTests
{
    private readonly List<string> _did = [];

    private JobRunner Runner(params HostedJob[] jobs)
    {
        var services = new ServiceCollection().BuildServiceProvider();
        return new JobRunner(services, jobs, new AppErrorLogger(services.GetRequiredService<IServiceScopeFactory>()));
    }

    private HostedJob Job(string name, JobGroup group = JobGroup.Leader, bool stopsAtExit = true) =>
        new(name, group, _ => _did.Add("+" + name), _ => { _did.Add("-" + name); return Task.CompletedTask; }, stopsAtExit);

    private void Did(string wanted) => Expect.Same(string.Join(" ", _did), wanted, "what ran");

    [Fact]
    public async Task ThoseAfterOneThatCannotStartStillDo()
    {
        await Runner(Job("a"), new("bad", JobGroup.Leader, _ => throw new InvalidOperationException("no")), Job("b")).StartAsync(JobGroup.Leader);
        Did("+a +b");
    }

    [Fact]
    public async Task OnlyTheGroupAskedFor()
    {
        var runner = Runner(Job("mine", JobGroup.EveryClient), Job("leader"));
        await runner.StartAsync(JobGroup.EveryClient);
        await runner.StopAsync(JobGroup.Leader);
        Did("+mine -leader");
    }

    [Fact]
    public async Task ThoseAfterOneThatWillNotStopAreStillAsked()
    {
        await Runner(Job("a"),
            new("throws", JobGroup.Leader, _ => { }, _ => throw new InvalidOperationException("no")),
            new("fails", JobGroup.Leader, _ => { }, _ => Task.FromException(new InvalidOperationException("no"))),
            Job("b")).StopAsync(JobGroup.Leader);
        Did("-a -b");
    }

    [Fact]
    public async Task StoppingWaitsForAllOfThem()
    {
        var slow = new TaskCompletionSource();
        var stop = Runner(new HostedJob("slow", JobGroup.Leader, _ => { }, _ => slow.Task)).StopAsync(JobGroup.Leader);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Expect.Check(!stop.IsCompleted, "said to have stopped with one still running");
        slow.SetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ServicesWithAnEndingOfTheirOwnAreLeftOutAtExit()
    {
        var runner = Runner(Job("a"), Job("own ending", stopsAtExit: false));
        await runner.StopAtExitAsync(JobGroup.Leader);
        Did("-a");
        await runner.StopAsync(JobGroup.Leader);
        Did("-a -a -own ending");
    }
}
