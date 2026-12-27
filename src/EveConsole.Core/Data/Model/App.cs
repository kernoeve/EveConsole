using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// The app itself: who is tracked, settings, alerts, the error log, connectors, client layouts, and the names ESI gave us.
public partial class AppDbContext
{
    private static void ConfigureApp(ModelBuilder mb)
    {
        mb.Entity<Character>(e =>
        {
            e.HasKey(c => c.Id);
            e.Property(c => c.Name).IsRequired().HasMaxLength(100);
            e.Property(c => c.RefreshToken).IsRequired();
        });

        mb.Entity<Corporation>(e =>
        {
            e.HasKey(c => c.Id);
            e.Property(c => c.Name).IsRequired().HasMaxLength(100);
            e.Property(c => c.Ticker).HasMaxLength(10);
            // AuthCharacterId is a plain data column — no EF relationship configured.
            // EF has zero awareness of any Character↔Corporation link, so deleting a
            // Character entity never touches tracked Corporation entities.
        });

        mb.Entity<AlertSettings>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); });

        mb.Entity<AppPreference>(e => {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).ValueGeneratedNever(); });

        // Which client is doing the background work — single row, always Id = 1.
        //
        // ⚠️ Named explicitly. EF takes the table name from the DbSet property, which would make
        // this "BackgroundWorkerStatuses", while every raw statement in WorkerLease says
        // "BackgroundWorkerStatus".
        mb.Entity<BackgroundWorkerStatus>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("BackgroundWorkerStatus"); });

        // What each background loop is doing, for windows on the other clients.
        mb.Entity<WorkerActivity>(e => {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).ValueGeneratedNever();
            e.ToTable("WorkerActivity"); });

        mb.Entity<ApiCallRecord>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Endpoint });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("EsiCallRecords"); });

        mb.Entity<ApiTimerSetting>(e => {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).ValueGeneratedNever();
            e.ToTable("ApiTimerSettings"); });

        mb.Entity<UniverseName>(e => {
            e.HasKey(x => x.EntityId);
            e.Property(x => x.EntityId).ValueGeneratedNever();
            e.ToTable("UniverseNames"); });

        mb.Entity<DismissedAlert>(e => {
            e.HasKey(x => new { x.CharacterId, x.NotificationId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.NotificationId).ValueGeneratedNever();
            e.ToTable("DismissedAlerts"); });

        // Client layouts: the shapes, the desktops, their monitors and who runs where.
        mb.Entity<ClientLayout>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("ClientLayouts"); });
        mb.Entity<ClientLayoutDevice>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("ClientLayoutDevices"); });
        mb.Entity<ClientLayoutProfile>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("ClientLayoutProfiles"); });
        mb.Entity<ClientLayoutMonitor>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.DeviceId, x.ProfileId, x.HardwareKey }).IsUnique();
            e.ToTable("ClientLayoutMonitors"); });
        mb.Entity<ClientLayoutCharacter>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.MonitorId);
            e.ToTable("ClientLayoutCharacters"); });

        mb.Entity<SlackWebhook>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.MentionId).HasDefaultValue("");
            e.ToTable("SlackWebhooks"); });

        mb.Entity<DiscordWebhook>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.MentionId).HasDefaultValue("");
            e.ToTable("DiscordWebhooks"); });

        mb.Entity<NtfyTopic>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("NtfyTopics"); });

        // The phones let in, and the codes they are let in by.
        mb.Entity<CompanionDevice>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("CompanionDevices"); });
        mb.Entity<CompanionOffer>(e => {
            e.HasKey(x => x.Hash);
            e.Property(x => x.Hash).ValueGeneratedNever();
            e.ToTable("CompanionOffers"); });

        mb.Entity<ScheduledTask>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("ScheduledTasks"); });

        mb.Entity<AppErrorEntry>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("AppErrorLog"); });

        mb.Entity<LinkedSource>(e => {
            e.HasKey(x => x.Source);
            e.ToTable("LinkedSources"); });

        mb.Entity<LinkedAccount>(e => {
            e.HasKey(x => new { x.Source, x.AccountId });
            e.ToTable("LinkedAccounts"); });

        mb.Entity<LinkedCharacter>(e => {
            e.HasKey(x => new { x.Source, x.CharacterId });
            // An account's characters, which is what every reader asks for.
            e.HasIndex(x => new { x.Source, x.AccountId }).HasDatabaseName("IX_LinkedCharacters_Account");
            e.ToTable("LinkedCharacters"); });

        // ⚠️ Holds each connector's key: hidden from the AI agent (AgentSchema.ConnectorsTable).
        mb.Entity<ConnectorEntry>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("Connectors"); });

        mb.Entity<NameLookupMiss>(e => {
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).ValueGeneratedNever(); });

        mb.Entity<CharacterAffiliation>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever(); });
    }
}
