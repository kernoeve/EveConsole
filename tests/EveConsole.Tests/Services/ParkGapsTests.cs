using EveConsole.Services;

namespace EveConsole.Tests.Services;

// What a park's structure is missing: each gap alone, and a complete one with none.
public class ParkGapsTests
{
    private static readonly string[] Hulls = ["raitaru", "Raitaru", "Azbel", "Werkshalle"];
    private static readonly StructureFacts Whole = new("raitaru", true, 1, 0, 1_000_000_000_001, "Made-Up Works", 1m);
    private static readonly StructureFacts Station = new(IndyParkStore.NpcStationKey, true, 0, 3, 60_000_001, "Made-Up Assembly Plant", 0.25m);

    private static ParkGapKind[] Fix(StructureFacts s) => [.. ParkGaps.Of(s, Hulls).Where(g => g.MustFix).Select(g => g.Kind)];
    private static ParkGapKind[] Look(StructureFacts s) => [.. ParkGaps.Of(s, Hulls).Where(g => !g.MustFix).Select(g => g.Kind)];

    [Fact]
    public void A_complete_structure_has_none() => Assert.Empty(ParkGaps.Of(Whole, Hulls));

    [Fact]
    public void A_linked_station_has_none_without_rigs_or_services_of_its_own() => Assert.Empty(ParkGaps.Of(Station, Hulls));

    [Fact]
    public void No_system_must_be_fixed()
    {
        Assert.Equal([ParkGapKind.NoSystem], Fix(Whole with { HasSystem = false }));
        Assert.Equal([ParkGapKind.NoSystem], Fix(Station with { HasSystem = false }));
    }

    [Fact]
    public void No_services_on_a_player_structure_must_be_fixed() => Assert.Equal([ParkGapKind.NoServices], Fix(Whole with { Services = 0 }));

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Empty_rig_slots_are_worth_checking(int empty)
    {
        Assert.Equal([ParkGapKind.EmptyRigs], Look(Whole with { EmptyRigs = empty }));
        Assert.Empty(Fix(Whole with { EmptyRigs = empty }));
    }

    [Fact]
    public void No_link_is_worth_checking()
    {
        Assert.Equal([ParkGapKind.NotLinked], Look(Whole with { LinkedId = null }));
        Assert.Equal([ParkGapKind.NotLinked], Look(Station with { LinkedId = null }));
    }

    [Fact]
    public void No_tax_on_a_player_structure_is_worth_checking() => Assert.Equal([ParkGapKind.NoTax], Look(Whole with { Tax = 0 }));

    [Theory]
    [InlineData("My first azbel", 60_000_001, true)]
    [InlineData("Werkshalle Nord", 60_000_001, true)]        // the hull by its name in the interface language
    [InlineData("Made-Up Works", 1_000_000_000_001, true)]    // linked to a player structure whose hull isn't known
    [InlineData("Made-Up Works", 60_000_001, false)]
    public void A_station_that_is_named_or_linked_like_a_player_structure_is_worth_checking(string name, long link, bool marked) =>
        Assert.Equal(marked ? [ParkGapKind.StillNpc] : [], Look(Station with { Name = name, LinkedId = link }));
}
