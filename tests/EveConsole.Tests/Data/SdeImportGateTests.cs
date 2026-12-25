using System.Text;
using EveConsole.Services;

namespace EveConsole.Tests.Data;

/// <summary>The name an importing client's session carries, which is how the others say where it runs.</summary>
public class SdeImportGateTests
{
    [Theory]
    [InlineData("DESK-01")]
    [InlineData("worker.example.internal")]
    public void AComputerNameComesBackWhole(string host) =>
        Expect.Same(SdeImportGate.HostIn(SdeImportGate.NameFor(host)), host, "the computer");

    [Fact]
    public void ALongNameIsCutToWhatPostgresKeeps()
    {
        var name = SdeImportGate.NameFor(new string('\u00FC', 63));
        Expect.Check(Encoding.UTF8.GetByteCount(name) <= 63, $"{Encoding.UTF8.GetByteCount(name)} bytes");
        Expect.Check(SdeImportGate.HostIn(name).StartsWith('\u00FC'), "nothing left of the computer's name");
    }

    [Theory]
    [InlineData("")]
    [InlineData("EVE Console SDE import@")]
    [InlineData("psql")]
    public void AnythingElseIsUnknown(string applicationName) =>
        Expect.Same(SdeImportGate.HostIn(applicationName), "?", "the computer");
}
