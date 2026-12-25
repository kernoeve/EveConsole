using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// The Worklist's settings and what has been done with each item.
public partial class AppDbContext
{
    private static void ConfigureWorklist(ModelBuilder mb)
    {
        mb.Entity<WorklistMarketAlt>(e => {
            e.HasKey(x => x.Id);
            // One character per location: the desk answers "who works here", and two
            // answers for one station is not a routing rule, it is an ambiguity.
            e.HasIndex(x => x.LocationId).IsUnique(); });

        mb.Entity<WorklistInvRule>(e => {
            e.HasKey(x => x.Id); });

        mb.Entity<WorklistCorpAlt>(e => {
            e.HasKey(x => x.Id);
            // One maintainer per corporation, for the same reason a station has one trader.
            e.HasIndex(x => x.CorporationId).IsUnique(); });

        mb.Entity<WorklistStationLevel>(e => {
            e.HasKey(x => x.Id);
            // One row per group per station; a station may hold several groups.
            e.HasIndex(x => new { x.GroupId, x.LocationId }).IsUnique(); });

        mb.Entity<WorklistCharacterLevel>(e => {
            e.HasKey(x => x.Id);
            // One row per group per character per station.
            e.HasIndex(x => new { x.GroupId, x.LocationId, x.CharacterId }).IsUnique()
             .HasDatabaseName("IX_WorklistCharacterLevels_Group_Location_Character"); });

        mb.Entity<WorklistIndyScopeStation>(e => {
            e.HasKey(x => x.Id);
            // One row per station: adding Jita twice is not two scopes.
            e.HasIndex(x => x.LocationId).IsUnique(); });

        mb.Entity<WorklistIndyChar>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CharacterId).IsUnique(); });

        mb.Entity<WorklistItemState>(e => {
            e.HasKey(x => x.Key); });
    }
}
