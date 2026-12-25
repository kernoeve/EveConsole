using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// Killmails and battles.
public partial class AppDbContext
{
    private static void ConfigureKills(ModelBuilder mb)
    {
        mb.Entity<KillMailRef>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.KillMailId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("EsiKillMailRefs"); });

        mb.Entity<KillMailDetail>(e => {
            e.HasKey(x => x.KillMailId);
            e.Property(x => x.KillMailId).ValueGeneratedNever();
            e.HasIndex(x => x.KillMailTime);
            e.HasIndex(x => x.SolarSystemId);
            e.ToTable("KillMailDetails"); });

        mb.Entity<KillMailAttacker>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.AllianceId, x.KillMailId, x.CorporationId }).HasDatabaseName("IX_KillMailAttackers_Alliance");
            e.HasIndex(x => new { x.CharacterId, x.KillMailId }).HasDatabaseName("IX_KillMailAttackers_CharacterId");
            e.HasIndex(x => new { x.CorporationId, x.KillMailId, x.CharacterId }).HasDatabaseName("IX_KillMailAttackers_Corp");
            e.HasIndex(x => x.KillMailId);
            e.ToTable("KillMailAttackers"); });

        mb.Entity<KillMailItem>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.HasIndex(x => x.KillMailId);
            e.ToTable("KillMailItems"); });

        mb.Entity<ZkbKillFlag>(e => {
            e.HasKey(x => x.KillMailId);
            e.Property(x => x.KillMailId).ValueGeneratedNever();
            e.ToTable("ZkbKillFlags"); });

        // The battles the user defined and kept.
        mb.Entity<SavedBattle>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("SavedBattles"); });
    }
}
