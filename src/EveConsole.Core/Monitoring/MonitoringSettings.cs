using EveConsole.Services;

namespace EveConsole.Monitoring;

/// <summary>
/// Typed view over the game log importer's preference keys, wrapping
/// AppPreferencesService the same way SlackService wraps it for its own keys.
///
/// ESI session polling has no settings here — it runs as ordinary endpoints in
/// EsiPollingService, so its intervals live in the existing Timers settings.
/// </summary>
public sealed class MonitoringSettings(AppPreferencesService prefs)
{
    public const string KeyGameLogEnabled   = "gamelog.enabled";
    public const string KeyGameLogDirs      = "gamelog.dirs";
    public static readonly Setting<long> KeyFirstImportDays  = Setting.Long("gamelog.first_import_days", 30);
    public static readonly Setting<bool> KeyStoreUnmatched   = Setting.Bool("gamelog.store_unmatched", true);
    public static readonly Setting<long> KeyScanSeconds      = Setting.Long("gamelog.scan_seconds", 5);
    public static readonly Setting<bool> KeyHistoryImported  = Setting.Bool("gamelog.history_imported");

    public const string KeyChatEnabled       = "chatlog.enabled";
    public const string KeyChatChannels      = "chatlog.channels";
    public const string KeyChatDiscovered    = "chatlog.discovered_channels";
    public static readonly Setting<long> KeyChatHistoryDays   = Setting.Long("chatlog.history_days", 7);
    public const string KeyChatDirs          = "chatlog.dirs";
    public const string KeyChatIntelChannels = "chatlog.intel_channels";
    public const string KeyIntelRegions      = "chatlog.intel_regions";
    public const string KeyIntelWatermark    = "intel.last_message_id";

    /// <summary>
    /// ON by default. The auto-detected local folder starts being read as soon as the
    /// app runs, so new activity is captured without the user having to find a setting
    /// first. Only picks up activity from that point onward — anything already in the
    /// logs needs an explicit history import, which is never automatic.
    /// </summary>
    public bool GameLogEnabled
    {
        // Naming directories in the environment IS the instruction: nobody mounts a log folder
        // into a container, points the worker at it, and means for it to sit there unread.
        get => AppConfig.GameLogDirsFromEnv is not null
            || (AppConfig.GetGameLogEnabled() ?? prefs.GetBool(KeyGameLogEnabled, true));
        set => AppConfig.SetGameLogEnabled(value);
    }

    /// <summary>
    /// Directories to import from, newline-separated. May include UNC paths
    /// (<c>\\HOST\share\Gamelogs</c>) — that is how EVE clients on other machines are
    /// covered, with nothing installed on them.
    ///
    /// Empty means "use the auto-detected local folder".
    ///
    /// <para>⚠️ Per client, in the local config file. These name directories on a filesystem, and
    /// several clients can now share one database — a container reading <c>/mnt/xyz/eve</c> and a
    /// desktop reading <c>C:\Users\Name\Documents\EVE\logs</c> cannot both be described by one
    /// shared list. Read <see cref="Migrate"/> for what happens to a list configured before that
    /// was true.</para>
    /// </summary>
    public IReadOnlyList<string> GameLogDirectories
    {
        get => Split(AppConfig.GetGameLogDirs());
        set => AppConfig.SetGameLogDirs(value.Count == 0 ? "" : string.Join('\n', value));
    }

    private static string[] Split(string? value) =>
        (value ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Day window most recently chosen for a history import. Only a remembered UI
    /// value — the import itself is explicit and user-initiated, so this never causes
    /// anything to happen on its own.
    /// </summary>
    public int HistoryImportDays
    {
        get => Math.Clamp((int)prefs.Get(KeyFirstImportDays), 0, 3650);
        set => _ = prefs.SetAsync(KeyFirstImportDays, Math.Clamp(value, 0, 3650));
    }

    /// <summary>Set once a history import has completed, so the first-run prompt stops
    /// being offered.</summary>
    public bool HistoryImported
    {
        get => prefs.Get(KeyHistoryImported);
        set => _ = prefs.SetAsync(KeyHistoryImported, value);
    }

    /// <summary>
    /// Store lines no rule matched, as Kind = "unmatched".
    ///
    /// ON by default, and that default is deliberate. EVE's log format is undocumented
    /// and changes between client versions, and the rule set can only ever cover
    /// activity someone has actually done — an entire channel can be missing simply
    /// because that playstyle wasn't sampled. (Exactly this happened: (mining) and
    /// (bounty) lines were absent from a 900-file sample and only turned up across the
    /// full archive.) Keeping unmatched lines makes coverage gaps visible from real
    /// play instead of depending on someone thinking to look.
    /// </summary>
    public bool StoreUnmatched
    {
        get => prefs.Get(KeyStoreUnmatched);
        set => _ = prefs.SetAsync(KeyStoreUnmatched, value);
    }

    public int ScanSeconds
    {
        get => Math.Clamp((int)prefs.Get(KeyScanSeconds), 2, 300);
        set => _ = prefs.SetAsync(KeyScanSeconds, Math.Clamp(value, 2, 300));
    }

    // ── Chat logs ────────────────────────────────────────────────────────────
    //
    // Two independent gates, both of which must be satisfied before a single message
    // is stored: the feature must be enabled AND the channel must be on the allowlist.
    // Chat contains other people's words, including private conversations — which show
    // up as "Private Chat (2)", "Private Chat (3)" etc. Those are generic slot names
    // reused for different people over time, so one of them can span DMs with many
    // different players. "On" alone is never enough.

    /// <summary>OFF by default. Unlike game logs, this stores message content.</summary>
    public bool ChatEnabled
    {
        // ⚠️ Naming chat directories in the environment switches import on, and that is safe here
        // only because "on" has never been enough by itself: nothing is stored until a channel is
        // explicitly named, and the channel list is shared rather than local. A headless worker
        // told where the logs are still records nothing until somebody has chosen what to keep.
        get => AppConfig.ChatLogDirsFromEnv is not null
            || (AppConfig.GetChatLogEnabled() ?? prefs.GetBool(KeyChatEnabled, false));
        set => AppConfig.SetChatLogEnabled(value);
    }

    /// <summary>Channels the user has explicitly chosen to keep, newline-separated.
    /// EMPTY BY DEFAULT — an empty list stores nothing, even when enabled. Opting in
    /// is always a positive act of naming a channel.</summary>
    public IReadOnlyList<string> ChatChannels
    {
        get => (prefs.Get(KeyChatChannels) ?? "")
               .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        set => _ = prefs.SetAsync(KeyChatChannels, value.Count == 0 ? null : string.Join('\n', value));
    }

    /// <summary>
    /// Regions set by hand for an intel channel, by channel name — optional. Without them the
    /// channel's regions are learned from the systems it has reported. Shared like the channel
    /// list itself: every client parses the same channels the same way.
    ///
    /// <para>⚠️ For Settings. The parser reads <see cref="ReadIntelChannelRegionsAsync"/>: see
    /// <see cref="ReadIntelChannelsAsync"/> for why.</para>
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> IntelChannelRegions
    {
        get => ParseRegions(prefs.Get(KeyIntelRegions));
        set => _ = prefs.SetAsync(KeyIntelRegions, value.Count == 0 ? null
                    : System.Text.Json.JsonSerializer.Serialize(value.Where(kv => kv.Value.Count > 0)
                          .ToDictionary(kv => kv.Key, kv => kv.Value)));
    }

    /// <summary>
    /// Channels whose messages are parsed for intel. A subset of <see cref="ChatChannels"/> —
    /// a channel that is not being stored has nothing to parse — and empty by default, so
    /// intel parsing stays off until the user names a channel.
    ///
    /// <para>⚠️ For Settings. The parser reads <see cref="ReadIntelChannelsAsync"/>.</para>
    /// </summary>
    public IReadOnlyList<string> ChatIntelChannels
    {
        get => Split(prefs.Get(KeyChatIntelChannels));
        set => _ = prefs.SetAsync(KeyChatIntelChannels, value.Count == 0 ? null : string.Join('\n', value));
    }

    /// <summary>
    /// The intel channels as the database holds them now. Read by the parser at every pass.
    ///
    /// <para>⚠️ Never this process's copy, which is loaded once at startup. Only the worker parses, and
    /// a headless worker has no Settings: a channel ticked on another PC would not be seen there until it
    /// restarted. Worse than late: a pass reads only the channels it knows, moves the shared watermark to
    /// the last line it read, and the new channel's lines below that are never parsed at all.</para>
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadIntelChannelsAsync(CancellationToken ct = default) =>
        Split(await prefs.ReadFreshAsync(KeyChatIntelChannels, ct));

    /// <summary>The regions set by hand per intel channel, as the database holds them now; see
    /// <see cref="ReadIntelChannelsAsync"/>.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ReadIntelChannelRegionsAsync(CancellationToken ct = default) =>
        ParseRegions(await prefs.ReadFreshAsync(KeyIntelRegions, ct));

    private static Dictionary<string, IReadOnlyList<string>> ParseRegions(string? json)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (json is { Length: > 0 }
                && System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json) is { } read)
                foreach (var (channel, regions) in read)
                    if (regions.Count > 0) map[channel] = regions;
        }
        catch (System.Text.Json.JsonException) { /* unreadable: as if none were set */ }
        return map;
    }

    /// <summary>Highest ChatMessage.Id already considered for intel. A watermark rather than a
    /// left join because "clear" lines and unparseable chatter produce no report, and would
    /// otherwise be reconsidered on every pass forever.
    ///
    /// <para>⚠️ Read for display only. The parser reads it with <see cref="ReadIntelWatermarkAsync"/>
    /// and moves it with <see cref="AdvanceIntelWatermarkAsync"/>: whichever PC is the worker parses,
    /// and this copy is whatever it was when this process loaded its preferences.</para></summary>
    public long IntelWatermark => prefs.GetLong(KeyIntelWatermark, 0);

    /// <summary>The watermark as the database holds it now. Read at the start of every pass, so a
    /// PC that has just become the worker starts where the last one stopped.</summary>
    public Task<long> ReadIntelWatermarkAsync(CancellationToken ct = default) =>
        prefs.ReadFreshLongAsync(KeyIntelWatermark, 0, ct);

    /// <summary>Moves the watermark forward to <paramref name="messageId"/>, never back; the value it
    /// holds afterwards.</summary>
    public Task<long> AdvanceIntelWatermarkAsync(long messageId, CancellationToken ct = default) =>
        prefs.SetLongIfGreaterAsync(KeyIntelWatermark, messageId, ct);

    /// <summary>Back to the start, for a re-parse: the one move backwards there is.</summary>
    public Task ResetIntelWatermarkAsync() => prefs.SetLongAsync(KeyIntelWatermark, 0);

    /// <summary>Channel names found by the last discovery scan. Cached because
    /// enumerating a chat log folder is slow — tens of thousands of files, often on
    /// OneDrive — so it is an explicit user action rather than something done on open.</summary>
    public IReadOnlyList<string> ChatDiscoveredChannels
    {
        get => (prefs.Get(KeyChatDiscovered) ?? "")
               .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        set => _ = prefs.SetAsync(KeyChatDiscovered, value.Count == 0 ? null : string.Join('\n', value));
    }

    public int ChatHistoryDays
    {
        get => Math.Clamp((int)prefs.Get(KeyChatHistoryDays), 0, 3650);
        set => _ = prefs.SetAsync(KeyChatHistoryDays, Math.Clamp(value, 0, 3650));
    }

    /// <summary>Chat log folders. Empty means the auto-detected local one.</summary>
    /// <summary>⚠️ Per client, in the local config file — see <see cref="GameLogDirectories"/>.</summary>
    public IReadOnlyList<string> ChatDirectories
    {
        get => Split(AppConfig.GetChatLogDirs());
        set => AppConfig.SetChatLogDirs(value.Count == 0 ? "" : string.Join('\n', value));
    }

    /// <summary>
    /// Copies a log setup configured before these became per-client down into this machine's own
    /// config, once.
    ///
    /// <para>⚠️ Keyed on "never set here", not on "set to nothing". Somebody who deliberately
    /// clears the directory list on one client must not have the old shared list handed back to
    /// them on the next start — which is exactly what a null-or-empty test would do.</para>
    ///
    /// <para>The old preference is left where it is rather than deleted. Every other client on the
    /// database still has to make this same migration, and the one that happens to start first has
    /// no business taking the answer away from the rest.</para>
    /// </summary>
    public void Migrate()
    {
        if (AppConfig.GetGameLogDirs() is null && prefs.Get(KeyGameLogDirs) is { } gameDirs)
            AppConfig.SetGameLogDirs(gameDirs);

        if (AppConfig.GetChatLogDirs() is null && prefs.Get(KeyChatDirs) is { } chatDirs)
            AppConfig.SetChatLogDirs(chatDirs);

        if (AppConfig.GetGameLogEnabled() is null && prefs.Get(KeyGameLogEnabled) is not null)
            AppConfig.SetGameLogEnabled(prefs.GetBool(KeyGameLogEnabled, true));

        if (AppConfig.GetChatLogEnabled() is null && prefs.Get(KeyChatEnabled) is not null)
            AppConfig.SetChatLogEnabled(prefs.GetBool(KeyChatEnabled, false));
    }

    /// <summary>This computer's own chat log folder, then the configured ones. See
    /// <see cref="ResolveDirectories"/>.</summary>
    public IReadOnlyList<string> ResolveChatDirectories() =>
        LocalPlusConfigured(DefaultChatLogDirectory(), ChatDirectories);

    /// <summary>Sibling of the Gamelogs folder.</summary>
    public static string? DefaultChatLogDirectory() => FindLogSubfolder("Chatlogs");

    /// <summary>
    /// This computer's own game log folder when it can be found, then the configured ones.
    ///
    /// <para>⚠️ The configured list is IN ADDITION to the local folder. It used to replace it: add
    /// a share for a second PC and this PC's own clients stopped being read, with the settings
    /// tab still listing only folders that were fine. A configured path that is the local
    /// folder is listed once.</para>
    /// </summary>
    public IReadOnlyList<string> ResolveDirectories() =>
        LocalPlusConfigured(DefaultGameLogDirectory(), GameLogDirectories);

    /// <summary>True when <paramref name="dir"/> is the folder found automatically on this
    /// computer rather than one somebody configured.</summary>
    public static bool IsLocalDefault(string dir, string? local) =>
        local is not null && SamePath(dir, local);

    private static List<string> LocalPlusConfigured(string? local, IReadOnlyList<string> configured)
    {
        var dirs = new List<string>();
        if (local is not null) dirs.Add(local);
        foreach (var dir in configured)
            if (!dirs.Any(d => SamePath(d, dir)))
                dirs.Add(dir);
        return dirs;
    }

    /// <summary>Text-only comparison — no filesystem access, so a dead share costs nothing.</summary>
    private static bool SamePath(string a, string b)
    {
        static string Norm(string p)
        {
            try { p = Path.GetFullPath(p); } catch { /* keep it as typed */ }
            return p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return string.Equals(Norm(a), Norm(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>
    /// The usual local location. Null when it cannot be found — most often because
    /// Documents is redirected (OneDrive, corporate policy), which is the single most
    /// common reason the importer finds nothing. The settings tab shows the resolved
    /// path so this is visible rather than mysterious.
    /// </summary>
    public static string? DefaultGameLogDirectory() => FindLogSubfolder("Gamelogs");

    /// <summary>For the check programs only: the folder that stands in for EVE's "logs" folder on
    /// this computer, so a check reads made-up logs and never the machine's own. Null in the app.</summary>
    public static string? LogsFolderForChecks { get; set; }

    /// <summary>Locate a folder under EVE's logs directory, trying the usual places.
    /// Documents redirection (OneDrive, corporate policy) is the single most common
    /// reason nothing is found, so the OneDrive path is tried explicitly.</summary>
    private static string? FindLogSubfolder(string subfolder)
    {
        // A check's own made-up EVE logs folder stands in for this computer's: never a real one.
        if (LogsFolderForChecks is { } made)
            return Directory.Exists(Path.Combine(made, subfolder)) ? Path.Combine(made, subfolder) : null;
        return EveDocuments("logs", subfolder);
    }

    /// <summary>A folder of the ones the game keeps under "EVE" in the user's documents; null when
    /// it is in none of the usual places.</summary>
    public static string? EveDocuments(params string[] inside)
    {
        var candidates = new List<string>();

        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(docs))
            candidates.Add(Path.Combine([docs, "EVE", .. inside]));

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            candidates.Add(Path.Combine([profile, "OneDrive", "Documents", "EVE", .. inside]));
            candidates.Add(Path.Combine([profile, "Documents", "EVE", .. inside]));

            // The Mac client before its native port ran under a Windows layer and kept its
            // "Documents" inside its own drive image; older installs still write there.
            candidates.Add(Path.Combine([profile, "Library", "Application Support", "EVE Online", "p_drive",
                                         "User", "My Documents", "EVE", .. inside]));
        }

        foreach (var c in candidates)
        {
            try { if (Directory.Exists(c)) return c; }
            catch { /* unreachable path — keep looking */ }
        }

        return null;
    }
}
