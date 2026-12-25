using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// Imports a new SDE, and new Hoboleaks data, without being asked, when Settings → SDE says so. Runs on the client doing the
/// background work, which may have no window at all.
///
/// <para>Also refills SDE and Hoboleaks tables that an upgrade gave new columns, whatever the setting, where
/// there is no main window to do it (<c>MainWindow.HandleStartupFlowAsync</c> does it where there is one, with
/// its progress on the Settings screen).</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its token source lives until the process exits.")]
public sealed class SdeAutoUpdateService(
    SdeImportService                sde,
    HoboImportService               hobo,
    IDbContextFactory<AppDbContext> dbFactory,
    AppPreferencesService           prefs,
    AppErrorLogger                  errors)
{
    /// <summary>Shared by every client of the database, and read fresh: any of them may change it.</summary>
    public const string PrefKey = "sde.auto_apply";

    /// <summary>How often the setting is read, so that switching it on is acted on soon.</summary>
    private static readonly TimeSpan Pass = TimeSpan.FromMinutes(1);

    /// <summary>How often CCP is asked for a newer build: as often as each client's own check.</summary>
    private static readonly TimeSpan LookEvery = TimeSpan.FromHours(1);

    /// <summary>
    /// ⚠️ The longest wait after a failure. Each try downloads the whole SDE, so a build this version cannot
    /// read must not be fetched every hour for as long as the worker runs.
    /// </summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(24);

    private CancellationTokenSource? _cts;
    private Task?                    _loop;

    private bool           _sdeGrew, _hoboGrew, _wasOn;
    private int            _failures;
    private DateTimeOffset _nextLook;

    /// <param name="sdeGrew">The upgrade gave the SDE tables new, empty columns, and nobody else will refill them.</param>
    /// <param name="hoboGrew">The same for the Hoboleaks tables.</param>
    public void Start(bool sdeGrew = false, bool hoboGrew = false)
    {
        if (_cts is not null) return;
        _sdeGrew  |= sdeGrew;
        _hoboGrew |= hoboGrew;
        _cts  = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token), _cts.Token);
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync();
        if (_loop is not null)
            try { await _loop; } catch (OperationCanceledException) { /* that is what was asked */ }
        _cts.Dispose();
        _cts = null;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        // Start-up is busy enough without a download and an import on top.
        await Task.Delay(TimeSpan.FromSeconds(15), ct);
        while (true)
        {
            try { await PassAsync(DateTimeOffset.UtcNow, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { errors.Log("SdeImport", "looking for a new SDE", ex); }
            await Task.Delay(Pass, ct);
        }
    }

    /// <summary>One look: import if there is a reason to, and if it is time. True when something was imported.</summary>
    internal async Task<bool> PassAsync(DateTimeOffset now, CancellationToken ct)
    {
        var on = await prefs.ReadFreshAsync(PrefKey, ct) == "1";
        if (on && !_wasOn) { _nextLook = default; _failures = 0; }
        _wasOn = on;

        if ((!on && !_sdeGrew && !_hoboGrew) || now < _nextLook) return false;
        _nextLook = now + LookEvery;

        try
        {
            var newer    = on ? await NewerBuildAsync(ct) : null;
            var imported = false;

            if (_sdeGrew || newer is not null)
            {
                Say(newer is { } build ? $"importing SDE build {build}" : "importing the SDE again, for the columns the upgrade added");
                await sde.ImportAsync(new Progress<SdeImportProgress>(), ct);
                _sdeGrew = false;
                imported = true;
                Say("the SDE was imported");
            }
            if (_hoboGrew || (on && await HoboIsNewerAsync(ct)))
            {
                Say("importing the Hoboleaks data");
                await hobo.ImportAsync(new Progress<HoboImportProgress>(), ct);
                _hoboGrew = false;
                imported  = true;
                Say("the Hoboleaks data was imported");
                await SdeImportGate.AnnounceAsync();
            }

            _failures = 0;
            return imported;
        }
        catch (SdeImportRunningException)
        {
            // Somebody started it by hand. Look again when they may be done.
            _nextLook = now + Pass;
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _failures++;
            _nextLook = now + TimeSpan.FromHours(Math.Min(LongestWait.TotalHours, Math.Pow(2, Math.Min(_failures - 1, 10))));
            errors.Log("SdeImport", $"importing by itself; next try {_nextLook:u}", ex);
            return false;
        }
    }

    /// <summary>CCP's newest build when it is newer than the one stored, or none is; null otherwise, or when CCP could not be asked.</summary>
    private async Task<int?> NewerBuildAsync(CancellationToken ct)
    {
        if (await sde.GetLatestBuildInfoAsync(ct) is not { } latest) return null;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var stored = await db.SdeBuildInfos.AsNoTracking().Select(b => (int?)b.BuildNumber).FirstOrDefaultAsync(ct);
        return stored is null || stored < latest.BuildNumber ? latest.BuildNumber : null;
    }

    /// <summary>
    /// Whether Hoboleaks publishes something other than what is stored. ⚠️ A stored revision of zero is
    /// "unknown", not old (<see cref="Models.HoboBuildInfo.Revision"/>).
    /// </summary>
    private async Task<bool> HoboIsNewerAsync(CancellationToken ct)
    {
        if (await hobo.GetLatestMetaAsync(ct) is not { Revision: > 0 } latest) return false;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var stored = await db.HoboBuildInfos.AsNoTracking().Select(b => (long?)b.Revision).FirstOrDefaultAsync(ct);
        return stored is null || (stored > 0 && stored != latest.Revision);
    }

    /// <summary>For whoever looks after a worker with no window: its console, and the service's log.</summary>
    private static void Say(string what)
    {
        ServiceLog.Write(what);
        if (AppRuntime.IsHeadless) Console.WriteLine($"EVE Console: {what}");
    }
}
