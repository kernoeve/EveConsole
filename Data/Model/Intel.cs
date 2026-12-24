using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// The game's own logs, and the intel read out of them.
public partial class AppDbContext
{
    private static void ConfigureIntel(ModelBuilder mb)
    {
        mb.Entity<GameLogFile>(e => {
            e.HasKey(x => x.Path);
            e.Property(x => x.Path).ValueGeneratedNever(); });

        mb.Entity<GameLogEvent>(e => {
            e.HasKey(x => x.Id);
            // Re-importing a file must not duplicate rows.
            e.HasIndex(x => new { x.SourceFile, x.LineNumber }).IsUnique();
            e.HasIndex(x => x.OccurredAt);
            e.HasIndex(x => new { x.CharacterId, x.Kind }); });

        mb.Entity<ChatLogFile>(e => {
            e.HasKey(x => x.Path);
            e.Property(x => x.Path).ValueGeneratedNever(); });

        mb.Entity<ChatMessage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SourceFile, x.LineNumber }).IsUnique();
            e.HasIndex(x => x.OccurredAt);
            // Also what the import's duplicate check reads: the same conversation logged by a
            // second character, or imported from another PC's folder, is found by channel and
            // time rather than by file, which cannot see across files at all.
            e.HasIndex(x => new { x.ChannelName, x.OccurredAt }); });

        mb.Entity<IntelReport>(e => {
            e.HasKey(x => x.Id);
            // Re-parsing cannot duplicate. Partial: a paste has no chat message behind it and is
            // stored with ChatMessageId 0, any number of times.
            e.HasIndex(x => x.ChatMessageId).IsUnique().HasFilter("\"ChatMessageId\" > 0")
             .HasDatabaseName("IX_IntelReports_ChatMessage");
            e.HasIndex(x => new { x.SystemId, x.ReportedAt })     // the overlays' query
             .HasDatabaseName("IX_IntelReports_System_Time");
            e.HasIndex(x => new { x.Obsolete, x.ReportedAt }).HasDatabaseName("IX_IntelReports_Obsolete_Time");
            e.HasIndex(x => x.ReportedAt).HasDatabaseName("IX_IntelReports_Time");
            // A follow-up's parent: the same reporter in the same channel, just before.
            e.HasIndex(x => new { x.ChannelName, x.ReporterName, x.ReportedAt }).HasDatabaseName("IX_IntelReports_Reporter"); });

        mb.Entity<IntelLastSeen>(e => {
            e.ToTable("IntelLastSeen");
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.HasIndex(x => x.SeenAt).HasDatabaseName("IX_IntelLastSeen_SeenAt");
            e.HasIndex(x => new { x.SystemId, x.SeenAt }).HasDatabaseName("IX_IntelLastSeen_System");
            e.HasIndex(x => x.WrittenAt).HasDatabaseName("IX_IntelLastSeen_WrittenAt");
            e.HasIndex(x => x.Name).HasDatabaseName("IX_IntelLastSeen_Name");
            e.HasIndex(x => x.CorporationId).HasDatabaseName("IX_IntelLastSeen_Corporation");
            e.HasIndex(x => x.AllianceId).HasDatabaseName("IX_IntelLastSeen_Alliance"); });

        mb.Entity<IntelWatchEntry>(e => {
            e.HasKey(x => x.Id);
            // One entry per thing watched: choosing again changes its mode, never adds a second.
            e.HasIndex(x => new { x.Kind, x.EntityId }).IsUnique().HasDatabaseName("IX_IntelWatchEntries_Kind_Entity"); });

        mb.Entity<IntelReportCharacter>(e => {
            e.HasKey(x => new { x.IntelReportId, x.CharacterId });
            e.HasIndex(x => x.CharacterId); });                   // "where was this pilot last seen"
    }
}
