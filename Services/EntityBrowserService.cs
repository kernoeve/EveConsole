using System.Text.RegularExpressions;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>The seven things the entity tools can show.</summary>
public enum EntityKind { Pilot, PlayerCorp, Alliance, Agent, NpcCorp, Faction, Station }

/// <summary>A dropdown candidate: enough to identify the entity and tell two similar names apart.</summary>
public record EntityMatch(long Id, string Name, string Subtitle)
{
    // AutoCompleteBox writes ToString() into the text box when an item is picked, so this
    // must be the bare name — anything else has to be stripped back off before lookup.
    public override string ToString() => Name;
}

/// <summary>
/// One labelled fact in the header. A fact may link to another entity — a corporation,
/// an alliance, a pilot — or out to a web page, and the header renders it as a link when
/// it does.
/// </summary>
public record EntityFact(string Label, string Value,
                         EntityKind? LinkKind = null, long LinkId = 0, string? Url = null,
                         int SystemId = 0, int RegionId = 0)
{
    public bool IsEntityLink => LinkKind is not null && LinkId > 0;
    public bool IsUrlLink    => !string.IsNullOrWhiteSpace(Url);

    // A place is not an entity — it has no viewer of its own — so these route to the map
    // rather than through LinkKind.
    public bool IsSystemLink => SystemId > 0;
    public bool IsRegionLink => RegionId > 0;

    public bool IsPlain => !IsEntityLink && !IsUrlLink && !IsSystemLink && !IsRegionLink;
}

/// <summary>Everything the About pane shows for one entity.</summary>
public record EntityDetail(
    long Id, string Name, string Subtitle, string Description,
    IReadOnlyList<EntityFact> Facts, string? ImageUrl);

public record EntityKillRow(long KillMailId, string When, string System, string Ship,
                            string Counterparty, string Role);

public record EntityMemberRow(long Id, string Name, string Subtitle = "",
                              int Level = 0, string Division = "", string Station = "",
                              long StationId = 0);
/// <summary>One stretch of a corporation or alliance history. <c>Start</c>/<c>End</c> are the instants
/// behind From/Until (End null for the present), for the summary of what a pilot did there.</summary>
public record EntityHistoryRow(string Alliance, string From, string Until, string Duration, bool Closed,
                               long LinkId = 0, DateTimeOffset Start = default, DateTimeOffset? End = null);
public record EntityStationRow(string Name, string System, string Region, double Security, int Agents,
                               long StationId = 0)
{
    public string SecurityText  => SecurityColors.Text(Security);
    public string SecurityColor => SecurityColors.Hex(Security);
    public string SecurityTip   => SecurityColors.Tip(Security);
}

/// <summary>
/// One item an NPC corporation trades, across every one of its stations in the market data
/// pulled so far. Collapsed to the item rather than listed order by order: the same blueprint
/// is sold from dozens of stations at near-identical prices, so the per-order list was mostly
/// repetition. The price spread is what actually varies, and the Item Browser has the detail.
/// </summary>
public record NpcOrderItemRow(bool IsBuyOrder, int TypeId, string Item,
                              double LowPrice, double HighPrice)
{
    public string LowText  => LowPrice.ToString("N2");
    public string HighText => HighPrice.ToString("N2");
}
public record LpOfferRow(string Item, int TypeId, int Quantity, int LpCost, long IskCost, string Required)
{
    // ⚠️ Numbers, not the formatted strings this used to hand over. A grid sorts on what it is
    // bound to, so "1,200,000" sorted before "800" and the LP and ISK columns ordered offers by
    // the shape of their digits rather than their size. Formatting is for display only now, with
    // the columns sorting through SortMemberPath.
    public string LpText  => LpCost.ToString("N0");
    public string IskText => IskCost > 0 ? IskCost.ToString("N0") : "—";
}
/// <param name="Contested">The system's state as the screen words it.</param>
/// <param name="Role">Whether the faction owns the system or occupies it, as the screen words it.</param>
/// <param name="State">ESI's word for the state — "contested", "captured"… ⚠️ Compare this,
/// never Contested.</param>
public record FactionWarfareRow(string System, string Region, string Contested, int Points, int Threshold,
                                string Role, string Owner, string Occupier,
                                long OwnerFactionId = 0, long OccupierFactionId = 0, string State = "")
{
    /// <summary>Progress toward a flip. The raw pair means little without the ratio.</summary>
    public string ContestedPercent => Threshold > 0 ? $"{(double)Points / Threshold * 100:0.#}%" : "";

    /// <summary>The ratio itself, so the column sorts by what it shows. Ordered by raw points a
    /// system at 300/400 sits below one at 500/5000, which is the opposite of contested.</summary>
    public double ContestedFraction => Threshold > 0 ? (double)Points / Threshold : 0;

    public string PointsText       => Points.ToString("N0");
    public string ThresholdText    => Threshold.ToString("N0");

    /// <summary>A system held by someone other than its owner has been taken and not reset.
    /// ⚠️ Decided on the ids: the two names are in the interface language, which is for reading.</summary>
    public bool   IsOccupied    => Occupier.Length > 0 && Owner.Length > 0 && OccupierFactionId != OwnerFactionId;
    public string OccupierColor => IsOccupied ? "#c85a5a" : "#7a8896";
}

public record IntelSightingRow(string When, string System, string Channel, string Ship, string Reporter);

/// <summary>
/// Backs the Player Entities and NPC Entities tools: a name search that feeds a dropdown,
/// then per-entity detail once something is picked.
///
/// Player entities come from UniverseNames — the cache the app fills whenever it resolves
/// an id met in a killmail, contract or chat log — which is 57,000 characters and 10,700
/// corporations. Nothing is ever listed wholesale; the search is the entry point.
///
/// Raw SQL rather than LINQ: the detail rows draw counts from several tables at once, which
/// EF turns into either a cartesian join or a query per row.
///
/// <para>The detail rows are the tools' and nobody else's, so the SDE names in them — NPC
/// corporations, factions, agents and their divisions, items, places — are in the interface
/// language (see SdeNames), and the lists are ordered by what they show. The searches are
/// shared: <see cref="SearchWithEsiAsync(EntityKind, string, CancellationToken)"/> stays English
/// for the agent and the order tracker, and <see cref="SearchShownAsync"/> is the tools' own.</para>
/// </summary>
public partial class EntityBrowserService(IDbContextFactory<AppDbContext> dbFactory, EsiClient? esi = null)
{
    /// <summary>Dropdown candidates. Deliberately small — this is a picker, not a report.</summary>
    public const int MaxMatches = 300;

    /// <summary>Rows on the Kills / Losses and Intel panes.</summary>
    public const int MaxDetailRows = 200;

    private const int MinSearch = 2;

    // ── Search ───────────────────────────────────────────────────────────────

    /// <summary>Dropdown candidates by their English names, which is what the agent and the
    /// order tracker match on and report. The tools' own box uses <see cref="SearchShownAsync"/>.</summary>
    public Task<List<EntityMatch>> SearchAsync(EntityKind kind, string text, CancellationToken ct = default) =>
        SearchLocalAsync(kind, text, shown: false, ct);

    /// <summary>
    /// The local search. <paramref name="shown"/> is the tools' own box: it also finds what was
    /// typed in the interface language, and words the NPC names the way the dropdown shows them.
    /// Without it every name and subtitle is exactly what the SDE and the name cache hold.
    /// </summary>
    private async Task<List<EntityMatch>> SearchLocalAsync(EntityKind kind, string text, bool shown,
                                                           CancellationToken ct)
    {
        var q = (text ?? "").Trim();
        if (q.Length < MinSearch) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var also = shown ? ShownMatches(kind, q) : "";

        // The subtitle's parts come back separately — SubId and SubName for the division, the
        // faction or the owner, PlaceId and Place for an agent's station — so that the dropdown
        // can word them.
        var sql = kind switch
        {
            EntityKind.Pilot or EntityKind.PlayerCorp or EntityKind.Alliance => $"""
                SELECT "EntityId" AS "Id", "Name",
                       0 AS "Level", 0 AS "SubId", '' AS "SubName", 0 AS "PlaceId", '' AS "Place"
                FROM "UniverseNames"
                WHERE "Category" = @cat AND (LOWER("Name") LIKE LOWER(@q){also})
                ORDER BY CASE WHEN LOWER("Name") LIKE LOWER(@prefix) THEN 0 ELSE 1 END, LENGTH("Name"), "Name"
                LIMIT @lim
                """,

            // Agents are searched by their own name, their corporation or their station:
            // "who is in this station" is as common a question as "where is this agent".
            EntityKind.Agent => $"""
                SELECT a."AgentId" AS "Id", a."Name", a."Level",
                       COALESCE(d."DivisionId", 0) AS "SubId", COALESCE(d."Name",'') AS "SubName",
                       COALESCE(s."StationId", 0) AS "PlaceId", COALESCE(s."Name",'') AS "Place"
                FROM "SdeAgents" a
                LEFT JOIN "SdeCorpDivisions"   d ON d."DivisionId"    = a."DivisionId"
                LEFT JOIN "SdeNpcCorporations" n ON n."CorporationId" = a."CorporationId"
                LEFT JOIN "SdeStations"        s ON s."StationId"     = a."LocationId"
                WHERE LOWER(a."Name") LIKE LOWER(@q) OR LOWER(COALESCE(n."Name",'')) LIKE LOWER(@q) OR LOWER(COALESCE(s."Name",'')) LIKE LOWER(@q){also}
                ORDER BY CASE WHEN LOWER(a."Name") LIKE LOWER(@prefix) THEN 0 ELSE 1 END, a."Level" DESC, a."Name"
                LIMIT @lim
                """,

            EntityKind.NpcCorp => $"""
                SELECT n."CorporationId" AS "Id", n."Name", 0 AS "Level",
                       COALESCE(f."FactionId", 0) AS "SubId", COALESCE(f."Name",'') AS "SubName",
                       0 AS "PlaceId", '' AS "Place"
                FROM "SdeNpcCorporations" n
                LEFT JOIN "SdeFactions" f ON f."FactionId" = n."FactionId"
                WHERE LOWER(n."Name") LIKE LOWER(@q) OR LOWER(COALESCE(f."Name",'')) LIKE LOWER(@q){also}
                ORDER BY CASE WHEN LOWER(n."Name") LIKE LOWER(@prefix) THEN 0 ELSE 1 END, n."Name"
                LIMIT @lim
                """,

            // Station names embed their system ("Jita IV - Moon 4 - ..."), so a name search
            // already finds "everything in Jita". The region is matched too, for the times you
            // know the neighbourhood but not the name.
            EntityKind.Station => $"""
                SELECT s."StationId" AS "Id", s."Name", 0 AS "Level",
                       COALESCE(n."CorporationId", 0) AS "SubId", COALESCE(n."Name",'') AS "SubName",
                       0 AS "PlaceId", '' AS "Place"
                FROM "SdeStations" s
                LEFT JOIN "SdeNpcCorporations" n ON n."CorporationId" = s."CorporationId"
                LEFT JOIN "SdeRegions"         r ON r."RegionId"      = s."RegionId"
                WHERE LOWER(s."Name") LIKE LOWER(@q) OR LOWER(COALESCE(r."Name",'')) LIKE LOWER(@q){also}
                ORDER BY CASE WHEN LOWER(s."Name") LIKE LOWER(@prefix) THEN 0 ELSE 1 END, s."Name"
                LIMIT @lim
                """,

            _ => $"""
                SELECT "FactionId" AS "Id", "Name", 0 AS "Level", 0 AS "SubId", '' AS "SubName",
                       0 AS "PlaceId", '' AS "Place"
                FROM "SdeFactions"
                WHERE LOWER("Name") LIKE LOWER(@q){also}
                ORDER BY CASE WHEN LOWER("Name") LIKE LOWER(@prefix) THEN 0 ELSE 1 END, "Name"
                LIMIT @lim
                """,
        };

        var raw = await db.Database.SqlQueryRaw<MatchRaw>(sql,
            AppDb.Param("@cat",    CategoryOf(kind)),
            AppDb.Param("@q",      $"%{q}%"),
            AppDb.Param("@prefix", $"{q}%"),
            AppDb.Param("@lim",    MaxMatches)).ToListAsync(ct);

        var matches = raw.Select(r => (Raw: r, Match: new EntityMatch(
            r.Id, shown ? ShownName(kind, r.Id, r.Name) : r.Name, Subtitle(kind, r, shown)))).ToList();

        // The tools' own dropdown lists NPC names as it shows them, so it is ordered by them: what
        // starts with the typed text first, in either language, then agents by level, then by
        // name. A player list keeps the query's order, which puts the shortest names first.
        if (shown && kind is not (EntityKind.Pilot or EntityKind.PlayerCorp or EntityKind.Alliance))
            matches = [.. matches
                .OrderBy(m => m.Match.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                           || m.Raw.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenByDescending(m => m.Raw.Level)
                .ThenBy(m => m.Match.Name, StringComparer.CurrentCulture)];

        return [.. matches.Select(m => m.Match)];
    }

    /// <summary>A search hit as the query returns it, before it is worded for the dropdown.</summary>
    private sealed record MatchRaw(long Id, string Name, int Level, long SubId, string SubName,
                                   long PlaceId, string Place);

    /// <summary>The dropdown's second column. In English — <paramref name="shown"/> false — it is
    /// exactly what the queries used to build themselves.</summary>
    private static string Subtitle(EntityKind kind, MatchRaw r, bool shown) => kind switch
    {
        EntityKind.Agent   => shown
            ? $"L{r.Level} · {SdeNames.Get(SdeNameKind.NpcCorporationDivision, r.SubId, r.SubName)} · {SdeNames.Station(r.PlaceId, r.Place)}"
            : $"L{r.Level} · {r.SubName} · {r.Place}",
        EntityKind.NpcCorp => shown ? SdeNames.Faction(r.SubId, r.SubName) : r.SubName,
        EntityKind.Station => shown ? SdeNames.NpcCorporation(r.SubId, r.SubName) : r.SubName,
        _                  => "",
    };

    /// <summary>
    /// What the search matches in the interface language, as SQL to OR onto its match on the
    /// English: the same things in both — an agent by its name, its corporation's or its
    /// station's, an NPC corporation by its own or its faction's, a station by its own or its
    /// region's. Players, their corporations and alliances have no other name, so only the NPC
    /// ones the name cache holds are added there.
    /// </summary>
    private static string ShownMatches(EntityKind kind, string q) => kind switch
    {
        EntityKind.Pilot      => OrIdIn("\"EntityId\"",         SdeNameKind.Agent,          q),
        EntityKind.PlayerCorp => OrIdIn("\"EntityId\"",         SdeNameKind.NpcCorporation, q),
        EntityKind.Agent      => OrIdIn("a.\"AgentId\"",        SdeNameKind.Agent,          q)
                               + OrIdIn("a.\"CorporationId\"",  SdeNameKind.NpcCorporation, q)
                               + OrIdIn("a.\"LocationId\"",     SdeNameKind.Station,        q),
        EntityKind.NpcCorp    => OrIdIn("n.\"CorporationId\"",  SdeNameKind.NpcCorporation, q)
                               + OrIdIn("n.\"FactionId\"",      SdeNameKind.Faction,        q),
        EntityKind.Station    => OrIdIn("s.\"StationId\"",      SdeNameKind.Station,        q)
                               + OrIdIn("s.\"RegionId\"",       SdeNameKind.Region,         q),
        EntityKind.Faction    => OrIdIn("\"FactionId\"",        SdeNameKind.Faction,        q),
        _                     => "",
    };

    /// <summary>" OR column IN (…)" for the ids whose name in the interface language contains
    /// <paramref name="q"/>, or nothing — always nothing in English. The ids are the SDE's own
    /// numbers, never the typed text, so they go into the statement as a literal list.</summary>
    private static string OrIdIn(string column, SdeNameKind kind, string q)
    {
        var ids = SdeNames.Find(kind, q);
        return ids.Count == 0 ? "" : $" OR {column} IN ({string.Join(",", ids)})";
    }

    /// <summary>
    /// What an entity is called on a screen: an NPC's name in the interface language where the SDE
    /// has one, and an NPC station's as the import built it. Players, their corporations and
    /// alliances have no other name. Safe with any id of the kind — a player's is in no SDE table.
    ///
    /// <para>⚠️ Display only. The searches, the agent and the order tracker go on matching the
    /// English.</para>
    /// </summary>
    public static string ShownName(EntityKind kind, long id, string english) => kind switch
    {
        // A pilot can be an agent the name cache has met — paying a mission reward, say.
        EntityKind.Agent   or EntityKind.Pilot      => SdeNames.Agent(id, english),
        // Every capsuleer starts in an NPC corporation, so the player tab meets plenty of them.
        EntityKind.NpcCorp or EntityKind.PlayerCorp => SdeNames.NpcCorporation(id, english),
        EntityKind.Faction                          => SdeNames.Faction(id, english),
        EntityKind.Station                          => SdeNames.Station(id, english),
        _                                           => english,
    };

    /// <summary>
    /// How many entities the search actually matched, so the UI can say when the dropdown
    /// was truncated. A picker that silently stops at 300 hides the one you wanted.
    /// Counts what the tools' own box finds (<see cref="SearchShownAsync"/>): the English and the
    /// interface language both.
    /// </summary>
    public async Task<int> CountMatchesAsync(EntityKind kind, string text, CancellationToken ct = default)
    {
        var q = (text ?? "").Trim();
        if (q.Length < MinSearch) return 0;

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var also = ShownMatches(kind, q);

        var sql = kind switch
        {
            EntityKind.Pilot or EntityKind.PlayerCorp or EntityKind.Alliance =>
                $"""SELECT CAST(COUNT(*) AS INTEGER) AS "Value" FROM "UniverseNames" WHERE "Category" = @cat AND (LOWER("Name") LIKE LOWER(@q){also})""",
            EntityKind.Agent => $"""
                SELECT CAST(COUNT(*) AS INTEGER) AS "Value" FROM "SdeAgents" a
                LEFT JOIN "SdeNpcCorporations" n ON n."CorporationId" = a."CorporationId"
                LEFT JOIN "SdeStations"        s ON s."StationId"     = a."LocationId"
                WHERE LOWER(a."Name") LIKE LOWER(@q) OR LOWER(COALESCE(n."Name",'')) LIKE LOWER(@q) OR LOWER(COALESCE(s."Name",'')) LIKE LOWER(@q){also}
                """,
            EntityKind.NpcCorp => $"""
                SELECT CAST(COUNT(*) AS INTEGER) AS "Value" FROM "SdeNpcCorporations" n
                LEFT JOIN "SdeFactions" f ON f."FactionId" = n."FactionId"
                WHERE LOWER(n."Name") LIKE LOWER(@q) OR LOWER(COALESCE(f."Name",'')) LIKE LOWER(@q){also}
                """,
            EntityKind.Station => $"""
                SELECT CAST(COUNT(*) AS INTEGER) AS "Value" FROM "SdeStations" s
                LEFT JOIN "SdeRegions" r ON r."RegionId" = s."RegionId"
                WHERE LOWER(s."Name") LIKE LOWER(@q) OR LOWER(COALESCE(r."Name",'')) LIKE LOWER(@q){also}
                """,
            _ => $"""SELECT CAST(COUNT(*) AS INTEGER) AS "Value" FROM "SdeFactions" WHERE LOWER("Name") LIKE LOWER(@q){also}""",
        };

        return (await db.Database.SqlQueryRaw<int>(sql,
            AppDb.Param("@cat", CategoryOf(kind)),
            AppDb.Param("@q",   $"%{q}%")).ToListAsync(ct)).FirstOrDefault();
    }

    /// <summary>
    /// Falls back to ESI when the local cache does not know the name. UniverseNames only
    /// holds entities the app has already met — a pilot who has never appeared in one of
    /// your killmails, contracts or chat logs simply is not there — so a name search that
    /// only reads it can never find anyone new.
    ///
    /// ESI's search is authenticated and needs a character token, so this is best-effort:
    /// with no characters signed in, or the scope withheld, the local result stands.
    /// Anything found is written back to the cache, so the next search finds it locally.
    ///
    /// <para>⚠️ English throughout: the agent reports these names and the order tracker keeps the
    /// one picked, and both go by the first match. The tools' own box is
    /// <see cref="SearchShownAsync"/>.</para>
    /// </summary>
    public Task<List<EntityMatch>> SearchWithEsiAsync(EntityKind kind, string text,
                                                      CancellationToken ct = default) =>
        SearchWithEsiAsync(kind, text, shown: false, ct);

    /// <summary>
    /// The entity tools' own search box: <see cref="SearchWithEsiAsync(EntityKind, string, CancellationToken)"/>
    /// as a capsuleer reading the game in their language expects it. It finds what the dropdown
    /// shows and the English both — names get pasted from killboards and chat — and lists the NPC
    /// names in the interface language. For the screen only.
    /// </summary>
    public Task<List<EntityMatch>> SearchShownAsync(EntityKind kind, string text,
                                                    CancellationToken ct = default) =>
        SearchWithEsiAsync(kind, text, shown: true, ct);

    private async Task<List<EntityMatch>> SearchWithEsiAsync(EntityKind kind, string text, bool shown,
                                                             CancellationToken ct)
    {
        var local = await SearchLocalAsync(kind, text, shown, ct);

        var q = (text ?? "").Trim();
        if (esi is null || q.Length < MinSearch) return local;
        if (kind is not (EntityKind.Pilot or EntityKind.PlayerCorp or EntityKind.Alliance)) return local;
        // A full local page is already more than the dropdown shows; going to ESI as well
        // would add latency to a search that is not short of answers.
        if (local.Count >= MaxMatches) return local;

        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);

            var searchAs = await db.Characters.AsNoTracking()
                .Select(c => (long)c.Id).FirstOrDefaultAsync(ct);
            if (searchAs == 0) return local;

            var ids = kind switch
            {
                EntityKind.Pilot      => await esi.SearchCharacterIdsAsync(searchAs, q, ct),
                EntityKind.PlayerCorp => await esi.SearchCorporationIdsAsync(searchAs, q, ct),
                _                     => await esi.SearchAllianceIdsAsync(searchAs, q, ct),
            };

            var known = local.Select(m => m.Id).ToHashSet();
            var fresh = ids.Select(i => (long)i).Where(i => !known.Contains(i)).Take(MaxMatches).ToList();
            if (fresh.Count == 0) return local;

            var names = await esi.GetNamesAsync(fresh, ct);
            if (names.Count == 0) return local;

            var category = CategoryOf(kind);
            var now      = DateTimeOffset.UtcNow;
            foreach (var n in names)
            {
                // INSERT OR IGNORE: another lookup may have cached the same id already,
                // and the name is not worth overwriting a fresher one for.
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "UniverseNames" ("EntityId", "Name", "Category", "PulledAt")
                    VALUES (@id, @name, @cat, @at) ON CONFLICT DO NOTHING
                    """,
                    [AppDb.Param("@id", n.Id), AppDb.Param("@name", n.Name),
                     AppDb.Param("@cat", category), AppDb.Param("@at", now)], ct);
            }

            return local
                .Concat(names.Select(n => new EntityMatch(
                    n.Id, shown ? ShownName(kind, n.Id, n.Name) : n.Name, CorpText.SearchViaEsi)))
                .OrderBy(m => m.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(m => m.Name.Length)
                .ThenBy(m => m.Name)
                .Take(MaxMatches)
                .ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch { return local; /* ESI is an enhancement here, not the source of truth */ }
    }

    /// <summary>
    /// Public ESI detail for a player entity, fetched when it is opened. Adds the things
    /// no local table has — member counts, descriptions, founding dates — and, for a
    /// character, the authoritative security status.
    /// </summary>
    public async Task<(List<EntityFact> Facts, string Description, string? Name)> EnrichAsync(
        EntityKind kind, long id, CancellationToken ct = default)
    {
        var facts = new List<EntityFact>();
        string? name = null;
        if (esi is null) return (facts, "", null);

        try
        {
            switch (kind)
            {
                case EntityKind.Pilot:
                {
                    var c = await esi.GetPublicAsync<EsiPublicCharacter>($"characters/{id}/", ct);
                    if (c is null) break;

                    // The corporation in the interface language where it is an NPC one — a starter
                    // corporation, most often; a player corporation has no other name. The same
                    // for the militia's faction and the race.
                    var corpName = await NameOfAsync(c.CorporationId, ct);
                    facts.Add(new(CorpText.FactCorporation,
                                  SdeNames.NpcCorporation(c.CorporationId, corpName ?? c.CorporationId.ToString("N0")),
                                  EntityKind.PlayerCorp, c.CorporationId));
                    if (c.AllianceId is { } aid)
                        facts.Add(new(CorpText.FactAlliance, await NameOfAsync(aid, ct) ?? aid.ToString("N0"),
                                      EntityKind.Alliance, aid));
                    if (c.SecurityStatus is { } sec)
                        facts.Add(new(CorpText.FactSecurityStatus, sec.ToString("0.00")));
                    if (c.FactionId is { } fid)
                        facts.Add(new(CorpText.FactFaction,
                                      SdeNames.Faction(fid, await NameOfAsync(fid, ct) ?? fid.ToString("N0")),
                                      EntityKind.Faction, fid));
                    if (!string.IsNullOrWhiteSpace(c.Gender))
                        facts.Add(new(CorpText.FactGender, GenderText(c.Gender!)));
                    if (c.RaceId is { } race)
                        facts.Add(new(CorpText.FactRace,
                                      SdeNames.Get(SdeNameKind.Race, race, await RaceNameAsync(race, ct) ?? race.ToString())));
                    if (c.BloodlineId is { } bl)
                        facts.Add(new(CorpText.FactBloodline, await BloodlineNameAsync(bl, ct) ?? bl.ToString()));
                    if (c.AchievementScore is { } score)
                        facts.Add(new(CorpText.FactAchievementScore, score.ToString("N0")));
                    if (c.Birthday is { } b)
                        facts.Add(new(CorpText.FactBorn, b.ToLocalTime().ToString(CommonText.DateFull)));
                    if (!string.IsNullOrWhiteSpace(c.Title))
                        facts.Add(new(CorpText.FactTitle, c.Title!));

                    await CacheNameAsync(c.Name, id, CategoryOf(kind), ct);
                    return (facts, StripHtml(c.Description), c.Name);
                }

                case EntityKind.PlayerCorp:
                {
                    var c = await esi.GetPublicAsync<EsiPublicCorporation>($"corporations/{id}/", ct);
                    if (c is null) break;

                    if (!string.IsNullOrWhiteSpace(c.Ticker)) facts.Add(new(CorpText.FactTicker, $"[{c.Ticker}]"));
                    facts.Add(new(CorpText.FactMembers, c.MemberCount.ToString("N0")));
                    // A character ESI named: in the interface language where it is an NPC agent (an
                    // NPC corporation's CEO can be), and as it is for a player.
                    facts.Add(new(CorpText.FactCeo,
                                  SdeNames.Agent(c.CeoId, await NameOfAsync(c.CeoId, ct) ?? c.CeoId.ToString("N0")),
                                  EntityKind.Pilot, c.CeoId));
                    if (c.AllianceId is { } aid)
                        facts.Add(new(CorpText.FactAlliance, await NameOfAsync(aid, ct) ?? aid.ToString("N0"),
                                      EntityKind.Alliance, aid));
                    if (c.DateFounded is { } d)
                        facts.Add(new(CorpText.FactFounded, d.ToLocalTime().ToString(CommonText.DateFull)));
                    if (c.TaxRate is { } t) facts.Add(new(CorpText.FactTaxRate, $"{t * 100:0.#}%"));
                    if (c.WarEligible is true) facts.Add(new(CorpText.FactWarEligible, CorpText.FactYes));
                    if (!string.IsNullOrWhiteSpace(c.Url) && c.Url != "http://")
                        facts.Add(new(CorpText.FactUrl, c.Url!, Url: c.Url));

                    await CacheNameAsync(c.Name, id, CategoryOf(kind), ct);
                    return (facts, StripHtml(c.Description), c.Name);
                }

                case EntityKind.Alliance:
                {
                    var a = await esi.GetPublicAsync<EsiPublicAlliance>($"alliances/{id}/", ct);
                    if (a is null) break;

                    if (!string.IsNullOrWhiteSpace(a.Ticker)) facts.Add(new(CorpText.FactTicker, $"[{a.Ticker}]"));
                    facts.Add(new(CorpText.FactCreator, await NameOfAsync(a.CreatorId, ct) ?? a.CreatorId.ToString("N0"),
                                  EntityKind.Pilot, a.CreatorId));
                    facts.Add(new(CorpText.FactCreatorCorp,
                                  await NameOfAsync(a.CreatorCorporationId, ct) ?? a.CreatorCorporationId.ToString("N0"),
                                  EntityKind.PlayerCorp, a.CreatorCorporationId));
                    if (a.ExecutorCorporationId is { } ex)
                        facts.Add(new(CorpText.FactExecutorCorp, await NameOfAsync(ex, ct) ?? ex.ToString("N0"),
                                      EntityKind.PlayerCorp, ex));
                    if (a.DateFounded is { } d)
                        facts.Add(new(CorpText.FactFounded, d.ToLocalTime().ToString(CommonText.DateFull)));

                    await CacheNameAsync(a.Name, id, CategoryOf(kind), ct);
                    name = a.Name;
                    break;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* enrichment is additive — the local pane already stands on its own */ }

        return (facts, "", name);
    }

    /// <summary>
    /// Corporations currently in an alliance, from /alliances/{id}/corporations/. Ids only,
    /// so each is resolved to a name — and cached, since an alliance roster is a large batch
    /// of names the app will likely meet again.
    /// </summary>
    public async Task<List<EntityMemberRow>> AllianceCorpsAsync(long allianceId, CancellationToken ct = default)
    {
        if (esi is null) return [];
        try
        {
            var ids = await esi.GetPublicAsync<List<int>>($"alliances/{allianceId}/corporations/", ct);
            if (ids is null || ids.Count == 0) return [];

            var names = await ResolveNamesAsync(ids.Select(i => (long)i).ToList(), "corporation", ct);
            return ids
                .Select(i => new EntityMemberRow(i, names.GetValueOrDefault(i, string.Format(CorpText.FallbackCorporationName, i)), ""))
                .OrderBy(r => r.Name)
                .ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch { return []; }
    }

    /// <summary>
    /// A corporation's alliance history, from /corporations/{id}/alliancehistory/. Newest
    /// first, with the periods the corporation was unaffiliated shown as such rather than
    /// dropped — leaving them out would imply a continuous run of memberships.
    /// </summary>
    public async Task<List<EntityHistoryRow>> CorpAllianceHistoryAsync(long corpId, CancellationToken ct = default)
    {
        if (esi is null) return [];
        try
        {
            var rows = await esi.GetPublicAsync<List<EsiAllianceHistory>>(
                $"corporations/{corpId}/alliancehistory/", ct);
            if (rows is null || rows.Count == 0) return [];

            var ids = rows.Where(r => r.AllianceId is > 0).Select(r => (long)r.AllianceId!.Value)
                          .Distinct().ToList();
            var names = await ResolveNamesAsync(ids, "alliance", ct);

            var ordered = rows.OrderByDescending(r => r.StartDate).ToList();
            var result  = new List<EntityHistoryRow>(ordered.Count);

            for (int i = 0; i < ordered.Count; i++)
            {
                var r    = ordered[i];
                var name = r.AllianceId is > 0
                    ? names.GetValueOrDefault(r.AllianceId.Value, string.Format(CorpText.FallbackAllianceName, r.AllianceId))
                    : CorpText.HistoryNoAlliance;

                // The record has no end date; a membership ran until the next one began.
                var until = i == 0 ? CorpText.HistoryPresent : ordered[i - 1].StartDate.ToLocalTime().ToString(CommonText.DateFull);
                var from  = r.StartDate.ToLocalTime().ToString(CommonText.DateFull);
                var days  = ((i == 0 ? DateTimeOffset.UtcNow : ordered[i - 1].StartDate) - r.StartDate).Days;

                result.Add(new EntityHistoryRow(name, from, until, days < 0 ? "" : string.Format(CorpText.HistoryDays, days),
                                                r.IsDeleted == true, r.AllianceId ?? 0));
            }
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch { return []; }
    }

    /// <summary>Resolves ids to names, caching anything new so later lookups stay local.</summary>
    private async Task<Dictionary<long, string>> ResolveNamesAsync(
        List<long> ids, string category, CancellationToken ct)
    {
        var map = new Dictionary<long, string>();
        if (ids.Count == 0) return map;

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var idList = string.Join(",", ids);
#pragma warning disable EF1002 // idList is built from a List<long>, not user text — a literal int list
        foreach (var row in await db.Database.SqlQueryRaw<CachedName>(
                     $"""SELECT "EntityId" AS "Id", "Name" FROM "UniverseNames" WHERE "EntityId" IN ({idList})""")
                     .ToListAsync(ct))
            map[row.Id] = row.Name;
#pragma warning restore EF1002

        var missing = ids.Where(i => !map.ContainsKey(i)).ToList();
        if (missing.Count == 0 || esi is null) return map;

        // /universe/names/ takes up to 1000 per call.
        foreach (var chunk in missing.Chunk(1000))
        {
            var names = await esi.GetNamesAsync(chunk.ToList(), ct);
            var now   = DateTimeOffset.UtcNow;
            foreach (var n in names)
            {
                map[n.Id] = n.Name;
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "UniverseNames" ("EntityId", "Name", "Category", "PulledAt")
                    VALUES (@id, @name, @cat, @at) ON CONFLICT DO NOTHING
                    """,
                    [AppDb.Param("@id", n.Id), AppDb.Param("@name", n.Name),
                     AppDb.Param("@cat", category), AppDb.Param("@at", now)], ct);
            }
        }
        return map;
    }

    private record CachedName(long Id, string Name);

    /// <summary>
    /// A character's corporation history, newest first. ESI gives only start dates, so each
    /// end is the next record's start.
    /// </summary>
    public async Task<List<EntityHistoryRow>> CharacterCorpHistoryAsync(long charId, CancellationToken ct = default)
    {
        if (esi is null) return [];
        try
        {
            var rows = await esi.GetPublicAsync<List<EsiCorpHistory>>(
                $"characters/{charId}/corporationhistory/", ct);
            if (rows is null || rows.Count == 0) return [];

            var names = await ResolveNamesAsync(
                rows.Select(r => (long)r.CorporationId).Distinct().ToList(), "corporation", ct);

            // Every capsuleer's history starts in an NPC corporation, named in the interface
            // language; a player corporation has no other name.
            var ordered = rows.OrderByDescending(r => r.StartDate).ToList();
            return ordered.Select((r, i) => new EntityHistoryRow(
                SdeNames.NpcCorporation(r.CorporationId,
                    names.GetValueOrDefault(r.CorporationId, string.Format(CorpText.FallbackCorporationName, r.CorporationId))),
                r.StartDate.ToLocalTime().ToString(CommonText.DateFull),
                i == 0 ? CorpText.HistoryPresent : ordered[i - 1].StartDate.ToLocalTime().ToString(CommonText.DateFull),
                string.Format(CorpText.HistoryDays, ((i == 0 ? DateTimeOffset.UtcNow : ordered[i - 1].StartDate) - r.StartDate).Days),
                r.IsDeleted == true,
                r.CorporationId,
                r.StartDate,
                i == 0 ? null : ordered[i - 1].StartDate)).ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch { return []; }
    }

    /// <summary>Every agent working for an NPC corporation.</summary>
    public async Task<List<EntityMemberRow>> NpcCorpAgentsAsync(long corpId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return AgentRoster(await db.Database.SqlQueryRaw<AgentRaw>("""
            SELECT a."AgentId" AS "Id", a."Name", a."Level",
                   COALESCE(d."DivisionId", 0) AS "DivisionId", COALESCE(d."Name",'') AS "Division",
                   0 AS "CorporationId", '' AS "Corporation",
                   COALESCE(s."Name",'') AS "Station", COALESCE(s."StationId", 0) AS "StationId"
            FROM "SdeAgents" a
            LEFT JOIN "SdeCorpDivisions" d ON d."DivisionId" = a."DivisionId"
            LEFT JOIN "SdeStations"      s ON s."StationId"  = a."LocationId"
            WHERE a."CorporationId" = @id
            """, AppDb.Param("@id", corpId)).ToListAsync(ct));
    }

    /// <summary>
    /// An agent roster as the grid shows it: the agents, their divisions, their corporations and
    /// their stations in the interface language, the strongest first and then by the name shown.
    /// The subtitle is the corporation, where the query gave one.
    /// </summary>
    private static List<EntityMemberRow> AgentRoster(List<AgentRaw> rows) =>
    [
        .. rows.Select(r => new EntityMemberRow(
                   r.Id, SdeNames.Agent(r.Id, r.Name), SdeNames.NpcCorporation(r.CorporationId, r.Corporation),
                   r.Level, SdeNames.Get(SdeNameKind.NpcCorporationDivision, r.DivisionId, r.Division),
                   SdeNames.Station(r.StationId, r.Station), r.StationId))
               .OrderByDescending(r => r.Level)
               .ThenBy(r => r.Name, StringComparer.CurrentCulture),
    ];

    private sealed record AgentRaw(long Id, string Name, int Level, long DivisionId, string Division,
                                   long CorporationId, string Corporation, string Station, long StationId);

    /// <summary>Stations an NPC corporation owns.</summary>

    /// <summary>
    /// The faction this corporation is the militia for, if it is one.
    ///
    /// <para>Asked only when a corporation turns out to own no stations, to tell the two cases
    /// apart: a gap in the data, and a corporation that correctly has none.</para>
    /// </summary>
    public async Task<string?> MilitiaFactionAsync(long corpId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var faction = await db.SdeFactions.AsNoTracking()
            .Where(f => f.MilitiaCorporationId == (int)corpId)
            .Select(f => new { f.FactionId, f.Name })
            .FirstOrDefaultAsync(ct);

        // Named in a sentence on the Stations tab, so in the interface language.
        return faction is null ? null : SdeNames.Faction(faction.FactionId, faction.Name);
    }

    /// <summary>
    /// The public ESI profile of an NPC corporation, kept once fetched.
    ///
    /// <para>⚠️ The SDE has all of this and the import drops it: NpcCorpYaml reads name and
    /// factionID and nothing else, so the headquarters, ticker, description and tax rate never
    /// reach the database. Rather than widen an import that runs for twenty minutes and has to be
    /// re-run to take effect, the same facts come off a public ESI route, one call, the first time
    /// a page is opened.</para>
    ///
    /// <para>NPC corporations do not change, so a stored row is used indefinitely. A failed fetch
    /// stores nothing and is simply tried again next time.</para>
    /// </summary>
    public async Task<NpcCorpProfile?> NpcCorpProfileAsync(long corpId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var cached = await db.EsiNpcCorpProfiles.AsNoTracking()
            .FirstOrDefaultAsync(x => x.CorporationId == corpId, ct);
        if (cached is not null) return cached;

        if (esi is null) return null;

        // ⚠️ The profile only fills in what the SDE lacks: ESI down, or not knowing the
        // corporation, leaves the page on the SDE's facts rather than failing it.
        EsiCorporation? live;
        try { live = await esi.GetCorporationPublicAsync((int)corpId, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
        if (live is null) return null;

        var row = new NpcCorpProfile
        {
            CorporationId = corpId,
            Ticker        = live.Ticker,
            Description   = live.Description,
            Url           = live.Url,
            CeoId         = live.CeoId,
            HomeStationId = live.HomeStationId ?? 0,
            MemberCount   = live.MemberCount,
            TaxRate       = live.TaxRate,
            FetchedUtc    = DateTimeOffset.UtcNow,
        };

        db.EsiNpcCorpProfiles.Add(row);

        // Two tabs opening the same corporation at once both fetch and both insert; the loser of
        // that race has nothing to fix, because they wrote the same row.
        try { await db.SaveChangesAsync(ct); } catch { }

        return row;
    }

    public async Task<List<EntityStationRow>> NpcCorpStationsAsync(long corpId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.Database.SqlQueryRaw<StationRaw>("""
            SELECT s."Name",
                   s."SolarSystemId", COALESCE(ss."Name",'') AS "System",
                   s."RegionId",      COALESCE(r."Name",'')  AS "Region",
                   s."Security",
                   (SELECT COUNT(*) FROM "SdeAgents" a WHERE a."LocationId" = s."StationId") AS "Agents",
                   s."StationId"
            FROM "SdeStations" s
            LEFT JOIN "SdeSolarSystems" ss ON ss."SolarSystemId" = s."SolarSystemId"
            LEFT JOIN "SdeRegions"      r  ON r."RegionId"       = s."RegionId"
            WHERE s."CorporationId" = @id
            """, AppDb.Param("@id", corpId)).ToListAsync(ct);

        // The station, its system and its region in the interface language, and ordered by them
        // as shown.
        return [.. rows
            .Select(r => new EntityStationRow(
                SdeNames.Station(r.StationId, r.Name),
                SdeNames.SolarSystem(r.SolarSystemId, r.System), SdeNames.Region(r.RegionId, r.Region),
                r.Security, r.Agents, r.StationId))
            .OrderBy(r => r.Region, StringComparer.CurrentCulture)
            .ThenBy(r => r.System, StringComparer.CurrentCulture)
            .ThenBy(r => r.Name, StringComparer.CurrentCulture)];
    }

    private sealed record StationRaw(string Name, int SolarSystemId, string System, int RegionId, string Region,
                                     double Security, int Agents, long StationId);

    /// <summary>
    /// The agents working out of one station. A station tab with no sub-tab at all would be an
    /// empty pane, and "who can I talk to here" is the question a station actually answers.
    /// </summary>
    public async Task<List<EntityMemberRow>> StationAgentsAsync(long stationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return AgentRoster(await db.Database.SqlQueryRaw<AgentRaw>("""
            SELECT a."AgentId" AS "Id", a."Name", a."Level",
                   COALESCE(d."DivisionId", 0)    AS "DivisionId",
                   COALESCE(d."Name",'')          AS "Division",
                   COALESCE(n."CorporationId", 0) AS "CorporationId",
                   COALESCE(n."Name",'')          AS "Corporation",
                   ''                             AS "Station",
                   0                              AS "StationId"
            FROM "SdeAgents" a
            LEFT JOIN "SdeCorpDivisions"   d ON d."DivisionId"    = a."DivisionId"
            LEFT JOIN "SdeNpcCorporations" n ON n."CorporationId" = a."CorporationId"
            WHERE a."LocationId" = @id
            """, AppDb.Param("@id", stationId)).ToListAsync(ct));
    }

    /// <summary>
    /// The market orders an NPC corporation is running out of its own stations — how the game
    /// sells BPOs and skill books, and buys tags and other rat loot.
    ///
    /// Raw orders carry no issuer, so ownership is inferred from two facts together: a player
    /// order cannot be listed for longer than 90 days, and an order sitting in an NPC station
    /// belongs to whoever owns that station. Neither alone is enough — a player order in an NPC
    /// station is ordinary, and the duration test on its own says nothing about who placed it.
    ///
    /// Only what has actually been pulled is shown. Seeing every NPC order would mean pulling
    /// market data for every NPC region, which is the user's call, so the caller reports the
    /// region coverage alongside the rows rather than implying the list is complete.
    /// </summary>
    public async Task<List<NpcOrderItemRow>> NpcCorpOrdersAsync(long corpId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.Database.SqlQueryRaw<NpcOrderItemRow>("""
            SELECT o."IsBuyOrder", o."TypeId",
                   COALESCE(t."Name", '') AS "Item",
                   MIN(o."Price") AS "LowPrice",
                   MAX(o."Price") AS "HighPrice"
            FROM (SELECT DISTINCT "OrderId", "TypeId", "IsBuyOrder", "Price", "LocationId"
                  FROM "MarketRawOrders" WHERE "Duration" > 90) o
            JOIN "SdeStations" s ON s."StationId" = o."LocationId"
            LEFT JOIN "SdeTypes" t ON t."TypeId" = o."TypeId"
            WHERE s."CorporationId" = @id
            -- ⚠️ t."Name" is grouped too: it is selected through a join, and PostgreSQL infers a
            -- functional dependency only from the grouped table's own primary key. One-to-one
            -- with TypeId, so no result changes.
            GROUP BY o."IsBuyOrder", o."TypeId", t."Name"
            """, AppDb.Param("@id", corpId)).ToListAsync(ct);

        // The items in the interface language, in the order they read.
        return [.. rows.Select(r => r with { Item = ItemShown(r.TypeId, r.Item) })
                       .OrderBy(r => r.Item, StringComparer.CurrentCulture)];
    }

    /// <summary>An item as the entity tools show it: in the interface language, or by its number
    /// when the SDE has no row for it — the queries leave the name blank rather than word that.</summary>
    private static string ItemShown(int typeId, string english) =>
        english.Length > 0 ? SdeNames.Type(typeId, english) : string.Format(CommonText.TypeNumbered, typeId);

    /// <summary>
    /// Which regions the order list above could have drawn on — the market configs actually
    /// pulled, versus the regions this corporation holds stations in. Without this the tab
    /// cannot tell "this corp runs no orders" apart from "you have not pulled that market".
    /// </summary>
    public async Task<(int Covered, int Total)> NpcCorpOrderCoverageAsync(
        long corpId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var r = (await db.Database.SqlQueryRaw<CoverageRaw>("""
            SELECT (SELECT COUNT(DISTINCT s."RegionId") FROM "SdeStations" s
                    WHERE s."CorporationId" = @id) AS "Total",
                   (SELECT COUNT(DISTINCT s."RegionId") FROM "SdeStations" s
                    WHERE s."CorporationId" = @id
                      AND EXISTS (SELECT 1 FROM "MarketRawOrders" o
                                  WHERE o."LocationId" = s."StationId")) AS "Covered"
            """, AppDb.Param("@id", corpId)).ToListAsync(ct)).FirstOrDefault();
        return (r?.Covered ?? 0, r?.Total ?? 0);
    }

    private sealed class CoverageRaw
    {
        public int Covered { get; set; }
        public int Total   { get; set; }
    }

    /// <summary>
    /// Whether a corporation id is an NPC one. The Player Entities viewer can land on an NPC
    /// corp — every capsuleer starts in one and plenty stay — and it should show that corp's
    /// orders when it does.
    /// </summary>
    public async Task<bool> IsNpcCorpAsync(long corpId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var n = (await db.Database.SqlQueryRaw<int>(
            """SELECT CAST(COUNT(*) AS INTEGER) AS "Value" FROM "SdeNpcCorporations" WHERE "CorporationId" = @id""",
            AppDb.Param("@id", corpId)).ToListAsync(ct)).FirstOrDefault();
        return n > 0;
    }

    /// <summary>
    /// An NPC corporation's LP store, priced the same way the LP Market Values tool prices
    /// it so the two never disagree.
    /// </summary>
    public async Task<List<LpOfferRow>> NpcCorpLpOffersAsync(long corpId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var offers = await db.Database.SqlQueryRaw<LpOfferRaw>("""
            SELECT o."OfferId", COALESCE(t."Name", '') AS "Item",
                   o."TypeId", o."Quantity", o."LpCost", o."IskCost"
            FROM "EsiLpStoreOffers" o
            LEFT JOIN "SdeTypes" t ON t."TypeId" = o."TypeId"
            WHERE o."CorporationId" = @id
            ORDER BY o."LpCost"
            """, AppDb.Param("@id", corpId)).ToListAsync(ct);
        if (offers.Count == 0) return [];

        // The items, offered and required, in the interface language. The offers keep their
        // order by LP cost.
        var required = (await db.Database.SqlQueryRaw<LpReqRaw>("""
            SELECT i."OfferId", i."Quantity", i."TypeId", COALESCE(t."Name", '') AS "Item"
            FROM "EsiLpStoreOfferItems" i
            LEFT JOIN "SdeTypes" t ON t."TypeId" = i."TypeId"
            WHERE i."CorporationId" = @id
            """, AppDb.Param("@id", corpId)).ToListAsync(ct))
            .GroupBy(r => r.OfferId)
            .ToDictionary(g => g.Key, g => string.Join(", ",
                g.Select(x => $"{x.Quantity:N0} × {ItemShown(x.TypeId, x.Item)}")));

        return offers.Select(o => new LpOfferRow(
            ItemShown(o.TypeId, o.Item), o.TypeId, o.Quantity, o.LpCost, o.IskCost,
            required.GetValueOrDefault(o.OfferId, "—"))).ToList();
    }

    /// <summary>Corporations belonging to a faction.</summary>
    public async Task<List<EntityMemberRow>> FactionCorpsAsync(long factionId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The station count as a number, and the rows made here: the subtitle is a counted phrase,
        // which takes a different form per number in some languages (Plurals). ⚠️ Not read straight
        // into EntityMemberRow: EF materialising a FromSql result wants every column the record
        // declares in the SELECT, defaults or not ("The required column 'Division' was not present").
        var rows = await db.Database.SqlQueryRaw<FactionCorpRaw>("""
            SELECT n."CorporationId" AS "Id", n."Name",
                   CAST((SELECT COUNT(*) FROM "SdeStations" s WHERE s."CorporationId" = n."CorporationId")
                        AS INTEGER) AS "Stations"
            FROM "SdeNpcCorporations" n
            WHERE n."FactionId" = @id
            """, AppDb.Param("@id", factionId)).ToListAsync(ct);

        // The corporations in the interface language, in the order they read.
        return [.. rows.Select(r => new EntityMemberRow(r.Id, SdeNames.NpcCorporation(r.Id, r.Name),
                           Plurals.Format(CorpText.ResourceManager, nameof(CorpText.CorpStationsOther), r.Stations)))
                       .OrderBy(r => r.Name, StringComparer.CurrentCulture)];
    }

    private sealed record FactionCorpRaw(long Id, string Name, int Stations);

    /// <summary>
    /// Faction warfare systems, from the same snapshot the map overlay uses. Held systems
    /// are those this faction occupies; the contested ones are the interesting rows, so
    /// they sort first.
    /// </summary>
    public async Task<List<FactionWarfareRow>> FactionWarfareAsync(long factionId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // MapFactionWarfares is a time series — one row per system per hourly bucket — so an
        // unqualified query returns every snapshot ever taken and the same system appears once
        // per hour with a different point total. This wants current standings, so it reads the
        // newest bucket only.
        var rows = await db.Database.SqlQueryRaw<WarfareRaw>("""
            SELECT fw."SystemId",
                   COALESCE(ss."Name",'')       AS "System",
                   COALESCE(r."RegionId", 0)    AS "RegionId",
                   COALESCE(r."Name",'')       AS "Region",
                   fw."ContestedState"          AS "Contested",
                   fw."VictoryPoints"           AS "Points",
                   fw."VictoryPointsThreshold"  AS "Threshold",
                   fw."OwnerFactionId",
                   COALESCE(fo."Name",'')       AS "Owner",
                   fw."OccupierFactionId",
                   COALESCE(fc."Name",'')       AS "Occupier"
            FROM "MapFactionWarfares" fw
            LEFT JOIN "SdeSolarSystems" ss ON ss."SolarSystemId"   = fw."SystemId"
            LEFT JOIN "SdeConstellations" c ON c."ConstellationId" = ss."ConstellationId"
            LEFT JOIN "SdeRegions" r        ON r."RegionId"        = c."RegionId"
            LEFT JOIN "SdeFactions" fo      ON fo."FactionId"      = fw."OwnerFactionId"
            LEFT JOIN "SdeFactions" fc      ON fc."FactionId"      = fw."OccupierFactionId"
            WHERE fw."Bucket" = (SELECT MAX("Bucket") FROM "MapFactionWarfares")
              AND (fw."OwnerFactionId" = @id OR fw."OccupierFactionId" = @id)
            """, AppDb.Param("@id", factionId)).ToListAsync(ct);

        // The places and the factions in the interface language, and the role and the state worded
        // for the screen; ESI's word for the state rides along as State, which the sort reads.
        // Contested and captured systems first, then by region and system as they read.
        return [.. rows
            .Select(r => new FactionWarfareRow(
                r.System.Length > 0 ? SdeNames.SolarSystem(r.SystemId, r.System)
                                    : string.Format(CorpText.FallbackSystemName, r.SystemId),
                SdeNames.Region(r.RegionId, r.Region),
                ContestedShown(r.Contested), r.Points, r.Threshold,
                r.OwnerFactionId == factionId ? CorpText.FwRoleOwner : CorpText.FwRoleOccupier,
                SdeNames.Faction(r.OwnerFactionId, r.Owner), SdeNames.Faction(r.OccupierFactionId, r.Occupier),
                r.OwnerFactionId, r.OccupierFactionId, r.Contested))
            .OrderBy(r => (r.State is "contested" or "captured") ? 0 : 1)
            .ThenBy(r => r.Region, StringComparer.CurrentCulture)
            .ThenBy(r => r.System, StringComparer.CurrentCulture)];
    }

    /// <summary>A faction warfare system's state as shown, in the words the map's overlay uses for
    /// the same states; ESI's own word for one they do not cover.</summary>
    private static string ContestedShown(string state) => state switch
    {
        "captured"    => MapText.FwCaptured,
        "contested"   => MapText.FwContested,
        "uncontested" => MapText.FwUncontested,
        "vulnerable"  => MapText.FwVulnerable,
        _             => state,
    };

    private sealed record WarfareRaw(int SystemId, string System, int RegionId, string Region, string Contested,
                                     int Points, int Threshold,
                                     int OwnerFactionId, string Owner, int OccupierFactionId, string Occupier);

    private record LpOfferRaw(int OfferId, string Item, int TypeId, int Quantity, int LpCost, long IskCost);
    private record LpReqRaw(int OfferId, int Quantity, int TypeId, string Item);

    /// <summary>Race name from the SDE.</summary>
    private async Task<string?> RaceNameAsync(int raceId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return (await db.Database.SqlQueryRaw<string>(
            """SELECT "Name" AS "Value" FROM "SdeRaces" WHERE "RaceId" = @id""",
            AppDb.Param("@id", raceId)).ToListAsync(ct)).FirstOrDefault();
    }

    /// <summary>
    /// Bloodline name from ESI. The SDE import has no bloodline table, and the list is
    /// small and fixed, so it is fetched once and held for the session.
    /// </summary>
    private static Dictionary<int, string>? _bloodlines;

    private async Task<string?> BloodlineNameAsync(int id, CancellationToken ct)
    {
        if (esi is null) return null;
        try
        {
            if (_bloodlines is null)
            {
                var rows = await esi.GetPublicAsync<List<EsiBloodline>>("universe/bloodlines/", ct);
                _bloodlines = rows?.ToDictionary(b => b.BloodlineId, b => b.Name) ?? [];
            }
            return _bloodlines.GetValueOrDefault(id);
        }
        catch { return null; }
    }

    /// <summary>Name from the local cache, or from ESI if it is not there yet.</summary>
    private async Task<string?> NameOfAsync(long id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var cached = (await db.Database.SqlQueryRaw<string>(
            """SELECT "Name" AS "Value" FROM "UniverseNames" WHERE "EntityId" = @id""",
            AppDb.Param("@id", id)).ToListAsync(ct)).FirstOrDefault();
        if (!string.IsNullOrEmpty(cached)) return cached;

        if (esi is null) return null;
        try
        {
            var names = await esi.GetNamesAsync(new List<long> { id }, ct);
            return names.FirstOrDefault()?.Name;
        }
        catch { return null; }
    }

    [GeneratedRegex("<br\\s*/?>", RegexOptions.IgnoreCase)] private static partial Regex HtmlBreak { get; }
    [GeneratedRegex("<[^>]+>")]                             private static partial Regex HtmlTag { get; }

    /// <summary>
    /// EVE bios and corp descriptions are markup — font tags, colours, links. The viewer
    /// shows plain text, so the tags come out rather than being displayed literally.
    /// </summary>
    private static string StripHtml(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var text = HtmlBreak.Replace(s, "\n");
        text = HtmlTag.Replace(text, "");
        return System.Net.WebUtility.HtmlDecode(text).Trim();
    }

    /// <summary>A character's gender as a word. Keyed on ESI's value ("male", "female"); anything
    /// else ESI might send shows as it came, capitalised.</summary>
    private static string GenderText(string gender) => gender switch
    {
        "male"   => CorpText.GenderMale,
        "female" => CorpText.GenderFemale,
        _        => char.ToUpper(gender[0]) + gender[1..],
    };

    private static string CategoryOf(EntityKind kind) => kind switch
    {
        EntityKind.Pilot      => "character",
        EntityKind.PlayerCorp => "corporation",
        EntityKind.Alliance   => "alliance",
        _                     => "",
    };

    /// <summary>
    /// Portrait or logo from CCP's image server. Factions and agents have no endpoint of
    /// their own — an agent is a character, and a faction has nothing — so those fall back
    /// to what does exist.
    /// </summary>
    public static string? ImageUrlFor(EntityKind kind, long id) => kind switch
    {
        EntityKind.Pilot      => $"https://images.evetech.net/characters/{id}/portrait?size=128",
        EntityKind.Agent      => $"https://images.evetech.net/characters/{id}/portrait?size=128",
        EntityKind.PlayerCorp => $"https://images.evetech.net/corporations/{id}/logo?size=128",
        EntityKind.NpcCorp    => $"https://images.evetech.net/corporations/{id}/logo?size=128",
        EntityKind.Alliance   => $"https://images.evetech.net/alliances/{id}/logo?size=128",
        EntityKind.Faction    => $"https://images.evetech.net/corporations/{id}/logo?size=128",
        _                     => null,
    };

    /// <summary>
    /// Back-fill a name we happened to learn. INSERT OR IGNORE, so an existing row wins —
    /// this fills gaps, it does not refresh.
    /// </summary>
    private async Task CacheNameAsync(string? name, long id, string category, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "UniverseNames" ("EntityId", "Name", "Category", "PulledAt")
                VALUES (@id, @name, @cat, @at) ON CONFLICT DO NOTHING
                """,
                [AppDb.Param("@id", id), AppDb.Param("@name", name),
                 AppDb.Param("@cat", category),
                 AppDb.Param("@at", DateTimeOffset.UtcNow)], ct);
        }
        catch { /* a missing name row is cosmetic — never fail the viewer over it */ }
    }

    // ── Detail ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The About pane. The subtitle and the facts are worded here, with their SDE names in the
    /// interface language, and so is an SDE description (<see cref="SdeTexts"/>); the entity's own
    /// Name stays English, because the tab compares ESI's answer against it, and shows it through
    /// <see cref="ShownName"/>.
    /// </summary>
    public async Task<EntityDetail?> DetailAsync(EntityKind kind, long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var url = ImageUrlFor(kind, id);

        switch (kind)
        {
            case EntityKind.Pilot:
            {
                // ⚠️ No kill or loss count. It could only count the kills stored here — a sample for
                // anyone but our own — and a header reading "12 kills" for a pilot with thousands
                // looked like their record. The Kills / Losses tab pages in zKillboard's.
                var r = (await db.Database.SqlQueryRaw<PilotDetailRaw>("""
                    SELECT COALESCE(u."Name", 'Unknown ' || @id) AS "Name",
                           (SELECT COUNT(*) FROM "Characters" c WHERE c."Id" = @id)                  AS "IsOurs",
                           -- ⚠️ Cast to TEXT before the COALESCE. KillMailTime is a timestamptz on a
                           -- server, so COALESCE cannot match it with '', and the row reads LastSeen
                           -- into a string, which it also cannot do. Both ends want text. This is the
                           -- only detail query carrying a LastSeen, which is why pilots alone failed
                           -- while corporations and alliances loaded out of the same method.
                           COALESCE(CAST((SELECT MAX(k."KillMailTime") FROM "KillMailDetails" k
                                     LEFT JOIN "KillMailAttackers" a ON a."KillMailId" = k."KillMailId"
                                     WHERE a."CharacterId" = @id OR k."VictimCharId" = @id) AS TEXT), '') AS "LastSeen"
                    FROM (SELECT 1) x
                    LEFT JOIN "UniverseNames" u ON u."EntityId" = @id
                    """, AppDb.Param("@id", id)).ToListAsync(ct)).FirstOrDefault();
                if (r is null) return null;

                return new EntityDetail(id, r.Name,
                    r.IsOurs > 0 ? CorpText.SubtitleOurCharacter : CorpText.SubtitlePlayerCharacter,
                    "",
                    [
                        new(CorpText.FactCharacterId, id.ToString("N0")),
                        new(CorpText.FactLastSeen,    Pretty(r.LastSeen)),
                    ], url);
            }

            case EntityKind.PlayerCorp:
            case EntityKind.Alliance:
            {
                bool corp = kind == EntityKind.PlayerCorp;

                // ⚠️ No counts from the killmails here, for the pilot's reason above: kills and
                // losses, and the pilots or corporations "seen" on them, are only what happens to
                // be stored — and for a large alliance each was a count over millions of rows.
                var sql = corp
                    ? """
                      SELECT COALESCE(u."Name", 'Unknown ' || @id) AS "Name",
                             (SELECT COUNT(*) FROM "Corporations" c WHERE c."Id" = @id) AS "IsOurs"
                      FROM (SELECT 1) x LEFT JOIN "UniverseNames" u ON u."EntityId" = @id
                      """
                    : """
                      SELECT COALESCE(u."Name", 'Unknown ' || @id) AS "Name",
                             0 AS "IsOurs"
                      FROM (SELECT 1) x LEFT JOIN "UniverseNames" u ON u."EntityId" = @id
                      """;

                var r = (await db.Database.SqlQueryRaw<GroupDetailRaw>(sql,
                    AppDb.Param("@id", id)).ToListAsync(ct)).FirstOrDefault();
                if (r is null) return null;

                return new EntityDetail(id, r.Name,
                    corp ? (r.IsOurs > 0 ? CorpText.SubtitleOurCorporation : CorpText.SubtitlePlayerCorporation)
                         : CorpText.SubtitlePlayerAlliance,
                    "",
                    [
                        new(corp ? CorpText.FactCorporationId : CorpText.FactAllianceId, id.ToString("N0")),
                    ], url);
            }

            case EntityKind.Agent:
            {
                var r = (await db.Database.SqlQueryRaw<AgentDetailRaw>("""
                    SELECT a."Name", a."Level", a."IsLocator",
                           COALESCE(ty."Name",'') AS "AgentType",
                           COALESCE(d."Name",'')  AS "Division",
                           COALESCE(d."DivisionId", 0) AS "DivisionId",
                           COALESCE(n."Name",'')  AS "Corporation",
                           COALESCE(s."Name",'')  AS "Station",
                           COALESCE(f."Name",'')  AS "Faction",
                           a."CorporationId", COALESCE(f."FactionId", 0) AS "FactionId",
                           COALESCE(a."LocationId", 0) AS "StationId"
                    FROM "SdeAgents" a
                    LEFT JOIN "SdeAgentTypes"      ty ON ty."AgentTypeId"  = a."AgentTypeId"
                    LEFT JOIN "SdeCorpDivisions"   d  ON d."DivisionId"    = a."DivisionId"
                    LEFT JOIN "SdeNpcCorporations" n  ON n."CorporationId" = a."CorporationId"
                    LEFT JOIN "SdeStations"        s  ON s."StationId"     = a."LocationId"
                    LEFT JOIN "SdeFactions"        f  ON f."FactionId"     = n."FactionId"
                    WHERE a."AgentId" = @id
                    """, AppDb.Param("@id", id)).ToListAsync(ct)).FirstOrDefault();
                if (r is null) return null;

                // The agent type is not an SDE name the side table carries; the rest is in the
                // interface language. The few agents that sit somewhere other than an NPC station
                // keep the blank station the query gave them.
                var division = SdeNames.Get(SdeNameKind.NpcCorporationDivision, r.DivisionId, r.Division);
                return new EntityDetail(id, r.Name, string.Format(CorpText.SubtitleAgent, r.Level, division), "",
                    [
                        new(CorpText.FactAgentId,     id.ToString("N0")),
                        new(CorpText.FactCorporation, SdeNames.NpcCorporation(r.CorporationId, r.Corporation),
                            EntityKind.NpcCorp, r.CorporationId),
                        new(CorpText.FactFaction,     SdeNames.Faction(r.FactionId, r.Faction), EntityKind.Faction, r.FactionId),
                        new(CorpText.FactStation,     SdeNames.Station(r.StationId, r.Station), EntityKind.Station, r.StationId),
                        new(CorpText.FactDivision,    division),
                        new(CorpText.FactAgentType,   r.AgentType),
                        new(CorpText.FactLocator,     r.IsLocator ? CorpText.FactYes : CorpText.FactNo),
                    ], url);
            }

            case EntityKind.NpcCorp:
            {
                var r = (await db.Database.SqlQueryRaw<NpcCorpDetailRaw>("""
                    SELECT n."Name", COALESCE(f."Name",'') AS "Faction",
                           (SELECT COUNT(*) FROM "SdeStations" s WHERE s."CorporationId" = n."CorporationId") AS "Stations",
                           (SELECT COUNT(*) FROM "SdeAgents"   a WHERE a."CorporationId" = n."CorporationId") AS "Agents",
                           (SELECT COUNT(*) FROM "EsiLpStoreOffers" o WHERE o."CorporationId" = n."CorporationId") AS "LpOffers",
                           COALESCE((SELECT MAX(l."Points") FROM "EsiLoyaltyPoints" l WHERE l."CorporationId" = n."CorporationId"), 0) AS "LpHeld",
                           COALESCE((SELECT v."IskPerLp" FROM "LpCorpValues" v WHERE v."CorporationId" = n."CorporationId"), 0) AS "IskPerLp",
                           COALESCE(n."FactionId", 0) AS "FactionId",
                           COALESCE(n."Ticker",'') AS "Ticker", COALESCE(n."Description",'') AS "Description",
                           COALESCE(n."StationId", 0) AS "StationId", COALESCE(hq."Name",'') AS "HqName",
                           COALESCE(n."TaxRate", 0) AS "TaxRate",
                           COALESCE(n."MinSecurity", 0) AS "MinSecurity",
                           COALESCE(n."MinimumJoinStanding", 0) AS "JoinStanding"
                    FROM "SdeNpcCorporations" n
                    LEFT JOIN "SdeFactions" f  ON f."FactionId" = n."FactionId"
                    LEFT JOIN "SdeStations"  hq ON hq."StationId" = n."StationId"
                    WHERE n."CorporationId" = @id
                    """, AppDb.Param("@id", id)).ToListAsync(ct)).FirstOrDefault();
                if (r is null) return null;

                var p = await NpcCorpProfileAsync(id, ct);

                var ticker = r.Ticker.Length      > 0 ? r.Ticker      : p?.Ticker      ?? "";
                // The SDE's description in the interface language; the ESI profile's, which stands
                // in where the SDE has none, is English.
                var about  = r.Description.Length > 0
                    ? await SdeTexts.GetAsync(SdeTextKind.NpcCorporationDescription, id, r.Description, ct)
                    : p?.Description ?? "";
                var hqId   = r.StationId > 0 ? r.StationId : p?.HomeStationId ?? 0;
                var hqName = r.HqName.Length > 0 ? r.HqName
                           : hqId <= 0 ? ""
                           : await db.SdeStations.AsNoTracking()
                                 .Where(s => s.StationId == hqId).Select(s => s.Name)
                                 .FirstOrDefaultAsync(ct) ?? "";
                var tax    = r.TaxRate > 0 ? r.TaxRate : p?.TaxRate ?? 0;

                // The faction and the headquarters, a station, in the interface language.
                var faction = SdeNames.Faction(r.FactionId, r.Faction);

                var facts = new List<EntityFact>
                {
                    new(CorpText.FactCorporationId, id.ToString("N0")),
                    new(CorpText.FactFaction,       faction, EntityKind.Faction, r.FactionId),
                };

                if (ticker.Length > 0) facts.Add(new(CorpText.FactTicker, ticker));

                // ⚠️ The headquarters is NOT one of the "Stations" beside it, and the two
                // disagreeing is the normal case rather than a fault. A militia corporation owns
                // no station and is still based somewhere: Malakim Zealots run out of an
                // Archangels station in Curse.
                if (hqName.Length > 0)
                    facts.Add(new(CorpText.FactHeadquarters, SdeNames.Station(hqId, hqName), EntityKind.Station, hqId));

                facts.Add(new(CorpText.FactStations, r.Stations.ToString("N0")));
                facts.Add(new(CorpText.FactAgents,   r.Agents.ToString("N0")));

                if (p is { MemberCount: > 0 }) facts.Add(new(CorpText.FactMembers, p.MemberCount.ToString("N0")));
                if (tax > 0)                   facts.Add(new(CorpText.FactTaxRate, tax.ToString("P1")));

                // What it takes to join — the question anyone reading a militia corporation's page
                // is actually asking.
                if (r.JoinStanding != 0 || r.MinSecurity != 0)
                    facts.Add(new(CorpText.FactToJoin, string.Format(CorpText.FactToJoinValue, r.JoinStanding, r.MinSecurity)));

                facts.Add(new(CorpText.FactLpStore,  r.LpOffers > 0 ? string.Format(CorpText.FactLpOffers, r.LpOffers) : CorpText.FactLpStoreNone));
                facts.Add(new(CorpText.FactYourLp,   r.LpHeld   > 0 ? $"{r.LpHeld:N0}" : "—"));
                facts.Add(new(CorpText.FactIskPerLp, r.IskPerLp > 0 ? r.IskPerLp.ToString("N0") : "—"));

                if (p is { Url.Length: > 0 }) facts.Add(new(CorpText.FactWebsite, p.Url, Url: p.Url));

                // The Description tab shows itself as soon as there is one to show.
                return new EntityDetail(id, r.Name,
                    CorpText.SubtitleNpcCorp + (r.Faction.Length > 0 ? " · " + faction : ""),
                    about, facts, url);
            }

            default:
            {
                var r = (await db.Database.SqlQueryRaw<FactionDetailRaw>("""
                    SELECT f."Name", f."Description",
                           COALESCE(mc."Name",'') AS "MilitiaCorp",
                           COALESCE(ss."Name",'') AS "HomeSystem",
                           (SELECT COUNT(*) FROM "SdeNpcCorporations" n WHERE n."FactionId" = f."FactionId") AS "Corporations",
                           COALESCE(f."MilitiaCorporationId", 0) AS "MilitiaCorpId",
                           COALESCE(f."SolarSystemId", 0) AS "HomeSystemId"
                    FROM "SdeFactions" f
                    LEFT JOIN "SdeNpcCorporations" mc ON mc."CorporationId" = f."MilitiaCorporationId"
                    LEFT JOIN "SdeSolarSystems"    ss ON ss."SolarSystemId" = f."SolarSystemId"
                    WHERE f."FactionId" = @id
                    """, AppDb.Param("@id", id)).ToListAsync(ct)).FirstOrDefault();
                if (r is null) return null;

                // The description in the interface language, where the SDE has one.
                var description = await SdeTexts.GetAsync(SdeTextKind.FactionDescription, id, r.Description, ct);

                return new EntityDetail(id, r.Name, CorpText.SubtitleFaction, description,
                    [
                        new(CorpText.FactFactionId,    id.ToString("N0")),
                        new(CorpText.FactMilitiaCorp,  r.MilitiaCorp.Length > 0 ? SdeNames.NpcCorporation(r.MilitiaCorpId, r.MilitiaCorp) : "—",
                            r.MilitiaCorpId > 0 ? EntityKind.NpcCorp : null, r.MilitiaCorpId),
                        new(CorpText.FactHomeSystem,   SdeNames.SolarSystem(r.HomeSystemId, r.HomeSystem), SystemId: r.HomeSystemId),
                        new(CorpText.FactCorporations, r.Corporations.ToString("N0")),
                    ], url);
            }

            case EntityKind.Station:
            {
                var r = (await db.Database.SqlQueryRaw<StationDetailRaw>("""
                    SELECT s."Name",
                           COALESCE(ss."Name",'')  AS "System",
                           COALESCE(rg."Name",'')  AS "Region",
                           COALESCE(cn."Name",'')  AS "Constellation",
                           COALESCE(n."Name",'')   AS "Corporation",
                           COALESCE(f."Name",'')   AS "Faction",
                           COALESCE(ty."Name",'')  AS "StationType",
                           s."SolarSystemId", s."RegionId", s."ConstellationId",
                           COALESCE(s."CorporationId", 0) AS "CorporationId",
                           COALESCE(f."FactionId", 0)     AS "FactionId",
                           COALESCE(s."StationTypeId", 0) AS "StationTypeId",
                           s."Security", s."ReprocessingEfficiency", s."ReprocessingTax",
                           (SELECT COUNT(*) FROM "SdeAgents" a WHERE a."LocationId" = s."StationId") AS "Agents"
                    FROM "SdeStations" s
                    LEFT JOIN "SdeSolarSystems"    ss ON ss."SolarSystemId"   = s."SolarSystemId"
                    LEFT JOIN "SdeConstellations"  cn ON cn."ConstellationId" = s."ConstellationId"
                    LEFT JOIN "SdeRegions"         rg ON rg."RegionId"        = s."RegionId"
                    LEFT JOIN "SdeNpcCorporations" n  ON n."CorporationId"    = s."CorporationId"
                    LEFT JOIN "SdeFactions"        f  ON f."FactionId"        = n."FactionId"
                    LEFT JOIN "SdeTypes"           ty ON ty."TypeId"          = s."StationTypeId"
                    WHERE s."StationId" = @id
                    """, AppDb.Param("@id", id)).ToListAsync(ct)).FirstOrDefault();
                if (r is null) return null;

                // A station has no portrait, but its hull does — and the render is how you
                // recognise a station in the client.
                var stationImg = r.StationTypeId > 0
                    ? $"https://images.evetech.net/types/{r.StationTypeId}/render?size=128"
                    : null;

                // Everything about the station in the interface language. Its own name is English
                // here, as every entity's is, and the tab shows it through ShownName.
                return new EntityDetail(id, r.Name, CorpText.SubtitleNpcStation, "",
                    [
                        new(CorpText.FactStationId,     id.ToString("N0")),
                        new(CorpText.FactSystem,        SdeNames.SolarSystem(r.SolarSystemId, r.System), SystemId: r.SolarSystemId),
                        new(CorpText.FactConstellation, SdeNames.Constellation(r.ConstellationId, r.Constellation)),
                        new(CorpText.FactRegion,        SdeNames.Region(r.RegionId, r.Region), RegionId: r.RegionId),
                        new(CorpText.FactSecurity,      string.Format(CorpText.FactSecurityValue, SecurityColors.Text(r.Security), SecurityColors.TrueText(r.Security))),
                        new(CorpText.FactCorporation,   SdeNames.NpcCorporation(r.CorporationId, r.Corporation),
                            EntityKind.NpcCorp, r.CorporationId),
                        new(CorpText.FactFaction,       SdeNames.Faction(r.FactionId, r.Faction), EntityKind.Faction, r.FactionId),
                        new(CorpText.FactType,          SdeNames.Type(r.StationTypeId, r.StationType)),
                        new(CorpText.FactAgents,        r.Agents.ToString("N0")),
                        new(CorpText.FactReprocessing,  string.Format(CorpText.FactReprocessingValue, r.ReprocessingEfficiency * 100, r.ReprocessingTax * 100)),
                    ], stationImg);
            }
        }
    }

    // ── Kills and losses ─────────────────────────────────────────────────────

    /// <summary>
    /// Killmails the entity took part in, most recent first, labelled by which side it was
    /// on. Only meaningful for player entities — NPC corporations and factions do appear on
    /// killmails, but as the aggressor of record rather than as anyone you can look up.
    /// </summary>
    public async Task<List<EntityKillRow>> KillsAsync(EntityKind kind, long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var (attackerCol, victimCol) = kind switch
        {
            EntityKind.Pilot      => ("CharacterId",   "VictimCharId"),
            EntityKind.PlayerCorp => ("CorporationId", "VictimCorpId"),
            _                     => ("AllianceId",    "VictimAllianceId"),
        };

        var sql = $"""
            WITH involved AS (
                SELECT k."KillMailId", k."KillMailTime", k."SolarSystemId", k."VictimShipTypeId",
                       k."VictimCharId", 'Kill' AS "Role"
                FROM "KillMailDetails" k
                WHERE EXISTS (SELECT 1 FROM "KillMailAttackers" a
                              WHERE a."KillMailId" = k."KillMailId" AND a."{attackerCol}" = @id)
                UNION
                SELECT k."KillMailId", k."KillMailTime", k."SolarSystemId", k."VictimShipTypeId",
                       k."VictimCharId", 'Loss' AS "Role"
                FROM "KillMailDetails" k
                WHERE k."{victimCol}" = @id)
            SELECT i."KillMailId",
                   substr(CAST(i."KillMailTime" AS TEXT), 1, 16)        AS "When",
                   COALESCE(ss."Name", '')                AS "System",
                   COALESCE(t."Name", '')                 AS "Ship",
                   COALESCE(u."Name", '')                 AS "Counterparty",
                   i."Role"
            FROM involved i
            LEFT JOIN "SdeSolarSystems" ss ON ss."SolarSystemId" = i."SolarSystemId"
            LEFT JOIN "SdeTypes"        t  ON t."TypeId"         = i."VictimShipTypeId"
            LEFT JOIN "UniverseNames"   u  ON u."EntityId"       = i."VictimCharId"
            ORDER BY i."KillMailTime" DESC
            LIMIT @lim
            """;

        return await db.Database.SqlQueryRaw<EntityKillRow>(sql,
            AppDb.Param("@id",  id),
            AppDb.Param("@lim", MaxDetailRows)).ToListAsync(ct);
    }

    // ── Intel ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Intel-channel sightings of a pilot. Populated by the chat log parser, so this stays
    /// empty until intel channels are configured and messages have been imported.
    /// </summary>
    public async Task<List<IntelSightingRow>> IntelAsync(long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var rows = await db.Database.SqlQueryRaw<IntelRaw>("""
            SELECT substr(r."ReportedAt", 1, 16) AS "When",
                   r."SystemId",
                   r."SystemName"                AS "System",
                   r."ChannelName"               AS "Channel",
                   COALESCE(c."ShipTypeId", 0)   AS "ShipTypeId",
                   COALESCE(c."ShipName", '')    AS "Ship",
                   r."ReporterName"              AS "Reporter"
            FROM "IntelReportCharacters" c
            JOIN "IntelReports" r ON r."Id" = c."IntelReportId"
            WHERE c."CharacterId" = @id AND r."Kind" = 0
            ORDER BY r."ReportedAt" DESC
            LIMIT @lim
            """,
            AppDb.Param("@id",  characterId),
            AppDb.Param("@lim", MaxDetailRows)).ToListAsync(ct);

        // The system and the hull in the interface language, where the parser recognised them;
        // otherwise the words the reporter typed. The channel as the Intel tool names it.
        var labels = rows.Count == 0 ? EveConsole.Services.Intel.IntelChannelLabels.Empty
            : await EveConsole.Services.Intel.IntelChannelLabels.ReadOrEmptyAsync(db, ct);
        return [.. rows.Select(r => new IntelSightingRow(
            r.When, SdeNames.SolarSystem(r.SystemId, r.System), labels.Label(r.Channel),
            SdeNames.Type(r.ShipTypeId, r.Ship), r.Reporter))];
    }

    private sealed record IntelRaw(string When, int SystemId, string System, string Channel,
                                   int ShipTypeId, string Ship, string Reporter);

    /// <summary>
    /// Where intel last placed a pilot, from any source (a report, a pasted Local, a kill), with the
    /// system's name; null when intel never saw them.
    /// </summary>
    public async Task<(IntelLastSeen Row, string System)?> LastSeenAsync(long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await EveConsole.Services.Intel.IntelPilotSearch.OneAsync(db, characterId, ct);
        if (row is null || row.SystemId <= 0) return null;
        var english = await db.SdeSolarSystems.AsNoTracking().Where(s => s.SolarSystemId == row.SystemId)
            .Select(s => s.Name).FirstOrDefaultAsync(ct);
        return (row, SdeNames.SolarSystem(row.SystemId, english ?? row.SystemId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    // Raw row shapes — property names match the SELECT aliases.
    private record PilotDetailRaw(string Name, int IsOurs, string LastSeen);
    private record GroupDetailRaw(string Name, int IsOurs);
    private record AgentDetailRaw(string Name, int Level, bool IsLocator, string AgentType,
                                  string Division, long DivisionId, string Corporation, string Station, string Faction,
                                  long CorporationId, long FactionId, long StationId);
    private record NpcCorpDetailRaw(string Name, string Faction, int Stations, int Agents,
                                    int LpOffers, int LpHeld, double IskPerLp, long FactionId,
                                    string Ticker, string Description, long StationId, string HqName,
                                    double TaxRate, double MinSecurity, int JoinStanding);
    private record FactionDetailRaw(string Name, string Description, string MilitiaCorp,
                                    string HomeSystem, int Corporations, long MilitiaCorpId,
                                    int HomeSystemId);

    private record StationDetailRaw(string Name, string System, string Region, string Constellation,
                                    string Corporation, string Faction, string StationType,
                                    int SolarSystemId, int RegionId, int ConstellationId, long CorporationId, long FactionId,
                                    int StationTypeId, double Security,
                                    double ReprocessingEfficiency, double ReprocessingTax, int Agents);

    private static string Pretty(string iso) =>
        DateTimeOffset.TryParse(iso, out var d) ? d.ToLocalTime().ToString(CommonText.DateTimeFull) : "—";
}
