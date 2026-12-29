using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services.Pi;
using EveConsole.Services.Worklist;

namespace EveConsole.Services;

/// <summary>Where an alert leads: the tool that has more on it.</summary>
public enum OverviewAlertPlace
{
    None, Skills, StandingProjects, StandingBuyOrders, IndustryJobs, Contracts, Mail, Messages, GroupChat, CorpStructures, MercenaryDens, Pi, PiCharacters,
}

/// <summary>One line of the Overview's alerts, in the interface's language.</summary>
public sealed record OverviewAlert(string Message, OverviewAlertPlace Place = OverviewAlertPlace.None)
{
    /// <summary>Whose it is, when it is about one character.</summary>
    public long?  CharacterId   { get; init; }
    public string CharacterName { get; init; } = "";

    public int?  PlanetId      { get; init; }
    public long  CorporationId { get; init; }
    public long? StructureId   { get; init; }
    public long? DenId         { get; init; }

    /// <summary>What it is about, the same from one look to the next while its words change; "" for one that is news some other way:
    /// an alarm, a message. Several alerts may share one.</summary>
    public string Topic { get; init; } = "";
    /// <summary>How many it stands for. More of them than before is news.</summary>
    public long   Count { get; init; } = 1;
    /// <summary>For one that is news by what has happened and not by how many there are: another of these is.</summary>
    public string State { get; init; } = "";

    /// <summary>What <see cref="OverviewAlerts.DismissAsync"/> takes to be rid of it, or null when only seeing to it is.</summary>
    public string? DismissKey  { get; init; }
}

/// <summary>
/// The Overview's alerts: what needs the user now, by the rules switched on in Settings. For the Overview itself and for
/// anything else that shows them.
/// </summary>
public sealed class OverviewAlerts(
    OverviewData data, CorpActivityService corpActivity, StandingBuyOrderService standingBuyOrders,
    IndyFacilityCheckService facilities, PiService pi, AppErrorLogger errors)
{
    private const string AlarmKey = "alarm", NotificationKey = "notif", StructureKey = "structure", DenKey = "den";

    /// <summary>Whether that is the key of an alert an alarm left.</summary>
    public static bool IsAlarm(string? dismissKey) => dismissKey?.StartsWith(AlarmKey + ":", StringComparison.Ordinal) == true;

    /// <summary>
    /// Every alert there is, the user's own alarms first. A group that fails is logged and left out; the rest are still shown.
    /// </summary>
    /// <param name="characterIds">The characters still signed in: <see cref="OverviewData.OwnersAsync"/>.</param>
    /// <param name="failed">Told when a group is left out: what is missing then is not over.</param>
    public async Task<List<OverviewAlert>> EvaluateAsync(List<long> characterIds, AlertSettings on, Action? failed = null, CancellationToken ct = default)
    {
        // The alarms' unconditionally: unlike the rest there is nothing to switch on, because the user asked for each of
        // these when they built the alarm.
        var alerts = await AlarmsAsync(ct).ConfigureAwait(false);

        var now = AppClock.UtcNow;
        var characters = await data.CharactersAsync(characterIds, ct).ConfigureAwait(false);
        if (on.SkillQueueEmpty || on.SkillQueuePaused || on.SkillQueueEmptyInDays)
            alerts.AddRange(await SkillQueuesAsync(characterIds, characters, on, now, ct).ConfigureAwait(false));
        if (on.AssetSafety) alerts.AddRange(await AssetSafetyAsync(characterIds, characters, now, ct).ConfigureAwait(false));
        if (on.InactiveStandingProjects) alerts.AddRange(await InactiveProjectsAsync(ct).ConfigureAwait(false));

        await AddAsync(on.StandingBuyOrdersAttention, "standing buy orders", StandingBuyOrdersAsync).ConfigureAwait(false);

        // Running jobs in a facility with no rig bonus for them. Active only — a finished job cannot be moved, so
        // flagging it is noise rather than a task.
        await AddAsync(on.UnriggedIndustryJobs, "unrigged jobs", async () => Count(await facilities.CountUnriggedRunningAsync().ConfigureAwait(false),
            nameof(OverviewText.AlertUnriggedJobsOther), OverviewAlertPlace.IndustryJobs, "jobs-unrigged")).ConfigureAwait(false);

        // Jobs finished and waiting to be delivered — the output is sitting there and the slot is held until someone
        // collects.
        await AddAsync(on.IndustryJobsReady, "industry jobs ready", async () => Count(await data.JobsReadyAsync(ct).ConfigureAwait(false),
            nameof(OverviewText.AlertJobsReadyOther), OverviewAlertPlace.IndustryJobs, "jobs-ready")).ConfigureAwait(false);

        await AddAsync(on.OutstandingContracts || on.ExpiringContracts, "contracts", () => ContractsAsync(on, now, ct)).ConfigureAwait(false);

        // Unread EVE mail, each MAIL once: a corp or alliance mail reaches every one of the user's characters in it under
        // one mail id, and counting each copy put twenty in the alert for one message. The Eve Mail tool lists it once and
        // marks it read everywhere when opened. Only characters still here: a removed character's headers may linger until
        // the next cleanup.
        await AddAsync(on.UnreadMail, "unread mail", async () => Count(await data.UnreadMailAsync(ct).ConfigureAwait(false),
            nameof(OverviewText.AlertUnreadMailOther), OverviewAlertPlace.Mail, "mail")).ConfigureAwait(false);

        // Direct messages waiting to be read, from every service. Opening the conversation is what clears this.
        await AddAsync(true, "unread direct messages", async () => Count(await data.UnreadDirectMessagesAsync(ct).ConfigureAwait(false),
            nameof(OverviewText.AlertUnreadDirectOther), OverviewAlertPlace.Messages)).ConfigureAwait(false);

        // Jabber rooms that named this person. Opening the room is what clears this.
        await AddAsync(true, "unread room mentions", async () => Count(await data.UnreadRoomMentionsAsync(ct).ConfigureAwait(false),
            nameof(OverviewText.AlertUnreadJabberOther), OverviewAlertPlace.GroupChat)).ConfigureAwait(false);

        // Structures — fuel, attacks and fit — for the corporations with structure alerts on. An attack is dismissed like
        // an asset safety alert: every copy of it, for good.
        await AddAsync(on.StructureFuel || on.StructureAttacked || on.StructureFitMissing || on.StructureFitWrong || on.StructureAmmoLow || on.StructureFightersLow,
            "structures", async () => (await data.StructureAlertsAsync(on).ConfigureAwait(false)).Select(a => new OverviewAlert(a.Message, OverviewAlertPlace.CorpStructures)
            {
                CorporationId = a.CorporationId, StructureId = a.StructureId, DismissKey = Key(StructureKey, a.Notifications),
                Topic = Inv($"structure-{a.Kind}:{(a.Kind == CorpStructureAlertKind.Attacked ? a.StructureId : a.CorporationId)}"), Count = a.Count, State = a.State,
            })).ConfigureAwait(false);

        // Mercenary dens — anarchy, attacks and new operations — on the user's characters' own dens.
        await AddAsync(on.DenAnarchy || on.DenAttacked || on.DenNewMto,
            "mercenary dens", async () => (await data.DenAlertsAsync(on).ConfigureAwait(false)).Select(a => new OverviewAlert(a.Message, OverviewAlertPlace.MercenaryDens)
            {
                DenId = a.DenId, DismissKey = Key(DenKey, a.Notifications),
                Topic = Inv($"den-{(a.Kind == MercenaryDenAlertKind.Reinforced ? MercenaryDenAlertKind.Attacked : a.Kind)}:{a.DenId ?? -a.CharacterId}"), State = a.State,
            })).ConfigureAwait(false);

        await AddAsync(on.PiExtractors || on.PiStorage || on.PiInputs || on.PiFreeSlots, "planetary industry", () => PlanetsAsync(on, ct)).ConfigureAwait(false);
        return alerts;

        async Task AddAsync(bool wanted, string what, Func<Task<IEnumerable<OverviewAlert>>> find)
        {
            if (!wanted) return;
            try { alerts.AddRange(await find().ConfigureAwait(false)); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { errors.Log(nameof(OverviewAlerts), what, ex); failed?.Invoke(); }
        }
    }

    /// <summary>
    /// Rid of an alert for good, by its <see cref="OverviewAlert.DismissKey"/>: an alarm's, or every copy of the
    /// notification it stands for. Anything else is no key, and nothing happens.
    /// </summary>
    public async Task<bool> DismissAsync(string key, CancellationToken ct = default)
    {
        var at = key.IndexOf(':', StringComparison.Ordinal);
        if (at < 0) return false;
        var rest = key[(at + 1)..];
        switch (key[..at])
        {
            case AlarmKey when long.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var alarm):
                await data.DismissAlarmAlertAsync(alarm, ct).ConfigureAwait(false);
                return true;

            case NotificationKey or StructureKey or DenKey:
                var copies = new List<(long, long)>();
                foreach (var copy in rest.Split(','))
                {
                    if (copy.Split(':') is not [var who, var which]
                        || !long.TryParse(who, NumberStyles.None, CultureInfo.InvariantCulture, out var characterId)
                        || !long.TryParse(which, NumberStyles.None, CultureInfo.InvariantCulture, out var notificationId)) return false;
                    copies.Add((characterId, notificationId));
                }
                foreach (var (characterId, notificationId) in copies) await data.DismissNotificationAsync(characterId, notificationId, ct).ConfigureAwait(false);
                return true;

            default: return false;
        }
    }

    private static string? Key(string kind, IReadOnlyList<(long CharacterId, long NotificationId)> notifications) => notifications.Count == 0 ? null
        : $"{kind}:{string.Join(",", notifications.Select(n => string.Create(CultureInfo.InvariantCulture, $"{n.CharacterId}:{n.NotificationId}")))}";

    // ── Each kind ────────────────────────────────────────────────────────────

    private async Task<List<OverviewAlert>> AlarmsAsync(CancellationToken ct) =>
        [.. (await data.AlarmAlertsAsync(ct).ConfigureAwait(false)).Select(a =>
            new OverviewAlert(string.IsNullOrWhiteSpace(a.Body) ? a.Title : $"{a.Title} — {a.Body}")
            {
                DismissKey = string.Create(CultureInfo.InvariantCulture, $"{AlarmKey}:{a.Id}"),
            })];

    private async Task<List<OverviewAlert>> SkillQueuesAsync(
        List<long> characterIds, List<(long Id, string Name)> characters, AlertSettings on, DateTimeOffset now, CancellationToken ct)
    {
        var alerts = new List<OverviewAlert>();
        var warnDays = Math.Max(1, on.SkillQueueEmptyDays);

        // ⚠️ Same rule as the worklist's skill-queue tasks, and it has to stay the same: two places disagreeing about
        // whether a queue is a problem is worse than either alone. Only an existing row saying false silences a character;
        // no row means the character has never been configured, not that it should be ignored.
        var muted = await data.SkillQueueMutedAsync(ct).ConfigureAwait(false);

        // Every character's queue in one query, grouped here: one query each was as many round trips as there are characters.
        var queues = (await data.SkillQueuesAsync(characterIds, ct).ConfigureAwait(false)).ToLookup(q => q.CharacterId);

        foreach (var ch in characters.Where(c => !muted.Contains(c.Id)))
        {
            var finishes = queues[ch.Id].Select(q => q.FinishDate).ToList();
            if (finishes.Count == 0)
            {
                if (on.SkillQueueEmpty) Add("empty", string.Format(OverviewText.AlertSkillQueueEmpty, ch.Name));
                continue;
            }

            if (on.SkillQueuePaused && !finishes.Any(f => f > now)) Add("paused", string.Format(OverviewText.AlertSkillQueuePaused, ch.Name));

            if (on.SkillQueueEmptyInDays && finishes.Max() is { } last && last <= now.AddDays(warnDays))
            {
                var left = last - now;
                var when = left.TotalDays >= 1
                    ? string.Format(OverviewText.DurationDaysHours, (int)left.TotalDays, left.Hours)
                    : string.Format(OverviewText.DurationHoursMinutes, left.Hours, left.Minutes);
                Add("ends", string.Format(OverviewText.AlertSkillQueueEnds, ch.Name, when, warnDays));
            }

            void Add(string what, string message) => alerts.Add(new(message, OverviewAlertPlace.Skills) { CharacterId = ch.Id, CharacterName = ch.Name, Topic = Inv($"skills-{what}:{ch.Id}") });
        }
        return alerts;
    }

    private async Task<IEnumerable<OverviewAlert>> AssetSafetyAsync(List<long> characterIds, List<(long Id, string Name)> characters, DateTimeOffset now, CancellationToken ct)
    {
        var names = characters.ToDictionary(c => c.Id, c => c.Name);
        return (await data.OpenAssetSafetyAsync(characterIds, ct).ConfigureAwait(false))
            // Only while the items are still in safety. The delivery deadline is in the notification body, and once it has
            // passed the game has already moved them — there is nothing left to decide, so it is history rather than an
            // alert. Without this the corrected type string surfaced every event since 2022 in one go.
            .Select(n => (Notification: n, Deadline: AssetSafetyGenerator.WindowEnd(n.Text)))
            .Where(x => x.Deadline > now)
            .OrderBy(x => x.Notification.Timestamp)
            .Select(x => new OverviewAlert(string.Format(OverviewText.AlertAssetSafetyDeadline,
                names.GetValueOrDefault(x.Notification.CharacterId) ?? x.Notification.CharacterId.ToString(CultureInfo.InvariantCulture),
                x.Notification.Timestamp.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), x.Deadline!.Value.ToLocalTime(), (int)(x.Deadline.Value - now).TotalDays))
            {
                DismissKey = Key(NotificationKey, [(x.Notification.CharacterId, x.Notification.NotificationId)]),
                Topic = Inv($"asset-safety:{x.Notification.CharacterId}"), State = Inv($"{x.Notification.NotificationId}"),
            });
    }

    private async Task<IEnumerable<OverviewAlert>> InactiveProjectsAsync(CancellationToken ct)
    {
        // Of the corporations with standing projects, not just the personal ones: the one running them may not be marked so.
        var inactive = 0;
        foreach (var corporationId in await data.StandingProjectCorporationsAsync(ct).ConfigureAwait(false))
            inactive += await corpActivity.CountInactiveStandingProjectsAsync(corporationId, ct).ConfigureAwait(false);
        return Count(inactive, nameof(OverviewText.AlertInactiveProjectsOther), OverviewAlertPlace.StandingProjects, "projects");
    }

    /// <summary>Standing buy orders that are missing, outbid, nearly exhausted or nearly expired.</summary>
    private async Task<IEnumerable<OverviewAlert>> StandingBuyOrdersAsync()
    {
        var rows = await standingBuyOrders.BuildGridRowsAsync().ConfigureAwait(false);
        var matched = rows.Where(r => r.MatchStatus == "matched").ToList();

        // Each order is reported once, under its most urgent reason, so the numbers add up to the number of orders. Broken
        // out rather than a single total: "3 need attention" doesn't say whether to place an order, raise a price, top one
        // up or renew one, and those are different jobs.
        (int Orders, string Family)[] found =
        [
            (rows.Count - matched.Count,                                              nameof(OverviewText.SboMissingOther)),
            (matched.Count(r => r.IsOutbid),                                          nameof(OverviewText.SboOutbidOther)),
            (matched.Count(r => r is { IsOutbid: false, IsLow: true }),               nameof(OverviewText.SboNearlyBoughtOutOther)),
            (matched.Count(r => r is { IsOutbid: false, IsLow: false, IsExpiringSoon: true }), nameof(OverviewText.SboCloseToExpiryOther)),
        ];
        var reasons = found.Where(f => f.Orders > 0).Select(f => Counted(f.Family, f.Orders)).ToList();
        return reasons.Count == 0 ? []
            : [new(string.Format(OverviewText.AlertStandingBuyOrders, string.Join(CommonText.ListSeparator, reasons)), OverviewAlertPlace.StandingBuyOrders) { Topic = "standing-orders", Count = found.Sum(f => f.Orders) }];
    }

    /// <summary>
    /// Contracts on the user's side of the table: the active ones assigned to a character or personal corporation, which
    /// are waiting on them; and, of those and the ones they issued, any in the last 15% of its life.
    /// </summary>
    private async Task<IEnumerable<OverviewAlert>> ContractsAsync(AlertSettings on, DateTimeOffset now, CancellationToken ct)
    {
        var (mine, active) = await data.LiveContractsAsync(now, ct).ConfigureAwait(false);
        var alerts = new List<OverviewAlert>();
        if (on.OutstandingContracts)
            alerts.AddRange(Count(active.Count(c => c.AssigneeId is { } to && mine.Contains(to)), nameof(OverviewText.AlertContractsToYouOther), OverviewAlertPlace.Contracts, "contracts-to-you"));
        if (on.ExpiringContracts)
            alerts.AddRange(Count(active.Count(Expiring), nameof(OverviewText.AlertContractsExpiringOther), OverviewAlertPlace.Contracts, "contracts-expiring"));
        return alerts;

        bool Expiring(LiveContract c)
        {
            if (c.DateExpired is not { } end) return false;
            if (!mine.Contains(c.ForCorporation ? c.IssuerCorporationId : c.IssuerId) && !(c.AssigneeId is { } to && mine.Contains(to))) return false;
            var life = end - c.DateIssued;
            return life > TimeSpan.Zero && now >= end - TimeSpan.FromTicks((long)(life.Ticks * 0.15));
        }
    }

    /// <summary>
    /// Planetary Industry: only the characters that do PI (<see cref="PiService"/> returns no one else). One line per kind
    /// of trouble: named and leading to the colony when it is one colony, counted and leading to the list when there are
    /// several — twenty-two colonies left alone for a month should be one line, not forty-four.
    /// </summary>
    private async Task<IEnumerable<OverviewAlert>> PlanetsAsync(AlertSettings on, CancellationToken ct)
    {
        var alerts   = new List<OverviewAlert>();
        var limits   = pi.Settings.Thresholds;
        var colonies = await pi.ColoniesAsync(AppClock.UtcNow, ct).ConfigureAwait(false);
        var judged   = colonies.Select(c => (C: c, A: PiColonyAttention.For(c.Forecast, limits))).OrderBy(x => x.A.NextActionAt ?? DateTimeOffset.MaxValue).ToList();

        if (on.PiExtractors)
            Add("pi-extractors", x => x.A.ExtractorsStopped || x.A.ExtractorsStopping, a => a.ExtractorsStopped, a => a.ExtractorsStopAt,
                OverviewText.AlertPiExtractorsStopped, OverviewText.AlertPiExtractorsStopping, nameof(OverviewText.AlertPiExtractorsManyOther));
        if (on.PiStorage)
            Add("pi-storage", x => x.A.StorageFull || x.A.StorageFilling, a => a.StorageFull, a => a.StorageFullAt,
                OverviewText.AlertPiStorageFull, OverviewText.AlertPiStorageFilling, nameof(OverviewText.AlertPiStorageManyOther));
        if (on.PiInputs)
            Add("pi-inputs", x => x.C.Forecast.Kind == PiColonyKind.Factory && (x.A.InputsOut || x.A.InputsLow), a => a.InputsOut, a => a.InputsRunOutAt,
                OverviewText.AlertPiInputsOut, OverviewText.AlertPiInputsLow, nameof(OverviewText.AlertPiInputsManyOther));

        if (on.PiFreeSlots)
        {
            var free = (await pi.CharactersAsync(ct).ConfigureAwait(false)).Where(c => c.ColoniesFree > 0).ToList();
            if (free is [var one])
                alerts.Add(new(Plurals.Format(OverviewText.ResourceManager, nameof(OverviewText.AlertPiFreeSlotsOther), one.ColoniesFree, one.Name), OverviewAlertPlace.PiCharacters)
                {
                    CharacterId = one.CharacterId, CharacterName = one.Name, Topic = "pi-slots",
                });
            else alerts.AddRange(Count(free.Count, nameof(OverviewText.AlertPiFreeSlotsCharsOther), OverviewAlertPlace.PiCharacters, "pi-slots"));
        }
        return alerts;

        void Add(string topic, Func<(PiColonyStatus C, PiColonyAttention A), bool> hit, Func<PiColonyAttention, bool> already, Func<PiColonyAttention, DateTimeOffset?> at,
                 string now, string soon, string manyFamily)
        {
            var hits = judged.Where(hit).ToList();
            if (hits is not [var (c, a)]) { alerts.AddRange(Count(hits.Count, manyFamily, OverviewAlertPlace.Pi, topic)); return; }
            alerts.Add(new(already(a) ? string.Format(now, c.CharacterName, PiNames.Planet(c))
                                      : string.Format(soon, c.CharacterName, PiNames.Planet(c), PiFormat.Duration(at(a)!.Value - a.Now)), OverviewAlertPlace.Pi)
            {
                CharacterId = c.CharacterId, CharacterName = c.CharacterName, PlanetId = c.PlanetId, Topic = topic,
            });
        }
    }

    // ── Words ────────────────────────────────────────────────────────────────

    private static IEnumerable<OverviewAlert> Count(int n, string family, OverviewAlertPlace place, string topic = "") => n > 0 ? [new(Counted(family, n), place) { Topic = topic, Count = n }] : [];

    private static string Inv(FormattableString text) => FormattableString.Invariant(text);

    /// <summary>A counted phrase, in the form <paramref name="n"/> needs. The family is named by its Other entry, as
    /// <see cref="Plurals"/> names them.</summary>
    private static string Counted(string family, long n) => Plurals.Format(OverviewText.ResourceManager, family, n);
}
