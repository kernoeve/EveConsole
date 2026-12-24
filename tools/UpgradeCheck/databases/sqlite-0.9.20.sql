-- A database made by EVE Console 0.9.20: its tables, its indexes and the rows it starts with.
CREATE TABLE "AcquisitionCosts" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_AcquisitionCosts" PRIMARY KEY,
    "UnitCost" REAL NOT NULL,
    "Units" INTEGER NOT NULL,
    "TotalCost" REAL NOT NULL,
    "Purchases" INTEGER NOT NULL,
    "Days" INTEGER NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "AgentInteractions" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AgentInteractions" PRIMARY KEY AUTOINCREMENT,
    "ConversationId" TEXT NOT NULL,
    "StartedAt" TEXT NOT NULL,
    "DurationMs" INTEGER NOT NULL,
    "Provider" TEXT NOT NULL,
    "Model" TEXT NOT NULL,
    "RoundTrips" INTEGER NOT NULL,
    "ToolCallCount" INTEGER NOT NULL,
    "QueryCount" INTEGER NOT NULL,
    "ToolsUsed" TEXT NOT NULL,
    "StopReason" TEXT NOT NULL,
    "Error" TEXT NOT NULL,
    "UserChars" INTEGER NOT NULL,
    "ResponseChars" INTEGER NOT NULL
);
CREATE TABLE "AgentToolCalls" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AgentToolCalls" PRIMARY KEY AUTOINCREMENT,
    "InteractionId" INTEGER NOT NULL,
    "Sequence" INTEGER NOT NULL,
    "OccurredAt" TEXT NOT NULL,
    "ToolName" TEXT NOT NULL,
    "DurationMs" INTEGER NOT NULL,
    "InputJson" TEXT NOT NULL,
    "ResultChars" INTEGER NOT NULL,
    "RowCount" INTEGER NOT NULL,
    "Error" TEXT NOT NULL
);
CREATE TABLE "AlarmActions" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AlarmActions" PRIMARY KEY AUTOINCREMENT,
    "AlarmId" INTEGER NOT NULL,
    "Kind" INTEGER NOT NULL,
    "ConfigJson" TEXT NOT NULL,
    "Ordinal" INTEGER NOT NULL
);
CREATE TABLE "AlarmAlerts" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AlarmAlerts" PRIMARY KEY AUTOINCREMENT,
    "AlarmId" INTEGER NOT NULL,
    "AlarmEventId" INTEGER NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "Title" TEXT NOT NULL,
    "Body" TEXT NULL,
    "Dismissed" INTEGER NOT NULL,
    "DismissedAt" TEXT NULL
);
CREATE TABLE "AlarmEvents" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AlarmEvents" PRIMARY KEY AUTOINCREMENT,
    "AlarmId" INTEGER NOT NULL,
    "FiredAt" TEXT NOT NULL,
    "Summary" TEXT NOT NULL,
    "DetailJson" TEXT NULL,
    "MatchCount" INTEGER NOT NULL
);
CREATE TABLE "AlarmSeenKeys" (
    "AlarmId" INTEGER NOT NULL,
    "MatchKey" TEXT NOT NULL,
    "FirstSeenAt" TEXT NOT NULL,
    CONSTRAINT "PK_AlarmSeenKeys" PRIMARY KEY ("AlarmId", "MatchKey")
);
CREATE TABLE "AlarmSnoozes" (
    "AlarmId" INTEGER NOT NULL,
    "ScopeKey" TEXT NOT NULL,
    "Episode" TEXT NOT NULL,
    "Until" TEXT NOT NULL,
    CONSTRAINT "PK_AlarmSnoozes" PRIMARY KEY ("AlarmId", "ScopeKey")
);
CREATE TABLE "Alarms" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Alarms" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Enabled" INTEGER NOT NULL,
    "ConditionType" TEXT NOT NULL,
    "ConditionJson" TEXT NOT NULL,
    "Repeat" INTEGER NOT NULL,
    "PollSeconds" INTEGER NOT NULL,
    "CooldownSeconds" INTEGER NOT NULL,
    "ActiveFrom" TEXT NULL,
    "ActiveThru" TEXT NULL,
    "Primed" INTEGER NOT NULL,
    "CreatedBy" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "LastCheckedAt" TEXT NULL,
    "LastFiredAt" TEXT NULL,
    "FireCount" INTEGER NOT NULL,
    "LastError" TEXT NULL
);
CREATE TABLE "AlertSettings" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AlertSettings" PRIMARY KEY,
    "SkillQueueEmpty" INTEGER NOT NULL,
    "SkillQueuePaused" INTEGER NOT NULL,
    "SkillQueueEmptyInDays" INTEGER NOT NULL,
    "SkillQueueEmptyDays" INTEGER NOT NULL,
    "AssetSafety" INTEGER NOT NULL,
    "InactiveStandingProjects" INTEGER NOT NULL,
    "StandingBuyOrdersAttention" INTEGER NOT NULL,
    "UnriggedIndustryJobs" INTEGER NOT NULL,
    "IndustryJobsReady" INTEGER NOT NULL,
    "OutstandingContracts" INTEGER NOT NULL,
    "ExpiringContracts" INTEGER NOT NULL,
    "PiExtractors" INTEGER NOT NULL,
    "PiStorage" INTEGER NOT NULL,
    "PiInputs" INTEGER NOT NULL,
    "PiFreeSlots" INTEGER NOT NULL,
    "PiStaleData" INTEGER NOT NULL,
    "UnreadMail" INTEGER NOT NULL,
    "StructureFuel" INTEGER NOT NULL,
    "StructureFuelDays" INTEGER NOT NULL,
    "StructureAttacked" INTEGER NOT NULL,
    "StructureFitMissing" INTEGER NOT NULL,
    "StructureFitWrong" INTEGER NOT NULL,
    "StructureAmmoLow" INTEGER NOT NULL,
    "StructureAmmoPct" INTEGER NOT NULL,
    "StructureFightersLow" INTEGER NOT NULL,
    "StructureFightersPct" INTEGER NOT NULL,
    "DenAnarchy" INTEGER NOT NULL,
    "DenAnarchyLevel" INTEGER NOT NULL,
    "DenAttacked" INTEGER NOT NULL,
    "DenNewMto" INTEGER NOT NULL
);
CREATE TABLE "ApiTimerSettings" (
    "Key" TEXT NOT NULL CONSTRAINT "PK_ApiTimerSettings" PRIMARY KEY,
    "IntervalSeconds" INTEGER NOT NULL
);
CREATE TABLE "AppErrorLog" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_AppErrorLog" PRIMARY KEY AUTOINCREMENT,
    "OccurredAt" TEXT NOT NULL,
    "Source" TEXT NOT NULL,
    "Context" TEXT NOT NULL,
    "Message" TEXT NOT NULL,
    "InnerMessage" TEXT NULL,
    "HostName" TEXT NOT NULL,
    "Headless" INTEGER NOT NULL,
    "Severity" INTEGER NOT NULL
);
CREATE TABLE "AppPreferences" (
    "Key" TEXT NOT NULL CONSTRAINT "PK_AppPreferences" PRIMARY KEY,
    "Value" TEXT NOT NULL
);
CREATE TABLE "AssetSnapshots" (
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "Kind" TEXT NOT NULL,
    "AsOf" TEXT NOT NULL,
    "PolledAt" TEXT NOT NULL,
    "AppliedKey" TEXT NOT NULL,
    CONSTRAINT "PK_AssetSnapshots" PRIMARY KEY ("OwnerId", "OwnerType", "Kind")
);
CREATE TABLE "BackgroundWorkerStatus" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_BackgroundWorkerStatus" PRIMARY KEY,
    "Version" TEXT NOT NULL,
    "HostName" TEXT NOT NULL,
    "ProcessId" INTEGER NOT NULL,
    "Headless" INTEGER NOT NULL,
    "LeaseTakenUtc" TEXT NOT NULL,
    "HeartbeatUtc" TEXT NOT NULL
);
CREATE TABLE "BuildCosts" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_BuildCosts" PRIMARY KEY,
    "TypeName" TEXT NOT NULL,
    "TotalCost" TEXT NOT NULL,
    "MaterialCost" TEXT NOT NULL,
    "JobCost" TEXT NOT NULL,
    "BuildSeconds" REAL NOT NULL,
    "Bought" INTEGER NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "CharacterAffiliations" (
    "CharacterId" INTEGER NOT NULL CONSTRAINT "PK_CharacterAffiliations" PRIMARY KEY,
    "CorporationId" INTEGER NOT NULL,
    "AllianceId" INTEGER NOT NULL,
    "PulledAt" TEXT NOT NULL
);
CREATE TABLE "CharacterRoutes" (
    "CharacterId" INTEGER NOT NULL CONSTRAINT "PK_CharacterRoutes" PRIMARY KEY,
    "DestinationSystemId" INTEGER NOT NULL,
    "SystemIds" TEXT NOT NULL,
    "AtIndex" INTEGER NOT NULL,
    "SetAt" TEXT NOT NULL,
    "ClearedAt" TEXT NULL
);
CREATE TABLE "CharacterStatuses" (
    "CharacterId" INTEGER NOT NULL CONSTRAINT "PK_CharacterStatuses" PRIMARY KEY,
    "Online" INTEGER NOT NULL,
    "LastLogin" TEXT NULL,
    "LastLogout" TEXT NULL,
    "LoginCount" INTEGER NULL,
    "SolarSystemId" INTEGER NULL,
    "StationId" INTEGER NULL,
    "StructureId" INTEGER NULL,
    "ShipTypeId" INTEGER NULL,
    "ShipItemId" INTEGER NULL,
    "ShipName" TEXT NULL,
    "OnlineCheckedAt" TEXT NULL,
    "LocationCheckedAt" TEXT NULL,
    "ShipCheckedAt" TEXT NULL,
    "UndockedAt" TEXT NULL,
    "UndockedFromId" INTEGER NULL,
    "UndockedSystemId" INTEGER NULL,
    "UndockedShipTypeId" INTEGER NULL,
    "UndockedShipItemId" INTEGER NULL,
    "UndockedShipName" TEXT NULL,
    "SystemChangedAt" TEXT NULL,
    "PreviousSystemId" INTEGER NULL
);
CREATE TABLE "Characters" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Characters" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "CorporationId" INTEGER NOT NULL,
    "AllianceId" INTEGER NULL,
    "SecurityStatus" REAL NOT NULL,
    "TotalSp" INTEGER NOT NULL,
    "UnallocatedSp" INTEGER NOT NULL,
    "RefreshToken" TEXT NOT NULL,
    "GrantedScopes" TEXT NOT NULL,
    "AccessTokenExpiresAt" TEXT NULL,
    "LastUpdated" TEXT NOT NULL,
    "TokenError" TEXT NOT NULL
);
CREATE TABLE "ChatAvatarOwners" (
    "Service" TEXT NOT NULL,
    "ServerId" INTEGER NOT NULL,
    "Person" TEXT NOT NULL,
    "Hash" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    CONSTRAINT "PK_ChatAvatarOwners" PRIMARY KEY ("Service", "ServerId", "Person")
);
CREATE TABLE "ChatAvatars" (
    "Hash" TEXT NOT NULL CONSTRAINT "PK_ChatAvatars" PRIMARY KEY,
    "Bytes" BLOB NOT NULL,
    "Width" INTEGER NOT NULL,
    "Height" INTEGER NOT NULL
);
CREATE TABLE "ChatLogFiles" (
    "Path" TEXT NOT NULL CONSTRAINT "PK_ChatLogFiles" PRIMARY KEY,
    "ChannelName" TEXT NOT NULL,
    "ChannelId" TEXT NULL,
    "ListenerCharacterId" INTEGER NULL,
    "ListenerName" TEXT NULL,
    "LastOffset" INTEGER NOT NULL,
    "LastLineNumber" INTEGER NOT NULL,
    "LastFileLength" INTEGER NOT NULL,
    "FirstSeenAt" TEXT NOT NULL,
    "LastParsedAt" TEXT NOT NULL
);
CREATE TABLE "ChatMessages" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ChatMessages" PRIMARY KEY AUTOINCREMENT,
    "OccurredAt" TEXT NOT NULL,
    "ChannelName" TEXT NOT NULL,
    "ChannelId" TEXT NULL,
    "ListenerCharacterId" INTEGER NULL,
    "ListenerName" TEXT NULL,
    "SenderName" TEXT NOT NULL,
    "Message" TEXT NOT NULL,
    "IsSystemMessage" INTEGER NOT NULL,
    "SystemName" TEXT NULL,
    "SourceFile" TEXT NOT NULL,
    "LineNumber" INTEGER NOT NULL
);
CREATE TABLE "ClientLayoutCharacters" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ClientLayoutCharacters" PRIMARY KEY AUTOINCREMENT,
    "MonitorId" INTEGER NOT NULL,
    "AreaId" TEXT NOT NULL,
    "CharacterName" TEXT NOT NULL
);
CREATE TABLE "ClientLayoutDevices" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ClientLayoutDevices" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "PlacementOn" INTEGER NOT NULL,
    "Applied" TEXT NOT NULL,
    "SeenCharacters" TEXT NOT NULL
);
CREATE TABLE "ClientLayoutMonitors" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ClientLayoutMonitors" PRIMARY KEY AUTOINCREMENT,
    "DeviceId" TEXT NOT NULL,
    "ProfileId" INTEGER NOT NULL,
    "HardwareKey" TEXT NOT NULL,
    "LayoutId" INTEGER NULL,
    "FullMonitor" INTEGER NOT NULL,
    "PanelStart" TEXT NOT NULL
);
CREATE TABLE "ClientLayoutProfiles" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ClientLayoutProfiles" PRIMARY KEY AUTOINCREMENT,
    "DeviceId" TEXT NOT NULL,
    "Name" TEXT NOT NULL
);
CREATE TABLE "ClientLayouts" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ClientLayouts" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Definition" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "Connectors" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Connectors" PRIMARY KEY AUTOINCREMENT,
    "Url" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "Key" TEXT NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "CharacterName" TEXT NOT NULL,
    "Capabilities" TEXT NOT NULL,
    "Offers" TEXT NOT NULL,
    "Corporations" TEXT NOT NULL,
    "Alliances" TEXT NOT NULL,
    "Functions" TEXT NOT NULL,
    "FunctionsChosen" INTEGER NOT NULL
);
CREATE TABLE "ContractBpcPrices" (
    "TypeId" INTEGER NOT NULL,
    "Me" INTEGER NOT NULL,
    "BestPerRun" TEXT NULL,
    "Avg30PerRun" TEXT NULL,
    "LastPerRun" TEXT NULL,
    "LastSeenAt" TEXT NULL,
    "ActiveCount" INTEGER NOT NULL,
    "SampleDays" INTEGER NOT NULL,
    "ContractCount30" INTEGER NULL,
    "UpdatedAt" TEXT NOT NULL,
    CONSTRAINT "PK_ContractBpcPrices" PRIMARY KEY ("TypeId", "Me")
);
CREATE TABLE "ContractPrices" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_ContractPrices" PRIMARY KEY,
    "BestPrice" TEXT NULL,
    "Avg30Best" TEXT NULL,
    "ActiveCount" INTEGER NOT NULL,
    "SampleDays" INTEGER NOT NULL,
    "ContractCount30" INTEGER NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "CorpStandingProjects" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_CorpStandingProjects" PRIMARY KEY AUTOINCREMENT,
    "CorporationId" INTEGER NOT NULL,
    "ProjectType" TEXT NOT NULL,
    "ItemTypeId" INTEGER NULL,
    "ItemTypeName" TEXT NOT NULL,
    "StationId" INTEGER NULL,
    "StationName" TEXT NOT NULL,
    "ScopeType" TEXT NOT NULL,
    "SolarSystemId" INTEGER NULL,
    "SolarSystemName" TEXT NOT NULL,
    "ScopeEntityId" INTEGER NULL,
    "ScopeEntityName" TEXT NOT NULL,
    "MinAdm" REAL NULL,
    "CreatedAt" TEXT NOT NULL
);
CREATE TABLE "CorpStructureFits" (
    "CorporationId" INTEGER NOT NULL,
    "StructureTypeId" INTEGER NOT NULL,
    "FitSource" TEXT NOT NULL,
    "FitId" INTEGER NOT NULL,
    "FitOwnerId" INTEGER NOT NULL,
    "FitName" TEXT NOT NULL,
    "Items" TEXT NOT NULL,
    "ItemsAt" TEXT NOT NULL,
    CONSTRAINT "PK_CorpStructureFits" PRIMARY KEY ("CorporationId", "StructureTypeId")
);
CREATE TABLE "CorpTop10Excludes" (
    "EntityId" INTEGER NOT NULL,
    "EntityType" TEXT NOT NULL,
    "EntityName" TEXT NOT NULL,
    CONSTRAINT "PK_CorpTop10Excludes" PRIMARY KEY ("EntityId", "EntityType")
);
CREATE TABLE "Corporations" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Corporations" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Ticker" TEXT NOT NULL,
    "AuthCharacterId" INTEGER NOT NULL,
    "RefreshToken" TEXT NOT NULL,
    "GrantedScopes" TEXT NOT NULL,
    "AccessTokenExpiresAt" TEXT NULL,
    "LastUpdated" TEXT NOT NULL,
    "IsPersonal" INTEGER NOT NULL,
    "StructureAlerts" INTEGER NOT NULL,
    "TokenError" TEXT NOT NULL,
    "DeniedEndpoints" TEXT NOT NULL
);
CREATE TABLE "CourierCargo" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_CourierCargo" PRIMARY KEY AUTOINCREMENT,
    "ContractId" INTEGER NOT NULL,
    "FromId" INTEGER NOT NULL,
    "ToId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "AddedAt" TEXT NOT NULL
);
CREATE TABLE "DiscordWebhooks" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_DiscordWebhooks" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Url" TEXT NOT NULL
);
CREATE TABLE "DismissedAlerts" (
    "CharacterId" INTEGER NOT NULL,
    "NotificationId" INTEGER NOT NULL,
    CONSTRAINT "PK_DismissedAlerts" PRIMARY KEY ("CharacterId", "NotificationId")
);
CREATE TABLE "EmoteCodes" (
    "PackId" INTEGER NOT NULL,
    "Code" TEXT NOT NULL,
    "ImageHash" TEXT NOT NULL,
    "Position" INTEGER NOT NULL,
    CONSTRAINT "PK_EmoteCodes" PRIMARY KEY ("PackId", "Code")
);
CREATE TABLE "EmoteImages" (
    "Hash" TEXT NOT NULL CONSTRAINT "PK_EmoteImages" PRIMARY KEY,
    "Bytes" BLOB NOT NULL,
    "Width" INTEGER NOT NULL,
    "Height" INTEGER NOT NULL,
    "Animated" INTEGER NOT NULL
);
CREATE TABLE "EmotePacks" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_EmotePacks" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "Author" TEXT NOT NULL,
    "IconCode" TEXT NOT NULL,
    "AddedAt" TEXT NOT NULL
);
CREATE TABLE "EsiAdjustedPrices" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_EsiAdjustedPrices" PRIMARY KEY,
    "AdjustedPrice" REAL NOT NULL,
    "AveragePrice" REAL NOT NULL
);
CREATE TABLE "EsiAgentResearch" (
    "CharacterId" INTEGER NOT NULL,
    "AgentId" INTEGER NOT NULL,
    "SkillTypeId" INTEGER NOT NULL,
    "StartedAt" TEXT NOT NULL,
    "PointsPerDay" REAL NOT NULL,
    "RemainderPoints" REAL NOT NULL,
    CONSTRAINT "PK_EsiAgentResearch" PRIMARY KEY ("CharacterId", "AgentId")
);
CREATE TABLE "EsiAssets" (
    "ItemId" INTEGER NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "LocationType" TEXT NOT NULL,
    "LocationFlag" TEXT NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "IsSingleton" INTEGER NOT NULL,
    "IsBlueprintCopy" INTEGER NULL,
    "RootLocationId" INTEGER NOT NULL,
    "RootLocationType" TEXT NOT NULL,
    "SolarSystemId" INTEGER NULL,
    "RegionId" INTEGER NULL,
    "Pending" TEXT NULL,
    "PendingFrom" TEXT NULL,
    CONSTRAINT "PK_EsiAssets" PRIMARY KEY ("OwnerId", "OwnerType", "ItemId")
);
CREATE TABLE "EsiAssetsPolled" (
    "OwnerId"          INTEGER NOT NULL,
    "OwnerType"        TEXT    NOT NULL,
    "ItemId"           INTEGER NOT NULL,
    "TypeId"           INTEGER NOT NULL DEFAULT 0,
    "LocationId"       INTEGER NOT NULL DEFAULT 0,
    "LocationType"     TEXT    NOT NULL DEFAULT '',
    "LocationFlag"     TEXT    NOT NULL DEFAULT '',
    "Quantity"         INTEGER NOT NULL DEFAULT 0,
    "IsSingleton"      INTEGER NOT NULL DEFAULT 0,
    "IsBlueprintCopy"  INTEGER,
    "RootLocationId"   INTEGER NOT NULL DEFAULT 0,
    "RootLocationType" TEXT    NOT NULL DEFAULT '',
    "SolarSystemId"    INTEGER NULL,
    "RegionId"         INTEGER NULL,
    PRIMARY KEY ("OwnerId", "OwnerType", "ItemId")
);
CREATE TABLE "EsiBlueprints" (
    "ItemId" INTEGER NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "LocationFlag" TEXT NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "TimeEfficiency" INTEGER NOT NULL,
    "MaterialEfficiency" INTEGER NOT NULL,
    "Runs" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiBlueprints" PRIMARY KEY ("OwnerId", "OwnerType", "ItemId")
);
CREATE TABLE "EsiCallRecords" (
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "Endpoint" TEXT NOT NULL,
    "LastCalledAt" TEXT NOT NULL,
    "LastStatusCode" INTEGER NOT NULL,
    "ExpiresAt" TEXT NULL,
    "ETag" TEXT NULL,
    CONSTRAINT "PK_EsiCallRecords" PRIMARY KEY ("OwnerId", "OwnerType", "Endpoint")
);
CREATE TABLE "EsiCharacterAttributes" (
    "CharacterId" INTEGER NOT NULL CONSTRAINT "PK_EsiCharacterAttributes" PRIMARY KEY,
    "Charisma" INTEGER NOT NULL,
    "Intelligence" INTEGER NOT NULL,
    "Memory" INTEGER NOT NULL,
    "Perception" INTEGER NOT NULL,
    "Willpower" INTEGER NOT NULL,
    "BonusRemaps" INTEGER NOT NULL,
    "LastRemapDate" TEXT NULL,
    "AccruingRemapCooldownDate" TEXT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "EsiCharacterFatigues" (
    "CharacterId" INTEGER NOT NULL CONSTRAINT "PK_EsiCharacterFatigues" PRIMARY KEY,
    "LastJumpDate" TEXT NULL,
    "JumpFatigueExpireDate" TEXT NULL,
    "LastUpdateDate" TEXT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "EsiCloneStates" (
    "CharacterId" INTEGER NOT NULL CONSTRAINT "PK_EsiCloneStates" PRIMARY KEY,
    "HomeLocationId" INTEGER NULL,
    "HomeLocationType" TEXT NULL,
    "LastCloneJumpDate" TEXT NULL,
    "LastStationChangeDate" TEXT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "EsiContacts" (
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "ContactId" INTEGER NOT NULL,
    "ContactType" TEXT NOT NULL,
    "Standing" REAL NOT NULL,
    "IsWatched" INTEGER NOT NULL,
    "IsBlocked" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiContacts" PRIMARY KEY ("OwnerId", "OwnerType", "ContactId")
);
CREATE TABLE "EsiContractItems" (
    "ContractId" INTEGER NOT NULL,
    "RecordId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "IsIncluded" INTEGER NOT NULL,
    "IsSingleton" INTEGER NOT NULL,
    "RawQuantity" INTEGER NULL,
    "IsBlueprintCopy" INTEGER NULL,
    "MaterialEfficiency" INTEGER NULL,
    "TimeEfficiency" INTEGER NULL,
    "Runs" INTEGER NULL,
    CONSTRAINT "PK_EsiContractItems" PRIMARY KEY ("ContractId", "RecordId")
);
CREATE TABLE "EsiContracts" (
    "ContractId" INTEGER NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "IssuerId" INTEGER NOT NULL,
    "IssuerCorporationId" INTEGER NOT NULL,
    "AssigneeId" INTEGER NULL,
    "AcceptorId" INTEGER NULL,
    "StartLocationId" INTEGER NULL,
    "EndLocationId" INTEGER NULL,
    "Type" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "Title" TEXT NULL,
    "ForCorporation" INTEGER NOT NULL,
    "Availability" TEXT NOT NULL,
    "DateIssued" TEXT NOT NULL,
    "DateExpired" TEXT NULL,
    "DateAccepted" TEXT NULL,
    "DateCompleted" TEXT NULL,
    "DaysToComplete" INTEGER NOT NULL,
    "Price" TEXT NOT NULL,
    "Reward" TEXT NOT NULL,
    "Collateral" TEXT NOT NULL,
    "Buyout" TEXT NOT NULL,
    "Volume" TEXT NOT NULL,
    "RegionId" INTEGER NOT NULL,
    "ItemsPulled" INTEGER NOT NULL,
    "ItemsStatus" INTEGER NOT NULL,
    "StatusChangedAfter" TEXT NULL,
    CONSTRAINT "PK_EsiContracts" PRIMARY KEY ("OwnerId", "OwnerType", "ContractId")
);
CREATE TABLE "EsiCorpDivisions" (
    "CorporationId" INTEGER NOT NULL,
    "Division" INTEGER NOT NULL,
    "DivisionType" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpDivisions" PRIMARY KEY ("CorporationId", "Division", "DivisionType")
);
CREATE TABLE "EsiCorpFacilities" (
    "CorporationId" INTEGER NOT NULL,
    "FacilityId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "RegionId" INTEGER NULL,
    "TaxRate" REAL NULL,
    CONSTRAINT "PK_EsiCorpFacilities" PRIMARY KEY ("CorporationId", "FacilityId")
);
CREATE TABLE "EsiCorpFuelBays" (
    "CorporationId" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "SeenAt" TEXT NOT NULL,
    "BaselineQuantity" INTEGER NOT NULL,
    "BaselineAt" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpFuelBays" PRIMARY KEY ("CorporationId", "LocationId", "TypeId")
);
CREATE TABLE "EsiCorpMedals" (
    "CorporationId" INTEGER NOT NULL,
    "MedalId" INTEGER NOT NULL,
    "Title" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "CreatorId" INTEGER NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpMedals" PRIMARY KEY ("CorporationId", "MedalId")
);
CREATE TABLE "EsiCorpMemberRoles" (
    "CorporationId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "Role" TEXT NOT NULL,
    "RoleType" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpMemberRoles" PRIMARY KEY ("CorporationId", "CharacterId", "Role", "RoleType")
);
CREATE TABLE "EsiCorpMemberSessions" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_EsiCorpMemberSessions" PRIMARY KEY AUTOINCREMENT,
    "CorporationId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "LogonDate" TEXT NOT NULL,
    "LogoffDate" TEXT NULL,
    "LocationId" INTEGER NULL,
    "ShipTypeId" INTEGER NULL,
    "RecordedAt" TEXT NOT NULL
);
CREATE TABLE "EsiCorpMemberTracking" (
    "CorporationId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "StartDate" TEXT NULL,
    "LogonDate" TEXT NULL,
    "LogoffDate" TEXT NULL,
    "LocationId" INTEGER NULL,
    "ShipTypeId" INTEGER NULL,
    "BaseId" INTEGER NULL,
    "UpdatedAt" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpMemberTracking" PRIMARY KEY ("CorporationId", "CharacterId")
);
CREATE TABLE "EsiCorpMembers" (
    "CorporationId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiCorpMembers" PRIMARY KEY ("CorporationId", "CharacterId")
);
CREATE TABLE "EsiCorpMiningExtractions" (
    "CorporationId" INTEGER NOT NULL,
    "MoonId" INTEGER NOT NULL,
    "StructureId" INTEGER NOT NULL,
    "ExtractionStartTime" TEXT NOT NULL,
    "ChunkArrivalTime" TEXT NOT NULL,
    "NaturalDecayTime" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpMiningExtractions" PRIMARY KEY ("CorporationId", "MoonId", "StructureId")
);
CREATE TABLE "EsiCorpMiningLedgerDays" (
    "CorporationId" INTEGER NOT NULL,
    "ObserverId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "RecordedCorporationId" INTEGER NOT NULL,
    "LastUpdated" TEXT NOT NULL,
    "Quantity" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiCorpMiningLedgerDays" PRIMARY KEY ("CorporationId", "ObserverId", "LastUpdated", "CharacterId", "RecordedCorporationId", "TypeId")
);
CREATE TABLE "EsiCorpMiningObservers" (
    "CorporationId" INTEGER NOT NULL,
    "ObserverId" INTEGER NOT NULL,
    "ObserverType" TEXT NOT NULL,
    "LastUpdated" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpMiningObservers" PRIMARY KEY ("CorporationId", "ObserverId")
);
CREATE TABLE "EsiCorpProjectContributors" (
    "CorporationId" INTEGER NOT NULL,
    "ProjectId" TEXT NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Contributed" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiCorpProjectContributors" PRIMARY KEY ("CorporationId", "ProjectId", "CharacterId")
);
CREATE TABLE "EsiCorpProjects" (
    "CorporationId" INTEGER NOT NULL,
    "ProjectId" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "State" TEXT NOT NULL,
    "LastModified" TEXT NOT NULL,
    "ProgressCurrent" INTEGER NOT NULL,
    "ProgressDesired" INTEGER NOT NULL,
    "RewardInitial" REAL NOT NULL,
    "RewardRemaining" REAL NOT NULL,
    "Description" TEXT NOT NULL,
    "Career" TEXT NOT NULL,
    "Created" TEXT NULL,
    "RewardPerContrib" REAL NOT NULL,
    "CreatorId" INTEGER NULL,
    "CreatorName" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "IsStatic" INTEGER NOT NULL,
    "DetailUnavailable" INTEGER NOT NULL,
    "ContributorsPending" INTEGER NOT NULL,
    "ConfigType" TEXT NULL,
    "ConfigurationJson" TEXT NULL,
    CONSTRAINT "PK_EsiCorpProjects" PRIMARY KEY ("CorporationId", "ProjectId")
);
CREATE TABLE "EsiCorpSkyhookReagents" (
    "CorporationId" INTEGER NOT NULL,
    "SkyhookId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "SecuredStock" INTEGER NOT NULL,
    "UnsecuredStock" INTEGER NOT NULL,
    "LastCycle" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpSkyhookReagents" PRIMARY KEY ("CorporationId", "SkyhookId", "TypeId")
);
CREATE TABLE "EsiCorpSkyhooks" (
    "CorporationId" INTEGER NOT NULL,
    "SkyhookId" INTEGER NOT NULL,
    "PlanetId" INTEGER NOT NULL,
    "State" TEXT NOT NULL,
    "IsActive" INTEGER NOT NULL,
    "EffectiveWorkforce" INTEGER NULL,
    "ReinforcedUntil" TEXT NULL,
    "TheftStart" TEXT NULL,
    "TheftEnd" TEXT NULL,
    "PulledAt" TEXT NULL,
    CONSTRAINT "PK_EsiCorpSkyhooks" PRIMARY KEY ("CorporationId", "SkyhookId")
);
CREATE TABLE "EsiCorpStarbaseDetails" (
    "CorporationId" INTEGER NOT NULL,
    "StarbaseId" INTEGER NOT NULL,
    "AllowAllianceMembers" INTEGER NOT NULL,
    "AllowCorporationMembers" INTEGER NOT NULL,
    "Anchor" TEXT NOT NULL,
    "Unanchor" TEXT NOT NULL,
    "Online" TEXT NOT NULL,
    "Offline" TEXT NOT NULL,
    "FuelBayTake" TEXT NOT NULL,
    "FuelBayView" TEXT NOT NULL,
    "AttackIfAtWar" INTEGER NOT NULL,
    "AttackIfSecurityDropping" INTEGER NOT NULL,
    "AttackSecurityThreshold" REAL NULL,
    "AttackStandingThreshold" REAL NULL,
    "UseAllianceStandings" INTEGER NOT NULL,
    "PulledAt" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpStarbaseDetails" PRIMARY KEY ("CorporationId", "StarbaseId")
);
CREATE TABLE "EsiCorpStarbases" (
    "CorporationId" INTEGER NOT NULL,
    "StarbaseId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "MoonId" INTEGER NOT NULL,
    "State" TEXT NOT NULL,
    "UnanchorAt" TEXT NULL,
    "ReinforcedUntil" TEXT NULL,
    "OnlinedSince" TEXT NULL,
    CONSTRAINT "PK_EsiCorpStarbases" PRIMARY KEY ("CorporationId", "StarbaseId")
);
CREATE TABLE "EsiCorpStructureServices" (
    "CorporationId" INTEGER NOT NULL,
    "StructureId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "State" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpStructureServices" PRIMARY KEY ("CorporationId", "StructureId", "Name")
);
CREATE TABLE "EsiCorpStructures" (
    "CorporationId" INTEGER NOT NULL,
    "StructureId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "ProfileId" INTEGER NULL,
    "State" TEXT NOT NULL,
    "StateTimerStart" TEXT NULL,
    "StateTimerEnd" TEXT NULL,
    "UnanchorsAt" TEXT NULL,
    "FuelExpires" TEXT NULL,
    "NextReinforceApply" TEXT NULL,
    "NextReinforceHour" INTEGER NULL,
    "ReinforceHour" INTEGER NULL,
    CONSTRAINT "PK_EsiCorpStructures" PRIMARY KEY ("CorporationId", "StructureId")
);
CREATE TABLE "EsiCorpTitles" (
    "CorporationId" INTEGER NOT NULL,
    "TitleId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    CONSTRAINT "PK_EsiCorpTitles" PRIMARY KEY ("CorporationId", "TitleId")
);
CREATE TABLE "EsiFittingItems" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_EsiFittingItems" PRIMARY KEY AUTOINCREMENT,
    "FittingId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Flag" TEXT NOT NULL,
    "Quantity" INTEGER NOT NULL
);
CREATE TABLE "EsiFittings" (
    "FittingId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "ShipTypeId" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiFittings" PRIMARY KEY ("CharacterId", "FittingId")
);
CREATE TABLE "EsiImplants" (
    "CharacterId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiImplants" PRIMARY KEY ("CharacterId", "TypeId")
);
CREATE TABLE "EsiIndustryJobs" (
    "JobId" INTEGER NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "InstallerId" INTEGER NOT NULL,
    "FacilityId" INTEGER NOT NULL,
    "StationId" INTEGER NOT NULL,
    "ActivityId" INTEGER NOT NULL,
    "BlueprintId" INTEGER NOT NULL,
    "BlueprintTypeId" INTEGER NOT NULL,
    "BlueprintLocationId" INTEGER NOT NULL,
    "OutputLocationId" INTEGER NOT NULL,
    "Runs" INTEGER NOT NULL,
    "Cost" TEXT NOT NULL,
    "LicensedRuns" INTEGER NULL,
    "Probability" REAL NULL,
    "ProductTypeId" INTEGER NULL,
    "Status" TEXT NOT NULL,
    "Duration" INTEGER NOT NULL,
    "StartDate" TEXT NOT NULL,
    "EndDate" TEXT NOT NULL,
    "PauseDate" TEXT NULL,
    "CompletedDate" TEXT NULL,
    "CompletedCharacterId" INTEGER NULL,
    "SuccessfulRuns" INTEGER NULL,
    CONSTRAINT "PK_EsiIndustryJobs" PRIMARY KEY ("OwnerId", "OwnerType", "JobId")
);
CREATE TABLE "EsiJumpCloneImplants" (
    "JumpCloneId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiJumpCloneImplants" PRIMARY KEY ("JumpCloneId", "TypeId")
);
CREATE TABLE "EsiJumpClones" (
    "JumpCloneId" INTEGER NOT NULL CONSTRAINT "PK_EsiJumpClones" PRIMARY KEY,
    "CharacterId" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "LocationType" TEXT NOT NULL,
    "Name" TEXT NULL
);
CREATE TABLE "EsiKillMailRefs" (
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "KillMailId" INTEGER NOT NULL,
    "KillMailHash" TEXT NOT NULL,
    CONSTRAINT "PK_EsiKillMailRefs" PRIMARY KEY ("OwnerId", "OwnerType", "KillMailId")
);
CREATE TABLE "EsiLoyaltyPoints" (
    "CharacterId" INTEGER NOT NULL,
    "CorporationId" INTEGER NOT NULL,
    "Points" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiLoyaltyPoints" PRIMARY KEY ("CharacterId", "CorporationId")
);
CREATE TABLE "EsiLpStoreCorps" (
    "CorporationId" INTEGER NOT NULL CONSTRAINT "PK_EsiLpStoreCorps" PRIMARY KEY,
    "HasStore" INTEGER NOT NULL,
    "OfferCount" INTEGER NOT NULL,
    "LastCheckedAt" TEXT NULL
);
CREATE TABLE "EsiLpStoreOfferItems" (
    "CorporationId" INTEGER NOT NULL,
    "OfferId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiLpStoreOfferItems" PRIMARY KEY ("CorporationId", "OfferId", "TypeId")
);
CREATE TABLE "EsiLpStoreOffers" (
    "OfferId" INTEGER NOT NULL,
    "CorporationId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "LpCost" INTEGER NOT NULL,
    "IskCost" INTEGER NOT NULL,
    "AkCost" INTEGER NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    CONSTRAINT "PK_EsiLpStoreOffers" PRIMARY KEY ("CorporationId", "OfferId")
);
CREATE TABLE "EsiMailBodies" (
    "MailId" INTEGER NOT NULL CONSTRAINT "PK_EsiMailBodies" PRIMARY KEY,
    "Body" TEXT NOT NULL
);
CREATE TABLE "EsiMailHeaders" (
    "MailId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "FromId" INTEGER NOT NULL,
    "FromName" TEXT NOT NULL,
    "Subject" TEXT NOT NULL,
    "Timestamp" TEXT NOT NULL,
    "IsRead" INTEGER NOT NULL,
    "Labels" TEXT NOT NULL,
    "BodyFetched" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiMailHeaders" PRIMARY KEY ("MailId", "CharacterId")
);
CREATE TABLE "EsiMailLabels" (
    "CharacterId" INTEGER NOT NULL,
    "LabelId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Color" TEXT NOT NULL,
    "UnreadCount" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiMailLabels" PRIMARY KEY ("CharacterId", "LabelId")
);
CREATE TABLE "EsiMailRecipients" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_EsiMailRecipients" PRIMARY KEY AUTOINCREMENT,
    "MailId" INTEGER NOT NULL,
    "RecipientId" INTEGER NOT NULL,
    "RecipientType" TEXT NOT NULL,
    "RecipientName" TEXT NOT NULL
);
CREATE TABLE "EsiMarketOrders" (
    "OrderId" INTEGER NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "IsHistory" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "VolumeTotal" INTEGER NOT NULL,
    "VolumeRemain" INTEGER NOT NULL,
    "MinVolume" INTEGER NOT NULL,
    "Price" TEXT NOT NULL,
    "IsBuyOrder" INTEGER NOT NULL,
    "Duration" INTEGER NOT NULL,
    "Issued" TEXT NOT NULL,
    "Range" TEXT NOT NULL,
    "Escrow" TEXT NULL,
    "IsCorporation" INTEGER NULL,
    "RegionId" INTEGER NULL,
    "State" TEXT NULL,
    CONSTRAINT "PK_EsiMarketOrders" PRIMARY KEY ("OwnerId", "OwnerType", "OrderId", "IsHistory")
);
CREATE TABLE "EsiMedals" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_EsiMedals" PRIMARY KEY AUTOINCREMENT,
    "CharacterId" INTEGER NOT NULL,
    "MedalId" INTEGER NOT NULL,
    "CorporationId" INTEGER NOT NULL,
    "IssuerId" INTEGER NOT NULL,
    "Date" TEXT NOT NULL,
    "Reason" TEXT NOT NULL,
    "Status" TEXT NOT NULL
);
CREATE TABLE "EsiMercenaryDens" (
    "CharacterId" INTEGER NOT NULL,
    "DenId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "PlanetId" INTEGER NOT NULL,
    "SkyhookId" INTEGER NOT NULL,
    "SkyhookCorporationId" INTEGER NOT NULL,
    "State" TEXT NOT NULL,
    "Infomorphs" INTEGER NOT NULL,
    "DevelopmentAmount" INTEGER NOT NULL,
    "DevelopmentLevel" INTEGER NOT NULL,
    "AnarchyAmount" INTEGER NOT NULL,
    "AnarchyLevel" INTEGER NOT NULL,
    "ReinforcedUntil" TEXT NULL,
    "PulledAt" TEXT NULL,
    "PrevInfomorphs" INTEGER NULL,
    "PrevPulledAt" TEXT NULL,
    CONSTRAINT "PK_EsiMercenaryDens" PRIMARY KEY ("CharacterId", "DenId")
);
CREATE TABLE "EsiMercenaryOperations" (
    "CharacterId" INTEGER NOT NULL,
    "OperationId" TEXT NOT NULL,
    "DenId" INTEGER NOT NULL,
    "DungeonTypeId" INTEGER NOT NULL,
    "State" TEXT NOT NULL,
    "Expires" TEXT NOT NULL,
    "SeenAt" TEXT NOT NULL,
    CONSTRAINT "PK_EsiMercenaryOperations" PRIMARY KEY ("CharacterId", "OperationId")
);
CREATE TABLE "EsiMining" (
    "CharacterId" INTEGER NOT NULL,
    "Date" TEXT NOT NULL,
    "SolarSystemId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiMining" PRIMARY KEY ("CharacterId", "Date", "SolarSystemId", "TypeId")
);
CREATE TABLE "EsiNotifications" (
    "NotificationId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "Type" TEXT NOT NULL,
    "SenderId" INTEGER NOT NULL,
    "SenderType" TEXT NOT NULL,
    "Timestamp" TEXT NOT NULL,
    "IsRead" INTEGER NOT NULL,
    "Text" TEXT NULL,
    CONSTRAINT "PK_EsiNotifications" PRIMARY KEY ("CharacterId", "NotificationId")
);
CREATE TABLE "EsiNpcCorpProfiles" (
    "CorporationId" INTEGER NOT NULL CONSTRAINT "PK_EsiNpcCorpProfiles" PRIMARY KEY,
    "Ticker" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "Url" TEXT NOT NULL,
    "CeoId" INTEGER NOT NULL,
    "HomeStationId" INTEGER NOT NULL,
    "MemberCount" INTEGER NOT NULL,
    "TaxRate" REAL NOT NULL,
    "FetchedUtc" TEXT NOT NULL
);
CREATE TABLE "EsiPlanetaryColonies" (
    "CharacterId" INTEGER NOT NULL,
    "PlanetId" INTEGER NOT NULL,
    "PlanetType" TEXT NOT NULL,
    "SolarSystemId" INTEGER NOT NULL,
    "LastUpdate" TEXT NOT NULL,
    "NumPins" INTEGER NOT NULL,
    "UpgradeLevel" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiPlanetaryColonies" PRIMARY KEY ("CharacterId", "PlanetId")
);
CREATE TABLE "EsiPlanetaryLayouts" (
    "CharacterId" INTEGER NOT NULL,
    "PlanetId" INTEGER NOT NULL,
    "LastUpdate" TEXT NOT NULL,
    "FetchedAt" TEXT NOT NULL,
    CONSTRAINT "PK_EsiPlanetaryLayouts" PRIMARY KEY ("CharacterId", "PlanetId")
);
CREATE TABLE "EsiPlanetaryLinks" (
    "CharacterId" INTEGER NOT NULL,
    "PlanetId" INTEGER NOT NULL,
    "SourcePinId" INTEGER NOT NULL,
    "DestinationPinId" INTEGER NOT NULL,
    "LinkLevel" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiPlanetaryLinks" PRIMARY KEY ("CharacterId", "PlanetId", "SourcePinId", "DestinationPinId")
);
CREATE TABLE "EsiPlanetaryPinContents" (
    "CharacterId" INTEGER NOT NULL,
    "PlanetId" INTEGER NOT NULL,
    "PinId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Amount" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiPlanetaryPinContents" PRIMARY KEY ("CharacterId", "PlanetId", "PinId", "TypeId")
);
CREATE TABLE "EsiPlanetaryPins" (
    "CharacterId" INTEGER NOT NULL,
    "PlanetId" INTEGER NOT NULL,
    "PinId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "SchematicId" INTEGER NULL,
    "InstallTime" TEXT NULL,
    "ExpiryTime" TEXT NULL,
    "LastCycleStart" TEXT NULL,
    "Latitude" REAL NOT NULL,
    "Longitude" REAL NOT NULL,
    "ExtractorProductTypeId" INTEGER NULL,
    "ExtractorCycleTime" INTEGER NULL,
    "ExtractorQtyPerCycle" INTEGER NULL,
    "ExtractorHeadRadius" REAL NULL,
    "ExtractorHeadCount" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiPlanetaryPins" PRIMARY KEY ("CharacterId", "PlanetId", "PinId")
);
CREATE TABLE "EsiPlanetaryRoutes" (
    "CharacterId" INTEGER NOT NULL,
    "PlanetId" INTEGER NOT NULL,
    "RouteId" INTEGER NOT NULL,
    "SourcePinId" INTEGER NOT NULL,
    "DestinationPinId" INTEGER NOT NULL,
    "ContentTypeId" INTEGER NOT NULL,
    "Quantity" REAL NOT NULL,
    "Waypoints" TEXT NOT NULL,
    CONSTRAINT "PK_EsiPlanetaryRoutes" PRIMARY KEY ("CharacterId", "PlanetId", "RouteId")
);
CREATE TABLE "EsiRoles" (
    "CharacterId" INTEGER NOT NULL,
    "Role" TEXT NOT NULL,
    "RoleType" TEXT NOT NULL,
    CONSTRAINT "PK_EsiRoles" PRIMARY KEY ("CharacterId", "Role", "RoleType")
);
CREATE TABLE "EsiSkillQueue" (
    "CharacterId" INTEGER NOT NULL,
    "QueuePosition" INTEGER NOT NULL,
    "SkillId" INTEGER NOT NULL,
    "FinishedLevel" INTEGER NOT NULL,
    "TrainingStartSp" INTEGER NOT NULL,
    "LevelStartSp" INTEGER NOT NULL,
    "LevelEndSp" INTEGER NOT NULL,
    "StartDate" TEXT NULL,
    "FinishDate" TEXT NULL,
    CONSTRAINT "PK_EsiSkillQueue" PRIMARY KEY ("CharacterId", "QueuePosition")
);
CREATE TABLE "EsiSkills" (
    "CharacterId" INTEGER NOT NULL,
    "SkillId" INTEGER NOT NULL,
    "TrainedSkillLevel" INTEGER NOT NULL,
    "ActiveSkillLevel" INTEGER NOT NULL,
    "SkillpointsInSkill" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiSkills" PRIMARY KEY ("CharacterId", "SkillId")
);
CREATE TABLE "EsiStandings" (
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "FromId" INTEGER NOT NULL,
    "FromType" TEXT NOT NULL,
    "Standing" REAL NOT NULL,
    CONSTRAINT "PK_EsiStandings" PRIMARY KEY ("OwnerId", "OwnerType", "FromId")
);
CREATE TABLE "EsiStructureNameFailures" (
    "StructureId" INTEGER NOT NULL CONSTRAINT "PK_EsiStructureNameFailures" PRIMARY KEY,
    "FailedAt" TEXT NOT NULL,
    "StatusCode" INTEGER NOT NULL
);
CREATE TABLE "EsiStructureNames" (
    "StructureId" INTEGER NOT NULL CONSTRAINT "PK_EsiStructureNames" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "SolarSystemId" INTEGER NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "AllianceId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "X" REAL NOT NULL,
    "Y" REAL NOT NULL,
    "Z" REAL NOT NULL,
    "NearestCelestialId" INTEGER NOT NULL,
    "NearestCelestial" TEXT NOT NULL,
    "Status" INTEGER NOT NULL,
    "PulledAt" TEXT NOT NULL
);
CREATE TABLE "EsiTitles" (
    "CharacterId" INTEGER NOT NULL,
    "TitleId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    CONSTRAINT "PK_EsiTitles" PRIMARY KEY ("CharacterId", "TitleId")
);
CREATE TABLE "EsiWalletBalances" (
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "Division" INTEGER NOT NULL,
    "Balance" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    CONSTRAINT "PK_EsiWalletBalances" PRIMARY KEY ("OwnerId", "OwnerType", "Division")
);
CREATE TABLE "EsiWalletJournal" (
    "EsiId" INTEGER NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "Division" INTEGER NULL,
    "Date" TEXT NOT NULL,
    "RefType" TEXT NOT NULL,
    "FirstPartyId" INTEGER NULL,
    "SecondPartyId" INTEGER NULL,
    "Amount" TEXT NOT NULL,
    "Balance" TEXT NOT NULL,
    "Description" TEXT NULL,
    "Reason" TEXT NULL,
    "Tax" TEXT NULL,
    "TaxReceiverId" INTEGER NULL,
    "ContextId" INTEGER NULL,
    "ContextIdType" TEXT NULL,
    CONSTRAINT "PK_EsiWalletJournal" PRIMARY KEY ("OwnerId", "OwnerType", "EsiId")
);
CREATE TABLE "EsiWalletTransactions" (
    "TransactionId" INTEGER NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "Division" INTEGER NULL,
    "Date" TEXT NOT NULL,
    "ClientId" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "UnitPrice" TEXT NOT NULL,
    "IsBuy" INTEGER NOT NULL,
    "IsPersonal" INTEGER NOT NULL,
    "JournalRefId" INTEGER NOT NULL,
    CONSTRAINT "PK_EsiWalletTransactions" PRIMARY KEY ("OwnerId", "OwnerType", "TransactionId")
);
CREATE TABLE "EveRefStructures" (
    "StructureId" INTEGER NOT NULL CONSTRAINT "PK_EveRefStructures" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "SolarSystemId" INTEGER NOT NULL,
    "RegionId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "IsPublic" INTEGER NOT NULL,
    "IsMarket" INTEGER NOT NULL,
    "FirstSeen" TEXT NOT NULL,
    "FetchedAt" TEXT NOT NULL
);
CREATE TABLE "EveScoutConnections" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_EveScoutConnections" PRIMARY KEY,
    "HubSystemId" INTEGER NOT NULL,
    "HubSystemName" TEXT NOT NULL,
    "HubSignature" TEXT NOT NULL,
    "OtherSystemId" INTEGER NOT NULL,
    "OtherSystemName" TEXT NOT NULL,
    "OtherSignature" TEXT NOT NULL,
    "OtherRegionId" INTEGER NULL,
    "OtherRegionName" TEXT NOT NULL,
    "OtherClass" TEXT NOT NULL,
    "WormholeType" TEXT NOT NULL,
    "MaxShipSize" TEXT NOT NULL,
    "ExpiresAt" TEXT NULL,
    "ReadAt" TEXT NOT NULL
);
CREATE TABLE "EveScoutStorms" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_EveScoutStorms" PRIMARY KEY,
    "SystemId" INTEGER NOT NULL,
    "SystemName" TEXT NOT NULL,
    "RegionId" INTEGER NULL,
    "RegionName" TEXT NOT NULL,
    "StormType" TEXT NOT NULL,
    "DisplayName" TEXT NOT NULL,
    "HoursInSystem" INTEGER NOT NULL,
    "ReportedAt" TEXT NOT NULL,
    "ReadAt" TEXT NOT NULL
);
CREATE TABLE "GameLogEvents" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_GameLogEvents" PRIMARY KEY AUTOINCREMENT,
    "OccurredAt" TEXT NOT NULL,
    "Kind" TEXT NOT NULL,
    "CharacterId" INTEGER NULL,
    "CharacterName" TEXT NULL,
    "SourceFile" TEXT NOT NULL,
    "LineNumber" INTEGER NOT NULL,
    "Amount" INTEGER NULL,
    "SecondaryAmount" INTEGER NULL,
    "SourceName" TEXT NULL,
    "SourceShip" TEXT NULL,
    "SourceCorp" TEXT NULL,
    "SourceAlliance" TEXT NULL,
    "TargetName" TEXT NULL,
    "TargetShip" TEXT NULL,
    "TargetCorp" TEXT NULL,
    "TargetAlliance" TEXT NULL,
    "Weapon" TEXT NULL,
    "Quality" TEXT NULL,
    "FromSystem" TEXT NULL,
    "ToSystem" TEXT NULL,
    "LocationName" TEXT NULL,
    "RawText" TEXT NULL
);
CREATE TABLE "GameLogFiles" (
    "Path" TEXT NOT NULL CONSTRAINT "PK_GameLogFiles" PRIMARY KEY,
    "CharacterId" INTEGER NULL,
    "CharacterName" TEXT NULL,
    "LastOffset" INTEGER NOT NULL,
    "LastLineNumber" INTEGER NOT NULL,
    "LastFileLength" INTEGER NOT NULL,
    "FirstSeenAt" TEXT NOT NULL,
    "LastParsedAt" TEXT NOT NULL
);
CREATE TABLE "HaulMarks" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_HaulMarks" PRIMARY KEY AUTOINCREMENT,
    "PilotId" INTEGER NOT NULL,
    "FromId" INTEGER NOT NULL,
    "ToId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Units" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "PickedAt" TEXT NOT NULL,
    "DeliveredAt" TEXT NULL
);
CREATE TABLE "HoboBlueprintActivities" (
    "TypeId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "Time" INTEGER NOT NULL,
    CONSTRAINT "PK_HoboBlueprintActivities" PRIMARY KEY ("TypeId", "Activity")
);
CREATE TABLE "HoboBlueprintMaterials" (
    "TypeId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "MaterialTypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    CONSTRAINT "PK_HoboBlueprintMaterials" PRIMARY KEY ("TypeId", "Activity", "MaterialTypeId")
);
CREATE TABLE "HoboBlueprintProducts" (
    "TypeId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "ProductTypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "Probability" REAL NOT NULL,
    CONSTRAINT "PK_HoboBlueprintProducts" PRIMARY KEY ("TypeId", "Activity", "ProductTypeId")
);
CREATE TABLE "HoboBlueprintSkills" (
    "TypeId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "SkillTypeId" INTEGER NOT NULL,
    "Level" INTEGER NOT NULL,
    CONSTRAINT "PK_HoboBlueprintSkills" PRIMARY KEY ("TypeId", "Activity", "SkillTypeId")
);
CREATE TABLE "HoboBlueprints" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_HoboBlueprints" PRIMARY KEY,
    "MaxProductionLimit" INTEGER NOT NULL
);
CREATE TABLE "HoboBuildInfos" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_HoboBuildInfos" PRIMARY KEY,
    "ImportedAt" TEXT NOT NULL,
    "Revision" INTEGER NOT NULL
);
CREATE TABLE "HoboCompressibleTypes" (
    "SourceTypeId" INTEGER NOT NULL CONSTRAINT "PK_HoboCompressibleTypes" PRIMARY KEY,
    "CompressedTypeId" INTEGER NOT NULL
);
CREATE TABLE "HoboRepackagedVolumes" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_HoboRepackagedVolumes" PRIMARY KEY,
    "Volume" REAL NOT NULL
);
CREATE TABLE "HoboTypeMaterials" (
    "TypeId" INTEGER NOT NULL,
    "MaterialTypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    CONSTRAINT "PK_HoboTypeMaterials" PRIMARY KEY ("TypeId", "MaterialTypeId")
);
CREATE TABLE "IndustryCostIndices" (
    "SolarSystemId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "CostIndex" REAL NOT NULL,
    CONSTRAINT "PK_IndustryCostIndices" PRIMARY KEY ("SolarSystemId", "Activity")
);
CREATE TABLE "IndustryOpportunitiesSettings" (
    "Id"                     INTEGER NOT NULL PRIMARY KEY,
    "ExcludedMarketGroupIds" TEXT    NOT NULL DEFAULT ''
, "IncludedMarketGroupIds" TEXT NOT NULL DEFAULT '');
CREATE TABLE "IndyCategoryAssignments" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IndyCategoryAssignments" PRIMARY KEY AUTOINCREMENT,
    "ParkId" INTEGER NOT NULL,
    "CategoryKey" TEXT NOT NULL,
    "StructureId" INTEGER NULL
);
CREATE TABLE "IndyItemExceptions" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IndyItemExceptions" PRIMARY KEY AUTOINCREMENT,
    "ParkId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "TypeName" TEXT NOT NULL,
    "StructureId" INTEGER NULL
);
CREATE TABLE "IndyParks" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IndyParks" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "IsDefault" INTEGER NOT NULL,
    "DefaultStructureId" INTEGER NULL
);
CREATE TABLE "IndyStructureRigs" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IndyStructureRigs" PRIMARY KEY AUTOINCREMENT,
    "StructureId" INTEGER NOT NULL,
    "SlotIndex" INTEGER NOT NULL,
    "RigTypeId" INTEGER NOT NULL
);
CREATE TABLE "IndyStructureServices" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IndyStructureServices" PRIMARY KEY AUTOINCREMENT,
    "StructureId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL
);
CREATE TABLE "IndyStructures" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IndyStructures" PRIMARY KEY AUTOINCREMENT,
    "ParkId" INTEGER NOT NULL,
    "DisplayName" TEXT NOT NULL,
    "StructureTypeKey" TEXT NOT NULL,
    "SystemName" TEXT NOT NULL,
    "SecurityClass" TEXT NOT NULL,
    "FacilityTax" TEXT NOT NULL,
    "RealStructureId" INTEGER NULL,
    "RealStructureName" TEXT NOT NULL
);
CREATE TABLE "IntelLastSeen" (
    "CharacterId" INTEGER NOT NULL CONSTRAINT "PK_IntelLastSeen" PRIMARY KEY,
    "Name" TEXT NULL,
    "SeenAt" TEXT NOT NULL,
    "SourceRank" INTEGER NOT NULL,
    "Source" INTEGER NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "ReportId" INTEGER NULL,
    "KillMailId" INTEGER NULL,
    "ShipTypeId" INTEGER NULL,
    "ShipName" TEXT NULL,
    "NoVisual" INTEGER NOT NULL,
    "CorporationId" INTEGER NULL,
    "AllianceId" INTEGER NULL,
    "AffiliationAt" TEXT NULL,
    "AffiliationSource" INTEGER NOT NULL,
    "PrevSystemId" INTEGER NULL,
    "PrevSeenAt" TEXT NULL,
    "InSystemSince" TEXT NULL,
    "WrittenAt" TEXT NOT NULL
);
CREATE TABLE "IntelReportCharacters" (
    "IntelReportId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "CharacterName" TEXT NOT NULL,
    "ShipTypeId" INTEGER NULL,
    "ShipName" TEXT NULL,
    CONSTRAINT "PK_IntelReportCharacters" PRIMARY KEY ("IntelReportId", "CharacterId")
);
CREATE TABLE "IntelReports" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IntelReports" PRIMARY KEY AUTOINCREMENT,
    "ReportedAt" TEXT NOT NULL,
    "ChannelName" TEXT NOT NULL,
    "ReporterName" TEXT NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "SystemName" TEXT NOT NULL,
    "PlayerCount" INTEGER NOT NULL,
    "Note" TEXT NULL,
    "Obsolete" INTEGER NOT NULL,
    "ObsoleteSetOn" TEXT NULL,
    "Message" TEXT NOT NULL,
    "NoVisual" INTEGER NOT NULL,
    "ReporterCharacterId" INTEGER NULL,
    "ChatMessageId" INTEGER NOT NULL,
    "Flags" INTEGER NOT NULL,
    "Gate" TEXT NULL,
    "Ships" TEXT NULL,
    "Kind" INTEGER NOT NULL,
    "Source" INTEGER NOT NULL,
    "ParentReportId" INTEGER NULL,
    "FromSystemId" INTEGER NULL,
    "HeadingSystemId" INTEGER NULL
);
CREATE TABLE "IntelWatchEntries" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IntelWatchEntries" PRIMARY KEY AUTOINCREMENT,
    "Kind" TEXT NOT NULL,
    "EntityId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Mode" INTEGER NOT NULL,
    "Note" TEXT NULL,
    "AddedBy" TEXT NOT NULL,
    "AddedAt" TEXT NOT NULL
);
CREATE TABLE "InvLevelCollections" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_InvLevelCollections" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL
);
CREATE TABLE "InvLevelGroups" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_InvLevelGroups" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Multiplier" INTEGER NOT NULL,
    "CollectionId" INTEGER NULL,
    "Scope" TEXT NOT NULL,
    "LocationId" INTEGER NULL,
    "LocationName" TEXT NOT NULL,
    "IncludeAssets" INTEGER NOT NULL,
    "IncludeIndustryJobs" INTEGER NOT NULL,
    "IncludeMarketBuyOrders" INTEGER NOT NULL,
    "IncludeContractsBuying" INTEGER NOT NULL,
    "IncludeMarketSellOrders" INTEGER NOT NULL,
    "IncludeContractsSelling" INTEGER NOT NULL,
    "PackagedOnly" INTEGER NOT NULL
);
CREATE TABLE "InvLevelItems" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_InvLevelItems" PRIMARY KEY AUTOINCREMENT,
    "GroupId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "TargetQuantity" INTEGER NOT NULL
);
CREATE TABLE "IrcChannels" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IrcChannels" PRIMARY KEY AUTOINCREMENT,
    "ServerId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "AutoJoin" INTEGER NOT NULL,
    "Left" INTEGER NOT NULL,
    "AlertMode" INTEGER NOT NULL,
    "RoomType" INTEGER NOT NULL
);
CREATE TABLE "IrcCommands" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IrcCommands" PRIMARY KEY AUTOINCREMENT,
    "ServerId" INTEGER NOT NULL,
    "Kind" TEXT NOT NULL,
    "Args" TEXT NOT NULL,
    "CreatedUnix" INTEGER NOT NULL,
    "State" INTEGER NOT NULL,
    "Result" TEXT NOT NULL,
    "Error" TEXT NOT NULL
);
CREATE TABLE "IrcLiveStates" (
    "ServerId" INTEGER NOT NULL,
    "Part" TEXT NOT NULL,
    "Version" INTEGER NOT NULL,
    "Json" TEXT NOT NULL,
    CONSTRAINT "PK_IrcLiveStates" PRIMARY KEY ("ServerId", "Part")
);
CREATE TABLE "IrcMessages" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IrcMessages" PRIMARY KEY AUTOINCREMENT,
    "ServerId" INTEGER NOT NULL,
    "Conversation" TEXT NOT NULL,
    "IsChannel" INTEGER NOT NULL,
    "Sender" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "Kind" INTEGER NOT NULL,
    "SentAt" TEXT NOT NULL,
    "IsOutgoing" INTEGER NOT NULL,
    "IsRead" INTEGER NOT NULL,
    "IsAlert" INTEGER NOT NULL,
    "IsMention" INTEGER NOT NULL,
    "DedupeKey" TEXT NOT NULL,
    "MessageId" TEXT NOT NULL,
    "ReplyId" TEXT NOT NULL,
    "PeerName" TEXT NOT NULL,
    "Deleted" INTEGER NOT NULL,
    "DeletedReason" TEXT NOT NULL
);
CREATE TABLE "IrcReactions" (
    "ServerId" INTEGER NOT NULL,
    "Conversation" TEXT NOT NULL,
    "Target" TEXT NOT NULL,
    "Sender" TEXT NOT NULL,
    "Emojis" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    CONSTRAINT "PK_IrcReactions" PRIMARY KEY ("ServerId", "Conversation", "Target", "Sender")
);
CREATE TABLE "IrcServers" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_IrcServers" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Host" TEXT NOT NULL,
    "Port" INTEGER NOT NULL,
    "Tls" INTEGER NOT NULL,
    "Nickname" TEXT NOT NULL,
    "Username" TEXT NOT NULL,
    "RealName" TEXT NOT NULL,
    "LoginKind" INTEGER NOT NULL,
    "Account" TEXT NOT NULL,
    "TrustedCertificate" TEXT NOT NULL,
    "AlertWords" TEXT NOT NULL,
    "AwayMessage" TEXT NOT NULL,
    "OnConnect" TEXT NOT NULL,
    "AutoConnect" INTEGER NOT NULL,
    "StsHost" TEXT NOT NULL,
    "StsPort" INTEGER NOT NULL,
    "StsUntil" TEXT NOT NULL,
    "AvatarUrl" TEXT NOT NULL
);
CREATE TABLE "JabberAccounts" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_JabberAccounts" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Address" TEXT NOT NULL,
    "Host" TEXT NOT NULL,
    "Port" INTEGER NOT NULL,
    "DirectTls" INTEGER NOT NULL,
    "Resource" TEXT NOT NULL,
    "Nickname" TEXT NOT NULL,
    "TrustedCertificate" TEXT NOT NULL,
    "AutoConnect" INTEGER NOT NULL,
    "AlertWords" TEXT NOT NULL,
    "SavedShow" INTEGER NOT NULL,
    "SavedStatus" TEXT NOT NULL
);
CREATE TABLE "JabberCommands" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_JabberCommands" PRIMARY KEY AUTOINCREMENT,
    "AccountId" INTEGER NOT NULL,
    "Kind" TEXT NOT NULL,
    "Args" TEXT NOT NULL,
    "CreatedUnix" INTEGER NOT NULL,
    "State" INTEGER NOT NULL,
    "Result" TEXT NOT NULL,
    "Error" TEXT NOT NULL
);
CREATE TABLE "JabberEmotePacks" (
    "AccountId" INTEGER NOT NULL,
    "PackId" INTEGER NOT NULL,
    "Position" INTEGER NOT NULL,
    CONSTRAINT "PK_JabberEmotePacks" PRIMARY KEY ("AccountId", "PackId")
);
CREATE TABLE "JabberLiveStates" (
    "AccountId" INTEGER NOT NULL,
    "Part" TEXT NOT NULL,
    "Version" INTEGER NOT NULL,
    "Json" TEXT NOT NULL,
    CONSTRAINT "PK_JabberLiveStates" PRIMARY KEY ("AccountId", "Part")
);
CREATE TABLE "JabberMessages" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_JabberMessages" PRIMARY KEY AUTOINCREMENT,
    "AccountId" INTEGER NOT NULL,
    "Conversation" TEXT NOT NULL,
    "IsRoom" INTEGER NOT NULL,
    "Sender" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "SentAt" TEXT NOT NULL,
    "IsOutgoing" INTEGER NOT NULL,
    "IsRead" INTEGER NOT NULL,
    "IsAlert" INTEGER NOT NULL,
    "DedupeKey" TEXT NOT NULL,
    "MessageId" TEXT NOT NULL,
    "IsMention" INTEGER NOT NULL,
    "StanzaId" TEXT NOT NULL,
    "Deleted" INTEGER NOT NULL,
    "DeletedReason" TEXT NOT NULL,
    "ReplyId" TEXT NOT NULL,
    "ReplyQuote" TEXT NOT NULL,
    "OccupantId" TEXT NOT NULL,
    "Markable" INTEGER NOT NULL,
    "SeenByThem" INTEGER NOT NULL
);
CREATE TABLE "JabberReactions" (
    "AccountId" INTEGER NOT NULL,
    "Conversation" TEXT NOT NULL,
    "Target" TEXT NOT NULL,
    "Sender" TEXT NOT NULL,
    "SenderName" TEXT NOT NULL,
    "Emojis" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    CONSTRAINT "PK_JabberReactions" PRIMARY KEY ("AccountId", "Conversation", "Target", "Sender")
);
CREATE TABLE "JabberRooms" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_JabberRooms" PRIMARY KEY AUTOINCREMENT,
    "AccountId" INTEGER NOT NULL,
    "RoomJid" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "Nickname" TEXT NOT NULL,
    "AutoJoin" INTEGER NOT NULL,
    "Left" INTEGER NOT NULL,
    "AlertMode" INTEGER NOT NULL,
    "RoomType" INTEGER NOT NULL,
    "ArchiveResumeFrom" TEXT NOT NULL
);
CREATE TABLE "KillMailAttackers" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_KillMailAttackers" PRIMARY KEY AUTOINCREMENT,
    "KillMailId" INTEGER NOT NULL,
    "CharacterId" INTEGER NULL,
    "CorporationId" INTEGER NULL,
    "AllianceId" INTEGER NULL,
    "FactionId" INTEGER NULL,
    "DamageDone" INTEGER NOT NULL,
    "FinalBlow" INTEGER NOT NULL,
    "SecurityStatus" REAL NOT NULL,
    "ShipTypeId" INTEGER NULL,
    "WeaponTypeId" INTEGER NULL
);
CREATE TABLE "KillMailDetails" (
    "KillMailId" INTEGER NOT NULL CONSTRAINT "PK_KillMailDetails" PRIMARY KEY,
    "KillMailHash" TEXT NOT NULL,
    "KillMailTime" TEXT NOT NULL,
    "SolarSystemId" INTEGER NOT NULL,
    "MoonId" INTEGER NULL,
    "WarId" INTEGER NULL,
    "VictimCharId" INTEGER NOT NULL,
    "VictimCorpId" INTEGER NOT NULL,
    "VictimAllianceId" INTEGER NULL,
    "VictimFactionId" INTEGER NULL,
    "VictimShipTypeId" INTEGER NOT NULL,
    "VictimDamageTaken" INTEGER NOT NULL,
    "VictimPosX" REAL NULL,
    "VictimPosY" REAL NULL,
    "VictimPosZ" REAL NULL
);
CREATE TABLE "KillMailItems" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_KillMailItems" PRIMARY KEY AUTOINCREMENT,
    "KillMailId" INTEGER NOT NULL,
    "Flag" INTEGER NOT NULL,
    "ItemTypeId" INTEGER NOT NULL,
    "QuantityDestroyed" INTEGER NULL,
    "QuantityDropped" INTEGER NULL,
    "Singleton" INTEGER NOT NULL
);
CREATE TABLE "LinkedAccounts" (
    "Source" TEXT NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "MainCharacterId" INTEGER NULL,
    CONSTRAINT "PK_LinkedAccounts" PRIMARY KEY ("Source", "AccountId")
);
CREATE TABLE "LinkedCharacters" (
    "Source" TEXT NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "IsMain" INTEGER NOT NULL,
    "CorporationId" INTEGER NOT NULL,
    "AllianceId" INTEGER NULL,
    "TokenValid" INTEGER NULL,
    CONSTRAINT "PK_LinkedCharacters" PRIMARY KEY ("Source", "CharacterId")
);
CREATE TABLE "LinkedSources" (
    "Source" TEXT NOT NULL CONSTRAINT "PK_LinkedSources" PRIMARY KEY,
    "Label" TEXT NOT NULL,
    "GeneratedAt" TEXT NOT NULL,
    "ImportedAt" TEXT NOT NULL,
    "Accounts" INTEGER NOT NULL,
    "Characters" INTEGER NOT NULL
);
CREATE TABLE "LpCorpValueSnapshots" (
    "CorporationId" INTEGER NOT NULL,
    "Date" TEXT NOT NULL,
    "IskPerLp" REAL NOT NULL,
    "MedianIskPerLp" REAL NOT NULL,
    "ValuedOffers" INTEGER NOT NULL,
    "ComputedAt" TEXT NOT NULL,
    CONSTRAINT "PK_LpCorpValueSnapshots" PRIMARY KEY ("CorporationId", "Date")
);
CREATE TABLE "LpCorpValues" (
    "CorporationId" INTEGER NOT NULL CONSTRAINT "PK_LpCorpValues" PRIMARY KEY,
    "IskPerLp" REAL NOT NULL,
    "MedianIskPerLp" REAL NOT NULL,
    "ValuedOffers" INTEGER NOT NULL,
    "TotalOffers" INTEGER NOT NULL,
    "BestIskPerLp" REAL NOT NULL,
    "BestTypeId" INTEGER NOT NULL,
    "ComputedAt" TEXT NOT NULL
);
CREATE TABLE "ManualJumpBridges" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ManualJumpBridges" PRIMARY KEY AUTOINCREMENT,
    "FromSystemId" INTEGER NOT NULL,
    "ToSystemId" INTEGER NOT NULL,
    "Note" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL
);
CREATE TABLE "MapFactionWarfares" (
    "Bucket" TEXT NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "OwnerFactionId" INTEGER NOT NULL,
    "OccupierFactionId" INTEGER NOT NULL,
    "ContestedState" TEXT NOT NULL,
    "VictoryPoints" INTEGER NOT NULL,
    "VictoryPointsThreshold" INTEGER NOT NULL,
    CONSTRAINT "PK_MapFactionWarfares" PRIMARY KEY ("Bucket", "SystemId")
);
CREATE TABLE "MapIncursions" (
    "Bucket" TEXT NOT NULL,
    "ConstellationId" INTEGER NOT NULL,
    "StagingSystemId" INTEGER NOT NULL,
    "FactionId" INTEGER NOT NULL,
    "State" TEXT NOT NULL,
    "Influence" REAL NOT NULL,
    "HasBoss" INTEGER NOT NULL,
    CONSTRAINT "PK_MapIncursions" PRIMARY KEY ("Bucket", "ConstellationId")
);
CREATE TABLE "MapIndustryIndices" (
    "Bucket" TEXT NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "CostIndex" REAL NOT NULL,
    CONSTRAINT "PK_MapIndustryIndices" PRIMARY KEY ("Bucket", "SystemId", "Activity")
);
CREATE TABLE "MapSovStructures" (
    "Bucket" TEXT NOT NULL,
    "StructureId" INTEGER NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "AllianceId" INTEGER NULL,
    "StructureTypeId" INTEGER NOT NULL,
    "Adm" REAL NULL,
    "VulnerableStart" TEXT NULL,
    "VulnerableEnd" TEXT NULL,
    CONSTRAINT "PK_MapSovStructures" PRIMARY KEY ("Bucket", "StructureId")
);
CREATE TABLE "MapSovereignties" (
    "Bucket" TEXT NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "FactionId" INTEGER NULL,
    "CorporationId" INTEGER NULL,
    "AllianceId" INTEGER NULL,
    CONSTRAINT "PK_MapSovereignties" PRIMARY KEY ("Bucket", "SystemId")
);
CREATE TABLE "MapStatBuckets" (
    "Dataset" TEXT NOT NULL,
    "Bucket" TEXT NOT NULL,
    "StoredAt" TEXT NOT NULL,
    "Source" TEXT NOT NULL,
    "RowCount" INTEGER NOT NULL,
    CONSTRAINT "PK_MapStatBuckets" PRIMARY KEY ("Dataset", "Bucket")
);
CREATE TABLE "MapSystemDailies" (
    "Day" TEXT NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "ShipJumps" INTEGER NOT NULL,
    "ShipKills" INTEGER NOT NULL,
    "PodKills" INTEGER NOT NULL,
    "NpcKills" INTEGER NOT NULL,
    "Hours" INTEGER NOT NULL,
    CONSTRAINT "PK_MapSystemDailies" PRIMARY KEY ("Day", "SystemId")
);
CREATE TABLE "MapSystemJumps" (
    "Bucket" TEXT NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "ShipJumps" INTEGER NOT NULL,
    CONSTRAINT "PK_MapSystemJumps" PRIMARY KEY ("Bucket", "SystemId")
);
CREATE TABLE "MapSystemKills" (
    "Bucket" TEXT NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "ShipKills" INTEGER NOT NULL,
    "PodKills" INTEGER NOT NULL,
    "NpcKills" INTEGER NOT NULL,
    CONSTRAINT "PK_MapSystemKills" PRIMARY KEY ("Bucket", "SystemId")
);
CREATE TABLE "MarketDefaultSettings" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MarketDefaultSettings" PRIMARY KEY,
    "AssetValueConfigId" INTEGER NULL,
    "AssetValuePriceType" TEXT NOT NULL,
    "ManufacturingConfigId" INTEGER NULL,
    "ManufacturingPriceType" TEXT NOT NULL,
    "MissingPriceMarkupPct" TEXT NOT NULL,
    "FilterLowballBuyOrders" INTEGER NOT NULL,
    "LowballBuyOrderThresholdPct" TEXT NOT NULL,
    "PurchaseWhenCheaper" INTEGER NOT NULL,
    "PurchaseThresholdPct" TEXT NOT NULL,
    "ContractAverageDays" INTEGER NOT NULL,
    "ContractCheckEnabled" INTEGER NOT NULL,
    "ContractCheckPct" TEXT NOT NULL,
    "ContractMinCountEnabled" INTEGER NOT NULL,
    "ContractMinCount" INTEGER NOT NULL,
    "IgnoreContractPrices" INTEGER NOT NULL,
    "NetWorthBuildCapEnabled" INTEGER NOT NULL,
    "NetWorthBuildCapPct" TEXT NOT NULL,
    "AcquisitionDays" INTEGER NOT NULL
);
CREATE TABLE "MarketHistoryFetches" (
    "RegionId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "FetchedAt" TEXT NOT NULL,
    "HadData" INTEGER NOT NULL,
    CONSTRAINT "PK_MarketHistoryFetches" PRIMARY KEY ("RegionId", "TypeId")
);
CREATE TABLE "MarketItemPrices" (
    "ConfigId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "BuyPrice" REAL NOT NULL,
    "SellPrice" REAL NOT NULL,
    "Midpoint" REAL NOT NULL,
    "FetchedAt" TEXT NOT NULL,
    "FromMarketData" INTEGER NOT NULL,
    CONSTRAINT "PK_MarketItemPrices" PRIMARY KEY ("ConfigId", "TypeId")
);
CREATE TABLE "MarketLevelCollections" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MarketLevelCollections" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL
);
CREATE TABLE "MarketLevelGroups" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MarketLevelGroups" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "CollectionId" INTEGER NULL,
    "StationId" INTEGER NOT NULL,
    "StationName" TEXT NOT NULL,
    "MarketSourceId" INTEGER NULL,
    "MaxPriceOverPct" REAL NULL,
    "Multiplier" INTEGER NOT NULL
);
CREATE TABLE "MarketLevelItems" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MarketLevelItems" PRIMARY KEY AUTOINCREMENT,
    "GroupId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "TargetQuantity" INTEGER NOT NULL
);
CREATE TABLE "MarketOrderSightings" (
    "OrderId" INTEGER NOT NULL CONSTRAINT "PK_MarketOrderSightings" PRIMARY KEY,
    "FirstSeenAt" TEXT NOT NULL,
    "LastSeenAt" TEXT NOT NULL
);
CREATE TABLE "MarketPricingConfigs" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MarketPricingConfigs" PRIMARY KEY AUTOINCREMENT,
    "Method" TEXT NOT NULL,
    "LocationName" TEXT NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "PriceType" TEXT NOT NULL,
    "AuthCharId" INTEGER NULL,
    "IsEnabled" INTEGER NOT NULL,
    "SortOrder" INTEGER NOT NULL,
    "LastRefreshed" TEXT NULL,
    "LastStatus" TEXT NOT NULL,
    "StationFilter" INTEGER NULL,
    "UsePercentileFilter" INTEGER NOT NULL,
    "PercentilePercent" REAL NOT NULL
);
CREATE TABLE "MarketRawOrders" (
    "ConfigId" INTEGER NOT NULL,
    "OrderId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "IsBuyOrder" INTEGER NOT NULL,
    "Price" REAL NOT NULL,
    "VolumeRemain" INTEGER NOT NULL,
    "VolumeTotal" INTEGER NOT NULL,
    "MinVolume" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "SystemId" INTEGER NOT NULL,
    "Range" TEXT NOT NULL,
    "Issued" TEXT NOT NULL,
    "Duration" INTEGER NOT NULL,
    "FetchedAt" TEXT NOT NULL,
    CONSTRAINT "PK_MarketRawOrders" PRIMARY KEY ("ConfigId", "OrderId")
);
CREATE TABLE "MarketTypeHistories" (
    "RegionId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Date" TEXT NOT NULL,
    "Average" REAL NOT NULL,
    "Highest" REAL NOT NULL,
    "Lowest" REAL NOT NULL,
    "Volume" INTEGER NOT NULL,
    "OrderCount" INTEGER NOT NULL,
    CONSTRAINT "PK_MarketTypeHistories" PRIMARY KEY ("RegionId", "TypeId", "Date")
);
CREATE TABLE "MumbleDirectMessages" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MumbleDirectMessages" PRIMARY KEY AUTOINCREMENT,
    "ServerId" INTEGER NOT NULL,
    "Sender" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "SentAt" TEXT NOT NULL,
    "PeerKey" TEXT NOT NULL,
    "PeerName" TEXT NOT NULL,
    "IsOutgoing" INTEGER NOT NULL,
    "IsRead" INTEGER NOT NULL,
    "IsAlert" INTEGER NOT NULL
);
CREATE TABLE "MumbleServers" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MumbleServers" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Host" TEXT NOT NULL,
    "Port" INTEGER NOT NULL,
    "Username" TEXT NOT NULL,
    "Tokens" TEXT NOT NULL,
    "TrustedCertificate" TEXT NOT NULL,
    "AutoConnect" INTEGER NOT NULL,
    "WhisperKey" INTEGER NOT NULL,
    "ShoutKey" INTEGER NOT NULL,
    "MuteKey" INTEGER NOT NULL,
    "DeafenKey" INTEGER NOT NULL,
    "PickKey" INTEGER NOT NULL,
    "PickLinks" INTEGER NOT NULL,
    "PickSubchannels" INTEGER NOT NULL,
    "TalkTargets" TEXT NOT NULL,
    "SelfMuted" INTEGER NOT NULL,
    "SelfDeafened" INTEGER NOT NULL,
    "LastChannel" TEXT NOT NULL,
    "VoiceActivated" INTEGER NOT NULL
);
CREATE TABLE "MumbleUserVolumes" (
    "ServerId" INTEGER NOT NULL,
    "UserKey" TEXT NOT NULL,
    "Volume" REAL NOT NULL,
    "LocalMute" INTEGER NOT NULL,
    "IgnoreText" INTEGER NOT NULL,
    CONSTRAINT "PK_MumbleUserVolumes" PRIMARY KEY ("ServerId", "UserKey")
);
CREATE TABLE "NameLookupMisses" (
    "Name" TEXT NOT NULL CONSTRAINT "PK_NameLookupMisses" PRIMARY KEY,
    "CheckedAt" TEXT NOT NULL
);
CREATE TABLE "NetWorthSnapshots" (
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "Date" TEXT NOT NULL,
    "AssetValue" REAL NOT NULL,
    "IndustryJobValue" REAL NOT NULL,
    "WalletBalance" REAL NOT NULL,
    "SellOrderValue" REAL NOT NULL,
    "BuyOrderEscrow" REAL NOT NULL,
    "ContractCollateral" REAL NOT NULL,
    "ContractValue" REAL NOT NULL,
    "Total" REAL NOT NULL,
    "ComputedAt" TEXT NOT NULL,
    CONSTRAINT "PK_NetWorthSnapshots" PRIMARY KEY ("OwnerId", "OwnerType", "Date")
);
CREATE TABLE "OrderLabels" (
    "OrderId" INTEGER NOT NULL,
    "Label" TEXT NOT NULL,
    CONSTRAINT "PK_OrderLabels" PRIMARY KEY ("OrderId", "Label")
);
CREATE TABLE "PiColonyMovements" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_PiColonyMovements" PRIMARY KEY AUTOINCREMENT,
    "CharacterId" INTEGER NOT NULL,
    "PlanetId" INTEGER NOT NULL,
    "FromUpdate" TEXT NOT NULL,
    "ToUpdate" TEXT NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Removed" INTEGER NOT NULL,
    "Added" INTEGER NOT NULL
);
CREATE TABLE "PiPlanetTaxRates" (
    "PlanetId" INTEGER NOT NULL CONSTRAINT "PK_PiPlanetTaxRates" PRIMARY KEY,
    "Rate" REAL NOT NULL,
    "LearnedAt" TEXT NOT NULL,
    "JournalId" INTEGER NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "Source" TEXT NOT NULL,
    "Units" INTEGER NOT NULL
);
CREATE TABLE "PriceHistoryRegions" (
    "RegionId" INTEGER NOT NULL CONSTRAINT "PK_PriceHistoryRegions" PRIMARY KEY,
    "RegionName" TEXT NOT NULL
);
CREATE TABLE "PriceOverrides" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_PriceOverrides" PRIMARY KEY,
    "TypeName" TEXT NOT NULL,
    "BuildCost" TEXT NULL,
    "MarketValue" TEXT NULL,
    "ContractValue" TEXT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "ReprocessingValues" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_ReprocessingValues" PRIMARY KEY,
    "Value" REAL NOT NULL
);
CREATE TABLE "SaleExclusions" (
    "Kind" TEXT NOT NULL,
    "SaleId" INTEGER NOT NULL,
    "MarkedAt" TEXT NOT NULL,
    CONSTRAINT "PK_SaleExclusions" PRIMARY KEY ("Kind", "SaleId")
);
CREATE TABLE "SaleLabels" (
    "Kind" TEXT NOT NULL,
    "SaleId" INTEGER NOT NULL,
    "Label" TEXT NOT NULL,
    CONSTRAINT "PK_SaleLabels" PRIMARY KEY ("Kind", "SaleId", "Label")
);
CREATE TABLE "SalePostingItems" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SalePostingItems" PRIMARY KEY AUTOINCREMENT,
    "SectionId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "NameOverride" TEXT NULL,
    "NamePrefix" TEXT NULL,
    "InStockOverride" INTEGER NULL,
    "InBuildOverride" INTEGER NULL,
    "ReservedOverride" INTEGER NULL,
    "Color" TEXT NOT NULL
);
CREATE TABLE "SalePostingLocations" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SalePostingLocations" PRIMARY KEY AUTOINCREMENT,
    "PostingId" INTEGER NOT NULL,
    "Ordinal" INTEGER NOT NULL,
    "StationId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "Flag" TEXT NOT NULL,
    "ContainerId" INTEGER NOT NULL,
    "Path" TEXT NOT NULL,
    "Title" TEXT NOT NULL
);
CREATE TABLE "SalePostingPosts" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SalePostingPosts" PRIMARY KEY AUTOINCREMENT,
    "PostingId" INTEGER NOT NULL,
    "Ordinal" INTEGER NOT NULL,
    "PostType" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "StaticContent" TEXT NULL,
    "Header" TEXT NOT NULL,
    "Footer" TEXT NOT NULL,
    "HeaderColor" TEXT NOT NULL,
    "FooterColor" TEXT NOT NULL
);
CREATE TABLE "SalePostingSections" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SalePostingSections" PRIMARY KEY AUTOINCREMENT,
    "PostingId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Prefix" TEXT NOT NULL,
    "OverrideScope" INTEGER NOT NULL,
    "Scope" TEXT NOT NULL,
    "LocationId" INTEGER NULL,
    "LocationName" TEXT NOT NULL,
    "OverridePricing" INTEGER NOT NULL,
    "PricingBasis" TEXT NOT NULL,
    "PricePercent" REAL NOT NULL,
    "MarketStationId" INTEGER NULL,
    "MarketStationName" TEXT NOT NULL,
    "MarketPriceType" TEXT NOT NULL,
    "OverrideOnlyPackaged" INTEGER NOT NULL,
    "OnlyPackaged" INTEGER NOT NULL,
    "Color" TEXT NOT NULL,
    "HeaderColor" TEXT NOT NULL,
    "RowColor" TEXT NOT NULL
);
CREATE TABLE "SalePostings" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SalePostings" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Scope" TEXT NOT NULL,
    "LocationId" INTEGER NULL,
    "LocationName" TEXT NOT NULL,
    "PricingBasis" TEXT NOT NULL,
    "PricePercent" REAL NOT NULL,
    "MarketStationId" INTEGER NULL,
    "MarketStationName" TEXT NOT NULL,
    "MarketPriceType" TEXT NOT NULL,
    "ShowInStock" INTEGER NOT NULL,
    "ShowInBuild" INTEGER NOT NULL,
    "ShowReserved" INTEGER NOT NULL,
    "IncludeCompletionDate" INTEGER NOT NULL,
    "OnlyPackaged" INTEGER NOT NULL,
    "ColorByState" INTEGER NOT NULL,
    "ColorInStock" TEXT NOT NULL,
    "ColorInBuild" TEXT NOT NULL,
    "ColorNone" TEXT NOT NULL,
    "ShowNeed" INTEGER NOT NULL
);
CREATE TABLE "SavedBattles" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SavedBattles" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Definition" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "SavedFits" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SavedFits" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "ShipTypeId" INTEGER NOT NULL,
    "Eft" TEXT NOT NULL,
    "State" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "ScheduledTasks" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ScheduledTasks" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Enabled" INTEGER NOT NULL,
    "Kind" TEXT NOT NULL,
    "IntervalMinutes" INTEGER NOT NULL,
    "DaysOfWeek" INTEGER NOT NULL,
    "TimeOfDayMinutes" INTEGER NOT NULL,
    "DayOfMonth" INTEGER NOT NULL,
    "MonthOfYear" INTEGER NOT NULL,
    "SkipIfMissed" INTEGER NOT NULL,
    "TaskType" TEXT NOT NULL,
    "Config" TEXT NOT NULL,
    "LastRunUtc" TEXT NULL,
    "LastResult" TEXT NOT NULL
);
CREATE TABLE "SdeAccountingEntryTypes" (
    "EntryTypeId" INTEGER NOT NULL CONSTRAINT "PK_SdeAccountingEntryTypes" PRIMARY KEY,
    "InternalName" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "JournalMessage" TEXT NOT NULL
);
CREATE TABLE "SdeAgentTypes" (
    "AgentTypeId" INTEGER NOT NULL CONSTRAINT "PK_SdeAgentTypes" PRIMARY KEY,
    "Name" TEXT NOT NULL
);
CREATE TABLE "SdeAgents" (
    "AgentId" INTEGER NOT NULL CONSTRAINT "PK_SdeAgents" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "CorporationId" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "AgentTypeId" INTEGER NOT NULL,
    "DivisionId" INTEGER NOT NULL,
    "Level" INTEGER NOT NULL,
    "IsLocator" INTEGER NOT NULL
);
CREATE TABLE "SdeBlueprintMaterials" (
    "TypeId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "MaterialTypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    CONSTRAINT "PK_SdeBlueprintMaterials" PRIMARY KEY ("TypeId", "Activity", "MaterialTypeId")
);
CREATE TABLE "SdeBlueprintProducts" (
    "TypeId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "ProductTypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "Probability" REAL NOT NULL,
    CONSTRAINT "PK_SdeBlueprintProducts" PRIMARY KEY ("TypeId", "Activity", "ProductTypeId")
);
CREATE TABLE "SdeBlueprintSkills" (
    "TypeId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "SkillTypeId" INTEGER NOT NULL,
    "Level" INTEGER NOT NULL,
    CONSTRAINT "PK_SdeBlueprintSkills" PRIMARY KEY ("TypeId", "Activity", "SkillTypeId")
);
CREATE TABLE "SdeBlueprints" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_SdeBlueprints" PRIMARY KEY,
    "MaxProductionLimit" INTEGER NOT NULL
);
CREATE TABLE "SdeBuildInfos" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SdeBuildInfos" PRIMARY KEY,
    "BuildNumber" INTEGER NOT NULL,
    "ReleaseDate" TEXT NOT NULL,
    "ImportedAt" TEXT NOT NULL
);
CREATE TABLE "SdeCategories" (
    "CategoryId" INTEGER NOT NULL CONSTRAINT "PK_SdeCategories" PRIMARY KEY,
    "IconId" INTEGER NULL,
    "Name" TEXT NOT NULL,
    "Published" INTEGER NOT NULL
);
CREATE TABLE "SdeCelestials" (
    "ItemId" INTEGER NOT NULL CONSTRAINT "PK_SdeCelestials" PRIMARY KEY,
    "SolarSystemId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "Kind" INTEGER NOT NULL,
    "X" REAL NOT NULL,
    "Y" REAL NOT NULL,
    "Z" REAL NOT NULL,
    "Name" TEXT NOT NULL,
    "OrbitId" INTEGER NULL,
    "Radius" REAL NULL,
    "Attributes" TEXT NULL,
    "Statistics" TEXT NULL,
    "MoonIds" TEXT NULL,
    "AsteroidBeltIds" TEXT NULL,
    "NpcStationIds" TEXT NULL
);
CREATE TABLE "SdeCertificateRecommendations" (
    "CertificateId" INTEGER NOT NULL,
    "ShipTypeId" INTEGER NOT NULL,
    CONSTRAINT "PK_SdeCertificateRecommendations" PRIMARY KEY ("CertificateId", "ShipTypeId")
);
CREATE TABLE "SdeCertificateSkills" (
    "CertificateId" INTEGER NOT NULL,
    "SkillTypeId" INTEGER NOT NULL,
    "Basic" INTEGER NOT NULL,
    "Standard" INTEGER NOT NULL,
    "Improved" INTEGER NOT NULL,
    "Advanced" INTEGER NOT NULL,
    "Elite" INTEGER NOT NULL,
    CONSTRAINT "PK_SdeCertificateSkills" PRIMARY KEY ("CertificateId", "SkillTypeId")
);
CREATE TABLE "SdeCertificates" (
    "CertificateId" INTEGER NOT NULL CONSTRAINT "PK_SdeCertificates" PRIMARY KEY,
    "GroupId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL
);
CREATE TABLE "SdeCompressibleTypes" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_SdeCompressibleTypes" PRIMARY KEY,
    "CompressedTypeId" INTEGER NOT NULL
);
CREATE TABLE "SdeConstellations" (
    "ConstellationId" INTEGER NOT NULL CONSTRAINT "PK_SdeConstellations" PRIMARY KEY,
    "RegionId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "IsWormhole" INTEGER NOT NULL,
    "WormholeClassId" INTEGER NULL,
    "X" REAL NOT NULL,
    "Y" REAL NOT NULL,
    "Z" REAL NOT NULL
);
CREATE TABLE "SdeCorpDivisions" (
    "DivisionId" INTEGER NOT NULL CONSTRAINT "PK_SdeCorpDivisions" PRIMARY KEY,
    "Name" TEXT NOT NULL
);
CREATE TABLE "SdeDbuffModifiers" (
    "DbuffId" INTEGER NOT NULL,
    "Ordinal" INTEGER NOT NULL,
    "Kind" TEXT NOT NULL,
    "AttributeId" INTEGER NOT NULL,
    "GroupId" INTEGER NULL,
    "SkillTypeId" INTEGER NULL,
    CONSTRAINT "PK_SdeDbuffModifiers" PRIMARY KEY ("DbuffId", "Ordinal")
);
CREATE TABLE "SdeDbuffs" (
    "DbuffId" INTEGER NOT NULL CONSTRAINT "PK_SdeDbuffs" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "AggregateMode" TEXT NOT NULL,
    "Operation" TEXT NOT NULL,
    "ShowInUi" TEXT NOT NULL
);
CREATE TABLE "SdeDogmaAttributeCategories" (
    "CategoryId" INTEGER NOT NULL CONSTRAINT "PK_SdeDogmaAttributeCategories" PRIMARY KEY,
    "Name" TEXT NOT NULL
);
CREATE TABLE "SdeDogmaAttributes" (
    "AttributeId" INTEGER NOT NULL CONSTRAINT "PK_SdeDogmaAttributes" PRIMARY KEY,
    "Description" TEXT NOT NULL,
    "IconId" INTEGER NULL,
    "MinAttributeId" INTEGER NULL,
    "MaxAttributeId" INTEGER NULL,
    "TooltipTitle" TEXT NOT NULL,
    "TooltipDescription" TEXT NOT NULL,
    "DataType" INTEGER NULL,
    "DisplayWhenZero" INTEGER NOT NULL,
    "ChargeRechargeTimeId" INTEGER NULL,
    "Name" TEXT NOT NULL,
    "DisplayName" TEXT NOT NULL,
    "CategoryId" INTEGER NULL,
    "DefaultValue" REAL NOT NULL,
    "HighIsGood" INTEGER NOT NULL,
    "Stackable" INTEGER NOT NULL,
    "UnitId" INTEGER NULL,
    "Published" INTEGER NOT NULL
);
CREATE TABLE "SdeDogmaEffectModifiers" (
    "EffectId" INTEGER NOT NULL,
    "Ordinal" INTEGER NOT NULL,
    "Func" TEXT NOT NULL,
    "Domain" TEXT NOT NULL,
    "Operation" INTEGER NULL,
    "ModifiedAttributeId" INTEGER NULL,
    "ModifyingAttributeId" INTEGER NULL,
    "GroupId" INTEGER NULL,
    "SkillTypeId" INTEGER NULL,
    "StoppedEffectId" INTEGER NULL,
    CONSTRAINT "PK_SdeDogmaEffectModifiers" PRIMARY KEY ("EffectId", "Ordinal")
);
CREATE TABLE "SdeDogmaEffects" (
    "EffectId" INTEGER NOT NULL CONSTRAINT "PK_SdeDogmaEffects" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "DisplayName" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "IsOffensive" INTEGER NOT NULL,
    "IsAssistance" INTEGER NOT NULL,
    "Published" INTEGER NOT NULL,
    "EffectCategory" INTEGER NOT NULL,
    "IsWarpSafe" INTEGER NOT NULL,
    "DisallowAutoRepeat" INTEGER NOT NULL,
    "DurationAttributeId" INTEGER NULL,
    "DischargeAttributeId" INTEGER NULL,
    "RangeAttributeId" INTEGER NULL,
    "FalloffAttributeId" INTEGER NULL,
    "TrackingSpeedAttributeId" INTEGER NULL,
    "ResistanceAttributeId" INTEGER NULL,
    "FittingUsageChanceAttributeId" INTEGER NULL
);
CREATE TABLE "SdeDogmaUnits" (
    "UnitId" INTEGER NOT NULL CONSTRAINT "PK_SdeDogmaUnits" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "DisplayName" TEXT NOT NULL
);
CREATE TABLE "SdeFactions" (
    "FactionId" INTEGER NOT NULL CONSTRAINT "PK_SdeFactions" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "CorporationId" INTEGER NULL,
    "MilitiaCorporationId" INTEGER NULL,
    "SolarSystemId" INTEGER NULL,
    "IconId" INTEGER NULL,
    "ShortDescription" TEXT NOT NULL,
    "SizeFactor" REAL NOT NULL,
    "UniqueName" INTEGER NOT NULL
);
CREATE TABLE "SdeFighterAbilities" (
    "AbilityId" INTEGER NOT NULL CONSTRAINT "PK_SdeFighterAbilities" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "Tooltip" TEXT NOT NULL,
    "TargetMode" TEXT NOT NULL,
    "IconId" INTEGER NULL,
    "DisallowInHighSec" INTEGER NOT NULL,
    "DisallowInLowSec" INTEGER NOT NULL
);
CREATE TABLE "SdeFighterTypeAbilities" (
    "TypeId" INTEGER NOT NULL,
    "Slot" INTEGER NOT NULL,
    "AbilityId" INTEGER NOT NULL,
    "CooldownSeconds" REAL NULL,
    "ChargeCount" INTEGER NULL,
    "RearmSeconds" REAL NULL,
    CONSTRAINT "PK_SdeFighterTypeAbilities" PRIMARY KEY ("TypeId", "Slot")
);
CREATE TABLE "SdeGraphics" (
    "GraphicId" INTEGER NOT NULL CONSTRAINT "PK_SdeGraphics" PRIMARY KEY,
    "GraphicFile" TEXT NULL
);
CREATE TABLE "SdeGroups" (
    "GroupId" INTEGER NOT NULL CONSTRAINT "PK_SdeGroups" PRIMARY KEY,
    "CategoryId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Published" INTEGER NOT NULL,
    "Anchorable" INTEGER NOT NULL,
    "Anchored" INTEGER NOT NULL,
    "IconId" INTEGER NULL,
    "FittableNonSingleton" INTEGER NOT NULL,
    "UseBasePrice" INTEGER NOT NULL
);
CREATE TABLE "SdeIcons" (
    "IconId" INTEGER NOT NULL CONSTRAINT "PK_SdeIcons" PRIMARY KEY,
    "IconFile" TEXT NOT NULL
);
CREATE TABLE "SdeIndustryModifierSources" (
    "TypeId" INTEGER NOT NULL,
    "Activity" TEXT NOT NULL,
    "BonusKind" TEXT NOT NULL,
    "DogmaAttributeId" INTEGER NOT NULL,
    "FilterId" INTEGER NULL,
    CONSTRAINT "PK_SdeIndustryModifierSources" PRIMARY KEY ("TypeId", "Activity", "BonusKind", "DogmaAttributeId")
);
CREATE TABLE "SdeMarketGroups" (
    "MarketGroupId" INTEGER NOT NULL CONSTRAINT "PK_SdeMarketGroups" PRIMARY KEY,
    "ParentGroupId" INTEGER NULL,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "IconId" INTEGER NULL,
    "HasTypes" INTEGER NOT NULL
);
CREATE TABLE "SdeMetaGroups" (
    "MetaGroupId" INTEGER NOT NULL CONSTRAINT "PK_SdeMetaGroups" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "IconId" INTEGER NULL,
    "IconSuffix" TEXT NOT NULL,
    "ColorHex" TEXT NOT NULL
);
CREATE TABLE "SdeNames" (
    "Kind" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "Lang" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    CONSTRAINT "PK_SdeNames" PRIMARY KEY ("Kind", "Id", "Lang")
);
CREATE TABLE "SdeNpcCorporations" (
    "CorporationId" INTEGER NOT NULL CONSTRAINT "PK_SdeNpcCorporations" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "FactionId" INTEGER NULL,
    "StationId" INTEGER NULL,
    "SolarSystemId" INTEGER NULL,
    "Ticker" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "CeoId" INTEGER NULL,
    "TaxRate" REAL NOT NULL,
    "Size" TEXT NOT NULL,
    "Extent" TEXT NOT NULL,
    "MemberLimit" INTEGER NULL,
    "MinSecurity" REAL NOT NULL,
    "MinimumJoinStanding" INTEGER NULL,
    "EnemyId" INTEGER NULL,
    "FriendId" INTEGER NULL,
    "RaceId" INTEGER NULL,
    "IconId" INTEGER NULL,
    "MainActivityId" INTEGER NULL,
    "SecondaryActivityId" INTEGER NULL,
    "Deleted" INTEGER NOT NULL
);
CREATE TABLE "SdePlanetResources" (
    "PlanetId" INTEGER NOT NULL CONSTRAINT "PK_SdePlanetResources" PRIMARY KEY,
    "Power" INTEGER NOT NULL,
    "Workforce" INTEGER NOT NULL,
    "ReagentPerCycle" INTEGER NOT NULL,
    "ReagentCycleTime" INTEGER NOT NULL,
    "SecuredCapacity" INTEGER NOT NULL
);
CREATE TABLE "SdePlanetSchematicPins" (
    "SchematicId" INTEGER NOT NULL,
    "PinTypeId" INTEGER NOT NULL,
    CONSTRAINT "PK_SdePlanetSchematicPins" PRIMARY KEY ("SchematicId", "PinTypeId")
);
CREATE TABLE "SdePlanetSchematicTypes" (
    "SchematicId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "IsInput" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    CONSTRAINT "PK_SdePlanetSchematicTypes" PRIMARY KEY ("SchematicId", "TypeId")
);
CREATE TABLE "SdePlanetSchematics" (
    "SchematicId" INTEGER NOT NULL CONSTRAINT "PK_SdePlanetSchematics" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "CycleTime" INTEGER NOT NULL
);
CREATE TABLE "SdePlanetTypeResources" (
    "PlanetTypeId" INTEGER NOT NULL,
    "ResourceTypeId" INTEGER NOT NULL,
    "PlanetType" TEXT NOT NULL,
    CONSTRAINT "PK_SdePlanetTypeResources" PRIMARY KEY ("PlanetTypeId", "ResourceTypeId")
);
CREATE TABLE "SdeRaces" (
    "RaceId" INTEGER NOT NULL CONSTRAINT "PK_SdeRaces" PRIMARY KEY,
    "IconId" INTEGER NULL,
    "ShipTypeId" INTEGER NULL,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL
);
CREATE TABLE "SdeRegions" (
    "RegionId" INTEGER NOT NULL CONSTRAINT "PK_SdeRegions" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "FactionId" INTEGER NULL,
    "IsWormhole" INTEGER NOT NULL,
    "Description" TEXT NOT NULL,
    "NebulaId" INTEGER NULL,
    "WormholeClassId" INTEGER NULL,
    "X" REAL NOT NULL,
    "Y" REAL NOT NULL,
    "Z" REAL NOT NULL
);
CREATE TABLE "SdeSkinLicenses" (
    "LicenseTypeId" INTEGER NOT NULL CONSTRAINT "PK_SdeSkinLicenses" PRIMARY KEY,
    "SkinId" INTEGER NOT NULL,
    "Duration" INTEGER NOT NULL
);
CREATE TABLE "SdeSkinTypes" (
    "SkinId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    CONSTRAINT "PK_SdeSkinTypes" PRIMARY KEY ("SkinId", "TypeId")
);
CREATE TABLE "SdeSkins" (
    "SkinId" INTEGER NOT NULL CONSTRAINT "PK_SdeSkins" PRIMARY KEY,
    "InternalName" TEXT NOT NULL,
    "SkinMaterialId" INTEGER NULL,
    "VisibleTranquility" INTEGER NOT NULL
);
CREATE TABLE "SdeSolarSystems" (
    "SolarSystemId" INTEGER NOT NULL CONSTRAINT "PK_SdeSolarSystems" PRIMARY KEY,
    "ConstellationId" INTEGER NOT NULL,
    "RegionId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Security" REAL NOT NULL,
    "FactionId" INTEGER NULL,
    "IsWormhole" INTEGER NOT NULL,
    "X" REAL NOT NULL,
    "Y" REAL NOT NULL,
    "Z" REAL NOT NULL,
    "X2D" REAL NULL,
    "Y2D" REAL NULL,
    "SecurityClass" TEXT NOT NULL,
    "WormholeClassId" INTEGER NULL,
    "Border" INTEGER NOT NULL,
    "Corridor" INTEGER NOT NULL,
    "Fringe" INTEGER NOT NULL,
    "Hub" INTEGER NOT NULL,
    "International" INTEGER NOT NULL,
    "Regional" INTEGER NOT NULL,
    "Luminosity" REAL NOT NULL,
    "VisualEffect" TEXT NOT NULL,
    "StarId" INTEGER NULL,
    "Radius" REAL NOT NULL
);
CREATE TABLE "SdeStargates" (
    "StargateId" INTEGER NOT NULL CONSTRAINT "PK_SdeStargates" PRIMARY KEY,
    "SolarSystemId" INTEGER NOT NULL,
    "DestinationStargateId" INTEGER NOT NULL
);
CREATE TABLE "SdeStationOperationServices" (
    "OperationId" INTEGER NOT NULL,
    "ServiceId" INTEGER NOT NULL,
    CONSTRAINT "PK_SdeStationOperationServices" PRIMARY KEY ("OperationId", "ServiceId")
);
CREATE TABLE "SdeStationOperations" (
    "OperationId" INTEGER NOT NULL CONSTRAINT "PK_SdeStationOperations" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "ActivityId" INTEGER NULL,
    "Description" TEXT NOT NULL,
    "ManufacturingFactor" REAL NOT NULL,
    "ResearchFactor" REAL NOT NULL,
    "Ratio" REAL NOT NULL,
    "Border" REAL NOT NULL,
    "Corridor" REAL NOT NULL,
    "Fringe" REAL NOT NULL,
    "Hub" REAL NOT NULL
);
CREATE TABLE "SdeStationServices" (
    "ServiceId" INTEGER NOT NULL CONSTRAINT "PK_SdeStationServices" PRIMARY KEY,
    "Name" TEXT NOT NULL
);
CREATE TABLE "SdeStations" (
    "StationId" INTEGER NOT NULL CONSTRAINT "PK_SdeStations" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "SolarSystemId" INTEGER NOT NULL,
    "ConstellationId" INTEGER NOT NULL,
    "RegionId" INTEGER NOT NULL,
    "CorporationId" INTEGER NULL,
    "StationTypeId" INTEGER NULL,
    "Security" REAL NOT NULL,
    "ReprocessingEfficiency" REAL NOT NULL,
    "ReprocessingTax" REAL NOT NULL,
    "OperationId" INTEGER NULL,
    "CelestialIndex" INTEGER NULL,
    "OrbitId" INTEGER NULL,
    "OrbitIndex" INTEGER NULL,
    "ReprocessingHangarFlag" INTEGER NULL,
    "UseOperationName" INTEGER NOT NULL,
    "X" REAL NOT NULL,
    "Y" REAL NOT NULL,
    "Z" REAL NOT NULL
);
CREATE TABLE "SdeTexts" (
    "Kind" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "Lang" TEXT NOT NULL,
    "Text" TEXT NOT NULL,
    CONSTRAINT "PK_SdeTexts" PRIMARY KEY ("Kind", "Id", "Lang")
);
CREATE TABLE "SdeTypeDogmaAttributes" (
    "TypeId" INTEGER NOT NULL,
    "AttributeId" INTEGER NOT NULL,
    "Value" REAL NOT NULL,
    CONSTRAINT "PK_SdeTypeDogmaAttributes" PRIMARY KEY ("TypeId", "AttributeId")
);
CREATE TABLE "SdeTypeDogmaEffects" (
    "TypeId" INTEGER NOT NULL,
    "EffectId" INTEGER NOT NULL,
    "IsDefault" INTEGER NOT NULL,
    CONSTRAINT "PK_SdeTypeDogmaEffects" PRIMARY KEY ("TypeId", "EffectId")
);
CREATE TABLE "SdeTypeMaterials" (
    "TypeId" INTEGER NOT NULL,
    "MaterialTypeId" INTEGER NOT NULL,
    "Quantity" INTEGER NOT NULL,
    CONSTRAINT "PK_SdeTypeMaterials" PRIMARY KEY ("TypeId", "MaterialTypeId")
);
CREATE TABLE "SdeTypes" (
    "TypeId" INTEGER NOT NULL CONSTRAINT "PK_SdeTypes" PRIMARY KEY,
    "GroupId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "Volume" REAL NOT NULL,
    "PackagedVolume" REAL NOT NULL,
    "MetaLevel" INTEGER NULL,
    "TechLevel" INTEGER NULL,
    "IsRepackable" INTEGER NOT NULL,
    "IsDynamicType" INTEGER NOT NULL,
    "Radius" REAL NOT NULL,
    "VariationParentTypeId" INTEGER NULL,
    "SoundId" INTEGER NULL,
    "ShipTreeGroupId" INTEGER NULL,
    "Mass" REAL NOT NULL,
    "Capacity" REAL NOT NULL,
    "PortionSize" INTEGER NOT NULL,
    "BasePrice" REAL NULL,
    "MarketGroupId" INTEGER NULL,
    "IconId" INTEGER NULL,
    "GraphicId" INTEGER NULL,
    "FactionId" INTEGER NULL,
    "RaceId" INTEGER NULL,
    "MetaGroupId" INTEGER NULL,
    "Published" INTEGER NOT NULL
);
CREATE TABLE "ServiceRates" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ServiceRates" PRIMARY KEY AUTOINCREMENT,
    "Kind" TEXT NOT NULL,
    "Provider" TEXT NOT NULL,
    "Model" TEXT NOT NULL,
    "InputPerUnit" TEXT NOT NULL,
    "OutputPerUnit" TEXT NOT NULL,
    "CacheReadPerUnit" TEXT NOT NULL,
    "CacheWritePerUnit" TEXT NOT NULL,
    "Notes" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "ServiceUsage" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ServiceUsage" PRIMARY KEY AUTOINCREMENT,
    "OccurredAt" TEXT NOT NULL,
    "InteractionId" INTEGER NULL,
    "Kind" TEXT NOT NULL,
    "Provider" TEXT NOT NULL,
    "Model" TEXT NOT NULL,
    "IsLocal" INTEGER NOT NULL,
    "UnitKind" TEXT NOT NULL,
    "InputUnits" INTEGER NOT NULL,
    "OutputUnits" INTEGER NOT NULL,
    "CacheReadUnits" INTEGER NOT NULL,
    "CacheWriteUnits" INTEGER NOT NULL,
    "UnitsAreEstimated" INTEGER NOT NULL,
    "DurationMs" INTEGER NOT NULL,
    "Error" TEXT NOT NULL
);
CREATE TABLE "SlackWebhooks" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SlackWebhooks" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Url" TEXT NOT NULL
);
CREATE TABLE "StandingBuyOrders" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_StandingBuyOrders" PRIMARY KEY AUTOINCREMENT,
    "TypeId" INTEGER NOT NULL,
    "TypeName" TEXT NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "LocationName" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL
);
CREATE TABLE "StoreMails" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_StoreMails" PRIMARY KEY AUTOINCREMENT,
    "StoreId" INTEGER NOT NULL,
    "Direction" TEXT NOT NULL,
    "MailId" INTEGER NOT NULL,
    "PartyId" INTEGER NOT NULL,
    "PartyName" TEXT NOT NULL,
    "Subject" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "Command" TEXT NOT NULL,
    "Outcome" TEXT NOT NULL,
    "Detail" TEXT NOT NULL,
    "OrderRef" TEXT NOT NULL,
    "At" TEXT NOT NULL
);
CREATE TABLE "StorePostings" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_StorePostings" PRIMARY KEY AUTOINCREMENT,
    "StoreId" INTEGER NOT NULL,
    "PostingId" INTEGER NOT NULL,
    "Ordinal" INTEGER NOT NULL,
    "Side" TEXT NOT NULL,
    "Title" TEXT NOT NULL,
    "TrackNeed" INTEGER NOT NULL
);
CREATE TABLE "StoreSenders" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_StoreSenders" PRIMARY KEY AUTOINCREMENT,
    "StoreId" INTEGER NOT NULL,
    "EntityId" INTEGER NOT NULL,
    "EntityType" TEXT NOT NULL,
    "Name" TEXT NOT NULL
);
CREATE TABLE "StoreWebAssets" (
    "StoreId" INTEGER NOT NULL,
    "Kind" TEXT NOT NULL,
    "ContentType" TEXT NOT NULL,
    "Sha256" TEXT NOT NULL,
    "FileName" TEXT NOT NULL,
    "Width" INTEGER NOT NULL,
    "Height" INTEGER NOT NULL,
    "Bytes" BLOB NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    CONSTRAINT "PK_StoreWebAssets" PRIMARY KEY ("StoreId", "Kind")
);
CREATE TABLE "StoreWebEvents" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_StoreWebEvents" PRIMARY KEY AUTOINCREMENT,
    "StoreId" INTEGER NOT NULL,
    "Seq" INTEGER NOT NULL,
    "Kind" TEXT NOT NULL,
    "WebOrderId" TEXT NOT NULL,
    "BuyerId" INTEGER NOT NULL,
    "BuyerName" TEXT NOT NULL,
    "Payload" TEXT NOT NULL,
    "ReceivedAt" TEXT NOT NULL,
    "Outcome" TEXT NOT NULL,
    "Detail" TEXT NOT NULL,
    "OrderRef" TEXT NOT NULL
);
CREATE TABLE "StoreWebPushes" (
    "StoreId" INTEGER NOT NULL,
    "OrderId" INTEGER NOT NULL,
    "Hash" TEXT NOT NULL,
    CONSTRAINT "PK_StoreWebPushes" PRIMARY KEY ("StoreId", "OrderId")
);
CREATE TABLE "Stores" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Stores" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "CharacterName" TEXT NOT NULL,
    "PostingId" INTEGER NOT NULL,
    "Language" TEXT NOT NULL,
    "SenderPolicy" TEXT NOT NULL,
    "Enabled" INTEGER NOT NULL,
    "ListenFrom" TEXT NOT NULL,
    "IsDeleted" INTEGER NOT NULL,
    "OrderLabels" TEXT NOT NULL,
    "UseCustomUsage" INTEGER NOT NULL,
    "CustomUsage" TEXT NOT NULL,
    "Info" TEXT NOT NULL,
    "MessageHeader" TEXT NOT NULL,
    "MessageHeaderColor" TEXT NOT NULL,
    "MessageFooter" TEXT NOT NULL,
    "MessageFooterColor" TEXT NOT NULL,
    "AutoEstimateInStock" INTEGER NOT NULL,
    "AutoEstimateDays" INTEGER NOT NULL,
    "LimitEnabled" INTEGER NOT NULL,
    "LimitUnits" INTEGER NOT NULL,
    "LimitScope" TEXT NOT NULL,
    "LimitPeriod" TEXT NOT NULL,
    "LimitPeriodCount" INTEGER NOT NULL,
    "WebEnabled" INTEGER NOT NULL,
    "WebUrl" TEXT NOT NULL,
    "WebSecret" TEXT NOT NULL,
    "WebTheme" TEXT NOT NULL,
    "WebBuyerMaySwitch" INTEGER NOT NULL,
    "WebThemes" TEXT NOT NULL,
    "WebMailUpdates" INTEGER NOT NULL,
    "WebPollMinutes" INTEGER NOT NULL,
    "WebBlurb" TEXT NOT NULL,
    "WebCursor" INTEGER NOT NULL,
    "WebGeneration" TEXT NOT NULL,
    "WebSiteVersion" TEXT NOT NULL,
    "WebLastSyncAt" TEXT NULL,
    "WebLastError" TEXT NOT NULL,
    "WebCloudflareAccountId" TEXT NOT NULL,
    "WebWorkerName" TEXT NOT NULL,
    "WebCustomHostname" TEXT NOT NULL,
    "WebEveClientId" TEXT NOT NULL,
    "WebEveClientSecret" TEXT NOT NULL,
    "BuyAssigneeId" INTEGER NOT NULL,
    "BuyAssigneeType" TEXT NOT NULL,
    "BuyAssigneeName" TEXT NOT NULL,
    "BuyLocationId" INTEGER NOT NULL,
    "BuyLocationName" TEXT NOT NULL,
    "BuyLocations" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL
);
CREATE TABLE "StructureFittings" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_StructureFittings" PRIMARY KEY AUTOINCREMENT,
    "StructureId" INTEGER NOT NULL,
    "Band" TEXT NOT NULL,
    "SlotIndex" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL
);
CREATE TABLE "Structures" (
    "StructureId" INTEGER NOT NULL CONSTRAINT "PK_Structures" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "SolarSystemId" INTEGER NOT NULL,
    "TypeId" INTEGER NOT NULL,
    "OwnerId" INTEGER NOT NULL,
    "AllianceId" INTEGER NOT NULL,
    "X" REAL NOT NULL,
    "Y" REAL NOT NULL,
    "Z" REAL NOT NULL,
    "NearestCelestialId" INTEGER NOT NULL,
    "NearestCelestial" TEXT NOT NULL,
    "Status" INTEGER NOT NULL,
    "Notes" TEXT NOT NULL,
    "FacesTowardId" INTEGER NOT NULL,
    "UpdatedBy" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);
CREATE TABLE "TrackedOrders" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_TrackedOrders" PRIMARY KEY AUTOINCREMENT,
    "TypeId" INTEGER NOT NULL,
    "Units" INTEGER NOT NULL,
    "Buyer" TEXT NOT NULL,
    "BuyerId" INTEGER NOT NULL,
    "BuyerType" TEXT NOT NULL,
    "EstimatedDate" TEXT NULL,
    "PurchasePrice" REAL NOT NULL,
    "Status" TEXT NOT NULL,
    "FulfilmentSource" TEXT NOT NULL,
    "LinkedJobId" INTEGER NULL,
    "LinkedJobIds" TEXT NOT NULL,
    "StockOnHand" INTEGER NOT NULL,
    "UnitsInBuild" INTEGER NOT NULL,
    "LinkedContractId" INTEGER NULL,
    "LinkedContracts" TEXT NOT NULL,
    "UnitsDelivered" INTEGER NOT NULL,
    "UnitsContracted" INTEGER NOT NULL,
    "CompletedOn" TEXT NULL,
    "IsPriority" INTEGER NOT NULL,
    "StoreId" INTEGER NOT NULL,
    "OrderRef" TEXT NOT NULL,
    "WebOrderId" TEXT NOT NULL,
    "MailUpdates" INTEGER NOT NULL,
    "NotifiedState" TEXT NOT NULL,
    "ContractToId" INTEGER NOT NULL,
    "ContractToName" TEXT NOT NULL,
    "ContractToType" TEXT NOT NULL,
    "Side" TEXT NOT NULL,
    "PostingId" INTEGER NOT NULL,
    "ContractedPrice" REAL NOT NULL,
    "CreatedAt" TEXT NOT NULL
);
CREATE TABLE "TradeOpportunitiesSettings" (
    "Id"                     INTEGER NOT NULL PRIMARY KEY,
    "ExcludedMarketGroupIds" TEXT    NOT NULL DEFAULT ''
);
CREATE TABLE "TypePriceSnapshots" (
    "TypeId" INTEGER NOT NULL,
    "Date" TEXT NOT NULL,
    "MarketValue" REAL NULL,
    "BuildCost" REAL NULL,
    "ContractPrice" REAL NULL,
    "ReprocessValue" REAL NULL,
    "AcquisitionCost" REAL NULL,
    "ComputedAt" TEXT NOT NULL,
    CONSTRAINT "PK_TypePriceSnapshots" PRIMARY KEY ("TypeId", "Date")
);
CREATE TABLE "UniverseNames" (
    "EntityId" INTEGER NOT NULL CONSTRAINT "PK_UniverseNames" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "Category" TEXT NOT NULL,
    "PulledAt" TEXT NULL
);
CREATE TABLE "WalletBackfillState" (
    "OwnerId" INTEGER NOT NULL,
    "OwnerType" TEXT NOT NULL,
    "Kind" TEXT NOT NULL,
    "Division" INTEGER NOT NULL,
    "Complete" INTEGER NOT NULL,
    CONSTRAINT "PK_WalletBackfillState" PRIMARY KEY ("OwnerId", "OwnerType", "Kind", "Division")
);
CREATE TABLE "WorkerActivity" (
    "Key" TEXT NOT NULL CONSTRAINT "PK_WorkerActivity" PRIMARY KEY,
    "Status" TEXT NOT NULL,
    "Running" INTEGER NOT NULL,
    "LastRunUtc" TEXT NULL,
    "NextRunUtc" TEXT NULL,
    "Count" INTEGER NULL,
    "UpdatedUtc" TEXT NOT NULL
);
CREATE TABLE "WorklistCharacterLevels" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_WorklistCharacterLevels" PRIMARY KEY AUTOINCREMENT,
    "GroupId" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "LocationName" TEXT NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "CharacterName" TEXT NOT NULL,
    "Enabled" INTEGER NOT NULL
);
CREATE TABLE "WorklistCorpAlts" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_WorklistCorpAlts" PRIMARY KEY AUTOINCREMENT,
    "CorporationId" INTEGER NOT NULL,
    "CorporationName" TEXT NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "CharacterName" TEXT NOT NULL,
    "Note" TEXT NOT NULL
);
CREATE TABLE "WorklistIndyChars" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_WorklistIndyChars" PRIMARY KEY AUTOINCREMENT,
    "CharacterId" INTEGER NOT NULL,
    "CharacterName" TEXT NOT NULL,
    "Manufacturing" INTEGER NOT NULL,
    "Reactions" INTEGER NOT NULL,
    "Science" INTEGER NOT NULL,
    "SkillQueue" INTEGER NOT NULL,
    "PlanetaryIndustry" INTEGER NOT NULL,
    "IncludeCorpAssets" INTEGER NOT NULL,
    "IncludePersonalAssets" INTEGER NOT NULL,
    "Note" TEXT NOT NULL
);
CREATE TABLE "WorklistIndyScopeStations" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_WorklistIndyScopeStations" PRIMARY KEY AUTOINCREMENT,
    "LocationId" INTEGER NOT NULL,
    "LocationName" TEXT NOT NULL
);
CREATE TABLE "WorklistInvRules" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_WorklistInvRules" PRIMARY KEY AUTOINCREMENT,
    "GroupId" INTEGER NOT NULL,
    "ThresholdPercent" REAL NOT NULL,
    "FillTargetPercent" REAL NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "LocationName" TEXT NOT NULL,
    "Enabled" INTEGER NOT NULL,
    "Action" TEXT NOT NULL,
    "IsFinalProduct" INTEGER NOT NULL
);
CREATE TABLE "WorklistItemStates" (
    "Key" TEXT NOT NULL CONSTRAINT "PK_WorklistItemStates" PRIMARY KEY,
    "FirstSeenAt" TEXT NOT NULL,
    "SnoozedUntil" TEXT NULL
);
CREATE TABLE "WorklistMarketAlts" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_WorklistMarketAlts" PRIMARY KEY AUTOINCREMENT,
    "LocationId" INTEGER NOT NULL,
    "LocationName" TEXT NOT NULL,
    "CharacterId" INTEGER NOT NULL,
    "CharacterName" TEXT NOT NULL,
    "Note" TEXT NOT NULL
);
CREATE TABLE "WorklistStationLevels" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_WorklistStationLevels" PRIMARY KEY AUTOINCREMENT,
    "GroupId" INTEGER NOT NULL,
    "LocationId" INTEGER NOT NULL,
    "LocationName" TEXT NOT NULL,
    "AcceptsSurplus" INTEGER NOT NULL,
    "Enabled" INTEGER NOT NULL
);
CREATE TABLE "ZkbKillFlags" (
    "KillMailId" INTEGER NOT NULL CONSTRAINT "PK_ZkbKillFlags" PRIMARY KEY,
    "SeenOnZkbAt" TEXT NULL,
    "PostedAt" TEXT NULL,
    "PostResult" TEXT NOT NULL
);
CREATE INDEX "IX_AgentInteractions_Conversation" ON "AgentInteractions" ("ConversationId", "StartedAt");
CREATE INDEX "IX_AgentInteractions_StartedAt" ON "AgentInteractions" ("StartedAt");
CREATE INDEX "IX_AgentToolCalls_Interaction" ON "AgentToolCalls" ("InteractionId", "Sequence");
CREATE INDEX "IX_AgentToolCalls_OccurredAt" ON "AgentToolCalls" ("OccurredAt");
CREATE INDEX "IX_AlarmActions_AlarmId" ON "AlarmActions" ("AlarmId");
CREATE INDEX "IX_AlarmAlerts_Dismissed_Created" ON "AlarmAlerts" ("Dismissed", "CreatedAt");
CREATE INDEX "IX_AlarmEvents_Alarm_Fired" ON "AlarmEvents" ("AlarmId", "FiredAt");
CREATE INDEX "IX_AlarmSeenKeys_Alarm_Seen" ON "AlarmSeenKeys" ("AlarmId", "FirstSeenAt");
CREATE INDEX "IX_Alarms_Enabled" ON "Alarms" ("Enabled");
CREATE INDEX "IX_ChatMessages_ChannelName_OccurredAt" ON "ChatMessages" ("ChannelName", "OccurredAt");
CREATE INDEX "IX_ChatMessages_OccurredAt" ON "ChatMessages" ("OccurredAt");
CREATE UNIQUE INDEX "IX_ChatMessages_SourceFile_LineNumber" ON "ChatMessages" ("SourceFile", "LineNumber");
CREATE INDEX "IX_ClientLayoutCharacters_MonitorId" ON "ClientLayoutCharacters" ("MonitorId");
CREATE UNIQUE INDEX "IX_ClientLayoutMonitors_DeviceId_ProfileId_HardwareKey" ON "ClientLayoutMonitors" ("DeviceId", "ProfileId", "HardwareKey");
CREATE INDEX "IX_CourierCargo_ContractId" ON "CourierCargo" ("ContractId");
CREATE INDEX "IX_EmoteCodes_Image" ON "EmoteCodes" ("ImageHash");
CREATE UNIQUE INDEX "IX_EsiCorpMemberSessions_Key" ON "EsiCorpMemberSessions" ("CorporationId", "CharacterId", "LogonDate");
CREATE INDEX "IX_EsiLpStoreOffers_Type" ON "EsiLpStoreOffers" ("TypeId");
CREATE INDEX "IX_EsiStructureNames_SolarSystemId" ON "EsiStructureNames" ("SolarSystemId");
CREATE INDEX "IX_GameLogEvents_CharacterId_Kind" ON "GameLogEvents" ("CharacterId", "Kind");
CREATE INDEX "IX_GameLogEvents_OccurredAt" ON "GameLogEvents" ("OccurredAt");
CREATE UNIQUE INDEX "IX_GameLogEvents_SourceFile_LineNumber" ON "GameLogEvents" ("SourceFile", "LineNumber");
CREATE INDEX "IX_IndyStructureServices_StructureId" ON "IndyStructureServices" ("StructureId");
CREATE INDEX "IX_IntelLastSeen_Alliance" ON "IntelLastSeen" ("AllianceId");
CREATE INDEX "IX_IntelLastSeen_Corporation" ON "IntelLastSeen" ("CorporationId");
CREATE INDEX "IX_IntelLastSeen_Name" ON "IntelLastSeen" ("Name");
CREATE INDEX "IX_IntelLastSeen_SeenAt" ON "IntelLastSeen" ("SeenAt");
CREATE INDEX "IX_IntelLastSeen_System" ON "IntelLastSeen" ("SystemId", "SeenAt");
CREATE INDEX "IX_IntelLastSeen_WrittenAt" ON "IntelLastSeen" ("WrittenAt");
CREATE INDEX "IX_IntelReportCharacters_CharacterId" ON "IntelReportCharacters" ("CharacterId");
CREATE UNIQUE INDEX "IX_IntelReports_ChatMessage" ON "IntelReports" ("ChatMessageId") WHERE "ChatMessageId" > 0;
CREATE INDEX "IX_IntelReports_Obsolete_Time" ON "IntelReports" ("Obsolete", "ReportedAt");
CREATE INDEX "IX_IntelReports_Reporter" ON "IntelReports" ("ChannelName", "ReporterName", "ReportedAt");
CREATE INDEX "IX_IntelReports_System_Time" ON "IntelReports" ("SystemId", "ReportedAt");
CREATE INDEX "IX_IntelReports_Time" ON "IntelReports" ("ReportedAt");
CREATE UNIQUE INDEX "IX_IntelWatchEntries_Kind_Entity" ON "IntelWatchEntries" ("Kind", "EntityId");
CREATE UNIQUE INDEX "IX_IrcChannels_Name" ON "IrcChannels" ("ServerId", "Name");
CREATE INDEX "IX_IrcMessages_Conversation" ON "IrcMessages" ("ServerId", "Conversation", "Id");
CREATE UNIQUE INDEX "IX_IrcMessages_Dedupe" ON "IrcMessages" ("ServerId", "DedupeKey");
CREATE INDEX "IX_IrcMessages_Unread" ON "IrcMessages" ("IsRead", "IsAlert");
CREATE INDEX "IX_JabberMessages_Conversation" ON "JabberMessages" ("AccountId", "Conversation", "Id");
CREATE UNIQUE INDEX "IX_JabberMessages_Dedupe" ON "JabberMessages" ("AccountId", "DedupeKey");
CREATE INDEX "IX_JabberMessages_Unread" ON "JabberMessages" ("IsRead", "IsAlert");
CREATE UNIQUE INDEX "IX_JabberRooms_Room" ON "JabberRooms" ("AccountId", "RoomJid");
CREATE INDEX "IX_KillMailAttackers_Alliance" ON "KillMailAttackers" ("AllianceId", "KillMailId", "CorporationId");
CREATE INDEX "IX_KillMailAttackers_CharacterId" ON "KillMailAttackers" ("CharacterId", "KillMailId");
CREATE INDEX "IX_KillMailAttackers_Corp" ON "KillMailAttackers" ("CorporationId", "KillMailId", "CharacterId");
CREATE INDEX "IX_KillMailAttackers_KillMailId" ON "KillMailAttackers" ("KillMailId");
CREATE INDEX "IX_KillMailDetails_KillMailTime" ON "KillMailDetails" ("KillMailTime");
CREATE INDEX "IX_KillMailDetails_SolarSystemId" ON "KillMailDetails" ("SolarSystemId");
CREATE INDEX "IX_KillMailItems_KillMailId" ON "KillMailItems" ("KillMailId");
CREATE INDEX "IX_LinkedCharacters_Account" ON "LinkedCharacters" ("Source", "AccountId");
CREATE UNIQUE INDEX "IX_ManualJumpBridges_Pair" ON "ManualJumpBridges" ("FromSystemId", "ToSystemId");
CREATE INDEX "IX_MapSovStructures_SystemId" ON "MapSovStructures" ("SystemId");
CREATE INDEX "IX_MapSovereignties_Bucket"   ON "MapSovereignties"  ("Bucket");
CREATE INDEX "IX_MapSystemDailies_Day"      ON "MapSystemDailies"  ("Day");
CREATE INDEX "IX_MapSystemJumps_Bucket"     ON "MapSystemJumps"    ("Bucket");
CREATE INDEX "IX_MapSystemKills_Bucket"     ON "MapSystemKills"    ("Bucket");
CREATE INDEX "IX_MarketRawOrders_TypeId" ON "MarketRawOrders" ("ConfigId", "TypeId", "IsBuyOrder");
CREATE INDEX "IX_MumbleDirectMessages_Peer" ON "MumbleDirectMessages" ("ServerId", "PeerKey", "Id");
CREATE INDEX "IX_OrderLabels_Label" ON "OrderLabels" ("Label");
CREATE INDEX "IX_SaleLabels_Label" ON "SaleLabels" ("Label");
CREATE INDEX "IX_SavedFits_ShipTypeId" ON "SavedFits" ("ShipTypeId");
CREATE INDEX "IX_SdeAgents_Location" ON "SdeAgents" ("LocationId");
CREATE INDEX "IX_SdeCelestials_System" ON "SdeCelestials" ("SolarSystemId");
CREATE UNIQUE INDEX "IX_ServiceRates_Key" ON "ServiceRates" ("Kind", "Provider", "Model");
CREATE INDEX "IX_ServiceUsage_Kind_OccurredAt" ON "ServiceUsage" ("Kind", "OccurredAt");
CREATE INDEX "IX_ServiceUsage_OccurredAt" ON "ServiceUsage" ("OccurredAt");
CREATE UNIQUE INDEX "IX_StandingBuyOrders_TypeId_LocationId" ON "StandingBuyOrders" ("TypeId", "LocationId");
CREATE INDEX "IX_StoreMails_In"
ON "StoreMails" ("StoreId", "MailId", "Direction");
CREATE INDEX "IX_StoreMails_Store_At" ON "StoreMails" ("StoreId", "At");
CREATE INDEX "IX_StorePostings_StoreId" ON "StorePostings" ("StoreId");
CREATE INDEX "IX_StoreWebEvents_Store_Seq" ON "StoreWebEvents" ("StoreId", "Seq");
CREATE UNIQUE INDEX "IX_StructureFittings_Slot" ON "StructureFittings" ("StructureId", "Band", "SlotIndex");
CREATE UNIQUE INDEX "IX_WorklistCharacterLevels_Group_Location_Character" ON "WorklistCharacterLevels" ("GroupId", "LocationId", "CharacterId");
CREATE UNIQUE INDEX "IX_WorklistCorpAlts_CorporationId" ON "WorklistCorpAlts" ("CorporationId");
CREATE UNIQUE INDEX "IX_WorklistIndyChars_CharacterId" ON "WorklistIndyChars" ("CharacterId");
CREATE UNIQUE INDEX "IX_WorklistIndyScopeStations_LocationId" ON "WorklistIndyScopeStations" ("LocationId");
CREATE UNIQUE INDEX "IX_WorklistMarketAlts_LocationId" ON "WorklistMarketAlts" ("LocationId");
CREATE UNIQUE INDEX "IX_WorklistStationLevels_GroupId_LocationId" ON "WorklistStationLevels" ("GroupId", "LocationId");
INSERT INTO "PriceHistoryRegions" ("RegionId", "RegionName") VALUES (10000002, 'The Forge');
INSERT INTO "PriceHistoryRegions" ("RegionId", "RegionName") VALUES (10000043, 'Domain');
INSERT INTO "MarketPricingConfigs" ("Id", "Method", "LocationName", "LocationId", "PriceType", "AuthCharId", "IsEnabled", "SortOrder", "LastRefreshed", "LastStatus", "StationFilter", "UsePercentileFilter", "PercentilePercent") VALUES (1, 'Region', 'The Forge', 10000002, 'Midpoint', NULL, 1, 0, NULL, '', NULL, 1, 1.0);
INSERT INTO "MarketPricingConfigs" ("Id", "Method", "LocationName", "LocationId", "PriceType", "AuthCharId", "IsEnabled", "SortOrder", "LastRefreshed", "LastStatus", "StationFilter", "UsePercentileFilter", "PercentilePercent") VALUES (2, 'Region', 'Domain', 10000043, 'Midpoint', NULL, 1, 1, NULL, '', NULL, 1, 1.0);
INSERT INTO "MarketDefaultSettings" ("Id", "AssetValueConfigId", "AssetValuePriceType", "ManufacturingConfigId", "ManufacturingPriceType", "MissingPriceMarkupPct", "FilterLowballBuyOrders", "LowballBuyOrderThresholdPct", "PurchaseWhenCheaper", "PurchaseThresholdPct", "ContractAverageDays", "ContractCheckEnabled", "ContractCheckPct", "ContractMinCountEnabled", "ContractMinCount", "IgnoreContractPrices", "NetWorthBuildCapEnabled", "NetWorthBuildCapPct", "AcquisitionDays") VALUES (1, 1, 'Sell', 1, 'Sell', '15.0', 1, '10.0', 0, '100.0', 30, 1, '50.0', 1, 3, 0, 1, '50.0', 30);
INSERT INTO "AlertSettings" ("Id", "SkillQueueEmpty", "SkillQueuePaused", "SkillQueueEmptyInDays", "SkillQueueEmptyDays", "AssetSafety", "InactiveStandingProjects", "StandingBuyOrdersAttention", "UnriggedIndustryJobs", "IndustryJobsReady", "OutstandingContracts", "ExpiringContracts", "PiExtractors", "PiStorage", "PiInputs", "PiFreeSlots", "PiStaleData", "UnreadMail", "StructureFuel", "StructureFuelDays", "StructureAttacked", "StructureFitMissing", "StructureFitWrong", "StructureAmmoLow", "StructureAmmoPct", "StructureFightersLow", "StructureFightersPct", "DenAnarchy", "DenAnarchyLevel", "DenAttacked", "DenNewMto") VALUES (1, 1, 1, 1, 30, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 3, 1, 1, 1, 1, 50, 1, 50, 1, 3, 1, 1);
INSERT INTO "TradeOpportunitiesSettings" ("Id", "ExcludedMarketGroupIds") VALUES (1, '2,1954,1659,1396,150,19');
INSERT INTO "IndustryOpportunitiesSettings" ("Id", "ExcludedMarketGroupIds", "IncludedMarketGroupIds") VALUES (1, '', '');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (1, 'llm', 'Claude (Anthropic)', 'claude-sonnet-4-6', '0.000003', '0.000015', '0.0000003', '0.00000375', 'Sonnet list: $3/$15 per Mtok', '2026-12-24 17:57:58.3159481+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (2, 'llm', 'Claude (Anthropic)', '', '0.000003', '0.000015', '0.0000003', '0.00000375', 'Fallback for any Claude model', '2026-12-24 17:57:58.3365382+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (3, 'llm', 'OpenAI', 'gpt-5', '0.00000125', '0.00001', '0.000000125', '0.0', 'GPT-5 list: $1.25/$10 per Mtok, cached $0.125', '2026-12-24 17:57:58.3372049+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (4, 'llm', 'OpenAI', 'gpt-5-mini', '0.00000025', '0.000002', '0.000000025', '0.0', 'GPT-5 mini list: $0.25/$2 per Mtok', '2026-12-24 17:57:58.3372725+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (5, 'llm', 'OpenAI', 'gpt-5-nano', '0.00000005', '0.0000004', '0.000000005', '0.0', 'GPT-5 nano list: $0.05/$0.40 per Mtok', '2026-12-24 17:57:58.3373192+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (6, 'llm', 'OpenAI', 'gpt-5.1', '0.00000125', '0.00001', '0.000000125', '0.0', 'GPT-5.1 list: $1.25/$10 per Mtok', '2026-12-24 17:57:58.3373265+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (7, 'llm', 'OpenAI', 'gpt-5.2', '0.00000175', '0.000014', '0.000000175', '0.0', 'GPT-5.2 list: $1.75/$14 per Mtok', '2026-12-24 17:57:58.337334+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (8, 'llm', 'OpenAI', 'gpt-5.4', '0.0000025', '0.000015', '0.00000025', '0.0', 'GPT-5.4 list: $2.50/$15 per Mtok', '2026-12-24 17:57:58.3373405+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (9, 'llm', 'OpenAI', 'gpt-5.4-mini', '0.00000075', '0.0000045', '0.000000075', '0.0', 'GPT-5.4 mini list: $0.75/$4.50 per Mtok', '2026-12-24 17:57:58.3373497+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (10, 'llm', 'OpenAI', 'gpt-5.4-nano', '0.0000002', '0.00000125', '0.00000002', '0.0', 'GPT-5.4 nano list: $0.20/$1.25 per Mtok', '2026-12-24 17:57:58.3373642+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (11, 'llm', 'OpenAI', 'gpt-5.5', '0.000005', '0.00003', '0.0000005', '0.0', 'GPT-5.5 list: $5/$30 per Mtok', '2026-12-24 17:57:58.3373752+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (12, 'llm', 'OpenAI', 'gpt-4o', '0.0000025', '0.00001', '0.00000125', '0.0', 'GPT-4o list: $2.50/$10 per Mtok', '2026-12-24 17:57:58.3373805+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (13, 'llm', 'OpenAI', 'gpt-4o-mini', '0.00000015', '0.0000006', '0.000000075', '0.0', 'GPT-4o mini list: $0.15/$0.60 per Mtok', '2026-12-24 17:57:58.3373863+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (14, 'llm', 'OpenAI', '', '0.00000125', '0.00001', '0.000000125', '0.0', 'Fallback for any other OpenAI model — GPT-5 list', '2026-12-24 17:57:58.3373925+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (15, 'llm', 'Local', '', '0.0', '0.0', '0.0', '0.0', 'Runs on this machine', '2026-12-24 17:57:58.3373988+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (16, 'tts', 'OpenAi', '', '0.000015', '0.0', '0.0', '0.0', 'OpenAI TTS: $15 per 1M characters', '2026-12-24 17:57:58.3374156+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (17, 'tts', 'ElevenLabs', '', '0.00003', '0.0', '0.0', '0.0', 'Approximate — depends on plan', '2026-12-24 17:57:58.337421+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (18, 'tts', 'Kokoro', '', '0.0', '0.0', '0.0', '0.0', 'Local', '2026-12-24 17:57:58.3374262+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (19, 'tts', 'Piper', '', '0.0', '0.0', '0.0', '0.0', 'Local', '2026-12-24 17:57:58.3374325+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (20, 'stt', 'OpenAiWhisper', '', '0.0001', '0.0', '0.0', '0.0', 'Whisper: $0.006 per minute', '2026-12-24 17:57:58.3374378+00:00');
INSERT INTO "ServiceRates" ("Id", "Kind", "Provider", "Model", "InputPerUnit", "OutputPerUnit", "CacheReadPerUnit", "CacheWritePerUnit", "Notes", "UpdatedAt") VALUES (21, 'stt', 'LocalWhisper', '', '0.0', '0.0', '0.0', '0.0', 'Local', '2026-12-24 17:57:58.3374425+00:00');
