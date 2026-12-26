using EveConsole.Services;

namespace EveConsole.Tests.Services;

public class StopOrderTests
{
    // Legs that cost more one way than back, as they do when only one end is in high security.
    private static double[,] Costs(int stops, int seed)
    {
        var random = new Random(seed);
        var cost = new double[stops, stops];
        for (var i = 0; i < stops; i++)
            for (var j = 0; j < stops; j++)
                cost[i, j] = i == j ? 0 : random.Next(1, 60);
        return cost;
    }

    private static IEnumerable<int[]> EveryOrder(int stops, bool lastStays)
    {
        return Arrange([0], [.. Enumerable.Range(1, stops - 1 - (lastStays ? 1 : 0))]);

        IEnumerable<int[]> Arrange(int[] so, int[] left) => left.Length == 0
            ? [lastStays ? [.. so, stops - 1] : so]
            : left.SelectMany(next => Arrange([.. so, next], [.. left.Where(k => k != next)]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Up_to_twelve_it_is_the_best_of_every_order(bool lastStays)
    {
        for (var seed = 0; seed < 25; seed++)
        {
            var cost = Costs(2 + seed % 6, seed);
            var (order, isBest) = StopOrder.Find(cost, lastStays);

            Assert.True(isBest);
            Assert.Equal(EveryOrder(cost.GetLength(0), lastStays).Min(o => StopOrder.Total(cost, o)), StopOrder.Total(cost, order));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Beyond_that_it_is_never_worse_than_was_typed(bool lastStays)
    {
        for (var seed = 0; seed < 10; seed++)
        {
            var cost = Costs(30, seed);
            var (order, isBest) = StopOrder.Find(cost, lastStays);

            Assert.False(isBest);
            Assert.Equal(0, order[0]);
            if (lastStays) Assert.Equal(29, order[^1]);
            Assert.Equal(Enumerable.Range(0, 30), order.Order());
            Assert.True(StopOrder.Total(cost, order) < StopOrder.Total(cost, [.. Enumerable.Range(0, 30)]));
        }
    }

    [Fact]
    public void Stops_that_cost_the_same_either_way_stay_as_typed()
    {
        var cost = new double[5, 5];
        Assert.Equal([0, 1, 2, 3, 4], StopOrder.Find(cost, lastStays: false).Order);
    }
}
