using EveConsole.Services;

namespace EveConsole.Tests.Hosting;

/// <summary>What a service posts to the screen still happens where there is none, in order and one at a time.</summary>
public class UiThreadTests
{
    [Fact]
    public async Task WithNoScreenWorkRunsInOrder()
    {
        var seen = new List<int>();
        var done = new TaskCompletionSource();
        for (var i = 0; i < 200; i++) { var n = i; UiThread.Post(() => seen.Add(n)); }
        UiThread.Post(done.SetResult);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(Enumerable.Range(0, 200), seen);
    }

    [Fact]
    public async Task OneThatThrowsDoesNotStopTheNext()
    {
        Exception? heard = null;
        UiThread.Failed = ex => heard = ex;
        try
        {
            var done = new TaskCompletionSource();
            UiThread.Post(() => throw new InvalidOperationException("this one"));
            UiThread.Post(done.SetResult);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Expect.Same(heard?.Message, "this one", "what was reported");
        }
        finally { UiThread.Failed = null; }
    }

    [Fact]
    public async Task WithNoScreenAskingForTheUiThreadRunsAtOnce()
    {
        var ran = false;
        var task = UiThread.InvokeAsync(() => ran = true);
        Expect.Check(ran && task.IsCompletedSuccessfully, "did not run at once");
        await task;
    }
}
