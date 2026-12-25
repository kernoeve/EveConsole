using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// Structures, starbases and skyhooks: ESI's record of them, and the app's own.
public partial class AppDbContext
{
    private static void ConfigureStructures(ModelBuilder mb)
    {
        mb.Entity<CorpStructure>(e => {
            e.HasKey(x => new { x.CorporationId, x.StructureId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EsiCorpStructures"); });

        mb.Entity<StructureName>(e => {
            e.HasKey(x => x.StructureId);
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.HasIndex(x => x.SolarSystemId);
            e.ToTable("EsiStructureNames"); });

        mb.Entity<StructureNameFailure>(e => {
            e.HasKey(x => x.StructureId);
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EsiStructureNameFailures"); });

        // The app's own structure record. StructureId is the in-game location id, so it is never
        // generated — a row's identity is the structure it describes.
        mb.Entity<Structure>(e => {
            e.HasKey(x => x.StructureId);
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("Structures"); });

        mb.Entity<StructureFitting>(e => {
            e.HasKey(x => x.Id);
            // One module per slot: the unique index is what stops a double-click leaving two
            // modules in the same hole.
            e.HasIndex(x => new { x.StructureId, x.Band, x.SlotIndex }).IsUnique()
             .HasDatabaseName("IX_StructureFittings_Slot");
            e.ToTable("StructureFittings"); });

        mb.Entity<EveRefStructure>(e => {
            e.HasKey(x => x.StructureId);
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EveRefStructures"); });

        mb.Entity<IndyStructureService>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.StructureId);
            e.ToTable("IndyStructureServices"); });

        mb.Entity<CorpStarbase>(e => {
            e.HasKey(x => new { x.CorporationId, x.StarbaseId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StarbaseId).ValueGeneratedNever();
            e.ToTable("EsiCorpStarbases"); });

        mb.Entity<CorpStructureService>(e => {
            e.HasKey(x => new { x.CorporationId, x.StructureId, x.Name });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EsiCorpStructureServices"); });

        mb.Entity<CorpStarbaseDetail>(e => {
            e.HasKey(x => new { x.CorporationId, x.StarbaseId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StarbaseId).ValueGeneratedNever();
            e.ToTable("EsiCorpStarbaseDetails"); });

        mb.Entity<CorpFuelBay>(e => {
            e.HasKey(x => new { x.CorporationId, x.LocationId, x.TypeId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.LocationId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("EsiCorpFuelBays"); });

        mb.Entity<CorpStructureFit>(e => {
            e.HasKey(x => new { x.CorporationId, x.StructureTypeId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StructureTypeId).ValueGeneratedNever();
            e.ToTable("CorpStructureFits"); });

        mb.Entity<CorpSkyhook>(e => {
            e.HasKey(x => new { x.CorporationId, x.SkyhookId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.SkyhookId).ValueGeneratedNever();
            e.ToTable("EsiCorpSkyhooks"); });

        mb.Entity<CorpSkyhookReagent>(e => {
            e.HasKey(x => new { x.CorporationId, x.SkyhookId, x.TypeId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.SkyhookId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("EsiCorpSkyhookReagents"); });
    }
}
