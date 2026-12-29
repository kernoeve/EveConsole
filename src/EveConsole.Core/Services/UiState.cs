namespace EveConsole.Services;

/// <summary>
/// Where remembered UI state lives: which view was last chosen, what was left collapsed, how a
/// screen is arranged.
///
/// <para>⚠️ The local config file, never the database, and this is the rule for anything new of the
/// same kind. The preference table is a table IN the database, so with several clients sharing one
/// PostgreSQL server every remembered control became a shared one — collapsing a group on the
/// desktop collapsed it on the laptop, choosing a map overlay on one machine changed it on the
/// other, and declining an update on a machine that had it hid the notice from a machine that
/// did not. None of that is the user's data; it is how one screen was left.</para>
///
/// <para>The test is simple: would two people, or one person at two machines, reasonably want
/// different answers? Then it belongs here. Settings ABOUT the data — what to build, what to
/// price, what to poll — stay in the shared table where every client sees the same thing.</para>
///
/// <para>Adding a remembered control costs a key and nothing else; there is no field to declare.
/// The window's geometry and the Overview layout have typed fields of their own in
/// <see cref="AppConfig"/> because they predate this, not because they are different.</para>
/// </summary>
public static class UiState
{
    // Keys are namespaced by screen, as they were in the table they came from. Keeping the same
    // strings is what lets the seeding below find the value it is replacing.
    public const string UpdateAutoCheck      = "update.auto_check";
    public const string UpdateDeclined       = "update.declined_version";
    /// <summary>The search box: what was opened from it last, and its keys (none for the usual ones, "off" for no keys).</summary>
    public const string SearchRecent         = "search.recent";
    public const string SearchShortcut       = "search.shortcut";
    public const string UniverseOverlay      = "universe.overlay";
    public const string UniverseSidePanel    = "universe.side_panel";
    public const string UniverseBridges      = "universe.bridges";
    public const string RouteAvoid           = "route.avoid";
    public const string TradeHideDoubts = "trade.hideDoubts";
    public const string IndustryOppsHideDoubts = "industryOpps.hideDoubts";
    public const string ProdCalcSalesTaxPct  = "prodcalc.sales_tax_pct";
    public const string ProdCalcFeePct       = "prodcalc.fee_pct";
    public const string ProdCalcAcquisition  = "prodcalc.acquisition_cost";
    /// <summary>What is in the calculator's queue, saved as a plan or not, and which saved plan it came from.</summary>
    public const string ProdCalcQueue        = "prodcalc.queue";
    /// <summary>How many days a planned PI login is to cover.</summary>
    public const string PiVisitDays          = "pi.visit_days";
    /// <summary>The last search on the Find planets tab: product, region, system, jumps, complete only.</summary>
    public const string PiFinder             = "pi.finder";
    /// <summary>The last plan asked for on the Planner tab: days between visits, days to spread over, inputs too; then what to make.</summary>
    public const string PiPlanner            = "pi.planner";
    /// <summary>Whose skill plans were shown last, and which plan.</summary>
    public const string SkillPlansCharacter  = "skills.character";
    public const string SkillPlansPlan       = "skills.plan";
    /// <summary>The characters whose clone state the user set, as id:Omega or id:Alpha with commas between.</summary>
    public const string SkillCloneStates     = "skills.clone_states";
    public const string ProdCalcPlan         = "prodcalc.plan";
    public const string UniverseWormholes    = "universe.wormholes";
    public const string UniverseStorms       = "universe.storms";
    public const string UniverseCampaigns    = "universe.campaigns";
    public const string UniverseSkyhooks     = "universe.skyhooks";
    /// <summary>The Universe Map's intel layers: camped gates, move and heading arrows (on), the
    /// intel alarms' alert zones (off).</summary>
    public const string UniverseGateCamps     = "universe.gate_camps";
    public const string UniverseIntelMoves    = "universe.intel_moves";
    public const string UniverseIntelHeadings = "universe.intel_headings";
    public const string UniverseAlertZones    = "universe.alert_zones";
    public const string UniverseDiamonds     = "universe.npc_diamonds";
    public const string UniverseNpcCapitals  = "universe.npc_capitals";
    public const string UniverseNpcTitans    = "universe.npc_capitals.titans";
    public const string UniverseNpcSupers    = "universe.npc_capitals.supers";
    public const string UniverseNpcDreads    = "universe.npc_capitals.dreads";
    public const string RouteShowOnMap       = "route.show_on_map";
    public const string JumpPlannerShowOnMap = "jumpplanner.show_on_map";
    public const string JumpPlannerPilot     = "jumpplanner.pilot";
    public const string JumpRangeShowOnMap   = "jumprange.show_on_map";
    public const string OverviewPeriodHours  = "overview.period_hours";
    public const string MarketSource         = "itembrowser.market_source";
    public const string CollapsedGroups      = "invlevels.collapsed_groups";
    public const string CollapsedCollections = "invlevels.collapsed_collections";
    public const string StructuresShowUnknown = "structures.show_unknown";
    /// <summary>"all" or "personal": whether the Asset Browser shows every owner it holds, or only
    /// the user's characters and the corporations marked personal.</summary>
    public const string AssetScope            = "assets.scope";
    /// <summary>How the Asset Browser's Detailed View groups its rows: an AssetGroupBy name.</summary>
    public const string AssetGroupBy          = "assets.group_by";
    public const string Theme                 = "ui.theme";
    /// <summary>The user's own themes, as JSON: see CustomThemes.</summary>
    public const string CustomThemes          = "ui.custom_themes";
    /// <summary>The UI scale as a factor, "1.25"; 50% to 200%, this machine's own.</summary>
    public const string Scale                 = "ui.scale";
    /// <summary>The interface language's code, "zh-Hans"; absent for the system's language. Read
    /// once at startup — see Localization.Languages.</summary>
    public const string Language              = "ui.language";
    /// <summary>How frames reach Windows: a GraphicsMode key; absent for Automatic. Read once at
    /// startup — see GraphicsMode.</summary>
    public const string GraphicsMode          = "ui.graphics_mode";
    /// <summary>"1" while debug logging is on: see PerfDiagnostics.DebugLogging.</summary>
    public const string DebugLogging          = "log.debug";
    /// <summary>"0" once the user has ticked "don't ask again" on the external-link warning.</summary>
    public const string ConfirmExternalLinks  = "links.confirm_external";
    /// <summary>The sites whose pages are shown in the app, separated by spaces: see WebPages.</summary>
    public const string PageSites             = "links.page_sites";
    /// <summary>The address last typed in the Web Page tool, which it opens with.</summary>
    public const string PageLast              = "links.page_last";
    /// <summary>Which store the pages keep their sign-ins in, a Guid: another one once they are cleared.</summary>
    public const string PageStore             = "links.page_store";

    // Industry Opportunities, as the screen was last left: the market priced at, the mode, the
    // filters and the sort. The tab rebuilds its controls each time it is shown, so none of this
    // can live in the controls.
    public const string IndustryOppsPriceAt     = "industryopps.price_at";
    public const string IndustryOppsMode        = "industryopps.mode";
    public const string IndustryOppsMinIskVol   = "industryopps.min_isk_vol";
    public const string IndustryOppsMinUnitVol  = "industryopps.min_unit_vol";
    public const string IndustryOppsMinMargin   = "industryopps.min_margin";
    public const string IndustryOppsMinMargin30d = "industryopps.min_margin_30d";
    public const string IndustryOppsSkipFaction = "industryopps.skip_faction";   // read once, to seed the meta groups
    public const string IndustryOppsMetaGroups  = "industryopps.meta_groups";

    // Indy Parks, Compare: the job list (JSON) and the parks left unticked (ids).
    public const string IndyCompareJobs     = "indyparks.compare.jobs";
    public const string IndyCompareParksOff = "indyparks.compare.parks_off";
    public const string IndyCompareSummaryBy = "indyparks.compare.summary_by";

    // System Index: the systems listed (ids).
    public const string SystemIndexSystems  = "systemindex.systems";
    public const string IndustryOppsBpoOnly     = "industryopps.bpo_only";
    /// <summary>Industry Ops: only items whose blueprint the user holds (issue #152).</summary>
    public const string IndustryOppsOwnedOnly   = "industryopps.owned_only";
    public const string IndustryOppsOwnedInvents = "industryopps.owned_invents";
    /// <summary>"0" when the Worklist is not to rebuild itself every few minutes — this machine's
    /// own, since one screen may be mid-loop while another is not.</summary>
    public const string WorklistAutoRefresh     = "worklist.auto_refresh";
    /// <summary>The results sort as "PropertyPath:asc" or "PropertyPath:desc".</summary>
    public const string IndustryOppsSort        = "industryopps.sort";

    /// <summary>"1" when Enter starts a new line where a message is written, in place of sending it.</summary>
    public const string ChatEnterBreaks         = "chat.enter_breaks";
    /// <summary>"1" when articles are written as Markdown, in place of how they look.</summary>
    public const string ArticlesAsMarkdown      = "articles.as_markdown";

    /// <summary>"1" when this PC connects to that Mumble server by itself on starting; the server's id follows.</summary>
    public const string MumbleAutoConnectPrefix = "mumble.auto_connect.";

    /// <summary>The corporation Corp Activity and Corp Structures were last left on (ids).</summary>
    public const string CorpActivityCorp        = "corpactivity.corp";
    public const string CorpStructuresCorp      = "corpstructures.corp";

    /// <summary>
    /// This client's value for <paramref name="key"/>.
    ///
    /// <para>Pass <paramref name="shared"/> to take the old preference-table value once, when
    /// nothing has been saved locally, so an installation upgrading into this keeps what it had.
    /// ⚠️ Seeded into the file on the way past rather than left as a standing fallback: falling
    /// back for ever would mean a client that never touches the control goes on picking up whatever
    /// ANOTHER machine last saved, which is the behaviour being fixed, only later.</para>
    ///
    /// <para>Omit it where carrying the old value forward is not wanted — a declined update version
    /// is one, since it was recorded against a build the client is about to leave behind.</para>
    ///
    /// <para>The shared row itself is left in place. Other clients on the same database may still
    /// be on a build that reads it.</para>
    /// </summary>
    public static string? Get(string key, AppPreferencesService? shared = null)
    {
        if (AppConfig.GetUiState(key) is { Length: > 0 } local) return local;

        if (shared?.Get(key) is not { Length: > 0 } seed) return null;

        try { AppConfig.SetUiState(key, seed); }
        catch { /* config not writable; fall back again next run rather than failing the screen */ }

        return seed;
    }

    public static long GetLong(string key, long defaultValue, AppPreferencesService? shared = null)
        => long.TryParse(Get(key, shared), out var n) ? n : defaultValue;

    public static bool GetBool(string key, bool defaultValue, AppPreferencesService? shared = null)
        => Get(key, shared) is { } v
            ? v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)
            : defaultValue;

    /// <summary>
    /// Remembers a value for this client only.
    ///
    /// <para>⚠️ Synchronous, unlike the preference table it replaces. That is the point: it is a
    /// file write, so the callers that used to fire an un-awaited SetAsync and hope are no longer
    /// racing anything — including a control set moments before the window closes.</para>
    /// </summary>
    public static void Set(string key, string? value) => AppConfig.SetUiState(key, value);

    public static void SetLong(string key, long? value)
        => AppConfig.SetUiState(key, value?.ToString());

    public static void SetBool(string key, bool value)
        => AppConfig.SetUiState(key, value ? "1" : "0");
}
