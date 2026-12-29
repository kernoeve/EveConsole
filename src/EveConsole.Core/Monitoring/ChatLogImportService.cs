using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI.Reactive;
using EveConsole.Localization;

namespace EveConsole.Monitoring;

/// <summary>
/// Imports EVE chat logs into the ChatMessages table.
///
/// ⚠ PRIVACY — this is why the service is shaped the way it is.
/// Chat logs contain other people's words, including private conversations, which
/// appear as channels named "Private Chat (2)", "Private Chat (3)" and so on. Those are
/// generic slot names reused for different people over time, so a single one can span
/// DMs with many different players. So there are TWO independent gates, and both must
/// be satisfied before a single row is written:
///   1. the feature is enabled — off by default, and
///   2. the channel is on an explicit allowlist — empty by default.
/// Enabling alone stores nothing. The allowlist is matched against the channel name
/// taken from the FILENAME, so a non-allowed channel's file is never even opened.
///
/// Read-only, like the game log importer: nothing is written back to any EVE file.
/// Mechanics (encoding, offsets, partial lines) come from LogFileCursor, shared with
/// the game log importer so the two cannot drift.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public sealed class ChatLogImportService : ReactiveObject
{
    /// <summary>Tail mode only looks at files touched this recently.</summary>
    private const int TailWindowMinutes = 180;

    private const int InsertBatchSize = 500;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MonitoringSettings   _settings;
    private readonly AppErrorLogger       _errorLogger;

    private CancellationTokenSource? _cts;
    private Task?                    _runTask;
    private CancellationTokenSource? _importCts;

    public ChatLogImportService(
        IServiceScopeFactory scopeFactory,
        MonitoringSettings   settings,
        AppErrorLogger       errorLogger)
    {
        _scopeFactory = scopeFactory;
        _settings     = settings;
        _errorLogger  = errorLogger;
    }

    /// <summary>Run after each tail pass with the number of messages it stored — intel parsing,
    /// wired at startup. Kept as a hook so this service knows nothing about intel.</summary>
    public Func<int, CancellationToken, Task>? AfterTail { get; set; }

    /// <summary>
    /// Told, with the number of messages stored, when a history import has finished: intel, wired at
    /// startup. A hand-off, never awaited.
    ///
    /// <para>⚠️ Not <see cref="AfterTail"/>. The tail loop runs on a background thread and may wait for the
    /// parse; a history import is started from a Settings button and runs on the UI thread, so awaiting
    /// the parse of thousands of lines there would freeze the window, and hold the import "busy" (which
    /// pauses the tail loop) for as long. Whatever is hooked here must start its own work elsewhere and
    /// return at once.</para>
    /// </summary>
    public Action<int>? AfterHistoryImport { get; set; }

    // ── Observable state ─────────────────────────────────────────────────────

    private string _statusText = SettingsText.ChatLogStatusDisabled;
    public string StatusText
    {
        get => _statusText;
        private set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
    }

    private int _progressCurrent;
    public int ProgressCurrent
    {
        get => _progressCurrent;
        private set => this.RaiseAndSetIfChanged(ref _progressCurrent, value);
    }

    private int _progressTotal = 1;
    public int ProgressTotal
    {
        get => _progressTotal;
        private set => this.RaiseAndSetIfChanged(ref _progressTotal, value);
    }

    private string _progressText = "";
    public string ProgressText
    {
        get => _progressText;
        private set => this.RaiseAndSetIfChanged(ref _progressText, value);
    }

    // ── Lifecycle ────────────────────────────────────────────────────────────

    public void Start()
    {
        if (_cts is not null) return;
        _cts     = new CancellationTokenSource();
        _runTask = Task.Run(() => RunAsync(_cts.Token), _cts.Token);
    }

    public async Task StopAsync()
    {
        if (_importCts is { } importCts) await importCts.CancelAsync();
        if (_cts is null) return;

        await _cts.CancelAsync();
        if (_runTask is not null)
            try { await _runTask; } catch (OperationCanceledException) { }

        _cts?.Dispose();
        _cts     = null;
        _runTask = null;
        StatusText = SettingsText.ChatLogStatusStopped;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (_settings.ChatEnabled && !IsBusy)
            {
                try
                {
                    var stored = await TailAsync(ct);

                    // Intel parsing runs on the same pass that stored the messages, so a
                    // sighting reaches the map as soon as it is logged. It fails independently:
                    // a parsing problem must not stop chat being imported.
                    if (AfterTail is { } hook)
                    {
                        try { await hook(stored, ct); }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception ex)
                        {
                            _errorLogger.Log(nameof(ChatLogImportService), "AfterTail", ex);
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    StatusText = string.Format(SettingsText.ChatLogStatusError, Truncate(ex.Message));
                    _errorLogger.Log(nameof(ChatLogImportService), nameof(RunAsync), ex);
                }
            }
            else if (!_settings.ChatEnabled)
            {
                StatusText = SettingsText.ChatLogStatusDisabled;
            }

            await Task.Delay(TimeSpan.FromSeconds(_settings.ScanSeconds), ct);
        }
    }

    // ── Allowlist ────────────────────────────────────────────────────────────

    /// <summary>Both gates. Deliberately a single place, so no code path can skip one.</summary>
    private bool IsAllowed(string channelName)
    {
        if (!_settings.ChatEnabled) return false;

        var allowed = _settings.ChatChannels;
        if (allowed.Count == 0) return false;   // empty allowlist stores nothing

        return allowed.Contains(channelName, StringComparer.OrdinalIgnoreCase);
    }

    // ── Discovery ────────────────────────────────────────────────────────────

    /// <summary>
    /// Channel names present in the chat log folders, from filenames only — no file is
    /// opened. Explicit and cached rather than automatic: these folders hold tens of
    /// thousands of files and often live on OneDrive, where enumeration is slow.
    /// </summary>
    public async Task<IReadOnlyList<string>> DiscoverChannelsAsync(CancellationToken ct = default)
    {
        IsBusy       = true;
        ProgressText = SettingsText.ChatLogScanningFolders;

        try
        {
            var channels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await Task.Run(() =>
            {
                foreach (var dir in _settings.ResolveChatDirectories())
                {
                    try
                    {
                        if (!Directory.Exists(dir)) continue;
                        foreach (var path in Directory.EnumerateFiles(dir, "*.txt"))
                        {
                            ct.ThrowIfCancellationRequested();
                            var name = ChatLogRules.ChannelNameFromFile(path);
                            if (!string.IsNullOrWhiteSpace(name)) channels.Add(name);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        _errorLogger.Log(nameof(ChatLogImportService), $"Discover {dir}", ex);
                    }
                }
            }, ct);

            var sorted = channels.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
            _settings.ChatDiscoveredChannels = sorted;

            ProgressText = string.Format(SettingsText.ChatLogChannelsFound, sorted.Count);
            StatusText   = ProgressText;
            return sorted;
        }
        catch (Exception ex)
        {
            ProgressText = string.Format(SettingsText.ChatLogDiscoveryFailed, Truncate(ex.Message));
            _errorLogger.Log(nameof(ChatLogImportService), nameof(DiscoverChannelsAsync), ex);
            return [];
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ── Tail ─────────────────────────────────────────────────────────────────

    /// <summary>Reads what is new in the recent logs; the number of messages stored.</summary>
    private async Task<int> TailAsync(CancellationToken ct)
    {
        var dirs = _settings.ResolveChatDirectories();
        if (dirs.Count == 0) { StatusText = SettingsText.ChatLogStatusNoFolder; return 0; }

        if (_settings.ChatChannels.Count == 0)
        {
            StatusText = SettingsText.ChatLogStatusNoChannels;
            return 0;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var cutoff   = AppClock.UtcDateTime.AddMinutes(-TailWindowMinutes);
        var imported = 0;

        foreach (var dir in dirs)
        {
            ct.ThrowIfCancellationRequested();

            List<FileInfo> files;
            try
            {
                if (!Directory.Exists(dir)) continue;
                files = LogFileCursor.RecentFiles(dir, cutoff)
                            // Allowlist applied on the FILENAME, so a channel that is
                            // not selected is never opened.
                            .Where(f => IsAllowed(ChatLogRules.ChannelNameFromFile(f.FullName)))
                            .ToList();
            }
            catch (Exception ex)
            {
                _errorLogger.Log(nameof(ChatLogImportService), $"Enumerate {dir}", ex);
                continue;
            }

            foreach (var fi in files)
            {
                ct.ThrowIfCancellationRequested();
                imported += await SafeImportAsync(db, fi, ct);
            }
        }

        StatusText = imported > 0
            ? string.Format(SettingsText.ChatLogStatusNew, imported)
            : string.Format(SettingsText.ChatLogStatusWatching, _settings.ChatChannels.Count);
        return imported;
    }

    // ── History import ───────────────────────────────────────────────────────

    /// <summary>How many files a history import would open, after the allowlist.</summary>
    public int EstimateHistoryFiles(int days)
    {
        var cutoff = days <= 0 ? DateTime.MinValue : AppClock.UtcDateTime.AddDays(-days);
        var count  = 0;

        foreach (var dir in _settings.ResolveChatDirectories())
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                count += new DirectoryInfo(dir).EnumerateFiles("*.txt")
                             .Count(f => f.LastWriteTimeUtc >= cutoff
                                      && IsAllowed(ChatLogRules.ChannelNameFromFile(f.FullName)));
            }
            catch { /* unreachable path contributes nothing */ }
        }

        return count;
    }

    public void CancelImport() => _importCts?.Cancel();

    public async Task ImportHistoryAsync(int days)
    {
        if (IsBusy) return;

        if (_settings.ChatChannels.Count == 0)
        {
            StatusText = SettingsText.ChatLogSelectChannelFirst;
            return;
        }

        _importCts = new CancellationTokenSource();
        var ct     = _importCts.Token;
        var stored = 0;

        IsBusy          = true;
        ProgressCurrent = 0;
        ProgressTotal   = 1;
        ProgressText    = SettingsText.ChatLogScanningFolders;

        try
        {
            var cutoff = days <= 0 ? DateTime.MinValue : AppClock.UtcDateTime.AddDays(-days);
            var files  = new List<FileInfo>();

            foreach (var dir in _settings.ResolveChatDirectories())
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    files.AddRange(new DirectoryInfo(dir).EnumerateFiles("*.txt")
                        .Where(f => f.LastWriteTimeUtc >= cutoff
                                 && IsAllowed(ChatLogRules.ChannelNameFromFile(f.FullName))));
                }
                catch (Exception ex)
                {
                    _errorLogger.Log(nameof(ChatLogImportService), $"Enumerate {dir}", ex);
                }
            }

            // Oldest first, so a cancelled import leaves a contiguous span of history.
            files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));

            ProgressTotal = Math.Max(1, files.Count);
            var imported  = 0;

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            for (var i = 0; i < files.Count; i++)
            {
                if (ct.IsCancellationRequested) break;

                var fi = files[i];
                ProgressCurrent = i + 1;
                ProgressText    = string.Format(SettingsText.LogImportFileProgress, i + 1, files.Count, fi.Name);

                imported += await SafeImportAsync(db, fi, ct);
            }

            StatusText = ct.IsCancellationRequested
                ? string.Format(SettingsText.ChatLogImportCancelled, ProgressCurrent, imported)
                : string.Format(SettingsText.ChatLogImportDone, imported, files.Count);
            ProgressText = StatusText;
            stored       = imported;
        }
        catch (Exception ex)
        {
            StatusText   = string.Format(SettingsText.ChatLogImportFailed, Truncate(ex.Message));
            ProgressText = StatusText;
            _errorLogger.Log(nameof(ChatLogImportService), nameof(ImportHistoryAsync), ex);
        }
        finally
        {
            IsBusy = false;
            _importCts?.Dispose();
            _importCts = null;
        }

        // What came in is news to the intel parser too, which may be on another PC. Handed off once the
        // import is no longer busy, and not awaited: see AfterHistoryImport.
        if (stored > 0 && AfterHistoryImport is { } told)
        {
            try { told(stored); }
            catch (Exception ex) { _errorLogger.Log(nameof(ChatLogImportService), nameof(AfterHistoryImport), ex); }
        }
    }

    // ── File import ──────────────────────────────────────────────────────────

    private async Task<int> SafeImportAsync(AppDbContext db, FileInfo fi, CancellationToken ct)
    {
        try
        {
            var record = await db.ChatLogFiles.FindAsync([fi.FullName], ct);
            return await ImportFileAsync(db, fi, record, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (IOException) { return 0; }   // locked or vanished; next pass retries
        catch (Exception ex) when (AppDb.IsUniqueViolation(ex))
        {
            // ⚠️ Another client tailing the same folder wrote these lines first. Not a fault: the
            // unique index on (SourceFile, LineNumber) is precisely what stops two importers
            // duplicating each other, and the cursor rides in the same failed save, so nothing was
            // consumed here either. Both read on from the winner's offset next pass.
            return 0;
        }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(ChatLogImportService), $"Import {fi.Name}", ex);
            return 0;
        }
    }

    private async Task<int> ImportFileAsync(
        AppDbContext db, FileInfo fi, ChatLogFile? record, CancellationToken ct)
    {
        var channelName = ChatLogRules.ChannelNameFromFile(fi.FullName);

        // Belt and braces: the enumerator already filtered, but this method must never
        // be the one that leaks a non-allowed channel into the database.
        if (!IsAllowed(channelName)) return 0;

        var isNew = record is null;
        record ??= new ChatLogFile
        {
            Path                = fi.FullName,
            ChannelName         = channelName,
            FirstSeenAt         = AppClock.UtcNow,
            ListenerCharacterId = LogFileCursor.TryParseCharacterId(fi.FullName),
        };

        // Shorter than what we already consumed means truncation or a reused filename.
        //
        // The re-read gives every line a new ChatMessages row with a new id, so anything derived
        // from the old rows has to go with them. Without this the intel parsed from the deleted
        // messages survives as orphans and the re-read parses the same lines again — the same
        // sighting twice, distinguishable only by a chat id that no longer resolves. It happens
        // routinely when the logs sit on a synced or network share, where the reported length
        // goes backwards for reasons that have nothing to do with the file being truncated.
        if (fi.Length < record.LastOffset)
        {
            var path = record.Path;

            await db.Database.ExecuteSqlRawAsync("""
                DELETE FROM "IntelReportCharacters" WHERE "IntelReportId" IN (
                  SELECT r."Id" FROM "IntelReports" r
                  JOIN "ChatMessages" m ON m."Id" = r."ChatMessageId"
                  WHERE m."SourceFile" = {0})
                """, [path], ct);

            await db.Database.ExecuteSqlRawAsync("""
                DELETE FROM "IntelReports" WHERE "ChatMessageId" IN (
                  SELECT "Id" FROM "ChatMessages" WHERE "SourceFile" = {0})
                """, [path], ct);

            await db.ChatMessages.Where(m => m.SourceFile == path).ExecuteDeleteAsync(ct);
            record.LastOffset     = 0;
            record.LastLineNumber = 0;
        }

        if (!isNew && fi.Length == record.LastOffset) return 0;

        var encoding = LogFileCursor.DetectEncoding(fi.FullName);
        var chunk    = await LogFileCursor.ReadNewLinesAsync(fi, record.LastOffset, encoding, ct);
        if (chunk is null) return 0;

        var rows       = new List<ChatMessage>();
        var lineNumber = record.LastLineNumber;

        foreach (var rawLine in chunk.Lines)
        {
            // Chat logs put a U+FEFF at the start of every message line, not just the
            // file header — without stripping it per line, nothing matches.
            var raw = LogFileCursor.StripLeadingBom(rawLine);
            lineNumber++;

            if (record.ChannelId is null && ChatLogRules.TryParseChannelId(raw) is { } cid)
            { record.ChannelId = cid; continue; }

            if (record.ListenerName is null && ChatLogRules.TryParseListener(raw) is { } listener)
            { record.ListenerName = listener; continue; }

            var msg = ChatLogRules.TryParseMessage(raw);
            if (msg is null) continue;

            rows.Add(new ChatMessage
            {
                OccurredAt          = msg.Timestamp is { } t ? ChatLogRules.FormatTimestamp(t) : "",
                ChannelName         = record.ChannelName,
                ChannelId           = record.ChannelId,
                ListenerCharacterId = record.ListenerCharacterId,
                ListenerName        = record.ListenerName,
                SenderName          = msg.Sender,
                Message             = msg.Text,
                IsSystemMessage     = msg.IsSystem,
                SystemName          = msg.SystemName,
                SourceFile          = record.Path,
                LineNumber          = lineNumber,
            });
        }

        record.LastOffset     += chunk.ConsumedBytes;
        record.LastLineNumber  = lineNumber;
        record.LastFileLength  = fi.Length;
        record.LastParsedAt    = AppClock.UtcNow;

        if (isNew) db.ChatLogFiles.Add(record);

        rows = await DropAlreadyStoredAsync(db, record.ChannelName, rows, ct);

        // ⚠️ Each batch through ChatMessageWrites, never the whole file in one: ids must commit in the
        // order they are handed out (the intel watermark reads by id), and a lock held for a whole
        // re-import would hold up every other PC's chat and the worker's rooms for as long.
        for (var i = 0; i < rows.Count; i += InsertBatchSize)
        {
            db.ChatMessages.AddRange(rows.Skip(i).Take(InsertBatchSize));
            await ChatMessageWrites.SaveAsync(db, ct);
        }

        if (rows.Count == 0) await db.SaveChangesAsync(ct);

        // Keep the change tracker from growing over a multi-thousand-file import.
        db.ChangeTracker.Clear();

        return rows.Count;
    }

    /// <summary>
    /// Removes messages already stored from a different file.
    ///
    /// Two of the user's characters sitting in the same channel each write their own log, and
    /// importing a second PC's folder brings the same channels again — so the same message
    /// arrives several times under different filenames. The unique index on
    /// (SourceFile, LineNumber) cannot see that, because the file genuinely differs.
    ///
    /// A message is the same message when the channel, timestamp, sender and text all match.
    /// Only the chunk's own time span is queried, through the (ChannelName, OccurredAt) index,
    /// so this stays cheap no matter how much history is already stored.
    /// </summary>
    private static async Task<List<ChatMessage>> DropAlreadyStoredAsync(
        AppDbContext db, string channel, List<ChatMessage> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return rows;

        var from = rows.Min(r => r.OccurredAt);
        var to   = rows.Max(r => r.OccurredAt);

        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var existing = await db.ChatMessages.AsNoTracking()
            .Where(m => m.ChannelName == channel
                     && string.Compare(m.OccurredAt, from) >= 0
                     && string.Compare(m.OccurredAt, to)   <= 0)
            .Select(m => new { m.OccurredAt, m.SenderName, m.Message })
            .ToListAsync(ct);
        #pragma warning restore CA1309

        var seen = new HashSet<string>(existing.Count + rows.Count);
        foreach (var e in existing) seen.Add(Key(e.OccurredAt, e.SenderName, e.Message));

        // Also guards against a single file repeating a line, which the in-batch check catches
        // before SaveChanges rather than after.
        var kept = new List<ChatMessage>(rows.Count);
        foreach (var r in rows)
            if (seen.Add(Key(r.OccurredAt, r.SenderName, r.Message))) kept.Add(r);

        return kept;

        // Separated by U+001F (unit separator), which cannot appear in a chat line, so a sender
        // ending in the text's opening characters cannot collide with a different split.
        static string Key(string at, string sender, string text) => $"{at}{sender}{text}";
    }

    private static string Truncate(string s, int max = 60) => s.Length <= max ? s : s[..max];
}
