using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Tests.Hosting;

/// <summary>The errors in a file, for when the table they normally go to cannot be reached.</summary>
public sealed class ErrorFileTests : IDisposable
{
    private static string Old => ErrorFile.FilePath + ".1";

    public ErrorFileTests()
    {
        Clear();
        ErrorFile.On = true;
    }

    public void Dispose()
    {
        ErrorFile.On = false;
        Clear();
    }

    private static void Clear()
    {
        File.Delete(ErrorFile.FilePath);
        File.Delete(Old);
    }

    [Fact]
    public async Task AnErrorIsKeptWithNoDatabase()
    {
        // No database is registered, so the table cannot take it.
        var services = new ServiceCollection().BuildServiceProvider();
        var errors   = new AppErrorLogger(services.GetRequiredService<IServiceScopeFactory>());
        await errors.LogAsync("Here", "doing this", "it broke", "line one\nline two");
        await errors.LogAsync("Here", "a record", "not a fault", severity: EveConsole.Models.LogSeverity.Note);

        var text = await File.ReadAllTextAsync(ErrorFile.FilePath, TestContext.Current.CancellationToken);
        Expect.Check(text.Contains("[Here] doing this: it broke"), "the error is missing");
        Expect.Check(text.Contains("    line two"), "its details are missing");
        Expect.Check(!text.Contains("a record"), "a note was kept as an error");
    }

    [Fact]
    public async Task DebugWritesOnlyWhileTurnedOn()
    {
        var asked    = 0;
        var services = new ServiceCollection().AddTransient(_ => { asked++; return (EveConsole.Data.AppDbContext)null!; }).BuildServiceProvider();
        var errors   = new AppErrorLogger(services.GetRequiredService<IServiceScopeFactory>());
        try
        {
            PerfDiagnostics.DebugLogging = false;
            errors.Debug("Here", "slow", "took a while");
            await Task.Delay(200, TestContext.Current.CancellationToken);
            Assert.Equal(0, asked);

            PerfDiagnostics.DebugLogging = true;
            errors.Debug("Here", "slow", "took a while");
            await Task.Delay(200, TestContext.Current.CancellationToken);
            Assert.Equal(1, asked);
            Assert.False(File.Exists(ErrorFile.FilePath));   // a note, not an error
        }
        finally { PerfDiagnostics.DebugLogging = false; }
    }

    [Fact]
    public void AFullFileIsPutAsideOnce()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ErrorFile.FilePath)!);
        File.WriteAllText(Old, "older still");
        File.WriteAllText(ErrorFile.FilePath, new string('x', 1024 * 1024 + 1));
        ErrorFile.Write("Here", "after", "the new one");

        Expect.Check(new FileInfo(Old).Length > 1024 * 1024, "the full file was not put aside");
        Expect.Check(new FileInfo(ErrorFile.FilePath).Length < 1000, "the new file did not start empty");
    }

    [Fact]
    public void NothingIsWrittenUntilTheAppStarts()
    {
        ErrorFile.On = false;
        ErrorFile.Write("Here", "a check", "not for the user's folder");
        Expect.Check(!File.Exists(ErrorFile.FilePath), "wrote a file");
    }
}
