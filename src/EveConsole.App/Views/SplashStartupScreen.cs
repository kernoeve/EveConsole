using Avalonia.Controls;
using Avalonia.Threading;
using EveConsole.Hosting;
using EveConsole.Localization;
using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Views;

/// <summary>
/// The start, watched from the splash. What has to be asked or said is a dialog over it.
///
/// <para>⚠️ Over it, and the splash stays up: a modal dialog must have a <em>visible</em> owner. Hiding the splash first
/// and then handing it to ShowDialog threw "Cannot show window with non-visible owner" — the recovery path failing in
/// place of the fault it exists to recover from.</para>
/// </summary>
public sealed class SplashStartupScreen(SplashWindow splash) : IStartupScreen
{
    /// <summary>⚠️ Made on the UI thread, which is where Progress takes each report.</summary>
    public IProgress<(double Pct, string Status)> Progress { get; } =
        new Progress<(double Pct, string Status)>(r => splash.ReportProgress(r.Pct, r.Status));

    public Task<bool> PasswordUnreadableAsync(SecretUnreadable why) => OnUi(async () =>
    {
        var ask = new DatabasePasswordDialog(why);
        await ask.ShowDialog(splash);
        return ask.CarryOn;
    });

    /// <summary>
    /// ⚠️ A dialog rather than a line on the splash. This is the one startup fault where the remedy usually sits in the
    /// same folder as the problem, and the app that would offer it is the app that will not start. Small red text behind
    /// a stalled splash tells the user their data is gone; this tells them where it went and what can be done about it.
    /// </summary>
    public Task<bool> RecoverDatabaseAsync(string path, string? error) => OnUi(async () =>
    {
        splash.ReportProgress(0, ShellText.SplashWaitingDatabase);
        var recovery = new DatabaseRecoveryDialog(path, error ?? ShellText.RecoveryReasonUnknown);
        await recovery.ShowDialog(splash);
        return recovery.Choice != DatabaseRecoveryChoice.Quit;
    });

    public Task<bool> ConfirmUpgradeAsync(string? from, string where) => OnUi(() =>
        new ConfirmDialog(
            string.Format(ShellText.UpgradeDatabaseQuestion, from ?? ShellText.DatabaseVersionUnrecorded, AppVersion.Number, where),
            title: ShellText.UpgradeDatabaseTitle).ShowDialog<bool>(splash));

    /// <summary>
    /// ⚠️ A database AHEAD of this build is the one mismatch this client can fix by itself, and it is the one every client
    /// meets when another upgrades a shared database first. The updater lives in the main window, which a stopped client
    /// never reaches, so this looks for the release there and then and offers it. The other direction is another
    /// client's to fix: a plain stop.
    ///
    /// <para>⚠️ Set never to run the background work, this client can't move the schema even with nobody else running, and
    /// can't reach Settings to change that: told where the setting is kept.</para>
    ///
    /// <para>⚠️ A worker's console says the same in English (ConsoleStartupScreen). A change to one is a change to the other.</para>
    /// </summary>
    public Task VersionMismatchAsync(VersionMismatch mismatch) => SayAsync(() =>
        mismatch.DatabaseIsAhead
            ? new UpdateRequiredDialog(
                string.Format(ShellText.VersionMismatchDatabaseAhead, mismatch.DatabaseText, AppVersion.Number),
                mismatch.Database, App.Services.GetRequiredService<AppErrorLogger>())
            : new FatalDialog(ShellText.VersionMismatchHeading, WorkerLease.StandsAside
                ? string.Format(ShellText.VersionMismatchStandingAside, mismatch.DatabaseText, AppVersion.Number, AppConfig.ConfigFilePath)
                : string.Format(ShellText.VersionMismatchWorkerBehind, mismatch.DatabaseText, AppVersion.Number)));

    public Task ChangesMissingAsync(string changes, string holder) => SayAsync(() =>
        new FatalDialog(ShellText.VersionMismatchHeading, string.Format(ShellText.SchemaBehindWorker, changes, holder)));

    public Task UpgradeFailedAsync(Exception error, string? backup) => SayAsync(() =>
        new FatalDialog(ShellText.UpgradeFailedHeading,
            string.Format(ShellText.UpgradeFailed, AppVersion.Number, error.Message)
            + (backup is null ? "" : "\n\n" + string.Format(ShellText.UpgradeFailedBackup, backup))));

    /// <summary>The last thing this start says. The dialogs are made on the UI thread, as every window must be.</summary>
    private Task SayAsync(Func<Window> dialog) => OnUi(async () =>
    {
        splash.ReportProgress(0, ShellText.SplashStoppingMismatch);
        await dialog().ShowDialog(splash);
        return true;
    });

    private static Task<T> OnUi<T>(Func<Task<T>> ask) => Dispatcher.UIThread.InvokeAsync(ask);
}
