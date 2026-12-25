using EveConsole.Services;

namespace EveConsole.Hosting;

/// <summary>
/// The start of a worker, which has nobody to ask. What it says goes to the console (the journal, for a systemd unit)
/// and to the worker's own log file, as a Windows service has no console at all.
///
/// <para>⚠️ In English, as every log line is.</para>
/// </summary>
public sealed class ConsoleStartupScreen(IServiceProvider services) : IStartupScreen
{
    /// <summary>Not shown: a worker says what it did, once it has.</summary>
    private sealed class Silent : IProgress<(double Pct, string Status)>
    {
        public void Report((double Pct, string Status) value) { /* nobody is watching a bar */ }
    }

    public IProgress<(double Pct, string Status)> Progress { get; } = new Silent();

    /// <summary>Carries on, and stops at the connection with the server's own words.</summary>
    public Task<bool> PasswordUnreadableAsync(SecretUnreadable why) => Task.FromResult(true);

    public async Task<bool> RecoverDatabaseAsync(string path, string? error)
    {
        await SayAsync($"the database at {path} does not open: {(error ?? "no reason given").TrimEnd('.')}. "
                     + "Start the desktop app to restore a backup or set the file aside.");
        return false;
    }

    /// <summary>
    /// Goes ahead. A service is updated unattended, and refusing here would stop the background work for good after
    /// every update; it says so where its operator will look.
    /// </summary>
    public async Task<bool> ConfirmUpgradeAsync(string? from, string where)
    {
        await SayAsync($"upgrading the database from {from ?? "an unrecorded version"} to {AppVersion.Number} ({where}).");
        return true;
    }

    public async Task VersionMismatchAsync(VersionMismatch mismatch)
    {
        // ⚠️ The desktop app's dialog says the same in the interface's language. A change to one is a change to the other.
        var why = mismatch.DatabaseIsAhead
            ? $"""
               A newer build has already changed this database in ways this one knows nothing about, and schema changes only ever move forward.

               Update this client to {mismatch.DatabaseText} or later.
               """
            : $"""
               Another client is running the background processes on {mismatch.DatabaseText}, and only that client may change the schema. The changes this build expects have not been made, so much of it would not work.

               Update the client running the background processes to {AppVersion.Number}, or close it and start this one first so that it takes over and applies them.
               """;

        await Console.Error.WriteLineAsync($"This database is at version {mismatch.DatabaseText}, and this client is {AppVersion.Number}.\n\n{why}");
        ServiceLog.Write($"not started — the database is at {mismatch.DatabaseText}, and this client is {AppVersion.Number}");

        // Whether an update exists is the next thing whoever reads this will need, so it is said here too.
        if (mismatch.DatabaseIsAhead)
            await Console.Error.WriteLineAsync(await AppUpdater.DescribeForLogAsync(mismatch.Database, Errors));
    }

    public Task ChangesMissingAsync(string changes, string holder) =>
        SayAsync($"this build expects changes the database does not have ({changes}). " +
                 $"EVE Console on {holder} is running the background processes, and only it may change the schema: " +
                 "update it to this build, or stop it and start this one first.");

    public Task UpgradeFailedAsync(Exception error, string? backup) =>
        SayAsync($"the database could not be upgraded, and what was tried has been undone. {error.Message}"
               + (backup is null ? "" : $" A copy from before the upgrade is at {backup}."));

    private AppErrorLogger Errors => (AppErrorLogger)services.GetService(typeof(AppErrorLogger))!;

    private static async Task SayAsync(string line)
    {
        ServiceLog.Write(line);
        await Console.Error.WriteLineAsync($"EVE Console {AppVersion.Display}: {line}");
    }
}
