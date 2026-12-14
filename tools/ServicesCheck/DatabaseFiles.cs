using System.IO.Compression;
using EveConsole.Localization;
using EveConsole.Services;
using Microsoft.Data.Sqlite;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// The database file's own upkeep, on made-up SQLite files beside the check's database: what each
/// table costs, a shrink, a move to another folder, a check that it still opens, a damaged file set
/// aside and a backup restored over it, and the backups taken and pruned.
/// </summary>
internal static class DatabaseFileChecks
{
    public static async Task RunAsync(World world)
    {
        var dir = Path.Combine(world.Scratch, "dbfiles");
        Directory.CreateDirectory(dir);

        await SizeAsync(dir);
        Shrink(dir);
        Relocate(dir);
        Integrity(dir);
        await BackupAsync(world, dir);
        SqliteConnection.ClearAllPools();
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>A database of a few tables: a small one with an index, an empty one, and with
    /// <paramref name="big"/> two of more rows than are read in full, one of them without row ids.</summary>
    private static string MakeDb(string path, int rows = 50, bool big = false)
    {
        using var c = new SqliteConnection(SqliteMaintenance.ConnectionString(path));
        c.Open();
        Exec(c, """
            CREATE TABLE Kills (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Body BLOB);
            CREATE INDEX IX_Kills_Name ON Kills (Name);
            CREATE UNIQUE INDEX IX_Kills_Expr ON Kills (lower(Name), Id);
            CREATE TABLE Empty (Id INTEGER PRIMARY KEY);
            """);
        if (big) Exec(c, """
            CREATE TABLE Big (Id INTEGER PRIMARY KEY, Payload TEXT);
            CREATE TABLE Pairs (A INTEGER PRIMARY KEY, B TEXT) WITHOUT ROWID;
            """);
        using var tx = c.BeginTransaction();
        void Fill(string sql, int count, Func<int, object[]> values)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            var ps = Enumerable.Range(0, values(0).Length).Select(i => cmd.Parameters.Add(new SqliteParameter("$p" + i, null))).ToArray();
            for (var i = 0; i < count; i++)
            {
                var v = values(i);
                for (var j = 0; j < v.Length; j++) ps[j].Value = v[j];
                cmd.ExecuteNonQuery();
            }
        }
        Fill("INSERT INTO Kills (Name, Body) VALUES ($p0, $p1)", rows, i => [$"Kill {i:00000}", new byte[64]]);
        if (big)
        {
            Fill("INSERT INTO Big (Payload) VALUES ($p0)", 100_050, i => [new string('x', 20 + i % 7)]);
            Fill("INSERT INTO Pairs (A, B) VALUES ($p0, $p1)", 100_050, i => [i, "pair"]);
        }
        tx.Commit();
        return path;
    }

    // ── What each table costs ────────────────────────────────────────────────

    private static async Task SizeAsync(string dir)
    {
        var path = MakeDb(Path.Combine(dir, "size.db"), rows: 500, big: true);
        var said = new List<string>();
        var report = await new DatabaseSizeService().AnalyseAsync(path, new SyncProgress(said.Add));
        SqliteConnection.ClearAllPools();

        Equal("size: the file as SQLite has it", new FileInfo(path).Length, report.FileBytes);
        Check("size: used and free make up the file", report.UsedBytes + report.FreeBytes == report.FileBytes && report.PageSize > 0);
        Check("size: every table, the largest first", report.Tables.Select(t => t.Name).Order().SequenceEqual(["Big", "Empty", "Kills", "Pairs"])
                                                      && report.Tables.Zip(report.Tables.Skip(1)).All(p => p.First.TableTotalBytes >= p.Second.TableTotalBytes),
              string.Join(", ", report.Tables.Select(t => $"{t.Name}:{t.TableTotalBytes}")));
        var total = report.Tables.Sum(t => t.TableTotalBytes);
        Check("size: scaled to the pages in use", Math.Abs(total - report.UsedBytes) <= report.Tables.Count * 2, $"{total} vs {report.UsedBytes}");
        var kills = report.Tables.Single(t => t.Name == "Kills");
        Check("size: a small table read in full, its indexes counted", kills is { Rows: 500, Estimated: false, IndexCount: 2 } && kills.IndexBytes > 0 && kills.TableBytes > 0);
        Check("size: an empty table costs nothing", report.Tables.Single(t => t.Name == "Empty") is { Rows: 0, TableBytes: 0, IndexBytes: 0 });
        Check("size: a large table sampled", report.Tables.Single(t => t.Name == "Big") is { Rows: 100_050, Estimated: true, TableBytes: > 0 });
        Check("size: a large table without row ids sampled from its start", report.Tables.Single(t => t.Name == "Pairs") is { Rows: 100_050, Estimated: true, TableBytes: > 0 });
        Check("size: each table said as it is measured", said.Count == 4 && said[0] == string.Format(SettingsText.DbSizeMeasuringTable, "Big", 1, 4), string.Join(" | ", said));

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var cancelled = false;
        try { await new DatabaseSizeService().AnalyseAsync(path, null, cts.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        Check("size: cancelled", cancelled);
    }

    /// <summary>A progress that reports on the thread doing the work, so nothing arrives late.</summary>
    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) { lock (this) report(value); }
    }

    // ── Shrink ───────────────────────────────────────────────────────────────

    private static void Shrink(string dir)
    {
        var path = MakeDb(Path.Combine(dir, "shrink.db"), rows: 2_000);
        AppConfig.SetShrinkPending(false);
        Check("shrink: nothing asked for, nothing done", DatabaseShrinkService.RunIfPending(path) is { Ran: false });

        // Most of the rows gone: the pages they had are free, and a shrink gives them back.
        using (var c = new SqliteConnection(SqliteMaintenance.ConnectionString(path)))
        {
            c.Open();
            Exec(c, "DELETE FROM Kills WHERE Id > 100");
        }
        SqliteConnection.ClearAllPools();
        var steps = new List<double>();
        AppConfig.SetShrinkPending(true);
        var done = DatabaseShrinkService.RunIfPending(path, (pct, _) => steps.Add(pct));
        Check("shrink: smaller, and said so", done is { Ran: true, Succeeded: true } && done.AfterBytes < done.BeforeBytes && done.SavedBytes == done.BeforeBytes - done.AfterBytes
                                              && done.Message.Length > 0, $"{done.BeforeBytes} -> {done.AfterBytes}: {done.Message}");
        Check("shrink: step by step", steps.SequenceEqual([3, 5, 8, 90, 100]), string.Join(",", steps));
        Check("shrink: asked once, done once", !AppConfig.GetShrinkPending() && ReferenceEquals(DatabaseShrinkService.LastResult, done));
        Check("shrink: the safety copy gone once it is sound", !File.Exists(path + ".preshrink.bak"));
        Check("shrink: the rows kept", Count(path, "Kills") == 100);

        AppConfig.SetShrinkPending(true);
        Equal("shrink: no file", SettingsText.DbShrinkFileNotFound, DatabaseShrinkService.RunIfPending(Path.Combine(dir, "nowhere.db")).Message);

        var notDb = Path.Combine(dir, "notes.db");
        File.WriteAllText(notDb, "these are notes, not a database, and long enough to look like a file of some size");
        AppConfig.SetShrinkPending(true);
        var failed = DatabaseShrinkService.RunIfPending(notDb);
        Check("shrink: not a database, failed and said where the copy is", failed is { Ran: true, Succeeded: false } && failed.Message.Contains(notDb + ".preshrink.bak", StringComparison.Ordinal), failed.Message);

        // A database with no tables at all: sound to SQLite, and still not one to trust.
        var bare = Path.Combine(dir, "bare.db");
        using (var c = new SqliteConnection(SqliteMaintenance.ConnectionString(bare))) { c.Open(); Exec(c, "PRAGMA user_version = 3"); }
        SqliteConnection.ClearAllPools();
        AppConfig.SetShrinkPending(true);
        var empty = DatabaseShrinkService.RunIfPending(bare);
        Check("shrink: no tables, the copy kept", empty is { Ran: true, Succeeded: false } && empty.Message.Contains(SettingsText.DbShrinkVerifyNoTables, StringComparison.Ordinal)
                                                  && File.Exists(bare + ".preshrink.bak"), empty.Message);
        AppConfig.SetShrinkPending(false);
    }

    private static long Count(string path, string table)
    {
        using var c = new SqliteConnection(SqliteMaintenance.ConnectionString(path));
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
        var n = Convert.ToInt64(cmd.ExecuteScalar());
        c.Close();
        SqliteConnection.ClearAllPools();
        return n;
    }

    // ── A move to another folder ─────────────────────────────────────────────

    private static void Relocate(string dir)
    {
        // ⚠️ The move reads the database's place from the settings: pointed at a made-up one for
        // this, and back at the check's own after, whatever happens.
        var own = AppConfig.GetDbPath();
        try
        {
            var source = MakeDb(Path.Combine(dir, "move-from.db"));
            File.WriteAllText(source + "-shm", "");
            AppConfig.SetDbPath(source);
            Check("move: nothing asked for, nothing done", DatabaseRelocationService.RunIfPending() is { Ran: false });

            var taken = Path.Combine(dir, "taken.db");
            File.WriteAllText(taken, "");
            AppConfig.SetPendingRelocation(taken);
            Equal("move: somewhere already taken", string.Format(SettingsText.DbRelocateTargetExists, taken), DatabaseRelocationService.RunIfPending().Message);
            Check("move: asked once", AppConfig.GetPendingRelocation() is null && AppConfig.GetDbPath() == source);

            var target = Path.Combine(dir, "elsewhere", "moved.db");
            var steps = new List<double>();
            AppConfig.SetPendingRelocation(target);
            var moved = DatabaseRelocationService.RunIfPending((pct, _) => steps.Add(pct));
            Check("move: moved, and the settings follow", moved is { Ran: true, Succeeded: true } && moved.Message == string.Format(SettingsText.DbRelocateMovedTo, target)
                                                          && AppConfig.GetDbPath() == target && File.Exists(target) && !File.Exists(source), moved.Message);
            Check("move: the old sidecars gone", !File.Exists(source + "-shm"));
            Check("move: step by step", steps.SequenceEqual([5, 15, 85, 95, 100]) && ReferenceEquals(DatabaseRelocationService.LastResult, moved), string.Join(",", steps));
            Check("move: the rows kept", Count(target, "Kills") == 50);

            AppConfig.SetDbPath(Path.Combine(dir, "gone.db"));
            AppConfig.SetPendingRelocation(Path.Combine(dir, "anywhere.db"));
            Equal("move: no database to move", SettingsText.DbRelocateNotFound, DatabaseRelocationService.RunIfPending().Message);

            // A file that opens but holds no tables is not trusted at its new home: put back.
            var bare = Path.Combine(dir, "bare-move.db");
            using (var c = new SqliteConnection(SqliteMaintenance.ConnectionString(bare))) { c.Open(); Exec(c, "PRAGMA user_version = 3"); }
            SqliteConnection.ClearAllPools();
            AppConfig.SetDbPath(bare);
            var bareTarget = Path.Combine(dir, "elsewhere", "bare.db");
            AppConfig.SetPendingRelocation(bareTarget);
            var back = DatabaseRelocationService.RunIfPending();
            Check("move: no tables, put back where it was", back is { Ran: true, Succeeded: false } && File.Exists(bare) && !File.Exists(bareTarget)
                                                            && AppConfig.GetDbPath() == bare && back.Message.Contains(SettingsText.DbVerifyNoTables, StringComparison.Ordinal), back.Message);

            // A folder that cannot be made: failed, the settings as they were.
            var blocker = Path.Combine(dir, "a-file");
            File.WriteAllText(blocker, "");
            AppConfig.SetDbPath(MakeDb(Path.Combine(dir, "move-again.db")));
            AppConfig.SetPendingRelocation(Path.Combine(blocker, "inside", "moved.db"));
            var failed = DatabaseRelocationService.RunIfPending();
            Check("move: somewhere it cannot go", failed is { Ran: true, Succeeded: false } && AppConfig.GetDbPath() == Path.Combine(dir, "move-again.db")
                                                  && File.Exists(Path.Combine(dir, "move-again.db")), failed.Message);
        }
        finally
        {
            AppConfig.SetDbPath(own);
            AppConfig.ClearPendingRelocation();
        }
    }

    // ── Does it still open; set aside; restored ──────────────────────────────

    private static void Integrity(string dir)
    {
        Check("opens: no file yet is a first run", DatabaseIntegrityService.IsUsable(Path.Combine(dir, "first-run.db"), out var e1) && e1 is null);
        var empty = Path.Combine(dir, "zero.db");
        File.WriteAllBytes(empty, []);
        Check("opens: an empty file is a first run too", DatabaseIntegrityService.IsUsable(empty, out _));
        var good = MakeDb(Path.Combine(dir, "good.db"));
        Check("opens: a database", DatabaseIntegrityService.IsUsable(good, out _));
        var damaged = Path.Combine(dir, "damaged.db");
        File.WriteAllText(damaged, "page one replaced by something that is not a database header at all");
        Check("opens: a damaged file does not, and says why", !DatabaseIntegrityService.IsUsable(damaged, out var why) && why is { Length: > 0 });

        // Watched while the app runs: said once a spell, and again after it recovers.
        // Passes are counted by the file asked for, so each step waits for passes, not for time.
        var said = new List<string>();
        var watched = new[] { damaged };
        var passes = 0;
        string Watched() { Interlocked.Increment(ref passes); return Volatile.Read(ref watched[0]); }
        bool MorePasses(int n) { var from = Volatile.Read(ref passes); return SpinUntil(() => Volatile.Read(ref passes) >= from + n); }
        using (var cts = new CancellationTokenSource())
        {
            DatabaseIntegrityService.StartMonitoring(Watched, m => { lock (said) said.Add(m); }, TimeSpan.FromMilliseconds(20), cts.Token);
            var once = SpinUntil(() => { lock (said) return said.Count >= 1; });
            MorePasses(3);
            int afterSpell;
            lock (said) afterSpell = said.Count;
            Check("watched: damage said once, not every pass", once && afterSpell == 1, $"{afterSpell}");
            Volatile.Write(ref watched[0], good);
            MorePasses(2);
            Volatile.Write(ref watched[0], damaged);
            Check("watched: said again after it recovered", SpinUntil(() => { lock (said) return said.Count == 2; }));
            cts.Cancel();
        }
        Check("watched: when it happened", said.All(s => s.Contains("stopped being readable", StringComparison.Ordinal)));

        // Set aside with its sidecars, never deleted.
        File.WriteAllText(damaged + "-wal", "wal");
        File.WriteAllText(damaged + "-shm", "shm");
        var aside = DatabaseIntegrityService.Quarantine(damaged);
        Check("set aside: renamed, its sidecars with it", !File.Exists(damaged) && File.Exists(aside) && File.Exists(aside + "-wal") && File.Exists(aside + "-shm")
                                                          && Path.GetFileName(aside).StartsWith("damaged.damaged-", StringComparison.Ordinal));

        // A backup restored where the damaged one was.
        var backup = Path.Combine(dir, "damaged_backup_20261201_120000.db.gz");
        using (var src = File.OpenRead(good))
        using (var dst = File.Create(backup))
        using (var gz = new GZipStream(dst, CompressionLevel.Fastest))
            src.CopyTo(gz);
        var older = Path.Combine(dir, "damaged_backup_20261101_120000.db.gz");
        File.Copy(backup, older);
        var found = DatabaseIntegrityService.FindBackups(damaged);
        Check("backups: newest first", found.Select(b => Path.GetFileName(b.Path)).SequenceEqual(["damaged_backup_20261201_120000.db.gz", "damaged_backup_20261101_120000.db.gz"])
                                       && found[0].CompressedBytes > 0 && found[0].Display.Contains("MB", StringComparison.Ordinal));
        Check("backups: none in a folder that is not there", DatabaseIntegrityService.FindBackups(Path.Combine(dir, "no-such", "x.db")).Count == 0);
        File.WriteAllText(damaged + "-wal", "left over");
        DatabaseIntegrityService.RestoreFrom(found[0], damaged);
        Check("restored: it opens, with its rows, and no old journal", DatabaseIntegrityService.IsUsable(damaged, out _) && Count(damaged, "Kills") == 50
                                                                      && !File.Exists(damaged + "-wal") && !File.Exists(damaged + ".restoring"));

        var badBackup = Path.Combine(dir, "bad_backup_20261201_000000.db.gz");
        using (var dst = File.Create(badBackup))
        using (var gz = new GZipStream(dst, CompressionLevel.Fastest))
            gz.Write("not a database either, though it is compressed like one"u8);
        var target = Path.Combine(dir, "bad.db");
        var threw = false;
        try { DatabaseIntegrityService.RestoreFrom(new BackupOption(badBackup, DateTime.UtcNow, 1), target); }
        catch (InvalidDataException) { threw = true; }
        Check("restored: a backup that is itself unreadable is refused, nothing left behind", threw && !File.Exists(target) && !File.Exists(target + ".restoring"));
    }

    private static bool SpinUntil(Func<bool> condition, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > until) return false;
            Thread.Sleep(10);
        }
        return true;
    }

    // ── Backups taken and pruned ─────────────────────────────────────────────

    private static async Task BackupAsync(World world, string dir)
    {
        var prefs = world.Get<AppPreferencesService>();
        var backups = new DatabaseBackupService(prefs);
        var db = MakeDb(Path.Combine(dir, "kept.db"));

        await prefs.SetAsync(DatabaseBackupService.KeyEnabled, "false");
        Check("backup: switched off, never due", !backups.BackupEnabled && !backups.IsBackupDue());
        await prefs.SetAsync(DatabaseBackupService.KeyEnabled, null);
        await prefs.SetAsync(DatabaseBackupService.KeyLastTime, null);
        Check("backup: on by default, daily, seven kept, due when none taken",
              backups is { BackupEnabled: true, Interval: "daily", KeepCount: 7, LastBackupUtc: null } && backups.IsBackupDue());

        Check("backup: no file, no backup", await backups.BackupNowAsync(Path.Combine(dir, "none.db")) is null);

        // Eight older backups already there: one taken now, seven kept.
        for (var i = 1; i <= 8; i++) File.WriteAllText(Path.Combine(dir, $"kept_backup_2026110{i}_000000.db.gz"), "old");
        var taken = await backups.BackupNowAsync(db);
        Check("backup: taken beside the database", taken is not null && File.Exists(taken) && Path.GetFileName(taken).StartsWith("kept_backup_", StringComparison.Ordinal));
        var listed = backups.GetExistingBackups(db);
        Check("backup: the oldest pruned, the newest first", listed.Count == 7 && listed[0].FullName == taken && !File.Exists(Path.Combine(dir, "kept_backup_20261101_000000.db.gz")),
              string.Join(", ", listed.Select(f => f.Name)));
        Check("backup: when and how big, remembered", backups.LastBackupUtc is { } at && (DateTime.UtcNow - at).TotalMinutes < 5 && backups.LastSizeBytes == new FileInfo(taken!).Length);
        await using (var gz = new GZipStream(File.OpenRead(taken!), CompressionMode.Decompress))
        {
            var restored = Path.Combine(dir, "from-backup.db");
            await using (var dst = File.Create(restored)) await gz.CopyToAsync(dst);
            Check("backup: the database itself, whole", Count(restored, "Kills") == 50);
        }
        Check("backup: just taken, not due", !backups.IsBackupDue());
        Check("backup: none for a folder that is not there", backups.GetExistingBackups(Path.Combine(dir, "no-such", "x.db")).Count == 0);

        foreach (var (interval, hoursAgo, due) in new[] { ("hourly", 2.0, true), ("hourly", 0.5, false), ("daily", 25.0, true), ("weekly", 24 * 6.0, false),
                                                          ("weekly", 24 * 8.0, true), ("monthly", 24 * 29.0, false), ("monthly", 24 * 31.0, true) })
        {
            await prefs.SetAsync(DatabaseBackupService.KeyInterval, interval);
            await prefs.SetLongAsync(DatabaseBackupService.KeyLastTime, DateTime.UtcNow.AddHours(-hoursAgo).Ticks);
            Equal($"backup: {interval}, last {hoursAgo} h ago", due, backups.IsBackupDue());
        }
        await prefs.SetAsync(DatabaseBackupService.KeyInterval, null);

        // The hourly check waits its hour before the first look; stopped, it ends at once.
        backups.Start();
        backups.Start();
        var stop = backups.StopAsync();
        Check("backup: the hourly check stops at once", await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(10))) == stop);
        await backups.StopAsync();
    }
}
