using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EveConsole.Alarms;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Online;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Agent.Tools.Actions;

/// <summary>
/// Lets the agent create, list and remove alarms, so "tell me when X happens" becomes a real
/// standing alarm rather than a promise it cannot keep once the conversation moves on.
/// </summary>
public sealed class ManageAlarmsTool : IAgentTool
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AlarmConditionRegistry          _registry;
    private readonly AlarmService                    _service;
    private readonly AlarmPoster                     _poster;
    private readonly AgentConfirmation               _confirmation;
    private readonly EveChatService?                 _eveChat;

    public ManageAlarmsTool(
        IDbContextFactory<AppDbContext> dbFactory,
        AlarmConditionRegistry          registry,
        AlarmService                    service,
        AlarmPoster                     poster,
        AgentConfirmation               confirmation,
        EveChatService?                 eveChat = null)
    {
        _dbFactory = dbFactory;
        _registry  = registry;
        _service   = service;
        _poster    = poster;
        _confirmation = confirmation;
        _eveChat      = eveChat;
    }

    public string Name => "manage_alarms";

    // $$ so the JSON braces in the examples below stay literal; {{ }} is the interpolation.
    public string Description =>
        $$"""
         Create, list or delete standing alarms. An alarm watches for something and then acts on
         its own — it keeps working after this conversation ends, so use it whenever the
         capsuleer asks to be told when something happens, rather than promising to watch.

         ACTIONS
         - list:   every alarm, with its condition and how often it has fired.
         - create: needs name, condition_type, condition (object), actions (array).
         - delete: needs id.

         CONDITION TYPES
         {{DescribeConditions()}}

         ACTIONS AVAILABLE (the "actions" array; each entry has a "kind")
         - {"kind":"tts"} — spoken at once by text-to-speech in the words the check composed,
           with no model involved, and shown in the agent window as the application's line.
           Prefer it for intel, ship_undock, undocked_too_long and game_log_event, whose words
           are already written; add "message" to say something of your own instead (placeholders
           as below).
         - {"kind":"agent_notify"} — the alarm tells YOU it fired and you tell the capsuleer.
           Use it when the capsuleer wants the detail put into words, or a question asked.
           Optionally add "instruction" with anything they want mentioned. Nothing else is
           needed: when it fires you get a message with the details and simply report it.
         - {"kind":"sound","sound":"<key>","volume":100} — plays a sound. Keys include
           chime-soft, chime-glass, bell-crystal, chime-marimba, chime-triad, chime-vibraphone, ping-glass, ping-bright, bell-brass, bell-hand, bell-desk, bell-deep, bell-heavy, gong-low, gong-scifi, alert-double,
           alert-blips, alert-beeps, alarm-urgent, alarm-battle, two-tone-alert, two-tone-soft, klaxon-industrial, buzzer-harsh, siren-sweep, siren-whoop, horn-low.
         - {"kind":"alert","title":"…","body":"…"} — a dismissible alert on the Overview.
         - {"kind":"dialog","title":"…","message":"…"} — a top-most pop-up window.
         - {"kind":"phone"} — a notification on the capsuleer's own phone, if they have linked the
           EVE Console phone app. Optional "title" and "message".
         - {"kind":"send","to":"<name>","priority":3} — to a phone or a chat, for when the capsuleer
           is away: a Slack or Discord webhook or an ntfy topic they named in Settings. "priority"
           (ntfy) is 1 silent to 5 urgent; "hold_minutes" (default 1) gathers what follows into one
           message. Optional "title" and "message".
         - {"kind":"evechat","to":"<server>: #<channel>"} — posted in an EVEChat channel the
           capsuleer may post in. Optional "message".
         For send, evechat, or an "instruction" on agent_notify, the app shows the capsuleer the alarm and
         asks them to agree before it is made. Call create without asking them yourself first.
           In title/body/message you may use {alarm} {summary} {count} {time} {date}.

         STAGED CONDITIONS
         A condition that fires in stages (undocked_too_long) escalates: each stage is a number of
         seconds in its parameters, and every action carries "stage": N — the stage it runs at
         (an action without one runs at every stage). A sound action may add "loop": true to
         repeat until the capsuleer acknowledges — by answering you, or pressing the button on
         the window the sound brings with it. For a wake-up call use poll_seconds 10.

         OTHER FIELDS ON create
         - poll_seconds: how often to check (default 60, minimum 10).
         - repeat: "continuous" (default, stays armed) or "one_shot" (disables itself after
           firing once). Use one_shot for a reminder, continuous for a watch.
         - cooldown_seconds: optional minimum gap between firings.
         - active_from / active_thru: optional "HH:mm" wall-clock hours the alarm is on, on the
           machine running it — "18:00" thru "02:00" wraps midnight. Outside them it is not checked.

         HOW ALARMS AVOID BEING NOISY — read before writing a query
         An alarm announces only things it has not announced before. Every match carries a key,
         and a key already seen is not news. For a `sql` condition that means the query MUST
         return a stable identifying column and you must name it in key_column — a row Id, an
         event Id. If you nominate something that changes every run (a timestamp of now, a
         count) the alarm will fire on every single check. If you are unsure, prefer a query
         whose rows are append-only, like a log table, and key on its Id.

         Do not filter the query to "since the last time I checked" — the alarm handles that.
         Write a query for the current state, bounded by a sensible recent window.

         The database is {{AgentSqlDialect.Name}}; see query_database for how dates and
         identifiers work on it. Getting a date comparison wrong widens the window silently,
         which on an alarm means firing constantly.

         WORKED EXAMPLES
         "Tell me when one of my characters jumps a gate":
           condition_type "sql", poll_seconds 60, condition:
             {"sql":"SELECT Id, OccurredAt, CharacterName, FromSystem, ToSystem
                     FROM "GameLogEvents" WHERE "Kind"='movement.jumped'
                       AND {{AgentSqlDialect.RecentLogRows("\"OccurredAt\"", 1)}}
                     ORDER BY Id DESC LIMIT 20",
              "key_column":"Id"}
           actions: [{"kind":"agent_notify"}]

         "Wake me up if my jump freighter sits undocked":
           condition_type "undocked_too_long", poll_seconds 10, condition:
             {"ships":["Jump Freighter","Freighter"],"stage1_seconds":180,"stage2_seconds":240,
              "stage3_seconds":300,"snooze_minutes":30}
           actions: [{"kind":"agent_notify","stage":1},
                     {"kind":"agent_notify","stage":2},
                     {"kind":"sound","sound":"klaxon-industrial","volume":100,"stage":3,"loop":true}]

         "Tell me when one of my characters logs in":
           condition_type "sql", poll_seconds 60, condition:
             {"sql":"SELECT s.CharacterId || ':' || s.LastLogin AS Id, c.Name AS Character,
                            t.Name AS Ship, s.LastLogin
                     FROM "CharacterStatuses" s
                     JOIN "Characters" c ON c."Id" = s."CharacterId"
                     LEFT JOIN "SdeTypes" t ON t."TypeId" = s."ShipTypeId"
                     WHERE {{AgentSqlDialect.IsTrue("s.\"Online\"")}}",
              "key_column":"Id"}
           actions: [{"kind":"agent_notify"}]
           (CharacterStatuses holds current state only, so the key pairs the character with
            their login time — that changes on each new login and nothing else.)
         """;

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new
            {
                type        = "string",
                @enum       = new[] { "list", "create", "delete" },
                description = "What to do.",
            },
            id             = new { type = "integer", description = "Alarm id, for delete." },
            name           = new { type = "string",  description = "A short name, for create." },
            condition_type = new { type = "string",  description = "Condition type key, for create." },
            condition      = new { type = "object",  description = "Condition parameters, for create." },
            actions        = new
            {
                type        = "array",
                items       = new { type = "object" },
                description = "What happens when it fires. At least one.",
            },
            poll_seconds     = new { type = "integer", description = "Check interval in seconds (default 60, min 10)." },
            repeat           = new { type = "string",  @enum = new[] { "continuous", "one_shot" } },
            cooldown_seconds = new { type = "integer", description = "Minimum gap between firings." },
            active_from      = new { type = "string",  description = "Optional \"HH:mm\": the alarm is on from this local time." },
            active_thru      = new { type = "string",  description = "Optional \"HH:mm\": …through this local time; wraps midnight." },
        },
        required = new[] { "action" },
    };

    private string DescribeConditions()
    {
        // Built from the live registry, so a condition added later describes itself to the
        // agent without anyone remembering to update this text.
        var sb = new StringBuilder();
        foreach (var c in _registry.All)
        {
            sb.Append("         - \"").Append(c.TypeKey).Append("\": ").AppendLine(c.DisplayName);
            sb.Append("             ").AppendLine(c.Description);
            sb.Append("             parameters: ")
              .AppendLine(JsonSerializer.Serialize(c.ParameterSchema));
        }
        return sb.ToString().TrimEnd();
    }

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var action = Str(input, "action")?.ToLowerInvariant() ?? "";

        try
        {
            return action switch
            {
                "list"   => await ListAsync(ct),
                "create" => await CreateAsync(input, ct),
                "delete" => await DeleteAsync(input, ct),
                _        => Error($"Unknown action '{action}'. Use list, create or delete."),
            };
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    private async Task<string> ListAsync(CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var alarms  = await db.Alarms.AsNoTracking().OrderBy(a => a.Id).ToListAsync(ct);
        var actions = await db.AlarmActions.AsNoTracking().ToListAsync(ct);

        if (alarms.Count == 0)
            return """{"alarms":[],"note":"No alarms are set up."}""";

        var list = alarms.Select(a =>
        {
            var condition = _registry.Find(a.ConditionType);
            string describe;
            try
            {
                describe = condition?.Describe(
                    JsonElement.Parse(a.ConditionJson ?? "{}")) ?? a.ConditionType;
            }
            catch { describe = a.ConditionType; }

            return new
            {
                id             = a.Id,
                name           = a.Name,
                enabled        = a.Enabled,
                condition_type = a.ConditionType,
                condition      = describe,
                repeat         = a.Repeat == AlarmRepeat.OneShot ? "one_shot" : "continuous",
                poll_seconds   = a.PollSeconds,
                fire_count     = a.FireCount,
                last_fired     = a.LastFiredAt?.ToUniversalTime().ToString("u"),
                created_by     = a.CreatedBy,
                error          = a.LastError,
                send_error     = AlarmPoster.ErrorText(a.SendError),
                actions        = actions.Where(x => x.AlarmId == a.Id)
                                        .OrderBy(x => x.Ordinal)
                                        .Select(x => x.Kind.ToString().ToLowerInvariant())
                                        .ToArray(),
            };
        });

        return JsonSerializer.Serialize(new { alarms = list });
    }

    private async Task<string> CreateAsync(JsonElement input, CancellationToken ct)
    {
        var name = Str(input, "name");
        if (string.IsNullOrWhiteSpace(name)) return Error("A 'name' is required.");

        var typeKey = Str(input, "condition_type");
        if (string.IsNullOrWhiteSpace(typeKey)) return Error("A 'condition_type' is required.");

        var condition = _registry.Find(typeKey);
        if (condition is null)
            return Error($"Unknown condition_type '{typeKey}'. Available: " +
                         string.Join(", ", _registry.All.Select(c => c.TypeKey)));

        var conditionJson = input.TryGetProperty("condition", out var cfg)
                         && cfg.ValueKind == JsonValueKind.Object
            ? cfg.GetRawText()
            : "{}";

        if (!input.TryGetProperty("actions", out var actionsEl)
            || actionsEl.ValueKind != JsonValueKind.Array
            || actionsEl.GetArrayLength() == 0)
        {
            return Error("At least one entry in 'actions' is required — an alarm that does " +
                         "nothing when it fires is not worth setting.");
        }

        var parsedActions = new List<(AlarmActionKind Kind, string Json)>();
        var goesTo        = new List<AgentRequest.Fact>();
        var instructions  = new List<AgentRequest.Fact>();
        foreach (var a in actionsEl.EnumerateArray())
        {
            var kindText = Str(a, "kind")?.ToLowerInvariant() ?? "";
            var kind = kindText switch
            {
                "agent_notify" or "agent" or "notify" => AlarmActionKind.AgentNotify,
                "tts" or "tts_direct" or "speak"      => AlarmActionKind.TtsDirect,
                "sound"                               => AlarmActionKind.Sound,
                "alert"                               => AlarmActionKind.Alert,
                "dialog"                              => AlarmActionKind.Dialog,
                "phone"                               => AlarmActionKind.Phone,
                "send"                                => AlarmActionKind.Send,
                "evechat"                             => AlarmActionKind.EveChat,
                _                                     => (AlarmActionKind?)null,
            } ?? throw new InvalidOperationException(
                $"Unknown action kind '{kindText}'. Use tts, agent_notify, sound, alert, dialog, phone, send or evechat.");

            // Everything except "kind" is that action's configuration.
            var cfgObj = new JsonObject();
            foreach (var p in a.EnumerateObject())
                if (!p.NameEquals("kind"))
                    cfgObj[p.Name] = JsonNode.Parse(p.Value.GetRawText());

            if (kind == AlarmActionKind.Send)
            {
                var destinations = await _poster.DestinationsAsync(ct);
                var wanted       = Str(a, "to") ?? "";
                if (destinations.FirstOrDefault(d => string.Equals(d.Name, wanted, StringComparison.OrdinalIgnoreCase)
                                                  || string.Equals(d.Label, wanted, StringComparison.OrdinalIgnoreCase)) is not { } to)
                    return Error(destinations.Count == 0
                        ? "There is nowhere to send to yet: the capsuleer adds an ntfy topic, or a Slack or Discord webhook, in Settings."
                        : $"No destination '{wanted}'. Available: {string.Join(", ", destinations.Select(d => d.Label))}");
                cfgObj.Remove("to");
                AlarmPoster.WriteConfig(cfgObj, to);
                goesTo.AddRange(Going(to.Label, cfgObj));
            }

            if (kind == AlarmActionKind.EveChat)
            {
                var channels = _eveChat?.Targets() ?? [];
                var wanted   = Str(a, "to") ?? "";
                if (channels.Where(c => string.Equals(c.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList() is not [var to])
                    return Error(channels.Count == 0
                        ? "There is no EVEChat channel to post in: the capsuleer has to be signed in to a server with one."
                        : $"No EVEChat channel '{wanted}'. Available: {string.Join(", ", channels.Select(c => c.Name))}");
                cfgObj.Remove("to");
                cfgObj["server"]  = to.Address;
                cfgObj["channel"] = to.ChannelId;
                goesTo.AddRange(Going($"EVEChat: {to.Name}", cfgObj));
            }

            if (kind == AlarmActionKind.AgentNotify && Str(a, "instruction") is { } told && !string.IsNullOrWhiteSpace(told))
                instructions.Add(new(AgentText.ConfirmInstruction, told));

            parsedActions.Add((kind, cfgObj.ToJsonString()));
        }

        // Fail before writing anything if the condition cannot read its own configuration —
        // better a clear error now than a silently dead alarm the capsuleer is relying on.
        try
        {
            var probe = JsonElement.Parse(conditionJson);
            _ = condition.Describe(probe);
        }
        catch (Exception ex)
        {
            return Error($"The condition configuration was rejected: {ex.Message}");
        }
        if (condition.NormaliseConfig(conditionJson) is { } normalised) conditionJson = normalised;

        // ⚠️ What the agent reads may be written by somebody who wants it to pass on what it knows, and an alarm that
        // sends by itself, long after, is how that would get out unseen. So would an instruction it is given each time, as
        // the capsuleer's own. Whatever else an alarm does stays on this screen.
        if (goesTo.Count + instructions.Count > 0
            && await _confirmation.RefusalAsync(Request(name.Trim(), condition, conditionJson, goesTo, instructions), ct) is { } refused)
            return Error(refused);

        var repeat = string.Equals(Str(input, "repeat"), "one_shot", StringComparison.OrdinalIgnoreCase)
            ? AlarmRepeat.OneShot
            : AlarmRepeat.Continuous;

        var alarm = new Alarm
        {
            Name            = name.Trim(),
            Enabled         = true,
            ConditionType   = condition.TypeKey,
            ConditionJson   = conditionJson,
            Repeat          = repeat,
            PollSeconds     = Math.Max(10, Int(input, "poll_seconds") ?? 60),
            CooldownSeconds = Math.Max(0, Int(input, "cooldown_seconds") ?? 0),
            ActiveFrom      = Alarm.ParseClock(Str(input, "active_from")) is { } af ? af.ToString(@"hh\:mm") : null,
            ActiveThru      = Alarm.ParseClock(Str(input, "active_thru")) is { } at ? at.ToString(@"hh\:mm") : null,
            CreatedBy       = "agent",
            CreatedAt       = AppClock.Now,
        };

        await using (var db = await _dbFactory.CreateDbContextAsync(ct))
        {
            db.Alarms.Add(alarm);
            await db.SaveChangesAsync(ct);

            var ordinal = 0;
            foreach (var (kind, json) in parsedActions)
                db.AlarmActions.Add(new AlarmAction
                {
                    AlarmId = alarm.Id, Kind = kind, ConfigJson = json, Ordinal = ordinal++,
                });

            await db.SaveChangesAsync(ct);
        }

        // Bank whatever already matches, so a brand-new alarm does not immediately announce
        // history, then let the loop pick it up on its next tick.
        await _service.PrimeAsync(alarm.Id, ct);
        _service.Invalidate(alarm.Id);

        return JsonSerializer.Serialize(new
        {
            created   = true,
            id        = alarm.Id,
            name      = alarm.Name,
            condition = condition.Describe(JsonElement.Parse(conditionJson)),
            note      = "The alarm is armed. It will announce only things it has not announced " +
                        "before, and anything already matching right now was recorded as history " +
                        "rather than fired on.",
        });
    }

    /// <summary>Where it goes and in which words, as written: placeholders are filled in when it fires.</summary>
    private static IEnumerable<AgentRequest.Fact> Going(string where, JsonObject config)
    {
        yield return new(AgentText.ConfirmAlarmSendsTo, where);
        string Words(string key) => config[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        var words = $"{Words("title")}\n{Words("message")}".Trim();
        yield return new(AgentText.ConfirmAlarmText, words.Length > 0 ? words : AgentText.ConfirmAlarmOwnText);
    }

    private AgentRequest Request(string name, IAlarmCondition condition, string conditionJson, List<AgentRequest.Fact> goesTo, List<AgentRequest.Fact> instructions)
    {
        var config = JsonElement.Parse(conditionJson);
        // ⚠️ A query in full: the description cuts it short, and what it reads is what would be sent. Last, though, and
        // where it all goes first: neither a long query nor a long text may push a destination out of sight.
        var watches = condition.TypeKey == "sql" && Str(config, "sql") is { } sql ? sql : condition.Describe(config);
        return new(string.Format(goesTo.Count > 0 ? AgentText.ConfirmAlarmSends : AgentText.ConfirmAlarmInstructed, _confirmation.AgentName),
            [
                new(AgentText.ConfirmAlarmName, name),
                .. goesTo.OrderBy(f => f.Label != AgentText.ConfirmAlarmSendsTo),
                .. instructions,
                new(AgentText.ConfirmAlarmWatches, $"{condition.ScreenName}\n{watches}"),
            ],
            goesTo.Count > 0 ? AgentText.ConfirmAlarmSendsNote : AgentText.ConfirmAlarmNote);
    }

    private async Task<string> DeleteAsync(JsonElement input, CancellationToken ct)
    {
        var id = Int(input, "id");
        if (id is null) return Error("An 'id' is required. Use action 'list' to find it.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var alarm = await db.Alarms.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (alarm is null) return Error($"No alarm with id {id}.");

        foreach (var sql in new[]
                 {
                     """DELETE FROM "AlarmActions"  WHERE "AlarmId" = {0}""",
                     """DELETE FROM "AlarmSeenKeys" WHERE "AlarmId" = {0}""",
                     """DELETE FROM "AlarmEvents"   WHERE "AlarmId" = {0}""",
                     """DELETE FROM "AlarmAlerts"   WHERE "AlarmId" = {0}""",
                     """DELETE FROM "Alarms"        WHERE "Id"      = {0}""",
                 })
            await db.Database.ExecuteSqlRawAsync(sql, [id.Value], ct);

        _service.Invalidate(id.Value);
        return JsonSerializer.Serialize(new { deleted = true, id, name = alarm.Name });
    }

    private static string Error(string message) =>
        JsonSerializer.Serialize(new { error = message });

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p)
        && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p)
        && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : null;
}
