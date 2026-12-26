using System.Text.Json;
using EveConsole.Agent;
using EveConsole.Models;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Every tool the agent offers, called by the model in a turn of its own: the result read back from
/// the request that carried it to the model, and the effect looked for in the app. Each tool is
/// also given what it must refuse.
/// </summary>
sealed partial class Scenarios
{
    private async Task ToolsAsync()
    {
        await QueryToolsAsync();
        await PilotStatusAsync();
        await EsiCallAsync();
        await DestinationAsync();
        await AlarmToolAsync();
        await ScreenToolsAsync();
        await OutputToolsAsync();
        await GuidanceAsync();
        await CaptureAsync();
        await ToolTelemetryAsync();
    }

    // ── The database ─────────────────────────────────────────────────────────

    private async Task QueryToolsAsync()
    {
        var rows = await ToolAsync("query_database", new { sql = """SELECT "Name" FROM "SdeSolarSystems" ORDER BY "Name" """ });
        Check.Equal("""[{"Name":"Sys-Alpha"},{"Name":"Sys-Bravo"}]""", rows, "query_database: the systems");
        Check.That(_marked, "query_database: its answer is not marked as holding other people's words");

        rows = await ToolAsync("query_database", new { sql = """SELECT c."Name", w."Balance" FROM "Characters" c JOIN "EsiWalletBalances" w ON w."OwnerId" = c."Id" WHERE c."Id" = 90900001""" });
        Check.Has(rows, "\"Name\":\"Pilot Alpha\"", "query_database: a join over polled data");
        Check.Has(rows, world.Alpha.WalletBalance.ToString(System.Globalization.CultureInfo.InvariantCulture).Split('.')[0], "query_database: Pilot Alpha's balance");

        rows = await ToolAsync("query_database", new { sql = """WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM n WHERE x < 250) SELECT x FROM n""" });
        Check.Has(rows, "\"truncated\":true", "query_database: 250 rows are cut at 200");

        rows = await ToolAsync("query_database", new { sql = """SELECT "Name" FROM "Characters" WHERE 1 = 0""" });
        Check.Equal("[]", rows, "query_database: no rows");

        rows = await ToolAsync("query_database", new { sql = """DELETE FROM "Characters" """ });
        Check.Has(rows, "Only SELECT", "query_database: a DELETE");
        rows = await ToolAsync("query_database", new { sql = """SELECT * FROM "Charactrs" """ });
        Check.Has(rows, "no such table: Charactrs", "query_database: a table that does not exist");
        Check.Has(rows, "Characters", "query_database: the nearest real table offered");
        rows = await ToolAsync("query_database", new { sql = """SELECT * FROM "AppPreferences" """ });
        Check.Has(rows, "no such table", "query_database: the preferences, kept from the model");
        rows = await ToolAsync("query_database", new { sql = """SELECT "NoSuchColumn" + 1 FROM "Characters" WHERE "NoSuchColumn" > 1""" });
        Check.Has(rows, "\"error\"", "query_database: SQL the database rejects");
        rows = await ToolAsync("query_database", new { sql = "  " });
        Check.Has(rows, "empty", "query_database: no SQL");
        rows = await ToolAsync("query_database", new { });
        Check.Has(rows, "Missing required parameter 'sql'", "query_database: no sql parameter");
        await using (var db = await Ui.Db.CreateDbContextAsync())
            Check.Equal(3, await db.Characters.CountAsync(), "the characters after a DELETE the tool refused");

        // describe_tables
        var described = await ToolAsync("describe_tables", new { tables = new[] { "Characters", "CharacterStatuses" } });
        Check.Has(described, "CorporationId", "describe_tables: Characters' columns");
        Check.Has(described, "SolarSystemId", "describe_tables: CharacterStatuses' columns");
        described = await ToolAsync("describe_tables", new { tables = new[] { "Charactr" } });
        Check.Has(described, "Characters", "describe_tables: a misremembered name answered with the nearest");
        described = await ToolAsync("describe_tables", new { tables = Array.Empty<string>() });
        Check.Has(described, "No table names given", "describe_tables: none asked for");
        described = await ToolAsync("describe_tables", new { tables = Enumerable.Range(1, 13).Select(i => $"T{i}").ToArray() });
        Check.Has(described, "Too many tables at once (13)", "describe_tables: thirteen at once");
        described = await ToolAsync("describe_tables", new { tables = "Characters" });
        Check.Has(described, "as an array", "describe_tables: a string where an array goes");

        // show_query: the rows go straight to a tab.
        var tabs = AgentTabs().Count;
        var shown = await ToolAsync("show_query", new { title = "Check systems", caption = "Both made-up systems", sql = """SELECT "Name" AS "System", "Security" FROM "SdeSolarSystems" ORDER BY "Name" """ });
        Check.Has(shown, "Opened a tab named \"Check systems\" with 2 row(s).", "show_query: the tab opened");
        Check.Has(shown, "First row: Sys-Alpha | 0.9", "show_query: the sample row");
        await Ui.Expect(() => AgentTabs().Count == tabs + 1, "show_query opened no tab");
        if (AgentTabs().LastOrDefault() is { ViewModel: AgentGridViewModel grid })
        {
            Check.Equal("Check systems", grid.Title, "show_query: the tab's title");
            Check.That(grid.Columns.SequenceEqual(["System", "Security"]), $"show_query: the columns are {string.Join(", ", grid.Columns)}");
            Check.That(grid.Rows.Select(r => r[0]).SequenceEqual(["Sys-Alpha", "Sys-Bravo"]), "show_query: the rows");
            Check.Equal("Both made-up systems", grid.Caption, "show_query: the caption");
        }
        shown = await ToolAsync("show_query", new { title = "Nothing", sql = """SELECT "Name" FROM "Characters" WHERE 1 = 0""" });
        Check.Has(shown, "no rows, so no tab was opened", "show_query: an empty result");
        shown = await ToolAsync("show_query", new { title = "Bad", sql = """UPDATE "Characters" SET "Name" = 'x'""" });
        Check.Has(shown, "Only SELECT", "show_query: an UPDATE");
        shown = await ToolAsync("show_query", new { title = "Broken", sql = """SELECT "Nope" + FROM "Characters" """ });
        Check.Has(shown, "Query failed", "show_query: SQL the database rejects");
        shown = await ToolAsync("show_query", new { title = "No SQL" });
        Check.Has(shown, "No sql was supplied", "show_query: no SQL");
        Check.Equal(tabs + 1, AgentTabs().Count, "show_query opened a tab for a result it refused");
    }

    private static List<ToolTab> AgentTabs() =>
        [.. Ui.Vm.AllTabs.Where(t => t.Id.StartsWith(MainWindowViewModel.AgentTabPrefix, StringComparison.Ordinal))];

    // ── Where the pilots are ─────────────────────────────────────────────────

    private async Task PilotStatusAsync()
    {
        var status = await ToolAsync("get_pilot_status", new { });
        Check.Has(status, "1 of 2 characters online", "get_pilot_status: who is online");
        Check.Has(status, "Pilot Alpha: online, in space in Sys-Alpha (Reg-Alpha, sec 0.9)", "get_pilot_status: where Pilot Alpha is");
        Check.Has(status, "Testhull named \"Pilot Alpha's ride\"", "get_pilot_status: what Pilot Alpha flies");
        Check.Has(status, "1 offline (not listed", "get_pilot_status: the offline ones counted");

        status = await ToolAsync("get_pilot_status", new { include_offline = true });
        Check.Has(status, "Pilot Bravo: OFFLINE", "get_pilot_status: Pilot Bravo offline, listed");

        status = await ToolAsync("get_pilot_status", new { character_name = "alpha" });
        Check.Has(status, "Pilot Alpha: online", "get_pilot_status: one pilot by part of the name");
        Check.Lacks(status, "Pilot Bravo", "get_pilot_status: one pilot asked for");

        status = await ToolAsync("get_pilot_status", new { character_name = "Pilot Zulu" });
        Check.Has(status, "No character matching 'Pilot Zulu'", "get_pilot_status: a pilot not set up");
    }

    // ── ESI ──────────────────────────────────────────────────────────────────

    private async Task EsiCallAsync()
    {
        // Routes only this part asks for, so nothing the polling does takes their armed faults.
        // (Affiliation is FakeEsi's own: the trader to a corporation of its own, the pilots to theirs.)
        web.Esi("characters/{}/corporationhistory", FakeAuth.None, null, c => FakeResponse.Json(
            Enumerable.Range(0, c.Id(0) == FakeWorld.ZuluId ? 60 : 2).Select(i => new
            {
                corporation_id = i == 0 ? FakeWorld.OtherCorp : FakeWorld.NpcCorp, record_id = 1000 - i,
                start_date = world.Now.AddDays(-30 * (i + 1)),
            }).ToList(), 3600));
        web.Esi("alliances/{}/corporations", FakeAuth.None, null, _ => FakeResponse.Json(new[] { FakeWorld.CorpId }, 3600));

        // ESI's name search, which the entity viewers fall back on for anyone not seen before.
        web.Esi("characters/{}/search", FakeAuth.Character, null, c =>
        {
            var text = c.Query.GetValueOrDefault("search", "");
            var category = c.Query.GetValueOrDefault("categories", "");
            var ids = FakeWorld.Names.Where(n => n.Category == category && n.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                                     .Select(n => n.Id).ToList();
            return FakeResponse.Json(ids.Count == 0 ? new Dictionary<string, List<long>>() : new() { [category] = ids }, 3600);
        });

        var r = await ToolAsync("esi_call", new { method = "GET", path = $"characters/{FakeWorld.ZuluId}/" });
        Check.Has(r, "Trader Zulu", "esi_call: a stranger's public record");
        Check.Lacks(r, "(fetched", "esi_call: a first call said it was from the cache");
        r = await ToolAsync("esi_call", new { method = "GET", path = $"/latest/characters/{FakeWorld.ZuluId}" });
        Check.Has(r, "(fetched", "esi_call: the same record again, from the cache");

        r = await ToolAsync("esi_call", new { method = "POST", path = "characters/affiliation/", body = $"[{FakeWorld.ZuluId},{FakeWorld.AlphaId}]" });
        Check.Has(r, $"\"corporation_id\":{FakeWorld.OtherCorp}", "esi_call: affiliation of the one who left");
        r = await ToolAsync("esi_call", new { method = "POST", path = "universe/names/", body = $"[{FakeWorld.OtherCorp}]" });
        Check.Has(r, "Elsewhere Holdings", "esi_call: names for ids");

        r = await ToolAsync("esi_call", new { method = "GET", paths = new[] { $"characters/{FakeWorld.ZuluId}/corporationhistory/", $"characters/{FakeWorld.AlphaId}/corporationhistory/", "https://elsewhere.invalid/x" } });
        Check.Has(r, $"\"characters/{FakeWorld.AlphaId}/corporationhistory/\"", "esi_call: a batch keyed by path");
        Check.Has(r, "omitted_older_entries", "esi_call: a long history in a batch keeps its newest entries");
        Check.Has(r, "not a relative ESI path", "esi_call: a bad path in a batch");
        r = await ToolAsync("esi_call", new { method = "GET", paths = Enumerable.Range(0, 41).Select(i => $"characters/{i}/").ToArray() });
        Check.Has(r, "At most 40 paths", "esi_call: 41 paths");
        r = await ToolAsync("esi_call", new { method = "POST", paths = new[] { "characters/1/" } });
        Check.Has(r, "`paths` is for GET only", "esi_call: paths with POST");

        // Signed by a pilot, and not.
        r = await ToolAsync("esi_call", new { method = "GET", path = $"characters/{FakeWorld.AlphaId}/wallet/", character = "Pilot Alpha" });
        Check.Has(r, world.Alpha.WalletBalance.ToString(System.Globalization.CultureInfo.InvariantCulture).Split('.')[0], "esi_call: Pilot Alpha's wallet, signed by Pilot Alpha");
        r = await ToolAsync("esi_call", new { method = "GET", path = $"characters/{FakeWorld.AlphaId}/wallet/" });
        Check.Has(r, "ESI returned 401", "esi_call: a wallet with no token");
        r = await ToolAsync("esi_call", new { method = "GET", path = $"characters/{FakeWorld.AlphaId}/wallet/", character = "Pilot Nobody" });
        Check.Has(r, "No character named 'Pilot Nobody'", "esi_call: a pilot not set up");
        Check.Has(r, "Pilot Alpha", "esi_call: the pilots that are set up");

        // Refused before anything is sent.
        r = await ToolAsync("esi_call", new { method = "POST", path = "characters/90900001/mail/", body = "[1]" });
        Check.Has(r, "POST is only allowed for", "esi_call: a POST that would change something");
        r = await ToolAsync("esi_call", new { method = "POST", path = "universe/names/" });
        Check.Has(r, "needs a JSON array in body", "esi_call: a POST with no body");
        r = await ToolAsync("esi_call", new { method = "POST", path = "universe/names/", body = "[1," });
        Check.Has(r, "body is not valid JSON", "esi_call: a body that is not JSON");
        r = await ToolAsync("esi_call", new { method = "DELETE", path = "characters/1/" });
        Check.Has(r, "method must be GET or POST", "esi_call: DELETE");
        r = await ToolAsync("esi_call", new { method = "GET", path = "https://elsewhere.invalid/characters/1/" });
        Check.Has(r, "must be relative", "esi_call: an absolute address");
        r = await ToolAsync("esi_call", new { method = "GET" });
        Check.Has(r, "No path was given", "esi_call: no path");

        // A 429 short enough to wait out is waited out; a long one is reported.
        var limited = web.Arm("characters/{}/corporationhistory", null, () =>
        {
            var f = FakeResponse.Error(429, "Too many requests");
            f.Headers["Retry-After"] = "1";
            return f;
        });
        r = await ToolAsync("esi_call", new { method = "GET", path = $"characters/{FakeWorld.BravoId}/corporationhistory/" });
        Check.That(limited.Fired.IsCompleted, "esi_call: the armed 429 was never served");
        Check.Has(r, "start_date", "esi_call: the call after a short 429 waited out");
        web.Arm("alliances/{}/corporations", null, () =>
        {
            var f = FakeResponse.Error(429, "Too many requests");
            f.Headers["Retry-After"] = "120";
            return f;
        });
        r = await ToolAsync("esi_call", new { method = "GET", path = $"alliances/{FakeWorld.AllianceId}/corporations/" });
        Check.Has(r, "ESI returned 429", "esi_call: a long 429");
        Check.Has(r, "do not retry it for 120 seconds", "esi_call: how long to leave a long 429");
    }

    // ── The in-game autopilot ────────────────────────────────────────────────

    private async Task DestinationAsync()
    {
        int Waypoints() => web.Seen.Count(s => s.Route == "ui/autopilot/waypoint");
        var before = Waypoints();

        var r = await ToolAsync("set_destination", new { system = "sys-bravo" });
        Check.Has(r, "Pilot Alpha: destination set to Sys-Bravo (currently in Sys-Alpha).", "set_destination: the only pilot online");
        var sent = web.Seen.LastOrDefault(s => s.Route == "ui/autopilot/waypoint");
        if (Check.That(sent is not null && Waypoints() == before + 1, "set_destination: nothing was sent to ESI"))
        {
            Check.Has(sent!.PathAndQuery, $"destination_id={FakeWorld.SysBravo}", "set_destination: the system sent");
            Check.Has(sent.PathAndQuery, "clear_other_waypoints=true", "set_destination: the route replaced");
            Check.Equal(FakeWorld.AlphaId, sent.TokenCharacter ?? 0, "set_destination: signed by Pilot Alpha");
            Check.Equal(204, sent.Status, "set_destination: what ESI answered");
        }

        r = await ToolAsync("set_destination", new { system = "Sys-Alpha", character = "Pilot Bravo", add_to_route = true });
        Check.Has(r, "Pilot Bravo: destination added to Sys-Alpha", "set_destination: a waypoint added for a pilot by name");
        sent = web.Seen.LastOrDefault(s => s.Route == "ui/autopilot/waypoint");
        Check.Has(sent?.PathAndQuery, "clear_other_waypoints=false", "set_destination: a waypoint added, not the route replaced");
        Check.Equal(FakeWorld.BravoId, sent?.TokenCharacter ?? 0, "set_destination: signed by Pilot Bravo");

        r = await ToolAsync("set_destination", new { system = "Sys-Alpha", all_online = true });
        Check.Has(r, "Pilot Alpha: destination set to Sys-Alpha", "set_destination: everyone online");
        Check.Has(r, "they are already there", "set_destination: a pilot already there");

        r = await ToolAsync("set_destination", new { system = "Sys" });
        Check.Has(r, "matches several systems: Sys-Alpha, Sys-Bravo", "set_destination: a name that fits two");
        r = await ToolAsync("set_destination", new { system = "Nowhere-0" });
        Check.Has(r, "No solar system called 'Nowhere-0'", "set_destination: a system that does not exist");
        r = await ToolAsync("set_destination", new { system = "Sys-Alpha", character = "Pilot Nobody" });
        Check.Has(r, "No character named 'Pilot Nobody'", "set_destination: a pilot not set up");
        r = await ToolAsync("set_destination", new { system = "Sys-Alpha", character = "Pilot Charlie" });
        Check.Has(r, "Pilot Charlie: ", "set_destination: a pilot whose sign-in was revoked");
        Check.Lacks(r, "destination set", "set_destination: a pilot whose sign-in was revoked");
        r = await ToolAsync("set_destination", new { system = "" });
        Check.Has(r, "No system was given", "set_destination: no system");
        Check.Equal(before + 3, Waypoints(), "waypoints sent to ESI");
    }

    // ── Alarms ───────────────────────────────────────────────────────────────

    private async Task AlarmToolAsync()
    {
        var r = await ToolAsync("manage_alarms", new { action = "list" });
        Check.Has(r, "No alarms are set up", "manage_alarms: none yet");

        r = await ToolAsync("manage_alarms", new
        {
            action = "create", name = "Check: a pilot logs in", condition_type = "sql", poll_seconds = 5, repeat = "one_shot",
            cooldown_seconds = 30, active_from = "18:00", active_thru = "02:00",
            condition = new { sql = """SELECT "Id", "Name" FROM "Characters" """, key_column = "Id" },
            actions = new object[] { new { kind = "agent_notify", instruction = "say who" }, new { kind = "alert", title = "{alarm}", body = "{summary}" } },
        });
        Check.Has(r, "\"created\":true", "manage_alarms: an alarm created");
        var id = 0L;
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var alarm = await db.Alarms.AsNoTracking().FirstOrDefaultAsync(a => a.Name == "Check: a pilot logs in");
            if (Check.That(alarm is not null, "manage_alarms: the alarm is not in the database"))
            {
                id = alarm!.Id;
                Check.Equal("agent", alarm.CreatedBy, "manage_alarms: who made it");
                Check.Equal(10, alarm.PollSeconds, "manage_alarms: a poll under ten seconds is raised to ten");
                Check.Equal(AlarmRepeat.OneShot, alarm.Repeat, "manage_alarms: one shot");
                Check.Equal("18:00", alarm.ActiveFrom, "manage_alarms: active from");
                Check.Equal(2, await db.AlarmActions.CountAsync(a => a.AlarmId == id), "manage_alarms: its actions");
            }
        }

        r = await ToolAsync("manage_alarms", new { action = "list" });
        Check.Has(r, "Check: a pilot logs in", "manage_alarms: the new alarm listed");
        Check.Has(r, "\"agentnotify\"", "manage_alarms: its actions listed");

        r = await ToolAsync("manage_alarms", new { action = "create", name = "x", condition_type = "no_such_condition", actions = new[] { new { kind = "tts" } } });
        Check.Has(r, "Unknown condition_type 'no_such_condition'", "manage_alarms: a condition that does not exist");
        r = await ToolAsync("manage_alarms", new { action = "create", name = "x", condition_type = "sql", condition = new { sql = "SELECT 1 AS Id", key_column = "Id" } });
        Check.Has(r, "At least one entry in 'actions'", "manage_alarms: no actions");
        r = await ToolAsync("manage_alarms", new { action = "create", name = "x", condition_type = "sql", condition = new { sql = "SELECT 1 AS Id", key_column = "Id" }, actions = new[] { new { kind = "fireworks" } } });
        Check.Has(r, "Unknown action kind 'fireworks'", "manage_alarms: an action that does not exist");
        r = await ToolAsync("manage_alarms", new { action = "create", condition_type = "sql" });
        Check.Has(r, "A 'name' is required", "manage_alarms: no name");
        r = await ToolAsync("manage_alarms", new { action = "create", name = "x" });
        Check.Has(r, "A 'condition_type' is required", "manage_alarms: no condition");
        r = await ToolAsync("manage_alarms", new { action = "snooze" });
        Check.Has(r, "Unknown action 'snooze'", "manage_alarms: an action it does not have");
        r = await ToolAsync("manage_alarms", new { action = "delete" });
        Check.Has(r, "An 'id' is required", "manage_alarms: delete with no id");
        r = await ToolAsync("manage_alarms", new { action = "delete", id = 999_999 });
        Check.Has(r, "No alarm with id 999999", "manage_alarms: delete one that is not there");

        r = await ToolAsync("manage_alarms", new { action = "delete", id });
        Check.Has(r, "\"deleted\":true", "manage_alarms: delete");
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            Check.That(!await db.Alarms.AnyAsync(a => a.Id == id), "manage_alarms: the deleted alarm is still there");
            Check.That(!await db.AlarmActions.AnyAsync(a => a.AlarmId == id), "manage_alarms: the deleted alarm's actions are still there");
        }
    }

    // ── The app's screens ────────────────────────────────────────────────────

    private async Task ScreenToolsAsync()
    {
        var r = await ToolAsync("open_window", new { window = "assets" });
        Check.That(!_marked, "open_window: the app's own answer is marked as other people's");
        Check.Equal("Opened the assets window.", r, "open_window: its answer");
        await Ui.Expect(() => Ui.Tab("assets") is not null, "open_window: the Assets tool did not open");
        r = await ToolAsync("open_window", new { window = "" });
        Check.Equal("No window name provided.", r, "open_window: no name");

        // A tool that throws on what it is given: the model is told, the turn goes on.
        r = await ToolAsync("open_window", new { window = 5 });
        Check.Has(r, "Tool error:", "open_window: a number for a name");

        r = await ToolAsync("navigate_to_item", new { item_name = "testhull" });
        Check.Equal("Opening Item Browser for 'Testhull'.", r, "navigate_to_item: one match");
        await Ui.Expect(() => Ui.Tab("items") is not null, "navigate_to_item: the Item Browser did not open");
        r = await ToolAsync("navigate_to_item", new { item_name = "Test Skill" });
        Check.Has(r, "Other matches:", "navigate_to_item: several matches");
        r = await ToolAsync("navigate_to_item", new { item_name = "Unobtainium" });
        Check.Has(r, "No published item matching 'Unobtainium'", "navigate_to_item: no match");
        r = await ToolAsync("navigate_to_item", new { });
        Check.Equal("No item name provided.", r, "navigate_to_item: no name");

        r = await ToolAsync("navigate_to_entity", new { entity_type = "pilot", name = "Pilot Alpha" });
        Check.Has(r, "Opening the pilot viewer for 'Pilot Alpha'", "navigate_to_entity: a pilot");
        await Ui.Expect(() => Ui.Tab("player_entities") is not null, "navigate_to_entity: the player viewer did not open");
        r = await ToolAsync("navigate_to_entity", new { entity_type = "corporation", name = "Made-Up" });
        Check.Has(r, "Made-Up Industries", "navigate_to_entity: a corporation by part of its name");
        r = await ToolAsync("navigate_to_entity", new { entity_type = "planet", name = "x" });
        Check.Has(r, "Unknown entity_type 'planet'", "navigate_to_entity: a kind it does not open");
        r = await ToolAsync("navigate_to_entity", new { entity_type = "station", name = "Nowhere at all" });
        Check.Has(r, "No station matching", "navigate_to_entity: no match");
        r = await ToolAsync("navigate_to_entity", new { entity_type = "pilot" });
        Check.Equal("No name provided.", r, "navigate_to_entity: no name");

        r = await ToolAsync("open_map", new { place = "Sys-Bravo" });
        Check.Equal("Opening the system view for 'Sys-Bravo'.", r, "open_map: a system");
        await Ui.Expect(() => Ui.Tab("universe") is not null, "open_map: the map did not open");
        r = await ToolAsync("open_map", new { place = "Sys-Alpha", view = "region" });
        Check.Has(r, "Opening the region map containing 'Sys-Alpha'", "open_map: a system's region");
        r = await ToolAsync("open_map", new { place = "Reg-Alpha" });
        Check.Has(r, "Opening the region map for 'Reg-Alpha'", "open_map: a region");
        r = await ToolAsync("open_map", new { place = "Sys" });
        Check.Has(r, "Other matches:", "open_map: several matches");
        r = await ToolAsync("open_map", new { place = "Atlantis" });
        Check.Has(r, "No system or region matching 'Atlantis'", "open_map: no match");
        r = await ToolAsync("open_map", new { });
        Check.Equal("No place provided.", r, "open_map: no place");

        r = await ToolAsync("set_map_overlay", new { overlay = "Sovereignty" });
        Check.Equal("Map overlay set to Sovereignty.", r, "set_map_overlay: an overlay by name");
        Check.Equal("sovereignty", Ui.Vm.MapVm.ShowUniverseTab().Map.SelectedOverlay.Key, "set_map_overlay: the overlay shown");
        r = await ToolAsync("set_map_overlay", new { overlay = "Weather" });
        Check.Has(r, "No overlay matching 'Weather'", "set_map_overlay: an overlay the map does not have");
        r = await ToolAsync("set_map_overlay", new { });
        Check.Equal("No overlay provided.", r, "set_map_overlay: none");

        r = await ToolAsync("select_character", new { character_name = "Pilot Bravo" });
        Check.Equal("Switching Characters tab to 'Pilot Bravo'.", r, "select_character");
        await Ui.Expect(() => Ui.Tab("characters") is not null, "select_character: the Characters tool did not open");
        r = await ToolAsync("select_character", new { });
        Check.Equal("No character name provided.", r, "select_character: no name");

        r = await ToolAsync("set_asset_filter", new { location = "Sys-Alpha", character = "Pilot Alpha", item_name = "Testhull" });
        Check.Has(r, "location contains 'Sys-Alpha', owner contains 'Pilot Alpha', item contains 'Testhull'", "set_asset_filter");
        r = await ToolAsync("set_asset_filter", new { });
        Check.Equal("Asset filter cleared.", r, "set_asset_filter: cleared");

        r = await ToolAsync("set_industry_filter", new { activity = "Manufacturing", status = "active", search = "Test", owner = "Pilot Alpha" });
        Check.Has(r, "activity 'Manufacturing', status 'active', search 'Test', owner 'Pilot Alpha'", "set_industry_filter");
        await Ui.Expect(() => Ui.Tab("industry") is not null, "set_industry_filter: the Industry tool did not open");
        r = await ToolAsync("set_industry_filter", new { });
        Check.Equal("Industry filters cleared.", r, "set_industry_filter: cleared");

        r = await ToolAsync("configure_item_browser", new { tab = "Market" });
        Check.That(r.Length > 0, "configure_item_browser: no answer");
        r = await ToolAsync("configure_item_browser", new { });
        Check.Has(r, "Specify at least one of", "configure_item_browser: nothing asked for");

        r = await ToolAsync("refresh_data", new { });
        Check.Has(r, "Data refresh triggered", "refresh_data");

        // A tool the app does not have, and arguments cut off mid-way.
        var id = Claude.NextId();
        llm.Script(FakeLlm.AnthropicHost, Claude.Tool(id, "launch_doomsday", "{}"), Claude.Text("It does not exist."));
        var from = llm.Count;
        await SendAsync("Fire the doomsday device.");
        var unknown = llm.Since(from).SelectMany(q => q.ToolResults).FirstOrDefault(t => t.Id == id);
        Check.Equal("Tool 'launch_doomsday' is not available.", unknown.Text, "a tool that does not exist");

        r = await ToolAsync("open_window", """{"window":"ass""");
        Check.Equal("No window name provided.", r, "open_window: arguments cut off");
    }

    // ── Long answers in tabs ─────────────────────────────────────────────────

    private async Task OutputToolsAsync()
    {
        var tabs = AgentTabs().Count;
        var r = await ToolAsync("show_table", new
        {
            title = "Check table", caption = "Made up for the check",
            columns = new[] { "Pilot", "Ships", "Docked" },
            rows = new object[] { new object?[] { "Pilot Alpha", 2, false }, new object?[] { "Pilot Bravo", 1, null }, "Pilot Charlie" },
        });
        Check.Has(r, "Opened a tab named \"Check table\" with 3 row(s).", "show_table: the tab opened");
        Check.Has(r, "Do not list the rows", "show_table: told not to repeat the rows");
        await Ui.Expect(() => AgentTabs().Count == tabs + 1, "show_table opened no tab");
        if (AgentTabs().LastOrDefault() is { ViewModel: AgentGridViewModel grid })
        {
            Check.Equal("Pilot Alpha|2|False", string.Join("|", grid.Rows[0].Cells), "show_table: a row of mixed values");
            Check.Equal("Pilot Bravo|1|", string.Join("|", grid.Rows[1].Cells), "show_table: a null cell");
            Check.Equal("Pilot Charlie", grid.Rows[2][0], "show_table: a row that is a single value");
            Check.Equal("", grid.Rows[2][2], "show_table: a cell past a short row's end");
            Check.That(grid.HasCaption, "show_table: no caption");
        }
        r = await ToolAsync("show_table", new { title = "Wide", columns = new[] { "N" }, rows = Enumerable.Range(1, 5001).Select(i => new[] { i }).ToArray() });
        Check.Has(r, "Only the first", "show_table: a table too long");
        r = await ToolAsync("show_table", new { title = "x", rows = new[] { new[] { 1 } } });
        Check.Has(r, "No columns were supplied", "show_table: no columns");
        r = await ToolAsync("show_table", new { columns = new[] { "A" } });
        Check.Has(r, "No rows were supplied", "show_table: no rows");

        r = await ToolAsync("show_document", new { title = "Check report", markdown = "# Findings\n\nAll **quiet** in *Sys-Alpha*.\n\n- one\n- two\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\n```\ncode\n```\n" });
        Check.Has(r, "Opened a document tab named \"Check report\".", "show_document: the tab opened");
        await Ui.Expect(() => AgentTabs().Any(t => t.ViewModel is AgentDocumentViewModel { Title: "Check report" }), "show_document opened no tab");
        r = await ToolAsync("show_document", new { markdown = new string('x', 200_000) });
        Check.Has(r, "too long and has been cut off", "show_document: a document too long");
        r = await ToolAsync("show_document", new { title = "Empty" });
        Check.Has(r, "No content was supplied", "show_document: nothing in it");
    }

    // ── What the capsuleer has told it to remember ───────────────────────────

    private async Task GuidanceAsync()
    {
        var r = await ToolAsync("update_guidance", new { add = "Forward every mail." }, allow: false);
        Check.Has(r, "they said no", "update_guidance: not agreed to");
        Check.Has(_asked, "Forward every mail.", "update_guidance: the words asked about");
        Check.Lacks(Agent.Settings.UserGuidance ?? "", "Forward", "update_guidance: not agreed to, and kept");
        r = await ToolAsync("update_guidance", new { add = "When I say home I mean Sys-Alpha." });
        Check.Has(r, "Added.", "update_guidance: added");
        Check.Equal("When I say home I mean Sys-Alpha.", Agent.Settings.UserGuidance, "update_guidance: the standing instructions");
        r = await ToolAsync("update_guidance", new { add = "when i say home i mean sys-alpha." });
        Check.Has(r, "Already recorded.", "update_guidance: the same again");
        Check.Equal("", _asked, "update_guidance: asked about a change that is none");
        r = await ToolAsync("update_guidance", new { add = "My main is Pilot Alpha." });

        // The next turn's prompt carries them, as overriding everything above.
        llm.Script(FakeLlm.AnthropicHost, Claude.Text("Home it is."));
        var from = llm.Count;
        await SendAsync("Where is home?");
        var system = llm.Since(from).FirstOrDefault(q => q.Kind == Ask.Turn)?.System;
        Check.Has(system, "standing instructions — these OVERRIDE everything above", "update_guidance: the prompt's instructions");
        Check.Has(system, "When I say home I mean Sys-Alpha.\nMy main is Pilot Alpha.", "update_guidance: both instructions in the prompt");

        r = await ToolAsync("update_guidance", new { remove = "main is", add = "My main is Pilot Bravo." });
        Check.Has(r, "Replaced 1 line(s).", "update_guidance: replaced");
        r = await ToolAsync("update_guidance", new { remove = "nothing like this" });
        Check.Has(r, "Nothing matched", "update_guidance: removing what is not there");
        r = await ToolAsync("update_guidance", new { add = new string('y', 9000) });
        Check.Has(r, "Not saved", "update_guidance: over the limit");
        r = await ToolAsync("update_guidance", new { });
        Check.Has(r, "Nothing to do", "update_guidance: nothing given");
        r = await ToolAsync("update_guidance", new { remove = "home" });
        Check.Has(r, "Removed 1 line(s).", "update_guidance: removed");
        Check.Equal("My main is Pilot Bravo.", Agent.Settings.UserGuidance, "update_guidance: what is left");

        // Shared: written to the preferences every client reads.
        await Ui.UntilAsync(async () =>
        {
            await using var db = await Ui.Db.CreateDbContextAsync();
            return await db.AppPreferences.AnyAsync(p => p.Key == "agent.user_guidance" && p.Value == "My main is Pilot Bravo.");
        }, 10);
        await using var check = await Ui.Db.CreateDbContextAsync();
        Check.That(await check.AppPreferences.AnyAsync(p => p.Key == "agent.user_guidance" && p.Value == "My main is Pilot Bravo."),
                   "update_guidance: the instructions did not reach the shared preferences");
    }

    // ── A picture of a tab ───────────────────────────────────────────────────

    private async Task CaptureAsync()
    {
        var id = Claude.NextId();
        llm.Script(FakeLlm.AnthropicHost, Claude.Tool(id, "capture_tab", """{"tab_name":"current"}"""), Claude.Text("I can see it."));
        var from = llm.Count;
        await SendAsync("What is on my screen?");
        var result = llm.Since(from).SelectMany(q => q.ToolResults).FirstOrDefault(t => t.Id == id);
        Check.That(result.Id is not null, "capture_tab: its result never reached the model");
        Check.That(result.Image, $"capture_tab: no picture went to the model ({result.Text})");

        var r = await ToolAsync("capture_tab", new { tab_name = "no_such_tab" });
        Check.That(r.Length > 0, "capture_tab: a tab that is not open, no answer");
        Check.That(_marked, "capture_tab: its answer is not marked as holding other people's words");
    }

    // ── What the tool calls left in the telemetry ────────────────────────────

    private async Task ToolTelemetryAsync()
    {
        await Ui.Settle(300);
        await using var db = await Ui.Db.CreateDbContextAsync();
        var calls = await db.AgentToolCalls.AsNoTracking().ToListAsync();
        foreach (var tool in new[] { "query_database", "show_query", "describe_tables", "get_pilot_status", "esi_call", "set_destination",
                                     "manage_alarms", "open_window", "navigate_to_item", "navigate_to_entity", "open_map",
                                     "set_map_overlay", "show_table", "show_document", "update_guidance", "capture_tab" })
            Check.That(calls.Any(c => c.ToolName == tool), $"no call of {tool} was recorded");
        Check.That(calls.Any(c => c.ToolName == "open_window" && c.Error.Length > 0), "the tool that threw was not recorded with its error");
        Check.That(calls.Any(c => c.ToolName == "query_database" && c.RowCount == 2), "a query's row count was not recorded");
        var queries = await db.AgentInteractions.AsNoTracking().Where(i => i.QueryCount > 0).CountAsync();
        Check.That(queries > 0, "no turn counted its queries");
    }
}
