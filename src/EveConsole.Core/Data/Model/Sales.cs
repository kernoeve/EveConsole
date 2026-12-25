using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// Order Tracker, stores and their sites, and the sales labels.
public partial class AppDbContext
{
    private static void ConfigureSales(ModelBuilder mb)
    {
        mb.Entity<TrackedOrder>(e => {
            e.HasKey(x => x.Id);
            e.Ignore(x => x.IsBuy);
            e.Ignore(x => x.AsksMore);
            e.ToTable("TrackedOrders"); });

        mb.Entity<Store>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("Stores"); });

        mb.Entity<StoreSender>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("StoreSenders"); });

        // A store's listings, sell and buy.
        mb.Entity<StorePosting>(e => {
            e.HasKey(x => x.Id);
            e.Ignore(x => x.IsBuy);
            e.Ignore(x => x.CapsAtNeed);
            e.HasIndex(x => x.StoreId);
            e.ToTable("StorePostings"); });

        mb.Entity<StoreMail>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.StoreId, x.MailId, x.Direction }).HasDatabaseName("IX_StoreMails_In");
            e.HasIndex(x => new { x.StoreId, x.At }).HasDatabaseName("IX_StoreMails_Store_At");
            e.ToTable("StoreMails"); });

        mb.Entity<StoreWebPush>(e => {
            e.HasKey(x => new { x.StoreId, x.OrderId });
            e.ToTable("StoreWebPushes"); });

        mb.Entity<StoreWebEvent>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.StoreId, x.Seq }).HasDatabaseName("IX_StoreWebEvents_Store_Seq");
            e.ToTable("StoreWebEvents"); });

        mb.Entity<StoreWebAsset>(e => {
            e.HasKey(x => new { x.StoreId, x.Kind });
            e.ToTable("StoreWebAssets"); });

        mb.Entity<OrderLabel>(e => {
            e.HasKey(x => new { x.OrderId, x.Label });
            e.HasIndex(x => x.Label);
            e.ToTable("OrderLabels"); });

        mb.Entity<SaleLabel>(e => {
            e.HasKey(x => new { x.Kind, x.SaleId, x.Label });
            e.HasIndex(x => x.Label);
            e.ToTable("SaleLabels"); });

        mb.Entity<SaleExclusion>(e => {
            e.HasKey(x => new { x.Kind, x.SaleId }); });
    }
}
