using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// Alarms and what they have already said.
public partial class AppDbContext
{
    private static void ConfigureAlarms(ModelBuilder mb)
    {
        mb.Entity<Alarm>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Enabled); });

        mb.Entity<AlarmAction>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.AlarmId); });

        mb.Entity<AlarmSeenKey>(e => {
            e.HasKey(x => new { x.AlarmId, x.MatchKey });
            // Pruning walks the ledger oldest-first per alarm.
            e.HasIndex(x => new { x.AlarmId, x.FirstSeenAt }).HasDatabaseName("IX_AlarmSeenKeys_Alarm_Seen"); });

        mb.Entity<AlarmEvent>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AlarmId, x.FiredAt }).HasDatabaseName("IX_AlarmEvents_Alarm_Fired"); });

        mb.Entity<AlarmAlert>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Dismissed, x.CreatedAt }).HasDatabaseName("IX_AlarmAlerts_Dismissed_Created"); });

        mb.Entity<AlarmSnooze>(e => {
            e.HasKey(x => new { x.AlarmId, x.ScopeKey }); });
    }
}
