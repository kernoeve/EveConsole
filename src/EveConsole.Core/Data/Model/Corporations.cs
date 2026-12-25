using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// What ESI says about a corporation: members, titles, mining and projects.
public partial class AppDbContext
{
    private static void ConfigureCorporations(ModelBuilder mb)
    {
        mb.Entity<CorpDivision>(e => {
            e.HasKey(x => new { x.CorporationId, x.Division, x.DivisionType });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("EsiCorpDivisions"); });

        mb.Entity<CorpMember>(e => {
            e.HasKey(x => new { x.CorporationId, x.CharacterId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCorpMembers"); });

        mb.Entity<CorpMemberTracking>(e => {
            e.HasKey(x => new { x.CorporationId, x.CharacterId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCorpMemberTracking"); });

        mb.Entity<CorpMemberSession>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.CorporationId, x.CharacterId, x.LogonDate }).IsUnique()
             .HasDatabaseName("IX_EsiCorpMemberSessions_Key");
            e.ToTable("EsiCorpMemberSessions"); });

        mb.Entity<CorpMemberRole>(e => {
            e.HasKey(x => new { x.CorporationId, x.CharacterId, x.Role, x.RoleType });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCorpMemberRoles"); });

        mb.Entity<CorpTitle>(e => {
            e.HasKey(x => new { x.CorporationId, x.TitleId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.TitleId).ValueGeneratedNever();
            e.ToTable("EsiCorpTitles"); });

        mb.Entity<CorpMedal>(e => {
            e.HasKey(x => new { x.CorporationId, x.MedalId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.MedalId).ValueGeneratedNever();
            e.ToTable("EsiCorpMedals"); });

        mb.Entity<CorpFacility>(e => {
            e.HasKey(x => new { x.CorporationId, x.FacilityId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.FacilityId).ValueGeneratedNever();
            e.ToTable("EsiCorpFacilities"); });

        mb.Entity<CorpMiningExtraction>(e => {
            e.HasKey(x => new { x.CorporationId, x.MoonId, x.StructureId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.MoonId).ValueGeneratedNever();
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EsiCorpMiningExtractions"); });

        mb.Entity<CorpMiningObserver>(e => {
            e.HasKey(x => new { x.CorporationId, x.ObserverId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.ObserverId).ValueGeneratedNever();
            e.ToTable("EsiCorpMiningObservers"); });

        // A new table rather than a new key on the old one: SQLite cannot change a primary key,
        // and the carry-over in Data/Legacy moves the old rows across once.
        // The date third, so replacing an observer's recent days is a range on the key.
        mb.Entity<CorpMiningLedgerEntry>(e => {
            e.HasKey(x => new { x.CorporationId, x.ObserverId, x.LastUpdated, x.CharacterId,
                                x.RecordedCorporationId, x.TypeId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.ObserverId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.RecordedCorporationId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("EsiCorpMiningLedgerDays"); });

        mb.Entity<CorpProject>(e => {
            e.HasKey(x => new { x.CorporationId, x.ProjectId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.ProjectId).ValueGeneratedNever();
            e.ToTable("EsiCorpProjects"); });

        mb.Entity<CorpProjectContributor>(e => {
            e.HasKey(x => new { x.CorporationId, x.ProjectId, x.CharacterId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.ProjectId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCorpProjectContributors"); });

        mb.Entity<CorpTop10Exclude>(e => {
            e.HasKey(x => new { x.EntityId, x.EntityType });
            e.Property(x => x.EntityId).ValueGeneratedNever();
            e.ToTable("CorpTop10Excludes"); });
    }
}
