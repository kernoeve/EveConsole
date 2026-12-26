namespace EveConsole.Agent;

/// <summary>
/// What the generated schema cannot say.
///
/// <para><see cref="AgentSchema"/> lists every table and describe_tables gives exact columns, so
/// nothing here repeats a column list — that was the old mistake, and a stale one is worse than
/// none: MarketItemPrices was documented as BuyMax/SellMin, the real columns are
/// BuyPrice/SellPrice/Midpoint, and two queries failed on it before describe_tables told the
/// truth. Incomplete notes make the agent look; wrong notes make it fail with confidence.</para>
///
/// <para>So this carries only the three things generation cannot produce: which table answers
/// which QUESTION, what a coded value MEANS, and the traps where a query returns a plausible
/// number that is wrong. Every claim here was checked against the live database.</para>
/// </summary>
public static class AgentDataNotes
{
    public const string Notes = """
        # Data notes

        Column names come from describe_tables and nothing here restates them. These are the
        meanings, the joins that answer real questions, and the places a query returns a number
        that looks right and is not.

        ## Who the player IS — read this before any question about "my", "I" or "we"
        ⚠️ The player is ONE person who is the sum of every character in Characters plus every
        corporation in Corporations where IsPersonal is true. Every alt is the same player.
        "How much of this do I have", "what did I make this month", "my assets", "my wallet"
        means ALL of those together — never one character, unless the question names one.

        - Characters: the player's own characters, all of them. Corporations: the corporations the
          app has a token for — and IsPersonal is the line that matters. Personal (IsPersonal =
          true) corporations belong to the player: their wallets, assets, orders and jobs are the
          player's. The others are corporations the player merely has alts IN — an alliance's main
          corp, say — and their wallet, assets and orders belong to THAT corporation, not to the
          player. Leave them out of any "my" question unless it is explicitly about the corp.

        - So the owner set for a "my" question is:
            OwnerType = 'character'   AND OwnerId IN (SELECT "Id" FROM "Characters")
            OR OwnerType = 'corporation' AND OwnerId IN (SELECT "Id" FROM "Corporations" WHERE IsPersonal)
          against EsiAssets, EsiWalletBalances, EsiWalletJournal, EsiWalletTransactions,
          EsiMarketOrders, EsiIndustryJobs, EsiContracts, EsiBlueprints and the rest.

        - ⚠️ ISK moving BETWEEN the player's own characters and personal corporations is not
          income and not an expense; it is the same money changing pockets. In EsiWalletJournal a
          transfer is a row whose FirstPartyId AND SecondPartyId are both in that owner set —
          player_donation, player_trading, corporation_account_withdrawal into or out of a
          personal corp, a contract_price between two of their own characters. ⚠️ Do NOT assume
          it nets itself out: it appears on whichever of the two wallets the app polls, and that
          is often only one of them — a personal corp's wallet division, a character without a
          token. Measured over 30 days: 502B of internal debits against 265B of internal credits.
          Summed as-is, that is 237B of "expense" that never left the player. Exclude every row
          whose two parties are both the player's before calling anything income or expense —
          except a row whose two parties are the SAME id (market_escrow names the character on
          both sides and is the only journal trace a buy order leaves; keep it). The one
          same-party transfer is corporation_account_withdrawal from a corp to itself, a move
          between its own divisions; drop that. This is exactly the rule the app's own Income
          & Expense tool, Overview pies and Wallet charts apply, so your figures will match theirs.
          Money to or from anyone OUTSIDE that set — a stranger, a non-personal corp, an NPC —
          is real.

        ## Who someone is, and who they WERE
        ⚠️ These two tables answer different questions and swapping them gives a confident wrong
        answer. Read this before answering anything about who is in which corporation.

        - EsiCorpMembers is the CURRENT roster of a corporation the capsuleer has roles in, and it
          is the right answer to "is X still in the corp", "who has left", "which of these buyers
          are still with us". EsiCorpMemberTracking adds when each member joined and last logged
          in, but its rows outlive a departure (UpdatedAt stops advancing), so it is not a roster.
          Someone absent from EsiCorpMembers who appears in older data has left.

        - ⚠️ CharacterAffiliations is a cache from INTEL REPORTS ONLY, and it is both stale and
          sparse. A row is written when a character id first appears in a parsed intel channel,
          and refreshed only when they are reported again a week or more later. Nothing else
          writes to it.

          Two consequences, and the second is the one that catches people out:
          · Rows can be old: a character not reported lately keeps the corporation they had
            then. PulledAt is the last fetch, which for them may be months ago.
          · ABSENCE MEANS NOTHING. A character with no row was simply never reported in intel.
            It does NOT mean they have no corporation, are not in an alliance, or have left one.
            Contract counterparties, market counterparties and mail senders are mostly absent for
            this reason, so a LEFT JOIN to this table on that kind of question returns mostly
            nulls that mean "never seen in local intel".

          Never present a missing row as evidence about someone's affiliation, and never present a
          present row as current. If the question turns on where someone is NOW and they are not
          in a corporation the capsuleer has roles in, this database cannot tell — and esi_call
          CAN: POST characters/affiliation/ with the ids gives every one of them their current
          corporation and alliance in a single call, and GET characters/{id}/corporationhistory/
          says where anyone went and when. That is the answer to "who is still in the corp";
          do not stop at "the cache cannot say".

          It is deliberate. For reading old intel, the corp somebody was in at the time is the
          useful answer. It is the WRONG source for anything about the present: someone who left
          a corporation last month still reads as a member, and nothing about the row says so.

          Use it to name the corp attached to a historical sighting. Do not use it to decide where
          anyone is now. If the question is about current membership and the corporation is not
          one the capsuleer has roles in, look it up with esi_call rather than reporting a cached
          value as though it were current.

        - Characters holds the capsuleer's OWN authenticated characters only. Do not use it to
          decide who someone else is — most character ids in the database are not in it.

        ## Where an asset IS — region, system, station
        EsiAssets carries it directly: SolarSystemId and RegionId are filled by the app when the
        assets are polled. Filter and group on them; join SdeSolarSystems / SdeRegions only for
        the names. NULL means the place could not be resolved (a hangar in someone else's ship,
        a structure the app was never allowed to see — about 0.2% of rows): show those as
        unknown rather than letting a join drop them, and say so if a total leaves them out.

        The dockable PLACE is RootLocationId, typed by RootLocationType:
          'station'       an NPC station — name from SdeStations.StationId
          'other'         a player structure — name from Structures.StructureId (fallback
                          EsiStructureNames.StructureId)
          'solar_system'  in space; RootLocationId is the system itself
        ⚠️ LocationId is only the IMMEDIATE container — a hangar, a ship, a can. Never filter on
        it hoping it is a station or a system, and never try to walk it yourself.

        ## Contracts
        - EsiContracts is the header: IssuerId, AssigneeId, AcceptorId, Type, Status, Price,
          Reward, Collateral, Buyout, and the dates. "Who bought it" is AcceptorId; "who put it
          up" is IssuerId. ForCorporation says the contract belongs to a corporation rather than
          the character.
        - ⚠️ EsiContractItems.IsIncluded splits two completely different things. True is what the
          contract HANDS OVER; false is what it ASKS FOR in return. Both are present in real data.
          Summing without filtering adds what was given to what was demanded.
        - ⚠️ EsiContracts.ItemsPulled says whether the item list was ever retrieved. Some corp
          contracts issued by another corporation return 404 from ESI and their items are simply
          absent. A total over contract items silently under-counts unless those are excluded or
          the shortfall is stated.

        ## Build cost
        - BuildCosts is precomputed per item — total, materials, job cost and build time — and is
          what it costs THIS capsuleer to make the thing. It is not a market price and is usually
          well below one.
        - ⚠️ Bought = true means the item is treated as PURCHASED rather than manufactured, so its
          cost is an acquisition price and not a build. Mixing the two silently compares different
          things.
        - Build cost comes from the capsuleer's own industry setup, so it moves when that changes.
          IndyParks defines which structure builds which category — one park is IsDefault, and it
          is the one build cost and the opportunity tools use. IndyCategoryAssignments holds the
          per-category exceptions.

        ## Things the capsuleer has configured
        These say what they INTEND, which is often the real answer to "what should I do".
        - InvLevel* — target quantities of items they want to hold. Collections contain groups,
          groups contain items, and the group carries a multiplier.
        - MarketLevel* — the same shape, but targets for what should be listed on a market.
        - Worklist* — the industry planner's configuration. WorklistInvRules carries the
          thresholds that decide when something needs making, whether it is a final product, and
          where.
        - CorpStandingProjects — repeating corporation goals the capsuleer defined themselves,
          matched against live ESI corp projects.

        ## Industry jobs
        - ActivityId: 1 manufacturing, 3 time efficiency, 4 material efficiency, 5 copying,
          8 invention, 9 reactions.
        - Status is text: 'active', 'ready', 'delivered', 'cancelled', 'paused'.
        - OwnerType is 'character' or 'corporation', and OwnerId means a different thing for each.
          A query that ignores it mixes personal and corporate work.

        ## Local logs — only this PC, only since it was switched on
        - GameLogEvents and ChatMessages are read from the EVE client's own files on this machine.
          They cover only characters played here, and only since log import was enabled. They
          cannot be backfilled — if the answer is not there, it never will be.
        - ⚠️ GameLogEvents has no Message column. The line's text is in RawText. On SQLite an
          unknown double-quoted name is read as a string literal rather than failing, so querying
          "Message" returns the word Message on every row and looks like data.
        - ⚠️ The client writes an undock line only for NPC stations. Undocking from a player
          structure produces nothing, so movement.undocked is silent for anyone living in a
          Keepstar — absence there is not evidence.
        - For where a character is NOW and what they are flying, CharacterStatuses is better: it
          is polled from ESI, covers every authenticated character, and carries the current ship.

        ## Corp moon mining
        - EsiCorpMiningLedgerDays holds a row per day a character mined an ore at a corp refinery:
          Quantity is that day's total, so SUM it over a period; LastUpdated is the DATE (00:00 UTC).
          RecordedCorporationId is the miner's corp that day — outsiders with access mine there too.

        ## Two general traps
        - ⚠️ Anything keyed by ConfigId, GroupId or OwnerType holds a row PER key. Joining without
          filtering multiplies every SUM by however many exist, and the result looks plausible.
        - ⚠️ A count belongs in SQL. COUNT() and SUM() let the database do the counting; fetching
          rows and counting them is capped by LIMIT and gives the limit back as though it were the
          answer.
        """;

    /// <summary>How to go about a question, and the one way to value things. The in-app agent's prompt and the MCP server's guide both say it.</summary>
    public const string Answering = """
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
            columns are ConfigId, TypeId, BuyPrice, SellPrice, Midpoint, FromMarketData, SellEstimated

        So: join MarketItemPrices on TypeId, take the column AssetValuePriceType names, and

        ⚠️ ALWAYS filter ConfigId to AssetValueConfigId. There are several configured price
        sources and MarketItemPrices holds a row PER SOURCE per item. An unfiltered join
        returns one row per source and multiplies every SUM by however many exist — this has
        already produced totals several times too large, which looked plausible and were not.

        ⚠️ Use these stored prices. Do NOT compute from MarketRawOrders — that is the raw order
        book, it is far slower, and it bypasses the percentile filtering, the buy/sell/midpoint
        choice and the build-cost gap fill that make the stored number the app's own answer.

        ⚠️ The stored price ALREADY includes the "% over build cost" fill for items with no
        market. Rows carrying FromMarketData = false are that fill, as is the
        SellPrice of a row with SellEstimated = true (the market had bids only). Do not add a markup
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
        """;
}
