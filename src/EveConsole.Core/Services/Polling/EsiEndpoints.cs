using EveConsole.Data;
using EveConsole.Localization;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Everything polled from ESI for a character or a corporation: how often, which class does it, and what it takes to be
/// allowed to.
///
/// <para>In the order they are polled. The first number is how long ESI keeps its answer, in seconds, and the least a
/// user may set; the second is the default.</para>
/// </summary>
public sealed class EsiEndpoints(
    SkillsFeed skills,
    WalletFeed wallet,
    IndustryFeed industry,
    MarketOrdersFeed marketOrders,
    AssetsFeed assets,
    ContractsFeed contracts,
    ClonesFeed clones,
    SessionFeed session,
    MercenaryFeed mercenary,
    MiningFeed mining,
    MessagesFeed messages,
    ContactsFeed contacts,
    KillMailsFeed killMails,
    PlanetsFeed planets,
    CharacterRecordFeed characterRecord,
    CorporationFeed corporation,
    CorpStructuresFeed corpStructures,
    CorpProjectsFeed corpProjects)
{
    public IReadOnlyList<PolledEndpoint> Character { get; } =
    [
        new("char.skills",          120,   900,  skills.FetchSkillsAsync),
        new("char.skillqueue",      120,   900,  skills.FetchSkillQueueAsync),
        new("char.wallet.balance",  120,   900,  wallet.FetchWalletBalanceAsync),
        new("char.wallet.journal",  3600, 7200,  wallet.FetchWalletJournalAsync),
        new("char.wallet.txns",     3600, 7200,  wallet.FetchWalletTransactionsAsync),
        new("char.industry.jobs",   300,   900,  industry.FetchIndustryJobsAsync),
        new("char.orders.active",   1200,  3600, marketOrders.FetchActiveOrdersAsync),
        new("char.orders.history",  3600,  7200, marketOrders.FetchOrderHistoryAsync),
        new("char.assets",          3600,  7200, assets.FetchAssetsAsync),
        new("char.blueprints",      3600,  7200, industry.FetchBlueprintsAsync),
        new("char.contracts",       300,   900,  contracts.FetchContractsAsync),
        new("char.attributes",      120,   3600, skills.FetchAttributesAsync),
        new("char.clones",          120,   3600, clones.FetchClonesAsync),
        new("char.implants",        120,   3600, clones.FetchImplantsAsync),
        new("char.fatigue",         300,   900,  clones.FetchFatigueAsync),
        new("char.mining",          600,   1800, mining.FetchMiningAsync),
        new("char.notifications",   600,   1800, messages.FetchNotificationsAsync),
        new("char.contacts",        300,   1800, contacts.FetchContactsAsync),
        new("char.killmails",       300,   900,  killMails.FetchKillMailsAsync),
        new("char.planets",         600,   1800, planets.FetchPlanetsAsync),
        // ⚠️ After the colony list, which is what tells it which layouts have changed. Ten
        // minutes, the layout's own cache — and it calls ESI only for a colony whose last_update
        // moved, so most cycles cost no call at all.
        new("char.planets.layouts", 600,    600, planets.FetchPlanetLayoutsAsync),
        new("char.agents_research", 3600,  7200, characterRecord.FetchAgentResearchAsync),
        new("char.loyalty",         3600,  7200, characterRecord.FetchLoyaltyPointsAsync),
        new("char.medals",          3600, 14400, characterRecord.FetchMedalsAsync),
        new("char.standings",       3600,  7200, characterRecord.FetchStandingsAsync),
        new("char.titles",          3600,  7200, characterRecord.FetchTitlesAsync),
        new("char.roles",           3600,  7200, characterRecord.FetchRolesAsync),
        new("char.fittings",        300,   1800, characterRecord.FetchFittingsAsync),
        // Mercenary dens: an hour, what ESI keeps them; the route allows 30 calls in 15 minutes.
        new("char.mercdens",        3600,  3600, mercenary.FetchMercenaryDensAsync),
        new("char.mercops",         300,    900, mercenary.FetchMercenaryOperationsAsync),
        // ⚠️ 30s, which is what ESI actually caches this at (x-server-cache-ttl on
        // /characters/{id}/mail). It was 300 — an order of magnitude over-conservative, and it
        // put a five-minute floor under how fast a store could answer a buyer for no reason at
        // all. The rate limit is the real constraint: 600 calls per 15 minutes on the
        // char-social group, which a minute's cadence per character sits comfortably inside.
        new("char.mail",             30,    600, messages.FetchMailAsync),
        // Live session state. Much faster cadence than everything else here — these
        // endpoints cache for 5s (location, ship) and 60s (online) rather than minutes —
        // and polled on their own lane, see EsiPollingService.
        new("char.online",          60,      60, session.FetchOnlineAsync),
        new("char.location",         5,       5, session.FetchLocationAsync),
        new("char.ship",             5,       5, session.FetchShipAsync),
    ];

    public IReadOnlyList<PolledEndpoint> Corporation { get; } =
    [
        new("corp.wallet.balances",    120,   900,  wallet.FetchCorpWalletBalancesAsync),
        new("corp.divisions",          3600, 86400, wallet.FetchCorpDivisionsAsync),
        new("corp.wallet.journal",     3600,  7200, wallet.FetchCorpWalletJournalAsync),
        new("corp.wallet.txns",        3600,  7200, wallet.FetchCorpWalletTransactionsAsync),
        new("corp.industry.jobs",       300,   900, industry.FetchCorpIndustryJobsAsync),
        new("corp.orders.active",      1200,  3600, marketOrders.FetchCorpActiveOrdersAsync),
        new("corp.orders.history",     3600,  7200, marketOrders.FetchCorpOrderHistoryAsync),
        new("corp.assets",             3600,  7200, assets.FetchCorpAssetsAsync),
        new("corp.blueprints",         3600,  7200, industry.FetchCorpBlueprintsAsync),
        new("corp.contracts",           300,   900, contracts.FetchCorpContractsAsync),
        new("corp.contacts",            300,  1800, contacts.FetchCorpContactsAsync),
        new("corp.killmails",           300,   900, killMails.FetchCorpKillMailsAsync),
        new("corp.standings",          3600,  7200, corporation.FetchCorpStandingsAsync),
        new("corp.structures",          300,  3600, corpStructures.FetchCorpStructuresAsync),
        new("corp.starbases",          3600,  7200, corpStructures.FetchCorpStarbasesAsync),
        new("corp.skyhooks",           3600,  3600, corpStructures.FetchCorpSkyhooksAsync),
        new("corp.facilities",         3600, 86400, industry.FetchCorpFacilitiesAsync),
        new("corp.members",             600,  3600, corporation.FetchCorpMembersAsync),
        // Polled often: each poll can only see the CURRENT logon, so a longer interval
        // means more logins collapse into one observation and never reach the history.
        new("corp.membertracking",      600,   900, corporation.FetchCorpMemberTrackingAsync),
        new("corp.roles",              3600,  7200, corporation.FetchCorpRolesAsync),
        new("corp.titles",             3600, 86400, corporation.FetchCorpTitlesAsync),
        new("corp.medals",             3600, 86400, corporation.FetchCorpMedalsAsync),
        new("corp.projects",             3600,  7200, corpProjects.FetchCorpProjectsAsync),
        new("corp.mining.extractions",   3600,  7200, mining.FetchCorpMiningExtractionsAsync),
        new("corp.mining.observers",     3600,  7200, mining.FetchCorpMiningObserversAndLedgerAsync),
    ];

    public static EndpointInfo InfoOf(PolledEndpoint e) =>
        new(e.Key, s_displayNames.GetValueOrDefault(e.Key, e.Key), e.MinCacheSeconds, e.DefaultIntervalSeconds);

    private static readonly Dictionary<string, string> s_displayNames = new()
    {
        ["char.skills"]           = DataText.EndpointSkills,
        ["char.skillqueue"]       = DataText.EndpointSkillQueue,
        ["char.wallet.balance"]   = DataText.EndpointWalletBalance,
        ["char.wallet.journal"]   = DataText.EndpointWalletJournal,
        ["char.wallet.txns"]      = DataText.EndpointWalletTransactions,
        ["char.industry.jobs"]    = DataText.EndpointIndustryJobs,
        ["char.orders.active"]    = DataText.EndpointActiveOrders,
        ["char.orders.history"]   = DataText.EndpointOrderHistory,
        ["char.assets"]           = DataText.EndpointAssets,
        ["char.blueprints"]       = DataText.EndpointBlueprints,
        ["char.contracts"]        = DataText.EndpointContracts,
        ["char.attributes"]       = DataText.EndpointAttributes,
        ["char.clones"]           = DataText.EndpointClones,
        ["char.implants"]         = DataText.EndpointImplants,
        ["char.fatigue"]          = DataText.EndpointJumpFatigue,
        ["char.mining"]           = DataText.EndpointMiningLedger,
        ["char.notifications"]    = DataText.EndpointNotifications,
        ["char.contacts"]         = DataText.EndpointContacts,
        ["char.killmails"]        = DataText.EndpointKillMails,
        ["char.planets"]          = DataText.EndpointPlanetaryInteraction,
        ["char.planets.layouts"]  = DataText.EndpointColonyLayouts,
        ["char.agents_research"]  = DataText.EndpointAgentResearch,
        ["char.loyalty"]          = DataText.EndpointLoyaltyPoints,
        ["char.medals"]           = DataText.EndpointMedals,
        ["char.standings"]        = DataText.EndpointStandings,
        ["char.titles"]           = DataText.EndpointTitles,
        ["char.roles"]            = DataText.EndpointRoles,
        ["char.fittings"]         = DataText.EndpointFittings,
        ["char.mail"]             = DataText.EndpointEveMail,
        ["char.online"]           = DataText.EndpointOnlineStatus,
        ["char.location"]         = DataText.EndpointLocation,
        ["char.ship"]             = DataText.EndpointCurrentShip,
        ["corp.wallet.balances"]  = DataText.EndpointWalletBalances,
        ["corp.divisions"]        = DataText.EndpointDivisions,
        ["corp.wallet.journal"]   = DataText.EndpointWalletJournal,
        ["corp.wallet.txns"]      = DataText.EndpointWalletTransactions,
        ["corp.industry.jobs"]    = DataText.EndpointIndustryJobs,
        ["corp.orders.active"]    = DataText.EndpointActiveOrders,
        ["corp.orders.history"]   = DataText.EndpointOrderHistory,
        ["corp.assets"]           = DataText.EndpointAssets,
        ["corp.blueprints"]       = DataText.EndpointBlueprints,
        ["corp.contracts"]        = DataText.EndpointContracts,
        ["corp.contacts"]         = DataText.EndpointContacts,
        ["corp.killmails"]        = DataText.EndpointKillMails,
        ["corp.standings"]        = DataText.EndpointStandings,
        ["corp.structures"]       = DataText.EndpointStructures,
        ["corp.starbases"]        = DataText.EndpointStarbases,
        ["corp.skyhooks"]         = DataText.EndpointSkyhooks,
        ["char.mercdens"]         = DataText.EndpointMercenaryDens,
        ["char.mercops"]          = DataText.EndpointMercenaryOperations,
        ["corp.facilities"]       = DataText.EndpointFacilities,
        ["corp.members"]          = DataText.EndpointMembers,
        ["corp.membertracking"]   = DataText.EndpointMemberTracking,
        ["corp.roles"]            = DataText.EndpointRoles,
        ["corp.titles"]           = DataText.EndpointTitles,
        ["corp.medals"]           = DataText.EndpointMedals,
        ["corp.projects"]           = DataText.EndpointCorpProjects,
        ["corp.mining.extractions"] = DataText.EndpointMiningExtractions,
        ["corp.mining.observers"]   = DataText.EndpointMiningObservers,
        ["market.refresh"]        = DataText.EndpointMarketPriceRefresh,
        ["build.costs"]           = DataText.EndpointBuildCostCalculation,
        ["contract.public"]       = DataText.EndpointPublicContracts,
        ["contract.items"]        = DataText.EndpointContractItems,
    };

    // Character endpoints that need a scope beyond the base set. A token authorized before the
    // scope existed won't have it, so we skip the call instead of 401ing on it every cycle —
    // the character must be re-added to grant the scope.
    public static readonly IReadOnlyDictionary<string, string> CharacterScopes = new Dictionary<string, string>
    {
        ["char.roles"]    = "esi-characters.read_corporation_roles.v1",
        ["char.online"]   = "esi-location.read_online.v1",
        ["char.location"] = "esi-location.read_location.v1",
        ["char.ship"]     = "esi-location.read_ship_type.v1",
        // Both PI calls: the colony list and each colony's layout.
        ["char.planets"]         = "esi-planets.manage_planets.v1",
        ["char.planets.layouts"] = "esi-planets.manage_planets.v1",
        ["char.mercdens"]        = "esi-structures.read_character.v1",
        ["char.mercops"]         = "esi-activities.read_character.v1",
    };

    // Which in-corp roles grant access to each corp endpoint. A Director can read everything,
    // so Director is treated as a universal grant below. Endpoints absent from this map require
    // no special role (any corp member can read them, e.g. contracts / contacts / members /
    // standings / medals). This lets us skip endpoints the auth character can never poll
    // instead of repeatedly eating 403 "Character does not have required role(s)" errors.
    private static readonly Dictionary<string, string[]> s_corpEndpointRoles = new()
    {
        ["corp.wallet.balances"]    = ["Accountant", "Junior_Accountant"],
        ["corp.divisions"]          = ["Accountant", "Junior_Accountant"],
        ["corp.wallet.journal"]     = ["Accountant", "Junior_Accountant"],
        ["corp.wallet.txns"]        = ["Accountant", "Junior_Accountant"],
        ["corp.industry.jobs"]      = ["Factory_Manager"],
        ["corp.orders.active"]      = ["Accountant", "Trader"],
        ["corp.orders.history"]     = ["Accountant", "Trader"],
        ["corp.assets"]             = ["Director"],
        ["corp.blueprints"]         = ["Director"],
        ["corp.killmails"]          = ["Director"],
        ["corp.structures"]         = ["Station_Manager"],
        ["corp.starbases"]          = ["Config_Starbase_Equipment_Roles"],
        ["corp.skyhooks"]           = ["Station_Manager"],
        ["corp.facilities"]         = ["Factory_Manager"],
        ["corp.roles"]              = ["Director", "Personnel_Manager"],
        ["corp.titles"]             = ["Director"],
        // corp.projects is readable without a special role (observed: a Personnel_Manager with no
        // project role reads it fine), so it's intentionally NOT gated here — leaving it in the map
        // would wrongly deny and permanently skip it. A genuine 403 still self-heals.
        ["corp.mining.extractions"] = ["Station_Manager"],
        ["corp.mining.observers"]   = ["Accountant"],
    };

    // Build the comma-separated list of corp endpoint keys the given roles cannot access.
    // A Director (or an empty/unknown role set that still contains Director) can access all.
    public static string ComputeDeniedCorpEndpoints(IEnumerable<string> roles)
    {
        var have = roles as HashSet<string> ?? new HashSet<string>(roles);
        if (have.Contains("Director")) return "";

        var denied = s_corpEndpointRoles
            .Where(kv => kv.Value.Length > 0 && !kv.Value.Any(have.Contains))
            .Select(kv => kv.Key)
            .OrderBy(k => k, StringComparer.Ordinal);
        return string.Join(',', denied);
    }

    public static HashSet<string> ParseDenied(string? csv) =>
        string.IsNullOrEmpty(csv)
            ? new HashSet<string>()
            : new HashSet<string>(csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>The denied-list key for a corporation's project contributors: a part of the
    /// corp.projects poll, denied on its own so the projects keep polling without it.</summary>
    public const string ContributorsDeniedKey = "corp.projects.contributors";

    /// <summary>Adds one key to a corporation's denied list, as the poll loop does for a whole
    /// endpoint, reading the row afresh so a key another cycle just wrote is kept.</summary>
    public static async Task RecordDeniedAsync(AppDbContext db, long corpId, string key, CancellationToken ct)
    {
        var current = await db.Corporations.Where(c => c.Id == corpId)
            .Select(c => c.DeniedEndpoints).FirstOrDefaultAsync(ct);
        var denied = ParseDenied(current);
        if (!denied.Add(key)) return;
        var csv = string.Join(',', denied.OrderBy(k => k, StringComparer.Ordinal));
        await db.Corporations.Where(c => c.Id == corpId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.DeniedEndpoints, csv), ct);
    }

    // A 403 that names a missing role — the endpoint is out of reach for this corp's auth char.
    /// <summary>
    /// A 403 is this token's answer for as long as it is this token: a role the character lacks,
    /// a scope the grant predates, a corporation the character has left. ⚠️ It used to have to
    /// SAY "role" — and the newer endpoints answer a bare "Forbidden", so the corp projects call
    /// for one corporation tripped the same 403 every cycle for a week, twice an hour, and never
    /// once got itself skipped. The denial is recomputed whenever the character's roles change,
    /// so a fix on the other side is picked up.
    /// </summary>
    public static bool IsRoleDenied(int statusCode, string? error) => statusCode == 403;
}
