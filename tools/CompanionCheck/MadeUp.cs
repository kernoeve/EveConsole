using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Pi;
using EveConsole.Services.Worklist;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>Enough of invented people's doings for each of the phone's screens to have something on it.</summary>
internal static class MadeUp
{
    public const long Second = 90_000_002, Third = 90_000_003;
    public const int  ShipMarket = 4, FrigateMarket = 61;
    public const int  Corp = 98_000_001, Station = 60_000_001, OtherStation = 60_000_002;
    public const string StationName = "Example VI - Moon 1 - Example Works", OtherName = "Sample II - Sample Trade Post";

    public static void Fill(AppDbContext db, DateTimeOffset now)
    {
        db.Corporations.Add(new Corporation { Id = Corp, Name = "Example Corporation", Ticker = "EXMPL", AuthCharacterId = World.Pilot, LastUpdated = now });
        db.Characters.Add(new Character { Id = Second, Name = "Second Example", CorporationId = Corp, RefreshToken = "example", LastUpdated = now });
        db.Characters.Add(new Character { Id = Third, Name = "Third Example With A Rather Long Name", CorporationId = Corp, RefreshToken = "example", LastUpdated = now });

        db.SdeGroups.Add(new SdeGroup { GroupId = 255, CategoryId = 16, Name = "Gunnery", Published = true });
        foreach (var (id, group, name) in new[] { (34, 18, "Tritanium"), (35, 18, "Pyerite"), (587, 25, "Rifter"), (691, 105, "Rifter Blueprint"), (3300, 255, "Gunnery"), (3301, 255, "Small Hybrid Turret"), (11399, 1034, "Morphite") })
            db.SdeTypes.Add(new SdeType { TypeId = id, GroupId = group, Name = name, Volume = 0.01, PortionSize = 1, Published = true, MarketGroupId = id switch { 691 => 2, 587 => FrigateMarket, _ => null }, Description = id == 587 ? "A small ship.<br><br>It is <b>made up</b>, as everything here is." : "" });
        foreach (var (id, within, name) in new[] { (2, (int?)null, "Blueprints"), (ShipMarket, null, "Ships"), (FrigateMarket, ShipMarket, "Frigates") })
            db.SdeMarketGroups.Add(new SdeMarketGroup { MarketGroupId = id, ParentGroupId = within, Name = name, HasTypes = id != ShipMarket });
        db.SdeStations.Add(new SdeStation { StationId = Station, Name = StationName, SolarSystemId = 30_000_001, RegionId = 10_000_001, Security = 0.9 });
        db.SdeStations.Add(new SdeStation { StationId = OtherStation, Name = OtherName, SolarSystemId = 30_000_002, RegionId = 10_000_001, Security = 0.5 });

        db.SdeRegions.Add(new SdeRegion { RegionId = 10_000_001, Name = "Example Region" });
        foreach (var (id, name, security) in new[] { (30_000_001, "Example", 0.9), (30_000_002, "Sample", 0.5) })
            db.SdeSolarSystems.Add(new SdeSolarSystem { SolarSystemId = id, Name = name, RegionId = 10_000_001, ConstellationId = 20_000_001, Security = security });

        // ── Alarms ──
        db.Alarms.Add(new Alarm { Id = 1, Name = "Tea is ready", ConditionType = "timer", ConditionJson = "{\"at\":\"18:00\"}", FireCount = 3, LastFiredAt = now.AddHours(-5), CreatedBy = "user" });
        db.Alarms.Add(new Alarm { Id = 2, Name = "Structure under attack", ConditionType = "sql", ConditionJson = "{}", Enabled = false, CreatedBy = "user" });
        db.AlarmEvents.Add(new AlarmEvent { AlarmId = 1, FiredAt = now.AddHours(-5), Summary = "It is 18:00", MatchCount = 1 });

        // ── Skills: one trains, one stands still, one has nothing ──
        for (var i = 0; i < 4; i++)
            db.EsiSkillQueue.Add(new StoredSkillQueueEntry
            {
                CharacterId = World.Pilot, QueuePosition = i, SkillId = i % 2 == 0 ? 3300 : 3301, FinishedLevel = 2 + i / 2,
                StartDate = now.AddHours(i * 30 - 10), FinishDate = now.AddHours(i * 30 + 20), LevelEndSp = 1000,
            });
        db.EsiSkillQueue.Add(new StoredSkillQueueEntry { CharacterId = Second, QueuePosition = 0, SkillId = 3300, FinishedLevel = 5 });

        // ── Jobs ──
        void Job(int id, int activity, int? makes, double begun, double ends, string status, DateTimeOffset? done = null) =>
            db.EsiIndustryJobs.Add(new IndustryJob
            {
                JobId = id, OwnerId = World.Pilot, OwnerType = "character", InstallerId = World.Pilot, FacilityId = Station, StationId = Station, ActivityId = activity, BlueprintId = id,
                BlueprintTypeId = 691, ProductTypeId = makes, Runs = 10, Cost = 1_234_567, Status = status, StartDate = now.AddHours(begun), EndDate = now.AddHours(ends), CompletedDate = done, Duration = 3600,
            });
        Job(1, 1, 587, -30, 12, "active");
        Job(2, 1, 587, -30, -1, "active");
        Job(3, 5, null, -2, 60, "active");
        Job(4, 1, 587, -200, -100, "delivered", now.AddHours(-90));

        // ── Orders ──
        void Order(long id, bool buy, int type, decimal price, int left, int total, double days, bool past = false) =>
            db.EsiMarketOrders.Add(new MarketOrder
            {
                OrderId = id, OwnerId = World.Pilot, OwnerType = "character", TypeId = type, LocationId = Station, VolumeRemain = left, VolumeTotal = total, Price = price, IsBuyOrder = buy, Duration = 90,
                Issued = now.AddDays(days - 90), Range = "station", RegionId = 10_000_001, IsHistory = past, State = past ? "expired" : null,
            });
        Order(1, false, 587, 512_000, 12, 40, 60);
        Order(2, true, 34, 4.05m, 900_000, 1_000_000, 80);
        Order(3, true, 35, 9.1m, 1_000, 500_000, 70);
        Order(4, false, 34, 5.2m, 100, 1_000, -2, past: true);

        Money(db, now);
        Corporations(db, now);
        Colonies(db, now);
        Trade(db, now);
        Belongings(db, now);
        Post(db, now);
        Rooms(db, now);
        MadeUpPlans.Fill(db, now);
        MadeUpPlaces.Fill(db, now);
    }

    /// <summary>Contracts, what buyers ordered, and the shop they ordered it in.</summary>
    private static void Trade(AppDbContext db, DateTimeOffset now)
    {
        db.UniverseNames.Add(new UniverseName { EntityId = 99_000_001, Name = "Example Alliance", Category = "alliance", PulledAt = now });
        void Contract(int id, string type, string status, long from, long to, decimal price, double daysAgo, double daysLeft, string title = "", params (int Type, long Many, bool Given)[] items)
        {
            db.EsiContracts.Add(new ContractRecord
            {
                ContractId = id, OwnerId = World.Pilot, OwnerType = "character", IssuerId = from, IssuerCorporationId = from == 90_000_009 ? 98_000_009 : Corp, AssigneeId = to, AcceptorId = status == "finished" ? to : null, Type = type, Status = status,
                Title = title, Availability = "personal", DateIssued = now.AddDays(-daysAgo), DateExpired = now.AddDays(daysLeft), DateAccepted = status == "finished" ? now.AddDays(-daysAgo + 1) : null, DateCompleted = status == "finished" ? now.AddDays(-daysAgo + 1) : null,
                Price = type == "courier" ? 0 : price, Reward = type == "courier" ? price : 0, Collateral = type == "courier" ? 2_000_000_000m : 0, Volume = 27_500, StartLocationId = Station, EndLocationId = type == "courier" ? OtherStation : Station, ItemsPulled = true,
            });
            var record = 1;
            foreach (var (item, many, given) in items) db.EsiContractItems.Add(new ContractItem { ContractId = id, RecordId = record++, TypeId = item, Quantity = many, IsIncluded = given });
        }
        Contract(501, "item_exchange", "outstanding", World.Pilot, 90_000_009, 5_400_000m, 1, 13, "", (587, 10, true), (34, 100_000, true));
        Contract(502, "courier", "outstanding", World.Pilot, 98_000_009, 45_000_000m, 2, 0.2);
        Contract(503, "item_exchange", "finished", World.Pilot, 90_000_009, 520_000m, 20, -6, "One small ship, as ordered", (587, 1, true));
        Contract(504, "item_exchange", "outstanding", 90_000_009, 99_000_001, 1_000_000m, 3, 4, "", (34, 1_000, false), (587, 1, true));

        db.Stores.Add(new Store { Id = 1, Name = "Example Ships", CharacterId = World.Pilot, CharacterName = "Example Pilot", Enabled = true, ListenFrom = now.AddDays(-90) });
        db.StoreMails.Add(new StoreMail { StoreId = 1, Direction = "in", MailId = 9001, PartyId = 90_000_009, PartyName = "Other Pilot", Subject = "order", Body = "10 x Rifter please", Command = "order", Outcome = "accepted", OrderRef = "EX-1", At = now.AddDays(-3) });
        db.StoreMails.Add(new StoreMail { StoreId = 1, Direction = "in", MailId = 9002, PartyId = 90_000_009, PartyName = "Other Pilot", Subject = "ordr", Body = "1 x Riftr", Command = "", Outcome = "rejected", Detail = "Nothing for sale is called Riftr.", At = now.AddHours(-3) });
        db.StoreWebEvents.Add(new StoreWebEvent { StoreId = 1, Seq = 1, Kind = "visit", BuyerId = 90_000_009, BuyerName = "Other Pilot", ReceivedAt = now.AddHours(-5), Outcome = "noted" });
        void Order(int id, int type, int units, string status, double price, double daysAgo, Action<TrackedOrder>? with = null)
        {
            var order = new TrackedOrder { Id = id, TypeId = type, Units = units, Buyer = "Other Pilot", BuyerId = 90_000_009, BuyerType = "character", PurchasePrice = price, Status = status, CreatedAt = now.AddDays(-daysAgo), StoreId = 1, OrderRef = $"EX-{id}" };
            with?.Invoke(order);
            db.TrackedOrders.Add(order);
        }
        Order(1, 587, 10, "pending", 5_400_000, 3, o => { o.StockOnHand = 4; o.UnitsInBuild = 3; o.IsPriority = true; o.EstimatedDate = now.AddDays(4).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture); });
        Order(2, 34, 500_000, "pending", 2_450_000, 1, o => { o.LinkedContractId = 501; o.LinkedContracts = "501:500000"; o.UnitsContracted = 500_000; });
        Order(3, 587, 1, "completed", 520_000, 20, o => { o.LinkedContractId = 503; o.LinkedContracts = "503:1"; o.UnitsDelivered = 1; o.CompletedOn = now.AddDays(-19).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture); });
        Order(4, 587, 2, "canceled", 1_040_000, 30);
        db.BuildCosts.Add(new BuildCost { TypeId = 587, TypeName = "Rifter", TotalCost = 400_000m, BuildSeconds = 3_600, UpdatedAt = now.UtcDateTime });

        // ── The item browser: what it is made from, its market, and a quickbar with a folder ──
        db.SdeGroups.Add(new SdeGroup { GroupId = 25, CategoryId = 6, Name = "Frigate", Published = true });
        db.SdeBlueprintProducts.Add(new SdeBlueprintProduct { TypeId = 691, Activity = "manufacturing", ProductTypeId = 587, Quantity = 1, Probability = 1 });
        foreach (var (material, many) in new[] { (34, 32_000), (35, 6_000) })
        {
            db.SdeBlueprintMaterials.Add(new SdeBlueprintMaterial { TypeId = 691, Activity = "manufacturing", MaterialTypeId = material, Quantity = many });
            db.SdeTypeMaterials.Add(new SdeTypeMaterial { TypeId = 587, MaterialTypeId = material, Quantity = many });
        }
        db.ReprocessingItemValues.Add(new ReprocessingItemValue { TypeId = 587, Value = 210_000 });
        db.MarketPricingConfigs.Add(new MarketPricingConfig { Id = 90, Method = MarketMethod.PlayerStructure, LocationName = "Example market", LocationId = Station });
        foreach (var (id, buys, price, at) in new[] { (1L, false, 560_000d, Station), (2L, false, 549_000d, OtherStation), (3L, true, 480_000d, Station), (4L, true, 450_000d, 1_045_000_000_001L) })
            db.MarketRawOrders.Add(new MarketRawOrder { ConfigId = 90, OrderId = id, TypeId = 587, IsBuyOrder = buys, Price = price, VolumeRemain = 12, VolumeTotal = 20, LocationId = at, SystemId = 30_000_001, Range = "region", Issued = now.AddDays(-1), Duration = 90, FetchedAt = now });
        db.AppPreferences.Add(new AppPreference { Key = ItemQuickbar.PreferenceKey, Value = ItemQuickbar.Serialize([
            // As the app keeps it: an item is its number and nothing else.
            new QuickbarEntry { TypeId = 34 }, new QuickbarEntry { Id = "a", Name = "Ships", Children = [new QuickbarEntry { TypeId = 587 }] }]) });
    }

    private static void Belongings(AppDbContext db, DateTimeOffset now)
    {
        long item = 7_000_000;
        void Asset(long owner, int type, int many, long at, int system) => db.EsiAssets.Add(new CharacterAsset
        {
            ItemId = item++, OwnerId = owner, OwnerType = owner == Corp ? "corporation" : "character", TypeId = type, LocationId = at, LocationType = "station", LocationFlag = "Hangar", Quantity = many,
            RootLocationId = at, RootLocationType = "station", SolarSystemId = system, RegionId = 10_000_001,
        });
        Asset(World.Pilot, 587, 4, Station, 30_000_001);
        Asset(World.Pilot, 34, 2_500_000, Station, 30_000_001);
        Asset(Second, 34, 40_000, OtherStation, 30_000_002);
        Asset(Second, 11399, 12, OtherStation, 30_000_002);
        db.AssetSnapshots.Add(new AssetSnapshot { OwnerId = World.Pilot, OwnerType = "character", Kind = "assets", AsOf = now.AddMinutes(-40), PolledAt = now });

        db.InvLevelCollections.Add(new InvLevelCollection { Id = 1, Name = "Doctrine" });
        db.InvLevelGroups.Add(new InvLevelGroup { Id = 1, Name = "Small ships", CollectionId = 1, Multiplier = 2 });
        db.InvLevelGroups.Add(new InvLevelGroup { Id = 2, Name = "Minerals for a month", Scope = "Station", LocationId = Station, LocationName = StationName });
        db.InvLevelItems.Add(new InvLevelItem { GroupId = 1, TypeId = 587, TargetQuantity = 40 });
        db.InvLevelItems.Add(new InvLevelItem { GroupId = 1, TypeId = 11399, TargetQuantity = 6 });
        db.InvLevelItems.Add(new InvLevelItem { GroupId = 2, TypeId = 34, TargetQuantity = 1_000_000 });

        db.SdeTypes.Add(new SdeType { TypeId = 85230, GroupId = 4810, Name = "Mercenary Den", Volume = 1, PortionSize = 1 });
        foreach (var (id, planet, state, anarchy) in new[] { (1_050_000_000_001L, 40_000_001, "Running", 4), (1_050_000_000_002L, 40_000_002, "Paused", 1) })
            db.EsiMercenaryDens.Add(new CharMercenaryDen
            {
                DenId = id, CharacterId = World.Pilot, PlanetId = planet, TypeId = 85230, State = state, Infomorphs = 1_240 * anarchy, AnarchyLevel = anarchy, AnarchyAmount = 72, DevelopmentLevel = 2, DevelopmentAmount = 15,
                PulledAt = now.AddMinutes(-20), PrevInfomorphs = 1_000 * anarchy, PrevPulledAt = now.AddHours(-4),
            });
        db.EsiMercenaryOperations.Add(new CharMercenaryOperation { OperationId = "example", DenId = 1_050_000_000_001, CharacterId = World.Pilot, State = "Available", Expires = now.AddHours(20), SeenAt = now });
    }

    private static void Post(AppDbContext db, DateTimeOffset now)
    {
        void Mail(int id, long from, string name, string subject, string body, double hoursAgo, string labels, params (long To, bool Read)[] copies)
        {
            foreach (var (to, read) in copies) db.EsiMailHeaders.Add(new EveMailHeader { MailId = id, CharacterId = to, FromId = from, FromName = name, Subject = subject, Timestamp = now.AddHours(-hoursAgo), IsRead = read, Labels = labels, BodyFetched = true });
            db.EsiMailBodies.Add(new EveMailBody { MailId = id, Body = body });
        }
        Mail(1, 90_000_009, "Other Pilot", "Those ships", "<font size=\"12\">Hello,<br><br>are the <a href=\"showinfo:587\">Rifters</a> ready yet? I am at the station until this evening.<br><br>Other Pilot</font>", 2, "1", (World.Pilot, false));
        Mail(2, Second, "Second Example", "Fleet on Friday", "Everybody welcome. Bring something small and fast.", 30, "4", (World.Pilot, true), (Third, false));
        Mail(3, World.Pilot, "Example Pilot", "Re: Those ships", "Tomorrow.", 50, "2", (World.Pilot, true));
        db.EsiMailRecipients.Add(new EveMailRecipientEntry { MailId = 1, RecipientId = World.Pilot, RecipientType = "character", RecipientName = "Example Pilot" });
        db.EsiMailRecipients.Add(new EveMailRecipientEntry { MailId = 2, RecipientId = Corp, RecipientType = "corporation", RecipientName = "Example Corporation" });
    }

    /// <summary>A Jabber room and an IRC channel, on servers nobody connects to, and somebody written to.</summary>
    private static void Rooms(AppDbContext db, DateTimeOffset now)
    {
        const string room = "hall@rooms.example.invalid", friend = "friend@example.invalid";
        db.JabberAccounts.Add(new JabberAccount { Id = 1, Name = "Example Jabber", Address = "pilot@example.invalid" });
        db.JabberRooms.Add(new JabberRoom { Id = 1, AccountId = 1, RoomJid = room, Name = "Great hall" });
        db.IrcServers.Add(new IrcServer { Id = 1, Name = "Example IRC", Host = "irc.example.invalid", Nickname = "pilot" });
        db.IrcChannels.Add(new IrcChannel { Id = 1, ServerId = 1, Name = "#Trade" });
        string At(double minutes) => Services.Irc.IrcService.Stamp(now.AddMinutes(-minutes));
        void Jabber(string where, bool isRoom, string who, string text, double ago, bool mine = false, bool read = false, bool named = false, int gone = 0) => db.JabberMessages.Add(new JabberStoredMessage
        {
            AccountId = 1, Conversation = where, IsRoom = isRoom, Sender = who, Body = text, SentAt = At(ago), IsOutgoing = mine, IsRead = read, IsMention = named, IsAlert = named, DedupeKey = $"{where}-{ago}", Deleted = gone,
        });
        Jabber(room, true, "Somebody", "good evening", 90, read: true);
        Jabber(room, true, "Somebody", "pilot, are you about?", 80, named: true);
        Jabber(room, true, "Another", "a slip of the tongue", 70, gone: JabberDeleted.BySender);
        Jabber(friend, false, "friend", "have you a minute?", 30);
        db.IrcMessages.Add(new IrcStoredMessage { ServerId = 1, Conversation = "#trade", IsChannel = true, Sender = "seller", Body = "ten Rifters, five million", SentAt = At(20), DedupeKey = "a" });
        db.IrcMessages.Add(new IrcStoredMessage { ServerId = 1, Conversation = "#trade", IsChannel = true, Sender = "seller", Body = "waves", Kind = IrcMessageKind.Action, SentAt = At(19), DedupeKey = "b", IsRead = true });
    }

    private static void Money(AppDbContext db, DateTimeOffset now)
    {
        // Three months of what everybody has, the middle of it a good one.
        for (var day = 90; day >= 0; day--)
            foreach (var (id, type, share) in new[] { (World.Pilot, "character", 1.0), (Second, "character", 0.4), (Third, "character", 0.1), ((long)Corp, "corporation", 3.0) })
            {
                var grown = share * (1 + (90 - day) / 90.0 + (day is > 30 and < 50 ? 0.3 : 0));
                db.NetWorthSnapshots.Add(new NetWorthSnapshot
                {
                    OwnerId = id, OwnerType = type, Date = now.AddDays(-day).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ComputedAt = now.AddDays(-day),
                    AssetValue = 60e9 * grown, IndustryJobValue = 5e9 * share, WalletBalance = 12e9 * grown, SellOrderValue = 8e9 * share, BuyOrderEscrow = 1e9 * share, ContractCollateral = 0, ContractValue = 2e9 * share,
                    Total = 60e9 * grown + 5e9 * share + 12e9 * grown + 8e9 * share + 1e9 * share + 2e9 * share,
                });
            }

        // Sales: ships and minerals, above and below what they cost.
        foreach (var (type, build, market) in new[] { (587, 400_000.0, 520_000.0), (34, 4.6, 4.9), (11399, 9_000.0, 9_400.0) })
            for (var day = 95; day >= 0; day--)
                db.TypePriceSnapshots.Add(new TypePriceSnapshot { TypeId = type, Date = now.AddDays(-day).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), MarketValue = market, BuildCost = build, ComputedAt = now.AddDays(-day) });
        // None in the last week, whose figures are checked by number.
        for (var i = 0; i < 40; i++)
        {
            var (type, many, price) = (i % 3) switch { 0 => (587, 1 + i % 5, 495_000m + i * 1_000), 1 => (34, 100_000 + i * 5_000, 4.4m), _ => (11399, 40, 11_000m) };
            db.EsiWalletTransactions.Add(new WalletTransaction
            {
                TransactionId = 5_000 + i, OwnerId = i % 4 == 0 ? Second : World.Pilot, OwnerType = "character", Date = now.AddDays(-i * 2.2 - 8.1), ClientId = i % 2 == 0 ? 90_000_009 : 98_000_009, LocationId = Station,
                Quantity = many, TypeId = type, UnitPrice = price, IsPersonal = true,
            });
        }

        db.EsiWalletBalances.Add(new CharacterWalletBalance { OwnerId = World.Pilot, OwnerType = "character", Balance = 1_234_567_890.12m, UpdatedAt = now });
        db.EsiWalletBalances.Add(new CharacterWalletBalance { OwnerId = Second, OwnerType = "character", Balance = 45_600_000m, UpdatedAt = now });
        for (var i = 1; i <= 7; i++) db.EsiWalletBalances.Add(new CharacterWalletBalance { OwnerId = Corp, OwnerType = "corporation", Division = i, Balance = i == 1 ? 25_000_000_000m : i * 1_000_000m, UpdatedAt = now });
        db.EsiCorpDivisions.Add(new CorpDivision { CorporationId = Corp, Division = 2, DivisionType = "wallet", Name = "Moon goo" });

        long entry = 1000;
        void Entry(long owner, double daysAgo, string type, decimal amount, long first, long second, string text) => db.EsiWalletJournal.Add(new WalletJournalEntry
        {
            EsiId = entry++, OwnerId = owner, OwnerType = owner == Corp ? "corporation" : "character", Division = owner == Corp ? 1 : null, Date = now.AddDays(-daysAgo), RefType = type, Amount = amount, Balance = 25_000_000_000m,
            FirstPartyId = first, SecondPartyId = second, Description = text,
        });
        Entry(World.Pilot, 1, "bounty_prizes", 38_000_000m, 1_000_125, World.Pilot, "Example Pilot got bounty prizes for killing pirates in Example");
        Entry(World.Pilot, 2, "market_transaction", 210_000_000m, Second, World.Pilot, "Market: Second Example bought stuff from Example Pilot");
        Entry(World.Pilot, 2, "brokers_fee", -2_100_000m, World.Pilot, 1_000_002, "Market order commission to broker authorized by: Example Pilot");
        Entry(World.Pilot, 3, "planetary_import_tax", -450_000m, World.Pilot, 1_000_002, "Planetary Import Tax: Example Pilot imported to Example VI");
        for (var month = 0; month < 5; month++)
        {
            Entry(Corp, month * 30 + 0.3, "bounty_prizes", 120_000_000m + month * 15_000_000m, 1_000_125, World.Pilot, "Example Pilot got bounty prizes for killing pirates in Example");
            Entry(Corp, month * 30 + 0.4, "ess_escrow_transfer", 60_000_000m, 1_000_125, Second, "ESS payout");
            Entry(Corp, month * 30 + 0.5, "industry_job_tax", 9_500_000m, Second, Corp, "Industry facility tax by Second Example");
            Entry(Corp, month * 30 + 0.6, "office_rental_fee", -40_000_000m - month * 30_000_000m, Corp, 1_000_002, "Office rental bill");
        }
    }

    private static void Corporations(AppDbContext db, DateTimeOffset now)
    {
        const int Fortress = 35833, Refinery = 35835;
        foreach (var (id, group, name) in new[] { (Fortress, 1657, "Fortizar"), (Refinery, 1406, "Athanor"), (4051, 1136, "Nitrogen Fuel Block"), (670, 29, "Capsule") })
            db.SdeTypes.Add(new SdeType { TypeId = id, GroupId = group, Name = name, Volume = 5, PortionSize = 1 });
        void Structure(long id, int type, string name, string state, DateTimeOffset? fuel, DateTimeOffset? ends = null) => db.EsiCorpStructures.Add(new CorpStructure
        {
            CorporationId = Corp, StructureId = id, Name = name, TypeId = type, SystemId = 30_000_001, State = state, FuelExpires = fuel, StateTimerEnd = ends,
        });
        Structure(1_040_000_000_001, Fortress, "Example - Home", "shield_vulnerable", now.AddDays(41));
        Structure(1_040_000_000_002, Refinery, "Example - Moon 3", "armor_reinforce", now.AddDays(2).AddHours(3), now.AddHours(31));
        Structure(1_040_000_000_003, Refinery, "Sample - A Refinery Whose Name Goes On And On", "shield_vulnerable", null);
        foreach (var (id, name, state) in new[] { (1_040_000_000_001, "Manufacturing (Standard)", "online"), (1_040_000_000_001, "Clone Bay", "offline"), (1_040_000_000_002, "Moon Drilling", "online") })
            db.EsiCorpStructureServices.Add(new CorpStructureService { CorporationId = Corp, StructureId = id, Name = name, State = state });

        // ⚠️ Every one of them by name: a number nobody here knows is asked for in the game, where somebody may have it.
        db.UniverseNames.Add(new UniverseName { EntityId = Corp, Name = "Example Corporation", Category = "corporation", PulledAt = now });
        foreach (var (id, name) in new[] { (World.Pilot, "Example Pilot"), (Second, "Second Example"), (Third, "Third Example With A Rather Long Name") })
            db.UniverseNames.Add(new UniverseName { EntityId = id, Name = name, Category = "character", PulledAt = now });
        db.UniverseNames.Add(new UniverseName { EntityId = 98_000_009, Name = "Other Corporation", Category = "corporation", PulledAt = now });
        db.UniverseNames.Add(new UniverseName { EntityId = 90_000_009, Name = "Other Pilot", Category = "character", PulledAt = now });
        void Kill(int id, double hoursAgo, long victim, long victimCorp, long killer, long killerCorp, int ship)
        {
            db.EsiKillMailRefs.Add(new KillMailRef { OwnerId = Corp, OwnerType = "corporation", KillMailId = id, KillMailHash = $"example{id}" });
            db.KillMailDetails.Add(new KillMailDetail { KillMailId = id, KillMailHash = $"example{id}", KillMailTime = now.AddHours(-hoursAgo), SolarSystemId = 30_000_001, VictimCharId = victim, VictimCorpId = victimCorp, VictimShipTypeId = ship, VictimDamageTaken = 4_000 });
            db.KillMailItems.Add(new KillMailItem { KillMailId = id, Flag = 5, ItemTypeId = 34, QuantityDropped = 1_000 });
            db.KillMailItems.Add(new KillMailItem { KillMailId = id, Flag = 27, ItemTypeId = 11399, QuantityDestroyed = 1 });
            db.KillMailAttackers.Add(new KillMailAttacker { KillMailId = id, CharacterId = killer, CorporationId = killerCorp, DamageDone = 4_000, FinalBlow = true, ShipTypeId = 587 });
        }
        Kill(1, 5, 90_000_009, 98_000_009, World.Pilot, Corp, 587);
        Kill(2, 9, Second, Corp, 90_000_009, 98_000_009, 670);

        db.EsiCorpProjects.Add(new CorpProject
        {
            CorporationId = Corp, ProjectId = "example-1", Name = "Tritanium for the doctrine", State = "Active", ProgressCurrent = 350_000, ProgressDesired = 1_000_000, RewardInitial = 400_000_000, RewardRemaining = 260_000_000,
            Description = "Anything helps. Deliver to the Example office.", Career = "Industrialist", CreatorName = "Example Pilot", Created = now.AddDays(-6), LastModified = now.AddHours(-3), UpdatedAt = now,
        });

        void Notice(long id, string type, double hoursAgo, bool read, string text, long to = World.Pilot, long sender = 1_000_125, string senderType = "corporation") => db.EsiNotifications.Add(new CharacterNotification
        {
            NotificationId = id, CharacterId = to, Type = type, SenderId = sender, SenderType = senderType, Timestamp = now.AddHours(-hoursAgo), IsRead = read, Text = text,
        });
        Notice(1, "StructureUnderAttack", 1, false, "armorPercentage: 100.0\ncharID: 90000009\ncorpName: Other Corporation\nhullPercentage: 100.0\nshieldPercentage: 62.5\nsolarsystemID: 30000001\nstructureID: 1040000000002\nstructureTypeID: 35835\n");
        Notice(1, "StructureUnderAttack", 1, false, "armorPercentage: 100.0\ncharID: 90000009\ncorpName: Other Corporation\nhullPercentage: 100.0\nshieldPercentage: 62.5\nsolarsystemID: 30000001\nstructureID: 1040000000002\nstructureTypeID: 35835\n", to: Second);
        Notice(2, "CharAppAcceptMsg", 30, true, "applicationText: Hello\ncharID: 90000003\ncorpID: 98000001\n", sender: Third, senderType: "character");
        Notice(3, "InsurancePayoutMsg", 60, true, "amount: 1500000\nitemID: 5\n");
    }

    private static void Colonies(AppDbContext db, DateTimeOffset now)
    {
        const int Center = 2524, Unit = 2848, Silo = 2541, Pad = 2544, Metals = 2267, Reactive = 2398, Basic = 2473;
        foreach (var (id, group, name, volume, holds) in new[]
        {
            (Center, PiGroups.CommandCenter, "Barren Command Center", 1.0, 500.0), (Unit, PiGroups.ExtractorControlUnit, "Barren Extractor Control Unit", 1, 0), (Silo, PiGroups.Storage, "Barren Storage Facility", 1, 12_000),
            (Pad, PiGroups.Launchpad, "Barren Launchpad", 1, 10_000), (Basic, PiGroups.Processor, "Barren Basic Industry Facility", 1, 0), (Metals, PiGroups.RawSolid, "Base Metals", 0.005, 0), (Reactive, PiGroups.TierOne, "Reactive Metals", 0.19, 0),
            (2016, 7, "Planet (Barren)", 1, 0),
        }) db.SdeTypes.Add(new SdeType { TypeId = id, GroupId = group, Name = name, Volume = volume, Capacity = holds, Published = true, PortionSize = 1 });
        db.SdePlanetSchematics.Add(new SdePlanetSchematic { SchematicId = 1, Name = "Reactive Metals", CycleTime = 1800 });
        db.SdePlanetSchematicTypes.Add(new SdePlanetSchematicType { SchematicId = 1, TypeId = Metals, IsInput = true, Quantity = 3000 });
        db.SdePlanetSchematicTypes.Add(new SdePlanetSchematicType { SchematicId = 1, TypeId = Reactive, Quantity = 20 });

        void Colony(long who, int planet, int number, double stops, long waiting)
        {
            db.SdeCelestials.Add(new SdeCelestial { ItemId = planet, SolarSystemId = 30_000_001, TypeId = 2016, Name = $"Example {number}" });
            db.EsiPlanetaryColonies.Add(new PlanetaryColony { CharacterId = who, PlanetId = planet, PlanetType = "barren", SolarSystemId = 30_000_001, LastUpdate = now.AddDays(-2), NumPins = 4, UpgradeLevel = 4 });
            db.EsiPlanetaryLayouts.Add(new PlanetaryLayout { CharacterId = who, PlanetId = planet, LastUpdate = now.AddDays(-2), FetchedAt = now });
            db.EsiPlanetaryPins.Add(new PlanetaryPin { CharacterId = who, PlanetId = planet, PinId = 1, TypeId = Center });
            db.EsiPlanetaryPins.Add(new PlanetaryPin
            {
                CharacterId = who, PlanetId = planet, PinId = 2, TypeId = Unit, InstallTime = now.AddDays(-2), ExpiryTime = now.AddDays(stops), ExtractorProductTypeId = Metals, ExtractorCycleTime = 3600, ExtractorQtyPerCycle = 9_000, ExtractorHeadCount = 8,
            });
            db.EsiPlanetaryPins.Add(new PlanetaryPin { CharacterId = who, PlanetId = planet, PinId = 3, TypeId = Basic, SchematicId = 1 });
            db.EsiPlanetaryPins.Add(new PlanetaryPin { CharacterId = who, PlanetId = planet, PinId = 4, TypeId = Pad });
            db.EsiPlanetaryPinContents.Add(new PlanetaryPinContent { CharacterId = who, PlanetId = planet, PinId = 4, TypeId = Reactive, Amount = waiting });
            foreach (var (id, from, to, type, many) in new[] { (1, 2, 4, Metals, 9_000), (2, 4, 3, Metals, 3_000), (3, 3, 4, Reactive, 20) })
                db.EsiPlanetaryRoutes.Add(new PlanetaryRoute { CharacterId = who, PlanetId = planet, RouteId = id, SourcePinId = from, DestinationPinId = to, ContentTypeId = type, Quantity = many });
        }
        Colony(World.Pilot, 40_000_001, 1, 3.5, 8_000);
        Colony(World.Pilot, 40_000_002, 2, -0.5, 30_000);
        Colony(Second, 40_000_003, 3, 0.3, 1_000);
    }
}

/// <summary>A task of each sort the Worklist has a shape for.</summary>
internal sealed class MadeUpTasks : IWorklistGenerator
{
    public string Id => "made-up";
    public string DisplayName => "Made up";

    public Task<List<WorklistItem>> GenerateAsync(CancellationToken ct = default) => Task.FromResult<List<WorklistItem>>(
    [
        new()
        {
            Key = "made-up:buy", Source = Id, Kind = WorklistKind.Buy, Title = "Buy 1,000,000 Tritanium", Detail = "Two jobs need it. None is on order.", CharacterId = World.Pilot, CharacterName = "Example Pilot",
            LocationId = MadeUp.Station, LocationName = MadeUp.StationName, TypeId = 34, TypeName = "Tritanium", Quantity = 1_000_000, Value = 4_050_000, Priority = 50,
        },
        new()
        {
            Key = "made-up:trip", Source = Id, Kind = WorklistKind.Haul, Title = "Haul 2 items", CharacterId = World.Pilot, CharacterName = "Example Pilot", LocationId = MadeUp.Station, LocationName = MadeUp.StationName,
            DestinationId = MadeUp.OtherStation, DestinationName = MadeUp.OtherName, Lane = HaulLane.LongDistance, HaulJumps = 7, Volume = 12_500, Value = 80_000_000, Priority = 40, HaulMethod = HaulMethod.Fly,
            Lines = [new(34, "Tritanium", 250_000) { Volume = 2_500, Value = 1_000_000 }, new(587, "Rifter", 4) { Volume = 10_000, Value = 79_000_000 }],
            WaitingJobs = [new("job", "Build Rifter", 587, "Rifter", true, [], Units: 10)],
        },
        new()
        {
            Key = "made-up:loop", Source = Id, Kind = WorklistKind.Haul, Title = "Loop", CharacterId = MadeUp.Second, CharacterName = "Second Example", LocationId = MadeUp.Station, LocationName = MadeUp.StationName, Lane = HaulLane.InSystem, Priority = 30, Volume = 100,
            Stops =
            [
                new(MadeUp.Station, MadeUp.StationName, false, [], [new(35, "Pyerite", 500, 5, MadeUp.OtherStation, MadeUp.OtherName)]),
                new(MadeUp.OtherStation, MadeUp.OtherName, false, [new(35, "Pyerite", 500, 5, MadeUp.Station, MadeUp.StationName)], []),
            ],
        },
        new()
        {
            Key = "made-up:job", Source = Id, Kind = WorklistKind.Job, Title = "Build 10 Rifter", Detail = "Waits for its materials.", Readiness = WorklistReadiness.Blocked, BlockedBy = "Short of Morphite",
            CharacterId = World.Pilot, CharacterName = "Example Pilot", LocationId = MadeUp.Station, LocationName = MadeUp.StationName, TypeId = 587, TypeName = "Rifter", Quantity = 10, Priority = 20,
        },
    ]);
}
