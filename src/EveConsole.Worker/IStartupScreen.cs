using EveConsole.Services;

namespace EveConsole.Hosting;

/// <summary>Why the start stops: this client's version and the database's do not go together.</summary>
/// <param name="Database">The version the database is at.</param>
/// <param name="DatabaseIsAhead">A newer build has changed it; otherwise the client doing the background work is on an older one.</param>
public sealed record VersionMismatch(Version Database, string DatabaseText, bool DatabaseIsAhead);

/// <summary>
/// Whoever is watching the start: the splash screen, or the console of a worker, which nobody may be watching.
///
/// <para>⚠️ Called from any thread. One with windows goes to its own.</para>
/// </summary>
public interface IStartupScreen
{
    /// <summary>How far the start has come, and what it is doing.</summary>
    IProgress<(double Pct, string Status)> Progress { get; }

    /// <summary>The database password is kept somewhere that will not give it. True to carry on without.</summary>
    Task<bool> PasswordUnreadableAsync(SecretUnreadable why);

    /// <summary>The database file does not open. True once it does: restored, or set aside for an empty one.</summary>
    Task<bool> RecoverDatabaseAsync(string path, string? error);

    /// <summary>The database is older than this build. True to upgrade it.</summary>
    /// <param name="from">Its version; null for a file from before versions were recorded in it.</param>
    Task<bool> ConfirmUpgradeAsync(string? from, string where);

    /// <summary>Said, and then the start stops.</summary>
    Task VersionMismatchAsync(VersionMismatch mismatch);

    /// <summary>The database lacks changes this build expects, and another client is the one that may make them. The start stops.</summary>
    Task ChangesMissingAsync(string changes, string holder);

    /// <summary>The upgrade failed and was undone. The start stops.</summary>
    Task UpgradeFailedAsync(Exception error, string? backup);
}

/// <summary>How the start-up of the database ended.</summary>
public enum StartupOutcome
{
    /// <summary>It is this build's, and open.</summary>
    Ready,
    /// <summary>The user chose not to go on.</summary>
    Quit,
    /// <summary>It cannot go on, and why has been said.</summary>
    Failed,
}
