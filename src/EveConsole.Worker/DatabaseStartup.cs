using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Monitoring;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Hosting;

/// <summary>
/// Brings the database up at the start, in two halves: what has to be done to it before anything opens it
/// (<see cref="PrepareFilesAsync"/>), and then whose schema it is and whether it is this build's
/// (<see cref="OpenAsync"/>). The same for a worker and for the desktop app; what differs is who is told, and asked.
/// </summary>
public sealed class DatabaseStartup(IServiceProvider services)
{
    /// <summary>
    /// Whether the upgrade at start added SDE or Hobo columns or tables to the database. A column added that way is
    /// empty until the matching import refills it, so that import runs in the background when either is true.
    /// </summary>
    public bool SdeSchemaGrew  { get; private set; }
    public bool HoboSchemaGrew { get; private set; }

    // ── Before anything opens it ──────────────────────────────────────────────

    /// <summary>
    /// The password, and what was asked for at the last run: moved, restored, shrunk. Then whether it opens at all.
    ///
    /// <para>⚠️ Order matters and cost two failed attempts to get right. The shrink rebuilds the database file and
    /// swaps it in, so it must run before ANYTHING opens it — and "before the schema pass" was not early enough: by
    /// then the container has handed out singletons, one of which was writing on the UI thread as the swap happened,
    /// leaving SQLite with a file replaced underneath it ("attempt to write a readonly database"). Here nothing has
    /// been made that could hold the file.</para>
    /// </summary>
    public static async Task<StartupOutcome> PrepareFilesAsync(IStartupScreen screen)
    {
        var p = StartupTrace.Marking(screen.Progress);

        // ⚠️ Before anything connects: the restore below is the first. A password kept in a desktop keyring that isn't
        // running here, or that didn't give it, or one protected for another account or computer, used to mean
        // connecting with none and stopping on the server's "no password has been provided", which says nothing about
        // where the password is.
        if (DbEngine.IsPostgres
            && await Task.Run(AppConfig.PostgresPasswordUnreadable) is var unreadable and not SecretUnreadable.None
            && !await screen.PasswordUnreadableAsync(unreadable))
            return StartupOutcome.Quit;

        // ⚠️ Relocation before shrink: asking for both should shrink the database at its new home, not the copy being
        // left behind. See DatabaseRelocationService for what happened when it ran any later than here.
        await Task.Run(() => DatabaseRelocationService.RunIfPending((pct, status) => p.Report((pct, status))));

        // ⚠️ A restore drops every object and recreates it, and the connection pool must not be holding the database
        // while that happens. It also has to run before the integrity check, or a database mid-restore would be
        // reported as damaged.
        if (AppConfig.GetRestorePending() is not null)
        {
            var restore = await PgRestoreService.RunIfPendingAsync(p);
            if (restore.Ran) p.Report((100, restore.Message));
        }

        if (AppConfig.GetShrinkPending()) await ShrinkAsync(p);

        // ⚠️ SQLite only. On a server the file at GetDbPath() is whatever this machine used before it moved — opening
        // it proves nothing about the database in use, and the pooled handle it left behind held a stale file open for
        // the life of the process, which is how a 958 MB leftover could not be deleted while the app was running.
        if (DbEngine.IsSqlite && !DatabaseIntegrityService.IsUsable(AppConfig.GetDbPath(), out var error)
            && !await screen.RecoverDatabaseAsync(AppConfig.GetDbPath(), error))
            return AppRuntime.IsHeadless ? StartupOutcome.Failed : StartupOutcome.Quit;

        return StartupOutcome.Ready;
    }

    private static async Task ShrinkAsync(IProgress<(double Pct, string Status)> p)
    {
        // A rebuild reports almost nothing of its own — VACUUM has no progress callback — so
        // the long middle phase would otherwise sit on one unchanging line for however many
        // minutes it takes. A ticking elapsed time is the difference between "working" and
        // "hung" to anyone watching, and this is precisely the wait that tempts a second
        // launch. The ticker only speaks while that phase is current, so it cannot talk over
        // the steps that do report.
        var startedAt = AppClock.UtcDateTime;
        var lastPct   = 0.0;

        var work = Task.Run(() => DatabaseShrinkService.RunIfPending(
            AppConfig.GetDbPath(),
            (pct, status) => { lastPct = pct; p.Report((pct, status)); }));

        // WaitAsync stops its timer when the work ends, where a raced Task.Delay runs on. The
        // filter keeps a TimeoutException thrown by the work itself from looping forever.
        while (!work.IsCompleted)
        {
            try { await work.WaitAsync(TimeSpan.FromSeconds(1)); }
            catch (TimeoutException) when (!work.IsCompleted)
            {
                if (lastPct is > 5 and < 85)
                    p.Report((lastPct, string.Format(ShellText.SplashShrinking, Elapsed(startedAt))));
            }
        }

        await work;
    }

    /// <summary>m:ss since a start time. Hand-formatted because ":" is a reserved character in
    /// TimeSpan custom format strings and an unescaped one throws at runtime, not at compile
    /// time — a trap worth not leaving in a path that only executes during a shrink.</summary>
    private static string Elapsed(DateTime startedUtc)
    {
        var span = AppClock.UtcDateTime - startedUtc;
        return $"{(int)span.TotalMinutes}:{span.Seconds:00}";
    }

    // ── Whose schema, and is it this build's? ─────────────────────────────────

    /// <summary>
    /// Takes the lease if it is free, upgrades the database if it is ours to upgrade, and stops the start where the
    /// two versions do not go together.
    ///
    /// <para>⚠️ Bringing the schema up IS the start of background processing, so the right to do it belongs to
    /// whichever client holds the worker lease — not to whoever happened to start first.</para>
    /// </summary>
    /// <param name="ct">
    /// A worker told to stop while it starts. It gives up between one step and the next, and while it waits for another
    /// client; an upgrade that has begun is finished.
    /// </param>
    public async Task<StartupOutcome> OpenAsync(IStartupScreen screen, CancellationToken ct = default)
    {
        var errors = services.GetRequiredService<AppErrorLogger>();
        var lease  = services.GetRequiredService<WorkerLease>();

        // ⚠️ Read BEFORE the lease is taken, and the order is not cosmetic. Taking the lease stamps this build's
        // version into that same row — so reading afterwards would hand every leader its own version back and the
        // "database is ahead" check below could never once fire.
        //
        // ⚠️ The RECORDED version, not a live worker's. It names the last build that owned the background processing,
        // which is the build the schema was made by, and that is still the right answer when nothing is running now.
        // It is, in effect, the database's own version.
        //
        // On SQLite there is no lease row; the file records its own version (DatabaseVersion), and a file from before
        // it did reads as "unrecorded" — older, and asked about.
        var holder = await WorkerLease.ReadStatusAsync(ct);
        string? dbVersion;
        var unrecorded = false;
        if (DbEngine.IsPostgres)
            dbVersion = holder?.Version;
        else
        {
            var lite = DatabaseVersion.ReadSqlite(AppConfig.GetDbPath());
            dbVersion  = lite?.Version;
            unrecorded = lite is { Fresh: false, Version: null };
        }

        if (!await MayUpgradeAsync(screen, holder, dbVersion, unrecorded)) return StartupOutcome.Quit;

        ct.ThrowIfCancellationRequested();
        var owns = await lease.AcquireAsync(ct);

        // Two clients started together on a new version: the version was read before either had the lease, and the one
        // that got it has recorded its own since. Read again, or this one stops over an old version that is no longer
        // there. Safe only here: a client that lost stamps nothing.
        for (var i = 0; i < 5 && !owns && DbEngine.IsPostgres && dbVersion != AppVersion.Number; i++)
        {
            if (i > 0) await Task.Delay(TimeSpan.FromSeconds(1), ct);
            dbVersion = (await WorkerLease.ReadStatusAsync(ct))?.Version ?? dbVersion;
        }

        if (MismatchOf(dbVersion, AppVersion.Number, owns) is { } mismatch)
        {
            errors.Log("Startup",
                mismatch.DatabaseIsAhead ? "database is ahead of this build" : "background processes are on an older build",
                new InvalidOperationException($"database is at {dbVersion}, this client is {AppVersion.Number}"));
            await screen.VersionMismatchAsync(mismatch);
            return StartupOutcome.Failed;
        }

        // ⚠️ The same question asked of the migrations, by a client that may not change the schema. Versions only tell
        // builds apart that have been numbered apart: a build from the same version with a table added — any
        // development build — passed the check above, found its table missing, and failed inside the worklist
        // generators instead, which is exactly the scattered breakage the version check exists to prevent. Two clients
        // started together also meet here, while the other is still applying them, so this waits before giving up — and
        // takes the work over, the upgrade with it, if the other is closed meanwhile.
        if (!owns && DbEngine.IsPostgres)
        {
            (var missing, owns) = await WaitForMigrationsAsync(screen, lease, errors, ct);
            if (missing.Count > 0)
            {
                errors.Log("Startup", "the database lacks migrations this build expects",
                    new InvalidOperationException($"missing migrations: {string.Join(", ", missing)}"));
                await screen.ChangesMissingAsync(
                    string.Join(", ", missing.Take(8)) + (missing.Count > 8 ? ", …" : ""), NameOf(await WorkerLease.ReadStatusAsync(ct)));
                return StartupOutcome.Failed;
            }
        }

        ct.ThrowIfCancellationRequested();
        var p = StartupTrace.Marking(screen.Progress);
        p.Report((5, ShellText.SplashInitializingDatabase));

        // On a thread-pool thread: it takes seconds, minutes for a large upgrade, and there may be a window to draw.
        try { await Task.Run(() => BringUp(owns, p, errors), ct); }
        catch (UpgradeFailedException failed)
        {
            // ⚠️ The app stops. Everything after this reads a schema that is not there.
            var why = failed.InnerException!;
            errors.Log("Startup", "upgrading the database", why);
            await screen.UpgradeFailedAsync(why, (why as DatabaseUpgradeException)?.Backup);
            return StartupOutcome.Failed;
        }

        ct.ThrowIfCancellationRequested();
        p.Report((80, ShellText.SplashLoadingSettings));
        await LoadSettingsAsync(errors);
        ct.ThrowIfCancellationRequested();
        return StartupOutcome.Ready;
    }

    /// <summary>
    /// An older database is upgraded only when the user says so.
    ///
    /// <para>⚠️ Asked BEFORE the lease is taken, and that order is the whole point. Winning the lease stamps this
    /// build's version into the database (WorkerLease.ClaimAsync), and every step after it brings the schema up — so a
    /// "no" given any later would leave the database half moved to a version the user declined. Nothing before this has
    /// written to it.</para>
    ///
    /// <para>Not asked when another client is already running the background work: it keeps the lease, this client could
    /// not upgrade anything, and the version check stops it. Nor when this client is set never to run them: it could
    /// not upgrade anything either.</para>
    /// </summary>
    private static async Task<bool> MayUpgradeAsync(IStartupScreen screen, BackgroundWorkerStatus? holder, string? dbVersion, bool unrecorded)
    {
        _ = Version.TryParse(dbVersion ?? "", out var was);
        _ = Version.TryParse(AppVersion.Number, out var now);
        var older = unrecorded || (was is not null && now is not null && was < now);
        if (!older || (holder is not null && WorkerLease.IsLive(holder)) || WorkerLease.StandsAside) return true;

        var where = DescribeDatabase();
        var step  = $"{dbVersion ?? "an unrecorded version"} → {AppVersion.Number}, {where}";
        if (!await screen.ConfirmUpgradeAsync(dbVersion, where))
        {
            // ⚠️ The file log, not the error log: the error log is a table in the very database the user just declined
            // to have changed.
            ServiceLog.Write($"database upgrade declined — {step}; exiting without changing it");
            return false;
        }
        ServiceLog.Write($"database upgrade — {step}");
        return true;
    }

    /// <summary>
    /// Which database: the server and database name on PostgreSQL — never the password — or the file's path.
    /// </summary>
    private static string DescribeDatabase()
    {
        if (!DbEngine.IsPostgres) return AppConfig.GetDbPath();
        try
        {
            var b = new Npgsql.NpgsqlConnectionStringBuilder(AppConfig.GetPostgresConnection() ?? "");
            return $"PostgreSQL {b.Host}/{b.Database}";
        }
        catch { return "PostgreSQL"; }
    }

    /// <summary>
    /// Whether the two versions stop the start, or null when they go together.
    ///
    /// <para>What counts as fatal depends on whether anybody else is already running the background processes, because
    /// that is what decides whether this client may move the schema at all.</para>
    ///
    /// <para>Nothing running, so this client took the lease: only a database AHEAD of this build is fatal. It carries
    /// schema changes this build knows nothing about, and migrating never moves a schema backwards. A database BEHIND
    /// it is the upgrade, and that path must stay open or a database can never move forward at all.</para>
    ///
    /// <para>Somebody else is running them, so this client may not touch the schema: then ANY mismatch is fatal, in
    /// both directions. Behind the database is the case above. Ahead of it is just as bad and far more likely — a build
    /// normally ships with schema changes, none of them have been made, and this client cannot make them.</para>
    ///
    /// <para>⚠️ Fatal, with nothing to click past. Neither direction fails loudly if it is allowed to run — both fail
    /// as scattered features quietly not working, which costs far more to diagnose than not starting does.</para>
    /// </summary>
    internal static VersionMismatch? MismatchOf(string? database, string app, bool ownsSchema)
    {
        if (!Version.TryParse(database ?? "", out var db) || !Version.TryParse(app, out var mine)) return null;

        var fatal = ownsSchema ? db > mine            // ours to upgrade, but never to undo
                               : database != app;     // not ours to fix, either way
        return fatal ? new VersionMismatch(db, database!, db > mine) : null;
    }

    /// <summary>
    /// This build's migrations that the database still lacks after two minutes of waiting for the client that may apply
    /// them, and whether this client has taken the work over instead. None when it cannot be told — the check itself
    /// never stops a start.
    /// </summary>
    private async Task<(IReadOnlyList<string> Missing, bool TookOver)> WaitForMigrationsAsync(
        IStartupScreen screen, WorkerLease lease, AppErrorLogger errors, CancellationToken ct)
    {
        var until = AppClock.UtcDateTime.AddMinutes(2);
        while (true)
        {
            try
            {
                var missing = await Task.Run(() =>
                {
                    using var scope = services.CreateScope();
                    return DatabaseUpgrade.Missing(scope.ServiceProvider.GetRequiredService<AppDbContext>());
                });
                if (missing.Count == 0 || AppClock.UtcDateTime > until) return (missing, false);
            }
            catch (Exception ex)
            {
                errors.Log("Startup", "checking the database's migrations", ex);
                return ([], false);
            }

            // Closed instead of updated, the other client leaves the work to whoever asks next, so ask again each time
            // round: asked once, this one waited beside a free lease and then gave up. ⚠️ Not when the database has
            // since been taken to a newer version: taking the lease would write ours over it.
            var holder = await WorkerLease.ReadStatusAsync(ct);
            if (WorkerLease.MayTakeOver(holder, AppVersion.Number) && await lease.AcquireAsync(ct)) return ([], true);

            screen.Progress.Report((3, string.Format(ShellText.SplashWaitingForUpgrade, NameOf(holder))));
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    private static string NameOf(BackgroundWorkerStatus? holder) => holder?.HostName is { Length: > 0 } host ? host : "?";

    // ── Bringing it up ────────────────────────────────────────────────────────

    /// <summary>The upgrade itself did not work, as against whatever else can go wrong around it.</summary>
    private sealed class UpgradeFailedException(Exception why) : Exception(why.Message, why);

    /// <summary>
    /// Creates or upgrades the database, and brings its rows along where a change of shape is not enough.
    ///
    /// <para>⚠️ Only the client holding the worker lease may, and that is the whole of the concurrency story. Several
    /// clients can be pointed at one database and start together — after a host reboots, say — and exactly one of them
    /// holds the right to issue DDL. The rest have already checked the recorded version, found it matches, and leave
    /// the schema alone.</para>
    /// </summary>
    private void BringUp(bool ownsSchema, IProgress<(double Pct, string Status)> p, AppErrorLogger errors)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // ⚠️ A zero-byte database file is worse than none: SqliteFile says why.
        if (!DbEngine.IsPostgres) SqliteFile.DiscardIfEmpty(AppConfig.GetDbPath());

        if (ownsSchema)
        {
            try
            {
                var upgrade = DatabaseUpgrade.Run(db, p, backup: true);
                DatabaseSeeds.Apply(db);
                Report(upgrade, errors);
                SdeSchemaGrew  = upgrade.SdeGrew;
                HoboSchemaGrew = upgrade.HoboGrew;
            }
            catch (Exception ex) { throw new UpgradeFailedException(ex); }

            BringRowsUp(db, errors);
        }

        // ⚠️ Last, once the schema is this build's: a SQLite file records the version that brought it up, which is what
        // the next start compares against — to ask before an upgrade, and to refuse an older build. PostgreSQL records
        // it with the lease.
        if (DbEngine.IsPostgres) return;
        try { DatabaseVersion.StampSqlite(db); }
        catch (Exception ex) { errors.Log("Startup", "recording the database version", ex); }
    }

    /// <summary>
    /// What the upgrade did, for whoever is asked about it later: the worker's log in full, and the error log for the
    /// parts that say something about this database.
    /// </summary>
    private static void Report(DatabaseUpgrade.Outcome upgrade, AppErrorLogger errors)
    {
        if (upgrade.Applied.Count == 0) return;
        if (upgrade.Was != DatabaseUpgrade.State.New)
            errors.Note("Startup", "database upgraded",
                $"Applied {string.Join(", ", upgrade.Applied)}." + (upgrade.Backup is null ? "" : $" Copy made first: {upgrade.Backup}"));
        if (upgrade.BackupProblem is not null)
            errors.Warn("Startup", "no copy of the database was made before upgrading it", upgrade.BackupProblem);
        if (upgrade.Was == DatabaseUpgrade.State.Legacy && upgrade.Repaired.Count > 0)
            errors.Note("Startup", "added to the database, which lacked it", string.Join("; ", upgrade.Repaired));
        if (upgrade.Differs.Count > 0)
            errors.Note("Startup", "columns of another type than a new database has", string.Join("; ", upgrade.Differs));
        ServiceLog.Write($"database brought up to date: {string.Join(", ", upgrade.Applied)}");
    }

    /// <summary>The rows themselves, where a change of shape is not enough. Each does nothing once it has been done.</summary>
    private void BringRowsUp(AppDbContext db, AppErrorLogger errors)
    {
        // What the services cost, which every cost is worked out from.
        //
        // Insert-if-absent, so a capsuleer's corrections are never overwritten, and the unique
        // index settles any race between two clients starting together.
        ServiceRateSeeds.Apply(db);

        // Ship Undocks alarms saved on the check's first shape (unfit / fuel_below /
        // ammo_below) are rewritten to its choices, once, so they go on meaning what they
        // meant rather than quietly widening to "any undock".
        try
        {
            foreach (var alarm in db.Alarms.Where(a => a.ConditionType == "ship_undock").ToList())
                if (EveConsole.Alarms.Conditions.ShipUndockCondition.UpgradeConfig(alarm.ConditionJson) is { } upgraded)
                    alarm.ConditionJson = upgraded;
            db.SaveChanges();
        }
        catch (Exception ex) { errors.Log("Alarms", "upgrading ship_undock alarms", ex); }

        // Intel report alarms saved before they could watch characters (a comma list and
        // one ranged system) are rewritten to "around Systems", once, so they go on
        // watching their systems rather than turning into the new default.
        try
        {
            foreach (var alarm in db.Alarms.Where(a => a.ConditionType == "intel").ToList())
                if (EveConsole.Alarms.Conditions.IntelCondition.UpgradeConfig(alarm.ConditionJson) is { } upgraded)
                    alarm.ConditionJson = upgraded;
            db.SaveChanges();
        }
        catch (Exception ex) { errors.Log("Alarms", "upgrading intel alarms", ex); }

        try { AssetLocations.FillMissing(db); }
        catch (Exception ex) { errors.Log("AssetLocations", "FillMissing", ex); }

        // Each owner's assets kept as polled, and what has happened since written on top
        // (see AssetActivity). In the background: the first start after this upgrade copies
        // every owner's rows, and nothing on screen should wait for that. Logs its own errors.
        var assetActivity = services.GetRequiredService<AssetActivity>();
        _ = Task.Run(() => assetActivity.UpgradeAsync());

        // The layout templates that ship with the app, into the person's own folder of them.
        _ = Task.Run(async () =>
        {
            try { await EveConsole.Services.ClientLayouts.LayoutTemplates.CopyShippedAsync(); }
            catch (Exception ex) { errors.Log("ClientLayouts", "copying the shipped layout templates", ex); }
        });

        // Intel sighting keys changed shape again — from "intel:<time>|<reporter>|<system>"
        // to "intel:<system>|<five-minute slice>|<pilots>", so that three people calling
        // the same pilot are one sighting and nobody is named for reporting. An alarm
        // still holding keys of the old shape is re-primed, so the first evaluation banks
        // what is in its two-hour window instead of announcing all of it, and the old
        // keys go. Both engines — the previous key migration lived in the SQLite list
        // alone and a server install never had it. No-ops once no old keys remain.
        try
        {
            db.Database.ExecuteSqlRaw("""UPDATE "Alarms" SET "Primed" = FALSE WHERE "ConditionType" = 'intel' AND EXISTS (SELECT 1 FROM "AlarmSeenKeys" k WHERE k."AlarmId" = "Alarms"."Id" AND k."MatchKey" LIKE 'intel:____-__-__T%')""");
            db.Database.ExecuteSqlRaw("""DELETE FROM "AlarmSeenKeys" WHERE "MatchKey" LIKE 'intel:____-__-__T%'""");
        }
        catch (Exception ex) { errors.Log("Alarms", "intel key migration", ex); }

        // And again when intel alarms began matching on intel as it stands now, keyed by
        // episode (a pilot's stay, a count's band, a flag's episode, a kill): once per
        // database, so the first evaluation of each banks what is live instead of saying it.
        try
        {
            EveConsole.Alarms.Conditions.IntelCondition.RePrimeForEpisodeKeys(db);
        }
        catch (Exception ex) { errors.Log("Alarms", "intel episode key migration", ex); }
    }

    /// <summary>What everything else reads from memory.</summary>
    private async Task LoadSettingsAsync(AppErrorLogger errors)
    {
        var timers = services.GetRequiredService<TimerSettingsService>();
        await timers.LoadAsync();
        try
        {
            var endpoints = services.GetRequiredService<EsiPollingService>();
            await timers.ForgetMinuteRoundingAsync(endpoints.CharacterEndpointInfos.Concat(endpoints.CorpEndpointInfos));
        }
        catch (Exception ex) { errors.Log("Timers", "minute rounding", ex); }

        await services.GetRequiredService<AppPreferencesService>().LoadAsync();

        // ⚠️ Immediately after the preferences load and before anything reads a log directory. The log setup used to
        // live in the shared preferences; it is now this machine's own, and a client that has never had one adopts
        // whatever was configured before the change so that nobody's directories quietly stop being watched.
        services.GetRequiredService<MonitoringSettings>().Migrate();

        await services.GetRequiredService<CorpTop10ExcludeService>().LoadAsync();
    }
}
