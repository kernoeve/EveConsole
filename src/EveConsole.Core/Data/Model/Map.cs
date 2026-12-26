using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// What the map draws: jumps, kills, sovereignty, industry, incursions, wormholes, bridges and routes.
public partial class AppDbContext
{
    private static void ConfigureMap(ModelBuilder mb)
    {
        // Map statistics. Every hourly table is keyed by (Bucket, …) so that a row
        // written by the live ESI poll and the same row recovered later from the EVE Ref
        // archive collide on the primary key instead of duplicating.
        mb.Entity<MapSystemJump>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId });
            e.HasIndex(x => x.Bucket);
            e.ToTable("MapSystemJumps"); });

        mb.Entity<MapSystemKill>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId });
            e.HasIndex(x => x.Bucket);
            e.ToTable("MapSystemKills"); });

        mb.Entity<MapSystemDaily>(e => {
            e.HasKey(x => new { x.Day, x.SystemId });
            e.HasIndex(x => x.Day);
            e.ToTable("MapSystemDailies"); });

        mb.Entity<MapSovereignty>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId });
            e.HasIndex(x => x.Bucket);
            e.ToTable("MapSovereignties"); });

        mb.Entity<MapSovStructure>(e => {
            e.HasKey(x => new { x.Bucket, x.StructureId });
            e.HasIndex(x => x.SystemId);
            e.ToTable("MapSovStructures"); });

        mb.Entity<MapIndustryIndex>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId, x.Activity });
            e.ToTable("MapIndustryIndices"); });

        mb.Entity<MapFactionWarfare>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId });
            e.ToTable("MapFactionWarfares"); });

        mb.Entity<MapIncursion>(e => {
            e.HasKey(x => new { x.Bucket, x.ConstellationId });
            e.ToTable("MapIncursions"); });

        mb.Entity<MapStatBucket>(e => {
            e.HasKey(x => new { x.Dataset, x.Bucket });
            e.ToTable("MapStatBuckets"); });

        mb.Entity<CharacterRoute>(e => {
            // One row per character: a route sent replaces the one before.
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("CharacterRoutes"); });

        mb.Entity<EveScoutConnection>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EveScoutConnections"); });

        mb.Entity<EveScoutStorm>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EveScoutStorms"); });

        mb.Entity<ManualJumpBridge>(e => {
            e.HasKey(x => x.Id);
            // One row per pair: From is always the lower system id, so the pair entered the other
            // way round is refused rather than stored twice.
            e.HasIndex(x => new { x.FromSystemId, x.ToSystemId }).IsUnique()
             .HasDatabaseName("IX_ManualJumpBridges_Pair"); });

        mb.Entity<SystemSignature>(e => {
            e.HasKey(x => x.Id);
            // A signature once in its system, though two PCs paste the same list at once.
            e.HasIndex(x => new { x.SystemId, x.Code }).IsUnique(); });
    }
}
