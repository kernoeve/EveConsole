using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Worklist;

/// <summary>Which slot pool an activity draws on. The three pools are independent in game.</summary>
public enum IndustryPool { Manufacturing, Reaction, Science }

/// <summary>
/// One character the worklist may hand a job to, with everything needed to decide whether it
/// should be them.
/// </summary>
public sealed class IndustryCandidate
{
    public required WorklistIndyChar Config { get; init; }

    /// <summary>
    /// The corporation this character is actually in.
    ///
    /// <para>Needed because "include corp assets" is not the same as "include every corporation's
    /// assets". A main sitting in a large alliance corp gives the app visibility of that corp's
    /// hangars, and none of it is the player's to build with or move.</para>
    /// </summary>
    public required long CorporationId { get; init; }

    /// <summary>Skill id to active level. Blueprint requirements are checked against this.</summary>
    public required Dictionary<int, int> Skills { get; init; }

    /// <summary>Free slots per pool: capacity from skills, less jobs currently occupying it.</summary>
    public required Dictionary<IndustryPool, int> FreeSlots { get; init; }
    public required Dictionary<IndustryPool, int> Capacity  { get; init; }

    /// <summary>
    /// How much industry capability this character represents, as the sum of their levels in
    /// every skill any blueprint gates on.
    ///
    /// Used to spend the least scarce character first. The alt who can build titans should not
    /// be filled with capital armour plates that anyone could have made, because their capacity
    /// is the one thing that cannot be substituted.
    /// </summary>
    public required int Capability { get; init; }

    public bool Runs(IndustryPool pool) => pool switch
    {
        IndustryPool.Manufacturing => Config.Manufacturing,
        IndustryPool.Reaction      => Config.Reactions,
        _                          => Config.Science,
    };

    public bool MeetsSkills(IReadOnlyList<SdeBlueprintSkill> required) =>
        required.All(r => Skills.GetValueOrDefault(r.SkillTypeId) >= r.Level);
}

/// <summary>
/// Works out who can run which job, and picks between them.
///
/// <para><b>Deterministic by construction.</b> Given the same characters, skills, running jobs
/// and demand, this produces the same assignments every time. Every ordering it depends on is
/// total: candidates sort by capability, then free slots, then character id; demand is walked in
/// a fixed order by the caller. Nothing consults a clock or a hash. That matters because the
/// worklist is regenerated on every refresh — assignments that shuffled between runs would make
/// the list unreadable, and would undermine the item keys, which deliberately exclude the
/// assigned character so that snooze and age survive a reassignment.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public class IndustryAssignmentService(
    IDbContextFactory<AppDbContext> dbFactory,
    AppErrorLogger                  errorLogger,
    EveConsole.Api.EsiClient?       esi = null)
{
    /// <summary>How often each character's corporation is asked of ESI again.</summary>
    private static readonly TimeSpan MembershipRefresh = TimeSpan.FromHours(1);
    private DateTimeOffset _membershipAsOf = DateTimeOffset.MinValue;

    /// <summary>
    /// Brings each character's corporation up to date, at most once an hour.
    ///
    /// <para>⚠️ The corporation was only recorded when a character was authorised, so an alt that
    /// changed corporation since went on being treated as able to use its old corporation's
    /// hangars and prints, and unable to use its new one's. What a character can build with is
    /// decided by the corporation it's in now (see <see cref="WorklistIndyCharReach"/>), so it's
    /// asked again here, before a build. The public affiliation call, no sign-in needed.</para>
    ///
    /// <para>Failures are logged and swallowed: the corporation on record is kept.</para>
    /// </summary>
    public async Task RefreshMembershipAsync(CancellationToken ct = default)
    {
        if (esi is null || DateTimeOffset.UtcNow - _membershipAsOf < MembershipRefresh) return;
        await _enrolGate.WaitAsync(ct);
        try
        {
            if (DateTimeOffset.UtcNow - _membershipAsOf < MembershipRefresh) return;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var characters = await db.Characters.ToListAsync(ct);
            if (characters.Count == 0) return;

            var found = await esi.GetAffiliationsAsync([.. characters.Select(c => c.Id)], ct);
            if (found.Count == 0) return;   // ESI not answering: try again next build

            var corpOf = found.ToDictionary(f => f.CharacterId, f => f.CorporationId);
            foreach (var c in characters)
                if (corpOf.TryGetValue(c.Id, out var corp) && corp != c.CorporationId) c.CorporationId = (int)corp;
            await db.SaveChangesAsync(ct);
            _membershipAsOf = DateTimeOffset.UtcNow;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(IndustryAssignmentService), nameof(RefreshMembershipAsync), ex);
        }
        finally { _enrolGate.Release(); }
    }

    // Each level of these adds one slot to its pool, on top of the one every character has.
    private const int MassProduction         = 3387;
    private const int AdvancedMassProduction = 24625;
    private const int MassReactions          = 45748;
    private const int AdvancedMassReactions  = 45749;
    private const int LaboratoryOperation    = 3406;
    private const int AdvancedLabOperation   = 24624;

    /// <summary>ESI activity ids, mapped to the slot pool they consume.</summary>
    public static IndustryPool PoolOf(int activityId) => activityId switch
    {
        1          => IndustryPool.Manufacturing,
        9 or 11    => IndustryPool.Reaction,
        _          => IndustryPool.Science,   // research, copying, invention
    };

    /// <summary>SDE activity names, as used by SdeBlueprintSkill/Product.</summary>
    public static string ActivityName(IndustryPool pool) => pool switch
    {
        IndustryPool.Manufacturing => "manufacturing",
        IndustryPool.Reaction      => "reaction",
        _                          => "copying",
    };

    /// <summary>
    /// Corporations whose hangars may be counted, or null when every one of them may.
    ///
    /// <para>Personal corporations only by default — the ones already flagged as the player's on
    /// the Corporations tab. Authorising a main in a large alliance corp hands the app that
    /// corp's whole hangar, and treating it as material makes every shortfall look filled.</para>
    /// </summary>
    public Task<HashSet<long>?> UsableCorporationsAsync(bool includeNonPersonal, CancellationToken ct = default)
        => BuildCache.GetOrAddAsync($"IndustryAssignment.Corps:{includeNonPersonal}", () => UsableCorporationsUncachedAsync(includeNonPersonal, ct));

    private async Task<HashSet<long>?> UsableCorporationsUncachedAsync(
        bool includeNonPersonal, CancellationToken ct)
    {
        if (includeNonPersonal) return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return (await db.Corporations.AsNoTracking()
                .Where(c => c.IsPersonal)
                .Select(c => (long)c.Id)
                .ToListAsync(ct))
            .ToHashSet();
    }

    /// <summary>
    /// Who the player owns blueprints through: every authorised character plus the usable corps.
    ///
    /// <para>Every character, not just the ones configured to run industry. Which alts run jobs is
    /// a scheduling choice; which alts own things is a fact about the account, and conflating them
    /// makes the tool recommend buying a blueprint it can see sitting in a trading alt's hangar.</para>
    /// </summary>
    public Task<PrintOwnership> PrintOwnershipAsync(bool includeNonPersonalCorps, CancellationToken ct = default)
        => BuildCache.GetOrAddAsync($"IndustryAssignment.Ownership:{includeNonPersonalCorps}", () => PrintOwnershipUncachedAsync(includeNonPersonalCorps, ct));

    private async Task<PrintOwnership> PrintOwnershipUncachedAsync(
        bool includeNonPersonalCorps, CancellationToken ct)
    {
        var corps = await UsableCorporationsAsync(includeNonPersonalCorps, ct);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var characters = (await db.Characters.AsNoTracking().Select(c => c.Id).ToListAsync(ct))
            .ToHashSet();

        return new PrintOwnership(characters, corps);
    }

    /// <summary>
    /// Gives any tracked character without an industry row one, with all three activities on.
    ///
    /// <para>⚠️ Insert-only. A row already present is left exactly as it is. The grid is where the
    /// player turns activities off, and re-asserting the defaults over an existing row would undo
    /// that on the next pass — switches appearing to reset themselves for no visible reason.</para>
    ///
    /// <para>All three on rather than none, because a character enrolled with nothing ticked can
    /// never be given a job: it would sit in the grid looking enabled and quietly contribute
    /// nothing. Clearing what you do not want is the visible act, matching how the rest of the
    /// tool defaults.</para>
    ///
    /// <para>⚠️ Called once before a worklist build, and by the settings grid — never from
    /// <see cref="LoadCandidatesAsync"/>. That runs inside every generator, and generators run in
    /// parallel, so each one raced to insert the same rows and whichever lost hit the unique index
    /// on CharacterId. The throw took out the losing generator's whole section, and took the
    /// industry settings view model down with it, leaving park, job lengths and asset scope blank.
    /// The lock below makes a second caller safe anyway; the placement is what makes it correct.</para>
    ///
    /// <para>Failures are logged and swallowed. Enrolling a character is a convenience, and it must
    /// never be able to stop the thing that asked for it from loading.</para>
    /// </summary>
    public async Task<int> EnrolMissingAsync(CancellationToken ct = default)
    {
        await _enrolGate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);

            var known = await db.WorklistIndyChars.AsNoTracking()
                .Select(c => c.CharacterId).ToListAsync(ct);

            var missing = await db.Characters.AsNoTracking()
                .Where(c => c.RefreshToken != "" && !known.Contains(c.Id))
                .Select(c => new { c.Id, c.Name })
                .ToListAsync(ct);

            if (missing.Count == 0) return 0;

            db.WorklistIndyChars.AddRange(missing.Select(m => new WorklistIndyChar
            {
                CharacterId   = m.Id,
                CharacterName = m.Name,
                Manufacturing = true,
                Reactions     = true,
                Science       = true,
            }));
            await db.SaveChangesAsync(ct);
            return missing.Count;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(IndustryAssignmentService), nameof(EnrolMissingAsync), ex);
            return 0;
        }
        finally { _enrolGate.Release(); }
    }

    private readonly SemaphoreSlim _enrolGate = new(1, 1);

    // Once per build: every generator asks, none of them changes a candidate — the job planner
    // copies FreeSlots before it decrements.
    public Task<List<IndustryCandidate>> LoadCandidatesAsync(CancellationToken ct = default)
        => BuildCache.GetOrAddAsync("IndustryAssignment.Candidates", () => LoadCandidatesUncachedAsync(ct));

    private async Task<List<IndustryCandidate>> LoadCandidatesUncachedAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var configs = await db.WorklistIndyChars.AsNoTracking().ToListAsync(ct);
        if (configs.Count == 0) return [];

        var charIds = configs.Select(c => c.CharacterId).ToList();

        var corpOf = await db.Characters.AsNoTracking()
            .Where(c => charIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => (long)c.CorporationId, ct);

        // ⚠️ With levels finished while logged out: ESI goes on reporting the old level until the
        // character logs in, and a slot skill finished that way was planned without its slot.
        var skills = await SkillLevels.LoadAsync(db, charIds, null, ct);

        // Only skills some blueprint actually gates on count toward capability — total SP would
        // rank a combat pilot above a dedicated industrialist.
        var gatingSkills = (await db.SdeBlueprintSkills.AsNoTracking()
            .Select(s => s.SkillTypeId).Distinct().ToListAsync(ct)).ToHashSet();

        // Jobs occupying a slot right now. "delivered" is finished and collected; everything
        // else in the live set still holds its slot, including "ready" — the output is waiting
        // to be picked up and the slot is not free until it is.
        var running = (await db.EsiIndustryJobs.AsNoTracking()
                .Where(j => j.Status == "active" || j.Status == "paused" || j.Status == "ready")
                .Select(j => new { j.InstallerId, j.ActivityId })
                .ToListAsync(ct))
            .GroupBy(j => (j.InstallerId, Pool: PoolOf(j.ActivityId)))
            .ToDictionary(g => g.Key, g => g.Count());

        var candidates = new List<IndustryCandidate>(configs.Count);

        foreach (var cfg in configs)
        {
            var mine = skills.GetValueOrDefault(cfg.CharacterId) ?? [];

            var capacity = new Dictionary<IndustryPool, int>
            {
                [IndustryPool.Manufacturing] = 1 + mine.GetValueOrDefault(MassProduction)
                                                 + mine.GetValueOrDefault(AdvancedMassProduction),
                [IndustryPool.Reaction]      = 1 + mine.GetValueOrDefault(MassReactions)
                                                 + mine.GetValueOrDefault(AdvancedMassReactions),
                [IndustryPool.Science]       = 1 + mine.GetValueOrDefault(LaboratoryOperation)
                                                 + mine.GetValueOrDefault(AdvancedLabOperation),
            };

            var free = capacity.ToDictionary(
                kv => kv.Key,
                kv => Math.Max(0, kv.Value - running.GetValueOrDefault((cfg.CharacterId, kv.Key))));

            candidates.Add(new IndustryCandidate
            {
                Config        = cfg,
                CorporationId = corpOf.GetValueOrDefault(cfg.CharacterId),
                Skills     = mine,
                Capacity   = capacity,
                FreeSlots  = free,
                Capability = mine.Where(s => gatingSkills.Contains(s.Key)).Sum(s => s.Value),
            });
        }

        return candidates;
    }

    /// <summary>
    /// Candidates able to run one job, cheapest capability first.
    ///
    /// The ordering is the whole point: least capable first spends the substitutable characters
    /// before the scarce ones. Ties break on free slots and then character id, so the sequence is
    /// total and the same every run.
    /// </summary>
    public static List<IndustryCandidate> EligibleFor(
        IReadOnlyList<IndustryCandidate> candidates, IndustryPool pool,
        IReadOnlyList<SdeBlueprintSkill> required) =>
        candidates
            .Where(c => c.Runs(pool) && c.MeetsSkills(required))
            .OrderBy(c => c.Capability)
            .ThenByDescending(c => c.FreeSlots.GetValueOrDefault(pool))
            .ThenBy(c => c.Config.CharacterId)
            .ToList();
}
