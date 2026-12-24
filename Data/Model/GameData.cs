using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// The game's own data: CCP's static data export (Sde…) and Hoboleaks (Hobo…). Both are emptied and filled again by their imports.
public partial class AppDbContext
{
    private static void ConfigureGameData(ModelBuilder mb)
    {
        // SDE build metadata — single row, always Id = 1.
        mb.Entity<SdeBuildInfo>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); });

        // SDE tables — PKs are always supplied from YAML, never auto-generated.
        mb.Entity<SdeCategory>(e => {
            e.HasKey(x => x.CategoryId);
            e.Property(x => x.CategoryId).ValueGeneratedNever(); });

        mb.Entity<SdeGroup>(e => {
            e.HasKey(x => x.GroupId);
            e.Property(x => x.GroupId).ValueGeneratedNever(); });

        mb.Entity<SdeType>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<SdeMarketGroup>(e => {
            e.HasKey(x => x.MarketGroupId);
            e.Property(x => x.MarketGroupId).ValueGeneratedNever(); });

        mb.Entity<SdeDogmaAttributeCategory>(e => {
            e.HasKey(x => x.CategoryId);
            e.Property(x => x.CategoryId).ValueGeneratedNever(); });

        mb.Entity<SdeDogmaAttribute>(e => {
            e.HasKey(x => x.AttributeId);
            e.Property(x => x.AttributeId).ValueGeneratedNever(); });

        mb.Entity<SdeDogmaEffect>(e => {
            e.HasKey(x => x.EffectId);
            e.Property(x => x.EffectId).ValueGeneratedNever(); });

        mb.Entity<SdeFighterAbility>(e => {
            e.HasKey(x => x.AbilityId);
            e.Property(x => x.AbilityId).ValueGeneratedNever(); });
        mb.Entity<SdeFighterTypeAbility>(e => {
            e.HasKey(x => new { x.TypeId, x.Slot });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.Slot).ValueGeneratedNever(); });
        mb.Entity<SdeDbuff>(e => {
            e.HasKey(x => x.DbuffId);
            e.Property(x => x.DbuffId).ValueGeneratedNever(); });
        mb.Entity<SdeDbuffModifier>(e => {
            e.HasKey(x => new { x.DbuffId, x.Ordinal });
            e.Property(x => x.DbuffId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever(); });
        mb.Entity<SdeDogmaEffectModifier>(e => {
            e.HasKey(x => new { x.EffectId, x.Ordinal });
            e.Property(x => x.EffectId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever(); });

        mb.Entity<SdeTypeDogmaAttribute>(e => {
            e.HasKey(x => new { x.TypeId, x.AttributeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.AttributeId).ValueGeneratedNever(); });

        mb.Entity<SdeTypeDogmaEffect>(e => {
            e.HasKey(x => new { x.TypeId, x.EffectId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.EffectId).ValueGeneratedNever(); });

        mb.Entity<SdeBlueprint>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<SdeBlueprintMaterial>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.MaterialTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.MaterialTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeBlueprintProduct>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.ProductTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.ProductTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeBlueprintSkill>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.SkillTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.SkillTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeRegion>(e => {
            e.HasKey(x => x.RegionId);
            e.Property(x => x.RegionId).ValueGeneratedNever(); });

        mb.Entity<SdeConstellation>(e => {
            e.HasKey(x => x.ConstellationId);
            e.Property(x => x.ConstellationId).ValueGeneratedNever(); });

        mb.Entity<SdeSolarSystem>(e => {
            e.HasKey(x => x.SolarSystemId);
            e.Property(x => x.SolarSystemId).ValueGeneratedNever(); });

        mb.Entity<SdeAgent>(e => {
            e.HasKey(x => x.AgentId);
            e.Property(x => x.AgentId).ValueGeneratedNever();
            e.HasIndex(x => x.LocationId).HasDatabaseName("IX_SdeAgents_Location");
            e.ToTable("SdeAgents"); });

        mb.Entity<SdeAgentType>(e => {
            e.HasKey(x => x.AgentTypeId);
            e.Property(x => x.AgentTypeId).ValueGeneratedNever();
            e.ToTable("SdeAgentTypes"); });

        mb.Entity<SdeCorpDivision>(e => {
            e.HasKey(x => x.DivisionId);
            e.Property(x => x.DivisionId).ValueGeneratedNever();
            e.ToTable("SdeCorpDivisions"); });

        mb.Entity<SdePlanetResource>(e => {
            e.HasKey(x => x.PlanetId);
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.ToTable("SdePlanetResources"); });

        mb.Entity<SdeStargate>(e => {
            e.HasKey(x => x.StargateId);
            e.Property(x => x.StargateId).ValueGeneratedNever(); });

        mb.Entity<SdeCelestial>(e => {
            e.HasKey(x => x.ItemId);
            e.Property(x => x.ItemId).ValueGeneratedNever();
            e.HasIndex(x => x.SolarSystemId).HasDatabaseName("IX_SdeCelestials_System"); });

        mb.Entity<SdeStation>(e => {
            e.HasKey(x => x.StationId);
            e.Property(x => x.StationId).ValueGeneratedNever(); });

        mb.Entity<SdeStationService>(e => {
            e.HasKey(x => x.ServiceId);
            e.Property(x => x.ServiceId).ValueGeneratedNever(); });

        mb.Entity<SdeStationOperation>(e => {
            e.HasKey(x => x.OperationId);
            e.Property(x => x.OperationId).ValueGeneratedNever(); });

        mb.Entity<SdeStationOperationService>(e => {
            e.HasKey(x => new { x.OperationId, x.ServiceId });
            e.Property(x => x.OperationId).ValueGeneratedNever(); });

        mb.Entity<SdeFaction>(e => {
            e.HasKey(x => x.FactionId);
            e.Property(x => x.FactionId).ValueGeneratedNever(); });

        mb.Entity<SdeIndustryModifierSource>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.BonusKind, x.DogmaAttributeId });
            e.ToTable("SdeIndustryModifierSources"); });

        mb.Entity<SdeNpcCorporation>(e => {
            e.HasKey(x => x.CorporationId);
            e.Property(x => x.CorporationId).ValueGeneratedNever(); });

        mb.Entity<SdeRace>(e => {
            e.HasKey(x => x.RaceId);
            e.Property(x => x.RaceId).ValueGeneratedNever(); });

        mb.Entity<SdeMetaGroup>(e => {
            e.HasKey(x => x.MetaGroupId);
            e.Property(x => x.MetaGroupId).ValueGeneratedNever(); });

        mb.Entity<SdeCertificate>(e => {
            e.HasKey(x => x.CertificateId);
            e.Property(x => x.CertificateId).ValueGeneratedNever(); });
        mb.Entity<SdeCertificateSkill>(e => {
            e.HasKey(x => new { x.CertificateId, x.SkillTypeId });
            e.Property(x => x.CertificateId).ValueGeneratedNever();
            e.Property(x => x.SkillTypeId).ValueGeneratedNever(); });
        mb.Entity<SdeCertificateRecommendation>(e => {
            e.HasKey(x => new { x.CertificateId, x.ShipTypeId });
            e.Property(x => x.CertificateId).ValueGeneratedNever();
            e.Property(x => x.ShipTypeId).ValueGeneratedNever(); });
        mb.Entity<SdeCompressibleType>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });
        mb.Entity<SdeAccountingEntryType>(e => {
            e.HasKey(x => x.EntryTypeId);
            e.Property(x => x.EntryTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeTypeMaterial>(e => {
            e.HasKey(x => new { x.TypeId, x.MaterialTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.MaterialTypeId).ValueGeneratedNever(); });

        mb.Entity<SdePlanetSchematic>(e => {
            e.HasKey(x => x.SchematicId);
            e.Property(x => x.SchematicId).ValueGeneratedNever(); });

        mb.Entity<SdePlanetSchematicType>(e => {
            e.HasKey(x => new { x.SchematicId, x.TypeId });
            e.Property(x => x.SchematicId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<SdePlanetSchematicPin>(e => {
            e.HasKey(x => new { x.SchematicId, x.PinTypeId });
            e.Property(x => x.SchematicId).ValueGeneratedNever();
            e.Property(x => x.PinTypeId).ValueGeneratedNever(); });

        mb.Entity<SdePlanetTypeResource>(e => {
            e.HasKey(x => new { x.PlanetTypeId, x.ResourceTypeId });
            e.Property(x => x.PlanetTypeId).ValueGeneratedNever();
            e.Property(x => x.ResourceTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeDogmaUnit>(e => {
            e.HasKey(x => x.UnitId);
            e.Property(x => x.UnitId).ValueGeneratedNever(); });

        mb.Entity<SdeIcon>(e => {
            e.HasKey(x => x.IconId);
            e.Property(x => x.IconId).ValueGeneratedNever(); });

        mb.Entity<SdeGraphic>(e => {
            e.HasKey(x => x.GraphicId);
            e.Property(x => x.GraphicId).ValueGeneratedNever(); });

        mb.Entity<SdeSkin>(e => {
            e.HasKey(x => x.SkinId);
            e.Property(x => x.SkinId).ValueGeneratedNever(); });

        mb.Entity<SdeSkinType>(e => {
            e.HasKey(x => new { x.SkinId, x.TypeId });
            e.Property(x => x.SkinId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<SdeSkinLicense>(e => {
            e.HasKey(x => x.LicenseTypeId);
            e.Property(x => x.LicenseTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeName>(e => {
            e.HasKey(x => new { x.Kind, x.Id, x.Lang });
            e.Property(x => x.Kind).ValueGeneratedNever();
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("SdeNames"); });

        mb.Entity<SdeText>(e => {
            e.HasKey(x => new { x.Kind, x.Id, x.Lang });
            e.Property(x => x.Kind).ValueGeneratedNever();
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("SdeTexts"); });

        mb.Entity<HoboBuildInfo>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprint>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprintActivity>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity });
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprintMaterial>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.MaterialTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.MaterialTypeId).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprintProduct>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.ProductTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.ProductTypeId).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprintSkill>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.SkillTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.SkillTypeId).ValueGeneratedNever(); });

        mb.Entity<HoboTypeMaterial>(e => {
            e.HasKey(x => new { x.TypeId, x.MaterialTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.MaterialTypeId).ValueGeneratedNever(); });

        mb.Entity<HoboRepackagedVolume>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<HoboCompressibleType>(e => {
            e.HasKey(x => x.SourceTypeId);
            e.Property(x => x.SourceTypeId).ValueGeneratedNever(); });
    }
}
