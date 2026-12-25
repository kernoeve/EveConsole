using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Tests.Data;

/// <summary>Which client may take the background work, and the upgrade with it, over from one that closed.</summary>
public class WorkerLeaseTests
{
    [Theory]
    [InlineData("0.9.20", true)]
    [InlineData("0.9.19", true)]
    [InlineData("0.10.0", false)]
    [InlineData("", true)]
    public void OnlyANewerBuildIsLeftAlone(string theirs, bool may) =>
        Expect.Same(WorkerLease.MayTakeOver(new BackgroundWorkerStatus { Version = theirs }, "0.9.20"), may, $"taking over from '{theirs}'");

    [Fact]
    public void NobodyBeforeIsNoObjection() => Expect.Check(WorkerLease.MayTakeOver(null, "0.9.20"), "refused with no holder on record");
}
