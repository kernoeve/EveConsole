using System.IO.Compression;
using System.Text;

// ─────────────────────────────────────────────────────────────────────────────
//  The made-up SDE: every file the typed import reads, in the shapes it reads them — both
//  spellings where a field has had two, plain strings where a name has been one, several languages
//  — and a few files and fields nothing typed reads, which SdeCompleteness keeps.
//
//  ⚠️ Made-up names only. The counts the check expects (Expected) are worked out by hand from the
//  text below: change a record and change them with it.
// ─────────────────────────────────────────────────────────────────────────────

static class FakeSde
{
    public const int Build = 1001;

    /// <summary>The flat SDE as CCP ships it now: every file at the root of the archive.</summary>
    public static Dictionary<string, string> Flat() => new(StringComparer.Ordinal)
    {
        ["categories.yaml"] = """
            2:
              name: Celestial Things
              published: false
            4:
              iconID: 22
              name:
                de: Testium-Materialien
                en: Testium Materials
                fr: Matériaux de testium
                ? [odd, key]
                : ignored
              published: true
            6:
              name:
                de: Erfundene Rümpfe
                en: Made-Up Hulls
                xx: a language the SDE does not have
              published: true
            """,

        ["groups.yaml"] = """
            7:
              anchorable: true
              anchored: true
              categoryID: 2
              name:
                de: ~
                en: Planet
              published: false
            10:
              categoryID: 2
              name: Asteroid Belt
              published: false
            18:
              categoryID: 4
              iconID: 22
              name:
                de: Testium-Mineralien
                en: Testium Minerals
              published: true
              useBasePrice: true
            25:
              categoryID: 6
              fittableNonSingleton: true
              name:
                de: Übungsfregatten
                en: Practice Frigates
                ko: 연습 프리깃
              published: true
            1026:
              categoryID: 2
              name: Extractor Pins
              published: true
            """,

        ["marketGroups.yaml"] = """
            4:
              description:
                en: Ships for practice.
                ja: 練習用の船。
              hasTypes: true
              iconID: 21
              name:
                en: Practice Ships
                ja: 練習船
              parentGroupID: 1857
            1857:
              descriptionID:
                de: Rohe erfundene Mineralien.
                en: Raw made-up minerals.
              hasTypes: true
              iconID: 22
              nameID:
                de: Testium-Mineralien
                en: Testium Minerals
            """,

        ["types.yaml"] = """
            2016:
              groupID: 7
              mass: 1.0e+24
              name:
                de: Planet (Testland)
                en: Planet (Testland)
              portionSize: 1
              published: false
              volume: 1.0
            2017:
              groupID: 10
              name:
                de: Asteroidengürtel
                en: Asteroid Belt
                es: Cinturón de asteroides
                ru: Пояс астероидов
              portionSize: 1
              published: false
              radius: 1.0
              volume: 1.0
            2268:
              groupID: 18
              name:
                en: Made-Up Gas
              portionSize: 1
              published: true
              volume: 0.01
            2580:
              description:
              - not
              - text
              groupID: 1026
              name: Testland Extractor
              portionSize: 1
              published: false
              volume: 0.0
            34001:
              basePrice: 2.0
              description:
                de: Ein weiches graues erfundenes Metall.
                en: A soft grey made-up metal.
                fr: Un métal gris et mou, inventé.
              groupID: 18
              iconID: 22
              marketGroupID: 1857
              name:
                de: Testium
                en: Testium
                es: Testio
                fr: Testium
                ja: テスチウム
                ko: 테스튬
                ru: Тестиум
                zh: 测试矿
              portionSize: 1
              published: true
              volume: 0.01
            34002:
              descriptionID:
                de: Erz aus falschen Dingen.
                en: Ore of fake things.
              groupID: 18
              marketGroupID: 1857
              nameID:
                de: Fakeium-Erz
                en: Fakeium
              portionSize: 100
              published: true
              volume: 0.1
            40001:
              description: ~
              groupID: 1652
              name: Practice Fighter
              portionSize: 1
              published: true
              volume: 5000.0
            587001:
              alwaysNull: ~
              basePrice: 30000.0
              bigNumber: 9000000000
              capacity: 135.0
              description:
                de: Ein kleiner Rumpf zum Üben.
                en: A small hull for practice.
                ru: Маленький корпус для практики.
              factionID: 500901
              graphicID: 4001
              groupID: 25
              iconID: 21
              isRepackable: true
              marketGroupID: 4
              mass: 1250000.0
              masteries:
                0:
                - 96
                1:
                - 96
                - 139
              metaGroupID: 1
              metaLevel: 1
              mixedValue: 1
              name:
                de: Übungsskiff
                en: Practice Skiff
                ru: Учебный скиф
              oddValue: true
              packagedVolume: 2500.0
              portionSize: 1
              portion_size: 2
              published: true
              raceID: 1
              radius: 31.0
              shipTreeGroupID: 3
              soundID: 20070
              techLevel: 1
              traits:
                roleBonuses:
                - bonus: 50
                  bonusText:
                    en: bonus to tests
              variationParentTypeID: 587002
              volume: 27289.0
            587002:
              bigNumber: 1
              description:
                de: Unveröffentlicht.
                en: Unpublished.
              groupID: 25
              isDynamicType: true
              mixedValue: 1.5
              name: Practice Skiff Mk II
              oddValue: 3
              portionSize: 1
              published: false
              volume: 27289.0
            687001:
              groupID: 105
              name:
                de: Übungsskiff-Blaupause
                en: Practice Skiff Blueprint
              portionSize: 1
              published: true
              volume: 0.01
            687002:
              groupID: 105
              name: Practice Skiff Mk II Blueprint
              portionSize: 1
              published: false
              volume: 0.01
            """,

        ["dogmaAttributeCategories.yaml"] = """
            1:
              name: Fitting
            7:
              description: Structure stats.
              name:
                de: Struktur
                en: Structure
            9:
              nameID:
                en: Shield
                fr: Bouclier
            """,

        ["dogmaUnits.yaml"] = """
            1:
              description: Length unit.
              displayName:
                en: m
                ja: メートル
              name: Length
            115:
              displayName: ~
              name: groupID
            """,

        ["dogmaAttributes.yaml"] = """
            4:
              displayName: Mass
              name: mass
              published: true
            9:
              defaultValue: 0.0
              name: hp
            20:
              displayName:
                de: Maximale Geschwindigkeit
                en: Maximum Velocity
              name: speedFactor
              stackable: true
            709:
              attributeCategoryID: 7
              chargeRechargeTimeID: 55
              dataType: 10
              defaultValue: 0.0
              description: What it harvests.
              displayName:
                de: Erntertyp
                en: Harvester Type
              displayWhenZero: true
              highIsGood: true
              iconID: 1
              maxAttributeID: 1632
              minAttributeID: 1632
              name: harvesterType
              published: true
              stackable: true
              tooltipDescription:
                en: The resource it harvests.
              tooltipTitle:
                en: Harvests
              unitID: 115
            1632:
              categoryID: 1
              defaultValue: 5.5
              displayNameID:
                en: Planet Restriction
                fr: Restriction planétaire
              name: planetRestriction
              tooltipDescriptionID:
                en: Where it may stand.
              tooltipTitleID:
                en: Restricted
            """,

        ["dogmaEffects.yaml"] = """
            11:
              description:
                en: Fits in a low slot.
              dischargeAttributeID: 6
              disallowAutoRepeat: true
              displayName:
                de: Niedrige Energie
                en: Low Power
              durationAttributeID: 73
              effectCategoryID: 0
              falloffAttributeID: 158
              fittingUsageChanceAttributeID: 1089
              isAssistance: true
              isOffensive: true
              isWarpSafe: true
              modifierInfo:
              - domain: shipID
                func: ItemModifier
                modifiedAttributeID: 20
                modifyingAttributeID: 9
                operation: 6
              - domain: shipID
                func: LocationGroupModifier
                groupID: 25
                modifiedAttributeID: 4
                modifyingAttributeID: 709
                operation: 2
              - domain: charID
                func: OwnerRequiredSkillModifier
                modifiedAttributeID: 9
                modifyingAttributeID: 4
                operation: 0
                skillTypeID: 3300
              - domain: target
                effectID: 12
                func: EffectStopper
              name: loPower
              published: true
              rangeAttributeID: 54
              resistanceAttributeID: 2045
              trackingSpeedAttributeID: 160
            12:
              descriptionID:
                en: Fits in a high slot.
              displayNameID:
                en: High Power
                ja: ハイパワー
              effectCategory: 1
              effectName: hiPower
            13:
              effectCategoryID: 4
              name: online
            """,

        ["typeDogma.yaml"] = """
            2580:
              dogmaAttributes:
              - attributeID: 709
                value: 2268.0
              - attributeID: 1632
                value: 2016.0
              dogmaEffects:
              - effectID: 13
                isDefault: true
            587001:
              dogmaAttributes:
              - attributeID: 4
                value: 1250000.0
              - attributeID: 9
                value: 350.0
              - attributeID: 9
                value: 999.0
              dogmaEffects:
              - effectID: 11
                isDefault: false
              - effectID: 12
                isDefault: true
            """,

        ["fighterAbilities.yaml"] = """
            1:
              disallowInHighSec: true
              disallowInLowSec: true
              displayName:
                de: Übungssalve
                en: Practice Volley
              iconID: 3001
              targetMode: itemTargeted
              tooltipText:
                de: Feuert Platzpatronen.
                en: Fires blanks.
            2:
              displayName: Pretend Shield
              targetMode: untargeted
            """,

        ["fighterAbilitiesByType.yaml"] = """
            40001:
              abilitySlot0:
                abilityID: 1
                cooldownSeconds: 30.0
              abilitySlot1:
                abilityID: 2
                charges:
                  chargeCount: 3
                  rearmTimeSeconds: 12.5
              abilitySlotX:
                abilityID: 9
              notASlot:
                abilityID: 9
            """,

        ["dbuffCollections.yaml"] = """
            10:
              aggregateMode: Maximum
              developerDescription: Shield HP bonus
              displayName:
                de: Schildbonus
                en: Shield Bonus
              itemModifiers:
              - dogmaAttributeID: 263
              locationGroupModifiers:
              - dogmaAttributeID: 265
                groupID: 25
              locationModifiers:
              - dogmaAttributeID: 264
              locationRequiredSkillModifiers:
              - dogmaAttributeID: 266
                skillID: 3300
              operationName: PostPercent
              showOutputValueInUI: ShowNormal
            11:
              aggregateMode: Minimum
              developerDescription: Speed penalty
              operationName: PostMul
              showOutputValueInUI: Hide
            """,

        ["blueprints.yaml"] = """
            687001:
              activities:
                invention:
                  materials:
                  - quantity: 2
                    typeID: 20410
                  products:
                  - probability: 0.3
                    quantity: 1
                    typeID: 687002
                  skills:
                  - level: 1
                    typeID: 3402
                  - level: 2
                    typeID: 3402
                  time: 63900
                manufacturing:
                  materials:
                  - quantity: 22222
                    typeID: 34001
                  - quantity: 8000
                    typeID: 34002
                  - quantity: 5
                    typeID: 34001
                  products:
                  - quantity: 1
                    typeID: 587001
                  skills:
                  - level: 1
                    typeID: 3380
                  time: 6000
                research_time:
                  time: 210
              blueprintTypeID: 687001
              maxProductionLimit: 300
            687002:
              activities:
                manufacturing:
                  materials:
                  - quantity: 100
                    typeID: 34001
                  products:
                  - quantity: 1
                    typeID: 587002
              blueprintTypeID: 687002
              maxProductionLimit: 10
            """,

        ["mapRegions.yaml"] = """
            10000901:
              description:
                en: A region for tests.
              factionID: 500901
              name:
                de: Erfundene Weite
                en: Made-Up Reach
                fr: Étendue inventée
              nebulaID: 11801
              position:
                x: -1.5e+17
                y: 2.0e+16
                z: 3.0e+17
            11000901:
              name:
                en: Unmapped Hollow
              position:
                x: 1.0e+18
                y: 0.0
                z: 0.0
              wormholeClassID: 3
            """,

        ["mapConstellations.yaml"] = """
            20000901:
              factionID: 500901
              name:
                en: Test Cluster
                ru: Тестовое скопление
              position: {x: -1.4e+17, y: 1.0e+16, z: 2.9e+17}
              regionID: 10000901
            21000901:
              name:
                en: Hollow Cluster
              position: {x: 1.0e+18, y: 1.0e+15, z: 0.0}
              regionID: 11000901
              wormholeClassID: 3
            """,

        ["mapSolarSystems.yaml"] = """
            30000901:
              border: true
              constellationID: 20000901
              corridor: true
              factionID: 500901
              fringe: true
              hub: true
              international: true
              luminosity: 0.31
              name:
                en: Made-Up Prime
                ja: 架空プライム
                ru: Выдуманный Прайм
                zh: 虚构首星
              position: {x: -1.41e+17, y: 1.1e+16, z: 2.91e+17}
              position2D: {x: -4.2e+16, y: 7.7e+16}
              radius: 1.2e+12
              regionID: 10000901
              regional: true
              securityClass: B
              securityStatus: 0.8567
              starID: 40000901
              visualEffect: TestHaze
            30000902:
              constellationID: 20000901
              name:
                de: Testium-Tor
                en: Testium Gate
              position: {x: -1.42e+17, y: 1.2e+16, z: 2.92e+17}
              position2D: {x: -4.3e+16, y: 7.8e+16}
              radius: 9.0e+11
              regionID: 10000901
              securityClass: D
              securityStatus: -0.25
              starID: 40000902
            31000901:
              constellationID: 21000901
              name:
                en: Hollow Deep
              position: {x: 1.0e+18, y: 2.0e+15, z: 1.0e+15}
              radius: 5.0e+11
              regionID: 11000901
              securityStatus: -1.0
              starID: 40000903
              wormholeClassID: 3
            """,

        ["mapStars.yaml"] = """
            40000901:
              radius: 500000000.0
              solarSystemID: 30000901
              statistics:
                age: 1.0e+17
                life: 2.0e+17
                locked: false
                spectralClass: '0.0'
                temperature: 5800.0
              typeID: 3801
            40000902:
              radius: 400000000.0
              solarSystemID: 30000902
              typeID: 3801
            40000903:
              solarSystemID: 31000901
              typeID: 3802
            """,

        ["mapSecondarySuns.yaml"] = """
            40000904:
              effectBeaconTypeID: 587001
              position: {x: 1.0, y: 2.0, z: 3.0}
              solarSystemID: 31000901
              typeID: 3802
            """,

        ["mapStargates.yaml"] = """
            50000901:
              destination:
                solarSystemID: 30000902
                stargateID: 50000902
              position: {x: 1.0e+12, y: 2.0e+11, z: 3.0e+11}
              solarSystemID: 30000901
              typeID: 29624
            50000902:
              destination:
                solarSystemID: 30000901
                stargateID: 50000901
              position: {x: -1.0e+12, y: 0.0, z: 5.0e+11}
              solarSystemID: 30000902
              typeID: 29624
            50000903:
              position: {x: 4.0e+12, y: 0.0, z: 0.0}
              solarSystemID: 30000902
              typeID: 29624
            """,

        ["mapPlanets.yaml"] = """
            40000910:
              asteroidBeltIDs:
              - 40000920
              attributes:
                heightMap1: 1
                heightMap2: 2
                population: true
                shaderPreset: 9
              celestialIndex: 1
              moonIDs:
              - 40000911
              - 40000912
              npcStationIDs:
              - 60000901
              orbitID: 40000901
              position: {x: 1.0e+11, y: 0.0, z: 2.0e+10}
              radius: 6000000.0
              solarSystemID: 30000901
              statistics:
                density: 5.5
                temperature: 290.0
              typeID: 2016
            40000930:
              celestialIndex: 4
              name:
                de: Made-Up Prime IV (Prüfstand)
                en: Made-Up Prime IV (Testbed)
                fr: Made-Up Prime IV (Banc d'essai)
              npcStationIDs:
              - 60000903
              orbitID: 40000901
              position: {x: 4.0e+11, y: 0.0, z: 1.0e+11}
              radius: 3000000.0
              solarSystemID: 30000901
              typeID: 2016
            40000940:
              celestialIndex: 2
              name:
                en: Testium Gate II
              orbitID: 40000902
              position: {x: 2.0e+11, y: 0.0, z: 0.0}
              solarSystemID: 30000902
              typeID: 2016
            """,

        ["mapMoons.yaml"] = """
            40000911:
              celestialIndex: 1
              npcStationIDs:
              - 60000902
              orbitID: 40000910
              orbitIndex: 1
              position: {x: 1.001e+11, y: 0.0, z: 2.0e+10}
              radius: 1500000.0
              solarSystemID: 30000901
              statistics:
                density: 3.3
              typeID: 14
            40000912:
              attributes:
                heightMap1: 5
              celestialIndex: 1
              orbitID: 40000910
              orbitIndex: 2
              position: {x: 1.002e+11, y: 0.0, z: 2.0e+10}
              solarSystemID: 30000901
              typeID: 14
              uniqueName:
                de: Einsamer Mond
                en: Lonely Moon
            """,

        ["mapAsteroidBelts.yaml"] = """
            40000920:
              celestialIndex: 1
              orbitID: 40000910
              orbitIndex: 1
              position: {x: 1.0e+11, y: 1.0e+9, z: 2.0e+10}
              radius: 1.0
              solarSystemID: 30000901
              statistics:
                density: 1.0
              typeID: 2017
            """,

        ["planetResources.yaml"] = """
            40000910:
              power: 100
              reagent:
                amount_per_cycle: 5
                cycle_period: 1800
                secured_capacity: 100000
              workforce: 200
            40000930:
              power: 50
            """,

        ["npcStations.yaml"] = """
            60000901:
              celestialIndex: 1
              operationID: 26
              orbitID: 40000910
              ownerID: 1000901
              position: {x: 1.0e+11, y: 5.0e+6, z: 2.0e+10}
              reprocessingEfficiency: 0.5
              reprocessingHangarFlag: 4
              reprocessingStationsTake: 0.05
              solarSystemID: 30000901
              typeID: 1529
              useOperationName: true
            60000902:
              celestialIndex: 1
              operationID: 27
              orbitID: 40000911
              orbitIndex: 1
              ownerID: 1000902
              position: {x: 1.001e+11, y: 1.0e+6, z: 2.0e+10}
              reprocessingEfficiency: 0.5
              reprocessingStationsTake: 0.05
              solarSystemID: 30000901
              typeID: 1529
            60000903:
              celestialIndex: 4
              operationID: 26
              orbitID: 40000930
              ownerID: 1000901
              position: {x: 4.0e+11, y: 1.0e+6, z: 1.0e+11}
              reprocessingEfficiency: 0.5
              reprocessingStationsTake: 0.05
              solarSystemID: 30000901
              typeID: 1529
            60000904:
              operationID: 26
              orbitID: 40000902
              ownerID: 1000901
              position: {x: 1.0e+9, y: 0.0, z: 0.0}
              reprocessingEfficiency: 0.5
              reprocessingStationsTake: 0.05
              solarSystemID: 30000902
              typeID: 1529
            60000905:
              celestialIndex: 1
              operationID: 27
              orbitID: 40000920
              orbitIndex: 1
              ownerID: 1000902
              position: {x: 1.0e+11, y: 1.0e+9, z: 2.0e+10}
              reprocessingEfficiency: 0.52
              reprocessingStationsTake: 0.05
              solarSystemID: 30000901
              typeID: 1529
            """,

        ["stationServices.yaml"] = """
            5:
              serviceName:
                de: Übungsmarkt
                en: Practice Market
            16:
              serviceName: ~
            """,

        ["stationOperations.yaml"] = """
            26:
              activityID: 1
              border: 0.1
              corridor: 0.2
              description: Makes things.
              fringe: 0.3
              hub: 0.4
              manufacturingFactor: 0.95
              operationName:
                de: Übungswerk
                en: Practice Plant
                es: Planta de prácticas
                ru: Учебный завод
              ratio: 1.5
              researchFactor: 0.9
              services:
              - 5
              - 16
              - 5
            27:
              operationName: ~
              services:
              - 16
            """,

        ["agentTypes.yaml"] = """
            2:
              name: BasicAgent
            4:
              name: ResearchAgent
            """,

        ["npcCorporationDivisions.yaml"] = """
            22:
              internalName: Distribution
              name:
                de: Vertrieb
                en: Distribution
            24:
              internalName: R&D
            """,

        ["npcCharacters.yaml"] = """
            3000901:
              agent:
                agentTypeID: 2
                divisionID: 22
                isLocator: true
                level: 4
              bloodlineID: 1
              corporationID: 1000901
              gender: true
              locationID: 60000901
              name:
                de: Agent Testermann
                en: Agent Testerson
            3000902:
              agent:
                agentTypeID: 4
                divisionID: 24
                level: 1
              corporationID: 1000902
              locationID: 60000902
              name: Agent Mockley
            3000903:
              corporationID: 1000901
              locationID: 60000901
              name:
                en: Director Fakename
            """,

        ["factions.yaml"] = """
            500901:
              corporationID: 1000901
              descriptionID:
                de: Eine erfundene Föderation.
                en: A made-up federation.
              iconID: 1440
              memberRaces:
              - 1
              militiaCorporationID: 1000902
              nameID:
                de: Erfundene Föderation
                en: Made-Up Federation
              shortDescriptionID:
                en: Made up.
              sizeFactor: 5.0
              solarSystemID: 30000901
              uniqueName: true
            500902:
              description:
                en: A collective for tests.
                ko: 테스트를 위한 집단.
              name:
                en: Test Collective
                ko: 테스트 집단
              shortDescription:
                en: Tests.
            """,

        ["npcCorporations.yaml"] = """
            1000901:
              ceoID: 3000903
              description:
                de: Sie testen alles.
                en: They test everything.
              enemyID: 1000902
              extent: R
              factionID: 500901
              friendID: 1000902
              iconID: 2001
              mainActivityID: 18
              memberLimit: 50
              minSecurity: 0.5
              minimumJoinStanding: 1
              name:
                de: Testwerke
                en: Testing Works
                ru: Испытательные заводы
              raceID: 1
              secondaryActivityID: 19
              size: L
              solarSystemID: 30000901
              stationID: 60000901
              taxRate: 0.11
              tickerName: TSTW
            1000902:
              deleted: true
              name:
                en: Practice Logistics
                fr: Logistique d'entraînement
              tickerName: PRLG
            """,

        ["industryModifierSources.yaml"] = """
            35825:
              manufacturing:
                material:
                - dogmaAttributeID: 2600
                time:
                - dogmaAttributeID: 2602
                  filterID: 1
                - dogmaAttributeID: 2602
                  filterID: 3
              research_time:
                time:
                - dogmaAttributeID: 2603
            """,

        ["races.yaml"] = """
            1:
              description:
                de: Leute, die testen.
                en: People who test.
              iconID: 1439
              name:
                de: Testvolk
                en: Testfolk
              shipTypeID: 587001
            2:
              description: They mock.
              name: Mockers
            """,

        ["metaGroups.yaml"] = """
            1:
              color:
                b: 0.0
                g: 0.5
                r: 1.0
              description:
                en: The first kind.
                fr: Le premier genre.
              iconID: 21
              iconSuffix: t1
              name:
                de: Übung I
                en: Practice I
            2:
              name: Practice II
            """,

        ["certificates.yaml"] = """
            101:
              description:
                de: Wissen, wie man testet.
                en: Know how to test.
              groupID: 255
              name:
                de: Testgrundlagen
                en: Testing Basics
              recommendedFor:
              - 587001
              - 587001
              - 587002
              skillTypes:
                3380:
                  advanced: 4
                  basic: 1
                  elite: 5
                  improved: 3
                  standard: 2
                3402:
                  advanced: 3
                  basic: 0
                  elite: 4
                  improved: 2
                  standard: 1
            102:
              groupID: 255
              name: Mock Mastery
            """,

        ["compressibleTypes.yaml"] = """
            34001:
              compressedTypeID: 0
            34002:
              compressedTypeID: 62001
            """,

        ["accountingEntryTypes.yaml"] = """
            1:
              description:
                de: Handel zwischen Spielern.
                en: Trading between players.
              internalName: player_trading
              journalMessage:
                de: '{name1} handelte mit {name2}'
                en: '{name1} traded with {name2}'
              name:
                de: Spielerhandel
                en: Player Trading
            2:
              internalName: market_fine
              name: Market Fine
            """,

        ["typeMaterials.yaml"] = """
            34002:
              materials:
              - materialTypeID: 34001
                quantity: 415
              - materialTypeID: 2268
                quantity: 3
            587002:
              materials:
              - materialTypeID: 34001
                quantity: 9000
              randomizedMaterials:
              - materialTypeID: 34002
                quantityMax: 5
                quantityMin: 1
            """,

        ["planetSchematics.yaml"] = """
            65:
              cycleTime: 1800
              name:
                de: Testiumpaste
                en: Testium Paste
              pins:
              - 2470
              - 2472
              - 2470
              types:
                34001:
                  isInput: true
                  quantity: 40
                2268:
                  isInput: false
                  quantity: 5
            66:
              cycleTime: 3600
              nameID:
                en: Mock Fiber
                zh: 模拟纤维
              pins:
              - 2471
              types:
                2268:
                  isInput: true
                  quantity: 3000
            """,

        ["icons.yaml"] = """
            21:
              iconFile: res:/ui/texture/icons/test_21.png
            22:
              iconFile: res:/ui/texture/icons/test_22.png
              obsolete: true
            """,

        ["graphics.yaml"] = """
            4001:
              graphicFile: res:/dx9/model/ship/test/skiff.red
              sofFactionName: testfaction
              sofHullName: tst_skiff
            4002:
              iconFolder: res:/ui/texture/icons/test
            """,

        ["skins.yaml"] = """
            9001:
              internalName: Practice Red
              skinMaterialID: 77
              types:
              - 587001
              - 587002
              - 587001
              visibleTranquility: true
            9002:
              internalName: Practice Blue
              types:
              - 587001
            """,

        ["skinLicenses.yaml"] = """
            70001:
              duration: -1
              licenseTypeID: 70001
              skinID: 9001
            70002:
              duration: 30
              licenseTypeID: 70002
              skinID: 9002
            """,

        // ── Files no typed stage reads: SdeCompleteness keeps each in a table of its own ──────────

        ["typeBonus.yaml"] = """
            587001:
              flavour:
                de: Zum Üben gemacht.
                en: Made for practice.
              iconID: 21
              roleBonuses:
              - bonus: 50
                bonusText:
                  de: Bonus auf Tests
                  en: bonus to tests
            587002:
              iconID: 22
            """,

        // A field named like the key column, and a localised name: two columns, the English and all.
        ["landmarks.yaml"] = """
            1:
              id: 1
              name:
                en: The Test Spire
                fr: La flèche d'essai
              position:
              - 1.0
              - 2.0
              - 3.0
            """,

        // Keys that are text, values that are plain.
        ["translationLanguages.yaml"] = """
            de: German
            en: English
            """,

        // Numbers as keys: not a block of named fields, so kept whole.
        ["masteries.yaml"] = """
            587001:
              0:
              - 96
              1:
              - 96
              - 139
            """,

        // Named like a table the model has: kept beside it, never in it.
        ["names.yaml"] = """
            1:
              note: kept beside the model's own table
            """,

        // An anchor and an alias, which the SDE has never used: the alias is stepped over.
        ["anchors.yaml"] = """
            1:
              shape: &shape
                size: 3
            2:
              shape: *shape
            """,

        // A record that is itself a piece of localised text.
        ["systemNotes.yaml"] = """
            30000901:
              de: Beschäftigt
              en: Busy
            """,

        // The build stamp, and a file in a folder: neither is a table.
        ["_sde.yaml"] = """
            _key: sde
            buildNumber: 1001
            """,
        ["notes/readme.yaml"] = """
            1:
              text: not at the root
            """,
    };

    /// <summary>
    /// The second import's SDE: the same records, a newer build, and what makes an import "complete,
    /// but worth a look" — files that keep nothing, one whose keys repeat, a star with no row to
    /// keep a field on.
    /// </summary>
    public static Dictionary<string, string> FlatWithOddities()
    {
        var files = Flat();
        files["emptyFile.yaml"] = "";
        files["listFile.yaml"] = """
            - first
            - second
            """;
        files["dupKeys.yaml"] = """
            1:
              a: 1
            1:
              a: 2
            """;
        files["mapStars.yaml"] += "\n" + """
            40000999:
              note: a star of no type, which the typed import leaves out
              solarSystemID: 30000902
              typeID: 0
            """;
        return files;
    }

    /// <summary>
    /// The SDE as CCP shipped it before: files under sde/fsd/, the map as one folder per region,
    /// constellation and system, stations and attribute categories as lists under sde/bsd/.
    /// </summary>
    public static Dictionary<string, string> Nested()
    {
        var flat = Flat();
        string[] flatOnly =
        [
            "dogmaAttributeCategories.yaml", "mapRegions.yaml", "mapConstellations.yaml", "mapSolarSystems.yaml",
            "mapStars.yaml", "mapStargates.yaml", "mapPlanets.yaml", "mapMoons.yaml", "mapAsteroidBelts.yaml",
            "planetResources.yaml", "npcStations.yaml", "stationServices.yaml", "stationOperations.yaml",
            "notes/readme.yaml",
        ];
        var files = flat.Where(kv => !flatOnly.Contains(kv.Key))
                        .ToDictionary(kv => "sde/fsd/" + kv.Key, kv => kv.Value, StringComparer.Ordinal);

        // A list, as the BSD tables were — with one id named twice, and one entry with no id.
        files["sde/bsd/dgmAttributeCategories.yaml"] = """
            - categoryID: 1
              categoryName: Fitting
              name: Fitting
            - categoryID: 7
              name: Structure
            - categoryID: 7
              name: Structure again
            - name: No id at all
            """;
        files["sde/bsd/staStations.yaml"] = """
            - constellationID: 20000901
              corporationID: 1000901
              regionID: 10000901
              reprocessingEfficiency: 0.5
              reprocessingStationsTake: 0.05
              security: 0.85
              solarSystemID: 30000901
              stationID: 60000901
              stationName: MadeUpPrime I - Testing Works Practice Plant
              stationTypeID: 1529
            - constellationID: 20000901
              corporationID: 1000902
              regionID: 10000901
              reprocessingEfficiency: 0.5
              reprocessingStationsTake: 0.05
              security: -0.25
              solarSystemID: 30000902
              stationID: 60000904
              stationName: TestiumGate - Practice Logistics
              stationTypeID: 1529
            """;

        const string u = "sde/fsd/universe/";
        files[u + "eve/MadeUpReach/region.yaml"] = """
            factionID: 500901
            regionID: 10000901
            """;
        files[u + "eve/MadeUpReach/TestCluster/constellation.yaml"] = "constellationID: 20000901\n";
        files[u + "eve/MadeUpReach/TestCluster/MadeUpPrime/solarsystem.yaml"] = """
            factionID: 500901
            planets:
              40000910:
                asteroidBelts:
                  40000920:
                    position: {x: 1.0e+11, y: 1.0e+9, z: 2.0e+10}
                    typeID: 2017
                celestialIndex: 1
                moons:
                  40000911:
                    position: {x: 1.001e+11, y: 0.0, z: 2.0e+10}
                    typeID: 14
                position: {x: 1.0e+11, y: 0.0, z: 2.0e+10}
                typeID: 2016
            security: 0.85
            solarSystemID: 30000901
            stargates:
              50000901:
                destination: 50000902
                position: {x: 1.0e+12, y: 2.0e+11, z: 3.0e+11}
                typeID: 29624
            """;
        files[u + "eve/MadeUpReach/TestCluster/TestiumGate/solarsystem.yaml"] = """
            security: -0.25
            solarSystemID: 30000902
            stargates:
              50000902:
                destination: 50000901
                position: {x: -1.0e+12, y: 0.0, z: 5.0e+11}
                typeID: 29624
            """;
        files[u + "wormhole/UnmappedHollow/region.yaml"] = "regionID: 11000901\n";
        files[u + "wormhole/UnmappedHollow/HollowCluster/constellation.yaml"] = "constellationID: 21000901\n";
        files[u + "wormhole/UnmappedHollow/HollowCluster/HollowDeep/solarsystem.yaml"] = """
            security: -1.0
            solarSystemID: 31000901
            """;
        // Left out, each for its own reason: a constellation whose region has no file, a system
        // whose constellation has none, and a file at no depth the walk reads.
        files[u + "eve/GhostRegion/LostCluster/constellation.yaml"] = "constellationID: 20000999\n";
        files[u + "eve/MadeUpReach/NoCluster/Stray/solarsystem.yaml"] = "solarSystemID: 30000999\nsecurity: 0.1\n";
        files[u + "eve/MadeUpReach/landmark.yaml"] = "landmarkID: 1\n";
        return files;
    }

    /// <summary>The files as the archive CCP serves: a zip.</summary>
    public static byte[] Zip(IReadOnlyDictionary<string, string> files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                using var s = entry.Open();
                var bytes = new UTF8Encoding(false).GetBytes(text.Replace("\r\n", "\n"));
                s.Write(bytes);
            }
        return ms.ToArray();
    }

    /// <summary>ESI's English name for each NPC station, as /universe/names/ answers.</summary>
    public static Dictionary<long, string> StationNames() => new()
    {
        [60000901] = "Made-Up Prime I - Testing Works Practice Plant",
        [60000902] = "Made-Up Prime I - Moon 1 - Practice Logistics",
        [60000903] = "Made-Up Prime IV (Testbed) - Testing Works",
        [60000904] = "Testium Gate - Testing Works",
        [60000905] = "Made-Up Prime I - Asteroid Belt 1 - Practice Logistics",
    };

    /// <summary>Rows each typed table holds after an import of <see cref="Flat"/>, worked out by hand.</summary>
    public static readonly IReadOnlyDictionary<string, long> Expected = new Dictionary<string, long>(StringComparer.Ordinal)
    {
        ["SdeCategories"] = 3, ["SdeGroups"] = 5, ["SdeMarketGroups"] = 2, ["SdeTypes"] = 11,
        ["SdeDogmaAttributeCategories"] = 3, ["SdeDogmaAttributes"] = 5, ["SdeDogmaEffects"] = 3,
        ["SdeDogmaEffectModifiers"] = 4, ["SdeTypeDogmaAttributes"] = 4, ["SdeTypeDogmaEffects"] = 3,
        ["SdeFighterAbilities"] = 2, ["SdeFighterTypeAbilities"] = 2, ["SdeDbuffs"] = 2, ["SdeDbuffModifiers"] = 4,
        ["SdeBlueprints"] = 2, ["SdeBlueprintMaterials"] = 4, ["SdeBlueprintProducts"] = 3, ["SdeBlueprintSkills"] = 2,
        ["SdeRegions"] = 2, ["SdeConstellations"] = 2, ["SdeSolarSystems"] = 3, ["SdeStargates"] = 2,
        ["SdeCelestials"] = 12, ["SdePlanetResources"] = 2, ["SdeStations"] = 5, ["SdeStationServices"] = 2,
        ["SdeStationOperations"] = 2, ["SdeStationOperationServices"] = 3, ["SdeAgentTypes"] = 2,
        ["SdeCorpDivisions"] = 2, ["SdeAgents"] = 2, ["SdeFactions"] = 2, ["SdeNpcCorporations"] = 2,
        ["SdeIndustryModifierSources"] = 3, ["SdeRaces"] = 2, ["SdeMetaGroups"] = 2, ["SdeCertificates"] = 2,
        ["SdeCertificateSkills"] = 2, ["SdeCertificateRecommendations"] = 2, ["SdeCompressibleTypes"] = 1,
        ["SdeAccountingEntryTypes"] = 2, ["SdeTypeMaterials"] = 3, ["SdePlanetSchematics"] = 2,
        ["SdePlanetSchematicTypes"] = 3, ["SdePlanetSchematicPins"] = 3, ["SdePlanetTypeResources"] = 1,
        ["SdeDogmaUnits"] = 2, ["SdeIcons"] = 2, ["SdeGraphics"] = 2, ["SdeSkins"] = 2, ["SdeSkinTypes"] = 3,
        ["SdeSkinLicenses"] = 2,
        // Names: see Scenarios.Names for the German ones, kind by kind. Descriptions: the published
        // types' 5, market groups' 2, factions' 2, one each for NPC corporation, race, certificate,
        // meta group, fighter ability tooltip, accounting entry and journal line.
        ["SdeTexts"] = 16,
        // Names in the other languages, where they differ from the English: 32 German (see
        // Scenarios.NamesAsync), 8 French, and the rest.
        ["SdeNames"] = 81,
        // The tables SdeCompleteness makes for the files above that nothing typed reads.
        ["SdeTypeBonus"] = 2, ["SdeLandmarks"] = 1, ["SdeTranslationLanguages"] = 2, ["SdeMasteries"] = 1,
        ["SdeNamesFile"] = 1, ["SdeAnchors"] = 2, ["SdeSystemNotes"] = 1, ["SdeTypeMaterialsExtra"] = 1,
        ["SdeNpcCharacters"] = 3,
    };
}
