using System.Text.Json.Nodes;
using EveConsole.Localization;
using EveConsole.Services;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// The settings file: every setting written and read back, the database password kept apart from
/// the file, service logins moved out of it, a damaged or held file read from its backup, a write
/// refused rather than wiping what could not be read. Then the data moving out of the install
/// folder, on scratch folders: what moves, what stays, what stops it and what is put back.
/// </summary>
internal static class ConfigChecks
{
    public static void Run(World world)
    {
        var path = AppConfig.ConfigFilePath;
        var kept = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            Settings();
            Graphics();
            Database();
            ServiceLogins();
            Damaged(path);
        }
        finally
        {
            // As the database and the other sections found it.
            AppConfig.WriteRefused = null;
            if (kept is not null) File.WriteAllBytes(path, kept);
        }
        DataFolder(world.Scratch);
    }

    /// <summary>The Graphics setting (#285): what is stored, what unknown values come to, the
    /// composition modes each choice hands Avalonia, and the names shown for each render timer.</summary>
    private static void Graphics()
    {
        Equal("graphics: Automatic when nothing is stored", GraphicsMode.Automatic, GraphicsMode.Chosen);
        Equal("graphics: three choices, Automatic first",
              "|directcomposition|redirection", string.Join("|", GraphicsMode.Choices().Select(c => c.Key)));
        Check("graphics: every choice has a name", GraphicsMode.Choices().All(c => c.ToString().Length > 0));

        GraphicsMode.Choose(GraphicsMode.Basic);
        Equal("graphics: Basic stored", GraphicsMode.Basic, GraphicsMode.Chosen);
        Check("graphics: a change asks for a restart", GraphicsMode.RestartNeeded);

        GraphicsMode.Choose("no-such-mode");
        Equal("graphics: an unknown choice is Automatic", GraphicsMode.Automatic, GraphicsMode.Chosen);
        Equal<string?>("graphics: Automatic leaves nothing stored", null, AppConfig.GetUiState(UiState.GraphicsMode));

        AppConfig.SetUiState(UiState.GraphicsMode, "no-such-mode");
        Equal("graphics: an unknown stored value reads as Automatic", GraphicsMode.Automatic, GraphicsMode.Chosen);

        // What Avalonia is handed: every list ends in the redirection surface, which always starts.
        GraphicsMode.Choose(GraphicsMode.DirectComposition);
        var modes = GraphicsMode.PlatformOptions()?.CompositionMode?.ToArray();
        Equal("graphics: DirectComposition, then the redirection surface", "DirectComposition,RedirectionSurface",
              modes is null ? "none" : string.Join(",", modes));
        Equal("graphics: the mode set up with is the one in force", GraphicsMode.DirectComposition, GraphicsMode.Active);
        Check("graphics: no restart once set up with the choice", !GraphicsMode.RestartNeeded);

        GraphicsMode.Choose(GraphicsMode.Basic);
        modes = GraphicsMode.PlatformOptions()?.CompositionMode?.ToArray();
        Equal("graphics: Basic is the redirection surface alone", "RedirectionSurface",
              modes is null ? "none" : string.Join(",", modes));

        GraphicsMode.Choose(GraphicsMode.Automatic);
        Check("graphics: Automatic hands Avalonia nothing", GraphicsMode.PlatformOptions() is null);
        Equal("graphics: back to Automatic", GraphicsMode.Automatic, GraphicsMode.Active);

        // The names shown for what this run got. Unknown timers, like the headless platform's, show nothing.
        Equal("graphics: WinUI's name", SettingsText.GraphicsModeWinUi, GraphicsMode.Label("WinUiCompositorConnection"));
        Equal("graphics: DirectComposition's name", SettingsText.GraphicsModeDirect, GraphicsMode.Label("DirectCompositionConnection"));
        Equal("graphics: the DXGI swap chain's name", SettingsText.GraphicsModeDxgi, GraphicsMode.Label("DxgiConnection"));
        Equal("graphics: the redirection surface's name", SettingsText.GraphicsModeBasic, GraphicsMode.Label("DefaultRenderTimer"));
        Equal("graphics: the UI-thread timer is the redirection surface", SettingsText.GraphicsModeBasic, GraphicsMode.Label("UiThreadRenderTimer"));
        Equal("graphics: no timer, no name", "", GraphicsMode.Label(null));
        Equal("graphics: an unknown timer, no name", "", GraphicsMode.Label("SomeOtherTimer"));
        Check("graphics: what is in use can be asked without Avalonia set up", GraphicsMode.InUse() is not null);
    }

    private static void Settings()
    {
        Equal("the profile's own file", Path.Combine(AppConfig.AppDataDir, "config.json"), AppConfig.ConfigFilePath);
        Check("a profile is never the portable file", !AppConfig.UsingPortableConfig);
        Equal("the profile's name is its folder's", "profile", AppConfig.ProfileName);

        var db = AppConfig.GetDbPath();
        AppConfig.SetDbPath(Path.Combine(AppConfig.AppDataDir, "elsewhere.db"));
        Equal("a database moved", Path.Combine(AppConfig.AppDataDir, "elsewhere.db"), AppConfig.GetDbPath());
        AppConfig.SetDbPath(db);

        AppConfig.SetWindowPosition(120, -40);
        Equal("the window's place", ((int, int)?)(120, -40), AppConfig.GetWindowPosition());
        AppConfig.SetAgentPanelWidth(388);
        Equal("the agent panel's width", (int?)388, AppConfig.GetAgentPanelWidth());
        AppConfig.SetMainWindow(10, 20, 1400, 900, "Maximized");
        Equal("the main window", ((int, int, int, int, string)?)(10, 20, 1400, 900, "Maximized"), AppConfig.GetMainWindow());

        AppConfig.SetRestorePending("  ");
        Equal("a blank restore is none", null, AppConfig.GetRestorePending());
        AppConfig.SetRestorePending(Path.Combine(AppConfig.AppDataDir, "backup.zip"));
        Equal("a restore waiting", Path.Combine(AppConfig.AppDataDir, "backup.zip"), AppConfig.GetRestorePending());
        AppConfig.SetRestorePending(null);
        Equal("the restore done", null, AppConfig.GetRestorePending());

        AppConfig.SetShrinkPending(true);
        Check("a shrink waiting", AppConfig.GetShrinkPending());
        AppConfig.SetShrinkPending(false);
        Check("the shrink done", !AppConfig.GetShrinkPending());

        AppConfig.SetPendingRelocation(Path.Combine(AppConfig.AppDataDir, "moved"));
        Equal("a move waiting", Path.Combine(AppConfig.AppDataDir, "moved"), AppConfig.GetPendingRelocation());
        AppConfig.ClearPendingRelocation();
        Equal("the move done", null, AppConfig.GetPendingRelocation());

        foreach (var on in new[] { true, false })
        {
            AppConfig.SetAlarmsMuted(on);
            AppConfig.SetKeepRunningInTray(on);
            AppConfig.SetNeverRunBackgroundWork(on);
            Check($"alarms muted, kept in the tray, never the worker: {on}",
                  AppConfig.GetAlarmsMuted() == on && AppConfig.GetKeepRunningInTray() == on && AppConfig.GetNeverRunBackgroundWork() == on);
        }
        Check("left off, they are not in the file", !File.ReadAllText(AppConfig.ConfigFilePath).Contains("keepRunningInTray", StringComparison.OrdinalIgnoreCase));
        Check("SQLite never stands aside from the work", !WorkerLease.StandsAside);

        // A server connection asks the server to notice a dead client in about a minute and a half, and to end a
        // transaction left idle — either one otherwise holds a snapshot that stops cleanup in every table.
        var plain = new Npgsql.NpgsqlConnectionStringBuilder(
            EveConsole.Data.AppDb.PostgresConnectionString("Host=db;Database=eve;Username=eve")).Options ?? "";
        Check("a server connection keeps UTC and ISO dates", plain.Contains("timezone=UTC") && plain.Contains("datestyle=ISO,MDY"));
        Check("and asks for keepalives and an idle-transaction limit",
              plain.Contains("tcp_keepalives_idle=60") && plain.Contains("tcp_keepalives_count=3") &&
              plain.Contains("idle_in_transaction_session_timeout=15min"));
        var own = new Npgsql.NpgsqlConnectionStringBuilder(EveConsole.Data.AppDb.PostgresConnectionString(
            "Host=db;Options='-c timezone=UTC -c tcp_keepalives_idle=300'")).Options ?? "";
        Check("options set by hand are kept, and only the missing ones added",
              own.Contains("tcp_keepalives_idle=300") && !own.Contains("tcp_keepalives_idle=60") &&
              own.Contains("tcp_keepalives_interval=10") && !own.Contains("datestyle"));

        // Compaction only for the pathological case: a table that is nearly all dead rows, and big enough to matter.
        const double Mb = 1024 * 1024;
        var (waste, total) = DatabaseHealthService.WasteOf(4664 * Mb, 36 * Mb, 0, 0);
        Check("a 4.6 GB table holding 36 MB of rows is compacted", DatabaseHealthService.WorthCompacting(waste, total));
        (waste, total) = DatabaseHealthService.WasteOf(3338 * Mb, 1200 * Mb, 0, 0);
        Check("a big table retention trims, about half free, is left to reuse its space", !DatabaseHealthService.WorthCompacting(waste, total));
        (waste, total) = DatabaseHealthService.WasteOf(200 * Mb, 1 * Mb, 0, 0);
        Check("a small table is never worth locking", !DatabaseHealthService.WorthCompacting(waste, total));
        (waste, total) = DatabaseHealthService.WasteOf(1 * Mb, 0.01 * Mb, 6178 * Mb, 0.2 * Mb);
        Check("dead long values count, from the TOAST side", DatabaseHealthService.WorthCompacting(waste, total));

        AppConfig.SetOverviewLayout("{\"columns\":3}");
        Equal("the Overview's layout", "{\"columns\":3}", AppConfig.GetOverviewLayout());
        AppConfig.SetOverviewLayout(" ");
        Equal("a blank layout is never set", null, AppConfig.GetOverviewLayout());

        AppConfig.SetUiState("check.panel", "open");
        AppConfig.SetUiState("check.period", "week");
        Equal("a remembered view", "open", AppConfig.GetUiState("check.panel"));
        AppConfig.SetUiState("check.panel", null);
        Check("one forgotten, the other kept", AppConfig.GetUiState("check.panel") is null && AppConfig.GetUiState("check.period") == "week");
        AppConfig.SetUiState("check.period", null);
        Equal("nothing remembered", null, AppConfig.GetUiState("check.period"));

        if (AppConfig.GameLogDirsFromEnv is null && AppConfig.ChatLogDirsFromEnv is null)
        {
            AppConfig.SetGameLogDirs(null);
            Equal("no game log folders is a real answer", "", AppConfig.GetGameLogDirs());
            AppConfig.SetGameLogDirs("C:\\Logs\\Game");
            AppConfig.SetChatLogDirs("C:\\Logs\\Chat");
            Check("this machine's log folders", AppConfig.GetGameLogDirs() == "C:\\Logs\\Game" && AppConfig.GetChatLogDirs() == "C:\\Logs\\Chat");
            AppConfig.SetChatLogDirs(null);
        }
        AppConfig.SetGameLogEnabled(false);
        AppConfig.SetChatLogEnabled(true);
        Check("the log imports on and off", AppConfig.GetGameLogEnabled() == false && AppConfig.GetChatLogEnabled() == true);
    }

    private static void Database()
    {
        if (Environment.GetEnvironmentVariable("EVECONSOLE_DB_CONNECTION") is { Length: > 0 }) return;

        AppConfig.SetDbBackend(DbBackend.Postgres, "Host=db.test;Username=check;Password=pw-check-01");
        Equal("pointed at a server", DbBackend.Postgres, AppConfig.GetDbBackend());
        Has("the password put back", AppConfig.GetPostgresConnection(), "pw-check-01");
        Has("the server kept", AppConfig.GetPostgresConnection(), "db.test");
        var file = File.ReadAllText(AppConfig.ConfigFilePath);
        var stored = JsonNode.Parse(file)!["postgresPassword"]?.GetValue<string>();
        if (SecretStore.IsProtected(stored))
        {
            Check("the password is not in the file", !file.Contains("pw-check-01", StringComparison.Ordinal));
            Equal("the password's protection", SecretStore.Available, AppConfig.PostgresPasswordProtection);
        }
        else
            Equal("no store: the password said to be unprotected", SecretProtection.None, AppConfig.PostgresPasswordProtection);
        Check("the connection kept without its password", JsonNode.Parse(file)!["postgresConnection"]!.GetValue<string>() is var kept
                                                          && kept.Contains("db.test", StringComparison.Ordinal) && !kept.Contains("pw-check", StringComparison.Ordinal));

        AppConfig.SetDbBackend(DbBackend.Sqlite);
        Equal("back to the file", DbBackend.Sqlite, AppConfig.GetDbBackend());
        Has("the server kept for going back", AppConfig.GetPostgresConnection(), "db.test");

        AppConfig.SetDbBackend(DbBackend.Postgres, "Host=db.test;Username=check");
        Check("a server with no password", AppConfig.GetPostgresConnection() is { } bare && !bare.Contains("Password", StringComparison.OrdinalIgnoreCase));

        AppConfig.SetDbBackend(DbBackend.Postgres, "this is no connection string");
        Equal("a connection it cannot read is kept as typed", "this is no connection string", AppConfig.GetPostgresConnection());
        AppConfig.SetDbBackend(DbBackend.Sqlite);
    }

    private static void ServiceLogins()
    {
        // A login saved in the settings before logins had a file of their own.
        var path = AppConfig.ConfigFilePath;
        var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        node["servicePasswords"] = new JsonObject { ["check-old-1"] = SecretStore.Protect("from-the-settings", "check-old-1") };
        File.WriteAllText(path, node.ToJsonString());

        Check("an old login is there", AppConfig.HasServicePassword("check-old-1"));
        Equal("an old login read back", "from-the-settings", AppConfig.GetServicePassword("check-old-1"));
        Check("and gone from the settings", !File.ReadAllText(path).Contains("servicePasswords", StringComparison.Ordinal));
        Check("into a file of their own", File.Exists(Path.Combine(AppConfig.AppDataDir, "service-secrets.json")));

        AppConfig.SetServicePassword("check-new-2", "pw-two");
        Check("a login saved", AppConfig.HasServicePassword("check-new-2") && AppConfig.GetServicePassword("check-new-2") == "pw-two");
        AppConfig.SetServicePassword("check-new-2", null);
        Check("a login removed", !AppConfig.HasServicePassword("check-new-2") && AppConfig.GetServicePassword("check-new-2") is null);
        Check("the other kept", AppConfig.HasServicePassword("check-old-1"));
        AppConfig.SetServicePassword("check-old-1", "");
        Check("removed by saving nothing", !AppConfig.HasServicePassword("check-old-1"));
    }

    private static void Damaged(string path)
    {
        var refused = new List<string>();
        AppConfig.WriteRefused = refused.Add;

        // Two writes, so the backup holds the first.
        AppConfig.SetAgentPanelWidth(301);
        AppConfig.SetAgentPanelWidth(302);
        Check("a backup left beside it", File.Exists(path + ".bak"));

        File.WriteAllText(path, "{ this is not json");
        Equal("a damaged file: read from its backup", (int?)301, AppConfig.GetAgentPanelWidth());
        File.WriteAllText(path, "null");
        Equal("a file saying null: its backup", (int?)301, AppConfig.GetAgentPanelWidth());

        // Written over by the next save, from what the backup held; then once more, so the backup
        // is good again.
        AppConfig.SetAgentPanelWidth(303);
        Equal("saved again over the damage", (int?)303, AppConfig.GetAgentPanelWidth());
        AppConfig.SetAgentPanelWidth(304);

        if (OperatingSystem.IsWindows())
        {
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Equal("a file held by another process: its backup", (int?)303, AppConfig.GetAgentPanelWidth());
                AppConfig.SetAgentPanelWidth(999);
            }
            Check("a write after a held read is refused, and said", refused.Count == 1 && refused[0].Contains("in use", StringComparison.Ordinal),
                  string.Join(" | ", refused));
            Equal("and the file is as it was", (int?)304, AppConfig.GetAgentPanelWidth());
        }

        // Somewhere to write that cannot be written: the swap file's name taken by a folder.
        Directory.CreateDirectory(path + ".tmp");
        refused.Clear();
        AppConfig.SetAgentPanelWidth(404);
        Directory.Delete(path + ".tmp");
        Check("a write that fails is said", refused.Count == 1 && refused[0].Contains("could not be saved", StringComparison.Ordinal), string.Join(" | ", refused));
        Equal("and the file is still as it was", (int?)304, AppConfig.GetAgentPanelWidth());

        File.Delete(path + ".bak");
        File.WriteAllText(path, "[1, 2");
        Equal("damaged with no backup: nothing set", null, AppConfig.GetAgentPanelWidth());
    }

    // ── The data out of the install folder ───────────────────────────────────

    private static void DataFolder(string scratch)
    {
        var root = Path.Combine(scratch, "local");
        string Install(string name) => Path.Combine(root, name, "EveConsole");
        string Data(string name) => Path.Combine(root, name, "EVE Console Data");

        static void Write(string path, string text = "x")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        // One folder for both, as on Linux.
        Equal("one folder for both", (Install("same") + Path.DirectorySeparatorChar, (string?)null), AppConfig.ResolveDataFolder(Install("same"), Install("same") + Path.DirectorySeparatorChar, move: true));
        Equal("a fresh machine", (Data("fresh"), (string?)null), AppConfig.ResolveDataFolder(Install("fresh"), Data("fresh"), move: true));

        // Only what Velopack keeps: nothing to move.
        var bare = Install("bare");
        Directory.CreateDirectory(Path.Combine(bare, "current"));
        Directory.CreateDirectory(Path.Combine(bare, "packages"));
        foreach (var f in new[] { "Update.exe", "EveConsole-1.0.0-full.nupkg", "velopack.log", ".betaId", AppConfig.MovedNoteName })
            Write(Path.Combine(bare, f));
        Equal("only the installer's own: nothing to move", (Data("bare"), (string?)null), AppConfig.ResolveDataFolder(bare, Data("bare"), move: true));

        // The data already in its new place, and more left behind: the new place, and said.
        var both = Install("both");
        Write(Path.Combine(both, "eveconsole.db"));
        Write(Path.Combine(Data("both"), "config.json"), "{}");
        var (bothDir, bothProblem) = AppConfig.ResolveDataFolder(both, Data("both"), move: true);
        Check("data in both: the new folder, the old named", bothDir == Data("both") && bothProblem?.Contains("eveconsole.db", StringComparison.Ordinal) == true, $"{bothDir} {bothProblem}");

        // Not the installed copy: the old folder, nothing moved.
        var stay = Install("stay");
        Write(Path.Combine(stay, "config.json"), "{}");
        Equal("a build that may not move: the old folder", (stay, (string?)null), AppConfig.ResolveDataFolder(stay, Data("stay"), move: false));
        Check("and nothing moved", File.Exists(Path.Combine(stay, "config.json")) && !Directory.Exists(Data("stay")));

        // Something of the same name already in the new place.
        var clash = Install("clash");
        Write(Path.Combine(clash, "agent-settings.json"));
        Write(Path.Combine(Data("clash"), "agent-settings.json"));
        var (clashDir, clashProblem) = AppConfig.ResolveDataFolder(clash, Data("clash"), move: true);
        Check("a name already taken: nothing moved", clashDir == clash && clashProblem?.Contains("already there", StringComparison.Ordinal) == true, $"{clashDir} {clashProblem}");

        // The move itself: the settings re-pointed where they named the old folder, nothing else.
        var from = Install("move");
        var to = Data("move");
        var elsewhere = Path.Combine(root, "D-drive", "mine.db");
        Write(Path.Combine(from, "config.json"),
              new JsonObject { ["dbPath"] = Path.Combine(from, "eveconsole.db"), ["dbPathElsewhere"] = elsewhere,
                               ["uiState"] = new JsonObject { ["folders"] = new JsonArray(from, Path.Combine(from, "Backups"), "plain") } }.ToJsonString());
        Write(Path.Combine(from, "config.json.bak"), new JsonObject { ["dbPath"] = Path.Combine(from, "eveconsole.db") }.ToJsonString());
        Write(Path.Combine(from, "eveconsole.db"));
        Write(Path.Combine(from, "Backups", "one.zip"));
        Write(Path.Combine(from, "Profiles", "dev", "config.json"), new JsonObject { ["dbPath"] = Path.Combine(from, "Profiles", "dev", "eveconsole.db") }.ToJsonString());
        Write(Path.Combine(from, "Profiles", "broken", "config.json"), "{ not json");
        Write(Path.Combine(from, "Update.exe"));
        Directory.CreateDirectory(Path.Combine(from, "current"));

        Equal("moved: the new folder", (to, (string?)null), AppConfig.ResolveDataFolder(from, to, move: true));
        Check("the data moved, folders and all", File.Exists(Path.Combine(to, "eveconsole.db")) && File.Exists(Path.Combine(to, "Backups", "one.zip"))
                                                  && !File.Exists(Path.Combine(from, "eveconsole.db")) && !Directory.Exists(Path.Combine(from, "Backups")));
        Check("the installer's own left", File.Exists(Path.Combine(from, "Update.exe")) && Directory.Exists(Path.Combine(from, "current")));
        Check("a note left for whoever looks", File.ReadAllText(Path.Combine(from, AppConfig.MovedNoteName)).Contains(to, StringComparison.Ordinal));
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(to, "config.json")))!;
        Equal("the database re-pointed", Path.Combine(to, "eveconsole.db"), config["dbPath"]!.GetValue<string>());
        Equal("a database somewhere else left alone", elsewhere, config["dbPathElsewhere"]!.GetValue<string>());
        Check("paths in a list re-pointed, the rest kept",
              config["uiState"]!["folders"]!.AsArray().Select(n => n!.GetValue<string>()).SequenceEqual([to, Path.Combine(to, "Backups"), "plain"]),
              config["uiState"]!["folders"]!.ToJsonString());
        Equal("the backup re-pointed too", Path.Combine(to, "eveconsole.db"),
              JsonNode.Parse(File.ReadAllText(Path.Combine(to, "config.json.bak")))!["dbPath"]!.GetValue<string>());
        Equal("a profile's own database re-pointed", Path.Combine(to, "Profiles", "dev", "eveconsole.db"),
              JsonNode.Parse(File.ReadAllText(Path.Combine(to, "Profiles", "dev", "config.json")))!["dbPath"]!.GetValue<string>());
        Equal("a damaged profile left as it was", "{ not json", File.ReadAllText(Path.Combine(to, "Profiles", "broken", "config.json")));
        Equal("moved already: nothing more", (to, (string?)null), AppConfig.ResolveDataFolder(from, to, move: true));

        // ⚠️ Windows only: there a file held open stops the move, and a folder holding one will not
        // be renamed. Elsewhere neither stops anything.
        if (!OperatingSystem.IsWindows()) return;

        var held = Install("held");
        Write(Path.Combine(held, "eveconsole.db"));
        using (new FileStream(Path.Combine(held, "eveconsole.db"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var (heldDir, heldProblem) = AppConfig.ResolveDataFolder(held, Data("held"), move: true);
            Check("a file in use: nothing moved", heldDir == held && heldProblem?.Contains("in use", StringComparison.Ordinal) == true, $"{heldDir} {heldProblem}");
        }

        var back = Install("back");
        Write(Path.Combine(back, "Alpha", "a.txt"));
        Write(Path.Combine(back, "Zulu", "z.txt"));
        Write(Path.Combine(back, "eveconsole.db"));
        using (new FileStream(Path.Combine(back, "Zulu", "z.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var (backDir, backProblem) = AppConfig.ResolveDataFolder(back, Data("back"), move: true);
            Check("a folder that will not move: put back as it was",
                  backDir == back && backProblem?.Contains("put back", StringComparison.Ordinal) == true
                  && File.Exists(Path.Combine(back, "Alpha", "a.txt")) && File.Exists(Path.Combine(back, "eveconsole.db"))
                  && !Directory.Exists(Path.Combine(Data("back"), "Alpha")), $"{backDir} {backProblem}");
        }
    }
}
