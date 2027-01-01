using System.Globalization;
﻿using System.Collections.ObjectModel;
using EveConsole.Services;
using ReactiveUI.Reactive;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "The token source is cancelled and replaced on every load and holds no unmanaged resources; disposing it when a copy's tab closes could make a late binding update throw.")]
public class IndustryBrowserViewModel : ReactiveObject
{
    private readonly IndustryJobBrowser _jobs;
    private CancellationTokenSource _cts = new();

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
        set { if (ReferenceEquals(value, _selectedRow)) return; this.RaiseAndSetIfChanged(ref _selectedRow, value); ShowPicked(); }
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

    /// <summary>Optional so the designer and any bare construction still work; the
    /// Note column simply stays empty without it.</summary>
    private readonly IndyFacilityCheckService? _facilityCheck;

    /// <summary>Optional the same way: an invention job then simply shows no output levels.</summary>
    private readonly Services.Worklist.InventionService? _invention;

    public IndustryBrowserViewModel(IndustryJobBrowser jobs,
                                    IndyFacilityCheckService? facilityCheck = null,
                                    Services.Worklist.InventionService? invention = null,
                                    AlertRows? alertRows = null,
                                    MarketDetailsService? market = null,
                                    AppErrorLogger? errors = null)
    {
        _market        = market;
        _errors        = errors;
        _alertRows     = alertRows;
        AlertFilter    = new AlertFilterVm(() => _ = ReadAsync());
        _jobs          = jobs;
        _facilityCheck = facilityCheck;
        _invention     = invention;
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

    // ── What the open jobs come to ────────────────────────────────────────────

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>Of every job not delivered yet, whatever the filters list.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private void ShowHeadline(OpenJobs open)
    {
        if (open.Running + open.Ready == 0) { Headline = []; return; }
        List<HeadlineFigure> figures =
        [
            new(IndustryText.JobsHeadRunning, $"{open.Running:N0}"),
            new(IndustryText.JobsHeadReady,   $"{open.Ready:N0}", open.Ready > 0 ? FigureTone.Good : FigureTone.Plain),
        ];
        if (open.Next is { } next)
        {
            // EVE time, as the table's dates are.
            var at = next.UtcDateTime;
            figures.Add(new(IndustryText.JobsHeadNext, at.ToString(at.Date == AppClock.UtcNow.UtcDateTime.Date ? "HH:mm" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)) { Detail = "EVE" });
        }
        if (open.Value > 0) figures.Add(new(IndustryText.JobsHeadValue, IskText.Short(open.Value)));
        Headline = figures;
    }

    // ── The job picked, beside the table ──────────────────────────────────────

    private readonly MarketDetailsService? _market;
    private readonly AppErrorLogger?       _errors;

    private RowDetailsViewModel? _details;
    /// <summary>What is known about the job picked; null for none.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }
    private string? _detailsOf;

    private void ShowPicked()
    {
        if (_selectedRow is not { } row) { _detailsOf = null; Details = null; return; }
        if (Details is { } shown && _detailsOf == row["Job Id"] && shown.Notes == row[ColNote]) { shown.Groups = GroupsOf(row); return; }
        _detailsOf = row["Job Id"];
        var typeId = (int)Id(row, ColProductTypeId);
        Details = new(typeId, row["Product"], () => SelectedRow = null) { Under = row["Activity"], Notes = row[ColNote], Groups = GroupsOf(row) };
        // A print has no market of its own.
        if (typeId > 0 && (Id(row, ColActivityId) is 1 or 9 or 11)) _ = ReadPricesAsync(Details, typeId);
    }

    private static List<RowDetailGroup> GroupsOf(GridRow r)
    {
        static void Line(List<RowDetailLine> to, string label, string value, Action? open = null) { if (value.Length > 0) to.Add(new(label, value) { Open = open }); }

        var job = new List<RowDetailLine> { new(IndustryText.Status, r[ColStatusLabel], r["Status"] == "Ready" ? FigureTone.Good : FigureTone.Plain) };
        Line(job, IndustryText.Runs,              r["Runs"]);
        Line(job, IndustryText.ColSuccessfulRuns, r["Successful Runs"]);
        Line(job, IndustryText.ColItemsProduced,  r["Items Produced"]);
        Line(job, IndustryText.StartDate,         r["Start Date"]);
        Line(job, IndustryText.EndDate,           r["End Date"]);
        Line(job, IndustryText.CompletedBy,       r[ColCompletedBy]);

        var worth = new List<RowDetailLine>();
        Line(worth, IndustryText.ColJobCost,     r["Cost"]);
        Line(worth, IndustryText.ColBuildCost,   r["Build Cost"]);
        Line(worth, IndustryText.ColMarketValue, r["Market Value"]);

        var where = new List<RowDetailLine>();
        var type = r[ColOwnerType] switch { "character" => IndustryText.OwnerTypePlayer, "corporation" => IndustryText.OwnerTypeCorp, var other => other };
        Line(where, $"{IndustryText.Owner} ({type})", r["Owner"], () => OpenOwner(r));
        Line(where, IndustryText.Installer,   r["Installer"],    () => OpenInstaller(r));
        Line(where, IndustryText.ColFacility, r["Facility"],     () => OpenFacility(r));
        Line(where, AssetsText.ColSystem,     r["Solar System"] is { Length: > 0 } system ? $"{system}  {r["Security"]}" : "", () => OpenSystem(r));
        Line(where, AssetsText.ColRegion,     r["Region"],       () => OpenRegion(r));

        List<RowDetailGroup> groups = [new(IndustryText.JobDetailJob, job)];
        if (worth.Count > 0) groups.Add(new(IndustryText.JobDetailMoney, worth));
        groups.Add(new(IndustryText.JobDetailWhere, where));
        return groups;
    }

    private async Task ReadPricesAsync(RowDetailsViewModel details, int typeId)
    {
        if (_market is null) return;
        try
        {
            if (await Task.Run(() => _market.PricesInScopeAsync("Everywhere", null, typeId, RowDetailsViewModel.ChartDays)) is { } prices)
                details.ShowPrices(prices.RegionName, prices.Days);
        }
        catch (Exception ex) { _errors?.Log(nameof(IndustryBrowserViewModel), nameof(ReadPricesAsync), ex); }
    }

    // ── Row links ─────────────────────────────────────────────────────────────
    //
    // A GridRow is a string dictionary, so every id arrives as text. The hidden id columns are
    // COALESCEd to 0 rather than left null, so a missing one parses to zero and EntityNavigator
    // ignores it — no null handling needed here.
    //
    // ⚠️ AllowThousands, and invariant. The view model no longer puts separators on an id column,
    // but this is the place where a formatted id reads as zero and every link in the tool
    // silently stops working — a parse that tolerates both spellings costs nothing and cannot
    // regress. Same helper the Asset Browser's type id uses, for the same reason.
    public static long Id(GridRow row, string col) =>
        long.TryParse(row[col], System.Globalization.NumberStyles.Any,
                      System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;

    public static void OpenProduct(GridRow row)
        => EntityNavigator.Instance.Item((int)Id(row, ColProductTypeId));

    public static void OpenBlueprint(GridRow row)
        => EntityNavigator.Instance.Item((int)Id(row, ColBlueprintTypeId));

    public static void OpenInstaller(GridRow row)
        => EntityNavigator.Instance.Entity(EntityKind.Pilot,
                                           Id(row, ColInstallerId));

    /// <summary>Owner is a character or a corporation, and the row says which.</summary>
    public static void OpenOwner(GridRow row)
        => EntityNavigator.Instance.Entity(
            row[ColOwnerType] == "corporation"
                ? EntityKind.PlayerCorp : EntityKind.Pilot,
            Id(row, ColOwnerId));

    /// <summary>NPC station to the entity browser, player structure to its own tool — decided by
    /// whether SdeStations named it, which the query reports rather than this guessing.</summary>
    public static void OpenFacility(GridRow row)
    {
        var id = Id(row, ColFacilityId);
        if (row[ColFacilityIsStation] == "1")
            EntityNavigator.Instance.Entity(EntityKind.Station, id);
        else
            EntityNavigator.Instance.Structure(id);
    }

    public static void OpenSystem(GridRow row)
        => EntityNavigator.Instance.System((int)Id(row, ColSolarSystemId));

    public static void OpenRegion(GridRow row)
        => EntityNavigator.Instance.Region((int)Id(row, ColRegionId));

    // ── Load ──────────────────────────────────────────────────────────────────

    public Task LoadAsync() => QueryAsync(NoFilters);

    /// <summary>What the screen opens on: the jobs running.</summary>
    private static readonly IndustryJobFilter NoFilters = new(null, "active", null, null, null, null);

    /// <summary>On while the list is only what an Overview alert is about.</summary>
    public AlertFilterVm AlertFilter { get; }
    private readonly AlertRows? _alertRows;

    /// <summary>Lists what an alert counts, and nothing else, until its filter is taken off.</summary>
    public Task ShowAlertAsync(AlertSubject subject)
    {
        AlertFilter.Begin(subject);
        return ReadAsync();
    }

    public Task ApplyFiltersAsync(string? activity, string? status, string? search,
                                  DateTimeOffset? startedFrom, DateTimeOffset? startedThru,
                                  string? owner)
        => QueryAsync(new(activity, status, search, startedFrom, startedThru, owner));

    /// <summary>The user's own filters, applied or set aside; null until the first read.</summary>
    private IndustryJobFilter? _own;

    /// <summary>Reads what is listed again, and changes only the lines that are no longer so: what was chosen, sorted and scrolled to stays.</summary>
    public Task ReloadAsync() => _own is null ? Task.CompletedTask : ReadAsync(again: true);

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

        AlertFilter.TurnOff();
        return QueryAsync(new(resolvedActivity, resolvedStatus, search, null, null, resolvedOwner));
    }

    private Task QueryAsync(IndustryJobFilter own)
    {
        _own = own;
        return ReadAsync();
    }

    private async Task ReadAsync(bool again = false)
    {
        var filter = _own ??= NoFilters;
        _cts.Cancel();   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        if (!again) StatusText = CommonText.Loading;

        try
        {
            // The rows carry their SDE names in the interface language, and the search finds
            // those as well as the English, so both wait for the names — once, the first time.
            await SdeNames.EnsureLoadedAsync(ct);

            AlertFinding? alert = null;
            if (AlertFilter.IsOn && _alertRows is not null)
            {
                var subject = AlertFilter.Subject;
                alert  = await Task.Run(() => _alertRows.FindAsync(subject, ct), ct);
                filter = new(null, null, null, null, null, null) { JobIds = alert.Ids };
            }

            var (rows, unresolvedIds) = await Task.Run(() => RunQueryAsync(filter, ct), ct);

            // Resolve unknown names (installers + product types) via ESI /universe/names/
            if (unresolvedIds.Count > 0)
            {
                bool anyNew = await _jobs.EnsureNamesAsync(unresolvedIds, ct);
                if (anyNew && !ct.IsCancellationRequested)
                    (rows, _) = await Task.Run(() => RunQueryAsync(filter, ct), ct);
            }

            if (ct.IsCancellationRequested) return;

            var owners    = await Task.Run(() => _jobs.OwnersAsync(ct), ct);
            var ownerOpts = new List<Choice<string>> { AllOwners };
            ownerOpts.AddRange(owners.Select(o => new Choice<string>(o, o)));

            await ApplyFacilityRigNotesAsync(rows, ct);
            var open = await Task.Run(() => _jobs.OpenAsync(ct), ct);

            OnUi.Post(() =>
            {
                if (ct.IsCancellationRequested) return;   // another list has been asked for since
                ShowHeadline(open);
                if (alert is not null) AlertFilter.Found(alert);
                if (!again || !Merge(rows))
                {
                    var picked = SelectedRow?["Job Id"];
                    Rows = new ObservableCollection<GridRow>(_sort is { } by ? Sorted(rows, by.Column, by.Descending) : rows);
                    SelectedRow = picked is null ? null : rows.Find(r => r["Job Id"] == picked);
                }
                OwnerOptions = ownerOpts;
                var active  = rows.Count(r => r["Status"] is "Active" or "Paused" or "Ready");
                StatusText  = Plurals.Format(IndustryText.ResourceManager, nameof(IndustryText.JobsCountOther), rows.Count) +
                              (active > 0 ? "  ·  " + string.Format(IndustryText.JobsActiveCount, active) : "");
            });
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Makes the list what was read, a line at a time. False, and nothing done, when two lines are of one job.</summary>
    private bool Merge(List<GridRow> read)
    {
        var fresh = new Dictionary<string, GridRow>(read.Count);
        if (!read.TrueForAll(r => fresh.TryAdd(r["Job Id"], r))) return false;

        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            var was = Rows[i];
            if (!fresh.Remove(was["Job Id"], out var now))
            {
                Rows.RemoveAt(i);
                if (ReferenceEquals(SelectedRow, was)) SelectedRow = null;
                continue;
            }
            // Time Remaining counts down by itself.
            if (was.Keys.Union(now.Keys).All(k => k == "Time Remaining" || was[k] == now[k])) continue;
            Rows[i] = now;
            if (ReferenceEquals(SelectedRow, was)) SelectedRow = now;
        }
        var at = 0;
        foreach (var r in read.Where(r => fresh.ContainsKey(r["Job Id"]))) Rows.Insert(at++, r);
        return true;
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

    private async Task<(List<GridRow> Rows, List<long> Unresolved)> RunQueryAsync(IndustryJobFilter filter, CancellationToken ct)
    {
        var found = await _jobs.FindAsync(filter with
        {
            Activity = filter.Activity == "All Activities" ? null : filter.Activity,
            Status   = filter.Status == "All Statuses" ? null : filter.Status,
        }, ct).ConfigureAwait(false);

        var rows          = new List<GridRow>();
        var unresolvedIds = new List<long>();

        foreach (var job in found)
        {
            ct.ThrowIfCancellationRequested();

            var dict = new Dictionary<string, string>(job.Count + 2);
            foreach (var (col, val) in job) dict[col] = FormatValue(col, val);

            // Compute time remaining in C# for initial render; SelectableCell recomputes live
            var jobStatus = dict.GetValueOrDefault("Status", "");
            dict["Time Remaining"] = "";
            if (dict.TryGetValue("End Date Raw", out var endRaw)
                && DateTimeOffset.TryParse(endRaw, null, UtcParse, out var endDate))
            {
                var rem = endDate.ToUniversalTime() - AppClock.UtcNow;
                var sl  = jobStatus.ToLowerInvariant();
                if (sl is "active" or "paused")
                    dict["Time Remaining"] = rem > TimeSpan.Zero ? FormatDuration(rem) : IndustryText.JobStatusReady;
                else if (sl == "ready")
                    dict["Time Remaining"] = IndustryText.JobStatusReady;
            }

            // The words a person reads for two keyed columns. Activity is relabelled in place: the
            // filter compared the query's name for it in SQL, before this. The status label goes
            // beside "Status", which keeps ESI's word for everything that compares it.
            dict["Activity"]     = IndustryJobWords.Activity(dict.GetValueOrDefault("Activity", ""));
            dict[ColStatusLabel] = IndustryJobWords.Status(jobStatus.ToLowerInvariant());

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

    private (string Column, bool Descending)? _sort;

    public void Sort(List<GridRow> rows, string column, bool descending)
    {
        _sort = (column, descending);
        var sorted = Sorted(rows, column, descending);
        OnUi.Post(() => Rows = new ObservableCollection<GridRow>(sorted));
    }

    private static IOrderedEnumerable<GridRow> Sorted(List<GridRow> rows, string column, bool descending)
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

        return sorted;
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
        var secs = (long)(end.ToUniversalTime() - AppClock.UtcNow).TotalSeconds;
        return secs < 0 ? 0L : secs;
    }

    // The cells as the grid wrote them, in the interface's number format — "1 234,5" in French.
    private static double ParseNum(string s) =>
        NumberText.TryParse(s, out double v) ? v : double.MinValue;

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
        if (ts.TotalDays >= 1)    return string.Format(CommonText.DurationDaysHoursMinutes, (int)ts.TotalDays, ts.Hours, ts.Minutes);
        if (ts.TotalHours >= 1)   return string.Format(CommonText.DurationHoursMinutes, (int)ts.TotalHours, ts.Minutes);
        if (ts.TotalMinutes >= 1) return string.Format(CommonText.DurationMinutesSeconds, (int)ts.TotalMinutes, ts.Seconds);
        return string.Format(CommonText.DurationSeconds, ts.Seconds);
    }
}
