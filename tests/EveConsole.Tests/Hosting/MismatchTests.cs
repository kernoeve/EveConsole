using EveConsole.Hosting;

namespace EveConsole.Tests.Hosting;

/// <summary>Which pairs of database and build may run together. Everything the start may do to a database hangs on it.</summary>
public class MismatchTests
{
    [Theory]
    // This client may change the schema: only a database it does not know is a stop.
    [InlineData("0.9.20", "0.9.20", true, false)]
    [InlineData("0.9.19", "0.9.20", true, false)]
    [InlineData("0.10.0", "0.9.20", true, true)]
    // Another client has that right: any difference is.
    [InlineData("0.9.20", "0.9.20", false, false)]
    [InlineData("0.9.19", "0.9.20", false, true)]
    [InlineData("0.10.0", "0.9.20", false, true)]
    // Nothing on record is nothing to compare.
    [InlineData(null, "0.9.20", false, false)]
    [InlineData("", "0.9.20", true, false)]
    public void StopsTheStart(string? database, string app, bool ownsSchema, bool stops) =>
        Expect.Same(DatabaseStartup.MismatchOf(database, app, ownsSchema) is not null, stops,
            $"database {database ?? "unrecorded"}, build {app}, {(ownsSchema ? "with" : "without")} the lease: stopped");

    [Fact]
    public void SaysWhichIsAhead()
    {
        Expect.Check(DatabaseStartup.MismatchOf("0.10.0", "0.9.20", false)!.DatabaseIsAhead, "a newer database was not called ahead");
        Expect.Check(!DatabaseStartup.MismatchOf("0.9.19", "0.9.20", false)!.DatabaseIsAhead, "an older database was called ahead");
    }
}
