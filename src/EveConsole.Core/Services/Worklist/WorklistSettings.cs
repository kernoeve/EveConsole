using EveConsole.Data;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Worklist;

/// <summary>
/// What the worklist is allowed to raise.
///
/// On the existing preferences store rather than a table of its own: these are a handful of
/// flags with sensible defaults, and the app already keeps that kind of setting in
/// AppPreferences (the monitor.* keys work the same way).
///
/// Everything defaults to on. A source that ships silent is a source the player never discovers,
/// and the whole point of the tool is surfacing work that is currently invisible — so the
/// default is "tell me", and turning things off is the deliberate act.
/// </summary>
public class WorklistSettings(AppPreferencesService prefs)
{
    // ── Sources ───────────────────────────────────────────────────────────────

    public const string StandingBuyEnabledKey = "worklist.standing_buy.enabled";

    /// <summary>Whether a whole generator contributes at all.</summary>
    public bool IsSourceEnabled(string generatorId) =>
        prefs.GetBool(SourceKey(generatorId), true);

    public Task SetSourceEnabledAsync(string generatorId, bool enabled) =>
        prefs.SetAsync(SourceKey(generatorId), enabled ? "1" : "0");

    private static string SourceKey(string generatorId) => $"worklist.{generatorId}.enabled";

    public const string CustomerOrdersKey = "worklist.customer_orders.enabled";

    /// <summary>
    /// Whether pending customer orders count as demand.
    ///
    /// <para>Not a generator of its own — it is an input two of them read, so it cannot go through
    /// <see cref="IsSourceEnabled"/>. It replaces the WorklistOrderRules table, which looked like
    /// a rules list but was only ever asked whether any row was enabled: the park and buy location
    /// stored on each rule were written and never read, planning having always used
    /// <see cref="IndustryParkId"/> and <see cref="IndustryBuyLocationId"/> from the Industry tab.
    /// A single flag is what that table actually was.</para>
    /// </summary>
    public bool PlanCustomerOrders => prefs.GetBool(CustomerOrdersKey, true);

    public Task SetPlanCustomerOrdersAsync(bool on) =>
        prefs.SetAsync(CustomerOrdersKey, on ? "1" : "0");

    // ── Standing buy order conditions ─────────────────────────────────────────
    //
    // Separate flags rather than one switch, because they are genuinely different jobs. An
    // outbid order needs a price change; a missing one needs creating; a low one needs topping
    // up. A player who wants to be told about the first two and not the third is not being
    // fussy — that is a real difference in how they trade.

    public bool RaiseMissing   => Cond("missing");
    public bool RaiseOutbid    => Cond("outbid");
    public bool RaiseLow       => Cond("low");
    public bool RaiseExpiring  => Cond("expiring");

    public Task SetConditionAsync(string condition, bool on) =>
        prefs.SetAsync($"worklist.standing_buy.{condition}", on ? "1" : "0");

    private bool Cond(string name) => prefs.GetBool($"worklist.standing_buy.{name}", true);

    // ── Industry ──────────────────────────────────────────────────────────────

    public const string IndustryParkKey = "worklist.industry.park_id";

    /// <summary>
    /// Which Indy Park industry work is planned against. Zero is the &lt;Default&gt; choice: follow
    /// whichever park is flagged default rather than naming one here.
    /// </summary>
    public int IndustryParkId => (int)prefs.GetLong(IndustryParkKey, 0);

    public Task SetIndustryParkAsync(int parkId) =>
        prefs.SetAsync(IndustryParkKey, parkId.ToString());

    /// <summary>
    /// The park to plan against, with &lt;Default&gt; resolved.
    ///
    /// <para>⚠️ Resolved per run, not stored. That is the whole point of the choice: a player who
    /// picks &lt;Default&gt; is saying "follow the default park", so changing which park carries the
    /// star has to move the planning with it. Storing the id at the moment of choosing would
    /// silently pin it to whichever park happened to be default that day.</para>
    ///
    /// <para>Still returns 0 when nothing resolves — no park chosen and none flagged default — and
    /// every caller already treats 0 as "stay silent". The park decides facilities and rigs, and
    /// guessing wrong produces confidently wrong material figures.</para>
    /// </summary>
    public static Task<int> ResolveParkIdAsync(
        AppDbContext db, int configured, CancellationToken ct = default) =>
        configured > 0
            ? Task.FromResult(configured)
            : db.IndyParks.AsNoTracking()
                .Where(p => p.IsDefault)
                .Select(p => p.Id)
                .FirstOrDefaultAsync(ct);

    // ── Where industry buys ───────────────────────────────────────────────────
    //
    // Build rules carry no station of their own — the park decides where a job runs, so the rule
    // has nothing to say about it. But an input the job is short of has to be bought somewhere,
    // and a nullsec build site is not that place. This names the market the shortfalls are
    // ordered at, and the character is whoever is already the market alt there.
    //
    // Blueprints are the exception and are left unassigned on purpose: a BPO or BPC is acquired
    // through contracts, not a market order, so there is no station for the task to belong to.

    public const string IndustryBuyLocationKey     = "worklist.industry.buy_location_id";
    public const string IndustryBuyLocationNameKey = "worklist.industry.buy_location_name";

    public long   IndustryBuyLocationId   => prefs.GetLong(IndustryBuyLocationKey, 0);
    public string IndustryBuyLocationName => prefs.Get(IndustryBuyLocationNameKey) ?? "";

    public async Task SetIndustryBuyLocationAsync(long locationId, string name)
    {
        await prefs.SetAsync(IndustryBuyLocationKey, locationId.ToString());
        await prefs.SetAsync(IndustryBuyLocationNameKey, name);
    }

    // ── Buying minerals, ice products and gas as ore, ice and compressed gas ─────
    //
    // Bought at a hub and hauled a long way, the bulk minerals cost more to move than to buy, and
    // gas is ten times the volume uncompressed. With this on, those shortfalls are priced against
    // the ore, ice and compressed gas that yield them, hauling included, and the cheaper route is
    // suggested (RefineBuyPlanner). The haul rate is what the trip from the buy location costs per
    // m³; left blank, compressed is always taken. Leftover output, what a batch gives beyond the
    // shortfall, counts at this share of what it would sell for.

    public const string BuyRefinedKey        = "worklist.industry.buy_refined";
    public const string BuyHaulIskPerM3Key   = "worklist.industry.buy_haul_isk_per_m3";
    public const string LeftoverValuePctKey  = "worklist.industry.leftover_value_pct";
    public const double DefaultLeftoverValuePct = 50;

    public bool BuyRefined => prefs.GetBool(BuyRefinedKey, true);

    public Task SetBuyRefinedAsync(bool on) => prefs.SetAsync(BuyRefinedKey, on ? "1" : "0");

    /// <summary>
    /// The long-haul cost per m³, or null when none is entered. ⚠️ Blank and 0 differ: blank
    /// means always buy compressed (it nearly always wins on a long haul, and the cost is not
    /// known); a number, 0 included, means compare compressed, uncompressed and the material
    /// itself delivered at that cost.
    /// </summary>
    public double? BuyHaulIskPerM3 =>
        prefs.Get(BuyHaulIskPerM3Key) is { Length: > 0 } s
        && double.TryParse(s, System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0
            ? v : null;

    public Task SetBuyHaulIskPerM3Async(double? isk) =>
        prefs.SetAsync(BuyHaulIskPerM3Key, isk is { } v
            ? Math.Max(0, v).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
            : "");

    public double LeftoverValuePercent => Math.Clamp(Number(LeftoverValuePctKey, DefaultLeftoverValuePct), 0, 100);

    public Task SetLeftoverValuePercentAsync(double pct) =>
        prefs.SetAsync(LeftoverValuePctKey, Math.Clamp(pct, 0, 100).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));

    // ── How far to look for materials ─────────────────────────────────────────
    //
    // Deciding a job is short of something means deciding what counts as having it. Stock in
    // another region is not stock you can use this week, so counting it would suppress a purchase
    // that genuinely needs making; counting only the build site would call for buying things
    // sitting one structure away. The scope is the line between those, and only the player knows
    // where it sits — for most it is the region they actually operate in.
    //
    // Everywhere is the default because it is the assumption that never invents a purchase. It
    // will under-report, and the setting is how that gets fixed.

    public const string IndustryScopeKey     = "worklist.industry.asset_scope";
    public const string IndustryScopeIdKey   = "worklist.industry.asset_scope_id";
    public const string IndustryScopeNameKey = "worklist.industry.asset_scope_name";

    /// <summary>"Everywhere", "Region" or "System" — the vocabulary InvLevelService already uses,
    /// so the same resolver serves both.</summary>
    public string IndustryScope => prefs.Get(IndustryScopeKey) is { Length: > 0 } s ? s : "Everywhere";

    public long?  IndustryScopeId => prefs.GetLong(IndustryScopeIdKey, 0) is var id && id > 0 ? id : null;
    public string IndustryScopeName => prefs.Get(IndustryScopeNameKey) ?? "";

    /// <summary>
    /// The scope's name for a task's text, as in "Not owned in The Forge" — empty when the scope
    /// is everywhere. A name rather than a phrase: each sentence that mentions it has a form with
    /// the place and one without, since other languages put the place elsewhere in the sentence.
    ///
    /// <para>In the interface language, since it only ever lands in that text. ⚠️ Not the saved
    /// name — that is <see cref="IndustryScopeName"/>, in English.</para>
    /// </summary>
    public string IndustryScopePlace => IndustryScope == "Everywhere" ? ""
        : InvLevelService.ScopePlaceName(IndustryScope, IndustryScopeId, IndustryScopeName);

    /// <summary>
    /// Whether hangars belonging to corporations that are not the player's own count as material.
    ///
    /// <para>Off, because they are not the player's. Authorising a main in a large alliance corp
    /// hands the app that corp's entire hangar — tens of thousands of rows of other people's
    /// property — and counting it makes every shortfall look filled. Which corporations are the
    /// player's is already recorded: the Corporations tab flags them as personal.</para>
    ///
    /// <para>It is a switch rather than a rule about who is configured, because the answer does
    /// not change with which alts happen to be running jobs. Someone else's stock is someone
    /// else's whoever is asked to build with it.</para>
    /// </summary>
    public const string IncludeNonPersonalCorpsKey = "worklist.industry.include_nonpersonal_corps";

    public bool IncludeNonPersonalCorps => prefs.GetBool(IncludeNonPersonalCorpsKey, false);

    public Task SetIncludeNonPersonalCorpsAsync(bool on) =>
        prefs.SetAsync(IncludeNonPersonalCorpsKey, on ? "1" : "0");

    // ── Who holds the material ────────────────────────────────────────────────
    //
    // A character can build only with what is in its own hangars or in the hangars of the
    // corporation it is in now. Keeping everything in one corporation is what lets every alt in it
    // use everything; material left in a personal hangar or a ship's hold is out of reach of the
    // rest, and an alt outside that corporation can reach none of it.

    public const string DefaultCorpKey            = "worklist.transfers.default_corp_id";
    public const string DefaultCorpFromCorpsKey   = "worklist.transfers.from_other_corps";

    /// <summary>
    /// The corporation that should hold the Worklist's items: the items of its orders and inventory
    /// levels. One a character holds is given back to it by a Transfer task, at any station where
    /// this corporation has a hangar, except what a character level keeps with that character.
    /// 0 when none is set, and then nothing is transferred to a corporation.
    /// </summary>
    public long DefaultCorporationId => prefs.GetLong(DefaultCorpKey, 0) is var id && id > 0 ? id : 0;

    public Task SetDefaultCorporationAsync(long corporationId) =>
        prefs.SetAsync(DefaultCorpKey, Math.Max(0, corporationId).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// Whether another of the player's corporations gives its Worklist items to the default one
    /// too, done by a member of that corporation. Off: only characters' own hangars and holds are
    /// emptied into it, and another corporation keeps what it holds.
    /// </summary>
    public bool DefaultCorpFromOtherCorps => prefs.GetBool(DefaultCorpFromCorpsKey, false);

    public Task SetDefaultCorpFromOtherCorpsAsync(bool on) =>
        prefs.SetAsync(DefaultCorpFromCorpsKey, on ? "1" : "0");

    public async Task SetIndustryScopeAsync(string scope, long? id, string name)
    {
        await prefs.SetAsync(IndustryScopeKey, scope);
        await prefs.SetAsync(IndustryScopeIdKey, (id ?? 0).ToString());
        await prefs.SetAsync(IndustryScopeNameKey, name);
    }

    // ── Job length ────────────────────────────────────────────────────────────
    //
    // How long a single job may be allowed to run. Twenty thousand runs of a component is a
    // legal job and a seven-day one, and the units do not exist until it ends — so a shortfall
    // met by one long job is a shortfall that stays unmet all week. Splitting it into five
    // shorter jobs delivers the first fifth on day two, and lets the work spread across slots
    // and characters instead of parking one slot for the duration.
    //
    // Manufacturing and reactions are set apart because they are run differently: reaction
    // cycles are short and continuous, manufacturing runs long. Zero means no limit, and then
    // only the blueprint's own maximum applies.

    public const string MaxJobDaysMfgKey = "worklist.industry.max_job_days.manufacturing";
    public const string MaxJobDaysRxnKey = "worklist.industry.max_job_days.reaction";
    public const string MaxJobDaysSciKey = "worklist.industry.max_job_days.science";

    public double MaxJobDaysManufacturing => Days(MaxJobDaysMfgKey);
    public double MaxJobDaysReaction      => Days(MaxJobDaysRxnKey);

    /// <summary>
    /// Copying and invention, which run to their own rhythm again. An invention attempt on a
    /// capital blueprint is over eight days on its own, so a limit set for manufacturing would
    /// chop the batch into single attempts and hand out a slot for each.
    /// </summary>
    public double MaxJobDaysScience => Days(MaxJobDaysSciKey);

    public double MaxJobDaysFor(IndustryPool pool) => pool switch
    {
        IndustryPool.Reaction => MaxJobDaysReaction,
        IndustryPool.Science  => MaxJobDaysScience,
        _                     => MaxJobDaysManufacturing,
    };

    // ── Holding materials for a busy blueprint ───────────────────────────────
    //
    // A job ranked ahead that cannot start only because its blueprint is busy in a running job
    // holds the materials at its site when the blueprint frees within this many hours, so work
    // ranked below it does not use them up meanwhile. Zero turns it off: then a busy print holds
    // nothing, and whatever can start takes what is there.

    public const string HoldForBusyPrintHoursKey = "worklist.industry.hold_for_busy_print_hours";

    public double HoldForBusyPrintHours
    {
        get
        {
            var raw = prefs.Get(HoldForBusyPrintHoursKey);
            if (string.IsNullOrEmpty(raw)) return 24.0;
            return double.TryParse(raw, System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out var h) && h > 0
                ? h : 0.0;
        }
    }

    public Task SetHoldForBusyPrintHoursAsync(double hours) =>
        prefs.SetAsync(HoldForBusyPrintHoursKey, Math.Max(0, hours).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));

    // Where copying and invention happen is not a setting. Indy Parks already assigns Blueprint
    // Copying and Blueprint Invention to a structure, the same way it assigns every manufacturing
    // category, and InventionService reads that. Asking a second time here would let the two
    // disagree, and the park is the one that also knows the lab's rigs.

    // ── Decryptors ────────────────────────────────────────────────────────────
    //
    // Held as names rather than type ids because that is what the player thinks in, and the eight
    // generic decryptors have not changed name in a decade. An unrecognised name reads as none,
    // which costs a decryptor's worth of runs and never invents something that cannot be invented.

    public const string ShipDecryptorKey  = "worklist.industry.decryptor.ship";
    public const string OtherDecryptorKey = "worklist.industry.decryptor.other";

    /// <summary>
    /// Ships default to Parity: +3 runs on a blueprint that would otherwise carry one is the
    /// difference between four hulls per success and one, and the 50% it adds to the odds pays for
    /// the decryptor several times over on anything hull-sized.
    /// </summary>
    public string ShipDecryptor => prefs.Get(ShipDecryptorKey) ?? DefaultShipDecryptor;

    /// <summary>The ship default, for readers that go to the preferences table directly — the
    /// production context, which prices invented copies with these choices.</summary>
    public const string DefaultShipDecryptor = "Parity Decryptor";

    /// <summary>
    /// Everything else defaults to none. A module or a round of ammunition already invents at ten
    /// runs a success, so the marginal runs are worth less than the decryptor, and buying one per
    /// attempt on a line that runs hundreds of attempts is real money.
    /// </summary>
    public string OtherDecryptor => prefs.Get(OtherDecryptorKey) ?? "";

    public Task SetDecryptorAsync(string key, string name) => prefs.SetAsync(key, name);

    public Task SetMaxJobDaysAsync(string key, double days) =>
        prefs.SetAsync(key, days.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));

    // ── Station level deadbands ───────────────────────────────────────────────
    //
    // A level held to the unit is a level that generates a haul every time anything is consumed.
    // Ten units short of a thousand is not worth a trip, and a task that appears, gets ignored,
    // and reappears next refresh trains the reader to ignore the list.
    //
    // Two separate bands because they guard opposite directions and a player may not want them
    // symmetric: being under at a build site costs a stalled job, while being over costs only
    // space. Both are a percentage of the level and both are hysteresis — the trip is triggered
    // at the edge of the band but fills or drains all the way back to the level, so crossing it
    // once does not leave the station sitting permanently at the trigger point.

    public const string RestockBandKey = "worklist.station_levels.restock_band_pct";
    public const string SurplusBandKey = "worklist.station_levels.surplus_band_pct";

    /// <summary>How far below its level a station must fall before it is worth restocking.</summary>
    public double RestockBandPercent => Band(RestockBandKey);

    /// <summary>How far above its level a station must rise before the excess is swept away.</summary>
    public double SurplusBandPercent => Band(SurplusBandKey);

    // The same two bands for character levels, kept apart: what a character keeps is handed over
    // by a contract, not hauled, and a contract for a handful is no more worth making than a trip.
    public const string CharacterRestockBandKey = "worklist.character_levels.restock_band_pct";
    public const string CharacterSurplusBandKey = "worklist.character_levels.surplus_band_pct";

    /// <summary>How far below its character level a character must fall before it is given more.</summary>
    public double CharacterRestockBandPercent => Band(CharacterRestockBandKey);

    /// <summary>How far above its character level a character must rise before the excess goes
    /// back to the default corporation.</summary>
    public double CharacterSurplusBandPercent => Band(CharacterSurplusBandKey);

    public Task SetBandAsync(string key, double percent) =>
        prefs.SetAsync(key, Math.Clamp(percent, 0, 100)
            .ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Ten percent by default, and never negative — a negative band would mean acting
    /// before there is anything to act on.</summary>
    private double Band(string key) =>
        prefs.Get(key) is { Length: > 0 } s
        && double.TryParse(s, System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, 0, 100)
            : 10.0;

    // ── Hauling lanes ─────────────────────────────────────────────────────────
    //
    // How each kind of trip is made, and by whom. Shared like the rest of the worklist's settings:
    // they describe the operation, not the machine the list happens to be read on.

    public const string HaulNearJumpsKey = "worklist.hauling.near_jumps";

    /// <summary>
    /// The most gates a haul between two systems may take and still count as nearby; anything
    /// further, or with no gate route known, is long distance. Fifteen by default.
    /// </summary>
    public int HaulNearJumps => (int)Math.Clamp(prefs.GetLong(HaulNearJumpsKey, 15), 1, 100);

    public Task SetHaulNearJumpsAsync(int jumps) =>
        prefs.SetAsync(HaulNearJumpsKey, Math.Clamp(jumps, 1, 100).ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static string LaneKey(HaulLane lane, string part) => lane switch
    {
        HaulLane.InSystem => $"worklist.hauling.in_system.{part}",
        HaulLane.Nearby   => $"worklist.hauling.nearby.{part}",
        _                 => $"worklist.hauling.long_distance.{part}",
    };

    /// <summary>
    /// One lane's set-up, with the defaults it starts on: in system flown in the pilot's current
    /// ship, nearby through the gates, long distance by a hauling service.
    ///
    /// <para>⚠️ Inside one system the method is always <see cref="HaulMethod.Fly"/>, whatever is
    /// stored: there is nothing to contract, bridge or jump.</para>
    /// </summary>
    public HaulLaneSettings HaulLaneFor(HaulLane lane)
    {
        var fallback = lane switch
        {
            HaulLane.LongDistance => HaulMethod.Service,
            HaulLane.Nearby       => HaulMethod.Gating,
            _                     => HaulMethod.Fly,
        };
        var method = lane == HaulLane.InSystem ? HaulMethod.Fly
                   : Enum.TryParse<HaulMethod>(prefs.Get(LaneKey(lane, "method")), out var m) && m != HaulMethod.Fly ? m
                   : fallback;

        var cargo = prefs.Get(LaneKey(lane, "cargo_m3")) is { Length: > 0 } c
                    && double.TryParse(c, System.Globalization.NumberStyles.Float,
                                       System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0
            ? v : 0;

        var chars = (prefs.Get(LaneKey(lane, "characters")) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => long.TryParse(s, out var id) ? id : 0)
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        var contract = prefs.Get(LaneKey(lane, "contract_m3")) is { Length: > 0 } k
                       && double.TryParse(k, System.Globalization.NumberStyles.Float,
                                          System.Globalization.CultureInfo.InvariantCulture, out var km) && km > 0
            ? km : HaulLaneSettings.DefaultContractM3;

        return new HaulLaneSettings(lane, method, (int)prefs.GetLong(LaneKey(lane, "ship_type_id"), 0), cargo, chars)
        {
            ContractM3 = contract,
        };
    }

    public Task SetHaulMethodAsync(HaulLane lane, HaulMethod method) =>
        prefs.SetAsync(LaneKey(lane, "method"), method.ToString());

    /// <summary>0 plans in whatever the pilot is flying.</summary>
    public Task SetHaulShipAsync(HaulLane lane, int shipTypeId) =>
        prefs.SetAsync(LaneKey(lane, "ship_type_id"), Math.Max(0, shipTypeId).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>0 takes the hull's own hold.</summary>
    public Task SetHaulCargoAsync(HaulLane lane, double m3) =>
        prefs.SetAsync(LaneKey(lane, "cargo_m3"), Math.Max(0, m3).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>0 goes back to the default (<see cref="HaulLaneSettings.DefaultContractM3"/>).</summary>
    public Task SetHaulContractM3Async(HaulLane lane, double m3) =>
        prefs.SetAsync(LaneKey(lane, "contract_m3"), Math.Max(0, m3).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>In order: the first is the pilot used when only one is needed.</summary>
    public Task SetHaulCharactersAsync(HaulLane lane, IEnumerable<long> characterIds) =>
        prefs.SetAsync(LaneKey(lane, "characters"), string.Join(",", characterIds.Where(id => id > 0).Distinct()));

    public const string HaulDeliverToKey     = "worklist.hauling.long_distance.deliver_to";
    public const string HaulDropStationsKey  = "worklist.hauling.drop_stations";

    /// <summary>
    /// Where every long-distance haul is taken, or 0 for each item's own station.
    ///
    /// <para>A haul from a market hub is rarely flown to the structure that wants it: it comes in
    /// by a service or a jump freighter to one staging station, and goes on from there in a
    /// different ship. Set, each source's long-distance cargo is one trip to here; the nearby and
    /// in-system hauls pick it up from here once it has landed.</para>
    /// </summary>
    public long HaulDeliverTo => Math.Max(0, prefs.GetLong(HaulDeliverToKey, 0));

    public Task SetHaulDeliverToAsync(long stationId) =>
        prefs.SetAsync(HaulDeliverToKey, Math.Max(0, stationId).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// Each system's drop-off station, where one is set: "system=station;…".
    ///
    /// <para>A trip from another system bringing cargo for more than one of a system's stations
    /// goes to its drop-off instead, as one task — bridged or jumped to the fortress, and
    /// handed out from there by the in-system loop. A system without one, or a trip with only one
    /// station to go to, is hauled straight to the station.</para>
    /// </summary>
    public Dictionary<int, long> HaulDropStations =>
        (prefs.Get(HaulDropStationsKey) ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Split('='))
            .Where(p => p.Length == 2 && int.TryParse(p[0], out var s) && s > 0 && long.TryParse(p[1], out var t) && t > 0)
            .GroupBy(p => int.Parse(p[0]))
            .ToDictionary(g => g.Key, g => long.Parse(g.First()[1]));

    public Task SetHaulDropStationsAsync(IReadOnlyDictionary<int, long> stations) =>
        prefs.SetAsync(HaulDropStationsKey, string.Join(";", stations.Where(kv => kv.Key > 0 && kv.Value > 0)
                                                                    .OrderBy(kv => kv.Key)
                                                                    .Select(kv => $"{kv.Key}={kv.Value}")));

    public const string LoopSharesKey = "worklist.hauling.loop_shares";

    /// <summary>
    /// Which pilot each leg of an in-system loop is pinned to: "system:from:to" to a character id.
    ///
    /// <para>⚠️ Shared, like the rest of the hauling set-up, and kept across restarts: a pilot two
    /// stops into a loop must find the rest of it still theirs after a refresh, on this client or
    /// another. See LogisticsGenerator.LoopsAsync for how a leg is pinned and let go.</para>
    /// </summary>
    public Dictionary<string, long> LoopShares =>
        (prefs.Get(LoopSharesKey) ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Split('='))
            .Where(p => p.Length == 2 && long.TryParse(p[1], out _))
            .GroupBy(p => p[0])
            .ToDictionary(g => g.Key, g => long.Parse(g.First()[1]));

    public Task SetLoopSharesAsync(IReadOnlyDictionary<string, long> shares) =>
        prefs.SetAsync(LoopSharesKey, string.Join(";", shares.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                                                              .Select(kv => $"{kv.Key}={kv.Value}")));

    // ── Structures ────────────────────────────────────────────────────────────
    //
    // Tasks from Corp Structures: fuel to bring, moon material to collect, a fit to put right and
    // ammo or fighters to top up. Each kind has its own switch, as the standing buy conditions do —
    // a corporation that fuels its structures through someone else still wants the fit tasks.

    public const string StructureCorpsKey      = "worklist.structures.corps";
    public const string StructureFuelDaysKey   = "worklist.structures.fuel.min_days";
    public const string StructureFillDaysKey   = "worklist.structures.fuel.fill_days";
    public const string StructurePickupByKey   = "worklist.structures.pickup.by";
    public const string StructurePickupAtKey   = "worklist.structures.pickup.at";

    /// <summary>Whether one kind of structure task is raised: fuel, pickup, ammo or fit. On by default.</summary>
    public bool RaisesStructureTask(StructureTaskKind kind) =>
        prefs.GetBool(StructureKindKey(kind), true);

    public Task SetRaisesStructureTaskAsync(StructureTaskKind kind, bool on) =>
        prefs.SetAsync(StructureKindKey(kind), on ? "1" : "0");

    private static string StructureKindKey(StructureTaskKind kind) => kind switch
    {
        StructureTaskKind.Fuel   => "worklist.structures.fuel.enabled",
        StructureTaskKind.Pickup => "worklist.structures.pickup.enabled",
        StructureTaskKind.Ammo   => "worklist.structures.ammo.enabled",
        _                        => "worklist.structures.fit.enabled",
    };

    /// <summary>
    /// The corporations whose structures raise tasks; null for every one. Stored as "all" or as
    /// ids — never as an empty list meaning all, so a list emptied by hand raises nothing.
    /// </summary>
    public IReadOnlySet<long>? StructureCorporations =>
        prefs.Get(StructureCorpsKey) is not { Length: > 0 } raw || raw == "all"
            ? null
            : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                 .Select(s => long.TryParse(s, out var id) ? id : 0).Where(id => id > 0).ToHashSet();

    /// <summary>Null for every corporation.</summary>
    public Task SetStructureCorporationsAsync(IEnumerable<long>? corporationIds) =>
        prefs.SetAsync(StructureCorpsKey, corporationIds is null ? "all"
            : string.Join(",", corporationIds.Where(id => id > 0).Distinct().OrderBy(id => id)));

    /// <summary>A structure with less fuel than this many days left gets a fuel task. Seven by default.</summary>
    public double StructureFuelMinDays => Number(StructureFuelDaysKey, 7);

    /// <summary>What a fuel task brings the structure up to, in days. Thirty by default.</summary>
    public double StructureFuelFillDays => Number(StructureFillDaysKey, 30);

    /// <summary>What a moon material pickup is measured by. Percent full by default.</summary>
    public StructurePickupMeasure StructurePickupBy =>
        Enum.TryParse<StructurePickupMeasure>(prefs.Get(StructurePickupByKey), out var m) ? m : StructurePickupMeasure.PercentFull;

    /// <summary>The amount, in <see cref="StructurePickupBy"/>'s unit, a bay must hold before it is
    /// collected: ISK, m³ or percent. Fifty by default — half full.</summary>
    public double StructurePickupAt => Number(StructurePickupAtKey, 50);

    public Task SetStructureNumberAsync(string key, double value) =>
        prefs.SetAsync(key, Math.Max(0, value).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));

    public Task SetStructurePickupByAsync(StructurePickupMeasure by) =>
        prefs.SetAsync(StructurePickupByKey, by.ToString());

    private double Number(string key, double fallback) =>
        prefs.Get(key) is { Length: > 0 } s
        && double.TryParse(s, System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0
            ? v : fallback;

    /// <summary>
    /// Seven days by default: a week is the span most industrialists already plan around, and it
    /// is short enough that a split actually happens on the long component runs that prompted
    /// this. Negative values are read as no limit rather than rejected, since the only sane
    /// reading of "less than nothing" here is "do not cap".
    /// </summary>
    private double Days(string key)
    {
        var raw = prefs.Get(key);
        if (string.IsNullOrEmpty(raw)) return 7.0;
        return double.TryParse(raw, System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0
            ? d : 0.0;
    }
}
