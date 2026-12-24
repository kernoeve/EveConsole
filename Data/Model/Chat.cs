using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// Jabber, Mumble and IRC.
public partial class AppDbContext
{
    private static void ConfigureChat(ModelBuilder mb)
    {
        mb.Entity<MumbleServer>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("MumbleServers"); });

        mb.Entity<MumbleUserVolume>(e => {
            e.HasKey(x => new { x.ServerId, x.UserKey });
            e.ToTable("MumbleUserVolumes"); });

        mb.Entity<MumbleDirectMessage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ServerId, x.PeerKey, x.Id }).HasDatabaseName("IX_MumbleDirectMessages_Peer");
            e.ToTable("MumbleDirectMessages"); });

        mb.Entity<JabberAccount>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("JabberAccounts"); });

        mb.Entity<JabberRoom>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AccountId, x.RoomJid }).IsUnique().HasDatabaseName("IX_JabberRooms_Room");
            e.ToTable("JabberRooms"); });

        mb.Entity<JabberStoredMessage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AccountId, x.DedupeKey }).IsUnique().HasDatabaseName("IX_JabberMessages_Dedupe");
            e.HasIndex(x => new { x.AccountId, x.Conversation, x.Id }).HasDatabaseName("IX_JabberMessages_Conversation");
            e.HasIndex(x => new { x.IsRead, x.IsAlert }).HasDatabaseName("IX_JabberMessages_Unread");
            e.ToTable("JabberMessages"); });

        mb.Entity<JabberLiveState>(e => {
            e.HasKey(x => new { x.AccountId, x.Part });
            e.ToTable("JabberLiveStates"); });

        mb.Entity<JabberCommand>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("JabberCommands"); });

        mb.Entity<EmotePack>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EmotePacks"); });

        mb.Entity<EmoteImage>(e => {
            e.HasKey(x => x.Hash);
            e.ToTable("EmoteImages"); });

        mb.Entity<EmoteCode>(e => {
            e.HasKey(x => new { x.PackId, x.Code });
            e.Property(x => x.PackId).ValueGeneratedNever();
            e.HasIndex(x => x.ImageHash).HasDatabaseName("IX_EmoteCodes_Image");
            e.ToTable("EmoteCodes"); });

        mb.Entity<JabberReaction>(e => {
            e.HasKey(x => new { x.AccountId, x.Conversation, x.Target, x.Sender });
            e.Property(x => x.AccountId).ValueGeneratedNever();
            e.ToTable("JabberReactions"); });

        mb.Entity<ChatAvatar>(e => {
            e.HasKey(x => x.Hash);
            e.ToTable("ChatAvatars"); });

        mb.Entity<ChatAvatarOwner>(e => {
            e.HasKey(x => new { x.Service, x.ServerId, x.Person });
            e.Property(x => x.ServerId).ValueGeneratedNever();
            e.ToTable("ChatAvatarOwners"); });

        mb.Entity<IrcServer>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("IrcServers"); });

        mb.Entity<IrcChannel>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ServerId, x.Name }).IsUnique().HasDatabaseName("IX_IrcChannels_Name");
            e.ToTable("IrcChannels"); });

        mb.Entity<IrcStoredMessage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ServerId, x.DedupeKey }).IsUnique().HasDatabaseName("IX_IrcMessages_Dedupe");
            e.HasIndex(x => new { x.ServerId, x.Conversation, x.Id }).HasDatabaseName("IX_IrcMessages_Conversation");
            e.HasIndex(x => new { x.IsRead, x.IsAlert }).HasDatabaseName("IX_IrcMessages_Unread");
            e.ToTable("IrcMessages"); });

        mb.Entity<IrcReaction>(e => {
            e.HasKey(x => new { x.ServerId, x.Conversation, x.Target, x.Sender });
            e.Property(x => x.ServerId).ValueGeneratedNever();
            e.ToTable("IrcReactions"); });

        mb.Entity<IrcLiveState>(e => {
            e.HasKey(x => new { x.ServerId, x.Part });
            e.Property(x => x.ServerId).ValueGeneratedNever();
            e.ToTable("IrcLiveStates"); });

        mb.Entity<IrcCommand>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("IrcCommands"); });

        mb.Entity<JabberEmotePack>(e => {
            e.HasKey(x => new { x.AccountId, x.PackId });
            e.Property(x => x.AccountId).ValueGeneratedNever();
            e.Property(x => x.PackId).ValueGeneratedNever();
            e.ToTable("JabberEmotePacks"); });
    }
}
