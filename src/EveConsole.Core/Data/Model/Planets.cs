using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

// Planetary industry.
public partial class AppDbContext
{
    private static void ConfigurePlanets(ModelBuilder mb)
    {
        mb.Entity<PlanetaryColony>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryColonies"); });

        // Colony layouts, one colony replaced whole at a time.
        mb.Entity<PlanetaryLayout>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryLayouts"); });

        mb.Entity<PlanetaryPin>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId, x.PinId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.Property(x => x.PinId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryPins"); });

        mb.Entity<PlanetaryPinContent>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId, x.PinId, x.TypeId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.Property(x => x.PinId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryPinContents"); });

        mb.Entity<PlanetaryRoute>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId, x.RouteId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.Property(x => x.RouteId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryRoutes"); });

        mb.Entity<PlanetaryLink>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId, x.SourcePinId, x.DestinationPinId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.Property(x => x.SourcePinId).ValueGeneratedNever();
            e.Property(x => x.DestinationPinId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryLinks"); });

        mb.Entity<PiColonyMovement>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("PiColonyMovements"); });

        mb.Entity<PiPlanetTaxRate>(e => {
            e.HasKey(x => x.PlanetId);
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.ToTable("PiPlanetTaxRates"); });

        mb.Entity<PiSavedTemplate>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("PiTemplates"); });
    }
}
