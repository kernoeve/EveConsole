using System.Text.Json;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// A corporation's projects and who has contributed to each.
/// </summary>
public sealed class CorpProjectsFeed(EsiClient esi, AppErrorLogger errorLogger, PollingState state)
{
    private static string? ExtractConfigType(JsonElement cfg)
    {
        // The API encodes the type as the first (and only) property name of the config object,
        // e.g. { "deliver_item": { ... } } → config type is "deliver_item".
        // Fall back to a "type" string property if that pattern changes.
        if (cfg.ValueKind == JsonValueKind.Object)
        {
            using var en = cfg.EnumerateObject();
            if (en.MoveNext()) return en.Current.Name;
        }
        if (cfg.TryGetProperty("type", out var v) && v.ValueKind == JsonValueKind.String)
            return v.GetString();
        return null;
    }

    // This endpoint uses X-Compatibility-Date header (new ESI versioning) instead of a /v1/ URL prefix.
    private static readonly IReadOnlyDictionary<string, string> s_projectsHeaders =
        new Dictionary<string, string> { ["X-Compatibility-Date"] = "2026-06-09" };

    public async Task<PollingResult> FetchCorpProjectsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // ── Page through project list (limit=100 reduces list-page call count) ──
        // ⚠️ This endpoint answers 200 with an Expires one YEAR ahead once a corporation has
        // projects, which stopped three of them updating until September 2027 before there was a
        // ceiling on deferral. A cache that long means "ask whether it changed", so the first
        // page carries If-None-Match and a 304 ends the poll without walking the pages at all.
        // ESI does not count 304s against the error limit, so this is cheaper than polling.
        var projectsKey = $"corp.projects:{corpId}:corporation";
        var knownETag   = state.ETagFor(projectsKey) is { } tag && tag != ProjectsUnfinished ? tag : null;

        var allProjects = new List<EsiCorpProjectEntry>();
        string? beforeCursor = null;
        EsiCallResult<EsiCorpProjectsPage>? lastListResult = null;
        int? rateLimitRemaining = null;
        var  firstPage = true;

        // The first page's cache headers: what the next poll revalidates (see the return).
        DateTimeOffset? listExpires = null;
        string?         listETag    = null;

        do
        {
            var listUrl = beforeCursor != null
                ? $"https://esi.evetech.net/corporations/{corpId}/projects?state=All&limit=100&before={Uri.EscapeDataString(beforeCursor)}"
                : $"https://esi.evetech.net/corporations/{corpId}/projects?state=All&limit=100";

            // ⚠️ Only the first page is revalidated. An ETag identifies the response to ONE
            // request, so a later page's cursor makes it a different resource and sending the
            // first page's tag there would be asking the wrong question.
            var headers = firstPage && knownETag is not null
                ? new Dictionary<string, string>(s_projectsHeaders) { ["If-None-Match"] = knownETag }
                : s_projectsHeaders;

            lastListResult = await esi.ExecuteCorpAuthAsync<EsiCorpProjectsPage>(
                corpId, listUrl, ct, extraHeaders: headers);
            firstPage = false;

            // ⚠️ Tested before IsSuccess, which spans 200-299 and so counts 304 as a failure.
            // Unchanged is a good answer: keep what is stored and report success, or the call is
            // logged as an error and the schedule never advances.
            if (lastListResult.IsNotModified)
                return new PollingResult(true, 304, null,
                    lastListResult.RateLimitGroup, lastListResult.RateLimitRemaining,
                    lastListResult.RetryAfterSeconds, lastListResult.ErrorLimitRemain,
                    lastListResult.ErrorLimitReset, lastListResult.Expires,
                    lastListResult.ETag ?? knownETag);

            if (!lastListResult.IsSuccess)
            {
                if (lastListResult.StatusCode == 404)
                    return new PollingResult(true, 404, null);
                errorLogger.Log("EsiPollingService", $"corp.projects.url:{corpId}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                    $"HTTP {lastListResult.StatusCode}", lastListResult.Error);
                return PollingResult.From(lastListResult);
            }

            if (beforeCursor is null)
            {
                listExpires = lastListResult.Expires;
                listETag    = lastListResult.ETag;
            }

            if (lastListResult.RateLimitRemaining.HasValue)
                rateLimitRemaining = lastListResult.RateLimitRemaining;

            if (lastListResult.Data?.Projects != null)
                allProjects.AddRange(lastListResult.Data.Projects);

            beforeCursor = lastListResult.Data?.Cursor?.Before;
        }
        while (beforeCursor != null);

        if (allProjects.Count == 0)
            return PollingResult.From(lastListResult!);

        // ── Load existing rows ─────────────────────────────────────────────
        var existingProjects = await db.EsiCorpProjects
            .Where(p => p.CorporationId == corpId)
            .ToDictionaryAsync(p => p.ProjectId, ct);

        var existingContribs = await db.EsiCorpProjectContributors
            .Where(c => c.CorporationId == corpId)
            .ToDictionaryAsync(c => (c.ProjectId, c.CharacterId), ct);

        // Whether this corporation's token may read contributors at all. The list and the
        // details answer without any role; the contributors endpoint has answered 403 for a
        // corporation whose character reads everything else about its projects. ⚠️ That 403
        // used to be the poll's result, which the self-heal read as "corp.projects is denied"
        // and stopped polling the projects themselves. It is its own key in the denied list
        // now, recomputed with the rest whenever the character's roles change.
        var contributorsDenied = EsiEndpoints.ParseDenied(await db.Corporations
                .Where(c => c.Id == corpId).Select(c => c.DeniedEndpoints).FirstOrDefaultAsync(ct))
            .Contains(EsiEndpoints.ContributorsDeniedKey);

        // Track the most recent result so the outer UpdateRateLimitState gets fresh group info.
        PollingResult latestResult = PollingResult.From(lastListResult!);

        // Whether every project that wanted a detail or contributors call got it: only then may
        // the next poll take a 304 on the list (see the return).
        var finished = true;

        foreach (var project in allProjects)
        {
            existingProjects.TryGetValue(project.Id, out var row);

            // Always update cheap list-level fields for existing rows — no extra API calls.
            if (row is not null)
            {
                row.Name            = project.Name;
                row.State           = project.State;
                row.LastModified    = project.LastModified;
                row.ProgressCurrent = project.Progress?.Current ?? 0;
                row.ProgressDesired = project.Progress?.Desired ?? 0;
                row.RewardInitial   = project.Reward?.Initial ?? 0;
                row.RewardRemaining = project.Reward?.Remaining ?? 0;
                row.UpdatedAt       = DateTimeOffset.UtcNow;

                // Static = terminal-state project whose detail + contributors were fully fetched,
                // or whose contributors this corporation's token cannot read (see below).
                // DetailUnavailable = listed but its detail endpoint 404s (not visible to us).
                // Either way the per-project detail/contributor calls are pointless — skip them
                // (cheap list fields above are still kept current).
                //
                // ⚠️ Except a project made static without its contributors, once the token can
                // read them: fetched one more time to fill them in, then static for good.
                var contributorsOwed = row.ContributorsPending && !contributorsDenied;
                if ((row.IsStatic && !contributorsOwed) || row.DetailUnavailable)
                    continue;
            }

            // Stop spending tokens when approaching the rate-limit group budget (600/15 min).
            // Progress is saved at the end; next cycle skips static entries and continues further.
            if (rateLimitRemaining.HasValue && rateLimitRemaining.Value < 30)
            {
                finished = false;
                break;
            }

            // ── Fetch project detail ───────────────────────────────────────
            var detailUrl    = $"https://esi.evetech.net/corporations/{corpId}/projects/{project.Id}";
            var detailResult = await esi.ExecuteCorpAuthAsync<EsiCorpProjectDetail>(
                corpId, detailUrl, ct, extraHeaders: s_projectsHeaders);

            if (detailResult.RateLimitRemaining.HasValue)
                rateLimitRemaining = detailResult.RateLimitRemaining;
            latestResult = PollingResult.From(detailResult);

            if (!detailResult.IsSuccess)
            {
                if (detailResult.StatusCode is 420 or 429) { finished = false; break; } // rate-limited — stop cleanly

                // 404 = the detail endpoint doesn't serve this project (not visible to us). It's
                // listed but perpetually 404s, so mark it DetailUnavailable and stop retrying —
                // otherwise it fires a 404 every cycle and eats into ESI's error limit. Store the
                // list data we do have so the row exists. Other statuses are transient: retry.
                if (detailResult.StatusCode == 404)
                {
                    if (row is null)
                    {
                        row = new CorpProject
                        {
                            CorporationId   = corpId,
                            ProjectId       = project.Id,
                            Name            = project.Name,
                            State           = project.State,
                            LastModified    = project.LastModified,
                            ProgressCurrent = project.Progress?.Current ?? 0,
                            ProgressDesired = project.Progress?.Desired ?? 0,
                            RewardInitial   = project.Reward?.Initial ?? 0,
                            RewardRemaining = project.Reward?.Remaining ?? 0,
                            UpdatedAt       = DateTimeOffset.UtcNow,
                        };
                        db.EsiCorpProjects.Add(row);
                        existingProjects[project.Id] = row;
                    }
                    row.DetailUnavailable = true;
                    continue;
                }

                errorLogger.Log("EsiPollingService", $"corp.projects.detail:{corpId}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                    $"HTTP {detailResult.StatusCode} project={project.Id}", detailResult.Error);
                finished = false;
                continue; // non-fatal — try the next project
            }

            var detail = detailResult.Data;

            // ── Upsert project row ─────────────────────────────────────────
            if (row is not null)
            {
                row.Description      = detail?.Details?.Description ?? row.Description;
                row.Career           = detail?.Details?.Career ?? row.Career;
                row.Created          = detail?.Details?.Created ?? row.Created;
                row.RewardPerContrib = detail?.Contribution?.RewardPerContribution ?? row.RewardPerContrib;
                row.CreatorId        = detail?.Creator?.Id ?? row.CreatorId;
                row.CreatorName      = detail?.Creator?.Name ?? row.CreatorName;
                if (detail?.Configuration.HasValue == true)
                {
                    var cfg = detail.Configuration.Value;
                    row.ConfigurationJson = cfg.GetRawText();
                    row.ConfigType = ExtractConfigType(cfg);
                    if (row.ConfigType is null)
                        errorLogger.Log("EsiPollingService", "corp.projects.config", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                            $"project={project.Id} config_json={row.ConfigurationJson}", null);
                }
            }
            else
            {
                row = new CorpProject
                {
                    CorporationId    = corpId,
                    ProjectId        = project.Id,
                    Name             = project.Name,
                    State            = project.State,
                    LastModified     = project.LastModified,
                    ProgressCurrent  = project.Progress?.Current ?? 0,
                    ProgressDesired  = project.Progress?.Desired ?? 0,
                    RewardInitial    = project.Reward?.Initial ?? 0,
                    RewardRemaining  = project.Reward?.Remaining ?? 0,
                    Description      = detail?.Details?.Description ?? "",
                    Career           = detail?.Details?.Career ?? "",
                    Created          = detail?.Details?.Created,
                    RewardPerContrib  = detail?.Contribution?.RewardPerContribution ?? 0,
                    CreatorId         = detail?.Creator?.Id,
                    CreatorName       = detail?.Creator?.Name ?? "",
                    ConfigurationJson = detail?.Configuration.HasValue == true
                                        ? detail.Configuration.Value.GetRawText() : null,
                    ConfigType        = detail?.Configuration.HasValue == true
                                        ? ExtractConfigType(detail.Configuration.Value) : null,
                    UpdatedAt         = DateTimeOffset.UtcNow,
                };
                db.EsiCorpProjects.Add(row);
                existingProjects[project.Id] = row;
            }

            // ── Fetch contributors (paginated) ─────────────────────────────
            string? contribCursor = null;
            bool allContribsFetched = true;

            do
            {
                if (contributorsDenied || (rateLimitRemaining.HasValue && rateLimitRemaining.Value < 30))
                {
                    allContribsFetched = false;
                    break;
                }

                var contribUrl = contribCursor != null
                    ? $"https://esi.evetech.net/corporations/{corpId}/projects/{project.Id}/contributors?before={Uri.EscapeDataString(contribCursor)}"
                    : $"https://esi.evetech.net/corporations/{corpId}/projects/{project.Id}/contributors";

                var cr = await esi.ExecuteCorpAuthAsync<EsiCorpProjectContributorsPage>(
                    corpId, contribUrl, ct, extraHeaders: s_projectsHeaders);

                if (cr.RateLimitRemaining.HasValue)
                    rateLimitRemaining = cr.RateLimitRemaining;

                if (cr.StatusCode == 403)
                {
                    // Not this poll's verdict — the list and details were served — but the
                    // token's answer for as long as it is this token: remembered, said once,
                    // and no contributor is asked for again until the character's roles change.
                    contributorsDenied = true;
                    await EsiEndpoints.RecordDeniedAsync(db, corpId, EsiEndpoints.ContributorsDeniedKey, ct);
                    errorLogger.Log("EsiPollingService", $"corp.projects.contributors:{corpId}", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                        "HTTP 403 — project contributors are not visible to this corporation's token; skipped until its roles change");
                    allContribsFetched = false;
                    break;
                }
                latestResult = PollingResult.From(cr);

                if (!cr.IsSuccess)
                {
                    allContribsFetched = false;
                    break;
                }

                if (cr.Data?.Contributors != null)
                {
                    foreach (var c in cr.Data.Contributors)
                    {
                        if (existingContribs.TryGetValue((project.Id, c.Id), out var ec))
                        {
                            ec.Name        = c.Name;
                            ec.Contributed = c.Contributed;
                        }
                        else
                        {
                            var nc = new CorpProjectContributor
                            {
                                CorporationId = corpId,
                                ProjectId     = project.Id,
                                CharacterId   = c.Id,
                                Name          = c.Name,
                                Contributed   = c.Contributed,
                            };
                            db.EsiCorpProjectContributors.Add(nc);
                            existingContribs[(project.Id, c.Id)] = nc;
                        }
                    }
                }

                contribCursor = cr.Data?.Cursor?.Before;
            }
            while (contribCursor != null);
            if (!allContribsFetched) finished = false;

            // Once a terminal-state project has been fully fetched, mark it static so future
            // cycles skip the detail and contributor calls for it entirely.
            //
            // ⚠️ Also when its contributors are denied to this corporation's token. Waiting for
            // contributors that cannot be read meant a finished project was never static, and its
            // detail was asked for again on every poll: one corporation with 316 closed and
            // completed projects and that denial spent ~318 corp-project calls an hour, against
            // an allowance of 600 per 15 minutes, and held the bucket in pacing after each poll.
            // The detail is stored by now; the contributors are owed, and fetched once the token
            // can read them (ContributorsPending, checked above).
            if (project.State != "Active")
            {
                if (allContribsFetched)
                {
                    row.IsStatic            = true;
                    row.ContributorsPending = false;
                }
                else if (contributorsDenied)
                {
                    row.IsStatic            = true;
                    row.ContributorsPending = true;
                }
            }
        }

        await db.SaveChangesAsync(ct);

        // ⚠️ The list's ETag and expiry, not the last detail or contributors call's. The stored
        // ETag goes back as If-None-Match on the list's first page; a detail's tag there never
        // matches, so with any project still active the list was downloaded in full every time
        // and never answered 304. The rate-limit state stays the latest call's.
        //
        // ⚠️ Only when the walk finished. Stopped early (the rate-limit budget, a 420/429, a
        // failed detail, contributors not all read), the list's tag would turn the next poll into
        // a 304 and the projects left over would wait for the list itself to change. The mark
        // replaces the stored tag, in memory and in the call record, and sends no If-None-Match.
        return finished && latestResult.Success
            ? latestResult with { Expires = listExpires, ETag = listETag }
            : latestResult with { ETag = ProjectsUnfinished };
    }

    /// <summary>Stored in place of the projects list's ETag when a poll did not finish its walk.</summary>
    private const string ProjectsUnfinished = "\"unfinished\"";
}
