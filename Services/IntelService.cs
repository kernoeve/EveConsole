using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Monitoring;
using EveConsole.Services.Intel;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>
/// Turns intel-channel chat into placed sightings.
///
/// Parsing itself lives in <see cref="IntelRules"/> and is pure. This is everything around it:
/// resolving the names it finds, writing the reports, and retiring the ones a newer sighting
/// has superseded.
///
/// Name resolution is local first. The entity-name cache already holds ~225,000 character
/// names from stored killmails, which answers most lines without touching the network; only
/// what it cannot answer goes to ESI's public POST /universe/ids/, batched once per pass
/// rather than once per name. Negative answers are remembered for the session too, or the junk
/// in an intel channel — ship types, "nv", gate names — would be asked about over and over.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public sealed class IntelService(
    IDbContextFactory<AppDbContext> dbFactory,
    EsiClient                       esi,
    MonitoringSettings              settings,
    AppErrorLogger                  errorLogger,
    ClientSignals                   signals,
    WorkerLease                     lease) : ReactiveObject
{
    // ── Who parses ───────────────────────────────────────────────────────────
    //
    // ⚠️ The worker only. Every PC stores its own chat (the logs are files on that machine), and the
    // worker parses everything stored, from every PC. See IntelSignals for why two parsers cannot share.

    /// <summary>Whether this process parses: it holds the worker lease (always, on SQLite).</summary>
    public bool IsWorker => lease.IsHolder;

    /// <summary>
    /// Raised on every PC when intel has been written anywhere (a pass, and later a paste or a kill
    /// batch). On a background thread. What shows intel refreshes on it; the worker also runs its
    /// intel alarms on it, so one pass is evaluated once, wherever it was written.
    /// </summary>
    public event Action? IntelChanged;

    /// <summary>Set while a pass or a signal is waiting to go, so a burst of lines costs one.</summary>
    private int _passQueued;

    /// <summary>
    /// New lines were stored in an intel channel, here: from a Jabber or IRC room, or the chat logs.
    /// On the worker a pass runs; anywhere else the worker is told. Either way a burst becomes one,
    /// 300 ms after its first line, and the pass waits its turn: one already running may have read
    /// before these arrived.
    /// </summary>
    public void LinesStored()
    {
        if (Interlocked.Exchange(ref _passQueued, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300));
            Interlocked.Exchange(ref _passQueued, 0);
            try
            {
                if (IsWorker) await ProcessNewAsync(waitForTurn: true);
                else await signals.PublishAsync(IntelSignals.Payload(IntelSignals.Chat));
            }
            catch (Exception ex) { errorLogger.Log(nameof(IntelService), "after new intel lines", ex); }
        });
    }

    /// <summary>
    /// Handles the intel signals; false for anything else. Raised on a background thread, on every PC,
    /// including the one that sent it.
    /// </summary>
    public bool TryApplySignal(string payload)
    {
        switch (IntelSignals.KindOf(payload))
        {
            case IntelSignals.Chat:
                // Another PC stored lines. Only the worker acts; the others hear it and do nothing.
                if (IsWorker) LinesStored();
                return true;

            case IntelSignals.Reparse:
                if (IsWorker)
                    _ = Task.Run(async () =>
                    {
                        try { await BackfillAsync(); }
                        catch (Exception ex) { errorLogger.Log(nameof(IntelService), "re-parse asked by another PC", ex); }
                    });
                return true;

            case IntelSignals.Changed:
                try { IntelChanged?.Invoke(); }
                catch (Exception ex) { errorLogger.Log(nameof(IntelService), "intel changed", ex); }
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// The Settings button: re-parses here on the worker, and anywhere else asks the worker to. The
    /// number of reports written, or null when the worker was asked (its progress then shows in
    /// Background Processes, which relays the worker's intel line).
    /// </summary>
    public async Task<int?> ReparseAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (IsWorker) return await BackfillAsync(progress, ct);
        await signals.PublishAsync(IntelSignals.Payload(IntelSignals.Reparse), ct);
        return null;
    }

    // ── Observable state ─────────────────────────────────────────────────────
    // This runs off the chat importer's loop with no UI of its own, so without these it is
    // invisible: there is no way to tell a long backlog apart from a feature that is not
    // working. Surfaced in Settings → Chat Logs and on the Chat Log viewer.

    private string _statusText = DataText.IntelStatusIdle;
    public string StatusText
    {
        get => _statusText;
        private set { _statusUntouched = false; this.RaiseAndSetIfChanged(ref _statusText, value); }
    }

    /// <summary>True until anything replaces the opening "idle" line. Asked instead of comparing
    /// the line with that text, which is translated.</summary>
    private bool _statusUntouched = true;

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        private set => this.RaiseAndSetIfChanged(ref _isRunning, value);
    }

    /// <summary>Messages left to consider, so a backlog reads as progress rather than a stall.</summary>
    private int _backlog;
    public int Backlog
    {
        get => _backlog;
        private set => this.RaiseAndSetIfChanged(ref _backlog, value);
    }

    /// <summary>ESI takes a list; keeping it modest avoids a long stall on one request.</summary>
    private const int LookupBatch = 100;

    /// <summary>How many messages one pass considers. Live traffic is far below this; the
    /// backfill loops until it runs out.</summary>
    private const int MessageBatch = 2_000;

    private IntelVocabulary? _vocabulary;

    /// <summary>Each channel's regions and system counts, re-read hourly: they change slowly. Kept with
    /// the regions set by hand that they were built from, so a change to those rebuilds them.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, string Regions, IntelChannelHints Hints)> _hints = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A name as ESI spells it, by the name as typed — a character's real capitalisation.</summary>
    private readonly Dictionary<string, string> _canonical = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a character has ever been on a killmail this app holds, by id.</summary>
    private readonly Dictionary<long, bool> _onKillmail = [];

    /// <summary>A name ESI said is not a character is asked about again after this long: a
    /// character created since under that name would otherwise never be recognised.</summary>
    private static readonly TimeSpan MissRecheck = TimeSpan.FromDays(30);

    /// <summary>How old a pilot's corporation and alliance may be before a new sighting of them
    /// fetches it again.</summary>
    private static readonly TimeSpan AffiliationRefresh = TimeSpan.FromDays(7);

    /// <summary>The share of a channel's reports a region needs to count as one it covers.</summary>
    private const double RegionShare = 0.05;

    /// <summary>Name → character id, or null for "asked, and it is not a character". Session
    /// lifetime: the positives are already persisted in UniverseNames, and the negatives are
    /// only worth keeping for as long as the same chatter keeps recurring.</summary>
    private readonly Dictionary<string, long?> _nameCache = new(StringComparer.OrdinalIgnoreCase);

    // ── Public API ───────────────────────────────────────────────────────────

    /// <summary>
    /// Parses everything that has arrived since the last pass.
    ///
    /// Drains rather than doing a single batch. A batch-per-tick looks cheaper but never
    /// catches up from a cold start: with a backlog of several hundred thousand messages and
    /// 2,000 taken per tick, the watermark crawls through year-old history for days while the
    /// overlays — which only look at the last 15 minutes to 24 hours — stay empty the whole
    /// time. Idle cost is unchanged: one indexed query that returns nothing.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068", Justification = "The token comes before optional parameters added after it; callers pass it by position, so moving it would change every call.")]
    public async Task<int> ProcessNewAsync(CancellationToken ct = default, bool waitForTurn = false)
    {
        // The worker parses; see IntelSignals. A PC that is not tells it instead (LinesStored).
        if (!IsWorker) return 0;

        var channels = await ChannelsAsync(ct);
        if (channels.Count == 0) return 0;

        // A pass already running (a re-parse from Settings) is doing this work: skip rather than
        // queue, so the chat import this is hooked to is not held up behind it. Unless asked to
        // wait: with the chat logs off, nothing would come along later to pick up what is left.
        if (waitForTurn) await _pass.WaitAsync(ct);
        else if (!await _pass.WaitAsync(0, ct)) return 0;
        try
        {
            return await ProcessNewCoreAsync(channels, ct);
        }
        finally
        {
            _pass.Release();
        }
    }

    /// <summary>The Jabber rooms marked Intel, by the name their reports go under, as last read.</summary>
    public IReadOnlyList<string> RoomChannels { get; private set; } = [];

    /// <summary>Reads again which Jabber rooms are marked Intel.</summary>
    public async Task RefreshRoomChannelsAsync(CancellationToken ct = default)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var jabber = (await db.JabberRooms.AsNoTracking()
                    .Where(r => r.RoomType == JabberRoomType.Intel && !r.Left)
                    .ToListAsync(ct))
                .Select(IntelRooms.ChannelOf);
            var irc = (await db.IrcChannels.AsNoTracking()
                    .Where(c => c.RoomType == JabberRoomType.Intel && !c.Left)
                    .ToListAsync(ct))
                .Select(IntelRooms.ChannelOf);
            RoomChannels = jabber.Concat(irc).Distinct().ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errorLogger.Log(nameof(IntelService), "reading the intel rooms", ex);
        }
    }

    /// <summary>
    /// What is parsed: the chat channels ticked in Settings and the Jabber and IRC rooms marked Intel,
    /// both as the database holds them now. ⚠️ Never this process's copy: the channels can be ticked on
    /// any PC, and this one may be a headless worker that never shows Settings at all
    /// (see <see cref="MonitoringSettings.ReadIntelChannelsAsync"/>).
    /// </summary>
    private async Task<IReadOnlyList<string>> ChannelsAsync(CancellationToken ct)
    {
        var chat = await settings.ReadIntelChannelsAsync(ct);
        await RefreshRoomChannelsAsync(ct);
        return [.. chat, .. RoomChannels];
    }

    /// <summary>
    /// One intel pass at a time. ⚠️ Two passes read the same watermark and the same "already
    /// parsed" set, then both insert reports for the same messages — the second fails on the
    /// unique ChatMessageId (seen 2026-09-30: a re-parse from Settings alongside the live pass
    /// that follows every chat scan).
    /// </summary>
    private readonly SemaphoreSlim _pass = new(1, 1);

    private async Task<int> ProcessNewCoreAsync(IReadOnlyList<string> channels, CancellationToken ct)
    {
        var written = await RunAsync(channels, once: false, null, ct);

        // Killmails arrive on their own schedule, from another client's background work, so
        // this cannot wait for new chat the way the chat-to-chat supersede does. Once a minute
        // is enough: the live map works out who is where itself; this is for the reports' own
        // "superseded" mark.
        if (written > 0 || DateTimeOffset.UtcNow - _lastKillSupersede > TimeSpan.FromMinutes(1))
        {
            _lastKillSupersede = DateTimeOffset.UtcNow;
            try
            {
                using var db = dbFactory.CreateDbContext();
                await SupersedeByKillmailsAsync(db, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errorLogger.Log(nameof(IntelService), "supersede by killmails", ex); }
        }

        return written;
    }

    private DateTimeOffset _lastKillSupersede = DateTimeOffset.MinValue;

    /// <summary>How far back a report can still be superseded by a killmail.</summary>
    private static readonly TimeSpan KillSupersedeWindow = TimeSpan.FromHours(24);

    private sealed class KillSeen
    {
        public long           CharacterId  { get; set; }
        public DateTimeOffset KillMailTime { get; set; }
    }

    /// <summary>
    /// A killmail is a sighting too, and a better one than a report: the exact pilot, ship and
    /// time. So a report whose pilot turns up on a newer killmail — attacking, or losing a ship —
    /// is superseded exactly as a newer report naming them would supersede it.
    ///
    /// <para>Only the last <see cref="KillSupersedeWindow"/> of reports: a day-old sighting is
    /// history whatever came after it, and the killmail tables are too large to ask about every
    /// report ever made.</para>
    ///
    /// <para>⚠️ The time comparison is made here, not in SQL. Report times are ISO text and
    /// killmail times a timestamp, stored differently on each engine; comparing them in SQL
    /// would need a different statement for SQLite and PostgreSQL.</para>
    /// </summary>
    private static async Task SupersedeByKillmailsAsync(AppDbContext db, CancellationToken ct)
    {
        var since     = DateTimeOffset.UtcNow - KillSupersedeWindow;
        var sinceText = since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var standing = await (
            from r in db.IntelReports.AsNoTracking()
            join c in db.IntelReportCharacters.AsNoTracking() on r.Id equals c.IntelReportId
            where !r.Obsolete && string.Compare(r.ReportedAt, sinceText) >= 0
            select new { r.Id, r.ReportedAt, c.CharacterId }).ToListAsync(ct);
        #pragma warning restore CA1309
        if (standing.Count == 0) return;

        // ⚠️ Ids are longs read from our own table, never text anyone typed, so they are written
        // into the statement rather than bound one parameter each — a few hundred parameters
        // would pass PostgreSQL's limit on some passes and gain nothing. The time stays bound.
        var ids = string.Join(",", standing.Select(s => s.CharacterId).Distinct()
                                           .Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var sql = $$"""
            SELECT a."CharacterId" AS "CharacterId", d."KillMailTime" AS "KillMailTime"
            FROM "KillMailAttackers" a
            JOIN "KillMailDetails" d ON d."KillMailId" = a."KillMailId"
            WHERE a."CharacterId" IN ({{ids}}) AND d."KillMailTime" >= {0}
            UNION ALL
            SELECT d."VictimCharId" AS "CharacterId", d."KillMailTime" AS "KillMailTime"
            FROM "KillMailDetails" d
            WHERE d."VictimCharId" IN ({{ids}}) AND d."KillMailTime" >= {0}
            """;
        var seen = await db.Database.SqlQueryRaw<KillSeen>(sql, since).ToListAsync(ct);
        if (seen.Count == 0) return;

        var lastKill = seen.GroupBy(s => s.CharacterId).ToDictionary(g => g.Key, g => g.Max(s => s.KillMailTime));

        var superseded = standing
            .Where(s => lastKill.TryGetValue(s.CharacterId, out var k)
                     && LiveIntelService.TryParseReported(s.ReportedAt, out var at) && k > at)
            .Select(s => s.Id).Distinct().ToList();
        if (superseded.Count == 0) return;

        var now = DateTimeOffset.UtcNow;
        await db.IntelReports
            .Where(r => superseded.Contains(r.Id) && !r.Obsolete)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Obsolete, true)
                                      .SetProperty(r => r.ObsoleteSetOn, now), ct);
    }

    /// <summary>
    /// Re-parses the stored history of the intel channels, oldest first. Used by the button in
    /// settings — without it the overlays stay empty until fresh intel is posted, when tens of
    /// thousands of usable messages are already on disk.
    ///
    /// <para>Existing reports for the period being re-parsed are discarded rather than resumed
    /// around: a re-parse is normally asked for because the rules changed, and leaving the old
    /// rows would keep whatever the old rules got wrong — the unique index on ChatMessageId makes
    /// the second pass skip them.</para>
    ///
    /// <para>⚠️ "For the period being re-parsed" is the whole point. It used to clear every report
    /// unconditionally, which was harmless while chat was kept forever. Now that Data Retention
    /// can purge old chat, reports derived from messages that are gone cannot be regenerated —
    /// clearing them would destroy history permanently. So the cut starts at the oldest chat
    /// message still stored in these channels: everything from there on will be rebuilt, and
    /// everything before it is left alone.</para>
    /// </summary>
    public async Task<int> BackfillAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        // The worker parses; anywhere else ReparseAsync asks it to.
        if (!IsWorker) return 0;

        var channels = await ChannelsAsync(ct);
        if (channels.Count == 0) return 0;

        // Waits for a live pass to finish (see _pass); the live passes then skip until this is done.
        await _pass.WaitAsync(ct);
        try
        {
            return await BackfillCoreAsync(channels, progress, ct);
        }
        finally
        {
            _pass.Release();
        }
    }

    private async Task<int> BackfillCoreAsync(
        IReadOnlyList<string> channels, IProgress<string>? progress, CancellationToken ct)
    {
        using (var db = dbFactory.CreateDbContext())
        {
            // The horizon of what a re-parse can actually reproduce.
            var oldest = await db.ChatMessages.AsNoTracking()
                .Where(m => channels.Contains(m.ChannelName) && !m.IsSystemMessage)
                .MinAsync(m => (string?)m.OccurredAt, ct);

            if (oldest is null) return 0;   // nothing stored to parse; keep what we have

            // Channel-scoped as well as time-scoped: a report from a channel no longer configured
            // for intel would not be regenerated either, so it is not ours to delete.
            //
            // ⚠️ And never a paste (ChatMessageId 0): it came from no chat message, so nothing re-parsed
            // would bring it back.
            #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
            var doomed = db.IntelReports
                .Where(r => r.ChatMessageId > 0
                         && string.Compare(r.ReportedAt, oldest) >= 0 && channels.Contains(r.ChannelName));
            #pragma warning restore CA1309

            await db.IntelReportCharacters
                .Where(c => doomed.Any(r => r.Id == c.IntelReportId))
                .ExecuteDeleteAsync(ct);
            await doomed.ExecuteDeleteAsync(ct);
        }

        // Awaited: the pass below reads the watermark from the database, not from this process.
        await settings.ResetIntelWatermarkAsync();
        return await RunAsync(channels, once: false, progress, ct);
    }

    // ── Pass ─────────────────────────────────────────────────────────────────

    private async Task<int> RunAsync(
        IReadOnlyList<string> channels, bool once, IProgress<string>? progress, CancellationToken ct)
    {
        var written  = 0;   // rows, copies too: anything written means every PC refreshes
        var reported = 0;   // reports, copies not: what the status line and the caller are told
        var seen     = 0;
        var total    = 0;
        IsRunning    = true;

        try
        {
        while (!ct.IsCancellationRequested)
        {
            using var db = dbFactory.CreateDbContext();

            // ⚠️ From the database every time, never this process's copy: the worker can move to
            // another PC, and the copy is wherever the watermark stood when this one started.
            var after = await settings.ReadIntelWatermarkAsync(ct);
            var batch = await db.ChatMessages.AsNoTracking()
                .Where(m => channels.Contains(m.ChannelName) && !m.IsSystemMessage && m.Id > after)
                .OrderBy(m => m.Id)
                .Take(MessageBatch)
                .Select(m => new { m.Id, m.OccurredAt, m.ChannelName, m.SenderName, m.Message })
                .ToListAsync(ct);

            // ⚠️ The channels again, after the batch. One ticked on another PC between the list being
            // read and the batch being read can already have lines in the batch's span, and the
            // watermark is about to move past them: read the batch again with it instead. A line
            // stored before its channel was ticked is history, for a re-parse, as it always was.
            var current = await ChannelsAsync(ct);
            var added   = current.Except(channels, StringComparer.Ordinal).Any();
            channels    = current;
            if (added) continue;

            if (batch.Count == 0)
            {
                Backlog = 0;
                break;
            }

            // Counted from the database once per pass — asking every 2,000 rows would cost more
            // than it tells anyone — and then decremented as batches are consumed, so the figure
            // counts down rather than sitting at whatever it was when the pass began.
            if (seen == 0)
                total = await db.ChatMessages.AsNoTracking()
                    .CountAsync(m => channels.Contains(m.ChannelName)
                                  && !m.IsSystemMessage && m.Id > after, ct);

            var vocabulary = await VocabularyAsync(db, ct);

            // One lexicon per channel: a shortened system name is read in the channel's regions.
            // The regions as the database holds them now, for the same reason as the channels.
            var regions  = await settings.ReadIntelChannelRegionsAsync(ct);
            var lexicons = new Dictionary<string, IntelLexicon>(StringComparer.OrdinalIgnoreCase);
            foreach (var channel in batch.Select(m => m.ChannelName).Distinct(StringComparer.OrdinalIgnoreCase))
                lexicons[channel] = new IntelLexicon(vocabulary, await HintsAsync(db, vocabulary, channel, regions, ct), IsCharacter);

            // One resolution pass for the whole batch, so a busy channel costs a handful of ESI
            // calls rather than one per line.
            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in batch)
            {
                var lexicon = lexicons[m.ChannelName];
                foreach (var c in IntelRules.NameCandidates(m.Message, s => lexicon.System(s) is not null))
                    candidates.Add(c);
                // The reporter too: their name comes from the log header rather than the text,
                // so it is never a parse candidate, but it is a character all the same.
                if (!string.IsNullOrWhiteSpace(m.SenderName)) candidates.Add(m.SenderName);
            }

            await ResolveAsync(db, candidates, ct);
            await LoadKillmailPresenceAsync(db, candidates, ct);

            // A character who has been on a killmail here always counts. Otherwise the name must
            // be written exactly as the character's own — a pasted link always is — and, when it
            // has no capital letter at all, start a chunk, where a pasted link starts. Ordinary
            // words and phrases are real characters often enough ("then", "for now", "1 hour",
            // "looks like"), long inactive ones that nobody has ever seen fight, and chatter types
            // them in lower case in the middle of a sentence.
            bool IsCharacter(string s, bool startsChunk) =>
                _nameCache.TryGetValue(s, out var id) && id is { } cid
                && (_onKillmail.GetValueOrDefault(cid)
                    || (_canonical.TryGetValue(s, out var spelled) && string.Equals(spelled, s, StringComparison.Ordinal)
                        && (startsChunk || s.Any(char.IsUpper))));

            var seenCharacters = new List<long>();

            // Already-parsed messages, asked once for the batch rather than once per report.
            var batchIds = batch.Select(m => m.Id).ToList();
            var already  = (await db.IntelReports.AsNoTracking()
                .Where(r => batchIds.Contains(r.ChatMessageId))
                .Select(r => r.ChatMessageId)
                .ToListAsync(ct)).ToHashSet();

            // The chat message id is not enough on its own. A log file that is re-read from the
            // start — which happens whenever its length appears to go backwards, routine on a
            // synced share — gives every line a brand-new id, and a new id is indistinguishable
            // from a genuinely new post. So also key on what actually identifies a report: what
            // was said, by whom, about where, and when. Doubles as the within-batch guard.
            var minAt = batch.Min(m => m.OccurredAt) ?? "";
            var maxAt = batch.Max(m => m.OccurredAt) ?? "";
            //
            // ⚠️ With the channel: the same person saying the same line in two channels in the same second is a relay,
            // stored as a copy (below), not a line already parsed and dropped, which the Feed showed as chatter.
            var seenContent = (await db.Database.SqlQueryRaw<string>(
                    """
                    SELECT "ReportedAt" || '|' || "ChannelName" || '|' || "ReporterName" || '|' || "SystemId" || '|' || "Message" AS "Value"
                    FROM "IntelReports" WHERE "ReportedAt" >= {0} AND "ReportedAt" <= {1}
                    """, minAt, maxAt)
                .ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);

            // The same report from another source: someone relaying a chat channel into a Jabber room.
            var held = await HeldAroundAsync(db, batch.Select(m => m.OccurredAt), ct);

            var pending = new List<(IntelReport Report, List<IntelReportCharacter> Pilots)>();

            // Copies of a report made in this same batch: pointed at it once it is saved and has an id.
            var copies = new List<(IntelReport Copy, IntelReport Original)>();

            // A clear obsoletes everything in its system older than itself, so only the newest
            // clear per system in this batch needs applying — an earlier one can only ever
            // retire a subset of what the later one does.
            var clears = new Dictionary<int, string>();

            // Follow-up lines ("+3", "nv", "heading XQ1-Z2"): what each could belong to is a report
            // stored up to the longer of the two windows before the batch, or one the batch makes.
            // Both windows as the database holds them now: they are shared settings.
            var followWindow = await IntelThreads.WindowAsync(db, ct);
            var namedLife    = await IntelLastSeenWriter.NamedLifetimeAsync(db, ct);
            var reach        = followWindow > namedLife ? followWindow : namedLife;
            var threads      = await IntelThreads.LoadAsync(db, IntelThreads.Shift(minAt, -reach) ?? "", maxAt, ct);

            // When each pilot a follow-up could name or copy was on a kill. Asked first for every character the
            // batch names, at once, and then only for pilots of earlier reports not asked about yet.
            var killTimes  = new Dictionary<long, List<string>>();
            var killsAsked = new HashSet<long>();
            async Task<Dictionary<long, List<string>>> KillsOf(IEnumerable<long> pilots)
            {
                var ask = (killsAsked.Count == 0 ? pilots.Concat(Resolved(candidates)) : pilots)
                    .Where(killsAsked.Add).ToList();
                if (ask.Count > 0)
                    foreach (var (id, times) in await KillTimesAsync(db, ask, minAt, maxAt, reach, ct))
                        killTimes[id] = times;
                return killTimes;
            }

            foreach (var m in batch)
            {
                if (already.Contains(m.Id)) continue;

                var lexicon = lexicons[m.ChannelName];
                var parsed  = IntelRules.Parse(m.Message, lexicon);

                (IntelReport Report, List<IntelReportCharacter> Pilots) built;
                IntelThreads.Entry? basis = null;
                IntelReport? copyOf = null;

                if (parsed is not null)
                {
                    if (vocabulary.Exact(parsed.SystemName) is not { Id: var systemId }) continue;
                    built = BuildReport(m.Id, m.OccurredAt, m.ChannelName, m.SenderName, systemId, m.Message, parsed,
                                        SystemIdOf(vocabulary, parsed.FromSystem), SystemIdOf(vocabulary, parsed.HeadingSystem));
                }
                else
                {
                    // No place of its own: a follow-up to a report already made, or nothing.
                    if (IntelRules.ParseFollowUp(m.Message, lexicon) is not { } follow) continue;
                    var named = Pilots(follow.Pilots);

                    var parent = threads.BySameReporter(m.ChannelName, m.SenderName, m.OccurredAt, followWindow);
                    if (parent is null && named.Count > 0)
                    {
                        var namedIds = named.Select(p => p.CharacterId).ToList();
                        parent = threads.ByPilot(namedIds, m.OccurredAt, namedLife, await KillsOf(namedIds));
                    }

                    // ⚠️ A relay of a follow-up held from another channel: the same words, so a copy of it. Asked before
                    // the thread found is taken, or a relay's "+2" would add two more to the thread the first "+2" already
                    // did (its reporter's earlier relayed line stands for that thread, see BySameReporter). And with no
                    // thread found the line was dropped, so the Feed showed a relayed "+2" or "nv" as chatter.
                    // Only when the thread found is the one the held line is in: a "+2" of another thread is not a copy.
                    var repeats = held.CopyOfLine(m.ChannelName, m.OccurredAt, m.Message, follow.Clear);
                    if (repeats is not null && (parent is null || threads.SameThread(repeats, parent)))
                    {
                        var line = Line(m.Id, m.OccurredAt, m.ChannelName, m.SenderName, m.Message);
                        line.SystemId   = repeats.SystemId;
                        line.SystemName = repeats.SystemName;
                        line.Source     = IntelReportSource.Chat;
                        if (repeats.Kind == IntelReportKind.Clear)
                        {
                            // A relayed clear: a clear of the same system, which retires nothing of its own (RelaysClear below).
                            line.Kind     = IntelReportKind.Clear;
                            line.NoVisual = follow.NoVisual;
                            line.Note     = string.IsNullOrWhiteSpace(follow.Note) ? null : follow.Note;
                        }
                        else copyOf = repeats;
                        built = (line, []);
                    }
                    else
                    {
                        // ⚠️ Unattached: not stored as intel. A report with no system would break everything
                        // that reads intel by system; the line itself stays in the chat it came from.
                        if (parent is null) continue;

                        // The report's pilots who have been called elsewhere or been on a kill since are not copied.
                        basis = threads.Newest(parent, m.OccurredAt);
                        HashSet<long> gone = basis.Pilots.Count == 0 ? []
                            : threads.Gone(basis, m.OccurredAt, await KillsOf(basis.Pilots.Select(p => p.CharacterId)));
                        built = IntelThreads.Restate(basis, follow, named,
                                                     Line(m.Id, m.OccurredAt, m.ChannelName, m.SenderName, m.Message),
                                                     SystemIdOf(vocabulary, follow.HeadingSystem), gone);
                    }
                }

                var report = built.Report;

                // Add returns false when this exact report is already stored, or has already
                // been built earlier in this same batch.
                if (!seenContent.Add($"{m.OccurredAt}|{m.ChannelName}|{m.SenderName}|{report.SystemId}|{m.Message}"))
                    continue;

                // Pilots with their hulls, and the heading: a follow-up that adds only those is not a copy.
                // ⚠️ A copy is stored, as a copy of its original and nothing more: no pilots, no count, no thread, no
                // last seen, no clear. Dropped instead, the line had no report and the Feed showed it as chatter.
                // Its reporter's next follow-up in its channel still finds the original's thread (AddCopy).
                if ((copyOf ?? held.CopyOf(report, built.Pilots)) is { } original)
                {
                    var copy = Copy(report, original);
                    pending.Add((copy, []));
                    if (original.Id == 0) copies.Add((copy, original));
                    threads.AddCopy(copy, original);
                    continue;
                }
                // Before it is held itself: a clear relaying one held already retires nothing of its own.
                var relayedClear = held.RelaysClear(report);
                held.Add(report, built.Pilots);

                pending.Add(built);
                if (basis is null) threads.AddNew(report, built.Pilots);
                else threads.AddFollowUp(basis, report, built.Pilots, DateTimeOffset.UtcNow);

                // A clear is a row now (Kind 1), standing for its own time; it still retires what
                // was standing in its system before it. A relay of a clear already held does not: stamped later, it
                // would retire the sightings called between the clear and its relay.
                if (report.Kind == IntelReportKind.Clear)
                {
                    if (relayedClear) continue;
                    if (!clears.TryGetValue(report.SystemId, out var prev) || string.CompareOrdinal(m.OccurredAt, prev) > 0)
                        clears[report.SystemId] = m.OccurredAt;
                    continue;
                }

                seenCharacters.AddRange(built.Pilots.Select(p => p.CharacterId));
                if (report.ReporterCharacterId is { } rid) seenCharacters.Add(rid);
            }

            // Relayed copies are written but are no reports of their own: the status line counts reports, as the
            // summary after the pass does.
            reported += pending.Count(p => p.Report.Kind != IntelReportKind.Copy);
            written  += await FlushAsync(db, pending, threads, copies, ct);
            await RelinkCopiesAsync(db, held, minAt, maxAt, ct);
            await ApplyClearsAsync(db, clears, ct);

            // One affiliation pass for the whole batch rather than one per report.
            await EnsureAffiliationsAsync(db, seenCharacters, ct);

            // After the affiliations, so a pilot first seen in this batch has the one just pulled.
            await WriteLastSeenAsync(db, pending, ct);

            // Keeps the write-ahead log from running away over a long backfill. Left to grow it
            // reached 1.18 GB, at which point every read had to search it and the periodic
            // automatic checkpoint became a multi-second stall.
            await CheckpointAsync(db, ct);

            // Forward only, and awaited: the next batch reads it back from the database.
            await settings.AdvanceIntelWatermarkAsync(batch[^1].Id, ct);
            seen += batch.Count;

            // One figure, published once, so the two rows in Background Processes cannot
            // disagree — which is what they did while Backlog held the pass's opening count and
            // the status line quietly counted down from it.
            Backlog = Math.Max(0, total - seen);

            var day  = batch[^1].OccurredAt.Length >= 10 ? batch[^1].OccurredAt[..10] : "";
            var left = Backlog;
            StatusText = left > 0
                ? string.Format(DataText.IntelStatusParsingMore, day, reported, left)
                : string.Format(DataText.IntelStatusParsing, day, reported);
            progress?.Report(StatusText);

            if (once || batch.Count < MessageBatch) break;
        }

        // Superseding is applied once, at the end, rather than per report. It is a property of
        // the whole set — a sighting is stale when a newer one names the same pilot — so it can
        // be derived in a single statement instead of maintained incrementally with an update
        // per report. Only ever sets the flag, never clears it, so running it repeatedly is
        // safe and an interrupted pass simply recomputes on the next one.
        if (written > 0)
        {
            using var db = dbFactory.CreateDbContext();
            await SupersedeAllAsync(db, ct);
            await CheckpointAsync(db, ct);

            // Every PC refreshes what it shows, and the worker (this one) runs the intel alarms on
            // hearing it: once per pass, wherever it was written. Nothing here calls the alarms itself.
            await signals.PublishAsync(IntelSignals.Payload(IntelSignals.Changed), ct);
        }

        return reported;
        }
        finally
        {
            IsRunning = false;
            Backlog   = 0;
            if (written > 0 || _statusUntouched)
                StatusText = await SummaryAsync(ct);
        }
    }

    /// <summary>Every report close enough in time to these messages that one of them could be a copy of it.</summary>
    private static async Task<IntelDuplicates> HeldAroundAsync(AppDbContext db, IEnumerable<string> times, CancellationToken ct)
    {
        var held = new IntelDuplicates();

        var known = times.Where(t => t.Length > 0).ToList();
        if (known.Count == 0 || IntelRooms.Parse(known.Min(StringComparer.Ordinal)!) is not { } first
                             || IntelRooms.Parse(known.Max(StringComparer.Ordinal)!) is not { } last) return held;

        // ⚠️ Compared in the column's own text form: see the note on ReportedAt.
        var since = ChatLogRules.FormatTimestamp(first - IntelDuplicates.Window);
        var until = ChatLogRules.FormatTimestamp(last + IntelDuplicates.Window);

        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var reports = await db.IntelReports.AsNoTracking()
            .Where(r => string.Compare(r.ReportedAt, since) >= 0 && string.Compare(r.ReportedAt, until) <= 0)
            .ToListAsync(ct);
        var pilots = (await (from c in db.IntelReportCharacters.AsNoTracking()
                             join r in db.IntelReports.AsNoTracking() on c.IntelReportId equals r.Id
                             where string.Compare(r.ReportedAt, since) >= 0 && string.Compare(r.ReportedAt, until) <= 0
                             select new { c.IntelReportId, c.CharacterId, c.ShipTypeId }).ToListAsync(ct))
            .ToLookup(c => c.IntelReportId, c => new IntelReportCharacter { CharacterId = c.CharacterId, ShipTypeId = c.ShipTypeId });
        #pragma warning restore CA1309

        foreach (var report in reports) held.Add(report, pilots[report.Id]);
        return held;
    }

    /// <summary>
    /// Points stored copies around the batch whose link is lost at the report they repeat, once the batch's reports
    /// are saved. Lost two ways: the original's chat log read again from the start (ChatLogImportService deletes its
    /// report, and this pass makes it anew under another id), or a pass that stopped between FlushAsync's two saves
    /// (the copy saved, its link not; the next pass skips the line as parsed). Either way the line was heard in one
    /// place fewer than it was.
    /// </summary>
    private static async Task RelinkCopiesAsync(AppDbContext db, IntelDuplicates held, string minAt, string maxAt, CancellationToken ct)
    {
        if (IntelRooms.Parse(minAt) is not { } first || IntelRooms.Parse(maxAt) is not { } last) return;
        var since = ChatLogRules.FormatTimestamp(first - IntelDuplicates.Window);
        var until = ChatLogRules.FormatTimestamp(last + IntelDuplicates.Window);

        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var lost = await db.IntelReports.AsNoTracking()
            .Where(r => r.Kind == IntelReportKind.Copy
                        && string.Compare(r.ReportedAt, since) >= 0 && string.Compare(r.ReportedAt, until) <= 0
                        && (r.ParentReportId == null || !db.IntelReports.Any(p => p.Id == r.ParentReportId)))
            .ToListAsync(ct);
        #pragma warning restore CA1309

        foreach (var copy in lost)
        {
            if (held.OriginalOfCopy(copy) is not { Id: > 0 } original) continue;
            await db.IntelReports.Where(r => r.Id == copy.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.ParentReportId, (int?)original.Id), ct);
        }
    }

    /// <summary>What the status line says when nothing is running.</summary>
    private async Task<string> SummaryAsync(CancellationToken ct)
    {
        try
        {
            using var db = dbFactory.CreateDbContext();
            // Relayed copies are not reports of their own.
            var total = await db.IntelReports.CountAsync(r => r.Kind != IntelReportKind.Copy, ct);
            if (total == 0) return DataText.IntelStatusNothing;

            var newest = await db.IntelReports.AsNoTracking()
                .OrderByDescending(r => r.ReportedAt).Select(r => r.ReportedAt).FirstAsync(ct);

            return string.Format(DataText.IntelStatusUpToDate, total, newest.Replace('T', ' ').TrimEnd('Z'));
        }
        catch (Exception ex)
        {
            // ⚠️ Not "up to date". The count did not come back, so whether the intel is
            // current is exactly what is not known -- and saying it is, is the same false
            // reassurance the mining tab gave when it blamed a polling setting for a broken
            // query. Say the status could not be read, and log why.
            errorLogger.Log(nameof(IntelService), "status", ex);
            return DataText.IntelStatusUnavailable;
        }
    }

    // ── Writing ──────────────────────────────────────────────────────────────

    /// <summary>Builds a report and its pilots in memory. No database access — the caller
    /// writes a whole batch at once.</summary>
    private (IntelReport Report, List<IntelReportCharacter> Pilots) BuildReport(
        int chatMessageId, string reportedAt, string channel, string reporter,
        int systemId, string message, IntelRules.ParsedIntel parsed, int? fromSystemId, int? headingSystemId)
    {
        var report = Line(chatMessageId, reportedAt, channel, reporter, message);
        report.Kind            = parsed.Kind == IntelRules.IntelKind.Clear ? IntelReportKind.Clear : IntelReportKind.Sighting;
        report.SystemId        = systemId;
        report.SystemName      = parsed.SystemName;
        report.PlayerCount     = parsed.PlayerCount;
        report.Note            = string.IsNullOrWhiteSpace(parsed.Note) ? null : parsed.Note;
        report.NoVisual        = parsed.NoVisual;
        report.Flags           = (int)parsed.Flags;
        report.Gate            = parsed.Gate;
        report.Ships           = IntelThreads.FormatShips(parsed.Ships.Select(s => (s.Name, s.Count)));
        report.FromSystemId    = fromSystemId;
        report.HeadingSystemId = headingSystemId;

        return (report, Pilots(parsed.Pilots));
    }

    /// <summary>
    /// The row for a line that repeats <paramref name="original"/> from another channel: the line itself, its system, and
    /// the link. Nothing it said is kept as information (no pilots, count, flags, gate, hulls or direction): all of it is
    /// the original's, and a reader that forgot to leave copies out would count it twice. The link is set here when the
    /// original is stored already, else once it is saved (<see cref="FlushAsync"/>).
    /// </summary>
    private static IntelReport Copy(IntelReport report, IntelReport original) => new()
    {
        ReportedAt          = report.ReportedAt,
        ChannelName         = report.ChannelName,
        ReporterName        = report.ReporterName,
        ReporterCharacterId = report.ReporterCharacterId,
        Message             = report.Message,
        ChatMessageId       = report.ChatMessageId,
        Source              = IntelReportSource.Chat,
        Kind                = IntelReportKind.Copy,
        SystemId            = original.SystemId,
        SystemName          = original.SystemName,
        ParentReportId      = original.Id > 0 ? original.Id : null,
    };

    /// <summary>A report with only what the line itself gives: the message, when, where it was said, and by whom.</summary>
    private IntelReport Line(int chatMessageId, string reportedAt, string channel, string reporter, string message) => new()
    {
        ReportedAt          = reportedAt,
        ChannelName         = channel,
        ReporterName        = reporter,
        Message             = message,
        Obsolete            = false,
        ReporterCharacterId = _nameCache.TryGetValue(reporter, out var rid) ? rid : null,
        ChatMessageId       = chatMessageId,
    };

    /// <summary>The pilots a line names who resolved to characters, each once.</summary>
    private List<IntelReportCharacter> Pilots(IEnumerable<IntelRules.SightedPilot> named)
    {
        var pilots = new List<IntelReportCharacter>();
        var ids    = new HashSet<long>();
        foreach (var pilot in named)
        {
            if (!_nameCache.TryGetValue(pilot.Name, out var id) || id is null) continue;
            if (!ids.Add(id.Value)) continue;                  // the same pilot named twice
            pilots.Add(new IntelReportCharacter
            {
                CharacterId   = id.Value,
                CharacterName = pilot.Name,
                ShipTypeId    = pilot.ShipTypeId,
                ShipName      = pilot.Ship,
            });
        }
        return pilots;
    }

    /// <summary>
    /// When each of <paramref name="ids"/> was on a kill, from <paramref name="reach"/> before the batch's first line
    /// to its last: a pilot seen on a kill since their report is no longer at that report.
    /// </summary>
    private static async Task<Dictionary<long, List<string>>> KillTimesAsync(
        AppDbContext db, List<long> ids, string minAt, string maxAt, TimeSpan reach, CancellationToken ct)
    {
        if (ids.Count == 0
            || !LiveIntelService.TryParseReported(minAt, out var from)
            || !LiveIntelService.TryParseReported(maxAt, out var to)) return [];
        return await IntelThreads.KillTimesAsync(db, ids, from - reach, to, ct);
    }

    /// <summary>The characters among <paramref name="names"/> the name cache knows, by id.</summary>
    private IEnumerable<long> Resolved(IEnumerable<string> names) =>
        names.Select(n => _nameCache.GetValueOrDefault(n)).Where(id => id is not null).Select(id => id!.Value);

    /// <summary>A system's id by the name the parser gave, or null.</summary>
    private static int? SystemIdOf(IntelVocabulary vocabulary, string? name) =>
        name is not null && vocabulary.Exact(name) is { Id: var id } ? id : null;

    /// <summary>
    /// Writes a batch: two saves rather than two per report.
    ///
    /// The previous version saved each report, saved its pilots, then issued an update to
    /// supersede — on the order of a hundred thousand write transactions across a full parse,
    /// which drove the write-ahead log to 1.18 GB and made the app stall for seconds at a time.
    ///
    /// Reports go first because the pilot rows need their generated ids.
    /// </summary>
    private static async Task<int> FlushAsync(
        AppDbContext db, List<(IntelReport Report, List<IntelReportCharacter> Pilots)> pending,
        IntelThreads threads, List<(IntelReport Copy, IntelReport Original)> copies, CancellationToken ct)
    {
        if (pending.Count == 0) return 0;

        db.IntelReports.AddRange(pending.Select(p => p.Report));
        await db.SaveChangesAsync(ct);

        foreach (var (report, pilots) in pending)
            foreach (var p in pilots)
                p.IntelReportId = report.Id;

        // Follow-ups of a report saved just now point at it by id; still tracked, so the save below
        // writes them with the pilots. Copies of one likewise.
        threads.LinkSaved();
        foreach (var (copy, original) in copies)
            copy.ParentReportId = original.Id;
        copies.Clear();

        var all = pending.SelectMany(p => p.Pilots).ToList();
        if (all.Count > 0) db.IntelReportCharacters.AddRange(all);
        await db.SaveChangesAsync(ct);

        // What the batch's follow-ups restated from earlier batches is superseded by them.
        await threads.SupersedeRestatedAsync(db, DateTimeOffset.UtcNow, ct);

        db.ChangeTracker.Clear();
        return pending.Count;
    }

    /// <summary>
    /// Where each pilot named in the batch was last seen, after the reports are saved (the rows carry
    /// their ids). A re-parse writes the same sightings again under new report ids, which the writer
    /// takes as the same sighting, so the rows end up pointing at the reports that exist.
    ///
    /// <para>⚠️ Logged, never thrown: the reports are already saved, and a pass that failed here would
    /// leave the watermark behind lines it has in fact written.</para>
    /// </summary>
    private async Task WriteLastSeenAsync(
        AppDbContext db, List<(IntelReport Report, List<IntelReportCharacter> Pilots)> pending, CancellationToken ct)
    {
        var rows = pending
            .SelectMany(p => p.Pilots.Select(c => IntelLastSeenFeed.ReportRow(
                p.Report.Id, p.Report.ReportedAt, p.Report.SystemId, p.Report.Source, p.Report.NoVisual, c)))
            .ToList();
        if (rows.Count == 0) return;

        try
        {
            rows = await IntelLastSeenFeed.WithPulledAffiliationsAsync(db, rows, ct);
            await IntelLastSeenWriter.UpsertAsync(db, rows, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(IntelService), "last seen", ex);
        }
    }

    /// <summary>Applies the newest clear per system, one statement each rather than one per
    /// clear line. Sightings only: the clears are rows too now, each standing for its own time,
    /// and a newer one says nothing against an older one.</summary>
    private static async Task ApplyClearsAsync(
        AppDbContext db, Dictionary<int, string> clears, CancellationToken ct)
    {
        if (clears.Count == 0) return;

        var now = DateTimeOffset.UtcNow;
        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        foreach (var (systemId, at) in clears)
            await db.IntelReports
                .Where(r => r.SystemId == systemId && r.Kind == IntelReportKind.Sighting && !r.Obsolete
                         && string.Compare(r.ReportedAt, at) < 0)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Obsolete, true)
                                          .SetProperty(r => r.ObsoleteSetOn, now), ct);
        #pragma warning restore CA1309
    }

    /// <summary>
    /// Marks every sighting that a later one has superseded, in one statement.
    ///
    /// Derived from the whole set rather than maintained report by report, which is both far
    /// cheaper and immune to the ordering problem the incremental version had: reports do not
    /// arrive chronologically, so "retire what came before me" needed a matching "and am I
    /// already out of date" check. Asking the question of the finished set answers both.
    ///
    /// Ties on ReportedAt fall to the higher Id, since chat timestamps are only accurate to the
    /// second and a pilot really does get called in two systems within one.
    ///
    /// <para>⚠️ Only the last <see cref="SupersedeWindow"/>, on both sides. The statement joins every
    /// pilot's reports to every other report of that pilot, and over the whole history that is a
    /// self-join of a table that only grows, run after every pass that writes anything. A report a
    /// day old is history whatever came after it, and the views never look that far back.</para>
    /// </summary>
    private static Task SupersedeAllAsync(AppDbContext db, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow - SupersedeWindow;
        var sinceText = since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        // ⚠️ The value, not a rendering of it. ObsoleteSetOn is a timestamptz on a server,
        // and text does not implicitly convert into one. The bound is text: ReportedAt is.
        return db.Database.ExecuteSqlRawAsync(SupersedeSql, [DateTimeOffset.UtcNow, sinceText], ct);
    }

    /// <summary>How far back one report can still supersede another.</summary>
    private static readonly TimeSpan SupersedeWindow = TimeSpan.FromHours(24);

    private const string SupersedeSql = """
        UPDATE "IntelReports"
        SET "Obsolete" = TRUE, "ObsoleteSetOn" = {0}
        WHERE "Obsolete" = FALSE
          AND "ReportedAt" >= {1}
          AND EXISTS (
            SELECT 1
            FROM "IntelReportCharacters" c1
            JOIN "IntelReportCharacters" c2 ON c2."CharacterId" = c1."CharacterId"
            JOIN "IntelReports" r2        ON r2."Id" = c2."IntelReportId"
            WHERE c1."IntelReportId" = "IntelReports"."Id"
              AND r2."Id" <> "IntelReports"."Id"
              AND r2."ReportedAt" >= {1}
              AND (r2."ReportedAt" > "IntelReports"."ReportedAt"
                OR (r2."ReportedAt" = "IntelReports"."ReportedAt"
                    AND r2."Id" > "IntelReports"."Id")))
        """;

    /// <summary>
    /// Drains what it can of the write-ahead log into the database.
    ///
    /// <para><b>⚠️ PASSIVE, never TRUNCATE.</b> This ran TRUNCATE, on the reasoning that only
    /// TRUNCATE reclaims the file. It does — but it takes the writer lock and then waits for
    /// every reader to release its snapshot, and the connection carries busy_timeout = 30000, so
    /// a checkpoint that meets a reader sits on the write lock for thirty seconds before giving
    /// up. Every other writer in the app queues behind it and times out too. Measured: all 138
    /// abandoned writes in the error log had one of these in the preceding minute, arriving in
    /// bursts of seventeen at a time, each blaming another victim because the checkpoint had
    /// already finished by the time they failed.</para>
    ///
    /// <para>PASSIVE copies what it can and yields the instant it meets a reader, which is all
    /// this needs: the point is keeping the log SMALL during a long backfill, not shrinking the
    /// file. <see cref="WalCheckpointService"/> reached the same conclusion from the other
    /// direction and its notes are the longer version of this one — including the part about the
    /// intel backfill's checkpoints, which is this code.</para>
    ///
    /// <para>Failure is still ignored: a checkpoint that copies nothing is not a problem.</para>
    /// </summary>
    private static async Task CheckpointAsync(AppDbContext db, CancellationToken ct)
    {
        // A write-ahead log is SQLite's; there is nothing to checkpoint on a server.
        if (!DbEngine.IsSqlite) return;

        try { await db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(PASSIVE)", ct); }
        catch { }
    }

    /// <summary>
    /// Fills the affiliation cache for pilots we have just recorded, so the intel list can show
    /// who they fly for without a lookup per row at render time.
    ///
    /// Only ever asks about characters it has never seen. Affiliations do change, but nothing
    /// re-checks them: for reading intel, the corp somebody was in is about as useful as the one
    /// they are in now, and re-fetching thousands of pilots to chase that would cost far more
    /// than it is worth.
    /// </summary>
    private async Task EnsureAffiliationsAsync(
        AppDbContext db, List<long> characterIds, CancellationToken ct)
    {
        if (characterIds.Count == 0) return;

        var wanted = characterIds.Where(i => i > 0).Distinct().ToList();
        if (wanted.Count == 0) return;

        // ⚠️ The age is judged in memory: a DateTimeOffset comparison does not translate on SQLite.
        var known = await db.CharacterAffiliations
            .Where(a => wanted.Contains(a.CharacterId))
            .ToListAsync(ct);
        var stale = DateTimeOffset.UtcNow - AffiliationRefresh;

        // Never seen, or seen again more than a week after the last look: people change corp,
        // and a hostile shown under last year's ticker is a wrong call.
        var fetch = wanted.Except(known.Select(k => k.CharacterId))
            .Concat(known.Where(k => k.PulledAt < stale).Select(k => k.CharacterId))
            .ToList();
        if (fetch.Count == 0) { db.ChangeTracker.Clear(); return; }

        try
        {
            var found = await esi.GetAffiliationsAsync(fetch, ct);
            if (found.Count == 0) { db.ChangeTracker.Clear(); return; }

            var byId = known.ToDictionary(k => k.CharacterId);
            var now  = DateTimeOffset.UtcNow;
            foreach (var f in found)
            {
                if (byId.TryGetValue(f.CharacterId, out var row))
                {
                    row.CorporationId = f.CorporationId;
                    row.AllianceId    = f.AllianceId ?? 0;
                    row.PulledAt      = now;
                }
                else db.CharacterAffiliations.Add(new CharacterAffiliation
                {
                    CharacterId   = f.CharacterId,
                    CorporationId = f.CorporationId,
                    AllianceId    = f.AllianceId ?? 0,
                    PulledAt      = now,
                });
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(IntelService), nameof(EnsureAffiliationsAsync), ex);
        }
    }

    // ── Lookups ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Systems, published hulls and ship classes, in English and the client's other languages —
    /// a client running in Chinese pastes its hull names in Chinese. Hulls are a closed set of
    /// about 423, which is what makes it safe to check them before character names; see the
    /// ordering note in IntelRules.Parse.
    /// </summary>
    private async Task<IntelVocabulary> VocabularyAsync(AppDbContext db, CancellationToken ct)
    {
        if (_vocabulary is not null) return _vocabulary;

        var systems = await db.SdeSolarSystems.AsNoTracking()
            .Select(s => new { s.SolarSystemId, s.Name, s.RegionId }).ToListAsync(ct);
        var systemNames = await db.SdeNames.AsNoTracking()
            .Where(n => n.Kind == SdeNameKind.SolarSystem).Select(n => new { n.Id, n.Name }).ToListAsync(ct);

        var hulls = await db.SdeTypes.AsNoTracking()
            .Join(db.SdeGroups.AsNoTracking().Where(g => g.CategoryId == 6),
                  t => t.GroupId, g => g.GroupId, (t, g) => t)
            .Where(t => t.Published)
            .Select(t => new { t.TypeId, t.Name })
            .ToListAsync(ct);
        var hullIds   = hulls.Select(h => (long)h.TypeId).ToList();
        var hullNames = await db.SdeNames.AsNoTracking()
            .Where(n => n.Kind == SdeNameKind.Type && hullIds.Contains(n.Id)).Select(n => new { n.Id, n.Name }).ToListAsync(ct);

        var groups = await db.SdeGroups.AsNoTracking()
            .Where(g => g.CategoryId == 6 && g.Published).Select(g => new { g.GroupId, g.Name }).ToListAsync(ct);
        var groupIds   = groups.Select(g => (long)g.GroupId).ToList();
        var groupNames = await db.SdeNames.AsNoTracking()
            .Where(n => n.Kind == SdeNameKind.Group && groupIds.Contains(n.Id)).Select(n => new { n.Id, n.Name }).ToListAsync(ct);
        var english = groups.ToDictionary(g => (long)g.GroupId, g => g.Name);

        return _vocabulary = new IntelVocabulary(
            systems.Select(s => (s.SolarSystemId, s.Name, s.RegionId)),
            systemNames.Select(n => ((int)n.Id, n.Name)),
            hulls.Select(h => (h.TypeId, h.Name)),
            hullNames.Select(n => ((int)n.Id, n.Name)),
            groups.Select(g => (g.Name, g.Name))
                  .Concat(groupNames.Where(n => english.ContainsKey(n.Id)).Select(n => (english[n.Id], n.Name))));
    }

    /// <summary>
    /// A channel's regions and how often it has named each system. The regions are the ones set
    /// for it in Settings, or, when none are, the ones it has been seen to report on.
    /// </summary>
    private async Task<IntelChannelHints> HintsAsync(
        AppDbContext db, IntelVocabulary vocabulary, string channel,
        IReadOnlyDictionary<string, IReadOnlyList<string>> setRegions, CancellationToken ct)
    {
        // Kept an hour, unless the regions set for the channel have changed since: a change made on any
        // PC applies from the next pass, not an hour later.
        var named = setRegions.TryGetValue(channel, out var list) ? list : null;
        var key   = named is null ? "" : string.Join('\n', named);
        if (_hints.TryGetValue(channel, out var cached) && cached.Regions == key
            && DateTimeOffset.UtcNow - cached.At < TimeSpan.FromHours(1))
            return cached.Hints;

        var (frequency, learned) = await LearnAsync(db, vocabulary, channel, ct);

        var regions = learned;
        if (named is not null)
        {
            var wanted = named.Select(n => n.Trim().ToLowerInvariant()).ToHashSet();
            regions = (await db.SdeRegions.AsNoTracking().Select(r => new { r.RegionId, r.Name }).ToListAsync(ct))
                .Where(r => wanted.Contains(r.Name.ToLowerInvariant())).Select(r => r.RegionId).ToHashSet();
        }

        var hints = new IntelChannelHints(regions, frequency);
        _hints[channel] = (DateTimeOffset.UtcNow, key, hints);
        return hints;
    }

    /// <summary>How often a channel has named each system over the last year, and the regions
    /// holding at least <see cref="RegionShare"/> of that.</summary>
    private static async Task<(Dictionary<int, int> Frequency, HashSet<int> Regions)> LearnAsync(
        AppDbContext db, IntelVocabulary vocabulary, string channel, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow.AddDays(-365).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");

        // Relayed copies count, on purpose: what is counted is the systems THIS channel names, one channel at a time,
        // so nothing is counted twice. A relay room's lines are mostly copies, and they are what it talks about; left
        // out, its hints would come from the few lines it carried first, and its shortened names be read worse.
        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var frequency = await db.IntelReports.AsNoTracking()
            .Where(r => r.ChannelName == channel && string.Compare(r.ReportedAt, since) >= 0)
            .GroupBy(r => r.SystemId)
            .Select(g => new { g.Key, N = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.N, ct);
        #pragma warning restore CA1309

        var total   = frequency.Values.Sum();
        var regions = frequency.GroupBy(kv => vocabulary.RegionOf(kv.Key))
            .Where(g => g.Key != 0 && total > 0 && g.Sum(kv => kv.Value) >= RegionShare * total)
            .Select(g => g.Key).ToHashSet();
        return (frequency, regions);
    }

    /// <summary>The regions a channel has been seen to report on, in the interface language —
    /// what it goes by when none are set for it. Shown in Settings beside the box.</summary>
    public async Task<IReadOnlyList<string>> LearnedRegionsAsync(string channel, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (_, regions) = await LearnAsync(db, await VocabularyAsync(db, ct), channel, ct);
        if (regions.Count == 0) return [];
        return (await db.SdeRegions.AsNoTracking().Where(r => regions.Contains(r.RegionId))
                    .Select(r => new { r.RegionId, r.Name }).ToListAsync(ct))
            .Select(r => SdeNames.Region(r.RegionId, r.Name)).Order().ToList();
    }

    /// <summary>Region names as typed — English or the interface language, any capitals — as
    /// their English names, and the ones that are no region.</summary>
    public async Task<(IReadOnlyList<string> English, IReadOnlyList<string> Unknown)> ResolveRegionNamesAsync(
        IReadOnlyList<string> typed, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var english = await db.SdeRegions.AsNoTracking().Select(r => new { r.RegionId, r.Name }).ToListAsync(ct);
        var byName  = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in english) byName[r.Name] = r.Name;
        var ids = english.ToDictionary(r => (long)r.RegionId, r => r.Name);
        foreach (var n in await db.SdeNames.AsNoTracking().Where(n => n.Kind == SdeNameKind.Region)
                     .Select(n => new { n.Id, n.Name }).ToListAsync(ct))
            if (ids.TryGetValue(n.Id, out var en)) byName.TryAdd(n.Name, en);

        var found = new List<string>();
        var unknown = new List<string>();
        foreach (var t in typed)
            if (byName.TryGetValue(t.Trim(), out var en)) { if (!found.Contains(en)) found.Add(en); }
            else unknown.Add(t.Trim());
        return (found, unknown);
    }

    /// <summary>The regions set for a channel changed: re-read them on the next pass.</summary>
    public void ForgetChannelHints() => _hints.Clear();

    /// <summary>Whether each one-word character among the candidates has ever been on a
    /// killmail here — as attacker or victim. What decides a name typed in other capitals than
    /// the character's own.</summary>
    private async Task LoadKillmailPresenceAsync(AppDbContext db, HashSet<string> candidates, CancellationToken ct)
    {
        // Every character among them: the candidates are gathered without regard to case, so
        // "Lone" and "lone" in one batch arrive as one.
        var ids = candidates
            .Where(c => _nameCache.TryGetValue(c, out var id) && id is not null)
            .Select(c => _nameCache[c]!.Value)
            .Where(id => !_onKillmail.ContainsKey(id))
            .Distinct().ToList();
        if (ids.Count == 0) return;

        var seen = (await db.KillMailAttackers.AsNoTracking()
                .Where(a => a.CharacterId != null && ids.Contains(a.CharacterId.Value))
                .Select(a => a.CharacterId!.Value).Distinct().ToListAsync(ct))
            .Concat(await db.KillMailDetails.AsNoTracking()
                .Where(k => ids.Contains(k.VictimCharId)).Select(k => k.VictimCharId).Distinct().ToListAsync(ct))
            .ToHashSet();
        foreach (var id in ids) _onKillmail[id] = seen.Contains(id);
    }

    /// <summary>
    /// Pasted names as characters, by name: the local name cache and the user's own characters first,
    /// then ESI's /universe/ids in batches for the rest. What ESI finds goes into the shared name cache,
    /// and what it says is no character is remembered as a miss, as in a pass.
    ///
    /// <para>⚠️ Its own lookups, never the pass's session cache: a paste is resolved on whichever PC it
    /// is made, on its own thread, while the worker's pass may be reading that cache.</para>
    ///
    /// <para>⚠️ A name ESI did not answer for (the call failed) is in neither list of the result: it is
    /// not known to be nobody, and the paste must not count it as an unnamed pilot.</para>
    /// </summary>
    public async Task<IntelNameLookup> ResolveCharactersAsync(
        IReadOnlyCollection<string> names, CancellationToken ct = default)
    {
        var found = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var misses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wanted = names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return new IntelNameLookup(found, misses);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var chunk in wanted.Chunk(500))
        {
            foreach (var c in await db.Characters.AsNoTracking().Where(c => chunk.Contains(c.Name))
                         .Select(c => new { c.Name, c.Id }).ToListAsync(ct))
                found.TryAdd(c.Name, c.Id);
            foreach (var k in await db.UniverseNames.AsNoTracking().Where(n => n.Category == "character" && chunk.Contains(n.Name))
                         .Select(n => new { n.Name, n.EntityId }).ToListAsync(ct))
                found.TryAdd(k.Name, k.EntityId);
        }

        // Names already found to be nobody, recently: not asked about again.
        // ⚠️ The age is checked in memory: a DateTimeOffset comparison does not translate on SQLite.
        var left = wanted.Where(n => !found.ContainsKey(n)).ToList();
        var recheck = DateTimeOffset.UtcNow - MissRecheck;
        foreach (var chunk in left.Chunk(500))
            foreach (var m in await db.NameLookupMisses.AsNoTracking().Where(m => chunk.Contains(m.Name))
                         .Select(m => new { m.Name, m.CheckedAt }).ToListAsync(ct))
                if (m.CheckedAt >= recheck) misses.Add(m.Name);
        left = [.. left.Where(n => !misses.Contains(n))];

        foreach (var slice in left.Chunk(LookupBatch))
        {
            try
            {
                var got = await esi.LookupEntityIdsAsync([.. slice], ct);
                foreach (var (id, name, category) in got)
                    if (category == "character") found.TryAdd(name, id);
                // ESI answered: what it did not name as a character is nobody, kept so even if writing it down fails.
                var nobody = slice.Where(s => !found.ContainsKey(s)).ToList();
                misses.UnionWith(nobody);
                await CacheNamesAsync(db, got, ct);
                await RecordMissesAsync(db, nobody, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // The rest stay not looked up (in neither list), rather than hammering a failing endpoint.
                errorLogger.Log(nameof(IntelService), nameof(ResolveCharactersAsync), ex);
                break;
            }
        }
        return new IntelNameLookup(found, misses);
    }

    /// <summary>The corporation and alliance of each pilot not yet held, from ESI, into the shared
    /// affiliation cache: for a paste, whose pilots no pass has seen.</summary>
    public async Task FetchAffiliationsAsync(IReadOnlyCollection<long> characterIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await EnsureAffiliationsAsync(db, [.. characterIds], ct);
    }

    /// <summary>Fills <see cref="_nameCache"/> for every candidate not already known: the local
    /// name cache first, then ESI for whatever is left.</summary>
    private async Task ResolveAsync(
        AppDbContext db, HashSet<string> candidates, CancellationToken ct)
    {
        var unknown = candidates.Where(c => !_nameCache.ContainsKey(c)).ToList();
        if (unknown.Count == 0) return;

        // Local first — this answers most of them without a request.
        var known = await db.UniverseNames.AsNoTracking()
            .Where(n => n.Category == "character" && unknown.Contains(n.Name))
            .Select(n => new { n.Name, n.EntityId })
            .ToListAsync(ct);

        foreach (var k in known) { _nameCache[k.Name] = k.EntityId; _canonical[k.Name] = k.Name; }

        // Then the names already asked about and found not to be characters. Without this a
        // re-parse asks ESI again about every ship type, gate name and stray word in the
        // channel history, which is the bulk of what a re-parse costs.
        // ⚠️ The age is checked in memory: a DateTimeOffset comparison does not translate on SQLite.
        var fresh = DateTimeOffset.UtcNow - MissRecheck;
        var misses = await db.NameLookupMisses.AsNoTracking()
            .Where(m => unknown.Contains(m.Name)).Select(m => new { m.Name, m.CheckedAt }).ToListAsync(ct);
        foreach (var m in misses.Where(m => m.CheckedAt >= fresh)) _nameCache[m.Name] = null;

        var stillUnknown = unknown.Where(u => !_nameCache.ContainsKey(u)).ToList();
        if (stillUnknown.Count == 0) return;

        for (var i = 0; i < stillUnknown.Count; i += LookupBatch)
        {
            if (ct.IsCancellationRequested) return;

            var slice = stillUnknown.Skip(i).Take(LookupBatch).ToList();
            try
            {
                var found = await esi.LookupEntityIdsAsync(slice, ct);

                foreach (var (id, name, category) in found)
                    if (category == "character")
                    {
                        _nameCache[name] = id;
                        _canonical[name] = name;
                    }

                // Everything in the slice that came back as nothing, or as a corporation or an
                // alliance, is recorded as "not a character" so it is never asked about again.
                var missed = new List<string>();
                foreach (var s in slice)
                    if (_nameCache.TryAdd(s, null)) missed.Add(s);

                await CacheNamesAsync(db, found, ct);
                await RecordMissesAsync(db, missed, ct);
            }
            catch (Exception ex)
            {
                errorLogger.Log(nameof(IntelService), nameof(ResolveAsync), ex);
                return;   // leave the rest unresolved rather than hammering a failing endpoint
            }
        }
    }

    /// <summary>
    /// Remembers names ESI said are not characters, with when it said so. A name is asked about
    /// again once <see cref="MissRecheck"/> has passed, so a character created since under that
    /// name is found; asked again and still nobody, the date moves on.
    /// </summary>
    private static async Task RecordMissesAsync(
        AppDbContext db, List<string> names, CancellationToken ct)
    {
        if (names.Count == 0) return;

        var existing = await db.NameLookupMisses.AsNoTracking()
            .Where(m => names.Contains(m.Name)).Select(m => m.Name).ToListAsync(ct);

        var now = DateTimeOffset.UtcNow;
        if (existing.Count > 0)
            await db.NameLookupMisses.Where(m => existing.Contains(m.Name))
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.CheckedAt, now), ct);

        var fresh = names.Except(existing, StringComparer.Ordinal)
            .Distinct(StringComparer.Ordinal)
            .Select(n => new NameLookupMiss { Name = n, CheckedAt = now })
            .ToList();

        if (fresh.Count == 0) return;

        db.NameLookupMisses.AddRange(fresh);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>Writes newly learned names into the shared cache, so the next run — and every
    /// other feature that resolves entities — starts from a better position.</summary>
    private static async Task CacheNamesAsync(
        AppDbContext db, List<(long Id, string Name, string Category)> found, CancellationToken ct)
    {
        if (found.Count == 0) return;

        var ids      = found.Select(f => f.Id).ToList();
        var existing = await db.UniverseNames.AsNoTracking()
            .Where(n => ids.Contains(n.EntityId)).Select(n => n.EntityId).ToListAsync(ct);

        var fresh = found.Where(f => !existing.Contains(f.Id))
            .GroupBy(f => f.Id).Select(g => g.First())
            .Select(f => new UniverseName
            {
                EntityId = f.Id, Name = f.Name, Category = f.Category, PulledAt = DateTimeOffset.UtcNow,
            })
            .ToList();

        if (fresh.Count == 0) return;

        db.UniverseNames.AddRange(fresh);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }
}
