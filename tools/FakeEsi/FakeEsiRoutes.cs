namespace EveConsole.Tools.FakeEsi;

/// <summary>
/// The fake web for a <see cref="FakeWorld"/>: its sign-ins on the SSO, and every ESI route the
/// app's polling asks for, answered from the world. Paged lists are paged small on purpose, so the
/// app has to walk the pages.
/// </summary>
public static class FakeEsi
{
    // Page sizes: small, so a pilot with a few rows already spans pages.
    public const int JournalPage = 2, HistoryPage = 2, AssetPage = 4;

    public static FakeWeb Create(FakeWorld world)
    {
        var sso = new FakeSso();
        sso.Add(world.Alpha.Account);
        sso.Add(world.Bravo.Account);
        sso.Add(world.Charlie);
        sso.Add(world.Corp.Account);
        foreach (var id in new[] { FakeWorld.AlphaId, FakeWorld.BravoId, FakeWorld.CharlieId })
            sso.Affiliate(id, FakeWorld.CorpId, FakeWorld.AllianceId);

        var web = new FakeWeb(sso);
        sso.Install(web);
        Public(web, world);
        Markets(web, world);
        Characters(web, world);
        Corporation(web, world);
        return web;
    }

    private static FakeResponse Json(object value, int cacheSeconds = 300) => FakeResponse.Json(value, cacheSeconds);

    /// <summary>assets/names: each item id in the body with its name, "None" where it has none.</summary>
    private static FakeResponse Names(Dictionary<long, string> named, string body)
    {
        var ids = System.Text.Json.JsonSerializer.Deserialize<List<long>>(body.Length > 0 ? body : "[]") ?? [];
        return Json(ids.Select(id => new { item_id = id, name = named.GetValueOrDefault(id, "None") }).ToList(), 0);
    }

    // ── Public ───────────────────────────────────────────────────────────────

    private static void Public(FakeWeb web, FakeWorld w)
    {
        web.Esi("status", FakeAuth.None, null, _ => Json(new
        {
            players = 23_456, server_version = "9999999", start_time = w.Now.AddHours(-6),
        }, 30));

        web.Esi("characters/{}", FakeAuth.None, null, c =>
            FakeWorld.Names.FirstOrDefault(n => n.Id == c.Id(0) && n.Category == "character") is { Name: { } name }
                ? Json(new
                {
                    name, corporation_id = FakeWorld.CorpId, alliance_id = FakeWorld.AllianceId,
                    birthday = w.Now.AddYears(-5), bloodline_id = 1, race_id = 1, gender = "female", security_status = 1.5,
                }, 3600)
                : FakeResponse.Error(404, "Character not found"));

        web.Esi("corporations/{}", FakeAuth.None, null, c => c.Id(0) switch
        {
            FakeWorld.CorpId => Json(new
            {
                name = w.Corp.Name, ticker = w.Corp.Ticker, member_count = 2, ceo_id = FakeWorld.AlphaId,
                creator_id = FakeWorld.AlphaId, alliance_id = FakeWorld.AllianceId, tax_rate = 0.1,
                date_founded = w.Now.AddYears(-3), home_station_id = FakeWorld.Hub,
            }, 3600),
            FakeWorld.OtherCorp => Json(new
            {
                name = "Elsewhere Holdings", ticker = "ELSE", member_count = 7, ceo_id = FakeWorld.ZuluId,
                creator_id = FakeWorld.ZuluId, tax_rate = 0.1,
            }, 3600),
            _ => FakeResponse.Error(404, "Corporation not found"),
        });

        web.Esi("alliances/{}", FakeAuth.None, null, c => c.Id(0) == FakeWorld.AllianceId
            ? Json(new
            {
                name = "Fictional Alliance", ticker = "FICT", creator_id = FakeWorld.AlphaId,
                creator_corporation_id = FakeWorld.CorpId, executor_corporation_id = FakeWorld.CorpId,
                date_founded = w.Now.AddYears(-2),
            }, 3600)
            : FakeResponse.Error(404, "Alliance not found"));

        // ⚠️ As ESI: one id it does not know fails the whole request.
        web.EsiPost("universe/names", FakeAuth.None, null, c =>
        {
            var ids = System.Text.Json.JsonSerializer.Deserialize<List<long>>(c.Body) ?? [];
            var known = ids.Distinct().Select(id => FakeWorld.Names.FirstOrDefault(n => n.Id == id)).ToList();
            if (known.Any(n => n.Name is null)) return FakeResponse.Error(404, "Ensure all IDs are valid before resolving.");
            return Json(known.Select(n => new { id = n.Id, name = n.Name, category = n.Category }).ToList(), 3600);
        });

        // Who a character belongs to: the three pilots to the corporation in the alliance, the trader to
        // a corporation of its own with none. ESI leaves out an id it does not know.
        web.EsiPost("characters/affiliation", FakeAuth.None, null, c =>
        {
            var ids = System.Text.Json.JsonSerializer.Deserialize<List<long>>(c.Body) ?? [];
            return Json(ids.Distinct().Select(id => id switch
            {
                FakeWorld.AlphaId or FakeWorld.BravoId or FakeWorld.CharlieId =>
                    (object?)new { character_id = id, corporation_id = (long)FakeWorld.CorpId, alliance_id = (long?)FakeWorld.AllianceId },
                FakeWorld.ZuluId => new { character_id = id, corporation_id = (long)FakeWorld.OtherCorp, alliance_id = (long?)null },
                _ => null,
            }).Where(a => a is not null).ToList(), 3600);
        });

        // Names to ids, as ESI answers: exact names, any case, grouped by kind; a name it does
        // not know is left out.
        web.EsiPost("universe/ids", FakeAuth.None, null, c =>
        {
            var names = System.Text.Json.JsonSerializer.Deserialize<List<string>>(c.Body) ?? [];
            var found = FakeWorld.Names.Where(n => names.Contains(n.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            return Json(found.GroupBy(n => n.Category switch
                {
                    "solar_system" => "systems", "inventory_type" => "inventory_types", var k => k + "s",
                })
                .ToDictionary(g => g.Key, g => g.Select(n => new { id = n.Id, name = n.Name }).ToList()), 3600);
        });

        web.Esi("universe/stations/{}", FakeAuth.None, null, c =>
            FakeWorld.Stations.FirstOrDefault(s => s.Id == c.Id(0)) is { Name: { } name } s
                ? Json(new
                {
                    station_id = s.Id, name, system_id = s.System, type_id = 1_529, owner = FakeWorld.NpcCorp, race_id = 1,
                    position = new { x = 1.0e10, y = 2.0e9, z = -3.0e10 }, max_dockable_ship_volume = 50_000_000,
                    office_rental_cost = 10_000, reprocessing_efficiency = 0.5, reprocessing_stations_take = 0.05,
                    services = new[] { "market", "factory" },
                }, 3600)
                : FakeResponse.Error(404, "Station not found"));

        web.Esi("universe/structures", FakeAuth.None, null, _ => Json(Array.Empty<long>(), 3600));

        web.Esi("killmails/{}/{}", FakeAuth.None, null, c =>
            c.Id(0) == w.Kill.KillmailId && c.Args[1] == w.Kill.KillmailHash
                ? Json(new
                {
                    killmail_id = w.Kill.KillmailId, killmail_time = w.Now.AddHours(-4), solar_system_id = FakeWorld.SysBravo,
                    victim = new
                    {
                        character_id = FakeWorld.ZuluId, corporation_id = FakeWorld.OtherCorp, ship_type_id = FakeWorld.Hauler,
                        damage_taken = 4_200, position = new { x = 1.0, y = 2.0, z = 3.0 },
                        items = new[] { new { flag = 5, item_type_id = FakeWorld.MinA, quantity_dropped = 10, singleton = 0 } },
                    },
                    attackers = new[]
                    {
                        new
                        {
                            character_id = FakeWorld.AlphaId, corporation_id = FakeWorld.CorpId, alliance_id = FakeWorld.AllianceId,
                            damage_done = 4_200, final_blow = true, security_status = 1.5, ship_type_id = FakeWorld.Hull,
                            weapon_type_id = FakeWorld.Weapon,
                        },
                    },
                }, 86_400)
                : FakeResponse.Error(422, "Invalid killmail_id and/or killmail_hash"));

        web.Esi("universe/structures/{}", FakeAuth.AnyToken, "esi-universe.read_structures.v1", c => c.Id(0) == FakeWorld.Citadel
            ? Json(new
            {
                name = FakeWorld.CitadelName, owner_id = FakeWorld.CorpId, solar_system_id = FakeWorld.SysAlpha,
                type_id = FakeWorld.CitadelType, position = new { x = 1.5e11, y = -2.5e10, z = 3.5e11 },
            }, 3600)
            : FakeResponse.Error(403, "Forbidden"));
    }

    // ── Markets and the map's public feeds ───────────────────────────────────

    /// <summary>What every type sells for in the made-up world: the middle of its book, ISK.</summary>
    public static readonly IReadOnlyDictionary<int, double> Prices = new Dictionary<int, double>
    {
        [FakeWorld.MinA] = 5.5, [FakeWorld.MinB] = 7.25, [FakeWorld.Ore] = 21, [FakeWorld.Hull] = 25_000_000,
        [FakeWorld.Hauler] = 60_000_000, [FakeWorld.Part] = 1_500, [FakeWorld.PartPrint] = 1_250_000,
        [FakeWorld.CitadelType] = 900_000_000, [FakeWorld.Container] = 30_000, [FakeWorld.FuelBlock] = 15_000,
        [FakeWorld.ImplantA] = 12_000_000, [FakeWorld.ImplantB] = 8_000_000,
    };

    /// <summary>
    /// The public market: the same book in every region asked for (the app's default price sources
    /// are two regions of the real map, and this world has no others), a sell and a buy order for
    /// each priced type at the hub; thirty days of history for each; the adjusted prices; one public
    /// contract. And the map's feeds: jumps, kills, cost indices, sovereignty, nothing in incursions
    /// or faction warfare.
    /// </summary>
    private static void Markets(FakeWeb web, FakeWorld w)
    {
        var orders = Prices.SelectMany((p, i) => new (int Type, object Order)[]
        {
            (p.Key, new
            {
                order_id = 9_390_000_000L + i * 2, type_id = p.Key, is_buy_order = false, price = p.Value * 1.05,
                volume_remain = 1_000, volume_total = 2_000, min_volume = 1, location_id = FakeWorld.Hub,
                system_id = FakeWorld.SysAlpha, range = "region", issued = w.Now.AddHours(-6), duration = 90,
            }),
            (p.Key, new
            {
                order_id = 9_390_000_001L + i * 2, type_id = p.Key, is_buy_order = true, price = p.Value * 0.95,
                volume_remain = 800, volume_total = 1_000, min_volume = 1, location_id = FakeWorld.Hub,
                system_id = FakeWorld.SysAlpha, range = "station", issued = w.Now.AddHours(-8), duration = 90,
            }),
        }).ToList();
        web.Esi("markets/{}/orders", FakeAuth.None, null, c =>
            c.Query.TryGetValue("type_id", out var t) && int.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out var only)
                ? FakeResponse.Paged(orders.Where(o => o.Type == only).Select(o => o.Order).ToList(), 1_000, c.Page, 300)
                : FakeResponse.Paged(orders.Select(o => o.Order).ToList(), 1_000, c.Page, 300));

        // The citadel's own market, for a pilot it lets dock: the same book, half the price again.
        web.Esi("markets/structures/{}", FakeAuth.AnyToken, "esi-markets.structure_markets.v1", c => c.Id(0) == FakeWorld.Citadel
            ? FakeResponse.Paged(Prices.Select((p, i) => (object)new
              {
                  order_id = 9_391_000_000L + i, type_id = p.Key, is_buy_order = false, price = p.Value * 1.5,
                  volume_remain = 100, volume_total = 100, min_volume = 1, location_id = FakeWorld.Citadel,
                  range = "station", issued = w.Now.AddHours(-3), duration = 90,
              }).ToList(), 1_000, c.Page, 300)
            : FakeResponse.Error(403, "Market access denied"));

        web.Esi("markets/{}/history", FakeAuth.None, null, c =>
        {
            var type = c.Query.TryGetValue("type_id", out var t) && int.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out var asked) ? asked : 0;
            if (!Prices.TryGetValue(type, out var price)) return FakeResponse.Error(404, "Type not found!");
            return Json(Enumerable.Range(1, 30).Select(d => new
            {
                date = w.Now.AddDays(-d).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                average = price * (1 + 0.01 * (d % 5)), highest = price * 1.1, lowest = price * 0.9,
                order_count = 10 + d, volume = 1_000L * (d % 7 + 1),
            }).ToList(), 3600);
        });

        web.Esi("markets/prices", FakeAuth.None, null, _ =>
            Json(Prices.Select(p => new { type_id = p.Key, adjusted_price = p.Value * 0.98, average_price = p.Value }).ToList(), 3600));

        web.Esi("industry/systems", FakeAuth.None, null, _ => Json(FakeWorld.Systems.Select((s, i) => new
        {
            solar_system_id = s.Id,
            cost_indices = new[]
            {
                new { activity = "manufacturing", cost_index = 0.02 + i * 0.01 },
                new { activity = "researching_time_efficiency", cost_index = 0.01 },
                new { activity = "researching_material_efficiency", cost_index = 0.01 },
                new { activity = "copying", cost_index = 0.01 },
                new { activity = "invention", cost_index = 0.03 },
                new { activity = "reaction", cost_index = 0.015 },
            },
        }).ToList(), 3600));

        web.Esi("universe/system_jumps", FakeAuth.None, null, _ =>
            Json(FakeWorld.Systems.Select((s, i) => new { system_id = s.Id, ship_jumps = 120 + 40 * i }).ToList(), 3600));
        web.Esi("universe/system_kills", FakeAuth.None, null, _ =>
            Json(FakeWorld.Systems.Select((s, i) => new { system_id = s.Id, ship_kills = 2 + i, pod_kills = i, npc_kills = 50 + 10 * i }).ToList(), 3600));
        // The new API's shape: Sys-Alpha an NPC faction's, Sys-Bravo the alliance's, with a hub.
        web.Esi("sovereignty/systems", FakeAuth.None, null, _ => Json(new
        {
            solar_systems = new object[]
            {
                new { solar_system_id = FakeWorld.SysAlpha, claim = new { faction = new { faction_id = FakeWorld.Faction } } },
                new
                {
                    solar_system_id = FakeWorld.SysBravo,
                    claim = new
                    {
                        alliance = new
                        {
                            alliance_id = FakeWorld.AllianceId, corporation_id = FakeWorld.CorpId, is_capital_system = true,
                            sovereignty_hub = new
                            {
                                id = 1_080_000_000_001L,
                                vulnerability_window = new { start = w.Now.AddHours(2), end = w.Now.AddHours(6) },
                            },
                            development = new { activity_defense_multiplier = 3.2, military_level = 2, industrial_level = 3, strategic_level = 1 },
                        },
                    },
                },
            },
        }, 3600));
        web.Esi("sovereignty/campaigns", FakeAuth.None, null, _ => Json(Array.Empty<object>(), 5));
        web.Esi("skyhooks/raidable", FakeAuth.None, null, _ =>
        {
            // One that can be raided now, one that can later.
            object Hook(long planet, int system, double from) => new { planet_id = planet, solar_system_id = system,
                theft_vulnerability = new { start = w.Now.AddMinutes(from), end = w.Now.AddMinutes(from + 120) } };
            return Json(new { skyhooks = new[] { Hook(FakeWorld.Planet, FakeWorld.SysAlpha, -10), Hook(FakeWorld.Planet + 1, FakeWorld.SysBravo, 60) } }, 300);
        });
        web.Esi("incursions", FakeAuth.None, null, _ => Json(Array.Empty<object>(), 300));
        web.Esi("fw/systems", FakeAuth.None, null, _ => Json(Array.Empty<object>(), 1800));

        const int publicContract = 930_000_001;
        web.Esi("contracts/public/{}", FakeAuth.None, null, c => c.Id(0) == FakeWorld.Region
            ? FakeResponse.Paged(new[]
            {
                new
                {
                    contract_id = publicContract, issuer_id = FakeWorld.ZuluId, issuer_corporation_id = FakeWorld.OtherCorp,
                    type = "item_exchange", date_issued = w.Now.AddHours(-12), date_expired = w.Now.AddDays(13),
                    price = 2_000_000.0, reward = 0.0, collateral = 0.0, volume = 10.0, start_location_id = FakeWorld.Hub,
                    end_location_id = FakeWorld.Hub, title = "Spare parts", for_corporation = false, days_to_complete = 0,
                },
            }, 1_000, c.Page, 1800)
            : FakeResponse.Paged(Array.Empty<object>(), 1_000, c.Page, 1800));
        web.Esi("contracts/public/items/{}", FakeAuth.None, null, c => c.Id(0) == publicContract
            ? FakeResponse.Paged(new[] { new { record_id = 9_430_000_001L, type_id = FakeWorld.Part, quantity = 1_000, is_included = true } }, 1_000, c.Page, 3600)
            : FakeResponse.Error(404, "Contract not found!"));
    }

    // ── Characters ───────────────────────────────────────────────────────────

    private static void Characters(FakeWeb web, FakeWorld w)
    {
        FakePilot? Who(FakeCall c) => c.Id(0) switch
        {
            FakeWorld.AlphaId => w.Alpha,
            FakeWorld.BravoId => w.Bravo,
            _                 => null,
        };

        // A route for a pilot: the answer, or the 404 ESI gives a character it does not know.
        void Char(string route, string scope, Func<FakePilot, FakeCall, FakeResponse> answer) =>
            web.Esi(route, FakeAuth.Character, scope, c => Who(c) is { } p ? answer(p, c) : FakeResponse.Error(404, "Character not found"));

        const string Skills = "esi-skills.read_skills.v1", Wallet = "esi-wallet.read_character_wallet.v1";
        const string Orders = "esi-markets.read_character_orders.v1", Contracts = "esi-contracts.read_character_contracts.v1";
        const string Mail = "esi-mail.read_mail.v1", Planets = "esi-planets.manage_planets.v1";

        Char("characters/{}/skills", Skills, (p, _) => Json(new SkillsAnswer(p.Skills, p.Skills.Sum(s => s.SkillpointsInSkill), 1_000), 120));
        Char("characters/{}/skillqueue", "esi-skills.read_skillqueue.v1", (p, _) => Json(p.SkillQueue, 120));
        Char("characters/{}/attributes", Skills, (p, _) => Json(p.Attributes, 120));
        Char("characters/{}/wallet", Wallet, (p, _) => Json(p.WalletBalance, 120));
        Char("characters/{}/wallet/journal", Wallet, (p, c) => FakeResponse.Paged(p.Journal, JournalPage, c.Page, 3600));

        // A cursor, not pages: newest first, and from_id asks for what is older.
        Char("characters/{}/wallet/transactions", Wallet, (p, c) =>
        {
            var from = c.Query.TryGetValue("from_id", out var f) ? long.Parse(f, System.Globalization.CultureInfo.InvariantCulture) : long.MaxValue;
            return Json(p.Transactions.Where(t => t.TransactionId < from).OrderByDescending(t => t.TransactionId).ToList(), 3600);
        });

        Char("characters/{}/industry/jobs", "esi-industry.read_character_jobs.v1", (p, _) => Json(p.Jobs, 300));
        Char("characters/{}/orders", Orders, (p, _) => Json(p.Orders, 1200));
        Char("characters/{}/orders/history", Orders, (p, c) => FakeResponse.Paged(p.OrderHistory, HistoryPage, c.Page, 3600));
        Char("characters/{}/assets", "esi-assets.read_assets.v1", (p, c) => FakeResponse.Paged(p.Assets, AssetPage, c.Page, 3600));
        Char("characters/{}/blueprints", "esi-characters.read_blueprints.v1", (p, c) => FakeResponse.Paged(p.Blueprints, 1_000, c.Page, 3600));
        Char("characters/{}/contracts", Contracts, (p, c) => FakeResponse.Paged(p.Contracts, 1_000, c.Page, 300));
        Char("characters/{}/contracts/{}/items", Contracts, (p, c) =>
            p.ContractItems.TryGetValue((int)c.Id(1), out var items) ? Json(items, 3600) : FakeResponse.Error(404, "Contract not found!"));
        Char("characters/{}/clones", "esi-clones.read_clones.v1", (p, _) => Json(p.Clones, 120));
        Char("characters/{}/implants", "esi-clones.read_implants.v1", (p, _) => Json(p.Implants, 120));
        Char("characters/{}/fatigue", "esi-characters.read_fatigue.v1", (p, _) => Json(p.Fatigue, 300));
        Char("characters/{}/mining", "esi-industry.read_character_mining.v1", (p, c) => FakeResponse.Paged(p.Mining, 1_000, c.Page, 600));
        Char("characters/{}/notifications", "esi-characters.read_notifications.v1", (p, _) => Json(p.Notifications, 600));
        Char("characters/{}/contacts", "esi-characters.read_contacts.v1", (p, c) => FakeResponse.Paged(p.Contacts, 1_000, c.Page, 300));
        Char("characters/{}/killmails/recent", "esi-killmails.read_killmails.v1", (p, c) => FakeResponse.Paged(p.Killmails, 1_000, c.Page, 300));
        Char("characters/{}/planets", Planets, (p, _) => Json(p.Colonies, 600));
        Char("characters/{}/planets/{}", Planets, (p, c) =>
            p.Colonies.Any(col => col.PlanetId == c.Id(1)) ? Json(w.Layouts.GetValueOrDefault((int)c.Id(1)) ?? Layout(w), 600) : FakeResponse.Error(404, "Colony not found"));
        // A pilot's search, by the categories asked for: the stations and the citadel, and the made-up
        // world's other names, whose names hold what was typed. Only the categories that found something.
        Char("characters/{}/search", "esi-search.search_structures.v1", (p, c) =>
        {
            var text = c.Query.TryGetValue("search", out var q) ? q : "";
            var categories = c.Query.TryGetValue("categories", out var k) ? k.Split(',', StringSplitOptions.RemoveEmptyEntries) : [];
            bool Has(string name) => text.Length >= 3 && name.Contains(text, StringComparison.OrdinalIgnoreCase);
            var found = new Dictionary<string, long[]>();
            foreach (var category in categories)
            {
                long[] ids = category switch
                {
                    "station"   => [.. FakeWorld.Stations.Where(st => Has(st.Name)).Select(st => st.Id)],
                    "structure" => Has(FakeWorld.CitadelName) ? [FakeWorld.Citadel] : [],
                    _           => [.. FakeWorld.Names.Where(n => n.Category == category && Has(n.Name)).Select(n => n.Id)],
                };
                if (ids.Length > 0) found[category] = ids;
            }
            return Json(found, 3600);
        });
        Char("characters/{}/agents_research", "esi-characters.read_agents_research.v1", (p, _) => Json(p.Research, 3600));
        Char("characters/{}/loyalty/points", "esi-characters.read_loyalty.v1", (p, _) => Json(p.Loyalty, 3600));
        Char("characters/{}/medals", "esi-characters.read_medals.v1", (p, _) => Json(p.Medals, 3600));
        Char("characters/{}/standings", "esi-characters.read_standings.v1", (p, _) => Json(p.Standings, 3600));
        Char("characters/{}/titles", "esi-characters.read_titles.v1", (p, _) => Json(p.Titles, 3600));
        Char("characters/{}/roles", "esi-characters.read_corporation_roles.v1", (p, _) => Json(p.Roles, 3600));
        Char("characters/{}/fittings", "esi-fittings.read_fittings.v1", (p, _) => Json(p.Fittings, 300));
        // Writing fittings, as ESI takes it: a new fitting gets the next id (201); deleting one that is
        // not there is a 404. ESI cannot change a fitting, only add and remove.
        web.EsiPost("characters/{}/fittings", FakeAuth.Character, "esi-fittings.write_fittings.v1", c =>
        {
            if (Who(c) is not { } p) return FakeResponse.Error(404, "Character not found");
            using var doc = System.Text.Json.JsonDocument.Parse(c.Body.Length > 0 ? c.Body : "{}");
            var root = doc.RootElement;
            if (!root.TryGetProperty("name", out var name) || !root.TryGetProperty("ship_type_id", out var ship)
                || !root.TryGetProperty("items", out var items) || items.ValueKind != System.Text.Json.JsonValueKind.Array)
                return FakeResponse.Error(400, "name, ship_type_id and items are required");
            lock (p.Fittings)
            {
                var id = p.Fittings.Count == 0 ? 1 : p.Fittings.Max(f => f.FittingId) + 1;
                p.Fittings.Add(new Fitting(id, name.GetString() ?? "",
                    root.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "", ship.GetInt32(),
                    items.EnumerateArray().Select(i => new FittingItem(i.GetProperty("type_id").GetInt32(),
                        i.GetProperty("flag").GetString() ?? "", i.GetProperty("quantity").GetInt32())).ToList()));
                return new FakeResponse { Status = 201, Body = $"{{\"fitting_id\":{id}}}", CacheSeconds = 0 };
            }
        });
        web.Map(FakeWeb.EsiHost, HttpMethod.Delete, "characters/{}/fittings/{}", FakeAuth.Character, "esi-fittings.write_fittings.v1", c =>
        {
            if (Who(c) is not { } p) return FakeResponse.Error(404, "Character not found");
            lock (p.Fittings)
                return p.Fittings.RemoveAll(f => f.FittingId == c.Id(1)) > 0
                    ? new FakeResponse { Status = 204, CacheSeconds = 0 }
                    : FakeResponse.Error(404, "Fitting not found");
        });
        // Names of items, as ESI answers them: every id asked about, "None" for one never named.
        web.EsiPost("characters/{}/assets/names", FakeAuth.Character, "esi-assets.read_assets.v1", c =>
            Who(c) is { } p ? Names(p.ItemNames, c.Body) : FakeResponse.Error(404, "Character not found"));
        Char("characters/{}/mail/labels", Mail, (p, _) => Json(new { labels = p.MailLabels, total_unread_count = p.MailLabels.Sum(l => l.UnreadCount) }, 30));
        // ⚠️ Under the list's lock: a check delivers mail into it (FakeWorld.Deliver) while the app polls.
        Char("characters/{}/mail", Mail, (p, _) => { lock (p.Mail) return Json(p.Mail.Select(m => new
        {
            mail_id = m.MailId, from = m.From, subject = m.Subject, timestamp = m.Timestamp, is_read = m.IsRead,
            labels = m.Labels, recipients = m.Recipients,
        }).ToList(), w.MailCacheSeconds); });
        Char("characters/{}/mail/{}", Mail, (p, c) => { lock (p.Mail) return p.Mail.FirstOrDefault(m => m.MailId == c.Id(1)) is { } m
            ? Json(new { body = m.Body, from = m.From, subject = m.Subject, timestamp = m.Timestamp, read = m.IsRead, labels = m.Labels, recipients = m.Recipients }, 3600)
            : FakeResponse.Error(404, "Mail not found"); });

        // Sending, as ESI takes it: the mail id back (201), and the mail delivered to every made-up
        // pilot among the recipients, filed under their Inbox. What was sent is kept in SentMail. A body
        // over the limit is refused in ESI's own words.
        web.EsiPost("characters/{}/mail", FakeAuth.Character, "esi-mail.send_mail.v1", c =>
        {
            if (Who(c) is not { } from) return FakeResponse.Error(404, "Character not found");
            using var doc = System.Text.Json.JsonDocument.Parse(c.Body.Length > 0 ? c.Body : "{}");
            var root = doc.RootElement;
            var subject = root.TryGetProperty("subject", out var su) ? su.GetString() ?? "" : "";
            var body    = root.TryGetProperty("body", out var bo) ? bo.GetString() ?? "" : "";
            var to = root.TryGetProperty("recipients", out var re) && re.ValueKind == System.Text.Json.JsonValueKind.Array
                ? re.EnumerateArray().Select(r => new MailRecipient(r.GetProperty("recipient_id").GetInt64(), r.GetProperty("recipient_type").GetString() ?? "")).ToList()
                : [];
            if (subject.Length == 0 || body.Length == 0 || to.Count == 0) return FakeResponse.Error(400, "subject, body and recipients are required");
            if (body.Length > w.MailBodyLimit) return FakeResponse.Error(400, $"Maximum body length is {w.MailBodyLimit}");
            var id = w.Deliver(from.Id, subject, body, to);
            return new FakeResponse { Status = 201, Body = id.ToString(System.Globalization.CultureInfo.InvariantCulture), CacheSeconds = 0 };
        });
        web.Map(FakeWeb.EsiHost, HttpMethod.Put, "characters/{}/mail/{}", FakeAuth.Character, "esi-mail.organize_mail.v1", c =>
        {
            if (Who(c) is not { } p) return FakeResponse.Error(404, "Character not found");
            lock (p.Mail)
            {
                var i = p.Mail.FindIndex(m => m.MailId == c.Id(1));
                if (i < 0) return FakeResponse.Error(404, "Mail not found");
                using var doc = System.Text.Json.JsonDocument.Parse(c.Body.Length > 0 ? c.Body : "{}");
                if (doc.RootElement.TryGetProperty("read", out var r) && r.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
                    p.Mail[i] = p.Mail[i] with { IsRead = r.GetBoolean() };
            }
            return new FakeResponse { Status = 204, CacheSeconds = 0 };
        });
        Char("characters/{}/online", "esi-location.read_online.v1", (p, _) => Json(p.Online, 60));
        Char("characters/{}/location", "esi-location.read_location.v1", (p, _) => Json(p.Location, 5));
        Char("characters/{}/ship", "esi-location.read_ship_type.v1", (p, _) => Json(p.Ship, 5));

        // Setting the in-game autopilot, as ESI takes it: a POST with the destination in the query,
        // signed by the character whose client it is, answered 204 with no body. Which character, and
        // where to, are read back from Seen (its Owner is none; TokenCharacter says who).
        web.EsiPost("ui/autopilot/waypoint", FakeAuth.AnyToken, "esi-ui.write_waypoint.v1", c =>
            c.Query.ContainsKey("destination_id") && c.Query.ContainsKey("clear_other_waypoints") && c.Query.ContainsKey("add_to_beginning")
                ? new FakeResponse { Status = 204, CacheSeconds = 0 }
                : FakeResponse.Error(400, "destination_id, add_to_beginning and clear_other_waypoints are required"));

        // Showing an item in the market window of the game.
        web.EsiPost("ui/openwindow/marketdetails", FakeAuth.AnyToken, "esi-ui.open_window.v1", c =>
            c.Query.ContainsKey("type_id") ? new FakeResponse { Status = 204, CacheSeconds = 0 } : FakeResponse.Error(400, "type_id is required"));

        web.Esi("alliances/{}/contacts", FakeAuth.Alliance, "esi-alliances.read_contacts.v1", _ => Json(new[]
        {
            new Contact(FakeWorld.OtherCorp, "corporation", -5),
            new Contact(FakeWorld.ZuluId, "character", 10),
        }, 300));

        // ── The new API: no version, no trailing slash ─────────────────────────
        Char("characters/{}/structures/mercenary-dens", "esi-structures.read_character.v1", (p, _) =>
            Json(new { mercenary_dens = p.Dens.Select(d => new { id = d.Id, planet_id = d.PlanetId }).ToList() }, 3600));
        Char("characters/{}/structures/mercenary-dens/{}", "esi-structures.read_character.v1", (p, c) =>
            p.Dens.FirstOrDefault(d => d.Id == c.Id(1)) is { } d
                ? Json(new
                {
                    id = d.Id, type_id = d.TypeId, state = d.State,
                    skyhook = new { id = d.SkyhookId, planet_id = d.PlanetId, corporation_id = FakeWorld.CorpId },
                    infomorphs = new { amount = d.Infomorphs },
                    evolution = new
                    {
                        development = new { amount = d.Development, level = d.DevelopmentLevel },
                        anarchy     = new { amount = d.Anarchy, level = d.AnarchyLevel },
                    },
                }, 3600)
                : FakeResponse.Error(404, "Mercenary den not found"));
        Char("characters/{}/mercenary-tactical-operations", "esi-activities.read_character.v1", (p, _) =>
            Json(new { operations = p.Operations.Select(o => new { id = o.Id, mercenary_den_id = o.MercenaryDenId }).ToList() }, 300));
        Char("characters/{}/mercenary-tactical-operations/{}", "esi-activities.read_character.v1", (p, c) =>
            p.Operations.FirstOrDefault(o => o.Id == c.Args[1]) is { } o ? Json(o, 300) : FakeResponse.Error(404, "Operation not found"));
    }

    /// <summary>A colony's layout: a command centre linked to an extractor that is running.</summary>
    private static object Layout(FakeWorld w) => new
    {
        links = new[] { new { source_pin_id = 1_070_000_000_001L, destination_pin_id = 1_070_000_000_002L, link_level = 0 } },
        pins = new object[]
        {
            new
            {
                pin_id = 1_070_000_000_001L, type_id = FakeWorld.CommandCenter, latitude = 1.2, longitude = 0.4,
                contents = new[] { new { type_id = FakeWorld.Resource, amount = 1_500L } },
            },
            new
            {
                pin_id = 1_070_000_000_002L, type_id = FakeWorld.Extractor, latitude = 1.25, longitude = 0.45,
                install_time = w.Now.AddDays(-1), expiry_time = w.Now.AddDays(2), last_cycle_start = w.Now.AddMinutes(-20),
                contents = Array.Empty<object>(),
                extractor_details = new
                {
                    cycle_time = 1_800, head_radius = 0.01, product_type_id = FakeWorld.Resource, qty_per_cycle = 900,
                    heads = new[] { new { head_id = 0, latitude = 1.26, longitude = 0.46 } },
                },
            },
        },
        routes = Array.Empty<object>(),
    };

    // ── The corporation ──────────────────────────────────────────────────────

    private static void Corporation(FakeWeb web, FakeWorld w)
    {
        var corp = w.Corp;
        void Corp(string route, string scope, Func<FakeCall, FakeResponse> answer) =>
            web.Esi(route, FakeAuth.Corporation, scope, answer);

        const string Wallets = "esi-wallet.read_corporation_wallets.v1", Orders = "esi-markets.read_corporation_orders.v1";
        const string Membership = "esi-corporations.read_corporation_membership.v1", Projects = "esi-corporations.read_projects.v1";
        const string Mining = "esi-industry.read_corporation_mining.v1";

        Corp("corporations/{}/wallets", Wallets, _ => Json(corp.Wallets, 300));
        Corp("corporations/{}/divisions", "esi-corporations.read_divisions.v1", _ =>
            Json(new { hangar = corp.HangarDivisions, wallet = corp.WalletDivisions }, 3600));
        Corp("corporations/{}/wallets/{}/journal", Wallets, c =>
            FakeResponse.Paged(corp.Journal.GetValueOrDefault((int)c.Id(1)) ?? [], JournalPage, c.Page, 3600));
        Corp("corporations/{}/wallets/{}/transactions", Wallets, c =>
        {
            var from = c.Query.TryGetValue("from_id", out var f) ? long.Parse(f, System.Globalization.CultureInfo.InvariantCulture) : long.MaxValue;
            return Json((corp.Transactions.GetValueOrDefault((int)c.Id(1)) ?? [])
                .Where(t => t.TransactionId < from).OrderByDescending(t => t.TransactionId).ToList(), 3600);
        });
        Corp("corporations/{}/industry/jobs", "esi-industry.read_corporation_jobs.v1", c => FakeResponse.Paged(corp.Jobs, 1_000, c.Page, 300));
        Corp("corporations/{}/orders", Orders, c => FakeResponse.Paged(corp.Orders, 1_000, c.Page, 1200));
        Corp("corporations/{}/orders/history", Orders, c => FakeResponse.Paged(corp.OrderHistory, 1_000, c.Page, 3600));
        Corp("corporations/{}/assets", "esi-assets.read_corporation_assets.v1", c => FakeResponse.Paged(corp.Assets, 1_000, c.Page, 3600));
        web.EsiPost("corporations/{}/assets/names", FakeAuth.Corporation, "esi-assets.read_corporation_assets.v1", c => Names(corp.ItemNames, c.Body));
        Corp("corporations/{}/blueprints", "esi-corporations.read_blueprints.v1", c => FakeResponse.Paged(corp.Blueprints, 1_000, c.Page, 3600));
        Corp("corporations/{}/contracts", "esi-contracts.read_corporation_contracts.v1", c => FakeResponse.Paged(corp.Contracts, 1_000, c.Page, 300));
        Corp("corporations/{}/contracts/{}/items", "esi-contracts.read_corporation_contracts.v1", _ =>
            Json(new[] { new ContractItem(9_410_000_001L, FakeWorld.Part, 50, true, false) }, 3600));
        Corp("corporations/{}/contacts", "esi-corporations.read_contacts.v1", c => FakeResponse.Paged(corp.Contacts, 1_000, c.Page, 300));
        // Pilot Alpha's kill, which the corporation's list carries too.
        Corp("corporations/{}/killmails/recent", "esi-killmails.read_corporation_killmails.v1", c =>
            FakeResponse.Paged(new[] { w.Kill }, 1_000, c.Page, 300));
        Corp("corporations/{}/standings", "esi-corporations.read_standings.v1", c => FakeResponse.Paged(corp.Standings, 1_000, c.Page, 3600));
        Corp("corporations/{}/structures", "esi-corporations.read_structures.v1", c => FakeResponse.Paged(corp.Structures, 1_000, c.Page, 300));
        Corp("corporations/{}/starbases", "esi-corporations.read_starbases.v1", c => FakeResponse.Paged(Array.Empty<object>(), 1_000, c.Page, 3600));
        Corp("corporations/{}/facilities", "esi-corporations.read_facilities.v1", _ => Json(corp.Facilities, 3600));
        Corp("corporations/{}/members", Membership, _ => Json(corp.Members, 600));
        Corp("corporations/{}/membertracking", "esi-corporations.track_members.v1", _ => Json(corp.Tracking, 600));
        Corp("corporations/{}/roles", Membership, _ => Json(corp.MemberRoles, 3600));
        Corp("corporations/{}/titles", "esi-corporations.read_titles.v1", _ => Json(corp.Titles, 3600));
        Corp("corporations/{}/medals", "esi-corporations.read_medals.v1", c => FakeResponse.Paged(corp.Medals, 1_000, c.Page, 3600));

        // The new API.
        Corp("corporations/{}/structures/skyhooks", "esi-corporations.read_structures.v1", _ => Json(new { skyhooks = Array.Empty<object>() }, 3600));
        Corp("corporation/{}/mining/extractions", Mining, c => FakeResponse.Paged(Array.Empty<object>(), 1_000, c.Page, 3600));
        // The citadel is the one observer; its ledger is the corporation's.
        Corp("corporation/{}/mining/observers", Mining, c => FakeResponse.Paged(
            corp.MiningLedger.Count == 0 ? [] : new[] { new { observer_id = FakeWorld.Citadel, observer_type = "structure", last_updated = w.Now } },
            1_000, c.Page, 3600));
        Corp("corporation/{}/mining/observers/{}", Mining, c => FakeResponse.Paged(
            c.Id(1) == FakeWorld.Citadel
                ? corp.MiningLedger.Select(l => new
                {
                    character_id = l.CharacterId, type_id = l.TypeId, quantity = l.Quantity,
                    recorded_corporation_id = l.RecordedCorporationId, last_updated = l.LastUpdated,
                }).ToArray()
                : [],
            1_000, c.Page, 3600));

        // ⚠️ ESI caches the projects list for a YEAR; the app revalidates it with If-None-Match.
        Corp("corporations/{}/projects", Projects, _ => Json(new
        {
            cursor = new { },
            projects = corp.Projects.Select(p => new
            {
                id = p.Id, name = p.Name, state = p.State, last_modified = p.LastModified,
                progress = new { current = p.ProgressCurrent, desired = p.ProgressDesired },
                reward = new { initial = p.RewardInitial, remaining = p.RewardRemaining },
            }).ToList(),
        }, 365 * 86_400));
        Corp("corporations/{}/projects/{}", Projects, c => corp.Projects.FirstOrDefault(p => p.Id == c.Args[1]) is { } p
            ? Json(new
            {
                id = p.Id, name = p.Name, state = p.State, last_modified = p.LastModified,
                progress = new { current = p.ProgressCurrent, desired = p.ProgressDesired },
                reward = new { initial = p.RewardInitial, remaining = p.RewardRemaining },
                details = new { description = p.Description, career = "Industrialist", created = p.Created },
                contribution = new { reward_per_contribution = p.RewardPerContribution },
                creator = new { id = FakeWorld.AlphaId, name = "Pilot Alpha" },
                configuration = p.Configuration ?? new { manual = new { } },
            }, 3600)
            : FakeResponse.Error(404, "Project not found"));
        Corp("corporations/{}/projects/{}/contributors", Projects, _ => Json(new { cursor = new { }, contributors = corp.Contributors }, 3600));
    }
}
