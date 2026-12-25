using EveConsole.Services;

namespace EveConsole.Tests.Services;

public class ZkillboardStreamTests
{
    /// <summary>zKillboard: at least six seconds after a 404, and "back off further on repeated 404s".</summary>
    [Fact]
    public void A_quiet_stream_is_asked_less_and_less_often()
    {
        var waits = Enumerable.Range(1, 40).Select(ZkillboardFirehoseService.EmptyWait).ToArray();
        Assert.All(waits, w => Assert.InRange(w, TimeSpan.FromSeconds(6), TimeSpan.FromMinutes(1)));
        Assert.Equal(waits.Order(), waits);
        Assert.Equal(TimeSpan.FromMinutes(1), waits[^1]);
    }

    /// <summary>zKillboard: "no more often than once every few minutes".</summary>
    [Fact]
    public void Where_the_stream_is_now_is_not_asked_for_often() =>
        Assert.True(ZkillboardApiClient.HeadInterval >= TimeSpan.FromMinutes(5));
}
