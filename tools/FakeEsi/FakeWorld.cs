using EveConsole.Auth;

namespace EveConsole.Tools.FakeEsi;

// ─────────────────────────────────────────────────────────────────────────────
//  The made-up universe the fake ESI serves: a two-system map, a corporation in an alliance, and
//  three pilots — Alpha with a bit of everything, Bravo with less and a narrower sign-in, and
//  Charlie whose sign-in the SSO has revoked. Every name is invented; every id sits in a range of
//  its own (9xx_xxx types, 30_900_xxx systems, 90_900_xxx characters) so nothing here is mistaken
//  for the real game.
//
//  The records below are ESI's wire shapes, written from ESI's own field names: each property
//  becomes its snake_case name (FakeResponse.Wire), so a record IS the JSON ESI sends. They are
//  deliberately not the app's models — a field the app's model names wrongly is then a failure
//  here, not a mistake copied into the fake.
// ─────────────────────────────────────────────────────────────────────────────

#pragma warning disable CA1819 // arrays in wire records are what ESI sends

public sealed record Skill(int SkillId, long SkillpointsInSkill, int TrainedSkillLevel, int ActiveSkillLevel);
public sealed record SkillsAnswer(IReadOnlyList<Skill> Skills, long TotalSp, int UnallocatedSp);
public sealed record QueuedSkill(int SkillId, int FinishedLevel, int QueuePosition, DateTime? StartDate, DateTime? FinishDate,
                                 int? TrainingStartSp, int? LevelStartSp, int? LevelEndSp);
public sealed record JournalEntry(long Id, DateTime Date, string RefType, string Description, double? Amount, double? Balance,
                                  long? FirstPartyId, long? SecondPartyId, string? Reason = null, long? ContextId = null,
                                  string? ContextIdType = null, double? Tax = null, long? TaxReceiverId = null);
public sealed record Transaction(long TransactionId, DateTime Date, long ClientId, long LocationId, int Quantity, int TypeId,
                                 double UnitPrice, bool IsBuy, bool IsPersonal, long JournalRefId);
public sealed record Job(int JobId, long InstallerId, long FacilityId, long StationId, int ActivityId, long BlueprintId,
                         int BlueprintTypeId, long BlueprintLocationId, long OutputLocationId, int Runs, double Cost,
                         int? ProductTypeId, string Status, int Duration, DateTime StartDate, DateTime EndDate,
                         DateTime? CompletedDate = null, long? CompletedCharacterId = null, int? SuccessfulRuns = null,
                         int? LicensedRuns = null, float? Probability = null);
public sealed record Order(long OrderId, int TypeId, long LocationId, int RegionId, int VolumeTotal, int VolumeRemain, double Price,
                           int Duration, DateTime Issued, string Range, bool? IsBuyOrder = null, int? MinVolume = null,
                           double? Escrow = null, bool? IsCorporation = null, string? State = null, int? WalletDivision = null,
                           long? IssuedBy = null);
public sealed record Asset(long ItemId, int TypeId, long LocationId, string LocationType, string LocationFlag, int Quantity,
                           bool IsSingleton, bool? IsBlueprintCopy = null);
public sealed record Blueprint(long ItemId, int TypeId, long LocationId, string LocationFlag, int Quantity, int TimeEfficiency,
                               int MaterialEfficiency, int Runs);
public sealed record Contract(int ContractId, long IssuerId, int IssuerCorporationId, long AssigneeId, long AcceptorId, string Type,
                              string Status, string Availability, bool ForCorporation, DateTime DateIssued, DateTime DateExpired,
                              int DaysToComplete, double Price, double Reward, double Collateral, double Buyout, double Volume,
                              long? StartLocationId = null, long? EndLocationId = null, string? Title = null,
                              DateTime? DateAccepted = null, DateTime? DateCompleted = null);
public sealed record ContractItem(long RecordId, int TypeId, int Quantity, bool IsIncluded, bool IsSingleton, int? RawQuantity = null);
public sealed record Location(long LocationId, string LocationType);
public sealed record JumpClone(int JumpCloneId, long LocationId, string LocationType, IReadOnlyList<int> Implants, string? Name = null);
public sealed record Clones(Location HomeLocation, IReadOnlyList<JumpClone> JumpClones, DateTime? LastCloneJumpDate, DateTime? LastStationChangeDate);
public sealed record Attributes(int Charisma, int Intelligence, int Memory, int Perception, int Willpower, int BonusRemaps,
                                DateTime? LastRemapDate, DateTime? AccruingRemapCooldownDate);
public sealed record Fatigue(DateTime? LastJumpDate, DateTime? JumpFatigueExpireDate, DateTime? LastUpdateDate);
public sealed record MiningDay(string Date, int SolarSystemId, int TypeId, long Quantity);
public sealed record Notification(long NotificationId, string Type, long SenderId, string SenderType, DateTime Timestamp, bool? IsRead, string? Text);
public sealed record Contact(long ContactId, string ContactType, float Standing, bool? IsWatched = null, bool? IsBlocked = null);
public sealed record KillmailRef(int KillmailId, string KillmailHash);
public sealed record Colony(int PlanetId, string PlanetType, int SolarSystemId, long OwnerId, DateTime LastUpdate, int NumPins, int UpgradeLevel);
public sealed record AgentResearch(int AgentId, int SkillTypeId, DateTime StartedAt, float PointsPerDay, float RemainderPoints);
public sealed record LoyaltyRow(int CorporationId, int LoyaltyPoints);
public sealed record MedalGraphic(int Part, int Layer, string Graphic, int? Color = null);
public sealed record Medal(int MedalId, int CorporationId, long IssuerId, DateTime Date, string Reason, string Status, string Title,
                          string Description, IReadOnlyList<MedalGraphic> Graphics);
public sealed record StandingRow(long FromId, string FromType, float Standing);
public sealed record Title(int TitleId, string Name);
public sealed record RoleSets(IReadOnlyList<string> Roles, IReadOnlyList<string> RolesAtHq, IReadOnlyList<string> RolesAtBase, IReadOnlyList<string> RolesAtOther);
public sealed record FittingItem(int TypeId, string Flag, int Quantity);
public sealed record Fitting(int FittingId, string Name, string Description, int ShipTypeId, IReadOnlyList<FittingItem> Items);
public sealed record MailRecipient(long RecipientId, string RecipientType);
public sealed record Mail(int MailId, long From, string Subject, DateTime Timestamp, bool IsRead, IReadOnlyList<int> Labels,
                          IReadOnlyList<MailRecipient> Recipients, string Body);
public sealed record SentMail(int MailId, long From, string Subject, string Body, IReadOnlyList<MailRecipient> Recipients);
public sealed record MailLabel(int LabelId, string Name, string Color, int UnreadCount);
public sealed record OnlineState(bool Online, DateTime? LastLogin, DateTime? LastLogout, int? Logins);
public sealed record CharacterLocation(int SolarSystemId, int? StationId = null, long? StructureId = null);
public sealed record Ship(long ShipItemId, string ShipName, int ShipTypeId);
public sealed record MercenaryDen(long Id, int PlanetId, int TypeId, string State, long SkyhookId, long Infomorphs, long Development,
                                  string DevelopmentLevel, long Anarchy, string AnarchyLevel);
public sealed record MercenaryOperation(string Id, long MercenaryDenId, int DungeonTypeId, string State, DateTime Expires);

/// <summary>A pilot: their sign-in and everything ESI says about them.</summary>
public sealed class FakePilot
{
    public required long Id { get; init; }
    public required string Name { get; init; }
    public required FakeAccount Account { get; init; }

    /// <summary>Scopes the app has on record for them before the first refresh (Character.GrantedScopes).</summary>
    public required IReadOnlyList<string> RecordedScopes { get; init; }

    public List<Skill> Skills { get; } = [];
    public List<QueuedSkill> SkillQueue { get; } = [];
    public double WalletBalance { get; init; }
    public List<JournalEntry> Journal { get; } = [];
    public List<Transaction> Transactions { get; } = [];
    public List<Job> Jobs { get; } = [];
    public List<Order> Orders { get; } = [];
    public List<Order> OrderHistory { get; } = [];
    public List<Asset> Assets { get; } = [];
    public List<Blueprint> Blueprints { get; } = [];
    public List<Contract> Contracts { get; } = [];
    public Dictionary<int, List<ContractItem>> ContractItems { get; } = [];
    public required Attributes Attributes { get; init; }
    public required Clones Clones { get; init; }
    public List<int> Implants { get; } = [];
    public required Fatigue Fatigue { get; init; }
    public List<MiningDay> Mining { get; } = [];
    public List<Notification> Notifications { get; } = [];
    public List<Contact> Contacts { get; } = [];
    public List<KillmailRef> Killmails { get; } = [];
    public List<Colony> Colonies { get; } = [];
    public List<AgentResearch> Research { get; } = [];
    public List<LoyaltyRow> Loyalty { get; } = [];
    public List<Medal> Medals { get; } = [];
    public List<StandingRow> Standings { get; } = [];
    public List<Title> Titles { get; } = [];
    public required RoleSets Roles { get; init; }
    public List<Fitting> Fittings { get; } = [];
    /// <summary>Names the pilot gave items (ships, containers), as assets/names answers them.</summary>
    public Dictionary<long, string> ItemNames { get; } = [];
    public List<Mail> Mail { get; } = [];
    public List<MailLabel> MailLabels { get; } = [];
    public required OnlineState Online { get; init; }
    public required CharacterLocation Location { get; init; }
    public required Ship Ship { get; init; }
    public List<MercenaryDen> Dens { get; } = [];
    public List<MercenaryOperation> Operations { get; } = [];

    /// <summary>All role names, whichever list they are in.</summary>
    public int RoleCount => Roles.Roles.Count + Roles.RolesAtHq.Count + Roles.RolesAtBase.Count + Roles.RolesAtOther.Count;
}

public sealed record CorpWallet(int Division, double Balance);
public sealed record DivisionName(int Division, string Name);
public sealed record CorpStructureService(string Name, string State);
public sealed record CorpStructure(long StructureId, int TypeId, int SystemId, int CorporationId, int ProfileId, string State,
                                   DateTime FuelExpires, int ReinforceHour, string Name, IReadOnlyList<CorpStructureService> Services);
public sealed record Facility(long FacilityId, int TypeId, int SystemId, int RegionId, float TaxRate);
public sealed record Tracking(long CharacterId, DateTime StartDate, DateTime LogonDate, DateTime LogoffDate, long LocationId,
                              int ShipTypeId, long? BaseId = null);
public sealed record MemberRoles(long CharacterId, IReadOnlyList<string> Roles, IReadOnlyList<string> RolesAtHq,
                                 IReadOnlyList<string> RolesAtBase, IReadOnlyList<string> RolesAtOther);
public sealed record CorpMedal(int MedalId, string Title, string Description, long CreatorId, DateTime Created);
public sealed record Project(string Id, string Name, string State, DateTime LastModified, long ProgressCurrent, long ProgressDesired,
                             double RewardInitial, double RewardRemaining, string Description, DateTime Created, double RewardPerContribution,
                             object? Configuration = null);
/// <summary>A day's ore at a mining observer (the citadel), as ESI's ledger gives it.</summary>
public sealed record MiningLedgerLine(long CharacterId, int TypeId, long Quantity, long RecordedCorporationId, DateTime LastUpdated);
public sealed record Contributor(long Id, string Name, long Contributed);

/// <summary>The corporation, through its own token (signed in by Pilot Alpha, its director).</summary>
public sealed class FakeCorporation
{
    public required int Id { get; init; }
    public required string Name { get; init; }
    public required string Ticker { get; init; }
    public required FakeAccount Account { get; init; }
    public List<CorpWallet> Wallets { get; } = [];
    public List<DivisionName> HangarDivisions { get; } = [];
    public List<DivisionName> WalletDivisions { get; } = [];
    public Dictionary<int, List<JournalEntry>> Journal { get; } = [];
    public Dictionary<int, List<Transaction>> Transactions { get; } = [];
    public List<Job> Jobs { get; } = [];
    public List<Order> Orders { get; } = [];
    public List<Order> OrderHistory { get; } = [];
    public List<Asset> Assets { get; } = [];
    /// <summary>Names the corporation gave items, as assets/names answers them.</summary>
    public Dictionary<long, string> ItemNames { get; } = [];
    public List<Blueprint> Blueprints { get; } = [];
    public List<Contract> Contracts { get; } = [];
    public List<Contact> Contacts { get; } = [];
    public List<StandingRow> Standings { get; } = [];
    public List<CorpStructure> Structures { get; } = [];
    public List<Facility> Facilities { get; } = [];
    public List<long> Members { get; } = [];
    public List<Tracking> Tracking { get; } = [];
    public List<MemberRoles> MemberRoles { get; } = [];
    public List<Title> Titles { get; } = [];
    public List<CorpMedal> Medals { get; } = [];
    public List<Project> Projects { get; } = [];
    public List<Contributor> Contributors { get; } = [];
    public List<MiningLedgerLine> MiningLedger { get; } = [];
}

public sealed class FakeWorld
{
    // ── The map ──────────────────────────────────────────────────────────────
    public const int Region = 10_900_001, Constellation = 20_900_001;
    public const int SysAlpha = 30_900_001, SysBravo = 30_900_002;
    public const long Hub = 60_900_001, Yard = 60_900_011;
    public const long Citadel = 1_090_000_000_001;
    public const int Planet = 40_900_001;

    public static readonly (int Id, string Name, double Security)[] Systems = [(SysAlpha, "Sys-Alpha", 0.9), (SysBravo, "Sys-Bravo", 0.5)];
    public static readonly (long Id, int System, string Name)[] Stations =
        [(Hub, SysAlpha, "Sys-Alpha I - Hub"), (Yard, SysBravo, "Sys-Bravo I - Yard")];
    public const string CitadelName = "Sys-Alpha - Made-Up Citadel";

    // ── Types ────────────────────────────────────────────────────────────────
    public const int MinA = 900_001, MinB = 900_002, Ore = 900_020, Hull = 900_030, Hauler = 900_040;
    public const int Part = 900_050, PartPrint = 900_051, CitadelType = 900_060, Container = 900_070, FuelBlock = 900_080;
    public const int ImplantA = 900_090, ImplantB = 900_091, SkillBase = 900_100;
    /// <summary>What a colony of a check's own looks like, by planet; any other is the usual extractor.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<int, object> Layouts { get; } = [];
    public const int CommandCenter = 900_200, Extractor = 900_201, Resource = 900_210;
    public const int DenType = 900_300, DungeonType = 900_310, Weapon = 900_400;

    public static readonly (int Id, int Group, int Category, string Name, double Volume)[] Types =
    [
        (MinA, 900_018, 4, "Mineral Alpha", 0.01), (MinB, 900_018, 4, "Mineral Bravo", 0.01),
        (Ore, 900_462, 25, "Test Ore", 0.1),
        (Hull, 900_025, 6, "Testhull", 2_500), (Hauler, 900_028, 6, "Testhauler", 20_000),
        (Part, 900_334, 17, "Test Component", 10), (PartPrint, 900_917, 9, "Test Component Blueprint", 0.01),
        (CitadelType, 900_1657, 65, "Test Citadel", 8_000), (Container, 900_340, 2, "Test Container", 100),
        (FuelBlock, 900_1136, 4, "Test Fuel Block", 5),
        (ImplantA, 900_300, 20, "Test Implant Alpha", 1), (ImplantB, 900_300, 20, "Test Implant Bravo", 1),
        (SkillBase, 900_255, 16, "Test Skill One", 0.01), (SkillBase + 1, 900_255, 16, "Test Skill Two", 0.01),
        (SkillBase + 2, 900_255, 16, "Test Skill Three", 0.01), (SkillBase + 3, 900_255, 16, "Test Skill Four", 0.01),
        (SkillBase + 4, 900_255, 16, "Test Skill Five", 0.01),
    ];

    // ── Who ──────────────────────────────────────────────────────────────────
    public const int CorpId = 98_900_001, AllianceId = 99_900_001, NpcCorp = 1_000_901, OtherCorp = 98_900_002;
    public const long AlphaId = 90_900_001, BravoId = 90_900_002, CharlieId = 90_900_003, ZuluId = 90_900_009;
    public const int AgentId = 3_009_001, Faction = 500_901;

    public static readonly (long Id, string Name, string Category)[] Names =
    [
        (AlphaId, "Pilot Alpha", "character"), (BravoId, "Pilot Bravo", "character"), (CharlieId, "Pilot Charlie", "character"),
        (ZuluId, "Trader Zulu", "character"), (CorpId, "Made-Up Industries", "corporation"),
        (OtherCorp, "Elsewhere Holdings", "corporation"), (NpcCorp, "Test Navy", "corporation"),
        (AllianceId, "Fictional Alliance", "alliance"), (AgentId, "Agent Tester", "character"),
        (Faction, "Test Faction", "faction"), (Region, "Reg-Alpha", "region"), (Constellation, "Con-Alpha", "constellation"),
        (SysAlpha, "Sys-Alpha", "solar_system"), (SysBravo, "Sys-Bravo", "solar_system"),
        (Hub, "Sys-Alpha I - Hub", "station"), (Yard, "Sys-Bravo I - Yard", "station"),
        .. Types.Select(t => ((long)t.Id, t.Name, "inventory_type")),
    ];

    /// <summary>A stale scope recorded for Alpha that no token of theirs carries: the first refresh drops it.</summary>
    public const string StaleScope = "esi-fake.stale_scope.v1";

    /// <summary>Scopes Bravo's sign-in left out: where they are, what they fly, and their medals.</summary>
    public static readonly string[] BravoMissing =
        ["esi-location.read_location.v1", "esi-location.read_ship_type.v1", "esi-characters.read_medals.v1"];

    /// <summary>The scope the corporation's sign-in left out: its medals answer 403.</summary>
    public const string CorpMissing = "esi-corporations.read_medals.v1";

    public DateTime Now { get; }
    public FakePilot Alpha { get; }

    /// <summary>Every mail sent through ESI (POST characters/{id}/mail), oldest first.</summary>
    public List<SentMail> SentMail { get; } = [];

    /// <summary>The longest body ESI takes; a check may lower it to see a refusal.</summary>
    public int MailBodyLimit { get; set; } = 10_000;

    /// <summary>How long ESI caches a mailbox's headers; a check that delivers mail and reads at once sets 0.</summary>
    public int MailCacheSeconds { get; set; } = 30;

    private int _nextMail = 9_900_000;

    /// <summary>
    /// A mail into the inboxes of the made-up pilots among <paramref name="to"/>, as ESI files it, and
    /// on the sent list. Returns its id. Also how a check puts a buyer's mail in a pilot's inbox.
    /// </summary>
    public int Deliver(long from, string subject, string body, IReadOnlyList<MailRecipient> to, DateTime? at = null)
    {
        int id;
        lock (SentMail)
        {
            id = ++_nextMail;
            SentMail.Add(new SentMail(id, from, subject, body, to));
        }
        foreach (var p in new[] { Alpha, Bravo }.Where(p => to.Any(r => r.RecipientId == p.Id)))
            lock (p.Mail) p.Mail.Add(new Mail(id, from, subject, at ?? DateTime.UtcNow, false, [1], to, body));
        return id;
    }
    public FakePilot Bravo { get; }
    public FakeAccount Charlie { get; }
    public FakeCorporation Corp { get; }

    /// <summary>The structure lookup's answer, and the killmail's full body.</summary>
    public KillmailRef Kill => Alpha.Killmails[0];

    public FakeWorld()
    {
        var now = DateTime.UtcNow;
        Now = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Utc);

        Alpha = Pilot(AlphaId, "Pilot Alpha", 1, size: 2, new FakeAccount
        {
            RefreshToken = "rt-alpha", RotatesTo = "rt-alpha-2", CharacterId = AlphaId, CharacterName = "Pilot Alpha",
            Scopes = EsiAuthService.CharacterScopes,
            // ⚠️ A minute, so the app has to refresh Alpha's token again within the run: it asks for
            // a new one thirty seconds before the old one lapses.
            ExpiresIn = 60,
        }, [.. EsiAuthService.CharacterScopes, StaleScope]);

        var bravoScopes = EsiAuthService.CharacterScopes.Except(BravoMissing).ToList();
        Bravo = Pilot(BravoId, "Pilot Bravo", 2, size: 0, new FakeAccount
        {
            RefreshToken = "rt-bravo", CharacterId = BravoId, CharacterName = "Pilot Bravo", Scopes = bravoScopes,
        }, bravoScopes);

        Charlie = new FakeAccount
        {
            RefreshToken = "rt-charlie", CharacterId = CharlieId, CharacterName = "Pilot Charlie",
            Scopes = EsiAuthService.CharacterScopes, Revoked = true,
        };

        Corp = Corporation();
    }

    private DateTime Ago(double hours) => Now.AddHours(-hours);

    private FakePilot Pilot(long id, string name, int k, int size, FakeAccount account, IReadOnlyList<string> recorded)
    {
        var station = k == 1 ? Hub : Yard;
        var system  = k == 1 ? SysAlpha : SysBravo;
        long Item(int i) => 1_050_000_000_000L + k * 10_000 + i;

        var p = new FakePilot
        {
            Id = id, Name = name, Account = account, RecordedScopes = recorded,
            WalletBalance = k == 1 ? 123_456_789.12 : 5_000.5,
            Attributes = new Attributes(20 + k, 27, 21, 17, 19, 1 + k, Ago(24 * 400), Ago(24 * 30)),
            Clones = new Clones(new Location(station, "station"),
                [.. Enumerable.Range(0, 1 + size / 2).Select(i =>
                    new JumpClone(9_000 + k * 10 + i, Yard, "station", i == 0 ? [ImplantA, ImplantB] : [], $"Clone {k}-{i}"))],
                Ago(48), Ago(24 * 10)),
            Fatigue = new Fatigue(Ago(3), Now.AddHours(1), Ago(3)),
            Roles = k == 1
                ? new RoleSets(["Director", "Accountant", "Factory_Manager"], ["Station_Manager"], [], [])
                : new RoleSets(["Accountant"], [], [], []),
            Online = new OnlineState(k == 1, Ago(2), Ago(26), 100 + k),
            Location = k == 1 ? new CharacterLocation(SysAlpha) : new CharacterLocation(SysBravo, StationId: (int)Yard),
            Ship = new Ship(Item(9_001), $"{name}'s ride", Hull),
        };

        for (var i = 0; i < 3 + size; i++)
            p.Skills.Add(new Skill(SkillBase + i, 256_000L * (i + 1), Math.Min(5, i + 1), Math.Min(5, i + 1)));
        for (var i = 0; i < 1 + size / 2; i++)
            p.SkillQueue.Add(new QueuedSkill(SkillBase + i, 5, i, Ago(1 - i), Now.AddDays(3 + i), 100_000, 90_510, 512_000));

        for (var i = 0; i < 1 + size * 2; i++)
            p.Journal.Add(new JournalEntry(9_100_000_000L + k * 1_000 + i, Ago(i + 1), i % 2 == 0 ? "player_donation" : "market_transaction",
                $"Journal line {i} for {name}", 1_000.0 * (i + 1), p.WalletBalance - i * 1_000, ZuluId, id,
                Reason: i == 0 ? "for the fuel" : null, ContextId: i % 2 == 1 ? 9_200_000_000L + k * 1_000 + i : null,
                ContextIdType: i % 2 == 1 ? "market_transaction_id" : null));
        for (var i = 0; i < 1 + size; i++)
            p.Transactions.Add(new Transaction(9_200_000_000L + k * 1_000 + i, Ago(i + 1), ZuluId, station, 10 * (i + 1),
                i % 2 == 0 ? MinA : MinB, 5.5 + i, i % 2 == 0, true, 9_100_000_000L + k * 1_000 + i));

        for (var i = 0; i < 1 + size / 2; i++)
            p.Jobs.Add(new Job(910_000 + k * 100 + i, id, station, station, 1, Item(500 + i), PartPrint, station, station, 10 + i,
                12_345.0, Part, i == 0 ? "active" : "delivered", 3_600, Ago(2), i == 0 ? Now.AddHours(1) : Ago(1),
                CompletedDate: i == 0 ? null : Ago(0.5), CompletedCharacterId: i == 0 ? null : id, SuccessfulRuns: i == 0 ? null : 11,
                LicensedRuns: 100, Probability: 1));

        for (var i = 0; i < 1 + size / 2; i++)
            p.Orders.Add(new Order(9_300_000_000L + k * 1_000 + i, i == 0 ? Part : MinA, station, Region, 100, 60 - i, 1_250.0 + i,
                90, Ago(5), i == 0 ? "region" : "station", IsBuyOrder: i == 1 ? true : null, MinVolume: 1,
                Escrow: i == 1 ? 50_000 : null, IsCorporation: false));
        for (var i = 0; i < 1 + size; i++)
            p.OrderHistory.Add(new Order(9_300_100_000L + k * 1_000 + i, MinB, station, Region, 50, 0, 7.0 + i, 30, Ago(24 * (i + 2)),
                "station", IsBuyOrder: null, MinVolume: 1, IsCorporation: false, State: i == 0 ? "expired" : "cancelled"));

        // A container in the station with minerals in it, a hauler, something in the corporation's
        // citadel, an original and a copy of a print, and parts. The ship they are flying is not
        // here: in space, ESI leaves the active hull out, and the app adds it from /ship/.
        var box = Item(1);
        p.Assets.Add(new Asset(box, Container, station, "station", "Hangar", 1, true));
        p.Assets.Add(new Asset(Item(2), MinA, box, "item", "Unlocked", 1_000 * k, false));
        p.Assets.Add(new Asset(Item(3), Hauler, station, "station", "Hangar", 1, true));
        p.Assets.Add(new Asset(Item(4), MinB, Citadel, "item", "Hangar", 500, false));
        p.Assets.Add(new Asset(Item(5), PartPrint, station, "station", "Hangar", 1, true, IsBlueprintCopy: null));
        p.Assets.Add(new Asset(Item(6), PartPrint, station, "station", "Hangar", 1, true, IsBlueprintCopy: true));
        for (var i = 0; i < size; i++)
            p.Assets.Add(new Asset(Item(10 + i), Part, station, "station", "Hangar", 5 + i, false));

        p.Blueprints.Add(new Blueprint(Item(5), PartPrint, station, "Hangar", -1, 20, 10, -1));
        p.Blueprints.Add(new Blueprint(Item(6), PartPrint, station, "Hangar", -2, 10, 8, 25));

        for (var i = 0; i < 1 + size / 2; i++)
        {
            var cid = 910_000_000 + k * 100 + i;
            p.Contracts.Add(new Contract(cid, id, CorpId, ZuluId, i == 0 ? 0 : ZuluId, "item_exchange", i == 0 ? "outstanding" : "finished",
                "personal", false, Ago(24), Now.AddDays(13), 0, 1_000_000 + i, 0, 0, 0, 10 * (i + 1),
                StartLocationId: station, EndLocationId: station, Title: $"Parts for Zulu {i}",
                DateAccepted: i == 0 ? null : Ago(2), DateCompleted: i == 0 ? null : Ago(2)));
            p.ContractItems[cid] = [new ContractItem(9_400_000_000L + cid * 10L, Part, 2 + i, true, false)];
        }

        p.Implants.AddRange(k == 1 ? [ImplantA, ImplantB] : [ImplantA]);
        for (var i = 0; i < 1 + size / 2; i++)
            p.Mining.Add(new MiningDay(Now.AddDays(-i).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), system, Ore, 10_000 + i));
        for (var i = 0; i < 1 + size; i++)
            p.Notifications.Add(new Notification(9_500_000_000L + k * 1_000 + i, i == 0 ? "CorpAllBulletinMsg" : "StructureFuelAlert",
                CorpId, "corporation", Ago(i + 1), i != 0, $"text: line {i}"));
        p.Contacts.Add(new Contact(ZuluId, "character", 10, IsWatched: true));
        if (size > 0) p.Contacts.Add(new Contact(OtherCorp, "corporation", -10, IsBlocked: false));
        if (size > 0) p.Killmails.Add(new KillmailRef(990_000_001, "f4c3d1a7e0b9a8c7d6e5f4a3b2c1d0e9f8a7b6c5"));
        if (size > 0)
            p.Colonies.Add(new Colony(Planet, "barren", SysAlpha, id, Ago(2), 2, 1));
        if (size > 0) p.Research.Add(new AgentResearch(AgentId, SkillBase + 4, Ago(24 * 20), 55.5f, 12.25f));
        p.Loyalty.Add(new LoyaltyRow(NpcCorp, 10_000 * k));
        p.Medals.Add(new Medal(9_600 + k, CorpId, AlphaId, Ago(24 * 7), "For testing", "public", "Test Medal", "A medal for tests",
            [new MedalGraphic(1, 1, "caldari.1_1", 16777215)]));
        p.Standings.Add(new StandingRow(NpcCorp, "npc_corp", 2.5f));
        if (size > 0) p.Standings.Add(new StandingRow(Faction, "faction", 1.25f));
        p.Titles.Add(new Title(1, k == 1 ? "Chief Tester" : "Tester"));
        p.Fittings.Add(new Fitting(9_700 + k, $"{name} fit", "made up", Hull,
            [new FittingItem(Part, "HiSlot0", 1), new FittingItem(MinA, "Cargo", 100)]));

        var mailCount = 1 + size / 2;
        for (var i = 0; i < mailCount; i++)
            p.Mail.Add(new Mail(9_800_000 + k * 100 + i, ZuluId, $"Subject {i} for {name}", Ago(i + 1), i != 0, [1],
                [new MailRecipient(id, "character")], $"<font size=\"12\">Body {i} for {name}</font>"));
        p.MailLabels.Add(new MailLabel(1, "Inbox", "#ffffff", 1));
        p.MailLabels.Add(new MailLabel(2, "Sent", "#ffffff", 0));

        if (size > 0)
        {
            p.Dens.Add(new MercenaryDen(1_060_000_000_001L, Planet, DenType, "Active", 1_060_000_000_101L, 120, 40, "Level2", 10, "Level0"));
            p.Operations.Add(new MercenaryOperation("mto-fake-0001", 1_060_000_000_001L, DungeonType, "Available", Now.AddDays(1)));
        }
        return p;
    }

    /// <summary>A deliver-item project's configuration: one item, to one structure.</summary>
    private static object Deliver(int typeId, long structureId) => new
    {
        deliver_item = new { items = new[] { new { type_id = typeId } }, docking_locations = new[] { new { structure_id = structureId } } },
    };

    /// <summary>
    /// The master wallet's income and spending beyond the reward payouts: ratting tax on each
    /// pilot's bounties (the pilot the second party), a donation and the mining and industry tax
    /// paid by a pilot (the first party), a sale, a purchase, a contract, a withdrawal between the
    /// pilots and a project's payout; and a month back, Pilot Alpha's ratting then.
    /// </summary>
    private IEnumerable<JournalEntry> CorpIncome()
    {
        var id = 9_111_000_000L;
        JournalEntry Line(double hoursAgo, string refType, double amount, long? first, long? second) =>
            new(id++, Ago(hoursAgo), refType, $"Corp {refType}", amount, 9_876_543_210.5, first, second);
        return
        [
            Line(4, "bounty_prizes", 40_000, 1_000_125, AlphaId),
            Line(5, "bounty_prizes", 20_000, 1_000_125, BravoId),
            Line(6, "player_donation", 100_000, AlphaId, CorpId),
            Line(7, "mining_tax", 7_000, AlphaId, CorpId),
            Line(8, "industry_job_tax", 2_500, BravoId, CorpId),
            Line(9, "market_transaction", 30_000, ZuluId, CorpId),
            Line(10, "market_transaction", -15_000, CorpId, ZuluId),
            Line(11, "contract_price", 25_000, ZuluId, CorpId),
            Line(12, "corporation_account_withdrawal", -50_000, AlphaId, BravoId),
            Line(13, "project_payouts", -3_000, CorpId, BravoId),
            Line(24 * 35, "bounty_prizes", 60_000, 1_000_125, AlphaId),
        ];
    }

    private FakeCorporation Corporation()
    {
        var corpScopes = EsiAuthService.CorporationScopes.Where(s => s != CorpMissing).ToList();
        var c = new FakeCorporation
        {
            Id = CorpId, Name = "Made-Up Industries", Ticker = "MADE",
            Account = new FakeAccount
            {
                RefreshToken = "rt-corp", CharacterId = AlphaId, CharacterName = "Pilot Alpha", IsCorporation = true,
                Scopes = corpScopes,
            },
        };
        long Item(int i) => 1_051_000_000_000L + i;

        for (var d = 1; d <= 7; d++)
        {
            c.Wallets.Add(new CorpWallet(d, d == 1 ? 9_876_543_210.5 : 1_000.0 * d));
            c.HangarDivisions.Add(new DivisionName(d, $"Hangar {d}"));
            c.WalletDivisions.Add(new DivisionName(d, d == 1 ? "Master Wallet" : $"Wallet {d}"));
            c.Journal[d] = d == 1
                ? [.. Enumerable.Range(0, 3).Select(i => new JournalEntry(9_110_000_000L + i, Ago(i + 1), "corporate_reward_payout",
                        $"Corp line {i}", 5_000.0 * (i + 1), 9_876_543_210.5 - i, NpcCorp, CorpId)), .. CorpIncome()]
                : [];
            c.Transactions[d] = d == 1
                ? [.. Enumerable.Range(0, 2).Select(i => new Transaction(9_210_000_000L + i, Ago(i + 1), ZuluId, Hub, 100, Part,
                        1_500.0, false, false, 9_110_000_000L + i))]
                : [];
        }

        c.Jobs.Add(new Job(920_001, AlphaId, Citadel, Citadel, 1, Item(50), PartPrint, Citadel, Citadel, 20, 50_000, Part,
            "active", 7_200, Ago(1), Now.AddHours(1), LicensedRuns: 200, Probability: 1));
        c.Orders.Add(new Order(9_310_000_000L, Part, Hub, Region, 500, 400, 1_400, 90, Ago(3), "region", MinVolume: 1,
            WalletDivision: 1, IssuedBy: AlphaId));
        c.OrderHistory.Add(new Order(9_310_100_000L, Part, Hub, Region, 100, 0, 1_300, 90, Ago(240), "region", MinVolume: 1,
            WalletDivision: 1, IssuedBy: AlphaId, State: "expired"));

        c.Assets.Add(new Asset(Item(1), Part, Hub, "station", "CorpSAG1", 250, false));
        c.Assets.Add(new Asset(Item(2), Hauler, Hub, "station", "CorpSAG2", 1, true));
        c.Assets.Add(new Asset(Item(3), FuelBlock, Citadel, "item", "StructureFuel", 4_000, false));
        c.Assets.Add(new Asset(Item(50), PartPrint, Citadel, "item", "CorpSAG1", 1, true));
        c.Blueprints.Add(new Blueprint(Item(50), PartPrint, Citadel, "CorpSAG1", -1, 20, 10, -1));
        c.Contracts.Add(new Contract(920_000_001, AlphaId, CorpId, CorpId, 0, "courier", "outstanding", "corporation", true,
            Ago(5), Now.AddDays(7), 3, 0, 5_000_000, 100_000_000, 0, 30_000, StartLocationId: Hub, EndLocationId: Yard,
            Title: "Haul to the yard"));
        c.Contacts.Add(new Contact(OtherCorp, "corporation", 5));
        c.Standings.Add(new StandingRow(NpcCorp, "npc_corp", 4.5f));
        c.Structures.Add(new CorpStructure(Citadel, CitadelType, SysAlpha, CorpId, 1, "shield_vulnerable", Now.AddDays(20), 19,
            CitadelName, [new CorpStructureService("Manufacturing (Standard)", "online"), new CorpStructureService("Clone Bay", "offline")]));
        c.Facilities.Add(new Facility(Citadel, CitadelType, SysAlpha, Region, 0.05f));
        c.Members.AddRange([AlphaId, BravoId]);
        c.Tracking.Add(new Tracking(AlphaId, Ago(24 * 365), Ago(2), Ago(26), SysAlpha, Hull, Hub));
        c.Tracking.Add(new Tracking(BravoId, Ago(24 * 100), Ago(30), Ago(29), Yard, Hauler));
        c.MemberRoles.Add(new MemberRoles(AlphaId, ["Director"], [], [], []));
        c.MemberRoles.Add(new MemberRoles(BravoId, ["Accountant"], ["Trader"], [], []));
        c.Titles.Add(new Title(1, "Chief Tester"));
        c.Medals.Add(new CorpMedal(9_601, "Test Medal", "A medal for tests", AlphaId, Ago(24 * 30)));
        c.Projects.Add(new Project("0b5c7e1e-7a43-4cb5-9d0e-1f2a3b4c5d6e", "Stock the citadel", "Active", Ago(3), 40, 100,
            1_000_000, 600_000, "Bring parts to the citadel", Ago(24 * 5), 10_000, Deliver(Part, Citadel)));
        c.Projects.Add(new Project("5d1f9a2b-3c4e-4f60-8a7b-9c0d1e2f3a4b", "Fuel the citadel", "Active", Ago(2), 1_000, 4_000,
            2_000_000, 1_500_000, "Bring fuel blocks to the citadel", Ago(24 * 2), 500, Deliver(FuelBlock, Citadel)));
        c.Projects.Add(new Project("7e2a4c6d-8f01-4b23-9c45-6d7e8f9a0b1c", "Clear Sys-Bravo", "Active", Ago(5), 30, 120,
            3_000_000, 2_250_000, "Clear the rats out of Sys-Bravo", Ago(24 * 3), 25_000,
            new { destroy_npc = new { locations = new[] { new { solar_system_id = SysBravo } } } }));
        c.Projects.Add(new Project("9a8b7c6d-5e4f-4a3b-8c2d-1e0f9a8b7c6d", "Stocked last month", "Completed", Ago(24 * 20), 100, 100,
            500_000, 0, "Parts for the citadel, done", Ago(24 * 30), 5_000, Deliver(Part, Citadel)));
        // Pilot Alpha's ore at the citadel today, Pilot Bravo's yesterday.
        c.MiningLedger.Add(new MiningLedgerLine(AlphaId, Ore, 12_000, CorpId, Ago(1)));
        c.MiningLedger.Add(new MiningLedgerLine(BravoId, Ore, 3_000, CorpId, Ago(26)));
        c.Contributors.Add(new Contributor(AlphaId, "Pilot Alpha", 30));
        c.Contributors.Add(new Contributor(BravoId, "Pilot Bravo", 10));
        return c;
    }
}
