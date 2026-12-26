using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// What ESI says about a character, and what is kept beside it: wallet, skills, assets, jobs, contracts, mail.
public partial class AppDbContext
{
    private static void ConfigureCharacters(ModelBuilder mb)
    {
        mb.Entity<SavedFit>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ShipTypeId); });

        mb.Entity<SavedFilter>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Tool); });

        mb.Entity<SavedRoute>(e => e.HasKey(x => x.Id));
        mb.Entity<SavedProductionPlan>(e => e.HasKey(x => x.Id));

        mb.Entity<SkillPlan>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CharacterId); });
        mb.Entity<SkillPlanLevel>(e => e.HasKey(x => new { x.PlanId, x.Position }));

        mb.Entity<CharacterWalletBalance>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Division });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("EsiWalletBalances"); });

        mb.Entity<StoredCharacterAttributes>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCharacterAttributes"); });

        mb.Entity<CharacterCloneState>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCloneStates"); });

        mb.Entity<StoredCharacterFatigue>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCharacterFatigues"); });

        mb.Entity<StoredSkill>(e => {
            e.HasKey(x => new { x.CharacterId, x.SkillId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.SkillId).ValueGeneratedNever();
            e.ToTable("EsiSkills"); });

        mb.Entity<StoredSkillQueueEntry>(e => {
            e.HasKey(x => new { x.CharacterId, x.QueuePosition });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiSkillQueue"); });

        mb.Entity<StoredJumpClone>(e => {
            e.HasKey(x => x.JumpCloneId);
            e.Property(x => x.JumpCloneId).ValueGeneratedNever();
            e.ToTable("EsiJumpClones"); });

        mb.Entity<StoredJumpCloneImplant>(e => {
            e.HasKey(x => new { x.JumpCloneId, x.TypeId });
            e.Property(x => x.JumpCloneId).ValueGeneratedNever();
            e.ToTable("EsiJumpCloneImplants"); });

        mb.Entity<StoredImplant>(e => {
            e.HasKey(x => new { x.CharacterId, x.TypeId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiImplants"); });

        mb.Entity<WalletJournalEntry>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.EsiId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.EsiId).ValueGeneratedNever();
            e.ToTable("EsiWalletJournal"); });

        mb.Entity<WalletTransaction>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.TransactionId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.TransactionId).ValueGeneratedNever();
            e.ToTable("EsiWalletTransactions"); });

        mb.Entity<IndustryJob>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.JobId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.JobId).ValueGeneratedNever();
            e.ToTable("EsiIndustryJobs"); });

        mb.Entity<MarketOrder>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.OrderId, x.IsHistory });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.OrderId).ValueGeneratedNever();
            e.ToTable("EsiMarketOrders"); });

        mb.Entity<ContractRecord>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.ContractId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.ContractId).ValueGeneratedNever();
            e.ToTable("EsiContracts"); });

        mb.Entity<ContractItem>(e => {
            e.HasKey(x => new { x.ContractId, x.RecordId });
            e.Property(x => x.ContractId).ValueGeneratedNever();
            e.Property(x => x.RecordId).ValueGeneratedNever();
            e.ToTable("EsiContractItems"); });

        mb.Entity<WalletBackfillState>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Kind, x.Division });
            e.ToTable("WalletBackfillState"); });

        mb.Entity<CharacterAsset>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.ItemId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.ItemId).ValueGeneratedNever();
            e.ToTable("EsiAssets"); });

        // When each owner's assets were current, and what has been written on top since.
        mb.Entity<AssetSnapshot>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Kind });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("AssetSnapshots"); });

        mb.Entity<CharacterBlueprint>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.ItemId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.ItemId).ValueGeneratedNever();
            e.ToTable("EsiBlueprints"); });

        mb.Entity<CharacterMiningEntry>(e => {
            e.HasKey(x => new { x.CharacterId, x.Date, x.SolarSystemId, x.TypeId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiMining"); });

        mb.Entity<CharacterNotification>(e => {
            e.HasKey(x => new { x.CharacterId, x.NotificationId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.NotificationId).ValueGeneratedNever();
            e.ToTable("EsiNotifications"); });

        mb.Entity<ContactEntry>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.ContactId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.ContactId).ValueGeneratedNever();
            e.ToTable("EsiContacts"); });

        // Hauls ticked off at a loop's stops, until the asset poll catches up.
        mb.Entity<HaulMark>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("HaulMarks"); });

        // What is in our courier contracts, entered by hand — ESI never lists it.
        mb.Entity<CourierCargo>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ContractId);
            e.ToTable("CourierCargo"); });

        mb.Entity<AgentResearch>(e => {
            e.HasKey(x => new { x.CharacterId, x.AgentId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiAgentResearch"); });

        mb.Entity<LoyaltyPoint>(e => {
            e.HasKey(x => new { x.CharacterId, x.CorporationId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiLoyaltyPoints"); });

        mb.Entity<CharacterMedal>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EsiMedals"); });

        mb.Entity<StandingEntry>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.FromId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("EsiStandings"); });

        mb.Entity<CharacterTitle>(e => {
            e.HasKey(x => new { x.CharacterId, x.TitleId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiTitles"); });

        mb.Entity<CharacterRole>(e => {
            e.HasKey(x => new { x.CharacterId, x.Role, x.RoleType });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiRoles"); });

        mb.Entity<StoredFitting>(e => {
            e.HasKey(x => new { x.CharacterId, x.FittingId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.FittingId).ValueGeneratedNever();
            e.ToTable("EsiFittings"); });

        mb.Entity<FittingItem>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EsiFittingItems"); });

        mb.Entity<CharMercenaryDen>(e => {
            e.HasKey(x => new { x.CharacterId, x.DenId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.DenId).ValueGeneratedNever();
            e.ToTable("EsiMercenaryDens"); });

        mb.Entity<CharMercenaryOperation>(e => {
            e.HasKey(x => new { x.CharacterId, x.OperationId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiMercenaryOperations"); });

        mb.Entity<EveMailHeader>(e => {
            e.HasKey(x => new { x.MailId, x.CharacterId });
            e.Property(x => x.MailId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiMailHeaders"); });

        mb.Entity<EveMailBody>(e => {
            e.HasKey(x => x.MailId);
            e.Property(x => x.MailId).ValueGeneratedNever();
            e.ToTable("EsiMailBodies"); });

        mb.Entity<EveMailRecipientEntry>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.ToTable("EsiMailRecipients"); });

        mb.Entity<EveMailLabelEntry>(e => {
            e.HasKey(x => new { x.CharacterId, x.LabelId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.LabelId).ValueGeneratedNever();
            e.ToTable("EsiMailLabels"); });

        mb.Entity<NetWorthSnapshot>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Date });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("NetWorthSnapshots"); });

        mb.Entity<CharacterStatus>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Ignore(x => x.IsDocked); });
    }
}
