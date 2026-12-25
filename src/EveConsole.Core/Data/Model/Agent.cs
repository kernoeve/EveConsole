using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// What the agent did, and what it cost.
public partial class AppDbContext
{
    private static void ConfigureAgent(ModelBuilder mb)
    {
        //
        // Indexed on the time column because every question asked of these tables is bounded
        // by one — spend this week, the last N turns, what the retention sweep may delete.
        mb.Entity<AgentInteraction>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.StartedAt);
            e.HasIndex(x => new { x.ConversationId, x.StartedAt }).HasDatabaseName("IX_AgentInteractions_Conversation"); });

        mb.Entity<AgentToolCall>(e => {
            e.HasKey(x => x.Id);
            // ⚠️ InteractionId first: this is read as "the calls belonging to that turn", and a
            // time-first index would not serve it. See the KillMailAttackers note — the same
            // column order mistake took an entity tab from 1.7s to over ten minutes.
            e.HasIndex(x => new { x.InteractionId, x.Sequence }).HasDatabaseName("IX_AgentToolCalls_Interaction");
            e.HasIndex(x => x.OccurredAt); });

        mb.Entity<ServiceUsage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OccurredAt);
            e.HasIndex(x => new { x.Kind, x.OccurredAt }); });

        mb.Entity<ServiceRate>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Kind, x.Provider, x.Model }).IsUnique().HasDatabaseName("IX_ServiceRates_Key");
            // ⚠️ Explicit precision. A rate is 0.000003 USD per token, and the provider default
            // for decimal would round that to nothing on some engines.
            e.Property(x => x.InputPerUnit)     .HasPrecision(18, 10);
            e.Property(x => x.OutputPerUnit)    .HasPrecision(18, 10);
            e.Property(x => x.CacheReadPerUnit) .HasPrecision(18, 10);
            e.Property(x => x.CacheWritePerUnit).HasPrecision(18, 10); });
    }
}
