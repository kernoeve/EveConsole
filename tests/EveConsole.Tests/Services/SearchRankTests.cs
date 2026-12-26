using EveConsole.Services;

namespace EveConsole.Tests.Services;

// What the search box takes for a match, and which it puts first.
public class SearchRankTests
{
    [Theory]
    [InlineData("Sys-Alpha", "sys-alpha", SearchRank.Exact)]
    [InlineData("Sys-Alpha", "sys", SearchRank.Start)]
    [InlineData("Sys-Alpha", "alpha", SearchRank.Word)]
    [InlineData("Alphabet of Alpha", "of", SearchRank.Word)]
    [InlineData("Sys-Alpha", "lph", SearchRank.Inside)]
    [InlineData("Sys-Alpha", "beta", SearchRank.None)]
    [InlineData("Sys-Alpha", "", SearchRank.None)]
    [InlineData("Große Werkstatt", "WERK", SearchRank.Word)]
    [InlineData("Завод Альфа", "альфа", SearchRank.Word)]
    [InlineData("Made-up Hauler Blueprint", "blueprint hauler", SearchRank.Words)]
    [InlineData("Made-up Hauler Blueprint", "blueprint widget", SearchRank.None)]
    // Inside a word first, at the start of one later on.
    [InlineData("Sandbox and Box", "box", SearchRank.Word)]
    public void How_well_a_name_matches(string name, string text, int rank) => Assert.Equal(rank, SearchRank.Of(name, text));

    [Fact]
    public void The_shown_name_or_the_English_whichever_matches_better() =>
        Assert.Equal((SearchRank.Start, SearchRank.Exact, SearchRank.None),
            (SearchRank.Of("Teststern", "Alpha Test", "test"), SearchRank.Of("Teststern", "Alpha", "alpha"), SearchRank.Of("Teststern", "Alpha", "beta")));

    [Fact]
    public void The_best_of_each_kind_by_match_then_length_then_name()
    {
        Found F(FoundKind kind, string name) => new(kind, name.GetHashCode(StringComparison.Ordinal), name, Rank: SearchRank.Of(name, "test"));
        var best = SearchRank.Best([F(FoundKind.Item, "A Test"), F(FoundKind.Item, "Test Longer"), F(FoundKind.Item, "Test B"), F(FoundKind.Item, "Test A"),
                                    F(FoundKind.Item, "Other"), F(FoundKind.Pilot, "Contested")], 3);
        Assert.Equal(["Test A", "Test B", "Test Longer", "Contested"], best.Select(f => f.Name));
    }
}
