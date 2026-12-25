using EveConsole;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The run: the pilots signed in, the first full pass of every endpoint, then what ESI does when
/// it goes wrong. Everything waits on the app's own loops — nothing here calls a poll directly; the
/// one lever used is the one a person has, "poll this now" (EsiPollingService.ResetCallTime, behind
/// the Timers tab's button).
/// </summary>
sealed class Scenarios(FakeWorld world, FakeWeb web)
{
    private readonly IDbContextFactory<AppDbContext> _db = App.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
    private readonly EsiPollingService _polling = App.Services.GetRequiredService<EsiPollingService>();
    private readonly EsiClient _esi = App.Services.GetRequiredService<EsiClient>();
    private const int OldAlliance = 99_900_009;
    private int _errorsSeen;

    private long Alpha => world.Alpha.Id;
    private long Bravo => world.Bravo.Id;
    private long Corp => world.Corp.Id;

    public async Task RunAsync()
    {
        // ── Sign in ──────────────────────────────────────────────────────────
        Check.Where = "sign-in";
        EsiFailureLog.Hold = TimeSpan.FromSeconds(3);
        await MarkErrorsAsync();   // what start-up logged without a network is not this check's business

        // The first standings call for Alpha meets a server in trouble.
        var standings503 = web.Arm("characters/{}/standings", Alpha,
            () => FakeResponse.Error(503, "The datasource tranquility is temporarily unavailable"));

        // The first project's detail fails and the second's is served: the poll succeeds, but its
        // walk did not finish, so the next poll must download the list again, not take a 304 on it.
        var detail500 = web.Arm("corporations/{}/projects/{}", Corp, () => FakeResponse.Error(500, "Internal Server Error"));

        await using (var db = await _db.CreateDbContextAsync())
        {
            await FakeSeed.MapAsync(db);
            await FakeSeed.OwnersAsync(db, world);

            // Signed in before their corporation changed alliance: the old one on record, and its contacts.
            await db.Characters.ExecuteUpdateAsync(s => s.SetProperty(c => c.AllianceId, OldAlliance));
            db.EsiContacts.Add(new ContactEntry { OwnerId = OldAlliance, OwnerType = "alliance", ContactId = 1, ContactType = "alliance", Standing = 10 });
            await db.SaveChangesAsync();
        }

        // The first member to ask for the alliance's contacts is refused; the next one gets them.
        web.Arm("alliances/{}/contacts", FakeWorld.AllianceId, () => FakeResponse.Error(403, "Forbidden"));
        FakeSeed.Register(_esi, world);
        var signedIn = DateTimeOffset.UtcNow;
        Console.WriteLine("signed in    Pilot Alpha, Pilot Bravo, Pilot Charlie (revoked), Made-Up Industries");

        // ── The first full pass ──────────────────────────────────────────────
        Check.Where = "first pass";
        var charKeys = _polling.CharacterEndpointInfos.Select(e => e.Key).ToList();
        var corpKeys = _polling.CorpEndpointInfos.Select(e => e.Key).ToList();
        string[] gated = ["char.location", "char.ship"];   // Bravo's sign-in does not cover them
        var expected = charKeys.Select(k => (Alpha, "character", k))
            .Concat(charKeys.Except(gated).Select(k => (Bravo, "character", k)))
            .Concat(corpKeys.Select(k => ((long)Corp, "corporation", k)))
            .ToHashSet();

        var complete = await Until(async () =>
        {
            var have = await RecordsAsync();
            return expected.All(e => have.ContainsKey(e));
        }, 180);
        var records = await RecordsAsync();
        if (!Check.That(complete, "not every endpoint was polled within 180 s of signing in"))
            foreach (var missing in expected.Where(e => !records.ContainsKey(e)).OrderBy(e => e.Item3))
                Check.Note($"never polled: {missing.Item3} for {missing.Item1}");
        Console.WriteLine($"first pass   {(DateTimeOffset.UtcNow - signedIn).TotalSeconds:0.0} s, {records.Count} endpoint record(s)");

        // Every answer as the fake gave it: 200, but for the three it was told to refuse.
        foreach (var e in expected.Where(records.ContainsKey))
        {
            var want = e switch
            {
                (_, _, "char.standings") when e.Item1 == Alpha => 503,
                (_, _, "char.medals")    when e.Item1 == Bravo => 403,
                (_, _, "corp.medals")                            => 403,
                _                                                => 200,
            };
            Check.Equal(want, records[e].LastStatusCode, $"{e.Item3} for {e.Item1}: last status");
        }
        Check.That(standings503.Fired.IsCompleted, "Alpha's standings were never asked for, so the 503 was never served");
        Check.That(detail500.Fired.IsCompleted, "the corporation's project detail was never asked for, so the 500 was never served");

        await DataAsync();
        await ScopesAsync();
        await CachingAsync(records);

        // ── When ESI says no ─────────────────────────────────────────────────
        Check.Where = "faults";
        await Task.WhenAll(RetryAfter503Async(), NotModifiedAsync(), RateLimitedAsync(), TokensAsync());
        await ErrorLimitAsync();
        await LateWorkAsync();
        await DowntimeAsync();

        Check.Where = "end";
        await ErrorLogAsync();
        foreach (var (path, n) in web.Unmatched.OrderBy(p => p.Key))
            Check.Note($"no route in the fake (refused like any other request): {path} ×{n}");
    }

    // ── What was stored ──────────────────────────────────────────────────────

    private async Task DataAsync()
    {
        Check.Where = "data";
        await using var db = await _db.CreateDbContextAsync();

        foreach (var p in new[] { world.Alpha, world.Bravo })
        {
            var id = p.Id;
            var who = p.Name;

            Check.Equal(p.Skills.Count, await db.EsiSkills.CountAsync(s => s.CharacterId == id), $"{who}: skills");
            Check.Equal(p.Skills.Sum(s => s.SkillpointsInSkill), await db.EsiSkills.Where(s => s.CharacterId == id).SumAsync(s => s.SkillpointsInSkill), $"{who}: skill points");
            Check.Equal(p.SkillQueue.Count, await db.EsiSkillQueue.CountAsync(s => s.CharacterId == id), $"{who}: skill queue");
            Check.Equal((decimal)p.WalletBalance,
                (await db.EsiWalletBalances.AsNoTracking().FirstOrDefaultAsync(b => b.OwnerId == id && b.OwnerType == "character"))?.Balance,
                $"{who}: wallet balance");
            Check.Equal(p.Journal.Count, await db.EsiWalletJournal.CountAsync(j => j.OwnerId == id && j.OwnerType == "character"), $"{who}: journal entries (paged by {FakeEsi.JournalPage})");
            Check.Equal(p.Transactions.Count, await db.EsiWalletTransactions.CountAsync(t => t.OwnerId == id && t.OwnerType == "character"), $"{who}: transactions");
            Check.Equal(p.Jobs.Count, await db.EsiIndustryJobs.CountAsync(j => j.OwnerId == id && j.OwnerType == "character"), $"{who}: industry jobs");
            Check.Equal(p.Orders.Count, await db.EsiMarketOrders.CountAsync(o => o.OwnerId == id && o.OwnerType == "character" && !o.IsHistory), $"{who}: open orders");
            Check.Equal(p.OrderHistory.Count, await db.EsiMarketOrders.CountAsync(o => o.OwnerId == id && o.OwnerType == "character" && o.IsHistory), $"{who}: order history (paged by {FakeEsi.HistoryPage})");
            Check.Equal(p.Blueprints.Count, await db.EsiBlueprints.CountAsync(b => b.OwnerId == id && b.OwnerType == "character"), $"{who}: blueprints");
            Check.Equal(p.Contracts.Count, await db.EsiContracts.CountAsync(c => c.OwnerId == id && c.OwnerType == "character"), $"{who}: contracts");
            Check.Equal(p.Clones.JumpClones.Count, await db.EsiJumpClones.CountAsync(c => c.CharacterId == id), $"{who}: jump clones");
            Check.Equal(p.Implants.Count, await db.EsiImplants.CountAsync(i => i.CharacterId == id), $"{who}: implants");
            Check.Equal(p.Mining.Count, await db.EsiMining.CountAsync(m => m.CharacterId == id), $"{who}: mining days");
            Check.Equal(p.Notifications.Count, await db.EsiNotifications.CountAsync(n => n.CharacterId == id), $"{who}: notifications");
            Check.Equal(p.Contacts.Count, await db.EsiContacts.CountAsync(c => c.OwnerId == id && c.OwnerType == "character"), $"{who}: contacts");
            Check.Equal(p.Killmails.Count, await db.EsiKillMailRefs.CountAsync(k => k.OwnerId == id && k.OwnerType == "character"), $"{who}: killmails");
            Check.Equal(p.Colonies.Count, await db.EsiPlanetaryColonies.CountAsync(c => c.CharacterId == id), $"{who}: colonies");
            Check.Equal(p.Research.Count, await db.EsiAgentResearch.CountAsync(r => r.CharacterId == id), $"{who}: agent research");
            Check.Equal(p.Loyalty.Count, await db.EsiLoyaltyPoints.CountAsync(l => l.CharacterId == id), $"{who}: loyalty points");
            Check.Equal(p.Titles.Count, await db.EsiTitles.CountAsync(t => t.CharacterId == id), $"{who}: titles");
            Check.Equal(p.RoleCount, await db.EsiRoles.CountAsync(r => r.CharacterId == id), $"{who}: roles");
            Check.Equal(p.Fittings.Count, await db.EsiFittings.CountAsync(f => f.CharacterId == id), $"{who}: fittings");
            Check.Equal(p.Fittings.Sum(f => f.Items.Count), await db.EsiFittingItems.CountAsync(i => db.EsiFittings.Any(f => f.CharacterId == id && f.FittingId == i.FittingId)), $"{who}: fitting items");
            Check.Equal(p.Mail.Count, await db.EsiMailHeaders.CountAsync(m => m.CharacterId == id), $"{who}: mail headers");
            Check.Equal(p.Dens.Count, await db.EsiMercenaryDens.CountAsync(d => d.CharacterId == id), $"{who}: mercenary dens");
            Check.Equal(p.Operations.Count, await db.EsiMercenaryOperations.CountAsync(o => o.CharacterId == id), $"{who}: mercenary operations");
            Check.That(await db.EsiCharacterAttributes.AnyAsync(a => a.CharacterId == id && a.Intelligence == p.Attributes.Intelligence), $"{who}: attributes not stored as served");
            Check.That(await db.EsiCloneStates.AnyAsync(c => c.CharacterId == id && c.HomeLocationId == p.Clones.HomeLocation.LocationId), $"{who}: home station not stored");
            Check.That(await db.EsiCharacterFatigues.AnyAsync(f => f.CharacterId == id), $"{who}: jump fatigue not stored");

            // Every mail's body, fetched after its header; the sender's name from universe/names.
            var bodies = await db.EsiMailBodies.CountAsync(b => db.EsiMailHeaders.Any(h => h.CharacterId == id && h.MailId == b.MailId));
            Check.Equal(p.Mail.Count, bodies, $"{who}: mail bodies");
            Check.That(await db.EsiMailHeaders.AllAsync(h => h.CharacterId != id || h.FromName == "Trader Zulu"), $"{who}: a mail's sender was not named");
        }

        // Medals: Alpha's stored; Bravo's sign-in does not cover them and ESI said 403.
        Check.Equal(world.Alpha.Medals.Count, await db.EsiMedals.CountAsync(m => m.CharacterId == Alpha), "Pilot Alpha: medals");
        Check.Equal(0, await db.EsiMedals.CountAsync(m => m.CharacterId == Bravo), "Pilot Bravo: medals (403, nothing stored)");

        // Assets: two pages of them, plus the hull Alpha is flying, which ESI leaves out in space.
        var alphaAssets = await db.EsiAssets.AsNoTracking().Where(a => a.OwnerId == Alpha && a.OwnerType == "character").ToListAsync();
        Check.Equal(world.Alpha.Assets.Count + 1, alphaAssets.Count, $"Pilot Alpha: assets (paged by {FakeEsi.AssetPage}, and the active ship)");
        var ship = alphaAssets.FirstOrDefault(a => a.ItemId == world.Alpha.Ship.ShipItemId);
        if (Check.That(ship is not null, "Pilot Alpha: the ship they are flying was not added to the assets"))
        {
            Check.Equal("ActiveShip", ship!.LocationFlag, "Pilot Alpha: the active ship's flag");
            Check.Equal((long)FakeWorld.SysAlpha, ship.RootLocationId, "Pilot Alpha: the active ship is where they are");
        }
        var inBox = alphaAssets.FirstOrDefault(a => a.TypeId == FakeWorld.MinA);
        if (Check.That(inBox is not null, "Pilot Alpha: the minerals in the container are missing"))
        {
            Check.Equal(FakeWorld.Hub, inBox!.RootLocationId, "Pilot Alpha: minerals in a container are in the container's station");
            Check.Equal((int?)FakeWorld.Region, inBox.RegionId, "Pilot Alpha: the station's region");
        }
        var inCitadel = alphaAssets.FirstOrDefault(a => a.TypeId == FakeWorld.MinB);
        if (Check.That(inCitadel is not null, "Pilot Alpha: the minerals in the citadel are missing"))
            Check.Equal("other", inCitadel!.RootLocationType, "Pilot Alpha: minerals in a citadel are in a structure");

        // The citadel, looked up through Alpha's token.
        var citadel = await db.EsiStructureNames.AsNoTracking().FirstOrDefaultAsync(s => s.StructureId == FakeWorld.Citadel);
        if (Check.That(citadel is not null, "the citadel was never looked up"))
        {
            Check.Equal(FakeWorld.CitadelName, citadel!.Name, "the citadel's name");
            Check.Equal(FakeWorld.SysAlpha, citadel.SolarSystemId, "the citadel's system");
            Check.Equal((long)FakeWorld.AllianceId, citadel.AllianceId, "the citadel owner's alliance");
        }

        // The alliance's contacts, read through a member.
        Check.Equal(2, await db.EsiContacts.CountAsync(c => c.OwnerId == FakeWorld.AllianceId && c.OwnerType == "alliance"), "alliance contacts");
        Check.Equal(0, await db.EsiContacts.CountAsync(c => c.OwnerId == OldAlliance), "contacts of the alliance the corporation left");
        Check.Equal(0, await db.Characters.CountAsync(c => c.AllianceId == OldAlliance), "characters still on record in the alliance their corporation left");
        var asked = web.Seen.Where(s => s.Route == "alliances/{}/contacts").Select(s => (s.Owner, s.Status)).ToList();
        Check.That(asked is [(FakeWorld.AllianceId, 403), (FakeWorld.AllianceId, 200)], $"alliance contacts asked for: {string.Join(", ", asked)}; one refusal, then the next member");
        Check.Equal(1, await db.AppErrors.CountAsync(e => e.Id > _errorsSeen && e.Context == $"alliance contacts for {FakeWorld.AllianceId}" && e.Severity == (int)LogSeverity.Warning), "the refusal said once, as a warning");

        // Where Alpha is: online, in space, in the fake hull.
        var status = await db.CharacterStatuses.AsNoTracking().FirstOrDefaultAsync(s => s.CharacterId == Alpha);
        if (Check.That(status is not null, "Pilot Alpha: no live status"))
        {
            Check.That(status!.Online, "Pilot Alpha: not online");
            Check.Equal((int?)FakeWorld.SysAlpha, status.SolarSystemId, "Pilot Alpha: system");
            Check.Equal((int?)FakeWorld.Hull, status.ShipTypeId, "Pilot Alpha: ship type");
            Check.Equal(world.Alpha.Ship.ShipName, status.ShipName, "Pilot Alpha: ship name");
        }

        // A colony and its layout; a den with its infomorphs.
        Check.That(await db.EsiPlanetaryLayouts.AnyAsync(l => l.CharacterId == Alpha && l.PlanetId == FakeWorld.Planet), "Pilot Alpha: the colony's layout was not stored");
        Check.Equal(2, await db.EsiPlanetaryPins.CountAsync(p => p.CharacterId == Alpha), "Pilot Alpha: colony pins");
        Check.Equal(world.Alpha.Dens[0].Infomorphs, (await db.EsiMercenaryDens.AsNoTracking().FirstOrDefaultAsync(d => d.CharacterId == Alpha))?.Infomorphs, "Pilot Alpha: den infomorphs");

        // ── The corporation ──────────────────────────────────────────────────
        var c = world.Corp;
        long corp = Corp;
        Check.Equal(c.Wallets.Count, await db.EsiWalletBalances.CountAsync(b => b.OwnerId == corp && b.OwnerType == "corporation"), "corp: wallet divisions");
        Check.Equal((decimal)c.Wallets[0].Balance, (await db.EsiWalletBalances.AsNoTracking().FirstOrDefaultAsync(b => b.OwnerId == corp && b.Division == 1))?.Balance, "corp: master wallet");
        Check.Equal(c.HangarDivisions.Count + c.WalletDivisions.Count, await db.EsiCorpDivisions.CountAsync(d => d.CorporationId == corp), "corp: division names");
        Check.Equal(c.Journal.Values.Sum(j => j.Count), await db.EsiWalletJournal.CountAsync(j => j.OwnerId == corp && j.OwnerType == "corporation"), "corp: journal entries");
        Check.Equal(c.Transactions.Values.Sum(t => t.Count), await db.EsiWalletTransactions.CountAsync(t => t.OwnerId == corp && t.OwnerType == "corporation"), "corp: transactions");
        Check.Equal(c.Jobs.Count, await db.EsiIndustryJobs.CountAsync(j => j.OwnerId == corp && j.OwnerType == "corporation"), "corp: industry jobs");
        Check.Equal(c.Orders.Count, await db.EsiMarketOrders.CountAsync(o => o.OwnerId == corp && o.OwnerType == "corporation" && !o.IsHistory), "corp: open orders");
        Check.Equal(c.OrderHistory.Count, await db.EsiMarketOrders.CountAsync(o => o.OwnerId == corp && o.OwnerType == "corporation" && o.IsHistory), "corp: order history");
        Check.Equal(c.Assets.Count, await db.EsiAssets.CountAsync(a => a.OwnerId == corp && a.OwnerType == "corporation"), "corp: assets");
        Check.Equal(c.Blueprints.Count, await db.EsiBlueprints.CountAsync(b => b.OwnerId == corp && b.OwnerType == "corporation"), "corp: blueprints");
        Check.Equal(c.Contracts.Count, await db.EsiContracts.CountAsync(x => x.OwnerId == corp && x.OwnerType == "corporation"), "corp: contracts");
        Check.Equal(c.Contacts.Count, await db.EsiContacts.CountAsync(x => x.OwnerId == corp && x.OwnerType == "corporation"), "corp: contacts");
        Check.Equal(c.Standings.Count, await db.EsiStandings.CountAsync(s => s.OwnerId == corp && s.OwnerType == "corporation"), "corp: standings");
        Check.Equal(c.Structures.Count, await db.EsiCorpStructures.CountAsync(s => s.CorporationId == corp), "corp: structures");
        Check.Equal(c.Structures.Sum(s => s.Services.Count), await db.EsiCorpStructureServices.CountAsync(s => s.CorporationId == corp), "corp: structure services");
        Check.Equal(c.Facilities.Count, await db.EsiCorpFacilities.CountAsync(f => f.CorporationId == corp), "corp: facilities");
        Check.Equal(c.Members.Count, await db.EsiCorpMembers.CountAsync(m => m.CorporationId == corp), "corp: members");
        Check.Equal(c.Tracking.Count, await db.EsiCorpMemberTracking.CountAsync(m => m.CorporationId == corp), "corp: member tracking");
        Check.Equal(c.Titles.Count, await db.EsiCorpTitles.CountAsync(t => t.CorporationId == corp), "corp: titles");
        Check.Equal(0, await db.EsiCorpMedals.CountAsync(m => m.CorporationId == corp), "corp: medals (403, nothing stored)");
        Check.That(await db.EsiCorpFuelBays.AnyAsync(f => f.CorporationId == corp && f.LocationId == FakeWorld.Citadel), "corp: the citadel's fuel bay was not recorded");

        // A 403 for a scope the token lacks: the endpoint is put on the corporation's denied list,
        // and not asked again.
        var denied = (await db.Corporations.AsNoTracking().FirstAsync(x => x.Id == world.Corp.Id)).DeniedEndpoints;
        Check.That(denied.Split(',').Contains("corp.medals"), $"corp: the medals 403 did not put corp.medals on the denied list (it is '{denied}')");
    }

    /// <summary>What each sign-in may do, as the app recorded and used it.</summary>
    private async Task ScopesAsync()
    {
        Check.Where = "scopes";

        // Bravo's sign-in has no location scopes: the app never asks where Bravo is or what Bravo flies.
        var bravoAsked = web.Seen.Where(s => s.Owner == Bravo && s.Route is "characters/{}/location" or "characters/{}/ship").ToList();
        Check.That(bravoAsked.Count == 0,
            $"Pilot Bravo's sign-in has no location scopes, yet the app asked ESI {bravoAsked.Count} time(s): "
            + string.Join(", ", bravoAsked.Select(s => $"{s.Route} → {s.Status}").Distinct()));

        // A 403 is asked once, not every cycle.
        Check.Equal(1, web.Seen.Count(s => s.Owner == Bravo && s.Route == "characters/{}/medals"), "Pilot Bravo: medals asked (403)");
        Check.Equal(1, web.Seen.Count(s => s.Owner == Corp && s.Route == "corporations/{}/medals"), "corp: medals asked (403)");

        // Nothing was sent that the fake had to refuse for a reason the app could have known.
        foreach (var refused in web.Seen.Where(s => s.Status == 401).GroupBy(s => s.Route))
            Check.Fail($"{refused.Count()} request(s) to {refused.Key} were sent without a token the SSO issued (401)");
        foreach (var wrong in web.Seen.Where(s => s.Status == 403 && !s.Faulted && s.Route is not ("characters/{}/medals" or "corporations/{}/medals")).GroupBy(s => s.Route))
            Check.Fail($"{wrong.Count()} request(s) to {wrong.Key} were refused 403 (owner or scope)");
    }

    /// <summary>ESI's cache headers, kept for the next call.</summary>
    private async Task CachingAsync(Dictionary<(long, string, string), ApiCallRecord> records)
    {
        Check.Where = "caching";
        var skills = records[(Alpha, "character", "char.skills")];
        var served = web.Seen.LastOrDefault(s => s.Owner == Alpha && s.Route == "characters/{}/skills" && s.Status == 200);
        Check.That(skills.ExpiresAt is { } e && served is not null && Math.Abs((e - served.At.AddSeconds(120)).TotalSeconds) < 2,
            $"char.skills: Expires not kept (record {skills.ExpiresAt:O}, served {served?.At.AddSeconds(120):O})");
        Check.Equal(served?.ETag, skills.ETag, "char.skills: ETag kept");

        await Task.CompletedTask;
    }

    // ── Faults ───────────────────────────────────────────────────────────────

    /// <summary>A 503 fails the call and stores nothing; asked again, it succeeds.</summary>
    private async Task RetryAfter503Async()
    {
        await using (var db = await _db.CreateDbContextAsync())
            Check.Equal(0, await db.EsiStandings.CountAsync(s => s.OwnerId == Alpha && s.OwnerType == "character"), "503: Pilot Alpha's standings stored from a failed call");

        _polling.ResetCallTime("char.standings");
        var ok = await Until(async () => (await RecordAsync(Alpha, "character", "char.standings"))?.LastStatusCode == 200, 60);
        Check.That(ok, "503: Pilot Alpha's standings were not asked again after \"poll now\", or failed again");
        await using (var db = await _db.CreateDbContextAsync())
            Check.Equal(world.Alpha.Standings.Count, await db.EsiStandings.CountAsync(s => s.OwnerId == Alpha && s.OwnerType == "character"), "503: Pilot Alpha's standings after the retry");
        Check.Equal(2, web.Seen.Count(s => s.Owner == Alpha && s.Route == "characters/{}/standings"), "503: Pilot Alpha's standings asked (503, then 200)");
    }

    /// <summary>The projects list is revalidated with its ETag, and a 304 keeps what is stored.</summary>
    private async Task NotModifiedAsync()
    {
        // The first pass: the list served, its first project's detail failed, so the walk did not finish.
        var first = web.Seen.FirstOrDefault(s => s.Route == "corporations/{}/projects" && s.Status == 200);
        Check.That(first?.ETag is not null, "304: the projects list was never served with an ETag");

        // Asked again: the whole list, without If-None-Match, and the detail that failed.
        var before = DateTimeOffset.UtcNow;
        _polling.ResetCallTime("corp.projects");
        var full = await Until(async () => (await RecordAsync(Corp, "corporation", "corp.projects")) is { LastStatusCode: 200 } r && r.LastCalledAt > before, 60);
        Check.That(full, "304: the projects poll did not succeed after \"poll now\"");
        var second = web.Seen.LastOrDefault(s => s.Route == "corporations/{}/projects");
        Check.That(second is not null && second.At > before && second.IfNoneMatch is null && second.Status == 200,
            $"304: after an unfinished walk the list was asked with If-None-Match '{second?.IfNoneMatch}' and got {second?.Status}: the failed project would wait for the list to change");
        var projectCount = world.Corp.Projects.Count;
        // A project no longer active is stored once, whole, and not asked about again.
        var details = projectCount + world.Corp.Projects.Count(p => p.State == "Active");
        Check.Equal(details, web.Seen.Count(s => s.Route == "corporations/{}/projects/{}"), "304: project details asked (one failed, then the active ones again)");
        await using (var db = await _db.CreateDbContextAsync())
        {
            Check.Equal(world.Corp.Projects.Count, await db.EsiCorpProjects.CountAsync(p => p.CorporationId == world.Corp.Id), "corp: projects");
            Check.Equal(projectCount * world.Corp.Contributors.Count, await db.EsiCorpProjectContributors.CountAsync(p => p.CorporationId == world.Corp.Id), "corp: project contributors");
        }

        // And again: the walk finished, so now the list is revalidated and answered 304.
        _polling.ResetCallTime("corp.projects");
        var ok = await Until(async () => (await RecordAsync(Corp, "corporation", "corp.projects"))?.LastStatusCode == 304, 60);
        Check.That(ok, "304: the projects list was not revalidated after a finished walk");
        var third = web.Seen.LastOrDefault(s => s.Route == "corporations/{}/projects");
        Check.That(third is not null && third.IfNoneMatch == second?.ETag && third.Status == 304,
            $"304: the third projects call sent If-None-Match '{third?.IfNoneMatch}' (served '{second?.ETag}') and got {third?.Status}");
        Check.Equal(details, web.Seen.Count(s => s.Route == "corporations/{}/projects/{}"), "304: project details asked after the 304 (no more)");
        // The projects list says it keeps a YEAR; the app does not believe it, and comes back within its own interval.
        var projects = (await RecordAsync(Corp, "corporation", "corp.projects"))!;
        var info = _polling.CorpEndpointInfos.First(e => e.Key == "corp.projects");
        var due = _polling.NextDueAt(info.Key, info.MinSeconds, info.DefaultSeconds, projects.LastCalledAt, projects.ExpiresAt);
        Check.That(projects.ExpiresAt > DateTimeOffset.UtcNow.AddDays(300), $"corp.projects: the year-long Expires was not recorded ({projects.ExpiresAt:O})");
        Check.That(due is { } d && d <= projects.LastCalledAt.AddHours(6), $"corp.projects: next poll {due:O} believes a year-long Expires");

        await using var db2 = await _db.CreateDbContextAsync();
        Check.Equal(world.Corp.Projects.Count, await db2.EsiCorpProjects.CountAsync(p => p.CorporationId == world.Corp.Id), "304: projects kept");
    }

    /// <summary>A 429 with Retry-After: nothing goes to that route until it has passed.</summary>
    private async Task RateLimitedAsync()
    {
        const int retryAfter = 12;
        var fault = web.Arm("characters/{}/location", Alpha, () => new FakeResponse
        {
            Status = 429, CacheSeconds = 0, Body = """{"error":"Too many requests"}""",
            Headers = { ["Retry-After"] = $"{retryAfter}", ["X-Ratelimit-Group"] = "char-location", ["X-Ratelimit-Limit"] = "1200/15m", ["X-Ratelimit-Remaining"] = "0" },
        });
        if (!Check.That(await Fired(fault, 40), "429: Pilot Alpha's location was not asked for within 40 s")) return;
        var at = fault.Fired.Result;

        var next = await UntilSeen(s => s.Owner == Alpha && s.Route == "characters/{}/location" && s.At > at, 60);
        if (!Check.That(next is not null, "429: Pilot Alpha's location was never asked again")) return;
        var gap = (next!.At - at).TotalSeconds;
        Check.That(gap >= retryAfter - 0.5, $"429: Pilot Alpha's location asked again {gap:0.0} s after a Retry-After of {retryAfter} s");
        Check.Equal(200, next.Status, "429: the location call after the wait");
        Console.WriteLine($"429          asked again after {gap:0.0} s (Retry-After {retryAfter} s)");
    }

    /// <summary>Refreshed tokens: rotated, their scopes recorded; a revoked one retired and never asked again.</summary>
    private async Task TokensAsync()
    {
        // Alpha's tokens last a minute, so the app has refreshed at least twice by now or soon will.
        var twice = await Until(() => Task.FromResult(web.Sso.Refreshes.Count(r => r.RefreshToken.StartsWith("rt-alpha", StringComparison.Ordinal) && r.Status == 200) >= 2), 90);
        Check.That(twice, "tokens: Pilot Alpha's one-minute token was not refreshed a second time within 90 s");
        Check.That(web.Sso.Refreshes.Any(r => r.RefreshToken == "rt-alpha-2"), "tokens: the rotated refresh token was never used");

        // The rotated refresh token and the token's real scopes, written back.
        var rotated = await Until(async () =>
        {
            await using var db = await _db.CreateDbContextAsync();
            var a = await db.Characters.AsNoTracking().FirstAsync(c => c.Id == Alpha);
            return a.RefreshToken == "rt-alpha-2" && !a.HasScope(FakeWorld.StaleScope);
        }, 20);
        await using (var db = await _db.CreateDbContextAsync())
        {
            var a = await db.Characters.AsNoTracking().FirstAsync(c => c.Id == Alpha);
            Check.That(rotated, $"tokens: Pilot Alpha's row has refresh token '{a.RefreshToken}' and the stale scope {(a.HasScope(FakeWorld.StaleScope) ? "kept" : "dropped")}");
            Check.Equal(world.Alpha.Account.Scopes.Count, a.GrantedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, "tokens: Pilot Alpha's scopes, from the token");

            // Charlie: refused once by the SSO, retired, and never asked again.
            var c = await db.Characters.AsNoTracking().FirstAsync(x => x.Id == world.Charlie.CharacterId);
            Check.Equal("", c.RefreshToken, "tokens: Pilot Charlie's revoked refresh token cleared");
            Check.That(c.TokenError.Length > 0, "tokens: Pilot Charlie's row does not say why");
        }
        Check.Equal(1, web.Sso.Refreshes.Count(r => r.RefreshToken == "rt-charlie"), "tokens: Pilot Charlie's revoked token offered to the SSO");
        Check.Equal(0, web.Seen.Count(s => s.Owner == world.Charlie.CharacterId), "tokens: ESI calls for Pilot Charlie");
        await using (var db = await _db.CreateDbContextAsync())
            Check.Equal(0, await db.EsiCallRecords.CountAsync(r => r.OwnerId == world.Charlie.CharacterId && r.LastStatusCode == 200 && r.Endpoint != "char.planets.layouts"),
                "tokens: successful call records for Pilot Charlie");
    }

    /// <summary>A 420: ESI's error limit is spent, and nothing with a token goes out until it resets.</summary>
    private async Task ErrorLimitAsync()
    {
        const int reset = 8;
        var fault = web.Arm("characters/{}/ship", Alpha, () => new FakeResponse
        {
            Status = 420, CacheSeconds = 0, Body = """{"error":"This software has exceeded the error limit for ESI."}""",
            Headers = { ["X-Esi-Error-Limit-Remain"] = "0", ["X-Esi-Error-Limit-Reset"] = $"{reset}" },
        });
        if (!Check.That(await Fired(fault, 40), "420: Pilot Alpha's ship was not asked for within 40 s")) return;
        var at = fault.Fired.Result;

        var after = await UntilSeen(s => s.TokenCharacter is not null && s.At > at.AddSeconds(reset), 60);
        Check.That(after is not null, "420: nothing with a token was sent after the error limit reset");

        // ⚠️ A second of grace: a call already past its checks when the 420 landed may still arrive.
        var during = web.Seen.Where(s => s.TokenCharacter is not null && s.At > at.AddSeconds(1) && s.At < at.AddSeconds(reset)).ToList();
        Check.That(during.Count == 0,
            $"420: {during.Count} call(s) with a token went out while the error limit was spent: "
            + string.Join(", ", during.Select(s => $"{s.Route} +{(s.At - at).TotalSeconds:0.0}s").Distinct().Take(8)));
        Console.WriteLine($"420          next call with a token {(after is null ? "never" : $"after {(after.At - at).TotalSeconds:0.0} s")} (reset {reset} s)");
    }

    /// <summary>Work that follows the polls on loops of its own: killmail bodies, contract items.</summary>
    private async Task LateWorkAsync()
    {
        Check.Where = "follow-on";
        var kill = await Until(async () =>
        {
            await using var db = await _db.CreateDbContextAsync();
            return await db.KillMailDetails.AnyAsync(k => k.KillMailId == world.Kill.KillmailId);
        }, 60);
        Check.That(kill, "Pilot Alpha's killmail was never fetched in full");

        var ids = world.Alpha.ContractItems.Keys.ToList();
        var items = await Until(async () =>
        {
            await using var db = await _db.CreateDbContextAsync();
            return await db.EsiContractItems.Where(i => ids.Contains(i.ContractId)).Select(i => i.ContractId).Distinct().CountAsync() == ids.Count;
        }, 90);
        Check.That(items, "Pilot Alpha's contract items were not fetched within 90 s");
    }

    /// <summary>
    /// Tranquility goes down while the projects are being read: the call that finds it gone, the ones
    /// not sent after it and the poll they were part of leave nothing in the error log. A 503 that was
    /// not downtime is still there.
    /// </summary>
    private async Task DowntimeAsync()
    {
        Check.Where = "downtime";
        await using (var db = await _db.CreateDbContextAsync())
            Check.Equal(1, await db.AppErrors.CountAsync(e => e.Id > _errorsSeen && e.Context == $"char.standings:{Alpha}"), "a 503 with the server up: errors logged");

        // The list changed, so its three active projects are read again; the first meets the downtime.
        var asked = web.Seen.Count(s => s.Route == "corporations/{}/projects/{}");
        var record = await RecordAsync(Corp, "corporation", "corp.projects");
        web.Arm("corporations/{}/projects", Corp, () => FakeResponse.Json(new
        {
            cursor = new { },
            projects = world.Corp.Projects.Select(p => new { id = p.Id, name = p.Name, state = p.State, last_modified = p.LastModified }),
        }));
        var gone = web.Arm("corporations/{}/projects/{}", Corp, () =>
        {
            _esi.ServerOffline = true;
            return FakeResponse.Error(504, "Timeout contacting tranquility");
        });
        _polling.ResetCallTime("corp.projects");
        if (!Check.That(await Fired(gone, 40), "the corporation's project detail was not asked for within 40 s")) return;

        await Task.Delay(EsiFailureLog.Hold + TimeSpan.FromSeconds(3));
        Check.Equal(asked + 1, web.Seen.Count(s => s.Route == "corporations/{}/projects/{}"), "project details asked: the one that found the server gone");
        Check.Equal(record?.LastCalledAt, (await RecordAsync(Corp, "corporation", "corp.projects"))?.LastCalledAt, "the projects poll cut short: when it was last called");
        await using (var db = await _db.CreateDbContextAsync())
        {
            var logged = await db.AppErrors.Where(e => e.Id > _errorsSeen && (e.Message.Contains("HTTP 503 ") || e.Message.Contains("HTTP 504"))).Select(e => e.Context + ": " + e.Message).ToListAsync();
            Check.That(logged.Count == 0, $"downtime logged as errors: {string.Join("; ", logged)}");
        }
        _esi.ServerOffline = false;
        Console.WriteLine("downtime     nothing logged");
    }

    // ── The error log ────────────────────────────────────────────────────────

    /// <summary>Skips what start-up logged, so the end of the run reads only what came after.</summary>
    private async Task MarkErrorsAsync()
    {
        await using var db = await _db.CreateDbContextAsync();
        _errorsSeen = await db.AppErrors.MaxAsync(e => (int?)e.Id) ?? 0;
    }

    /// <summary>
    /// Every error logged since signing in is one the run caused on purpose, or the network the check
    /// refuses: anything else is the app failing at something ESI answered properly.
    /// </summary>
    private async Task ErrorLogAsync()
    {
        await Task.Delay(500);   // the logger writes after the fact
        await using var db = await _db.CreateDbContextAsync();
        var rows = await db.AppErrors.AsNoTracking().Where(e => e.Id > _errorsSeen).OrderBy(e => e.Id).ToListAsync();

        string[] meant =
        [
            $"char.standings:{Alpha}", $"char.medals:{Bravo}", $"corp.medals:{Corp}",
            $"char.location:{Alpha}", $"char.ship:{Alpha}", $"corp.projects", $"{world.Charlie.CharacterId}", world.Charlie.CharacterName,
        ];
        var network = 0;
        foreach (var e in rows)
        {
            var text = $"{e.Source} / {e.Context}: {e.Message} {e.InnerMessage}";
            if (e.Severity != (int)LogSeverity.Error) { Check.Note($"logged ({(LogSeverity)e.Severity}): {Trim(text)}"); continue; }

            if (text.Contains("127.0.0.1:9", StringComparison.Ordinal) || text.Contains("actively refused", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Connection refused", StringComparison.OrdinalIgnoreCase))
            { network++; continue; }
            if (meant.Any(m => e.Context.Contains(m, StringComparison.Ordinal) || e.Message.Contains(m, StringComparison.Ordinal)))
            { Check.Note($"logged, as meant: {Trim(text)}"); continue; }
            Check.Fail($"error logged: {Trim(text)}");
        }
        Check.That(true, "");
        Console.WriteLine($"error log    {rows.Count} entr(ies) since signing in, {network} of them the refused network");

        static string Trim(string s)
        {
            var first = s.Split('\n', 2)[0].Trim();
            return first.Length > 240 ? first[..240] + "…" : first;
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private async Task<Dictionary<(long, string, string), ApiCallRecord>> RecordsAsync()
    {
        await using var db = await _db.CreateDbContextAsync();
        return (await db.EsiCallRecords.AsNoTracking().ToListAsync())
            .ToDictionary(r => (r.OwnerId, r.OwnerType, r.Endpoint));
    }

    private async Task<ApiCallRecord?> RecordAsync(long owner, string type, string endpoint)
    {
        await using var db = await _db.CreateDbContextAsync();
        return await db.EsiCallRecords.AsNoTracking().FirstOrDefaultAsync(r => r.OwnerId == owner && r.OwnerType == type && r.Endpoint == endpoint);
    }

    private static async Task<bool> Until(Func<Task<bool>> condition, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            if (await condition()) return true;
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(500);
        }
    }

    private async Task<SeenRequest?> UntilSeen(Func<SeenRequest, bool> match, double seconds)
    {
        SeenRequest? found = null;
        await Until(() => Task.FromResult((found = web.Seen.FirstOrDefault(match)) is not null), seconds);
        return found;
    }

    private static async Task<bool> Fired(FakeFault fault, double seconds) =>
        await Task.WhenAny(fault.Fired, Task.Delay(TimeSpan.FromSeconds(seconds))) == fault.Fired;
}
