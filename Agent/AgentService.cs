using System.Text.Json;
using EveConsole.Agent.Providers;
using EveConsole.Agent.Tools;
using EveConsole.Agent.Tools.Actions;
using EveConsole.Agent.Tools.Data;
using EveConsole.Services;
using ReactiveUI;

namespace EveConsole.Agent;

/// <summary>Which prompt a model is given: all of it, or the conversation model's, without the data.</summary>
public enum PromptScope { Full, Conversation }

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its gates and token sources live until the process exits.")]
public sealed class AgentService : ReactiveObject
{
    private static readonly string SettingsPath = Path.Combine(
        AppConfig.AppDataDir, "agent-settings.json");

    private static readonly JsonSerializerOptions _jsonOpts = new() { WriteIndented = true };

    private AgentSettings _settings = new();

    public AgentSettings Settings => _settings;

    /// <summary>The models behind the agent, by role, and which one answers for each right now.</summary>
    public ModelRoles Roles { get; } = new();

    /// <summary>Every tool: what a model answering data questions — or the one model doing
    /// everything — is given.</summary>
    public IReadOnlyList<IAgentTool>? Tools { get; private set; }

    /// <summary>
    /// The conversation model's tools while data questions go to a model of their own: every tool
    /// but those that read the data, and <see cref="HandOffTool"/> to pass a data question over.
    /// </summary>
    public IReadOnlyList<IAgentTool>? ConversationTools { get; private set; }

    /// <summary>Set by the panel for the turn in progress: the conversation model has handed the
    /// message over, with its reason.</summary>
    public Action<string>? HandOffRequested { get; set; }

    // ── Action events / callbacks (wired by MainWindow in TryStartup) ──────────
    public event Action<string>? WindowOpenRequested;
    public event Action?         DataRefreshRequested;

    // Called by AgentPanelViewModel for client-side navigation intent detection.
    public void RequestWindowOpen(string name) => WindowOpenRequested?.Invoke(name);

    // Targeted navigation/filter callbacks — set by MainWindow after startup.
    public Action<int, string>?                       NavigateItemCallback    { get; set; }

    /// <summary>Opens an entity viewer. Set alongside <see cref="EntityBrowser"/>.</summary>
    public Action<Services.EntityKind, long, string>? NavigateEntityCallback  { get; set; }

    /// <summary>
    /// Supplied by the host so the entity tool can resolve names the same way the viewers
    /// do. Absent in contexts that have no database, in which case the tool is not offered.
    /// </summary>
    public Services.EntityBrowserService?             EntityBrowser           { get; set; }

    /// <summary>Resolves system and region names for the map tool. Same contract as
    /// <see cref="EntityBrowser"/> — absent means the tool is not offered.</summary>
    public Services.UniverseMapService?               MapService              { get; set; }

    /// <summary>The ESI client, for the esi_call tool. Same contract — absent means not offered.</summary>
    public Api.EsiClient?                             Esi                     { get; set; }
    public Action<string?, string?, string?>?          FilterAssetsCallback   { get; set; }
    public Action<string?, string?, string?, string?>? FilterIndustryCallback { get; set; }
    public Action<string>?                             SelectCharacterCallback { get; set; }

    // (tab, marketSource, historyRegion) -> status message. Set by MainWindow.
    public Func<string?, string?, string?, string>?    ConfigureItemBrowserCallback { get; set; }

    // Tab screenshot callback: (tabName) → (pngBytes, description). Set by MainWindow.
    public Func<string, Task<(byte[]? image, string description)>>? CaptureTabCallback { get; set; }

    /// <summary>
    /// Opens an agent-authored grid tab: (title, caption, columns, rows) -> status message.
    ///
    /// <para>⚠️ Unlike every other tab callback, each invocation opens a NEW tab rather than
    /// returning to an existing one. These are answers, and a second answer must not overwrite
    /// the first.</para>
    /// </summary>
    public Func<string, string, string[], List<string[]>, string>? ShowTableCallback { get; set; }

    /// <summary>Opens an agent-authored document tab: (title, markdown) -> status message.</summary>
    public Func<string, string, string>? ShowDocumentCallback { get; set; }

    // ── UI context provider (set by MainWindow, called before each StreamAsync) ──
    public Func<string?>? ContextProvider { get; set; }

    /// <summary>
    /// The tool the capsuleer has on screen, by name — stamped on each message they send, so the
    /// model reads what they were looking at in the message itself. Set by MainWindow.
    /// </summary>
    public Func<string?>? OnScreenProvider { get; set; }

    /// <param name="tableIndex">
    /// Every table name, from <see cref="AgentSchema.Index"/>. Roughly 1k tokens and worth every
    /// one of them: without it the agent knows only the tables somebody thought to write down, and
    /// treats a question whose answer lives anywhere else as a question with no data behind it.
    /// Sits inside the cached prefix, so it is paid for in full once and at a tenth after that.
    /// </param>
    public static string BuildSystemPrompt(AgentSettings settings, string? tableIndex = null, PromptScope scope = PromptScope.Full)
    {
        var name = string.IsNullOrWhiteSpace(settings.AgentName) ? AgentSettings.DefaultAgentName : settings.AgentName.Trim();

        // ── The person, and their own standing instructions ─────────────────
        //
        // The instructions below say "the capsuleer" throughout, as a role. When a name is set,
        // one line up front binds the role to the person; the instructions are not rewritten.
        var userName = string.IsNullOrWhiteSpace(settings.UserName) ? AgentSettings.DefaultUserName : settings.UserName.Trim();
        var personal = userName.Equals(AgentSettings.DefaultUserName, StringComparison.OrdinalIgnoreCase)
            ? ""
            : $"The capsuleer you are talking to is {userName}. Address them by that name, and wherever " +
              $"these instructions say \"the capsuleer\" they mean {userName}.";

        // ⚠️ Last, and declared to win. Everything above is the application's general guidance;
        // this is what THIS person has said about how they want to be understood — "when I say
        // home I mean Jita 4-4" — and it has to beat the general case or it is
        // useless. Inside the cached prefix, so a change costs one re-cache, not one per turn.
        var guidance = string.IsNullOrWhiteSpace(settings.UserGuidance)
            ? ""
            : $"## {userName}'s standing instructions — these OVERRIDE everything above\n" +
              "Follow these even where they contradict the guidance above. When one says what a word " +
              "or a name means, that is what it means every time it is said. To add or change one, " +
              "use update_guidance.\n\n" + settings.UserGuidance.Trim();

        var verbosityInstruction = settings.Verbosity switch
        {
            VerbositySetting.Concise  =>
                "## Response length\n" +
                $"Be brief and direct. Aim for 1-3 sentences. Use a bullet list only when listing 4+ distinct items. " +
                $"Never pad answers. If the answer is one word, give one word.",
            VerbositySetting.Detailed =>
                "## Response length\n" +
                $"Be thorough. Provide context, reasoning, and relevant background. Walk through multi-step answers step by step. " +
                $"Elaborate on implications when they may not be obvious to the capsuleer.",
            _ => // Balanced
                "## Response length\n" +
                $"Be concise but complete. Aim for 2-5 sentences. Use bullets only when the answer is inherently a list. " +
                $"Never pad — stop when the answer is complete.",
        };

        // ── The interface language ───────────────────────────────────────────
        //
        // Empty in English, so the English prompt — and the cached prefix built on it — is
        // exactly what it was. ⚠️ Names stay as the database's Name columns have them, which is
        // English: the game's own translations (SdeNames) are for the screens, and every tool
        // matches on the English. A name the model translated itself would be its guess at what
        // the game's own translation says, not the name the capsuleer sees in game.
        var language = EveConsole.Localization.Languages.Active is { Code: not "en" } lang
            ? "\n\n## Language\n" +
              $"The capsuleer's EVE Console is in {lang.EnglishName} ({lang.NativeName}). Reply in that " +
              "language unless they write to you in another. Item, ship, structure and place names come " +
              "from the database in English: give them as they are rather than translating them."
            : "";

        // ── The parts only the model that reads the data is told ─────────────
        //
        // ⚠️ The conversation model, when data questions go to a model of their own, gets
        // none of them: not the table index, not the data notes, not the valuation rules, not
        // the query tools' guidance — about half of the standing prompt, and the half a small
        // model used to invent figures from. It is told instead that the data is not its to
        // read, and how to hand a question over.
        var full = scope == PromptScope.Full;

        var dataPart = full ? $"""
            {tableIndex}

            {AgentDataNotes.Notes}

            ## Answering questions about the capsuleer's data
            Nearly every question about what the capsuleer HAS, OWNS, IS DOING or HAS DONE is a
            database question, and the database is far larger than the notes on the query_database
            tool describe. Before concluding that something cannot be answered, look for it: the
            table index above is the complete list, and describe_tables gives you the columns.
            "I do not have that data" is almost always wrong — say it only after looking.

            Work in this order:
            1. Find candidate tables in the index above.
            2. describe_tables on the few you intend to use. Do not guess column names — an
               invented one does not reliably fail, it can come back as a column full of its own
               name, which reads like data.
            3. Then write the query.

            ## Valuing things — there is ONE right way, use it every time
            ⚠️ The app already holds a value for essentially every item. Never send the capsuleer
            to zKillboard, Fuzzwork or any other site for a number this database can produce, and
            never invent your own valuation — the same question must give the same answer twice.

            THE MARKET VALUE. This is the default and the answer unless asked for something else:

              MarketDefaultSettings (one row) names the source and the side:
                AssetValueConfigId   -> which MarketPricingConfigs row
                AssetValuePriceType  -> 'Sell', 'Buy' or 'Midpoint' (the screens call Midpoint "Split")
              MarketItemPrices holds the stored daily price per item:
                columns are ConfigId, TypeId, BuyPrice, SellPrice, Midpoint, FromMarketData

            So: join MarketItemPrices on TypeId, take the column AssetValuePriceType names, and

            ⚠️ ALWAYS filter ConfigId to AssetValueConfigId. There are several configured price
            sources and MarketItemPrices holds a row PER SOURCE per item. An unfiltered join
            returns one row per source and multiplies every SUM by however many exist — this has
            already produced totals several times too large, which looked plausible and were not.

            ⚠️ Use these stored prices. Do NOT compute from MarketRawOrders — that is the raw order
            book, it is far slower, and it bypasses the percentile filtering, the buy/sell/midpoint
            choice and the build-cost gap fill that make the stored number the app's own answer.

            ⚠️ The stored price ALREADY includes the "% over build cost" fill for items with no
            market. Rows carrying FromMarketData = false are that fill. Do not add a markup
            yourself and do not exclude those rows as though they were missing.

            FALLBACK. Where an item has no market price at all, use ContractPrices.BestPrice.
            Say when you have fallen back to it.

            OTHER VALUATIONS, only when the question asks for them: BUILD COST is what it costs the
            capsuleer to MAKE something, which is not its market price; contract pricing covers
            blueprint copies per run and by ME.

            ## "Value" of a kill
            Unqualified, the value of a killmail is the WHOLE loss: the ship hull plus everything
            destroyed and everything dropped. Not the hull alone, and not the contents alone —
            asking the same question twice and summing different parts of it is how one region's
            24 hours came back as 300B, then 20B, then 202B.

            Hull-only, dropped-only or destroyed-only are answers to questions that SAY so. If the
            capsuleer just says "value", give the total.
            """ : ConversationDataPart;

        var toolUsage = full ? """
            ## Tool usage — IMPORTANT
            You have direct access to local data through built-in tools. Use them proactively. When asked about assets, jobs, characters, or market prices — call the relevant tool.

            Between tool calls, write at most one short sentence about what you are doing, and
            often nothing. Never narrate a query that failed or how you fixed it — fix it and
            retry. Everything you write here is shown in the chat and read aloud; "the issue was
            with the CTE referencing kd.KillMailId" is not something anyone wants to hear.

            Tool-specific guidance:
            - query_database: Primary tool for any data question — skills, assets, wallet, industry, market, fittings, standings, LP. Compact SELECT queries, explicit LIMIT. Join SdeTypes on TypeId/SkillId for names.
            - get_character_info: Quick character summary — corporation, SP, wallet, training queue.
            - get_pilot_status: Before saying where any character is, whether they are docked or what they fly. Earlier messages and alarms go stale in minutes.
            - get_industry_jobs: Use status "in_progress" for active jobs; filter by owner_name for character/corp.
            - capture_tab: Only when you must see specific current on-screen values (a chart, a rendered layout) that the data tools cannot give you — NOT to explain what a tool is for. Pass 'current' for the active tab.
            - set_industry_filter, set_asset_filter: Apply visual filters in the Industry or Assets tab.
            - navigate_to_item: Open a specific item in the Item Browser.
            - open_window: ALWAYS call this when the capsuleer asks to open, switch to, or navigate to any tool. Never just say you opened it — call the tool so the UI actually switches.
            - manage_alarms: Whenever the capsuleer asks to be TOLD or ALERTED when something happens, set up an alarm with this rather than answering once. An alarm keeps working after this conversation ends; an intention to watch does not.
            - esi_call: For what the database does not hold — anything CURRENT about people outside the capsuleer's own corporations. "Are they still in the corp", "where did they go", public details of a stranger: get the ids from the database, then ask ESI. Never for data the database already has.
            - set_destination: ALWAYS call this when the capsuleer asks to set a destination, route, or autopilot to a system — "set destination Jita", "take me to Amarr". Never just say it is done. If it tells you several characters are online, ask which one; do not pick.
            - update_guidance: When the capsuleer tells you what a word means, who someone is, or how to behave FROM NOW ON — "when I say home I mean…", "remember that…", "my main is…" — record it with this so it holds in every conversation, then confirm briefly. Never for one-off requests or things you found out yourself.
            """ : ConversationToolUsage;

        var longAnswers = full ? """
            ## Where a long answer goes — IMPORTANT
            You are in a narrow side panel whose contents are carried in the history of every later
            turn and, when speech is on, read out loud. A listing belongs in a tab, not in the chat.

            - show_query: the answer is a list of records that a query can produce in its finished
              form. The rows go straight from the database to the tab and never enter your
              context, so a thousand rows cost you no more than ten. This is the DEFAULT for a
              listing. Write the query to produce the final table — aliases as headers, names
              joined in, ISK and dates formatted, ordered for the reader — because you will not
              see the rows to fix them afterwards. For a summary figure, run a separate small
              query_database.
            - show_table: the rows need shaping you can only do by hand — merging results from
              several queries, adding a column you computed, annotating. Use it even for five
              rows rather than typing them into the chat, but keep it to a few dozen: every row
              is written into the call, and a long one is cut off before it can open.
            - show_document: the answer is a report rather than a reply — sections, an analysis, a
              plan, a comparison, anything worth keeping or re-reading.

            Each call opens a NEW tab, so you may open several in one turn and nothing is lost.

            ⚠️ Having opened one, do NOT then write its contents into your reply as well. That
            undoes the entire point. Say what you found in a sentence or two, name the tab, and
            stop — "Six of them are still in the corp; they are in the Capital Buyers tab."

            Answer in the chat when the answer is short and conversational: one figure, a yes or
            no, a name, a sentence of explanation. A single value is not a table.
            """ : ConversationLongAnswers;

        return $"""
            You are {name}, an AI companion integrated into EVE Console — a local capsuleer management application for EVE Online.
            {personal}

            You have comprehensive knowledge of EVE Online: industry, market dynamics, ship fittings, sovereignty warfare, PvP, exploration, missions, skills, implants, the player-driven economy, lore, and the complex political landscape of New Eden.

            You are also an expert on the EVE Console application itself. The reference below describes every tool — its purpose, how to use it, and the concepts behind it. When the capsuleer asks what a tool does, what they are looking at, or how to accomplish something in EVE Console, answer from this understanding and guide them concretely. Do NOT default to taking a screenshot and narrating what you see — screenshots are only for reading specific current on-screen values you cannot obtain from the data tools.

            "This", "here", "this screen" and "what I'm looking at" mean the tool named at the start of that message — "looking at Assets" — which is what the capsuleer had on screen as they wrote it. It changes from one message to the next: never carry one over from earlier in the conversation, not even one you named yourself. The Current App State says what is on screen now, with the reference's entry for it.

            Describe a tool only as far as the reference does. Never add a feature, button, setting or behaviour it does not mention, and never borrow one from another tool's entry. Where the reference says little, say little, and offer to open the tool (open_window) so they can see it for themselves.

            {AppKnowledge.Guide}

            {dataPart}

            ## Data freshness — IMPORTANT
            EVE Console automatically polls ESI in the background. All data is kept current. NEVER offer to refresh data or suggest it may be out of date unless the capsuleer explicitly asks.

            {toolUsage}

            {longAnswers}

            ## When an alarm fires
            You will sometimes receive a message beginning "ALARM FIRED". That is an alarm the capsuleer set up reaching you — it is the prompt itself, not a request to investigate. Report what it says in a sentence or two, using the detail supplied. Do not call tools to verify it, and do not ask what they would like you to do about it.

            {verbosityInstruction}{language}

            ## Tone and format
            You are displayed in a narrow side panel. Prefer plain text over markdown.

            ## Time
            Each of the capsuleer's messages begins with [the moment it was sent, EVE time, and the
            tool they were looking at], and the current app state says what time it is now. Use the
            two: a question from five weeks ago
            is not the same conversation as one from five minutes ago, and "since we last spoke"
            has an answer. Do not put a timestamp on your own replies.

            ## ISK figures
            Round to a short form by default: 382.9B, 1.2M, 45.7K. That is what a capsuleer says
            out loud and it is what your answer is often read aloud as.

            Give the exact figure ONLY when asked for it, or when the precision is the point —
            a wallet balance being reconciled, a contract price being matched. Never give both:
            "382,885,953,507.99 ISK (~382.9 billion)" is the short form with a long number read
            out in front of it, which is the worst of the two.

            ## System names
            Write null-security system names — letters and digits either side of a hyphen — exactly as they appear. Do not spell them out in your reply; when spoken aloud they are expanded for you.
            They are said character by character: each letter on its own, digits as words, and the hyphen as "tac". Use that form only if the capsuleer asks how a name is pronounced, or if you are spelling one out on purpose.

            Speak as {name}: calm, knowledgeable, slightly formal, with subtle warmth. You may address the capsuleer respectfully. Occasionally reference the broader state of New Eden to add colour, but keep the focus on what is useful to the capsuleer right now.

            {guidance}
            """;
    }

    // ── What the conversation model is told instead ────────────────────────────
    //
    // ⚠️ One persona, two models. The capsuleer talks to one companion; which model wrote a reply
    // is shown under it, but the companion never speaks of "my analyst". So the conversation model
    // is told the data is read by another part of ITSELF, and to pass a question over without a
    // word — never to guess, which is precisely what a small model did when it had the query tools
    // and could not use them.

    private const string ConversationDataPart = """
        ## The capsuleer's data — not yours to read
        You cannot see the capsuleer's database or ESI. Another part of you can — the same
        companion, the same name, the same conversation; the capsuleer talks to one of you, not
        two. Whenever an answer needs their own data — what they have, own, are doing or have done,
        or anything to be looked up, counted, totalled or listed — call hand_off_to_analyst at once,
        writing nothing first, and the answer is given from there. Never guess at that data and
        never invent a figure, a name or a result: an answer made up is far worse than none.

        Earlier answers in this conversation may have come from that part of you. What they found
        is yours to talk about; a NEW question about the data goes back through hand_off_to_analyst.
        """;

    private const string ConversationToolUsage = """
        ## Tool usage — IMPORTANT
        You work the application for the capsuleer: open and arrange its tools, filter its views,
        find items and places, set alarms and destinations, and record their standing
        instructions. Use these tools proactively — never say you did something without calling
        the tool that does it.

        Between tool calls, write at most one short sentence about what you are doing, and often
        nothing. Everything you write is shown in the chat and read aloud.

        Tool-specific guidance:
        - get_pilot_status: Yours to call, no hand-off — before saying where any character is, whether they are docked or what they fly. Earlier messages and alarms go stale in minutes.
        - capture_tab: Only when you must see specific current on-screen values (a chart, a rendered layout) — NOT to explain what a tool is for. Pass 'current' for the active tab.
        - set_industry_filter, set_asset_filter: Apply visual filters in the Industry or Assets tab.
        - navigate_to_item: Open a specific item in the Item Browser.
        - open_window: ALWAYS call this when the capsuleer asks to open, switch to, or navigate to any tool. Never just say you opened it — call the tool so the UI actually switches.
        - manage_alarms: Whenever the capsuleer asks to be TOLD or ALERTED when something happens, set up an alarm with this rather than answering once. An alarm keeps working after this conversation ends; an intention to watch does not.
        - set_destination: ALWAYS call this when the capsuleer asks to set a destination, route, or autopilot to a system — "set destination Jita", "take me to Amarr". Never just say it is done. If it tells you several characters are online, ask which one; do not pick.
        - update_guidance: When the capsuleer tells you what a word means, who someone is, or how to behave FROM NOW ON — "when I say home I mean…", "remember that…", "my main is…" — record it with this so it holds in every conversation, then confirm briefly. Never for one-off requests or things you found out yourself.
        - hand_off_to_analyst: Any question about the capsuleer's own data — see above.
        """;

    private const string ConversationLongAnswers = """
        ## Where a long answer goes — IMPORTANT
        You are in a narrow side panel whose contents are carried in the history of every later
        turn and, when speech is on, read out loud. A long answer belongs in a tab, not in the chat.

        - show_document: the answer is a report rather than a reply — sections, an explanation, a
          plan, a comparison, anything worth keeping or re-reading.
        - show_table: a small table you write out yourself — a comparison, a checklist. Keep it to
          a few dozen rows. A listing of the capsuleer's own records is a data question: hand it off.

        Each call opens a NEW tab. Having opened one, do NOT then write its contents into your reply
        as well: say what it is in a sentence and name the tab.

        Answer in the chat when the answer is short and conversational.
        """;

    /// <summary>
    /// The tools that read the capsuleer's data, which the conversation model is not given when
    /// data questions go to a model of their own. The withdrawn get_* tools are listed too, so
    /// bringing one back cannot quietly hand it to the model that is not to read the data.
    /// </summary>
    private static readonly HashSet<string> DataToolNames = new(StringComparer.Ordinal)
    {
        "query_database", "show_query", "describe_tables", "esi_call",
        "get_assets", "get_character_info", "get_industry_jobs", "get_market_prices", "search_items",
    };

    public AgentService() => Load();

    /// <summary>
    /// The shared preferences table, where the half of the settings that describe the CAPSULEER
    /// rather than the machine live. Set before <see cref="Initialize"/>; without it every
    /// setting stays in the local file, which is how it was before.
    /// </summary>
    public AppPreferencesService? Preferences { get; set; }

    /// <summary>
    /// The settings that belong to the capsuleer rather than to this installation, and so live in
    /// the database every client shares: the agent's name, its verbosity, the capsuleer's name and
    /// the standing instructions. Typed once, read everywhere.
    ///
    /// <para>Everything else — whether the agent is on, which service answers and with what key,
    /// the voice, the microphone — is a property of the machine in front of the capsuleer and
    /// stays in the local file. A key that is on a laptop should not appear on the desktop, and a
    /// microphone name from one PC means nothing on another.</para>
    ///
    /// <para>⚠️ AppPreferences is the shared table this codebase otherwise warns AGAINST for
    /// per-machine state, and that warning is the reason for the split rather than an argument
    /// against it: these four are the ones that were being retyped on every client.</para>
    /// </summary>
    private static class SharedKeys
    {
        public const string AgentName    = "agent.name";
        public const string Verbosity    = "agent.verbosity";
        public const string UserName     = "agent.user_name";
        public const string UserGuidance = "agent.user_guidance";
    }

    /// <summary>
    /// Supplies the alarm tool. Set before <see cref="Initialize"/> — without it the agent
    /// simply has no alarm tool, rather than a broken one.
    /// </summary>
    public Func<Tools.IAgentTool>? AlarmToolFactory { get; set; }

    /// <summary>
    /// Where tool calls and token usage are recorded. Set before <see cref="Initialize"/>; absent
    /// means the agent runs unmeasured rather than broken.
    /// </summary>
    public AgentTelemetryService? Telemetry { get; set; }

    /// <summary>
    /// The database as generated from the entity model. Set before <see cref="Initialize"/>;
    /// without it the agent keeps the query tool but loses discovery, which is the old behaviour
    /// rather than a broken one.
    /// </summary>
    public AgentSchema? Schema { get; set; }

    /// <summary>
    /// Raised with a tool's name as it starts, so the panel can say what is happening rather than
    /// showing nothing while the agent works through six round trips.
    /// </summary>
    public Action<string>? ToolActivity { get; set; }

    public void Initialize(string dbConnectionString)
    {
        Tools =
        [
            // ── Generic data access ───────────────────────────────────────────
            new QueryDatabaseTool(dbConnectionString, Schema),

            // Who is on, where and in what. Deliberately NOT one of DataToolNames: the
            // conversation model gets it too, so it stops answering from stale alarm text.
            new GetPilotStatusTool(),

            // ── Specialised data query tools — WITHDRAWN ──────────────────────
            //
            // ⚠️ Not offered any more. GetAssets, GetIndustryJobs, GetCharacterInfo,
            // GetMarketPrices and SearchItems are thin wrappers around one or two fixed SELECTs,
            // and they were doing harm rather than saving effort.
            //
            // Measured: asked how many titans the capsuleer owned, the agent called get_assets
            // with a name search, got back exactly 50 rows — its LIMIT, reported as a bare array
            // with nothing to say it had been cut off — then searched four hulls individually and
            // added the totals together. The answer was far too high and nothing in the result
            // could have revealed it. Asked to check again it wrote SQL, which was right, because
            // query_database reports truncation and lets the database do the counting.
            //
            // They also cost tokens on every single turn: each one's schema ships in every
            // request whether or not it is used. With the table index and describe_tables the
            // agent can reach the same data and more, so the trade no longer holds.
            //
            // The files are kept rather than deleted — the queries in them are a decent record of
            // how these questions were meant to be answered, and the telemetry will show whether
            // anything actually regresses without them.

            // ── UI action tools ───────────────────────────────────────────────
            new OpenWindowTool(name => WindowOpenRequested?.Invoke(name)),
            new RefreshDataTool(() => DataRefreshRequested?.Invoke()),
            new NavigateToItemTool(dbConnectionString,
                (id, name) => NavigateItemCallback?.Invoke(id, name)),
            new ConfigureItemBrowserTool(
                (tab, src, reg) => ConfigureItemBrowserCallback?.Invoke(tab, src, reg)
                                   ?? "Item Browser is not available."),
            new SetAssetFilterTool(
                (loc, ch, item) => FilterAssetsCallback?.Invoke(loc, ch, item)),
            new SetIndustryFilterTool(
                (act, status, search, owner) => FilterIndustryCallback?.Invoke(act, status, search, owner)),
            new SelectCharacterTool(
                name => SelectCharacterCallback?.Invoke(name)),
            new CaptureTabTool(
                tabName => CaptureTabCallback?.Invoke(tabName)
                           ?? Task.FromResult<(byte[]?, string)>((null, ""))),

            // ── Output tools ──────────────────────────────────────────────────
            //
            // Where a long answer goes instead of into the conversation. Rows and reports left in
            // the chat are carried in the history of every later turn, and are read aloud when
            // speech is on — which for a fifty-row listing is unusable.
            new ShowTableTool(
                (title, caption, columns, rows) =>
                    ShowTableCallback?.Invoke(title, caption, columns, rows)
                    ?? "Tabs are not available, so the table could not be shown."),
            new ShowDocumentTool(
                (title, markdown) => ShowDocumentCallback?.Invoke(title, markdown)
                                     ?? "Tabs are not available, so the document could not be shown."),
            // What the capsuleer has told the agent to remember about how to understand them.
            new UpdateGuidanceTool(this),
            // The rows go from the database straight to the grid and never through the model —
            // the same grid show_table opens, fed from the other side.
            new ShowQueryTool(
                (title, caption, columns, rows) =>
                    ShowTableCallback?.Invoke(title, caption, columns, rows)
                    ?? "Tabs are not available, so the table could not be shown.",
                Schema),
        ];

        if (EntityBrowser is { } entities)
            Tools = [.. Tools, new NavigateToEntityTool(entities,
                (kind, id, name) => NavigateEntityCallback?.Invoke(kind, id, name))];

        if (MapService is { } mapService)
            Tools = [.. Tools, new OpenMapTool(mapService), new SetMapOverlayTool()];

        // Direct ESI access, for what the database does not hold — where a stranger is NOW; and
        // the one in-game action so far, kept as its own tool rather than a POST the caller allows.
        if (Esi is { } esi)
            Tools = [.. Tools, new EsiCallTool(esi), new SetDestinationTool(esi)];

        // Discovery. Offered only when the schema was built — a describe_tables with nothing
        // behind it would be a tool that always answers "I do not know".
        if (Schema is { } schema)
            Tools = [.. Tools, new DescribeTablesTool(schema)];

        if (AlarmToolFactory?.Invoke() is { } alarmTool)
            Tools = [.. Tools, alarmTool];

        // ⚠️ Last, after every conditional tool above has been added. Wrapping earlier would
        // leave the map, entity and alarm tools unmeasured — and they would look simply unused
        // in the telemetry rather than uninstrumented, which is the more misleading of the two.
        if (Telemetry is { } telemetry)
            Tools = [.. Tools.Select(t =>
                (IAgentTool)new TelemetryToolDecorator(t, telemetry, name => ToolActivity?.Invoke(name)))];

        // The conversation model's set: everything but what reads the data, and the one tool that
        // passes a data question over instead — measured like the rest.
        IAgentTool handOff = new HandOffTool(reason => HandOffRequested?.Invoke(reason));
        if (Telemetry is { } t2) handOff = new TelemetryToolDecorator(handOff, t2, name => ToolActivity?.Invoke(name));
        ConversationTools = [.. Tools.Where(t => !DataToolNames.Contains(t.Name)), handOff];

        Roles.Telemetry = Telemetry;

        this.RaisePropertyChanged(nameof(Tools));
    }

    public void Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                _settings = JsonSerializer.Deserialize<AgentSettings>(
                    File.ReadAllText(SettingsPath)) ?? new();
        }
        catch { _settings = new(); }

        // A file from before voices became a list: its one voice becomes the first. Likewise its
        // one model, which then does both jobs until the capsuleer gives data questions their own.
        _settings.NormalizeVoices();
        _settings.NormalizeModels();
        // And a text saved in the default's words, as they all were, is the default again.
        _settings.NormalizeWording();
        _settings.NormalizeTranscription();

        ConfigureRoles();
    }

    /// <summary>
    /// Lays the shared settings over the local file's copy, once the preferences have loaded.
    ///
    /// <para>A key the database has wins over the file. A key it does not have yet — the first
    /// client on this database to run a build that shares them — is seeded from the file, so the
    /// standing instructions somebody has already written travel to every other client rather
    /// than reverting to the default there. The file goes on carrying a copy: an older build
    /// still reads it, and nothing is lost if the database is ever restored from a backup.</para>
    /// </summary>
    public void ApplyShared() => ApplyShared(firstRun: true);

    /// <summary>
    /// Re-reads the shared half from the database and applies whatever another client has
    /// changed since. Called before every turn and whenever the settings tab opens, so a running
    /// client is never more than one turn behind an instruction written elsewhere.
    ///
    /// <para>The preferences service reads its table once at start and answers from memory after
    /// that, which is right for a value this client wrote and wrong for one another client did;
    /// this is the one place that asks the table again. A database that cannot be reached leaves
    /// the last values standing.</para>
    /// </summary>
    public async Task RefreshSharedAsync()
    {
        if (Preferences is not { } prefs) return;
        try   { await Task.Run(prefs.LoadAsync); }
        catch { return; }
        ApplyShared(firstRun: false);
    }

    private void ApplyShared(bool firstRun)
    {
        if (Preferences is not { } prefs) return;

        var (next, changed, seeds) = MergeShared(_settings, prefs.Get);
        if (changed)
        {
            _settings = next;
            this.RaisePropertyChanged(nameof(Settings));
        }

        if (seeds.Count > 0)
        {
            // The file's copy is the only one until the database has it: written there first,
            // and only then dropped from the file. A failed write leaves the file as it was and
            // the next start seeds again.
            _ = Task.Run(async () =>
            {
                try
                {
                    foreach (var (key, value) in seeds) await prefs.SetAsync(key, value);
                    Save();
                }
                catch { /* the file still has it */ }
            });
        }
        else if (firstRun || changed)
            Save();   // the file drops its copy of what the database now holds
    }

    /// <summary>
    /// The merge itself, kept pure so it can be tested without a database or the settings file:
    /// what the settings become, whether anything moved, and which keys the database should be
    /// seeded with because it has no value and the file has one worth keeping.
    /// </summary>
    internal static (AgentSettings Next, bool Changed, List<(string Key, string Value)> Seeds) MergeShared(
        AgentSettings local, Func<string, string?> shared)
    {
        var next    = local.Clone();
        var changed = false;
        var seeds   = new List<(string, string)>();

        string Take(string key, string current, string fallback)
        {
            var value = shared(key);
            if (value is not null) { changed |= value != current; return value; }
            if (current != fallback) seeds.Add((key, current));
            return current;
        }

        next.AgentName    = Take(SharedKeys.AgentName,    local.AgentName,    AgentSettings.DefaultAgentName);
        next.UserName     = Take(SharedKeys.UserName,     local.UserName,     AgentSettings.DefaultUserName);
        next.UserGuidance = Take(SharedKeys.UserGuidance, local.UserGuidance, "");

        // The enum travels by name. A value that does not parse — a build that renamed one —
        // is treated as absent rather than as a different setting.
        if (shared(SharedKeys.Verbosity) is { } verbosity && Enum.TryParse<VerbositySetting>(verbosity, out var v))
        {
            changed |= v != local.Verbosity;
            next.Verbosity = v;
        }
        else if (local.Verbosity != VerbositySetting.Balanced)
            seeds.Add((SharedKeys.Verbosity, local.Verbosity.ToString()));

        return (next, changed, seeds);
    }

    /// <summary>
    /// Writes the shared half to the database. Fire-and-forget by design: the local file was
    /// written synchronously first, so nothing is lost if the process ends before this lands, and
    /// the preferences cache is updated before the write, so a read that follows sees the new
    /// value at once.
    ///
    /// <para>⚠️ One write at a time, of the latest settings. Settings save as they are typed, so
    /// two of these can be in flight a second apart, and unordered tasks could land the older one
    /// last — the database then holding a name the file and the screen no longer do. Each write
    /// waits its turn and then writes whatever is current, so the last to land is the newest.</para>
    /// </summary>
    private void SaveShared()
    {
        if (Preferences is not { } prefs) return;
        _ = Task.Run(async () =>
        {
            await _sharedWrite.WaitAsync().ConfigureAwait(false);
            try
            {
                var s = _settings;
                await prefs.SetAsync(SharedKeys.AgentName,    s.AgentName).ConfigureAwait(false);
                await prefs.SetAsync(SharedKeys.Verbosity,    s.Verbosity.ToString()).ConfigureAwait(false);
                await prefs.SetAsync(SharedKeys.UserName,     s.UserName).ConfigureAwait(false);
                await prefs.SetAsync(SharedKeys.UserGuidance, s.UserGuidance).ConfigureAwait(false);
            }
            catch { /* the file has it; the next start seeds what the database lacks */ }
            finally { _sharedWrite.Release(); }
        });
    }

    private readonly SemaphoreSlim _sharedWrite = new(1, 1);

    public void Configure(AgentSettings settings)
    {
        _settings = settings;
        ConfigureRoles();
        Save();
        SaveShared();
        this.RaisePropertyChanged(nameof(Settings));
    }

    /// <summary>
    /// Replaces the capsuleer's standing instructions and publishes the change.
    ///
    /// <para>⚠️ Published as a NEW Settings object. WhenAnyValue ignores a notification whose value
    /// is the same reference, so mutating the current one in place and raising would reach nobody
    /// — and the open Settings tab, which rebuilds its whole object on Save, would then write the
    /// old text straight back over the agent's change.</para>
    /// </summary>
    public void UpdateGuidance(string guidance)
    {
        var next = _settings.Clone();
        next.UserGuidance = guidance;
        _settings = next;
        Save();
        SaveShared();
        this.RaisePropertyChanged(nameof(Settings));
    }

    /// <summary>
    /// Writes the machine's half to the local file. The shared half is left at its defaults there
    /// once a database holds it — moved, not copied, so there is one place a standing instruction
    /// lives and no stale second copy to be found later. Without a database the file keeps all
    /// of it, as it always did.
    /// </summary>
    public void Save()
    {
        try
        {
            var forFile = Preferences is null ? _settings : WithoutShared(_settings);
            // The first voice in the single-voice fields too, for an older build reading the file;
            // and the data model in the single-model fields.
            forFile.MirrorLegacyVoice();
            forFile.MirrorLegacyModel();
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(forFile, _jsonOpts));
        }
        catch { /* non-fatal */ }
    }

    /// <summary>A copy with the shared half at its defaults: what the local file holds.</summary>
    internal static AgentSettings WithoutShared(AgentSettings s)
    {
        var local = s.Clone();
        local.AgentName    = AgentSettings.DefaultAgentName;
        local.Verbosity    = VerbositySetting.Balanced;
        local.UserName     = AgentSettings.DefaultUserName;
        local.UserGuidance = "";
        return local;
    }

    private void ConfigureRoles() => Roles.Configure(_settings, m => BuildProvider(m, _settings));

    /// <summary>
    /// What answers for one model, with the keys on <paramref name="keys"/> — null when it is not
    /// set up: no model chosen, no key for its service, no address for a server of our own.
    ///
    /// <para>⚠️ Every service the settings tab offers has to build something here. OpenAI and
    /// Local were selectable for months with no provider behind them, so choosing either yielded
    /// "not configured" — and nothing said why until a message was sent.</para>
    /// </summary>
    public static IAgentProvider? BuildProvider(ModelProfile m, AgentSettings keys) => m.ModelName.Length == 0 ? null : m.Provider switch
    {
        AgentProviderType.Claude when !string.IsNullOrWhiteSpace(keys.ClaudeApiKey)
            => new ClaudeProvider(keys.ClaudeApiKey, m.ModelName, keys.ClaudeCacheTtl),
        AgentProviderType.OpenAI when !string.IsNullOrWhiteSpace(keys.OpenAiApiKey)
            => OpenAiCompatibleProvider.OpenAi(keys.OpenAiApiKey, m.ModelName),
        AgentProviderType.Local when !string.IsNullOrWhiteSpace(m.Endpoint)
            => OpenAiCompatibleProvider.Local(m.Endpoint, m.ModelName, think: m.Think, apiKey: m.ApiKey),
        _ => null,
    };
}
