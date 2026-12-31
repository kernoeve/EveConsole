using System.Globalization;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;

namespace EveConsole.Services;

/// <summary>Which jobs the Industry Browser lists. A part that is null or empty leaves nothing out.</summary>
/// <param name="Activity">The query's own name for an activity, such as "Manufacturing".</param>
/// <param name="Status">ESI's word, such as "active".</param>
/// <param name="Search">Part of the blueprint's or the product's name, in English or as the screen shows it.</param>
/// <param name="StartedThru">The last day, itself included.</param>
public sealed record IndustryJobFilter(
    string? Activity, string? Status, string? Search, DateTimeOffset? StartedFrom, DateTimeOffset? StartedThru, string? Owner)
{
    /// <summary>Only these jobs, each once; null for all.</summary>
    public IReadOnlySet<long>? JobIds { get; init; }

    /// <summary>Only those not delivered or called off yet.</summary>
    public bool OpenOnly { get; init; }
}

/// <summary>What the jobs not delivered yet come to.</summary>
/// <param name="Running">Those with time left, paused ones too.</param>
/// <param name="Ready">Those done and waiting to be delivered.</param>
/// <param name="Value">What all of them make, as assets are valued.</param>
/// <param name="Next">When the next running one is done; null for none running.</param>
public sealed record OpenJobs(int Running, int Ready, double Value, DateTimeOffset? Next);

/// <summary>What the Industry Browser lists: every job of the user's characters and corporations, with what it makes and is worth.</summary>
public sealed class IndustryJobBrowser(EsiClient esi)
{
    /// <summary>
    /// The jobs, the ones running first. Each is its values by the query's column names, as the database gave them:
    /// how they read is the screen's.
    /// </summary>
    public async Task<List<Dictionary<string, object?>>> FindAsync(IndustryJobFilter filter, CancellationToken ct = default)
    {
        if (filter.JobIds is { Count: 0 }) return [];
        var conds = new List<string>();
        // Written into the statement: they are numbers the app produced.
        if (filter.JobIds is { } only)
            conds.Add($"Base.\"Job Id\" IN ({string.Join(",", only.Select(id => id.ToString(CultureInfo.InvariantCulture)))})");
        if (filter.OpenOnly)
            conds.Add("Base.\"Status\" IN ('active', 'paused', 'ready')");
        if (!string.IsNullOrEmpty(filter.Activity))
            conds.Add("Base.\"Activity\" = @activity");
        if (!string.IsNullOrEmpty(filter.Status))
            conds.Add("Base.\"Status\" = @status");
        if (!string.IsNullOrEmpty(filter.Search))
        {
            // ⚠️ QUOTED, like every other condition here. These are quoted aliases in the select
            // list, and PostgreSQL folds an unquoted Blueprint to "blueprint", which does not
            // exist — the query threw and the grid kept whatever it was already showing, which
            // looks exactly like a filter that does nothing. SQLite matched it case-insensitively
            // and hid the bug.
            //
            // ⚠️ LOWER on both sides too: PostgreSQL LIKE is case-SENSITIVE where SQLite is not,
            // so "isotropic" would still have missed "Isotropic Neofullerene".
            //
            // The columns are English. A name typed as the grid shows it, in the interface
            // language, finds its types by id instead — written into the statement, as they are
            // numbers the app produced rather than anything typed.
            var shown = SdeNames.Find(SdeNameKind.Type, filter.Search);
            var ids   = string.Join(",", shown.Select(id => id.ToString(CultureInfo.InvariantCulture)));
            var byId  = shown.Count > 0
                ? $" OR Base.\"Blueprint Type Id\" IN ({ids}) OR Base.\"Product Type Id\" IN ({ids})"
                : "";
            conds.Add($"(LOWER(Base.\"Blueprint\") LIKE LOWER(@search) OR LOWER(Base.\"Product\") LIKE LOWER(@search){byId})");
        }
        // ⚠️ Every column named through Base. These go into a query that joins Base to four other
        // tables, and a bare name there is one column added to any of them away from "ambiguous".
        if (filter.StartedFrom.HasValue)
            conds.Add("Base.\"Start Date\" >= @startedFrom");
        if (filter.StartedThru.HasValue)
            conds.Add("Base.\"Start Date\" < @startedThru");
        if (!string.IsNullOrEmpty(filter.Owner))
            conds.Add("Base.\"Owner\" = @owner");

        var where = conds.Count > 0 ? "WHERE " + string.Join(" AND ", conds) : "";

        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.Command(BuildSql(where));

        if (!string.IsNullOrEmpty(filter.Activity))
            cmd.AddWithValue("@activity", filter.Activity);
        if (!string.IsNullOrEmpty(filter.Status))
            cmd.AddWithValue("@status", filter.Status);
        if (!string.IsNullOrEmpty(filter.Search))
            cmd.AddWithValue("@search", $"%{filter.Search}%");
        // ⚠️ A timestamp on PostgreSQL, text on SQLite. The column is timestamptz there, and a text
        // parameter against it fails outright ("operator does not exist: timestamp with time zone
        // >= text") — the date filters never worked on PostgreSQL. SQLite stores the date as text,
        // which is what it is compared with.
        object When(DateTimeOffset d) => DbEngine.IsPostgres ? d.ToUniversalTime() : d.UtcDateTime.ToString("O");
        if (filter.StartedFrom.HasValue)
            cmd.AddWithValue("@startedFrom", When(filter.StartedFrom.Value));
        if (filter.StartedThru.HasValue)
            cmd.AddWithValue("@startedThru", When(filter.StartedThru.Value.AddDays(1)));
        if (!string.IsNullOrEmpty(filter.Owner))
            cmd.AddWithValue("@owner", filter.Owner);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var jobs = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var job = new Dictionary<string, object?>(reader.FieldCount);
            for (var i = 0; i < reader.FieldCount; i++)
                job[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            jobs.Add(job);
        }
        return filter.JobIds is null ? jobs : [.. jobs.DistinctBy(j => Convert.ToInt64(j["Job Id"], CultureInfo.InvariantCulture))];
    }

    /// <summary>Every open job added up, whoever's and whatever is listed.</summary>
    public async Task<OpenJobs> OpenAsync(CancellationToken ct = default)
    {
        int running = 0, ready = 0;
        double value = 0;
        DateTimeOffset? next = null;
        // A name joined twice gives a job two lines.
        foreach (var job in (await FindAsync(new(null, null, null, null, null, null) { OpenOnly = true }, ct).ConfigureAwait(false))
                 .DistinctBy(j => Convert.ToInt64(j["Job Id"], CultureInfo.InvariantCulture)))
        {
            if (job["Market Value"] is { } worth) value += Convert.ToDouble(worth, CultureInfo.InvariantCulture);
            // ⚠️ Text on SQLite, a timestamp on PostgreSQL.
            DateTimeOffset? end = job["End Date"] switch
            {
                DateTimeOffset o => o,
                DateTime d       => new DateTimeOffset(DateTime.SpecifyKind(d, d.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : d.Kind)),
                { } v when DateTimeOffset.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) => at,
                _                => null,
            };
            // The game goes on calling a job active after its time is up, until somebody looks.
            if (job["Status"] is "ready" || end <= AppClock.UtcNow) { ready++; continue; }
            running++;
            if (job["Status"] is "active" && (next is null || end < next)) next = end;
        }
        return new OpenJobs(running, ready, value, next);
    }

    /// <summary>The name of everyone who has a job, sorted.</summary>
    public async Task<List<string>> OwnersAsync(CancellationToken ct = default)
    {
        await using var conn = AppDb.Connect();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.Command("""
            SELECT DISTINCT COALESCE(ch."Name", co."Name", CAST(j."OwnerId" AS TEXT)) AS Owner
            FROM "EsiIndustryJobs" j
            LEFT JOIN "Characters"   ch ON ch."Id" = j."OwnerId" AND j."OwnerType" = 'character'
            LEFT JOIN "Corporations" co ON co."Id"  = j."OwnerId" AND j."OwnerType" = 'corporation'
            ORDER BY Owner
            """);

        var owners = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            if (!reader.IsDBNull(0) && reader.GetString(0) is { Length: > 0 } name) owners.Add(name);
        return owners;
    }

    /// <summary>
    /// Asks ESI for the names of <paramref name="ids"/> not known yet and keeps them. True when any was new, so the
    /// list is worth reading again. One that cannot be had stays a number on the screen.
    /// </summary>
    public async Task<bool> EnsureNamesAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        var unknown = new List<long>();
        await using (var conn = AppDb.Connect())
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            foreach (var id in ids.Distinct())
            {
                await using var known = conn.Command("SELECT 1 FROM \"UniverseNames\" WHERE \"EntityId\"=@id LIMIT 1");
                known.AddWithValue("@id", id);
                if (await known.ExecuteScalarAsync(ct).ConfigureAwait(false) is null) unknown.Add(id);
            }
        }

        var anyStored = false;
        foreach (var batch in unknown.Chunk(1000))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // The list waits for this, so not for long.
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
                patience.CancelAfter(TimeSpan.FromSeconds(15));
                var names = await esi.GetNamesAsync(batch, patience.Token).ConfigureAwait(false);
                if (names.Count == 0) continue;

                await using var conn = AppDb.Connect();
                await conn.OpenAsync(ct).ConfigureAwait(false);
                await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
                foreach (var n in names)
                {
                    await using var ins = conn.Command("""
                        INSERT INTO "UniverseNames" ("EntityId", "Name", "Category")
                        VALUES (@id, @name, @cat)
                        ON CONFLICT ("EntityId") DO UPDATE SET
                            "Name"     = excluded."Name",
                            "Category" = excluded."Category"
                        """, tx);
                    ins.AddWithValue("@id",   n.Id);
                    ins.AddWithValue("@name", n.Name);
                    ins.AddWithValue("@cat",  n.Category);
                    await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                await tx.CommitAsync(ct).ConfigureAwait(false);
                anyStored = true;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // ESI out of reach, or one bad id among them, which fails them all: the numbers show instead.
            }
        }
        return anyStored;
    }

    private static string BuildSql(string where) => $"""
        WITH Base AS (
            SELECT
                j."JobId"                                                                       AS "Job Id",
                CASE j."ActivityId"
                    WHEN 1  THEN 'Manufacturing'
                    WHEN 3  THEN 'TE Research'
                    WHEN 4  THEN 'ME Research'
                    WHEN 5  THEN 'Copying'
                    WHEN 7  THEN 'Reverse Eng.'
                    WHEN 8  THEN 'Invention'
                    WHEN 9  THEN 'Reactions'
                    WHEN 11 THEN 'Reactions'
                    ELSE CAST(j."ActivityId" AS TEXT)
                END                                                                           AS "Activity",
                COALESCE(bp."Name", CAST(j."BlueprintTypeId" AS TEXT))                           AS "Blueprint",
                COALESCE(prod."Name", un_prod."Name", CAST(j."ProductTypeId" AS TEXT), '')         AS "Product",
                j."Runs"                                                                        AS "Runs",
                j."LicensedRuns"                                                                AS "Max Runs",
                j."SuccessfulRuns"                                                              AS "Successful Runs",
                -- Items produced = qty per run × runs (from SDE blueprint products)
                CASE
                    WHEN j."ActivityId" IN (1, 9, 11) THEN
                        COALESCE((
                            SELECT p2."Quantity" FROM "SdeBlueprintProducts" p2
                            WHERE p2."TypeId" = j."BlueprintTypeId"
                              AND p2."Activity" = CASE j."ActivityId"
                                  WHEN 1  THEN 'manufacturing'
                                  WHEN 9  THEN 'reaction'
                                  WHEN 11 THEN 'reaction'
                              END
                              AND (j."ProductTypeId" IS NULL OR p2."ProductTypeId" = j."ProductTypeId")
                            LIMIT 1
                        ), 1) * j."Runs"
                    WHEN j."ActivityId" IN (5, 8) THEN j."Runs"
                    ELSE NULL
                END                                                                           AS "Items Produced",
                COALESCE(NULLIF(sn."Name", ''), st."Name", CAST(j."FacilityId" AS TEXT))          AS "Facility",
                COALESCE(ss_st."Name", ss_sn."Name")                                             AS "Solar System",
                ROUND(CAST(COALESCE(ss_st."Security", ss_sn."Security", 0.0) AS NUMERIC), 1)                     AS "Security",
                COALESCE(r_st."Name",  r_sn."Name")                                              AS "Region",
                COALESCE(ch_inst."Name", un_inst."Name", CAST(j."InstallerId" AS TEXT))            AS "Installer",
                COALESCE(ch_own."Name", co."Name", CAST(j."OwnerId" AS TEXT))                      AS "Owner",
                j."Cost"                                                                        AS "Cost",
                j."Status"                                                                      AS "Status",
                j."StartDate"                                                                   AS "Start Date",
                j."EndDate"                                                                     AS "End Date",
                j."EndDate"                                                                     AS "End Date Raw",
                j."StartDate"                                                                   AS "Start Date Raw",
                j."CompletedDate"                                                               AS "Completed Date",
                j."StartDate"                                                                   AS "Created",
                -- Actual completion if delivered, otherwise the projected end date (active jobs)
                COALESCE(j."CompletedDate", j."EndDate")                                           AS "Completed",
                -- Hidden: detail panel only
                j."BlueprintTypeId"                                                             AS "Blueprint Type Id",
                COALESCE(j."ProductTypeId", 0)                                                 AS "Product Type Id",
                COALESCE(st."StationTypeId", cs."TypeId")                                        AS "Facility Type Id",
                COALESCE(bl."MaterialEfficiency", 0)                                           AS "ME",
                COALESCE(bl."TimeEfficiency", 0)                                               AS "TE",
                -- Started with a copy: the print's own row says so (ESI's quantity -2) for as long
                -- as the job holds it, which is every live job. Invention takes nothing else. A
                -- finished job whose copy was used up has no row left to ask, and reads as an
                -- original, as before.
                CASE WHEN bl."Quantity" = -2 OR j."ActivityId" = 8 THEN 1 ELSE 0 END             AS "Blueprint Is Copy",
                COALESCE(ch_comp."Name", '')                                                   AS "Completed By",
                j."ActivityId"                                                                  AS "Activity Id",
                -- As text: the grid rounds a number to two places on SQLite, which turned 23.2% into
                -- 23.0% and could misread the decryptor a low chance points to.
                CAST(j."Probability" AS TEXT)                                                   AS "Probability",
                j."OwnerId"                                                                     AS "Owner Id",
                j."OwnerType"                                                                   AS "Owner Type",
                -- Hidden: what the names in the grid and the detail panel open.
                j."InstallerId"                                                                 AS "Installer Id",
                j."FacilityId"                                                                  AS "Facility Id",
                -- Only an NPC station is named by SdeStations, which is also what decides whether
                -- the facility link opens the entity browser or the Structure Browser.
                CASE WHEN st."StationId" IS NULL THEN 0 ELSE 1 END                              AS "Facility Is Station",
                COALESCE(ss_st."SolarSystemId", ss_sn."SolarSystemId", 0)                         AS "Solar System Id",
                COALESCE(r_st."RegionId", r_sn."RegionId", 0)                                     AS "Region Id"
            FROM "EsiIndustryJobs" j
            LEFT JOIN "Characters"       ch_inst  ON ch_inst."Id"        = j."InstallerId"
            LEFT JOIN "UniverseNames"    un_inst  ON un_inst."EntityId"   = j."InstallerId"
            LEFT JOIN "UniverseNames"    un_prod  ON un_prod."EntityId"   = j."ProductTypeId"
            LEFT JOIN "Characters"       ch_own   ON ch_own."Id"          = j."OwnerId"  AND j."OwnerType" = 'character'
            LEFT JOIN "Corporations"     co       ON co."Id"               = j."OwnerId"  AND j."OwnerType" = 'corporation'
            LEFT JOIN "SdeTypes"         bp       ON bp."TypeId"           = j."BlueprintTypeId"
            LEFT JOIN "SdeTypes"         prod     ON prod."TypeId"         = j."ProductTypeId"
            LEFT JOIN "SdeStations"      st       ON st."StationId"        = j."FacilityId"
            LEFT JOIN "EsiStructureNames" sn      ON sn."StructureId"      = j."FacilityId"
            LEFT JOIN "SdeSolarSystems"  ss_st    ON ss_st."SolarSystemId" = st."SolarSystemId"
            LEFT JOIN "SdeSolarSystems"  ss_sn    ON ss_sn."SolarSystemId" = sn."SolarSystemId"
            LEFT JOIN "SdeRegions"       r_st     ON r_st."RegionId"       = COALESCE(st."RegionId", ss_st."RegionId")
            LEFT JOIN "SdeRegions"       r_sn     ON r_sn."RegionId"       = ss_sn."RegionId"
            LEFT JOIN "EsiBlueprints"    bl       ON bl."ItemId"           = j."BlueprintId"
                                               AND bl."OwnerId"          = j."OwnerId"
                                               AND bl."OwnerType"        = j."OwnerType"
            LEFT JOIN "Characters"       ch_comp  ON ch_comp."Id"          = j."CompletedCharacterId"
            LEFT JOIN (SELECT DISTINCT "StructureId", "TypeId" FROM "EsiCorpStructures") cs
                                                ON cs."StructureId"      = j."FacilityId"
        )
        SELECT Base.*,
            CAST(bc."TotalCost" AS DOUBLE PRECISION) * Base."Items Produced"                          AS "Build Cost",
            -- Copying (5) / invention (8) output blueprint COPIES, valued from contracts (the
            -- ContractPrices effective price); everything else uses the market price of the product.
            CASE WHEN Base."Activity Id" IN (5, 8) THEN
                {ContractPricing.EffectivePriceSql} * Base."Items Produced"
            ELSE
                (CASE COALESCE(mds."AssetValuePriceType", 'Midpoint')
                    WHEN 'Buy'  THEN mp."BuyPrice"
                    WHEN 'Sell' THEN mp."SellPrice"
                    ELSE             mp."Midpoint"
                 END) * Base."Items Produced"
            END                                                                            AS "Market Value"
        FROM Base
        LEFT JOIN "BuildCosts"            bc  ON bc."TypeId" = Base."Product Type Id"
        LEFT JOIN "ContractPrices"        cp  ON cp."TypeId" = Base."Product Type Id"
        LEFT JOIN "MarketDefaultSettings" mds ON mds."Id" = 1
        LEFT JOIN "MarketItemPrices"      mp  ON mds."AssetValueConfigId" IS NOT NULL
                                             AND mp."ConfigId" = mds."AssetValueConfigId"
                                             AND mp."TypeId"   = Base."Product Type Id"
        {where}
        ORDER BY
            CASE WHEN Base."Status" IN ('active', 'paused') THEN 0
                 WHEN Base."Status" = 'ready'               THEN 1
                 ELSE 2 END,
            Base."End Date" ASC
        """;
}
