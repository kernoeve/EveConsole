using System.Globalization;
using System.Text;
using System.Text.Json;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Monitoring;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Alarms.Conditions;

/// <summary>
/// The wake-up call. Fires, in up to three stages, when one of the capsuleer's characters in a
/// named hull or ship class undocks and is still sitting in that same system after a number of
/// seconds — a jump freighter left on a tether while its pilot dozes off at the keyboard, which
/// has cost a hundred billion ISK in one night. Nothing says whether a ship is moving; what can
/// be said is that it undocked, has not docked, and has not left the system, and that is enough.
///
/// <para>An <em>episode</em> is one undock: it begins at the instant the location poll saw the
/// character go from docked to in space (<c>UndockedAt</c>) and ends when they dock, change
/// system or log off. Each stage fires once per episode, keyed on the episode and the stage, so
/// the ordinary seen-key ledger gives "once per stage" for free. When several stages are due at
/// once — the app was away — only the highest is raised.</para>
///
/// <para>An acknowledgement — the dialog's button, or typing or talking in the agent chat at
/// all — quiets the episode for a number of minutes (they may be waiting on a bridge). When that
/// lapses and the ship is still there, the first stage fires again at once and the later ones
/// follow at their usual distances after it. The snooze belongs to the episode: a pilot who
/// docks and undocks again is awake, and the next undock gets its own stages.</para>
///
/// <para>The same activity before any stage is due restarts the clock instead: the first stage
/// comes its usual seconds after the last word, not after the undock. A word is not a promise to
/// stay awake for half an hour.</para>
///
/// <para>The same check has a second mode, for the other way to lose a jump freighter: it
/// <em>landed</em> — by jump drive or bridge, somewhere no stargate leads from where it was —
/// and is still in space. The episode is then the arrival, and the stages count from it; a
/// gate jump, which always lands next door, does not start one. Only hulls with a jump drive
/// are watched in that mode, whatever the Flying list says. The episode ends at the first dock
/// after the landing, for good: a pilot who docked is awake, and the undock that follows in
/// the same system is an ordinary undock, the other mode's business.</para>
///
/// <para>Stopping the ship after an undock ends that episode too, unless unticked: the danger
/// is drifting off the undock, and a stopped ship does not drift — besides, somebody pressed
/// it. Only the game log says so ("Ship stopping"), so it needs the log folder of the client
/// the character is on; without it the stages run as before.</para>
///
/// <para>Repeat and cooldown do not apply to a staged alarm; the stages are its cadence.</para>
/// </summary>
public sealed class ShipAdriftCondition : IAlarmCondition
{
    public const int StageCount = 3;

    private const int DefaultStage1 = 180;
    private const int DefaultStage2 = 240;
    private const int DefaultStage3 = 300;
    private const int DefaultSnooze = 30;

    /// <summary>
    /// How long before the undock stamp a stop still counts. The stamp is the location poll
    /// seeing the character in space: one second's poll behind ESI's five-second cache, so up to
    /// about six seconds after the undock — and no stop comes sooner than seven seconds after
    /// one, the squeeze being about ten. The other way, a stop pressed on the way in to dock was
    /// at least twelve seconds before the next undock in every log read. Five sits between.
    /// A slow poll can only make a stop miss, and the alarm then fires as it always did.
    /// </summary>
    private static readonly TimeSpan StopSlack = TimeSpan.FromSeconds(5);

    private const int CapsuleGroupId   = 29;
    private const int AttrJumpFuelType = 866;   // a hull with this dogma attribute has a jump drive

    public string TypeKey     => "undocked_too_long";
    public string DisplayName => "Undocked too long";

    public string Description =>
        "Fires in up to three stages when one of your characters in a named hull or " +
        "ship class undocks and is still sitting in that same system after a number of seconds — a " +
        "freighter or jump freighter on a tether while its pilot dozes off. Or, ticked for jump " +
        "arrivals, when a jump-capable hull has landed by jump drive or bridge and is still in " +
        "space — the thirty seconds after a jump. Docking, leaving the " +
        "system or logging off ends it. Pressing the dialog's button, or typing or speaking in the " +
        "agent chat at all, quiets it for a while; when that lapses and the ship is still there, the " +
        "stages start over; doing so before any stage is due restarts its clock instead. Stopping the ship after the undock (the game log's \"Ship stopping\") ends " +
        "it too, unless unticked. Each stage has its own actions — TTS direct or the agent to say the stage's " +
        "line, a dialog, a sound that repeats until acknowledged. Repeat and cooldown do not apply.";

    public int Stages => StageCount;

    /// <summary>A person typing or talking to the agent is there, whatever they say and whether or
    /// not the model ever answers — the model need not call anything.</summary>
    public bool ActivityAcknowledges => true;

    /// <summary>What the call is about, never the name the alarm was given.</summary>
    public string? AckWindowTitle => AlarmsText.AdriftTitle;

    public object ParameterSchema => new
    {
        type = "object",
        properties = new
        {
            arrivals = new
            {
                type        = "boolean",
                title       = "Jump arrivals, not undocks",
                description = "Ticked: the clock starts when a jump-capable hull lands in a system no " +
                              "stargate leads to from where it was — a jump drive or a bridge — and is " +
                              "still in space; only hulls with a jump drive are watched, and an empty " +
                              "Flying list means all of them. Unticked: the clock starts at an undock, " +
                              "any hull, and Flying must name what to watch.",
            },
            stop_ends = new
            {
                type        = "boolean",
                @default    = true,
                title       = "Stopping the ship ends it",
                description = "Ticked: a \"Ship stopping\" in the game log after the undock ends that " +
                              "undock's alarm — a stopped ship does not drift off the undock, and " +
                              "somebody pressed it. Needs that client's game logs being read.",
                show_if     = new Dictionary<string, string[]> { ["arrivals"] = ["false"] },
            },
            ships = new
            {
                type        = "array",
                items       = new { type = "string" },
                format      = "ship-name",
                title       = "Flying",
                description = "Hull names (\"Rhea\") or ship classes (\"Freighter\", \"Jump Freighter\", " +
                              "\"Hauler\"), any mix. Only these are watched — or, for jump arrivals, " +
                              "leave it empty for every jump-capable hull.",
            },
            stage1_seconds = new
            {
                type        = "integer",
                optional    = true,
                @default    = DefaultStage1,
                title       = "Stage 1 after",
                suffix      = "seconds undocked",
                description = "The first, gentler stage. Untick to skip it.",
            },
            stage2_seconds = new
            {
                type        = "integer",
                optional    = true,
                @default    = DefaultStage2,
                title       = "Stage 2 after",
                suffix      = "seconds undocked",
                description = "Untick to skip it.",
            },
            stage3_seconds = new
            {
                type        = "integer",
                optional    = true,
                @default    = DefaultStage3,
                title       = "Stage 3 after",
                suffix      = "seconds undocked",
                description = "The last resort — pair it with a Sound action set to repeat until " +
                              "acknowledged. Untick to skip it.",
            },
            snooze_minutes = new
            {
                type        = "integer",
                @default    = DefaultSnooze,
                title       = "Quiet after an acknowledgement",
                suffix      = "minutes",
                description = "How long the dialog's button, or typing or speaking in the agent chat, keeps this quiet while the ship " +
                              "stays undocked — long enough to wait on a titan bridge. Then the stages " +
                              "start over.",
            },
        },
    };

    // The editor's words; the three above are the agent's and stay English.
    public string ScreenName        => AlarmsText.CheckUndockedTooLong;
    public string ScreenDescription => AlarmsText.CheckUndockedTooLongNote;

    public AlarmFieldText? ScreenField(string property) => property switch
    {
        "arrivals"       => new(AlarmsText.AdriftArrivalsLabel, AlarmsText.AdriftArrivalsNote),
        "stop_ends"      => new(AlarmsText.AdriftStopEndsLabel, AlarmsText.AdriftStopEndsNote),
        // Examples as the game names them in the interface language: names the box takes.
        "ships"          => new(AlarmsText.FlyingLabel,         string.Format(AlarmsText.AdriftShipsNote,
                                SdeNames.Type(28844, "Rhea"), SdeNames.Group(513, "Freighter"),
                                SdeNames.Group(902, "Jump Freighter"), SdeNames.Group(28, "Hauler"))),
        "stage1_seconds" => new(string.Format(AlarmsText.AdriftStageLabel, 1), AlarmsText.AdriftStage1Note, AlarmsText.SuffixSecondsUndocked),
        "stage2_seconds" => new(string.Format(AlarmsText.AdriftStageLabel, 2), AlarmsText.AdriftStage2Note, AlarmsText.SuffixSecondsUndocked),
        "stage3_seconds" => new(string.Format(AlarmsText.AdriftStageLabel, 3), AlarmsText.AdriftStage3Note, AlarmsText.SuffixSecondsUndocked),
        "snooze_minutes" => new(AlarmsText.AdriftSnoozeLabel,   AlarmsText.AdriftSnoozeNote,   AlarmsText.SuffixMinutes),
        _                => null,
    };

    public string Describe(JsonElement config)
    {
        var ships    = ReadList(config, "ships");
        var stages   = StageSeconds(config);
        var arrivals = ReadBool(config, "arrivals");
        var text     = string.Format(arrivals ? AlarmsText.AdriftDescLanded : AlarmsText.AdriftDescUndocked,
            ships.Count > 0 ? AlarmWords.Few(ships) : arrivals ? AlarmsText.AdriftAnyJumpHull : AlarmsText.AdriftNoClasses);
        if (stages.Count > 0)
            text = string.Format(arrivals ? AlarmsText.AdriftDescAfterLanding : AlarmsText.AdriftDescAfterUndock, text,
                string.Join(CommonText.ListSeparator, stages.Select(s => string.Format(AlarmsText.IntervalSeconds, s.Seconds))));
        text = string.Format(AlarmsText.AdriftDescQuiet, text, Snooze(config));
        return !arrivals && StopEnds(config) ? string.Format(AlarmsText.AdriftDescStopEnds, text) : text;
    }

    public (string Title, string Body) DefaultText(
        string alarmName, JsonElement config, IReadOnlyList<AlarmMatch> matches)
    {
        if (matches.Count == 1 && matches[0].Detail is { } d && d.ContainsKey("character"))
        {
            // In the interface language. "Acknowledge" in the body names the dialog's button.
            return (AlarmsText.AdriftTitle,
                    string.Format(IsArrival(d) ? AlarmsText.AdriftBodyLanded : AlarmsText.AdriftBodyUndocked,
                                  Str(d, "character"), SpokenHullWord(d), AlarmWords.System(d), SpokenSpan(d), Snooze(config)));
        }
        // Never the alarm's own name: it is the capsuleer's label, not what the call is about.
        return (AlarmsText.AdriftTitle, IAlarmCondition.JoinSummaries(matches));
    }

    /// <summary>The stage's line, for an action that speaks it without a model.</summary>
    public string? Announcement(JsonElement config, IReadOnlyList<AlarmMatch> matches)
        => matches.Count > 0 && matches[0].Detail is { } d ? StageLine(StageOf(matches[0]), d) : null;

    /// <summary>
    /// The whole prompt for the agent: what to say for this stage, word for word, and that the
    /// reply is the acknowledgement. Asking "is everything all right" needs a reply, which is
    /// the one thing the generic prompt forbids.
    ///
    /// <para>⚠️ English, and so are the hull, the time and the name it uses, since the agent reads
    /// it. The line to say is the one exception: it is said to the person, so it is the stage's
    /// line in the interface language, the same words a TTS action would speak.</para>
    /// </summary>
    public string? AgentPrompt(JsonElement config, IReadOnlyList<AlarmMatch> matches)
    {
        if (matches.Count == 0 || matches[0].Detail is not { } d) return null;

        var stage = StageOf(matches[0]);
        var line  = StageLine(stage, d);
        return
            $"""
             ALARM FIRED — a ship undocked too long, not a request to look anything up.

             {Str(d, "character")}'s {HullWord(d)} {(IsArrival(d) ? "landed in" : "undocked in")} {Str(d, "system")} {Span(d)} ago
             and is still there, not docked. Stage {stage} of {StageCount}.

             Say exactly this, word for word, and nothing before it: {line}
             Then stop and wait. You are speaking to {User(d)}, the person at the keyboard, about
             their character {Str(d, "character")}. They may be asleep. Any reply from them,
             whatever it says, resets this alarm by itself — you need not do anything for that. If
             they say all is well, acknowledge in a few words. Do not call any tools.
             """;
    }

    /// <summary>
    /// Addressed to the person at the keyboard, by the name they gave the agent; the character is
    /// named too, because they may have several clients up and need to know which one. The
    /// character is not who is being spoken to. In the interface language: it is said to them.
    /// </summary>
    internal static string StageLine(int stage, IReadOnlyDictionary<string, object?> d)
    {
        var user    = SpokenUser(d);
        var name    = Str(d, "character");
        var hull    = SpokenHullWord(d);
        var system  = AlarmWords.System(d);
        var span    = SpokenSpan(d);

        // The name opens every line, so it is capitalised — "Capsuleer, …".
        return (IsArrival(d), stage) switch
        {
            (true,  1) => string.Format(AlarmsText.AdriftLandedStage1,   Cap(user), name, hull, system, span),
            (true,  2) => string.Format(AlarmsText.AdriftLandedStage2,   Cap(user), name, hull, system, span),
            (true,  _) => string.Format(AlarmsText.AdriftLandedStage3,   Cap(user), name, hull, system, span),
            (false, 1) => string.Format(AlarmsText.AdriftUndockedStage1, Cap(user), name, hull, system, span),
            (false, 2) => string.Format(AlarmsText.AdriftUndockedStage2, Cap(user), name, hull, system, span),
            (false, _) => string.Format(AlarmsText.AdriftUndockedStage3, Cap(user), name, hull, system, span),
        };
    }

    private static bool IsArrival(IReadOnlyDictionary<string, object?> d)
        => d.TryGetValue("arrival", out var a) && a is true;

    /// <summary>"45 seconds" under two minutes, "3 minutes" from there — a jump alarm is set in seconds.
    /// English, for the agent's prompt; <see cref="SpokenSpan"/> is the person's.</summary>
    private static string Span(IReadOnlyDictionary<string, object?> d)
    {
        var seconds = d.TryGetValue("seconds", out var s) && s is int n ? n : Minutes(d) * 60;
        if (seconds < 120) return seconds == 1 ? "1 second" : $"{seconds} seconds";
        var minutes = (int)Math.Round(seconds / 60.0);
        return minutes == 1 ? "1 minute" : $"{minutes} minutes";
    }

    /// <summary>The same span in the interface language, for what the person reads and hears.</summary>
    private static string SpokenSpan(IReadOnlyDictionary<string, object?> d)
    {
        var seconds = d.TryGetValue("seconds", out var s) && s is int n ? n : Minutes(d) * 60;
        if (seconds < 120)
            return Plurals.Format(AlarmsText.ResourceManager, nameof(AlarmsText.SpanSecondsOther), seconds);
        var minutes = (int)Math.Round(seconds / 60.0);
        return Plurals.Format(AlarmsText.ResourceManager, nameof(AlarmsText.SpanMinutesOther), minutes);
    }

    /// <summary>The person's name as the agent knows it, or "capsuleer" when they never gave one.
    /// English, for the agent's prompt.</summary>
    private static string User(IReadOnlyDictionary<string, object?> d)
        => Str(d, "user") is { Length: > 0 } u ? u : "capsuleer";

    /// <summary>The same, with "capsuleer" in the interface language, for what is said to them.</summary>
    private static string SpokenUser(IReadOnlyDictionary<string, object?> d)
        => Str(d, "user") is { Length: > 0 } u ? u : AlarmsText.AdriftCapsuleer;

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>
    /// One watched character in space on an episode: where it stands against the stages now.
    /// <see cref="Due"/> is the highest stage due, 0 for none yet; <see cref="Quiet"/> holds the
    /// snooze when one is running for this episode, which keeps every stage back.
    /// </summary>
    private sealed record Situation(
        CharacterStatus Status, string HullName, string HullGroup, bool IsPod,
        DateTimeOffset StartedAt, int SystemId, string Episode, string ScopeKey,
        AlarmSnooze? Snooze, bool Quiet, int Due);

    public async Task<IReadOnlyList<AlarmMatch>> EvaluateAsync(
        JsonElement config, AlarmEvaluationContext ctx, CancellationToken ct = default)
    {
        var stages = StageSeconds(config);
        if (stages.Count == 0) return [];
        var arrivals      = ReadBool(config, "arrivals");
        var snoozeMinutes = Snooze(config);
        var now           = ctx.Now;

        await using var db = await ctx.DbFactory.CreateDbContextAsync(ct);
        var due = (await SituationsAsync(db, config, ctx, ct)).Where(x => x.Due > 0).ToList();
        if (due.Count == 0) return [];

        var charIds = due.Select(x => x.Status.CharacterId).ToList();
        var names   = await db.Characters.AsNoTracking()
            .Where(c => charIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var sysIds  = due.Select(x => x.SystemId).Distinct().ToList();
        var systems = await db.SdeSolarSystems.AsNoTracking()
            .Where(s => sysIds.Contains(s.SolarSystemId)).ToDictionaryAsync(s => s.SolarSystemId, s => s.Name, ct);

        // Who to address: the name the person gave the agent, shared in the database like the
        // rest of the agent's personalisation, so every client says the same thing.
        var user = (await db.AppPreferences.AsNoTracking()
            .Where(p => p.Key == "agent.user_name").Select(p => p.Value).FirstOrDefaultAsync(ct))?.Trim();

        var matches = new List<AlarmMatch>();
        foreach (var x in due)
        {
            var s          = x.Status;
            var generation = x.Snooze is not null ? x.Snooze.Until.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss") : "-";
            var seconds    = (int)Math.Round((now - x.StartedAt).TotalSeconds);
            var minutes    = (int)Math.Round(seconds / 60.0);
            var detail     = new Dictionary<string, object?>
            {
                ["character_id"]   = s.CharacterId,
                ["character"]      = names.GetValueOrDefault(s.CharacterId) ?? string.Format(AlarmsText.CharacterNumbered, s.CharacterId),
                ["user"]           = string.IsNullOrEmpty(user) ? null : user,
                ["hull"]           = x.HullName,
                ["hull_type_id"]   = s.ShipTypeId,
                ["ship_class"]     = x.HullGroup,
                ["is_pod"]         = x.IsPod,
                ["ship_name"]      = s.ShipName,
                ["system"]         = systems.GetValueOrDefault(x.SystemId) ?? AlarmWords.UnknownSystem,
                ["system_id"]      = x.SystemId,
                ["arrival"]        = arrivals,
                ["from_system_id"] = arrivals ? s.PreviousSystemId : null,
                ["undocked_at"]    = x.StartedAt,
                ["seconds"]        = seconds,
                ["minutes"]        = minutes,
                ["stage"]          = x.Due,
                ["stage_seconds"]  = stages.First(st => st.Stage == x.Due).Seconds,
                ["scope_key"]      = x.ScopeKey,
                ["episode"]        = x.Episode,
                ["snooze_minutes"] = snoozeMinutes,
            };

            matches.Add(new AlarmMatch(
                $"{(arrivals ? "landed" : "adrift")}:{x.ScopeKey}|{x.Episode}|{generation}|{x.Due}",
                arrivals
                    ? string.Format(AlarmsText.AdriftSumLanded, detail["character"], AlarmWords.HullName(detail), AlarmWords.System(detail), SpokenSpan(detail), x.Due)
                    : string.Format(AlarmsText.AdriftSumUndocked, detail["character"], AlarmWords.HullName(detail), AlarmWords.System(detail), minutes, x.Due))
            {
                Detail = detail,
            });
        }
        return matches;
    }

    /// <summary>
    /// The capsuleer is at the keyboard. A situation with a stage due is acknowledged: quiet for
    /// the snooze, as the dialog's button would. One with none due yet has its clock restarted,
    /// so the first stage comes its usual seconds from now; one already quiet is never shortened.
    /// </summary>
    public async Task<IReadOnlyList<AlarmActivityReset>> ActivityResetsAsync(
        JsonElement config, AlarmEvaluationContext ctx, CancellationToken ct = default)
    {
        var stages = StageSeconds(config);
        if (stages.Count == 0) return [];
        var firstStage = TimeSpan.FromSeconds(stages[0].Seconds);
        var snooze     = TimeSpan.FromMinutes(Snooze(config));
        var now        = ctx.Now.ToUniversalTime();

        await using var db = await ctx.DbFactory.CreateDbContextAsync(ct);
        var resets = new List<AlarmActivityReset>();
        foreach (var x in await SituationsAsync(db, config, ctx, ct))
        {
            if (x.Due > 0)
                resets.Add(new(x.ScopeKey, x.Episode, now + snooze, Ringing: true));
            else
            {
                // A snooze lapsing sets the clock back by the first stage (see SituationsAsync),
                // so quiet until now + that is "the first stage that long from now".
                var until = now + firstStage;
                if (x.Quiet && x.Snooze!.Until > until) until = x.Snooze.Until.ToUniversalTime();
                resets.Add(new(x.ScopeKey, x.Episode, until, Ringing: false));
            }
        }
        return resets;
    }

    /// <summary>Every watched character on an episode now, due or not.</summary>
    private async Task<List<Situation>> SituationsAsync(
        AppDbContext db, JsonElement config, AlarmEvaluationContext ctx, CancellationToken ct)
    {
        var arrivals  = ReadBool(config, "arrivals");
        var shipNames = ReadList(config, "ships");
        var wantShips = shipNames.Select(Norm).ToHashSet();
        if (wantShips.Count == 0 && !arrivals) return [];

        var stages = StageSeconds(config);
        if (stages.Count == 0) return [];
        var now    = ctx.Now;

        // Every character in space right now with the episode's stamp on record. For undocks,
        // still in the system they undocked in; for arrivals, the last change of system is by
        // definition into the system they are in. Tested here rather than in SQL only because
        // it is one row per character.
        var inSpace = await db.CharacterStatuses.AsNoTracking()
            .Where(s => s.Online && s.ShipTypeId != null && s.StationId == null && s.StructureId == null)
            .ToListAsync(ct);
        var adrift = arrivals
            ? inSpace.Where(s => s.SystemChangedAt != null && s.PreviousSystemId != null && s.SolarSystemId != null && !DockedSinceLanding(s)).ToList()
            : inSpace.Where(s => s.UndockedAt != null && s.UndockedSystemId != null && s.SolarSystemId == s.UndockedSystemId).ToList();
        if (!arrivals && StopEnds(config) && adrift.Count > 0)
        {
            var stopped = await StoppedSinceUndockAsync(db, adrift, ct);
            adrift = adrift.Where(s => !stopped.Contains(s.CharacterId)).ToList();
        }
        if (adrift.Count == 0) return [];

        var typeIds = adrift.Select(s => s.ShipTypeId!.Value).Distinct().ToList();
        var hulls   = await (from t in db.SdeTypes.AsNoTracking()
                             join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                             where typeIds.Contains(t.TypeId)
                             select new { t.TypeId, t.Name, g.GroupId, Group = g.Name })
                            .ToDictionaryAsync(x => x.TypeId, ct);

        // Hulls and classes named in the client's other languages, as the ids they name.
        var otherShips = await OtherLanguageNames.IdsAsync(db, shipNames, ct, SdeNameKind.Type, SdeNameKind.Group);

        // Arrivals: only a hull with a jump drive, and only a landing no gate could have made —
        // the previous system and this one are not neighbours on the stargate map.
        var jumpCapable = arrivals
            ? (await db.SdeTypeDogmaAttributes.AsNoTracking()
                .Where(a => typeIds.Contains(a.TypeId) && a.AttributeId == AttrJumpFuelType && a.Value > 0)
                .Select(a => a.TypeId).ToListAsync(ct)).ToHashSet()
            : [];
        if (arrivals)
        {
            var landed = new List<CharacterStatus>();
            foreach (var s in adrift.Where(s => jumpCapable.Contains(s.ShipTypeId!.Value)))
                if (!await AdjacentAsync(db, s.PreviousSystemId!.Value, s.SolarSystemId!.Value, ct))
                    landed.Add(s);
            adrift = landed;
            if (adrift.Count == 0) return [];
        }

        var snoozes = await db.AlarmSnoozes.AsNoTracking()
            .Where(s => s.AlarmId == ctx.Alarm.Id).ToDictionaryAsync(s => s.ScopeKey, ct);

        var firstStage = stages[0].Seconds;
        var found      = new List<Situation>();
        foreach (var s in adrift)
        {
            if (!hulls.TryGetValue(s.ShipTypeId!.Value, out var hull)) continue;
            var isPod = hull.GroupId == CapsuleGroupId;
            var named = wantShips.Contains(Norm(hull.Name)) || wantShips.Contains(Norm(hull.Group))
                     || otherShips[SdeNameKind.Type].Contains(hull.TypeId) || otherShips[SdeNameKind.Group].Contains(hull.GroupId)
                     || (isPod && wantShips.Contains("pod"));
            if (wantShips.Count > 0 && !named) continue;

            var undockedAt = (arrivals ? s.SystemChangedAt : s.UndockedAt)!.Value.ToUniversalTime();
            var systemId   = arrivals ? s.SolarSystemId!.Value : s.UndockedSystemId!.Value;
            var episode    = EpisodeKey(undockedAt);
            var scopeKey   = s.CharacterId.ToString(CultureInfo.InvariantCulture);

            // A snooze counts only for the episode it was given in.
            var snooze = snoozes.TryGetValue(scopeKey, out var sn) && sn.Episode == episode ? sn : null;
            var quiet  = snooze is not null && now < snooze.Until;

            // After a snooze lapses the first stage is due at once and the rest keep their
            // distances from it; the clock is set back so the arithmetic says the same thing.
            var clockStart = snooze is not null ? snooze.Until.AddSeconds(-firstStage) : undockedAt;
            var elapsed    = (now - clockStart).TotalSeconds;
            var due        = quiet ? 0 : stages.Where(st => elapsed >= st.Seconds).Select(st => st.Stage).DefaultIfEmpty(0).Max();

            found.Add(new Situation(s, hull.Name, hull.Group, isPod, undockedAt, systemId, episode, scopeKey, snooze, quiet, due));
        }
        return found;
    }

    /// <summary>
    /// The characters whose game log says "Ship stopping" since their undock — less
    /// <see cref="StopSlack"/>, for the poll's lag behind the undock itself.
    /// </summary>
    private static async Task<HashSet<long>> StoppedSinceUndockAsync(
        AppDbContext db, IReadOnlyList<CharacterStatus> undocked, CancellationToken ct)
    {
        var from    = undocked.ToDictionary(s => s.CharacterId, s => s.UndockedAt!.Value - StopSlack);
        var ids     = from.Keys.ToList();
        var since   = GameLogRules.FormatTimestamp(from.Values.Min());
        #pragma warning disable CA1309 // EF Core translates only the two-argument string.Compare to SQL; ISO-8601 text sorts the same under any collation.
        var stops   = await db.GameLogEvents.AsNoTracking()
            .Where(e => e.CharacterId != null && ids.Contains(e.CharacterId.Value)
                     && e.Kind == GameLogRules.KindShipStopped && string.Compare(e.OccurredAt, since) >= 0)
            .Select(e => new { CharacterId = e.CharacterId!.Value, e.OccurredAt })
            .ToListAsync(ct);
        #pragma warning restore CA1309

        // OccurredAt is ISO-8601 UTC to the second, so it compares as text against the same format.
        return stops.Where(e => string.CompareOrdinal(e.OccurredAt, GameLogRules.FormatTimestamp(from[e.CharacterId])) >= 0)
                    .Select(e => e.CharacterId).ToHashSet();
    }

    /// <summary>Whether a stargate joins the two systems. A jump drive lands where none does.</summary>
    private static Task<bool> AdjacentAsync(AppDbContext db, int fromId, int toId, CancellationToken ct)
        => (from a in db.SdeStargates.AsNoTracking()
            join b in db.SdeStargates.AsNoTracking() on a.DestinationStargateId equals b.StargateId
            where a.SolarSystemId == fromId && b.SolarSystemId == toId
            select a.StargateId).AnyAsync(ct);

    /// <summary>
    /// Whether the episode a firing was about is still going on: the character is still online,
    /// in space, in the system they undocked in, on the same undock, and nobody has acknowledged
    /// it. What a repeating sound asks between plays.
    /// </summary>
    public async Task<bool> StillHoldsAsync(
        long alarmId, string scopeKey, string episode,
        IDbContextFactory<AppDbContext> dbFactory, CancellationToken ct)
    {
        if (!long.TryParse(scopeKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out var characterId)) return false;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var s = await db.CharacterStatuses.AsNoTracking().FirstOrDefaultAsync(x => x.CharacterId == characterId, ct);
        if (s is null || !s.Online || s.IsDocked) return false;

        // The episode is one of the two stamps; whichever it is decides what "still going on" means.
        var undock  = s.UndockedAt is { } u && EpisodeKey(u) == episode
                   && s.UndockedSystemId is not null && s.SolarSystemId == s.UndockedSystemId;
        var landing = s.SystemChangedAt is { } c && EpisodeKey(c) == episode && !DockedSinceLanding(s);
        if (!undock && !landing) return false;

        // A stop since the undock ends it here as it does in the evaluation, or a sound set to
        // repeat would carry on after the pilot had answered it by stopping.
        if (undock && !landing)
        {
            var json = await db.Alarms.AsNoTracking().Where(a => a.Id == alarmId)
                .Select(a => a.ConditionJson).FirstOrDefaultAsync(ct);
            using var config = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            if (!ReadBool(config.RootElement, "arrivals") && StopEnds(config.RootElement)
                && (await StoppedSinceUndockAsync(db, [s], ct)).Count > 0)
                return false;
        }

        var snooze = await db.AlarmSnoozes.AsNoTracking()
            .FirstOrDefaultAsync(x => x.AlarmId == alarmId && x.ScopeKey == scopeKey, ct);
        return snooze is null || snooze.Episode != episode || snooze.Until <= AppClock.UtcNow;
    }

    /// <summary>
    /// Whether the character has docked since landing. An undock is only ever stamped on the way
    /// from docked to in space, so one stamped after the change of system can only follow a
    /// dock — and a pilot who docked is awake. The arrival episode ends there, or a pilot who
    /// landed, docked, and undocked three minutes later in the same system was met by the
    /// stages the landing had run up in the meantime, the sound among them, the moment they
    /// left the station.
    ///
    /// <para>⚠️ Two seconds of slack rather than a plain comparison: a poll that finds a
    /// character already in space in a new system stamps the undock and the landing in the same
    /// pass, microseconds apart and in that order, and that is one episode, not a dock.</para>
    /// </summary>
    private static bool DockedSinceLanding(CharacterStatus s)
        => s.SystemChangedAt is { } landed && s.UndockedAt is { } undocked
           && undocked - landed > TimeSpan.FromSeconds(2);

    internal static string EpisodeKey(DateTimeOffset undockedAt)
        => undockedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss");

    internal static int StageOf(AlarmMatch m)
        => m.Detail is { } d && d.TryGetValue("stage", out var s) && s is int stage ? stage : 0;

    // ── Words ──────────────────────────────────────────────────────────────────

    private static int Minutes(IReadOnlyDictionary<string, object?> d)
        => d.TryGetValue("minutes", out var m) && m is int n ? n : 0;

    // English, for the agent's prompt.
    private static string HullWord(IReadOnlyDictionary<string, object?> d)
        => d.TryGetValue("is_pod", out var p) && p is true ? "pod" : Str(d, "hull");

    private static string SpokenHullWord(IReadOnlyDictionary<string, object?> d)
        => d.TryGetValue("is_pod", out var p) && p is true ? AlarmsText.AdriftPod : AlarmWords.HullName(d);

    private static string Norm(string s) => s.Trim().ToLowerInvariant();

    private static string Str(IReadOnlyDictionary<string, object?> d, string key)
        => d.TryGetValue(key, out var v) && v is string s ? s : "";

    // ── Config ─────────────────────────────────────────────────────────────────

    /// <summary>The stages that are switched on, in order, each with its seconds after undock.</summary>
    private static List<(int Stage, int Seconds)> StageSeconds(JsonElement config)
    {
        var list = new List<(int, int)>();
        for (var i = 1; i <= StageCount; i++)
            if (ReadInt(config, $"stage{i}_seconds") is { } seconds && seconds > 0)
                list.Add((i, seconds));
        return list;
    }

    /// <summary>On unless unticked: alarms saved before the option existed have it on.</summary>
    private static bool StopEnds(JsonElement config) =>
        !(config.ValueKind == JsonValueKind.Object && config.TryGetProperty("stop_ends", out var p)
          && p.ValueKind == JsonValueKind.False);

    private static int Snooze(JsonElement config)
        => ReadInt(config, "snooze_minutes") is { } m && m > 0 ? m : DefaultSnooze;

    private static List<string> ReadList(JsonElement config, string name)
    {
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty(name, out var p)) return [];
        IEnumerable<string> list = p.ValueKind switch
        {
            JsonValueKind.Array  => p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? ""),
            JsonValueKind.String => (p.GetString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries),
            _                    => [],
        };
        return list.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
    }

    private static bool ReadBool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p)
        && p.ValueKind == JsonValueKind.True;

    private static int? ReadInt(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p)) return null;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v)) return v;
        if (p.ValueKind == JsonValueKind.String
            && int.TryParse(p.GetString()?.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
            return s;
        return null;
    }
}
