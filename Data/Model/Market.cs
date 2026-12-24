using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// Prices: orders, pricing sources and defaults, build costs, contract prices, history, stock levels, LP stores.
public partial class AppDbContext
{
    private static void ConfigureMarket(ModelBuilder mb)
    {
        mb.Entity<MarketPricingConfig>(e => { e.HasKey(x => x.Id); });

        mb.Entity<MarketDefaultSettings>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); });

        mb.Entity<MarketItemPrice>(e => {
            e.HasKey(x => new { x.ConfigId, x.TypeId });
            e.Property(x => x.ConfigId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<EsiAdjustedPrice>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<IndustryCostIndex>(e => {
            e.HasKey(x => new { x.SolarSystemId, x.Activity });
            e.Property(x => x.SolarSystemId).ValueGeneratedNever(); });

        mb.Entity<BuildCost>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<ReprocessingItemValue>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("ReprocessingValues"); });

        mb.Entity<MarketRawOrder>(e => {
            e.HasKey(x => new { x.ConfigId, x.OrderId });
            e.Property(x => x.ConfigId).ValueGeneratedNever();
            e.Property(x => x.OrderId).ValueGeneratedNever();
            e.HasIndex(x => new { x.ConfigId, x.TypeId, x.IsBuyOrder }).HasDatabaseName("IX_MarketRawOrders_TypeId"); });

        mb.Entity<MarketLevelGroup>(e => { e.HasKey(x => x.Id); });
        mb.Entity<MarketLevelItem>(e =>  { e.HasKey(x => x.Id); });

        mb.Entity<ContractPrice>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("ContractPrices"); });

        mb.Entity<ContractBpcPrice>(e => {
            e.HasKey(x => new { x.TypeId, x.Me });
            e.ToTable("ContractBpcPrices"); });

        mb.Entity<PriceOverride>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("PriceOverrides"); });

        // When each order was first and last seen open.
        mb.Entity<MarketOrderSighting>(e => {
            e.HasKey(x => x.OrderId);
            e.Property(x => x.OrderId).ValueGeneratedNever();
            e.ToTable("MarketOrderSightings"); });

        mb.Entity<NpcCorpProfile>(e => {
            e.HasKey(x => x.CorporationId);
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("EsiNpcCorpProfiles"); });

        mb.Entity<LpStoreOffer>(e => {
            e.HasKey(x => new { x.CorporationId, x.OfferId });
            e.Property(x => x.OfferId).ValueGeneratedNever();
            e.HasIndex(x => x.TypeId).HasDatabaseName("IX_EsiLpStoreOffers_Type");
            e.ToTable("EsiLpStoreOffers"); });

        mb.Entity<LpStoreOfferItem>(e => {
            e.HasKey(x => new { x.CorporationId, x.OfferId, x.TypeId });
            e.Property(x => x.OfferId).ValueGeneratedNever();
            e.ToTable("EsiLpStoreOfferItems"); });

        mb.Entity<LpStoreCorp>(e => {
            e.HasKey(x => x.CorporationId);
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("EsiLpStoreCorps"); });

        mb.Entity<LpCorpValue>(e => {
            e.HasKey(x => x.CorporationId);
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("LpCorpValues"); });

        mb.Entity<LpCorpValueSnapshot>(e => {
            e.HasKey(x => new { x.CorporationId, x.Date });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("LpCorpValueSnapshots"); });

        mb.Entity<TypePriceSnapshot>(e => {
            e.HasKey(x => new { x.TypeId, x.Date });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("TypePriceSnapshots"); });

        mb.Entity<AcquisitionCost>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("AcquisitionCosts"); });

        mb.Entity<StandingBuyOrder>(e => {
            e.HasKey(x => x.Id);
            // One standing order per type per location — a second would just be a
            // duplicate row matching the same live orders.
            e.HasIndex(x => new { x.TypeId, x.LocationId }).IsUnique(); });

        mb.Entity<MarketTypeHistory>(e => {
            e.HasKey(x => new { x.RegionId, x.TypeId, x.Date });
            e.Property(x => x.RegionId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.Date).ValueGeneratedNever();
            e.ToTable("MarketTypeHistories"); });

        mb.Entity<MarketHistoryFetch>(e => {
            e.HasKey(x => new { x.RegionId, x.TypeId });
            e.Property(x => x.RegionId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("MarketHistoryFetches"); });

        mb.Entity<PriceHistoryRegion>(e => {
            e.HasKey(x => x.RegionId);
            e.Property(x => x.RegionId).ValueGeneratedNever();
            e.ToTable("PriceHistoryRegions"); });
    }
}
