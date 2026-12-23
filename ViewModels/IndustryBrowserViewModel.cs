using System.Data.Common;
using EveConsole.Data;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;
using EveConsole.Services;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "The token source is cancelled and replaced on every load and holds no unmanaged resources; disposing it when a copy's tab closes could make a late binding update throw.")]
public class IndustryBrowserViewModel : ReactiveObject
{
    private readonly string _connectionString;
    private CancellationTokenSource _cts = new();
    private static readonly HttpClient _esiHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    // ── Display data ─────────────────────────────────────────────────────────

    private ObservableCollection<GridRow> _rows = [];
    public  ObservableCollection<GridRow> Rows
    {
        get => _rows;
        private set => this.RaiseAndSetIfChanged(ref _rows, value);
    }

    private GridRow? _selectedRow;
    public  GridRow? SelectedRow
    {
        get => _selectedRow;
        set => this.RaiseAndSetIfChanged(ref _selectedRow, value);
    }

    private string _statusText = "";
    public  string StatusText
    {
        get => _statusText;
        private set => this.RaiseAndSetIfChanged(ref _statusText, value);
    }

    /// <summary>The owner filter's first entry. Its value is empty — no owner to match — so no
    /// owner's name is ever mistaken for it.</summary>
    private static readonly Choice<string> AllOwners = new("", IndustryText.OwnerAll);

    /// <summary>The owner filter: every owner, then each owner with jobs, whose name is both its
    /// value and its label.</summary>
    private List<Choice<string>> _ownerOptions = [AllOwners];
    public  List<Choice<string>> OwnerOptions
    {
        get => _ownerOptions;
        private set => this.RaiseAndSetIfChanged(ref _ownerOptions, value);
    }

    // ── Column definitions ────────────────────────────────────────────────────

    /// <summary>
    /// The grid's columns, by the names the rows are keyed on — the query's aliases, which stay
    /// English. What a header says comes from <see cref="ColumnLabel"/>.
    /// </summary>
    public static readonly string[] DisplayColumns =
    [
        ColStatusLabel, "Time Remaining", "Activity", "Product", "Runs", "Successful Runs",
        "Items Produced", "Build Cost", "Market Value", "Facility", "Note", "Installer", "Owner",
        "Created", "Completed",
    ];

    /// <summary>
    /// A job's status as the grid and the detail panel show it.
    ///
    /// <para>⚠️ Beside "Status", not in place of it. "Status" keeps ESI's own word, capitalised,
    /// because the time-remaining countdown (Views/GridHelpers), the sort and the active count
    /// all read that column and compare it — a translated word there would match none of them.</para>
    /// </summary>
    public const string ColStatusLabel = "Status Label";

    /// <summary>The header a column shows. The column's own name is the key its rows use, so it
    /// is never displayed as it is.</summary>
    public static string ColumnLabel(string column) => column switch
    {
        ColStatusLabel    => IndustryText.Status,
        "Time Remaining"  => IndustryText.ColTimeRemaining,
        "Activity"        => IndustryText.Activity,
        "Product"         => IndustryText.ColProduct,
        "Runs"            => IndustryText.Runs,
        "Successful Runs" => IndustryText.ColSuccessfulRuns,
        "Items Produced"  => IndustryText.ColItemsProduced,
        "Build Cost"      => IndustryText.ColBuildCost,
        "Market Value"    => IndustryText.ColMarketValue,
        "Facility"        => IndustryText.ColFacility,
        ColNote           => IndustryText.ColNote,
        "Installer"       => IndustryText.Installer,
        "Owner"           => IndustryText.Owner,
        "Created"         => IndustryText.ColCreated,
        "Completed"       => IndustryText.ColCompleted,
        _                 => column,
    };

    /// <summary>
    /// Columns read by magnitude rather than by name, and so right-justified.
    ///
    /// <para>⚠️ Time Remaining is NOT one of them, though it is a number. It is read against the
    /// rows above and below to see what finishes first, and a duration is already ordered by its
    /// leading digit — pushed right it separates from the status word it qualifies.</para>
    /// </summary>
    public static readonly HashSet<string> NumericColumns =
    [
        "Runs", "Successful Runs", "Items Produced", "Build Cost", "Market Value",
    ];

    /// <summary>Populated after the query from IndyFacilityCheckService — see
    /// ApplyFacilityRigNotesAsync.</summary>
    public const string ColNote = "Note";

    // Hidden detail-panel accessors
    public const string ColBlueprintTypeId  = "Blueprint Type Id";
    public const string ColProductTypeId    = "Product Type Id";
    public const string ColFacilityTypeId   = "Facility Type Id";
    public const string ColME               = "ME";
    public const string ColTE               = "TE";
    public const string ColCompletedBy      = "Completed By";
    public const string ColActivityId       = "Activity Id";
    /// <summary>1 when the job was started with a copy, else 0. See the query.</summary>
    public const string ColBlueprintIsCopy  = "Blueprint Is Copy";

    // What each name on a row opens. Hidden like the ids above — the grid never shows these,
    // they exist so the visible text can be a link.
    public const string ColOwnerId          = "Owner Id";
    public const string ColOwnerType        = "Owner Type";
    public const string ColInstallerId      = "Installer Id";
    public const string ColFacilityId       = "Facility Id";
    public const string ColFacilityIsStation = "Facility Is Station";
    public const string ColSolarSystemId    = "Solar System Id";
    public const string ColRegionId         = "Region Id";

    // ── Filter options ────────────────────────────────────────────────────────

    /// <summary>
    /// The activity filter. A value is the name the query gives an activity, which the filter
    /// compares, and one of the values the agent's set_industry_filter tool is told it may use —
    /// so the values stay English and only the labels are looked up. The grid's Activity column
    /// shows the same labels.
    /// </summary>
    public static readonly IReadOnlyList<Choice<string>> ActivityOptions =
    [
        new("All Activities", IndustryText.ActivityAll),
        new("Manufacturing",  IndustryText.ActivityManufacturing),
        new("TE Research",    IndustryText.ActivityTeResearch),
        new("ME Research",    IndustryText.ActivityMeResearch),
        new("Copying",        IndustryText.ActivityCopying),
        new("Invention",      IndustryText.ActivityInvention),
        new("Reverse Eng.",   IndustryText.ActivityReverseEngineering),
        new("Reactions",      IndustryText.ActivityReactions),
    ];

    /// <summary>The status filter. A value is ESI's status word, as stored and as the agent's
    /// tool names it; only the label is looked up.</summary>
    public static readonly IReadOnlyList<Choice<string>> StatusOptions =
    [
        new("All Statuses", IndustryText.StatusFilterAll),
        new("active",       IndustryText.StatusFilterActive),
        new("paused",       IndustryText.StatusFilterPaused),
        new("ready",        IndustryText.StatusFilterReady),
        new("delivered",    IndustryText.StatusFilterDelivered),
        new("cancelled",    IndustryText.StatusFilterCancelled),
        new("reverted",     IndustryText.StatusFilterReverted),
    ];

    /// <summary>An activity as the grid shows it, from the name the query gives it. An activity
    /// the query has no name for arrives as its number and is shown as that.</summary>
    private static string ActivityLabel(string activity) =>
        ActivityOptions.FirstOrDefault(o => o.Value == activity)?.Label ?? activity;

    /// <summary>A job status as the grid shows it, from ESI's word. One this does not know is
    /// shown as ESI's word, capitalised.</summary>
    private static string JobStatusLabel(string status) => status switch
    {
        "active"    => IndustryText.JobStatusActive,
        "paused"    => IndustryText.JobStatusPaused,
        "ready"     => IndustryText.JobStatusReady,
        "delivered" => IndustryText.JobStatusDelivered,
        "cancelled" => IndustryText.JobStatusCancelled,
        "reverted"  => IndustryText.JobStatusReverted,
        ""          => "",
        _           => char.ToUpper(status[0]) + status[1..],
    };

    /// <summary>Optional so the designer and any bare construction still work; the
    /// Note column simply stays empty without it.</summary>
    private readonly IndyFacilityCheckService? _facilityCheck;

    /// <summary>Optional the same way: an invention job then simply shows no output levels.</summary>
    private readonly Services.Worklist.InventionService? _invention;

    public IndustryBrowserViewModel(string connectionString,
                                    IndyFacilityCheckService? facilityCheck = null,
                                    Services.Worklist.InventionService? invention = null)
    {
        _connectionString = connectionString;
        _facilityCheck    = facilityCheck;
        _invention        = invention;
        EnsureSchema();
    }

    /// <summary>The copy an invention row's job makes on success, or null if it cannot be known.</summary>
    public async Task<Services.Worklist.InventedPrint?> InventedPrintAsync(GridRow row)
    {
        if (_invention is null
            || !NumberText.TryParse(row[ColProductTypeId], out long invented) || invented <= 0
            || !NumberText.TryParse(row[ColInstallerId], out long installer)
            || !double.TryParse(row["Probability"], System.Globalization.NumberStyles.Any,
                                System.Globalization.CultureInfo.InvariantCulture, out var chance))
            return null;

        try { return await _invention.OutcomeOfJobAsync((int)invented, installer, chance, CancellationToken.None); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }   // a label beside a job, not worth failing the panel for
    }

    // ── Load ──────────────────────────────────────────────────────────────────

    public Task LoadAsync() => QueryAsync(null, "active", null, null, null, null);

    public Task ApplyFiltersAsync(string? activity, string? status, string? search,
                                  DateTimeOffset? startedFrom, DateTimeOffset? startedThru,
                                  string? owner)
        => QueryAsync(activity, status, search, startedFrom, startedThru, owner);

    // Called by the agent — fuzzy-matches inputs against known option lists.
    public Task ApplyAgentFilterAsync(string? activity, string? status, string? search, string? owner)
    {
        // Resolve activity: find best match in ActivityOptions (or null = All). Matched on the
        // values, which are the English words the agent is given — never on the labels.
        var resolvedActivity = activity is null ? null
            : ActivityOptions.Select(o => o.Value).FirstOrDefault(a =>
                  a.Contains(activity, StringComparison.OrdinalIgnoreCase)
                  || activity.Contains(a, StringComparison.OrdinalIgnoreCase));

        // Resolve status: find best match in StatusOptions (or null = All Statuses)
        var resolvedStatus = status is null ? null
            : StatusOptions.Select(o => o.Value).FirstOrDefault(s =>
                  s.Equals(status, StringComparison.OrdinalIgnoreCase)
                  || s.Contains(status, StringComparison.OrdinalIgnoreCase));

        // Resolve owner: find best match in OwnerOptions (exact names from DB)
        string? resolvedOwner = null;
        if (!string.IsNullOrEmpty(owner))
        {
            resolvedOwner = _ownerOptions.Select(o => o.Value).FirstOrDefault(o =>
                o.Length > 0 && o.Contains(owner, StringComparison.OrdinalIgnoreCase));
        }

        return QueryAsync(resolvedActivity, resolvedStatus, search, null, null, resolvedOwner);
    }

    private async Task QueryAsync(string? activity, string? status, string? search,
                                  DateTimeOffset? startedFrom, DateTimeOffset? startedThru,
                                  string? owner)
    {
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        StatusText = CommonText.Loading;

        try
        {
            // The rows carry their SDE names in the interface language, and the search finds
            // those as well as the English, so both wait for the names — once, the first time.
            await SdeNames.EnsureLoadedAsync(ct);

            var (rows, unresolvedIds) = await Task.Run(
                () => RunQuery(activity, status, search, startedFrom, startedThru, owner, ct), ct);

            // Resolve unknown names (installers + product types) via ESI /universe/names/
            if (unresolvedIds.Count > 0)
            {
                bool anyNew = await EnsureInstallerNamesAsync(unresolvedIds, ct);
                if (anyNew && !ct.IsCancellationRequested)
                    (rows, _) = await Task.Run(
                        () => RunQuery(activity, status, search, startedFrom, startedThru, owner, ct), ct);
            }

            if (ct.IsCancellationRequested) return;

            var ownerOpts = await Task.Run(() => LoadOwnerOptions(), ct);

            await ApplyFacilityRigNotesAsync(rows, ct);

            Dispatcher.UIThread.Post(() =>
            {
                Rows        = new ObservableCollection<GridRow>(rows);
                OwnerOptions = ownerOpts;
                var active  = rows.Count(r => r["Status"] is "Active" or "Paused" or "Ready");
                StatusText  = Plurals.Format(IndustryText.ResourceManager, nameof(IndustryText.JobsCountOther), rows.Count) +
                              (active > 0 ? "  ·  " + string.Format(IndustryText.JobsActiveCount, active) : "");
            });
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Fill the Note column for jobs whose facility gives them no rig bonus, and flag
    /// those rows so the grid paints them orange.
    ///
    /// Only says anything where the facility is linked to an Indy Parks structure.
    /// Unlinked facilities have unknown rigs — ESI cannot report a structure's
    /// fittings — so they are left blank rather than accused of being unrigged.
    /// </summary>
    private async Task ApplyFacilityRigNotesAsync(List<GridRow> rows, CancellationToken ct)
    {
        if (_facilityCheck is null || rows.Count == 0) return;

        try
        {
            var byJobId = new Dictionary<int, GridRow>();
            foreach (var r in rows)
                if (NumberText.TryParse(r["Job Id"], out long id) && id is >= int.MinValue and <= int.MaxValue)
                    byJobId[(int)id] = r;

            if (byJobId.Count == 0) return;

            var checks = await _facilityCheck.CheckAsync(byJobId.Keys.ToList(), ct);

            foreach (var (jobId, result) in checks)
            {
                if (result.Verdict != FacilityRigVerdict.NotRigged) continue;
                if (!byJobId.TryGetValue(jobId, out var row))        continue;

                row.Set(ColNote, result.Note);
                row.Set(GridWarningColumn, "1");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // A rig note is decoration on a jobs list; failing to compute one must not
            // take the grid down with it.
        }
    }

    /// <summary>Mirrors Views/GridHelpers.GridWarning.ColumnName, which is internal to
    /// the view layer.</summary>
    private const string GridWarningColumn = "Row Warning";

    private (List<GridRow>, List<long>) RunQuery(
        string? activity, string? status, string? search,
        DateTimeOffset? startedFrom, DateTimeOffset? startedThru, string? owner,
        CancellationToken ct)
    {
        var conds = new List<string>();
        if (!string.IsNullOrEmpty(activity) && activity != "All Activities")
            conds.Add("Base.\"Activity\" = @activity");
        if (!string.IsNullOrEmpty(status) && status != "All Statuses")
            conds.Add("Base.\"Status\" = @status");
        if (!string.IsNullOrEmpty(search))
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
            var shown = SdeNames.Find(Models.SdeNameKind.Type, search);
            var ids   = string.Join(",", shown.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var byId  = shown.Count > 0
                ? $" OR Base.\"Blueprint Type Id\" IN ({ids}) OR Base.\"Product Type Id\" IN ({ids})"
                : "";
            conds.Add($"(LOWER(Base.\"Blueprint\") LIKE LOWER(@search) OR LOWER(Base.\"Product\") LIKE LOWER(@search){byId})");
        }
        // ⚠️ Every column named through Base. These go into a query that joins Base to four other
        // tables, and a bare name there is one column added to any of them away from "ambiguous".
        if (startedFrom.HasValue)
            conds.Add("Base.\"Start Date\" >= @startedFrom");
        if (startedThru.HasValue)
            conds.Add("Base.\"Start Date\" < @startedThru");
        if (!string.IsNullOrEmpty(owner))
            conds.Add("Base.\"Owner\" = @owner");

        var where = conds.Count > 0 ? "WHERE " + string.Join(" AND ", conds) : "";

        using var conn = AppDb.Connect();
        conn.Open();
        using var cmd = conn.Command(BuildSql(where));

        if (!string.IsNullOrEmpty(activity) && activity != "All Activities")
            cmd.AddWithValue("@activity", activity);
        if (!string.IsNullOrEmpty(status) && status != "All Statuses")
            cmd.AddWithValue("@status", status);
        if (!string.IsNullOrEmpty(search))
            cmd.AddWithValue("@search", $"%{search}%");
        // ⚠️ A timestamp on PostgreSQL, text on SQLite. The column is timestamptz there, and a text
        // parameter against it fails outright ("operator does not exist: timestamp with time zone
        // >= text") — the date filters never worked on PostgreSQL. SQLite stores the date as text,
        // which is what it is compared with.
        object When(DateTimeOffset d) => DbEngine.IsPostgres ? d.ToUniversalTime() : d.UtcDateTime.ToString("O");
        if (startedFrom.HasValue)
            cmd.AddWithValue("@startedFrom", When(startedFrom.Value));
        if (startedThru.HasValue)
            cmd.AddWithValue("@startedThru", When(startedThru.Value.AddDays(1)));
        if (!string.IsNullOrEmpty(owner))
            cmd.AddWithValue("@owner", owner);

        ct.ThrowIfCancellationRequested();

        using var reader       = cmd.ExecuteReader();
        var rows               = new List<GridRow>();
        var unresolvedIds      = new List<long>();

        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();

            var dict = new Dictionary<string, string>(reader.FieldCount + 1);
            for (int i = 0; i < reader.FieldCount; i++)
            {
                var col = reader.GetName(i);
                var val = reader.IsDBNull(i) ? null : reader.GetValue(i);
                dict[col] = FormatValue(col, val);
            }

            // Compute time remaining in C# for initial render; SelectableCell recomputes live
            var jobStatus = dict.GetValueOrDefault("Status", "");
            dict["Time Remaining"] = "";
            if (dict.TryGetValue("End Date Raw", out var endRaw)
                && DateTimeOffset.TryParse(endRaw, null, UtcParse, out var endDate))
            {
                var rem = endDate.ToUniversalTime() - DateTimeOffset.UtcNow;
                var sl  = jobStatus.ToLowerInvariant();
                if (sl is "active" or "paused")
                    dict["Time Remaining"] = rem > TimeSpan.Zero ? FormatDuration(rem) : IndustryText.JobStatusReady;
                else if (sl == "ready")
                    dict["Time Remaining"] = IndustryText.JobStatusReady;
            }

            // The words a person reads for two keyed columns. Activity is relabelled in place: the
            // filter compared the query's name for it in SQL, before this. The status label goes
            // beside "Status", which keeps ESI's word for everything that compares it.
            dict["Activity"]     = ActivityLabel(dict.GetValueOrDefault("Activity", ""));
            dict[ColStatusLabel] = JobStatusLabel(jobStatus.ToLowerInvariant());

            // Collect IDs that SdeTypes/Characters couldn't resolve — feed ESI /universe/names/
            var installerVal = dict.GetValueOrDefault("Installer", "");
            if (NumberText.TryParse(installerVal, out long instId))
                unresolvedIds.Add(instId);

            var productVal = dict.GetValueOrDefault("Product", "");
            if (NumberText.TryParse(productVal, out long prodTypeId))
                unresolvedIds.Add(prodTypeId);

            // The SDE names a person reads, in the interface language, relabelled in place like
            // Activity: after the ids above were collected from the query's own values, and after
            // the filter compared the English in SQL. Nothing reads these back but the grid, its
            // sort and copy, and the detail panel.
            ShowSdeName(dict, "Product",      ColProductTypeId,   SdeNames.Type);
            ShowSdeName(dict, "Blueprint",    ColBlueprintTypeId, SdeNames.Type);
            ShowSdeName(dict, "Solar System", ColSolarSystemId,   SdeNames.SolarSystem);
            ShowSdeName(dict, "Region",       ColRegionId,        SdeNames.Region);
            // An NPC station's name; a player structure's is its owner's, which Location leaves be.
            ShowSdeName(dict, "Facility",     ColFacilityId,      SdeNames.Location);

            rows.Add(new GridRow(dict));
        }

        return (rows, unresolvedIds.Distinct().ToList());
    }

    /// <summary>A row's English SDE name replaced by the name in the interface language, found by
    /// the id in its hidden column. A row with no name or no id keeps what it has.</summary>
    private static void ShowSdeName(Dictionary<string, string> row, string nameCol, string idCol,
                                    Func<long, string, string> shown)
    {
        var english = row.GetValueOrDefault(nameCol, "");
        if (english.Length > 0
            && long.TryParse(row.GetValueOrDefault(idCol, ""), System.Globalization.NumberStyles.None,
                             System.Globalization.CultureInfo.InvariantCulture, out var id)
            && id > 0)
            row[nameCol] = shown(id, english);
    }

    // ── Sorting ───────────────────────────────────────────────────────────────

    public void Sort(List<GridRow> rows, string column, bool descending)
    {
        IOrderedEnumerable<GridRow> sorted;

        if (column == "Time Remaining")
        {
            sorted = descending
                ? rows.OrderByDescending(TimeRemainingKey)
                : rows.OrderBy(TimeRemainingKey);
        }
        else
        {
            var sample = rows.FirstOrDefault(r => r[column].Length > 0)?[column] ?? "";
            bool numeric = NumberText.TryParse(sample, out double _);
            sorted = numeric
                ? (descending ? rows.OrderByDescending(r => ParseNum(r[column]))
                              : rows.OrderBy(r => ParseNum(r[column])))
                : (descending ? rows.OrderByDescending(r => r[column])
                              : rows.OrderBy(r => r[column]));
        }

        Dispatcher.UIThread.Post(() => Rows = new ObservableCollection<GridRow>(sorted));
    }

    // Sort key for Time Remaining: Ready=0, active jobs by seconds left, done jobs last.
    private static long TimeRemainingKey(GridRow row)
    {
        var status = row["Status"].ToLowerInvariant();
        if (status is "delivered" or "cancelled" or "reverted") return long.MaxValue;
        if (status == "ready") return 0L;
        var raw = row["End Date Raw"];
        if (string.IsNullOrEmpty(raw)) return long.MaxValue - 1;
        if (!DateTimeOffset.TryParse(raw, null, UtcParse, out var end))
            return long.MaxValue - 1;
        var secs = (long)(end.ToUniversalTime() - DateTimeOffset.UtcNow).TotalSeconds;
        return secs < 0 ? 0L : secs;
    }

    // The cells as the grid wrote them, in the interface's number format — "1 234,5" in French.
    private static double ParseNum(string s) =>
        NumberText.TryParse(s, out double v) ? v : double.MinValue;

    // ── Name resolution ───────────────────────────────────────────────────────

    private void EnsureSchema()
    {
        using var conn = AppDb.Connect();
        conn.Open();
        using var cmd = conn.Command("""
            CREATE TABLE IF NOT EXISTS "UniverseNames" (
                "EntityId" INTEGER PRIMARY KEY,
                "Name"     TEXT    NOT NULL DEFAULT '',
                "Category" TEXT    NOT NULL DEFAULT ''
            )
            """);
        cmd.ExecuteNonQuery();
    }

    private async Task<bool> EnsureInstallerNamesAsync(List<long> ids, CancellationToken ct)
    {
        var toResolve = new List<long>();

        // Asynchronous throughout: this runs on the UI thread, which a synchronous read would hold.
        await using (var conn = AppDb.Connect())
        {
            await conn.OpenAsync(ct);
            foreach (var id in ids.Distinct())
            {
                await using var chk = conn.Command(
                    "SELECT 1 FROM \"UniverseNames\" WHERE \"EntityId\"=@id LIMIT 1");
                chk.AddWithValue("@id", id);
                if (await chk.ExecuteScalarAsync(ct) is null) toResolve.Add(id);
            }
        }

        if (toResolve.Count == 0) return false;

        bool anyStored = false;
        const string EsiNames = "https://esi.evetech.net/latest/universe/names/?datasource=tranquility";

        for (int i = 0; i < toResolve.Count; i += 1000)
        {
            ct.ThrowIfCancellationRequested();
            var batch = toResolve.Skip(i).Take(1000).ToList();
            try
            {
                var json  = JsonSerializer.Serialize(batch);
                using var body = new StringContent(json, Encoding.UTF8, "application/json");
                using var resp = await _esiHttp.PostAsync(EsiNames, body, ct);
                if (!resp.IsSuccessStatusCode) continue;

                var raw     = await resp.Content.ReadAsStringAsync(ct);
                var entries = JsonSerializer.Deserialize<List<UniverseNameEntry>>(raw);
                if (entries is null || entries.Count == 0) continue;

                await using var conn = AppDb.Connect();
                await conn.OpenAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(ct);
                foreach (var e in entries)
                {
                    await using var ins = conn.Command("""
                        INSERT INTO "UniverseNames" ("EntityId", "Name", "Category")
                        VALUES (@id, @name, @cat)
                        ON CONFLICT ("EntityId") DO UPDATE SET
                            "Name"     = excluded."Name",
                            "Category" = excluded."Category"
                        """, tx);
                    ins.AddWithValue("@id",   e.Id);
                    ins.AddWithValue("@name", e.Name);
                    ins.AddWithValue("@cat",  e.Category);
                    await ins.ExecuteNonQueryAsync(ct);
                    anyStored = true;
                }
                await tx.CommitAsync(ct);
            }
            catch { /* network error — ignore, show ID */ }
        }

        return anyStored;
    }

    private sealed record UniverseNameEntry(
        [property: JsonPropertyName("id")]       long   Id,
        [property: JsonPropertyName("name")]     string Name,
        [property: JsonPropertyName("category")] string Category
    );

    // ── Owner filter options ──────────────────────────────────────────────────

    private List<Choice<string>> LoadOwnerOptions()
    {
        using var conn = AppDb.Connect();
        conn.Open();
        using var cmd = conn.Command("""
            SELECT DISTINCT COALESCE(ch."Name", co."Name", CAST(j."OwnerId" AS TEXT)) AS Owner
            FROM "EsiIndustryJobs" j
            LEFT JOIN "Characters"   ch ON ch."Id" = j."OwnerId" AND j."OwnerType" = 'character'
            LEFT JOIN "Corporations" co ON co."Id"  = j."OwnerId" AND j."OwnerType" = 'corporation'
            ORDER BY Owner
            """);

        var list = new List<Choice<string>> { AllOwners };
        using var r = cmd.ExecuteReader();
        while (r.Read()) { var s = r.IsDBNull(0) ? "" : r.GetString(0); if (s.Length > 0) list.Add(new(s, s)); }
        return list;
    }

    // ── Formatting ────────────────────────────────────────────────────────────

    /// <summary>
    /// Whether a column holds an identifier rather than a number to read. Decided by the name so
    /// that a hidden id added later is covered without anybody remembering to add it here: every
    /// one of them ends in " Id", and none of the columns the grid shows does.
    /// </summary>
    private static bool IsIdentifier(string col) =>
        col.EndsWith(" Id", StringComparison.Ordinal) || col == ColFacilityIsStation;

    private static string FormatValue(string col, object? val)
    {
        if (val is null) return "";

        if (val is double d)
            return col switch
            {
                "Security"                     => d.ToString("F1"),
                "Build Cost" or "Market Value" => d.ToString("N0"),
                _                              => d.ToString("N2"),
            };

        // ⚠️ An identifier is not a quantity, and must not be written like one. Every hidden
        // "… Id" column came out of here with thousands separators — a type id read "20,187" —
        // and the row links parse those ids back out of the row, where a plain long.TryParse
        // rejects the separator and answers zero. EntityNavigator ignores zero, so every name in
        // the grid was a link that did nothing at all. Separators are for the columns a person
        // reads; the id columns are hidden and exist only to be parsed.
        if (IsIdentifier(col) && val is long or int)
            return Convert.ToInt64(val).ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (val is long or int)
            return Convert.ToInt64(val).ToString("N0");

        if (val is decimal m)
            return m.ToString("N2");

        // ⚠️ Dates BEFORE the string branch, because only one of the two engines sends them as
        // text. SQLite stores them as TEXT and the parse below has always worked; Npgsql hands
        // back a DateTime, which fell past every branch to val.ToString() — a culture-formatted
        // string with no zone on it at all.
        //
        // That is not merely ugly. "End Date Raw" feeds the live countdown, which parses it back:
        // with no offset the parse assumes LOCAL, so a job due at 17:48 UTC read as 17:48 local
        // and the column said six hours remained on a job that was already done.
        if (val is DateTime or DateTimeOffset)
        {
            var utc = val switch
            {
                DateTimeOffset o                       => o.UtcDateTime,
                DateTime { Kind: DateTimeKind.Utc } u   => u,
                DateTime { Kind: DateTimeKind.Local } l => l.ToUniversalTime(),
                // Unspecified: every date this app stores is UTC, so say so rather than letting
                // the machine's zone decide.
                DateTime other                         => DateTime.SpecifyKind(other, DateTimeKind.Utc),
                _                                      => default,
            };

            // Round-trippable for the raw columns — "o" on a UTC DateTime carries the Z that lets
            // the countdown recover the zone. Everything else is for reading.
            return col.EndsWith(" Raw", StringComparison.Ordinal)
                ? utc.ToString("o")
                : utc.ToString("yyyy-MM-dd HH:mm");
        }

        if (val is string s)
        {
            if (col == "Cost"
                && decimal.TryParse(s, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var cost))
                return cost.ToString("N2");

            if ((col is "Start Date" or "End Date" or "Completed Date" or "Created" or "Completed")
                && DateTimeOffset.TryParse(s, null, UtcParse, out var dt))
                return dt.UtcDateTime.ToString("yyyy-MM-dd HH:mm");

            if (col == "Status" && s.Length > 0)
                return char.ToUpper(s[0]) + s[1..];

            // End Date Raw passes through as-is for real-time countdown
        }

        return val.ToString()!;
    }

    /// <summary>⚠️ AssumeUniversal, not RoundtripKind. A string that carries an offset is
    /// unaffected; one that does not is UTC, because that is what this app stores. Read as local
    /// instead, a job due at 17:48 UTC looked six hours away on a machine in UTC-6.</summary>
    private const System.Globalization.DateTimeStyles UtcParse =
        System.Globalization.DateTimeStyles.AssumeUniversal
      | System.Globalization.DateTimeStyles.AdjustToUniversal;

    private static string FormatDuration(TimeSpan ts)
    {
        if (ts.TotalDays >= 1)    return $"{(int)ts.TotalDays}d {ts.Hours}h {ts.Minutes}m";
        if (ts.TotalHours >= 1)   return $"{(int)ts.TotalHours}h {ts.Minutes}m";
        if (ts.TotalMinutes >= 1) return $"{(int)ts.TotalMinutes}m {ts.Seconds}s";
        return $"{ts.Seconds}s";
    }

    // ── SQL ───────────────────────────────────────────────────────────────────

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
